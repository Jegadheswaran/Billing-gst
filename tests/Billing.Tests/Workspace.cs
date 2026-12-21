using Billing.Core;
using Billing.Data;

namespace Billing.Tests;

public sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();
    public override TimeZoneInfo LocalTimeZone { get; } = TimeZoneInfo.CreateCustomTimeZone("India", TimeSpan.FromMinutes(330), "India", "India");
}

/// <summary>A throwaway installation inside tests\.work, removed afterwards.</summary>
public sealed class Workspace : IDisposable
{
    public const string Password = "steel sheet 42";
    public static readonly string ProjectRoot = FindRoot();

    public string Root { get; } = Path.Combine(ProjectRoot, "tests", ".work", Guid.NewGuid().ToString("N"));

    /// <summary>Half past midnight in India, which is still the previous day in UTC.</summary>
    public FixedClock Clock { get; } = new(new DateTimeOffset(2026, 12, 1, 0, 30, 0, TimeSpan.FromMinutes(330)));

    public Database Db { get; }
    public Users Users { get; }
    public Invoices Invoices { get; }
    public Backups Backups { get; }
    public string RecoveryCode { get; } = "";
    public Session Admin { get; } = null!;
    public Customer Customer { get; } = null!;

    /// <summary>One finished setup, copied for each test, because hashing passwords is slow on purpose.</summary>
    private static readonly Lazy<(byte[] Database, byte[] Installation, string Code)> Prepared = new(() =>
    {
        using var first = new Workspace(fresh: true);
        return (File.ReadAllBytes(first.Db.Paths.Database), File.ReadAllBytes(first.Db.Paths.Installation), first.RecoveryCode);
    });

    /// <param name="fresh">Runs the real setup, giving this installation its own identity.</param>
    public Workspace(bool setUp = true, bool fresh = false)
    {
        Directory.CreateDirectory(Root);
        Db = new Database(new AppPaths(Root), Clock);
        (Users, Invoices, Backups) = (new Users(Db), new Invoices(Db), new Backups(Db));
        if (!setUp) return;
        if (fresh)
            RecoveryCode = Users.SetUp(new Company("Example Traders", StateCode: "33", Gstin: "33ABCDE1234F1Z7"), "owner", "Owner", Password);
        else
        {
            foreach (var (file, bytes) in new[] { (Db.Paths.Database, Prepared.Value.Database), (Db.Paths.Installation, Prepared.Value.Installation) })
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllBytes(file, bytes);
            }
            RecoveryCode = Prepared.Value.Code;
        }
        Admin = new Session(1, "owner", "Owner", Role.Administrator);
        Customer = fresh ? new Customers(Db).Save(Admin, new Customer("Test Engineering")) : new Customers(Db).Search(Admin)[0];
    }

    public InvoiceInput Input(decimal rate = 1000, DateOnly? date = null) =>
        new(Customer.Id, date ?? Db.Today, WorkType.JobWork, [new InvoiceLine("CNC laser cutting", "piece", 1, rate, 18, HsnSac: "998873")], Guid.NewGuid().ToString());

    public Session SignInAs(Role role)
    {
        Users.Add(Admin, new NewUser("user-" + role, "", role, Password));
        return Users.SignIn("user-" + role, Password);
    }

    public void Dispose() => Directory.Delete(Root, recursive: true);

    private static string FindRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder!.FullName, AppPaths.MarkerFile))) folder = folder.Parent;
        return folder.FullName;
    }
}
