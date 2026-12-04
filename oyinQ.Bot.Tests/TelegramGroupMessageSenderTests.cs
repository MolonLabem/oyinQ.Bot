using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using oyinQ.Bot.Common.Options;
using oyinQ.Bot.Data;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Integrations.Telegram;
using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;

namespace oyinQ.Bot.Tests;

public sealed class TelegramGroupMessageSenderTests
{
    [Fact]
    public async Task GatheringStyleMessage_UsesConfiguredThreadId()
    {
        await using var fixture = new Fixture(configuredThreadId: 42);

        await fixture.Sender.SendMessageAsync("club", "Сбор", ParseMode.Html, null, default);

        var body = Assert.Single(fixture.Handler.Bodies);
        Assert.Contains("\"chat_id\":-1001", body);
        Assert.Contains("\"message_thread_id\":42", body);
    }

    [Fact]
    public async Task GroupWithoutConfiguredThread_PostsAsBefore()
    {
        await using var fixture = new Fixture();

        await fixture.Sender.SendMessageAsync("club", "Сбор", ParseMode.Html, null, default);

        Assert.DoesNotContain("message_thread_id", Assert.Single(fixture.Handler.Bodies));
    }

    [Fact]
    public async Task RecruitmentTopicFallbackKeepsGatheringDestinationAndUsesRealGeneralChat()
    {
        await using var fixture = new Fixture(configuredThreadId: 42, failFirstAsMissingThread: true);
        var community = await fixture.Db.OyinQCommunities.SingleAsync();
        community.RecruitmentTopicOverride = 71;
        await fixture.Db.SaveChangesAsync();
        var keyboard = new Telegram.Bot.Types.ReplyMarkups.InlineKeyboardMarkup(
            Telegram.Bot.Types.ReplyMarkups.InlineKeyboardButton.WithUrl("Играть", "https://example.test/app"));
        var send = await fixture.Sender.PrepareRecruitmentAsync("club", "Поиск игроков", keyboard, 71, default);
        await send(default);
        Assert.Equal(2, fixture.Handler.Bodies.Count);
        Assert.Contains("\"message_thread_id\":71", fixture.Handler.Bodies[0]);
        Assert.DoesNotContain("message_thread_id", fixture.Handler.Bodies[1]);
        Assert.Equal(42, community.PostingMessageThreadId);
        Assert.Null(community.PostingTopicInvalidatedAt);
        Assert.Equal(0, community.RecruitmentTopicOverride);
    }

    [Fact]
    public async Task ThreadNotFound_ClearsConfigurationAndRetriesOnlyInDefaultChat()
    {
        await using var fixture = new Fixture(configuredThreadId: 42, failFirstAsMissingThread: true);

        await fixture.Sender.SendMessageAsync("club", "Сбор", ParseMode.Html, null, default);

        Assert.Equal(2, fixture.Handler.Bodies.Count);
        Assert.Contains("\"message_thread_id\":42", fixture.Handler.Bodies[0]);
        Assert.DoesNotContain("message_thread_id", fixture.Handler.Bodies[1]);
        var community = fixture.Db.OyinQCommunities.Single();
        Assert.Null(community.PostingMessageThreadId);
        Assert.NotNull(community.PostingTopicInvalidatedAt);
        Assert.True(fixture.Db.TelegramForumTopics.Single().IsDeleted);
    }

    [Theory]
    [InlineData("message thread not found")]
    [InlineData("TOPIC_CLOSED")]
    public async Task BoundTopicFailurePreservesTheBindingAndNeverSendsToGeneral(string error)
    {
        await using var fixture = new Fixture(configuredThreadId: 42, failFirstAsMissingThread: true,
            notifyAdministrator: true, threadError: error);
        var community = await fixture.Db.OyinQCommunities.SingleAsync();
        community.ManagedMessageThreadId = 42;
        community.PostingMessageThreadId = null;
        await fixture.Db.SaveChangesAsync();

        await Assert.ThrowsAsync<Telegram.Bot.Exceptions.ApiRequestException>(
            () => fixture.Sender.SendMessageAsync("club", "Сбор", ParseMode.Html, null, default));

        Assert.Contains("\"message_thread_id\":42", Assert.Single(fixture.Handler.Bodies));
        Assert.Equal(42, community.ManagedMessageThreadId);
        Assert.NotNull(community.PostingTopicInvalidatedAt);
        Assert.Equal(error == "TOPIC_CLOSED", fixture.Db.TelegramForumTopics.Single().IsClosed);
        Assert.Equal(NotificationKind.PostingTopicUnavailable, Assert.Single(fixture.Db.Notifications).Kind);
    }

