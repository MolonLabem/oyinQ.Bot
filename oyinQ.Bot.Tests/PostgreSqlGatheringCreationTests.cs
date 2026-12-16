using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using oyinQ.Bot.Common.Options;
using oyinQ.Bot.Data;
using oyinQ.Bot.Features.MiniApp;
using oyinQ.Bot.Integrations.BoardGameGeek;
using oyinQ.Bot.Features.Gatherings;
using oyinQ.Bot.Features.Communities;
using oyinQ.Bot.Integrations.Telegram;
using Microsoft.Extensions.Logging.Abstractions;
using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;
using System.Net;
using System.Text;
using System.Text.Json;

namespace oyinQ.Bot.Tests;

public sealed partial class PostgreSqlStabilizationTests
{
    [PostgreSqlFact]
    public async Task GameFilterPrecedesPaginationAndPreservesScope()
    {
        await using var database = await Database.CreateAsync(); var actor = await SeedAsync(database);
        await using var db = database.Open(); var community = (await db.OyinQCommunities.SingleAsync()).ToBotCommunity();
        var target = await Management(db, new Bgg()).CreateAsync(community, new(actor.TelegramUserId), Command(), default);
        var other = GatheringRules.Create("club", Snapshot() with { BggId = 99 }, actor.Id, Now.AddMinutes(30), 1, 2, 4, null, false, Now);
        db.GameGatherings.Add(other); await db.SaveChangesAsync();
        var rows = await GatheringListQuery.Apply(GatheringListQuery.ForGame(db, "club", 42), GatheringListScope.Upcoming, Now).Take(1).ToArrayAsync();
        Assert.Equal(target.PublicId, Assert.Single(rows).PublicId);
        Assert.Empty(await GatheringListQuery.ForGame(db, "other", 42).ToArrayAsync());
    }

    [PostgreSqlFact]
    public async Task ConcurrentPublicationSendsOnceAndQueuesEditsCommittedDuringSend()
    {
        await using var database = await Database.CreateAsync(); var actor = await SeedAsync(database);
        Guid id;
        await using (var seed = database.Open()) id = (await Management(seed, new Bgg()).CreateAsync((await seed.OyinQCommunities.SingleAsync()).ToBotCommunity(), new(actor.TelegramUserId), Command(), default)).PublicId;
        var entered = Signal(); var resume = Signal(); var sender = new PublicationSender(entered, resume);
        using var handler = new PublicationBotHandler();
        using var http = new HttpClient(handler);
        var bot = new TelegramBotClient("123456:abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNO", http);
        GatheringPublicationService Service(oyinQ.Bot.Data.AppDbContext db) => new(db, new CommunityStore(db),
            new(sender, bot, new GatheringPresentationService(), NullLogger<GatheringTelegramPublisher>.Instance), Time, NullLogger<GatheringPublicationService>.Instance);
        await using var first = database.Open(); await using var second = database.Open();
        var sending = Service(first).PublishAsync(id, default);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        try
        {
            Assert.False(await Service(second).PublishAsync(id, default));
            await using var mutation = database.Open();
            var row = await mutation.GameGatherings.SingleAsync();
            GatheringPublication.Request(row); row.Description = "Новые условия"; await mutation.SaveChangesAsync();
        }
        finally { resume.TrySetResult(); }
        Assert.True(await sending);
        await using var verify = database.Open();
        var saved = await verify.GameGatherings.SingleAsync();
        Assert.Equal(oyinQ.Bot.Data.Entities.GatheringPublicationStatus.Pending, saved.PublicationStatus);
        Assert.Equal(123, saved.TelegramMessageId);
        Assert.True(await Service(verify).PublishAsync(id, default));
        Assert.Equal(1, sender.Calls); Assert.Equal(1, handler.EditCount);
        using var edited = System.Text.Json.JsonDocument.Parse(handler.LastBody);
        Assert.Contains("Новые условия", edited.RootElement.GetProperty("caption").GetString());
        Assert.Equal(oyinQ.Bot.Data.Entities.GatheringPublicationStatus.Published, saved.PublicationStatus);
    }

