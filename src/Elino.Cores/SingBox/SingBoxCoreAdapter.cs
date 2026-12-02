using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Elino.Cores.Abstractions;
using Elino.Domain.Entities;
using Elino.Domain.Enums;
using Elino.Domain.Models;

namespace Elino.Cores.SingBox;

/// <summary>
/// Adapter for official SagerNet/sing-box (v1.12+ / v1.14+ typed DNS &amp; TUN schema).
/// Supports TUN mode, process-based split tunneling, Hysteria2, TUIC, SSH, Fake-IP, and Clash API stats.
/// </summary>
public sealed class SingBoxCoreAdapter(
    Func<CoreType, string> executablePathResolver,
    ITunProcessLauncher? tunLauncher = null)
    : CoreProcessBase(executablePathResolver)
{
    private bool _runningViaElevatedTun;
    private bool _isTunConfig;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly HttpClient SharedApiClient = new() { Timeout = TimeSpan.FromSeconds(2) };

    public override CoreType CoreType => CoreType.SingBox;
    public override string DisplayName => "sing-box";
    public override string ExecutableName => "sing-box.exe";

    public override CoreCompatibilityResult ValidateCompatibility(ServerProfile server, ConnectionMode mode, DnsSettings dns)
    {
        var errors = new List<string>();
        var warnings = new List<string>();

        if (!CoreCapabilityMatrix.SupportsProtocol(CoreType.SingBox, server.Protocol))
        {
            errors.Add($"sing-box does not support protocol '{server.Protocol}'.");
        }

        if (!CoreCapabilityMatrix.SupportsTransport(CoreType.SingBox, server.Transport))
        {
            errors.Add($"sing-box does not support transport '{server.Transport}' (e.g. XHTTP/KCP require Xray-core).");
        }

        if (!string.IsNullOrWhiteSpace(server.PinnedCertSha256))
        {
            warnings.Add("Leaf certificate SHA-256 pinning (pcs/pinSHA256) is handled natively by Xray-core; sing-box will use standard TLS verification.");
        }

        if (server.UnsupportedParameters.Count > 0)
        {
            warnings.Add($"Unrecognized parameters preserved in metadata: {string.Join(", ", server.UnsupportedParameters)}.");
        }

        return new(CoreType.SingBox, errors.Count == 0, errors, warnings, server.UnsupportedParameters);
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
        var inbounds = new List<object>();
        _isTunConfig = connectionMode == ConnectionMode.Tun;

        if (connectionMode == ConnectionMode.Tun)
        {
            inbounds.Add(new Dictionary<string, object?>
            {
                ["type"] = "tun",
                ["tag"] = "tun-in",
                ["interface_name"] = "ElinoTun",
                ["address"] = dns.EnableIpv6Dns
                    ? new[] { "172.19.0.1/30", "fdfe:dcba:9876::1/126" }
                    : new[] { "172.19.0.1/30" },
                ["mtu"] = 1500,
                ["auto_route"] = true,
                ["strict_route"] = true,
                ["stack"] = "system"
            });
        }

        inbounds.Add(new Dictionary<string, object?>
        {
            ["type"] = "socks",
            ["tag"] = "socks-in",
            ["listen"] = listenAddr,
            ["listen_port"] = settings.SocksPort
        });

        inbounds.Add(new Dictionary<string, object?>
        {
            ["type"] = "http",
            ["tag"] = "http-in",
            ["listen"] = listenAddr,
            ["listen_port"] = settings.HttpPort
        });

        var config = new Dictionary<string, object?>
        {
            ["log"] = new Dictionary<string, object?>
            {
                ["level"] = "info",
                ["timestamp"] = true
            },
            ["dns"] = BuildDns(dns, routingMode),
            ["inbounds"] = inbounds,
            ["outbounds"] = BuildOutbounds(server, routingMode),
            ["route"] = BuildRoute(rules, routingMode),
            ["experimental"] = new Dictionary<string, object?>
            {
                ["clash_api"] = new Dictionary<string, object?>
                {
                    ["external_controller"] = $"127.0.0.1:{settings.CoreApiPort}",
                    ["secret"] = apiSecret ?? string.Empty,
                    ["default_mode"] = routingMode switch
                    {
                        RoutingMode.Global => "global",
                        RoutingMode.Direct => "direct",
                        _ => "rule"
                    }
                }
            }
        };

        return JsonSerializer.Serialize(config, JsonOptions);
    }

    public override async Task<TrafficSnapshot?> QueryTrafficAsync(int apiPort, string? apiSecret, CancellationToken ct = default)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{apiPort}/connections");
            if (!string.IsNullOrEmpty(apiSecret))
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiSecret);
            }

            using var resp = await SharedApiClient.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return null;

            using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            var root = doc.RootElement;

            var upTotal = root.TryGetProperty("uploadTotal", out var ut) ? ut.GetInt64() : 0;
            var downTotal = root.TryGetProperty("downloadTotal", out var dt) ? dt.GetInt64() : 0;
            var activeCount = root.TryGetProperty("connections", out var conns) && conns.ValueKind == JsonValueKind.Array
                ? conns.GetArrayLength()
                : 0;

            return new TrafficSnapshot(DateTimeOffset.UtcNow, 0, 0, upTotal, downTotal, activeCount);
        }
        catch
        {
            return null;
        }
    }

    public override async Task<IReadOnlyList<ActiveConnectionInfo>> QueryActiveConnectionsAsync(int apiPort, string? apiSecret, CancellationToken ct = default)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{apiPort}/connections");
            if (!string.IsNullOrEmpty(apiSecret))
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiSecret);
            }

            using var resp = await SharedApiClient.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return [];

            using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            if (!doc.RootElement.TryGetProperty("connections", out var conns) || conns.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var list = new List<ActiveConnectionInfo>();
            foreach (var c in conns.EnumerateArray())
            {
                var id = c.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
                var upload = c.TryGetProperty("upload", out var uEl) ? uEl.GetInt64() : 0;
                var download = c.TryGetProperty("download", out var dEl) ? dEl.GetInt64() : 0;
                var rule = c.TryGetProperty("rule", out var rEl) ? rEl.GetString() ?? "final" : "final";
                var start = c.TryGetProperty("start", out var sEl) && DateTimeOffset.TryParse(sEl.GetString(), out var dt)
                    ? dt
                    : DateTimeOffset.UtcNow;

                var outbound = c.TryGetProperty("chains", out var chEl) && chEl.ValueKind == JsonValueKind.Array && chEl.GetArrayLength() > 0
                    ? chEl[0].GetString() ?? "proxy"
                    : "proxy";

                var network = "tcp";
                var dest = "unknown";
                string? process = null;
                if (c.TryGetProperty("metadata", out var m) && m.ValueKind == JsonValueKind.Object)
                {
                    network = m.TryGetProperty("network", out var nEl) ? nEl.GetString() ?? "tcp" : "tcp";
                    var host = m.TryGetProperty("host", out var hEl) ? hEl.GetString() : null;
                    var dip = m.TryGetProperty("destinationIP", out var ipEl) ? ipEl.GetString() : null;
                    var dport = m.TryGetProperty("destinationPort", out var pEl) ? pEl.GetString() : null;
                    var target = !string.IsNullOrWhiteSpace(host) ? host : (dip ?? "unknown");
                    dest = string.IsNullOrWhiteSpace(dport) ? target : $"{target}:{dport}";
                    if (m.TryGetProperty("processPath", out var ppEl))
                    {
                        var pp = ppEl.GetString();
                        process = string.IsNullOrWhiteSpace(pp) ? null : Path.GetFileName(pp);
                    }
                }

                list.Add(new ActiveConnectionInfo(id, network, dest, rule, outbound, process, upload, download, start));
            }

            return list;
        }
        catch
        {
            return [];
        }
    }

    public override async Task<bool> CloseActiveConnectionAsync(int apiPort, string? apiSecret, string connectionId, CancellationToken ct = default)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Delete, $"http://127.0.0.1:{apiPort}/connections/{Uri.EscapeDataString(connectionId)}");
            if (!string.IsNullOrEmpty(apiSecret))
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiSecret);
            }

            using var resp = await SharedApiClient.SendAsync(req, ct);
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    public override async Task StartAsync(string configPath, string workingDirectory, CancellationToken ct = default)
    {
        if (_isTunConfig && tunLauncher is not null)
        {
            var exe = ExecutablePathResolver(CoreType);
            if (!File.Exists(exe))
            {
                throw new FileNotFoundException($"{DisplayName} binary not found.", exe);
            }

            await tunLauncher.StartElevatedTunAsync(exe, configPath, workingDirectory, ct);
            _runningViaElevatedTun = true;
            return;
        }

        _runningViaElevatedTun = false;
        await base.StartAsync(configPath, workingDirectory, ct);
    }

    public override async Task StopAsync(CancellationToken ct = default)
    {
        if (_runningViaElevatedTun && tunLauncher is not null)
        {
            await tunLauncher.StopElevatedTunAsync(ct);
            _runningViaElevatedTun = false;
            return;
        }

        await base.StopAsync(ct);
    }

    public override bool IsRunning => _runningViaElevatedTun
        ? tunLauncher?.IsElevatedTunRunning ?? false
        : base.IsRunning;

    protected override ProcessStartInfo BuildValidationStartInfo(string executablePath, string configPath)
        => new(executablePath, $"check -c \"{configPath}\"");

    protected override ProcessStartInfo BuildRunStartInfo(string executablePath, string configPath, string workingDirectory)
        => new(executablePath, $"run -c \"{configPath}\"") { WorkingDirectory = workingDirectory };

    protected override ProcessStartInfo BuildVersionStartInfo(string executablePath)
        => new(executablePath, "version");

    private static Dictionary<string, object?> BuildDns(DnsSettings dns, RoutingMode routingMode)
    {
        var servers = new List<Dictionary<string, object?>>
        {
            new() { ["tag"] = "local-dns", ["type"] = "local" }
        };

        var remoteDetour = routingMode == RoutingMode.Direct ? "direct" : "proxy";

        switch (dns.Mode)
        {
            case DnsMode.DoH:
                var dohUri = Uri.TryCreate(dns.DohUrl, UriKind.Absolute, out var u) ? u : new Uri("https://1.1.1.1/dns-query");
                servers.Add(new Dictionary<string, object?>
                {
                    ["tag"] = "remote-dns",
                    ["type"] = "https",
                    ["server"] = dohUri.Host,
                    ["server_port"] = dohUri.Port > 0 ? dohUri.Port : 443,
                    ["path"] = string.IsNullOrEmpty(dohUri.AbsolutePath) ? "/dns-query" : dohUri.AbsolutePath,
                    ["domain_resolver"] = "local-dns",
                    ["detour"] = remoteDetour
                });
                break;

            case DnsMode.DoT:
                servers.Add(new Dictionary<string, object?>
                {
                    ["tag"] = "remote-dns",
                    ["type"] = "tls",
                    ["server"] = dns.DotHost,
                    ["server_port"] = 853,
                    ["domain_resolver"] = "local-dns",
                    ["detour"] = remoteDetour
                });
                break;

            case DnsMode.Custom:
                servers.Add(new Dictionary<string, object?>
                {
                    ["tag"] = "remote-dns",
                    ["type"] = "udp",
                    ["server"] = dns.PrimaryDns,
                    ["server_port"] = 53,
                    ["detour"] = remoteDetour
                });
                break;

            case DnsMode.FakeIp:
                servers.Add(new Dictionary<string, object?>
                {
                    ["tag"] = "remote-dns",
                    ["type"] = "fakeip",
                    ["inet4_range"] = dns.FakeIpRangeV4,
                    ["inet6_range"] = dns.EnableIpv6Dns ? dns.FakeIpRangeV6 : null
                });
                break;

            default:
                servers.Add(new Dictionary<string, object?>
                {
                    ["tag"] = "remote-dns",
                    ["type"] = "https",
                    ["server"] = "1.1.1.1",
                    ["server_port"] = 443,
                    ["path"] = "/dns-query",
                    ["detour"] = remoteDetour
                });
                break;
        }

        var dnsRules = new List<object>();
        foreach (var dr in dns.Rules.Where(r => r.Enabled && !string.IsNullOrWhiteSpace(r.MatchPattern)))
        {
            dnsRules.Add(new Dictionary<string, object?>
            {
                ["domain_suffix"] = new[] { dr.MatchPattern },
                ["server"] = dr.TargetServerTag.Equals("direct", StringComparison.OrdinalIgnoreCase) ? "local-dns" : "remote-dns"
            });
        }

        return new Dictionary<string, object?>
        {
            ["servers"] = servers,
            ["rules"] = dnsRules,
            ["final"] = routingMode == RoutingMode.Direct ? "local-dns" : "remote-dns",
            ["strategy"] = dns.EnableIpv6Dns ? "prefer_ipv4" : "ipv4_only"
        };
    }

    private static List<object> BuildOutbounds(ServerProfile s, RoutingMode mode)
    {
        var list = new List<object>();
        if (mode != RoutingMode.Direct)
        {
            list.Add(BuildProxyOutbound(s));
        }

        list.Add(new Dictionary<string, object?> { ["type"] = "direct", ["tag"] = "direct" });
        if (mode == RoutingMode.Direct)
        {
            list.Add(BuildProxyOutbound(s));
        }
        return list;
    }

    private static Dictionary<string, object?> BuildProxyOutbound(ServerProfile s)
    {
        var ob = new Dictionary<string, object?>
        {
            ["tag"] = "proxy",
            ["server"] = s.Address,
            ["server_port"] = s.Port
        };

        switch (s.Protocol)
        {
            case ProtocolType.Vless:
                ob["type"] = "vless";
                ob["uuid"] = s.Uuid;
                if (!string.IsNullOrWhiteSpace(s.Flow)) ob["flow"] = s.Flow;
                break;

            case ProtocolType.Vmess:
                ob["type"] = "vmess";
                ob["uuid"] = s.Uuid;
                ob["alter_id"] = s.AlterId;
                ob["security"] = string.IsNullOrWhiteSpace(s.Encryption) ? "auto" : s.Encryption;
                break;

            case ProtocolType.Trojan:
                ob["type"] = "trojan";
                ob["password"] = s.Password;
                break;

            case ProtocolType.Shadowsocks:
                ob["type"] = "shadowsocks";
                ob["method"] = s.Method;
                ob["password"] = s.Password;
                break;

            case ProtocolType.Hysteria2:
                ob["type"] = "hysteria2";
                ob["password"] = s.Password;
                if (s.UpMbps.HasValue) ob["up_mbps"] = s.UpMbps.Value;
                if (s.DownMbps.HasValue) ob["down_mbps"] = s.DownMbps.Value;
                if (!string.IsNullOrWhiteSpace(s.ObfsType))
                {
                    ob["obfs"] = new Dictionary<string, object?>
                    {
                        ["type"] = s.ObfsType,
                        ["password"] = s.ObfsPassword
                    };
                }
                break;

            case ProtocolType.Tuic:
                ob["type"] = "tuic";
                ob["uuid"] = s.Uuid;
                ob["password"] = s.Password;
                ob["congestion_control"] = s.CongestionControl ?? "bbr";
                ob["udp_relay_mode"] = s.UdpRelayMode ?? "native";
                if (s.ZeroRttHandshake) ob["zero_rtt_handshake"] = true;
                break;

            case ProtocolType.Socks5:
                ob["type"] = "socks";
                ob["version"] = "5";
                if (!string.IsNullOrWhiteSpace(s.Username)) ob["username"] = s.Username;
                if (!string.IsNullOrWhiteSpace(s.Password)) ob["password"] = s.Password;
                break;

            case ProtocolType.Http or ProtocolType.Https:
                ob["type"] = "http";
                if (!string.IsNullOrWhiteSpace(s.Username)) ob["username"] = s.Username;
                if (!string.IsNullOrWhiteSpace(s.Password)) ob["password"] = s.Password;
                break;

            case ProtocolType.Ssh:
                ob["type"] = "ssh";
                ob["user"] = s.Username;
                if (!string.IsNullOrWhiteSpace(s.Password)) ob["password"] = s.Password;
                if (!string.IsNullOrWhiteSpace(s.SshPrivateKey)) ob["private_key"] = s.SshPrivateKey;
                break;

            case ProtocolType.WireGuard:
                ob["type"] = "wireguard";
                ob["private_key"] = s.WireGuardPrivateKey;
                ob["peer_public_key"] = s.WireGuardPeerPublicKey;
                if (!string.IsNullOrWhiteSpace(s.WireGuardPresharedKey)) ob["pre_shared_key"] = s.WireGuardPresharedKey;
                ob["local_address"] = s.WireGuardLocalAddresses;
                ob["mtu"] = s.WireGuardMtu;
                if (s.WireGuardReserved is { Length: 3 }) ob["reserved"] = s.WireGuardReserved;
                break;
        }

        if (s.Security is SecurityType.Tls or SecurityType.Reality or SecurityType.Xtls ||
            s.Protocol is ProtocolType.Hysteria2 or ProtocolType.Tuic or ProtocolType.Https)
        {
            var tls = new Dictionary<string, object?>
            {
                ["enabled"] = true,
                ["server_name"] = s.Sni ?? s.Host ?? s.Address,
                ["insecure"] = s.AllowInsecure
            };
            if (s.Alpn.Count > 0) tls["alpn"] = s.Alpn;
            if (!string.IsNullOrWhiteSpace(s.Fingerprint))
            {
                tls["utls"] = new Dictionary<string, object?>
                {
                    ["enabled"] = true,
                    ["fingerprint"] = s.Fingerprint
                };
            }
            if (s.Security == SecurityType.Reality)
            {
                tls["reality"] = new Dictionary<string, object?>
                {
                    ["enabled"] = true,
                    ["public_key"] = s.RealityPublicKey,
                    ["short_id"] = s.RealityShortId ?? ""
                };
            }
            ob["tls"] = tls;
        }

        if (s.Transport is TransportType.WebSocket or TransportType.Grpc or TransportType.HttpUpgrade)
        {
            var tr = new Dictionary<string, object?>();
            switch (s.Transport)
            {
                case TransportType.WebSocket:
                    tr["type"] = "ws";
                    tr["path"] = string.IsNullOrWhiteSpace(s.Path) ? "/" : s.Path;
                    if (!string.IsNullOrWhiteSpace(s.Host))
                    {
                        tr["headers"] = new Dictionary<string, string> { ["Host"] = s.Host };
                    }
                    break;
                case TransportType.Grpc:
                    tr["type"] = "grpc";
                    tr["service_name"] = s.ServiceName ?? "";
                    break;
                case TransportType.HttpUpgrade:
                    tr["type"] = "httpupgrade";
                    tr["path"] = string.IsNullOrWhiteSpace(s.Path) ? "/" : s.Path;
                    if (!string.IsNullOrWhiteSpace(s.Host)) tr["host"] = s.Host;
                    break;
            }
            ob["transport"] = tr;
        }

        if (s.MuxEnabled && s.Protocol is ProtocolType.Vless or ProtocolType.Vmess or ProtocolType.Trojan or ProtocolType.Shadowsocks &&
            string.IsNullOrWhiteSpace(s.Flow))
        {
            ob["multiplex"] = new Dictionary<string, object?>
            {
                ["enabled"] = true,
                ["protocol"] = "h2mux",
                ["max_connections"] = Math.Clamp(s.MuxConcurrency, 1, 16)
            };
        }

        return ob;
    }

    private static Dictionary<string, object?> BuildRoute(IReadOnlyList<RoutingRule> rules, RoutingMode mode)
    {
        var routeRules = new List<object>
        {
            new Dictionary<string, object?> { ["action"] = "sniff" },
            new Dictionary<string, object?> { ["protocol"] = "dns", ["action"] = "hijack-dns" }
        };

        if (mode is RoutingMode.RuleBased or RoutingMode.Custom)
        {
            routeRules.Add(new Dictionary<string, object?>
            {
                ["ip_is_private"] = true,
                ["outbound"] = "direct"
            });

            foreach (var r in rules.Where(x => x.Enabled).OrderBy(x => x.Priority))
            {
                var entry = new Dictionary<string, object?>();
                if (r.Action == RoutingAction.Block)
                {
                    entry["action"] = "reject";
                }
                else
                {
                    entry["outbound"] = r.Action == RoutingAction.Direct ? "direct" : "proxy";
                }

                if (r.Domains.Count > 0) entry["domain"] = r.Domains;
                if (r.DomainSuffixes.Count > 0) entry["domain_suffix"] = r.DomainSuffixes;
                if (r.IpCidrs.Count > 0) entry["ip_cidr"] = r.IpCidrs;
                if (r.ProcessNames.Count > 0) entry["process_name"] = r.ProcessNames;
                if (r.Protocols.Count > 0) entry["protocol"] = r.Protocols;
                if (r.Ports.Count > 0)
                {
                    var intPorts = r.Ports.Select(p => int.TryParse(p, out var n) ? n : 0).Where(n => n > 0).ToArray();
                    if (intPorts.Length > 0) entry["port"] = intPorts;
                }

                if (entry.Count > 1)
                {
                    routeRules.Add(entry);
                }
            }
        }

        return new Dictionary<string, object?>
        {
            ["rules"] = routeRules,
            ["final"] = mode == RoutingMode.Direct ? "direct" : "proxy",
            ["auto_detect_interface"] = true,
            ["default_domain_resolver"] = "local-dns"
        };
    }
}
