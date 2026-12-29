using LupasReader.Services.Ocr;
using LupasReader.Services.Translation;
using SkiaSharp;
using Xunit;

namespace LupasReader.Tests;

/// <summary>
/// Bloque 8B (Sección 4 — OCR y Traducción):
/// - AI-09: WindowsOcrService.RecognizeAsync cancela limpio sin filtrar SKBitmap.
/// - AI-20: WindowsOcrService.VTable rechaza puntero nulo y slot negativo.
/// - AI-12: OnnxTranslationService.UnloadCurrentModel limpia _unloadRequested.
/// - AI-21: OnnxOcrService.GetInventory cachea e invalida sin lock sobre E/S.
/// </summary>
public sealed class Block8BOcrTranslationTests
{
    [Fact]
    public async Task WindowsOcrService_RecognizeAsync_PreCancelledTokenThrowsCleanly()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var bmp = new SKBitmap(16, 16);
        bmp.Erase(SKColors.White);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var svc = new WindowsOcrService();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            svc.RecognizeAsync(bmp, "en", cts.Token));
    }

    [Fact]
    public void WindowsOcrService_VTable_RejectsNullComPointerAndNegativeSlot()
    {
        if (!OperatingSystem.IsWindows())
            return;

        Assert.Throws<InvalidOperationException>(() =>
            WindowsOcrService.ValidateVTableSlotForTest(IntPtr.Zero, 6));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            WindowsOcrService.ValidateVTableSlotForTest(new IntPtr(1), -1));
    }

    [Fact]
    public void OnnxTranslationService_UnloadCurrentModel_ClearsUnloadRequestedFlag()
    {
        using var svc = new OnnxTranslationService();
        svc.SetUnloadRequestedForTest();
        Assert.True(svc.IsUnloadRequestedForTest);

        svc.UnloadCurrentModel();
        Assert.False(svc.IsUnloadRequestedForTest);
    }

    [Fact]
    public async Task OnnxOcrService_GetInventory_CachesAndInvalidatesWithoutLock()
    {
        int calls = 0;
        using var svc = new OnnxOcrService(() =>
        {
            Interlocked.Increment(ref calls);
            return new OcrModelInventory(null, null, Array.Empty<DiscoveredOcrRecModel>(), 0);
        });

        var inv1 = svc.GetInventory();
        var inv2 = await svc.GetInventoryAsync();
        Assert.Same(inv1, inv2);
        Assert.Equal(1, calls);

        svc.RefreshModels();
        _ = await svc.GetInventoryAsync();
        Assert.Equal(2, calls);
    }
}
