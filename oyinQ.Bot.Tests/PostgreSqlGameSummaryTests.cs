using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using oyinQ.Bot.Common.Options;
using oyinQ.Bot.Data;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Catalog;
using oyinQ.Bot.Integrations;
using oyinQ.Bot.Integrations.BoardGameGeek;
using oyinQ.Bot.Integrations.OpenAI;

namespace oyinQ.Bot.Tests;

public sealed partial class PostgreSqlStabilizationTests
{
    private const string SourceText = "Players choose routes and collect cargo.";
    private const string SummaryText = "Игроки выбирают маршруты и собирают грузы.";
    private static IOptions<OpenAiOptions> SummarySettings(int concurrency = 2, int requests = 100,
        int tokens = 100_000, bool bgg = false) => Options.Create(new OpenAiOptions
        {
            Enabled = true, ApiKey = "test", MaxConcurrency = concurrency, DailyRequestLimit = requests,
            DailyTokenLimit = tokens, AllowBggContent = bgg
        });

    private sealed class SummaryHandler(Func<Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        public int Calls;
        public Func<HttpRequestMessage, CancellationToken, Task>? InspectRequest { get; init; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            if (InspectRequest is not null) await InspectRequest(request, ct);
            return await send();
        }
    }

    private static HttpResponseMessage SummaryResponse(string text = SummaryText) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(new
        {
            status = "completed",
            output = new[] { new { type = "message", role = "assistant", status = "completed",
                content = new[] { new { type = "output_text", text } } } },
            usage = new { input_tokens = 15, input_tokens_details = new { cached_tokens = 15 },
                output_tokens = 9, output_tokens_details = new { reasoning_tokens = 3 } }
        }), Encoding.UTF8, "application/json")
    };

    private static GameSummaryProcessor SummaryProcessor(AppDbContext db, IOptions<OpenAiOptions> settings,
        TimeProvider clock, HttpClient http) =>
        new(db, new(settings, http), settings, clock, NullLogger<GameSummaryProcessor>.Instance);

    private static ExternalGame SummaryBggGame(long id, string title, string? description) =>
        new(id, title, null, null, null, null, Description: description);

    [PostgreSqlFact]
    public async Task OpeningLegacyGameFetchesPublicBaseTextOnceAndPublishesRussianSummary()
    {
        await using var database = await Database.CreateAsync();
        await using var db = database.Open();
        var settings = SummarySettings(bgg: true);
        var bggSettings = Options.Create(new BggOptions { ApiToken = "test" });
        var source = new SummaryHandler(() => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""
                <items><item type="boardgame" id="42"><name type="primary" value="Routes"/>
                <description>Players choose routes and collect cargo.</description>
                <link type="boardgamemechanic" id="2081" value="Network and Route Building"/>
                <link type="boardgamecategory" id="1011" value="Transportation"/>
                <link type="boardgamesubdomain" id="5497" value="Strategy Games"/>
                </item></items>
                """)
        }));
        using var bggHttp = new HttpClient(source) { BaseAddress = new Uri("https://bgg.test") };
        var hydration = new GameSummaryHydrationQueue();
        var service = new GameSummaryService(db, settings, Time, bgg: new BoardGameGeekClient(bggHttp, bggSettings),
            bggOptions: bggSettings, hydration: hydration);
        Assert.Null((await service.ReadViewAsync(42, default)).ShortDescriptionRu);
        Assert.Equal(0, source.Calls);
        Assert.Null(await service.DemandAsync(42, default));
        Assert.Equal(0, source.Calls); // Opening a card cannot wait for BGG.
        Assert.True((await service.ReadViewAsync(42, default)).Pending);
        Assert.Null(await service.DemandAsync(42, default));
        Assert.Equal(0, source.Calls);
        Assert.Empty(await db.GameSummaries.ToArrayAsync());
        using var waitForWork = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await hydration.ProcessNextAsync(service.HydrateAsync, waitForWork.Token);
        Assert.Equal(1, source.Calls);
        Assert.True((await service.ReadViewAsync(42, default)).Pending);
        using var openAi = new HttpClient(new SummaryHandler(() => Task.FromResult(SummaryResponse()))
        {
            InspectRequest = async (request, ct) =>
            {
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
                using var input = JsonDocument.Parse(body.RootElement.GetProperty("input").GetString()!);
                Assert.Equal("Network and Route Building", input.RootElement.GetProperty("mechanics")[0].GetString());
                Assert.Equal("Transportation", input.RootElement.GetProperty("categories")[0].GetString());
                Assert.Equal("Strategy Games", input.RootElement.GetProperty("subdomains")[0].GetString());
            }
        });
        Assert.True(await SummaryProcessor(db, settings, Time, openAi).ProcessOneAsync(default));
        Assert.Equal(new GameSummaryView(SummaryText, false), await service.ReadViewAsync(42, default));
        await service.Sources.RecordBggSourceAsync(SummaryBggGame(43, "Игра", "Игроки строят города."), default);
        Assert.Equal("Игроки строят города.", await service.ReadAsync(43, default));
    }

    [PostgreSqlFact]
    public async Task ExplicitRegenerationEnrichesALegacySourceAndKeepsTheCachedSummaryUntilSuccess()
    {
        await using var database = await Database.CreateAsync();
        await using var db = database.Open();
        db.GameSummaries.Add(new GameSummary
        {
            BggId = 42, Source = GameDescriptionSource.BoardGameGeek, Title = "Routes", Description = SourceText,
            SourceHash = "legacy", GeneratedFromHash = "legacy", ShortDescriptionRu = SummaryText,
            SummarySource = GameDescriptionSource.BoardGameGeek
        });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var settings = SummarySettings(bgg: true);
        var bggSettings = Options.Create(new BggOptions { ApiToken = "test" });
        var provider = new SummaryHandler(() => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""
                <items><item type="boardgame" id="42"><name type="primary" value="Routes"/>
                <description>Players choose routes and collect cargo.</description>
                <link type="boardgamemechanic" id="2081" value="Network and Route Building"/>
                </item></items>
                """)
        }));
        using var bggHttp = new HttpClient(provider) { BaseAddress = new Uri("https://bgg.test") };
        var service = new GameSummaryService(db, settings, Time, bgg: new BoardGameGeekClient(bggHttp, bggSettings), bggOptions: bggSettings);
        Assert.Equal(SummaryText, await service.DemandAsync(42, default));
        Assert.Equal(new GameSummaryView(SummaryText, false), await service.ReadViewAsync(42, default));
        Assert.Equal(0, provider.Calls);

        Assert.True(await service.RegenerateAsync(42, default));
        Assert.Equal(new GameSummaryView(SummaryText, true), await service.ReadViewAsync(42, default));
        Assert.Equal(1, provider.Calls);
        Assert.Equal(new[] { "Network and Route Building" },
            (await db.GameSummaries.AsNoTracking().SingleAsync()).BggMechanics);

        const string updated = "Игроки соединяют острова маршрутами. За доставленные грузы они получают очки.";
        using var openAi = new HttpClient(new SummaryHandler(() => Task.FromResult(SummaryResponse(updated))));
        Assert.True(await SummaryProcessor(db, settings, Time, openAi).ProcessOneAsync(default));
        Assert.Equal(new GameSummaryView(updated, false), await service.ReadViewAsync(42, default));
    }

    [PostgreSqlFact]
    public async Task CachedSummaryRefreshQueuesOnlyOldApprovedTextAndReplacesItOnlyOnSuccess()
    {
        await using var database = await Database.CreateAsync();
        await using var db = database.Open();
        var settings = SummarySettings(requests: 1);
        var clock = new RefreshTestClock(Time.GetUtcNow());
        GameSummary Cached(long id, GameDescriptionSource source = GameDescriptionSource.Licensed) => new()
        {
            BggId = id, Source = source, SummarySource = source, Title = "Routes", Description = SourceText,
            SourceHash = "source", GeneratedFromHash = "source", ShortDescriptionRu = SummaryText
        };
        var current = Cached(3);
        current.GenerationVersion = OpenAiGameDescriptionClient.GenerationVersion;
        var leased = Cached(4);
        leased.LeaseId = Guid.NewGuid();
        leased.LeaseUntil = clock.GetUtcNow().AddDays(2);
        leased.NextAttemptAt = clock.GetUtcNow();
        leased.Attempts = 1;
        var neverGenerated = Cached(5);
        neverGenerated.ShortDescriptionRu = null;
        neverGenerated.SummarySource = null;
        db.GameSummaries.AddRange(Cached(1), Cached(2, GameDescriptionSource.BoardGameGeek), current, leased, neverGenerated);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var inventory = await GameSummaryRefreshCommand.RefreshAsync(db, settings.Value, clock, apply: false, null, default);
        Assert.Equal(2, inventory.Progress.Stale);
        Assert.Equal(1, inventory.Progress.Pending);
        Assert.Equal(0, inventory.Queued);
        var first = await GameSummaryRefreshCommand.RefreshAsync(db, settings.Value, clock, apply: true, 1, default);
        Assert.Equal(1, first.Queued);
        Assert.Equal(2, first.Progress.Pending);
        Assert.Equal(0, (await GameSummaryRefreshCommand.RefreshAsync(db, settings.Value, clock, true, null, default)).Queued);
        Assert.Equal(SummaryText, await new GameSummaryService(db, settings, clock).ReadAsync(1, default));
        Assert.Null((await db.GameSummaries.AsNoTracking().SingleAsync(x => x.BggId == 2)).NextAttemptAt);
        Assert.Null((await db.GameSummaries.AsNoTracking().SingleAsync(x => x.BggId == 5)).NextAttemptAt);

        Assert.Equal(leased.LeaseId, (await db.GameSummaries.AsNoTracking().SingleAsync(x => x.BggId == 4)).LeaseId);
        using var invalid = new HttpClient(new SummaryHandler(() => Task.FromResult(SummaryResponse("Incomplete"))));
        Assert.True(await SummaryProcessor(db, settings, clock, invalid).ProcessOneAsync(default));
        var failed = await db.GameSummaries.AsNoTracking().SingleAsync(x => x.BggId == 1);
        Assert.Equal(0, failed.GenerationVersion);
        Assert.Equal(SummaryText, failed.ShortDescriptionRu);
        clock.Now = clock.Now.AddDays(1);
        const string updated = "Игроки спорят за выгодные маршруты и стараются вовремя доставить груз.";
        using var valid = new HttpClient(new SummaryHandler(() => Task.FromResult(SummaryResponse(updated))));
        Assert.True(await SummaryProcessor(db, settings, clock, valid).ProcessOneAsync(default));
        var refreshed = await db.GameSummaries.AsNoTracking().SingleAsync(x => x.BggId == 1);
        Assert.Equal(OpenAiGameDescriptionClient.GenerationVersion, refreshed.GenerationVersion);
        Assert.Equal(updated, refreshed.ShortDescriptionRu);
        Assert.Equal(0, (await GameSummaryRefreshCommand.RefreshAsync(db, settings.Value, clock, true, null, default)).Queued);
    }

    private sealed class RefreshTestClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [PostgreSqlFact]
    public async Task GameSummarySourcesNeedExplicitDemandAndGenerationNeedsPermission()
    {
        await using var database = await Database.CreateAsync();
        await using var db = database.Open();
        var settings = SummarySettings();
        var summaries = new GameSummaryService(db, settings, Time);
        Assert.Null(await summaries.DemandAsync(99, default));
        await summaries.Sources.RecordBggSourceAsync(SummaryBggGame(98, "Game", "  "), default);
        Assert.Empty(await db.GameSummaries.ToArrayAsync());
        await Assert.ThrowsAsync<ArgumentException>(() => summaries.Sources.SetLicensedSourceAsync(9, "<b></b>", SourceText, default));

        for (int id = 1; id <= 3; id++)
            await summaries.Sources.RecordBggSourceAsync(SummaryBggGame(id, "Provider title", SourceText), default);
        await summaries.Sources.SetLicensedSourceAsync(2, "Publisher title", "A publisher sentence.", default);
        await summaries.Sources.RecordBggSourceAsync(SummaryBggGame(2, "Provider title", "A later BGG response."), default);
        await summaries.Sources.RecordBggSourceAsync(SummaryBggGame(3, "Provider title", SourceText + " " + new string('x', 305) + "."), default);
        Assert.Null(await summaries.DemandAsync(1, default));
        Assert.Null(await summaries.DemandAsync(3, default));
        Assert.Null(await summaries.ReadAsync(2, default));
        foreach (var options in new[] { new OpenAiOptions(), new OpenAiOptions { Enabled = true } })
            await new GameSummaryService(db, Options.Create(options), Time).DemandAsync(2, default);
        Assert.False(await db.GameSummaries.AnyAsync(x => x.NextAttemptAt.HasValue));
        Assert.Empty(await db.GameSummaryDailyUsage.ToArrayAsync());

        // Concurrent detail visits from separate instances create one generation for the canonical game.
        await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            await using var requestDb = database.Open();
            await new GameSummaryService(requestDb, settings, Time).DemandAsync(2, default);
        }));
        var fake = new SummaryHandler(() => Task.FromResult(SummaryResponse()));
        using var http = new HttpClient(fake);
        await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            await using var workerDb = database.Open();
            await SummaryProcessor(workerDb, settings, Time, http).ProcessOneAsync(default);
        }));
        Assert.Equal(1, fake.Calls);
        Assert.Equal(SummaryText, await summaries.DemandAsync(2, default));
        var ledger = await db.GameSummaryDailyUsage.AsNoTracking().SingleAsync();
        Assert.Equal(24L, ledger.Tokens);
        Assert.Equal(0.00000825m, ledger.CostUsd);
        Assert.Equal(1, ledger.Requests);
        var worker = SummaryProcessor(db, settings, Time, http);
        Assert.False(await worker.ProcessOneAsync(default));
        await summaries.Sources.SetLicensedSourceAsync(2, "Publisher title", "A    publisher sentence.", default);
        await summaries.DemandAsync(2, default);
        Assert.False(await worker.ProcessOneAsync(default));
        await summaries.Sources.SetLicensedSourceAsync(2, "Publisher title", "Changed source.", default);
        Assert.False(await worker.ProcessOneAsync(default));
        Assert.Equal(SummaryText, await summaries.DemandAsync(2, default));
        Assert.True(await worker.ProcessOneAsync(default));
        Assert.Equal(2, fake.Calls);

        var bggAllowed = SummarySettings(bgg: true);
        var permitted = new GameSummaryService(db, bggAllowed, Time);
        Assert.Null(await permitted.ReadAsync(3, default));
        await permitted.DemandAsync(1, default);
        Assert.True(await SummaryProcessor(db, bggAllowed, Time, http).ProcessOneAsync(default));
        Assert.Equal(SummaryText, await permitted.ReadAsync(1, default));
        Assert.Null(await summaries.ReadAsync(1, default));
    }

    [PostgreSqlFact]
    public async Task GameSummaryInterruptedReservationSurvivesRestartAcrossUtcMidnight()
    {
        await using var database = await Database.CreateAsync();
        var clock = new RatingClock { NowValue = new(2026, 1, 10, 23, 59, 30, TimeSpan.Zero) };
        var settings = SummarySettings(concurrency: 1, requests: 1);
        using var http = new HttpClient(new SummaryHandler(() => Task.FromResult(SummaryResponse())));
        GameSummaryProcessor.Attempt interrupted;
        await using (var old = database.Open())
        {
            var service = new GameSummaryService(old, settings, clock);
            await service.Sources.SetLicensedSourceAsync(1, "Game", SourceText, default);
            await service.DemandAsync(1, default);
            interrupted = Assert.IsType<GameSummaryProcessor.Attempt>(await SummaryProcessor(old, settings, clock, http).ClaimAsync(default));
        }
        await using var db = database.Open();
        var worker = SummaryProcessor(db, settings, clock, http);
        clock.NowValue = clock.NowValue.AddSeconds(35);
        Assert.False(await worker.ProcessOneAsync(default)); // The previous day's lease still occupies the global slot.
        clock.NowValue = interrupted.LeaseUntil.AddSeconds(1);
        Assert.True(await worker.ProcessOneAsync(default));
        var days = await db.GameSummaryDailyUsage.AsNoTracking().OrderBy(x => x.Day).ToArrayAsync();
        Assert.Collection(days, old =>
        {
            Assert.Equal(new DateOnly(2026, 1, 10), old.Day);
            Assert.Equal(1, old.Requests);
            Assert.Equal((long)interrupted.ReservedTokens, old.Tokens);
            Assert.Equal(interrupted.ReservedUsd, old.CostUsd);
        }, current =>
        {
            Assert.Equal(new DateOnly(2026, 1, 11), current.Day);
            Assert.Equal(1, current.Requests);
            Assert.Equal(24L, current.Tokens);
        });
        var serviceNow = new GameSummaryService(db, settings, clock);
        await serviceNow.Sources.SetLicensedSourceAsync(2, "Next", SourceText, default);
        await serviceNow.DemandAsync(2, default);
        Assert.False(await worker.ProcessOneAsync(default));
        clock.NowValue = new(2026, 1, 11, 23, 59, 59, TimeSpan.Zero);
        Assert.False(await worker.ProcessOneAsync(default));
        clock.NowValue = clock.NowValue.AddSeconds(1);
        Assert.True(await worker.ProcessOneAsync(default));
    }

    [PostgreSqlFact]
    public async Task GameSummaryReservationsEnforceTokenLimitAcrossParallelClaims()
    {
        await using var database = await Database.CreateAsync();
        var clock = new RatingClock();
        using var http = new HttpClient(new SummaryHandler(() => Task.FromResult(SummaryResponse())));
        var input = new GameDescriptionInput(GameDescriptionSource.Licensed, "Game", SourceText);
        var estimate = new OpenAiGameDescriptionClient(SummarySettings(), http).EstimateMaxTokens(input);
        var settings = SummarySettings(tokens: estimate);
        await using var db = database.Open();
        var service = new GameSummaryService(db, settings, clock);
        foreach (var id in new[] { 1, 2, 3 })
        {
            await service.Sources.SetLicensedSourceAsync(id, input.Title, input.Description, default);
            await service.DemandAsync(id, default);
        }
        var claims = await Task.WhenAll(Enumerable.Range(0, 3).Select(async _ =>
        {
            await using var workerDb = database.Open();
            return await SummaryProcessor(workerDb, settings, clock, http).ClaimAsync(default);
        }));
        Assert.Single(claims.OfType<GameSummaryProcessor.Attempt>());
        var usage = await db.GameSummaryDailyUsage.AsNoTracking().SingleAsync();
        Assert.Equal(1, usage.Requests);
        Assert.Equal((long)estimate, usage.Tokens);
        Assert.Equal(1, await db.GameSummaries.CountAsync(x => x.LeaseId.HasValue));
    }

    [PostgreSqlFact]
    public async Task GameSummaryLateResultCannotReplaceChangedSourceOrEraseGoodResult()
    {
        await using var database = await Database.CreateAsync();
        var settings = SummarySettings(concurrency: 1);
        var clock = new RatingClock();
        await using var db = database.Open();
        var service = new GameSummaryService(db, settings, clock);
        await service.Sources.SetLicensedSourceAsync(1, "Old", SourceText, default);
        await service.DemandAsync(1, default);
        var entered = Signal();
        var resume = Signal();
        using var delayed = new HttpClient(new SummaryHandler(async () =>
        {
            entered.TrySetResult();
            await resume.Task;
            return SummaryResponse("Старые игроки строят дороги.");
        }));
        await using var firstDb = database.Open();
        var old = SummaryProcessor(firstDb, settings, clock, delayed).ProcessOneAsync(default);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        using var http = new HttpClient(new SummaryHandler(() => Task.FromResult(SummaryResponse())));
        var worker = SummaryProcessor(db, settings, clock, http);
        try
        {
            await service.Sources.SetLicensedSourceAsync(1, "New", "New source.", default);
            Assert.Null(await service.DemandAsync(1, default));
            Assert.False(await worker.ProcessOneAsync(default));
        }
        finally { resume.TrySetResult(); }
        Assert.True(await old);
        Assert.Null((await db.GameSummaries.AsNoTracking().SingleAsync()).ShortDescriptionRu);
        Assert.True(await worker.ProcessOneAsync(default));
        Assert.True(await service.RegenerateAsync(1, default));
        using var invalid = new HttpClient(new SummaryHandler(() => Task.FromResult(SummaryResponse("Unfinished"))));
        var bad = SummaryProcessor(db, settings, clock, invalid);
        Assert.True(await bad.ProcessOneAsync(default));
        Assert.Equal(SummaryText, await service.DemandAsync(1, default));
        Assert.False(await bad.ProcessOneAsync(default));
    }

    [PostgreSqlFact]
    public async Task GameSummaryTransientRetriesAreBoundedAndGlobalConfigurationStopPersists()
    {
        await using var database = await Database.CreateAsync();
        await using var db = database.Open();
        var settings = SummarySettings();
        var clock = new RatingClock();
        var service = new GameSummaryService(db, settings, clock);
        await service.Sources.SetLicensedSourceAsync(1, "Game", SourceText, default);
        await service.DemandAsync(1, default);
        using var failing = new HttpClient(new SummaryHandler(() => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable))));
        var transient = SummaryProcessor(db, settings, clock, failing);
        for (var i = 0; i < 3; i++)
        {
            Assert.True(await transient.ProcessOneAsync(default));
            Assert.False(await transient.ProcessOneAsync(default));
            clock.NowValue = clock.NowValue.AddMinutes(1 << i);
        }
        await service.DemandAsync(1, default);
        Assert.False(await transient.ProcessOneAsync(default));
        clock.NowValue = clock.NowValue.AddDays(1);
        Assert.False(await transient.ProcessOneAsync(default));
        await service.DemandAsync(1, default); // A new visit after cooldown permits a new bounded series.
        await service.Sources.SetLicensedSourceAsync(2, "Other", SourceText, default);
        await service.DemandAsync(2, default);
        using var denied = new HttpClient(new SummaryHandler(() => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized))));
        var auth = SummaryProcessor(db, settings, clock, denied);
        Assert.True(await auth.ProcessOneAsync(default));
        clock.NowValue = clock.NowValue.AddDays(3);
        await using var restarted = database.Open();
        using var http = new HttpClient(new SummaryHandler(() => Task.FromResult(SummaryResponse())));
        var recovered = SummaryProcessor(restarted, settings, clock, http);
        Assert.False(await recovered.ProcessOneAsync(default));
        Assert.True(await service.RegenerateAsync(1, default));
        Assert.True(await recovered.ProcessOneAsync(default));
        Assert.True(await recovered.ProcessOneAsync(default));
        Assert.Equal(SummaryText, await service.ReadAsync(1, default));
        Assert.Equal(SummaryText, await service.ReadAsync(2, default));
    }

    private sealed class MidnightClock(DateTimeOffset before, DateTimeOffset after) : TimeProvider
    {
        private int calls;
        public override DateTimeOffset GetUtcNow() => Interlocked.Increment(ref calls) == 1 ? before : after;
    }

    [PostgreSqlFact]
    public async Task GameSummaryChargesDispatchDayWhenReservationCrossesMidnight()
    {
        await using var database = await Database.CreateAsync();
        await using var db = database.Open();
        var settings = SummarySettings(requests: 1);
        var before = new DateTimeOffset(2026, 12, 31, 23, 59, 59, TimeSpan.Zero);
        var service = new GameSummaryService(db, settings, new RatingClock { NowValue = before });
        await service.Sources.SetLicensedSourceAsync(1, "Game", SourceText, default);
        await service.DemandAsync(1, default);
        var fake = new SummaryHandler(() => Task.FromResult(SummaryResponse()));
        using var http = new HttpClient(fake);
        var worker = SummaryProcessor(db, settings, new MidnightClock(before, before.AddSeconds(1)), http);
        Assert.True(await worker.ProcessOneAsync(default)); // Released the old reservation, never sent.
        Assert.Equal(0, fake.Calls);
        Assert.True(await worker.ProcessOneAsync(default));
        Assert.Equal(1, fake.Calls);
        Assert.Collection(await db.GameSummaryDailyUsage.AsNoTracking().OrderBy(x => x.Day).ToListAsync(),
            yesterday => { Assert.Equal(0, yesterday.Requests); Assert.Equal(0L, yesterday.Tokens); Assert.Equal(0m, yesterday.CostUsd); },
            today => { Assert.Equal(1, today.Requests); Assert.Equal(24L, today.Tokens); Assert.Equal(0.00000825m, today.CostUsd); });
    }

    [PostgreSqlFact]
    public async Task GameSummaryRateLimitPausesOtherGamesAndStaleLeaseCannotPublish()
    {
        await using var database = await Database.CreateAsync();
        await using var db = database.Open();
        var settings = SummarySettings(concurrency: 1);
        var clock = new RatingClock();
        var service = new GameSummaryService(db, settings, clock);
        foreach (int id in new[] { 1, 2 })
        {
            await service.Sources.SetLicensedSourceAsync(id, "Game", SourceText, default);
            await service.DemandAsync(id, default);
        }
        var limited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        limited.Headers.RetryAfter = new(TimeSpan.FromMinutes(5));
        using var first = new HttpClient(new SummaryHandler(() => Task.FromResult(limited)));
        Assert.True(await SummaryProcessor(db, settings, clock, first).ProcessOneAsync(default));
        clock.NowValue = clock.NowValue.AddMinutes(4);
        using var ok = new HttpClient(new SummaryHandler(() => Task.FromResult(SummaryResponse())));
        var worker = SummaryProcessor(db, settings, clock, ok);
        Assert.False(await worker.ProcessOneAsync(default)); // Game 2 is already due with a free slot and ample budget.
        clock.NowValue = clock.NowValue.AddMinutes(1);
        var entered = Signal(); var resume = Signal();
        using var slow = new HttpClient(new SummaryHandler(async () =>
        {
            entered.TrySetResult();
            await resume.Task;
            return SummaryResponse("Игроки ищут старые артефакты.");
        }));
        await using var oldDb = database.Open();
        var old = SummaryProcessor(oldDb, settings, clock, slow).ProcessOneAsync(default);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        try
        {
            Assert.False(await worker.ProcessOneAsync(default)); // A different game is eligible but the slot is occupied.
            clock.NowValue = clock.NowValue.AddMinutes(2);
            Assert.True(await worker.ProcessOneAsync(default)); // Recover game 2's expired lease.
            Assert.True(await worker.ProcessOneAsync(default)); // Retry game 1 after its global 429.
        }
        finally { resume.TrySetResult(); }
        Assert.True(await old);
        Assert.All(await db.GameSummaries.AsNoTracking().ToArrayAsync(), x => Assert.Equal(SummaryText, x.ShortDescriptionRu));
        var usage = await db.GameSummaryDailyUsage.AsNoTracking().SingleAsync();
        int unknown = new OpenAiGameDescriptionClient(settings, ok).EstimateMaxTokens(
            new(GameDescriptionSource.Licensed, "Game", SourceText));
        Assert.Equal(4, usage.Requests);
        Assert.Equal(unknown + 3 * 24L, usage.Tokens);
        Assert.Equal(settings.Value.Rates!.CostUsd(unknown - 256, 256, unknown) + 3 * 0.00000825m, usage.CostUsd);
    }

    [PostgreSqlFact]
    public async Task GameSummaryMonthlyDollarsSerializeAcrossInstancesAndResetAtUtcMonthStart()
    {
        await using var database = await Database.CreateAsync();
        var settings = SummarySettings();
        var clock = new RatingClock { NowValue = new(2026, 6, 30, 23, 50, 0, TimeSpan.Zero) };
        using var http = new HttpClient(new SummaryHandler(() => Task.FromResult(SummaryResponse())));
        var input = new GameDescriptionInput(GameDescriptionSource.Licensed, "Game", SourceText);
        int estimate = new OpenAiGameDescriptionClient(settings, http).EstimateMaxTokens(input);
        var cost = settings.Value.Rates!.CostUsd(estimate - 256, 256, estimate);
        Assert.True(cost > 0m);
        await using var db = database.Open();
        db.GameSummaryDailyUsage.Add(new() { Day = new(2026, 6, 12), CostUsd = 10m - cost });
        await db.SaveChangesAsync();
        var service = new GameSummaryService(db, settings, clock);
        foreach (var id in new[] { 1, 2, 3 })
        {
            await service.Sources.SetLicensedSourceAsync(id, input.Title, input.Description, default);
            await service.DemandAsync(id, default);
        }
        var concurrent = await Task.WhenAll(Enumerable.Range(0, 3).Select(async _ =>
        {
            await using var workerDb = database.Open();
            return await SummaryProcessor(workerDb, settings, clock, http).ClaimAsync(default);
        }));
        Assert.Single(concurrent.OfType<GameSummaryProcessor.Attempt>());
        Assert.Equal(10m, await db.GameSummaryDailyUsage.SumAsync(x => x.CostUsd));
        // The first worker disappeared after reserving. A restart in the same month still sees that charge.
        await using var afterRestart = database.Open();
        var worker = SummaryProcessor(afterRestart, settings, clock, http);
        clock.NowValue = new(2026, 6, 30, 23, 59, 59, TimeSpan.Zero);
        Assert.False(await worker.ProcessOneAsync(default));
        var nextMonth = clock.NowValue.AddSeconds(1);
        Assert.All(await db.GameSummaries.AsNoTracking().ToArrayAsync(), x => Assert.Equal(nextMonth, x.NextAttemptAt));
        clock.NowValue = nextMonth;
        Assert.True(await worker.ProcessOneAsync(default));
        Assert.Equal(0.00000825m, (await db.GameSummaryDailyUsage.AsNoTracking().SingleAsync(x => x.Day == new DateOnly(2026, 7, 1))).CostUsd);
        Assert.Equal(10m, await db.GameSummaryDailyUsage.Where(x => x.Day < new DateOnly(2026, 7, 1)).SumAsync(x => x.CostUsd));
    }
}
