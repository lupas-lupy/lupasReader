using LupasReader.Views;
using Xunit;

namespace LupasReader.Tests;

public sealed class LibraryViewLayoutTests
{
    [Fact]
    public void ComputeColumnsPerRow_DerivesExactColumnsFromViewportMarginAndCardSize()
    {
        // Viewport 1000, margen real 28 + 10 = 38 -> 962 disponibles / (178 + 18) = 4.9 -> 4
        Assert.Equal(4, LibraryView.ComputeColumnsPerRow(1000, 38, 178, 18));

        // Zoom 1.5x (cardWidth ~267): 962 / (267 + 18) = 3.37 -> 3
        Assert.Equal(3, LibraryView.ComputeColumnsPerRow(1000, 38, 267, 18));

        // Zoom 0.75x (cardWidth ~134): 962 / (134 + 18) = 6.32 -> 6
        Assert.Equal(6, LibraryView.ComputeColumnsPerRow(1000, 38, 134, 18));

        // Viewport estrecho o medidas no positivas devuelven al menos 1
        Assert.Equal(1, LibraryView.ComputeColumnsPerRow(150, 38, 178, 18));
        Assert.Equal(1, LibraryView.ComputeColumnsPerRow(0, 38, 178, 18));
        Assert.Equal(1, LibraryView.ComputeColumnsPerRow(1000, 38, 0, 0));
    }

    [Fact]
    public void ComputeEstimatedRowHeight_PrefersExtentOverRealizedAndFallback()
    {
        // Con Extent medido y rowCount > 0, usa la altura media real de VirtualizingStackPanel
        double fromExtent = LibraryView.ComputeEstimatedRowHeight(
            extentHeight: 3540,
            verticalMargin: 40,
            rowCount: 10,
            realizedRowHeight: 320,
            fallbackRowHeight: 238);
        Assert.Equal(350, fromExtent);

        // Sin Extent útil, usa la altura de una fila ya realizada
        double fromRealized = LibraryView.ComputeEstimatedRowHeight(
            extentHeight: 0,
            verticalMargin: 40,
            rowCount: 10,
            realizedRowHeight: 332,
            fallbackRowHeight: 238);
        Assert.Equal(332, fromRealized);

        // Sin Extent ni fila realizada, usa fallback (mínimo 1.0)
        double fromFallback = LibraryView.ComputeEstimatedRowHeight(
            extentHeight: 0,
            verticalMargin: 40,
            rowCount: 0,
            realizedRowHeight: 0,
            fallbackRowHeight: 238);
        Assert.Equal(238, fromFallback);

        Assert.Equal(1.0, LibraryView.ComputeEstimatedRowHeight(0, 0, 0, 0, 0));
    }
}
