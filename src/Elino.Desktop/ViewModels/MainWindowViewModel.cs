using System.Net.NetworkInformation;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Elino.Desktop.Localization;
using Elino.Desktop.Themes;
using Elino.Domain.Entities;
using Elino.Domain.Enums;
using Elino.Domain.Interfaces;
using Elino.Domain.Models;
using Microsoft.Win32;

namespace Elino.Desktop.ViewModels;

/// <summary>
/// Root shell view model managing page navigation, system tray actions,
/// OS network/power lifecycle recovery, and theme/localization initialization.
/// </summary>
public sealed partial class MainWindowViewModel : ViewModelBase, IDisposable
{
    private readonly IConnectionOrchestrator _orchestrator;
    private readonly IDatabaseMaintenanceService _db;
    private readonly ISettingsStore _settingsStore;
    private readonly IThemeRepository _themeRepo;
    private readonly IServerRepository _serverRepo;
    private readonly ISubscriptionService _subService;

    [ObservableProperty] private PageKey _activePage = PageKey.Dashboard;
    [ObservableProperty] private ViewModelBase _currentPageViewModel;
    [ObservableProperty] private bool _isCompactSidebar;
    [ObservableProperty] private string _trayToolTip = "Elino — Disconnected";
    [ObservableProperty] private string _trayIconUri = "avares://Elino/Assets/tray-disconnected.ico";
    [ObservableProperty] private string? _bannerMessage;
    [ObservableProperty] private bool _bannerIsError;
    [ObservableProperty] private ConnectionState _connectionState = ConnectionState.Disconnected;
    [ObservableProperty] private string? _backgroundImagePath;
    [ObservableProperty] private double _backgroundImageOpacity = 0.16;

    public DashboardViewModel Dashboard { get; }
    public ServersViewModel Servers { get; }
    public SubscriptionsViewModel Subscriptions { get; }
    public RoutingViewModel Routing { get; }
    public TrafficMonitorViewModel TrafficMonitor { get; }
    public ActiveConnectionsViewModel ActiveConnections { get; }
    public DnsSettingsViewModel DnsSettings { get; }
    public LogsViewModel Logs { get; }
    public PersonalizationViewModel Personalization { get; }
    public GeneralSettingsViewModel GeneralSettings { get; }
    public CoreManagementViewModel CoreManagement { get; }
    public BackupRestoreViewModel BackupRestore { get; }
    public DiagnosticsViewModel Diagnostics { get; }
    public AboutViewModel About { get; }

    public event EventHandler? ShowWindowRequested;
    public event EventHandler? ExitRequested;

    public MainWindowViewModel(
        LocalizationManager loc,
        IConnectionOrchestrator orchestrator,
        IDatabaseMaintenanceService db,
        ISettingsStore settingsStore,
        IThemeRepository themeRepo,
        IServerRepository serverRepo,
        ISubscriptionService subService,
        DashboardViewModel dashboard,
        ServersViewModel servers,
        SubscriptionsViewModel subscriptions,
        RoutingViewModel routing,
        TrafficMonitorViewModel trafficMonitor,
        ActiveConnectionsViewModel activeConnections,
        DnsSettingsViewModel dnsSettings,
        LogsViewModel logs,
        PersonalizationViewModel personalization,
        GeneralSettingsViewModel generalSettings,
        CoreManagementViewModel coreManagement,
        BackupRestoreViewModel backupRestore,
        DiagnosticsViewModel diagnostics,
        AboutViewModel about)
        : base(loc)
    {
        _orchestrator = orchestrator;
        _db = db;
        _settingsStore = settingsStore;
        _themeRepo = themeRepo;
        _serverRepo = serverRepo;
        _subService = subService;

        Dashboard = dashboard;
        Servers = servers;
        Subscriptions = subscriptions;
        Routing = routing;
        TrafficMonitor = trafficMonitor;
        ActiveConnections = activeConnections;
        DnsSettings = dnsSettings;
        Logs = logs;
        Personalization = personalization;
        GeneralSettings = generalSettings;
        CoreManagement = coreManagement;
        BackupRestore = backupRestore;
        Diagnostics = diagnostics;
        About = about;

        _currentPageViewModel = Dashboard;
        _orchestrator.StatusChanged += OnConnectionStatusChanged;
        ThemeEngine.ThemeApplied += OnThemeApplied;
        NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
    }

