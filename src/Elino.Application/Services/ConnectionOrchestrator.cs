using System.Net;
using System.Net.Sockets;
using Elino.Application.Validation;
using Elino.Domain.Entities;
using Elino.Domain.Enums;
using Elino.Domain.Interfaces;
using Elino.Domain.Models;
using Microsoft.Extensions.Logging;

namespace Elino.Application.Services;

/// <summary>
/// Serialized connection state machine controlling networking cores, system proxy,
/// kill switch, traffic polling, crash detection, automatic reconnect, and failover.
/// </summary>
public sealed class ConnectionOrchestrator : IConnectionOrchestrator, IAsyncDisposable
{
    private readonly ICoreManager _coreManager;
    private readonly ISettingsStore _settingsStore;
    private readonly IServerRepository _serverRepo;
    private readonly IRoutingRepository _routingRepo;
    private readonly ITrafficRepository _trafficRepo;
    private readonly ISystemProxyManager _systemProxy;
    private readonly IKillSwitchManager _killSwitch;
    private readonly ILogRedactor _redactor;
    private readonly ILogger<ConnectionOrchestrator> _logger;
    private readonly string _runtimeConfigDir;

    private readonly SemaphoreSlim _transitionGate = new(1, 1);
    private CancellationTokenSource? _sessionCts;
    private Task? _monitorTask;
    private INetworkingCore? _activeCore;
    private string? _activeApiSecret;
    private int _activeApiPort;
    private long _lastSessionUpBytes;
    private long _lastSessionDownBytes;
    private DateTimeOffset _lastPollTime;
    private bool _intentionalStop;
    private int _consecutiveFailures;

    public ConnectionRuntimeStatus CurrentStatus { get; private set; } = new(
        ConnectionState.Disconnected,
        null,
        null,
        ConnectionMode.SystemProxy,
        RoutingMode.RuleBased,
        null,
        "Ready",
        null,
        null,
        false);

    public event EventHandler<ConnectionRuntimeStatus>? StatusChanged;
    public event EventHandler<TrafficSnapshot>? TrafficUpdated;
    public event EventHandler<LogEntry>? LogAdded;

