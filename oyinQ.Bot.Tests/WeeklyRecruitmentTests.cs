using oyinQ.Bot.Common.Options;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Gatherings;

namespace oyinQ.Bot.Tests;

public sealed class WeeklyRecruitmentTests
{
    private static readonly WeeklyDigestSettings Friday = new(true, DayOfWeek.Friday, 18 * 60);

    [Theory]
    [InlineData(BotMode.Club)]
    [InlineData(BotMode.Camp)]
    public async Task FridayEveningQueuesOnlyFutureLocalWeekendGames(BotMode mode)
    {
        await using var f = new PlanningFixture();
        var saturday = DateTimeOffset.Parse("2026-09-04T15:00:00Z");
        var first = f.Gathering("game", saturday);
        var last = f.Gathering("game", saturday.AddDays(2).AddSeconds(-1));
        f.Gathering("game", saturday.AddDays(2));
        f.Gathering("game", saturday.AddSeconds(-1));
        f.Gathering("game", saturday.AddHours(4)).Status = GatheringStatus.Closed;
        f.Gathering("game", saturday.AddHours(5)).Guests = [new(), new(), new()];
        var community = first.Community;
        community.Mode = mode;
        community.TimeZoneId = "Asia/Tokyo";
        if (mode == BotMode.Camp) f.Db.Camps.Add(new() { BotChat = community, Status = CampStatus.Active,
            StartsAtUtc = saturday, EndsAtUtc = saturday.AddDays(2) });
        await f.Db.SaveChangesAsync();
        var service = new RecruitmentDigestService(f.Db, f.Clock);
        await service.PlanWeeklyAsync(default);
        Assert.Empty(f.Db.RecruitmentDigests);
        await service.SetWeeklyAsync("game", Friday, default);
        var due = DateTimeOffset.Parse("2026-09-04T09:00Z");
        Assert.Equal(due, community.NextWeeklyDigestAt);
        f.Clock.Now = due.AddSeconds(-1);
        await service.PlanWeeklyAsync(default);
        Assert.Empty(f.Db.RecruitmentDigests);
        f.Clock.Now = due;
        await service.PlanWeeklyAsync(default);
        var row = Assert.Single(f.Db.RecruitmentDigests);
        Assert.Equal(new DateOnly(2026, 9, 5), row.WeekendStart);
        Assert.Equal(due, community.LastRecruitmentDigestAt);
        Assert.Equal(due.AddDays(7), community.NextWeeklyDigestAt);
        var weekend = RecruitmentWeekend.For(row.WeekendStart!.Value, TimeZoneInfo.FindSystemTimeZoneById(community.TimeZoneId));
        var candidates = await GatheringRecruitment.LoadCandidatesAsync(f.Db, community.Key, f.Clock.Now, false, default, weekend);
        Assert.Equal([first.Id, last.Id], GatheringRecruitment.Rank(candidates, f.Clock.Now, weekend: weekend).Select(x => x.Id));
        Assert.Equal(2, RecruitmentDigestFormatter.Build(candidates, community.Key, community.TimeZoneId, f.Clock.Now, "test_bot", weekend: weekend).Total);
        // Even forcing a second wake after an ambiguous delivery and an expired cooldown cannot enqueue a second copy.
        row.State = RecruitmentDigestState.DeliveryUnknown;
        community.NextWeeklyDigestAt = due;
        f.Clock.Now = due.AddHours(5);
        await f.Db.SaveChangesAsync();
        await service.PlanWeeklyAsync(default);
        Assert.Single(f.Db.RecruitmentDigests);
    }

    [Fact]
    public async Task CooldownDefersTheWeeklyRequestAndRestartSkipsExpiredWeeks()
    {
        await using var f = new PlanningFixture();
        var saturday = DateTimeOffset.Parse("2026-09-05T08:00Z");
        var community = f.Gathering("club", saturday).Community;
        var service = new RecruitmentDigestService(f.Db, f.Clock);
        await f.Db.SaveChangesAsync();
        await service.SetWeeklyAsync("club", Friday, default);
        var due = community.NextWeeklyDigestAt!.Value;
        community.LastRecruitmentDigestAt = due.AddMinutes(-15);
        await f.Db.SaveChangesAsync();
        f.Clock.Now = due.AddMinutes(5);
        await service.PlanWeeklyAsync(default);
        Assert.Empty(f.Db.RecruitmentDigests);
        Assert.Equal(due.AddHours(4).AddMinutes(-15), community.NextWeeklyDigestAt);
        f.Clock.Now = due.AddHours(4);
        await service.PlanWeeklyAsync(default);
        Assert.Single(f.Db.RecruitmentDigests);
        f.Clock.Now = due.AddDays(17);
        await service.PlanWeeklyAsync(default);
        Assert.Single(f.Db.RecruitmentDigests);
        Assert.Equal(due.AddDays(21), community.NextWeeklyDigestAt);
        await service.SetWeeklyAsync("club", Friday with { Enabled = false }, default);
        Assert.Null(community.NextWeeklyDigestAt);
        Assert.Single(f.Db.RecruitmentDigests);
    }

