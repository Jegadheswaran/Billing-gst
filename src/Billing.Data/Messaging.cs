using System.Buffers.Text;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Billing.Core;

namespace Billing.Data;

/// <summary>The email service refused, could not be reached, or is not available. Its message never contains a code.</summary>
public class DeliveryException(string message) : BillingException(message);

/// <summary>The service no longer knows this challenge (ended, replaced or too old): start a new one.</summary>
public sealed class ChallengeEndedException(string message) : DeliveryException(message);

/// <summary>Security notices the service can send. The service owns the wording; the program only chooses which.</summary>
public enum SecurityNotice { PasswordChanged, ContactDetailsChanged, RecoveryRequested, ContactDetailsReplaced }

/// <summary>A code the service has emailed. The program never sees the code itself.</summary>
public sealed record OtpChallenge(string ChallengeId, DateTimeOffset ExpiresAt, int ResendAfterSeconds, int AttemptsLeft);

/// <summary>The service's answer to a typed code: a signed receipt, or why not, with the tries left.</summary>
public sealed record OtpCheck(string? Receipt, string Message, int AttemptsLeft, bool Ended);

/// <summary>A receipt whose signature has been checked against the key built into this program.</summary>
public sealed record VerifiedReceipt(string ChallengeId, OtpPurpose Purpose, string Email, string Binding, DateTimeOffset ExpiresAt);

/// <summary>
/// Email verification by the GST Billing email service. The service makes, sends and checks the codes; this program sends only an
/// email address, the purpose and an opaque binding, and never sees a code or a provider key.
/// </summary>
public interface IOtpService
{
    /// <summary>Null when codes can be requested, otherwise why not.</summary>
    string? WhyNotReady();

    /// <param name="binding">An opaque value naming this program's own verification; the receipt must carry it back.</param>
    OtpChallenge Request(OtpPurpose purpose, string email, string binding);

    /// <exception cref="ChallengeEndedException">The challenge has ended: request a new one.</exception>
    OtpChallenge Resend(string challengeId);

    OtpCheck Verify(string challengeId, string code);

    /// <summary>Checks a receipt's signature and that it was issued to this installation.</summary>
    /// <exception cref="DeliveryException">The receipt is not genuine, or not for this installation.</exception>
    VerifiedReceipt ReadReceipt(string receipt);

    void Notify(SecurityNotice notice, string email);
}

