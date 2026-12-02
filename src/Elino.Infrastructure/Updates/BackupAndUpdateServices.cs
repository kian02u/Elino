using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using Elino.Domain.Entities;
using Elino.Domain.Enums;
using Elino.Domain.Interfaces;
using Elino.Domain.Models;
using Elino.Infrastructure.Networking;

namespace Elino.Infrastructure.Updates;

/// <summary>
/// Exports and restores versioned backups across servers, subscriptions, settings, themes,
/// routing rules, and DNS configurations with optional portable AES-256-GCM passphrase encryption.
/// </summary>
public sealed class BackupService(
    IServerRepository serverRepo,
    ISubscriptionRepository subRepo,
    IRoutingRepository routingRepo,
    ISettingsStore settingsStore,
    IThemeRepository themeRepo,
    ISecretProtector protector) : IBackupService
{
    private sealed class BackupEnvelope
    {
        public int FormatVersion { get; set; } = 1;
        public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
        public string AppVersion { get; set; } = "1.0.0";
        public bool IsEncrypted { get; set; }
        public string? PayloadJson { get; set; }
        public string? EncryptedPayload { get; set; }
    }

    private sealed class BackupPayload
    {
        public List<ServerProfile>? Servers { get; set; }
        public List<ServerGroup>? Groups { get; set; }
        public List<Subscription>? Subscriptions { get; set; }
        public List<RoutingRule>? RoutingRules { get; set; }
        public List<ThemeDefinition>? Themes { get; set; }
        public AppSettings? AppSettings { get; set; }
        public DnsSettings? DnsSettings { get; set; }
    }

    public async Task ExportBackupAsync(
        string filePath,
        BackupScope scope,
        string? encryptionPassphrase = null,
        CancellationToken ct = default)
    {
        var payload = new BackupPayload();
        if (scope.HasFlag(BackupScope.Servers))
        {
            payload.Servers = [.. await serverRepo.GetAllAsync(ct)];
            payload.Groups = [.. await serverRepo.GetGroupsAsync(ct)];
        }
        if (scope.HasFlag(BackupScope.Subscriptions))
        {
            payload.Subscriptions = [.. await subRepo.GetAllAsync(ct)];
        }
        if (scope.HasFlag(BackupScope.RoutingRules))
        {
            payload.RoutingRules = [.. await routingRepo.GetRulesAsync(ct)];
        }
        if (scope.HasFlag(BackupScope.Themes))
        {
            payload.Themes = [.. await themeRepo.GetAllAsync(ct)];
        }
        if (scope.HasFlag(BackupScope.Settings))
        {
            payload.AppSettings = await settingsStore.GetAppSettingsAsync(ct);
        }
        if (scope.HasFlag(BackupScope.DnsSettings))
        {
            payload.DnsSettings = await settingsStore.GetDnsSettingsAsync(ct);
        }

        var payloadJson = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
        var envelope = new BackupEnvelope
        {
            AppVersion = Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "1.0.0",
            IsEncrypted = !string.IsNullOrWhiteSpace(encryptionPassphrase)
        };

        if (envelope.IsEncrypted)
        {
            envelope.EncryptedPayload = protector.ProtectWithPassphrase(payloadJson, encryptionPassphrase!);
        }
        else
        {
            envelope.PayloadJson = payloadJson;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        await File.WriteAllTextAsync(filePath, JsonSerializer.Serialize(envelope, new JsonSerializerOptions { WriteIndented = true }), ct);
    }

    public async Task<BackupPreview> PreviewBackupAsync(
        string filePath,
        string? encryptionPassphrase = null,
        CancellationToken ct = default)
    {
        var (envelope, payload) = await ReadBackupAsync(filePath, encryptionPassphrase, requireDecryption: !string.IsNullOrWhiteSpace(encryptionPassphrase), ct);
        return new BackupPreview(
            envelope.FormatVersion,
            envelope.CreatedAtUtc,
            envelope.AppVersion,
            envelope.IsEncrypted,
            payload?.Servers?.Count ?? 0,
            payload?.Subscriptions?.Count ?? 0,
            payload?.RoutingRules?.Count ?? 0,
            payload?.Themes?.Count ?? 0,
            payload?.AppSettings is not null,
            payload?.DnsSettings is not null);
    }

    public async Task RestoreBackupAsync(
        string filePath,
        BackupScope scope,
        string? encryptionPassphrase = null,
        CancellationToken ct = default)
    {
        var (_, payload) = await ReadBackupAsync(filePath, encryptionPassphrase, requireDecryption: true, ct);
        if (payload is null)
        {
            throw new InvalidDataException("Backup payload is empty.");
        }

        if (scope.HasFlag(BackupScope.Servers))
        {
            if (payload.Groups is not null)
            {
                foreach (var g in payload.Groups) await serverRepo.UpsertGroupAsync(g, ct);
            }
            if (payload.Servers is not null)
            {
                await serverRepo.UpsertManyAsync(payload.Servers, ct);
            }
        }

        if (scope.HasFlag(BackupScope.Subscriptions) && payload.Subscriptions is not null)
        {
            foreach (var sub in payload.Subscriptions) await subRepo.UpsertAsync(sub, ct);
        }

        if (scope.HasFlag(BackupScope.RoutingRules) && payload.RoutingRules is not null)
        {
            await routingRepo.SaveRulesAsync(payload.RoutingRules, ct);
        }

        if (scope.HasFlag(BackupScope.Themes) && payload.Themes is not null)
        {
            foreach (var th in payload.Themes) await themeRepo.UpsertAsync(th, ct);
        }

        if (scope.HasFlag(BackupScope.Settings) && payload.AppSettings is not null)
        {
            await settingsStore.SaveAppSettingsAsync(payload.AppSettings, ct);
        }

        if (scope.HasFlag(BackupScope.DnsSettings) && payload.DnsSettings is not null)
        {
            await settingsStore.SaveDnsSettingsAsync(payload.DnsSettings, ct);
        }
    }

    private async Task<(BackupEnvelope Envelope, BackupPayload? Payload)> ReadBackupAsync(
        string filePath,
        string? passphrase,
        bool requireDecryption,
        CancellationToken ct)
    {
        var raw = await File.ReadAllTextAsync(filePath, ct);
        var envelope = JsonSerializer.Deserialize<BackupEnvelope>(raw)
            ?? throw new InvalidDataException("Invalid Elino backup file.");

        if (envelope.FormatVersion > 1)
        {
            throw new NotSupportedException($"Backup format version {envelope.FormatVersion} is newer than this version of Elino.");
        }

        if (!envelope.IsEncrypted)
        {
            var plain = string.IsNullOrWhiteSpace(envelope.PayloadJson)
                ? null
                : JsonSerializer.Deserialize<BackupPayload>(envelope.PayloadJson);
            return (envelope, plain);
        }

        if (!requireDecryption)
        {
            return (envelope, null);
        }

        if (string.IsNullOrWhiteSpace(passphrase))
        {
            throw new UnauthorizedAccessException("This backup is encrypted. Provide the decryption passphrase.");
        }

        var decrypted = protector.UnprotectWithPassphrase(envelope.EncryptedPayload!, passphrase);
        var payload = JsonSerializer.Deserialize<BackupPayload>(decrypted);
        return (envelope, payload);
    }
}

/// <summary>
/// Checks official upstream Elino releases with strict SHA-256 verification before staging downloads.
/// </summary>
public sealed class GitHubUpdateService(string repoSlug = "elino-project/elino") : IUpdateService
{
    private static readonly HttpClient Http = CreateClient();

    public async Task<ReleaseUpdateInfo?> CheckForAppUpdateAsync(UpdateChannel channel, CancellationToken ct = default)
    {
        var url = $"https://api.github.com/repos/{repoSlug}/releases";
        using var doc = JsonDocument.Parse(await Http.GetStringAsync(url, ct));
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;

        var currentVersion = Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(1, 0, 0);

        foreach (var rel in doc.RootElement.EnumerateArray())
        {
            var prerelease = rel.TryGetProperty("prerelease", out var pre) && pre.GetBoolean();
            if (channel == UpdateChannel.Stable && prerelease) continue;

            var tag = rel.GetProperty("tag_name").GetString() ?? "0.0.0";
            if (!Version.TryParse(tag.TrimStart('v').Split('-')[0], out var parsedVer) || parsedVer <= currentVersion)
            {
                continue;
            }

            var notes = rel.TryGetProperty("body", out var body) ? body.GetString() ?? "" : "";
            var published = rel.TryGetProperty("published_at", out var pub) && DateTimeOffset.TryParse(pub.GetString(), out var dt)
                ? dt
                : DateTimeOffset.UtcNow;

            string? dlUrl = null;
            string? sha256 = null;
            long size = 0;

            if (rel.TryGetProperty("assets", out var assets))
            {
                foreach (var a in assets.EnumerateArray())
                {
                    var name = a.GetProperty("name").GetString() ?? "";
                    if (name.EndsWith("Elino-Setup.exe", StringComparison.OrdinalIgnoreCase) ||
                        name.EndsWith("Elino.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        dlUrl = a.GetProperty("browser_download_url").GetString();
                        size = a.TryGetProperty("size", out var sz) ? sz.GetInt64() : 0;
                        if (a.TryGetProperty("digest", out var dig) && dig.ValueKind == JsonValueKind.String)
                        {
                            var d = dig.GetString();
                            if (d is not null && d.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                            {
                                sha256 = d["sha256:".Length..].Trim();
                            }
                        }
                        break;
                    }
                }
            }

            if (dlUrl is not null)
            {
                return new ReleaseUpdateInfo(
                    tag,
                    prerelease ? UpdateChannel.Beta : UpdateChannel.Stable,
                    published,
                    notes,
                    dlUrl,
                    sha256,
                    size,
                    !string.IsNullOrWhiteSpace(sha256));
            }
        }

        return null;
    }

    public async Task<string> DownloadAndVerifyUpdateAsync(ReleaseUpdateInfo release, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(release.ExpectedSha256))
        {
            throw new InvalidOperationException("Refusing to download update without an upstream SHA-256 verification digest.");
        }

        var updatesDir = Path.Combine(Path.GetTempPath(), "ElinoUpdates");
        Directory.CreateDirectory(updatesDir);
        var fileName = Path.GetFileName(new Uri(release.DownloadUrl).LocalPath);
        var targetPath = Path.Combine(updatesDir, fileName);

        using var resp = await Http.GetAsync(release.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        var total = resp.Content.Headers.ContentLength ?? release.SizeBytes;

        await using (var src = await resp.Content.ReadAsStreamAsync(ct))
        await using (var dst = File.Create(targetPath))
        {
            var buf = new byte[81920];
            long readTotal = 0;
            int read;
            while ((read = await src.ReadAsync(buf, ct)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, read), ct);
                readTotal += read;
                if (total > 0) progress?.Report((double)readTotal / total);
            }
        }

        var actualSha = await CoreManager.ComputeFileSha256Async(targetPath, ct);
        if (!string.Equals(actualSha, release.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(targetPath);
            throw new InvalidDataException($"Update checksum mismatch! Expected {release.ExpectedSha256}, got {actualSha}.");
        }

        return targetPath;
    }

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Elino", "1.0"));
        return c;
    }
}