    [Fact]
    public async Task DisableAndEmptyWeekendDoNotSendOrReserveACooldown()
    {
        await using var f = new PlanningFixture();
        var community = f.Gathering("club", f.Clock.Now.AddHours(6)).Community;
        var service = new RecruitmentDigestService(f.Db, f.Clock);
        await f.Db.SaveChangesAsync();
        await service.SetWeeklyAsync("club", Friday, default);
        var due = community.NextWeeklyDigestAt!.Value;
        f.Clock.Now = due;
        await service.PlanWeeklyAsync(default);
        Assert.Empty(f.Db.RecruitmentDigests);
        Assert.Null(community.LastRecruitmentDigestAt);
        await service.SetWeeklyAsync("club", Friday with { Enabled = false }, default);
        f.Gathering("club", due.AddDays(8));
        await f.Db.SaveChangesAsync();
        f.Clock.Now = due.AddDays(7);
        await service.PlanWeeklyAsync(default);
        Assert.Empty(f.Db.RecruitmentDigests);
        Assert.Null(community.NextWeeklyDigestAt);
    }

    [Theory]
    [InlineData("2026-03-23T00:00Z", "2026-03-29T01:00Z", 47)]
    [InlineData("2026-10-19T00:00Z", "2026-10-25T00:30Z", 49)]
    public void DstGapFiresAtFirstValidMinuteAndFoldFiresOnce(string monday, string expectedDue, int hours)
    {
        var schedule = WeeklyRecruitmentSchedule.For(DateTimeOffset.Parse(monday), "Europe/Berlin", DayOfWeek.Sunday, 150);
        Assert.Equal(DateTimeOffset.Parse(expectedDue), schedule.Due);
        Assert.Equal(TimeSpan.FromHours(hours), schedule.Weekend.End - schedule.Weekend.Start);
    }
}

public sealed partial class PostgreSqlStabilizationTests
{
    [Theory]
    [InlineData(false, RecruitmentDigestState.Delivered)]
    [InlineData(true, RecruitmentDigestState.Expired)]
    public async Task WeeklyDispatchChecksTheScheduleAndItsOwnWeekendThroughSunday(bool disable, RecruitmentDigestState expected)
    {
        await using var f = new PlanningFixture();
        var g = f.Gathering("club", DateTimeOffset.Parse("2026-09-06T20:00Z"));
        g.Community.TimeZoneId = "UTC";
        var service = new RecruitmentDigestService(f.Db, f.Clock);
        var friday = new WeeklyDigestSettings(true, DayOfWeek.Friday, 18 * 60);
        await f.Db.SaveChangesAsync();
        await service.SetWeeklyAsync("club", friday, default);
        f.Clock.Now = g.Community.NextWeeklyDigestAt!.Value;
        await service.PlanWeeklyAsync(default);
        if (disable) await service.SetWeeklyAsync("club", friday with { Enabled = false }, default);
        f.Clock.Now = f.Clock.Now.AddHours(48);
        using var http = new HttpClient(new ReleaseBot());
        var bot = new Telegram.Bot.TelegramBotClient("123456:abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNO", http);
        var sender = new ReleaseSender();
        Assert.True(await new RecruitmentDigestDispatcher(f.Db, f.Clock, service, sender, bot,
            NullLogger<RecruitmentDigestDispatcher>.Instance).ProcessOneAsync(default));
        Assert.Equal(expected, (await f.Db.RecruitmentDigests.SingleAsync()).State);
        Assert.Equal(disable ? 0 : 1, sender.Calls);
    }

    [PostgreSqlFact]
    public async Task ConcurrentWeeklySchedulersReserveOneWeekendAndDisableDuringPreparationStopsDelivery()
    {
        await using var database = await Database.CreateAsync();
        var actor = await SeedAsync(database);
        var friday = new WeeklyDigestSettings(true, DayOfWeek.Friday, 18 * 60);
        var clock = new PlanningClock { Now = Now };
        await using (var db = database.Open())
        {
            db.GameGatherings.Add(new() { CommunityKey = "club", OrganizerParticipantId = actor.Id, PublicId = Guid.NewGuid(),
                StartsAtUtc = Now.AddDays(2), Status = GatheringStatus.Recruiting, MinimumPlayers = 2, DesiredPlayers = 3, MaximumPlayers = 4,
                GameSnapshotJson = GatheringGameSnapshotSerializer.Serialize(Snapshot()) });
            await db.SaveChangesAsync();
            await new RecruitmentDigestService(db, clock).SetWeeklyAsync("club", friday, default);
            clock.Now = (await db.OyinQCommunities.SingleAsync()).NextWeeklyDigestAt!.Value;
        }
        async Task Plan()
        {
            await using var db = database.Open();
            await new RecruitmentDigestService(db, clock).PlanWeeklyAsync(default);
        }
        await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Plan()));
        using var http = new HttpClient(new ReleaseBot());
        var bot = new Telegram.Bot.TelegramBotClient("123456:abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNO", http);
        var sender = new PausedDigestSender();
        await using var dispatch = database.Open();
        var sending = new RecruitmentDigestDispatcher(dispatch, clock, new(dispatch, clock), sender, bot,
            NullLogger<RecruitmentDigestDispatcher>.Instance).ProcessOneAsync(default);
        try
        {
            await sender.Entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
            await using var settings = database.Open();
            await new RecruitmentDigestService(settings, clock).SetWeeklyAsync("club", friday with { Enabled = false }, default);
        }
        finally { sender.Resume.TrySetResult(); }
        Assert.True(await sending.WaitAsync(TimeSpan.FromSeconds(15)));
        Assert.Equal(0, sender.Sends);
        await using var verify = database.Open();
        Assert.Equal(RecruitmentDigestState.Expired, (await verify.RecruitmentDigests.SingleAsync()).State);
        Assert.Null((await verify.OyinQCommunities.SingleAsync()).LastRecruitmentDigestAt);
    }
}
