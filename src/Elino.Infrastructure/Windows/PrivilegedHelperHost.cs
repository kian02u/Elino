using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;

namespace Elino.Infrastructure.Windows;

/// <summary>
/// Shared least-privilege elevation host invoked strictly for Windows Wintun TUN mode,
/// Windows Firewall Kill Switch rules, or emergency firewall recovery (<c>--recover</c>).
/// Compiled into both Elino.PrivilegedHelper and Elino.Infrastructure so standalone Elino.exe
/// also works without requiring a separate helper binary next to it.
/// </summary>
public static class PrivilegedHelperHost
{
    private const string FirewallRulePrefix = "ElinoKillSwitch_";

    private sealed record HelperRequest(
        string Action,
        string? ExecutablePath = null,
        string? ConfigPath = null,
        string? WorkingDirectory = null,
        string? AllowedRemoteIp = null,
        int? AllowedPort = null,
        string? CoreExePath = null);

    private sealed record HelperResponse(bool Success, int? Pid = null, string? Error = null);

    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Contains("--recover", StringComparer.OrdinalIgnoreCase))
        {
            await RemoveKillSwitchRulesAsync();
            return 0;
        }

        var pipeName = GetArgValue(args, "--pipe");
        var ownerSid = GetArgValue(args, "--owner-sid");
        var parentPidRaw = GetArgValue(args, "--parent-pid");

        if (string.IsNullOrWhiteSpace(pipeName))
        {
            Console.Error.WriteLine("Missing --pipe argument.");
            return 2;
        }

        Process? activeTunProcess = null;
        int.TryParse(parentPidRaw, out var parentPid);

        using var cts = new CancellationTokenSource();
        if (parentPid > 0)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    using var parent = Process.GetProcessById(parentPid);
                    await parent.WaitForExitAsync(cts.Token);
                }
                catch
                {
                    // Parent exited
                }
                finally
                {
                    await CleanupAsync(activeTunProcess);
                    cts.Cancel();
                }
            });
        }

        while (!cts.IsCancellationRequested)
        {
            try
            {
                using var server = CreateAuthorizedPipeServer(pipeName, ownerSid);
                await server.WaitForConnectionAsync(cts.Token);

                using var reader = new StreamReader(server, leaveOpen: true);
                using var writer = new StreamWriter(server, leaveOpen: true) { AutoFlush = true };

                var line = await reader.ReadLineAsync(cts.Token);
                if (string.IsNullOrWhiteSpace(line)) continue;

                var req = JsonSerializer.Deserialize<HelperRequest>(line);
                if (req is null)
                {
                    await writer.WriteLineAsync(JsonSerializer.Serialize(new HelperResponse(false, Error: "Invalid request.")));
                    continue;
                }

                switch (req.Action)
                {
                    case "start-tun":
                        StopActiveProcess(ref activeTunProcess);
                        if (string.IsNullOrWhiteSpace(req.ExecutablePath) || !File.Exists(req.ExecutablePath) ||
                            string.IsNullOrWhiteSpace(req.ConfigPath) || !File.Exists(req.ConfigPath))
                        {
                            await writer.WriteLineAsync(JsonSerializer.Serialize(new HelperResponse(false, Error: "Core executable or config missing.")));
                            break;
                        }

                        var psi = new ProcessStartInfo(req.ExecutablePath, $"run -c \"{req.ConfigPath}\"")
                        {
                            WorkingDirectory = req.WorkingDirectory ?? Path.GetDirectoryName(req.ExecutablePath)!,
                            UseShellExecute = false,
                            CreateNoWindow = true
                        };
                        activeTunProcess = Process.Start(psi);
                        await writer.WriteLineAsync(JsonSerializer.Serialize(new HelperResponse(activeTunProcess is not null, activeTunProcess?.Id)));
                        break;

                    case "stop-tun":
                        StopActiveProcess(ref activeTunProcess);
                        await writer.WriteLineAsync(JsonSerializer.Serialize(new HelperResponse(true)));
                        break;

                    case "enable-killswitch":
                        await ApplyKillSwitchRulesAsync(req.AllowedRemoteIp, req.AllowedPort, req.CoreExePath);
                        await writer.WriteLineAsync(JsonSerializer.Serialize(new HelperResponse(true)));
                        break;

                    case "disable-killswitch":
                        await RemoveKillSwitchRulesAsync();
                        await writer.WriteLineAsync(JsonSerializer.Serialize(new HelperResponse(true)));
                        break;

                    case "ping":
                        await writer.WriteLineAsync(JsonSerializer.Serialize(new HelperResponse(true, activeTunProcess is { HasExited: false } ? activeTunProcess.Id : null)));
                        break;

                    case "shutdown":
                        await CleanupAsync(activeTunProcess);
                        activeTunProcess = null;
                        await writer.WriteLineAsync(JsonSerializer.Serialize(new HelperResponse(true)));
                        return 0;

                    default:
                        await writer.WriteLineAsync(JsonSerializer.Serialize(new HelperResponse(false, Error: $"Unknown action '{req.Action}'.")));
                        break;
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                await Task.Delay(150);
            }
        }

        await CleanupAsync(activeTunProcess);
        return 0;
    }

    private static NamedPipeServerStream CreateAuthorizedPipeServer(string pipeName, string? ownerSid)
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));

        if (!string.IsNullOrWhiteSpace(ownerSid))
        {
            security.AddAccessRule(new PipeAccessRule(
                new SecurityIdentifier(ownerSid),
                PipeAccessRights.ReadWrite,
                AccessControlType.Allow));
        }
        else
        {
            security.AddAccessRule(new PipeAccessRule(
                new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
                PipeAccessRights.ReadWrite,
                AccessControlType.Allow));
        }

        return NamedPipeServerStreamAcl.Create(
            pipeName,
            PipeDirection.InOut,
            1,
            PipeTransmissionMode.Message,
            PipeOptions.Asynchronous,
            4096,
            4096,
            security);
    }

    private static async Task ApplyKillSwitchRulesAsync(string? allowedIp, int? allowedPort, string? coreExePath)
    {
        await RemoveKillSwitchRulesAsync();

        var commands = new List<string>
        {
            $"advfirewall firewall add rule name=\"{FirewallRulePrefix}AllowLoopback\" dir=out action=allow remoteip=127.0.0.0/8,::1",
            $"advfirewall firewall add rule name=\"{FirewallRulePrefix}AllowLAN\" dir=out action=allow remoteip=10.0.0.0/8,172.16.0.0/12,192.168.0.0/16,169.254.0.0/16,fe80::/10",
            $"advfirewall firewall add rule name=\"{FirewallRulePrefix}AllowDHCP\" dir=out action=allow protocol=UDP remoteport=67,68"
        };

        if (!string.IsNullOrWhiteSpace(coreExePath) && File.Exists(coreExePath))
        {
            var safeExe = Path.GetFullPath(coreExePath);
            commands.Add($"advfirewall firewall add rule name=\"{FirewallRulePrefix}AllowCoreExe\" dir=out action=allow program=\"{safeExe}\"");
        }

        if (!string.IsNullOrWhiteSpace(allowedIp) &&
            System.Net.IPAddress.TryParse(allowedIp, out var parsedIp) &&
            allowedPort is >= 1 and <= 65535)
        {
            commands.Add($"advfirewall firewall add rule name=\"{FirewallRulePrefix}AllowEndpoint\" dir=out action=allow remoteip={parsedIp} remoteport={allowedPort} protocol=ANY");
        }

        commands.Add($"advfirewall firewall add rule name=\"{FirewallRulePrefix}AllowTunSubnet\" dir=out action=allow localip=172.19.0.0/30");
        commands.Add($"advfirewall firewall add rule name=\"{FirewallRulePrefix}BlockAllOther\" dir=out action=block");

        foreach (var cmd in commands)
        {
            await RunNetshAsync(cmd);
        }
    }

    private static async Task RemoveKillSwitchRulesAsync()
    {
        var names = new[]
        {
            $"{FirewallRulePrefix}BlockAllOther",
            $"{FirewallRulePrefix}AllowTunSubnet",
            $"{FirewallRulePrefix}AllowEndpoint",
            $"{FirewallRulePrefix}AllowCoreExe",
            $"{FirewallRulePrefix}AllowDHCP",
            $"{FirewallRulePrefix}AllowLAN",
            $"{FirewallRulePrefix}AllowLoopback"
        };

        foreach (var n in names)
        {
            await RunNetshAsync($"advfirewall firewall delete rule name=\"{n}\"");
        }
    }

    private static async Task RunNetshAsync(string arguments)
    {
        using var p = Process.Start(new ProcessStartInfo("netsh", arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        });
        if (p is not null)
        {
            await p.WaitForExitAsync();
        }
    }

    private static async Task CleanupAsync(Process? tunProc)
    {
        StopActiveProcess(ref tunProc);
        await RemoveKillSwitchRulesAsync();
    }

    private static void StopActiveProcess(ref Process? proc)
    {
        if (proc is null) return;
        try
        {
            if (!proc.HasExited)
            {
                proc.Kill(entireProcessTree: true);
                proc.WaitForExit(3000);
            }
        }
        catch
        {
            // Ignore already exited
        }
        finally
        {
            proc.Dispose();
            proc = null;
        }
    }

    private static string? GetArgValue(string[] args, string flag)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }
        return null;
    }
}
