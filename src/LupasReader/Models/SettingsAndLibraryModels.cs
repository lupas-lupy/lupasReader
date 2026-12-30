using System.Text.Json.Serialization;

namespace LupasReader.Models;

public sealed class ComicImageSettings
{
    public int Brightness { get; set; } = 100;
    public int Contrast { get; set; } = 100;
    public int Sharp { get; set; } = 0;
    public int Gamma { get; set; } = 100;
    public int BlackLevel { get; set; } = 0;       // -20..25 -> -0.20..+0.25
    public int Exposure { get; set; } = 0;         // -30..30 -> -3.0..+3.0 EV
    public int TempOriginal { get; set; } = 6500;  // 2000..12000 K
    public int TempIntended { get; set; } = 6500;  // 2000..12000 K
    public int Saturation { get; set; } = 100;     // 0..200 (%)
    public bool AutoLevels { get; set; } = false;
    public bool AutoCrop { get; set; } = false;
    public bool WarmPaperFilter { get; set; } = false;
    public bool GrayscaleCleanFilter { get; set; } = false;
    public bool InvertColorsFilter { get; set; } = false;
    public int Rotation { get; set; } = 0;
    public Dictionary<int, int>? PageRotations { get; set; } = null;

    public int GetEffectiveRotation(int pageIndex)
        => PageRotations is not null && PageRotations.TryGetValue(pageIndex, out int pageRot)
            ? pageRot
            : Rotation;
    public string ReaderBg { get; set; } = "default";
    public int? ThumbColumns { get; set; } = null;
    public double? WebtoonZoom { get; set; } = null;
    public int GuidedViewTtsBlockDelayMs { get; set; } = 700;
    public int GuidedViewAdvanceDelayMs { get; set; } = 1500;
    public ViewMode? ViewMode { get; set; } = null;

    public ComicImageSettings Clone() => new()
    {
        Brightness = Brightness,
        Contrast = Contrast,
        Sharp = Sharp,
        Gamma = Gamma,
        BlackLevel = BlackLevel,
        Exposure = Exposure,
        TempOriginal = TempOriginal,
        TempIntended = TempIntended,
        Saturation = Saturation,
        AutoLevels = AutoLevels,
        AutoCrop = AutoCrop,
        WarmPaperFilter = WarmPaperFilter,
        GrayscaleCleanFilter = GrayscaleCleanFilter,
        InvertColorsFilter = InvertColorsFilter,
        Rotation = Rotation,
        PageRotations = PageRotations is null ? null : new Dictionary<int, int>(PageRotations),
        ReaderBg = ReaderBg,
        ThumbColumns = ThumbColumns,
        WebtoonZoom = WebtoonZoom,
        GuidedViewTtsBlockDelayMs = GuidedViewTtsBlockDelayMs,
        GuidedViewAdvanceDelayMs = GuidedViewAdvanceDelayMs,
        ViewMode = ViewMode
    };

    public static ComicImageSettings FromDefaults(AppSettings s) => new()
    {
        Brightness = s.Brightness,
        Contrast = s.Contrast,
        Sharp = s.Sharp,
        AutoLevels = s.AutoLevels,
        AutoCrop = s.AutoCrop,
        Rotation = s.Rotation,
        ReaderBg = string.IsNullOrWhiteSpace(s.ReaderBg) ? "default" : s.ReaderBg,
        GuidedViewTtsBlockDelayMs = Math.Clamp(s.GuidedViewTtsBlockDelayMs, 0, 60000),
        GuidedViewAdvanceDelayMs = Math.Clamp(s.GuidedViewAdvanceDelayMs, 0, 60000)
    };
}

public sealed class EbookReaderSettings
{
    public EpubReadingMode ReadingMode { get; set; } = EpubReadingMode.Scroll;
    public EpubTheme Theme { get; set; } = EpubTheme.Dark;
    public EpubFontFamily FontFamily { get; set; } = EpubFontFamily.Serif;
    public string FontKey { get; set; } = "preset:serif";
    public bool Justify { get; set; } = false;
    public bool BoldText { get; set; } = false;
    public string CustomBg { get; set; } = "#FAF9F5";
    public string CustomFg { get; set; } = "#1F1F24";
    public double FontSize { get; set; } = 18;
    public double LineHeight { get; set; } = 1.6;
    public double MaxWidth { get; set; } = 740;
    public double MarginTop { get; set; } = 28;
    public double MarginBottom { get; set; } = 28;
    public double MarginLeft { get; set; } = 36;
    public double MarginRight { get; set; } = 36;
    public double TocWidth { get; set; } = 280;
    public bool TocVisible { get; set; } = false;
    public int SidePanelTabIndex { get; set; } = 0;
    public bool ClickToTurnPage { get; set; } = true;
    public bool ShowHighlights { get; set; } = true;
    public double ParagraphSpacing { get; set; } = 6;
    public double FirstLineIndent { get; set; } = 0;
    public bool Hyphenation { get; set; } = true;
    public bool RespectPublisherCss { get; set; } = false;
    public bool AvoidWidowsOrphans { get; set; } = true;

