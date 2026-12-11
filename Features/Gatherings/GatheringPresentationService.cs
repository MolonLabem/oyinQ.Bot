using System.Globalization;
using oyinQ.Bot.Features.Catalog;
using oyinQ.Bot.Features.Collections;
using oyinQ.Bot.Common.Options;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Integrations.Telegram;
using oyinQ.Bot.Integrations.BoardGameGeek;

namespace oyinQ.Bot.Features.Gatherings;

public sealed record GatheringCardPresentation(
    Guid PublicId,
    string GameName,
    string? ImageUrl,
    string? Description,
    string OrganizerName,
    bool CanTeachRules,
    string RulesText,
    string LocalDateTime,
    int OccupiedSeats,
    int MaximumPlayers,
    string StatusText,
    string? TypeName,
    long? BggId,
    string? BggUrl, RecruitmentState? Recruitment = null, string? CancellationReason = null, ComplexityInfo? ComplexityInfo = null,
    int? MinPlayTimeMinutes = null, int? MaxPlayTimeMinutes = null, string? BoxWarning = null);

public sealed record GatheringDetailPresentation(
    Guid PublicId,
    string GameName,
    string? ImageUrl,
    string? Description,
    bool CanTeachRules,
    string RulesText,
    string OrganizerName,
    string LocalDateTime,
    int OccupiedSeats,
    IReadOnlyList<string> Expansions,
    string StatusText,
    string? TypeName,
    IReadOnlyList<string> TypeNames,
    IReadOnlyList<string> CategoryNames,
    IReadOnlyList<string> MechanicNames,
    long? BggId,
    string? BggUrl, RecruitmentState? Recruitment = null, string? CancellationReason = null, ComplexityInfo? ComplexityInfo = null,
    int? MinPlayTimeMinutes = null, int? MaxPlayTimeMinutes = null);

public sealed record GatheringParticipationPresentation(string Status, int? WaitlistPosition);

public sealed record ProfileGatheringPresentation(Guid PublicId, string CommunityKey, string CommunityName,
    BotMode CommunityMode, string GameName, DateTimeOffset StartsAtUtc, string LocalDate,
    string LocalTime, string LocalDateTime, bool IsOrganizer, DateTimeOffset? EstimatedEndsAtUtc = null,
    int? WaitlistPosition = null, string Progress = "upcoming");

public sealed class GatheringPresentationService
{
    private const int CardDescriptionLength = 120;
    private static readonly CultureInfo RussianCulture = CultureInfo.GetCultureInfo("ru-RU");

    public GatheringCardPresentation BuildCard(GameGathering gathering, BotCommunity community, GameProviderResponse? provider = null)
    {
        var game = ResolveSnapshot(gathering);
        var metadata = Features.Collections.BggTaxonomyCatalog.Present(game);
        return new(
            gathering.PublicId,
            game.Name,
            game.ThumbnailImageUrl ?? game.ImageUrl,
            Truncate(gathering.Description, CardDescriptionLength),
            GatheringParticipantNames.GetDisplayName(gathering, gathering.OrganizerParticipant),
            gathering.CanTeachRules,
            RulesText(gathering.CanTeachRules),
            FormatLocalDateTime(gathering.StartsAtUtc, community.TimeZoneId),
            GatheringCapacity.OccupiedSeats(gathering),
            gathering.MaximumPlayers,
            StatusText(gathering),
            metadata.TypeNames.FirstOrDefault(),
            game.BggId,
            BggGameUrl.FromId(game.BggId), Recruitment(gathering),
            gathering.Status == GatheringStatus.Cancelled ? gathering.CancellationReason : null, GameComplexityPresentation.Present(game),
            game.MinPlayTimeMinutes, game.MaxPlayTimeMinutes,
            community.Mode == BotMode.Camp && !GatheringLifecycle.IsTerminal(gathering.Status) ? provider?.Warning : null);
    }

