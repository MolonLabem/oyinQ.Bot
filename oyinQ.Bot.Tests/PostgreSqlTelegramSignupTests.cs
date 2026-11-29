using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Gatherings;
using oyinQ.Bot.Integrations.Telegram;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;

namespace oyinQ.Bot.Tests;

public sealed partial class PostgreSqlStabilizationTests
{
    [PostgreSqlFact]
    public async Task TelegramSignupPersistsOneReceiptAndUpgradeRefreshesOnlyUpcomingPublishedCards()
    {
        await using var database = await Database.CreateAsync();
        var host = await SeedAsync(database);
        await using var db = database.Open();
        var player = await new ParticipantIdentityService(db, Time).GetOrCreateAsync(12346, null, "Участник", null, default);
        var start = DateTimeOffset.UtcNow.AddDays(2);
        GameGathering Published(DateTimeOffset date, int message)
        {
            var g = GatheringRules.Create("club", Snapshot(), host.Id, date, 1, 2, 3, null, false, Now);
            g.TelegramChatId = -10012345;
            g.TelegramMessageId = message;
            g.PublicationStatus = GatheringPublicationStatus.Published;
            db.GameGatherings.Add(g);
            return g;
        }
        var upcoming = Published(start, 71);
        var cancelled = Published(start, 72);
        cancelled.Status = GatheringStatus.Cancelled;
        await db.SaveChangesAsync();
        var origin = TelegramPublicationMessage.Match(new CallbackQuery { Id = "signup", Message = new Message
            { Id = 71, Chat = new Chat { Type = ChatType.Group, Id = -10012345 } } }, -10012345, 71, 123456)!;
        var service = new GatheringService(db, new(db, Time));
        await service.JoinAsync(upcoming.PublicId, "club", player.TelegramUserId, Now, default, origin: origin);
        await service.LeaveAsync(upcoming.PublicId, "club", player.TelegramUserId, Now, default);
        db.ChangeTracker.Clear();
        var replay = await service.JoinAsync(upcoming.PublicId, "club", player.TelegramUserId, Now, default, origin: origin);
        Assert.Equal(GatheringParticipationStatus.Withdrawn, Assert.Single(replay.Gathering.Participants).Status);
        Assert.Equal(upcoming.Id, (await db.TelegramParticipationCallbacks.SingleAsync()).GatheringId);
        replay.Gathering.PublicationStatus = GatheringPublicationStatus.Published;
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261128233317_WishTimeInlineMessageAddress");
        await migrator.MigrateAsync();
        Assert.Equal(GatheringPublicationStatus.Pending, (await db.GameGatherings.FindAsync(upcoming.Id))!.PublicationStatus);
        Assert.Equal(GatheringPublicationStatus.Published, (await db.GameGatherings.FindAsync(cancelled.Id))!.PublicationStatus);
        Assert.Equal(GatheringParticipationStatus.Withdrawn, (await db.GameGatheringParticipants.SingleAsync()).Status);
    }
}
