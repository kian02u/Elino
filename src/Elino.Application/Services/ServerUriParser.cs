using System.Collections.Specialized;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Web;
using Elino.Application.Validation;
using Elino.Domain.Entities;
using Elino.Domain.Enums;
using Elino.Domain.Interfaces;
using Elino.Domain.Models;

namespace Elino.Application.Services;

/// <summary>
/// Parses and serializes standard VPN/proxy share URIs:
/// vless://, vmess://, trojan://, ss://, hysteria2://, hy2://, tuic://, socks://, socks5://, http://, https://, wg://, wireguard://, ssh://.
/// </summary>
public sealed class ServerUriParser : IServerUriParser
{
    public ParseResult<ServerProfile> ParseUri(string uri)
    {
        if (string.IsNullOrWhiteSpace(uri))
        {
            return Fail("Share URI cannot be empty.");
        }

        var trimmed = uri.Trim();
        if (trimmed.Any(c => char.IsControl(c) && c != '\t'))
        {
            return Fail("Share URI contains invalid control characters.");
        }

        var schemeIdx = trimmed.IndexOf("://", StringComparison.Ordinal);
        if (schemeIdx <= 0)
        {
            return Fail("Missing protocol scheme (expected e.g. vless://, vmess://, trojan://).");
        }

        var scheme = trimmed[..schemeIdx].ToLowerInvariant();
        try
        {
            var result = scheme switch
            {
                "vless" => ParseVlessOrTrojan(trimmed, ProtocolType.Vless),
                "trojan" => ParseVlessOrTrojan(trimmed, ProtocolType.Trojan),
                "vmess" => ParseVmess(trimmed),
                "ss" => ParseShadowsocks(trimmed),
                "hysteria2" or "hy2" => ParseHysteria2(trimmed),
                "tuic" => ParseTuic(trimmed),
                "socks" or "socks5" => ParseBasicProxy(trimmed, ProtocolType.Socks5),
                "http" => ParseBasicProxy(trimmed, ProtocolType.Http),
                "https" => ParseBasicProxy(trimmed, ProtocolType.Https),
                "wg" or "wireguard" => ParseWireGuard(trimmed),
                "ssh" => ParseSsh(trimmed),
                _ => Fail($"Unsupported protocol scheme '{scheme}://'.")
            };

            if (result.Success && result.Value is not null)
            {
                result.Value.RawShareUri = trimmed;
                var validationErrors = ServerProfileValidator.Validate(result.Value);
                if (validationErrors.Count > 0)
                {
                    return new ParseResult<ServerProfile>(false, result.Value, validationErrors, result.Warnings);
                }
            }

            return result;
        }
        catch (Exception ex) when (ex is UriFormatException or FormatException or JsonException or ArgumentException)
        {
            return Fail($"Malformed {scheme} URI: {ex.Message}");
        }
    }

    public IReadOnlyList<ParseResult<ServerProfile>> ParseMultiple(string content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return [];
        }

        var lines = content.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var results = new List<ParseResult<ServerProfile>>();
        foreach (var line in lines)
        {
            if (line.StartsWith('#'))
            {
                continue;
            }
            results.Add(ParseUri(line));
        }

