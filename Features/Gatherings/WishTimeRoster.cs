using Microsoft.EntityFrameworkCore;
using oyinQ.Bot.Data;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Communities;

namespace oyinQ.Bot.Features.Gatherings;

public sealed class WishTimeRosterChangedException(Guid[]? unavailableVoterIds = null) : InvalidOperationException(
    unavailableVoterIds is { Length: > 0 } ? "Часть проголосовавших вышла из клуба. Проверьте обновлённый состав и создайте сбор ещё раз."
        : "Голоса изменились. Проверьте обновлённый состав и создайте сбор ещё раз.")
{
    public Guid[] UnavailableVoterIds { get; } = unavailableVoterIds ?? [];
}

internal static class WishTimeRoster
{
    internal static IOrderedEnumerable<WishTimeVote> VotesFor(WishTimeProposal proposal, int slot) =>
        proposal.Votes.Where(v => v.Slot == slot && v.VotedAt.HasValue && v.Participant.DeletedAt == null)
            .OrderBy(v => v.VotedAt).ThenBy(v => v.ParticipantId);

    private static IQueryable<WishTimeVote> Candidates(AppDbContext db, WishTimeProposal p, DateTimeOffset start)
    {
        var slot = Array.IndexOf(p.Slots, start);
        return db.WishTimeVotes.AsNoTracking().Where(v => v.ProposalId == p.Id && v.Slot == slot
            && v.ParticipantId != p.HostId && v.Participant.DeletedAt == null && v.VotedAt.HasValue);
    }

    internal static async Task<Dictionary<long, bool>> CheckMembershipAsync(AppDbContext db, WishTimeProposal p,
        DateTimeOffset start, long chatId, ICommunityMembershipVerifier? membership, CancellationToken ct)
    {
        var voters = await Candidates(db, p, start).Select(v => new { v.ParticipantId, v.Participant.TelegramUserId }).ToArrayAsync(ct);
        var members = new Dictionary<long, bool>();
        foreach (var voter in voters)
        {
            if (membership is null) throw new InvalidOperationException("Не удалось проверить участие в клубе.");
            members.Add(voter.ParticipantId, await membership.IsMemberAsync(chatId, voter.TelegramUserId, ct));
        }
        return members;
    }

    internal static async Task EnrollAsync(AppDbContext db, WishTimeProposal proposal, GameGathering gathering,
        IReadOnlyCollection<Guid>? preferred, IReadOnlyDictionary<long, bool> membership, CancellationToken ct)
    {
        // Re-read under CommunityMutationLock, also held by voting, conversion and erasure.
        var votes = await Candidates(db, proposal, gathering.StartsAtUtc).OrderBy(v => v.VotedAt).ThenBy(v => v.ParticipantId)
            .Select(v => new { v.ParticipantId, v.Participant.PublicId, VotedAt = v.VotedAt!.Value }).ToArrayAsync(ct);
        var priority = preferred?.ToHashSet() ?? [];
        if (preferred != null && (priority.Count != preferred.Count || priority.Count >= gathering.MaximumPlayers))
            throw new ArgumentException("Выберите игроков в пределах свободных мест за столом.");
        if (!priority.IsSubsetOf(votes.Select(v => v.PublicId)) || votes.Any(v => !membership.ContainsKey(v.ParticipantId)))
            throw new WishTimeRosterChangedException();
        var eligible = votes.Where(v => membership[v.ParticipantId]).ToArray();
        var departed = votes.Where(v => !membership[v.ParticipantId]).Select(v => v.PublicId).ToArray();
        if (priority.Overlaps(departed)) throw new WishTimeRosterChangedException(departed);
        if (preferred != null && priority.Count != Math.Min(gathering.MaximumPlayers - 1, eligible.Length))
            throw new WishTimeRosterChangedException();
        foreach (var voter in eligible.OrderByDescending(v => priority.Contains(v.PublicId)))
            GatheringRules.Join(gathering, voter.ParticipantId, voter.VotedAt);
        GatheringCapacity.SynchronizeScheduledStatus(gathering);
    }
}
