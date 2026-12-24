using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace LupasReader.Services.Ocr;

public sealed record OcrModelFile(string LocalFileName, string Url);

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
                new("PP-OCRv5_mobile_det_infer.onnx", "https://huggingface.co/monkt/paddleocr-onnx/resolve/main/detection/v5/det.onnx")
            ]),
        new(
            Id: "det-server",
            DisplayName: "Detector PP-OCRv4 (Server)",
            Description: "Máxima precisión en fondos complejos; más pesado y lento en CPU.",
            SizeHint: "~110 MB",
            IsDefault: false,
            Files:
            [
                new("ch_PP-OCRv4_det_server_infer.onnx", "https://huggingface.co/SWHL/RapidOCR/resolve/main/PP-OCRv4/ch_PP-OCRv4_det_server_infer.onnx")
            ]),
        new(
            Id: "det",
            DisplayName: "Detector PP-OCRv4 (Mobile)",
            Description: "Detector clásico ligero y muy rápido en CPU.",
            SizeHint: "~5 MB",
            IsDefault: false,
            Files:
            [
                new("ch_PP-OCRv4_det_infer.onnx", "https://huggingface.co/SWHL/RapidOCR/resolve/main/PP-OCRv4/ch_PP-OCRv4_det_infer.onnx")
            ]),
        new(
            Id: "latin-v5",
            DisplayName: "Latin / Europeo PP-OCRv5",
            Description: "Recomendado: ES/EN/FR/IT/PT/CA/DE con acentos y signos ¡¿.",
            SizeHint: "~12 MB",
            IsDefault: true,
            Files:
            [
                new("latin_PP-OCRv5_rec_mobile_infer.onnx", "https://huggingface.co/monkt/paddleocr-onnx/resolve/main/languages/latin/rec.onnx"),
                new("latin_PP-OCRv5_rec_mobile_infer.txt", "https://huggingface.co/monkt/paddleocr-onnx/resolve/main/languages/latin/dict.txt")
            ]),
        new(
            Id: "en-v5",
            DisplayName: "Inglés PP-OCRv5",
            Description: "Especializado en inglés; mejora notable sobre v3 en cómics.",
            SizeHint: "~12 MB",
            IsDefault: false,
            Files:
            [
                new("en_PP-OCRv5_rec_mobile_infer.onnx", "https://huggingface.co/monkt/paddleocr-onnx/resolve/main/languages/english/rec.onnx"),
                new("en_PP-OCRv5_rec_mobile_infer.txt", "https://huggingface.co/monkt/paddleocr-onnx/resolve/main/languages/english/dict.txt")
            ]),
        new(
            Id: "es",
            DisplayName: "Español (v19)",
            Description: "Afinado específicamente para español.",
            SizeHint: "~11 MB",
            IsDefault: true,
            Files:
            [
                new("spanish_rec_v19.onnx", "https://huggingface.co/alfonsodlg/rapidocr-spanish/resolve/main/spanish_rec_v19.onnx"),
                new("spanish_rec_v19.txt", "https://huggingface.co/alfonsodlg/rapidocr-spanish/resolve/main/ppocr_keys_es.txt")
            ]),
        new(
            Id: "en",
            DisplayName: "Inglés PP-OCRv3",
            Description: "Clásico ligero solo para inglés.",
            SizeHint: "~10 MB",
            IsDefault: false,
            Files:
            [
                new("en_PP-OCRv3_rec_infer.onnx", "https://huggingface.co/SWHL/RapidOCR/resolve/main/PP-OCRv3/en_PP-OCRv3_rec_infer.onnx"),
                new("en_PP-OCRv3_rec_infer.txt", "https://raw.githubusercontent.com/PaddlePaddle/PaddleOCR/main/ppocr/utils/en_dict.txt")
            ]),
        new(
            Id: "multi",
            DisplayName: "Multilingüe CJK/EN PP-OCRv4",
            Description: "Chino, japonés e inglés; útil para manga.",
            SizeHint: "~11 MB",
            IsDefault: false,
            Files:
            [
                new("ch_PP-OCRv4_rec_infer.onnx", "https://huggingface.co/SWHL/RapidOCR/resolve/main/PP-OCRv4/ch_PP-OCRv4_rec_infer.onnx"),
                new("ch_PP-OCRv4_rec_infer.txt", "https://raw.githubusercontent.com/PaddlePaddle/PaddleOCR/main/ppocr/utils/ppocr_keys_v1.txt")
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
