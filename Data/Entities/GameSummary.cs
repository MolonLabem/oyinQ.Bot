using oyinQ.Bot.Integrations.OpenAI;

namespace oyinQ.Bot.Data.Entities;

public sealed class GameSummary
{
    public long BggId { get; set; }
    public GameDescriptionSource Source { get; set; }
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string[]? BggMechanics { get; set; }
    public string[]? BggCategories { get; set; }
    public string[]? BggSubdomains { get; set; }
    public string SourceHash { get; set; } = "";
    public string? ShortDescriptionRu { get; set; }
    public GameDescriptionSource? SummarySource { get; set; }
    public string? GeneratedFromHash { get; set; }
    public int GenerationVersion { get; set; }
    public DateTimeOffset? NextAttemptAt { get; set; }
    public int Attempts { get; set; }
    public Guid? LeaseId { get; set; }
    public DateTimeOffset? LeaseUntil { get; set; }
}

// Charge the worst case before sending. An interrupted attempt keeps its charge for its original UTC day.
public sealed class GameSummaryDailyUsage
{
    public DateOnly Day { get; set; }
    public int Requests { get; set; }
    public long Tokens { get; set; }
    public decimal CostUsd { get; set; }
    public string[] BlockedModels { get; set; } = [];
    public DateTimeOffset? RetryAfter { get; set; }
}
