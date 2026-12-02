using System.Net;
using System.Text.RegularExpressions;
using Elino.Domain.Entities;
using Elino.Domain.Enums;

namespace Elino.Application.Validation;

/// <summary>Validates server profiles, app settings, and routing rules before persistence or execution.</summary>
public static partial class ServerProfileValidator
{
    private static readonly HashSet<string> ValidShadowsocksMethods = new(StringComparer.OrdinalIgnoreCase)
    {
        "aes-128-gcm",
        "aes-256-gcm",
        "chacha20-ietf-poly1305",
        "xchacha20-ietf-poly1305",
        "2022-blake3-aes-128-gcm",
        "2022-blake3-aes-256-gcm",
        "2022-blake3-chacha20-poly1305",
        "none",
        "plain"
    };

    [GeneratedRegex(@"^[a-zA-Z0-9]([a-zA-Z0-9\-\.]*[a-zA-Z0-9])?$", RegexOptions.Compiled)]
    private static partial Regex HostnameRegex();

    public static IReadOnlyList<string> Validate(ServerProfile profile)
    {
        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(profile.Address))
        {
            errors.Add("Server address is required.");
        }
        else if (ContainsControlChars(profile.Address) ||
                 (!IPAddress.TryParse(profile.Address.Trim('[', ']'), out _) && !HostnameRegex().IsMatch(profile.Address.Trim())))
        {
            errors.Add($"Server address '{profile.Address}' is not a valid IP address or hostname.");
        }

        if (profile.Port is < 1 or > 65535)
        {
            errors.Add($"Port must be between 1 and 65535 (got {profile.Port}).");
        }

        switch (profile.Protocol)
        {
            case ProtocolType.Vless:
            case ProtocolType.Vmess:
                if (string.IsNullOrWhiteSpace(profile.Uuid))
                {
                    errors.Add($"{profile.Protocol} requires a UUID.");
                }
                else if (!Guid.TryParse(profile.Uuid, out _) && profile.Uuid.Length > 128)
                {
                    errors.Add("UUID format is invalid.");
                }
                break;

            case ProtocolType.Trojan:
            case ProtocolType.Hysteria2:
                if (string.IsNullOrWhiteSpace(profile.Password))
                {
                    errors.Add($"{profile.Protocol} requires a password.");
                }
                break;

            case ProtocolType.Shadowsocks:
                if (string.IsNullOrWhiteSpace(profile.Method) || !ValidShadowsocksMethods.Contains(profile.Method))
                {
                    errors.Add($"Unsupported or missing Shadowsocks cipher method '{profile.Method}'.");
                }
                if (!string.Equals(profile.Method, "none", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(profile.Method, "plain", StringComparison.OrdinalIgnoreCase) &&
                    string.IsNullOrWhiteSpace(profile.Password))
                {
                    errors.Add("Shadowsocks requires a password for encrypted ciphers.");
                }
                break;

            case ProtocolType.Tuic:
                if (string.IsNullOrWhiteSpace(profile.Uuid))
                {
                    errors.Add("TUIC requires a UUID.");
                }
                break;

            case ProtocolType.WireGuard:
                if (string.IsNullOrWhiteSpace(profile.WireGuardPrivateKey) ||
                    string.IsNullOrWhiteSpace(profile.WireGuardPeerPublicKey))
                {
                    errors.Add("WireGuard requires both a local private key and peer public key.");
                }
                if (profile.WireGuardLocalAddresses.Count == 0)
                {
                    errors.Add("WireGuard requires at least one local interface CIDR address.");
                }
                break;

            case ProtocolType.Ssh:
                if (string.IsNullOrWhiteSpace(profile.Username))
                {
                    errors.Add("SSH requires a username.");
                }
                if (string.IsNullOrWhiteSpace(profile.Password) && string.IsNullOrWhiteSpace(profile.SshPrivateKey))
                {
                    errors.Add("SSH requires either a password or a private key.");
                }
                break;
        }

        if (profile.Security == SecurityType.Reality)
        {
            if (string.IsNullOrWhiteSpace(profile.RealityPublicKey))
            {
                errors.Add("REALITY security requires a public key (pbk).");
            }
            if (string.IsNullOrWhiteSpace(profile.Sni))
            {
                errors.Add("REALITY security requires an SNI server name.");
            }
        }

        if (ContainsControlChars(profile.Name) || ContainsControlChars(profile.Path) || ContainsControlChars(profile.Sni))
        {
            errors.Add("Configuration fields contain forbidden control characters.");
        }

        return errors;
    }

    public static IReadOnlyList<string> ValidateSettings(AppSettings settings)
    {
        var errors = new List<string>();
        var ports = new[]
        {
            ("SOCKS", settings.SocksPort),
            ("HTTP", settings.HttpPort),
            ("Core API", settings.CoreApiPort)
        };

        foreach (var (name, port) in ports)
        {
            if (port is < 1024 or > 65535)
            {
                errors.Add($"{name} port {port} must be between 1024 and 65535 for unprivileged local binding.");
            }
        }

        var distinctPorts = new HashSet<int>();
        foreach (var (name, port) in ports)
        {
            if (!distinctPorts.Add(port))
            {
                errors.Add($"Port conflict detected: {name} port {port} duplicates another configured endpoint port.");
            }
        }

        if (settings.ConnectionTimeoutSeconds is < 2 or > 120)
        {
            errors.Add("Connection timeout must be between 2 and 120 seconds.");
        }

        if (settings.LatencyTestConcurrency is < 1 or > 32)
        {
            errors.Add("Latency test concurrency must be between 1 and 32.");
        }

        return errors;
    }

    public static IReadOnlyList<string> DetectRoutingConflicts(IReadOnlyList<RoutingRule> rules)
    {
        var conflicts = new List<string>();
        var enabled = rules.Where(r => r.Enabled).OrderBy(r => r.Priority).ToList();

        for (var i = 0; i < enabled.Count; i++)
        {
            for (var j = i + 1; j < enabled.Count; j++)
            {
                var a = enabled[i];
                var b = enabled[j];
                if (a.Action == b.Action)
                {
                    continue;
                }

                var sharedDomains = a.Domains.Intersect(b.Domains, StringComparer.OrdinalIgnoreCase).ToList();
                var sharedCidrs = a.IpCidrs.Intersect(b.IpCidrs, StringComparer.OrdinalIgnoreCase).ToList();
                var sharedProcesses = a.ProcessNames.Intersect(b.ProcessNames, StringComparer.OrdinalIgnoreCase).ToList();

                if (sharedDomains.Count > 0 || sharedCidrs.Count > 0 || sharedProcesses.Count > 0)
                {
                    var items = string.Join(", ", sharedDomains.Concat(sharedCidrs).Concat(sharedProcesses).Take(3));
                    conflicts.Add($"Rule '{a.Name}' ({a.Action}, P{a.Priority}) overlaps with '{b.Name}' ({b.Action}, P{b.Priority}) on: {items}. Higher priority rule wins.");
                }
            }
        }

        return conflicts;
    }

    private static bool ContainsControlChars(string? value)
        => !string.IsNullOrEmpty(value) && value.Any(c => char.IsControl(c));
}
