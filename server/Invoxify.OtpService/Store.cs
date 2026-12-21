using Microsoft.Data.Sqlite;

namespace Invoxify.OtpService;

/// <summary>
/// The service's own small SQLite database: installations, code challenges and request counters. It holds no business data.
/// Codes and installation secrets are stored only as keyed hashes; an email address is kept only while its challenge can
/// still be resent, then erased. One process owns the file, and writes are serialised.
/// </summary>
public sealed class Store
{
    private const string Schema = """
        CREATE TABLE IF NOT EXISTS installations (
          id TEXT PRIMARY KEY, secret_hash TEXT NOT NULL, created_at INTEGER NOT NULL, last_seen_at INTEGER, disabled_at INTEGER
        ) STRICT;
        CREATE TABLE IF NOT EXISTS challenges (
          id TEXT PRIMARY KEY, installation_id TEXT NOT NULL REFERENCES installations(id), purpose TEXT NOT NULL,
          email TEXT, email_key TEXT NOT NULL, binding TEXT NOT NULL, code_hash TEXT,
          created_at INTEGER NOT NULL, sent_at INTEGER NOT NULL, expires_at INTEGER NOT NULL,
          attempts INTEGER NOT NULL DEFAULT 0, sends INTEGER NOT NULL DEFAULT 1, state TEXT NOT NULL, verified_at INTEGER
        ) STRICT;
        CREATE INDEX IF NOT EXISTS challenges_by_sender ON challenges (installation_id, email_key, purpose, sent_at);
        CREATE INDEX IF NOT EXISTS challenges_by_age ON challenges (created_at);
        CREATE TABLE IF NOT EXISTS events (kind TEXT NOT NULL, key TEXT NOT NULL, at INTEGER NOT NULL) STRICT;
        CREATE INDEX IF NOT EXISTS events_by_key ON events (kind, key, at);
        """;

    private readonly string connectionString;
    private readonly Lock gate = new();

    public Store(string path)
    {
        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        connectionString = new SqliteConnectionStringBuilder { DataSource = full, Mode = SqliteOpenMode.ReadWriteCreate }.ToString();
        // WAL cannot be switched on inside a transaction, so it is set first, on its own.
        using (var connection = new SqliteConnection(connectionString))
        {
            connection.Open();
            using var wal = connection.CreateCommand();
            wal.CommandText = "PRAGMA journal_mode = WAL;";
            wal.ExecuteNonQuery();
        }
        Run(tx => tx.Execute(Schema));
    }

    /// <summary>Runs work in one transaction. Work never sends email: that happens outside, so a slow provider never holds the database.</summary>
    public T Run<T>(Func<Tx, T> work)
    {
        lock (gate)
        {
            using var connection = new SqliteConnection(connectionString);
            connection.Open();
            using (var pragma = connection.CreateCommand()) { pragma.CommandText = "PRAGMA busy_timeout = 5000; PRAGMA foreign_keys = ON;"; pragma.ExecuteNonQuery(); }
            using var transaction = connection.BeginTransaction();
            var result = work(new Tx(connection, transaction));
            transaction.Commit();
            return result;
        }
    }

    public void Run(Action<Tx> work) => Run(tx => { work(tx); return 0; });

    public bool Healthy()
    {
        try { return Run(tx => tx.Count("SELECT 1") == 1); }
        catch (SqliteException) { return false; }
    }
}

/// <summary>Commands inside one transaction.</summary>
public sealed class Tx(SqliteConnection connection, SqliteTransaction transaction)
{
    public int Execute(string sql, params (string Name, object? Value)[] values)
    {
        using var command = Command(sql, values);
        return command.ExecuteNonQuery();
    }

    public long Count(string sql, params (string Name, object? Value)[] values)
    {
        using var command = Command(sql, values);
        return command.ExecuteScalar() is { } value and not DBNull ? Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture) : 0;
    }

    public T? One<T>(string sql, Func<SqliteDataReader, T> map, params (string Name, object? Value)[] values) where T : class
    {
        using var command = Command(sql, values);
        using var reader = command.ExecuteReader();
        return reader.Read() ? map(reader) : null;
    }

    private SqliteCommand Command(string sql, (string Name, object? Value)[] values)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        foreach (var (name, value) in values) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }
}
