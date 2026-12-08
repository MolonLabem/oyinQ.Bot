using Microsoft.EntityFrameworkCore;
using oyinQ.Bot.Data;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Communities;

namespace oyinQ.Bot.Features.Collections;

public sealed record CampBggImportView(
    Guid PublicId,
    CampBggImportStatus Status,
    string BggUsername,
    BggImportStage Stage,
    int FoundGames,
    int FoundExpansions,
    int ProgressCurrent,
    int? ProgressTotal,
    CampBggImportDraft? Draft,
    string? Error,
    DateTimeOffset UpdatedAt,
    DateTimeOffset ExpiresAt,
    CampImportOverrideResolution? OverrideResolution,
    bool HasSelectedOverridableItems,
    IReadOnlyList<string>? ProfileRemovals = null,
    string? ProfileRemovalToken = null);
public sealed record CampImportConfirmationResult(int Added, IReadOnlyDictionary<CampImportSkipReason, int> Skipped,
    bool HasOverridableItems, bool WasAlreadyConfirmed = false, int? Removed = null);
public sealed record ProfileBggImportSource(string BggUsername, DateTimeOffset LastImportedAt);

public sealed class CampBggImportCoordinator(
    AppDbContext dbContext,
    CampContributionSelectionService contributionService,
    CampParticipationPolicy participationPolicy,
    TimeProvider timeProvider)
{
    public Task<ProfileBggImportSource?> GetProfileSourceAsync(long participantId, CancellationToken cancellationToken) =>
        dbContext.CampBggImports.AsNoTracking()
            .Where(x => x.ParticipantId == participantId && x.CampId == null
                && x.Status == CampBggImportStatus.Confirmed)
            .OrderByDescending(x => x.UpdatedAt).ThenByDescending(x => x.Id)
            .Select(x => new ProfileBggImportSource(x.BggUsername, x.UpdatedAt))
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<CampBggImport> QueueAsync(long? campId, long participantId, string username,
        CancellationToken cancellationToken)
    {
        if (campId is { } eventId) await participationPolicy.RequireCompleteRegistrationAsync(eventId, participantId, cancellationToken);

        var now = timeProvider.GetUtcNow();
        await dbContext.CampBggImports
            .Where(x => x.CampId == campId && x.ParticipantId == participantId
                && (x.Status == CampBggImportStatus.Queued || x.Status == CampBggImportStatus.Running)
                && x.ExpiresAt <= now)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Status, CampBggImportStatus.Cancelled)
                .SetProperty(x => x.Stage, BggImportStage.Cancelled)
                .SetProperty(x => x.UpdatedAt, now), cancellationToken);
        var active = await dbContext.CampBggImports.AsNoTracking()
            .Where(x => x.CampId == campId && x.ParticipantId == participantId
                && (x.Status == CampBggImportStatus.Queued || x.Status == CampBggImportStatus.Running))
            .OrderBy(x => x.CreatedAt).FirstOrDefaultAsync(cancellationToken);
        if (active is not null) return active;
        var import = new CampBggImport
        {
            PublicId = Guid.NewGuid(), CampId = campId, ParticipantId = participantId,
            BggUsername = username, Status = CampBggImportStatus.Queued,
            Stage = BggImportStage.Queued,
            CreatedAt = now, UpdatedAt = now, ExpiresAt = now.AddDays(7)
        };
        dbContext.CampBggImports.Add(import);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            return import;
        }
        catch (DbUpdateException)
        {
            dbContext.Entry(import).State = EntityState.Detached;
            return await dbContext.CampBggImports.AsNoTracking()
                .Where(x => x.CampId == campId && x.ParticipantId == participantId
                    && (x.Status == CampBggImportStatus.Queued || x.Status == CampBggImportStatus.Running))
                .OrderBy(x => x.CreatedAt).FirstAsync(cancellationToken);
        }
    }

    public async Task<CampBggImportView> GetAsync(Guid publicId, long? campId, long participantId,
        CancellationToken cancellationToken)
    {
        var import = await RequireOwnedAsync(publicId, campId, participantId, cancellationToken);
        var draft = import.Status is CampBggImportStatus.Completed or CampBggImportStatus.Confirmed
            ? CampBggImportDraftSerializer.Deserialize(import.DraftJson) : null;
        var profileRemovals = campId is null && import.Status == CampBggImportStatus.Completed && draft is not null
            ? await new ProfileBggCollectionSync(dbContext, timeProvider).PreviewRemovalsForConfirmationAsync(
                participantId, draft, import.BggUsername, cancellationToken) : null;
        return new CampBggImportView(import.PublicId, import.Status, import.BggUsername,
            import.Stage, import.FoundGames, import.FoundExpansions, import.ProgressCurrent, import.ProgressTotal,
            draft is null ? null : draft with { ProfileOwnership = null },
            import.Status == CampBggImportStatus.Failed
                ? "Не удалось загрузить коллекцию BGG. Сохранённые игры не изменены; попробуйте ещё раз позже."
                : null,
            import.UpdatedAt, import.ExpiresAt, import.OverrideResolution,
            import.ConfirmationJson is not null
                && CampBggImportConfirmationSerializer.Deserialize(import.ConfirmationJson)
                    .SelectedOverridableItems.Count > 0, profileRemovals?.Names, profileRemovals?.Token);
    }

    public async Task<CampImportConfirmationResult> ConfirmAsync(Guid publicId, long? campId, long participantId,
        IReadOnlyCollection<long> selectedBaseGameIds, IReadOnlyCollection<long> selectedExpansionIds,
        CancellationToken cancellationToken, string? reviewedRemovals = null)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        // Confirmation can remove a promised box and invalidate gatherings. Match
        // attendance/withdrawal lock order before locking the import itself.
        if (campId is { } lockedCampId && dbContext.Database.IsNpgsql())
            await dbContext.Camps.FromSqlInterpolated($"SELECT * FROM \"Camps\" WHERE \"Id\" = {lockedCampId} FOR UPDATE")
                .AsNoTracking().SingleAsync(cancellationToken);
        var import = await LockedImportQuery(publicId)
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new KeyNotFoundException("Импорт не найден.");
        EnsureOwner(import, campId, participantId);
        if (import.Status == CampBggImportStatus.Confirmed)
        {
            var confirmedDraft = CampBggImportDraftSerializer.Deserialize(import.DraftJson);
            var replayConfirmation = import.ConfirmationJson is null
                ? await RecoverConfirmationAsync(import, confirmedDraft, cancellationToken)
                : CampBggImportConfirmationSerializer.Deserialize(import.ConfirmationJson);
            if (import.ConfirmationJson is null)
            {
                import.ConfirmationJson = CampBggImportConfirmationSerializer.Serialize(replayConfirmation);
                await dbContext.SaveChangesAsync(cancellationToken);
            }
            await transaction.CommitAsync(cancellationToken);
            return Result(replayConfirmation) with { WasAlreadyConfirmed = true };
        }
        if (import.ExpiresAt <= timeProvider.GetUtcNow()) throw new InvalidOperationException("Черновик импорта истёк.");
        if (import.CancellationRequestedAt is not null || import.Status != CampBggImportStatus.Completed) throw new InvalidOperationException("Импорт ещё не готов.");
        var draft = CampBggImportDraftSerializer.Deserialize(import.DraftJson);
        var selected = draft.Items.Where(x => x.ItemType == CollectionItemType.BaseGame
            ? selectedBaseGameIds.Contains(x.BggId) : selectedExpansionIds.Contains(x.BggId)).ToArray();
        if (selectedBaseGameIds.Any(id => !draft.Items.Any(x => x.BggId == id && x.ItemType == CollectionItemType.BaseGame))
            || selectedExpansionIds.Any(id => !draft.Items.Any(x => x.BggId == id && x.ItemType == CollectionItemType.Expansion)))
            throw new InvalidOperationException("Выбранный BGG ID отсутствует в серверном черновике импорта.");
        if (selected.Any(x => x.SkipReason is CampImportSkipReason.InvalidOrUnsupportedItem or CampImportSkipReason.ProviderDataIncomplete))
            throw new InvalidOperationException("Нельзя импортировать элементы, которые BGG не подтвердил как поддерживаемые игры.");
        if (campId is { } contributionCampId) await contributionService.ConfirmImportAsync(contributionCampId, participantId, draft,
            selectedBaseGameIds, selectedExpansionIds, timeProvider.GetUtcNow(), cancellationToken);
        int? removed = campId is null ? await new ProfileBggCollectionSync(dbContext, timeProvider)
            .StageRemovalsForConfirmationAsync(participantId, draft, import.BggUsername, reviewedRemovals, cancellationToken) : null;
        await new ParticipantCollectionService(dbContext).UpsertAsync(participantId, selected,
            CollectionItemSource.BggImport, timeProvider.GetUtcNow(), cancellationToken,
            bggSourceUsername: import.BggUsername);
        var confirmation = BuildConfirmation(draft, selectedBaseGameIds, selectedExpansionIds) with { Removed = removed };
        import.Status = CampBggImportStatus.Confirmed;
        import.ConfirmationJson = CampBggImportConfirmationSerializer.Serialize(confirmation);
        import.UpdatedAt = timeProvider.GetUtcNow();
        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Result(confirmation);
    }

    public async Task ResolveBaseDuplicatesAsync(Guid publicId, long? campId, long participantId,
        CampImportOverrideResolution resolution, CancellationToken cancellationToken)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        var import = await LockedImportQuery(publicId)
            .SingleOrDefaultAsync(cancellationToken) ?? throw new KeyNotFoundException("Импорт не найден.");
        EnsureOwner(import, campId, participantId);
        if (import.Status != CampBggImportStatus.Confirmed) throw new InvalidOperationException("Сначала подтвердите импорт.");
        if (import.OverrideResolution is not null) { await transaction.CommitAsync(cancellationToken); return; }
        if (campId is { } eventId) await participationPolicy.RequireCompleteRegistrationAsync(eventId, participantId, cancellationToken);
        var draft = CampBggImportDraftSerializer.Deserialize(import.DraftJson);
        var confirmation = import.ConfirmationJson is null
            ? await RecoverConfirmationAsync(import, draft, cancellationToken)
            : CampBggImportConfirmationSerializer.Deserialize(import.ConfirmationJson);
        if (confirmation.SelectedOverridableItems.Count == 0)
            throw new InvalidOperationException("В импорте нет копий, которые можно добавить.");
        if (resolution == CampImportOverrideResolution.AddPersonalCopies && campId is not null)
            await contributionService.AddSoftSkippedCopiesAsync(campId!.Value, participantId, draft,
                confirmation.SelectedOverridableItems,
                timeProvider.GetUtcNow(), cancellationToken);
        import.OverrideResolution = resolution;
        import.OverrideResolvedAt = timeProvider.GetUtcNow();
        import.UpdatedAt = timeProvider.GetUtcNow();
        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task ResolveBaseDuplicatesFromTelegramAsync(Guid publicId, long telegramUserId,
        CampImportOverrideResolution resolution, CancellationToken cancellationToken)
    {
        var owned = await dbContext.CampBggImports.AsNoTracking()
            .Where(x => x.PublicId == publicId && x.Participant.TelegramUserId == telegramUserId)
            .Select(x => new { x.CampId, x.ParticipantId }).SingleOrDefaultAsync(cancellationToken)
            ?? throw new UnauthorizedAccessException("Импорт принадлежит другому участнику.");
        await ResolveBaseDuplicatesAsync(publicId, owned.CampId, owned.ParticipantId, resolution,
            cancellationToken);
    }

    public static CampBggImportConfirmation BuildConfirmation(CampBggImportDraft draft,
        IReadOnlyCollection<long> selectedBaseIds, IReadOnlyCollection<long> selectedExpansionIds)
    {
        var selectedBase = selectedBaseIds.ToHashSet(); var selectedExpansions = selectedExpansionIds.ToHashSet();
        var added = draft.Items.Count(x => x.SkipReason is null && (x.ItemType == CollectionItemType.BaseGame
            ? selectedBase.Contains(x.BggId) : selectedExpansions.Contains(x.BggId)));
        var skipped = draft.Items.Where(x => x.SkipReason.HasValue).GroupBy(x => x.SkipReason!.Value)
            .ToDictionary(x => x.Key, x => x.Count());
        var overridable = draft.Items.Where(x => x.SkipReason == CampImportSkipReason.AlreadyInBaseCollection
                && x.IsOverridable && (x.ItemType == CollectionItemType.BaseGame
                    ? selectedBase.Contains(x.BggId) : selectedExpansions.Contains(x.BggId)))
            .Select(x => new CampImportItemKey(x.BggId, x.ItemType)).ToArray();
        return new CampBggImportConfirmation(CampBggImportConfirmation.CurrentVersion,
            selectedBase.Order().ToArray(), selectedExpansions.Order().ToArray(), overridable, added, skipped);
    }

    private static CampImportConfirmationResult Result(CampBggImportConfirmation confirmation) =>
        new(confirmation.Added, confirmation.Skipped, confirmation.SelectedOverridableItems.Count > 0, Removed: confirmation.Removed);

    private async Task<CampBggImportConfirmation> RecoverConfirmationAsync(CampBggImport import,
        CampBggImportDraft draft, CancellationToken cancellationToken)
    {
        var applied = await dbContext.CampGameContributions.AsNoTracking()
            .Where(x => x.CampId == import.CampId && x.ParticipantId == import.ParticipantId
                && x.Source == CollectionItemSource.BggImport)
            .Select(x => new { x.BggId, x.ItemType }).ToArrayAsync(cancellationToken);
        var keys = applied.Select(x => (x.BggId, x.ItemType)).ToHashSet();
        var selectedBase = draft.Items.Where(x => x.ItemType == CollectionItemType.BaseGame
                && x.SkipReason is null && keys.Contains((x.BggId, x.ItemType)))
            .Select(x => x.BggId).ToArray();
        var selectedExpansions = draft.Items.Where(x => x.ItemType == CollectionItemType.Expansion
                && x.SkipReason is null && keys.Contains((x.BggId, x.ItemType)))
            .Select(x => x.BggId).ToArray();
        return BuildConfirmation(draft, selectedBase, selectedExpansions);
    }

    public async Task<CampBggImportStatus> CancelAsync(Guid publicId, long? campId, long participantId,
        CancellationToken cancellationToken)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        var import = await LockedImportQuery(publicId).SingleOrDefaultAsync(cancellationToken)
            ?? throw new KeyNotFoundException("Импорт не найден.");
        EnsureOwner(import, campId, participantId);
        if (import.Status is not (CampBggImportStatus.Confirmed or CampBggImportStatus.Cancelled))
        {
            var now = timeProvider.GetUtcNow();
            import.Status = CampBggImportStatus.Cancelled;
            import.Stage = BggImportStage.Cancelled;
            import.CancellationRequestedAt = now;
            // A worker that already read the draft must lose its right to publish it.
            import.LeaseId = null;
            import.LeaseExpiresAt = null;
            import.UpdatedAt = now;
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return import.Status;
    }

    public async Task RetryAsync(Guid publicId, long? campId, long participantId,
        CancellationToken cancellationToken)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        var import = await LockedImportQuery(publicId).SingleOrDefaultAsync(cancellationToken)
            ?? throw new KeyNotFoundException("Импорт не найден.");
        EnsureOwner(import, campId, participantId);
        if (import.Status != CampBggImportStatus.Failed) throw new InvalidOperationException("Повтор доступен только после ошибки.");
        if (campId is { } eventId) await participationPolicy.RequireCompleteRegistrationAsync(eventId, participantId, cancellationToken);
        var now = timeProvider.GetUtcNow();
        import.Status = CampBggImportStatus.Queued;
        import.Stage = BggImportStage.Queued;
        import.FoundGames = 0; import.FoundExpansions = 0;
        import.Error = null; import.LeaseId = null; import.LeaseExpiresAt = null;
        import.CancellationRequestedAt = null; import.UpdatedAt = now; import.ExpiresAt = now.AddDays(7);
        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private IQueryable<CampBggImport> LockedImportQuery(Guid publicId) => dbContext.Database.IsRelational()
        ? dbContext.CampBggImports.FromSqlInterpolated($"SELECT * FROM \"CampBggImports\" WHERE \"PublicId\" = {publicId} FOR UPDATE")
        : dbContext.CampBggImports.Where(x => x.PublicId == publicId);

    private async Task<CampBggImport> RequireOwnedAsync(Guid publicId, long? campId, long participantId,
        CancellationToken cancellationToken)
    {
        var import = await dbContext.CampBggImports.SingleOrDefaultAsync(x => x.PublicId == publicId,
            cancellationToken) ?? throw new KeyNotFoundException("Импорт не найден.");
        EnsureOwner(import, campId, participantId);
        return import;
    }

    public static void EnsureOwner(CampBggImport import, long? campId, long participantId)
    {
        if (import.CampId != campId || import.ParticipantId != participantId)
            throw new UnauthorizedAccessException("Импорт принадлежит другому участнику или кэмпу.");
    }
}
