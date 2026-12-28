using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Silk.NET.OpenAL;

namespace LupasReader.Services.Epub;

/// <summary>
/// Cross-platform streaming PCM16 audio player backed by OpenAL Soft.
/// </summary>
internal sealed unsafe class OpenAlAudioPlayer : IDisposable
{
    private readonly object _sync = new();
    private readonly LogService? _log;
    private ALContext? _alc;

    public OpenAlAudioPlayer(LogService? log = null)
    {
        _log = log;
    }
    private AL? _al;
    private Device* _device;
    private Context* _context;
    private uint _source;
    private string? _openedDeviceName;
    private float _gain = 1.0f;
    private bool _paused;
    private bool _disposed;

    // Mirror of the OpenAL buffer queue (same order) so we can tell which tagged chunk is
    // currently audible and how far into it playback is.
    private readonly Queue<(int Tag, int SampleCount)> _queuedInfo = new();

    private const int AlcAllDevicesSpecifier = 0x1013;
    private const int AlcDeviceSpecifier = 0x1005;
    private const string OpenAlSoftPrefix = "OpenAL Soft on ";

    public static IReadOnlyList<TtsAudioOutputChoice> GetOutputDevices(LogService? log = null)
    {
        var list = new List<TtsAudioOutputChoice>();
        try
        {
            using var alc = ALContext.GetApi(soft: true);
            nint procPtr = alc.Context.GetProcAddress("alcGetString");
            if (procPtr != 0)
            {
                int query = alc.IsExtensionPresent(null, "ALC_ENUMERATE_ALL_EXT")
                    ? AlcAllDevicesSpecifier
                    : AlcDeviceSpecifier;
                var alcGetString = (delegate* unmanaged[Cdecl]<Device*, int, byte*>)procPtr;
                byte* ptr = alcGetString(null, query);
                if (ptr != null)
                {
                    foreach (string name in ParseNullTerminatedDeviceList(ptr))
                        list.Add(new TtsAudioOutputChoice(name, name));
                }
            }

            if (list.Count == 0)
            {
                string? name = alc.GetContextProperty(null, GetContextString.DeviceSpecifier);
                if (!string.IsNullOrWhiteSpace(name))
                    list.Add(new TtsAudioOutputChoice(name, name));
            }
        }
        catch (Exception ex)
        {
            // Ignore if audio subsystem cannot be queried.
            if (log is not null) log.Warn("OpenAL", "No se pudieron listar los dispositivos de salida", ex);
            else Trace.TraceWarning($"[OpenAL] No se pudieron listar dispositivos: {ex.Message}");
        }
        return list;
    }

    private static List<string> ParseNullTerminatedDeviceList(byte* ptr)
    {
        const int maxBytes = 64 * 1024;
        int len = 0;
        while (len + 1 < maxBytes)
        {
            if (ptr[len] == 0 && ptr[len + 1] == 0)
            {
                len += 2;
                break;
            }
            len++;
        }
        return ParseNullTerminatedDeviceList(new ReadOnlySpan<byte>(ptr, len));
    }

    internal static List<string> ParseNullTerminatedDeviceList(ReadOnlySpan<byte> buffer)
    {
        var names = new List<string>();
        int start = 0;
        for (int i = 0; i < buffer.Length; i++)
        {
            if (buffer[i] == 0)
            {
                if (i == start)
                    break;
                string name = System.Text.Encoding.UTF8.GetString(buffer.Slice(start, i - start));
                if (!string.IsNullOrWhiteSpace(name))
                    names.Add(name);
                start = i + 1;
            }
        }
        return names;
    }

