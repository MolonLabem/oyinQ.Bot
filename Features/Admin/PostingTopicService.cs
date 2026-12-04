using Microsoft.EntityFrameworkCore;
using oyinQ.Bot.Common.Options;
using oyinQ.Bot.Data;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Communities;
using oyinQ.Bot.Integrations.Telegram;
using Telegram.Bot;
using Telegram.Bot.Exceptions;
using Telegram.Bot.Types;

namespace oyinQ.Bot.Features.Admin;

public sealed record PostingTopicOption(int MessageThreadId, string Name, bool IsClosed,
    bool IsNameKnown = true, bool IsOccupied = false);
public sealed record ChatWideTopicSetup(string CommunityKey, string Name, bool CanAssign,
    int? PostingMessageThreadId, int? RecruitmentTopicOverride);
public sealed record GroupTopicSettings(bool IsForum, string? TimeZoneId,
    ChatWideTopicSetup? ChatWideBinding, IReadOnlyList<PostingTopicOption> KnownTopics, bool HasReservations, bool HasClub);

public sealed record PostingTopicSettings(
    bool IsForum,
    int? MessageThreadId,
    string? TopicName,
    bool NeedsSelection,
    IReadOnlyList<PostingTopicOption> KnownTopics,
    bool TopicScoped = false,
    bool CanUseChatWide = true,
    bool TopicReleased = false);

