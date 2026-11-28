using Microsoft.EntityFrameworkCore;
using oyinQ.Bot.Data;
using oyinQ.Bot.Features.Admin;
using oyinQ.Bot.Features.Catalog;
using oyinQ.Bot.Features.Communities;
using oyinQ.Bot.Features.Gatherings;

namespace oyinQ.Bot.Features.MiniApp;

internal static class RecruitmentEndpoints
{
    internal sealed record WishRequest(string CommunityKey, bool Wished);
    internal sealed record CooldownSettings(int Hours);

    public static void MapRecruitmentEndpoints(this RouteGroupBuilder group)
    {
        group.MapPut("/wishlist/{bggId:long}", SetWishAsync);
        group.MapGet("/wishlist/{bggId:long}", GetWishAsync);
        group.MapPost("/gatherings/{id:guid}/recruitment", RequestAsync);
        group.MapAdminRecruitmentEndpoints();
    }

    internal static void MapAdminRecruitmentEndpoints(this RouteGroupBuilder group)
    {
        group.MapGet("/admin/communities/{key}/recruitment", GetSettingsAsync);
        group.MapPut("/admin/communities/{key}/recruitment", SetSettingsAsync);
        group.MapPut("/admin/communities/{key}/recruitment/schedule", SetScheduleAsync);
        group.MapPost("/admin/communities/{key}/recruitment", RequestAsAdminAsync);
        var announcements = group.MapGroup("/admin/communities/{key}/recruitment/announcements");
        announcements.AddEndpointFilter(async (context, next) =>
        {
            var request = context.HttpContext.Request;
            var key = (string)request.RouteValues["key"]!;
            var services = request.HttpContext.RequestServices;
            if (await MiniAppEndpointSupport.AuthenticateCommunityAdminAsync(request, key,
                    services.GetRequiredService<TelegramMiniAppAuthenticator>(), services.GetRequiredService<IAdminAuthorizationService>(),
                    request.HttpContext.RequestAborted) == null)
                return MiniAppEndpointSupport.Problem("forbidden", "Нет доступа к управлению этим сообществом.", StatusCodes.Status403Forbidden);
            try { return await next(context); }
            catch (Exception e) { return MiniAppEndpointSupport.FromException(e); }
        });
        announcements.MapGet("", (string key, int? page, int? historyPage, RecruitmentAnnouncementService service, CancellationToken ct) =>
            service.OverviewAsync(key, page ?? 1, historyPage ?? 1, ct));
        announcements.MapPut("", async (string key, RecruitmentAnnouncementSettings body, RecruitmentAnnouncementService service, CancellationToken ct) =>
        {
            await service.SetAsync(key, body, ct);
            return Results.Ok(body);
        });
        announcements.MapPost("/{gatheringId:guid}", (string key, Guid gatheringId, RecruitmentAnnouncementService service, CancellationToken ct) =>
            service.RequestAsync(key, gatheringId, ct));
        announcements.MapPost("/{gatheringId:guid}/retry", (string key, Guid gatheringId, RecruitmentAnnouncementService service, CancellationToken ct) =>
            service.RetryAutomaticAsync(key, gatheringId, ct));
    }

    private static async Task<IResult> GetWishAsync(HttpRequest request, long bggId, string community,
        TelegramMiniAppAuthenticator auth, CommunityContextResolver resolver, AppDbContext db, CancellationToken ct)
    {
        var access = await MiniAppEndpointSupport.AuthorizeCommunityAsync(request, community, auth, resolver, ct);
        if (access is null) return Results.Forbid();
        return Results.Ok(new { Wished = await db.GameWishes.AnyAsync(x => x.CommunityKey == community && x.BggId == bggId
            && x.Participant.TelegramUserId == access.Identity.TelegramUserId, ct) });
    }

