using Microsoft.EntityFrameworkCore;
using oyinQ.Bot.Data;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Integrations.BoardGameGeek;

namespace oyinQ.Bot.Features.Collections;

public sealed record ClubCollectionState(
    ClubCollectionDocument Collection,
    long Revision,
    DateTimeOffset UpdatedAt, bool CanEdit = true, long? SourceClubId = null);

public sealed class ClubCollectionConflictException(long currentRevision)
    : InvalidOperationException("Коллекция была изменена другим администратором.")
{
    public long CurrentRevision { get; } = currentRevision;
}

public sealed partial class ClubCollectionService(AppDbContext dbContext)
{
    public async Task<ClubCollectionState> GetAsync(long clubId, CancellationToken cancellationToken)
    {
        var club = await dbContext.Clubs.AsNoTracking().SingleAsync(x => x.Id == clubId, cancellationToken);
        var source = await new SharedCollectionReader(dbContext).SourceAsync(clubId, cancellationToken);
        return new(source.ReadCollection(), source.CollectionRevision, source.UpdatedAt, club.SourceClubId is null,
            club.SourceClubId is null ? null : source.Id);
    }

    public async Task AddOrReplaceGameAsync(
        long clubId,
        ClubCollectionGame game,
        long expectedRevision,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        var club = await LockClubAsync(clubId, cancellationToken);
        EnsureRevision(club, expectedRevision);
        club.EnsureOwnCollection();
        var current = club.ReadCollection();
        club.ReplaceCollection(ClubCollectionEditor.AddOrReplace(current, game), now);
        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<bool> RemoveGameAsync(
        long clubId,
        long bggId,
        long expectedRevision,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        var club = await LockClubAsync(clubId, cancellationToken);
        EnsureRevision(club, expectedRevision);
        club.EnsureOwnCollection();
        var current = club.ReadCollection();
        var updated = ClubCollectionEditor.Remove(current, bggId);
        if (updated.Games.Count == current.Games.Count)
        {
            await transaction.CommitAsync(cancellationToken);
            return false;
        }
        club.ReplaceCollection(updated, now);
        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task ReplaceAsync(
        long clubId,
        ClubCollectionDocument document,
        long expectedRevision,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ClubCollectionSerializer.Validate(document);
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        var club = await LockClubAsync(clubId, cancellationToken);
        EnsureRevision(club, expectedRevision);
        club.ReplaceCollection(document, now);
        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task CopyFromClubAsync(
        long clubId,
        long sourceClubId,
        long expectedRevision,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (clubId == sourceClubId)
            throw new InvalidOperationException("Выберите другой клуб как источник коллекции.");
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        // Serialize link changes across instances, including reciprocal link attempts.
        await dbContext.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(719834215)", cancellationToken);
        var club = await LockClubAsync(clubId, cancellationToken);
        EnsureRevision(club, expectedRevision);
        _ = await new SharedCollectionReader(dbContext).SourceAsync(sourceClubId, cancellationToken, clubId);
        if (club.SourceClubId == sourceClubId) { await transaction.CommitAsync(cancellationToken); return; }
        club.SourceClubId = sourceClubId;
        club.CollectionRevision++;
        club.UpdatedAt = now;
        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private async Task<Club> LockClubAsync(long clubId, CancellationToken cancellationToken) =>
        await dbContext.Clubs
            .FromSqlInterpolated($"SELECT * FROM \"Clubs\" WHERE \"Id\" = {clubId} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken)
        ?? throw new KeyNotFoundException("Клуб не найден.");

    private static void EnsureRevision(Club club, long expectedRevision)
    {
        if (club.CollectionRevision != expectedRevision)
            throw new ClubCollectionConflictException(club.CollectionRevision);
    }
}

public static class ClubCollectionEditor
{
    public static ClubBggImportMergeResult Merge(ClubCollectionDocument current,
        IEnumerable<CampBggImportDraftItem> items, bool refreshMetadata)
    {
        var games = current.Games.ToDictionary(game => game.BggId);
        var imported = items.DistinctBy(item => (item.BggId, item.ItemType)).ToArray();
        foreach (var item in imported.Where(item => item.ItemType == CollectionItemType.BaseGame))
        {
            var game = item.Snapshot.ToCollectionGame(item.BggId);
            if (!games.TryAdd(item.BggId, game) && refreshMetadata)
                games[item.BggId] = game with { Expansions = games[item.BggId].Expansions };
        }
        var links = new List<(long Parent, ClubCollectionExpansion Expansion)>();
        var orphans = 0;
        foreach (var item in imported.Where(item => item.ItemType == CollectionItemType.Expansion))
        {
            var parents = item.ParentBggIds ?? item.Snapshot.ParentBggIds ?? (item.ParentBggId is { } parent ? [parent] : []);
            var included = parents.Distinct().Where(games.ContainsKey).ToArray();
            if (included.Length == 0) orphans++;
            var expansion = item.Snapshot.ToExpansion(item.BggId);
            links.AddRange(included.Select(id => (id, expansion)));
        }
        var addedExpansions = 0;
        foreach (var group in links.GroupBy(link => link.Parent))
        {
            var game = games[group.Key];
            var existing = game.Expansions.Select(expansion => expansion.BggId).ToHashSet();
            var incoming = group.Select(link => link.Expansion).ToArray();
            var additions = incoming.Where(expansion => !existing.Contains(expansion.BggId)).ToArray();
            addedExpansions += additions.Length;
            var merged = refreshMetadata ? BggGameMapper.MergeEnrichedExpansions(game.Expansions, incoming)
                : game.Expansions.Concat(additions);
            games[group.Key] = game with { Expansions = merged.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToArray() };
        }
        return new(new(ClubCollectionDocument.CurrentVersion, games.Values.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToArray()),
            games.Count - current.Games.Count, addedExpansions, orphans);
    }

    public static ClubCollectionDocument AddOrReplace(ClubCollectionDocument document, ClubCollectionGame game) =>
        new(
            ClubCollectionDocument.CurrentVersion,
            document.Games.Where(value => value.BggId != game.BggId)
                .Append(game)
                .OrderBy(value => value.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray());

    public static ClubCollectionDocument Remove(ClubCollectionDocument document, long bggId) =>
        new(
            ClubCollectionDocument.CurrentVersion,
            document.Games.Where(value => value.BggId != bggId).ToArray());
}
