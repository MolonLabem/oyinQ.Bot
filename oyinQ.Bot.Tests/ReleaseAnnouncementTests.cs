using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging.Abstractions;
using oyinQ.Bot.Common.Options;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Admin;
using oyinQ.Bot.Features.Notifications;
using oyinQ.Bot.Integrations.Telegram;
using Telegram.Bot;

namespace oyinQ.Bot.Tests;
public sealed class ReleaseAnnouncementTests
{
    [Fact]
    public async Task CurrentChangelogFlowsFromPreviewToQueueAndDeliveryWithoutRewritingPastRelease()
    {
        await using var f = new Fixture();
        var old = new ReleaseAnnouncement { Id = "2026-09-07", Text = "Старое объявление", CreatedByParticipantId = f.Data.Me.Id, CreatedAt = f.Data.Clock.Now };
        f.Data.Db.ReleaseAnnouncements.Add(old);
        f.Data.Db.ReleaseAnnouncementDeliveries.Add(new() { ReleaseId = old.Id, CommunityKey = "a", State = ReleaseDeliveryState.Delivered, TelegramMessageId = 99 });
        await f.Data.Db.SaveChangesAsync();
        var preview = await f.Service.PreviewAsync(f.Data.Me.TelegramUserId, default);
        Assert.Equal(oyinQ.Bot.Features.Changelog.ChangelogContent.Latest.Date, preview.ReleaseDate);
        Assert.Equal(ReleaseContent.Text, preview.Text);
        Assert.True(preview.Targets.Single(x => x.Key == "a").CanQueue);
        await Assert.ThrowsAsync<ArgumentException>(() => f.Service.QueueAsync(f.Data.Me.TelegramUserId, old.Id, ["a"], true, false, default));
        Assert.Single(f.Data.Db.ReleaseAnnouncementDeliveries);
        Assert.Equal(1, await f.Service.QueueAsync(f.Data.Me.TelegramUserId, preview.ReleaseId, ["a"], true, false, default));
        Assert.Equal(preview.Text, (await f.Data.Db.ReleaseAnnouncements.SingleAsync(x => x.Id == preview.ReleaseId)).Text);
        Assert.Empty(f.Handler.Sends);
        await f.NewService().DispatchOneAsync(default);
        using var sent = System.Text.Json.JsonDocument.Parse(Assert.Single(f.Handler.Sends));
        Assert.Equal(WebUtility.HtmlEncode(preview.Text), sent.RootElement.GetProperty("text").GetString());
        Assert.Equal("Старое объявление", old.Text);
        Assert.Equal(99, (await f.Data.Db.ReleaseAnnouncementDeliveries.SingleAsync(x => x.ReleaseId == old.Id)).TelegramMessageId);
        Assert.False((await f.Service.PreviewAsync(f.Data.Me.TelegramUserId, default)).Targets.Single(x => x.Key == "a").CanQueue);
    }

