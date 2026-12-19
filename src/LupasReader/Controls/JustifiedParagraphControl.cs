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
/// Renderiza un párrafo EPUB con soporte de justificación, alineación izquierda/centrada/derecha,
/// sangría de primera línea, separación silábica visual (sin alterar el texto copiable),
/// estilos CSS en línea y selección/resaltado de texto.
/// </summary>
public sealed class JustifiedParagraphControl : Control
{
    private static readonly IBrush SelectionBrush = new SolidColorBrush(Color.FromArgb(115, 124, 92, 191));

    private sealed class ComposedFragment : IDisposable
    {
        public TextLayout Layout { get; }
        public double X { get; set; }
        public double Width { get; }
        public int StartChar { get; }
        public int Length { get; }
        public bool IsWhitespace { get; }
        public TextLayout? HyphenLayout { get; }
        public double HyphenWidth { get; }

        public ComposedFragment(
            TextLayout layout,
            double width,
            int startChar,
            int length,
            bool isWhitespace,
            TextLayout? hyphenLayout = null,
            double hyphenWidth = 0)
        {
            Layout = layout;
            Width = width;
            StartChar = startChar;
            Length = length;
            IsWhitespace = isWhitespace;
            HyphenLayout = hyphenLayout;
            HyphenWidth = hyphenWidth;
        }

        public void Dispose()
        {
            Layout.Dispose();
            HyphenLayout?.Dispose();
        }
    }

    private sealed class ComposedLine
    {
        public List<ComposedFragment> Fragments { get; } = [];
        public double Y { get; set; }
        public double Height { get; set; }
        public int StartChar { get; set; }
        public int EndChar { get; set; }
        public bool EndsWithHardBreak { get; set; }
        public double BaseOffsetX { get; set; }
        public double AvailableWidth { get; set; }
    }

    private readonly IReadOnlyList<EpubInlineSpan> _inlines;
    private readonly FontFamily _fontFamily;
    private readonly double _fontSize;
    private readonly double _lineHeight;
    private readonly FontWeight _baseWeight;
    private readonly IBrush _foreground;
    private readonly double _targetWidth;
    private readonly string? _prefix;
    private readonly bool _justifyLastLine;
    private readonly TextAlignment _alignment;
    private readonly double _firstLineIndent;
    private readonly EpubHyphenator? _hyphenator;
    private readonly bool _applyInlineColors;
    private readonly Color? _pageBgColor;

    private double _layoutWidth = -1;
    private double _totalHeight;
    private string _fullText = "";
    private readonly List<ValueSpan<TextRunProperties>> _overrides = [];
    private readonly List<(int Start, int End, IBrush Brush)> _inlineBgSpans = [];
    private readonly List<(int Start, int End, string Href, bool IsFootnoteRef)> _linkSpans = [];
    private readonly List<(int Start, int End)> _superscriptSpans = [];
    private readonly List<ComposedLine> _composedLines = [];
    private TextLayout? _hyphenMeasureLayout;

    private int _selAnchor = -1;
    private int _selStart;
    private int _selEnd;
    private bool _isSelecting;
    private Point _pressPoint;
    private string? _lastHoverUrl;
    private IReadOnlyList<(int Start, int End, IBrush Brush)>? _highlights;

    public bool HasSelection => _selEnd > _selStart && _selEnd <= _fullText.Length;
    public int SelectionStart => _selStart;
    public int SelectionEnd => _selEnd;
    public string SelectedText => HasSelection ? _fullText[_selStart.._selEnd] : "";

