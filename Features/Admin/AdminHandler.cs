using oyinQ.Bot.Integrations.Telegram;
using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.ReplyMarkups;

namespace oyinQ.Bot.Features.Admin;

public sealed class AdminHandler(
    ITelegramBotClient botClient,
    IAdminAuthorizationService authorization,
    MiniAppLinkBuilder links)
{
    public async Task HandleCommandAsync(Message message, long telegramUserId,
        CancellationToken cancellationToken)
    {
        if (!await authorization.CanOpenAdminPanelAsync(telegramUserId, cancellationToken))
        {
            await botClient.SendMessage(message.Chat.Id,
                "Чтобы подключить группу, добавьте в неё бота и отправьте в группе /oiynq. Затем откройте /admin как владелец или администратор этой группы.",
                cancellationToken: cancellationToken);
            return;
        }

        var url = links.Admin();
        await botClient.SendMessage(telegramUserId,
            "Откройте админ-панель кнопкой ниже.",
            replyMarkup: new InlineKeyboardMarkup([[
                InlineKeyboardButton.WithWebApp("Открыть администрирование", new WebAppInfo { Url = url })
            ]]), cancellationToken: cancellationToken);
    }
}
