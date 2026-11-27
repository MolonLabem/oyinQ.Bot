using Microsoft.EntityFrameworkCore;
using oyinQ.Bot.Data;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Integrations.Telegram;
using Telegram.Bot;

namespace oyinQ.Bot.Features.MiniApp;

internal sealed record ProfileVisibilityRequest(bool? Visible);

internal static class SharedProfileEndpoints
{
    public static void MapSharedProfileEndpoints(this RouteGroupBuilder group)
    {
        group.MapGet("/profile/sharing", GetVisibilityAsync);
        group.MapPut("/profile/sharing", SaveVisibilityAsync);
        group.MapGet("/profile/sharing/link", GetLinkAsync);
        group.MapGet("/shared-profiles/{shareId:guid}", ReadSharedAsync);
    }

    private static IQueryable<Participant> Owner(HttpRequest request, TelegramMiniAppAuthenticator authenticator, AppDbContext db)
    {
        var actor = MiniAppEndpointSupport.Authenticate(request, authenticator)
            ?? throw new UnauthorizedAccessException("Откройте приложение через Telegram.");
        return db.Participants.Where(p => p.TelegramUserId == actor.TelegramUserId && p.DeletedAt == null);
    }

    private static async Task<IResult> GetVisibilityAsync(HttpRequest request, TelegramMiniAppAuthenticator authenticator,
        AppDbContext db, CancellationToken ct) =>
        Results.Ok(await Owner(request, authenticator, db).Select(p => new { Visible = p.IsProfileVisible }).SingleAsync(ct));

    private static async Task<IResult> SaveVisibilityAsync(HttpRequest request, ProfileVisibilityRequest body,
        TelegramMiniAppAuthenticator authenticator, AppDbContext db, CancellationToken ct)
    {
        if (body.Visible is not bool visible)
            return MiniAppEndpointSupport.Problem("validation", "Укажите видимость профиля.");
        var owner = await Owner(request, authenticator, db).SingleAsync(ct);
        owner.IsProfileVisible = visible;
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { Visible = visible });
    }

    private static async Task<IResult> GetLinkAsync(HttpRequest request, TelegramMiniAppAuthenticator authenticator,
        AppDbContext db, ITelegramBotClient bot, CancellationToken ct)
    {
        var shareId = await Owner(request, authenticator, db).Where(p => p.IsProfileVisible)
            .Select(p => (Guid?)p.ShareId).SingleOrDefaultAsync(ct);
        if (shareId is null) return Results.NotFound();
        try
        {
            var username = (await bot.GetMe(ct)).Username;
            if (!string.IsNullOrWhiteSpace(username))
                return Results.Ok(new { Url = TelegramBotDeepLinks.BuildMainMiniApp(username, MiniAppStartParameter.ForSharedProfile(shareId.Value)) });
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is Telegram.Bot.Exceptions.RequestException or HttpRequestException or OperationCanceledException)
        {
            // The bot identity is resolved at runtime and can be retried independently of saving visibility.
        }
        return MiniAppEndpointSupport.Problem("telegram_unavailable", "Не удалось получить ссылку. Попробуйте позже.", 503);
    }

    private static async Task<IResult> ReadSharedAsync(Guid shareId, AppDbContext db, CancellationToken ct)
    {
        var profile = await db.Participants.AsNoTracking()
            .Where(p => p.ShareId == shareId && p.IsProfileVisible && p.DeletedAt == null)
            .Select(p => new { Owner = p, Items = db.ParticipantCollectionItems.Where(i => i.ParticipantId == p.Id).ToList() })
            .SingleOrDefaultAsync(ct);
        if (profile is null) return Results.NotFound();
        var name = ParticipantPresentation.GetDisplayName(profile.Owner);
        if (string.IsNullOrWhiteSpace(profile.Owner.PreferredDisplayName)
            && (string.IsNullOrWhiteSpace(profile.Owner.DisplayName) || name == $"Telegram {profile.Owner.TelegramUserId}"))
            name = "Участник";
        return Results.Ok(new { DisplayName = name, Items = profile.Items.Select(i =>
            new { i.BggId, ItemType = i.ItemType.ToString(), Snapshot = i.ReadSnapshot() }).OrderBy(i => i.Snapshot.Name).ThenBy(i => i.BggId) });
    }
}
