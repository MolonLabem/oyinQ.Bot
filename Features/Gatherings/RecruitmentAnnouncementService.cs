using Microsoft.EntityFrameworkCore;
using oyinQ.Bot.Common.Options;
using oyinQ.Bot.Data;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Communities;
using oyinQ.Bot.Integrations.Telegram;
using Telegram.Bot.Types.ReplyMarkups;

namespace oyinQ.Bot.Features.Gatherings;

public sealed record RecruitmentAnnouncementSettings(bool Enabled, int LeadHours, int? TopicOverride);
public sealed record AnnouncementPreview(Guid Id, string Name, string Date, string Text);
public sealed record AnnouncementHistory(Guid GatheringId, string Name, string Date, string State, bool Manual, string? Error, bool CanRetry);
public sealed record AnnouncementTopic(int Id, string Name);
public sealed record RecruitmentAnnouncementOverview(RecruitmentAnnouncementSettings Settings, string Destination,
    bool IsForum, AnnouncementTopic[] Topics, AnnouncementPreview[] Games, bool MoreGames,
    AnnouncementHistory[] History, bool MoreHistory, bool TopicBound = false);

public sealed class RecruitmentAnnouncementService(AppDbContext db, TimeProvider clock)
{
    private IQueryable<GameGathering> Candidates(DateTimeOffset now, bool automatic)
    {
        var query = GatheringCapacity.BelowDesired(db.GameGatherings.AsNoTracking()
            .Where(GatheringRecruitment.CandidatePredicate(now, includeAllUpcoming: true)))
            .Where(g => g.Community.IsActive && g.Community.DeletedAt == null &&
                (g.Community.Mode == BotMode.Club || (g.Community.Camp!.Status == CampStatus.Active
                    && (g.Community.Camp.EndsAtUtc == null || now < g.Community.Camp.EndsAtUtc)))
                && !db.RemovedTelegramChats.Any(chat => chat.TelegramChatId == g.Community.TelegramChatId));
        if (automatic)
            query = query.Where(g => g.Community.AutoRecruitmentEnabled
                && g.StartsAtUtc <= now.AddHours(g.Community.AutoRecruitmentLeadHours)
                && (g.CreatedAt.AddHours(g.Community.AutoRecruitmentLeadHours) <= g.StartsAtUtc
                    || (g.PublicationStatus == GatheringPublicationStatus.Failed && g.TelegramMessageId == null))
                && !db.RecruitmentDigests.Any(r => r.GatheringId == g.Id && r.ExplicitAnnouncement &&
                    (r.State == RecruitmentDigestState.Pending || r.State == RecruitmentDigestState.Preparing
                    || r.State == RecruitmentDigestState.Delivering || r.State == RecruitmentDigestState.DeliveryUnknown)));
        return query;
    }

    public async Task PlanDueAsync(CancellationToken ct)
    {
        var minimumReached = GatheringCapacity.MinimumReached(db.GameGatherings);
        var due = await Candidates(clock.GetUtcNow(), true)
            .Where(g => !db.RecruitmentDigests.Any(r => r.GatheringId == g.Id && !r.ExplicitAnnouncement && r.State != RecruitmentDigestState.Expired))
            .OrderBy(g => minimumReached.Any(reached => reached.Id == g.Id)).ThenBy(g => g.StartsAtUtc).ThenBy(g => g.Id)
            .Select(g => new { g.CommunityKey, g.Id }).Take(24).ToArrayAsync(ct);
        foreach (var group in due.GroupBy(x => x.CommunityKey))
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            await CommunityMutationLock.AcquireAsync(db, group.Key, ct);
            var ids = group.Select(x => x.Id).ToArray();
            var current = await Candidates(clock.GetUtcNow(), true).Where(g => ids.Contains(g.Id)).Select(g => g.Id).ToArrayAsync(ct);
            var existing = await db.RecruitmentDigests.Where(r => !r.ExplicitAnnouncement && r.GatheringId != null && ids.Contains(r.GatheringId.Value))
                .ToDictionaryAsync(r => r.GatheringId!.Value, ct);
            foreach (var id in current)
            {
                existing.TryGetValue(id, out var row);
                if (row != null && row.State != RecruitmentDigestState.Expired) continue;
                Queue(row, group.Key, id, false);
            }
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
    }

    private void Queue(RecruitmentDigest? row, string key, long id, bool manual)
    {
        if (row == null)
        {
            row = new RecruitmentDigest { CommunityKey = key, GatheringId = id };
            db.RecruitmentDigests.Add(row);
        }
        row.State = RecruitmentDigestState.Pending;
        row.RequestedAt = clock.GetUtcNow();
        row.ExplicitAnnouncement = manual;
        row.Error = null;
        row.AttemptId = null;
        row.LeaseExpiresAt = null;
    }

