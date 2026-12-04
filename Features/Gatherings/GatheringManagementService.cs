using System.Data;
using oyinQ.Bot.Features.Collections;
using Microsoft.EntityFrameworkCore;
using oyinQ.Bot.Common.Options;
using oyinQ.Bot.Data;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.MiniApp;
using oyinQ.Bot.Features.Communities;
using oyinQ.Bot.Integrations.Telegram;

namespace oyinQ.Bot.Features.Gatherings;

public sealed record CreateGatheringCommand(string CommunityKey, string GameSource, long BggId,
    IReadOnlyCollection<long> SelectedExpansionIds, DateTimeOffset StartsAt, int MinimumPlayers,
    int DesiredPlayers, int MaximumPlayers, string? Description, bool CanTeachRules, bool ConfirmScheduleConflict = false, bool AddToCollection = false, bool BringToCamp = false,
    IReadOnlyCollection<long>? AddExpansionToCollectionIds = null, IReadOnlyCollection<long>? BringExpansionIds = null, Guid? OperationId = null, Guid? CopyFromPublicId = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] Guid? ProposalId = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] IReadOnlyCollection<Guid>? PreferredVoterIds = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] bool? IncludeGameSummary = null);

public sealed record UpdateGatheringCommand(DateTimeOffset StartsAt, int MinimumPlayers,
    int DesiredPlayers, int MaximumPlayers, string? Description, bool CanTeachRules,
    IReadOnlyCollection<long> SelectedExpansionIds, bool ConfirmScheduleConflict = false,
    IReadOnlyCollection<long>? AddExpansionToCollectionIds = null, IReadOnlyCollection<long>? BringExpansionIds = null,
    IReadOnlyCollection<GatheringParticipantNameChange>? ParticipantNames = null, bool? IncludeGameSummary = null);
public sealed record GatheringUpdateResult(GameGathering Gathering,
    IReadOnlyList<GatheringPromotion> Promotions);

