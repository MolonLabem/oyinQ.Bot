using Microsoft.EntityFrameworkCore;
using oyinQ.Bot.Data;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Communities;
using oyinQ.Bot.Integrations.Telegram;
using Telegram.Bot;
using Telegram.Bot.Exceptions;
using Telegram.Bot.Types.Enums;

namespace oyinQ.Bot.Features.Gatherings;

public sealed class RecruitmentDigestWorker(IServiceScopeFactory scopes, TimeProvider clock,
    ILogger<RecruitmentDigestWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10), clock);
        do
        {
            try
            {
                await using var planning = scopes.CreateAsyncScope();
                await planning.ServiceProvider.GetRequiredService<RecruitmentDigestService>().PlanWeeklyAsync(stoppingToken);
                await planning.ServiceProvider.GetRequiredService<RecruitmentAnnouncementService>().PlanDueAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception e) { logger.LogError(e, "Automatic recruitment planning failed"); }
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<RecruitmentDigestDispatcher>().ProcessOneAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception e) { logger.LogError(e, "Recruitment digest iteration failed"); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}

public sealed class RecruitmentDigestDispatcher(AppDbContext db, TimeProvider clock,
    RecruitmentDigestService service, ITelegramGroupMessageSender sender, ITelegramBotClient bot,
    ILogger<RecruitmentDigestDispatcher> logger)
{
    public async Task<bool> ProcessOneAsync(CancellationToken ct)
    {
        RecruitmentDigest? row;
        var now = clock.GetUtcNow();
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            row = await ClaimNextAsync(now, ct);
            if (row is null) return false;
            var previous = db.RecruitmentDigests.Local.SingleOrDefault(x => x.Id == row.Id);
            if (previous != null) db.Entry(previous).State = EntityState.Detached;
            db.Attach(row);
            if (row.State == RecruitmentDigestState.Delivering)
            {
                row.State = RecruitmentDigestState.DeliveryUnknown;
                row.LeaseExpiresAt = null;
                row.Error = "Результат отправки неизвестен. Проверьте чат.";
                await db.SaveChangesAsync(ct); await transaction.CommitAsync(ct); return true;
            }
            row.State = RecruitmentDigestState.Preparing;
            row.AttemptId = Guid.NewGuid(); row.LeaseExpiresAt = now.AddMinutes(2);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        var attempt = row.AttemptId;
        var sendStarted = false;
        try
        {
            var community = await db.OyinQCommunities.AsNoTracking().SingleAsync(x => x.Key == row.CommunityKey, ct);
            var username = (await bot.GetMe(ct)).Username;
            if (string.IsNullOrWhiteSpace(username)) throw new InvalidOperationException("Bot username is unavailable.");
            var message = await MessageAsync(row, community, username, ct);
            if (message == null || !await service.IsActiveAsync(community, ct))
            { await FinishAsync(row.Id, attempt, RecruitmentDigestState.Expired, null, ct); return true; }
            var send = row.GatheringId == null
                ? await sender.PrepareMessageAsync(community.Key, message.Text, ParseMode.Html, message.Keyboard, ct)
                : await sender.PrepareRecruitmentAsync(community.Key, message.Text, message.Keyboard, community.RecruitmentTopicOverride, ct);
            // A reclaimed preparation must not cross the send boundary with its old token.
            await using (var transaction = await db.Database.BeginTransactionAsync(ct))
            {
                var current = await CommunityMutationLock.AcquireAsync(db, community.Key, ct);
                var locked = await LockAsync(row.Id, ct);
                if (locked.AttemptId != attempt || locked.State != RecruitmentDigestState.Preparing) return true;
                // Roster mutations serialize on the gathering row. Eligibility and text must describe
                // the roster committed before this send boundary, even after a slow destination lookup.
                if (locked.GatheringId is { } gatheringId && db.Database.IsRelational())
                    await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM \"GameGatherings\" WHERE \"Id\" = {gatheringId} FOR UPDATE", ct);
                var freshMessage = await MessageAsync(locked, current, username, ct);
                if (!await service.IsActiveAsync(current, ct) || freshMessage == null ||
                    (locked.GatheringId == null && locked.WeekendStart == null && row.RequestedAt.AddHours(36) <= clock.GetUtcNow()))
                { locked.State = RecruitmentDigestState.Expired; }
                else if (freshMessage.Text != message.Text || !Links(freshMessage).SequenceEqual(Links(message))
                    || current.ManagedMessageThreadId != community.ManagedMessageThreadId
                    || current.PostingMessageThreadId != community.PostingMessageThreadId
                    || (locked.GatheringId != null && current.RecruitmentTopicOverride != community.RecruitmentTopicOverride))
                { locked.State = RecruitmentDigestState.Pending; locked.LeaseExpiresAt = null; }
                else
                {
                    var boundary = clock.GetUtcNow();
                    locked.State = RecruitmentDigestState.Delivering; locked.LeaseExpiresAt = boundary.AddMinutes(2);
                    // Reserve at request time, then start the full interval at the actual send boundary.
                    if (locked.GatheringId == null || locked.ExplicitAnnouncement)
                    {
                        var trackedCommunity = await db.OyinQCommunities.SingleAsync(x => x.Key == community.Key, ct);
                        trackedCommunity.LastRecruitmentDigestAt = boundary;
                    }
                }
                if (locked.State == RecruitmentDigestState.Expired && (locked.ExplicitAnnouncement || locked.GatheringId == null))
                    (await db.OyinQCommunities.SingleAsync(x => x.Key == community.Key, ct)).LastRecruitmentDigestAt = null;
                await db.SaveChangesAsync(ct); await transaction.CommitAsync(ct);
                if (locked.State != RecruitmentDigestState.Delivering) return true;
            }
            sendStarted = true;
            var result = await send(ct);
            await FinishAsync(row.Id, attempt, RecruitmentDigestState.Delivered, result.Id, CancellationToken.None);
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Recruitment digest {DigestId} failed at {Stage}", row.Id, sendStarted ? "send" : "preparation");
            var state = sendStarted && !TelegramGroupMessageSender.IsDefinitiveSendFailure(e)
                ? RecruitmentDigestState.DeliveryUnknown : RecruitmentDigestState.Failed;
            var error = e switch
            {
                TelegramGroupDestinationException destination => destination.Message,
                TelegramGroupDestinationCanceledException => "Публикация прервана до отправки.",
                ApiRequestException api when sendStarted => $"Telegram сообщил об ошибке {api.ErrorCode}.",
                _ => sendStarted ? "Telegram не подтвердил доставку." : "Не удалось подготовить публикацию."
            };
            await FinishAsync(row.Id, attempt, state, null, CancellationToken.None, error);
        }
        return true;
    }

    private async Task<RecruitmentDigest?> ClaimNextAsync(DateTimeOffset now, CancellationToken ct)
    {
        var minimumReached = GatheringCapacity.MinimumReached(db.GameGatherings);
        var ids = await Due(db.RecruitmentDigests, now)
            .OrderBy(r => r.State == RecruitmentDigestState.Pending ? 1 : 0)
            .ThenBy(r => r.GatheringId == null || r.ExplicitAnnouncement ? 0 :
                minimumReached.Any(g => g.Id == r.GatheringId) ? 2 : 1)
            .ThenBy(r => r.RequestedAt).ThenBy(r => r.Id).Select(r => r.Id).Take(16).ToArrayAsync(ct);
        foreach (var id in ids)
        {
            // Rank in SQL using the shared occupancy expression, then claim a still-due row.
            var query = db.Database.IsRelational()
                ? db.RecruitmentDigests.FromSqlInterpolated($"SELECT * FROM \"RecruitmentDigests\" WHERE \"Id\" = {id} FOR UPDATE SKIP LOCKED")
                : db.RecruitmentDigests.Where(x => x.Id == id);
            var row = await Due(query, now).AsNoTracking().SingleOrDefaultAsync(ct);
            if (row != null) return row;
        }
        return null;
    }

    private static IQueryable<RecruitmentDigest> Due(IQueryable<RecruitmentDigest> query, DateTimeOffset now) =>
        query.Where(x => x.State == RecruitmentDigestState.Pending ||
            ((x.State == RecruitmentDigestState.Preparing || x.State == RecruitmentDigestState.Delivering) && x.LeaseExpiresAt <= now));

    private async Task<RecruitmentDigestMessage?> MessageAsync(RecruitmentDigest row, OyinQCommunity community, string username, CancellationToken ct)
    {
        if (row.GatheringId != null)
            return await new RecruitmentAnnouncementService(db, clock).MessageAsync(row, community, username, ct);
        var now = clock.GetUtcNow();
        RecruitmentWeekend? weekend = null;
        if (row.WeekendStart is { } saturday)
        {
            if (community.NextWeeklyDigestAt == null) return null;
            weekend = RecruitmentWeekend.For(saturday, TimeZoneInfo.FindSystemTimeZoneById(community.TimeZoneId));
            if (now >= weekend.Value.End) return null;
        }
        var games = await GatheringRecruitment.LoadCandidatesAsync(db, community.Key, now, row.IncludeAllUpcoming, ct, weekend);
        var message = RecruitmentDigestFormatter.Build(games, community.Key, community.TimeZoneId, now, username, row.IncludeAllUpcoming, weekend);
        return message.Total > 0 ? message : null;
    }

    private static IEnumerable<string?> Links(RecruitmentDigestMessage message) =>
        message.Keyboard.InlineKeyboard.SelectMany(line => line).Select(button => button.Url);

    private async Task<RecruitmentDigest> LockAsync(long id, CancellationToken ct)
    {
        var query = db.Database.IsRelational()
            ? db.RecruitmentDigests.FromSqlInterpolated($"SELECT * FROM \"RecruitmentDigests\" WHERE \"Id\" = {id} FOR UPDATE")
            : db.RecruitmentDigests.Where(x => x.Id == id);
        var current = await query.AsNoTracking().SingleAsync(ct);
        var tracked = db.RecruitmentDigests.Local.SingleOrDefault(x => x.Id == id);
        if (tracked is null) { db.Attach(current); return current; }
        db.Entry(tracked).CurrentValues.SetValues(current); return tracked;
    }

    private async Task FinishAsync(long id, Guid? attempt, RecruitmentDigestState state, int? messageId, CancellationToken ct, string? error = null)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Same community -> digest lock order as request and send boundary.
        var key = await db.RecruitmentDigests.Where(x => x.Id == id).Select(x => x.CommunityKey).SingleAsync(ct);
        await CommunityMutationLock.AcquireAsync(db, key, ct);
        var row = await LockAsync(id, ct);
        if (row.AttemptId != attempt || row.State == RecruitmentDigestState.Delivered) return;
        row.State = state; row.LeaseExpiresAt = null; row.TelegramMessageId = messageId;
        row.Error = error;
        if (state == RecruitmentDigestState.Delivered) row.DeliveredAt = clock.GetUtcNow();
        // Definitive failure can be explicitly retried; uncertainty consumes the cooldown.
        if ((state is RecruitmentDigestState.Failed or RecruitmentDigestState.Expired)
            && (row.GatheringId == null || row.ExplicitAnnouncement)
            && !await db.RecruitmentDigests.AnyAsync(x => x.CommunityKey == key && x.Id != id &&
                (x.GatheringId == null || x.ExplicitAnnouncement) && x.RequestedAt > row.RequestedAt, ct))
        {
            var tracked = await db.OyinQCommunities.SingleAsync(x => x.Key == key, ct);
            tracked.LastRecruitmentDigestAt = null;
        }
        await db.SaveChangesAsync(ct); await transaction.CommitAsync(ct);
    }
}
