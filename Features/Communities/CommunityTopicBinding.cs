using Microsoft.EntityFrameworkCore;
using oyinQ.Bot.Common.Options;
using oyinQ.Bot.Data;

namespace oyinQ.Bot.Features.Communities;

internal static class CommunityTopicBinding
{
    // Serialize creation and rebinding across communities that share a Telegram group.
    internal static Task LockChatAsync(AppDbContext db, long chatId, CancellationToken ct) => db.Database.IsNpgsql()
        ? db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({chatId})", ct)
        : Task.CompletedTask;

    internal static async Task ValidateAsync(AppDbContext db, long chatId, BotMode mode,
        int? threadId, string? existingKey, CancellationToken ct, string? expectedCompanionKey = null)
    {
        var other = await db.OyinQCommunities.AsNoTracking()
            .Where(x => x.TelegramChatId == chatId && x.Key != existingKey && x.DeletedAt == null)
            .Select(x => new { x.Key, x.Mode, x.ManagedMessageThreadId }).ToArrayAsync(ct);
        if (other.Any(x => x.Mode == mode))
            throw new InvalidOperationException("В этой Telegram-группе уже есть сообщество этого типа.");
        if (other.Length > 0 && (threadId is null || other.Any(x => x.ManagedMessageThreadId is null)))
            throw new InvalidOperationException("Чтобы подключить клуб и кэмп в одной группе, закрепите каждый за отдельной темой.");
        if (existingKey is null && other.SingleOrDefault()?.Key != expectedCompanionKey)
            throw new InvalidOperationException("Сообщества группы изменились. Откройте её настройки и повторите действие.");
        if (threadId is not { } thread) return;
        if (other.Any(x => x.ManagedMessageThreadId == thread))
            throw new InvalidOperationException("Эта тема уже закреплена за другим сообществом.");
        if (thread <= 1 || !await db.KnownTelegramChats.AsNoTracking().AnyAsync(x =>
                x.TelegramChatId == chatId && x.IsForum && x.IsBotPresent && x.BotRemovedAt == null, ct)
            || !await db.TelegramForumTopics.AsNoTracking().AnyAsync(x =>
                x.TelegramChatId == chatId && x.MessageThreadId == thread
                && !x.IsDeleted && (!x.IsClosed || mode == BotMode.Camp), ct))
            throw new InvalidOperationException("Выберите доступную тему этой Telegram-группы.");
    }
}
