using Microsoft.EntityFrameworkCore;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Gatherings;
using oyinQ.Bot.Features.Notifications;

namespace oyinQ.Bot.Tests;

public sealed class PlayHistoryTests
{
    [Fact]
    public async Task HistoricalConfirmationReminderExpiresWithoutSending()
    {
        await using var f = new PlanningFixture();
        f.Me.PrivateChatStartedAt = f.Clock.Now;
        var row = new Notification { Participant = f.Me, Kind = NotificationKind.PlayConfirmationReminder,
            DeduplicationKey = "old-confirmation", NextAttemptAt = f.Clock.Now };
        f.Db.Notifications.Add(row);
        await f.Db.SaveChangesAsync();
        var transport = new NoMessages();
        Assert.True(await new NotificationDispatcher(f.Db, f.Clock, transport).ProcessOneAsync(default));
        Assert.Equal(NotificationState.Expired, row.State);
        Assert.False(await new NotificationDispatcher(f.Db, f.Clock, transport).ProcessOneAsync(default));
    }

    [Fact]
    public async Task CompletedGatheringExportsFromSignedUpRosterAndSavedCorrectionsTakePrecedence()
    {
        await using var f = new PlanningFixture();
        var g = f.Gathering("club", f.Clock.Now.AddDays(-1));
        g.Status = GatheringStatus.Completed;
        g.Participants.Add(new() { Participant = f.Other, Status = GatheringParticipationStatus.Confirmed });
        g.Guests.Add(new() { PublicId = Guid.NewGuid(), DisplayName = "Гость" });
        var cancelled = f.Gathering("club", f.Clock.Now.AddDays(-2));
        cancelled.Status = GatheringStatus.Cancelled;
        var missed = f.Gathering("club", f.Clock.Now.AddDays(-3));
        missed.Status = GatheringStatus.Completed;
        missed.ConfirmedWasPlayed = false;
        await f.Db.SaveChangesAsync();
        var service = new GatheringPlayService(f.Db, f.Clock);
        var item = Assert.Single(await service.PlayedHistory(f.Other.Id, ["club"]).ToListAsync());
        var play = PlayExport.ForGathering(item, f.Clock.Now)!;
        Assert.Equal(g.PublicId, play.PublicId);
        Assert.Equal(3, play.Players.Count);
        Assert.All(play.Players, player => Assert.Null(player.Score));
        Assert.True(GatheringPlayService.CanExport(item, play, f.Other));
        Assert.Contains("createPlay", BgStatsPlayExportAdapter.Build(play));
        Assert.Empty(await service.PlayedHistory(f.Other.Id, ["elsewhere"]).ToListAsync());
        Assert.Null(PlayExport.ForGathering(cancelled, f.Clock.Now));
        Assert.Null(PlayExport.ForGathering(missed, f.Clock.Now));
        Assert.Empty(f.Db.GatheringPlayRecords);

        g.Participants.Single().AttendanceOutcome = AttendanceOutcome.NoShow;
        await f.Db.SaveChangesAsync();
        Assert.Empty(await service.PlayedHistory(f.Other.Id, ["club"]).ToListAsync());
        Assert.False(GatheringPlayService.CanExport(g, PlayExport.ForGathering(g, f.Clock.Now), f.Other));
        var saved = await service.SaveAsync(g.PublicId, "club", f.Me.Id,
            new(true, g.StartsAtUtc.AddHours(1), null, [new(f.Me.PublicId, 8, true)], [], 0), default);
        item = Assert.Single(await service.PlayedHistory(f.Me.Id, ["club"]).ToListAsync());
        var corrected = PlayExport.ForGathering(item, f.Clock.Now)!;
        Assert.Equal(play.PublicId, saved!.PublicId);
        Assert.Equal(8m, Assert.Single(corrected.Players).Score);
        Assert.Equal(60, corrected.DurationMinutes);
    }

    private sealed class NoMessages : INotificationTransport
    {
        public Task<NotificationReceipt> SendAsync(Notification notification, Participant recipient, CancellationToken ct) =>
            throw new InvalidOperationException("Unexpected Telegram message");
    }
}
