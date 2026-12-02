# Elino Security & Privacy Design

## Threat Model & Controls

1. **At-Rest Secret Protection:**
   - Server profiles (UUIDs, passwords, REALITY keys, WireGuard keys, SSH private keys) and subscription URLs are encrypted using Windows DPAPI (`ProtectedData.Protect`, `DataProtectionScope.CurrentUser`) before insertion into SQLite (`elino.db`).
   - Portable backups use passphrase-derived `AES-256-GCM` (`PBKDF2-SHA256`, 310,000 iterations, random 16-byte salt & 12-byte nonce) so backups do not depend on machine-bound DPAPI keys.
2. **Least Privilege:**
   - `Elino.exe` runs with `requestedExecutionLevel="asInvoker"`.
   - Administrator elevation is requested **only** via `Elino.PrivilegedHelper.exe` when starting Windows Wintun TUN mode or enabling the Windows Firewall Kill Switch.
   - The helper enforces a Windows Pipe ACL granting access strictly to Built-in Administrators and the launching user's SID (`--owner-sid`).
3. **Kill Switch & Crash Recovery:**
   - Kill Switch uses tagged Windows Defender Firewall rules (`ElinoKillSwitch_*`) allowing loopback, LAN/DHCP, and the active core executable/endpoint while blocking other outbound traffic.
   - Rules are cleared on disconnect, exit, helper parent-process exit, startup recovery, or manual `Elino.PrivilegedHelper.exe --recover` / UI "Emergency Reset Kill Switch".
4. **Log Redaction & Zero Telemetry:**
   - `LogRedactor` strips share URIs, UUIDs, Bearer tokens, private/public keys, and URL token parameters before writing to memory log viewers or exported diagnostic reports.
   - No telemetry, browsing history, or subscription URLs are ever sent to third-party servers. Public IP lookup runs strictly on explicit user trigger (`PublicIpCheckAuthorized`).
5. **Core Integrity & Subscription Safety:**
   - Core downloads verify upstream SHA-256 checksums (`.dgst` / GitHub Release `digest`) before extraction and atomically retain the prior binary for rollback.
   - Subscription fetches enforce HTTP/HTTPS only, redirect limit <= 5, 15s timeout, 10 MB payload limit, and transactional SQLite updates (never losing valid servers when a refresh fails).
