using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Billing.Core;
using Microsoft.Data.Sqlite;

namespace Billing.Data;

/// <summary>What a verification is for. Each needs its own codes; a code for one purpose never completes another.</summary>
public enum OtpPurpose { Activate, ResetPassword, ConfirmIdentity, NewContact }

public enum CodeState { NotSent, Sent, Failed, Verified, Expired, Locked }

/// <summary>Email-code status shown on the verification screen. Never holds the code.</summary>
public sealed record ChannelStatus(Channel Channel, string Masked, CodeState State, string Note, int SecondsToResend, int AttemptsLeft);

/// <summary>A verification in progress. The token is the only key to it; the database keeps only its hash.</summary>
public sealed record OtpStatus(string Token, OtpPurpose Purpose, IReadOnlyList<ChannelStatus> Channels, DateTimeOffset ExpiresAt)
{
    public bool Complete => Channels.Count > 0 && Channels.All(x => x.State == CodeState.Verified);
}

/// <summary>The password was right, but the login's email is not verified yet.</summary>
public sealed class PendingVerificationException(string token) : BillingException("Verify your email to start using this login.")
{
    public string Token { get; } = token;
}

public sealed record ContactDetails(string Email, string Mobile, bool EmailVerified, bool AwaitingVerification)
{
    public bool Verified => EmailVerified && Email.Length > 0;
}

public sealed record RecoveryRequestInput(string Username, string FullName, string NewEmail, string NewMobile, string Reason);

public sealed record RecoveryRequest(long Id, string Username, string FullName, string NewEmail, string NewMobile, string Reason, DateTimeOffset SubmittedAt,
    string Status, string ReviewedBy, DateTimeOffset? ReviewedAt, string IdentityCheck, string ReviewNote, bool AccountFound);

/// <summary>
/// Verification by email, through the GST Billing email service. Mobile numbers remain ordinary contact information.
/// The service makes, emails and checks the codes (8 random digits, a 5-minute life, one use, 5 wrong tries, a new one after
/// 60 seconds at the earliest, which ends the earlier one). This program never sees a code: a right code earns a receipt signed by
/// the service, and a verification counts here only once that receipt's signature, installation, purpose, address and binding all
/// match, and it has not been used before. Logins, passwords and every business record stay in the local database.
/// Sending limits are left to the email service; this program keeps only the 60-second wait between codes and 5 wrong tries.
/// </summary>
public sealed class AccountSecurity(Database db, IOtpService otp)
{
    public static readonly TimeSpan CodeLife = TimeSpan.FromMinutes(5), FlowLife = TimeSpan.FromMinutes(15), ResendAfter = TimeSpan.FromSeconds(60);
    public const int MaxAttempts = 5, CodesPerHour = 1000, FlowsPerHour = 1000, RecoveryRequestsPerDay = 3;
    private int legacyMobileCodesRetired;

    private const string ResetCodeNote = "If this address is eligible, a code will arrive by email. It expires after five minutes.";

    // ---- Starting a verification --------------------------------------------------------------------------------------------------

    /// <summary>Forgot password: an email code to the login's verified email.</summary>
    public OtpStatus StartPasswordReset(string email)
    {
        RequireReady(Channel.Email);
        var address = Contacts.Email(email);
        var token = db.Write(connection =>
        {
            var user = Find(connection, "email = $email COLLATE NOCASE", ("$email", address));
            if (user is not { Active: true, Contacts.Verified: true }) return null;
            if (connection.Scalar<long>("SELECT count(*) FROM otp_flows WHERE user_id = $id AND created_at > $since",
                    ("$id", user.Id), ("$since", Stamp(db.Clock.GetUtcNow().AddHours(-1)))) >= FlowsPerHour) return null;
            var created = CreateFlow(connection, db, user.Id, OtpPurpose.ResetPassword);
            db.Audit(connection, null, "password reset requested", user.Username);
            return created;
        });
        if (token is null)
        {
            // Keep the same UI path for unknown, ineligible, and rate-limited addresses.
            token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            return new OtpStatus(token, OtpPurpose.ResetPassword,
                [new ChannelStatus(Channel.Email, Contacts.Mask(address), CodeState.Sent, ResetCodeNote, (int)ResendAfter.TotalSeconds, MaxAttempts)],
                db.Clock.GetUtcNow() + FlowLife);
        }
        return Send(token);
    }

    /// <summary>A signed-in person proves again that they hold their email before a password reset or contact change.</summary>
    public OtpStatus StartIdentityCheck(Session session)
    {
        session.Require(Permission.ViewRecords);
        RequireReady(Channel.Email);
        var token = db.Write(connection =>
        {
            var user = Find(connection, "id = $id", ("$id", session.UserId)) ?? throw new BillingException("This login no longer exists.");
            if (!user.Contacts.Verified) throw new BillingException("Your email is not verified yet. Add and verify it first.");
            return CreateFlow(connection, db, user.Id, OtpPurpose.ConfirmIdentity);
        });
        return Send(token);
    }

