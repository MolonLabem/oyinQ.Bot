using System.Globalization;
using oyinQ.Bot.Features.Catalog;
using oyinQ.Bot.Common.Options;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc;
using oyinQ.Bot.Data;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Admin;
using oyinQ.Bot.Features.Communities;
using oyinQ.Bot.Features.Gatherings;
using oyinQ.Bot.Integrations.BoardGameGeek;
using oyinQ.Bot.Integrations.Telegram;

namespace oyinQ.Bot.Features.MiniApp;

internal sealed record CreateGatheringRequest(string CommunityKey, string GameSource, long BggId,
    IReadOnlyCollection<long>? SelectedExpansionIds, string StartsAtLocal,
    int MinimumPlayers, int DesiredPlayers, int MaximumPlayers, string? Description, bool CanTeachRules, bool ConfirmScheduleConflict = false, bool AddToCollection = false, bool BringToCamp = false,
    IReadOnlyCollection<long>? AddExpansionToCollectionIds = null, IReadOnlyCollection<long>? BringExpansionIds = null, Guid? OperationId = null, Guid? CopyFromPublicId = null, Guid? ProposalId = null,
    IReadOnlyCollection<Guid>? PreferredVoterIds = null, bool? IncludeGameSummary = null);
internal sealed record UpdateGatheringRequest(string CommunityKey, string StartsAtLocal,
    int MinimumPlayers, int DesiredPlayers, int MaximumPlayers, string? Description,
    bool CanTeachRules, IReadOnlyCollection<long>? SelectedExpansionIds, bool ConfirmScheduleConflict = false,
    IReadOnlyCollection<long>? AddExpansionToCollectionIds = null, IReadOnlyCollection<long>? BringExpansionIds = null,
    IReadOnlyCollection<GatheringParticipantNameChange>? ParticipantNames = null, bool? IncludeGameSummary = null);
internal sealed record GatheringActionRequest(string CommunityKey, string? Reason = null, bool ConfirmScheduleConflict = false);
internal sealed record GatheringGuestRequest(string CommunityKey, string? DisplayName = null);
internal sealed record GatheringListItemResponse(
    GatheringCardPresentation Card,
    string Status,
    bool IsOrganizer,
    DateTimeOffset StartsAtUtc,
    string CurrentUserStatus = "None", int? WaitlistPosition = null);
internal sealed record GatheringListPageResponse(
    IReadOnlyCollection<GatheringListItemResponse> Items,
    int Page,
    bool HasPrevious,
    bool HasNext);

internal static class GatheringEndpoints
{
    public static RouteGroupBuilder MapGatheringEndpoints(this RouteGroupBuilder group)
    {
        var gatherings = group.MapGroup("/gatherings");
        group.MapGatheringReadEndpoints();
        gatherings.MapPost("/", CreateAsync);
        gatherings.MapPut("/{publicId:guid}", UpdateAsync);
        gatherings.MapPost("/{publicId:guid}/join", JoinAsync);
        gatherings.MapPost("/{publicId:guid}/leave", LeaveAsync);
        gatherings.MapPost("/{publicId:guid}/guests", AddGuestAsync);
        gatherings.MapPut("/{publicId:guid}/guests/{guestId:long}", RenameGuestAsync);
        gatherings.MapDelete("/{publicId:guid}/guests/{guestId:long}", RemoveGuestAsync);
        gatherings.MapPost("/{publicId:guid}/{action}", LifecycleAsync);
        gatherings.MapPost("/{publicId:guid}/publication/retry", RetryPublicationAsync);
        return group;
    }

    private const int GatheringPageSize = 20;
    private sealed record AdminGatheringList;

    internal static RouteGroupBuilder MapGatheringReadEndpoints(this RouteGroupBuilder group)
    {
        group.MapGet("/gatherings", ListAsync);
        group.MapGet("/gatherings/{publicId:guid}", DetailAsync);
        group.MapGet("/admin/gatherings", ListAsync).WithMetadata(new AdminGatheringList());
        return group;
    }

    private static async Task<BotCommunity?> ReadManagedCommunityAsync(AppDbContext db, string key, CancellationToken ct) =>
        (await db.OyinQCommunities.AsNoTracking().Include(x => x.Camp)
            .SingleOrDefaultAsync(x => x.Key == key && x.DeletedAt == null, ct))?.ToBotCommunity();

