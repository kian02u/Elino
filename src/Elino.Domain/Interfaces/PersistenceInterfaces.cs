using Elino.Domain.Entities;
using Elino.Domain.Models;

namespace Elino.Domain.Interfaces;

public interface IServerRepository
{
    Task<IReadOnlyList<ServerProfile>> GetAllAsync(CancellationToken ct = default);
    Task<ServerProfile?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task UpsertAsync(ServerProfile server, CancellationToken ct = default);
    Task UpsertManyAsync(IEnumerable<ServerProfile> servers, CancellationToken ct = default);
    Task DeleteAsync(Guid id, CancellationToken ct = default);
    Task DeleteManyAsync(IEnumerable<Guid> ids, CancellationToken ct = default);
    Task ReplaceSubscriptionServersAsync(Guid subscriptionId, IReadOnlyList<ServerProfile> servers, CancellationToken ct = default);

    Task<IReadOnlyList<ServerGroup>> GetGroupsAsync(CancellationToken ct = default);
    Task UpsertGroupAsync(ServerGroup group, CancellationToken ct = default);
    Task DeleteGroupAsync(Guid id, CancellationToken ct = default);
}

public interface ISubscriptionRepository
{
    Task<IReadOnlyList<Subscription>> GetAllAsync(CancellationToken ct = default);
    Task<Subscription?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task UpsertAsync(Subscription subscription, CancellationToken ct = default);
    Task DeleteAsync(Guid id, CancellationToken ct = default);
    Task AddUpdateRecordAsync(SubscriptionUpdateRecord record, CancellationToken ct = default);
}

public interface IRoutingRepository
{
    Task<IReadOnlyList<RoutingRule>> GetRulesAsync(CancellationToken ct = default);
    Task SaveRulesAsync(IReadOnlyList<RoutingRule> rules, CancellationToken ct = default);
}

public interface ITrafficRepository
{
    Task RecordSampleAsync(TrafficSample sample, CancellationToken ct = default);
    Task<IReadOnlyList<TrafficSample>> GetSamplesAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default);
    Task<TrafficPeriodSummary> GetSummaryAsync(CancellationToken ct = default);
    Task ClearHistoryAsync(CancellationToken ct = default);
    Task PruneOlderThanAsync(DateTimeOffset cutoffUtc, CancellationToken ct = default);
}

public interface ISettingsStore
{
    Task<AppSettings> GetAppSettingsAsync(CancellationToken ct = default);
    Task SaveAppSettingsAsync(AppSettings settings, CancellationToken ct = default);
    Task<DnsSettings> GetDnsSettingsAsync(CancellationToken ct = default);
    Task SaveDnsSettingsAsync(DnsSettings dns, CancellationToken ct = default);
    Task FactoryResetAsync(CancellationToken ct = default);
}

public interface IThemeRepository
{
    Task<IReadOnlyList<ThemeDefinition>> GetAllAsync(CancellationToken ct = default);
    Task UpsertAsync(ThemeDefinition theme, CancellationToken ct = default);
    Task DeleteAsync(string id, CancellationToken ct = default);
}

public interface IDatabaseMaintenanceService
{
    Task InitializeAndMigrateAsync(CancellationToken ct = default);
    Task<string> CreateDatabaseBackupAsync(string targetPath, CancellationToken ct = default);
    Task<bool> VerifyIntegrityAsync(CancellationToken ct = default);
}

public interface ISubscriptionService
{
    Task<SubscriptionUpdateRecord> RefreshAsync(Guid subscriptionId, CancellationToken ct = default);
    Task<IReadOnlyList<SubscriptionUpdateRecord>> RefreshDueSubscriptionsAsync(CancellationToken ct = default);
}

public interface IBackupService
{
    Task ExportBackupAsync(
        string filePath,
        BackupScope scope,
        string? encryptionPassphrase = null,
        CancellationToken ct = default);
    Task<BackupPreview> PreviewBackupAsync(
        string filePath,
        string? encryptionPassphrase = null,
        CancellationToken ct = default);
    Task RestoreBackupAsync(
        string filePath,
        BackupScope scope,
        string? encryptionPassphrase = null,
        CancellationToken ct = default);
}

[Flags]
public enum BackupScope
{
    None = 0,
    Servers = 1,
    Subscriptions = 2,
    Settings = 4,
    Themes = 8,
    RoutingRules = 16,
    DnsSettings = 32,
    All = Servers | Subscriptions | Settings | Themes | RoutingRules | DnsSettings
}

public sealed record BackupPreview(
    int FormatVersion,
    DateTimeOffset CreatedAtUtc,
    string AppVersion,
    bool IsEncrypted,
    int ServerCount,
    int SubscriptionCount,
    int RoutingRuleCount,
    int ThemeCount,
    bool IncludesSettings,
    bool IncludesDns);

public interface IDiagnosticsService
{
    Task<IReadOnlyList<DiagnosticCheckResult>> RunDiagnosticsAsync(CancellationToken ct = default);
    Task<string> ExportSanitizedReportAsync(string outputPath, CancellationToken ct = default);
}

public interface IUpdateService
{
    Task<ReleaseUpdateInfo?> CheckForAppUpdateAsync(Enums.UpdateChannel channel, CancellationToken ct = default);
    Task<string> DownloadAndVerifyUpdateAsync(ReleaseUpdateInfo release, IProgress<double>? progress = null, CancellationToken ct = default);
}