    public EbookReaderSettings Clone() => new()
    {
        ReadingMode = ReadingMode,
        Theme = Theme,
        FontFamily = FontFamily,
        FontKey = FontKey,
        Justify = Justify,
        BoldText = BoldText,
        CustomBg = CustomBg,
        CustomFg = CustomFg,
        FontSize = FontSize,
        LineHeight = LineHeight,
        MaxWidth = MaxWidth,
        MarginTop = MarginTop,
        MarginBottom = MarginBottom,
        MarginLeft = MarginLeft,
        MarginRight = MarginRight,
        TocWidth = TocWidth,
        TocVisible = TocVisible,
        SidePanelTabIndex = SidePanelTabIndex,
        ClickToTurnPage = ClickToTurnPage,
        ShowHighlights = ShowHighlights,
        ParagraphSpacing = ParagraphSpacing,
        FirstLineIndent = FirstLineIndent,
        Hyphenation = Hyphenation,
        RespectPublisherCss = RespectPublisherCss,
        AvoidWidowsOrphans = AvoidWidowsOrphans
    };

    public static EbookReaderSettings FromDefaults(AppSettings s) => new()
    {
        ReadingMode = s.EpubReadingMode,
        Theme = s.EpubTheme,
        FontFamily = s.EpubFontFamily,
        FontKey = string.IsNullOrWhiteSpace(s.EpubFontKey) ? "preset:serif" : s.EpubFontKey,
        Justify = s.EpubJustify,
        BoldText = s.EpubBoldText,
        CustomBg = string.IsNullOrWhiteSpace(s.EpubCustomBg) ? "#FAF9F5" : s.EpubCustomBg,
        CustomFg = string.IsNullOrWhiteSpace(s.EpubCustomFg) ? "#1F1F24" : s.EpubCustomFg,
        FontSize = Math.Clamp(s.EpubFontSize, 12, 36),
        LineHeight = Math.Clamp(s.EpubLineHeight, 1.2, 2.4),
        MaxWidth = Math.Clamp(s.EpubMaxWidth, 480, 4000),
        MarginTop = Math.Clamp(s.EpubMarginTop, 0, 140),
        MarginBottom = Math.Clamp(s.EpubMarginBottom, 0, 140),
        MarginLeft = Math.Clamp(s.EpubMarginLeft, 0, 180),
        MarginRight = Math.Clamp(s.EpubMarginRight, 0, 180),
        TocWidth = Math.Clamp(s.EpubTocWidth, 160, 1600),
        TocVisible = s.EpubTocVisible,
        SidePanelTabIndex = Math.Clamp(s.EpubSidePanelTabIndex, 0, 1),
        ClickToTurnPage = s.EpubClickToTurnPage,
        ShowHighlights = s.EpubShowHighlights,
        ParagraphSpacing = Math.Clamp(s.EpubParagraphSpacing, 0, 24),
        FirstLineIndent = Math.Clamp(s.EpubFirstLineIndent, 0, 3.0),
        Hyphenation = s.EpubHyphenation,
        RespectPublisherCss = s.EpubRespectPublisherCss,
        AvoidWidowsOrphans = s.EpubAvoidWidowsOrphans
    };
}

public sealed class AppSettings
{
    public string Language { get; set; } = "auto";
    public string Theme { get; set; } = "dark";
    public int LibraryCardScaleIndex { get; set; } = 1; // 0=0.75x, 1=1x, 2=1.5x, 3=2x
    public string ReaderBg { get; set; } = "default";
    public ViewMode ViewMode { get; set; } = ViewMode.Single;
    public FitMode FitMode { get; set; } = FitMode.FitWidth;
    public bool MangaMode { get; set; } = false;
    public bool DoubleCoverOffset { get; set; } = true;
    public bool NightFilter { get; set; } = false;
    public int NightFilterIntensity { get; set; } = 30;

    public int Brightness { get; set; } = 100;
    public int Contrast { get; set; } = 100;
    public int Sharp { get; set; } = 0;
    public bool AutoLevels { get; set; } = false;
    public bool AutoCrop { get; set; } = false;
    public int Rotation { get; set; } = 0;

