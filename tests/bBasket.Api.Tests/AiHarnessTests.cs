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
        {"facts":{"merchant":null,"legalName":null,"vatNumber":null,"address":null,"date":null,"time":null,"number":null,
                  "currency":null,"total":{"refs":["L001"],"token":"N001"}},
         "events":[{"kind":"Item","refs":["L001"],"amount":"N001","quantity":null,"unitPrice":null,"vatRate":null,"method":null,"parent":null}]}
        """;
    private const string Layout = "image_index=0 text [100, 200, 600, 300]\nLAT. INT. 8,00";
    private static readonly AiModelPin Pin = new(AiSpecialist.ReceiptExtractor, AiProviderKind.Sparky,
        "synthetic", "synthetic-model", true, AiContracts.Receipt.Version);
    private static readonly AiModelPin LayoutPin = new(AiSpecialist.ReceiptTranscriber, AiProviderKind.Sparky,
        "synthetic", "synthetic-model", false, AiContracts.ReceiptLayout.Version);
    private static readonly AiInput Text = new("SYNTHETIC PRIVATE INPUT", []);
    private static readonly AiInput Image = new("", [new(new byte[] { 7, 3, 2 }, "image/png")]);

    [Fact]
    public void Receipt_interpreter_v5_answers_facts_as_an_object_and_keeps_the_amount_token_and_info_rules_of_v4()
    {
        Assert.Equal("receipt-interpret-v5", AiContracts.Receipt.Version);
        var schema = AiContracts.Receipt.Schema.GetRawText();
        foreach (var expected in new[] { "\"Note\"", "\"parent\"", "\"legalName\"", "\"vatNumber\"", "\"Info\"", "\"Voucher\"" })
            Assert.Contains(expected, schema, StringComparison.Ordinal);
        var instructions = string.Join(' ', AiContracts.Receipt.Instructions.Split('\n', StringSplitOptions.TrimEntries));
        // Without this sentence the v3 wording made the interpreter name amount tokens of later rows (live R3 replay).
        Assert.Contains("its amount token is listed in one of those two fragments", instructions, StringComparison.Ordinal);
        Assert.Contains("as an Info event with refs only", instructions, StringComparison.Ordinal);
        // v5: one event per printed row, an unreadable amount is an Item with a null amount, cash is never an applied payment.
        Assert.Contains("Never merge rows in one event", instructions, StringComparison.Ordinal);
        Assert.Contains("then give the Item with amount null", instructions, StringComparison.Ordinal);
        Assert.Contains("Cash is never an AppliedPayment", instructions, StringComparison.Ordinal);
    }

    [Fact]
    public void Earlier_interpreter_schemas_stay_available_and_unchanged()
    {
        string Resource(string version)
        {
            using var stream = typeof(AiContracts).Assembly.GetManifestResourceStream($"bBasket.Infrastructure.Ai.Schemas.{version}.json")!;
            return JsonDocument.Parse(stream).RootElement.GetRawText();
        }
        Assert.Equal(Resource("receipt-interpret-v3"), Resource("receipt-interpret-v4"));
        Assert.DoesNotContain("\"Note\"", Resource("receipt-interpret-v4"), StringComparison.Ordinal);
        Assert.NotEqual(Resource("receipt-interpret-v4"), AiContracts.Receipt.Schema.GetRawText());
    }

    [Fact]
    public async Task Pinned_SDK_bridge_sends_strict_text_schema_and_native_layout_prompt_with_image()
    {
        using var transport = new SyntheticTransport();
        using var http = new HttpClient(transport);
        var provider = Client(http);
        Assert.Equal("synthetic-model", Assert.Single(await provider.DiscoverAsync(default)));
        var log = new RecordingLogger();
        var harness = new AiHarness(provider, log);
        var result = await harness.RunAsync(AiContracts.Receipt, Pin, Guid.NewGuid(), Text, default);
        Assert.Null(result.Failure);
        var item = Assert.Single(result.Value!.Events);
        Assert.Equal(("Item", "N001"), (item.Kind, item.Amount));

        using var layoutTransport = new SyntheticTransport(content: Layout);
        using var layoutHttp = new HttpClient(layoutTransport);
        var layout = await new AiHarness(Client(layoutHttp), log).RunAsync(AiContracts.ReceiptLayout, LayoutPin, Guid.NewGuid(), Image, default);
        var line = Assert.Single(layout.Value!.Lines);
        Assert.Equal(("LAT. INT. 8,00", new AiBoundingBox(.1m, .2m, .5m, .1m)), (line.Text, line.Bbox));
        Assert.Equal(2, transport.InferenceCalls + layoutTransport.InferenceCalls);
        Assert.Equal(2, log.Messages.Count);
        Assert.All(log.Messages, logged =>
        {
            Assert.DoesNotContain("LAT. INT.", logged, StringComparison.Ordinal);
            Assert.DoesNotContain(Text.Text, logged, StringComparison.Ordinal);
            Assert.DoesNotContain(Pin.ServerModelId, logged, StringComparison.Ordinal);
        });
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
        var result = await harness.RunAsync(AiContracts.Receipt, Pin, Guid.NewGuid(), Text, default);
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

    [Fact]
    public async Task Receipt_contracts_require_their_input_modality()
    {
        var harness = new AiHarness(new Replay(Receipt), NullLogger<AiHarness>.Instance);
        Assert.Equal(AiFailureCode.InvalidInput, (await harness.RunAsync(AiContracts.Receipt, Pin, Guid.NewGuid(), Image, default)).Failure?.Code);
        Assert.Equal(AiFailureCode.InvalidInput, (await harness.RunAsync(AiContracts.ReceiptLayout, LayoutPin, Guid.NewGuid(), Text, default)).Failure?.Code);
    }

    [Fact]
    public async Task Fake_is_schema_valid_partial_and_resolver_rejects_unlisted_IDs()
    {
        var fake = new AiHarness(new FakeAiProvider(), NullLogger<AiHarness>.Instance);
        var layout = await fake.RunAsync(AiContracts.ReceiptLayout, LayoutPin with { Provider = AiProviderKind.Fake }, Guid.NewGuid(), Image, default);
        Assert.Single(layout.Value!.Lines);
        var result = await fake.RunAsync(AiContracts.Receipt, Pin with { Provider = AiProviderKind.Fake }, Guid.NewGuid(), Text, default);
        Assert.Empty(result.Value!.Events);
        var correlation = Guid.NewGuid().ToString();
        var invented = Guid.NewGuid().ToString();
        var replay = new AiHarness(new Replay($$"""
            {"decisions":[{"lineId":"{{correlation}}","decision":"Candidate","candidateProductId":"{{invented}}",
            "candidateFormatId":null,"proposedName":null,"proposedBrand":null,"proposedFormat":null,"proposedVariant":null,"evidenceRefs":[],"reason":null,"uncertainty":null}]}
            """), NullLogger<AiHarness>.Instance);
        var rejected = await replay.RunAsync(AiContracts.Products,
            Pin with { Specialist = AiSpecialist.ProductResolver, Version = AiContracts.Products.Version }, Guid.NewGuid(),
            new AiInput("synthetic", [], new HashSet<string> { Guid.NewGuid().ToString() }, new HashSet<string>()), default);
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
        var result = await harness.RunAsync(AiContracts.Receipt, Pin, Guid.NewGuid(), Text, cancellation.Token);
        Assert.Equal(AiFailureCode.Cancelled, result.Failure?.Code);
        Assert.Equal(0, replay.Calls);
    }

    [Fact]
    public async Task Invalid_schema_reports_keywords_and_paths_without_model_values()
    {
        var body = Receipt.Replace("\"method\":null", """ "method":"x?!@#", "PRIVATE-MODEL-KEY":"HIDDEN!?@" """,
            StringComparison.Ordinal);
        var harness = new AiHarness(new Replay(body), NullLogger<AiHarness>.Instance);
        var result = await harness.RunAsync(AiContracts.Receipt, Pin, Guid.NewGuid(), Text, default);
        Assert.Equal(AiFailureCode.InvalidSchema, result.Failure?.Code);
        Assert.False(string.IsNullOrWhiteSpace(result.Failure?.Detail));
        Assert.DoesNotContain("PRIVATE-MODEL-KEY", result.Failure!.Detail);
        Assert.DoesNotContain("HIDDEN!?@", result.Failure.Detail);
        Assert.DoesNotContain("?!@#", result.Failure.Detail);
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

    private sealed class SyntheticTransport(string finish = "stop", string model = "synthetic-model", int status = 200,
        string content = Receipt) : HttpMessageHandler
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
            var messages = body.GetProperty("messages");
            if (content == Receipt)
            {
                // Interpreter: system rules, text-only evidence, strict JSON schema.
                Assert.Equal("system", messages[0].GetProperty("role").GetString());
                Assert.DoesNotContain("image_url", messages[1].GetRawText(), StringComparison.Ordinal);
                var format = body.GetProperty("response_format");
                Assert.Equal("json_schema", format.GetProperty("type").GetString());
                Assert.True(format.GetProperty("json_schema").GetProperty("strict").GetBoolean());
            }
            else
            {
                // Transcriber: one user turn with the native prompt and the image, plain-text answer.
                var turn = Assert.Single(messages.EnumerateArray()).GetProperty("content");
                Assert.StartsWith("Parse this document into layout regions", turn[0].GetProperty("text").GetString(), StringComparison.Ordinal);
                Assert.Equal("data:image/png;base64,BwMC", turn[1].GetProperty("image_url").GetProperty("url").GetString());
                Assert.True(!body.TryGetProperty("response_format", out var format) || format.GetProperty("type").GetString() == "text");
            }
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
                choices = new[] { new { index = 0, message = new { role = "assistant", content }, finish_reason = finish } }
            }) };
        }
    }
}
