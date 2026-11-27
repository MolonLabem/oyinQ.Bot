using Microsoft.EntityFrameworkCore;
using oyinQ.Bot.Data;
using oyinQ.Bot.Data.Entities;

namespace oyinQ.Bot.Features.Collections;

internal static class ClubLiveCollection
{
    public static void Initialize(Club club) => club.ManualCollectionJson ??= club.CollectionJson;

    public static async Task RefreshParticipantAsync(AppDbContext db, long participantId, DateTimeOffset now,
        CancellationToken ct, bool unlink = false)
    {
        var links = await db.ClubProfileLinks.Where(x => x.ParticipantId == participantId)
            .OrderBy(x => x.ClubId).ToArrayAsync(ct);
        foreach (var link in links)
        {
            var club = await LockClubAsync(db, link.ClubId, ct);
            if (club.SourceClubId != null || !await db.ClubProfileLinks.AnyAsync(
                    x => x.ClubId == club.Id && x.ParticipantId == participantId, ct)) continue;
            if (unlink)
            {
                db.Remove(link);
                await db.SaveChangesAsync(ct);
            }
            await RebuildAsync(db, club, now, ct);
        }
    }

    internal static async Task<Club> LockClubAsync(AppDbContext db, long id, CancellationToken ct)
    {
        var clubs = db.Database.IsRelational()
            ? db.Clubs.FromSqlInterpolated($"SELECT * FROM \"Clubs\" WHERE \"Id\" = {id} FOR UPDATE")
            : db.Clubs;
        var club = await clubs.SingleOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new KeyNotFoundException("Клуб не найден.");
        // A long-lived context may already track a version from before the lock was acquired.
        await db.Entry(club).ReloadAsync(ct);
        return club;
    }

    public static async Task RebuildAsync(AppDbContext db, Club club, DateTimeOffset now, CancellationToken ct)
    {
        Initialize(club);
        var manual = ClubCollectionSerializer.Deserialize(club.ManualCollectionJson!);

        var owners = db.ClubProfileLinks.Where(x => x.ClubId == club.Id).Select(x => x.ParticipantId);
        var rows = await db.ParticipantCollectionItems.AsNoTracking().Where(x => owners.Contains(x.ParticipantId)
            && x.Participant.DeletedAt == null).OrderBy(x => x.ParticipantId).ThenBy(x => x.BggId).ToArrayAsync(ct);
        var items = rows.Select(x => (x.ParticipantId, Item: new CampBggImportDraftItem(x.BggId, x.ItemType,
            x.ParentBggId, x.ReadSnapshot()))).ToArray();
        var bases = ClubCollectionEditor.Merge(manual, items.Where(x => x.Item.ItemType == CollectionItemType.BaseGame)
            .Select(x => x.Item), false).Document;
        var published = await ClubBggSources.ComposeAsync(db, club.Id, bases, ct);

        var expected = new HashSet<(long Owner, long Game, long Item)>();
        foreach (var group in items.GroupBy(x => x.ParticipantId))
        {
            var edges = new HashSet<(long Game, long Item)>();
            published = ClubCollectionEditor.Merge(published, group.Select(x => x.Item), false, edges).Document;
            expected.UnionWith(edges.Select(x => (group.Key, x.Game, x.Item)));
        }
        var existing = await db.ClubImportItems.Where(x => x.ClubId == club.Id).ToArrayAsync(ct);
        foreach (var edge in existing)
            if (!expected.Remove((edge.ParticipantId, edge.GameBggId, edge.ItemBggId))) db.Remove(edge);
        db.ClubImportItems.AddRange(expected.Select(x => new ClubImportItem
            { ClubId = club.Id, ParticipantId = x.Owner, GameBggId = x.Game, ItemBggId = x.Item }));
        club.ReplaceCollection(published, now);
        await db.SaveChangesAsync(ct);
    }
}
