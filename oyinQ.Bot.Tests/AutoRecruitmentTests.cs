using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Gatherings;

namespace oyinQ.Bot.Tests;

public sealed class AutoRecruitmentTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task TelegramAndAdminPreviewShowTheSameInvitation(bool manual, bool minimumReached)
    {
        await using var f = new PlanningFixture();
        var start = new DateTimeOffset(2026, 11, 28, 9, 0, 0, TimeSpan.Zero);
        f.Clock.Now = start.AddHours(-3);
        var game = f.Gathering("club", start);
        game.Community.TimeZoneId = "Asia/Tashkent";
        game.CreatedAt = start.AddDays(-1);
        game.CanTeachRules = !minimumReached;
        if (minimumReached) game.Guests.Add(new());
        var snapshot = GatheringGameSnapshotSerializer.Deserialize(game.GameSnapshotJson);
        game.GameSnapshotJson = GatheringGameSnapshotSerializer.Serialize(snapshot with
        {
            Name = "Forbidden\nStars <&>",
            MinPlayTimeMinutes = minimumReached ? null : 120,
            MaxPlayTimeMinutes = minimumReached ? null : 180
        });
        await f.Db.SaveChangesAsync();
        var service = new RecruitmentAnnouncementService(f.Db, f.Clock);
        var preview = Assert.Single((await service.OverviewAsync("club", 1, 1, default)).Games);
        if (manual) await service.RequestAsync("club", game.PublicId, default);
        else await service.PlanDueAsync(default);
        var message = await service.MessageAsync(Assert.Single(f.Db.RecruitmentDigests), game.Community, "test_bot", default);

        const string title = "Forbidden Stars <&>";
        var date = "📅 сб, 28 ноября, 14:00" + (minimumReached ? "" : " | ⏱️ 120–\u2060180\u00a0мин\n\n📖 Правила объясню");
        var status = minimumReached ? "🟡 Ищем ещё 1 игрока" : "🔴 Для старта нужен ещё 1 игрок";
        Assert.Equal($"{title}\n{date}\n\n{status}", preview.Text);
        Assert.NotNull(message);
        Assert.Equal($"<b>Forbidden Stars &lt;&amp;&gt;</b>\n{date}\n\n<b>{status}</b>", message.Text);
        Assert.Equal("Записаться на игру", Assert.Single(Assert.Single(message.Keyboard.InlineKeyboard)).Text);
    }

    [Theory]
    [InlineData(2, "Для старта нужны ещё 2 игрока.", "Минимум набран. Ищем ещё 2 игроков.")]
    [InlineData(11, "Для старта нужны ещё 11 игроков.", "Минимум набран. Ищем ещё 11 игроков.")]
    [InlineData(21, "Для старта нужен ещё 21 игрок.", "Минимум набран. Ищем ещё 21 игрока.")]
    public void InvitationUsesPlayerCountForTheCurrentTarget(int missing, string forStart, string afterMinimum)
    {
        var game = new GameGathering { MinimumPlayers = missing + 1, DesiredPlayers = missing + 1, MaximumPlayers = missing + 5 };
        Assert.Equal(forStart, GatheringRecruitment.Describe(game, forAnnouncement: true).Text);
        game.MinimumPlayers = 1;
        Assert.Equal(afterMinimum, GatheringRecruitment.Describe(game, forAnnouncement: true).Text);
    }

    [Theory]
    [InlineData(43201, GatheringStatus.Recruiting, 0, false)]
    [InlineData(43200, GatheringStatus.Recruiting, 0, true)]
    [InlineData(5, GatheringStatus.Ready, 1, true)]
    [InlineData(5, GatheringStatus.Ready, 2, false)]
    [InlineData(0, GatheringStatus.Ready, 0, false)]
    [InlineData(5, GatheringStatus.Cancelled, 0, false)]
    [InlineData(5, GatheringStatus.Closed, 0, false)]
    public async Task AutomaticSearchUsesDueWindowAndCanonicalRoster(int seconds, GatheringStatus status, int guests, bool expected)
    {
        await using var f = new PlanningFixture();
        var g = f.Gathering("club", f.Clock.Now.AddSeconds(seconds));
        g.CreatedAt = f.Clock.Now.AddDays(-1);
        g.Status = status;
        for (var i = 0; i < guests; i++) g.Guests.Add(new());
        g.Participants.Add(new() { Participant = f.Other, Status = GatheringParticipationStatus.Waitlisted });
        await f.Db.SaveChangesAsync();
        var service = new RecruitmentAnnouncementService(f.Db, f.Clock);
        await service.PlanDueAsync(default);
        await service.PlanDueAsync(default);
        Assert.Equal(expected ? 1 : 0, await f.Db.RecruitmentDigests.CountAsync());
    }

    [Fact]
    public async Task ShortNoticeAndReschedulingRespectOriginalAnnouncementAndSentIdentity()
    {
        await using var f = new PlanningFixture();
        var g = f.Gathering("club", f.Clock.Now.AddHours(3));
        g.TelegramMessageId = 10;
        await f.Db.SaveChangesAsync();
        var service = new RecruitmentAnnouncementService(f.Db, f.Clock);
        await service.PlanDueAsync(default);
        Assert.Empty(f.Db.RecruitmentDigests);
        g.StartsAtUtc = f.Clock.Now.AddDays(2);
        await f.Db.SaveChangesAsync();
        await service.PlanDueAsync(default);
        Assert.Empty(f.Db.RecruitmentDigests);
        f.Clock.Now = g.StartsAtUtc.AddHours(-10);
        await service.PlanDueAsync(default);
        var row = Assert.Single(f.Db.RecruitmentDigests);
        row.State = RecruitmentDigestState.Delivered;
        g.StartsAtUtc = g.StartsAtUtc.AddHours(1);
        await f.Db.SaveChangesAsync();
        await service.PlanDueAsync(default);
        Assert.Equal(RecruitmentDigestState.Delivered, Assert.Single(f.Db.RecruitmentDigests).State);
    }

    [Fact]
    public async Task SettingsAndManualRequestsAreCommunityScopedAndShareManualCooldown()
    {
        await using var f = new PlanningFixture();
        var g = f.Gathering("club", f.Clock.Now.AddHours(20));
        var other = f.Gathering("other", g.StartsAtUtc);
        g.CreatedAt = other.CreatedAt = f.Clock.Now.AddDays(-1);
        await f.Db.SaveChangesAsync();
        var service = new RecruitmentAnnouncementService(f.Db, f.Clock);
        await service.SetAsync("club", new(false, 24, null), default);
        await service.PlanDueAsync(default);
        Assert.Empty(f.Db.RecruitmentDigests);
        await service.SetAsync("club", new(true, 24, null), default);
        await service.PlanDueAsync(default);
        Assert.Equal(g.Id, Assert.Single(f.Db.RecruitmentDigests).GatheringId);
        Assert.Null(g.Community.LastRecruitmentDigestAt);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RequestAsync("other", g.PublicId, default));
        Assert.True((await service.RequestAsync("other", other.PublicId, default)).Queued);
        Assert.False((await new RecruitmentDigestService(f.Db, f.Clock).RequestAsync("other", other.PublicId, f.Me.Id, default)).Queued);
        var overview = await service.OverviewAsync("other", 1, 1, default);
        Assert.Empty(overview.Games);
        Assert.True(Assert.Single(overview.History).Manual);
        Assert.Equal(12, overview.Settings.LeadHours);
        other.Community.RecruitmentTopicOverride = 77;
        await f.Db.SaveChangesAsync();
        var ordinaryGroup = await service.OverviewAsync("other", 1, 1, default);
        Assert.Null(ordinaryGroup.Settings.TopicOverride);
        await service.SetAsync("other", ordinaryGroup.Settings with { Enabled = false }, default);
        Assert.False(other.Community.AutoRecruitmentEnabled);
        await Assert.ThrowsAsync<ArgumentException>(() => service.SetAsync("club", new(true, 12, 123), default));
    }

    [Fact]
    public async Task BoundRecruitmentShowsTheAssignedTopicAndRejectsLegacyOverrides()
    {
        await using var f = new PlanningFixture();
        var g = f.Gathering("club", f.Clock.Now.AddHours(20));
        var chatId = g.Community.TelegramChatId;
        g.Community.ManagedMessageThreadId = 42;
        f.Db.KnownTelegramChats.Add(new() { TelegramChatId = chatId, IsForum = true });
        f.Db.TelegramForumTopics.AddRange(
            new TelegramForumTopic { TelegramChatId = chatId, MessageThreadId = 42, Name = "Клуб" },
            new TelegramForumTopic { TelegramChatId = chatId, MessageThreadId = 71, Name = "Кэмп" });
        await f.Db.SaveChangesAsync();
        var service = new RecruitmentAnnouncementService(f.Db, f.Clock);

        var settings = await service.OverviewAsync("club", 1, 1, default);
        Assert.True(settings.TopicBound);
        Assert.Equal("Клуб", settings.Destination);
        Assert.Empty(settings.Topics);
        await Assert.ThrowsAsync<ArgumentException>(() => service.SetAsync("club", new(true, 12, 0), default));
        await Assert.ThrowsAsync<ArgumentException>(() => service.SetAsync("club", new(true, 12, 71), default));
        await service.SetAsync("club", new(false, 24, null), default);
        Assert.False(g.Community.AutoRecruitmentEnabled);
    }

    [Fact]
    public async Task EarlyManualSendDoesNotConsumeAutomaticIdentityAndOnlyConfirmedFailuresCanBeRetried()
    {
        await using var f = new PlanningFixture();
        var g = f.Gathering("club", f.Clock.Now.AddDays(2));
        await f.Db.SaveChangesAsync();
        var service = new RecruitmentAnnouncementService(f.Db, f.Clock);
        Assert.True((await service.RequestAsync("club", g.PublicId, default)).Queued);
        var manual = await f.Db.RecruitmentDigests.SingleAsync();
        manual.State = RecruitmentDigestState.Delivered;
        await f.Db.SaveChangesAsync();
        f.Clock.Now = g.StartsAtUtc.AddHours(-12);
        await service.PlanDueAsync(default);
        var scheduled = await f.Db.RecruitmentDigests.SingleAsync(x => !x.ExplicitAnnouncement);
        Assert.NotEqual(manual.Id, scheduled.Id);
        scheduled.State = RecruitmentDigestState.Failed;
        await f.Db.SaveChangesAsync();
        Assert.True((await service.RetryAutomaticAsync("club", g.PublicId, default)).Queued);
        Assert.False(scheduled.ExplicitAnnouncement);
        Assert.Equal(2, await f.Db.RecruitmentDigests.CountAsync());
        scheduled.State = RecruitmentDigestState.DeliveryUnknown;
        await f.Db.SaveChangesAsync();
        Assert.False((await service.RequestAsync("club", g.PublicId, default)).Queued);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RetryAutomaticAsync("club", g.PublicId, default));
        await service.PlanDueAsync(default);
        Assert.Equal(RecruitmentDigestState.DeliveryUnknown, scheduled.State);
    }
}

