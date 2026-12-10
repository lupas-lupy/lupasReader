using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace LupasReader.Services.Epub;

public sealed record TtsVoiceChoice(string Id, string DisplayName);

public interface ITtsService : IDisposable
{
    bool IsSupported { get; }
    IReadOnlyList<TtsVoiceChoice> GetVoices();
    void Speak(string text, string? voiceName, int rate, int volume, int pitchPercent);
    void Pause();
    void Resume();
    void Stop();
    event EventHandler? SpeakCompleted;
}

public static class TtsServiceFactory
{
    public static ITtsService Create()
    {
        if (OperatingSystem.IsWindows())
        {
            try
            {
                return new WindowsTtsService();
            }
            catch
            {
                return new NullTtsService();
            }
        }
        return new NullTtsService();
    }
}

public sealed class NullTtsService : ITtsService
{
    public bool IsSupported => false;
    public event EventHandler? SpeakCompleted { add { } remove { } }
    public IReadOnlyList<TtsVoiceChoice> GetVoices() => Array.Empty<TtsVoiceChoice>();
    public void Speak(string text, string? voiceName, int rate, int volume, int pitchPercent) { }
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
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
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
                    var description = TryGetTokenDescription(fullTokenId);
                    if (string.IsNullOrWhiteSpace(description)) continue;

                    if (seenNames.Add(description))
                        result.Add(new TtsVoiceChoice(fullTokenId, description));
                }
            }
            catch
            {
                // Ignore inaccessible registry hives/paths.
            }
        }

        result.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.CurrentCultureIgnoreCase));
        return result;
    }

    public void Speak(string text, string? voiceName, int rate, int volume, int pitchPercent)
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

            ApplyVoiceSelectionLocked(voiceName);

            _voice.Rate = Math.Clamp(rate, -10, 10);
            _voice.Volume = Math.Clamp(volume, 0, 100);

            int pitch = Math.Clamp((int)Math.Round(pitchPercent / 5.0), -10, 10);
            bool spoke = false;
            if (pitch != 0)
            {
                try
                {
                    var escaped = SecurityElement.Escape(text) ?? text;
                    var xml = $"<pitch absmiddle=\"{pitch}\">{escaped}</pitch>";
                    _voice.Speak(xml, SvsFlagsAsync | SvsfIsXml);
                    spoke = true;
                }
                catch
                {
                    spoke = false;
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

    private string? TryGetTokenDescription(string fullTokenId)
    {
        object? tokenObj = null;
        try
        {
            tokenObj = Activator.CreateInstance(_spTokenType);
            if (tokenObj is null) return null;
            dynamic token = tokenObj;
            token.SetId(fullTokenId, null, false);
            return token.GetDescription(0) as string;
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

    private void ApplyVoiceSelectionLocked(string? voiceName)
    {
        if (string.IsNullOrWhiteSpace(voiceName) || _voice is null) return;

        if (TrySetVoiceTokenLocked(voiceName)) return;

        // Fallback: match by DisplayName or partial name (e.g., migrating legacy System.Speech voice name).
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
                }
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
