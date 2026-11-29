using oyinQ.Bot.Features.Admin;
using oyinQ.Bot.Features.Catalog;
using Microsoft.EntityFrameworkCore;
using oyinQ.Bot.Data;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Communities;

namespace oyinQ.Bot.Features.MiniApp;

internal static class GameSummaryEndpoints
{
    internal sealed record LicensedSource(string Title, string Description);

    public static void MapGameSummaryEndpoints(this RouteGroupBuilder group)
    {
        // The parent authenticates Mini App identity. Reading shared metadata never starts a paid request.
        group.MapGet("/games/{bggId:long:min(1)}/summary", async (long bggId, GameSummaryService service, CancellationToken ct) =>
            Results.Ok(await service.ReadViewAsync(bggId, ct)));
        group.MapPost("/games/{bggId:long:min(1)}/summary", RequestForSnapshotAsync);

        var admin = group.MapGroup("/admin/game-summaries/{bggId:long:min(1)}");
        admin.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            return MiniAppEndpointSupport.AuthenticateSuperAdmin(http.Request,
                http.RequestServices.GetRequiredService<TelegramMiniAppAuthenticator>(),
                http.RequestServices.GetRequiredService<IAdminAuthorizationService>()) is null
                ? Results.StatusCode(StatusCodes.Status403Forbidden) : await next(context);
        });
        admin.MapPut("/source", async (long bggId, LicensedSource source, GameSummaryService service, CancellationToken ct) =>
        {
            try { await service.Sources.SetLicensedSourceAsync(bggId, source.Title, source.Description, ct); return Results.NoContent(); }
            catch (ArgumentException e) { return MiniAppEndpointSupport.FromException(e); }
        });
        admin.MapPost("/regenerate", async (long bggId, GameSummaryService service, CancellationToken ct) =>
            await service.RegenerateAsync(bggId, ct) ? Results.Accepted() :
                MiniAppEndpointSupport.Problem("summary_unavailable", "Проверьте источник и настройки генерации."));
    }

    private static async Task<IResult> RequestForSnapshotAsync(long bggId, string? community, HttpRequest request,
        TelegramMiniAppAuthenticator authenticator, CommunityContextResolver resolver, GameCatalogService catalog,
        AppDbContext db, GameSummaryService service, CancellationToken ct)
    {
        if (community is not null)
        {
            var access = await MiniAppEndpointSupport.AuthorizeCommunityAsync(request, community, authenticator, resolver, ct);
            if (access is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
            try { await catalog.DemandGameAsync(community, access.Community.Mode, access.Identity.TelegramUserId, bggId, ct); }
            catch (Exception e) { return MiniAppEndpointSupport.FromException(e); }
        }
        else
        {
            var actor = MiniAppEndpointSupport.Authenticate(request, authenticator);
            if (actor is null) return Results.Unauthorized();
            if (!await db.ParticipantCollectionItems.AnyAsync(x => x.Participant.TelegramUserId == actor.TelegramUserId
                    && x.BggId == bggId && x.ItemType == CollectionItemType.BaseGame, ct)) return Results.NotFound();
        }
        await service.DemandAsync(bggId, ct);
        return Results.Ok(await service.ReadViewAsync(bggId, ct));
    }
}
