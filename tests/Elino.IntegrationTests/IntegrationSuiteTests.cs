using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Elino.Application.Services;
using Elino.Domain.Entities;
using Elino.Domain.Enums;
using Elino.Domain.Interfaces;
using Elino.Domain.Models;
using Elino.Infrastructure.Networking;
using Elino.Infrastructure.Persistence;
using Elino.Infrastructure.Security;
using Elino.Infrastructure.Subscriptions;
using Elino.Infrastructure.Updates;
using Microsoft.Extensions.Logging.Abstractions;
using ProtocolType = Elino.Domain.Enums.ProtocolType;

namespace Elino.IntegrationTests;

public sealed class IntegrationSuiteTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"elino-int-{Guid.NewGuid():N}");

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_tempDir, recursive: true); } catch { /* ignore */ }
    }

    [Fact]
    public async Task DpapiAndPortableEncryption_ProtectAndRestoreSecrets()
    {
        var protector = new DpapiSecretProtector();
        const string secret = "vless-uuid-super-secret-value";

        var dpapiCipher = protector.Protect(secret);
        Assert.NotEqual(secret, dpapiCipher);
        Assert.Equal(secret, protector.Unprotect(dpapiCipher));

        var aesCipher = protector.ProtectWithPassphrase(secret, "StrongPass#2026");
        Assert.Equal(secret, protector.UnprotectWithPassphrase(aesCipher, "StrongPass#2026"));
        Assert.ThrowsAny<CryptographicException>(() => protector.UnprotectWithPassphrase(aesCipher, "WrongPass"));
    }

    [Fact]
    public async Task SqliteMigrationsBackupAndRestore_EndToEndWorks()
    {
        var paths = new AppPaths(Path.Combine(_tempDir, "src"));
        var protector = new DpapiSecretProtector();
        var db = new SqliteDatabaseContext(paths, NullLogger<SqliteDatabaseContext>.Instance);
        await db.InitializeAndMigrateAsync();
        Assert.True(await db.VerifyIntegrityAsync());

        var serverRepo = new SqliteServerRepository(db, protector);
        var subRepo = new SqliteSubscriptionRepository(db, protector);
        var routingRepo = new SqliteRoutingRepository(db);
        var settingsStore = new SqliteSettingsStore(db, paths);
        var themeRepo = new SqliteThemeRepository(db);

        var server = new ServerProfile
        {
            Name = "EncryptedNode",
            Protocol = ProtocolType.Vless,
            Address = "node.example.com",
            Port = 443,
            Uuid = "11111111-2222-3333-4444-555555555555"
        };
        await serverRepo.UpsertAsync(server);
        await routingRepo.SaveRulesAsync([new RoutingRule { Name = "DirectLocal", Priority = 1, Action = RoutingAction.Direct, IpCidrs = ["10.0.0.0/8"] }]);

        var backupSvc = new BackupService(serverRepo, subRepo, routingRepo, settingsStore, themeRepo, protector);
        var backupFile = Path.Combine(_tempDir, "test.elino-backup");
        await backupSvc.ExportBackupAsync(backupFile, BackupScope.All, "BackupPass123!");

        var preview = await backupSvc.PreviewBackupAsync(backupFile, "BackupPass123!");
        Assert.True(preview.IsEncrypted);
        Assert.Equal(1, preview.ServerCount);
        Assert.Equal(1, preview.RoutingRuleCount);

        // Restore into a completely fresh second DB
        var paths2 = new AppPaths(Path.Combine(_tempDir, "dst"));
        var db2 = new SqliteDatabaseContext(paths2, NullLogger<SqliteDatabaseContext>.Instance);
        await db2.InitializeAndMigrateAsync();
        var serverRepo2 = new SqliteServerRepository(db2, protector);
        var backupSvc2 = new BackupService(
            serverRepo2,
            new SqliteSubscriptionRepository(db2, protector),
            new SqliteRoutingRepository(db2),
            new SqliteSettingsStore(db2, paths2),
            new SqliteThemeRepository(db2),
            protector);

        await backupSvc2.RestoreBackupAsync(backupFile, BackupScope.All, "BackupPass123!");
        var restored = await serverRepo2.GetAllAsync();
        Assert.Single(restored);
        Assert.Equal("11111111-2222-3333-4444-555555555555", restored[0].Uuid);
    }

    [Fact]
    public async Task SubscriptionService_TransactionalUpdateAndFailurePreservation()
    {
        var paths = new AppPaths(Path.Combine(_tempDir, "sub"));
        var db = new SqliteDatabaseContext(paths, NullLogger<SqliteDatabaseContext>.Instance);
        await db.InitializeAndMigrateAsync();

        var protector = new DpapiSecretProtector();
        var serverRepo = new SqliteServerRepository(db, protector);
        var subRepo = new SqliteSubscriptionRepository(db, protector);

        var port = GetFreePort();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();

        var failMode = false;
        var cts = new CancellationTokenSource();
        var serverTask = Task.Run(async () =>
        {
            while (!cts.Token.IsCancellationRequested)
            {
                try
                {
                    var ctx = await listener.GetContextAsync();
                    if (failMode)
                    {
                        ctx.Response.StatusCode = 500;
                        ctx.Response.Close();
                        continue;
                    }

                    ctx.Response.Headers.Add("subscription-userinfo", "upload=100; download=200; total=1000; expire=1900000000");
                    var body = Convert.ToBase64String(Encoding.UTF8.GetBytes(
                        "trojan://p1@a.example.com:443#NodeA\ntrojan://p1@a.example.com:443#NodeA\nvless://11111111-2222-3333-4444-555555555555@b.example.com:443#NodeB"));
                    var bytes = Encoding.UTF8.GetBytes(body);
                    ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
                    ctx.Response.Close();
                }
                catch { break; }
            }
        });

        var sub = new Subscription { Name = "LocalTestSub", Url = $"http://127.0.0.1:{port}/sub" };
        await subRepo.UpsertAsync(sub);

        var svc = new SubscriptionService(subRepo, serverRepo, new SubscriptionParser(new ServerUriParser()), new LogRedactor(), NullLogger<SubscriptionService>.Instance);
        var okRec = await svc.RefreshAsync(sub.Id);
        Assert.True(okRec.Succeeded);
        Assert.Equal(2, okRec.ImportedCount);
        Assert.Equal(1, okRec.RemovedDuplicates);

        // Now simulate server failure -> last valid 2 servers MUST remain intact!
        failMode = true;
        var failRec = await svc.RefreshAsync(sub.Id);
        Assert.False(failRec.Succeeded);
        var savedServers = await serverRepo.GetAllAsync();
        Assert.Equal(2, savedServers.Count);

        cts.Cancel();
        listener.Stop();
    }

    [Fact]
    public async Task QrCodeService_RoundTripsShareUri()
    {
        const string uri = "vless://11111111-2222-3333-4444-555555555555@de.example.com:443?security=tls#QRTest";
        var png = QrCodeService.GeneratePngBytes(uri);
        var decoded = QrCodeService.DecodeFromBytes(png);
        Assert.Equal(uri, decoded);
    }

    [Fact]
    public async Task ConnectionOrchestrator_SerializesConcurrentConnectsAndRestoresProxy()
    {
        var paths = new AppPaths(Path.Combine(_tempDir, "orch"));
        var db = new SqliteDatabaseContext(paths, NullLogger<SqliteDatabaseContext>.Instance);
        await db.InitializeAndMigrateAsync();
        var protector = new DpapiSecretProtector();

        var socksPort = GetFreePort();
        var httpPort = GetFreePort();
        var apiPort = GetFreePort();
        var settingsStore = new SqliteSettingsStore(db, paths);
        await settingsStore.SaveAppSettingsAsync(new AppSettings { SocksPort = socksPort, HttpPort = httpPort, CoreApiPort = apiPort });

        var fakeCore = new FakeNetworkingCore(socksPort);
        var fakeProxy = new FakeSystemProxyManager();
        var fakeKill = new FakeKillSwitchManager();

        var orchestrator = new ConnectionOrchestrator(
            new FakeCoreManager(fakeCore),
            settingsStore,
            new SqliteServerRepository(db, protector),
            new SqliteRoutingRepository(db),
            new SqliteTrafficRepository(db),
            fakeProxy,
            fakeKill,
            new LogRedactor(),
            NullLogger<ConnectionOrchestrator>.Instance,
            paths.RuntimeDirectory);

        var server = new ServerProfile { Name = "TestNode", Protocol = ProtocolType.Vless, Address = "127.0.0.1", Port = 443, Uuid = Guid.NewGuid().ToString() };

        // Concurrent requests should serialize cleanly without exceptions
        await Task.WhenAll(orchestrator.ConnectAsync(server), orchestrator.ConnectAsync(server));
        Assert.Equal(ConnectionState.Connected, orchestrator.CurrentStatus.State);
        Assert.True(fakeProxy.Applied);

        await orchestrator.DisconnectAsync();
        Assert.Equal(ConnectionState.Disconnected, orchestrator.CurrentStatus.State);
        Assert.False(fakeProxy.Applied);
        Assert.True(fakeProxy.RestoredCount >= 1);
    }

    private static int GetFreePort()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var p = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return p;
    }

    private sealed class FakeCoreManager(INetworkingCore core) : ICoreManager
    {
        public INetworkingCore ResolveCore(ServerProfile server, CoreType preferredCore, ConnectionMode mode, DnsSettings dns) => core;
        public IReadOnlyList<INetworkingCore> GetAllAdapters() => [core];
        public Task<IReadOnlyList<CoreVersionInfo>> GetInstalledCoresInfoAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<CoreVersionInfo>>([]);
        public Task<CoreVersionInfo> InstallOrUpdateCoreAsync(CoreType coreType, string? targetVersion = null, IProgress<double>? progress = null, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<bool> RollbackCoreAsync(CoreType coreType, CancellationToken ct = default) => Task.FromResult(false);
        public Task<bool> VerifyCoreBinaryAsync(CoreType coreType, CancellationToken ct = default) => Task.FromResult(true);
        public string GetCoreDirectory(CoreType coreType) => Path.GetTempPath();
    }

    private sealed class FakeNetworkingCore(int socksPort) : INetworkingCore
    {
        private TcpListener? _listener;
        public CoreType CoreType => CoreType.Xray;
        public string DisplayName => "FakeXray";
        public string ExecutableName => "xray.exe";
        public bool IsRunning { get; private set; }
        public int? ProcessId => 9999;
        public event EventHandler<string>? LogReceived;
#pragma warning disable CS0067
        public event EventHandler<int?>? ExitedUnexpectedly;
#pragma warning restore CS0067

        public CoreCompatibilityResult ValidateCompatibility(ServerProfile server, ConnectionMode mode, DnsSettings dns) => new(CoreType.Xray, true, [], [], []);
        public string GenerateConfigJson(ServerProfile server, AppSettings settings, DnsSettings dns, IReadOnlyList<RoutingRule> rules, RoutingMode routingMode, ConnectionMode connectionMode, string? apiSecret = null) => "{}";
        public Task<(bool Valid, string Output)> ValidateConfigAsync(string configPath, CancellationToken ct = default) => Task.FromResult((true, "ok"));

        public Task StartAsync(string configPath, string workingDirectory, CancellationToken ct = default)
        {
            _listener = new TcpListener(IPAddress.Loopback, socksPort);
            _listener.Start();
            IsRunning = true;
            LogReceived?.Invoke(this, "Fake core started");
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken ct = default)
        {
            _listener?.Stop();
            _listener = null;
            IsRunning = false;
            return Task.CompletedTask;
        }

        public Task<string?> DetectVersionAsync(CancellationToken ct = default) => Task.FromResult<string?>("1.0.0");
        public Task<TrafficSnapshot?> QueryTrafficAsync(int apiPort, string? apiSecret, CancellationToken ct = default) => Task.FromResult<TrafficSnapshot?>(null);
        public Task<IReadOnlyList<ActiveConnectionInfo>> QueryActiveConnectionsAsync(int apiPort, string? apiSecret, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ActiveConnectionInfo>>([]);
        public Task<bool> CloseActiveConnectionAsync(int apiPort, string? apiSecret, string connectionId, CancellationToken ct = default) => Task.FromResult(false);
        public ValueTask DisposeAsync() { _listener?.Stop(); return ValueTask.CompletedTask; }
    }

    private sealed class FakeSystemProxyManager : ISystemProxyManager
    {
        public bool Applied { get; private set; }
        public int RestoredCount { get; private set; }
        public Task<bool> IsEnabledAsync(CancellationToken ct = default) => Task.FromResult(Applied);
        public Task ApplyAsync(string host, int httpPort, int socksPort, string bypassList, CancellationToken ct = default) { Applied = true; return Task.CompletedTask; }
        public Task RestoreAsync(CancellationToken ct = default) { Applied = false; RestoredCount++; return Task.CompletedTask; }
        public Task<bool> HasPendingRollbackSnapshotAsync(CancellationToken ct = default) => Task.FromResult(false);
    }

    private sealed class FakeKillSwitchManager : IKillSwitchManager
    {
        public bool IsActive { get; private set; }
        public Task EnableAsync(string? allowedRemoteIp, int? allowedPort, int? localCorePid, CancellationToken ct = default) { IsActive = true; return Task.CompletedTask; }
        public Task DisableAsync(CancellationToken ct = default) { IsActive = false; return Task.CompletedTask; }
        public Task<bool> RecoverAsync(CancellationToken ct = default) { IsActive = false; return Task.FromResult(true); }
    }
}