    public async Task<RecruitmentRequestResult> RequestAsync(string key, Guid publicId, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var community = await CommunityMutationLock.AcquireAsync(db, key, ct);
        var g = await Candidates(clock.GetUtcNow(), false).Where(g => g.PublicId == publicId && g.CommunityKey == key)
            .Select(g => (long?)g.Id).SingleOrDefaultAsync(ct)
            ?? throw new InvalidOperationException("Сбор недоступен для поиска игроков.");
        if (await db.RecruitmentDigests.AnyAsync(x => x.GatheringId == g &&
            (x.State == RecruitmentDigestState.Pending || x.State == RecruitmentDigestState.Preparing ||
             x.State == RecruitmentDigestState.Delivering || x.State == RecruitmentDigestState.DeliveryUnknown), ct))
            return new(false, "Для сбора уже есть незавершённая отправка. Проверьте историю.");
        var now = clock.GetUtcNow();
        if (RecruitmentDigestService.AvailableAt(community) is { } next && next > now)
            return new(false, RecruitmentDigestService.CooldownMessage(next, now), next);
        if (await RecruitmentDigestService.ActiveManualRequests(db, key).AnyAsync(ct))
            return new(false, "Предыдущее объявление ещё готовится.");
        var tracked = await db.OyinQCommunities.SingleAsync(x => x.Key == key, ct);
        tracked.LastRecruitmentDigestAt = now;
        Queue(null, key, g, true);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new(true, "Объявление поставлено в очередь.");
    }

    public async Task<RecruitmentRequestResult> RetryAutomaticAsync(string key, Guid publicId, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await CommunityMutationLock.AcquireAsync(db, key, ct);
        var row = await db.RecruitmentDigests.SingleOrDefaultAsync(x => x.CommunityKey == key && !x.ExplicitAnnouncement
            && x.Gathering!.PublicId == publicId && x.State == RecruitmentDigestState.Failed, ct);
        if (row == null || !await Candidates(clock.GetUtcNow(), true).AnyAsync(g => g.Id == row.GatheringId, ct))
            throw new InvalidOperationException("Объявление уже обработано или поиск игроков больше не требуется.");
        Queue(row, key, row.GatheringId!.Value, false);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new(true, "Объявление поставлено в очередь повторно.");
    }

