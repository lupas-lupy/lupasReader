using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SkiaSharp;

namespace LupasReader.Services.Ocr;

/// <summary>
/// Coordinates platform-native OCR (Windows WinRT) and cross-platform ONNX neural OCR.
/// When no ONNX models are present, behaves identically to the native engine.
/// </summary>
public sealed class HybridOcrService : IOcrService, IDisposable
{
    private readonly IOcrService? _windows;
    private readonly OnnxOcrService _onnx;
    private string _activeEngine = OcrServiceFactory.EngineWindows;
    private int _disposed;

    public HybridOcrService() : this(null, null, null) { }

    public HybridOcrService(IOcrService? windowsService = null, OnnxOcrService? onnxService = null, LogService? logService = null)
    {
        _windows = windowsService ?? (OperatingSystem.IsWindows() ? new WindowsOcrService(logService) : null);
        _onnx = onnxService ?? new OnnxOcrService();
    }

    public bool IsWindowsAvailable => _windows?.IsSupported == true;
    public bool IsOnnxAvailable => _onnx.IsSupported;
    public bool HasMultipleEngines => IsWindowsAvailable && IsOnnxAvailable;
    public OnnxOcrService OnnxEngine => _onnx;

    public string ActiveEngine
    {
        get
        {
            if (string.Equals(_activeEngine, OcrServiceFactory.EngineOnnx, StringComparison.OrdinalIgnoreCase) && IsOnnxAvailable)
                return OcrServiceFactory.EngineOnnx;
            if (IsWindowsAvailable)
                return OcrServiceFactory.EngineWindows;
            if (IsOnnxAvailable)
                return OcrServiceFactory.EngineOnnx;
            return OcrServiceFactory.EngineWindows;
        }
        set => _activeEngine = string.Equals(value, OcrServiceFactory.EngineOnnx, StringComparison.OrdinalIgnoreCase)
            ? OcrServiceFactory.EngineOnnx
            : OcrServiceFactory.EngineWindows;
    }

    public bool IsSupported => IsWindowsAvailable || IsOnnxAvailable;

    public void RefreshOnnxModels() => _onnx.RefreshModels();

    public IReadOnlyList<OcrEngineOption> GetAvailableEngines(string windowsLabel, string onnxLabel)
    {
        var list = new List<OcrEngineOption>();
        if (IsWindowsAvailable)
            list.Add(new OcrEngineOption(OcrServiceFactory.EngineWindows, windowsLabel));
        if (IsOnnxAvailable)
            list.Add(new OcrEngineOption(OcrServiceFactory.EngineOnnx, onnxLabel));
        return list;
    }

    private IOcrService? ResolveEngine()
    {
        if (string.Equals(ActiveEngine, OcrServiceFactory.EngineOnnx, StringComparison.OrdinalIgnoreCase) && IsOnnxAvailable)
            return _onnx;
        if (IsWindowsAvailable)
            return _windows;
        if (IsOnnxAvailable)
            return _onnx;
        return null;
    }

    public IReadOnlyList<OcrLanguageOption> GetAvailableLanguages(string systemLanguageLabel)
        => ResolveEngine()?.GetAvailableLanguages(systemLanguageLabel) ?? [];

    public Task<OcrRecognitionResult> RecognizeAsync(SKBitmap bitmap, string? languageTag, CancellationToken ct = default)
        => ResolveEngine()?.RecognizeAsync(bitmap, languageTag, ct)
           ?? Task.FromResult(new OcrRecognitionResult(false, "", "No OCR engine is available."));

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _onnx.Dispose();
        (_windows as IDisposable)?.Dispose();
    }
}
