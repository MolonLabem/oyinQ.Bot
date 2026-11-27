using Microsoft.EntityFrameworkCore;
using oyinQ.Bot.Data;
using oyinQ.Bot.Data.Entities;

namespace oyinQ.Bot.Features.Collections;

public sealed record ClubBggSyncTarget(long ClubId, string BggUsername, long SourceJobId, DateTimeOffset UpdatedAt);
public sealed record ClubBggSyncResult(int Added, int Removed, int PreservedUnattributed, bool FirstSync);

internal static class ClubBggSources
{
    public static string Serialize(string username, IReadOnlyList<CampImportSelectionItem> items) =>
        CampBggImportDraftSerializer.Serialize(new(CampBggImportDraft.CurrentVersion, username,
            items.Select(x => x.ToDraftItem()).ToArray()));

    public static async Task<ClubCollectionDocument> ComposeAsync(AppDbContext db, long clubId,
        ClubCollectionDocument baseline, CancellationToken ct)
    {
        var latest = db.ClubBggImports.Where(x => x.ClubId == clubId && x.Status == ClubBggImportStatus.Completed)
            .GroupBy(x => x.BggUsername.ToLower()).Select(group => group.Max(x => x.Id));
        var sources = await db.ClubBggImports.AsNoTracking().Where(x => latest.Contains(x.Id) && x.SourceCollectionJson != null)
            .OrderByDescending(x => x.Id).Select(x => x.SourceCollectionJson).ToArrayAsync(ct);
        var items = sources.SelectMany(json => CampBggImportDraftSerializer.Deserialize(json).Items);
        return ClubCollectionEditor.Merge(baseline, items, true).Document;
    }
}

public sealed partial class ClubBggImportService
{
    public async Task<IReadOnlyList<ClubBggSyncTarget>> GetSyncTargetsAsync(CancellationToken ct)
    {
        var rows = await dbContext.ClubBggImports.AsNoTracking().Where(x => x.Status == ClubBggImportStatus.Completed
            && x.Club.SourceClubId == null && x.Club.BotChat.IsActive && x.Club.BotChat.DeletedAt == null)
            .OrderByDescending(x => x.Id).Select(x => new ClubBggSyncTarget(x.ClubId, x.BggUsername, x.Id, x.UpdatedAt)).ToArrayAsync(ct);
        return rows.DistinctBy(x => (x.ClubId, x.BggUsername.ToLowerInvariant())).ToArray();
    }

    public async Task<ClubBggSyncResult> SynchronizeAsync(ClubBggSyncTarget target,
        IReadOnlyList<CampImportSelectionItem> selection, bool apply, CancellationToken cancellationToken)
    {
        var serialized = ClubBggSources.Serialize(target.BggUsername, selection);
        await using var tx = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        var clubs = apply ? dbContext.Clubs.FromSqlInterpolated(
            $"SELECT * FROM \"Clubs\" WHERE \"Id\" = {target.ClubId} FOR UPDATE") : dbContext.Clubs.AsNoTracking();
        var club = await clubs.SingleAsync(x => x.Id == target.ClubId, cancellationToken);
        if (apply) await dbContext.Entry(club).ReloadAsync(cancellationToken);
        club.EnsureOwnCollection();
        if (!await dbContext.OyinQCommunities.AnyAsync(x => x.Key == club.BotChatKey
                && x.IsActive && x.DeletedAt == null, cancellationToken))
            throw new InvalidOperationException("Клуб больше не активен.");
        var username = target.BggUsername.ToLowerInvariant();
        var jobs = dbContext.ClubBggImports.Where(x => x.ClubId == target.ClubId
            && x.BggUsername.ToLower() == username && x.Status == ClubBggImportStatus.Completed);
        var job = await jobs.OrderByDescending(x => x.Id).FirstAsync(cancellationToken);
        if (apply) await dbContext.Entry(job).ReloadAsync(cancellationToken);
        if (job.Id != target.SourceJobId || job.UpdatedAt != target.UpdatedAt)
            throw new InvalidOperationException("Импорт клуба уже обновлён.");
        var first = job.SourceCollectionJson is null;
        var old = first ? [] : CampBggImportDraftSerializer.Deserialize(job.SourceCollectionJson).Items
            .Select(x => (x.BggId, x.ItemType)).ToHashSet();
        var current = selection.Select(x => (x.BggId, x.ItemType)).ToHashSet();
        var baseline = ClubCollectionSerializer.Deserialize(club.ManualCollectionJson ?? club.CollectionJson);
        var preserved = baseline.Games.SelectMany(g => g.Expansions.Select(e => (e.BggId, CollectionItemType.Expansion))
            .Append((g.BggId, CollectionItemType.BaseGame))).Distinct().Except(current).Count();
        if (apply)
        {
            ClubLiveCollection.Initialize(club);
            job.SourceCollectionJson = serialized;
            var now = timeProvider.GetUtcNow();
            // Mark even an unchanged fetch as newer than overlapping, older observations.
            job.UpdatedAt = now >= job.UpdatedAt.AddMicroseconds(1) ? now : job.UpdatedAt.AddMicroseconds(1);
            await dbContext.SaveChangesAsync(cancellationToken);
            await ClubLiveCollection.RebuildAsync(dbContext, club, timeProvider.GetUtcNow(), cancellationToken);
        }
        await tx.CommitAsync(cancellationToken);
        return new(current.Except(old).Count(), old.Except(current).Count(), preserved, first);
    }
}
