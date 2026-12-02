using Elino.Domain.Enums;

namespace Elino.Domain.Entities;

/// <summary>
/// Represents a single proxy or VPN server endpoint configuration.
/// Sensitive fields (Uuid, Password, RealityPrivateKey/PublicKey, WireGuard keys, SshPrivateKey)
/// are encrypted at rest via DPAPI in the persistence layer.
/// </summary>
public sealed class ServerProfile
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public Guid? GroupId { get; set; }
    public Guid? SubscriptionId { get; set; }

    public ProtocolType Protocol { get; set; } = ProtocolType.Vless;
    public string Address { get; set; } = string.Empty;
    public int Port { get; set; } = 443;

    // Authentication / Identity
    public string? Uuid { get; set; }
    public string? Username { get; set; }
    public string? Password { get; set; }
    public string? Flow { get; set; }
    public string? Encryption { get; set; }
    public string? Method { get; set; }
    public int AlterId { get; set; }

    // Transport
    public TransportType Transport { get; set; } = TransportType.Tcp;
    public string? Host { get; set; }
    public string? Path { get; set; }
    public string? ServiceName { get; set; }
    public string? TransportMode { get; set; }
    public string? HeaderType { get; set; }
    public Dictionary<string, string> ExtraHeaders { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    // Security (TLS / REALITY)
    public SecurityType Security { get; set; } = SecurityType.None;
    public string? Sni { get; set; }
    public List<string> Alpn { get; set; } = [];
    public string? Fingerprint { get; set; }
    public bool AllowInsecure { get; set; }
    public string? PinnedCertSha256 { get; set; }
    public string? VerifyPeerCertByName { get; set; }

    // REALITY parameters
    public string? RealityPublicKey { get; set; }
    public string? RealityShortId { get; set; }
    public string? RealitySpiderX { get; set; }

    // Multiplexing
    public bool MuxEnabled { get; set; }
    public int MuxConcurrency { get; set; } = 8;

    // Hysteria2 / TUIC specific
    public string? ObfsType { get; set; }
    public string? ObfsPassword { get; set; }
    public int? UpMbps { get; set; }
    public int? DownMbps { get; set; }
    public string? CongestionControl { get; set; }
    public string? UdpRelayMode { get; set; }
    public bool ZeroRttHandshake { get; set; }

    // WireGuard specific
    public string? WireGuardPrivateKey { get; set; }
    public string? WireGuardPeerPublicKey { get; set; }
    public string? WireGuardPresharedKey { get; set; }
    public List<string> WireGuardLocalAddresses { get; set; } = [];
    public byte[]? WireGuardReserved { get; set; }
    public int WireGuardMtu { get; set; } = 1420;

    // SSH specific
    public string? SshPrivateKey { get; set; }
    public string? SshHostKey { get; set; }

    // Metadata & Telemetry
    public CoreType PreferredCore { get; set; } = CoreType.Auto;
    public bool IsFavorite { get; set; }
    public int SortOrder { get; set; }
    public string? CountryCode { get; set; }
    public string? CountryName { get; set; }
    public int? LastTcpLatencyMs { get; set; }
    public int? LastHttpLatencyMs { get; set; }
    public DateTimeOffset? LastTestedAtUtc { get; set; }
    public long TotalUploadBytes { get; set; }
    public long TotalDownloadBytes { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public string? RawShareUri { get; set; }

    /// <summary>
    /// Parameters detected during import/parsing that are unsupported by Elino or a specific core.
    /// Never silently dropped; surfaced in diagnostics and validation warnings.
    /// </summary>
    public List<string> UnsupportedParameters { get; set; } = [];

    /// <summary>Returns a canonical endpoint fingerprint for duplicate detection.</summary>
    public string GetEndpointKey()
        => $"{Protocol}|{Address.Trim().ToLowerInvariant()}|{Port}|{Transport}|{Security}|{Uuid ?? Username ?? string.Empty}|{Sni ?? Host ?? string.Empty}";
}
