using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using Elino.Cores.Abstractions;
using Elino.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace Elino.Infrastructure.Windows;

/// <summary>
/// Manages lazy UAC elevation to Elino.PrivilegedHelper.exe strictly when TUN mode
/// or Windows Firewall Kill Switch requires administrator privileges.
/// </summary>
public sealed class PrivilegedHelperClient(ILogger<PrivilegedHelperClient> logger)
    : ITunProcessLauncher, IKillSwitchManager, IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Process? _helperProcess;
    private string? _pipeName;
    private int? _tunPid;

    public bool IsElevatedTunRunning => _helperProcess is { HasExited: false } && _tunPid.HasValue;
    public bool IsActive { get; private set; }

    private sealed record HelperRequest(
        string Action,
        string? ExecutablePath = null,
        string? ConfigPath = null,
        string? WorkingDirectory = null,
        string? AllowedRemoteIp = null,
        int? AllowedPort = null,
        string? CoreExePath = null);

    private sealed record HelperResponse(bool Success, int? Pid = null, string? Error = null);

    public async Task<int?> StartElevatedTunAsync(string executablePath, string configPath, string workingDirectory, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await EnsureHelperStartedAsync(ct);
            var resp = await SendRequestAsync(new HelperRequest("start-tun", executablePath, configPath, workingDirectory), ct);
            if (!resp.Success)
            {
                throw new InvalidOperationException(resp.Error ?? "Elevated helper failed to start TUN core.");
            }
            _tunPid = resp.Pid;
            return _tunPid;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task StopElevatedTunAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_helperProcess is { HasExited: false })
            {
                await SendRequestAsync(new HelperRequest("stop-tun"), ct);
            }
            _tunPid = null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task EnableAsync(string? allowedRemoteIp, int? allowedPort, int? localCorePid, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await EnsureHelperStartedAsync(ct);
            string? corePath = null;
            if (localCorePid.HasValue)
            {
                try { corePath = Process.GetProcessById(localCorePid.Value).MainModule?.FileName; }
                catch { /* ignore */ }
            }

            var resp = await SendRequestAsync(new HelperRequest(
                "enable-killswitch",
                AllowedRemoteIp: allowedRemoteIp,
                AllowedPort: allowedPort,
                CoreExePath: corePath), ct);

            if (!resp.Success)
            {
                throw new InvalidOperationException(resp.Error ?? "Failed to enable Windows Firewall Kill Switch.");
            }
            IsActive = true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DisableAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (!IsActive && (_helperProcess is null || _helperProcess.HasExited))
            {
                return;
            }

            if (_helperProcess is { HasExited: false })
            {
                await SendRequestAsync(new HelperRequest("disable-killswitch"), ct);
            }
            IsActive = false;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> RecoverAsync(CancellationToken ct = default)
    {
        if (IsActive && _helperProcess is { HasExited: false })
        {
            await DisableAsync(ct);
            return true;
        }

        // Only check whether any ElinoKillSwitch_ rules exist before prompting elevation
        if (!await HasResidualKillSwitchRulesAsync(ct))
        {
            IsActive = false;
            return true;
        }

        logger.LogWarning("Residual ElinoKillSwitch firewall rules detected; invoking recovery helper.");
        var recoveryLaunch = ResolveHelperLaunch("--recover");
        if (recoveryLaunch is null)
        {
            return false;
        }

        using var proc = Process.Start(new ProcessStartInfo(recoveryLaunch.Value.FileName, recoveryLaunch.Value.Arguments)
        {
            UseShellExecute = true,
            Verb = "runas"
        });
        if (proc is not null)
        {
            await proc.WaitForExitAsync(ct);
            IsActive = false;
            return proc.ExitCode == 0;
        }
        return false;
    }

    private static async Task<bool> HasResidualKillSwitchRulesAsync(CancellationToken ct)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("netsh", "advfirewall firewall show rule name=\"ElinoKillSwitch_BlockAllOther\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            if (p is null) return false;
            var output = await p.StandardOutput.ReadToEndAsync(ct);
            await p.WaitForExitAsync(ct);
            return p.ExitCode == 0 && output.Contains("ElinoKillSwitch_BlockAllOther", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private async Task EnsureHelperStartedAsync(CancellationToken ct)
    {
        if (_helperProcess is { HasExited: false } && !string.IsNullOrEmpty(_pipeName))
        {
            return;
        }

        _pipeName = $"ElinoPriv_{Environment.ProcessId}_{Guid.NewGuid():N}";
        var userSid = WindowsIdentity.GetCurrent().User?.Value ?? "";
        var args = $"--pipe \"{_pipeName}\" --owner-sid \"{userSid}\" --parent-pid {Environment.ProcessId}";
        var launch = ResolveHelperLaunch(args)
            ?? throw new FileNotFoundException("Elino.PrivilegedHelper.exe not found next to application executable.");

        var psi = new ProcessStartInfo(launch.FileName, launch.Arguments)
        {
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden
        };

        _helperProcess = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to launch elevated helper (UAC canceled or denied).");

        // Wait for pipe server readiness
        var deadline = DateTimeOffset.UtcNow.AddSeconds(8);
        while (DateTimeOffset.UtcNow < deadline && !ct.IsCancellationRequested)
        {
            if (_helperProcess.HasExited)
            {
                throw new InvalidOperationException("Elevated helper terminated prematurely.");
            }
            try
            {
                var ping = await SendRequestAsync(new HelperRequest("ping"), ct);
                if (ping.Success) return;
            }
            catch
            {
                await Task.Delay(120, ct);
            }
        }

        throw new TimeoutException("Timed out waiting for Elino.PrivilegedHelper pipe.");
    }

    private async Task<HelperResponse> SendRequestAsync(HelperRequest request, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(_pipeName))
        {
            return new HelperResponse(false, Error: "Helper pipe not initialized.");
        }

        using var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(2500, ct);

        using var writer = new StreamWriter(client, leaveOpen: true) { AutoFlush = true };
        using var reader = new StreamReader(client, leaveOpen: true);

        await writer.WriteLineAsync(JsonSerializer.Serialize(request));
        var line = await reader.ReadLineAsync(ct);
        return string.IsNullOrWhiteSpace(line)
            ? new HelperResponse(false, Error: "Empty response from elevated helper.")
            : JsonSerializer.Deserialize<HelperResponse>(line) ?? new HelperResponse(false, Error: "Malformed helper response.");
    }

    private static (string FileName, string Arguments)? ResolveHelperLaunch(string helperArgs)
    {
        var archRid = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.Arm64
            ? "win-arm64"
            : "win-x64";

        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "Elino.PrivilegedHelper.exe"),
            Path.Combine(AppContext.BaseDirectory, archRid, "Elino.PrivilegedHelper.exe")
        };

        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate))
            {
                return (candidate, helperArgs);
            }
        }

        if (!string.IsNullOrWhiteSpace(Environment.ProcessPath) && File.Exists(Environment.ProcessPath))
        {
            return (Environment.ProcessPath, $"--elino-helper {helperArgs}");
        }

        return null;
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_helperProcess is { HasExited: false })
            {
                await SendRequestAsync(new HelperRequest("shutdown"), CancellationToken.None);
            }
        }
        catch
        {
            // Ignore shutdown communication failure
        }
        finally
        {
            _helperProcess?.Dispose();
            _gate.Dispose();
        }
    }
}
