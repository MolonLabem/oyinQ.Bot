using System.Globalization;
using Microsoft.EntityFrameworkCore;
using oyinQ.Bot.Common.Options;
using oyinQ.Bot.Data;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Collections;
using oyinQ.Bot.Features.Communities;
using oyinQ.Bot.Features.Admin;
using oyinQ.Bot.Features.Notifications;
using oyinQ.Bot.Integrations.Telegram;

namespace oyinQ.Bot.Features.Gatherings;

public sealed record WishTimeVoter(Guid Id, string Name, bool IsOrganizer);
public sealed record WishTimeSlot(int Index, string StartsAtLocal, DateTimeOffset StartsAtUtc, int VoteCount, bool Voted,
    WishTimeVoter[]? Voters = null);
public sealed record WishTimeView(Guid Id, long BggId, string Title, ClubCollectionGame Game, string Status,
    bool CanManage, Guid? GatheringId, WishTimeSlot[] Slots, int MinimumPlayers, string? Comment,
    string PublicationState, bool CanRetryPublication, bool AutoEnrollVoters);
public sealed record WishTimePage(WishTimeView[] Items, int Total, int Page);

public sealed class WishTimeProposalService(AppDbContext db, TimeProvider clock, WishTimePublicationSignal? publication = null)
{
    public async Task<WishTimeView> GetAsync(BotCommunity community, long actor, Guid id, CancellationToken ct)
    {
        RequireClub(community);
        var proposal = await LoadAsync(community.Key, id, null, ct, tracking: false);
        return View(proposal, community, actor);
    }

    public async Task<WishTimeView[]> ListAsync(BotCommunity community, long actor, long? bggId, CancellationToken ct)
    {
        RequireClub(community);
        var query = db.WishTimeProposals.AsNoTracking().Include(x => x.Votes).ThenInclude(v => v.Participant)
            .Where(x => x.CommunityKey == community.Key);
        if (bggId.HasValue) query = query.Where(x => x.BggId == bggId);
        else
        {
            var since = clock.GetUtcNow().AddDays(-7);
            var now = clock.GetUtcNow();
            query = query.Where(x => !x.Cancelled && (x.GatheringId == null && x.ExpiresAt > now
                || x.GatheringId != null && x.ExpiresAt >= since));
        }
        var rows = await query.OrderByDescending(x => x.CreatedAt).ToArrayAsync(ct);
        return rows.Select(x => View(x, community, actor)).ToArray();
    }

    public Task<WishTimeView> CreateAsync(BotCommunity community, long actor, long bggId, string[]? local, CancellationToken ct,
        int? minimumPlayers = null, string? comment = null) =>
        MutateAsync(community, actor, async current =>
        {
            if (local is not { Length: 2 or 3 }) throw new ArgumentException("Укажите два или три варианта времени.");
            var slots = local.Select(x => CommunityTime.ParseLocal(x, current.TimeZoneId)).ToArray();
            if (slots.Distinct().Count() != slots.Length || slots.Any(x => x <= clock.GetUtcNow()))
                throw new ArgumentException("Выберите разные варианты времени в будущем.");
            comment = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim();
            if (comment?.Length > 240) throw new ArgumentException("Сократите комментарий до 240 символов.");
            var now = clock.GetUtcNow();
            var active = await db.WishTimeProposals.Include(x => x.Votes).Where(x => x.CommunityKey == current.Key
                && x.BggId == bggId && x.HostId == actor && !x.Cancelled && x.GatheringId == null && x.ExpiresAt > now)
                .FirstOrDefaultAsync(ct);
            if (active != null)
            {
                if (active.Slots.SequenceEqual(slots) && active.Comment == comment
                    && MinimumFor(active) == (minimumPlayers ?? DefaultMinimum(active.SnapshotJson))) return active;
                throw new InvalidOperationException("У вас уже есть открытое предложение для этой игры.");
            }
            var snapshot = await db.GameWishes.Where(x => x.CommunityKey == current.Key && x.BggId == bggId)
                .OrderByDescending(x => x.CreatedAt).ThenBy(x => x.ParticipantId).Select(x => x.SnapshotJson).FirstOrDefaultAsync(ct)
                ?? throw new KeyNotFoundException("В клубе нет хотелки с этой игрой.");
            var game = ClubCollectionSerializer.Deserialize(snapshot).Games.Single();
            var minimum = minimumPlayers ?? PlayerCountRange.Normalize(game.MinPlayers, game.MaxPlayers).Minimum;
            GatheringRules.ValidatePlayerLimits(minimum, minimum, minimum);
            GatheringRules.ValidateGamePlayerLimits(GatheringGameSnapshot.FromClubGame(game, [], "demand"), minimum, minimum);
            var proposal = new WishTimeProposal { CommunityKey = current.Key, HostId = actor, BggId = bggId,
                ExpiresAt = slots.Max(), CreatedAt = now, Slots = slots, SnapshotJson = snapshot, MinimumPlayers = minimum,
                Comment = comment, AutoEnrollVoters = true, PublicationStatus = GatheringPublicationStatus.Pending };
            WishTimePublication.Request(proposal);
            db.Add(proposal);
            return proposal;
        }, ct);

