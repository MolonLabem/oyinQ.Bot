using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using System.Text;
using oyinQ.Bot.Data;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Integrations.Telegram;

namespace oyinQ.Bot.Features.Collections;

public sealed record ProfileBggSyncTarget(long ParticipantId, IReadOnlyList<string> Accounts, int ConfirmedImportCount, long OwnershipRevision);
public sealed record ProfileBggInventory(IReadOnlyList<ProfileBggSyncTarget> Targets, int WithoutConfirmedAccount);
public sealed record ProfileBggSyncResult(int Added, int Removed, int Protected, int Unattributed);

public sealed class ProfileBggCollectionSync(AppDbContext db, TimeProvider timeProvider)
{
    private static readonly StringComparer AccountComparer = StringComparer.OrdinalIgnoreCase;

    private IQueryable<CampBggImport> ConfirmedImports =>
        db.CampBggImports.AsNoTracking().Where(x => x.Status == CampBggImportStatus.Confirmed
            && x.CancellationRequestedAt == null && x.Participant.DeletedAt == null);

    public async Task<ProfileBggInventory> DiscoverAsync(CancellationToken ct)
    {
        var active = await db.Participants.CountAsync(x => x.DeletedAt == null, ct);
        var imports = await ConfirmedImports.Select(x => new { x.ParticipantId, x.BggUsername, x.Participant.BggOwnershipRevision }).ToArrayAsync(ct);
        var targets = imports.GroupBy(x => x.ParticipantId)
            .Select(group => new ProfileBggSyncTarget(group.Key, Accounts(group.Select(x => x.BggUsername)), group.Count(), group.First().BggOwnershipRevision))
            .Where(x => x.Accounts.Count > 0).OrderBy(x => x.ParticipantId).ToArray();
        return new(targets, active - targets.Length);
    }

    private static string[] Accounts(IEnumerable<string> values)
    {
        var names = values.Select(x => x.Trim()).Distinct(AccountComparer).Order(AccountComparer).ToArray();
        // An unnamed confirmed source makes the union incomplete.
        return names.Any(string.IsNullOrEmpty) ? [] : names;
    }

    public async Task<ProfileBggSyncResult> ApplyAsync(ProfileBggSyncTarget target,
        IReadOnlyDictionary<string, IReadOnlyList<CampImportSelectionItem>> ownedByAccount, bool apply, CancellationToken ct)
    {
        await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        await ParticipantWriteStore.RequireActiveAsync(db, target.ParticipantId, ct);
        var revision = await ReadRevisionAsync(target.ParticipantId, ct);
        if (revision != target.OwnershipRevision) throw StaleOwnership();
        var imports = await ConfirmedImports.Where(x => x.ParticipantId == target.ParticipantId)
            .Select(x => new { x.BggUsername, LegacyConfirmation = x.CampId == null ? x.ConfirmationJson : null }).ToArrayAsync(ct);
        var accounts = Accounts(imports.Select(x => x.BggUsername)).ToHashSet(AccountComparer);
        if (imports.Length != target.ConfirmedImportCount || accounts.Count == 0 || !accounts.SetEquals(target.Accounts) || !accounts.SetEquals(ownedByAccount.Keys)
            || accounts.Count != ownedByAccount.Count)
            throw new InvalidOperationException("Набор подтверждённых аккаунтов BGG изменился или загружен не полностью.");

        var owned = new Dictionary<(long, CollectionItemType), (string Account, CampBggImportDraftItem Item)>();
        foreach (var (account, items) in ownedByAccount.OrderBy(x => x.Key, AccountComparer))
            foreach (var item in items)
            {
                if (item.BggId <= 0 || !Enum.IsDefined(item.ItemType) || string.IsNullOrWhiteSpace(item.Name))
                    throw new InvalidOperationException("BGG вернул неполные данные коллекции.");
                owned.TryAdd((item.BggId, item.ItemType), (account, item.ToDraftItem()));
            }

        var rows = await db.ParticipantCollectionItems.Where(x => x.ParticipantId == target.ParticipantId)
            .ToDictionaryAsync(x => (x.BggId, x.ItemType), ct);
        var (removals, protectedCount, unattributed) = await PlanRemovalsAsync(target.ParticipantId, accounts,
            imports.Select(x => x.LegacyConfirmation), rows, owned.Keys.ToHashSet(), ct);
        var additions = owned.Where(x => !rows.ContainsKey(x.Key)).Select(x => x.Value).ToArray();
        if (apply && (removals.Count > 0 || additions.Length > 0))
        {
            db.RemoveRange(removals);
            await new ParticipantCollectionService(db).UpsertAsync(target.ParticipantId,
                additions.Select(x => x.Item).ToArray(), CollectionItemSource.BggImport, timeProvider.GetUtcNow(), ct);
            var addedRows = db.ParticipantCollectionItems.Local.Where(x => x.ParticipantId == target.ParticipantId)
                .ToDictionary(x => (x.BggId, x.ItemType));
            foreach (var (account, item) in additions)
                addedRows[(item.BggId, item.ItemType)].BggSourceUsername = account;
            await db.SaveChangesAsync(ct);
        }
        if (apply) await AdvanceRevisionAsync(target.ParticipantId, revision, ct);
        if (transaction != null) await transaction.CommitAsync(ct);
        return new(additions.Length, removals.Count, protectedCount, unattributed);
    }

