using System.Collections.Concurrent;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Media.TextFormatting;
using Avalonia.Utilities;
using Avalonia.VisualTree;
using LupasReader.Services.Epub;

namespace LupasReader.Controls;

/// <summary>
/// Renderiza un párrafo EPUB con soporte de justificación, alineación izquierda/centrada/derecha,
/// sangría de primera línea, separación silábica visual (sin alterar el texto copiable),
/// estilos CSS en línea y selección/resaltado de texto.
/// </summary>
public sealed class JustifiedParagraphControl : Control, IDisposable
{
    internal static readonly IBrush SelectionBrush = new ImmutableSolidColorBrush(Color.FromArgb(115, 124, 92, 191));
    private static readonly FontFamily MonospaceFontFamily = new("Cascadia Code, Consolas, Courier New, monospace");
    private static readonly ConcurrentDictionary<Color, IBrush> BrushCache = new();
    private static readonly IBrush LinkBrushDark = new ImmutableSolidColorBrush(Color.Parse("#A78BFA"));
    private static readonly IBrush LinkBrushLight = new ImmutableSolidColorBrush(Color.Parse("#5B21B6"));

    private static IBrush GetCachedBrush(Color color)
        => BrushCache.GetOrAdd(color, static c => new ImmutableSolidColorBrush(c));
    private static Cursor? s_ibeamCursor;
    private static Cursor? s_handCursor;
    private static Cursor IbeamCursor => s_ibeamCursor ??= new Cursor(StandardCursorType.Ibeam);
    private static Cursor HandCursor => s_handCursor ??= new Cursor(StandardCursorType.Hand);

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
    private readonly List<(int Start, int End)> _smallCapsSpans = [];
    private readonly List<ComposedLine> _composedLines = [];
    private TextLayout? _hyphenMeasureLayout;

    private enum SelectionGranularity { Char, Word, Paragraph }

    private int _selAnchor = -1;
    private int _selAnchorWordStart;
    private int _selAnchorWordEnd;
    private SelectionGranularity _selGranularity = SelectionGranularity.Char;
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
    internal bool ExternalSelectionManaged { get; set; }
    internal int TextLength
    {
        get
        {
            if (_fullText.Length == 0)
                EnsureComposed(Bounds.Width > 0 ? Bounds.Width : _targetWidth);
            return _fullText.Length;
        }
    }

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

    public bool HasLinkAt(Point localPoint)
    {
        if (_linkSpans.Count == 0) return false;
        int idx = HitTestCharIndexStrict(localPoint);
        return idx >= 0 && FindLinkAt(idx).HasValue;
    }

    internal (string Href, bool IsFootnoteRef)? GetLinkAt(Point localPoint)
    {
        if (_linkSpans.Count == 0) return null;
        int idx = HitTestCharIndexStrict(localPoint);
        return idx >= 0 ? FindLinkAt(idx) : null;
    }

    internal void RaiseLinkClicked(string href, bool isFootnoteRef, Point localPoint)
        => LinkClicked?.Invoke(href, isFootnoteRef, localPoint);

    internal (int Start, int End) GetWordBoundsAtPoint(Point localPoint)
        => GetWordBoundsAt(HitTestCharIndex(localPoint));

    public void SetHighlights(IReadOnlyList<(int Start, int End, IBrush Brush)>? highlights)
    {
        _highlights = highlights;
        InvalidateVisual();
    }

    // ── TTS live reading tracker ──
    private bool _ttsActive;
    private int _ttsWordStart;
    private int _ttsWordLength;
    private bool _ttsShowWord;
    private bool _ttsDimRead;
    private int _ttsLineIndex = -1;
    private Rect? _ttsBandFrom;
    private Rect? _ttsBandCurrent;
    private long _ttsBandAnimStartTicks;
    private const double TtsBandAnimMs = 140;

    /// <summary>Length of the visual prefix (e.g. list bullet) prepended to the paragraph text.</summary>
    public int PrefixLength => _prefix?.Length ?? 0;

