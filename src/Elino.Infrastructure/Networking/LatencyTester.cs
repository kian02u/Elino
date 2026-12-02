using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Elino.Domain.Entities;
using Elino.Domain.Enums;
using Elino.Domain.Interfaces;
using Elino.Domain.Models;
using Elino.Infrastructure.Persistence;

namespace Elino.Infrastructure.Networking;

/// <summary>
/// Measures direct TCP handshake latency and real proxied HTTP round-trip latency
/// using bounded concurrency and cancellation support.
/// </summary>
public sealed class LatencyTester(ICoreManager coreManager, AppPaths paths) : ILatencyTester
{
    public async Task<LatencyTestResult> TestTcpAsync(ServerProfile server, int timeoutMs, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(Math.Clamp(timeoutMs, 500, 30_000));

            using var tcp = new TcpClient();
            await tcp.ConnectAsync(server.Address, server.Port, cts.Token);
            sw.Stop();
            return new LatencyTestResult(server.Id, LatencyCheckType.Tcp, true, (int)Math.Max(1, sw.ElapsedMilliseconds), null, DateTimeOffset.UtcNow);
        }
        catch (Exception ex)
        {
            return new LatencyTestResult(server.Id, LatencyCheckType.Tcp, false, null, ex.Message, DateTimeOffset.UtcNow);
        }
    }

    public async Task<LatencyTestResult> TestHttpProxyAsync(
        ServerProfile server,
        string testUrl,
        int timeoutMs,
        CancellationToken ct = default)
    {
        var socksPort = GetFreeLoopbackPort();
        var httpPort = GetFreeLoopbackPort();
        var apiPort = GetFreeLoopbackPort();

        var dns = new DnsSettings { Mode = DnsMode.Custom, PrimaryDns = "1.1.1.1" };
        var core = coreManager.ResolveCore(server, CoreType.Auto, ConnectionMode.ManualProxy, dns);
        var tempConfigDir = Path.Combine(paths.RuntimeDirectory, $"probe-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempConfigDir);
        var configPath = Path.Combine(tempConfigDir, "probe.json");

        try
        {
            var verified = await coreManager.VerifyCoreBinaryAsync(core.CoreType, ct);
            if (!verified)
            {
                return new LatencyTestResult(server.Id, LatencyCheckType.HttpProxy, false, null, $"{core.DisplayName} binary unavailable.", DateTimeOffset.UtcNow);
            }

            var probeSettings = new AppSettings
            {
                ListenAddress = "127.0.0.1",
                SocksPort = socksPort,
                HttpPort = httpPort,
                CoreApiPort = apiPort
            };

            var json = core.GenerateConfigJson(server, probeSettings, dns, [], RoutingMode.Global, ConnectionMode.ManualProxy);
            await File.WriteAllTextAsync(configPath, json, ct);

            // Spawn isolated probe process using CoreManager's resolved core path
            var exe = coreManager.ResolveExecutablePath(core.CoreType);
            if (!File.Exists(exe))
            {
                return new LatencyTestResult(server.Id, LatencyCheckType.HttpProxy, false, null, "Core binary missing.", DateTimeOffset.UtcNow);
            }

            var coreDir = Path.GetDirectoryName(exe)!;
            var psi = new ProcessStartInfo(exe, $"run -c \"{configPath}\"")
            {
                WorkingDirectory = coreDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            if (core.CoreType == CoreType.Xray)
            {
                psi.Environment["XRAY_LOCATION_ASSET"] = coreDir;
            }

            using var proc = Process.Start(psi);

            if (proc is null)
            {
                return new LatencyTestResult(server.Id, LatencyCheckType.HttpProxy, false, null, "Failed to start probe process.", DateTimeOffset.UtcNow);
            }

            try
            {
                await WaitForLoopbackPortAsync(httpPort, TimeSpan.FromSeconds(3), proc, ct);

                using var handler = new SocketsHttpHandler
                {
                    Proxy = new WebProxy($"http://127.0.0.1:{httpPort}"),
                    UseProxy = true
                };
                using var client = new HttpClient(handler)
                {
                    Timeout = TimeSpan.FromMilliseconds(Math.Clamp(timeoutMs, 1000, 30_000))
                };

                var sw = Stopwatch.StartNew();
                using var resp = await client.GetAsync(testUrl, HttpCompletionOption.ResponseHeadersRead, ct);
                sw.Stop();
                var ok = (int)resp.StatusCode is >= 200 and < 400;
                return new LatencyTestResult(
                    server.Id,
                    LatencyCheckType.HttpProxy,
                    ok,
                    ok ? (int)Math.Max(1, sw.ElapsedMilliseconds) : null,
                    ok ? null : $"HTTP {(int)resp.StatusCode}",
                    DateTimeOffset.UtcNow);
            }
            finally
            {
                if (!proc.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                }
            }
        }
        catch (Exception ex)
        {
            return new LatencyTestResult(server.Id, LatencyCheckType.HttpProxy, false, null, ex.Message, DateTimeOffset.UtcNow);
        }
        finally
        {
            try { Directory.Delete(tempConfigDir, recursive: true); } catch { /* ignore */ }
        }
    }

    public async Task<IReadOnlyList<LatencyTestResult>> TestBatchAsync(
        IReadOnlyList<ServerProfile> servers,
        LatencyCheckType checkType,
        string testUrl,
        int concurrency,
        int timeoutMs,
        IProgress<LatencyTestResult>? progress = null,
        CancellationToken ct = default)
    {
        var bounded = Math.Clamp(concurrency, 1, 32);
        using var sem = new SemaphoreSlim(bounded, bounded);
        var results = new System.Collections.Concurrent.ConcurrentBag<LatencyTestResult>();

        var tasks = servers.Select(async server =>
        {
            await sem.WaitAsync(ct);
            try
            {
                var res = checkType == LatencyCheckType.Tcp
                    ? await TestTcpAsync(server, timeoutMs, ct)
                    : await TestHttpProxyAsync(server, testUrl, timeoutMs, ct);
                results.Add(res);
                progress?.Report(res);
            }
            finally
            {
                sem.Release();
            }
        });

        await Task.WhenAll(tasks);
        return [.. results];
    }

    private static int GetFreeLoopbackPort()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private static async Task WaitForLoopbackPortAsync(int port, TimeSpan timeout, Process proc, CancellationToken ct)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline && !ct.IsCancellationRequested)
        {
            if (proc.HasExited)
            {
                var err = await proc.StandardError.ReadToEndAsync(ct);
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(err)
                    ? $"Core probe exited early with code {proc.ExitCode}."
                    : err.Trim());
            }

            try
            {
                using var c = new TcpClient();
                await c.ConnectAsync(IPAddress.Loopback, port, ct);
                return;
            }
            catch
            {
                await Task.Delay(80, ct);
            }
        }
    }
}