    /// <summary>
    /// Verifies a new email by code. Mobile remains contact information and can be changed after an email identity check,
    /// or, before email verification, with the account password.
    /// </summary>
    public OtpStatus StartContactChange(Session session, string? identityToken, string? password, string? newEmail, string? newMobile)
    {
        session.Require(Permission.ViewRecords);
        var email = string.IsNullOrWhiteSpace(newEmail) ? null : Contacts.Email(newEmail);
        var mobile = string.IsNullOrWhiteSpace(newMobile) ? null : Contacts.Mobile(newMobile);
        RequireReady(Channel.Email);
        var token = db.Write(connection =>
        {
            var user = Find(connection, "id = $id", ("$id", session.UserId)) ?? throw new BillingException("This login no longer exists.");
            if (user.Contacts.Verified)
            {
                if (identityToken is null) throw new BillingException("Verify your current email first.");
                Check(connection, identityToken, OtpPurpose.ConfirmIdentity, user.Id, consume: false);
                if (email == user.Contacts.Email) email = null;
                if (mobile == user.Contacts.Mobile) mobile = null;
                if (email is null && mobile is null) throw new BillingException("Enter a new email or a new mobile number.");
            }
            else
            {
                // First email for a login made before this version: prove the password, then verify the email.
                if (email is null) throw new BillingException("Enter the email address to verify.");
                if (!Passwords.Verify(password ?? "", user.PasswordHash))
                {
                    db.Audit(connection, session, "contact change refused", user.Username, "wrong password");
                    throw new BillingException("The password is not correct.");
                }
            }
            return CreateFlow(connection, db, user.Id, OtpPurpose.NewContact, email, mobile);
        });
        return Send(token);
    }

    /// <summary>An administrator sends the codes for a login they have just added, so its owner can verify on the spot.</summary>
    public OtpStatus StartActivation(Session administrator, long userId)
    {
        administrator.Require(Permission.Administer);
        RequireReady(Channel.Email);
        var token = db.Write(connection =>
        {
            var user = Find(connection, "id = $id", ("$id", userId)) ?? throw new BillingException("This login no longer exists.");
            if (!user.Contacts.AwaitingVerification) throw new BillingException($"{user.Username} is already verified.");
            return CreateFlow(connection, db, user.Id, OtpPurpose.Activate);
        });
        return Send(token);
    }

    /// <summary>Makes a verification. Earlier unfinished ones of the same purpose for the login end here, with their codes.</summary>
    internal static string CreateFlow(SqliteConnection connection, Database db, long userId, OtpPurpose purpose, string? newEmail = null, string? newMobile = null)
    {
        var now = db.Clock.GetUtcNow();
        if (connection.Scalar<long>("SELECT count(*) FROM otp_flows WHERE user_id = $id AND created_at > $since", ("$id", userId), ("$since", Stamp(now.AddHours(-1)))) >= FlowsPerHour)
            throw new BillingException("Too many verification requests for this login. Try again in an hour.");
        var (old, stamp) = ("SELECT token_hash FROM otp_flows WHERE user_id = $id AND purpose = $purpose AND used_at IS NULL AND expires_at > $now", Stamp(now));
        connection.Execute($"UPDATE otp_codes SET closed_at = $now WHERE closed_at IS NULL AND flow_hash IN ({old})", ("$id", userId), ("$purpose", purpose.ToString()), ("$now", stamp));
        connection.Execute("UPDATE otp_flows SET expires_at = $now WHERE user_id = $id AND purpose = $purpose AND used_at IS NULL AND expires_at > $now", ("$id", userId), ("$purpose", purpose.ToString()), ("$now", stamp));
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        connection.Execute("INSERT INTO otp_flows (token_hash, user_id, purpose, new_email, new_mobile, created_at, expires_at) VALUES ($hash, $id, $purpose, $email, $mobile, $now, $until)",
            ("$hash", HashToken(token)), ("$id", userId), ("$purpose", purpose.ToString()), ("$email", newEmail), ("$mobile", newMobile), ("$now", stamp), ("$until", Stamp(now + FlowLife)));
        return token;
    }

    // ---- Codes ----------------------------------------------------------------------------------------------------------------------

    /// <summary>Sends the first code on each channel that has none yet. A failure shows in the status; it is never reported as sent.</summary>
    public OtpStatus Send(string token)
    {
        RequireReady([.. Status(token).Channels.Select(x => x.Channel)]);
        foreach (var channel in Status(token).Channels.Where(x => x.State == CodeState.NotSent).Select(x => x.Channel)) Issue(token, channel);
        return Status(token);
    }