    public async Task<CampBggImportDraft> LoadProfileDraftAsync(long participantId, string username,
        CampBggImportService loader, Func<BggImportProgress, Task> progress, CancellationToken ct)
    {
        var revision = await ReadRevisionAsync(participantId, ct);
        var previous = await ConfirmedImports.Where(x => x.ParticipantId == participantId)
            .Select(x => x.BggUsername).ToArrayAsync(ct);
        var accounts = Accounts(previous.Append(username));
        var current = await loader.LoadAuthoritativeSelectionAsync(username, ct);
        var bases = current.Count(x => x.ItemType == CollectionItemType.BaseGame);
        await progress(new(BggImportStage.Preparing, bases, current.Count - bases));
        var otherOwned = new HashSet<CampImportItemKey>();
        foreach (var account in accounts.Where(x => !AccountComparer.Equals(x, username)))
        {
            var other = await loader.LoadAuthoritativeSelectionAsync(account, ct);
            otherOwned.UnionWith(other.Select(x => new CampImportItemKey(x.BggId, x.ItemType)));
            await progress(new(BggImportStage.Preparing, bases, current.Count - bases));
        }
        return new(CampBggImportDraft.CurrentVersion, username, current.Select(x => x.ToDraftItem()).ToArray(),
            accounts.Length == 0 ? null : new(accounts, previous.Length, otherOwned.ToArray(), revision));
    }

    public async Task<(IReadOnlyList<string> Names, string Token)?> PreviewRemovalsForConfirmationAsync(long participantId, CampBggImportDraft draft,
        string username, CancellationToken ct)
    {
        var plan = await PlanConfirmationRemovalsAsync(participantId, draft, username, ct);
        return plan is { } current
            ? (current.Removals.Select(item => item.ReadSnapshot().Name).Order(StringComparer.CurrentCultureIgnoreCase).ToArray(), RemovalToken(current.Removals))
            : null;
    }

    public async Task<int> StageRemovalsForConfirmationAsync(long participantId, CampBggImportDraft draft,
        string username, string? reviewedRemovals, CancellationToken ct)
    {
        await ParticipantWriteStore.RequireActiveAsync(db, participantId, ct);
        var (removals, revision) = await PlanConfirmationRemovalsAsync(participantId, draft, username, ct)
            ?? throw StaleOwnership();
        if (reviewedRemovals is not null && !StringComparer.Ordinal.Equals(reviewedRemovals, RemovalToken(removals)))
            throw new InvalidOperationException("Список удаляемых игр изменился. Проверьте обновлённый список и подтвердите сверку ещё раз.");
        if (draft.ProfileOwnership is null) return 0;
        db.RemoveRange(removals);
        await AdvanceRevisionAsync(participantId, revision, ct);
        return removals.Count;
    }

