using System.Text.Json;
using System.Text.Json.Serialization;

namespace panialera;

// An account with an AI provider, as written in appsettings.json (AiProviders). Its models are
// read from the provider and chosen on screen.
public sealed class AiProviderConfig
{
    // Which connector talks to it (one of AiProviders.Names). E.g. "Claude".
    public string? Provider { get; set; }

    // The provider's API key. A secret: do not share it (it is never written to the logs).
    public string? ApiKey { get; set; }

    // Optional: another address for the provider's API (own endpoint or proxy).
    public string? BaseUrl { get; set; }
}

// Price of a model in US dollars per million tokens, to estimate each analysis and the monthly
// cap (appsettings.json, AiPrices). A model without one is estimated high (10 / 50).
public sealed class AiPriceConfig
{
    // The model id as the provider lists it. E.g. "claude-opus-5-5".
    public string? Model { get; set; }
    public decimal? InputUsdPerMTok { get; set; }
    public decimal? OutputUsdPerMTok { get; set; }
}

// A model as versions 1.16 and 1.17 wrote it in appsettings.json (AiModels). Only read, to move
// its key to AiProviders and its prices to AiPrices.
public sealed class AiModelConfig
{
    // Name shown on screen, to choose it. E.g. "Claude Opus 5.5".
    public string? Name { get; set; }

    // Which connector talks to it (one of AiProviders.Names). E.g. "Claude".
    public string? Provider { get; set; }

    // The model id as the provider calls it.
    public string? Model { get; set; }

    // The provider's API key. A secret: do not share it (it is never written to the logs).
    public string? ApiKey { get; set; }

    // Optional: another address for the provider's API (own endpoint or proxy).
    public string? BaseUrl { get; set; }

    // Optional: how much the model reasons, if the provider supports it (low, medium, high,
    // xhigh or max). Empty = the provider's default.
    public string? Effort { get; set; }

    // Prices in US dollars per million tokens, to estimate each analysis and the monthly cap.
    // Missing = estimated high (10 / 50) to err on the safe side.
    public decimal? InputUsdPerMTok { get; set; }
    public decimal? OutputUsdPerMTok { get; set; }
}

// User-editable settings, in a single appsettings.json next to the .exe.
// Every adjustable setting of the app lives here.
public class AppConfig
{
    // Full path to the database file. When empty, the default
    // %APPDATA%\panialera\panialera.db is used.
    public string? DatabasePath { get; set; }

    // Folder for the daily backup copies (with the date in the name).
    // When empty, %APPDATA%\panialera\backups is used.
    public string? BackupPath { get; set; }

    // Hour (0-23) from which the daily backup runs. Default 18.
    public int? BackupHour { get; set; }

    // Number of backup copies to keep; older ones are deleted.
    // 0 or negative = keep all. Default 30.
    public int? BackupKeepCount { get; set; }

    // When true, the backup only runs Monday to Friday. Default true.
    public bool? BackupWeekdaysOnly { get; set; }

    // Days the audit log entries are kept.
    // 0 or negative = keep everything. Default 365.
    public int? AuditRetentionDays { get; set; }

    // Path to the distributor catalog's Scrapper.exe. When empty, the one shipped with the
    // installer is used ("scrapper" subfolder next to the .exe).
    public string? ScraperPath { get; set; }

    // URL and desktop key of the phone's event log (Apps Script). While either is empty, the
    // app does not look for sales made on the phone.
    public string? EventLogUrl { get; set; }
    public string? EventLogKey { get; set; }

    // Seconds between checks of the event log. Minimum 15. Default 45.
    public int? EventLogPollSeconds { get; set; }

    // Area code assumed for customer phones written without one (to compare numbers and open
    // WhatsApp). Default 264. The phone app takes it from the database.
    public string? DefaultAreaCode { get; set; }

    // AI analysis of the Insights numbers: the provider accounts (provider and key). Their models
    // are read from each provider and chosen on screen. Accounts without a key are ignored; with
    // none, the feature is off. The first run writes the initial provider without a key.
    public List<AiProviderConfig>? AiProviders { get; set; }

