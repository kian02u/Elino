using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Principal;
using System.Text;
using Elino.Domain.Enums;
using Elino.Domain.Interfaces;
using Elino.Domain.Models;
using Elino.Infrastructure.Persistence;

namespace Elino.Infrastructure.Diagnostics;

/// <summary>
/// Executes live network, core, proxy, privilege, DNS, and database health diagnostics
/// and produces sanitized diagnostic bundles.
/// </summary>
public sealed class DiagnosticsService(
    ICoreManager coreManager,
    ISettingsStore settingsStore,
    ISystemProxyManager systemProxy,
    IKillSwitchManager killSwitch,
    IDatabaseMaintenanceService dbMaintenance,
    IConnectionOrchestrator orchestrator,
    ILogRedactor redactor,
    AppPaths paths) : IDiagnosticsService
{
    public async Task<IReadOnlyList<DiagnosticCheckResult>> RunDiagnosticsAsync(CancellationToken ct = default)
    {
        var results = new List<DiagnosticCheckResult>();
        var settings = await settingsStore.GetAppSettingsAsync(ct);
        var dns = await settingsStore.GetDnsSettingsAsync(ct);

        // 1. Database integrity
        var dbOk = await dbMaintenance.VerifyIntegrityAsync(ct);
        results.Add(new DiagnosticCheckResult(
            "Storage",
            "SQLite Integrity",
            dbOk,
            dbOk ? "SQLite database integrity check passed." : "SQLite integrity check failed.",
            paths.DatabasePath,
            dbOk ? null : "Restart Elino to trigger automatic database recovery or restore from backup."));

        // 2. Core binaries & checksums
        var cores = await coreManager.GetInstalledCoresInfoAsync(ct);
        foreach (var c in cores)
        {
            results.Add(new DiagnosticCheckResult(
                "Cores",
                $"{c.Name} Binary",
                c.IsInstalled && c.ChecksumVerified,
                c.IsInstalled
                    ? (c.ChecksumVerified ? $"Installed ({c.InstalledVersion ?? "detected"}) & verified." : "Installed but SHA-256 verification missing/mismatch.")
                    : "Not installed.",
                c.ExecutablePath ?? "Missing",
                c.IsInstalled ? null : "Install core from the Core Management page."));
        }

        // 3. Port availability (when disconnected)
        if (orchestrator.CurrentStatus.State == ConnectionState.Disconnected)
        {
            foreach (var (name, port) in new[] { ("SOCKS5", settings.SocksPort), ("HTTP", settings.HttpPort), ("API", settings.CoreApiPort) })
            {
                var free = IsPortFree(port);
                results.Add(new DiagnosticCheckResult(
                    "Ports",
                    $"{name} Port ({port})",
                    free,
                    free ? $"Loopback port {port} is available." : $"Port {port} is already bound by another process.",
                    null,
                    free ? null : "Assign an unused local port in General Settings."));
            }
        }

        // 4. Windows System Proxy & Kill Switch state
        var proxyEnabled = await systemProxy.IsEnabledAsync(ct);
        var hasPendingRollback = await systemProxy.HasPendingRollbackSnapshotAsync(ct);
        var proxyConsistent = orchestrator.CurrentStatus.State == ConnectionState.Connected || !hasPendingRollback;
        results.Add(new DiagnosticCheckResult(
            "Windows",
            "System Proxy & Rollback",
            proxyConsistent,
            proxyEnabled ? "Windows system proxy is currently active." : "Windows system proxy is disabled.",
            hasPendingRollback ? "Rollback snapshot present." : "Clean state.",
            proxyConsistent ? null : "Use Restore System Proxy to clean stale registry entries."));

        results.Add(new DiagnosticCheckResult(
            "Security",
            "Kill Switch Firewall",
            true,
            killSwitch.IsActive ? "Kill Switch firewall rules are active." : "Kill Switch is inactive (unblocked).",
            null,
            null));

        // 5. Privilege & TUN helper availability
        var isAdmin = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
        var helperExists = File.Exists(Path.Combine(AppContext.BaseDirectory, "Elino.PrivilegedHelper.exe"));
        results.Add(new DiagnosticCheckResult(
            "Privileges",
            "Least-Privilege & TUN Helper",
            isAdmin || helperExists,
            isAdmin ? "Running elevated (TUN supported directly)." : (helperExists ? "Unprivileged GUI + Elino.PrivilegedHelper available for on-demand TUN." : "Unprivileged GUI; Elino.PrivilegedHelper.exe missing."),
            null,
            helperExists ? null : "Reinstall or verify Elino.PrivilegedHelper.exe next to Elino.exe."));

        // 6. DNS resolution & leak readiness
        var dnsWatch = await CheckDnsResolutionAsync(dns, ct);
        results.Add(dnsWatch);

        // 7. Network interface check
        var hasNet = NetworkInterface.GetIsNetworkAvailable();
        results.Add(new DiagnosticCheckResult(
            "Network",
            "Network Adapter Connectivity",
            hasNet,
            hasNet ? "Active network interface detected." : "No active network interface detected.",
            null,
            hasNet ? null : "Check Ethernet/Wi-Fi adapter connection."));

        return results;
    }

    public async Task<string> ExportSanitizedReportAsync(string outputPath, CancellationToken ct = default)
    {
        var checks = await RunDiagnosticsAsync(ct);
        var sb = new StringBuilder();
        sb.AppendLine("=== ELINO SANITIZED DIAGNOSTIC REPORT ===");
        sb.AppendLine($"Generated (UTC): {DateTimeOffset.UtcNow:O}");
        sb.AppendLine($"OS: {Environment.OSVersion}");
        sb.AppendLine($"Runtime: {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}");
        sb.AppendLine($"Connection State: {orchestrator.CurrentStatus.State} ({orchestrator.CurrentStatus.Mode} / {orchestrator.CurrentStatus.RoutingMode})");
        sb.AppendLine();
        sb.AppendLine("--- DIAGNOSTIC CHECKS ---");
        foreach (var c in checks)
        {
            sb.AppendLine($"[{(c.Passed ? "PASS" : "FAIL")}] {c.Category} :: {c.CheckName} => {c.Summary}");
            if (!string.IsNullOrWhiteSpace(c.Details))
            {
                sb.AppendLine($"       Details: {redactor.Redact(c.Details)}");
            }
        }

        sb.AppendLine();
        sb.AppendLine("--- RECENT LOG TAIL (REDACTED) ---");
        if (Directory.Exists(paths.LogsDirectory))
        {
            var latestLog = Directory.EnumerateFiles(paths.LogsDirectory, "*.log")
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();

            if (latestLog is not null)
            {
                await using var fs = new FileStream(latestLog, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(fs);
                var allLines = (await reader.ReadToEndAsync(ct)).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
                foreach (var line in allLines.TakeLast(150))
                {
                    sb.AppendLine(redactor.Redact(line));
                }
            }
        }

        var finalReport = redactor.Redact(sb.ToString());
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        await File.WriteAllTextAsync(outputPath, finalReport, ct);
        return outputPath;
    }

    private async Task<DiagnosticCheckResult> CheckDnsResolutionAsync(Elino.Domain.Entities.DnsSettings dns, CancellationToken ct)
    {
        try
        {
            var addrs = await Dns.GetHostAddressesAsync("cloudflare.com", ct);
            var ok = addrs.Length > 0;
            var isTunEncryptedDns = orchestrator.CurrentStatus.State == ConnectionState.Connected &&
                                    orchestrator.CurrentStatus.Mode == ConnectionMode.Tun &&
                                    dns.DnsLeakMitigation &&
                                    dns.Mode is DnsMode.DoH or DnsMode.DoT or DnsMode.FakeIp;

            var summary = isTunEncryptedDns
                ? $"DNS resolved ({addrs.Length} IPs); encrypted TUN DNS hijack active ({dns.Mode})."
                : $"DNS resolved ({addrs.Length} IPs). {(orchestrator.CurrentStatus.Mode != ConnectionMode.Tun ? "System Proxy mode relies on apps respecting proxy DNS." : "Enable DoH/DoT + DNS Leak Mitigation for stricter protection.")}";

            return new DiagnosticCheckResult("DNS", "DNS Resolution & Leak Posture", ok, summary, null, null);
        }
        catch (Exception ex)
        {
            return new DiagnosticCheckResult("DNS", "DNS Resolution & Leak Posture", false, $"DNS lookup failed: {ex.Message}", null, "Verify Primary/DoH DNS settings.");
        }
    }

    private static bool IsPortFree(int port)
    {
        try
        {
            using var l = new TcpListener(IPAddress.Loopback, port);
            l.Start();
            l.Stop();
            return true;
        }
        catch
        {
            return false;
        }
    }
}
