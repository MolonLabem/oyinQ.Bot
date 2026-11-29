using Microsoft.EntityFrameworkCore;
using oyinQ.Bot.Data;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Communities;
using oyinQ.Bot.Integrations.Telegram;
using Telegram.Bot;
using Telegram.Bot.Exceptions;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;

namespace oyinQ.Bot.Features.Gatherings;

public sealed class WishTimePublication(AppDbContext db, ITelegramGroupMessageSender groups, ITelegramBotClient bot,
    TimeProvider clock, ILogger<WishTimePublication> logger, WishTimePublicationSignal? signal = null)
{
    public static void Request(WishTimeProposal row)
    {
        if (row.PublicationStatus == GatheringPublicationStatus.NotRequired) return;
        row.PublicationRevision++;
        // Failed and ambiguous attempts require explicit resolution. Legacy polls remain Mini App-only.
        if (row.PublicationStatus == GatheringPublicationStatus.Published)
            row.PublicationStatus = GatheringPublicationStatus.Pending;
    }

    internal static async Task RefreshClubAsync(AppDbContext db, string key, bool active, DateTimeOffset now, CancellationToken ct)
    {
        var polls = await db.WishTimeProposals.Where(p => p.CommunityKey == key && p.GatheringId == null
            && !p.Cancelled && p.ExpiresAt > now && p.PublicationRevision > 0).ToListAsync(ct);
        foreach (var poll in polls)
        {
            // A club may reopen before its first queued Telegram post was needed.
            if (active && poll.PublicationStatus == GatheringPublicationStatus.NotRequired)
                poll.PublicationStatus = GatheringPublicationStatus.Pending;
            Request(poll);
        }
    }

    public static void Retry(WishTimeProposal row)
    {
        if (row.PublicationStatus != GatheringPublicationStatus.Failed)
            throw new InvalidOperationException("Повтор доступен только после подтверждённой ошибки.");
        row.PublicationStatus = GatheringPublicationStatus.Pending;
    }

    public async Task PublishAsync(string key, Guid id, CancellationToken ct)
    {
        WishTimeProposal snapshot;
        Guid attempt;
        OyinQCommunity community;
        var now = clock.GetUtcNow();
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            community = await CommunityMutationLock.AcquireAsync(db, key, ct);
            var row = await ReadCurrentAsync(key, id, ct);
            if (row is null) return;
            if (row.PublicationStatus is GatheringPublicationStatus.Preparing or GatheringPublicationStatus.Delivering)
            {
                if (row.PublicationLeaseExpiresAt > now) return;
                GroupPublicationAttempt.Recover(row);
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                return;
            }
            if (row.PublicationStatus != GatheringPublicationStatus.Pending &&
                !(row.PublicationStatus == GatheringPublicationStatus.Published && row.NextSlotExpiryAt <= now)) return;
            var open = community.IsActive && community.DeletedAt is null && !row.Cancelled && row.GatheringId is null && row.ExpiresAt > now;
            if (!open && row.TelegramMessageId is null)
            {
                row.PublicationStatus = GatheringPublicationStatus.NotRequired;
                row.NextSlotExpiryAt = null;
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                return;
            }
            row.NextSlotExpiryAt = open ? row.Slots.Where(s => s > now).Select(s => (DateTimeOffset?)s).Min() : null;
            attempt = GroupPublicationAttempt.Prepare(row, now);
            await db.SaveChangesAsync(ct);
            snapshot = await db.WishTimeProposals.AsNoTracking().Include(p => p.Votes).SingleAsync(p => p.Id == id, ct);
            await tx.CommitAsync(ct);
        }

        var sending = false;
        Message? receipt = null;
        try
        {
            var chatId = snapshot.TelegramChatId ?? community.TelegramChatId;
            if (await db.RemovedTelegramChats.AnyAsync(x => x.TelegramChatId == chatId, ct))
                throw new TelegramGroupDestinationException("Бот удалён из Telegram-группы.");
            var username = (await bot.GetMe(ct)).Username;
            if (string.IsNullOrWhiteSpace(username)) throw new InvalidOperationException("У бота не указан username.");
            var linked = snapshot.GatheringId is { } gathering
                ? await db.GameGatherings.AsNoTracking().Where(g => g.PublicId == gathering && g.CommunityKey == key)
                    .Select(g => new GameGathering { StartsAtUtc = g.StartsAtUtc, Status = g.Status }).SingleOrDefaultAsync(ct) : null;
            var post = WishTimeTelegramMessage.Build(snapshot, community.IsActive && community.DeletedAt is null,
                community.TimeZoneId, now, username, linked);
            var send = snapshot.TelegramMessageId is null
                ? await groups.PrepareMessageAsync(key, post.HtmlText, ParseMode.Html, post.Keyboard, ct) : null;
            await using (var tx = await db.Database.BeginTransactionAsync(ct))
            {
                var binding = await CommunityMutationLock.AcquireAsync(db, key, ct);
                var row = await ReadCurrentAsync(key, id, ct);
                if (row is null || row.PublicationAttemptId != attempt || row.PublicationStatus != GatheringPublicationStatus.Preparing) return;
                var boundary = clock.GetUtcNow();
                if (row.PublicationRevision != snapshot.PublicationRevision || row.PublicationLeaseExpiresAt <= boundary
                    || row.NextSlotExpiryAt <= boundary || binding.IsActive != community.IsActive
                    || binding.DeletedAt != community.DeletedAt || binding.TimeZoneId != community.TimeZoneId
                    || send is not null && (binding.TelegramChatId != community.TelegramChatId
                        || binding.ManagedMessageThreadId != community.ManagedMessageThreadId
                        || binding.PostingMessageThreadId != community.PostingMessageThreadId))
                {
                    GroupPublicationAttempt.Reset(row, GatheringPublicationStatus.Pending);
                    await db.SaveChangesAsync(ct);
                    await tx.CommitAsync(ct);
                    signal?.Notify(row);
                    return;
                }
                GroupPublicationAttempt.Deliver(row, boundary);
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            }
            sending = true;
            if (send is not null) receipt = await send(ct);
            else
            {
                try
                {
                    if (snapshot.TelegramInlineMessageId is { } inlineId)
                        await bot.EditMessageText(inlineId, post.HtmlText, parseMode: ParseMode.Html,
                            replyMarkup: post.Keyboard, cancellationToken: ct);
                    else
                        await bot.EditMessageText(snapshot.TelegramChatId!.Value, snapshot.TelegramMessageId!.Value,
                            post.HtmlText, parseMode: ParseMode.Html, replyMarkup: post.Keyboard, cancellationToken: ct);
                }
                catch (ApiRequestException e) when (e.ErrorCode == 400 && e.Message.Contains("message is not modified", StringComparison.OrdinalIgnoreCase))
                {
                    // Telegram already has this exact projection.
                }
            }
        }
        catch (Exception err)
        {
            var unknown = sending && snapshot.TelegramMessageId is null && GroupPublicationAttempt.UnknownSend(err);
            await FinishAsync(key, snapshot, attempt, null, true, unknown);
            logger.LogWarning("Proposal {Id} publication failed during {Stage} ({ExceptionType})", id,
                sending ? "delivery" : "preparation", err.GetType().Name);
            ct.ThrowIfCancellationRequested();
            return;
        }
        await FinishAsync(key, snapshot, attempt, receipt, false, false);
    }

    private async Task FinishAsync(string key, WishTimeProposal snapshot, Guid attempt, Message? receipt, bool failed, bool unknown)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        await CommunityMutationLock.AcquireAsync(db, key, CancellationToken.None);
        var row = await ReadCurrentAsync(key, snapshot.Id, CancellationToken.None);
        if (row is null || !GroupPublicationAttempt.Finish(row, attempt, snapshot.PublicationRevision, receipt, failed, unknown)) return;
        if (failed && snapshot.TelegramMessageId.HasValue && row.TelegramInlineMessageId != snapshot.TelegramInlineMessageId)
            Retry(row);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        signal?.Notify(row);
    }

    private async Task<WishTimeProposal?> ReadCurrentAsync(string key, Guid id, CancellationToken ct)
    {
        var row = await db.WishTimeProposals.SingleOrDefaultAsync(x => x.Id == id && x.CommunityKey == key, ct);
        if (row is not null) await db.Entry(row).ReloadAsync(ct);
        return row;
    }
}
