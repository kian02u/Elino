# Protocol Support & Core Compatibility Matrix

| Protocol | Transport Options | Security | Xray-core | sing-box |
| :--- | :--- | :--- | :---: | :---: |
| VLESS | TCP, WS, gRPC, HTTPUpgrade, XHTTP | None, TLS, REALITY, XTLS Vision | Yes (except non-Xray) | Yes (except XHTTP/KCP) |
| VMess | TCP, WS, gRPC, HTTPUpgrade | None, TLS | Yes | Yes |
| Trojan | TCP, WS, gRPC | TLS | Yes | Yes |
| Shadowsocks | TCP/UDP, SIP003 notes | AEAD / 2022 ciphers | Yes | Yes |
| Hysteria2 | QUIC | TLS + obfs (salamander) | No | Yes |
| TUIC | QUIC | TLS | No | Yes |
| WireGuard | UDP | Noise_IKpsk2 | Yes | Yes |
| SOCKS5 / HTTP / HTTPS | TCP | None / TLS | Yes | Yes |
| SSH | TCP | SSH key / password | No | Yes |

## Automatic Core Selection

When `CoreType.Auto` is configured:
- **sing-box** is selected for `ConnectionMode.Tun`, `Hysteria2`, `Tuic`, `Ssh`, `DnsMode.FakeIp`, `DnsMode.DoT`, or any routing rule containing `ProcessNames` (application split tunneling).
- **Xray-core** is selected for `TransportType.XHttp`, `TransportType.Kcp`, `SecurityType.Xtls`, or as the default for standard VLESS/VMess/Trojan/SS proxy connections.
- Unsupported parameters detected during URI or subscription parsing are preserved in `ServerProfile.UnsupportedParameters` and surfaced in warnings/validation rather than silently ignored.
