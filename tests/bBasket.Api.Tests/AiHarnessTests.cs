using System.ClientModel;
using System.ClientModel.Primitives;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using bBasket.Infrastructure.Ai;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OpenAI;
using Xunit;

namespace bBasket.Api.Tests;

public sealed class AiHarnessTests
{
    private const string Receipt = """
        {"merchant":{"chainName":null,"legalName":null,"vatNumber":null,"storeAddress":null,"storeCode":null,"evidence":[]},
         "document":{"localDate":null,"localTime":null,"timezone":null,"number":null,"currency":"EUR","total":"1.00","taxTotal":null,
          "evidence":{"localDate":null,"total":null,"number":null,"localTime":null,"currency":null}},
         "coverage":{"pages":[0],"incomplete":false},
         "fragments":[{"fragmentId":"p0-1","pageIndex":0,"segmentId":null,"order":1,"rawText":"LAT. INT. 8,00","bbox":null}],
         "lines":[{"sequence":1,"rawText":"LAT. INT. 8,00","kind":"Product","quantity":null,"quantitySource":"Unknown","saleUnit":null,
          "unitPrice":null,"unitPriceSource":"Unknown","lineAmount":"8.00","vatRate":null,"printedProductCode":null,"pageIndex":0,"fragmentIds":["p0-1"]}],
         "adjustments":[],"payments":[],"warnings":[]}
        """;
    private static readonly AiModelPin Pin = new(AiSpecialist.ReceiptExtractor, AiProviderKind.Sparky,
        "synthetic", "synthetic-model", true, "receipt-extract-v1");
    private static readonly AiInput Image = new("SYNTHETIC PRIVATE INPUT", [new(new byte[] { 7, 3, 2 }, "image/png")]);

