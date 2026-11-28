using Microsoft.EntityFrameworkCore;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Catalog;
using oyinQ.Bot.Features.Gatherings;

namespace oyinQ.Bot.Tests;

public sealed partial class PostgreSqlStabilizationTests
{
    [PostgreSqlFact]
    public async Task GameSummaryOnlyRefreshesUpcomingOriginalsAndInFlightPublications()
    {
        await using var database = await Database.CreateAsync();
        var actor = await SeedAsync(database);
        await using var db = database.Open();
        GameGathering Game(GatheringPublicationStatus state, int? message, string? note = null, long id = 42)
        {
            var row = GatheringRules.Create("club", Snapshot() with { BggId = id }, actor.Id,
                Now.AddHours(2), 1, 2, 4, note, false, Now);
            row.PublicationRevision = 3;
            row.PublicationStatus = state;
            row.TelegramMessageId = message;
            db.GameGatherings.Add(row);
            return row;
        }
        var posted = Game(GatheringPublicationStatus.Published, 17);
        var inFlight = Game(GatheringPublicationStatus.Delivering, null);
        var excluded = new[] {
            Game(GatheringPublicationStatus.Failed, null), Game(GatheringPublicationStatus.NotRequired, null),
            Game(GatheringPublicationStatus.DeliveryUnknown, null), Game(GatheringPublicationStatus.Pending, null),
            Game(GatheringPublicationStatus.Published, 18, "Текст организатора"),
            Game(GatheringPublicationStatus.Published, 19, id: 43),
            Game(GatheringPublicationStatus.Published, 20), Game(GatheringPublicationStatus.Published, 21)
        };
        excluded[^2].StartsAtUtc = Now.AddHours(-1);
        excluded[^1].Status = GatheringStatus.Cancelled;
        await db.SaveChangesAsync();
        await GameSummaryPublication.MarkChangedAsync(db, 42, Now, default);
        Assert.Equal(4, posted.PublicationRevision);
        Assert.Equal(GatheringPublicationStatus.Pending, posted.PublicationStatus);
        Assert.Equal(17, posted.TelegramMessageId);
        Assert.Equal(4, inFlight.PublicationRevision);
        Assert.Equal(GatheringPublicationStatus.Delivering, inFlight.PublicationStatus);
        Assert.All(excluded, g => Assert.Equal(3, g.PublicationRevision));
        db.ChangeTracker.Clear();
        Assert.Equal(2, await db.GameGatherings.CountAsync(g => g.PublicationRevision == 4));
    }
}
