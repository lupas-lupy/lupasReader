using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace LupasReader.Services;

public static class FileAssociationService
{
    private const string ProgId = "LupasReader.Document";
    private const uint ShcneAssocChanged = 0x08000000;
    private const uint ShcnfIdList = 0x0000;

    public static readonly string[] AllSupportedExtensions =
    [
        ".cbz", ".cbr", ".cb7", ".cbt",
        ".zip", ".rar", ".7z", ".tar",
        ".pdf", ".epub", ".fb2", ".md", ".markdown", ".txt"
    ];

    public static bool IsSupported => OperatingSystem.IsWindows();

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(uint wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

    public static HashSet<string> GetCurrentlyAssociatedExtensions(IEnumerable<string> extensions, LogService? log = null)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!OperatingSystem.IsWindows()) return result;

        foreach (var ext in extensions)
        {
            if (IsExtensionAssociatedWindows(ext, log))
                result.Add(ext);
        }
        return result;
    }

    internal static bool IsInvalidHostExecutable(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath))
            return true;
        string name = Path.GetFileNameWithoutExtension(exePath);
        return string.Equals(name, "dotnet", StringComparison.OrdinalIgnoreCase);
    }

    public static bool ApplyAssociations(IEnumerable<string> selectedExtensions, IEnumerable<string> managedExtensions, LogService? log = null)
    {
        if (!OperatingSystem.IsWindows()) return false;

        string? exePath = Environment.ProcessPath;
        if (IsInvalidHostExecutable(exePath) || !File.Exists(exePath))
            return false;

        var selectedSet = new HashSet<string>(selectedExtensions.Select(NormalizeExt), StringComparer.OrdinalIgnoreCase);

        try
        {
            RegisterProgIdWindows(exePath);

            foreach (var raw in managedExtensions)
            {
                var ext = NormalizeExt(raw);
                if (selectedSet.Contains(ext))
                    AssociateExtensionWindows(ext);
                else
                    UnassociateExtensionWindows(ext);
            }

            SHChangeNotify(ShcneAssocChanged, ShcnfIdList, IntPtr.Zero, IntPtr.Zero);
            return true;
        }
        catch (Exception ex)
        {
            if (log is not null) log.Warn("FileAssociation", "Failed to apply file associations", ex);
            else System.Diagnostics.Trace.TraceWarning($"[FileAssociation] Failed to apply file associations: {ex}");
            return false;
        }
    }

    [SupportedOSPlatform("windows")]
    private static void RegisterProgIdWindows(string exePath)
    {
        using var progKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ProgId}");
        progKey.SetValue("", "LupasReader Document");

        using (var iconKey = progKey.CreateSubKey("DefaultIcon"))
            iconKey.SetValue("", $"\"{exePath}\",0");

        using var cmdKey = progKey.CreateSubKey(@"shell\open\command");
        cmdKey.SetValue("", $"\"{exePath}\" \"%1\"");
    }

    [SupportedOSPlatform("windows")]
    private static bool IsExtensionAssociatedWindows(string ext, LogService? log = null)
    {
        try
        {
            var norm = NormalizeExt(ext);
            // SHL-15: respetar UserChoice cuando el usuario fijó una app predeterminada en Windows.
            using (var userChoiceKey = Registry.CurrentUser.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\{norm}\UserChoice"))
            {
                if (userChoiceKey?.GetValue("ProgId") is string userChoiceProgId && !string.IsNullOrWhiteSpace(userChoiceProgId))
                    return string.Equals(userChoiceProgId, ProgId, StringComparison.OrdinalIgnoreCase);
            }

            using var key = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{norm}");
            if (key is null) return false;

            return string.Equals(key.GetValue("") as string, ProgId, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            if (log is not null) log.Warn("FileAssociation", $"Failed reading association for '{ext}'", ex);
            else System.Diagnostics.Trace.TraceWarning($"[FileAssociation] Failed reading association for '{ext}': {ex}");
            return false;
        }
    }

    [SupportedOSPlatform("windows")]
    private static void AssociateExtensionWindows(string ext)
    {
        using var extKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ext}");
        extKey.SetValue("", ProgId);
        using var openWith = extKey.CreateSubKey("OpenWithProgids");
        openWith.SetValue(ProgId, "", RegistryValueKind.String);
    }

    [SupportedOSPlatform("windows")]
    private static void UnassociateExtensionWindows(string ext)
    {
        using var extKey = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{ext}", writable: true);
        if (extKey is null) return;

        if (string.Equals(extKey.GetValue("") as string, ProgId, StringComparison.OrdinalIgnoreCase))
            extKey.DeleteValue("", throwOnMissingValue: false);

        using var openWith = extKey.OpenSubKey("OpenWithProgids", writable: true);
        openWith?.DeleteValue(ProgId, throwOnMissingValue: false);
    }

    private static string NormalizeExt(string ext)
        => ext.StartsWith('.') ? ext.ToLowerInvariant() : "." + ext.ToLowerInvariant();
}