    /// <summary>A new code on one channel, which ends the earlier one. Allowed 60 seconds after the last.</summary>
    public OtpStatus Resend(string token, Channel channel)
    {
        Issue(token, channel);
        return Status(token);
    }

    private void Issue(string token, Channel channel)
    {
        var (destination, purpose, flowHash, userId, previous) = db.Write(connection =>
        {
            var flow = Open(connection, token);
            var destination = Destinations(connection, flow).FirstOrDefault(x => x.Channel == channel).Destination
                ?? throw new BillingException("This verification does not use email.");
            var now = db.Clock.GetUtcNow();
            if (connection.Scalar<string>("SELECT max(created_at) FROM otp_codes WHERE flow_hash = $flow AND channel = $channel", ("$flow", flow.Hash), ("$channel", channel.ToString())) is { } last
                && Parse(last) + ResendAfter is var allowed && allowed > now)
                throw new BillingException($"You can ask for a new code in {Math.Ceiling((allowed - now).TotalSeconds):0} seconds.");
            if (connection.Scalar<long>("SELECT count(*) FROM otp_codes WHERE user_id = $id AND channel = $channel AND created_at > $since",
                    ("$id", flow.UserId), ("$channel", channel.ToString()), ("$since", Stamp(now.AddHours(-1)))) >= CodesPerHour)
                throw new BillingException("Too many codes were sent to this email in the last hour. Try again later.");
            // The service's challenge for this verification, if one was made: a new code then replaces its code.
            var previous = connection.Scalar<string>("SELECT challenge_id FROM otp_codes WHERE flow_hash = $flow AND channel = $channel AND challenge_id IS NOT NULL AND verified_at IS NULL ORDER BY id DESC LIMIT 1",
                ("$flow", flow.Hash), ("$channel", channel.ToString()));
            return (destination, flow.Purpose, flow.Hash, flow.UserId, previous);
        });

        // Asked for outside the database, so a slow service never holds it. A code that was not sent is recorded as such, never as sent.
        OtpChallenge? challenge = null;
        var problem = "";
        try
        {
            try { challenge = previous is null ? otp.Request(purpose, destination, flowHash) : otp.Resend(previous); }
            catch (ChallengeEndedException) { challenge = otp.Request(purpose, destination, flowHash); }
        }
        catch (DeliveryException failure) { problem = failure.Message; }
        db.Write(connection =>
        {
            var now = db.Now;
            connection.Execute("UPDATE otp_codes SET closed_at = $now WHERE flow_hash = $flow AND channel = $channel AND closed_at IS NULL", ("$now", now), ("$flow", flowHash), ("$channel", channel.ToString()));
            connection.Execute("""
                INSERT INTO otp_codes (flow_hash, user_id, channel, destination, code_hash, created_at, expires_at, sent, problem, closed_at, challenge_id)
                VALUES ($flow, $user, $channel, $to, '', $now, $until, $sent, $problem, $closed, $challenge)
                """, ("$flow", flowHash), ("$user", userId), ("$channel", channel.ToString()), ("$to", destination), ("$now", now),
                ("$until", challenge is null ? now : Stamp(challenge.ExpiresAt)), ("$sent", challenge is not null), ("$problem", problem),
                ("$closed", challenge is null ? now : null), ("$challenge", challenge?.ChallengeId));
            db.Audit(connection, null, challenge is null ? "code not sent" : "code sent", userId.ToString(CultureInfo.InvariantCulture),
                $"{purpose}, email {Contacts.Mask(destination)}{(challenge is null ? ": " + problem : "")}");
        });
    }

