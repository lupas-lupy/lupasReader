using Avalonia.Input;
using LupasReader.Data;
using LupasReader.Models;

namespace LupasReader.Services;

public sealed class ShortcutService
{
    private readonly ShortcutRepository _repo;
    private readonly Dictionary<ShortcutAction, ShortcutDefinition> _definitionsByAction;
    private readonly Dictionary<(ShortcutAction Action, int Slot), ShortcutBinding> _activeBindings = new();

    public IReadOnlyList<ShortcutDefinition> Definitions { get; }

    public event Action? ShortcutsChanged;

    public ShortcutService(ShortcutRepository repo)
    {
        _repo = repo;
        Definitions = BuildCatalog();
        _definitionsByAction = Definitions.ToDictionary(d => d.Action);
        Load();
    }

    private static IReadOnlyList<ShortcutDefinition> BuildCatalog() =>
    [
        // Navigation
        new(ShortcutAction.NextPage, ShortcutCategory.Navigation, ShortcutScope.Readers, "sc.nextPage",
            [new(Key.Right), new(Key.PageDown), new(Key.Space)]),
        new(ShortcutAction.PrevPage, ShortcutCategory.Navigation, ShortcutScope.Readers, "sc.prevPage",
            [new(Key.Left), new(Key.PageUp), new(Key.Back)]),
        new(ShortcutAction.FirstPage, ShortcutCategory.Navigation, ShortcutScope.Readers, "nav.first",
            [new(Key.Home)]),
        new(ShortcutAction.LastPage, ShortcutCategory.Navigation, ShortcutScope.Readers, "nav.last",
            [new(Key.End)]),
        new(ShortcutAction.NextComic, ShortcutCategory.Navigation, ShortcutScope.Readers, "sc.nextComic",
            [new(Key.Right, KeyModifiers.Control)]),
        new(ShortcutAction.PrevComic, ShortcutCategory.Navigation, ShortcutScope.Readers, "sc.prevComic",
            [new(Key.Left, KeyModifiers.Control)]),
        new(ShortcutAction.ToggleBookmark, ShortcutCategory.Navigation, ShortcutScope.Readers, "sc.bookmark",
            [new(Key.D, KeyModifiers.Control)]),
        new(ShortcutAction.SearchEbook, ShortcutCategory.Navigation, ShortcutScope.EpubReader, "sc.searchEbook",
            [new(Key.F, KeyModifiers.Control)]),
        new(ShortcutAction.ScrollUp, ShortcutCategory.Navigation, ShortcutScope.ComicReader, "sc.scrollUp",
            [new(Key.Up)]),
        new(ShortcutAction.ScrollDown, ShortcutCategory.Navigation, ShortcutScope.ComicReader, "sc.scrollDown",
            [new(Key.Down)]),

        // View & Zoom
        new(ShortcutAction.CycleViewMode, ShortcutCategory.ViewAndZoom, ShortcutScope.ComicReader, "sc.cycleView",
            [new(Key.D)]),
        new(ShortcutAction.CycleFitMode, ShortcutCategory.ViewAndZoom, ShortcutScope.ComicReader, "sc.cycleFit",
            [new(Key.F)]),
        new(ShortcutAction.WebtoonMode, ShortcutCategory.ViewAndZoom, ShortcutScope.ComicReader, "sc.webtoon",
            [new(Key.W)]),
        new(ShortcutAction.MangaMode, ShortcutCategory.ViewAndZoom, ShortcutScope.ComicReader, "sc.manga",
            [new(Key.M)]),
        new(ShortcutAction.ToggleThumbsOrToc, ShortcutCategory.ViewAndZoom, ShortcutScope.ComicReader | ShortcutScope.EpubReader | ShortcutScope.Explorer, "sc.thumbs",
            [new(Key.T)]),
        new(ShortcutAction.ZoomIn, ShortcutCategory.ViewAndZoom, ShortcutScope.Readers, "sc.zoomIn",
            [new(Key.OemPlus), new(Key.Add)]),
        new(ShortcutAction.ZoomOut, ShortcutCategory.ViewAndZoom, ShortcutScope.Readers, "sc.zoomOut",
            [new(Key.OemMinus), new(Key.Subtract)]),
        new(ShortcutAction.ZoomReset, ShortcutCategory.ViewAndZoom, ShortcutScope.ComicReader, "sc.zoomReset",
            [new(Key.D0), new(Key.NumPad0)]),
        new(ShortcutAction.Magnifier, ShortcutCategory.ViewAndZoom, ShortcutScope.ComicReader, "sc.magnifier",
            [new(Key.Z)], IsHoldKey: true),
        new(ShortcutAction.ToggleGuidedView, ShortcutCategory.ViewAndZoom, ShortcutScope.ComicReader, "sc.guidedView",
            [new(Key.G)]),
        new(ShortcutAction.ToggleBars, ShortcutCategory.ViewAndZoom, ShortcutScope.Readers, "sc.bars",
            [new(Key.H)]),
        new(ShortcutAction.ToggleFullscreen, ShortcutCategory.ViewAndZoom, ShortcutScope.Global, "sc.fullscreen",
            [new(Key.F11)]),

        // Image
        new(ShortcutAction.ToggleAutoLevels, ShortcutCategory.Image, ShortcutScope.ComicReader, "image.autoLevels",
            [new(Key.A)]),
        new(ShortcutAction.RotateComic, ShortcutCategory.Image, ShortcutScope.ComicReader, "sc.rotate",
            [new(Key.R)]),
        new(ShortcutAction.RotatePage, ShortcutCategory.Image, ShortcutScope.ComicReader, "sc.rotatePage",
            [new(Key.R, KeyModifiers.Shift)]),
        new(ShortcutAction.ToggleEffectsOrOptions, ShortcutCategory.Image, ShortcutScope.Readers, "sc.effectsOrOptions",
            [new(Key.E)]),
        new(ShortcutAction.ToggleEbookJustify, ShortcutCategory.Image, ShortcutScope.EpubReader, "sc.ebookJustify",
            [new(Key.J)]),
        new(ShortcutAction.PreviewOriginal, ShortcutCategory.Image, ShortcutScope.ComicReader, "sc.previewOriginal",
            [new(Key.O)], IsHoldKey: true),
        new(ShortcutAction.ToggleOcr, ShortcutCategory.Image, ShortcutScope.ComicReader, "sc.ocr",
            [new(Key.C)]),

        // General
        new(ShortcutAction.ToggleSettings, ShortcutCategory.General, ShortcutScope.Global, "sc.toggleSettings",
            [new(Key.S)]),
        new(ShortcutAction.ToggleHelp, ShortcutCategory.General, ShortcutScope.Global, "sc.toggleHelp",
            [new(Key.F1)]),
        new(ShortcutAction.OpenExplorer, ShortcutCategory.General, ShortcutScope.ComicReader | ShortcutScope.EpubReader | ShortcutScope.Library, "sc.openExplorer",
            [new(Key.L)]),
        new(ShortcutAction.ToggleMetadata, ShortcutCategory.General, ShortcutScope.ComicReader, "sc.metadata",
            [new(Key.I)]),
        new(ShortcutAction.OpenFile, ShortcutCategory.General, ShortcutScope.Global, "file.open",
            [new(Key.O, KeyModifiers.Control)]),
        new(ShortcutAction.NewTab, ShortcutCategory.General, ShortcutScope.Global, "sc.newTab",
            [new(Key.T, KeyModifiers.Control)]),
        new(ShortcutAction.CloseTab, ShortcutCategory.General, ShortcutScope.Global, "sc.closeTab",
            [new(Key.W, KeyModifiers.Control)]),
        new(ShortcutAction.SwitchTab, ShortcutCategory.General, ShortcutScope.Global, "sc.switchTab",
            [new(Key.Tab, KeyModifiers.Control)]),
        new(ShortcutAction.CopyEbookText, ShortcutCategory.General, ShortcutScope.EpubReader, "sc.copyEbook",
            [new(Key.C, KeyModifiers.Control), new(Key.Insert, KeyModifiers.Control)]),

        // Library / Explorer
        new(ShortcutAction.PasteClipboard, ShortcutCategory.LibraryExplorer, ShortcutScope.Library, "sc.pasteClipboard",
            [new(Key.V, KeyModifiers.Control), new(Key.Insert, KeyModifiers.Shift)]),
        new(ShortcutAction.SelectAll, ShortcutCategory.LibraryExplorer, ShortcutScope.LibraryAndExplorer, "sc.selectAll",
            [new(Key.A, KeyModifiers.Control)]),
        new(ShortcutAction.CardScaleUp, ShortcutCategory.LibraryExplorer, ShortcutScope.LibraryAndExplorer, "sc.cardScaleUp",
            [new(Key.OemPlus, KeyModifiers.Control), new(Key.Add, KeyModifiers.Control)]),
        new(ShortcutAction.CardScaleDown, ShortcutCategory.LibraryExplorer, ShortcutScope.LibraryAndExplorer, "sc.cardScaleDown",
            [new(Key.OemMinus, KeyModifiers.Control), new(Key.Subtract, KeyModifiers.Control)]),
        new(ShortcutAction.ExplorerRefresh, ShortcutCategory.LibraryExplorer, ShortcutScope.Explorer, "sc.explorerRefresh",
            [new(Key.F5)]),
        new(ShortcutAction.ExplorerBack, ShortcutCategory.LibraryExplorer, ShortcutScope.Explorer, "sc.explorerBack",
            [new(Key.Left, KeyModifiers.Alt)]),
        new(ShortcutAction.ExplorerForward, ShortcutCategory.LibraryExplorer, ShortcutScope.Explorer, "sc.explorerForward",
            [new(Key.Right, KeyModifiers.Alt)]),
        new(ShortcutAction.ExplorerUp, ShortcutCategory.LibraryExplorer, ShortcutScope.LibraryAndExplorer, "sc.explorerUp",
            [new(Key.Up, KeyModifiers.Alt), new(Key.Back)]),
        new(ShortcutAction.ContextMenu, ShortcutCategory.LibraryExplorer, ShortcutScope.LibraryAndExplorer, "sc.contextMenu",
            [new(Key.Apps), new(Key.F10, KeyModifiers.Shift)])
    ];

