using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Invoxify.OtpService;

/// <summary>Random values and keyed hashes. The pepper is a server secret, so a copy of the database alone reveals no code, secret or address.</summary>
public sealed class Keyed(byte[] pepper)
{
    public const int CodeDigits = 8;

    /// <summary>HMAC-SHA256 of a value, separated by what it is, so a hash of one kind never matches another.</summary>
    public string Hash(string kind, string value) =>
        Convert.ToHexString(HMACSHA256.HashData(pepper, Encoding.UTF8.GetBytes(kind + "\n" + value)));

    public static string Token(int bytes) => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(bytes));

    /// <summary>Eight digits from the operating system's cryptographic generator, every value equally likely.</summary>
    public static string Code() => RandomNumberGenerator.GetInt32(0, 100_000_000).ToString("D8", CultureInfo.InvariantCulture);

    public static bool Same(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(a), Encoding.ASCII.GetBytes(b));
}

/// <summary>
/// What a receipt says: this installation proved, with an emailed code, that it holds this address, for this purpose and this
/// binding (the desktop program's own verification), at this time. Signed by the service; the desktop program checks the
/// signature with the public key built into it, so it never has to take "verified" on trust.
/// </summary>
public sealed record ReceiptClaims(
    [property: JsonPropertyName("typ")] string Type,
    [property: JsonPropertyName("rid")] string ChallengeId,
    [property: JsonPropertyName("iid")] string InstallationId,
    [property: JsonPropertyName("pur")] string Purpose,
    [property: JsonPropertyName("eml")] string Email,
    [property: JsonPropertyName("bnd")] string Binding,
    [property: JsonPropertyName("iat")] long IssuedAt,
    [property: JsonPropertyName("exp")] long ExpiresAt)
{
    public const string CurrentType = "invoxify.otp-receipt.v1";
}

/// <summary>ECDSA P-256 with SHA-256. A receipt is base64url(JSON) "." base64url(signature over the first part).</summary>
public sealed class ReceiptSigner : IDisposable
{
    private readonly ECDsa key = ECDsa.Create();

    public ReceiptSigner(string pkcs8Base64)
    {
        key.ImportPkcs8PrivateKey(Convert.FromBase64String(pkcs8Base64), out _);
        if (key.KeySize != 256) throw new InvalidOperationException("Receipts:PrivateKey must be an ECDSA P-256 key.");
    }

    public string PublicKey => Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());

    public string Sign(ReceiptClaims claims)
    {
        var payload = Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(claims));
        var signature = key.SignData(Encoding.ASCII.GetBytes(payload), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return payload + "." + Base64Url.EncodeToString(signature);
    }

    public void Dispose() => key.Dispose();

    /// <summary>Prints a new pepper and receipt key pair once, for the operator to put in the server's secret settings.</summary>
    public static void PrintNewSecrets()
    {
        using var fresh = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Console.WriteLine("Server secrets (keep private, set as environment variables on the server only):");
        Console.WriteLine($"  Security__Pepper={Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))}");
        Console.WriteLine($"  Receipts__PrivateKey={Convert.ToBase64String(fresh.ExportPkcs8PrivateKey())}");
        Console.WriteLine();
        Console.WriteLine("Public receipt key (not secret; built into the desktop program as InvoxifyEmailReceiptKey):");
        Console.WriteLine($"  {Convert.ToBase64String(fresh.ExportSubjectPublicKeyInfo())}");
    }
}