        return results;
    }

    public string ToShareUri(ServerProfile server)
    {
        var name = Uri.EscapeDataString(string.IsNullOrWhiteSpace(server.Name) ? $"{server.Address}:{server.Port}" : server.Name);
        var host = FormatHostForUri(server.Address);

        return server.Protocol switch
        {
            ProtocolType.Vless => BuildQueryUri("vless", server.Uuid ?? "", null, host, server.Port, BuildStandardQuery(server), name),
            ProtocolType.Trojan => BuildQueryUri("trojan", server.Password ?? "", null, host, server.Port, BuildStandardQuery(server), name),
            ProtocolType.Vmess => BuildVmessJsonUri(server),
            ProtocolType.Shadowsocks => BuildShadowsocksUri(server, host, name),
            ProtocolType.Hysteria2 => BuildHysteria2Uri(server, host, name),
            ProtocolType.Tuic => BuildTuicUri(server, host, name),
            ProtocolType.Socks5 => BuildQueryUri("socks5", server.Username, server.Password, host, server.Port, [], name),
            ProtocolType.Http => BuildQueryUri("http", server.Username, server.Password, host, server.Port, [], name),
            ProtocolType.Https => BuildQueryUri("https", server.Username, server.Password, host, server.Port, [], name),
            ProtocolType.WireGuard => BuildWireGuardUri(server, host, name),
            ProtocolType.Ssh => BuildQueryUri("ssh", server.Username, server.Password, host, server.Port, [], name),
            _ => server.RawShareUri ?? string.Empty
        };
    }

    private static ParseResult<ServerProfile> ParseVlessOrTrojan(string raw, ProtocolType protocol)
    {
        var uri = new Uri(raw);
        var query = HttpUtility.ParseQueryString(uri.Query);
        var warnings = new List<string>();
        var unsupported = new List<string>();

        var userInfo = Uri.UnescapeDataString(uri.UserInfo);
        var profile = new ServerProfile
        {
            Protocol = protocol,
            Address = uri.Host.Trim('[', ']'),
            Port = uri.Port > 0 ? uri.Port : 443,
            Name = DecodeFragment(uri.Fragment, $"{uri.Host}:{uri.Port}"),
            Uuid = protocol == ProtocolType.Vless ? userInfo : null,
            Password = protocol == ProtocolType.Trojan ? userInfo : null
        };

        var knownKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "type", "security", "sni", "alpn", "fp", "pbk", "sid", "spx", "flow",
            "encryption", "host", "path", "serviceName", "mode", "headerType",
            "allowInsecure", "insecure", "mux", "extra", "pcs", "pinSHA256", "vcn"
        };

        profile.Transport = ParseTransport(query["type"]);
        profile.Security = ParseSecurity(query["security"], protocol == ProtocolType.Trojan ? SecurityType.Tls : SecurityType.None);
        profile.Sni = NullIfEmpty(query["sni"]);
        profile.Alpn = SplitCsv(query["alpn"]);
        profile.Fingerprint = NullIfEmpty(query["fp"]);
        profile.RealityPublicKey = NullIfEmpty(query["pbk"]);
        profile.RealityShortId = NullIfEmpty(query["sid"]);
        profile.RealitySpiderX = NullIfEmpty(query["spx"]);
        profile.Flow = NullIfEmpty(query["flow"]);
        profile.Encryption = NullIfEmpty(query["encryption"]);
        profile.Host = NullIfEmpty(query["host"]);
        profile.Path = NullIfEmpty(query["path"]);
        profile.ServiceName = NullIfEmpty(query["serviceName"]);
        profile.TransportMode = NullIfEmpty(query["mode"]);
        profile.HeaderType = NullIfEmpty(query["headerType"]);
        profile.AllowInsecure = ParseBool(query["allowInsecure"]) || ParseBool(query["insecure"]);
        profile.PinnedCertSha256 = NullIfEmpty(query["pcs"]) ?? NullIfEmpty(query["pinSHA256"]);
        profile.VerifyPeerCertByName = NullIfEmpty(query["vcn"]);
        if (profile.AllowInsecure)
        {
            warnings.Add("Server enables 'allowInsecure'; TLS certificate verification is weakened.");
        }

        CollectUnknownQueryKeys(query, knownKeys, unsupported);
        profile.UnsupportedParameters = unsupported;
        if (unsupported.Count > 0)
        {
            warnings.Add($"Unrecognized parameters: {string.Join(", ", unsupported)}");
        }

        return new ParseResult<ServerProfile>(true, profile, [], warnings);
    }

    private static ParseResult<ServerProfile> ParseVmess(string raw)
    {
        var payload = raw["vmess://".Length..].Trim();
        var hashIdx = payload.IndexOf('#');
        var fragmentName = hashIdx >= 0 ? Uri.UnescapeDataString(payload[(hashIdx + 1)..]) : null;
        if (hashIdx >= 0)
        {
            payload = payload[..hashIdx];
        }

        // Support URI-style vmess://uuid@host:port?... as fallback
        if (payload.Contains('@') && payload.Contains(':'))
        {
            var uri = new Uri(raw);
            var q = HttpUtility.ParseQueryString(uri.Query);
            var prof = new ServerProfile
            {
                Protocol = ProtocolType.Vmess,
                Address = uri.Host.Trim('[', ']'),
                Port = uri.Port > 0 ? uri.Port : 443,
                Uuid = Uri.UnescapeDataString(uri.UserInfo),
                Name = DecodeFragment(uri.Fragment, $"{uri.Host}:{uri.Port}"),
                Transport = ParseTransport(q["type"]),
                Security = ParseSecurity(q["security"], SecurityType.None),
                Sni = NullIfEmpty(q["sni"]),
                Host = NullIfEmpty(q["host"]),
                Path = NullIfEmpty(q["path"]),
                Alpn = SplitCsv(q["alpn"]),
                Fingerprint = NullIfEmpty(q["fp"]),
                Encryption = NullIfEmpty(q["encryption"]) ?? "auto"
            };
            return new ParseResult<ServerProfile>(true, prof, [], []);
        }

        var jsonText = DecodeBase64Flexible(payload);
        using var doc = JsonDocument.Parse(jsonText);
        var root = doc.RootElement;
        var warnings = new List<string>();
        var unsupported = new List<string>();

        var knownKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "v", "ps", "add", "port", "id", "aid", "scy", "net", "type", "host", "path",
            "tls", "sni", "alpn", "fp", "allowInsecure", "insecure"
        };

        foreach (var prop in root.EnumerateObject())
        {
            if (!knownKeys.Contains(prop.Name))
            {
                unsupported.Add(prop.Name);
            }
        }

        var address = GetJsonString(root, "add") ?? string.Empty;
        var port = GetJsonInt(root, "port") ?? 443;
        var net = GetJsonString(root, "net");
        var tls = GetJsonString(root, "tls");

        var profile = new ServerProfile
        {
            Protocol = ProtocolType.Vmess,
            Name = GetJsonString(root, "ps") ?? fragmentName ?? $"{address}:{port}",
            Address = address,
            Port = port,
            Uuid = GetJsonString(root, "id"),
            AlterId = GetJsonInt(root, "aid") ?? 0,
            Encryption = GetJsonString(root, "scy") ?? "auto",
            Transport = ParseTransport(net),
            HeaderType = GetJsonString(root, "type"),
            Host = NullIfEmpty(GetJsonString(root, "host")),
            Path = NullIfEmpty(GetJsonString(root, "path")),
            Security = string.Equals(tls, "tls", StringComparison.OrdinalIgnoreCase) ? SecurityType.Tls : SecurityType.None,
            Sni = NullIfEmpty(GetJsonString(root, "sni")),
            Alpn = SplitCsv(GetJsonString(root, "alpn")),
            Fingerprint = NullIfEmpty(GetJsonString(root, "fp")),
            AllowInsecure = GetJsonBool(root, "allowInsecure") || GetJsonBool(root, "insecure"),
            UnsupportedParameters = unsupported
        };

        if (unsupported.Count > 0)
        {
            warnings.Add($"Unrecognized VMess fields: {string.Join(", ", unsupported)}");
        }

        return new ParseResult<ServerProfile>(true, profile, [], warnings);
    }

    private static ParseResult<ServerProfile> ParseShadowsocks(string raw)
    {
        // Supports SIP002 ss://base64(method:password)@host:port/?plugin=...#name
        // and legacy ss://base64(method:password@host:port)#name
        var rest = raw["ss://".Length..];
        var hashIdx = rest.IndexOf('#');
        var name = hashIdx >= 0 ? Uri.UnescapeDataString(rest[(hashIdx + 1)..]) : string.Empty;
        if (hashIdx >= 0)
        {
            rest = rest[..hashIdx];
        }

        string? queryPart = null;
        var qIdx = rest.IndexOf('?');
        if (qIdx >= 0)
        {
            queryPart = rest[(qIdx + 1)..];
            rest = rest[..qIdx];
        }

        string method;
        string password;
        string host;
        int port;

        var atIdx = rest.LastIndexOf('@');
        if (atIdx >= 0)
        {
            var userPart = rest[..atIdx];
            var hostPortPart = rest[(atIdx + 1)..].TrimEnd('/');
            var decodedUser = userPart.Contains(':') ? Uri.UnescapeDataString(userPart) : DecodeBase64Flexible(userPart);
            var colonIdx = decodedUser.IndexOf(':');
            if (colonIdx <= 0)
            {
                return Fail("Invalid Shadowsocks userinfo; expected method:password.");
            }
            method = decodedUser[..colonIdx];
            password = decodedUser[(colonIdx + 1)..];
            (host, port) = ParseHostPort(hostPortPart);
        }
        else
        {
            var decoded = DecodeBase64Flexible(rest.TrimEnd('/'));
            var legacyAt = decoded.LastIndexOf('@');
            if (legacyAt <= 0)
            {
                return Fail("Invalid legacy Shadowsocks URI.");
            }
            var cred = decoded[..legacyAt];
            var hp = decoded[(legacyAt + 1)..];
            var colonIdx = cred.IndexOf(':');
            if (colonIdx <= 0)
            {
                return Fail("Invalid Shadowsocks method:password.");
            }
            method = cred[..colonIdx];
            password = cred[(colonIdx + 1)..];
            (host, port) = ParseHostPort(hp);
        }

        var warnings = new List<string>();
        var unsupported = new List<string>();
        if (!string.IsNullOrWhiteSpace(queryPart))
        {
            var q = HttpUtility.ParseQueryString(queryPart);
            foreach (var key in q.AllKeys.Where(k => k is not null))
            {
                if (string.Equals(key, "plugin", StringComparison.OrdinalIgnoreCase))
                {
                    unsupported.Add($"plugin={q[key]}");
                    warnings.Add($"Shadowsocks SIP003 plugin '{q[key]}' is noted; verify core support.");
                }
                else
                {
                    unsupported.Add(key!);
                }
            }
        }

        var profile = new ServerProfile
        {
            Protocol = ProtocolType.Shadowsocks,
            Name = string.IsNullOrWhiteSpace(name) ? $"{host}:{port}" : name,
            Address = host,
            Port = port,
            Method = method,
            Password = password,
            UnsupportedParameters = unsupported
        };

        return new ParseResult<ServerProfile>(true, profile, [], warnings);
    }

    private static ParseResult<ServerProfile> ParseHysteria2(string raw)
    {
        var normalized = raw.StartsWith("hy2://", StringComparison.OrdinalIgnoreCase)
            ? "hysteria2://" + raw["hy2://".Length..]
            : raw;

        var uri = new Uri(normalized);
        var q = HttpUtility.ParseQueryString(uri.Query);
        var unsupported = new List<string>();
        var warnings = new List<string>();
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "sni", "insecure", "allowInsecure", "obfs", "obfs-password", "upmbps", "downmbps", "alpn", "pinSHA256", "mport"
        };

        var profile = new ServerProfile
        {
            Protocol = ProtocolType.Hysteria2,
            Name = DecodeFragment(uri.Fragment, $"{uri.Host}:{uri.Port}"),
            Address = uri.Host.Trim('[', ']'),
            Port = uri.Port > 0 ? uri.Port : 443,
            Password = Uri.UnescapeDataString(uri.UserInfo),
            Security = SecurityType.Tls,
            Transport = TransportType.Quic,
            Sni = NullIfEmpty(q["sni"]),
            AllowInsecure = ParseBool(q["insecure"]) || ParseBool(q["allowInsecure"]),
            ObfsType = NullIfEmpty(q["obfs"]),
            ObfsPassword = NullIfEmpty(q["obfs-password"]),
            UpMbps = ParseNullableInt(q["upmbps"]),
            DownMbps = ParseNullableInt(q["downmbps"]),
            Alpn = SplitCsv(q["alpn"])
        };

        CollectUnknownQueryKeys(q, known, unsupported);
        profile.UnsupportedParameters = unsupported;
        if (unsupported.Count > 0)
        {
            warnings.Add($"Unrecognized Hysteria2 parameters: {string.Join(", ", unsupported)}");
        }

        return new ParseResult<ServerProfile>(true, profile, [], warnings);
    }

    private static ParseResult<ServerProfile> ParseTuic(string raw)
    {
        var uri = new Uri(raw);
        var q = HttpUtility.ParseQueryString(uri.Query);
        var unsupported = new List<string>();
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "congestion_control", "udp_relay_mode", "alpn", "sni", "allow_insecure", "insecure", "disable_sni", "zero_rtt_handshake"
        };

        var parts = uri.UserInfo.Split(':', 2);
        var uuid = Uri.UnescapeDataString(parts[0]);
        var pass = parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : string.Empty;

        var profile = new ServerProfile
        {
            Protocol = ProtocolType.Tuic,
            Name = DecodeFragment(uri.Fragment, $"{uri.Host}:{uri.Port}"),
            Address = uri.Host.Trim('[', ']'),
            Port = uri.Port > 0 ? uri.Port : 443,
            Uuid = uuid,
            Password = pass,
            Security = SecurityType.Tls,
            Transport = TransportType.Quic,
            CongestionControl = NullIfEmpty(q["congestion_control"]) ?? "bbr",
            UdpRelayMode = NullIfEmpty(q["udp_relay_mode"]) ?? "native",
            Alpn = SplitCsv(q["alpn"]),
            Sni = NullIfEmpty(q["sni"]),
            AllowInsecure = ParseBool(q["allow_insecure"]) || ParseBool(q["insecure"]),
            ZeroRttHandshake = ParseBool(q["zero_rtt_handshake"])
        };

        CollectUnknownQueryKeys(q, known, unsupported);
        profile.UnsupportedParameters = unsupported;
        return new ParseResult<ServerProfile>(true, profile, [], []);
    }

    private static ParseResult<ServerProfile> ParseBasicProxy(string raw, ProtocolType protocol)
    {
        var uri = new Uri(raw);
        var parts = uri.UserInfo.Split(':', 2);
        var user = parts.Length > 0 && !string.IsNullOrEmpty(parts[0]) ? Uri.UnescapeDataString(parts[0]) : null;
        var pass = parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : null;

        // Support base64-encoded userinfo in socks:// links (e.g. Telegram/v2rayN format)
        if (user is not null && pass is null && !uri.UserInfo.Contains(':'))
        {
            try
            {
                var decoded = DecodeBase64Flexible(user);
                if (decoded.Contains(':'))
                {
                    var dParts = decoded.Split(':', 2);
                    user = dParts[0];
                    pass = dParts[1];
                }
            }
            catch
            {
                // Keep literal username if not base64
            }
        }

        var profile = new ServerProfile
        {
            Protocol = protocol,
            Name = DecodeFragment(uri.Fragment, $"{uri.Host}:{uri.Port}"),
            Address = uri.Host.Trim('[', ']'),
            Port = uri.Port > 0 ? uri.Port : (protocol == ProtocolType.Socks5 ? 1080 : protocol == ProtocolType.Https ? 443 : 8080),
            Username = user,
            Password = pass,
            Security = protocol == ProtocolType.Https ? SecurityType.Tls : SecurityType.None
        };

        return new ParseResult<ServerProfile>(true, profile, [], []);
    }

    private static ParseResult<ServerProfile> ParseWireGuard(string raw)
    {
        var normalized = raw.StartsWith("wg://", StringComparison.OrdinalIgnoreCase)
            ? "wireguard://" + raw["wg://".Length..]
            : raw;
        var uri = new Uri(normalized);
        var q = HttpUtility.ParseQueryString(uri.Query);

        var profile = new ServerProfile
        {
            Protocol = ProtocolType.WireGuard,
            Name = DecodeFragment(uri.Fragment, $"WG {uri.Host}:{uri.Port}"),
            Address = uri.Host.Trim('[', ']'),
            Port = uri.Port > 0 ? uri.Port : 51820,
            WireGuardPrivateKey = Uri.UnescapeDataString(uri.UserInfo),
            WireGuardPeerPublicKey = NullIfEmpty(q["publickey"]) ?? NullIfEmpty(q["peer_public_key"]),
            WireGuardPresharedKey = NullIfEmpty(q["presharedkey"]),
            WireGuardLocalAddresses = SplitCsv(q["address"]),
            WireGuardMtu = ParseNullableInt(q["mtu"]) ?? 1420
        };

        if (profile.WireGuardLocalAddresses.Count == 0)
        {
            profile.WireGuardLocalAddresses.Add("172.16.0.2/32");
        }

        if (!string.IsNullOrWhiteSpace(q["reserved"]))
        {
            var bytes = q["reserved"]!.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(s => byte.TryParse(s, out var b) ? b : (byte)0)
                .ToArray();
            if (bytes.Length == 3)
            {
                profile.WireGuardReserved = bytes;
            }
        }

        return new ParseResult<ServerProfile>(true, profile, [], []);
    }

    private static ParseResult<ServerProfile> ParseSsh(string raw)
    {
        var uri = new Uri(raw);
        var q = HttpUtility.ParseQueryString(uri.Query);
        var parts = uri.UserInfo.Split(':', 2);

        var profile = new ServerProfile
        {
            Protocol = ProtocolType.Ssh,
            Name = DecodeFragment(uri.Fragment, $"SSH {uri.Host}:{uri.Port}"),
            Address = uri.Host.Trim('[', ']'),
            Port = uri.Port > 0 ? uri.Port : 22,
            Username = parts.Length > 0 ? Uri.UnescapeDataString(parts[0]) : null,
            Password = parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : null,
            SshPrivateKey = NullIfEmpty(q["pk"]),
            SshHostKey = NullIfEmpty(q["hk"])
        };

        return new ParseResult<ServerProfile>(true, profile, [], []);
    }

    private static List<KeyValuePair<string, string>> BuildStandardQuery(ServerProfile s)
    {
        var list = new List<KeyValuePair<string, string>>
        {
            new("type", TransportToString(s.Transport)),
            new("security", SecurityToString(s.Security))
        };

        AddIfNotEmpty(list, "sni", s.Sni);
        if (s.Alpn.Count > 0) AddIfNotEmpty(list, "alpn", string.Join(",", s.Alpn));
        AddIfNotEmpty(list, "fp", s.Fingerprint);
        AddIfNotEmpty(list, "flow", s.Flow);
        AddIfNotEmpty(list, "encryption", s.Encryption);
        AddIfNotEmpty(list, "host", s.Host);
        AddIfNotEmpty(list, "path", s.Path);
        AddIfNotEmpty(list, "serviceName", s.ServiceName);
        AddIfNotEmpty(list, "mode", s.TransportMode);
        AddIfNotEmpty(list, "headerType", s.HeaderType);
        AddIfNotEmpty(list, "pbk", s.RealityPublicKey);
        AddIfNotEmpty(list, "sid", s.RealityShortId);
        AddIfNotEmpty(list, "spx", s.RealitySpiderX);
        if (s.AllowInsecure) list.Add(new("allowInsecure", "1"));
        AddIfNotEmpty(list, "pcs", s.PinnedCertSha256);
        AddIfNotEmpty(list, "vcn", s.VerifyPeerCertByName);
        return list;
    }

    private static string BuildVmessJsonUri(ServerProfile s)
    {
        var obj = new Dictionary<string, object?>
        {
            ["v"] = "2",
            ["ps"] = s.Name,
            ["add"] = s.Address,
            ["port"] = s.Port,
            ["id"] = s.Uuid,
            ["aid"] = s.AlterId,
            ["scy"] = s.Encryption ?? "auto",
            ["net"] = TransportToString(s.Transport),
            ["type"] = s.HeaderType ?? "none",
            ["host"] = s.Host ?? string.Empty,
            ["path"] = s.Path ?? string.Empty,
            ["tls"] = s.Security == SecurityType.Tls ? "tls" : string.Empty,
            ["sni"] = s.Sni ?? string.Empty,
            ["alpn"] = string.Join(",", s.Alpn),
            ["fp"] = s.Fingerprint ?? string.Empty
        };
        var json = JsonSerializer.Serialize(obj);
        return "vmess://" + Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
    }

    private static string BuildShadowsocksUri(ServerProfile s, string host, string encodedName)
    {
        var cred = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{s.Method}:{s.Password}"));
        return $"ss://{cred}@{host}:{s.Port}#{encodedName}";
    }

    private static string BuildHysteria2Uri(ServerProfile s, string host, string encodedName)
    {
        var q = new List<KeyValuePair<string, string>>();
        AddIfNotEmpty(q, "sni", s.Sni);
        if (s.AllowInsecure) q.Add(new("insecure", "1"));
        AddIfNotEmpty(q, "obfs", s.ObfsType);
        AddIfNotEmpty(q, "obfs-password", s.ObfsPassword);
        if (s.UpMbps.HasValue) q.Add(new("upmbps", s.UpMbps.Value.ToString()));
        if (s.DownMbps.HasValue) q.Add(new("downmbps", s.DownMbps.Value.ToString()));
        if (s.Alpn.Count > 0) q.Add(new("alpn", string.Join(",", s.Alpn)));
        return BuildQueryUri("hysteria2", s.Password, null, host, s.Port, q, encodedName);
    }

    private static string BuildTuicUri(ServerProfile s, string host, string encodedName)
    {
        var q = new List<KeyValuePair<string, string>>();
        AddIfNotEmpty(q, "congestion_control", s.CongestionControl);
        AddIfNotEmpty(q, "udp_relay_mode", s.UdpRelayMode);
        AddIfNotEmpty(q, "sni", s.Sni);
        if (s.Alpn.Count > 0) q.Add(new("alpn", string.Join(",", s.Alpn)));
        if (s.AllowInsecure) q.Add(new("allow_insecure", "1"));
        if (s.ZeroRttHandshake) q.Add(new("zero_rtt_handshake", "1"));
        return BuildQueryUri("tuic", s.Uuid, s.Password, host, s.Port, q, encodedName);
    }

    private static string BuildWireGuardUri(ServerProfile s, string host, string encodedName)
    {
        var q = new List<KeyValuePair<string, string>>();
        AddIfNotEmpty(q, "publickey", s.WireGuardPeerPublicKey);
        AddIfNotEmpty(q, "presharedkey", s.WireGuardPresharedKey);
        if (s.WireGuardLocalAddresses.Count > 0) q.Add(new("address", string.Join(",", s.WireGuardLocalAddresses)));
        q.Add(new("mtu", s.WireGuardMtu.ToString()));
        if (s.WireGuardReserved is { Length: 3 }) q.Add(new("reserved", string.Join(",", s.WireGuardReserved)));
        return BuildQueryUri("wireguard", s.WireGuardPrivateKey, null, host, s.Port, q, encodedName);
    }

    private static string BuildQueryUri(
        string scheme,
        string? user,
        string? pass,
        string host,
        int port,
        List<KeyValuePair<string, string>> query,
        string encodedName)
    {
        var sb = new StringBuilder($"{scheme}://");
        if (!string.IsNullOrEmpty(user))
        {
            sb.Append(Uri.EscapeDataString(user));
            if (!string.IsNullOrEmpty(pass))
            {
                sb.Append(':').Append(Uri.EscapeDataString(pass));
            }
            sb.Append('@');
        }
        sb.Append(host).Append(':').Append(port);
        if (query.Count > 0)
        {
            sb.Append('?').Append(string.Join("&", query.Select(kv => $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value)}")));
        }
        sb.Append('#').Append(encodedName);
        return sb.ToString();
    }

    private static string FormatHostForUri(string address)
        => address.Contains(':') && !address.StartsWith('[') ? $"[{address}]" : address;

    private static (string Host, int Port) ParseHostPort(string hostPort)
    {
        if (hostPort.StartsWith('['))
        {
            var endBracket = hostPort.IndexOf(']');
            if (endBracket < 0) throw new FormatException("Unclosed IPv6 bracket.");
            var host = hostPort[1..endBracket];
            var portStr = hostPort[(endBracket + 2)..];
            return (host, int.Parse(portStr));
        }

        var colon = hostPort.LastIndexOf(':');
        if (colon <= 0) throw new FormatException("Expected host:port.");
        return (hostPort[..colon], int.Parse(hostPort[(colon + 1)..]));
    }

    private static TransportType ParseTransport(string? net) => net?.ToLowerInvariant() switch
    {
        "ws" or "websocket" => TransportType.WebSocket,
        "grpc" => TransportType.Grpc,
        "httpupgrade" => TransportType.HttpUpgrade,
        "xhttp" or "splithttp" => TransportType.XHttp,
        "quic" => TransportType.Quic,
        "kcp" => TransportType.Kcp,
        "http" or "h2" => TransportType.Tcp,
        "raw" => TransportType.Raw,
        _ => TransportType.Tcp
    };

    private static string TransportToString(TransportType t) => t switch
    {
        TransportType.WebSocket => "ws",
        TransportType.Grpc => "grpc",
        TransportType.HttpUpgrade => "httpupgrade",
        TransportType.XHttp => "xhttp",
        TransportType.Quic => "quic",
        TransportType.Kcp => "kcp",
        TransportType.Raw => "raw",
        _ => "tcp"
    };

    private static SecurityType ParseSecurity(string? sec, SecurityType fallback) => sec?.ToLowerInvariant() switch
    {
        "tls" => SecurityType.Tls,
        "reality" => SecurityType.Reality,
        "xtls" => SecurityType.Xtls,
        "none" or "" => fallback,
        _ => fallback
    };

    private static string SecurityToString(SecurityType s) => s switch
    {
        SecurityType.Tls => "tls",
        SecurityType.Reality => "reality",
        SecurityType.Xtls => "xtls",
        _ => "none"
    };

    private static void CollectUnknownQueryKeys(NameValueCollection query, HashSet<string> known, List<string> target)
    {
        foreach (var key in query.AllKeys)
        {
            if (key is not null && !known.Contains(key))
            {
                target.Add(key);
            }
        }
    }

    private static string DecodeFragment(string fragment, string fallback)
    {
        if (string.IsNullOrWhiteSpace(fragment))
        {
            return fallback;
        }
        var clean = fragment.TrimStart('#');
        var decoded = Uri.UnescapeDataString(clean).Trim();
        return string.IsNullOrWhiteSpace(decoded) ? fallback : decoded;
    }

    public static string DecodeBase64Flexible(string input)
    {
        var s = input.Trim().Replace('-', '+').Replace('_', '/');
        switch (s.Length % 4)
        {
            case 2: s += "=="; break;
            case 3: s += "="; break;
        }
        return Encoding.UTF8.GetString(Convert.FromBase64String(s));
    }

    private static List<string> SplitCsv(string? val)
        => string.IsNullOrWhiteSpace(val)
            ? []
            : [.. val.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    private static string? NullIfEmpty(string? val)
        => string.IsNullOrWhiteSpace(val) ? null : val.Trim();

    private static bool ParseBool(string? val)
        => string.Equals(val, "1", StringComparison.Ordinal) ||
           string.Equals(val, "true", StringComparison.OrdinalIgnoreCase);

    private static int? ParseNullableInt(string? val)
        => int.TryParse(val, out var n) ? n : null;

    private static string? GetJsonString(JsonElement el, string prop)
    {
        if (!el.TryGetProperty(prop, out var val)) return null;
        return val.ValueKind switch
        {
            JsonValueKind.String => val.GetString(),
            JsonValueKind.Number => val.GetRawText(),
            _ => null
        };
    }

    private static int? GetJsonInt(JsonElement el, string prop)
    {
        if (!el.TryGetProperty(prop, out var val)) return null;
        if (val.ValueKind == JsonValueKind.Number && val.TryGetInt32(out var n)) return n;
        if (val.ValueKind == JsonValueKind.String && int.TryParse(val.GetString(), out var s)) return s;
        return null;
    }

    private static bool GetJsonBool(JsonElement el, string prop)
    {
        if (!el.TryGetProperty(prop, out var val)) return false;
        return val.ValueKind == JsonValueKind.True ||
               (val.ValueKind == JsonValueKind.String && ParseBool(val.GetString())) ||
               (val.ValueKind == JsonValueKind.Number && val.TryGetInt32(out var n) && n == 1);
    }

    private static void AddIfNotEmpty(List<KeyValuePair<string, string>> list, string key, string? val)
    {
        if (!string.IsNullOrWhiteSpace(val))
        {
            list.Add(new(key, val));
        }
    }

    private static ParseResult<ServerProfile> Fail(string error)
        => new(false, null, [error], []);
}
