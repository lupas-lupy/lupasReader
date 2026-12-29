using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Input;
using SkiaSharp;

namespace LupasReader.Services;

public static class PlatformService
{
    private const uint AsfwAny = unchecked((uint)-1);
    private const int SwRestore = 9;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint dwProcessId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetClipboardData(uint uFormat);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsClipboardFormatAvailable(uint format);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint RegisterClipboardFormat(string lpszFormat);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalAlloc(uint uFlags, nuint dwBytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nuint GlobalSize(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalFree(IntPtr hMem);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr ILCreateFromPathW(string pszPath);

    [DllImport("shell32.dll")]
    private static extern void ILFree(IntPtr pidl);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHOpenFolderAndSelectItems(IntPtr pidlFolder, uint cidl, IntPtr[]? apidl, uint dwFlags);

    public static void AllowPrimaryInstanceForeground()
    {
        if (!OperatingSystem.IsWindows()) return;
        try { AllowSetForegroundWindow(AsfwAny); }
        catch { }
    }

    public static void BringWindowToFront(Window win)
    {
        bool wasMinimized = win.WindowState == WindowState.Minimized;

        if (OperatingSystem.IsWindows() && win.TryGetPlatformHandle()?.Handle is { } hwnd && hwnd != IntPtr.Zero)
        {
            try
            {
                // SHL-22: ShowWindow(SW_RESTORE) restaura una ventana minimizada desde Maximizado
                // conservando su estado Maximizado (no forzar WindowState.Normal en Windows).
                if (wasMinimized || IsIconic(hwnd))
                    ShowWindow(hwnd, SwRestore);
                BringWindowToTop(hwnd);
                SetForegroundWindow(hwnd);
            }
            catch { }
        }
        else if (wasMinimized)
        {
            win.WindowState = WindowState.Normal;
        }

        bool wasTopmost = win.Topmost;
        win.Topmost = true;
        win.Activate();
        win.Topmost = wasTopmost;
        win.Focus();
    }
    public static void ShowInFolder(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return;

        try
        {
            if (Directory.Exists(filePath))
            {
                if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                {
                    // SEC-03: ArgumentList evita la inyección de argumentos a explorer.exe;
                    // GetFullPath normaliza el '\' final que rompía el entrecomillado manual.
                    var psi = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
                    psi.ArgumentList.Add(Path.GetFullPath(filePath));
                    using var _ = Process.Start(psi);
                }
                else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
                {
                    var psi = new ProcessStartInfo { FileName = "open", UseShellExecute = false };
                    psi.ArgumentList.Add(filePath);
                    using var _ = Process.Start(psi);
                }
                else
                {
                    var psi = new ProcessStartInfo { FileName = "xdg-open", UseShellExecute = false };
                    psi.ArgumentList.Add(filePath);
                    using var _ = Process.Start(psi);
                }
                return;
            }

            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                // SEC-03: API nativa del Shell (SHOpenFolderAndSelectItems) en vez de
                // interpolar la ruta en Arguments; sin parseo de comandos ni inyección.
                if (!TryOpenFolderAndSelectItemsWindows(filePath))
                {
                    var psi = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
                    psi.ArgumentList.Add("/select,");
                    psi.ArgumentList.Add(Path.GetFullPath(filePath));
                    using var _ = Process.Start(psi);
                }
            }
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                var psi = new ProcessStartInfo { FileName = "open", UseShellExecute = false };
                psi.ArgumentList.Add("-R");
                psi.ArgumentList.Add(filePath);
                using var _ = Process.Start(psi);
            }
            else
            {
                var dir = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(dir))
                {
                    var psi = new ProcessStartInfo { FileName = "xdg-open", UseShellExecute = false };
                    psi.ArgumentList.Add(dir);
                    using var _ = Process.Start(psi);
                }
            }
        }
        catch
        {
            // Ignorar si no se puede abrir el explorador
        }
    }

    /// <summary>
    /// SEC-03: abre la carpeta padre y selecciona el archivo vía SHOpenFolderAndSelectItems.
    /// Devuelve false si no se puede crear el PIDL (llamante debe usar el fallback).
    /// </summary>
    private static bool TryOpenFolderAndSelectItemsWindows(string filePath)
    {
        string fullPath = Path.GetFullPath(filePath);
        IntPtr filePidl = ILCreateFromPathW(fullPath);
        if (filePidl == IntPtr.Zero) return false;

        try
        {
            // Con cidl == 0, pidlFolder es el PIDL completo del elemento a seleccionar
            // (evita pasar un PIDL absoluto en apidl, que espera PIDLs relativos al padre).
            return SHOpenFolderAndSelectItems(filePidl, 0, null, 0) == 0;
        }
        finally
        {
            ILFree(filePidl);
        }
    }

    public static async Task<bool> CopyImageToClipboardAsync(SKBitmap bitmap, TopLevel? topLevel)
    {
        if (bitmap.Width <= 0 || bitmap.Height <= 0) return false;

        if (OperatingSystem.IsWindows())
        {
            if (CopyBitmapToWindowsClipboard(bitmap))
                return true;
        }

        if (topLevel?.Clipboard is { } clipboard)
        {
            try
            {
                using var img = SKImage.FromBitmap(bitmap);
                using var data = img?.Encode(SKEncodedImageFormat.Png, 100);
                if (data is not null)
                {
                    byte[] pngBytes = data.ToArray();
                    var dataObj = new DataObject();
                    dataObj.Set("PNG", pngBytes);
                    dataObj.Set("image/png", pngBytes);
                    dataObj.Set("public.png", pngBytes);
                    await clipboard.SetDataObjectAsync(dataObj);
                    return true;
                }
            }
            catch { }
        }

        return false;
    }

    private static unsafe bool CopyBitmapToWindowsClipboard(SKBitmap source)
    {
        int w = source.Width;
        int h = source.Height;
        // SEC-02: cálculo en long y guarda ANTES de asignar el SKBitmap BGRA32 para
        // evitar OOM/GetPixels() == 0 y desbordamiento int con imágenes ≥2 GB.
        long strideL = (long)w * 4;
        long pixelBytesL = strideL * h;
        const int headerSize = 40;
        if (w <= 0 || h <= 0 || pixelBytesL <= 0 || (long)headerSize + pixelBytesL > int.MaxValue)
            return false; // DIB de 32 bits demasiado grande
        int stride = (int)strideL;
        int pixelBytes = (int)pixelBytesL;
        nuint totalBytes = (nuint)(headerSize + pixelBytes);

        using var bgra = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bgra))
        {
            canvas.Clear(SKColors.White);
            using var img = SKImage.FromBitmap(source);
            if (img is null) return false;
            canvas.DrawImage(img, 0, 0);
        }

        IntPtr srcPtr = bgra.GetPixels();
        if (srcPtr == IntPtr.Zero) return false;

        IntPtr hMem = GlobalAlloc(0x0002 /* GMEM_MOVEABLE */, totalBytes);
        if (hMem == IntPtr.Zero) return false;

        IntPtr locked = GlobalLock(hMem);
        if (locked == IntPtr.Zero)
        {
            GlobalFree(hMem);
            return false;
        }

        try
        {
            byte* dst = (byte*)locked.ToPointer();
            var span = new Span<byte>(dst, headerSize);
            span.Clear();
            BitConverter.TryWriteBytes(span[0..4], headerSize); // biSize
            BitConverter.TryWriteBytes(span[4..8], w);          // biWidth
            BitConverter.TryWriteBytes(span[8..12], h);         // biHeight (positive = bottom-up DIB)
            BitConverter.TryWriteBytes(span[12..14], (short)1); // biPlanes
            BitConverter.TryWriteBytes(span[14..16], (short)32);// biBitCount
            BitConverter.TryWriteBytes(span[20..24], pixelBytes); // biSizeImage

            byte* src = (byte*)srcPtr.ToPointer();
            int srcStride = bgra.RowBytes;
            byte* dstPixels = dst + headerSize;
            for (int y = 0; y < h; y++)
            {
                Buffer.MemoryCopy(
                    src + (h - 1 - y) * srcStride,
                    dstPixels + y * stride,
                    stride,
                    stride);
            }
        }
        finally
        {
            GlobalUnlock(hMem);
        }

        if (!OpenClipboard(IntPtr.Zero))
        {
            GlobalFree(hMem);
            return false;
        }

        try
        {
            EmptyClipboard();
            const uint cfDib = 8;
            if (SetClipboardData(cfDib, hMem) == IntPtr.Zero)
            {
                GlobalFree(hMem);
                return false;
            }
            return true;
        }
        finally
        {
            CloseClipboard();
        }
    }

    public static void OpenUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        try
        {
            using var _ = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch { }
    }

    private const uint CfDib = 8;
    private const uint CfDibV5 = 17;

    private static uint? _pngClipboardFormat;
    private static uint PngClipboardFormat => _pngClipboardFormat ??= RegisterClipboardFormat("PNG");

    /// <summary>
    /// Comprobación rápida (sin leer datos) de si el portapapeles contiene alguna imagen.
    /// En plataformas no Windows devuelve true (optimista): la lectura real lo verificará.
    /// </summary>
    public static bool ClipboardHasImage()
    {
        if (!OperatingSystem.IsWindows()) return true;
        if (!OpenClipboard(IntPtr.Zero)) return false;
        try
        {
            if (IsClipboardFormatAvailable(PngClipboardFormat) ||
                IsClipboardFormatAvailable(CfDib) ||
                IsClipboardFormatAvailable(CfDibV5))
                return true;

            if (IsClipboardFormatAvailable(CfHDrop))
            {
                byte[]? drop = GetClipboardDataBytes(CfHDrop);
                return ParseDropFiles(drop)?.Any(f =>
                    !string.IsNullOrEmpty(f) && IsImageExtension(Path.GetExtension(f))) == true;
            }

            return false;
        }
        finally
        {
            CloseClipboard();
        }
    }

    /// <summary>
    /// Lee la imagen del portapapeles y devuelve sus bytes codificados como PNG,
    /// o null si no hay ninguna imagen legible. Orden de preferencia en Windows:
    /// PNG registrado, CF_DIBV5/CF_DIB; después, formatos de imagen de Avalonia
    /// y, como último recurso, archivos de imagen copiados desde el explorador.
    /// </summary>
    public static async Task<byte[]?> GetClipboardImagePngAsync(TopLevel? topLevel)
    {
        if (OperatingSystem.IsWindows())
        {
            byte[]? win = await ReadImageFromWindowsClipboardAsync();
            if (win is not null) return win;
        }

        if (topLevel?.Clipboard is { } clipboard)
        {
            foreach (string format in new[] { "PNG", "image/png", "png", "JPEG", "image/jpeg", "BMP", "image/bmp", "DIB", "DeviceIndependentBitmap" })
            {
                try
                {
                    if (await clipboard.GetDataAsync(format) is not byte[] bytes || bytes.Length == 0)
                        continue;

                    byte[]? png = ConvertToPng(bytes, decodeDirect: format is not ("DIB" or "DeviceIndependentBitmap"));
                    if (png is not null) return png;
                }
                catch { }
            }

            try
            {
                byte[]? raw = await clipboard.GetDataAsync("FileNames") as byte[];
                string? imgFile = ParseFileNames(raw)?.FirstOrDefault(f =>
                    !string.IsNullOrEmpty(f) &&
                    IsImageExtension(Path.GetExtension(f)));
                if (imgFile is not null)
                {
                    byte[] bytes = await File.ReadAllBytesAsync(imgFile);
                    byte[]? png = ConvertToPng(bytes, decodeDirect: true);
                    if (png is not null) return png;
                }
            }
            catch { }
        }

        return null;
    }

    private static bool IsImageExtension(string? ext)
        => ext?.ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".webp";

    /// <summary>
    /// Interpreta los bytes del formato "FileNames" del portapapeles como una
    /// lista de rutas separadas por nulos (UTF-16 o UTF-8).
    /// </summary>
    internal static List<string>? ParseFileNames(byte[]? raw)
    {
        if (raw is not { Length: > 1 }) return null;
        try
        {
            string text;
            if (raw.Length >= 2 && raw[0] == 0xFF && raw[1] == 0xFE)
            {
                text = System.Text.Encoding.Unicode.GetString(raw, 2, raw.Length - 2);
            }
            else if (raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF)
            {
                text = System.Text.Encoding.UTF8.GetString(raw, 3, raw.Length - 3);
            }
            else if (raw.Length % 2 == 0 &&
                     (raw[1] == 0 || (raw[^1] == 0 && raw[^2] == 0) || !IsValidStrictUtf8(raw)))
            {
                text = System.Text.Encoding.Unicode.GetString(raw);
            }
            else
            {
                text = System.Text.Encoding.UTF8.GetString(raw);
            }

            return text.Split('\0', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        }
        catch
        {
            return null;
        }
    }

    private static bool IsValidStrictUtf8(byte[] raw)
    {
        try
        {
            _ = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(raw);
            return true;
        }
        catch (System.Text.DecoderFallbackException)
        {
            return false;
        }
    }

    /// <summary>Decodifica bytes de imagen y los re-codifica como PNG; null si no son válidos.</summary>
    private static byte[]? ConvertToPng(byte[] bytes, bool decodeDirect)
    {
        try
        {
            using SKBitmap? bmp = decodeDirect ? SKBitmap.Decode(bytes) : DibToSKBitmap(bytes);
            if (bmp is null || bmp.Width <= 0 || bmp.Height <= 0) return null;
            using var img = SKImage.FromBitmap(bmp);
            using var data = img.Encode(SKEncodedImageFormat.Png, 100);
            return data?.ToArray();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Lee PNG/DIB o CF_HDROP del portapapeles vía Win32 y devuelve PNG normalizado.</summary>
    private static async Task<byte[]?> ReadImageFromWindowsClipboardAsync()
    {
        // SHL-22: decodificar imágenes DESPUÉS de CloseClipboard() para no bloquear el portapapeles del sistema.
        if (!TryReadWindowsClipboardPayload(out byte[]? rawPng, out byte[]? rawDib, out string? dropImageFile))
            return null;

        if (rawPng is not null)
        {
            try
            {
                using var check = SKBitmap.Decode(rawPng);
                if (check is { Width: > 0, Height: > 0 })
                    return rawPng;
            }
            catch { }
        }

        if (rawDib is not null)
        {
            byte[]? png = ConvertToPng(rawDib, decodeDirect: false);
            if (png is not null)
                return png;
        }

        if (dropImageFile is not null)
            return await ReadImageFileAsPngAsync(dropImageFile).ConfigureAwait(false);

        return null;
    }

    private static bool TryReadWindowsClipboardPayload(out byte[]? rawPng, out byte[]? rawDib, out string? dropImageFile)
    {
        rawPng = null;
        rawDib = null;
        dropImageFile = null;

        if (!OpenClipboard(IntPtr.Zero)) return false;
        try
        {
            if (IsClipboardFormatAvailable(PngClipboardFormat))
            {
                byte[]? raw = GetClipboardDataBytes(PngClipboardFormat);
                if (raw is { Length: > 0 })
                {
                    rawPng = raw;
                    return true;
                }
            }

            foreach (uint fmt in new[] { CfDibV5, CfDib })
            {
                if (!IsClipboardFormatAvailable(fmt)) continue;
                byte[]? dib = GetClipboardDataBytes(fmt);
                if (dib is { Length: > 0 })
                {
                    rawDib = dib;
                    return true;
                }
            }

            // Archivos copiados desde el explorador (CF_HDROP): solo leer la ruta bajo OpenClipboard.
            if (IsClipboardFormatAvailable(CfHDrop))
            {
                byte[]? drop = GetClipboardDataBytes(CfHDrop);
                string? imgFile = ParseDropFiles(drop)?.FirstOrDefault(f =>
                    !string.IsNullOrEmpty(f) && IsImageExtension(Path.GetExtension(f)));
                if (imgFile is not null)
                {
                    dropImageFile = imgFile;
                    return true;
                }
            }

            return false;
        }
        finally
        {
            CloseClipboard();
        }
    }

    internal static async Task<byte[]?> ReadImageFileAsPngAsync(string filePath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                return null;

            byte[] bytes = await File.ReadAllBytesAsync(filePath).ConfigureAwait(false);
            return ConvertToPng(bytes, decodeDirect: true);
        }
        catch
        {
            return null;
        }
    }

    private const uint CfHDrop = 15;

    /// <summary>Parsea la estructura DROPFILES de Win32 (lista de rutas).</summary>
    private static List<string>? ParseDropFiles(byte[]? drop)
    {
        if (drop is null || drop.Length < 20) return null;
        try
        {
            int filesOffset = BitConverter.ToInt32(drop, 0);
            bool wide = BitConverter.ToInt32(drop, 16) != 0;
            if (filesOffset <= 0 || filesOffset >= drop.Length) return null;

            var names = new List<string>();
            if (wide)
            {
                int i = filesOffset;
                while (i + 1 < drop.Length)
                {
                    int end = i;
                    while (end + 1 < drop.Length && (drop[end] != 0 || drop[end + 1] != 0)) end += 2;
                    if (end == i) break;
                    names.Add(System.Text.Encoding.Unicode.GetString(drop, i, end - i));
                    i = end + 2;
                }
            }
            else
            {
                int i = filesOffset;
                while (i < drop.Length)
                {
                    int end = i;
                    while (end < drop.Length && drop[end] != 0) end++;
                    if (end == i) break;
                    names.Add(System.Text.Encoding.UTF8.GetString(drop, i, end - i));
                    i = end + 1;
                }
            }

            return names.Count > 0 ? names : null;
        }
        catch
        {
            return null;
        }
    }

    private static byte[]? GetClipboardDataBytes(uint format)
    {
        IntPtr handle = GetClipboardData(format);
        if (handle == IntPtr.Zero) return null;

        IntPtr locked = GlobalLock(handle);
        if (locked == IntPtr.Zero) return null;
        try
        {
            nuint size = GlobalSize(handle);
            if (size == 0 || size > int.MaxValue) return null;
            unsafe
            {
                return new Span<byte>(locked.ToPointer(), (int)size).ToArray();
            }
        }
        finally
        {
            GlobalUnlock(handle);
        }
    }

    /// <summary>
    /// Convierte un DIB (BITMAPINFOHEADER + paleta + píxeles) de Win32 en SKBitmap.
    /// Soporta 32 bpp (BGRA/BGRx) y 24 bpp (BGR), BI_RGB y BI_BITFIELDS, y
    /// altura negativa (DIB top-down). Si ningún píxel tiene alfa, se opacifica.
    /// </summary>
    internal static SKBitmap? DibToSKBitmap(byte[] dib)
    {
        SKBitmap? bmp = null;
        try
        {
            if (dib.Length < 40) return null;

            int headerSize = BitConverter.ToInt32(dib, 0);
            if (headerSize < 40) return null;

            int width = BitConverter.ToInt32(dib, 4);
            int heightRaw = BitConverter.ToInt32(dib, 8);
            short bitCount = BitConverter.ToInt16(dib, 14);
            int compression = BitConverter.ToInt32(dib, 16);

            if (width <= 0 || heightRaw == 0 || heightRaw == int.MinValue) return null;
            bool topDown = heightRaw < 0;
            int height = Math.Abs(heightRaw);
            if ((long)width * height * 4 > int.MaxValue) return null;

            if (bitCount != 24 && bitCount != 32) return null;
            if (compression != 0 /* BI_RGB */ && compression != 3 /* BI_BITFIELDS */)
                return null;

            int clrUsed = BitConverter.ToInt32(dib, 32);
            if (clrUsed < 0 || clrUsed > 65536) return null;
            int paletteEntries = clrUsed > 0
                ? clrUsed
                : (bitCount <= 8 ? 1 << bitCount : 0);

            long pixelOffsetL = (long)headerSize + (compression == 3 && headerSize == 40 ? 12L : 0L) + (long)paletteEntries * 4L;
            if (pixelOffsetL < 0 || pixelOffsetL > dib.Length) return null;
            int pixelOffset = (int)pixelOffsetL;

            int bytesPerPixel = bitCount / 8;
            int stride = (width * bytesPerPixel + 3) & ~3;
            long needed = (long)stride * height;
            if (dib.Length - pixelOffset < needed) return null;

            var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
            bmp = new SKBitmap(info);
            IntPtr pixelsPtr = bmp.GetPixels();
            if (pixelsPtr == IntPtr.Zero)
            {
                bmp.Dispose();
                return null;
            }

            uint rMask = 0x00FF0000u;
            uint gMask = 0x0000FF00u;
            uint bMask = 0x000000FFu;
            uint aMask = 0xFF000000u;
            bool useBitfields = compression == 3 && bitCount == 32;
            if (useBitfields)
            {
                int maskOffset = headerSize == 40 ? 40 : 40;
                if (dib.Length >= maskOffset + 12)
                {
                    uint mr = BitConverter.ToUInt32(dib, maskOffset);
                    uint mg = BitConverter.ToUInt32(dib, maskOffset + 4);
                    uint mb = BitConverter.ToUInt32(dib, maskOffset + 8);
                    uint ma = headerSize >= 56 && dib.Length >= 56 ? BitConverter.ToUInt32(dib, 52) : 0u;
                    if (mr != 0 && mg != 0 && mb != 0)
                    {
                        rMask = mr;
                        gMask = mg;
                        bMask = mb;
                        aMask = ma;
                    }
                    else
                    {
                        useBitfields = false;
                    }
                }
                else
                {
                    useBitfields = false;
                }
            }

            bool anyAlpha = false;

            unsafe
            {
                byte* dstBase = (byte*)pixelsPtr.ToPointer();
                fixed (byte* srcBase = &dib[pixelOffset])
                {
                    for (int y = 0; y < height; y++)
                    {
                        int srcRow = topDown ? y : height - 1 - y;
                        byte* src = srcBase + (long)srcRow * stride;
                        byte* dst = dstBase + (long)y * bmp.RowBytes;
                        for (int x = 0; x < width; x++)
                        {
                            int s = x * bytesPerPixel;
                            byte b, g, r, a;
                            if (useBitfields)
                            {
                                uint px = (uint)(src[s] | (src[s + 1] << 8) | (src[s + 2] << 16) | (src[s + 3] << 24));
                                r = ExtractMaskedChannel(px, rMask);
                                g = ExtractMaskedChannel(px, gMask);
                                b = ExtractMaskedChannel(px, bMask);
                                if (aMask != 0)
                                {
                                    a = ExtractMaskedChannel(px, aMask);
                                    if (a != 0) anyAlpha = true;
                                }
                                else
                                {
                                    a = 255;
                                    anyAlpha = true;
                                }
                            }
                            else
                            {
                                b = src[s];
                                g = src[s + 1];
                                r = src[s + 2];
                                if (bitCount == 32)
                                {
                                    a = src[s + 3];
                                    if (a != 0) anyAlpha = true;
                                }
                                else
                                {
                                    a = 255;
                                }
                            }
                            dst[x * 4] = b;
                            dst[x * 4 + 1] = g;
                            dst[x * 4 + 2] = r;
                            dst[x * 4 + 3] = a;
                        }
                    }

                    // Muchas aplicaciones (capturas de pantalla) ponen alfa a 0 en todo el DIB:
                    // la imagen es opaca, así que se fuerza el alfa.
                    if (!anyAlpha && bitCount == 32)
                    {
                        for (int y = 0; y < height; y++)
                        {
                            byte* dst = dstBase + (long)y * bmp.RowBytes;
                            for (int x = 0; x < width; x++)
                                dst[x * 4 + 3] = 255;
                        }
                    }
                }
            }

            return bmp;
        }
        catch
        {
            bmp?.Dispose();
            return null;
        }
    }

    private static byte ExtractMaskedChannel(uint pixel, uint mask)
    {
        if (mask == 0) return 0;
        int shift = System.Numerics.BitOperations.TrailingZeroCount(mask);
        uint maxVal = mask >> shift;
        uint raw = (pixel & mask) >> shift;
        return maxVal == 255 ? (byte)raw : (byte)Math.Round(raw * 255.0 / maxVal);
    }

    public static void OpenFolder(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath)) return;
        try
        {
            Directory.CreateDirectory(folderPath);
            using var _ = Process.Start(new ProcessStartInfo(folderPath) { UseShellExecute = true });
        }
        catch { }
    }
}
