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
    IReadOnlyList<TranslationModelFile> Files,
    string CommitSha = "main",
    IReadOnlyDictionary<string, string>? FileSha256s = null);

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
        new("vocab.json", "vocab.json"),
        new("config.json", "config.json"),
        new("generation_config.json", "generation_config.json", Optional: true)
    ];

    private static readonly IReadOnlyList<TranslationModelFile> OpusMtFp32Files =
    [
        new("encoder_model.onnx", "onnx/encoder_model.onnx"),
        new("decoder_model_merged.onnx", "onnx/decoder_model_merged.onnx"),
        new("source.spm", "source.spm"),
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
        Opus("es-en", "ES → EN", "~90 MB", "es", "en", isDefault: true,
            commitSha: "eadfd7c658a9d8929ac3b8e996b68a68e2c7d480",
            fileSha256s: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["onnx/encoder_model_quantized.onnx"] = "c01e70f8455efc350831aa2af7ed187b16829241f0018ba07d1ba643a391bc18",
                ["onnx/decoder_model_merged_quantized.onnx"] = "4cd91ab30240d295ce907b5100826031838c672005e57e524d711122d75605fa",
                ["source.spm"] = "e236ee6d866b635c0142114f8647f39831f9d92534aa2aad75c942f6a78ad0e3",
                ["vocab.json"] = "b074b4cca0036ade5a39ea97faabd534e1015482c480fc2cb02c6481983eb163",
                ["config.json"] = "fab3a7f93185bc5aa7b419f6a1e6e74d98c8f2a506c94493d3019bf46da3478d",
                ["generation_config.json"] = "b743baabb7da4c1a2f19fe558bd6b4c0c7c3b0762fcb5ca7a48fe5a2c2219803"
            }),
        Opus("en-es", "EN → ES", "~90 MB", "en", "es", isDefault: true,
            commitSha: "4b002a4c7edd54a7ced58877258b87f7efd3f892",
            fileSha256s: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["onnx/encoder_model_quantized.onnx"] = "03434edd1147e6c49e22066e9dc5888235e99cc35a6711d1c4ea5b06455d5da9",
                ["onnx/decoder_model_merged_quantized.onnx"] = "58ee5ddd6e22d1693d8722b90c1486afb93700a4376cf28fd74175052ad530ae",
                ["source.spm"] = "4dd547c24816a335e7b0b2e63376a8f1b3cbfc671eda5ab808dd44fdadaa8791",
                ["vocab.json"] = "b074b4cca0036ade5a39ea97faabd534e1015482c480fc2cb02c6481983eb163",
                ["config.json"] = "499eae1f97eeba63172fc884f92fd727ae803b7ceb79c0f653aa4b011152af2f",
                ["generation_config.json"] = "b743baabb7da4c1a2f19fe558bd6b4c0c7c3b0762fcb5ca7a48fe5a2c2219803"
            }),
        Opus("fr-es", "FR → ES", "~90 MB", "fr", "es", isDefault: false,
            commitSha: "962338be51033b548c13dbb6f4da3ddb8c8aba0e",
            fileSha256s: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["onnx/encoder_model_quantized.onnx"] = "946954149b0179a0fb60145a3ed85da2f58868ef2e6a442a1cb4301563b70ac3",
                ["onnx/decoder_model_merged_quantized.onnx"] = "ff991f24d534a62db615697ed9555db80be28fbf9e5677d8ebb1f78c6aabc2c6",
                ["source.spm"] = "74ffc930c4af87e3bdec6dde479eb36f05152e1a657ec65dfb923baf4b5d27a9",
                ["vocab.json"] = "00298f6b835a284fc55779eb3af674807e71984169682d5156ed92184b3b0f0a",
                ["config.json"] = "20fb838043a5bd522abc2582149dfa2a0e45debe298098ef147b4b525de4a2c0",
                ["generation_config.json"] = "fa150ef0fb04d20c6c060d48d5137de791d79b1f55bb14b048c2d909691c9b58"
            }),
        Opus("it-es", "IT → ES", "~90 MB", "it", "es", isDefault: false,
            commitSha: "0eba27fe6da2208231ea5e7047b0f62241ffc2bb",
            fileSha256s: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["onnx/encoder_model_quantized.onnx"] = "3e0ef961235dc192d99555fe015ac0c28c0a93d006e98e6050a13dc45f45bb88",
                ["onnx/decoder_model_merged_quantized.onnx"] = "147aa9f62b543cb7a7a119aabc89ce26b7defab212fb2486b2bff94e09986dce",
                ["source.spm"] = "03264679b2a1831b20d3ef2cc946ac99e3acab74ad965d77c637e8253ea30cd3",
                ["vocab.json"] = "38a184f18ecef75da7e18105aeaeb0e3286cbfc66ab4c03a5238938c3fd1ee86",
                ["config.json"] = "d5ab0dee386c08e3d6cc7c497a08a663f7da3dfcbe7356e3faf47f4517d0fe88",
                ["generation_config.json"] = "4831f8ae5acf40d1033b611c9f687ac1ba38490fe1f68c23eb75b01a7f347fb7"
            }),
        Opus("es-it", "ES → IT", "~90 MB", "es", "it", isDefault: false,
            commitSha: "596c67cda7cb919f0d67221f3a31bd7df79f19d0",
            fileSha256s: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["onnx/encoder_model_quantized.onnx"] = "9e4ba8017de817880e4ad24712015e5935147479d01c25af757af24d61e3fab0",
                ["onnx/decoder_model_merged_quantized.onnx"] = "11ac94f23d5c31305d1ff16a8018292eec9b61d5514dd365de856bc6a744ef3f",
                ["source.spm"] = "65513650404974598f0fb0a3156a243c12ad57c38fcc3367c2c6aef7ed4d3865",
                ["vocab.json"] = "38a184f18ecef75da7e18105aeaeb0e3286cbfc66ab4c03a5238938c3fd1ee86",
                ["config.json"] = "f26e937b831afa67c9c7476a18eeb0de132766b8d8ec607e225f00382e8d6c2d",
                ["generation_config.json"] = "88796600a7a61d10be98e8993ba148186e7fa95a684e851e28106348cdf0229e"
            }),
        Opus("en-fr", "EN → FR", "~90 MB", "en", "fr", isDefault: false,
            commitSha: "28726206f80896b90035bd99cccd5cc1e151f916",
            fileSha256s: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["onnx/encoder_model_quantized.onnx"] = "0a81bdba62f53223740a8c6c6f58e716eba8ea1f92dfa569caf27ed5e3b6a0f7",
                ["onnx/decoder_model_merged_quantized.onnx"] = "333b244bce16023df04541c8cf9fd60aec9b0569da393c4b831d561897b0bda8",
                ["source.spm"] = "173e9f493a668fe396d599e28d414a201193094e6ffd7a4678e5aab0f6d3d838",
                ["vocab.json"] = "f2ba9c69ae20f96b8bd821239a9152be422394f980350b77907cffc183db5f2d",
                ["config.json"] = "b522b73fcc86f77981349c1df2a2e041eed0dbcbea4acf2635019cf21d51ffc0",
                ["generation_config.json"] = "f9a4824ec78c61b4a95afc43bbb6a9545a44ccf1c01d0963a286e799b9e7b256"
            }),
        Opus("fr-en", "FR → EN", "~90 MB", "fr", "en", isDefault: false,
            commitSha: "6b166a182780e118c997879d0ad5be4b53671644",
            fileSha256s: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["onnx/encoder_model_quantized.onnx"] = "e727cb26ac6bf816394c49671af69c9ae5798868fed1e40849872415dffc1772",
                ["onnx/decoder_model_merged_quantized.onnx"] = "73bc7ac8e29c42e6f212ebcc29a2991d3646a04aabb642c0036aa54b40e4e1a9",
                ["source.spm"] = "78d0e717c77053f1c4b856d8661d9cb87c64f083a35418c087b9146300e4f585",
                ["vocab.json"] = "f2ba9c69ae20f96b8bd821239a9152be422394f980350b77907cffc183db5f2d",
                ["config.json"] = "6c2851f154d7b88c7767e4fdcf8a5694a36a456bfa6cbcde1b13fdbade3b56f6",
                ["generation_config.json"] = "f9a4824ec78c61b4a95afc43bbb6a9545a44ccf1c01d0963a286e799b9e7b256"
            }),
        // AI-25: Xenova publica vocab.json y generation_config.json distintos para it-en y en-it
        // (SHA-256 verificados directamente contra HuggingFace en los commits fijados).
        Opus("it-en", "IT → EN", "~90 MB", "it", "en", isDefault: false,
            commitSha: "fd0b89b9c052adc1f2f64152f555aa17353728be",
            fileSha256s: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["onnx/encoder_model_quantized.onnx"] = "a025d2d85c90da23880116b67175e43e71921d8d2bf446b9f1eacdc86015aa4c",
                ["onnx/decoder_model_merged_quantized.onnx"] = "aebc2789cd2ef8062fbda020bac90b61e68458ba98a4c43cea63c1d2310ba2b8",
                ["source.spm"] = "1bd307e2756991d470e4b40172147f7889b46a323b1a9a2150e66274825b1f21",
                ["vocab.json"] = "08e5b03ab20b2b9b85d41aed1b36dce2650afcb6e96274a06b7869b2e06884d5",
                ["config.json"] = "4b82a23b7a91b213a934db70d0a33712a739fdd7c5686b02d89642d7dcfc7ac4",
                ["generation_config.json"] = "bab9fcae043547da07e13c701f77cf55b6b1517d6f73848c5c4476e7255da512"
            }),
        Opus("en-it", "EN → IT", "~90 MB", "en", "it", isDefault: false,
            commitSha: "075406e3c8c2c30634d4a1bd8f00c21d9e162011",
            fileSha256s: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["onnx/encoder_model_quantized.onnx"] = "b51c5110c7ba356ef01ee400d427afe162e657de1d7a2e9a40deedd811b49e6f",
                ["onnx/decoder_model_merged_quantized.onnx"] = "f9db146ed7665ea7d437dc4df564e3af5df923366de4d52aaf2c4b4e3e4ae4f1",
                ["source.spm"] = "2efff2c37e51842c2817a6770280979b5dd803cebbe2928e576d42a888f89537",
                ["vocab.json"] = "40c98ffc0013f2f09ed9127418131738ad9c2de4d8f7f52d52532332bb2bf78c",
                ["config.json"] = "1cf40ab3aa16e8b6ea7c9766981de1da705a161564c0d5ad187c1e62e5c8ee85",
                ["generation_config.json"] = "15a4ad1f54640380c5119641a6a6247862bd32dc982b8170024d9d03eb3831a2"
            }),
        Opus("en-de", "EN → DE", "~90 MB", "en", "de", isDefault: false,
            commitSha: "1ca130c44c4c5441ef16d48aae521a424ab644f7",
            fileSha256s: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["onnx/encoder_model_quantized.onnx"] = "15834b45fabd2dfb8c6c029b3ca3e7289aeefd90ece798ce42bcf548d1bd3b8d",
                ["onnx/decoder_model_merged_quantized.onnx"] = "8b46a825964cdd182fe47cc780f0fb87d357eae1f47cf20aa63c1c09be5b510c",
                ["source.spm"] = "678f2a1177d8389f67b66299762dcc4fc567e89b07e212ba91b0c56daecf47ce",
                ["vocab.json"] = "d5acea957b265a78554999144459c5e391e0df525864edc8287bc090290baa44",
                ["config.json"] = "517955ebf66cd6523f9982851dd41771b74fb2d9c00b4933ba2922ac7a63336f",
                ["generation_config.json"] = "cd16a899388283889c6e87b903c689ce73430aaa18335415f9d9ea770606538e"
            }),
        Opus("de-en", "DE → EN", "~90 MB", "de", "en", isDefault: false,
            commitSha: "399dfd68706739fffd503f876093e455ae268a06",
            fileSha256s: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["onnx/encoder_model_quantized.onnx"] = "4cedda8f8c89b72a42b3c6cd1e7a27f2de24457093e3bf80cb3e46829641fcd8",
                ["onnx/decoder_model_merged_quantized.onnx"] = "4712800584b2d77c2f9e620bf29523e2b20b62f65ade5011ee01780e2b0ea5d3",
                ["source.spm"] = "bbd1f495eea99c8e21ae086d9146e0fa7b096c3dfdd9ba07ab8b631889df5c9b",
                ["vocab.json"] = "d5acea957b265a78554999144459c5e391e0df525864edc8287bc090290baa44",
                ["config.json"] = "6754743ec4754957d8552dad869d1314f3af6626b67446ec4cebe5e2fbaa0fc4",
                ["generation_config.json"] = "cd16a899388283889c6e87b903c689ce73430aaa18335415f9d9ea770606538e"
            }),
        Opus("es-de", "ES → DE", "~90 MB", "es", "de", isDefault: false,
            commitSha: "7f493e4b81b684478396f37de4c1ebc28ecd5855",
            fileSha256s: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["onnx/encoder_model_quantized.onnx"] = "bb5765b2b22eb48c2865c65098558cfd7e45a45f2f20aafb1cdc85a1f65c4de3",
                ["onnx/decoder_model_merged_quantized.onnx"] = "cb6d365ceaefd8141ec6cc3dfa4e2c332d03ffc891ea732efb714e230a94cc2b",
                ["source.spm"] = "d15fb47311fe1d385213350041a25dcb2f2b0ceb7d7102b7853b1405b33fd794",
                ["vocab.json"] = "d5789816a8a925181ad70fd1c452cd48d6658040e74208512ce18eee55e8e1f9",
                ["config.json"] = "269706ddaecabd11da6c6505e6b6b617a7ee06deb5cf3bc59ac65ca302c7994b",
                ["generation_config.json"] = "04bb62d9d3684e5e142a440be771079f6e962e0a7682461266cb870eb3bb60c8"
            }),
        OpusFp32("es-en", "ES → EN", "~300 MB", "es", "en",
            commitSha: "eadfd7c658a9d8929ac3b8e996b68a68e2c7d480",
            fileSha256s: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["onnx/encoder_model.onnx"] = "783d150761adf03de8e2574375a77832336003914395f80b50c9ad82095c7caa",
                ["onnx/decoder_model_merged.onnx"] = "6d2bb9fc704b42b8bf8e6e67ee6b4e865cab674706b29a10e5996ac135e5d625",
                ["source.spm"] = "e236ee6d866b635c0142114f8647f39831f9d92534aa2aad75c942f6a78ad0e3",
                ["vocab.json"] = "b074b4cca0036ade5a39ea97faabd534e1015482c480fc2cb02c6481983eb163",
                ["config.json"] = "fab3a7f93185bc5aa7b419f6a1e6e74d98c8f2a506c94493d3019bf46da3478d",
                ["generation_config.json"] = "b743baabb7da4c1a2f19fe558bd6b4c0c7c3b0762fcb5ca7a48fe5a2c2219803"
            }),
        OpusFp32("en-es", "EN → ES", "~300 MB", "en", "es",
            commitSha: "4b002a4c7edd54a7ced58877258b87f7efd3f892",
            fileSha256s: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["onnx/encoder_model.onnx"] = "ff549b1d64e45c444c938b878f7ad97d0b9aa64f51b30de049583d03ed284afc",
                ["onnx/decoder_model_merged.onnx"] = "543a46ff7d2e45897770f24df97d21a8b0a50cf312f5ee3754df587c1883e957",
                ["source.spm"] = "4dd547c24816a335e7b0b2e63376a8f1b3cbfc671eda5ab808dd44fdadaa8791",
                ["vocab.json"] = "b074b4cca0036ade5a39ea97faabd534e1015482c480fc2cb02c6481983eb163",
                ["config.json"] = "499eae1f97eeba63172fc884f92fd727ae803b7ceb79c0f653aa4b011152af2f",
                ["generation_config.json"] = "b743baabb7da4c1a2f19fe558bd6b4c0c7c3b0762fcb5ca7a48fe5a2c2219803"
            }),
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
            Files: NllbFiles,
            CommitSha: "261c31d1a5732c67cdd16d80e8d6088507c7ccea",
            FileSha256s: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["onnx/encoder_model_quantized.onnx"] = "5cde664eacba07a62f198857ec6c06e09572b1ebb77c8137f1fa99ac604a3a28",
                ["onnx/decoder_model_merged_quantized.onnx"] = "dd66608c2a4194e78f95548fa0e64f24302303698c5b09fa8e1f9e16ec00676b",
                ["tokenizer.json"] = "8ac789ad7dabea44d41537822d48c516ba358374c51813e2cba78c006e150c94",
                ["sentencepiece.bpe.model"] = "14bb8dfb35c0ffdea7bc01e56cea38b9e3d5efcdcb9c251d6b40538e1aab555a",
                ["config.json"] = "52f035acb54ac80e5ef7fe78d6967f8ddf8e8799f078d1a92a2c8168d8ff4a20",
                ["generation_config.json"] = "1ce846259ae04c572ae1863e358534bbc376ff3d3f100b1494feda6200b51de8"
            }),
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
            Files: NllbFp32Files,
            CommitSha: "261c31d1a5732c67cdd16d80e8d6088507c7ccea",
            FileSha256s: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["onnx/encoder_model.onnx"] = "d3d9f99355917d6cce7423456645e13a3a2a9f1301bfc000548d5c8960407714",
                ["onnx/decoder_model_merged.onnx"] = "004adde69878c3ef0a3fdeea9d4972d901deebeb8f45373f8b2f9abcd15204e9",
                ["tokenizer.json"] = "8ac789ad7dabea44d41537822d48c516ba358374c51813e2cba78c006e150c94",
                ["sentencepiece.bpe.model"] = "14bb8dfb35c0ffdea7bc01e56cea38b9e3d5efcdcb9c251d6b40538e1aab555a",
                ["config.json"] = "52f035acb54ac80e5ef7fe78d6967f8ddf8e8799f078d1a92a2c8168d8ff4a20",
                ["generation_config.json"] = "1ce846259ae04c572ae1863e358534bbc376ff3d3f100b1494feda6200b51de8"
            }),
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
            Files: Nllb13BFiles,
            CommitSha: "21c9ecaaf3191e44da8761e867cb4de0386cf937",
            FileSha256s: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["encoder_model.onnx"] = "4a4363c435ac5a9b29134303bed444996fae66955d3d9b0e50b81325d9196374",
                ["encoder_model.onnx_data"] = "d72068fc07f459ae261dd777722b6f27a085609c034d78d98325f428b2c7d61b",
                ["decoder_model_merged.onnx"] = "9d53cafce18debe5174671a057699cee58a4d23a613e7f8b11d81af53e8f4d17",
                ["decoder_model_merged.onnx_data"] = "af916fdcab6b6b096c95f69f668928d2ad0187f237881b338c5c46e5f08724fe",
                ["tokenizer.json"] = "ea576e70b8821af785b2752bbe892ab616e85497f8726b368c22aa03ee5a2d78",
                ["sentencepiece.bpe.model"] = "14bb8dfb35c0ffdea7bc01e56cea38b9e3d5efcdcb9c251d6b40538e1aab555a",
                ["config.json"] = "f83075477c7b2bd9166e067deb225166dfd428ad973b825c895eff0bef70b91b",
                ["generation_config.json"] = "16f483f4fd8dae9a852965cdae269a41b1428273e617ae5b0f0ca0ea8730b743"
            })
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
        => $"{HuggingFaceBase}/{model.RepoId}/resolve/{model.CommitSha}/{file.RemotePath}";

    public static string? GetFileSha256(TranslationModelDescriptor model, TranslationModelFile file)
        => model.FileSha256s is not null && model.FileSha256s.TryGetValue(file.RemotePath, out var sha)
            ? sha
            : null;

    private static TranslationModelDescriptor Opus(
        string id,
        string displayName,
        string sizeHint,
        string src,
        string tgt,
        bool isDefault,
        string commitSha,
        IReadOnlyDictionary<string, string> fileSha256s)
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
            Files: OpusMtFiles,
            CommitSha: commitSha,
            FileSha256s: fileSha256s);

    private static TranslationModelDescriptor OpusFp32(
        string id,
        string displayName,
        string sizeHint,
        string src,
        string tgt,
        string commitSha,
        IReadOnlyDictionary<string, string> fileSha256s)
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
            Files: OpusMtFp32Files,
            CommitSha: commitSha,
            FileSha256s: fileSha256s);
}
