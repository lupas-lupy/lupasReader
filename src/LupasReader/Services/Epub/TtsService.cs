using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace LupasReader.Services.Epub;

public enum TtsEngineKind
{
    System,
    Sherpa
}

public sealed record TtsVoiceChoice(
    string Id,
    string DisplayName,
    string LanguageCode = "",
    string LanguageName = "",
    TtsEngineKind Engine = TtsEngineKind.System)
{
    public string EngineBadge => Engine == TtsEngineKind.Sherpa ? "Piper" : "Sistema";
}

public sealed record TtsAudioOutputChoice(string Id, string DisplayName);

public interface ITtsService : IDisposable
{
    bool IsSupported { get; }
    bool HasEspeakData => true;
    bool HasSherpaVoices => false;
    IReadOnlyList<TtsVoiceChoice> GetVoices();
    IReadOnlyList<TtsAudioOutputChoice> GetAudioOutputs();
    bool SupportsPitch(string? voiceId) => true;
    void RefreshVoices() { }
    void Speak(string text, string? voiceName, int rate, int volume, int pitchPercent, string? audioOutputId = null);
    bool SynthesizeParagraphsToWavFile(
        IReadOnlyList<string> paragraphs,
        string? voiceName,
        int rate,
        int volume,
        int pitchPercent,
        int paragraphPauseMs,
        string outputWavPath,
        Action<double>? onProgress,
        CancellationToken ct) => false;
    void Pause();
    void Resume();
    void Stop();

    /// <summary>
    /// CONC-12: todos los eventos de este contrato pueden dispararse desde hilos de
    /// fondo; los consumidores deben marshallar al hilo de UI antes de tocar estado.
    /// </summary>
    event EventHandler? SpeakCompleted;
    event Action<bool>? IsLoadingChanged { add { } remove { } }

    /// <summary>
    /// Raised (from a background thread) while speaking, reporting the word currently being
    /// pronounced as (charIndex, length) relative to the text passed to <see cref="Speak"/>.
    /// Engines without exact word timing report an estimated position.
    /// </summary>
    event Action<int, int>? SpeechProgress { add { } remove { } }
}

public static class TtsServiceFactory
{
    public static ITtsService Create(LogService? log = null)
    {
        ITtsService? system = null;
        if (OperatingSystem.IsWindows())
        {
            try { system = new WindowsTtsService(log); }
            catch (Exception ex)
            {
                if (log is not null) log.Warn("Tts", "No se pudo inicializar WindowsTtsService", ex);
                else Trace.TraceWarning($"[Tts] No se pudo inicializar WindowsTtsService: {ex.Message}");
                system = null;
            }
        }

        SherpaTtsService? sherpa = null;
        try { sherpa = new SherpaTtsService(log); }
        catch (Exception ex)
        {
            if (log is not null) log.Warn("Tts", "No se pudo inicializar SherpaTtsService", ex);
            else Trace.TraceWarning($"[Tts] No se pudo inicializar SherpaTtsService: {ex.Message}");
            sherpa = null;
        }

        if (system is null && sherpa is null)
            return new NullTtsService();

        return new CompositeTtsService(system, sherpa);
    }
}

public sealed class CompositeTtsService : ITtsService
{
    private readonly ITtsService? _system;
    private readonly SherpaTtsService? _sherpa;
    private volatile ITtsService? _active;
    private volatile bool _disposed;
    private readonly Action<int, int> _systemProgressHandler;
    private readonly Action<int, int> _sherpaProgressHandler;

    public CompositeTtsService(ITtsService? system, SherpaTtsService? sherpa)
    {
        _system = system;
        _sherpa = sherpa;
        _systemProgressHandler = (i, l) => { if (ReferenceEquals(_active, _system)) SpeechProgress?.Invoke(i, l); };
        _sherpaProgressHandler = (i, l) => { if (ReferenceEquals(_active, _sherpa)) SpeechProgress?.Invoke(i, l); };
        if (_system is not null)
        {
            _system.SpeakCompleted += OnInnerSpeakCompleted;
            _system.SpeechProgress += _systemProgressHandler;
        }
        if (_sherpa is not null)
        {
            _sherpa.SpeakCompleted += OnInnerSpeakCompleted;
            _sherpa.IsLoadingChanged += OnInnerLoadingChanged;
            _sherpa.SpeechProgress += _sherpaProgressHandler;
        }
    }

    public bool IsSupported => !_disposed && (_system?.IsSupported == true || _sherpa?.IsSupported == true);
    public bool HasEspeakData => _sherpa?.HasEspeakData ?? true;
    public bool HasSherpaVoices => _sherpa?.HasVoices ?? false;

    public event EventHandler? SpeakCompleted;
    public event Action<bool>? IsLoadingChanged;
    public event Action<int, int>? SpeechProgress;

