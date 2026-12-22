using System.Diagnostics;
using System.Text;
using LupasReader.Data;
using LupasReader.Models;

namespace LupasReader.Services;

public sealed class LogService
{
    private readonly AppSettings _settings;
    private readonly SettingsRepository _settingsRepo;
    private readonly object _lock = new();

    public LogService(AppSettings settings, SettingsRepository settingsRepo)
    {
        _settings = settings;
        _settingsRepo = settingsRepo;
    }

    public static string GetDefaultLogPath()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "LupasReader",
            "logs");
        return Path.Combine(dir, "lupas_reader.log");
    }

    public string GetCurrentLogPath()
        => string.IsNullOrWhiteSpace(_settings.LogFilePath) ? GetDefaultLogPath() : _settings.LogFilePath;

    public void SetLogPath(string? newPath)
    {
        string normalized = string.IsNullOrWhiteSpace(newPath) ? "" : newPath.Trim();
        _settings.LogFilePath = normalized;
        _settingsRepo.Set(nameof(AppSettings.LogFilePath), normalized);
    }

    public double GetLogSizeMb()
    {
        try
        {
            var path = GetCurrentLogPath();
            if (!File.Exists(path)) return 0;
            return new FileInfo(path).Length / (1024.0 * 1024.0);
        }
        catch
        {
            return 0;
        }
    }

    public void DeleteLog()
    {
        lock (_lock)
        {
            try
            {
                var path = GetCurrentLogPath();
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch { }
        }
    }

    public void OpenLogFolder()
    {
        try
        {
            var path = GetCurrentLogPath();
            var dir = Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(dir)) return;
            Directory.CreateDirectory(dir);
            PlatformService.ShowInFolder(File.Exists(path) ? path : dir);
        }
        catch { }
    }

    public void Info(string source, string message) => Write("INFO", source, message, null);
    public void Warn(string source, string message, Exception? ex = null) => Write("WARN", source, message, ex);
    public void Error(string source, string message, Exception? ex = null) => Write("ERROR", source, message, ex);

    private void Write(string level, string source, string message, Exception? ex)
    {
        lock (_lock)
        {
            try
            {
                var path = GetCurrentLogPath();
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                var sb = new StringBuilder();
                sb.Append('[').Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff")).Append("] ");
                sb.Append('[').Append(level).Append("] ");
                sb.Append('[').Append(source).Append("] ");
                sb.AppendLine(message);
                if (ex is not null)
                    sb.AppendLine(ex.ToString());

                File.AppendAllText(path, sb.ToString(), Encoding.UTF8);
            }
            catch
            {
                // Nunca fallar por un error al escribir en el log
            }
        }
    }
}
