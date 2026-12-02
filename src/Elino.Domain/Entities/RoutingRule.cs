using Elino.Domain.Enums;

namespace Elino.Domain.Entities;

/// <summary>Represents an ordered traffic routing rule.</summary>
public sealed class RoutingRule
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public int Priority { get; set; }
    public bool Enabled { get; set; } = true;
    public RoutingAction Action { get; set; } = RoutingAction.Proxy;
    public List<string> Domains { get; set; } = [];
    public List<string> DomainSuffixes { get; set; } = [];
    public List<string> IpCidrs { get; set; } = [];
    public List<string> Ports { get; set; } = [];
    public List<string> ProcessNames { get; set; } = [];
    public List<string> Protocols { get; set; } = [];
    public List<string> RuleSets { get; set; } = [];
    public string NetworkType { get; set; } = "tcp,udp";
    public string? Notes { get; set; }
}

/// <summary>DNS configuration and leak mitigation settings.</summary>
public sealed class DnsSettings
{
    public DnsMode Mode { get; set; } = DnsMode.DoH;
    public string PrimaryDns { get; set; } = "1.1.1.1";
    public string SecondaryDns { get; set; } = "9.9.9.9";
    public string DohUrl { get; set; } = "https://1.1.1.1/dns-query";
    public string DotHost { get; set; } = "dns.quad9.net";
    public string DirectDns { get; set; } = "local";
    public bool EnableIpv6Dns { get; set; }
    public bool FakeIpEnabled { get; set; }
    public string FakeIpRangeV4 { get; set; } = "198.18.0.0/15";
    public string FakeIpRangeV6 { get; set; } = "fc00::/18";
    public bool BypassLocalNetworks { get; set; } = true;
    public bool DnsLeakMitigation { get; set; } = true;
    public List<DnsRuleEntry> Rules { get; set; } = [];
}

public sealed class DnsRuleEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string MatchPattern { get; set; } = string.Empty;
    public string TargetServerTag { get; set; } = "remote";
    public bool Enabled { get; set; } = true;
}
