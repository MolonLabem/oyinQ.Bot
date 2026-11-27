using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using oyinQ.Bot.Common.Options;
using oyinQ.Bot.Integrations.Telegram;
using Telegram.Bot;

namespace oyinQ.Bot.Tests;

public sealed class TelegramWebhookMonitorTests
{
    private const string CorrectUrl = "https://example.test/telegram/webhook/test-secret";

    [Theory]
    [InlineData("")]
    [InlineData("https://other.test/telegram/webhook/test-secret")]
    public async Task PersistentRegistrationProblemAlertsOnceAndThenRecovers(string url)
    {
        using var api = new BotApi();
        var monitor = Monitor(api);
        api.Url = url;
        await monitor.CheckAsync(default);
        Assert.Empty(api.Messages);
        await monitor.CheckAsync(default);
        await monitor.CheckAsync(default);
        Assert.Single(api.Messages);

        api.Url = CorrectUrl;
        await monitor.CheckAsync(default);
        Assert.Single(api.Messages);
        await monitor.CheckAsync(default);
        await monitor.CheckAsync(default);
        Assert.Equal(2, api.Messages.Count);
        Assert.All(api.Messages, body => Assert.DoesNotContain("test-secret", body));
    }

    [Fact]
    public async Task QueueThatStopsDrainingTriggersAnIncidentButAnIdleBotDoesNot()
    {
        using var api = new BotApi();
        var monitor = Monitor(api);
        await monitor.CheckAsync(default);
        await monitor.CheckAsync(default);
        api.Pending = 12;
        await monitor.CheckAsync(default);
        api.Pending = 3;
        await monitor.CheckAsync(default);
        Assert.Empty(api.Messages);
        await monitor.CheckAsync(default);
        await monitor.CheckAsync(default);
        Assert.Single(api.Messages);
    }

    [Fact]
    public async Task RepeatedNewDeliveryErrorsAlertAndStaleErrorsPermitRecovery()
    {
        using var api = new BotApi();
        var clock = new Clock();
        var monitor = Monitor(api, clock);
        api.ErrorDate = clock.GetUtcNow().ToUnixTimeSeconds();
        await monitor.CheckAsync(default);
        Assert.Empty(api.Messages);

        clock.Now = clock.Now.AddMinutes(1);
        api.ErrorDate = clock.Now.ToUnixTimeSeconds();
        await monitor.CheckAsync(default);
        Assert.Single(api.Messages);

        await monitor.CheckAsync(default);
        await monitor.CheckAsync(default);
        Assert.Equal(2, api.Messages.Count);
    }

    [Fact]
    public async Task FailedStatusChecksAlertThroughOutboundApiAndDoNotProveDeliveryFailure()
    {
        using var api = new BotApi { StatusCheckUnavailable = true };
        var monitor = Monitor(api);
        await monitor.CheckAsync(default);
        await monitor.CheckAsync(default);
        Assert.Contains("getWebhookInfo", Assert.Single(api.Messages));
        api.StatusCheckUnavailable = false;
        await monitor.CheckAsync(default);
        await monitor.CheckAsync(default);
        Assert.Equal(2, api.Messages.Count);
    }

    [Fact]
    public async Task AnUnconfirmedSendIsNotRepeatedDuringTheSameIncident()
    {
        using var api = new BotApi { Url = "", AlertSendUnavailable = true };
        var monitor = Monitor(api);
        await monitor.CheckAsync(default);
        await monitor.CheckAsync(default);
        await monitor.CheckAsync(default);
        Assert.Single(api.Messages);

        api.AlertSendUnavailable = false;
        api.Url = CorrectUrl;
        await monitor.CheckAsync(default);
        await monitor.CheckAsync(default);
        Assert.Equal(2, api.Messages.Count);
    }

    [Fact]
    public async Task FilterExcludingMessageUpdatesAlertsUntilCommandsAreEnabled()
    {
        using var api = new BotApi { AllowedUpdates = ["callback_query"] };
        var monitor = Monitor(api);
        await monitor.CheckAsync(default);
        await monitor.CheckAsync(default);
        Assert.Contains("message", AlertText(Assert.Single(api.Messages)));

        api.AllowedUpdates = ["message", "callback_query"];
        await monitor.CheckAsync(default);
        await monitor.CheckAsync(default);
        Assert.Equal(2, api.Messages.Count);
    }

