using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using SherpaOnnx;

namespace LupasReader.Services.Epub;

/// <summary>
/// Cross-platform offline neural TTS service powered by sherpa-onnx (Piper/VITS) and OpenAL Soft.
/// </summary>
public sealed class SherpaTtsService : ITtsService
{
    private readonly object _sync = new();
    private readonly object _genSync = new();
    private readonly SemaphoreSlim _pipelineGate = new(1, 1);
    private readonly OpenAlAudioPlayer _player = new();
    private IReadOnlyList<DiscoveredPiperVoice> _discovered = Array.Empty<DiscoveredPiperVoice>();
    private string? _espeakDataDir;

    private string? _loadedVoiceId;
    private OfflineTts? _loadedTts;

    private CancellationTokenSource? _playCts;
    private int _speakGeneration;
    private bool _disposed;

    public SherpaTtsService()
    {
        RefreshVoices();
    }

    public bool IsSupported => !_disposed;

    public string? LastError { get; private set; }

    public bool HasVoices => _discovered.Count > 0;

    public bool HasEspeakData => !string.IsNullOrEmpty(_espeakDataDir);

    public event EventHandler? SpeakCompleted;

    public event Action<bool>? IsLoadingChanged;

    public bool SupportsPitch(string? voiceId) => false;

    public void RefreshVoices()
    {
        lock (_sync)
        {
            _espeakDataDir = PiperVoiceDiscovery.FindEspeakDataDir();
            _discovered = PiperVoiceDiscovery.DiscoverVoices();
        }
    }

    public IReadOnlyList<TtsVoiceChoice> GetVoices()
    {
        lock (_sync)
        {
            var list = new List<TtsVoiceChoice>(_discovered.Count);
            foreach (var v in _discovered)
            {
                list.Add(new TtsVoiceChoice(
                    Id: v.Id,
                    DisplayName: v.DisplayName,
                    LanguageCode: v.LanguageCode,
                    LanguageName: v.LanguageName,
                    Engine: TtsEngineKind.Sherpa));
            }
            return list;
        }
    }

    public IReadOnlyList<TtsAudioOutputChoice> GetAudioOutputs()
        => OpenAlAudioPlayer.GetOutputDevices();

    /// <summary>
    /// Synthesizes paragraphs directly to a WAV stream without audio playback, reporting progress [0..1].
    /// </summary>
    public bool SynthesizeParagraphsToWav(
        IReadOnlyList<string> paragraphs,
        string? voiceName,
        int rate,
        int volume,
        int paragraphPauseMs,
        Stream wavOutput,
        Action<double>? onProgress,
        CancellationToken ct)
    {
        if (_disposed || paragraphs.Count == 0) return false;

        DiscoveredPiperVoice? targetVoice;
        lock (_sync)
        {
            if (_disposed) return false;
            targetVoice = FindVoiceLocked(voiceName);
        }
        if (targetVoice is null) return false;

        OfflineTts? tts = EnsureModelLoaded(targetVoice, ct);
        if (tts is null || ct.IsCancellationRequested) return false;

        float speed = MapRateToSpeed(rate);
        float volGain = Math.Clamp(volume / 100f, 0f, 1f);
        int sampleRate = tts.SampleRate > 0 ? tts.SampleRate : 22050;

        // Pre-split all paragraphs into sentences so progress is smooth.
        var items = new List<(string Sentence, bool EndOfParagraph)>();
        foreach (var p in paragraphs)
        {
            var sents = SplitSentences(p);
            for (int i = 0; i < sents.Count; i++)
                items.Add((sents[i], i == sents.Count - 1));
        }
        if (items.Count == 0) return false;

        long dataBytes = 0;
        byte[] headerPlaceholder = new byte[44];
        wavOutput.Write(headerPlaceholder, 0, 44);

        int pauseSamples = paragraphPauseMs > 0
            ? (int)((long)sampleRate * paragraphPauseMs / 1000L)
            : 0;
        byte[] silenceBytes = pauseSamples > 0 ? new byte[pauseSamples * 2] : Array.Empty<byte>();

        for (int i = 0; i < items.Count; i++)
        {
            if (ct.IsCancellationRequested) return false;

            var (sentence, isEndOfPara) = items[i];
            OfflineTtsGeneratedAudio audio;
            lock (_genSync)
            {
                audio = tts.Generate(sentence, speed, 0);
            }
            try
            {
                if (ct.IsCancellationRequested) return false;
                var samples = audio.Samples;
                if (samples is { Length: > 0 })
                {
                    if (audio.SampleRate > 0 && dataBytes == 0)
                        sampleRate = audio.SampleRate;

                    byte[] pcmBytes = FloatToPcm16Bytes(samples, volGain);
                    wavOutput.Write(pcmBytes, 0, pcmBytes.Length);
                    dataBytes += pcmBytes.Length;
                }
            }
            finally
            {
                audio.Dispose();
            }

            if (isEndOfPara && silenceBytes.Length > 0 && i < items.Count - 1)
            {
                wavOutput.Write(silenceBytes, 0, silenceBytes.Length);
                dataBytes += silenceBytes.Length;
            }

            onProgress?.Invoke((double)(i + 1) / items.Count);
        }

        if (wavOutput.CanSeek)
        {
            wavOutput.Position = 0;
            WriteWavHeader(wavOutput, sampleRate, 1, 16, dataBytes);
        }
        return dataBytes > 0;
    }

