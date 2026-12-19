using System;
using System.Collections.Generic;
using System.Globalization;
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
    public static ITtsService Create()
    {
        ITtsService? system = null;
        if (OperatingSystem.IsWindows())
        {
            try { system = new WindowsTtsService(); } catch { system = null; }
        }

        SherpaTtsService? sherpa = null;
        try { sherpa = new SherpaTtsService(); } catch { sherpa = null; }

        if (system is null && sherpa is null)
            return new NullTtsService();

        return new CompositeTtsService(system, sherpa);
    }
}

public sealed class CompositeTtsService : ITtsService
{
    private readonly ITtsService? _system;
    private readonly SherpaTtsService? _sherpa;
    private ITtsService? _active;
    private bool _disposed;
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
        if (!string.IsNullOrWhiteSpace(voiceId) &&
            voiceId.StartsWith(PiperVoiceDiscovery.IdPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        return _system is not null || _sherpa?.SupportsPitch(voiceId) == true;
    }

    public void RefreshVoices() => _sherpa?.RefreshVoices();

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
            _sherpa!.Speak(text, voiceName, rate, volume, pitchPercent, audioOutputId);
        }
        else if (_system is { IsSupported: true })
        {
            _sherpa?.Stop();
            _active = _system;
            _system.Speak(text, voiceName, rate, volume, pitchPercent, audioOutputId);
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

    private static readonly (RegistryHive Hive, string HiveName, string SubKeyPath)[] VoiceTokenLocations =
    [
        (RegistryHive.LocalMachine, "HKEY_LOCAL_MACHINE", @"SOFTWARE\Microsoft\Speech_OneCore\Voices\Tokens"),
        (RegistryHive.CurrentUser, "HKEY_CURRENT_USER", @"SOFTWARE\Microsoft\Speech_OneCore\Voices\Tokens"),
        (RegistryHive.LocalMachine, "HKEY_LOCAL_MACHINE", @"SOFTWARE\Microsoft\Speech\Voices\Tokens"),
        (RegistryHive.CurrentUser, "HKEY_CURRENT_USER", @"SOFTWARE\Microsoft\Speech\Voices\Tokens")
    ];

    private readonly object _sync = new();
    private readonly Type _spTokenType;
    private dynamic? _voice;
    private CancellationTokenSource? _waitCts;
    private int _speakGeneration;
    private bool _paused;
    private bool _disposed;

    // Word-progress tracking: when speaking XML (pitch), SAPI reports positions in the XML
    // string, so we keep a map from XML index → original text index.
    private int[]? _xmlToTextMap;
    private int _xmlPrefixLength;
    private int _spokenTextLength;
    private int _lastReportedWordPos = -1;
    private int _lastReportedWordLen = -1;

    public event Action<int, int>? SpeechProgress;

    public WindowsTtsService()
    {
        var spVoiceType = Type.GetTypeFromProgID("SAPI.SpVoice")
            ?? throw new PlatformNotSupportedException("SAPI.SpVoice COM class is not available.");
        _spTokenType = Type.GetTypeFromProgID("SAPI.SpObjectToken")
            ?? throw new PlatformNotSupportedException("SAPI.SpObjectToken COM class is not available.");
        _voice = Activator.CreateInstance(spVoiceType)
            ?? throw new PlatformNotSupportedException("Failed to create SAPI.SpVoice instance.");
    }

    public bool IsSupported => !_disposed && _voice is not null;

    public event EventHandler? SpeakCompleted;

    public IReadOnlyList<TtsVoiceChoice> GetVoices()
    {
        if (_disposed) return Array.Empty<TtsVoiceChoice>();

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
        var result = new List<TtsAudioOutputChoice>();
        lock (_sync)
        {
            if (_disposed || _voice is null) return result;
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
                    catch { }
                    finally
                    {
                        if (itemObj is not null && Marshal.IsComObject(itemObj))
                        {
                            try { Marshal.FinalReleaseComObject(itemObj); } catch { }
                        }
                    }
                }
            }
            catch { }
            finally
            {
                if (outputsObj is not null && Marshal.IsComObject(outputsObj))
                {
                    try { Marshal.FinalReleaseComObject(outputsObj); } catch { }
                }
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
        if (_disposed) return;

        CancellationToken ct;
        int generation;

        lock (_sync)
        {
            if (_disposed || _voice is null) return;

            CancelWaitLocked();
            _speakGeneration++;
            generation = _speakGeneration;

            if (_paused)
            {
                try { _voice.Resume(); } catch { }
                _paused = false;
            }

            try { _voice.Speak(string.Empty, SvsFlagsAsync | SvsfPurgeBeforeSpeak); } catch { }

            if (string.IsNullOrWhiteSpace(text)) return;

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
                _voice.Speak(text, SvsFlagsAsync);

            _waitCts = new CancellationTokenSource();
            ct = _waitCts.Token;
        }

        _ = Task.Run(() => WaitForCompletionLoop(ct, generation), CancellationToken.None);
    }

    public void Pause()
    {
        lock (_sync)
        {
            if (_disposed || _voice is null || _paused) return;
            try
            {
                _voice.Pause();
                _paused = true;
            }
            catch { }
        }
    }

    public void Resume()
    {
        lock (_sync)
        {
            if (_disposed || _voice is null || !_paused) return;
            try
            {
                _voice.Resume();
                _paused = false;
            }
            catch { }
        }
    }

    public void Stop()
    {
        lock (_sync)
        {
            if (_disposed || _voice is null) return;
            CancelWaitLocked();
            _speakGeneration++;
            if (_paused)
            {
                try { _voice.Resume(); } catch { }
                _paused = false;
            }
            try { _voice.Speak(string.Empty, SvsFlagsAsync | SvsfPurgeBeforeSpeak); } catch { }
        }
    }

    public void Dispose()
    {
        object? voiceToRelease = null;
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            CancelWaitLocked();
            _speakGeneration++;
            if (_voice is not null)
            {
                if (_paused)
                {
                    try { _voice.Resume(); } catch { }
                    _paused = false;
                }
                try { _voice.Speak(string.Empty, SvsFlagsAsync | SvsfPurgeBeforeSpeak); } catch { }
                voiceToRelease = _voice;
                _voice = null;
            }
        }

        if (voiceToRelease is not null && Marshal.IsComObject(voiceToRelease))
        {
            try { Marshal.FinalReleaseComObject(voiceToRelease); } catch { }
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
        if (_disposed || paragraphs.Count == 0) return false;

        object? exportVoiceObj = null;
        object? fileStreamObj = null;
        object? tokenObj = null;

        try
        {
            var spVoiceType = Type.GetTypeFromProgID("SAPI.SpVoice");
            var spFileStreamType = Type.GetTypeFromProgID("SAPI.SpFileStream");
            if (spVoiceType is null || spFileStreamType is null) return false;

            exportVoiceObj = Activator.CreateInstance(spVoiceType);
            fileStreamObj = Activator.CreateInstance(spFileStreamType);
            if (exportVoiceObj is null || fileStreamObj is null) return false;

            dynamic exportVoice = exportVoiceObj;
            dynamic fileStream = fileStreamObj;

            if (!string.IsNullOrWhiteSpace(voiceName))
            {
                try
                {
                    tokenObj = Activator.CreateInstance(_spTokenType);
                    if (tokenObj is not null)
                    {
                        dynamic token = tokenObj;
                        token.SetId(voiceName, null, false);
                        exportVoice.Voice = token;
                    }
                }
                catch { }
            }

            exportVoice.Rate = Math.Clamp(rate, -10, 10);
            exportVoice.Volume = Math.Clamp(volume, 0, 100);

            // SSFMCreateForWrite = 3
            fileStream.Open(outputWavPath, 3, false);
            exportVoice.AudioOutputStream = fileStream;

            int clampedPitch = Math.Clamp(pitchPercent, -50, 50);
            int pitchVal = (int)Math.Round(clampedPitch / 5.0);

            for (int i = 0; i < paragraphs.Count; i++)
            {
                if (ct.IsCancellationRequested)
                {
                    fileStream.Close();
                    return false;
                }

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
                    exportVoice.Speak(body, SvsfIsXml);
                }
                else
                {
                    exportVoice.Speak(text, 0);
                }

                onProgress?.Invoke((double)(i + 1) / paragraphs.Count);
            }

            fileStream.Close();
            return System.IO.File.Exists(outputWavPath) && new System.IO.FileInfo(outputWavPath).Length > 44;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (tokenObj is not null && Marshal.IsComObject(tokenObj))
                try { Marshal.FinalReleaseComObject(tokenObj); } catch { }
            if (fileStreamObj is not null && Marshal.IsComObject(fileStreamObj))
                try { Marshal.FinalReleaseComObject(fileStreamObj); } catch { }
            if (exportVoiceObj is not null && Marshal.IsComObject(exportVoiceObj))
                try { Marshal.FinalReleaseComObject(exportVoiceObj); } catch { }
        }
    }

