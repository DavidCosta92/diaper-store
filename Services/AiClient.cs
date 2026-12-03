namespace panialera.Services;

// An account with an AI provider, from appsettings.json (AiProviders): which connector talks to
// it (see AiProviders), its key and an optional own address. Models are not configured: the
// provider lists the ones this account can use (IAiClient.ListModelsAsync) and the Admin picks one
// on screen.
public sealed record AiAccount(string Provider, string? ApiKey, string? BaseUrl)
{
    public bool HasKey => !string.IsNullOrWhiteSpace(ApiKey);
    public bool IsSupported => AiProviders.IsSupported(Provider);
    public bool IsUsable => HasKey && IsSupported;

    // Never prints the key (the generated ToString would), so it can be logged.
    public override string ToString() =>
        $"{Provider} (key {(HasKey ? "set" : "empty")}{(BaseUrl == null ? "" : ", own URL")}{(IsSupported ? "" : ", provider not supported")})";
}

// A model as its provider lists it. Only the ones that can answer the analysis are listed.
public sealed record AiModelInfo(string Id, string DisplayName, DateTime? CreatedAt, bool SupportsEffort);

// List price of a model in US dollars per million tokens (appsettings.json, AiPrices).
public sealed record AiPrice(string Model, decimal InputUsdPerMTok, decimal OutputUsdPerMTok);

// A model ready to be used: its account, the provider's id and display name, the effort to ask
// for (null = the provider's default) and its prices (0 = unknown).
public sealed record AiProfile(
    AiAccount Account,
    string Model,
    string Name,
    string? Effort,
    decimal InputUsdPerMTok,
    decimal OutputUsdPerMTok)
{
    public static readonly string[] Efforts = ["low", "medium", "high", "xhigh", "max"];

    // A model without prices is estimated at these (high on purpose), so the monthly cap errs on
    // the safe side.
    public const decimal FallbackInputUsdPerMTok = 10m;
    public const decimal FallbackOutputUsdPerMTok = 50m;

    public string Provider => Account.Provider;

    // How the screen and the service refer to a model: provider and id ("Claude|claude-opus-5-5").
    public string Key => KeyOf(Provider, Model);

    public static string KeyOf(string provider, string model) => $"{provider.Trim()}|{model.Trim()}";

    public static (string Provider, string Model)? SplitKey(string? key)
    {
        var parts = key?.Split('|');
        return parts is { Length: 2 } && parts[0].Trim().Length > 0 && parts[1].Trim().Length > 0
            ? (parts[0].Trim(), parts[1].Trim())
            : null;
    }

    public bool HasPrices => InputUsdPerMTok > 0 && OutputUsdPerMTok > 0;

    // Known value or null (= the provider's default). Not every provider uses it.
    public static string? NormalizeEffort(string? effort)
    {
        var e = effort?.Trim().ToLowerInvariant();
        return e != null && Efforts.Contains(e) ? e : null;
    }

    public decimal Estimate(int inputTokens, int outputTokens)
    {
        var input = InputUsdPerMTok > 0 ? InputUsdPerMTok : FallbackInputUsdPerMTok;
        var output = OutputUsdPerMTok > 0 ? OutputUsdPerMTok : FallbackOutputUsdPerMTok;
        return Math.Round((inputTokens * input + outputTokens * output) / 1_000_000m, 4);
    }

    // The account prints without its key, so this can be logged.
    public override string ToString() =>
        $"{Name} ({Model} via {Account}, effort {Effort ?? "default"}, " +
        $"{(HasPrices ? $"US$ {InputUsdPerMTok}/{OutputUsdPerMTok} per million tokens" : "no price")})";
}