    public Task<WishTimeView> UpdateAsync(BotCommunity community, long actor, long bggId, Guid id, bool cancel, int[]? slots,
        CancellationToken ct, int[]? originalSlots = null, bool acceptsEnrollment = false) =>
        MutateAsync(community, actor, async current =>
        {
            var proposal = await LoadAsync(current.Key, id, bggId, ct);
            var now = clock.GetUtcNow();
            if (cancel && proposal.HostId != actor) throw new UnauthorizedAccessException("Закрыть предложение может только его автор.");
            if (cancel && proposal.Cancelled) return proposal;
            if (Status(proposal, now) != "open") throw new InvalidOperationException("Предложение уже закрыто.");
            if (cancel) Close(proposal);
            else await SetVotesAsync(proposal, actor, slots, now, ct, acceptsEnrollment, originalSlots);
            return proposal;
        }, ct);

    public Task<WishTimeView> ToggleAsync(BotCommunity community, long actor, Guid proposalId, int slot,
        string callbackId, CancellationToken ct, bool acceptsEnrollment, TelegramPublicationMessage? origin = null)
        => MutateAsync(community, actor, async current =>
    {
        var proposal = await LoadAsync(current.Key, proposalId, null, ct);
        if (origin is not null && (origin.ChatId != current.TelegramChatId || origin.ChatId != proposal.TelegramChatId
            || origin.MessageId != proposal.TelegramMessageId))
            throw new InvalidOperationException("Сообщение голосования недоступно.");
        var now = clock.GetUtcNow();
        if (Status(proposal, now) != "open") throw new InvalidOperationException("Голосование уже закрыто.");
        if (slot < 0 || slot >= proposal.Slots.Length || proposal.Slots[slot] <= now)
            throw new ArgumentException("Этот вариант времени уже недоступен.");
        if (string.IsNullOrWhiteSpace(callbackId) || callbackId.Length > 128) throw new ArgumentException("Некорректный ответ Telegram.");
        if (await db.TelegramParticipationCallbacks.AnyAsync(x => x.CallbackId == callbackId, ct)) return proposal;

        var selected = proposal.Votes.Where(v => v.ParticipantId == actor && proposal.Slots[v.Slot] > now)
            .Select(v => v.Slot).ToHashSet();
        if (!selected.Remove(slot)) selected.Add(slot);
        await SetVotesAsync(proposal, actor, selected.ToArray(), now, ct, acceptsEnrollment);
        if (origin?.InlineId is { } inlineId && proposal.TelegramInlineMessageId != inlineId)
        {
            proposal.TelegramInlineMessageId = inlineId;
            if (proposal.PublicationStatus == GatheringPublicationStatus.Failed) WishTimePublication.Retry(proposal);
        }
        db.TelegramParticipationCallbacks.Add(new() { CallbackId = callbackId, ProposalId = proposalId, ParticipantId = actor });
        return proposal;
    }, ct);

