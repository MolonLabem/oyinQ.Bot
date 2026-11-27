using oyinQ.Bot.Data;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Communities;
using oyinQ.Bot.Features.Changelog;
using oyinQ.Bot.Features.Gatherings;
using oyinQ.Bot.Integrations.Telegram;
using Microsoft.EntityFrameworkCore;

namespace oyinQ.Bot.Features.MiniApp;

internal sealed record SaveProfileRequest(string? DisplayName);
internal sealed record ProfileLifecycleRequest(bool Confirmed);
internal sealed record ProfileLifecycleEndpoint;

internal static class ProfileEndpoints
{
    public static RouteGroupBuilder MapProfileEndpoints(this RouteGroupBuilder group)
    {
        group.MapGet("/profile", GetAsync);
        group.MapSharedProfileEndpoints();
        group.MapGet("/profile/changelog", (HttpRequest request, TelegramMiniAppAuthenticator authenticator) =>
        {
            if (MiniAppEndpointSupport.Authenticate(request, authenticator) is null) return Results.Unauthorized();
            return Results.Ok(new { markdown = ChangelogContent.Markdown });
        });
        group.MapGet("/profile/gatherings", GetGatheringsAsync);
        group.MapGet("/profile/gatherings.ics", ExportAgendaAsync);
        group.MapPut("/profile", SaveAsync);
        group.MapDelete("/profile", DeleteAsync).WithMetadata(new ProfileLifecycleEndpoint());
        group.MapPost("/profile/recreate", RecreateAsync).WithMetadata(new ProfileLifecycleEndpoint());
        return group;
    }

    private static async Task<IResult> DeleteAsync(HttpRequest request,
        [Microsoft.AspNetCore.Mvc.FromBody] ProfileLifecycleRequest body,
        TelegramMiniAppAuthenticator authenticator, ProfileDeletionService deletion, CancellationToken ct)
    {
        var identity = MiniAppEndpointSupport.Authenticate(request, authenticator);
        if (identity is null) return Results.Unauthorized();
        if (!body.Confirmed) return MiniAppEndpointSupport.Problem("confirmation_required", "Подтвердите удаление профиля.");
        await deletion.DeleteAsync(identity.TelegramUserId, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> RecreateAsync(HttpRequest request, ProfileLifecycleRequest body,
        TelegramMiniAppAuthenticator authenticator, ProfileDeletionService deletion, CancellationToken ct)
    {
        var identity = MiniAppEndpointSupport.Authenticate(request, authenticator);
        if (identity is null) return Results.Unauthorized();
        if (!body.Confirmed) return MiniAppEndpointSupport.Problem("confirmation_required", "Подтвердите создание нового профиля.");
        await deletion.RecreateAsync(identity, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> GetGatheringsAsync(HttpRequest request,
        AppDbContext dbContext, TelegramMiniAppAuthenticator authenticator,
        CommunityContextResolver resolver, GatheringPresentationService presentation,
        TimeProvider timeProvider, CancellationToken cancellationToken)
    {
        var identity = MiniAppEndpointSupport.Authenticate(request, authenticator);
        if (identity is null) return Results.Unauthorized();
        request.HttpContext.Response.Headers.CacheControl = "no-store";
        return Results.Ok(await ReadAgendaAsync(identity.TelegramUserId, dbContext, resolver, presentation, timeProvider, cancellationToken));
    }

    private static async Task<IResult> ExportAgendaAsync(HttpRequest request, AppDbContext dbContext,
        TelegramMiniAppAuthenticator authenticator, CommunityContextResolver resolver, GatheringPresentationService presentation,
        TimeProvider timeProvider, MiniAppLinkBuilder links, CancellationToken cancellationToken)
    {
        var identity = MiniAppEndpointSupport.Authenticate(request, authenticator);
        if (identity is null) return Results.Unauthorized();
        request.HttpContext.Response.Headers.CacheControl = "no-store";
        var agenda = await ReadAgendaAsync(identity.TelegramUserId, dbContext, resolver, presentation, timeProvider, cancellationToken);
        return Results.File(GatheringCalendarExport.Build(agenda, timeProvider.GetUtcNow(), links), "text/calendar; charset=utf-8", "oyinq-agenda.ics");
    }

    private static async Task<IReadOnlyList<ProfileGatheringPresentation>> ReadAgendaAsync(long telegramUserId, AppDbContext dbContext,
        CommunityContextResolver resolver, GatheringPresentationService presentation, TimeProvider timeProvider, CancellationToken cancellationToken)
    {
        var participantId = await dbContext.Participants.AsNoTracking()
            .Where(x => x.TelegramUserId == telegramUserId)
            .Select(x => (long?)x.Id).SingleOrDefaultAsync(cancellationToken);
        if (participantId is null) return [];
        var authorized = await resolver.ResolveAuthorizedAsync(telegramUserId, cancellationToken);
        var keys = authorized.Select(x => x.Key).ToArray();
        var communities = authorized.ToDictionary(x => x.Key);
        var now = timeProvider.GetUtcNow();
        var gatherings = await ProfileGatheringQuery.AgendaCandidates(dbContext.GameGatherings.AsNoTracking().Include(x => x.Participants),
                participantId.Value, keys, timeProvider.GetUtcNow())
            .ToArrayAsync(cancellationToken);
        return gatherings.Where(x => ProfileGatheringQuery.IsInAgenda(x, now)).Select(x => presentation.BuildProfileSchedule(
            x, communities[x.CommunityKey], participantId.Value, now)).ToArray();
    }

    private static async Task<IResult> GetAsync(HttpRequest request,
        AppDbContext dbContext, TelegramMiniAppAuthenticator authenticator,
        PrivateChatCapability privateChat, CancellationToken cancellationToken)
    {
        var identity = MiniAppEndpointSupport.Authenticate(request, authenticator);
        if (identity is null) return Results.Unauthorized();
        var participant = await dbContext.Participants.SingleAsync(x => x.TelegramUserId == identity.TelegramUserId, cancellationToken);
        return Results.Ok(Present(participant, await privateChat.StartUrlAsync(participant, null, null, cancellationToken)));
    }

    private static async Task<IResult> SaveAsync(HttpRequest request, SaveProfileRequest body,
        AppDbContext dbContext, TelegramMiniAppAuthenticator authenticator,
        CancellationToken cancellationToken)
    {
        var identity = MiniAppEndpointSupport.Authenticate(request, authenticator);
        if (identity is null) return Results.Unauthorized();
        var participant = await dbContext.Participants.SingleAsync(x => x.TelegramUserId == identity.TelegramUserId, cancellationToken);
        var displayName = body.DisplayName?.Trim();
        if (displayName?.Length > 128)
            return MiniAppEndpointSupport.Problem("validation", "Имя не должно быть длиннее 128 символов.");
        participant.PreferredDisplayName = string.IsNullOrWhiteSpace(displayName) ? null : displayName;
        participant.UpdatedAt = DateTimeOffset.UtcNow;
        await dbContext.SaveChangesAsync(cancellationToken);
        return Results.Ok(Present(participant));
    }

    private static object Present(Participant participant, string? startUrl = null) => new
    {
        BotStartRequired = participant.PrivateChatStartedAt is null || participant.TelegramDeliveryBlockedAt is not null,
        StartUrl = startUrl,
        participant.PreferredDisplayName,
        TelegramDisplayName = participant.DisplayName,
        participant.TelegramUsername
    };
}
