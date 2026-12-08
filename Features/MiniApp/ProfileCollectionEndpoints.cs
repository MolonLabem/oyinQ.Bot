using Microsoft.Extensions.Options;
using oyinQ.Bot.Common.Options;
using Microsoft.EntityFrameworkCore;
using oyinQ.Bot.Data;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Collections;
using oyinQ.Bot.Integrations.BoardGameGeek;

namespace oyinQ.Bot.Features.MiniApp;

internal sealed record ProfileImportRequest(string? BggInput);
internal sealed record ProfileManualRequest(string BggInput, IReadOnlyCollection<long>? ExpansionBggIds);
internal sealed record ProfileImportSelection(IReadOnlyCollection<long> SelectedBaseGameIds,
    IReadOnlyCollection<long> SelectedExpansionIds, string? ReviewedRemovals = null);

internal static class ProfileCollectionEndpoints
{
    public static void MapProfileCollectionEndpoints(this RouteGroupBuilder group)
    {
        var profile = group.MapGroup("/profile/collection");
        profile.MapGet("/", ListAsync);
        profile.MapPost("/manual", AddAsync);
        profile.MapDelete("/{itemType}/{bggId:long}", RemoveAsync);
        profile.MapPost("/imports", QueueAsync);
        profile.MapGet("/imports/source", GetImportSourceAsync);
        profile.MapGet("/imports/{publicId:guid}", GetImportAsync);
        profile.MapPost("/imports/{publicId:guid}/confirm", ConfirmAsync);
        profile.MapPost("/imports/{publicId:guid}/{action}", ImportActionAsync);
    }

    private static Task<long> OwnerAsync(HttpRequest request, TelegramMiniAppAuthenticator authenticator,
        AppDbContext db, CancellationToken ct)
    {
        var identity = MiniAppEndpointSupport.Authenticate(request, authenticator)
            ?? throw new UnauthorizedAccessException("Откройте приложение через Telegram.");
        return db.Participants.Where(x => x.TelegramUserId == identity.TelegramUserId)
            .Select(x => x.Id).SingleAsync(ct);
    }

    private static async Task<IResult> ListAsync(HttpRequest request, TelegramMiniAppAuthenticator authenticator,
        AppDbContext db, CancellationToken ct)
    {
        var owner = await OwnerAsync(request, authenticator, db, ct);
        request.HttpContext.Response.Headers.CacheControl = "no-store";
        var rows = await db.ParticipantCollectionItems.AsNoTracking().Where(x => x.ParticipantId == owner).ToArrayAsync(ct);
        return Results.Ok(rows.Select(x => new { x.BggId, x.ItemType, x.ParentBggId, x.Source, Snapshot = x.ReadSnapshot() }));
    }

    private static async Task<IResult> AddAsync(HttpRequest request, ProfileManualRequest body,
        TelegramMiniAppAuthenticator authenticator, AppDbContext db, IBoardGameGeekClient bgg,
        ParticipantCollectionService collection, ILogger<ParticipantCollectionService> logger, CancellationToken ct)
    {
        var owner = await OwnerAsync(request, authenticator, db, ct);
        var id = BggGameUrlParser.ParseInput(body.BggInput);
        if (id is null) return MiniAppEndpointSupport.Problem("validation", "Укажите BGG ID или ссылку.");
        try
        {
            var selected = (body.ExpansionBggIds ?? []).ToHashSet();
            var draft = await new BggSelectionService(bgg).LoadOwnershipAsync(id.Value, selected, ct);
            await collection.UpsertAsync(owner, draft, CollectionItemSource.Manual, DateTimeOffset.UtcNow, ct);
            return Results.NoContent();
        }
        catch (HttpRequestException exception)
        {
            logger.LogWarning(exception, "BGG personal collection lookup failed for {BggId}", id);
            return MiniAppEndpointSupport.Problem("bgg_unavailable", "BGG временно недоступен. Попробуйте позже.", 503);
        }
        catch (Exception exception) { return MiniAppEndpointSupport.FromException(exception); }
    }