    public bool SupportsPitch(string? voiceId)
    {
        if (_disposed) return false;
        if (!string.IsNullOrWhiteSpace(voiceId) &&
            voiceId.StartsWith(PiperVoiceDiscovery.IdPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        if (_system is { IsSupported: true })
            return _system.SupportsPitch(voiceId);
        if (_sherpa is { IsSupported: true })
            return _sherpa.SupportsPitch(voiceId);
        return false;
    }

    private static readonly long AudioOutputsCacheTtlMs = 30_000;
    private volatile IReadOnlyList<TtsAudioOutputChoice>? _cachedOpenAlOutputs;
    private long _cachedOpenAlOutputsTicks;

    public void RefreshVoices()
    {
        _cachedOpenAlOutputs = null;
        _cachedOpenAlOutputsTicks = 0;
        _system?.RefreshVoices();
        _sherpa?.RefreshVoices();
    }

    public IReadOnlyList<TtsVoiceChoice> GetVoices()
    {
        var list = new List<TtsVoiceChoice>();
        if (_system is { IsSupported: true })
            list.AddRange(_system.GetVoices());
        if (_sherpa is { IsSupported: true })
            list.AddRange(_sherpa.GetVoices());
        return list;
    }

    public IReadOnlyList<TtsAudioOutputChoice> GetAudioOutputs()
    {
        if (_system is { IsSupported: true })
            return _system.GetAudioOutputs();
        if (_sherpa is { IsSupported: true })
            return _sherpa.GetAudioOutputs();
        return Array.Empty<TtsAudioOutputChoice>();
    }

    public void Speak(string text, string? voiceName, int rate, int volume, int pitchPercent, string? audioOutputId = null)
    {
        if (_disposed) return;

        bool useSherpa = _sherpa is { IsSupported: true } &&
            ((!string.IsNullOrWhiteSpace(voiceName) &&
              voiceName.StartsWith(PiperVoiceDiscovery.IdPrefix, StringComparison.OrdinalIgnoreCase)) ||
             _system is not { IsSupported: true });

        if (useSherpa)
        {
            _system?.Stop();
            _active = _sherpa;
            string? resolvedOutput = audioOutputId;
            if (!string.IsNullOrWhiteSpace(audioOutputId) && _system is { IsSupported: true })
            {
                // AI-26: cachear la enumeración OpenAL para no consultar dispositivos en cada párrafo.
                IReadOnlyList<TtsAudioOutputChoice> openAlOutputs = GetCachedOpenAlOutputs();
                resolvedOutput = OpenAlAudioPlayer.ResolveOpenAlDeviceName(
                    audioOutputId,
                    _system.GetAudioOutputs(),
                    openAlOutputs);
            }
            _sherpa!.Speak(text, voiceName, rate, volume, pitchPercent, resolvedOutput);
        }
        else if (_system is { IsSupported: true })
        {
            _sherpa?.Stop();
            _active = _system;
            _system.Speak(text, voiceName, rate, volume, pitchPercent, audioOutputId);
        }
    }

    private IReadOnlyList<TtsAudioOutputChoice> GetCachedOpenAlOutputs()
    {
        long now = Environment.TickCount64;
        var cached = _cachedOpenAlOutputs;
        if (cached is not null && now - Interlocked.Read(ref _cachedOpenAlOutputsTicks) < AudioOutputsCacheTtlMs)
            return cached;

        var fresh = _sherpa!.GetAudioOutputs();
        _cachedOpenAlOutputs = fresh;
        Interlocked.Exchange(ref _cachedOpenAlOutputsTicks, now);
        return fresh;
    }

    public bool SynthesizeParagraphsToWavFile(
        IReadOnlyList<string> paragraphs,
        string? voiceName,
        int rate,
        int volume,
        int pitchPercent,
        int paragraphPauseMs,
        string outputWavPath,
        Action<double>? onProgress,
        CancellationToken ct)
    {
        if (_disposed || paragraphs.Count == 0) return false;

        bool useSherpa = _sherpa is { IsSupported: true } &&
            ((!string.IsNullOrWhiteSpace(voiceName) &&
              voiceName.StartsWith(PiperVoiceDiscovery.IdPrefix, StringComparison.OrdinalIgnoreCase)) ||
             _system is not { IsSupported: true });

        if (useSherpa)
        {
            using var fs = new System.IO.FileStream(outputWavPath, System.IO.FileMode.Create, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None);
            return _sherpa!.SynthesizeParagraphsToWav(paragraphs, voiceName, rate, volume, paragraphPauseMs, fs, onProgress, ct);
        }

        if (_system is { IsSupported: true })
        {
            return _system.SynthesizeParagraphsToWavFile(paragraphs, voiceName, rate, volume, pitchPercent, paragraphPauseMs, outputWavPath, onProgress, ct);
        }

        return false;
    }

    public void Pause() => _active?.Pause();

    public void Resume() => _active?.Resume();

    public void Stop()
    {
        _system?.Stop();
        _sherpa?.Stop();
    }

    private void OnInnerSpeakCompleted(object? sender, EventArgs e)
    {
        if (ReferenceEquals(sender, _active))
            SpeakCompleted?.Invoke(this, EventArgs.Empty);
    }

    private void OnInnerLoadingChanged(bool loading) => IsLoadingChanged?.Invoke(loading);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_system is not null)
        {
            _system.SpeakCompleted -= OnInnerSpeakCompleted;
            _system.SpeechProgress -= _systemProgressHandler;
        }
        if (_sherpa is not null)
        {
            _sherpa.SpeakCompleted -= OnInnerSpeakCompleted;
            _sherpa.IsLoadingChanged -= OnInnerLoadingChanged;
            _sherpa.SpeechProgress -= _sherpaProgressHandler;
        }
        try { _system?.Dispose(); } catch { }
        try { _sherpa?.Dispose(); } catch { }
    }
}

