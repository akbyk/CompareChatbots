using System.Globalization;
using System.Text;
using MultiBotComparator.Models;

namespace MultiBotComparator.Services;

/// <summary>Serializes a multi-turn comparison session into a Markdown report.</summary>
public static class MarkdownExporter
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string Build(IReadOnlyList<ComparisonRound> rounds, string systemPrompt, double temperature, string? quotaText = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Multi-Bot Comparison Report");
        sb.AppendLine();
        sb.AppendLine($"- **Generated:** {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"- **Temperature:** {temperature.ToString("0.00", Inv)}");
        sb.AppendLine($"- **Turns:** {rounds.Count}");
        if (!string.IsNullOrWhiteSpace(quotaText)) sb.AppendLine($"- **Account:** {quotaText}");
        sb.AppendLine();
        sb.AppendLine("## System Prompt");
        sb.AppendLine();
        sb.AppendLine(string.IsNullOrWhiteSpace(systemPrompt) ? "_(none)_" : Quote(systemPrompt));
        sb.AppendLine();

        foreach (var round in rounds)
            AppendRound(sb, round);

        return sb.ToString();
    }

    private static void AppendRound(StringBuilder sb, ComparisonRound round)
    {
        int n = round.Responses.Length;
        sb.AppendLine("---");
        sb.AppendLine();
        sb.AppendLine($"## Turn {round.TurnId} — {round.Timestamp:HH:mm:ss}");
        sb.AppendLine();
        if (round.SystemPrompt.Length > 0 || round.Temperature > 0)
            sb.AppendLine($"_Temperature {round.Temperature.ToString("0.00", Inv)}_").AppendLine();
        sb.AppendLine("### User Prompt");
        sb.AppendLine();
        sb.AppendLine(Quote(round.Prompt));
        sb.AppendLine();

        // ---- metrics table ----
        sb.AppendLine("### Metrics");
        sb.AppendLine();
        sb.Append("| Metric |");
        for (int i = 0; i < n; i++) sb.Append($" Pane {i + 1} |");
        sb.AppendLine();
        sb.Append("|---|");
        for (int i = 0; i < n; i++) sb.Append("---|");
        sb.AppendLine();

        Row(sb, "Model", round.Responses, r => $"`{r.Model}`");
        Row(sb, "Status", round.Responses, r => r.Status == ResponseStatus.Completed ? "✅ completed" : $"❌ {r.Status}{(r.ErrorMessage is null ? "" : ": " + Escape(r.ErrorMessage))}");
        Row(sb, "TTFT (ms)", round.Responses, r => r.TtftMs?.ToString(Inv) ?? "N/A");
        Row(sb, "Total (ms)", round.Responses, r => r.TotalMs.ToString(Inv));
        Row(sb, "Completion tokens", round.Responses, r => r.CompletionTokens is null ? "N/A" : r.CompletionTokens + (r.TokensEstimated ? " (est.)" : ""));
        Row(sb, "Tokens/sec", round.Responses, r => r.IsValid ? r.TokensPerSecond.ToString("0.0", Inv) : "N/A");
        Row(sb, "Characters", round.Responses, r => r.CharCount.ToString(Inv));
        Row(sb, "Words", round.Responses, r => r.WordCount.ToString(Inv));
        Row(sb, "Type-Token Ratio", round.Responses, r => r.IsValid ? r.TypeTokenRatio.ToString("0.000", Inv) : "N/A");
        Row(sb, "Headers / Lists / Code / Links", round.Responses, r => r.IsValid ? $"{r.HeaderCount} / {r.ListItemCount} / {r.CodeBlockCount} / {r.LinkCount}" : "N/A");
        Row(sb, "Flesch-Kincaid grade", round.Responses, r => r.IsValid && r.ReadabilityGrade.HasValue ? r.ReadabilityGrade.Value.ToString("0.0", Inv) : "N/A");
        Row(sb, "Reasoning overhead", round.Responses, r => r.ReasoningOverhead.HasValue ? r.ReasoningOverhead.Value.ToString("0.00", Inv) + "×" : "N/A");
        Row(sb, "Badges", round.Responses, r => round.Winners.TryGetValue(r.PaneIndex, out var w) ? string.Join("<br>", w) : "");
        sb.AppendLine();

        // ---- similarity ----
        if (round.Similarity is { } sim)
        {
            AppendMatrix(sb, "Similarity — Jaccard (2/3-gram shingles)", sim.Jaccard);
            AppendMatrix(sb, "Similarity — Cosine (TF-IDF)", sim.Cosine);
        }

        // ---- responses ----
        sb.AppendLine("### Responses");
        sb.AppendLine();
        for (int i = 0; i < n; i++)
        {
            var r = round.Responses[i];
            sb.AppendLine($"#### Pane {i + 1} — `{r?.Model ?? "?"}`");
            sb.AppendLine();
            if (r is null) { sb.AppendLine("_(no response)_").AppendLine(); continue; }
            if (!string.IsNullOrEmpty(r.Reasoning))
            {
                sb.AppendLine("<details><summary>Thinking…</summary>");
                sb.AppendLine();
                sb.AppendLine(r.Reasoning.Trim());
                sb.AppendLine();
                sb.AppendLine("</details>");
                sb.AppendLine();
            }
            if (r.Status != ResponseStatus.Completed)
                sb.AppendLine($"> ⚠️ {r.Status}: {r.ErrorMessage ?? "no further details"}").AppendLine();
            sb.AppendLine(string.IsNullOrWhiteSpace(r.Content) ? "_(empty)_" : r.Content.Trim());
            sb.AppendLine();
        }
    }

    private static void AppendMatrix(StringBuilder sb, string title, double?[,] m)
    {
        int n = m.GetLength(0);
        sb.AppendLine($"### {title}");
        sb.AppendLine();
        sb.Append("| |");
        for (int i = 0; i < n; i++) sb.Append($" Pane {i + 1} |");
        sb.AppendLine();
        sb.Append("|---|");
        for (int i = 0; i < n; i++) sb.Append("---|");
        sb.AppendLine();
        for (int i = 0; i < n; i++)
        {
            sb.Append($"| **Pane {i + 1}** |");
            for (int j = 0; j < n; j++)
            {
                var v = m[i, j];
                string cell = v is null ? "N/A" : (v.Value * 100).ToString("0.0", Inv) + "%";
                if (v is not null && i != j && v.Value >= ComparisonAnalyzer.ConsensusThreshold) cell = $"**{cell}**";
                sb.Append($" {cell} |");
            }
            sb.AppendLine();
        }
        sb.AppendLine();
    }

    private static void Row(StringBuilder sb, string label, ResponseMetrics?[] items, Func<ResponseMetrics, string> f)
    {
        sb.Append($"| {label} |");
        foreach (var r in items) sb.Append($" {(r is null ? "—" : f(r))} |");
        sb.AppendLine();
    }

    private static string Quote(string text) =>
        string.Join("\n", text.Replace("\r\n", "\n").Split('\n').Select(l => "> " + l));

    private static string Escape(string s) => s.Replace("|", "\\|").Replace("\n", " ");
}
