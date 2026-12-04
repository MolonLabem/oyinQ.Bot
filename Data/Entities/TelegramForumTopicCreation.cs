namespace oyinQ.Bot.Data.Entities;

public sealed class TelegramForumTopicCreation
{
    public long TelegramChatId { get; set; }
    public string RequestedName { get; set; } = "";
    public DateTimeOffset RequestedAt { get; set; }
}
