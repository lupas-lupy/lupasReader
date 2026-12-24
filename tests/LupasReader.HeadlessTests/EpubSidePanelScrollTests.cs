using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Epub;
using LupasReader.ViewModels;
using LupasReader.Views;
using Xunit;

namespace LupasReader.Tests;

public sealed class EpubSidePanelScrollTests
{
    private static (EpubReaderViewModel Vm, EpubReaderView View, Window Window, string TempDir) CreateHost(
        string sideTabIndex,
        int tocCount = 4,
        int bookmarkCount = 3,
        int highlightCount = 25)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"LupasReader_SideScroll_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string dbPath = Path.Combine(tempDir, "test.db");
        string bookPath = Path.Combine(tempDir, "sample.md");
        File.WriteAllText(bookPath, "# Cap 1\n\nTexto de prueba.\n");

        var chapters = Enumerable.Range(0, tocCount)
            .Select(i => new EpubChapterInfo(i, $"c{i}", $"c{i}.xhtml", $"Capítulo {i + 1}: título de prueba"))
            .ToList();
        var toc = chapters
            .Select(c => new EpubTocItem(c.Title, c.Href, c.Index))
            .ToList();
        var blocks = chapters
            .Select(c => (IReadOnlyList<EpubContentBlock>)[new EpubContentBlock(EpubBlockKind.Paragraph, [new EpubInlineSpan($"Contenido {c.Index}")])])
            .ToList();

        var book = EpubBook.CreatePrebuilt(
            filePath: bookPath,
            title: "Test",
            metadata: new ComicMetadata(),
            coverBytes: null,
            chapters: chapters,
            toc: toc,
            chapterBlocks: blocks);

        var db = new AppDatabase(dbPath);
        var libRepo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = new AppSettings { EpubTocVisible = true };
        var loc = new LocalizationService();
        loc.SetLanguage("es");

        var vm = new EpubReaderViewModel(book, libRepo, settingsRepo, settings, loc, 0, () => { });
        vm.IsTocVisible = true;
        vm.SelectSidePanelTabCommand.Execute(sideTabIndex);

        if (sideTabIndex == "1")
        {
            for (int i = 0; i < bookmarkCount; i++)
                vm.Bookmarks.Add(new EbookBookmarkEntry(i + 1, bookPath, 0, i, $"Marcador {i + 1}", DateTime.UtcNow));

            for (int i = 0; i < highlightCount; i++)
            {
                vm.Highlights.Add(new EbookHighlightEntry(
                    i + 1,
                    bookPath,
                    0,
                    i,
                    0,
                    40,
                    "#FFE066",
                    $"Fragmento subrayado número {i + 1} con texto suficientemente largo para ocupar dos líneas en el panel lateral.",
                    $"Nota {i + 1}: esta es una nota de prueba larga para comprobar que la última nota nunca queda recortada al hacer scroll hasta el final.",
                    DateTime.UtcNow));
            }
        }

        var view = new EpubReaderView { DataContext = vm };
        var window = new Window { Width = 1000, Height = 600, Content = view };
        window.Show();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        return (vm, view, window, tempDir);
    }

    private static void Cleanup(Window window, string tempDir)
    {
        window.Close();
        Dispatcher.UIThread.RunJobs();
        try { Directory.Delete(tempDir, recursive: true); } catch { }
    }

    [AvaloniaFact]
    public void AnnotationsScroll_LastHighlightNote_IsFullyVisibleAtMaxScroll()
    {
        var (vm, view, window, tempDir) = CreateHost(sideTabIndex: "1", bookmarkCount: 3, highlightCount: 25);
        try
        {
            var lastEntry = vm.Highlights.Last();
            var scrollViewer = view.GetVisualDescendants()
                .OfType<ScrollViewer>()
                .First(sv => sv.IsEffectivelyVisible && sv.GetVisualDescendants().Any(d => ReferenceEquals(d.DataContext, lastEntry)));

            double maxY = Math.Max(0, scrollViewer.Extent.Height - scrollViewer.Viewport.Height);
            Assert.True(maxY > 0, "Expected annotations ScrollViewer to overflow vertically.");

            scrollViewer.Offset = new Vector(0, maxY);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var lastCard = scrollViewer.GetVisualDescendants()
                .OfType<Border>()
                .First(b => ReferenceEquals(b.DataContext, lastEntry));

            var bottomPoint = lastCard.TranslatePoint(new Point(0, lastCard.Bounds.Height), scrollViewer);
            Assert.NotNull(bottomPoint);
            Assert.True(
                bottomPoint.Value.Y <= scrollViewer.Bounds.Height + 0.5,
                $"Last annotation card bottom ({bottomPoint.Value.Y:F2}) exceeds ScrollViewer height ({scrollViewer.Bounds.Height:F2}) " +
                $"[Offset.Y={scrollViewer.Offset.Y:F2}, Extent.H={scrollViewer.Extent.Height:F2}, Viewport.H={scrollViewer.Viewport.Height:F2}, Padding={scrollViewer.Padding}]");

            var noteBlock = lastCard.GetVisualDescendants()
                .OfType<TextBlock>()
                .First(tb => tb.Text == lastEntry.Note);
            var noteBottom = noteBlock.TranslatePoint(new Point(0, noteBlock.Bounds.Height), scrollViewer);
            Assert.NotNull(noteBottom);
            Assert.True(
                noteBottom.Value.Y <= scrollViewer.Bounds.Height + 0.5,
                $"Last annotation note bottom ({noteBottom.Value.Y:F2}) exceeds ScrollViewer height ({scrollViewer.Bounds.Height:F2})");
        }
        finally
        {
            Cleanup(window, tempDir);
        }
    }

    [AvaloniaFact]
    public void TocTree_LastItem_IsFullyVisibleAtMaxScroll()
    {
        var (vm, view, window, tempDir) = CreateHost(sideTabIndex: "0", tocCount: 45);
        try
        {
            var tocTree = view.FindControl<TreeView>("TocTree");
            Assert.NotNull(tocTree);

            var scrollViewer = tocTree.GetVisualDescendants().OfType<ScrollViewer>().First();
            double maxY = Math.Max(0, scrollViewer.Extent.Height - scrollViewer.Viewport.Height);
            Assert.True(maxY > 0, "Expected TOC ScrollViewer to overflow vertically.");

            scrollViewer.Offset = new Vector(0, maxY);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var lastToc = vm.TocItems.Last();
            var lastItem = tocTree.GetVisualDescendants()
                .OfType<TreeViewItem>()
                .First(tvi => ReferenceEquals(tvi.DataContext, lastToc));

            var bottomPoint = lastItem.TranslatePoint(new Point(0, lastItem.Bounds.Height), scrollViewer);
            Assert.NotNull(bottomPoint);
            Assert.True(
                bottomPoint.Value.Y <= scrollViewer.Bounds.Height + 0.5,
                $"Last TOC item bottom ({bottomPoint.Value.Y:F2}) exceeds ScrollViewer height ({scrollViewer.Bounds.Height:F2}) " +
                $"[Offset.Y={scrollViewer.Offset.Y:F2}, Extent.H={scrollViewer.Extent.Height:F2}, Viewport.H={scrollViewer.Viewport.Height:F2}, TreePadding={tocTree.Padding}]");
        }
        finally
        {
            Cleanup(window, tempDir);
        }
    }
}
