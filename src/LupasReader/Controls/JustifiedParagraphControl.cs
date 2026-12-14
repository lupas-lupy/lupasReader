using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Utilities;
using LupasReader.Services.Epub;

namespace LupasReader.Controls;

/// <summary>
/// Renderiza un párrafo EPUB justificado exactamente al ancho de columna indicado,
/// manteniendo la última línea alineada a la izquierda y soportando selección de texto.
/// </summary>
public sealed class JustifiedParagraphControl : Control
{
    private static readonly IBrush SelectionBrush = new SolidColorBrush(Color.FromArgb(115, 124, 92, 191));

    private readonly IReadOnlyList<EpubInlineSpan> _inlines;
    private readonly FontFamily _fontFamily;
    private readonly double _fontSize;
    private readonly double _lineHeight;
    private readonly FontWeight _baseWeight;
    private readonly IBrush _foreground;
    private readonly double _targetWidth;
    private readonly string? _prefix;
    private readonly bool _justifyLastLine;

    private TextLayout? _layout;
    private double _layoutWidth = -1;
    private string _fullText = "";
    private readonly List<ValueSpan<TextRunProperties>> _overrides = [];
    private readonly List<List<(TextLayout Layout, double X, int StartChar, int Length)>?> _justifiedLines = [];

    private int _selAnchor = -1;
    private int _selStart;
    private int _selEnd;
    private bool _isSelecting;
    private IReadOnlyList<(int Start, int End, IBrush Brush)>? _highlights;

    public bool HasSelection => _selEnd > _selStart && _selEnd <= _fullText.Length;
    public int SelectionStart => _selStart;
    public int SelectionEnd => _selEnd;
    public string SelectedText => HasSelection ? _fullText[_selStart.._selEnd] : "";

    public Rect? GetSelectionBounds()
    {
        if (!HasSelection) return null;
        double w = Bounds.Width > 0 ? Bounds.Width : _targetWidth;
        var layout = EnsureLayout(w);
        var lines = layout.TextLines;
        if (lines is null || lines.Count == 0) return null;

        double y = 0;
        double minY = double.MaxValue;
        double maxY = double.MinValue;
        double minX = double.MaxValue;
        double maxX = double.MinValue;
        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            int lineStart = line.FirstTextSourceIndex;
            int lineEnd = lineStart + line.Length;
            if (_selEnd > lineStart && _selStart < lineEnd)
            {
                minY = Math.Min(minY, y);
                maxY = Math.Max(maxY, y + line.Height);

                int selLineStart = Math.Max(_selStart, lineStart);
                int selLineEnd = Math.Min(_selEnd, lineEnd);
                var cachedWords = i < _justifiedLines.Count ? _justifiedLines[i] : null;
                if (cachedWords is { Count: > 0 })
                {
                    foreach (var (wl, wx, wStart, wLen) in cachedWords)
                    {
                        int wEnd = wStart + wLen;
                        if (selLineEnd <= wStart || selLineStart >= wEnd) continue;
                        int localStart = Math.Max(0, selLineStart - wStart);
                        int localEnd = Math.Min(wLen, selLineEnd - wStart);
                        double x1 = wx + wl.HitTestTextPosition(localStart).X;
                        double x2 = wx + wl.HitTestTextPosition(localEnd).X;
                        minX = Math.Min(minX, Math.Min(x1, x2));
                        maxX = Math.Max(maxX, Math.Max(x1, x2));
                    }
                }
                else
                {
                    double x1 = layout.HitTestTextPosition(selLineStart).X;
                    double x2 = layout.HitTestTextPosition(selLineEnd).X;
                    minX = Math.Min(minX, Math.Min(x1, x2));
                    maxX = Math.Max(maxX, Math.Max(x1, x2));
                }
            }
            y += line.Height;
        }

