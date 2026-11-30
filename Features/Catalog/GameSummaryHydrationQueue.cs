using System.Threading.Channels;

namespace oyinQ.Bot.Features.Catalog;

public sealed class GameSummaryHydrationQueue
{
    private const int Capacity = 8;
    private readonly Channel<long> requests = Channel.CreateBounded<long>(new BoundedChannelOptions(Capacity)
        { SingleReader = true });
    private readonly HashSet<long> pending = [];

    internal bool Request(long bggId)
    {
        lock (pending)
        {
            if (pending.Contains(bggId)) return true;
            if (pending.Count >= Capacity || !requests.Writer.TryWrite(bggId)) return false;
            pending.Add(bggId);
            return true;
        }
    }

    internal async Task ProcessNextAsync(Func<long, CancellationToken, Task> hydrate, CancellationToken ct)
    {
        var bggId = await requests.Reader.ReadAsync(ct);
        try { await hydrate(bggId, ct); }
        finally
        {
            lock (pending) pending.Remove(bggId);
        }
    }
}