    private static async Task<IResult> SetWishAsync(HttpRequest request, long bggId, WishRequest body,
        TelegramMiniAppAuthenticator auth, CommunityContextResolver resolver, GameWishService service, AppDbContext db, CancellationToken ct)
    {
        var access = await MiniAppEndpointSupport.AuthorizeCommunityAsync(request, body.CommunityKey, auth, resolver, ct);
        if (access is null) return Results.Forbid();
        try
        {
            var id = await db.Participants.Where(x => x.TelegramUserId == access.Identity.TelegramUserId).Select(x => x.Id).SingleAsync(ct);
            await service.SetAsync(body.CommunityKey, id, bggId, body.Wished, ct);
            return Results.Ok(new { body.Wished });
        }
        catch (HttpRequestException) { return MiniAppEndpointSupport.Problem("bgg_unavailable", "BGG временно недоступен. Попробуйте позже.", 503); }
        catch (Exception e) { return MiniAppEndpointSupport.FromException(e); }
    }

    private static async Task<IResult> RequestAsync(HttpRequest request, Guid id, GatheringActionRequest body,
        TelegramMiniAppAuthenticator auth, CommunityContextResolver resolver, AppDbContext db, RecruitmentDigestService service, CancellationToken ct)
    {
        var access = await MiniAppEndpointSupport.AuthorizeCommunityAsync(request, body.CommunityKey, auth, resolver, ct);
        if (access is null) return Results.Forbid();
        try
        {
            var participantId = await db.Participants.Where(x => x.TelegramUserId == access.Identity.TelegramUserId).Select(x => x.Id).SingleAsync(ct);
            return Results.Ok(await service.RequestAsync(body.CommunityKey, id, participantId, ct));
        }
        catch (Exception e) { return MiniAppEndpointSupport.FromException(e); }
    }

    private static async Task<IResult> RequestAsAdminAsync(HttpRequest request, string key,
        TelegramMiniAppAuthenticator auth, IAdminAuthorizationService authorization, RecruitmentDigestService service, CancellationToken ct)
    {
        var identity = MiniAppEndpointSupport.Authenticate(request, auth);
        if (identity is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        try { return Results.Ok(await service.RequestAsAdminAsync(key, identity.TelegramUserId, authorization, ct)); }
        catch (Exception e) { return MiniAppEndpointSupport.FromException(e); }
    }

    private static async Task<IResult> GetSettingsAsync(HttpRequest request, string key,
        TelegramMiniAppAuthenticator auth, IAdminAuthorizationService authorization, AppDbContext db, CancellationToken ct)
    {
        var identity = MiniAppEndpointSupport.Authenticate(request, auth);
        if (identity is null || !await authorization.CanAdministerCommunityAsync(identity.TelegramUserId, key, ct)) return Results.StatusCode(StatusCodes.Status403Forbidden);
        return Results.Ok(await db.OyinQCommunities.Where(x => x.Key == key && x.DeletedAt == null)
            .Select(x => new { Hours = x.RecruitmentCooldownHours, x.TimeZoneId,
                Schedule = new WeeklyDigestSettings(x.NextWeeklyDigestAt != null, x.WeeklyDigestDay, x.WeeklyDigestMinute) }).SingleAsync(ct));
    }

    private static async Task<IResult> SetScheduleAsync(HttpRequest request, string key, WeeklyDigestSettings body,
        TelegramMiniAppAuthenticator auth, IAdminAuthorizationService authorization, RecruitmentDigestService service, CancellationToken ct)
    {
        if (await MiniAppEndpointSupport.AuthenticateCommunityAdminAsync(request, key, auth, authorization, ct) is null)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        try { await service.SetWeeklyAsync(key, body, ct); return Results.Ok(body); }
        catch (Exception e) { return MiniAppEndpointSupport.FromException(e); }
    }

    private static async Task<IResult> SetSettingsAsync(HttpRequest request, string key, CooldownSettings body,
        TelegramMiniAppAuthenticator auth, IAdminAuthorizationService authorization, RecruitmentDigestService service, CancellationToken ct)
    {
        var identity = MiniAppEndpointSupport.Authenticate(request, auth);
        if (identity is null || !await authorization.CanAdministerCommunityAsync(identity.TelegramUserId, key, ct)) return Results.StatusCode(StatusCodes.Status403Forbidden);
        try { await service.SetCooldownAsync(key, body.Hours, ct); return Results.Ok(body); }
        catch (Exception e) { return MiniAppEndpointSupport.FromException(e); }
    }
}
