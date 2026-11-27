using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using oyinQ.Bot.Common.Options;
using oyinQ.Bot.Data;

namespace oyinQ.Bot.Features.Collections;

public static class BggCollectionSyncCommand
{
    public static async Task<int> RunAsync(IServiceProvider services, string[] args, CancellationToken ct)
    {
        bool Has(string flag) => args.Contains(flag, StringComparer.OrdinalIgnoreCase);
        var inventoryOnly = Has("--inventory-only");
        var apply = Has("--apply");
        if (apply && inventoryOnly) throw new ArgumentException("Choose either --apply or --inventory-only.");
        if (!inventoryOnly && !services.GetRequiredService<IOptions<BggOptions>>().Value.IsAvailable)
            throw new InvalidOperationException("BoardGameGeek__ApiToken is required.");

        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if ((await db.Database.GetPendingMigrationsAsync(ct)).Any())
            throw new InvalidOperationException("Apply the application's database migrations before synchronizing collections.");
        var profiles = await scope.ServiceProvider.GetRequiredService<ProfileBggCollectionSync>().DiscoverAsync(ct);
        var clubs = await scope.ServiceProvider.GetRequiredService<ClubBggImportService>().GetSyncTargetsAsync(ct);
        var usernames = profiles.Targets.SelectMany(p => p.Accounts).Concat(clubs.Select(c => c.BggUsername))
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        var ownedClubs = await db.Clubs.CountAsync(c => c.SourceClubId == null && c.BotChat.IsActive && c.BotChat.DeletedAt == null, ct);
        var linkedClubs = await db.Clubs.CountAsync(c => c.SourceClubId != null && c.BotChat.IsActive && c.BotChat.DeletedAt == null, ct);
        var linkedCamps = await db.Camps.CountAsync(c => c.SourceClubId != null && c.BotChat.IsActive && c.BotChat.DeletedAt == null, ct);
        Write(new { Phase = "inventory", Mode = inventoryOnly ? "inventory" : apply ? "apply" : "preview",
            Accounts = usernames.Length, Profiles = profiles.Targets.Count, profiles.WithoutConfirmedAccount,
            ClubSources = clubs.Count, ClubsWithoutConfirmedAccount = ownedClubs - clubs.Select(c => c.ClubId).Distinct().Count(),
            LinkedClubs = linkedClubs, LinkedCamps = linkedCamps });
        if (inventoryOnly) return 0;

        var loaded = new Dictionary<string, IReadOnlyList<CampImportSelectionItem>>(StringComparer.OrdinalIgnoreCase);
        var loader = scope.ServiceProvider.GetRequiredService<CampBggImportService>();
        int accountNumber = 0, failedTargets = 0, profileAdds = 0, profileRemovals = 0, protectedItems = 0,
            unattributedItems = 0, clubAdds = 0, clubRemovals = 0, preservedClubItems = 0;
        foreach (var username in usernames)
        {
            ct.ThrowIfCancellationRequested();
            accountNumber++;
            try
            {
                var items = await loader.LoadAuthoritativeSelectionAsync(username, ct);
                loaded.Add(username, items);
                Write(new { Phase = "fetch", Account = accountNumber, OwnedItems = items.Count });
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                Write(new { Phase = "fetch", Account = accountNumber, Error = Failure(e) });
            }
        }

        int profileNumber = 0;
        foreach (var target in profiles.Targets)
        {
            ct.ThrowIfCancellationRequested();
            profileNumber++;
            if (!target.Accounts.All(loaded.ContainsKey))
            {
                failedTargets++;
                Write(new { Phase = "profile", Target = profileNumber, Error = "incomplete-account-set" });
                continue;
            }
            try
            {
                await using var ownerScope = services.CreateAsyncScope();
                var sync = ownerScope.ServiceProvider.GetRequiredService<ProfileBggCollectionSync>();
                var accounts = target.Accounts.ToDictionary(key => key, key => loaded[key], StringComparer.OrdinalIgnoreCase);
                var result = await sync.ApplyAsync(target, accounts, apply, ct);
                profileAdds += result.Added;
                profileRemovals += result.Removed;
                protectedItems += result.Protected;
                unattributedItems += result.Unattributed;
                Write(new { Phase = "profile", Target = profileNumber, result.Added, result.Removed, result.Protected, result.Unattributed });
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                failedTargets++;
                Write(new { Phase = "profile", Target = profileNumber, Error = Failure(e) });
            }
        }

        int clubNumber = 0;
        foreach (var target in clubs)
        {
            ct.ThrowIfCancellationRequested();
            clubNumber++;
            if (!loaded.TryGetValue(target.BggUsername, out var items))
            {
                failedTargets++;
                Write(new { Phase = "club", Target = clubNumber, Error = "incomplete-account-set" });
                continue;
            }
            try
            {
                await using var clubScope = services.CreateAsyncScope();
                var sync = clubScope.ServiceProvider.GetRequiredService<ClubBggImportService>();
                var result = await sync.SynchronizeAsync(target, items, apply, ct);
                clubAdds += result.Added;
                clubRemovals += result.Removed;
                preservedClubItems += result.PreservedUnattributed;
                Write(new { Phase = "club", Target = clubNumber, result.Added, result.Removed, result.FirstSync, result.PreservedUnattributed });
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                failedTargets++;
                Write(new { Phase = "club", Target = clubNumber, Error = Failure(e) });
            }
        }
        Write(new { Phase = "complete", AccountsFetched = loaded.Count, AccountsFailed = usernames.Length - loaded.Count,
            FailedTargets = failedTargets, ProfileAdds = profileAdds, ProfileRemovals = profileRemovals,
            Protected = protectedItems, Unattributed = unattributedItems, ClubSourceAdds = clubAdds,
            ClubSourceRemovals = clubRemovals, BaselineItemsOutsideSourceSummedPerAccount = preservedClubItems });
        return failedTargets == 0 ? 0 : 2;
    }

    // Provider exception messages can include usernames and full request URLs.
    private static string Failure(Exception error) => error is HttpRequestException { StatusCode: { } status }
        ? $"HTTP-{(int)status}" : error.GetType().Name;

    private static void Write(object value) => Console.WriteLine(JsonSerializer.Serialize(value));
}