    [Fact]
    public async Task CustomDraft_IsImmutableAndIdempotent_AndDoesNotSend()
    {
        await using var f = new Fixture();
        var request = Guid.NewGuid();
        var id = await f.Service.SaveCustomAsync(f.Data.Me.TelegramUserId, request, "  Привет\r\n<клуб> & друзья  ", default);
        Assert.Equal(id, await f.NewService().SaveCustomAsync(f.Data.Me.TelegramUserId, request, "Привет\n<клуб> & друзья", default));
        Assert.Single(f.Data.Db.ReleaseAnnouncements);
        Assert.Empty(f.Data.Db.ReleaseAnnouncementDeliveries);
        Assert.False(await f.Service.DispatchOneAsync(default));
        Assert.Empty(f.Handler.Sends);
        var preview = await f.Service.PreviewCustomAsync(f.Data.Me.TelegramUserId, request, default);
        Assert.Equal("Привет\n<клуб> & друзья", preview.Text);
        Assert.Equal(["a", "b"], preview.Targets.Select(x => x.Key));
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Service.SaveCustomAsync(f.Data.Me.TelegramUserId, request, "Другой текст", default));
        Assert.Equal(id, Assert.Single((await f.Service.CustomHistoryAsync(f.Data.Me.TelegramUserId, 1, default)).Items).Id);
    }

    [Fact]
    public async Task CustomMessage_QueuesOnlyConfirmedRecipients_AndEscapesUserText()
    {
        await using var f = new Fixture();
        var request = Guid.NewGuid();
        await f.Service.SaveCustomAsync(f.Data.Me.TelegramUserId, request, "<b>Текст</b> & друзья", default);
        await Assert.ThrowsAsync<ArgumentException>(() => f.Service.QueueCustomAsync(f.Data.Me.TelegramUserId, request, ["a"], false, false, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Service.QueueCustomAsync(f.Data.Me.TelegramUserId, request, ["unknown"], true, false, default));
        Assert.Empty(f.Data.Db.ReleaseAnnouncementDeliveries);
        Assert.Equal(1, await f.Service.QueueCustomAsync(f.Data.Me.TelegramUserId, request, ["a", "a"], true, false, default));
        Assert.Single(f.Data.Db.ReleaseAnnouncementDeliveries);
        Assert.Empty(f.Handler.Sends);
        await f.NewService().DispatchOneAsync(default);
        using var sent = System.Text.Json.JsonDocument.Parse(Assert.Single(f.Handler.Sends));
        Assert.Equal("&lt;b&gt;Текст&lt;/b&gt; &amp; друзья", sent.RootElement.GetProperty("text").GetString());
        Assert.Equal(42, sent.RootElement.GetProperty("message_thread_id").GetInt32());
        Assert.Equal(0, await f.Service.QueueCustomAsync(f.Data.Me.TelegramUserId, request, ["a"], true, false, default));
        Assert.Equal(0, await f.Service.QueueCustomAsync(f.Data.Me.TelegramUserId, request, ["a"], true, true, default));
        Assert.False(await f.NewService().DispatchOneAsync(default));
        Assert.Single(f.Handler.Sends);
    }

    [Fact]
    public async Task CustomMessages_ReuseFailedAndUnknownDeliveryRules()
    {
        await using var f = new Fixture();
        var request = Guid.NewGuid();
        await f.Service.SaveCustomAsync(f.Data.Me.TelegramUserId, request, "Объявление", default);
        f.Handler.FailChat = -1001;
        await f.Service.QueueCustomAsync(f.Data.Me.TelegramUserId, request, ["a"], true, false, default);
        await f.Service.DispatchOneAsync(default);
        Assert.True((await f.Service.PreviewCustomAsync(f.Data.Me.TelegramUserId, request, default)).Targets.Single(x => x.Key == "a").CanRetry);
        f.Handler.FailChat = null; f.Handler.NetworkFailure = true;
        Assert.Equal(1, await f.Service.QueueCustomAsync(f.Data.Me.TelegramUserId, request, ["a"], true, true, default));
        await f.Service.DispatchOneAsync(default);
        Assert.Equal(ReleaseDeliveryState.DeliveryUnknown, (await f.Data.Db.ReleaseAnnouncementDeliveries.SingleAsync()).State);
        Assert.False((await f.Service.PreviewCustomAsync(f.Data.Me.TelegramUserId, request, default)).Targets.Single(x => x.Key == "a").CanRetry);
        await f.Service.QueueCustomAsync(f.Data.Me.TelegramUserId, request, ["a"], true, true, default);
        Assert.False(await f.Service.DispatchOneAsync(default));
        Assert.Equal(2, f.Handler.Sends.Count);
    }

    [Fact]
    public async Task CustomMessages_RequireSuperAdminAndValidText()
    {
        await using var f = new Fixture(); var request = Guid.NewGuid();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Service.SaveCustomAsync(f.Data.Other.TelegramUserId, request, "Текст", default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Service.CustomHistoryAsync(f.Data.Other.TelegramUserId, 1, default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Service.PreviewCustomAsync(f.Data.Other.TelegramUserId, request, default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Service.QueueCustomAsync(f.Data.Other.TelegramUserId, request, ["a"], true, false, default));
        foreach (var text in new[] { "", "  \n ", new string('x', 3501), "bad\0text" })
            await Assert.ThrowsAsync<ArgumentException>(() => f.Service.SaveCustomAsync(f.Data.Me.TelegramUserId, request, text, default));
        await Assert.ThrowsAsync<ArgumentException>(() => f.Service.SaveCustomAsync(f.Data.Me.TelegramUserId, Guid.Empty, "Текст", default));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => f.Service.QueueCustomAsync(f.Data.Me.TelegramUserId, request, ["a"], true, false, default));
        await f.Service.SaveCustomAsync(f.Data.Me.TelegramUserId, request, new string('x', 3500), default);
        Assert.Empty(f.Handler.Sends);
    }

    [Fact]
    public async Task PreviewAndUnconfirmedRequestsNeverSend_OnlyManagedActiveTargetsAreEligible()
    {
        await using var f = new Fixture();
        var preview = await f.Service.PreviewAsync(f.Data.Me.TelegramUserId, default);
        Assert.Equal(["a", "b"], preview.Targets.Select(x => x.Key)); Assert.All(preview.Targets, x => Assert.True(x.CanPost));
        Assert.Empty(f.Handler.Sends); Assert.Empty(f.Data.Db.ReleaseAnnouncements);
        await Assert.ThrowsAsync<ArgumentException>(() => f.Service.QueueAsync(f.Data.Me.TelegramUserId, ReleaseContent.Id, ["a"], false, false, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Service.QueueAsync(f.Data.Me.TelegramUserId, ReleaseContent.Id, ["unknown"], true, false, default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Service.PreviewAsync(f.Data.Other.TelegramUserId, default));
        Assert.Empty(f.Handler.Sends); Assert.Empty(f.Data.Db.ReleaseAnnouncementDeliveries);
    }

    [Fact]
    public async Task ExplicitQueue_UsesConfiguredTopic_RetryOnlyFailed_AndRestartDoesNotResendDelivered()
    {
        await using var f = new Fixture(); f.Handler.FailChat = -1002;
        await f.Service.QueueAsync(f.Data.Me.TelegramUserId, ReleaseContent.Id, ["a", "b"], true, false, default);
        Assert.Empty(f.Handler.Sends);
        Assert.True(await f.Service.DispatchOneAsync(default)); Assert.True(await f.Service.DispatchOneAsync(default));
        var a = await f.Data.Db.ReleaseAnnouncementDeliveries.SingleAsync(x => x.CommunityKey == "a");
        var b = await f.Data.Db.ReleaseAnnouncementDeliveries.SingleAsync(x => x.CommunityKey == "b");
        Assert.Equal(ReleaseDeliveryState.Delivered, a.State); Assert.Equal(123, a.TelegramMessageId);
        Assert.Equal(ReleaseDeliveryState.Failed, b.State);
        Assert.Contains("\"message_thread_id\":42", f.Handler.Sends[0]);
        Assert.Contains("RuntimeReleaseBot", f.Handler.Sends[0]);
        f.Handler.FailChat = null;
        await f.Service.QueueAsync(f.Data.Me.TelegramUserId, ReleaseContent.Id, ["a", "b"], true, true, default);
        Assert.True(await f.NewService().DispatchOneAsync(default)); Assert.False(await f.NewService().DispatchOneAsync(default));
        Assert.Equal(3, f.Handler.Sends.Count);
        Assert.Equal(ReleaseDeliveryState.Delivered, b.State);
        await f.Service.QueueAsync(f.Data.Me.TelegramUserId, ReleaseContent.Id, ["a", "b"], true, false, default);
        Assert.False(await f.Service.DispatchOneAsync(default)); Assert.Equal(3, f.Handler.Sends.Count);
    }

    [Fact]
    public async Task NetworkUnknown_IsNeverAutomaticallyRetried_AndDeletedTargetIsNotSent()
    {
        await using var f = new Fixture(); f.Handler.NetworkFailure = true;
        await f.Service.QueueAsync(f.Data.Me.TelegramUserId, ReleaseContent.Id, ["a", "b"], true, false, default);
        var b = await f.Data.Db.OyinQCommunities.SingleAsync(x => x.Key == "b"); b.DeletedAt = f.Data.Clock.Now; await f.Data.Db.SaveChangesAsync();
        await f.Service.DispatchOneAsync(default); await f.Service.DispatchOneAsync(default);
        Assert.Equal(ReleaseDeliveryState.DeliveryUnknown, (await f.Data.Db.ReleaseAnnouncementDeliveries.SingleAsync(x => x.CommunityKey == "a")).State);
        Assert.Equal(ReleaseDeliveryState.Failed, (await f.Data.Db.ReleaseAnnouncementDeliveries.SingleAsync(x => x.CommunityKey == "b")).State);
        Assert.Single(f.Handler.Sends);
        await f.Service.QueueAsync(f.Data.Me.TelegramUserId, ReleaseContent.Id, ["a"], true, true, default);
        Assert.False(await f.Service.DispatchOneAsync(default));
    }

    [Fact]
    public async Task PreparationFailureIsRetryable_WithoutPretendingSendWasAttempted()
    {
        await using var f = new Fixture();
        await f.Service.QueueAsync(f.Data.Me.TelegramUserId, ReleaseContent.Id, ["a"], true, false, default);
        f.Handler.PreparationFailure = true;
        await f.Service.DispatchOneAsync(default);
        var row = await f.Data.Db.ReleaseAnnouncementDeliveries.SingleAsync();
        Assert.Equal(ReleaseDeliveryState.Failed, row.State);
        Assert.Empty(f.Handler.Sends);
        f.Handler.PreparationFailure = false;
        Assert.True((await f.Service.PreviewAsync(f.Data.Me.TelegramUserId, default)).Targets.Single(x => x.Key == "a").CanRetry);
        await f.Service.QueueAsync(f.Data.Me.TelegramUserId, ReleaseContent.Id, ["a"], true, true, default);
        await f.NewService().DispatchOneAsync(default);
        Assert.Equal(ReleaseDeliveryState.Delivered, row.State); Assert.Single(f.Handler.Sends);
    }

    [Fact]
    public async Task TopicClosingAfterPreparationAllowsExplicitReleaseRetryAfterReopening()
    {
        await using var f = new Fixture();
        var community = await f.Data.Db.OyinQCommunities.SingleAsync(x => x.Key == "a");
        community.ManagedMessageThreadId = community.PostingMessageThreadId;
        community.PostingMessageThreadId = null;
        var topic = new TelegramForumTopic { TelegramChatId = community.TelegramChatId, MessageThreadId = 42 };
        f.Data.Db.TelegramForumTopics.Add(topic);
        await f.Data.Db.SaveChangesAsync();
        await f.Service.QueueAsync(f.Data.Me.TelegramUserId, ReleaseContent.Id, ["a"], true, false, default);
        var dispatch = f.NewService(async ct =>
        {
            Assert.Equal(ReleaseDeliveryState.Delivering, (await f.Data.Db.ReleaseAnnouncementDeliveries.SingleAsync(ct)).State);
            topic.IsClosed = true;
            await f.Data.Db.SaveChangesAsync(ct);
        });

        Assert.True(await dispatch.DispatchOneAsync(default));

        var row = await f.Data.Db.ReleaseAnnouncementDeliveries.SingleAsync();
        Assert.Equal(ReleaseDeliveryState.Failed, row.State);
        Assert.Empty(f.Handler.Sends);
        topic.IsClosed = false;
        await f.Data.Db.SaveChangesAsync();
        await f.Service.QueueAsync(f.Data.Me.TelegramUserId, ReleaseContent.Id, ["a"], true, true, default);
        Assert.True(await f.Service.DispatchOneAsync(default));
        Assert.Equal(ReleaseDeliveryState.Delivered, row.State);
        Assert.Contains("\"message_thread_id\":42", Assert.Single(f.Handler.Sends));
    }

    [Fact]
    public void ReleaseTextAndDescription_AreBoundedAndProductFacing()
    {
        Assert.InRange(ReleaseContent.Text.Length, 1, 3500);
        Assert.InRange(TelegramBotProfile.Description.Length, 1, 512);
        Assert.InRange(TelegramEntryText.Start.Length, 1, 550);
        Assert.Equal("Настольные игры, сборы и коллекции клубов и кэмпов.", TelegramBotProfile.ShortDescription);
        Assert.Contains("личные", TelegramBotProfile.Description); Assert.Contains("сыгранных", TelegramBotProfile.Description);
        Assert.DoesNotContain("Mini App", TelegramBotProfile.Description);
        Assert.DoesNotContain("/oyinq", ReleaseContent.Text);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public PlanningFixture Data { get; } = new();
        public Handler Handler { get; } = new();
        private readonly TelegramBotClient bot;
        public ReleaseAnnouncementService Service => NewService();
        public Fixture()
        {
            bot = new("123456:abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNO", new HttpClient(Handler));
            foreach (var (key, chat) in new[] { ("a", -1001L), ("b", -1002L), ("inactive", -1003L), ("deleted", -1004L) })
                Data.Db.OyinQCommunities.Add(new() { Key = key, Name = key, Mode = BotMode.Club, TelegramChatId = chat, TimeZoneId = "UTC",
                    IsActive = key != "inactive", DeletedAt = key == "deleted" ? Data.Clock.Now : null, PostingMessageThreadId = 42 });
            Data.Db.KnownTelegramChats.Add(new() { TelegramChatId = -1001, IsForum = true, IsBotPresent = true });
            Data.Db.KnownTelegramChats.Add(new() { TelegramChatId = -9999, Title = "Только известный чат", IsBotPresent = true });
            Data.Db.SaveChanges();
        }
        public ReleaseAnnouncementService NewService(Func<CancellationToken, Task>? beforeSend = null)
        {
            var options = Options.Create(new AdministrationOptions { SuperAdminTelegramUserIds = new HashSet<long> { Data.Me.TelegramUserId } });
            var auth = new AdminAuthorizationService(Data.Db, null!, options, Data.Clock);
            var sender = new TelegramGroupMessageSender(Data.Db, bot, options, new NotificationService(Data.Db, Data.Clock), Data.Clock, NullLogger<TelegramGroupMessageSender>.Instance);
            return new(Data.Db, auth, bot, beforeSend is null ? sender : new BeforeTelegramGroupDispatch(sender, beforeSend), Data.Clock);
        }
        public ValueTask DisposeAsync() => Data.DisposeAsync();
    }
    private sealed class Handler : HttpMessageHandler
    {
        public List<string> Sends { get; } = [];
        public long? FailChat { get; set; }
        public bool NetworkFailure { get; set; }
        public bool PreparationFailure { get; set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            var method = request.RequestUri!.AbsolutePath.Split('/').Last().ToLowerInvariant();
            if (PreparationFailure && method == "getme") throw new HttpRequestException("preparation failed");
            var response = method switch
            {
                "getme" => "{\"id\":123456,\"is_bot\":true,\"first_name\":\"OyinQ\",\"username\":\"RuntimeReleaseBot\"}",
                "getchatmember" => "{\"status\":\"creator\",\"user\":{\"id\":123456,\"is_bot\":true,\"first_name\":\"OyinQ\"},\"is_anonymous\":false}",
                "getchat" => "{\"id\":-1001,\"type\":\"supergroup\",\"title\":\"Клуб\",\"accent_color_id\":0,\"max_reaction_count\":1}",
                "sendmessage" => "{\"message_id\":123,\"date\":0,\"chat\":{\"id\":-1001,\"type\":\"supergroup\"}}",
                _ => throw new InvalidOperationException(method)
            };
            if (method == "sendmessage")
            {
                Sends.Add(body);
                if (NetworkFailure) throw new HttpRequestException("network");
                if (FailChat is { } id && body.Contains($"\"chat_id\":{id}"))
                    return new(HttpStatusCode.Forbidden) { Content = new StringContent("{\"ok\":false,\"error_code\":403,\"description\":\"Forbidden\"}", Encoding.UTF8, "application/json") };
            }
            return new(HttpStatusCode.OK) { Content = new StringContent("{\"ok\":true,\"result\":" + response + "}", Encoding.UTF8, "application/json") };
        }
    }
}
