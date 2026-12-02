using Elino.Domain.Entities;
using Elino.Domain.Enums;

namespace Elino.Application.Services;

/// <summary>Latency color classification tiers matching Elino UI rules.</summary>
public enum LatencyTier
{
    Green,   // < 100 ms
    Yellow,  // 100 - 250 ms
    Orange,  // 250 - 500 ms
    Red,     // > 500 ms
    Gray     // Unreachable / Untested
}

/// <summary>
/// Intelligent server selection and exponential backoff calculator.
/// Enforces connection stability: never switches away from a healthy connection
/// solely because another node has marginally lower latency.
/// </summary>
public static class SmartServerSelector
{
    public static LatencyTier ClassifyLatency(int? latencyMs) => latencyMs switch
    {
        null or <= 0 => LatencyTier.Gray,
        < 100 => LatencyTier.Green,
        <= 250 => LatencyTier.Yellow,
        <= 500 => LatencyTier.Orange,
        _ => LatencyTier.Red
    };

    public static string GetLatencyColorHex(int? latencyMs) => ClassifyLatency(latencyMs) switch
    {
        LatencyTier.Green => "#22C55E",
        LatencyTier.Yellow => "#EAB308",
        LatencyTier.Orange => "#F97316",
        LatencyTier.Red => "#EF4444",
        _ => "#64748B"
    };

    /// <summary>
    /// Selects the best candidate server respecting favorites-only and preferred group filters.
    /// Prefers verified HTTP proxy latency when available, otherwise falls back to TCP latency.
    /// </summary>
    public static ServerProfile? SelectBestCandidate(
        IEnumerable<ServerProfile> servers,
        AppSettings settings,
        Guid? excludeServerId = null)
    {
        var pool = servers.Where(s => excludeServerId is null || s.Id != excludeServerId.Value);

        if (settings.FavoritesOnlySmartSelection)
        {
            var favs = pool.Where(s => s.IsFavorite).ToList();
            if (favs.Count > 0)
            {
                pool = favs;
            }
        }

        if (settings.PreferredFailoverGroupId.HasValue)
        {
            var grouped = pool.Where(s => s.GroupId == settings.PreferredFailoverGroupId.Value).ToList();
            if (grouped.Count > 0)
            {
                pool = grouped;
            }
        }

        return pool
            .Select(s => new
            {
                Server = s,
                Score = ComputeLatencyScore(s)
            })
            .Where(x => x.Score < int.MaxValue)
            .OrderBy(x => x.Score)
            .ThenByDescending(x => x.Server.IsFavorite)
            .Select(x => x.Server)
            .FirstOrDefault();
    }

    /// <summary>
    /// Determines whether switching away from an active server is justified.
    /// Returns false if the active server is healthy (unless forced by user).
    /// </summary>
    public static bool ShouldFailover(bool currentConnectionHealthy, int consecutiveFailures, AppSettings settings)
    {
        if (!settings.AutoFailoverEnabled)
        {
            return false;
        }

        if (currentConnectionHealthy)
        {
            return false;
        }

        return consecutiveFailures >= Math.Max(1, settings.FailoverThresholdFailures);
    }

    public static TimeSpan ComputeBackoffDelay(int attemptNumber, int baseSeconds = 2, int maxSeconds = 60)
    {
        var clampedAttempt = Math.Clamp(attemptNumber, 0, 10);
        var exp = baseSeconds * Math.Pow(2, clampedAttempt);
        var capped = Math.Min(exp, maxSeconds);
        // Deterministic small jitter factor (up to 15%) using Random.Shared
        var jitter = Random.Shared.NextDouble() * 0.15 * capped;
        return TimeSpan.FromSeconds(capped + jitter);
    }

    private static int ComputeLatencyScore(ServerProfile s)
    {
        if (s.LastHttpLatencyMs is > 0)
        {
            return s.LastHttpLatencyMs.Value;
        }
        if (s.LastTcpLatencyMs is > 0)
        {
            // Slight preference weight if only TCP latency is known
            return s.LastTcpLatencyMs.Value + 50;
        }
        return int.MaxValue;
    }
}
