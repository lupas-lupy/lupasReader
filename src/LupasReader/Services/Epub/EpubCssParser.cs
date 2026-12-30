using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Avalonia.Media;

namespace LupasReader.Services.Epub;

public enum EpubTextAlign
{
    Inherit,
    Left,
    Center,
    Right,
    Justify
}

public sealed record EpubBlockStyle(
    EpubTextAlign TextAlign = EpubTextAlign.Inherit,
    double? TextIndentEm = null,
    double? MarginTopPx = null,
    double? MarginBottomPx = null,
    double? MarginLeftPx = null,
    double? MarginRightPx = null,
    double? PaddingTopPx = null,
    double? PaddingBottomPx = null,
    double? PaddingLeftPx = null,
    double? PaddingRightPx = null,
    string? ColorHex = null,
    string? BackgroundHex = null,
    string? BorderColorHex = null,
    double? BorderTopPx = null,
    double? BorderRightPx = null,
    double? BorderBottomPx = null,
    double? BorderLeftPx = null,
    double? BorderRadiusPx = null,
    double? FontScale = null)
{
    public bool HasBoxDecoration =>
        !string.IsNullOrEmpty(BackgroundHex) ||
        (BorderTopPx is > 0) ||
        (BorderRightPx is > 0) ||
        (BorderBottomPx is > 0) ||
        (BorderLeftPx is > 0);
}

public sealed record EpubInlineStyle(
    string? ColorHex = null,
    string? BackgroundHex = null,
    bool? Bold = null,
    bool? Italic = null,
    bool? Underline = null,
    bool? Strikethrough = null,
    bool? SmallCaps = null,
    double? FontScale = null);

public sealed partial class EpubStylesheet
{
    private sealed record SimpleSelector(string? Tag, string? Id, string[] Classes)
    {
        public int Specificity =>
            (Id is not null ? 100 : 0) +
            (Classes.Length * 10) +
            (Tag is not null ? 1 : 0);

        public bool Matches(XElement el)
        {
            if (Tag is not null && !el.Name.LocalName.Equals(Tag, StringComparison.OrdinalIgnoreCase))
                return false;

            if (Id is not null)
            {
                var elId = el.Attribute("id")?.Value?.Trim();
                if (!string.Equals(elId, Id, StringComparison.OrdinalIgnoreCase))
                    return false;
            }

            if (Classes.Length > 0)
            {
                var classAttr = el.Attribute("class")?.Value;
                if (string.IsNullOrWhiteSpace(classAttr)) return false;
                var elClasses = classAttr.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                foreach (var req in Classes)
                {
                    bool found = false;
                    foreach (var ec in elClasses)
                    {
                        if (string.Equals(ec, req, StringComparison.OrdinalIgnoreCase))
                        {
                            found = true;
                            break;
                        }
                    }
                    if (!found) return false;
                }
            }

            return Tag is not null || Id is not null || Classes.Length > 0;
        }
    }

    private sealed record CssRule(
        SimpleSelector? Ancestor,
        SimpleSelector Target,
        int Order,
        List<(string Prop, string Value, bool Important)> Declarations)
    {
        public int Specificity => (Ancestor?.Specificity ?? 0) + Target.Specificity;

        public bool Matches(XElement el, IReadOnlyList<XElement> ancestors)
        {
            if (!Target.Matches(el)) return false;
            if (Ancestor is null) return true;

            for (int i = ancestors.Count - 1; i >= 0; i--)
            {
                if (Ancestor.Matches(ancestors[i]))
                    return true;
            }
            return false;
        }
    }

