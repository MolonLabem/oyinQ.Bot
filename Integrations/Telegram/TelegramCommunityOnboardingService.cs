using Telegram.Bot;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;

namespace oyinQ.Bot.Integrations.Telegram;

public sealed record TelegramCommunityOnboardingResult(bool Sent, string? Warning);

public interface ITelegramCommunityOnboardingService
{
    Task<TelegramCommunityOnboardingResult> SendAsync(long telegramChatId, int? messageThreadId,
        string communityKey, CancellationToken cancellationToken);
}

public sealed class TelegramCommunityOnboardingService(
    ITelegramBotClient botClient,
    ITelegramGroupMessageSender groups,
    ILogger<TelegramCommunityOnboardingService> logger) : ITelegramCommunityOnboardingService
{
    public async Task<TelegramCommunityOnboardingResult> SendAsync(long telegramChatId, int? messageThreadId,
        string communityKey, CancellationToken cancellationToken)
    {
        if (messageThreadId is <= 1) throw new ArgumentOutOfRangeException(nameof(messageThreadId));
        var result = await TelegramCommunityOnboardingDelivery.TrySendAsync(
            async token =>
            {
                var bot = await botClient.GetMe(token);
                var url = TelegramBotDeepLinks.BuildMainMiniApp(bot.Username!, MiniAppStartParameter.ForCommunity(communityKey));
                var entry = new InlineKeyboardMarkup(InlineKeyboardButton.WithUrl("Открыть OiynQ", url));
                await groups.SendMessageAsync(communityKey, TelegramEntryText.CommunityOnboarding,
                    ParseMode.None, entry, token);
            }, cancellationToken,
            exception => logger.LogWarning(exception,
                "Community was created, but Telegram onboarding could not be sent to chat {TelegramChatId}.",
                telegramChatId));
        if (result.Sent)
        {
            logger.LogInformation("Telegram onboarding sent to newly managed chat {TelegramChatId}.",
                telegramChatId);
            return result;
        }
        return messageThreadId is null ? result : result with
        {
            Warning = "Сообщество создано. Откройте его тему в Telegram, проверьте права бота и отправьте команду /oiynq в этой теме."
        };
    }
}

public static class TelegramCommunityOnboardingDelivery
{
    public static async Task<TelegramCommunityOnboardingResult> TrySendAsync(
        Func<CancellationToken, Task> send, CancellationToken cancellationToken,
        Action<Exception>? onFailure = null)
    {
        try
        {
            await send(cancellationToken);
            return new(true, null);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            onFailure?.Invoke(exception);
            return new(false,
                "Сообщество создано, но Telegram не принял приветственное сообщение. Проверьте права бота в группе и отправьте участникам команду /oiynq.");
        }
    }
}
