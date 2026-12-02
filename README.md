# Elino — Connect Beyond Limits.

**Elino** is a production-grade Windows 10 & Windows 11 VPN and proxy desktop client built with **.NET 10 LTS**, **C#**, **Avalonia UI 12**, **CommunityToolkit.Mvvm**, **SQLite**, **Windows DPAPI**, **Xray-core**, and **sing-box**.

---

## Highlights

- **Real Verified Networking Cores:** Automatic compatibility-based core routing across official **Xray-core** and **sing-box** binaries verified by SHA-256 checksums.
- **Broad Protocol & Transport Coverage:** VLESS, VMess, Trojan, Shadowsocks, SOCKS5, HTTP/HTTPS, Hysteria2, TUIC, WireGuard, SSH over TCP, WebSocket, gRPC, HTTPUpgrade, XHTTP, QUIC, TLS, REALITY, XTLS Vision, uTLS, and Multiplexing.
- **Connection & Routing Modes:** Windows System Proxy (with atomic rollback snapshot), elevated on-demand Wintun TUN mode (`Elino.PrivilegedHelper.exe`), Manual Proxy, plus Global, Rule-Based, Direct, and Custom routing with process split tunneling.
- **Security First:** Windows DPAPI encryption at rest (`CurrentUser`), portable AES-256-GCM passphrase backups, Windows Firewall Kill Switch with explicit recovery (`--recover`), DNS leak mitigation (DoH / DoT / Fake-IP), sensitive log redaction, zero default telemetry, and least-privilege execution (`asInvoker` GUI).
- **Rich Desktop Experience:** 14 functional pages, dual-area real-time traffic chart, 8 curated theme presets + JSON theme import/export, instant English (LTR) & Persian (RTL with Vazirmatn typography) switching, and system tray integration with single-instance lock.

---

## Repository Layout

```text
Elino/
  src/
    Elino.Domain/           # Entities, enums, domain models, interfaces
    Elino.Application/      # URI/subscription parsers, validators, orchestrator, smart selector
    Elino.Cores/            # Xray-core (gRPC stats) and sing-box (Clash API / TUN) adapters
    Elino.Infrastructure/   # SQLite persistence, DPAPI, Windows Proxy/KillSwitch/Startup, QR, Backup, Diagnostics
    Elino.PrivilegedHelper/ # Minimal UAC helper for Wintun TUN & Firewall Kill Switch
    Elino.Desktop/          # Avalonia UI desktop application (Elino.exe)
  tests/
    Elino.UnitTests/        # xUnit unit tests
    Elino.IntegrationTests/ # Integration tests (SQLite, core config, backup, Windows hooks)
    Elino.UITests/          # Avalonia Headless UI tests
  scripts/                  # Asset generation, upstream core fetch, build, publish, and packaging
  installer/                # Inno Setup 6 installer script & branding assets
  docs/                     # Architecture, protocols, security, building, testing, and licensing docs
```

---

## Quick Build & Distribution

1. Download verified upstream `xray.exe` and `sing-box.exe` binaries (with SHA-256 verification):
   ```powershell
   powershell -ExecutionPolicy Bypass -File scripts/fetch-cores.ps1
   ```
2. Run build & automated tests:
   ```powershell
   powershell -ExecutionPolicy Bypass -File scripts/build.ps1
   ```
3. Publish self-contained `Elino.exe` (`win-x64`) and package `Elino-Portable.zip`, `Elino-Setup.exe`, and `SHA256SUMS.txt`:
   ```powershell
   powershell -ExecutionPolicy Bypass -File scripts/package.ps1
   ```

See [docs/BUILDING.md](docs/BUILDING.md) and [docs/TESTING.md](docs/TESTING.md) for complete instructions.
