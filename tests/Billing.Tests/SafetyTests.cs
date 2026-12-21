using System.Diagnostics;
using Billing.Core;
using Billing.Data;
using Microsoft.Data.Sqlite;

namespace Billing.Tests;

public class LoginTests : IDisposable
{
    private readonly Workspace w = new();
    public void Dispose() => w.Dispose();

    private string Refusal(string username, string password) => Assert.Throws<LoginException>(() => w.Users.SignIn(username, password)).Message;

    [Fact]
    public void Sign_in_and_lockout()
    {
        Assert.Equal("Owner", w.Users.SignIn(" OWNER ", Workspace.Password).DisplayName);
        Assert.Equal(Refusal("nobody", "x"), Refusal("owner", "x"));
        for (var i = 0; i < 3; i++) Refusal("owner", "wrong");
        Assert.Contains("1 minute.", Refusal("owner", "wrong"));
        Assert.Contains("Too many", Refusal("owner", Workspace.Password));
        w.Clock.Now = w.Clock.Now.AddMinutes(1.1);
        Assert.Contains("2 minutes", Refusal("owner", "wrong"));
        w.Clock.Now = w.Clock.Now.AddMinutes(2.1);
        w.Users.SignIn("owner", Workspace.Password);
    }

    [Fact]
    public void Recovery_code_works_once()
    {
        Assert.Throws<LoginException>(() => w.Users.Recover("owner", "AAAA-AAAA-AAAA-AAAA-AAAA", "new password"));
        var next = w.Users.Recover("owner", w.RecoveryCode.ToLowerInvariant().Replace("-", " "), "new password");
        Assert.NotEqual(w.RecoveryCode, next);
        w.Users.SignIn("owner", "new password");
        Refusal("owner", Workspace.Password);
        Assert.Throws<LoginException>(() => w.Users.Recover("owner", w.RecoveryCode, "another one"));
    }

    [Fact]
    public void The_last_administrator_cannot_be_removed()
    {
        Assert.Throws<BillingException>(() => w.Users.Change(w.Admin, w.Admin.UserId, Role.Billing, true));
        Assert.Throws<BillingException>(() => w.Users.Change(w.Admin, w.Admin.UserId, Role.Administrator, false));
        var biller = w.SignInAs(Role.Billing);
        w.Users.Change(w.Admin, biller.UserId, Role.Billing, false);
        Assert.Contains("turned off", Refusal(biller.Username, Workspace.Password));
    }

    [Fact]
    public void Changing_a_password()
    {
        Assert.Throws<BillingException>(() => w.Users.SetPassword(w.Admin, w.Admin.UserId, "wrong", "new password"));
        Assert.Throws<BillingException>(() => w.Users.SetPassword(w.Admin, w.Admin.UserId, Workspace.Password, "short"));
        w.Users.SetPassword(w.Admin, w.Admin.UserId, Workspace.Password, "new password");
        w.Users.SignIn("owner", "new password");
        var biller = w.SignInAs(Role.Billing);
        Assert.Throws<PermissionException>(() => w.Users.SetPassword(biller, w.Admin.UserId, null, "new password"));
        w.Users.SetPassword(w.Admin, biller.UserId, null, "given password");
        w.Users.SignIn(biller.Username, "given password");
    }
}

public class IsolationTests : IDisposable
{
    private readonly Workspace w = new(setUp: false);
    public void Dispose() => w.Dispose();

    private static string Known(Environment.SpecialFolder folder, string rest) => Path.Combine(Environment.GetFolderPath(folder), rest);

    [Fact]
    public void Locations_of_the_old_software_are_refused()
    {
        string[] old =
        [
            @"F:\new billinhg\re fine", @"F:\new billinhg\re fine\billing\data", @"f:\RE FINE\billing", @"F:\billing", @"F:\mm bill\x", @"F:\ledgerlane backup",
            @"F:\new billinhg\NewBillingApp\..\re fine\billing", Known(Environment.SpecialFolder.ApplicationData, @"ledgerlane-billing\data"),
            Known(Environment.SpecialFolder.MyDocuments, "BILLS"), Known(Environment.SpecialFolder.MyDocuments, "LedgerLane Backups"),
            @"C:\Users\someone-else\Documents\BILLS", @"C:\Users\someone-else\OneDrive\documents\bills\2026",
        ];
        Assert.All(old, path => Assert.Throws<BillingException>(() => new AppPaths(path)));
        Assert.False(ProtectedPaths.Contains(@"F:\billing-new") || ProtectedPaths.Contains(Workspace.ProjectRoot));
    }

