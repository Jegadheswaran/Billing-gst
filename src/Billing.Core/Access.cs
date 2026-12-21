using System.Security.Cryptography;

namespace Billing.Core;

public enum Role { Administrator, Billing, ViewOnly }

public enum Permission { ViewRecords, EditInvoices, RecordPayments, ManageCatalogue, CancelInvoices, ViewReports, Administer }

public static class Access
{
    public static bool Allows(this Role role, Permission permission) => role switch
    {
        Role.Administrator => true,
        Role.Billing => permission is Permission.ViewRecords or Permission.EditInvoices or Permission.RecordPayments or Permission.ManageCatalogue,
        _ => permission == Permission.ViewRecords,
    };
}

public static class Passwords
{
    public const int MinimumLength = 8;
    private const int Rounds = 600_000;
    private const string RecoveryAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // without I, O, 0 and 1

    public static string? Check(string password) =>
        password.Length < MinimumLength ? $"Use at least {MinimumLength} characters." : null;

    public static string Hash(string password) => Hash(password, Rounds);

    /// <summary>With fewer rounds for a secret that lives only minutes, such as a one-time code.</summary>
    public static string Hash(string secret, int rounds)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        return $"pbkdf2-sha256${rounds}${Convert.ToBase64String(salt)}${Convert.ToBase64String(Derive(secret, salt, rounds))}";
    }

    public static bool Verify(string password, string stored)
    {
        var parts = stored.Split('$');
        if (parts.Length != 4 || parts[0] != "pbkdf2-sha256" || !int.TryParse(parts[1], out var rounds) || rounds < 1) return false;
        return CryptographicOperations.FixedTimeEquals(
            Derive(password, Convert.FromBase64String(parts[2]), rounds), Convert.FromBase64String(parts[3]));
    }

    /// <summary>A code of 100 random bits, written as five groups of four.</summary>
    public static string NewRecoveryCode() =>
        string.Join('-', RandomNumberGenerator.GetString(RecoveryAlphabet, 20).Chunk(4).Select(x => new string(x)));

    public static string NormaliseRecoveryCode(string code) => code.Replace("-", "").Replace(" ", "").ToUpperInvariant();

    private static byte[] Derive(string password, byte[] salt, int rounds) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, rounds, HashAlgorithmName.SHA256, 32);
}
