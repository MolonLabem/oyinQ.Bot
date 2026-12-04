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
        EnsureEnabled(club);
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
        var current = ClubCollectionSerializer.Deserialize(club.ManualCollectionJson ?? club.CollectionJson);
        if (club.ManualCollectionJson is not null && club.ReadCollection().Games.SingleOrDefault(x => x.BggId == game.BggId) is { } published)
        {
            var manual = current.Games.SingleOrDefault(x => x.BggId == game.BggId);
            if (manual is null) throw LinkedGameError();
            var inherited = published.Expansions.Select(x => x.BggId).Except(manual.Expansions.Select(x => x.BggId)).ToHashSet();
            if (inherited.Except(game.Expansions.Select(x => x.BggId)).Any())
                throw new InvalidOperationException("Уберите дополнение в связанном профиле OiynQ или коллекции BGG.");
            game = game with { Expansions = game.Expansions.Where(x => !inherited.Contains(x.BggId)).ToArray() };
        }
        await ReplaceAndPruneAsync(dbContext, club, ClubCollectionEditor.AddOrReplace(current, game), now, cancellationToken);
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
        var current = ClubCollectionSerializer.Deserialize(club.ManualCollectionJson ?? club.CollectionJson);
        var updated = ClubCollectionEditor.Remove(current, bggId);
        if (updated.Games.Count == current.Games.Count)
        {
            if (club.ReadCollection().Games.Any(x => x.BggId == bggId)) throw LinkedGameError();
            await transaction.CommitAsync(cancellationToken);
            return false;
        }
        await ReplaceAndPruneAsync(dbContext, club, updated, now, cancellationToken);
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
        await ReplaceAndPruneAsync(dbContext, club, document, now, cancellationToken);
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
        EnsureEnabled(club);
        EnsureEnabled(await dbContext.Clubs.AsNoTracking().SingleAsync(x => x.Id == sourceClubId, cancellationToken));
        var selectedSource = await dbContext.Clubs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == sourceClubId, cancellationToken)
            ?? throw new KeyNotFoundException("Исходный клуб не найден.");
        EnsureEnabled(selectedSource);
        _ = await new SharedCollectionReader(dbContext).SourceAsync(sourceClubId, cancellationToken, clubId);
        if (club.SourceClubId == sourceClubId) { await transaction.CommitAsync(cancellationToken); return; }
        await dbContext.ClubImportItems.Where(x => x.ClubId == clubId).ExecuteDeleteAsync(cancellationToken);
        await dbContext.ClubProfileLinks.Where(x => x.ClubId == clubId).ExecuteDeleteAsync(cancellationToken);
        club.SourceClubId = sourceClubId;
        club.CollectionRevision++;
        club.UpdatedAt = now;
        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    internal static async Task<bool> ReplaceAndPruneAsync(AppDbContext db, Club club, ClubCollectionDocument document,
        DateTimeOffset now, CancellationToken ct)
    {
        if (club.ManualCollectionJson is null) return club.ReplaceCollection(document, now);
        var revision = club.CollectionRevision;
        club.ManualCollectionJson = ClubCollectionSerializer.Serialize(document);
        await ClubLiveCollection.RebuildAsync(db, club, now, ct);
        return revision != club.CollectionRevision;
    }

    private async Task<Club> LockClubAsync(long clubId, CancellationToken cancellationToken)
    {
        var club = await ClubLiveCollection.LockClubAsync(dbContext, clubId, cancellationToken);
        EnsureEnabled(club);
        return club;
    }

    internal static void EnsureEnabled(Club club)
    {
        if (!club.UsesSharedCollection)
            throw new InvalidOperationException("Клуб работает в режиме сборов без общей коллекции.");
    }

    private static InvalidOperationException LinkedGameError() =>
        new("Игра входит в связанную коллекцию. Измените её в профиле OiynQ или в коллекции BGG.");

    private static void EnsureRevision(Club club, long expectedRevision)
    {
        if (club.CollectionRevision != expectedRevision)
            throw new ClubCollectionConflictException(club.CollectionRevision);
    }
}

public static class ClubCollectionEditor
{
    public static ClubBggImportMergeResult Merge(ClubCollectionDocument current,
        IEnumerable<CampBggImportDraftItem> items, bool refreshMetadata, ISet<(long Game, long Item)>? accepted = null)
    {
        var games = current.Games.ToDictionary(game => game.BggId);
        var imported = items.DistinctBy(item => (item.BggId, item.ItemType)).ToArray();
        foreach (var item in imported.Where(item => item.ItemType == CollectionItemType.BaseGame))
        {
            accepted?.Add((item.BggId, item.BggId));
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
            foreach (var id in included) accepted?.Add((id, item.BggId));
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
