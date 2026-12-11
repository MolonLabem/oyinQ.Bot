using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using oyinQ.Bot.Data;
using oyinQ.Bot.Data.Entities;

namespace oyinQ.Bot.Features.Gatherings;

public sealed record RecruitmentState(int Priority, string Text, int FreeSeats, bool BelowDesired);

public static class GatheringRecruitment
{
    private enum Wording { Compact, AlongsideStatus, Invitation, TelegramStatus }

    public static RecruitmentState Describe(GameGathering g, bool forAnnouncement = false) =>
        Describe(g, forAnnouncement ? Wording.Invitation : Wording.Compact);

    internal static RecruitmentState DescribeAlongsideStatus(GameGathering gathering) =>
        Describe(gathering, Wording.AlongsideStatus);

    private static RecruitmentState Describe(GameGathering g, Wording wording)
    {
        var occupied = GatheringCapacity.OccupiedSeats(g);
        var free = Math.Max(0, g.MaximumPlayers - occupied);
        var minimum = g.MinimumPlayers - occupied;
        var desired = g.DesiredPlayers - occupied;
        if (minimum > 0)
        {
            var invitation = $"Для старта {(IsOne(minimum) ? "нужен" : "нужны")} ещё {minimum} {Plural(minimum, "игрок", "игрока", "игроков")}";
            var text = wording switch
            {
                Wording.TelegramStatus => $"🔴 {invitation}",
                Wording.Invitation => invitation + ".",
                _ => $"Нужен +{minimum}"
            };
            return new(0, text, free, true);
        }
        if (desired > 0)
        {
            var invitation = $"Ищем ещё {desired} {(IsOne(desired) ? "игрока" : "игроков")}";
            var text = wording switch
            {
                Wording.TelegramStatus => $"🟡 {invitation}",
                Wording.Invitation => $"Минимум набран. {invitation}.",
                Wording.AlongsideStatus => $"+{desired} до оптимального",
                _ => $"Набрано · +{desired} до оптимального"
            };
            return new(1, text, free, true);
        }
        if (free == 0) return new(3, wording == Wording.TelegramStatus ? "✅ Состав набран" : "Состав набран", 0, false);
        var places = $"{free} {Plural(free, "место", "места", "мест")}";
        return new(2, wording == Wording.TelegramStatus ? $"🟢 Состав набран, есть ещё {places}" : $"Есть {places}", free, false);
    }

    internal static string TelegramStatus(GameGathering gathering)
    {
        if (gathering.Status == GatheringStatus.Cancelled) return "❌ Сбор отменён";
        if (gathering.Status == GatheringStatus.Completed) return "🏁 Сбор завершён";
        if (gathering.Status == GatheringStatus.Closed) return "🔒 Запись закрыта";
        return Describe(gathering, Wording.TelegramStatus).Text;
    }

    private static bool IsOne(int count) => count % 10 == 1 && count % 100 != 11;
    private static string Plural(int count, string one, string few, string many) =>
        count % 100 is >= 11 and <= 14 ? many : IsOne(count) ? one : count % 10 is >= 2 and <= 4 ? few : many;

    // One expression supplies both SQL candidate selection and in-memory eligibility.
    public static Expression<Func<GameGathering, bool>> CandidatePredicate(DateTimeOffset now, bool includeAllUpcoming = false,
        RecruitmentWeekend? weekend = null)
    {
        var start = weekend?.Start;
        var end = weekend?.End;
        var unrestrictedHorizon = includeAllUpcoming || weekend.HasValue;
        return g => g.StartsAtUtc > now && (unrestrictedHorizon || g.StartsAtUtc <= now.AddHours(36))
            && (start == null || g.StartsAtUtc >= start) && (end == null || g.StartsAtUtc < end)
            && (g.Status == GatheringStatus.Recruiting || g.Status == GatheringStatus.Ready);
    }

    public static Task<GameGathering[]> LoadCandidatesAsync(AppDbContext db, string key, DateTimeOffset now,
        bool includeAllUpcoming, CancellationToken ct, RecruitmentWeekend? weekend = null) =>
        db.GameGatherings.AsNoTracking().Include(x => x.Participants).Include(x => x.Guests)
            .Where(x => x.CommunityKey == key).Where(CandidatePredicate(now, includeAllUpcoming, weekend)).ToArrayAsync(ct);

    public static bool IsRelevant(GameGathering g, DateTimeOffset now, bool includeAllUpcoming = false) =>
        CandidatePredicate(now, includeAllUpcoming).Compile()(g) && Describe(g).FreeSeats > 0;

    public static bool CanRequest(GameGathering g, long participantId, DateTimeOffset now) =>
        g.OrganizerParticipantId == participantId && IsRelevant(g, now) && Describe(g).BelowDesired;

    public static IReadOnlyList<GameGathering> Rank(IEnumerable<GameGathering> values, DateTimeOffset now, bool includeAllUpcoming = false,
        RecruitmentWeekend? weekend = null) =>
        values.Where(CandidatePredicate(now, includeAllUpcoming, weekend).Compile()).Where(g => Describe(g).FreeSeats > 0).OrderBy(g => Describe(g).Priority)
            .ThenBy(g => g.StartsAtUtc).ThenBy(g => g.Id).ToArray();
}
