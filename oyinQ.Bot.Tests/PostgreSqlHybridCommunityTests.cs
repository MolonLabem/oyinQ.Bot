using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using oyinQ.Bot.Common.Options;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Admin;
using oyinQ.Bot.Features.Communities;
using oyinQ.Bot.Features.MiniApp;
using oyinQ.Bot.Integrations.Telegram;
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
    public async Task ForumAllowsOneBindingPerModeAndSerializesConcurrentCompanionSetup()
    {
        await using var database = await Database.CreateAsync();
        await using var db = database.Open();
        const long chat = -1002026;
        db.KnownTelegramChats.Add(new() { TelegramChatId = chat, IsForum = true, IsBotPresent = true });
        db.TelegramForumTopics.AddRange(new() { TelegramChatId = chat, MessageThreadId = 42 },
            new() { TelegramChatId = chat, MessageThreadId = 77, IsClosed = true });
        await db.SaveChangesAsync();
        var club = await new ManagedCommunityService(db, new HybridChatValidator(), Time)
            .CreateClubAsync(new("Клуб", chat, "UTC", 42, ManagedMessageThreadId: 42), default);
        var request = new CreateCampCommand("Кэмп", chat, "UTC", 42, null, Now.AddDays(1), Now.AddDays(3),
            ManagedMessageThreadId: 77, ExpectedCompanionCommunityKey: club.BotChatKey);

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
        await management.SetCampStatusAsync(campId, CampStatus.Active, default);
        const string botToken = "123:local-test";
        var verifier = new HybridAdministrator();
        var auth = new AdminAuthorizationService(db, verifier, Options.Create(new AdministrationOptions()), Time);
        Assert.Equal(2, (await auth.GetAdminPanelChatsAsync(42, default)).Count);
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
        var closed = await db.Camps.AsNoTracking().Include(x => x.BotChat).SingleAsync();
        Assert.Equal(CampStatus.Closed, closed.Status);
        Assert.False(closed.BotChat.IsActive);
        Assert.Equal(77, closed.BotChat.ManagedMessageThreadId);
        Assert.True(await db.Clubs.Select(x => x.BotChat.IsActive).SingleAsync());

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
        Assert.Null(await db.OyinQCommunities.Where(x => x.Key == closed.BotChatKey)
            .Select(x => x.PostingTopicInvalidatedAt).SingleAsync());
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
