using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LupasReader.Services.Epub;
using LupasReader.ViewModels;
using LupasReader.Views;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(LupasReader.Tests.TableLayoutTestAppBuilder))]

namespace LupasReader.Tests;

public class TableLayoutTestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .WithInterFont();
}

public class TableLayoutTests
{

    private static EpubReaderViewModel CreateVm(double fontSize, double lineHeight, double readingWidth)
    {
        var vm = (EpubReaderViewModel)RuntimeHelpers.GetUninitializedObject(typeof(EpubReaderViewModel));
        void SetField(string name, object value) =>
            typeof(EpubReaderViewModel).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(vm, value);

        SetField("_fontSize", fontSize);
        SetField("_lineHeight", lineHeight);
        SetField("_maxReadingWidth", readingWidth);
        SetField("_maxAvailableColumnWidth", 1200);
        SetField("_readerFontFamily", new FontFamily("Georgia, Times New Roman, serif"));
        SetField("_pageTextBrush", new SolidColorBrush(Color.Parse("#e6e6f0")));
        SetField("_pageBgBrush", new SolidColorBrush(Color.Parse("#12121a")));
        SetField("_pageMutedBrush", new SolidColorBrush(Color.Parse("#9898b8")));
        return vm;
    }

    private static Control BuildTable(EpubContentBlock block, EpubReaderViewModel vm)
    {
        var mi = typeof(EpubReaderView).GetMethod("BuildTableControl", BindingFlags.NonPublic | BindingFlags.Static)!;
        return (Control)mi.Invoke(null, new object[] { block, vm, 0 })!;
    }

    private static EpubContentBlock MakeTable(params (string, string)[] rows)
    {
        var tableRows = rows
            .Select((r, i) => new EpubTableRow(
                new[]
                {
                    new EpubTableCell(new[] { new EpubInlineSpan(r.Item1) }),
                    new EpubTableCell(new[] { new EpubInlineSpan(r.Item2) })
                },
                IsHeader: i == 0))
            .ToList();
        return new EpubContentBlock(EpubBlockKind.Table, [], TableRows: tableRows);
    }

    [AvaloniaFact]
    public void PaginatedMarkdownTable_RendersWithoutClipping()
    {
        string md = string.Join("\n",
            "# Prueba de tablas",
            "",
            "Texto introductorio.",
            "",
            "| Producto | Descripción | Precio |",
            "|---|---|---|",
            "| Widget | Este es un widget con una descripción bastante larga que debería caber completamente dentro de su celda sin que se corte el texto al final | 10 € |",
            "| Gadget | Otro producto con descripción larga de prueba para verificar el comportamiento del wrapping en celdas estrechas | 20 € |",
            "| Doohickey | Descripción muy larga repetida varias veces para forzar múltiples líneas dentro de la celda y comprobar que la fila crece | 30 € |",
            "",
            "Más texto después de la tabla.");
        string mdPath = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".md");
        File.WriteAllText(mdPath, md);

