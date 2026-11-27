using Microsoft.EntityFrameworkCore;
using oyinQ.Bot.Data;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Integrations.BoardGameGeek;

namespace oyinQ.Bot.Features.Collections;

public sealed record ClubBggImportView(Guid PublicId, string BggUsername, ClubBggImportStatus Status,
    BggImportStage Stage, int FoundGames, int FoundExpansions, int ProgressCurrent, int ProgressTotal,
    int AddedGames, int AddedExpansions, int OrphanExpansions,
    string? Error, DateTimeOffset UpdatedAt);

public sealed record ClubBggImportMergeResult(ClubCollectionDocument Document, int AddedGames,
    int AddedExpansions, int OrphanExpansions);

public sealed partial class ClubBggImportService(AppDbContext dbContext, CampBggImportService loader,
    TimeProvider timeProvider, ILogger<ClubBggImportService> logger)
{
    private static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(30);

    public async Task<ClubBggImportView> QueueAsync(long clubId, string input,
        CancellationToken cancellationToken)
    {
        var username = BggUsernameParser.Parse(input)
            ?? throw new InvalidOperationException("Введите имя пользователя BGG или ссылку на его профиль.");
        if (!await dbContext.Clubs.AsNoTracking().AnyAsync(x => x.Id == clubId, cancellationToken))
            throw new KeyNotFoundException("Клуб не найден.");
        (await dbContext.Clubs.AsNoTracking().SingleAsync(x => x.Id == clubId, cancellationToken)).EnsureOwnCollection();
        var existing = await dbContext.ClubBggImports.SingleOrDefaultAsync(x => x.ClubId == clubId
            && (x.Status == ClubBggImportStatus.Queued || x.Status == ClubBggImportStatus.Running), cancellationToken);
        if (existing is not null) return ToView(existing);
        var now = timeProvider.GetUtcNow();
        var job = new ClubBggImport { PublicId = Guid.NewGuid(), ClubId = clubId, BggUsername = username,
            Status = ClubBggImportStatus.Queued, Stage = BggImportStage.Queued, CreatedAt = now, UpdatedAt = now };
        dbContext.ClubBggImports.Add(job);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            return ToView(job);
        }
        catch (DbUpdateException)
        {
            dbContext.Entry(job).State = EntityState.Detached;
            return ToView(await dbContext.ClubBggImports.AsNoTracking().SingleAsync(x => x.ClubId == clubId
                && (x.Status == ClubBggImportStatus.Queued || x.Status == ClubBggImportStatus.Running), cancellationToken));
        }
    }

    public async Task<ClubBggImportView> GetAsync(Guid publicId, long clubId,
        CancellationToken cancellationToken) => ToView(await dbContext.ClubBggImports.AsNoTracking()
        .SingleOrDefaultAsync(x => x.PublicId == publicId && x.ClubId == clubId, cancellationToken)
        ?? throw new KeyNotFoundException("Импорт не найден."));

    public async Task<bool> ProcessOneAsync(CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var leaseId = Guid.NewGuid();
        ClubBggImport? job;
        await using (var claim = await dbContext.Database.BeginTransactionAsync(cancellationToken))
        {
            job = await dbContext.ClubBggImports.FromSqlInterpolated($$"""
                SELECT * FROM "ClubBggImports"
                WHERE "Status" = 0 OR ("Status" = 1 AND "LeaseExpiresAt" < {{now}})
                ORDER BY "CreatedAt" FOR UPDATE SKIP LOCKED LIMIT 1
                """).SingleOrDefaultAsync(cancellationToken);
            if (job is null) { await claim.CommitAsync(cancellationToken); return false; }
            job.Status = ClubBggImportStatus.Running;
            job.LeaseId = leaseId;
            job.LeaseExpiresAt = now.Add(LeaseDuration);
            job.Stage = BggImportStage.FetchingGames;
            job.FoundGames = 0;
            job.FoundExpansions = 0;
            job.ProgressCurrent = 0;
            job.ProgressTotal = 0;
            job.Error = null;
            job.UpdatedAt = now;
            await dbContext.SaveChangesAsync(cancellationToken);
            await claim.CommitAsync(cancellationToken);
        }

        try
        {
            var selection = await loader.LoadAuthoritativeSelectionAsync(job.BggUsername, cancellationToken,
                async (games, expansions) =>
                {
                    var updated = timeProvider.GetUtcNow();
                    var total = games + expansions.GetValueOrDefault();
                    var stage = expansions.HasValue ? BggImportStage.Preparing : BggImportStage.FetchingExpansions;
                    var changed = await dbContext.ClubBggImports.Where(x => x.Id == job.Id && x.LeaseId == leaseId)
                        .ExecuteUpdateAsync(set => set.SetProperty(x => x.Stage, stage)
                            .SetProperty(x => x.FoundGames, games).SetProperty(x => x.FoundExpansions, expansions.GetValueOrDefault())
                            .SetProperty(x => x.ProgressCurrent, total).SetProperty(x => x.ProgressTotal, expansions.HasValue ? total : 0)
                            .SetProperty(x => x.UpdatedAt, updated).SetProperty(x => x.LeaseExpiresAt, updated.Add(LeaseDuration)),
                            cancellationToken);
                    if (changed == 0) throw new InvalidOperationException("Импорт передан другому обработчику.");
                });
            dbContext.ChangeTracker.Clear();
            await using var finalize = await dbContext.Database.BeginTransactionAsync(cancellationToken);
            job = await dbContext.ClubBggImports
                .FromSqlInterpolated($"SELECT * FROM \"ClubBggImports\" WHERE \"Id\" = {job.Id} FOR UPDATE")
                .SingleAsync(cancellationToken);
            if (job.LeaseId != leaseId) { await finalize.CommitAsync(cancellationToken); return true; }
            var club = await dbContext.Clubs
                .FromSqlInterpolated($"SELECT * FROM \"Clubs\" WHERE \"Id\" = {job.ClubId} FOR UPDATE")
                .SingleAsync(cancellationToken);
            club.EnsureOwnCollection();
            if (!await dbContext.OyinQCommunities.AnyAsync(x => x.Key == club.BotChatKey && x.IsActive && x.DeletedAt == null, cancellationToken))
                throw new InvalidOperationException("Клуб больше не активен.");
            ClubLiveCollection.Initialize(club);
            var merged = Merge(club.ReadCollection(), selection);
            job.SourceCollectionJson = ClubBggSources.Serialize(job.BggUsername, selection);
            job.FoundGames = selection.Count(x => x.ItemType == CollectionItemType.BaseGame);
            job.FoundExpansions = selection.Count - job.FoundGames;
            job.AddedGames = merged.AddedGames;
            job.AddedExpansions = merged.AddedExpansions;
            job.OrphanExpansions = merged.OrphanExpansions;
            job.ProgressCurrent = job.FoundGames + job.FoundExpansions;
            job.ProgressTotal = job.ProgressCurrent;
            job.Stage = BggImportStage.Completed;
            job.Status = ClubBggImportStatus.Completed;
            job.LeaseId = null;
            job.LeaseExpiresAt = null;
            job.UpdatedAt = timeProvider.GetUtcNow();
            await dbContext.SaveChangesAsync(cancellationToken);
            await ClubLiveCollection.RebuildAsync(dbContext, club, timeProvider.GetUtcNow(), cancellationToken);
            await finalize.CommitAsync(cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            dbContext.ChangeTracker.Clear();
            await using var failed = await dbContext.Database.BeginTransactionAsync(CancellationToken.None);
            job = await dbContext.ClubBggImports
                .FromSqlInterpolated($"SELECT * FROM \"ClubBggImports\" WHERE \"Id\" = {job.Id} FOR UPDATE")
                .SingleAsync(CancellationToken.None);
            if (job.LeaseId == leaseId)
            {
                job.Status = ClubBggImportStatus.Failed;
                job.Stage = BggImportStage.Failed;
                job.Error = exception.Message[..Math.Min(2000, exception.Message.Length)];
                job.LeaseId = null;
                job.LeaseExpiresAt = null;
                job.UpdatedAt = timeProvider.GetUtcNow();
                await dbContext.SaveChangesAsync(CancellationToken.None);
            }
            await failed.CommitAsync(CancellationToken.None);
            logger.LogWarning(exception, "Club BGG import {ImportPublicId} failed.", job.PublicId);
        }
        return true;
    }

    public static ClubBggImportMergeResult Merge(ClubCollectionDocument current,
        IReadOnlyCollection<CampImportSelectionItem> imported) =>
        ClubCollectionEditor.Merge(current, imported.Select(item => item.ToDraftItem()), refreshMetadata: true);

    private static ClubBggImportView ToView(ClubBggImport job) => new(job.PublicId, job.BggUsername,
        job.Status, job.Stage, job.FoundGames, job.FoundExpansions, job.ProgressCurrent, job.ProgressTotal,
        job.AddedGames, job.AddedExpansions, job.OrphanExpansions,
        job.Status == ClubBggImportStatus.Failed ? "Не удалось загрузить коллекцию BGG. Сохранённые игры не изменены; попробуйте ещё раз позже." : null,
        job.UpdatedAt);
}