    // Model id proposed when no analysis was made yet. E.g. "claude-opus-5-5". After that, the
    // screen proposes the model of the last analysis.
    public string? AiDefaultModel { get; set; }

    // How much the model reasons, for the models that take it: low, medium, high, xhigh or max.
    // Empty = the provider's default. Default high.
    public string? AiEffort { get; set; }

    // Seconds to wait for the answer, retries included. Minimum 30. Default 300.
    public int? AiTimeoutSeconds { get; set; }

    // Monthly spending cap in US dollars, estimated from the tokens used, for all the models
    // together. 0 or negative = no cap. Default 10.
    public decimal? AiMonthlyLimitUsd { get; set; }

    // Prices per model (see AiPriceConfig). The first run writes the providers' list prices.
    public List<AiPriceConfig>? AiPrices { get; set; }

    // Formats of earlier versions. Only read, to move them to the ones above.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<AiModelConfig>? AiModels { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AiApiKey { get; set; }

    private const string DefaultAiEffort = "high";
    private const int MinAiTimeoutSeconds = 30;
    private const int DefaultAiTimeoutSeconds = 300;
    private const decimal DefaultAiMonthlyLimitUsd = 10m;

    private const int MinEventLogPollSeconds = 15;
    private const int DefaultEventLogPollSeconds = 45;
    private const int DefaultBackupHour = 18;
    private const int DefaultBackupKeepCount = 30;
    private const bool DefaultBackupWeekdaysOnly = true;
    private const int DefaultAuditRetentionDays = 365;

    private static string ConfigFilePath =>
        Path.Combine(AppContext.BaseDirectory, "appsettings.json");

    // Old settings file, migrated if the user still has it.
    private static string LegacyConfigFilePath =>
        Path.Combine(AppContext.BaseDirectory, "config.json");

    public static AppConfig Load()
    {
        try
        {
            var legacy = File.Exists(LegacyConfigFilePath) ? Read(LegacyConfigFilePath) : null;

            // 1) appsettings.json (main source).
            if (File.Exists(ConfigFilePath))
            {
                var cfg = Read(ConfigFilePath) ?? new AppConfig();

                // If an inherited appsettings.json has no paths but the old config.json does,
                // take them so the settings are not lost.
                if (legacy != null)
                {
                    if (string.IsNullOrWhiteSpace(cfg.DatabasePath) && !string.IsNullOrWhiteSpace(legacy.DatabasePath))
                        cfg.DatabasePath = legacy.DatabasePath;
                    if (string.IsNullOrWhiteSpace(cfg.BackupPath) && !string.IsNullOrWhiteSpace(legacy.BackupPath))
                        cfg.BackupPath = legacy.BackupPath;
                }

                cfg.FillDefaults();
                cfg.Save(); // normalizes the file so every option is visible
                Logger.Info($"Settings loaded from {ConfigFilePath}");
                return cfg;
            }

            // 2) Migrate from the old config.json if it exists.
            if (legacy != null)
            {
                legacy.FillDefaults();
                legacy.Save();
                Logger.Info($"Settings migrated from config.json to {ConfigFilePath}");
                return legacy;
            }

            // 3) First run: create appsettings.json with the defaults.
            var created = new AppConfig
            {
                DatabasePath = DefaultDbPath(),
                BackupPath = DefaultBackupPath(),
                BackupHour = DefaultBackupHour,
                BackupKeepCount = DefaultBackupKeepCount,
                BackupWeekdaysOnly = DefaultBackupWeekdaysOnly,
                AuditRetentionDays = DefaultAuditRetentionDays,
                EventLogPollSeconds = DefaultEventLogPollSeconds,
                DefaultAreaCode = panialera.Services.PhoneNumbers.DefaultAreaCode
            };
            created.FillDefaults();
            created.Save();
            Logger.Info($"appsettings.json created at {ConfigFilePath}");
            return created;
        }
        catch (Exception ex)
        {
            Logger.Error("Could not read appsettings.json; using defaults", ex);
        }

        return new AppConfig();
    }