    private static readonly Dictionary<string, string> NamedColors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["black"] = "#000000",
        ["white"] = "#FFFFFF",
        ["red"] = "#CC0000",
        ["darkred"] = "#8B0000",
        ["crimson"] = "#DC143C",
        ["maroon"] = "#800000",
        ["blue"] = "#0055CC",
        ["darkblue"] = "#00008B",
        ["navy"] = "#000080",
        ["royalblue"] = "#4169E1",
        ["steelblue"] = "#4682B4",
        ["green"] = "#008000",
        ["darkgreen"] = "#006400",
        ["olive"] = "#808000",
        ["teal"] = "#008080",
        ["gray"] = "#808080",
        ["grey"] = "#808080",
        ["darkgray"] = "#A9A9A9",
        ["darkgrey"] = "#A9A9A9",
        ["lightgray"] = "#D3D3D3",
        ["lightgrey"] = "#D3D3D3",
        ["dimgray"] = "#696969",
        ["dimgrey"] = "#696969",
        ["silver"] = "#C0C0C0",
        ["orange"] = "#E67E00",
        ["brown"] = "#8B4513",
        ["purple"] = "#800080",
        ["indigo"] = "#4B0082",
        ["gold"] = "#D4AF37",
        ["yellow"] = "#FFFF00",
        ["beige"] = "#F5F5DC",
        ["ivory"] = "#FFFFF0",
        ["linen"] = "#FAF0E6",
        ["whitesmoke"] = "#F5F5F5",
        ["aliceblue"] = "#F0F8FF",
        ["ghostwhite"] = "#F8F8FF",
        ["cornsilk"] = "#FFF8DC",
        ["bisque"] = "#FFE4C4",
        ["tan"] = "#D2B48C",
        ["slate"] = "#708090",
        ["slategray"] = "#708090",
        ["charcoal"] = "#36454F"
    };

    private readonly List<CssRule> _rules = [];

    public static EpubStylesheet Empty { get; } = new();

    public bool IsEmpty => _rules.Count == 0;

    public static EpubStylesheet Parse(string? css)
    {
        var sheet = new EpubStylesheet();
        sheet.MergeFrom(css);
        return sheet;
    }

    public void MergeFrom(string? css)
    {
        if (string.IsNullOrWhiteSpace(css)) return;

        string cleaned = CssCommentRegex().Replace(css, "");
        cleaned = StripAtRules(cleaned);

        int order = _rules.Count;
        foreach (Match m in RuleBlockRegex().Matches(cleaned))
        {
            string selectorGroup = m.Groups[1].Value.Trim();
            string body = m.Groups[2].Value;
            if (string.IsNullOrWhiteSpace(selectorGroup) || string.IsNullOrWhiteSpace(body))
                continue;

            var declarations = ParseDeclarationList(body);
            if (declarations.Count == 0) continue;

            foreach (var rawSel in selectorGroup.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                var parsed = ParseSelector(rawSel.Trim());
                if (parsed is not null)
                    _rules.Add(new CssRule(parsed.Value.Ancestor, parsed.Value.Target, order++, declarations));
            }
        }
    }

    private static string StripAtRules(string css)
    {
        var sb = new System.Text.StringBuilder(css.Length);
        int i = 0;
        char quote = '\0';
        while (i < css.Length)
        {
            char ch = css[i];
            if (quote != '\0')
            {
                sb.Append(ch);
                if (ch == '\\' && i + 1 < css.Length)
                {
                    sb.Append(css[i + 1]);
                    i += 2;
                    continue;
                }
                if (ch == quote) quote = '\0';
                i++;
                continue;
            }

            if (ch is '"' or '\'')
            {
                quote = ch;
                sb.Append(ch);
                i++;
                continue;
            }

            if (ch == '@')
            {
                int ruleStart = i;
                char q = '\0';
                while (i < css.Length)
                {
                    char c = css[i];
                    if (q != '\0')
                    {
                        if (c == '\\' && i + 1 < css.Length) { i += 2; continue; }
                        if (c == q) q = '\0';
                        i++;
                        continue;
                    }
                    if (c is '"' or '\'') { q = c; i++; continue; }
                    if (c is '{' or ';') break;
                    i++;
                }

                if (i < css.Length && css[i] == ';')
                {
                    i++;
                    continue;
                }

                if (i < css.Length && css[i] == '{')
                {
                    string prelude = css[ruleStart..i].Trim();
                    int bodyStart = i + 1;
                    int depth = 1;
                    i++;
                    q = '\0';
                    while (i < css.Length && depth > 0)
                    {
                        char c = css[i];
                        if (q != '\0')
                        {
                            if (c == '\\' && i + 1 < css.Length) { i += 2; continue; }
                            if (c == q) q = '\0';
                            i++;
                            continue;
                        }
                        if (c is '"' or '\'') { q = c; i++; continue; }
                        if (c == '{') depth++;
                        else if (c == '}') depth--;
                        i++;
                    }
                    int bodyEnd = Math.Max(bodyStart, i - 1);
                    if (IsUnwrappableMediaRule(prelude))
                    {
                        sb.Append(StripAtRules(css[bodyStart..bodyEnd]));
                    }
                    continue;
                }
            }
            else
            {
                sb.Append(ch);
                i++;
            }
        }
        return sb.ToString();
    }

    private static bool IsUnwrappableMediaRule(string prelude)
    {
        if (!prelude.StartsWith("@media", StringComparison.OrdinalIgnoreCase))
            return false;
        string query = prelude[6..].Trim();
        return query.Equals("all", StringComparison.OrdinalIgnoreCase) ||
               query.Equals("screen", StringComparison.OrdinalIgnoreCase) ||
               query.Equals("only screen", StringComparison.OrdinalIgnoreCase);
    }

    private static (SimpleSelector? Ancestor, SimpleSelector Target)? ParseSelector(string sel)
    {
        if (string.IsNullOrWhiteSpace(sel)) return null;
        // Strip pseudo-classes / pseudo-elements we don't model
        if (sel.Contains(':') || sel.Contains('[') || sel.Contains('+') || sel.Contains('~'))
            return null;

        sel = sel.Replace('>', ' ');
        var parts = sel.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts.Length > 2) return null;

        if (parts.Length == 1)
        {
            var target = ParseSimpleSelector(parts[0]);
            return target is null ? null : (null, target);
        }
        else
        {
            var anc = ParseSimpleSelector(parts[0]);
            var target = ParseSimpleSelector(parts[1]);
            return anc is null || target is null ? null : (anc, target);
        }
    }

    private static SimpleSelector? ParseSimpleSelector(string part)
    {
        if (string.IsNullOrWhiteSpace(part) || part == "*") return null;

        string? tag = null;
        string? id = null;
        var classes = new List<string>();

        int i = 0;
        if (part[0] != '.' && part[0] != '#')
        {
            int start = 0;
            while (i < part.Length && part[i] != '.' && part[i] != '#') i++;
            tag = part[start..i].Trim();
            if (string.IsNullOrEmpty(tag)) tag = null;
        }

        while (i < part.Length)
        {
            char kind = part[i++];
            int start = i;
            while (i < part.Length && part[i] != '.' && part[i] != '#') i++;
            string token = part[start..i].Trim();
            if (string.IsNullOrEmpty(token)) continue;
            if (kind == '#') id = token;
            else if (kind == '.') classes.Add(token);
        }

        if (tag is null && id is null && classes.Count == 0)
            return null;

        return new SimpleSelector(tag, id, classes.ToArray());
    }

    internal static List<(string Prop, string Value, bool Important)> ParseDeclarationList(string body)
    {
        var list = new List<(string Prop, string Value, bool Important)>();
        foreach (var raw in SplitDeclarations(body))
        {
            int colon = raw.IndexOf(':');
            if (colon <= 0) continue;
            string prop = raw[..colon].Trim().ToLowerInvariant();
            string val = raw[(colon + 1)..].Trim();
            if (string.IsNullOrEmpty(prop) || string.IsNullOrEmpty(val)) continue;
            bool important = false;
            if (val.EndsWith("!important", StringComparison.OrdinalIgnoreCase))
            {
                important = true;
                val = val[..^"!important".Length].Trim();
            }
            if (string.IsNullOrEmpty(val)) continue;
            list.Add((prop, val, important));
        }
        return list;
    }

    public static Dictionary<string, string> ParseDeclarations(string body)
    {
        var map = new Dictionary<string, (string Value, bool Important)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (prop, val, important) in ParseDeclarationList(body))
        {
            if (!map.TryGetValue(prop, out var existing) || important || !existing.Important)
                map[prop] = (val, important);
        }
        var result = new Dictionary<string, string>(map.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var kv in map)
            result[kv.Key] = kv.Value.Value;
        return result;
    }

    private static List<string> SplitDeclarations(string body)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(body))
            return result;

        int start = 0;
        char quote = '\0';
        int parenDepth = 0;

        for (int i = 0; i < body.Length; i++)
        {
            char c = body[i];
            if (quote != '\0')
            {
                if (c == '\\' && i + 1 < body.Length)
                {
                    i++;
                    continue;
                }
                if (c == quote)
                    quote = '\0';
                continue;
            }

            if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (c == '(')
            {
                parenDepth++;
            }
            else if (c == ')' && parenDepth > 0)
            {
                parenDepth--;
            }
            else if (c == ';' && parenDepth == 0)
            {
                string part = body[start..i];
                if (!string.IsNullOrWhiteSpace(part))
                    result.Add(part);
                start = i + 1;
            }
        }

        if (start < body.Length)
        {
            string tail = body[start..];
            if (!string.IsNullOrWhiteSpace(tail))
                result.Add(tail);
        }

        return result;
    }

    private static void ApplyDeclarationExpanded(
        Dictionary<string, (string Value, bool Important)> target,
        string prop,
        string val,
        bool important)
    {
        void SetProp(string key, string value)
        {
            if (!target.TryGetValue(key, out var existing) || important || !existing.Important)
                target[key] = (value, important);
        }

        switch (prop)
        {
            case "margin":
                if (TryParseBoxLengths(val, out var mt, out var mr, out var mb, out var ml))
                {
                    SetProp("margin-top", $"{mt.ToString(CultureInfo.InvariantCulture)}px");
                    SetProp("margin-right", $"{mr.ToString(CultureInfo.InvariantCulture)}px");
                    SetProp("margin-bottom", $"{mb.ToString(CultureInfo.InvariantCulture)}px");
                    SetProp("margin-left", $"{ml.ToString(CultureInfo.InvariantCulture)}px");
                }
                break;

            case "padding":
                if (TryParseBoxLengths(val, out var pt, out var pr, out var pb, out var pl))
                {
                    SetProp("padding-top", $"{pt.ToString(CultureInfo.InvariantCulture)}px");
                    SetProp("padding-right", $"{pr.ToString(CultureInfo.InvariantCulture)}px");
                    SetProp("padding-bottom", $"{pb.ToString(CultureInfo.InvariantCulture)}px");
                    SetProp("padding-left", $"{pl.ToString(CultureInfo.InvariantCulture)}px");
                }
                break;

            case "border":
                if (TryParseBorderShorthand(val, out _, out var bc))
                {
                    SetProp("border-top", val);
                    SetProp("border-right", val);
                    SetProp("border-bottom", val);
                    SetProp("border-left", val);
                    if (bc is not null)
                        SetProp("border-color", bc);
                }
                break;

            case "background":
            {
                if (TryNormalizeColor(val, out var bg))
                {
                    SetProp("background-color", bg);
                }
                else
                {
                    var tokens = SplitCssTokensRespectingParens(val);
                    if (tokens.Count > 0 && TryNormalizeColor(tokens[0], out bg))
                        SetProp("background-color", bg);
                }
                break;
            }

            default:
                SetProp(prop, val);
                break;
        }
    }

    public Dictionary<string, string> ResolveElementDeclarations(XElement el, IReadOnlyList<XElement> ancestors)
    {
        var merged = new Dictionary<string, (string Value, bool Important)>(StringComparer.OrdinalIgnoreCase);

        if (_rules.Count > 0)
        {
            var matched = new List<CssRule>();
            foreach (var rule in _rules)
            {
                if (rule.Matches(el, ancestors))
                    matched.Add(rule);
            }

            matched.Sort(static (a, b) =>
            {
                int c = a.Specificity.CompareTo(b.Specificity);
                return c != 0 ? c : a.Order.CompareTo(b.Order);
            });

            foreach (var rule in matched)
            {
                foreach (var (prop, val, important) in rule.Declarations)
                    ApplyDeclarationExpanded(merged, prop, val, important);
            }
        }

        var inlineStyle = el.Attribute("style")?.Value;
        if (!string.IsNullOrWhiteSpace(inlineStyle))
        {
            foreach (var (prop, val, important) in ParseDeclarationList(inlineStyle))
                ApplyDeclarationExpanded(merged, prop, val, important);
        }

        var result = new Dictionary<string, string>(merged.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var kv in merged)
            result[kv.Key] = kv.Value.Value;
        return result;
    }

    public static EpubBlockStyle? BuildBlockStyle(Dictionary<string, string> decls, EpubBlockStyle? inheritedBox = null)
    {
        if (decls.Count == 0 && inheritedBox is null) return null;

        var align = inheritedBox?.TextAlign ?? EpubTextAlign.Inherit;
        double? textIndentEm = null;
        double? mTop = null, mRight = null, mBottom = null, mLeft = null;
        double? pTop = inheritedBox?.PaddingTopPx, pRight = inheritedBox?.PaddingRightPx, pBottom = inheritedBox?.PaddingBottomPx, pLeft = inheritedBox?.PaddingLeftPx;
        string? colorHex = inheritedBox?.ColorHex;
        string? bgHex = inheritedBox?.BackgroundHex;
        string? borderColorHex = inheritedBox?.BorderColorHex;
        double? bTop = inheritedBox?.BorderTopPx, bRight = inheritedBox?.BorderRightPx, bBottom = inheritedBox?.BorderBottomPx, bLeft = inheritedBox?.BorderLeftPx;
        double? radius = inheritedBox?.BorderRadiusPx;
        double? fontScale = inheritedBox?.FontScale;

        bool any = inheritedBox is not null;

        foreach (var (prop, val) in decls)
        {
            switch (prop)
            {
                case "text-align":
                    var parsedAlign = ParseTextAlign(val);
                    if (parsedAlign != EpubTextAlign.Inherit) { align = parsedAlign; any = true; }
                    break;

                case "text-indent":
                    if (TryParseEm(val, out double indentEm))
                    {
                        textIndentEm = Math.Clamp(indentEm, 0, 5.0);
                        any = true;
                    }
                    break;

                case "color":
                    if (TryNormalizeColor(val, out var fg)) { colorHex = fg; any = true; }
                    break;

                case "background-color":
                    if (TryNormalizeColor(val, out var bg)) { bgHex = bg; any = true; }
                    break;

                case "background":
                {
                    if (TryNormalizeColor(val, out var bg2))
                    {
                        bgHex = bg2; any = true;
                    }
                    else
                    {
                        var bgTokens = SplitCssTokensRespectingParens(val);
                        if (bgTokens.Count > 0 && TryNormalizeColor(bgTokens[0], out bg2))
                        {
                            bgHex = bg2; any = true;
                        }
                    }
                    break;
                }

                case "margin":
                    if (TryParseBoxLengths(val, out var mt, out var mr, out var mb, out var ml))
                    {
                        mTop = mt; mRight = mr; mBottom = mb; mLeft = ml;
                        any = true;
                    }
                    break;
                case "margin-top": if (TryParsePx(val, out double vmt)) { mTop = Math.Clamp(vmt, 0, 120); any = true; } break;
                case "margin-right": if (TryParsePx(val, out double vmr)) { mRight = Math.Clamp(vmr, 0, 120); any = true; } break;
                case "margin-bottom": if (TryParsePx(val, out double vmb)) { mBottom = Math.Clamp(vmb, 0, 120); any = true; } break;
                case "margin-left": if (TryParsePx(val, out double vml)) { mLeft = Math.Clamp(vml, 0, 120); any = true; } break;

                case "padding":
                    if (TryParseBoxLengths(val, out var pt, out var pr, out var pb, out var pl))
                    {
                        pTop = Math.Clamp(pt, 0, 120);
                        pRight = Math.Clamp(pr, 0, 120);
                        pBottom = Math.Clamp(pb, 0, 120);
                        pLeft = Math.Clamp(pl, 0, 120);
                        any = true;
                    }
                    break;
                case "padding-top": if (TryParsePx(val, out double vpt)) { pTop = Math.Clamp(vpt, 0, 120); any = true; } break;
                case "padding-right": if (TryParsePx(val, out double vpr)) { pRight = Math.Clamp(vpr, 0, 120); any = true; } break;
                case "padding-bottom": if (TryParsePx(val, out double vpb)) { pBottom = Math.Clamp(vpb, 0, 120); any = true; } break;
                case "padding-left": if (TryParsePx(val, out double vpl)) { pLeft = Math.Clamp(vpl, 0, 120); any = true; } break;

                case "border":
                    if (TryParseBorderShorthand(val, out double bw, out var bc))
                    {
                        bTop = bRight = bBottom = bLeft = bw;
                        if (bc is not null) borderColorHex = bc;
                        any = true;
                    }
                    break;
                case "border-top":
                    if (TryParseBorderShorthand(val, out double bwt, out var bct)) { bTop = bwt; if (bct is not null) borderColorHex = bct; any = true; }
                    break;
                case "border-right":
                    if (TryParseBorderShorthand(val, out double bwr, out var bcr)) { bRight = bwr; if (bcr is not null) borderColorHex = bcr; any = true; }
                    break;
                case "border-bottom":
                    if (TryParseBorderShorthand(val, out double bwb, out var bcb)) { bBottom = bwb; if (bcb is not null) borderColorHex = bcb; any = true; }
                    break;
                case "border-left":
                    if (TryParseBorderShorthand(val, out double bwl, out var bcl)) { bLeft = bwl; if (bcl is not null) borderColorHex = bcl; any = true; }
                    break;
                case "border-color":
                    if (TryNormalizeColor(val, out var bcol)) { borderColorHex = bcol; any = true; }
                    break;
                case "border-radius":
                    if (TryParsePx(val, out double br)) { radius = Math.Clamp(br, 0, 24); any = true; }
                    break;

                case "font-size":
                    if (TryParseFontScale(val, out double fs)) { fontScale = Math.Clamp(fs, 0.75, 2.0); any = true; }
                    break;
            }
        }

        if (!any) return null;

        return new EpubBlockStyle(
            TextAlign: align,
            TextIndentEm: textIndentEm,
            MarginTopPx: mTop,
            MarginBottomPx: mBottom,
            MarginLeftPx: mLeft,
            MarginRightPx: mRight,
            PaddingTopPx: pTop,
            PaddingBottomPx: pBottom,
            PaddingLeftPx: pLeft,
            PaddingRightPx: pRight,
            ColorHex: colorHex,
            BackgroundHex: bgHex,
            BorderColorHex: borderColorHex,
            BorderTopPx: bTop,
            BorderRightPx: bRight,
            BorderBottomPx: bBottom,
            BorderLeftPx: bLeft,
            BorderRadiusPx: radius,
            FontScale: fontScale);
    }

    public static EpubInlineStyle BuildInlineStyle(Dictionary<string, string> decls)
    {
        string? colorHex = null;
        string? bgHex = null;
        bool? bold = null;
        bool? italic = null;
        bool? underline = null;
        bool? strikethrough = null;
        bool? smallCaps = null;
        double? fontScale = null;

        foreach (var (prop, val) in decls)
        {
            switch (prop)
            {
                case "color":
                    if (TryNormalizeColor(val, out var fg)) colorHex = fg;
                    break;
                case "background-color":
                    if (TryNormalizeColor(val, out var bg)) bgHex = bg;
                    break;
                case "background":
                {
                    if (TryNormalizeColor(val, out var bg2))
                    {
                        bgHex = bg2;
                    }
                    else
                    {
                        var bgTokens = SplitCssTokensRespectingParens(val);
                        if (bgTokens.Count > 0 && TryNormalizeColor(bgTokens[0], out bg2))
                            bgHex = bg2;
                    }
                    break;
                }
                case "font-weight":
                    if (val.Equals("bold", StringComparison.OrdinalIgnoreCase) ||
                        val.Equals("bolder", StringComparison.OrdinalIgnoreCase) ||
                        (int.TryParse(val, out int fw) && fw >= 600))
                        bold = true;
                    else if (val.Equals("normal", StringComparison.OrdinalIgnoreCase) ||
                             (int.TryParse(val, out int fw2) && fw2 < 600))
                        bold = false;
                    break;
                case "font-style":
                    if (val.Equals("italic", StringComparison.OrdinalIgnoreCase) ||
                        val.Equals("oblique", StringComparison.OrdinalIgnoreCase))
                        italic = true;
                    else if (val.Equals("normal", StringComparison.OrdinalIgnoreCase))
                        italic = false;
                    break;
                case "text-decoration":
                case "text-decoration-line":
                    if (val.Contains("underline", StringComparison.OrdinalIgnoreCase)) underline = true;
                    if (val.Contains("line-through", StringComparison.OrdinalIgnoreCase)) strikethrough = true;
                    if (val.Equals("none", StringComparison.OrdinalIgnoreCase)) { underline = false; strikethrough = false; }
                    break;
                case "font-variant":
                    if (val.Contains("small-caps", StringComparison.OrdinalIgnoreCase)) smallCaps = true;
                    break;
                case "font-size":
                    if (TryParseFontScale(val, out double fs)) fontScale = Math.Clamp(fs, 0.75, 2.0);
                    break;
            }
        }

        return new EpubInlineStyle(colorHex, bgHex, bold, italic, underline, strikethrough, smallCaps, fontScale);
    }

    private static EpubTextAlign ParseTextAlign(string val) => val.Trim().ToLowerInvariant() switch
    {
        "left" or "start" => EpubTextAlign.Left,
        "center" => EpubTextAlign.Center,
        "right" or "end" => EpubTextAlign.Right,
        "justify" => EpubTextAlign.Justify,
        _ => EpubTextAlign.Inherit
    };

    private static List<string> SplitCssTokensRespectingParens(string val)
    {
        var tokens = new List<string>();
        int start = -1;
        int parenDepth = 0;
        for (int i = 0; i < val.Length; i++)
        {
            char c = val[i];
            if (c == '(') parenDepth++;
            else if (c == ')' && parenDepth > 0) parenDepth--;

            if (char.IsWhiteSpace(c) && parenDepth == 0)
            {
                if (start >= 0)
                {
                    tokens.Add(val[start..i]);
                    start = -1;
                }
            }
            else if (start < 0)
            {
                start = i;
            }
        }
        if (start >= 0)
            tokens.Add(val[start..]);
        return tokens;
    }

    private static bool TryParseBorderShorthand(string val, out double widthPx, out string? colorHex)
    {
        widthPx = 0;
        colorHex = null;
        if (val.Contains("none", StringComparison.OrdinalIgnoreCase) ||
            val.Contains("hidden", StringComparison.OrdinalIgnoreCase))
        {
            widthPx = 0;
            return true;
        }

        var parts = SplitCssTokensRespectingParens(val);
        bool hasWidth = false;
        bool hasStyle = false;
        foreach (var part in parts)
        {
            if (part.Equals("thin", StringComparison.OrdinalIgnoreCase)) { widthPx = 1; hasWidth = true; }
            else if (part.Equals("medium", StringComparison.OrdinalIgnoreCase)) { widthPx = 2; hasWidth = true; }
            else if (part.Equals("thick", StringComparison.OrdinalIgnoreCase)) { widthPx = 3; hasWidth = true; }
            else if (part.Equals("solid", StringComparison.OrdinalIgnoreCase) ||
                     part.Equals("dashed", StringComparison.OrdinalIgnoreCase) ||
                     part.Equals("dotted", StringComparison.OrdinalIgnoreCase) ||
                     part.Equals("double", StringComparison.OrdinalIgnoreCase) ||
                     part.Equals("groove", StringComparison.OrdinalIgnoreCase) ||
                     part.Equals("ridge", StringComparison.OrdinalIgnoreCase) ||
                     part.Equals("inset", StringComparison.OrdinalIgnoreCase) ||
                     part.Equals("outset", StringComparison.OrdinalIgnoreCase))
            {
                hasStyle = true;
            }
            else if (TryParsePx(part, out double px) && px >= 0) { widthPx = Math.Clamp(px, 0, 12); hasWidth = true; }
            else if (TryNormalizeColor(part, out var col)) { colorHex = col; }
        }
        if (!hasWidth && hasStyle)
        {
            widthPx = 1;
            hasWidth = true;
        }
        return hasWidth || colorHex is not null;
    }

    private static bool TryParseBoxLengths(string val, out double top, out double right, out double bottom, out double left)
    {
        top = right = bottom = left = 0;
        var parts = val.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is < 1 or > 4) return false;

        var vals = new List<double>(parts.Length);
        foreach (var p in parts)
        {
            if (p.Equals("auto", StringComparison.OrdinalIgnoreCase))
            {
                vals.Add(0);
                continue;
            }
            if (!TryParsePx(p, out double px)) return false;
            vals.Add(Math.Clamp(px, 0, 120));
        }

        switch (vals.Count)
        {
            case 1: top = right = bottom = left = vals[0]; break;
            case 2: top = bottom = vals[0]; right = left = vals[1]; break;
            case 3: top = vals[0]; right = left = vals[1]; bottom = vals[2]; break;
            case 4: top = vals[0]; right = vals[1]; bottom = vals[2]; left = vals[3]; break;
        }
        return true;
    }

    private static bool TryParsePx(string val, out double px)
    {
        px = 0;
        val = val.Trim().ToLowerInvariant();
        if (val == "0") { px = 0; return true; }
        if (val.EndsWith("px", StringComparison.Ordinal))
            return double.TryParse(val[..^2], NumberStyles.Float, CultureInfo.InvariantCulture, out px);
        if (val.EndsWith("pt", StringComparison.Ordinal) &&
            double.TryParse(val[..^2], NumberStyles.Float, CultureInfo.InvariantCulture, out double pt))
        {
            px = pt * 1.333;
            return true;
        }
        if (val.EndsWith("rem", StringComparison.Ordinal) &&
            double.TryParse(val[..^3], NumberStyles.Float, CultureInfo.InvariantCulture, out double rem))
        {
            px = rem * 18.0;
            return true;
        }
        if (val.EndsWith("em", StringComparison.Ordinal) &&
            double.TryParse(val[..^2], NumberStyles.Float, CultureInfo.InvariantCulture, out double em))
        {
            px = em * 18.0;
            return true;
        }
        return false;
    }

    private static bool TryParseEm(string val, out double em)
    {
        em = 0;
        val = val.Trim().ToLowerInvariant();
        if (val == "0") { em = 0; return true; }
        if (val.EndsWith("rem", StringComparison.Ordinal))
            return double.TryParse(val[..^3], NumberStyles.Float, CultureInfo.InvariantCulture, out em);
        if (val.EndsWith("em", StringComparison.Ordinal))
            return double.TryParse(val[..^2], NumberStyles.Float, CultureInfo.InvariantCulture, out em);
        if (val.EndsWith("px", StringComparison.Ordinal) &&
            double.TryParse(val[..^2], NumberStyles.Float, CultureInfo.InvariantCulture, out double px))
        {
            em = px / 18.0;
            return true;
        }
        return false;
    }

    private static bool TryParseFontScale(string val, out double scale)
    {
        scale = 1.0;
        val = val.Trim().ToLowerInvariant();
        if (val.EndsWith('%') && double.TryParse(val[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out double pct))
        {
            scale = pct / 100.0;
            return true;
        }
        if (val.EndsWith("rem", StringComparison.Ordinal))
            return double.TryParse(val[..^3], NumberStyles.Float, CultureInfo.InvariantCulture, out scale);
        if (val.EndsWith("em", StringComparison.Ordinal))
            return double.TryParse(val[..^2], NumberStyles.Float, CultureInfo.InvariantCulture, out scale);
        return val switch
        {
            "small" or "x-small" => (scale = 0.85) > 0,
            "medium" => (scale = 1.0) > 0,
            "large" => (scale = 1.2) > 0,
            "x-large" => (scale = 1.4) > 0,
            "xx-large" => (scale = 1.6) > 0,
            _ => false
        };
    }

    public static bool TryNormalizeColor(string val, out string hex)
    {
        hex = "";
        if (string.IsNullOrWhiteSpace(val)) return false;
        val = val.Trim();

        if (val.Equals("transparent", StringComparison.OrdinalIgnoreCase) ||
            val.Equals("inherit", StringComparison.OrdinalIgnoreCase) ||
            val.Equals("initial", StringComparison.OrdinalIgnoreCase))
            return false;

        if (NamedColors.TryGetValue(val, out var named))
        {
            hex = named;
            return true;
        }

        if (val.StartsWith('#'))
        {
            if (val.Length == 4)
            {
                hex = $"#{val[1]}{val[1]}{val[2]}{val[2]}{val[3]}{val[3]}".ToUpperInvariant();
                return Color.TryParse(hex, out _);
            }
            if (val.Length == 7 && Color.TryParse(val, out _))
            {
                hex = val.ToUpperInvariant();
                return true;
            }
            return false;
        }

        var rgb = RgbRegex().Match(val);
        if (rgb.Success &&
            int.TryParse(rgb.Groups[1].Value, out int r) &&
            int.TryParse(rgb.Groups[2].Value, out int g) &&
            int.TryParse(rgb.Groups[3].Value, out int b))
        {
            if (rgb.Groups[4].Success &&
                double.TryParse(rgb.Groups[4].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double alpha) &&
                alpha <= 0.01)
            {
                return false;
            }
            r = Math.Clamp(r, 0, 255);
            g = Math.Clamp(g, 0, 255);
            b = Math.Clamp(b, 0, 255);
            hex = $"#{r:X2}{g:X2}{b:X2}";
            return true;
        }

        return false;
    }

    [GeneratedRegex(@"/\*[\s\S]*?\*/")]
    private static partial Regex CssCommentRegex();

    [GeneratedRegex(@"([^{}]+)\{([^{}]+)\}")]
    private static partial Regex RuleBlockRegex();

    [GeneratedRegex(@"^rgba?\(\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)(?:\s*,\s*(\d*\.?\d+))?\s*\)$", RegexOptions.IgnoreCase)]
    private static partial Regex RgbRegex();
}

