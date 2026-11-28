using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using oyinQ.Bot.Common.Options;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Admin;
using oyinQ.Bot.Features.Communities;
using oyinQ.Bot.Features.Gatherings;
using oyinQ.Bot.Features.Notifications;

namespace oyinQ.Bot.Tests;

public sealed class WishTimeProposalTests
{
    private static readonly string[] Times = ["2026-09-06T12:00", "2026-09-07T12:00"];

    [Fact]
    public async Task EditingOneCheckboxPreservesNewerTelegramChoicesOnOtherSlots()
    {
        await using var f = new PlanningFixture();
        var club = f.Gathering("club", f.Clock.Now.AddHours(8)).Community.ToBotCommunity();
        await f.Db.SaveChangesAsync();
        var (_, wishes) = WishlistRecruitmentTests.Services(f, new WishlistRecruitmentTests.WishBgg());
        await wishes.SetAsync("club", f.Other.Id, 42, true, default);
        var service = new WishTimeProposalService(f.Db, f.Clock);
        var p = await service.CreateAsync(club, f.Me.Id, 42, Times, default, 2);
        await service.ToggleAsync(club, f.Other.Id, p.Id, 1, "later-add", default, acceptsEnrollment: true);
        var merged = await service.UpdateAsync(club, f.Other.Id, 42, p.Id, false, [0], default, originalSlots: [], acceptsEnrollment: true);
        Assert.Equal([true, true], merged.Slots.Select(s => s.Voted));
        await service.ToggleAsync(club, f.Other.Id, p.Id, 1, "later-remove", default, acceptsEnrollment: true);
        var removed = await service.UpdateAsync(club, f.Other.Id, 42, p.Id, false, [1], default, originalSlots: [0, 1], acceptsEnrollment: true);
        Assert.Equal([false, false], removed.Slots.Select(s => s.Voted));
    }

    [Fact]
    public async Task TelegramAndMiniAppVotesSharePerSlotCountsAndAThresholdNotification()
    {
        await using var f = new PlanningFixture();
        var club = f.Gathering("club", f.Clock.Now.AddHours(8)).Community.ToBotCommunity();
        f.Me.PrivateChatStartedAt = f.Clock.Now;
        await f.Db.SaveChangesAsync();
        var (_, wishes) = WishlistRecruitmentTests.Services(f, new WishlistRecruitmentTests.WishBgg());
        await wishes.SetAsync("club", f.Other.Id, 42, true, default);
        var service = new WishTimeProposalService(f.Db, f.Clock);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateAsync(club, f.Me.Id, 42, Times, default, 9));
        await Assert.ThrowsAsync<ArgumentException>(() => service.CreateAsync(club, f.Me.Id, 42, Times, default, 2, new string('a', 241)));
        var p = await service.CreateAsync(club, f.Me.Id, 42, Times, default, 2, "  Успею после работы  ");
        Assert.Equal("Успею после работы", p.Comment);
        Assert.Equal(2, p.MinimumPlayers);
        Assert.All(p.Slots, s => Assert.Equal(0, s.VoteCount));
        await service.ToggleAsync(club, f.Other.Id, p.Id, 0, "callback-1", default, acceptsEnrollment: true);
        await service.UpdateAsync(club, f.Me.Id, 42, p.Id, false, [1], default, acceptsEnrollment: true);
        Assert.Empty(f.Db.Notifications);
        await service.ToggleAsync(club, f.Other.Id, p.Id, 0, "callback-1", default, acceptsEnrollment: true);
        var both = await service.ToggleAsync(club, f.Other.Id, p.Id, 1, "callback-2", default, acceptsEnrollment: true);
        Assert.Equal([1, 2], both.Slots.Select(s => s.VoteCount));
        Assert.All(both.Slots, s => Assert.True(s.Voted));

