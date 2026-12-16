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
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using oyinQ.Bot.Common.Options;
using oyinQ.Bot.Data;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Admin;
using oyinQ.Bot.Features.Catalog;
using oyinQ.Bot.Features.Collections;
using oyinQ.Bot.Features.Communities;
using oyinQ.Bot.Features.Gatherings;
using oyinQ.Bot.Features.MiniApp;
using oyinQ.Bot.Integrations.Telegram;

namespace oyinQ.Bot.Tests;

public sealed class CampConfigurationApiTests
{
    [Fact]
    public async Task ActualRegistrationRoutesCalculateSaveReadAndProtectPrivateAnswers()
    {
        var builder = WebApplication.CreateBuilder(); builder.Logging.ClearProviders(); builder.WebHost.UseUrls("http://127.0.0.1:0");
        var clock = new CampConfigurationTests.Clock(); var membership = new Membership(); var name = Guid.NewGuid().ToString();
        builder.Services.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(name).ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
        builder.Services.AddSingleton<TimeProvider>(clock); builder.Services.AddSingleton(Options.Create(new BotOptions { Token = "123:test" }));
        builder.Services.AddSingleton(Options.Create(new AdministrationOptions { SuperAdminTelegramUserIds = new HashSet<long> { 42 } }));
        builder.Services.AddSingleton<ITelegramChatAdministratorVerifier>(new Administrators());
        builder.Services.AddScoped<IAdminAuthorizationService, AdminAuthorizationService>();
        builder.Services.AddScoped<TelegramMiniAppAuthenticator>(); builder.Services.AddScoped<ParticipantIdentityService>();
        builder.Services.AddScoped<ICommunityStore, CommunityStore>(); builder.Services.AddScoped<CommunityContextResolver>();
        builder.Services.AddSingleton<ICommunityMembershipVerifier>(membership); builder.Services.AddScoped<CampRegistrationService>();
        builder.Services.AddScoped<GatheringPresentationService>(); builder.Services.AddScoped<GameProviderService>();
        builder.Services.AddScoped<RecruitmentAnnouncementService>();
        builder.Services.AddScoped<RecruitmentDigestService>();
        builder.Services.AddSingleton(new PrivateChatCapability(null!, NullLogger<PrivateChatCapability>.Instance));
        builder.Services.AddScoped<GameSummaryService>(); builder.Services.AddScoped<GameCatalogService>(); builder.Services.AddScoped<EffectiveCampCatalogService>();
        builder.Services.AddScoped<CampParticipationPolicy>(); builder.Services.AddScoped<CampContributionSelectionService>();
        builder.Services.AddScoped(provider => new GatheringPublicationService(provider.GetRequiredService<AppDbContext>(),
            provider.GetRequiredService<ICommunityStore>(), null!, clock, NullLogger<GatheringPublicationService>.Instance));
        await using var app = builder.Build(); var routes = app.MapGroup("/api/miniapp"); routes.AddEndpointFilter<MiniAppIdentityFilter>(); routes.MapCampRegistrationEndpoints(); routes.MapGroup("/admin").MapCampPricingPreviewEndpoints();
        routes.MapGatheringReadEndpoints(); routes.MapGameSummaryEndpoints();
        routes.MapAdminRecruitmentEndpoints();
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Camps.Add(new() { Name = "Хэллоуин", BotChat = new() { Key = "camp", Name = "Хэллоуин", Mode = BotMode.Camp, TelegramChatId = -1001234, TimeZoneId = "Asia/Qyzylorda", IsActive = true },
                StartsAtUtc = DateTimeOffset.Parse("2026-10-31T07:00:00Z"), EndsAtUtc = DateTimeOffset.Parse("2026-11-01T18:00:00Z"), Status = CampStatus.Active,
                ConfigurationJson = CampConfigurationRules.Serialize(CampConfigurationTests.Configuration()) }); await db.SaveChangesAsync();
        }
        await app.StartAsync();
        try
        {
            using var client = new HttpClient { BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()) };
            const string path = "/api/miniapp/camp/registration";
            var choices = new { communityKey = "camp", selectedDates = new[] { "2026-10-31", "2026-11-01" }, answers = CampConfigurationTests.Answers(), city = "Алматы", needsAccommodation = true, displayName = "Игрок", total = 1 };
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(path + "/quote", choices)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(path + "/unregister", new { communityKey = "camp" })).StatusCode);
            void Login(long actor) { client.DefaultRequestHeaders.Remove("X-Telegram-Init-Data"); client.DefaultRequestHeaders.Add("X-Telegram-Init-Data", Signed(actor, clock)); }
            const string gameSource = "/api/miniapp/admin/game-summaries/42/source";
            var source = new { title = "", description = "Источник для теста." };
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.PutAsJsonAsync(gameSource, source)).StatusCode);
            Login(43);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync(gameSource, source)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync(gameSource.Replace("/source", "/regenerate"), null)).StatusCode);
            Login(42);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(gameSource, source)).StatusCode);
            const string adminPreview = "/api/miniapp/admin/camps/pricing-preview";
            var pricingExample = new { configuration = CampConfigurationTests.Configuration(), days = 2, needsAccommodation = false,
                answers = CampConfigurationTests.Answers(), timeZoneId = "Asia/Qyzylorda", registrationDate = "2026-10-27", total = 1 };
            var exampleResponse = await client.PostAsJsonAsync(adminPreview, pricingExample);
            Assert.Equal(HttpStatusCode.OK, exampleResponse.StatusCode);
            Assert.Equal("no-store", exampleResponse.Headers.CacheControl!.ToString());
            var example = await exampleResponse.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(11000, example.GetProperty("quote").GetProperty("total").GetDecimal());
            Assert.Equal(3, example.GetProperty("quote").GetProperty("lines").GetArrayLength());
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(adminPreview,
                new { configuration = CampConfigurationTests.Configuration(), days = 0, needsAccommodation = false, timeZoneId = "UTC" })).StatusCode);
            await using (var scope = app.Services.CreateAsyncScope())
                Assert.Empty(await scope.ServiceProvider.GetRequiredService<AppDbContext>().CampRegistrations.ToArrayAsync());
            var preview = await (await client.PostAsJsonAsync(path + "/quote", choices)).Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(11000, preview.GetProperty("quote").GetProperty("total").GetDecimal());
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(path, new { communityKey = "camp", selectedDates = new[] { "2026-10-31" }, city = "Алматы", needsAccommodation = false })).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync(path, choices)).StatusCode);
            var saved = await client.GetFromJsonAsync<JsonElement>(path + "?community=camp");
            var reg = saved.GetProperty("registration"); Assert.True(reg.GetProperty("registered").GetBoolean());
            Assert.True(saved.GetProperty("canCreateGathering").GetBoolean());
            Assert.Equal(11000, reg.GetProperty("data").GetProperty("quote").GetProperty("total").GetDecimal());
            Assert.Equal("evening", reg.GetProperty("data").GetProperty("answers").GetProperty("arrival").GetString());
            Assert.Equal("Дом", saved.GetProperty("configuration").GetProperty("locationName").GetString());
            var beforeCamp = clock.Now;
            clock.Now = DateTimeOffset.Parse("2026-11-01T18:00:00Z");
            Login(42);
            var ended = await client.GetFromJsonAsync<JsonElement>(path + "?community=camp");
            Assert.True(ended.GetProperty("registration").GetProperty("registered").GetBoolean());
            Assert.False(ended.GetProperty("canCreateGathering").GetBoolean());
            var rejectedEdit = await client.PutAsJsonAsync(path, choices);
            Assert.Equal(HttpStatusCode.BadRequest, rejectedEdit.StatusCode);
            Assert.Equal((await rejectedEdit.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString(),
                ended.GetProperty("registrationUnavailableReason").GetString());
            clock.Now = beforeCamp;
            Login(43);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(adminPreview, pricingExample)).StatusCode);
            var other = await client.GetFromJsonAsync<JsonElement>(path + "?community=camp&participantId=42");
            Assert.Equal(JsonValueKind.Null, other.GetProperty("registration").ValueKind);
            Assert.False(other.GetProperty("canCreateGathering").GetBoolean());
            membership.Allowed = false;
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(path + "?community=camp")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(path + "/quote", choices)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync(path, choices)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(path + "/unregister", new { communityKey = "camp" })).StatusCode);
            membership.Allowed = true;
            Guid ownId, otherId; long otherParticipantId;
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var camp = await db.Camps.SingleAsync();
                var actor = await db.Participants.SingleAsync(x => x.TelegramUserId == 42);
                var otherParticipant = await db.Participants.SingleAsync(x => x.TelegramUserId == 43);
                otherParticipantId = otherParticipant.Id;
                db.CampRegistrations.Add(new() { CampId = camp.Id, ParticipantId = otherParticipantId, City = "Астана", NeedsAccommodation = false,
                    SelectedDays = [new() { Date = new(2026, 10, 31) }] });
                GameGathering Gathering(long owner) => new() { PublicId = Guid.NewGuid(), CommunityKey = "camp", OrganizerParticipantId = owner,
                    StartsAtUtc = DateTimeOffset.Parse("2026-10-31T13:00:00Z"), MinimumPlayers = 1, DesiredPlayers = 2, MaximumPlayers = 4, Status = GatheringStatus.Recruiting,
                    GameSnapshotJson = GatheringGameSnapshotSerializer.Serialize(new(GatheringGameSnapshot.CurrentVersion, 42, "Игра", null, null, 1, 4, null, [], "test", [])) };
                var own = Gathering(actor.Id); var otherGathering = Gathering(otherParticipantId);
                own.Participants.Add(new() { ParticipantId = otherParticipantId, Status = GatheringParticipationStatus.Confirmed, JoinedAt = clock.GetUtcNow() });
                db.GameGatherings.AddRange(own, otherGathering); await db.SaveChangesAsync(); ownId = own.PublicId; otherId = otherGathering.PublicId;
            }
            Login(42);
            Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync(path + "/unregister", new { communityKey = "camp", participantId = otherParticipantId })).StatusCode);
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var own = await db.GameGatherings.SingleAsync(x => x.PublicId == ownId);
                Assert.Equal(GatheringStatus.Cancelled, own.Status); Assert.Equal(GatheringPublicationStatus.NotRequired, own.PublicationStatus);
                Assert.Equal(GatheringStatus.Recruiting, (await db.GameGatherings.SingleAsync(x => x.PublicId == otherId)).Status);
                Assert.Equal(otherParticipantId, (await db.CampRegistrations.SingleAsync()).ParticipantId);
                Assert.Contains(await db.Notifications.ToArrayAsync(), x => x.Kind == NotificationKind.GatheringCancelled && x.ParticipantId == otherParticipantId);
            }
            const string adminHistory = "/api/miniapp/admin/gatherings?community=camp&scope=cancelled";
            membership.Allowed = false;
            var history = await client.GetFromJsonAsync<JsonElement>(adminHistory);
            Assert.Equal(ownId, Assert.Single(history.GetProperty("items").EnumerateArray()).GetProperty("card").GetProperty("publicId").GetGuid());
            var adminDetail = $"/api/miniapp/gatherings/{ownId}?community=camp&forAdministration=true";
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(adminDetail)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/miniapp/gatherings?community=camp")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(adminHistory.Replace("community=camp", "community=unmanaged"))).StatusCode);
            const string announcements = "/api/miniapp/admin/communities/camp/recruitment/announcements";
            var settings = new RecruitmentAnnouncementSettings(false, 6, null);
            Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(announcements, settings)).StatusCode);
            Assert.Equal(settings, (await client.GetFromJsonAsync<RecruitmentAnnouncementOverview>(announcements))!.Settings);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(announcements.Replace("/camp/", "/unmanaged/"))).StatusCode);
            const string digest = "/api/miniapp/admin/communities/camp/recruitment";
            var weekly = new WeeklyDigestSettings(true, DayOfWeek.Friday, 18 * 60);
            Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(digest + "/schedule", weekly)).StatusCode);
            var savedDigest = await client.GetFromJsonAsync<JsonElement>(digest);
            Assert.True(savedDigest.GetProperty("schedule").GetProperty("enabled").GetBoolean());
            Assert.Equal(1080, savedDigest.GetProperty("schedule").GetProperty("minute").GetInt32());
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync(digest.Replace("/camp/", "/unmanaged/") + "/schedule", weekly)).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(digest + "/schedule", weekly with { Minute = 1440 })).StatusCode);
            Login(43);
            membership.Allowed = true;
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(adminHistory)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(adminDetail)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(announcements)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync(announcements, settings with { Enabled = true })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"{announcements}/{otherId}", null)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"{announcements}/{otherId}/retry", null)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync(digest + "/schedule", weekly with { Enabled = false })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(digest)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync(digest, new { hours = 1 })).StatusCode);
        }
        finally { await app.StopAsync(); }
    }
    internal static string Signed(long actor, TimeProvider clock)
    {
        var values = new SortedDictionary<string, string>(StringComparer.Ordinal) { ["auth_date"] = clock.GetUtcNow().ToUnixTimeSeconds().ToString(), ["user"] = JsonSerializer.Serialize(new { id = actor, first_name = "Игрок" }) };
        var secret = HMACSHA256.HashData(Encoding.UTF8.GetBytes("WebAppData"), Encoding.UTF8.GetBytes("123:test"));
        var hash = HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes(string.Join('\n', values.Select(x => $"{x.Key}={x.Value}"))));
        return string.Join('&', values.Select(x => $"{x.Key}={Uri.EscapeDataString(x.Value)}")) + "&hash=" + Convert.ToHexString(hash);
    }
    private sealed class Administrators : ITelegramChatAdministratorVerifier
    {
        public Task<bool> IsAdministratorAsync(long chatId, long userId, CancellationToken ct) => Task.FromResult(false);
        public Task<IReadOnlyList<EligibleGroupAdministrator>> GetAdministratorsAsync(long chatId, CancellationToken ct) => Task.FromResult<IReadOnlyList<EligibleGroupAdministrator>>([]);
    }
    private sealed class Membership : ICommunityMembershipVerifier
    {
        public bool Allowed { get; set; } = true;
        public Task<bool> IsMemberAsync(long chatId, long userId, CancellationToken ct) => Task.FromResult(Allowed);
    }
}
