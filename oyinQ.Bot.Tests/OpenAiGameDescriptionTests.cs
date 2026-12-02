using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using oyinQ.Bot.Common.Options;
using oyinQ.Bot.Integrations.OpenAI;
using Xunit;

namespace oyinQ.Bot.Tests;

public class OpenAiGameDescriptionTests
{
    private const string Summary = "Игроки прокладывают маршруты между островами и обменивают товары.";
    private static readonly GameDescriptionInput Game = new(GameDescriptionSource.Licensed, "Island trade",
        "Players connect islands and trade goods.");

    [Fact]
    public async Task OneResponsesRequestContainsOnlyApprovedGameFieldsAndUsesPlainText()
    {
        var game = Game with { Title = "<i>Island trade</i>", Description = "Connect <b>islands</b> &amp; trade goods. extra." };
        var options = new OpenAiOptions { Enabled = true, ApiKey = "test-only", MaxSourceLength = 23 };
        int calls = 0, bytes = 0;
        using var http = Http(async (request, ct) =>
        {
            calls++;
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("https://api.openai.com/v1/responses", request.RequestUri!.AbsoluteUri);
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            Assert.Equal("application/json", request.Content!.Headers.ContentType?.MediaType);
            string body = await request.Content.ReadAsStringAsync(ct);
            bytes = Encoding.UTF8.GetByteCount(body);
            using var json = JsonDocument.Parse(body);
            var payload = json.RootElement;
            Assert.Equal(new[] { "input", "instructions", "max_output_tokens", "model", "reasoning", "service_tier", "store", "text" },
                payload.EnumerateObject().Select(x => x.Name).Order());
            Assert.Equal("gpt-6-luna", payload.GetProperty("model").GetString());
            Assert.Equal("default", payload.GetProperty("service_tier").GetString());
            Assert.False(payload.GetProperty("store").GetBoolean());
            Assert.Equal("none", payload.GetProperty("reasoning").GetProperty("effort").GetString());
            Assert.Equal("text", payload.GetProperty("text").GetProperty("format").GetProperty("type").GetString());
            Assert.Equal(256, payload.GetProperty("max_output_tokens").GetInt32());
            var instructions = payload.GetProperty("instructions").GetString();
            Assert.Contains("300 символов", instructions);
            Assert.Contains("Что это за игра?", instructions);
            Assert.Contains("без знания настольных терминов", instructions);
            Assert.Contains("между чем выбирают и что от этого меняется", instructions);
            Assert.Contains("какое ощущение от партии", instructions);
            Assert.Contains("опусти порядок хода", instructions);
            Assert.Contains("Опускай неподтверждённые жанр", instructions);
            using var data = JsonDocument.Parse(payload.GetProperty("input").GetString()!);
            Assert.Equal(new[] { "description", "title" }, data.RootElement.EnumerateObject().Select(x => x.Name).Order());
            Assert.Equal("Island trade", data.RootElement.GetProperty("title").GetString());
            Assert.Equal("Connect islands & trade", data.RootElement.GetProperty("description").GetString());
            return Json(HttpStatusCode.OK, Completed(Summary));
        });
        var client = new OpenAiGameDescriptionClient(Options.Create(options), http);
        var result = await client.GenerateAsync(game, default);
        Assert.Equal(1, calls);
        Assert.True(client.EstimateMaxTokens(game) >= bytes + options.MaxOutputTokens);
        Assert.Equal(GameDescriptionFailure.None, result.Failure);
        Assert.Equal(Summary, result.Text);
        Assert.Equal(new GameDescriptionUsage(150, 57, 11, 207), result.Usage);
    }

