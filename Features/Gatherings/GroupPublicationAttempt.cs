using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Integrations.Telegram;
using Telegram.Bot.Types;

namespace oyinQ.Bot.Features.Gatherings;

internal static class GroupPublicationAttempt
{
    public static Guid Prepare(IGroupPublication row, DateTimeOffset now)
    {
        var attempt = Guid.NewGuid();
        row.PublicationAttemptId = attempt;
        row.PublicationStatus = GatheringPublicationStatus.Preparing;
        row.PublicationLeaseExpiresAt = now.AddMinutes(2);
        return attempt;
    }

    public static void Recover(IGroupPublication row) => Reset(row,
        row.PublicationStatus == GatheringPublicationStatus.Delivering && row.TelegramMessageId is null
            ? GatheringPublicationStatus.DeliveryUnknown : GatheringPublicationStatus.Failed);

    public static void Deliver(IGroupPublication row, DateTimeOffset now)
    {
        row.PublicationStatus = GatheringPublicationStatus.Delivering;
        row.PublicationLeaseExpiresAt = now.AddMinutes(2);
    }

    public static void Reset(IGroupPublication row, GatheringPublicationStatus status)
    {
        row.PublicationAttemptId = null;
        row.PublicationLeaseExpiresAt = null;
        row.PublicationStatus = status;
    }

    public static bool UnknownSend(Exception error) =>
        !TelegramGroupMessageSender.IsDefinitiveSendFailure(error);

    public static bool Finish(IGroupPublication row, Guid attempt, long revision, Message? receipt, bool failed, bool unknown)
    {
        // A late confirmed send can reconcile an unknown outcome, never replace a newer attempt.
        if (row.PublicationAttemptId != attempt && !(receipt is not null && row.PublicationStatus == GatheringPublicationStatus.DeliveryUnknown))
            return false;
        if (receipt is not null)
        {
            row.TelegramChatId = receipt.Chat.Id;
            row.TelegramMessageId = receipt.Id;
        }
        Reset(row, failed
            ? unknown ? GatheringPublicationStatus.DeliveryUnknown : GatheringPublicationStatus.Failed
            : row.PublicationRevision == revision ? GatheringPublicationStatus.Published : GatheringPublicationStatus.Pending);
        return true;
    }
}