    /// <summary>
    /// Checks one code with the service. A wrong code uses up one of the five tries; the fifth ends the code. A right one counts
    /// only when the service's signed receipt matches this verification exactly, and only once.
    /// </summary>
    public OtpStatus Verify(string token, Channel channel, string typed)
    {
        var digits = OneTimeCodes.Normalise(typed);
        if (digits.Length != OneTimeCodes.Digits) throw new BillingException($"Enter the {OneTimeCodes.Digits}-digit code from your email.");
        var waiting = db.Write<(string Problem, CodeRow? Row)>(connection =>
        {
            var flow = Open(connection, token);
            var row = connection.Query("SELECT id, challenge_id, destination, expires_at FROM otp_codes WHERE flow_hash = $flow AND channel = $channel AND closed_at IS NULL ORDER BY id DESC LIMIT 1",
                x => new CodeRow(x.Number("id"), x.TextOrNull("challenge_id"), x.Text("destination"), Parse(x.Text("expires_at"))), ("$flow", flow.Hash), ("$channel", channel.ToString())).SingleOrDefault();
            if (row is null) return ("There is no code waiting to be checked. Ask for a new code.", null);
            if (row.Challenge is null || row.Expires <= db.Clock.GetUtcNow())
            {
                // Expired, or a code from before the GST Billing email service, which only the earlier program could check.
                connection.Execute("UPDATE otp_codes SET closed_at = $now WHERE id = $id", ("$now", db.Now), ("$id", row.Id));
                return ("This code has expired. Ask for a new code.", null);
            }
            return ("", row);
        });
        if (waiting.Row is not { } code) throw new BillingException(waiting.Problem);

        OtpCheck answer;
        try { answer = otp.Verify(code.Challenge!, digits); }
        catch (DeliveryException failure) { throw new BillingException(failure.Message); }
        VerifiedReceipt? receipt = null;
        if (answer.Receipt is { } signed)
        {
            try { receipt = otp.ReadReceipt(signed); }
            catch (DeliveryException failure) { throw new BillingException(failure.Message); }
        }

        // A wrong try must be saved, so the outcome leaves the transaction first and is raised afterwards.
        var problem = db.Write(connection =>
        {
            var flow = Open(connection, token);
            if (receipt is null)
            {
                connection.Execute("UPDATE otp_codes SET attempts = $attempts, closed_at = $closed WHERE id = $id",
                    ("$attempts", MaxAttempts - answer.AttemptsLeft), ("$closed", answer.Ended ? db.Now : null), ("$id", code.Id));
                db.Audit(connection, null, "wrong code", flow.UserId.ToString(CultureInfo.InvariantCulture), $"{flow.Purpose}, email, {answer.AttemptsLeft} left");
                return answer.Message;
            }
            var now = db.Clock.GetUtcNow();
            if (receipt.ChallengeId != code.Challenge || receipt.Purpose != flow.Purpose || receipt.Binding != flow.Hash
                || !string.Equals(receipt.Email, code.Destination, StringComparison.OrdinalIgnoreCase) || receipt.ExpiresAt <= now)
            {
                connection.Execute("UPDATE otp_codes SET closed_at = $now WHERE id = $id", ("$now", Stamp(now)), ("$id", code.Id));
                db.Audit(connection, null, "receipt refused", flow.UserId.ToString(CultureInfo.InvariantCulture), $"{flow.Purpose}, email");
                return "The verification could not be confirmed. Ask for a new code.";
            }
            if (connection.Scalar<long>("SELECT count(*) FROM otp_codes WHERE receipt_id = $receipt", ("$receipt", receipt.ChallengeId)) > 0)
                return "This code was already used. Ask for a new code.";
            connection.Execute("UPDATE otp_codes SET verified_at = $now, closed_at = $now, receipt_id = $receipt WHERE id = $id",
                ("$now", Stamp(now)), ("$receipt", receipt.ChallengeId), ("$id", code.Id));
            db.Audit(connection, null, "code verified", flow.UserId.ToString(CultureInfo.InvariantCulture), $"{flow.Purpose}, email");
            return (string?)null;
        });
        return problem is null ? Status(token) : throw new BillingException(problem);
    }

    private sealed record CodeRow(long Id, string? Challenge, string Destination, DateTimeOffset Expires);

    public OtpStatus Status(string token)
    {
        RetireLegacyMobileCodes();
        using var connection = db.Open();
        var flow = Load(connection, token) ?? throw Gone();
        var now = db.Clock.GetUtcNow();
        var channels = new List<ChannelStatus>();
        foreach (var (channel, destination) in Destinations(connection, flow))
        {
            var last = connection.Query("SELECT * FROM otp_codes WHERE flow_hash = $flow AND channel = $channel ORDER BY id DESC LIMIT 1", x => new
            {
                Created = Parse(x.Text("created_at")), Expires = Parse(x.Text("expires_at")), Attempts = x.Number("attempts"), Sent = x.Flag("sent"),
                Problem = x.Text("problem"), Verified = x.TextOrNull("verified_at") is not null, Closed = x.TextOrNull("closed_at") is not null,
            }, ("$flow", flow.Hash), ("$channel", channel.ToString())).SingleOrDefault();
            var masked = Contacts.Mask(destination);
            var (state, note) = last switch
            {
                null => (CodeState.NotSent, "No code sent yet"),
                { Verified: true } => (CodeState.Verified, "Verified"),
                { Problem.Length: > 0 } x => (CodeState.Failed, x.Problem),
                { Closed: true, Attempts: >= MaxAttempts } => (CodeState.Locked, "Too many wrong codes. Ask for a new code."),
                { Closed: true } => (CodeState.Expired, "This code no longer works. Ask for a new code."),
                var x when x.Expires <= now => (CodeState.Expired, "The code has expired. Ask for a new code."),
                _ => (CodeState.Sent, $"Code sent to {masked} by GST Billing email. It expires at {TimeZoneInfo.ConvertTime(last.Expires, db.Clock.LocalTimeZone):HH:mm}."),
            };
            var wait = last is null ? 0 : Math.Max(0, (int)Math.Ceiling((last.Created + ResendAfter - now).TotalSeconds));
            channels.Add(new ChannelStatus(channel, masked, state, note, state == CodeState.Verified ? 0 : wait, last is null ? MaxAttempts : (int)Math.Max(0, MaxAttempts - last.Attempts)));
        }
        return new OtpStatus(token, flow.Purpose, channels, flow.Expires);
    }

