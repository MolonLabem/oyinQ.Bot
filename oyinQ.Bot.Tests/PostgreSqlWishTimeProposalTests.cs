using Microsoft.EntityFrameworkCore;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Catalog;
using oyinQ.Bot.Features.Collections;
using oyinQ.Bot.Features.Communities;
using oyinQ.Bot.Features.Gatherings;
using oyinQ.Bot.Features.Notifications;
using oyinQ.Bot.Integrations.Telegram;

namespace oyinQ.Bot.Tests;

public sealed partial class PostgreSqlStabilizationTests
{
    [PostgreSqlFact]
    public async Task RestoredMinimumObservesDispatcherExpiringThePreviousThresholdIntent()
    {
        await using var database = await Database.CreateAsync();
        var host = await SeedAsync(database);
        var intent = new NotificationIntent(host.TelegramUserId, NotificationKind.WishTimeThreshold, "slot-0",
            "Минимум набран", "club", ProposalId: Guid.NewGuid(), ProposalSlot: 0);
        await using var dispatcher = database.Open();
        await new NotificationService(dispatcher, Time).EnqueueAsync(intent, default);
        await using var expiring = await dispatcher.Database.BeginTransactionAsync();
        await dispatcher.Notifications.ExecuteUpdateAsync(set => set.SetProperty(n => n.State, NotificationState.Expired));
        await using var voter = database.Open();
        await using var restoring = await voter.Database.BeginTransactionAsync();
        var pid = await voter.Database.SqlQueryRaw<int>("SELECT pg_backend_pid() AS \"Value\"").SingleAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var reconsider = new NotificationService(voter, Time).EnqueueAsync(intent, timeout.Token);
        while (!reconsider.IsCompleted && !await dispatcher.Database.SqlQuery<bool>(
            $"SELECT cardinality(pg_blocking_pids({pid})) > 0 AS \"Value\"").SingleAsync(timeout.Token))
            await Task.Delay(20, timeout.Token);
        await expiring.CommitAsync();
        await reconsider;
        await restoring.CommitAsync();
        Assert.Equal(NotificationState.Pending, (await dispatcher.Notifications.AsNoTracking().SingleAsync()).State);
    }

    [PostgreSqlFact]
    public async Task ErasingProfileClosesPublishedPollAndRefreshesGroupVoteCounts()
    {
        await using var database = await Database.CreateAsync();
        var host = await SeedAsync(database);
        await using var db = database.Open();
        var other = await new ParticipantIdentityService(db, Time).GetOrCreateAsync(67890, null, "Участник", "club", default);
        WishTimeProposal PublishedPoll(long owner, int message) => new()
        {
            HostId = owner, CommunityKey = "club", BggId = 42, CreatedAt = Now, ExpiresAt = Now.AddDays(2),
            Slots = [Now.AddDays(1), Now.AddDays(2)], MinimumPlayers = 2, Comment = "Комментарий автора",
            SnapshotJson = ClubCollectionSerializer.Serialize(new(2, [new(42, "Игра", null, null, 2, 4, null, [])])),
            TelegramChatId = -10012345, TelegramMessageId = message, PublicationStatus = GatheringPublicationStatus.Published
        };
        var hosted = PublishedPoll(host.Id, 11);
        var joined = PublishedPoll(other.Id, 12);
        joined.Votes.Add(new() { ParticipantId = host.Id, Slot = 0 });
        db.AddRange(hosted, joined, new TelegramParticipationCallback { ProposalId = joined.Id, ParticipantId = host.Id, CallbackId = "erase-click" });
        await db.SaveChangesAsync();
        await ProfileDeletion(db).DeleteAsync(host.TelegramUserId, default);
        await using var verify = database.Open();
        var closed = await verify.WishTimeProposals.SingleAsync(p => p.Id == hosted.Id);
        Assert.True(closed.Cancelled);
        Assert.Null(closed.Comment);
        Assert.Equal(11, closed.TelegramMessageId);
        Assert.Equal(GatheringPublicationStatus.Pending, closed.PublicationStatus);
        var active = await verify.WishTimeProposals.Include(p => p.Votes).SingleAsync(p => p.Id == joined.Id);
        Assert.False(active.Cancelled);
        Assert.Empty(active.Votes);
        Assert.Equal(GatheringPublicationStatus.Pending, active.PublicationStatus);
        Assert.Empty(await verify.TelegramParticipationCallbacks.ToArrayAsync());
    }

