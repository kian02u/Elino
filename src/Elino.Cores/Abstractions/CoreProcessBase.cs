using System.Diagnostics;
using Elino.Domain.Entities;
using Elino.Domain.Enums;
using Elino.Domain.Interfaces;
using Elino.Domain.Models;

namespace Elino.Cores.Abstractions;

/// <summary>Shared safe process lifecycle manager for external networking cores.</summary>
public abstract class CoreProcessBase : INetworkingCore
{
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private Process? _process;
    private bool _stoppingIntentionally;

    protected string? ResolvedExecutablePath { get; private set; }

    public abstract CoreType CoreType { get; }
    public abstract string DisplayName { get; }
    public abstract string ExecutableName { get; }

    public virtual bool IsRunning => _process is { HasExited: false };
    public virtual int? ProcessId => _process is { HasExited: false } p ? p.Id : null;

    public event EventHandler<string>? LogReceived;
    public event EventHandler<int?>? ExitedUnexpectedly;

    protected CoreProcessBase(Func<CoreType, string> executablePathResolver)
    {
        ExecutablePathResolver = executablePathResolver;
    }

    protected Func<CoreType, string> ExecutablePathResolver { get; }

    public abstract CoreCompatibilityResult ValidateCompatibility(ServerProfile server, ConnectionMode mode, DnsSettings dns);

    public abstract string GenerateConfigJson(
        ServerProfile server,
        AppSettings settings,
        DnsSettings dns,
        IReadOnlyList<RoutingRule> rules,
        RoutingMode routingMode,
        ConnectionMode connectionMode,
        string? apiSecret = null);

    protected abstract ProcessStartInfo BuildValidationStartInfo(string executablePath, string configPath);
    protected abstract ProcessStartInfo BuildRunStartInfo(string executablePath, string configPath, string workingDirectory);
    protected abstract ProcessStartInfo BuildVersionStartInfo(string executablePath);
    protected virtual void ConfigureProcessEnvironment(ProcessStartInfo psi, string executablePath) { }

    public async Task<(bool Valid, string Output)> ValidateConfigAsync(string configPath, CancellationToken ct = default)
    {
        var exe = ExecutablePathResolver(CoreType);
        if (!File.Exists(exe))
        {
            return (false, $"{DisplayName} executable not found at '{exe}'.");
        }

        var psi = BuildValidationStartInfo(exe, configPath);
        psi.WorkingDirectory = Path.GetDirectoryName(exe) ?? AppContext.BaseDirectory;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        ConfigureProcessEnvironment(psi, exe);

        using var proc = Process.Start(psi);
        if (proc is null)
        {
            return (false, $"Failed to start {DisplayName} validation process.");
        }

        var stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = proc.StandardError.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct);
        var output = string.Join(Environment.NewLine, new[] { await stdoutTask, await stderrTask }.Where(s => !string.IsNullOrWhiteSpace(s)));
        return (proc.ExitCode == 0, output.Trim());
    }

    public virtual async Task StartAsync(string configPath, string workingDirectory, CancellationToken ct = default)
    {
        await _lifecycleLock.WaitAsync(ct);
        try
        {
            await StopCoreInternalAsync(ct);

            var exe = ExecutablePathResolver(CoreType);
            if (!File.Exists(exe))
            {
                throw new FileNotFoundException($"{DisplayName} binary not found.", exe);
            }

            ResolvedExecutablePath = exe;
            _stoppingIntentionally = false;

            var psi = BuildRunStartInfo(exe, configPath, workingDirectory);
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            ConfigureProcessEnvironment(psi, exe);

            var proc = new Process
            {
                StartInfo = psi,
                EnableRaisingEvents = true
            };

            proc.OutputDataReceived += (_, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data)) LogReceived?.Invoke(this, e.Data);
            };
            proc.ErrorDataReceived += (_, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data)) LogReceived?.Invoke(this, e.Data);
            };
            proc.Exited += (_, _) =>
            {
                var exitCode = SafeGetExitCode(proc);
                if (!_stoppingIntentionally)
                {
                    ExitedUnexpectedly?.Invoke(this, exitCode);
                }
            };

            if (!proc.Start())
            {
                throw new InvalidOperationException($"Failed to spawn {DisplayName}.");
            }

            _process = proc;
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public virtual async Task StopAsync(CancellationToken ct = default)
    {
        await _lifecycleLock.WaitAsync(ct);
        try
        {
            await StopCoreInternalAsync(ct);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task<string?> DetectVersionAsync(CancellationToken ct = default)
    {
        var exe = ExecutablePathResolver(CoreType);
        if (!File.Exists(exe))
        {
            return null;
        }

        try
        {
            var psi = BuildVersionStartInfo(exe);
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;

            using var proc = Process.Start(psi);
            if (proc is null) return null;

            var output = await proc.StandardOutput.ReadToEndAsync(ct);
            await proc.WaitForExitAsync(ct);
            return output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
        }
        catch
        {
            return null;
        }
    }

    public abstract Task<TrafficSnapshot?> QueryTrafficAsync(int apiPort, string? apiSecret, CancellationToken ct = default);

    public virtual Task<IReadOnlyList<ActiveConnectionInfo>> QueryActiveConnectionsAsync(int apiPort, string? apiSecret, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<ActiveConnectionInfo>>([]);

    public virtual Task<bool> CloseActiveConnectionAsync(int apiPort, string? apiSecret, string connectionId, CancellationToken ct = default)
        => Task.FromResult(false);

    private async Task StopCoreInternalAsync(CancellationToken ct)
    {
        var proc = _process;
        if (proc is null)
        {
            return;
        }

        _stoppingIntentionally = true;
        try
        {
            if (!proc.HasExited)
            {
                proc.Kill(entireProcessTree: true);
                using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                waitCts.CancelAfter(TimeSpan.FromSeconds(4));
                await proc.WaitForExitAsync(waitCts.Token);
            }
        }
        catch
        {
            // Process may already have exited
        }
        finally
        {
            proc.Dispose();
            _process = null;
        }
    }

    private static int? SafeGetExitCode(Process proc)
    {
        try { return proc.HasExited ? proc.ExitCode : null; }
        catch { return null; }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None);
        _lifecycleLock.Dispose();
        GC.SuppressFinalize(this);
    }
}
