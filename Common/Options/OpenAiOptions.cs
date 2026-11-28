using oyinQ.Bot.Integrations.OpenAI;

namespace oyinQ.Bot.Common.Options;

public sealed class OpenAiOptions
{
    public const string SectionName = "OpenAI";
    public bool Enabled { get; init; }
    public string ApiKey { get; init; } = "";
    public string Model { get; init; } = "gpt-6-luna";
    public string ReasoningEffort { get; init; } = "none";
    public int MaxOutputTokens { get; init; } = 256;
    public int MaxDescriptionLength { get; init; } = 300;
    public int MaxSourceLength { get; init; } = 6000;
    public int DailyRequestLimit { get; init; } = 100;
    public int DailyTokenLimit { get; init; } = 100_000;
    public decimal MonthlyBudgetUsd { get; init; } = 10m;
    public string? PricingModel { get; init; }
    public decimal? InputUsdPerMillionTokens { get; init; }
    public decimal? OutputUsdPerMillionTokens { get; init; }
    public int MaxConcurrency { get; init; } = 2;
    public int TimeoutSeconds { get; init; } = 30;
    public bool AllowBggContent { get; init; }

    private bool BindingFailed { get; init; }
    public bool IsAvailable => ConfigurationFailure == GameDescriptionFailure.None;

    internal OpenAiTokenRates? Rates
    {
        get
        {
            // Standard, short text requests. Charge every input token at the cache-write ceiling.
            OpenAiTokenRates? published = Model switch
            {
                "gpt-6-luna" => new(0.25m, 0.50m),
                "gpt-5.6-luna" => new(0.50m, 1.20m),
                _ => null
            };
            if (PricingModel is null && InputUsdPerMillionTokens is null && OutputUsdPerMillionTokens is null)
                return published;
            // The ledger represents at least 10^-12 USD per token and fits a full int-sized usage reply.
            if (PricingModel != Model || InputUsdPerMillionTokens is not (>= 0.000001m and <= 1_000_000m) ||
                OutputUsdPerMillionTokens is not (>= 0.000001m and <= 1_000_000m)) return null;
            if (published is not null && (InputUsdPerMillionTokens < published.Input || OutputUsdPerMillionTokens < published.Output))
                return null;
            return new(InputUsdPerMillionTokens.Value, OutputUsdPerMillionTokens.Value);
        }
    }

    public GameDescriptionFailure ConfigurationFailure
    {
        get
        {
            if (BindingFailed) return GameDescriptionFailure.InvalidConfiguration;
            if (!Enabled) return GameDescriptionFailure.Disabled;
            if (string.IsNullOrWhiteSpace(ApiKey)) return GameDescriptionFailure.MissingKey;
            if (ApiKey.Trim().Any(c => c is < '!' or > '~')
                || string.IsNullOrWhiteSpace(Model) || Model.Length > 256 || Model.Any(char.IsWhiteSpace)
                || ReasoningEffort is not ("none" or "minimal" or "low" or "medium" or "high" or "xhigh" or "max" or "ultra")
                || MaxSourceLength is < 1 or > 20_000 || MaxDescriptionLength is < 1 or > 2000
                || MaxOutputTokens is < 16 or > 128_000 || TimeoutSeconds is < 1 or > 600
                || DailyRequestLimit < 0 || DailyTokenLimit < 0 || MaxConcurrency is < 1 or > 100
                || MonthlyBudgetUsd is < 0m or > 10m || Rates is null)
                return GameDescriptionFailure.InvalidConfiguration;
            return GameDescriptionFailure.None;
        }
    }

    public static OpenAiOptions FromConfiguration(IConfiguration configuration)
    {
        try
        {
            return configuration.GetSection(SectionName).Get<OpenAiOptions>() ?? new();
        }
        catch (InvalidOperationException)
        {
            // A malformed optional integration must not prevent the application from starting.
            return new() { BindingFailed = true };
        }
    }
}

internal sealed record OpenAiTokenRates(decimal Input, decimal Output)
{
    internal decimal CostUsd(int input, int output, int total)
    {
        var unspecified = Math.Max(0L, (long)total - input - output);
        var usd = (input * Input + output * Output + unspecified * Math.Max(Input, Output)) / 1_000_000m;
        return decimal.Round(usd, 12, MidpointRounding.ToPositiveInfinity);
    }
}
