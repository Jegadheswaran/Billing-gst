using System.Globalization;
using System.Collections.Concurrent;
using Billing.Core;
using Microsoft.Data.Sqlite;

namespace Billing.Data;

/// <summary>A signed-in user. Every change in the database asks this object for permission.</summary>
public sealed record Session(long UserId, string Username, string DisplayName, Role Role)
{
    private static readonly ConcurrentDictionary<long, long> Versions = new();
    private readonly long version = Versions.GetOrAdd(UserId, 0);

    public void Require(Permission permission)
    {
        if (version != Versions.GetOrAdd(UserId, 0)) throw new LoginException("This login session has ended. Sign in again.");
        if (!Role.Allows(permission)) throw new PermissionException();
    }

    public static void Invalidate(long userId) => Versions.AddOrUpdate(userId, 1, (_, current) => current + 1);
}

public sealed class PermissionException() : BillingException("Your login does not allow this. Ask an administrator.");
public sealed class LoginException(string message) : BillingException(message);

public sealed record UserRecord(long Id, string Username, string DisplayName, Role Role, bool Active, string Email = "", string Mobile = "", bool EmailVerified = false, bool AwaitingVerification = false);

/// <summary>A login that has an email cannot sign in until that email is verified by code.</summary>
public sealed record NewUser(string Username, string DisplayName, Role Role, string Password, string Email = "", string Mobile = "");

/// <param name="messenger">The GST Billing email service, which tells people when their password changes. Without one, nobody is told.</param>
public sealed class Users(Database db, IOtpService? messenger = null)
{
    private const int AttemptsBeforeLock = 5;
    private const string WrongLogin = "The username or password is not correct.";

    // Checked when the username does not exist, so both cases take the same time.
    private static readonly Lazy<string> DummyHash = new(() => Passwords.Hash("no such user"));

    /// <summary>Sets up a new installation. Returns the administrator's recovery code, which cannot be shown again.</summary>
    public string SetUp(Company company, string username, string displayName, string password)
    {
        var details = company.Checked();
        var code = Passwords.NewRecoveryCode();
        db.Create(connection =>
        {
            CompanyStore.Save(connection, details);
            var id = Add(connection, new NewUser(username, displayName, Role.Administrator, password), requireEmail: false);
            connection.Execute("UPDATE users SET recovery_hash = $hash WHERE id = $id", ("$hash", HashCode(code)), ("$id", id));
            db.Audit(connection, null, "setup", username.Trim());
        });
        return code;
    }

    public Session SignIn(string username, string password)
    {
        // A failed attempt must be saved, so the outcome leaves the transaction first and is raised afterwards.
        var (session, problem, verify) = db.Write<(Session?, string, string?)>(connection =>
        {
            var row = connection.Query("SELECT * FROM users WHERE username = $name", x => new
            {
                Session = new Session(x.Number("id"), x.Text("username"), x.Text("display_name"), x.Choice<Role>("role")),
                Hash = x.Text("password_hash"), Active = x.Flag("active"), Failed = x.Number("failed_attempts"), Locked = x.TextOrNull("locked_until"),
                Awaiting = x.Flag("awaiting_verification"), Email = x.Text("email"), EmailVerified = x.TextOrNull("email_verified_at") is not null,
            }, ("$name", username.Trim())).SingleOrDefault();

            var now = db.Clock.GetUtcNow();
            if (row?.Locked is { } locked && DateTimeOffset.Parse(locked, CultureInfo.InvariantCulture) is var until && until > now)
                return (null, Wait((until - now).TotalMinutes), null);

            var correct = Passwords.Verify(password, row?.Hash ?? DummyHash.Value);
            if (row is null) return (null, WrongLogin, null);
            if (!correct)
            {
                var failed = row.Failed + 1;
                var minutes = failed < AttemptsBeforeLock ? 0 : Math.Min(Math.Pow(2, failed - AttemptsBeforeLock), 30);
                connection.Execute("UPDATE users SET failed_attempts = $failed, locked_until = $until WHERE id = $id", ("$failed", failed),
                    ("$until", minutes == 0 ? null : now.AddMinutes(minutes).ToString("O")), ("$id", row.Session.UserId));
                db.Audit(connection, null, "sign-in failed", row.Session.Username);
                return (null, minutes == 0 ? WrongLogin : Wait(minutes), null);
            }
            if (!row.Active) return (null, "This login has been turned off. Ask an administrator.", null);
            connection.Execute("UPDATE users SET failed_attempts = 0, locked_until = NULL WHERE id = $id", ("$id", row.Session.UserId));
            if ((row.Email.Length > 0 && !row.EmailVerified) || (row.Awaiting && row.Email.Length == 0))
            {
                // The password was right, but an email that is present still needs its code. No session until then.
                if (row.Email.Length == 0) return (null, "This login needs an email address. Ask an administrator.", null);
                db.Audit(connection, null, "sign-in awaiting verification", row.Session.Username);
                return (null, "", AccountSecurity.CreateFlow(connection, db, row.Session.UserId, OtpPurpose.Activate));
            }
            db.Audit(connection, row.Session, "sign-in", row.Session.Username);
            return (row.Session, "", null);
        });
        if (verify is not null) throw new PendingVerificationException(verify);
        return session ?? throw new LoginException(problem);
    }

