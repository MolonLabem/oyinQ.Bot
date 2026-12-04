using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using oyinQ.Bot.Common.Options;
using oyinQ.Bot.Data;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Admin;
using oyinQ.Bot.Features.Communities;
using oyinQ.Bot.Features.Notifications;
using oyinQ.Bot.Integrations.Telegram;
using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;

namespace oyinQ.Bot.Tests;

public sealed class TelegramGroupTopicEntryTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RemovingBotDisconnectsAllBindingsUntilAConfirmedRejoin(bool wasKicked)
    {
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        const long chatId = -100456;
        var club = new OyinQCommunity { Key = "club", Name = "Клуб", TelegramChatId = chatId, Mode = BotMode.Club,
            ManagedMessageThreadId = 42, TimeZoneId = "UTC", IsActive = true };
        var camp = new OyinQCommunity { Key = "camp", Name = "Кэмп", TelegramChatId = chatId, Mode = BotMode.Camp,
            ManagedMessageThreadId = 43, TimeZoneId = "UTC", IsActive = true };
        var anotherCamp = new OyinQCommunity { Key = "another-camp", Name = "Другой кэмп", TelegramChatId = chatId,
            Mode = BotMode.Camp, ManagedMessageThreadId = 44, TimeZoneId = "UTC", IsActive = true };
        db.OyinQCommunities.AddRange(club, camp, anotherCamp);
        await db.SaveChangesAsync();
        using var transport = new UserInfoTransport();
        using var http = new HttpClient(transport);
        var bot = new TelegramBotClient("123456:local_test", http);
        var options = Options.Create(new AdministrationOptions { SuperAdminTelegramUserIds = new HashSet<long> { 77 } });
        var admin = new AdminAuthorizationService(db, null!, options, TimeProvider.System);
        var store = new CommunityStore(db);
        var sender = new TelegramGroupMessageSender(db, bot, options, new NotificationService(db, TimeProvider.System),
            TimeProvider.System, NullLogger<TelegramGroupMessageSender>.Instance);
        var handler = new TelegramUpdateHandler(db, bot, null!, null!, null!, admin,
            new PostingTopicService(db, null!, null!, TimeProvider.System), sender, null!, null!, null!,
            NullLogger<TelegramUpdateHandler>.Instance, null!, null!);
        var botUser = new User { Id = 123456, IsBot = true, FirstName = "Bot" };
        var administrator = new User { Id = 77, FirstName = "Администратор" };
        var chat = new Chat { Id = chatId, Type = ChatType.Supergroup, IsForum = true, Title = "Группа" };
        var joined = new ChatMemberMember { User = botUser };
        ChatMember removed = wasKicked ? new ChatMemberBanned { User = botUser } : new ChatMemberLeft { User = botUser };
        var eventTime = new DateTime(2026, 11, 29, 8, 0, 0, DateTimeKind.Utc);

        Update Membership(int updateId, DateTime date, ChatMember previous, ChatMember current) => new()
        {
            Id = updateId,
            MyChatMember = new ChatMemberUpdated { Chat = chat, From = administrator, Date = date,
                OldChatMember = previous, NewChatMember = current }
        };

        Assert.Equal(3, (await admin.GetAdminPanelChatsAsync(77, default)).Count);
        await handler.HandleAsync(Membership(101, eventTime, joined, removed), default);

        Assert.Empty(await admin.GetAdminPanelChatsAsync(77, default));
        Assert.False(await admin.CanAdministerCommunityAsync(77, "club", default));
        Assert.Empty(await store.ListActiveAsync(default));
        Assert.Null(await store.FindByKeyAsync("camp", default));
        await Assert.ThrowsAsync<TelegramGroupDestinationException>(() =>
            sender.PrepareMessageAsync("club", "Сбор", ParseMode.None, null, default));

        await handler.HandleAsync(Membership(100, eventTime, removed, joined), default);
        await handler.HandleAsync(new Update { Id = 99, Message = new Message
        {
            Id = 90, Chat = chat, Date = eventTime.AddSeconds(-1), Text = "Запоздавшее сообщение", From = administrator
        } }, default);
        Assert.False((await db.KnownTelegramChats.SingleAsync()).IsBotPresent);
        Assert.Empty(await admin.GetAdminPanelChatsAsync(77, default));
        Assert.Empty(transport.RequestPaths);

        // Telegram may pick a new update ID after a long idle period.
        await handler.HandleAsync(Membership(3, eventTime.AddDays(8), removed, joined), default);
        await handler.HandleAsync(Membership(101, eventTime, joined, removed), default);
        Assert.Equal(3, (await admin.GetAdminPanelChatsAsync(77, default)).Count);
        Assert.Equal(3, (await store.ListActiveAsync(default)).Count);
        Assert.Equal(42, club.ManagedMessageThreadId);
        Assert.Equal(43, camp.ManagedMessageThreadId);
        Assert.Equal(44, anotherCamp.ManagedMessageThreadId);
        Assert.Null(club.DeletedAt);
        Assert.Null(camp.DeletedAt);
    }

    [Theory]
    [InlineData(42, "club")]
    [InlineData(43, "camp")]
    [InlineData(44, "another-camp")]
    [InlineData(71, null)]
    [InlineData(null, null)]
    public async Task ForumEntryUsesOnlyTheBindingForTheIncomingTopic(int? threadId, string? expectedKey)
    {
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        const long chatId = -100456;
        db.OyinQCommunities.AddRange(
            new OyinQCommunity { Key = "club", Name = "Клуб", TelegramChatId = chatId, Mode = BotMode.Club,
                ManagedMessageThreadId = 42, TimeZoneId = "UTC", IsActive = true },
            new OyinQCommunity { Key = "camp", Name = "Кэмп", TelegramChatId = chatId, Mode = BotMode.Camp,
                ManagedMessageThreadId = 43, TimeZoneId = "UTC", IsActive = true },
            new OyinQCommunity { Key = "another-camp", Name = "Другой кэмп", TelegramChatId = chatId, Mode = BotMode.Camp,
                ManagedMessageThreadId = 44, TimeZoneId = "UTC", IsActive = true },
            new OyinQCommunity { Key = "archive", Name = "Архивный кэмп", TelegramChatId = chatId, Mode = BotMode.Camp,
                ManagedMessageThreadId = 44, TimeZoneId = "UTC", IsActive = false, TopicReleasedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        using var botTransport = new UserInfoTransport();
        using var http = new HttpClient(botTransport);
        var bot = new TelegramBotClient("123456:local_test", http);
        var routed = new RecordingGroupSender();
        var topics = new PostingTopicService(db, null!, null!, TimeProvider.System);
        var handler = new TelegramUpdateHandler(db, bot, null!, null!, null!, null!, topics, routed, null!, null!, null!,
            NullLogger<TelegramUpdateHandler>.Instance, null!, null!);

        await handler.HandleAsync(new Update { Message = new Message
        {
            Id = 123, Chat = new Chat { Id = chatId, Type = ChatType.Supergroup, IsForum = true, Title = "Группа" },
            MessageThreadId = threadId, IsTopicMessage = threadId.HasValue, Text = "/oiynq",
            From = new User { Id = 77, FirstName = "Организатор" }
        } }, default);

        if (expectedKey is null)
        {
            Assert.Empty(routed.Replies);
            Assert.EndsWith("/sendMessage", Assert.Single(botTransport.RequestPaths));
        }
        else
        {
            var reply = Assert.Single(routed.Replies);
            Assert.Equal(expectedKey, reply.Key);
            var button = Assert.Single(Assert.Single(reply.Markup.InlineKeyboard));
            Assert.Contains($"start=community-{expectedKey}", button.Url);
        }
    }

    private sealed class UserInfoTransport : HttpMessageHandler
    {
        public List<string> RequestPaths { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            RequestPaths.Add(request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {"ok":true,"result":{"id":123456,"is_bot":true,"first_name":"Bot","username":"RuntimeBot"}}
                    """, Encoding.UTF8, "application/json")
            });
        }
    }

    private sealed class RecordingGroupSender : ITelegramGroupMessageSender
    {
        public List<(string Key, InlineKeyboardMarkup Markup)> Replies { get; } = [];

        public Task<Message> SendMessageAsync(string communityKey, string text, ParseMode parseMode,
            ReplyMarkup? replyMarkup, CancellationToken cancellationToken)
        {
            Replies.Add((communityKey, Assert.IsType<InlineKeyboardMarkup>(replyMarkup)));
            return Task.FromResult(new Message());
        }

        public Task<Message> SendPhotoAsync(string communityKey, InputFile photo, string caption, ParseMode parseMode,
            ReplyMarkup? replyMarkup, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
