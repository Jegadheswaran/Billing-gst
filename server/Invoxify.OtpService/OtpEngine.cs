using System.Net.Mail;
using Invoxify.OtpService.Email;

namespace Invoxify.OtpService;

/// <summary>What a code is for. A code, and the receipt it earns, is valid only for the purpose it was asked for.</summary>
public enum Purpose { Registration, PasswordRecovery, IdentityCheck, EmailChange }

public static class Purposes
{
    private static readonly Dictionary<string, Purpose> ByName = new(StringComparer.Ordinal)
    {
        ["registration"] = Purpose.Registration, ["password-recovery"] = Purpose.PasswordRecovery,
        ["identity-check"] = Purpose.IdentityCheck, ["email-change"] = Purpose.EmailChange,
    };

    public static bool TryParse(string? name, out Purpose purpose) => ByName.TryGetValue(name ?? "", out purpose);
    public static string Name(Purpose purpose) => ByName.First(x => x.Value == purpose).Key;

    private static readonly Dictionary<string, Notice> Notices = new(StringComparer.Ordinal)
    {
        ["password-changed"] = Notice.PasswordChanged, ["contact-details-changed"] = Notice.ContactDetailsChanged,
        ["recovery-requested"] = Notice.RecoveryRequested, ["contact-details-replaced"] = Notice.ContactDetailsReplaced,
    };

    public static bool TryParseNotice(string? name, out Notice notice) => Notices.TryGetValue(name ?? "", out notice);
}

public sealed record Installation(string Id);

public sealed record ChallengeRequest(string? Purpose, string? Email, string? Binding);
public sealed record VerifyRequest(string? Code);
public sealed record NoticeRequest(string? Kind, string? Email);

/// <summary>
/// The OTP rules. Codes: 8 random digits, 5 minutes, one use, 5 wrong tries, a new one 60 seconds after the last at the earliest
/// (the new one replaces the old), at most <see cref="MaxSends"/> per challenge, plus limits per email address, installation and
/// IP address. A correct code earns a signed, short-lived receipt bound to the installation, purpose, address and binding.
/// Nothing here logs or returns a code, and addresses are logged only as keyed hashes.
/// </summary>
public sealed class OtpEngine(Store store, Keyed keyed, IEmailProvider email, ReceiptSigner signer, ServiceSettings settings, TimeProvider clock, ILogger<OtpEngine> log)
{
    public const int MaxAttempts = 5, MaxSends = 5;
    public static readonly TimeSpan CodeLife = TimeSpan.FromMinutes(5), Cooldown = TimeSpan.FromSeconds(60),
        ChallengeLife = TimeSpan.FromMinutes(30), ReceiptLife = TimeSpan.FromMinutes(10);

    private long Now => clock.GetUtcNow().ToUnixTimeSeconds();
    private Limits Limits => settings.Limits;

    // ---- Installations ------------------------------------------------------------------------------------------------------------

    /// <summary>A desktop program's first call. It gets an id and a secret, and sends both with every later request.</summary>
    public IResult Register(string ip)
    {
        var ipKey = keyed.Hash("ip", ip);
        var (id, secret) = ($"ins_{Keyed.Token(12)}", Keyed.Token(32));
        var refused = store.Run(tx =>
        {
            if (Over(tx, "register-ip", ipKey, TimeSpan.FromDays(1), Limits.RegistrationsPerIpPerDay)) return true;
            Count(tx, "register-ip", ipKey);
            tx.Execute("INSERT INTO installations (id, secret_hash, created_at) VALUES ($id, $hash, $now)", ("$id", id), ("$hash", keyed.Hash("installation", secret)), ("$now", Now));
            return false;
        });
        if (refused) return Problem(429, "too_many_registrations", "Too many new installations from this network today. Try again tomorrow.");
        log.LogInformation("Installation {Installation} registered", id);
        return Results.Json(new { installationId = id, installationSecret = secret }, statusCode: 201);
    }