    // ---- Finishing --------------------------------------------------------------------------------------------------------------------

    /// <summary>The new login's email is verified: it can sign in now.</summary>
    /// <returns>The username.</returns>
    public string Activate(string token) => db.Write(connection =>
    {
        var flow = Check(connection, token, OtpPurpose.Activate, null, consume: true);
        var username = connection.Scalar<string>("SELECT username FROM users WHERE id = $id", ("$id", flow.UserId))!;
        connection.Execute("UPDATE users SET email_verified_at = $now, awaiting_verification = 0 WHERE id = $id", ("$now", db.Now), ("$id", flow.UserId));
        db.Audit(connection, null, "login verified", username, "email");
        return username;
    });

    /// <summary>Forgot password, after the email code. Every other code and verification of the login ends, and its email is told.</summary>
    public void ResetPassword(string token, string newPassword)
    {
        RequirePassword(newPassword);
        var userId = db.Write(connection =>
        {
            var flow = Check(connection, token, OtpPurpose.ResetPassword, null, consume: true);
            SetPassword(connection, flow.UserId, newPassword);
            db.Audit(connection, null, "password reset", Username(connection, flow.UserId), "with email code");
            return flow.UserId;
        });
        Session.Invalidate(userId);
        NotifyPasswordChanged(userId);
    }

    /// <summary>Settings, Security: a new password after the person has verified their email again.</summary>
    public void ResetOwnPassword(Session session, string identityToken, string newPassword)
    {
        session.Require(Permission.ViewRecords);
        RequirePassword(newPassword);
        db.Write(connection =>
        {
            Check(connection, identityToken, OtpPurpose.ConfirmIdentity, session.UserId, consume: true);
            SetPassword(connection, session.UserId, newPassword);
            db.Audit(connection, session, "password reset", session.Username, "with email code");
        });
        NotifyPasswordChanged(session.UserId);
    }

    /// <summary>Saves changed contact information only after the email code has been verified. Email notices go to earlier verified addresses.</summary>
    public void ChangeContacts(Session session, string? identityToken, string newToken)
    {
        session.Require(Permission.ViewRecords);
        var (before, after) = db.Write(connection =>
        {
            var user = Find(connection, "id = $id", ("$id", session.UserId)) ?? throw new BillingException("This login no longer exists.");
            if (user.Contacts.Verified) Check(connection, identityToken ?? throw new BillingException("Verify your current email first."), OtpPurpose.ConfirmIdentity, user.Id, consume: true);
            var flow = Check(connection, newToken, OtpPurpose.NewContact, user.Id, consume: true);
            var (email, mobile) = (flow.NewEmail ?? user.Contacts.Email, flow.NewMobile ?? user.Contacts.Mobile);
            connection.Execute("""
                UPDATE users SET email = $email, mobile = $mobile, awaiting_verification = 0,
                  email_verified_at = CASE WHEN $emailNew THEN $now ELSE email_verified_at END,
                  mobile_verified_at = CASE WHEN $mobileNew THEN NULL ELSE mobile_verified_at END
                WHERE id = $id
                """, ("$email", email), ("$mobile", mobile), ("$emailNew", flow.NewEmail is not null), ("$mobileNew", flow.NewMobile is not null), ("$now", db.Now), ("$id", user.Id));
            EndFlows(connection, user.Id);
            db.Audit(connection, session, "contacts changed", user.Username,
                $"email {Contacts.Mask(user.Contacts.Email)} to {Contacts.Mask(email)}, mobile contact changed");
            return (user.Contacts, new ContactDetails(email, mobile, true, false));
        });
        Tell(session.UserId, SecurityNotice.ContactDetailsChanged, Earlier(before, after));
    }

    public ContactDetails ContactsOf(Session session)
    {
        session.Require(Permission.ViewRecords);
        using var connection = db.Open();
        return (Find(connection, "id = $id", ("$id", session.UserId)) ?? throw new BillingException("This login no longer exists.")).Contacts;
    }

