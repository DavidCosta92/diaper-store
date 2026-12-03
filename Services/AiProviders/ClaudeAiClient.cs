using System.Text.Json;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta.Messages;
using Anthropic.Models.Models;
using SpendLimitException = Anthropic.Models.AnthropicEnforcedSpendLimitReachedException;

namespace panialera.Services;

// Provider "Claude": one of the providers registered in AiProviders, through its official SDK.
// Everything specific to this provider lives here; the app only sees IAiClient.
//
// - The SDK retries rate limits, overloads, server errors and network failures by itself
//   (MaxRetries, with backoff); the timeout covers the whole call, retries included.
// - The answer is constrained to the JSON schema (structured output), so it can be read
//   without guessing.
// - Models that support it get a server-side fallback: if the model declines for a safety
//   reason, another model answers within the same call.
public sealed class ClaudeAiClient : IAiClient
{
    public const string ProviderName = "Claude";

    private const string FallbackBeta = "server-side-fallback-2026-07-01";
    private static readonly string[] ModelsWithFallback =
        ["claude-fable-5-2", "claude-fable-5-1", "claude-opus-5-5", "claude-opus-5", "claude-sonnet-5-5"];

    private readonly IAnthropicClient client;
    private readonly TimeSpan timeout;

    public ClaudeAiClient(string apiKey, TimeSpan timeout, HttpClient? http = null, int maxRetries = 2, string? baseUrl = null)
    {
        this.timeout = timeout;
        // The SDK's own HttpClient is kept unless one is given (tests): a plain HttpClient would
        // cut long answers at its 100-second default.
        IAnthropicClient created = new AnthropicClient { ApiKey = apiKey, Timeout = timeout, MaxRetries = maxRetries };
        if (http != null)
            created = created.WithOptions(o => o with { HttpClient = http });
        if (!string.IsNullOrWhiteSpace(baseUrl))
            created = created.WithOptions(o => o with { BaseUrl = baseUrl.Trim() });
        client = created;
    }

    public static IAiClient Create(AiAccount account, TimeSpan timeout) =>
        new ClaudeAiClient(account.ApiKey!, timeout, baseUrl: account.BaseUrl);

    // List prices of November 2026 in US$ per million tokens, written to appsettings.json
    // (AiPrices) the first time. A listed model without a price is estimated high (see AiProfile).
    // Claude Haiku 5.5 costs 0.50 / 2.50 above 100K input tokens; the analysis sends far less.
    public static readonly IReadOnlyList<AiPrice> ListPrices =
    [
        new("claude-fable-5-2", 8m, 40m),
        new("claude-mythos-5-2", 8m, 40m),
        new("claude-fable-5-1", 10m, 50m),
        new("claude-mythos-5-1", 10m, 50m),
        new("claude-fable-5", 10m, 50m),
        new("claude-mythos-5", 10m, 50m),
        new("claude-opus-5-5", 4m, 20m),
        new("claude-opus-5", 5m, 25m),
        new("claude-opus-4-8", 5m, 25m),
        new("claude-sonnet-5-5", 2m, 10m),
        new("claude-sonnet-5", 2m, 10m),
        new("claude-haiku-5-5", 0.10m, 0.50m),
    ];

    public string Provider => ProviderName;

    public static bool SupportsFallback(string model) => ModelsWithFallback.Contains(model.Trim());

    public Task<AiResponse> CompleteAsync(AiRequest request, CancellationToken cancellationToken) =>
        CallAsync(request.Model, async token =>
        {
            var schema = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(request.SchemaJson)
                         ?? throw new InvalidOperationException("Empty AI schema");
            var format = new BetaJsonOutputFormat { Schema = schema };
            var output = request.Effort == null
                ? new BetaOutputConfig { Format = format }
                : new BetaOutputConfig { Effort = request.Effort, Format = format };
            var parameters = SupportsFallback(request.Model)
                ? new MessageCreateParams
                {
                    Model = request.Model,
                    MaxTokens = request.MaxTokens,
                    Betas = [FallbackBeta],
                    Fallbacks = new Default(),
                    System = request.System,
                    OutputConfig = output,
                    Messages = [new BetaUserMessageParam { Content = request.User }],
                }
                : new MessageCreateParams
                {
                    Model = request.Model,
                    MaxTokens = request.MaxTokens,
                    System = request.System,
                    OutputConfig = output,
                    Messages = [new BetaUserMessageParam { Content = request.User }],
                };

            var message = await client.Beta.Messages.Create(parameters, token);

            var text = string.Concat(message.Content.Select(b => b.Value).OfType<BetaTextBlock>().Select(t => t.Text));
            var stopReason = message.StopReason?.Raw() ?? string.Empty;
            var usage = message.Usage;
            return new AiResponse(
                text,
                stopReason switch
                {
                    "end_turn" or "stop_sequence" => AiStop.Completed,
                    "max_tokens" or "model_context_window_exceeded" => AiStop.Truncated,
                    "refusal" => AiStop.Refused,
                    _ => AiStop.Other
                },
                stopReason,
                message.Model.Raw(),
                message.ID,
                (int)(usage.InputTokens + (usage.CacheCreationInputTokens ?? 0) + (usage.CacheReadInputTokens ?? 0)),
                (int)usage.OutputTokens,
                message.StopDetails?.Category?.Raw());
        }, cancellationToken);

