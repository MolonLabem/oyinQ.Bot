namespace oyinQ.Bot.Data.Entities;

public sealed class TelegramForumTopic
{
    public long TelegramChatId { get; set; }
    public int MessageThreadId { get; set; }
    public string? Name { get; set; }
    public int? LastNameMessageId { get; set; }
    public bool IsNameManuallyConfirmed { get; set; }
    public const string UnknownName = "Название темы не определено";
    public bool IsClosed { get; set; }
    public bool IsDeleted { get; set; }
    public int? LastLifecycleMessageId { get; set; }
    public DateTimeOffset LastSeenAt { get; set; }
}