    private static AppConfig? Read(string path)
    {
        var json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<AppConfig>(json,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
    }

    private void FillDefaults()
    {
        BackupHour ??= DefaultBackupHour;
        BackupKeepCount ??= DefaultBackupKeepCount;
        BackupWeekdaysOnly ??= DefaultBackupWeekdaysOnly;
        AuditRetentionDays ??= DefaultAuditRetentionDays;
        EventLogPollSeconds ??= DefaultEventLogPollSeconds;
        DefaultAreaCode ??= panialera.Services.PhoneNumbers.DefaultAreaCode;
        AiTimeoutSeconds ??= DefaultAiTimeoutSeconds;
        AiMonthlyLimitUsd ??= DefaultAiMonthlyLimitUsd;
        AiPrices ??= panialera.Services.AiProviders.KnownPrices
            .Select(p => new AiPriceConfig { Model = p.Model, InputUsdPerMTok = p.InputUsdPerMTok, OutputUsdPerMTok = p.OutputUsdPerMTok })
            .ToList();
        MoveAiModels();
        AiProviders ??= [panialera.Services.AiProviders.InitialAccount()];
        AiEffort ??= DefaultAiEffort;

        // A key written in the first AI format goes to the first account that has none.
        if (!string.IsNullOrWhiteSpace(AiApiKey))
        {
            var target = AiProviders.FirstOrDefault(a => a != null && string.IsNullOrWhiteSpace(a.ApiKey));
            if (target != null)
                target.ApiKey = AiApiKey.Trim();
            AiApiKey = null;
        }
    }

    // Versions 1.16 and 1.17 configured models (AiModels): each one's provider and key become an
    // account, its prices replace the listed ones for that model, the default model (named by
    // its Name) becomes its id and its effort the general one. Then AiModels leaves the file.
    private void MoveAiModels()
    {
        if (AiModels == null)
            return;

        var models = AiModels.Where(m => m != null && !string.IsNullOrWhiteSpace(m.Provider)).ToList();
        var accounts = AiProviders ??= [];
        foreach (var m in models)
        {
            var provider = m.Provider!.Trim();
            var account = accounts.FirstOrDefault(a => string.Equals(a.Provider?.Trim(), provider, StringComparison.OrdinalIgnoreCase));
            if (account == null)
                accounts.Add(new AiProviderConfig { Provider = provider, ApiKey = m.ApiKey?.Trim(), BaseUrl = m.BaseUrl?.Trim() });
            else if (string.IsNullOrWhiteSpace(account.ApiKey) && !string.IsNullOrWhiteSpace(m.ApiKey))
            {
                account.ApiKey = m.ApiKey.Trim();
                account.BaseUrl ??= m.BaseUrl?.Trim();
            }

            if (!string.IsNullOrWhiteSpace(m.Model) && (m.InputUsdPerMTok ?? 0) > 0 && (m.OutputUsdPerMTok ?? 0) > 0)
            {
                var id = m.Model.Trim();
                AiPrices!.RemoveAll(p => string.Equals(p.Model?.Trim(), id, StringComparison.OrdinalIgnoreCase));
                AiPrices.Add(new AiPriceConfig { Model = id, InputUsdPerMTok = m.InputUsdPerMTok, OutputUsdPerMTok = m.OutputUsdPerMTok });
            }
        }

        var chosen = models.FirstOrDefault(m => string.Equals(m.Name?.Trim(), AiDefaultModel?.Trim(), StringComparison.OrdinalIgnoreCase))
                     ?? models.FirstOrDefault(m => !string.IsNullOrWhiteSpace(m.ApiKey))
                     ?? models.FirstOrDefault();
        if (chosen?.Model is { Length: > 0 } model)
            AiDefaultModel = model.Trim();
        AiEffort ??= panialera.Services.AiProfile.NormalizeEffort(chosen?.Effort);
        AiModels = null;
    }

    // Effective AI settings: trimmed values, known effort, prices not negative, minimum timeout.
    // Without AiProviders (never loaded from a file), the initial provider without a key.
    public panialera.Services.AiSettings ResolveAi()
    {
        static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

        var accounts = (AiProviders ?? [panialera.Services.AiProviders.InitialAccount()])
            .Where(a => a != null && Clean(a.Provider) != null)
            .Select(a => new panialera.Services.AiAccount(Clean(a.Provider)!, Clean(a.ApiKey), Clean(a.BaseUrl)))
            .ToList();
        var prices = (AiPrices ?? [])
            .Where(p => p != null && Clean(p.Model) != null)
            .Select(p => new panialera.Services.AiPrice(Clean(p.Model)!, Math.Max(0, p.InputUsdPerMTok ?? 0), Math.Max(0, p.OutputUsdPerMTok ?? 0)))
            .ToList();

        return new panialera.Services.AiSettings(
            accounts,
            prices,
            Clean(AiDefaultModel),
            panialera.Services.AiProfile.NormalizeEffort(AiEffort ?? DefaultAiEffort),
            TimeSpan.FromSeconds(Math.Max(MinAiTimeoutSeconds, AiTimeoutSeconds ?? DefaultAiTimeoutSeconds)),
            AiMonthlyLimitUsd ?? DefaultAiMonthlyLimitUsd);
    }

    // Only digits, without the leading 0; the default if it is empty.
    public string ResolveAreaCode()
    {
        var digits = new string((DefaultAreaCode ?? string.Empty).Where(char.IsDigit).ToArray()).TrimStart('0');
        return digits.Length == 0 ? panialera.Services.PhoneNumbers.DefaultAreaCode : digits;
    }

    // Effective database path (the configured one, or the default).
    public string ResolveDbPath()
    {
        var path = string.IsNullOrWhiteSpace(DatabasePath) ? DefaultDbPath() : DatabasePath.Trim();
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);
        return path;
    }

