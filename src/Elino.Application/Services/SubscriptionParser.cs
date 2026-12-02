using System.Text.Json;
using Elino.Domain.Entities;
using Elino.Domain.Enums;
using Elino.Domain.Interfaces;
using Elino.Domain.Models;
using YamlDotNet.RepresentationModel;

namespace Elino.Application.Services;

/// <summary>
/// Parses subscription payloads in plain-text URI lists, Base64 URI lists,
/// Clash/Mihomo YAML, and JSON outbound collections.
/// Explicitly reports unsupported fields without silently failing.
/// </summary>
public sealed class SubscriptionParser(IServerUriParser uriParser) : ISubscriptionParser
{
    private const int MaxServersPerPayload = 5000;

    public ParseResult<IReadOnlyList<ServerProfile>> ParsePayload(string rawContent, string? sourceFormatHint = null)
    {
        if (string.IsNullOrWhiteSpace(rawContent))
        {
            return new(false, [], ["Subscription response body is empty."], []);
        }

        var trimmed = rawContent.Trim();
        var errors = new List<string>();
        var warnings = new List<string>();
        var profiles = new List<ServerProfile>();

        // 1. JSON format (array of objects or { outbounds: [...] })
        if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
        {
            return ParseJsonPayload(trimmed);
        }

        // 2. Clash YAML format (contains 'proxies:' mapping)
        if (LooksLikeClashYaml(trimmed, sourceFormatHint))
        {
            return ParseClashYaml(trimmed);
        }

        // 3. Plain-text or Base64 URI list
        var textToParse = trimmed;
        if (!ContainsShareScheme(trimmed))
        {
            try
            {
                textToParse = ServerUriParser.DecodeBase64Flexible(trimmed);
            }
            catch (FormatException)
            {
                return new(false, [], ["Content is neither a supported URI list, Base64 payload, Clash YAML, nor JSON."], []);
            }
        }

        if (textToParse.TrimStart().StartsWith("proxies:", StringComparison.OrdinalIgnoreCase))
        {
            return ParseClashYaml(textToParse);
        }

        var parsed = uriParser.ParseMultiple(textToParse);
        foreach (var item in parsed.Take(MaxServersPerPayload))
        {
            if (item.Success && item.Value is not null)
            {
                profiles.Add(item.Value);
                warnings.AddRange(item.Warnings);
            }
            else
            {
                errors.AddRange(item.Errors);
            }
        }

        if (profiles.Count == 0 && errors.Count == 0)
        {
            errors.Add("No valid server configurations were found in the subscription payload.");
        }

        return new(profiles.Count > 0, profiles, errors, warnings.Distinct().ToList());
    }

