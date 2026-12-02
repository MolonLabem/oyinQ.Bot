using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using oyinQ.Bot.Common.Options;
using oyinQ.Bot.Data;
using oyinQ.Bot.Integrations.OpenAI;

namespace oyinQ.Bot.Features.Catalog;

internal static class GameSummaryRefreshCommand
{
    internal sealed record Progress(int Stale, int Current, int Pending, int Active, int Exhausted);
    internal sealed record Report(int Queued, int ExcludedStale, Progress Progress, int RequestsToday, int DailyRequestLimit,
        bool ModelBlocked, DateTimeOffset? PausedUntil, DateTimeOffset? DeferredUntil);

    public static async Task<int> RunAsync(IConfiguration configuration, string[] args, CancellationToken ct = default)
    {
        var connectionString = configuration["Database:ConnectionString"]?.Trim();
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException("Database:ConnectionString is required.");
        var settings = OpenAiOptions.FromConfiguration(configuration);
        var apply = args.Contains("--apply", StringComparer.OrdinalIgnoreCase);
        int? limit = null;
        int limitIndex = Array.FindIndex(args, value => string.Equals(value, "--limit", StringComparison.OrdinalIgnoreCase));
        if (limitIndex >= 0)
        {
            if (!apply || limitIndex + 1 >= args.Length || !int.TryParse(args[limitIndex + 1], out int requested) || requested <= 0)
                throw new ArgumentException("Use --limit with --apply and a positive number.");
            limit = requested;
        }
        if (apply && !settings.IsAvailable)
            throw new InvalidOperationException($"Game summary generation unavailable: {settings.ConfigurationFailure}");

        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connectionString).Options);
        var report = await RefreshAsync(db, settings, TimeProvider.System, apply, limit, ct);
        Console.WriteLine(JsonSerializer.Serialize(new { Mode = apply ? "apply" : "status", Result = report }));
        return 0;
    }

    internal static async Task<Report> RefreshAsync(AppDbContext db, OpenAiOptions settings, TimeProvider clock,
        bool apply, int? limit, CancellationToken ct)
    {
        const int version = OpenAiGameDescriptionClient.GenerationVersion;
        const int maxAttempts = GameSummaryProcessor.MaxAttempts;
        var cached = db.GameSummaries.Where(game => game.ShortDescriptionRu != null && game.SummarySource != null);
        var approved = cached.Where(game => game.Source == GameDescriptionSource.Owned || game.Source == GameDescriptionSource.Licensed ||
            game.Source == GameDescriptionSource.BoardGameGeek && settings.AllowBggContent);
        var stale = approved.Where(game => game.GenerationVersion < version);
        int queued = 0;
        if (apply)
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await GameSummaryProcessor.LockBudgetAsync(db, ct);
            var queuedAt = clock.GetUtcNow();
            var idle = stale.Where(game => (game.LeaseUntil == null || game.LeaseUntil <= queuedAt) &&
                (game.NextAttemptAt == null || game.Attempts >= maxAttempts));
            var target = limit is { } max ? idle.OrderBy(game => game.BggId).Take(max) : idle;
            // Keep the current text, provenance and lease intact. The worker applies its normal budget and retry rules.
            queued = await target.ExecuteUpdateAsync(update => update.SetProperty(game => game.NextAttemptAt, queuedAt)
                .SetProperty(game => game.Attempts, 0), ct);
            await tx.CommitAsync(ct);
        }

        var now = clock.GetUtcNow();
        var progress = await approved.GroupBy(_ => 1).Select(rows => new Progress(
            rows.Count(game => game.GenerationVersion < version),
            rows.Count(game => game.GenerationVersion >= version),
            rows.Count(game => game.GenerationVersion < version &&
                (game.LeaseUntil > now || game.NextAttemptAt != null && game.Attempts < maxAttempts)),
            rows.Count(game => game.GenerationVersion < version && game.LeaseUntil > now),
            rows.Count(game => game.GenerationVersion < version && game.Attempts >= maxAttempts && !(game.LeaseUntil > now))))
            .SingleOrDefaultAsync(ct) ?? new Progress(0, 0, 0, 0, 0);
        int excluded = await cached.CountAsync(game => game.GenerationVersion < version &&
            !approved.Any(approvedGame => approvedGame.BggId == game.BggId), ct);
        var day = DateOnly.FromDateTime(now.UtcDateTime);
        int requests = await db.GameSummaryDailyUsage.Where(usage => usage.Day == day)
            .Select(usage => usage.Requests).SingleOrDefaultAsync(ct);
        bool blocked = await db.GameSummaryDailyUsage.AnyAsync(usage => usage.BlockedModels.Contains(settings.Model), ct);
        var pausedUntil = await db.GameSummaryDailyUsage.Where(usage => usage.RetryAfter > now)
            .MaxAsync(usage => usage.RetryAfter, ct);
        var deferredUntil = await stale.Where(game => game.NextAttemptAt > now && game.Attempts < maxAttempts)
            .MinAsync(game => game.NextAttemptAt, ct);
        return new Report(queued, excluded, progress, requests, settings.DailyRequestLimit, blocked, pausedUntil, deferredUntil);
    }
}
