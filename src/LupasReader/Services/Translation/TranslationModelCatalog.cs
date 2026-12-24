using System;
using System.Collections.Generic;
using System.Linq;

namespace LupasReader.Services.Translation;

public enum TranslationModelKind
{
    OpusMt,
    Nllb200
}

public sealed record TranslationModelFile(
    string LocalFileName,
    string RemotePath,
    bool Optional = false);

public sealed record TranslationModelDescriptor(
    string Id,
    string FolderName,
    string RepoId,
    string DisplayName,
    string Description,
    string SizeHint,
    TranslationModelKind Kind,
    string? SourceLang,
    string? TargetLang,
    bool IsDefault,
    IReadOnlyList<TranslationModelFile> Files);

public sealed record NllbLanguageOption(
    string ShortCode,
    string NllbCode,
    string DisplayName)
{
    public override string ToString() => DisplayName;
}

/// <summary>
/// Catalog of supported offline ONNX Int8 translation models (Opus-MT pairs + NLLB-200 multilingual).
/// </summary>
public static class TranslationModelCatalog
{
    private const string HuggingFaceBase = "https://huggingface.co";

    private static readonly IReadOnlyList<TranslationModelFile> OpusMtFiles =
    [
        new("encoder_model_quantized.onnx", "onnx/encoder_model_quantized.onnx"),
        new("decoder_model_merged_quantized.onnx", "onnx/decoder_model_merged_quantized.onnx"),
        new("source.spm", "source.spm"),
        new("target.spm", "target.spm", Optional: true),
        new("vocab.json", "vocab.json"),
        new("config.json", "config.json"),
        new("generation_config.json", "generation_config.json", Optional: true)
    ];

    private static readonly IReadOnlyList<TranslationModelFile> OpusMtFp32Files =
    [
        new("encoder_model.onnx", "onnx/encoder_model.onnx"),
        new("decoder_model_merged.onnx", "onnx/decoder_model_merged.onnx"),
        new("source.spm", "source.spm"),
        new("target.spm", "target.spm", Optional: true),
        new("vocab.json", "vocab.json"),
        new("config.json", "config.json"),
        new("generation_config.json", "generation_config.json", Optional: true)
    ];

    private static readonly IReadOnlyList<TranslationModelFile> NllbFiles =
    [
        new("encoder_model_quantized.onnx", "onnx/encoder_model_quantized.onnx"),
        new("decoder_model_merged_quantized.onnx", "onnx/decoder_model_merged_quantized.onnx"),
        new("tokenizer.json", "tokenizer.json"),
        new("sentencepiece.bpe.model", "sentencepiece.bpe.model"),
        new("config.json", "config.json"),
        new("generation_config.json", "generation_config.json", Optional: true)
    ];

    private static readonly IReadOnlyList<TranslationModelFile> NllbFp32Files =
    [
        new("encoder_model.onnx", "onnx/encoder_model.onnx"),
        new("decoder_model_merged.onnx", "onnx/decoder_model_merged.onnx"),
        new("tokenizer.json", "tokenizer.json"),
        new("sentencepiece.bpe.model", "sentencepiece.bpe.model"),
        new("config.json", "config.json"),
        new("generation_config.json", "generation_config.json", Optional: true)
    ];

    private static readonly IReadOnlyList<TranslationModelFile> Nllb13BFiles =
    [
        new("encoder_model.onnx", "encoder_model.onnx"),
        new("encoder_model.onnx_data", "encoder_model.onnx_data"),
        new("decoder_model_merged.onnx", "decoder_model_merged.onnx"),
        new("decoder_model_merged.onnx_data", "decoder_model_merged.onnx_data"),
        new("tokenizer.json", "tokenizer.json"),
        new("sentencepiece.bpe.model", "sentencepiece.bpe.model"),
        new("config.json", "config.json"),
        new("generation_config.json", "generation_config.json", Optional: true)
    ];

