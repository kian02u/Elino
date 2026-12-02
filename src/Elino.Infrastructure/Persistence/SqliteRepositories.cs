using System.Text.Json;
using Elino.Domain.Entities;
using Elino.Domain.Interfaces;
using Elino.Domain.Models;
using Microsoft.Data.Sqlite;

namespace Elino.Infrastructure.Persistence;

public sealed class SqliteServerRepository(SqliteDatabaseContext db, ISecretProtector protector) : IServerRepository
{
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    public async Task<IReadOnlyList<ServerProfile>> GetAllAsync(CancellationToken ct = default)
    {
        using var conn = db.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT protected_payload_json FROM servers ORDER BY sort_order ASC, name ASC;";
        using var reader = await cmd.ExecuteReaderAsync(ct);
        var list = new List<ServerProfile>();
        while (await reader.ReadAsync(ct))
        {
            var decrypted = protector.Unprotect(reader.GetString(0));
            var profile = JsonSerializer.Deserialize<ServerProfile>(decrypted, JsonOpts);
            if (profile is not null) list.Add(profile);
        }
        return list;
    }

    public async Task<ServerProfile?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        using var conn = db.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT protected_payload_json FROM servers WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id.ToString());
        var result = await cmd.ExecuteScalarAsync(ct);
        if (result is not string raw) return null;
        return JsonSerializer.Deserialize<ServerProfile>(protector.Unprotect(raw), JsonOpts);
    }

    public async Task UpsertAsync(ServerProfile server, CancellationToken ct = default)
    {
        using var conn = db.CreateConnection();
        using var tx = conn.BeginTransaction();
        await UpsertSingleAsync(conn, tx, server, ct);
        await tx.CommitAsync(ct);
    }

    public async Task UpsertManyAsync(IEnumerable<ServerProfile> servers, CancellationToken ct = default)
    {
        using var conn = db.CreateConnection();
        using var tx = conn.BeginTransaction();
        foreach (var s in servers)
        {
            await UpsertSingleAsync(conn, tx, s, ct);
        }
        await tx.CommitAsync(ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        using var conn = db.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM servers WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id.ToString());
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task DeleteManyAsync(IEnumerable<Guid> ids, CancellationToken ct = default)
    {
        using var conn = db.CreateConnection();
        using var tx = conn.BeginTransaction();
        foreach (var id in ids)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM servers WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", id.ToString());
            await cmd.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
    }

    public async Task ReplaceSubscriptionServersAsync(Guid subscriptionId, IReadOnlyList<ServerProfile> servers, CancellationToken ct = default)
    {
        using var conn = db.CreateConnection();
        using var tx = conn.BeginTransaction();

        using (var del = conn.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM servers WHERE subscription_id = $subId;";
            del.Parameters.AddWithValue("$subId", subscriptionId.ToString());
            await del.ExecuteNonQueryAsync(ct);
        }

        foreach (var s in servers)
        {
            s.SubscriptionId = subscriptionId;
            await UpsertSingleAsync(conn, tx, s, ct);
        }

        await tx.CommitAsync(ct);
    }

    public async Task<IReadOnlyList<ServerGroup>> GetGroupsAsync(CancellationToken ct = default)
    {
        using var conn = db.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, name, sort_order, is_preferred_failover, created_utc FROM server_groups ORDER BY sort_order ASC, name ASC;";
        using var r = await cmd.ExecuteReaderAsync(ct);
        var list = new List<ServerGroup>();
        while (await r.ReadAsync(ct))
        {
            list.Add(new ServerGroup
            {
                Id = Guid.Parse(r.GetString(0)),
                Name = r.GetString(1),
                SortOrder = r.GetInt32(2),
                IsPreferredForFailover = r.GetInt32(3) == 1,
                CreatedAtUtc = DateTimeOffset.Parse(r.GetString(4))
            });
        }
        return list;
    }

    public async Task UpsertGroupAsync(ServerGroup group, CancellationToken ct = default)
    {
        using var conn = db.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO server_groups (id, name, sort_order, is_preferred_failover, created_utc)
            VALUES ($id, $name, $sort, $pref, $created)
            ON CONFLICT(id) DO UPDATE SET name = excluded.name, sort_order = excluded.sort_order, is_preferred_failover = excluded.is_preferred_failover;
            """;
        cmd.Parameters.AddWithValue("$id", group.Id.ToString());
        cmd.Parameters.AddWithValue("$name", group.Name);
        cmd.Parameters.AddWithValue("$sort", group.SortOrder);
        cmd.Parameters.AddWithValue("$pref", group.IsPreferredForFailover ? 1 : 0);
        cmd.Parameters.AddWithValue("$created", group.CreatedAtUtc.ToString("O"));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task DeleteGroupAsync(Guid id, CancellationToken ct = default)
    {
        using var conn = db.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM server_groups WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id.ToString());
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private async Task UpsertSingleAsync(SqliteConnection conn, SqliteTransaction tx, ServerProfile s, CancellationToken ct)
    {
        s.UpdatedAtUtc = DateTimeOffset.UtcNow;
        var json = JsonSerializer.Serialize(s, JsonOpts);
        var protectedJson = protector.Protect(json);

        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO servers (id, name, group_id, subscription_id, protocol, address, port, is_favorite, sort_order, last_tcp_ms, last_http_ms, total_up_bytes, total_down_bytes, protected_payload_json, updated_utc)
            VALUES ($id, $name, $gid, $sid, $proto, $addr, $port, $fav, $sort, $tcp, $http, $up, $down, $payload, $upd)
            ON CONFLICT(id) DO UPDATE SET
                name = excluded.name,
                group_id = excluded.group_id,
                subscription_id = excluded.subscription_id,
                protocol = excluded.protocol,
                address = excluded.address,
                port = excluded.port,
                is_favorite = excluded.is_favorite,
                sort_order = excluded.sort_order,
                last_tcp_ms = excluded.last_tcp_ms,
                last_http_ms = excluded.last_http_ms,
                total_up_bytes = excluded.total_up_bytes,
                total_down_bytes = excluded.total_down_bytes,
                protected_payload_json = excluded.protected_payload_json,
                updated_utc = excluded.updated_utc;
            """;
        cmd.Parameters.AddWithValue("$id", s.Id.ToString());
        cmd.Parameters.AddWithValue("$name", s.Name);
        cmd.Parameters.AddWithValue("$gid", (object?)s.GroupId?.ToString() ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$sid", (object?)s.SubscriptionId?.ToString() ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$proto", (int)s.Protocol);
        cmd.Parameters.AddWithValue("$addr", s.Address);
        cmd.Parameters.AddWithValue("$port", s.Port);
        cmd.Parameters.AddWithValue("$fav", s.IsFavorite ? 1 : 0);
        cmd.Parameters.AddWithValue("$sort", s.SortOrder);
        cmd.Parameters.AddWithValue("$tcp", (object?)s.LastTcpLatencyMs ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$http", (object?)s.LastHttpLatencyMs ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$up", s.TotalUploadBytes);
        cmd.Parameters.AddWithValue("$down", s.TotalDownloadBytes);
        cmd.Parameters.AddWithValue("$payload", protectedJson);
        cmd.Parameters.AddWithValue("$upd", s.UpdatedAtUtc.ToString("O"));
        await cmd.ExecuteNonQueryAsync(ct);
    }
}