    public int PrecachePages { get; set; } = 30;
    public bool EnableThumbnailCache { get; set; } = true;
    public bool ShowThumbFolders { get; set; } = false;
    public int ThumbnailCacheMinPages { get; set; } = 30;
    public ThumbSizePreset ThumbSize { get; set; } = ThumbSizePreset.Normal;
    public double ThumbPanelWidth { get; set; } = 220;

    public int MagnifierSize { get; set; } = 220;
    public double MagnifierZoom { get; set; } = 2.5;
    public ContinueBehavior ContinuePrevious { get; set; } = ContinueBehavior.Ask;
    public EndOfComicBehavior EndOfComicAction { get; set; } = EndOfComicBehavior.Ask;

    public string ExportFormat { get; set; } = "webp";
    public int ExportQuality { get; set; } = 78;
    public string ExportScaleMode { get; set; } = "original";
    public int ExportScaleValue { get; set; } = 75;
    public int ExportThreads { get; set; } = 0;
    public string ExportOutputFolder { get; set; } = "";
    public string ExportFileSuffix { get; set; } = "_export";
    public string LogFilePath { get; set; } = "";

    public double WindowWidth { get; set; } = 1280;
    public double WindowHeight { get; set; } = 800;
    public int? WindowX { get; set; }
    public int? WindowY { get; set; }
    public bool WindowMaximized { get; set; } = false;
    public bool WindowFullscreen { get; set; } = false;

    public bool ExplorerRememberDriveFolder { get; set; } = false;
    public bool ExplorerClearFilterOnNavigate { get; set; } = false;
    public bool ExplorerAllowMultipleTabs { get; set; } = false;
    public bool AddToLibraryFromExplorer { get; set; } = false;
    public bool AddToLibraryFromExternal { get; set; } = true;
    public string ExplorerLastFolder { get; set; } = "";
    public int ExplorerFilterIndex { get; set; } = 2;
    public int ExplorerSortIndex { get; set; } = 0;
    public int ExplorerCardScaleIndex { get; set; } = 1;
    public string ExplorerDrivePathsJson { get; set; } = "{}";
    public bool ExplorerSidebarOpen { get; set; } = true;
    public bool ExplorerBookmarksOpen { get; set; } = true;
    public double ExplorerSidebarWidth { get; set; } = 280;
    public double ExplorerBookmarksHeight { get; set; } = 260;
    public bool ExplorerShowFileSize { get; set; } = true;
    public bool ExplorerShowFoldersInGrid { get; set; } = true;
    public bool ExplorerIsDetailView { get; set; } = false;
    public int ExplorerDetailScaleIndex { get; set; } = 1;
    public bool ExplorerSortDescending { get; set; } = false;
    public double ExplorerDetailColImageWidth { get; set; } = 64;
    public double ExplorerDetailColNameWidth { get; set; } = 420;
    public double ExplorerDetailColSizeWidth { get; set; } = 110;
    public double ExplorerDetailColDateWidth { get; set; } = 160;

    public EpubReadingMode EpubReadingMode { get; set; } = EpubReadingMode.Scroll;
    public EpubTheme EpubTheme { get; set; } = EpubTheme.Dark;
    public EpubFontFamily EpubFontFamily { get; set; } = EpubFontFamily.Serif;
    public string EpubFontKey { get; set; } = "preset:serif";
    public bool EpubJustify { get; set; } = false;
    public bool EpubBoldText { get; set; } = false;
    public string EpubCustomBg { get; set; } = "#FAF9F5";
    public string EpubCustomFg { get; set; } = "#1F1F24";
    public double EpubFontSize { get; set; } = 18;
    public double EpubLineHeight { get; set; } = 1.6;
    public double EpubMaxWidth { get; set; } = 740;
    public double EpubMarginTop { get; set; } = 28;
    public double EpubMarginBottom { get; set; } = 28;
    public double EpubMarginLeft { get; set; } = 36;
    public double EpubMarginRight { get; set; } = 36;
    public double EpubTocWidth { get; set; } = 280;
    public bool EpubTocVisible { get; set; } = false;
    public int EpubSidePanelTabIndex { get; set; } = 0;
    public bool EpubClickToTurnPage { get; set; } = true;
    public bool ComicClickToTurnPage { get; set; } = true;
    public bool EpubShowHighlights { get; set; } = true;
    public double EpubParagraphSpacing { get; set; } = 6;
    public double EpubFirstLineIndent { get; set; } = 0;
    public bool EpubHyphenation { get; set; } = true;
    public bool EpubRespectPublisherCss { get; set; } = false;
    public bool EpubAvoidWidowsOrphans { get; set; } = true;