    public async Task InitializeAsync()
    {
        await _db.InitializeAndMigrateAsync();
        await _orchestrator.RecoverOrphanedNetworkStateAsync();

        var settings = await _settingsStore.GetAppSettingsAsync();
        Loc.SetLanguage(settings.Language);

        var themes = await _themeRepo.GetAllAsync();
        var activeTheme = themes.FirstOrDefault(t => t.Id == settings.ActiveThemeId)
            ?? ThemePresets.GetBuiltInPresets().FirstOrDefault(t => t.Id == settings.ActiveThemeId)
            ?? ThemePresets.GetBuiltInPresets()[0];
        ThemeEngine.Apply(activeTheme);

        await Task.WhenAll(
            Dashboard.LoadAsync(),
            Servers.LoadAsync(),
            Subscriptions.LoadAsync(),
            Routing.LoadAsync(),
            TrafficMonitor.LoadAsync(),
            DnsSettings.LoadAsync(),
            Personalization.LoadAsync(),
            GeneralSettings.LoadAsync(),
            CoreManagement.LoadAsync(),
            Diagnostics.RunCommand.ExecuteAsync(null));

        if (settings.AutoConnectOnStartup)
        {
            await Dashboard.ToggleConnectionCommand.ExecuteAsync(null);
        }

        _ = Task.Run(async () =>
        {
            try { await _subService.RefreshDueSubscriptionsAsync(); } catch { /* logged by service */ }
        });
    }

    [RelayCommand]
    public void Navigate(PageKey page)
    {
        ActivePage = page;
        CurrentPageViewModel = page switch
        {
            PageKey.Dashboard => Dashboard,
            PageKey.Servers => Servers,
            PageKey.Subscriptions => Subscriptions,
            PageKey.Routing => Routing,
            PageKey.TrafficMonitor => TrafficMonitor,
            PageKey.ActiveConnections => ActiveConnections,
            PageKey.DnsSettings => DnsSettings,
            PageKey.Logs => Logs,
            PageKey.Personalization => Personalization,
            PageKey.GeneralSettings => GeneralSettings,
            PageKey.CoreManagement => CoreManagement,
            PageKey.BackupRestore => BackupRestore,
            PageKey.Diagnostics => Diagnostics,
            PageKey.About => About,
            _ => Dashboard
        };
    }

    [RelayCommand]
    private void ToggleSidebar() => IsCompactSidebar = !IsCompactSidebar;

    [RelayCommand]
    private async Task TrayConnectOrDisconnectAsync() => await Dashboard.ToggleConnectionCommand.ExecuteAsync(null);

    [RelayCommand]
    private async Task TrayReconnectAsync() => await _orchestrator.ReconnectAsync();

    [RelayCommand]
    private async Task TraySetSystemProxyAsync() => await _orchestrator.SwitchModeAsync(ConnectionMode.SystemProxy);

    [RelayCommand]
    private async Task TraySetTunAsync() => await _orchestrator.SwitchModeAsync(ConnectionMode.Tun);

    [RelayCommand]
    private async Task TraySetManualProxyAsync() => await _orchestrator.SwitchModeAsync(ConnectionMode.ManualProxy);

    [RelayCommand]
    private void TrayOpenWindow() => ShowWindowRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void TrayOpenSettings()
    {
        Navigate(PageKey.GeneralSettings);
        ShowWindowRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void TrayExit() => ExitRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void DismissBanner() => BannerMessage = null;

    public void ShowBanner(string message, bool isError = false)
    {
        BannerMessage = message;
        BannerIsError = isError;
    }

    private void OnConnectionStatusChanged(object? sender, ConnectionRuntimeStatus status)
    {
        Dispatcher.UIThread.Post(() =>
        {
            ConnectionState = status.State;
            TrayIconUri = status.State switch
            {
                ConnectionState.Connected => "avares://Elino/Assets/tray-connected.ico",
                ConnectionState.Connecting or ConnectionState.Reconnecting or ConnectionState.Disconnecting => "avares://Elino/Assets/tray-connecting.ico",
                ConnectionState.Error => "avares://Elino/Assets/tray-error.ico",
                _ => "avares://Elino/Assets/tray-disconnected.ico"
            };
            TrayToolTip = status.ActiveServer is not null
                ? $"Elino — {status.State} ({status.ActiveServer.Name})"
                : $"Elino — {status.State}";

            if (status.State == ConnectionState.Error && !string.IsNullOrWhiteSpace(status.StatusMessage))
            {
                ShowBanner(status.StatusMessage, isError: true);
            }
        });
    }

    private void OnThemeApplied(object? sender, ThemeDefinition theme)
    {
        IsCompactSidebar = theme.CompactSidebar;
        BackgroundImagePath = theme.BackgroundImagePath;
        BackgroundImageOpacity = theme.BackgroundOpacity;
    }

    private async void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e)
    {
        if (!e.IsAvailable) return;
        var settings = await _settingsStore.GetAppSettingsAsync();
        if (settings.ReconnectOnNetworkChange && _orchestrator.CurrentStatus.State is ConnectionState.Connected or ConnectionState.Error)
        {
            await _orchestrator.ReconnectAsync();
        }
    }

    private async void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.Resume) return;
        var settings = await _settingsStore.GetAppSettingsAsync();
        if (settings.ReconnectAfterSleep && _orchestrator.CurrentStatus.State is ConnectionState.Connected or ConnectionState.Error)
        {
            await Task.Delay(1500);
            await _orchestrator.ReconnectAsync();
        }
    }

    public void Dispose()
    {
        _orchestrator.StatusChanged -= OnConnectionStatusChanged;
        ThemeEngine.ThemeApplied -= OnThemeApplied;
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
    }
}
