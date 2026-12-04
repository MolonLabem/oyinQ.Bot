using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using oyinQ.Bot.Common.Options;
using oyinQ.Bot.Data;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Communities;
using oyinQ.Bot.Features.Notifications;
using Telegram.Bot;
using Telegram.Bot.Exceptions;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;

namespace oyinQ.Bot.Integrations.Telegram;

public interface ITelegramGroupMessageSender
{
    Task<Func<CancellationToken, Task<Message>>> PrepareRecruitmentAsync(string communityKey, string text,
        ReplyMarkup replyMarkup, int? topicOverride, CancellationToken ct) =>
        topicOverride is null ? PrepareMessageAsync(communityKey, text, ParseMode.Html, replyMarkup, ct)
            : throw new NotSupportedException("A recruitment topic requires destination resolution.");
    Task<Func<CancellationToken, Task<Message>>> PreparePhotoAsync(string communityKey, InputFile photo, string caption, ParseMode parseMode,
        ReplyMarkup? replyMarkup, CancellationToken cancellationToken) =>
        Task.FromResult<Func<CancellationToken, Task<Message>>>(ct => SendPhotoAsync(communityKey, photo, caption, parseMode, replyMarkup, ct));
    Task<Func<CancellationToken, Task<Message>>> PrepareMessageAsync(string communityKey, string text, ParseMode parseMode,
        ReplyMarkup? replyMarkup, CancellationToken cancellationToken) =>
        Task.FromResult<Func<CancellationToken, Task<Message>>>(ct => SendMessageAsync(communityKey, text, parseMode, replyMarkup, ct));
    Task<Message> SendMessageAsync(string communityKey, string text, ParseMode parseMode,
        ReplyMarkup? replyMarkup, CancellationToken cancellationToken);
    Task<Message> SendPhotoAsync(string communityKey, InputFile photo, string caption, ParseMode parseMode,
        ReplyMarkup? replyMarkup, CancellationToken cancellationToken);
}

internal sealed class TelegramGroupDestinationException(string message, Exception? inner = null)
    : InvalidOperationException(message, inner);

internal sealed class TelegramGroupDestinationCanceledException(OperationCanceledException inner, CancellationToken cancellationToken)
    : OperationCanceledException(inner.Message, inner, cancellationToken);