public sealed class SqliteSubscriptionRepository(SqliteDatabaseContext db, ISecretProtector protector) : ISubscriptionRepository
{
    public async Task<IReadOnlyList<Subscription>> GetAllAsync(CancellationToken ct = default)
    {
        using var conn = db.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, name, protected_url, group_id, auto_refresh, refresh_interval_minutes, last_updated_utc, next_update_utc, server_count, expire_utc, upload_used_bytes, download_used_bytes, total_quota_bytes, support_url, last_status, last_error, created_utc, history_json FROM subscriptions ORDER BY name ASC;";
        using var r = await cmd.ExecuteReaderAsync(ct);
        var list = new List<Subscription>();
        while (await r.ReadAsync(ct))
        {
            list.Add(ReadSubscription(r));
        }
        return list;
    }

    public async Task<Subscription?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        using var conn = db.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, name, protected_url, group_id, auto_refresh, refresh_interval_minutes, last_updated_utc, next_update_utc, server_count, expire_utc, upload_used_bytes, download_used_bytes, total_quota_bytes, support_url, last_status, last_error, created_utc, history_json FROM subscriptions WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id.ToString());
        using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? ReadSubscription(r) : null;
    }

    public async Task UpsertAsync(Subscription sub, CancellationToken ct = default)
    {
        using var conn = db.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO subscriptions (id, name, protected_url, group_id, auto_refresh, refresh_interval_minutes, last_updated_utc, next_update_utc, server_count, expire_utc, upload_used_bytes, download_used_bytes, total_quota_bytes, support_url, last_status, last_error, created_utc, history_json)
            VALUES ($id, $name, $url, $gid, $auto, $interval, $last, $next, $cnt, $exp, $up, $down, $tot, $sup, $st, $err, $cr, $hist)
            ON CONFLICT(id) DO UPDATE SET
                name = excluded.name,
                protected_url = excluded.protected_url,
                group_id = excluded.group_id,
                auto_refresh = excluded.auto_refresh,
                refresh_interval_minutes = excluded.refresh_interval_minutes,
                last_updated_utc = excluded.last_updated_utc,
                next_update_utc = excluded.next_update_utc,
                server_count = excluded.server_count,
                expire_utc = excluded.expire_utc,
                upload_used_bytes = excluded.upload_used_bytes,
                download_used_bytes = excluded.download_used_bytes,
                total_quota_bytes = excluded.total_quota_bytes,
                support_url = excluded.support_url,
                last_status = excluded.last_status,
                last_error = excluded.last_error,
                history_json = excluded.history_json;
            """;
        cmd.Parameters.AddWithValue("$id", sub.Id.ToString());
        cmd.Parameters.AddWithValue("$name", sub.Name);
        cmd.Parameters.AddWithValue("$url", protector.Protect(sub.Url));
        cmd.Parameters.AddWithValue("$gid", (object?)sub.GroupId?.ToString() ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$auto", sub.AutoRefresh ? 1 : 0);
        cmd.Parameters.AddWithValue("$interval", sub.RefreshIntervalMinutes);
        cmd.Parameters.AddWithValue("$last", (object?)sub.LastUpdatedUtc?.ToString("O") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$next", (object?)sub.NextUpdateUtc?.ToString("O") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$cnt", sub.ServerCount);
        cmd.Parameters.AddWithValue("$exp", (object?)sub.ExpireAtUtc?.ToString("O") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$up", (object?)sub.UploadUsedBytes ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$down", (object?)sub.DownloadUsedBytes ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$tot", (object?)sub.TotalQuotaBytes ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$sup", (object?)sub.SupportWebPageUrl ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$st", sub.LastStatus);
        cmd.Parameters.AddWithValue("$err", (object?)sub.LastError ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$cr", sub.CreatedAtUtc.ToString("O"));
        cmd.Parameters.AddWithValue("$hist", JsonSerializer.Serialize(sub.UpdateHistory.TakeLast(30).ToList()));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        using var conn = db.CreateConnection();
        using var tx = conn.BeginTransaction();
        using (var delServers = conn.CreateCommand())
        {
            delServers.Transaction = tx;
            delServers.CommandText = "DELETE FROM servers WHERE subscription_id = $id;";
            delServers.Parameters.AddWithValue("$id", id.ToString());
            await delServers.ExecuteNonQueryAsync(ct);
        }
        using (var delSub = conn.CreateCommand())
        {
            delSub.Transaction = tx;
            delSub.CommandText = "DELETE FROM subscriptions WHERE id = $id;";
            delSub.Parameters.AddWithValue("$id", id.ToString());
            await delSub.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
    }

    public async Task AddUpdateRecordAsync(SubscriptionUpdateRecord record, CancellationToken ct = default)
    {
        var sub = await GetByIdAsync(record.SubscriptionId, ct);
        if (sub is null) return;
        sub.UpdateHistory.Add(record);
        if (sub.UpdateHistory.Count > 30)
        {
            sub.UpdateHistory.RemoveRange(0, sub.UpdateHistory.Count - 30);
        }
        await UpsertAsync(sub, ct);
    }

    private Subscription ReadSubscription(SqliteDataReader r) => new()
    {
        Id = Guid.Parse(r.GetString(0)),
        Name = r.GetString(1),
        Url = protector.Unprotect(r.GetString(2)),
        GroupId = r.IsDBNull(3) ? null : Guid.Parse(r.GetString(3)),
        AutoRefresh = r.GetInt32(4) == 1,
        RefreshIntervalMinutes = r.GetInt32(5),
        LastUpdatedUtc = r.IsDBNull(6) ? null : DateTimeOffset.Parse(r.GetString(6)),
        NextUpdateUtc = r.IsDBNull(7) ? null : DateTimeOffset.Parse(r.GetString(7)),
        ServerCount = r.GetInt32(8),
        ExpireAtUtc = r.IsDBNull(9) ? null : DateTimeOffset.Parse(r.GetString(9)),
        UploadUsedBytes = r.IsDBNull(10) ? null : r.GetInt64(10),
        DownloadUsedBytes = r.IsDBNull(11) ? null : r.GetInt64(11),
        TotalQuotaBytes = r.IsDBNull(12) ? null : r.GetInt64(12),
        SupportWebPageUrl = r.IsDBNull(13) ? null : r.GetString(13),
        LastStatus = r.GetString(14),
        LastError = r.IsDBNull(15) ? null : r.GetString(15),
        CreatedAtUtc = DateTimeOffset.Parse(r.GetString(16)),
        UpdateHistory = JsonSerializer.Deserialize<List<SubscriptionUpdateRecord>>(r.GetString(17)) ?? []
    };
}

public sealed class SqliteRoutingRepository(SqliteDatabaseContext db) : IRoutingRepository
{
    public async Task<IReadOnlyList<RoutingRule>> GetRulesAsync(CancellationToken ct = default)
    {
        using var conn = db.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT payload_json FROM routing_rules ORDER BY priority ASC;";
        using var r = await cmd.ExecuteReaderAsync(ct);
        var list = new List<RoutingRule>();
        while (await r.ReadAsync(ct))
        {
            var rule = JsonSerializer.Deserialize<RoutingRule>(r.GetString(0));
            if (rule is not null) list.Add(rule);
        }
        return list;
    }

    public async Task SaveRulesAsync(IReadOnlyList<RoutingRule> rules, CancellationToken ct = default)
    {
        using var conn = db.CreateConnection();
        using var tx = conn.BeginTransaction();
        using (var del = conn.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM routing_rules;";
            await del.ExecuteNonQueryAsync(ct);
        }
        foreach (var rule in rules)
        {
            using var ins = conn.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = "INSERT INTO routing_rules (id, priority, enabled, payload_json) VALUES ($id, $p, $en, $json);";
            ins.Parameters.AddWithValue("$id", rule.Id.ToString());
            ins.Parameters.AddWithValue("$p", rule.Priority);
            ins.Parameters.AddWithValue("$en", rule.Enabled ? 1 : 0);
            ins.Parameters.AddWithValue("$json", JsonSerializer.Serialize(rule));
            await ins.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
    }
}

public sealed class SqliteTrafficRepository(SqliteDatabaseContext db) : ITrafficRepository
{
    public async Task RecordSampleAsync(TrafficSample sample, CancellationToken ct = default)
    {
        using var conn = db.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO traffic_samples (timestamp_utc, server_id, upload_bytes, download_bytes, upload_speed_bps, download_speed_bps)
            VALUES ($ts, $sid, $ub, $db, $us, $ds);
            """;
        cmd.Parameters.AddWithValue("$ts", sample.TimestampUtc.ToString("O"));
        cmd.Parameters.AddWithValue("$sid", (object?)sample.ServerId?.ToString() ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$ub", sample.UploadBytes);
        cmd.Parameters.AddWithValue("$db", sample.DownloadBytes);
        cmd.Parameters.AddWithValue("$us", sample.UploadSpeedBps);
        cmd.Parameters.AddWithValue("$ds", sample.DownloadSpeedBps);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<TrafficSample>> GetSamplesAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default)
    {
        using var conn = db.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, timestamp_utc, server_id, upload_bytes, download_bytes, upload_speed_bps, download_speed_bps
            FROM traffic_samples
            WHERE timestamp_utc >= $from AND timestamp_utc <= $to
            ORDER BY timestamp_utc ASC;
            """;
        cmd.Parameters.AddWithValue("$from", fromUtc.ToString("O"));
        cmd.Parameters.AddWithValue("$to", toUtc.ToString("O"));
        using var r = await cmd.ExecuteReaderAsync(ct);
        var list = new List<TrafficSample>();
        while (await r.ReadAsync(ct))
        {
            list.Add(new TrafficSample
            {
                Id = r.GetInt64(0),
                TimestampUtc = DateTimeOffset.Parse(r.GetString(1)),
                ServerId = r.IsDBNull(2) ? null : Guid.Parse(r.GetString(2)),
                UploadBytes = r.GetInt64(3),
                DownloadBytes = r.GetInt64(4),
                UploadSpeedBps = r.GetInt64(5),
                DownloadSpeedBps = r.GetInt64(6)
            });
        }
        return list;
    }

    public async Task<TrafficPeriodSummary> GetSummaryAsync(CancellationToken ct = default)
    {
        var now = DateTimeOffset.UtcNow;
        var today = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        var week = now.AddDays(-7);
        var month = now.AddDays(-30);

        using var conn = db.CreateConnection();
        var (tu, td) = await SumSinceAsync(conn, today, ct);
        var (wu, wd) = await SumSinceAsync(conn, week, ct);
        var (mu, md) = await SumSinceAsync(conn, month, ct);
        var (au, ad) = await SumSinceAsync(conn, DateTimeOffset.MinValue, ct);
        return new TrafficPeriodSummary(tu, td, wu, wd, mu, md, au, ad);
    }

    public async Task ClearHistoryAsync(CancellationToken ct = default)
    {
        using var conn = db.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM traffic_samples;";
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task PruneOlderThanAsync(DateTimeOffset cutoffUtc, CancellationToken ct = default)
    {
        using var conn = db.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM traffic_samples WHERE timestamp_utc < $cutoff;";
        cmd.Parameters.AddWithValue("$cutoff", cutoffUtc.ToString("O"));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task<(long Up, long Down)> SumSinceAsync(SqliteConnection conn, DateTimeOffset since, CancellationToken ct)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COALESCE(SUM(upload_bytes), 0), COALESCE(SUM(download_bytes), 0) FROM traffic_samples WHERE timestamp_utc >= $since;";
        cmd.Parameters.AddWithValue("$since", since.ToString("O"));
        using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? (r.GetInt64(0), r.GetInt64(1)) : (0, 0);
    }
}

public sealed class SqliteSettingsStore(SqliteDatabaseContext db, AppPaths paths) : ISettingsStore
{
    public async Task<AppSettings> GetAppSettingsAsync(CancellationToken ct = default)
    {
        var loaded = await GetJsonAsync<AppSettings>("app_settings", ct) ?? new AppSettings();
        loaded.PortableMode = paths.IsPortable;
        return loaded;
    }

    public Task SaveAppSettingsAsync(AppSettings settings, CancellationToken ct = default)
        => SetJsonAsync("app_settings", settings, ct);

    public async Task<DnsSettings> GetDnsSettingsAsync(CancellationToken ct = default)
        => await GetJsonAsync<DnsSettings>("dns_settings", ct) ?? new DnsSettings();

    public Task SaveDnsSettingsAsync(DnsSettings dns, CancellationToken ct = default)
        => SetJsonAsync("dns_settings", dns, ct);

    public async Task FactoryResetAsync(CancellationToken ct = default)
    {
        using var conn = db.CreateConnection();
        using var tx = conn.BeginTransaction();
        foreach (var table in new[] { "servers", "subscriptions", "server_groups", "routing_rules", "traffic_samples", "key_value_store", "themes" })
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = $"DELETE FROM {table};";
            await cmd.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
    }

    private async Task<T?> GetJsonAsync<T>(string key, CancellationToken ct)
    {
        using var conn = db.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT value_json FROM key_value_store WHERE key = $k;";
        cmd.Parameters.AddWithValue("$k", key);
        var raw = await cmd.ExecuteScalarAsync(ct) as string;
        return string.IsNullOrWhiteSpace(raw) ? default : JsonSerializer.Deserialize<T>(raw);
    }

    private async Task SetJsonAsync<T>(string key, T value, CancellationToken ct)
    {
        using var conn = db.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO key_value_store (key, value_json, updated_utc)
            VALUES ($k, $v, $u)
            ON CONFLICT(key) DO UPDATE SET value_json = excluded.value_json, updated_utc = excluded.updated_utc;
            """;
        cmd.Parameters.AddWithValue("$k", key);
        cmd.Parameters.AddWithValue("$v", JsonSerializer.Serialize(value));
        cmd.Parameters.AddWithValue("$u", DateTimeOffset.UtcNow.ToString("O"));
        await cmd.ExecuteNonQueryAsync(ct);
    }
}

public sealed class SqliteThemeRepository(SqliteDatabaseContext db) : IThemeRepository
{
    public async Task<IReadOnlyList<ThemeDefinition>> GetAllAsync(CancellationToken ct = default)
    {
        using var conn = db.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT payload_json FROM themes ORDER BY name ASC;";
        using var r = await cmd.ExecuteReaderAsync(ct);
        var list = new List<ThemeDefinition>();
        while (await r.ReadAsync(ct))
        {
            var t = JsonSerializer.Deserialize<ThemeDefinition>(r.GetString(0));
            if (t is not null) list.Add(t);
        }
        return list;
    }

    public async Task UpsertAsync(ThemeDefinition theme, CancellationToken ct = default)
    {
        using var conn = db.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO themes (id, name, payload_json)
            VALUES ($id, $name, $json)
            ON CONFLICT(id) DO UPDATE SET name = excluded.name, payload_json = excluded.payload_json;
            """;
        cmd.Parameters.AddWithValue("$id", theme.Id);
        cmd.Parameters.AddWithValue("$name", theme.Name);
        cmd.Parameters.AddWithValue("$json", JsonSerializer.Serialize(theme));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task DeleteAsync(string id, CancellationToken ct = default)
    {
        using var conn = db.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM themes WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
