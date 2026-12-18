using LupasReader.Services.Epub;
using LupasReader.ViewModels;
using LupasReader.Views;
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

    [Fact]
    public void ComputeTableColumnWidths_MixedShortAndLongColumns_SumsExactlyAndFitsShortColumn()
    {
        int[] maxLens = [15, 8, 120];
        double?[] shortNatural = [null, 52.3, null];
        double totalWidth = 700.7;
        int paddingH = 20;

        var widths = EpubReaderView.ComputeTableColumnWidths(maxLens, shortNatural, totalWidth, paddingH);

        Assert.Equal(3, widths.Length);
        Assert.All(widths, w => Assert.Equal(Math.Floor(w), w));
        Assert.All(widths, w => Assert.True(w > 0));
        Assert.Equal(700, widths.Sum());
        // Short column (c=1): ceil(52.3) + 20 + 1 + 4 = 78
        Assert.Equal(78, widths[1]);
        // Longer column gets more width than medium column
        Assert.True(widths[2] > widths[0]);
    }

    [Fact]
    public void ComputeTableColumnWidths_NarrowWidthWithMultipleShortColumns_DoesNotStarveWideColumns()
    {
        int[] maxLens = [10, 10, 10, 150];
        double?[] shortNatural = [90.0, 90.0, 90.0, null];
        double totalWidth = 400.0;
        int paddingH = 20;

        var widths = EpubReaderView.ComputeTableColumnWidths(maxLens, shortNatural, totalWidth, paddingH);

        Assert.Equal(4, widths.Length);
        Assert.All(widths, w => Assert.Equal(Math.Floor(w), w));
        Assert.Equal(400, widths.Sum());
        // Wide column should get at least its protected budget (~90px+)
        Assert.True(widths[3] >= 90, $"Expected wide column >= 90, got {widths[3]}");
    }

    [Fact]
    public void ComputeTableColumnWidths_AllShortColumns_SumsExactlyToTotalWidth()
    {
        int[] maxLens = [5, 8, 10];
        double?[] shortNatural = [30.2, 48.7, 60.1];
        double totalWidth = 500.9;
        int paddingH = 20;

        var widths = EpubReaderView.ComputeTableColumnWidths(maxLens, shortNatural, totalWidth, paddingH);

        Assert.Equal(3, widths.Length);
        Assert.All(widths, w => Assert.Equal(Math.Floor(w), w));
        Assert.All(widths, w => Assert.True(w > 0));
        Assert.Equal(500, widths.Sum());
    }

    [Fact]
    public void ComputeTableColumnWidths_SingleColumn_ReturnsFlooredTotalWidth()
    {
        int[] maxLens = [80];
        double?[] shortNatural = [null];

        var widths = EpubReaderView.ComputeTableColumnWidths(maxLens, shortNatural, 640.8, 20);

        Assert.Single(widths);
        Assert.Equal(640, widths[0]);
    }

    [Fact]
    public void ComputeScrollOffsetToShowTarget_TargetBelowViewport_ScrollsDownWithContextMargin()
    {
        double offset = EpubReaderView.ComputeScrollOffsetToShowTarget(
            targetTop: 1400,
            targetHeight: 80,
            currentOffsetY: 200,
            viewportHeight: 600,
            extentHeight: 3000);

        Assert.Equal(1280, offset);
    }

    [Fact]
    public void ComputeScrollOffsetToShowTarget_TargetAboveViewport_ScrollsUpClampedToZero()
    {
        double offset = EpubReaderView.ComputeScrollOffsetToShowTarget(
            targetTop: 80,
            targetHeight: 60,
            currentOffsetY: 900,
            viewportHeight: 600,
            extentHeight: 3000);

        Assert.Equal(0, offset);
    }

    [Fact]
    public void ComputeScrollOffsetToShowTarget_TargetAlreadyVisible_KeepsCurrentOffset()
    {
        double offset = EpubReaderView.ComputeScrollOffsetToShowTarget(
            targetTop: 500,
            targetHeight: 80,
            currentOffsetY: 300,
            viewportHeight: 600,
            extentHeight: 3000);

        Assert.Equal(300, offset);
    }

    [Fact]
    public void ComputeScrollOffsetToShowTarget_TargetNearBottom_ClampsToMaxOffset()
    {
        double offset = EpubReaderView.ComputeScrollOffsetToShowTarget(
            targetTop: 2850,
            targetHeight: 100,
            currentOffsetY: 100,
            viewportHeight: 600,
            extentHeight: 3000);

        Assert.Equal(2400, offset);
    }
}