    public static IReadOnlyList<TranslationModelDescriptor> Models { get; } =
    [
        Opus("es-en", "ES → EN", "~90 MB", "es", "en", isDefault: true),
        Opus("en-es", "EN → ES", "~90 MB", "en", "es", isDefault: true),
        Opus("fr-es", "FR → ES", "~90 MB", "fr", "es", isDefault: false),
        Opus("it-es", "IT → ES", "~90 MB", "it", "es", isDefault: false),
        Opus("es-it", "ES → IT", "~90 MB", "es", "it", isDefault: false),
        Opus("en-fr", "EN → FR", "~90 MB", "en", "fr", isDefault: false),
        Opus("fr-en", "FR → EN", "~90 MB", "fr", "en", isDefault: false),
        Opus("it-en", "IT → EN", "~90 MB", "it", "en", isDefault: false),
        Opus("en-it", "EN → IT", "~90 MB", "en", "it", isDefault: false),
        Opus("en-de", "EN → DE", "~90 MB", "en", "de", isDefault: false),
        Opus("de-en", "DE → EN", "~90 MB", "de", "en", isDefault: false),
        Opus("es-de", "ES → DE", "~90 MB", "es", "de", isDefault: false),
        OpusFp32("es-en", "ES → EN", "~300 MB", "es", "en"),
        OpusFp32("en-es", "EN → ES", "~300 MB", "en", "es"),
        new TranslationModelDescriptor(
            Id: "nllb-200",
            FolderName: "nllb-200-distilled-600M",
            RepoId: "Xenova/nllb-200-distilled-600M",
            DisplayName: "NLLB-200 Distilled 600M (Multilingüe)",
            Description: "Modelo único para ~200 idiomas (ONNX Int8); más pesado y lento en CPU.",
            SizeHint: "~700 MB",
            Kind: TranslationModelKind.Nllb200,
            SourceLang: null,
            TargetLang: null,
            IsDefault: false,
            Files: NllbFiles),
        new TranslationModelDescriptor(
            Id: "nllb-200-fp32",
            FolderName: "nllb-200-distilled-600M-fp32",
            RepoId: "Xenova/nllb-200-distilled-600M",
            DisplayName: "NLLB-200 Distilled 600M (FP32)",
            Description: "Versión sin cuantizar (FP32) para ~200 idiomas; mayor precisión y consumo.",
            SizeHint: "~2.4 GB",
            Kind: TranslationModelKind.Nllb200,
            SourceLang: null,
            TargetLang: null,
            IsDefault: false,
            Files: NllbFp32Files),
        new TranslationModelDescriptor(
            Id: "nllb-200-1.3b",
            FolderName: "nllb-200-distilled-1.3B",
            RepoId: "playmak3r/nllb-200-distilled-1.3B-onnx",
            DisplayName: "NLLB-200 Distilled 1.3B (FP32)",
            Description: "Modelo grande de ~200 idiomas sin cuantizar; máxima calidad, muy pesado y lento en CPU.",
            SizeHint: "~7.5 GB",
            Kind: TranslationModelKind.Nllb200,
            SourceLang: null,
            TargetLang: null,
            IsDefault: false,
            Files: Nllb13BFiles)
    ];

    public static IReadOnlyList<NllbLanguageOption> NllbLanguages { get; } =
    [
        new("es", "spa_Latn", "Español (spa_Latn)"),
        new("en", "eng_Latn", "English (eng_Latn)"),
        new("fr", "fra_Latn", "Français (fra_Latn)"),
        new("it", "ita_Latn", "Italiano (ita_Latn)"),
        new("pt", "por_Latn", "Português (por_Latn)"),
        new("ca", "cat_Latn", "Català (cat_Latn)"),
        new("de", "deu_Latn", "Deutsch (deu_Latn)"),
        new("gl", "glg_Latn", "Galego (glg_Latn)"),
        new("eu", "eus_Latn", "Euskara (eus_Latn)"),
        new("nl", "nld_Latn", "Nederlands (nld_Latn)"),
        new("pl", "pol_Latn", "Polski (pol_Latn)"),
        new("ru", "rus_Cyrl", "Русский (rus_Cyrl)"),
        new("ja", "jpn_Jpan", "日本語 (jpn_Jpan)"),
        new("zh", "zho_Hans", "中文 (zho_Hans)"),
        new("ko", "kor_Hang", "한국어 (kor_Hang)"),
        new("ar", "arb_Arab", "العربية (arb_Arab)")
    ];

    public static TranslationModelDescriptor? FindById(string id)
        => Models.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));

    public static string GetRemoteUrl(TranslationModelDescriptor model, TranslationModelFile file)
        => $"{HuggingFaceBase}/{model.RepoId}/resolve/main/{file.RemotePath}";

    private static TranslationModelDescriptor Opus(
        string id,
        string displayName,
        string sizeHint,
        string src,
        string tgt,
        bool isDefault)
        => new(
            Id: id,
            FolderName: $"opus-mt-{id}",
            RepoId: $"Xenova/opus-mt-{id}",
            DisplayName: $"Opus-MT {displayName}",
            Description: "Par directo ONNX Int8, rápido y ligero en CPU.",
            SizeHint: sizeHint,
            Kind: TranslationModelKind.OpusMt,
            SourceLang: src,
            TargetLang: tgt,
            IsDefault: isDefault,
            Files: OpusMtFiles);

    private static TranslationModelDescriptor OpusFp32(
        string id,
        string displayName,
        string sizeHint,
        string src,
        string tgt)
        => new(
            Id: $"{id}-fp32",
            FolderName: $"opus-mt-{id}-fp32",
            RepoId: $"Xenova/opus-mt-{id}",
            DisplayName: $"Opus-MT {displayName} (FP32)",
            Description: "Par directo sin cuantizar (FP32); mayor precisión que Int8, más pesado.",
            SizeHint: sizeHint,
            Kind: TranslationModelKind.OpusMt,
            SourceLang: src,
            TargetLang: tgt,
            IsDefault: false,
            Files: OpusMtFp32Files);
}
