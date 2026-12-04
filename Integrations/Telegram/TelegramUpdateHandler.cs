using Microsoft.EntityFrameworkCore;
using oyinQ.Bot.Common.Options;
using oyinQ.Bot.Data;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Admin;
using oyinQ.Bot.Features.Communities;
using oyinQ.Bot.Features.Collections;
using oyinQ.Bot.Features.Gatherings;
using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;

namespace oyinQ.Bot.Integrations.Telegram;

public sealed class TelegramUpdateHandler(
    AppDbContext dbContext,
    ITelegramBotClient botClient,
    AdminHandler adminHandler,
    CommunityContextResolver communityContextResolver,
    ManagedCommunityService managedCommunities,
    IAdminAuthorizationService adminAuthorization,
    PostingTopicService postingTopics,
    ITelegramGroupMessageSender groupMessageSender,
    TelegramPeerSelectionService peerSelectionService,
    CampBggImportCoordinator campImports,
    MiniAppLinkBuilder links,
    ILogger<TelegramUpdateHandler> logger,
    WishTimeProposalService proposals, GatheringTelegramSignup signup)
{
    public async Task HandleAsync(Update update, CancellationToken cancellationToken)
    {
        if (!await TrackKnownChatAsync(update, cancellationToken)) return;
        if (update.MyChatMember is { } membership)
        {
            if (membership.Chat.Type is ChatType.Group or ChatType.Supergroup
                && !IsPresent(membership.OldChatMember) && IsPresent(membership.NewChatMember))
                await SendGroupEntryPointAsync(membership.Chat.Id, membership.From.Id, cancellationToken, membership.Date);
            return;
        }
        if (update.Message is { } observedMessage)
            await postingTopics.ObserveAsync(observedMessage, cancellationToken);
        var departure = update switch
        {
            { ChatMember: { } member } when member.NewChatMember.Status is ChatMemberStatus.Left or ChatMemberStatus.Kicked
                || member.NewChatMember is ChatMemberRestricted { IsMember: false } => (member.Chat.Id, member.NewChatMember.User.Id),
            { Message: { LeftChatMember: { } formerMember } serviceMessage } => (serviceMessage.Chat.Id, formerMember.Id),
            _ => ((long ChatId, long UserId)?)null
        };
        if (departure is { } departed)
        {
            await new ClubCollectionService(dbContext).MemberDepartedAsync(departed.ChatId, departed.UserId,
                DateTimeOffset.UtcNow, cancellationToken);
            return;
        }
        if (update.Message is { MigrateToChatId: { } migrateTo } toMessage)
        {
            await HandleChatMigrationAsync(toMessage.Chat.Id, migrateTo, cancellationToken);
            return;
        }
        if (update.Message is { MigrateFromChatId: { } migrateFrom } fromMessage)
        {
            await HandleChatMigrationAsync(migrateFrom, fromMessage.Chat.Id, cancellationToken);
            return;
        }
        var callback = update.CallbackQuery;
        var user = callback?.From ?? update.Message?.From;
        if (user is null) return;
        var command = await TelegramUpdateRouting.GetCommandAsync(update.Message?.Text, botClient, cancellationToken);
        if (command is null && update.Message?.Text?.StartsWith('/') == true) return;
        await using var profileOperation = await ParticipantOperationLock.AcquireAsync(dbContext, user.Id, cancellationToken);
        if (callback is not null && GatheringTelegramSignup.TryParse(callback.Data, out var gatheringId))
        {
            await signup.HandleAsync(callback, gatheringId, BuildDisplayName(user), cancellationToken);
            return;
        }
        if (callback is not null && WishTimeTelegramMessage.Parse(callback.Data, out var proposalId, out var slot, out var acceptsEnrollment))
        {
            await VoteAsync(callback, proposalId, slot, acceptsEnrollment, cancellationToken);
            return;
        }
        if (update.Message is { Chat.Type: ChatType.Private }
            && (command == "/deleteprofile" || await dbContext.DeletedProfiles.AnyAsync(x => x.TelegramUserId == user.Id, cancellationToken)))
        {
            if (command == "/privacy") await SendPrivacyAsync(user.Id, cancellationToken);
            else if (command is "/start" or "/menu" or "/help" or "/admin" or "/deleteprofile")
                await botClient.SendMessage(user.Id,
                    command == "/deleteprofile" ? "Удаление профиля доступно в настройках OiynQ. Перед удалением приложение попросит подтверждение."
                        : "Ваш профиль удалён. Создать новый можно в OiynQ; прежние данные не восстановятся.",
                    replyMarkup: new InlineKeyboardMarkup(InlineKeyboardButton.WithWebApp("Открыть настройки профиля",
                        new WebAppInfo { Url = links.ProfileSettings() })), cancellationToken: cancellationToken);
            return;
        }
        var participant = update.Message is { Chat.Type: ChatType.Private }
            ? await new ParticipantIdentityService(dbContext, TimeProvider.System).GetOrCreateAsync(
                user.Id, user.Username, BuildDisplayName(user), null, cancellationToken, privateMessageReceived: true)
            : await dbContext.Participants.SingleOrDefaultAsync(value => value.TelegramUserId == user.Id, cancellationToken);

        if (callback is not null && CampImportCallbackData.TryParse(callback.Data, out var importId,
                out var resolution))
        {
            try
            {
                await campImports.ResolveBaseDuplicatesFromTelegramAsync(importId, user.Id, resolution,
                    cancellationToken);
                await botClient.AnswerCallbackQuery(callback.Id,
                    resolution == CampImportOverrideResolution.AddPersonalCopies
                        ? "Личные копии добавлены." : "Оставлено без изменений.",
                    cancellationToken: cancellationToken);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(exception, "Camp import callback {ImportId} failed for {TelegramUserId}.",
                    importId, user.Id);
                await botClient.AnswerCallbackQuery(callback.Id, exception.Message, showAlert: true,
                    cancellationToken: cancellationToken);
            }
            return;
        }

        var message = update.Message;
        if (message is { Chat.Type: not ChatType.Private })
        {
            if (TelegramUpdateRouting.IsPostingTopicSelectionRequest(message.Text, command))
            {
                await SelectPostingTopicAsync(message, user.Id, TelegramUpdateRouting.PostingTopicLabel(message.Text), cancellationToken);
            }
            else if (TelegramUpdateRouting.IsGroupEntryRequest(message.Text, command))
            {
                await SendGroupEntryPointAsync(message.Chat.Id, user.Id, cancellationToken,
                    incomingThreadId: message.Chat.IsForum ? message.MessageThreadId : null);
            }
            return;
        }

        if (callback?.Message is { Chat.Type: not ChatType.Private })
        {
            await botClient.AnswerCallbackQuery(callback.Id, "Откройте OiynQ через кнопку объявления.", showAlert: true, cancellationToken: cancellationToken);
            return;
        }

        if (message is { Chat.Type: ChatType.Private, UsersShared: { } usersShared })
        {
            if (await peerSelectionService.CompleteUsersAsync(
                    usersShared.RequestId, user.Id, usersShared.Users, cancellationToken))
            {
                await botClient.SendMessage(user.Id, "Выбор получен. Вернитесь в OiynQ.",
                    replyMarkup: new ReplyKeyboardRemove(), cancellationToken: cancellationToken);
            }
            return;
        }

        if (message is { Chat.Type: ChatType.Private, ChatShared: { } chatShared })
        {
            if (await peerSelectionService.CompleteChatAsync(
                    chatShared.RequestId, user.Id, chatShared, cancellationToken))
            {
                await botClient.SendMessage(user.Id, "Группа выбрана. Вернитесь в OiynQ.",
                    replyMarkup: new ReplyKeyboardRemove(), cancellationToken: cancellationToken);
            }
            return;
        }

        if (message is { Chat.Type: ChatType.Private } privateMessage && command == "/admin")
        {
            await adminHandler.HandleCommandAsync(privateMessage, user.Id, cancellationToken);
            return;
        }


        if (message is { Chat.Type: ChatType.Private } && command == "/privacy")
        {
            await SendPrivacyAsync(user.Id, cancellationToken);
            return;
        }

        if (callback is not null)
        {
            await botClient.AnswerCallbackQuery(callback.Id, "Откройте OiynQ, чтобы продолжить.", cancellationToken: cancellationToken);
        }

        if (participant is null)
        {
            await botClient.SendMessage(user.Id, "Откройте OiynQ командой /start.", cancellationToken: cancellationToken);
            return;
        }

        if (command is not ("/start" or "/menu" or "/help")) return;

        var startContext = command == "/start" ? MiniAppStartParameter.Parse(message?.Text) : null;
        var isAdministrator = await adminAuthorization.CanOpenAdminPanelAsync(user.Id, cancellationToken);
        await SendMiniAppEntryAsync(participant, user.Id, user.Id, startContext, isAdministrator,
            TelegramEntryText.ForPrivateCommand(command),
            cancellationToken);
    }

    private async Task VoteAsync(CallbackQuery callback, Guid id, int slot, bool acceptsEnrollment, CancellationToken ct)
    {
        var answer = "Это голосование недоступно.";
        var alert = true;
        try
        {
            var receipt = await dbContext.WishTimeProposals.AsNoTracking().Where(p => p.Id == id)
                .Select(p => new { p.CommunityKey, p.TelegramChatId, p.TelegramMessageId }).SingleOrDefaultAsync(ct);
            if (receipt is { TelegramChatId: long chatId, TelegramMessageId: int messageId }
                && TelegramPublicationMessage.Match(callback, chatId, messageId, botClient.BotId) is { } origin)
            {
                var community = await communityContextResolver.ResolveAuthorizedAsync(receipt.CommunityKey, callback.From.Id, ct);
                if (community?.Mode == BotMode.Club && community.TelegramChatId == chatId)
                {
                    var actor = await new ParticipantIdentityService(dbContext, TimeProvider.System).GetOrCreateAsync(
                        callback.From.Id, callback.From.Username, BuildDisplayName(callback.From), null, ct);
                    var view = await proposals.ToggleAsync(community, actor.Id, id, slot, callback.Id, ct, acceptsEnrollment, origin);
                    answer = view.Slots[slot].Voted ? "Время отмечено." : "Голос снят.";
                    alert = false;
                }
            }
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or KeyNotFoundException or UnauthorizedAccessException)
        {
            answer = e is ProfileDeletedException ? "Ваш профиль удалён." : "Этот вариант уже недоступен.";
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Could not record vote for proposal {Id} ({Type})", id, e.GetType().Name);
            answer = "Не удалось проверить голос. Откройте подробности.";
        }
        await botClient.AnswerCallbackQuery(callback.Id, answer, showAlert: alert, cancellationToken: ct);
    }

    private async Task HandleChatMigrationAsync(long oldChatId, long newChatId,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await managedCommunities.MigrateTelegramChatAsync(oldChatId, newChatId,
                cancellationToken);
            var now = DateTimeOffset.UtcNow;
            var oldKnown = await dbContext.KnownTelegramChats.SingleOrDefaultAsync(
                x => x.TelegramChatId == oldChatId, cancellationToken);
            if (oldKnown is not null)
            {
                oldKnown.IsBotPresent = false;
                oldKnown.UpdatedAt = now;
            }
            if (!await dbContext.KnownTelegramChats.AnyAsync(x => x.TelegramChatId == newChatId,
                    cancellationToken))
                dbContext.KnownTelegramChats.Add(new KnownTelegramChat
                {
                    TelegramChatId = newChatId, Title = oldKnown?.Title, Username = oldKnown?.Username,
                    TelegramPhotoFileId = oldKnown?.TelegramPhotoFileId,
                    TelegramPhotoUpdatedAt = oldKnown?.TelegramPhotoUpdatedAt,
                    IsBotPresent = true, IsForum = oldKnown?.IsForum == true, FirstSeenAt = now, UpdatedAt = now
                });
            await dbContext.SaveChangesAsync(cancellationToken);
            if (result.Updated)
                logger.LogInformation("Telegram chat migrated from {OldChatId} to {NewChatId} for {CommunityKey}.",
                    oldChatId, newChatId, result.CommunityKey);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(exception,
                "Telegram chat migration from {OldChatId} to {NewChatId} was rejected.", oldChatId, newChatId);
        }
    }

    private async Task<bool> TrackKnownChatAsync(Update update, CancellationToken cancellationToken)
    {
        var membership = update.MyChatMember;
        var chat = membership?.Chat ?? update.ChatMember?.Chat ?? update.Message?.Chat;
        if (chat is null || chat.Type is not ChatType.Group and not ChatType.Supergroup) return true;

        await using var transaction = membership is not null && dbContext.Database.IsNpgsql()
            ? await dbContext.Database.BeginTransactionAsync(cancellationToken) : null;
        if (transaction is not null)
            await CommunityTopicBinding.LockChatAsync(dbContext, chat.Id, cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var known = await dbContext.KnownTelegramChats.SingleOrDefaultAsync(
            x => x.TelegramChatId == chat.Id, cancellationToken);
        if (known is null && dbContext.Database.IsNpgsql())
        {
            // A group service message and my_chat_member may discover the same chat concurrently.
            await dbContext.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "KnownTelegramChats" ("TelegramChatId", "IsBotPresent", "IsForum", "FirstSeenAt", "UpdatedAt")
                VALUES ({chat.Id}, TRUE, {chat.IsForum}, {now}, {now}) ON CONFLICT ("TelegramChatId") DO NOTHING
                """, cancellationToken);
            known = await dbContext.KnownTelegramChats.SingleAsync(x => x.TelegramChatId == chat.Id, cancellationToken);
        }
        if (known is null)
        {
            known = new KnownTelegramChat { TelegramChatId = chat.Id, FirstSeenAt = now };
            dbContext.KnownTelegramChats.Add(known);
        }
        if (membership is not null)
        {
            var occurredAt = new DateTimeOffset(DateTime.SpecifyKind(membership.Date, DateTimeKind.Utc));
            // Use Telegram time first because update IDs can restart after a week of inactivity.
            if (occurredAt < known.BotMembershipChangedAt ||
                occurredAt == known.BotMembershipChangedAt && update.Id < known.BotMembershipUpdateId)
                return false;
            if (occurredAt == known.BotMembershipChangedAt && update.Id == known.BotMembershipUpdateId)
                return true; // Let an interrupted setup resume through its existing invitation reservation.
            known.BotMembershipChangedAt = occurredAt;
            known.BotMembershipUpdateId = update.Id;
            known.IsBotPresent = IsPresent(membership.NewChatMember);
            known.BotRemovedAt = known.IsBotPresent ? null : occurredAt;
        }
        else if (known.BotRemovedAt is not null)
        {
            return update.Message is { MigrateFromChatId: not null } or { MigrateToChatId: not null };
        }
        else
        {
            known.IsBotPresent = true;
        }
        known.Title = chat.Title;
        known.Username = chat.Username;
        known.IsForum = chat.IsForum;
        if (update.Message?.NewChatPhoto is { Length: > 0 } || update.Message?.DeleteChatPhoto == true)
            known.TelegramPhotoUpdatedAt = null;
        known.UpdatedAt = now;
        if (known.IsBotPresent && !known.IsForum)
        {
            var bindings = await dbContext.OyinQCommunities.Where(x => x.TelegramChatId == chat.Id && x.DeletedAt == null
                && (x.PostingMessageThreadId != null || x.RecruitmentTopicOverride != null
                    || x.ManagedMessageThreadId != null && x.PostingTopicInvalidatedAt == null)).ToArrayAsync(cancellationToken);
            foreach (var binding in bindings)
            {
                binding.PostingMessageThreadId = null;
                binding.RecruitmentTopicOverride = null;
                binding.PostingTopicInvalidatedAt = binding.ManagedMessageThreadId is null
                    ? null : binding.PostingTopicInvalidatedAt ?? now;
                binding.UpdatedAt = now;
            }
        }
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return true;
    }

    private async Task SelectPostingTopicAsync(Message message, long telegramUserId,
        string? label, CancellationToken cancellationToken)
    {
        var threadId = message.MessageThreadId;
        try
        {
            if (label is null) await postingTopics.SelectFromTelegramAsync(telegramUserId, message, cancellationToken);
            else await postingTopics.ConfirmNameFromTelegramAsync(telegramUserId, message, label, cancellationToken);
            await botClient.SendMessage(message.Chat.Id,
                label is null ? "Готово. Сообщения OiynQ будут публиковаться в этой теме."
                    : "Тема доступна в настройках OiynQ. Привязки сообществ сохранены.",
                messageThreadId: threadId, cancellationToken: cancellationToken);
        }
        catch (UnauthorizedAccessException)
        {
            await botClient.SendMessage(message.Chat.Id,
                "У вас нет доступа к настройкам OiynQ для этой группы.",
                messageThreadId: threadId, cancellationToken: cancellationToken);
        }
        catch (InvalidOperationException exception)
        {
            logger.LogWarning(exception,
                "Could not select posting topic in chat {TelegramChatId} for {TelegramUserId}.",
                message.Chat.Id, telegramUserId);
            await botClient.SendMessage(message.Chat.Id, exception.Message,
                messageThreadId: threadId, cancellationToken: cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(exception,
                "Could not select posting topic in chat {TelegramChatId} for {TelegramUserId}.",
                message.Chat.Id, telegramUserId);
            await botClient.SendMessage(message.Chat.Id,
                "Не удалось сохранить тему. Попробуйте ещё раз позже.",
                messageThreadId: threadId, cancellationToken: cancellationToken);
        }
    }

    private static bool IsPresent(ChatMember member) => member.Status is not (ChatMemberStatus.Left or ChatMemberStatus.Kicked)
        && member is not ChatMemberRestricted { IsMember: false };

    private async Task SendGroupEntryPointAsync(long groupChatId, long telegramUserId,
        CancellationToken cancellationToken, DateTimeOffset? addedAt = null, int? incomingThreadId = null)
    {
        var bindings = await CommunityTopicBinding.Reservations(dbContext, groupChatId)
            .Select(value => new { value.Key, value.Name, value.ManagedMessageThreadId, value.IsActive })
            .ToArrayAsync(cancellationToken);
        if (addedAt.HasValue && bindings.Length != 0) return;
        var community = bindings.Any(value => value.ManagedMessageThreadId is not null)
            ? incomingThreadId is { } threadId
                ? bindings.SingleOrDefault(value => value.ManagedMessageThreadId == threadId)
                : null
            : bindings.SingleOrDefault();
        var configured = bindings.Length != 0 || await dbContext.OyinQCommunities.AsNoTracking()
            .AnyAsync(x => x.TelegramChatId == groupChatId && x.DeletedAt == null, cancellationToken);
        if (addedAt.HasValue && configured) return;
        if (community is null && configured)
        {
            await botClient.SendMessage(groupChatId, "К этой теме не привязано сообщество OiynQ.",
                messageThreadId: incomingThreadId, cancellationToken: cancellationToken);
            return;
        }
        if (community is { IsActive: false })
        {
            await botClient.SendMessage(groupChatId, "Сообщество в этой теме сейчас закрыто.",
                messageThreadId: incomingThreadId, cancellationToken: cancellationToken);
            return;
        }
        var offerSetup = bindings.Length == 0 && (addedAt.HasValue
            || await adminAuthorization.CanInitializeChatAsync(telegramUserId, groupChatId, cancellationToken));
        string? runtimeUsername = null;
        try
        {
            var me = await botClient.GetMe(cancellationToken);
            runtimeUsername = me.Username;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogDebug(exception, "Could not build private bot deep link.");
        }

        var entry = TelegramGroupEntryPresentation.Build(community?.Key, community?.Name,
            offerSetup, runtimeUsername, groupChatId);
        var keyboard = entry.ButtonUrl is not null && entry.ButtonText is not null
            ? new InlineKeyboardMarkup([[
                InlineKeyboardButton.WithUrl(entry.ButtonText, entry.ButtonUrl)
            ]])
            : null;
        if (community is not null)
            await groupMessageSender.SendMessageAsync(community.Key, entry.Text, ParseMode.None, keyboard,
                cancellationToken);
        else
        {
            // Telegram can replay a membership update. Reserve its send before contacting Telegram.
            if (addedAt is { } joined && await dbContext.KnownTelegramChats.Where(x => x.TelegramChatId == groupChatId
                    && x.IsBotPresent && x.BotRemovedAt == null && (x.LastSetupInvitationAt == null || x.LastSetupInvitationAt < joined)
                    && !dbContext.OyinQCommunities.Any(c => c.TelegramChatId == groupChatId && c.DeletedAt == null))
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastSetupInvitationAt, joined), cancellationToken) == 0) return;
            await botClient.SendMessage(groupChatId, entry.Text, replyMarkup: keyboard,
                messageThreadId: incomingThreadId, cancellationToken: cancellationToken);
        }
    }

    private Task SendPrivacyAsync(long privateChatId, CancellationToken cancellationToken) =>
        botClient.SendMessage(privateChatId, TelegramEntryText.Privacy,
            replyMarkup: new InlineKeyboardMarkup([[
                InlineKeyboardButton.WithUrl("Открыть", links.Privacy())
            ]]), cancellationToken: cancellationToken);

    private async Task SendMiniAppEntryAsync(
        Participant participant,
        long privateChatId,
        long telegramUserId,
        MiniAppStartContext? startContext,
        bool isAdministrator,
        TelegramEntryMessage? entryMessage,
        CancellationToken cancellationToken)
    {
        await EnsurePrivateMenuButtonAsync(privateChatId, cancellationToken);
        IReadOnlyList<BotCommunity> communities;
        try
        {
            communities = startContext is not null
                ? (await communityContextResolver.ResolveAuthorizedAsync(startContext.CommunityKey, telegramUserId, cancellationToken) is { } community ? [community] : [])
                : await communityContextResolver.ResolveAuthorizedAsync(telegramUserId, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "Could not verify OiynQ community access for {TelegramUserId}.", telegramUserId);
            communities = [];
        }

        if (communities.Count == 0 && !isAdministrator && entryMessage is null && startContext is not null)
        {
            await botClient.SendMessage(privateChatId, "Не удалось подтвердить доступ к сообществу OiynQ. Откройте бота кнопкой из нужного группового чата.", replyMarkup: new ReplyKeyboardRemove(), cancellationToken: cancellationToken);
            return;
        }

        if (communities.Count == 1)
        {
            participant.ActiveCommunityKey = communities[0].Key;
            participant.UpdatedAt = DateTimeOffset.UtcNow;
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        var appUrl = startContext is not null && communities.Count != 0
            ? links.FromStartContext(startContext)
            : communities.Count == 1 ? links.Community(communities[0].Key) : links.App();
        var keyboard = new InlineKeyboardMarkup(InlineKeyboardButton.WithWebApp("Открыть OiynQ", new WebAppInfo { Url = appUrl }));
        var text = entryMessage?.Text ?? (startContext is not null && communities.Count == 1
            ? $"🎲 {communities[0].Name}\n\nОткройте OiynQ кнопкой ниже."
            : "Откройте OiynQ, чтобы выбрать сообщество и посмотреть сборы.");
        await botClient.SendMessage(privateChatId, text, parseMode: entryMessage?.ParseMode ?? ParseMode.None,
            replyMarkup: keyboard, cancellationToken: cancellationToken);
    }

    private async Task EnsurePrivateMenuButtonAsync(long privateChatId, CancellationToken cancellationToken)
    {
        try
        {
            await botClient.SetChatMenuButton(
                privateChatId,
                new MenuButtonWebApp
                {
                    Text = "Открыть OiynQ",
                    WebApp = new WebAppInfo { Url = links.App() }
                },
                cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "Could not configure Mini App menu button for {TelegramUserId}.",
                privateChatId);
        }
    }

    private static string BuildDisplayName(User user)
    {
        var name = string.Join(' ', new[] { user.FirstName, user.LastName }.Where(value => !string.IsNullOrWhiteSpace(value)));
        return string.IsNullOrWhiteSpace(name) ? user.Username ?? user.Id.ToString() : name;
    }
}
