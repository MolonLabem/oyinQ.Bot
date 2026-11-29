using Microsoft.EntityFrameworkCore;
using oyinQ.Bot.Common.Options;
using oyinQ.Bot.Data;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Communities;
using oyinQ.Bot.Integrations.Telegram;
using Telegram.Bot.Types;

namespace oyinQ.Bot.Features.Admin;

public sealed record PostingTopicOption(int MessageThreadId, string Name, bool IsClosed);

public sealed record PostingTopicSettings(
    bool IsForum,
    int? MessageThreadId,
    string? TopicName,
    bool NeedsSelection,
    IReadOnlyList<PostingTopicOption> KnownTopics,
    bool TopicScoped = false,
    bool CanUseChatWide = true,
    bool CanAddCompanion = false);

public sealed class PostingTopicService(
    AppDbContext dbContext,
    IAdminAuthorizationService authorization,
    ITelegramChatForumCapabilityResolver forumCapabilityResolver,
    TimeProvider timeProvider)
{
    public async Task<PostingTopicSettings> GetAsync(long actorTelegramUserId, string communityKey,
        CancellationToken cancellationToken)
    {
        await EnsureAuthorizedAsync(actorTelegramUserId, communityKey, cancellationToken);
        var target = await TargetAsync(communityKey, cancellationToken);
        var siblingTopics = await dbContext.OyinQCommunities.AsNoTracking()
            .Where(x => x.TelegramChatId == target.TelegramChatId && x.Key != communityKey && x.DeletedAt == null)
            .Select(x => x.ManagedMessageThreadId).ToArrayAsync(cancellationToken);
        bool scoped = target.ManagedMessageThreadId.HasValue;
        bool canUseChatWide = siblingTopics.Length == 0;
        if (!await RefreshForumCapabilityAsync(target.TelegramChatId, cancellationToken))
            return new(false, target.ManagedMessageThreadId, null, scoped, [], scoped, canUseChatWide);

        var topics = await dbContext.TelegramForumTopics.AsNoTracking()
            .Where(x => x.TelegramChatId == target.TelegramChatId && !x.IsDeleted &&
                !siblingTopics.Contains(x.MessageThreadId))
            .OrderBy(x => x.IsClosed).ThenBy(x => x.Name).ThenBy(x => x.MessageThreadId)
            .Select(x => new PostingTopicOption(x.MessageThreadId,
                x.Name ?? $"Тема #{x.MessageThreadId}", x.IsClosed))
            .ToArrayAsync(cancellationToken);
        var selected = topics.SingleOrDefault(x => x.MessageThreadId ==
            (target.ManagedMessageThreadId ?? target.PostingMessageThreadId));
        var needsSelection = scoped ? selected is null : target.PostingTopicInvalidatedAt is not null
            || target.PostingMessageThreadId is not null && selected is null;
        return new(true, target.ManagedMessageThreadId ?? selected?.MessageThreadId, selected?.Name,
            needsSelection, topics, scoped, canUseChatWide, scoped && canUseChatWide);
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
        await CommunityMutationLock.AcquireAsync(dbContext, communityKey, cancellationToken);
        var target = await dbContext.OyinQCommunities.SingleAsync(x => x.Key == communityKey && x.DeletedAt == null,
            cancellationToken);
        if (target.TelegramChatId != binding.TelegramChatId)
            throw new InvalidOperationException("Telegram-группа изменилась. Откройте настройки повторно.");
        bool scoped = topicScoped ?? target.ManagedMessageThreadId.HasValue;
        if (scoped && messageThreadId is null)
            throw new InvalidOperationException("Выберите тему для сообщества.");
        await CommunityTopicBinding.ValidateAsync(dbContext, target.TelegramChatId, target.Mode,
            scoped ? messageThreadId : null, communityKey, cancellationToken);
        if (!scoped && messageThreadId is { } threadId)
        {
            var valid = await dbContext.TelegramForumTopics.AsNoTracking().AnyAsync(x =>
                x.TelegramChatId == target.TelegramChatId && x.MessageThreadId == threadId
                && !x.IsDeleted && !x.IsClosed, cancellationToken);
            if (!valid) throw new InvalidOperationException("Эта тема недоступна или не относится к выбранной группе.");
        }
        target.ManagedMessageThreadId = scoped ? messageThreadId : null;
        target.PostingMessageThreadId = scoped ? null : messageThreadId;
        if (scoped) target.RecruitmentTopicOverride = null;
        target.PostingTopicInvalidatedAt = null;
        target.UpdatedAt = timeProvider.GetUtcNow();
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
    }

    public async Task SelectFromTelegramAsync(long actorTelegramUserId, Message message,
        CancellationToken cancellationToken)
    {
        if (message.Chat.IsForum != true || message.MessageThreadId is not { } threadId)
            throw new InvalidOperationException("Отправьте команду из нужной темы форума.");
        var communityKey = await dbContext.OyinQCommunities.AsNoTracking()
            .Where(x => x.TelegramChatId == message.Chat.Id && x.DeletedAt == null
                && (x.ManagedMessageThreadId == null || x.ManagedMessageThreadId == threadId))
            .Select(x => x.Key).SingleOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException("Эта группа не подключена к OyinQ.");
        await ObserveAsync(message, cancellationToken);
        await SetAsync(actorTelegramUserId, communityKey, threadId, cancellationToken);
    }

    public async Task ObserveAsync(Message message, CancellationToken cancellationToken)
    {
        if (message.Chat.IsForum != true) return;
        var threadId = message.MessageThreadId ?? (message.ForumTopicCreated is not null ? message.Id : (int?)null);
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
        if (message.ForumTopicCreated is { } created) topic.Name = created.Name;
        if (!string.IsNullOrWhiteSpace(message.ForumTopicEdited?.Name)) topic.Name = message.ForumTopicEdited.Name;
        topic.IsDeleted = false;
        topic.LastSeenAt = now;
        if (lifecycleChanged)
        {
            topic.IsClosed = message.ForumTopicClosed is not null;
            topic.LastLifecycleMessageId = message.Id;
            var bindings = await dbContext.OyinQCommunities.Where(x =>
                x.TelegramChatId == message.Chat.Id && x.DeletedAt == null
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
        var known = await dbContext.KnownTelegramChats.SingleOrDefaultAsync(
            x => x.TelegramChatId == telegramChatId, cancellationToken);
        if (known is null) return current == true;
        if (current is null) return known.IsForum;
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
        return current.Value;
    }

    private async Task<Target> TargetAsync(string communityKey, CancellationToken cancellationToken) =>
        await dbContext.OyinQCommunities.AsNoTracking().Where(x => x.Key == communityKey && x.DeletedAt == null)
            .Select(x => new Target(x.TelegramChatId, x.PostingMessageThreadId, x.PostingTopicInvalidatedAt,
                x.ManagedMessageThreadId))
            .SingleOrDefaultAsync(cancellationToken)
        ?? throw new KeyNotFoundException("Сообщество не найдено.");

    private sealed record Target(long TelegramChatId, int? PostingMessageThreadId,
        DateTimeOffset? PostingTopicInvalidatedAt, int? ManagedMessageThreadId);
}
