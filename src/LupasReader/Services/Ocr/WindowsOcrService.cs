using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using SkiaSharp;

namespace LupasReader.Services.Ocr;

[SupportedOSPlatform("windows")]
public sealed class WindowsOcrService : IOcrService
{
    public const string SystemLanguageTag = OcrLanguageOption.SystemLanguageTag;
    private readonly LogService? _log;

    public WindowsOcrService(LogService? logService = null)
    {
        _log = logService;
    }

    // WinRT IIDs
    private static readonly Guid IID_IAsyncInfo = new("00000036-0000-0000-C000-000000000046");
    private static readonly Guid IID_IOcrEngineStatics = new("5BFFA85A-3384-3540-9940-699120D428A8");
    private static readonly Guid IID_IOcrEngine = new("5A14BC41-5B76-3140-B680-8825562683AC");
    private static readonly Guid IID_IOcrResult = new("9BD235B2-175B-3D6A-92E2-388C206E2F63");
    private static readonly Guid IID_IOcrLine = new("0043A16F-E31F-3A24-899C-D444BD088124");
    private static readonly Guid IID_ILanguageFactory = new("9B0252AC-0C27-44F8-B792-9793FB66C63E");
    private static readonly Guid IID_ILanguage = new("EA79A752-F7C2-4265-B1BD-C4DEC4E4F080");
    private static readonly Guid IID_IBufferFactory = new("71AF914D-C10F-484B-BC50-14BC623B3A27");
    private static readonly Guid IID_IBuffer = new("905A0FE0-BC53-11DF-8C49-001E4FC686DA");
    private static readonly Guid IID_IBufferByteAccess = new("905A0FEF-BC53-11DF-8C49-001E4FC686DA");
    private static readonly Guid IID_ISoftwareBitmapStatics = new("DF0385DB-672F-4A9D-806E-C2442F343E86");

    private const int BitmapPixelFormatBgra8 = 87;
    private const uint RoInitMultithreaded = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct WinRtRect
    {
        public float X;
        public float Y;
        public float Width;
        public float Height;
    }

    public bool IsSupported => OperatingSystem.IsWindows();

