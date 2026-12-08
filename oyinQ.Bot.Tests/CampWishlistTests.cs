using Microsoft.EntityFrameworkCore;
using oyinQ.Bot.Common.Options;
using oyinQ.Bot.Data;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Catalog;
using oyinQ.Bot.Features.Collections;
using oyinQ.Bot.Features.Communities;
using oyinQ.Bot.Features.Gatherings;
using oyinQ.Bot.Features.Notifications;

namespace oyinQ.Bot.Tests;

public sealed class CampWishlistTests
{
    [Fact]
    public async Task CreationLeavesTheListAndDetailsWhenTheViewersAttendanceDaysPass()
    {
        await using var f = new PlanningFixture();
        var s = await CampWishSeed.Create(f.Db, f.Clock);
        var service = s.Service(f.Db, f.Clock);
        Assert.True((await service.ListAsync("camp-wishes", s.A.Id, new(), default)).CanCreateGathering);

        f.Clock.Now = f.Clock.Now.AddDays(2);

        var list = await service.ListAsync("camp-wishes", s.A.Id, new(), default);
        var details = await service.DetailsAsync("camp-wishes", s.A.Id, 42, default);
        var profile = System.Text.Json.JsonSerializer.SerializeToElement(await service.ProfileAsync("camp-wishes", s.A.Id, s.Owner.PublicId, null, "games", 1, default));
        Assert.True(list.CanAct);
        Assert.True(details.CanAct);
        Assert.False(list.CanCreateGathering);
        Assert.False(details.CanCreateGathering);
        Assert.False(profile.GetProperty("CanCreateGathering").GetBoolean());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OwnerAndOutgoingRequestShowUnavailableWhenEitherParticipantDropsRequestedDay(bool requesterDropsDay)
    {
        await using var f = new PlanningFixture();
        var s = await CampWishSeed.Create(f.Db, f.Clock);
        await s.Act(f.Db, f.Clock, s.A.Id, "request", s.Owner.PublicId, dates: [s.Day]);
        var changedParticipant = requesterDropsDay ? s.A.Id : s.Owner.Id;
        var changedDay = await f.Db.CampRegistrationDays.SingleAsync(x =>
            x.CampRegistration.ParticipantId == changedParticipant && x.Date == s.Day);
        f.Db.CampRegistrationDays.Remove(changedDay);
        await f.Db.SaveChangesAsync();

        var details = await s.Service(f.Db, f.Clock).DetailsAsync("camp-wishes", s.A.Id, 42, default);

        Assert.Equal("unavailable", Assert.Single(details.Requests).State);
        Assert.Equal("unavailable", Assert.Single(details.Owners).RequestState);
        Assert.True(Assert.Single(details.Requests).CanCancel);
    }

    [Fact]
    public async Task DemandSortingAndThresholdApplyBeforeTheFirstPage()
    {
        await using var f = new PlanningFixture();
        var seed = await CampWishSeed.Create(f.Db, f.Clock);
        for (var id = 100; id <= 122; id++)
            f.Db.GameWishes.Add(CampWishSeed.Wish(seed.Camp, seed.A, id, $"Игра {id}", $"Game {id}"));
        f.Db.GameWishes.Add(CampWishSeed.Wish(seed.Camp, seed.B, 122, "Игра 122", "Game 122"));
        await f.Db.SaveChangesAsync();
        var service = seed.Service(f.Db, f.Clock);
        var query = new CampWishQuery(Mode: "mine", Search: "Game", Sort: "most");
        var popular = await service.ListAsync("camp-wishes", seed.A.Id, query, default);
        Assert.True(popular.HasMore);
        Assert.Equal(122L, popular.Items[0].Game.BggId);
        var least = await service.ListAsync("camp-wishes", seed.A.Id, query with { Sort = "least", Page = 2 }, default);
        Assert.Equal(122L, least.Items[^1].Game.BggId);
        var filtered = await service.ListAsync("camp-wishes", seed.A.Id, query with { MinInterested = 2 }, default);
        Assert.Equal(122L, Assert.Single(filtered.Items).Game.BggId);
        Assert.False(filtered.HasMore);
        var participant = await service.ProfileAsync("camp-wishes", seed.Owner.Id, seed.A.PublicId, "Game", "wishes", 1,
            default, query with { MinInterested = 2 });
        var json = System.Text.Json.JsonSerializer.SerializeToElement(participant);
        Assert.Equal(1, json.GetProperty("Total").GetInt32());
        Assert.Equal(122L, json.GetProperty("Items")[0].GetProperty("Game").GetProperty("BggId").GetInt64());
        await service.ActAsync("camp-wishes", seed.A.Id, 0, "privacy", null, null, null, false, default);
        var hidden = await service.ProfileAsync("camp-wishes", seed.Owner.Id, seed.A.PublicId, "Game", "wishes", 1,
            default, query with { MinInterested = 2 });
        Assert.Empty(System.Text.Json.JsonSerializer.SerializeToElement(hidden).GetProperty("Items").EnumerateArray());
    }

    [Fact]
    public async Task AttendanceModeFollowsRegistrationWhileExplicitDatesSurviveStatusChanges()
    {
        await using var f = new PlanningFixture(); var s = await CampWishSeed.Create(f.Db, f.Clock);
        var writer = new CampContributionSelectionService(f.Db, new(f.Db, f.Clock), f.Clock);
        await writer.SetCommitmentAsync(s.Camp.Id, s.Owner.Id, 42, CollectionItemType.BaseGame,
            CampBringCommitment.Bringing, default, allAttendanceDays: true);
        var box = Assert.Single(f.Db.CampGameContributions);
        var registration = await f.Db.CampRegistrations.Include(x => x.SelectedDays).SingleAsync(x => x.ParticipantId == s.Owner.Id);
        Assert.Null(box.AvailableDates);
        Assert.Equal(2, CampContributionSelectionService.EffectiveDates(box, registration).Length);
        registration.SelectedDays.Add(new() { Date = s.Day.AddDays(2) }); await f.Db.SaveChangesAsync();
        Assert.Equal(3, CampContributionSelectionService.EffectiveDates(box, registration).Length);
        await writer.SetCommitmentAsync(s.Camp.Id, s.Owner.Id, 42, CollectionItemType.BaseGame,
            CampBringCommitment.Bringing, default, availableDates: [s.Day]);
        await writer.SetCommitmentAsync(s.Camp.Id, s.Owner.Id, 42, CollectionItemType.BaseGame,
            CampBringCommitment.Available, default);
        Assert.Equal([s.Day], box.AvailableDates!);
        var removed = registration.SelectedDays.Single(x => x.Date == s.Day);
        registration.SelectedDays.Remove(removed); f.Db.CampRegistrationDays.Remove(removed); await f.Db.SaveChangesAsync();
        Assert.Empty(CampContributionSelectionService.EffectiveDates(box, registration));
        Assert.Empty(await writer.GetEffectiveContributionsAsync(s.Camp.Id, default));
        var wishlist = s.Service(f.Db, f.Clock);
        var myItem = Assert.Single((await wishlist.ListAsync("camp-wishes", s.Owner.Id, new("bring"), default)).Items);
        Assert.Equal("Available", myItem.MyStatus);
        Assert.False(myItem.MyAllAttendanceDays);
        Assert.Empty(myItem.MyAvailableDates!);
        Assert.False(myItem.Confirmed);
        var detailItem = (await wishlist.DetailsAsync("camp-wishes", s.Owner.Id, 42, default)).Item;
        Assert.Equal(myItem.MyStatus, detailItem.MyStatus);
        Assert.False(detailItem.MyAllAttendanceDays); Assert.Empty(detailItem.MyAvailableDates!);
        var visitorItem = (await wishlist.DetailsAsync("camp-wishes", s.A.Id, 42, default)).Item;
        Assert.Null(visitorItem.MyStatus);
        Assert.Empty(visitorItem.MyAvailableDates!);
        Assert.False(visitorItem.Confirmed);
        await writer.SetCommitmentAsync(s.Camp.Id, s.Owner.Id, 42, CollectionItemType.BaseGame,
            CampBringCommitment.Bringing, default, allAttendanceDays: true);
        Assert.Null(box.AvailableDates);
        Assert.Equal([s.Day.AddDays(1), s.Day.AddDays(2)], CampContributionSelectionService.EffectiveDates(box, registration));
        await Assert.ThrowsAsync<ArgumentException>(() => writer.SetCommitmentAsync(s.Camp.Id, s.Owner.Id, 42,
            CollectionItemType.BaseGame, CampBringCommitment.Bringing, default, availableDates: [s.Day.AddDays(5)]));
    }

    [Fact]
    public async Task StatusSelectionUsesActorOwnershipAndPreservesOtherItemsDatesAndWish()
    {
        await using var f = new PlanningFixture(); var s = await CampWishSeed.Create(f.Db, f.Clock);
        var writer = new CampContributionSelectionService(f.Db, new(f.Db, f.Clock), f.Clock);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => writer.SetCommitmentAsync(s.Camp.Id, s.A.Id,
            42, CollectionItemType.BaseGame, CampBringCommitment.Bringing, default));
        f.Db.ParticipantCollectionItems.Add(CampWishSeed.Owned(s.Owner, 99)); await f.Db.SaveChangesAsync();
        await writer.SetCommitmentAsync(s.Camp.Id, s.Owner.Id, 99, CollectionItemType.BaseGame,
            CampBringCommitment.Available, default, availableDates: [s.Day]);
        await s.Act(f.Db, f.Clock, s.A.Id, "request", s.Owner.PublicId);
        await writer.SetCommitmentAsync(s.Camp.Id, s.Owner.Id, 42, CollectionItemType.BaseGame,
            CampBringCommitment.Bringing, default, allAttendanceDays: true);
        var notices = await f.Db.Notifications.CountAsync();
        await writer.SetCommitmentAsync(s.Camp.Id, s.Owner.Id, 42, CollectionItemType.BaseGame,
            CampBringCommitment.Bringing, default);
        Assert.Equal(notices, await f.Db.Notifications.CountAsync());
        Assert.Equal("found", Assert.Single(await s.Service(f.Db, f.Clock).OutgoingAsync("camp-wishes", s.A.Id, default)).State);
        await s.Act(f.Db, f.Clock, s.Owner.Id, "decline");
        await s.Act(f.Db, f.Clock, s.Owner.Id, "withdraw");
        Assert.False(Assert.Single(f.Db.CampBringRequests).Declined);
        Assert.Equal("pending", Assert.Single(await s.Service(f.Db, f.Clock).OutgoingAsync("camp-wishes", s.A.Id, default)).State);
        var other = Assert.Single(f.Db.CampGameContributions);
        Assert.Equal(99, other.BggId); Assert.Equal([s.Day], other.AvailableDates!);
        Assert.Equal(CampBringCommitment.Available, other.Commitment);
        Assert.Equal(2, await f.Db.ParticipantCollectionItems.CountAsync());
        Assert.Single(f.Db.GameWishes); Assert.Empty(f.Db.GameGatheringParticipants);
        Assert.Empty(f.Db.CampParticipantVisibilities);
    }

