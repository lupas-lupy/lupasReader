using LupasReader.Services;
using LupasReader.Services.Epub;
using LupasReader.ViewModels;
using Xunit;

namespace LupasReader.Tests;

/// <summary>
/// PERF-10: la detección de FFmpeg del diálogo de exportación de audio se
/// resuelve en background; el constructor no bloquea la UI con la extracción
/// embebida y la elección de formato del usuario nunca se pisa.
/// </summary>
public sealed class AudioExportFfmpegPerfTests : IDisposable
{
    private readonly string _tempDir;

    public AudioExportFfmpegPerfTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"LupasReader_AudioFfmpeg_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Ignorar errores de limpieza.
        }
    }

    private AudioExportDialogViewModel CreateVm()
    {
        string mdPath = Path.Combine(_tempDir, "book.md");
        File.WriteAllText(mdPath, "# Ch 1\n\nHello world.");
        var book = MarkdownBookParser.Open(mdPath);
        return new AudioExportDialogViewModel(
            book,
            new NullTtsService(),
            new LocalizationService(),
            isWholeBook: false,
            currentChapterIndex: 0,
            voiceId: null,
            voiceDisplayName: "Default",
            rate: 0,
            volume: 100,
            pitch: 0,
            paragraphPauseMs: 400);
    }

    private static async Task WaitUntilResolvedAsync(AudioExportDialogViewModel vm)
    {
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (!vm.IsFfmpegCheckCompleted && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs(); // ejecuta el Post de aplicación
        }
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    [Fact]
    public async Task Constructor_ResolvesFfmpegAvailabilityOffUiThread()
    {
        var vm = CreateVm();
        await WaitUntilResolvedAsync(vm);

        Assert.True(vm.IsFfmpegCheckCompleted); // la detección asíncrona termina
        Assert.Equal(vm.IsFfmpegAvailable ? 0 : 2, vm.FormatIndex);
    }

    [Fact]
    public async Task UserFormatChoice_IsNotOverwrittenByAsyncResolution()
    {
        var vm = CreateVm();
        vm.FormatIndex = 1; // M4B: elección del usuario antes de que termine la detección

        await WaitUntilResolvedAsync(vm);

        Assert.Equal(1, vm.FormatIndex);
    }
}