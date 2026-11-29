namespace oyinQ.Bot.Data.Entities;

public sealed class KnownTelegramChat
{
    public long TelegramChatId { get; set; }
    public string? Title { get; set; }
    public string? Username { get; set; }
    public bool IsForum { get; set; }
    public bool IsBotPresent { get; set; } = true;
    public DateTimeOffset? BotRemovedAt { get; set; }
    public DateTimeOffset? BotMembershipChangedAt { get; set; }
    public int? BotMembershipUpdateId { get; set; }
    public DateTimeOffset? LastSetupInvitationAt { get; set; }
    public string? TelegramPhotoFileId { get; set; }
    public DateTimeOffset? TelegramPhotoUpdatedAt { get; set; }
    public DateTimeOffset FirstSeenAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
