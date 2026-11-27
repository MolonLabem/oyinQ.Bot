using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using oyinQ.Bot.Data;
using oyinQ.Bot.Data.Entities;

namespace oyinQ.Bot.Features.Gatherings;

public sealed record RecruitmentState(int Priority, string Text, int FreeSeats, bool BelowDesired);

public static class GatheringRecruitment
{
    public static RecruitmentState Describe(GameGathering g, bool forAnnouncement = false)
    {
        var occupied = GatheringCapacity.OccupiedSeats(g);
        var free = Math.Max(0, g.MaximumPlayers - occupied);
        var minimum = g.MinimumPlayers - occupied;
        var desired = g.DesiredPlayers - occupied;
        return minimum > 0 ? new(0, forAnnouncement ? Remaining("До минимума", minimum) : $"Нужен +{minimum}", free, true)
            : desired > 0 ? new(1, forAnnouncement ? Remaining("До желаемого состава", desired) : $"Набрано · +{desired} до оптимального", free, true)
            : free > 0 ? new(2, $"Есть {free} {Plural(free, "место", "места", "мест")}", free, false)
            : new(3, "Состав набран", 0, false);
    }

    private static string Remaining(string target, int count) => $"{target} — ещё {count} {Plural(count, "игрок", "игрока", "игроков")}.";

    private static bool IsOne(int count) => count % 10 == 1 && count % 100 != 11;
    private static string Plural(int count, string one, string few, string many) =>
        count % 100 is >= 11 and <= 14 ? many : IsOne(count) ? one : count % 10 is >= 2 and <= 4 ? few : many;

    // One expression supplies both SQL candidate selection and in-memory eligibility.
    public static Expression<Func<GameGathering, bool>> CandidatePredicate(DateTimeOffset now, bool includeAllUpcoming = false) =>
        g => g.StartsAtUtc > now && (includeAllUpcoming || g.StartsAtUtc <= now.AddHours(36))
            && (g.Status == GatheringStatus.Recruiting || g.Status == GatheringStatus.Ready);

    public static Task<GameGathering[]> LoadCandidatesAsync(AppDbContext db, string key, DateTimeOffset now,
        bool includeAllUpcoming, CancellationToken ct) =>
        db.GameGatherings.AsNoTracking().Include(x => x.Participants).Include(x => x.Guests)
            .Where(x => x.CommunityKey == key).Where(CandidatePredicate(now, includeAllUpcoming)).ToArrayAsync(ct);

    public static bool IsRelevant(GameGathering g, DateTimeOffset now, bool includeAllUpcoming = false) =>
        CandidatePredicate(now, includeAllUpcoming).Compile()(g) && Describe(g).FreeSeats > 0;

    public static bool CanRequest(GameGathering g, long participantId, DateTimeOffset now) =>
        g.OrganizerParticipantId == participantId && IsRelevant(g, now) && Describe(g).BelowDesired;

    public static IReadOnlyList<GameGathering> Rank(IEnumerable<GameGathering> values, DateTimeOffset now, bool includeAllUpcoming = false) =>
        values.Where(CandidatePredicate(now, includeAllUpcoming).Compile()).Where(g => Describe(g).FreeSeats > 0).OrderBy(g => Describe(g).Priority)
            .ThenBy(g => g.StartsAtUtc).ThenBy(g => g.Id).ToArray();
}
