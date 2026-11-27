using Microsoft.EntityFrameworkCore;
using oyinQ.Bot.Data;
using oyinQ.Bot.Data.Entities;

namespace oyinQ.Bot.Features.Collections;

public sealed class CampBggImportWorker(
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider,
    ILogger<CampBggImportWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5), timeProvider);
        do
        {
            try
            {
                while (await ProcessOneAsync(stoppingToken)) { }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception exception)
            {
                logger.LogError(exception, "Camp BGG import worker iteration failed.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    internal async Task<bool> ProcessOneAsync(CancellationToken stoppingToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = timeProvider.GetUtcNow();
        var leaseId = Guid.NewGuid();
        CampBggImport? import;
        await using (var transaction = await dbContext.Database.BeginTransactionAsync(stoppingToken))
        {
            import = await dbContext.CampBggImports
                .FromSqlInterpolated($$"""
                    SELECT * FROM "CampBggImports"
                    WHERE ("Status" = 0 OR ("Status" = 1 AND "LeaseExpiresAt" < {{now}}))
                      AND "CancellationRequestedAt" IS NULL AND "ExpiresAt" > {{now}}
                    ORDER BY "CreatedAt" FOR UPDATE SKIP LOCKED LIMIT 1
                    """)
                .SingleOrDefaultAsync(stoppingToken);
            if (import is null)
            {
                await transaction.CommitAsync(stoppingToken);
                return false;
            }
            import.Status = CampBggImportStatus.Running;
            import.LeaseId = leaseId;
            import.LeaseExpiresAt = now.AddMinutes(30);
            import.Stage = BggImportStage.FetchingGames;
            import.FoundGames = 0;
            import.FoundExpansions = 0;
            import.AttemptCount++;
            import.Error = null;
            import.ProgressCurrent = 0;
            import.ProgressTotal = null;
            import.UpdatedAt = now;
            await dbContext.SaveChangesAsync(stoppingToken);
            await transaction.CommitAsync(stoppingToken);
        }

        try
        {
            var loader = scope.ServiceProvider.GetRequiredService<CampBggImportService>();
            async Task ReportProgress(BggImportProgress progress)
            {
                await dbContext.Entry(import).ReloadAsync(stoppingToken);
                if (import.LeaseId != leaseId)
                    throw new InvalidOperationException("Задача импорта передана другому обработчику.");
                if (import.CancellationRequestedAt is not null)
                    throw new OperationCanceledException("Импорт отменён пользователем.");
                import.Stage = progress.Stage;
                import.FoundGames = progress.FoundGames;
                import.FoundExpansions = progress.FoundExpansions;
                import.ProgressCurrent = progress.FoundGames + progress.FoundExpansions;
                import.ProgressTotal = progress.Stage == BggImportStage.Preparing ? import.ProgressCurrent : null;
                import.LeaseExpiresAt = timeProvider.GetUtcNow().AddMinutes(30);
                import.UpdatedAt = timeProvider.GetUtcNow();
                var changed = await dbContext.CampBggImports.Where(x => x.Id == import.Id && x.LeaseId == leaseId
                    && x.CancellationRequestedAt == null).ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.Stage, import.Stage).SetProperty(x => x.FoundGames, import.FoundGames)
                    .SetProperty(x => x.FoundExpansions, import.FoundExpansions).SetProperty(x => x.ProgressCurrent, import.ProgressCurrent)
                    .SetProperty(x => x.ProgressTotal, import.ProgressTotal).SetProperty(x => x.LeaseExpiresAt, import.LeaseExpiresAt)
                    .SetProperty(x => x.UpdatedAt, import.UpdatedAt), stoppingToken);
                if (changed == 0) throw new OperationCanceledException("Импорт отменён или передан другому обработчику.");
            }
            var draft = import.CampId is null
                ? await new ProfileBggCollectionSync(dbContext, timeProvider).LoadProfileDraftAsync(
                    import.ParticipantId, import.BggUsername, loader, ReportProgress, stoppingToken)
                : await loader.LoadDraftAsync(import.BggUsername, stoppingToken, ReportProgress);
            if (import.CampId is not null)
            {
            var camp = await dbContext.Camps.AsNoTracking().SingleAsync(x => x.Id == import.CampId, stoppingToken);
            var baseCollection = await new SharedCollectionReader(dbContext).ForCampAsync(camp, stoppingToken);
            var baseIds = baseCollection.Games.Select(x => x.BggId)
                .Concat(baseCollection.Games.SelectMany(x => x.Expansions).Select(x => x.BggId)).ToHashSet();
            var manualIds = (await dbContext.CampGameContributions.AsNoTracking()
                .Where(x => x.CampId == import.CampId && x.ParticipantId == import.ParticipantId
                    && x.Source == CollectionItemSource.Manual)
                .Select(x => new { x.BggId, x.ItemType }).ToArrayAsync(stoppingToken))
                .Select(x => (x.BggId, x.ItemType)).ToHashSet();
            draft = CampBggImportService.ClassifySkips(draft, baseIds, manualIds);
            }
            await dbContext.Entry(import).ReloadAsync(stoppingToken);
            if (import.LeaseId != leaseId) return true;
            if (import.CancellationRequestedAt is not null)
            {
                import.Status = CampBggImportStatus.Cancelled;
                import.Stage = BggImportStage.Cancelled;
            }
            else
            {
                import.DraftJson = CampBggImportDraftSerializer.Serialize(draft);
                import.ProgressCurrent = import.FoundGames + import.FoundExpansions;
                import.ProgressTotal = import.ProgressCurrent;
                import.Status = CampBggImportStatus.Completed;
                import.Stage = BggImportStage.Completed;
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
        {
            await dbContext.Entry(import).ReloadAsync(CancellationToken.None);
            if (import.LeaseId != leaseId) return true;
            import.Status = import.CancellationRequestedAt is null
                ? CampBggImportStatus.Failed : CampBggImportStatus.Cancelled;
            import.Stage = import.CancellationRequestedAt is null ? BggImportStage.Failed : BggImportStage.Cancelled;
            import.Error = exception.Message.Length <= 2000 ? exception.Message : exception.Message[..2000];
            logger.LogWarning(exception, "Camp BGG import {ImportPublicId} failed.", import.PublicId);
        }

        await using var completionTransaction = await dbContext.Database.BeginTransactionAsync(CancellationToken.None);
        import.LeaseId = null; import.LeaseExpiresAt = null; import.UpdatedAt = timeProvider.GetUtcNow();
        // Cancellation can commit after the last reload. Resolve it in the atomic write,
        // preserving cancelled data rather than publishing this worker's staged result.
        var completed = await dbContext.CampBggImports.Where(x => x.Id == import.Id && x.LeaseId == leaseId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.LeaseId, (Guid?)null).SetProperty(x => x.LeaseExpiresAt, (DateTimeOffset?)null)
                .SetProperty(x => x.Status, x => x.CancellationRequestedAt == null ? import.Status : CampBggImportStatus.Cancelled)
                .SetProperty(x => x.Stage, x => x.CancellationRequestedAt == null ? import.Stage : BggImportStage.Cancelled)
                .SetProperty(x => x.DraftJson, x => x.CancellationRequestedAt == null ? import.DraftJson : x.DraftJson)
                .SetProperty(x => x.Error, x => x.CancellationRequestedAt == null ? import.Error : x.Error)
                .SetProperty(x => x.ProgressCurrent, x => x.CancellationRequestedAt == null ? import.ProgressCurrent : x.ProgressCurrent)
                .SetProperty(x => x.ProgressTotal, x => x.CancellationRequestedAt == null ? import.ProgressTotal : x.ProgressTotal)
                .SetProperty(x => x.UpdatedAt, x => x.CancellationRequestedAt == null ? import.UpdatedAt : x.UpdatedAt), CancellationToken.None);
        dbContext.Entry(import).State = EntityState.Detached;
        if (completed == 0) return true;
        var savedStatus = await dbContext.CampBggImports.Where(x => x.Id == import.Id)
            .Select(x => x.Status).SingleAsync(CancellationToken.None);
        if (savedStatus == CampBggImportStatus.Completed)
        {
            var userId = await dbContext.Participants.Where(x => x.Id == import.ParticipantId).Select(x => x.TelegramUserId).SingleAsync(stoppingToken);
            var communityKey = import.CampId is { } campId ? await dbContext.Camps.Where(x => x.Id == campId).Select(x => x.BotChatKey).SingleAsync(stoppingToken) : null;
            await scope.ServiceProvider.GetRequiredService<oyinQ.Bot.Features.Notifications.NotificationService>().EnqueueAsync(
                new(userId, NotificationKind.ImportCompleted, import.PublicId.ToString("N"),
                    "Коллекция BGG загружена. Откройте «Моя коллекция» в профиле и подтвердите выбор игр.", CommunityKey: communityKey, ImportPublicId: import.PublicId), stoppingToken);
        }
        await completionTransaction.CommitAsync(CancellationToken.None);
        return true;
    }
}