public static class EpubContrastHelper
{
    public static double RelativeLuminance(Color c)
    {
        static double Lin(byte ch)
        {
            double s = ch / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
    }

    public static double ContrastRatio(Color a, Color b)
    {
        double la = RelativeLuminance(a);
        double lb = RelativeLuminance(b);
        double light = Math.Max(la, lb);
        double dark = Math.Min(la, lb);
        return (light + 0.05) / (dark + 0.05);
    }

    public static Color EnsureReadableForeground(Color fg, Color bg, double minRatio = 3.5)
    {
        if (ContrastRatio(fg, bg) >= minRatio)
            return fg;

        bool bgIsDark = RelativeLuminance(bg) < 0.35;
        Color target = bgIsDark ? Color.FromRgb(242, 242, 245) : Color.FromRgb(28, 28, 32);

        // Blend foreground toward light/dark anchor until contrast threshold is met
        for (int step = 1; step <= 10; step++)
        {
            double t = step / 10.0;
            var candidate = Color.FromRgb(
                (byte)Math.Round(fg.R + (target.R - fg.R) * t),
                (byte)Math.Round(fg.G + (target.G - fg.G) * t),
                (byte)Math.Round(fg.B + (target.B - fg.B) * t));
            if (ContrastRatio(candidate, bg) >= minRatio)
                return candidate;
        }
        return target;
    }

    public static Color AdaptBoxBackground(Color boxBg, Color pageBg)
    {
        double pageLum = RelativeLuminance(pageBg);
        double boxLum = RelativeLuminance(boxBg);

        // Dark theme + very light callout box -> softly darken while preserving hue tint
        if (pageLum < 0.25 && boxLum > 0.55)
        {
            return Color.FromArgb(
                220,
                (byte)Math.Round(pageBg.R * 0.72 + boxBg.R * 0.28),
                (byte)Math.Round(pageBg.G * 0.72 + boxBg.G * 0.28),
                (byte)Math.Round(pageBg.B * 0.72 + boxBg.B * 0.28));
        }

        // Light theme + very dark box -> softly lighten
        if (pageLum > 0.65 && boxLum < 0.15)
        {
            return Color.FromArgb(
                220,
                (byte)Math.Round(pageBg.R * 0.80 + boxBg.R * 0.20),
                (byte)Math.Round(pageBg.G * 0.80 + boxBg.G * 0.20),
                (byte)Math.Round(pageBg.B * 0.80 + boxBg.B * 0.20));
        }

        return boxBg;
    }
}
