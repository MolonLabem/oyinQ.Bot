using Microsoft.EntityFrameworkCore;
using oyinQ.Bot.Data;
using oyinQ.Bot.Data.Entities;

namespace oyinQ.Bot.Features.Gatherings;

public sealed class WishTimePublicationSignal : IDisposable
{
    private readonly SemaphoreSlim signal = new(0, 1);

    internal void Notify(WishTimeProposal row)
    {
        if (row.PublicationStatus != GatheringPublicationStatus.Pending) return;
        lock (signal)
            if (signal.CurrentCount == 0) signal.Release();
    }

    internal Task<bool> WaitAsync(CancellationToken ct) => signal.WaitAsync(TimeSpan.FromSeconds(15), ct);
    public void Dispose() => signal.Dispose();
}

public sealed class GatheringPublicationSignal : IDisposable
{
    private readonly SemaphoreSlim signal = new(0, 1);

    internal void Notify()
    {
        lock (signal)
            if (signal.CurrentCount == 0) signal.Release();
    }

    internal Task<bool> WaitAsync(CancellationToken ct) => signal.WaitAsync(TimeSpan.FromSeconds(15), ct);
    public void Dispose() => signal.Dispose();
}

public sealed class GatheringPublicationWorker(IServiceScopeFactory scopes, TimeProvider time, ILogger<GatheringPublicationWorker> logger,
    WishTimePublicationSignal signal, GatheringPublicationSignal gatherings) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(RunGatheringsAsync(stoppingToken), RunProposalsAsync(stoppingToken));

    private async Task RunGatheringsAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await PublishGatheringsAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception e) { logger.LogError(e, "Gathering publication recovery failed"); }
            await gatherings.WaitAsync(stoppingToken);
        }
    }

    private async Task PublishGatheringsAsync(CancellationToken ct)
    {
        Guid[] ids;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>(); var now = time.GetUtcNow();
            ids = await db.GameGatherings.AsNoTracking().Where(x => x.PublicationStatus == GatheringPublicationStatus.Pending
                || (x.PublicationStatus == GatheringPublicationStatus.Preparing || x.PublicationStatus == GatheringPublicationStatus.Delivering)
                    && (x.PublicationLeaseExpiresAt == null || x.PublicationLeaseExpiresAt <= now))
                .OrderBy(x => x.LastPublicationAttemptAt).ThenBy(x => x.Id).Select(x => x.PublicId).Take(100).ToArrayAsync(ct);
        }
        foreach (var id in ids)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<GatheringPublicationService>().PublishAsync(id, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception e) { logger.LogWarning(e, "Gathering {GatheringPublicId} publication recovery failed", id); }
        }
    }

    private async Task RunProposalsAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await PublishProposalsAsync(ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception e) { logger.LogError(e, "Proposal publication recovery failed"); }
            await signal.WaitAsync(ct);
        }
    }

    private async Task PublishProposalsAsync(CancellationToken ct)
    {
        List<(string Key, Guid Id)> proposals;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var now = time.GetUtcNow();
            var due = await db.WishTimeProposals.AsNoTracking()
                .Where(x => x.PublicationStatus == GatheringPublicationStatus.Pending
                    || x.PublicationStatus == GatheringPublicationStatus.Published && x.NextSlotExpiryAt <= now
                    || (x.PublicationStatus == GatheringPublicationStatus.Preparing || x.PublicationStatus == GatheringPublicationStatus.Delivering)
                        && (x.PublicationLeaseExpiresAt == null || x.PublicationLeaseExpiresAt <= now))
                .OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).Select(x => new { x.CommunityKey, x.Id }).Take(100).ToListAsync(ct);
            proposals = due.Select(x => (x.CommunityKey, x.Id)).ToList();
        }
        foreach (var (key, id) in proposals)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<WishTimePublication>().PublishAsync(key, id, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception e) { logger.LogWarning(e, "Proposal {Id} publication recovery failed", id); }
        }
    }
}
