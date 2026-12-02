using System.Text.RegularExpressions;
using Elino.Domain.Interfaces;

namespace Elino.Infrastructure.Security;

/// <summary>
/// Sanitizes logs and diagnostic reports by removing credentials, UUIDs,
/// private/public keys, Bearer tokens, share links, and secret query tokens.
/// </summary>
public sealed partial class LogRedactor : ILogRedactor
{
    [GeneratedRegex(@"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b", RegexOptions.Compiled)]
    private static partial Regex UuidRegex();

    [GeneratedRegex(@"(?i)(vless|vmess|trojan|ss|hysteria2|hy2|tuic|wireguard|wg|ssh)://[^\s\""'<>]+", RegexOptions.Compiled)]
    private static partial Regex ShareUriRegex();

    [GeneratedRegex(@"(?i)(Bearer\s+)[A-Za-z0-9\-_\.=]+", RegexOptions.Compiled)]
    private static partial Regex BearerRegex();

    [GeneratedRegex(@"(?i)((?:password|pass|secret|token|key|pbk|sid|private_key|public_key|pre_shared_key|subscription[_-]?url|uuid)\s*[=:]\s*[""']?)([^""'\s,&;}]+)", RegexOptions.Compiled)]
    private static partial Regex KeyValueSecretRegex();

    [GeneratedRegex(@"(?i)([?&](?:token|key|auth|secret|sub|id|uuid)=)([^&\s""']+)", RegexOptions.Compiled)]
    private static partial Regex UrlQueryTokenRegex();

    public string Redact(string input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return string.Empty;
        }

        var result = ShareUriRegex().Replace(input, m => $"{m.Groups[1].Value}://[REDACTED]");
        result = UuidRegex().Replace(result, "[REDACTED-UUID]");
        result = BearerRegex().Replace(result, "$1[REDACTED-TOKEN]");
        result = UrlQueryTokenRegex().Replace(result, "$1[REDACTED]");
        result = KeyValueSecretRegex().Replace(result, "$1[REDACTED]");
        return result;
    }
}