    public void Load()
    {
        _activeBindings.Clear();
        foreach (var def in Definitions)
        {
            for (int i = 0; i < def.Defaults.Length; i++)
                _activeBindings[(def.Action, i)] = def.Defaults[i].Normalized();
        }

        var overrides = _repo.LoadOverrides();
        foreach (var ((actionId, slot), binding) in overrides)
        {
            if (Enum.TryParse<ShortcutAction>(actionId, ignoreCase: true, out var action) &&
                _definitionsByAction.TryGetValue(action, out var def) &&
                slot >= 0 && slot < def.Defaults.Length)
            {
                var norm = binding.Normalized();
                // SHL-11: ignorar overrides prohibidos heredados de SQLite (Escape, Alt+F4, solo modificador).
                if (!norm.IsEmpty && IsDisallowedBinding(norm.Key, norm.Modifiers))
                    continue;
                _activeBindings[(action, slot)] = norm;
            }
        }
    }

    public ShortcutDefinition GetDefinition(ShortcutAction action) => _definitionsByAction[action];

    public IReadOnlyList<ShortcutDefinition> GetByCategory(ShortcutCategory category)
        => Definitions.Where(d => d.Category == category).ToList();

    public ShortcutBinding GetBinding(ShortcutAction action, int slot = 0)
        => _activeBindings.TryGetValue((action, slot), out var b) ? b : ShortcutBinding.Empty;

