using Elino.Domain.Entities;
using Elino.Domain.Enums;

namespace Elino.Cores.Abstractions;

/// <summary>Authoritative compatibility matrix describing supported protocols, transports, security, and OS features per core.</summary>
public static class CoreCapabilityMatrix
{
    public static bool SupportsProtocol(CoreType core, ProtocolType protocol) => core switch
    {
        CoreType.Xray => protocol is ProtocolType.Vless or ProtocolType.Vmess or ProtocolType.Trojan
            or ProtocolType.Shadowsocks or ProtocolType.Socks5 or ProtocolType.Http or ProtocolType.Https
            or ProtocolType.WireGuard,
        CoreType.SingBox => protocol is ProtocolType.Vless or ProtocolType.Vmess or ProtocolType.Trojan
            or ProtocolType.Shadowsocks or ProtocolType.Socks5 or ProtocolType.Http or ProtocolType.Https
            or ProtocolType.Hysteria2 or ProtocolType.Tuic or ProtocolType.WireGuard or ProtocolType.Ssh,
        _ => false
    };

    public static bool SupportsTransport(CoreType core, TransportType transport) => core switch
    {
        CoreType.Xray => transport is TransportType.Tcp or TransportType.WebSocket or TransportType.Grpc
            or TransportType.HttpUpgrade or TransportType.XHttp or TransportType.Quic or TransportType.Kcp or TransportType.Raw,
        CoreType.SingBox => transport is TransportType.Tcp or TransportType.WebSocket or TransportType.Grpc
            or TransportType.HttpUpgrade or TransportType.Quic or TransportType.Raw,
        _ => false
    };

    public static bool SupportsSecurity(CoreType core, SecurityType security) => core switch
    {
        CoreType.Xray => security is SecurityType.None or SecurityType.Tls or SecurityType.Reality or SecurityType.Xtls,
        CoreType.SingBox => security is SecurityType.None or SecurityType.Tls or SecurityType.Reality or SecurityType.Xtls,
        _ => false
    };

    public static bool SupportsConnectionMode(CoreType core, ConnectionMode mode) => core switch
    {
        CoreType.Xray => mode is ConnectionMode.SystemProxy or ConnectionMode.ManualProxy,
        CoreType.SingBox => mode is ConnectionMode.SystemProxy or ConnectionMode.Tun or ConnectionMode.ManualProxy,
        _ => false
    };

    public static CoreType RecommendBestCore(
        ServerProfile server,
        ConnectionMode mode,
        DnsSettings dns,
        IReadOnlyList<RoutingRule>? rules = null)
    {
        if (server.PreferredCore != CoreType.Auto)
        {
            return server.PreferredCore;
        }

        // Features uniquely or natively handled best by sing-box
        if (mode == ConnectionMode.Tun ||
            server.Protocol is ProtocolType.Hysteria2 or ProtocolType.Tuic or ProtocolType.Ssh ||
            dns.Mode is DnsMode.FakeIp or DnsMode.DoT ||
            (rules is not null && rules.Any(r => r.Enabled && r.ProcessNames.Count > 0)))
        {
            return CoreType.SingBox;
        }

        // Transports uniquely supported by Xray-core
        if (server.Transport is TransportType.XHttp or TransportType.Kcp ||
            server.Security == SecurityType.Xtls)
        {
            return CoreType.Xray;
        }

        return CoreType.Xray;
    }
}
