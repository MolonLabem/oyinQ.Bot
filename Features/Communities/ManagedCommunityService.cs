using Microsoft.EntityFrameworkCore;
using Npgsql;
using oyinQ.Bot.Common.Options;
using oyinQ.Bot.Data;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Collections;
using oyinQ.Bot.Features.Gatherings;

namespace oyinQ.Bot.Features.Communities;

public sealed record ManagedChatValidation(bool IsUsable, string? Title, string? Username, string? Error);

public interface IManagedChatValidator
{
    Task<ManagedChatValidation> ValidateAsync(long telegramChatId, long requestingAdministratorId,
        bool requireRequestingAdministrator, CancellationToken cancellationToken);
}

public sealed record CreateClubCommand(string Name, long TelegramChatId, string TimeZoneId,
    long CreatedByTelegramUserId, bool RequireCreatorTelegramAdmin = true, int? ManagedMessageThreadId = null,
    ChatWideTopicAssignment? ExistingTopicAssignment = null, bool UsesSharedCollection = true);

public sealed record CreateCampCommand(string Name, long TelegramChatId, string TimeZoneId,
    long CreatedByTelegramUserId, long? SourceClubId, DateTimeOffset StartsAtUtc, DateTimeOffset EndsAtUtc,
    bool RequireCreatorTelegramAdmin = true, CampConfiguration? Configuration = null, int? ManagedMessageThreadId = null,
    ChatWideTopicAssignment? ExistingTopicAssignment = null);

public sealed record ChatWideTopicAssignment(string CommunityKey, int MessageThreadId,
    int? PreviousPostingThreadId, int? PreviousRecruitmentTopicOverride);

public sealed record UpdateCampCommand(string Name, string TimeZoneId, DateTimeOffset StartsAtUtc, DateTimeOffset EndsAtUtc,
    CampConfiguration? Configuration = null);
public sealed record CampStatusTransitionResult(IReadOnlyList<Guid> CancelledGatheringIds);
public sealed record ManagedChatMigrationResult(bool Updated, string? CommunityKey);
public enum ManagedChatMigrationAction { Ignore, Update, Replay, Collision }

