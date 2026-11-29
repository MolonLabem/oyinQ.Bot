using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using oyinQ.Bot.Common.Options;
using oyinQ.Bot.Data;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Admin;
using oyinQ.Bot.Integrations.Telegram;
using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;

namespace oyinQ.Bot.Tests;

public sealed class TelegramGroupTopicEntryTests
{
    [Theory]
    [InlineData(42, "club")]
    [InlineData(43, "camp")]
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
                ManagedMessageThreadId = 43, TimeZoneId = "UTC", IsActive = true });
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
            Assert.Empty(botTransport.RequestPaths);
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