    private async Task SetVotesAsync(WishTimeProposal p, long actor, int[]? slots, DateTimeOffset now, CancellationToken ct,
        bool acceptsEnrollment, int[]? originalSlots = null)
    {
        if (slots == null || slots.Length > p.Slots.Length || slots.Distinct().Count() != slots.Length
            || slots.Any(i => i < 0 || i >= p.Slots.Length || p.Slots[i] <= now))
            throw new ArgumentException("Выберите действующие варианты времени.");
        if (originalSlots is not null && (originalSlots.Length > p.Slots.Length ||
            originalSlots.Any(i => i < 0 || i >= p.Slots.Length) || originalSlots.Distinct().Count() != originalSlots.Length))
            throw new ArgumentException("Проверьте исходный выбор времени.");
        var previous = p.Votes.Where(v => v.ParticipantId == actor && p.Slots[v.Slot] > now).ToArray();
        // Apply only edited checkboxes when a Mini App draft spans a Telegram vote.
        var added = slots.Except(previous.Select(v => v.Slot)).Except(originalSlots ?? []).ToArray();
        var removed = previous.Where(v => !slots.Contains(v.Slot) && (originalSlots == null || originalSlots.Contains(v.Slot))).ToArray();
        if (added.Length == 0 && removed.Length == 0) return;
        if (added.Length > 0 && p.AutoEnrollVoters && !acceptsEnrollment)
            throw new ArgumentException("Обновите Mini App и ознакомьтесь с условиями записи перед голосованием.");
        foreach (var vote in removed) p.Votes.Remove(vote);
        foreach (var slot in added) p.Votes.Add(new() { ProposalId = p.Id, ParticipantId = actor, Slot = slot, VotedAt = now });
        WishTimePublication.Request(p);
        var minimum = MinimumFor(p);
        var crossed = added.Where(slot => p.Votes.Count(v => v.Slot == slot) == minimum).ToArray();
        if (crossed.Length == 0) return;
        var host = await db.Participants.Where(x => x.Id == p.HostId && x.DeletedAt == null)
            .Select(x => (long?)x.TelegramUserId).SingleOrDefaultAsync(ct);
        if (host == null) return;
        var notices = new NotificationService(db, clock);
        foreach (var slot in crossed)
            await notices.EnqueueAsync(new(host.Value, NotificationKind.WishTimeThreshold, $"{p.Id:N}:{slot}",
                "Набралось достаточно игроков.", p.CommunityKey, ProposalId: p.Id, ProposalSlot: slot), ct);
    }

    private async Task<WishTimeProposal> LoadAsync(string key, Guid id, long? bggId, CancellationToken ct, bool tracking = true)
    {
        var query = tracking ? db.WishTimeProposals.AsTracking() : db.WishTimeProposals.AsNoTracking();
        return await query.Include(x => x.Votes).ThenInclude(v => v.Participant).SingleOrDefaultAsync(x =>
            x.Id == id && x.CommunityKey == key && (bggId == null || x.BggId == bggId), ct)
            ?? throw new KeyNotFoundException("Предложение не найдено.");
    }

    private static void Close(WishTimeProposal p)
    {
        p.Cancelled = true;
        WishTimePublication.Request(p);
    }

