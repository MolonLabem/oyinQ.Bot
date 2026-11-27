using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Integrations;
using oyinQ.Bot.Integrations.BoardGameGeek;

namespace oyinQ.Bot.Features.Collections;

public sealed record BggImportProgress(BggImportStage Stage, int FoundGames, int FoundExpansions);

public sealed class CampBggImportService(IBoardGameGeekClient bggClient)
{
    public static CampBggImportDraft ClassifySkips(CampBggImportDraft draft,
        IReadOnlySet<long> baseCollectionIds,
        IReadOnlySet<(long BggId, CollectionItemType ItemType)> currentParticipantManualItems) =>
        draft with { Items = draft.Items.Select(item =>
        {
            if (item.SkipReason is CampImportSkipReason.InvalidOrUnsupportedItem or CampImportSkipReason.ProviderDataIncomplete) return item;
            if (currentParticipantManualItems.Contains((item.BggId, item.ItemType)))
                return item with { SelectedByDefault = false, SkipReason = CampImportSkipReason.AlreadyAddedManually };
            if (baseCollectionIds.Contains(item.BggId))
                return item with { SelectedByDefault = false, SkipReason = CampImportSkipReason.AlreadyInBaseCollection, IsOverridable = true };
            return item;
        }).ToArray() };

    public async Task<CampBggImportDraft> LoadDraftAsync(string username, CancellationToken cancellationToken,
        Func<BggImportProgress, Task>? reportProgress = null)
    {
        var selection = await LoadSelectionAsync(username, cancellationToken, reportProgress);
        return new CampBggImportDraft(
            CampBggImportDraft.CurrentVersion,
            username.Trim(),
            selection.Select(value => value.ToDraftItem()).ToArray());
    }

    public async Task<IReadOnlyList<CampImportSelectionItem>> LoadAuthoritativeSelectionAsync(
        string username, CancellationToken cancellationToken, Func<int, int?, Task>? reportCounts = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(username);
        var items = await bggClient.GetCompleteOwnedItemsAsync(username.Trim(), cancellationToken, reportCounts);
        var bases = items.Where(x => !x.IsExpansion).Select(x => x.Game.BggId).ToHashSet();
        return items.Select(item =>
        {
            var parent = item.ParentBggIds.FirstOrDefault(id => bases.Contains(id));
            if (parent == 0) parent = item.ParentBggIds.FirstOrDefault();
            return BggGameMapper.ToImportSelection(item.Game,
                item.IsExpansion ? CollectionItemType.Expansion : CollectionItemType.BaseGame,
                parent > 0 ? parent : null, item.ParentBggIds);
        }).ToArray();
    }

    public async Task<IReadOnlyList<CampImportSelectionItem>> LoadSelectionAsync(
        string username,
        CancellationToken cancellationToken,
        Func<BggImportProgress, Task>? reportProgress = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(username);

        // These are deliberately separate BGG collection requests. The default
        // collection response mixes item types and cannot preserve ownership of
        // expansions reliably.
        var baseGames = await bggClient.GetOwnedBaseGamesAsync(username.Trim(), cancellationToken);
        if (reportProgress is not null) await reportProgress(new(BggImportStage.FetchingExpansions, baseGames.Count, 0));
        var expansions = await bggClient.GetOwnedExpansionsAsync(username.Trim(), cancellationToken);
        if (reportProgress is not null) await reportProgress(new(BggImportStage.Preparing, baseGames.Count, expansions.Count));
        var ownedBaseIds = baseGames.Where(value => value.BggId is > 0)
            .Select(value => value.BggId!.Value)
            .ToHashSet();

        var items = new List<CampImportSelectionItem>();
        items.AddRange(baseGames.Where(value => value.BggId is > 0).Select(value =>
            BggGameMapper.ToImportSelection(value, CollectionItemType.BaseGame, null, null)));
        items.AddRange(expansions.Where(value => value.Expansion.BggId is > 0).Select(value =>
        {
            var parentIds = value.ParentBggIds.Where(x => x > 0).Distinct().ToArray();
            var parentId = parentIds.FirstOrDefault(ownedBaseIds.Contains);
            if (parentId <= 0) parentId = value.ParentBggIds.FirstOrDefault();
            return BggGameMapper.ToImportSelection(value.Expansion, CollectionItemType.Expansion,
                parentId > 0 ? parentId : null, parentIds);
        }));

        return items
            .DistinctBy(value => new { value.BggId, value.ItemType })
            .OrderBy(value => value.ItemType)
            .ThenBy(value => value.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

}
