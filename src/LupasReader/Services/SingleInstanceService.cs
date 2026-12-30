using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;

namespace LupasReader.Services;

public sealed class SingleInstanceService : IDisposable
{
    private const string ActivateToken = "__ACTIVATE__";

    // SEC-08: un cliente que conecta y no escribe no debe bloquear el loop indefinidamente.
    internal const int DefaultReadTimeoutMs = 10_000;
    // SEC-10: tope de caracteres por línea IPC para evitar DoS por memoria.
    internal const int MaxPayloadChars = 4096;

    // SEC-04: CurrentUserOnly acota el pipe al usuario actual (ACL del usuario en
    // Windows; UDS con permisos 0700 en Unix). El nombre del pipe es determinista
    // (SHA256(UserName)) y adivinable, así que la ACL es la única defensa real.
    private const PipeOptions PipeOptionsValue = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;

    private readonly Mutex _mutex;
    private readonly string _pipeName;
    private readonly int _readTimeoutMs;
    private readonly CancellationTokenSource _cts = new();
    private Task? _listenTask;
    private bool _disposed;

    public bool IsPrimaryInstance { get; }

    private SingleInstanceService(Mutex mutex, bool isPrimary, string pipeName, int readTimeoutMs = DefaultReadTimeoutMs)
    {
        _mutex = mutex;
        IsPrimaryInstance = isPrimary;
        _pipeName = pipeName;
        _readTimeoutMs = readTimeoutMs;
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

    public static SingleInstanceService CreateServerForTest(string pipeName, int readTimeoutMs = DefaultReadTimeoutMs)
    {
        var mutex = new Mutex(initiallyOwned: false);
        return new SingleInstanceService(mutex, isPrimary: true, pipeName, readTimeoutMs);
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
        for (int attempt = 0; attempt < 6; attempt++)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptionsValue);
                client.Connect(timeoutMs);
                using var writer = new StreamWriter(client, new UTF8Encoding(false)) { AutoFlush = true };
                writer.WriteLine(payload);
                return true;
            }
            catch
            {
                if (attempt < 5)
                    Thread.Sleep(Math.Min(500, 150 * (attempt + 1)));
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
                    PipeOptionsValue);

                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);

                consecutiveErrors = 0;
                using var reader = new StreamReader(server, Encoding.UTF8);

                // SEC-08: timeout de lectura; un cliente silencioso no bloquea el loop.
                string? line;
                try
                {
                    using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    readCts.CancelAfter(_readTimeoutMs);
                    line = await ReadBoundedLineAsync(reader, MaxPayloadChars, readCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new TimeoutException($"El cliente IPC no envió datos en {_readTimeoutMs} ms.");
                }

                // SEC-07 (C) / SEC-04: rechazar conexiones de otro usuario (best effort).
                // La identidad solo es consultable DESPUÉS de leer datos del pipe; en
                // Unix la garantía real la da PipeOptions.CurrentUserOnly (UDS 0700).
                if (!IsSameUserConnection(server))
                    throw new UnauthorizedAccessException("Conexión IPC de otro usuario rechazada.");

                if (!string.IsNullOrWhiteSpace(line))
                {
                    string? path = string.Equals(line, ActivateToken, StringComparison.Ordinal) ? null : line;
                    // SEC-07 (B): el payload debe ser un directorio existente o un archivo
                    // de cómic soportado que exista (defensa en profundidad; el handler
                    // de App revalida antes de abrir).
                    if (path is not null && !IsAcceptablePayloadPath(path))
                        throw new InvalidDataException($"Ruta IPC rechazada: {line}");
                    onMessageReceived(path);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or TimeoutException or InvalidDataException or IOException)
            {
                // SEC-04: errores culpa del cliente (connexión ajena, cliente silencioso,
                // payload inválido): se registran pero NO penalizan al servidor — sin
                // backoff, el pipe queda listo de inmediato para la siguiente conexión.
                try { onError?.Invoke(ex); } catch { }
            }
            catch (Exception ex)
            {
                // Fallo real de infraestructura del servidor: backoff exponencial.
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

    private bool IsSameUserConnection(NamedPipeServerStream server)
    {
        try
        {
            string? user = server.GetImpersonationUserName();
            if (string.IsNullOrEmpty(user)) return true;
            return string.Equals(user, Environment.UserName, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(user, $"{Environment.UserDomainName}\\{Environment.UserName}", StringComparison.OrdinalIgnoreCase);
        }
        catch (PlatformNotSupportedException)
        {
            // SEC-04: en Unix la garantía la da el transporte: PipeOptions.CurrentUserOnly
            // crea el UDS con permisos 0700 del usuario, por lo que solo el mismo usuario
            // puede conectar. No es fail-open: la ACL del socket ya filtró.
            return true;
        }
        catch (IOException)
        {
            // SEC-04: Windows lanza IOException si la identidad aún no es consultable;
            // CurrentUserOnly ya acotó la ACL al usuario actual a nivel de transporte.
            return true;
        }
    }

    internal static bool IsAcceptablePayloadPath(string path)
        => Directory.Exists(path) ||
           (File.Exists(path) && LupasReader.Services.Sources.ComicSourceHelpers.IsSupportedComicFile(path));

    private static string ComputeChannelSuffix(string seed)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(seed));
        return Convert.ToHexString(hash)[..12].ToLowerInvariant();
    }

    internal static async Task<string?> ReadBoundedLineAsync(StreamReader reader, int maxChars, CancellationToken ct)
    {
        var sb = new StringBuilder(Math.Min(maxChars, 256));
        char[] buf = new char[1];
        while (true)
        {
            int read = await reader.ReadAsync(buf.AsMemory(), ct).ConfigureAwait(false);
            if (read == 0)
                return sb.Length > 0 ? sb.ToString() : null;

            char c = buf[0];
            if (c == '\n')
            {
                if (sb.Length > 0 && sb[^1] == '\r')
                    sb.Length--;
                return sb.ToString();
            }

            if (sb.Length >= maxChars)
                throw new InvalidDataException($"El mensaje IPC supera el límite de {maxChars} caracteres.");

            sb.Append(c);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        try { _listenTask?.Wait(TimeSpan.FromSeconds(2)); } catch { }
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
