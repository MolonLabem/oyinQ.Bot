using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using oyinQ.Bot.Data;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Collections;
using oyinQ.Bot.Features.Communities;

namespace oyinQ.Bot.Tests;

public sealed class ProfileBggCollectionSyncTests
{
    private static AppDbContext Open() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString())
        .ConfigureWarnings(x => x.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options);

    private static CampImportSelectionItem Game(long id) => new(id, CollectionItemType.BaseGame, null, $"Игра {id}", true);
    private static CampBggImport Confirmed(string username, params long[] selected) => new()
    {
        ParticipantId = 1, BggUsername = username, PublicId = Guid.NewGuid(),
        Status = CampBggImportStatus.Confirmed, ConfirmationJson = CampBggImportConfirmationSerializer.Serialize(
            new(1, selected, [], [], selected.Length, new Dictionary<CampImportSkipReason, int>()))
    };

    [Fact]
    public async Task SyncUnionsConfirmedAccountsProtectsManualAndActiveBoxesAndPreservesUnattributedImports()
    {
        await using var db = Open();
        db.Participants.AddRange(new Participant { Id = 1 }, new Participant { Id = 2 }, new Participant { Id = 3, DeletedAt = DateTimeOffset.UtcNow });
        db.Camps.Add(new Camp { Id = 7, Status = CampStatus.Active });
        db.Camps.Add(new Camp { Id = 8, Status = CampStatus.Closed });
        var campImport = Confirmed("second", 20, 40);
        campImport.CampId = 7;
        db.AddRange(Confirmed("first", 10, 30), campImport, new CampBggImport { ParticipantId = 1, BggUsername = "ignored",
            Status = CampBggImportStatus.Cancelled });
        db.CampGameContributions.AddRange(new CampGameContribution { CampId = 7, ParticipantId = 1, BggId = 30 },
            new CampGameContribution { CampId = 8, ParticipantId = 1, BggId = 10 });
        await db.SaveChangesAsync();
        var collection = new ParticipantCollectionService(db);
        await collection.UpsertAsync(1, new long[] { 10, 20, 30, 40 }.Select(id => Game(id).ToDraftItem()).ToArray(),
            CollectionItemSource.BggImport, DateTimeOffset.UtcNow, default);
        await collection.UpsertAsync(1, [Game(50).ToDraftItem()], CollectionItemSource.Manual, DateTimeOffset.UtcNow, default);
        var sync = new ProfileBggCollectionSync(db, TimeProvider.System);
        var inventory = await sync.DiscoverAsync(default);
        var target = Assert.Single(inventory.Targets);
        Assert.Equal(1, inventory.WithoutConfirmedAccount);
        Assert.Equal(["first", "second"], target.Accounts);
        Dictionary<string, IReadOnlyList<CampImportSelectionItem>> sources = new()
        {
            ["first"] = [Game(20), Game(60)], ["second"] = [Game(60), Game(70)]
        };
        Assert.Equal(new ProfileBggSyncResult(2, 1, 1, 1), await sync.ApplyAsync(target, sources, false, default));
        Assert.Equal(5, await db.ParticipantCollectionItems.CountAsync());
        Assert.Equal(new ProfileBggSyncResult(2, 1, 1, 1), await sync.ApplyAsync(target, sources, true, default));
        Assert.Equal(new long[] { 20, 30, 40, 50, 60, 70 }, await db.ParticipantCollectionItems.OrderBy(x => x.BggId).Select(x => x.BggId).ToArrayAsync());
        Assert.Equal(2, await db.CampGameContributions.CountAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => sync.ApplyAsync(target, sources, true, default));
        target = Assert.Single((await sync.DiscoverAsync(default)).Targets);
        Assert.Equal(new ProfileBggSyncResult(0, 0, 1, 1), await sync.ApplyAsync(target, sources, true, default));
        target = Assert.Single((await sync.DiscoverAsync(default)).Targets);
        sources.Remove("second");
        await Assert.ThrowsAsync<InvalidOperationException>(() => sync.ApplyAsync(target, sources, true, default));
        sources["second"] = [];
        db.Add(Confirmed("second", 90));
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => sync.ApplyAsync(target, sources, true, default));
    }

    [Fact]
    public async Task SuccessfulEmptyRefreshInvalidatesEarlierInteractiveAndCliSnapshots()
    {
        await using var db = Open();
        db.Add(new Participant { Id = 1 });
        db.Add(Confirmed("owner"));
        var oldImport = new CampBggImport
        {
            PublicId = Guid.NewGuid(), ParticipantId = 1, BggUsername = "owner",
            Status = CampBggImportStatus.Completed, ExpiresAt = DateTimeOffset.UtcNow.AddDays(1),
            DraftJson = CampBggImportDraftSerializer.Serialize(new(3, "owner", [Game(12).ToDraftItem()],
                new(["owner"], 1, [], 0)))
        };
        db.Add(oldImport);
        await db.SaveChangesAsync();
        var sync = new ProfileBggCollectionSync(db, TimeProvider.System);
        var target = Assert.Single((await sync.DiscoverAsync(default)).Targets);
        Dictionary<string, IReadOnlyList<CampImportSelectionItem>> empty = new() { ["owner"] = [] };
        Assert.Equal(new ProfileBggSyncResult(0, 0, 0, 0), await sync.ApplyAsync(target, empty, true, default));
        Dictionary<string, IReadOnlyList<CampImportSelectionItem>> old = new() { ["owner"] = [Game(12)] };
        await Assert.ThrowsAsync<InvalidOperationException>(() => sync.ApplyAsync(target, old, true, default));
        var policy = new CampParticipationPolicy(db, TimeProvider.System);
        var coordinator = new CampBggImportCoordinator(db, new(db, policy, TimeProvider.System), policy, TimeProvider.System);
        await Assert.ThrowsAsync<InvalidOperationException>(() => coordinator.ConfirmAsync(oldImport.PublicId, null, 1, [12], [], default));
        Assert.Empty(await db.ParticipantCollectionItems.ToArrayAsync());
        Assert.Equal(CampBggImportStatus.Completed, oldImport.Status);
    }

    [Fact]
    public async Task ConfirmingCompleteProfileDraftPrunesOnlyAbsentItemsAndAddsOnlySelectedItems()
    {
        await using var db = Open();
        db.Add(new Participant { Id = 1 });
        db.Add(Confirmed("first", 1, 2, 3));
        db.Add(Confirmed("second", 3));
        await db.SaveChangesAsync();
        await new ParticipantCollectionService(db).UpsertAsync(1, new long[] { 1, 2, 3 }.Select(x => Game(x).ToDraftItem()).ToArray(),
            CollectionItemSource.BggImport, DateTimeOffset.UtcNow, default);
        var draft = new CampBggImportDraft(3, "first", new long[] { 2, 4, 5 }.Select(x => Game(x).ToDraftItem()).ToArray(),
            new(["first", "second"], 2, [new(3, CollectionItemType.BaseGame)], 0));
        var job = new CampBggImport { PublicId = Guid.NewGuid(), ParticipantId = 1, BggUsername = "first",
            Status = CampBggImportStatus.Completed, ExpiresAt = DateTimeOffset.UtcNow.AddDays(1),
            DraftJson = CampBggImportDraftSerializer.Serialize(draft) };
        db.Add(job);
        await db.SaveChangesAsync();
        var policy = new CampParticipationPolicy(db, TimeProvider.System);
        var coordinator = new CampBggImportCoordinator(db, new(db, policy, TimeProvider.System), policy, TimeProvider.System);
        db.Camps.Add(new Camp { Id = 7, Status = CampStatus.Active });
        var protectedBox = new CampGameContribution { CampId = 7, ParticipantId = 1, BggId = 1 };
        db.CampGameContributions.Add(protectedBox);
        await db.SaveChangesAsync();
        var protectedReview = await coordinator.GetAsync(job.PublicId, null, 1, default);
        Assert.Empty(protectedReview.ProfileRemovals!);
        Assert.NotNull(protectedReview.ProfileRemovalToken);
        db.CampGameContributions.Remove(protectedBox);
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => coordinator.ConfirmAsync(job.PublicId, null, 1, [4], [], default, protectedReview.ProfileRemovalToken));
        var review = await coordinator.GetAsync(job.PublicId, null, 1, default);
        Assert.Equal(["Игра 1"], review.ProfileRemovals);
        Assert.Equal(3, await db.ParticipantCollectionItems.CountAsync());
        var confirmed = await coordinator.ConfirmAsync(job.PublicId, null, 1, [4], [], default, review.ProfileRemovalToken);
        var replay = await coordinator.ConfirmAsync(job.PublicId, null, 1, [5], [], default, review.ProfileRemovalToken);
        Assert.True(replay.WasAlreadyConfirmed);
        Assert.Equal(1, confirmed.Removed);
        Assert.Equal(1, replay.Removed);
        Assert.Equal(new long[] { 2, 3, 4 }, await db.ParticipantCollectionItems.OrderBy(x => x.BggId).Select(x => x.BggId).ToArrayAsync());
        Assert.Equal("first", (await db.ParticipantCollectionItems.SingleAsync(x => x.BggId == 4)).BggSourceUsername);
    }
}