    public Rect? GetSelectionBounds()
    {
        if (!HasSelection) return null;
        double w = Bounds.Width > 0 ? Bounds.Width : _targetWidth;
        EnsureComposed(w);
        if (_composedLines.Count == 0) return null;

        double minY = double.MaxValue;
        double maxY = double.MinValue;
        double minX = double.MaxValue;
        double maxX = double.MinValue;

        foreach (var line in _composedLines)
        {
            if (_selEnd <= line.StartChar || _selStart >= line.EndChar) continue;
            minY = Math.Min(minY, line.Y);
            maxY = Math.Max(maxY, line.Y + line.Height);

            int selLineStart = Math.Max(_selStart, line.StartChar);
            int selLineEnd = Math.Min(_selEnd, line.EndChar);

            foreach (var frag in line.Fragments)
            {
                int fEnd = frag.StartChar + frag.Length;
                if (selLineEnd <= frag.StartChar || selLineStart >= fEnd) continue;
                int localStart = Math.Max(0, selLineStart - frag.StartChar);
                int localEnd = Math.Min(frag.Length, selLineEnd - frag.StartChar);
                double x1 = frag.X + frag.Layout.HitTestTextPosition(localStart).X;
                double x2 = frag.X + frag.Layout.HitTestTextPosition(localEnd).X;
                minX = Math.Min(minX, Math.Min(x1, x2));
                maxX = Math.Max(maxX, Math.Max(x1, x2));
            }
        }

        if (maxY <= minY) return null;
        if (maxX <= minX) { minX = 0; maxX = w; }
        return new Rect(minX, minY, Math.Max(1, maxX - minX), maxY - minY);
    }