    [Fact]
    public async Task PreparedDeliveryUsesTheCurrentBoundTopicInsteadOfAnOldGeneralDestination()
    {
        await using var fixture = new Fixture();
        var send = await fixture.Sender.PrepareMessageAsync("club", "Сбор", ParseMode.Html, null, default);
        var community = await fixture.Db.OyinQCommunities.SingleAsync();
        community.ManagedMessageThreadId = 42;
        await fixture.Db.SaveChangesAsync();

        await send(default);

        Assert.Contains("\"message_thread_id\":42", Assert.Single(fixture.Handler.Bodies));
    }

    [Fact]
    public async Task BoundDeliveryStopsWhenTheChatNoLongerUsesForumTopics()
    {
        await using var fixture = new Fixture();
        (await fixture.Db.OyinQCommunities.SingleAsync()).ManagedMessageThreadId = 42;
        (await fixture.Db.KnownTelegramChats.SingleAsync()).IsForum = false;
        await fixture.Db.SaveChangesAsync();

        await Assert.ThrowsAsync<TelegramGroupDestinationException>(
            () => fixture.Sender.SendMessageAsync("club", "Сбор", ParseMode.Html, null, default));

        Assert.Empty(fixture.Handler.Bodies);
    }

    [Fact]
    public async Task TopicClosingBetweenPreparationAndSendStopsDeliveryUntilReopened()
    {
        await using var fixture = new Fixture(configuredThreadId: 42);
        var community = await fixture.Db.OyinQCommunities.SingleAsync();
        community.ManagedMessageThreadId = 42;
        community.PostingMessageThreadId = null;
        var topic = await fixture.Db.TelegramForumTopics.SingleAsync();
        await fixture.Db.SaveChangesAsync();
        var send = await fixture.Sender.PrepareMessageAsync("club", "Сбор", ParseMode.Html, null, default);
        topic.IsClosed = true;
        await fixture.Db.SaveChangesAsync();

        var failure = await Assert.ThrowsAsync<TelegramGroupDestinationException>(() => send(default));
        Assert.True(TelegramGroupMessageSender.IsDefinitiveSendFailure(failure));
        await Assert.ThrowsAsync<TelegramGroupDestinationException>(
            () => fixture.Sender.PrepareMessageAsync("club", "Сбор", ParseMode.Html, null, default));
        Assert.Empty(fixture.Handler.Bodies);

        topic.IsClosed = false;
        await fixture.Db.SaveChangesAsync();
        await send(default);

        Assert.Contains("\"message_thread_id\":42", Assert.Single(fixture.Handler.Bodies));
    }