    /// <summary>"Authorization: Bearer {installationId}.{secret}". Null when missing, unknown, wrong or disabled.</summary>
    public Installation? Authenticate(HttpContext http)
    {
        var header = http.Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.Ordinal)) return null;
        var parts = header[7..].Trim().Split('.', 2);
        if (parts.Length != 2 || parts[0].Length is 0 or > 40 || parts[1].Length is 0 or > 100) return null;
        var (id, secret) = (parts[0], parts[1]);
        return store.Run<Installation?>(tx =>
        {
            var row = tx.One("SELECT secret_hash, disabled_at FROM installations WHERE id = $id",
                x => new { Hash = x.GetString(0), Disabled = !x.IsDBNull(1) }, ("$id", id));
            if (row is null || row.Disabled || !Keyed.Same(row.Hash, keyed.Hash("installation", secret))) return null;
            tx.Execute("UPDATE installations SET last_seen_at = $now WHERE id = $id", ("$now", Now), ("$id", id));
            return new Installation(id);
        });
    }

    // ---- Codes ----------------------------------------------------------------------------------------------------------------------

    public async Task<IResult> RequestAsync(Installation who, ChallengeRequest body, string ip, CancellationToken cancel)
    {
        if (!Purposes.TryParse(body.Purpose, out var purpose)) return Problem(400, "invalid_purpose", "Unknown verification purpose.");
        if (Address(body.Email) is not { } address) return Problem(400, "invalid_email", "Enter a valid email address.");
        if (body.Binding is not { Length: >= 16 and <= 128 } binding || !binding.All(char.IsAsciiLetterOrDigit))
            return Problem(400, "invalid_binding", "The request is incomplete.");

        var (emailKey, ipKey, now) = (keyed.Hash("email", address), keyed.Hash("ip", ip), Now);
        var (id, code) = ($"chl_{Keyed.Token(18)}", Keyed.Code());
        var refused = store.Run<IResult?>(tx =>
        {
            var last = tx.Count("SELECT max(sent_at) FROM challenges WHERE installation_id = $who AND email_key = $email AND purpose = $purpose",
                ("$who", who.Id), ("$email", emailKey), ("$purpose", purpose.ToString()));
            if (last > 0 && last + (long)Cooldown.TotalSeconds > now) return Wait(last + (long)Cooldown.TotalSeconds - now);
            if (SendLimit(tx, emailKey, who.Id, ipKey) is { } limited) return limited;
            // A new challenge replaces any earlier one for the same address and purpose from this installation.
            tx.Execute("UPDATE challenges SET state = 'Superseded', email = NULL, code_hash = NULL WHERE installation_id = $who AND email_key = $email AND purpose = $purpose AND state IN ('Sending', 'Pending', 'Failed')",
                ("$who", who.Id), ("$email", emailKey), ("$purpose", purpose.ToString()));
            tx.Execute("""
                INSERT INTO challenges (id, installation_id, purpose, email, email_key, binding, code_hash, created_at, sent_at, expires_at, state)
                VALUES ($id, $who, $purpose, $address, $email, $binding, $hash, $now, $now, $until, 'Sending')
                """, ("$id", id), ("$who", who.Id), ("$purpose", purpose.ToString()), ("$address", address), ("$email", emailKey), ("$binding", binding),
                ("$hash", CodeHash(id, 1, code)), ("$now", now), ("$until", now + (long)CodeLife.TotalSeconds));
            CountSend(tx, emailKey, who.Id, ipKey);
            return null;
        });
        return refused ?? await DeliverAsync(id, address, purpose, code, now, cancel);
    }

    public async Task<IResult> ResendAsync(Installation who, string id, string ip, CancellationToken cancel)
    {
        var (ipKey, now, code) = (keyed.Hash("ip", ip), Now, Keyed.Code());
        string? address = null;
        var purpose = Purpose.Registration;
        var refused = store.Run<IResult?>(tx =>
        {
            var row = Load(tx, who, id);
            if (row is null) return Problem(404, "not_found", "This verification was not found. Start again.");
            if (row.State is "Verified") return Problem(410, "used", "This verification is already complete.");
            if (row.State is "Superseded" or "Expired" || row.Email is null || row.CreatedAt + (long)ChallengeLife.TotalSeconds <= now)
                return Problem(410, "expired", "This verification has ended. Start again.");
            if (row.Sends >= MaxSends) return Problem(429, "too_many_codes", "Too many codes for this verification. Start again later.");
            if (row.SentAt + (long)Cooldown.TotalSeconds > now) return Wait(row.SentAt + (long)Cooldown.TotalSeconds - now);
            if (SendLimit(tx, row.EmailKey, who.Id, ipKey) is { } limited) return limited;
            // The new code replaces the old one, with a fresh five minutes and five tries.
            tx.Execute("UPDATE challenges SET code_hash = $hash, sends = sends + 1, sent_at = $now, expires_at = $until, attempts = 0, state = 'Sending' WHERE id = $id",
                ("$hash", CodeHash(id, row.Sends + 1, code)), ("$now", now), ("$until", now + (long)CodeLife.TotalSeconds), ("$id", id));
            CountSend(tx, row.EmailKey, who.Id, ipKey);
            (address, purpose) = (row.Email, row.Purpose);
            return null;
        });
        return refused ?? await DeliverAsync(id, address!, purpose, code, now, cancel);
    }

    private async Task<IResult> DeliverAsync(string id, string address, Purpose purpose, string code, long now, CancellationToken cancel)
    {
        try
        {
            await email.SendAsync(Templates.Code(settings.ProductName, address, purpose, code), cancel);
        }
        catch (EmailDeliveryException)
        {
            store.Run(tx => tx.Execute("UPDATE challenges SET state = 'Failed', code_hash = NULL WHERE id = $id AND state = 'Sending'", ("$id", id)));
            log.LogWarning("Code for challenge {Challenge} was not delivered", id);
            return Problem(502, "delivery_failed", "The verification email could not be sent. Try again in a minute.");
        }
        store.Run(tx => tx.Execute("UPDATE challenges SET state = 'Pending' WHERE id = $id AND state = 'Sending'", ("$id", id)));
        log.LogInformation("Code sent for challenge {Challenge} ({Purpose})", id, purpose);
        return Results.Json(new
        {
            challengeId = id,
            expiresAt = DateTimeOffset.FromUnixTimeSeconds(now + (long)CodeLife.TotalSeconds),
            resendAfterSeconds = (int)Cooldown.TotalSeconds,
            attemptsLeft = MaxAttempts,
            codeLength = Keyed.CodeDigits,
        }, statusCode: 202);
    }

    /// <summary>Checks a code. A wrong code uses one of five tries; the fifth ends it. A right one ends it too, and earns a receipt.</summary>
    public IResult Verify(Installation who, string id, VerifyRequest body)
    {
        var digits = new string((body.Code ?? "").Where(char.IsAsciiDigit).ToArray());
        if (digits.Length != Keyed.CodeDigits) return Problem(400, "invalid_code", $"Enter the {Keyed.CodeDigits}-digit code from the email.");
        var now = Now;
        return store.Run(tx =>
        {
            var row = Load(tx, who, id);
            if (row is null) return Problem(404, "not_found", "This verification was not found. Start again.");
            switch (row.State)
            {
                case "Verified": return Problem(410, "used", "This code was already used.");
                case "Locked": return Problem(410, "locked", "Too many wrong codes. Ask for a new code.", attemptsLeft: 0);
                case "Pending": break;
                default: return Problem(410, "expired", "There is no code waiting to be checked. Ask for a new code.");
            }
            if (row.ExpiresAt <= now || row.CodeHash is null)
            {
                tx.Execute("UPDATE challenges SET state = 'Expired', code_hash = NULL WHERE id = $id", ("$id", id));
                return Problem(410, "expired", "This code has expired. Ask for a new code.");
            }
            if (!Keyed.Same(row.CodeHash, CodeHash(id, row.Sends, digits)))
            {
                var attempts = (int)row.Attempts + 1;
                var locked = attempts >= MaxAttempts;
                tx.Execute("UPDATE challenges SET attempts = $attempts, state = $state, code_hash = CASE WHEN $locked THEN NULL ELSE code_hash END WHERE id = $id",
                    ("$attempts", attempts), ("$state", locked ? "Locked" : "Pending"), ("$locked", locked), ("$id", id));
                log.LogInformation("Wrong code for challenge {Challenge}, try {Attempt}", id, attempts);
                return locked
                    ? Problem(410, "locked", "Too many wrong codes. That code no longer works: ask for a new one.", attemptsLeft: 0)
                    : Problem(400, "incorrect", $"The code is not correct. {MaxAttempts - attempts} {(MaxAttempts - attempts == 1 ? "try" : "tries")} left.", attemptsLeft: MaxAttempts - attempts);
            }
            // Single use: the code and the address are erased now; the receipt carries the address the program asked about.
            tx.Execute("UPDATE challenges SET state = 'Verified', verified_at = $now, code_hash = NULL, email = NULL WHERE id = $id", ("$now", now), ("$id", id));
            var receipt = signer.Sign(new ReceiptClaims(ReceiptClaims.CurrentType, id, who.Id, Purposes.Name(row.Purpose), row.Email!, row.Binding, now, now + (long)ReceiptLife.TotalSeconds));
            log.LogInformation("Challenge {Challenge} verified", id);
            return Results.Json(new { receipt, expiresAt = DateTimeOffset.FromUnixTimeSeconds(now + (long)ReceiptLife.TotalSeconds) });
        });
    }

    // ---- Notices --------------------------------------------------------------------------------------------------------------------

    /// <summary>A fixed security notice, such as "your password was changed". The program chooses which notice, never its text.</summary>
    public async Task<IResult> NoticeAsync(Installation who, NoticeRequest body, CancellationToken cancel)
    {
        if (!Purposes.TryParseNotice(body.Kind, out var notice)) return Problem(400, "invalid_notice", "Unknown notice.");
        if (Address(body.Email) is not { } address) return Problem(400, "invalid_email", "Enter a valid email address.");
        var emailKey = keyed.Hash("email", address);
        var refused = store.Run(tx =>
        {
            if (Over(tx, "notice-email", emailKey, TimeSpan.FromHours(1), Limits.NoticesPerEmailPerHour)
                || Over(tx, "notice-installation", who.Id, TimeSpan.FromHours(1), Limits.NoticesPerInstallationPerHour))
                return true;
            Count(tx, "notice-email", emailKey);
            Count(tx, "notice-installation", who.Id);
            return false;
        });
        if (refused) return Problem(429, "too_many_notices", "Too many notices. Try again later.");
        try { await email.SendAsync(Templates.ForNotice(settings.ProductName, address, notice), cancel); }
        catch (EmailDeliveryException) { return Problem(502, "delivery_failed", "The notice could not be sent."); }
        log.LogInformation("Notice {Notice} sent for installation {Installation}", notice, who.Id);
        return Results.Json(new { status = "sent" }, statusCode: 202);
    }

    // ---- Housekeeping ---------------------------------------------------------------------------------------------------------------

    /// <summary>Erases addresses and code hashes of finished challenges, and old counters. Rows are kept a week without them, for abuse review.</summary>
    public void Clean()
    {
        var now = Now;
        store.Run(tx =>
        {
            tx.Execute("UPDATE challenges SET state = CASE WHEN state IN ('Sending', 'Pending', 'Failed') THEN 'Expired' ELSE state END, email = NULL, code_hash = NULL WHERE created_at < $old AND (email IS NOT NULL OR code_hash IS NOT NULL)",
                ("$old", now - (long)ChallengeLife.TotalSeconds));
            tx.Execute("DELETE FROM challenges WHERE created_at < $week", ("$week", now - 7 * 86400));
            tx.Execute("DELETE FROM events WHERE at < $old", ("$old", now - 2 * 86400));
        });
    }

    // ---- Shared ---------------------------------------------------------------------------------------------------------------------

    private sealed record Challenge(Purpose Purpose, string? Email, string EmailKey, string Binding, string? CodeHash,
        long CreatedAt, long SentAt, long ExpiresAt, long Attempts, long Sends, string State);

    /// <summary>A challenge of this installation only: another installation's challenge id is "not found".</summary>
    private static Challenge? Load(Tx tx, Installation who, string id) =>
        id.Length > 80 ? null : tx.One("""
            SELECT purpose, email, email_key, binding, code_hash, created_at, sent_at, expires_at, attempts, sends, state
            FROM challenges WHERE id = $id AND installation_id = $who
            """, x => new Challenge(Enum.Parse<Purpose>(x.GetString(0)), x.IsDBNull(1) ? null : x.GetString(1), x.GetString(2), x.GetString(3),
                x.IsDBNull(4) ? null : x.GetString(4), x.GetInt64(5), x.GetInt64(6), x.GetInt64(7), x.GetInt64(8), x.GetInt64(9), x.GetString(10)),
            ("$id", id), ("$who", who.Id));

    private string CodeHash(string challenge, long send, string code) => keyed.Hash("code", $"{challenge}:{send}:{code}");

    private IResult? SendLimit(Tx tx, string emailKey, string installation, string ipKey)
    {
        if (Over(tx, "code-email", emailKey, TimeSpan.FromHours(1), Limits.CodesPerEmailPerHour)
            || Over(tx, "code-email", emailKey, TimeSpan.FromDays(1), Limits.CodesPerEmailPerDay))
            return Problem(429, "too_many_codes", "Too many codes were sent to this email address. Try again later.");
        if (Over(tx, "code-installation", installation, TimeSpan.FromHours(1), Limits.CodesPerInstallationPerHour)
            || Over(tx, "code-ip", ipKey, TimeSpan.FromHours(1), Limits.CodesPerIpPerHour))
            return Problem(429, "too_many_codes", "Too many verification codes were requested. Try again later.");
        return null;
    }

    private void CountSend(Tx tx, string emailKey, string installation, string ipKey)
    {
        Count(tx, "code-email", emailKey);
        Count(tx, "code-installation", installation);
        Count(tx, "code-ip", ipKey);
    }

    private bool Over(Tx tx, string kind, string key, TimeSpan window, int limit) =>
        tx.Count("SELECT count(*) FROM events WHERE kind = $kind AND key = $key AND at > $since",
            ("$kind", kind), ("$key", key), ("$since", Now - (long)window.TotalSeconds)) >= limit;

    private void Count(Tx tx, string kind, string key) =>
        tx.Execute("INSERT INTO events (kind, key, at) VALUES ($kind, $key, $now)", ("$kind", kind), ("$key", key), ("$now", Now));

    /// <summary>A plain, lower-case address, or null. No display names, no line breaks.</summary>
    public static string? Address(string? text)
    {
        var value = (text ?? "").Trim();
        if (value.Length is < 3 or > 254 || value.Any(char.IsControl) || value.Contains(' ')) return null;
        try { return new MailAddress(value) is { DisplayName.Length: 0 } parsed && parsed.Address == value ? value.ToLowerInvariant() : null; }
        catch (FormatException) { return null; }
    }

    private static IResult Wait(long seconds) =>
        Problem(429, "cooldown", $"You can ask for a new code in {Math.Max(1, seconds)} seconds.", retryAfterSeconds: (int)Math.Max(1, seconds));

    public static IResult Problem(int status, string error, string message, int? attemptsLeft = null, int? retryAfterSeconds = null) =>
        Results.Json(new { error, message, attemptsLeft, retryAfterSeconds }, statusCode: status);
}