    private static async Task<IResult> RemoveAsync(HttpRequest request, string itemType, long bggId,
        TelegramMiniAppAuthenticator authenticator, AppDbContext db, ParticipantCollectionService collection, CancellationToken ct)
    {
        if (!Enum.TryParse<CollectionItemType>(itemType, out var type) || !Enum.IsDefined(type))
            return MiniAppEndpointSupport.Problem("validation", "Неизвестный тип игры.");
        try { await collection.RemoveAsync(await OwnerAsync(request, authenticator, db, ct), bggId, type, ct); return Results.NoContent(); }
        catch (Exception exception) { return MiniAppEndpointSupport.FromException(exception); }
    }

    private static async Task<IResult> QueueAsync(HttpRequest request, ProfileImportRequest body,
        TelegramMiniAppAuthenticator authenticator, AppDbContext db, CampBggImportCoordinator coordinator, IOptions<BggOptions> options, CancellationToken ct)
    {
        if (!options.Value.IsAvailable) return MiniAppEndpointSupport.Problem("bgg_unavailable", "BGG временно недоступен. Сохранённая коллекция доступна.", 503);
        try
        {
            var owner = await OwnerAsync(request, authenticator, db, ct);
            var username = body.BggInput is null
                ? (await coordinator.GetProfileSourceAsync(owner, ct))?.BggUsername
                : BggUsernameParser.Parse(body.BggInput);
            if (username is null) return MiniAppEndpointSupport.Problem("validation", "Укажите имя пользователя BGG или ссылку на профиль.");
            var job = await coordinator.QueueAsync(null, owner, username, ct);
            return Results.Accepted($"/api/miniapp/profile/collection/imports/{job.PublicId}", new { job.PublicId });
        }
        catch (Exception exception) { return MiniAppEndpointSupport.FromException(exception); }
    }

    private static async Task<IResult> GetImportSourceAsync(HttpRequest request,
        TelegramMiniAppAuthenticator authenticator, AppDbContext db, CampBggImportCoordinator coordinator, CancellationToken ct)
    {
        var owner = await OwnerAsync(request, authenticator, db, ct);
        request.HttpContext.Response.Headers.CacheControl = "no-store";
        return Results.Ok(new { Source = await coordinator.GetProfileSourceAsync(owner, ct) });
    }

    private static async Task<IResult> GetImportAsync(HttpRequest request, Guid publicId,
        TelegramMiniAppAuthenticator authenticator, AppDbContext db, CampBggImportCoordinator coordinator, CancellationToken ct)
    {
        try { return Results.Ok(await coordinator.GetAsync(publicId, null, await OwnerAsync(request, authenticator, db, ct), ct)); }
        catch (Exception exception) { return MiniAppEndpointSupport.FromException(exception); }
    }

    private static async Task<IResult> ConfirmAsync(HttpRequest request, Guid publicId, ProfileImportSelection body,
        TelegramMiniAppAuthenticator authenticator, AppDbContext db, CampBggImportCoordinator coordinator, CancellationToken ct)
    {
        try { return Results.Ok(await coordinator.ConfirmAsync(publicId, null, await OwnerAsync(request, authenticator, db, ct),
            body.SelectedBaseGameIds, body.SelectedExpansionIds, ct, body.ReviewedRemovals)); }
        catch (Exception exception) { return MiniAppEndpointSupport.FromException(exception); }
    }

    private static async Task<IResult> ImportActionAsync(HttpRequest request, Guid publicId, string action,
        TelegramMiniAppAuthenticator authenticator, AppDbContext db, CampBggImportCoordinator coordinator, CancellationToken ct)
    {
        var owner = await OwnerAsync(request, authenticator, db, ct);
        try
        {
            if (action == "cancel") return Results.Ok(new { Status = await coordinator.CancelAsync(publicId, null, owner, ct) });
            if (action != "retry") return Results.NotFound();
            await coordinator.RetryAsync(publicId, null, owner, ct);
            return Results.NoContent();
        }
        catch (Exception exception) { return MiniAppEndpointSupport.FromException(exception); }
    }
}
