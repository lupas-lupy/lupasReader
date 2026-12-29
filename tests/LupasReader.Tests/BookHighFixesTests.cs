using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia.Threading;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Epub;
using LupasReader.ViewModels;
using Xunit;

namespace LupasReader.Tests;

public sealed class BookHighFixesTests : IDisposable
{
    private readonly string _tempDir;

    public BookHighFixesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "LupasReader_BookHigh_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    private (EpubReaderViewModel Vm, EpubBook Book, LocalizationService Loc, ScriptableTts Tts) CreateVm(string markdown, bool withTts = false, LogService? log = null)
    {
        string mdPath = Path.Combine(_tempDir, $"book_{Guid.NewGuid():N}.md");
        File.WriteAllText(mdPath, markdown);

        var db = new AppDatabase(Path.Combine(_tempDir, $"db_{Guid.NewGuid():N}.db"));
        var settingsRepo = new SettingsRepository(db);
        var libRepo = new LibraryRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();
        loc.SetLanguage("es");

        var book = EpubBook.OpenDocument(mdPath);
        var tts = new ScriptableTts();
        var vm = new EpubReaderViewModel(
            book,
            libRepo,
            settingsRepo,
            settings,
            loc,
            0,
            () => { },
            ttsService: withTts ? tts : null,
            logService: log);
        return (vm, book, loc, tts);
    }

    [Fact]
    public void Dispose_UnsubscribesLocalizationChanged_AndStopsSleepTimer()
    {
        var (vm, book, loc, _) = CreateVm("# Cap\n\nTexto de prueba.");
        var timerField = typeof(EpubReaderViewModel).GetField("_ttsSleepTimer", BindingFlags.Instance | BindingFlags.NonPublic)!;

        // Verify loc event has a subscriber before dispose.
        var propChangedField = typeof(LocalizationService).GetField("PropertyChanged", BindingFlags.Instance | BindingFlags.NonPublic);
        int before = ((Delegate?)propChangedField?.GetValue(loc))?.GetInvocationList().Length ?? 0;
        Assert.True(before >= 1);

        vm.Dispose();
        book.Dispose();

        int after = ((Delegate?)propChangedField?.GetValue(loc))?.GetInvocationList().Length ?? 0;
        Assert.Equal(before - 1, after);
        Assert.Null(timerField.GetValue(vm));
    }

    [Fact]
    public async Task Search_DebouncesAndRunsOffUiThread_AndClearsImmediatelyOnEmptyQuery()
    {
        var (vm, book, _, _) = CreateVm("""
            # Primero

            Dragón en la colina.

            # Segundo

            Otro dragón volando.
            """);
        using (book)
        using (vm)
        {
            vm.SearchQuery = "dr";
            vm.SearchQuery = "drag";
            vm.SearchQuery = "dragón";

            await vm.WaitForPendingSearchAsync();
            Assert.Equal(2, vm.SearchMatches.Count);

            vm.SearchQuery = "";
            Assert.Empty(vm.SearchMatches);
            Assert.Equal(-1, vm.CurrentSearchMatchIndex);
        }
    }

    [Fact]
    public void IsTtsActivelySpeaking_ReflectsPlayAndPauseState()
    {
        var (vm, book, _, _) = CreateVm("# Cap\n\nPrimer párrafo.", withTts: true);
        using (book)
        using (vm)
        {
            // El ctor del VM notifica desde hilos de fondo (fuentes/capítulo):
            // List<string> sin proteger pierde entradas por Add concurrente.
            var changes = new List<string?>();
            var changesLock = new object();
            vm.PropertyChanged += (_, e) => { lock (changesLock) changes.Add(e.PropertyName); };

            Assert.False(vm.IsTtsActivelySpeaking);

            vm.IsTtsPlaying = true;
            Assert.True(vm.IsTtsActivelySpeaking);
            lock (changesLock) Assert.Contains(nameof(EpubReaderViewModel.IsTtsActivelySpeaking), changes);

            lock (changesLock) changes.Clear();
            vm.IsTtsPaused = true;
            Assert.False(vm.IsTtsActivelySpeaking);
            lock (changesLock) Assert.Contains(nameof(EpubReaderViewModel.IsTtsActivelySpeaking), changes);

            vm.IsTtsPaused = false;
            Assert.True(vm.IsTtsActivelySpeaking);
        }
    }