    internal static string? ResolveOpenAlDeviceName(
        string? requestedId,
        IReadOnlyList<TtsAudioOutputChoice> systemOutputs,
        IReadOnlyList<TtsAudioOutputChoice> openAlOutputs)
    {
        if (string.IsNullOrWhiteSpace(requestedId) || openAlOutputs.Count == 0)
            return requestedId;

        // Direct match against OpenAL device IDs/names.
        var direct = openAlOutputs.FirstOrDefault(d =>
            string.Equals(d.Id, requestedId, StringComparison.OrdinalIgnoreCase));
        if (direct is not null)
            return direct.Id;

        // If requestedId is a SAPI registry ID, translate via DisplayName.
        string? targetName = systemOutputs
            .FirstOrDefault(s => string.Equals(s.Id, requestedId, StringComparison.OrdinalIgnoreCase))
            ?.DisplayName;
        if (string.IsNullOrWhiteSpace(targetName))
            targetName = requestedId;

        string normalizedTarget = NormalizeAudioDeviceName(targetName);
        var exact = openAlOutputs.FirstOrDefault(d =>
            string.Equals(NormalizeAudioDeviceName(d.DisplayName), normalizedTarget, StringComparison.OrdinalIgnoreCase));
        if (exact is not null)
            return exact.Id;

        var partial = openAlOutputs.FirstOrDefault(d =>
        {
            string norm = NormalizeAudioDeviceName(d.DisplayName);
            return norm.Contains(normalizedTarget, StringComparison.OrdinalIgnoreCase) ||
                   normalizedTarget.Contains(norm, StringComparison.OrdinalIgnoreCase);
        });
        return partial?.Id;
    }

    private static string NormalizeAudioDeviceName(string name)
    {
        string trimmed = name.Trim();
        return trimmed.StartsWith(OpenAlSoftPrefix, StringComparison.OrdinalIgnoreCase)
            ? trimmed[OpenAlSoftPrefix.Length..].Trim()
            : trimmed;
    }

    public bool EnsureOpen(string? deviceName)
    {
        lock (_sync)
        {
            if (_disposed) return false;
            string? target = string.IsNullOrWhiteSpace(deviceName) ? null : deviceName;

            if (_al is not null && _source != 0 && string.Equals(_openedDeviceName, target, StringComparison.Ordinal))
                return true;

            CloseDeviceLocked();

            try
            {
                _alc = ALContext.GetApi(soft: true);
                _al = AL.GetApi(soft: true);

                _device = _alc.OpenDevice(target);
                if (_device == null && target != null)
                {
                    // Fallback to default device if requested output is no longer available.
                    _device = _alc.OpenDevice(null);
                    target = null;
                }
                if (_device == null)
                {
                    CloseDeviceLocked();
                    return false;
                }

                _context = _alc.CreateContext(_device, null);
                if (_context == null || !_alc.MakeContextCurrent(_context))
                {
                    CloseDeviceLocked();
                    return false;
                }

                _al.GetError(); // clear prior error state
                _source = _al.GenSource();
                if (_source == 0 || _al.GetError() != AudioError.NoError)
                {
                    CloseDeviceLocked();
                    return false;
                }
                _al.SetSourceProperty(_source, SourceFloat.Gain, _gain);
                _openedDeviceName = target;
                return true;
            }
            catch (Exception ex)
            {
                LogWarn("No se pudo abrir dispositivo OpenAL", ex);
                CloseDeviceLocked();
                return false;
            }
        }
    }

    public void SetVolume(int volume0To100)
    {
        float gain = Math.Clamp(volume0To100 / 100f, 0f, 1f);
        lock (_sync)
        {
            _gain = gain;
            if (_al is not null && _source != 0)
            {
                try { _al.SetSourceProperty(_source, SourceFloat.Gain, gain); } catch { }
            }
        }
    }