    // ---- Account recovery by an administrator ----------------------------------------------------------------------------------------

    /// <summary>For someone who has lost access to their email. Nothing changes until an administrator approves it.</summary>
    public void RequestRecovery(RecoveryRequestInput input)
    {
        var (username, name, reason) = (input.Username.Trim(), input.FullName.Trim(), input.Reason.Trim());
        if (username.Length == 0) throw new BillingException("Enter your username.");
        if (name.Length < 3) throw new BillingException("Enter your full name.");
        var email = Contacts.Email(input.NewEmail);
        var mobile = string.IsNullOrWhiteSpace(input.NewMobile) ? "" : Contacts.Mobile(input.NewMobile);
        if (reason.Length < 10) throw new BillingException("Say briefly what happened and how the administrator can reach you.");
        var userId = db.Write(connection =>
        {
            var since = Stamp(db.Clock.GetUtcNow().AddDays(-1));
            if (connection.Scalar<long>("SELECT count(*) FROM recovery_requests WHERE username = $name COLLATE NOCASE AND submitted_at > $since", ("$name", username), ("$since", since)) >= RecoveryRequestsPerDay
                || connection.Scalar<long>("SELECT count(*) FROM recovery_requests WHERE submitted_at > $since", ("$since", since)) >= 30)
                throw new BillingException("Too many recovery requests today. Speak to an administrator in person.");
            var id = connection.Query("SELECT id FROM users WHERE username = $name", x => (long?)x.Number("id"), ("$name", username)).SingleOrDefault();
            connection.Execute("INSERT INTO recovery_requests (username, user_id, full_name, new_email, new_mobile, reason, submitted_at) VALUES ($name, $id, $full, $email, $mobile, $reason, $now)",
                ("$name", username), ("$id", id), ("$full", name), ("$email", email), ("$mobile", mobile), ("$reason", reason), ("$now", db.Now));
            db.Audit(connection, null, "recovery requested", username, id is null ? "no such login" : "");
            return id;
        });
        if (userId is { } known)
            Tell(known, SecurityNotice.RecoveryRequested);
    }

    public List<RecoveryRequest> RecoveryRequests(Session administrator)
    {
        administrator.Require(Permission.Administer);
        using var connection = db.Open();
        return connection.Query("""
            SELECT r.*, coalesce(u.display_name, '') AS reviewer, r.user_id IS NOT NULL AND EXISTS (SELECT 1 FROM users WHERE id = r.user_id) AS found
            FROM recovery_requests r LEFT JOIN users u ON u.id = r.reviewed_by ORDER BY r.status = 'Open' DESC, r.id DESC LIMIT 200
            """, x => new RecoveryRequest(x.Number("id"), x.Text("username"), x.Text("full_name"), x.Text("new_email"), x.Text("new_mobile"), x.Text("reason"), Parse(x.Text("submitted_at")),
                x.Text("status"), x.Text("reviewer"), x.TextOrNull("reviewed_at") is { } at ? Parse(at) : null, x.Text("identity_check"), x.Text("review_note"), x.Flag("found")));
    }

    /// <summary>
    /// After the administrator has confirmed who the person is, outside this program. The login gets the new email and mobile contact;
    /// the email remains unverified until its owner completes email verification.
    /// </summary>
    public void ApproveRecovery(Session administrator, long requestId, string identityCheck, string note)
    {
        administrator.Require(Permission.Administer);
        var check = identityCheck.Trim();
        if (check.Length < 10) throw new BillingException("Describe how you confirmed who this is, such as \"Met in person and checked the Aadhaar card\".");
        var (userId, before, after) = db.Write(connection =>
        {
            var request = Request(connection, requestId);
            if (request.UserId is not { } id || Find(connection, "id = $id", ("$id", id)) is not { } user) throw new BillingException($"There is no login named {request.Username}. Reject this request.");
            if (id == administrator.UserId) throw new BillingException("You cannot approve a request for your own login. Ask another administrator.");
            connection.Execute("""
                UPDATE users SET email = $email, mobile = $mobile, email_verified_at = NULL, mobile_verified_at = NULL, awaiting_verification = 1, failed_attempts = 0, locked_until = NULL
                WHERE id = $id
                """, ("$email", request.NewEmail), ("$mobile", request.NewMobile), ("$id", id));
            EndFlows(connection, id);
            connection.Execute("UPDATE recovery_requests SET status = 'Approved', reviewed_by = $admin, reviewed_at = $now, identity_check = $check, review_note = $note WHERE id = $request",
                ("$admin", administrator.UserId), ("$now", db.Now), ("$check", check), ("$note", note.Trim()), ("$request", requestId));
            db.Audit(connection, administrator, "recovery approved", user.Username,
                $"request {requestId}; email {Contacts.Mask(user.Contacts.Email)} to {Contacts.Mask(request.NewEmail)}; mobile contact replaced; identity checked: {check}");
            return (id, user.Contacts, new ContactDetails(request.NewEmail, request.NewMobile, false, true));
        });
        Session.Invalidate(userId);
        // Only the earlier email is told: the new email is not verified yet.
        Tell(userId, SecurityNotice.ContactDetailsReplaced, Earlier(before, after), verifiedOnly: false, onlyExtra: true);
    }

