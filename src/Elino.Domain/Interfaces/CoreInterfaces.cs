using Elino.Domain.Entities;
using Elino.Domain.Enums;
using Elino.Domain.Models;

namespace Elino.Domain.Interfaces;

/// <summary>Protects and unprotects secret strings (credentials, keys, tokens) at rest.</summary>
public interface ISecretProtector
{
    string Protect(string plaintext);
    string Unprotect(string protectedBase64);
    string ProtectWithPassphrase(string plaintext, string passphrase);
    string UnprotectWithPassphrase(string encodedPayload, string passphrase);
}

/// <summary>Redacts credentials, UUIDs, private keys, and sensitive URLs from logs and diagnostic exports.</summary>
public interface ILogRedactor
{
    string Redact(string input);
}

/// <summary>Abstraction for an external verified networking core binary (Xray-core or sing-box).</summary>
public interface INetworkingCore : IAsyncDisposable
{
    CoreType CoreType { get; }
    string DisplayName { get; }
    string ExecutableName { get; }
    bool IsRunning { get; }
    int? ProcessId { get; }

    event EventHandler<string>? LogReceived;
    event EventHandler<int?>? ExitedUnexpectedly;

    CoreCompatibilityResult ValidateCompatibility(ServerProfile server, ConnectionMode mode, DnsSettings dns);
    string GenerateConfigJson(
        ServerProfile server,
        AppSettings settings,
        DnsSettings dns,
        IReadOnlyList<RoutingRule> rules,
        RoutingMode routingMode,
        ConnectionMode connectionMode,
        string? apiSecret = null);

    Task<(bool Valid, string Output)> ValidateConfigAsync(string configPath, CancellationToken ct = default);
    Task StartAsync(string configPath, string workingDirectory, CancellationToken ct = default);
    Task StopAsync(CancellationToken ct = default);
    Task<string?> DetectVersionAsync(CancellationToken ct = default);
    Task<TrafficSnapshot?> QueryTrafficAsync(int apiPort, string? apiSecret, CancellationToken ct = default);
    Task<IReadOnlyList<ActiveConnectionInfo>> QueryActiveConnectionsAsync(int apiPort, string? apiSecret, CancellationToken ct = default);
    Task<bool> CloseActiveConnectionAsync(int apiPort, string? apiSecret, string connectionId, CancellationToken ct = default);
}

/// <summary>Orchestrates core binary discovery, selection, checksum verification, updates, and rollback.</summary>
public interface ICoreManager
{
    INetworkingCore ResolveCore(ServerProfile server, CoreType preferredCore, ConnectionMode mode, DnsSettings dns);
    IReadOnlyList<INetworkingCore> GetAllAdapters();
    Task<IReadOnlyList<CoreVersionInfo>> GetInstalledCoresInfoAsync(CancellationToken ct = default);
    Task<CoreVersionInfo> InstallOrUpdateCoreAsync(
        CoreType coreType,
        string? targetVersion = null,
        IProgress<double>? progress = null,
        CancellationToken ct = default);
    Task<bool> RollbackCoreAsync(CoreType coreType, CancellationToken ct = default);
    Task<bool> VerifyCoreBinaryAsync(CoreType coreType, CancellationToken ct = default);
    string GetCoreDirectory(CoreType coreType);
    string ResolveExecutablePath(CoreType coreType)
        => Path.Combine(GetCoreDirectory(coreType), coreType == CoreType.SingBox ? "sing-box.exe" : "xray.exe");
}

/// <summary>Manages the connection state machine, core lifecycle, proxy/TUN, kill switch, and failover.</summary>
public interface IConnectionOrchestrator
{
    ConnectionRuntimeStatus CurrentStatus { get; }
    event EventHandler<ConnectionRuntimeStatus>? StatusChanged;
    event EventHandler<TrafficSnapshot>? TrafficUpdated;
    event EventHandler<LogEntry>? LogAdded;

    Task ConnectAsync(ServerProfile server, ConnectionMode? modeOverride = null, CancellationToken ct = default);
    Task DisconnectAsync(CancellationToken ct = default);
    Task ReconnectAsync(CancellationToken ct = default);
    Task SwitchModeAsync(ConnectionMode mode, CancellationToken ct = default);
    Task SwitchRoutingModeAsync(RoutingMode routingMode, CancellationToken ct = default);
    Task<string?> CheckPublicIpAsync(CancellationToken ct = default);
    Task<IReadOnlyList<ActiveConnectionInfo>> GetActiveConnectionsAsync(CancellationToken ct = default);
    Task<bool> CloseConnectionAsync(string connectionId, CancellationToken ct = default);
    Task RecoverOrphanedNetworkStateAsync(CancellationToken ct = default);
}

public interface IServerUriParser
{
    ParseResult<ServerProfile> ParseUri(string uri);
    IReadOnlyList<ParseResult<ServerProfile>> ParseMultiple(string content);
    string ToShareUri(ServerProfile server);
}

public interface ISubscriptionParser
{
    ParseResult<IReadOnlyList<ServerProfile>> ParsePayload(string rawContent, string? sourceFormatHint = null);
}

public interface ISystemProxyManager
{
    Task<bool> IsEnabledAsync(CancellationToken ct = default);
    Task ApplyAsync(string host, int httpPort, int socksPort, string bypassList, CancellationToken ct = default);
    Task RestoreAsync(CancellationToken ct = default);
    Task<bool> HasPendingRollbackSnapshotAsync(CancellationToken ct = default);
}

public interface IKillSwitchManager
{
    bool IsActive { get; }
    Task EnableAsync(string? allowedRemoteIp, int? allowedPort, int? localCorePid, CancellationToken ct = default);
    Task DisableAsync(CancellationToken ct = default);
    Task<bool> RecoverAsync(CancellationToken ct = default);
}

public interface ILatencyTester
{
    Task<LatencyTestResult> TestTcpAsync(ServerProfile server, int timeoutMs, CancellationToken ct = default);
    Task<LatencyTestResult> TestHttpProxyAsync(
        ServerProfile server,
        string testUrl,
        int timeoutMs,
        CancellationToken ct = default);
    Task<IReadOnlyList<LatencyTestResult>> TestBatchAsync(
        IReadOnlyList<ServerProfile> servers,
        LatencyCheckType checkType,
        string testUrl,
        int concurrency,
        int timeoutMs,
        IProgress<LatencyTestResult>? progress = null,
        CancellationToken ct = default);
}
