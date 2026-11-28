using oyinQ.Bot.Data;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Gatherings;

namespace oyinQ.Bot.Features.Catalog;

internal static class GameSummaryPublication
{
    public static Task MarkChangedAsync(AppDbContext db, long bggId, DateTimeOffset now, CancellationToken ct)
    {
        // Include a first post already crossing its send boundary. Its attempt owns delivery,
        // and a newer revision will edit that same message after Telegram confirms its ID.
        var affected = GatheringListQuery.WithGame(db, bggId).Where(x =>
            x.StartsAtUtc > now && GatheringLifecycle.ScheduledStatuses.Contains(x.Status)
            && (x.Description == null || x.Description == "")
            && x.PublicationStatus != GatheringPublicationStatus.NotRequired
            && x.PublicationStatus != GatheringPublicationStatus.DeliveryUnknown
            && (x.TelegramMessageId != null || x.PublicationStatus == GatheringPublicationStatus.Preparing
                || x.PublicationStatus == GatheringPublicationStatus.Delivering));
        return GatheringPublication.RequestUpdatesAsync(db, affected, ct);
    }
}
