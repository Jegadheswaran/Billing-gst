using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Billing.App;

/// <summary>
/// This installation's credential for the GST Billing email service (an id and a secret it was given when it first registered).
/// Kept in config\messaging.secrets.json, encrypted by Windows for the signed-in Windows user (DPAPI): only that Windows account
/// on this computer can read it. Never in the database, its backups or the source code. If it cannot be read, the program simply
/// registers again. No email provider password or key is ever stored here: those stay on the GST Billing server.
/// </summary>
public static class SecretVault
{
    // The original DPAPI entropy, unchanged, so the file stays readable.
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("GST Billing: email and SMS secrets");
    private static string File => Path.Combine(Path.GetDirectoryName(App.Db.Paths.Messaging)!, "messaging.secrets.json");

    public static string? Get(string name)
    {
        try
        {
            if (!Read().TryGetValue(name, out var sealedValue)) return null;
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(sealedValue), Entropy, DataProtectionScope.CurrentUser));
        }
        catch (Exception problem) when (problem is CryptographicException or FormatException or IOException or JsonException)
        {
            return null; // made by another Windows user, or damaged: it has to be entered again
        }
    }

    public static bool Has(string name) => Get(name) is { Length: > 0 };

    public static void Set(string name, string value)
    {
        var all = Read();
        all[name] = Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value), Entropy, DataProtectionScope.CurrentUser));
        Directory.CreateDirectory(Path.GetDirectoryName(File)!);
        var temporary = File + ".tmp";
        System.IO.File.WriteAllText(temporary, JsonSerializer.Serialize(all, new JsonSerializerOptions { WriteIndented = true }));
        System.IO.File.Move(temporary, File, overwrite: true);
    }

    private static Dictionary<string, string> Read() =>
        System.IO.File.Exists(File) ? JsonSerializer.Deserialize<Dictionary<string, string>>(System.IO.File.ReadAllText(File)) ?? [] : [];
}