    public Task CheckAsync(string model, CancellationToken cancellationToken) =>
        CallAsync(model, async token =>
        {
            await client.Models.Retrieve(model, cancellationToken: token);
            return true;
        }, cancellationToken);

    // Every page of the account's models, keeping the ones that can answer with a JSON schema
    // (the analysis needs it), newest first.
    public Task<IReadOnlyList<AiModelInfo>> ListModelsAsync(CancellationToken cancellationToken) =>
        CallAsync<IReadOnlyList<AiModelInfo>>("", async token =>
        {
            var models = new List<AiModelInfo>();
            var page = await client.Models.List(new ModelListParams { Limit = 100 }, token);
            while (true)
            {
                foreach (var m in page.Items)
                {
                    var capabilities = m.Capabilities;
                    if (capabilities?.StructuredOutputs?.Supported == false)
                        continue;
                    models.Add(new AiModelInfo(m.ID, string.IsNullOrWhiteSpace(m.DisplayName) ? m.ID : m.DisplayName,
                        m.CreatedAt.UtcDateTime, capabilities?.Effort?.Supported ?? true));
                }
                if (!page.HasNext())
                    break;
                page = await page.Next(token);
            }
            return models.OrderByDescending(m => m.CreatedAt).ThenBy(m => m.Id).ToList();
        }, cancellationToken);

    // Runs the call with the deadline and turns every failure into an AiException with a
    // message for the user (the original exception stays as the inner one, for the log).
    private async Task<T> CallAsync<T>(string model, Func<CancellationToken, Task<T>> call, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        try
        {
            return await call(deadline.Token);
        }
        catch (Exception ex) when (ex is not AiException)
        {
            throw Translate(ex, model, timeout, cancellationToken.IsCancellationRequested);
        }
    }

    public static AiException Translate(Exception ex, string model, TimeSpan timeout, bool cancelledByUser)
    {
        var (code, message) = ex switch
        {
            OperationCanceledException when cancelledByUser =>
                (AiErrorCode.Cancelled, "Se canceló el análisis."),
            OperationCanceledException =>
                (AiErrorCode.Timeout, $"La IA tardó más de {timeout.TotalSeconds:0} segundos en responder. Probá de nuevo; si se repite, subí AiTimeoutSeconds en appsettings.json."),
            SpendLimitException =>
                (AiErrorCode.SpendLimit, "La cuenta de la IA llegó a su límite de gasto. Se puede subir en la consola del proveedor."),
            AnthropicUnauthorizedException =>
                (AiErrorCode.InvalidKey, $"La clave (ApiKey) de {ProviderName} en appsettings.json no es válida o fue revocada."),
            AnthropicPaymentRequiredException =>
                (AiErrorCode.Billing, "La cuenta de la IA no tiene saldo o tiene un problema de facturación. Revisalo en la consola del proveedor."),
            AnthropicForbiddenException =>
                (AiErrorCode.Forbidden, $"La clave de la IA no tiene permiso para usar el modelo {model}."),
            AnthropicNotFoundException =>
                (AiErrorCode.ModelNotFound, $"El modelo {model} no existe o la cuenta no puede usarlo. Elegí otro en la lista de modelos."),
            AnthropicContentTooLargeException =>
                (AiErrorCode.TooLarge, "Los datos son demasiados para enviarlos juntos. Acotá el período."),
            AnthropicRateLimitException =>
                (AiErrorCode.RateLimited, "La IA recibió demasiados pedidos seguidos. Probá de nuevo en un minuto."),
            AnthropicBadRequestException bad =>
                (AiErrorCode.BadRequest, $"La IA rechazó el pedido: {bad.ApiMessage ?? "sin detalle"}."),
            AnthropicOverloadedException =>
                (AiErrorCode.Overloaded, "El servicio de IA está saturado. Probá de nuevo en unos minutos."),
            Anthropic5xxException =>
                (AiErrorCode.ServerError, "El servicio de IA tuvo un error. Probá de nuevo más tarde."),
            AnthropicIOException or HttpRequestException =>
                (AiErrorCode.Network, "No se pudo conectar con el servicio de IA. Revisá la conexión a internet."),
            AnthropicApiException api =>
                (AiErrorCode.Unknown, $"El servicio de IA respondió con un error inesperado ({(int)api.StatusCode})."),
            JsonException =>
                (AiErrorCode.InvalidResponse, "El servicio de IA devolvió una respuesta que no se pudo leer."),
            _ =>
                (AiErrorCode.Unknown, "Error inesperado al hablar con el servicio de IA.")
        };
        return new AiException(code, message, ex);
    }
}
