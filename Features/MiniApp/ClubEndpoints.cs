using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using oyinQ.Bot.Data;
using oyinQ.Bot.Common.Options;
using oyinQ.Bot.Features.Admin;
using oyinQ.Bot.Features.Collections;
using oyinQ.Bot.Features.Communities;
using oyinQ.Bot.Integrations.BoardGameGeek;

namespace oyinQ.Bot.Features.MiniApp;

internal sealed record ReplaceClubCollectionRequest(long ExpectedRevision, ClubCollectionDocument Document);
internal sealed record AddClubGameRequest(long ExpectedRevision, string BggInput,
    IReadOnlyCollection<long>? ExpansionBggIds);
internal sealed record QueueClubBggImportRequest(string BggInput);
internal sealed record ImportClubProfileRequest(Guid ProfileId, long ExpectedRevision);
internal sealed record FindClubProfileRequest(string Query, bool Suggestions = false);

internal static class ClubEndpoints
{
    public static RouteGroupBuilder MapClubEndpoints(this RouteGroupBuilder group)
    {
        var clubs = group.MapGroup("/admin/clubs");
        clubs.MapGet("/{clubId:long}/collection", GetAsync);
        clubs.MapGet("/{clubId:long}/collection/export", ExportAsync);
        clubs.MapPut("/{clubId:long}/collection", ReplaceAsync);
        clubs.MapPost("/{clubId:long}/games", AddAsync);
        clubs.MapDelete("/{clubId:long}/games/{bggId:long}", RemoveAsync);
        clubs.MapPost("/{clubId:long}/metadata-refresh", QueueMetadataRefreshAsync);
        clubs.MapGet("/{clubId:long}/metadata-refresh/{publicId:guid}", GetMetadataRefreshAsync);
        clubs.MapPost("/{clubId:long}/bgg-imports", QueueBggImportAsync);
        clubs.MapPost("/{clubId:long}/profile-imports/members/search", FindProfilesAsync);
        clubs.MapPost("/{clubId:long}/profile-imports", ImportProfileAsync);
        clubs.MapGet("/{clubId:long}/profile-imports", LinkedProfilesAsync);
        clubs.MapDelete("/{clubId:long}/profile-imports/{publicId:guid}", UnlinkProfileAsync);
        clubs.MapGet("/{clubId:long}/bgg-imports/{publicId:guid}", GetBggImportAsync);
        return group;
    }

