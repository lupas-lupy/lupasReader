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

public sealed record TtsVoiceChoice(
    string Id,
    string DisplayName,
    string LanguageCode = "",
    string LanguageName = "");

public sealed record TtsAudioOutputChoice(string Id, string DisplayName);

public interface ITtsService : IDisposable
{
    bool IsSupported { get; }
    IReadOnlyList<TtsVoiceChoice> GetVoices();
    IReadOnlyList<TtsAudioOutputChoice> GetAudioOutputs();
    void Speak(string text, string? voiceName, int rate, int volume, int pitchPercent, string? audioOutputId = null);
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
