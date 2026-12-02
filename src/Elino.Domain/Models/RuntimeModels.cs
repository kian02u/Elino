using Elino.Domain.Entities;
using Elino.Domain.Enums;

namespace Elino.Domain.Models;

/// <summary>Real-time traffic throughput and cumulative counter snapshot.</summary>
public sealed record TrafficSnapshot(
    DateTimeOffset TimestampUtc,
    long UploadBytesPerSec,
    long DownloadBytesPerSec,
    long SessionUploadBytes,
    long SessionDownloadBytes,
    int ActiveConnectionCount = 0);

/// <summary>Persisted historical traffic bucket.</summary>
public sealed class TrafficSample
{
    public long Id { get; set; }
    public DateTimeOffset TimestampUtc { get; set; }
    public Guid? ServerId { get; set; }
    public long UploadBytes { get; set; }
    public long DownloadBytes { get; set; }
    public long UploadSpeedBps { get; set; }
    public long DownloadSpeedBps { get; set; }
}

/// <summary>Aggregated usage summary for UI cards.</summary>
public sealed record TrafficPeriodSummary(
    long TodayUpload,
    long TodayDownload,
    long WeeklyUpload,
    long WeeklyDownload,
    long MonthlyUpload,
    long MonthlyDownload,
    long TotalUpload,
    long TotalDownload);

/// <summary>Live connection entry reported by the active core API.</summary>
public sealed record ActiveConnectionInfo(
    string Id,
    string Network,
    string Destination,
    string Rule,
    string OutboundTag,
    string? ProcessName,
    long UploadBytes,
    long DownloadBytes,
    DateTimeOffset StartedAtUtc);

/// <summary>Core capability matrix entry and binary status.</summary>
public sealed record CoreVersionInfo(
    CoreType CoreType,
    string Name,
    string? InstalledVersion,
    string? ExecutablePath,
    bool IsInstalled,
    bool ChecksumVerified,
    string? Sha256,
    string LicenseName,
    string UpstreamUrl);

/// <summary>Result of validating a server configuration against a networking core.</summary>
public sealed record CoreCompatibilityResult(
    CoreType SelectedCore,
    bool IsSupported,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> UnsupportedParameters);

/// <summary>Latency test outcome for a server endpoint.</summary>
public sealed record LatencyTestResult(
    Guid ServerId,
    LatencyCheckType CheckType,
    bool Reachable,
    int? LatencyMs,
    string? ErrorMessage,
    DateTimeOffset TestedAtUtc);

/// <summary>Diagnostic check item displayed on Network Diagnostics page.</summary>
public sealed record DiagnosticCheckResult(
    string Category,
    string CheckName,
    bool Passed,
    string Summary,
    string? Details,
    string? Remediation);

/// <summary>Application or core release metadata.</summary>
public sealed record ReleaseUpdateInfo(
    string Version,
    UpdateChannel Channel,
    DateTimeOffset PublishedAtUtc,
    string ReleaseNotes,
    string DownloadUrl,
    string? ExpectedSha256,
    long SizeBytes,
    bool SignatureOrChecksumAvailable);

/// <summary>Sanitized in-memory log entry for the Logs viewer.</summary>
public sealed record LogEntry(
    DateTimeOffset TimestampUtc,
    string Level,
    string Source,
    string Message);

/// <summary>Result of parsing a share URI or subscription payload.</summary>
public sealed record ParseResult<T>(
    bool Success,
    T? Value,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings);

/// <summary>Current immutable runtime connection state published by the orchestrator.</summary>
public sealed record ConnectionRuntimeStatus(
    ConnectionState State,
    ServerProfile? ActiveServer,
    CoreType? ActiveCore,
    ConnectionMode Mode,
    RoutingMode RoutingMode,
    DateTimeOffset? ConnectedAtUtc,
    string? StatusMessage,
    string? ErrorCode,
    string? PublicIp,
    bool KillSwitchActive);