        var transport = new RecordingTransport();
        var dispatcher = new NotificationDispatcher(f.Db, f.Clock, transport, membership: new Membership());
        Assert.True(await dispatcher.ProcessOneAsync(default));
        var notice = Assert.Single(transport.Sent);
        Assert.Equal(NotificationKind.WishTimeThreshold, notice.Kind);
        Assert.Equal(f.Me.Id, notice.ParticipantId);
        Assert.Equal(p.Id, notice.ProposalId);
        Assert.Equal(1, notice.ProposalSlot);
        Assert.StartsWith("Можно создать сбор\n", notice.Text);
        Assert.Contains("Голосов за это время: 2", notice.Text);
        var withdrawn = await service.ToggleAsync(club, f.Other.Id, p.Id, 1, "callback-3", default, acceptsEnrollment: true);
        Assert.False(withdrawn.Slots[1].Voted);
        await service.UpdateAsync(club, f.Other.Id, 42, p.Id, false, [0, 1], default, acceptsEnrollment: true);
        Assert.False(await dispatcher.ProcessOneAsync(default));
        var fresh = await service.GetAsync(club, f.Me.Id, p.Id, default);
        Assert.Equal([1, 2], fresh.Slots.Select(s => s.VoteCount));
        await service.UpdateAsync(club, f.Me.Id, 42, p.Id, false, [0, 1], default, acceptsEnrollment: true);
        Assert.True(await dispatcher.ProcessOneAsync(default));
        Assert.Equal([1, 0], transport.Sent.Select(n => n.ProposalSlot!.Value));
        Assert.All(f.Db.Notifications, n => Assert.Equal(NotificationState.Delivered, n.State));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task LegacyPollInvitesOnlyChosenVotersOnceAndDoesNotReserveSeats(bool rescheduled, bool filledBeforeDelivery)
    {
        await using var f = new PlanningFixture();
        var club = f.Gathering("club", f.Clock.Now.AddHours(8)).Community.ToBotCommunity();
        var third = new Participant { Id = 3, TelegramUserId = 12333333, DisplayName = "Третий" };
        f.Db.Add(third);
        f.Me.PrivateChatStartedAt = f.Other.PrivateChatStartedAt = f.Clock.Now;
        await f.Db.SaveChangesAsync();
        var bgg = new WishlistRecruitmentTests.WishBgg();
        var (_, wishes) = WishlistRecruitmentTests.Services(f, bgg);
        await wishes.SetAsync("club", f.Other.Id, 42, true, default);
        var service = new WishTimeProposalService(f.Db, f.Clock);
        var p = await service.CreateAsync(club, f.Me.Id, 42, Times, default, 2);
        (await f.Db.WishTimeProposals.SingleAsync()).AutoEnrollVoters = false;
        await f.Db.SaveChangesAsync();
        await service.UpdateAsync(club, f.Other.Id, 42, p.Id, false, [0, 1], default, acceptsEnrollment: true);
        await service.UpdateAsync(club, third.Id, 42, p.Id, false, [1], default, acceptsEnrollment: true);
        var cmd = new CreateGatheringCommand(club.Key, "demand", 42, [], p.Slots[0].StartsAtUtc, 2, 3, 4, null, false,
            OperationId: Guid.NewGuid(), ProposalId: p.Id);
        var management = new GatheringManagementService(f.Db, new(f.Db, bgg), new(f.Db, f.Clock), new(f.Db, new(f.Db, f.Clock)), f.Clock, membership: new Membership());
        var g = await management.CreateAsync(club, new(f.Me.TelegramUserId, null, f.Me.DisplayName), cmd, default);
        await management.CreateAsync(club, new(f.Me.TelegramUserId, null, f.Me.DisplayName), cmd, default);
        Assert.Empty(f.Db.GameGatheringParticipants);
        var notice = Assert.Single(f.Db.Notifications.Where(n => n.GatheringPublicId == g.PublicId));
        Assert.Equal(f.Other.Id, notice.ParticipantId);
        Assert.Equal(NotificationKind.WishTimeGathering, notice.Kind);
        if (rescheduled) g.StartsAtUtc = g.StartsAtUtc.AddHours(2);
        if (filledBeforeDelivery)
        {
            for (var i = 1; i < g.MaximumPlayers; i++) g.Guests.Add(new() { DisplayName = $"Гость {i}" });
            GatheringCapacity.SynchronizeScheduledStatus(g);
        }
        await f.Db.SaveChangesAsync();
        var transport = new RecordingTransport();
        var dispatcher = new NotificationDispatcher(f.Db, f.Clock, transport, membership: new Membership());
        while (await dispatcher.ProcessOneAsync(default)) { }
        Assert.Equal("published", (await service.GetAsync(club, f.Other.Id, p.Id, default)).Status);
        var text = Assert.Single(transport.Sent).Text;
        Assert.Contains(filledBeforeDelivery ? "Можно встать в очередь" : "запишитесь на игру", text);
        Assert.Contains(GatheringPresentationService.FormatLocalDateTime(cmd.StartsAt, club.TimeZoneId), text);
        Assert.Contains(GatheringPresentationService.FormatLocalDateTime(g.StartsAtUtc, club.TimeZoneId), text);
        Assert.Equal(rescheduled, text.Contains("Сбор перенесли"));
        Assert.Equal(NotificationState.Expired, Assert.Single(f.Db.Notifications.Where(n => n.Kind == NotificationKind.WishTimeThreshold)).State);
    }

