namespace panialera.Services;

// The AI providers the app can talk to, by the name used in appsettings.json (AiProviders → Provider).
//
// Adding a provider (for example DeepSeek):
//   1. Write its IAiClient implementation in this folder: call its API, list its models, read its
//      answer into AiResponse and turn its errors into AiException codes.
//   2. Add one line to Known below, with its list prices.
// Nothing else changes: the analysis, the prompt, the history, the costs and the screen only
// know IAiClient and AiProfile. Then add its account (provider and key) to AiProviders in
// appsettings.json; its models appear on screen.
public static class AiProviders
{
    private sealed record Entry(Func<AiAccount, TimeSpan, IAiClient> Create, IReadOnlyList<AiPrice> Prices);

    private static readonly Dictionary<string, Entry> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        [ClaudeAiClient.ProviderName] = new(ClaudeAiClient.Create, ClaudeAiClient.ListPrices),
    };

    // The provider whose account is written to appsettings.json the first time (without a key).
    private const string Initial = ClaudeAiClient.ProviderName;

    public static IReadOnlyCollection<string> Names => Known.Keys;

    public static bool IsSupported(string? provider) => provider != null && Known.ContainsKey(provider.Trim());

    public static IAiClient Create(AiAccount account, TimeSpan timeout)
    {
        if (!IsSupported(account.Provider))
            throw new AiException(AiErrorCode.NotConfigured,
                $"El proveedor de IA \"{account.Provider}\" no está disponible. Disponibles: {string.Join(", ", Names)}.");
        if (!account.HasKey)
            throw new AiException(AiErrorCode.NotConfigured,
                $"El proveedor \"{account.Provider}\" no tiene clave (ApiKey) en appsettings.json.");
        return Known[account.Provider.Trim()].Create(account, timeout);
    }

    // The account written to appsettings.json the first time, with an empty key to fill in.
    public static AiProviderConfig InitialAccount() => new() { Provider = Initial, ApiKey = string.Empty };

    // The list prices of every known provider, written to appsettings.json (AiPrices) the first
    // time so they can be updated there.
    public static IEnumerable<AiPrice> KnownPrices => Known.Values.SelectMany(e => e.Prices);
}
