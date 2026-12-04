using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using oyinQ.Bot.Common.Options;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Admin;
using oyinQ.Bot.Features.Communities;
using oyinQ.Bot.Features.MiniApp;
using oyinQ.Bot.Integrations.Telegram;
using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;

namespace oyinQ.Bot.Tests;

public sealed partial class PostgreSqlStabilizationTests
{
    [PostgreSqlFact]
    public async Task ConcurrentBotMembershipWebhooksKeepTheLatestStatusAcrossScopes()
    {
        await using var database = await Database.CreateAsync();
        await using var db = database.Open();
        const long chatId = -1002026;
        db.KnownTelegramChats.Add(new() { TelegramChatId = chatId, IsForum = true });
        await db.SaveChangesAsync();
        var club = await new ManagedCommunityService(db, new HybridChatValidator(), Time)
            .CreateClubAsync(new("Клуб", chatId, "UTC", 42), default);
        var bot = new User { Id = 123456, FirstName = "Bot", IsBot = true };
        var member = new ChatMemberMember { User = bot };
        var banned = new ChatMemberBanned { User = bot };

        async Task ObserveMembership(int id, ChatMember previous, ChatMember next)
        {
            await using var observer = database.Open();
            var handler = new TelegramUpdateHandler(observer, null!, null!, null!, null!, null!, null!, null!,
                null!, null!, null!, NullLogger<TelegramUpdateHandler>.Instance, null!, null!);
            await handler.HandleAsync(new Update
            {
                Id = id,
                MyChatMember = new ChatMemberUpdated
                {
                    Chat = new Chat { Id = chatId, Type = ChatType.Supergroup, IsForum = true },
                    From = new User { Id = 42, FirstName = "Администратор" },
                    Date = Now.UtcDateTime, OldChatMember = previous, NewChatMember = next
                }
            }, default);
        }

        await Task.WhenAll(ObserveMembership(101, member, banned), ObserveMembership(100, banned, member));
        var store = new CommunityStore(db);
        Assert.Empty(await store.ListActiveAsync(default));
        var known = await db.KnownTelegramChats.AsNoTracking().SingleAsync();
        Assert.Equal(Now, known.BotRemovedAt);
        Assert.Equal(101, known.BotMembershipUpdateId);

        await ObserveMembership(102, banned, member);
        Assert.NotNull(await store.FindByKeyAsync(club.BotChatKey, default));
    }