    public async Task<WishTimePage> ListForAdminAsync(string key, long telegramUserId, IAdminAuthorizationService authorization,
        string status, int page, CancellationToken ct)
    {
        await RequireAdminAsync(key, telegramUserId, authorization, ct);
        var binding = await db.OyinQCommunities.AsNoTracking().SingleAsync(x => x.Key == key && x.DeletedAt == null, ct);
        var community = binding.ToBotCommunity();
        RequireClub(community);
        if (status is not ("open" or "finished") || page < 1 || page > int.MaxValue / 20)
            throw new ArgumentException("Проверьте фильтр и номер страницы.");
        var now = clock.GetUtcNow();
        var query = db.WishTimeProposals.AsNoTracking().Where(x => x.CommunityKey == key
            && (!x.Cancelled && x.GatheringId == null && x.ExpiresAt > now) == (status == "open"));
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id)
            .Skip((page - 1) * 20).Take(20).Include(x => x.Votes).ToArrayAsync(ct);
        return new(rows.Select(x => View(x, community, null, admin: true)).ToArray(), total, page);
    }

    public async Task<WishTimeView> ManageAsync(string key, long telegramUserId, IAdminAuthorizationService authorization,
        Guid id, bool retry, CancellationToken ct)
    {
        await RequireAdminAsync(key, telegramUserId, authorization, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var binding = await CommunityMutationLock.AcquireAsync(db, key, ct);
        if (!binding.IsActive || binding.DeletedAt != null) throw new KeyNotFoundException("Клуб недоступен.");
        var community = binding.ToBotCommunity();
        RequireClub(community);
        var proposal = await LoadAsync(key, id, null, ct);
        if (retry) WishTimePublication.Retry(proposal);
        else if (!proposal.Cancelled)
        {
            if (Status(proposal, clock.GetUtcNow()) != "open") throw new InvalidOperationException("Голосование уже закрыто.");
            Close(proposal);
        }
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        publication?.Notify(proposal);
        return View(proposal, community, null, admin: true);
    }

    private static async Task RequireAdminAsync(string key, long telegramUserId, IAdminAuthorizationService authorization, CancellationToken ct)
    {
        if (!await authorization.CanAdministerCommunityAsync(telegramUserId, key, ct))
            throw new UnauthorizedAccessException("Нет доступа к управлению этим сообществом.");
    }

    private async Task<WishTimeView> MutateAsync(BotCommunity community, long actor, Func<BotCommunity, Task<WishTimeProposal>> mutate, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var binding = await CommunityMutationLock.AcquireAsync(db, community.Key, ct);
        if (!binding.IsActive || binding.DeletedAt != null) throw new KeyNotFoundException("Клуб недоступен.");
        var current = binding.ToBotCommunity();
        RequireClub(current);
        await ParticipantWriteStore.RequireActiveAsync(db, actor, ct);
        var proposal = await mutate(current);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        publication?.Notify(proposal);
        if (proposal.AutoEnrollVoters && proposal.HostId == actor)
            return await GetAsync(current, actor, proposal.Id, ct);
        return View(proposal, current, actor);
    }

    private static string Status(WishTimeProposal p, DateTimeOffset now) => p.GatheringId.HasValue ? "published"
        : p.Cancelled ? "cancelled" : p.ExpiresAt <= now ? "expired" : "open";

    private static int DefaultMinimum(string snapshot)
    {
        var game = ClubCollectionSerializer.Deserialize(snapshot).Games.Single();
        return PlayerCountRange.Normalize(game.MinPlayers, game.MaxPlayers).Minimum;
    }

    public static int MinimumFor(WishTimeProposal p) => p.MinimumPlayers ?? DefaultMinimum(p.SnapshotJson);

    private WishTimeView View(WishTimeProposal p, BotCommunity community, long? actor, bool admin = false)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(community.TimeZoneId);
        var game = ClubCollectionSerializer.Deserialize(p.SnapshotJson).Games.Single();
        var status = Status(p, clock.GetUtcNow());
        return new(p.Id, p.BggId, game.Name, game, status, (admin || p.HostId == actor) && status == "open", p.GatheringId,
            p.Slots.Select((s, i) => new WishTimeSlot(i, TimeZoneInfo.ConvertTime(s, zone).ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture),
                s, p.Votes.Count(v => v.Slot == i), p.Votes.Any(v => v.Slot == i && v.ParticipantId == actor),
                p.AutoEnrollVoters && p.HostId == actor && status == "open" ? WishTimeRoster.VotesFor(p, i)
                    .Select(v => RosterName(v.Participant, v.ParticipantId == actor)).ToArray() : null)).ToArray(),
            p.MinimumPlayers ?? PlayerCountRange.Normalize(game.MinPlayers, game.MaxPlayers).Minimum, p.Comment,
            p.PublicationStatus.ToString(), admin && p.PublicationStatus == GatheringPublicationStatus.Failed, p.AutoEnrollVoters);
    }

    private static WishTimeVoter RosterName(Participant participant, bool isOrganizer)
    {
        var name = ParticipantPresentation.GetDisplayName(participant);
        // This projection shares a display name and an opaque selection ID, never a Telegram contact.
        if (name == participant.TelegramUserId.ToString(CultureInfo.InvariantCulture)) name = "Участник";
        return new(participant.PublicId, name, isOrganizer);
    }

    private static void RequireClub(BotCommunity community)
    {
        if (community.Mode != BotMode.Club) throw new InvalidOperationException("Предложения времени доступны только в клубе.");
    }

    internal static async Task<WishTimeProposal> RequireHostProposalAsync(AppDbContext db, Guid id, BotCommunity community,
        long actor, CreateGatheringCommand command, CancellationToken ct, bool tracking = true)
    {
        RequireClub(community);
        if (command.GameSource != "demand" || command.CopyFromPublicId.HasValue || command.AddToCollection)
            throw new ArgumentException("Используйте игру из предложения.");
        var query = tracking ? db.WishTimeProposals.AsTracking() : db.WishTimeProposals.AsNoTracking();
        var proposal = await query.SingleOrDefaultAsync(x => x.Id == id && x.CommunityKey == community.Key && x.BggId == command.BggId, ct)
            ?? throw new KeyNotFoundException("Предложение не найдено.");
        if (proposal.HostId != actor) throw new UnauthorizedAccessException("Создать сбор может только автор предложения.");
        if (!proposal.Slots.Contains(command.StartsAt)) throw new ArgumentException("Выберите время из предложения.");
        return proposal;
    }
}