    public GatheringDetailPresentation BuildDetails(GameGathering gathering, BotCommunity community)
    {
        var game = ResolveSnapshot(gathering);
        var metadata = Features.Collections.BggTaxonomyCatalog.Present(game);
        return new(
            gathering.PublicId,
            game.Name,
            game.ImageUrl ?? game.ThumbnailImageUrl,
            gathering.Description,
            gathering.CanTeachRules,
            RulesText(gathering.CanTeachRules),
            GatheringParticipantNames.GetDisplayName(gathering, gathering.OrganizerParticipant),
            FormatLocalDateTime(gathering.StartsAtUtc, community.TimeZoneId),
            GatheringCapacity.OccupiedSeats(gathering),
            gathering.Expansions.OrderBy(value => value.Name).Select(value => value.Name).ToArray(),
            StatusText(gathering),
            metadata.TypeNames.FirstOrDefault(),
            metadata.TypeNames,
            metadata.CategoryNames,
            metadata.MechanicNames,
            game.BggId,
            BggGameUrl.FromId(game.BggId), Recruitment(gathering),
            gathering.Status == GatheringStatus.Cancelled ? gathering.CancellationReason : null, GameComplexityPresentation.Present(game),
            game.MinPlayTimeMinutes, game.MaxPlayTimeMinutes);
    }

    public GatheringAnnouncement BuildTelegramAnnouncement(GameGathering gathering, BotCommunity community,
        GameProviderResponse? provider = null, string? gameDescription = null) =>
        GatheringAnnouncement.Build(gathering, ResolveSnapshot(gathering), community, provider, gameDescription);

    public ProfileGatheringPresentation BuildProfileSchedule(GameGathering gathering, BotCommunity community,
        long participantId, DateTimeOffset? now = null)
    {
        var game = ResolveSnapshot(gathering);
        var local = TimeZoneInfo.ConvertTime(gathering.StartsAtUtc,
            TimeZoneInfo.FindSystemTimeZoneById(community.TimeZoneId));
        return new(gathering.PublicId, community.Key, community.Name, community.Mode, game.Name,
            gathering.StartsAtUtc, local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            local.ToString("HH:mm", CultureInfo.InvariantCulture),
            FormatLocalDateTime(gathering.StartsAtUtc, community.TimeZoneId),
            gathering.OrganizerParticipantId == participantId, GatheringPlayTiming.EstimatedEnd(gathering),
            BuildParticipation(gathering, participantId).WaitlistPosition,
            now is null || gathering.StartsAtUtc > now ? "upcoming"
                : "started");
    }

    private static GatheringGameSnapshot ResolveSnapshot(GameGathering gathering)
        => GatheringGameSnapshotSerializer.Deserialize(gathering.GameSnapshotJson);

    private static string RulesText(bool canTeachRules) =>
        canTeachRules ? "Правила объясню" : string.Empty;

    public static GatheringParticipationPresentation BuildParticipation(GameGathering gathering, long participantId)
    {
        if (gathering.OrganizerParticipantId == participantId) return new("Organizer", null);
        var member = gathering.Participants.SingleOrDefault(x => x.ParticipantId == participantId);
        var position = member?.Status == GatheringParticipationStatus.Waitlisted
            ? gathering.Participants.Where(x => x.Status == GatheringParticipationStatus.Waitlisted)
                .OrderBy(x => x.JoinedAt).ThenBy(x => x.Id).Select((x, index) => new { x.ParticipantId, Position = index + 1 })
                .Single(x => x.ParticipantId == participantId).Position : (int?)null;
        return new(member?.Status.ToString() ?? "None", position);
    }

    private static RecruitmentState? Recruitment(GameGathering gathering) =>
        gathering.Status is GatheringStatus.Recruiting or GatheringStatus.Ready or GatheringStatus.Full
            ? GatheringRecruitment.DescribeAlongsideStatus(gathering) : null;

    public static string FormatLocalDateTime(DateTimeOffset startsAtUtc, string timeZoneId)
    {
        var local = TimeZoneInfo.ConvertTime(startsAtUtc, TimeZoneInfo.FindSystemTimeZoneById(timeZoneId));
        return local.ToString("ddd, d MMMM, HH:mm", RussianCulture);
    }

    private static string StatusText(GameGathering gathering) => gathering.Status switch
    {
        GatheringStatus.Recruiting => $"🟡 {GatheringRecruitment.Describe(gathering).Text}",
        GatheringStatus.Ready => "✅ Набрано · есть места",
        GatheringStatus.Full => "⏳ Мест нет · можно в очередь",
        GatheringStatus.Closed => "🔒 Запись закрыта",
        GatheringStatus.Completed => "Запись завершена",
        GatheringStatus.Cancelled => "❌ Сбор отменён",
        _ => "Статус неизвестен"
    };

    internal static string? Truncate(string? value, int maximumLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (value.Length <= maximumLength) return value;
        var end = maximumLength - 1;
        if (end > 0 && char.IsHighSurrogate(value[end - 1])) end--;
        return string.Concat(value.AsSpan(0, end).TrimEnd(), "…");
    }
}
