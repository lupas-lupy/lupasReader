using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia.Controls;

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
}