    public string TtsVoiceName { get; set; } = "";
    public string TtsLanguageFilter { get; set; } = "";
    public string TtsAudioOutputId { get; set; } = "";
    public int TtsRate { get; set; } = 0;
    public int TtsVolume { get; set; } = 100;
    public int TtsPitch { get; set; } = 0;
    public int TtsParagraphPauseMs { get; set; } = 0;
    public bool TtsAutoAdvanceChapter { get; set; } = true;
    public bool TtsHighlightParagraph { get; set; } = true;
    public bool TtsAutoScroll { get; set; } = true;
    /// <summary>Live reading tracker: 0 = off, 1 = current line, 2 = current line + word.</summary>
    public int TtsTrackingMode { get; set; } = 2;
    /// <summary>Fade the already-read part of the paragraph being spoken.</summary>
    public bool TtsDimReadText { get; set; } = true;

    public string OcrEngine { get; set; } = "windows";
    public string OcrLanguageTag { get; set; } = "auto";
    public bool OcrKeepSelectionMode { get; set; }
    public string OcrTtsVoiceName { get; set; } = "";
    public string OcrTtsLanguageFilter { get; set; } = "";
    public string OcrTtsAudioOutputId { get; set; } = "";
    public int OcrTtsRate { get; set; } = 0;
    public int OcrTtsVolume { get; set; } = 100;
    public int OcrTtsPitch { get; set; } = 0;

    public string OcrTranslatedTtsVoiceName { get; set; } = "";
    public string OcrTranslatedTtsLanguageFilter { get; set; } = "";
    public string OcrTranslatedTtsAudioOutputId { get; set; } = "";
    public int OcrTranslatedTtsRate { get; set; } = 0;
    public int OcrTranslatedTtsVolume { get; set; } = 100;
    public int OcrTranslatedTtsPitch { get; set; } = 0;

    public bool OcrLocalTranslateEnabled { get; set; }
    public string OcrLocalTranslateModelId { get; set; } = "";
    public string OcrLocalTranslateNllbSource { get; set; } = "en";
    public string OcrLocalTranslateNllbTarget { get; set; } = "es";

    public bool GuidedViewAutoTts { get; set; }
    public bool GuidedViewAutoTtsTranslate { get; set; }
    public bool GuidedViewAutoAdvance { get; set; }
    public int GuidedViewTtsBlockDelayMs { get; set; } = 700;
    public int GuidedViewAdvanceDelayMs { get; set; } = 1500;
    public bool GuidedViewLowercaseTts { get; set; } = true;
    public bool GuidedViewShowTextHighlight { get; set; } = true;
    public string GuidedViewHighlightColor { get; set; } = "#B89CF2";
    public double GuidedViewHighlightThickness { get; set; } = 2.0;
    public bool GuidedViewHighlightFillEnabled { get; set; } = true;
    public string GuidedViewHighlightFillColor { get; set; } = "#9D7DD9";
    public int GuidedViewHighlightFillOpacity { get; set; } = 22;
}

public sealed class LibraryCollection
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public long? ParentCollectionId { get; set; }
    public byte[]? CustomCoverBytes { get; set; }
    /// <summary>True si la colección tiene portada custom almacenada (los BLOBs
    /// no se cargan en listados; usar GetCollectionCover bajo demanda).</summary>
    public bool HasCustomCover { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
}

public sealed class LibraryEntry
{
    public string FilePath { get; set; } = "";
    public string Title { get; set; } = "";
    public int CurrentPage { get; set; }
    public int TotalPages { get; set; }
    public byte[]? CoverBytes { get; set; }
    public DateTime LastOpenedUtc { get; set; } = DateTime.UtcNow;
    public ComicImageSettings? ImageSettings { get; set; }
    public EbookReaderSettings? EbookSettings { get; set; }
    public ComicMetadata? Metadata { get; set; }
    public bool IsFavorite { get; set; }
    public LibraryReadingState ReadingState { get; set; } = LibraryReadingState.Unread;
    public long? CollectionId { get; set; }
    public List<string> Tags { get; set; } = [];
}

public sealed class SessionTabEntry
{
    public int OrderIndex { get; set; }
    public string FilePath { get; set; } = "";
    public int CurrentPage { get; set; }
    public bool IsActive { get; set; }
    public bool AddToLibrary { get; set; } = true;
}

public sealed class ExportOptions
{
    public string OutputPath { get; set; } = "";
    public string? FallbackTitle { get; set; }
    public string Format { get; set; } = "webp";
    public int Quality { get; set; } = 78;
    public string ScaleMode { get; set; } = "original";
    public int ScaleValue { get; set; } = 75;
    public int Threads { get; set; } = 1;
    public ComicImageSettings Filters { get; set; } = new();
}