    /// <summary>Sets a new administrator password using the recovery code. Returns the replacement code.</summary>
    public string Recover(string username, string code, string newPassword)
    {
        RequirePassword(newPassword);
        var replacement = Passwords.NewRecoveryCode();
        var recovered = db.Write<long?>(connection =>
        {
            var row = connection.Query("SELECT id, recovery_hash FROM users WHERE username = $name AND active = 1 AND recovery_hash IS NOT NULL",
                x => new { Id = x.Number("id"), Hash = x.Text("recovery_hash") }, ("$name", username.Trim())).SingleOrDefault();
            var correct = Passwords.Verify(Passwords.NormaliseRecoveryCode(code), row?.Hash ?? DummyHash.Value);
            if (row is null || !correct)
            {
                db.Audit(connection, null, "recovery failed", username.Trim());
                return null;
            }
            connection.Execute("UPDATE users SET password_hash = $hash, recovery_hash = $recovery, failed_attempts = 0, locked_until = NULL WHERE id = $id",
                ("$hash", Passwords.Hash(newPassword)), ("$recovery", HashCode(replacement)), ("$id", row.Id));
            AccountSecurity.CloseFlows(connection, db, row.Id);
            db.Audit(connection, null, "password recovered", username.Trim());
            return row.Id;
        });
        if (recovered is not { } id) throw new LoginException("The username or recovery code is not correct.");
        Session.Invalidate(id);
        Told(id);
        return replacement;
    }

    public List<UserRecord> List(Session session)
    {
        session.Require(Permission.Administer);
        using var connection = db.Open();
        return connection.Query("SELECT * FROM users WHERE deleted_at IS NULL ORDER BY username", x => new UserRecord(
            x.Number("id"), x.Text("username"), x.Text("display_name"), x.Choice<Role>("role"), x.Flag("active"), x.Text("email"), x.Text("mobile"),
            x.TextOrNull("email_verified_at") is not null, x.Flag("awaiting_verification")));
    }

    public long Add(Session session, NewUser user)
    {
        session.Require(Permission.Administer);
        return db.Write(connection =>
        {
            var id = Add(connection, user);
            db.Audit(connection, session, "user added", user.Username.Trim(), user.Role.ToString());
            return id;
        });
    }

    public void Change(Session session, long id, Role role, bool active)
    {
        session.Require(Permission.Administer);
        if (id == session.UserId && (role != session.Role || !active))
            throw new BillingException("You cannot change your own access. Ask another administrator.");
        db.Write(connection =>
        {
            if (connection.Execute("UPDATE users SET role = $role, active = $active WHERE id = $id AND deleted_at IS NULL", ("$role", role), ("$active", active), ("$id", id)) == 0)
                throw new BillingException("This login no longer exists.");
            if (connection.Scalar<long>("SELECT count(*) FROM users WHERE role = 'Administrator' AND active = 1") == 0)
                throw new BillingException("At least one administrator must stay active.");
            db.Audit(connection, session, "user changed", id.ToString(), $"{role}, {(active ? "active" : "off")}");
        });
        if (id != session.UserId) Session.Invalidate(id);
    }

