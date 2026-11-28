using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using oyinQ.Bot.Common.Options;
using oyinQ.Bot.Data;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Integrations.OpenAI;

namespace oyinQ.Bot.Features.Catalog;

public sealed class GameSummaryService(AppDbContext db, IOptions<OpenAiOptions> options, TimeProvider clock,
    ILogger<GameSummaryService>? logger = null)
{
    // This entry point accepts provider detail responses. Collection, gathering and participant names
    // are not authoritative game metadata and must never be supplied by their respective adapters.
    public Task RecordBggSourceAsync(long bggId, string title, string? description, CancellationToken ct) =>
        StoreAsync(bggId, GameDescriptionSource.BoardGameGeek, title, description, ct);

    // The caller verifies the global administrator and the right to process/share this specific text.
    public Task SetLicensedSourceAsync(long bggId, string title, string description, CancellationToken ct)
    {
        if (bggId <= 0 || string.IsNullOrWhiteSpace(title) || title.Length > 300 ||
            string.IsNullOrWhiteSpace(description) || description.Length > 20_000 ||
            description.Contains('\0') ||
            string.IsNullOrWhiteSpace(GameDescriptionText.CleanSource(title, 300)) ||
            string.IsNullOrWhiteSpace(GameDescriptionText.CleanSource(description, 20_000)))
            throw new ArgumentException("Укажите название игры и исходное описание до 20 000 символов.");
        if (GameDescriptionText.HasPrivateMarkers(title) || GameDescriptionText.HasPrivateMarkers(description))
            throw new ArgumentException("Проверьте, что в тексте нет контактных данных, ссылок или ключей доступа.");
        return StoreAsync(bggId, GameDescriptionSource.Licensed, title, description, ct);
    }

    private async Task StoreAsync(long bggId, GameDescriptionSource source, string title, string? description, CancellationToken ct)
    {
        if (bggId <= 0 || string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(description)) return;
        var cleanTitle = GameDescriptionText.CleanSource(title, 300);
        var cleanDescription = GameDescriptionText.CleanSource(description, 20_000);
        if (string.IsNullOrWhiteSpace(cleanTitle) || string.IsNullOrWhiteSpace(cleanDescription)) return;
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{(int)source}\n{cleanTitle}\n{cleanDescription}")));
        var now = clock.GetUtcNow();
        // Preserve the complete provider text for verbatim display. Never reset an in-flight lease:
        // its API request continues to occupy a concurrency slot until completion or expiry.
        await db.Database.ExecuteSqlInterpolatedAsync($$"""
            INSERT INTO "GameSummaries" ("BggId", "Source", "Title", "Description", "SourceHash", "Attempts")
            VALUES ({{bggId}}, {{(int)source}}, {{cleanTitle}}, {{description}}, {{hash}}, 0)
            ON CONFLICT ("BggId") DO UPDATE SET
                "Source" = EXCLUDED."Source", "Title" = EXCLUDED."Title", "Description" = EXCLUDED."Description",
                "NextAttemptAt" = CASE WHEN "GameSummaries"."LeaseUntil" > {{now}} THEN {{now}}
                    WHEN "GameSummaries"."Attempts" >= {{GameSummaryProcessor.MaxAttempts}} THEN NULL
                    ELSE "GameSummaries"."NextAttemptAt" END,
                "SourceHash" = EXCLUDED."SourceHash", "Attempts" = 0
            WHERE "GameSummaries"."SourceHash" <> EXCLUDED."SourceHash"
              AND (EXCLUDED."Source" <> {{(int)GameDescriptionSource.BoardGameGeek}}
                   OR "GameSummaries"."Source" = EXCLUDED."Source")
            """, ct);
    }

    public async Task<string?> ReadAsync(long bggId, CancellationToken ct) =>
        Display(await db.GameSummaries.AsNoTracking().SingleOrDefaultAsync(x => x.BggId == bggId, ct));

    public async Task<string?> DemandAsync(long bggId, CancellationToken ct)
    {
        var game = await db.GameSummaries.AsNoTracking().SingleOrDefaultAsync(x => x.BggId == bggId, ct);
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
        return game.Source == GameDescriptionSource.BoardGameGeek && !options.Value.AllowBggContent
            ? GameDescriptionText.FullFallback(game.Description, limit)
            : GameDescriptionText.Fallback(game.Description, limit);
    }
}
