using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace LupasReader.Services.Ocr;

public sealed record DiscoveredOcrRecModel(
    string Tag,
    string DisplayName,
    string ModelPath,
    string? DictPath);

public sealed record OcrModelInventory(
    string? ActiveFolder,
    string? DetModelPath,
    IReadOnlyList<DiscoveredOcrRecModel> RecModels,
    int TotalOnnxCount)
{
    public bool IsReady => !string.IsNullOrEmpty(DetModelPath) && RecModels.Count > 0;
}

/// <summary>
/// Discovers PaddleOCR / RapidOCR ONNX models under &lt;exe&gt;\ocr\ and %AppData%\LupasReader\ocr\.
/// </summary>
public static class OcrModelDiscovery
{
    public static string ExecutableOcrRoot => Path.Combine(AppContext.BaseDirectory, "ocr");

    public static string UserDataOcrRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "LupasReader",
        "ocr");

    public static string GetPreferredOcrFolder()
    {
        if (Directory.Exists(ExecutableOcrRoot))
            return ExecutableOcrRoot;
        Directory.CreateDirectory(UserDataOcrRoot);
        return UserDataOcrRoot;
    }

    public static OcrModelInventory DiscoverModels(params string[] customRoots)
    {
        var roots = customRoots.Length > 0
            ? customRoots
            : [ExecutableOcrRoot, UserDataOcrRoot];

        string? activeFolder = null;
        string? detPath = null;
        int bestDetRank = 0;
        var recByTag = new Dictionary<string, (DiscoveredOcrRecModel Model, int Rank)>(StringComparer.OrdinalIgnoreCase);
        int totalOnnx = 0;

        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
                continue;

            activeFolder ??= root;

            IEnumerable<string> onnxFiles;
            try
            {
                onnxFiles = Directory.EnumerateFiles(root, "*.onnx", SearchOption.AllDirectories)
                    .OrderBy(f => f, StringComparer.OrdinalIgnoreCase);
            }
            catch
            {
                continue;
            }

            foreach (var file in onnxFiles)
            {
                totalOnnx++;
                string stem = Path.GetFileNameWithoutExtension(file);
                string lower = stem.ToLowerInvariant();

                if (IsDetModel(lower))
                {
                    int rank = GetDetRank(lower);
                    if (detPath is null || rank > bestDetRank)
                    {
                        detPath = file;
                        bestDetRank = rank;
                        activeFolder = root;
                    }
                    continue;
                }

                if (IsClsModel(lower))
                    continue;

                if (IsRecModel(lower))
                {
                    var (tag, displayName) = InferLanguageFromStem(stem, lower);
                    int rank = GetRecRank(lower);
                    if (recByTag.TryGetValue(tag, out var existing) && rank <= existing.Rank)
                        continue;

                    string? dictPath = ResolveCompanionDict(file, lower);
                    recByTag[tag] = (new DiscoveredOcrRecModel(tag, displayName, file, dictPath), rank);
                    activeFolder = root;
                }
            }
        }

        var recModels = recByTag.Values.Select(v => v.Model).ToList();
        recModels.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.CurrentCultureIgnoreCase));
        return new OcrModelInventory(activeFolder, detPath, recModels, totalOnnx);
    }

    private static int GetDetRank(string lowerStem)
    {
        bool isServer = lowerStem.Contains("server", StringComparison.Ordinal);
        if (lowerStem.Contains("v5", StringComparison.Ordinal))
            return isServer ? 5 : 4;
        if (lowerStem.Contains("v4", StringComparison.Ordinal))
            return isServer ? 3 : 2;
        return 1;
    }

    private static int GetRecRank(string lowerStem)
    {
        if (lowerStem.Contains("v5", StringComparison.Ordinal)) return 5;
        if (lowerStem.Contains("v4", StringComparison.Ordinal)) return 4;
        if (lowerStem.Contains("v3", StringComparison.Ordinal)) return 3;
        return 2;
    }

    private static bool IsDetModel(string lowerStem)
        => lowerStem.Contains("_det", StringComparison.Ordinal) ||
           lowerStem.Contains("det_", StringComparison.Ordinal) ||
           lowerStem.EndsWith("det", StringComparison.Ordinal);

    private static bool IsClsModel(string lowerStem)
        => lowerStem.Contains("_cls", StringComparison.Ordinal) ||
           lowerStem.Contains("cls_", StringComparison.Ordinal);

    private static bool IsRecModel(string lowerStem)
        => lowerStem.Contains("_rec", StringComparison.Ordinal) ||
           lowerStem.Contains("rec_", StringComparison.Ordinal) ||
           lowerStem.EndsWith("rec", StringComparison.Ordinal);

    private static (string Tag, string DisplayName) InferLanguageFromStem(string stem, string lower)
    {
        if (lower.Contains("spanish", StringComparison.Ordinal) || lower.StartsWith("es_", StringComparison.Ordinal))
            return ("es", "Español (ONNX)");
        if (lower.StartsWith("en_", StringComparison.Ordinal) || lower.Contains("_en_", StringComparison.Ordinal))
            return ("en", "English (ONNX)");
        if (lower.Contains("latin", StringComparison.Ordinal))
            return ("latin", "Latin / Europeo (ONNX)");
        if (lower.Contains("japan", StringComparison.Ordinal) || lower.StartsWith("ja_", StringComparison.Ordinal))
            return ("ja", "日本語 (ONNX)");
        if (lower.Contains("korean", StringComparison.Ordinal) || lower.StartsWith("ko_", StringComparison.Ordinal))
            return ("ko", "한국어 (ONNX)");
        if (lower.StartsWith("ch_", StringComparison.Ordinal) || lower.Contains("multi", StringComparison.Ordinal))
            return ("multi", "Multilingüe CJK/EN (ONNX)");

        return (stem, $"{stem} (ONNX)");
    }

    private static string? ResolveCompanionDict(string modelPath, string lowerStem)
    {
        string dir = Path.GetDirectoryName(modelPath) ?? "";
        string stem = Path.GetFileNameWithoutExtension(modelPath);

        string sameNameTxt = Path.Combine(dir, stem + ".txt");
        if (File.Exists(sameNameTxt))
            return sameNameTxt;

        string[] candidates;
        if (lowerStem.Contains("spanish", StringComparison.Ordinal) || lowerStem.StartsWith("es_", StringComparison.Ordinal))
            candidates = ["ppocr_keys_es.txt", "es_dict.txt", "latin_dict.txt"];
        else if (lowerStem.StartsWith("en_", StringComparison.Ordinal) || lowerStem.Contains("_en_", StringComparison.Ordinal))
            candidates = ["en_dict.txt", "ppocr_keys_v1.txt"];
        else if (lowerStem.Contains("latin", StringComparison.Ordinal))
            candidates = ["latin_dict.txt", "ppocr_keys_es.txt"];
        else
            candidates = ["ppocr_keys_v1.txt", "en_dict.txt"];

        foreach (var name in candidates)
        {
            string p = Path.Combine(dir, name);
            if (File.Exists(p))
                return p;
        }

        return null;
    }
}