    /// <summary>
    /// Deletes a login, admin or user. Its invoices, their history and its payments stay exactly as they are and still show its name:
    /// the row is kept for them, but it can never sign in again, its password, recovery code, email and mobile are erased,
    /// and its username is freed for someone new. You cannot delete your own login or the last administrator.
    /// </summary>
    public void Delete(Session session, long id)
    {
        session.Require(Permission.Administer);
        if (id == session.UserId) throw new BillingException("You cannot delete your own login. Ask another administrator.");
        db.Write(connection =>
        {
            var user = connection.Query("SELECT username, role FROM users WHERE id = $id AND deleted_at IS NULL", x => new { Name = x.Text("username"), Role = x.Text("role") }, ("$id", id)).SingleOrDefault()
                ?? throw new BillingException("This login no longer exists.");
            var invoices = connection.Scalar<long>("SELECT count(*) FROM invoices WHERE created_by = $id", ("$id", id));
            connection.Execute("""
                UPDATE users SET deleted_at = $now, active = 0, username = $freed, password_hash = 'deleted', recovery_hash = NULL,
                  email = '', mobile = '', email_verified_at = NULL, mobile_verified_at = NULL, awaiting_verification = 0, failed_attempts = 0, locked_until = NULL
                WHERE id = $id
                """, ("$now", db.Now), ("$freed", $"deleted-{id}-{user.Name}"), ("$id", id));
            connection.Execute("UPDATE otp_codes SET closed_at = $now WHERE user_id = $id AND closed_at IS NULL", ("$now", db.Now), ("$id", id));
            connection.Execute("UPDATE otp_flows SET expires_at = $now WHERE user_id = $id AND used_at IS NULL AND expires_at > $now", ("$now", db.Now), ("$id", id));
            if (connection.Scalar<long>("SELECT count(*) FROM users WHERE role = 'Administrator' AND active = 1 AND deleted_at IS NULL") == 0)
                throw new BillingException("At least one administrator must stay. Make someone else an admin first.");
            db.Audit(connection, session, "user deleted", user.Name, $"{user.Role}; {invoices} invoice(s) kept");
        });
        Session.Invalidate(id);
    }

    /// <summary>Users change their own password with the current one. Administrators may set another user's.</summary>
    public void SetPassword(Session session, long id, string? currentPassword, string newPassword)
    {
        RequirePassword(newPassword);
        session.Require(Permission.ViewRecords);
        if (id != session.UserId) session.Require(Permission.Administer);
        db.Write(connection =>
        {
            var stored = connection.Scalar<string>("SELECT password_hash FROM users WHERE id = $id", ("$id", id)) ?? throw new BillingException("This user no longer exists.");
            if (id == session.UserId && !Passwords.Verify(currentPassword ?? "", stored)) throw new BillingException("The current password is not correct.");
            connection.Execute("UPDATE users SET password_hash = $hash, failed_attempts = 0, locked_until = NULL WHERE id = $id",
                ("$hash", Passwords.Hash(newPassword)), ("$id", id));
            AccountSecurity.CloseFlows(connection, db, id);
            db.Audit(connection, session, "password changed", id.ToString());
        });
        if (id != session.UserId) Session.Invalidate(id);
        Told(id);
    }

    private void Told(long id)
    {
        if (messenger is not null) new AccountSecurity(db, messenger).NotifyPasswordChanged(id);
    }

    private long Add(SqliteConnection connection, NewUser user, bool requireEmail = true)
    {
        var name = user.Username.Trim();
        if (name.Length is < 3 or > 40) throw new BillingException("A username needs 3 to 40 characters.");
        if (requireEmail && string.IsNullOrWhiteSpace(user.Email)) throw new BillingException("Enter an email address. It must be verified before this login can be used.");
        RequirePassword(user.Password);
        if (connection.Scalar<long>("SELECT count(*) FROM users WHERE username = $name", ("$name", name)) > 0)
            throw new BillingException($"The username {name} is already in use.");
        // Email is needed for OTP verification. A mobile number is optional contact information only.
        var email = user.Email.Trim().Length > 0 ? Contacts.Email(user.Email) : "";
        var mobile = user.Mobile.Trim().Length > 0 ? Contacts.Mobile(user.Mobile) : "";
        if (mobile.Length > 0 && email.Length == 0) throw new BillingException("Enter an email address. Mobile numbers are contact information and cannot verify a login.");
        var awaiting = email.Length > 0;
        return connection.Insert("INSERT INTO users (username, display_name, role, password_hash, created_at, email, mobile, awaiting_verification) VALUES ($name, $display, $role, $hash, $now, $email, $mobile, $awaiting)",
            ("$name", name), ("$display", user.DisplayName.Trim() is { Length: > 0 } display ? display : name), ("$role", user.Role),
            ("$hash", Passwords.Hash(user.Password)), ("$now", db.Now), ("$email", email), ("$mobile", mobile), ("$awaiting", awaiting));
    }

    private static void RequirePassword(string password)
    {
        if (Passwords.Check(password) is { } problem) throw new BillingException(problem);
    }

    private static string HashCode(string code) => Passwords.Hash(Passwords.NormaliseRecoveryCode(code));
    private static string Wait(double minutes) => $"Too many wrong attempts. Try again in {Math.Ceiling(minutes):0} {(minutes <= 1 ? "minute" : "minutes")}.";
}
