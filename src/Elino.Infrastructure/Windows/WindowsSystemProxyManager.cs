using System.Runtime.InteropServices;
using System.Text.Json;
using Elino.Domain.Interfaces;
using Elino.Infrastructure.Persistence;
using Microsoft.Win32;

namespace Elino.Infrastructure.Windows;

/// <summary>
/// Manages Windows HKCU Internet Settings system proxy configuration with persistent
/// rollback snapshot so prior user proxy settings are always restored after disconnect or crash.
/// </summary>
public sealed partial class WindowsSystemProxyManager(AppPaths paths) : ISystemProxyManager
{
    private const string RegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
    private const int InternetOptionSettingsChanged = 39;
    private const int InternetOptionRefresh = 37;

    [LibraryImport("wininet.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool InternetSetOptionW(IntPtr hInternet, int dwOption, IntPtr lpBuffer, int dwBufferLength);

    private sealed record ProxySnapshot(int ProxyEnable, string? ProxyServer, string? ProxyOverride);

    public Task<bool> IsEnabledAsync(CancellationToken ct = default)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RegistryPath, writable: false);
        var val = key?.GetValue("ProxyEnable") as int?;
        return Task.FromResult(val == 1);
    }

    public async Task ApplyAsync(string host, int httpPort, int socksPort, string bypassList, CancellationToken ct = default)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RegistryPath, writable: true)
            ?? throw new InvalidOperationException("Unable to open Windows Internet Settings registry key.");

        // Capture snapshot once before overriding
        if (!File.Exists(paths.ProxySnapshotPath))
        {
            var prevEnable = key.GetValue("ProxyEnable") as int? ?? 0;
            var prevServer = key.GetValue("ProxyServer") as string;
            var prevOverride = key.GetValue("ProxyOverride") as string;
            var snapshot = new ProxySnapshot(prevEnable, prevServer, prevOverride);
            await File.WriteAllTextAsync(paths.ProxySnapshotPath, JsonSerializer.Serialize(snapshot), ct);
        }

        var proxyString = $"http={host}:{httpPort};https={host}:{httpPort};socks={host}:{socksPort}";
        key.SetValue("ProxyEnable", 1, RegistryValueKind.DWord);
        key.SetValue("ProxyServer", proxyString, RegistryValueKind.String);
        key.SetValue("ProxyOverride", bypassList, RegistryValueKind.String);
        NotifyWindowsProxyChanged();
    }

    public async Task RestoreAsync(CancellationToken ct = default)
    {
        if (!File.Exists(paths.ProxySnapshotPath))
        {
            return;
        }

        try
        {
            var raw = await File.ReadAllTextAsync(paths.ProxySnapshotPath, ct);
            var snapshot = JsonSerializer.Deserialize<ProxySnapshot>(raw);
            using var key = Registry.CurrentUser.OpenSubKey(RegistryPath, writable: true);
            if (key is not null && snapshot is not null)
            {
                key.SetValue("ProxyEnable", snapshot.ProxyEnable, RegistryValueKind.DWord);
                if (snapshot.ProxyServer is null) key.DeleteValue("ProxyServer", throwOnMissingValue: false);
                else key.SetValue("ProxyServer", snapshot.ProxyServer, RegistryValueKind.String);

                if (snapshot.ProxyOverride is null) key.DeleteValue("ProxyOverride", throwOnMissingValue: false);
                else key.SetValue("ProxyOverride", snapshot.ProxyOverride, RegistryValueKind.String);

                NotifyWindowsProxyChanged();
            }
        }
        finally
        {
            try { File.Delete(paths.ProxySnapshotPath); } catch { /* ignore */ }
        }
    }

    public Task<bool> HasPendingRollbackSnapshotAsync(CancellationToken ct = default)
        => Task.FromResult(File.Exists(paths.ProxySnapshotPath));

    private static void NotifyWindowsProxyChanged()
    {
        InternetSetOptionW(IntPtr.Zero, InternetOptionSettingsChanged, IntPtr.Zero, 0);
        InternetSetOptionW(IntPtr.Zero, InternetOptionRefresh, IntPtr.Zero, 0);
    }
}
