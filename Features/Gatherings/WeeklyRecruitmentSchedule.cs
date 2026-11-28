namespace oyinQ.Bot.Features.Gatherings;

public sealed record WeeklyDigestSettings(bool Enabled, DayOfWeek Day, int Minute);

public readonly record struct RecruitmentWeekend(DateOnly Saturday, DateTimeOffset Start, DateTimeOffset End)
{
    public static RecruitmentWeekend For(DateOnly saturday, TimeZoneInfo zone) =>
        new(saturday, WeeklyRecruitmentSchedule.At(saturday, 0, zone), WeeklyRecruitmentSchedule.At(saturday.AddDays(2), 0, zone));
}

internal readonly record struct WeeklyRecruitmentSchedule(DateOnly Monday, DayOfWeek Day, int Minute, TimeZoneInfo Zone)
{
    public static WeeklyRecruitmentSchedule For(DateTimeOffset now, string zoneId, DayOfWeek day, int minute)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId);
        var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        return new(date.AddDays(-DaysAfterMonday(date.DayOfWeek)), day, minute, zone);
    }

    public RecruitmentWeekend Weekend => RecruitmentWeekend.For(Monday.AddDays(5), Zone);
    public DateTimeOffset Due => At(Monday.AddDays(DaysAfterMonday(Day)), Minute, Zone);
    public DateTimeOffset NextWeek => At(Monday.AddDays(7 + DaysAfterMonday(Day)), Minute, Zone);
    private static int DaysAfterMonday(DayOfWeek day) => ((int)day + 6) % 7;

    internal static DateTimeOffset At(DateOnly date, int minute, TimeZoneInfo zone)
    {
        var local = date.ToDateTime(TimeOnly.MinValue).AddMinutes(minute);
        // Recurring wall times move to the first valid minute in a gap and fire once at the first occurrence in a fold.
        while (zone.IsInvalidTime(local)) local = local.AddMinutes(1);
        var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }
}
