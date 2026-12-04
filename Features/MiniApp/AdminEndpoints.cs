using System.IO.Compression;
using Microsoft.EntityFrameworkCore;
using oyinQ.Bot.Common.Options;
using oyinQ.Bot.Data;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Admin;
using oyinQ.Bot.Features.Collections;
using oyinQ.Bot.Features.Communities;
using oyinQ.Bot.Features.Gatherings;
using oyinQ.Bot.Integrations.Telegram;

namespace oyinQ.Bot.Features.MiniApp;

internal sealed record CreatePeerSelectionRequest(string Purpose, string? CommunityKey);
internal sealed record PeerSelectionTokenRequest(Guid SelectionId, string CommunityKey);
internal sealed record CreateClubRequest(Guid? SelectionId, long? KnownTelegramChatId, string? Name,
    string TimeZoneId, int? ManagedMessageThreadId = null, ChatWideTopicAssignment? ExistingTopicAssignment = null, bool UsesSharedCollection = true);
internal sealed record CreateCampRequest(Guid? SelectionId, long? KnownTelegramChatId, string? Name,
    string StartsAtLocal, string EndsAtLocal,
    long? SourceClubId, string? TimeZoneId, CampConfiguration? Configuration = null, int? ManagedMessageThreadId = null, ChatWideTopicAssignment? ExistingTopicAssignment = null);
internal sealed record UpdateCommunityRequest(string Name, string TimeZoneId, bool IsActive, bool? UsesSharedCollection = null);
internal sealed record UpdateCampRequest(string Name, string TimeZoneId, string StartsAtLocal, string EndsAtLocal,
    CampConfiguration? Configuration = null);
internal sealed record ChangeCampStatusRequest(string Status);
internal sealed record CopyClubCollectionRequest(long SourceClubId, long ExpectedRevision);
internal sealed record CopyCampCollectionRequest(long SourceClubId);
internal sealed record CreateForumTopicRequest(string? Name);
internal sealed record UpdatePostingTopicRequest(int? MessageThreadId, bool? TopicScoped = null);

internal static class AdminEndpoints
{
    public static RouteGroupBuilder MapAdminEndpoints(this RouteGroupBuilder group)
    {
        var admin = group.MapGroup("/admin");
        admin.MapGet("/overview", OverviewAsync);
        admin.MapGet("/groups/{chatId:long}/topics", GroupTopicsAsync);
        admin.MapPost("/groups/{chatId:long}/topics", CreateGroupTopicAsync);
        admin.MapPost("/communities/{communityKey}/release-topic", ReleaseTopicAsync);
        admin.MapGet("/communities/{communityKey}/administrators", AdministratorsAsync);
        admin.MapGet("/communities/{communityKey}/administrator-candidates", AdministratorCandidatesAsync);
        admin.MapGet("/communities/{communityKey}/posting-topic", PostingTopicAsync);
        admin.MapPut("/communities/{communityKey}/posting-topic", UpdatePostingTopicAsync);
        admin.MapPost("/communities/{communityKey}/administrators/{telegramUserId:long}",
            AddAdministratorCandidateAsync);
        admin.MapPost("/peer-selections", CreatePeerSelectionAsync);
        admin.MapGet("/peer-selections/{publicId:guid}", GetPeerSelectionAsync);
        admin.MapPost("/peer-selections/{publicId:guid}/fallback", SendFallbackAsync);
        admin.MapPost("/administrators/from-selection", AddAdministratorsAsync);
        admin.MapDelete("/communities/{communityKey}/administrators/{telegramUserId:long}", RemoveAdministratorAsync);
        admin.MapPost("/clubs", CreateClubAsync);
        admin.MapPut("/clubs/{clubId:long}", UpdateClubAsync);
        admin.MapDelete("/clubs/{clubId:long}", DeleteClubAsync);
        admin.MapPost("/clubs/{clubId:long}/collection/from-club", CopyClubCollectionAsync);
        admin.MapPost("/camps", CreateCampAsync);
        admin.MapCampPricingPreviewEndpoints();
        admin.MapPut("/camps/{campId:long}", UpdateCampAsync);
        admin.MapDelete("/camps/{campId:long}", DeleteCampAsync);
        admin.MapCampParticipantEndpoints();
        admin.MapPost("/camps/{campId:long}/base-collection/from-club", CopyCampCollectionAsync);
        admin.MapPost("/camps/{campId:long}/status", ChangeCampStatusAsync);
        admin.MapGet("/exports/statistics.zip", ExportAsync);
        return group;
    }

    internal static RouteGroupBuilder MapCampParticipantEndpoints(this RouteGroupBuilder admin)
    {
        admin.MapGet("/camps/{campId:long}/participants", CampParticipantsAsync);
        admin.MapPost("/camps/{campId:long}/participants/send-to-me", SendCampParticipantsToMeAsync);
        admin.MapGet("/camps/{campId:long}/participants/export/{format}", ExportCampParticipantsAsync);
        admin.MapPost("/camps/{campId:long}/participants/export/{format}/send-to-me", SendCampParticipantFileAsync);
        return admin;
    }