    public event Action? SelectionStarted;
    public event Action? SelectionCompleted;
    public event Action<string, bool, Point>? LinkClicked;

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
        bool justifyLastLine = false,
        TextAlignment alignment = TextAlignment.Justify,
        double firstLineIndent = 0,
        EpubHyphenator? hyphenator = null,
        bool applyInlineColors = false,
        Color? pageBgColor = null)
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
        _alignment = alignment;
        _firstLineIndent = Math.Max(0, firstLineIndent);
        _hyphenator = hyphenator;
        _applyInlineColors = applyInlineColors;
        _pageBgColor = pageBgColor;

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

    private void EnsureComposed(double width)
    {
        double w = Math.Max(100, width);
        if (_layoutWidth >= 0 && Math.Abs(_layoutWidth - w) < 0.1)
            return;

        DisposeCachedLayouts();
        BuildTextAndStyleOverrides();

        _layoutWidth = w;
        if (string.IsNullOrEmpty(_fullText))
        {
            _totalHeight = _lineHeight;
            return;
        }

        var defaultTypeface = new Typeface(_fontFamily, FontStyle.Normal, _baseWeight);
        _hyphenMeasureLayout = CreateRunLayout("-", defaultTypeface);
        double hyphenWidth = _hyphenMeasureLayout.WidthIncludingTrailingWhitespace;
        double spaceWidth = MeasureTextWidth(" ", defaultTypeface, 0, 0);

        // Tokenize into words, whitespace runs, and explicit newlines preserving exact char indices
        var tokens = new List<(int Start, int Length, bool IsSpace, bool IsNewLine)>();
        int pos = 0;
        while (pos < _fullText.Length)
        {
            char ch = _fullText[pos];
            if (ch == '\n')
            {
                tokens.Add((pos, 1, true, true));
                pos++;
                continue;
            }
            if (char.IsWhiteSpace(ch))
            {
                int s = pos;
                while (pos < _fullText.Length && _fullText[pos] != '\n' && char.IsWhiteSpace(_fullText[pos]))
                    pos++;
                tokens.Add((s, pos - s, true, false));
                continue;
            }
            int ws = pos;
            while (pos < _fullText.Length && !char.IsWhiteSpace(_fullText[pos]))
                pos++;
            tokens.Add((ws, pos - ws, false, false));
        }

        bool canHyphenate = _hyphenator is not null && _alignment == TextAlignment.Justify;
        double clampedIndent = _alignment is TextAlignment.Left or TextAlignment.Justify
            ? Math.Min(_firstLineIndent, w * 0.35)
            : 0;

        var currentLine = NewLine(0, clampedIndent, w);
        double cursorX = 0;
        int tokenIdx = 0;
        int pendingSubOffset = 0; // offset within current word when split by hyphenation

        while (tokenIdx < tokens.Count)
        {
            var tok = tokens[tokenIdx];

            if (tok.IsNewLine)
            {
                currentLine.EndsWithHardBreak = true;
                TrimTrailingWhitespace(currentLine);
                _composedLines.Add(currentLine);
                currentLine = NewLine(_composedLines.Count, 0, w);
                cursorX = 0;
                tokenIdx++;
                pendingSubOffset = 0;
                continue;
            }

            if (tok.IsSpace)
            {
                // Skip leading whitespace at the start of a wrapped line
                if (currentLine.Fragments.Count == 0)
                {
                    tokenIdx++;
                    continue;
                }

                string spText = _fullText.Substring(tok.Start, tok.Length);
                var spLayout = CreateWordLayout(spText, tok.Start, tok.Length, defaultTypeface);
                double spW = Math.Max(spaceWidth, spLayout.WidthIncludingTrailingWhitespace);
                currentLine.Fragments.Add(new ComposedFragment(spLayout, spW, tok.Start, tok.Length, isWhitespace: true));
                cursorX += spW;
                tokenIdx++;
                continue;
            }

            // Word (or remaining suffix of a hyphenated word)
            int wStart = tok.Start + pendingSubOffset;
            int wLen = tok.Length - pendingSubOffset;
            string wordText = _fullText.Substring(wStart, wLen);
            var wordLayout = CreateWordLayout(wordText, wStart, wLen, defaultTypeface);
            double wordW = wordLayout.WidthIncludingTrailingWhitespace;
            double remaining = currentLine.AvailableWidth - cursorX;

            if (wordW <= remaining + 0.5 || (currentLine.Fragments.Count == 0 && !canHyphenate))
            {
                currentLine.Fragments.Add(new ComposedFragment(wordLayout, wordW, wStart, wLen, isWhitespace: false));
                cursorX += wordW;
                tokenIdx++;
                pendingSubOffset = 0;
                continue;
            }

            // Try hyphenation before wrapping
            bool placedHyphen = false;
            if (canHyphenate && remaining > hyphenWidth + _fontSize)
            {
                var points = _hyphenator!.GetHyphenationPoints(wordText);
                for (int pIdx = points.Length - 1; pIdx >= 0; pIdx--)
                {
                    int splitAt = points[pIdx];
                    string prefixText = wordText[..splitAt];
                    var prefixLayout = CreateWordLayout(prefixText, wStart, splitAt, defaultTypeface);
                    double prefixW = prefixLayout.WidthIncludingTrailingWhitespace;
                    if (prefixW + hyphenWidth <= remaining + 0.5)
                    {
                        wordLayout.Dispose();
                        var visualHyphen = CreateRunLayout("-", defaultTypeface);
                        currentLine.Fragments.Add(new ComposedFragment(
                            prefixLayout,
                            prefixW + hyphenWidth,
                            wStart,
                            splitAt,
                            isWhitespace: false,
                            hyphenLayout: visualHyphen,
                            hyphenWidth: hyphenWidth));
                        _composedLines.Add(currentLine);
                        currentLine = NewLine(_composedLines.Count, 0, w);
                        cursorX = 0;
                        pendingSubOffset += splitAt;
                        placedHyphen = true;
                        break;
                    }
                    prefixLayout.Dispose();
                }
            }

            if (placedHyphen)
                continue;

            // Wrap word onto next line
            if (currentLine.Fragments.Count > 0)
            {
                wordLayout.Dispose();
                TrimTrailingWhitespace(currentLine);
                _composedLines.Add(currentLine);
                currentLine = NewLine(_composedLines.Count, 0, w);
                cursorX = 0;
                // Re-attempt this token on the fresh line
                continue;
            }

            // Single word wider than full line width: place it as-is
            currentLine.Fragments.Add(new ComposedFragment(wordLayout, wordW, wStart, wLen, isWhitespace: false));
            cursorX += wordW;
            tokenIdx++;
            pendingSubOffset = 0;
        }

        if (currentLine.Fragments.Count > 0 || _composedLines.Count == 0)
        {
            TrimTrailingWhitespace(currentLine);
            _composedLines.Add(currentLine);
        }

        // Position fragments per line according to alignment & compute Y offsets
        double y = 0;
        for (int i = 0; i < _composedLines.Count; i++)
        {
            var line = _composedLines[i];
            bool isLast = i == _composedLines.Count - 1;

            line.Y = y;
            line.Height = _lineHeight;
            if (line.Fragments.Count > 0)
            {
                line.StartChar = line.Fragments[0].StartChar;
                var last = line.Fragments[^1];
                line.EndChar = last.StartChar + last.Length;
                double maxH = _lineHeight;
                foreach (var f in line.Fragments)
                {
                    if (f.Layout.Height > maxH)
                        maxH = f.Layout.Height;
                }
                line.Height = maxH;
            }

            PositionLineFragments(line, isLast);
            y += line.Height;
        }

        _totalHeight = Math.Max(_lineHeight, y);
    }

    private static ComposedLine NewLine(int lineIndex, double firstLineIndent, double totalWidth)
    {
        double baseX = lineIndex == 0 ? firstLineIndent : 0;
        return new ComposedLine
        {
            BaseOffsetX = baseX,
            AvailableWidth = Math.Max(40, totalWidth - baseX)
        };
    }

    private static void TrimTrailingWhitespace(ComposedLine line)
    {
        while (line.Fragments.Count > 0 && line.Fragments[^1].IsWhitespace)
        {
            line.Fragments[^1].Dispose();
            line.Fragments.RemoveAt(line.Fragments.Count - 1);
        }
    }

    private void PositionLineFragments(ComposedLine line, bool isLast)
    {
        if (line.Fragments.Count == 0) return;

        double naturalTotal = 0;
        int spaceCount = 0;
        foreach (var f in line.Fragments)
        {
            naturalTotal += f.Width;
            if (f.IsWhitespace) spaceCount++;
        }

        double extra = line.AvailableWidth - naturalTotal;

        if (_alignment == TextAlignment.Justify &&
            (!isLast || _justifyLastLine) &&
            !line.EndsWithHardBreak &&
            spaceCount > 0 &&
            extra > 0 &&
            extra / spaceCount <= line.AvailableWidth * 0.4)
        {
            double extraPerSpace = extra / spaceCount;
            double x = line.BaseOffsetX;
            foreach (var f in line.Fragments)
            {
                f.X = x;
                x += f.Width + (f.IsWhitespace ? extraPerSpace : 0);
            }
            return;
        }

        double startX = line.BaseOffsetX;
        if (_alignment == TextAlignment.Center && extra > 0)
            startX = line.BaseOffsetX + extra * 0.5;
        else if (_alignment == TextAlignment.Right && extra > 0)
            startX = line.BaseOffsetX + extra;

        double cx = startX;
        foreach (var f in line.Fragments)
        {
            f.X = cx;
            cx += f.Width;
        }
    }

    private void BuildTextAndStyleOverrides()
    {
        var sb = new StringBuilder();
        _overrides.Clear();
        _inlineBgSpans.Clear();
        _linkSpans.Clear();
        _superscriptSpans.Clear();

        if (!string.IsNullOrEmpty(_prefix))
            sb.Append(_prefix);

        Color bgColor = _pageBgColor ?? Colors.Black;
        Color accentFallback = EpubContrastHelper.RelativeLuminance(bgColor) < 0.35
            ? Color.Parse("#A78BFA")
            : Color.Parse("#5B21B6");

        foreach (var span in _inlines)
        {
            int start = sb.Length;
            string text = span.Text;
            if (span.SmallCaps)
            {
                var upper = text.ToUpperInvariant();
                if (upper.Length == text.Length)
                    text = upper;
            }
            sb.Append(text);
            int end = start + text.Length;

            bool hasLink = !string.IsNullOrEmpty(span.LinkHref);
            if (hasLink)
                _linkSpans.Add((start, end, span.LinkHref!, span.IsFootnoteRef));
            if (span.IsSuperscript)
                _superscriptSpans.Add((start, end));

            bool hasColor = _applyInlineColors && !string.IsNullOrEmpty(span.ColorHex);
            bool hasBg = _applyInlineColors && !string.IsNullOrEmpty(span.BackgroundHex);
            bool hasScale = _applyInlineColors && span.FontScale.HasValue && Math.Abs(span.FontScale.Value - 1.0) > 0.02;

            if (hasBg && Color.TryParse(span.BackgroundHex, out var rawBg))
            {
                var adaptedBg = _pageBgColor.HasValue
                    ? EpubContrastHelper.AdaptBoxBackground(rawBg, _pageBgColor.Value)
                    : rawBg;
                _inlineBgSpans.Add((start, end, new SolidColorBrush(adaptedBg)));
            }

            if (span.Bold || span.Italic || span.Code || span.Underline || span.Strikethrough || span.SmallCaps || hasColor || hasScale || hasLink || span.IsSuperscript)
            {
                var tf = new Typeface(
                    span.Code ? new FontFamily("Cascadia Code, Consolas, Courier New, monospace") : _fontFamily,
                    span.Italic ? FontStyle.Italic : FontStyle.Normal,
                    span.Bold ? FontWeight.Bold : _baseWeight);

                IBrush fgBrush = _foreground;
                if (hasLink)
                {
                    fgBrush = new SolidColorBrush(accentFallback);
                }
                else if (hasColor && Color.TryParse(span.ColorHex, out var rawFg))
                {
                    var safeFg = _pageBgColor.HasValue
                        ? EpubContrastHelper.EnsureReadableForeground(rawFg, bgColor)
                        : rawFg;
                    fgBrush = new SolidColorBrush(safeFg);
                }

                TextDecorationCollection? decs = null;
                bool wantUnderline = span.Underline || hasLink;
                if (wantUnderline && span.Strikethrough)
                {
                    decs = new TextDecorationCollection();
                    foreach (var d in TextDecorations.Underline) decs.Add(d);
                    foreach (var d in TextDecorations.Strikethrough) decs.Add(d);
                }
                else if (wantUnderline)
                {
                    decs = TextDecorations.Underline;
                }
                else if (span.Strikethrough)
                {
                    decs = TextDecorations.Strikethrough;
                }

                double effSize = _fontSize;
                if (hasScale) effSize *= span.FontScale!.Value;
                if (span.SmallCaps) effSize *= 0.84;
                if (span.IsSuperscript) effSize *= 0.72;

                var props = new GenericTextRunProperties(tf, effSize, decs, fgBrush);
                _overrides.Add(new ValueSpan<TextRunProperties>(start, text.Length, props));
            }
        }

        _fullText = sb.ToString();
    }

    private TextLayout CreateRunLayout(string text, Typeface defaultTypeface)
    {
        return new TextLayout(
            text,
            defaultTypeface,
            _fontSize,
            _foreground,
            TextAlignment.Left,
            TextWrapping.NoWrap,
            lineHeight: _lineHeight);
    }

    private TextLayout CreateWordLayout(string text, int startChar, int length, Typeface defaultTypeface)
    {
        var sliceOverrides = ExtractSliceOverrides(startChar, length);
        return new TextLayout(
            text,
            defaultTypeface,
            _fontSize,
            _foreground,
            TextAlignment.Left,
            TextWrapping.NoWrap,
            lineHeight: _lineHeight,
            textStyleOverrides: sliceOverrides);
    }

    private double MeasureTextWidth(string text, Typeface defaultTypeface, int startChar, int length)
    {
        using var tl = length > 0
            ? CreateWordLayout(text, startChar, length, defaultTypeface)
            : CreateRunLayout(text, defaultTypeface);
        return tl.WidthIncludingTrailingWhitespace;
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
        EnsureComposed(w);
        if (_composedLines.Count == 0) return 0;

        ComposedLine line = _composedLines[0];
        for (int i = 0; i < _composedLines.Count; i++)
        {
            var candidate = _composedLines[i];
            if (p.Y < candidate.Y + candidate.Height || i == _composedLines.Count - 1)
            {
                line = candidate;
                break;
            }
        }

        if (line.Fragments.Count == 0)
            return Math.Clamp(line.StartChar, 0, _fullText.Length);

        for (int i = 0; i < line.Fragments.Count; i++)
        {
            var frag = line.Fragments[i];
            double fragRight = frag.X + frag.Width;
            if (p.X <= fragRight || i == line.Fragments.Count - 1)
            {
                var hit = frag.Layout.HitTestPoint(new Point(Math.Max(0, p.X - frag.X), _fontSize * 0.5));
                return Math.Clamp(frag.StartChar + hit.TextPosition, 0, _fullText.Length);
            }
            if (i + 1 < line.Fragments.Count && p.X < line.Fragments[i + 1].X)
            {
                double mid = (fragRight + line.Fragments[i + 1].X) * 0.5;
                return p.X < mid ? frag.StartChar + frag.Length : line.Fragments[i + 1].StartChar;
            }
        }

        return Math.Clamp(line.EndChar, 0, _fullText.Length);
    }

    private (string Href, bool IsFootnoteRef)? FindLinkAt(int charIndex)
    {
        if (_linkSpans.Count == 0) return null;
        foreach (var link in _linkSpans)
        {
            if (charIndex >= link.Start && charIndex < link.End)
                return (link.Href, link.IsFootnoteRef);
        }
        return null;
    }

    private bool IsFragmentSuperscript(int start, int length)
    {
        if (_superscriptSpans.Count == 0) return false;
        int end = start + length;
        foreach (var sup in _superscriptSpans)
        {
            if (start >= sup.Start && end <= sup.End)
                return true;
        }
        return false;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;

        SelectionStarted?.Invoke();
        Focus();
        _pressPoint = e.GetPosition(this);
        _selAnchor = HitTestCharIndex(_pressPoint);
        SetSelection(_selAnchor, _selAnchor);
        _isSelecting = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var pos = e.GetPosition(this);

        if (!_isSelecting || _selAnchor < 0)
        {
            if (_linkSpans.Count > 0)
            {
                int idx = HitTestCharIndex(pos);
                var link = FindLinkAt(idx);
                if (link.HasValue)
                {
                    Cursor = new Cursor(StandardCursorType.Hand);
                    string? tip = EpubHtmlParser.IsExternalUrl(link.Value.Href) ? link.Value.Href : null;
                    if (_lastHoverUrl != tip)
                    {
                        ToolTip.SetTip(this, tip);
                        _lastHoverUrl = tip;
                    }
                }
                else
                {
                    Cursor = new Cursor(StandardCursorType.Ibeam);
                    if (_lastHoverUrl is not null)
                    {
                        ToolTip.SetTip(this, null);
                        _lastHoverUrl = null;
                    }
                }
            }
            return;
        }

        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _isSelecting = false;
            return;
        }

        int current = HitTestCharIndex(pos);
        SetSelection(_selAnchor, current);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_isSelecting)
        {
            var pos = e.GetPosition(this);
            int current = HitTestCharIndex(pos);
            SetSelection(_selAnchor, current);
            _isSelecting = false;

            if (!HasSelection && _linkSpans.Count > 0)
            {
                double dx = pos.X - _pressPoint.X;
                double dy = pos.Y - _pressPoint.Y;
                if (dx * dx + dy * dy <= 25.0)
                {
                    var link = FindLinkAt(current);
                    if (link.HasValue)
                    {
                        LinkClicked?.Invoke(link.Value.Href, link.Value.IsFootnoteRef, pos);
                        e.Handled = true;
                        return;
                    }
                }
            }
            SelectionCompleted?.Invoke();
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double w = !double.IsNaN(Width) ? Width : availableSize.Width;
        if (double.IsInfinity(w) || w <= 0) w = _targetWidth;
        EnsureComposed(w);
        return new Size(w, _totalHeight);
    }

    public override void Render(DrawingContext context)
    {
        double w = Bounds.Width > 0 ? Bounds.Width : _targetWidth;
        EnsureComposed(w);

        // Transparent fill so hit-testing works across the entire paragraph bounds
        context.FillRectangle(Brushes.Transparent, new Rect(0, 0, w, _totalHeight));

        foreach (var line in _composedLines)
        {
            if (_inlineBgSpans.Count > 0)
            {
                foreach (var (bStart, bEnd, bBrush) in _inlineBgSpans)
                    DrawCharRangeHighlight(context, line, bStart, bEnd, bBrush);
            }

            if (_highlights is { Count: > 0 })
            {
                foreach (var (hStart, hEnd, hBrush) in _highlights)
                    DrawCharRangeHighlight(context, line, hStart, hEnd, hBrush);
            }

            if (HasSelection && _selEnd > line.StartChar && _selStart < line.EndChar)
                DrawCharRangeHighlight(context, line, _selStart, _selEnd, SelectionBrush);

            foreach (var frag in line.Fragments)
            {
                if (!frag.IsWhitespace)
                {
                    double drawY = IsFragmentSuperscript(frag.StartChar, frag.Length)
                        ? line.Y - _fontSize * 0.22
                        : line.Y;
                    frag.Layout.Draw(context, new Point(frag.X, drawY));
                    if (frag.HyphenLayout is not null)
                    {
                        double hx = frag.X + frag.Width - frag.HyphenWidth;
                        frag.HyphenLayout.Draw(context, new Point(hx, drawY));
                    }
                }
            }
        }
    }

    private static void DrawCharRangeHighlight(
        DrawingContext context,
        ComposedLine line,
        int rangeStart,
        int rangeEnd,
        IBrush brush)
    {
        if (rangeEnd <= line.StartChar || rangeStart >= line.EndChar) return;
        int selLineStart = Math.Max(rangeStart, line.StartChar);
        int selLineEnd = Math.Min(rangeEnd, line.EndChar);

        double? rectLeft = null;
        double rectRight = 0;
        foreach (var frag in line.Fragments)
        {
            int fEnd = frag.StartChar + frag.Length;
            if (selLineEnd <= frag.StartChar || selLineStart >= fEnd) continue;
            int localStart = Math.Max(0, selLineStart - frag.StartChar);
            int localEnd = Math.Min(frag.Length, selLineEnd - frag.StartChar);
            double x1 = frag.X + frag.Layout.HitTestTextPosition(localStart).X;
            double x2 = frag.X + frag.Layout.HitTestTextPosition(localEnd).X;
            rectLeft = rectLeft.HasValue ? Math.Min(rectLeft.Value, x1) : x1;
            rectRight = Math.Max(rectRight, x2);
        }

        if (rectLeft.HasValue && rectRight > rectLeft.Value)
            context.FillRectangle(brush, new Rect(rectLeft.Value, line.Y, rectRight - rectLeft.Value, line.Height));
    }

    private void DisposeCachedLayouts()
    {
        foreach (var line in _composedLines)
        {
            foreach (var frag in line.Fragments)
                frag.Dispose();
        }
        _composedLines.Clear();
        _hyphenMeasureLayout?.Dispose();
        _hyphenMeasureLayout = null;
        _layoutWidth = -1;
        _totalHeight = 0;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        DisposeCachedLayouts();
    }
}