    [PostgreSqlFact]
    public async Task CommunityDeletionDuringPublicationQueuesTheCancellationEdit()
    {
        await using var database = await Database.CreateAsync(); var actor = await SeedAsync(database);
        Guid id;
        await using (var seed = database.Open())
            id = (await Management(seed, new Bgg()).CreateAsync((await seed.OyinQCommunities.SingleAsync()).ToBotCommunity(),
                new(actor.TelegramUserId), Command(), default)).PublicId;
        var entered = Signal(); var resume = Signal(); var sender = new PublicationSender(entered, resume);
        using var handler = new PublicationBotHandler(); using var http = new HttpClient(handler);
        var bot = new TelegramBotClient("123456:abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNO", http);
        GatheringPublicationService Service(oyinQ.Bot.Data.AppDbContext db) => new(db, new CommunityStore(db),
            new(sender, bot, new GatheringPresentationService(), NullLogger<GatheringTelegramPublisher>.Instance),
            Time, NullLogger<GatheringPublicationService>.Instance);
        await using var publishing = database.Open();
        var sending = Service(publishing).PublishAsync(id, default);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        try
        {
            await using var deleting = database.Open();
            await Deletion(deleting, actor.TelegramUserId).DeleteClubAsync(actor.TelegramUserId,
                await deleting.Clubs.Select(x => x.Id).SingleAsync(), default);
        }
        finally { resume.TrySetResult(); }

        Assert.True(await sending.WaitAsync(TimeSpan.FromSeconds(10)));
        await using var verify = database.Open();
        var saved = await verify.GameGatherings.SingleAsync();
        Assert.Equal(oyinQ.Bot.Data.Entities.GatheringStatus.Cancelled, saved.Status);
        Assert.Equal(oyinQ.Bot.Data.Entities.GatheringPublicationStatus.Pending, saved.PublicationStatus);
        Assert.Equal(123, saved.TelegramMessageId);
        Assert.True(await Service(verify).PublishAsync(id, default));
        Assert.Equal(1, sender.Calls); Assert.Equal(1, handler.EditCount);
        using var edited = System.Text.Json.JsonDocument.Parse(handler.LastBody);
        Assert.Contains("Сообщество удалено из OiynQ", edited.RootElement.GetProperty("caption").GetString());
        Assert.Equal(oyinQ.Bot.Data.Entities.GatheringPublicationStatus.Published, saved.PublicationStatus);
    }

    [PostgreSqlFact]
    public async Task ConcurrentCreationOperationCommitsOneGatheringAndReplaysWithoutBgg()
    {
        await using var database = await Database.CreateAsync(); var actor = await SeedAsync(database);
        await using var firstDb = database.Open(); await using var secondDb = database.Open();
        var community = (await firstDb.OyinQCommunities.SingleAsync()).ToBotCommunity();
        var command = Command() with { OperationId = Guid.NewGuid() };
        var results = await Task.WhenAll(
            Management(firstDb, new Bgg()).CreateAsync(community, new(actor.TelegramUserId), command, default),
            Management(secondDb, new Bgg()).CreateAsync(community, new(actor.TelegramUserId), command, default));
        Assert.Equal(results[0].PublicId, results[1].PublicId);
        await using var verify = database.Open(); Assert.Equal(1, await verify.GameGatherings.CountAsync());
        var replay = await Management(verify, new Bgg(() => throw new InvalidOperationException("BGG must not be called")))
            .CreateAsync(community, new(actor.TelegramUserId), command with { ConfirmScheduleConflict = false }, default);
        Assert.Equal(results[0].PublicId, replay.PublicId);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Management(verify, new Bgg()).CreateAsync(community,
            new(actor.TelegramUserId), command with { MaximumPlayers = 3 }, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Management(verify, new Bgg()).CreateAsync(community,
            new(actor.TelegramUserId), command with { IncludeGameSummary = false }, default));
        Assert.Equal(1, await verify.GameGatherings.CountAsync());
    }

    [PostgreSqlFact]
    public async Task GatheringCreationRecoversFromRejectionAndTimeoutsOnEitherSideOfCommit()
    {
        await using var database = await Database.CreateAsync();
        var actor = await SeedAsync(database, camp: true);
        var request = new DefaultHttpContext().Request;
        request.Headers["X-Telegram-Init-Data"] = CampConfigurationApiTests.Signed(actor.TelegramUserId, Time);
        var auth = new TelegramMiniAppAuthenticator(Options.Create(new BotOptions { Token = "123:test" }), Time);
        var ready = Signal(); ready.SetResult();
        var sender = new PublicationSender(Signal(), ready);
        using var http = new HttpClient(new PublicationBotHandler());
        var bot = new TelegramBotClient("123456:abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNO", http);
        var publisher = new GatheringTelegramPublisher(sender, bot, new GatheringPresentationService(), NullLogger<GatheringTelegramPublisher>.Instance);
        await using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        var body = new CreateGatheringRequest("club", "bgg", 42, [], "2026-09-04T11:00", 1, 2, 4, "У входа", false,
            AddToCollection: true, BringToCamp: true, OperationId: Guid.NewGuid());

        Task<IResult> Post(AppDbContext db, CreateGatheringRequest input, CancellationToken ct = default)
        {
            var store = new CommunityStore(db);
            return GatheringEndpoints.CreateAsync(request, input, auth, new(store, new ImportMembership(actor.TelegramUserId)),
                Management(db, new Bgg()), new(db, store, publisher, Time, NullLogger<GatheringPublicationService>.Instance),
                NullLogger<BoardGameGeekClient>.Instance, ct);
        }
        async Task AssertNoEffects()
        {
            await using var check = database.Open();
            Assert.Empty(await check.GameGatherings.ToArrayAsync());
            Assert.Empty(await check.ParticipantCollectionItems.ToArrayAsync());
            Assert.Empty(await check.CampGameContributions.ToArrayAsync());
            Assert.Equal(0, sender.Calls);
        }

        async Task<JsonElement> Receive(CreateGatheringRequest input, int expectedStatus = 201)
        {
            await using var db = database.Open();
            var context = new DefaultHttpContext { RequestServices = services };
            await using var response = new MemoryStream();
            context.Response.Body = response;
            await (await Post(db, input)).ExecuteAsync(context);
            Assert.Equal(expectedStatus, context.Response.StatusCode);
            return JsonSerializer.Deserialize<JsonElement>(response.ToArray());
        }
        var rejected = await Receive(body with { MaximumPlayers = 5, OperationId = Guid.NewGuid() }, 400);
        Assert.Contains("максимум игроков", rejected.GetProperty("message").GetString());
        await AssertNoEffects();

        // The corrected request times out while the gathering and its side effects are still uncommitted.
        var saving = Signal();
        using (var timeout = new CancellationTokenSource())
        await using (var interrupted = database.Open(new SaveGate(saving, Signal())))
        {
            var attempt = Post(interrupted, body, timeout.Token);
            await saving.Task.WaitAsync(TimeSpan.FromSeconds(10));
            timeout.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => attempt);
        }
        await AssertNoEffects();