    private static async Task<IResult> CampParticipantsAsync(HttpRequest request, long campId,
        TelegramMiniAppAuthenticator authenticator, CampParticipantAdminService participants,
        CancellationToken cancellationToken)
    {
        var identity = MiniAppEndpointSupport.Authenticate(request, authenticator);
        if (identity is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        request.HttpContext.Response.Headers.CacheControl = "no-store";
        try { return Results.Ok(await participants.GetAsync(identity.TelegramUserId, campId, cancellationToken, ParticipantFilter(request))); }
        catch (Exception exception) { return MiniAppEndpointSupport.FromException(exception); }
    }

    private static CampParticipantFilter ParticipantFilter(HttpRequest request, bool export = false)
    {
        if (export)
        {
            var scope = request.Query["scope"].ToString();
            if (scope is "" or "all") return new();
            if (scope != "filtered") throw new ArgumentException("Выберите всех участников или результат фильтра.");
        }
        DateOnly? date = null;
        if (request.Query["attendanceDate"].ToString() is { Length: > 0 } value)
        {
            if (!DateOnly.TryParseExact(value, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var parsed))
                throw new ArgumentException("Укажите дату участия в формате ГГГГ-ММ-ДД.");
            date = parsed;
        }
        return new(request.Query["search"], date, request.Query["accommodation"]);
    }

    private static async Task<IResult> ExportCampParticipantsAsync(HttpRequest request, long campId, string format,
        TelegramMiniAppAuthenticator authenticator, CampParticipantAdminService participants, CancellationToken cancellationToken)
    {
        request.HttpContext.Response.Headers.CacheControl = "no-store";
        var identity = MiniAppEndpointSupport.Authenticate(request, authenticator);
        if (identity is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        try
        {
            var file = await participants.ExportAsync(identity.TelegramUserId, campId, format, cancellationToken, ParticipantFilter(request, true));
            return Results.File(file.Content, file.ContentType, file.FileName);
        }
        catch (Exception exception) { return MiniAppEndpointSupport.FromException(exception); }
    }

    private static async Task<IResult> SendCampParticipantFileAsync(HttpRequest request, long campId, string format,
        TelegramMiniAppAuthenticator authenticator, CampParticipantAdminService participants, CancellationToken cancellationToken)
    {
        request.HttpContext.Response.Headers.CacheControl = "no-store";
        var identity = MiniAppEndpointSupport.Authenticate(request, authenticator);
        if (identity is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        try
        {
            return Results.Ok(await participants.SendFileToActorAsync(identity.TelegramUserId, campId, format,
                cancellationToken, ParticipantFilter(request, true)));
        }
        catch (Exception exception) { return MiniAppEndpointSupport.FromException(exception); }
    }

    private static Task<IResult> DeleteClubAsync(HttpRequest request, long clubId,
        TelegramMiniAppAuthenticator authenticator, CommunityDeletionService deletion,
        GatheringPublicationService publication,
        CancellationToken cancellationToken) =>
        DeleteCommunityAsync(request, authenticator,
            (actor, token) => deletion.DeleteClubAsync(actor, clubId, token), publication,
            cancellationToken);

    private static Task<IResult> DeleteCampAsync(HttpRequest request, long campId,
        TelegramMiniAppAuthenticator authenticator, CommunityDeletionService deletion,
        GatheringPublicationService publication,
        CancellationToken cancellationToken) =>
        DeleteCommunityAsync(request, authenticator,
            (actor, token) => deletion.DeleteCampAsync(actor, campId, token), publication,
            cancellationToken);

    private static async Task<IResult> DeleteCommunityAsync(HttpRequest request,
        TelegramMiniAppAuthenticator authenticator,
        Func<long, CancellationToken, Task<CommunityDeletionResult>> delete,
        GatheringPublicationService publication,
        CancellationToken cancellationToken)
    {
        var identity = MiniAppEndpointSupport.Authenticate(request, authenticator);
        if (identity is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        try
        {
            var result = await delete(identity.TelegramUserId, cancellationToken);
            foreach (var gatheringId in result.CancelledGatheringIds)
            {
                await publication.PublishAsync(gatheringId, cancellationToken);
            }
            return Results.Ok(new { result.AlreadyDeleted, result.Name });
        }
        catch (Exception exception) { return MiniAppEndpointSupport.FromException(exception); }
    }

    private static async Task<IResult> SendCampParticipantsToMeAsync(HttpRequest request, long campId,
        TelegramMiniAppAuthenticator authenticator, CampParticipantAdminService participants,
        CancellationToken cancellationToken)
    {
        request.HttpContext.Response.Headers.CacheControl = "no-store";
        var identity = MiniAppEndpointSupport.Authenticate(request, authenticator);
        if (identity is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        try
        {
            return Results.Ok(await participants.SendToActorAsync(identity.TelegramUserId, campId,
                cancellationToken, ParticipantFilter(request, true)));
        }
        catch (Exception exception) { return MiniAppEndpointSupport.FromException(exception); }
    }

    private static async Task<IResult> PostingTopicAsync(HttpRequest request, string communityKey,
        TelegramMiniAppAuthenticator authenticator, PostingTopicService postingTopics,
        CancellationToken cancellationToken)
    {
        var identity = MiniAppEndpointSupport.Authenticate(request, authenticator);
        if (identity is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        try
        {
            return Results.Ok(await postingTopics.GetAsync(identity.TelegramUserId, communityKey,
                cancellationToken));
        }
        catch (Exception exception) { return MiniAppEndpointSupport.FromException(exception); }
    }

    private static async Task<IResult> UpdatePostingTopicAsync(HttpRequest request, string communityKey,
        UpdatePostingTopicRequest body, TelegramMiniAppAuthenticator authenticator,
        PostingTopicService postingTopics, CancellationToken cancellationToken)
    {
        var identity = MiniAppEndpointSupport.Authenticate(request, authenticator);
        if (identity is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        try
        {
            await postingTopics.SetAsync(identity.TelegramUserId, communityKey, body.MessageThreadId,
                cancellationToken, body.TopicScoped);
            return Results.NoContent();
        }
        catch (Exception exception) { return MiniAppEndpointSupport.FromException(exception); }
    }

    private static async Task<IResult> GroupTopicsAsync(HttpRequest request, long chatId,
        TelegramMiniAppAuthenticator authenticator, PostingTopicService topics, CancellationToken ct)
    {
        var identity = MiniAppEndpointSupport.Authenticate(request, authenticator);
        if (identity is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        try { return Results.Ok(await topics.GetGroupAsync(identity.TelegramUserId, chatId, ct)); }
        catch (Exception exception) { return MiniAppEndpointSupport.FromException(exception); }
    }

    private static async Task<IResult> CreateGroupTopicAsync(HttpRequest request, long chatId, CreateForumTopicRequest body,
        TelegramMiniAppAuthenticator authenticator, PostingTopicService topics, CancellationToken ct)
    {
        var identity = MiniAppEndpointSupport.Authenticate(request, authenticator);
        if (identity is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        try { return Results.Ok(await topics.CreateForumTopicAsync(identity.TelegramUserId, chatId, body.Name, ct)); }
        catch (Exception exception) { return MiniAppEndpointSupport.FromException(exception); }
    }

    private static async Task<IResult> ReleaseTopicAsync(HttpRequest request, string communityKey,
        TelegramMiniAppAuthenticator authenticator, PostingTopicService topics, CancellationToken ct)
    {
        var identity = MiniAppEndpointSupport.Authenticate(request, authenticator);
        if (identity is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        try
        {
            await topics.ReleaseArchivedTopicAsync(identity.TelegramUserId, communityKey, ct);
            return Results.NoContent();
        }
        catch (Exception exception) { return MiniAppEndpointSupport.FromException(exception); }
    }

    internal static async Task<IResult> OverviewAsync(HttpRequest request, AppDbContext dbContext,
        TelegramMiniAppAuthenticator authenticator, IAdminAuthorizationService authorization,
        TelegramCommunityPhotoService photos, CancellationToken cancellationToken)
    {
        var identity = await AdminIdentityAsync(request, authenticator, authorization, cancellationToken);
        if (identity is null)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        var access = await authorization.GetAdminPanelChatsAsync(identity.TelegramUserId, cancellationToken);
        var avatars = new Dictionary<long, string?>();
        foreach (var chatId in access.Select(x => x.TelegramChatId).Distinct())
            avatars[chatId] = await photos.GetDataUrlAsync(chatId, cancellationToken);
        var approvedKeys = access.Where(x => x.IsApproved && x.CommunityKey is not null)
            .Select(x => x.CommunityKey!).ToHashSet();
        var unavailableKeys = access.Where(x => x.IsBotUnavailable).Select(x => x.CommunityKey).ToHashSet();
        var clubs = await dbContext.Clubs.AsNoTracking().Include(x => x.BotChat)
            .Where(x => approvedKeys.Contains(x.BotChatKey)).OrderBy(x => x.Name)
            .Select(x => new { x.Id, x.BotChatKey, x.Name, x.BotChat.TimeZoneId, x.BotChat.ManagedMessageThreadId, x.BotChat.TopicReleasedAt,
                TelegramTitle = dbContext.KnownTelegramChats.Where(chat => chat.TelegramChatId == x.BotChat.TelegramChatId)
                    .Select(chat => chat.Title).FirstOrDefault() ?? x.BotChat.Name,
                ManagedTopicName = dbContext.TelegramForumTopics
                    .Where(t => t.TelegramChatId == x.BotChat.TelegramChatId && t.MessageThreadId == (x.BotChat.ManagedMessageThreadId ?? x.BotChat.PostingMessageThreadId))
                    .Select(t => t.Name).FirstOrDefault(),
                x.BotChat.TelegramChatId, x.BotChat.IsActive, x.UsesSharedCollection, CanEditCollection = x.UsesSharedCollection && x.SourceClubId == null, x.CollectionRevision, x.UpdatedAt,
                Gatherings = x.BotChat.Gatherings.Count })
            .ToArrayAsync(cancellationToken);
        var clubViews = new List<object>();
        foreach (var club in clubs)
            clubViews.Add(new { club.Id, CommunityKey = club.BotChatKey,
                club.Name, club.TelegramTitle, club.TelegramChatId, club.TimeZoneId, club.IsActive,
                club.ManagedMessageThreadId, club.ManagedTopicName, club.TopicReleasedAt, IsApproved = true,
                IsBotUnavailable = unavailableKeys.Contains(club.BotChatKey),
                GameCount = club.UsesSharedCollection ? (await new SharedCollectionReader(dbContext).SourceAsync(club.Id, cancellationToken)).ReadCollection().Games.Count : 0,
                club.CanEditCollection, club.UsesSharedCollection, club.CollectionRevision, club.UpdatedAt, club.Gatherings,
                AvatarUrl = avatars.GetValueOrDefault(club.TelegramChatId) });
        var camps = await dbContext.Camps.AsNoTracking().Include(x => x.BotChat).Include(x => x.SourceClub)
            .Where(x => approvedKeys.Contains(x.BotChatKey))
            .OrderByDescending(x => x.StartsAtUtc).Select(x => new
            {
                x.Id, CommunityKey = x.BotChatKey, x.Name, x.BotChat.ManagedMessageThreadId, x.BotChat.TopicReleasedAt,
                TelegramTitle = dbContext.KnownTelegramChats.Where(chat => chat.TelegramChatId == x.BotChat.TelegramChatId)
                    .Select(chat => chat.Title).FirstOrDefault() ?? x.BotChat.Name,
                ManagedTopicName = dbContext.TelegramForumTopics
                    .Where(t => t.TelegramChatId == x.BotChat.TelegramChatId && t.MessageThreadId == (x.BotChat.ManagedMessageThreadId ?? x.BotChat.PostingMessageThreadId))
                    .Select(t => t.Name).FirstOrDefault(),
                x.BotChat.TelegramChatId, x.BotChat.TimeZoneId, IsApproved = true,
                Status = x.Status.ToString(), x.StartsAtUtc, x.EndsAtUtc, x.ConfigurationJson,
                SourceClubId = x.SourceClub != null && approvedKeys.Contains(x.SourceClub.BotChatKey)
                    ? x.SourceClubId : null,
                SourceClubName = x.SourceClub != null && approvedKeys.Contains(x.SourceClub.BotChatKey)
                    ? x.SourceClub.Name : null,
                Registrations = x.Registrations.Count, Contributions = x.Contributions.Count,
                Gatherings = x.BotChat.Gatherings.Count
            }).ToArrayAsync(cancellationToken);
        var campViews = new List<object>();
        foreach (var camp in camps)
            campViews.Add(new { camp.Id, camp.CommunityKey, camp.Name, camp.TelegramTitle, camp.TelegramChatId,
                camp.TimeZoneId, camp.IsApproved, camp.Status, camp.StartsAtUtc, camp.EndsAtUtc,
                camp.ManagedMessageThreadId, camp.ManagedTopicName, camp.TopicReleasedAt,
                Configuration = CampConfigurationRules.Read(camp.ConfigurationJson),
                IsBotUnavailable = unavailableKeys.Contains(camp.CommunityKey),
                camp.SourceClubId, camp.SourceClubName, camp.Registrations, camp.Contributions, camp.Gatherings,
                AvatarUrl = avatars.GetValueOrDefault(camp.TelegramChatId) });
        var lockedAccess = access.Where(x => !x.IsApproved).ToArray();
        var lockedKeys = lockedAccess.Select(x => x.CommunityKey).OfType<string>().ToArray();
        var lockedDetails = await dbContext.OyinQCommunities.AsNoTracking().Where(x => lockedKeys.Contains(x.Key))
            .Select(x => new
            {
                x.Key, x.TopicReleasedAt,
                Status = x.Camp == null ? null : x.Camp.Status.ToString(),
                TopicName = dbContext.TelegramForumTopics.Where(t => t.TelegramChatId == x.TelegramChatId &&
                        t.MessageThreadId == (x.ManagedMessageThreadId ?? x.PostingMessageThreadId))
                    .Select(t => t.Name ?? TelegramForumTopic.UnknownName).FirstOrDefault(),
                x.ManagedMessageThreadId,
                TelegramTitle = dbContext.KnownTelegramChats.Where(t => t.TelegramChatId == x.TelegramChatId)
                    .Select(t => t.Title).FirstOrDefault()
            }).ToDictionaryAsync(x => x.Key, cancellationToken);
        var locked = lockedAccess.Select(x =>
        {
            var detail = x.CommunityKey is { } key ? lockedDetails.GetValueOrDefault(key) : null;
            return new
            {
                x.CommunityKey, x.TelegramChatId, x.Name, x.Mode, x.IsActive, IsApproved = false,
                CanInitialize = x.CommunityKey is null, TelegramTitle = detail?.TelegramTitle, AvatarUrl = avatars[x.TelegramChatId],
                Status = detail?.Status, ManagedTopicName = detail?.TopicName, ManagedMessageThreadId = detail?.ManagedMessageThreadId, TopicReleasedAt = detail?.TopicReleasedAt
            };
        });
        return Results.Ok(new { Clubs = clubViews, Camps = campViews, LockedCommunities = locked,
            IsSuperAdmin = authorization.IsSuperAdmin(identity.TelegramUserId) });
    }

    private static async Task<IResult> AdministratorsAsync(HttpRequest request, string communityKey,
        TelegramMiniAppAuthenticator authenticator, IAdminAuthorizationService authorization,
        CancellationToken cancellationToken)
    {
        var identity = MiniAppEndpointSupport.Authenticate(request, authenticator);
        if (identity is null || !await authorization.CanManageAdminsAsync(identity.TelegramUserId,
                communityKey, cancellationToken)) return Results.StatusCode(StatusCodes.Status403Forbidden);
        return Results.Ok(await authorization.ListGroupAdminsAsync(identity.TelegramUserId, communityKey,
            cancellationToken));
    }

    private static async Task<IResult> AdministratorCandidatesAsync(HttpRequest request, string communityKey,
        TelegramMiniAppAuthenticator authenticator, IAdminAuthorizationService authorization,
        CancellationToken cancellationToken)
    {
        var identity = MiniAppEndpointSupport.Authenticate(request, authenticator);
        if (identity is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        try
        {
            return Results.Ok(await authorization.ListEligibleGroupAdminsAsync(identity.TelegramUserId,
                communityKey, cancellationToken));
        }
        catch (Exception exception) { return MiniAppEndpointSupport.FromException(exception); }
    }

    private static async Task<IResult> AddAdministratorCandidateAsync(HttpRequest request, string communityKey,
        long telegramUserId, TelegramMiniAppAuthenticator authenticator,
        IAdminAuthorizationService authorization, CancellationToken cancellationToken)
    {
        var identity = MiniAppEndpointSupport.Authenticate(request, authenticator);
        if (identity is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        try
        {
            await authorization.GrantEligibleGroupAdminAsync(identity.TelegramUserId, communityKey,
                telegramUserId, cancellationToken);
            return Results.NoContent();
        }
        catch (Exception exception) { return MiniAppEndpointSupport.FromException(exception); }
    }

    private static async Task<IResult> CreatePeerSelectionAsync(HttpRequest request,
        CreatePeerSelectionRequest body, TelegramMiniAppAuthenticator authenticator,
        IAdminAuthorizationService authorization, TelegramPeerSelectionService selections,
        CancellationToken cancellationToken)
    {
        var identity = await AdminIdentityAsync(request, authenticator, authorization, cancellationToken);
        if (identity is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (!Enum.TryParse<TelegramPeerSelectionPurpose>(body.Purpose, true, out var purpose))
            return MiniAppEndpointSupport.Problem("validation", "Неизвестное назначение выбора Telegram.");
        if (purpose is TelegramPeerSelectionPurpose.CreateClubChat or TelegramPeerSelectionPurpose.CreateCampChat)
        {
            if (!authorization.IsSuperAdmin(identity.TelegramUserId)) return Results.StatusCode(StatusCodes.Status403Forbidden);
        }
        else if (purpose == TelegramPeerSelectionPurpose.AddAdministrator
                 && (string.IsNullOrWhiteSpace(body.CommunityKey)
                     || !await authorization.CanManageAdminsAsync(identity.TelegramUserId, body.CommunityKey,
                         cancellationToken))) return Results.StatusCode(StatusCodes.Status403Forbidden);
        try { return Results.Ok(await selections.CreateAsync(identity.TelegramUserId, purpose, cancellationToken)); }
        catch (Exception exception) { return MiniAppEndpointSupport.FromException(exception); }
    }

    private static async Task<IResult> GetPeerSelectionAsync(HttpRequest request, Guid publicId,
        TelegramMiniAppAuthenticator authenticator, IAdminAuthorizationService authorization,
        TelegramPeerSelectionService selections, CancellationToken cancellationToken)
    {
        var identity = await AdminIdentityAsync(request, authenticator, authorization, cancellationToken);
        if (identity is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        try { return Results.Ok(await selections.GetAsync(publicId, identity.TelegramUserId, cancellationToken)); }
        catch (Exception exception) { return MiniAppEndpointSupport.FromException(exception); }
    }

    private static async Task<IResult> SendFallbackAsync(HttpRequest request, Guid publicId,
        TelegramMiniAppAuthenticator authenticator, IAdminAuthorizationService authorization,
        TelegramPeerSelectionService selections, CancellationToken cancellationToken)
    {
        var identity = await AdminIdentityAsync(request, authenticator, authorization, cancellationToken);
        if (identity is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        try
        {
            var botUrl = await selections.SendFallbackAsync(publicId, identity.TelegramUserId, cancellationToken);
            return Results.Ok(new { botUrl });
        }
        catch (Exception exception) { return MiniAppEndpointSupport.FromException(exception); }
    }

    private static async Task<IResult> AddAdministratorsAsync(HttpRequest request,
        PeerSelectionTokenRequest body, TelegramMiniAppAuthenticator authenticator,
        IAdminAuthorizationService authorization, TelegramPeerSelectionService selections,
        CancellationToken cancellationToken)
    {
        var identity = MiniAppEndpointSupport.Authenticate(request, authenticator);
        if (identity is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (!await authorization.CanManageAdminsAsync(identity.TelegramUserId, body.CommunityKey,
                cancellationToken)) return Results.StatusCode(StatusCodes.Status403Forbidden);
        try
        {
            var result = await selections.ConsumeAsync(body.SelectionId, identity.TelegramUserId,
                TelegramPeerSelectionPurpose.AddAdministrator, cancellationToken);
            if (result.Users is null || result.Users.Count == 0)
                return MiniAppEndpointSupport.Problem("validation", "Telegram не вернул пользователей.");
            foreach (var user in result.Users)
                await authorization.GrantGroupAdminAsync(identity.TelegramUserId, body.CommunityKey,
                    user.TelegramUserId, user.DisplayName, user.Username, cancellationToken);
            return Results.Ok(await authorization.ListGroupAdminsAsync(identity.TelegramUserId,
                body.CommunityKey, cancellationToken));
        }
        catch (Exception exception) { return MiniAppEndpointSupport.FromException(exception); }
    }

    private static async Task<IResult> RemoveAdministratorAsync(HttpRequest request, string communityKey,
        long telegramUserId, TelegramMiniAppAuthenticator authenticator,
        IAdminAuthorizationService authorization,
        CancellationToken cancellationToken)
    {
        var identity = MiniAppEndpointSupport.Authenticate(request, authenticator);
        if (identity is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        try
        {
            await authorization.RevokeGroupAdminAsync(identity.TelegramUserId, communityKey,
                telegramUserId, cancellationToken);
            return Results.NoContent();
        }
        catch (Exception exception) { return MiniAppEndpointSupport.FromException(exception); }
    }

    private static async Task<IResult> CreateClubAsync(HttpRequest request, CreateClubRequest body,
        AppDbContext dbContext,
        TelegramMiniAppAuthenticator authenticator, IAdminAuthorizationService authorization,
        TelegramPeerSelectionService selections, ManagedCommunityService communities,
        ITelegramCommunityOnboardingService onboarding,
        CancellationToken cancellationToken)
    {
        var identity = MiniAppEndpointSupport.Authenticate(request, authenticator);
        if (identity is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        try
        {
            var chat = await ResolveSelectedChatAsync(body.SelectionId, body.KnownTelegramChatId,
                identity.TelegramUserId, TelegramPeerSelectionPurpose.CreateClubChat, dbContext, selections, authorization,
                cancellationToken);
            var club = await communities.CreateClubAsync(new(
                string.IsNullOrWhiteSpace(body.Name) ? chat.Title ?? "Новый клуб" : body.Name.Trim(),
                chat.TelegramChatId, body.TimeZoneId, identity.TelegramUserId,
                RequireCreatorTelegramAdmin: !authorization.IsSuperAdmin(identity.TelegramUserId),
                ManagedMessageThreadId: body.ManagedMessageThreadId, ExistingTopicAssignment: body.ExistingTopicAssignment, UsesSharedCollection: body.UsesSharedCollection), cancellationToken);
            var delivery = await onboarding.SendAsync(chat.TelegramChatId, club.BotChat.ManagedMessageThreadId, club.BotChatKey, cancellationToken);
            return Results.Created($"/api/miniapp/admin/clubs/{club.Id}", new
            {
                club.Id,
                TelegramOnboardingSent = delivery.Sent,
                delivery.Warning
            });
        }
        catch (Exception exception) { return MiniAppEndpointSupport.FromException(exception); }
    }

    private static async Task<IResult> UpdateClubAsync(HttpRequest request, long clubId,
        UpdateCommunityRequest body, AppDbContext dbContext, TelegramMiniAppAuthenticator authenticator,
        IAdminAuthorizationService authorization, CancellationToken cancellationToken)
    {
        var clubKey = await dbContext.Clubs.AsNoTracking().Where(x => x.Id == clubId)
            .Select(x => x.BotChatKey).SingleOrDefaultAsync(cancellationToken);
        if (clubKey is null || await MiniAppEndpointSupport.AuthenticateCommunityAdminAsync(request, clubKey,
                authenticator, authorization, cancellationToken) is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        try
        {
            _ = CommunityOptions.RequireTimeZone(body.TimeZoneId);
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
            var current = await CommunityMutationLock.AcquireAsync(dbContext, clubKey, cancellationToken);
            if (current.DeletedAt is not null) throw new KeyNotFoundException("Клуб недоступен.");
            var club = await dbContext.Clubs.Include(x => x.BotChat).SingleOrDefaultAsync(x => x.Id == clubId,
                cancellationToken) ?? throw new KeyNotFoundException("Клуб не найден.");
            dbContext.Entry(club.BotChat).CurrentValues.SetValues(current);
            if (string.IsNullOrWhiteSpace(body.Name) || body.Name.Trim().Length > 160)
                throw new InvalidOperationException("Название клуба некорректно.");
            CommunityTimeZonePolicy.EnsureChangeAllowed(club.BotChat.TimeZoneId, body.TimeZoneId,
                await dbContext.GameGatherings.AnyAsync(x => x.CommunityKey == club.BotChatKey,
                    cancellationToken));
            club.Name = club.BotChat.Name = body.Name.Trim();
            club.BotChat.TimeZoneId = body.TimeZoneId;
            club.BotChat.IsActive = body.IsActive;
            if (body.UsesSharedCollection is { } usesSharedCollection) club.UsesSharedCollection = usesSharedCollection;
            club.UpdatedAt = club.BotChat.UpdatedAt = DateTimeOffset.UtcNow;
            RecruitmentDigestService.RefreshTimeZone(club.BotChat, current.TimeZoneId, club.UpdatedAt);
            if (current.TimeZoneId != body.TimeZoneId || current.IsActive != body.IsActive)
                await WishTimePublication.RefreshClubAsync(dbContext, clubKey, body.IsActive, club.UpdatedAt, cancellationToken);
            await dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return Results.NoContent();
        }
        catch (Exception exception) { return MiniAppEndpointSupport.FromException(exception); }
    }

    private static async Task<IResult> CreateCampAsync(HttpRequest request, CreateCampRequest body,
        AppDbContext dbContext, TelegramMiniAppAuthenticator authenticator, IAdminAuthorizationService authorization,
        TelegramPeerSelectionService selections, ManagedCommunityService communities,
        CancellationToken cancellationToken)
    {
        var identity = MiniAppEndpointSupport.Authenticate(request, authenticator);
        if (identity is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        try
        {
            if (body.SourceClubId is { } source && !await authorization.CanAdministerClubAsync(identity.TelegramUserId, source, cancellationToken))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            var timeZone = body.TimeZoneId?.Trim();
            if (string.IsNullOrWhiteSpace(timeZone) && body.SourceClubId is { } sourceClubId)
                timeZone = await dbContext.Clubs.Where(x => x.Id == sourceClubId)
                    .Select(x => x.BotChat.TimeZoneId).SingleAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(timeZone)) throw new InvalidOperationException("Выберите часовой пояс.");
            var configuration = CampConfigurationRules.Normalize(body.Configuration);
            var start = CommunityTime.ParseLocal(body.StartsAtLocal, timeZone);
            var end = CommunityTime.ParseLocal(body.EndsAtLocal, timeZone);
            CampOperatingWindow.Validate(start, end);
            var chat = await ResolveSelectedChatAsync(body.SelectionId, body.KnownTelegramChatId,
                identity.TelegramUserId, TelegramPeerSelectionPurpose.CreateCampChat, dbContext, selections, authorization,
                cancellationToken);
            var camp = await communities.CreateCampAsync(new(
                string.IsNullOrWhiteSpace(body.Name) ? chat.Title ?? "Новый кэмп" : body.Name.Trim(),
                chat.TelegramChatId, timeZone, identity.TelegramUserId, body.SourceClubId,
                start, end, RequireCreatorTelegramAdmin: !authorization.IsSuperAdmin(identity.TelegramUserId), Configuration: configuration,
                ManagedMessageThreadId: body.ManagedMessageThreadId, ExistingTopicAssignment: body.ExistingTopicAssignment), cancellationToken);
            return Results.Created($"/api/miniapp/admin/camps/{camp.Id}", new
            {
                camp.Id,
                Status = camp.Status.ToString(),
                TelegramOnboardingSent = false
            });
        }
        catch (Exception exception) { return MiniAppEndpointSupport.FromException(exception); }
    }

    private static async Task<SelectedTelegramChat> ResolveSelectedChatAsync(Guid? selectionId,
        long? knownTelegramChatId, long actorId, TelegramPeerSelectionPurpose purpose,
        AppDbContext dbContext, TelegramPeerSelectionService selections, IAdminAuthorizationService authorization,
        CancellationToken cancellationToken)
    {
        if (knownTelegramChatId is { } chatId)
        {
            if (selectionId is not null)
                throw new InvalidOperationException("Укажите один источник Telegram-группы.");
            if (!await authorization.CanConfigureChatAsync(actorId, chatId, cancellationToken))
                throw new UnauthorizedAccessException("Нет доступа к настройке этой Telegram-группы.");
            var known = await dbContext.KnownTelegramChats.AsNoTracking()
                .SingleOrDefaultAsync(x => x.TelegramChatId == chatId && x.IsBotPresent && x.BotRemovedAt == null, cancellationToken)
                ?? throw new InvalidOperationException("Бот больше не состоит в выбранной Telegram-группе.");
            return new SelectedTelegramChat(known.TelegramChatId, known.Title, known.Username);
        }
        if (!authorization.IsSuperAdmin(actorId)) throw new UnauthorizedAccessException("Выберите свою группу из списка.");
        if (selectionId is null) throw new InvalidOperationException("Выберите Telegram-группу.");
        var selected = await selections.ConsumeAsync(selectionId.Value, actorId, purpose,
            cancellationToken);
        return selected.Chat ?? throw new InvalidOperationException("Telegram не вернул группу.");
    }

    private static async Task<IResult> CopyClubCollectionAsync(HttpRequest request, long clubId,
        CopyClubCollectionRequest body, AppDbContext dbContext, TelegramMiniAppAuthenticator authenticator,
        IAdminAuthorizationService authorization, ClubCollectionService collections, TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var identity = MiniAppEndpointSupport.Authenticate(request, authenticator);
        var keys = await dbContext.Clubs.AsNoTracking()
            .Where(x => x.Id == clubId || x.Id == body.SourceClubId)
            .Select(x => new { x.Id, x.BotChatKey }).ToArrayAsync(cancellationToken);
        if (identity is null || keys.Length != (clubId == body.SourceClubId ? 1 : 2)
            || !await authorization.CanAdministerCommunityAsync(identity.TelegramUserId,
                keys.Single(x => x.Id == clubId).BotChatKey, cancellationToken)
            || !await authorization.CanAdministerCommunityAsync(identity.TelegramUserId,
                keys.Single(x => x.Id == body.SourceClubId).BotChatKey, cancellationToken)) return Results.StatusCode(StatusCodes.Status403Forbidden);
        try
        {
            await collections.CopyFromClubAsync(clubId, body.SourceClubId, body.ExpectedRevision,
                timeProvider.GetUtcNow(), cancellationToken);
            return Results.NoContent();
        }
        catch (Exception exception) { return MiniAppEndpointSupport.FromException(exception); }
    }

    private static async Task<IResult> CopyCampCollectionAsync(HttpRequest request, long campId,
        CopyCampCollectionRequest body, AppDbContext dbContext, TelegramMiniAppAuthenticator authenticator,
        IAdminAuthorizationService authorization, ManagedCommunityService communities,
        CancellationToken cancellationToken)
    {
        var identity = MiniAppEndpointSupport.Authenticate(request, authenticator);
        var campKey = await dbContext.Camps.AsNoTracking().Where(x => x.Id == campId)
            .Select(x => x.BotChatKey).SingleOrDefaultAsync(cancellationToken);
        var sourceKey = await dbContext.Clubs.AsNoTracking().Where(x => x.Id == body.SourceClubId)
            .Select(x => x.BotChatKey).SingleOrDefaultAsync(cancellationToken);
        if (identity is null || campKey is null || sourceKey is null
            || !await authorization.CanAdministerCommunityAsync(identity.TelegramUserId, campKey, cancellationToken)
            || !await authorization.CanAdministerCommunityAsync(identity.TelegramUserId, sourceKey,
                cancellationToken)) return Results.StatusCode(StatusCodes.Status403Forbidden);
        try
        {
            await communities.CopyCampBaseCollectionAsync(campId, body.SourceClubId, cancellationToken);
            return Results.NoContent();
        }
        catch (Exception exception) { return MiniAppEndpointSupport.FromException(exception); }
    }

    internal static async Task<IResult> ChangeCampStatusAsync(HttpRequest request, long campId,
        ChangeCampStatusRequest body, TelegramMiniAppAuthenticator authenticator,
        AppDbContext dbContext, IAdminAuthorizationService authorization, ManagedCommunityService communities,
        GatheringPublicationService publication,
        CancellationToken cancellationToken)
    {
        var campKey = await dbContext.Camps.AsNoTracking().Where(x => x.Id == campId)
            .Select(x => x.BotChatKey).SingleOrDefaultAsync(cancellationToken);
        if (campKey is null || await MiniAppEndpointSupport.AuthenticateCommunityAdminAsync(request, campKey,
                authenticator, authorization, cancellationToken) is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (!Enum.TryParse<CampStatus>(body.Status, true, out var status))
            return MiniAppEndpointSupport.Problem("validation", "Неизвестный статус кэмпа.");
        if (status is not (CampStatus.Active or CampStatus.Closed or CampStatus.Cancelled))
            return MiniAppEndpointSupport.Problem("validation",
                "Кэмп можно активировать, закрыть или отменить.");
        try
        {
            var result = await communities.SetCampStatusAsync(campId, status, cancellationToken);
            foreach (var gatheringId in result.CancelledGatheringIds)
            {
                await publication.PublishAsync(gatheringId, cancellationToken);
            }
            return Results.NoContent();
        }
        catch (Exception exception) { return MiniAppEndpointSupport.FromException(exception); }
    }

    private static async Task<IResult> UpdateCampAsync(HttpRequest request, long campId,
        UpdateCampRequest body, TelegramMiniAppAuthenticator authenticator,
        AppDbContext dbContext, IAdminAuthorizationService authorization, ManagedCommunityService communities,
        CancellationToken cancellationToken)
    {
        var campKey = await dbContext.Camps.AsNoTracking().Where(x => x.Id == campId)
            .Select(x => x.BotChatKey).SingleOrDefaultAsync(cancellationToken);
        if (campKey is null || await MiniAppEndpointSupport.AuthenticateCommunityAdminAsync(request, campKey,
                authenticator, authorization, cancellationToken) is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        try
        {
            await communities.UpdateCampAsync(campId,
                new(body.Name, body.TimeZoneId, CommunityTime.ParseLocal(body.StartsAtLocal, body.TimeZoneId), CommunityTime.ParseLocal(body.EndsAtLocal, body.TimeZoneId), body.Configuration), cancellationToken);
            return Results.NoContent();
        }
        catch (Exception exception) { return MiniAppEndpointSupport.FromException(exception); }
    }

    private static async Task<IResult> ExportAsync(HttpRequest request, string? community,
        TelegramMiniAppAuthenticator authenticator, IAdminAuthorizationService authorization,
        CsvExportService exports, CancellationToken cancellationToken)
    {
        var identity = MiniAppEndpointSupport.Authenticate(request, authenticator);
        if (identity is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (community is null && !authorization.IsSuperAdmin(identity.TelegramUserId)) return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (community is not null && !await authorization.CanAdministerCommunityAsync(identity.TelegramUserId,
                community, cancellationToken)) return Results.StatusCode(StatusCodes.Status403Forbidden);
        var files = await exports.CreateAllAsync(identity.TelegramUserId, community, cancellationToken);
        await using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, true))
        {
            foreach (var file in files)
            {
                using (file.Content)
                await using (var target = archive.CreateEntry(file.FileName).Open())
                    await file.Content.CopyToAsync(target, cancellationToken);
            }
        }
        return Results.File(output.ToArray(), "application/zip", "oyinq-statistics.zip");
    }

    private static Task<TelegramMiniAppIdentity?> AdminIdentityAsync(HttpRequest request,
        TelegramMiniAppAuthenticator authenticator, IAdminAuthorizationService authorization,
        CancellationToken cancellationToken) => MiniAppEndpointSupport.AuthenticateAdminPanelAsync(
            request, authenticator, authorization, cancellationToken);
}
