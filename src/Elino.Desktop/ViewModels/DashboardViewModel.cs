using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Elino.Application.Services;
using Elino.Desktop.Controls;
using Elino.Desktop.Localization;
using Elino.Desktop.Themes;
using Elino.Domain.Entities;
using Elino.Domain.Enums;
using Elino.Domain.Interfaces;
using Elino.Domain.Models;

namespace Elino.Desktop.ViewModels;

public sealed partial class DashboardViewModel : ViewModelBase, IDisposable
{
    private readonly IConnectionOrchestrator _orchestrator;
    private readonly IServerRepository _serverRepo;
    private readonly ISettingsStore _settingsStore;
    private readonly ILatencyTester _latencyTester;
    private readonly DispatcherTimer _durationTimer;
    private DateTimeOffset? _connectedAtUtc;

    [ObservableProperty] private ConnectionState _state = ConnectionState.Disconnected;
    [ObservableProperty] private string _statusLabel = "Disconnected";
    [ObservableProperty] private string? _statusDetail = "Ready";
    [ObservableProperty] private ServerProfile? _selectedServer;
    [ObservableProperty] private string _serverTitle = "No Server Selected";
    [ObservableProperty] private string _serverCountry = "—";
    [ObservableProperty] private string _serverProtocol = "—";
    [ObservableProperty] private string _latencyText = "—";
    [ObservableProperty] private string _latencyColor = "#64748B";
    [ObservableProperty] private string _durationText = "00:00:00";
    [ObservableProperty] private string _downloadSpeedText = "0 B/s";
    [ObservableProperty] private string _uploadSpeedText = "0 B/s";
    [ObservableProperty] private string _totalDownloadText = "0 B";
    [ObservableProperty] private string _totalUploadText = "0 B";
    [ObservableProperty] private int _activeConnectionCount;
    [ObservableProperty] private ConnectionMode _selectedMode = ConnectionMode.SystemProxy;
    [ObservableProperty] private RoutingMode _selectedRoutingMode = RoutingMode.RuleBased;
    [ObservableProperty] private string _activeCoreText = "Auto";
    [ObservableProperty] private string _publicIpText = "Not checked";
    [ObservableProperty] private bool _killSwitchActive;
    [ObservableProperty] private bool _publicIpAuthorized;

    // Personalization widget visibility & styling
    [ObservableProperty] private string _chartStyle = "SplitArea";
    [ObservableProperty] private string _connectButtonStyle = "CyberSwitch";
    [ObservableProperty] private bool _showHeroWidget = true;
    [ObservableProperty] private bool _showTelemetryWidget = true;
    [ObservableProperty] private bool _showChartWidget = true;
    [ObservableProperty] private bool _showServerQuickWidget = true;
    [ObservableProperty] private bool _showCoreIpWidget = true;
    [ObservableProperty] private IReadOnlyList<ChartPoint> _chartPoints = [];

    private readonly List<ChartPoint> _rollingPoints = [];
    public ObservableCollection<ServerProfile> QuickServers { get; } = [];
    public IReadOnlyList<ConnectionMode> ConnectionModes { get; } = Enum.GetValues<ConnectionMode>();
    public IReadOnlyList<RoutingMode> RoutingModes { get; } = Enum.GetValues<RoutingMode>();

    public DashboardViewModel(
        LocalizationManager loc,
        IConnectionOrchestrator orchestrator,
        IServerRepository serverRepo,
        ISettingsStore settingsStore,
        ILatencyTester latencyTester)
        : base(loc)
    {
        _orchestrator = orchestrator;
        _serverRepo = serverRepo;
        _settingsStore = settingsStore;
        _latencyTester = latencyTester;

        _orchestrator.StatusChanged += OnStatusChanged;
        _orchestrator.TrafficUpdated += OnTrafficUpdated;
        ThemeEngine.ThemeApplied += OnThemeApplied;

        _durationTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _durationTimer.Tick += (_, _) =>
        {
            DurationText = _connectedAtUtc.HasValue
                ? ByteFormatHelper.FormatDuration(DateTimeOffset.UtcNow - _connectedAtUtc.Value)
                : "00:00:00";
        };
    }

