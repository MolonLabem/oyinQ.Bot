using Microsoft.EntityFrameworkCore;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Collections;
using oyinQ.Bot.Features.Communities;

namespace oyinQ.Bot.Tests;

public sealed partial class PostgreSqlStabilizationTests
{
    [PostgreSqlFact]
    public async Task MemberProfileImportRechecksMembershipAndMergesSavedSnapshotsOnce()
    {
        await using var database = await Database.CreateAsync();
        var actor = await SeedAsync(database);
        await using var db = database.Open();
        var club = await db.Clubs.AsNoTracking().SingleAsync();
        var catalog = new ClubCollectionService(db);
        await catalog.AddOrReplaceGameAsync(club.Id, new(42, "Название клуба", null, null, 2, 6, null, [new(41, "Сохранено")]),
            club.CollectionRevision, Now, default);
        var member = await db.Participants.SingleAsync();
        member.PreferredDisplayName = "Игрок клуба";
        member.TelegramUsername = "test_member";
        db.Participants.Add(new() { TelegramUserId = 67890, DisplayName = member.PreferredDisplayName });
        await db.SaveChangesAsync();
        var expansion = Item(44) with { ItemType = CollectionItemType.Expansion, ParentBggIds = [42, 43],
            Snapshot = Item().Snapshot with { ThumbnailImageUrl = "https://example.test/cover.jpg" } };
        var orphan = Item(45) with { ItemType = CollectionItemType.Expansion, ParentBggId = 55 };
        await new ParticipantCollectionService(db).UpsertAsync(actor.Id, [Item(42), Item(43), expansion, orphan],
            CollectionItemSource.Manual, Now, default);
        var membership = new ImportMembership(actor.TelegramUserId);
        var selected = Assert.Single(await catalog.FindProfilesAsync(club.Id, "Игрок клуба", membership, default));
        Assert.Equal(selected, Assert.Single(await catalog.FindProfilesAsync(club.Id, "@TEST_MEMBER", membership, default)));
        var revision = (await catalog.GetAsync(club.Id, default)).Revision;
        membership.IsMember = false;
        await Assert.ThrowsAsync<KeyNotFoundException>(() => catalog.ImportProfileAsync(club.Id, selected.PublicId, revision, membership, Now, default));
        membership.IsMember = true;
        var added = await catalog.ImportProfileAsync(club.Id, selected.PublicId, revision, membership, Now, default);
        Assert.Equal(new ClubProfileImportResult(2, 1, 2, 1), added);
        db.ChangeTracker.Clear();
        var saved = await catalog.GetAsync(club.Id, default);
        Assert.Equal(revision + 1, saved.Revision);
        var existing = saved.Collection.Games.Single(game => game.BggId == 42);
        Assert.Equal("Название клуба", existing.Name);
        Assert.Equal(new long[] { 41, 44 }, existing.Expansions.Select(x => x.BggId).Order());
        var linkedExpansion = Assert.Single(saved.Collection.Games.Single(game => game.BggId == 43).Expansions);
        Assert.Equal(44, linkedExpansion.BggId);
        Assert.Equal(expansion.Snapshot.ThumbnailImageUrl, linkedExpansion.ThumbnailImageUrl);
        await Assert.ThrowsAsync<ClubCollectionConflictException>(() => catalog.ImportProfileAsync(club.Id, selected.PublicId, revision, membership, Now, default));
        Assert.Equal(new ClubProfileImportResult(2, 0, 0, 1),
            await catalog.ImportProfileAsync(club.Id, selected.PublicId, saved.Revision, membership, Now, default));
        Assert.Equal(saved.Revision, (await catalog.GetAsync(club.Id, default)).Revision);
        Assert.Equal(4, await db.ParticipantCollectionItems.CountAsync());
        var consumer = new Club { BotChat = new() { Key = "consumer", Name = "Клуб", TelegramChatId = -99001,
            Mode = oyinQ.Bot.Common.Options.BotMode.Club, TimeZoneId = "UTC" }, SourceClubId = club.Id };
        db.Clubs.Add(consumer);
        await db.SaveChangesAsync();
        var linked = await catalog.GetAsync(consumer.Id, default);
        Assert.False(linked.CanEdit);
        Assert.Equal(2, linked.Collection.Games.Count);
        await Assert.ThrowsAsync<InvalidOperationException>(() => catalog.ImportProfileAsync(consumer.Id, selected.PublicId, linked.Revision, membership, Now, default));
    }

    private sealed class ImportMembership(long memberId) : ICommunityMembershipVerifier
    {
        public bool IsMember { get; set; } = true;
        public Task<bool> IsMemberAsync(long chatId, long telegramUserId, CancellationToken ct) =>
            Task.FromResult(IsMember && chatId == -10012345 && telegramUserId == memberId);
    }
}
