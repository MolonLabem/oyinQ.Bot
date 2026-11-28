using Microsoft.EntityFrameworkCore;
using oyinQ.Bot.Data;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Notifications;

namespace oyinQ.Bot.Features.Gatherings;

public sealed record UnderfilledGatheringNotification(string GameName, int MinimumPlayers,
    int OccupiedSeats, IReadOnlyList<long> TelegramUserIds, Guid GatheringPublicId = default, string? CommunityKey = null);

// Business-facing semantic intents. Only the central dispatcher delivers them to Telegram.
public sealed class GatheringNotificationService(AppDbContext dbContext, NotificationService notifications)
{
    public static UnderfilledGatheringNotification CaptureUnderfilled(GameGathering g) => new(
        GatheringGameSnapshotSerializer.Deserialize(g.GameSnapshotJson).Name, g.MinimumPlayers, GatheringCapacity.OccupiedSeats(g),
        g.Participants.Where(x => x.Status == GatheringParticipationStatus.Confirmed).Select(x => x.Participant.TelegramUserId)
            .Prepend(g.OrganizerParticipant.TelegramUserId).Distinct().ToArray(), g.PublicId, g.CommunityKey);

    public Task NotifyUnderfilledAsync(UnderfilledGatheringNotification value, CancellationToken ct) => Many(value.TelegramUserIds,
        NotificationKind.GatheringFailed, value.GatheringPublicId.ToString("N"),
        $"Сбор отменён. Не хватило игроков\n{value.GameName}\n\nЗаписались: {value.OccupiedSeats}. Минимум для игры: {value.MinimumPlayers}.", value.CommunityKey, value.GatheringPublicId, ct);

    public async Task NotifyWishlistAsync(GameGathering g, CancellationToken ct, WishTimeProposal? proposal = null)
    {
        var bggId = GatheringGameSnapshotSerializer.Deserialize(g.GameSnapshotJson).BggId;
        var wishes = dbContext.GameWishes.Where(x => x.CommunityKey == g.CommunityKey
            && x.BggId == bggId && x.ParticipantId != g.OrganizerParticipantId
            && !g.Participants.Select(p => p.ParticipantId).Contains(x.ParticipantId));
        if (proposal != null)
        {
            var slot = Array.IndexOf(proposal.Slots, g.StartsAtUtc);
            var voters = dbContext.WishTimeVotes.Where(x => x.ProposalId == proposal.Id && x.Slot == slot)
                .Select(x => x.ParticipantId);
            var recipientsForTime = await dbContext.Participants.Where(x => x.DeletedAt == null
                && x.Id != g.OrganizerParticipantId && voters.Contains(x.Id)
                && (!proposal.AutoEnrollVoters || dbContext.GameGatheringParticipants.Any(p => p.GameGatheringId == g.Id && p.ParticipantId == x.Id)))
                .Select(x => x.TelegramUserId).ToArrayAsync(ct);
            foreach (var voter in recipientsForTime)
                await notifications.EnqueueAsync(new(voter, NotificationKind.WishTimeGathering, g.PublicId.ToString("N"),
                    "На выбранное вами время создан сбор.", g.CommunityKey, g.PublicId,
                    ProposalId: proposal.Id, ProposalSlot: slot), ct);
            // A voter who also wished for this game receives the more specific invitation once.
            wishes = wishes.Where(w => !voters.Contains(w.ParticipantId));
        }
        var recipients = await wishes.Select(x => x.Participant.TelegramUserId).ToArrayAsync(ct);
        await Many(recipients, NotificationKind.WishlistGathering, g.PublicId.ToString("N"),
            $"Новый сбор по вашей хотелке\n{Name(g)}",
            g.CommunityKey, g.PublicId, ct);
    }