    private static async Task<IResult> ListAsync(HttpRequest request,
        [FromQuery(Name = "community")] string community,
        [FromQuery(Name = "scope")] string? scope,
        [FromQuery(Name = "view")] string? view,
        [FromQuery(Name = "status")] string? status,
        [FromQuery(Name = "page")] int? page,
        [FromQuery(Name = "bggId")] long? bggId,
        [FromQuery(Name = "seats")] string? seats,
        AppDbContext dbContext, TelegramMiniAppAuthenticator authenticator,
        CommunityContextResolver resolver, IAdminAuthorizationService authorization, GatheringPresentationService presentation,
        TimeProvider timeProvider, GameProviderService providers,
        CancellationToken cancellationToken)
    {
        MiniAppCommunityAccess? access;
        if (request.HttpContext.GetEndpoint()?.Metadata.GetMetadata<AdminGatheringList>() is not null)
        {
            var identity = await MiniAppEndpointSupport.AuthenticateCommunityAdminAsync(request, community, authenticator, authorization, cancellationToken);
            if (identity is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var managed = await ReadManagedCommunityAsync(dbContext, community, cancellationToken);
            access = managed is null ? null : new(identity, managed);
        }
        else access = await MiniAppEndpointSupport.AuthorizeCommunityAsync(request, community, authenticator, resolver, cancellationToken);
        if (access is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (bggId is <= 0) return MiniAppEndpointSupport.Problem("validation", "Некорректный BGG ID.");
        if (seats is not (null or "all" or "available" or "full"))
            return MiniAppEndpointSupport.Problem("validation", "Неизвестный фильтр мест.");
        if (!GatheringListQuery.TryParse(scope, view, status, out var parsedScope))
            return MiniAppEndpointSupport.Problem("invalid_gathering_scope",
                "Поддерживаются scope=upcoming, history, completed или cancelled.", 400);
        var pageNumber = page ?? 1;
        if (pageNumber < 1 || pageNumber > int.MaxValue / GatheringPageSize)
            return MiniAppEndpointSupport.Problem("invalid_gathering_page", "Номер страницы должен быть больше нуля.", 400);
        request.HttpContext.Response.Headers.CacheControl = "no-store";
        var query = GatheringListQuery.ForGame(dbContext, community, bggId).AsNoTracking()
            .Include(x => x.Participants).Include(x => x.Guests).Include(x => x.OrganizerParticipant);
        var now = timeProvider.GetUtcNow();
        var values = await GatheringListQuery.Apply(query, parsedScope, now, seats)
            .Skip((pageNumber - 1) * GatheringPageSize)
            .Take(GatheringPageSize + 1)
            .ToArrayAsync(cancellationToken);
        var hasNext = values.Length > GatheringPageSize;
        var visible = values.Take(GatheringPageSize).ToArray();
        var participantId = await dbContext.Participants.Where(x => x.TelegramUserId == access.Identity.TelegramUserId)
            .Select(x => x.Id).SingleOrDefaultAsync(cancellationToken);
        // Batch by community/day; the list only exposes the warning, never provider identities.
        var boxStates = await providers.ForGatheringsAsync(access.Community.Mode == Common.Options.BotMode.Camp
            ? visible.Where(x => GatheringLifecycle.IsUpcoming(x, now)) : [], participantId, cancellationToken);
        var items = visible.Select(x =>
        {
            var participation = GatheringPresentationService.BuildParticipation(x, participantId);
            return new GatheringListItemResponse(presentation.BuildCard(x, access.Community, boxStates.GetValueOrDefault(x.PublicId)),
                x.Status.ToString(), participation.Status == "Organizer", x.StartsAtUtc,
                participation.Status, participation.WaitlistPosition);
        }).ToArray();
        return Results.Ok(new GatheringListPageResponse(items, pageNumber, pageNumber > 1, hasNext));
    }

    private static async Task<IResult> DetailAsync(HttpRequest request, Guid publicId, string community, bool? forEdit, bool? forAdministration,
        AppDbContext dbContext, TelegramMiniAppAuthenticator authenticator,
        CommunityContextResolver resolver,
        IAdminAuthorizationService authorization, GatheringPresentationService presentation,
        TimeProvider timeProvider, PrivateChatCapability privateChat, GameProviderService providers, RecruitmentDigestService recruitment, GameSummaryService summaries,
        CancellationToken cancellationToken)
    {
        var identity = MiniAppEndpointSupport.Authenticate(request, authenticator);
        if (identity is null) return Results.Unauthorized();
        var canAdminister = await authorization.CanAdministerCommunityAsync(identity.TelegramUserId, community, cancellationToken);
        if (forAdministration == true && !canAdminister) return Results.StatusCode(StatusCodes.Status403Forbidden);
        var access = forAdministration == true ? null
            : await MiniAppEndpointSupport.AuthorizeCommunityAsync(request, community, authenticator, resolver, cancellationToken);
        var resolvedCommunity = access?.Community;
        if (resolvedCommunity is null && canAdminister)
            resolvedCommunity = await ReadManagedCommunityAsync(dbContext, community, cancellationToken);
        if (resolvedCommunity is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        var gathering = await dbContext.GameGatherings.AsNoTracking()
            .Include(x => x.OrganizerParticipant).Include(x => x.Expansions)
            .Include(x => x.Participants).ThenInclude(x => x.Participant)
            .Include(x => x.Guests)
            .SingleOrDefaultAsync(x => x.PublicId == publicId && x.CommunityKey == community, cancellationToken);
        if (gathering is null) return Results.NotFound();
        var hasMemberAccess = access is not null;
        var me = gathering.Participants.SingleOrDefault(x => x.Participant.TelegramUserId == identity.TelegramUserId);
        var manages = gathering.OrganizerParticipant.TelegramUserId == identity.TelegramUserId;
        var organizerControls = hasMemberAccess && manages;
        var active = me?.Status is GatheringParticipationStatus.Confirmed or GatheringParticipationStatus.Waitlisted;
        var participant = await dbContext.Participants.SingleAsync(x => x.TelegramUserId == identity.TelegramUserId, cancellationToken);
        var startUrl = hasMemberAccess
            ? await privateChat.StartUrlAsync(participant, community, publicId, cancellationToken)
            : null;
        var now = timeProvider.GetUtcNow();
        var waitlisted = gathering.Participants.Where(x => x.Status == GatheringParticipationStatus.Waitlisted)
            .OrderBy(x => x.JoinedAt).ThenBy(x => x.Id).ToArray();
        var participation = GatheringPresentationService.BuildParticipation(gathering, participant.Id);
        var snapshot = GatheringGameSnapshotSerializer.Deserialize(gathering.GameSnapshotJson);
        var localStart = TimeZoneInfo.ConvertTime(gathering.StartsAtUtc,
            TimeZoneInfo.FindSystemTimeZoneById(resolvedCommunity.TimeZoneId));
        var canManage = GatheringAccessPolicy.CanManage(gathering, organizerControls, now);
        if (forEdit == true && !canManage) return Results.StatusCode(StatusCodes.Status403Forbidden);
        string? gameSummary = null;
        if (!gathering.HideGameSummary && snapshot.BggId is long gameId)
            gameSummary = forEdit == true ? await summaries.ReadAsync(gameId, cancellationToken)
                : await summaries.DemandAsync(gameId, cancellationToken);
        return Results.Ok(new
        {
            Gathering = presentation.BuildDetails(gathering, resolvedCommunity),
            IncludeGameSummary = !gathering.HideGameSummary,
            ShortDescriptionRu = gameSummary,
            Provider = await providers.ForGatheringAsync(gathering, participant.Id, cancellationToken),
            CanRecordPlay = GatheringAccessPolicy.CanRecordPlay(gathering, participant.Id, canAdminister),
            Status = gathering.Status.ToString(),
            BotStartRequired = hasMemberAccess
                && (participant.PrivateChatStartedAt is null || participant.TelegramDeliveryBlockedAt is not null),
            StartUrl = startUrl,
            CurrentUserStatus = participation.Status,
            CanEdit = canManage,
            CanCopy = organizerControls && snapshot.BggId > 0,
            CanRequestRecruitment = hasMemberAccess && GatheringRecruitment.CanRequest(gathering, participant.Id, now),
            RecruitmentDelivery = organizerControls ? await recruitment.LatestStatusAsync(community, cancellationToken) : null,
            CanClose = GatheringAccessPolicy.CanClose(gathering, organizerControls, now),
            CanReopen = GatheringAccessPolicy.CanReopen(gathering, organizerControls, now),
            CanCancel = GatheringAccessPolicy.CanCancel(gathering, organizerControls, now),
            CanManageGuests = canManage,
            HasStarted = gathering.StartsAtUtc <= now,
            CanJoin = hasMemberAccess && GatheringAccessPolicy.CanJoin(gathering, manages, active, now),
            CanLeave = hasMemberAccess && GatheringAccessPolicy.CanLeave(gathering, manages, active, now),
            WaitlistPosition = participation.WaitlistPosition,
            ConfirmedParticipants = new[] { new { Id = gathering.OrganizerParticipant.PublicId,
                    OriginalName = ParticipantPresentation.GetDisplayName(gathering.OrganizerParticipant),
                    DisplayNameOverride = gathering.OrganizerDisplayNameOverride,
                    Name = GatheringParticipantNames.GetDisplayName(gathering, gathering.OrganizerParticipant), IsOrganizer = true,
                    CanRename = gathering.OrganizerParticipant.DeletedAt is null,
                    ContactUrl = ParticipantPresentation.GetContactUrl(gathering.OrganizerParticipant) } }
                .Concat(gathering.Participants.Where(x => x.Status == GatheringParticipationStatus.Confirmed)
                    .Select(x => new { Id = x.Participant.PublicId, OriginalName = ParticipantPresentation.GetDisplayName(x.Participant),
                        x.DisplayNameOverride, Name = GatheringParticipantNames.GetDisplayName(x),
                        IsOrganizer = false, CanRename = x.Participant.DeletedAt is null, ContactUrl = ParticipantPresentation.GetContactUrl(x.Participant) })),
            WaitlistedParticipants = waitlisted.Select((x, index) => new
            { Id = x.Participant.PublicId, OriginalName = ParticipantPresentation.GetDisplayName(x.Participant),
                x.DisplayNameOverride, Name = GatheringParticipantNames.GetDisplayName(x), Position = index + 1,
                CanRename = x.Participant.DeletedAt is null,
                ContactUrl = ParticipantPresentation.GetContactUrl(x.Participant) }),
            GuestParticipants = gathering.Guests.OrderBy(x => x.CreatedAt).ThenBy(x => x.Id)
                .Select(x => new { x.Id, x.DisplayName }),
            PublicationStatus = gathering.PublicationStatus.ToString(),
            gathering.PublicationError,
            CanRetryPublication = (organizerControls || canAdminister)
                && gathering.PublicationStatus == GatheringPublicationStatus.Failed
            ,StartsAtLocal = localStart.ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture)
            ,gathering.MinimumPlayers
            ,gathering.DesiredPlayers
            ,gathering.MaximumPlayers
            ,GameMinimumPlayers = snapshot.MinPlayers
            ,GameMaximumPlayers = snapshot.MaxPlayers
            ,GameBaseMinimumPlayers = snapshot.BaseMinPlayers
            ,GameBaseMaximumPlayers = snapshot.BaseMaxPlayers
            ,GamePlayerRangeDefaulted = snapshot.PlayerRangeDefaulted
            ,gathering.Description
            ,gathering.CanTeachRules
            ,KnownExpansions = (snapshot.KnownExpansions ?? snapshot.SelectedExpansions)
            ,SelectedExpansionIds = snapshot.SelectedExpansions.Select(x => x.BggId)
        });
    }

    internal static async Task<IResult> CreateAsync(HttpRequest request, CreateGatheringRequest body,
        TelegramMiniAppAuthenticator authenticator, CommunityContextResolver resolver,
        GatheringManagementService management, GatheringPublicationService publication,
        ILogger<BoardGameGeekClient> logger, CancellationToken cancellationToken)
    {
        var access = await MiniAppEndpointSupport.AuthorizeCommunityAsync(request, body.CommunityKey,
            authenticator, resolver, cancellationToken);
        if (access is null) return Results.Forbid();
        try
        {
            var startsAt = ParseLocal(body.StartsAtLocal, access.Community.TimeZoneId);
            var gathering = await management.CreateAsync(access.Community, access.Identity,
                new(body.CommunityKey, body.GameSource, body.BggId, body.SelectedExpansionIds ?? [], startsAt,
                    body.MinimumPlayers, body.DesiredPlayers, body.MaximumPlayers,
                    body.Description, body.CanTeachRules, body.ConfirmScheduleConflict, body.AddToCollection, body.BringToCamp,
                    body.AddExpansionToCollectionIds, body.BringExpansionIds, body.OperationId, body.CopyFromPublicId, body.ProposalId, body.PreferredVoterIds, body.IncludeGameSummary), cancellationToken);
            var published = await publication.PublishAsync(gathering.PublicId, cancellationToken);
            return Results.Created($"/api/miniapp/gatherings/{gathering.PublicId}",
                new { gathering.PublicId, AnnouncementPublished = published });
        }
        catch (HttpRequestException exception)
        {
            logger.LogWarning(exception, "BGG failed while creating gathering from external game {BggId}.", body.BggId);
            return MiniAppEndpointSupport.Problem("bgg_unavailable",
                "BGG временно недоступен. Выберите сохранённую игру из каталога или попробуйте позже.", 503);
        }
        catch (Exception exception) { return MiniAppEndpointSupport.FromException(exception); }
    }

    private static async Task<IResult> UpdateAsync(HttpRequest request, Guid publicId,
        UpdateGatheringRequest body, TelegramMiniAppAuthenticator authenticator,
        CommunityContextResolver resolver, GatheringManagementService management,
        GatheringPublicationService publication,
        CancellationToken cancellationToken)
    {
        var access = await MiniAppEndpointSupport.AuthorizeCommunityAsync(request, body.CommunityKey,
            authenticator, resolver, cancellationToken);
        if (access is null) return Results.Forbid();
        try
        {
            var startsAt = ParseLocal(body.StartsAtLocal, access.Community.TimeZoneId);
            var result = await management.UpdateAsync(publicId, body.CommunityKey, access.Identity.TelegramUserId,
                new(startsAt, body.MinimumPlayers, body.DesiredPlayers, body.MaximumPlayers,
                    body.Description, body.CanTeachRules, body.SelectedExpansionIds ?? [], body.ConfirmScheduleConflict,
                    body.AddExpansionToCollectionIds, body.BringExpansionIds, body.ParticipantNames, body.IncludeGameSummary), cancellationToken);
            publication.NotifyPending(result.Gathering);
            return Results.NoContent();
        }
        catch (Exception exception) { return MiniAppEndpointSupport.FromException(exception); }
    }

    private static Task<IResult> JoinAsync(HttpRequest request, Guid publicId, GatheringActionRequest body,
        TelegramMiniAppAuthenticator authenticator, CommunityContextResolver resolver,
        GatheringService service, GatheringPublicationService publication,
        TimeProvider timeProvider,
        CancellationToken cancellationToken) => MutateParticipationAsync(true, request, publicId, body,
            authenticator, resolver, service, publication, timeProvider, cancellationToken);

    private static Task<IResult> LeaveAsync(HttpRequest request, Guid publicId, GatheringActionRequest body,
        TelegramMiniAppAuthenticator authenticator, CommunityContextResolver resolver,
        GatheringService service, GatheringPublicationService publication,
        TimeProvider timeProvider,
        CancellationToken cancellationToken) => MutateParticipationAsync(false, request, publicId, body,
            authenticator, resolver, service, publication, timeProvider, cancellationToken);

    private static Task<IResult> AddGuestAsync(HttpRequest request, Guid publicId, GatheringGuestRequest body,
        TelegramMiniAppAuthenticator authenticator, CommunityContextResolver resolver,
        GatheringService service, GatheringPublicationService publication,
        TimeProvider timeProvider,
        CancellationToken cancellationToken) => MutateGuestAsync("add", request, publicId, null, body,
            authenticator, resolver, service, publication, timeProvider, cancellationToken);

    private static Task<IResult> RenameGuestAsync(HttpRequest request, Guid publicId, long guestId,
        GatheringGuestRequest body, TelegramMiniAppAuthenticator authenticator, CommunityContextResolver resolver,
        GatheringService service, GatheringPublicationService publication,
        TimeProvider timeProvider,
        CancellationToken cancellationToken) => MutateGuestAsync("rename", request, publicId, guestId, body,
            authenticator, resolver, service, publication, timeProvider, cancellationToken);

    private static Task<IResult> RemoveGuestAsync(HttpRequest request, Guid publicId, long guestId,
        [FromBody] GatheringGuestRequest body, TelegramMiniAppAuthenticator authenticator, CommunityContextResolver resolver,
        GatheringService service, GatheringPublicationService publication,
        TimeProvider timeProvider,
        CancellationToken cancellationToken) => MutateGuestAsync("remove", request, publicId, guestId, body,
            authenticator, resolver, service, publication, timeProvider, cancellationToken);

    private static async Task<IResult> MutateGuestAsync(string action, HttpRequest request, Guid publicId,
        long? guestId, GatheringGuestRequest body, TelegramMiniAppAuthenticator authenticator,
        CommunityContextResolver resolver, GatheringService service, GatheringPublicationService publication,
        TimeProvider timeProvider, CancellationToken cancellationToken)
    {
        var access = await MiniAppEndpointSupport.AuthorizeCommunityAsync(request, body.CommunityKey,
            authenticator, resolver, cancellationToken);
        if (access is null) return Results.Forbid();
        try
        {
            var now = timeProvider.GetUtcNow();
            var result = action switch
            {
                "add" => await service.AddGuestAsync(publicId, body.CommunityKey,
                    access.Identity.TelegramUserId, body.DisplayName, now, cancellationToken),
                "rename" => await service.RenameGuestAsync(publicId, guestId!.Value, body.CommunityKey,
                    access.Identity.TelegramUserId, body.DisplayName, now, cancellationToken),
                "remove" => await service.RemoveGuestAsync(publicId, guestId!.Value, body.CommunityKey,
                    access.Identity.TelegramUserId, now, cancellationToken),
                _ => throw new InvalidOperationException("Неизвестное действие с гостем.")
            };
            publication.NotifyPending(result.Gathering);
            return Results.NoContent();
        }
        catch (Exception exception) { return MiniAppEndpointSupport.FromException(exception); }
    }

    private static async Task<IResult> MutateParticipationAsync(bool join, HttpRequest request, Guid publicId,
        GatheringActionRequest body, TelegramMiniAppAuthenticator authenticator,
        CommunityContextResolver resolver, GatheringService service,
        GatheringPublicationService publication, TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var access = await MiniAppEndpointSupport.AuthorizeCommunityAsync(request, body.CommunityKey,
            authenticator, resolver, cancellationToken);
        if (access is null) return Results.Forbid();
        try
        {
            var result = join
                ? await service.JoinAsync(publicId, body.CommunityKey, access.Identity.TelegramUserId,
                    timeProvider.GetUtcNow(), cancellationToken, body.ConfirmScheduleConflict)
                : await service.LeaveAsync(publicId, body.CommunityKey, access.Identity.TelegramUserId,
                    timeProvider.GetUtcNow(), cancellationToken);
            publication.NotifyPending(result.Gathering);
            return Results.NoContent();
        }
        catch (Exception exception) { return MiniAppEndpointSupport.FromException(exception); }
    }

    private static async Task<IResult> LifecycleAsync(HttpRequest request, Guid publicId, string action,
        GatheringActionRequest body, TelegramMiniAppAuthenticator authenticator,
        CommunityContextResolver resolver, GatheringManagementService management,
        GatheringPublicationService publication, CancellationToken cancellationToken)
    {
        var access = await MiniAppEndpointSupport.AuthorizeCommunityAsync(request, body.CommunityKey,
            authenticator, resolver, cancellationToken);
        if (access is null) return Results.Forbid();
        try
        {
            var gathering = await management.ChangeLifecycleAsync(publicId, body.CommunityKey,
                access.Identity.TelegramUserId, action, body.Reason, cancellationToken);
            publication.NotifyPending(gathering);
            return Results.NoContent();
        }
        catch (Exception exception) { return MiniAppEndpointSupport.FromException(exception); }
    }

    private static async Task<IResult> RetryPublicationAsync(HttpRequest request, Guid publicId,
        GatheringActionRequest body, AppDbContext dbContext, TelegramMiniAppAuthenticator authenticator,
        CommunityContextResolver resolver, IAdminAuthorizationService authorization,
        GatheringPublicationService publication,
        CancellationToken cancellationToken)
    {
        var identity = MiniAppEndpointSupport.Authenticate(request, authenticator);
        if (identity is null) return Results.Unauthorized();
        var access = await MiniAppEndpointSupport.AuthorizeCommunityAsync(request, body.CommunityKey,
            authenticator, resolver, cancellationToken);
        var canAdminister = await authorization.CanAdministerCommunityAsync(
            identity.TelegramUserId, body.CommunityKey, cancellationToken);
        if (access is null && !canAdminister) return Results.StatusCode(StatusCodes.Status403Forbidden);
        var organizerTelegramUserId = await dbContext.GameGatherings.AsNoTracking()
            .Where(x => x.PublicId == publicId && x.CommunityKey == body.CommunityKey)
            .Select(x => (long?)x.OrganizerParticipant.TelegramUserId)
            .SingleOrDefaultAsync(cancellationToken);
        if (organizerTelegramUserId is null) return Results.NotFound();
        var manages = access is not null && organizerTelegramUserId == identity.TelegramUserId;
        if (!manages && !canAdminister) return Results.StatusCode(StatusCodes.Status403Forbidden);
        return Results.Ok(new { Published = await publication.PublishAsync(publicId, cancellationToken) });
    }

    private static DateTimeOffset ParseLocal(string value, string timeZoneId) => CommunityTime.ParseLocal(value, timeZoneId);
}
