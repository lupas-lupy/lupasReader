using SkiaSharp;

namespace LupasReader.Models;

/// <summary>
/// Envoltorio con conteo de referencias atómico para SKBitmap.
/// Garantiza que el SKBitmap nativo no se libere mientras el hilo de composición
/// de Avalonia (ServerCompositor) lo esté renderizando.
/// </summary>
public sealed class SharedBitmap
{
    private SKBitmap? _bitmap;
    private int _refCount = 1;

    public int Width { get; }
    public int Height { get; }

    public SharedBitmap(SKBitmap bitmap)
    {
        _bitmap = bitmap;
        Width = bitmap.Width;
        Height = bitmap.Height;
    }

    public SKBitmap? Bitmap => Volatile.Read(ref _refCount) > 0 ? _bitmap : null;

    public bool TryAddRef()
    {
        while (true)
        {
            int current = Volatile.Read(ref _refCount);
            if (current <= 0) return false;
            if (Interlocked.CompareExchange(ref _refCount, current + 1, current) == current)
                return true;
        }
    }

    public void Release()
    {
        int next = Interlocked.Decrement(ref _refCount);
        if (next == 0)
        {
            var bmp = Interlocked.Exchange(ref _bitmap, null);
            bmp?.Dispose();
        }
    }
}
