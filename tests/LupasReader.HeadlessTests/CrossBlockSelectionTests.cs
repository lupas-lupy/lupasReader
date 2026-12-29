using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LupasReader.Controls;
using LupasReader.Data;
using LupasReader.Services;
using LupasReader.Services.Epub;
using LupasReader.ViewModels;
using LupasReader.Views;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LupasReader.HeadlessTests;

public sealed class CrossBlockSelectionTests : IDisposable
{
    private readonly string _tempDir;

    public CrossBlockSelectionTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"LupasReader_CrossSel_{Guid.NewGuid():N}");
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

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void CrossBlockSelection_SelectsAcrossParagraphs_AndPersistsMultiBlockHighlight(bool justify)
    {
        string docPath = Path.Combine(_tempDir, $"cross_{justify}.txt");
        File.WriteAllText(docPath, """
            Primer párrafo de prueba para selección libre.

            Segundo párrafo completo en el medio de la selección.

            Tercer párrafo final donde termina el arrastre.
            """, new UTF8Encoding(false));

        var db = new AppDatabase(Path.Combine(_tempDir, $"cross_{justify}.db"));
        var libRepo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var annRepo = new EbookAnnotationRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();
        loc.SetLanguage("es");

        using var book = EpubBook.OpenDocument(docPath);
        using var vm = new EpubReaderViewModel(
            book, libRepo, settingsRepo, settings, loc,
            initialChapterIndex: 0, onSessionChanged: () => { },
            annotationRepo: annRepo,
            ttsService: new NullTtsService());

        PumpUntilLoaded(vm);
        vm.JustifyText = justify;
        vm.ReadingModeIndex = 0;
        vm.ParagraphSpacing = 12; // Force individual blocks even when justify == false

        var view = new EpubReaderView { DataContext = vm };
        var win = new Window { Width = 1000, Height = 800, Content = view };
        win.Show();
        PumpLayout(win);

        var scrollPanel = view.FindControl<StackPanel>("ScrollBlocksPanel")!;
        view.ApplyCrossBlockSelectionRange(
            scrollPanel,
            startBlock: 0,
            startChar: 7,
            endBlock: 2,
            endChar: 14,
            out var firstCtrl,
            out string combinedText);

        Assert.NotNull(firstCtrl);
        Assert.Contains("párrafo de prueba", combinedText);
        Assert.Contains("Segundo párrafo completo en el medio de la selección.", combinedText);
        Assert.Contains("Tercer párrafo", combinedText);

        if (justify)
        {
            var jpcs = scrollPanel.GetVisualDescendants().OfType<JustifiedParagraphControl>().ToList();
            Assert.Equal(3, jpcs.Count);
            Assert.All(jpcs, j => Assert.True(j.HasSelection));
        }
        else
        {
            var stbs = scrollPanel.GetVisualDescendants().OfType<SelectableTextBlock>().ToList();
            Assert.Equal(3, stbs.Count);
            Assert.All(stbs, s => Assert.False(string.IsNullOrEmpty(s.SelectedText)));
        }

        // Persist as a single multi-block highlight (Option B).
        var added = vm.AddHighlight(0, 7, 14, "#FFE066", combinedText, "nota multi", endBlockIndex: 2);
        Assert.NotNull(added);
        Assert.True(added!.IsMultiBlock);
        Assert.Equal(0, added.BlockIndex);
        Assert.Equal(2, added.EndBlockIndex);

        var loaded = annRepo.GetHighlights(docPath);
        Assert.Single(loaded);
        Assert.Equal(0, loaded[0].BlockIndex);
        Assert.Equal(2, loaded[0].EndBlockIndex);
        Assert.True(loaded[0].IsMultiBlock);
        Assert.Equal("nota multi", loaded[0].Note);

        // Ensure re-render with the multi-block highlight succeeds cleanly.
        PumpLayout(win);
        win.Close();
    }

    [AvaloniaTheory]
    [InlineData(0)] // Scroll mode
    [InlineData(1)] // Paginated mode
    public void NonJustified_MultiParagraphSelection_CopyAndRightClick_PreserveSelectionAndOpenContextMenu(int readingModeIndex)
    {
        string docPath = Path.Combine(_tempDir, $"nonjust_{readingModeIndex}.txt");
        File.WriteAllText(docPath, """
            Primer párrafo de prueba para copiar y menú contextual.

            Segundo párrafo completo que también debe copiarse.

            Tercer párrafo final de la selección.
            """, new UTF8Encoding(false));

        var db = new AppDatabase(Path.Combine(_tempDir, $"nonjust_{readingModeIndex}.db"));
        var libRepo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var annRepo = new EbookAnnotationRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();
        loc.SetLanguage("es");

        using var book = EpubBook.OpenDocument(docPath);
        using var vm = new EpubReaderViewModel(
            book, libRepo, settingsRepo, settings, loc,
            initialChapterIndex: 0, onSessionChanged: () => { },
            annotationRepo: annRepo,
            ttsService: new NullTtsService());

        PumpUntilLoaded(vm);
        vm.JustifyText = false;
        vm.ReadingModeIndex = readingModeIndex;
        vm.ParagraphSpacing = 12; // Force individual ReaderSelectableTextBlocks

        var view = new EpubReaderView { DataContext = vm };
        var win = new Window { Width = 1000, Height = 800, Content = view };
        win.Show();
        PumpLayout(win);
        // Apply any pending initial ReadingHost.SizeChanged debounce synchronously before selecting.
        var resizeTimerField = typeof(EpubReaderView).GetField("_resizeDebounceTimer", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        ((DispatcherTimer)resizeTimerField.GetValue(view)!).Stop();
        typeof(EpubReaderView).GetMethod("ApplyPendingViewportResize", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(view, null);
        PumpLayout(win);

        var targetPanel = view.FindControl<StackPanel>(readingModeIndex == 1 ? "PaginatedBlocksPanel" : "ScrollBlocksPanel")!;
        var stbs = targetPanel.GetVisualDescendants().OfType<SelectableTextBlock>().ToList();
        Assert.Equal(3, stbs.Count);

        // Managed ReaderSelectableTextBlocks must not take keyboard focus (matching JustifiedParagraphControl).
        Assert.All(stbs, s => Assert.False(s.Focusable));
        Assert.All(stbs, s => Assert.Null(s.ContextFlyout));

        // Select across all 3 paragraphs.
        view.ApplyCrossBlockSelectionRange(
            targetPanel,
            startBlock: 0,
            startChar: 7,
            endBlock: 2,
            endChar: 14,
            out var firstCtrl,
            out string combinedText);
        Assert.NotNull(firstCtrl);
        Assert.Contains("párrafo de prueba", combinedText);
        Assert.Contains("Segundo párrafo completo", combinedText);
        Assert.Contains("Tercer párrafo", combinedText);

        // Show SelectionToolbar positioned near the selection, as happens after pointer release.
        var showToolbar = typeof(EpubReaderView).GetMethod("ShowSelectionToolbarNear", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        showToolbar.Invoke(view, [firstCtrl]);
        var toolbar = view.FindControl<Border>("SelectionToolbar")!;
        PumpLayout(win);
        Assert.True(toolbar.IsVisible);

        // Right-click on the third selected paragraph (away from SelectionToolbar):
        // toolbar should close, context menu should open, and all 3 paragraphs must keep selection.
        var pt = stbs[2].TranslatePoint(new Point(20, 10), win)!.Value;
        win.MouseDown(pt, MouseButton.Right);
        win.MouseUp(pt, MouseButton.Right);
        PumpLayout(win);

        Assert.False(toolbar.IsVisible);
        Assert.All(stbs, s => Assert.False(string.IsNullOrEmpty(s.SelectedText)));

        // Verify the shared context menu actually opened.
        var ctxField = typeof(EpubReaderView).GetField("_sharedTextContextMenu", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var ctxMenu = (ContextMenu?)ctxField.GetValue(view);
        Assert.NotNull(ctxMenu);
        Assert.True(ctxMenu!.IsOpen);
        ctxMenu.Close();
        PumpLayout(win);

        // Click the Copy button on SelectionToolbar (including moving focus to the button):
        // must copy all 3 paragraphs and keep all 3 selected (first paragraph must NOT be deselected).
        showToolbar.Invoke(view, [firstCtrl]);
        PumpLayout(win);
        var copyBtn = toolbar.GetVisualDescendants().OfType<Button>().First(b => string.Equals(b.Content?.ToString(), "📋", StringComparison.Ordinal));
        copyBtn.Focus();
        copyBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        PumpLayout(win);

        Assert.False(toolbar.IsVisible);
        Assert.All(stbs, s => Assert.False(string.IsNullOrEmpty(s.SelectedText)));

        var getSelected = typeof(EpubReaderView).GetMethod("GetSelectedText", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        string allSelected = (string)getSelected.Invoke(view, null)!;
        Assert.Contains("párrafo de prueba", allSelected);
        Assert.Contains("Segundo párrafo completo", allSelected);
        Assert.Contains("Tercer párrafo", allSelected);

        win.Close();
    }

    [AvaloniaFact]
    public void PaginatedNonJustified_ClickOnSelectedText_ClearsSelectionWithoutTurningPage()
    {
        string docPath = Path.Combine(_tempDir, "paginated_click.md");
        var sb = new StringBuilder();
        for (int i = 0; i < 30; i++)
        {
            sb.AppendLine($"Párrafo número {i + 1} con texto suficiente para llenar varias páginas en modo paginado sin justificación.");
            sb.AppendLine();
        }
        File.WriteAllText(docPath, sb.ToString(), new UTF8Encoding(false));

        var db = new AppDatabase(Path.Combine(_tempDir, "paginated_click.db"));
        var libRepo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var annRepo = new EbookAnnotationRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();
        loc.SetLanguage("es");

        using var book = EpubBook.OpenDocument(docPath);
        using var vm = new EpubReaderViewModel(
            book, libRepo, settingsRepo, settings, loc,
            initialChapterIndex: 0, onSessionChanged: () => { },
            annotationRepo: annRepo,
            ttsService: new NullTtsService());

        PumpUntilLoaded(vm);
        vm.JustifyText = false;
        vm.ReadingModeIndex = 1; // Paginated
        vm.ClickToTurnPage = true;

        var view = new EpubReaderView { DataContext = vm };
        var win = new Window { Width = 1000, Height = 520, Content = view };
        win.Show();
        PumpLayout(win);
        var resizeTimerField = typeof(EpubReaderView).GetField("_resizeDebounceTimer", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        ((DispatcherTimer)resizeTimerField.GetValue(view)!).Stop();
        typeof(EpubReaderView).GetMethod("ApplyPendingViewportResize", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(view, null);
        PumpLayout(win);

        Assert.True(vm.TotalPagesInChapter > 1);
        int pageBefore = vm.CurrentPageInChapter;

        var paginatedPanel = view.FindControl<StackPanel>("PaginatedBlocksPanel")!;
        var stbs = paginatedPanel.GetVisualDescendants().OfType<SelectableTextBlock>().ToList();
        Assert.True(stbs.Count >= 2);
        // Every paragraph in .md non-justified mode must now be individually managed (Tag >= 0, Focusable == false).
        Assert.All(stbs, s => Assert.IsType<int>(s.Tag));
        Assert.All(stbs, s => Assert.False(s.Focusable));
        foreach (var s in stbs)
            Assert.True(s.Bounds.Height >= s.TextLayout.Height - 1, $"BEFORE select: Bounds={s.Bounds}, Desired={s.DesiredSize}, TextLayout={s.TextLayout.Width}x{s.TextLayout.Height}");

        view.ApplyCrossBlockSelectionRange(paginatedPanel, 0, 0, 1, 15, out _, out string selected);
        Assert.False(string.IsNullOrEmpty(selected));
        PumpLayout(win);
        foreach (var s in stbs)
            Assert.True(s.Bounds.Height >= s.TextLayout.Height - 1, $"AFTER select: Bounds={s.Bounds}, Desired={s.DesiredSize}, TextLayout={s.TextLayout.Width}x{s.TextLayout.Height}");

        // Left-click on the selected text (right half of page, where ClickToTurnPage would advance if triggered).
        var pt = stbs[1].TranslatePoint(new Point(stbs[1].Bounds.Width * 0.75, 10), win)!.Value;
        win.MouseDown(pt, MouseButton.Left);
        win.MouseUp(pt, MouseButton.Left);
        PumpLayout(win);

        Assert.Equal(pageBefore, vm.CurrentPageInChapter);
        Assert.All(stbs, s => Assert.True(string.IsNullOrEmpty(s.SelectedText)));

        // Verify every paragraph still has full multi-line layout & height after clearing selection.
        for (int i = 0; i < stbs.Count; i++)
        {
            var s = stbs[i];
            Assert.True(s.Bounds.Height >= s.TextLayout.Height - 1,
                $"stb[{i}] (count={stbs.Count}, panelBounds={paginatedPanel.Bounds}): Bounds={s.Bounds}, Desired={s.DesiredSize}, TextLayout={s.TextLayout.Width}x{s.TextLayout.Height}, lines={s.TextLayout.TextLines.Count}");
            Assert.True(s.TextLayout.TextLines.Count >= 2, $"Expected multi-line paragraph, got {s.TextLayout.TextLines.Count} lines");
        }

        // Triple-click on the first paragraph: must select the entire paragraph and keep all lines visible.
        var p0 = stbs[0].TranslatePoint(new Point(40, 10), win)!.Value;
        win.MouseDown(p0, MouseButton.Left);
        win.MouseUp(p0, MouseButton.Left);
        win.MouseDown(p0, MouseButton.Left);
        win.MouseUp(p0, MouseButton.Left);
        win.MouseDown(p0, MouseButton.Left);
        win.MouseUp(p0, MouseButton.Left);
        PumpLayout(win);

        Assert.True(stbs[0].TextLayout.TextLines.Count >= 2, $"After triple click, lines={stbs[0].TextLayout.TextLines.Count}, bounds={stbs[0].Bounds}");
        Assert.True(stbs[0].Bounds.Height >= stbs[0].TextLayout.Height - 1, $"After triple click, Bounds={stbs[0].Bounds}, TextLayout.Height={stbs[0].TextLayout.Height}");

        win.Close();
    }

    [AvaloniaTheory]
    [InlineData(0)] // Scroll mode
    [InlineData(1)] // Paginated mode
    public void MarkdownTable_SelectionProgressesCellByCell_NotMirroredAcrossAllCells(int readingModeIndex)
    {
        string docPath = Path.Combine(_tempDir, $"table_sel_{readingModeIndex}.md");
        File.WriteAllText(docPath, """
            Párrafo inicial antes de la tabla.

            | Columna Uno | Columna Dos | Columna Tres |
            | --- | --- | --- |
            | Alfa primero | Beta segundo | Gamma tercero |
            | Delta cuarto | Épsilon quinto | Zeta sexto |

            Párrafo final después de la tabla.
            """, new UTF8Encoding(false));

        var db = new AppDatabase(Path.Combine(_tempDir, $"table_sel_{readingModeIndex}.db"));
        var libRepo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var annRepo = new EbookAnnotationRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();
        loc.SetLanguage("es");

        using var book = EpubBook.OpenDocument(docPath);
        using var vm = new EpubReaderViewModel(
            book, libRepo, settingsRepo, settings, loc,
            initialChapterIndex: 0, onSessionChanged: () => { },
            annotationRepo: annRepo,
            ttsService: new NullTtsService());

        PumpUntilLoaded(vm);
        vm.JustifyText = false;
        vm.ReadingModeIndex = readingModeIndex;
        vm.ParagraphSpacing = 12;

        var view = new EpubReaderView { DataContext = vm };
        var win = new Window { Width = 1000, Height = 800, Content = view };
        win.Show();
        PumpLayout(win);
        var resizeTimerField = typeof(EpubReaderView).GetField("_resizeDebounceTimer", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        ((DispatcherTimer)resizeTimerField.GetValue(view)!).Stop();
        typeof(EpubReaderView).GetMethod("ApplyPendingViewportResize", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(view, null);
        PumpLayout(win);

        var targetPanel = view.FindControl<StackPanel>(readingModeIndex == 1 ? "PaginatedBlocksPanel" : "ScrollBlocksPanel")!;
        var allStbs = targetPanel.GetVisualDescendants().OfType<SelectableTextBlock>().ToList();
        // 1 initial paragraph + 9 table cells (3x3) + 1 trailing paragraph = 11
        Assert.Equal(11, allStbs.Count);

        var firstPara = allStbs[0];
        var cells = allStbs.Skip(1).Take(9).ToList();
        var lastPara = allStbs[10];

        // 1. All table cells must be externally managed (not independently focusable).
        Assert.All(cells, c => Assert.False(c.Focusable));
        Assert.All(cells, c => Assert.Null(c.ContextFlyout));

        int tableBlockIndex = (int)cells[0].Tag!;
        Assert.All(cells, c => Assert.Equal(tableBlockIndex, (int)c.Tag!));

        // 2. Selecting inside a single cell (row 1, col 1 -> subIndex 4) selects ONLY that cell.
        view.ApplyCrossBlockSelectionRange(
            targetPanel,
            startBlock: tableBlockIndex,
            startChar: 0,
            endBlock: tableBlockIndex,
            endChar: 4,
            out var singleCtrl,
            out string singleText,
            startSub: 4,
            endSub: 4);
        Assert.Same(cells[4], singleCtrl);
        Assert.Equal("Beta", singleText);
        for (int i = 0; i < cells.Count; i++)
        {
            if (i == 4)
                Assert.Equal("Beta", cells[i].SelectedText);
            else
                Assert.True(string.IsNullOrEmpty(cells[i].SelectedText), $"Cell {i} should be unselected, got '{cells[i].SelectedText}'");
        }
        Assert.True(string.IsNullOrEmpty(firstPara.SelectedText));
        Assert.True(string.IsNullOrEmpty(lastPara.SelectedText));

        // 3. Real pointer drag from first paragraph into cell (0,0) -> only firstPara + partial cell (0,0).
        var startPt = firstPara.TranslatePoint(new Point(10, 10), win)!.Value;
        var cell00Pt = cells[0].TranslatePoint(new Point(22, 10), win)!.Value;
        win.MouseDown(startPt, MouseButton.Left);
        win.MouseMove(cell00Pt, RawInputModifiers.LeftMouseButton);
        PumpLayout(win);

        Assert.False(string.IsNullOrEmpty(firstPara.SelectedText));
        Assert.False(string.IsNullOrEmpty(cells[0].SelectedText));
        Assert.True(cells[0].SelectedText.Length < (cells[0].Text?.Length ?? int.MaxValue),
            $"Expected partial selection in cell (0,0), got '{cells[0].SelectedText}'");
        for (int i = 1; i < cells.Count; i++)
            Assert.True(string.IsNullOrEmpty(cells[i].SelectedText), $"Cell {i} should be unselected after dragging into (0,0), got '{cells[i].SelectedText}'");
        Assert.True(string.IsNullOrEmpty(lastPara.SelectedText));

        // 4. Drag right into cell (0,1) -> firstPara + full cell (0,0) + partial cell (0,1).
        var cell01Pt = cells[1].TranslatePoint(new Point(22, 10), win)!.Value;
        win.MouseMove(cell01Pt, RawInputModifiers.LeftMouseButton);
        PumpLayout(win);

        Assert.False(string.IsNullOrEmpty(firstPara.SelectedText));
        Assert.Equal("Columna Uno", cells[0].SelectedText);
        Assert.False(string.IsNullOrEmpty(cells[1].SelectedText));
        Assert.True(cells[1].SelectedText.Length < (cells[1].Text?.Length ?? int.MaxValue),
            $"Expected partial selection in cell (0,1), got '{cells[1].SelectedText}'");
        for (int i = 2; i < cells.Count; i++)
            Assert.True(string.IsNullOrEmpty(cells[i].SelectedText), $"Cell {i} should be unselected after dragging into (0,1), got '{cells[i].SelectedText}'");
        Assert.True(string.IsNullOrEmpty(lastPara.SelectedText));

        // 5. Drag down into row 1 col 0 (cell 3) -> firstPara + all of row 0 (0..2) + partial cell 3.
        var cell10Pt = cells[3].TranslatePoint(new Point(22, 10), win)!.Value;
        win.MouseMove(cell10Pt, RawInputModifiers.LeftMouseButton);
        PumpLayout(win);

        Assert.Equal("Columna Uno", cells[0].SelectedText);
        Assert.Equal("Columna Dos", cells[1].SelectedText);
        Assert.Equal("Columna Tres", cells[2].SelectedText);
        Assert.False(string.IsNullOrEmpty(cells[3].SelectedText));
        Assert.True(cells[3].SelectedText.Length < (cells[3].Text?.Length ?? int.MaxValue),
            $"Expected partial selection in cell (1,0), got '{cells[3].SelectedText}'");
        for (int i = 4; i < cells.Count; i++)
            Assert.True(string.IsNullOrEmpty(cells[i].SelectedText), $"Cell {i} should be unselected after dragging into (1,0), got '{cells[i].SelectedText}'");
        Assert.True(string.IsNullOrEmpty(lastPara.SelectedText));

        // 6. Drag into trailing paragraph -> firstPara + all cells + lastPara, joined with \t and newlines.
        var lastParaPt = lastPara.TranslatePoint(new Point(60, 10), win)!.Value;
        win.MouseMove(lastParaPt, RawInputModifiers.LeftMouseButton);
        win.MouseUp(lastParaPt, MouseButton.Left);
        PumpLayout(win);

        Assert.All(cells, c => Assert.False(string.IsNullOrEmpty(c.SelectedText)));
        Assert.False(string.IsNullOrEmpty(lastPara.SelectedText));

        var getSelected = typeof(EpubReaderView).GetMethod("GetSelectedText", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        string allSelected = (string)getSelected.Invoke(view, null)!;
        Assert.Contains("Columna Uno\tColumna Dos\tColumna Tres", allSelected);
        Assert.Contains("Alfa primero\tBeta segundo\tGamma tercero", allSelected);
        Assert.Contains("Delta cuarto\tÉpsilon quinto\tZeta sexto", allSelected);
        Assert.Contains("Columna Tres" + Environment.NewLine + "Alfa primero", allSelected);

        win.Close();
    }
}
