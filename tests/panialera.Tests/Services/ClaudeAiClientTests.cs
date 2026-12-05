using System.Net;
using System.Text;
using System.Text.Json;
using panialera.Services;

namespace panialera.Tests.Services;

// The real provider client against canned HTTP answers: nothing leaves the machine.
public class ClaudeAiClientTests
{
    private const string Key = "sk-ant-test-secreta-123";

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            Body = request.Content == null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return await answer(request, cancellationToken);
        }
    }

    private static StubHandler Answering(HttpStatusCode status, string body) =>
        new((_, _) => Task.FromResult(new HttpResponseMessage(status)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        }));

    private static ClaudeAiClient Client(StubHandler handler, TimeSpan? timeout = null) =>
        new(Key, timeout ?? TimeSpan.FromSeconds(10), new HttpClient(handler), maxRetries: 0);

    private static AiRequest Request(string model = "claude-opus-5-5") =>
        new(model, "high", "sistema", "datos", AiPrompt.Schema, 16000);

    private const string Message = """
        {"id":"msg_1","type":"message","role":"assistant","model":"claude-opus-5-5",
         "content":[{"type":"thinking","thinking":"","signature":"abc"},{"type":"text","text":"{\"summary\":\"ok\"}"}],
         "stop_reason":"end_turn","stop_sequence":null,
         "usage":{"input_tokens":1200,"output_tokens":300,"cache_read_input_tokens":0,"cache_creation_input_tokens":0}}
        """;

    private static string Error(string type, string message, string? details = null) =>
        $$"""{"type":"error","error":{"type":"{{type}}","message":"{{message}}"{{details}}},"request_id":"req_1"}""";

    [Fact]
    public async Task Complete_SendsModelEffortSchemaAndFallback_WithTheKeyInTheHeader()
    {
        var handler = Answering(HttpStatusCode.OK, Message);

        await Client(handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.EndsWith("/v1/messages", handler.Request!.RequestUri!.AbsolutePath);
        // Since API version 2026-10-21 the SDK sends the key as a bearer token.
        Assert.Equal($"Bearer {Key}", handler.Request.Headers.Authorization?.ToString());
        Assert.Contains("server-side-fallback-2026-07-01", handler.Request.Headers.GetValues("anthropic-beta"));
        using var body = JsonDocument.Parse(handler.Body!);
        var root = body.RootElement;
        Assert.Equal("claude-opus-5-5", root.GetProperty("model").GetString());
        Assert.Equal(16000, root.GetProperty("max_tokens").GetInt32());
        Assert.Equal("sistema", root.GetProperty("system").GetString());
        Assert.Equal("default", root.GetProperty("fallbacks").GetString());
        Assert.Equal("high", root.GetProperty("output_config").GetProperty("effort").GetString());
        var format = root.GetProperty("output_config").GetProperty("format");
        Assert.Equal("json_schema", format.GetProperty("type").GetString());
        Assert.Equal(["summary", "recommendations", "trends", "dataWarnings", "toApply"],
            format.GetProperty("schema").GetProperty("required").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal("datos", root.GetProperty("messages")[0].GetProperty("content").GetString());
        Assert.False(root.TryGetProperty("thinking", out _));
        Assert.False(root.TryGetProperty("temperature", out _));
    }

    private static string Model(string id, string name, string created, bool structured = true, bool effort = true) =>
        $$"""
        {"type":"model","id":"{{id}}","display_name":"{{name}}","created_at":"{{created}}",
         "max_input_tokens":1000000,"max_tokens":128000,
         "capabilities":{"structured_outputs":{"supported":{{(structured ? "true" : "false")}}},"effort":{"supported":{{(effort ? "true" : "false")}}} } }
        """;

    [Fact]
    public async Task ListModels_EveryPage_OnlyTheOnesWithJsonSchema_NewestFirst()
    {
        var pages = new Queue<string>([
            $$"""{"data":[{{Model("claude-sonnet-5-5", "Claude Sonnet 5.5", "2026-08-01T00:00:00Z")}},{{Model("claude-viejo", "Viejo", "2025-01-01T00:00:00Z", structured: false)}}],"has_more":true,"first_id":"a","last_id":"claude-viejo"}""",
            $$"""{"data":[{{Model("claude-opus-5-5", "Claude Opus 5.5", "2026-10-01T00:00:00Z")}},{{Model("claude-sin-effort", "Sin effort", "2026-01-01T00:00:00Z", effort: false)}}],"has_more":false,"first_id":"b","last_id":"c"}"""
        ]);
        var requests = new List<string>();
        var handler = new StubHandler((request, _) =>
        {
            requests.Add(request.RequestUri!.PathAndQuery);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(pages.Dequeue(), Encoding.UTF8, "application/json")
            });
        });

        var models = await Client(handler).ListModelsAsync(CancellationToken.None);

        Assert.Equal(2, requests.Count);
        Assert.All(requests, r => Assert.StartsWith("/v1/models", r));
        Assert.Contains("after_id=claude-viejo", requests[1]);
        Assert.Equal(["claude-opus-5-5", "claude-sonnet-5-5", "claude-sin-effort"], models.Select(m => m.Id));
        Assert.Equal(("Claude Opus 5.5", true), (models[0].DisplayName, models[0].SupportsEffort));
        Assert.False(models[2].SupportsEffort);
    }

    [Fact]
    public async Task ListModels_InvalidKey_IsTranslated()
    {
        var handler = Answering(HttpStatusCode.Unauthorized, Error("authentication_error", "invalid x-api-key"));

        var ex = await Assert.ThrowsAsync<AiException>(() => Client(handler).ListModelsAsync(CancellationToken.None));

        Assert.Equal(AiErrorCode.InvalidKey, ex.Code);
        Assert.Contains("Claude", ex.Message);
    }

    [Fact]
    public void ListPrices_HaveTheCurrentModels()
    {
        Assert.Contains(ClaudeAiClient.ListPrices, p => p is { Model: "claude-opus-5-5", InputUsdPerMTok: 4m, OutputUsdPerMTok: 20m });
        Assert.Contains(ClaudeAiClient.ListPrices, p => p is { Model: "claude-haiku-5-5", InputUsdPerMTok: 0.10m });
        Assert.Equal(ClaudeAiClient.ListPrices.Count, ClaudeAiClient.ListPrices.Select(p => p.Model).Distinct().Count());
    }

    [Fact]
    public async Task Complete_OwnBaseUrl_AndNoEffort_LeavesItToTheProvider()
    {
        var handler = Answering(HttpStatusCode.OK, Message);
        var client = new ClaudeAiClient(Key, TimeSpan.FromSeconds(10), new HttpClient(handler), maxRetries: 0,
            baseUrl: "https://proxy.example.com");

        await client.CompleteAsync(Request() with { Effort = null }, CancellationToken.None);

        Assert.Equal("proxy.example.com", handler.Request!.RequestUri!.Host);
        using var body = JsonDocument.Parse(handler.Body!);
        Assert.False(body.RootElement.GetProperty("output_config").TryGetProperty("effort", out _));
    }

    [Fact]
    public async Task Complete_ModelWithoutServerFallback_SendsNone()
    {
        var handler = Answering(HttpStatusCode.OK, Message);

        await Client(handler).CompleteAsync(Request("claude-haiku-5-5"), CancellationToken.None);

        Assert.DoesNotContain("fallbacks", handler.Body!);
        Assert.False(handler.Request!.Headers.Contains("anthropic-beta"));
    }

    [Fact]
    public async Task Complete_ReadsTheTextTokensAndStop()
    {
        var response = await Client(Answering(HttpStatusCode.OK, Message)).CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal("{\"summary\":\"ok\"}", response.Text);
        Assert.Equal((AiStop.Completed, "end_turn"), (response.Stop, response.StopReason));
        Assert.Equal(("claude-opus-5-5", "msg_1"), (response.Model, response.ResponseId));
        Assert.Equal((1200, 300), (response.InputTokens, response.OutputTokens));
    }

    [Theory]
    [InlineData("max_tokens", AiStop.Truncated)]
    [InlineData("refusal", AiStop.Refused)]
    [InlineData("pause_turn", AiStop.Other)]
    public async Task Complete_StopReasons(string reason, AiStop stop)
    {
        var body = Message.Replace("\"end_turn\"", $"\"{reason}\"");

        var response = await Client(Answering(HttpStatusCode.OK, body)).CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal(stop, response.Stop);
    }

    [Theory]
    [InlineData(401, "authentication_error", null, AiErrorCode.InvalidKey)]
    [InlineData(402, "billing_error", null, AiErrorCode.Billing)]
    [InlineData(403, "permission_error", null, AiErrorCode.Forbidden)]
    [InlineData(404, "not_found_error", null, AiErrorCode.ModelNotFound)]
    [InlineData(413, "request_too_large", null, AiErrorCode.TooLarge)]
    [InlineData(429, "rate_limit_error", null, AiErrorCode.RateLimited)]
    [InlineData(429, "rate_limit_error", ",\"details\":{\"error_code\":\"enforced_spend_limit_reached\"}", AiErrorCode.SpendLimit)]
    [InlineData(400, "invalid_request_error", null, AiErrorCode.BadRequest)]
    [InlineData(500, "api_error", null, AiErrorCode.ServerError)]
    [InlineData(529, "overloaded_error", null, AiErrorCode.Overloaded)]
    public async Task Complete_HttpErrors_BecomeAMessageForTheUser_WithoutTheKey(int status, string type, string? details, AiErrorCode code)
    {
        var client = Client(Answering((HttpStatusCode)status, Error(type, "detalle del proveedor", details)));

        var ex = await Assert.ThrowsAsync<AiException>(() => client.CompleteAsync(Request(), CancellationToken.None));

        Assert.Equal(code, ex.Code);
        Assert.False(ex.IsExpected);
        Assert.NotNull(ex.InnerException);
        Assert.DoesNotContain(Key, ex.ToString());
        Assert.DoesNotContain("Exception", ex.Message);
    }

    [Fact]
    public async Task Complete_BadRequest_ShowsTheProvidersReason()
    {
        var client = Client(Answering(HttpStatusCode.BadRequest, Error("invalid_request_error", "max_tokens: too large")));

        var ex = await Assert.ThrowsAsync<AiException>(() => client.CompleteAsync(Request(), CancellationToken.None));

        Assert.Contains("max_tokens: too large", ex.Message);
    }

    [Fact]
    public async Task Complete_NoConnection_IsNetwork()
    {
        var client = Client(new StubHandler((_, _) => throw new HttpRequestException("No such host is known.")));

        var ex = await Assert.ThrowsAsync<AiException>(() => client.CompleteAsync(Request(), CancellationToken.None));

        Assert.Equal(AiErrorCode.Network, ex.Code);
    }

    [Fact]
    public async Task Complete_TooSlow_IsTimeout()
    {
        var client = Client(new StubHandler(async (_, token) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10), token);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }), TimeSpan.FromMilliseconds(200));

        var ex = await Assert.ThrowsAsync<AiException>(() => client.CompleteAsync(Request(), CancellationToken.None));

        Assert.Equal(AiErrorCode.Timeout, ex.Code);
        Assert.Contains("AiTimeoutSeconds", ex.Message);
    }

    [Fact]
    public async Task Complete_CancelledByTheUser_IsCancelled()
    {
        using var cts = new CancellationTokenSource();
        var client = Client(new StubHandler(async (_, token) =>
        {
            cts.Cancel();
            await Task.Delay(TimeSpan.FromSeconds(10), token);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }));

        var ex = await Assert.ThrowsAsync<AiException>(() => client.CompleteAsync(Request(), cts.Token));

        Assert.Equal(AiErrorCode.Cancelled, ex.Code);
        Assert.True(ex.IsExpected);
    }

    [Fact]
    public async Task Complete_UnreadableBody_IsInvalidResponse()
    {
        var client = Client(Answering(HttpStatusCode.OK, "esto no es json"));

        var ex = await Assert.ThrowsAsync<AiException>(() => client.CompleteAsync(Request(), CancellationToken.None));

        Assert.Equal(AiErrorCode.InvalidResponse, ex.Code);
    }

    [Fact]
    public async Task Check_AsksForTheModel_AndMapsErrors()
    {
        var ok = Answering(HttpStatusCode.OK,
            """{"id":"claude-opus-5-5","type":"model","display_name":"Claude Opus 5.5","created_at":"2026-01-01T00:00:00Z"}""");

        await Client(ok).CheckAsync("claude-opus-5-5", CancellationToken.None);

        Assert.Equal(HttpMethod.Get, ok.Request!.Method);
        Assert.EndsWith("/v1/models/claude-opus-5-5", ok.Request.RequestUri!.AbsolutePath);

        var missing = Client(Answering(HttpStatusCode.NotFound, Error("not_found_error", "model: x")));
        var ex = await Assert.ThrowsAsync<AiException>(() => missing.CheckAsync("x", CancellationToken.None));
        Assert.Equal(AiErrorCode.ModelNotFound, ex.Code);
        Assert.Contains("El modelo x", ex.Message);
    }
}
