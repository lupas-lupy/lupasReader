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
    private int _refCount;

    public int Width { get; }
    public int Height { get; }

    public SharedBitmap(SKBitmap bitmap, int initialRefCount = 1)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        ArgumentOutOfRangeException.ThrowIfLessThan(initialRefCount, 1);

        _bitmap = bitmap;
        _refCount = initialRefCount;
        Width = bitmap.Width;
        Height = bitmap.Height;
    }

    public SKBitmap? Bitmap => Volatile.Read(ref _refCount) > 0 ? Volatile.Read(ref _bitmap) : null;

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
        while (true)
        {
            int current = Volatile.Read(ref _refCount);
            if (current <= 0) return;

            int next = current - 1;
            if (Interlocked.CompareExchange(ref _refCount, next, current) == current)
            {
                if (next == 0)
                {
                    var bmp = Interlocked.Exchange(ref _bitmap, null);
                    bmp?.Dispose();
                }
                return;
            }
        }
    }
}
