using System;
using System.Collections.Generic;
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
    private ALContext? _alc;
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

    public static IReadOnlyList<TtsAudioOutputChoice> GetOutputDevices()
    {
        var list = new List<TtsAudioOutputChoice>();
        try
        {
            using var alc = ALContext.GetApi(soft: true);
            string? name = alc.GetContextProperty(null, GetContextString.DeviceSpecifier);
            if (!string.IsNullOrWhiteSpace(name))
                list.Add(new TtsAudioOutputChoice(name, name));
        }
        catch
        {
            // Ignore if audio subsystem cannot be queried.
        }
        return list;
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

                _source = _al.GenSource();
                _al.SetSourceProperty(_source, SourceFloat.Gain, _gain);
                _openedDeviceName = target;
                return true;
            }
            catch
            {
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
        while (!ct.IsCancellationRequested)
        {
            lock (_sync)
            {
                if (_disposed || _al is null || _source == 0) return;

                ReclaimProcessedBuffersLocked();
                _al.GetSourceProperty(_source, GetSourceInteger.BuffersQueued, out int queued);
                if (queued < 4)
                {
                    uint buf = _al.GenBuffer();
                    fixed (short* ptr = samples)
                    {
                        _al.BufferData(buf, BufferFormat.Mono16, ptr, samples.Length * sizeof(short), sampleRate);
                    }
                    _al.SourceQueueBuffers(_source, 1, &buf);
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

            Thread.Sleep(20);
        }
    }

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
                try { _al.SourcePause(_source); } catch { }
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
                    _al.GetSourceProperty(_source, GetSourceInteger.BuffersQueued, out int queued);
                    if (queued > 0)
                        _al.SourcePlay(_source);
                }
                catch { }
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
                    if (queued > 0)
                    {
                        uint* bufs = stackalloc uint[queued];
                        _al.SourceUnqueueBuffers(_source, queued, bufs);
                        _al.DeleteBuffers(queued, bufs);
                    }
                }
                catch { }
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

        uint* bufs = stackalloc uint[processed];
        _al.SourceUnqueueBuffers(_source, processed, bufs);
        _al.DeleteBuffers(processed, bufs);
        for (int i = 0; i < processed && _queuedInfo.Count > 0; i++)
            _queuedInfo.Dequeue();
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

        try
        {
            if (_alc is not null)
            {
                if (_context != null)
                {
                    _alc.MakeContextCurrent(null);
                    _alc.DestroyContext(_context);
                }
                if (_device != null)
                    _alc.CloseDevice(_device);
            }
        }
        catch { }
        _context = null;
        _device = null;

        try { _al?.Dispose(); } catch { }
        try { _alc?.Dispose(); } catch { }
        _al = null;
        _alc = null;
        _openedDeviceName = null;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            CloseDeviceLocked();
        }
    }
}
