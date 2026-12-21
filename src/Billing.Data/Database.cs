using System.Buffers.Binary;
using System.Text.Json;
using Billing.Core;
using Microsoft.Data.Sqlite;

namespace Billing.Data;

public enum DatabaseState { NotInstalled, Ready, Missing }

/// <summary>The file belongs to another program, or is damaged. It is never repaired or changed.</summary>
public sealed class ForeignDatabaseException(string message) : BillingException(message);

public sealed class Database(AppPaths paths, TimeProvider? clock = null)
{
    public const string ProductId = "gst-billing";
    /// <summary>Marks the database file as this program's. Never changes, so every installation keeps opening.</summary>
    public const int ApplicationId = 0x534B4249;

    /// <summary>
    /// SHA-256 of the identifiers this program used under earlier names. Installations and backups made then still open;
    /// the identifier itself is not kept in the source.
    /// </summary>
    private static readonly string[] EarlierProductIds = ["78BC84BCE25A65419DCCAB8EB54BAB8C4D08874D292161A3EC484ADCA04C7A39"];

    public static bool IsProduct(string? id) => id == ProductId
        || id is not null && EarlierProductIds.Contains(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(id))));
    /// <summary>1: the first format. 2: the newest issued invoice can be deleted (Schema/v2.sql). 3: email verification, contact fields and account recovery (Schema/v3.sql). 4: deleted logins (Schema/v4.sql).</summary>
    public const int SchemaVersion = 5;

    public AppPaths Paths { get; } = paths;
    public TimeProvider Clock { get; } = clock ?? TimeProvider.System;
    public DateOnly Today => DateOnly.FromDateTime(Clock.GetLocalNow().DateTime);
    internal string Now => Clock.GetUtcNow().ToString("yyyy-MM-ddTHH:mm:ssZ");

    private sealed record InstallationRecord(string Product, string DatabaseId);

    public string? InstalledDatabaseId =>
        File.Exists(Paths.Installation) && JsonSerializer.Deserialize<InstallationRecord>(File.ReadAllText(Paths.Installation)) is { } x && IsProduct(x.Product)
            ? x.DatabaseId : null;

    /// <summary>For an installation made under an earlier name: records the current identifier. Nothing else changes.</summary>
    public void AdoptCurrentName()
    {
        if (File.Exists(Paths.Installation) && JsonSerializer.Deserialize<InstallationRecord>(File.ReadAllText(Paths.Installation)) is { } x && x.Product != ProductId && IsProduct(x.Product))
            File.WriteAllText(Paths.Installation, JsonSerializer.Serialize(x with { Product = ProductId }));
        if (Inspect() != DatabaseState.Ready) return;
        Write(connection =>
        {
            foreach (var old in connection.Query("SELECT product FROM schema_info", r => r.Text("product")))
                if (old != ProductId && IsProduct(old))
                    connection.Execute("UPDATE schema_info SET product = $current WHERE product = $old", ("$current", ProductId), ("$old", old));
        });
    }

    /// <summary>Looks at the installation without changing anything.</summary>
    public DatabaseState Inspect()
    {
        if (!File.Exists(Paths.Database)) return InstalledDatabaseId is null ? DatabaseState.NotInstalled : DatabaseState.Missing;
        RequireOwnership(Paths.Database);
        return DatabaseState.Ready;
    }

    /// <summary>Reads the ownership mark from the raw file, so a foreign database is never opened.</summary>
    public static void RequireOwnership(string file)
    {
        var header = new byte[100];
        using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            if (stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) < header.Length || !header.AsSpan(0, 16).SequenceEqual("SQLite format 3\0"u8))
                throw new ForeignDatabaseException($"{file} is not a GST Billing database. It has not been changed.");
        if (BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(68)) != ApplicationId)
            throw new ForeignDatabaseException($"{file} belongs to another program. It has not been opened or changed.");
        var version = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(60));
        if (version > SchemaVersion)
            throw new ForeignDatabaseException("This database was made by a newer version of GST Billing. Install the newer version to open it.");
        if (version < 1)
            throw new ForeignDatabaseException($"This database uses format {version}, which this version cannot open.");
    }

    /// <summary>True when the database is in an earlier format, which <see cref="Backups.UpgradeIfNeeded"/> brings up to date after a backup.</summary>
    public bool NeedsUpgrade
    {
        get
        {
            if (Inspect() != DatabaseState.Ready) return false;
            using var connection = Open();
            return connection.Scalar<long>("PRAGMA user_version") < SchemaVersion;
        }
    }

    /// <summary>Brings a database of an earlier format up to date, in one transaction: on any failure it stays as it was.</summary>
    internal void Upgrade(SqliteConnection connection, string by)
    {
        var from = connection.Scalar<long>("PRAGMA user_version");
        if (from >= SchemaVersion) return;
        using var transaction = connection.BeginTransaction(deferred: false);
        for (var version = from + 1; version <= SchemaVersion; version++) connection.Execute(Script(version));
        connection.Execute($"PRAGMA user_version = {SchemaVersion}");
        Audit(connection, null, "database upgraded", $"format {from} to {SchemaVersion}", by);
        transaction.Commit();
    }

    private static string Script(long version)
    {
        using var reader = new StreamReader(typeof(Database).Assembly.GetManifestResourceStream($"v{version}.sql")!);
        return reader.ReadToEnd();
    }

    public SqliteConnection Open() => Open(Paths.Database, SqliteOpenMode.ReadWrite);

    internal static SqliteConnection Open(string file, SqliteOpenMode mode)
    {
        ProtectedPaths.Refuse(file);
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Mode = mode, Pooling = false, ForeignKeys = true }.ToString());
        try
        {
            connection.Open();
            connection.Execute("PRAGMA busy_timeout = 5000; PRAGMA synchronous = EXTRA; PRAGMA trusted_schema = OFF;");
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>Creates a new, empty database. Fails if any database or earlier installation is present.</summary>
    internal void Create(Action<SqliteConnection> fill)
    {
        if (Inspect() != DatabaseState.NotInstalled) throw new BillingException("GST Billing is already set up in this folder.");
        Directory.CreateDirectory(Path.GetDirectoryName(Paths.Database)!);
        var temporary = Paths.Database + ".new";
        File.Delete(temporary);
        var id = Guid.NewGuid().ToString();
        try
        {
            using (var connection = Open(temporary, SqliteOpenMode.ReadWriteCreate))
            {
                connection.Execute($"PRAGMA application_id = {ApplicationId}; PRAGMA user_version = {SchemaVersion}; PRAGMA journal_mode = DELETE;");
                using var transaction = connection.BeginTransaction();
                for (var version = 1; version <= SchemaVersion; version++) connection.Execute(Script(version));
                connection.Execute("INSERT INTO schema_info VALUES (1, $product, $id, $now)", ("$product", ProductId), ("$id", id), ("$now", Now));
                fill(connection);
                transaction.Commit();
            }
            PutInPlace(temporary);
            RecordInstallation(id);
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }

    /// <summary>Moves a finished file to where no database exists. A journal left by a lost database is set aside, because SQLite would apply it to the new one.</summary>
    internal void PutInPlace(string file)
    {
        var journal = Paths.Database + "-journal";
        if (File.Exists(journal)) File.Move(journal, $"{journal}.{Guid.NewGuid():N}.old");
        File.Move(file, Paths.Database);
    }

    internal void RecordInstallation(string databaseId)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Paths.Installation)!);
        File.WriteAllText(Paths.Installation, JsonSerializer.Serialize(new InstallationRecord(ProductId, databaseId)));
    }

    /// <summary>Runs the work as one transaction. Any exception leaves the database as it was.</summary>
    internal T Write<T>(Func<SqliteConnection, T> work)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var result = work(connection);
        transaction.Commit();
        return result;
    }

    internal void Write(Action<SqliteConnection> work) => Write(connection => { work(connection); return 0; });

    internal void Audit(SqliteConnection connection, Session? session, string action, string subject, string detail = "") =>
        connection.Execute("INSERT INTO audit_log (at, user_id, action, subject, detail) VALUES ($at, $user, $action, $subject, $detail)",
            ("$at", Now), ("$user", session?.UserId), ("$action", action), ("$subject", subject), ("$detail", detail));
}

