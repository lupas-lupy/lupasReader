using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace LupasReader.Services.Epub;

public sealed record PiperVoiceDescriptor(
    string Id,
    string LanguageGroup,
    string DisplayName,
    string Description,
    string SizeHint,
    bool IsDefault,
    string? OnnxSha256 = null,
    string? JsonSha256 = null,
    string? ModelCardSha256 = null);

/// <summary>
/// Catalog of common offline Piper TTS voices grouped by language.
/// </summary>
public static class PiperVoiceCatalog
{
    public static IReadOnlyList<PiperVoiceDescriptor> Voices { get; } =
    [
        // Español
        new("es_ES-davefx-medium", "Español", "Davefx (España, Medium)", "Voz masculina en español de España.", "~60 MB", IsDefault: true,
            OnnxSha256: "d2c9224e122321aac3c33343957fff4d0f465226cb74c66b0f520ca3f8c0dd07",
            JsonSha256: "7d82d069eccca0f87963bd23c33166fe1ef6d24a6b231543931bfe692397f256",
            ModelCardSha256: "2d55d0d84100cde9d9ed88866c2625c89d333a45507d88aa8bae40f6de94c134"),
        new("es_ES-sharvard-medium", "Español", "Sharvard (España, Medium)", "2 locutores (hombre y mujer) en español de España.", "~73 MB", IsDefault: false,
            OnnxSha256: "234dc4cf0fdb53ccb76b9b2c4d7ef1330364762674c1b78c1b62d8608c528a54",
            JsonSha256: "c3d92a576c2fb5ac5120c9feeb6dd09e6577a564e20c75b91981ee1ceb441a90",
            ModelCardSha256: "05d80690fb21967f301e69a86c61b3c2320002f941a0d7f9423c805ae653b59f"),
        new("es_AR-daniela-high", "Español", "Daniela (Argentina, High)", "Voz femenina de alta calidad en español rioplatense.", "~109 MB", IsDefault: false,
            OnnxSha256: "7ceb1fc0dab349418c5b54a639ae9ee595212d7c9ea422220d8419163d5cc985",
            JsonSha256: "aedbf69647e1d754c62ecf8e0366ca5f16af3e768e3c6b5329af6eb6bde3852b",
            ModelCardSha256: "39fda44bb85009b0bd7aabb455b113e50abf1f2a2013f3264c482691105e4e3b"),
        new("es_MX-ald-medium", "Español", "Ald (México, Medium)", "Voz masculina en español de México.", "~60 MB", IsDefault: false,
            OnnxSha256: "6ca4b9bc22b3fa19792c212822186fa0f34cb73c1bdced6be83e4038aa946e10",
            JsonSha256: "94bd0137c7736b2b13ec5c04943e4a0a121b2793ad4bf20c64d625365839edc9",
            ModelCardSha256: "89135c9d70f0b127f1c58e8a227c76b944ca7f3e49cb71f7efcf09b6fdb09d71"),
        new("es_MX-claude-high", "Español", "Claude (México, High)", "Voz femenina de alta calidad en español de México.", "~60 MB", IsDefault: false,
            OnnxSha256: "3ef40a71ea63852cd8ab7e6fa7d2ecdcfa67a0b47c9c48e3f10e02ee02083ea0",
            JsonSha256: "1afc81f703c0e4cb3b4d7c0dca096b8b54a98806807f0170cf5eb5557723c12d",
            ModelCardSha256: "f03da57c1e945f6d709b01e7699d26018e145570139de52ac7569aaa8962a174"),

        // Inglés
        new("en_US-lessac-high", "Inglés", "Lessac (US, High)", "Voz femenina de alta calidad en inglés estadounidense.", "~109 MB", IsDefault: false,
            OnnxSha256: "4cabf7c3a638017137f34a1516522032d4fe3f38228a843cc9b764ddcbcd9e09",
            JsonSha256: "db42b97d9859f257bc1561b8ed980e7fb2398402050a74ddd6cbec931a92412f",
            ModelCardSha256: "7671826d947a0ffc11dd76af0bd890d93e956b00358696ad71348f21aa827100"),
        new("en_US-ryan-high", "Inglés", "Ryan (US, High)", "Voz masculina de alta calidad en inglés estadounidense.", "~115 MB", IsDefault: false,
            OnnxSha256: "b3990d7606e183ec8dbfba70a4607074f162de1a0c412e0180d1ff60bb154eca",
            JsonSha256: "c6d3b98f08315cb4bebf0d49d50fc4ff491b503c64b940cd3d5ca28543b48011",
            ModelCardSha256: "7c3b337dd4e96c3f311f476118b15d93867aefa4bee54263e250c45f759fad0d"),
        new("en_US-amy-medium", "Inglés", "Amy (US, Medium)", "Voz femenina ligera en inglés estadounidense.", "~60 MB", IsDefault: true,
            OnnxSha256: "cf9ccdec59f05adee47173f6fb4d89e8b0c5f30c178748d2572fe4efd1d2724c",
            JsonSha256: "27490c2197e3e7b566b051fc0b1dae21200e72b44c209731419effdbbe0789e5",
            ModelCardSha256: "01937275ee0231667fdfb8eec381948acdc9ace98d4bab625dd30dc55c0f3cfe"),
        new("en_GB-cori-high", "Inglés", "Cori (UK, High)", "Voz femenina de alta calidad en inglés británico.", "~109 MB", IsDefault: false,
            OnnxSha256: "470b4dd634c98f8a4850d7626ffc3dfc90774628eeef6605a6dd8f88f30a5903",
            JsonSha256: "9e7fb5b5671612c22f3c81cbe46c1ae87b031a4632bcb509e499dad6f1e2adec",
            ModelCardSha256: "136e7bd168b6c35b4a5df01a0253297e5773b5775ceae0af5160f264aa58208f"),
        new("en_GB-alba-medium", "Inglés", "Alba (UK, Medium)", "Voz femenina ligera en inglés británico.", "~60 MB", IsDefault: false,
            OnnxSha256: "1f9da809b6da1ef4190bb5dd6cce4f4af803274539e9cf9e0693085150bac3d7",
            JsonSha256: "ed4b1f015a8aae5eb26d4bdeed7b712c660f5698a0dd954aa6df9c8be60b900b",
            ModelCardSha256: "0190e1016a03c46c23f8e920f395a83fc82705ed1b49ba1ded185d7d8357dd6a"),
        new("en_GB-alan-medium", "Inglés", "Alan (UK, Medium)", "Voz masculina en inglés británico.", "~60 MB", IsDefault: false,
            OnnxSha256: "149984ff0aedb53d9d5a0051f5ce5d0532bca5237d7a8f16ec624d4d98904dd1",
            JsonSha256: "7031e69a78c5341023de991664157704abc5c2e1e8068cdf0e91c7338fcfe685",
            ModelCardSha256: "ad2fe3b0a3de14084a6704e2ec4649b4d237ffae288935deed405685b25f1228"),

        // Catalán
        new("ca_ES-upc_ona-medium", "Catalán", "Ona (UPC, Medium)", "Voz femenina en catalán.", "~60 MB", IsDefault: false,
            OnnxSha256: "d210b23fe4752d116136c34c47fe4777ddb78d79dd5076a50a483034d5df0e1d",
            JsonSha256: "b3c310d1a0dacf092ffdf3f2fd7b797ce18d33ebe70e34cf9033a91c9053741d",
            ModelCardSha256: "4f22999ff8f5763e3a3af0be0bc4b0c08556915138d41a1052c2603da90493de"),
        new("ca_ES-upc_pau-x_low", "Catalán", "Pau (UPC, x_low)", "Voz masculina ligera en catalán.", "~27 MB", IsDefault: false,
            OnnxSha256: "c936a1a78b0a795af3c2422a0f2edb26303c389ff961616902ba12e26b489071",
            JsonSha256: "f3e76f0640c73a0a87482b37e5c85dd93532127f81e37ea2875e0dace28bb1e2",
            ModelCardSha256: "82d24aa9943e3b2f7303ef863fefb31a95c270ad62083ee37af77a92c74e918e"),

        // Euskera
        new("eu_ES-maider-medium", "Euskera", "Maider (Medium)", "Voz femenina en euskera.", "~60 MB", IsDefault: false,
            OnnxSha256: "29afdb42cad95c8785384fb5bdc666f5c5915da9a7a80ec5a314835893745dec",
            JsonSha256: "4bb997fc02562fad9e7c573d54d0616c180ae8e6f69ce13795bc9c2e932f2d24",
            ModelCardSha256: "cff7ca7558392f4c1ca0c25c690ebc7a2e50f8cce8c6a477a53627feabfd1177"),
        new("eu_ES-antton-medium", "Euskera", "Antton (Medium)", "Voz masculina en euskera.", "~60 MB", IsDefault: false,
            OnnxSha256: "74b6685ac2f99414c69f7bee2578993e683943d98ceab61b77c16ba6a4406db3",
            JsonSha256: "a2acbda86fa93b70e695a92f8aa2f987a48ab52db04337758c4a3bab63c4dba2",
            ModelCardSha256: "d0404b93d7764243d2c6b555ca2673ddfcf2e7f8a081ee5839e25a675a3dd7e4"),

        // Francés
        new("fr_FR-siwis-medium", "Francés", "Siwis (Medium)", "Voz femenina en francés.", "~60 MB", IsDefault: false,
            OnnxSha256: "b1d946fd68d0347155fa59bce0a018924abbef3c1561181db45ca463d83963ef",
            JsonSha256: "3b3efdbcdcae930c40d8255527170ec5c87bf05e510b67f53d75fd028df40f43",
            ModelCardSha256: "f75d76ec577b5e7a49a7462883d31ef65383022387818a9a0b75bdaf90b9010c"),
        new("fr_FR-tom-medium", "Francés", "Tom (Medium)", "Voz masculina en francés.", "~61 MB", IsDefault: false,
            OnnxSha256: "bf65074ccdeeeeaa832e75edb1c0a513c01c9a972bdf085ff8a6e71ea234fd41",
            JsonSha256: "2f7f885ad5a0aad802e3cc24e4f57239febdcb142b4876de5d238094674361cc",
            ModelCardSha256: "ece4132df4a1ae2f90e22c9f01539aec14acb7f8dc8ded64edd2051945d0f1e9"),

        // Italiano
        new("it_IT-paola-medium", "Italiano", "Paola (Medium)", "Voz femenina en italiano.", "~60 MB", IsDefault: false,
            OnnxSha256: "f9b8658aa8c01f8280aa88488f6e7643a639b6225a81514c40440a01f6364a20",
            JsonSha256: "10e46e8534dd2d4051f1534ba6542f189f854454acea44a6d45ff464a83260fa",
            ModelCardSha256: "5213acedfdf04bacd511b8635697741a753aac40b769e64d9c52a58b56f78950"),
        new("it_IT-serena-high", "Italiano", "Serena (High)", "Voz femenina de alta calidad en italiano.", "~109 MB", IsDefault: false,
            OnnxSha256: "7462fbdf03727fb4c0c161286ad538fe6436b7e4b1c3059ef52930032475955f",
            JsonSha256: "60597bac737a20766591fe24d1315df9a3811dc3509e69bc394cdee19eccbae7",
            ModelCardSha256: "5c388e5b6df184359af472b665a4318b8da8948455dcc39eb48de408ad2d693c"),

        // Portugués
        new("pt_BR-faber-medium", "Portugués", "Faber (Brasil, Medium)", "Voz masculina en portugués de Brasil.", "~60 MB", IsDefault: false,
            OnnxSha256: "75e913eb463db0b6ac7ddf68d3e4c9ac19ace36dc3b710a81039b448352b8ffc",
            JsonSha256: "6b6801319e5a70aa4d75c63343515f55d1cd671ecd1ac511586bc16216812261",
            ModelCardSha256: "a99caaa7e04fea58294ba4dea46a7ba07fa1f7902c6dff65b6ea2be0e98c5132"),
        new("pt_PT-tugão-medium", "Portugués", "Tugão (Portugal, Medium)", "Voz masculina en portugués de Portugal.", "~60 MB", IsDefault: false,
            OnnxSha256: "f90d87efaa88ba0d24018f7e74a0ea3feeddeb407bf46332322a3824e9451219",
            JsonSha256: "511b014b3baeeb7dabc0c96b35ebdc1a039e9436f6912ec94cd85e6a7a6a533e",
            ModelCardSha256: "81ef346f74b0f33b176435437bc345ab22efde5dccd87acf6f44afc0bc7a034d"),

        // Alemán
        new("de_DE-thorsten-high", "Alemán", "Thorsten (High)", "Voz masculina de alta calidad en alemán.", "~109 MB", IsDefault: false,
            OnnxSha256: "9df1c43c61149ef9b39e618e2b861fbe41e1fcea9390b2dac62e8761573ea4f1",
            JsonSha256: "6de734444e4c3f9e33b7ebe2746dbc19b71e85f613e79c65acf623200b99a76a",
            ModelCardSha256: "a49334fc36286c9d67f007605969a33f416cc4e35eb770c9c7f716d44711fc3a"),
        new("de_DE-kerstin-medium", "Alemán", "Kerstin (Medium)", "Voz femenina en alemán.", "~60 MB", IsDefault: false,
            OnnxSha256: "c56d70475fb99248a20e60dafbcd107475e60d7e01deec18ba65201d288d015d",
            JsonSha256: "cf620f4fa16400f7e49d16b08fda3979d50f12d245870c0657e3b2e7ebf05081",
            ModelCardSha256: "839e83403012b52b1507510f28da2e782654b25d618aa99cabae5ae1a5e1a3b3")
    ];

