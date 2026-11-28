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
    long CreatedByTelegramUserId, bool RequireCreatorTelegramAdmin = true);

public sealed record CreateCampCommand(string Name, long TelegramChatId, string TimeZoneId,
    long CreatedByTelegramUserId, long? SourceClubId, DateTimeOffset StartsAtUtc, DateTimeOffset EndsAtUtc,
    bool RequireCreatorTelegramAdmin = true, CampConfiguration? Configuration = null);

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
        var validation = await ValidateAvailableChatAsync(command.TelegramChatId,
            command.CreatedByTelegramUserId, command.RequireCreatorTelegramAdmin, cancellationToken);
        var now = timeProvider.GetUtcNow();
        var community = CreateCommunity(definition, validation.Title, true, now);
        var club = new Club
        {
            BotChat = community, BotChatKey = key, Name = community.Name,
            CollectionJson = ClubCollectionSerializer.Serialize(ClubCollectionDocument.Empty),
            CollectionRevision = 1, CreatedAt = now, UpdatedAt = now
        };
        dbContext.Clubs.Add(club);
        await SaveBindingAsync(community, command.CreatedByTelegramUserId, command.RequireCreatorTelegramAdmin, cancellationToken);
        return club;
    }

    public async Task<ManagedChatMigrationResult> MigrateTelegramChatAsync(long oldChatId, long newChatId,
        CancellationToken cancellationToken)
    {
        if (oldChatId == newChatId) return new(false, null);
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        var community = await dbContext.OyinQCommunities
            .FromSqlInterpolated($"SELECT * FROM \"OyinQCommunities\" WHERE \"TelegramChatId\" = {oldChatId} AND \"DeletedAt\" IS NULL FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken);
        var newBindingKey = await dbContext.OyinQCommunities.AsNoTracking()
            .Where(x => x.TelegramChatId == newChatId && x.DeletedAt == null).Select(x => x.Key)
            .SingleOrDefaultAsync(cancellationToken);
        var action = ClassifyChatMigration(community?.Key, newBindingKey);
        if (community is null)
        {
            await transaction.CommitAsync(cancellationToken);
            return new(false, action == ManagedChatMigrationAction.Replay ? newBindingKey : null);
        }
        if (action == ManagedChatMigrationAction.Collision)
            throw new InvalidOperationException("Новая Telegram-группа уже назначена другому сообществу.");
        community.TelegramChatId = newChatId;
        community.UpdatedAt = timeProvider.GetUtcNow();
        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(true, community.Key);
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
        var validation = await ValidateAvailableChatAsync(command.TelegramChatId,
            command.CreatedByTelegramUserId, command.RequireCreatorTelegramAdmin, cancellationToken);
        Club? sourceClub = null;
        if (command.SourceClubId is { } sourceClubId)
        {
            sourceClub = await dbContext.Clubs.AsNoTracking().Include(x => x.BotChat)
                .SingleOrDefaultAsync(x => x.Id == sourceClubId, cancellationToken)
                ?? throw new KeyNotFoundException("Исходный клуб не найден.");
            _ = sourceClub.ReadCollection();
        }
        var now = timeProvider.GetUtcNow();
        var community = CreateCommunity(definition, validation.Title, false, now);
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
            .Select(value => new { value.Id, value.CollectionJson })
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new KeyNotFoundException("Исходный клуб не найден.");
        _ = ClubCollectionSerializer.Deserialize(source.CollectionJson);
        camp.SourceClubId = source.Id;
        camp.BaseCollectionJson = source.CollectionJson;
        camp.UpdatedAt = timeProvider.GetUtcNow();
        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private async Task<ManagedChatValidation> ValidateAvailableChatAsync(long chatId, long administratorId,
        bool requireAdministrator, CancellationToken cancellationToken)
    {
        if (administratorId <= 0) throw new InvalidOperationException("Telegram ID создателя обязателен.");
        var validation = await chatValidator.ValidateAsync(chatId, administratorId, requireAdministrator,
            cancellationToken);
        if (!validation.IsUsable) throw new InvalidOperationException(validation.Error ?? "Группа недоступна.");
        if (await dbContext.OyinQCommunities.AnyAsync(x => x.TelegramChatId == chatId && x.DeletedAt == null, cancellationToken))
            throw new InvalidOperationException("Эта Telegram-группа уже назначена клубу или кэмпу.");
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
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_OyinQCommunities_TelegramChatId" })
        {
            throw new InvalidOperationException("Эта Telegram-группа уже назначена клубу или кэмпу.", exception);
        }
    }

    private static string CreateKey(string prefix) => $"{prefix}-{Guid.NewGuid():N}"[..32];
}