    public void EnqueuePcm16(short[] samples, int sampleRate, CancellationToken ct, int tag = -1)
    {
        if (samples.Length == 0 || ct.IsCancellationRequested) return;

        // Keep at most 4 queued buffers so Stop/Pause stay responsive and memory stays bounded.
        var waitSw = Stopwatch.StartNew();
        while (!ct.IsCancellationRequested)
        {
            lock (_sync)
            {
                if (_disposed || _al is null || _source == 0) return;

                ReclaimProcessedBuffersLocked();
                _al.GetSourceProperty(_source, GetSourceInteger.BuffersQueued, out int queued);
                if (queued < 4)
                {
                    _al.GetError(); // clear prior error state
                    uint buf = _al.GenBuffer();
                    if (buf == 0 || _al.GetError() != AudioError.NoError)
                        return;

                    fixed (short* ptr = samples)
                    {
                        _al.BufferData(buf, BufferFormat.Mono16, ptr, samples.Length * sizeof(short), sampleRate);
                    }
                    if (_al.GetError() != AudioError.NoError)
                    {
                        _al.DeleteBuffers(1, &buf);
                        return;
                    }

                    _al.SourceQueueBuffers(_source, 1, &buf);
                    if (_al.GetError() != AudioError.NoError)
                    {
                        _al.DeleteBuffers(1, &buf);
                        return;
                    }

                    _queuedInfo.Enqueue((tag, samples.Length));

                    if (!_paused)
                    {
                        _al.GetSourceProperty(_source, GetSourceInteger.SourceState, out int state);
                        if ((SourceState)state != SourceState.Playing)
                            _al.SourcePlay(_source);
                    }
                    return;
                }
            }

            // CONC-10: en pausa con la cola llena, no retener el worker TTS
            // indefinidamente; tras la gracia, se descarta el buffer (audio truncado).
            if (ShouldDropWhenQueueFull(_paused, waitSw.ElapsedMilliseconds))
            {
                _log?.Warn("Audio", "Cola de audio llena en pausa; buffer descartado para no bloquear.");
                return;
            }

            Thread.Sleep(20);
        }
    }

    /// <summary>CONC-10: política de descarte — pausa sostenida con cola llena.</summary>
    internal static bool ShouldDropWhenQueueFull(bool paused, long waitedMs)
        => paused && waitedMs >= PauseGraceMs;

    internal const int PauseGraceMs = 30_000;

