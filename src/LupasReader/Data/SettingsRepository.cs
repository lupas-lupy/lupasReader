using System.Globalization;
using LupasReader.Models;
using Microsoft.Data.Sqlite;

namespace LupasReader.Data;

public sealed class SettingsRepository
{
    public const string DefaultViewModeKey = "DefaultViewMode";

    private readonly AppDatabase _db;

    public SettingsRepository(AppDatabase db)
    {
        _db = db;
    }

    public AppSettings Load()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        lock (_db.SyncRoot)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Key, Value FROM Settings;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                map[reader.GetString(0)] = reader.GetString(1);
            }
        }

        var s = new AppSettings();
        if (map.TryGetValue(nameof(AppSettings.Language), out var v)) s.Language = v;
        if (map.TryGetValue(nameof(AppSettings.Theme), out v)) s.Theme = v;
        if (map.TryGetValue(nameof(AppSettings.LibraryCardScaleIndex), out v) && int.TryParse(v, out var lcs)) s.LibraryCardScaleIndex = Math.Clamp(lcs, 0, 3);
        if (map.TryGetValue(nameof(AppSettings.ReaderBg), out v)) s.ReaderBg = v;
        if (map.TryGetValue(DefaultViewModeKey, out v) && Enum.TryParse<ViewMode>(v, true, out var vm)) s.ViewMode = vm;
        if (map.TryGetValue(nameof(AppSettings.FitMode), out v) && Enum.TryParse<FitMode>(v, true, out var fm)) s.FitMode = fm;
        if (map.TryGetValue(nameof(AppSettings.MangaMode), out v) && bool.TryParse(v, out var b)) s.MangaMode = b;
        if (map.TryGetValue(nameof(AppSettings.DoubleCoverOffset), out v) && bool.TryParse(v, out b)) s.DoubleCoverOffset = b;
        if (map.TryGetValue(nameof(AppSettings.NightFilter), out v) && bool.TryParse(v, out b)) s.NightFilter = b;
        if (map.TryGetValue(nameof(AppSettings.NightFilterIntensity), out v) && int.TryParse(v, out var i)) s.NightFilterIntensity = Math.Clamp(i, 5, 80);

        if (map.TryGetValue(nameof(AppSettings.Brightness), out v) && int.TryParse(v, out i)) s.Brightness = Math.Clamp(i, 0, 200);
        if (map.TryGetValue(nameof(AppSettings.Contrast), out v) && int.TryParse(v, out i)) s.Contrast = Math.Clamp(i, 0, 200);
        if (map.TryGetValue(nameof(AppSettings.Sharp), out v) && int.TryParse(v, out i)) s.Sharp = Math.Clamp(i, 0, 10);
        if (map.TryGetValue(nameof(AppSettings.AutoLevels), out v) && bool.TryParse(v, out b)) s.AutoLevels = b;
        if (map.TryGetValue(nameof(AppSettings.AutoCrop), out v) && bool.TryParse(v, out b)) s.AutoCrop = b;
        if (map.TryGetValue(nameof(AppSettings.Rotation), out v) && int.TryParse(v, out i)) s.Rotation = ((i % 360) + 360) % 360;

        if (map.TryGetValue(nameof(AppSettings.PrecachePages), out v) && int.TryParse(v, out i)) s.PrecachePages = Math.Clamp(i, 0, 200);
        if (map.TryGetValue(nameof(AppSettings.EnableThumbnailCache), out v) && bool.TryParse(v, out b)) s.EnableThumbnailCache = b;
        if (map.TryGetValue(nameof(AppSettings.ShowThumbFolders), out v) && bool.TryParse(v, out b)) s.ShowThumbFolders = b;
        if (map.TryGetValue(nameof(AppSettings.ThumbnailCacheMinPages), out v) && int.TryParse(v, out i)) s.ThumbnailCacheMinPages = Math.Clamp(i, 1, 500);
        if (map.TryGetValue(nameof(AppSettings.ThumbSize), out v) && Enum.TryParse<ThumbSizePreset>(v, true, out var ts)) s.ThumbSize = ts;
        if (map.TryGetValue(nameof(AppSettings.ThumbPanelWidth), out v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var tw)) s.ThumbPanelWidth = Math.Clamp(tw, 120, 1040);

        if (map.TryGetValue(nameof(AppSettings.MagnifierSize), out v) && int.TryParse(v, out i)) s.MagnifierSize = Math.Clamp(i, 220, 660);
        if (map.TryGetValue(nameof(AppSettings.MagnifierZoom), out v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) s.MagnifierZoom = Math.Clamp(d, 1.5, 8.0);
        if (map.TryGetValue(nameof(AppSettings.ContinuePrevious), out v) && Enum.TryParse<ContinueBehavior>(v, true, out var cb)) s.ContinuePrevious = cb;
        if (map.TryGetValue(nameof(AppSettings.EndOfComicAction), out v) && Enum.TryParse<EndOfComicBehavior>(v, true, out var ecb)) s.EndOfComicAction = ecb;

        if (map.TryGetValue(nameof(AppSettings.ExportFormat), out v)) s.ExportFormat = v is "png" or "jpg" ? v : "webp";
        if (map.TryGetValue(nameof(AppSettings.ExportQuality), out v) && int.TryParse(v, out i)) s.ExportQuality = Math.Clamp(i, 1, 100);
        if (map.TryGetValue(nameof(AppSettings.ExportScaleMode), out v)) s.ExportScaleMode = v;
        if (map.TryGetValue(nameof(AppSettings.ExportScaleValue), out v) && int.TryParse(v, out i)) s.ExportScaleValue = i;
        if (map.TryGetValue(nameof(AppSettings.ExportThreads), out v) && int.TryParse(v, out i)) s.ExportThreads = Math.Max(0, i);
        if (map.TryGetValue(nameof(AppSettings.ExportOutputFolder), out v)) s.ExportOutputFolder = v;
        if (map.TryGetValue(nameof(AppSettings.ExportFileSuffix), out v)) s.ExportFileSuffix = v;
        if (map.TryGetValue(nameof(AppSettings.LogFilePath), out v)) s.LogFilePath = v;

        if (map.TryGetValue(nameof(AppSettings.WindowWidth), out v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) s.WindowWidth = Math.Max(900, d);
        if (map.TryGetValue(nameof(AppSettings.WindowHeight), out v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) s.WindowHeight = Math.Max(600, d);
        if (map.TryGetValue(nameof(AppSettings.WindowX), out v) && int.TryParse(v, out i)) s.WindowX = i;
        if (map.TryGetValue(nameof(AppSettings.WindowY), out v) && int.TryParse(v, out i)) s.WindowY = i;
        if (map.TryGetValue(nameof(AppSettings.WindowMaximized), out v) && bool.TryParse(v, out b)) s.WindowMaximized = b;
        if (map.TryGetValue(nameof(AppSettings.WindowFullscreen), out v) && bool.TryParse(v, out b)) s.WindowFullscreen = b;

        if (map.TryGetValue(nameof(AppSettings.EpubReadingMode), out v) && Enum.TryParse<EpubReadingMode>(v, true, out var erm)) s.EpubReadingMode = erm;
        if (map.TryGetValue(nameof(AppSettings.EpubTheme), out v) && Enum.TryParse<EpubTheme>(v, true, out var et)) s.EpubTheme = et;
        if (map.TryGetValue(nameof(AppSettings.EpubFontFamily), out v) && Enum.TryParse<EpubFontFamily>(v, true, out var ef)) s.EpubFontFamily = ef;
        if (map.TryGetValue(nameof(AppSettings.EpubFontKey), out v) && !string.IsNullOrWhiteSpace(v)) s.EpubFontKey = v;
        if (map.TryGetValue(nameof(AppSettings.EpubJustify), out v) && bool.TryParse(v, out b)) s.EpubJustify = b;
        if (map.TryGetValue(nameof(AppSettings.EpubBoldText), out v) && bool.TryParse(v, out b)) s.EpubBoldText = b;
        if (map.TryGetValue(nameof(AppSettings.EpubCustomBg), out v) && !string.IsNullOrWhiteSpace(v)) s.EpubCustomBg = v;
        if (map.TryGetValue(nameof(AppSettings.EpubCustomFg), out v) && !string.IsNullOrWhiteSpace(v)) s.EpubCustomFg = v;
        if (map.TryGetValue(nameof(AppSettings.EpubFontSize), out v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) s.EpubFontSize = Math.Clamp(d, 12, 36);
        if (map.TryGetValue(nameof(AppSettings.EpubLineHeight), out v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) s.EpubLineHeight = Math.Clamp(d, 1.2, 2.4);
        if (map.TryGetValue(nameof(AppSettings.EpubMaxWidth), out v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) s.EpubMaxWidth = Math.Clamp(d, 480, 4000);
        if (map.TryGetValue(nameof(AppSettings.EpubMarginTop), out v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) s.EpubMarginTop = Math.Clamp(d, 0, 140);
        if (map.TryGetValue(nameof(AppSettings.EpubMarginBottom), out v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) s.EpubMarginBottom = Math.Clamp(d, 0, 140);
        if (map.TryGetValue(nameof(AppSettings.EpubMarginLeft), out v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) s.EpubMarginLeft = Math.Clamp(d, 0, 180);
        if (map.TryGetValue(nameof(AppSettings.EpubMarginRight), out v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) s.EpubMarginRight = Math.Clamp(d, 0, 180);
        if (map.TryGetValue(nameof(AppSettings.EpubTocWidth), out v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) s.EpubTocWidth = Math.Clamp(d, 160, 1600);
        if (map.TryGetValue(nameof(AppSettings.EpubTocVisible), out v) && bool.TryParse(v, out b)) s.EpubTocVisible = b;
        if (map.TryGetValue(nameof(AppSettings.EpubSidePanelTabIndex), out v) && int.TryParse(v, out i)) s.EpubSidePanelTabIndex = Math.Clamp(i, 0, 1);
        if (map.TryGetValue(nameof(AppSettings.EpubClickToTurnPage), out v) && bool.TryParse(v, out b)) s.EpubClickToTurnPage = b;
        if (map.TryGetValue(nameof(AppSettings.ComicClickToTurnPage), out v) && bool.TryParse(v, out b)) s.ComicClickToTurnPage = b;
        if (map.TryGetValue(nameof(AppSettings.EpubShowHighlights), out v) && bool.TryParse(v, out b)) s.EpubShowHighlights = b;
        if (map.TryGetValue(nameof(AppSettings.EpubParagraphSpacing), out v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) s.EpubParagraphSpacing = Math.Clamp(d, 0, 24);
        if (map.TryGetValue(nameof(AppSettings.EpubFirstLineIndent), out v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) s.EpubFirstLineIndent = Math.Clamp(d, 0, 3.0);
        if (map.TryGetValue(nameof(AppSettings.EpubHyphenation), out v) && bool.TryParse(v, out b)) s.EpubHyphenation = b;
        if (map.TryGetValue(nameof(AppSettings.EpubRespectPublisherCss), out v) && bool.TryParse(v, out b)) s.EpubRespectPublisherCss = b;
        if (map.TryGetValue(nameof(AppSettings.EpubAvoidWidowsOrphans), out v) && bool.TryParse(v, out b)) s.EpubAvoidWidowsOrphans = b;
        if (map.TryGetValue(nameof(AppSettings.TtsVoiceName), out v)) s.TtsVoiceName = v;
        if (map.TryGetValue(nameof(AppSettings.TtsLanguageFilter), out v)) s.TtsLanguageFilter = v;
        if (map.TryGetValue(nameof(AppSettings.TtsAudioOutputId), out v)) s.TtsAudioOutputId = v;
        if (map.TryGetValue(nameof(AppSettings.TtsRate), out v) && int.TryParse(v, out i)) s.TtsRate = Math.Clamp(i, -10, 10);
        if (map.TryGetValue(nameof(AppSettings.TtsVolume), out v) && int.TryParse(v, out i)) s.TtsVolume = Math.Clamp(i, 0, 100);
        if (map.TryGetValue(nameof(AppSettings.TtsPitch), out v) && int.TryParse(v, out i)) s.TtsPitch = Math.Clamp(i, -50, 50);
        if (map.TryGetValue(nameof(AppSettings.TtsParagraphPauseMs), out v) && int.TryParse(v, out i)) s.TtsParagraphPauseMs = Math.Clamp(i, 0, 1000);
        if (map.TryGetValue(nameof(AppSettings.TtsAutoAdvanceChapter), out v) && bool.TryParse(v, out b)) s.TtsAutoAdvanceChapter = b;
        if (map.TryGetValue(nameof(AppSettings.TtsHighlightParagraph), out v) && bool.TryParse(v, out b)) s.TtsHighlightParagraph = b;
        if (map.TryGetValue(nameof(AppSettings.TtsAutoScroll), out v) && bool.TryParse(v, out b)) s.TtsAutoScroll = b;
        if (map.TryGetValue(nameof(AppSettings.TtsTrackingMode), out v) && int.TryParse(v, out i)) s.TtsTrackingMode = Math.Clamp(i, 0, 2);
        if (map.TryGetValue(nameof(AppSettings.TtsDimReadText), out v) && bool.TryParse(v, out b)) s.TtsDimReadText = b;

        if (map.TryGetValue(nameof(AppSettings.ExplorerRememberDriveFolder), out v) && bool.TryParse(v, out b)) s.ExplorerRememberDriveFolder = b;
        if (map.TryGetValue(nameof(AppSettings.ExplorerClearFilterOnNavigate), out v) && bool.TryParse(v, out b)) s.ExplorerClearFilterOnNavigate = b;
        if (map.TryGetValue(nameof(AppSettings.ExplorerAllowMultipleTabs), out v) && bool.TryParse(v, out b)) s.ExplorerAllowMultipleTabs = b;
        if (map.TryGetValue(nameof(AppSettings.AddToLibraryFromExplorer), out v) && bool.TryParse(v, out b)) s.AddToLibraryFromExplorer = b;
        if (map.TryGetValue(nameof(AppSettings.AddToLibraryFromExternal), out v) && bool.TryParse(v, out b)) s.AddToLibraryFromExternal = b;
        if (map.TryGetValue(nameof(AppSettings.ExplorerLastFolder), out v)) s.ExplorerLastFolder = v;
        if (map.TryGetValue(nameof(AppSettings.ExplorerFilterIndex), out v) && int.TryParse(v, out i)) s.ExplorerFilterIndex = Math.Clamp(i, 0, 4);
        if (map.TryGetValue(nameof(AppSettings.ExplorerSortIndex), out v) && int.TryParse(v, out i)) s.ExplorerSortIndex = Math.Clamp(i, 0, 2);
        if (map.TryGetValue(nameof(AppSettings.ExplorerCardScaleIndex), out v) && int.TryParse(v, out i)) s.ExplorerCardScaleIndex = Math.Clamp(i, 0, 3);
        if (map.TryGetValue(nameof(AppSettings.ExplorerDrivePathsJson), out v) && !string.IsNullOrWhiteSpace(v)) s.ExplorerDrivePathsJson = v;
        if (map.TryGetValue(nameof(AppSettings.ExplorerSidebarOpen), out v) && bool.TryParse(v, out b)) s.ExplorerSidebarOpen = b;
        if (map.TryGetValue(nameof(AppSettings.ExplorerBookmarksOpen), out v) && bool.TryParse(v, out b)) s.ExplorerBookmarksOpen = b;
        if (map.TryGetValue(nameof(AppSettings.ExplorerSidebarWidth), out v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) s.ExplorerSidebarWidth = Math.Max(260, d);
        if (map.TryGetValue(nameof(AppSettings.ExplorerBookmarksHeight), out v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) s.ExplorerBookmarksHeight = Math.Max(110, d);
        if (map.TryGetValue(nameof(AppSettings.ExplorerShowFileSize), out v) && bool.TryParse(v, out b)) s.ExplorerShowFileSize = b;
        if (map.TryGetValue(nameof(AppSettings.ExplorerShowFoldersInGrid), out v) && bool.TryParse(v, out b)) s.ExplorerShowFoldersInGrid = b;
        if (map.TryGetValue(nameof(AppSettings.ExplorerIsDetailView), out v) && bool.TryParse(v, out b)) s.ExplorerIsDetailView = b;
        if (map.TryGetValue(nameof(AppSettings.ExplorerDetailScaleIndex), out v) && int.TryParse(v, out i)) s.ExplorerDetailScaleIndex = Math.Clamp(i, 0, 7);
        if (map.TryGetValue(nameof(AppSettings.ExplorerSortDescending), out v) && bool.TryParse(v, out b)) s.ExplorerSortDescending = b;
        if (map.TryGetValue(nameof(AppSettings.ExplorerDetailColImageWidth), out v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) s.ExplorerDetailColImageWidth = Math.Clamp(d, 40, 220);
        if (map.TryGetValue(nameof(AppSettings.ExplorerDetailColNameWidth), out v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) s.ExplorerDetailColNameWidth = Math.Clamp(d, 140, 1200);
        if (map.TryGetValue(nameof(AppSettings.ExplorerDetailColSizeWidth), out v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) s.ExplorerDetailColSizeWidth = Math.Clamp(d, 70, 400);
        if (map.TryGetValue(nameof(AppSettings.ExplorerDetailColDateWidth), out v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) s.ExplorerDetailColDateWidth = Math.Clamp(d, 100, 400);

        if (map.TryGetValue(nameof(AppSettings.OcrEngine), out v)) s.OcrEngine = string.IsNullOrWhiteSpace(v) ? "windows" : v;
        if (map.TryGetValue(nameof(AppSettings.OcrLanguageTag), out v)) s.OcrLanguageTag = string.IsNullOrWhiteSpace(v) ? "auto" : v;
        if (map.TryGetValue(nameof(AppSettings.OcrKeepSelectionMode), out v) && bool.TryParse(v, out b)) s.OcrKeepSelectionMode = b;
        if (map.TryGetValue(nameof(AppSettings.OcrTtsVoiceName), out v)) s.OcrTtsVoiceName = v;
        if (map.TryGetValue(nameof(AppSettings.OcrTtsLanguageFilter), out v)) s.OcrTtsLanguageFilter = v;
        if (map.TryGetValue(nameof(AppSettings.OcrTtsAudioOutputId), out v)) s.OcrTtsAudioOutputId = v;
        if (map.TryGetValue(nameof(AppSettings.OcrTtsRate), out v) && int.TryParse(v, out i)) s.OcrTtsRate = Math.Clamp(i, -10, 10);
        if (map.TryGetValue(nameof(AppSettings.OcrTtsVolume), out v) && int.TryParse(v, out i)) s.OcrTtsVolume = Math.Clamp(i, 0, 100);
        if (map.TryGetValue(nameof(AppSettings.OcrTtsPitch), out v) && int.TryParse(v, out i)) s.OcrTtsPitch = Math.Clamp(i, -50, 50);
        if (map.TryGetValue(nameof(AppSettings.OcrTranslatedTtsVoiceName), out v)) s.OcrTranslatedTtsVoiceName = v;
        if (map.TryGetValue(nameof(AppSettings.OcrTranslatedTtsLanguageFilter), out v)) s.OcrTranslatedTtsLanguageFilter = v;
        if (map.TryGetValue(nameof(AppSettings.OcrTranslatedTtsAudioOutputId), out v)) s.OcrTranslatedTtsAudioOutputId = v;
        if (map.TryGetValue(nameof(AppSettings.OcrTranslatedTtsRate), out v) && int.TryParse(v, out i)) s.OcrTranslatedTtsRate = Math.Clamp(i, -10, 10);
        if (map.TryGetValue(nameof(AppSettings.OcrTranslatedTtsVolume), out v) && int.TryParse(v, out i)) s.OcrTranslatedTtsVolume = Math.Clamp(i, 0, 100);
        if (map.TryGetValue(nameof(AppSettings.OcrTranslatedTtsPitch), out v) && int.TryParse(v, out i)) s.OcrTranslatedTtsPitch = Math.Clamp(i, -50, 50);
        if (map.TryGetValue(nameof(AppSettings.OcrLocalTranslateEnabled), out v) && bool.TryParse(v, out b)) s.OcrLocalTranslateEnabled = b;
        if (map.TryGetValue(nameof(AppSettings.OcrLocalTranslateModelId), out v)) s.OcrLocalTranslateModelId = v;
        if (map.TryGetValue(nameof(AppSettings.OcrLocalTranslateNllbSource), out v) && !string.IsNullOrWhiteSpace(v)) s.OcrLocalTranslateNllbSource = v;
        if (map.TryGetValue(nameof(AppSettings.OcrLocalTranslateNllbTarget), out v) && !string.IsNullOrWhiteSpace(v)) s.OcrLocalTranslateNllbTarget = v;
        if (map.TryGetValue(nameof(AppSettings.GuidedViewAutoTts), out v) && bool.TryParse(v, out b)) s.GuidedViewAutoTts = b;
        if (map.TryGetValue(nameof(AppSettings.GuidedViewAutoTtsTranslate), out v) && bool.TryParse(v, out b)) s.GuidedViewAutoTtsTranslate = b;
        if (map.TryGetValue(nameof(AppSettings.GuidedViewAutoAdvance), out v) && bool.TryParse(v, out b)) s.GuidedViewAutoAdvance = b;
        if (map.TryGetValue(nameof(AppSettings.GuidedViewTtsBlockDelayMs), out v) && int.TryParse(v, out i)) s.GuidedViewTtsBlockDelayMs = Math.Clamp(i, 0, 60000);
        if (map.TryGetValue(nameof(AppSettings.GuidedViewAdvanceDelayMs), out v) && int.TryParse(v, out i)) s.GuidedViewAdvanceDelayMs = Math.Clamp(i, 0, 60000);
        if (map.TryGetValue(nameof(AppSettings.GuidedViewLowercaseTts), out v) && bool.TryParse(v, out b)) s.GuidedViewLowercaseTts = b;
        if (map.TryGetValue(nameof(AppSettings.GuidedViewShowTextHighlight), out v) && bool.TryParse(v, out b)) s.GuidedViewShowTextHighlight = b;
        if (map.TryGetValue(nameof(AppSettings.GuidedViewHighlightColor), out v) && !string.IsNullOrWhiteSpace(v)) s.GuidedViewHighlightColor = v;
        if (map.TryGetValue(nameof(AppSettings.GuidedViewHighlightThickness), out v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) s.GuidedViewHighlightThickness = Math.Clamp(d, 1.0, 8.0);
        if (map.TryGetValue(nameof(AppSettings.GuidedViewHighlightFillEnabled), out v) && bool.TryParse(v, out b)) s.GuidedViewHighlightFillEnabled = b;
        if (map.TryGetValue(nameof(AppSettings.GuidedViewHighlightFillColor), out v) && !string.IsNullOrWhiteSpace(v)) s.GuidedViewHighlightFillColor = v;
        if (map.TryGetValue(nameof(AppSettings.GuidedViewHighlightFillOpacity), out v) && int.TryParse(v, out i)) s.GuidedViewHighlightFillOpacity = Math.Clamp(i, 0, 90);

        return s;
    }

    public void Set(string key, object? value)
    {
        var str = value switch
        {
            null => "",
            double d => d.ToString(CultureInfo.InvariantCulture),
            float f => f.ToString(CultureInfo.InvariantCulture),
            IFormattable fmt => fmt.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? ""
        };

        lock (_db.SyncRoot)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO Settings (Key, Value) VALUES ($k, $v)
                ON CONFLICT(Key) DO UPDATE SET Value = excluded.Value;
                """;
            cmd.Parameters.AddWithValue("$k", key);
            cmd.Parameters.AddWithValue("$v", str);
            cmd.ExecuteNonQuery();
        }
    }

    public void SaveAll(AppSettings s)
    {
        var entries = new (string Key, object? Val)[]
        {
            (nameof(AppSettings.Language), s.Language),
            (nameof(AppSettings.Theme), s.Theme),
            (nameof(AppSettings.LibraryCardScaleIndex), s.LibraryCardScaleIndex),
            (nameof(AppSettings.ReaderBg), s.ReaderBg),
            (DefaultViewModeKey, s.ViewMode),
            (nameof(AppSettings.FitMode), s.FitMode),
            (nameof(AppSettings.MangaMode), s.MangaMode),
            (nameof(AppSettings.DoubleCoverOffset), s.DoubleCoverOffset),
            (nameof(AppSettings.NightFilter), s.NightFilter),
            (nameof(AppSettings.NightFilterIntensity), s.NightFilterIntensity),
            (nameof(AppSettings.Brightness), s.Brightness),
            (nameof(AppSettings.Contrast), s.Contrast),
            (nameof(AppSettings.Sharp), s.Sharp),
            (nameof(AppSettings.AutoLevels), s.AutoLevels),
            (nameof(AppSettings.AutoCrop), s.AutoCrop),
            (nameof(AppSettings.Rotation), s.Rotation),
            (nameof(AppSettings.PrecachePages), s.PrecachePages),
            (nameof(AppSettings.EnableThumbnailCache), s.EnableThumbnailCache),
            (nameof(AppSettings.ShowThumbFolders), s.ShowThumbFolders),
            (nameof(AppSettings.ThumbnailCacheMinPages), s.ThumbnailCacheMinPages),
            (nameof(AppSettings.ThumbSize), s.ThumbSize),
            (nameof(AppSettings.ThumbPanelWidth), s.ThumbPanelWidth),
            (nameof(AppSettings.MagnifierSize), s.MagnifierSize),
            (nameof(AppSettings.MagnifierZoom), s.MagnifierZoom),
            (nameof(AppSettings.ContinuePrevious), s.ContinuePrevious),
            (nameof(AppSettings.EndOfComicAction), s.EndOfComicAction),
            (nameof(AppSettings.ExportFormat), s.ExportFormat),
            (nameof(AppSettings.ExportQuality), s.ExportQuality),
            (nameof(AppSettings.ExportScaleMode), s.ExportScaleMode),
            (nameof(AppSettings.ExportScaleValue), s.ExportScaleValue),
            (nameof(AppSettings.ExportThreads), s.ExportThreads),
            (nameof(AppSettings.ExportOutputFolder), s.ExportOutputFolder),
            (nameof(AppSettings.ExportFileSuffix), s.ExportFileSuffix),
            (nameof(AppSettings.LogFilePath), s.LogFilePath),
            (nameof(AppSettings.WindowWidth), s.WindowWidth),
            (nameof(AppSettings.WindowHeight), s.WindowHeight),
            (nameof(AppSettings.WindowX), s.WindowX),
            (nameof(AppSettings.WindowY), s.WindowY),
            (nameof(AppSettings.WindowMaximized), s.WindowMaximized),
            (nameof(AppSettings.WindowFullscreen), s.WindowFullscreen),
            (nameof(AppSettings.EpubReadingMode), s.EpubReadingMode),
            (nameof(AppSettings.EpubTheme), s.EpubTheme),
            (nameof(AppSettings.EpubFontFamily), s.EpubFontFamily),
            (nameof(AppSettings.EpubFontKey), s.EpubFontKey),
            (nameof(AppSettings.EpubJustify), s.EpubJustify),
            (nameof(AppSettings.EpubBoldText), s.EpubBoldText),
            (nameof(AppSettings.EpubCustomBg), s.EpubCustomBg),
            (nameof(AppSettings.EpubCustomFg), s.EpubCustomFg),
            (nameof(AppSettings.EpubFontSize), s.EpubFontSize),
            (nameof(AppSettings.EpubLineHeight), s.EpubLineHeight),
            (nameof(AppSettings.EpubMaxWidth), s.EpubMaxWidth),
            (nameof(AppSettings.EpubMarginTop), s.EpubMarginTop),
            (nameof(AppSettings.EpubMarginBottom), s.EpubMarginBottom),
            (nameof(AppSettings.EpubMarginLeft), s.EpubMarginLeft),
            (nameof(AppSettings.EpubMarginRight), s.EpubMarginRight),
            (nameof(AppSettings.EpubTocWidth), s.EpubTocWidth),
            (nameof(AppSettings.EpubTocVisible), s.EpubTocVisible),
            (nameof(AppSettings.EpubSidePanelTabIndex), s.EpubSidePanelTabIndex),
            (nameof(AppSettings.EpubClickToTurnPage), s.EpubClickToTurnPage),
            (nameof(AppSettings.ComicClickToTurnPage), s.ComicClickToTurnPage),
            (nameof(AppSettings.EpubShowHighlights), s.EpubShowHighlights),
            (nameof(AppSettings.EpubParagraphSpacing), s.EpubParagraphSpacing),
            (nameof(AppSettings.EpubFirstLineIndent), s.EpubFirstLineIndent),
            (nameof(AppSettings.EpubHyphenation), s.EpubHyphenation),
            (nameof(AppSettings.EpubRespectPublisherCss), s.EpubRespectPublisherCss),
            (nameof(AppSettings.EpubAvoidWidowsOrphans), s.EpubAvoidWidowsOrphans),
            (nameof(AppSettings.TtsVoiceName), s.TtsVoiceName),
            (nameof(AppSettings.TtsLanguageFilter), s.TtsLanguageFilter),
            (nameof(AppSettings.TtsAudioOutputId), s.TtsAudioOutputId),
            (nameof(AppSettings.TtsRate), s.TtsRate),
            (nameof(AppSettings.TtsVolume), s.TtsVolume),
            (nameof(AppSettings.TtsPitch), s.TtsPitch),
            (nameof(AppSettings.TtsParagraphPauseMs), s.TtsParagraphPauseMs),
            (nameof(AppSettings.TtsAutoAdvanceChapter), s.TtsAutoAdvanceChapter),
            (nameof(AppSettings.TtsHighlightParagraph), s.TtsHighlightParagraph),
            (nameof(AppSettings.TtsAutoScroll), s.TtsAutoScroll),
            (nameof(AppSettings.TtsTrackingMode), s.TtsTrackingMode),
            (nameof(AppSettings.TtsDimReadText), s.TtsDimReadText),
            (nameof(AppSettings.ExplorerRememberDriveFolder), s.ExplorerRememberDriveFolder),
            (nameof(AppSettings.ExplorerClearFilterOnNavigate), s.ExplorerClearFilterOnNavigate),
            (nameof(AppSettings.ExplorerAllowMultipleTabs), s.ExplorerAllowMultipleTabs),
            (nameof(AppSettings.AddToLibraryFromExplorer), s.AddToLibraryFromExplorer),
            (nameof(AppSettings.AddToLibraryFromExternal), s.AddToLibraryFromExternal),
            (nameof(AppSettings.ExplorerLastFolder), s.ExplorerLastFolder),
            (nameof(AppSettings.ExplorerFilterIndex), s.ExplorerFilterIndex),
            (nameof(AppSettings.ExplorerSortIndex), s.ExplorerSortIndex),
            (nameof(AppSettings.ExplorerCardScaleIndex), s.ExplorerCardScaleIndex),
            (nameof(AppSettings.ExplorerDrivePathsJson), s.ExplorerDrivePathsJson),
            (nameof(AppSettings.ExplorerSidebarOpen), s.ExplorerSidebarOpen),
            (nameof(AppSettings.ExplorerBookmarksOpen), s.ExplorerBookmarksOpen),
            (nameof(AppSettings.ExplorerSidebarWidth), s.ExplorerSidebarWidth),
            (nameof(AppSettings.ExplorerBookmarksHeight), s.ExplorerBookmarksHeight),
            (nameof(AppSettings.ExplorerShowFileSize), s.ExplorerShowFileSize),
            (nameof(AppSettings.ExplorerShowFoldersInGrid), s.ExplorerShowFoldersInGrid),
            (nameof(AppSettings.ExplorerIsDetailView), s.ExplorerIsDetailView),
            (nameof(AppSettings.ExplorerDetailScaleIndex), s.ExplorerDetailScaleIndex),
            (nameof(AppSettings.ExplorerSortDescending), s.ExplorerSortDescending),
            (nameof(AppSettings.ExplorerDetailColImageWidth), s.ExplorerDetailColImageWidth),
            (nameof(AppSettings.ExplorerDetailColNameWidth), s.ExplorerDetailColNameWidth),
            (nameof(AppSettings.ExplorerDetailColSizeWidth), s.ExplorerDetailColSizeWidth),
            (nameof(AppSettings.ExplorerDetailColDateWidth), s.ExplorerDetailColDateWidth),
            (nameof(AppSettings.OcrEngine), s.OcrEngine),
            (nameof(AppSettings.OcrLanguageTag), s.OcrLanguageTag),
            (nameof(AppSettings.OcrKeepSelectionMode), s.OcrKeepSelectionMode),
            (nameof(AppSettings.OcrTtsVoiceName), s.OcrTtsVoiceName),
            (nameof(AppSettings.OcrTtsLanguageFilter), s.OcrTtsLanguageFilter),
            (nameof(AppSettings.OcrTtsAudioOutputId), s.OcrTtsAudioOutputId),
            (nameof(AppSettings.OcrTtsRate), s.OcrTtsRate),
            (nameof(AppSettings.OcrTtsVolume), s.OcrTtsVolume),
            (nameof(AppSettings.OcrTtsPitch), s.OcrTtsPitch),
            (nameof(AppSettings.OcrTranslatedTtsVoiceName), s.OcrTranslatedTtsVoiceName),
            (nameof(AppSettings.OcrTranslatedTtsLanguageFilter), s.OcrTranslatedTtsLanguageFilter),
            (nameof(AppSettings.OcrTranslatedTtsAudioOutputId), s.OcrTranslatedTtsAudioOutputId),
            (nameof(AppSettings.OcrTranslatedTtsRate), s.OcrTranslatedTtsRate),
            (nameof(AppSettings.OcrTranslatedTtsVolume), s.OcrTranslatedTtsVolume),
            (nameof(AppSettings.OcrTranslatedTtsPitch), s.OcrTranslatedTtsPitch),
            (nameof(AppSettings.OcrLocalTranslateEnabled), s.OcrLocalTranslateEnabled),
            (nameof(AppSettings.OcrLocalTranslateModelId), s.OcrLocalTranslateModelId),
            (nameof(AppSettings.OcrLocalTranslateNllbSource), s.OcrLocalTranslateNllbSource),
            (nameof(AppSettings.OcrLocalTranslateNllbTarget), s.OcrLocalTranslateNllbTarget),
            (nameof(AppSettings.GuidedViewAutoTts), s.GuidedViewAutoTts),
            (nameof(AppSettings.GuidedViewAutoTtsTranslate), s.GuidedViewAutoTtsTranslate),
            (nameof(AppSettings.GuidedViewAutoAdvance), s.GuidedViewAutoAdvance),
            (nameof(AppSettings.GuidedViewTtsBlockDelayMs), s.GuidedViewTtsBlockDelayMs),
            (nameof(AppSettings.GuidedViewAdvanceDelayMs), s.GuidedViewAdvanceDelayMs),
            (nameof(AppSettings.GuidedViewLowercaseTts), s.GuidedViewLowercaseTts),
            (nameof(AppSettings.GuidedViewShowTextHighlight), s.GuidedViewShowTextHighlight),
            (nameof(AppSettings.GuidedViewHighlightColor), s.GuidedViewHighlightColor),
            (nameof(AppSettings.GuidedViewHighlightThickness), s.GuidedViewHighlightThickness),
            (nameof(AppSettings.GuidedViewHighlightFillEnabled), s.GuidedViewHighlightFillEnabled),
            (nameof(AppSettings.GuidedViewHighlightFillColor), s.GuidedViewHighlightFillColor),
            (nameof(AppSettings.GuidedViewHighlightFillOpacity), s.GuidedViewHighlightFillOpacity),
        };

        lock (_db.SyncRoot)
        {
            using var conn = _db.CreateConnection();
            using var tx = conn.BeginTransaction();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO Settings (Key, Value) VALUES ($k, $v)
                ON CONFLICT(Key) DO UPDATE SET Value = excluded.Value;
                """;
            var pK = cmd.Parameters.Add("$k", SqliteType.Text);
            var pV = cmd.Parameters.Add("$v", SqliteType.Text);

            foreach (var (k, v) in entries)
            {
                if (v is null) continue;
                pK.Value = k;
                pV.Value = v is IFormattable fmt
                    ? fmt.ToString(null, CultureInfo.InvariantCulture)
                    : v.ToString() ?? "";
                cmd.ExecuteNonQuery();
            }

            tx.Commit();
        }
    }
}