internal static class SqliteExtensions
{
    private static SqliteCommand Command(SqliteConnection connection, string sql, (string Name, object? Value)[] values)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in values)
            command.Parameters.AddWithValue(name, value switch
            {
                null => DBNull.Value,
                DateOnly date => date.ToString("yyyy-MM-dd"),
                Enum choice => choice.ToString(),
                bool flag => flag ? 1L : 0L,
                _ => value,
            });
        return command;
    }

    public static int Execute(this SqliteConnection connection, string sql, params (string, object?)[] values)
    {
        using var command = Command(connection, sql, values);
        return command.ExecuteNonQuery();
    }

    public static long Insert(this SqliteConnection connection, string sql, params (string, object?)[] values) =>
        connection.Scalar<long>(sql + " RETURNING id", values);

    public static T? Scalar<T>(this SqliteConnection connection, string sql, params (string, object?)[] values)
    {
        using var command = Command(connection, sql, values);
        return command.ExecuteScalar() is { } value and not DBNull ? (T)value : default;
    }

    public static List<T> Query<T>(this SqliteConnection connection, string sql, Func<SqliteDataReader, T> map, params (string, object?)[] values)
    {
        using var command = Command(connection, sql, values);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read()) rows.Add(map(reader));
        return rows;
    }

    private static bool Empty(SqliteDataReader row, string column) => row.IsDBNull(row.GetOrdinal(column));
    public static string Text(this SqliteDataReader row, string column) => row.GetString(row.GetOrdinal(column));
    public static string? TextOrNull(this SqliteDataReader row, string column) => Empty(row, column) ? null : row.Text(column);
    public static long Number(this SqliteDataReader row, string column) => row.GetInt64(row.GetOrdinal(column));
    public static long? NumberOrNull(this SqliteDataReader row, string column) => Empty(row, column) ? null : row.Number(column);
    public static bool Flag(this SqliteDataReader row, string column) => row.Number(column) != 0;
    public static decimal Hundredths(this SqliteDataReader row, string column) => row.Number(column) / 100m;
    public static decimal? Thousandths(this SqliteDataReader row, string column) => Empty(row, column) ? null : row.Number(column) / 1000m;
    public static DateOnly Date(this SqliteDataReader row, string column) => DateOnly.ParseExact(row.Text(column), "yyyy-MM-dd");
    public static DateOnly? DateOrNull(this SqliteDataReader row, string column) => Empty(row, column) ? null : row.Date(column);
    public static T Choice<T>(this SqliteDataReader row, string column) where T : struct, Enum => Enum.Parse<T>(row.Text(column));

    public static string LikePattern(string search) =>
        "%" + search.Trim().Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_") + "%";
}
