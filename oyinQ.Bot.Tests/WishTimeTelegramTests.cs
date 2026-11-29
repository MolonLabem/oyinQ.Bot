using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using oyinQ.Bot.Common.Options;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Collections;
using oyinQ.Bot.Features.Communities;
using oyinQ.Bot.Features.Gatherings;
using oyinQ.Bot.Integrations.Telegram;
using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;

namespace oyinQ.Bot.Tests;

public sealed class WishTimeTelegramTests
{
    [Fact]
    public async Task PollOnlyAnnouncesEnoughVotesForASingleFutureOption()
    {
        await using var f = new PlanningFixture();
        var (proposal, _, _, _) = await Setup(f);
        WishTimeTelegramMessage Render() => WishTimeTelegramMessage.Build(proposal, true, "UTC", f.Clock.Now, "test_bot", null);
        proposal.Votes.AddRange([new() { Slot = 0, ParticipantId = 1 }, new() { Slot = 1, ParticipantId = 2 }]);
        Assert.Contains("Выбираем время для партии.", Render().HtmlText);
        var extra = new WishTimeVote { Slot = 0, ParticipantId = 2 };
        proposal.Votes.Add(extra);
        var enough = Render();
        Assert.Contains("Организатор уже может создать сбор.", enough.HtmlText);
        Assert.EndsWith("2/2", enough.Keyboard!.InlineKeyboard.First().Single().Text);
        proposal.Votes.Remove(extra);
        Assert.DoesNotContain("Организатор уже может создать сбор.", Render().HtmlText);
        proposal.Votes.Add(extra);
        f.Clock.Now = proposal.Slots[0];
        Assert.Contains("Выбираем время для партии.", Render().HtmlText);
        proposal.GatheringId = Guid.NewGuid();
        var linked = new GameGathering { Status = GatheringStatus.Full, StartsAtUtc = proposal.Slots[1] };
        var converted = WishTimeTelegramMessage.Build(proposal, true, "UTC", f.Clock.Now, "test_bot", linked);
        Assert.Equal("Перейти к записи", Assert.Single(Assert.Single(converted.Keyboard!.InlineKeyboard)).Text);
    }

    [Fact]
    public async Task ConvertingAnAnnouncedProposalReplacesVoteButtonsWithTheGatheringLink()
    {
        await using var f = new PlanningFixture();
        var (proposal, publisher, _, wire) = await Setup(f);
        var club = (await f.Db.OyinQCommunities.SingleAsync()).ToBotCommunity();
        var service = new WishTimeProposalService(f.Db, f.Clock);
        await publisher.PublishAsync(club.Key, proposal.Id, default);
        await service.UpdateAsync(club, f.Other.Id, 42, proposal.Id, false, [1], default);
        var management = new GatheringManagementService(f.Db, new(f.Db, new WishlistRecruitmentTests.WishBgg()),
            new(f.Db, f.Clock), new(f.Db, new(f.Db, f.Clock)), f.Clock);
        var gathering = await management.CreateAsync(club, new(f.Me.TelegramUserId, null, "Игрок"),
            new(club.Key, "demand", 42, [], proposal.Slots[1], 2, 3, 4, null, false, ProposalId: proposal.Id), default);
        await publisher.PublishAsync(club.Key, proposal.Id, default);
        var edit = Assert.Single(wire.Bodies("editMessageText"));
        Assert.Equal(71, edit.GetProperty("message_id").GetInt32());
        Assert.Equal(nameof(ParseMode.Html), edit.GetProperty("parse_mode").GetString());
        var convertedText = edit.GetProperty("text").GetString()!;
        Assert.Equal($"<b>🎲 Игра</b>\nСбор создан.\n\n📅 {GatheringPresentationService.FormatLocalDateTime(gathering.StartsAtUtc, club.TimeZoneId)}", convertedText);
        var action = Assert.Single(edit.GetProperty("reply_markup").GetProperty("inline_keyboard").EnumerateArray())[0];
        Assert.Equal("Перейти к записи", action.GetProperty("text").GetString());
        Assert.Contains(MiniAppStartParameter.ForGathering(club.Key, gathering.PublicId), action.GetProperty("url").GetString());
        Assert.Empty(await f.Db.GameGatheringParticipants.ToListAsync());
        Assert.Single(await f.Db.Notifications.Where(n => n.Kind == NotificationKind.WishTimeGathering
            && n.ParticipantId == f.Other.Id && n.GatheringPublicId == gathering.PublicId).ToListAsync());
        Assert.Single(wire.Bodies("sendMessage"));
    }

