namespace MultiBotComparator.Models;

/// <summary>Pairwise similarity between the panes. Cells are null (N/A) when either side is invalid.</summary>
public sealed class SimilarityMatrix
{
    public SimilarityMatrix(int size)
    {
        Jaccard = new double?[size, size];
        Cosine = new double?[size, size];
    }

    /// <summary>Jaccard similarity of combined 2-gram + 3-gram word shingles.</summary>
    public double?[,] Jaccard { get; }

    /// <summary>Cosine similarity of TF-IDF unigram vectors.</summary>
    public double?[,] Cosine { get; }

    public int Size => Jaccard.GetLength(0);
}

/// <summary>One prompt sent to all panes plus everything measured about the answers.</summary>
public sealed class ComparisonRound
{
    public int TurnId { get; init; }
    public string Prompt { get; init; } = "";
    public DateTime Timestamp { get; init; } = DateTime.Now;
    public string SystemPrompt { get; init; } = "";
    public double Temperature { get; init; }

    /// <summary>One entry per pane (index = pane index).</summary>
    public ResponseMetrics?[] Responses { get; init; } = Array.Empty<ResponseMetrics?>();

    public SimilarityMatrix? Similarity { get; set; }

    /// <summary>Pane index → badge labels such as "Fastest TTFT".</summary>
    public Dictionary<int, List<string>> Winners { get; set; } = new();
}
