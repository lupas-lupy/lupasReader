using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace LupasReader.Services.Translation;

public sealed record DiscoveredTranslationModel(
    TranslationModelDescriptor Descriptor,
    string FolderPath,
    string EncoderPath,
    string DecoderPath,
    bool IsMergedDecoder);

public sealed record DiscoveredBridgePair(
    string SourceLang,
    string TargetLang,
    DiscoveredTranslationModel FirstHop,
    DiscoveredTranslationModel SecondHop);

public sealed record TranslationModelInventory(
    string? ActiveFolder,
    IReadOnlyList<DiscoveredTranslationModel> Models,
    IReadOnlyList<DiscoveredBridgePair> BridgePairs)
{
    public bool HasAnyModel => Models.Count > 0;
    public DiscoveredTranslationModel? NllbModel =>
        Models.FirstOrDefault(m => m.Descriptor.Kind == TranslationModelKind.Nllb200 && m.Descriptor.IsDefault)
        ?? Models.FirstOrDefault(m => m.Descriptor.Kind == TranslationModelKind.Nllb200 &&
            m.EncoderPath.Contains("quantized", StringComparison.OrdinalIgnoreCase))
        ?? Models.FirstOrDefault(m => m.Descriptor.Kind == TranslationModelKind.Nllb200);
    public bool HasNllb => NllbModel is not null;
}

/// <summary>
/// Discovers ONNX translation models under &lt;exe&gt;\translations\ and %AppData%\LupasReader\translations\.
/// </summary>
public static class TranslationModelDiscovery
{
    public static string ExecutableTranslationsRoot => Path.Combine(AppContext.BaseDirectory, "translations");

    public static string UserDataTranslationsRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "LupasReader",
        "translations");

    public static string GetPreferredTranslationsFolder()
    {
        if (Directory.Exists(ExecutableTranslationsRoot))
            return ExecutableTranslationsRoot;
        try { Directory.CreateDirectory(UserDataTranslationsRoot); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"[TranslationModelDiscovery] No se pudo crear '{UserDataTranslationsRoot}': {ex.Message}");
        }
        return UserDataTranslationsRoot;
    }

    public static TranslationModelInventory DiscoverModels(params string[] customRoots)
    {
        var roots = customRoots.Length > 0
            ? customRoots
            : [ExecutableTranslationsRoot, UserDataTranslationsRoot];

        string? activeFolder = null;
        var discovered = new List<DiscoveredTranslationModel>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
                continue;

            activeFolder ??= root;

            foreach (var descriptor in TranslationModelCatalog.Models)
            {
                if (seenIds.Contains(descriptor.Id))
                    continue;

                string modelDir = Path.Combine(root, descriptor.FolderName);
                if (!Directory.Exists(modelDir))
                    continue;

                if (TryValidateModelFolder(descriptor, modelDir, out var model))
                {
                    discovered.Add(model!);
                    seenIds.Add(descriptor.Id);
                    activeFolder = root;
                }
            }
        }

        var bridges = ComputeEnglishBridges(discovered);
        return new TranslationModelInventory(activeFolder, discovered, bridges);
    }

    private static bool TryValidateModelFolder(
        TranslationModelDescriptor descriptor,
        string modelDir,
        out DiscoveredTranslationModel? model)
    {
        model = null;

        string? encoderPath = FindFirstExisting(modelDir, "encoder_model_quantized.onnx", "encoder_model.onnx");
        if (encoderPath is null)
            return false;

        string? mergedDecoder = FindFirstExisting(modelDir, "decoder_model_merged_quantized.onnx", "decoder_model_merged.onnx");
        string? simpleDecoder = FindFirstExisting(modelDir, "decoder_model_quantized.onnx", "decoder_model.onnx");
        string? decoderPath = mergedDecoder ?? simpleDecoder;
        if (decoderPath is null)
            return false;

        if (!FileExistsNonEmpty(Path.Combine(modelDir, "config.json")))
            return false;

        if (descriptor.Kind == TranslationModelKind.OpusMt)
        {
            if (!FileExistsNonEmpty(Path.Combine(modelDir, "source.spm")) ||
                !FileExistsNonEmpty(Path.Combine(modelDir, "vocab.json")))
                return false;
        }
        else
        {
            if (!FileExistsNonEmpty(Path.Combine(modelDir, "sentencepiece.bpe.model")) ||
                !FileExistsNonEmpty(Path.Combine(modelDir, "tokenizer.json")))
                return false;
        }

        // Verify all additional required files declared by the descriptor (e.g. .onnx_data external weights).
        foreach (var file in descriptor.Files)
        {
            if (file.Optional)
                continue;

            string local = file.LocalFileName;
            if (local.EndsWith(".onnx", StringComparison.OrdinalIgnoreCase))
                continue;

            if (!FileExistsNonEmpty(Path.Combine(modelDir, local)))
                return false;
        }

        model = new DiscoveredTranslationModel(
            Descriptor: descriptor,
            FolderPath: modelDir,
            EncoderPath: encoderPath,
            DecoderPath: decoderPath,
            IsMergedDecoder: mergedDecoder is not null);
        return true;
    }

    private static bool FileExistsNonEmpty(string fullPath)
    {
        if (!File.Exists(fullPath))
            return false;
        return new FileInfo(fullPath).Length > 0;
    }

    private static string? FindFirstExisting(string dir, params string[] names)
    {
        foreach (var name in names)
        {
            string full = Path.Combine(dir, name);
            if (FileExistsNonEmpty(full))
                return full;
        }
        return null;
    }

    private static List<DiscoveredBridgePair> ComputeEnglishBridges(IReadOnlyList<DiscoveredTranslationModel> models)
    {
        var opus = models.Where(m => m.Descriptor.Kind == TranslationModelKind.OpusMt).ToList();
        var directSet = new HashSet<(string Src, string Tgt)>(
            opus.Select(m => (m.Descriptor.SourceLang ?? "", m.Descriptor.TargetLang ?? "")));

        var toEnglish = opus.Where(m => string.Equals(m.Descriptor.TargetLang, "en", StringComparison.OrdinalIgnoreCase)).ToList();
        var fromEnglish = opus.Where(m => string.Equals(m.Descriptor.SourceLang, "en", StringComparison.OrdinalIgnoreCase)).ToList();

        var bridges = new List<DiscoveredBridgePair>();
        var seen = new HashSet<(string, string)>();

        foreach (var first in toEnglish)
        {
            string src = first.Descriptor.SourceLang ?? "";
            if (string.IsNullOrEmpty(src)) continue;

            foreach (var second in fromEnglish)
            {
                string tgt = second.Descriptor.TargetLang ?? "";
                if (string.IsNullOrEmpty(tgt) || string.Equals(src, tgt, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (directSet.Contains((src, tgt)))
                    continue;

                if (seen.Add((src, tgt)))
                    bridges.Add(new DiscoveredBridgePair(src, tgt, first, second));
            }
        }

        return bridges;
    }
}
