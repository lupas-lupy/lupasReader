using System;
using LupasReader.Controls;
using SkiaSharp;
using Xunit;

namespace LupasReader.Tests;

public sealed class ComicAndBookCriticalFixesTests
{
    [Fact]
    public void FilteredPaintScope_WithSharpness_DisposesImageFilterAndColorFiltersIdempotently()
    {
        var scope = ComicCanvasControl.CreateFilteredPaintScope(
            previewOriginal: false,
            brightness: 10,
            contrast: 15,
            sharp: 5,
            gamma: 120,
            blackLevel: 0,
            exposure: 0,
            tempOriginal: 6500,
            tempIntended: 6500,
            saturation: 10,
            grayscaleClean: false,
            warmPaper: false,
            invertColors: false);

        SKImageFilter? imageFilter = scope.OwnedImageFilter;
        Assert.NotNull(imageFilter);
        Assert.NotEqual(IntPtr.Zero, imageFilter.Handle);
        Assert.Same(imageFilter, scope.Paint.ImageFilter);
        Assert.NotEmpty(scope.OwnedColorFilters);

        SKColorFilter firstColorFilter = scope.OwnedColorFilters[0];
        Assert.NotEqual(IntPtr.Zero, firstColorFilter.Handle);

        scope.Dispose();

        Assert.True(scope.IsDisposed);
        Assert.Null(scope.OwnedImageFilter);
        Assert.Empty(scope.OwnedColorFilters);
        Assert.Equal(IntPtr.Zero, imageFilter.Handle);
        Assert.Equal(IntPtr.Zero, firstColorFilter.Handle);
        Assert.Equal(IntPtr.Zero, scope.Paint.Handle);

        // Second Dispose must be a safe no-op.
        scope.Dispose();
        Assert.True(scope.IsDisposed);
    }

    [Fact]
    public void FilteredPaintScope_PreviewOriginal_CreatesNoFilters()
    {
        using var scope = ComicCanvasControl.CreateFilteredPaintScope(
            previewOriginal: true,
            brightness: 50,
            contrast: 50,
            sharp: 8,
            gamma: 150,
            blackLevel: 20,
            exposure: 20,
            tempOriginal: 5000,
            tempIntended: 7000,
            saturation: 40,
            grayscaleClean: true,
            warmPaper: true,
            invertColors: true);

        Assert.Null(scope.OwnedImageFilter);
        Assert.Null(scope.Paint.ImageFilter);
        Assert.Null(scope.Paint.ColorFilter);
        Assert.Empty(scope.OwnedColorFilters);
    }
}