    public ConnectionOrchestrator(
        ICoreManager coreManager,
        ISettingsStore settingsStore,
        IServerRepository serverRepo,
        IRoutingRepository routingRepo,
        ITrafficRepository trafficRepo,
        ISystemProxyManager systemProxy,
        IKillSwitchManager killSwitch,
        ILogRedactor redactor,
        ILogger<ConnectionOrchestrator> logger,
        string? runtimeConfigDir = null)
    {
        _coreManager = coreManager;
        _settingsStore = settingsStore;
        _serverRepo = serverRepo;
        _routingRepo = routingRepo;
        _trafficRepo = trafficRepo;
        _systemProxy = systemProxy;
        _killSwitch = killSwitch;
        _redactor = redactor;
        _logger = logger;
        _runtimeConfigDir = runtimeConfigDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Elino",
            "runtime");
    }

    public async Task ConnectAsync(ServerProfile server, ConnectionMode? modeOverride = null, CancellationToken ct = default)
    {
        await _transitionGate.WaitAsync(ct);
        try
        {
            await ConnectInternalAsync(server, modeOverride, isReconnect: false, ct);
        }
        finally
        {
            _transitionGate.Release();
        }
    }

    public async Task DisconnectAsync(CancellationToken ct = default)
    {
        await _transitionGate.WaitAsync(ct);
        try
        {
            await DisconnectInternalAsync(ct);
        }
        finally
        {
            _transitionGate.Release();
        }
    }

    public async Task ReconnectAsync(CancellationToken ct = default)
    {
        await _transitionGate.WaitAsync(ct);
        try
        {
            var server = CurrentStatus.ActiveServer;
            if (server is null)
            {
                var settings = await _settingsStore.GetAppSettingsAsync(ct);
                if (settings.LastSelectedServerId.HasValue)
                {
                    server = await _serverRepo.GetByIdAsync(settings.LastSelectedServerId.Value, ct);
                }
            }

            if (server is null)
            {
                EmitStatus(CurrentStatus with
                {
                    State = ConnectionState.Error,
                    StatusMessage = "No server selected for reconnection.",
                    ErrorCode = "NO_SERVER"
                });
                return;
            }

            await ConnectInternalAsync(server, CurrentStatus.Mode, isReconnect: true, ct);
        }
        finally
        {
            _transitionGate.Release();
        }
    }

    public async Task SwitchModeAsync(ConnectionMode mode, CancellationToken ct = default)
    {
        await _transitionGate.WaitAsync(ct);
        try
        {
            var settings = await _settingsStore.GetAppSettingsAsync(ct);
            settings.DefaultConnectionMode = mode;
            await _settingsStore.SaveAppSettingsAsync(settings, ct);

            if (CurrentStatus.State == ConnectionState.Connected && CurrentStatus.ActiveServer is not null)
            {
                await ConnectInternalAsync(CurrentStatus.ActiveServer, mode, isReconnect: true, ct);
            }
            else
            {
                EmitStatus(CurrentStatus with { Mode = mode });
            }
        }
        finally
        {
            _transitionGate.Release();
        }
    }

    public async Task SwitchRoutingModeAsync(RoutingMode routingMode, CancellationToken ct = default)
    {
        await _transitionGate.WaitAsync(ct);
        try
        {
            var settings = await _settingsStore.GetAppSettingsAsync(ct);
            settings.DefaultRoutingMode = routingMode;
            await _settingsStore.SaveAppSettingsAsync(settings, ct);

            if (CurrentStatus.State == ConnectionState.Connected && CurrentStatus.ActiveServer is not null)
            {
                await ConnectInternalAsync(CurrentStatus.ActiveServer, CurrentStatus.Mode, isReconnect: true, ct);
            }
            else
            {
                EmitStatus(CurrentStatus with { RoutingMode = routingMode });
            }
        }
        finally
        {
            _transitionGate.Release();
        }
    }

    public async Task<string?> CheckPublicIpAsync(CancellationToken ct = default)
    {
        var settings = await _settingsStore.GetAppSettingsAsync(ct);
        if (!settings.PublicIpCheckAuthorized)
        {
            return null;
        }

        using var handler = new SocketsHttpHandler();
        if (CurrentStatus.State == ConnectionState.Connected && CurrentStatus.Mode != ConnectionMode.Tun)
        {
            handler.Proxy = new WebProxy($"http://{settings.ListenAddress}:{settings.HttpPort}");
            handler.UseProxy = true;
        }

        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(8) };
        var ip = (await client.GetStringAsync(settings.PublicIpEndpoint, ct)).Trim();
        if (IPAddress.TryParse(ip, out _))
        {
            EmitStatus(CurrentStatus with { PublicIp = ip });
            return ip;
        }

        return null;
    }

    public async Task<IReadOnlyList<ActiveConnectionInfo>> GetActiveConnectionsAsync(CancellationToken ct = default)
    {
        if (_activeCore is null || !_activeCore.IsRunning)
        {
            return [];
        }

        return await _activeCore.QueryActiveConnectionsAsync(_activeApiPort, _activeApiSecret, ct);
    }

    public async Task<bool> CloseConnectionAsync(string connectionId, CancellationToken ct = default)
    {
        if (_activeCore is null || !_activeCore.IsRunning)
        {
            return false;
        }

        return await _activeCore.CloseActiveConnectionAsync(_activeApiPort, _activeApiSecret, connectionId, ct);
    }

    public async Task RecoverOrphanedNetworkStateAsync(CancellationToken ct = default)
    {
        if (await _systemProxy.HasPendingRollbackSnapshotAsync(ct))
        {
            _logger.LogWarning("Detected uncleaned Elino system proxy snapshot from an abnormal exit. Restoring previous proxy settings.");
            await _systemProxy.RestoreAsync(ct);
        }

        await _killSwitch.RecoverAsync(ct);
    }

    private async Task ConnectInternalAsync(
        ServerProfile server,
        ConnectionMode? modeOverride,
        bool isReconnect,
        CancellationToken ct)
    {
        var settings = await _settingsStore.GetAppSettingsAsync(ct);
        var dns = await _settingsStore.GetDnsSettingsAsync(ct);
        var rules = await _routingRepo.GetRulesAsync(ct);

        var mode = modeOverride ?? settings.DefaultConnectionMode;
        var routingMode = settings.DefaultRoutingMode;

        // Validate settings & profile first
        var profileErrors = ServerProfileValidator.Validate(server);
        if (profileErrors.Count > 0)
        {
            var msg = string.Join(" ", profileErrors);
            EmitError(server, mode, routingMode, "INVALID_CONFIG", msg);
            throw new InvalidOperationException(msg);
        }

        var settingsErrors = ServerProfileValidator.ValidateSettings(settings);
        if (settingsErrors.Count > 0)
        {
            var msg = string.Join(" ", settingsErrors);
            EmitError(server, mode, routingMode, "INVALID_SETTINGS", msg);
            throw new InvalidOperationException(msg);
        }

        // Stop any running session cleanly before starting new one
        await TeardownCoreAndProxyAsync(keepKillSwitch: settings.KillSwitchEnabled && isReconnect, ct);

        EmitStatus(new ConnectionRuntimeStatus(
            isReconnect ? ConnectionState.Reconnecting : ConnectionState.Connecting,
            server,
            null,
            mode,
            routingMode,
            null,
            isReconnect ? "Reconnecting..." : $"Starting core for {server.Name}...",
            null,
            null,
            _killSwitch.IsActive));

        // Resolve and verify core
        var core = _coreManager.ResolveCore(server, settings.PreferredCore, mode, dns);
        var compat = core.ValidateCompatibility(server, mode, dns);
        if (!compat.IsSupported)
        {
            var msg = string.Join(" ", compat.Errors);
            EmitError(server, mode, routingMode, "INCOMPATIBLE_CORE", msg);
            throw new InvalidOperationException(msg);
        }

        foreach (var warn in compat.Warnings)
        {
            PublishLog("WARN", "Core", warn);
        }

        var verified = await _coreManager.VerifyCoreBinaryAsync(core.CoreType, ct);
        if (!verified)
        {
            var msg = $"{core.DisplayName} binary is missing or failed integrity verification. Install or verify it in Core Management.";
            EmitError(server, mode, routingMode, "MISSING_OR_CORRUPT_CORE", msg);
            throw new InvalidOperationException(msg);
        }

        // Check port availability before launching core
        EnsurePortsAvailable(settings, mode);

        // Generate atomic config file with restricted local directory
        Directory.CreateDirectory(_runtimeConfigDir);
        var apiSecret = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
        var configJson = core.GenerateConfigJson(server, settings, dns, rules, routingMode, mode, apiSecret);
        var configPath = Path.Combine(_runtimeConfigDir, $"active-{core.CoreType.ToString().ToLowerInvariant()}.json");
        var tempConfigPath = configPath + ".tmp";
        await File.WriteAllTextAsync(tempConfigPath, configJson, ct);
        File.Move(tempConfigPath, configPath, overwrite: true);

        var (valid, validationOutput) = await core.ValidateConfigAsync(configPath, ct);
        if (!valid)
        {
            var redacted = _redactor.Redact(validationOutput);
            EmitError(server, mode, routingMode, "CORE_CONFIG_INVALID", $"Core rejected configuration: {redacted}");
            throw new InvalidOperationException(redacted);
        }

        _intentionalStop = false;
        _activeCore = core;
        _activeApiSecret = apiSecret;
        _activeApiPort = settings.CoreApiPort;
        _lastSessionUpBytes = 0;
        _lastSessionDownBytes = 0;
        _lastPollTime = DateTimeOffset.UtcNow;

        core.LogReceived += OnCoreLogReceived;
        core.ExitedUnexpectedly += OnCoreExitedUnexpectedly;

        var coreExe = _coreManager.ResolveExecutablePath(core.CoreType);
        var coreDir = Path.GetDirectoryName(coreExe) ?? _coreManager.GetCoreDirectory(core.CoreType);
        await core.StartAsync(configPath, coreDir, ct);

        // Wait briefly for local proxy/TUN port readiness
        if (mode != ConnectionMode.Tun)
        {
            await WaitForPortReadyAsync(settings.ListenAddress, settings.SocksPort, TimeSpan.FromSeconds(5), core, ct);
        }

        if (mode == ConnectionMode.SystemProxy)
        {
            const string defaultBypass = "localhost;127.*;10.*;172.16.*;172.17.*;172.18.*;172.19.*;172.20.*;172.21.*;172.22.*;172.23.*;172.24.*;172.25.*;172.26.*;172.27.*;172.28.*;172.29.*;172.30.*;172.31.*;192.168.*;<local>";
            await _systemProxy.ApplyAsync(settings.ListenAddress, settings.HttpPort, settings.SocksPort, defaultBypass, ct);
        }

        if (settings.KillSwitchEnabled)
        {
            var resolvedIp = await ResolveFirstServerIpAsync(server.Address, ct);
            await _killSwitch.EnableAsync(resolvedIp, server.Port, core.ProcessId, ct);
        }

        _consecutiveFailures = 0;
        settings.LastSelectedServerId = server.Id;
        await _settingsStore.SaveAppSettingsAsync(settings, ct);

        var connectedAt = DateTimeOffset.UtcNow;
        EmitStatus(new ConnectionRuntimeStatus(
            ConnectionState.Connected,
            server,
            core.CoreType,
            mode,
            routingMode,
            connectedAt,
            $"Connected via {core.DisplayName} ({mode})",
            null,
            null,
            _killSwitch.IsActive));

        StartTrafficMonitoringLoop(server.Id, settings);
    }

    private async Task DisconnectInternalAsync(CancellationToken ct)
    {
        if (CurrentStatus.State == ConnectionState.Disconnected && _activeCore is null)
        {
            await _systemProxy.RestoreAsync(ct);
            await _killSwitch.DisableAsync(ct);
            return;
        }

        EmitStatus(CurrentStatus with
        {
            State = ConnectionState.Disconnecting,
            StatusMessage = "Disconnecting..."
        });

        await TeardownCoreAndProxyAsync(keepKillSwitch: false, ct);

        EmitStatus(new ConnectionRuntimeStatus(
            ConnectionState.Disconnected,
            CurrentStatus.ActiveServer,
            null,
            CurrentStatus.Mode,
            CurrentStatus.RoutingMode,
            null,
            "Disconnected",
            null,
            null,
            false));
    }

    private async Task TeardownCoreAndProxyAsync(bool keepKillSwitch, CancellationToken ct)
    {
        _intentionalStop = true;
        if (_sessionCts is not null)
        {
            await _sessionCts.CancelAsync();
            if (_monitorTask is not null)
            {
                try { await _monitorTask; } catch { /* expected */ }
            }
            _sessionCts.Dispose();
            _sessionCts = null;
            _monitorTask = null;
        }

        await _systemProxy.RestoreAsync(ct);

        if (!keepKillSwitch)
        {
            await _killSwitch.DisableAsync(ct);
        }

        if (_activeCore is not null)
        {
            _activeCore.LogReceived -= OnCoreLogReceived;
            _activeCore.ExitedUnexpectedly -= OnCoreExitedUnexpectedly;
            await _activeCore.StopAsync(ct);
            _activeCore = null;
        }

        TrafficUpdated?.Invoke(this, new TrafficSnapshot(DateTimeOffset.UtcNow, 0, 0, 0, 0, 0));
    }

    private void StartTrafficMonitoringLoop(Guid serverId, AppSettings settings)
    {
        _sessionCts = new CancellationTokenSource();
        var token = _sessionCts.Token;
        _monitorTask = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(1000, token);
                    if (_activeCore is null || !_activeCore.IsRunning)
                    {
                        continue;
                    }

                    var snap = await _activeCore.QueryTrafficAsync(_activeApiPort, _activeApiSecret, token);
                    if (snap is null)
                    {
                        continue;
                    }

                    var now = snap.TimestampUtc;
                    var elapsedSec = Math.Max(0.2, (now - _lastPollTime).TotalSeconds);
                    var deltaUp = Math.Max(0, snap.SessionUploadBytes - _lastSessionUpBytes);
                    var deltaDown = Math.Max(0, snap.SessionDownloadBytes - _lastSessionDownBytes);

                    var upSpeed = snap.UploadBytesPerSec > 0 ? snap.UploadBytesPerSec : (long)(deltaUp / elapsedSec);
                    var downSpeed = snap.DownloadBytesPerSec > 0 ? snap.DownloadBytesPerSec : (long)(deltaDown / elapsedSec);

                    _lastSessionUpBytes = snap.SessionUploadBytes;
                    _lastSessionDownBytes = snap.SessionDownloadBytes;
                    _lastPollTime = now;

                    var enriched = snap with
                    {
                        UploadBytesPerSec = upSpeed,
                        DownloadBytesPerSec = downSpeed
                    };
                    TrafficUpdated?.Invoke(this, enriched);

                    if (settings.TrafficHistoryEnabled && (deltaUp > 0 || deltaDown > 0))
                    {
                        await _trafficRepo.RecordSampleAsync(new TrafficSample
                        {
                            TimestampUtc = now,
                            ServerId = serverId,
                            UploadBytes = deltaUp,
                            DownloadBytes = deltaDown,
                            UploadSpeedBps = upSpeed,
                            DownloadSpeedBps = downSpeed
                        }, token);
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Traffic polling iteration error.");
                }
            }
        }, token);
    }

    private void OnCoreLogReceived(object? sender, string rawLine)
    {
        var sanitized = _redactor.Redact(rawLine);
        var level = sanitized.Contains("ERROR", StringComparison.OrdinalIgnoreCase) ||
                    sanitized.Contains("FATAL", StringComparison.OrdinalIgnoreCase)
            ? "ERROR"
            : sanitized.Contains("WARN", StringComparison.OrdinalIgnoreCase)
                ? "WARN"
                : "INFO";

        PublishLog(level, _activeCore?.DisplayName ?? "Core", sanitized);
    }

    private void OnCoreExitedUnexpectedly(object? sender, int? exitCode)
    {
        if (_intentionalStop)
        {
            return;
        }

        PublishLog("ERROR", "CoreWatchdog", $"Networking core exited unexpectedly with code {exitCode?.ToString() ?? "unknown"}.");
        _ = Task.Run(HandleUnexpectedCoreExitAsync);
    }

    private async Task HandleUnexpectedCoreExitAsync()
    {
        await _transitionGate.WaitAsync();
        try
        {
            if (_intentionalStop || CurrentStatus.State == ConnectionState.Disconnected)
            {
                return;
            }

            var settings = await _settingsStore.GetAppSettingsAsync();
            _consecutiveFailures++;

            if (!settings.AutoReconnectEnabled)
            {
                await TeardownCoreAndProxyAsync(keepKillSwitch: false, CancellationToken.None);
                EmitError(CurrentStatus.ActiveServer, CurrentStatus.Mode, CurrentStatus.RoutingMode, "CORE_CRASHED", "Networking core stopped unexpectedly.");
                return;
            }

            var targetServer = CurrentStatus.ActiveServer;
            if (SmartServerSelector.ShouldFailover(false, _consecutiveFailures, settings) && targetServer is not null)
            {
                var all = await _serverRepo.GetAllAsync();
                var candidate = SmartServerSelector.SelectBestCandidate(all, settings, targetServer.Id);
                if (candidate is not null)
                {
                    PublishLog("WARN", "Failover", $"Switching from '{targetServer.Name}' to fastest healthy alternative '{candidate.Name}'.");
                    targetServer = candidate;
                }
            }

            if (targetServer is null)
            {
                await TeardownCoreAndProxyAsync(keepKillSwitch: false, CancellationToken.None);
                return;
            }

            var delay = SmartServerSelector.ComputeBackoffDelay(_consecutiveFailures - 1);
            EmitStatus(CurrentStatus with
            {
                State = ConnectionState.Reconnecting,
                StatusMessage = $"Core stopped; reconnecting in {delay.TotalSeconds:0.0}s (attempt {_consecutiveFailures})..."
            });

            await Task.Delay(delay);
            if (!_intentionalStop)
            {
                await ConnectInternalAsync(targetServer, CurrentStatus.Mode, isReconnect: true, CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Automatic reconnect failed.");
            EmitError(CurrentStatus.ActiveServer, CurrentStatus.Mode, CurrentStatus.RoutingMode, "RECONNECT_FAILED", _redactor.Redact(ex.Message));
        }
        finally
        {
            _transitionGate.Release();
        }
    }

    private static void EnsurePortsAvailable(AppSettings settings, ConnectionMode mode)
    {
        var portsToCheck = mode == ConnectionMode.Tun
            ? new[] { ("Core API", settings.CoreApiPort) }
            : new[] { ("SOCKS", settings.SocksPort), ("HTTP", settings.HttpPort), ("Core API", settings.CoreApiPort) };

        foreach (var (name, port) in portsToCheck)
        {
            try
            {
                using var listener = new TcpListener(IPAddress.Loopback, port);
                listener.Start();
                listener.Stop();
            }
            catch (SocketException)
            {
                throw new InvalidOperationException($"{name} port {port} is already in use by another application. Change the port in General Settings.");
            }
        }
    }

    private static async Task WaitForPortReadyAsync(string host, int port, TimeSpan timeout, INetworkingCore core, CancellationToken ct)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline && !ct.IsCancellationRequested)
        {
            if (!core.IsRunning)
            {
                throw new InvalidOperationException($"{core.DisplayName} exited before opening local proxy port {port}. Check Logs for details.");
            }

            try
            {
                using var tcp = new TcpClient();
                await tcp.ConnectAsync(host, port, ct);
                return;
            }
            catch
            {
                await Task.Delay(120, ct);
            }
        }
    }

    private static async Task<string?> ResolveFirstServerIpAsync(string hostOrIp, CancellationToken ct)
    {
        if (IPAddress.TryParse(hostOrIp, out var ip))
        {
            return ip.ToString();
        }

        try
        {
            var addrs = await Dns.GetHostAddressesAsync(hostOrIp, ct);
            return addrs.FirstOrDefault()?.ToString();
        }
        catch
        {
            return null;
        }
    }

    private void EmitError(ServerProfile? server, ConnectionMode mode, RoutingMode routingMode, string code, string msg)
    {
        PublishLog("ERROR", "Connection", $"{code}: {msg}");
        EmitStatus(new ConnectionRuntimeStatus(
            ConnectionState.Error,
            server,
            null,
            mode,
            routingMode,
            null,
            msg,
            code,
            null,
            _killSwitch.IsActive));
    }

    private void EmitStatus(ConnectionRuntimeStatus status)
    {
        CurrentStatus = status;
        StatusChanged?.Invoke(this, status);
    }

    private void PublishLog(string level, string source, string msg)
    {
        var redacted = _redactor.Redact(msg);
        if (level == "ERROR") _logger.LogError("[{Source}] {Message}", source, redacted);
        else if (level == "WARN") _logger.LogWarning("[{Source}] {Message}", source, redacted);
        else _logger.LogInformation("[{Source}] {Message}", source, redacted);

        LogAdded?.Invoke(this, new LogEntry(DateTimeOffset.UtcNow, level, source, redacted));
    }

    public async ValueTask DisposeAsync()
    {
        await TeardownCoreAndProxyAsync(keepKillSwitch: false, CancellationToken.None);
        _transitionGate.Dispose();
    }
}
