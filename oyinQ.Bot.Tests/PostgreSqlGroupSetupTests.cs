using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using oyinQ.Bot.Integrations.Telegram;
using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;

namespace oyinQ.Bot.Tests;

public sealed partial class PostgreSqlStabilizationTests
{
    [PostgreSqlFact]
    public async Task AddingTheBotOffersSetupOncePerJoinEvenWithReplayedUpdates()
    {
        await using var database = await Database.CreateAsync();
        var transport = new SetupGroupTransport();
        using var http = new HttpClient(transport);
        var bot = new TelegramBotClient("123456:local_test", http);
        var user = new User { Id = 123456, FirstName = "Bot", IsBot = true };
        var left = new ChatMemberLeft { User = user };
        var member = new ChatMemberMember { User = user };
        var admin = new ChatMemberAdministrator { User = user };
        async Task Deliver(ChatMember from, ChatMember to, DateTimeOffset when)
        {
            await using var db = database.Open();
            var handler = new TelegramUpdateHandler(db, bot, null!, null!, null!, null!, null!, null!, null!, null!, null!,
                NullLogger<TelegramUpdateHandler>.Instance, null!, null!);
            await handler.HandleAsync(new Update { MyChatMember = new ChatMemberUpdated
            {
                Chat = new Chat { Id = -100456, Type = ChatType.Supergroup, Title = "Тест" },
                From = new User { Id = 77, FirstName = "Организатор" }, Date = when.UtcDateTime,
                OldChatMember = from, NewChatMember = to
            } }, default);
        }
        await Task.WhenAll(Deliver(left, member, Now), Deliver(left, member, Now));
        await Deliver(member, admin, Now.AddSeconds(1));
        await Deliver(admin, left, Now.AddSeconds(2));
        Assert.Equal(1, transport.Invitations);
        await Deliver(left, admin, Now.AddSeconds(3));
        await Deliver(left, member, Now);
        Assert.Equal(2, transport.Invitations);
    }

    private sealed class SetupGroupTransport : HttpMessageHandler
    {
        public int Invitations;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var result = """{"id":123456,"is_bot":true,"first_name":"Bot","username":"RuntimeBot"}""";
            if (request.RequestUri!.AbsolutePath.EndsWith("/sendMessage", StringComparison.OrdinalIgnoreCase))
            {
                var body = await request.Content!.ReadAsStringAsync(ct);
                Assert.Contains("https://t.me/RuntimeBot?startapp=setup-100456", body);
                Interlocked.Increment(ref Invitations);
                result = """{"message_id":1,"date":1,"chat":{"id":-100456,"type":"supergroup"}}""";
            }
            return new(HttpStatusCode.OK) { Content = new StringContent($$"""{"ok":true,"result":{{result}}}""", Encoding.UTF8, "application/json") };
        }
    }
}