    [PostgreSqlFact]
    public async Task ForumSerializesCampCreationAndAllowsIndependentCampLifecycles()
    {
        await using var database = await Database.CreateAsync();
        await using var db = database.Open();
        const long chat = -1002026;
        db.KnownTelegramChats.Add(new() { TelegramChatId = chat, IsForum = true, IsBotPresent = true });
        db.TelegramForumTopics.AddRange(new() { TelegramChatId = chat, MessageThreadId = 42 },
            new() { TelegramChatId = chat, MessageThreadId = 77 },
            new() { TelegramChatId = chat, MessageThreadId = 78 },
            new() { TelegramChatId = chat, MessageThreadId = 79 });
        await db.SaveChangesAsync();
        var club = await new ManagedCommunityService(db, new HybridChatValidator(), Time)
            .CreateClubAsync(new("Клуб", chat, "UTC", 42, ManagedMessageThreadId: 42), default);
        var request = new CreateCampCommand("Кэмп", chat, "UTC", 42, null, Now.AddDays(1), Now.AddDays(3),
            ManagedMessageThreadId: 77);

        async Task<bool> CreateCamp()
        {
            await using var attempt = database.Open();
            try
            {
                await new ManagedCommunityService(attempt, new HybridChatValidator(), Time).CreateCampAsync(request, default);
                return true;
            }
            catch (InvalidOperationException) { return false; }
        }

        var results = await Task.WhenAll(CreateCamp(), CreateCamp());
        Assert.Single(results, accepted => accepted);
        var bindings = await db.OyinQCommunities.AsNoTracking().Where(x => x.TelegramChatId == chat)
            .OrderBy(x => x.Mode).ToArrayAsync();
        Assert.Equal(new[] { BotMode.Club, BotMode.Camp }, bindings.Select(x => x.Mode));
        Assert.Equal(new int?[] { 42, 77 }, bindings.Select(x => x.ManagedMessageThreadId));
        Assert.Equal(new[] { true, false }, bindings.Select(x => x.IsActive));
        Assert.Equal(2, await db.ChatAdminPermissions.CountAsync());

        var campId = await db.Camps.Select(x => x.Id).SingleAsync();
        var management = new ManagedCommunityService(db, new HybridChatValidator(), Time);
        var secondCamp = await management.CreateCampAsync(request with { Name = "Другой кэмп", ManagedMessageThreadId = 78 }, default);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            management.CreateClubAsync(new("Другой клуб", chat, "UTC", 42, ManagedMessageThreadId: 79), default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            management.CreateCampAsync(request with { CreatedByTelegramUserId = 43, ManagedMessageThreadId = 79 }, default));
        await management.SetCampStatusAsync(campId, CampStatus.Active, default);
        await management.SetCampStatusAsync(secondCamp.Id, CampStatus.Active, default);
        const string botToken = "123:local-test";
        var verifier = new HybridAdministrator();
        var auth = new AdminAuthorizationService(db, verifier, Options.Create(new AdministrationOptions()), Time);
        Assert.Equal(3, (await auth.GetAdminPanelChatsAsync(42, default)).Count);
        Assert.Equal(1, verifier.Verifications);
        var authenticator = new TelegramMiniAppAuthenticator(Options.Create(new BotOptions { Token = botToken }), Time);
        var requestContext = new DefaultHttpContext().Request;
        var authDate = Now.ToUnixTimeSeconds();
        const string user = """{"id":42,"first_name":"Участник"}""";
        var secret = HMACSHA256.HashData("WebAppData"u8, Encoding.UTF8.GetBytes(botToken));
        var hash = Convert.ToHexString(HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes($"auth_date={authDate}\nuser={user}")));
        requestContext.Headers["X-Telegram-Init-Data"] = $"auth_date={authDate}&user={Uri.EscapeDataString(user)}&hash={hash}";

        var response = await AdminEndpoints.ChangeCampStatusAsync(requestContext, campId, new("Closed"),
            authenticator, db, auth, management, null!, default);

        Assert.Equal(StatusCodes.Status204NoContent, Assert.IsAssignableFrom<IStatusCodeHttpResult>(response).StatusCode);
        var closed = await db.Camps.AsNoTracking().Include(x => x.BotChat).SingleAsync(x => x.Id == campId);
        Assert.Equal(CampStatus.Closed, closed.Status);
        Assert.False(closed.BotChat.IsActive);
        Assert.Equal(77, closed.BotChat.ManagedMessageThreadId);
        Assert.True(await db.Clubs.Select(x => x.BotChat.IsActive).SingleAsync());

        Assert.Equal(CampStatus.Active, await db.Camps.Where(x => x.Id == secondCamp.Id).Select(x => x.Status).SingleAsync());
        var independent = await management.CreateCampAsync(request with { Name = "Новый кэмп", ManagedMessageThreadId = 79 }, default);
        Assert.NotEqual(closed.BotChatKey, independent.BotChatKey);
        var administration = new PostingTopicService(db, auth, new HybridForumCapability(), Time);
        await Assert.ThrowsAsync<InvalidOperationException>(() => administration.ReleaseArchivedTopicAsync(42, secondCamp.BotChatKey, default));
        await administration.ReleaseArchivedTopicAsync(42, closed.BotChatKey, default);
        var reused = await management.CreateCampAsync(request with { Name = "Кэмп в освобождённой теме" }, default);
        Assert.NotEqual(closed.BotChatKey, reused.BotChatKey);
        Assert.Equal(77, reused.BotChat.ManagedMessageThreadId);
        Assert.Equal(77, closed.BotChat.ManagedMessageThreadId);
        Assert.Equal(CampStatus.Closed, await db.Camps.Where(x => x.Id == campId).Select(x => x.Status).SingleAsync());
        Assert.NotNull(await db.OyinQCommunities.Where(x => x.Key == closed.BotChatKey).Select(x => x.TopicReleasedAt).SingleAsync());

