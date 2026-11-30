using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using oyinQ.Bot.Data;
using oyinQ.Bot.Integrations;
using oyinQ.Bot.Integrations.OpenAI;

namespace oyinQ.Bot.Features.Catalog;

public sealed class GameSummarySources(AppDbContext db, TimeProvider clock)
{
    // This entry point accepts provider detail responses. Collection, gathering and participant names
    // are not authoritative game metadata and must never be supplied by their respective adapters.
    public Task RecordBggSourceAsync(ExternalGame game, CancellationToken ct) =>
        StoreAsync(game.BggId.GetValueOrDefault(), GameDescriptionSource.BoardGameGeek, game.Name, game.Description,
            GameDescriptionText.CleanTaxonomy(game.Mechanics?.Select(item => item.Name)),
            GameDescriptionText.CleanTaxonomy(game.CategoryItems?.Select(item => item.Name)),
            GameDescriptionText.CleanTaxonomy(game.Subdomains?.Select(item => item.Name)), ct);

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
        return StoreAsync(bggId, GameDescriptionSource.Licensed, title, description, null, null, null, ct);
    }

    private async Task StoreAsync(long bggId, GameDescriptionSource source, string title, string? description,
        string[]? mechanics, string[]? categories, string[]? subdomains, CancellationToken ct)
    {
        if (bggId <= 0 || string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(description)) return;
        var cleanTitle = GameDescriptionText.CleanSource(title, 300);
        var cleanDescription = GameDescriptionText.CleanSource(description, 20_000);
        if (string.IsNullOrWhiteSpace(cleanTitle) || string.IsNullOrWhiteSpace(cleanDescription)) return;
        string hashInput = $"{(int)source}\n{cleanTitle}\n{cleanDescription}";
        if (mechanics is not null) hashInput += "\n" + JsonSerializer.Serialize(new[] { mechanics, categories, subdomains });
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(hashInput)));
        var now = clock.GetUtcNow();
        // Preserve the complete provider text for verbatim display. Never reset an in-flight lease:
        // its API request continues to occupy a concurrency slot until completion or expiry.
        await db.Database.ExecuteSqlInterpolatedAsync($$"""
            INSERT INTO "GameSummaries" ("BggId", "Source", "Title", "Description", "BggMechanics", "BggCategories", "BggSubdomains", "SourceHash", "Attempts")
            VALUES ({{bggId}}, {{(int)source}}, {{cleanTitle}}, {{description}}, {{mechanics}}, {{categories}}, {{subdomains}}, {{hash}}, 0)
            ON CONFLICT ("BggId") DO UPDATE SET
                "Source" = EXCLUDED."Source", "Title" = EXCLUDED."Title", "Description" = EXCLUDED."Description",
                "BggMechanics" = EXCLUDED."BggMechanics", "BggCategories" = EXCLUDED."BggCategories",
                "BggSubdomains" = EXCLUDED."BggSubdomains",
                "NextAttemptAt" = CASE WHEN "GameSummaries"."LeaseUntil" > {{now}} THEN {{now}}
                    WHEN "GameSummaries"."Attempts" >= {{GameSummaryProcessor.MaxAttempts}} THEN NULL
                    ELSE "GameSummaries"."NextAttemptAt" END,
                "SourceHash" = EXCLUDED."SourceHash", "Attempts" = 0
            WHERE "GameSummaries"."SourceHash" <> EXCLUDED."SourceHash"
              AND (EXCLUDED."Source" <> {{(int)GameDescriptionSource.BoardGameGeek}}
                   OR "GameSummaries"."Source" = EXCLUDED."Source")
            """, ct);
    }
}