        if (maxY <= minY) return null;
        if (maxX <= minX) { minX = 0; maxX = w; }
        return new Rect(minX, minY, Math.Max(1, maxX - minX), maxY - minY);
    }

    public event Action? SelectionStarted;
    public event Action? SelectionCompleted;

    public void SetHighlights(IReadOnlyList<(int Start, int End, IBrush Brush)>? highlights)
    {
        _highlights = highlights;
        InvalidateVisual();
    }

    public JustifiedParagraphControl(
        IReadOnlyList<EpubInlineSpan> inlines,
        FontFamily fontFamily,
        double fontSize,
        double lineHeight,
        FontWeight baseWeight,
        IBrush foreground,
        double targetWidth,
        Thickness margin,
        string? prefix = null,
        bool justifyLastLine = false)
    {
        _inlines = inlines;
        _fontFamily = fontFamily;
        _fontSize = fontSize;
        _lineHeight = lineHeight;
        _baseWeight = baseWeight;
        _foreground = foreground;
        _targetWidth = Math.Max(100, targetWidth);
        _prefix = prefix;
        _justifyLastLine = justifyLastLine;

        Width = _targetWidth;
        Margin = margin;
        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
        Cursor = new Cursor(StandardCursorType.Ibeam);
        Focusable = true;
    }

    public void ClearSelection()
    {
        if (_selStart == 0 && _selEnd == 0 && _selAnchor == -1) return;
        _selAnchor = -1;
        _selStart = 0;
        _selEnd = 0;
        InvalidateVisual();
    }

    public void SetSelection(int a, int b)
    {
        int s = Math.Clamp(Math.Min(a, b), 0, _fullText.Length);
        int e = Math.Clamp(Math.Max(a, b), 0, _fullText.Length);
        if (s == _selStart && e == _selEnd) return;
        _selStart = s;
        _selEnd = e;
        InvalidateVisual();
    }

    private TextLayout EnsureLayout(double width)
    {
        double w = Math.Max(100, width);
        if (_layout is not null && Math.Abs(_layoutWidth - w) < 0.1)
            return _layout;

        DisposeCachedLayouts();

        var sb = new StringBuilder();
        _overrides.Clear();

        if (!string.IsNullOrEmpty(_prefix))
            sb.Append(_prefix);

        foreach (var span in _inlines)
        {
            int start = sb.Length;
            sb.Append(span.Text);
            if (span.Bold || span.Italic || span.Code || span.Underline)
            {
                var tf = new Typeface(
                    span.Code ? new FontFamily("Cascadia Code, Consolas, Courier New, monospace") : _fontFamily,
                    span.Italic ? FontStyle.Italic : FontStyle.Normal,
                    span.Bold ? FontWeight.Bold : _baseWeight);
                var props = new GenericTextRunProperties(
                    tf,
                    _fontSize,
                    span.Underline ? TextDecorations.Underline : null,
                    _foreground);
                _overrides.Add(new ValueSpan<TextRunProperties>(start, span.Text.Length, props));
            }
        }

        _fullText = sb.ToString();
        _layoutWidth = w;
        _layout = new TextLayout(
            _fullText,
            new Typeface(_fontFamily, FontStyle.Normal, _baseWeight),
            _fontSize,
            _foreground,
            TextAlignment.Left,
            TextWrapping.Wrap,
            maxWidth: w,
            lineHeight: _lineHeight,
            textStyleOverrides: _overrides);

        BuildJustifiedLineCache(_layout, w);
        return _layout;
    }

    private void BuildJustifiedLineCache(TextLayout layout, double width)
    {
        var lines = layout.TextLines;
        if (lines is null || lines.Count == 0) return;

        var defaultTypeface = new Typeface(_fontFamily, FontStyle.Normal, _baseWeight);

        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            bool isLast = i == lines.Count - 1;
            bool endsWithBreak = line.NewLineLength > 0;

            if ((isLast && !_justifyLastLine) || endsWithBreak || line.Length <= 0)
            {
                _justifiedLines.Add(null);
                continue;
            }

            int lineStart = line.FirstTextSourceIndex;
            int lineEnd = Math.Min(_fullText.Length, lineStart + line.Length);
            while (lineEnd > lineStart && char.IsWhiteSpace(_fullText[lineEnd - 1]))
                lineEnd--;

            var wordBounds = new List<(int Start, int Length)>();
            int pos = lineStart;
            while (pos < lineEnd)
            {
                while (pos < lineEnd && char.IsWhiteSpace(_fullText[pos]))
                    pos++;
                if (pos >= lineEnd) break;
                int wStart = pos;
                while (pos < lineEnd && !char.IsWhiteSpace(_fullText[pos]))
                    pos++;
                wordBounds.Add((wStart, pos - wStart));
            }

            if (wordBounds.Count < 2)
            {
                _justifiedLines.Add(null);
                continue;
            }

            var wordLayouts = new List<TextLayout>(wordBounds.Count);
            double totalWordsWidth = 0;

            foreach (var (wStart, wLen) in wordBounds)
            {
                var wordText = _fullText.Substring(wStart, wLen);
                var wordOverrides = ExtractSliceOverrides(wStart, wLen);
                var wl = new TextLayout(
                    wordText,
                    defaultTypeface,
                    _fontSize,
                    _foreground,
                    TextAlignment.Left,
                    TextWrapping.NoWrap,
                    lineHeight: _lineHeight,
                    textStyleOverrides: wordOverrides);
                wordLayouts.Add(wl);
                totalWordsWidth += wl.WidthIncludingTrailingWhitespace;
            }

            double gap = (width - totalWordsWidth) / (wordLayouts.Count - 1);
            if (gap <= 0 || gap > width * 0.4)
            {
                foreach (var wl in wordLayouts) wl.Dispose();
                _justifiedLines.Add(null);
                continue;
            }

            var positioned = new List<(TextLayout Layout, double X, int StartChar, int Length)>(wordLayouts.Count);
            double x = 0;
            for (int wIdx = 0; wIdx < wordLayouts.Count; wIdx++)
            {
                var wl = wordLayouts[wIdx];
                var (wStart, wLen) = wordBounds[wIdx];
                positioned.Add((wl, x, wStart, wLen));
                x += wl.WidthIncludingTrailingWhitespace + gap;
            }

            _justifiedLines.Add(positioned);
        }
    }

    private List<ValueSpan<TextRunProperties>>? ExtractSliceOverrides(int sliceStart, int sliceLength)
    {
        if (_overrides.Count == 0) return null;
        int sliceEnd = sliceStart + sliceLength;
        List<ValueSpan<TextRunProperties>>? result = null;

        foreach (var ov in _overrides)
        {
            int ovStart = ov.Start;
            int ovEnd = ov.Start + ov.Length;
            int interStart = Math.Max(sliceStart, ovStart);
            int interEnd = Math.Min(sliceEnd, ovEnd);
            if (interEnd > interStart)
            {
                result ??= [];
                result.Add(new ValueSpan<TextRunProperties>(interStart - sliceStart, interEnd - interStart, ov.Value));
            }
        }

        return result;
    }

    private int HitTestCharIndex(Point p)
    {
        double w = Bounds.Width > 0 ? Bounds.Width : _targetWidth;
        var layout = EnsureLayout(w);
        var lines = layout.TextLines;
        if (lines is null || lines.Count == 0) return 0;

        int lineIdx = 0;
        double y = 0;
        for (int i = 0; i < lines.Count; i++)
        {
            double h = lines[i].Height;
            if (p.Y < y + h || i == lines.Count - 1)
            {
                lineIdx = i;
                break;
            }
            y += h;
        }

        var line = lines[lineIdx];
        var cachedWords = lineIdx < _justifiedLines.Count ? _justifiedLines[lineIdx] : null;
        if (cachedWords is { Count: > 0 })
        {
            for (int i = 0; i < cachedWords.Count; i++)
            {
                var (wl, wx, startChar, len) = cachedWords[i];
                double wordRight = wx + wl.WidthIncludingTrailingWhitespace;
                if (p.X <= wordRight || i == cachedWords.Count - 1)
                {
                    var hit = wl.HitTestPoint(new Point(Math.Max(0, p.X - wx), _fontSize * 0.5));
                    return Math.Clamp(startChar + hit.TextPosition, 0, _fullText.Length);
                }
                if (i + 1 < cachedWords.Count && p.X < cachedWords[i + 1].X)
                {
                    // Between words -> snap to end of current word or start of next
                    double mid = (wordRight + cachedWords[i + 1].X) * 0.5;
                    return p.X < mid ? startChar + len : cachedWords[i + 1].StartChar;
                }
            }
        }

        var fallbackHit = layout.HitTestPoint(new Point(Math.Clamp(p.X, 0, w), Math.Clamp(p.Y, 0, layout.Height)));
        return Math.Clamp(fallbackHit.TextPosition, 0, _fullText.Length);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;

        SelectionStarted?.Invoke();
        Focus();
        _selAnchor = HitTestCharIndex(e.GetPosition(this));
        SetSelection(_selAnchor, _selAnchor);
        _isSelecting = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_isSelecting || _selAnchor < 0) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _isSelecting = false;
            return;
        }

        int current = HitTestCharIndex(e.GetPosition(this));
        SetSelection(_selAnchor, current);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_isSelecting)
        {
            int current = HitTestCharIndex(e.GetPosition(this));
            SetSelection(_selAnchor, current);
            _isSelecting = false;
            SelectionCompleted?.Invoke();
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double w = !double.IsNaN(Width) ? Width : availableSize.Width;
        if (double.IsInfinity(w) || w <= 0) w = _targetWidth;
        var layout = EnsureLayout(w);
        return new Size(w, layout.Height);
    }

    public override void Render(DrawingContext context)
    {
        double w = Bounds.Width > 0 ? Bounds.Width : _targetWidth;
        var layout = EnsureLayout(w);

        // Transparent fill so hit-testing works across the entire paragraph bounds
        context.FillRectangle(Brushes.Transparent, new Rect(0, 0, w, layout.Height));

        var lines = layout.TextLines;
        if (lines is null || lines.Count == 0) return;

        double y = 0;
        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            int lineStart = line.FirstTextSourceIndex;
            int lineEnd = lineStart + line.Length;
            var cachedWords = i < _justifiedLines.Count ? _justifiedLines[i] : null;

            if (_highlights is { Count: > 0 })
            {
                foreach (var (hStart, hEnd, hBrush) in _highlights)
                    DrawCharRangeHighlight(context, layout, line, lineStart, lineEnd, cachedWords, y, hStart, hEnd, hBrush);
            }

            if (HasSelection && _selEnd > lineStart && _selStart < lineEnd)
                DrawCharRangeHighlight(context, layout, line, lineStart, lineEnd, cachedWords, y, _selStart, _selEnd, SelectionBrush);

            if (cachedWords is not null)
            {
                foreach (var (wl, x, _, _) in cachedWords)
                    wl.Draw(context, new Point(x, y));
            }
            else
            {
                line.Draw(context, new Point(0, y));
            }

            y += line.Height;
        }
    }

    private static void DrawCharRangeHighlight(
        DrawingContext context,
        TextLayout layout,
        TextLine line,
        int lineStart,
        int lineEnd,
        List<(TextLayout Layout, double X, int StartChar, int Length)>? cachedWords,
        double y,
        int rangeStart,
        int rangeEnd,
        IBrush brush)
    {
        if (rangeEnd <= lineStart || rangeStart >= lineEnd) return;
        int selLineStart = Math.Max(rangeStart, lineStart);
        int selLineEnd = Math.Min(rangeEnd, lineEnd);

        if (cachedWords is { Count: > 0 })
        {
            double? rectLeft = null;
            double rectRight = 0;
            foreach (var (wl, wx, wStart, wLen) in cachedWords)
            {
                int wEnd = wStart + wLen;
                if (selLineEnd <= wStart || selLineStart >= wEnd) continue;
                int localStart = Math.Max(0, selLineStart - wStart);
                int localEnd = Math.Min(wLen, selLineEnd - wStart);
                var x1 = wx + wl.HitTestTextPosition(localStart).X;
                var x2 = wx + wl.HitTestTextPosition(localEnd).X;
                rectLeft = rectLeft.HasValue ? Math.Min(rectLeft.Value, x1) : x1;
                rectRight = Math.Max(rectRight, x2);
            }
            if (rectLeft.HasValue && rectRight > rectLeft.Value)
                context.FillRectangle(brush, new Rect(rectLeft.Value, y, rectRight - rectLeft.Value, line.Height));
        }
        else
        {
            double x1 = layout.HitTestTextPosition(selLineStart).X;
            double x2 = layout.HitTestTextPosition(selLineEnd).X;
            if (x2 > x1)
                context.FillRectangle(brush, new Rect(x1, y, x2 - x1, line.Height));
        }
    }

    private void DisposeCachedLayouts()
    {
        foreach (var lineList in _justifiedLines)
        {
            if (lineList is null) continue;
            foreach (var (wl, _, _, _) in lineList)
                wl.Dispose();
        }
        _justifiedLines.Clear();
        _layout?.Dispose();
        _layout = null;
        _layoutWidth = -1;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        DisposeCachedLayouts();
    }
}