    public async Task LoadAsync()
    {
        var settings = await _settingsStore.GetAppSettingsAsync();
        SelectedMode = settings.DefaultConnectionMode;
        SelectedRoutingMode = settings.DefaultRoutingMode;
        PublicIpAuthorized = settings.PublicIpCheckAuthorized;
        await RefreshQuickServersAsync(settings.RememberLastServer ? settings.LastSelectedServerId : null);
    }

    public async Task RefreshQuickServersAsync(Guid? preferId = null)
    {
        var all = await _serverRepo.GetAllAsync();
        QuickServers.Clear();
        foreach (var s in all)
        {
            QuickServers.Add(s);
        }

        if (preferId.HasValue)
        {
            var found = QuickServers.FirstOrDefault(s => s.Id == preferId.Value);
            if (found is not null)
            {
                SelectedServer = found;
                return;
            }
        }

        if (SelectedServer is null && QuickServers.Count > 0)
        {
            SelectedServer = QuickServers[0];
        }
    }

    partial void OnSelectedServerChanged(ServerProfile? value)
    {
        if (value is null)
        {
            ServerTitle = "No Server Selected";
            ServerCountry = "—";
            ServerProtocol = "—";
            LatencyText = "—";
            LatencyColor = "#64748B";
            return;
        }

        ServerTitle = value.Name;
        ServerCountry = string.IsNullOrWhiteSpace(value.CountryName)
            ? (string.IsNullOrWhiteSpace(value.CountryCode) ? value.Address : value.CountryCode!)
            : value.CountryName!;
        ServerProtocol = $"{value.Protocol.ToString().ToUpperInvariant()} / {value.Transport} / {value.Security}";
        var ms = value.LastHttpLatencyMs ?? value.LastTcpLatencyMs;
        LatencyText = ms.HasValue ? $"{ms.Value} ms" : "Untested";
        LatencyColor = ByteFormatHelper.GetLatencyColor(ms);
    }

    [RelayCommand]
    private async Task ToggleConnectionAsync()
    {
        if (State is ConnectionState.Connected or ConnectionState.Connecting or ConnectionState.Reconnecting)
        {
            await _orchestrator.DisconnectAsync();
            return;
        }

        var target = SelectedServer ?? QuickServers.FirstOrDefault();
        if (target is null)
        {
            StatusDetail = Loc["Error.NoServerSelected"];
            State = ConnectionState.Error;
            return;
        }

        try
        {
            await _orchestrator.ConnectAsync(target, SelectedMode);
        }
        catch (Exception ex)
        {
            StatusDetail = ex.Message;
            State = ConnectionState.Error;
        }
    }

    [RelayCommand]
    private async Task SmartConnectAsync()
    {
        var settings = await _settingsStore.GetAppSettingsAsync();
        if (State == ConnectionState.Connected)
        {
            // Explicitly respect user rule: do not switch away from a healthy connection merely for marginal latency
            var current = _orchestrator.CurrentStatus.ActiveServer;
            if (current is not null)
            {
                var probe = await _latencyTester.TestTcpAsync(current, 3000);
                if (probe.Reachable)
                {
                    StatusDetail = $"Current server '{current.Name}' is healthy ({probe.LatencyMs} ms); keeping active connection.";
                    return;
                }
            }
        }

        var all = await _serverRepo.GetAllAsync();
        if (all.Count == 0)
        {
            StatusDetail = Loc["Error.NoServerSelected"];
            return;
        }

        StatusDetail = "Testing server availability...";
        var results = await _latencyTester.TestBatchAsync(all, LatencyCheckType.Tcp, settings.LatencyTestUrl, settings.LatencyTestConcurrency, 3000);
        foreach (var r in results)
        {
            var srv = all.FirstOrDefault(s => s.Id == r.ServerId);
            if (srv is not null)
            {
                srv.LastTcpLatencyMs = r.Reachable ? r.LatencyMs : null;
                await _serverRepo.UpsertAsync(srv);
            }
        }

        var best = SmartServerSelector.SelectBestCandidate(all, settings);
        if (best is null)
        {
            StatusDetail = "No reachable servers found.";
            return;
        }

        SelectedServer = best;
        await _orchestrator.ConnectAsync(best, SelectedMode);
    }

    [RelayCommand]
    private async Task ApplyModeAsync(ConnectionMode mode)
    {
        SelectedMode = mode;
        await _orchestrator.SwitchModeAsync(mode);
    }

