using Elino.Domain.Interfaces;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Elino.Infrastructure.Persistence;

/// <summary>
/// Manages SQLite connection lifecycle, versioned schema migrations, integrity verification,
/// corruption recovery, and atomic database backups.
/// </summary>
public sealed class SqliteDatabaseContext(AppPaths paths, ILogger<SqliteDatabaseContext> logger) : IDatabaseMaintenanceService
{
    public string DatabasePath => paths.DatabasePath;

    public SqliteConnection CreateConnection()
    {
        var csb = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        };
        var conn = new SqliteConnection(csb.ToString());
        conn.Open();
        using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA journal_mode=WAL; PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000;";
        pragma.ExecuteNonQuery();
        return conn;
    }

    public async Task InitializeAndMigrateAsync(CancellationToken ct = default)
    {
        if (File.Exists(DatabasePath) && !await VerifyIntegrityAsync(ct))
        {
            var corruptCopy = $"{DatabasePath}.corrupt.{DateTimeOffset.UtcNow:yyyyMMddHHmmss}";
            logger.LogError("SQLite integrity check failed! Quarantining corrupt DB to {CorruptPath} and recreating.", corruptCopy);
            SqliteConnection.ClearAllPools();
            File.Move(DatabasePath, corruptCopy, overwrite: true);
        }

        using var conn = CreateConnection();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS schema_migrations (
                    version INTEGER PRIMARY KEY,
                    applied_utc TEXT NOT NULL,
                    description TEXT NOT NULL
                );
                """;
            await cmd.ExecuteNonQueryAsync(ct);
        }

        var currentVersion = 0;
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT COALESCE(MAX(version), 0) FROM schema_migrations;";
            currentVersion = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
        }

        if (currentVersion < 1)
        {
            await ApplyMigrationAsync(conn, 1, "Initial Elino schema", """
                CREATE TABLE IF NOT EXISTS server_groups (
                    id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    sort_order INTEGER NOT NULL DEFAULT 0,
                    is_preferred_failover INTEGER NOT NULL DEFAULT 0,
                    created_utc TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS subscriptions (
                    id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    protected_url TEXT NOT NULL,
                    group_id TEXT NULL,
                    auto_refresh INTEGER NOT NULL DEFAULT 1,
                    refresh_interval_minutes INTEGER NOT NULL DEFAULT 360,
                    last_updated_utc TEXT NULL,
                    next_update_utc TEXT NULL,
                    server_count INTEGER NOT NULL DEFAULT 0,
                    expire_utc TEXT NULL,
                    upload_used_bytes INTEGER NULL,
                    download_used_bytes INTEGER NULL,
                    total_quota_bytes INTEGER NULL,
                    support_url TEXT NULL,
                    last_status TEXT NOT NULL,
                    last_error TEXT NULL,
                    created_utc TEXT NOT NULL,
                    history_json TEXT NOT NULL DEFAULT '[]'
                );

                CREATE TABLE IF NOT EXISTS servers (
                    id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    group_id TEXT NULL,
                    subscription_id TEXT NULL,
                    protocol INTEGER NOT NULL,
                    address TEXT NOT NULL,
                    port INTEGER NOT NULL,
                    is_favorite INTEGER NOT NULL DEFAULT 0,
                    sort_order INTEGER NOT NULL DEFAULT 0,
                    last_tcp_ms INTEGER NULL,
                    last_http_ms INTEGER NULL,
                    total_up_bytes INTEGER NOT NULL DEFAULT 0,
                    total_down_bytes INTEGER NOT NULL DEFAULT 0,
                    protected_payload_json TEXT NOT NULL,
                    updated_utc TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS idx_servers_sub ON servers(subscription_id);
                CREATE INDEX IF NOT EXISTS idx_servers_group ON servers(group_id);

                CREATE TABLE IF NOT EXISTS routing_rules (
                    id TEXT PRIMARY KEY,
                    priority INTEGER NOT NULL,
                    enabled INTEGER NOT NULL DEFAULT 1,
                    payload_json TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS traffic_samples (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    timestamp_utc TEXT NOT NULL,
                    server_id TEXT NULL,
                    upload_bytes INTEGER NOT NULL,
                    download_bytes INTEGER NOT NULL,
                    upload_speed_bps INTEGER NOT NULL,
                    download_speed_bps INTEGER NOT NULL
                );
                CREATE INDEX IF NOT EXISTS idx_traffic_ts ON traffic_samples(timestamp_utc);

                CREATE TABLE IF NOT EXISTS key_value_store (
                    key TEXT PRIMARY KEY,
                    value_json TEXT NOT NULL,
                    updated_utc TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS themes (
                    id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    payload_json TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS core_versions (
                    core_type INTEGER PRIMARY KEY,
                    version TEXT NULL,
                    sha256 TEXT NULL,
                    executable_path TEXT NULL,
                    updated_utc TEXT NOT NULL
                );
                """, ct);
        }

        if (currentVersion < 2)
        {
            await ApplyMigrationAsync(conn, 2, "Add traffic server index and app state metadata", """
                CREATE INDEX IF NOT EXISTS idx_traffic_server ON traffic_samples(server_id);
                """, ct);
        }
    }

    public async Task<bool> VerifyIntegrityAsync(CancellationToken ct = default)
    {
        if (!File.Exists(DatabasePath))
        {
            return true;
        }

        try
        {
            using var conn = CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA integrity_check(1);";
            var result = (await cmd.ExecuteScalarAsync(ct))?.ToString();
            return string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public async Task<string> CreateDatabaseBackupAsync(string targetPath, CancellationToken ct = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
        if (File.Exists(targetPath))
        {
            File.Delete(targetPath);
        }

        using var conn = CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "VACUUM INTO $path;";
        cmd.Parameters.AddWithValue("$path", targetPath);
        await cmd.ExecuteNonQueryAsync(ct);
        return targetPath;
    }

    private static async Task ApplyMigrationAsync(
        SqliteConnection conn,
        int version,
        string description,
        string sql,
        CancellationToken ct)
    {
        using var tx = conn.BeginTransaction();
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = sql;
            await cmd.ExecuteNonQueryAsync(ct);
        }

        using (var mCmd = conn.CreateCommand())
        {
            mCmd.Transaction = tx;
            mCmd.CommandText = "INSERT INTO schema_migrations (version, applied_utc, description) VALUES ($v, $ts, $d);";
            mCmd.Parameters.AddWithValue("$v", version);
            mCmd.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToString("O"));
            mCmd.Parameters.AddWithValue("$d", description);
            await mCmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }
}
