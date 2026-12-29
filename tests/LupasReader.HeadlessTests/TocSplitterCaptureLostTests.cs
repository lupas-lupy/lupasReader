using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using LupasReader.Data;
using LupasReader.Services;
using LupasReader.Services.Epub;
using LupasReader.ViewModels;
using LupasReader.Views;
using Xunit;

namespace LupasReader.Tests;

/// <summary>
/// UI-03: la pérdida de captura del tirador del TOC (Alt+Tab, diálogo del
/// sistema…) resetea el estado "redimensionando"; sin ello el panel seguía
/// respondiendo al hover con el botón levantado.
/// </summary>
public sealed class TocSplitterCaptureLostTests : IDisposable
{
    private readonly string _tempDir;

    public TocSplitterCaptureLostTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"LupasReader_TocSplitter_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Ignorar bloqueos transitorios en Windows.
        }
    }

    [AvaloniaFact]
    public void Ui03_TocSplitter_PointerCaptureLost_ResetsResizingState()
    {
        string docPath = Path.Combine(_tempDir, "toc.txt");
        File.WriteAllText(docPath, "Contenido de prueba del tirador.");

        var db = new AppDatabase(Path.Combine(_tempDir, "toc.db"));
        var libRepo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();

        using var book = EpubBook.OpenDocument(docPath);
        using var vm = new EpubReaderViewModel(
            book, libRepo, settingsRepo, settings, loc,
            initialChapterIndex: 0, onSessionChanged: () => { },
            ttsService: new NullTtsService());

        var view = new EpubReaderView { DataContext = vm };
        var win = new Window { Width = 1000, Height = 800, Content = view };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        var splitter = view.FindControl<Border>("TocSplitter");
        Assert.NotNull(splitter);

        var flagField = typeof(EpubReaderView)
            .GetField("_isResizingToc", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        Assert.False((bool)flagField.GetValue(view)!);

        // Press izquierdo sobre el tirador → estado "redimensionando".
        var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, isPrimary: true);
        var pressArgs = new PointerPressedEventArgs(
            splitter, pointer, win, new Point(2, 100), 0,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed),
            KeyModifiers.None, clickCount: 1);
        splitter.RaiseEvent(pressArgs);
        Assert.True((bool)flagField.GetValue(view)!);

        // Pérdida de captura sin PointerReleased de por medio.
        splitter.RaiseEvent(new PointerCaptureLostEventArgs(splitter, pointer)
        {
            RoutedEvent = InputElement.PointerCaptureLostEvent
        });
        Assert.False((bool)flagField.GetValue(view)!); // UI-03: ya no queda pegado

        win.Close();
    }
}