using oyinQ.Bot.Integrations.BoardGameGeek;
using System.Xml;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using oyinQ.Bot.Common.Options;
using oyinQ.Bot.Data;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Integrations.OpenAI;

namespace oyinQ.Bot.Features.Catalog;

public sealed class GameSummaryService(AppDbContext db, IOptions<OpenAiOptions> options, TimeProvider clock,
    ILogger<GameSummaryService>? logger = null, IBoardGameGeekClient? bgg = null, IOptions<BggOptions>? bggOptions = null)
{
    internal GameSummarySources Sources { get; } = new(db, clock);

    public async Task<string?> ReadAsync(long bggId, CancellationToken ct) =>
        Display(await db.GameSummaries.AsNoTracking().SingleOrDefaultAsync(x => x.BggId == bggId, ct));

    public async Task<GameSummaryView> ReadViewAsync(long bggId, CancellationToken ct)
    {
        var game = await db.GameSummaries.AsNoTracking().SingleOrDefaultAsync(x => x.BggId == bggId, ct);
        var now = clock.GetUtcNow();
        return new(Display(game), game is not null && Eligible(game) && (game.LeaseUntil > now ||
            game.Attempts < GameSummaryProcessor.MaxAttempts && game.NextAttemptAt <= now.AddMinutes(1)));
    }

    public async Task<string?> DemandAsync(long bggId, CancellationToken ct)
    {
        var game = await db.GameSummaries.AsNoTracking().SingleOrDefaultAsync(x => x.BggId == bggId, ct);
        if (game is null && bggId > 0 && options.Value.IsAvailable && options.Value.AllowBggContent
            && bggOptions?.Value.IsAvailable == true && bgg is not null)
        {
            // Older collections predate the shared source cache. Fetch just this base game,
            // without expanding its catalogue or trusting the participant's saved text.
            using var lookup = CancellationTokenSource.CreateLinkedTokenSource(ct);
            lookup.CancelAfter(TimeSpan.FromSeconds(4));
            try
            {
                var items = await bgg.GetItemsByIdsAsync([bggId], lookup.Token);
                var source = items.FirstOrDefault(x => !x.IsExpansion && x.Game.BggId == bggId)?.Game;
                if (source is not null && !string.IsNullOrWhiteSpace(source.Description))
                {
                    await Sources.RecordBggSourceAsync(bggId, source.Name, source.Description, ct);
                    game = await db.GameSummaries.AsNoTracking().SingleOrDefaultAsync(x => x.BggId == bggId, ct);
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or OperationCanceledException or InvalidDataException or XmlException)
            {
                logger?.LogDebug("BGG description unavailable for game {BggId}", bggId);
            }
        }
        var now = clock.GetUtcNow();
        if (game is null || !Eligible(game))
        {
            logger?.LogDebug("Game summary {BggId} model {Model} skipped: {Reason}", bggId, options.Value.Model,
                game is null ? "MissingSource" : !options.Value.IsAvailable ? options.Value.ConfigurationFailure.ToString() : "ForbiddenSource");
            return Display(game);
        }
        if (game.GeneratedFromHash != game.SourceHash &&
            (game.Attempts == 0 && game.NextAttemptAt is null ||
             game.Attempts >= GameSummaryProcessor.MaxAttempts && game.NextAttemptAt <= now))
        {
            await db.GameSummaries.Where(x => x.BggId == bggId && x.SourceHash == game.SourceHash &&
                    x.Attempts == game.Attempts && x.NextAttemptAt == game.NextAttemptAt && x.GeneratedFromHash != x.SourceHash)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.NextAttemptAt, now).SetProperty(x => x.Attempts, 0), ct);
        }
        return Display(game);
    }

    public async Task<bool> RegenerateAsync(long bggId, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await GameSummaryProcessor.LockBudgetAsync(db, ct);
        var game = await db.GameSummaries.FromSqlInterpolated(
            $"""SELECT * FROM "GameSummaries" WHERE "BggId" = {bggId} FOR UPDATE""").AsNoTracking().SingleOrDefaultAsync(ct);
        if (game is null || !Eligible(game)) return false;
        var model = options.Value.Model;
        await db.Database.ExecuteSqlInterpolatedAsync($$"""
            UPDATE "GameSummaryDailyUsage" SET "BlockedModels" = array_remove("BlockedModels", {{model}})
            WHERE {{model}} = ANY("BlockedModels")
            """, ct);
        var now = clock.GetUtcNow();
        if (game.LeaseUntil is null || game.LeaseUntil <= now || game.NextAttemptAt is null)
            await db.GameSummaries.Where(x => x.BggId == bggId).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Attempts, 0).SetProperty(x => x.NextAttemptAt, now), ct);
        await tx.CommitAsync(ct);
        return true;
    }

    private bool Eligible(GameSummary game) => options.Value.IsAvailable &&
        (game.Source != GameDescriptionSource.BoardGameGeek || options.Value.AllowBggContent);

    private string? Display(GameSummary? game)
    {
        if (game is null) return null;
        if (game.SummarySource.HasValue && game.ShortDescriptionRu is not null &&
            (game.SummarySource != GameDescriptionSource.BoardGameGeek || options.Value.AllowBggContent))
            return game.ShortDescriptionRu;
        int limit = options.Value.MaxDescriptionLength is > 0 and <= 2000 ? options.Value.MaxDescriptionLength : 300;
        var fallback = game.Source == GameDescriptionSource.BoardGameGeek && !options.Value.AllowBggContent
            ? GameDescriptionText.FullFallback(game.Description, limit)
            : GameDescriptionText.Fallback(game.Description, limit);
        return GameDescriptionText.IsValidRussian(fallback, limit) ? fallback : null;
    }
}

public sealed record GameSummaryView(string? ShortDescriptionRu, bool Pending);
