using System.Reflection;

namespace Billing.App;

/// <summary>
/// Where the GST Billing email service is. Fixed when the program is built, not a customer setting. For development only, the
/// environment variables INVOXIFY_EMAIL_SERVICE_URL and INVOXIFY_EMAIL_RECEIPT_KEY take precedence.
/// </summary>
public static class EmailService
{
    /// <summary>The SecretVault entry holding this installation's id and secret for the service.</summary>
    public const string InstallationSecret = "INVOXIFY_EMAIL_INSTALLATION";

    public static string? Url => Setting("INVOXIFY_EMAIL_SERVICE_URL", "InvoxifyEmailServiceUrl");

    /// <summary>The service's public key (base64 SubjectPublicKeyInfo, ECDSA P-256), used to check verification receipts.</summary>
    public static string? ReceiptKey => Setting("INVOXIFY_EMAIL_RECEIPT_KEY", "InvoxifyEmailReceiptKey");

    private static string? Setting(string variable, string metadata) =>
        Environment.GetEnvironmentVariable(variable) is { Length: > 0 } value ? value
        : typeof(EmailService).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(x => x.Key == metadata)?.Value is { Length: > 0 } built ? built
        : null;
}
