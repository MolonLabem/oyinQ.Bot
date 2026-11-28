using oyinQ.Bot.Features.Admin;
using oyinQ.Bot.Features.Catalog;

namespace oyinQ.Bot.Features.MiniApp;

internal static class GameSummaryEndpoints
{
    internal sealed record LicensedSource(string Title, string Description);

    public static void MapGameSummaryEndpoints(this RouteGroupBuilder group)
    {
        // The parent authenticates Mini App identity. Reading shared metadata never starts a paid request.
        group.MapGet("/games/{bggId:long:min(1)}/summary", async (long bggId, GameSummaryService service, CancellationToken ct) =>
            Results.Ok(new { ShortDescriptionRu = await service.ReadAsync(bggId, ct) }));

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
            try { await service.SetLicensedSourceAsync(bggId, source.Title, source.Description, ct); return Results.NoContent(); }
            catch (ArgumentException e) { return MiniAppEndpointSupport.FromException(e); }
        });
        admin.MapPost("/regenerate", async (long bggId, GameSummaryService service, CancellationToken ct) =>
            await service.RegenerateAsync(bggId, ct) ? Results.Accepted() :
                MiniAppEndpointSupport.Problem("summary_unavailable", "Проверьте источник и настройки генерации."));
    }
}
