using Microsoft.EntityFrameworkCore;
using oyinQ.Bot.Data;
using oyinQ.Bot.Data.Entities;

namespace oyinQ.Bot.Features.Communities;

internal static class CommunityTopicBinding
{
    internal static IQueryable<OyinQCommunity> Reservations(AppDbContext db, long chatId) =>
        db.OyinQCommunities.AsNoTracking().Where(x =>
            x.TelegramChatId == chatId && x.DeletedAt == null && x.TopicReleasedAt == null);

    internal static int? IncomingThread(Telegram.Bot.Types.Message message) =>
        message.Chat.IsForum && message.MessageThreadId is > 1 ? message.MessageThreadId : null;

    // Serialize creation, rebinding and topic updates within the Telegram group.
    internal static Task LockChatAsync(AppDbContext db, long chatId, CancellationToken ct) => db.Database.IsNpgsql()
        ? db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({chatId})", ct)
        : Task.CompletedTask;

    internal static async Task ValidateAsync(AppDbContext db, long chatId, int? threadId,
        string? existingKey, CancellationToken ct)
    {
        var others = Reservations(db, chatId).Where(x => x.Key != existingKey);
        if (await others.AnyAsync(x => threadId == null || x.ManagedMessageThreadId == null, ct))
            throw new InvalidOperationException("Для нескольких сообществ закрепите за каждым отдельную тему форума.");
        if (threadId is not { } thread) return;
        if (await others.AnyAsync(x => x.ManagedMessageThreadId == thread, ct))
            throw new InvalidOperationException("Эта тема уже закреплена за другим сообществом.");
        await EnsureAvailableAsync(db, chatId, thread, ct);
    }

    internal static async Task EnsureAvailableAsync(AppDbContext db, long chatId, int thread, CancellationToken ct)
    {
        if (thread <= 1 || !await db.KnownTelegramChats.AsNoTracking().AnyAsync(x =>
                x.TelegramChatId == chatId && x.IsForum && x.IsBotPresent && x.BotRemovedAt == null, ct)
            || !await db.TelegramForumTopics.AsNoTracking().AnyAsync(x =>
                x.TelegramChatId == chatId && x.MessageThreadId == thread && !x.IsDeleted && !x.IsClosed, ct))
            throw new InvalidOperationException("Выберите открытую тему этой Telegram-группы.");
    }

    internal static void Assign(OyinQCommunity binding, int? threadId, bool topicScoped, DateTimeOffset now)
    {
        binding.ManagedMessageThreadId = topicScoped ? threadId : null;
        binding.PostingMessageThreadId = topicScoped ? null : threadId;
        if (topicScoped) binding.RecruitmentTopicOverride = null;
        binding.TopicReleasedAt = null;
        binding.PostingTopicInvalidatedAt = null;
        binding.UpdatedAt = now;
    }
}