    // Effective backup folder (the configured one, or the default).
    public string ResolveBackupPath()
    {
        var dir = string.IsNullOrWhiteSpace(BackupPath) ? DefaultBackupPath() : BackupPath.Trim();
        Directory.CreateDirectory(dir);
        return dir;
    }

    // Effective backup hour (0-23). Out of range => default.
    public int ResolveBackupHour()
    {
        var h = BackupHour ?? DefaultBackupHour;
        return (h >= 0 && h <= 23) ? h : DefaultBackupHour;
    }

    // Number of copies to keep (<= 0 => keep all).
    public int ResolveBackupKeepCount() => BackupKeepCount ?? DefaultBackupKeepCount;

    public bool ResolveBackupWeekdaysOnly() => BackupWeekdaysOnly ?? DefaultBackupWeekdaysOnly;

    public int ResolveAuditRetentionDays() => AuditRetentionDays ?? DefaultAuditRetentionDays;

    public bool IsEventLogConfigured() =>
        !string.IsNullOrWhiteSpace(EventLogUrl) && !string.IsNullOrWhiteSpace(EventLogKey);

    public TimeSpan ResolveEventLogPollInterval() =>
        TimeSpan.FromSeconds(Math.Max(MinEventLogPollSeconds, EventLogPollSeconds ?? DefaultEventLogPollSeconds));

    public string ResolveScraperPath() =>
        string.IsNullOrWhiteSpace(ScraperPath)
            ? Path.Combine(AppContext.BaseDirectory, "scrapper", "Scrapper.exe")
            : ScraperPath.Trim();

    private void Save()
    {
        // If the folder is read-only (e.g. installed under Program Files), reading the
        // settings must not fail: the save is skipped.
        try
        {
            File.WriteAllText(ConfigFilePath,
                JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex)
        {
            Logger.Error("Could not save appsettings.json (read-only folder?)", ex);
        }
    }

    public static string DefaultDbPath()
    {
        var dataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "panialera");
        Directory.CreateDirectory(dataDir);
        return Path.Combine(dataDir, "panialera.db");
    }

    public static string DefaultBackupPath()
    {
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "panialera", "backups");
    }
}