public sealed class GatheringManagementService(
    AppDbContext dbContext,
    GatheringGameSelectionService gameSelection,
    CampParticipationPolicy participationPolicy,
    GatheringNotificationService notifications,
    TimeProvider timeProvider, GatheringScheduleConflictService? conflicts = null, ICommunityMembershipVerifier? membership = null,
    WishTimePublicationSignal? proposalPublication = null)
{
    public async Task<GameGathering> CreateAsync(BotCommunity community, TelegramMiniAppIdentity identity,
        CreateGatheringCommand command, CancellationToken cancellationToken)
    {
        await using var operation = await ParticipantOperationLock.AcquireAsync(dbContext, identity.TelegramUserId, cancellationToken);
        var participant = await GetOrCreateParticipantAsync(identity, community.Key, cancellationToken);
        if (command.CommunityKey != community.Key) throw new ArgumentException("Сообщество запроса не совпадает с выбранным.");
        if (command.OperationId == Guid.Empty) throw new ArgumentException("Некорректный идентификатор операции.");
        var requestHash = GatheringCreationIdentity.Hash(command);
        var replay = await FindCreationAsync(participant.Id, command, requestHash, cancellationToken);
        if (replay is not null) return replay;
        // Reject an invalid Camp selection cheaply; the same policy is authoritative again under the lock below.
        await EnsureCommunityMutationAllowedAsync(community, identity.TelegramUserId, command.StartsAt, cancellationToken);
        var external = string.Equals(command.GameSource, "bgg", StringComparison.OrdinalIgnoreCase);
        if (command.CopyFromPublicId is not null && (external || command.AddToCollection))
            throw new ArgumentException("Повтор сбора использует сохранённый снимок игры.");
        if (command.AddToCollection && !external) throw new ArgumentException("Добавление при создании доступно для выбранной игры BGG.");
        if (command.BringToCamp && community.Mode != BotMode.Camp) throw new ArgumentException("Отметка кэмпа доступна только в кэмпе.");
        var selection = external ? await gameSelection.ExternalSelectionAsync(command.BggId, command.SelectedExpansionIds, cancellationToken) : default;
        var poll = command.ProposalId is { } proposalId
            ? await WishTimeProposalService.RequireHostProposalAsync(dbContext, proposalId, community, participant.Id, command, cancellationToken, tracking: false) : null;
        if (command.PreferredVoterIds != null && poll?.AutoEnrollVoters != true)
            throw new ArgumentException("Выбор состава доступен для голосования с автоматической записью.");
        var checkedChatId = community.TelegramChatId;
        var voterMembership = poll is { AutoEnrollVoters: true, Cancelled: false, GatheringId: null }
            ? await WishTimeRoster.CheckMembershipAsync(dbContext, poll, command.StartsAt, checkedChatId, membership, cancellationToken) : [];
        var snapshot = poll is not null
            ? GatheringGameSnapshot.FromClubGame(ClubCollectionSerializer.Deserialize(poll.SnapshotJson).Games.Single(), command.SelectedExpansionIds, "demand")
            : command.CopyFromPublicId is { } copyId
            ? await CopySnapshotAsync(copyId, community.Key, participant.Id, command.BggId, command.SelectedExpansionIds, cancellationToken)
            : command.GameSource == "demand"
                ? await gameSelection.FromDemandAsync(community.Key, community.Mode, identity.TelegramUserId, command.BggId, command.SelectedExpansionIds, cancellationToken)
            : external
            ? selection.Snapshot
            : community.Mode == BotMode.Club
                ? await gameSelection.FromClubCollectionAsync(community.Key, command.BggId,
                    command.SelectedExpansionIds, cancellationToken, identity.TelegramUserId)
                : await gameSelection.FromCampCatalogAsync(community.Key, command.BggId,
                    command.SelectedExpansionIds, cancellationToken, identity.TelegramUserId);
        var bringExpansions = command.BringExpansionIds ?? (command.BringToCamp ? command.SelectedExpansionIds : []);
        var expansionOwnership = await PrepareExpansionOwnershipAsync(snapshot, command.SelectedExpansionIds,
            command.AddExpansionToCollectionIds ?? [], bringExpansions, community.Mode, cancellationToken);
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        var authoritative = await CommunityMutationLock.AcquireAsync(dbContext, community.Key, cancellationToken);
        replay = await FindCreationAsync(participant.Id, command, requestHash, cancellationToken);
        if (replay is not null) { await transaction.CommitAsync(cancellationToken); return replay; }
        if (!authoritative.IsActive || authoritative.DeletedAt is not null || authoritative.Mode != community.Mode)
            throw new InvalidOperationException("Сообщество больше не принимает новые сборы.");
        community = authoritative.ToBotCommunity();
        var proposal = command.ProposalId is { } linkedId
            ? await WishTimeProposalService.RequireHostProposalAsync(dbContext, linkedId, community, participant.Id, command, cancellationToken)
            : null;
        if (proposal != null && (proposal.GatheringId != null || proposal.Cancelled))
            throw new InvalidOperationException("Предложение уже закрыто.");
        // Camp -> participant is the same lock order used by registration/contribution mutations.
        var campId = community.Mode == BotMode.Camp ? await dbContext.Camps.Where(x => x.BotChatKey == community.Key).Select(x => (long?)x.Id).SingleAsync(cancellationToken) : null;
        if (campId is { } lockedCampId && dbContext.Database.IsRelational())
            await dbContext.Camps.FromSqlInterpolated($"SELECT * FROM \"Camps\" WHERE \"Id\" = {lockedCampId} FOR UPDATE").SingleAsync(cancellationToken);
        await EnsureCommunityMutationAllowedAsync(community, identity.TelegramUserId, command.StartsAt, cancellationToken);
        await (conflicts ?? new GatheringScheduleConflictService(dbContext)).WarnAsync(participant.Id, command.StartsAt, null,
            command.ConfirmScheduleConflict, timeProvider.GetUtcNow(), cancellationToken, snapshot);
        var now = timeProvider.GetUtcNow();
        var gathering = GatheringRules.Create(community.Key, snapshot, participant.Id,
            command.StartsAt, command.MinimumPlayers, command.DesiredPlayers, command.MaximumPlayers,
            command.Description, command.CanTeachRules, now);
        gathering.HideGameSummary = command.IncludeGameSummary == false;
        if (proposal != null)
        {
            if (proposal.AutoEnrollVoters)
            {
                if (community.TelegramChatId != checkedChatId) throw new WishTimeRosterChangedException();
                await WishTimeRoster.EnrollAsync(dbContext, proposal, gathering, command.PreferredVoterIds, voterMembership, cancellationToken);
            }
            proposal.GatheringId = gathering.PublicId;
            WishTimePublication.Request(proposal);
        }
        gathering.CreationOperationId = command.OperationId;
        gathering.CreationRequestHash = command.OperationId is null ? null : requestHash;
        if (command.AddToCollection)
            await new ParticipantCollectionService(dbContext).UpsertAsync(participant.Id,
                selection.Ownership.Where(x => command.AddExpansionToCollectionIds is null || x.ItemType == CollectionItemType.BaseGame).ToArray(),
                CollectionItemSource.Manual, now, cancellationToken, preserveExisting: true);
        if (command.BringToCamp && campId is { } targetCampId)
        {
            var contributions = new CampContributionSelectionService(dbContext, participationPolicy, timeProvider);
            await contributions.SetCommitmentAsync(targetCampId, participant.Id, command.BggId, CollectionItemType.BaseGame,
                CampBringCommitment.Bringing, cancellationToken, command.StartsAt);
        }
        await SaveExpansionOwnershipAsync(participant.Id, campId, command.StartsAt,
            expansionOwnership, bringExpansions, now, cancellationToken);
        dbContext.GameGatherings.Add(gathering);
        await dbContext.SaveChangesAsync(cancellationToken);
        await notifications.NotifyWishlistAsync(gathering, cancellationToken, proposal);
        await notifications.NotifyFullAsync(gathering.PublicId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        if (proposal != null) proposalPublication?.Notify(proposal);
        return gathering;
    }

    private async Task<GameGathering?> FindCreationAsync(long participantId, CreateGatheringCommand command, string hash, CancellationToken ct)
    {
        if (command.OperationId is null) return null;
        var saved = await dbContext.GameGatherings.SingleOrDefaultAsync(x => x.CommunityKey == command.CommunityKey
            && x.OrganizerParticipantId == participantId && x.CreationOperationId == command.OperationId, ct);
        if (saved is not null && saved.CreationRequestHash != hash &&
            (command.IncludeGameSummary == false || saved.CreationRequestHash != GatheringCreationIdentity.Hash(command, legacy: true)))
            throw new InvalidOperationException("Эта операция уже создала сбор с другими параметрами. Откройте сохранённый сбор.");
        return saved;
    }

    private async Task<GatheringGameSnapshot> CopySnapshotAsync(Guid id, string key, long participantId, long bggId,
        IReadOnlyCollection<long> expansions, CancellationToken ct)
    {
        var original = await dbContext.GameGatherings.AsNoTracking().SingleOrDefaultAsync(x => x.PublicId == id && x.CommunityKey == key, ct)
            ?? throw new KeyNotFoundException("Исходный сбор не найден.");
        if (original.OrganizerParticipantId != participantId) throw new UnauthorizedAccessException("Повторить можно свой сбор.");
        var snapshot = GatheringGameSnapshotSerializer.Deserialize(original.GameSnapshotJson);
        if (snapshot.BggId != bggId || bggId <= 0) throw new ArgumentException("Игра не совпадает с исходным сбором.");
        if (expansions.Except((snapshot.KnownExpansions ?? snapshot.SelectedExpansions).Select(x => x.BggId)).Any())
            snapshot = await gameSelection.EnrichExpansionMetadataAsync(snapshot, ct, expansions);
        return snapshot.WithExpansions(expansions);
    }

    public async Task<GatheringUpdateResult> UpdateAsync(Guid publicId, string communityKey, long telegramUserId,
        UpdateGatheringCommand command, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        GatheringRules.EnsureFutureStart(command.StartsAt, now);
        var original = await dbContext.GameGatherings.AsNoTracking().Include(x => x.OrganizerParticipant)
            .SingleOrDefaultAsync(x => x.PublicId == publicId && x.CommunityKey == communityKey, cancellationToken)
            ?? throw new KeyNotFoundException("Сбор не найден.");
        GatheringAccessPolicy.RequireOrganizer(original, telegramUserId);
        var enriched = await gameSelection.EnrichExpansionMetadataAsync(
            GatheringGameSnapshotSerializer.Deserialize(original.GameSnapshotJson), cancellationToken, command.SelectedExpansionIds);
        var targetCommunity = await dbContext.OyinQCommunities.AsNoTracking().SingleAsync(x => x.Key == communityKey, cancellationToken);
        var expansionOwnership = await PrepareExpansionOwnershipAsync(enriched, command.SelectedExpansionIds,
            command.AddExpansionToCollectionIds ?? [], command.BringExpansionIds ?? [], targetCommunity.Mode, cancellationToken);
        GameGathering gathering;
        IReadOnlyList<GameGatheringParticipant> promoted;
        bool timeChanged;
        await using (var transaction = await dbContext.Database.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken))
        {
            var authoritative = await CommunityMutationLock.AcquireAsync(dbContext, communityKey, cancellationToken);
            if (!authoritative.IsActive || authoritative.DeletedAt is not null)
                throw new InvalidOperationException("Сообщество больше не принимает изменения сборов.");
            var campId = authoritative.Mode == BotMode.Camp
                ? await dbContext.Camps.Where(x => x.BotChatKey == communityKey).Select(x => (long?)x.Id).SingleAsync(cancellationToken) : null;
            if (campId is { } lockedCampId && dbContext.Database.IsRelational())
                await dbContext.Camps.FromSqlInterpolated($"SELECT * FROM \"Camps\" WHERE \"Id\" = {lockedCampId} FOR UPDATE").SingleAsync(cancellationToken);
            if (dbContext.Database.IsRelational())
                await dbContext.Participants.FromSqlInterpolated($"SELECT * FROM \"Participants\" WHERE \"Id\" = {original.OrganizerParticipantId} FOR UPDATE").SingleAsync(cancellationToken);
            gathering = await RequireManagedAsync(publicId, communityKey, telegramUserId, cancellationToken);
            GatheringParticipantNames.Apply(gathering, command.ParticipantNames);
            now = timeProvider.GetUtcNow();
            var currentSnapshot = GatheringGameSnapshotSerializer.Deserialize(gathering.GameSnapshotJson);
            if (currentSnapshot.BggId == enriched.BggId)
                gathering.GameSnapshotJson = GatheringGameSnapshotSerializer.Serialize(
                    GatheringGameSelectionService.ApplyExpansionMetadata(currentSnapshot, enriched.KnownExpansions ?? []));
            timeChanged = gathering.StartsAtUtc != command.StartsAt.ToUniversalTime();
            if (timeChanged) await (conflicts ?? new GatheringScheduleConflictService(dbContext)).WarnAsync(gathering.OrganizerParticipantId, command.StartsAt, publicId, command.ConfirmScheduleConflict, now, cancellationToken, currentSnapshot);
            var community = await dbContext.OyinQCommunities.AsNoTracking()
                .SingleAsync(x => x.Key == communityKey, cancellationToken);
            await EnsureCommunityMutationAllowedAsync(community.ToBotCommunity(), telegramUserId,
                command.StartsAt, cancellationToken);
            var beforeDetails = (gathering.MinimumPlayers, gathering.DesiredPlayers, gathering.MaximumPlayers,
                gathering.Description, gathering.CanTeachRules, gathering.GameSnapshotJson);
            promoted = GatheringRules.Update(gathering, command.StartsAt, command.MinimumPlayers,
                command.DesiredPlayers, command.MaximumPlayers, command.Description, command.CanTeachRules,
                command.SelectedExpansionIds, now);
            if (command.IncludeGameSummary is { } includeSummary) gathering.HideGameSummary = !includeSummary;
            await SaveExpansionOwnershipAsync(gathering.OrganizerParticipantId, campId, command.StartsAt,
                expansionOwnership, command.BringExpansionIds ?? [], now, cancellationToken);
            GatheringPublication.Request(gathering);
            await dbContext.SaveChangesAsync(cancellationToken);
            if (timeChanged) await notifications.NotifyTimeChangedAsync(publicId, cancellationToken);
            else if (beforeDetails != (gathering.MinimumPlayers, gathering.DesiredPlayers, gathering.MaximumPlayers,
                gathering.Description, gathering.CanTeachRules, gathering.GameSnapshotJson))
                await notifications.NotifyDetailsChangedAsync(publicId, cancellationToken);
            await notifications.NotifyPromotionsAsync(communityKey, publicId, promoted.Select(x => GatheringPromotion.Capture(x.Participant)), cancellationToken);
            await notifications.NotifyFullAsync(publicId, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        return new(gathering, promoted.Select(x => GatheringPromotion.Capture(x.Participant)).ToArray());
    }

    private Task<IReadOnlyList<CampBggImportDraftItem>> PrepareExpansionOwnershipAsync(
        GatheringGameSnapshot snapshot, IReadOnlyCollection<long> selected, IReadOnlyCollection<long> add,
        IReadOnlyCollection<long> bring, BotMode mode, CancellationToken ct)
    {
        if (bring.Count > 0 && mode != BotMode.Camp)
            throw new ArgumentException("Отметка кэмпа доступна только в кэмпе.");
        return gameSelection.ExpansionOwnershipAsync(snapshot, selected, add.Concat(bring).Distinct().ToArray(), ct);
    }

    private async Task SaveExpansionOwnershipAsync(long participantId, long? campId, DateTimeOffset starts,
        IReadOnlyList<CampBggImportDraftItem> ownership, IReadOnlyCollection<long> bring, DateTimeOffset now, CancellationToken ct)
    {
        if (ownership.Count > 0)
            await new ParticipantCollectionService(dbContext).UpsertAsync(participantId, ownership.ToArray(),
                CollectionItemSource.Manual, now, ct, preserveExisting: true);
        if (campId is { } id)
            foreach (var expansionId in bring.Distinct())
                await new CampContributionSelectionService(dbContext, participationPolicy, timeProvider)
                    .SetCommitmentAsync(id, participantId, expansionId, CollectionItemType.Expansion,
                        CampBringCommitment.Bringing, ct, starts);
    }

    public async Task<GameGathering> ChangeLifecycleAsync(Guid publicId, string communityKey,
        long telegramUserId, string action, string? reason, CancellationToken cancellationToken)
    {
        GameGathering gathering;
        var now = timeProvider.GetUtcNow();
        var cancelled = false;
        await using (var transaction = await dbContext.Database.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken))
        {
            gathering = await RequireManagedAsync(publicId, communityKey, telegramUserId, cancellationToken);
            switch (action.ToLowerInvariant())
            {
                case "close": GatheringRules.Close(gathering, now); break;
                case "reopen": GatheringRules.Reopen(gathering, now); break;
                case "cancel": GatheringRules.Cancel(gathering, reason, now); cancelled = true; break;
                default: throw new InvalidOperationException("Неизвестное действие со сбором.");
            }
            GatheringPublication.Request(gathering);
            await dbContext.SaveChangesAsync(cancellationToken);
            if (cancelled) await notifications.NotifyCancellationAsync(publicId, cancellationToken);
            await notifications.NotifyFullAsync(publicId, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        return gathering;
    }

    private async Task<GameGathering> RequireManagedAsync(Guid publicId, string communityKey,
        long telegramUserId, CancellationToken cancellationToken)
    {
        var gathering = await GatheringWriteStore.LockAsync(dbContext, publicId, communityKey,
            cancellationToken);
        GatheringAccessPolicy.RequireOrganizer(gathering, telegramUserId);
        return gathering;
    }

    private async Task EnsureCommunityMutationAllowedAsync(BotCommunity community, long telegramUserId,
        DateTimeOffset startsAt, CancellationToken cancellationToken)
    {
        if (community.Mode != BotMode.Camp) return;
        var camp = await dbContext.Camps.AsNoTracking().Include(x => x.BotChat)
            .SingleAsync(x => x.BotChatKey == community.Key, cancellationToken);
        var participantId = await dbContext.Participants.Where(x => x.TelegramUserId == telegramUserId)
            .Select(x => (long?)x.Id).SingleOrDefaultAsync(cancellationToken);
        if (participantId is null)
            throw new UnauthorizedAccessException("Сначала завершите регистрацию в кэмпе.");
        var localDate = CampRules.GetLocalGatheringDate(startsAt, community.TimeZoneId);
        CampOperatingWindow.RequireContains(camp, startsAt);
        await participationPolicy.RequireCompleteRegistrationAsync(camp.Id, participantId.Value,
            cancellationToken, localDate);
    }

    private Task<Participant> GetOrCreateParticipantAsync(TelegramMiniAppIdentity identity,
        string communityKey, CancellationToken cancellationToken) =>
        new ParticipantIdentityService(dbContext, timeProvider).GetOrCreateAsync(
            identity.TelegramUserId, identity.TelegramUsername, identity.DisplayName, communityKey, cancellationToken);
}
