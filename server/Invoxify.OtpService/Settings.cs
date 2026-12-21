namespace Invoxify.OtpService;

/// <summary>Request limits. Every number is per rolling window, counted in the service's own database.</summary>
public sealed class Limits
{
    public int CodesPerEmailPerHour { get; set; } = 5;
    public int CodesPerEmailPerDay { get; set; } = 15;
    public int CodesPerInstallationPerHour { get; set; } = 30;
    public int CodesPerIpPerHour { get; set; } = 30;
    public int RegistrationsPerIpPerDay { get; set; } = 10;
    public int NoticesPerEmailPerHour { get; set; } = 6;
    public int NoticesPerInstallationPerHour { get; set; } = 30;
    public int RequestsPerIpPerMinute { get; set; } = 60;
}

/// <summary>Everything the service needs, read once at start. Missing secrets stop the service from starting.</summary>
public sealed record ServiceSettings(
    string DatabasePath, byte[] Pepper, string ReceiptPrivateKey,
    string Provider, string SenderAddress, string SenderName, string ProductName, string? BrevoApiKey, string? DropFolder,
    bool RequireHttps, IReadOnlyList<string> KnownProxies, bool BehindPlatformProxy, Limits Limits)
{
    public static ServiceSettings From(IConfiguration config, IHostEnvironment environment)
    {
        static string Need(IConfiguration config, string key, string hint) =>
            config[key] is { Length: > 0 } value ? value : throw new InvalidOperationException($"The setting {key} is missing. {hint}");

        var pepper = Convert.FromBase64String(Need(config, "Security:Pepper", "Set the environment variable Security__Pepper (run generate-secrets)."));
        if (pepper.Length < 32) throw new InvalidOperationException("Security:Pepper must be at least 32 random bytes, base64-encoded.");
        var receiptKey = Need(config, "Receipts:PrivateKey", "Set the environment variable Receipts__PrivateKey (run generate-secrets).");

        var provider = config["Email:Provider"] ?? "Brevo";
        string? brevoKey = null, drop = null;
        switch (provider)
        {
            case "Brevo":
                brevoKey = Need(config, "Brevo:ApiKey", "Set the environment variable Brevo__ApiKey.");
                break;
            case "Development":
                if (!environment.IsDevelopment()) throw new InvalidOperationException("The Development email provider writes codes to files and is refused outside the Development environment.");
                drop = config["Email:DropFolder"] ?? "data/dev-mail";
                break;
            default:
                throw new InvalidOperationException($"Unknown Email:Provider \"{provider}\". Use Brevo.");
        }

        var sender = Need(config, "Email:SenderAddress", "Use an address on a domain verified with the email provider.");
        var limits = config.GetSection("Limits").Get<Limits>() ?? new Limits();
        return new ServiceSettings(
            config["Storage:Database"] ?? "data/otp.db", pepper, receiptKey,
            provider, sender, config["Email:SenderName"] ?? "GST Billing", config["Email:ProductName"] ?? "GST Billing", brevoKey, drop,
            config.GetValue("Hosting:RequireHttps", true), config.GetSection("Hosting:KnownProxies").Get<string[]>() ?? [],
            config.GetValue("Hosting:BehindPlatformProxy", false), limits);
    }
}