    public ShortcutBinding GetDefaultBinding(ShortcutAction action, int slot = 0)
    {
        var def = _definitionsByAction[action];
        return slot >= 0 && slot < def.Defaults.Length ? def.Defaults[slot].Normalized() : ShortcutBinding.Empty;
    }

    public int GetSlotCount(ShortcutAction action) => _definitionsByAction[action].Defaults.Length;

    public static KeyModifiers NormalizeModifiers(KeyModifiers mods)
        => mods & ShortcutBinding.SupportedModifiers;

    public static bool IsModifierOnlyKey(Key key) => key is
        Key.None or
        Key.LeftCtrl or Key.RightCtrl or
        Key.LeftShift or Key.RightShift or
        Key.LeftAlt or Key.RightAlt or
        Key.LWin or Key.RWin or
        Key.System;

    public static bool IsDisallowedBinding(Key key, KeyModifiers mods)
    {
        if (IsModifierOnlyKey(key)) return true;
        var norm = NormalizeModifiers(mods);
        if (key == Key.Escape) return true;
        if (key == Key.F4 && norm == KeyModifiers.Alt) return true;
        return false;
    }

    public bool Matches(ShortcutAction action, KeyEventArgs e, bool allowExtraShift = false)
        => Matches(action, e.Key, e.KeyModifiers, allowExtraShift);