    public async Task NotifyTimeChangedAsync(Guid id, CancellationToken ct)
    {
        var g = await Load(id, ct); if (g is null) return;
        await Many(Recipients(g), NotificationKind.GatheringTimeChanged, $"{id:N}:{g.UpdatedAt.UtcTicks}",
            CurrentText(g, NotificationKind.GatheringTimeChanged), g.CommunityKey, id, ct);
    }
    public async Task NotifyDetailsChangedAsync(Guid id, CancellationToken ct)
    {
        var g = await Load(id, ct); if (g is null) return;
        await Many(Recipients(g), NotificationKind.GatheringDetailsChanged, $"{id:N}:{g.UpdatedAt.UtcTicks}",
            CurrentText(g, NotificationKind.GatheringDetailsChanged), g.CommunityKey, id, ct);
    }
    public async Task NotifyCancellationAsync(Guid id, CancellationToken ct)
    {
        var g = await Load(id, ct); if (g is null) return;
        await Many(Recipients(g), NotificationKind.GatheringCancelled, id.ToString("N"),
            $"Сбор отменён\n{Name(g)}" + (string.IsNullOrWhiteSpace(g.CancellationReason) ? "" : $"\n\nПричина: {g.CancellationReason}"), g.CommunityKey, id, ct);
    }
    public async Task NotifyFullAsync(Guid id, CancellationToken ct)
    {
        var g = await Load(id, ct);
        if (g is null || !GatheringLifecycle.ScheduledStatuses.Contains(g.Status) || GatheringCapacity.OccupiedSeats(g) < g.MaximumPlayers) return;
        // One full notice per recipient and gathering, even if seats open and refill repeatedly.
        await Many(g.Participants.Where(x => x.Status == GatheringParticipationStatus.Confirmed).Select(x => x.Participant.TelegramUserId)
            .Append(g.OrganizerParticipant.TelegramUserId), NotificationKind.GatheringFull, id.ToString("N"),
            CurrentText(g, NotificationKind.GatheringFull), g.CommunityKey, id, ct);
    }
    public async Task NotifyPromotionsAsync(string key, Guid id, IEnumerable<GatheringPromotion> promotions, CancellationToken ct)
    {
        foreach (var promotion in promotions)
        {
            var joinedAt = await dbContext.GameGatheringParticipants.Where(x => x.GameGathering.PublicId == id
                && x.Participant.TelegramUserId == promotion.TelegramUserId).Select(x => (DateTimeOffset?)x.JoinedAt).SingleOrDefaultAsync(ct);
            await notifications.EnqueueAsync(new(promotion.TelegramUserId, NotificationKind.WaitlistPromotion, $"{id:N}:{joinedAt?.UtcTicks}",
                "Вы перешли из очереди за стол.", key, id), ct);
        }
    }
    public async Task NotifyWithdrawalAsync(GatheringWithdrawalOutcome outcome, CancellationToken ct)
    {
        if (outcome.PreviousStatus != GatheringParticipationStatus.Confirmed) return;
        var g = await Load(outcome.GatheringPublicId, ct);
        var eventKey = $"{outcome.GatheringPublicId:N}:{outcome.DepartingParticipant.TelegramUserId}:{g?.UpdatedAt.UtcTicks}";
        var kind = outcome.MissingPlayers > 0 ? NotificationKind.OrganizerBelowMinimum : NotificationKind.OrganizerParticipantLeft;
        var text = $"Изменился состав сбора\n{outcome.GameName}\n\nОтмена записи: {outcome.DepartingParticipant.DisplayName}.";
        if (outcome.Promotion is { } promotion)
        {
            await NotifyPromotionsAsync(outcome.CommunityKey, outcome.GatheringPublicId, [promotion], ct);
            kind = NotificationKind.OrganizerReplacement;
            text += $"\nИз очереди за стол: {promotion.DisplayName}.";
        }
        else if (kind == NotificationKind.OrganizerBelowMinimum)
            text += $"\nЗа столом: {outcome.OccupiedSeats}. Минимум для игры: {outcome.MinimumPlayers}.";
        await notifications.EnqueueAsync(new(outcome.OrganizerTelegramUserId, kind, eventKey, text, outcome.CommunityKey, outcome.GatheringPublicId), ct);
    }

    internal static string CurrentText(GameGathering g, NotificationKind kind)
    {
        var name = Name(g);
        var occupied = GatheringCapacity.OccupiedSeats(g);
        return kind switch
        {
            NotificationKind.GatheringTimeChanged => $"Сбор перенесли\n{name}\n\n{GatheringPresentationService.FormatLocalDateTime(g.StartsAtUtc, g.Community.TimeZoneId)}",
            NotificationKind.GatheringDetailsChanged => $"Обновлены детали сбора\n{name}\n\nПроверьте описание и условия участия.",
            NotificationKind.GatheringFull => $"Все места заняты\n{name}\n\nЗа столом: {occupied} из {g.MaximumPlayers}.",
            NotificationKind.OrganizerBelowMinimum => $"{GatheringRecruitment.Describe(g, forAnnouncement: true).Text}\n{name}\n\nЗа столом: {occupied}. Минимум для игры: {g.MinimumPlayers}.",
            NotificationKind.OrganizerParticipantLeft or NotificationKind.OrganizerReplacement => $"Изменился состав сбора\n{name}\n\nЗа столом: {occupied} из {g.MaximumPlayers}.",
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
    }
    private Task<GameGathering?> Load(Guid id, CancellationToken ct) => dbContext.GameGatherings.AsNoTracking()
        .Include(x => x.Community).Include(x => x.OrganizerParticipant).Include(x => x.Guests)
        .Include(x => x.Participants).ThenInclude(x => x.Participant).SingleOrDefaultAsync(x => x.PublicId == id, ct);
    internal static string Name(GameGathering g)
    {
        try { return GatheringGameSnapshotSerializer.Deserialize(g.GameSnapshotJson).Name; }
        catch (InvalidOperationException) { return "Игра"; }
    }
    private static IEnumerable<long> Recipients(GameGathering g) => g.Participants.Where(x => x.Status is GatheringParticipationStatus.Confirmed or GatheringParticipationStatus.Waitlisted)
        .Select(x => x.Participant.TelegramUserId);
    private async Task Many(IEnumerable<long> recipients, NotificationKind kind, string eventKey, string text, string? key, Guid id, CancellationToken ct)
    { foreach (var recipient in recipients.Distinct()) await notifications.EnqueueAsync(new(recipient, kind, eventKey, text, key, id), ct); }
}