    public static PiperVoiceDescriptor? FindById(string id)
        => Voices.FirstOrDefault(v => string.Equals(v.Id, id, StringComparison.OrdinalIgnoreCase));

    public static bool IsInstalled(string voiceId, params string[] roots)
    {
        if (string.IsNullOrWhiteSpace(voiceId))
            return false;

        int us = voiceId.IndexOf('_');
        string fam = us > 0 ? voiceId[..us] : voiceId;

        var enumOpts = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true
        };

        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
                continue;

            string onnxPath = Path.Combine(root, fam, voiceId, $"{voiceId}.onnx");
            if (File.Exists(onnxPath) && new FileInfo(onnxPath).Length > 0)
                return true;

            try
            {
                foreach (var match in Directory.EnumerateFiles(root, $"{voiceId}.onnx", enumOpts))
                {
                    if (IsInsidePreparedFolder(match, root)) continue;
                    if (new FileInfo(match).Length > 0)
                        return true;
                }
            }
            catch
            {
                // Ignore inaccessible roots.
            }
        }

        return false;
    }

    internal static bool IsInsidePreparedFolder(string filePath, string rootPath)
    {
        try
        {
            string rel = Path.GetRelativePath(rootPath, filePath);
            var parts = rel.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return parts.Any(p => string.Equals(p, ".prepared", StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }
}
