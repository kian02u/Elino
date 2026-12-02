# Elino Architecture

## Layered Dependency Graph

```text
Elino.Desktop (Avalonia UI + MVVM + Tray + Localization + ThemeEngine)
       │
       ├──▶ Elino.Application (ConnectionOrchestrator, Parsers, Validators, SmartSelector)
       ├──▶ Elino.Infrastructure (SQLite, DPAPI, Windows Proxy/KillSwitch, CoreManager, Diagnostics)
       ├──▶ Elino.Cores (XrayCoreAdapter + gRPC StatsService, SingBoxCoreAdapter + Clash API)
       └──▶ Elino.Domain (Pure Entities, Enums, Interfaces, Models)

Elino.PrivilegedHelper.exe (Separate UAC-elevated process invoked ONLY for TUN / Kill Switch)
```

## Connection State Machine

`ConnectionOrchestrator` guards all state transitions behind a `SemaphoreSlim(1, 1)` transition lock to prevent race conditions across user clicks, auto-reconnect, failover, and mode changes:

- `Disconnected` -> `Connecting` -> `Connected` | `Error`
- `Connected` -> `Disconnecting` -> `Disconnected`
- `Connected` -> `Reconnecting` -> `Connected` | `Error`

Before overriding Windows Internet Settings proxy values, `WindowsSystemProxyManager` persists `proxy-rollback.json`. If Elino crashes or power is lost, `RecoverOrphanedNetworkStateAsync()` restores the original registry proxy settings and offers firewall recovery at next launch.

## Single-File Self-Contained & External Cores

.NET single-file publishing (`PublishSingleFile=true`) packages managed assemblies and native .NET libraries into `Elino.exe`. External networking cores (`xray.exe`, `sing-box.exe`) and the separate `Elino.PrivilegedHelper.exe` UAC helper are **not** implicitly merged by MSBuild into `Elino.exe`; instead, they are distributed in the verified adjacent `cores/` directory and application folder (with SHA-256 verification on load).
