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

    public static void AllowPrimaryInstanceForeground()
    {
        if (!OperatingSystem.IsWindows()) return;
        try { AllowSetForegroundWindow(AsfwAny); }
        catch { }
    }

    public static void BringWindowToFront(Window win)
    {
        bool wasMinimized = win.WindowState == WindowState.Minimized;
        if (wasMinimized)
            win.WindowState = WindowState.Normal;

        if (OperatingSystem.IsWindows() && win.TryGetPlatformHandle()?.Handle is { } hwnd && hwnd != IntPtr.Zero)
        {
            try
            {
                if (wasMinimized || IsIconic(hwnd))
                    ShowWindow(hwnd, SwRestore);
                BringWindowToTop(hwnd);
                SetForegroundWindow(hwnd);
            }
            catch { }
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
                    Process.Start(new ProcessStartInfo { FileName = "explorer.exe", Arguments = $"\"{filePath}\"", UseShellExecute = true });
                else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
                    Process.Start("open", $"\"{filePath}\"");
                else
                    Process.Start("xdg-open", $"\"{filePath}\"");
                return;
            }

            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"/select,\"{filePath}\"",
                    UseShellExecute = true
                });
            }
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                Process.Start("open", $"-R \"{filePath}\"");
            }
            else
            {
                var dir = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(dir))
                    Process.Start("xdg-open", $"\"{dir}\"");
            }
        }
        catch
        {
            // Ignorar si no se puede abrir el explorador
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
                    var dataObj = new DataObject();
                    dataObj.Set("PNG", data.ToArray());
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
        using var bgra = new SKBitmap(new SKImageInfo(source.Width, source.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bgra))
        {
            canvas.Clear(SKColors.White);
            using var img = SKImage.FromBitmap(source);
            if (img is null) return false;
            canvas.DrawImage(img, 0, 0);
        }

        int w = bgra.Width;
        int h = bgra.Height;
        int stride = w * 4;
        int pixelBytes = stride * h;
        const int headerSize = 40;
        nuint totalBytes = (nuint)(headerSize + pixelBytes);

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

            byte* src = (byte*)bgra.GetPixels().ToPointer();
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
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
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
            return IsClipboardFormatAvailable(PngClipboardFormat) ||
                   IsClipboardFormatAvailable(CfDib) ||
                   IsClipboardFormatAvailable(CfDibV5);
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
        => ext is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".webp";

    /// <summary>
    /// Interpreta los bytes del formato "FileNames" del portapapeles como una
    /// lista de rutas separadas por nulos (UTF-16 o UTF-8).
    /// </summary>
    private static List<string>? ParseFileNames(byte[]? raw)
    {
        if (raw is not { Length: > 1 }) return null;
        try
        {
            // UTF-16LE: dos nulos consecutivos delimitan el final de cada cadena.
            if (raw.Length >= 2 && raw[1] == 0)
            {
                var text = System.Text.Encoding.Unicode.GetString(raw);
                return text.Split('\0', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            }

            var text8 = System.Text.Encoding.UTF8.GetString(raw);
            return text8.Split('\0', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        }
        catch
        {
            return null;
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

    /// <summary>Lee PNG/DIB del portapapeles vía Win32 y devuelve los bytes crudos.</summary>
    private static async Task<byte[]?> ReadImageFromWindowsClipboardAsync()
    {
        if (!OpenClipboard(IntPtr.Zero)) return null;
        try
        {
            if (IsClipboardFormatAvailable(PngClipboardFormat))
            {
                byte[]? raw = GetClipboardDataBytes(PngClipboardFormat);
                if (raw is not null && SKBitmap.Decode(raw) is not null)
                    return raw;
            }

            foreach (uint fmt in new[] { CfDibV5, CfDib })
            {
                if (!IsClipboardFormatAvailable(fmt)) continue;
                byte[]? dib = GetClipboardDataBytes(fmt);
                if (dib is null) continue;
                byte[]? png = ConvertToPng(dib, decodeDirect: false);
                if (png is not null) return png;
            }

            // Archivos copiados desde el explorador (CF_HDROP): primera imagen.
            if (IsClipboardFormatAvailable(CfHDrop))
            {
                byte[]? drop = GetClipboardDataBytes(CfHDrop);
                string? imgFile = ParseDropFiles(drop)?.FirstOrDefault(f =>
                    !string.IsNullOrEmpty(f) && IsImageExtension(Path.GetExtension(f)));
                if (imgFile is not null)
                {
                    byte[] png = await File.ReadAllBytesAsync(imgFile);
                    using var check = SKBitmap.Decode(png);
                    if (check is not null) return png;
                }
            }

            return null;
        }
        finally
        {
            CloseClipboard();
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
            if (size == 0) return null;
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
    private static SKBitmap? DibToSKBitmap(byte[] dib)
    {
        try
        {
            if (dib.Length < 40) return null;

            int headerSize = BitConverter.ToInt32(dib, 0);
            if (headerSize < 40) return null;

            int width = BitConverter.ToInt32(dib, 4);
            int heightRaw = BitConverter.ToInt32(dib, 8);
            short bitCount = BitConverter.ToInt16(dib, 14);
            int compression = BitConverter.ToInt32(dib, 16);

            if (width <= 0 || heightRaw == 0) return null;
            bool topDown = heightRaw < 0;
            int height = Math.Abs(heightRaw);
            if ((long)width * height * 4 > int.MaxValue) return null;

            if (bitCount != 24 && bitCount != 32) return null;
            if (compression != 0 /* BI_RGB */ && compression != 3 /* BI_BITFIELDS */)
                return null;

            int paletteEntries = bitCount <= 8
                ? (compression == 0
                    ? BitConverter.ToInt32(dib, 32) is int clrUsed && clrUsed > 0 ? clrUsed : 1 << bitCount
                    : 0)
                : 0;

            int pixelOffset = headerSize + paletteEntries * 4;
            // Con BITFIELDS y cabecera de 40 bytes, las máscaras van justo después.
            if (compression == 3 && headerSize == 40)
                pixelOffset += 12;

            if (dib.Length < pixelOffset) return null;

            int stride = (width * (bitCount / 8) + 3) & ~3;
            long needed = (long)stride * height;
            if (dib.Length - pixelOffset < needed) return null;

            var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
            var bmp = new SKBitmap(info);
            bool anyAlpha = false;

            unsafe
            {
                byte* dstBase = (byte*)bmp.GetPixels().ToPointer();
                fixed (byte* srcBase = &dib[pixelOffset])
                {
                    for (int y = 0; y < height; y++)
                    {
                        int srcRow = topDown ? y : height - 1 - y;
                        byte* src = srcBase + (long)srcRow * stride;
                        byte* dst = dstBase + (long)y * bmp.RowBytes;
                        for (int x = 0; x < width; x++)
                        {
                            byte b = src[x * 4];
                            byte g = src[x * 4 + 1];
                            byte r = src[x * 4 + 2];
                            byte a;
                            if (bitCount == 32)
                            {
                                a = src[x * 4 + 3];
                                if (a != 0) anyAlpha = true;
                            }
                            else
                            {
                                a = 255;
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
            return null;
        }
    }

    public static void OpenFolder(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath)) return;
        try
        {
            Directory.CreateDirectory(folderPath);
            Process.Start(new ProcessStartInfo(folderPath) { UseShellExecute = true });
        }
        catch { }
    }
}
