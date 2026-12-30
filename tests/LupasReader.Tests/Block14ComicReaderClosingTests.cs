using System.IO;
using Avalonia;
using Avalonia.Rendering.SceneGraph;
using LupasReader.Controls;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.ViewModels;
using LupasReader.Views;
using SkiaSharp;
using Xunit;

namespace LupasReader.Tests;

/// <summary>
/// Bloque 14 — Cierre de Sección 6 (Lector de cómics):
/// COM-15, COM-16, COM-19, COM-20, COM-21, COM-22, COM-23.
/// </summary>
public sealed class Block14ComicReaderClosingTests
{
    // ── COM-15: Floating panel transform clamping ──

    [Fact]
    public void ReaderView_ClampPanelTransform_KeepsPanelVisibleOnAllEdges()
    {
        var host = new Rect(0, 0, 1000, 700);
        var panel = new Rect(300, 200, 400, 300);

        var (rightX, bottomY) = ReaderView.ClampPanelTransform(host, panel, 5000, 5000);
        Assert.Equal(1000 - 60 - 300, rightX);
        Assert.Equal(700 - 40 - 200, bottomY);

        var (leftX, topY) = ReaderView.ClampPanelTransform(host, panel, -5000, -5000);
        Assert.Equal(60 - (300 + 400), leftX);
        Assert.Equal(-200, topY);
    }

    // ── COM-16: ViewModels unsubscribe from LocalizationService on Dispose ──

    [Fact]
    public void ExportDialogViewModel_Dispose_UnsubscribesFromLocalization()
    {
        string dbPath = Path.Combine(Path.GetTempPath(), $"LupasReader_Block14_{Guid.NewGuid():N}.db");
        try
        {
            var db = new LupasReader.Data.AppDatabase(dbPath);
            var settingsRepo = new LupasReader.Data.SettingsRepository(db);
            var loc = new LocalizationService();
            var settings = new AppSettings();
            var img = new ImageProcessingService();
            var vm = new ExportDialogViewModel(
                new CbzExportService(img),
                new EpubExportService(img),
                new PdfExportService(img),
                settingsRepo,
                loc,
                settings);

            int notifications = 0;
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(ExportDialogViewModel.ScaleLabel))
                    notifications++;
            };

            loc.SetLanguage("en");
            Assert.True(notifications > 0);

            notifications = 0;
            vm.Dispose();
            loc.SetLanguage("es");
            Assert.Equal(0, notifications);
        }
        finally
        {
            try { if (File.Exists(dbPath)) File.Delete(dbPath); } catch { }
        }
    }

    // ── COM-20: ComicDrawOperation implements value equality ──

    [Fact]
    public void ComicDrawOperation_Equals_ComparesByValue()
    {
        using var bmp1 = new SKBitmap(8, 8);
        using var bmp2 = new SKBitmap(8, 8);
        var shared1 = new SharedBitmap(bmp1, initialRefCount: 1);
        var shared2 = new SharedBitmap(bmp2, initialRefCount: 1);

        try
        {
            using var opA = ComicCanvasControl.CreateDrawOperationForTest(shared1, null);
            using var opB = ComicCanvasControl.CreateDrawOperationForTest(shared1, null);
            using var opC = ComicCanvasControl.CreateDrawOperationForTest(shared2, null);

            var drawA = Assert.IsAssignableFrom<ICustomDrawOperation>(opA);
            var drawB = Assert.IsAssignableFrom<ICustomDrawOperation>(opB);
            var drawC = Assert.IsAssignableFrom<ICustomDrawOperation>(opC);

            Assert.True(drawA.Equals(drawB));
            Assert.False(drawA.Equals(drawC));
            Assert.False(drawA.Equals(null));
        }
        finally
        {
            shared1.Release();
            shared2.Release();
        }
    }

    // ── COM-22: SharedBitmap.TryAcquireLease provides safe scoped refcount ──

    [Fact]
    public void SharedBitmap_TryAcquireLease_KeepsBitmapAliveUntilDisposed()
    {
        var bmp = new SKBitmap(8, 8);
        var shared = new SharedBitmap(bmp, initialRefCount: 1);

        var lease = shared.TryAcquireLease();
        Assert.NotNull(lease);

        // Dropping original owner ref must NOT dispose while lease is held.
        shared.Release();
        Assert.NotNull(lease!.Value.Bitmap);

        // Releasing lease disposes underlying bitmap; subsequent acquires return null.
        lease.Value.Dispose();
        Assert.Null(shared.Bitmap);
        Assert.Null(shared.TryAcquireLease());
    }

    // ── COM-23: ComicEffectsPanel uses effects.savePreset instead of epub.saveNote ──

    [Fact]
    public void ComicEffectsPanel_UsesEffectsSavePresetLocaleKey()
    {
        string axamlPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "LupasReader", "Views", "ComicEffectsPanel.axaml"));
        string content = File.ReadAllText(axamlPath);

        Assert.Contains("Loc[effects.savePreset]", content, StringComparison.Ordinal);
        Assert.DoesNotContain("Loc[epub.saveNote]", content, StringComparison.Ordinal);
    }
}
