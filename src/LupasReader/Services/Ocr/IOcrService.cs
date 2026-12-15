using SkiaSharp;

namespace LupasReader.Services.Ocr;

public sealed record OcrLanguageOption(string Tag, string DisplayName)
{
    public const string SystemLanguageTag = "auto";
}

public sealed record OcrEngineOption(string Id, string DisplayName);

public sealed record OcrTextRegion(double X, double Y, double Width, double Height);

public sealed record OcrTextLine(string Text, OcrTextRegion? Rect);

public sealed record OcrRecognitionResult(
    bool Success,
    string Text,
    string? ErrorMessage = null,
    IReadOnlyList<OcrTextRegion>? Regions = null,
    IReadOnlyList<OcrTextLine>? Lines = null);

public interface IOcrService
{
    bool IsSupported { get; }
    IReadOnlyList<OcrLanguageOption> GetAvailableLanguages(string systemLanguageLabel);
    Task<OcrRecognitionResult> RecognizeAsync(SKBitmap bitmap, string? languageTag, CancellationToken ct = default);
}

public static class OcrServiceFactory
{
    public const string EngineWindows = "windows";
    public const string EngineOnnx = "onnx";

    public static IOcrService Create() => new HybridOcrService();
}

internal sealed class UnsupportedOcrService : IOcrService
{
    public bool IsSupported => false;

    public IReadOnlyList<OcrLanguageOption> GetAvailableLanguages(string systemLanguageLabel) => [];

    public Task<OcrRecognitionResult> RecognizeAsync(SKBitmap bitmap, string? languageTag, CancellationToken ct = default)
        => Task.FromResult(new OcrRecognitionResult(false, "", "OCR is not supported on this platform."));
}