    public void WaitUntilDrained(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            lock (_sync)
            {
                if (_disposed || _al is null || _source == 0) return;

                ReclaimProcessedBuffersLocked();
                _al.GetSourceProperty(_source, GetSourceInteger.BuffersQueued, out int queued);
                _al.GetSourceProperty(_source, GetSourceInteger.SourceState, out int state);

                if (queued == 0 && (SourceState)state != SourceState.Playing)
                    return;
            }

            Thread.Sleep(25);
        }
    }

    public void Pause()
    {
        lock (_sync)
        {
            _paused = true;
            if (_al is not null && _source != 0)
            {
                try { _al.SourcePause(_source); }
                catch (Exception ex) { LogWarn("Error pausando fuente OpenAL", ex); }
            }
        }
    }

    public void Resume()
    {
        lock (_sync)
        {
            _paused = false;
            if (_al is not null && _source != 0)
            {
                try
                {
                    ReclaimProcessedBuffersLocked();
                    _al.GetSourceProperty(_source, GetSourceInteger.BuffersQueued, out int queued);
                    if (queued > 0)
                        _al.SourcePlay(_source);
                }
                catch (Exception ex) { LogWarn("Error reanudando fuente OpenAL", ex); }
            }
        }
    }

    public void Stop()
    {
        lock (_sync)
        {
            _paused = false;
            if (_al is not null && _source != 0)
            {
                try
                {
                    _al.SourceStop(_source);
                    _al.GetSourceProperty(_source, GetSourceInteger.BuffersQueued, out int queued);
                    UnqueueAndDeleteBuffersLocked(queued);
                }
                catch (Exception ex) { LogWarn("Error deteniendo fuente OpenAL", ex); }
            }
            _queuedInfo.Clear();
        }
    }

    /// <summary>
    /// Reports which tagged chunk is currently playing and the playback fraction within it.
    /// </summary>
    public bool TryGetPlaybackPosition(out int tag, out double fraction)
    {
        tag = -1;
        fraction = 0;
        lock (_sync)
        {
            if (_disposed || _al is null || _source == 0) return false;
            try
            {
                ReclaimProcessedBuffersLocked();
                if (_queuedInfo.Count == 0) return false;

                // AL_SAMPLE_OFFSET is relative to the start of the first still-queued buffer.
                _al.GetSourceProperty(_source, GetSourceInteger.SampleOffset, out int offset);
                offset = Math.Max(0, offset);
                foreach (var (t, count) in _queuedInfo)
                {
                    if (offset < count || count <= 0)
                    {
                        tag = t;
                        fraction = count > 0 ? Math.Clamp((double)offset / count, 0, 1) : 0;
                        return true;
                    }
                    offset -= count;
                }
                return false;
            }
            catch
            {
                return false;
            }
        }
    }

    private void ReclaimProcessedBuffersLocked()
    {
        if (_al is null || _source == 0) return;
        _al.GetSourceProperty(_source, GetSourceInteger.BuffersProcessed, out int processed);
        if (processed <= 0) return;

        int reclaimed = UnqueueAndDeleteBuffersLocked(processed);
        for (int i = 0; i < reclaimed && _queuedInfo.Count > 0; i++)
            _queuedInfo.Dequeue();
    }

    private int UnqueueAndDeleteBuffersLocked(int count)
    {
        if (_al is null || _source == 0 || count <= 0) return 0;
        const int maxStackBatch = 64;
        if (count <= maxStackBatch)
        {
            uint* bufs = stackalloc uint[count];
            _al.GetError();
            _al.SourceUnqueueBuffers(_source, count, bufs);
            if (_al.GetError() != AudioError.NoError) return 0;
            _al.DeleteBuffers(count, bufs);
            return count;
        }

        uint[] pooled = System.Buffers.ArrayPool<uint>.Shared.Rent(count);
        try
        {
            fixed (uint* bufs = pooled)
            {
                _al.GetError();
                _al.SourceUnqueueBuffers(_source, count, bufs);
                if (_al.GetError() != AudioError.NoError) return 0;
                _al.DeleteBuffers(count, bufs);
                return count;
            }
        }
        finally
        {
            System.Buffers.ArrayPool<uint>.Shared.Return(pooled);
        }
    }

    private void CloseDeviceLocked()
    {
        try
        {
            if (_al is not null && _source != 0)
            {
                Stop();
                _al.DeleteSource(_source);
            }
        }
        catch { }
        _source = 0;
        _queuedInfo.Clear();

        if (_alc is not null)
        {
            if (_context != null)
            {
                try { _alc.MakeContextCurrent(null); } catch { }
                try { _alc.DestroyContext(_context); } catch { }
            }
            if (_device != null)
            {
                try { _alc.CloseDevice(_device); } catch { }
            }
        }
        _context = null;
        _device = null;

        try { _al?.Dispose(); } catch { }
        try { _alc?.Dispose(); } catch { }
        _al = null;
        _alc = null;
        _openedDeviceName = null;
    }

    private void LogWarn(string message, Exception? ex = null)
    {
        if (_log is not null) _log.Warn("OpenAL", message, ex);
        else Trace.TraceWarning(ex is null ? $"[OpenAL] {message}" : $"[OpenAL] {message}: {ex.Message}");
    }

    ~OpenAlAudioPlayer() => Dispose(disposing: false);

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    private void Dispose(bool disposing)
    {
        if (disposing)
        {
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                CloseDeviceLocked();
            }
        }
        else
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                if (_alc is not null)
                {
                    if (_context != null)
                    {
                        try { _alc.MakeContextCurrent(null); } catch { }
                        try { _alc.DestroyContext(_context); } catch { }
                    }
                    if (_device != null)
                    {
                        try { _alc.CloseDevice(_device); } catch { }
                    }
                }
            }
            catch { }
            _context = null;
            _device = null;
            _source = 0;
        }
    }
}