    private static string StripInvalidXmlChars(string text)
    {
        var sb = new System.Text.StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (c >= 0x20 || c == '\t' || c == '\r' || c == '\n')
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

        object? tokenObj = null;
        try
        {
            tokenObj = Activator.CreateInstance(_spTokenType);
            if (tokenObj is null) return;
            dynamic token = tokenObj;
            token.SetId(audioOutputId, null, false);
            _voice.AudioOutput = token;
        }
        catch { }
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
        if (string.IsNullOrWhiteSpace(voiceName) || _voice is null) return;

        if (TrySetVoiceTokenLocked(voiceName)) return;

        foreach (var choice in GetVoices())
        {
            if (string.Equals(choice.DisplayName, voiceName, StringComparison.OrdinalIgnoreCase) ||
                choice.DisplayName.Contains(voiceName, StringComparison.OrdinalIgnoreCase))
            {
                if (TrySetVoiceTokenLocked(choice.Id))
                    return;
            }
        }
    }

    private bool TrySetVoiceTokenLocked(string fullTokenId)
    {
        object? tokenObj = null;
        try
        {
            tokenObj = Activator.CreateInstance(_spTokenType);
            if (tokenObj is null) return false;
            dynamic token = tokenObj;
            token.SetId(fullTokenId, null, false);
            _voice!.Voice = token;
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
    private (int Pos, int Len)? TryReadWordProgressLocked()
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
            string piece = text[i] switch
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
                sb.Append(text[i]);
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

    private void CancelWaitLocked()
    {
        if (_waitCts is null) return;
        try { _waitCts.Cancel(); } catch { }
        try { _waitCts.Dispose(); } catch { }
        _waitCts = null;
    }

    private void WaitForCompletionLoop(CancellationToken ct, int generation)
    {
        while (!ct.IsCancellationRequested)
        {
            bool completed = false;
            (int Pos, int Len)? progress = null;
            lock (_sync)
            {
                if (_disposed || _voice is null || ct.IsCancellationRequested || generation != _speakGeneration)
                    return;

                if (!_paused)
                {
                    try
                    {
                        completed = (bool)_voice.WaitUntilDone(40);
                    }
                    catch
                    {
                        return;
                    }

                    if (!completed)
                        progress = TryReadWordProgressLocked();
                }
            }

            if (progress is { } p && !ct.IsCancellationRequested && generation == _speakGeneration)
            {
                try { SpeechProgress?.Invoke(p.Pos, p.Len); } catch { }
            }

            if (completed)
            {
                if (!ct.IsCancellationRequested && generation == _speakGeneration)
                    SpeakCompleted?.Invoke(this, EventArgs.Empty);
                return;
            }

            Thread.Sleep(25);
        }
    }
}
