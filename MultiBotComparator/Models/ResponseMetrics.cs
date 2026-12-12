namespace MultiBotComparator.Models;

public enum ResponseStatus
{
    Pending,
    Completed,
    Stopped,
    Error,
    TimeoutTtft,
    TimeoutTotal,
}

/// <summary>Latency, throughput, lexical, structural and readability metrics of one assistant turn.</summary>
public sealed class ResponseMetrics
{
    // ----- identity -----
    public int PaneIndex { get; set; }
    public int TurnId { get; set; }
    public string Model { get; set; } = "";
    public ResponseStatus Status { get; set; } = ResponseStatus.Pending;
    public string? ErrorMessage { get; set; }

    // ----- raw text -----
    public string Content { get; set; } = "";
    public string Reasoning { get; set; } = "";

    // ----- latency / throughput -----
    public long? TtftMs { get; set; }
    public long TotalMs { get; set; }
    public int? PromptTokens { get; set; }
    public int? CompletionTokens { get; set; }
    public bool TokensEstimated { get; set; }
    public double TokensPerSecond { get; set; }

    // ----- volume -----
    public int CharCount { get; set; }
    public int WordCount { get; set; }

    // ----- analytics (filled by ComparisonAnalyzer) -----
    public double TypeTokenRatio { get; set; }
    public int HeaderCount { get; set; }
    public int ListItemCount { get; set; }
    public int CodeBlockCount { get; set; }
    public int LinkCount { get; set; }
    /// <summary>Flesch-Kincaid grade, or null when N/A (non-English / too short).</summary>
    public double? ReadabilityGrade { get; set; }
    /// <summary>ReasoningChars / ContentChars, or null when the model emitted no reasoning.</summary>
    public double? ReasoningOverhead { get; set; }

    public bool IsValid => Status == ResponseStatus.Completed && !string.IsNullOrWhiteSpace(Content);

    public string StatusText => Status switch
    {
        ResponseStatus.Completed => "completed",
        ResponseStatus.Stopped => "stopped",
        ResponseStatus.Pending => "pending",
        _ => "error",
    };

    /// <summary>Compact object posted to chat.html in the assistant_end message.</summary>
    public object ToJsPayload() => new
    {
        ttftMs = TtftMs,
        totalMs = TotalMs,
        tokensPerSec = Math.Round(TokensPerSecond, 1),
        completionTokens = CompletionTokens,
        tokensEstimated = TokensEstimated,
        chars = CharCount,
        words = WordCount,
    };
}