        IResult receipt;
        await using (var retry = database.Open()) receipt = await Post(retry, body);
        Guid committed;
        await using (var check = database.Open())
        {
            var row = await check.GameGatherings.SingleAsync();
            committed = row.PublicId;
            Assert.Equal(body.OperationId, row.CreationOperationId);
            Assert.Equal(4, row.MaximumPlayers);
            Assert.Single(await check.ParticipantCollectionItems.ToArrayAsync());
            Assert.Single(await check.CampGameContributions.ToArrayAsync());
            Assert.Equal(1, sender.Calls);
        }
        // PostgreSQL has committed. Drop the actual HTTP response on its first write.
        var lost = new DefaultHttpContext { RequestServices = services };
        lost.Response.Body = new LostCreationResponse();
        await Assert.ThrowsAsync<TimeoutException>(() => receipt.ExecuteAsync(lost));
        Assert.Equal(201, lost.Response.StatusCode);

        Assert.Equal(committed, (await Receive(body)).GetProperty("publicId").GetGuid());
        Assert.Equal(1, sender.Calls);
        var next = body with { OperationId = Guid.NewGuid(), StartsAtLocal = "2026-09-04T16:00", Description = "У окна" };
        var second = (await Receive(next)).GetProperty("publicId").GetGuid();
        Assert.NotEqual(committed, second);
        Assert.Equal(committed, (await Receive(body)).GetProperty("publicId").GetGuid());
        await using var verify = database.Open();
        var saved = await verify.GameGatherings.ToDictionaryAsync(x => x.PublicId);
        Assert.Equal(2, saved.Count);
        Assert.Equal("У входа", saved[committed].Description);
        Assert.Equal("У окна", saved[second].Description);
        Assert.Equal(next.OperationId, saved[second].CreationOperationId);
        Assert.Single(await verify.ParticipantCollectionItems.ToArrayAsync());
        Assert.Single(await verify.CampGameContributions.ToArrayAsync());
        Assert.Equal(2, sender.Calls);
    }

    private sealed class LostCreationResponse : MemoryStream
    {
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromException(new TimeoutException("Creation receipt lost."));
    }

    private sealed class PublicationSender(TaskCompletionSource entered, TaskCompletionSource resume) : ITelegramGroupMessageSender
    {
        public int Calls;
        public string LastText { get; private set; } = "";
        public async Task<Message> SendMessageAsync(string key, string text, ParseMode mode, ReplyMarkup? markup, CancellationToken ct)
        { LastText = text; Interlocked.Increment(ref Calls); entered.TrySetResult(); await resume.Task.WaitAsync(TimeSpan.FromSeconds(10), ct); return new Message { Id = 123, Chat = new Chat { Id = -10012345 } }; }
        public Task<Message> SendPhotoAsync(string key, InputFile photo, string caption, ParseMode mode, ReplyMarkup? markup, CancellationToken ct) => SendMessageAsync(key, caption, mode, markup, ct);
    }

    private sealed class PublicationBotHandler : HttpMessageHandler
    {
        public int EditCount; public string LastBody = "";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var isBot = request.RequestUri!.AbsolutePath.EndsWith("getMe");
            if (!isBot) { EditCount++; LastBody = await request.Content!.ReadAsStringAsync(ct); }
            return new(HttpStatusCode.OK) { Content = new StringContent(isBot
                ? "{\"ok\":true,\"result\":{\"id\":123456,\"is_bot\":true,\"first_name\":\"OyinQ\",\"username\":\"test_bot\"}}"
                : "{\"ok\":true,\"result\":{\"message_id\":123,\"date\":0,\"chat\":{\"id\":-10012345,\"type\":\"supergroup\"}}}", Encoding.UTF8, "application/json") };
        }
    }
}
