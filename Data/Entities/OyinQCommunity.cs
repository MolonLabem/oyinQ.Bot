using oyinQ.Bot.Common.Options;

namespace oyinQ.Bot.Data.Entities;

public sealed class OyinQCommunity
{
    public string Key { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public long TelegramChatId { get; set; }
    public BotMode Mode { get; set; }
    public string TimeZoneId { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
    public int RecruitmentCooldownHours { get; set; } = 4;
    public DayOfWeek WeeklyDigestDay { get; set; } = DayOfWeek.Friday;
    public int WeeklyDigestMinute { get; set; } = 18 * 60;
    // Null disables the schedule. Otherwise this is the next planner wake-up, including cooldown deferrals.
    public DateTimeOffset? NextWeeklyDigestAt { get; set; }
    public bool AutoRecruitmentEnabled { get; set; } = true;
    public int AutoRecruitmentLeadHours { get; set; } = 12;
    // null follows gathering publications, zero selects General, positive values identify a forum topic.
    public int? RecruitmentTopicOverride { get; set; }
    public DateTimeOffset? LastRecruitmentDigestAt { get; set; }
    public int? PostingMessageThreadId { get; set; }
    public int? ManagedMessageThreadId { get; set; }
    public DateTimeOffset? TopicReleasedAt { get; set; }
    public DateTimeOffset? PostingTopicInvalidatedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public Club? Club { get; set; }
    public Camp? Camp { get; set; }
    public ICollection<GameGathering> Gatherings { get; set; } = [];
    public ICollection<ChatAdminPermission> AdminPermissions { get; set; } = [];

    public BotCommunity ToBotCommunity() =>
        new(Key, Name, TelegramChatId, Mode, TimeZoneId, Camp?.StartDate, Camp?.EndDate, Camp?.StartsAtUtc, Camp?.EndsAtUtc);
}