    [Fact]
    public async Task Pinned_SDK_bridge_sends_strict_multimodal_schema_and_preserves_unreconciled_amounts()
    {
        using var transport = new SyntheticTransport();
        using var http = new HttpClient(transport);
        var provider = Client(http);
        Assert.Equal("synthetic-model", Assert.Single(await provider.DiscoverAsync(default)));
        var log = new RecordingLogger();
        var harness = new AiHarness(provider, log);
        var result = await harness.RunAsync(AiContracts.Receipt, Pin, Guid.NewGuid(), Image, default);
        Assert.Null(result.Failure);
        Assert.NotNull(result.Value);
        Assert.Equal("LAT. INT. 8,00", Assert.Single(result.Value.Fragments).RawText);
        Assert.Equal("1.00", result.Value.Document.Total);
        Assert.Equal("8.00", Assert.Single(result.Value.Lines).LineAmount);
        Assert.Equal(1, transport.InferenceCalls);
        var logged = Assert.Single(log.Messages);
        Assert.DoesNotContain("LAT. INT.", logged, StringComparison.Ordinal);
        Assert.DoesNotContain(Image.Text, logged, StringComparison.Ordinal);
        Assert.DoesNotContain(Pin.ServerModelId, logged, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[100,200,600,300]", 0.1, 0.2, 0.5, 0.1)]
    [InlineData("[600,300,100,200]", 0, 0, 0, 0)]
    [InlineData("[0,0,1000,1000]", 0, 0, 1, 1)]
    public async Task Model_bbox_2d_is_converted_to_the_canonical_normalized_box_at_the_provider_boundary(string bbox,
        double x, double y, double width, double height)
    {
        var body = Receipt.Replace("\"bbox\":null", $"\"bbox\":{bbox}", StringComparison.Ordinal);
        var harness = new AiHarness(new Replay(body), NullLogger<AiHarness>.Instance);
        var result = await harness.RunAsync(AiContracts.Receipt, Pin, Guid.NewGuid(), Image, default);
        Assert.Null(result.Failure);
        var box = Assert.Single(result.Value!.Fragments).Bbox!;
        Assert.Equal((decimal)x, box.X);
        Assert.Equal((decimal)y, box.Y);
        Assert.Equal((decimal)width, box.Width);
        Assert.Equal((decimal)height, box.Height);
    }

    [Theory]
    [InlineData("{\"x\":0.1,\"y\":0.2,\"width\":0.3,\"height\":0.1}")]
    [InlineData("[0,0,1001,10]")]
    [InlineData("[0,0,10]")]
    public async Task Model_boxes_outside_the_compact_contract_are_rejected(string bbox)
    {
        var body = Receipt.Replace("\"bbox\":null", $"\"bbox\":{bbox}", StringComparison.Ordinal);
        var harness = new AiHarness(new Replay(body), NullLogger<AiHarness>.Instance);
        var result = await harness.RunAsync(AiContracts.Receipt, Pin, Guid.NewGuid(), Image, default);
        Assert.Equal(AiFailureCode.InvalidSchema, result.Failure?.Code);
    }

    [Theory]
    [InlineData("length", "synthetic-model", 200, AiFailureCode.Truncated)]
    [InlineData("stop", "unexpected-model", 200, AiFailureCode.Unavailable)]
    [InlineData("stop", "synthetic-model", 429, AiFailureCode.RateLimited)]
    public async Task Adapter_rejects_truncation_wrong_model_and_rate_limit_without_retry(string finish, string model,
        int status, AiFailureCode expected)
    {
        using var transport = new SyntheticTransport(finish, model, status);
        using var http = new HttpClient(transport);
        var harness = new AiHarness(Client(http), NullLogger<AiHarness>.Instance);
        var result = await harness.RunAsync(AiContracts.Receipt, Pin, Guid.NewGuid(), Image, default);
        Assert.Equal(expected, result.Failure?.Code);
        Assert.Equal(1, transport.InferenceCalls);
        if (status == 429) Assert.Equal(TimeSpan.FromSeconds(17), result.Failure?.RetryAfter);
    }

    [Theory]
    [InlineData("{}", AiFailureCode.InvalidSchema)]
    [InlineData("{", AiFailureCode.MalformedOutput)]
    [InlineData("{\"bases\":[],\"bases\":[],\"warnings\":[]}", AiFailureCode.MalformedOutput)]
    [InlineData("{\"bases\":[],\"warnings\":[],\"extra\":true}", AiFailureCode.InvalidSchema)]
    public async Task Replay_rejects_invalid_JSON_and_schema(string body, AiFailureCode expected)
    {
        var harness = new AiHarness(new Replay(body), NullLogger<AiHarness>.Instance);
        var pin = Pin with { Specialist = AiSpecialist.NutritionExtractor, Version = AiContracts.Nutrition.Version };
        var result = await harness.RunAsync(AiContracts.Nutrition, pin, Guid.NewGuid(), Image, default);
        Assert.Equal(expected, result.Failure?.Code);
    }

    [Theory]
    [InlineData("1.00")]
    [InlineData("1,00")]
    [InlineData("1e3")]
    public async Task Receipt_amounts_require_bounded_invariant_decimal_strings(string amount)
    {
        var harness = new AiHarness(new Replay(Receipt.Replace("\"1.00\"", $"\"{amount}\"", StringComparison.Ordinal)),
            NullLogger<AiHarness>.Instance);
        var result = await harness.RunAsync(AiContracts.Receipt, Pin, Guid.NewGuid(), Image, default);
        if (amount == "1.00") Assert.Equal(amount, result.Value?.Document.Total);
        else Assert.Equal(AiFailureCode.InvalidSchema, result.Failure?.Code);
    }

    [Fact]
    public async Task Fake_is_schema_valid_partial_and_resolver_rejects_unlisted_IDs()
    {
        var fake = new AiHarness(new FakeAiProvider(), NullLogger<AiHarness>.Instance);
        var result = await fake.RunAsync(AiContracts.Receipt, Pin with { Provider = AiProviderKind.Fake }, Guid.NewGuid(), Image, default);
        Assert.True(result.Value?.Coverage.Incomplete);
        Assert.Empty(result.Value!.Lines);
        var correlation = Guid.NewGuid().ToString();
        var invented = Guid.NewGuid().ToString();
        var replay = new AiHarness(new Replay($$"""
            {"decisions":[{"lineId":"{{correlation}}","decision":"Candidate","candidateProductId":"{{invented}}",
            "candidateFormatId":null,"proposedName":null,"proposedBrand":null,"proposedFormat":null,"evidenceRefs":[],"reason":null,"uncertainty":null}]}
            """), NullLogger<AiHarness>.Instance);
        var rejected = await replay.RunAsync(AiContracts.Products,
            Pin with { Specialist = AiSpecialist.ProductResolver, Version = AiContracts.Products.Version }, Guid.NewGuid(),
            new AiInput("synthetic", [], new HashSet<string> { correlation }, new HashSet<string>()), default);
        Assert.Equal(AiFailureCode.InvalidOutputReference, rejected.Failure?.Code);
        var emptyMerchandise = await fake.RunAsync(AiContracts.Merchandise,
            Pin with { Specialist = AiSpecialist.MerchandiseClassifier, Version = AiContracts.Merchandise.Version },
            Guid.NewGuid(), new AiInput("synthetic", []), default);
        Assert.NotNull(emptyMerchandise.Value);
    }

    [Fact]
    public async Task Sparky_requires_explicit_endpoint_and_cancellation_does_not_invoke_provider()
    {
        var settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Ai:Mode"] = "Sparky"
        }).Build();
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddAiHarness(settings));
        var replay = new Replay(Receipt);
        var harness = new AiHarness(replay, NullLogger<AiHarness>.Instance);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var result = await harness.RunAsync(AiContracts.Receipt, Pin, Guid.NewGuid(), Image, cancellation.Token);
        Assert.Equal(AiFailureCode.Cancelled, result.Failure?.Code);
        Assert.Equal(0, replay.Calls);
    }

    [Fact]
    public async Task Invalid_schema_reports_keywords_and_paths_without_model_values()
    {
        var body = Receipt.Replace("\"vatRate\":null", """ "vatRate":"x?!@#", "PRIVATE-MODEL-KEY":"HIDDEN!?@" """,
            StringComparison.Ordinal);
        var harness = new AiHarness(new Replay(body), NullLogger<AiHarness>.Instance);
        var result = await harness.RunAsync(AiContracts.Receipt, Pin, Guid.NewGuid(), Image, default);
        Assert.Equal(AiFailureCode.InvalidSchema, result.Failure?.Code);
        Assert.False(string.IsNullOrWhiteSpace(result.Failure?.Detail));
        Assert.DoesNotContain("PRIVATE-MODEL-KEY", result.Failure!.Detail);
        Assert.DoesNotContain("HIDDEN!?@", result.Failure.Detail);
        Assert.DoesNotContain("?!@#", result.Failure.Detail);
    }

    [Theory]
    [InlineData("22.5", true)]
    [InlineData("\"22%\"", false)]
    [InlineData("\"22.5\"", false)]
    [InlineData("-1", false)]
    [InlineData("22.12345", false)]
    public async Task Receipt_vat_rate_accepts_only_bounded_json_numbers(string token, bool valid)
    {
        var body = Receipt.Replace("\"vatRate\":null", $"\"vatRate\":{token}", StringComparison.Ordinal);
        var harness = new AiHarness(new Replay(body), NullLogger<AiHarness>.Instance);
        var result = await harness.RunAsync(AiContracts.Receipt, Pin, Guid.NewGuid(), Image, default);
        if (valid) Assert.Equal(22.5m, Assert.Single(result.Value!.Lines).VatRate);
        else Assert.Equal(AiFailureCode.InvalidSchema, result.Failure?.Code);
    }

    [Fact]
    public async Task Disable_thinking_handler_adds_template_flag_only_to_chat_requests()
    {
        var capture = new CaptureTransport();
        using var http = new HttpClient(new DisableThinkingHandler(capture));
        await http.PostAsJsonAsync("https://synthetic.invalid/v1/chat/completions", new { model = "synthetic-model" });
        await http.PostAsJsonAsync("https://synthetic.invalid/v1/other", new { model = "synthetic-model" });
        using var chat = JsonDocument.Parse(capture.Bodies[0]);
        Assert.False(chat.RootElement.GetProperty("chat_template_kwargs").GetProperty("enable_thinking").GetBoolean());
        Assert.Equal("synthetic-model", chat.RootElement.GetProperty("model").GetString());
        using var other = JsonDocument.Parse(capture.Bodies[1]);
        Assert.False(other.RootElement.TryGetProperty("chat_template_kwargs", out _));
    }

    private sealed class CaptureTransport : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Bodies.Add(await request.Content!.ReadAsStringAsync(token));
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    private static OpenAiCompatibleProvider Client(HttpClient transport) => new(new OpenAIClient(
        new ApiKeyCredential("synthetic-test-only"), new OpenAIClientOptions
        {
            Endpoint = new Uri("https://synthetic.invalid/v1"), RetryPolicy = new ClientRetryPolicy(0),
            Transport = new HttpClientPipelineTransport(transport)
        }));

    private sealed class Replay(string body) : IAiProvider
    {
        public int Calls { get; private set; }
        public Task<AiProviderResult> InvokeAsync(AiRequest request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new AiProviderResult(body, null));
        }
    }

    private sealed class RecordingLogger : ILogger<AiHarness>
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));
    }

    private sealed class SyntheticTransport(string finish = "stop", string model = "synthetic-model", int status = 200)
        : HttpMessageHandler
    {
        public int InferenceCalls { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Equal("synthetic.invalid", request.RequestUri?.Host);
            if (request.Method == HttpMethod.Get)
            {
                Assert.Equal("/v1/models", request.RequestUri?.AbsolutePath);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new
                {
                    @object = "list", data = new[] { new { id = "synthetic-model", @object = "model", created = 0, owned_by = "test" } }
                }) };
            }
            InferenceCalls++;
            Assert.Equal("/v1/chat/completions", request.RequestUri?.AbsolutePath);
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var body = json.RootElement;
            var content = body.GetProperty("messages")[1].GetProperty("content");
            Assert.Equal("data:image/png;base64,BwMC", content[1].GetProperty("image_url").GetProperty("url").GetString());
            var format = body.GetProperty("response_format");
            Assert.Equal("json_schema", format.GetProperty("type").GetString());
            Assert.True(format.GetProperty("json_schema").GetProperty("strict").GetBoolean());
            Assert.False(body.TryGetProperty("tools", out _));

            if (status == 429)
            {
                var limited = new HttpResponseMessage(HttpStatusCode.TooManyRequests)
                    { Content = JsonContent.Create(new { error = new { message = "synthetic rate limit" } }) };
                limited.Headers.Add("Retry-After", "17");
                return limited;
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new
            {
                id = "synthetic-chat", @object = "chat.completion", created = 0, model,
                choices = new[] { new { index = 0, message = new { role = "assistant", content = Receipt }, finish_reason = finish } }
            }) };
        }
    }
}