    [Fact]
    public void A_folder_link_cannot_lead_to_the_old_software()
    {
        // The link points to a made-up folder with a protected name, so nothing real is involved.
        var target = Directory.CreateDirectory(Path.Combine(w.Root, "ledgerlane-fake"));
        var link = Path.Combine(w.Root, "innocent");
        using (var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target.FullName}\"") { CreateNoWindow = true, RedirectStandardOutput = true })!)
            process.WaitForExit();
        Assert.True(Directory.Exists(link));
        Assert.Throws<BillingException>(() => new AppPaths(Path.Combine(link, "data")));
        Directory.Delete(link);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_foreign_database_is_refused_and_left_untouched(bool sqlite)
    {
        var file = w.Db.Paths.Database;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        if (sqlite)
        {
            using var connection = new SqliteConnection($"Data Source={file};Pooling=False");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE invoices (id INTEGER); INSERT INTO invoices VALUES (1);";
            command.ExecuteNonQuery();
        }
        else File.WriteAllText(file, "{\"users\":[]}");

        var before = File.ReadAllBytes(file);
        Assert.Throws<ForeignDatabaseException>(() => w.Db.Inspect());
        Assert.Throws<ForeignDatabaseException>(() => w.Users.SetUp(new Company("X"), "owner", "", Workspace.Password));
        Assert.Equal(before, File.ReadAllBytes(file));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(file)!));
    }

    [Fact]
    public void Setup_runs_once_and_a_failed_setup_leaves_nothing()
    {
        void SetUp(string password) => w.Users.SetUp(new Company("Example Traders"), "owner", "", password);
        Assert.Equal(DatabaseState.NotInstalled, w.Db.Inspect());
        Assert.Throws<BillingException>(() => SetUp("short"));
        Assert.Equal(DatabaseState.NotInstalled, w.Db.Inspect());
        SetUp(Workspace.Password);
        Assert.Equal(DatabaseState.Ready, w.Db.Inspect());
        Assert.Throws<BillingException>(() => SetUp(Workspace.Password));
        File.Move(w.Db.Paths.Database, w.Db.Paths.Database + ".away");
        Assert.Equal(DatabaseState.Missing, w.Db.Inspect());
        Assert.Throws<BillingException>(() => SetUp(Workspace.Password));
    }

    [Fact]
    public void All_data_stays_in_the_marked_folder()
    {
        Assert.All([w.Db.Paths.Database, w.Db.Paths.Installation, w.Db.Paths.Backups, w.Db.Paths.Invoices, w.Db.Paths.Logs], x => Assert.StartsWith(w.Root + "\\", x));
        var program = Directory.CreateDirectory(Path.Combine(w.Root, "a", "b", "c")).FullName;
        Assert.Equal(program, AppPaths.ForProgram(program).Root);
        File.WriteAllText(Path.Combine(w.Root, AppPaths.MarkerFile), "");
        Assert.Equal(w.Root, AppPaths.ForProgram(program).Root);
    }
}

public class BackupTests : IDisposable
{
    private readonly Workspace w = new();
    public void Dispose() => w.Dispose();

    private int InvoiceCount => w.Invoices.Search(w.Admin, new InvoiceFilter()).Count;

    [Fact]
    public void Backup_and_restore()
    {
        w.Invoices.Issue(w.Admin, w.Input());
        var backup = w.Backups.Create(w.Admin);
        w.Invoices.Issue(w.Admin, w.Input());
        var safety = w.Backups.Restore(backup.Path, w.Admin);
        Assert.Equal(1, InvoiceCount);
        w.Backups.Restore(safety!.Path, w.Admin);
        Assert.Equal(2, InvoiceCount);
        Assert.Throws<PermissionException>(() => w.Backups.Restore(backup.Path, null));
        Assert.Throws<PermissionException>(() => w.Backups.Restore(backup.Path, w.SignInAs(Role.Billing)));
        Assert.DoesNotContain(Directory.GetFiles(w.Root, "*", SearchOption.AllDirectories), x => x.EndsWith(".tmp") || x.EndsWith(".restore") || x.EndsWith("-journal"));
    }

    [Fact]
    public void A_lost_database_can_be_restored_even_with_a_stale_journal()
    {
        w.Invoices.Issue(w.Admin, w.Input());
        var backup = w.Backups.Create(w.Admin);
        File.Delete(w.Db.Paths.Database);
        File.WriteAllBytes(w.Db.Paths.Database + "-journal", new byte[4096]);
        Assert.Null(w.Backups.Restore(backup.Path, null));
        Assert.False(File.Exists(w.Db.Paths.Database + "-journal"));
        Assert.Equal(1, InvoiceCount);
    }

