using Microsoft.EntityFrameworkCore;
using oyinQ.Bot.Data;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Gatherings;
using oyinQ.Bot.Features.Collections;
using oyinQ.Bot.Features.Communities;
using oyinQ.Bot.Integrations.Telegram;

namespace oyinQ.Bot.Features.Notifications;

public sealed record NotificationReceipt(int? MessageId, string? ErrorCategory = null, bool Retryable = false, bool CannotMessage = false, bool Uncertain = false);
public interface INotificationTransport
{
    Task<NotificationReceipt> SendAsync(Notification notification, Participant recipient, CancellationToken ct);
}

public sealed class NotificationDispatcher(AppDbContext db, TimeProvider time, INotificationTransport transport,
    Features.Catalog.GameProviderService? providers = null, ICommunityMembershipVerifier? membership = null)
{
    public async Task<bool> ProcessOneAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        // A crashed sender may have reached Telegram. Never blindly resend an uncertain delivery.
        var expiredLease = db.Notifications.Where(x => x.State == NotificationState.Delivering && x.LeaseExpiresAt <= now);
        if (db.Database.IsRelational())
            await expiredLease.ExecuteUpdateAsync(s => s.SetProperty(x => x.State, NotificationState.DeliveryUnknown)
                .SetProperty(x => x.LastErrorCategory, "delivery_outcome_unknown"), ct);
        else
        {
            var abandoned = await expiredLease.ToArrayAsync(ct);
            foreach (var item in abandoned) { item.State = NotificationState.DeliveryUnknown; item.LastErrorCategory = "delivery_outcome_unknown"; }
            if (abandoned.Length > 0) await db.SaveChangesAsync(ct);
        }
        var recipient = await db.Notifications.AsNoTracking()
            .Where(x => x.Participant.DeletedAt == null && x.NextAttemptAt <= now && (x.State == NotificationState.Pending || x.State == NotificationState.Failed
                || (x.State == NotificationState.CannotMessageUser && x.Participant.PrivateChatStartedAt != null
                    && x.Participant.TelegramDeliveryBlockedAt == null && (x.LastAttemptAt == null || x.Participant.PrivateChatStartedAt > x.LastAttemptAt))))
            .OrderBy(x => x.NextAttemptAt).ThenBy(x => x.Id).Select(x => (long?)x.Participant.TelegramUserId).FirstOrDefaultAsync(ct);
        if (recipient is null) return false;
        await using var operation = await ParticipantOperationLock.AcquireAsync(db, recipient.Value, ct);
        Notification? row;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            var query = db.Database.IsRelational()
                ? db.Notifications.FromSqlInterpolated($$"""
                    SELECT n.* FROM "Notifications" n JOIN "Participants" p ON p."Id" = n."ParticipantId"
                    WHERE p."TelegramUserId" = {{recipient.Value}} AND p."DeletedAt" IS NULL AND n."NextAttemptAt" <= {{now}} AND
                    (n."State" IN (0, 2) OR (n."State" = 4 AND p."PrivateChatStartedAt" IS NOT NULL
                     AND p."TelegramDeliveryBlockedAt" IS NULL AND (n."LastAttemptAt" IS NULL OR p."PrivateChatStartedAt" > n."LastAttemptAt")))
                    ORDER BY n."NextAttemptAt", n."Id" FOR UPDATE OF n SKIP LOCKED LIMIT 1
                    """)
                : db.Notifications.Where(x => x.Participant.TelegramUserId == recipient.Value && x.Participant.DeletedAt == null && x.NextAttemptAt <= now && (x.State == NotificationState.Pending || x.State == NotificationState.Failed
                    || (x.State == NotificationState.CannotMessageUser && x.Participant.PrivateChatStartedAt != null
                    && x.Participant.TelegramDeliveryBlockedAt == null && (x.LastAttemptAt == null || x.Participant.PrivateChatStartedAt > x.LastAttemptAt))))
                    .OrderBy(x => x.NextAttemptAt).ThenBy(x => x.Id).Take(1);
            row = await query.Include(x => x.Participant).SingleOrDefaultAsync(ct);
            if (row is null) { await transaction.CommitAsync(ct); return false; }
            var prefs = await db.NotificationPreferences.AsNoTracking().SingleOrDefaultAsync(x => x.ParticipantId == row.ParticipantId, ct)
                ?? new NotificationPreferences();
            if (!NotificationPolicy.Allows(row.Kind, prefs)) row.State = NotificationState.SuppressedByPreference;
            else if (row.Kind is NotificationKind.WishTimeThreshold or NotificationKind.WishTimeGathering
                && row.Participant.PrivateChatStartedAt.HasValue && row.Participant.TelegramDeliveryBlockedAt is null
                && !await CheckWishTimeMembershipAsync(row, ct)) { }
            else if (row.Kind is NotificationKind.CampBoxOffered or NotificationKind.CampBoxConfirmed or NotificationKind.CampBringRequested or NotificationKind.CampBringDeclined
                && !await new CampWishlistNotifications(db, time).PrepareAsync(row, ct)) row.State = NotificationState.Expired;
            else if (row.Kind is NotificationKind.WishlistGathering or NotificationKind.WishTimeGathering
                && !await PrepareWishlistAsync(row, time.GetUtcNow(), ct)) row.State = NotificationState.Expired;
            else if (row.Kind == NotificationKind.WishTimeThreshold && !await PrepareThresholdAsync(row, time.GetUtcNow(), ct)) row.State = NotificationState.Expired;
            else if (row.Kind == NotificationKind.WaitlistPromotion && !await PromotionStillValidAsync(row, now, ct)) row.State = NotificationState.Expired;
            else if (row.Kind == NotificationKind.Reminder && !await PrepareReminderAsync(row, prefs, now, ct)) { }
            else if (row.Kind == NotificationKind.PlayConfirmationReminder && !await PreparePlayConfirmationAsync(row, now, ct)) { }
            else if (row.Kind == NotificationKind.OrganizerMissingProvider && !await ProviderStillNeeded(row, now, ct)) row.State = NotificationState.Expired;
            else if (IsCurrentGatheringNotice(row.Kind) && !await PrepareCurrentGatheringAsync(row, now, ct)) row.State = NotificationState.Expired;
            else if (row.Participant.PrivateChatStartedAt is null || row.Participant.TelegramDeliveryBlockedAt is not null)
            { row.State = NotificationState.CannotMessageUser; row.LastAttemptAt = now; row.LastErrorCategory = "private_chat_unavailable"; }
            else
            {
                var boundary = time.GetUtcNow();
                row.State = NotificationState.Delivering; row.AttemptCount++; row.LastAttemptAt = boundary; row.LeaseExpiresAt = boundary.AddMinutes(2);
            }
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        if (row.State != NotificationState.Delivering) return true;
        var receipt = await transport.SendAsync(row, row.Participant, ct);
        row.LeaseExpiresAt = null;
        row.LastErrorCategory = receipt.ErrorCategory;
        if (receipt.MessageId is { } messageId)
        { row.State = NotificationState.Delivered; row.TelegramMessageId = messageId; row.DeliveredAt = time.GetUtcNow(); row.Participant.TelegramDeliveryBlockedAt = null; }
        else if (receipt.CannotMessage)
        { row.State = NotificationState.CannotMessageUser; row.Participant.TelegramDeliveryBlockedAt = time.GetUtcNow(); }
        else if (receipt.Uncertain) row.State = NotificationState.DeliveryUnknown;
        else
        { row.State = NotificationState.Failed; row.NextAttemptAt = receipt.Retryable && row.AttemptCount < 5
            ? time.GetUtcNow().AddMinutes(Math.Pow(2, row.AttemptCount)) : DateTimeOffset.MaxValue; }
        // Keep the observed response durable even if the HTTP request that initiated work was cancelled.
        await db.SaveChangesAsync(CancellationToken.None);
        return true;
    }

    private async Task<bool> CheckWishTimeMembershipAsync(Notification row, CancellationToken ct)
    {
        var chatId = await db.OyinQCommunities.Where(c => c.Key == row.CommunityKey && c.IsActive && c.DeletedAt == null)
            .Select(c => (long?)c.TelegramChatId).SingleOrDefaultAsync(ct);
        try
        {
            if (chatId.HasValue && membership != null && await membership.IsMemberAsync(chatId.Value, row.Participant.TelegramUserId, ct))
                return true;
            row.State = NotificationState.Expired;
        }
        catch (CommunityMembershipUnavailableException)
        {
            // No send was attempted; other recipients can proceed while Telegram recovers.
            row.State = NotificationState.Pending;
            row.NextAttemptAt = time.GetUtcNow().AddMinutes(1);
            row.LastErrorCategory = "membership_unavailable";
        }
        return false;
    }

    private static bool IsCurrentGatheringNotice(NotificationKind kind) => kind is
        NotificationKind.GatheringTimeChanged or NotificationKind.GatheringDetailsChanged or NotificationKind.GatheringFull
        or NotificationKind.OrganizerBelowMinimum or NotificationKind.OrganizerParticipantLeft or NotificationKind.OrganizerReplacement;

    private async Task<bool> PrepareCurrentGatheringAsync(Notification row, DateTimeOffset now, CancellationToken ct)
    {
        var g = await db.GameGatherings.AsNoTracking().Include(x => x.Community).Include(x => x.Participants).Include(x => x.Guests)
            .SingleOrDefaultAsync(x => x.PublicId == row.GatheringPublicId && x.CommunityKey == row.CommunityKey, ct);
        if (g is null || !g.Community.IsActive || g.Community.DeletedAt is not null || !GatheringLifecycle.IsUpcoming(g, now)) return false;
        var organizerNotice = row.Kind is NotificationKind.OrganizerBelowMinimum or NotificationKind.OrganizerParticipantLeft or NotificationKind.OrganizerReplacement;
        var signup = g.Participants.SingleOrDefault(x => x.ParticipantId == row.ParticipantId);
        if (organizerNotice ? g.OrganizerParticipantId != row.ParticipantId
            : g.OrganizerParticipantId != row.ParticipantId && (signup is null
                || signup.Status == GatheringParticipationStatus.Withdrawn
                || row.Kind == NotificationKind.GatheringFull && signup.Status != GatheringParticipationStatus.Confirmed)) return false;
        // Collapse queued revisions, including an older revision whose retry was delayed past a newer delivery.
        if (await db.Notifications.AnyAsync(x => x.ParticipantId == row.ParticipantId && x.GatheringPublicId == row.GatheringPublicId
            && x.CommunityKey == row.CommunityKey && x.Kind == row.Kind && x.Id > row.Id, ct)) return false;
        var name = GatheringGameSnapshotSerializer.Deserialize(g.GameSnapshotJson).Name;
        var occupied = GatheringCapacity.OccupiedSeats(g);
        switch (row.Kind)
        {
            case NotificationKind.GatheringTimeChanged:
                row.Text = $"Изменилось время сбора «{name}»: {GatheringPresentationService.FormatLocalDateTime(g.StartsAtUtc, g.Community.TimeZoneId)}.";
                break;
            case NotificationKind.GatheringDetailsChanged:
                row.Text = $"Обновлены детали сбора «{name}». Проверьте описание и условия участия.";
                break;
            case NotificationKind.GatheringFull:
                if (occupied < g.MaximumPlayers) return false;
                row.Text = $"Сбор «{name}» полностью набран.";
                break;
            case NotificationKind.OrganizerBelowMinimum:
                if (occupied >= g.MinimumPlayers) return false;
                row.Text = $"В сборе «{name}» не хватает участников. Сейчас участников: {occupied}. Минимум для игры: {g.MinimumPlayers}. Нужно найти ещё {g.MinimumPlayers - occupied}.";
                break;
            default:
                // The old departure/replacement is historical; describe the roster the organizer can act on now.
                row.Text = $"Изменился состав сбора «{name}». Сейчас игроков: {occupied}/{g.MaximumPlayers}. Откройте сбор для проверки состава.";
                break;
        }
        return true;
    }

    private async Task<bool> PreparePlayConfirmationAsync(Notification row, DateTimeOffset now, CancellationToken ct)
    {
        var gathering = await db.GameGatherings.AsNoTracking().Include(g => g.Community)
            .SingleOrDefaultAsync(g => g.PublicId == row.GatheringPublicId && g.CommunityKey == row.CommunityKey, ct);
        if (gathering is null || !PlayConfirmationReminderService.NeedsConfirmation(gathering)
            || gathering.OrganizerParticipantId != row.ParticipantId
            || await db.GatheringPlayRecords.AnyAsync(p => p.GatheringId == gathering.Id, ct))
        { row.State = NotificationState.Expired; return false; }
        var due = GatheringPlayTiming.ConfirmationDueAt(gathering);
        if (now >= due.AddDays(1)) { row.State = NotificationState.Expired; return false; }
        if (due > now) { row.State = NotificationState.Pending; row.NextAttemptAt = due; return false; }
        row.Text = $"Игра «{GatheringGameSnapshotSerializer.Deserialize(gathering.GameSnapshotJson).Name}» уже закончилась?\n"
            + "Откройте сбор и отметьте, состоялась ли партия. Если сыграли — проверьте состав и результаты. Если ещё играете, заполните запись после окончания.";
        return true;
    }

    private async Task<bool> PrepareWishlistAsync(Notification row, DateTimeOffset now, CancellationToken ct)
    {
        var g = await db.GameGatherings.AsNoTracking().Include(x => x.Participants).Include(x => x.Guests)
            .Include(x => x.Community).SingleOrDefaultAsync(x => x.PublicId == row.GatheringPublicId
                && x.CommunityKey == row.CommunityKey, ct);
        if (g is null || !g.Community.IsActive || g.Community.DeletedAt is not null
            || !GatheringLifecycle.IsUpcoming(g, now) || g.OrganizerParticipantId == row.ParticipantId
            || g.Participants.Any(x => x.ParticipantId == row.ParticipantId
                && x.Status is GatheringParticipationStatus.Confirmed or GatheringParticipationStatus.Waitlisted)) return false;
        var game = GatheringGameSnapshotSerializer.Deserialize(g.GameSnapshotJson);
        if (row.Kind == NotificationKind.WishTimeGathering)
        {
            if (!GatheringLifecycle.IsJoinOpen(g, now) || row.ProposalSlot is not { } slot) return false;
            var slots = await db.WishTimeProposals.Where(p => p.Id == row.ProposalId && p.CommunityKey == g.CommunityKey
                && p.GatheringId == g.PublicId && p.Votes.Any(v => v.Slot == slot && v.ParticipantId == row.ParticipantId))
                .Select(p => p.Slots).SingleOrDefaultAsync(ct);
            if (slots is null || slot < 0 || slot >= slots.Length) return false;
            var current = GatheringPresentationService.FormatLocalDateTime(g.StartsAtUtc, g.Community.TimeZoneId);
            var when = g.StartsAtUtc == slots[slot] ? $"Вы голосовали за это время: {current}."
                : $"Вы выбрали {GatheringPresentationService.FormatLocalDateTime(slots[slot], g.Community.TimeZoneId)}. Сбор перенесли на {current}.";
            row.Text = $"🎲 Открыта запись на «{game.Name}»\n\n{when}\nЧтобы занять место, запишитесь на сбор.";
            return true;
        }
        if (!await db.GameWishes.AnyAsync(x => x.CommunityKey == g.CommunityKey && x.ParticipantId == row.ParticipantId
            && x.BggId == game.BggId, ct)) return false;
        row.Text = $"🎲 Новый сбор: «{game.Name}»\n\nВы отмечали эту игру как «Хочу сыграть».\n"
            + GatheringPresentationService.FormatLocalDateTime(g.StartsAtUtc, g.Community.TimeZoneId)
            + $" · сейчас {GatheringCapacity.OccupiedSeats(g)}/{g.MaximumPlayers} игроков";
        return true;
    }

    private async Task<bool> PrepareThresholdAsync(Notification row, DateTimeOffset now, CancellationToken ct)
    {
        if (row.ProposalSlot is not { } slot) return false;
        var state = await (from proposal in db.WishTimeProposals.AsNoTracking()
            join community in db.OyinQCommunities on proposal.CommunityKey equals community.Key
            where proposal.Id == row.ProposalId && proposal.CommunityKey == row.CommunityKey && proposal.HostId == row.ParticipantId
                && proposal.GatheringId == null && !proposal.Cancelled && proposal.ExpiresAt > now
                && community.IsActive && community.DeletedAt == null
            select new { Proposal = proposal, community.TimeZoneId, Count = proposal.Votes.Count(v => v.Slot == slot) })
            .SingleOrDefaultAsync(ct);
        if (state == null || slot < 0 || slot >= state.Proposal.Slots.Length || state.Proposal.Slots[slot] <= now) return false;
        var p = state.Proposal;
        var minimum = WishTimeProposalService.MinimumFor(p);
        if (state.Count < minimum) return false;
        var name = ClubCollectionSerializer.Deserialize(p.SnapshotJson).Games.Single().Name;
        row.Text = $"🎲 На «{name}» набралось достаточно игроков!\n\n"
            + GatheringPresentationService.FormatLocalDateTime(p.Slots[slot], state.TimeZoneId)
            + $"\nГолосов: {state.Count}. Для игры нужно: {minimum}.\n\nМожно создавать сбор.";
        return true;
    }

    private async Task<bool> ProviderStillNeeded(Notification row, DateTimeOffset now, CancellationToken ct)
    {
        var gathering = await db.GameGatherings.AsNoTracking().Include(x => x.Community)
            .SingleOrDefaultAsync(x => x.PublicId == row.GatheringPublicId && x.CommunityKey == row.CommunityKey, ct);
        return gathering is not null && gathering.Community.IsActive && gathering.Community.DeletedAt is null
            && gathering.OrganizerParticipantId == row.ParticipantId && GatheringLifecycle.IsUpcoming(gathering, now) && providers is not null
            && !(await providers.ForGatheringAsync(gathering, row.ParticipantId, ct)).IsConfirmed;
    }

    private async Task<bool> PromotionStillValidAsync(Notification row, DateTimeOffset now, CancellationToken ct)
    {
        var gathering = await db.GameGatherings.AsNoTracking().Include(x => x.Participants).Include(x => x.Community)
            .SingleOrDefaultAsync(x => x.PublicId == row.GatheringPublicId && x.CommunityKey == row.CommunityKey, ct);
        if (gathering is null || !gathering.Community.IsActive || gathering.Community.DeletedAt is not null
            || !GatheringLifecycle.IsUpcoming(gathering, now)) return false;
        var signup = gathering.Participants.SingleOrDefault(x => x.ParticipantId == row.ParticipantId
            && x.Status == GatheringParticipationStatus.Confirmed);
        return signup is not null && row.DeduplicationKey ==
            $"{NotificationKind.WaitlistPromotion}:{gathering.PublicId:N}:{signup.JoinedAt.UtcTicks}:{row.ParticipantId}";
    }

    private async Task<bool> PrepareReminderAsync(Notification row, NotificationPreferences prefs, DateTimeOffset now, CancellationToken ct)
    {
        var gathering = await db.GameGatherings.AsNoTracking().Include(x => x.Participants)
            .Include(x => x.Community).SingleOrDefaultAsync(x => x.PublicId == row.GatheringPublicId && x.CommunityKey == row.CommunityKey, ct);
        if (gathering is null || !gathering.Community.IsActive || gathering.Community.DeletedAt is not null
            || !GatheringLifecycle.ScheduledStatuses.Contains(gathering.Status) || gathering.StartsAtUtc <= now
            || (gathering.OrganizerParticipantId != row.ParticipantId && !gathering.Participants.Any(x => x.ParticipantId == row.ParticipantId
                && x.Status == GatheringParticipationStatus.Confirmed)))
        { row.State = NotificationState.Expired; return false; }
        var due = gathering.StartsAtUtc.AddMinutes(-prefs.ReminderLeadMinutes);
        if (due > now) { row.State = NotificationState.Pending; row.NextAttemptAt = due; return false; }
        row.Text = $"Скоро сбор «{GatheringGameSnapshotSerializer.Deserialize(gathering.GameSnapshotJson).Name}»: "
            + GatheringPresentationService.FormatLocalDateTime(gathering.StartsAtUtc, gathering.Community.TimeZoneId) + ".";
        return true;
    }
}