    public bool Matches(ShortcutAction action, Key key, KeyModifiers modifiers, bool allowExtraShift = false)
    {
        if (key == Key.None) return false;
        var normMods = NormalizeModifiers(modifiers);
        int count = GetSlotCount(action);
        for (int i = 0; i < count; i++)
        {
            var binding = GetBinding(action, i);
            if (binding.IsEmpty) continue;
            if (binding.Key != key) continue;
            if (binding.Modifiers == normMods) return true;
            // SHL-10: allowExtraShift solo permite Shift ADICIONAL cuando el atajo NO lo requiere.
            if (allowExtraShift &&
                !binding.Modifiers.HasFlag(KeyModifiers.Shift) &&
                (normMods & ~KeyModifiers.Shift) == binding.Modifiers)
                return true;
        }
        return false;
    }

    public bool MatchesKey(ShortcutAction action, Key key)
    {
        if (key == Key.None) return false;
        int count = GetSlotCount(action);
        for (int i = 0; i < count; i++)
        {
            var binding = GetBinding(action, i);
            if (!binding.IsEmpty && binding.Key == key)
                return true;
        }
        return false;
    }

    public IReadOnlyList<ShortcutConflict> FindConflicts(ShortcutAction targetAction, int targetSlot, ShortcutBinding candidate)
    {
        var norm = candidate.Normalized();
        if (norm.IsEmpty) return [];

        var conflicts = new List<ShortcutConflict>();
        var targetDef = _definitionsByAction[targetAction];
        foreach (var def in Definitions)
        {
            bool scopesOverlap = (def.Scope & targetDef.Scope) != 0;
            if (!scopesOverlap) continue;

            for (int slot = 0; slot < def.Defaults.Length; slot++)
            {
                if (def.Action == targetAction && slot == targetSlot) continue;
                var existing = GetBinding(def.Action, slot);
                if (!existing.IsEmpty && existing.Key == norm.Key && existing.Modifiers == norm.Modifiers)
                    conflicts.Add(new ShortcutConflict(def.Action, slot, def.LocKey));
            }
        }
        return conflicts;
    }

    public ShortcutConflict? FindConflict(ShortcutAction targetAction, int targetSlot, ShortcutBinding candidate)
        => FindConflicts(targetAction, targetSlot, candidate).FirstOrDefault();

    public bool CanSwapConflict(ShortcutAction targetAction, int targetSlot, ShortcutBinding newBinding, ShortcutConflict conflict)
    {
        var normNew = newBinding.Normalized();
        if (!normNew.IsEmpty && IsDisallowedBinding(normNew.Key, normNew.Modifiers))
            return false;

        var oldTarget = GetBinding(targetAction, targetSlot).Normalized();
        if (HasOtherConflict(conflict.Action, conflict.Slot, oldTarget, targetAction, targetSlot))
            return false;

        if (HasOtherConflict(targetAction, targetSlot, normNew, conflict.Action, conflict.Slot))
            return false;

        return true;
    }

    public bool CanSwapConflict(ShortcutAction targetAction, int targetSlot, ShortcutConflict conflict)
        => CanSwapConflict(targetAction, targetSlot, GetBinding(conflict.Action, conflict.Slot), conflict);

    private bool HasOtherConflict(
        ShortcutAction dstAction,
        int dstSlot,
        ShortcutBinding candidate,
        ShortcutAction excludedAction,
        int excludedSlot)
    {
        if (candidate.IsEmpty) return false;
        var dstDef = _definitionsByAction[dstAction];
        foreach (var def in Definitions)
        {
            if ((def.Scope & dstDef.Scope) == 0) continue;
            for (int slot = 0; slot < def.Defaults.Length; slot++)
            {
                if (def.Action == dstAction && slot == dstSlot) continue;
                if (def.Action == excludedAction && slot == excludedSlot) continue;
                var existing = GetBinding(def.Action, slot);
                if (!existing.IsEmpty && existing.Key == candidate.Key && existing.Modifiers == candidate.Modifiers)
                    return true;
            }
        }
        return false;
    }

