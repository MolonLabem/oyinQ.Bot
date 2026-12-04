using Microsoft.EntityFrameworkCore;
using oyinQ.Bot.Data;
using oyinQ.Bot.Features.Catalog;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Communities;
using oyinQ.Bot.Integrations.Telegram;
using Telegram.Bot.Types;

namespace oyinQ.Bot.Features.Gatherings;

public sealed class GatheringPublicationService(
    AppDbContext dbContext, ICommunityStore communityStore, GatheringTelegramPublisher publisher,
    TimeProvider timeProvider, ILogger<GatheringPublicationService> logger, GameSummaryService? summaries = null,
    GatheringPublicationSignal? signal = null)
{
    internal void NotifyPending(GameGathering gathering)
    {
        // The mutation has already recorded Pending in PostgreSQL. The signal only brings the next scan forward.
        if (gathering.PublicationStatus == GatheringPublicationStatus.Pending) signal?.Notify();
    }

    public async Task<bool> PublishAsync(Guid publicId, CancellationToken cancellationToken)
    {
        Guid attempt;
        long revision;
        GameGathering snapshot;
        // Callers commit domain mutations first. Reload rather than publish their previously tracked roster.
        await using (var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken))
        {
            var row = await LockAsync(publicId, cancellationToken);
            var now = timeProvider.GetUtcNow();
            if (row.PublicationStatus is GatheringPublicationStatus.Preparing or GatheringPublicationStatus.Delivering)
            {
                if (row.PublicationLeaseExpiresAt > now) return false;
                GroupPublicationAttempt.Recover(row);
                row.PublicationError = row.PublicationStatus == GatheringPublicationStatus.DeliveryUnknown
                    ? "Не удалось подтвердить отправку объявления. Проверьте сообщения в группе; повторная отправка отключена."
                    : "Подготовка или обновление объявления прерваны. Повторите публикацию.";
                await dbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return false;
            }
            if (row.PublicationStatus == GatheringPublicationStatus.DeliveryUnknown) return false;
            if (row.PublicationStatus == GatheringPublicationStatus.Published) return true;
            if (row.TelegramMessageId is null && (row.StartsAtUtc <= now || GatheringLifecycle.IsTerminal(row.Status)))
            {
                row.PublicationStatus = GatheringPublicationStatus.NotRequired;
                row.PublicationError = null;
                await dbContext.SaveChangesAsync(cancellationToken); await transaction.CommitAsync(cancellationToken);
                return false;
            }
            attempt = GroupPublicationAttempt.Prepare(row, now);
            revision = row.PublicationRevision;
            row.LastPublicationAttemptAt = now;
            row.PublicationAttempts++;
            row.PublicationError = null;
            await dbContext.SaveChangesAsync(cancellationToken);
            snapshot = await dbContext.GameGatherings.AsNoTracking().Include(x => x.OrganizerParticipant)
                .Include(x => x.Participants).ThenInclude(x => x.Participant).Include(x => x.Guests).Include(x => x.Expansions)
                .SingleAsync(x => x.PublicId == publicId, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        var sending = false;
        try
        {
            if (snapshot.TelegramChatId is long chatId &&
                await dbContext.RemovedTelegramChats.AnyAsync(x => x.TelegramChatId == chatId, cancellationToken))
                throw new TelegramGroupDestinationException("Бот удалён из Telegram-группы.");
            var community = await communityStore.FindByKeyAsync(snapshot.CommunityKey, cancellationToken);
            if (community is null && snapshot.TelegramMessageId is not null)
                community = (await dbContext.OyinQCommunities.AsNoTracking().Include(x => x.Camp)
                    .SingleAsync(x => x.Key == snapshot.CommunityKey, cancellationToken)).ToBotCommunity();
            if (community is null) throw new InvalidOperationException("Сообщество больше не принимает объявления.");
            Func<CancellationToken, Task<Message>>? send = null;
            Func<CancellationToken, Task>? edit = null;
            string? gameDescription = null;
            if (summaries is not null && !snapshot.HideGameSummary
                && GatheringGameSnapshotSerializer.Deserialize(snapshot.GameSnapshotJson).BggId is long id)
                gameDescription = GatheringLifecycle.IsUpcoming(snapshot, timeProvider.GetUtcNow())
                    ? await summaries.DemandAsync(id, cancellationToken) : await summaries.ReadAsync(id, cancellationToken);
            if (snapshot.TelegramMessageId is null) send = await publisher.PrepareNewAsync(snapshot, community, cancellationToken, gameDescription);
            else edit = await publisher.PrepareUpdateAsync(snapshot, community, cancellationToken, gameDescription);

            await using (var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken))
            {
                var row = await LockAsync(publicId, cancellationToken);
                if (row.PublicationAttemptId != attempt || row.PublicationStatus != GatheringPublicationStatus.Preparing) return false;
                if (row.PublicationRevision != revision || row.PublicationLeaseExpiresAt <= timeProvider.GetUtcNow())
                {
                    GroupPublicationAttempt.Reset(row, GatheringPublicationStatus.Pending);
                    await dbContext.SaveChangesAsync(cancellationToken); await transaction.CommitAsync(cancellationToken);
                    return false;
                }
                GroupPublicationAttempt.Deliver(row, timeProvider.GetUtcNow());
                await dbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            sending = true;
            Message? message = null;
            if (send is not null) message = await send(cancellationToken);
            else await edit!(cancellationToken);
            await FinishAsync(snapshot, attempt, revision, message, null, false, CancellationToken.None);
            return true;
        }
        catch (Exception e)
        {
            var unknown = sending && snapshot.TelegramMessageId is null
                && GroupPublicationAttempt.UnknownSend(e);
            await FinishAsync(snapshot, attempt, revision, null, e, unknown, CancellationToken.None);
            logger.LogWarning("Gathering {GatheringPublicId} publication failed at {Stage} ({ErrorType}).",
                publicId, sending ? "send" : "preparation", e.GetType().Name);
            if (cancellationToken.IsCancellationRequested) cancellationToken.ThrowIfCancellationRequested();
            return false;
        }
    }

    private async Task FinishAsync(GameGathering snapshot, Guid attempt, long revision, Message? message, Exception? error, bool unknown, CancellationToken ct)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(ct);
        var row = await LockAsync(snapshot.PublicId, ct);
        if (!GroupPublicationAttempt.Finish(row, attempt, revision, message, error is not null, unknown)) return;
        row.PublicationError = error is null ? null : unknown
            ? "Не удалось подтвердить отправку объявления. Проверьте сообщения в группе; повторная отправка отключена."
            : error is TelegramGroupDestinationException destination ? destination.Message
            : "Не удалось подготовить или обновить объявление. Повторите публикацию.";
        if (error != null && snapshot.TelegramMessageId.HasValue && row.TelegramInlineMessageId != snapshot.TelegramInlineMessageId)
        {
            row.PublicationStatus = GatheringPublicationStatus.Pending;
            row.PublicationError = null;
        }
        await dbContext.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    private async Task<GameGathering> LockAsync(Guid id, CancellationToken ct)
    {
        var query = dbContext.Database.IsRelational()
            ? dbContext.GameGatherings.FromSqlInterpolated($"SELECT * FROM \"GameGatherings\" WHERE \"PublicId\" = {id} FOR UPDATE")
            : dbContext.GameGatherings.Where(x => x.PublicId == id);
        var row = await query.SingleOrDefaultAsync(ct) ?? throw new KeyNotFoundException("Сбор не найден.");
        await dbContext.Entry(row).ReloadAsync(ct);
        return row;
    }
}