    [Fact]
    public async Task GroupButtonsShareVotesWithMiniAppAndOnlyEditTheOriginalMessage()
    {
        await using var f = new PlanningFixture();
        var (proposal, publisher, bot, wire) = await Setup(f);
        proposal.AutoEnrollVoters = true;
        var snapshot = ClubCollectionSerializer.Deserialize(proposal.SnapshotJson).Games.Single();
        proposal.SnapshotJson = ClubCollectionSerializer.Serialize(new(2, [snapshot with {
            Name = "Игра <&>", MinPlayTimeMinutes = 90, MaxPlayTimeMinutes = 120 }]));
        proposal.Comment = "Вход <со двора> — звоните.";
        await f.Db.SaveChangesAsync();
        using var signal = new WishTimePublicationSignal();
        var service = new WishTimeProposalService(f.Db, f.Clock, signal);
        var membership = new Membership();
        var club = (await f.Db.OyinQCommunities.SingleAsync()).ToBotCommunity();
        var handler = new TelegramUpdateHandler(f.Db, bot, null!, new(new CommunityStore(f.Db), membership),
            null!, null!, null!, null!, null!, null!, null!, NullLogger<TelegramUpdateHandler>.Instance, service, null!);
        await publisher.PublishAsync("club", proposal.Id, default);
        var original = Assert.Single(wire.Bodies("sendMessage"));
        Assert.Equal(77, original.GetProperty("message_thread_id").GetInt32());
        Assert.Equal(nameof(ParseMode.Html), original.GetProperty("parse_mode").GetString());
        var html = original.GetProperty("text").GetString()!;
        var message = System.Xml.Linq.XElement.Parse("<root>" + html + "</root>");
        Assert.Equal("🎲 Игра <&>", Assert.Single(message.Elements()).Value);
        Assert.StartsWith("<b>🎲 Игра &lt;&amp;&gt;</b>\nВыбираем время для партии.", html);
        Assert.Contains("Минимум голосов на вариант:\u00a02", message.Value);
        Assert.Contains("Длительность: 90–\u2060120\u00a0мин", message.Value);
        Assert.Contains(proposal.Comment, message.Value);
        Assert.Contains("автоматически займёте место за столом или в очереди", message.Value);
        var buttons = original.GetProperty("reply_markup").GetProperty("inline_keyboard");
        var firstOption = buttons[0][0].GetProperty("text").GetString()!;
        Assert.Matches(@"^сб, 05/09/2026 \d{2}:\d{2} · 0/2$", firstOption);
        Assert.Equal("Открыть голосование", buttons[2][0].GetProperty("text").GetString());
        var payload = buttons[0][0].GetProperty("callback_data").GetString()!;
        Assert.True(WishTimeTelegramMessage.Parse(payload, out var id, out var slot, out var acceptsEnrollment));
        Assert.True(acceptsEnrollment);
        Assert.Equal(proposal.Id, id);
        Assert.Equal(0, slot);
        var details = MiniAppStartParameter.Parse("/start " + new Uri(buttons[2][0].GetProperty("url").GetString()!).Query.Split('=')[1]);
        Assert.Equal(proposal.Id, details!.ProposalId);
        var callback = new CallbackQuery { Id = "first", Data = payload, From = new User { Id = f.Other.TelegramUserId, FirstName = "Игрок" },
            Message = new Message { Id = 71, Chat = new Chat { Id = -1000000001001, Type = ChatType.Supergroup } } };
        async Task Click() => await handler.HandleAsync(new Update { CallbackQuery = callback }, default);
        callback.Data = $"wishvote:{id:N}:{slot}";
        await Click();
        Assert.Empty(f.Db.WishTimeVotes);
        callback.Data = payload;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var telegramWake = signal.WaitAsync(timeout.Token);
        await Click();
        Assert.True(await telegramWake);
        await publisher.PublishAsync("club", id, default);
        await Click();
        var voted = await service.GetAsync(club, f.Other.Id, id, default);
        Assert.Equal([1, 0], voted.Slots.Select(s => s.VoteCount));
        Assert.True(voted.Slots[0].Voted);
        Assert.Null(f.Other.PrivateChatStartedAt);
        var miniAppWake = signal.WaitAsync(timeout.Token);
        Assert.False(miniAppWake.IsCompleted);
        await service.UpdateAsync(club, f.Other.Id, proposal.BggId, id, false, [0, 1], default, acceptsEnrollment: true);
        Assert.True(await miniAppWake);
        await publisher.PublishAsync("club", id, default);
        var edits = wire.Bodies("editMessageText").ToArray();
        Assert.Equal(2, edits.Length);
        Assert.Equal(71, edits[0].GetProperty("message_id").GetInt32());
        var edit = edits[1];
        Assert.Equal(71, edit.GetProperty("message_id").GetInt32());
        Assert.Equal(nameof(ParseMode.Html), edit.GetProperty("parse_mode").GetString());
        Assert.Equal(html, edit.GetProperty("text").GetString());
        Assert.All(edit.GetProperty("reply_markup").GetProperty("inline_keyboard").EnumerateArray().Take(2),
            line => Assert.Contains("1/2", line[0].GetProperty("text").GetString()));
        callback.Id = "remove";
        await Click();
        callback.Id = "denied";
        membership.Allowed = false;
        await Click();
        membership.Allowed = true;
        callback.Message.Id++;
        await Click();
        Assert.Equal([0, 1], (await service.GetAsync(club, f.Other.Id, id, default)).Slots.Select(s => s.VoteCount));
        Assert.Equal(6, wire.Bodies("answerCallbackQuery").Count());

        f.Clock.Now = proposal.Slots[0];
        await publisher.PublishAsync("club", id, default);
        Assert.Equal(2, wire.Bodies("editMessageText").Last().GetProperty("reply_markup").GetProperty("inline_keyboard").GetArrayLength());
        f.Clock.Now = proposal.ExpiresAt;
        await publisher.PublishAsync("club", id, default);
        Assert.Contains("Все предложенные даты прошли", wire.Bodies("editMessageText").Last().GetProperty("text").GetString());
        Assert.Null(proposal.NextSlotExpiryAt);
        Assert.Single(wire.Bodies("sendMessage"));
    }