    [Fact]
    public void A_damaged_backup_changes_nothing()
    {
        w.Invoices.Issue(w.Admin, w.Input());
        var backup = w.Backups.Create(w.Admin);
        var before = File.ReadAllBytes(w.Db.Paths.Database);
        var bytes = File.ReadAllBytes(backup.Path);
        var file = Path.Combine(w.Root, "damaged.skbackup");
        var refused = 0;
        for (var position = 0; position < bytes.Length; position += bytes.Length / 25)
        {
            var damaged = (byte[])bytes.Clone();
            for (var i = position; i < Math.Min(position + 16, damaged.Length); i++) damaged[i] ^= 0xFF;
            File.WriteAllBytes(file, damaged);
            try
            {
                w.Backups.Restore(file, w.Admin); // allowed only when the damage missed everything that matters
                Assert.Equal(1, InvoiceCount);
                File.WriteAllBytes(w.Db.Paths.Database, before);
            }
            catch (BillingException)
            {
                refused++;
                Assert.Equal(before, File.ReadAllBytes(w.Db.Paths.Database));
            }
        }
        Assert.True(refused >= 23, $"only {refused} refused");
    }

    [Fact]
    public void Foreign_backups_are_refused()
    {
        var text = Path.Combine(w.Root, "other.zip");
        File.WriteAllText(text, "not a zip");
        Assert.Throws<BillingException>(() => w.Backups.Restore(text, w.Admin));
        using var other = new Workspace(fresh: true);
        var theirs = other.Backups.Create(other.Admin).Path;
        Assert.Contains("different installation", Assert.Throws<BillingException>(() => w.Backups.Restore(theirs, w.Admin)).Message);
    }

    [Fact]
    public void Daily_backup_runs_once_a_day_and_removes_only_old_daily_copies()
    {
        var manual = w.Backups.Create(w.Admin);
        var stranger = Path.Combine(w.Db.Paths.Backups, "my notes.skbackup");
        File.WriteAllText(stranger, "keep me");
        Assert.NotNull(w.Backups.CreateDaily());
        Assert.Null(w.Backups.CreateDaily());
        w.Invoices.Issue(w.Admin, w.Input());
        w.Clock.Now = w.Clock.Now.AddHours(8);
        var evening = w.Backups.CreateDaily(refresh: true);
        Assert.Equal(evening!.Path, Assert.Single(w.Backups.List(), x => x.Info.Kind == BackupKind.Daily).Path);
        for (var day = 0; day < 33; day++)
        {
            w.Clock.Now = w.Clock.Now.AddDays(1);
            Assert.NotNull(w.Backups.CreateDaily());
        }
        Assert.Equal(30, w.Backups.List().Count(x => x.Info.Kind == BackupKind.Daily));
        Assert.True(File.Exists(manual.Path) && File.Exists(stranger));
    }

    [Fact]
    public void Killing_the_program_while_saving_loses_no_confirmed_invoice()
    {
        var probe = Path.Combine(AppContext.BaseDirectory.Replace("Billing.Tests", "Billing.CrashProbe").Replace("net10.0-windows", "net10.0"), "Billing.CrashProbe.exe");
        var confirmed = new HashSet<string>();
        for (var round = 0; round < 6; round++)
        {
            using var process = Process.Start(new ProcessStartInfo(probe, $"\"{w.Root}\"") { RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true })!;
            var first = process.StandardOutput.ReadLine();
            Assert.True(first is not null, first is null ? process.StandardError.ReadToEnd() : "");
            confirmed.Add(first!);
            Thread.Sleep(350 + round * 37);
            process.Kill();
            // The last line can be cut short by the kill, so only complete lines count.
            confirmed.UnionWith(process.StandardOutput.ReadToEnd().Split("\r\n")[..^1]);
            process.WaitForExit();

            var saved = w.Invoices.Search(w.Admin, new InvoiceFilter(Limit: 100_000)).Select(x => x.Number!).ToHashSet();
            Assert.Subset(saved, confirmed);
            Assert.True(saved.Count - confirmed.Count <= round + 1, $"{saved.Count} saved, {confirmed.Count} confirmed");
            w.Backups.Create(w.Admin); // includes a full integrity check
        }
        Assert.True(confirmed.Count > 20, $"only {confirmed.Count} invoices were saved");
    }
}