    [Fact]
    public async Task CancellationBeforeDispatchRemainsCancellationWithoutSending()
    {
        await using var fixture = new Fixture();
        var send = await fixture.Sender.PrepareMessageAsync("club", "Сбор", ParseMode.Html, null, default);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => send(cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.True(TelegramGroupMessageSender.IsDefinitiveSendFailure(failure));
        Assert.Empty(fixture.Handler.Bodies);
    }

    [Fact]
    public async Task ReopenObservedDuringSendWinsOverEarlierTopicClosedResponse()
    {
        await using var fixture = new Fixture(configuredThreadId: 42, failFirstAsMissingThread: true,
            notifyAdministrator: true, threadError: "TOPIC_CLOSED");
        var community = await fixture.Db.OyinQCommunities.SingleAsync();
        community.ManagedMessageThreadId = 42;
        community.PostingMessageThreadId = null;
        (await fixture.Db.TelegramForumTopics.SingleAsync()).LastLifecycleMessageId = 50;
        await fixture.Db.SaveChangesAsync();
        fixture.Handler.BeforeRejection = async ct =>
        {
            await using var update = fixture.OpenDb();
            var topic = await update.TelegramForumTopics.SingleAsync(ct);
            topic.LastLifecycleMessageId = 51;
            await update.SaveChangesAsync(ct);
        };

        await Assert.ThrowsAsync<Telegram.Bot.Exceptions.ApiRequestException>(
            () => fixture.Sender.SendMessageAsync("club", "Сбор", ParseMode.Html, null, default));

        Assert.Contains("\"message_thread_id\":42", Assert.Single(fixture.Handler.Bodies));
        await using var fresh = fixture.OpenDb();
        Assert.False((await fresh.TelegramForumTopics.SingleAsync()).IsClosed);
        Assert.Equal(51, (await fresh.TelegramForumTopics.SingleAsync()).LastLifecycleMessageId);
        Assert.Null((await fresh.OyinQCommunities.SingleAsync()).PostingTopicInvalidatedAt);
        Assert.Empty(fresh.Notifications);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(71)]
    public async Task BoundTopicCannotBeOverriddenByRecruitment(int overrideTopic)
    {
        await using var fixture = new Fixture();
        var community = await fixture.Db.OyinQCommunities.SingleAsync();
        community.ManagedMessageThreadId = 42;
        await fixture.Db.SaveChangesAsync();
        var keyboard = new Telegram.Bot.Types.ReplyMarkups.InlineKeyboardMarkup(
            Telegram.Bot.Types.ReplyMarkups.InlineKeyboardButton.WithUrl("Играть", "https://example.test/app"));
        var send = await fixture.Sender.PrepareRecruitmentAsync("club", "Поиск игроков", keyboard, overrideTopic, default);

        await send(default);

        Assert.Contains("\"message_thread_id\":42", Assert.Single(fixture.Handler.Bodies));
    }

    [Fact]
    public async Task NewCommunityOnboardingOpensItsMiniAppFromTheAssignedTopic()
    {
        await using var fixture = new Fixture(42);
        var binding = await fixture.Db.OyinQCommunities.SingleAsync();
        binding.ManagedMessageThreadId = 42;
        binding.PostingMessageThreadId = null;
        await fixture.Db.SaveChangesAsync();
        ITelegramCommunityOnboardingService onboarding = new TelegramCommunityOnboardingService(fixture.Bot,
            fixture.Sender, NullLogger<TelegramCommunityOnboardingService>.Instance);

        var result = await onboarding.SendAsync(-1001, 42, "club", default);

        Assert.True(result.Sent);
        var body = Assert.Single(fixture.Handler.Bodies);
        Assert.Contains("\"message_thread_id\":42", body);
        Assert.Contains("https://t.me/test_oyinq_bot?startapp=community-club", body);
    }

    [Fact]
    public async Task TopicBoundOnboardingNeverFallsBackToGeneral()
    {
        await using var fixture = new Fixture(42, failFirstAsMissingThread: true, threadError: "TOPIC_CLOSED");
        var binding = await fixture.Db.OyinQCommunities.SingleAsync();
        binding.ManagedMessageThreadId = 42;
        binding.PostingMessageThreadId = null;
        await fixture.Db.SaveChangesAsync();
        ITelegramCommunityOnboardingService onboarding = new TelegramCommunityOnboardingService(fixture.Bot,
            fixture.Sender, NullLogger<TelegramCommunityOnboardingService>.Instance);

        var result = await onboarding.SendAsync(-1001, 42, "club", default);

        Assert.False(result.Sent);
        Assert.NotNull(result.Warning);
        Assert.Contains("\"message_thread_id\":42", Assert.Single(fixture.Handler.Bodies));
    }

    [Fact]
    public async Task InvalidThread_QueuesAdministrativeNoticeThroughCentralDelivery()
    {
        await using var fixture = new Fixture(42, true, notifyAdministrator: true);
        await fixture.Sender.SendMessageAsync("club", "Сбор", ParseMode.Html, null, default);
        Assert.Equal(2, fixture.Handler.Bodies.Count);
        Assert.Equal(NotificationKind.PostingTopicUnavailable, Assert.Single(fixture.Db.Notifications).Kind);
    }

    [Theory]
    [InlineData("Bad Request: message thread not found", 400, true)]
    [InlineData("Bad Request: TOPIC_CLOSED", 400, true)]
    [InlineData("Forbidden: bot is not a member of the supergroup chat", 403, false)]
    [InlineData("Bad Request: chat not found", 400, false)]
    public void FallbackClassification_IsRestrictedToTopicErrors(string message, int code, bool expected)
    {
        Assert.Equal(expected, TelegramGroupMessageSender.IsUnavailableThread(
            new Telegram.Bot.Exceptions.ApiRequestException(message, code)));
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly DbContextOptions<AppDbContext> options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;

        public Fixture(int? configuredThreadId = null, bool failFirstAsMissingThread = false, bool notifyAdministrator = false,
            string threadError = "message thread not found")
        {
            Db = OpenDb();
            Db.OyinQCommunities.Add(new OyinQCommunity
            {
                Key = "club", Name = "Клуб", TelegramChatId = -1001, Mode = BotMode.Club,
                TimeZoneId = "UTC", PostingMessageThreadId = configuredThreadId,
                CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow
            });
            Db.KnownTelegramChats.Add(new KnownTelegramChat
            {
                TelegramChatId = -1001, IsForum = true, IsBotPresent = true,
                FirstSeenAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow
            });
            if (configuredThreadId is { } threadId)
                Db.TelegramForumTopics.Add(new TelegramForumTopic
                {
                    TelegramChatId = -1001, MessageThreadId = threadId, Name = "Сборы",
                    LastSeenAt = DateTimeOffset.UtcNow
                });
            if (notifyAdministrator) Db.Participants.Add(new() { TelegramUserId = 123, DisplayName = "Администратор" });
            Db.SaveChanges();
            Handler = new RecordingHandler(failFirstAsMissingThread, threadError);
            Bot = new TelegramBotClient("123456:abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNO",
                new HttpClient(Handler));
            Sender = new TelegramGroupMessageSender(Db, Bot,
                Options.Create(new AdministrationOptions { SuperAdminTelegramUserIds = notifyAdministrator ? new HashSet<long> { 123 } : new HashSet<long>() }), new Features.Notifications.NotificationService(Db, TimeProvider.System),
                TimeProvider.System, NullLogger<TelegramGroupMessageSender>.Instance);
        }

        public AppDbContext Db { get; }
        public TelegramBotClient Bot { get; }
        public RecordingHandler Handler { get; }
        public TelegramGroupMessageSender Sender { get; }
        public AppDbContext OpenDb() => new(options);
        public ValueTask DisposeAsync() => Db.DisposeAsync();
    }

    private sealed class RecordingHandler(bool failFirst, string threadError) : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];
        public Func<CancellationToken, Task>? BeforeRejection { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (request.RequestUri?.AbsolutePath.EndsWith("/getMe", StringComparison.OrdinalIgnoreCase) == true)
                return Json(HttpStatusCode.OK, "{\"ok\":true,\"result\":{\"id\":123,\"is_bot\":true,\"first_name\":\"OyinQ\",\"username\":\"test_oyinq_bot\"}}");
            Bodies.Add(request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken));
            if (failFirst && Bodies.Count == 1)
            {
                if (BeforeRejection is not null) await BeforeRejection(cancellationToken);
                return Json(HttpStatusCode.BadRequest,
                    $$"""{"ok":false,"error_code":400,"description":"Bad Request: {{threadError}}"}""");
            }
            return Json(HttpStatusCode.OK,
                "{\"ok\":true,\"result\":{\"message_id\":123,\"date\":0,\"chat\":{\"id\":-1001,\"type\":\"supergroup\"}}}");
        }

        private static HttpResponseMessage Json(HttpStatusCode status, string body) => new(status)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
    }
}

internal sealed class BeforeTelegramGroupDispatch(ITelegramGroupMessageSender inner, Func<CancellationToken, Task> before)
    : ITelegramGroupMessageSender
{
    public async Task<Func<CancellationToken, Task<Message>>> PrepareMessageAsync(string key, string text,
        ParseMode mode, ReplyMarkup? markup, CancellationToken ct)
    {
        var send = await inner.PrepareMessageAsync(key, text, mode, markup, ct);
        return async token =>
        {
            await before(token);
            return await send(token);
        };
    }

    public Task<Message> SendMessageAsync(string key, string text, ParseMode mode, ReplyMarkup? markup, CancellationToken ct) =>
        inner.SendMessageAsync(key, text, mode, markup, ct);

    public Task<Message> SendPhotoAsync(string key, InputFile photo, string caption, ParseMode mode, ReplyMarkup? markup,
        CancellationToken ct) => inner.SendPhotoAsync(key, photo, caption, mode, markup, ct);
}