    [Theory]
    [InlineData("AgAAAEcAAAAX_P__Q7AAAAAAAAA", -1000000001001L, 71, true)]
    [InlineData("AgAAAIWhL03_____RwAAAEOwAAAAAAAA", -1003000000123L, 71, true)]
    [InlineData("AgAAAEDiAQAAAAAARwAAAEOwAAAAAAAA", -1001L, 71, true)]
    [InlineData("AgAAAEHiAQAAAAAARwAAAEOwAAAAAAAA", -1001L, 71, false)]
    [InlineData("AgAAABf8________RwAAAEOwAAAAAAAA", -1000000001002L, 71, false)]
    [InlineData("AgAAABf8________RwAAAEOwAAAAAAAA", -1000000001001L, 72, false)]
    [InlineData("AgAAABf8________RwAAAEOwAAAAAAAA", -1001L, 71, false)]
    [InlineData("not-an-inline-message-id", -1001L, 71, false)]
    public void InlineCallbackMustMatchThePublishedMessageBoxAndNumber(string address, long chat, int number, bool matches)
    {
        var callback = new CallbackQuery { Id = "match", InlineMessageId = address };
        Assert.Equal(matches, TelegramPublicationMessage.Match(callback, chat, number, 123456) != null);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InaccessiblePollAcceptsMembersAndKeepsEditingTheSameInlineMessage(bool voteDuringOldEdit)
    {
        await using var f = new PlanningFixture();
        var (proposal, publisher, bot, wire) = await Setup(f);
        await publisher.PublishAsync("club", proposal.Id, default);
        var data = wire.Bodies("sendMessage").Single().GetProperty("reply_markup")
            .GetProperty("inline_keyboard")[0][0].GetProperty("callback_data").GetString();
        var service = new WishTimeProposalService(f.Db, f.Clock);
        var membership = new Membership { Allowed = false };
        var handler = new TelegramUpdateHandler(f.Db, bot, null!, new(new CommunityStore(f.Db), membership),
            null!, null!, null!, null!, null!, null!, null!, NullLogger<TelegramUpdateHandler>.Instance, service, null!);
        const string address = "AgAAABf8________RwAAAEOwAAAAAAAA";
        var click = new CallbackQuery { From = new User { Id = f.Other.TelegramUserId, FirstName = "Игрок" },
            Id = "vote", InlineMessageId = address, Data = data };
        Task Press() => handler.HandleAsync(new Update { CallbackQuery = click }, default);
        await Press();
        membership.Allowed = true;
        click.InlineMessageId = "AgAAABf8________SAAAAEOwAAAAAAAA"; // Different message in this club.
        await Press();
        Assert.All(wire.Bodies("answerCallbackQuery"), r => Assert.True(r.GetProperty("show_alert").GetBoolean()));
        Assert.Empty(f.Db.WishTimeVotes);
        Assert.Null((await f.Db.WishTimeProposals.AsNoTracking().SingleAsync()).TelegramInlineMessageId);

        // A previously rejected edit by chat/message ID can now use the verified inline address.
        WishTimePublication.Request(proposal);
        await f.Db.SaveChangesAsync();
        wire.RejectChatEdit = true;
        click.InlineMessageId = address;
        if (voteDuringOldEdit) wire.BeforeChatEditRejection = Press;
        await publisher.PublishAsync("club", proposal.Id, default);
        if (!voteDuringOldEdit)
        {
            Assert.Equal(GatheringPublicationStatus.Failed, proposal.PublicationStatus);
            await Press();
        }
        await Press(); // Telegram redelivered the same callback.
        Assert.Single(f.Db.WishTimeVotes);
        Assert.Equal("Время отмечено.", wire.Bodies("answerCallbackQuery").Last().GetProperty("text").GetString());
        f.Db.ChangeTracker.Clear();
        await publisher.PublishAsync("club", proposal.Id, default);
        var club = (await f.Db.OyinQCommunities.SingleAsync()).ToBotCommunity();
        var miniApp = await service.GetAsync(club, f.Other.Id, proposal.Id, default);
        Assert.True(miniApp.Slots[0].Voted);
        await service.UpdateAsync(club, f.Other.Id, proposal.BggId, proposal.Id, false, [0, 1], default);
        await publisher.PublishAsync("club", proposal.Id, default);
        click.Id = "remove";
        await Press();
        Assert.Equal("Голос снят.", wire.Bodies("answerCallbackQuery").Last().GetProperty("text").GetString());
        await publisher.PublishAsync("club", proposal.Id, default);
        var edits = wire.Bodies("editMessageText").Skip(1).ToArray();
        Assert.Equal(3, edits.Length);
        Assert.All(edits, edit =>
        {
            Assert.Equal(address, edit.GetProperty("inline_message_id").GetString());
            Assert.False(edit.TryGetProperty("chat_id", out _));
            Assert.False(edit.TryGetProperty("message_id", out _));
        });
        string[] Counts(JsonElement edit) => edit.GetProperty("reply_markup").GetProperty("inline_keyboard")
            .EnumerateArray().Take(2).Select(row => row[0].GetProperty("text").GetString()!.Split(' ').Last()).ToArray();
        Assert.Equal(["1/2", "0/2"], Counts(edits[0]));
        Assert.Equal(["1/2", "1/2"], Counts(edits[1]));
        Assert.Equal(["0/2", "1/2"], Counts(edits[2]));
        f.Clock.Now = proposal.ExpiresAt;
        click.Id = "expired";
        await Press();
        Assert.True(wire.Bodies("answerCallbackQuery").Last().GetProperty("show_alert").GetBoolean());
        await publisher.PublishAsync("club", proposal.Id, default);
        Assert.Equal(address, wire.Bodies("editMessageText").Last().GetProperty("inline_message_id").GetString());
        Assert.Single(wire.Bodies("sendMessage"));
    }

    [Theory]
    [InlineData(false, GatheringPublicationStatus.Failed)]
    [InlineData(true, GatheringPublicationStatus.DeliveryUnknown)]
    public async Task RecoveryOnlyRetriesADefinitiveTelegramRejection(bool lostReceipt, GatheringPublicationStatus expected)
    {
        await using var f = new PlanningFixture();
        var (proposal, publisher, _, wire) = await Setup(f);
        wire.SendFault = lostReceipt ? 500 : 403;
        await publisher.PublishAsync("club", proposal.Id, default);
        Assert.Equal(expected, proposal.PublicationStatus);
        WishTimePublication.Request(proposal);
        await f.Db.SaveChangesAsync();
        wire.SendFault = null;
        await publisher.PublishAsync("club", proposal.Id, default);
        Assert.Single(wire.Bodies("sendMessage"));
        if (lostReceipt) Assert.Throws<InvalidOperationException>(() => WishTimePublication.Retry(proposal));
        else
        {
            WishTimePublication.Retry(proposal);
            await f.Db.SaveChangesAsync();
            await publisher.PublishAsync("club", proposal.Id, default);
            Assert.Equal(GatheringPublicationStatus.Published, proposal.PublicationStatus);
        }
    }

    [Fact]
    public async Task AlreadyPublishedButtonsFollowClubTimeZoneAndArchival()
    {
        await using var f = new PlanningFixture();
        var (proposal, publisher, _, wire) = await Setup(f);
        var community = await f.Db.OyinQCommunities.SingleAsync();
        await publisher.PublishAsync("club", proposal.Id, default);
        community.TimeZoneId = "UTC";
        await WishTimePublication.RefreshClubAsync(f.Db, "club", true, f.Clock.Now, default);
        await f.Db.SaveChangesAsync();
        await publisher.PublishAsync("club", proposal.Id, default);
        var keyboard = Assert.Single(wire.Bodies("editMessageText")).GetProperty("reply_markup").GetProperty("inline_keyboard");
        Assert.Contains("08:00", keyboard[0][0].GetProperty("text").GetString());
        community.IsActive = false;
        await WishTimePublication.RefreshClubAsync(f.Db, "club", false, f.Clock.Now, default);
        await f.Db.SaveChangesAsync();
        await publisher.PublishAsync("club", proposal.Id, default);
        Assert.Contains("закрыто", wire.Bodies("editMessageText").Last().GetProperty("text").GetString());
        Assert.Single(wire.Bodies("sendMessage"));
    }

    private static async Task<(WishTimeProposal, WishTimePublication, TelegramBotClient, BotApi)> Setup(PlanningFixture f)
    {
        var club = f.Gathering("club", f.Clock.Now.AddDays(3)).Community;
        club.TelegramChatId = -1000000001001;
        club.PostingMessageThreadId = 77;
        f.Db.KnownTelegramChats.Add(new() { TelegramChatId = -1000000001001, IsForum = true });
        var proposal = new WishTimeProposal { BggId = 42, HostId = f.Me.Id, CommunityKey = "club",
            CreatedAt = f.Clock.Now, ExpiresAt = f.Clock.Now.AddDays(2), Slots = [f.Clock.Now.AddDays(1), f.Clock.Now.AddDays(2)],
            SnapshotJson = ClubCollectionSerializer.Serialize(new(2, [new(42, "Игра", null, null, 1, 5, null, [])])),
            MinimumPlayers = 2, PublicationStatus = GatheringPublicationStatus.Pending, PublicationRevision = 1 };
        f.Db.Add(proposal);
        await f.Db.SaveChangesAsync();
        var wire = new BotApi();
        var bot = new TelegramBotClient("123456:local_test", new HttpClient(wire));
        var groups = new TelegramGroupMessageSender(f.Db, bot, Options.Create(new AdministrationOptions()),
            new(f.Db, f.Clock), f.Clock, NullLogger<TelegramGroupMessageSender>.Instance);
        return (proposal, new(f.Db, groups, bot, f.Clock, NullLogger<WishTimePublication>.Instance), bot, wire);
    }

    private sealed class Membership : ICommunityMembershipVerifier
    {
        public bool Allowed = true;
        public Task<bool> IsMemberAsync(long chat, long user, CancellationToken ct) => Task.FromResult(Allowed && chat == -1000000001001);
    }

    private sealed class BotApi : HttpMessageHandler
    {
        private readonly List<(string Method, JsonElement Body)> requests = [];
        public int? SendFault;
        public bool RejectChatEdit;
        public Func<Task>? BeforeChatEditRejection;
        public IEnumerable<JsonElement> Bodies(string method) => requests.Where(r => r.Method == method).Select(r => r.Body);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var method = request.RequestUri!.Segments.Last();
            var json = request.Content is null ? "{}" : await request.Content.ReadAsStringAsync(ct);
            requests.Add((method, JsonSerializer.Deserialize<JsonElement>(json.Length == 0 ? "{}" : json)));
            if (method == "sendMessage" && SendFault is { } code)
                return Reply((HttpStatusCode)code, JsonSerializer.Serialize(new { ok = false, error_code = code, description = "mock error" }));
            if (method == "editMessageText" && RejectChatEdit && requests[^1].Body.TryGetProperty("chat_id", out _))
            {
                if (BeforeChatEditRejection != null) await BeforeChatEditRejection();
                return Reply(HttpStatusCode.BadRequest, """{"ok":false,"error_code":400,"description":"message to edit not found"}""");
            }
            var result = method switch
            {
                "getMe" => """{"id":123456,"is_bot":true,"first_name":"OyinQ","username":"test_bot"}""",
                "answerCallbackQuery" => "true",
                "editMessageText" when requests[^1].Body.TryGetProperty("inline_message_id", out _) => "true",
                "sendMessage" or "editMessageText" => """{"message_id":71,"chat":{"id":-1000000001001,"type":"supergroup"},"date":1720000000}""",
                _ => throw new InvalidOperationException(method)
            };
            return Reply(HttpStatusCode.OK, "{\"ok\":true,\"result\":" + result + "}");
        }

        private static HttpResponseMessage Reply(HttpStatusCode status, string json) => new(status)
        { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }
}
