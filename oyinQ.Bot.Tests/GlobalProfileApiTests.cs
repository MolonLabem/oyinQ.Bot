using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using oyinQ.Bot.Common.Options;
using oyinQ.Bot.Data;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Admin;
using oyinQ.Bot.Features.Collections;
using oyinQ.Bot.Features.Communities;
using oyinQ.Bot.Features.Gatherings;
using oyinQ.Bot.Features.MiniApp;
using oyinQ.Bot.Features.Notifications;
using oyinQ.Bot.Integrations.BoardGameGeek;
using oyinQ.Bot.Integrations.Telegram;
using Telegram.Bot;

namespace oyinQ.Bot.Tests;

public sealed class GlobalProfileApiTests
{
    [Fact]
    public async Task AuthenticatedUserWithoutCommunitiesUsesGlobalProfileButCannotReadScopedSchedule()
    {
        var builder = WebApplication.CreateBuilder(); builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var name = Guid.NewGuid().ToString();
        builder.Services.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(name)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
        builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);
        builder.Services.AddSingleton(Options.Create(new BotOptions { Token = "123:test" }));
        builder.Services.AddSingleton(Options.Create(new BggOptions()));
        builder.Services.AddScoped<TelegramMiniAppAuthenticator>(); builder.Services.AddScoped<ParticipantIdentityService>();
        builder.Services.AddScoped<ProfileDeletionService>(); builder.Services.AddScoped<NotificationService>(); builder.Services.AddScoped<GatheringNotificationService>();
        builder.Services.AddScoped<MiniAppLinkBuilder>(); builder.Services.AddScoped<PrivateChatCapability>(); builder.Services.AddScoped<ParticipantCollectionService>();
        builder.Services.AddScoped<ICommunityStore, CommunityStore>(); builder.Services.AddScoped<CommunityContextResolver>();
        builder.Services.AddSingleton<IAdminAuthorizationService, NoAdministration>();
        builder.Services.AddSingleton<ICommunityMembershipVerifier, NoMembership>();
        builder.Services.AddScoped<GatheringPresentationService>(); builder.Services.AddScoped<CampBggImportCoordinator>();
        builder.Services.AddScoped<CampContributionSelectionService>(); builder.Services.AddScoped<CampParticipationPolicy>();
        builder.Services.AddScoped<GatheringPlayService>(); builder.Services.AddScoped<ExternalPlayReferenceService>();
        builder.Services.AddScoped<GatheringPublicationService>();
        builder.Services.AddSingleton<IBoardGameGeekClient>(new NoBgg());
        using var botHttp = new HttpClient(new BotHandler());
        builder.Services.AddSingleton<ITelegramBotClient>(new TelegramBotClient("123456:abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNO", botHttp));
        await using var app = builder.Build();
        var routes = app.MapGroup("/api/miniapp"); routes.AddEndpointFilter<MiniAppIdentityFilter>();
        routes.MapProfileEndpoints(); routes.MapProfileCollectionEndpoints(); routes.MapNotificationEndpoints(); routes.MapPlayEndpoints();
        await app.StartAsync();
        try
        {
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            using var client = new HttpClient { BaseAddress = new Uri(address) };
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/miniapp/profile")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/miniapp/profile/changelog")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/miniapp/profile/collection/imports/source")).StatusCode);
            client.DefaultRequestHeaders.Add("X-Telegram-Init-Data", SignedData());
            var changelog = await client.GetFromJsonAsync<JsonElement>("/api/miniapp/profile/changelog");
            Assert.Contains("# Изменения OiynQ", changelog.GetProperty("markdown").GetString());
            Assert.Contains("## 2026-09-04", changelog.GetProperty("markdown").GetString());
            var profile = await client.GetFromJsonAsync<JsonElement>("/api/miniapp/profile");
            Assert.Equal(JsonValueKind.Null, (await client.GetFromJsonAsync<JsonElement>("/api/miniapp/profile/collection/imports/source")).GetProperty("source").ValueKind);
            Assert.True(profile.GetProperty("botStartRequired").GetBoolean());
            Assert.Contains("ActualBot?start=menu", profile.GetProperty("startUrl").GetString());
            Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync("/api/miniapp/profile", new { displayName = "Моё имя" })).StatusCode);
            Assert.Equal("Моё имя", (await client.GetFromJsonAsync<JsonElement>("/api/miniapp/profile")).GetProperty("preferredDisplayName").GetString());
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var me = await db.Participants.SingleAsync();
                await new ParticipantCollectionService(db).UpsertAsync(me.Id,
                    [new(42, CollectionItemType.BaseGame, null, new(1, "Моя игра", null, null, 1, 4, null))], CollectionItemSource.Manual, DateTimeOffset.UtcNow, default);
                var other = await new ParticipantIdentityService(db, TimeProvider.System).GetOrCreateAsync(99, null, "Другой", null, default);
                db.CampBggImports.AddRange(
                    new() { ParticipantId = me.Id, BggUsername = "my-bgg-account", Status = CampBggImportStatus.Confirmed, UpdatedAt = DateTimeOffset.UtcNow.AddDays(-1) },
                    new() { ParticipantId = other.Id, BggUsername = "private-other-account", Status = CampBggImportStatus.Confirmed, UpdatedAt = DateTimeOffset.UtcNow });
                await new ParticipantCollectionService(db).UpsertAsync(other.Id,
                    [new(43, CollectionItemType.BaseGame, null, new(1, "Чужая игра", null, null, 1, 4, null))], CollectionItemSource.Manual, DateTimeOffset.UtcNow, default);
                db.OyinQCommunities.Add(new() { Key = "private", Mode = BotMode.Club, Name = "Закрытый клуб", TimeZoneId = "UTC", IsActive = true });
                db.GameGatherings.Add(GatheringRules.Create("private", new(GatheringGameSnapshot.CurrentVersion, 42, "Скрытый сбор", null, null, 1, 4, null, [], "bgg", []),
                    me.Id, DateTimeOffset.UtcNow.AddDays(1), 1, 2, 4, null, false, DateTimeOffset.UtcNow));
                await db.SaveChangesAsync();
            }
            var collection = await client.GetFromJsonAsync<JsonElement>("/api/miniapp/profile/collection/");
            using var viewer = new HttpClient { BaseAddress = client.BaseAddress };
            var sharing = "/api/miniapp/profile/sharing";
            Assert.True((await client.GetFromJsonAsync<JsonElement>(sharing)).GetProperty("visible").GetBoolean());
            var link = (await client.GetFromJsonAsync<JsonElement>(sharing + "/link")).GetProperty("url").GetString()!;
            const string prefix = "https://t.me/ActualBot?startapp=shared-profile-";
            Assert.StartsWith(prefix, link);
            var sharedPath = "/api/miniapp/shared-profiles/" + Guid.Parse(link[prefix.Length..]);
            Assert.Equal(HttpStatusCode.Unauthorized, (await viewer.GetAsync(sharedPath)).StatusCode);
            viewer.DefaultRequestHeaders.Add("X-Telegram-Init-Data", SignedData(99));
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var owner = await db.Participants.SingleAsync(p => p.TelegramUserId == 42);
                Assert.NotEqual(owner.PublicId, owner.ShareId);
                Assert.DoesNotContain(owner.ShareId.ToString(), JsonSerializer.Serialize(owner));
                Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync("/api/miniapp/shared-profiles/" + owner.PublicId)).StatusCode);
            }
            var shared = await viewer.GetFromJsonAsync<JsonElement>(sharedPath);
            Assert.Equal(["displayName", "items"], shared.EnumerateObject().Select(x => x.Name));
            Assert.Equal("Моё имя", shared.GetProperty("displayName").GetString());
            var item = Assert.Single(shared.GetProperty("items").EnumerateArray());
            Assert.Equal(["bggId", "itemType", "snapshot"], item.EnumerateObject().Select(x => x.Name));
            Assert.Equal(42, item.GetProperty("bggId").GetInt64());
            Assert.Equal("BaseGame", item.GetProperty("itemType").GetString());
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var owner = await db.Participants.SingleAsync(p => p.TelegramUserId == 42);
                await new ParticipantCollectionService(db).UpsertAsync(owner.Id,
                    [new(44, CollectionItemType.Expansion, 42, new(1, "Дополнение", null, null, 1, 4, null))],
                    CollectionItemSource.Manual, DateTimeOffset.UtcNow, default);
            }
            var refreshed = await viewer.GetFromJsonAsync<JsonElement>(sharedPath);
            var expansion = Assert.Single(refreshed.GetProperty("items").EnumerateArray(), x => x.GetProperty("itemType").GetString() == "Expansion");
            Assert.Equal(42, Assert.Single(expansion.GetProperty("snapshot").GetProperty("parentBggIds").EnumerateArray()).GetInt64());
            Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/api/miniapp/profile/collection/Expansion/44")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await viewer.PutAsJsonAsync(sharing + "?publicId=" + link[prefix.Length..], new { visible = false })).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync(sharedPath)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(sharing, new { visible = false })).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync(sharedPath)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(sharing + "/link")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(sharing, new { visible = true })).StatusCode);
            Assert.Equal(link, (await client.GetFromJsonAsync<JsonElement>(sharing + "/link")).GetProperty("url").GetString());
            var sourceResponse = await client.GetAsync("/api/miniapp/profile/collection/imports/source?participantId=2&community=private");
            Assert.True(sourceResponse.Headers.CacheControl?.NoStore);
            var source = await sourceResponse.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("my-bgg-account", source.GetProperty("source").GetProperty("bggUsername").GetString());
            Assert.Equal(42, Assert.Single(collection.EnumerateArray()).GetProperty("bggId").GetInt64());
            Assert.Empty((await client.GetFromJsonAsync<JsonElement>("/api/miniapp/profile/gatherings")).EnumerateArray());
            Assert.DoesNotContain("BEGIN:VEVENT", await client.GetStringAsync("/api/miniapp/profile/gatherings.ics"));
            Assert.Empty((await client.GetFromJsonAsync<JsonElement>("/api/miniapp/profile/plays")).GetProperty("items").EnumerateArray());
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/miniapp/profile/notifications")).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/api/miniapp/profile/collection/BaseGame/42")).StatusCode);
            Assert.Empty((await viewer.GetFromJsonAsync<JsonElement>(sharedPath)).GetProperty("items").EnumerateArray());
            async Task<HttpResponseMessage> DeleteProfile(bool confirmed) => await client.SendAsync(new HttpRequestMessage(HttpMethod.Delete,
                "/api/miniapp/profile?participantId=2") { Content = JsonContent.Create(new { confirmed, telegramUserId = 99 }) });
            client.DefaultRequestHeaders.Remove("X-Telegram-Init-Data");
            Assert.Equal(HttpStatusCode.Unauthorized, (await DeleteProfile(true)).StatusCode);
            client.DefaultRequestHeaders.Add("X-Telegram-Init-Data", SignedData());
            Assert.Equal(HttpStatusCode.BadRequest, (await DeleteProfile(false)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/miniapp/profile")).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await DeleteProfile(true)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync(sharedPath)).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await DeleteProfile(true)).StatusCode);
            foreach (var path in new[] { "/profile", "/profile/gatherings", "/profile/collection/", "/profile/notifications" })
            {
                var gone = await client.GetAsync("/api/miniapp" + path);
                Assert.Equal(HttpStatusCode.Gone, gone.StatusCode);
                Assert.Equal("profile_deleted", (await gone.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
            }
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                Assert.False(await db.Participants.AnyAsync(x => x.TelegramUserId == 42));
                Assert.Equal("Другой", (await db.Participants.SingleAsync(x => x.TelegramUserId == 99)).DisplayName);
                Assert.Equal(43, (await db.ParticipantCollectionItems.SingleAsync()).BggId);
            }
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/miniapp/profile/recreate", new { confirmed = false })).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("/api/miniapp/profile/recreate", new { confirmed = true })).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/miniapp/profile")).StatusCode);
            Assert.Empty((await client.GetFromJsonAsync<JsonElement>("/api/miniapp/profile/collection/")).EnumerateArray());
        }
        finally { await app.StopAsync(); }
    }
    private static string SignedData(long id = 42)
    {
        var values = new SortedDictionary<string, string>(StringComparer.Ordinal)
        { ["auth_date"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(), ["user"] = JsonSerializer.Serialize(new { id, first_name = id == 42 ? "Игрок" : "Другой" }) };
        var secret = HMACSHA256.HashData(Encoding.UTF8.GetBytes("WebAppData"), Encoding.UTF8.GetBytes("123:test"));
        var hash = HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes(string.Join('\n', values.Select(x => $"{x.Key}={x.Value}"))));
        return string.Join('&', values.Select(x => $"{x.Key}={Uri.EscapeDataString(x.Value)}")) + "&hash=" + Convert.ToHexStringLower(hash);
    }
    private sealed class NoMembership : ICommunityMembershipVerifier
    { public Task<bool> IsMemberAsync(long chat, long user, CancellationToken ct) => Task.FromResult(false); }
    private sealed class NoAdministration : IAdminAuthorizationService
    {
        public bool IsSuperAdmin(long telegramUserId) => false;
        public Task<bool> CanInitializeChatAsync(long userId, long chatId, CancellationToken ct) => Task.FromResult(false);
        public Task<bool> CanOpenAdminPanelAsync(long telegramUserId, CancellationToken ct) => Task.FromResult(false);
        public Task<bool> CanAdministerCommunityAsync(long telegramUserId, string communityKey, CancellationToken ct) => Task.FromResult(false);
        public Task<bool> CanAdministerClubAsync(long telegramUserId, long clubId, CancellationToken ct) => Task.FromResult(false);
        public Task<bool> CanAdministerCampAsync(long telegramUserId, long campId, CancellationToken ct) => Task.FromResult(false);
        public Task<bool> CanManageAdminsAsync(long telegramUserId, string communityKey, CancellationToken ct) => Task.FromResult(false);
        public Task<IReadOnlyList<AdminChatAccess>> GetAdminPanelChatsAsync(long telegramUserId, CancellationToken ct) => Task.FromResult<IReadOnlyList<AdminChatAccess>>([]);
        public Task<IReadOnlyList<GroupAdministratorRecord>> ListGroupAdminsAsync(long actorTelegramUserId, string communityKey, CancellationToken ct) => Task.FromResult<IReadOnlyList<GroupAdministratorRecord>>([]);
        public Task<IReadOnlyList<EligibleGroupAdministrator>> ListEligibleGroupAdminsAsync(long actorTelegramUserId, string communityKey, CancellationToken ct) => Task.FromResult<IReadOnlyList<EligibleGroupAdministrator>>([]);
        public Task GrantEligibleGroupAdminAsync(long actorTelegramUserId, string communityKey, long targetTelegramUserId, CancellationToken ct) => throw new NotSupportedException();
        public Task GrantGroupAdminAsync(long actorTelegramUserId, string communityKey, long targetTelegramUserId, string? displayName, string? telegramUsername, CancellationToken ct) => throw new NotSupportedException();
        public Task RevokeGroupAdminAsync(long actorTelegramUserId, string communityKey, long targetTelegramUserId, CancellationToken ct) => throw new NotSupportedException();
    }
    private sealed class BotHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        { Content = new StringContent("""{"ok":true,"result":{"id":123456,"is_bot":true,"first_name":"OyinQ","username":"ActualBot"}}""", Encoding.UTF8, "application/json") });
    }
    private sealed class NoBgg : IBoardGameGeekClient
    {
        public Task<BggGameDetails?> GetGameDetailsAsync(long id, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<BggBaseGameSearchResult>> SearchAsync(string q, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<oyinQ.Bot.Integrations.ExternalGame>> GetOwnedBaseGamesAsync(string u, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<BggOwnedExpansion>> GetOwnedExpansionsAsync(string u, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<BggCollectionItem>> GetItemsByIdsAsync(IReadOnlyCollection<long> ids, CancellationToken ct) => throw new NotSupportedException();
    }
}