        async Task ObserveTopic(bool reopened)
        {
            await using var observer = database.Open();
            var topics = new PostingTopicService(observer, auth, new HybridForumCapability(), Time);
            await topics.ObserveAsync(new Message
            {
                Chat = new Chat { Id = chat, Type = ChatType.Supergroup, IsForum = true },
                MessageThreadId = 77,
                Id = reopened ? 102 : 101,
                ForumTopicClosed = reopened ? null : new ForumTopicClosed(),
                ForumTopicReopened = reopened ? new ForumTopicReopened() : null
            }, default);
        }

        await Task.WhenAll(ObserveTopic(true), ObserveTopic(false));
        var topic = await db.TelegramForumTopics.AsNoTracking().SingleAsync(x => x.MessageThreadId == 77);
        Assert.False(topic.IsClosed);
        Assert.Equal(102, topic.LastLifecycleMessageId);
        Assert.Null(await db.OyinQCommunities.Where(x => x.Key == reused.BotChatKey)
            .Select(x => x.PostingTopicInvalidatedAt).SingleAsync());
    }

    [PostgreSqlFact]
    public async Task AssigningAChatWideClubAndCreatingACampCommitTogether()
    {
        await using var database = await Database.CreateAsync();
        await using var db = database.Open();
        const long chat = -1002026;
        db.KnownTelegramChats.Add(new() { TelegramChatId = chat, IsForum = true, IsBotPresent = true });
        db.TelegramForumTopics.AddRange(new() { TelegramChatId = chat, MessageThreadId = 42 },
            new() { TelegramChatId = chat, MessageThreadId = 77 });
        await db.SaveChangesAsync();
        var management = new ManagedCommunityService(db, new HybridChatValidator(), Time);
        var club = await management.CreateClubAsync(new("Клуб", chat, "UTC", 42, UsesSharedCollection: false), default);
        club.BotChat.PostingMessageThreadId = 42;
        await db.SaveChangesAsync();
        var command = new CreateCampCommand("Кэмп", chat, "UTC", 42, null, Now.AddDays(1), Now.AddDays(3),
            ManagedMessageThreadId: 77, ExistingTopicAssignment: new(club.BotChatKey, 42, null, null));
        await Assert.ThrowsAsync<InvalidOperationException>(() => management.CreateCampAsync(command, default));
        Assert.Null((await db.OyinQCommunities.AsNoTracking().SingleAsync()).ManagedMessageThreadId);
        var camp = await management.CreateCampAsync(command with
        {
            ExistingTopicAssignment = new(club.BotChatKey, 42, 42, null)
        }, default);
        Assert.Equal(77, camp.BotChat.ManagedMessageThreadId);
        var saved = await db.Clubs.AsNoTracking().Include(x => x.BotChat).SingleAsync();
        Assert.False(saved.UsesSharedCollection);
        Assert.Equal(42, saved.BotChat.ManagedMessageThreadId);
        Assert.Null(saved.BotChat.PostingMessageThreadId);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            management.CopyCampBaseCollectionAsync(camp.Id, club.Id, default));
        var otherClub = await management.CreateClubAsync(new("Другой клуб", chat - 1, "UTC", 42), default);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new oyinQ.Bot.Features.Collections.ClubCollectionService(db)
                .CopyFromClubAsync(otherClub.Id, club.Id, otherClub.CollectionRevision, Now, default));
        Assert.Null(await db.Clubs.Where(x => x.Id == otherClub.Id).Select(x => x.SourceClubId).SingleAsync());
    }

    [PostgreSqlFact]
    public async Task UpgradePreservesChatWideCommunityAndOriginalPublicationAddress()
    {
        await using var database = await Database.CreateAsync();
        var actor = await SeedAsync(database);
        await using (var db = database.Open())
        {
            var community = (await new CommunityStore(db).ListActiveAsync(default)).Single();
            await Management(db, new Bgg()).CreateAsync(community,
                new(actor.TelegramUserId, null, "Игрок"), Command(), default);
            var gathering = await db.GameGatherings.SingleAsync();
            gathering.TelegramChatId = community.TelegramChatId;
            gathering.TelegramMessageId = 54321;
            await db.SaveChangesAsync();

            await db.GetService<IMigrator>().MigrateAsync("20261202090342_TrackGameSummaryGenerationVersion");
            await db.GetService<IMigrator>().MigrateAsync();
        }

        await using var upgraded = database.Open();
        var club = await upgraded.Clubs.Include(x => x.BotChat).SingleAsync();
        var saved = await upgraded.GameGatherings.SingleAsync();
        Assert.Equal(club.BotChatKey, saved.CommunityKey);
        Assert.Equal(club.BotChat.TelegramChatId, saved.TelegramChatId);
        Assert.Equal(54321, saved.TelegramMessageId);
        Assert.True(club.UsesSharedCollection);
        Assert.Null(club.BotChat.ManagedMessageThreadId);
        Assert.Null(club.BotChat.TopicReleasedAt);
    }

    [PostgreSqlFact]
    public async Task TopicCreationRegistersTelegramIdentityAndDoesNotRetryUnknownSend()
    {
        await using var database = await Database.CreateAsync();
        await using var db = database.Open();
        const long chat = -1002026;
        db.KnownTelegramChats.Add(new() { TelegramChatId = chat, IsForum = true, IsBotPresent = true });
        await db.SaveChangesAsync();
        var auth = new AdminAuthorizationService(db, new HybridAdministrator(), Options.Create(new AdministrationOptions()), Time);
        using var transport = new TopicCreationTransport();
        using var http = new HttpClient(transport);
        var service = new PostingTopicService(db, auth, new HybridForumCapability(), Time, new TelegramBotClient("123:local-test", http));

        Assert.Equal(85, (await service.CreateForumTopicAsync(42, chat, "Весна", default)).MessageThreadId);
        Assert.Equal(85, (await service.CreateForumTopicAsync(42, chat, "Весна", default)).MessageThreadId);
        Assert.Equal(1, transport.Calls);
        var topic = Assert.Single((await service.GetGroupAsync(42, chat, default)).KnownTopics);
        Assert.Equal("Весна", topic.Name);

        transport.Unknown = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateForumTopicAsync(42, chat, "Осень", default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateForumTopicAsync(42, chat, "Осень", default));
        Assert.Equal(2, transport.Calls);
        Assert.Single(await db.TelegramForumTopics.ToArrayAsync());
    }

    private sealed class TopicCreationTransport : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public bool Unknown { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Assert.EndsWith("/createForumTopic", request.RequestUri!.AbsolutePath);
            if (Unknown) throw new HttpRequestException("Simulated lost response");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {"ok":true,"result":{"message_thread_id":85,"name":"Весна","icon_color":7322096}}
                    """, Encoding.UTF8, "application/json")
            });
        }
    }

    private sealed class HybridChatValidator : IManagedChatValidator
    {
        public Task<ManagedChatValidation> ValidateAsync(long chatId, long actorId, bool requireAdministrator, CancellationToken ct) =>
            Task.FromResult(new ManagedChatValidation(true, "Форум", null, null));
    }

    private sealed class HybridAdministrator : ITelegramChatAdministratorVerifier
    {
        public int Verifications { get; private set; }
        public Task<bool> IsAdministratorAsync(long chatId, long userId, CancellationToken ct)
        {
            Verifications++;
            return Task.FromResult(chatId == -1002026 && userId == 42);
        }
        public Task<IReadOnlyList<EligibleGroupAdministrator>> GetAdministratorsAsync(long chatId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<EligibleGroupAdministrator>>([]);
    }

    private sealed class HybridForumCapability : ITelegramChatForumCapabilityResolver
    {
        public Task<bool?> GetIsForumAsync(long chatId, CancellationToken ct) => Task.FromResult<bool?>(true);
    }
}
