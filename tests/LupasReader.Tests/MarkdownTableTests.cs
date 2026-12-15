using LupasReader.Services.Epub;
using LupasReader.ViewModels;
using Xunit;

namespace LupasReader.Tests;

public sealed class MarkdownTableTests
{
    [Fact]
    public void ParseMarkdown_TableGfm_ProducesTableBlockWithHeadersRowsAndAlignments()
    {
        string tmp = Path.Combine(Path.GetTempPath(), $"md_table_{Guid.NewGuid():N}.md");
        try
        {
            File.WriteAllText(tmp, """
                # Propuesta

                | Mejora | Prio | Notas |
                |:---|---:|:---:|
                | **Series**: agrupar por `Series` | Alta | Listo |
                | Estados de lectura | Media | Pendiente |
                """);

            using var book = EpubBook.OpenDocument(tmp);
            Assert.Single(book.Chapters);
            var blocks = book.ReadChapterBlocks(0);

            var table = Assert.Single(blocks, b => b.Kind == EpubBlockKind.Table);
            Assert.NotNull(table.TableRows);
            Assert.Equal(3, table.TableRows!.Count);

            var header = table.TableRows[0];
            Assert.True(header.IsHeader);
            Assert.Equal(3, header.Cells.Count);
            Assert.Equal("Mejora", header.Cells[0].Inlines[0].Text);
            Assert.Equal(EpubTableAlignment.Left, header.Cells[0].Alignment);
            Assert.Equal(EpubTableAlignment.Right, header.Cells[1].Alignment);
            Assert.Equal(EpubTableAlignment.Center, header.Cells[2].Alignment);

            var row1 = table.TableRows[1];
            Assert.False(row1.IsHeader);
            Assert.Contains(row1.Cells[0].Inlines, s => s.Bold && s.Text == "Series");
            Assert.Contains(row1.Cells[0].Inlines, s => s.Code && s.Text == "Series");

            string plain = EpubReaderViewModel.ExtractPlainText(table);
            Assert.Contains("Mejora | Prio | Notas", plain);
            Assert.Contains("Estados de lectura", plain);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    [Fact]
    public void ParseMarkdown_TableWithEscapedPipeAndCodePipe_KeepsColumnCount()
    {
        string tmp = Path.Combine(Path.GetTempPath(), $"md_table_pipe_{Guid.NewGuid():N}.md");
        try
        {
            File.WriteAllText(tmp, """
                | Expr | Resultado |
                |---|---|
                | `a|b` | A \| B |
                """);

            using var book = EpubBook.OpenDocument(tmp);
            var blocks = book.ReadChapterBlocks(0);
            var table = Assert.Single(blocks, b => b.Kind == EpubBlockKind.Table);
            Assert.Equal(2, table.TableRows!.Count);
            Assert.Equal(2, table.TableRows[1].Cells.Count);
            Assert.Equal("a|b", table.TableRows[1].Cells[0].Inlines[0].Text);
            Assert.Equal("A | B", table.TableRows[1].Cells[1].Inlines[0].Text);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    [Fact]
    public void ParseMarkdown_HtmlBlocksAndInlineTags_AreParsedProperly()
    {
        string tmp = Path.Combine(Path.GetTempPath(), $"md_html_{Guid.NewGuid():N}.md");
        try
        {
            File.WriteAllText(tmp, """
                <!-- comentario oculto -->
                <style>.foo { color: red; }</style>

                # Titulo

                Texto con <b>negrita</b>, <em>cursiva</em>, <u>sub</u>, `<b>literal</b>` y &mdash; raya.

                <hr>

                <table>
                  <thead><tr><th>Col A</th><th>Col B</th></tr></thead>
                  <tbody><tr><td>Uno</td><td>Dos</td></tr></tbody>
                </table>
                """);

            using var book = EpubBook.OpenDocument(tmp);
            var blocks = book.ReadChapterBlocks(0);

            Assert.DoesNotContain(blocks, b => EpubReaderViewModel.ExtractPlainText(b).Contains("comentario oculto"));
            Assert.DoesNotContain(blocks, b => EpubReaderViewModel.ExtractPlainText(b).Contains("color: red"));

            var para = Assert.Single(blocks, b => b.Kind == EpubBlockKind.Paragraph);
            Assert.Contains(para.Inlines, s => s.Bold && s.Text == "negrita");
            Assert.Contains(para.Inlines, s => s.Italic && s.Text == "cursiva");
            Assert.Contains(para.Inlines, s => s.Underline && s.Text == "sub");
            Assert.Contains(para.Inlines, s => s.Code && s.Text == "<b>literal</b>");
            Assert.Contains(para.Inlines, s => s.Text.Contains("\u2014"));

            Assert.Contains(blocks, b => b.Kind == EpubBlockKind.Divider);

            var table = Assert.Single(blocks, b => b.Kind == EpubBlockKind.Table);
            Assert.Equal(2, table.TableRows!.Count);
            Assert.True(table.TableRows[0].IsHeader);
            Assert.Equal("Col A", table.TableRows[0].Cells[0].Inlines[0].Text);
            Assert.Equal("Dos", table.TableRows[1].Cells[1].Inlines[0].Text);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    [Fact]
    public void PaginateBlocks_SplitsLargeTableAcrossPagesByRowsAndRepeatsHeader()
    {
        var rows = new List<EpubTableRow>
        {
            new([new EpubTableCell([new EpubInlineSpan("Columna 1")]), new EpubTableCell([new EpubInlineSpan("Columna 2")])], IsHeader: true)
        };
        for (int i = 1; i <= 15; i++)
        {
            rows.Add(new([
                new EpubTableCell([new EpubInlineSpan($"Fila {i}")]),
                new EpubTableCell([new EpubInlineSpan($"Valor {i}")])
            ], IsHeader: false));
        }

        var blocks = new List<EpubContentBlock>
        {
            new(EpubBlockKind.Heading1, [new EpubInlineSpan("Tabla grande")]),
            new(EpubBlockKind.Table, [], TableRows: rows)
        };

        var pages = EpubHtmlParser.PaginateBlocks(
            blocks,
            usableHeight: 300,
            contentWidth: 700,
            fontSize: 18,
            lineHeight: 1.6);

        Assert.True(pages.Count >= 3, $"Se esperaban al menos 3 páginas, hubo {pages.Count}");

        var allDataRows = new List<string>();
        foreach (var page in pages)
        {
            var tableOnPage = Assert.Single(page, b => b.Kind == EpubBlockKind.Table);
            Assert.True(tableOnPage.TableRows!.Count >= 2);
            Assert.True(tableOnPage.TableRows[0].IsHeader);
            Assert.Equal("Columna 1", tableOnPage.TableRows[0].Cells[0].Inlines[0].Text);

            foreach (var r in tableOnPage.TableRows.Skip(1))
                allDataRows.Add(r.Cells[0].Inlines[0].Text);
        }

        Assert.Equal(15, allDataRows.Count);
        for (int i = 1; i <= 15; i++)
            Assert.Equal($"Fila {i}", allDataRows[i - 1]);
    }
}
