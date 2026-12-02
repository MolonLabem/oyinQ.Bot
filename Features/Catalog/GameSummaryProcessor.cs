using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using oyinQ.Bot.Common.Options;
using oyinQ.Bot.Data;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Integrations.OpenAI;

namespace oyinQ.Bot.Features.Catalog;

public sealed class GameSummaryProcessor(AppDbContext db, OpenAiGameDescriptionClient client,
    IOptions<OpenAiOptions> options, TimeProvider clock, ILogger<GameSummaryProcessor> logger)
{
    internal const int MaxAttempts = 3;
    private static readonly TimeSpan FailedCooldown = TimeSpan.FromDays(1);

    internal sealed record Attempt(long BggId, GameDescriptionInput Input, string SourceHash, Guid LeaseId,
        DateTimeOffset LeaseUntil, DateOnly Day, int ReservedTokens, decimal ReservedUsd, OpenAiTokenRates Rates, int Number);

    // The lock covers local state transitions only. All instances share one budget and one pool of slots.
    internal static Task LockBudgetAsync(AppDbContext db, CancellationToken ct) =>
        db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(719834216)", ct);

    public async Task<bool> ProcessOneAsync(CancellationToken ct)
    {
        var attempt = await ClaimAsync(ct);
        if (attempt is null) return false;
        var sendAt = clock.GetUtcNow();
        if (DateOnly.FromDateTime(sendAt.UtcDateTime) != attempt.Day ||
            sendAt >= attempt.LeaseUntil.AddSeconds(-options.Value.TimeoutSeconds))
        {
            await ReleaseUnsentAsync(attempt, sendAt, ct);
            return true;
        }
        var start = Stopwatch.GetTimestamp();
        var result = await client.GenerateAsync(attempt.Input, ct);
        await FinishAsync(attempt, result, ct);
        logger.LogInformation(
            "Game summary {BggId} model {Model} attempt {Attempt} result {Result} input {InputTokens} output {OutputTokens} reasoning {ReasoningTokens} duration {ElapsedMs} ms",
            attempt.BggId, options.Value.Model, attempt.Number, result.Failure, result.Usage?.InputTokens,
            result.Usage?.OutputTokens, result.Usage?.ReasoningTokens, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        return true;
    }

    internal async Task<Attempt?> ClaimAsync(CancellationToken ct)
    {
        var settings = options.Value;
        if (!settings.IsAvailable) return null;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockBudgetAsync(db, ct);
        var now = clock.GetUtcNow();
        var day = DateOnly.FromDateTime(now.UtcDateTime);
        if (await db.GameSummaryDailyUsage.AnyAsync(x =>
                x.BlockedModels.Contains(settings.Model) || x.RetryAfter > now, ct) ||
            await db.GameSummaries.CountAsync(x => x.LeaseUntil > now, ct) >= settings.MaxConcurrency)
            return null;

        // A source change, concurrent demand, or replacement lease cannot race this decision.
        var game = await db.GameSummaries.FromSqlInterpolated($$"""
            SELECT * FROM "GameSummaries"
            WHERE "NextAttemptAt" <= {{now}} AND "Attempts" < {{MaxAttempts}}
              AND ("Source" <> {{(int)GameDescriptionSource.BoardGameGeek}} OR {{settings.AllowBggContent}})
              AND ("LeaseUntil" IS NULL OR "LeaseUntil" <= {{now}})
            ORDER BY "NextAttemptAt", "BggId" LIMIT 1 FOR UPDATE
            """).AsTracking().FirstOrDefaultAsync(ct);
        if (game is null) return null;
        var input = new GameDescriptionInput(game.Source, game.Title, game.Description,
            game.BggMechanics, game.BggCategories, game.BggSubdomains);
        int reservation = client.EstimateMaxTokens(input);
        if (reservation <= 0)
        {
            game.Attempts = MaxAttempts;
            game.NextAttemptAt = null;
            logger.LogInformation("Game summary {BggId} model {Model} skipped: {Reason}",
                game.BggId, settings.Model, client.CheckInput(input));
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            db.Entry(game).State = EntityState.Detached;
            return null;
        }

        var usage = await db.GameSummaryDailyUsage.AsTracking().SingleOrDefaultAsync(x => x.Day == day, ct);
        var month = new DateOnly(day.Year, day.Month, 1);
        var nextMonth = month.AddMonths(1);
        var monthCost = await db.GameSummaryDailyUsage.Where(x => x.Day >= month && x.Day < nextMonth)
            .SumAsync(x => x.CostUsd, ct);
        var rates = settings.Rates!; // IsAvailable includes validation of the exact model's tariff.
        var reservedUsd = rates.CostUsd(reservation - settings.MaxOutputTokens, settings.MaxOutputTokens, reservation);
        bool monthFull = monthCost + reservedUsd > settings.MonthlyBudgetUsd;
        if (monthFull || (usage?.Requests ?? 0) >= settings.DailyRequestLimit ||
            (usage?.Tokens ?? 0) + reservation > settings.DailyTokenLimit)
        {
            var resetDay = monthFull ? nextMonth : day.AddDays(1);
            game.NextAttemptAt = new DateTimeOffset(resetDay.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
            logger.LogInformation("Game summary {BggId} model {Model} deferred by {Budget} until {NextAttemptAt}",
                game.BggId, settings.Model, monthFull ? "monthly USD budget" : "daily token/request budget", game.NextAttemptAt);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            db.Entry(game).State = EntityState.Detached;
            if (usage is not null) db.Entry(usage).State = EntityState.Detached;
            return null;
        }

        if (usage is null)
        {
            usage = new() { Day = day };
            db.GameSummaryDailyUsage.Add(usage);
        }
        usage.Requests++;
        usage.Tokens += reservation;
        usage.CostUsd += reservedUsd;
        game.Attempts++;
        game.LeaseId = Guid.NewGuid();
        game.LeaseUntil = now.AddSeconds(settings.TimeoutSeconds + 60);
        if (game.Attempts == MaxAttempts) game.NextAttemptAt = game.LeaseUntil + FailedCooldown;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        var claim = new Attempt(game.BggId, input, game.SourceHash, game.LeaseId.Value,
            game.LeaseUntil.Value, day, reservation, reservedUsd, rates, game.Attempts);
        db.Entry(game).State = EntityState.Detached;
        db.Entry(usage).State = EntityState.Detached;
        return claim;
    }

    private async Task ReleaseUnsentAsync(Attempt attempt, DateTimeOffset now, CancellationToken ct)
    {
        // The request never crossed the HTTP boundary. A fresh claim must use the actual UTC
        // dispatch day and have enough lease time for the complete configured HTTP timeout.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockBudgetAsync(db, ct);
        await db.GameSummaryDailyUsage.Where(x => x.Day == attempt.Day).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.Requests, x => x.Requests - 1)
            .SetProperty(x => x.Tokens, x => x.Tokens - attempt.ReservedTokens)
            .SetProperty(x => x.CostUsd, x => x.CostUsd - attempt.ReservedUsd), ct);
        await db.GameSummaries.Where(x => x.BggId == attempt.BggId && x.LeaseId == attempt.LeaseId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.LeaseId, (Guid?)null)
                .SetProperty(x => x.LeaseUntil, (DateTimeOffset?)null)
                .SetProperty(x => x.Attempts, x => x.SourceHash == attempt.SourceHash ? x.Attempts - 1 : x.Attempts)
                .SetProperty(x => x.NextAttemptAt, now), ct);
        await tx.CommitAsync(ct);
    }

    private async Task FinishAsync(Attempt attempt, GameDescriptionResult result, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockBudgetAsync(db, ct);
        var game = await db.GameSummaries.FromSqlInterpolated(
            $"""SELECT * FROM "GameSummaries" WHERE "BggId" = {attempt.BggId} FOR UPDATE""").AsTracking().SingleAsync(ct);
        var day = await db.GameSummaryDailyUsage.SingleAsync(x => x.Day == attempt.Day, ct);
        if (result.Usage is { } actual)
        {
            day.Tokens += (long)actual.TotalTokens - attempt.ReservedTokens;
            day.CostUsd += attempt.Rates.CostUsd(actual.InputTokens, actual.OutputTokens, actual.TotalTokens) - attempt.ReservedUsd;
        }
        if (game.LeaseId != attempt.LeaseId)
        {
            // Only the process which sent this request can receive and settle its usage. Its
            // replacement owns game state; interrupted requests with no response retain the reserve.
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            db.Entry(game).State = EntityState.Detached;
            db.Entry(day).State = EntityState.Detached;
            return;
        }
        game.LeaseId = null;
        game.LeaseUntil = null;

        var now = clock.GetUtcNow();
        var backoff = TimeSpan.FromMinutes(1 << (attempt.Number - 1));
        if (result.RetryAfter is { } after && after > backoff) backoff = after;
        var retryAt = now + backoff;
        if (result.Failure == GameDescriptionFailure.RateLimited && (day.RetryAfter is null || day.RetryAfter < retryAt))
            day.RetryAfter = retryAt;
        if (result.Failure is GameDescriptionFailure.Unauthorized or GameDescriptionFailure.ModelUnavailable
            or GameDescriptionFailure.InsufficientQuota or GameDescriptionFailure.InvalidConfiguration &&
            !day.BlockedModels.Contains(options.Value.Model))
            day.BlockedModels = [.. day.BlockedModels, options.Value.Model];

        if (game.SourceHash == attempt.SourceHash)
        {
            game.NextAttemptAt = null;
            if (result is { Failure: GameDescriptionFailure.None, Text: { } text })
            {
                bool changed = game.ShortDescriptionRu != text || game.SummarySource != game.Source;
                game.ShortDescriptionRu = text;
                game.SummarySource = game.Source;
                game.GeneratedFromHash = game.SourceHash;
                game.GenerationVersion = OpenAiGameDescriptionClient.GenerationVersion;
                if (changed) await GameSummaryPublication.MarkChangedAsync(db, game.BggId, now, ct);
            }
            else if (result.Failure is GameDescriptionFailure.Temporary or GameDescriptionFailure.Timeout
                or GameDescriptionFailure.RateLimited or GameDescriptionFailure.InvalidResponse)
            {
                // Exhaustion needs another real detail/creation request after cooldown.
                game.NextAttemptAt = game.Attempts < MaxAttempts ? retryAt : now + FailedCooldown;
            }
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        db.Entry(game).State = EntityState.Detached;
        db.Entry(day).State = EntityState.Detached;
    }
}

