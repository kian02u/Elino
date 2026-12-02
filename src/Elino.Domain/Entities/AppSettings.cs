using Elino.Domain.Enums;

namespace Elino.Domain.Entities;

/// <summary>Persistent general, networking, security, and update preferences.</summary>
public sealed class AppSettings
{
    public string Language { get; set; } = "en";
    public bool LaunchOnStartup { get; set; }
    public bool StartMinimized { get; set; }
    public bool MinimizeToTray { get; set; } = true;
    public bool CloseToTray { get; set; } = true;
    public bool AutoConnectOnStartup { get; set; }
    public bool ReconnectOnNetworkChange { get; set; } = true;
    public bool ReconnectAfterSleep { get; set; } = true;
    public bool RememberLastServer { get; set; } = true;
    public Guid? LastSelectedServerId { get; set; }

    public ConnectionMode DefaultConnectionMode { get; set; } = ConnectionMode.SystemProxy;
    public RoutingMode DefaultRoutingMode { get; set; } = RoutingMode.RuleBased;
    public CoreType PreferredCore { get; set; } = CoreType.Auto;

    // Local inbound & control endpoints
    public string ListenAddress { get; set; } = "127.0.0.1";
    public int SocksPort { get; set; } = 10808;
    public int HttpPort { get; set; } = 10809;
    public int CoreApiPort { get; set; } = 19090;
    public bool AllowLanConnections { get; set; }

    // Latency & Failover
    public int ConnectionTimeoutSeconds { get; set; } = 10;
    public string LatencyTestUrl { get; set; } = "https://www.gstatic.com/generate_204";
    public int LatencyTestConcurrency { get; set; } = 8;
    public bool AutoFailoverEnabled { get; set; } = true;
    public int FailoverThresholdFailures { get; set; } = 3;
    public bool AutoReconnectEnabled { get; set; } = true;
    public bool FavoritesOnlySmartSelection { get; set; }
    public Guid? PreferredFailoverGroupId { get; set; }

    // Security & Privacy
    public bool KillSwitchEnabled { get; set; }
    public bool DnsLeakMitigation { get; set; } = true;
    public bool Ipv6LeakMitigation { get; set; } = true;
    public bool AllowTelemetry { get; set; } // Must always default to false (explicit opt-in only)
    public bool PublicIpCheckAuthorized { get; set; }
    public string PublicIpEndpoint { get; set; } = "https://api.ipify.org";

    // Traffic & Retention
    public bool TrafficHistoryEnabled { get; set; } = true;
    public int TrafficRetentionDays { get; set; } = 90;
    public int LogRetentionDays { get; set; } = 14;

    // Updates & Notifications
    public bool NotificationsEnabled { get; set; } = true;
    public bool AutoCheckUpdates { get; set; } = true;
    public UpdateChannel UpdateChannel { get; set; } = UpdateChannel.Stable;
    public string? ActiveThemeId { get; set; } = "elino-midnight";
    public bool PortableMode { get; set; }

    // Global Hotkey (optional)
    public string? ToggleConnectionHotkey { get; set; } = "Ctrl+Alt+E";
}

/// <summary>Full UI personalization configuration, exportable and importable as validated JSON.</summary>
public sealed class ThemeDefinition
{
    public string Id { get; set; } = "elino-midnight";
    public string Name { get; set; } = "Elino Midnight";
    public int SchemaVersion { get; set; } = 1;
    public ThemeBaseMode BaseMode { get; set; } = ThemeBaseMode.Dark;

    public string MainBackground { get; set; } = "#080D19";
    public string SecondaryBackground { get; set; } = "#101827";
    public string CardBackground { get; set; } = "#172235";
    public string BorderColor { get; set; } = "#23324D";
    public string PrimaryAccent { get; set; } = "#00E5B0";
    public string SecondaryAccent { get; set; } = "#6366F1";
    public string PrimaryText { get; set; } = "#F8FAFC";
    public string SecondaryText { get; set; } = "#94A3B8";
    public string SuccessColor { get; set; } = "#22C55E";
    public string ErrorColor { get; set; } = "#EF4444";
    public string WarningColor { get; set; } = "#F59E0B";

    public string? BackgroundImagePath { get; set; }
    public double BackgroundOpacity { get; set; } = 0.16;
    public double WindowOpacity { get; set; } = 1.0;
    public bool EnableMicaOrAcrylic { get; set; }
    public double BorderRadius { get; set; } = 14;
    public double FontSize { get; set; } = 13.5;
    public string FontFamily { get; set; } = "Inter";

    public bool CompactSidebar { get; set; }
    public bool CompactMode { get; set; }
    public double AnimationSpeed { get; set; } = 1.0;
    public bool DisableAnimations { get; set; }

    public double WindowWidth { get; set; } = 1220;
    public double WindowHeight { get; set; } = 780;
    public int? WindowX { get; set; }
    public int? WindowY { get; set; }

    public string TrafficChartStyle { get; set; } = "SplitArea"; // SplitArea | StackedLine | Bars
    public string ConnectButtonStyle { get; set; } = "CyberSwitch"; // CyberSwitch | PulseOrb | MinimalPill
    public string TrayIconStyle { get; set; } = "Adaptive"; // Adaptive | Minimal | HighContrast

    public List<string> DashboardWidgetOrder { get; set; } =
    [
        "ConnectionHero",
        "LiveTelemetry",
        "TrafficChart",
        "ServerQuickCard",
        "CoreAndIpCard"
    ];

    public Dictionary<string, bool> DashboardWidgetVisibility { get; set; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ConnectionHero"] = true,
        ["LiveTelemetry"] = true,
        ["TrafficChart"] = true,
        ["ServerQuickCard"] = true,
        ["CoreAndIpCard"] = true
    };
}
