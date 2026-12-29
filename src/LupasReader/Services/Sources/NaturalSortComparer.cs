using System.Globalization;

namespace LupasReader.Services.Sources;

/// <summary>
/// Comparador natural (equivale a localeCompare con numeric: true, sensitivity: 'base').
/// </summary>
public sealed class NaturalSortComparer : IComparer<string>
{
    public static readonly NaturalSortComparer Instance = new();

    public int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y)) return 0;
        if (x is null) return -1;
        if (y is null) return 1;

        int ix = 0, iy = 0;
        int lx = x.Length, ly = y.Length;

        while (ix < lx && iy < ly)
        {
            bool dx = CharUnicodeInfo.GetDecimalDigitValue(x[ix]) >= 0;
            bool dy = CharUnicodeInfo.GetDecimalDigitValue(y[iy]) >= 0;

            if (dx && dy)
            {
                // Saltar ceros iniciales pero recordar longitud para desempate
                int sx = ix, sy = iy;
                while (ix < lx && CharUnicodeInfo.GetDecimalDigitValue(x[ix]) == 0) ix++;
                while (iy < ly && CharUnicodeInfo.GetDecimalDigitValue(y[iy]) == 0) iy++;

                int nxStart = ix, nyStart = iy;
                while (ix < lx && CharUnicodeInfo.GetDecimalDigitValue(x[ix]) >= 0) ix++;
                while (iy < ly && CharUnicodeInfo.GetDecimalDigitValue(y[iy]) >= 0) iy++;

                int nxLen = ix - nxStart;
                int nyLen = iy - nyStart;

                if (nxLen != nyLen)
                    return nxLen.CompareTo(nyLen);

                for (int k = 0; k < nxLen; k++)
                {
                    int c = CharUnicodeInfo.GetDecimalDigitValue(x[nxStart + k])
                        .CompareTo(CharUnicodeInfo.GetDecimalDigitValue(y[nyStart + k]));
                    if (c != 0) return c;
                }

                // Desempate por cantidad de ceros a la izquierda
                int zerosX = nxStart - sx;
                int zerosY = nyStart - sy;
                if (zerosX != zerosY)
                    return zerosX.CompareTo(zerosY);
            }
            else
            {
                char cx = char.ToUpperInvariant(x[ix]);
                char cy = char.ToUpperInvariant(y[iy]);
                int rx = GetCharRank(cx);
                int ry = GetCharRank(cy);
                if (rx != ry)
                    return rx.CompareTo(ry);
                if (cx != cy)
                    return cx.CompareTo(cy);
                ix++;
                iy++;
            }
        }

        return (lx - ix).CompareTo(ly - iy);
    }

    private static int GetCharRank(char c) =>
        !char.IsLetterOrDigit(c) ? 0 : (char.IsDigit(c) ? 1 : 2);
}
