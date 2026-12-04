using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.EntityFrameworkCore;
using oyinQ.Bot.Features.Communities;
using oyinQ.Bot.Common.Options;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Gatherings;
using oyinQ.Bot.Integrations.Telegram;
using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;

namespace oyinQ.Bot.Tests;

public sealed class GatheringTelegramPublisherTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task NewAnnouncementUsesPhotoCaptionOrTextWithSameGatheringButton(bool hasImage, bool rejectsImage)
    {
        var handler = new RecordingHandler((method, _) => rejectsImage && method == "sendPhoto"
            ? Error("Bad Request: failed to get HTTP URL content") : null);
        var bot = new TelegramBotClient("123456:abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNO", new HttpClient(handler));
        var publisher = new GatheringTelegramPublisher(new RecordingGroupSender(bot), bot, new(), NullLogger<GatheringTelegramPublisher>.Instance);
        var gathering = Gathering();
        gathering.MaximumPlayers = 20;
        gathering.Guests = Enumerable.Range(1, 18).Select(i => new GameGatheringGuest
            { DisplayName = $"{i}. {new string('я', 70)}", Id = i }).ToList();
        if (hasImage)
        {
            var game = GatheringGameSnapshotSerializer.Deserialize(gathering.GameSnapshotJson);
            gathering.GameSnapshotJson = GatheringGameSnapshotSerializer.Serialize(game with { ImageUrl = "https://images.example/table.jpg" });
        }
        var send = await publisher.PrepareNewAsync(gathering, new("club", "Клуб", -1001, BotMode.Club, "UTC"), default, "Игра <&>.");
        await send(default);

        var sends = handler.Methods.Zip(handler.Bodies).Where(x => x.First.StartsWith("send")).ToArray();
        var expected = new List<string>();
        if (hasImage) expected.Add("sendPhoto");
        if (!hasImage || rejectsImage) expected.Add("sendMessage");
        Assert.Equal(expected, sends.Select(x => x.First));
        foreach (var (method, body) in sends)
        {
            using var payload = JsonDocument.Parse(body);
            var photo = method == "sendPhoto";
            var html = payload.RootElement.GetProperty(photo ? "caption" : "text").GetString()!;
            Assert.InRange(GatheringPresentationServiceTests.Visible(html).Length, photo ? 1 : 1025, photo ? 1024 : 4096);
            Assert.Contains("<b>Об игре</b>\n<blockquote expandable>Игра &lt;&amp;&gt;.</blockquote>", html);
            Assert.Contains("👥 19/20:", html);
            if (photo) Assert.Equal("https://images.example/table.jpg", payload.RootElement.GetProperty("photo").GetString());
            AssertSignupButtons(body, gathering.PublicId, "Записаться");
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task OldLargeGatheringWithGuestsEditsOriginalPhotoOrTextWithinItsOwnLimit(bool textMessage, bool cancelled)
    {
        var handler = new RecordingHandler((method, _) => textMessage && method == "editMessageCaption"
            ? Error("Bad Request: there is no caption in the message to edit") : null);
        var gathering = Gathering();
        gathering.CreatedAt = DateTimeOffset.UtcNow.AddDays(-14);
        gathering.Description = "Новое описание " + new string('я', 200);
        gathering.MaximumPlayers = 12;
        gathering.DesiredPlayers = 10;
        gathering.Status = cancelled ? GatheringStatus.Cancelled : GatheringStatus.Ready;
        gathering.CancellationReason = cancelled ? "Не набралось достаточно участников " + new string('я', 460) : null;
        gathering.OrganizerParticipant.DisplayName = new string('О', 160);
        var snapshot = GatheringGameSnapshotSerializer.Deserialize(gathering.GameSnapshotJson);
        gathering.GameSnapshotJson = GatheringGameSnapshotSerializer.Serialize(snapshot with
        {
            Name = new string('И', 300), ImageUrl = "https://example.com/game.jpg"
        });
        for (var i = 0; i < 8; i++)
            gathering.Participants.Add(new GameGatheringParticipant
            {
                Id = i + 1, Status = GatheringParticipationStatus.Confirmed,
                Participant = new Participant { TelegramUserId = i + 1, DisplayName = new string('Я', 100) + "<&> 🎲" }
            });
        gathering.Guests.Add(new GameGatheringGuest { DisplayName = new string('Г', 80) });
        for (var i = 0; i < 10; i++)
            gathering.Expansions.Add(new GameGatheringExpansion { Name = new string('Д', 100), BggId = i + 2 });

        await Publisher(handler).UpdateAsync(gathering,
            new BotCommunity("club", "Клуб", -1001, BotMode.Club, "UTC"), default);

        using var body = JsonDocument.Parse(handler.Bodies.Last());
        var html = body.RootElement.GetProperty(textMessage ? "text" : "caption").GetString()!;
        var visible = GatheringPresentationServiceTests.Visible(html);
        Assert.InRange(visible.Length, textMessage ? 1025 : 1, textMessage ? 4096 : 1024);
        Assert.Contains("Новое описание", visible);
        Assert.Contains("👥 10/12:", visible);
        if (!textMessage) Assert.Matches(@"👥 10/12: .+, ещё \d+\n", visible);
        Assert.Contains("Дополнений: 10 · список в сборе", visible);
        var state = cancelled ? "❌ Сбор отменён" : "🟢 Состав набран, есть ещё 2 места";
        Assert.Contains($"\n\n<b>{state}</b>", html);
        if (cancelled) Assert.Contains("Не набралось достаточно участников", visible);
        Assert.Equal(777, body.RootElement.GetProperty("message_id").GetInt32());
        Assert.Equal("HTML", body.RootElement.GetProperty("parse_mode").GetString(), ignoreCase: true);
        if (cancelled) Assert.Equal("Открыть сбор", Assert.Single(KeyboardButtons(handler.Bodies.Last())).Text);
        else AssertSignupButtons(handler.Bodies.Last(), gathering.PublicId, "Записаться");
        Assert.DoesNotContain(handler.Methods, x => x.StartsWith("send", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void HtmlMarkupLengthDoesNotPrematurelyHideRoster()
    {
        var gathering = Gathering();
        for (var i = 0; i < 4; i++)
            gathering.Participants.Add(new GameGatheringParticipant
            {
                Status = GatheringParticipationStatus.Confirmed,
                Participant = new Participant { TelegramUserId = 1234567890 + i, DisplayName = "Игрок <&> " + new string('&', 60) }
            });
        var html = new GatheringPresentationService().BuildTelegramAnnouncement(gathering,
            new BotCommunity("club", "Клуб", -1001, BotMode.Club, "UTC")).HtmlCaption;
        Assert.True(html.Length > 1024);
        Assert.True(System.Xml.Linq.XElement.Parse("<root>" + html + "</root>").Value.Length <= 1024);
        Assert.DoesNotContain("Состав и дополнения", html);
        Assert.Contains("tg://user?id=1234567893", html);
    }

    [Fact]
    public async Task UpdateEditsOriginalMessageWithoutResolvingOrRepostingDestination()
    {
        var handler = new RecordingHandler();
        var bot = new TelegramBotClient("123456:abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNO",
            new HttpClient(handler));
        var newMessages = new RejectingGroupSender();
        var publisher = new GatheringTelegramPublisher(newMessages, bot,
            new GatheringPresentationService(), NullLogger<GatheringTelegramPublisher>.Instance);
        var gathering = Gathering();

        await publisher.UpdateAsync(gathering,
            new BotCommunity("club", "Клуб", -1001, BotMode.Club, "UTC"), default);

        Assert.Equal(0, newMessages.Attempts);
        Assert.Contains(handler.Methods, method => method == "getMe");
        Assert.Contains(handler.Methods, method => method == "editMessageCaption");
        Assert.DoesNotContain(handler.Methods, method => method.StartsWith("send", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("\"chat_id\":-1001", handler.Bodies.Last());
        Assert.Contains("\"message_id\":777", handler.Bodies.Last());
        AssertSignupButtons(handler.Bodies.Last(), gathering.PublicId, "Записаться");
        Assert.DoesNotContain("boardgamegeek.com", handler.Bodies.Last());
        Assert.DoesNotContain("c-1-club", handler.Bodies.Last());
    }

    [Fact]
    public async Task MissingBggId_StillAllowsDirectSignup()
    {
        var handler = new RecordingHandler();
        var bot = new TelegramBotClient("123456:abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNO",
            new HttpClient(handler));
        var publisher = new GatheringTelegramPublisher(new RejectingGroupSender(), bot,
            new GatheringPresentationService(), NullLogger<GatheringTelegramPublisher>.Instance);
        var gathering = Gathering();
        var snapshot = GatheringGameSnapshotSerializer.Deserialize(gathering.GameSnapshotJson);
        gathering.GameSnapshotJson = GatheringGameSnapshotSerializer.Serialize(snapshot with { BggId = null });

        await publisher.UpdateAsync(gathering,
            new BotCommunity("club", "Клуб", -1001, BotMode.Club, "UTC"), default);

        AssertSignupButtons(handler.Bodies.Last(), gathering.PublicId, "Записаться");
        Assert.DoesNotContain("boardgamegeek.com", handler.Bodies.Last());
    }

    [Fact]
    public async Task UnchangedPhotoCaption_IsSuccessfulWithoutTextFallback()
    {
        var handler = new RecordingHandler((method, _) => method == "editMessageCaption"
            ? Error("Bad Request: message is not modified")
            : null);
        var publisher = Publisher(handler);

        await publisher.UpdateAsync(Gathering(),
            new BotCommunity("club", "Клуб", -1001, BotMode.Club, "UTC"), default);

        Assert.Equal(1, handler.Methods.Count(method => method == "editMessageCaption"));
        Assert.DoesNotContain("editMessageText", handler.Methods);
    }

    [Fact]
    public async Task TextAnnouncement_FallsBackOnlyWhenCaptionIsUnavailable()
    {
        var handler = new RecordingHandler((method, _) => method == "editMessageCaption"
            ? Error("Bad Request: there is no caption in the message to edit")
            : null);
        var publisher = Publisher(handler);

        await publisher.UpdateAsync(Gathering(),
            new BotCommunity("club", "Клуб", -1001, BotMode.Club, "UTC"), default);

        Assert.Contains("editMessageCaption", handler.Methods);
        Assert.Contains("editMessageText", handler.Methods);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ChatSignupChecksOriginMembershipAndCapacityAndEditsTheOriginal(bool inline, bool camp)
    {
        await using var f = new PlanningFixture();
        var key = camp ? "camp" : "club";
        if (camp)
        {
            var binding = new OyinQCommunity { Key = key, Name = "Кэмп", Mode = BotMode.Camp, TimeZoneId = "UTC", IsActive = true };
            f.Db.Camps.Add(new() { BotChat = binding, Status = CampStatus.Active,
                StartsAtUtc = f.Clock.Now, EndsAtUtc = f.Clock.Now.AddDays(3) });
        }
        var g = f.Gathering(key, f.Clock.Now.AddHours(3));
        const long chat = -1000000001001;
        g.Community.TelegramChatId = chat;
        g.TelegramChatId = chat;
        g.TelegramMessageId = 71;
        g.MaximumPlayers = 3;
        g.Guests.Add(new GameGatheringGuest { DisplayName = "Гость" });
        g.PublicationStatus = GatheringPublicationStatus.Published;
        await f.Db.SaveChangesAsync();
        var membership = new SignupMembership(chat);
        var service = new GatheringService(f.Db, new(f.Db, f.Clock));
        var http = new RecordingHandler((method, _) => method == "editMessageCaption"
            ? Error("Bad Request: there is no caption in the message to edit") : null);
        var bot = new TelegramBotClient("123456:local_test", new HttpClient(http));
        var store = new CommunityStore(f.Db);
        var resolver = new CommunityContextResolver(store, membership);
        var publisher = new GatheringTelegramPublisher(new RejectingGroupSender(), bot, new(),
            NullLogger<GatheringTelegramPublisher>.Instance, clock: f.Clock);
        using var signal = new GatheringPublicationSignal();
        var publication = new GatheringPublicationService(f.Db, store, publisher, f.Clock,
            NullLogger<GatheringPublicationService>.Instance, signal: signal);
        var signup = new GatheringTelegramSignup(f.Db, bot, resolver, new(f.Db, f.Clock), service, publication, f.Clock,
            NullLogger<GatheringTelegramSignup>.Instance);
        var handler = new TelegramUpdateHandler(f.Db, bot, null!, resolver, null!, null!, null!, null!, null!, null!, null!,
            NullLogger<TelegramUpdateHandler>.Instance, null!, signup);
        var click = new CallbackQuery { From = new User { Id = f.Other.TelegramUserId, FirstName = "Игрок" },
            Id = "join", Data = GatheringTelegramSignup.Payload(g.PublicId) };
        const string address = "AgAAABf8________RwAAAEOwAAAAAAAA";
        if (inline) click.InlineMessageId = "AgAAABf8________SAAAAEOwAAAAAAAA";
        else click.Message = new Message { Chat = new Chat { Id = chat, Type = ChatType.Supergroup }, Id = 72 };
        Task Press() => handler.HandleAsync(new Update { CallbackQuery = click }, default);
        string ReplyText()
        {
            using var reply = JsonDocument.Parse(http.Methods.Zip(http.Bodies).Last(x => x.First == "answerCallbackQuery").Second);
            return reply.RootElement.GetProperty("text").GetString()!;
        }
        await Press();
        Assert.Equal("Это объявление недоступно.", ReplyText());
        if (inline) click.InlineMessageId = address;
        else click.Message!.Id = 71;
        membership.Allowed = false;
        await Press();
        Assert.Empty(f.Db.GameGatheringParticipants);
        Assert.Empty(f.Db.TelegramParticipationCallbacks);
        membership.Allowed = true;
        if (camp)
        {
            await Press();
            Assert.Contains("регистрацию в кэмпе", ReplyText());
            var day = CommunityTime.LocalDate(g.StartsAtUtc, "UTC");
            var registration = new CampRegistration { Participant = f.Other, Camp = g.Community.Camp!,
                City = "Алматы", NeedsAccommodation = false, SelectedDays = [new() { Date = day.AddDays(1) }] };
            f.Db.CampRegistrations.Add(registration);
            await f.Db.SaveChangesAsync();
            await Press();
            Assert.Contains("не отметили", ReplyText());
            registration.SelectedDays.Add(new() { Date = day });
            f.Db.CampRegistrations.Add(new() { Participant = new Participant { TelegramUserId = 12300003 },
                Camp = g.Community.Camp!, City = "Алматы", NeedsAccommodation = false, SelectedDays = [new() { Date = day }] });
            await f.Db.SaveChangesAsync();
        }
        var overlap = f.Gathering("other", g.StartsAtUtc);
        overlap.OrganizerParticipant = f.Other;
        await f.Db.SaveChangesAsync();
        await Press();
        Assert.Contains("подтвердить запись", ReplyText());
        Assert.Empty(f.Db.TelegramParticipationCallbacks);
        overlap.Status = GatheringStatus.Cancelled;
        await f.Db.SaveChangesAsync();
        await Press();
        Assert.Equal("Вы записаны на игру.", ReplyText());
        Assert.DoesNotContain("editMessageText", http.Methods);
        Assert.Equal(GatheringPublicationStatus.Pending, (await f.Db.GameGatherings.AsNoTracking()
            .SingleAsync(row => row.Id == g.Id)).PublicationStatus);
        using var wakeDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        Assert.True(await signal.WaitAsync(wakeDeadline.Token));
        Assert.True(await publication.PublishAsync(g.PublicId, default));
        var edit = http.Methods.Zip(http.Bodies).Last(x => x.First == "editMessageText").Second;
        AssertSignupButtons(edit, g.PublicId, "Встать в очередь", key);
        using (var doc = JsonDocument.Parse(edit))
        {
            if (inline) Assert.Equal(address, doc.RootElement.GetProperty("inline_message_id").GetString());
            else Assert.Equal(71, doc.RootElement.GetProperty("message_id").GetInt32());
        }
        Assert.True(http.Methods.IndexOf("answerCallbackQuery", 2) < http.Methods.IndexOf("editMessageText"));
        await Press();
        Assert.Single(await f.Db.TelegramParticipationCallbacks.ToArrayAsync());
        var previousUser = click.From;
        click.From = new User { Id = 12300003, FirstName = "Третий" };
        click.Id = "queue";
        await Press();
        Assert.StartsWith("Вы в очереди.", ReplyText());
        Assert.Equal(1, await f.Db.GameGatheringParticipants.CountAsync(p => p.Status == GatheringParticipationStatus.Waitlisted));
        await service.LeaveAsync(g.PublicId, key, previousUser.Id, f.Clock.Now, default);
        click.From = previousUser;
        click.Id = "join";
        await Press();
        Assert.StartsWith("Вы сняли запись.", ReplyText());
        Assert.Equal(GatheringParticipationStatus.Withdrawn, (await f.Db.GameGatheringParticipants
            .SingleAsync(p => p.ParticipantId == f.Other.Id)).Status);
        click.Id = "late";
        f.Clock.Now = g.StartsAtUtc;
        await Press();
        Assert.Equal("Запись в этот сбор закрыта.", ReplyText());
        Assert.DoesNotContain(http.Methods, method => method.StartsWith("send"));
    }

    private sealed class SignupMembership(long expectedChat) : ICommunityMembershipVerifier
    {
        public bool Allowed = true;
        public Task<bool> IsMemberAsync(long chat, long user, CancellationToken ct) => Task.FromResult(Allowed && chat == expectedChat);
    }

    private static void AssertSignupButtons(string body, Guid id, string label, string key = "club")
    {
        using var doc = JsonDocument.Parse(body);
        var row = Assert.Single(doc.RootElement.GetProperty("reply_markup").GetProperty("inline_keyboard").EnumerateArray());
        Assert.Equal(2, row.GetArrayLength());
        Assert.Equal(label, row[0].GetProperty("text").GetString());
        Assert.True(GatheringTelegramSignup.TryParse(row[0].GetProperty("callback_data").GetString(), out var target));
        Assert.Equal(id, target);
        Assert.Equal("Открыть сбор", row[1].GetProperty("text").GetString());
        Assert.Contains(MiniAppStartParameter.ForGathering(key, id), row[1].GetProperty("url").GetString());
    }

    private static GatheringTelegramPublisher Publisher(HttpMessageHandler handler)
    {
        var bot = new TelegramBotClient("123456:abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNO",
            new HttpClient(handler));
        return new GatheringTelegramPublisher(new RejectingGroupSender(), bot,
            new GatheringPresentationService(), NullLogger<GatheringTelegramPublisher>.Instance);
    }

    private static HttpResponseMessage Error(string description) => new(HttpStatusCode.BadRequest)
    {
        Content = new StringContent(
            JsonSerializer.Serialize(new { ok = false, error_code = 400, description }),
            Encoding.UTF8, "application/json")
    };

    private static GameGathering Gathering() => new()
    {
        PublicId = Guid.NewGuid(), CommunityKey = "club", TelegramChatId = -1001, TelegramMessageId = 777,
        StartsAtUtc = DateTimeOffset.UtcNow.AddDays(1), MinimumPlayers = 2, DesiredPlayers = 3,
        MaximumPlayers = 4, Status = GatheringStatus.Recruiting,
        GameSnapshotJson = GatheringGameSnapshotSerializer.Serialize(new GatheringGameSnapshot(
            GatheringGameSnapshot.CurrentVersion, 1, "Игра", null, null, 2, 4, null, [], "catalog", [])),
        OrganizerParticipant = new Participant { DisplayName = "Организатор" }
    };

    private static IReadOnlyList<(string Text, string? Url)> KeyboardButtons(string body)
    {
        using var document = JsonDocument.Parse(body);
        return document.RootElement.GetProperty("reply_markup").GetProperty("inline_keyboard")
            .EnumerateArray().SelectMany(row => row.EnumerateArray())
            .Select(button => (button.GetProperty("text").GetString()!,
                button.TryGetProperty("url", out var url) ? url.GetString() : null)).ToArray();
    }

    private sealed class RejectingGroupSender : ITelegramGroupMessageSender
    {
        public int Attempts { get; private set; }
        public Task<Message> SendMessageAsync(string key, string text, ParseMode mode, ReplyMarkup? markup,
            CancellationToken token) { Attempts++; throw new InvalidOperationException(); }
        public Task<Message> SendPhotoAsync(string key, InputFile photo, string caption, ParseMode mode,
            ReplyMarkup? markup, CancellationToken token) { Attempts++; throw new InvalidOperationException(); }
    }

    private sealed class RecordingGroupSender(ITelegramBotClient bot) : ITelegramGroupMessageSender
    {
        public Task<Message> SendMessageAsync(string key, string text, ParseMode mode, ReplyMarkup? markup, CancellationToken ct) =>
            bot.SendMessage(-1001, text, parseMode: mode, replyMarkup: markup, cancellationToken: ct);

        public Task<Message> SendPhotoAsync(string key, InputFile photo, string caption, ParseMode mode, ReplyMarkup? markup, CancellationToken ct) =>
            bot.SendPhoto(-1001, photo, caption: caption, parseMode: mode, replyMarkup: markup, cancellationToken: ct);
    }

    private sealed class RecordingHandler(
        Func<string, int, HttpResponseMessage?>? response = null) : HttpMessageHandler
    {
        public List<string> Methods { get; } = [];
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var method = request.RequestUri!.Segments.Last();
            Methods.Add(method);
            Bodies.Add(request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken));
            if (response?.Invoke(method, Methods.Count) is { } configured) return configured;
            if (method == "answerCallbackQuery" || Bodies[^1].Contains("\"inline_message_id\""))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"ok":true,"result":true}""") };
            var body = method == "getMe"
                ? "{\"ok\":true,\"result\":{\"id\":123456,\"is_bot\":true,\"first_name\":\"OyinQ\",\"username\":\"oyinq_test_bot\"}}"
                : "{\"ok\":true,\"result\":{\"message_id\":777,\"date\":0,\"chat\":{\"id\":-1001,\"type\":\"supergroup\"}}}";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
        }
    }
}
