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

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalAlloc(uint uFlags, nuint dwBytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr hMem);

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
