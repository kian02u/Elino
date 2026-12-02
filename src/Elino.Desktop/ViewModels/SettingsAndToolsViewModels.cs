using System.Collections.ObjectModel;
using System.Reflection;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Elino.Application.Validation;
using Elino.Desktop.Localization;
using Elino.Desktop.Themes;
using Elino.Domain.Entities;
using Elino.Domain.Enums;
using Elino.Domain.Interfaces;
using Elino.Domain.Models;
using Elino.Infrastructure.Windows;

namespace Elino.Desktop.ViewModels;

public sealed partial class PersonalizationViewModel(
    LocalizationManager loc,
    IThemeRepository themeRepo,
    ISettingsStore settingsStore) : ViewModelBase(loc)
{
    [ObservableProperty] private ThemeDefinition _editingTheme = ThemePresets.GetBuiltInPresets()[0];
    [ObservableProperty] private ThemeBaseMode _baseMode = ThemeBaseMode.Dark;
    [ObservableProperty] private string _mainBackground = "#080D19";
    [ObservableProperty] private string _secondaryBackground = "#101827";
    [ObservableProperty] private string _cardBackground = "#172235";
    [ObservableProperty] private string _primaryAccent = "#00E5B0";
    [ObservableProperty] private string _secondaryAccent = "#6366F1";
    [ObservableProperty] private string _primaryText = "#F8FAFC";
    [ObservableProperty] private string _secondaryText = "#94A3B8";
    [ObservableProperty] private string? _backgroundImagePath;
    [ObservableProperty] private double _backgroundOpacity = 0.16;
    [ObservableProperty] private double _windowOpacity = 1.0;
    [ObservableProperty] private bool _enableMicaOrAcrylic;
    [ObservableProperty] private double _borderRadius = 14;
    [ObservableProperty] private double _fontSize = 13.5;
    [ObservableProperty] private string _fontFamily = "Inter";
    [ObservableProperty] private bool _compactSidebar;
    [ObservableProperty] private bool _compactMode;
    [ObservableProperty] private double _animationSpeed = 1.0;
    [ObservableProperty] private bool _disableAnimations;
    [ObservableProperty] private string _chartStyle = "SplitArea";
    [ObservableProperty] private string _connectButtonStyle = "CyberSwitch";
    [ObservableProperty] private string _trayIconStyle = "Adaptive";
    [ObservableProperty] private bool _showHero = true;
    [ObservableProperty] private bool _showTelemetry = true;
    [ObservableProperty] private bool _showChart = true;
    [ObservableProperty] private bool _showServerQuick = true;
    [ObservableProperty] private bool _showCoreIp = true;
    [ObservableProperty] private string? _statusMessage;

    public ObservableCollection<ThemeDefinition> Presets { get; } = [];
    public IReadOnlyList<ThemeBaseMode> BaseModes { get; } = Enum.GetValues<ThemeBaseMode>();
    public IReadOnlyList<string> ChartStyles { get; } = ["SplitArea", "StackedLine", "Bars"];
    public IReadOnlyList<string> ConnectButtonStyles { get; } = ["CyberSwitch", "PulseOrb", "MinimalPill"];
    public IReadOnlyList<string> TrayIconStyles { get; } = ["Adaptive", "Minimal", "HighContrast"];
    public IReadOnlyList<string> FontFamilies { get; } = ["Inter", "Segoe UI", "Vazirmatn", "JetBrains Mono", "Consolas"];

    public async Task LoadAsync()
    {
        Presets.Clear();
        foreach (var p in ThemePresets.GetBuiltInPresets()) Presets.Add(p);
        foreach (var custom in await themeRepo.GetAllAsync())
        {
            if (Presets.All(p => p.Id != custom.Id)) Presets.Add(custom);
        }

        var settings = await settingsStore.GetAppSettingsAsync();
        var active = Presets.FirstOrDefault(p => p.Id == settings.ActiveThemeId) ?? Presets[0];
        LoadFromTheme(active);
    }

    [RelayCommand]
    private void ApplyPreset(ThemeDefinition? preset)
    {
        if (preset is null) return;
        LoadFromTheme(preset);
        PreviewLive();
    }

    [RelayCommand]
    private void PreviewLive()
    {
        var def = BuildThemeDefinition();
        var errors = ThemeValidator.Validate(def);
        if (errors.Count > 0)
        {
            StatusMessage = string.Join(" ", errors);
            return;
        }
        ThemeEngine.Apply(def);
        StatusMessage = $"Previewing '{def.Name}'.";
    }

    [RelayCommand]
    private async Task SaveThemeAsync()
    {
        var def = BuildThemeDefinition();
        var errors = ThemeValidator.Validate(def);
        if (errors.Count > 0)
        {
            StatusMessage = string.Join(" ", errors);
            return;
        }

        await themeRepo.UpsertAsync(def);
        var settings = await settingsStore.GetAppSettingsAsync();
        settings.ActiveThemeId = def.Id;
        await settingsStore.SaveAppSettingsAsync(settings);
        ThemeEngine.Apply(def);
        StatusMessage = $"Saved and applied theme '{def.Name}'.";
    }

    [RelayCommand]
    private async Task ResetDefaultAsync()
    {
        var def = ThemePresets.GetBuiltInPresets()[0];
        LoadFromTheme(def);
        await SaveThemeAsync();
    }

    public string ExportCurrentThemeJson()
        => JsonSerializer.Serialize(BuildThemeDefinition(), new JsonSerializerOptions { WriteIndented = true });

    public async Task ImportThemeJsonAsync(string json)
    {
        var imported = JsonSerializer.Deserialize<ThemeDefinition>(json);
        if (imported is null)
        {
            StatusMessage = "Invalid theme JSON.";
            return;
        }

        var errors = ThemeValidator.Validate(imported);
        if (errors.Count > 0)
        {
            StatusMessage = $"Theme rejected: {string.Join(" ", errors)}";
            return;
        }

        LoadFromTheme(imported);
        await SaveThemeAsync();
    }

    private void LoadFromTheme(ThemeDefinition t)
    {
        EditingTheme = t;
        BaseMode = t.BaseMode;
        MainBackground = t.MainBackground;
        SecondaryBackground = t.SecondaryBackground;
        CardBackground = t.CardBackground;
        PrimaryAccent = t.PrimaryAccent;
        SecondaryAccent = t.SecondaryAccent;
        PrimaryText = t.PrimaryText;
        SecondaryText = t.SecondaryText;
        BackgroundImagePath = t.BackgroundImagePath;
        BackgroundOpacity = t.BackgroundOpacity;
        WindowOpacity = t.WindowOpacity;
        EnableMicaOrAcrylic = t.EnableMicaOrAcrylic;
        BorderRadius = t.BorderRadius;
        FontSize = t.FontSize;
        FontFamily = t.FontFamily;
        CompactSidebar = t.CompactSidebar;
        CompactMode = t.CompactMode;
        AnimationSpeed = t.AnimationSpeed;
        DisableAnimations = t.DisableAnimations;
        ChartStyle = t.TrafficChartStyle;
        ConnectButtonStyle = t.ConnectButtonStyle;
        TrayIconStyle = t.TrayIconStyle;
        ShowHero = t.DashboardWidgetVisibility.GetValueOrDefault("ConnectionHero", true);
        ShowTelemetry = t.DashboardWidgetVisibility.GetValueOrDefault("LiveTelemetry", true);
        ShowChart = t.DashboardWidgetVisibility.GetValueOrDefault("TrafficChart", true);
        ShowServerQuick = t.DashboardWidgetVisibility.GetValueOrDefault("ServerQuickCard", true);
        ShowCoreIp = t.DashboardWidgetVisibility.GetValueOrDefault("CoreAndIpCard", true);
    }

    private ThemeDefinition BuildThemeDefinition() => new()
    {
        Id = EditingTheme.Id,
        Name = EditingTheme.Name,
        BaseMode = BaseMode,
        MainBackground = MainBackground.Trim(),
        SecondaryBackground = SecondaryBackground.Trim(),
        CardBackground = CardBackground.Trim(),
        BorderColor = EditingTheme.BorderColor,
        PrimaryAccent = PrimaryAccent.Trim(),
        SecondaryAccent = SecondaryAccent.Trim(),
        PrimaryText = PrimaryText.Trim(),
        SecondaryText = SecondaryText.Trim(),
        SuccessColor = EditingTheme.SuccessColor,
        ErrorColor = EditingTheme.ErrorColor,
        WarningColor = EditingTheme.WarningColor,
        BackgroundImagePath = string.IsNullOrWhiteSpace(BackgroundImagePath) ? null : BackgroundImagePath.Trim(),
        BackgroundOpacity = BackgroundOpacity,
        WindowOpacity = WindowOpacity,
        EnableMicaOrAcrylic = EnableMicaOrAcrylic,
        BorderRadius = BorderRadius,
        FontSize = FontSize,
        FontFamily = FontFamily,
        CompactSidebar = CompactSidebar,
        CompactMode = CompactMode,
        AnimationSpeed = AnimationSpeed,
        DisableAnimations = DisableAnimations,
        TrafficChartStyle = ChartStyle,
        ConnectButtonStyle = ConnectButtonStyle,
        TrayIconStyle = TrayIconStyle,
        DashboardWidgetVisibility = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
        {
            ["ConnectionHero"] = ShowHero,
            ["LiveTelemetry"] = ShowTelemetry,
            ["TrafficChart"] = ShowChart,
            ["ServerQuickCard"] = ShowServerQuick,
            ["CoreAndIpCard"] = ShowCoreIp
        }
    };
}

