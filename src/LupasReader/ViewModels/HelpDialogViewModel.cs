using System.Collections.ObjectModel;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;

namespace LupasReader.ViewModels;

public sealed partial class ShortcutSlotViewModel : ObservableObject
{
    public ShortcutAction Action { get; }
    public int Slot { get; }
    public LocalizationService Loc { get; }

    [ObservableProperty] private string _displayText = string.Empty;
    [ObservableProperty] private bool _isCapturing;
    [ObservableProperty] private bool _isModified;
    [ObservableProperty] private bool _isUnbound;

    public IRelayCommand StartCaptureCommand { get; }

    public ShortcutSlotViewModel(
        ShortcutAction action,
        int slot,
        string displayText,
        bool isModified,
        bool isUnbound,
        LocalizationService loc,
        Action<ShortcutSlotViewModel> onStartCapture)
    {
        Action = action;
        Slot = slot;
        _displayText = displayText;
        _isModified = isModified;
        _isUnbound = isUnbound;
        Loc = loc;
        StartCaptureCommand = new RelayCommand(() => onStartCapture(this));
    }
}

public sealed partial class ShortcutRowViewModel : ObservableObject
{
    public string Description { get; }
    public bool IsConfigurable { get; }
    public string StaticBadgeText { get; }
    public ShortcutAction? Action { get; }
    public ObservableCollection<ShortcutSlotViewModel> Slots { get; } = new();
    public bool IsModified { get; }
    public IRelayCommand? ResetCommand { get; }
    public LocalizationService Loc { get; }

    public ShortcutRowViewModel(
        string description,
        bool isConfigurable,
        string staticBadgeText,
        ShortcutAction? action,
        bool isModified,
        LocalizationService loc,
        Action<ShortcutAction>? onReset)
    {
        Description = description;
        IsConfigurable = isConfigurable;
        StaticBadgeText = staticBadgeText;
        Action = action;
        IsModified = isModified;
        Loc = loc;
        if (action.HasValue && onReset is not null)
            ResetCommand = new RelayCommand(() => onReset(action.Value));
    }
}

public sealed partial class HelpDialogViewModel : ViewModelBase
{
    private readonly AppDatabase _db;
    private readonly ShortcutService _shortcuts;

    private ShortcutSlotViewModel? _capturingSlot;
    private ShortcutAction? _pendingAction;
    private int _pendingSlot;
    private ShortcutBinding _pendingBinding;
    private IReadOnlyList<ShortcutConflict> _pendingConflicts = [];
    [ObservableProperty] private bool _canSwapConflict = true;

    public LocalizationService Loc { get; }
    public ShortcutService Shortcuts => _shortcuts;

    public ObservableCollection<ShortcutRowViewModel> ActiveTabRows { get; } = new();

    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private string _databaseSizeText = "0 MB";

    public string VersionText { get; } = BuildVersionText();