    public void Speak(string text, string? voiceName, int rate, int volume, int pitchPercent, string? audioOutputId = null)
    {
        if (_disposed || string.IsNullOrWhiteSpace(text))
            return;

        DiscoveredPiperVoice? targetVoice;
        int generation;
        CancellationToken ct;

        lock (_sync)
        {
            if (_disposed) return;

            targetVoice = FindVoiceLocked(voiceName);
            if (targetVoice is null) return;

            CancelPlaybackLocked();
            _speakGeneration++;
            generation = _speakGeneration;
            _playCts = new CancellationTokenSource();
            ct = _playCts.Token;
        }

        _player.SetVolume(volume);
        float speed = MapRateToSpeed(rate);
        var sentences = SplitSentences(text);
        if (sentences.Count == 0) return;

        _ = Task.Run(() => RunSpeakPipeline(targetVoice, sentences, speed, audioOutputId, generation, ct), CancellationToken.None);
    }

    public void Pause()
    {
        if (_disposed) return;
        _player.Pause();
    }

    public void Resume()
    {
        if (_disposed) return;
        _player.Resume();
    }

    public void Stop()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _speakGeneration++;
            CancelPlaybackLocked();
        }
        _player.Stop();
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            _speakGeneration++;
            CancelPlaybackLocked();
            UnloadModelLocked();
        }
        _player.Dispose();
        _pipelineGate.Dispose();
    }

    private void RunSpeakPipeline(
        DiscoveredPiperVoice voice,
        IReadOnlyList<string> sentences,
        float speed,
        string? audioOutputId,
        int generation,
        CancellationToken ct)
    {
        bool gateAcquired = false;
        try
        {
            _pipelineGate.Wait(ct);
            gateAcquired = true;

            if (ct.IsCancellationRequested || generation != _speakGeneration)
                return;

            OfflineTts? tts = EnsureModelLoaded(voice, ct);
            if (tts is null || ct.IsCancellationRequested)
                return;

            if (!_player.EnsureOpen(audioOutputId))
            {
                LastError = "Failed to open OpenAL audio device.";
                return;
            }

            var channel = Channel.CreateBounded<(short[] Samples, int SampleRate)>(
                new BoundedChannelOptions(2)
                {
                    SingleWriter = true,
                    SingleReader = true,
                    FullMode = BoundedChannelFullMode.Wait
                });

            var producer = Task.Run(() =>
            {
                try
                {
                    foreach (var sentence in sentences)
                    {
                        if (ct.IsCancellationRequested) break;
                        OfflineTtsGeneratedAudio audio;
                        lock (_genSync)
                        {
                            audio = tts.Generate(sentence, speed, 0);
                        }
                        try
                        {
                            if (ct.IsCancellationRequested) break;

                            var samples = audio.Samples;
                            if (samples is null || samples.Length == 0) continue;

                            short[] pcm = FloatToPcm16(samples);
                            int sr = audio.SampleRate > 0 ? audio.SampleRate : tts.SampleRate;
                            channel.Writer.WriteAsync((pcm, sr), ct).AsTask().GetAwaiter().GetResult();
                        }
                        finally
                        {
                            audio.Dispose();
                        }
                    }
                }
                catch
                {
                    // Stop cleanly on synthesis error.
                }
                finally
                {
                    channel.Writer.TryComplete();
                }
            }, CancellationToken.None);

            while (channel.Reader.WaitToReadAsync(ct).AsTask().GetAwaiter().GetResult())
            {
                while (channel.Reader.TryRead(out var chunk))
                {
                    if (ct.IsCancellationRequested) break;
                    _player.EnqueuePcm16(chunk.Samples, chunk.SampleRate, ct);
                }
                if (ct.IsCancellationRequested) break;
            }

            try { producer.Wait(CancellationToken.None); } catch { }

            if (!ct.IsCancellationRequested)
            {
                _player.WaitUntilDrained(ct);
                if (!ct.IsCancellationRequested && generation == _speakGeneration)
                    SpeakCompleted?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }
        finally
        {
            if (gateAcquired)
                _pipelineGate.Release();
        }
    }

    private OfflineTts? EnsureModelLoaded(DiscoveredPiperVoice voice, CancellationToken ct)
    {
        lock (_sync)
        {
            if (_disposed || ct.IsCancellationRequested) return null;
            if (_loadedTts is not null && string.Equals(_loadedVoiceId, voice.Id, StringComparison.OrdinalIgnoreCase))
                return _loadedTts;
        }

        IsLoadingChanged?.Invoke(true);
        try
        {
            string? espeakDir;
            lock (_sync)
            {
                _espeakDataDir ??= PiperVoiceDiscovery.FindEspeakDataDir();
                espeakDir = _espeakDataDir;
            }

            if (string.IsNullOrEmpty(espeakDir))
            {
                LastError = "Missing espeak-ng-data folder.";
                return null;
            }

            PiperVoiceDiscovery.EnsureSherpaReady(voice);
            if (ct.IsCancellationRequested) return null;

            var config = new OfflineTtsConfig();
            config.Model.Vits.Model = voice.ModelPath;
            config.Model.Vits.Tokens = File.Exists(voice.TokensPath) ? voice.TokensPath : "";
            config.Model.Vits.DataDir = espeakDir ?? "";
            config.Model.Vits.NoiseScale = 0.667f;
            config.Model.Vits.NoiseScaleW = 0.8f;
            config.Model.Vits.LengthScale = 1.0f;
            config.Model.NumThreads = 2;
            config.Model.Provider = "cpu";
            config.MaxNumSentences = 1;

            var newTts = new OfflineTts(config);

            lock (_sync)
            {
                if (_disposed || ct.IsCancellationRequested)
                {
                    newTts.Dispose();
                    return null;
                }
                UnloadModelLocked();
                _loadedTts = newTts;
                _loadedVoiceId = voice.Id;
                LastError = null;
                return _loadedTts;
            }
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return null;
        }
        finally
        {
            IsLoadingChanged?.Invoke(false);
        }
    }

    private DiscoveredPiperVoice? FindVoiceLocked(string? voiceId)
    {
        if (_discovered.Count == 0) return null;
        if (!string.IsNullOrWhiteSpace(voiceId))
        {
            foreach (var v in _discovered)
            {
                if (string.Equals(v.Id, voiceId, StringComparison.OrdinalIgnoreCase))
                    return v;
            }
        }
        return _discovered[0];
    }

    private void CancelPlaybackLocked()
    {
        if (_playCts is null) return;
        try { _playCts.Cancel(); } catch { }
        try { _playCts.Dispose(); } catch { }
        _playCts = null;
        _player.Stop();
    }

    private void UnloadModelLocked()
    {
        try { _loadedTts?.Dispose(); } catch { }
        _loadedTts = null;
        _loadedVoiceId = null;
    }

    private static float MapRateToSpeed(int rate)
    {
        int r = Math.Clamp(rate, -10, 10);
        return r >= 0 ? 1.0f + r * 0.1f : 1.0f + r * 0.05f;
    }

    private static short[] FloatToPcm16(float[] samples)
    {
        var pcm = new short[samples.Length];
        for (int i = 0; i < samples.Length; i++)
        {
            float s = Math.Clamp(samples[i], -1.0f, 1.0f);
            pcm[i] = (short)(s * 32767f);
        }
        return pcm;
    }

    private static byte[] FloatToPcm16Bytes(float[] samples, float gain)
    {
        var bytes = new byte[samples.Length * 2];
        for (int i = 0; i < samples.Length; i++)
        {
            float s = Math.Clamp(samples[i] * gain, -1.0f, 1.0f);
            short val = (short)(s * 32767f);
            bytes[i * 2] = (byte)(val & 0xFF);
            bytes[i * 2 + 1] = (byte)((val >> 8) & 0xFF);
        }
        return bytes;
    }

    internal static void WriteWavHeader(Stream stream, int sampleRate, short channels, short bitsPerSample, long dataLength)
    {
        using var bw = new BinaryWriter(stream, System.Text.Encoding.ASCII, leaveOpen: true);
        int byteRate = sampleRate * channels * (bitsPerSample / 8);
        short blockAlign = (short)(channels * (bitsPerSample / 8));
        bw.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
        bw.Write((int)(36 + dataLength));
        bw.Write(System.Text.Encoding.ASCII.GetBytes("WAVE"));
        bw.Write(System.Text.Encoding.ASCII.GetBytes("fmt "));
        bw.Write(16);
        bw.Write((short)1); // PCM
        bw.Write(channels);
        bw.Write(sampleRate);
        bw.Write(byteRate);
        bw.Write(blockAlign);
        bw.Write(bitsPerSample);
        bw.Write(System.Text.Encoding.ASCII.GetBytes("data"));
        bw.Write((int)dataLength);
        bw.Flush();
    }

    private static List<string> SplitSentences(string text)
    {
        var result = new List<string>();
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c is '.' or '!' or '?' or ';' or '\n' or '…')
            {
                // Keep abbreviations / numbers together if followed immediately by non-whitespace.
                if (c == '.' && i + 1 < text.Length && !char.IsWhiteSpace(text[i + 1]))
                    continue;

                int len = i - start + 1;
                if (len > 0)
                {
                    string chunk = text.Substring(start, len).Trim();
                    if (chunk.Length > 0) result.Add(chunk);
                    start = i + 1;
                }
            }
        }
        if (start < text.Length)
        {
            string tail = text[start..].Trim();
            if (tail.Length > 0) result.Add(tail);
        }
        return result;
    }
}
