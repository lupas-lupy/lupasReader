using Avalonia.Input;

namespace LupasReader.Models;

public enum ShortcutCategory
{
    Navigation = 0,
    ViewAndZoom = 1,
    Image = 2,
    General = 3,
    LibraryExplorer = 4
}

[Flags]
public enum ShortcutScope
{
    None = 0,
    ComicReader = 1,
    EpubReader = 2,
    Explorer = 4,
    Library = 8,
    Readers = ComicReader | EpubReader,
    LibraryAndExplorer = Explorer | Library,
    Global = ComicReader | EpubReader | Explorer | Library
}

public enum ShortcutAction
{
    // Navigation
    NextPage,
    PrevPage,
    FirstPage,
    LastPage,
    NextComic,
    PrevComic,
    ToggleBookmark,
    SearchEbook,
    ScrollUp,
    ScrollDown,

    // View & Zoom
    CycleViewMode,
    CycleFitMode,
    WebtoonMode,
    MangaMode,
    ToggleThumbsOrToc,
    ZoomIn,
    ZoomOut,
    ZoomReset,
    Magnifier,
    ToggleGuidedView,
    ToggleBars,
    ToggleFullscreen,

    // Image
    ToggleAutoLevels,
    RotateComic,
    RotatePage,
    ToggleEffectsOrOptions,
    ToggleEbookJustify,
    PreviewOriginal,
    ToggleOcr,

    // General
    ToggleSettings,
    ToggleHelp,
    OpenExplorer,
    ToggleMetadata,
    OpenFile,
    NewTab,
    CloseTab,
    SwitchTab,
    CopyEbookText,

    // Library / Explorer
    PasteClipboard,
    SelectAll,
    CardScaleUp,
    CardScaleDown,
    ExplorerRefresh,
    ExplorerBack,
    ExplorerForward,
    ExplorerUp,
    ContextMenu
}

public readonly record struct ShortcutBinding(Key Key, KeyModifiers Modifiers = KeyModifiers.None)
{
    public const KeyModifiers SupportedModifiers = KeyModifiers.Control | KeyModifiers.Shift | KeyModifiers.Alt;

    public static readonly ShortcutBinding Empty = new(Key.None, KeyModifiers.None);

    public bool IsEmpty => Key == Key.None;

    public ShortcutBinding Normalized()
        => Key == Key.None ? Empty : new ShortcutBinding(Key, Modifiers & SupportedModifiers);
}

public sealed record ShortcutDefinition(
    ShortcutAction Action,
    ShortcutCategory Category,
    ShortcutScope Scope,
    string LocKey,
    ShortcutBinding[] Defaults,
    bool IsHoldKey = false);

public sealed record ShortcutConflict(
    ShortcutAction Action,
    int Slot,
    string LocKey);
