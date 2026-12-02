using Microsoft.EntityFrameworkCore;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Common.Options;
using oyinQ.Bot.Features.Catalog;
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
        await Assert.ThrowsAsync<InvalidOperationException>(() => catalog.RemoveGameAsync(club.Id, 43, saved.Revision, Now, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => catalog.AddOrReplaceGameAsync(club.Id,
            saved.Collection.Games.Single(x => x.BggId == 43), saved.Revision, Now, default));
        Assert.Equal(expansion.Snapshot.ThumbnailImageUrl, linkedExpansion.ThumbnailImageUrl);
        await Assert.ThrowsAsync<ClubCollectionConflictException>(() => catalog.ImportProfileAsync(club.Id, selected.PublicId, revision, membership, Now, default));
        Assert.Equal(new ClubProfileImportResult(2, 0, 0, 1),
            await catalog.ImportProfileAsync(club.Id, selected.PublicId, saved.Revision, membership, Now, default));
        Assert.Equal(saved.Revision, (await catalog.GetAsync(club.Id, default)).Revision);
        Assert.Equal(4, await db.ParticipantCollectionItems.CountAsync());
        Assert.Equal(4, await db.ClubImportItems.CountAsync());
        var games = new GameCatalogService(db, null!, Time);
        var filter = new CatalogQuery(null, null, [], [], "name", ImportedBy: selected.PublicId);
        var imported = await games.ListAsync(club.BotChatKey, BotMode.Club, actor.TelegramUserId, filter, default);
        Assert.Equal(2, imported.Total);
        Assert.All(imported.Items, item => Assert.False(item.ImportedExpansionsOnly));
        Assert.All(imported.Items, item => Assert.Equal(44, Assert.Single(item.Expansions!).BggId));
        Assert.Equal(new CatalogImportMember(selected.PublicId, selected.DisplayName), Assert.Single(imported.Filters.ImportMembers!));
        Assert.Empty((await games.ListAsync(club.BotChatKey, BotMode.Club, actor.TelegramUserId,
            filter with { ImportedBy = Guid.NewGuid() }, default)).Items);
        var consumer = new Club { BotChat = new() { Key = "consumer", Name = "Клуб", TelegramChatId = -99001,
            Mode = oyinQ.Bot.Common.Options.BotMode.Club, TimeZoneId = "UTC" }, SourceClubId = club.Id };
        db.Clubs.Add(consumer);
        await db.SaveChangesAsync();
        var linked = await catalog.GetAsync(consumer.Id, default);
        Assert.False(linked.CanEdit);
        Assert.Equal(2, linked.Collection.Games.Count);
        await Assert.ThrowsAsync<InvalidOperationException>(() => catalog.ImportProfileAsync(consumer.Id, selected.PublicId, linked.Revision, membership, Now, default));
        var consumerResult = await games.ListAsync(consumer.BotChatKey, BotMode.Club, actor.TelegramUserId, filter, default);
        Assert.Empty(consumerResult.Items);
        Assert.Empty(consumerResult.Filters.ImportMembers!);

        var other = await db.Participants.SingleAsync(x => x.TelegramUserId == 67890);
        await new ParticipantCollectionService(db).UpsertAsync(other.Id, [expansion], CollectionItemSource.Manual, Now, default);
        await catalog.ImportProfileAsync(club.Id, other.PublicId, saved.Revision, new ImportMembership(other.TelegramUserId), Now, default);
        await new ParticipantCollectionService(db).RemoveAsync(other.Id, expansion.BggId, CollectionItemType.Expansion, default);
        var expansionOnly = await games.ListAsync(club.BotChatKey, BotMode.Club, actor.TelegramUserId,
            filter with { ImportedBy = other.PublicId }, default);
        Assert.Empty(expansionOnly.Items);
        var ownership = new ParticipantCollectionService(db);
        await ownership.UpsertAsync(other.Id, [Item(777)], CollectionItemSource.Manual, Now, default);
        Assert.Contains((await catalog.GetAsync(consumer.Id, default)).Collection.Games, x => x.BggId == 777);
        await ownership.RemoveAsync(other.Id, 777, CollectionItemType.BaseGame, default);
        Assert.DoesNotContain((await catalog.GetAsync(consumer.Id, default)).Collection.Games, x => x.BggId == 777);
        var current = await catalog.GetAsync(club.Id, default);
        Assert.Equal(2, (await catalog.LinkedProfilesAsync(club.Id, default)).Length);
        await Assert.ThrowsAsync<ClubCollectionConflictException>(() => catalog.UnlinkProfileAsync(club.Id, other.PublicId,
            current.Revision - 1, Now, default));
        await catalog.UnlinkProfileAsync(club.Id, other.PublicId, current.Revision, Now, default);
        await ownership.UpsertAsync(other.Id, [Item(888)], CollectionItemSource.Manual, Now, default);
        Assert.DoesNotContain((await catalog.GetAsync(club.Id, default)).Collection.Games, x => x.BggId == 888);
        await catalog.ImportProfileAsync(club.Id, other.PublicId, current.Revision, new ImportMembership(other.TelegramUserId), Now, default);
        var handler = new Integrations.Telegram.TelegramUpdateHandler(db, null!, null!, null!, null!, null!,
            new Features.Admin.PostingTopicService(db, null!, null!, Time), null!, null!, null!, null!, null!, null!, null!);
        var leftMessage = new Telegram.Bot.Types.Update { Message = new() {
            Chat = new() { Id = -10012345, Type = Telegram.Bot.Types.Enums.ChatType.Supergroup },
            From = new() { Id = actor.TelegramUserId, FirstName = "Администратор" },
            LeftChatMember = new() { Id = other.TelegramUserId, FirstName = "Участник" }
        } };
        await handler.HandleAsync(leftMessage, default);
        await handler.HandleAsync(leftMessage, default);
        Assert.Single(await catalog.LinkedProfilesAsync(club.Id, default));
        current = await catalog.GetAsync(club.Id, default);
        Assert.DoesNotContain(current.Collection.Games, x => x.BggId == 888);
        await catalog.ReplaceAsync(club.Id, new(2, [existing with { Expansions = [] }]), current.Revision, Now, default);
        Assert.Equal(4, await db.ClubImportItems.CountAsync());
        db.ChangeTracker.Clear();
        await ProfileDeletion(db).DeleteAsync(actor.TelegramUserId, default);
        Assert.False(await db.ClubImportItems.AnyAsync());
        Assert.Single((await catalog.GetAsync(club.Id, default)).Collection.Games);
    }

    [PostgreSqlFact]
    public async Task MemberProfileSuggestionsMatchNamesAndUsernamesWithinClubMembership()
    {
        await using var database = await Database.CreateAsync();
        var actor = await SeedAsync(database);
        await using var db = database.Open();
        var club = await db.Clubs.AsNoTracking().SingleAsync();
        var first = await db.Participants.SingleAsync();
        first.PreferredDisplayName = "Иван";
        first.TelegramUsername = "ivan";
        var second = new Participant { TelegramUserId = 900001, DisplayName = "Иван Петров", TelegramUsername = "ivan_petrov" };
        var outsider = new Participant { TelegramUserId = 900002, DisplayName = "Иван", TelegramUsername = "ivan_outside" };
        var deleted = new Participant { TelegramUserId = 900003, DisplayName = "Иванов", DeletedAt = Now };
        db.Participants.AddRange(second, outsider, deleted);
        db.Participants.AddRange(Enumerable.Range(0, 22).Select(index => new Participant
            { TelegramUserId = 910000 + index, DisplayName = $"Другой {index}", TelegramUsername = $"dummy_{index}" }));
        await db.SaveChangesAsync();

        var membership = new ImportMembership(actor.TelegramUserId, second.TelegramUserId, deleted.TelegramUserId);
        var service = new ClubCollectionService(db);
        Assert.Equal(new[] { first.PublicId, second.PublicId },
            (await service.FindProfilesAsync(club.Id, "иВАН", membership, default, suggestions: true)).Select(person => person.PublicId));
        Assert.Equal(second.PublicId, Assert.Single(await service.FindProfilesAsync(club.Id, "Пет", membership, default, suggestions: true)).PublicId);
        Assert.Equal(second.PublicId, Assert.Single(await service.FindProfilesAsync(club.Id, "@IVAN_", membership, default, suggestions: true)).PublicId);
        Assert.Empty(await service.FindProfilesAsync(club.Id, "@ivan%", membership, default, suggestions: true));
        Assert.Empty(await service.FindProfilesAsync(club.Id, "Пет", membership, default));
        Assert.DoesNotContain(deleted.TelegramUserId, membership.Checked);
        membership.Checked.Clear();
        Assert.Empty(await service.FindProfilesAsync(club.Id, "@du", membership, default, suggestions: true));
        Assert.InRange(membership.Checked.Count, 1, 16);
    }

    private sealed class ImportMembership(params long[] memberIds) : ICommunityMembershipVerifier
    {
        public bool IsMember { get; set; } = true;
        public List<long> Checked { get; } = [];
        public Task<bool> IsMemberAsync(long chatId, long telegramUserId, CancellationToken ct)
        {
            Checked.Add(telegramUserId);
            return Task.FromResult(IsMember && chatId == -10012345 && memberIds.Contains(telegramUserId));
        }
    }
}