public sealed class PostingTopicService(
    AppDbContext dbContext,
    IAdminAuthorizationService authorization,
    ITelegramChatForumCapabilityResolver forumCapabilityResolver,
    TimeProvider timeProvider,
    ITelegramBotClient? bot = null)
{
    public async Task<PostingTopicSettings> GetAsync(long actorTelegramUserId, string communityKey,
        CancellationToken cancellationToken)
    {
        await EnsureAuthorizedAsync(actorTelegramUserId, communityKey, cancellationToken);
        var target = await TargetAsync(communityKey, cancellationToken);
        var siblingTopics = await CommunityTopicBinding.Reservations(dbContext, target.TelegramChatId)
            .Where(x => x.Key != communityKey)
            .Select(x => x.ManagedMessageThreadId).ToArrayAsync(cancellationToken);
        bool scoped = target.ManagedMessageThreadId.HasValue;
        bool canUseChatWide = siblingTopics.Length == 0;
        if (!await RefreshForumCapabilityAsync(target.TelegramChatId, cancellationToken))
        {
            var topicName = await dbContext.TelegramForumTopics.AsNoTracking()
                .Where(x => x.TelegramChatId == target.TelegramChatId && x.MessageThreadId == target.ManagedMessageThreadId)
                .Select(x => x.Name).SingleOrDefaultAsync(cancellationToken);
            return new(false, target.ManagedMessageThreadId, topicName, scoped, [], scoped, canUseChatWide, target.TopicReleasedAt != null);
        }

        var topics = await dbContext.TelegramForumTopics.AsNoTracking()
            .Where(x => x.TelegramChatId == target.TelegramChatId && !x.IsDeleted &&
                !siblingTopics.Contains(x.MessageThreadId))
            .OrderBy(x => x.IsClosed).ThenBy(x => x.Name).ThenBy(x => x.MessageThreadId)
            .Select(x => new PostingTopicOption(x.MessageThreadId,
                x.Name ?? TelegramForumTopic.UnknownName, x.IsClosed, x.Name != null))
            .ToArrayAsync(cancellationToken);
        var selected = topics.SingleOrDefault(x => x.MessageThreadId ==
            (target.ManagedMessageThreadId ?? target.PostingMessageThreadId));
        var needsSelection = scoped ? selected is null : target.PostingTopicInvalidatedAt is not null
            || target.PostingMessageThreadId is not null && selected is null;
        return new(true, target.ManagedMessageThreadId ?? selected?.MessageThreadId, selected?.Name,
            needsSelection, topics, scoped, canUseChatWide, target.TopicReleasedAt != null);
    }

    public async Task<GroupTopicSettings> GetGroupAsync(long actorId, long chatId, CancellationToken ct)
    {
        if (!await authorization.CanConfigureChatAsync(actorId, chatId, ct))
            throw new UnauthorizedAccessException("Нет доступа к настройке этой Telegram-группы.");
        var forum = await RefreshForumCapabilityAsync(chatId, ct);
        var reservations = CommunityTopicBinding.Reservations(dbContext, chatId);
        var bindings = await reservations.OrderBy(x => x.CreatedAt).ThenBy(x => x.Key)
            .Select(x => new { x.Key, x.Name, x.TimeZoneId, x.ManagedMessageThreadId,
                x.PostingMessageThreadId, x.RecruitmentTopicOverride }).ToArrayAsync(ct);
        var chatWide = bindings.SingleOrDefault(x => x.ManagedMessageThreadId is null);
        var setup = chatWide is null ? null : new ChatWideTopicSetup(chatWide.Key, chatWide.Name,
            await authorization.CanAdministerCommunityAsync(actorId, chatWide.Key, ct),
            chatWide.PostingMessageThreadId, chatWide.RecruitmentTopicOverride);
        var occupied = bindings.Select(x => x.ManagedMessageThreadId).ToArray();
        var topics = forum ? await dbContext.TelegramForumTopics.AsNoTracking().Where(x =>
                x.TelegramChatId == chatId && x.MessageThreadId > 1 && !x.IsDeleted)
            .OrderBy(x => x.IsClosed).ThenBy(x => x.Name).ThenBy(x => x.MessageThreadId)
            .Select(x => new PostingTopicOption(x.MessageThreadId, x.Name ?? TelegramForumTopic.UnknownName,
                x.IsClosed, x.Name != null, occupied.Contains(x.MessageThreadId))).ToArrayAsync(ct) : [];
        var timeZone = bindings.FirstOrDefault()?.TimeZoneId ?? await dbContext.OyinQCommunities.AsNoTracking()
            .Where(x => x.TelegramChatId == chatId && x.DeletedAt == null)
            .OrderByDescending(x => x.CreatedAt).Select(x => x.TimeZoneId).FirstOrDefaultAsync(ct);
        return new(forum, timeZone, setup, topics, bindings.Length != 0,
            await dbContext.OyinQCommunities.AsNoTracking().AnyAsync(x =>
                x.TelegramChatId == chatId && x.DeletedAt == null && x.Mode == BotMode.Club, ct));
    }

    public async Task<PostingTopicOption> CreateForumTopicAsync(long actorId, long chatId, string? requestedName, CancellationToken ct)
    {
        if (!await authorization.CanConfigureChatAsync(actorId, chatId, ct))
            throw new UnauthorizedAccessException("Нет доступа к настройке этой Telegram-группы.");
        if (!await RefreshForumCapabilityAsync(chatId, ct) || bot is null)
            throw new InvalidOperationException("Темы в этой Telegram-группе недоступны.");
        var name = requestedName?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 128 || name.Any(char.IsControl))
            throw new InvalidOperationException("Укажите название темы длиной от 1 до 128 символов.");

        // Telegram's Bot API has no idempotency key. Reserve the exact request before sending it.
        await using (var transaction = await dbContext.Database.BeginTransactionAsync(ct))
        {
            await CommunityTopicBinding.LockChatAsync(dbContext, chatId, ct);
            var matches = await dbContext.TelegramForumTopics.AsNoTracking().Where(x =>
                x.TelegramChatId == chatId && !x.IsDeleted && x.Name == name).Take(2).ToArrayAsync(ct);
            if (matches.Length > 1)
                throw new InvalidOperationException("В группе несколько тем с таким названием. Выберите нужную в списке.");
            if (matches.Length == 1)
            {
                var match = matches[0];
                return new(match.MessageThreadId, name, match.IsClosed, true);
            }
            if (await dbContext.TelegramForumTopicCreations.AnyAsync(x => x.TelegramChatId == chatId && x.RequestedName == name, ct))
                throw new InvalidOperationException("Создание этой темы уже запрошено. Проверьте Telegram и обновите список тем.");
            dbContext.TelegramForumTopicCreations.Add(new()
            {
                TelegramChatId = chatId, RequestedName = name, RequestedAt = timeProvider.GetUtcNow()
            });
            await dbContext.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }

        ForumTopic result;
        try { result = await bot.CreateForumTopic(chatId, name, cancellationToken: ct); }
        catch (ApiRequestException exception) when (exception.ErrorCode is 400 or 403 or 429)
        {
            await dbContext.TelegramForumTopicCreations.Where(x => x.TelegramChatId == chatId && x.RequestedName == name)
                .ExecuteDeleteAsync(CancellationToken.None);
            throw new InvalidOperationException(exception.ErrorCode == 429
                ? "Telegram временно ограничил создание тем. Попробуйте позже."
                : "Telegram отклонил создание темы. Проверьте, что бот может управлять темами группы.");
        }
        catch (Exception exception) when (!ct.IsCancellationRequested)
        {
            throw new InvalidOperationException("Telegram не подтвердил создание темы. Проверьте группу и обновите список.", exception);
        }

        // Use the creation message identity so a later rename delivered first wins.
        await ObserveAsync(new Message
        {
            Chat = new Chat { Id = chatId, IsForum = true }, Id = result.MessageThreadId,
            MessageThreadId = result.MessageThreadId, ForumTopicCreated = new() { Name = result.Name }
        }, CancellationToken.None);
        return new(result.MessageThreadId, result.Name, false, true);
    }

    public async Task ReleaseArchivedTopicAsync(long actorId, string communityKey, CancellationToken ct)
    {
        await EnsureAuthorizedAsync(actorId, communityKey, ct);
        var binding = await TargetAsync(communityKey, ct);
        await using var transaction = dbContext.Database.IsNpgsql()
            ? await dbContext.Database.BeginTransactionAsync(ct) : null;
        await CommunityTopicBinding.LockChatAsync(dbContext, binding.TelegramChatId, ct);
        var current = await CommunityMutationLock.AcquireAsync(dbContext, communityKey, ct);
        if (current.TelegramChatId != binding.TelegramChatId || current.DeletedAt is not null
            || current.IsActive || !await dbContext.Camps.AnyAsync(x => x.BotChatKey == communityKey
                && (x.Status == CampStatus.Closed || x.Status == CampStatus.Cancelled), ct))
            throw new InvalidOperationException("Освободить привязку можно у закрытого или отменённого кэмпа.");
        if (current.TopicReleasedAt is null)
        {
            var target = await dbContext.OyinQCommunities.SingleAsync(x => x.Key == communityKey, ct);
            target.TopicReleasedAt = target.UpdatedAt = timeProvider.GetUtcNow();
            await dbContext.SaveChangesAsync(ct);
        }
        if (transaction is not null) await transaction.CommitAsync(ct);
    }

    public async Task SetAsync(long actorTelegramUserId, string communityKey, int? messageThreadId,
        CancellationToken cancellationToken, bool? topicScoped = null)
    {
        await EnsureAuthorizedAsync(actorTelegramUserId, communityKey, cancellationToken);
        var binding = await TargetAsync(communityKey, cancellationToken);
        var isForum = await RefreshForumCapabilityAsync(binding.TelegramChatId, cancellationToken);
        if (!isForum) throw new InvalidOperationException("В этом чате темы не используются.");
        await using var transaction = dbContext.Database.IsNpgsql()
            ? await dbContext.Database.BeginTransactionAsync(cancellationToken) : null;
        await CommunityTopicBinding.LockChatAsync(dbContext, binding.TelegramChatId, cancellationToken);
        var current = await CommunityMutationLock.AcquireAsync(dbContext, communityKey, cancellationToken);
        if (current.TopicReleasedAt is not null)
            throw new InvalidOperationException("Привязка архивного кэмпа освобождена.");
        if (!authorization.IsSuperAdmin(actorTelegramUserId)
            && !await authorization.CanAdministerCommunityAsync(actorTelegramUserId, communityKey, cancellationToken))
            throw new UnauthorizedAccessException("Нет доступа к настройкам этого сообщества.");
        var target = await dbContext.OyinQCommunities.SingleAsync(x => x.Key == communityKey && x.DeletedAt == null,
            cancellationToken);
        if (target.TelegramChatId != binding.TelegramChatId)
            throw new InvalidOperationException("Telegram-группа изменилась. Откройте настройки повторно.");
        dbContext.Entry(target).OriginalValues.SetValues(current);
        dbContext.Entry(target).CurrentValues.SetValues(current);
        bool scoped = topicScoped ?? target.ManagedMessageThreadId.HasValue;
        if (scoped && messageThreadId is null)
            throw new InvalidOperationException("Выберите тему для сообщества.");
        await CommunityTopicBinding.ValidateAsync(dbContext, target.TelegramChatId,
            scoped ? messageThreadId : null, communityKey, cancellationToken);
        if (!scoped && messageThreadId is { } threadId)
        {
            var valid = await dbContext.TelegramForumTopics.AsNoTracking().AnyAsync(x =>
                x.TelegramChatId == target.TelegramChatId && x.MessageThreadId == threadId
                && !x.IsDeleted && !x.IsClosed, cancellationToken);
            if (!valid) throw new InvalidOperationException("Эта тема недоступна или не относится к выбранной группе.");
        }
        CommunityTopicBinding.Assign(target, messageThreadId, scoped, timeProvider.GetUtcNow());
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
    }

    public async Task SelectFromTelegramAsync(long actorTelegramUserId, Message message,
        CancellationToken cancellationToken)
    {
        if (message.Chat.IsForum != true || message.MessageThreadId is not { } threadId)
            throw new InvalidOperationException("Отправьте команду из нужной темы форума.");
        var communityKey = await CommunityTopicBinding.Reservations(dbContext, message.Chat.Id)
            .Where(x => x.ManagedMessageThreadId == null || x.ManagedMessageThreadId == threadId)
            .Select(x => x.Key).SingleOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException("Эта группа не подключена к OiynQ.");
        await ObserveAsync(message, cancellationToken);
        await SetAsync(actorTelegramUserId, communityKey, threadId, cancellationToken);
    }

    public async Task ConfirmNameFromTelegramAsync(long actorId, Message message, string name, CancellationToken ct)
    {
        if (CommunityTopicBinding.IncomingThread(message) is not { } thread)
            throw new InvalidOperationException("Отправьте команду из нужной темы форума.");
        if (string.IsNullOrWhiteSpace(name) || name.Length > 128 || name.Any(char.IsControl))
            throw new InvalidOperationException("Укажите название темы длиной от 1 до 128 символов.");
        var bindingKey = await CommunityTopicBinding.Reservations(dbContext, message.Chat.Id)
            .Where(x => x.ManagedMessageThreadId == thread).Select(x => x.Key).SingleOrDefaultAsync(ct);
        if (bindingKey is null ? !await authorization.CanConfigureChatAsync(actorId, message.Chat.Id, ct)
            : !await authorization.CanAdministerCommunityAsync(actorId, bindingKey, ct))
            throw new UnauthorizedAccessException("Нет доступа к настройке этой темы.");
        await ObserveAsync(message, ct, name);
    }

    public Task ObserveAsync(Message message, CancellationToken ct) => ObserveAsync(message, ct, null);

    private async Task ObserveAsync(Message message, CancellationToken cancellationToken, string? confirmedName)
    {
        if (message.Chat.IsForum != true) return;
        var threadId = CommunityTopicBinding.IncomingThread(message)
            ?? (message.ForumTopicCreated is not null ? message.Id : (int?)null);
        if (threadId is null) return;
        var now = timeProvider.GetUtcNow();
        await using var transaction = dbContext.Database.IsNpgsql()
            ? await dbContext.Database.BeginTransactionAsync(cancellationToken) : null;
        await CommunityTopicBinding.LockChatAsync(dbContext, message.Chat.Id, cancellationToken);
        var topic = await dbContext.TelegramForumTopics.SingleOrDefaultAsync(x =>
            x.TelegramChatId == message.Chat.Id && x.MessageThreadId == threadId, cancellationToken);
        if (topic is null)
        {
            topic = new TelegramForumTopic
            {
                TelegramChatId = message.Chat.Id,
                MessageThreadId = threadId.Value
            };
            dbContext.TelegramForumTopics.Add(topic);
        }
        var lifecycleChanged = message.ForumTopicClosed is not null || message.ForumTopicReopened is not null;
        // Webhooks may arrive out of order. Telegram message IDs are scoped to this chat.
        if (lifecycleChanged && message.Id <= topic.LastLifecycleMessageId) return;
        if (message.ReplyToMessage is { } reply && reply.Chat.Id == message.Chat.Id &&
            (reply.MessageThreadId ?? (reply.ForumTopicCreated is not null ? reply.Id : (int?)null)) == threadId)
            ObserveName(topic, reply);
        ObserveName(topic, message);
        if (confirmedName is not null && (topic.Name is null || topic.IsNameManuallyConfirmed)
            && (topic.LastNameMessageId is null || message.Id > topic.LastNameMessageId))
        {
            topic.Name = confirmedName;
            topic.IsNameManuallyConfirmed = true;
            topic.LastNameMessageId = message.Id;
        }
        if (lifecycleChanged) topic.IsDeleted = false;
        topic.LastSeenAt = now;
        if (lifecycleChanged)
        {
            topic.IsClosed = message.ForumTopicClosed is not null;
            topic.LastLifecycleMessageId = message.Id;
            var bindings = await dbContext.OyinQCommunities.Where(x =>
                x.TelegramChatId == message.Chat.Id && x.DeletedAt == null
                    && x.TopicReleasedAt == null
                    && (x.ManagedMessageThreadId == threadId || x.PostingMessageThreadId == threadId
                        || x.RecruitmentTopicOverride == threadId)).ToArrayAsync(cancellationToken);
            foreach (var community in bindings)
            {
                if (community.ManagedMessageThreadId == threadId)
                {
                    community.PostingTopicInvalidatedAt = topic.IsClosed ? now : null;
                    community.UpdatedAt = now;
                    continue;
                }
                if (!topic.IsClosed) continue;
                if (community.PostingMessageThreadId == threadId)
                {
                    community.PostingMessageThreadId = null;
                    community.PostingTopicInvalidatedAt = now;
                }
                if (community.RecruitmentTopicOverride == threadId) community.RecruitmentTopicOverride = 0;
                community.UpdatedAt = now;
            }
        }
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
    }

    private static void ObserveName(TelegramForumTopic topic, Message message)
    {
        var editedName = message.ForumTopicEdited?.Name;
        var name = editedName ?? message.ForumTopicCreated?.Name;
        if (string.IsNullOrWhiteSpace(name) || message.Id <= topic.LastNameMessageId) return;
        // Names saved before message ordering was tracked may already reflect a rename.
        if (topic.Name is not null && topic.LastNameMessageId is null && editedName is null) return;
        topic.Name = name;
        topic.LastNameMessageId = message.Id;
        topic.IsNameManuallyConfirmed = false;
    }

    private async Task EnsureAuthorizedAsync(long actorTelegramUserId, string communityKey,
        CancellationToken cancellationToken)
    {
        if (!await authorization.CanAdministerCommunityAsync(actorTelegramUserId, communityKey, cancellationToken))
            throw new UnauthorizedAccessException("Нет доступа к настройкам этой группы.");
    }

    private async Task<bool> RefreshForumCapabilityAsync(long telegramChatId,
        CancellationToken cancellationToken)
    {
        var current = await forumCapabilityResolver.GetIsForumAsync(telegramChatId, cancellationToken);
        if (current is null)
            return await dbContext.KnownTelegramChats.AsNoTracking().AnyAsync(x =>
                x.TelegramChatId == telegramChatId && x.IsForum, cancellationToken);
        await using var transaction = dbContext.Database.IsNpgsql()
            ? await dbContext.Database.BeginTransactionAsync(cancellationToken) : null;
        await CommunityTopicBinding.LockChatAsync(dbContext, telegramChatId, cancellationToken);
        var known = await dbContext.KnownTelegramChats.SingleOrDefaultAsync(
            x => x.TelegramChatId == telegramChatId, cancellationToken);
        if (known is null) return current == true;
        if (known.IsForum == current.Value) return current.Value;
        known.IsForum = current.Value;
        known.UpdatedAt = timeProvider.GetUtcNow();
        if (!current.Value)
        {
            var bindings = await dbContext.OyinQCommunities.Where(
                x => x.TelegramChatId == telegramChatId && x.DeletedAt == null
                    && (x.ManagedMessageThreadId != null || x.PostingMessageThreadId != null
                        || x.RecruitmentTopicOverride != null)).ToArrayAsync(cancellationToken);
            foreach (var community in bindings)
            {
                community.PostingMessageThreadId = null;
                community.RecruitmentTopicOverride = null;
                community.PostingTopicInvalidatedAt = community.ManagedMessageThreadId.HasValue ? known.UpdatedAt : null;
                community.UpdatedAt = timeProvider.GetUtcNow();
            }
        }
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return current.Value;
    }

    private async Task<Target> TargetAsync(string communityKey, CancellationToken cancellationToken) =>
        await dbContext.OyinQCommunities.AsNoTracking().Where(x => x.Key == communityKey && x.DeletedAt == null)
            .Select(x => new Target(x.TelegramChatId, x.PostingMessageThreadId, x.PostingTopicInvalidatedAt,
                x.ManagedMessageThreadId, x.TopicReleasedAt))
            .SingleOrDefaultAsync(cancellationToken)
        ?? throw new KeyNotFoundException("Сообщество не найдено.");

    private sealed record Target(long TelegramChatId, int? PostingMessageThreadId,
        DateTimeOffset? PostingTopicInvalidatedAt, int? ManagedMessageThreadId, DateTimeOffset? TopicReleasedAt);
}
