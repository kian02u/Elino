namespace Elino.Domain.Entities;

/// <summary>Represents a server subscription source with quota and refresh metadata.</summary>
public sealed class Subscription
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public Guid? GroupId { get; set; }
    public bool AutoRefresh { get; set; } = true;
    public int RefreshIntervalMinutes { get; set; } = 360;
    public DateTimeOffset? LastUpdatedUtc { get; set; }
    public DateTimeOffset? NextUpdateUtc { get; set; }
    public int ServerCount { get; set; }
    public DateTimeOffset? ExpireAtUtc { get; set; }
    public long? UploadUsedBytes { get; set; }
    public long? DownloadUsedBytes { get; set; }
    public long? TotalQuotaBytes { get; set; }
    public string? SupportWebPageUrl { get; set; }
    public string LastStatus { get; set; } = "Never updated";
    public string? LastError { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public List<SubscriptionUpdateRecord> UpdateHistory { get; set; } = [];
}

/// <summary>Audit entry for a single subscription refresh attempt.</summary>
public sealed class SubscriptionUpdateRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SubscriptionId { get; set; }
    public DateTimeOffset TimestampUtc { get; set; } = DateTimeOffset.UtcNow;
    public bool Succeeded { get; set; }
    public int ImportedCount { get; set; }
    public int RemovedDuplicates { get; set; }
    public string? Summary { get; set; }
    public string? ErrorMessage { get; set; }
}

/// <summary>Logical server group for organization and smart failover scoping.</summary>
public sealed class ServerGroup
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public int SortOrder { get; set; }
    public bool IsPreferredForFailover { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}
