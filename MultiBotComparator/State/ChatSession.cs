using MultiBotComparator.Models;

namespace MultiBotComparator.State;

/// <summary>
/// Per-pane, in-memory conversation history.
/// Invariants maintained:
///   * optional system message pinned at index 0
///   * strict user/assistant alternation (completed turns only)
///   * at most one pending (unanswered) user turn at the tail
/// </summary>
public sealed class ChatSession
{
    private readonly object _gate = new();
    private readonly List<ChatMessage> _messages = new();
    private ChatMessage? _pendingUser;

    public ChatSession(int maxTurns = 10) => MaxTurns = Math.Max(1, maxTurns);

    /// <summary>Maximum number of completed (user, assistant) pairs kept in the sliding window.</summary>
    public int MaxTurns { get; set; }

    /// <summary>Number of completed turns currently in history.</summary>
    public int CompletedTurns
    {
        get { lock (_gate) return _messages.Count(m => m.Role == ChatRoles.Assistant); }
    }

    public bool HasPendingTurn
    {
        get { lock (_gate) return _pendingUser is not null; }
    }

    /// <summary>Snapshot of the completed history (no system, no pending).</summary>
    public IReadOnlyList<ChatMessage> History
    {
        get { lock (_gate) return _messages.ToList(); }
    }

    /// <summary>Starts a new turn. Any previously pending (failed) turn is discarded first.</summary>
    public void BeginTurn(string userPrompt)
    {
        lock (_gate) _pendingUser = ChatMessage.User(userPrompt);
    }

    /// <summary>Commits the pending user turn together with its assistant answer and enforces the window.</summary>
    public void CompleteTurn(string assistantContent, string model)
    {
        lock (_gate)
        {
            if (_pendingUser is null) return;
            _messages.Add(_pendingUser);
            _messages.Add(ChatMessage.Assistant(assistantContent, model));
            _pendingUser = null;
            EnforceWindow();
        }
    }

    /// <summary>
    /// Incomplete-turn discard policy: the partial assistant reply is never stored and the
    /// pending user prompt is rolled back, so the next request keeps strict role alternation.
    /// </summary>
    public void DiscardPendingTurn()
    {
        lock (_gate) _pendingUser = null;
    }

    /// <summary>Builds the payload for the next request: [system] + windowed history + pending user.</summary>
    public List<ChatMessage> BuildRequestMessages(string? systemPrompt)
    {
        lock (_gate)
        {
            var list = new List<ChatMessage>(_messages.Count + 2);
            if (!string.IsNullOrWhiteSpace(systemPrompt))
                list.Add(ChatMessage.System(systemPrompt));
            list.AddRange(_messages);
            if (_pendingUser is not null) list.Add(_pendingUser);
            return list;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _messages.Clear();
            _pendingUser = null;
        }
    }

    /// <summary>Evicts whole (user, assistant) pairs from the front; never leaves an orphan.</summary>
    private void EnforceWindow()
    {
        // Defensive repair: drop any leading assistant orphan.
        while (_messages.Count > 0 && _messages[0].Role != ChatRoles.User)
            _messages.RemoveAt(0);

        while (_messages.Count / 2 > MaxTurns && _messages.Count >= 2)
            _messages.RemoveRange(0, 2);
    }
}