    [RelayCommand]
    private async Task ApplyRoutingModeAsync(RoutingMode mode)
    {
        SelectedRoutingMode = mode;
        await _orchestrator.SwitchRoutingModeAsync(mode);
    }

    [RelayCommand]
    private async Task CheckPublicIpAsync()
    {
        var settings = await _settingsStore.GetAppSettingsAsync();
        if (!settings.PublicIpCheckAuthorized)
        {
            settings.PublicIpCheckAuthorized = true;
            await _settingsStore.SaveAppSettingsAsync(settings);
            PublicIpAuthorized = true;
        }

        PublicIpText = "Checking...";
        try
        {
            var ip = await _orchestrator.CheckPublicIpAsync();
            PublicIpText = ip ?? "Unavailable";
        }
        catch
        {
            PublicIpText = "Check failed";
        }
    }

    private void OnStatusChanged(object? sender, ConnectionRuntimeStatus status)
    {
        Dispatcher.UIThread.Post(() =>
        {
            State = status.State;
            StatusDetail = status.StatusMessage;
            KillSwitchActive = status.KillSwitchActive;
            SelectedMode = status.Mode;
            SelectedRoutingMode = status.RoutingMode;
            ActiveCoreText = status.ActiveCore?.ToString() ?? "Auto";
            if (!string.IsNullOrWhiteSpace(status.PublicIp))
            {
                PublicIpText = status.PublicIp!;
            }

            StatusLabel = status.State switch
            {
                ConnectionState.Connected => Loc["State.Connected"],
                ConnectionState.Connecting => Loc["State.Connecting"],
                ConnectionState.Reconnecting => Loc["State.Reconnecting"],
                ConnectionState.Disconnecting => Loc["State.Disconnecting"],
                ConnectionState.Error => Loc["State.Error"],
                _ => Loc["State.Disconnected"]
            };

            _connectedAtUtc = status.ConnectedAtUtc;
            if (status.State == ConnectionState.Connected)
            {
                _durationTimer.Start();
            }
            else
            {
                _durationTimer.Stop();
                if (status.State == ConnectionState.Disconnected)
                {
                    DurationText = "00:00:00";
                }
            }
        });
    }

    private void OnTrafficUpdated(object? sender, TrafficSnapshot snap)
    {
        Dispatcher.UIThread.Post(() =>
        {
            DownloadSpeedText = ByteFormatHelper.FormatSpeed(snap.DownloadBytesPerSec);
            UploadSpeedText = ByteFormatHelper.FormatSpeed(snap.UploadBytesPerSec);
            TotalDownloadText = ByteFormatHelper.FormatBytes(snap.SessionDownloadBytes);
            TotalUploadText = ByteFormatHelper.FormatBytes(snap.SessionUploadBytes);
            ActiveConnectionCount = snap.ActiveConnectionCount;

            _rollingPoints.Add(new ChartPoint(snap.TimestampUtc, snap.DownloadBytesPerSec, snap.UploadBytesPerSec));
            if (_rollingPoints.Count > 60)
            {
                _rollingPoints.RemoveAt(0);
            }
            ChartPoints = [.. _rollingPoints];
        });
    }

    private void OnThemeApplied(object? sender, ThemeDefinition theme)
    {
        ChartStyle = theme.TrafficChartStyle;
        ConnectButtonStyle = theme.ConnectButtonStyle;
        ShowHeroWidget = theme.DashboardWidgetVisibility.GetValueOrDefault("ConnectionHero", true);
        ShowTelemetryWidget = theme.DashboardWidgetVisibility.GetValueOrDefault("LiveTelemetry", true);
        ShowChartWidget = theme.DashboardWidgetVisibility.GetValueOrDefault("TrafficChart", true);
        ShowServerQuickWidget = theme.DashboardWidgetVisibility.GetValueOrDefault("ServerQuickCard", true);
        ShowCoreIpWidget = theme.DashboardWidgetVisibility.GetValueOrDefault("CoreAndIpCard", true);
    }

    public void Dispose()
    {
        _durationTimer.Stop();
        _orchestrator.StatusChanged -= OnStatusChanged;
        _orchestrator.TrafficUpdated -= OnTrafficUpdated;
        ThemeEngine.ThemeApplied -= OnThemeApplied;
    }
}