    [Fact]
    public async Task ProfileSettingsKeepPrivateDecisionsScopedAndPrivacyDoesNotChangeBox()
    {
        await using var f = new PlanningFixture(); var s = await CampWishSeed.Create(f.Db, f.Clock);
        var service = s.Service(f.Db, f.Clock);
        var settings = await service.SettingsAsync("camp-wishes", s.Owner.Id, default);
        Assert.True(settings.ShareCollection); Assert.True(settings.ShareWishes);
        Assert.Equal([42L], settings.SuggestedGameIds);
        Assert.Empty((await service.SettingsAsync("camp-wishes", s.A.Id, default)).SuggestedGameIds);
        await s.Act(f.Db, f.Clock, s.Owner.Id, "decline");
        Assert.Equal(new long[] { 42 }, (await service.SettingsAsync("camp-wishes", s.Owner.Id, default)).DeclinedGameIds);
        Assert.Empty((await service.SettingsAsync("camp-wishes", s.A.Id, default)).DeclinedGameIds);
        await s.Act(f.Db, f.Clock, s.Owner.Id, "confirm", dates: [s.Day]);
        var notices = await f.Db.Notifications.CountAsync();
        await s.Act(f.Db, f.Clock, s.Owner.Id, "privacy", share: true);
        Assert.Equal([s.Day], Assert.Single(f.Db.CampGameContributions).AvailableDates!);
        Assert.Equal(notices, await f.Db.Notifications.CountAsync());
        await service.SettingsAsync("camp-wishes", s.Owner.Id, default);
        Assert.Equal(notices, await f.Db.Notifications.CountAsync());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.SettingsAsync("camp-wishes", 999999, default));
    }

    [Fact]
    public async Task HiddenOwnershipSuggestsOnlyToOwnerAndHiddenWishesStayAnonymous()
    {
        await using var f = new PlanningFixture(); var s = await CampWishSeed.Create(f.Db, f.Clock);
        await s.Act(f.Db, f.Clock, s.Owner.Id, "privacy", share: false);
        await s.Service(f.Db, f.Clock).ActAsync("camp-wishes", s.A.Id, 0, "privacy", null, null, null, false, default);
        var service = s.Service(f.Db, f.Clock);
        var mine = await service.ListAsync("camp-wishes", s.Owner.Id, new("bring"), default);
        Assert.Equal(42, Assert.Single(mine.Items).Game.BggId); Assert.Equal(1, mine.Suggestions);
        var visitor = await service.DetailsAsync("camp-wishes", s.A.Id, 42, default);
        Assert.Empty(visitor.Owners); Assert.False(visitor.Item.Confirmed);
        var ownerView = await service.DetailsAsync("camp-wishes", s.Owner.Id, 42, default);
        Assert.Empty(ownerView.Interested); Assert.Equal(1, ownerView.AnonymousCount);
        Assert.Empty(f.Db.Notifications);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => s.Act(f.Db, f.Clock, s.A.Id, "request", s.Owner.PublicId));
    }

    [Fact]
    public async Task OfferAndConfirmationUseExistingContributionAndCoalescePendingMessages()
    {
        await using var f = new PlanningFixture(); var s = await CampWishSeed.Create(f.Db, f.Clock);
        await s.Act(f.Db, f.Clock, s.Owner.Id, "offer");
        var offered = Assert.Single(f.Db.Notifications); Assert.Equal(NotificationKind.CampBoxOffered, offered.Kind);
        Assert.True(await new CampWishlistNotifications(f.Db, f.Clock).PrepareAsync(offered, default));
        Assert.Contains("Договорённость пока предварительная", offered.Text);
        Assert.False((await s.Service(f.Db, f.Clock).DetailsAsync("camp-wishes", s.A.Id, 42, default)).Item.Confirmed);
        await s.Act(f.Db, f.Clock, s.Owner.Id, "confirm");
        Assert.Equal(NotificationState.Expired, offered.State);
        var confirmed = Assert.Single(f.Db.Notifications.Where(x => x.Kind == NotificationKind.CampBoxConfirmed));
        Assert.True(await new CampWishlistNotifications(f.Db, f.Clock).PrepareAsync(confirmed, default));
        Assert.StartsWith("Коробка для игры подтверждена\n", confirmed.Text);
        Assert.Equal(CampBringCommitment.Bringing, Assert.Single(f.Db.CampGameContributions).Commitment);
        await s.Act(f.Db, f.Clock, s.Owner.Id, "offer"); await s.Act(f.Db, f.Clock, s.Owner.Id, "confirm");
        Assert.Equal(2, await f.Db.Notifications.CountAsync());
    }

    [Fact]
    public async Task DeliveredOfferThenConfirmationHaveDifferentTruthfulMessages()
    {
        await using var f = new PlanningFixture(); var s = await CampWishSeed.Create(f.Db, f.Clock);
        s.A.PrivateChatStartedAt = f.Clock.Now; await f.Db.SaveChangesAsync(); var transport = new Capture();
        await s.Act(f.Db, f.Clock, s.Owner.Id, "offer");
        await new NotificationDispatcher(f.Db, f.Clock, transport).ProcessOneAsync(default);
        await s.Act(f.Db, f.Clock, s.Owner.Id, "confirm");
        await new NotificationDispatcher(f.Db, f.Clock, transport).ProcessOneAsync(default);
        Assert.Equal(2, transport.Texts.Count); Assert.Contains("может привезти", transport.Texts[0]); Assert.Contains("привезёт", transport.Texts[1]);
    }

    [Fact]
    public async Task RequestsMergeCancelAndRefusalCannotBeBypassed()
    {
        await using var f = new PlanningFixture(); var s = await CampWishSeed.Create(f.Db, f.Clock);
        await s.Act(f.Db, f.Clock, s.Owner.Id, "privacy", share: true);
        await s.Act(f.Db, f.Clock, s.A.Id, "request", s.Owner.PublicId);
        await s.Act(f.Db, f.Clock, s.A.Id, "request", s.Owner.PublicId);
        await s.Act(f.Db, f.Clock, s.B.Id, "request", s.Owner.PublicId);
        var request = Assert.Single(f.Db.CampBringRequests); Assert.Equal(2, request.Requesters.Count);
        Assert.Single(f.Db.Notifications.Where(x => x.Kind == NotificationKind.CampBringRequested));
        Assert.Single(f.Db.GameWishes); Assert.Empty(f.Db.CampGameContributions);
        await s.Act(f.Db, f.Clock, s.A.Id, "cancel", s.Owner.PublicId);
        Assert.False(request.Requesters.Single(x => x.ParticipantId == s.A.Id).Active);
        await s.Act(f.Db, f.Clock, s.Owner.Id, "decline");
        await Assert.ThrowsAsync<InvalidOperationException>(() => s.Act(f.Db, f.Clock, s.A.Id, "request", s.Owner.PublicId));
        Assert.Equal("declined", Assert.Single(await s.Service(f.Db, f.Clock).IncomingAsync("camp-wishes", s.Owner.Id, default)).State);
        await s.Act(f.Db, f.Clock, s.Owner.Id, "confirm");
        Assert.False(request.Declined);
        Assert.Single(f.Db.Notifications.Where(x => x.Kind == NotificationKind.CampBoxConfirmed && x.ParticipantId == s.B.Id));
        Assert.Single(f.Db.Notifications.Where(x => x.Kind == NotificationKind.CampBoxConfirmed && x.ParticipantId == s.A.Id));
    }

    [Fact]
    public async Task SpecificDatesAndWithdrawalKeepExistingGatheringAndOtherBox()
    {
        await using var f = new PlanningFixture(); var s = await CampWishSeed.Create(f.Db, f.Clock);
        var game = new GameGathering { Community = s.Camp.BotChat, OrganizerParticipant = s.A, PublicId = Guid.NewGuid(),
            StartsAtUtc = f.Clock.Now.AddHours(2), MinimumPlayers = 1, DesiredPlayers = 2, MaximumPlayers = 4,
            GameSnapshotJson = GatheringGameSnapshotSerializer.Serialize(new(GatheringGameSnapshot.CurrentVersion, 42, "Немезида", null, null, 1, 5, null, [], "demand", [])) };
        f.Db.GameGatherings.Add(game); await f.Db.SaveChangesAsync();
        var policy = new CampParticipationPolicy(f.Db, f.Clock); var contribution = new CampContributionSelectionService(f.Db, policy, f.Clock);
        var catalog = new GameCatalogService(f.Db, new(f.Db, contribution), f.Clock);
        var providers = new GameProviderService(f.Db, catalog, new(f.Db, contribution), policy, contribution, f.Clock);
        await s.Act(f.Db, f.Clock, s.Owner.Id, "confirm", dates: [s.Day.AddDays(1)]);
        Assert.False((await providers.ForGatheringAsync(game, s.A.Id, default)).IsConfirmed);
        await s.Act(f.Db, f.Clock, s.Owner.Id, "confirm", dates: [s.Day]);
        Assert.True((await providers.ForGatheringAsync(game, s.A.Id, default)).IsConfirmed);
        f.Db.ParticipantCollectionItems.Add(CampWishSeed.Owned(s.B, 42)); await f.Db.SaveChangesAsync();
        await s.Act(f.Db, f.Clock, s.B.Id, "confirm", dates: [s.Day]);
        await s.Act(f.Db, f.Clock, s.Owner.Id, "withdraw");
        Assert.True((await providers.ForGatheringAsync(game, s.A.Id, default)).IsConfirmed);
        Assert.Equal(game.PublicId, Assert.Single(f.Db.GameGatherings).PublicId);
    }

    [Fact]
    public async Task AnotherOwnersBoxResolvesRequestOnlyWhenAllRequestedDaysCovered()
    {
        await using var f = new PlanningFixture(); var s = await CampWishSeed.Create(f.Db, f.Clock);
        await s.Act(f.Db, f.Clock, s.Owner.Id, "privacy", share: true);
        await s.Act(f.Db, f.Clock, s.A.Id, "request", s.Owner.PublicId);
        f.Db.ParticipantCollectionItems.Add(CampWishSeed.Owned(s.B, 42)); await f.Db.SaveChangesAsync();
        await s.Act(f.Db, f.Clock, s.B.Id, "confirm", dates: [s.Day]);
        Assert.Equal("pending", Assert.Single(await s.Service(f.Db, f.Clock).IncomingAsync("camp-wishes", s.Owner.Id, default)).State);
        await s.Act(f.Db, f.Clock, s.B.Id, "confirm", dates: [s.Day, s.Day.AddDays(1)]);
        Assert.Equal("found", Assert.Single(await s.Service(f.Db, f.Clock).IncomingAsync("camp-wishes", s.Owner.Id, default)).State);
        Assert.DoesNotContain(f.Db.CampGameContributions, x => x.ParticipantId == s.Owner.Id);
    }

    [Fact]
    public async Task ReadsNeverNotifyAndSearchCountsWholeDatasetBeforePaging()
    {
        await using var f = new PlanningFixture(); var s = await CampWishSeed.Create(f.Db, f.Clock);
        for (var i = 100; i < 145; i++) f.Db.GameWishes.Add(CampWishSeed.Wish(s.Camp, s.A, i, $"Игра {i}", $"Alias {i}"));
        await f.Db.SaveChangesAsync(); var service = s.Service(f.Db, f.Clock);
        var all = await service.ListAsync("camp-wishes", s.Owner.Id, new(), default); Assert.Equal(46, all.Total); Assert.Equal(20, all.Items.Count); Assert.True(all.HasMore);
        var match = await service.ListAsync("camp-wishes", s.Owner.Id, new(Search: "Alias 144"), default); Assert.Equal(144, Assert.Single(match.Items).Game.BggId);
        await service.ProfileAsync("camp-wishes", s.A.Id, s.Owner.PublicId, null, "games", 1, default);
        await service.IncomingAsync("camp-wishes", s.Owner.Id, default);
        Assert.Empty(f.Db.Notifications);
    }

    [Fact]
    public async Task PreferencesPrivateDeliveryAndStaleRegistrationAreRechecked()
    {
        await using var f = new PlanningFixture(); var s = await CampWishSeed.Create(f.Db, f.Clock);
        await s.Act(f.Db, f.Clock, s.Owner.Id, "confirm");
        var transport = new Capture(); await new NotificationDispatcher(f.Db, f.Clock, transport).ProcessOneAsync(default);
        Assert.Empty(transport.Texts); Assert.Equal(NotificationState.CannotMessageUser, Assert.Single(f.Db.Notifications).State);
        var registration = await f.Db.CampRegistrations.SingleAsync(x => x.ParticipantId == s.Owner.Id);
        f.Db.CampRegistrationDays.RemoveRange(registration.SelectedDays); registration.SelectedDays.Clear();
        s.A.PrivateChatStartedAt = f.Clock.Now.AddMinutes(1); await f.Db.SaveChangesAsync();
        await new NotificationDispatcher(f.Db, f.Clock, transport).ProcessOneAsync(default);
        Assert.Equal(NotificationState.Expired, Assert.Single(f.Db.Notifications).State); Assert.Empty(transport.Texts);
        Assert.False(NotificationPolicy.Allows(NotificationKind.CampBoxConfirmed, new() { WishlistGathering = false }));
    }

    [Fact]
    public async Task OwnWishDoesNotCreateRecommendationAndOtherCampCannotReadProfiles()
    {
        await using var f = new PlanningFixture(); var s = await CampWishSeed.Create(f.Db, f.Clock);
        f.Db.GameWishes.RemoveRange(f.Db.GameWishes); f.Db.GameWishes.Add(CampWishSeed.Wish(s.Camp, s.Owner, 42, "Немезида", "Nemesis")); await f.Db.SaveChangesAsync();
        Assert.Empty((await s.Service(f.Db, f.Clock).ListAsync("camp-wishes", s.Owner.Id, new("bring"), default)).Items);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => s.Service(f.Db, f.Clock).ListAsync("camp-wishes", f.Me.Id, new(), default));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => s.Service(f.Db, f.Clock).ProfileAsync("camp-wishes", s.A.Id, f.Me.PublicId, null, null, 1, default));
    }

    [Fact]
    public async Task ConsentIsScopedAndRevokingCollectionDoesNotEraseAnExistingReply()
    {
        await using var f = new PlanningFixture(); var s = await CampWishSeed.Create(f.Db, f.Clock);
        var service = s.Service(f.Db, f.Clock);
        await s.Act(f.Db, f.Clock, s.Owner.Id, "privacy", share: true);
        Assert.Single((await service.DetailsAsync("camp-wishes", s.A.Id, 42, default)).Owners);
        await s.Act(f.Db, f.Clock, s.A.Id, "request", s.Owner.PublicId);
        await s.Act(f.Db, f.Clock, s.Owner.Id, "privacy", share: false);
        await s.Act(f.Db, f.Clock, s.Owner.Id, "decline");
        var details = await service.DetailsAsync("camp-wishes", s.A.Id, 42, default);
        Assert.Empty(details.Owners); Assert.Equal("declined", Assert.Single(details.Requests).State);
        await service.ActAsync("camp-wishes", s.A.Id, 0, "privacy", null, null, null, true, default);
        Assert.Single((await service.DetailsAsync("camp-wishes", s.Owner.Id, 42, default)).Interested);
        Assert.Single(f.Db.GameWishes);
    }

    [Fact]
    public async Task NonOverlappingAttendanceDoesNotSuggestOrNotifyAndClosedCampRejectsActions()
    {
        await using var f = new PlanningFixture(); var s = await CampWishSeed.Create(f.Db, f.Clock);
        var registration = await f.Db.CampRegistrations.SingleAsync(x => x.ParticipantId == s.Owner.Id);
        f.Db.CampRegistrationDays.RemoveRange(registration.SelectedDays); registration.SelectedDays.Clear();
        registration.SelectedDays.Add(new() { Date = s.Day.AddDays(2) }); await f.Db.SaveChangesAsync();
        Assert.Empty((await s.Service(f.Db, f.Clock).ListAsync("camp-wishes", s.Owner.Id, new("bring"), default)).Items);
        await s.Act(f.Db, f.Clock, s.Owner.Id, "confirm"); Assert.Empty(f.Db.Notifications);
        Assert.False((await s.Service(f.Db, f.Clock).DetailsAsync("camp-wishes", s.A.Id, 42, default)).Item.Confirmed);
        s.Camp.Status = CampStatus.Closed; await f.Db.SaveChangesAsync();
        var wishlist = await s.Service(f.Db, f.Clock).ListAsync("camp-wishes", s.A.Id, new(), default);
        Assert.False(wishlist.CanAct);
        Assert.Equal("Есть у участников", Assert.Single(wishlist.Items).BoxSummary);
        await Assert.ThrowsAsync<InvalidOperationException>(() => s.Act(f.Db, f.Clock, s.Owner.Id, "offer"));
    }

    [Fact]
    public async Task PersistedDailyLimitPreventsMassRequestsAndDoesNotBlockIdempotentRetry()
    {
        await using var f = new PlanningFixture(); var s = await CampWishSeed.Create(f.Db, f.Clock);
        await s.Act(f.Db, f.Clock, s.Owner.Id, "privacy", share: true);
        for (var i = 100; i < 111; i++) f.Db.ParticipantCollectionItems.Add(CampWishSeed.Owned(s.Owner, i));
        await f.Db.SaveChangesAsync();
        for (var i = 100; i < 110; i++) await s.Service(f.Db, f.Clock).ActAsync("camp-wishes", s.A.Id, i, "request", s.Owner.PublicId, null, null, null, default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => s.Service(f.Db, f.Clock).ActAsync("camp-wishes", s.A.Id, 110, "request", s.Owner.PublicId, null, null, null, default));
        await s.Service(f.Db, f.Clock).ActAsync("camp-wishes", s.A.Id, 100, "request", s.Owner.PublicId, null, null, null, default);
        Assert.Equal(10, await f.Db.CampBringRequests.CountAsync());
        Assert.Equal(10, await f.Db.Notifications.CountAsync());
    }

    [Fact]
    public async Task CanonicalCommitmentClearsRefusalAndLateWishDoesNotReplayPastEvents()
    {
        await using var f = new PlanningFixture(); var s = await CampWishSeed.Create(f.Db, f.Clock);
        await s.Act(f.Db, f.Clock, s.Owner.Id, "decline");
        await new CampContributionSelectionService(f.Db, new(f.Db, f.Clock), f.Clock)
            .SetCommitmentAsync(s.Camp.Id, s.Owner.Id, 42, CollectionItemType.BaseGame, CampBringCommitment.Bringing, default);
        Assert.False(Assert.Single(f.Db.CampBringRequests).Declined);
        var before = await f.Db.Notifications.CountAsync();
        f.Db.GameWishes.Add(CampWishSeed.Wish(s.Camp, s.B, 42, "Немезида", "Nemesis")); await f.Db.SaveChangesAsync();
        Assert.True((await s.Service(f.Db, f.Clock).DetailsAsync("camp-wishes", s.B.Id, 42, default)).Item.Confirmed);
        await new CampContributionSelectionService(f.Db, new(f.Db, f.Clock), f.Clock)
            .SetCommitmentAsync(s.Camp.Id, s.Owner.Id, 42, CollectionItemType.BaseGame, CampBringCommitment.Bringing, default);
        Assert.Equal(before, await f.Db.Notifications.CountAsync());
    }

    private sealed class Capture : INotificationTransport
    {
        public List<string> Texts { get; } = [];
        public Task<NotificationReceipt> SendAsync(Notification n, Participant p, CancellationToken ct) { Texts.Add(n.Text); return Task.FromResult(new NotificationReceipt(Texts.Count)); }
    }
}

