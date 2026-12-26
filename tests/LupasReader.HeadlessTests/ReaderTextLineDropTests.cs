using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LupasReader.Data;
using LupasReader.Services;
using LupasReader.Services.Epub;
using LupasReader.ViewModels;
using LupasReader.Views;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LupasReader.HeadlessTests;

/// <summary>
/// Regression tests ensuring non-justified SelectableTextBlock rendering (grouped and single)
/// never drops the trailing line when N * LineHeight accumulates a positive IEEE-754 residue
/// above DesiredSize.Height (e.g. 15 * 28.8 = 432.0000000000001 > 432 at 18pt / 1.6).
/// </summary>
public sealed class ReaderTextLineDropTests : IDisposable
{
    private readonly string _tempDir;

    public ReaderTextLineDropTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"LupasReader_LineDrop_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            Dispatcher.UIThread.RunJobs();
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    private const string RepeatedParagraph =
        "El código ya aplica buenas prácticas de rendimiento donde más importa: caché de páginas " +
        "con refcounting y precarga (`PageCacheManager`), caché de miniaturas en disco, portadas con " +
        "decodificación diferida y concurrencia limitada, decodificación de cómics fuera del hilo de UI, " +
        "y debounces en resize/búsqueda/guardado. Las mejoras propuestas atacan los pocos puntos que aún " +
        "tocan el hilo de UI o re-trabajan cálculo.";

    private static void PumpUntilLoaded(EpubReaderViewModel vm)
    {
        for (int i = 0; i < 200 && vm.VisibleBlocks.Count == 0; i++)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }
    }

    private static void PumpLayout(Window win)
    {
        Dispatcher.UIThread.RunJobs();
        win.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        win.UpdateLayout();
    }

    private static void AssertAllSelectableTextBlocksRenderEveryCharacter(Panel panel, string context)
    {
        var stbs = panel.GetVisualDescendants().OfType<SelectableTextBlock>().ToList();
        Assert.NotEmpty(stbs);

        foreach (var stb in stbs)
        {
            string expected = stb.Inlines is { Count: > 0 }
                ? string.Concat(stb.Inlines.OfType<Run>().Select(r => r.Text))
                : (stb.Text ?? "");
            int shownChars = stb.TextLayout.TextLines.Sum(l => l.Length);

            Assert.True(shownChars >= expected.Length,
                $"{context}: SelectableTextBlock dropped trailing text (shown {shownChars}/{expected.Length} chars, " +
                $"lines={stb.TextLayout.TextLines.Count}, DesiredH={stb.DesiredSize.Height:R}, BoundsH={stb.Bounds.Height:R}, TL.H={stb.TextLayout.Height:R}).");
        }
    }

    [AvaloniaTheory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(1.75)]
    [InlineData(2.0)]
    public void MarkdownGroupedText_Width740To840_NeverDropsLastLine_InScrollOrPaginated(double dpiScale)
    {
        string mdPath = Path.Combine(_tempDir, $"repro_{dpiScale}.md");
        string md = $"""
            # LupasReader — Informe de mejoras de rendimiento

            **Fecha:** 2026-12-24 · **Alcance:** `src/LupasReader`. Solo análisis; no se modificó código.

            {RepeatedParagraph}

            {RepeatedParagraph}

            ## Resumen

            | # | Mejora |
            |---|---|
            | P1 | Refresco |
            """;
        File.WriteAllText(mdPath, md, new UTF8Encoding(false));

        var db = new AppDatabase(Path.Combine(_tempDir, $"db_{dpiScale}.db"));
        var libRepo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();
        loc.SetLanguage("es");

        using var book = EpubBook.OpenDocument(mdPath);
        using var vm = new EpubReaderViewModel(
            book, libRepo, settingsRepo, settings, loc,
            initialChapterIndex: 0, onSessionChanged: () => { },
            ttsService: new NullTtsService());

        PumpUntilLoaded(vm);
        vm.JustifyText = false;
        vm.FontSize = 18;
        vm.LineHeight = 1.6;

        var view = new EpubReaderView { DataContext = vm };
        var win = new Window { Width = 1280, Height = 800, Content = view };
        var pi = win.PlatformImpl!;
        var scalingField = pi.GetType().GetField("<RenderScaling>k__BackingField", BindingFlags.NonPublic | BindingFlags.Instance)!;
        scalingField.SetValue(pi, dpiScale);

        win.Show();
        PumpLayout(win);

        foreach (int mode in new[] { 0, 1 }) // 0 = Scroll, 1 = Paginated
        {
            vm.ReadingModeIndex = mode;
            PumpLayout(win);
            var panel = view.FindControl<StackPanel>(mode == 0 ? "ScrollBlocksPanel" : "PaginatedBlocksPanel")!;

            foreach (double width in new[] { 740.0, 760.0, 780.0, 800.0, 820.0, 840.0 })
            {
                vm.MaxReadingWidth = width;
                PumpLayout(win);

                AssertAllSelectableTextBlocksRenderEveryCharacter(
                    panel,
                    $"dpi={dpiScale} mode={(mode == 0 ? "Scroll" : "Paginated")} width={width}");
            }
        }

        win.Close();
    }

    [AvaloniaFact]
    public void PlainTextSingleBlocks_WithDriftingTypography_NeverDropLastLine()
    {
        string txtPath = Path.Combine(_tempDir, "single_blocks.txt");
        string longPara = string.Join(" ", Enumerable.Repeat(
            "Texto de prueba sin justificar con suficientes palabras para ocupar diez o quince líneas seguidas.", 6));
        string shortPara = "Párrafo corto de dos líneas para probar la combinación de veinticinco puntos con interlineado dos coma dos.";
        File.WriteAllText(txtPath, $"{longPara}\n\n{shortPara}", new UTF8Encoding(false));

        var db = new AppDatabase(Path.Combine(_tempDir, "single_blocks.db"));
        var libRepo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();
        loc.SetLanguage("es");

        using var book = EpubBook.OpenDocument(txtPath);
        using var vm = new EpubReaderViewModel(
            book, libRepo, settingsRepo, settings, loc,
            initialChapterIndex: 0, onSessionChanged: () => { },
            ttsService: new NullTtsService());

        PumpUntilLoaded(vm);
        vm.JustifyText = false;
        // ParagraphSpacing != 6 forces needsIndividualBlocks = true -> BuildSingleSelectableText path.
        vm.ParagraphSpacing = 10;

        var view = new EpubReaderView { DataContext = vm };
        var win = new Window { Width = 1280, Height = 900, Content = view };
        win.Show();
        PumpLayout(win);

        var scrollPanel = view.FindControl<StackPanel>("ScrollBlocksPanel")!;

        foreach (var (fs, lh) in new[] { (18.0, 1.6), (25.0, 2.2) })
        {
            vm.FontSize = fs;
            vm.LineHeight = lh;
            foreach (double width in new[] { 520.0, 620.0, 740.0, 760.0 })
            {
                vm.MaxReadingWidth = width;
                PumpLayout(win);
                AssertAllSelectableTextBlocksRenderEveryCharacter(
                    scrollPanel,
                    $"single fs={fs} lh={lh} width={width}");
            }
        }

        win.Close();
    }
}
