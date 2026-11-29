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
                "Добавьте бота в группу и нажмите «Подключить группу» в его сообщении. Это может сделать владелец или администратор группы.",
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
