using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Elino.Cores.Abstractions;
using Elino.Domain.Entities;
using Elino.Domain.Enums;
using Elino.Domain.Models;
using Grpc.Net.Client;
using Xray.App.Stats.Command;

namespace Elino.Cores.Xray;

/// <summary>Adapter for official XTLS/Xray-core binaries including gRPC StatsService telemetry.</summary>
public sealed class XrayCoreAdapter(Func<CoreType, string> executablePathResolver)
    : CoreProcessBase(executablePathResolver)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public override CoreType CoreType => CoreType.Xray;
    public override string DisplayName => "Xray-core";
    public override string ExecutableName => "xray.exe";

    public override CoreCompatibilityResult ValidateCompatibility(ServerProfile server, ConnectionMode mode, DnsSettings dns)
    {
        var errors = new List<string>();
        var warnings = new List<string>();

        if (!CoreCapabilityMatrix.SupportsProtocol(CoreType.Xray, server.Protocol))
        {
            errors.Add($"Xray-core does not support protocol '{server.Protocol}'. Use sing-box for Hysteria2, TUIC, or SSH.");
        }

        if (!CoreCapabilityMatrix.SupportsTransport(CoreType.Xray, server.Transport))
        {
            errors.Add($"Xray-core does not support transport '{server.Transport}'.");
        }

        if (!CoreCapabilityMatrix.SupportsConnectionMode(CoreType.Xray, mode))
        {
            errors.Add($"Xray-core adapter does not support {mode} mode; select sing-box for Windows Wintun TUN.");
        }

        if (dns.Mode == DnsMode.FakeIp)
        {
            warnings.Add("Fake-IP DNS mode is only active on sing-box; Xray-core will use DoH/UDP DNS routing instead.");
        }

        if (server.UnsupportedParameters.Count > 0)
        {
            warnings.Add($"Profile contains unrecognized parameters: {string.Join(", ", server.UnsupportedParameters)}.");
        }

        return new(CoreType.Xray, errors.Count == 0, errors, warnings, server.UnsupportedParameters);
    }

    public override string GenerateConfigJson(
        ServerProfile server,
        AppSettings settings,
        DnsSettings dns,
        IReadOnlyList<RoutingRule> rules,
        RoutingMode routingMode,
        ConnectionMode connectionMode,
        string? apiSecret = null)
    {
        var listenAddr = settings.AllowLanConnections ? "0.0.0.0" : settings.ListenAddress;

        var config = new Dictionary<string, object?>
        {
            ["log"] = new Dictionary<string, object?>
            {
                ["loglevel"] = "warning"
            },
            ["stats"] = new Dictionary<string, object>(),
            ["policy"] = new Dictionary<string, object?>
            {
                ["system"] = new Dictionary<string, object?>
                {
                    ["statsInboundUplink"] = true,
                    ["statsInboundDownlink"] = true,
                    ["statsOutboundUplink"] = true,
                    ["statsOutboundDownlink"] = true
                }
            },
            ["api"] = new Dictionary<string, object?>
            {
                ["tag"] = "api",
                ["services"] = new[] { "StatsService" }
            },
            ["dns"] = BuildDnsBlock(dns),
            ["inbounds"] = new object[]
            {
                new Dictionary<string, object?>
                {
                    ["tag"] = "api",
                    ["listen"] = "127.0.0.1",
                    ["port"] = settings.CoreApiPort,
                    ["protocol"] = "dokodemo-door",
                    ["settings"] = new Dictionary<string, object?> { ["address"] = "127.0.0.1" }
                },
                new Dictionary<string, object?>
                {
                    ["tag"] = "socks-in",
                    ["listen"] = listenAddr,
                    ["port"] = settings.SocksPort,
                    ["protocol"] = "socks",
                    ["settings"] = new Dictionary<string, object?>
                    {
                        ["auth"] = "noauth",
                        ["udp"] = true
                    },
                    ["sniffing"] = new Dictionary<string, object?>
                    {
                        ["enabled"] = true,
                        ["destOverride"] = new[] { "http", "tls", "quic" }
                    }
                },
                new Dictionary<string, object?>
                {
                    ["tag"] = "http-in",
                    ["listen"] = listenAddr,
                    ["port"] = settings.HttpPort,
                    ["protocol"] = "http",
                    ["sniffing"] = new Dictionary<string, object?>
                    {
                        ["enabled"] = true,
                        ["destOverride"] = new[] { "http", "tls" }
                    }
                }
            },
            ["outbounds"] = BuildOutbounds(server, routingMode),
            ["routing"] = BuildRouting(rules, routingMode)
        };

        return JsonSerializer.Serialize(config, JsonOptions);
    }

    public override async Task<TrafficSnapshot?> QueryTrafficAsync(int apiPort, string? apiSecret, CancellationToken ct = default)
    {
        try
        {
            using var channel = GrpcChannel.ForAddress($"http://127.0.0.1:{apiPort}");
            var client = new StatsService.StatsServiceClient(channel);
            var resp = await client.QueryStatsAsync(
                new QueryStatsRequest { Pattern = "outbound>>>", Reset = false },
                deadline: DateTime.UtcNow.AddSeconds(2),
                cancellationToken: ct);

            long up = 0;
            long down = 0;
            foreach (var stat in resp.Stat)
            {
                if (stat.Name.EndsWith(">>>traffic>>>uplink", StringComparison.Ordinal))
                    up += stat.Value;
                else if (stat.Name.EndsWith(">>>traffic>>>downlink", StringComparison.Ordinal))
                    down += stat.Value;
            }

            return new TrafficSnapshot(DateTimeOffset.UtcNow, 0, 0, up, down);
        }
        catch
        {
            return null;
        }
    }

    protected override ProcessStartInfo BuildValidationStartInfo(string executablePath, string configPath)
        => new(executablePath, $"run -test -c \"{configPath}\"");

    protected override ProcessStartInfo BuildRunStartInfo(string executablePath, string configPath, string workingDirectory)
        => new(executablePath, $"run -c \"{configPath}\"") { WorkingDirectory = workingDirectory };

    protected override ProcessStartInfo BuildVersionStartInfo(string executablePath)
        => new(executablePath, "version");

    protected override void ConfigureProcessEnvironment(ProcessStartInfo psi, string executablePath)
    {
        var dir = Path.GetDirectoryName(executablePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            psi.Environment["XRAY_LOCATION_ASSET"] = dir;
        }
    }

    private static Dictionary<string, object?> BuildDnsBlock(DnsSettings dns)
    {
        var servers = new List<object>();
        switch (dns.Mode)
        {
            case DnsMode.DoH:
                servers.Add(dns.DohUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                    ? dns.DohUrl
                    : $"https://{dns.PrimaryDns}/dns-query");
                break;
            case DnsMode.Custom:
                servers.Add(dns.PrimaryDns);
                if (!string.IsNullOrWhiteSpace(dns.SecondaryDns))
                    servers.Add(dns.SecondaryDns);
                break;
            default:
                servers.Add("https+local://1.1.1.1/dns-query");
                break;
        }

        if (dns.BypassLocalNetworks)
        {
            servers.Add("localhost");
        }

        return new Dictionary<string, object?>
        {
            ["servers"] = servers,
            ["queryStrategy"] = dns.EnableIpv6Dns ? "UseIP" : "UseIPv4"
        };
    }

    private static object[] BuildOutbounds(ServerProfile s, RoutingMode routingMode)
    {
        var proxyOutbound = BuildProxyOutbound(s);
        var direct = new Dictionary<string, object?> { ["tag"] = "direct", ["protocol"] = "freedom" };
        var block = new Dictionary<string, object?> { ["tag"] = "block", ["protocol"] = "blackhole" };

        return routingMode == RoutingMode.Direct
            ? [direct, proxyOutbound, block]
            : [proxyOutbound, direct, block];
    }

    private static Dictionary<string, object?> BuildProxyOutbound(ServerProfile s)
    {
        var outbound = new Dictionary<string, object?>
        {
            ["tag"] = "proxy"
        };

        switch (s.Protocol)
        {
            case ProtocolType.Vless:
                outbound["protocol"] = "vless";
                outbound["settings"] = new Dictionary<string, object?>
                {
                    ["vnext"] = new[]
                    {
                        new Dictionary<string, object?>
                        {
                            ["address"] = s.Address,
                            ["port"] = s.Port,
                            ["users"] = new[]
                            {
                                new Dictionary<string, object?>
                                {
                                    ["id"] = s.Uuid,
                                    ["encryption"] = string.IsNullOrWhiteSpace(s.Encryption) ? "none" : s.Encryption,
                                    ["flow"] = string.IsNullOrWhiteSpace(s.Flow) ? null : s.Flow
                                }
                            }
                        }
                    }
                };
                break;

            case ProtocolType.Vmess:
                outbound["protocol"] = "vmess";
                outbound["settings"] = new Dictionary<string, object?>
                {
                    ["vnext"] = new[]
                    {
                        new Dictionary<string, object?>
                        {
                            ["address"] = s.Address,
                            ["port"] = s.Port,
                            ["users"] = new[]
                            {
                                new Dictionary<string, object?>
                                {
                                    ["id"] = s.Uuid,
                                    ["alterId"] = s.AlterId,
                                    ["security"] = string.IsNullOrWhiteSpace(s.Encryption) ? "auto" : s.Encryption
                                }
                            }
                        }
                    }
                };
                break;

            case ProtocolType.Trojan:
                outbound["protocol"] = "trojan";
                outbound["settings"] = new Dictionary<string, object?>
                {
                    ["servers"] = new[]
                    {
                        new Dictionary<string, object?>
                        {
                            ["address"] = s.Address,
                            ["port"] = s.Port,
                            ["password"] = s.Password
                        }
                    }
                };
                break;

            case ProtocolType.Shadowsocks:
                outbound["protocol"] = "shadowsocks";
                outbound["settings"] = new Dictionary<string, object?>
                {
                    ["servers"] = new[]
                    {
                        new Dictionary<string, object?>
                        {
                            ["address"] = s.Address,
                            ["port"] = s.Port,
                            ["method"] = s.Method,
                            ["password"] = s.Password
                        }
                    }
                };
                break;

            case ProtocolType.Socks5:
                outbound["protocol"] = "socks";
                var socksServer = new Dictionary<string, object?> { ["address"] = s.Address, ["port"] = s.Port };
                if (!string.IsNullOrWhiteSpace(s.Username))
                {
                    socksServer["users"] = new[] { new { user = s.Username, pass = s.Password ?? "" } };
                }
                outbound["settings"] = new Dictionary<string, object?> { ["servers"] = new[] { socksServer } };
                break;

            case ProtocolType.Http or ProtocolType.Https:
                outbound["protocol"] = "http";
                var httpServer = new Dictionary<string, object?> { ["address"] = s.Address, ["port"] = s.Port };
                if (!string.IsNullOrWhiteSpace(s.Username))
                {
                    httpServer["users"] = new[] { new { user = s.Username, pass = s.Password ?? "" } };
                }
                outbound["settings"] = new Dictionary<string, object?> { ["servers"] = new[] { httpServer } };
                break;

            case ProtocolType.WireGuard:
                outbound["protocol"] = "wireguard";
                outbound["settings"] = new Dictionary<string, object?>
                {
                    ["secretKey"] = s.WireGuardPrivateKey,
                    ["address"] = s.WireGuardLocalAddresses,
                    ["mtu"] = s.WireGuardMtu,
                    ["reserved"] = s.WireGuardReserved,
                    ["peers"] = new[]
                    {
                        new Dictionary<string, object?>
                        {
                            ["publicKey"] = s.WireGuardPeerPublicKey,
                            ["preSharedKey"] = s.WireGuardPresharedKey,
                            ["endpoint"] = $"{s.Address}:{s.Port}"
                        }
                    }
                };
                break;
        }

        if (s.Protocol != ProtocolType.WireGuard)
        {
            outbound["streamSettings"] = BuildStreamSettings(s);
        }

        if (s.MuxEnabled && string.IsNullOrWhiteSpace(s.Flow))
        {
            outbound["mux"] = new Dictionary<string, object?>
            {
                ["enabled"] = true,
                ["concurrency"] = Math.Clamp(s.MuxConcurrency, 1, 64)
            };
        }

        return outbound;
    }

    private static Dictionary<string, object?> BuildStreamSettings(ServerProfile s)
    {
        var ss = new Dictionary<string, object?>
        {
            ["network"] = s.Transport switch
            {
                TransportType.WebSocket => "ws",
                TransportType.Grpc => "grpc",
                TransportType.HttpUpgrade => "httpupgrade",
                TransportType.XHttp => "xhttp",
                TransportType.Quic => "quic",
                TransportType.Kcp => "kcp",
                TransportType.Raw => "raw",
                _ => "tcp"
            }
        };

        if (s.Security == SecurityType.Tls || s.Security == SecurityType.Xtls)
        {
            ss["security"] = "tls";
            ss["tlsSettings"] = new Dictionary<string, object?>
            {
                ["serverName"] = s.Sni ?? s.Host ?? s.Address,
                ["alpn"] = s.Alpn.Count > 0 ? s.Alpn : null,
                ["fingerprint"] = s.Fingerprint,
                ["allowInsecure"] = s.AllowInsecure,
                ["pinnedPeerCertSha256"] = string.IsNullOrWhiteSpace(s.PinnedCertSha256) ? null : s.PinnedCertSha256,
                ["verifyPeerCertByName"] = string.IsNullOrWhiteSpace(s.VerifyPeerCertByName) ? null : s.VerifyPeerCertByName
            };
        }
        else if (s.Security == SecurityType.Reality)
        {
            ss["security"] = "reality";
            ss["realitySettings"] = new Dictionary<string, object?>
            {
                ["serverName"] = s.Sni ?? s.Address,
                ["fingerprint"] = s.Fingerprint ?? "chrome",
                ["publicKey"] = s.RealityPublicKey,
                ["shortId"] = s.RealityShortId ?? "",
                ["spiderX"] = s.RealitySpiderX ?? "/"
            };
        }
        else
        {
            ss["security"] = "none";
        }

        switch (s.Transport)
        {
            case TransportType.WebSocket:
                var wsHeaders = new Dictionary<string, string>(s.ExtraHeaders);
                if (!string.IsNullOrWhiteSpace(s.Host)) wsHeaders["Host"] = s.Host;
                ss["wsSettings"] = new Dictionary<string, object?>
                {
                    ["path"] = string.IsNullOrWhiteSpace(s.Path) ? "/" : s.Path,
                    ["headers"] = wsHeaders.Count > 0 ? wsHeaders : null
                };
                break;

            case TransportType.Grpc:
                ss["grpcSettings"] = new Dictionary<string, object?>
                {
                    ["serviceName"] = s.ServiceName ?? "",
                    ["multiMode"] = string.Equals(s.TransportMode, "multi", StringComparison.OrdinalIgnoreCase)
                };
                break;

            case TransportType.HttpUpgrade:
                ss["httpupgradeSettings"] = new Dictionary<string, object?>
                {
                    ["path"] = string.IsNullOrWhiteSpace(s.Path) ? "/" : s.Path,
                    ["host"] = s.Host
                };
                break;

            case TransportType.XHttp:
                ss["xhttpSettings"] = new Dictionary<string, object?>
                {
                    ["path"] = string.IsNullOrWhiteSpace(s.Path) ? "/" : s.Path,
                    ["host"] = s.Host,
                    ["mode"] = string.IsNullOrWhiteSpace(s.TransportMode) ? "auto" : s.TransportMode
                };
                break;
        }

        return ss;
    }

    private static Dictionary<string, object?> BuildRouting(IReadOnlyList<RoutingRule> rules, RoutingMode mode)
    {
        var xrayRules = new List<object>
        {
            new Dictionary<string, object?>
            {
                ["type"] = "field",
                ["inboundTag"] = new[] { "api" },
                ["outboundTag"] = "api"
            }
        };

        if (mode == RoutingMode.Direct)
        {
            xrayRules.Add(new Dictionary<string, object?>
            {
                ["type"] = "field",
                ["network"] = "tcp,udp",
                ["outboundTag"] = "direct"
            });
        }
        else if (mode is RoutingMode.RuleBased or RoutingMode.Custom)
        {
            xrayRules.Add(new Dictionary<string, object?>
            {
                ["type"] = "field",
                ["ip"] = new[] { "127.0.0.0/8", "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "169.254.0.0/16", "::1/128", "fc00::/7", "fe80::/10" },
                ["outboundTag"] = "direct"
            });

            foreach (var r in rules.Where(x => x.Enabled && x.ProcessNames.Count == 0).OrderBy(x => x.Priority))
            {
                var entry = new Dictionary<string, object?>
                {
                    ["type"] = "field",
                    ["outboundTag"] = r.Action switch
                    {
                        RoutingAction.Direct => "direct",
                        RoutingAction.Block => "block",
                        _ => "proxy"
                    }
                };

                var domains = r.Domains.Concat(r.DomainSuffixes.Select(d => d.StartsWith("domain:", StringComparison.OrdinalIgnoreCase) ? d : $"domain:{d}")).ToList();
                if (domains.Count > 0) entry["domain"] = domains;
                if (r.IpCidrs.Count > 0) entry["ip"] = r.IpCidrs;
                if (r.Ports.Count > 0) entry["port"] = string.Join(",", r.Ports);
                if (r.Protocols.Count > 0) entry["protocol"] = r.Protocols;
                if (!string.IsNullOrWhiteSpace(r.NetworkType)) entry["network"] = r.NetworkType;

                if (entry.Count > 2)
                {
                    xrayRules.Add(entry);
                }
            }
        }

        return new Dictionary<string, object?>
        {
            ["domainStrategy"] = "IPIfNonMatch",
            ["rules"] = xrayRules
        };
    }
}
