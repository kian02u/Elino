using System.Net.Http.Headers;
using System.Text;
using Elino.Application.Services;
using Elino.Domain.Entities;
using Elino.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace Elino.Infrastructure.Subscriptions;

/// <summary>
/// Securely fetches, validates, deduplicates, and transactionally updates server subscriptions.
/// Never discards the last valid server set if an update fails.
/// </summary>
public sealed class SubscriptionService(
    ISubscriptionRepository subRepo,
    IServerRepository serverRepo,
    ISubscriptionParser parser,
    ILogRedactor redactor,
    ILogger<SubscriptionService> logger) : ISubscriptionService
{
    private const long MaxResponseBytes = 10 * 1024 * 1024; // 10 MB upper bound

    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = true,
        MaxAutomaticRedirections = 5
    })
    {
        Timeout = TimeSpan.FromSeconds(15),
        DefaultRequestHeaders =
        {
            UserAgent = { new ProductInfoHeaderValue("Elino", "1.0") }
        }
    };

    public async Task<SubscriptionUpdateRecord> RefreshAsync(Guid subscriptionId, CancellationToken ct = default)
    {
        var sub = await subRepo.GetByIdAsync(subscriptionId, ct)
            ?? throw new InvalidOperationException($"Subscription {subscriptionId} was not found.");

        if (!Uri.TryCreate(sub.Url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            return await RecordFailureAsync(sub, "Invalid subscription URL; only HTTP and HTTPS are permitted.", ct);
        }

        try
        {
            using var resp = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();

            if (resp.Content.Headers.ContentLength is > MaxResponseBytes)
            {
                return await RecordFailureAsync(sub, "Subscription response exceeds the 10 MB safety limit.", ct);
            }

            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var ms = new MemoryStream();
            var buf = new byte[16384];
            int read;
            while ((read = await stream.ReadAsync(buf, ct)) > 0)
            {
                if (ms.Length + read > MaxResponseBytes)
                {
                    return await RecordFailureAsync(sub, "Subscription stream exceeded the 10 MB safety limit.", ct);
                }
                ms.Write(buf, 0, read);
            }

            var payloadText = Encoding.UTF8.GetString(ms.ToArray());
            var contentType = resp.Content.Headers.ContentType?.MediaType;
            var hint = contentType?.Contains("yaml", StringComparison.OrdinalIgnoreCase) == true ? "yaml" : null;

            var parsed = parser.ParsePayload(payloadText, hint);
            if (!parsed.Success || parsed.Value is null || parsed.Value.Count == 0)
            {
                var err = parsed.Errors.Count > 0
                    ? string.Join("; ", parsed.Errors.Take(3))
                    : "No valid servers returned.";
                return await RecordFailureAsync(sub, err, ct);
            }

            // Deduplicate endpoints while preserving order
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var uniqueServers = new List<ServerProfile>();
            var duplicates = 0;

            foreach (var s in parsed.Value)
            {
                s.SubscriptionId = sub.Id;
                s.GroupId = sub.GroupId ?? s.GroupId;
                if (seen.Add(s.GetEndpointKey()))
                {
                    s.SortOrder = uniqueServers.Count;
                    uniqueServers.Add(s);
                }
                else
                {
                    duplicates++;
                }
            }

            // Transactional atomic replacement
            await serverRepo.ReplaceSubscriptionServersAsync(sub.Id, uniqueServers, ct);

            ApplyResponseHeadersMetadata(sub, resp);
            sub.ServerCount = uniqueServers.Count;
            sub.LastUpdatedUtc = DateTimeOffset.UtcNow;
            sub.NextUpdateUtc = sub.AutoRefresh
                ? DateTimeOffset.UtcNow.AddMinutes(Math.Max(15, sub.RefreshIntervalMinutes))
                : null;
            sub.LastStatus = parsed.Warnings.Count > 0
                ? $"Updated ({uniqueServers.Count} servers, {parsed.Warnings.Count} warnings)"
                : $"Updated ({uniqueServers.Count} servers)";
            sub.LastError = parsed.Warnings.Count > 0 ? string.Join(" | ", parsed.Warnings.Take(3)) : null;

            var record = new SubscriptionUpdateRecord
            {
                SubscriptionId = sub.Id,
                TimestampUtc = DateTimeOffset.UtcNow,
                Succeeded = true,
                ImportedCount = uniqueServers.Count,
                RemovedDuplicates = duplicates,
                Summary = sub.LastStatus
            };

            sub.UpdateHistory.Add(record);
            if (sub.UpdateHistory.Count > 30) sub.UpdateHistory.RemoveRange(0, sub.UpdateHistory.Count - 30);
            await subRepo.UpsertAsync(sub, ct);
            return record;
        }
        catch (Exception ex)
        {
            var sanitized = redactor.Redact(ex.Message);
            logger.LogWarning("Subscription '{Name}' update failed: {Reason}", sub.Name, sanitized);
            return await RecordFailureAsync(sub, sanitized, ct);
        }
    }

    public async Task<IReadOnlyList<SubscriptionUpdateRecord>> RefreshDueSubscriptionsAsync(CancellationToken ct = default)
    {
        var all = await subRepo.GetAllAsync(ct);
        var now = DateTimeOffset.UtcNow;
        var results = new List<SubscriptionUpdateRecord>();

        foreach (var sub in all.Where(s => s.AutoRefresh && (s.NextUpdateUtc is null || s.NextUpdateUtc <= now)))
        {
            results.Add(await RefreshAsync(sub.Id, ct));
        }

        return results;
    }

    private async Task<SubscriptionUpdateRecord> RecordFailureAsync(Subscription sub, string error, CancellationToken ct)
    {
        sub.LastStatus = "Update failed (previous config preserved)";
        sub.LastError = error;
        var record = new SubscriptionUpdateRecord
        {
            SubscriptionId = sub.Id,
            TimestampUtc = DateTimeOffset.UtcNow,
            Succeeded = false,
            ErrorMessage = error,
            Summary = "Failed; kept last valid configuration"
        };
        sub.UpdateHistory.Add(record);
        if (sub.UpdateHistory.Count > 30) sub.UpdateHistory.RemoveRange(0, sub.UpdateHistory.Count - 30);
        await subRepo.UpsertAsync(sub, ct);
        return record;
    }

    private static void ApplyResponseHeadersMetadata(Subscription sub, HttpResponseMessage resp)
    {
        if (resp.Headers.TryGetValues("subscription-userinfo", out var uiVals))
        {
            var raw = string.Join(";", uiVals);
            foreach (var part in raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var kv = part.Split('=', 2);
                if (kv.Length != 2 || !long.TryParse(kv[1].Trim(), out var num)) continue;
                switch (kv[0].Trim().ToLowerInvariant())
                {
                    case "upload": sub.UploadUsedBytes = num; break;
                    case "download": sub.DownloadUsedBytes = num; break;
                    case "total": sub.TotalQuotaBytes = num; break;
                    case "expire" when num > 0:
                        sub.ExpireAtUtc = DateTimeOffset.FromUnixTimeSeconds(num);
                        break;
                }
            }
        }

        if (resp.Headers.TryGetValues("profile-update-interval", out var intVals) &&
            int.TryParse(intVals.FirstOrDefault(), out var hours) && hours >= 1)
        {
            sub.RefreshIntervalMinutes = Math.Clamp(hours * 60, 15, 10080);
        }

        if (resp.Headers.TryGetValues("support-url", out var supVals))
        {
            sub.SupportWebPageUrl = supVals.FirstOrDefault();
        }
    }
}