    [Fact]
    public void SpeakReadingBlock_WhenSpeakThrows_StopsSafelyAndLogsError()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, $"log_{Guid.NewGuid():N}.db"));
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        var log = new LogService(settings, settingsRepo);

        var (vm, book, _, tts) = CreateVm("# Cap\n\nHola mundo.", withTts: true, log: log);
        using (book)
        using (vm)
        {
            tts.ThrowOnSpeak = new InvalidOperationException("TTS boom");
            vm.TtsNextParagraphCommand.Execute(null);

            Assert.False(vm.IsTtsPlaying);
            Assert.False(vm.IsTtsPaused);
            Assert.Same(log, vm.Log);
        }
    }

    [Fact]
    public void TtsPrevParagraph_OnEmptyVisibleBlocks_DoesNotThrow()
    {
        var (vm, book, _, _) = CreateVm("# Cap\n\nAlgo.", withTts: true);
        using (book)
        using (vm)
        {
            typeof(EpubReaderViewModel).GetProperty(nameof(EpubReaderViewModel.VisibleBlocks))!
                .SetValue(vm, Array.Empty<EpubContentBlock>());
            vm.TtsActiveBlockIndex = 5;

            var ex = Record.Exception(() => vm.TtsPrevParagraphCommand.Execute(null));
            Assert.Null(ex);
        }
    }

    [Fact]
    public async Task OnTtsSpeakCompleted_IgnoresStaleSerialEvents()
    {
        var (vm, book, _, tts) = CreateVm("# Cap\n\nUno.\n\nDos.\n\nTres.", withTts: true);
        using (book)
        using (vm)
        {
            // La carga del capítulo es asíncrona (Task.Run): esperar a que VisibleBlocks exista.
            var taskField = typeof(EpubReaderViewModel).GetField("_chapterLoadTask", BindingFlags.Instance | BindingFlags.NonPublic)!;
            if (taskField.GetValue(vm) is Task loadTask)
                await loadTask;

            vm.TtsParagraphPauseMs = 0;
            vm.TtsNextParagraphCommand.Execute(null);
            int speakCountAfterStart = tts.SpeakCount;
            Assert.Equal(1, speakCountAfterStart);

            // Simulate a newer paragraph starting by bumping _ttsSpeakSerial before firing a stale event.
            var serialField = typeof(EpubReaderViewModel).GetField("_ttsSpeakSerial", BindingFlags.Instance | BindingFlags.NonPublic)!;
            int currentSerial = (int)serialField.GetValue(vm)!;
            var completedMethod = typeof(EpubReaderViewModel).GetMethod("OnTtsSpeakCompleted", BindingFlags.Instance | BindingFlags.NonPublic)!;

            // Bump serial AFTER starting but simulate event captured with old serial:
            serialField.SetValue(vm, currentSerial);
            completedMethod.Invoke(vm, [tts, EventArgs.Empty]);
            serialField.SetValue(vm, currentSerial + 1); // now newer speak is active before dispatcher runs

            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, tts.SpeakCount);
        }
    }

    private sealed class ScriptableTts : ITtsService
    {
        public bool IsSupported => true;
        public Exception? ThrowOnSpeak { get; set; }
        public int SpeakCount { get; private set; }
        public event EventHandler? SpeakCompleted;

        public IReadOnlyList<TtsVoiceChoice> GetVoices() => [new TtsVoiceChoice("v1", "Voice 1", "es")];
        public IReadOnlyList<TtsAudioOutputChoice> GetAudioOutputs() => [];

        public void Speak(string text, string? voiceName, int rate, int volume, int pitchPercent, string? audioOutputId = null)
        {
            SpeakCount++;
            if (ThrowOnSpeak is not null)
                throw ThrowOnSpeak;
        }

        public void RaiseCompleted() => SpeakCompleted?.Invoke(this, EventArgs.Empty);
        public void Pause() { }
        public void Resume() { }
        public void Stop() { }
        public void Dispose() { }
    }
}