    private static string RemovalToken(IEnumerable<ParticipantCollectionItem> removals)
    {
        var orderedKeys = removals.OrderBy(item => item.BggId).ThenBy(item => item.ItemType)
            .Select(item => FormattableString.Invariant($"{item.BggId}:{(int)item.ItemType}"));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(',', orderedKeys))));
    }

    private async Task<(List<ParticipantCollectionItem> Removals, long Revision)?> PlanConfirmationRemovalsAsync(
        long participantId, CampBggImportDraft draft, string username, CancellationToken ct)
    {
        var revision = await ReadRevisionAsync(participantId, ct);
        if (draft.ProfileOwnership is not { } proof) return revision == 0 ? ([], revision) : null;
        if (proof.OwnershipRevision != revision) return null;
        var previous = await ConfirmedImports.Where(x => x.ParticipantId == participantId)
            .Select(x => new { x.BggUsername, LegacyConfirmation = x.CampId == null ? x.ConfirmationJson : null }).ToArrayAsync(ct);
        var accounts = Accounts(previous.Select(x => x.BggUsername).Append(username)).ToHashSet(AccountComparer);
        if (!AccountComparer.Equals(draft.BggUsername, username) || previous.Length != proof.ConfirmedImportCount
            || accounts.Count == 0 || !accounts.SetEquals(proof.Accounts))
            return null;
        var owned = draft.Items.Select(x => (x.BggId, x.ItemType))
            .Concat(proof.OtherOwned.Select(x => (x.BggId, x.ItemType))).ToHashSet();
        var rows = await db.ParticipantCollectionItems.Where(x => x.ParticipantId == participantId)
            .ToDictionaryAsync(x => (x.BggId, x.ItemType), ct);
        var (removals, _, _) = await PlanRemovalsAsync(participantId, accounts, previous.Select(x => x.LegacyConfirmation),
            rows, owned, ct);
        return (removals, revision);
    }

    private Task<long> ReadRevisionAsync(long participantId, CancellationToken ct) =>
        db.Participants.AsNoTracking().Where(x => x.Id == participantId && x.DeletedAt == null)
            .Select(x => x.BggOwnershipRevision).SingleAsync(ct);

    private async Task AdvanceRevisionAsync(long participantId, long revision, CancellationToken ct)
    {
        // A successful empty snapshot must also invalidate older in-flight fetches.
        var current = db.Participants.Where(x => x.Id == participantId && x.BggOwnershipRevision == revision);
        if (db.Database.IsRelational())
        {
            if (await current.ExecuteUpdateAsync(s => s.SetProperty(x => x.BggOwnershipRevision, revision + 1), ct) != 1)
                throw StaleOwnership();
        }
        else
        {
            var participant = await current.SingleAsync(ct);
            participant.BggOwnershipRevision = revision + 1;
            await db.SaveChangesAsync(ct);
        }
    }

    private static InvalidOperationException StaleOwnership() =>
        new("Коллекция BGG была обновлена после загрузки. Загрузите её заново.");

    private async Task<(List<ParticipantCollectionItem>, int, int)> PlanRemovalsAsync(long participantId,
        HashSet<string> accounts, IEnumerable<string?> confirmations,
        IReadOnlyDictionary<(long, CollectionItemType), ParticipantCollectionItem> rows,
        HashSet<(long, CollectionItemType)> owned, CancellationToken ct)
    {
        // Old Camp confirmations could be reconstructed from other imports' contributions.
        // Only profile confirmations provide evidence for an untagged legacy ownership row.
        var legacyKeys = new HashSet<(long, CollectionItemType)>();
        foreach (var json in confirmations.OfType<string>())
        {
            var selection = CampBggImportConfirmationSerializer.Deserialize(json);
            legacyKeys.UnionWith(selection.SelectedBaseGameIds.Select(id => (id, CollectionItemType.BaseGame)));
            legacyKeys.UnionWith(selection.SelectedExpansionIds.Select(id => (id, CollectionItemType.Expansion)));
        }
        var activeContributions = await db.CampGameContributions.AsNoTracking()
            .Where(x => x.ParticipantId == participantId && x.Camp.Status == CampStatus.Active)
            .Select(x => new { x.BggId, x.ItemType }).ToArrayAsync(ct);
        var protectedKeys = activeContributions.Select(x => (x.BggId, x.ItemType)).ToHashSet();
        var removals = new List<ParticipantCollectionItem>();
        int protectedCount = 0, unattributed = 0;
        foreach (var (key, row) in rows)
        {
            if (row.Source != CollectionItemSource.BggImport || owned.Contains(key)) continue;
            if (!(row.BggSourceUsername is { } account ? accounts.Contains(account) : legacyKeys.Contains(key)))
                unattributed++;
            else if (protectedKeys.Contains(key)) protectedCount++;
            else removals.Add(row);
        }
        return (removals, protectedCount, unattributed);
    }
}
