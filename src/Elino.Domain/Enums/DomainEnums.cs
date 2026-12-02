namespace Elino.Domain.Enums;

/// <summary>Supported networking core engines.</summary>
public enum CoreType
{
    Auto = 0,
    Xray = 1,
    SingBox = 2
}

/// <summary>Supported outbound proxy and VPN protocols.</summary>
public enum ProtocolType
{
    Vless = 0,
    Vmess = 1,
    Trojan = 2,
    Shadowsocks = 3,
    Socks5 = 4,
    Http = 5,
    Https = 6,
    Hysteria2 = 7,
    Tuic = 8,
    WireGuard = 9,
    Ssh = 10,
    Other = 99
}

/// <summary>Supported stream transport layers.</summary>
public enum TransportType
{
    Tcp = 0,
    WebSocket = 1,
    Grpc = 2,
    HttpUpgrade = 3,
    XHttp = 4,
    Quic = 5,
    Kcp = 6,
    Raw = 7
}

/// <summary>Supported transport security mechanisms.</summary>
public enum SecurityType
{
    None = 0,
    Tls = 1,
    Reality = 2,
    Xtls = 3
}

/// <summary>Deterministic connection lifecycle states.</summary>
public enum ConnectionState
{
    Disconnected = 0,
    Connecting = 1,
    Connected = 2,
    Reconnecting = 3,
    Disconnecting = 4,
    Error = 5
}

/// <summary>Windows traffic capture / proxy exposure mode.</summary>
public enum ConnectionMode
{
    SystemProxy = 0,
    Tun = 1,
    ManualProxy = 2
}

/// <summary>High-level routing policies.</summary>
public enum RoutingMode
{
    RuleBased = 0,
    Global = 1,
    Direct = 2,
    Custom = 3
}

/// <summary>Routing rule action.</summary>
public enum RoutingAction
{
    Proxy = 0,
    Direct = 1,
    Block = 2
}

/// <summary>DNS resolution strategies.</summary>
public enum DnsMode
{
    Automatic = 0,
    Custom = 1,
    DoH = 2,
    DoT = 3,
    FakeIp = 4
}

/// <summary>Type of server availability measurement.</summary>
public enum LatencyCheckType
{
    Tcp = 0,
    HttpProxy = 1
}

/// <summary>Theme base color modes.</summary>
public enum ThemeBaseMode
{
    Dark = 0,
    Light = 1,
    Amoled = 2,
    FollowWindows = 3
}

/// <summary>Release channel for application and core updates.</summary>
public enum UpdateChannel
{
    Stable = 0,
    Beta = 1
}