    [Fact]
    public async Task AdministrationChecksTargetAndRetriesOnlyConfirmedFailures()
    {
        await using var f = new PlanningFixture();
        var club = f.Gathering("club", f.Clock.Now.AddHours(8)).Community.ToBotCommunity();
        f.Gathering("other", f.Clock.Now.AddHours(8));
        await f.Db.SaveChangesAsync();
        var (_, wishes) = WishlistRecruitmentTests.Services(f, new WishlistRecruitmentTests.WishBgg());
        await wishes.SetAsync("club", f.Me.Id, 42, true, default);
        var service = new WishTimeProposalService(f.Db, f.Clock);
        var p = await service.CreateAsync(club, f.Me.Id, 42, Times, default);
        var auth = new AdminAuthorizationService(f.Db, null!, Options.Create(new AdministrationOptions {
            SuperAdminTelegramUserIds = new HashSet<long> { 99 } }), f.Clock);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ManageAsync("club", 100, auth, p.Id, false, default));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => service.ManageAsync("other", 99, auth, p.Id, false, default));
        Assert.Empty((await service.ListForAdminAsync("other", 99, auth, "open", 1, default)).Items);
        var row = await f.Db.WishTimeProposals.SingleAsync();
        row.PublicationStatus = GatheringPublicationStatus.DeliveryUnknown;
        await f.Db.SaveChangesAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ManageAsync("club", 99, auth, p.Id, true, default));
        row.PublicationStatus = GatheringPublicationStatus.Failed;
        await f.Db.SaveChangesAsync();
        Assert.True(Assert.Single((await service.ListForAdminAsync("club", 99, auth, "open", 1, default)).Items).CanRetryPublication);
        Assert.Equal("Pending", (await service.ManageAsync("club", 99, auth, p.Id, true, default)).PublicationState);
        Assert.Equal("cancelled", (await service.ManageAsync("club", 99, auth, p.Id, false, default)).Status);
        Assert.Single((await service.ListForAdminAsync("club", 99, auth, "finished", 1, default)).Items);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ToggleAsync(club, f.Me.Id, p.Id, 0, "x", default, acceptsEnrollment: true));
    }

    private sealed class RecordingTransport : INotificationTransport
    {
        public List<Notification> Sent { get; } = [];
        public Task<NotificationReceipt> SendAsync(Notification notification, Participant recipient, CancellationToken ct)
        {
            Sent.Add(notification);
            return Task.FromResult(new NotificationReceipt(Sent.Count));
        }
    }

    [Fact]
    public async Task OnlyConsentingCurrentVotersForChosenTimeTakeSeatsAndOverflowInVoteOrder()
    {
        await using var f = new PlanningFixture();
        var club = f.Gathering("club", f.Clock.Now.AddHours(8)).Community.ToBotCommunity();
        var others = Enumerable.Range(3, 5).Select(i => new Participant { Id = i, TelegramUserId = 4000 + i,
            DisplayName = $"Игрок {i}", PrivateChatStartedAt = f.Clock.Now }).ToArray();
        f.Other.PrivateChatStartedAt = f.Clock.Now;
        f.Db.AddRange(others);
        await f.Db.SaveChangesAsync();
        var bgg = new WishlistRecruitmentTests.WishBgg();
        var (_, wishes) = WishlistRecruitmentTests.Services(f, bgg);
        await wishes.SetAsync(club.Key, f.Other.Id, 42, true, default);
        var polls = new WishTimeProposalService(f.Db, f.Clock);
        var poll = await polls.CreateAsync(club, f.Me.Id, 42, Times, default, 2);
        Assert.True(poll.AutoEnrollVoters);
        await Assert.ThrowsAsync<ArgumentException>(() => polls.UpdateAsync(club, f.Other.Id, 42, poll.Id, false, [0], default));
        Assert.Empty(f.Db.WishTimeVotes);
        foreach (var player in new[] { f.Me, f.Other }.Concat(others))
        {
            f.Clock.Now = f.Clock.Now.AddMinutes(1);
            await polls.UpdateAsync(club, player.Id, 42, poll.Id, false, player == others[4] ? [1] : [0], default, acceptsEnrollment: true);
        }
        var host = await polls.GetAsync(club, f.Me.Id, poll.Id, default);
        Assert.Equal(6, host.Slots[0].Voters!.Length);
        Assert.True(host.Slots[0].Voters![0].IsOrganizer);
        Assert.Equal(f.Other.DisplayName, host.Slots[0].Voters![1].Name);
        Assert.All((await polls.GetAsync(club, f.Other.Id, poll.Id, default)).Slots, s => Assert.Null(s.Voters));
        var membership = new RosterMembership(others[3].TelegramUserId);
        var management = new GatheringManagementService(f.Db, new(f.Db, bgg), new(f.Db, f.Clock), new(f.Db, new(f.Db, f.Clock)), f.Clock,
            membership: membership);
        var cmd = new CreateGatheringCommand(club.Key, "demand", 42, [], poll.Slots[0].StartsAtUtc, 2, 2, 2, null, false,
            OperationId: Guid.NewGuid(), ProposalId: poll.Id, PreferredVoterIds: [others[1].PublicId]);
        Task<GameGathering> Create(CreateGatheringCommand c) => management.CreateAsync(club, new(f.Me.TelegramUserId, null, f.Me.DisplayName), c, default);
        await Assert.ThrowsAsync<WishTimeRosterChangedException>(() => Create(cmd with { PreferredVoterIds = [others[4].PublicId] }));
        var departed = await Assert.ThrowsAsync<WishTimeRosterChangedException>(() => Create(cmd with { PreferredVoterIds = [others[3].PublicId] }));
        Assert.Equal([others[3].PublicId], departed.UnavailableVoterIds);
        await Assert.ThrowsAsync<ArgumentException>(() => Create(cmd with { PreferredVoterIds = [others[1].PublicId, others[1].PublicId] }));
        Assert.Empty(f.Db.GameGatheringParticipants);
        var gathering = await Create(cmd);
        Assert.Equal(gathering.PublicId, (await Create(cmd)).PublicId);
        Assert.Equal(GatheringStatus.Full, gathering.Status);
        Assert.Equal(others[1].Id, Assert.Single(gathering.Participants, x => x.Status == GatheringParticipationStatus.Confirmed).ParticipantId);
        Assert.Equal([f.Other.Id, others[0].Id, others[2].Id], gathering.Participants
            .Where(x => x.Status == GatheringParticipationStatus.Waitlisted).OrderBy(x => x.JoinedAt).Select(x => x.ParticipantId));
        Assert.DoesNotContain(others[4].TelegramUserId, membership.Checked);
        var transport = new RecordingTransport();
        var dispatcher = new NotificationDispatcher(f.Db, f.Clock, transport, membership: membership);
        while (await dispatcher.ProcessOneAsync(default)) { }
        var sent = transport.Sent.Where(n => n.Kind == NotificationKind.WishTimeGathering).ToList();
        Assert.Equal(4, sent.Count);
        Assert.Contains("Вы записаны за стол", Assert.Single(sent, n => n.ParticipantId == others[1].Id).Text);
        Assert.All(sent.Where(n => n.ParticipantId != others[1].Id), n => Assert.Contains("Вы в листе ожидания", n.Text));
    }

    private sealed class RosterMembership(long departed) : ICommunityMembershipVerifier
    {
        public List<long> Checked { get; } = [];
        public Task<bool> IsMemberAsync(long chat, long actor, CancellationToken ct)
        {
            Checked.Add(actor);
            return Task.FromResult(actor != departed);
        }
    }

    [Fact]
    public async Task ThresholdWaitsForMembershipRecoveryAndExpiresWhenOrganizerHasLeft()
    {
        await using var f = new PlanningFixture();
        var club = f.Gathering("club", f.Clock.Now.AddHours(8)).Community.ToBotCommunity();
        f.Me.PrivateChatStartedAt = f.Clock.Now;
        await f.Db.SaveChangesAsync();
        var (_, wishes) = WishlistRecruitmentTests.Services(f, new WishlistRecruitmentTests.WishBgg());
        await wishes.SetAsync("club", f.Other.Id, 42, true, default);
        var proposals = new WishTimeProposalService(f.Db, f.Clock);
        var proposal = await proposals.CreateAsync(club, f.Me.Id, 42, Times, default, 1);
        await proposals.UpdateAsync(club, f.Other.Id, 42, proposal.Id, false, [0], default, acceptsEnrollment: true);
        var transport = new RecordingTransport();
        var membership = new Membership { Unavailable = true };
        var dispatcher = new NotificationDispatcher(f.Db, f.Clock, transport, membership: membership);
        Assert.True(await dispatcher.ProcessOneAsync(default));
        Assert.Equal(NotificationState.Pending, Assert.Single(f.Db.Notifications).State);
        Assert.False(await dispatcher.ProcessOneAsync(default));
        membership.Unavailable = false;
        membership.Allowed = false;
        f.Clock.Now = f.Clock.Now.AddMinutes(2);
        Assert.True(await dispatcher.ProcessOneAsync(default));
        Assert.Equal(NotificationState.Expired, Assert.Single(f.Db.Notifications).State);
        Assert.Empty(transport.Sent);
    }

    private sealed class Membership : ICommunityMembershipVerifier
    {
        public bool Unavailable { get; set; }
        public bool Allowed { get; set; } = true;
        public Task<bool> IsMemberAsync(long group, long actor, CancellationToken ct) => Unavailable
            ? throw new CommunityMembershipUnavailableException(new HttpRequestException()) : Task.FromResult(Allowed);
    }

    [Fact]
    public async Task ProposalSurvivesLastWishAndConvertsExactlyOnceWithChosenVoter()
    {
        await using var f = new PlanningFixture();
        var club = f.Gathering("club", f.Clock.Now.AddHours(8)).Community.ToBotCommunity();
        var otherClub = f.Gathering("other", f.Clock.Now.AddHours(8)).Community.ToBotCommunity();
        await f.Db.SaveChangesAsync();
        var bgg = new WishlistRecruitmentTests.WishBgg();
        var (_, wishes) = WishlistRecruitmentTests.Services(f, bgg);
        await wishes.SetAsync("club", f.Other.Id, 42, true, default);
        var service = new WishTimeProposalService(f.Db, f.Clock);
        string[] slots = ["2026-09-06T12:00", "2026-09-07T12:00"];
        var proposal = await service.CreateAsync(club, f.Me.Id, 42, slots, default);
        Assert.Equal(proposal.Id, (await service.CreateAsync(club, f.Me.Id, 42, slots, default)).Id);
        await wishes.SetAsync("club", f.Other.Id, 42, false, default);
        Assert.Single(await service.ListAsync(club, f.Other.Id, null, default));
        Assert.Empty(await service.ListAsync(otherClub, f.Other.Id, null, default));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => service.UpdateAsync(otherClub, f.Other.Id, 42, proposal.Id, false, [0], default, acceptsEnrollment: true));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.UpdateAsync(club, f.Other.Id, 42, proposal.Id, true, null, default));
        await service.UpdateAsync(club, f.Other.Id, 42, proposal.Id, false, [0, 1], default, acceptsEnrollment: true);
        var voted = await service.UpdateAsync(club, f.Other.Id, 42, proposal.Id, false, [1], default, acceptsEnrollment: true);
        Assert.Equal([0, 1], voted.Slots.Select(x => x.VoteCount));
        Assert.False(voted.CanManage);
        var management = new GatheringManagementService(f.Db, new(f.Db, bgg), new(f.Db, f.Clock), new(f.Db, new(f.Db, f.Clock)), f.Clock, membership: new Membership());
        var cmd = new CreateGatheringCommand(club.Key, "demand", 42, [], voted.Slots[1].StartsAtUtc, 1, 3, 4, null, false,
            OperationId: Guid.NewGuid(), ProposalId: proposal.Id);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => management.CreateAsync(club, new(f.Other.TelegramUserId, null, "Другой"), cmd, default));
        var gathering = await management.CreateAsync(club, new(f.Me.TelegramUserId, null, "Первый"), cmd, default);
        Assert.Equal(gathering.PublicId, (await management.CreateAsync(club, new(f.Me.TelegramUserId, null, "Первый"), cmd, default)).PublicId);
        await Assert.ThrowsAsync<InvalidOperationException>(() => management.CreateAsync(club, new(f.Me.TelegramUserId, null, "Первый"), cmd with { OperationId = Guid.NewGuid() }, default));
        Assert.Equal(f.Other.Id, Assert.Single(await f.Db.GameGatheringParticipants.ToListAsync()).ParticipantId);
        var published = Assert.Single(await service.ListAsync(club, f.Other.Id, null, default));
        Assert.Equal("published", published.Status);
        Assert.Equal(gathering.PublicId, published.GatheringId);
    }

    [Fact]
    public async Task ExpiryUsesEachSlotAndClosedProposalsRejectVotes()
    {
        await using var f = new PlanningFixture();
        var club = f.Gathering("club", f.Clock.Now.AddHours(8)).Community.ToBotCommunity();
        await f.Db.SaveChangesAsync();
        var (_, wishes) = WishlistRecruitmentTests.Services(f, new WishlistRecruitmentTests.WishBgg());
        await wishes.SetAsync("club", f.Me.Id, 42, true, default);
        var service = new WishTimeProposalService(f.Db, f.Clock);
        await Assert.ThrowsAsync<ArgumentException>(() => service.CreateAsync(club, f.Me.Id, 42, ["2026-09-06T12:00","2026-09-06T12:00"], default));
        var p = await service.CreateAsync(club, f.Me.Id, 42, ["2026-09-06T12:00", "2026-09-07T12:00"], default);
        await service.UpdateAsync(club, f.Other.Id, 42, p.Id, false, [0], default, acceptsEnrollment: true);
        f.Clock.Now = p.Slots[0].StartsAtUtc;
        await Assert.ThrowsAsync<ArgumentException>(() => service.UpdateAsync(club, f.Other.Id, 42, p.Id, false, [0], default, acceptsEnrollment: true));
        var updated = await service.UpdateAsync(club, f.Other.Id, 42, p.Id, false, [1], default, acceptsEnrollment: true);
        Assert.Equal([1, 1], updated.Slots.Select(x => x.VoteCount));
        f.Clock.Now = p.Slots[1].StartsAtUtc;
        Assert.Empty(await service.ListAsync(club, f.Other.Id, null, default));
        Assert.Equal("expired", Assert.Single(await service.ListAsync(club, f.Other.Id, 42, default)).Status);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.UpdateAsync(club, f.Other.Id, 42, p.Id, false, [], default, acceptsEnrollment: true));
    }
}