    [Fact]
    public async Task RecoveryDmIdentifiesPriorIncidentWhenTelegramWasUnavailable()
    {
        using var api = new BotApi { StatusCheckUnavailable = true, AlertSendUnavailable = true };
        var monitor = Monitor(api);
        await monitor.CheckAsync(default);
        await monitor.CheckAsync(default);

        api.StatusCheckUnavailable = false;
        api.AlertSendUnavailable = false;
        await monitor.CheckAsync(default);
        await monitor.CheckAsync(default);
        Assert.Contains("getWebhookInfo", AlertText(api.Messages[1]));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task TelegramRateLimitAllowsOneRetryAfterItsDefinitiveRejection(int rejections)
    {
        using var api = new BotApi { Url = "", RateLimitedSends = rejections };
        var clock = new Clock();
        var monitor = Monitor(api, clock);
        await monitor.CheckAsync(default);
        await monitor.CheckAsync(default);
        clock.Now = clock.Now.AddMinutes(1);
        await monitor.CheckAsync(default);
        Assert.Single(api.Messages);

        clock.Now = clock.Now.AddMinutes(2);
        await monitor.CheckAsync(default);
        clock.Now = clock.Now.AddMinutes(2);
        await monitor.CheckAsync(default);
        Assert.Equal(2, api.Messages.Count);
    }

    private static string AlertText(string body)
    {
        using var alert = JsonDocument.Parse(body);
        return alert.RootElement.GetProperty("text").GetString()!;
    }

    [Theory]
    [InlineData("registration", "не зарегистрирован")]
    [InlineData("wrong registration", "зарегистрирован на другой адрес")]
    [InlineData("filter", "исключает обновления message")]
    [InlineData("check", "getWebhookInfo")]
    public async Task PersistentNewCommandDeliveryFaultEscalatesAnExistingBacklogIncident(string fault, string evidence)
    {
        using var api = new BotApi { Pending = 6 };
        var monitor = Monitor(api);
        await monitor.CheckAsync(default);
        await monitor.CheckAsync(default);
        Assert.Single(api.Messages);

        api.Url = fault switch
        {
            "registration" => "",
            "wrong registration" => "https://other.test/telegram/webhook/test-secret",
            _ => CorrectUrl
        };
        api.AllowedUpdates = fault == "filter" ? ["callback_query"] : [];
        api.StatusCheckUnavailable = fault == "check";
        await monitor.CheckAsync(default);
        Assert.Single(api.Messages);
        await monitor.CheckAsync(default);
        await monitor.CheckAsync(default);
        Assert.Equal(2, api.Messages.Count);
        Assert.Contains(evidence, AlertText(api.Messages[1]));

        api.Url = CorrectUrl;
        api.AllowedUpdates = [];
        api.StatusCheckUnavailable = false;
        api.Pending = 0;
        await monitor.CheckAsync(default);
        await monitor.CheckAsync(default);
        Assert.Equal(3, api.Messages.Count);
        Assert.Contains(evidence, AlertText(api.Messages[2]));
    }

    [Fact]
    public async Task BacklogDoesNotGenerateAnotherGenericAlertDuringARegistrationIncident()
    {
        using var api = new BotApi { Url = "" };
        var monitor = Monitor(api);
        await monitor.CheckAsync(default);
        await monitor.CheckAsync(default);
        api.Pending = 6;
        await monitor.CheckAsync(default);
        await monitor.CheckAsync(default);
        await monitor.CheckAsync(default);
        Assert.Single(api.Messages);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("invalid")]
    [InlineData("-1001234")]
    public async Task EmptyOrInvalidPrivateChatSettingNeverSendsAnAlert(string? chatId)
    {
        using var api = new BotApi { Url = "" };
        var monitor = Monitor(api, chatId: chatId);
        await monitor.CheckAsync(default);
        await monitor.CheckAsync(default);
        Assert.Empty(api.Messages);
    }

    [Theory]
    [InlineData(null, "812345", 812345)]
    [InlineData(null, "812345, 912345", 0)]
    [InlineData("912345", "812345, 712345", 912345)]
    [InlineData("invalid", "812345", 0)]
    public async Task RoutesToExplicitOperatorOrUnambiguousConfiguredOwner(string? chatId, string owners, long destination)
    {
        using var api = new BotApi { Url = "" };
        var monitor = Monitor(api, chatId: chatId, owners: owners);
        await monitor.CheckAsync(default);
        await monitor.CheckAsync(default);
        if (destination == 0)
        {
            Assert.Empty(api.Messages);
            return;
        }

        using var alert = JsonDocument.Parse(Assert.Single(api.Messages));
        Assert.Equal(destination, alert.RootElement.GetProperty("chat_id").GetInt64());
    }

    private static TelegramWebhookMonitor Monitor(BotApi api, TimeProvider? clock = null,
        string? chatId = "812345", string? owners = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Telegram:WebhookAlerts:ChatId"] = chatId,
            ["Administration:SuperAdminTelegramUserIds"] = owners
        }).Build();
        return new(new TelegramBotClient("123456:abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNO", new HttpClient(api)),
            Options.Create(new BotOptions { PublicBaseUrl = "https://example.test", WebhookSecret = "test-secret" }),
            Options.Create(configuration.GetSection(TelegramWebhookAlertOptions.SectionName).Get<TelegramWebhookAlertOptions>() ?? new()),
            Options.Create(AdministrationOptions.FromConfiguration(configuration)), clock ?? TimeProvider.System,
            NullLogger<TelegramWebhookMonitor>.Instance);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 11, 27, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class BotApi : HttpMessageHandler
    {
        public string Url { get; set; } = CorrectUrl;
        public int Pending { get; set; }
        public long? ErrorDate { get; set; }
        public string[] AllowedUpdates { get; set; } = [];
        public bool StatusCheckUnavailable { get; set; }
        public bool AlertSendUnavailable { get; set; }
        public int RateLimitedSends { get; set; }
        public List<string> Messages { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/getWebhookInfo", StringComparison.OrdinalIgnoreCase))
            {
                if (StatusCheckUnavailable)
                    return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(JsonSerializer.Serialize(new { ok = true, result = new
                    { url = Url, has_custom_certificate = false, pending_update_count = Pending, last_error_date = ErrorDate, allowed_updates = AllowedUpdates } }))
                };
            }

            Assert.EndsWith("/sendMessage", request.RequestUri.AbsolutePath, StringComparison.OrdinalIgnoreCase);
            var body = await request.Content!.ReadAsStringAsync(ct);
            Messages.Add(body);
            if (AlertSendUnavailable)
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            if (Messages.Count <= RateLimitedSends)
                return new HttpResponseMessage(HttpStatusCode.TooManyRequests)
                {
                    Content = new StringContent("""{"ok":false,"error_code":429,"description":"Too Many Requests","parameters":{"retry_after":120}}""")
                };
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"ok":true,"result":{"message_id":1,"date":1795737600,"chat":{"id":812345,"type":"private"}}}""")
            };
        }
    }
}
