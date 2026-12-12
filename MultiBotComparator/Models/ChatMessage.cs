namespace MultiBotComparator.Models;

public static class ChatRoles
{
    public const string System = "system";
    public const string User = "user";
    public const string Assistant = "assistant";
}

/// <summary>Immutable record of one conversation turn.</summary>
/// <param name="Role">"system", "user" or "assistant".</param>
/// <param name="Content">Message text (assistant content excludes reasoning tokens).</param>
/// <param name="Model">Model ID that produced an assistant turn (null for user/system).</param>
/// <param name="Timestamp">UTC creation time.</param>
public sealed record ChatMessage(string Role, string Content, string? Model, DateTime Timestamp)
{
    public static ChatMessage System(string content) => new(ChatRoles.System, content, null, DateTime.UtcNow);
    public static ChatMessage User(string content) => new(ChatRoles.User, content, null, DateTime.UtcNow);
    public static ChatMessage Assistant(string content, string model) => new(ChatRoles.Assistant, content, model, DateTime.UtcNow);
}
