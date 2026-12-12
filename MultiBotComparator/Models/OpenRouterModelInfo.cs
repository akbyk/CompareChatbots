namespace MultiBotComparator.Models;

/// <summary>DTO for one entry of GET /api/v1/models.</summary>
public sealed class OpenRouterModelInfo
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public int? ContextLength { get; init; }
    public decimal PromptPrice { get; init; }
    public decimal CompletionPrice { get; init; }
    public string Modality { get; init; } = "";
    public IReadOnlyList<string> OutputModalities { get; init; } = Array.Empty<string>();

    public bool IsFree => PromptPrice == 0m && CompletionPrice == 0m;

    /// <summary>Provider prefix, e.g. "meta-llama" for "meta-llama/llama-3.3-70b-instruct:free".</summary>
    public string Provider => Id.Contains('/') ? Id[..Id.IndexOf('/')] : Id;

    /// <summary>Text shown in the ComboBox.</summary>
    public string DisplayName => string.IsNullOrWhiteSpace(Name) || Name == Id ? Id : $"{Name}  ({Id})";

    public override string ToString() => DisplayName;

    public static OpenRouterModelInfo FreeRouter { get; } = new()
    {
        Id = "openrouter/free",
        Name = "OpenRouter Free Auto-Router",
        Modality = "text->text",
        OutputModalities = new[] { "text" },
    };
}
