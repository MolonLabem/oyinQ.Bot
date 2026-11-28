using Microsoft.EntityFrameworkCore;
using oyinQ.Bot.Common.Options;
using oyinQ.Bot.Data;
using oyinQ.Bot.Features.Communities;
using oyinQ.Bot.Features.Gatherings;
using oyinQ.Bot.Features.Admin;

namespace oyinQ.Bot.Features.MiniApp;

internal static class WishTimeEndpoints
{
    internal sealed record Times(string[]? StartsAtLocal, int? MinimumPlayers = null, string? Comment = null);
    internal sealed record Votes(int[]? Slots, int[]? OriginalSlots = null, bool AcceptsEnrollment = false);
    public static void MapWishTimeEndpoints(this RouteGroupBuilder group)
    {
        group.MapGet("/wishlist/proposals/{id:guid}", (Guid id, string community,
            HttpRequest request, TelegramMiniAppAuthenticator auth, CommunityContextResolver resolver,
            AppDbContext db, WishTimeProposalService s, CancellationToken ct) =>
            RunAsync(request, community, auth, resolver, db, ct, (c, a) => s.GetAsync(c, a, id, ct)));
        group.MapGet("/wishlist/proposals", (string community,
            HttpRequest request, TelegramMiniAppAuthenticator auth, CommunityContextResolver resolver,
            AppDbContext db, WishTimeProposalService s, CancellationToken ct) =>
            RunAsync(request, community, auth, resolver, db, ct, (c, a) => s.ListAsync(c, a, null, ct)));
        group.MapGet("/wishlist/{bggId:long}/proposals", (long bggId, string community,
            HttpRequest request, TelegramMiniAppAuthenticator auth, CommunityContextResolver resolver,
            AppDbContext db, WishTimeProposalService s, CancellationToken ct) =>
            RunAsync(request, community, auth, resolver, db, ct, (c, a) => s.ListAsync(c, a, bggId, ct)));
        group.MapPost("/wishlist/{bggId:long}/proposals", (long bggId, Times body, string community,
            HttpRequest request, TelegramMiniAppAuthenticator auth, CommunityContextResolver resolver,
            AppDbContext db, WishTimeProposalService s, CancellationToken ct) =>
            RunAsync(request, community, auth, resolver, db, ct, (c, a) =>
                s.CreateAsync(c, a, bggId, body.StartsAtLocal, ct, body.MinimumPlayers, body.Comment)));
        group.MapPut("/wishlist/{bggId:long}/proposals/{id:guid}/votes", (long bggId, Guid id, Votes body, string community,
            HttpRequest request, TelegramMiniAppAuthenticator auth, CommunityContextResolver resolver,
            AppDbContext db, WishTimeProposalService s, CancellationToken ct) =>
            RunAsync(request, community, auth, resolver, db, ct, (c, a) => s.UpdateAsync(c, a, bggId, id, false, body.Slots, ct,
                body.OriginalSlots, body.AcceptsEnrollment)));
        group.MapDelete("/wishlist/{bggId:long}/proposals/{id:guid}", (long bggId, Guid id, string community,
            HttpRequest request, TelegramMiniAppAuthenticator auth, CommunityContextResolver resolver,
            AppDbContext db, WishTimeProposalService s, CancellationToken ct) =>
            RunAsync(request, community, auth, resolver, db, ct, (c, a) => s.UpdateAsync(c, a, bggId, id, true, null, ct)));

        group.MapGet("/admin/communities/{key}/proposals", (HttpRequest request, string key, string? status, int? page,
            TelegramMiniAppAuthenticator auth, IAdminAuthorizationService authorization, WishTimeProposalService s, CancellationToken ct) =>
            AdminAsync(request, auth, actor => s.ListForAdminAsync(key, actor, authorization, status ?? "open", page ?? 1, ct)));
        group.MapPost("/admin/communities/{key}/proposals/{id:guid}/close", (HttpRequest request, string key, Guid id,
            TelegramMiniAppAuthenticator auth, IAdminAuthorizationService authorization, WishTimeProposalService s, CancellationToken ct) =>
            AdminAsync(request, auth, actor => s.ManageAsync(key, actor, authorization, id, false, ct)));
        group.MapPost("/admin/communities/{key}/proposals/{id:guid}/retry", (HttpRequest request, string key, Guid id,
            TelegramMiniAppAuthenticator auth, IAdminAuthorizationService authorization, WishTimeProposalService s, CancellationToken ct) =>
            AdminAsync(request, auth, actor => s.ManageAsync(key, actor, authorization, id, true, ct)));
    }

    private static async Task<IResult> AdminAsync<T>(HttpRequest request, TelegramMiniAppAuthenticator auth, Func<long, Task<T>> execute)
    {
        var identity = MiniAppEndpointSupport.Authenticate(request, auth);
        if (identity == null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        request.HttpContext.Response.Headers.CacheControl = "no-store";
        try { return Results.Ok(await execute(identity.TelegramUserId)); }
        catch (Exception e) { return MiniAppEndpointSupport.FromException(e); }
    }

    private static async Task<IResult> RunAsync<T>(HttpRequest request, string key, TelegramMiniAppAuthenticator auth,
        CommunityContextResolver resolver, AppDbContext db, CancellationToken ct, Func<BotCommunity, long, Task<T>> execute)
    {
        var access = await MiniAppEndpointSupport.AuthorizeCommunityAsync(request, key, auth, resolver, ct);
        if (access == null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        try
        {
            var actor = await db.Participants.Where(x => x.TelegramUserId == access.Identity.TelegramUserId && x.DeletedAt == null)
                .Select(x => (long?)x.Id).SingleOrDefaultAsync(ct);
            if (actor == null) return Results.StatusCode(StatusCodes.Status403Forbidden);
            request.HttpContext.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await execute(access.Community, actor.Value));
        }
        catch (Exception e) { return MiniAppEndpointSupport.FromException(e); }
    }
}