public sealed partial class GeneralSettingsViewModel(
    LocalizationManager loc,
    ISettingsStore settingsStore) : ViewModelBase(loc)
{
    [ObservableProperty] private string _selectedLanguage = "en";
    [ObservableProperty] private bool _launchOnStartup;
    [ObservableProperty] private bool _startMinimized;
    [ObservableProperty] private bool _minimizeToTray = true;
    [ObservableProperty] private bool _closeToTray = true;
    [ObservableProperty] private bool _autoConnectOnStartup;
    [ObservableProperty] private bool _reconnectOnNetworkChange = true;
    [ObservableProperty] private bool _reconnectAfterSleep = true;
    [ObservableProperty] private bool _rememberLastServer = true;
    [ObservableProperty] private ConnectionMode _defaultConnectionMode = ConnectionMode.SystemProxy;
    [ObservableProperty] private RoutingMode _defaultRoutingMode = RoutingMode.RuleBased;
    [ObservableProperty] private CoreType _preferredCore = CoreType.Auto;
    [ObservableProperty] private int _socksPort = 10808;
    [ObservableProperty] private int _httpPort = 10809;
    [ObservableProperty] private int _coreApiPort = 19090;
    [ObservableProperty] private bool _allowLanConnections;
    [ObservableProperty] private int _connectionTimeoutSeconds = 10;
    [ObservableProperty] private string _latencyTestUrl = "https://www.gstatic.com/generate_204";
    [ObservableProperty] private int _latencyConcurrency = 8;
    [ObservableProperty] private bool _autoFailover = true;
    [ObservableProperty] private bool _autoReconnect = true;
    [ObservableProperty] private bool _favoritesOnlySmartSelection;
    [ObservableProperty] private bool _killSwitchEnabled;
    [ObservableProperty] private bool _ipv6LeakMitigation = true;
    [ObservableProperty] private bool _publicIpCheckAuthorized;
    [ObservableProperty] private bool _notificationsEnabled = true;
    [ObservableProperty] private bool _autoCheckUpdates = true;
    [ObservableProperty] private bool _portableMode;
    [ObservableProperty] private string _hotkey = "Ctrl+Alt+E";
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private bool _confirmFactoryReset;

    public IReadOnlyList<string> Languages { get; } = ["en", "fa"];
    public IReadOnlyList<ConnectionMode> ConnectionModes { get; } = Enum.GetValues<ConnectionMode>();
    public IReadOnlyList<RoutingMode> RoutingModes { get; } = Enum.GetValues<RoutingMode>();
    public IReadOnlyList<CoreType> Cores { get; } = Enum.GetValues<CoreType>();

    public async Task LoadAsync()
    {
        var s = await settingsStore.GetAppSettingsAsync();
        SelectedLanguage = s.Language;
        LaunchOnStartup = s.LaunchOnStartup;
        StartMinimized = s.StartMinimized;
        MinimizeToTray = s.MinimizeToTray;
        CloseToTray = s.CloseToTray;
        AutoConnectOnStartup = s.AutoConnectOnStartup;
        ReconnectOnNetworkChange = s.ReconnectOnNetworkChange;
        ReconnectAfterSleep = s.ReconnectAfterSleep;
        RememberLastServer = s.RememberLastServer;
        DefaultConnectionMode = s.DefaultConnectionMode;
        DefaultRoutingMode = s.DefaultRoutingMode;
        PreferredCore = s.PreferredCore;
        SocksPort = s.SocksPort;
        HttpPort = s.HttpPort;
        CoreApiPort = s.CoreApiPort;
        AllowLanConnections = s.AllowLanConnections;
        ConnectionTimeoutSeconds = s.ConnectionTimeoutSeconds;
        LatencyTestUrl = s.LatencyTestUrl;
        LatencyConcurrency = s.LatencyTestConcurrency;
        AutoFailover = s.AutoFailoverEnabled;
        AutoReconnect = s.AutoReconnectEnabled;
        FavoritesOnlySmartSelection = s.FavoritesOnlySmartSelection;
        KillSwitchEnabled = s.KillSwitchEnabled;
        Ipv6LeakMitigation = s.Ipv6LeakMitigation;
        PublicIpCheckAuthorized = s.PublicIpCheckAuthorized;
        NotificationsEnabled = s.NotificationsEnabled;
        AutoCheckUpdates = s.AutoCheckUpdates;
        PortableMode = s.PortableMode;
        Hotkey = s.ToggleConnectionHotkey ?? "Ctrl+Alt+E";
    }

    partial void OnSelectedLanguageChanged(string value) => Loc.SetLanguage(value);

    [RelayCommand]
    private async Task SaveAsync()
    {
        var current = await settingsStore.GetAppSettingsAsync();
        current.Language = SelectedLanguage;
        current.LaunchOnStartup = LaunchOnStartup;
        current.StartMinimized = StartMinimized;
        current.MinimizeToTray = MinimizeToTray;
        current.CloseToTray = CloseToTray;
        current.AutoConnectOnStartup = AutoConnectOnStartup;
        current.ReconnectOnNetworkChange = ReconnectOnNetworkChange;
        current.ReconnectAfterSleep = ReconnectAfterSleep;
        current.RememberLastServer = RememberLastServer;
        current.DefaultConnectionMode = DefaultConnectionMode;
        current.DefaultRoutingMode = DefaultRoutingMode;
        current.PreferredCore = PreferredCore;
        current.SocksPort = SocksPort;
        current.HttpPort = HttpPort;
        current.CoreApiPort = CoreApiPort;
        current.AllowLanConnections = AllowLanConnections;
        current.ConnectionTimeoutSeconds = ConnectionTimeoutSeconds;
        current.LatencyTestUrl = LatencyTestUrl.Trim();
        current.LatencyTestConcurrency = LatencyConcurrency;
        current.AutoFailoverEnabled = AutoFailover;
        current.AutoReconnectEnabled = AutoReconnect;
        current.FavoritesOnlySmartSelection = FavoritesOnlySmartSelection;
        current.KillSwitchEnabled = KillSwitchEnabled;
        current.Ipv6LeakMitigation = Ipv6LeakMitigation;
        current.PublicIpCheckAuthorized = PublicIpCheckAuthorized;
        current.NotificationsEnabled = NotificationsEnabled;
        current.AutoCheckUpdates = AutoCheckUpdates;
        current.ToggleConnectionHotkey = Hotkey;

        var errors = ServerProfileValidator.ValidateSettings(current);
        if (errors.Count > 0)
        {
            StatusMessage = string.Join(" ", errors);
            return;
        }

        await settingsStore.SaveAppSettingsAsync(current);
        WindowsStartupManager.SetEnabled(LaunchOnStartup, StartMinimized);
        Loc.SetLanguage(SelectedLanguage);
        StatusMessage = "Settings saved successfully.";
    }

    [RelayCommand]
    private async Task ExecuteFactoryResetAsync()
    {
        if (!ConfirmFactoryReset)
        {
            StatusMessage = "Check the confirmation checkbox before executing Factory Reset.";
            return;
        }
        await settingsStore.FactoryResetAsync();
        ConfirmFactoryReset = false;
        await LoadAsync();
        StatusMessage = "Factory reset completed. All profiles, rules, and preferences cleared.";
    }

    public async Task<string> ExportSettingsJsonAsync()
        => JsonSerializer.Serialize(await settingsStore.GetAppSettingsAsync(), new JsonSerializerOptions { WriteIndented = true });

    public async Task ImportSettingsJsonAsync(string json)
    {
        var imported = JsonSerializer.Deserialize<AppSettings>(json);
        if (imported is null) { StatusMessage = "Invalid settings JSON."; return; }
        var errors = ServerProfileValidator.ValidateSettings(imported);
        if (errors.Count > 0) { StatusMessage = string.Join(" ", errors); return; }
        await settingsStore.SaveAppSettingsAsync(imported);
        await LoadAsync();
        StatusMessage = "Settings imported.";
    }
}