// The AI settings from appsettings.json (AppConfig.ResolveAi): the provider accounts, the known
// prices and the limits shared by every model.
public sealed record AiSettings(
    IReadOnlyList<AiAccount> Accounts,
    IReadOnlyList<AiPrice> Prices,
    string? DefaultModel,
    string? Effort,
    TimeSpan Timeout,
    decimal MonthlyLimitUsd)
{
    // Accounts that can be used (a key and a known provider), one per provider: the first one.
    public IReadOnlyList<AiAccount> Usable =>
        Accounts.Where(a => a.IsUsable).DistinctBy(a => a.Provider, StringComparer.OrdinalIgnoreCase).ToList();

    public bool IsConfigured => Usable.Count > 0;

    public AiAccount? AccountOf(string? provider) =>
        Usable.FirstOrDefault(a => string.Equals(a.Provider, provider?.Trim(), StringComparison.OrdinalIgnoreCase));

    public AiPrice? PriceOf(string model) =>
        Prices.FirstOrDefault(p => string.Equals(p.Model, model.Trim(), StringComparison.OrdinalIgnoreCase));

    // A listed model with its prices, and the effort only if the model takes one.
    public AiProfile Profile(AiAccount account, AiModelInfo model)
    {
        var price = PriceOf(model.Id);
        return new AiProfile(account, model.Id, model.DisplayName, model.SupportsEffort ? Effort : null,
            price?.InputUsdPerMTok ?? 0, price?.OutputUsdPerMTok ?? 0);
    }

    public override string ToString() =>
        $"Timeout={Timeout.TotalSeconds:0}s, MonthlyLimitUsd={MonthlyLimitUsd}, DefaultModel={DefaultModel ?? "none"}, " +
        $"Effort={Effort ?? "default"}, Providers=[{string.Join("; ", Accounts)}], Prices={Prices.Count}";
}

// What the analysis asks the provider: a system prompt, the user message and the JSON schema
// the answer must follow. Effort is optional (null = the provider's default).
public sealed record AiRequest(string Model, string? Effort, string System, string User, string SchemaJson, int MaxTokens);

public enum AiStop
{
    Completed,
    Truncated,
    Refused,
    Other
}

public sealed record AiResponse(
    string Text,
    AiStop Stop,
    string StopReason,
    string? Model,
    string? ResponseId,
    int InputTokens,
    int OutputTokens,
    string? RefusalCategory);

// A connection to one AI provider. Everything provider-specific (its library or HTTP API, its
// errors, its options) lives in the implementation; the rest of the app only knows this
// interface. Adding a provider = a new implementation registered in AiProviders.
public interface IAiClient
{
    string Provider { get; }

    Task<AiResponse> CompleteAsync(AiRequest request, CancellationToken cancellationToken);

    // The models this account can use for the analysis (they must answer following a JSON
    // schema), newest first.
    Task<IReadOnlyList<AiModelInfo>> ListModelsAsync(CancellationToken cancellationToken);

    // Checks the key and that the model exists, without spending tokens if the provider allows it.
    Task CheckAsync(string model, CancellationToken cancellationToken);
}

public enum AiErrorCode
{
    // Expected situations: the analysis is not run, nothing failed.
    NotConfigured,
    Busy,
    NotEnoughData,
    MonthlyLimit,
    Cancelled,

    // Failures.
    InvalidKey,
    Billing,
    Forbidden,
    ModelNotFound,
    SpendLimit,
    RateLimited,
    Overloaded,
    ServerError,
    BadRequest,
    TooLarge,
    Network,
    Timeout,
    Refused,
    Truncated,
    InvalidResponse,
    Interrupted,
    Unknown
}

// An AI error with the message shown to the user (Spanish). The technical cause, when there is
// one, is the inner exception: it goes to the log, never to the screen. Every provider turns its
// own errors into these codes.
public sealed class AiException(AiErrorCode code, string message, Exception? inner = null) : Exception(message, inner)
{
    public AiErrorCode Code { get; } = code;

    public bool IsExpected => Code is AiErrorCode.NotConfigured or AiErrorCode.Busy
        or AiErrorCode.NotEnoughData or AiErrorCode.MonthlyLimit or AiErrorCode.Cancelled;
}