    [Fact]
    public async Task AlternativeModelNeedsItsOwnTariffAndCannotRaiseTheTenDollarCeiling()
    {
        using var http = Http((_, _) => throw new InvalidOperationException("Unexpected HTTP request."));
        foreach (var invalid in new[]
        {
            new OpenAiOptions { Enabled = true, ApiKey = "test", Model = "alternative" },
            new OpenAiOptions { Enabled = true, ApiKey = "test", Model = "alternative", PricingModel = "another",
                InputUsdPerMillionTokens = 2m, OutputUsdPerMillionTokens = 4m },
            new OpenAiOptions { Enabled = true, ApiKey = "test", PricingModel = "gpt-6-luna",
                InputUsdPerMillionTokens = 0.01m, OutputUsdPerMillionTokens = 0.50m },
            new OpenAiOptions { Enabled = true, ApiKey = "test", MonthlyBudgetUsd = 10.01m }
        })
        {
            var client = new OpenAiGameDescriptionClient(Options.Create(invalid), http);
            Assert.Equal(0, client.EstimateMaxTokens(Game));
            Assert.Equal(GameDescriptionFailure.InvalidConfiguration, (await client.GenerateAsync(Game, default)).Failure);
        }
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["OpenAI:Enabled"] = "true", ["OpenAI:ApiKey"] = "test", ["OpenAI:Model"] = "alternative",
            ["OpenAI:PricingModel"] = "alternative", ["OpenAI:InputUsdPerMillionTokens"] = "2",
            ["OpenAI:OutputUsdPerMillionTokens"] = "4", ["OpenAI:MonthlyBudgetUsd"] = "9.5"
        }).Build();
        var valid = OpenAiOptions.FromConfiguration(config);
        Assert.True(valid.IsAvailable);
        Assert.Equal(9.5m, valid.MonthlyBudgetUsd);
        // Any excess unclassified tokens are charged at the higher of the two rates.
        Assert.Equal(0.000024m, valid.Rates!.CostUsd(2, 3, 7));
    }

    [Theory]
    [InlineData(false, "stub", GameDescriptionSource.Licensed, "Something.", GameDescriptionFailure.Disabled)]
    [InlineData(true, "", GameDescriptionSource.Licensed, "Something.", GameDescriptionFailure.MissingKey)]
    [InlineData(true, "stub", GameDescriptionSource.BoardGameGeek, "BGG.", GameDescriptionFailure.ForbiddenSource)]
    [InlineData(true, "stub", (GameDescriptionSource)0, "Unknown.", GameDescriptionFailure.ForbiddenSource)]
    [InlineData(true, "stub", GameDescriptionSource.Owned, " <p> </p> ", GameDescriptionFailure.EmptySource)]
    [InlineData(true, "stub", GameDescriptionSource.Licensed, "Contact @fixture_name.", GameDescriptionFailure.ForbiddenSource)]
    [InlineData(true, "stub", GameDescriptionSource.Owned, "tg://user?id=111222333", GameDescriptionFailure.ForbiddenSource)]
    public async Task UnavailableAndUnapprovedInputsNeverMakeAnHttpRequest(bool enabled, string key,
        GameDescriptionSource source, string description, GameDescriptionFailure expected)
    {
        using var http = Http((_, _) => throw new InvalidOperationException("Unexpected HTTP request."));
        var client = new OpenAiGameDescriptionClient(Options.Create(new OpenAiOptions { Enabled = enabled, ApiKey = key }), http);
        var game = Game with { Source = source, Description = description };
        Assert.Equal(0, client.EstimateMaxTokens(game));
        Assert.Equal(expected, client.CheckInput(game));
        Assert.Equal(expected, (await client.GenerateAsync(game, default)).Failure);
    }

    [Theory]
    [InlineData(401, "invalid_api_key", GameDescriptionFailure.Unauthorized)]
    [InlineData(403, "forbidden", GameDescriptionFailure.Unauthorized)]
    [InlineData(429, "rate_limit_exceeded", GameDescriptionFailure.RateLimited)]
    [InlineData(429, "insufficient_quota", GameDescriptionFailure.InsufficientQuota)]
    [InlineData(404, "model_not_found", GameDescriptionFailure.ModelUnavailable)]
    [InlineData(400, "unsupported_value", GameDescriptionFailure.InvalidConfiguration)]
    [InlineData(500, "server_error", GameDescriptionFailure.Temporary)]
    [InlineData(503, null, GameDescriptionFailure.Temporary)]
    public async Task ReportsHttpFailuresWithoutRetryingOrSwitchingModels(int status, string? code,
        GameDescriptionFailure expected)
    {
        int calls = 0;
        using var http = Http(async (request, ct) =>
        {
            calls++;
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            Assert.Equal("gpt-5.6-luna", body.RootElement.GetProperty("model").GetString());
            Assert.Equal("low", body.RootElement.GetProperty("reasoning").GetProperty("effort").GetString());
            var response = Json((HttpStatusCode)status, code is null ? "<html>Unavailable</html>" :
                JsonSerializer.Serialize(new { error = new { code, message = "private upstream diagnostics" } }));
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(73));
            return response;
        });
        var client = new OpenAiGameDescriptionClient(Options.Create(new OpenAiOptions
            { Enabled = true, ApiKey = "stub", Model = "gpt-5.6-luna", ReasoningEffort = "low", AllowBggContent = true }), http);
        var result = await client.GenerateAsync(Game with { Source = GameDescriptionSource.BoardGameGeek }, default);
        Assert.Equal(1, calls);
        Assert.Equal(expected, result.Failure);
        Assert.Equal(TimeSpan.FromSeconds(73), result.RetryAfter);
        Assert.Null(result.Text);
    }

    [Fact]
    public async Task TimeoutNetworkFailureAndCallerCancellationHaveDifferentOutcomes()
    {
        using var delayed = Http(async (_, ct) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return Json(HttpStatusCode.OK, Completed(Summary));
        });
        using var offline = Http((_, _) => throw new HttpRequestException());
        var settings = Options.Create(new OpenAiOptions { Enabled = true, ApiKey = "stub", TimeoutSeconds = 1 });
        var client = new OpenAiGameDescriptionClient(settings, delayed);
        Assert.Equal(GameDescriptionFailure.Timeout, (await client.GenerateAsync(Game, default)).Failure);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GenerateAsync(Game, cancelled.Token));
        Assert.Equal(GameDescriptionFailure.Temporary,
            (await new OpenAiGameDescriptionClient(settings, offline).GenerateAsync(Game, default)).Failure);
    }

    [Theory]
    [InlineData("incomplete", "output_text", Summary)]
    [InlineData("completed", "refusal", "Мне жаль, но я не могу выполнить запрос.")]
    [InlineData("completed", "output_text", "Игроки собирают")]
    [InlineData("completed", "output_text", "Players trade goods between islands.")]
    [InlineData("completed", "output_text", "Вот краткое описание. Игроки торгуют товарами.")]
    [InlineData("completed", "output_text", "Вы плывёте между островами и доставляете посылки. О других правилах и условиях победы источник не сообщает.")]
    [InlineData("completed", "output_text", "Вы плывёте между островами и доставляете посылки. Других правил в описании нет.")]
    [InlineData("completed", "output_text", "# Торговля\nИгроки торгуют между островами.")]
    [InlineData("completed", "output_text", "Игроки **прокладывают** пути.")]
    [InlineData("completed", "output_text", "Игроки прокладывают пути. Потом они торгуют. Грузы приносят деньги. Богатейший купец побеждает.")]
    [InlineData("completed", "output_text", "Игроки прокладывают пути, чтобы.")]
    [InlineData("completed", "output_text", "Игроки торгуют...")]
    public async Task InvalidOrIncompleteOutputIsDiscardedAndUsageIsReported(string status, string type, string text)
    {
        using var http = Http((_, _) => Task.FromResult(Json(HttpStatusCode.OK, Completed(text, status, type))));
        var client = new OpenAiGameDescriptionClient(Options.Create(new OpenAiOptions { Enabled = true, ApiKey = "stub" }), http);
        var result = await client.GenerateAsync(Game, default);
        Assert.Null(result.Text);
        Assert.Equal(GameDescriptionFailure.InvalidResponse, result.Failure);
        Assert.Equal(207, result.Usage?.TotalTokens);
    }

    [Fact]
    public async Task ACompleteThreeSentenceSummaryIsAccepted()
    {
        const string text = "Это соревновательная игра про торговые маршруты. Игроки соединяют острова и выбирают, какие грузы продать. Побеждает самый богатый купец.";
        using var http = Http((_, _) => Task.FromResult(Json(HttpStatusCode.OK, Completed(text))));
        var client = new OpenAiGameDescriptionClient(Options.Create(new OpenAiOptions { Enabled = true, ApiKey = "stub" }), http);

        var result = await client.GenerateAsync(Game, default);

        Assert.Equal(GameDescriptionFailure.None, result.Failure);
        Assert.Equal(text, result.Text);
    }

    [Fact]
    public async Task OnlyApprovedBggTaxonomyIsIncludedInTheRequest()
    {
        var sent = new List<JsonElement>();
        using var http = Http(async (request, ct) =>
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            using var data = JsonDocument.Parse(body.RootElement.GetProperty("input").GetString()!);
            sent.Add(data.RootElement.Clone());
            return Json(HttpStatusCode.OK, Completed(Summary));
        });
        var client = new OpenAiGameDescriptionClient(Options.Create(new OpenAiOptions
            { Enabled = true, ApiKey = "stub", AllowBggContent = true }), http);
        var provider = Game with { Source = GameDescriptionSource.BoardGameGeek,
            Mechanics = ["Network and Route Building", "<b>Auction / Bidding</b>", "Auction / Bidding", "@fixture_name"],
            Categories = ["Transportation"], Subdomains = ["Strategy Games"] };

        Assert.Equal(GameDescriptionFailure.None, (await client.GenerateAsync(provider, default)).Failure);
        Assert.Equal(GameDescriptionFailure.None,
            (await client.GenerateAsync(provider with { Source = GameDescriptionSource.Licensed }, default)).Failure);

        Assert.Equal(new[] { "categories", "description", "mechanics", "subdomains", "title" }, sent[0].EnumerateObject().Select(x => x.Name).Order());
        Assert.Equal(new[] { "Auction / Bidding", "Network and Route Building" },
            sent[0].GetProperty("mechanics").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal("Transportation", sent[0].GetProperty("categories")[0].GetString());
        Assert.Equal("Strategy Games", sent[0].GetProperty("subdomains")[0].GetString());
        Assert.Equal(new[] { "description", "title" }, sent[1].EnumerateObject().Select(x => x.Name).Order());
    }

    [Fact]
    public void LengthAppliesWithoutCuttingOutputAndFallbackPreservesCompleteSentences()
    {
        Assert.False(GameDescriptionText.IsValidRussian(Summary, Summary.Length - 1));
        Assert.True(GameDescriptionText.IsValidRussian(Summary, Summary.Length));
        Assert.True(GameDescriptionText.IsValidRussian("Игроки движутся по карте. На островах они торгуют.", 300));
        const string first = "Dr. Finch sails between distant islands.";
        var original = $"{first} Players buy goods. A storm follows.";
        Assert.Equal(first, GameDescriptionText.Fallback($"<b>{first}</b> Players buy goods.", first.Length));
        Assert.Null(GameDescriptionText.Fallback(original, first.Length - 1));
        Assert.Equal($"{first} Players buy goods.", GameDescriptionText.Fallback(original, 300));
        Assert.Null(GameDescriptionText.Fallback("Start with an unfinished clause", 300));
        Assert.Equal(first, GameDescriptionText.FullFallback(first, first.Length));
        Assert.Null(GameDescriptionText.FullFallback(original, first.Length));
        Assert.Null(GameDescriptionText.FullFallback("Players <b>trade</b> goods.", 300));
        Assert.Null(GameDescriptionText.CleanSource("<script>private()</script>", 100));
        Assert.Equal("A", GameDescriptionText.CleanSource("A🎲B", 2));
    }

    [Fact]
    public void MalformedOptionalSettingsDisableOnlyGeneration()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["OpenAI:Enabled"] = "true", ["OpenAI:ApiKey"] = "stub", ["OpenAI:MaxOutputTokens"] = "invalid"
        }).Build();
        Assert.Equal(GameDescriptionFailure.InvalidConfiguration, OpenAiOptions.FromConfiguration(config).ConfigurationFailure);
        Assert.Equal(GameDescriptionFailure.InvalidConfiguration, new OpenAiOptions
            { Enabled = true, ApiKey = "stub", MaxConcurrency = 0 }.ConfigurationFailure);
    }

    private static string Completed(string text, string status = "completed", string type = "output_text") =>
        JsonSerializer.Serialize(new
        {
            status,
            output = new[] { new { type = "message", role = "assistant", status = "completed", content = new[] { new { type, text } } } },
            usage = new { input_tokens = 150, output_tokens = 57, output_tokens_details = new { reasoning_tokens = 11 }, total_tokens = 207 }
        });

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static HttpClient Http(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> reply) =>
        new(new Stub(reply));

    private sealed class Stub(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => reply(request, ct);
    }
}
