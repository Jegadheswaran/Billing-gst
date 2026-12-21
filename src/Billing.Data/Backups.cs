using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Billing.Core;
using Microsoft.Data.Sqlite;

namespace Billing.Data;

public enum BackupKind { Manual, Daily, BeforeRestore, BeforeUpgrade }

public sealed record BackupInfo(string Product, string DatabaseId, int SchemaVersion, DateTimeOffset CreatedAt, BackupKind Kind, string Sha256, long Size);
public sealed record BackupFile(string Path, BackupInfo Info);

public sealed class Backups(Database db)
{
    public const string Extension = ".skbackup";
    private const int DailyCopiesKept = 30;
    private const long MaximumSize = 4L * 1024 * 1024 * 1024;

    public BackupFile Create(Session session)
    {
        session.Require(Permission.Administer);
        return Create(BackupKind.Manual);
    }

    /// <summary>Makes today's automatic backup and keeps the newest 30 days.</summary>
    /// <param name="refresh">Replaces an earlier copy from today, so that it holds the whole day. Otherwise an existing copy is enough.</param>
    public BackupFile? CreateDaily(bool refresh = false)
    {
        var daily = List().Where(x => x.Info.Kind == BackupKind.Daily && x.Info.DatabaseId == db.InstalledDatabaseId).ToList();
        var today = daily.Where(x => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(x.Info.CreatedAt, db.Clock.LocalTimeZone).DateTime) == db.Today).ToList();
        if (today.Count > 0 && !refresh) return null;
        var created = Create(BackupKind.Daily);
        foreach (var old in today.Concat(daily.Except(today).Skip(DailyCopiesKept - 1))) File.Delete(old.Path);
        return created;
    }

    /// <summary>Upgrades a database of an earlier format, after making a backup of it as it was.</summary>
    /// <returns>The backup, or null when nothing needed upgrading.</returns>
    public BackupFile? UpgradeIfNeeded()
    {
        if (!db.NeedsUpgrade) return null;
        var before = Create(BackupKind.BeforeUpgrade);
        using var connection = db.Open();
        db.Upgrade(connection, "after the backup " + Path.GetFileName(before.Path));
        return before;
    }

    /// <summary>Backups in the application's own folder, newest first. Files that are not its backups are ignored.</summary>
    public List<BackupFile> List()
    {
        if (!Directory.Exists(db.Paths.Backups)) return [];
        var files = new List<BackupFile>();
        foreach (var file in Directory.EnumerateFiles(db.Paths.Backups, "*" + Extension))
            try { files.Add(new BackupFile(file, ReadInfo(file))); }
            catch (BillingException) { }
        return [.. files.OrderByDescending(x => x.Info.CreatedAt)];
    }

    private BackupFile Create(BackupKind kind)
    {
        Directory.CreateDirectory(db.Paths.Backups);
        var now = db.Clock.GetLocalNow();
        var name = Enumerable.Range(0, 1000).Select(n => Path.Combine(db.Paths.Backups, $"backup-{now:yyyy-MM-dd-HHmmss}-{kind.ToString().ToLowerInvariant()}{(n == 0 ? "" : $"-{n}")}{Extension}"))
            .First(x => !File.Exists(x));
        var copy = name + ".db.tmp";
        var archive = name + ".tmp";
        try
        {
            string id;
            int version;
            using (var source = db.Open())
            using (var target = Database.Open(copy, SqliteOpenMode.ReadWriteCreate))
            {
                source.BackupDatabase(target);
                id = CheckContents(target);
                version = (int)target.Scalar<long>("PRAGMA user_version");
            }
            var info = new BackupInfo(Database.ProductId, id, version, now, kind, HashOf(copy), new FileInfo(copy).Length);
            using (var stream = new FileStream(archive, FileMode.CreateNew))
            {
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
                {
                    zip.CreateEntryFromFile(copy, "database.db");
                    using var writer = zip.CreateEntry("backup.json").Open();
                    JsonSerializer.Serialize(writer, info);
                }
                stream.Flush(flushToDisk: true);
            }
            File.Move(archive, name);
            return new BackupFile(name, info);
        }
        finally
        {
            File.Delete(copy);
            File.Delete(archive);
        }
    }

    /// <summary>Replaces the database with a backup, after checking it completely and taking a safety backup.</summary>
    /// <param name="session">Required whenever a database exists. Without one there is nobody to sign in as.</param>
    /// <returns>The safety backup, or null when there was no database to protect.</returns>
    public BackupFile? Restore(string file, Session? session)
    {
        var state = db.Inspect();
        if (state == DatabaseState.Ready) (session ?? throw new PermissionException()).Require(Permission.Administer);

        var info = ReadInfo(file);
        if (db.InstalledDatabaseId is { } installed && installed != info.DatabaseId)
            throw new BillingException("This backup belongs to a different installation of GST Billing.");

        Directory.CreateDirectory(Path.GetDirectoryName(db.Paths.Database)!);
        var staged = db.Paths.Database + ".restore";
        File.Delete(staged);
        try
        {
            Extract(file, info, staged);
            Database.RequireOwnership(staged);
            using (var connection = Database.Open(staged, SqliteOpenMode.ReadWrite))
            {
                if (CheckContents(connection) != info.DatabaseId) throw Damaged();
                db.Audit(connection, null, "backup restored", Path.GetFileName(file), $"made {info.CreatedAt:yyyy-MM-dd HH:mm}, by {session?.Username ?? "recovery"}");
                db.Upgrade(connection, "on restoring " + Path.GetFileName(file)); // a backup of an earlier format; the backup file itself is not changed
            }
            if (state != DatabaseState.Ready)
            {
                db.PutInPlace(staged);
                db.RecordInstallation(info.DatabaseId);
                return null;
            }
            var safety = Create(BackupKind.BeforeRestore);
            File.Replace(staged, db.Paths.Database, null);
            return safety;
        }
        finally
        {
            File.Delete(staged);
        }
    }

    /// <summary>Reads a backup's description without unpacking the database.</summary>
    public static BackupInfo ReadInfo(string file)
    {
        ProtectedPaths.Refuse(file);
        try
        {
            using var zip = ZipFile.OpenRead(file);
            var entry = zip.GetEntry("backup.json");
            if (entry is null || entry.Length > 10_000 || zip.GetEntry("database.db") is null) throw NotOurs();
            using var stream = entry.Open();
            var info = JsonSerializer.Deserialize<BackupInfo>(stream);
            if (info is null || !Database.IsProduct(info.Product)) throw NotOurs();
            if (info.SchemaVersion > Database.SchemaVersion)
                throw new BillingException("This backup was made by a newer version of GST Billing. Install the newer version to restore it.");
            return info;
        }
        catch (Exception e) when (e is InvalidDataException or JsonException)
        {
            throw NotOurs();
        }
    }

    private static void Extract(string file, BackupInfo info, string target)
    {
        try
        {
            using (var zip = ZipFile.OpenRead(file))
            {
                var entry = zip.GetEntry("database.db")!;
                if (entry.Length != info.Size || entry.Length > MaximumSize) throw Damaged();
                entry.ExtractToFile(target);
            }
        }
        catch (InvalidDataException)
        {
            throw Damaged();
        }
        if (HashOf(target) != info.Sha256) throw Damaged();
    }

    private static string CheckContents(SqliteConnection connection)
    {
        if (connection.Scalar<string>("PRAGMA integrity_check") != "ok" || connection.Query("PRAGMA foreign_key_check", _ => 0).Count > 0) throw Damaged();
        return connection.Query("SELECT product, database_id FROM schema_info", r => (Product: r.Text("product"), Id: r.Text("database_id")))
            .Where(x => Database.IsProduct(x.Product)).Select(x => x.Id).FirstOrDefault() ?? throw NotOurs();
    }

    private static string HashOf(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static BillingException NotOurs() => new("This file is not a GST Billing backup.");
    private static BillingException Damaged() => new("This backup is damaged and cannot be restored. Your current data has not been changed.");
}