public sealed class GameSummaryWorker(IServiceScopeFactory scopes, IOptions<OpenAiOptions> options,
    TimeProvider clock, ILogger<GameSummaryWorker> logger, GameSummaryHydrationQueue hydration) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.IsAvailable)
        {
            logger.LogInformation("Game summary worker idle: {Reason}", options.Value.ConfigurationFailure);
            return Task.CompletedTask;
        }
        return Task.WhenAll(Enumerable.Range(0, options.Value.MaxConcurrency).Select(_ => RunAsync(stoppingToken))
            .Append(RunHydrationAsync(stoppingToken)));
    }

    private async Task RunHydrationAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await hydration.ProcessNextAsync(HydrateAsync, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                logger.LogWarning("Game summary source lookup failed ({ErrorType})", ex.GetType().Name);
            }
        }
    }

    private async Task HydrateAsync(long bggId, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<GameSummaryService>().HydrateAsync(bggId, ct);
    }

    private async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                if (await scope.ServiceProvider.GetRequiredService<GameSummaryProcessor>().ProcessOneAsync(ct)) continue;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                // Avoid logging exceptions from providers that could carry payloads or authorization headers.
                logger.LogError("Game summary worker iteration failed ({ErrorType})", ex.GetType().Name);
            }
            await Task.Delay(TimeSpan.FromSeconds(10), clock, ct);
        }
    }
}