public sealed class NullTtsService : ITtsService
{
    public bool IsSupported => false;
    public event EventHandler? SpeakCompleted { add { } remove { } }
    public IReadOnlyList<TtsVoiceChoice> GetVoices() => Array.Empty<TtsVoiceChoice>();
    public IReadOnlyList<TtsAudioOutputChoice> GetAudioOutputs() => Array.Empty<TtsAudioOutputChoice>();
    public void Speak(string text, string? voiceName, int rate, int volume, int pitchPercent, string? audioOutputId = null) { }
    public void Pause() { }
    public void Resume() { }
    public void Stop() { }
    public void Dispose() { }
}

[SupportedOSPlatform("windows")]
public sealed class WindowsTtsService : ITtsService
{
    private const int SvsFlagsAsync = 1;
    private const int SvsfPurgeBeforeSpeak = 2;
    private const int SvsfIsXml = 8;
    // AI-10: indicar explícitamente texto plano a SAPI para evitar interpretación accidental como XML.
    private const int SvsfIsNotXml = 16;

    private static readonly long AudioOutputsCacheTtlMs = 30_000;
    private volatile IReadOnlyList<TtsAudioOutputChoice>? _cachedAudioOutputs;
    private long _cachedAudioOutputsTicks;

    private static readonly (RegistryHive Hive, string HiveName, string SubKeyPath)[] VoiceTokenLocations =
    [
        (RegistryHive.LocalMachine, "HKEY_LOCAL_MACHINE", @"SOFTWARE\Microsoft\Speech_OneCore\Voices\Tokens"),
        (RegistryHive.CurrentUser, "HKEY_CURRENT_USER", @"SOFTWARE\Microsoft\Speech_OneCore\Voices\Tokens"),
        (RegistryHive.LocalMachine, "HKEY_LOCAL_MACHINE", @"SOFTWARE\Microsoft\Speech\Voices\Tokens"),
        (RegistryHive.CurrentUser, "HKEY_CURRENT_USER", @"SOFTWARE\Microsoft\Speech\Voices\Tokens")
    ];

    private readonly ConcurrentQueue<Action> _commands = new();
    private readonly AutoResetEvent _wakeEvent = new(false);
    private readonly Thread _workerThread;
    private readonly Type _spTokenType;

    // Owned exclusively by the dedicated STA worker thread (no cross-apartment COM marshaling).
    private dynamic? _voice;
    private bool _isSpeaking;
    private bool _paused;
    private int _activeGeneration;
    private int _speakGeneration;
    private int _disposed;
    private int _wakeEventDisposed;
    private volatile bool _shutdownRequested;

    private void DisposeWakeEventOnce()
    {
        if (Interlocked.Exchange(ref _wakeEventDisposed, 1) == 0)
        {
            try { _wakeEvent.Dispose(); } catch (ObjectDisposedException) { }
        }
    }

    // Word-progress tracking: when speaking XML (pitch), SAPI reports positions in the XML
    // string, so we keep a map from XML index → original text index.
    private int[]? _xmlToTextMap;
    private int _xmlPrefixLength;
    private int _spokenTextLength;
    private int _lastReportedWordPos = -1;
    private int _lastReportedWordLen = -1;

    public event Action<int, int>? SpeechProgress;

    private static readonly TimeSpan DefaultInitTimeout = TimeSpan.FromSeconds(5);

    private readonly LogService? _log;

    public WindowsTtsService(LogService? log = null)
        : this(log, voiceFactory: null, DefaultInitTimeout)
    {
    }

