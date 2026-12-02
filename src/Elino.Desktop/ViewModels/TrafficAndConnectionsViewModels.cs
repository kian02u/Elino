using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Elino.Desktop.Controls;
using Elino.Desktop.Localization;
using Elino.Domain.Entities;
using Elino.Domain.Enums;
using Elino.Domain.Interfaces;
using Elino.Domain.Models;

namespace Elino.Desktop.ViewModels;

public sealed record PerServerUsageRow(string ServerName, string UploadText, string DownloadText, string TotalText);

public sealed partial class TrafficMonitorViewModel : ViewModelBase, IDisposable
{
    private readonly ITrafficRepository _trafficRepo;
    private readonly IServerRepository _serverRepo;
    private readonly ISettingsStore _settingsStore;
    private readonly IConnectionOrchestrator _orchestrator;

    [ObservableProperty] private string _selectedTimeframe = "5m";
    [ObservableProperty] private string _currentDownSpeed = "0 B/s";
    [ObservableProperty] private string _currentUpSpeed = "0 B/s";
    [ObservableProperty] private string _todayTraffic = "0 B";
    [ObservableProperty] private string _weeklyTraffic = "0 B";
    [ObservableProperty] private string _monthlyTraffic = "0 B";
    [ObservableProperty] private string _totalTraffic = "0 B";
    [ObservableProperty] private bool _historyEnabled = true;
    [ObservableProperty] private IReadOnlyList<ChartPoint> _chartPoints = [];

    public IReadOnlyList<string> Timeframes { get; } = ["1m", "5m", "1h", "24h", "History"];
    public ObservableCollection<PerServerUsageRow> PerServerUsage { get; } = [];

    public TrafficMonitorViewModel(
        LocalizationManager loc,
        ITrafficRepository trafficRepo,
        IServerRepository serverRepo,
        ISettingsStore settingsStore,
        IConnectionOrchestrator orchestrator)
        : base(loc)
    {
        _trafficRepo = trafficRepo;
        _serverRepo = serverRepo;
        _settingsStore = settingsStore;
        _orchestrator = orchestrator;
        _orchestrator.TrafficUpdated += OnTrafficUpdated;
    }

    public async Task LoadAsync()
    {
        var settings = await _settingsStore.GetAppSettingsAsync();
        HistoryEnabled = settings.TrafficHistoryEnabled;
        await RefreshChartAndTotalsAsync();
    }

    partial void OnSelectedTimeframeChanged(string value) => _ = RefreshChartAndTotalsAsync();

    [RelayCommand]
    private async Task RefreshChartAndTotalsAsync()
    {
        var now = DateTimeOffset.UtcNow;
        var from = SelectedTimeframe switch
        {
            "1m" => now.AddMinutes(-1),
            "5m" => now.AddMinutes(-5),
            "1h" => now.AddHours(-1),
            "24h" => now.AddHours(-24),
            _ => now.AddDays(-30)
        };

        var samples = await _trafficRepo.GetSamplesAsync(from, now);
        ChartPoints = [.. samples.Select(s => new ChartPoint(s.TimestampUtc, s.DownloadSpeedBps, s.UploadSpeedBps))];

        var summary = await _trafficRepo.GetSummaryAsync();
        TodayTraffic = $"↓ {ByteFormatHelper.FormatBytes(summary.TodayDownload)}  ↑ {ByteFormatHelper.FormatBytes(summary.TodayUpload)}";
        WeeklyTraffic = $"↓ {ByteFormatHelper.FormatBytes(summary.WeeklyDownload)}  ↑ {ByteFormatHelper.FormatBytes(summary.WeeklyUpload)}";
        MonthlyTraffic = $"↓ {ByteFormatHelper.FormatBytes(summary.MonthlyDownload)}  ↑ {ByteFormatHelper.FormatBytes(summary.MonthlyUpload)}";
        TotalTraffic = $"↓ {ByteFormatHelper.FormatBytes(summary.TotalDownload)}  ↑ {ByteFormatHelper.FormatBytes(summary.TotalUpload)}";

        var servers = (await _serverRepo.GetAllAsync()).ToDictionary(s => s.Id, s => s.Name);
        var allSamples = await _trafficRepo.GetSamplesAsync(now.AddDays(-30), now);
        PerServerUsage.Clear();
        foreach (var grp in allSamples.Where(x => x.ServerId.HasValue).GroupBy(x => x.ServerId!.Value))
        {
            var name = servers.TryGetValue(grp.Key, out var n) ? n : grp.Key.ToString()[..8];
            var up = grp.Sum(x => x.UploadBytes);
            var down = grp.Sum(x => x.DownloadBytes);
            PerServerUsage.Add(new PerServerUsageRow(name, ByteFormatHelper.FormatBytes(up), ByteFormatHelper.FormatBytes(down), ByteFormatHelper.FormatBytes(up + down)));
        }
    }