    /// <summary>
    /// Shows the live TTS tracker: a band over the line being read, optionally the word, and
    /// optionally fades the already-read text. <paramref name="wordStart"/> is in control text
    /// coordinates (prefix included).
    /// </summary>
    public void SetTtsProgress(int wordStart, int wordLength, bool showWord, bool dimRead)
    {
        bool changed = !_ttsActive || wordStart != _ttsWordStart || wordLength != _ttsWordLength ||
                       showWord != _ttsShowWord || dimRead != _ttsDimRead;
        _ttsActive = true;
        _ttsWordStart = Math.Max(0, wordStart);
        _ttsWordLength = Math.Max(0, wordLength);
        _ttsShowWord = showWord;
        _ttsDimRead = dimRead;

        double w = Bounds.Width > 0 ? Bounds.Width : _targetWidth;
        EnsureComposed(w);
        int newLine = FindLineIndexForChar(_ttsWordStart);
        if (newLine != _ttsLineIndex)
        {
            var target = GetLineBandRect(newLine, w);
            // Animate from wherever the band currently is (handles quick consecutive changes).
            _ttsBandFrom = _ttsLineIndex >= 0 ? (CurrentAnimatedBand(w) ?? target) : null;
            _ttsBandCurrent = target;
            _ttsBandAnimStartTicks = Environment.TickCount64;
            _ttsLineIndex = newLine;
            changed = true;
        }
        if (changed) InvalidateVisual();
    }

    public void ClearTtsProgress()
    {
        if (!_ttsActive) return;
        _ttsActive = false;
        _ttsLineIndex = -1;
        _ttsBandFrom = null;
        _ttsBandCurrent = null;
        InvalidateVisual();
    }

    /// <summary>Bounds (in control coordinates) of the line currently being read, if any.</summary>
    public Rect? GetTtsLineBounds()
    {
        if (!_ttsActive) return null;
        double w = Bounds.Width > 0 ? Bounds.Width : _targetWidth;
        EnsureComposed(w);
        int idx = FindLineIndexForChar(_ttsWordStart);
        if (idx < 0) return null;
        var line = _composedLines[idx];
        return new Rect(0, line.Y, w, line.Height);
    }

    private int FindLineIndexForChar(int charIndex)
    {
        if (_composedLines.Count == 0) return -1;
        for (int i = 0; i < _composedLines.Count; i++)
        {
            var line = _composedLines[i];
            if (charIndex < line.EndChar) return i;
            // Char falls in trimmed whitespace between this line and the next one.
            if (i + 1 < _composedLines.Count && charIndex < _composedLines[i + 1].StartChar)
                return i + 1;
        }
        return _composedLines.Count - 1;
    }

    private Rect? GetLineBandRect(int lineIndex, double width)
    {
        if (lineIndex < 0 || lineIndex >= _composedLines.Count) return null;
        var line = _composedLines[lineIndex];
        return new Rect(-6, line.Y, width + 10, line.Height);
    }

    private Rect? CurrentAnimatedBand(double width)
    {
        if (_ttsBandCurrent is not { } to) return null;
        if (_ttsBandFrom is not { } from) return to;
        double t = (Environment.TickCount64 - _ttsBandAnimStartTicks) / TtsBandAnimMs;
        if (t >= 1) return to;
        t = Math.Clamp(t, 0, 1);
        double e = 1 - Math.Pow(1 - t, 3); // ease-out cubic
        return new Rect(
            from.X + (to.X - from.X) * e,
            from.Y + (to.Y - from.Y) * e,
            from.Width + (to.Width - from.Width) * e,
            from.Height + (to.Height - from.Height) * e);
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
        Cursor = IbeamCursor;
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
        // Ensure text is composed before clamping: selection may be restored
        // right after the control is created, before its first measure/layout.
        if (_fullText.Length == 0)
            EnsureComposed(Bounds.Width > 0 ? Bounds.Width : _targetWidth);
        int s = Math.Clamp(Math.Min(a, b), 0, _fullText.Length);
        int e = Math.Clamp(Math.Max(a, b), 0, _fullText.Length);
        if (s == _selStart && e == _selEnd) return;
        _selStart = s;
        _selEnd = e;
        InvalidateVisual();
    }