    private static async Task<IResult> FindProfilesAsync(HttpRequest request, long clubId, FindClubProfileRequest body,
        TelegramMiniAppAuthenticator authenticator, IAdminAuthorizationService authorization, ClubCollectionService service,
        ICommunityMembershipVerifier membership, CancellationToken ct)
    {
        request.HttpContext.Response.Headers.CacheControl = "no-store";
        if (await AdminAsync(request, clubId, authenticator, authorization, ct) is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        try { return Results.Ok(await service.FindProfilesAsync(clubId, body.Query, membership, ct, body.Suggestions)); }
        catch (Exception ex) { return MiniAppEndpointSupport.FromException(ex); }
    }

    private static async Task<IResult> LinkedProfilesAsync(HttpRequest request, long clubId,
        TelegramMiniAppAuthenticator authenticator, IAdminAuthorizationService authorization, ClubCollectionService service,
        CancellationToken ct)
    {
        request.HttpContext.Response.Headers.CacheControl = "no-store";
        if (await AdminAsync(request, clubId, authenticator, authorization, ct) is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        try { return Results.Ok(await service.LinkedProfilesAsync(clubId, ct)); }
        catch (Exception ex) { return MiniAppEndpointSupport.FromException(ex); }
    }

    private static async Task<IResult> UnlinkProfileAsync(HttpRequest request, long clubId, Guid publicId, long expectedRevision,
        TelegramMiniAppAuthenticator authenticator, IAdminAuthorizationService authorization, ClubCollectionService service,
        TimeProvider clock, CancellationToken ct)
    {
        if (await AdminAsync(request, clubId, authenticator, authorization, ct) is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        try
        {
            await service.UnlinkProfileAsync(clubId, publicId, expectedRevision, clock.GetUtcNow(), ct);
            return Results.NoContent();
        }
        catch (Exception ex) { return MiniAppEndpointSupport.FromException(ex); }
    }

    private static async Task<IResult> ImportProfileAsync(HttpRequest request, long clubId, ImportClubProfileRequest body,
        TelegramMiniAppAuthenticator authenticator, IAdminAuthorizationService authorization, ClubCollectionService service,
        ICommunityMembershipVerifier membership, TimeProvider clock, CancellationToken ct)
    {
        if (await AdminAsync(request, clubId, authenticator, authorization, ct) is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        try { return Results.Ok(await service.ImportProfileAsync(clubId, body.ProfileId, body.ExpectedRevision, membership, clock.GetUtcNow(), ct)); }
        catch (Exception ex) { return MiniAppEndpointSupport.FromException(ex); }
    }

    private static async Task<TelegramMiniAppIdentity?> AdminAsync(HttpRequest request, long clubId,
        TelegramMiniAppAuthenticator authenticator, IAdminAuthorizationService authorization,
        CancellationToken cancellationToken)
    {
        var identity = MiniAppEndpointSupport.Authenticate(request, authenticator);
        if (identity is null || !await authorization.CanAdministerClubAsync(identity.TelegramUserId, clubId, cancellationToken))
            return null;
        var db = request.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
        return await db.Clubs.AsNoTracking().AnyAsync(x => x.Id == clubId && x.UsesSharedCollection, cancellationToken)
            ? identity : null;
    }

    private static async Task<IResult> GetAsync(HttpRequest request, long clubId,
        TelegramMiniAppAuthenticator authenticator, IAdminAuthorizationService authorization,
        ClubCollectionService service, CancellationToken cancellationToken)
    {
        if (await AdminAsync(request, clubId, authenticator, authorization, cancellationToken) is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        try { return Results.Ok(await service.GetAsync(clubId, cancellationToken)); }
        catch (Exception exception) { return MiniAppEndpointSupport.FromException(exception); }
    }

    private static async Task<IResult> ExportAsync(HttpRequest request, long clubId,
        TelegramMiniAppAuthenticator authenticator, IAdminAuthorizationService authorization,
        ClubCollectionService service, CancellationToken cancellationToken)
    {
        if (await AdminAsync(request, clubId, authenticator, authorization, cancellationToken) is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        try
        {
            var state = await service.GetAsync(clubId, cancellationToken);
            var json = ClubCollectionSerializer.Serialize(state.Collection);
            return Results.File(Encoding.UTF8.GetBytes(json), "application/json",
                $"club-{clubId}-collection-r{state.Revision}.json");
        }
        catch (Exception exception) { return MiniAppEndpointSupport.FromException(exception); }
    }

    private static async Task<IResult> ReplaceAsync(HttpRequest request, long clubId,
        ReplaceClubCollectionRequest body, TelegramMiniAppAuthenticator authenticator,
        IAdminAuthorizationService authorization, ClubCollectionService service,
        CancellationToken cancellationToken)
    {
        if (await AdminAsync(request, clubId, authenticator, authorization, cancellationToken) is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        try
        {
            await service.ReplaceAsync(clubId, body.Document, body.ExpectedRevision,
                DateTimeOffset.UtcNow, cancellationToken);
            return Results.Ok(await service.GetAsync(clubId, cancellationToken));
        }
        catch (Exception exception) { return MiniAppEndpointSupport.FromException(exception); }
    }

    private static async Task<IResult> AddAsync(HttpRequest request, long clubId, AddClubGameRequest body,
        TelegramMiniAppAuthenticator authenticator, IAdminAuthorizationService authorization,
        ClubCollectionService service, IBoardGameGeekClient bggClient, IOptions<BggOptions> bggOptions,
        ILogger<BoardGameGeekClient> logger, CancellationToken cancellationToken)
    {
        if (await AdminAsync(request, clubId, authenticator, authorization, cancellationToken) is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        var bggId = BggGameUrlParser.ParseInput(body.BggInput);
        if (bggId is null) return MiniAppEndpointSupport.Problem("validation", "Вставьте ссылку BGG или выберите игру из поиска.");
        try
        {
            var current = await service.GetAsync(clubId, cancellationToken);
            var existing = current.Collection.Games.SingleOrDefault(value => value.BggId == bggId.Value);
            var selected = body.ExpansionBggIds?.Distinct().ToHashSet() ?? [];
            if (current.Revision != body.ExpectedRevision)
                throw new ClubCollectionConflictException(current.Revision);
            ClubCollectionGame game;
            var missing = selected.Where(id => existing?.Expansions.All(item => item.BggId != id) ?? true).ToArray();
            if (existing is not null && missing.Length == 0)
                game = existing with { Expansions = existing.Expansions.Where(item => selected.Contains(item.BggId)).ToArray() };
            else
            {
                if (!bggOptions.Value.IsAvailable)
                    return MiniAppEndpointSupport.Problem("bgg_unavailable", "BGG временно отключён.", 503);
                var details = await new BggSelectionService(bggClient).LoadBaseSelectionAsync(bggId.Value, missing, cancellationToken);
                game = BggGameMapper.ToCollectionSelection(details, missing, existing);
                game = game with { Expansions = game.Expansions.Where(item => selected.Contains(item.BggId)).ToArray() };
            }
            await service.AddOrReplaceGameAsync(clubId, game,
                body.ExpectedRevision, DateTimeOffset.UtcNow, cancellationToken);
            return Results.Ok(await service.GetAsync(clubId, cancellationToken));
        }
        catch (HttpRequestException exception)
        {
            logger.LogWarning(exception, "BGG failed while adding game {BggId} to club {ClubId}.", bggId, clubId);
            return MiniAppEndpointSupport.Problem("bgg_unavailable",
                "Не удалось загрузить данные BGG. Коллекция клуба не изменена; попробуйте ещё раз позже.", 503);
        }
        catch (Exception exception) { return MiniAppEndpointSupport.FromException(exception); }
    }

    private static async Task<IResult> RemoveAsync(HttpRequest request, long clubId, long bggId,
        long expectedRevision, TelegramMiniAppAuthenticator authenticator,
        IAdminAuthorizationService authorization, ClubCollectionService service,
        CancellationToken cancellationToken)
    {
        if (await AdminAsync(request, clubId, authenticator, authorization, cancellationToken) is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        try
        {
            if (!await service.RemoveGameAsync(clubId, bggId, expectedRevision,
                    DateTimeOffset.UtcNow, cancellationToken)) return Results.NotFound();
            return Results.Ok(await service.GetAsync(clubId, cancellationToken));
        }
        catch (Exception exception) { return MiniAppEndpointSupport.FromException(exception); }
    }

    private static async Task<IResult> QueueMetadataRefreshAsync(HttpRequest request, long clubId,
        TelegramMiniAppAuthenticator authenticator, IAdminAuthorizationService authorization,
        ClubMetadataRefreshService service, IOptions<BggOptions> bggOptions, CancellationToken cancellationToken)
    {
        if (await AdminAsync(request, clubId, authenticator, authorization, cancellationToken) is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (!bggOptions.Value.IsAvailable) return MiniAppEndpointSupport.Problem("bgg_unavailable", "BGG временно отключён.", 503);
        try { return Results.Accepted(value: await service.QueueAsync(clubId, cancellationToken)); }
        catch (Exception exception) { return MiniAppEndpointSupport.FromException(exception); }
    }

    private static async Task<IResult> GetMetadataRefreshAsync(HttpRequest request, long clubId, Guid publicId,
        TelegramMiniAppAuthenticator authenticator, IAdminAuthorizationService authorization,
        ClubMetadataRefreshService service, CancellationToken cancellationToken)
    {
        if (await AdminAsync(request, clubId, authenticator, authorization, cancellationToken) is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        try { return Results.Ok(await service.GetAsync(publicId, clubId, cancellationToken)); }
        catch (Exception exception) { return MiniAppEndpointSupport.FromException(exception); }
    }

    private static async Task<IResult> QueueBggImportAsync(HttpRequest request, long clubId,
        QueueClubBggImportRequest body, TelegramMiniAppAuthenticator authenticator,
        IAdminAuthorizationService authorization, ClubBggImportService service, IOptions<BggOptions> bggOptions,
        CancellationToken cancellationToken)
    {
        if (await AdminAsync(request, clubId, authenticator, authorization, cancellationToken) is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (!bggOptions.Value.IsAvailable) return MiniAppEndpointSupport.Problem("bgg_unavailable", "BGG временно отключён.", 503);
        try { return Results.Accepted(value: await service.QueueAsync(clubId, body.BggInput, cancellationToken)); }
        catch (Exception exception) { return MiniAppEndpointSupport.FromException(exception); }
    }

    private static async Task<IResult> GetBggImportAsync(HttpRequest request, long clubId, Guid publicId,
        TelegramMiniAppAuthenticator authenticator, IAdminAuthorizationService authorization,
        ClubBggImportService service, CancellationToken cancellationToken)
    {
        if (await AdminAsync(request, clubId, authenticator, authorization, cancellationToken) is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        try { return Results.Ok(await service.GetAsync(publicId, clubId, cancellationToken)); }
        catch (Exception exception) { return MiniAppEndpointSupport.FromException(exception); }
    }
}