    public void RejectRecovery(Session administrator, long requestId, string note)
    {
        administrator.Require(Permission.Administer);
        if (note.Trim().Length < 3) throw new BillingException("Give a reason for rejecting it.");
        db.Write(connection =>
        {
            var request = Request(connection, requestId);
            connection.Execute("UPDATE recovery_requests SET status = 'Rejected', reviewed_by = $admin, reviewed_at = $now, review_note = $note WHERE id = $request",
                ("$admin", administrator.UserId), ("$now", db.Now), ("$note", note.Trim()), ("$request", requestId));
            db.Audit(connection, administrator, "recovery rejected", request.Username, $"request {requestId}: {note.Trim()}");
        });
    }

    private sealed record RequestRow(string Username, long? UserId, string NewEmail, string NewMobile);

    private static RequestRow Request(SqliteConnection connection, long id) =>
        connection.Query("SELECT username, user_id, new_email, new_mobile FROM recovery_requests WHERE id = $id AND status = 'Open'",
            x => new RequestRow(x.Text("username"), x.NumberOrNull("user_id"), x.Text("new_email"), x.Text("new_mobile")), ("$id", id)).SingleOrDefault()
        ?? throw new BillingException("This request has already been dealt with.");

    // ---- Notices ----------------------------------------------------------------------------------------------------------------------

    public void NotifyPasswordChanged(long userId) => Tell(userId, SecurityNotice.PasswordChanged);

    /// <summary>
    /// Asks the email service to send a fixed notice to the login's verified email and any earlier verified email given.
    /// Never stops the work it reports on.
    /// </summary>
    public void Tell(long userId, SecurityNotice notice, IEnumerable<(Channel Channel, string Destination)>? also = null, bool verifiedOnly = true, bool onlyExtra = false)
    {
        var targets = new List<(Channel, string)>();
        if (!onlyExtra)
        {
            using var connection = db.Open();
            if (Find(connection, "id = $id", ("$id", userId)) is { } user)
            {
                if (user.Contacts.Email.Length > 0 && (user.Contacts.EmailVerified || !verifiedOnly)) targets.Add((Channel.Email, user.Contacts.Email));
            }
        }
        targets.AddRange(also ?? []);
        foreach (var (channel, destination) in targets.Distinct())
        {
            if (channel != Channel.Email) continue;
            try { otp.Notify(notice, destination); }
            catch (DeliveryException problem)
            {
                try { db.Write(connection => db.Audit(connection, null, "notice not sent", userId.ToString(CultureInfo.InvariantCulture), $"{notice}, email {Contacts.Mask(destination)}: {problem.Message}")); }
                catch (SqliteException) { } // the notice is a courtesy; the change itself is saved
            }
        }
    }

    /// <summary>The earlier verified contacts that are being replaced, so they hear about it too.</summary>
    private static IEnumerable<(Channel, string)> Earlier(ContactDetails before, ContactDetails after)
    {
        if (before.EmailVerified && before.Email.Length > 0 && before.Email != after.Email) yield return (Channel.Email, before.Email);
    }

    // ---- Shared ---------------------------------------------------------------------------------------------------------------------

    private sealed record UserRow(long Id, string Username, string PasswordHash, bool Active, ContactDetails Contacts);
    private sealed record FlowRow(string Hash, long UserId, OtpPurpose Purpose, string? NewEmail, string? NewMobile, DateTimeOffset Expires, bool Used);

    private static UserRow? Find(SqliteConnection connection, string where, params (string, object?)[] values) =>
        connection.Query($"SELECT * FROM users WHERE {where}", x => new UserRow(x.Number("id"), x.Text("username"), x.Text("password_hash"), x.Flag("active"),
            new ContactDetails(x.Text("email"), x.Text("mobile"), x.TextOrNull("email_verified_at") is not null, x.Flag("awaiting_verification"))), values).SingleOrDefault();

    private static string Username(SqliteConnection connection, long id) => connection.Scalar<string>("SELECT username FROM users WHERE id = $id", ("$id", id)) ?? id.ToString(CultureInfo.InvariantCulture);

