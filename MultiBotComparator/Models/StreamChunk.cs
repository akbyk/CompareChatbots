namespace MultiBotComparator.Models;

/// <summary>Normalized SSE delta from OpenRouter.</summary>
public sealed class StreamChunk
{
    public string? ContentDelta { get; init; }
    public string? ReasoningDelta { get; init; }

    /// <summary>Populated only on the final usage frame (stream_options.include_usage).</summary>
    public int? PromptTokens { get; init; }
    public int? CompletionTokens { get; init; }

    /// <summary>Inline error emitted mid-stream with HTTP 200 (e.g. provider 502).</summary>
    public string? Error { get; init; }
    public int? ErrorCode { get; init; }

    public string? FinishReason { get; init; }

    /// <summary>The upstream model actually used (important for openrouter/free auto-routing).</summary>
    public string? ResolvedModel { get; init; }

    public bool HasContent => !string.IsNullOrEmpty(ContentDelta);
    public bool HasReasoning => !string.IsNullOrEmpty(ReasoningDelta);
    public bool HasUsage => CompletionTokens.HasValue || PromptTokens.HasValue;
    public bool IsError => Error is not null;
}
