using oyinQ.Bot.Integrations;
using oyinQ.Bot.Features.Collections;

namespace oyinQ.Bot.Integrations.BoardGameGeek;

public sealed record BggBaseGameSearchResult(
    long BggId,
    string Name,
    int? YearPublished,
    string? OriginalName = null);

public sealed record BggExpansion(long BggId, string Name, string? OriginalName = null,
    int? MinPlayers = null, int? MaxPlayers = null, CollectionItemSnapshot? Snapshot = null);

public sealed record BggGameDetails(
    ExternalGame Game,
    IReadOnlyList<BggExpansion> Expansions,
    bool ExpansionLookupIncomplete = false);

public sealed record BggOwnedExpansion(
    ExternalGame Expansion,
    IReadOnlyList<long> ParentBggIds);

public sealed record BggCollectionItem(
    ExternalGame Game,
    bool IsExpansion,
    IReadOnlyList<long> ParentBggIds);

public interface IBoardGameGeekClient
{
    Task<IReadOnlyList<BggBaseGameSearchResult>> SearchAsync(
        string query,
        CancellationToken cancellationToken);

    Task<BggGameDetails?> GetGameDetailsAsync(
        long bggId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<ExternalGame>> GetOwnedBaseGamesAsync(
        string username,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<BggOwnedExpansion>> GetOwnedExpansionsAsync(
        string username,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<BggCollectionItem>> GetCompleteOwnedItemsAsync(
        string username, CancellationToken cancellationToken, Func<int, int?, Task>? reportCounts = null) =>
        throw new NotSupportedException("Этот клиент не проверяет полноту коллекции BGG.");

    Task<IReadOnlyList<BggCollectionItem>> GetItemsByIdsAsync(
        IReadOnlyCollection<long> bggIds,
        CancellationToken cancellationToken);
}