    [RelayCommand]
    private async Task ToggleHistoryEnabledAsync()
    {
        var settings = await _settingsStore.GetAppSettingsAsync();
        settings.TrafficHistoryEnabled = HistoryEnabled;
        await _settingsStore.SaveAppSettingsAsync(settings);
    }

    [RelayCommand]
    private async Task ClearTrafficHistoryAsync()
    {
        await _trafficRepo.ClearHistoryAsync();
        await RefreshChartAndTotalsAsync();
    }

    private void OnTrafficUpdated(object? sender, TrafficSnapshot snap)
    {
        Dispatcher.UIThread.Post(() =>
        {
            CurrentDownSpeed = ByteFormatHelper.FormatSpeed(snap.DownloadBytesPerSec);
            CurrentUpSpeed = ByteFormatHelper.FormatSpeed(snap.UploadBytesPerSec);
        });
    }

    public void Dispose() => _orchestrator.TrafficUpdated -= OnTrafficUpdated;
}

public sealed partial class ActiveConnectionsViewModel(
    LocalizationManager loc,
    IConnectionOrchestrator orchestrator) : ViewModelBase(loc)
{
    [ObservableProperty] private string _filterText = string.Empty;
    [ObservableProperty] private string _statusNotice = "Live connections are available when connected via sing-box.";

    public ObservableCollection<ActiveConnectionInfo> Connections { get; } = [];

    [RelayCommand]
    private async Task RefreshAsync()
    {
        var list = await orchestrator.GetActiveConnectionsAsync();
        Connections.Clear();
        var filtered = string.IsNullOrWhiteSpace(FilterText)
            ? list
            : list.Where(c =>
                c.Destination.Contains(FilterText, StringComparison.OrdinalIgnoreCase) ||
                c.Rule.Contains(FilterText, StringComparison.OrdinalIgnoreCase) ||
                (c.ProcessName?.Contains(FilterText, StringComparison.OrdinalIgnoreCase) ?? false));

        foreach (var item in filtered)
        {
            Connections.Add(item);
        }

        StatusNotice = orchestrator.CurrentStatus.State != ConnectionState.Connected
            ? "Connect to a server to inspect active core connections."
            : orchestrator.CurrentStatus.ActiveCore == CoreType.Xray
                ? "Xray-core is active; granular connection list requires sing-box Clash API."
                : $"Showing {Connections.Count} active connection(s).";
    }

    [RelayCommand]
    private async Task CloseConnectionAsync(ActiveConnectionInfo? conn)
    {
        if (conn is null) return;
        if (await orchestrator.CloseConnectionAsync(conn.Id))
        {
            Connections.Remove(conn);
        }
    }
}