public sealed class ManagedCommunityService(AppDbContext dbContext, IManagedChatValidator chatValidator,
    TimeProvider timeProvider, GatheringNotificationService? notificationService = null)
{
    private readonly GatheringNotificationService notifications = notificationService ?? new(dbContext, new Features.Notifications.NotificationService(dbContext, timeProvider));
    public async Task<Club> CreateClubAsync(CreateClubCommand command, CancellationToken cancellationToken)
    {
        var key = CreateKey("club");
        var definition = CommunityOptions.CreateValidated(key, command.Name, command.TelegramChatId,
            nameof(BotMode.Club), command.TimeZoneId);
        var validation = await ValidateChatAsync(command.TelegramChatId,
            command.CreatedByTelegramUserId, command.RequireCreatorTelegramAdmin, cancellationToken);
        await using var transaction = dbContext.Database.IsNpgsql()
            ? await dbContext.Database.BeginTransactionAsync(cancellationToken) : null;
        await CommunityTopicBinding.LockChatAsync(dbContext, command.TelegramChatId, cancellationToken);
        await PrepareBindingAsync(command.TelegramChatId, command.CreatedByTelegramUserId,
            command.RequireCreatorTelegramAdmin, BotMode.Club, command.ManagedMessageThreadId, command.ExistingTopicAssignment,
            cancellationToken);
        var now = timeProvider.GetUtcNow();
        var community = CreateCommunity(definition, validation.Title, true, now);
        community.ManagedMessageThreadId = command.ManagedMessageThreadId;
        var club = new Club
        {
            BotChat = community, BotChatKey = key, Name = community.Name,
            UsesSharedCollection = command.UsesSharedCollection,
            CollectionJson = ClubCollectionSerializer.Serialize(ClubCollectionDocument.Empty),
            CollectionRevision = 1, CreatedAt = now, UpdatedAt = now
        };
        dbContext.Clubs.Add(club);
        await SaveBindingAsync(community, command.CreatedByTelegramUserId, command.RequireCreatorTelegramAdmin, cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return club;
    }

    public async Task<ManagedChatMigrationResult> MigrateTelegramChatAsync(long oldChatId, long newChatId,
        CancellationToken cancellationToken)
    {
        if (oldChatId == newChatId) return new(false, null);
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await CommunityTopicBinding.LockChatAsync(dbContext, Math.Min(oldChatId, newChatId), cancellationToken);
        await CommunityTopicBinding.LockChatAsync(dbContext, Math.Max(oldChatId, newChatId), cancellationToken);
        var communities = await dbContext.OyinQCommunities
            .FromSqlInterpolated($"SELECT * FROM \"OyinQCommunities\" WHERE \"TelegramChatId\" = {oldChatId} AND \"DeletedAt\" IS NULL FOR UPDATE")
            .ToArrayAsync(cancellationToken);
        var newBindingKey = await dbContext.OyinQCommunities.AsNoTracking()
            .Where(x => x.TelegramChatId == newChatId && x.DeletedAt == null).OrderBy(x => x.Key)
            .Select(x => x.Key).FirstOrDefaultAsync(cancellationToken);
        var sourceKey = communities.Select(x => x.Key).Order().FirstOrDefault();
        var action = ClassifyChatMigration(sourceKey, newBindingKey);
        if (sourceKey is null)
        {
            await transaction.CommitAsync(cancellationToken);
            return new(false, action == ManagedChatMigrationAction.Replay ? newBindingKey : null);
        }
        if (action == ManagedChatMigrationAction.Collision)
            throw new InvalidOperationException("Новая Telegram-группа уже назначена другому сообществу.");
        if (communities.Any(x => x.ManagedMessageThreadId.HasValue || x.PostingMessageThreadId.HasValue
            || x.RecruitmentTopicOverride is > 0))
            throw new InvalidOperationException("Темы исходной Telegram-группы нельзя перенести в другой чат автоматически.");
        foreach (var community in communities)
        {
            community.TelegramChatId = newChatId;
            community.UpdatedAt = timeProvider.GetUtcNow();
        }
        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(true, sourceKey);
    }

    public static ManagedChatMigrationAction ClassifyChatMigration(string? oldBindingKey,
        string? newBindingKey)
    {
        if (oldBindingKey is null)
            return newBindingKey is null ? ManagedChatMigrationAction.Ignore : ManagedChatMigrationAction.Replay;
        if (newBindingKey is null) return ManagedChatMigrationAction.Update;
        return string.Equals(oldBindingKey, newBindingKey, StringComparison.Ordinal)
            ? ManagedChatMigrationAction.Replay : ManagedChatMigrationAction.Collision;
    }

    public async Task<Camp> CreateCampAsync(CreateCampCommand command, CancellationToken cancellationToken)
    {
        var configuration = CampConfigurationRules.Normalize(command.Configuration);
        CampOperatingWindow.Validate(command.StartsAtUtc, command.EndsAtUtc);
        var key = CreateKey("camp");
        var definition = CommunityOptions.CreateValidated(key, command.Name, command.TelegramChatId,
            nameof(BotMode.Camp), command.TimeZoneId);
        var validation = await ValidateChatAsync(command.TelegramChatId,
            command.CreatedByTelegramUserId, command.RequireCreatorTelegramAdmin, cancellationToken);
        await using var transaction = dbContext.Database.IsNpgsql()
            ? await dbContext.Database.BeginTransactionAsync(cancellationToken) : null;
        await CommunityTopicBinding.LockChatAsync(dbContext, command.TelegramChatId, cancellationToken);
        await PrepareBindingAsync(command.TelegramChatId, command.CreatedByTelegramUserId,
            command.RequireCreatorTelegramAdmin, BotMode.Camp, command.ManagedMessageThreadId, command.ExistingTopicAssignment,
            cancellationToken);
        Club? sourceClub = null;
        if (command.SourceClubId is { } sourceClubId)
        {
            sourceClub = await dbContext.Clubs.AsNoTracking().Include(x => x.BotChat)
                .SingleOrDefaultAsync(x => x.Id == sourceClubId, cancellationToken)
                ?? throw new KeyNotFoundException("Исходный клуб не найден.");
            if (!sourceClub.UsesSharedCollection)
                throw new InvalidOperationException("У выбранного клуба нет общей коллекции.");
            _ = sourceClub.ReadCollection();
        }
        var now = timeProvider.GetUtcNow();
        var community = CreateCommunity(definition, validation.Title, false, now);
        community.ManagedMessageThreadId = command.ManagedMessageThreadId;
        var camp = new Camp
        {
            BotChat = community, BotChatKey = key, Name = community.Name,
            ConfigurationJson = CampConfigurationRules.Serialize(configuration),
            SourceClubId = sourceClub?.Id,
            BaseCollectionJson = sourceClub?.CollectionJson ?? ClubCollectionSerializer.Serialize(ClubCollectionDocument.Empty),
            Status = CampStatus.Draft, StartsAtUtc = command.StartsAtUtc.ToUniversalTime(), EndsAtUtc = command.EndsAtUtc.ToUniversalTime(),
            CreatedByTelegramUserId = command.CreatedByTelegramUserId, CreatedAt = now, UpdatedAt = now
        };
        dbContext.Camps.Add(camp);
        await SaveBindingAsync(community, command.CreatedByTelegramUserId, command.RequireCreatorTelegramAdmin, cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return camp;
    }

    public async Task<CampStatusTransitionResult> SetCampStatusAsync(long campId, CampStatus status,
        CancellationToken cancellationToken)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        var camp = await dbContext.Camps
            .FromSqlInterpolated($"SELECT * FROM \"Camps\" WHERE \"Id\" = {campId} FOR UPDATE")
            .Include(x => x.BotChat).SingleOrDefaultAsync(cancellationToken)
            ?? throw new KeyNotFoundException("Кэмп не найден.");
        if (camp.Status == status)
        {
            await transaction.CommitAsync(cancellationToken);
            return new([]);
        }
        if (status == CampStatus.Active && (camp.StartDate is null || camp.EndDate is null))
            throw new InvalidOperationException("Перед активацией задайте даты кэмпа.");
        if (status == CampStatus.Active
            && CampParticipationPolicy.HasEnded(camp, camp.BotChat.TimeZoneId, timeProvider.GetUtcNow()))
            throw new InvalidOperationException("Нельзя активировать кэмп после даты его завершения.");
        CampRules.ValidateTransition(camp.Status, status);
        var now = timeProvider.GetUtcNow();
        var future = await dbContext.GameGatherings
            .Where(x => x.CommunityKey == camp.BotChatKey && x.StartsAtUtc > now
                && GatheringLifecycle.ScheduledStatuses.Contains(x.Status))
            .Include(x => x.Participants).ToArrayAsync(cancellationToken);
        if (status == CampStatus.Closed) CampRules.EnsureCanClose(future.Length);
        if (status == CampStatus.Cancelled)
            foreach (var gathering in future)
            {
                GatheringRules.Cancel(gathering, "Кэмп отменён", now);
                GatheringPublication.Request(gathering);
            }
        camp.Status = status;
        camp.BotChat.IsActive = status == CampStatus.Active;
        camp.UpdatedAt = camp.BotChat.UpdatedAt = now;
        await dbContext.SaveChangesAsync(cancellationToken);
        if (status == CampStatus.Cancelled) foreach (var g in future) await notifications.NotifyCancellationAsync(g.PublicId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(status == CampStatus.Cancelled ? future.Select(x => x.PublicId).ToArray() : []);
    }

    public async Task UpdateCampAsync(long campId, UpdateCampCommand command,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(command.Name) || command.Name.Trim().Length > 160)
            throw new InvalidOperationException("Название кэмпа некорректно.");
        var timeZone = CommunityOptions.RequireTimeZone(command.TimeZoneId);
        var dates = CampOperatingWindow.AttendanceDates(command.StartsAtUtc, command.EndsAtUtc, command.TimeZoneId);
        var duration = CampRules.InclusiveDuration(dates.Start, dates.End);
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        var campQuery = dbContext.Database.IsNpgsql()
            ? dbContext.Camps.FromSqlInterpolated($"SELECT * FROM \"Camps\" WHERE \"Id\" = {campId} FOR UPDATE")
            : dbContext.Camps.Where(x => x.Id == campId);
        var camp = await campQuery.Include(x => x.BotChat)
            .Include(x => x.Registrations).ThenInclude(x => x.SelectedDays)
            .SingleOrDefaultAsync(x => x.Id == campId, cancellationToken)
            ?? throw new KeyNotFoundException("Кэмп не найден.");
        var before = CampConfigurationRules.Read(camp.ConfigurationJson);
        var configuration = command.Configuration is null ? before : CampConfigurationRules.Normalize(command.Configuration);
        CampConfigurationRules.EnsureFieldsUnchanged(before, configuration, camp.Registrations.Count > 0);
        CommunityTimeZonePolicy.EnsureChangeAllowed(camp.BotChat.TimeZoneId, command.TimeZoneId,
            await dbContext.GameGatherings.AnyAsync(x => x.CommunityKey == camp.BotChatKey,
                cancellationToken));
        foreach (var registration in camp.Registrations)
            CampRules.EnsureRegistrationDatesWithinRange(
                registration.SelectedDays.Select(x => x.Date), dates.Start, dates.End);
        if (camp.Registrations.Any(x => x.SelectedDays.Count == 0 && x.DaysStaying > duration))
            throw new InvalidOperationException("Новый диапазон короче уже подтверждённого срока проживания участника.");
        var gatheringStarts = await dbContext.GameGatherings.AsNoTracking()
            .Where(x => x.CommunityKey == camp.BotChatKey && x.Status != GatheringStatus.Cancelled)
            .Select(x => x.StartsAtUtc).ToArrayAsync(cancellationToken);
        if (gatheringStarts.Any(startsAt =>
            {
                return startsAt < command.StartsAtUtc || startsAt >= command.EndsAtUtc;
            }))
            throw new InvalidOperationException("Новый диапазон не включает один или несколько сборов кэмпа.");
        camp.Name = camp.BotChat.Name = command.Name.Trim();
        camp.ConfigurationJson = CampConfigurationRules.Serialize(configuration);
        var previousZone = camp.BotChat.TimeZoneId;
        camp.BotChat.TimeZoneId = command.TimeZoneId;
        camp.StartsAtUtc = command.StartsAtUtc.ToUniversalTime();
        camp.EndsAtUtc = command.EndsAtUtc.ToUniversalTime();
        camp.UpdatedAt = camp.BotChat.UpdatedAt = timeProvider.GetUtcNow();
        RecruitmentDigestService.RefreshTimeZone(camp.BotChat, previousZone, camp.UpdatedAt);
        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task CopyCampBaseCollectionAsync(long campId, long sourceClubId,
        CancellationToken cancellationToken)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        var camp = await dbContext.Camps
            .FromSqlInterpolated($"SELECT * FROM \"Camps\" WHERE \"Id\" = {campId} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new KeyNotFoundException("Кэмп не найден.");
        CampRules.EnsureBaseSnapshotMutable(camp.Status);
        var source = await dbContext.Clubs.AsNoTracking()
            .Where(value => value.Id == sourceClubId)
            .Select(value => new { value.Id, value.CollectionJson, value.UsesSharedCollection })
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new KeyNotFoundException("Исходный клуб не найден.");
        if (!source.UsesSharedCollection)
            throw new InvalidOperationException("У выбранного клуба нет общей коллекции.");
        _ = ClubCollectionSerializer.Deserialize(source.CollectionJson);
        camp.SourceClubId = source.Id;
        camp.BaseCollectionJson = source.CollectionJson;
        camp.UpdatedAt = timeProvider.GetUtcNow();
        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private async Task PrepareBindingAsync(long chatId, long actorId, bool requireScopedAccess, BotMode mode,
        int? newThreadId, ChatWideTopicAssignment? assignment, CancellationToken ct)
    {
        if (await dbContext.RemovedTelegramChats.AnyAsync(x => x.TelegramChatId == chatId, ct))
            throw new InvalidOperationException("Бот больше не состоит в выбранной Telegram-группе.");

        var existing = dbContext.OyinQCommunities.Where(x => x.TelegramChatId == chatId && x.DeletedAt == null);
        if (requireScopedAccess && await existing.AnyAsync(ct) && !await existing.AnyAsync(x =>
                x.AdminPermissions.Any(p => p.TelegramUserId == actorId && p.RevokedAt == null), ct))
            throw new UnauthorizedAccessException("Для добавления сообщества нужен доступ к управлению этой группой в OiynQ.");

        if (mode == BotMode.Club && await existing.AnyAsync(x => x.Mode == BotMode.Club, ct))
            throw new InvalidOperationException("В этой Telegram-группе уже есть клуб.");

        if (assignment is null)
        {
            await CommunityTopicBinding.ValidateAsync(dbContext, chatId, newThreadId, null, ct);
            return;
        }

        var current = await CommunityMutationLock.AcquireAsync(dbContext, assignment.CommunityKey, ct);
        if (current.TelegramChatId != chatId || current.DeletedAt is not null || current.TopicReleasedAt is not null
            || current.ManagedMessageThreadId is not null || current.PostingMessageThreadId != assignment.PreviousPostingThreadId
            || current.RecruitmentTopicOverride != assignment.PreviousRecruitmentTopicOverride)
            throw new InvalidOperationException("Настройки группы изменились. Откройте форму создания повторно.");
        if (requireScopedAccess && !await existing.AnyAsync(x => x.Key == current.Key &&
                x.AdminPermissions.Any(p => p.TelegramUserId == actorId && p.RevokedAt == null), ct))
            throw new UnauthorizedAccessException("У вас нет доступа к настройкам сообщества, которое уже работает в группе.");
        if (newThreadId is null || newThreadId == assignment.MessageThreadId)
            throw new InvalidOperationException("Выберите разные темы для существующего и нового сообщества.");

        await CommunityTopicBinding.ValidateAsync(dbContext, chatId, assignment.MessageThreadId, current.Key, ct);
        await CommunityTopicBinding.ValidateAsync(dbContext, chatId, newThreadId, current.Key, ct);
        var binding = await dbContext.OyinQCommunities.SingleAsync(x => x.Key == current.Key, ct);
        dbContext.Entry(binding).OriginalValues.SetValues(current);
        dbContext.Entry(binding).CurrentValues.SetValues(current);
        CommunityTopicBinding.Assign(binding, assignment.MessageThreadId, topicScoped: true, timeProvider.GetUtcNow());
    }

    private async Task<ManagedChatValidation> ValidateChatAsync(long chatId, long administratorId,
        bool requireAdministrator, CancellationToken cancellationToken)
    {
        if (administratorId <= 0) throw new InvalidOperationException("Telegram ID создателя обязателен.");
        var validation = await chatValidator.ValidateAsync(chatId, administratorId, requireAdministrator,
            cancellationToken);
        if (!validation.IsUsable) throw new InvalidOperationException(validation.Error ?? "Группа недоступна.");
        return validation;
    }

    private static OyinQCommunity CreateCommunity(BotCommunity definition, string? selectedTitle,
        bool active, DateTimeOffset now) => new()
    {
        Key = definition.Key,
        Name = string.IsNullOrWhiteSpace(definition.Name) ? selectedTitle ?? definition.Key : definition.Name,
        TelegramChatId = definition.TelegramChatId, Mode = definition.Mode,
        TimeZoneId = definition.TimeZoneId, IsActive = active, CreatedAt = now, UpdatedAt = now
    };

    private async Task SaveBindingAsync(OyinQCommunity community, long creatorId, bool grantCreatorAccess,
        CancellationToken cancellationToken)
    {
        if (grantCreatorAccess)
            community.AdminPermissions.Add(new ChatAdminPermission
            {
                TelegramUserId = creatorId, GrantedByTelegramUserId = creatorId, CreatedAt = community.CreatedAt
            });
        try { await dbContext.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_OyinQCommunities_ChatWide"
                or "IX_OyinQCommunities_OneClubPerChat" or "IX_OyinQCommunities_TelegramChatId_ManagedMessageThreadId" })
        {
            throw new InvalidOperationException("Эта тема или вся группа уже закреплена за другим сообществом.", exception);
        }
    }

    private static string CreateKey(string prefix) => $"{prefix}-{Guid.NewGuid():N}"[..32];
}
