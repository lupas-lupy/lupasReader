using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace LupasReader.Services.Ocr;

public sealed record OcrModelFile(string LocalFileName, string Url, string? Sha256 = null);

public sealed record OcrModelDescriptor(
    string Id,
    string DisplayName,
    string Description,
    string SizeHint,
    bool IsDefault,
    IReadOnlyList<OcrModelFile> Files);

/// <summary>
/// Catalog of supported offline PaddleOCR / RapidOCR ONNX models (v3, v4, v5).
/// </summary>
public static class OcrModelCatalog
{
    public static IReadOnlyList<OcrModelDescriptor> Models { get; } =
    [
        new(
            Id: "det-v5",
            DisplayName: "Detector PP-OCRv5 (Mobile)",
            Description: "Detector recomendado: más preciso en bocadillos y letras inclinadas.",
            SizeHint: "~5 MB",
            IsDefault: true,
            Files:
            [
                new("PP-OCRv5_mobile_det_infer.onnx",
                    "https://huggingface.co/monkt/paddleocr-onnx/resolve/7b02d0a30a07ba2b92ad1ff5a8941ae2c633de65/detection/v5/det.onnx",
                    "61824840edf6e74581898930b8091b1b2318f4b2705a2e8a40ad3de7ac480133")
            ]),
        new(
            Id: "det-server",
            DisplayName: "Detector PP-OCRv4 (Server)",
            Description: "Máxima precisión en fondos complejos; más pesado y lento en CPU.",
            SizeHint: "~110 MB",
            IsDefault: false,
            Files:
            [
                new("ch_PP-OCRv4_det_server_infer.onnx",
                    "https://huggingface.co/SWHL/RapidOCR/resolve/1cfba2e90fc938db55889873735088de210cc173/PP-OCRv4/ch_PP-OCRv4_det_server_infer.onnx",
                    "cfa39a3f298f6d3fc71789834d15da36d11a6c59b489fc16ea4733728012f786")
            ]),
        new(
            Id: "det",
            DisplayName: "Detector PP-OCRv4 (Mobile)",
            Description: "Detector clásico ligero y muy rápido en CPU.",
            SizeHint: "~5 MB",
            IsDefault: false,
            Files:
            [
                new("ch_PP-OCRv4_det_infer.onnx",
                    "https://huggingface.co/SWHL/RapidOCR/resolve/1cfba2e90fc938db55889873735088de210cc173/PP-OCRv4/ch_PP-OCRv4_det_infer.onnx",
                    "d2a7720d45a54257208b1e13e36a8479894cb74155a5efe29462512d42f49da9")
            ]),
        new(
            Id: "latin-v5",
            DisplayName: "Latin / Europeo PP-OCRv5",
            Description: "Recomendado: ES/EN/FR/IT/PT/CA/DE con acentos y signos ¡¿.",
            SizeHint: "~12 MB",
            IsDefault: true,
            Files:
            [
                new("latin_PP-OCRv5_rec_mobile_infer.onnx",
                    "https://huggingface.co/monkt/paddleocr-onnx/resolve/7b02d0a30a07ba2b92ad1ff5a8941ae2c633de65/languages/latin/rec.onnx",
                    "614ffc2d6d3902d360fad7f1b0dd455ee45e877069d14c4e51a99dc4ef144409"),
                new("latin_PP-OCRv5_rec_mobile_infer.txt",
                    "https://huggingface.co/monkt/paddleocr-onnx/resolve/7b02d0a30a07ba2b92ad1ff5a8941ae2c633de65/languages/latin/dict.txt",
                    "3c0a8a79b612653c25f765271714f71281e4e955962c153e272b7b8c1d2b13ff")
            ]),
        new(
            Id: "en-v5",
            DisplayName: "Inglés PP-OCRv5",
            Description: "Especializado en inglés; mejora notable sobre v3 en cómics.",
            SizeHint: "~12 MB",
            IsDefault: false,
            Files:
            [
                new("en_PP-OCRv5_rec_mobile_infer.onnx",
                    "https://huggingface.co/monkt/paddleocr-onnx/resolve/7b02d0a30a07ba2b92ad1ff5a8941ae2c633de65/languages/english/rec.onnx",
                    "4e16deb22c4da6468bdca539b2cd3c8687825538b67109177c47d359ab994cd7"),
                new("en_PP-OCRv5_rec_mobile_infer.txt",
                    "https://huggingface.co/monkt/paddleocr-onnx/resolve/7b02d0a30a07ba2b92ad1ff5a8941ae2c633de65/languages/english/dict.txt",
                    "e025a66d31f327ba0c232e03f407ae8d105e1e709e7ccb3f408aa778c24e70d6")
            ]),
        new(
            Id: "es",
            DisplayName: "Español (v19)",
            Description: "Afinado específicamente para español.",
            SizeHint: "~11 MB",
            IsDefault: true,
            Files:
            [
                new("spanish_rec_v19.onnx",
                    "https://huggingface.co/alfonsodlg/rapidocr-spanish/resolve/a49dbea6a54ccecc0d67c8e5d4358c54f295a3df/spanish_rec_v19.onnx",
                    "861d912c0ded7fb119bdbad8ad8d23fdffed65aca2b928d6734cb8f2b704d6af"),
                new("spanish_rec_v19.txt",
                    "https://huggingface.co/alfonsodlg/rapidocr-spanish/resolve/a49dbea6a54ccecc0d67c8e5d4358c54f295a3df/ppocr_keys_es.txt",
                    "2b1aff015bf7f021baef0f41f3cc7b7e8441bce0bbe5c773f8aae24866177704")
            ]),
        new(
            Id: "en",
            DisplayName: "Inglés PP-OCRv3",
            Description: "Clásico ligero solo para inglés.",
            SizeHint: "~10 MB",
            IsDefault: false,
            Files:
            [
                new("en_PP-OCRv3_rec_infer.onnx",
                    "https://huggingface.co/SWHL/RapidOCR/resolve/1cfba2e90fc938db55889873735088de210cc173/PP-OCRv3/en_PP-OCRv3_rec_infer.onnx",
                    "ef7abd8bd3629ae57ea2c28b425c1bd258a871b93fd2fe7c433946ade9b5d9ea"),
                new("en_PP-OCRv3_rec_infer.txt",
                    "https://raw.githubusercontent.com/PaddlePaddle/PaddleOCR/5cf92330404ea5860077b488557bdce2268e980e/ppocr/utils/en_dict.txt",
                    "5662df9d2d03f0e8ca0d3b0649d6acbab904b6a14b3d3521463c71c37c668ce3")
            ]),
        new(
            Id: "multi",
            DisplayName: "Multilingüe CJK/EN PP-OCRv4",
            Description: "Chino, japonés e inglés; útil para manga.",
            SizeHint: "~11 MB",
            IsDefault: false,
            Files:
            [
                new("ch_PP-OCRv4_rec_infer.onnx",
                    "https://huggingface.co/SWHL/RapidOCR/resolve/1cfba2e90fc938db55889873735088de210cc173/PP-OCRv4/ch_PP-OCRv4_rec_infer.onnx",
                    "48fc40f24f6d2a207a2b1091d3437eb3cc3eb6b676dc3ef9c37384005483683b"),
                new("ch_PP-OCRv4_rec_infer.txt",
                    "https://raw.githubusercontent.com/PaddlePaddle/PaddleOCR/5cf92330404ea5860077b488557bdce2268e980e/ppocr/utils/ppocr_keys_v1.txt",
                    "a1c84d9bdb9ab29043c58896224d32941783eb821629618416dcb08f12886492")
            ])
    ];

    public static OcrModelDescriptor? FindById(string id)
        => Models.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));

    public static bool IsInstalled(OcrModelDescriptor model, params string[] roots)
    {
        var enumOpts = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true
        };

        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
                continue;

            bool allPresentAtRoot = model.Files.All(f =>
            {
                string path = Path.Combine(root, f.LocalFileName);
                return File.Exists(path) && new FileInfo(path).Length > 0;
            });
            if (allPresentAtRoot)
                return true;

            if (model.Files.Count == 0)
                continue;

            try
            {
                string firstFile = model.Files[0].LocalFileName;
                foreach (var matched in Directory.EnumerateFiles(root, firstFile, enumOpts))
                {
                    string? subDir = Path.GetDirectoryName(matched);
                    if (string.IsNullOrEmpty(subDir))
                        continue;

                    bool allCoLocated = model.Files.All(f =>
                    {
                        string path = Path.Combine(subDir, f.LocalFileName);
                        return File.Exists(path) && new FileInfo(path).Length > 0;
                    });
                    if (allCoLocated)
                        return true;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
        return false;
    }
}
