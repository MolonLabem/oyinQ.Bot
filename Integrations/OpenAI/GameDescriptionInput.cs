namespace oyinQ.Bot.Integrations.OpenAI;

public enum GameDescriptionSource { Owned = 1, Licensed, BoardGameGeek }

// Only reviewed game metadata may cross this boundary. No application entity is serialized.
public sealed record GameDescriptionInput(GameDescriptionSource Source, string Title, string Description,
    IReadOnlyList<string>? Mechanics = null, IReadOnlyList<string>? Categories = null,
    IReadOnlyList<string>? Subdomains = null);

public enum GameDescriptionFailure
{
    None, Disabled, MissingKey, InvalidConfiguration, ForbiddenSource, EmptySource, Unauthorized,
    ModelUnavailable, InsufficientQuota, RateLimited, Temporary, Timeout, InvalidResponse
}

public sealed record GameDescriptionUsage(int InputTokens, int OutputTokens, int ReasoningTokens, int TotalTokens);

public sealed record GameDescriptionResult(string? Text, GameDescriptionFailure Failure,
    GameDescriptionUsage? Usage = null, TimeSpan? RetryAfter = null);