internal sealed record CampWishSeed(Camp Camp, Participant A, Participant B, Participant Owner, DateOnly Day)
{
    public CampWishlistService Service(AppDbContext db, TimeProvider clock) => new(db, new(db, new(db, clock), clock), clock);
    public Task Act(AppDbContext db, TimeProvider clock, long actor, string action, Guid? owner = null, DateOnly[]? dates = null, bool? share = null) =>
        Service(db, clock).ActAsync("camp-wishes", actor, 42, action, owner, dates, share, null, default);
    public static ParticipantCollectionItem Owned(Participant p, long game) => new() { Participant = p, BggId = game, ItemType = CollectionItemType.BaseGame,
        SnapshotJson = CollectionItemSnapshotSerializer.Serialize(new(1, "Немезида", null, null, 1, 5, null, OriginalName: "Nemesis")) };
    public static GameWish Wish(Camp camp, Participant p, long id, string name, string original) => new() { Community = camp.BotChat, Participant = p, BggId = id,
        SnapshotJson = ClubCollectionSerializer.Serialize(new(2, [new(id, name, null, null, 1, 5, null, [], OriginalName: original)])) };
    public static async Task<CampWishSeed> Create(AppDbContext db, TimeProvider clock)
    {
        await db.SaveChangesAsync();
        var day = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var camp = new Camp { Name = "Осенний кэмп", BotChat = new() { Key = "camp-wishes", Name = "Осенний кэмп", Mode = BotMode.Camp, TelegramChatId = -10012345678, TimeZoneId = "UTC", IsActive = true },
            Status = CampStatus.Active, StartsAtUtc = clock.GetUtcNow().AddHours(-1), EndsAtUtc = clock.GetUtcNow().AddDays(3) };
        var a = new Participant { TelegramUserId = 81001, PublicId = Guid.NewGuid(), DisplayName = "Алексей" };
        var b = new Participant { TelegramUserId = 81002, PublicId = Guid.NewGuid(), DisplayName = "Борис" };
        var owner = new Participant { TelegramUserId = 81003, PublicId = Guid.NewGuid(), DisplayName = "Виктор" };
        foreach (var p in new[] { a, b, owner }) db.CampRegistrations.Add(new() { Camp = camp, Participant = p, City = "Алматы", NeedsAccommodation = false,
            SelectedDays = [new() { Date = day }, new() { Date = day.AddDays(1) }] });
        db.ParticipantCollectionItems.Add(Owned(owner, 42)); db.GameWishes.Add(Wish(camp, a, 42, "Немезида", "Nemesis"));
        await db.SaveChangesAsync(); return new(camp, a, b, owner, day);
    }
}

public sealed partial class PostgreSqlStabilizationTests
{
    [PostgreSqlFact]
    public async Task ConcurrentCampRequestsAndRestartKeepSingleRequestAndNotification()
    {
        await using var database = await Database.CreateAsync();
        CampWishSeed seed;
        await using (var db = database.Open()) { seed = await CampWishSeed.Create(db, Time); await seed.Act(db, Time, seed.Owner.Id, "privacy", share: true); }
        async Task Request(long actor) { await using var db = database.Open(); await seed.Act(db, Time, actor, "request", seed.Owner.PublicId); }
        await Task.WhenAll(Request(seed.A.Id), Request(seed.A.Id), Request(seed.B.Id));
        await Request(seed.A.Id);
        await using var check = database.Open();
        Assert.Single(await check.CampBringRequests.ToArrayAsync()); Assert.Equal(2, await check.CampBringRequesters.CountAsync());
        Assert.Single(await check.Notifications.ToArrayAsync());
        Assert.False(check.Database.HasPendingModelChanges());
        await seed.Act(check, Time, seed.Owner.Id, "confirm");
        Assert.Equal(2, await check.Notifications.CountAsync(x => x.Kind == NotificationKind.CampBoxConfirmed));
    }
}
