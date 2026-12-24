using System.Diagnostics;
using System.Text;
using System.Threading.Channels;
using LupasReader.Data;
using LupasReader.Models;

namespace LupasReader.Services;

public sealed class LogService : IDisposable
{
    public const long DefaultMaxLogFileBytes = 5L * 1024 * 1024;

    private readonly record struct LogWorkItem(string? Path, string? Entry, TaskCompletionSource? FlushSignal);

    private readonly AppSettings _settings;
    private readonly SettingsRepository _settingsRepo;
    private readonly object _fileLock = new();
    private readonly Channel<LogWorkItem> _channel;
    private readonly Task _workerTask;
    private volatile bool _disposed;

    internal long MaxLogFileBytes { get; set; } = DefaultMaxLogFileBytes;

    public LogService(AppSettings settings, SettingsRepository settingsRepo)
    {
        _settings = settings;
        _settingsRepo = settingsRepo;
        _channel = Channel.CreateBounded<LogWorkItem>(new BoundedChannelOptions(4096)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });
        _workerTask = Task.Run(ProcessQueueAsync);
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

    public void Flush(int timeoutMs = 2000)
    {
        if (_disposed)
        {
            try { _workerTask.Wait(timeoutMs); } catch { }
            return;
        }

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (_channel.Writer.TryWrite(new LogWorkItem(null, null, tcs)))
        {
            try { tcs.Task.Wait(timeoutMs); } catch { }
        }
    }

    public void DeleteLog()
    {
        Flush();
        lock (_fileLock)
        {
            try
            {
                var path = GetCurrentLogPath();
                if (File.Exists(path))
                    File.Delete(path);
                string rotated = path + ".1";
                if (File.Exists(rotated))
                    File.Delete(rotated);
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"[LogService] Failed to delete log file: {ex}");
            }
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
        catch (Exception ex)
        {
            Warn("LogService", "Failed to open log folder", ex);
        }
    }

    public void Info(string source, string message) => Write("INFO", source, message, null);
    public void Warn(string source, string message, Exception? ex = null) => Write("WARN", source, message, ex);
    public void Error(string source, string message, Exception? ex = null) => Write("ERROR", source, message, ex);

    private void Write(string level, string source, string message, Exception? ex)
    {
        if (_disposed) return;

        try
        {
            var path = GetCurrentLogPath();
            var sb = new StringBuilder();
            sb.Append('[').Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff")).Append("] ");
            sb.Append('[').Append(level).Append("] ");
            sb.Append('[').Append(source).Append("] ");
            sb.AppendLine(message);
            if (ex is not null)
                sb.AppendLine(ex.ToString());

            _channel.Writer.TryWrite(new LogWorkItem(path, sb.ToString(), null));
        }
        catch
        {
            // Nunca fallar por un error al encolar en el log
        }
    }

    private async Task ProcessQueueAsync()
    {
        var reader = _channel.Reader;
        while (await reader.WaitToReadAsync().ConfigureAwait(false))
        {
            while (reader.TryRead(out var item))
            {
                if (item.FlushSignal is { } tcs)
                {
                    tcs.TrySetResult();
                    continue;
                }

                if (string.IsNullOrEmpty(item.Path) || string.IsNullOrEmpty(item.Entry))
                    continue;

                WriteEntryToDisk(item.Path, item.Entry);
            }
        }
    }

    private void WriteEntryToDisk(string path, string entry)
    {
        lock (_fileLock)
        {
            try
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                if (MaxLogFileBytes > 0 && File.Exists(path) && new FileInfo(path).Length >= MaxLogFileBytes)
                {
                    string rotated = path + ".1";
                    File.Move(path, rotated, overwrite: true);
                }

                File.AppendAllText(path, entry, Encoding.UTF8);
            }
            catch
            {
                // Nunca fallar por un error al escribir en el log
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _channel.Writer.TryComplete();
        try { _workerTask.Wait(2000); } catch { }
    }
}