    internal WindowsTtsService(LogService? log, Func<object?>? voiceFactory, TimeSpan initTimeout)
    {
        _log = log;
        var spVoiceType = Type.GetTypeFromProgID("SAPI.SpVoice")
            ?? throw new PlatformNotSupportedException("SAPI.SpVoice COM class is not available.");
        _spTokenType = Type.GetTypeFromProgID("SAPI.SpObjectToken")
            ?? throw new PlatformNotSupportedException("SAPI.SpObjectToken COM class is not available.");

        var initDone = new ManualResetEventSlim(false);
        Exception? initError = null;
        bool timedOut = false;

        _workerThread = new Thread(() =>
        {
            try
            {
                try
                {
                    object? voice = voiceFactory is not null
                        ? voiceFactory()
                        : Activator.CreateInstance(spVoiceType);
                    _voice = voice
                        ?? throw new PlatformNotSupportedException("Failed to create SAPI.SpVoice instance.");
                }
                catch (Exception ex)
                {
                    initError = ex;
                    try { initDone.Set(); } catch (ObjectDisposedException) { }
                    return;
                }

                if (Volatile.Read(ref timedOut))
                {
                    try
                    {
                        if (_voice is not null && Marshal.IsComObject(_voice))
                            Marshal.FinalReleaseComObject(_voice);
                    }
                    catch { }
                    _voice = null;
                    return;
                }

                try { initDone.Set(); } catch (ObjectDisposedException) { }
                try
                {
                    WorkerLoop();
                }
                catch (Exception ex)
                {
                    // CONC-01: ninguna excepción debe escapar de este hilo de fondo
                    // (terminaría el proceso); loguear y salir limpiamente.
                    LogWarn("Error fatal en worker Windows TTS", ex);
                }
            }
            finally
            {
                if (Volatile.Read(ref _disposed) != 0)
                    DisposeWakeEventOnce();
            }
        })
        {
            IsBackground = true,
            Name = "LupasReader.SapiTts"
        };
        _workerThread.SetApartmentState(ApartmentState.STA);
        _workerThread.Start();

        if (!initDone.Wait(initTimeout))
        {
            Volatile.Write(ref timedOut, true);
            _shutdownRequested = true;
            Interlocked.Exchange(ref _disposed, 1);
            if (!_workerThread.IsAlive)
                DisposeWakeEventOnce();
            throw new TimeoutException($"SAPI.SpVoice initialization timed out after {initTimeout.TotalSeconds:0.#}s.");
        }

        initDone.Dispose();

        if (initError is not null)
        {
            Interlocked.Exchange(ref _disposed, 1);
            if (_workerThread.Join(TimeSpan.FromSeconds(1)))
                DisposeWakeEventOnce();
            ExceptionDispatchInfo.Capture(initError).Throw();
        }
    }

    public bool IsSupported => Volatile.Read(ref _disposed) == 0;

    public event EventHandler? SpeakCompleted;

    private void EnqueueCommand(Action action)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        _commands.Enqueue(action);
        try
        {
            _wakeEvent.Set();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private T InvokeOnWorker<T>(Func<T> func, T fallback)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return fallback;

        if (Thread.CurrentThread == _workerThread)
            return func();

        // AI-11: usar TaskCompletionSource en lugar de ManualResetEventSlim con using,
        // para que un timeout no provoque ObjectDisposedException en el worker STA.
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        EnqueueCommand(() =>
        {
            try
            {
                tcs.TrySetResult(func());
            }
            catch
            {
                tcs.TrySetResult(fallback);
            }
        });

        try
        {
            if (tcs.Task.Wait(TimeSpan.FromSeconds(3)))
                return tcs.Task.Result;
        }
        catch
        {
        }

        return fallback;
    }

    private void LogWarn(string message, Exception? ex = null)
    {
        if (_log is not null) _log.Warn("WindowsTts", message, ex);
        else Trace.TraceWarning(ex is null ? $"[WindowsTts] {message}" : $"[WindowsTts] {message}: {ex.Message}");
    }

    private void WorkerLoop()
    {
        try
        {
            while (!_shutdownRequested)
            {
                while (!_shutdownRequested && _commands.TryDequeue(out var cmd))
                {
                    try { cmd(); }
                    catch (Exception ex)
                    {
                        LogWarn("Error ejecutando comando en worker Windows TTS", ex);
                    }
                }

                if (_shutdownRequested)
                    break;

                if (_isSpeaking && !_paused && _voice is not null)
                {
                    bool completed = false;
                    try
                    {
                        // Non-blocking poll on the owning STA thread (0 ms).
                        completed = (bool)_voice.WaitUntilDone(0);
                    }
                    catch
                    {
                        _isSpeaking = false;
                    }

                    if (!completed && _isSpeaking)
                    {
                        var progress = TryReadWordProgressOnWorker();
                        if (progress is { } p && _activeGeneration == Volatile.Read(ref _speakGeneration))
                        {
                            try { SpeechProgress?.Invoke(p.Pos, p.Len); } catch { }
                        }
                    }
                    else if (completed)
                    {
                        _isSpeaking = false;
                        if (_activeGeneration == Volatile.Read(ref _speakGeneration))
                        {
                            try { SpeakCompleted?.Invoke(this, EventArgs.Empty); } catch { }
                        }
                    }
                }

                try
                {
                    _wakeEvent.WaitOne(_isSpeaking && !_paused ? 25 : 250);
                }
                catch (ObjectDisposedException)
                {
                    // CONC-01: el hilo principal puede disposed _wakeEvent en la
                    // ruta de timeout del ctor; tratarlo como shutdown y salir.
                    break;
                }
            }
        }
        finally
        {
            if (_voice is not null)
            {
                if (_paused)
                {
                    try { _voice.Resume(); } catch { }
                    _paused = false;
                }
                try { _voice.Speak(string.Empty, SvsFlagsAsync | SvsfPurgeBeforeSpeak); } catch { }
                var voiceToRelease = _voice;
                _voice = null;
                if (Marshal.IsComObject(voiceToRelease))
                {
                    try { Marshal.FinalReleaseComObject(voiceToRelease); } catch { }
                }
            }
        }
    }