public sealed partial class DnsSettingsViewModel(
    LocalizationManager loc,
    ISettingsStore settingsStore,
    IDiagnosticsService diagnostics) : ViewModelBase(loc)
{
    [ObservableProperty] private DnsMode _mode = DnsMode.DoH;
    [ObservableProperty] private string _primaryDns = "1.1.1.1";
    [ObservableProperty] private string _secondaryDns = "9.9.9.9";
    [ObservableProperty] private string _dohUrl = "https://1.1.1.1/dns-query";
    [ObservableProperty] private string _dotHost = "dns.quad9.net";
    [ObservableProperty] private bool _enableIpv6Dns;
    [ObservableProperty] private bool _fakeIpEnabled;
    [ObservableProperty] private string _fakeIpRangeV4 = "198.18.0.0/15";
    [ObservableProperty] private bool _bypassLocalNetworks = true;
    [ObservableProperty] private bool _dnsLeakMitigation = true;
    [ObservableProperty] private string _newRulePattern = string.Empty;
    [ObservableProperty] private string _newRuleTarget = "remote";
    [ObservableProperty] private string? _statusMessage;

    public IReadOnlyList<DnsMode> Modes { get; } = Enum.GetValues<DnsMode>();
    public IReadOnlyList<string> RuleTargets { get; } = ["remote", "direct"];
    public ObservableCollection<DnsRuleEntry> Rules { get; } = [];

    public async Task LoadAsync()
    {
        var dns = await settingsStore.GetDnsSettingsAsync();
        Mode = dns.Mode;
        PrimaryDns = dns.PrimaryDns;
        SecondaryDns = dns.SecondaryDns;
        DohUrl = dns.DohUrl;
        DotHost = dns.DotHost;
        EnableIpv6Dns = dns.EnableIpv6Dns;
        FakeIpEnabled = dns.FakeIpEnabled;
        FakeIpRangeV4 = dns.FakeIpRangeV4;
        BypassLocalNetworks = dns.BypassLocalNetworks;
        DnsLeakMitigation = dns.DnsLeakMitigation;
        Rules.Clear();
        foreach (var r in dns.Rules) Rules.Add(r);
    }

    [RelayCommand]
    private void AddDnsRule()
    {
        if (string.IsNullOrWhiteSpace(NewRulePattern)) return;
        Rules.Add(new DnsRuleEntry { MatchPattern = NewRulePattern.Trim(), TargetServerTag = NewRuleTarget, Enabled = true });
        NewRulePattern = string.Empty;
    }

    [RelayCommand]
    private void RemoveDnsRule(DnsRuleEntry? entry)
    {
        if (entry is not null) Rules.Remove(entry);
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (Mode == DnsMode.DoH && !Uri.TryCreate(DohUrl, UriKind.Absolute, out _))
        {
            StatusMessage = "Enter a valid https:// DoH URL.";
            return;
        }

        var dns = new DnsSettings
        {
            Mode = FakeIpEnabled && Mode == DnsMode.Automatic ? DnsMode.FakeIp : Mode,
            PrimaryDns = PrimaryDns.Trim(),
            SecondaryDns = SecondaryDns.Trim(),
            DohUrl = DohUrl.Trim(),
            DotHost = DotHost.Trim(),
            EnableIpv6Dns = EnableIpv6Dns,
            FakeIpEnabled = FakeIpEnabled,
            FakeIpRangeV4 = FakeIpRangeV4.Trim(),
            BypassLocalNetworks = BypassLocalNetworks,
            DnsLeakMitigation = DnsLeakMitigation,
            Rules = [.. Rules]
        };

        await settingsStore.SaveDnsSettingsAsync(dns);
        StatusMessage = "DNS configuration saved. Reconnect to apply changes to active core.";
    }

    [RelayCommand]
    private async Task RunDnsDiagnosticAsync()
    {
        var checks = await diagnostics.RunDiagnosticsAsync();
        var dnsCheck = checks.FirstOrDefault(c => c.Category == "DNS");
        StatusMessage = dnsCheck?.Summary ?? "DNS check completed.";
    }
}

public sealed partial class LogsViewModel : ViewModelBase, IDisposable
{
    private readonly IConnectionOrchestrator _orchestrator;
    private readonly List<LogEntry> _allLogs = [];

    [ObservableProperty] private string _levelFilter = "ALL";
    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private bool _pauseStream;

    public IReadOnlyList<string> Levels { get; } = ["ALL", "INFO", "WARN", "ERROR"];
    public ObservableCollection<LogEntry> VisibleLogs { get; } = [];

    public LogsViewModel(LocalizationManager loc, IConnectionOrchestrator orchestrator)
        : base(loc)
    {
        _orchestrator = orchestrator;
        _orchestrator.LogAdded += OnLogAdded;
    }

    partial void OnLevelFilterChanged(string value) => RebuildVisible();
    partial void OnSearchQueryChanged(string value) => RebuildVisible();

    private void OnLogAdded(object? sender, LogEntry entry)
    {
        Dispatcher.UIThread.Post(() =>
        {
            _allLogs.Add(entry);
            if (_allLogs.Count > 2000) _allLogs.RemoveAt(0);
            if (!PauseStream && MatchesFilter(entry))
            {
                VisibleLogs.Add(entry);
                if (VisibleLogs.Count > 600) VisibleLogs.RemoveAt(0);
            }
        });
    }

    private void RebuildVisible()
    {
        VisibleLogs.Clear();
        foreach (var l in _allLogs.Where(MatchesFilter).TakeLast(600))
        {
            VisibleLogs.Add(l);
        }
    }

    private bool MatchesFilter(LogEntry e)
    {
        if (LevelFilter != "ALL" && !e.Level.Equals(LevelFilter, StringComparison.OrdinalIgnoreCase))
            return false;
        if (!string.IsNullOrWhiteSpace(SearchQuery) &&
            !e.Message.Contains(SearchQuery, StringComparison.OrdinalIgnoreCase) &&
            !e.Source.Contains(SearchQuery, StringComparison.OrdinalIgnoreCase))
            return false;
        return true;
    }

    [RelayCommand]
    private void Clear()
    {
        _allLogs.Clear();
        VisibleLogs.Clear();
    }

    public string ExportAllText()
        => string.Join(Environment.NewLine, _allLogs.Select(l => $"[{l.TimestampUtc:O}] [{l.Level}] [{l.Source}] {l.Message}"));

    public void Dispose() => _orchestrator.LogAdded -= OnLogAdded;
}