public sealed partial class CoreManagementViewModel(
    LocalizationManager loc,
    ICoreManager coreManager) : ViewModelBase(loc)
{
    [ObservableProperty] private string _targetVersionInput = string.Empty;
    [ObservableProperty] private double _downloadProgress;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;

    public ObservableCollection<CoreVersionInfo> Cores { get; } = [];
    public IReadOnlyList<string> CompatibilityMatrixRows { get; } =
    [
        "VLESS / VMess / Trojan / Shadowsocks / SOCKS5 / HTTP(S) / WireGuard -> Xray-core & sing-box",
        "XHTTP / KCP / XTLS Vision SplitHTTP -> Xray-core",
        "Hysteria2 / TUIC / SSH / Windows Wintun TUN / Process Split Tunneling / Fake-IP / DoT -> sing-box"
    ];

    [RelayCommand]
    public async Task LoadAsync()
    {
        Cores.Clear();
        foreach (var info in await coreManager.GetInstalledCoresInfoAsync())
        {
            Cores.Add(info);
        }
    }

    [RelayCommand]
    private async Task InstallOrUpdateXrayAsync() => await InstallCoreAsync(CoreType.Xray);

    [RelayCommand]
    private async Task InstallOrUpdateSingBoxAsync() => await InstallCoreAsync(CoreType.SingBox);

    [RelayCommand]
    private async Task RollbackXrayAsync() => await RollbackAsync(CoreType.Xray);

    [RelayCommand]
    private async Task RollbackSingBoxAsync() => await RollbackAsync(CoreType.SingBox);

    private async Task InstallCoreAsync(CoreType type)
    {
        IsBusy = true;
        DownloadProgress = 0;
        try
        {
            StatusMessage = $"Downloading & verifying SHA-256 for {type}...";
            var ver = string.IsNullOrWhiteSpace(TargetVersionInput) ? null : TargetVersionInput.Trim();
            var prog = new Progress<double>(p => DownloadProgress = p * 100.0);
            var info = await coreManager.InstallOrUpdateCoreAsync(type, ver, prog);
            await LoadAsync();
            StatusMessage = $"Installed {info.Name} {info.InstalledVersion} (SHA-256 verified).";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Core update failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task RollbackAsync(CoreType type)
    {
        try
        {
            var ok = await coreManager.RollbackCoreAsync(type);
            await LoadAsync();
            StatusMessage = ok ? $"Rolled back {type} to previous version." : $"No backup available for {type}.";
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
        }
    }
}

public sealed partial class BackupRestoreViewModel(
    LocalizationManager loc,
    IBackupService backupService) : ViewModelBase(loc)
{
    [ObservableProperty] private bool _includeServers = true;
    [ObservableProperty] private bool _includeSubscriptions = true;
    [ObservableProperty] private bool _includeSettings = true;
    [ObservableProperty] private bool _includeThemes = true;
    [ObservableProperty] private bool _includeRouting = true;
    [ObservableProperty] private bool _includeDns = true;
    [ObservableProperty] private string _passphrase = string.Empty;
    [ObservableProperty] private string _restorePath = string.Empty;
    [ObservableProperty] private BackupPreview? _preview;
    [ObservableProperty] private bool _confirmRestore;
    [ObservableProperty] private string? _statusMessage;

    public BackupScope CurrentScope =>
        (IncludeServers ? BackupScope.Servers : BackupScope.None) |
        (IncludeSubscriptions ? BackupScope.Subscriptions : BackupScope.None) |
        (IncludeSettings ? BackupScope.Settings : BackupScope.None) |
        (IncludeThemes ? BackupScope.Themes : BackupScope.None) |
        (IncludeRouting ? BackupScope.RoutingRules : BackupScope.None) |
        (IncludeDns ? BackupScope.DnsSettings : BackupScope.None);

    public async Task ExportToFileAsync(string path)
    {
        try
        {
            await backupService.ExportBackupAsync(path, CurrentScope, string.IsNullOrWhiteSpace(Passphrase) ? null : Passphrase);
            StatusMessage = string.IsNullOrWhiteSpace(Passphrase)
                ? $"Warning: Exported UNENCRYPTED backup to {path}. Keep this file private."
                : $"Exported AES-256-GCM encrypted portable backup to {path}.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Export failed: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task LoadPreviewAsync()
    {
        if (string.IsNullOrWhiteSpace(RestorePath) || !File.Exists(RestorePath))
        {
            StatusMessage = "Select an existing .elino-backup file first.";
            return;
        }

        try
        {
            Preview = await backupService.PreviewBackupAsync(RestorePath, string.IsNullOrWhiteSpace(Passphrase) ? null : Passphrase);
            StatusMessage = Preview.IsEncrypted && string.IsNullOrWhiteSpace(Passphrase)
                ? "Backup is encrypted; enter passphrase to preview item counts and restore."
                : $"Preview ready: {Preview.ServerCount} servers, {Preview.SubscriptionCount} subscriptions, {Preview.RoutingRuleCount} rules.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Preview failed: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task RestoreAsync()
    {
        if (!ConfirmRestore)
        {
            StatusMessage = "Check the restore confirmation box before overwriting configuration data.";
            return;
        }

        try
        {
            await backupService.RestoreBackupAsync(RestorePath, CurrentScope, string.IsNullOrWhiteSpace(Passphrase) ? null : Passphrase);
            ConfirmRestore = false;
            StatusMessage = "Backup restored cleanly. Restart or reload pages if needed.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Restore failed: {ex.Message}";
        }
    }
}

public sealed partial class DiagnosticsViewModel(
    LocalizationManager loc,
    IDiagnosticsService diagnosticsService,
    ISystemProxyManager systemProxy,
    IKillSwitchManager killSwitch) : ViewModelBase(loc)
{
    [ObservableProperty] private string? _statusMessage;

    public ObservableCollection<DiagnosticCheckResult> Checks { get; } = [];

    [RelayCommand]
    private async Task RunAsync()
    {
        Checks.Clear();
        foreach (var c in await diagnosticsService.RunDiagnosticsAsync())
        {
            Checks.Add(c);
        }
        StatusMessage = $"Completed {Checks.Count} diagnostic checks at {DateTimeOffset.Now:HH:mm:ss}.";
    }

    [RelayCommand]
    private async Task RestoreSystemProxyAsync()
    {
        await systemProxy.RestoreAsync();
        await RunAsync();
        StatusMessage = "Restored Windows system proxy settings.";
    }

    [RelayCommand]
    private async Task ResetKillSwitchAsync()
    {
        var ok = await killSwitch.RecoverAsync();
        await RunAsync();
        StatusMessage = ok ? "Kill Switch firewall rules cleared." : "Kill Switch recovery could not elevate or failed.";
    }

    public async Task ExportReportToAsync(string path)
    {
        await diagnosticsService.ExportSanitizedReportAsync(path);
        StatusMessage = $"Exported sanitized diagnostic report to {path}.";
    }
}

public sealed partial class AboutViewModel(
    LocalizationManager loc,
    IUpdateService updateService) : ViewModelBase(loc)
{
    [ObservableProperty] private UpdateChannel _selectedChannel = UpdateChannel.Stable;
    [ObservableProperty] private ReleaseUpdateInfo? _availableUpdate;
    [ObservableProperty] private double _downloadProgress;
    [ObservableProperty] private string? _statusMessage;

    public string AppVersion => Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "1.0.0";
    public IReadOnlyList<UpdateChannel> Channels { get; } = Enum.GetValues<UpdateChannel>();

    [RelayCommand]
    private async Task CheckForUpdatesAsync()
    {
        try
        {
            StatusMessage = $"Checking {SelectedChannel} channel...";
            AvailableUpdate = await updateService.CheckForAppUpdateAsync(SelectedChannel);
            StatusMessage = AvailableUpdate is null
                ? $"Elino {AppVersion} is up to date."
                : $"Update available: {AvailableUpdate.Version} (SHA-256 verified: {AvailableUpdate.SignatureOrChecksumAvailable}).";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Update check failed: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task DownloadUpdateAsync()
    {
        if (AvailableUpdate is null) return;
        try
        {
            var prog = new Progress<double>(p => DownloadProgress = p * 100);
            var file = await updateService.DownloadAndVerifyUpdateAsync(AvailableUpdate, prog);
            StatusMessage = $"Verified update downloaded to {file}. Launch it when ready to upgrade.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Update download rejected: {ex.Message}";
        }
    }
}