        using var book = LupasReader.Services.Epub.EpubBook.OpenDocument(mdPath);
        string dbPath = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".db");
        var db = new LupasReader.Data.AppDatabase(dbPath);
        var vm = new EpubReaderViewModel(
            book,
            new LupasReader.Data.LibraryRepository(db),
            new LupasReader.Data.SettingsRepository(db),
            new LupasReader.Models.AppSettings(),
            new LupasReader.Services.LocalizationService(),
            0,
            () => { });

        vm.ReadingModeIndex = 1; // paginado
        vm.FontSize = 24;
        vm.UpdateViewportSize(1280, 800);

        var view = new EpubReaderView();
        view.DataContext = vm;
        vm.GoToChapter(0);
        vm.UpdateViewportSize(1280, 800);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        object? GetField(string name) =>
            typeof(EpubReaderView).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(view);

        var pagePanel = (Panel)GetField("PaginatedBlocksPanel")!;

        // Layout the page panel manually (the headless window does not size itself).
        double colWidth = vm.EffectiveColumnWidth;
        pagePanel.Measure(new Size(colWidth, double.PositiveInfinity));
        pagePanel.Arrange(new Rect(0, 0, colWidth, pagePanel.DesiredSize.Height));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        var table = pagePanel.GetVisualDescendants().OfType<Border>()
            .FirstOrDefault(b => b.Child is Grid g && g.RowDefinitions.Count > 1 &&
                g.GetVisualDescendants().OfType<Avalonia.Controls.TextBlock>().Any());
        Assert.NotNull(table);

        var tbs = table!.GetVisualDescendants().OfType<Avalonia.Controls.TextBlock>().ToList();
        Assert.NotEmpty(tbs);

        var problems = new List<string>();
        foreach (var tb in tbs)
        {
            if (tb.Bounds.Height < tb.DesiredSize.Height - 1.0)
            {
                string text = tb.Inlines is null ? tb.Text ?? "" : string.Concat(tb.Inlines.OfType<Run>().Select(r => r.Text));
                problems.Add($"necesita {tb.DesiredSize.Height}, recibe {tb.Bounds.Height} (W:{tb.Bounds.Width}, ancho fijo:{tb.Width}); text='{text[..Math.Min(25, text.Length)]}'");
            }
        }
        Assert.True(problems.Count == 0,
            string.Join(" | ", problems) + $" || panel={pagePanel.Bounds} table={table.Bounds}");

        // The rendered page must not exceed the usable viewport height.
        double usableHeight = Math.Max(140, 800 - vm.MarginTop - vm.MarginBottom);
        Assert.True(pagePanel.Bounds.Height <= usableHeight + 1,
            $"Página mide {pagePanel.Bounds.Height}px y el viewport útil {usableHeight}px");

        try { File.Delete(mdPath); } catch { }
    }

    [AvaloniaFact]
    public void ExactExampleTable_NoCellClipping()
    {
        var vm = CreateVm(18, 1.6, 740);
        var rows = new List<EpubTableRow>
        {
            new([
                new EpubTableCell([new EpubInlineSpan("Producto")]),
                new EpubTableCell([new EpubInlineSpan("Descripción")]),
                new EpubTableCell([new EpubInlineSpan("Precio")])
            ], IsHeader: true),
            new([
                new EpubTableCell([new EpubInlineSpan("Widget")]),
                new EpubTableCell([new EpubInlineSpan("Este es un widget con una descripción bastante larga que debería caber completamente dentro de su celda sin que se corte el texto al final")]),
                new EpubTableCell([new EpubInlineSpan("10 €")])
            ]),
            new([
                new EpubTableCell([new EpubInlineSpan("Gadget")]),
                new EpubTableCell([new EpubInlineSpan("Otro producto con descripción larga de prueba para verificar el comportamiento del wrapping en celdas estrechas de la tabla")]),
                new EpubTableCell([new EpubInlineSpan("20 €")])
            ])
        };
        var block = new EpubContentBlock(EpubBlockKind.Table, [], TableRows: rows);
        var table = BuildTable(block, vm);
        CheckFits(table, 740);
    }

    private static EpubContentBlock MakeWideTable(int colCount, string longText)
    {
        var tableRows = new List<EpubTableRow>();
        tableRows.Add(new EpubTableRow(
            Enumerable.Range(0, colCount).Select(c => new EpubTableCell(new[] { new EpubInlineSpan($"Col {c}") })).ToList(),
            IsHeader: true));
        tableRows.Add(new EpubTableRow(
            Enumerable.Range(0, colCount).Select(c => new EpubTableCell(new[] { new EpubInlineSpan(longText) })).ToList()));
        return new EpubContentBlock(EpubBlockKind.Table, [], TableRows: tableRows);
    }

    private static void CheckFits(Control table, double width)
    {
        table.Measure(new Size(width, double.PositiveInfinity));
        table.Arrange(new Rect(0, 0, width, table.DesiredSize.Height));
        var outerBorder = Assert.IsType<Border>(table);
        var grid = Assert.IsType<Grid>(outerBorder.Child);
        Assert.True(grid.Bounds.Right <= outerBorder.Bounds.Width + 0.5,
            $"Grid overflow: right {grid.Bounds.Right}px > outer width {outerBorder.Bounds.Width}px");

        var cellBorders = grid.Children.OfType<Border>().ToList();
        Assert.NotEmpty(cellBorders);
        foreach (var cellBorder in cellBorders)
        {
            var tb = Assert.IsAssignableFrom<SelectableTextBlock>(cellBorder.Child);
            string text = tb.Inlines is null
                ? tb.Text ?? ""
                : string.Concat(tb.Inlines.OfType<Run>().Select(r => r.Text));
            int shownChars = tb.TextLayout.TextLines.Sum(l => l.Length);
            Assert.True(shownChars >= text.Length,
                $"Truncated characters: shown {shownChars}/{text.Length} (text: '{text[..Math.Min(30, text.Length)]}')");
            Assert.True(tb.TextLayout.Height <= tb.Bounds.Height + 0.5,
                $"TextLayout vertical overflow: TL.Height {tb.TextLayout.Height}px > tb.Bounds.Height {tb.Bounds.Height}px (text: '{text[..Math.Min(30, text.Length)]}')");
            Assert.True(tb.Bounds.Bottom <= cellBorder.Bounds.Height + 0.5,
                $"Vertical overflow: tb.Bounds.Bottom {tb.Bounds.Bottom}px > cell height {cellBorder.Bounds.Height}px (text: '{text[..Math.Min(30, text.Length)]}')");
            Assert.True(tb.Bounds.Right <= cellBorder.Bounds.Width + 0.5,
                $"Horizontal overflow: tb.Bounds.Right {tb.Bounds.Right}px > cell width {cellBorder.Bounds.Width}px (text: '{text[..Math.Min(30, text.Length)]}')");
        }
    }

    [AvaloniaTheory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(1.75)]
    [InlineData(2.0)]
    public void TableCells_DoNotDropLinesOrClipAcrossDpiScales(double scale)
    {
        const string markdown = """
            # Prueba de tablas

            Texto introductorio para la prueba.

            | Producto | Descripción | Precio |
            |---|---|---|
            | Widget | Este es un widget con una descripción bastante larga que debería caber completamente dentro de su celda sin que se corte el texto al final | 10 € |
            | Gadget | Otro producto con descripción larga de prueba para verificar el comportamiento del wrapping en celdas estrechas de la tabla | 20 € |

            | A | B | C | D | E | F |
            |---|---|---|---|---|---|
            | Uno | Texto bastante largo repetido en todas las columnas para forzar wrapping y filas altas | Dos | Texto bastante largo repetido en todas las columnas para forzar wrapping | Tres | Texto bastante largo repetido en todas las columnas |
            | Cuatro | Texto bastante largo repetido en todas las columnas para forzar wrapping y filas altas | Cinco | Texto bastante largo repetido en todas las columnas para forzar wrapping | Seis | Texto bastante largo repetido en todas las columnas |

            Más texto después de la tabla para continuar el documento.
            """;

        string mdPath = Path.Combine(Path.GetTempPath(), $"table_dpi_{Guid.NewGuid():N}.md");
        string dbPath = Path.Combine(Path.GetTempPath(), $"table_dpi_{Guid.NewGuid():N}.db");
        try
        {
            File.WriteAllText(mdPath, markdown);
            using var book = EpubBook.OpenDocument(mdPath);
            var db = new LupasReader.Data.AppDatabase(dbPath);

            double[] fontSizes = [14, 15, 16, 18, 19, 22];
            double[] colWidths = [480, 600, 740, 940];

            foreach (double fontSize in fontSizes)
            foreach (double colWidth in colWidths)
            {
                var settings = new LupasReader.Models.AppSettings();
                var ebookSettings = LupasReader.Models.EbookReaderSettings.FromDefaults(settings);
                ebookSettings.ReadingMode = LupasReader.Models.EpubReadingMode.Scroll;
                ebookSettings.FontSize = fontSize;
                ebookSettings.LineHeight = 1.6;
                ebookSettings.MaxWidth = colWidth;

                var vm = new EpubReaderViewModel(
                    book,
                    new LupasReader.Data.LibraryRepository(db),
                    new LupasReader.Data.SettingsRepository(db),
                    settings,
                    new LupasReader.Services.LocalizationService(),
                    0,
                    () => { },
                    ebookSettings: ebookSettings);

                var view = new EpubReaderView { DataContext = vm };
                var win = new Window { Width = 1280, Height = 800, Content = view };
                var pi = win.PlatformImpl!;
                var scalingField = pi.GetType().GetField("<RenderScaling>k__BackingField", BindingFlags.NonPublic | BindingFlags.Instance)!;
                scalingField.SetValue(pi, scale);

                win.Show();
                Dispatcher.UIThread.RunJobs();
                win.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                win.UpdateLayout();

                var panel = (Panel)typeof(EpubReaderView)
                    .GetField("ScrollBlocksPanel", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .GetValue(view)!;

                var tables = panel.GetVisualDescendants().OfType<Border>()
                    .Where(b => b.Child is Grid g && g.RowDefinitions.Count > 1 && g.ColumnDefinitions.Count > 1)
                    .ToList();
                Assert.Equal(2, tables.Count);

                foreach (var outerBorder in tables)
                {
                    var grid = (Grid)outerBorder.Child!;
                    Assert.True(grid.Bounds.Right <= outerBorder.Bounds.Width + 0.5,
                        $"scale={scale} fs={fontSize} w={colWidth}: grid right {grid.Bounds.Right} > outer {outerBorder.Bounds.Width}");

                    foreach (var cellBorder in grid.Children.OfType<Border>())
                    {
                        var tb = Assert.IsAssignableFrom<SelectableTextBlock>(cellBorder.Child);
                        string text = tb.Inlines is null
                            ? tb.Text ?? ""
                            : string.Concat(tb.Inlines.OfType<Run>().Select(r => r.Text));
                        int shownChars = tb.TextLayout.TextLines.Sum(l => l.Length);

                        Assert.True(shownChars >= text.Length,
                            $"scale={scale} fs={fontSize} w={colWidth} r={Grid.GetRow(cellBorder)} c={Grid.GetColumn(cellBorder)}: shown {shownChars}/{text.Length} '{text[..Math.Min(30, text.Length)]}'");
                        Assert.True(tb.TextLayout.Height <= tb.Bounds.Height + 0.5,
                            $"scale={scale} fs={fontSize} w={colWidth} r={Grid.GetRow(cellBorder)} c={Grid.GetColumn(cellBorder)}: TL.Height {tb.TextLayout.Height} > tb.Bounds.Height {tb.Bounds.Height}");
                        Assert.True(tb.Bounds.Bottom <= cellBorder.Bounds.Height + 0.5,
                            $"scale={scale} fs={fontSize} w={colWidth} r={Grid.GetRow(cellBorder)} c={Grid.GetColumn(cellBorder)}: tb.Bottom {tb.Bounds.Bottom} > cell.Height {cellBorder.Bounds.Height}");
                        Assert.True(tb.Bounds.Right <= cellBorder.Bounds.Width + 0.5,
                            $"scale={scale} fs={fontSize} w={colWidth} r={Grid.GetRow(cellBorder)} c={Grid.GetColumn(cellBorder)}: tb.Right {tb.Bounds.Right} > cell.Width {cellBorder.Bounds.Width}");
                    }
                }

                win.Close();
            }
        }
        finally
        {
            try { File.Delete(mdPath); } catch { }
            try { File.Delete(dbPath); } catch { }
        }
    }

    [AvaloniaTheory]
    [InlineData(16, 740, 2)]
    [InlineData(24, 740, 2)]
    [InlineData(16, 480, 4)]
    [InlineData(24, 480, 4)]
    [InlineData(18, 740, 6)]
    public void TableCells_FitText(double fontSize, double readingWidth, int cols)
    {
        var vm = CreateVm(fontSize, 1.6, readingWidth);
        CheckFits(BuildTable(MakeWideTable(cols, "Texto bastante largo que se repite repetidamente para forzar varias líneas dentro de cada celda de la tabla."), vm), readingWidth);
    }

    [AvaloniaFact]
    public void LongUnbreakableWord_NoHorizontalOverflow()
    {
        var vm = CreateVm(18, 1.6, 740);
        CheckFits(BuildTable(MakeWideTable(3, "https://ejemplo.com/una/ruta/muy/larga/que/no/cabe/en/una/celda/estrecha/de/tabla"), vm), 740);
    }

    [AvaloniaFact]
    public void CellTextBlock_FitsItsText()
    {
        var vm = CreateVm(fontSize: 18, lineHeight: 1.6, readingWidth: 740);
        var block = MakeTable(
            ("Columna", "Descripción"),
            ("A", "Texto largo que debería caber completamente dentro de la celda sin cortarse, repetido varias veces para forzar varias líneas de wrapping en la celda derecha."),
            ("B", "Otro texto más corto"));

        var table = BuildTable(block, vm);
        table.Measure(new Size(740, double.PositiveInfinity));
        table.Arrange(new Rect(0, 0, 740, table.DesiredSize.Height));

        var tbs = table.GetVisualDescendants().OfType<Avalonia.Controls.TextBlock>().ToList();
        Assert.NotEmpty(tbs);

        foreach (var tb in tbs)
        {
            string text = tb.Inlines is null
                ? tb.Text ?? ""
                : string.Concat(tb.Inlines.OfType<Run>().Select(r => r.Text));
            double required = tb.DesiredSize.Height;
            double given = tb.Bounds.Height;
            Assert.True(given >= required - 1.0,
                $"TextBlock needs {required}px but only got {given}px (text: '{text[..Math.Min(30, text.Length)]}')");
        }
    }
}