    public unsafe IReadOnlyList<OcrLanguageOption> GetAvailableLanguages(string systemLanguageLabel)
    {
        var list = new List<OcrLanguageOption>
        {
            new(SystemLanguageTag, systemLanguageLabel)
        };

        try
        {
            EnsureRoInitialized();
            IntPtr statics = GetActivationFactory("Windows.Media.Ocr.OcrEngine", IID_IOcrEngineStatics);
            if (statics == IntPtr.Zero) return list;
            try
            {
                // IOcrEngineStatics::get_AvailableRecognizerLanguages (slot 7)
                var getAvail = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)VTable(statics, 7);
                IntPtr vecView = IntPtr.Zero;
                int hr = getAvail(statics, &vecView);
                if (hr < 0 || vecView == IntPtr.Zero) return list;

                try
                {
                    var getSize = (delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)VTable(vecView, 7);
                    var getAt = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)VTable(vecView, 6);
                    uint count = 0;
                    if (getSize(vecView, &count) < 0) return list;

                    for (uint i = 0; i < count; i++)
                    {
                        IntPtr langPtr = IntPtr.Zero;
                        if (getAt(vecView, i, &langPtr) >= 0 && langPtr != IntPtr.Zero)
                        {
                            try
                            {
                                string tag = GetHStringProp(langPtr, 6); // ILanguage::get_LanguageTag
                                string display = GetHStringProp(langPtr, 7); // ILanguage::get_DisplayName
                                if (!string.IsNullOrWhiteSpace(tag))
                                {
                                    list.Add(new OcrLanguageOption(tag, string.IsNullOrWhiteSpace(display) ? tag : display));
                                }
                            }
                            finally
                            {
                                Marshal.Release(langPtr);
                            }
                        }
                    }
                }
                finally
                {
                    Marshal.Release(vecView);
                }
            }
            finally
            {
                Marshal.Release(statics);
            }
        }
        catch (Exception ex)
        {
            // Fallback to system language option only
            if (_log is not null)
                _log.Warn("WindowsOcr", "No se pudieron enumerar los idiomas OCR de Windows", ex);
            else
                Trace.TraceWarning($"[WindowsOcr] Error enumerando idiomas OCR: {ex.Message}");
        }

        return list;
    }

    public async Task<OcrRecognitionResult> RecognizeAsync(SKBitmap bitmap, string? languageTag, CancellationToken ct = default)
    {
        if (bitmap is null || bitmap.Width <= 0 || bitmap.Height <= 0)
            return new OcrRecognitionResult(false, "");

        ct.ThrowIfCancellationRequested();

        // AI-09: using fuera de Task.Run garantiza Dispose incluso si ct cancela antes de arrancar el worker.
        using var snapshot = bitmap.Copy();
        if (snapshot is null)
            return new OcrRecognitionResult(false, "");

        return await Task.Run(() => RecognizeOnWorkerAsync(snapshot, languageTag, ct), ct).ConfigureAwait(false);
    }

    private async Task<OcrRecognitionResult> RecognizeOnWorkerAsync(SKBitmap bitmap, string? languageTag, CancellationToken ct)
    {
        var firstPass = await RecognizeSinglePassAsync(bitmap, languageTag, invert: false, ct).ConfigureAwait(false);
        if (firstPass.Success && !string.IsNullOrWhiteSpace(firstPass.Text))
            return firstPass;

        if (Math.Max(bitmap.Width, bitmap.Height) < 220)
        {
            var retryAspect = await RecognizeSinglePassAsync(bitmap, languageTag, invert: false, ct, overrideScale: 2.0, overrideScaleY: 2.5, overridePadPx: 60).ConfigureAwait(false);
            if (retryAspect.Success && !string.IsNullOrWhiteSpace(retryAspect.Text))
                return retryAspect;

            var retryDown = await RecognizeSinglePassAsync(bitmap, languageTag, invert: false, ct, overrideScale: 0.75, overridePadPx: 60).ConfigureAwait(false);
            if (retryDown.Success && !string.IsNullOrWhiteSpace(retryDown.Text))
                return retryDown;

            var retryThick2 = await RecognizeSinglePassAsync(bitmap, languageTag, invert: false, ct, overrideScale: 2.0, overridePadPx: 60, thickenPasses: 1).ConfigureAwait(false);
            if (retryThick2.Success && !string.IsNullOrWhiteSpace(retryThick2.Text))
                return retryThick2;

            var retryThick3 = await RecognizeSinglePassAsync(bitmap, languageTag, invert: false, ct, overrideScale: 3.0, overridePadPx: 60, thickenPasses: 2).ConfigureAwait(false);
            if (retryThick3.Success && !string.IsNullOrWhiteSpace(retryThick3.Text))
                return retryThick3;
        }

        ct.ThrowIfCancellationRequested();
        var invertedPass = await RecognizeSinglePassAsync(bitmap, languageTag, invert: true, ct).ConfigureAwait(false);
        return invertedPass.Success && !string.IsNullOrWhiteSpace(invertedPass.Text)
            ? invertedPass
            : firstPass;
    }

    private async Task<OcrRecognitionResult> RecognizeSinglePassAsync(
        SKBitmap bitmap,
        string? languageTag,
        bool invert,
        CancellationToken ct,
        double? overrideScale = null,
        double? overrideScaleY = null,
        int? overridePadPx = null,
        int thickenPasses = 0)
    {
        using var prepared = PrepareBitmapForOcr(bitmap, invert, out double prepScaleX, out double prepScaleY, out int padPx, overrideScale, overrideScaleY, overridePadPx, thickenPasses);
        return await RecognizePreparedBitmapAsync(prepared, languageTag, prepScaleX, prepScaleY, padPx, ct).ConfigureAwait(false);
    }

    private async Task<OcrRecognitionResult> RecognizePreparedBitmapAsync(
        SKBitmap prepared,
        string? languageTag,
        double prepScaleX,
        double prepScaleY,
        int padPx,
        CancellationToken ct)
    {
        IntPtr engine = IntPtr.Zero;
        IntPtr swBitmap = IntPtr.Zero;
        IntPtr asyncOp = IntPtr.Zero;
        try
        {
            if (!TryStartRecognize(prepared, languageTag, out engine, out swBitmap, out asyncOp))
                return new OcrRecognitionResult(false, "");

            while (true)
            {
                ct.ThrowIfCancellationRequested();
                int state = PollAsyncOperation(asyncOp, out IntPtr ocrResult);
                if (state == 1) // Completed
                {
                    if (ocrResult == IntPtr.Zero)
                        return new OcrRecognitionResult(false, "");
                    try
                    {
                        string text = ExtractTextAndRegionsFromOcrResult(ocrResult, prepScaleX, prepScaleY, padPx, out var regions, out var lines);
                        return new OcrRecognitionResult(!string.IsNullOrWhiteSpace(text), text, Regions: regions, Lines: lines);
                    }
                    finally
                    {
                        ReleasePtr(ocrResult);
                    }
                }
                if (state != 0) // Canceled or Error
                    return new OcrRecognitionResult(false, "");

                await Task.Delay(5, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            TryCancelAsyncOperation(asyncOp);
            throw;
        }
        catch (Exception ex)
        {
            return new OcrRecognitionResult(false, "", ex.Message);
        }
        finally
        {
            ReleasePtr(asyncOp);
            ReleasePtr(swBitmap);
            ReleasePtr(engine);
        }
    }

    private static unsafe void TryCancelAsyncOperation(IntPtr asyncOp)
    {
        if (asyncOp == IntPtr.Zero)
            return;

        Guid iidAsyncInfo = IID_IAsyncInfo;
        if (Marshal.QueryInterface(asyncOp, in iidAsyncInfo, out IntPtr asyncInfo) < 0 || asyncInfo == IntPtr.Zero)
            return;

        try
        {
            // IAsyncInfo::Cancel (slot 9)
            var cancel = (delegate* unmanaged[Stdcall]<IntPtr, int>)VTable(asyncInfo, 9);
            _ = cancel(asyncInfo);
        }
        finally
        {
            Marshal.Release(asyncInfo);
        }
    }

    private static unsafe bool TryStartRecognize(
        SKBitmap prepared,
        string? languageTag,
        out IntPtr engine,
        out IntPtr swBitmap,
        out IntPtr asyncOp)
    {
        engine = IntPtr.Zero;
        swBitmap = IntPtr.Zero;
        asyncOp = IntPtr.Zero;

        EnsureRoInitialized();
        engine = CreateOcrEngine(languageTag);
        if (engine == IntPtr.Zero) return false;

        swBitmap = CreateSoftwareBitmap(prepared);
        if (swBitmap == IntPtr.Zero) return false;

        // IOcrEngine::RecognizeAsync (slot 6)
        var recognizeAsync = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)VTable(engine, 6);
        IntPtr op = IntPtr.Zero;
        int hr = recognizeAsync(engine, swBitmap, &op);
        if (hr < 0 || op == IntPtr.Zero) return false;

        asyncOp = op;
        return true;
    }

    private static unsafe int PollAsyncOperation(IntPtr asyncOp, out IntPtr result)
    {
        result = IntPtr.Zero;
        Guid iidAsyncInfo = IID_IAsyncInfo;
        if (Marshal.QueryInterface(asyncOp, in iidAsyncInfo, out IntPtr asyncInfo) < 0 || asyncInfo == IntPtr.Zero)
            return 3;

        try
        {
            var getStatus = (delegate* unmanaged[Stdcall]<IntPtr, int*, int>)VTable(asyncInfo, 7);
            int status = 0;
            if (getStatus(asyncInfo, &status) < 0)
                return 3;

            if (status == 1) // Completed
            {
                var getResults = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)VTable(asyncOp, 8);
                IntPtr res = IntPtr.Zero;
                if (getResults(asyncOp, &res) >= 0)
                    result = res;
            }
            return status;
        }
        finally
        {
            Marshal.Release(asyncInfo);
        }
    }

    private static void ReleasePtr(IntPtr ptr)
    {
        if (ptr != IntPtr.Zero)
            Marshal.Release(ptr);
    }

    private static SKBitmap PrepareBitmapForOcr(
        SKBitmap source,
        bool invert,
        out double scaleFactorX,
        out double scaleFactorY,
        out int padPx,
        double? overrideScale = null,
        double? overrideScaleY = null,
        int? overridePadPx = null,
        int thickenPasses = 0)
    {
        int maxDim = Math.Max(source.Width, source.Height);
        bool isSmallStrip = maxDim < 220;
        double scale = overrideScale ?? (isSmallStrip ? 2.0 : (maxDim < 850 ? 2.5 : (maxDim < 1400 ? 2.0 : 1.0)));
        if (maxDim * scale > 2600)
            scale = 2600.0 / maxDim;

        double scaleX = scale;
        double scaleY = overrideScaleY ?? scale;
        if (source.Height * scaleY > 2600)
            scaleY = 2600.0 / source.Height;
        padPx = overridePadPx ?? (isSmallStrip ? 64 : 24);

        int scaledW = Math.Max(1, (int)Math.Round(source.Width * scaleX));
        int scaledH = Math.Max(1, (int)Math.Round(source.Height * scaleY));
        scaleFactorX = source.Width > 0 ? (double)scaledW / source.Width : scaleX;
        scaleFactorY = source.Height > 0 ? (double)scaledH / source.Height : scaleY;
        int targetW = scaledW + padPx * 2;
        int targetH = scaledH + padPx * 2;

        var info = new SKImageInfo(targetW, targetH, SKColorType.Bgra8888, SKAlphaType.Premul);
        var dest = new SKBitmap(info);
        using var canvas = new SKCanvas(dest);
        canvas.Clear(SKColors.White);

        // Grayscale + gentle contrast boost (or inverted contrast for white-on-black text)
        float boost = isSmallStrip ? 1.15f : 1.20f;
        float c = invert ? -boost : boost;
        float t = invert ? (1.0f + (boost - 1.0f) * 0.5f) : (-(boost - 1.0f) * 0.5f);
        float rW = 0.299f * c, gW = 0.587f * c, bW = 0.114f * c;
        float[] colorMatrix =
        [
            rW, gW, bW, 0, t,
            rW, gW, bW, 0, t,
            rW, gW, bW, 0, t,
            0,  0,  0,  1, 0
        ];

        const float k = 0.18f;
        float center = 1f + 4f * k;
        float[] sharpenKernel =
        [
            0, -k, 0,
            -k, center, -k,
            0, -k, 0
        ];

        using var colorFilter = SKColorFilter.CreateColorMatrix(colorMatrix);
        using var sharpenFilter = (isSmallStrip || thickenPasses > 0)
            ? null
            : SKImageFilter.CreateMatrixConvolution(
                new SKSizeI(3, 3),
                sharpenKernel,
                1f,
                0f,
                new SKPointI(1, 1),
                SKShaderTileMode.Clamp,
                convolveAlpha: false);
        using var paint = new SKPaint
        {
            IsAntialias = true,
            ColorFilter = colorFilter,
            ImageFilter = sharpenFilter
        };

        using var img = SKImage.FromBitmap(source);
        if (img is not null)
        {
            canvas.DrawImage(
                img,
                new SKRect(0, 0, source.Width, source.Height),
                new SKRect(padPx, padPx, padPx + scaledW, padPx + scaledH),
                new SKSamplingOptions(SKCubicResampler.Mitchell),
                paint);
        }
        canvas.Flush();

        if (thickenPasses > 0)
            ApplyInkThickening(dest, thickenPasses);

        return dest;
    }

    private static unsafe void ApplyInkThickening(SKBitmap bmp, int passes)
    {
        int w = bmp.Width;
        int h = bmp.Height;
        if (w < 3 || h < 3 || passes <= 0 || bmp.ColorType != SKColorType.Bgra8888)
            return;

        IntPtr pixels = bmp.GetPixels();
        if (pixels == IntPtr.Zero)
            return;

        byte* ptr = (byte*)pixels.ToPointer();
        int rowBytes = bmp.RowBytes;
        var srcLum = new byte[w * h];
        var dstLum = new byte[w * h];

        for (int y = 0; y < h; y++)
        {
            byte* row = ptr + y * rowBytes;
            int off = y * w;
            for (int x = 0; x < w; x++)
                srcLum[off + x] = (byte)((row[x * 4 + 2] * 299 + row[x * 4 + 1] * 587 + row[x * 4 + 0] * 114) / 1000);
        }

        Array.Copy(srcLum, dstLum, srcLum.Length);

        for (int p = 0; p < passes; p++)
        {
            for (int y = 1; y < h - 1; y++)
            {
                int rowOff = y * w;
                for (int x = 1; x < w - 1; x++)
                {
                    byte minVal = 255;
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        int nOff = (y + dy) * w + x;
                        byte v0 = srcLum[nOff - 1];
                        byte v1 = srcLum[nOff];
                        byte v2 = srcLum[nOff + 1];
                        if (v0 < minVal) minVal = v0;
                        if (v1 < minVal) minVal = v1;
                        if (v2 < minVal) minVal = v2;
                    }
                    dstLum[rowOff + x] = minVal;
                }
            }

            if (p + 1 < passes)
                Array.Copy(dstLum, srcLum, dstLum.Length);
        }

        for (int y = 0; y < h; y++)
        {
            byte* row = ptr + y * rowBytes;
            int off = y * w;
            for (int x = 0; x < w; x++)
            {
                byte v = dstLum[off + x];
                row[x * 4 + 0] = v;
                row[x * 4 + 1] = v;
                row[x * 4 + 2] = v;
                row[x * 4 + 3] = 255;
            }
        }
    }

    private static unsafe IntPtr CreateOcrEngine(string? languageTag)
    {
        IntPtr statics = GetActivationFactory("Windows.Media.Ocr.OcrEngine", IID_IOcrEngineStatics);
        if (statics == IntPtr.Zero) return IntPtr.Zero;

        try
        {
            if (!string.IsNullOrWhiteSpace(languageTag) &&
                !string.Equals(languageTag, SystemLanguageTag, StringComparison.OrdinalIgnoreCase))
            {
                IntPtr lang = CreateLanguage(languageTag);
                if (lang != IntPtr.Zero)
                {
                    try
                    {
                        // IOcrEngineStatics::TryCreateFromLanguage (slot 9)
                        var tryCreateFromLang = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)VTable(statics, 9);
                        IntPtr engine = IntPtr.Zero;
                        if (tryCreateFromLang(statics, lang, &engine) >= 0 && engine != IntPtr.Zero)
                            return engine;
                    }
                    finally
                    {
                        Marshal.Release(lang);
                    }
                }
            }

            // IOcrEngineStatics::TryCreateFromUserProfileLanguages (slot 10)
            var tryCreateFromProfile = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)VTable(statics, 10);
            IntPtr profileEngine = IntPtr.Zero;
            if (tryCreateFromProfile(statics, &profileEngine) >= 0)
                return profileEngine;

            return IntPtr.Zero;
        }
        finally
        {
            Marshal.Release(statics);
        }
    }

    private static unsafe IntPtr CreateLanguage(string tag)
    {
        IntPtr factory = GetActivationFactory("Windows.Globalization.Language", IID_ILanguageFactory);
        if (factory == IntPtr.Zero) return IntPtr.Zero;

        try
        {
            IntPtr hTag = CreateHString(tag);
            try
            {
                // ILanguageFactory::CreateLanguage (slot 6)
                var createLang = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)VTable(factory, 6);
                IntPtr lang = IntPtr.Zero;
                return createLang(factory, hTag, &lang) >= 0 ? lang : IntPtr.Zero;
            }
            finally
            {
                WindowsDeleteString(hTag);
            }
        }
        finally
        {
            Marshal.Release(factory);
        }
    }

    private static unsafe IntPtr CreateSoftwareBitmap(SKBitmap bgraBitmap)
    {
        if (bgraBitmap.Width <= 0 || bgraBitmap.Height <= 0 || bgraBitmap.ColorType != SKColorType.Bgra8888)
            return IntPtr.Zero;

        int rawByteCount = bgraBitmap.ByteCount;
        if (rawByteCount <= 0)
            return IntPtr.Zero;

        IntPtr srcPixels = bgraBitmap.GetPixels();
        if (srcPixels == IntPtr.Zero)
            return IntPtr.Zero;

        uint byteCount = (uint)rawByteCount;

        IntPtr bufFactory = GetActivationFactory("Windows.Storage.Streams.Buffer", IID_IBufferFactory);
        if (bufFactory == IntPtr.Zero) return IntPtr.Zero;

        IntPtr buffer = IntPtr.Zero;
        try
        {
            // IBufferFactory::Create (slot 6)
            var createBuf = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)VTable(bufFactory, 6);
            if (createBuf(bufFactory, byteCount, &buffer) < 0 || buffer == IntPtr.Zero)
                return IntPtr.Zero;
        }
        finally
        {
            Marshal.Release(bufFactory);
        }

        try
        {
            // IBuffer::put_Length (slot 8)
            var putLength = (delegate* unmanaged[Stdcall]<IntPtr, uint, int>)VTable(buffer, 8);
            if (putLength(buffer, byteCount) < 0)
                return IntPtr.Zero;

            // Query IBufferByteAccess
            Guid iidByteAccess = IID_IBufferByteAccess;
            if (Marshal.QueryInterface(buffer, in iidByteAccess, out IntPtr byteAccess) < 0 || byteAccess == IntPtr.Zero)
                return IntPtr.Zero;

            try
            {
                // IBufferByteAccess::Buffer (slot 3)
                var getRawPtr = (delegate* unmanaged[Stdcall]<IntPtr, byte**, int>)VTable(byteAccess, 3);
                byte* destPtr = null;
                if (getRawPtr(byteAccess, &destPtr) < 0 || destPtr == null)
                    return IntPtr.Zero;

                void* srcPtr = srcPixels.ToPointer();
                Buffer.MemoryCopy(srcPtr, destPtr, byteCount, byteCount);
            }
            finally
            {
                Marshal.Release(byteAccess);
            }

            IntPtr swStatics = GetActivationFactory("Windows.Graphics.Imaging.SoftwareBitmap", IID_ISoftwareBitmapStatics);
            if (swStatics == IntPtr.Zero) return IntPtr.Zero;

            try
            {
                // ISoftwareBitmapStatics::CreateCopyFromBuffer (slot 9)
                var createCopy = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, int, int, IntPtr*, int>)VTable(swStatics, 9);
                IntPtr swBmp = IntPtr.Zero;
                int hr = createCopy(swStatics, buffer, BitmapPixelFormatBgra8, bgraBitmap.Width, bgraBitmap.Height, &swBmp);
                return hr >= 0 ? swBmp : IntPtr.Zero;
            }
            finally
            {
                Marshal.Release(swStatics);
            }
        }
        finally
        {
            Marshal.Release(buffer);
        }
    }

    private static unsafe string ExtractTextAndRegionsFromOcrResult(
        IntPtr ocrResult,
        double prepScaleX,
        double prepScaleY,
        int padPx,
        out IReadOnlyList<OcrTextRegion> regions,
        out IReadOnlyList<OcrTextLine> ocrLines)
    {
        var regionList = new List<OcrTextRegion>();
        var lineList = new List<OcrTextLine>();
        regions = regionList;
        ocrLines = lineList;
        double invScaleX = prepScaleX > 0 ? 1.0 / prepScaleX : 1.0;
        double invScaleY = prepScaleY > 0 ? 1.0 / prepScaleY : 1.0;

        // IOcrResult::get_Lines (slot 6)
        var getLines = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)VTable(ocrResult, 6);
        IntPtr linesVec = IntPtr.Zero;
        if (getLines(ocrResult, &linesVec) >= 0 && linesVec != IntPtr.Zero)
        {
            try
            {
                var getSize = (delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)VTable(linesVec, 7);
                var getAt = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)VTable(linesVec, 6);
                uint count = 0;
                if (getSize(linesVec, &count) >= 0 && count > 0)
                {
                    var lines = new List<(string Text, OcrTextRegion? Rect)>((int)count);
                    for (uint i = 0; i < count; i++)
                    {
                        IntPtr linePtr = IntPtr.Zero;
                        if (getAt(linesVec, i, &linePtr) >= 0 && linePtr != IntPtr.Zero)
                        {
                            try
                            {
                                string rawLine = GetHStringProp(linePtr, 7); // IOcrLine::get_Text (slot 7)
                                string cleaned = OcrTextPostProcessor.CleanLine(rawLine);
                                if (!string.IsNullOrEmpty(cleaned))
                                {
                                    OcrTextRegion? lineRect = TryGetLineBoundingRect(linePtr, invScaleX, invScaleY, padPx, out var parsedRect)
                                        ? parsedRect
                                        : null;
                                    if (lineRect is not null)
                                        regionList.Add(lineRect);
                                    lines.Add((cleaned, lineRect));
                                    lineList.Add(new OcrTextLine(cleaned, lineRect));
                                }
                            }
                            finally
                            {
                                Marshal.Release(linePtr);
                            }
                        }
                    }
                    if (lines.Count > 0)
                        return JoinLinesWithParagraphBreaks(lines);
                }
            }
            finally
            {
                Marshal.Release(linesVec);
            }
        }

        // Fallback: IOcrResult::get_Text (slot 8)
        return OcrTextPostProcessor.CleanLine(GetHStringProp(ocrResult, 8));
    }

    public static string JoinLinesWithParagraphBreaks(IReadOnlyList<(string Text, OcrTextRegion? Rect)> lines)
        => OcrTextPostProcessor.JoinLinesWithParagraphBreaks(lines);

    private static unsafe bool TryGetLineBoundingRect(IntPtr linePtr, double invScaleX, double invScaleY, int padPx, out OcrTextRegion rect)
    {
        rect = default!;
        // IOcrLine::get_Words (slot 6)
        var getWords = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)VTable(linePtr, 6);
        IntPtr wordsVec = IntPtr.Zero;
        if (getWords(linePtr, &wordsVec) < 0 || wordsVec == IntPtr.Zero)
            return false;

        try
        {
            var getSize = (delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)VTable(wordsVec, 7);
            var getAt = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)VTable(wordsVec, 6);
            uint count = 0;
            if (getSize(wordsVec, &count) < 0 || count == 0)
                return false;

            double minX = double.MaxValue, minY = double.MaxValue;
            double maxX = double.MinValue, maxY = double.MinValue;
            bool any = false;

            for (uint i = 0; i < count; i++)
            {
                IntPtr wordPtr = IntPtr.Zero;
                if (getAt(wordsVec, i, &wordPtr) >= 0 && wordPtr != IntPtr.Zero)
                {
                    try
                    {
                        // IOcrWord::get_BoundingRect (slot 6)
                        var getRect = (delegate* unmanaged[Stdcall]<IntPtr, WinRtRect*, int>)VTable(wordPtr, 6);
                        WinRtRect r = default;
                        if (getRect(wordPtr, &r) >= 0 && r.Width > 0 && r.Height > 0)
                        {
                            double x0 = Math.Max(0, (r.X - padPx) * invScaleX);
                            double y0 = Math.Max(0, (r.Y - padPx) * invScaleY);
                            double x1 = Math.Max(x0, (r.X + r.Width - padPx) * invScaleX);
                            double y1 = Math.Max(y0, (r.Y + r.Height - padPx) * invScaleY);
                            minX = Math.Min(minX, x0);
                            minY = Math.Min(minY, y0);
                            maxX = Math.Max(maxX, x1);
                            maxY = Math.Max(maxY, y1);
                            any = true;
                        }
                    }
                    finally
                    {
                        Marshal.Release(wordPtr);
                    }
                }
            }

            if (!any) return false;
            rect = new OcrTextRegion(minX, minY, maxX - minX, maxY - minY);
            return true;
        }
        finally
        {
            Marshal.Release(wordsVec);
        }
    }

    private static unsafe string GetHStringProp(IntPtr comPtr, int vtableSlot)
    {
        var getter = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)VTable(comPtr, vtableSlot);
        IntPtr hstr = IntPtr.Zero;
        if (getter(comPtr, &hstr) < 0 || hstr == IntPtr.Zero)
            return "";
        try
        {
            char* buf = WindowsGetStringRawBuffer(hstr, out uint len);
            if (buf == null || len == 0 || len > int.MaxValue)
                return "";
            return new string(buf, 0, (int)len);
        }
        finally
        {
            WindowsDeleteString(hstr);
        }
    }

    private static IntPtr GetActivationFactory(string className, Guid iid)
    {
        IntPtr hClass = CreateHString(className);
        if (hClass == IntPtr.Zero)
            return IntPtr.Zero;
        try
        {
            Guid localIid = iid;
            int hr = RoGetActivationFactory(hClass, ref localIid, out IntPtr factory);
            return hr >= 0 ? factory : IntPtr.Zero;
        }
        finally
        {
            WindowsDeleteString(hClass);
        }
    }

    private static IntPtr CreateHString(string value)
    {
        int hr = WindowsCreateString(value, value.Length, out IntPtr hstr);
        return hr >= 0 ? hstr : IntPtr.Zero;
    }

    internal static unsafe void ValidateVTableSlotForTest(IntPtr comPtr, int slot)
        => _ = VTable(comPtr, slot);

    private static unsafe void* VTable(IntPtr comPtr, int slot)
    {
        // AI-20: validar punteros y slot antes de desreferenciar vtable WinRT.
        if (comPtr == IntPtr.Zero)
            throw new InvalidOperationException("Null WinRT COM pointer.");
        if (slot < 0)
            throw new ArgumentOutOfRangeException(nameof(slot));
        IntPtr vtbl = *(IntPtr*)comPtr;
        if (vtbl == IntPtr.Zero)
            throw new InvalidOperationException("Null WinRT vtable pointer.");
        void* fn = ((void**)vtbl)[slot];
        if (fn == null)
            throw new InvalidOperationException($"Null WinRT vtable slot {slot}.");
        return fn;
    }

    [ThreadStatic]
    private static bool t_roInitialized;

    private static void EnsureRoInitialized()
    {
        if (t_roInitialized)
            return;

        int hr = RoInitialize(RoInitMultithreaded);
        // S_OK (0), S_FALSE (1), or RPC_E_CHANGED_MODE (0x80010106) are all fine
        if (hr >= 0 || hr == unchecked((int)0x80010106))
            t_roInitialized = true;
    }

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int RoInitialize(uint initType);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);

    [DllImport("combase.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string sourceString, int length, out IntPtr hstring);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int WindowsDeleteString(IntPtr hstring);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern unsafe char* WindowsGetStringRawBuffer(IntPtr hstring, out uint length);
}
