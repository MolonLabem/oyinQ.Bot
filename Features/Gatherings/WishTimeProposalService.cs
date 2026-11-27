using System.Globalization;
using Microsoft.EntityFrameworkCore;
using oyinQ.Bot.Common.Options;
using oyinQ.Bot.Data;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Collections;
using oyinQ.Bot.Features.Communities;
using oyinQ.Bot.Integrations.Telegram;

namespace oyinQ.Bot.Features.Gatherings;

public sealed record WishTimeSlot(int Index, string StartsAtLocal, DateTimeOffset StartsAtUtc, int VoteCount, bool Voted);
public sealed record WishTimeView(Guid Id, long BggId, string Title, ClubCollectionGame Game, string Status,
    bool CanManage, Guid? GatheringId, WishTimeSlot[] Slots);

public sealed class WishTimeProposalService(AppDbContext db, TimeProvider clock)
{
    public async Task<WishTimeView[]> ListAsync(BotCommunity community, long actor, long? bggId, CancellationToken ct)
    {
        RequireClub(community);
        var query = db.WishTimeProposals.AsNoTracking().Include(x => x.Votes)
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

    public Task<WishTimeView> CreateAsync(BotCommunity community, long actor, long bggId, string[]? local, CancellationToken ct) =>
        MutateAsync(community, actor, async current =>
        {
            if (local is not { Length: 2 or 3 }) throw new ArgumentException("Укажите два или три варианта времени.");
            var slots = local.Select(x => CommunityTime.ParseLocal(x, current.TimeZoneId)).ToArray();
            if (slots.Distinct().Count() != slots.Length || slots.Any(x => x <= clock.GetUtcNow()))
                throw new ArgumentException("Выберите разные варианты времени в будущем.");
            var now = clock.GetUtcNow();
            var active = await db.WishTimeProposals.Include(x => x.Votes).Where(x => x.CommunityKey == current.Key
                && x.BggId == bggId && x.HostId == actor && !x.Cancelled && x.GatheringId == null && x.ExpiresAt > now)
                .FirstOrDefaultAsync(ct);
            if (active != null)
            {
                if (active.Slots.SequenceEqual(slots)) return active;
                throw new InvalidOperationException("У вас уже есть открытое предложение для этой игры.");
            }
            var snapshot = await db.GameWishes.Where(x => x.CommunityKey == current.Key && x.BggId == bggId)
                .OrderByDescending(x => x.CreatedAt).ThenBy(x => x.ParticipantId).Select(x => x.SnapshotJson).FirstOrDefaultAsync(ct)
                ?? throw new KeyNotFoundException("В клубе нет хотелки с этой игрой.");
            var proposal = new WishTimeProposal { CommunityKey = current.Key, HostId = actor, BggId = bggId,
                ExpiresAt = slots.Max(), CreatedAt = clock.GetUtcNow(), Slots = slots, SnapshotJson = snapshot };
            db.Add(proposal);
            return proposal;
        }, ct);

    public Task<WishTimeView> UpdateAsync(BotCommunity community, long actor, long bggId, Guid id, bool cancel, int[]? slots, CancellationToken ct) =>
        MutateAsync(community, actor, async current =>
        {
            var proposal = await db.WishTimeProposals.Include(x => x.Votes).SingleOrDefaultAsync(x =>
                x.Id == id && x.CommunityKey == current.Key && x.BggId == bggId, ct)
                ?? throw new KeyNotFoundException("Предложение не найдено.");
            var now = clock.GetUtcNow();
            if (cancel && proposal.HostId != actor) throw new UnauthorizedAccessException("Закрыть предложение может только его автор.");
            if (cancel && proposal.Cancelled) return proposal;
            if (Status(proposal, now) != "open") throw new InvalidOperationException("Предложение уже закрыто.");
            if (cancel) proposal.Cancelled = true;
            else
            {
                if (slots == null || slots.Length > proposal.Slots.Length || slots.Distinct().Count() != slots.Length
                    || slots.Any(i => i < 0 || i >= proposal.Slots.Length || proposal.Slots[i] <= now))
                    throw new ArgumentException("Выберите действующие варианты времени.");
                foreach (var vote in proposal.Votes.Where(x => x.ParticipantId == actor && proposal.Slots[x.Slot] > now && !slots.Contains(x.Slot)).ToArray())
                    proposal.Votes.Remove(vote);
                foreach (var slot in slots.Where(i => !proposal.Votes.Any(v => v.ParticipantId == actor && v.Slot == i)))
                    proposal.Votes.Add(new() { ProposalId = id, ParticipantId = actor, Slot = slot });
            }
            return proposal;
        }, ct);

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
        return View(proposal, current, actor);
    }

    private static string Status(WishTimeProposal p, DateTimeOffset now) => p.GatheringId.HasValue ? "published"
        : p.Cancelled ? "cancelled" : p.ExpiresAt <= now ? "expired" : "open";

    private WishTimeView View(WishTimeProposal p, BotCommunity community, long actor)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(community.TimeZoneId);
        var game = ClubCollectionSerializer.Deserialize(p.SnapshotJson).Games.Single();
        var status = Status(p, clock.GetUtcNow());
        return new(p.Id, p.BggId, game.Name, game, status, p.HostId == actor && status == "open", p.GatheringId,
            p.Slots.Select((s, i) => new WishTimeSlot(i, TimeZoneInfo.ConvertTime(s, zone).ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture),
                s, p.Votes.Count(v => v.Slot == i), p.Votes.Any(v => v.Slot == i && v.ParticipantId == actor))).ToArray());
    }

    private static void RequireClub(BotCommunity community)
    {
        if (community.Mode != BotMode.Club) throw new InvalidOperationException("Предложения времени доступны только в клубе.");
    }

    internal static async Task<ClubCollectionGame> ReadGameAsync(AppDbContext db, BotCommunity community, long actor, Guid id,
        CreateGatheringCommand command, CancellationToken ct)
    {
        var proposal = await RequireHostProposalAsync(db, id, community, actor, command, ct, tracking: false);
        return ClubCollectionSerializer.Deserialize(proposal.SnapshotJson).Games.Single();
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
