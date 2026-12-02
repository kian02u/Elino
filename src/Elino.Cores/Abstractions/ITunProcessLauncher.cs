namespace Elino.Cores.Abstractions;

/// <summary>
/// Optional elevated launcher used exclusively when sing-box requires administrator
/// privileges for Windows Wintun TUN interface creation without elevating the GUI.
/// </summary>
public interface ITunProcessLauncher
{
    Task<int?> StartElevatedTunAsync(string executablePath, string configPath, string workingDirectory, CancellationToken ct = default);
    Task StopElevatedTunAsync(CancellationToken ct = default);
    bool IsElevatedTunRunning { get; }
}