    internal static bool IsCjkBreakable(char c)
        => c is (>= '\u3400' and <= '\u4DBF')
             or (>= '\u4E00' and <= '\u9FFF')
             or (>= '\u3040' and <= '\u309F')
             or (>= '\u30A0' and <= '\u30FF')
             or (>= '\uAC00' and <= '\uD7AF')
             or (>= '\uF900' and <= '\uFAFF')
             or (>= '\uFF01' and <= '\uFF60');

    internal static (double Left, double Right) NormalizeHighlightSpan(double x1, double x2)
        => x1 <= x2 ? (x1, x2) : (x2, x1);

    internal static List<(int Start, int Length, bool IsSpace, bool IsNewLine, bool JoinWithPrev)> TokenizeText(
        string text,
        IReadOnlyList<(int Start, int End)>? superscriptSpans = null)
    {
        bool IsSup(int idx)
        {
            if (superscriptSpans is null || superscriptSpans.Count == 0) return false;
            foreach (var sp in superscriptSpans)
                if (idx >= sp.Start && idx < sp.End) return true;
            return false;
        }

        var tokens = new List<(int Start, int Length, bool IsSpace, bool IsNewLine, bool JoinWithPrev)>();
        int pos = 0;
        while (pos < text.Length)
        {
            char ch = text[pos];
            if (ch == '\n')
            {
                tokens.Add((pos, 1, true, true, false));
                pos++;
                continue;
            }
            if (char.IsWhiteSpace(ch))
            {
                int s = pos;
                while (pos < text.Length && text[pos] != '\n' && char.IsWhiteSpace(text[pos]))
                    pos++;
                tokens.Add((s, pos - s, true, false, false));
                continue;
            }
            if (IsCjkBreakable(ch))
            {
                int len = (pos + 1 < text.Length && char.IsSurrogatePair(ch, text[pos + 1])) ? 2 : 1;
                tokens.Add((pos, len, false, false, false));
                pos += len;
                continue;
            }
            int ws = pos;
            bool startSup = IsSup(pos);
            bool joinWithPrev = ws > 0 && !char.IsWhiteSpace(text[ws - 1]) && !IsCjkBreakable(text[ws - 1]) && IsSup(ws - 1) != startSup;
            while (pos < text.Length && !char.IsWhiteSpace(text[pos]) && !IsCjkBreakable(text[pos]) && IsSup(pos) == startSup)
            {
                pos++;
            }
            tokens.Add((ws, pos - ws, false, false, joinWithPrev));
        }
        return tokens;
    }