public sealed partial class PostgreSqlStabilizationTests
{
    [Fact]
    public async Task AutoRecruitmentDispatchPrioritizesActualMissingMinimum()
    {
        await using var f = new PlanningFixture();
        var enough = f.Gathering("club", f.Clock.Now.AddHours(1));
        enough.Guests.Add(new());
        enough.Status = GatheringStatus.Recruiting;
        var shortTable = f.Gathering("club", f.Clock.Now.AddHours(2));
        shortTable.Status = GatheringStatus.Ready;
        enough.CreatedAt = shortTable.CreatedAt = f.Clock.Now.AddDays(-1);
        await f.Db.SaveChangesAsync();
        var service = new RecruitmentAnnouncementService(f.Db, f.Clock);
        await service.PlanDueAsync(default);
        using var http = new HttpClient(new ReleaseBot());
        var bot = new Telegram.Bot.TelegramBotClient("123456:abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNO", http);
        Assert.True(await new RecruitmentDigestDispatcher(f.Db, f.Clock, new(f.Db, f.Clock), new ReleaseSender(), bot,
            NullLogger<RecruitmentDigestDispatcher>.Instance).ProcessOneAsync(default));
        Assert.Equal(shortTable.Id, (await f.Db.RecruitmentDigests.SingleAsync(x => x.State == RecruitmentDigestState.Delivered)).GatheringId);
        Assert.Equal(enough.Id, (await f.Db.RecruitmentDigests.SingleAsync(x => x.State == RecruitmentDigestState.Pending)).GatheringId);
    }

