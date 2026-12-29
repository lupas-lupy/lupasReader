using Avalonia.Input;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using Xunit;

namespace LupasReader.Tests;

/// <summary>
/// Bloque 6A (Shell core — Atajos y Logs):
/// - SHL-08: LogService.Flush no se cuelga con DropOldest ni en carrera con Dispose/DeleteLog.
/// - SHL-09: TrySwapConflict valida el newBinding real (sobrecarga de 4 argumentos).
/// - SHL-10: Matches(allowExtraShift: true) no ignora Shift cuando el atajo lo requiere.
/// - SHL-11: ShortcutService valida bindings prohibidos y los ignora al cargar de SQLite.
/// </summary>
public sealed class Block6AShellCoreTests : IDisposable
{
    private readonly string _tempDir;

    public Block6AShellCoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "lupas_block6a_tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    private (AppDatabase Db, ShortcutService Shortcuts) CreateShortcutService(string dbName)
    {
        var db = new AppDatabase(Path.Combine(_tempDir, dbName));
        var repo = new ShortcutRepository(db);
        var svc = new ShortcutService(repo);
        svc.Load();
        return (db, svc);
    }

    // ── SHL-08 ──

    [Fact]
    public void LogService_Flush_DoesNotHangUnderDropOldestFloodAndDeleteLog()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "shl08.db"));
        var settingsRepo = new SettingsRepository(db);
        string logPath = Path.Combine(_tempDir, "flood.log");
        var settings = new AppSettings { LogFilePath = logPath };

        using var log = new LogService(settings, settingsRepo);
        for (int i = 0; i < 6000; i++)
            log.Info("Test", $"entry-{i}");

        log.Flush(2000);
        Assert.True(File.Exists(logPath));
        Assert.True(new FileInfo(logPath).Length > 0);

        log.DeleteLog();
        Assert.False(File.Exists(logPath));
    }

    [Fact]
    public async Task LogService_Flush_RacesSafelyWithDispose()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "shl08_race.db"));
        var settingsRepo = new SettingsRepository(db);
        var settings = new AppSettings { LogFilePath = Path.Combine(_tempDir, "race.log") };

        var log = new LogService(settings, settingsRepo);
        var writer = Task.Run(() =>
        {
            for (int i = 0; i < 500; i++)
                log.Info("Race", $"msg-{i}");
        });
        var flusher = Task.Run(() =>
        {
            for (int i = 0; i < 10; i++)
                log.Flush(1000);
        });
        var disposer = Task.Run(async () =>
        {
            await Task.Delay(5);
            log.Dispose();
        });

        await Task.WhenAll(writer, flusher, disposer);
    }

    // ── SHL-09 ──

    [Fact]
    public void ShortcutService_TrySwapConflict_ValidatesNewBindingOverload()
    {
        var (_, svc) = CreateShortcutService("shl09.db");

        // ContextMenu slot 1 usa Shift+F10 por defecto (ámbito LibraryAndExplorer).
        // ToggleSettings usa S (ámbito Global) y ToggleHelp usa F1 (ámbito Global).
        // Intentar intercambiar slot 0 de ToggleSettings con un newBinding que ya choca
        // con ToggleHelp debe fallar (false) aunque el binding actual de conflict no choque.
        var conflict = new ShortcutConflict(ShortcutAction.ExplorerUp, 0, "sc.explorerUp");
        var conflictingNewBinding = svc.GetBinding(ShortcutAction.ToggleHelp, 0);

        bool swapped = svc.TrySwapConflict(ShortcutAction.ToggleSettings, 0, conflictingNewBinding, conflict);
        Assert.False(swapped);
    }

    // ── SHL-10 ──

    [Fact]
    public void ShortcutService_Matches_AllowExtraShift_DoesNotIgnoreRequiredShift()
    {
        var (_, svc) = CreateShortcutService("shl10.db");

        // Binding que REQUIERE Shift: Shift+F10
        svc.SetBinding(ShortcutAction.ToggleHelp, 0, new ShortcutBinding(Key.F10, KeyModifiers.Shift));
        Assert.False(svc.Matches(ShortcutAction.ToggleHelp, Key.F10, KeyModifiers.None, allowExtraShift: true));
        Assert.True(svc.Matches(ShortcutAction.ToggleHelp, Key.F10, KeyModifiers.Shift, allowExtraShift: true));

        // Binding que NO requiere Shift: OemPlus
        svc.SetBinding(ShortcutAction.ToggleHelp, 0, new ShortcutBinding(Key.OemPlus, KeyModifiers.None));
        Assert.True(svc.Matches(ShortcutAction.ToggleHelp, Key.OemPlus, KeyModifiers.None, allowExtraShift: true));
        Assert.True(svc.Matches(ShortcutAction.ToggleHelp, Key.OemPlus, KeyModifiers.Shift, allowExtraShift: true));
        Assert.False(svc.Matches(ShortcutAction.ToggleHelp, Key.OemPlus, KeyModifiers.Shift, allowExtraShift: false));
    }

    // ── SHL-11 ──

    [Fact]
    public void ShortcutService_RejectsDisallowedBindingsOnSetReplaceSwapAndLoad()
    {
        var (db, svc) = CreateShortcutService("shl11.db");

        Assert.Throws<ArgumentException>(() =>
            svc.SetBinding(ShortcutAction.ToggleHelp, 0, new ShortcutBinding(Key.Escape, KeyModifiers.None)));
        Assert.Throws<ArgumentException>(() =>
            svc.SetBinding(ShortcutAction.ToggleHelp, 0, new ShortcutBinding(Key.F4, KeyModifiers.Alt)));
        Assert.Throws<ArgumentException>(() =>
            svc.SetBinding(ShortcutAction.ToggleHelp, 0, new ShortcutBinding(Key.LeftCtrl, KeyModifiers.None)));

        Assert.Throws<ArgumentException>(() =>
            svc.ReplaceConflicts(ShortcutAction.ToggleHelp, 0, new ShortcutBinding(Key.Escape, KeyModifiers.None), []));

        var conflict = new ShortcutConflict(ShortcutAction.ToggleSettings, 0, "sc.settings");
        Assert.False(svc.TrySwapConflict(ShortcutAction.ToggleHelp, 0, new ShortcutBinding(Key.Escape, KeyModifiers.None), conflict));

        // Si un registro prohibido existe previamente en SQLite, Load() debe ignorarlo y conservar el default.
        var repo = new ShortcutRepository(db);
        repo.SaveOverride(ShortcutAction.ToggleHelp, 0, new ShortcutBinding(Key.Escape, KeyModifiers.None));
        var reloaded = new ShortcutService(repo);
        reloaded.Load();
        Assert.Equal(reloaded.GetDefaultBinding(ShortcutAction.ToggleHelp, 0), reloaded.GetBinding(ShortcutAction.ToggleHelp, 0));
    }
}
