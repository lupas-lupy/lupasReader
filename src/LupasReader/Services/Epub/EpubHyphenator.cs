using System.Collections.Concurrent;

namespace LupasReader.Services.Epub;

/// <summary>
/// Separación silábica ligera sin dependencias externas para los idiomas de la aplicación
/// (es, en, ca, fr, it, pt). Devuelve índices de corte válidos dentro de la palabra.
/// </summary>
public sealed class EpubHyphenator
{
    public const int MinLeft = 2;
    public const int MinRight = 3;
    public const int MinWordLength = 6;

    private static readonly ConcurrentDictionary<string, EpubHyphenator> Cache = new(StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> CommonInseparableClusters = new(StringComparer.Ordinal)
    {
        "bl", "br", "cl", "cr", "dr", "fl", "fr", "gl", "gr", "pl", "pr", "tr",
        "ch", "qu", "gu", "ph", "th", "sh", "kl", "kr"
    };

    private static readonly HashSet<string> EsInseparableClusters = new(CommonInseparableClusters, StringComparer.Ordinal) { "ll", "rr" };
    private static readonly HashSet<string> CaInseparableClusters = new(CommonInseparableClusters, StringComparer.Ordinal) { "ll" };
    private static readonly HashSet<string> FrItInseparableClusters = new(CommonInseparableClusters, StringComparer.Ordinal) { "gn" };
    private static readonly HashSet<string> PtInseparableClusters = new(CommonInseparableClusters, StringComparer.Ordinal) { "nh", "lh" };

    private static readonly string[] EnglishPrefixes =
    [
        "inter", "trans", "super", "under", "counter", "multi", "hyper", "micro",
        "anti", "auto", "over", "semi", "pre", "pro", "sub", "mis", "dis", "non",
        "con", "com", "ex", "un", "re", "de", "en"
    ];

    private static readonly string[] EnglishSuffixes =
    [
        "ation", "ition", "ement", "iness", "ables", "ibles", "ously", "ively",
        "tions", "sions", "ments", "lings", "fully", "ingly", "tion", "sion",
        "ment", "ness", "able", "ible", "ious", "eous", "ical", "less", "ship",
        "hood", "ward", "wise", "ized", "izing", "ated", "ating", "ing", "ful",
        "ous", "ive", "ent", "ant", "ary", "ery", "ory", "ism", "ist", "ity"
    ];

    // Curated Liang-style patterns for high-frequency English hyphenation cases
    private static readonly string[] EnglishPatterns =
    [
        ".an3", ".be3", ".de3", ".en3", ".ex3", ".in3", ".re3", ".un3",
        "1ba", "1be", "1bi", "1bo", "1bu",
        "1ca", "1ce", "1ci", "1co", "1cu",
        "1da", "1de", "1di", "1do", "1du",
        "1fa", "1fe", "1fi", "1fo", "1fu",
        "1ga", "1ge", "1gi", "1go", "1gu",
        "1la", "1le", "1li", "1lo", "1lu",
        "1ma", "1me", "1mi", "1mo", "1mu",
        "1na", "1ne", "1ni", "1no", "1nu",
        "1pa", "1pe", "1pi", "1po", "1pu",
        "1ra", "1re", "1ri", "1ro", "1ru",
        "1sa", "1se", "1si", "1so", "1su",
        "1ta", "1te", "1ti", "1to", "1tu",
        "1va", "1ve", "1vi", "1vo", "1vu",
        "2ch", "2sh", "2th", "2ph", "2gh", "2ck", "2ng", "2st", "2sp", "2sc",
        "2bl", "2br", "2cl", "2cr", "2dr", "2fl", "2fr", "2gl", "2gr", "2pl", "2pr", "2tr",
        "b1b", "c1c", "d1d", "f1f", "g1g", "l1l", "m1m", "n1n", "p1p", "r1r", "s1s", "t1t", "z1z",
        "3ti2on", "3si2on", "3ment", "3ness", "3able", "3ible", "3less", "3ful",
        "2ing.", "2ed.", "2er.", "2es.", "2ly.", "2al.",
        "n1c", "n1d", "n1g", "n1s", "n1t", "r1d", "r1m", "r1n", "r1s", "r1t", "l1d", "l1m", "l1t"
    ];

    public string Language { get; }

    private readonly bool _isEnglish;
    private readonly Dictionary<string, int[]> _patternMap;
    private readonly HashSet<string> _inseparableClusters;

    private EpubHyphenator(string language)
    {
        Language = language;
        _isEnglish = language == "en";
        _patternMap = _isEnglish ? BuildPatternMap(EnglishPatterns) : new Dictionary<string, int[]>(StringComparer.Ordinal);
        _inseparableClusters = language switch
        {
            "es" => EsInseparableClusters,
            "ca" => CaInseparableClusters,
            "fr" or "it" => FrItInseparableClusters,
            "pt" => PtInseparableClusters,
            _ => CommonInseparableClusters
        };
    }

    public static EpubHyphenator? GetForLanguage(string? languageCode)
    {
        string? normalized = NormalizeLanguage(languageCode);
        if (normalized is null)
            return null;
        return Cache.GetOrAdd(normalized, static lang => new EpubHyphenator(lang));
    }

    private static string? NormalizeLanguage(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        string baseCode = code.Trim().ToLowerInvariant().Split('-', '_', ' ', ';')[0];
        return baseCode switch
        {
            "es" or "spa" or "spanish" => "es",
            "ca" or "cat" or "catalan" => "ca",
            "fr" or "fra" or "fre" or "french" => "fr",
            "it" or "ita" or "italian" => "it",
            "pt" or "por" or "portuguese" => "pt",
            "en" or "eng" or "english" => "en",
            _ => null
        };
    }

    public int[] GetHyphenationPoints(string word)
    {
        if (string.IsNullOrEmpty(word))
            return [];

        int trimStart = 0;
        while (trimStart < word.Length && !char.IsLetter(word[trimStart]))
            trimStart++;
        int trimEnd = word.Length;
        while (trimEnd > trimStart && !char.IsLetter(word[trimEnd - 1]))
            trimEnd--;

        int coreLen = trimEnd - trimStart;
        if (coreLen < MinWordLength)
            return [];

        string core = word.Substring(trimStart, coreLen);
        foreach (char c in core)
        {
            if (!char.IsLetter(c))
                return [];
        }

        string lower = core.ToLowerInvariant();
        var rawPoints = _isEnglish
            ? ComputeEnglishPoints(lower)
            : ComputeRomancePoints(lower);

        if (rawPoints.Count == 0)
            return [];

        var filtered = new List<int>(rawPoints.Count);
        int maxIdx = coreLen - MinRight;
        foreach (int idx in rawPoints)
        {
            if (idx >= MinLeft && idx <= maxIdx && (filtered.Count == 0 || filtered[^1] != idx))
                filtered.Add(trimStart + idx);
        }
        return filtered.Count > 0 ? filtered.ToArray() : [];
    }

    private List<int> ComputeRomancePoints(string w)
    {
        var points = new List<int>();
        int len = w.Length;

        int i = 0;
        while (i < len)
        {
            // Find start of vowel nucleus
            while (i < len && !IsVowelAt(w, i)) i++;
            if (i >= len) break;

            // Advance through current vowel nucleus (keep diphthongs together, split strong vowel hiatus)
            int nucEnd = i + 1;
            while (nucEnd < len && IsVowelAt(w, nucEnd))
            {
                char prev = w[nucEnd - 1];
                char cur = w[nucEnd];
                bool bothStrong = IsStrongVowel(prev) && IsStrongVowel(cur);
                if (bothStrong && !IsFrenchOrPortugueseDigraph(prev, cur))
                {
                    points.Add(nucEnd);
                }
                nucEnd++;
            }

            // Count consonants until next vowel
            int cStart = nucEnd;
            int cEnd = cStart;
            while (cEnd < len && !IsVowelAt(w, cEnd)) cEnd++;
            if (cEnd >= len) break; // trailing consonants stay with last syllable

            int cCount = cEnd - cStart;
            if (cCount == 1)
            {
                // V-CV
                points.Add(cStart);
            }
            else if (cCount == 2)
            {
                string pair = w.Substring(cStart, 2);
                if (_inseparableClusters.Contains(pair))
                    points.Add(cStart); // V-CCV
                else
                    points.Add(cStart + 1); // VC-CV
            }
            else if (cCount == 3)
            {
                string lastTwo = w.Substring(cEnd - 2, 2);
                if (_inseparableClusters.Contains(lastTwo))
                    points.Add(cEnd - 2); // VC-CCV
                else
                    points.Add(cStart + 2); // VCC-CV
            }
            else
            {
                // 4+ consonants: split before last inseparable pair or after first 2
                string lastTwo = w.Substring(cEnd - 2, 2);
                points.Add(_inseparableClusters.Contains(lastTwo) ? cEnd - 2 : cStart + 2);
            }

            i = cEnd;
        }

        points.Sort();
        return points;
    }

    private bool IsFrenchOrPortugueseDigraph(char a, char b)
    {
        if (Language is "fr" or "pt")
            return (a == 'e' && b == 'a') || (a == 'o' && b == 'e') || (a == 'a' && b == 'e');
        return false;
    }

    private List<int> ComputeEnglishPoints(string w)
    {
        var points = new SortedSet<int>();

        // 1. Liang pattern scoring
        string padded = "." + w + ".";
        var scores = new int[padded.Length + 1];

        for (int start = 0; start < padded.Length; start++)
        {
            for (int len = 2; len <= Math.Min(7, padded.Length - start); len++)
            {
                string sub = padded.Substring(start, len);
                if (_patternMap.TryGetValue(sub, out var pat))
                {
                    for (int k = 0; k < pat.Length; k++)
                    {
                        if (pat[k] > scores[start + k])
                            scores[start + k] = pat[k];
                    }
                }
            }
        }

        for (int pos = 2; pos < padded.Length - 2; pos++)
        {
            if ((scores[pos] & 1) == 1)
                points.Add(pos - 1);
        }

        // 2. Reliable prefix splits
        foreach (var pre in EnglishPrefixes)
        {
            if (w.StartsWith(pre, StringComparison.Ordinal) && w.Length - pre.Length >= MinRight)
            {
                points.Add(pre.Length);
                break;
            }
        }

        // 3. Reliable suffix splits
        foreach (var suf in EnglishSuffixes)
        {
            if (w.EndsWith(suf, StringComparison.Ordinal) && w.Length - suf.Length >= MinLeft)
            {
                points.Add(w.Length - suf.Length);
                break;
            }
        }

        // 4. Double consonants between vowels (e.g. "let-ter", "bet-ter")
        for (int i = 1; i < w.Length - 2; i++)
        {
            if (w[i] == w[i + 1] && !IsVowel(w[i]) && IsVowel(w[i - 1]) && IsVowel(w[i + 2]))
                points.Add(i + 1);
        }

        return points.ToList();
    }

    private static Dictionary<string, int[]> BuildPatternMap(string[] patterns)
    {
        var map = new Dictionary<string, int[]>(patterns.Length, StringComparer.Ordinal);
        foreach (var raw in patterns)
        {
            var chars = new List<char>(raw.Length);
            var nums = new List<int>(raw.Length + 1) { 0 };

            foreach (char c in raw)
            {
                if (c is >= '0' and <= '9')
                {
                    nums[^1] = c - '0';
                }
                else
                {
                    chars.Add(c);
                    nums.Add(0);
                }
            }

            map[new string(chars.ToArray())] = nums.ToArray();
        }
        return map;
    }

    private static bool IsVowelAt(string w, int i)
    {
        char c = w[i];
        if (c == 'y')
        {
            bool prevVowel = i > 0 && IsBaseVowel(w[i - 1]);
            bool nextVowel = i + 1 < w.Length && IsBaseVowel(w[i + 1]);
            if (i == 0 && nextVowel) return false;
            if (prevVowel && nextVowel) return false;
            return true;
        }
        return IsBaseVowel(c);
    }

    private static bool IsBaseVowel(char c) => c is
        'a' or 'e' or 'i' or 'o' or 'u' or
        'á' or 'é' or 'í' or 'ó' or 'ú' or 'ü' or
        'à' or 'è' or 'ì' or 'ò' or 'ù' or
        'â' or 'ê' or 'î' or 'ô' or 'û' or
        'ã' or 'õ' or 'ä' or 'ë' or 'ï' or 'ö' or
        'œ' or 'æ';

    private static bool IsVowel(char c) => c == 'y' || IsBaseVowel(c);

    private static bool IsStrongVowel(char c) => c is
        'a' or 'e' or 'o' or
        'á' or 'é' or 'ó' or
        'à' or 'è' or 'ò' or
        'â' or 'ê' or 'ô' or
        'ã' or 'õ' or 'œ' or 'æ';
}