    private static FlowRow? Load(SqliteConnection connection, string token) =>
        connection.Query("SELECT * FROM otp_flows WHERE token_hash = $hash", x => new FlowRow(x.Text("token_hash"), x.Number("user_id"), x.Choice<OtpPurpose>("purpose"),
            x.TextOrNull("new_email"), x.TextOrNull("new_mobile"), Parse(x.Text("expires_at")), x.TextOrNull("used_at") is not null), ("$hash", HashToken(token))).SingleOrDefault();

    /// <summary>A verification that can still take codes.</summary>
    private FlowRow Open(SqliteConnection connection, string token)
    {
        var flow = Load(connection, token);
        if (flow is null || flow.Used || flow.Expires <= db.Clock.GetUtcNow()) throw Gone();
        return flow;
    }

    /// <summary>A finished verification for this purpose and login, with every code it needs verified. Consuming it makes it unusable again.</summary>
    private FlowRow Check(SqliteConnection connection, string token, OtpPurpose purpose, long? userId, bool consume)
    {
        var flow = Open(connection, token);
        if (flow.Purpose != purpose || (userId is { } id && flow.UserId != id)) throw Gone();
        foreach (var (channel, _) in Destinations(connection, flow))
            if (connection.Scalar<long>("SELECT count(*) FROM otp_codes WHERE flow_hash = $flow AND channel = $channel AND verified_at IS NOT NULL", ("$flow", flow.Hash), ("$channel", channel.ToString())) == 0)
                throw new BillingException("Verify the code sent to your email first.");
        if (!consume) return flow;
        var now = db.Now;
        connection.Execute("UPDATE otp_flows SET used_at = $now WHERE token_hash = $hash", ("$now", now), ("$hash", flow.Hash));
        connection.Execute("UPDATE otp_codes SET closed_at = $now WHERE flow_hash = $hash AND closed_at IS NULL", ("$now", now), ("$hash", flow.Hash));
        return flow;
    }

    /// <summary>Where the email code goes: the login's email, or the new address being verified. Legacy flows without a new email use the current email.</summary>
    private static List<(Channel Channel, string Destination)> Destinations(SqliteConnection connection, FlowRow flow)
    {
        var user = Find(connection, "id = $id", ("$id", flow.UserId)) ?? throw Gone();
        if (flow.Purpose == OtpPurpose.NewContact)
            return (flow.NewEmail ?? user.Contacts.Email) is { Length: > 0 } email ? [(Channel.Email, email)] : [];
        return user.Contacts.Email.Length > 0 ? [(Channel.Email, user.Contacts.Email)] : [];
    }

    private void SetPassword(SqliteConnection connection, long userId, string password)
    {
        connection.Execute("UPDATE users SET password_hash = $hash, failed_attempts = 0, locked_until = NULL WHERE id = $id", ("$hash", Passwords.Hash(password)), ("$id", userId));
        EndFlows(connection, userId);
    }

    /// <summary>Closes obsolete mobile-code records without touching their flows, email codes, recovery requests, or audit history.</summary>
    private void RetireLegacyMobileCodes()
    {
        if (System.Threading.Interlocked.Exchange(ref legacyMobileCodesRetired, 1) != 0) return;
        db.Write(connection => connection.Execute("UPDATE otp_codes SET closed_at = $now WHERE channel = 'Sms' AND closed_at IS NULL", ("$now", db.Now)));
    }

    /// <summary>Ends every unfinished verification and code of the login.</summary>
    private void EndFlows(SqliteConnection connection, long userId)
        => CloseFlows(connection, db, userId);

    internal static void CloseFlows(SqliteConnection connection, Database db, long userId)
    {
        var now = db.Now;
        connection.Execute("UPDATE otp_codes SET closed_at = $now WHERE user_id = $id AND closed_at IS NULL", ("$now", now), ("$id", userId));
        connection.Execute("UPDATE otp_flows SET expires_at = $now WHERE user_id = $id AND used_at IS NULL AND expires_at > $now", ("$now", now), ("$id", userId));
    }

    /// <summary>
    /// Stops before anything is made or counted when the email service cannot be used, so nobody waits for a code that cannot come.
    /// </summary>
    private void RequireReady(params Channel[] channels)
    {
        if (channels.Length > 0 && otp.WhyNotReady() is { } problem) throw new BillingException("Email codes cannot be sent right now. " + problem);
    }

    private static void RequirePassword(string password)
    {
        if (Passwords.Check(password) is { } problem) throw new BillingException(problem);
    }

    private static BillingException Gone() => new("This verification has ended or expired. Start again.");
    private static string HashToken(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    internal static string Stamp(DateTimeOffset time) => time.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
    private static DateTimeOffset Parse(string stamp) => DateTimeOffset.Parse(stamp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
}