    public async Task SetAsync(string key, RecruitmentAnnouncementSettings settings, CancellationToken ct)
    {
        if (settings.LeadHours is < 1 or > 168) throw new ArgumentException("Укажите от 1 до 168 часов до начала.");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var current = await CommunityMutationLock.AcquireAsync(db, key, ct);
        if (current.DeletedAt != null) throw new KeyNotFoundException("Сообщество удалено.");
        if (current.ManagedMessageThreadId is not null && settings.TopicOverride is not null)
            throw new ArgumentException("Поиск игроков публикуется в теме этого сообщества. Изменить её можно в настройках сообщества.");
        if (settings.TopicOverride is { } topic &&
            (!await db.KnownTelegramChats.AnyAsync(x => x.TelegramChatId == current.TelegramChatId && x.IsForum, ct)
            || (topic != 0 && !await db.TelegramForumTopics.AnyAsync(x => x.TelegramChatId == current.TelegramChatId
                && x.MessageThreadId == topic && !x.IsDeleted && !x.IsClosed, ct))))
            throw new ArgumentException("Выберите доступную тему этой группы.");
        var community = await db.OyinQCommunities.SingleAsync(x => x.Key == key, ct);
        db.Entry(community).OriginalValues.SetValues(current);
        db.Entry(community).CurrentValues.SetValues(current);
        community.AutoRecruitmentEnabled = settings.Enabled;
        community.AutoRecruitmentLeadHours = settings.LeadHours;
        community.RecruitmentTopicOverride = settings.TopicOverride;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    public async Task<RecruitmentAnnouncementOverview> OverviewAsync(string key, int page, int historyPage, CancellationToken ct)
    {
        const int size = 10;
        if (page is < 1 or > 100000 || historyPage is < 1 or > 100000) throw new ArgumentException("Недопустимый номер страницы.");
        var community = await db.OyinQCommunities.AsNoTracking().SingleAsync(x => x.Key == key && x.DeletedAt == null, ct);
        var isForum = await db.KnownTelegramChats.AnyAsync(x => x.TelegramChatId == community.TelegramChatId && x.IsForum, ct);
        var topicBound = community.ManagedMessageThreadId is not null;
        var topics = isForum && !topicBound ? await db.TelegramForumTopics.AsNoTracking()
            .Where(t => t.TelegramChatId == community.TelegramChatId && !t.IsClosed && !t.IsDeleted)
            .OrderBy(t => t.Name).ThenBy(t => t.MessageThreadId)
            .Select(t => new AnnouncementTopic(t.MessageThreadId, t.Name ?? TelegramForumTopic.UnknownName)).ToArrayAsync(ct) : [];
        var destination = community.ManagedMessageThreadId is { } boundTopic
            ? await db.TelegramForumTopics.AsNoTracking().Where(t => t.TelegramChatId == community.TelegramChatId
                && t.MessageThreadId == boundTopic).Select(t => t.Name).SingleOrDefaultAsync(ct) ?? TelegramForumTopic.UnknownName
            : topics.FirstOrDefault(t => t.Id == community.PostingMessageThreadId)?.Name ?? (isForum ? "Общая тема" : community.Name);
        var games = await Candidates(clock.GetUtcNow(), false)
            .Where(g => g.CommunityKey == key && !db.RecruitmentDigests.Any(r => r.GatheringId == g.Id
                && (r.State == RecruitmentDigestState.DeliveryUnknown || r.State == RecruitmentDigestState.Delivering
                    || r.State == RecruitmentDigestState.Preparing || r.State == RecruitmentDigestState.Pending)))
            .Include(g => g.Participants).Include(g => g.Guests).OrderBy(g => g.StartsAtUtc).ThenBy(g => g.Id)
            .Skip((page - 1) * size).Take(size + 1).ToArrayAsync(ct);
        var eligible = Candidates(clock.GetUtcNow(), true);
        var rows = await db.RecruitmentDigests.AsNoTracking().Where(x => x.CommunityKey == key && x.GatheringId != null)
            .OrderByDescending(x => x.RequestedAt).ThenByDescending(x => x.Id).Skip((historyPage - 1) * size).Take(size + 1)
            .Select(x => new { x.Gathering!.PublicId, x.Gathering.GameSnapshotJson, x.State, At = x.DeliveredAt ?? x.RequestedAt, x.ExplicitAnnouncement, x.Error,
                CanRetry = !x.ExplicitAnnouncement && x.State == RecruitmentDigestState.Failed && eligible.Any(g => g.Id == x.GatheringId) }).ToArrayAsync(ct);
        var history = rows.Take(size).Select(row => new AnnouncementHistory(row.PublicId, GatheringGameSnapshotSerializer.Deserialize(row.GameSnapshotJson).Name,
            GatheringPresentationService.FormatLocalDateTime(row.At, community.TimeZoneId), row.State.ToString(), row.ExplicitAnnouncement, row.Error, row.CanRetry)).ToArray();
        return new(new(community.AutoRecruitmentEnabled, community.AutoRecruitmentLeadHours,
            isForum && !topicBound ? community.RecruitmentTopicOverride : null),
            destination, isForum, topics, games.Take(size).Select(g => Preview(g, community.TimeZoneId)).ToArray(),
            games.Length > size, history, rows.Length > size, topicBound);
    }

    internal async Task<RecruitmentDigestMessage?> MessageAsync(RecruitmentDigest row, OyinQCommunity community, string username, CancellationToken ct)
    {
        var game = await Candidates(clock.GetUtcNow(), !row.ExplicitAnnouncement).Include(g => g.Participants).Include(g => g.Guests)
            .SingleOrDefaultAsync(g => g.CommunityKey == row.CommunityKey && g.Id == row.GatheringId, ct);
        if (game == null) return null;
        var link = TelegramBotDeepLinks.BuildMainMiniApp(username, MiniAppStartParameter.ForGathering(community.Key, game.PublicId));
        var keyboard = new InlineKeyboardMarkup(InlineKeyboardButton.WithUrl("Записаться на игру", link));
        var html = Invitation(game, GatheringGameSnapshotSerializer.Deserialize(game.GameSnapshotJson), community.TimeZoneId);
        return new(html, keyboard, 1, 1);
    }

    private static AnnouncementPreview Preview(GameGathering gathering, string zone)
    {
        var snapshot = GatheringGameSnapshotSerializer.Deserialize(gathering.GameSnapshotJson);
        var date = GatheringPresentationService.FormatLocalDateTime(gathering.StartsAtUtc, zone);
        return new(gathering.PublicId, snapshot.Name, date, GatheringAnnouncement.VisibleText(Invitation(gathering, snapshot, zone)));
    }

    private static string Invitation(GameGathering gathering, GatheringGameSnapshot game, string zone)
    {
        var title = GatheringAnnouncement.Title(game.Name, game);
        var date = GatheringAnnouncement.DateLine(gathering.StartsAtUtc, zone, game.MinPlayTimeMinutes, game.MaxPlayTimeMinutes);
        var teaching = gathering.CanTeachRules ? "\n\n📖 Правила объясню" : "";
        return $"{title}\n{date}{teaching}\n\n<b>{GatheringRecruitment.TelegramStatus(gathering)}</b>";
    }
}
