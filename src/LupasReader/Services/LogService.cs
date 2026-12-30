using System.Diagnostics;
using System.Text;
using System.Threading.Channels;
using LupasReader.Data;
using LupasReader.Models;

namespace LupasReader.Services;

public sealed class LogService : IDisposable
{
    public const long DefaultMaxLogFileBytes = 5L * 1024 * 1024;

    private readonly record struct LogWorkItem(string Path, string Entry, long Seq);

    private readonly AppSettings _settings;
    private readonly SettingsRepository _settingsRepo;
    private readonly object _fileLock = new();
    private readonly object _flushLock = new();
    private readonly List<(long TargetSeq, TaskCompletionSource Tcs)> _flushWaiters = [];
    private readonly Channel<LogWorkItem> _channel;
    private readonly Task _workerTask;
    private long _enqueuedSeq;
    private long _processedSeq;
    private bool _workerCompleted;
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

        // SHL-08: esperar por número de secuencia monótono en vez de encolar un token
        // centinela que DropOldest podría descartar dejando Flush() colgado.
        long targetSeq = Volatile.Read(ref _enqueuedSeq);
        if (Volatile.Read(ref _processedSeq) >= targetSeq)
            return;

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entry = (targetSeq, tcs);
        lock (_flushLock)
        {
            if (_workerCompleted || Volatile.Read(ref _processedSeq) >= targetSeq)
                return;
            _flushWaiters.Add(entry);
        }

        bool signaled = false;
        try { signaled = tcs.Task.Wait(timeoutMs); } catch { }
        if (!signaled)
        {
            lock (_flushLock)
                _flushWaiters.Remove(entry);
        }

        if (_disposed)
        {
            try { _workerTask.Wait(Math.Min(timeoutMs, 500)); } catch { }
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

            long seq = Interlocked.Increment(ref _enqueuedSeq);
            _channel.Writer.TryWrite(new LogWorkItem(path, sb.ToString(), seq));
        }
        catch
        {
            // Nunca fallar por un error al encolar en el log
        }
    }

    private async Task ProcessQueueAsync()
    {
        var reader = _channel.Reader;
        try
        {
            while (await reader.WaitToReadAsync().ConfigureAwait(false))
            {
                while (reader.TryRead(out var item))
                {
                    if (!string.IsNullOrEmpty(item.Path) && !string.IsNullOrEmpty(item.Entry))
                        WriteEntryToDisk(item.Path, item.Entry);

                    if (item.Seq > Volatile.Read(ref _processedSeq))
                        Volatile.Write(ref _processedSeq, item.Seq);
                    NotifyFlushWaiters(item.Seq, workerCompleted: false);
                }
            }
        }
        finally
        {
            NotifyFlushWaiters(long.MaxValue, workerCompleted: true);
        }
    }

    private void NotifyFlushWaiters(long processedSeq, bool workerCompleted)
    {
        List<TaskCompletionSource>? toSignal = null;
        lock (_flushLock)
        {
            if (workerCompleted)
                _workerCompleted = true;

            for (int i = _flushWaiters.Count - 1; i >= 0; i--)
            {
                var w = _flushWaiters[i];
                if (_workerCompleted || processedSeq >= w.TargetSeq)
                {
                    (toSignal ??= []).Add(w.Tcs);
                    _flushWaiters.RemoveAt(i);
                }
            }
        }

        if (toSignal is not null)
        {
            foreach (var tcs in toSignal)
                tcs.TrySetResult();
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

    internal int DisposeWaitTimeoutMs { get; set; } = 300;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _channel.Writer.TryComplete();
        try
        {
            if (!_workerTask.Wait(Math.Max(0, DisposeWaitTimeoutMs)))
                Trace.TraceWarning($"[LogService] Worker de log no finalizó en {DisposeWaitTimeoutMs} ms al cerrar.");
        }
        catch { }
    }
}
