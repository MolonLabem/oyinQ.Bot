namespace oyinQ.Bot.Data.Entities;

public interface IGroupPublication
{
    long? TelegramChatId { get; set; }
    int? TelegramMessageId { get; set; }
    GatheringPublicationStatus PublicationStatus { get; set; }
    long PublicationRevision { get; set; }
    Guid? PublicationAttemptId { get; set; }
    DateTimeOffset? PublicationLeaseExpiresAt { get; set; }
}