    private TextLayout CreateStyledHyphenLayout(int prevCharIndex, Typeface defaultTypeface)
    {
        if (_overrides.Count > 0 && prevCharIndex >= 0)
        {
            for (int i = _overrides.Count - 1; i >= 0; i--)
            {
                var ov = _overrides[i];
                if (prevCharIndex >= ov.Start && prevCharIndex < ov.Start + ov.Length && ov.Value is not null)
                {
                    return new TextLayout(
                        "-",
                        ov.Value.Typeface,
                        ov.Value.FontRenderingEmSize,
                        ov.Value.ForegroundBrush ?? _foreground,
                        TextAlignment.Left,
                        TextWrapping.NoWrap,
                        lineHeight: _lineHeight);
                }
            }
        }
        return CreateRunLayout("-", defaultTypeface);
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

        // Tokenize into words, CJK breakables, superscript boundaries, whitespace runs, and explicit newlines.
        var tokens = TokenizeText(_fullText, _superscriptSpans);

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

            if (wordW <= remaining + 0.5 || (tok.JoinWithPrev && currentLine.Fragments.Count > 0))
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
                        var visualHyphen = CreateStyledHyphenLayout(wStart + splitAt - 1, defaultTypeface);
                        double styledHyphenW = visualHyphen.WidthIncludingTrailingWhitespace;
                        currentLine.Fragments.Add(new ComposedFragment(
                            prefixLayout,
                            prefixW + styledHyphenW,
                            wStart,
                            splitAt,
                            isWhitespace: false,
                            hyphenLayout: visualHyphen,
                            hyphenWidth: styledHyphenW));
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

            // EPUB-08: corte de emergencia por grafema/carácter cuando una palabra/URL
            // excede el ancho completo en una línea vacía.
            if (wLen > 1 && wordW > currentLine.AvailableWidth + 0.5)
            {
                int lo = 1;
                int hi = wLen - 1;
                int best = 1;
                while (lo <= hi)
                {
                    int mid = lo + (hi - lo) / 2;
                    if (mid < wLen && char.IsHighSurrogate(wordText[mid - 1]))
                        mid = mid + 1 <= wLen ? mid + 1 : mid - 1;
                    if (mid <= 0) break;

                    using var probe = CreateWordLayout(wordText[..mid], wStart, mid, defaultTypeface);
                    if (probe.WidthIncludingTrailingWhitespace <= currentLine.AvailableWidth + 0.5)
                    {
                        best = mid;
                        lo = mid + 1;
                    }
                    else
                    {
                        hi = mid - 1;
                    }
                }

                if (best < wLen && char.IsHighSurrogate(wordText[best - 1]))
                    best = best > 1 ? best - 1 : Math.Min(2, wLen);

                if (best > 0 && best < wLen)
                {
                    wordLayout.Dispose();
                    string sliceText = wordText[..best];
                    var sliceLayout = CreateWordLayout(sliceText, wStart, best, defaultTypeface);
                    double sliceW = sliceLayout.WidthIncludingTrailingWhitespace;
                    currentLine.Fragments.Add(new ComposedFragment(sliceLayout, sliceW, wStart, best, isWhitespace: false));
                    _composedLines.Add(currentLine);
                    currentLine = NewLine(_composedLines.Count, 0, w);
                    cursorX = 0;
                    pendingSubOffset += best;
                    continue;
                }
            }

            // Fallback: place single character / indivisible unit as-is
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
        _smallCapsSpans.Clear();

        if (!string.IsNullOrEmpty(_prefix))
            sb.Append(_prefix);

        Color bgColor = _pageBgColor ?? Colors.Black;
        bool isDarkBg = EpubContrastHelper.RelativeLuminance(bgColor) < 0.35;
        IBrush linkBrush = isDarkBg ? LinkBrushDark : LinkBrushLight;

        foreach (var span in _inlines)
        {
            int start = sb.Length;
            string text = span.Text;
            sb.Append(text);
            int end = start + text.Length;

            if (span.SmallCaps)
                _smallCapsSpans.Add((start, end));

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
                _inlineBgSpans.Add((start, end, GetCachedBrush(adaptedBg)));
            }

            if (span.Bold || span.Italic || span.Code || span.Underline || span.Strikethrough || span.SmallCaps || hasColor || hasScale || hasLink || span.IsSuperscript)
            {
                var tf = new Typeface(
                    span.Code ? MonospaceFontFamily : _fontFamily,
                    span.Italic ? FontStyle.Italic : FontStyle.Normal,
                    span.Bold ? FontWeight.Bold : _baseWeight);

                IBrush fgBrush = _foreground;
                if (hasLink)
                {
                    fgBrush = linkBrush;
                }
                else if (hasColor && Color.TryParse(span.ColorHex, out var rawFg))
                {
                    var safeFg = _pageBgColor.HasValue
                        ? EpubContrastHelper.EnsureReadableForeground(rawFg, bgColor)
                        : rawFg;
                    fgBrush = GetCachedBrush(safeFg);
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
        string displayText = ApplySmallCapsTransform(text, startChar, length);
        return new TextLayout(
            displayText,
            defaultTypeface,
            _fontSize,
            _foreground,
            TextAlignment.Left,
            TextWrapping.NoWrap,
            lineHeight: _lineHeight,
            textStyleOverrides: sliceOverrides);
    }

    private string ApplySmallCapsTransform(string text, int startChar, int length)
    {
        if (_smallCapsSpans.Count == 0 || length == 0) return text;
        int endChar = startChar + length;
        char[]? buffer = null;
        foreach (var sc in _smallCapsSpans)
        {
            int s = Math.Max(startChar, sc.Start);
            int e = Math.Min(endChar, sc.End);
            if (e <= s) continue;
            buffer ??= text.ToCharArray();
            for (int i = s; i < e; i++)
            {
                int local = i - startChar;
                char up = char.ToUpperInvariant(buffer[local]);
                if (up != buffer[local])
                    buffer[local] = up;
            }
        }
        return buffer is null ? text : new string(buffer);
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

    internal int HitTestCharIndex(Point p)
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

    private int HitTestCharIndexStrict(Point p)
    {
        if (_composedLines.Count == 0 || _fullText.Length == 0)
            return -1;

        ComposedLine? line = null;
        for (int i = 0; i < _composedLines.Count; i++)
        {
            var candidate = _composedLines[i];
            if (p.Y >= candidate.Y && p.Y <= candidate.Y + candidate.Height)
            {
                line = candidate;
                break;
            }
        }
        if (line is null || line.Fragments.Count == 0)
            return -1;

        for (int i = 0; i < line.Fragments.Count; i++)
        {
            var frag = line.Fragments[i];
            if (frag.Length <= 0) continue;
            if (p.X >= frag.X && p.X <= frag.X + frag.Width)
            {
                var hit = frag.Layout.HitTestPoint(new Point(p.X - frag.X, _fontSize * 0.5));
                return Math.Clamp(frag.StartChar + hit.TextPosition, frag.StartChar, frag.StartChar + frag.Length - 1);
            }
        }

        return -1;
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

    private (int Start, int End) GetWordBoundsAt(int charIndex)
    {
        if (_fullText.Length == 0) return (0, 0);
        int idx = Math.Clamp(charIndex, 0, _fullText.Length - 1);
        static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';
        if (IsWordChar(_fullText[idx]))
        {
            int s = idx;
            while (s > 0 && IsWordChar(_fullText[s - 1])) s--;
            int e = idx + 1;
            while (e < _fullText.Length && IsWordChar(_fullText[e])) e++;
            return (s, e);
        }
        if (char.IsWhiteSpace(_fullText[idx]))
        {
            int s = idx;
            while (s > 0 && char.IsWhiteSpace(_fullText[s - 1])) s--;
            int e = idx + 1;
            while (e < _fullText.Length && char.IsWhiteSpace(_fullText[e])) e++;
            return (s, e);
        }
        return (idx, idx + 1);
    }

    private void ApplyGranularSelection(int current)
    {
        switch (_selGranularity)
        {
            case SelectionGranularity.Word:
            {
                var (wStart, wEnd) = GetWordBoundsAt(current);
                SetSelection(Math.Min(_selAnchorWordStart, wStart), Math.Max(_selAnchorWordEnd, wEnd));
                break;
            }
            case SelectionGranularity.Paragraph:
                SetSelection(0, _fullText.Length);
                break;
            default:
                SetSelection(_selAnchor, current);
                break;
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (ExternalSelectionManaged) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;

        SelectionStarted?.Invoke();
        Focus();
        _pressPoint = e.GetPosition(this);
        _selAnchor = HitTestCharIndex(_pressPoint);

        if (e.ClickCount >= 3)
        {
            _selGranularity = SelectionGranularity.Paragraph;
            SetSelection(0, _fullText.Length);
            e.Handled = true;
        }
        else if (e.ClickCount == 2)
        {
            _selGranularity = SelectionGranularity.Word;
            (_selAnchorWordStart, _selAnchorWordEnd) = GetWordBoundsAt(_selAnchor);
            SetSelection(_selAnchorWordStart, _selAnchorWordEnd);
            e.Handled = true;
        }
        else
        {
            _selGranularity = SelectionGranularity.Char;
            SetSelection(_selAnchor, _selAnchor);
        }

        _isSelecting = true;
        e.Pointer.Capture(this);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var pos = e.GetPosition(this);

        if (ExternalSelectionManaged)
        {
            UpdateHoverCursor(pos);
            return;
        }

        if (!_isSelecting || _selAnchor < 0)
        {
            UpdateHoverCursor(pos);
            return;
        }

        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _isSelecting = false;
            if (ReferenceEquals(e.Pointer.Captured, this))
                e.Pointer.Capture(null);
            return;
        }

        int current = HitTestCharIndex(pos);
        ApplyGranularSelection(current);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (ExternalSelectionManaged) return;
        if (_isSelecting)
        {
            var pos = e.GetPosition(this);
            int current = HitTestCharIndex(pos);
            ApplyGranularSelection(current);
            _isSelecting = false;
            bool wasMultiClick = _selGranularity != SelectionGranularity.Char;
            _selGranularity = SelectionGranularity.Char;
            if (ReferenceEquals(e.Pointer.Captured, this))
                e.Pointer.Capture(null);

            if (!wasMultiClick && !HasSelection && _linkSpans.Count > 0)
            {
                double dx = pos.X - _pressPoint.X;
                double dy = pos.Y - _pressPoint.Y;
                if (dx * dx + dy * dy <= 25.0)
                {
                    int strictIdx = HitTestCharIndexStrict(pos);
                    var link = strictIdx >= 0 ? FindLinkAt(strictIdx) : null;
                    if (link.HasValue)
                    {
                        LinkClicked?.Invoke(link.Value.Href, link.Value.IsFootnoteRef, pos);
                        e.Handled = true;
                        return;
                    }
                }
            }
            if (wasMultiClick)
                e.Handled = true;
            SelectionCompleted?.Invoke();
        }
    }

    private void UpdateHoverCursor(Point pos)
    {
        if (_linkSpans.Count == 0) return;
        int idx = HitTestCharIndexStrict(pos);
        var link = idx >= 0 ? FindLinkAt(idx) : null;
        if (link.HasValue)
        {
            if (!ReferenceEquals(Cursor, HandCursor))
                Cursor = HandCursor;
            string? tip = EpubHtmlParser.IsExternalUrl(link.Value.Href) ? link.Value.Href : null;
            if (_lastHoverUrl != tip)
            {
                ToolTip.SetTip(this, tip);
                _lastHoverUrl = tip;
            }
        }
        else
        {
            if (!ReferenceEquals(Cursor, IbeamCursor))
                Cursor = IbeamCursor;
            if (_lastHoverUrl is not null)
            {
                ToolTip.SetTip(this, null);
                _lastHoverUrl = null;
            }
        }
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_isSelecting)
        {
            _isSelecting = false;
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

        bool isDarkPage = _pageBgColor.HasValue && EpubContrastHelper.RelativeLuminance(_pageBgColor.Value) < 0.35;
        if (_ttsActive && _composedLines.Count > 0)
        {
            // Line band (animated between lines) + accent marker in the left gutter, clamped to visible clipping bounds.
            var band = CurrentAnimatedBand(w);
            if (band is { } b)
            {
                double gutter = GetAvailableLeftGutter();
                var (clampedBand, marker) = ComputeTtsLineVisuals(b, w, gutter);
                context.DrawRectangle(isDarkPage ? TtsLineBrushDark : TtsLineBrushLight, null, clampedBand, 5, 5);
                context.DrawRectangle(isDarkPage ? TtsMarkerBrushDark : TtsMarkerBrushLight, null, marker, 1.75, 1.75);

                if (_ttsBandFrom is not null &&
                    Environment.TickCount64 - _ttsBandAnimStartTicks < TtsBandAnimMs)
                {
                    TopLevel.GetTopLevel(this)?.RequestAnimationFrame(_ => InvalidateVisual());
                }
            }
        }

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

            if (_ttsActive && _ttsShowWord && _ttsWordLength > 0)
                DrawCharRangeHighlight(context, line, _ttsWordStart, _ttsWordStart + _ttsWordLength,
                    isDarkPage ? TtsWordBrushDark : TtsWordBrushLight, rounded: true);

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

        // Fade the text that has already been read (drawn over the glyphs with the page colour).
        if (_ttsActive && _ttsDimRead && _ttsWordStart > 0 && _pageBgColor is { } pageBg)
        {
            IBrush fade = GetCachedBrush(Color.FromArgb(isDarkPage ? (byte)120 : (byte)105, pageBg.R, pageBg.G, pageBg.B));
            foreach (var line in _composedLines)
            {
                if (line.StartChar >= _ttsWordStart) break;
                DrawCharRangeHighlight(context, line, 0, _ttsWordStart, fade);
            }
        }
    }

    internal static (Rect Band, Rect Marker) ComputeTtsLineVisuals(Rect lineBounds, double width, double availableLeftGutter)
    {
        double gutter = Math.Max(0, availableLeftGutter);
        double leftLimit = -gutter;
        double bandLeft;
        double markerLeft;
        if (gutter >= 13.0)
        {
            bandLeft = -6.0;
            markerLeft = -13.0;
        }
        else if (gutter >= 4.0)
        {
            bandLeft = Math.Clamp(leftLimit + 4.5, -6.0, 0.0);
            markerLeft = Math.Max(leftLimit, bandLeft - 7.0);
        }
        else
        {
            bandLeft = 0.0;
            markerLeft = 0.0;
        }

        double rightEdge = Math.Max(bandLeft, width + (gutter >= 4.0 ? 4.0 : 0.0));
        var band = new Rect(bandLeft, lineBounds.Y, rightEdge - bandLeft, lineBounds.Height);
        var marker = new Rect(markerLeft, lineBounds.Y + lineBounds.Height * 0.15, 3.5, lineBounds.Height * 0.7);
        return (band, marker);
    }

    private double GetAvailableLeftGutter()
    {
        Visual? current = this.GetVisualParent();
        while (current is not null)
        {
            if (current is ScrollContentPresenter || current.ClipToBounds)
            {
                var pt = this.TranslatePoint(new Point(0, 0), current);
                if (pt.HasValue)
                    return Math.Max(0, pt.Value.X);
                break;
            }
            current = current.GetVisualParent();
        }
        return 16.0;
    }

    private static readonly IBrush TtsLineBrushLight = new ImmutableSolidColorBrush(Color.FromArgb(46, 109, 79, 230));
    private static readonly IBrush TtsLineBrushDark = new ImmutableSolidColorBrush(Color.FromArgb(52, 167, 139, 250));
    private static readonly IBrush TtsMarkerBrushLight = new ImmutableSolidColorBrush(Color.FromArgb(235, 109, 79, 230));
    private static readonly IBrush TtsMarkerBrushDark = new ImmutableSolidColorBrush(Color.FromArgb(235, 180, 156, 255));
    private static readonly IBrush TtsWordBrushLight = new ImmutableSolidColorBrush(Color.FromArgb(120, 255, 196, 61));
    private static readonly IBrush TtsWordBrushDark = new ImmutableSolidColorBrush(Color.FromArgb(110, 255, 200, 87));

    private static void DrawCharRangeHighlight(
        DrawingContext context,
        ComposedLine line,
        int rangeStart,
        int rangeEnd,
        IBrush brush,
        bool rounded = false)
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
            var (lo, hi) = NormalizeHighlightSpan(x1, x2);
            rectLeft = rectLeft.HasValue ? Math.Min(rectLeft.Value, lo) : lo;
            rectRight = Math.Max(rectRight, hi);
        }

        if (rectLeft.HasValue && rectRight > rectLeft.Value)
        {
            if (rounded)
                context.DrawRectangle(brush, null, new Rect(rectLeft.Value - 2, line.Y + 1, rectRight - rectLeft.Value + 4, Math.Max(1, line.Height - 2)), 4, 4);
            else
                context.FillRectangle(brush, new Rect(rectLeft.Value, line.Y, rectRight - rectLeft.Value, line.Height));
        }
    }

    public void Dispose() => DisposeCachedLayouts();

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