    public IReadOnlyList<TtsVoiceChoice> GetVoices()
    {
        if (Volatile.Read(ref _disposed) != 0) return Array.Empty<TtsVoiceChoice>();

        var result = new List<TtsVoiceChoice>();
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var regView = Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Default;

        foreach (var (hive, hiveName, subKeyPath) in VoiceTokenLocations)
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, regView);
                using var tokensKey = baseKey.OpenSubKey(subKeyPath);
                if (tokensKey is null) continue;

                foreach (var subKeyName in tokensKey.GetSubKeyNames())
                {
                    var fullTokenId = $@"{hiveName}\{subKeyPath}\{subKeyName}";
                    var info = TryGetTokenInfo(fullTokenId);
                    if (info is null || string.IsNullOrWhiteSpace(info.Value.Description)) continue;

                    var (desc, langCode, langName) = info.Value;
                    string dedupKey = BuildVoiceDeduplicationKey(desc, langCode);
                    if (seenKeys.Add(dedupKey))
                        result.Add(new TtsVoiceChoice(fullTokenId, desc, langCode, langName));
                }
            }
            catch
            {
                // Ignore inaccessible registry hives/paths.
            }
        }

        result.Sort((a, b) =>
        {
            int langCmp = string.Compare(a.LanguageName, b.LanguageName, StringComparison.CurrentCultureIgnoreCase);
            if (langCmp != 0) return langCmp;
            return string.Compare(a.DisplayName, b.DisplayName, StringComparison.CurrentCultureIgnoreCase);
        });
        return result;
    }

    public IReadOnlyList<TtsAudioOutputChoice> GetAudioOutputs()
    {
        // AI-26: cachear salidas de audio SAPI para evitar bloquear la UI hasta 3 s en cada apertura/Speak.
        long now = Environment.TickCount64;
        var cached = _cachedAudioOutputs;
        if (cached is not null && now - Interlocked.Read(ref _cachedAudioOutputsTicks) < AudioOutputsCacheTtlMs)
            return cached;

        var fresh = InvokeOnWorker(GetAudioOutputsOnWorker, Array.Empty<TtsAudioOutputChoice>());
        if (fresh.Count > 0 || cached is null)
        {
            _cachedAudioOutputs = fresh;
            Interlocked.Exchange(ref _cachedAudioOutputsTicks, now);
        }
        return fresh;
    }

    private IReadOnlyList<TtsAudioOutputChoice> GetAudioOutputsOnWorker()
    {
        var result = new List<TtsAudioOutputChoice>();
        if (_voice is null) return result;
        object? outputsObj = null;
        try
        {
            outputsObj = _voice.GetAudioOutputs();
            if (outputsObj is null) return result;
            dynamic outputs = outputsObj;
            int count = (int)outputs.Count;
            for (int i = 0; i < count; i++)
            {
                object? itemObj = null;
                try
                {
                    itemObj = outputs.Item(i);
                    if (itemObj is null) continue;
                    dynamic item = itemObj;
                    string? id = item.Id as string;
                    string? desc = item.GetDescription(0) as string;
                    if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(desc))
                        result.Add(new TtsAudioOutputChoice(id, desc));
                }
                catch (Exception ex)
                {
                    LogWarn("Error enumerando salida de audio SAPI", ex);
                }
                finally
                {
                    if (itemObj is not null && Marshal.IsComObject(itemObj))
                    {
                        try { Marshal.FinalReleaseComObject(itemObj); } catch { }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            LogWarn("Error al obtener salidas de audio SAPI", ex);
        }
        finally
        {
            if (outputsObj is not null && Marshal.IsComObject(outputsObj))
            {
                try { Marshal.FinalReleaseComObject(outputsObj); } catch { }
            }
        }
        return result;
    }

    public static string BuildVoiceDeduplicationKey(string description, string languageCode)
    {
        string baseName = description.Trim();
        int dashIdx = baseName.IndexOf(" - ", StringComparison.Ordinal);
        if (dashIdx > 0)
            baseName = baseName[..dashIdx].Trim();

        if (baseName.EndsWith(" Desktop", StringComparison.OrdinalIgnoreCase))
            baseName = baseName[..^" Desktop".Length].Trim();

        return $"{baseName.ToLowerInvariant()}|{languageCode.ToLowerInvariant()}";
    }

    public void Speak(string text, string? voiceName, int rate, int volume, int pitchPercent, string? audioOutputId = null)
    {
        if (Volatile.Read(ref _disposed) != 0) return;

        int generation = Interlocked.Increment(ref _speakGeneration);
        EnqueueCommand(() => SpeakOnWorker(text, voiceName, rate, volume, pitchPercent, audioOutputId, generation));
    }

    private void SpeakOnWorker(string text, string? voiceName, int rate, int volume, int pitchPercent, string? audioOutputId, int generation)
    {
        if (_voice is null || _shutdownRequested || generation != Volatile.Read(ref _speakGeneration))
            return;

        if (_paused)
        {
            try { _voice.Resume(); } catch { }
            _paused = false;
        }

        try { _voice.Speak(string.Empty, SvsFlagsAsync | SvsfPurgeBeforeSpeak); } catch { }
        _isSpeaking = false;

        if (string.IsNullOrWhiteSpace(text))
            return;

        ApplyAudioOutputLocked(audioOutputId);
        ApplyVoiceSelectionLocked(voiceName);

        _voice.Rate = Math.Clamp(rate, -10, 10);
        _voice.Volume = Math.Clamp(volume, 0, 100);

        int pitch = Math.Clamp((int)Math.Round(pitchPercent / 5.0), -10, 10);
        bool spoke = false;
        _spokenTextLength = text.Length;
        _lastReportedWordPos = -1;
        _lastReportedWordLen = -1;
        _xmlToTextMap = null;
        _xmlPrefixLength = 0;
        if (pitch != 0)
        {
            try
            {
                var (escaped, map) = EscapeXmlWithMap(text);
                string prefix = $"<pitch absmiddle=\"{pitch}\">";
                var xml = prefix + escaped + "</pitch>";
                _xmlToTextMap = map;
                _xmlPrefixLength = prefix.Length;
                _voice.Speak(xml, SvsFlagsAsync | SvsfIsXml);
                spoke = true;
            }
            catch
            {
                spoke = false;
                _xmlToTextMap = null;
                _xmlPrefixLength = 0;
            }
        }

        if (!spoke)
            _voice.Speak(text, SvsFlagsAsync | SvsfIsNotXml);

        _activeGeneration = generation;
        _isSpeaking = true;
    }

    public void Pause()
    {
        EnqueueCommand(() =>
        {
            if (_voice is null || _paused || !_isSpeaking) return;
            try
            {
                _voice.Pause();
                _paused = true;
            }
            catch { }
        });
    }

    public void Resume()
    {
        EnqueueCommand(() =>
        {
            if (_voice is null || !_paused) return;
            try
            {
                _voice.Resume();
                _paused = false;
            }
            catch { }
        });
    }

    public void Stop()
    {
        if (Volatile.Read(ref _disposed) != 0) return;

        Interlocked.Increment(ref _speakGeneration);
        EnqueueCommand(() =>
        {
            if (_voice is null) return;
            _isSpeaking = false;
            if (_paused)
            {
                try { _voice.Resume(); } catch { }
                _paused = false;
            }
            try { _voice.Speak(string.Empty, SvsFlagsAsync | SvsfPurgeBeforeSpeak); } catch { }
        });
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        Interlocked.Increment(ref _speakGeneration);
        _shutdownRequested = true;
        try { _wakeEvent.Set(); } catch (ObjectDisposedException) { }

        if (Thread.CurrentThread != _workerThread)
        {
            if (_workerThread.Join(TimeSpan.FromSeconds(2)))
                DisposeWakeEventOnce();
        }
    }

    private (string Description, string LanguageCode, string LanguageName)? TryGetTokenInfo(string fullTokenId)
    {
        object? tokenObj = null;
        try
        {
            tokenObj = Activator.CreateInstance(_spTokenType);
            if (tokenObj is null) return null;
            dynamic token = tokenObj;
            token.SetId(fullTokenId, null, false);
            string? desc = token.GetDescription(0) as string;
            if (string.IsNullOrWhiteSpace(desc)) return null;

            string langCode = "";
            string langName = "";
            try
            {
                string? langHex = token.GetAttribute("Language") as string;
                if (!string.IsNullOrWhiteSpace(langHex) &&
                    int.TryParse(langHex.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int lcid))
                {
                    var culture = CultureInfo.GetCultureInfo(lcid);
                    langCode = culture.Name;
                    langName = CultureInfo.CurrentUICulture.TextInfo.ToTitleCase(culture.NativeName);
                }
            }
            catch { }

            return (desc, langCode, langName);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (tokenObj is not null && Marshal.IsComObject(tokenObj))
            {
                try { Marshal.FinalReleaseComObject(tokenObj); } catch { }
            }
        }
    }

    public bool SynthesizeParagraphsToWavFile(
        IReadOnlyList<string> paragraphs,
        string? voiceName,
        int rate,
        int volume,
        int pitchPercent,
        int paragraphPauseMs,
        string outputWavPath,
        Action<double>? onProgress,
        CancellationToken ct)
    {
        if (Volatile.Read(ref _disposed) != 0 || paragraphs.Count == 0) return false;

        object? exportVoiceObj = null;
        object? fileStreamObj = null;
        dynamic? exportVoice = null;
        dynamic? fileStream = null;
        bool streamOpened = false;
        bool streamAttached = false;

        try
        {
            var spVoiceType = Type.GetTypeFromProgID("SAPI.SpVoice");
            var spFileStreamType = Type.GetTypeFromProgID("SAPI.SpFileStream");
            if (spVoiceType is null || spFileStreamType is null) return false;

            exportVoiceObj = Activator.CreateInstance(spVoiceType);
            fileStreamObj = Activator.CreateInstance(spFileStreamType);
            if (exportVoiceObj is null || fileStreamObj is null) return false;

            exportVoice = exportVoiceObj;
            fileStream = fileStreamObj;

            ApplyVoiceSelection(exportVoice, voiceName);

            exportVoice.Rate = Math.Clamp(rate, -10, 10);
            exportVoice.Volume = Math.Clamp(volume, 0, 100);

            // SSFMCreateForWrite = 3
            fileStream.Open(outputWavPath, 3, false);
            streamOpened = true;
            exportVoice.AudioOutputStream = fileStream;
            streamAttached = true;

            int clampedPitch = Math.Clamp(pitchPercent, -50, 50);
            int pitchVal = (int)Math.Round(clampedPitch / 5.0);

            for (int i = 0; i < paragraphs.Count; i++)
            {
                if (ct.IsCancellationRequested)
                    return false;

                string text = paragraphs[i];
                if (string.IsNullOrWhiteSpace(text))
                {
                    onProgress?.Invoke((double)(i + 1) / paragraphs.Count);
                    continue;
                }

                string sanitized = StripInvalidXmlChars(text);
                string escaped = SecurityElement.Escape(sanitized) ?? sanitized;
                string silenceTag = paragraphPauseMs > 0 && i < paragraphs.Count - 1
                    ? $"<silence msec=\"{paragraphPauseMs}\"/>"
                    : "";

                if (pitchVal != 0 || silenceTag.Length > 0)
                {
                    string body = pitchVal != 0
                        ? $"<pitch absmiddle=\"{pitchVal}\">{escaped}</pitch>{silenceTag}"
                        : $"{escaped}{silenceTag}";
                    exportVoice.Speak(body, SvsFlagsAsync | SvsfIsXml);
                }
                else
                {
                    exportVoice.Speak(sanitized, SvsFlagsAsync | SvsfIsNotXml);
                }

                while (!(bool)exportVoice.WaitUntilDone(40))
                {
                    if (ct.IsCancellationRequested)
                    {
                        try { exportVoice.Speak(string.Empty, SvsFlagsAsync | SvsfPurgeBeforeSpeak); } catch { }
                        return false;
                    }
                }

                onProgress?.Invoke((double)(i + 1) / paragraphs.Count);
            }

            // Detach AudioOutputStream before closing fileStream so SAPI flushes and releases the file handle.
            try { exportVoice.AudioOutputStream = null; } catch { }
            streamAttached = false;
            try { fileStream.Close(); } catch { }
            streamOpened = false;

            return System.IO.File.Exists(outputWavPath) && new System.IO.FileInfo(outputWavPath).Length > 44;
        }
        catch (Exception ex)
        {
            LogWarn("Error sintetizando párrafos a WAV con SAPI", ex);
            return false;
        }
        finally
        {
            if (streamAttached && exportVoice is not null)
            {
                try { exportVoice.Speak(string.Empty, SvsFlagsAsync | SvsfPurgeBeforeSpeak); } catch { }
                try { exportVoice.WaitUntilDone(500); } catch { }
                try { exportVoice.AudioOutputStream = null; } catch { }
            }
            if (streamOpened && fileStream is not null)
            {
                try { fileStream.Close(); } catch { }
            }
            if (fileStreamObj is not null && Marshal.IsComObject(fileStreamObj))
                try { Marshal.FinalReleaseComObject(fileStreamObj); } catch { }
            if (exportVoiceObj is not null && Marshal.IsComObject(exportVoiceObj))
                try { Marshal.FinalReleaseComObject(exportVoiceObj); } catch { }
        }
    }

    internal static bool IsValidXmlChar(char c)
        => c is '\t' or '\r' or '\n' || (c >= 0x20 && c <= 0xD7FF) || (c >= 0xE000 && c <= 0xFFFD);

    private static string StripInvalidXmlChars(string text)
    {
        var sb = new System.Text.StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (IsValidXmlChar(c))
                sb.Append(c);
        }
        return sb.ToString();
    }

    private void ApplyAudioOutputLocked(string? audioOutputId)
    {
        if (_voice is null) return;
        if (string.IsNullOrWhiteSpace(audioOutputId))
        {
            try { _voice.AudioOutput = null; } catch { }
            return;
        }

        if (TrySetAudioOutputTokenLocked(audioOutputId))
            return;

        foreach (var choice in GetAudioOutputs())
        {
            if (string.Equals(choice.DisplayName, audioOutputId, StringComparison.OrdinalIgnoreCase) ||
                choice.DisplayName.Contains(audioOutputId, StringComparison.OrdinalIgnoreCase))
            {
                if (TrySetAudioOutputTokenLocked(choice.Id))
                    return;
            }
        }
    }

    private bool TrySetAudioOutputTokenLocked(string tokenId)
    {
        object? tokenObj = null;
        try
        {
            tokenObj = Activator.CreateInstance(_spTokenType);
            if (tokenObj is null) return false;
            dynamic token = tokenObj;
            token.SetId(tokenId, null, false);
            _voice!.AudioOutput = token;
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (tokenObj is not null && Marshal.IsComObject(tokenObj))
            {
                try { Marshal.FinalReleaseComObject(tokenObj); } catch { }
            }
        }
    }

    private void ApplyVoiceSelectionLocked(string? voiceName)
    {
        if (_voice is null) return;
        ApplyVoiceSelection(_voice, voiceName);
    }

    private void ApplyVoiceSelection(dynamic targetVoice, string? voiceName)
    {
        if (string.IsNullOrWhiteSpace(voiceName)) return;

        if (TrySetVoiceToken(targetVoice, voiceName)) return;

        foreach (var choice in GetVoices())
        {
            if (string.Equals(choice.DisplayName, voiceName, StringComparison.OrdinalIgnoreCase) ||
                choice.DisplayName.Contains(voiceName, StringComparison.OrdinalIgnoreCase))
            {
                if (TrySetVoiceToken(targetVoice, choice.Id))
                    return;
            }
        }
    }

    private bool TrySetVoiceToken(dynamic targetVoice, string fullTokenId)
    {
        object? tokenObj = null;
        try
        {
            tokenObj = Activator.CreateInstance(_spTokenType);
            if (tokenObj is null) return false;
            dynamic token = tokenObj;
            token.SetId(fullTokenId, null, false);
            targetVoice.Voice = token;
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (tokenObj is not null && Marshal.IsComObject(tokenObj))
            {
                try { Marshal.FinalReleaseComObject(tokenObj); } catch { }
            }
        }
    }

    /// <summary>
    /// Reads SpVoice.Status.InputWordPosition/Length and maps it to the original text.
    /// Returns null when the position hasn't changed since the last report.
    /// </summary>
    private (int Pos, int Len)? TryReadWordProgressOnWorker()
    {
        if (_voice is null) return null;
        object? statusObj = null;
        try
        {
            statusObj = _voice.Status;
            if (statusObj is null) return null;
            dynamic status = statusObj;
            int pos = (int)status.InputWordPosition;
            int len = (int)status.InputWordLength;
            if (pos == _lastReportedWordPos && len == _lastReportedWordLen) return null;
            _lastReportedWordPos = pos;
            _lastReportedWordLen = len;

            var mapped = MapWordPosition(pos, len, _xmlToTextMap, _xmlPrefixLength, _spokenTextLength);
            return mapped;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (statusObj is not null && Marshal.IsComObject(statusObj))
            {
                try { Marshal.ReleaseComObject(statusObj); } catch { }
            }
        }
    }

    /// <summary>
    /// Maps a SAPI word position (which may refer to an XML-wrapped string) back to the
    /// original text. Returns null if the position is outside the spoken text.
    /// </summary>
    internal static (int Pos, int Len)? MapWordPosition(int pos, int len, int[]? xmlToTextMap, int xmlPrefixLength, int textLength)
    {
        if (pos < 0 || textLength <= 0) return null;
        len = Math.Max(0, len);
        if (xmlToTextMap is null)
        {
            if (pos >= textLength) return null;
            return (pos, Math.Min(len, textLength - pos));
        }

        int start = pos - xmlPrefixLength;
        if (start < 0 || start >= xmlToTextMap.Length) return null;
        int endXml = Math.Clamp(start + Math.Max(1, len) - 1, start, xmlToTextMap.Length - 1);
        int origStart = xmlToTextMap[start];
        int origEnd = xmlToTextMap[endXml] + 1;
        return (origStart, len == 0 ? 0 : Math.Max(0, origEnd - origStart));
    }

    /// <summary>
    /// XML-escapes text while keeping a map from each escaped character index to the index
    /// of the original character it came from.
    /// </summary>
    internal static (string Escaped, int[] Map) EscapeXmlWithMap(string text)
    {
        var sb = new System.Text.StringBuilder(text.Length + 16);
        var map = new List<int>(text.Length + 16);
        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            // AI-10: preservar pares sustitutos UTF-16 válidos (emojis, CJK suplementario).
            if (i + 1 < text.Length && char.IsHighSurrogate(ch) && char.IsLowSurrogate(text[i + 1]))
            {
                sb.Append(ch);
                sb.Append(text[i + 1]);
                map.Add(i);
                map.Add(i + 1);
                i++;
                continue;
            }
            if (!IsValidXmlChar(ch))
                continue;
            string piece = ch switch
            {
                '<' => "&lt;",
                '>' => "&gt;",
                '"' => "&quot;",
                '\'' => "&apos;",
                '&' => "&amp;",
                _ => null!
            };
            if (piece is null)
            {
                sb.Append(ch);
                map.Add(i);
            }
            else
            {
                sb.Append(piece);
                for (int k = 0; k < piece.Length; k++) map.Add(i);
            }
        }
        return (sb.ToString(), map.ToArray());
    }
}