    [PostgreSqlFact]
    public async Task WishTimeUpgradePreservesLegacyGameTimesAndVotesWithoutPublishingOldPolls()
    {
        await using var database = await Database.CreateAsync("20261127071810_LiveCollectionSources");
        var proposalId = Guid.NewGuid();
        var slots = new[] { Now.AddHours(1), Now.AddHours(3) };
        var snapshot = ClubCollectionSerializer.Serialize(new(2, [new(42, "Сохранённая игра", null, null, 3, 6, null, [])]));
        await using var db = database.Open();
        var ids = await db.Database.SqlQuery<long>($"""
            INSERT INTO "Participants" ("TelegramUserId","DisplayName","CreatedAt","UpdatedAt")
            VALUES (12345,'Игрок',{Now},{Now}) RETURNING "Id" AS "Value"
            """).ToArrayAsync();
        var host = Assert.Single(ids);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "OyinQCommunities" ("Key","Name","TelegramChatId","Mode","TimeZoneId","IsActive","CreatedAt","UpdatedAt")
            VALUES ('club','Клуб',-10012345,0,'UTC',true,{Now},{Now})
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "WishTimeProposals" ("Id","CommunityKey","HostId","BggId","SnapshotJson","CreatedAt","ExpiresAt","Slots","Cancelled")
            VALUES ({proposalId},'club',{host},42,{snapshot}::jsonb,{Now},{slots[1]},{slots},false)
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "WishTimeVotes" ("ProposalId","ParticipantId","Slot") VALUES ({proposalId},{host},1)
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "RecruitmentDigests" ("CommunityKey","State","RequestedAt") VALUES ('club',0,{Now})
            """);
        await db.Database.MigrateAsync();
        await db.Database.MigrateAsync();

        var oldDigest = await db.RecruitmentDigests.SingleAsync();
        Assert.Null(oldDigest.GatheringId);
        Assert.False(oldDigest.ExplicitAnnouncement);
        var binding = await db.OyinQCommunities.SingleAsync();
        Assert.True(binding.AutoRecruitmentEnabled);
        Assert.Equal(12, binding.AutoRecruitmentLeadHours);
        var club = binding.ToBotCommunity();
        var service = new WishTimeProposalService(db, Time);
        var p = await service.GetAsync(club, host, proposalId, default);
        Assert.Equal("Сохранённая игра", p.Title);
        Assert.False(p.AutoEnrollVoters);
        Assert.All(p.Slots, slot => Assert.Null(slot.Voters));
        Assert.Equal(3, p.MinimumPlayers);
        Assert.Null(p.Comment);
        Assert.Equal(slots, p.Slots.Select(s => s.StartsAtUtc));
        Assert.Equal([0, 1], p.Slots.Select(s => s.VoteCount));
        Assert.True(p.Slots[1].Voted);
        Assert.Equal("NotRequired", p.PublicationState);
        var updated = await service.UpdateAsync(club, host, 42, proposalId, false, [0, 1], default);
        Assert.Equal("NotRequired", updated.PublicationState);
        Assert.Equal([1, 1], updated.Slots.Select(s => s.VoteCount));
    }

    [PostgreSqlFact]
    public async Task VoteCommittedDuringMembershipLookupIsRecheckedAndEnrolledOnRetry()
    {
        await using var database = await Database.CreateAsync();
        var host = await SeedAsync(database);
        await using var seed = database.Open();
        var club = (await seed.OyinQCommunities.SingleAsync()).ToBotCommunity();
        var identity = new ParticipantIdentityService(seed, Time);
        var first = await identity.GetOrCreateAsync(557701, null, "Первый игрок", club.Key, default);
        var later = await identity.GetOrCreateAsync(557702, null, "Второй игрок", club.Key, default);
        var catalog = new GameCatalogService(seed, new(seed, new(seed, new(seed, Time), Time)), Time);
        await new GameWishService(seed, catalog, new Bgg(), Time).SetAsync(club.Key, first.Id, 42, true, default);
        var polls = new WishTimeProposalService(seed, Time);
        var poll = await polls.CreateAsync(club, host.Id, 42, ["2026-09-05T12:00", "2026-09-05T15:00"], default);
        await polls.UpdateAsync(club, first.Id, 42, poll.Id, false, [0], default, acceptsEnrollment: true);
        var command = Command() with { GameSource = "demand", StartsAt = poll.Slots[0].StartsAtUtc, ProposalId = poll.Id,
            MaximumPlayers = 2, PreferredVoterIds = [first.PublicId], OperationId = Guid.NewGuid() };
        var entered = Signal();
        var resume = Signal();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        async Task<GameGathering> Create()
        {
            await using var db = database.Open();
            var service = new GatheringManagementService(db, new(db, new Bgg()), new(db, Time), new(db, new(db, Time)), Time,
                membership: new PausedMembership(entered, resume));
            return await service.CreateAsync(club, new(host.TelegramUserId), command, timeout.Token);
        }
        var creation = Create();
        await entered.Task.WaitAsync(timeout.Token);
        try { await polls.UpdateAsync(club, later.Id, 42, poll.Id, false, [0], timeout.Token, acceptsEnrollment: true); }
        finally { resume.TrySetResult(); }
        await Assert.ThrowsAsync<WishTimeRosterChangedException>(() => creation);
        Assert.Empty(await seed.GameGatherings.AsNoTracking().ToArrayAsync());
        var saved = await Create();
        Assert.Equal(saved.PublicId, (await Create()).PublicId);
        var roster = await seed.GameGatheringParticipants.AsNoTracking().ToDictionaryAsync(p => p.ParticipantId, p => p.Status);
        Assert.Equal(2, roster.Count);
        Assert.Equal(GatheringParticipationStatus.Confirmed, roster[first.Id]);
        Assert.Equal(GatheringParticipationStatus.Waitlisted, roster[later.Id]);
    }

    private sealed class PausedMembership(TaskCompletionSource entered, TaskCompletionSource resume) : ICommunityMembershipVerifier
    {
        public async Task<bool> IsMemberAsync(long group, long actor, CancellationToken ct)
        {
            entered.TrySetResult();
            await resume.Task.WaitAsync(ct);
            return true;
        }
    }

    [PostgreSqlFact]
    public async Task ConcurrentWishTimeProposalRetriesCreateOnePollAndOneGathering()
    {
        await using var database = await Database.CreateAsync();
        var host = await SeedAsync(database);
        await using var seed = database.Open();
        var club = (await seed.OyinQCommunities.SingleAsync()).ToBotCommunity();
        var catalog = new GameCatalogService(seed, new(seed, new(seed, new(seed, Time), Time)), Time);
        await new GameWishService(seed, catalog, new Bgg(), Time).SetAsync("club", host.Id, 42, true, default);
        var proposals = await Task.WhenAll(Enumerable.Range(0, 3).Select(async _ =>
        {
            await using var db = database.Open();
            return await new WishTimeProposalService(db, Time).CreateAsync(club, host.Id, 42,
                ["2026-09-05T12:00", "2026-09-05T15:00"], default);
        }));
        var id = Assert.Single(proposals.Select(x => x.Id).Distinct());
        await Task.WhenAll(Enumerable.Range(0, 3).Select(async _ =>
        {
            await using var db = database.Open();
            var vote = await new WishTimeProposalService(db, Time).ToggleAsync(club, host.Id, id, 0, "same-callback", default, acceptsEnrollment: true);
            Assert.True(vote.Slots[0].Voted);
        }));
        Assert.Single(await seed.WishTimeVotes.ToArrayAsync());
        Assert.Single(await seed.TelegramParticipationCallbacks.ToArrayAsync());
        var notice = Assert.Single(await seed.Notifications.Where(n => n.Kind == NotificationKind.WishTimeThreshold).ToArrayAsync());
        (await seed.Participants.SingleAsync()).PrivateChatStartedAt = Now;
        await seed.SaveChangesAsync();
        var transport = new Transport();
        var dispatcher = new NotificationDispatcher(seed, Time, transport, membership: new ImportMembership(host.TelegramUserId));
        Assert.True(await dispatcher.ProcessOneAsync(default));
        Assert.Equal(1, transport.Calls);
        Assert.Equal(NotificationState.Delivered, notice.State);
        Assert.Contains("Голосов за это время: 1", notice.Text);
        var cmd = Command() with { GameSource = "demand", StartsAt = proposals[0].Slots[0].StartsAtUtc, ProposalId = id };
        var outcomes = await Task.WhenAll(Enumerable.Range(0, 3).Select(async _ =>
        {
            await using var db = database.Open();
            try
            {
                return (Guid?) (await Management(db, new Bgg()).CreateAsync(club, new(host.TelegramUserId, null, "Игрок"),
                    cmd with { OperationId = Guid.NewGuid() }, default)).PublicId;
            }
            catch (InvalidOperationException e) when (e.Message == "Предложение уже закрыто.") { return null; }
        }));
        var winner = Assert.Single(outcomes, x => x.HasValue);
        Assert.Equal(1, await seed.GameGatherings.CountAsync());
        Assert.Equal(winner, Assert.Single(await new WishTimeProposalService(seed, Time).ListAsync(club, host.Id, null, default)).GatheringId);
        Assert.Empty(await seed.GameGatheringParticipants.ToArrayAsync());
    }
}