    private ParseResult<IReadOnlyList<ServerProfile>> ParseJsonPayload(string json)
    {
        var profiles = new List<ServerProfile>();
        var errors = new List<string>();
        var warnings = new List<string>();

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            IEnumerable<JsonElement> elements = root.ValueKind == JsonValueKind.Array
                ? root.EnumerateArray()
                : root.TryGetProperty("outbounds", out var obs) && obs.ValueKind == JsonValueKind.Array
                    ? obs.EnumerateArray()
                    : [root];

            foreach (var el in elements.Take(MaxServersPerPayload))
            {
                if (el.ValueKind != JsonValueKind.Object) continue;

                // Try sing-box/xray outbound JSON mapping
                var typeStr = GetStr(el, "type") ?? GetStr(el, "protocol");
                if (string.IsNullOrWhiteSpace(typeStr)) continue;

                if (typeStr.Equals("direct", StringComparison.OrdinalIgnoreCase) ||
                    typeStr.Equals("block", StringComparison.OrdinalIgnoreCase) ||
                    typeStr.Equals("blackhole", StringComparison.OrdinalIgnoreCase) ||
                    typeStr.Equals("freedom", StringComparison.OrdinalIgnoreCase) ||
                    typeStr.Equals("dns", StringComparison.OrdinalIgnoreCase) ||
                    typeStr.Equals("selector", StringComparison.OrdinalIgnoreCase) ||
                    typeStr.Equals("urltest", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var server = MapJsonOutbound(el, typeStr, warnings);
                if (server is not null)
                {
                    profiles.Add(server);
                }
            }
        }
        catch (JsonException ex)
        {
            errors.Add($"Invalid JSON subscription payload: {ex.Message}");
        }

        if (profiles.Count == 0 && errors.Count == 0)
        {
            errors.Add("No proxy outbounds found in JSON payload.");
        }

        return new(profiles.Count > 0, profiles, errors, warnings.Distinct().ToList());
    }

    private static ServerProfile? MapJsonOutbound(JsonElement el, string typeStr, List<string> warnings)
    {
        var protocol = typeStr.ToLowerInvariant() switch
        {
            "vless" => ProtocolType.Vless,
            "vmess" => ProtocolType.Vmess,
            "trojan" => ProtocolType.Trojan,
            "shadowsocks" or "ss" => ProtocolType.Shadowsocks,
            "hysteria2" or "hy2" => ProtocolType.Hysteria2,
            "tuic" => ProtocolType.Tuic,
            "socks" or "socks5" => ProtocolType.Socks5,
            "http" => ProtocolType.Http,
            "wireguard" => ProtocolType.WireGuard,
            "ssh" => ProtocolType.Ssh,
            _ => ProtocolType.Other
        };

        if (protocol == ProtocolType.Other)
        {
            warnings.Add($"Unsupported JSON outbound type '{typeStr}' skipped.");
            return null;
        }

        var address = GetStr(el, "server") ?? GetStr(el, "address") ?? string.Empty;
        var port = GetInt(el, "server_port") ?? GetInt(el, "port") ?? 443;
        if (string.IsNullOrWhiteSpace(address))
        {
            return null;
        }

        var profile = new ServerProfile
        {
            Protocol = protocol,
            Name = GetStr(el, "tag") ?? GetStr(el, "name") ?? $"{address}:{port}",
            Address = address,
            Port = port,
            Uuid = GetStr(el, "uuid"),
            Password = GetStr(el, "password"),
            Username = GetStr(el, "username") ?? GetStr(el, "user"),
            Method = GetStr(el, "method"),
            Flow = GetStr(el, "flow")
        };

        if (el.TryGetProperty("tls", out var tlsEl) && tlsEl.ValueKind == JsonValueKind.Object)
        {
            if (GetBool(tlsEl, "enabled"))
            {
                profile.Security = tlsEl.TryGetProperty("reality", out var rEl) && GetBool(rEl, "enabled")
                    ? SecurityType.Reality
                    : SecurityType.Tls;
                profile.Sni = GetStr(tlsEl, "server_name");
                profile.AllowInsecure = GetBool(tlsEl, "insecure");
                if (tlsEl.TryGetProperty("utls", out var utls) && GetBool(utls, "enabled"))
                {
                    profile.Fingerprint = GetStr(utls, "fingerprint");
                }
                if (tlsEl.TryGetProperty("reality", out var reality))
                {
                    profile.RealityPublicKey = GetStr(reality, "public_key");
                    profile.RealityShortId = GetStr(reality, "short_id");
                }
            }
        }

        if (el.TryGetProperty("transport", out var trEl) && trEl.ValueKind == JsonValueKind.Object)
        {
            var trType = GetStr(trEl, "type");
            profile.Transport = trType?.ToLowerInvariant() switch
            {
                "ws" => TransportType.WebSocket,
                "grpc" => TransportType.Grpc,
                "httpupgrade" => TransportType.HttpUpgrade,
                "quic" => TransportType.Quic,
                _ => TransportType.Tcp
            };
            profile.Path = GetStr(trEl, "path");
            profile.ServiceName = GetStr(trEl, "service_name");
        }

        return profile;
    }

    private static ParseResult<IReadOnlyList<ServerProfile>> ParseClashYaml(string yamlText)
    {
        var profiles = new List<ServerProfile>();
        var errors = new List<string>();
        var warnings = new List<string>();

        try
        {
            using var reader = new StringReader(yamlText);
            var yaml = new YamlStream();
            yaml.Load(reader);
            if (yaml.Documents.Count == 0 || yaml.Documents[0].RootNode is not YamlMappingNode root)
            {
                return new(false, [], ["YAML document does not contain a root mapping."], []);
            }

            var proxiesKey = new YamlScalarNode("proxies");
            if (!root.Children.TryGetValue(proxiesKey, out var proxiesNode) || proxiesNode is not YamlSequenceNode seq)
            {
                return new(false, [], ["Clash YAML does not contain a 'proxies:' list."], []);
            }

            foreach (var item in seq.Children.OfType<YamlMappingNode>().Take(MaxServersPerPayload))
            {
                var p = MapClashNode(item, warnings);
                if (p is not null)
                {
                    profiles.Add(p);
                }
            }
        }
        catch (Exception ex)
        {
            errors.Add($"Failed to parse Clash YAML: {ex.Message}");
        }

        if (profiles.Count == 0 && errors.Count == 0)
        {
            errors.Add("No supported Clash proxy entries were found.");
        }

        return new(profiles.Count > 0, profiles, errors, warnings.Distinct().ToList());
    }

    private static ServerProfile? MapClashNode(YamlMappingNode node, List<string> warnings)
    {
        var type = YamlStr(node, "type")?.ToLowerInvariant();
        var name = YamlStr(node, "name") ?? "Unnamed";
        var server = YamlStr(node, "server");
        var port = int.TryParse(YamlStr(node, "port"), out var p) ? p : 0;

        if (string.IsNullOrWhiteSpace(type) || string.IsNullOrWhiteSpace(server) || port <= 0)
        {
            warnings.Add($"Skipped incomplete Clash node '{name}'.");
            return null;
        }

        var protocol = type switch
        {
            "vless" => ProtocolType.Vless,
            "vmess" => ProtocolType.Vmess,
            "trojan" => ProtocolType.Trojan,
            "ss" or "shadowsocks" => ProtocolType.Shadowsocks,
            "hysteria2" or "hy2" => ProtocolType.Hysteria2,
            "tuic" => ProtocolType.Tuic,
            "socks5" => ProtocolType.Socks5,
            "http" => ProtocolType.Http,
            "wireguard" => ProtocolType.WireGuard,
            _ => ProtocolType.Other
        };

        if (protocol == ProtocolType.Other)
        {
            warnings.Add($"Clash proxy '{name}' uses unsupported type '{type}'.");
            return null;
        }

        var profile = new ServerProfile
        {
            Name = name,
            Protocol = protocol,
            Address = server,
            Port = port,
            Uuid = YamlStr(node, "uuid"),
            Password = YamlStr(node, "password"),
            Username = YamlStr(node, "username"),
            Method = YamlStr(node, "cipher"),
            Flow = YamlStr(node, "flow"),
            Sni = YamlStr(node, "servername") ?? YamlStr(node, "sni"),
            Fingerprint = YamlStr(node, "client-fingerprint"),
            AllowInsecure = YamlBool(node, "skip-cert-verify"),
            AlterId = int.TryParse(YamlStr(node, "alterId"), out var aid) ? aid : 0
        };

        if (YamlBool(node, "tls") || protocol is ProtocolType.Trojan or ProtocolType.Hysteria2 or ProtocolType.Tuic)
        {
            profile.Security = SecurityType.Tls;
        }

        if (node.Children.TryGetValue(new YamlScalarNode("reality-opts"), out var rNode) && rNode is YamlMappingNode rMap)
        {
            profile.Security = SecurityType.Reality;
            profile.RealityPublicKey = YamlStr(rMap, "public-key");
            profile.RealityShortId = YamlStr(rMap, "short-id");
        }

        var net = YamlStr(node, "network")?.ToLowerInvariant();
        profile.Transport = net switch
        {
            "ws" => TransportType.WebSocket,
            "grpc" => TransportType.Grpc,
            "h2" or "http" => TransportType.Tcp,
            _ => protocol is ProtocolType.Hysteria2 or ProtocolType.Tuic ? TransportType.Quic : TransportType.Tcp
        };

        if (node.Children.TryGetValue(new YamlScalarNode("ws-opts"), out var wsNode) && wsNode is YamlMappingNode wsMap)
        {
            profile.Path = YamlStr(wsMap, "path");
            if (wsMap.Children.TryGetValue(new YamlScalarNode("headers"), out var hNode) && hNode is YamlMappingNode hMap)
            {
                profile.Host = YamlStr(hMap, "Host");
            }
        }

        if (node.Children.TryGetValue(new YamlScalarNode("grpc-opts"), out var gNode) && gNode is YamlMappingNode gMap)
        {
            profile.ServiceName = YamlStr(gMap, "grpc-service-name");
        }

        return profile;
    }

    private static bool LooksLikeClashYaml(string text, string? hint)
        => string.Equals(hint, "yaml", StringComparison.OrdinalIgnoreCase) ||
           text.Contains("proxies:", StringComparison.Ordinal) ||
           text.Contains("proxy-groups:", StringComparison.Ordinal);

    private static bool ContainsShareScheme(string text)
        => text.Contains("vless://", StringComparison.OrdinalIgnoreCase) ||
           text.Contains("vmess://", StringComparison.OrdinalIgnoreCase) ||
           text.Contains("trojan://", StringComparison.OrdinalIgnoreCase) ||
           text.Contains("ss://", StringComparison.OrdinalIgnoreCase) ||
           text.Contains("hysteria2://", StringComparison.OrdinalIgnoreCase) ||
           text.Contains("hy2://", StringComparison.OrdinalIgnoreCase) ||
           text.Contains("tuic://", StringComparison.OrdinalIgnoreCase) ||
           text.Contains("socks://", StringComparison.OrdinalIgnoreCase) ||
           text.Contains("socks5://", StringComparison.OrdinalIgnoreCase);

    private static string? YamlStr(YamlMappingNode map, string key)
        => map.Children.TryGetValue(new YamlScalarNode(key), out var node) && node is YamlScalarNode sc
            ? sc.Value
            : null;

    private static bool YamlBool(YamlMappingNode map, string key)
        => string.Equals(YamlStr(map, key), "true", StringComparison.OrdinalIgnoreCase);

    private static string? GetStr(JsonElement el, string prop)
        => el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int? GetInt(JsonElement el, string prop)
        => el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : null;

    private static bool GetBool(JsonElement el, string prop)
        => el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.True;
}