    private static string BuildVersionText()
    {
        var ver = Assembly.GetExecutingAssembly().GetName().Version;
        string verStr = ver is not null
            ? $"{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)}"
            : "1.0.0";
        return $"{verStr} ({RuntimeInformation.FrameworkDescription})";
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNavTab))]
    [NotifyPropertyChangedFor(nameof(IsViewTab))]
    [NotifyPropertyChangedFor(nameof(IsImageTab))]
    [NotifyPropertyChangedFor(nameof(IsGeneralTab))]
    [NotifyPropertyChangedFor(nameof(IsLibraryExplorerTab))]
    [NotifyPropertyChangedFor(nameof(IsAboutTab))]
    [NotifyPropertyChangedFor(nameof(IsShortcutTab))]
    private int _selectedTabIndex;

    [ObservableProperty] private bool _isCapturingShortcut;
    [ObservableProperty] private bool _hasConflict;
    [ObservableProperty] private string _conflictMessage = string.Empty;
    [ObservableProperty] private bool _hasCustomShortcuts;

    public bool IsNavTab => SelectedTabIndex == 0;
    public bool IsViewTab => SelectedTabIndex == 1;
    public bool IsImageTab => SelectedTabIndex == 2;
    public bool IsGeneralTab => SelectedTabIndex == 3;
    public bool IsLibraryExplorerTab => SelectedTabIndex == 4;
    public bool IsAboutTab => SelectedTabIndex == 5;
    public bool IsShortcutTab => SelectedTabIndex is >= 0 and <= 4;

    public HelpDialogViewModel(LocalizationService loc, AppDatabase db, ShortcutService shortcuts)
    {
        Loc = loc;
        _db = db;
        _shortcuts = shortcuts;

        _shortcuts.ShortcutsChanged += OnShortcutsChanged;
        Loc.PropertyChanged += (_, _) => RebuildActiveTabRows();
        RefreshCustomFlag();
        RebuildActiveTabRows();
    }

    partial void OnSelectedTabIndexChanged(int value)
    {
        CancelCapture();
        CancelConflict();
        RebuildActiveTabRows();
    }

    [RelayCommand]
    public void Open()
    {
        double mb = _db.GetDatabaseSizeMb();
        DatabaseSizeText = string.Format(CultureInfo.CurrentCulture, "{0:0.##} MB", mb);
        RefreshCustomFlag();
        RebuildActiveTabRows();
        IsOpen = true;
    }

    public void OpenTab(int tabIndex)
    {
        SelectedTabIndex = Math.Clamp(tabIndex, 0, 5);
        Open();
    }

    [RelayCommand]
    public void Close()
    {
        CancelCapture();
        CancelConflict();
        IsOpen = false;
    }

    [RelayCommand]
    private void SelectTab(string indexStr)
    {
        if (int.TryParse(indexStr, out int idx))
            SelectedTabIndex = Math.Clamp(idx, 0, 5);
    }

    private void OnShortcutsChanged()
    {
        RefreshCustomFlag();
        RebuildActiveTabRows();
    }

    private void RefreshCustomFlag()
        => HasCustomShortcuts = _shortcuts.HasAnyCustomShortcuts;

    private void StartCapture(ShortcutSlotViewModel slotVm)
    {
        CancelConflict();
        if (_capturingSlot == slotVm)
        {
            CancelCapture();
            return;
        }

        CancelCapture();
        _capturingSlot = slotVm;
        slotVm.IsCapturing = true;
        slotVm.DisplayText = Loc["help.pressKey"];
        IsCapturingShortcut = true;
    }

    public void CancelCapture()
    {
        if (_capturingSlot is not null)
        {
            var binding = _shortcuts.GetBinding(_capturingSlot.Action, _capturingSlot.Slot);
            _capturingSlot.IsCapturing = false;
            _capturingSlot.DisplayText = ShortcutService.FormatBinding(binding, Loc);
            _capturingSlot.IsUnbound = binding.IsEmpty;
            _capturingSlot = null;
        }
        IsCapturingShortcut = false;
    }

    public bool HandleCapturedKey(KeyEventArgs e)
    {
        if (!IsCapturingShortcut || _capturingSlot is null)
            return false;

        if (e.Key == Key.Escape)
        {
            CancelCapture();
            e.Handled = true;
            return true;
        }

        if (ShortcutService.IsModifierOnlyKey(e.Key))
        {
            e.Handled = true;
            return true;
        }

        var mods = ShortcutService.NormalizeModifiers(e.KeyModifiers);
        if (ShortcutService.IsDisallowedBinding(e.Key, mods))
        {
            e.Handled = true;
            return true;
        }

        var action = _capturingSlot.Action;
        int slot = _capturingSlot.Slot;
        var candidate = new ShortcutBinding(e.Key, mods);

        var current = _shortcuts.GetBinding(action, slot);
        if (candidate == current)
        {
            CancelCapture();
            e.Handled = true;
            return true;
        }

        var conflicts = _shortcuts.FindConflicts(action, slot, candidate);
        CancelCapture();

        if (conflicts.Count > 0)
        {
            _pendingAction = action;
            _pendingSlot = slot;
            _pendingBinding = candidate;
            _pendingConflicts = conflicts;
            CanSwapConflict = conflicts.Count == 1 && _shortcuts.CanSwapConflict(action, slot, conflicts[0]);
            string keyLabel = ShortcutService.FormatBinding(candidate, Loc);
            string conflictActionLabel = string.Join(", ", conflicts.Select(c => Loc[c.LocKey]).Distinct());
            ConflictMessage = Loc.Translate("help.conflictMessage",
                ("key", keyLabel),
                ("action", conflictActionLabel));
            HasConflict = true;
        }
        else
        {
            _shortcuts.SetBinding(action, slot, candidate);
        }

        e.Handled = true;
        return true;
    }

    [RelayCommand]
    public void ConfirmReplaceConflict()
    {
        if (_pendingAction.HasValue && _pendingConflicts.Count > 0)
        {
            _shortcuts.ReplaceConflicts(_pendingAction.Value, _pendingSlot, _pendingBinding, _pendingConflicts);
        }
        CancelConflict();
    }

    [RelayCommand]
    public void ConfirmSwapConflict()
    {
        if (_pendingAction.HasValue && CanSwapConflict && _pendingConflicts.Count == 1)
        {
            _shortcuts.TrySwapConflict(_pendingAction.Value, _pendingSlot, _pendingBinding, _pendingConflicts[0]);
        }
        CancelConflict();
    }

    [RelayCommand]
    public void CancelConflict()
    {
        _pendingAction = null;
        _pendingSlot = 0;
        _pendingBinding = ShortcutBinding.Empty;
        _pendingConflicts = [];
        CanSwapConflict = true;
        HasConflict = false;
        ConflictMessage = string.Empty;
    }

    private void ResetAction(ShortcutAction action)
    {
        CancelCapture();
        CancelConflict();
        _shortcuts.ResetAction(action);
    }

    [RelayCommand]
    public void ResetAllShortcuts()
    {
        CancelCapture();
        CancelConflict();
        _shortcuts.ResetAll();
    }

    private void RebuildActiveTabRows()
    {
        ActiveTabRows.Clear();
        if (!IsShortcutTab) return;

        switch (SelectedTabIndex)
        {
            case 0: // Navigation
                AddActionRow(ShortcutAction.NextPage);
                AddActionRow(ShortcutAction.PrevPage);
                AddActionRow(ShortcutAction.FirstPage);
                AddActionRow(ShortcutAction.LastPage);
                AddStaticRow(Loc["sc.wheelPage"], Loc["key.mouseWheel"]);
                AddActionRow(ShortcutAction.NextComic);
                AddActionRow(ShortcutAction.PrevComic);
                AddActionRow(ShortcutAction.ToggleBookmark);
                AddActionRow(ShortcutAction.SearchEbook);
                AddActionRow(ShortcutAction.ScrollUp);
                AddActionRow(ShortcutAction.ScrollDown);
                AddStaticRow(Loc["sc.webtoonPageStep"], $"{Loc["key.pageUp"]} / {Loc["key.pageDown"]}");
                break;

            case 1: // View & Zoom
                AddActionRow(ShortcutAction.CycleViewMode);
                AddActionRow(ShortcutAction.CycleFitMode);
                AddActionRow(ShortcutAction.WebtoonMode);
                AddActionRow(ShortcutAction.MangaMode);
                AddActionRow(ShortcutAction.ToggleThumbsOrToc);
                AddActionRow(ShortcutAction.ZoomIn);
                AddActionRow(ShortcutAction.ZoomOut);
                AddStaticRow(Loc["sc.zoomWheel"], $"Ctrl + {Loc["key.wheel"]}");
                AddActionRow(ShortcutAction.ZoomReset);
                AddStaticRow(Loc["sc.doubleClickZoom"], Loc["key.doubleClick"]);
                AddStaticRow(Loc["sc.pan"], Loc["key.drag"]);
                AddActionRow(ShortcutAction.Magnifier);
                var magKey = FormatFirstKeyOrDefault(ShortcutAction.Magnifier, "Z");
                AddStaticRow(Loc["sc.magnifierSize"], $"{magKey} + {Loc["key.wheel"]}");
                AddStaticRow(Loc["sc.magnifierZoom"], $"{magKey} + Shift + {Loc["key.wheel"]}");
                AddActionRow(ShortcutAction.ToggleGuidedView);
                AddActionRow(ShortcutAction.ToggleBars);
                AddActionRow(ShortcutAction.ToggleFullscreen);
                break;

            case 2: // Image
                AddActionRow(ShortcutAction.ToggleAutoLevels);
                AddActionRow(ShortcutAction.RotateComic);
                AddActionRow(ShortcutAction.RotatePage);
                AddActionRow(ShortcutAction.ToggleEffectsOrOptions);
                AddActionRow(ShortcutAction.ToggleEbookJustify);
                AddActionRow(ShortcutAction.PreviewOriginal);
                AddActionRow(ShortcutAction.ToggleOcr);
                break;

            case 3: // General
                AddActionRow(ShortcutAction.ToggleSettings);
                AddActionRow(ShortcutAction.ToggleHelp);
                AddActionRow(ShortcutAction.OpenExplorer);
                AddActionRow(ShortcutAction.ToggleMetadata);
                AddActionRow(ShortcutAction.OpenFile);
                AddActionRow(ShortcutAction.NewTab);
                AddActionRow(ShortcutAction.CloseTab);
                AddActionRow(ShortcutAction.SwitchTab);
                AddActionRow(ShortcutAction.CopyEbookText);
                AddStaticRow(Loc["sc.escape"], "Esc");
                AddStaticRow(Loc["sc.quit"], "Alt + F4");
                break;

            case 4: // Library / Explorer
                AddActionRow(ShortcutAction.PasteClipboard);
                AddActionRow(ShortcutAction.SelectAll);
                AddActionRow(ShortcutAction.CardScaleUp);
                AddActionRow(ShortcutAction.CardScaleDown);
                AddActionRow(ShortcutAction.ExplorerRefresh);
                AddActionRow(ShortcutAction.ExplorerBack);
                AddActionRow(ShortcutAction.ExplorerForward);
                AddActionRow(ShortcutAction.ExplorerUp);
                AddActionRow(ShortcutAction.ContextMenu);
                break;
        }
    }

    private string FormatFirstKeyOrDefault(ShortcutAction action, string fallback)
    {
        var binding = _shortcuts.GetBinding(action, 0);
        return binding.IsEmpty ? fallback : ShortcutService.FormatBinding(binding, Loc);
    }

    private void AddActionRow(ShortcutAction action)
    {
        var def = _shortcuts.GetDefinition(action);
        string desc = Loc[def.LocKey];
        if (def.IsHoldKey)
            desc = $"{desc} {Loc["key.hold"]}";

        bool isModified = _shortcuts.IsActionModified(action);
        var row = new ShortcutRowViewModel(
            description: desc,
            isConfigurable: true,
            staticBadgeText: string.Empty,
            action: action,
            isModified: isModified,
            loc: Loc,
            onReset: ResetAction);

        for (int i = 0; i < def.Defaults.Length; i++)
        {
            var binding = _shortcuts.GetBinding(action, i);
            row.Slots.Add(new ShortcutSlotViewModel(
                action: action,
                slot: i,
                displayText: ShortcutService.FormatBinding(binding, Loc),
                isModified: _shortcuts.IsModified(action, i),
                isUnbound: binding.IsEmpty,
                loc: Loc,
                onStartCapture: StartCapture));
        }

        ActiveTabRows.Add(row);
    }

    private void AddStaticRow(string description, string badgeText)
    {
        ActiveTabRows.Add(new ShortcutRowViewModel(
            description: description,
            isConfigurable: false,
            staticBadgeText: badgeText,
            action: null,
            isModified: false,
            loc: Loc,
            onReset: null));
    }
}