public sealed class TelegramGroupMessageSender(
    AppDbContext dbContext,
    ITelegramBotClient botClient,
    IOptions<AdministrationOptions> administrationOptions,
    NotificationService notifications,
    TimeProvider timeProvider,
    ILogger<TelegramGroupMessageSender> logger) : ITelegramGroupMessageSender
{
    public async Task<Func<CancellationToken, Task<Message>>> PreparePhotoAsync(string communityKey, InputFile photo, string caption,
        ParseMode parseMode, ReplyMarkup? replyMarkup, CancellationToken cancellationToken)
    {
        await ResolveAsync(communityKey, cancellationToken);
        return ct => SendWithFallbackAsync(communityKey,
            (target, token) => botClient.SendPhoto(target.ChatId, photo, caption: caption, parseMode: parseMode, replyMarkup: replyMarkup,
                messageThreadId: target.MessageThreadId, cancellationToken: token), ct);
    }
    public async Task<Func<CancellationToken, Task<Message>>> PrepareMessageAsync(string communityKey, string text,
        ParseMode parseMode, ReplyMarkup? replyMarkup, CancellationToken cancellationToken)
    {
        return await PrepareTextAsync(communityKey, text, parseMode, replyMarkup, null, cancellationToken);
    }
    public Task<Func<CancellationToken, Task<Message>>> PrepareRecruitmentAsync(string communityKey, string text,
        ReplyMarkup replyMarkup, int? topicOverride, CancellationToken ct) =>
        PrepareTextAsync(communityKey, text, ParseMode.Html, replyMarkup, topicOverride, ct);

    private async Task<Func<CancellationToken, Task<Message>>> PrepareTextAsync(string key, string text,
        ParseMode parseMode, ReplyMarkup? markup, int? topicOverride, CancellationToken ct)
    {
        await ResolveAsync(key, ct, topicOverride);
        return token => SendWithFallbackAsync(key, (destination, sendToken) =>
            botClient.SendMessage(destination.ChatId, text, parseMode: parseMode, replyMarkup: markup,
                messageThreadId: destination.MessageThreadId, cancellationToken: sendToken), token, topicOverride);
    }
    public Task<Message> SendMessageAsync(string communityKey, string text, ParseMode parseMode,
        ReplyMarkup? replyMarkup, CancellationToken cancellationToken) => SendWithFallbackAsync(
        communityKey,
        (destination, token) => botClient.SendMessage(destination.ChatId, text, parseMode: parseMode,
            replyMarkup: replyMarkup, messageThreadId: destination.MessageThreadId,
            cancellationToken: token),
        cancellationToken);

    public Task<Message> SendPhotoAsync(string communityKey, InputFile photo, string caption, ParseMode parseMode,
        ReplyMarkup? replyMarkup, CancellationToken cancellationToken) => SendWithFallbackAsync(
        communityKey,
        (destination, token) => botClient.SendPhoto(destination.ChatId, photo, caption: caption,
            parseMode: parseMode, replyMarkup: replyMarkup, messageThreadId: destination.MessageThreadId,
            cancellationToken: token),
        cancellationToken);

    private async Task<Message> SendWithFallbackAsync(string communityKey,
        Func<TelegramChatDestination, CancellationToken, Task<Message>> send,
        CancellationToken cancellationToken, int? topicOverride = null)
    {
        TelegramChatDestination? attempted = null;
        try
        {
            return await SendWithBindingLockAsync(communityKey, (target, ct) =>
            {
                attempted = target;
                return send(target, ct);
            }, cancellationToken, topicOverride);
        }
        catch (ApiRequestException exception) when (attempted is { MessageThreadId: { } threadId } destination
                                                    && IsUnavailableThread(exception))
        {
            bool canRetryInGeneral;
            try
            {
                canRetryInGeneral = await InvalidateAsync(communityKey, destination, threadId, exception, cancellationToken);
            }
            catch (OperationCanceledException error) when (cancellationToken.IsCancellationRequested)
            {
                throw new TelegramGroupDestinationCanceledException(error, cancellationToken);
            }
            catch (Exception saveError)
            {
                // The Bot API definitively rejected the send even if saving the unavailable state failed.
                logger.LogWarning(saveError, "Could not record unavailable topic for {CommunityKey}.", communityKey);
                canRetryInGeneral = false;
            }
            if (!canRetryInGeneral) throw;
            return await SendWithBindingLockAsync(communityKey, (fallback, ct) =>
                fallback.IsTopicBound || fallback.ChatId != destination.ChatId
                    ? Task.FromException<Message>(exception)
                    : send(fallback, ct), cancellationToken, topicOverride: 0);
        }
    }

    private async Task<Message> SendWithBindingLockAsync(string key,
        Func<TelegramChatDestination, CancellationToken, Task<Message>> send, CancellationToken ct, int? topicOverride)
    {
        var target = await ResolveAsync(key, ct, topicOverride);
        if (!dbContext.Database.IsNpgsql()) return await send(target, ct);
        // A rebinding must wait until any send using the old destination has crossed the Bot API boundary.
        await using var transaction = await dbContext.Database.BeginTransactionAsync(ct);
        await dbContext.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock_shared({target.ChatId})", ct);
        var current = await ResolveAsync(key, ct, topicOverride);
        if (current.ChatId != target.ChatId)
            throw new TelegramGroupDestinationException("Telegram-группа изменилась. Повторите публикацию.");
        var message = await send(current, ct);
        await transaction.CommitAsync(ct);
        return message;
    }

    private async Task<TelegramChatDestination> ResolveAsync(string communityKey,
        CancellationToken cancellationToken, int? topicOverride = null)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var community = await (
                from binding in dbContext.OyinQCommunities.AsNoTracking()
                where binding.Key == communityKey && binding.DeletedAt == null
                    && binding.TopicReleasedAt == null && binding.IsActive
                join topic in dbContext.TelegramForumTopics.AsNoTracking()
                    on new { binding.TelegramChatId, ThreadId = binding.ManagedMessageThreadId }
                    equals new { topic.TelegramChatId, ThreadId = (int?)topic.MessageThreadId } into topics
                from topic in topics.DefaultIfEmpty()
                select new
                {
                    binding.TelegramChatId, binding.ManagedMessageThreadId, binding.PostingMessageThreadId,
                    BotRemoved = dbContext.RemovedTelegramChats.Any(chat => chat.TelegramChatId == binding.TelegramChatId),
                    IsForum = dbContext.KnownTelegramChats.Any(chat => chat.TelegramChatId == binding.TelegramChatId && chat.IsForum),
                    BoundTopicUnavailable = topic != null && (topic.IsClosed || topic.IsDeleted),
                    TopicLifecycleMessageId = topic != null ? (int?)topic.LastLifecycleMessageId : null
                })
                .SingleOrDefaultAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (community is null)
                throw new TelegramGroupDestinationException("Сообщество для публикации недоступно.");
            if (community.BotRemoved)
                throw new TelegramGroupDestinationException("Бот удалён из Telegram-группы. Добавьте его обратно, чтобы публиковать объявления.");
            if (community.ManagedMessageThreadId is { } boundTopic)
            {
                if (!community.IsForum)
                    throw new TelegramGroupDestinationException("Темы в Telegram-группе недоступны. Проверьте настройки группы.");
                if (community.BoundTopicUnavailable)
                    throw new TelegramGroupDestinationException("Тема для публикаций в Telegram закрыта или удалена.");
                return new(community.TelegramChatId, boundTopic, true, community.TopicLifecycleMessageId ?? 0);
            }
            var legacyThread = topicOverride ?? community.PostingMessageThreadId;
            return new(community.TelegramChatId, community.IsForum && legacyThread > 0 ? legacyThread : null, false);
        }
        catch (OperationCanceledException error) when (cancellationToken.IsCancellationRequested)
        {
            throw new TelegramGroupDestinationCanceledException(error, cancellationToken);
        }
        catch (Exception error) when (error is not TelegramGroupDestinationException)
        {
            // Resolve runs before a new Bot API send, including after a definitively rejected legacy-topic send.
            throw new TelegramGroupDestinationException("Не удалось определить, куда отправить публикацию.", error);
        }
    }

    private async Task<bool> InvalidateAsync(string communityKey, TelegramChatDestination destination, int threadId,
        ApiRequestException exception, CancellationToken cancellationToken)
    {
        logger.LogWarning(exception, "Configured Telegram topic {MessageThreadId} for {CommunityKey}/{TelegramChatId} is unavailable.",
            threadId, communityKey, destination.ChatId);
        await using var transaction = dbContext.Database.IsRelational()
            ? await dbContext.Database.BeginTransactionAsync(cancellationToken) : null;
        await CommunityTopicBinding.LockChatAsync(dbContext, destination.ChatId, cancellationToken);
        var current = await CommunityMutationLock.AcquireAsync(dbContext, communityKey, cancellationToken);
        if (current.TelegramChatId != destination.ChatId || current.DeletedAt != null || current.TopicReleasedAt != null) return false;
        var canRetryInGeneral = !destination.IsTopicBound && current.ManagedMessageThreadId is null;
        var isBoundTopic = current.ManagedMessageThreadId == threadId;
        if (!isBoundTopic && current.PostingMessageThreadId != threadId && current.RecruitmentTopicOverride != threadId)
            return canRetryInGeneral;
        var topic = dbContext.TelegramForumTopics.Local.SingleOrDefault(x =>
            x.TelegramChatId == destination.ChatId && x.MessageThreadId == threadId);
        if (topic is null)
            topic = await dbContext.TelegramForumTopics.SingleOrDefaultAsync(x =>
                x.TelegramChatId == destination.ChatId && x.MessageThreadId == threadId, cancellationToken);
        else
        {
            var entry = dbContext.Entry(topic);
            await entry.ReloadAsync(cancellationToken);
            if (entry.State == EntityState.Detached) topic = null;
        }
        var closed = IsClosedThread(exception);
        if (isBoundTopic && closed && (topic?.LastLifecycleMessageId ?? 0) > destination.TopicLifecycleMessageId)
            return false;
        var community = await dbContext.OyinQCommunities.SingleAsync(x => x.Key == communityKey, cancellationToken);
        dbContext.Entry(community).OriginalValues.SetValues(current);
        dbContext.Entry(community).CurrentValues.SetValues(current);
        var now = timeProvider.GetUtcNow();
        var notify = !isBoundTopic || community.PostingTopicInvalidatedAt is null;
        if (isBoundTopic)
            community.PostingTopicInvalidatedAt ??= now;
        else if (community.PostingMessageThreadId == threadId)
        {
            community.PostingMessageThreadId = null;
            community.PostingTopicInvalidatedAt = now;
        }
        if (community.ManagedMessageThreadId is not null) community.RecruitmentTopicOverride = null;
        else if (community.RecruitmentTopicOverride == threadId) community.RecruitmentTopicOverride = 0;
        community.UpdatedAt = now;
        if (topic is not null)
        {
            if (closed) topic.IsClosed = true;
            else topic.IsDeleted = true;
            topic.LastSeenAt = timeProvider.GetUtcNow();
        }
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
        if (notify) await NotifyAdministratorsAsync(community, now, cancellationToken);
        return canRetryInGeneral;
    }

    private async Task NotifyAdministratorsAsync(Data.Entities.OyinQCommunity community, DateTimeOffset invalidatedAt,
        CancellationToken cancellationToken)
    {
        var approved = await dbContext.ChatAdminPermissions.AsNoTracking()
            .Where(x => x.CommunityKey == community.Key && x.RevokedAt == null)
            .Select(x => x.TelegramUserId).ToArrayAsync(cancellationToken);
        var recipients = approved.Concat(administrationOptions.Value.SuperAdminTelegramUserIds).Distinct();
        var recovery = community.ManagedMessageThreadId is not null
            ? "Откройте тему в Telegram или назначьте другую в настройках сообщества."
            : "Выберите тему в настройках сообщества.";
        foreach (var telegramUserId in recipients)
        {
            try
            {
                await notifications.EnqueueAsync(new(telegramUserId, NotificationKind.PostingTopicUnavailable,
                    $"{community.Key}:{invalidatedAt.UtcTicks}",
                    $"Тема для публикаций недоступна\n{community.Name}\n\n{recovery}",
                    community.Key), cancellationToken);
            }
            catch (Exception notifyException) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogDebug(notifyException,
                    "Could not notify Telegram administrator {TelegramUserId} about invalid topic for {CommunityKey}.",
                    telegramUserId, community.Key);
            }
        }
    }

    internal static bool IsDefinitiveSendFailure(Exception error) => error is TelegramGroupDestinationException
        or TelegramGroupDestinationCanceledException or ApiRequestException { ErrorCode: >= 400 and < 500 };

    public static bool IsUnavailableThread(ApiRequestException exception)
    {
        if (exception.ErrorCode != 400) return false;
        var message = exception.Message.ToLowerInvariant();
        return message.Contains("message thread not found", StringComparison.Ordinal)
               || message.Contains("topic was deleted", StringComparison.Ordinal)
               || message.Contains("topic_closed", StringComparison.Ordinal)
               || message.Contains("topic is closed", StringComparison.Ordinal)
               || message.Contains("message thread is closed", StringComparison.Ordinal);
    }

    private static bool IsClosedThread(ApiRequestException exception) =>
        exception.Message.Contains("closed", StringComparison.OrdinalIgnoreCase);

    private sealed record TelegramChatDestination(long ChatId, int? MessageThreadId, bool IsTopicBound, int TopicLifecycleMessageId = 0);
}
