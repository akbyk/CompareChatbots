using System.Text.RegularExpressions;
using MultiBotComparator.Models;

namespace MultiBotComparator.Services;

public enum DiffKind { Same, Removed, Added, Changed }

/// <summary>One aligned row of a side-by-side line diff.</summary>
public sealed record DiffLine(DiffKind Kind, string? Left, string? Right);

public sealed record CodeBlock(string Language, string Code);

/// <summary>Deterministic, local (no API) comparison analytics.</summary>
public static partial class ComparisonAnalyzer
{
    /// <summary>Above this ratio of non-ASCII letters, English syllable heuristics are skipped.</summary>
    public const double NonAsciiThreshold = 0.03;

    /// <summary>Jaccard/Cosine values at or above this are considered "consensus".</summary>
    public const double ConsensusThreshold = 0.60;

    // ------------------------------------------------------------------
    // Regexes
    // ------------------------------------------------------------------
    [GeneratedRegex(@"^\s{0,3}#{1,6}\s+\S", RegexOptions.Multiline)]
    private static partial Regex HeaderRx();

    [GeneratedRegex(@"^\s*(?:[-*+]|\d+[.)])\s+\S", RegexOptions.Multiline)]
    private static partial Regex ListItemRx();

    [GeneratedRegex(@"^\s*(```|~~~)([^\n`]*)\n(.*?)^\s*\1\s*$", RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex FencedBlockRx();

    [GeneratedRegex(@"\[[^\]]+\]\([^)]+\)|https?://\S+")]
    private static partial Regex LinkRx();

    [GeneratedRegex(@"[\p{L}\p{N}']+")]
    private static partial Regex WordRx();

    [GeneratedRegex(@"[.!?]+(?=\s|$)")]
    private static partial Regex SentenceEndRx();

    [GeneratedRegex(@"[aeiouy]+")]
    private static partial Regex VowelGroupRx();

    // ------------------------------------------------------------------
    // Single-response metrics
    // ------------------------------------------------------------------
    /// <summary>Fills volume, lexical, structural, readability and reasoning metrics in place.</summary>
    public static void Analyze(ResponseMetrics m)
    {
        string content = m.Content ?? "";
        m.CharCount = content.Length;

        var allWords = Tokenize(content);
        m.WordCount = allWords.Count;

        // Prose-only text (code removed) for lexical & readability metrics
        string prose = StripCode(content);
        var proseWords = Tokenize(prose);
        m.TypeTokenRatio = proseWords.Count == 0 ? 0 : (double)proseWords.Distinct().Count() / proseWords.Count;

        m.HeaderCount = HeaderRx().Matches(content).Count;
        m.ListItemCount = ListItemRx().Matches(content).Count;
        m.CodeBlockCount = FencedBlockRx().Matches(content).Count;
        m.LinkCount = LinkRx().Matches(content).Count;

        m.ReadabilityGrade = FleschKincaidGrade(prose);

        m.ReasoningOverhead = string.IsNullOrEmpty(m.Reasoning) || content.Length == 0
            ? null
            : (double)m.Reasoning.Length / content.Length;

        // Throughput fallback when usage metadata is missing
        if (m.CompletionTokens is null)
        {
            m.CompletionTokens = (int)Math.Round((content.Length + (m.Reasoning?.Length ?? 0)) / 4.0);
            m.TokensEstimated = true;
        }
        double seconds = m.TotalMs / 1000.0;
        m.TokensPerSecond = seconds > 0 ? m.CompletionTokens.Value / seconds : 0;
    }

    public static List<string> Tokenize(string text) =>
        WordRx().Matches(text.ToLowerInvariant()).Select(x => x.Value.Trim('\'')).Where(w => w.Length > 0).ToList();

    public static string StripCode(string markdown)
    {
        string noFences = FencedBlockRx().Replace(markdown, " ");
        return Regex.Replace(noFences, "`[^`]*`", " ");
    }

    /// <summary>Flesch-Kincaid grade level, or null if text is too short or non-English.</summary>
    public static double? FleschKincaidGrade(string text)
    {
        int letters = 0, nonAscii = 0;
        foreach (char c in text)
        {
            if (!char.IsLetter(c)) continue;
            letters++;
            if (c > 127) nonAscii++;
        }
        if (letters == 0 || (double)nonAscii / letters > NonAsciiThreshold) return null;

        var words = Tokenize(text);
        if (words.Count < 10) return null;

        // Markdown bullets/headers usually lack terminal punctuation; count each non-empty line end too.
        string normalized = Regex.Replace(text, @"\n\s*\n|\n\s*(?:[-*+#]|\d+[.)])\s", ". ");
        int sentences = Math.Max(1, SentenceEndRx().Matches(normalized).Count);
        int syllables = words.Sum(CountSyllables);

        double grade = 0.39 * ((double)words.Count / sentences) + 11.8 * ((double)syllables / words.Count) - 15.59;
        return Math.Round(grade, 1);
    }

    public static int CountSyllables(string word)
    {
        word = word.ToLowerInvariant();
        if (word.Length <= 3) return 1;
        if (word.EndsWith("es") || word.EndsWith("ed")) word = word[..^2];
        else if (word.EndsWith('e') && !word.EndsWith("le")) word = word[..^1];
        int count = VowelGroupRx().Matches(word).Count;
        return Math.Max(1, count);
    }

    // ------------------------------------------------------------------
    // Cross-model similarity
    // ------------------------------------------------------------------
    public static SimilarityMatrix ComputeSimilarity(IReadOnlyList<ResponseMetrics?> responses)
    {
        int n = responses.Count;
        var matrix = new SimilarityMatrix(n);

        var shingles = new HashSet<string>?[n];
        var tokens = new List<string>?[n];
        for (int i = 0; i < n; i++)
        {
            if (responses[i] is { IsValid: true } r)
            {
                tokens[i] = Tokenize(r.Content);
                shingles[i] = BuildShingles(tokens[i]!);
            }
        }

        // IDF over the valid documents (smoothed)
        var validDocs = tokens.Where(t => t is not null).Select(t => t!.ToHashSet()).ToList();
        var df = new Dictionary<string, int>();
        foreach (var doc in validDocs)
            foreach (var term in doc)
                df[term] = df.GetValueOrDefault(term) + 1;
        int docCount = Math.Max(1, validDocs.Count);
        double Idf(string term) => Math.Log((1.0 + docCount) / (1.0 + df.GetValueOrDefault(term))) + 1.0;

        var vectors = tokens.Select(t => t is null ? null : TfIdf(t, Idf)).ToArray();

        for (int i = 0; i < n; i++)
        {
            for (int j = 0; j < n; j++)
            {
                if (shingles[i] is null || shingles[j] is null) continue; // N/A
                if (i == j) { matrix.Jaccard[i, j] = 1; matrix.Cosine[i, j] = 1; continue; }
                matrix.Jaccard[i, j] = Jaccard(shingles[i]!, shingles[j]!);
                matrix.Cosine[i, j] = Cosine(vectors[i]!, vectors[j]!);
            }
        }
        return matrix;
    }

    private static HashSet<string> BuildShingles(List<string> words)
    {
        var set = new HashSet<string>();
        for (int i = 0; i + 1 < words.Count; i++) set.Add(words[i] + " " + words[i + 1]);
        for (int i = 0; i + 2 < words.Count; i++) set.Add(words[i] + " " + words[i + 1] + " " + words[i + 2]);
        if (set.Count == 0) foreach (var w in words) set.Add(w);
        return set;
    }

    public static double Jaccard(HashSet<string> a, HashSet<string> b)
    {
        if (a.Count == 0 && b.Count == 0) return 1;
        int inter = a.Count(b.Contains);
        int union = a.Count + b.Count - inter;
        return union == 0 ? 0 : (double)inter / union;
    }

    private static Dictionary<string, double> TfIdf(List<string> words, Func<string, double> idf)
    {
        var tf = new Dictionary<string, double>();
        foreach (var w in words) tf[w] = tf.GetValueOrDefault(w) + 1;
        foreach (var key in tf.Keys.ToList()) tf[key] = tf[key] / words.Count * idf(key);
        return tf;
    }

    public static double Cosine(Dictionary<string, double> a, Dictionary<string, double> b)
    {
        double dot = 0;
        foreach (var (k, v) in a) if (b.TryGetValue(k, out var bv)) dot += v * bv;
        double na = Math.Sqrt(a.Values.Sum(x => x * x));
        double nb = Math.Sqrt(b.Values.Sum(x => x * x));
        return na == 0 || nb == 0 ? 0 : dot / (na * nb);
    }

    // ------------------------------------------------------------------
    // Winner badges (fault-aware: only valid responses compete)
    // ------------------------------------------------------------------
    public static Dictionary<int, List<string>> ComputeWinners(IReadOnlyList<ResponseMetrics?> responses)
    {
        var winners = new Dictionary<int, List<string>>();
        var valid = responses.Where(r => r is { IsValid: true }).Select(r => r!).ToList();
        if (valid.Count < 2) return winners;

        void Award(ResponseMetrics? m, string label)
        {
            if (m is null) return;
            if (!winners.TryGetValue(m.PaneIndex, out var list)) winners[m.PaneIndex] = list = new List<string>();
            list.Add(label);
        }

        Award(valid.Where(v => v.TtftMs.HasValue).MinBy(v => v.TtftMs), "⚡ Fastest TTFT");
        Award(valid.MinBy(v => v.TotalMs), "⏱ Fastest total");
        Award(valid.MaxBy(v => v.TokensPerSecond), "🚀 Highest tok/s");
        Award(valid.MaxBy(v => v.TypeTokenRatio), "📚 Richest vocabulary");
        Award(valid.MaxBy(v => v.HeaderCount + v.ListItemCount + v.CodeBlockCount), "🧱 Most structured");
        Award(valid.Where(v => v.ReadabilityGrade.HasValue).MinBy(v => v.ReadabilityGrade), "📖 Most readable");
        return winners;
    }

    // ------------------------------------------------------------------
    // Code extraction & diff
    // ------------------------------------------------------------------
    public static CodeBlock? ExtractFirstCodeBlock(string markdown)
    {
        var m = FencedBlockRx().Match(markdown ?? "");
        if (!m.Success) return null;
        return new CodeBlock(m.Groups[2].Value.Trim(), m.Groups[3].Value.TrimEnd('\r', '\n'));
    }

    /// <summary>LCS-based side-by-side line diff (whitespace-trimmed comparison).</summary>
    public static List<DiffLine> DiffLines(string left, string right)
    {
        string[] a = SplitLines(left), b = SplitLines(right);
        int n = a.Length, m = b.Length;
        var lcs = new int[n + 1, m + 1];
        for (int i = n - 1; i >= 0; i--)
            for (int j = m - 1; j >= 0; j--)
                lcs[i, j] = Eq(a[i], b[j]) ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);

        var raw = new List<DiffLine>();
        int x = 0, y = 0;
        while (x < n && y < m)
        {
            if (Eq(a[x], b[y])) { raw.Add(new DiffLine(DiffKind.Same, a[x++], b[y++])); }
            else if (lcs[x + 1, y] >= lcs[x, y + 1]) raw.Add(new DiffLine(DiffKind.Removed, a[x++], null));
            else raw.Add(new DiffLine(DiffKind.Added, null, b[y++]));
        }
        while (x < n) raw.Add(new DiffLine(DiffKind.Removed, a[x++], null));
        while (y < m) raw.Add(new DiffLine(DiffKind.Added, null, b[y++]));

        // Pair adjacent Removed/Added runs into Changed rows for a compact side-by-side view
        var result = new List<DiffLine>();
        for (int i = 0; i < raw.Count;)
        {
            if (raw[i].Kind == DiffKind.Same) { result.Add(raw[i++]); continue; }
            var removed = new List<string>(); var added = new List<string>();
            while (i < raw.Count && raw[i].Kind != DiffKind.Same)
            {
                if (raw[i].Kind == DiffKind.Removed) removed.Add(raw[i].Left!); else added.Add(raw[i].Right!);
                i++;
            }
            int pairs = Math.Max(removed.Count, added.Count);
            for (int k = 0; k < pairs; k++)
            {
                string? l = k < removed.Count ? removed[k] : null;
                string? r = k < added.Count ? added[k] : null;
                var kind = l is not null && r is not null ? DiffKind.Changed : l is not null ? DiffKind.Removed : DiffKind.Added;
                result.Add(new DiffLine(kind, l, r));
            }
        }
        return result;

        static bool Eq(string p, string q) => string.Equals(p.Trim(), q.Trim(), StringComparison.Ordinal);
    }

    private static string[] SplitLines(string s) =>
        string.IsNullOrEmpty(s) ? Array.Empty<string>() : s.Replace("\r\n", "\n").Split('\n');
}
