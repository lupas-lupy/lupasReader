using Avalonia.Input;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using Xunit;

namespace LupasReader.Tests;

public sealed class ShortcutTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;

    public ShortcutTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "LupasReader_ShortcutTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "test.db");
    }

    public void Dispose()
    {
        AppDatabase.DeleteDatabaseFiles(_dbPath);
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    private ShortcutService CreateService()
    {
        var db = new AppDatabase(_dbPath);
        var repo = new ShortcutRepository(db);
        return new ShortcutService(repo);
    }

    [Fact]
    public void Defaults_LoadAndMatchExpectedBindings()
    {
        var svc = CreateService();

        Assert.True(svc.Matches(ShortcutAction.NextPage, Key.Right, KeyModifiers.None));
        Assert.True(svc.Matches(ShortcutAction.NextPage, Key.PageDown, KeyModifiers.None));
        Assert.True(svc.Matches(ShortcutAction.NextPage, Key.Space, KeyModifiers.None));
        Assert.True(svc.Matches(ShortcutAction.RotatePage, Key.R, KeyModifiers.Shift));
        Assert.True(svc.Matches(ShortcutAction.RotateComic, Key.R, KeyModifiers.None));
        Assert.False(svc.Matches(ShortcutAction.RotateComic, Key.R, KeyModifiers.Shift));
        Assert.True(svc.Matches(ShortcutAction.SwitchTab, Key.Tab, KeyModifiers.Control | KeyModifiers.Shift, allowExtraShift: true));
        Assert.False(svc.HasAnyCustomShortcuts);
    }

    [Fact]
    public void SetBinding_PersistsAcrossInstances()
    {
        var svc1 = CreateService();
        var custom = new ShortcutBinding(Key.N, KeyModifiers.Control | KeyModifiers.Alt);
        svc1.SetBinding(ShortcutAction.ToggleOcr, 0, custom);

        Assert.True(svc1.IsModified(ShortcutAction.ToggleOcr, 0));
        Assert.True(svc1.HasAnyCustomShortcuts);

        var svc2 = CreateService();
        Assert.Equal(custom, svc2.GetBinding(ShortcutAction.ToggleOcr, 0));
        Assert.True(svc2.Matches(ShortcutAction.ToggleOcr, Key.N, KeyModifiers.Control | KeyModifiers.Alt));
        Assert.False(svc2.Matches(ShortcutAction.ToggleOcr, Key.C, KeyModifiers.None));
    }

    [Fact]
    public void FindConflict_RespectsScopeOverlap()
    {
        var svc = CreateService();

        // ComicReader vs ComicReader (overlaps)
        var conflict = svc.FindConflict(ShortcutAction.ToggleOcr, 0, new ShortcutBinding(Key.Z));
        Assert.NotNull(conflict);
        Assert.Equal(ShortcutAction.Magnifier, conflict!.Action);

        // Global vs ComicReader (overlaps)
        var globalConflict = svc.FindConflict(ShortcutAction.ToggleOcr, 0, new ShortcutBinding(Key.F11));
        Assert.NotNull(globalConflict);
        Assert.Equal(ShortcutAction.ToggleFullscreen, globalConflict!.Action);

        // Explorer-only vs ComicReader-only (does not overlap)
        var noConflict = svc.FindConflict(ShortcutAction.ExplorerRefresh, 0, new ShortcutBinding(Key.Z));
        Assert.Null(noConflict);
    }

    [Fact]
    public void ReplaceConflict_UnbindsOldActionAndAssignsNew()
    {
        var svc = CreateService();
        var target = new ShortcutBinding(Key.Z);
        var conflict = svc.FindConflict(ShortcutAction.ToggleOcr, 0, target);
        Assert.NotNull(conflict);

        svc.ReplaceConflict(ShortcutAction.ToggleOcr, 0, target, conflict!);

        Assert.Equal(target, svc.GetBinding(ShortcutAction.ToggleOcr, 0));
        Assert.True(svc.GetBinding(ShortcutAction.Magnifier, 0).IsEmpty);

        var reloaded = CreateService();
        Assert.Equal(target, reloaded.GetBinding(ShortcutAction.ToggleOcr, 0));
        Assert.True(reloaded.GetBinding(ShortcutAction.Magnifier, 0).IsEmpty);
    }

    [Fact]
    public void SwapConflict_ExchangesBothBindingsAndPersists()
    {
        var svc = CreateService();
        var oldOcr = svc.GetBinding(ShortcutAction.ToggleOcr, 0);
        var magKey = svc.GetBinding(ShortcutAction.Magnifier, 0);
        var conflict = svc.FindConflict(ShortcutAction.ToggleOcr, 0, magKey);
        Assert.NotNull(conflict);

        svc.SwapConflict(ShortcutAction.ToggleOcr, 0, magKey, conflict!);

        Assert.Equal(magKey, svc.GetBinding(ShortcutAction.ToggleOcr, 0));
        Assert.Equal(oldOcr, svc.GetBinding(ShortcutAction.Magnifier, 0));

        var reloaded = CreateService();
        Assert.Equal(magKey, reloaded.GetBinding(ShortcutAction.ToggleOcr, 0));
        Assert.Equal(oldOcr, reloaded.GetBinding(ShortcutAction.Magnifier, 0));
    }

    [Fact]
    public void ResetActionAndResetAll_RestoreDefaultsAndClearOverrides()
    {
        var svc = CreateService();
        svc.SetBinding(ShortcutAction.ToggleOcr, 0, new ShortcutBinding(Key.K));
        svc.SetBinding(ShortcutAction.Magnifier, 0, new ShortcutBinding(Key.Q));

        svc.ResetAction(ShortcutAction.ToggleOcr);
        Assert.Equal(new ShortcutBinding(Key.C), svc.GetBinding(ShortcutAction.ToggleOcr, 0));
        Assert.Equal(new ShortcutBinding(Key.Q), svc.GetBinding(ShortcutAction.Magnifier, 0));

        svc.ResetAll();
        Assert.Equal(new ShortcutBinding(Key.Z), svc.GetBinding(ShortcutAction.Magnifier, 0));
        Assert.False(svc.HasAnyCustomShortcuts);

        var reloaded = CreateService();
        Assert.False(reloaded.HasAnyCustomShortcuts);
    }

    [Fact]
    public void FormatBinding_FormatsModifiersAndSpecialKeys()
    {
        var loc = new LocalizationService();
        loc.SetLanguage("es");

        Assert.Equal("Ctrl + →", ShortcutService.FormatBinding(new ShortcutBinding(Key.Right, KeyModifiers.Control), loc));
        Assert.Equal("Shift + R", ShortcutService.FormatBinding(new ShortcutBinding(Key.R, KeyModifiers.Shift), loc));
        Assert.Equal(loc["key.space"], ShortcutService.FormatBinding(new ShortcutBinding(Key.Space), loc));
        Assert.Equal(loc["help.unbound"], ShortcutService.FormatBinding(ShortcutBinding.Empty, loc));
    }
}