    private static void ValidateAllowedBinding(ShortcutBinding norm)
    {
        if (!norm.IsEmpty && IsDisallowedBinding(norm.Key, norm.Modifiers))
            throw new ArgumentException($"Disallowed shortcut binding: {norm}", nameof(norm));
    }

    public void SetBinding(ShortcutAction action, int slot, ShortcutBinding binding)
    {
        var norm = binding.Normalized();
        ValidateAllowedBinding(norm);
        SetBindingInternal(action, slot, norm);
        ShortcutsChanged?.Invoke();
    }

    public void ReplaceConflict(ShortcutAction targetAction, int targetSlot, ShortcutBinding newBinding, ShortcutConflict conflict)
        => ReplaceConflicts(targetAction, targetSlot, newBinding, [conflict]);

    public void ReplaceConflicts(ShortcutAction targetAction, int targetSlot, ShortcutBinding newBinding, IReadOnlyList<ShortcutConflict> conflicts)
    {
        var norm = newBinding.Normalized();
        ValidateAllowedBinding(norm);
        var updates = new List<(ShortcutAction Action, int Slot, ShortcutBinding Binding)>(conflicts.Count + 1);
        foreach (var conflict in conflicts)
            updates.Add((conflict.Action, conflict.Slot, ShortcutBinding.Empty));
        updates.Add((targetAction, targetSlot, norm));
        ApplyBindingsTransaction(updates);
        ShortcutsChanged?.Invoke();
    }

    public bool TrySwapConflict(ShortcutAction targetAction, int targetSlot, ShortcutBinding newBinding, ShortcutConflict conflict)
    {
        // SHL-09: validar el newBinding real con la sobrecarga de 4 parámetros.
        if (!CanSwapConflict(targetAction, targetSlot, newBinding, conflict))
            return false;

        var norm = newBinding.Normalized();
        var oldTarget = GetBinding(targetAction, targetSlot);
        ApplyBindingsTransaction([
            (conflict.Action, conflict.Slot, oldTarget),
            (targetAction, targetSlot, norm)
        ]);
        ShortcutsChanged?.Invoke();
        return true;
    }

    public void SwapConflict(ShortcutAction targetAction, int targetSlot, ShortcutBinding newBinding, ShortcutConflict conflict)
    {
        if (!TrySwapConflict(targetAction, targetSlot, newBinding, conflict))
            ReplaceConflict(targetAction, targetSlot, newBinding, conflict);
    }

    private void ApplyBindingsTransaction(IReadOnlyList<(ShortcutAction Action, int Slot, ShortcutBinding Binding)> updates)
    {
        var validUpdates = new List<(ShortcutAction Action, int Slot, ShortcutBinding Norm)>(updates.Count);
        var repoChanges = new List<(ShortcutAction Action, int Slot, ShortcutBinding? BindingOrDelete)>(updates.Count);
        foreach (var (action, slot, rawBinding) in updates)
        {
            var def = _definitionsByAction[action];
            if (slot < 0 || slot >= def.Defaults.Length) continue;
            var norm = rawBinding.Normalized();
            ValidateAllowedBinding(norm);
            validUpdates.Add((action, slot, norm));
            var defaultBinding = def.Defaults[slot].Normalized();
            repoChanges.Add((action, slot, norm == defaultBinding ? null : norm));
        }
        // SHL-11: persistir en SQLite ANTES de mutar memoria para mantenerlos sincronizados.
        _repo.ApplyChanges(repoChanges);
        foreach (var (action, slot, norm) in validUpdates)
            _activeBindings[(action, slot)] = norm;
    }

    private void SetBindingInternal(ShortcutAction action, int slot, ShortcutBinding norm)
    {
        var def = _definitionsByAction[action];
        if (slot < 0 || slot >= def.Defaults.Length) return;

        var defaultBinding = def.Defaults[slot].Normalized();
        if (norm == defaultBinding)
            _repo.DeleteOverride(action, slot);
        else
            _repo.SaveOverride(action, slot, norm);
        _activeBindings[(action, slot)] = norm;
    }

