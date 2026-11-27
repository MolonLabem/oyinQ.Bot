namespace oyinQ.Bot.Common.Options;

internal sealed class TelegramWebhookAlertOptions
{
    public const string SectionName = "Telegram:WebhookAlerts";

    public string? ChatId { get; init; }
}
