# Testing Strategy & Verification

## Automated Test Projects

- `tests/Elino.UnitTests`: Pure unit tests covering URI parsing (`vless://`, `vmess://`, `trojan://`, `ss://`, `hysteria2://`, `tuic://`, `socks://`, `wireguard://`), malformed inputs, subscription parsing (Plain, Base64, Clash YAML, JSON), core capability compatibility validation, config generation, duplicate detection, smart selection/hysteresis, secret redaction, and theme validation.
- `tests/Elino.IntegrationTests`: SQLite schema migrations & integrity checks, DPAPI credential round-trip encryption, AES-256-GCM portable backup/restore, subscription failure preservation, concurrent connection state transitions, and Windows system proxy snapshot/restore verification.
- `tests/Elino.UITests`: Avalonia headless tests verifying `DashboardView`, `MainWindowViewModel`, localization RTL/LTR switching (`en` <-> `fa`), and theme preset application.

## Clean Windows VM Verification Checklist

To validate acceptance criteria on a clean Windows 10/11 VM without .NET SDK, Python, Node.js, or Visual Studio:
1. Run `Elino.exe` directly from portable directory -> confirm UI starts cleanly.
2. Import valid share URI and subscription URL -> confirm refresh and deduplication.
3. Connect in System Proxy mode -> verify proxy registry and real outbound connectivity.
4. Disconnect -> confirm `ProxyEnable` and previous `ProxyServer` are restored.
5. Connect in TUN mode -> confirm UAC prompt triggers only `Elino.PrivilegedHelper.exe` and Wintun routes traffic.
6. Test Kill Switch & `Elino.PrivilegedHelper.exe --recover` -> confirm firewall rules apply and clean up completely.
7. Run `Elino-Setup.exe` -> verify shortcuts, upgrade, and clean uninstallation with optional settings preservation.