/// <summary>
/// Talks to the GST Billing email service over HTTPS. The service address and its public receipt key are fixed when the program is
/// built (they are not customer settings). On first use the program registers itself and keeps the installation id and secret
/// through <paramref name="loadCredential"/> and <paramref name="saveCredential"/>, encrypted for the Windows user.
/// </summary>
public sealed class ManagedOtpClient(string? serviceUrl, string? receiptPublicKey, Func<string?> loadCredential, Action<string> saveCredential) : IOtpService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private const string Unreachable = "The GST Billing email service cannot be reached. Check the internet connection and try again.";
    private const string NotAvailable = "Email verification is not available in this copy of GST Billing. Contact whoever supplied GST Billing.";
    private readonly Lock gate = new();
    private (string Id, string Secret)? credential;

    /// <summary>HTTPS only. Plain HTTP is accepted for this computer's own address, for development.</summary>
    private Uri? Service => Uri.TryCreate(serviceUrl, UriKind.Absolute, out var url)
        && (url.Scheme == Uri.UriSchemeHttps || (url.Scheme == Uri.UriSchemeHttp && url.IsLoopback)) ? url : null;

    public string? WhyNotReady()
    {
        if (Service is null) return NotAvailable;
        try { using var _ = PublicKey(); }
        catch (Exception problem) when (problem is FormatException or CryptographicException or ArgumentException) { return NotAvailable; }
        return null;
    }

    public OtpChallenge Request(OtpPurpose purpose, string email, string binding) =>
        Challenge(Call("v1/challenges", new { purpose = OtpPurposes.Name(purpose), email, binding }));

    public OtpChallenge Resend(string challengeId) =>
        Challenge(Call($"v1/challenges/{Uri.EscapeDataString(challengeId)}/resend", new { }));

    public OtpCheck Verify(string challengeId, string code)
    {
        var (status, reply) = Send($"v1/challenges/{Uri.EscapeDataString(challengeId)}/verify", new { code });
        if (status == HttpStatusCode.OK && Text(reply, "receipt") is { Length: > 0 } receipt) return new OtpCheck(receipt, "", 0, true);
        var left = reply.TryGetProperty("attemptsLeft", out var x) && x.ValueKind == JsonValueKind.Number ? x.GetInt32() : 0;
        return (int)status switch
        {
            400 when Text(reply, "error") == "incorrect" => new OtpCheck(null, Message(status, reply), left, false),
            400 => new OtpCheck(null, Message(status, reply), left, false),
            404 or 410 => new OtpCheck(null, Message(status, reply), 0, true),
            _ => throw new DeliveryException(Message(status, reply)),
        };
    }

    public void Notify(SecurityNotice notice, string email) =>
        Call("v1/notices", new { kind = OtpPurposes.Notice(notice), email });

    public VerifiedReceipt ReadReceipt(string receipt)
    {
        try
        {
            var parts = receipt.Split('.');
            if (parts.Length != 2) throw new FormatException();
            using var key = PublicKey();
            if (!key.VerifyData(Encoding.ASCII.GetBytes(parts[0]), Base64Url.DecodeFromChars(parts[1]), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
                throw new FormatException();
            var claims = JsonSerializer.Deserialize<ReceiptClaims>(Base64Url.DecodeFromChars(parts[0])) ?? throw new FormatException();
            if (claims.Type != ReceiptClaims.CurrentType || claims.InstallationId != Credential().Id || !OtpPurposes.TryParse(claims.Purpose, out var purpose))
                throw new FormatException();
            return new VerifiedReceipt(claims.ChallengeId, purpose, claims.Email, claims.Binding, DateTimeOffset.FromUnixTimeSeconds(claims.ExpiresAt));
        }
        catch (Exception problem) when (problem is FormatException or CryptographicException or JsonException or ArgumentException)
        {
            throw new DeliveryException("The verification could not be confirmed. Ask for a new code.");
        }
    }

    // ---- HTTP -----------------------------------------------------------------------------------------------------------------------

    private ECDsa PublicKey()
    {
        var key = ECDsa.Create();
        try { key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(receiptPublicKey ?? ""), out _); }
        catch { key.Dispose(); throw; }
        return key;
    }

    private static OtpChallenge Challenge(JsonElement reply)
    {
        try
        {
            return new OtpChallenge(Text(reply, "challengeId") ?? throw new FormatException(),
                reply.GetProperty("expiresAt").GetDateTimeOffset(), reply.GetProperty("resendAfterSeconds").GetInt32(), reply.GetProperty("attemptsLeft").GetInt32());
        }
        catch (Exception problem) when (problem is FormatException or KeyNotFoundException or InvalidOperationException)
        {
            throw new DeliveryException("The GST Billing email service gave an answer this program does not understand. Update GST Billing.");
        }
    }

    /// <summary>A request that must succeed. A refusal becomes a <see cref="DeliveryException"/> with the service's own explanation.</summary>
    private JsonElement Call(string path, object body)
    {
        var (status, reply) = Send(path, body);
        if ((int)status is >= 200 and < 300) return reply;
        if ((int)status is 404 or 410 && path.Contains("/challenges/", StringComparison.Ordinal)) throw new ChallengeEndedException(Message(status, reply));
        throw new DeliveryException(Message(status, reply));
    }

    /// <summary>Sends with this installation's credential. If the service no longer knows the installation, registers again once.</summary>
    private (HttpStatusCode Status, JsonElement Reply) Send(string path, object body)
    {
        if (WhyNotReady() is { } problem) throw new DeliveryException(problem);
        var result = Post(path, body, Credential());
        if (result.Status != HttpStatusCode.Unauthorized) return result;
        (string Id, string Secret) fresh;
        lock (gate) credential = fresh = Register();
        return Post(path, body, fresh);
    }

    private (HttpStatusCode Status, JsonElement Reply) Post(string path, object body, (string Id, string Secret)? who)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(Service!, path)) { Content = JsonContent.Create(body, options: Json) };
            if (who is { } x) request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", $"{x.Id}.{x.Secret}");
            using var response = Http.Send(request);
            using var reader = new StreamReader(response.Content.ReadAsStream());
            var text = reader.ReadToEnd();
            JsonElement reply = default;
            try { if (text.Length > 0) reply = JsonDocument.Parse(text).RootElement.Clone(); }
            catch (JsonException) { }
            return (response.StatusCode, reply.ValueKind == JsonValueKind.Object ? reply : Empty);
        }
        catch (Exception problem) when (problem is HttpRequestException or TaskCanceledException or IOException)
        {
            throw new DeliveryException(Unreachable); // the raw error is not shown: it could name addresses or internals
        }
    }

    private static JsonElement Empty => JsonDocument.Parse("{}").RootElement.Clone();

    private (string Id, string Secret) Credential()
    {
        lock (gate)
        {
            if (credential is { } known) return known;
            if (loadCredential() is { } saved && saved.Split('.', 2) is [{ Length: > 0 } id, { Length: > 0 } secret]) return (credential = (id, secret)).Value;
            return (credential = Register()).Value;
        }
    }

    private (string Id, string Secret) Register()
    {
        var (status, reply) = Post("v1/installations", new { }, null);
        if (status != HttpStatusCode.Created || Text(reply, "installationId") is not { } id || Text(reply, "installationSecret") is not { } secret)
            throw new DeliveryException(Message(status, reply));
        saveCredential($"{id}.{secret}");
        return (id, secret);
    }

    private static string? Text(JsonElement reply, string name) =>
        reply.ValueKind == JsonValueKind.Object && reply.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>The service's own sentence, which never holds a code or key; otherwise a plain one.</summary>
    private static string Message(HttpStatusCode status, JsonElement reply)
    {
        if (Text(reply, "message") is { Length: > 0 } message) return message.Length > 200 ? message[..200] : message;
        return (int)status switch
        {
            429 => "Too many requests. Try again in a few minutes.",
            >= 500 => "The GST Billing email service is not available right now. Try again in a few minutes.",
            _ => "The GST Billing email service refused the request.",
        };
    }

    private sealed record ReceiptClaims(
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
}

/// <summary>The names the email service uses for purposes and notices.</summary>
public static class OtpPurposes
{
    public static string Name(OtpPurpose purpose) => purpose switch
    {
        OtpPurpose.Activate => "registration",
        OtpPurpose.ResetPassword => "password-recovery",
        OtpPurpose.ConfirmIdentity => "identity-check",
        _ => "email-change",
    };

    public static bool TryParse(string? name, out OtpPurpose purpose)
    {
        foreach (var candidate in Enum.GetValues<OtpPurpose>())
            if (Name(candidate) == name) { purpose = candidate; return true; }
        purpose = default;
        return false;
    }

    public static string Notice(SecurityNotice notice) => notice switch
    {
        SecurityNotice.PasswordChanged => "password-changed",
        SecurityNotice.ContactDetailsChanged => "contact-details-changed",
        SecurityNotice.RecoveryRequested => "recovery-requested",
        _ => "contact-details-replaced",
    };
}
