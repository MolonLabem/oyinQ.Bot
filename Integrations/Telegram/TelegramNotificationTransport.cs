using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Notifications;
using Telegram.Bot;
using Telegram.Bot.Exceptions;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;

namespace oyinQ.Bot.Integrations.Telegram;

public sealed class TelegramNotificationTransport(ITelegramBotClient bot, MiniAppLinkBuilder links) : INotificationTransport
{
    public async Task<NotificationReceipt> SendAsync(Notification notification, Participant recipient, CancellationToken ct)
    {
        InlineKeyboardMarkup? keyboard = null;
        if (notification.BggId is { } game && notification.CommunityKey is { } campKeyForWish)
            keyboard = new([[InlineKeyboardButton.WithWebApp(notification.Kind == NotificationKind.CampBringRequested
                ? "Ответить на просьбу" : "Открыть игру", new WebAppInfo { Url = links.CollectionGame(campKeyForWish, game) + "&wishlist=1" })]]);
        if (notification.GatheringPublicId is { } id && notification.CommunityKey is { } key && notification.Kind != NotificationKind.GatheringFailed)
        {
            var action = notification.Kind switch
            {
                NotificationKind.WishTimeGathering => "Перейти к записи",
                NotificationKind.OrganizerReplacement or NotificationKind.OrganizerParticipantLeft or NotificationKind.GatheringFull => "Посмотреть состав",
                NotificationKind.PlayConfirmationReminder => "Отметить результат",
                _ => "Открыть сбор"
            };
            keyboard = new([[InlineKeyboardButton.WithWebApp(action, new WebAppInfo { Url = links.Gathering(key, id) })]]);
        }
        if (notification.Kind == NotificationKind.WishTimeThreshold && notification.CommunityKey is { } clubKey
            && notification.ProposalId is { } proposalId && notification.ProposalSlot is { } slot)
            keyboard = new([[InlineKeyboardButton.WithWebApp("Создать сбор", new WebAppInfo { Url = links.WishTime(clubKey, proposalId, slot) })]]);
        if (notification.ImportPublicId is { } importId)
            keyboard = new([[InlineKeyboardButton.WithWebApp("Открыть коллекцию", new WebAppInfo { Url = notification.CommunityKey is { } campKey ? links.CampImport(campKey, importId) : links.ProfileCollection(importId) })]]);
        if (notification.Kind == NotificationKind.PostingTopicUnavailable)
            keyboard = new([[InlineKeyboardButton.WithWebApp("Открыть администрирование", new WebAppInfo { Url = links.Admin() })]]);
        try
        {
            // Outbox text (including older rows and user input) stays literal. Telegram entity offsets use UTF-16.
            var headingLength = notification.Text.AsSpan().IndexOfAny('\r', '\n');
            MessageEntity[]? entities = headingLength > 0
                ? [new() { Type = MessageEntityType.Bold, Offset = 0, Length = headingLength }] : null;
            var message = await bot.SendMessage(recipient.TelegramUserId, notification.Text, entities: entities, replyMarkup: keyboard, cancellationToken: ct);
            return new(message.Id);
        }
        catch (ApiRequestException e) when (e.ErrorCode == 403 || (e.ErrorCode == 400 && e.Message.Contains("chat not found", StringComparison.OrdinalIgnoreCase)))
        { return new(null, "cannot_message_user", CannotMessage: true); }
        catch (ApiRequestException e)
        { return new(null, $"telegram_{e.ErrorCode}", Retryable: e.ErrorCode == 429, Uncertain: e.ErrorCode >= 500); }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
        { return new(null, "delivery_outcome_unknown", Uncertain: true); }
    }
}
