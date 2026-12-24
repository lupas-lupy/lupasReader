using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;

namespace LupasReader.Services;

public sealed class SingleInstanceService : IDisposable
{
    private const string ActivateToken = "__ACTIVATE__";

    private readonly Mutex _mutex;
    private readonly string _pipeName;
    private readonly CancellationTokenSource _cts = new();
    private Task? _listenTask;
    private bool _disposed;

    public bool IsPrimaryInstance { get; }

    private SingleInstanceService(Mutex mutex, bool isPrimary, string pipeName)
    {
        _mutex = mutex;
        IsPrimaryInstance = isPrimary;
        _pipeName = pipeName;
    }

    public static SingleInstanceService Acquire(string? channelKey = null)
    {
        string suffix = ComputeChannelSuffix(channelKey ?? Environment.UserName);
        string mutexName = $"Local\\LupasReader_SingleInstance_{suffix}";
        string pipeName = $"LupasReader_IPC_{suffix}";

        var mutex = new Mutex(initiallyOwned: true, mutexName, out bool createdNew);
        if (!createdNew)
        {
            // Verificar si el mutex fue abandonado por un cierre inesperado
            try
            {
                if (mutex.WaitOne(0, false))
                    createdNew = true;
            }
            catch (AbandonedMutexException)
            {
                createdNew = true;
            }
            catch
            {
                mutex.Dispose();
                throw;
            }
        }

        return new SingleInstanceService(mutex, createdNew, pipeName);
    }

    public static SingleInstanceService CreateServerForTest(string pipeName)
    {
        var mutex = new Mutex(initiallyOwned: false);
        return new SingleInstanceService(mutex, isPrimary: true, pipeName);
    }

    public void StartListening(Action<string?> onMessageReceived, Action<Exception>? onError = null)
    {
        if (!IsPrimaryInstance || _listenTask is not null) return;
        _listenTask = Task.Run(() => ListenLoopAsync(onMessageReceived, onError, _cts.Token));
    }

    public bool SendToPrimary(string? filePath, int timeoutMs = 1500)
        => SendMessage(_pipeName, string.IsNullOrWhiteSpace(filePath) ? ActivateToken : filePath, timeoutMs);

    public static bool SendMessage(string pipeName, string? filePath, int timeoutMs = 1500)
    {
        string payload = string.IsNullOrWhiteSpace(filePath) ? ActivateToken : filePath;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.Asynchronous);
                client.Connect(timeoutMs);
                using var writer = new StreamWriter(client, new UTF8Encoding(false)) { AutoFlush = true };
                writer.WriteLine(payload);
                return true;
            }
            catch
            {
                if (attempt < 2)
                    Thread.Sleep(150);
            }
        }
        return false;
    }

    private async Task ListenLoopAsync(Action<string?> onMessageReceived, Action<Exception>? onError, CancellationToken ct)
    {
        int consecutiveErrors = 0;
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.In,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                consecutiveErrors = 0;
                using var reader = new StreamReader(server, Encoding.UTF8);
                var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(line))
                {
                    string? path = string.Equals(line, ActivateToken, StringComparison.Ordinal) ? null : line;
                    onMessageReceived(path);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                consecutiveErrors++;
                try { onError?.Invoke(ex); } catch { }
                int delayMs = Math.Min(250 * (1 << Math.Min(consecutiveErrors - 1, 4)), 4000);
                try { await Task.Delay(delayMs, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
            finally
            {
                if (server is not null)
                {
                    try { await server.DisposeAsync().ConfigureAwait(false); }
                    catch { }
                }
            }
        }
    }

    private static string ComputeChannelSuffix(string seed)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(seed));
        return Convert.ToHexString(hash)[..12].ToLowerInvariant();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        try
        {
            if (IsPrimaryInstance)
                _mutex.ReleaseMutex();
        }
        catch { }
        _mutex.Dispose();
        _cts.Dispose();
    }
}
