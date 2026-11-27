using Microsoft.EntityFrameworkCore;
using oyinQ.Bot.Common.Options;
using oyinQ.Bot.Data;
using oyinQ.Bot.Features.Communities;
using oyinQ.Bot.Features.Gatherings;

namespace oyinQ.Bot.Features.MiniApp;

internal static class WishTimeEndpoints
{
    internal sealed record Times(string[]? StartsAtLocal);
    internal sealed record Votes(int[]? Slots);
    public static void MapWishTimeEndpoints(this RouteGroupBuilder group)
    {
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
            RunAsync(request, community, auth, resolver, db, ct, (c, a) => s.CreateAsync(c, a, bggId, body.StartsAtLocal, ct)));
        group.MapPut("/wishlist/{bggId:long}/proposals/{id:guid}/votes", (long bggId, Guid id, Votes body, string community,
            HttpRequest request, TelegramMiniAppAuthenticator auth, CommunityContextResolver resolver,
            AppDbContext db, WishTimeProposalService s, CancellationToken ct) =>
            RunAsync(request, community, auth, resolver, db, ct, (c, a) => s.UpdateAsync(c, a, bggId, id, false, body.Slots, ct)));
        group.MapDelete("/wishlist/{bggId:long}/proposals/{id:guid}", (long bggId, Guid id, string community,
            HttpRequest request, TelegramMiniAppAuthenticator auth, CommunityContextResolver resolver,
            AppDbContext db, WishTimeProposalService s, CancellationToken ct) =>
            RunAsync(request, community, auth, resolver, db, ct, (c, a) => s.UpdateAsync(c, a, bggId, id, true, null, ct)));
    }

    private static async Task<IResult> RunAsync<T>(HttpRequest request, string key, TelegramMiniAppAuthenticator auth,
        CommunityContextResolver resolver, AppDbContext db, CancellationToken ct, Func<BotCommunity, long, Task<T>> execute)
    {
        var access = await MiniAppEndpointSupport.AuthorizeCommunityAsync(request, key, auth, resolver, ct);
        if (access == null) return Results.Forbid();
        try
        {
            var actor = await db.Participants.Where(x => x.TelegramUserId == access.Identity.TelegramUserId && x.DeletedAt == null)
                .Select(x => (long?)x.Id).SingleOrDefaultAsync(ct);
            if (actor == null) return Results.Forbid();
            request.HttpContext.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await execute(access.Community, actor.Value));
        }
        catch (Exception e) { return MiniAppEndpointSupport.FromException(e); }
    }
}