    public void ResetAction(ShortcutAction action)
    {
        var def = _definitionsByAction[action];
        _repo.DeleteOverridesForAction(action);
        for (int i = 0; i < def.Defaults.Length; i++)
            _activeBindings[(action, i)] = def.Defaults[i].Normalized();
        ShortcutsChanged?.Invoke();
    }

    public void ResetAll()
    {
        _repo.ResetAll();
        foreach (var def in Definitions)
        {
            for (int i = 0; i < def.Defaults.Length; i++)
                _activeBindings[(def.Action, i)] = def.Defaults[i].Normalized();
        }
        ShortcutsChanged?.Invoke();
    }

    public bool IsModified(ShortcutAction action, int slot)
        => GetBinding(action, slot) != GetDefaultBinding(action, slot);

    public bool IsActionModified(ShortcutAction action)
    {
        int count = GetSlotCount(action);
        for (int i = 0; i < count; i++)
        {
            if (IsModified(action, i)) return true;
        }
        return false;
    }

    public bool HasAnyCustomShortcuts
    {
        get
        {
            foreach (var def in Definitions)
            {
                if (IsActionModified(def.Action)) return true;
            }
            return false;
        }
    }

    public static string FormatBinding(ShortcutBinding binding, LocalizationService loc)
    {
        var norm = binding.Normalized();
        if (norm.IsEmpty) return loc["help.unbound"];

        var parts = new List<string>(4);
        if (norm.Modifiers.HasFlag(KeyModifiers.Control)) parts.Add("Ctrl");
        if (norm.Modifiers.HasFlag(KeyModifiers.Alt)) parts.Add("Alt");
        if (norm.Modifiers.HasFlag(KeyModifiers.Shift)) parts.Add("Shift");
        parts.Add(FormatKey(norm.Key, loc));
        return string.Join(" + ", parts);
    }

    public static string FormatKey(Key key, LocalizationService loc) => key switch
    {
        Key.Right => "→",
        Key.Left => "←",
        Key.Up => "↑",
        Key.Down => "↓",
        Key.PageDown => loc["key.pageDown"],
        Key.PageUp => loc["key.pageUp"],
        Key.Space => loc["key.space"],
        Key.Back => loc["key.backspace"],
        Key.Home => loc["key.home"],
        Key.End => loc["key.end"],
        Key.Tab => loc["key.tab"],
        Key.Enter or Key.Return => loc["key.enter"],
        Key.Insert => loc["key.insert"],
        Key.Delete => loc["key.delete"],
        Key.Apps => loc["key.apps"],
        Key.Escape => "Esc",
        Key.OemPlus => "+",
        Key.Add => $"{loc["key.numpad"]} +",
        Key.OemMinus => "−",
        Key.Subtract => $"{loc["key.numpad"]} −",
        Key.D0 => "0",
        Key.D1 => "1",
        Key.D2 => "2",
        Key.D3 => "3",
        Key.D4 => "4",
        Key.D5 => "5",
        Key.D6 => "6",
        Key.D7 => "7",
        Key.D8 => "8",
        Key.D9 => "9",
        Key.NumPad0 => $"{loc["key.numpad"]} 0",
        Key.NumPad1 => $"{loc["key.numpad"]} 1",
        Key.NumPad2 => $"{loc["key.numpad"]} 2",
        Key.NumPad3 => $"{loc["key.numpad"]} 3",
        Key.NumPad4 => $"{loc["key.numpad"]} 4",
        Key.NumPad5 => $"{loc["key.numpad"]} 5",
        Key.NumPad6 => $"{loc["key.numpad"]} 6",
        Key.NumPad7 => $"{loc["key.numpad"]} 7",
        Key.NumPad8 => $"{loc["key.numpad"]} 8",
        Key.NumPad9 => $"{loc["key.numpad"]} 9",
        Key.OemComma => ",",
        Key.OemPeriod => ".",
        Key.OemQuestion => "?",
        Key.OemSemicolon => ";",
        Key.OemQuotes => "'",
        Key.OemOpenBrackets => "[",
        Key.OemCloseBrackets => "]",
        Key.OemBackslash or Key.OemPipe => "\\",
        Key.OemTilde => "~",
        _ => key.ToString()
    };
}