    [PostgreSqlFact]
    public async Task AutoRecruitmentConcurrentPlanningRechecksBeforeSendAndRecoversAfterRescheduling()
    {
        await using var database = await Database.CreateAsync();
        var organizer = await SeedAsync(database);
        await using (var db = database.Open())
        {
            db.GameGatherings.Add(new() { PublicId = Guid.NewGuid(), CommunityKey = "club", OrganizerParticipantId = organizer.Id,
                MinimumPlayers = 2, DesiredPlayers = 3, MaximumPlayers = 4, GameSnapshotJson = GatheringGameSnapshotSerializer.Serialize(Snapshot()),
                CreatedAt = Now.AddDays(-1), StartsAtUtc = Now.AddHours(8), Status = GatheringStatus.Recruiting });
            await db.SaveChangesAsync();
        }
        var clock = new PlanningClock { Now = Now };
        async Task Plan()
        {
            await using var db = database.Open();
            await new RecruitmentAnnouncementService(db, clock).PlanDueAsync(default);
        }
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Plan()));
        using var http = new HttpClient(new ReleaseBot());
        var bot = new Telegram.Bot.TelegramBotClient("123456:abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNO", http);
        var sender = new PausedDigestSender();
        async Task<bool> Dispatch()
        {
            await using var db = database.Open();
            return await new RecruitmentDigestDispatcher(db, clock, new(db, clock), sender, bot,
                NullLogger<RecruitmentDigestDispatcher>.Instance).ProcessOneAsync(default);
        }
        var sending = Dispatch();
        await sender.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
        await using (var db = database.Open())
        {
            var g = await db.GameGatherings.SingleAsync();
            g.StartsAtUtc = Now.AddDays(2);
            await db.SaveChangesAsync();
        }
        sender.Resume.TrySetResult();
        Assert.True(await sending);
        Assert.Equal(0, sender.Sends);
        await Plan();
        Assert.False(await Dispatch());
        clock.Now = Now.AddDays(2).AddHours(-1);
        await Plan();
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Dispatch()));
        await Plan();
        Assert.False(await Dispatch());
        Assert.Equal(1, sender.Sends);
        await using var verify = database.Open();
        Assert.Equal(RecruitmentDigestState.Delivered, (await verify.RecruitmentDigests.SingleAsync()).State);
        Assert.Null((await verify.OyinQCommunities.SingleAsync()).LastRecruitmentDigestAt);
    }
}
