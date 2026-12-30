using System.IO;
using Avalonia.Input;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using Xunit;

namespace LupasReader.Tests;

/// <summary>
/// Bloque 16B — Cierre final del catálogo maestro (192/192 = 100 %):
/// SHL-23, SHL-24, SHL-26, SHL-32.
/// </summary>
public sealed class Block16BShellClosingTests
{
    private static string RepoRoot => Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    // ── SHL-23: HiddenControlFocusGuard checks TopLevel visibility ──

    [Fact]
    public void HiddenControlFocusGuard_HandlesNullAndChecksEffectivelyVisible()
    {
        HiddenControlFocusGuard.ClearIfHiddenAndRestore(null);

        string source = File.ReadAllText(Path.Combine(
            RepoRoot, "src", "LupasReader", "Services", "HiddenControlFocusGuard.cs"));
        Assert.Contains("if (!topLevel.IsEffectivelyVisible)", source, StringComparison.Ordinal);
    }

    // ── SHL-24: AppStyles uses :focus-visible with constant BorderThickness ──

    [Fact]
    public void AppStyles_UsesFocusVisibleWithoutBorderThicknessJump()
    {
        string axaml = File.ReadAllText(Path.Combine(
            RepoRoot, "src", "LupasReader", "Styles", "AppStyles.axaml"));

        Assert.Contains("Button.icon-btn:focus-visible", axaml, StringComparison.Ordinal);
        Assert.Contains("Button.tb-icon:focus-visible", axaml, StringComparison.Ordinal);
        Assert.Contains("Button.tb-icon.active:focus-visible", axaml, StringComparison.Ordinal);
        Assert.Contains("Button.primary-btn:focus-visible", axaml, StringComparison.Ordinal);
        Assert.Contains("Button.secondary-btn:focus-visible", axaml, StringComparison.Ordinal);
        Assert.DoesNotContain(":focus\"", axaml, StringComparison.Ordinal);
    }

    // ── SHL-26: Responsive modal heights and EpubMaxWidth range up to 4000 ──

    [Fact]
    public void ModalsAndEpubMaxWidth_RespectResponsiveConstraints()
    {
        string settingsAxaml = File.ReadAllText(Path.Combine(
            RepoRoot, "src", "LupasReader", "Views", "SettingsDrawerView.axaml"));
        string helpAxaml = File.ReadAllText(Path.Combine(
            RepoRoot, "src", "LupasReader", "Views", "HelpDialog.axaml"));

        Assert.Contains("Maximum=\"4000\"", settingsAxaml, StringComparison.Ordinal);
        Assert.DoesNotContain(" Height=\"635\"", settingsAxaml, StringComparison.Ordinal);
        Assert.DoesNotContain(" Height=\"640\"", helpAxaml, StringComparison.Ordinal);
    }

    // ── SHL-32: Magnifier KeyUp respects modifiers via Matches ──

    [Fact]
    public void ShortcutService_MatchesRespectsModifiersForMagnifier()
    {
        string dbPath = Path.Combine(Path.GetTempPath(), $"LupasReader_Block16B_{Guid.NewGuid():N}.db");
        try
        {
            var db = new AppDatabase(dbPath);
            var repo = new ShortcutRepository(db);
            var svc = new ShortcutService(repo);
            svc.SetBinding(ShortcutAction.Magnifier, 0, new ShortcutBinding(Key.Z, KeyModifiers.Control));

            Assert.False(svc.Matches(ShortcutAction.Magnifier, Key.Z, KeyModifiers.None));
            Assert.True(svc.Matches(ShortcutAction.Magnifier, Key.Z, KeyModifiers.Control));
        }
        finally
        {
            try { if (File.Exists(dbPath)) File.Delete(dbPath); } catch { }
        }
    }
}
