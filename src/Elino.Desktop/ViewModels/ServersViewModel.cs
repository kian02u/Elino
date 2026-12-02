using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Elino.Application.Validation;
using Elino.Desktop.Controls;
using Elino.Desktop.Localization;
using Elino.Domain.Entities;
using Elino.Domain.Enums;
using Elino.Domain.Interfaces;
using Elino.Domain.Models;
using Elino.Infrastructure.Networking;

namespace Elino.Desktop.ViewModels;

public sealed partial class ServerRowViewModel : ObservableObject
{
    public ServerProfile Model { get; }

    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private bool _isFavorite;
    [ObservableProperty] private string _name;
    [ObservableProperty] private string _latencyDisplay;
    [ObservableProperty] private string _latencyColor;

    public Guid Id => Model.Id;
    public string Endpoint => $"{Model.Address}:{Model.Port}";
    public string ProtocolSummary => $"{Model.Protocol} ({Model.Transport}/{Model.Security})";
    public string Country => Model.CountryName ?? Model.CountryCode ?? "—";

    public ServerRowViewModel(ServerProfile model)
    {
        Model = model;
        _isFavorite = model.IsFavorite;
        _name = model.Name;
        var ms = model.LastHttpLatencyMs ?? model.LastTcpLatencyMs;
        _latencyDisplay = FormatLatency(model.LastTcpLatencyMs, model.LastHttpLatencyMs);
        _latencyColor = ByteFormatHelper.GetLatencyColor(ms);
    }

    public void RefreshLatencyDisplay()
    {
        var ms = Model.LastHttpLatencyMs ?? Model.LastTcpLatencyMs;
        LatencyDisplay = FormatLatency(Model.LastTcpLatencyMs, Model.LastHttpLatencyMs);
        LatencyColor = ByteFormatHelper.GetLatencyColor(ms);
    }

    private static string FormatLatency(int? tcp, int? http) => (tcp, http) switch
    {
        (null, null) => "—",
        (not null, null) => $"TCP {tcp}ms",
        (null, not null) => $"HTTP {http}ms",
        (not null, not null) => $"TCP {tcp}ms | HTTP {http}ms"
    };
}

public sealed partial class ServersViewModel(
    LocalizationManager loc,
    IServerRepository serverRepo,
    IServerUriParser uriParser,
    ILatencyTester latencyTester,
    ISettingsStore settingsStore,
    IConnectionOrchestrator orchestrator,
    DashboardViewModel dashboard) : ViewModelBase(loc)
{
    private List<ServerProfile> _allServers = [];
    private CancellationTokenSource? _testCts;

    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private ServerGroup? _selectedGroup;
    [ObservableProperty] private bool _favoritesOnly;
    [ObservableProperty] private string _sortBy = "Manual";
    [ObservableProperty] private string _importUriInput = string.Empty;
    [ObservableProperty] private string _newGroupName = string.Empty;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private bool _isTesting;
    [ObservableProperty] private ServerRowViewModel? _focusedServer;
    [ObservableProperty] private byte[]? _qrPreviewBytes;
    [ObservableProperty] private string? _qrPreviewTitle;

    // Manual edit/add fields
    [ObservableProperty] private bool _isEditorOpen;
    [ObservableProperty] private Guid? _editingServerId;
    [ObservableProperty] private string _editName = "New Server";
    [ObservableProperty] private ProtocolType _editProtocol = ProtocolType.Vless;
    [ObservableProperty] private string _editAddress = string.Empty;
    [ObservableProperty] private int _editPort = 443;
    [ObservableProperty] private string _editSecret = string.Empty;
    [ObservableProperty] private TransportType _editTransport = TransportType.Tcp;
    [ObservableProperty] private SecurityType _editSecurity = SecurityType.Tls;
    [ObservableProperty] private string _editSni = string.Empty;
    [ObservableProperty] private string _editHost = string.Empty;
    [ObservableProperty] private string _editPath = "/";
    [ObservableProperty] private string _editFlow = string.Empty;
    [ObservableProperty] private string _editFingerprint = "chrome";
    [ObservableProperty] private string _editRealityPbk = string.Empty;
    [ObservableProperty] private string _editRealitySid = string.Empty;
    [ObservableProperty] private string _editMethod = "aes-256-gcm";
    [ObservableProperty] private CoreType _editPreferredCore = CoreType.Auto;

    public ObservableCollection<ServerRowViewModel> FilteredServers { get; } = [];
    public ObservableCollection<ServerGroup> Groups { get; } = [];
    public IReadOnlyList<string> SortOptions { get; } = ["Manual", "Name", "Latency", "Protocol", "Country"];
    public IReadOnlyList<ProtocolType> Protocols { get; } = Enum.GetValues<ProtocolType>();
    public IReadOnlyList<TransportType> Transports { get; } = Enum.GetValues<TransportType>();
    public IReadOnlyList<SecurityType> Securities { get; } = Enum.GetValues<SecurityType>();
    public IReadOnlyList<CoreType> Cores { get; } = Enum.GetValues<CoreType>();

    public async Task LoadAsync()
    {
        _allServers = [.. await serverRepo.GetAllAsync()];
        Groups.Clear();
        foreach (var g in await serverRepo.GetGroupsAsync())
        {
            Groups.Add(g);
        }
        ApplyFilterAndSort();
        await dashboard.RefreshQuickServersAsync();
    }

    partial void OnSearchQueryChanged(string value) => ApplyFilterAndSort();
    partial void OnSelectedGroupChanged(ServerGroup? value) => ApplyFilterAndSort();
    partial void OnFavoritesOnlyChanged(bool value) => ApplyFilterAndSort();
    partial void OnSortByChanged(string value) => ApplyFilterAndSort();

    private void ApplyFilterAndSort()
    {
        IEnumerable<ServerProfile> q = _allServers;

        if (FavoritesOnly) q = q.Where(s => s.IsFavorite);
        if (SelectedGroup is not null) q = q.Where(s => s.GroupId == SelectedGroup.Id);

        if (!string.IsNullOrWhiteSpace(SearchQuery))
        {
            var term = SearchQuery.Trim();
            q = q.Where(s =>
                s.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                s.Address.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                s.Protocol.ToString().Contains(term, StringComparison.OrdinalIgnoreCase) ||
                (s.CountryName?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false));
        }

        q = SortBy switch
        {
            "Name" => q.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase),
            "Latency" => q.OrderBy(s => s.LastHttpLatencyMs ?? s.LastTcpLatencyMs ?? int.MaxValue),
            "Protocol" => q.OrderBy(s => s.Protocol),
            "Country" => q.OrderBy(s => s.CountryName ?? "ZZZ", StringComparer.OrdinalIgnoreCase),
            _ => q.OrderBy(s => s.SortOrder).ThenBy(s => s.Name)
        };

        FilteredServers.Clear();
        foreach (var item in q)
        {
            FilteredServers.Add(new ServerRowViewModel(item));
        }
    }

    [RelayCommand]
    private async Task ImportFromUriInputAsync()
    {
        if (string.IsNullOrWhiteSpace(ImportUriInput))
        {
            StatusMessage = "Paste one or more share URIs first.";
            return;
        }

        var results = uriParser.ParseMultiple(ImportUriInput);
        var imported = new List<ServerProfile>();
        var errors = new List<string>();
        foreach (var r in results)
        {
            if (r.Success && r.Value is not null)
            {
                r.Value.GroupId = SelectedGroup?.Id;
                r.Value.SortOrder = _allServers.Count + imported.Count;
                imported.Add(r.Value);
            }
            else
            {
                errors.AddRange(r.Errors);
            }
        }

        if (imported.Count > 0)
        {
            await serverRepo.UpsertManyAsync(imported);
            ImportUriInput = string.Empty;
            await LoadAsync();
        }

        StatusMessage = errors.Count > 0
            ? $"Imported {imported.Count} server(s). Errors: {string.Join(" | ", errors.Take(2))}"
            : $"Successfully imported {imported.Count} server(s).";
    }

    [RelayCommand]
    private async Task ImportTextBatchAsync(string text)
    {
        ImportUriInput = text;
        await ImportFromUriInputAsync();
    }

    [RelayCommand]
    private async Task ImportQrImageFileAsync(string filePath)
    {
        var decoded = QrCodeService.DecodeFromFile(filePath);
        if (string.IsNullOrWhiteSpace(decoded))
        {
            StatusMessage = "No valid QR code payload detected in the selected image.";
            return;
        }

        ImportUriInput = decoded;
        await ImportFromUriInputAsync();
    }

    [RelayCommand]
    private void OpenNewServerEditor()
    {
        EditingServerId = null;
        EditName = "New Server";
        EditProtocol = ProtocolType.Vless;
        EditAddress = "";
        EditPort = 443;
        EditSecret = "";
        EditTransport = TransportType.Tcp;
        EditSecurity = SecurityType.Tls;
        EditSni = "";
        EditHost = "";
        EditPath = "/";
        EditFlow = "";
        EditFingerprint = "chrome";
        EditRealityPbk = "";
        EditRealitySid = "";
        EditMethod = "aes-256-gcm";
        EditPreferredCore = CoreType.Auto;
        IsEditorOpen = true;
    }

    [RelayCommand]
    private void EditServer(ServerRowViewModel? row)
    {
        if (row is null) return;
        var s = row.Model;
        EditingServerId = s.Id;
        EditName = s.Name;
        EditProtocol = s.Protocol;
        EditAddress = s.Address;
        EditPort = s.Port;
        EditSecret = s.Uuid ?? s.Password ?? s.WireGuardPrivateKey ?? "";
        EditTransport = s.Transport;
        EditSecurity = s.Security;
        EditSni = s.Sni ?? "";
        EditHost = s.Host ?? "";
        EditPath = s.Path ?? "/";
        EditFlow = s.Flow ?? "";
        EditFingerprint = s.Fingerprint ?? "chrome";
        EditRealityPbk = s.RealityPublicKey ?? "";
        EditRealitySid = s.RealityShortId ?? "";
        EditMethod = s.Method ?? "aes-256-gcm";
        EditPreferredCore = s.PreferredCore;
        IsEditorOpen = true;
    }

    [RelayCommand]
    private async Task SaveServerEditorAsync()
    {
        var profile = EditingServerId.HasValue
            ? _allServers.FirstOrDefault(x => x.Id == EditingServerId.Value) ?? new ServerProfile()
            : new ServerProfile { GroupId = SelectedGroup?.Id, SortOrder = _allServers.Count };

        profile.Name = string.IsNullOrWhiteSpace(EditName) ? $"{EditAddress}:{EditPort}" : EditName.Trim();
        profile.Protocol = EditProtocol;
        profile.Address = EditAddress.Trim();
        profile.Port = EditPort;
        profile.Transport = EditTransport;
        profile.Security = EditSecurity;
        profile.Sni = string.IsNullOrWhiteSpace(EditSni) ? null : EditSni.Trim();
        profile.Host = string.IsNullOrWhiteSpace(EditHost) ? null : EditHost.Trim();
        profile.Path = string.IsNullOrWhiteSpace(EditPath) ? null : EditPath.Trim();
        profile.Flow = string.IsNullOrWhiteSpace(EditFlow) ? null : EditFlow.Trim();
        profile.Fingerprint = string.IsNullOrWhiteSpace(EditFingerprint) ? null : EditFingerprint.Trim();
        profile.RealityPublicKey = string.IsNullOrWhiteSpace(EditRealityPbk) ? null : EditRealityPbk.Trim();
        profile.RealityShortId = string.IsNullOrWhiteSpace(EditRealitySid) ? null : EditRealitySid.Trim();
        profile.Method = string.IsNullOrWhiteSpace(EditMethod) ? null : EditMethod.Trim();
        profile.PreferredCore = EditPreferredCore;

        if (EditProtocol is ProtocolType.Vless or ProtocolType.Vmess or ProtocolType.Tuic)
            profile.Uuid = EditSecret.Trim();
        else if (EditProtocol == ProtocolType.WireGuard)
            profile.WireGuardPrivateKey = EditSecret.Trim();
        else
            profile.Password = EditSecret.Trim();

        var errors = ServerProfileValidator.Validate(profile);
        if (errors.Count > 0)
        {
            StatusMessage = string.Join(" ", errors);
            return;
        }

        await serverRepo.UpsertAsync(profile);
        IsEditorOpen = false;
        await LoadAsync();
        StatusMessage = $"Saved server '{profile.Name}'.";
    }

    [RelayCommand]
    private void CancelEditor() => IsEditorOpen = false;

    [RelayCommand]
    private async Task DuplicateServerAsync(ServerRowViewModel? row)
    {
        if (row is null) return;
        var uri = uriParser.ToShareUri(row.Model);
        var parsed = uriParser.ParseUri(uri);
        if (parsed.Success && parsed.Value is not null)
        {
            parsed.Value.Name = $"{row.Model.Name} (Copy)";
            parsed.Value.GroupId = row.Model.GroupId;
            await serverRepo.UpsertAsync(parsed.Value);
            await LoadAsync();
        }
    }

    [RelayCommand]
    private async Task ToggleFavoriteAsync(ServerRowViewModel? row)
    {
        if (row is null) return;
        row.Model.IsFavorite = !row.Model.IsFavorite;
        row.IsFavorite = row.Model.IsFavorite;
        await serverRepo.UpsertAsync(row.Model);
    }

    [RelayCommand]
    private async Task DeleteSelectedAsync()
    {
        var ids = FilteredServers.Where(x => x.IsSelected).Select(x => x.Id).ToList();
        if (ids.Count == 0 && FocusedServer is not null)
        {
            ids.Add(FocusedServer.Id);
        }
        if (ids.Count == 0) return;

        await serverRepo.DeleteManyAsync(ids);
        await LoadAsync();
        StatusMessage = $"Deleted {ids.Count} server(s).";
    }

    [RelayCommand]
    private void SelectAll(bool selected)
    {
        foreach (var row in FilteredServers)
        {
            row.IsSelected = selected;
        }
    }

    [RelayCommand]
    private async Task RemoveDuplicatesAsync()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var toDelete = new List<Guid>();
        foreach (var s in _allServers)
        {
            if (!seen.Add(s.GetEndpointKey()))
            {
                toDelete.Add(s.Id);
            }
        }

        if (toDelete.Count > 0)
        {
            await serverRepo.DeleteManyAsync(toDelete);
            await LoadAsync();
        }
        StatusMessage = $"Removed {toDelete.Count} duplicate server(s).";
    }

    [RelayCommand]
    private async Task ConnectServerAsync(ServerRowViewModel? row)
    {
        if (row is null) return;
        dashboard.SelectedServer = row.Model;
        try
        {
            await orchestrator.ConnectAsync(row.Model);
            StatusMessage = $"Connected to {row.Name}.";
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
        }
    }

    [RelayCommand]
    private void GenerateQrForServer(ServerRowViewModel? row)
    {
        if (row is null) return;
        var uri = uriParser.ToShareUri(row.Model);
        QrPreviewBytes = QrCodeService.GeneratePngBytes(uri);
        QrPreviewTitle = row.Name;
    }

    [RelayCommand]
    private void CloseQrPreview() => QrPreviewBytes = null;

    public string GetSelectedShareUris()
    {
        var selected = FilteredServers.Where(x => x.IsSelected).Select(x => x.Model).ToList();
        if (selected.Count == 0)
        {
            selected = FilteredServers.Select(x => x.Model).ToList();
        }
        return string.Join(Environment.NewLine, selected.Select(uriParser.ToShareUri));
    }

    [RelayCommand]
    private async Task RunTcpTestsAsync() => await RunLatencyBatchAsync(LatencyCheckType.Tcp);

    [RelayCommand]
    private async Task RunHttpTestsAsync() => await RunLatencyBatchAsync(LatencyCheckType.HttpProxy);

    [RelayCommand]
    private void CancelTests() => _testCts?.Cancel();

    private async Task RunLatencyBatchAsync(LatencyCheckType checkType)
    {
        _testCts?.Cancel();
        _testCts = new CancellationTokenSource();
        var ct = _testCts.Token;

        IsTesting = true;
        try
        {
            var settings = await settingsStore.GetAppSettingsAsync(ct);
            var targets = FilteredServers.Select(r => r.Model).ToList();
            StatusMessage = $"Running {checkType} tests on {targets.Count} servers...";

            var progress = new Progress<LatencyTestResult>(res =>
            {
                var row = FilteredServers.FirstOrDefault(r => r.Id == res.ServerId);
                if (row is null) return;
                if (res.CheckType == LatencyCheckType.Tcp)
                    row.Model.LastTcpLatencyMs = res.Reachable ? res.LatencyMs : null;
                else
                    row.Model.LastHttpLatencyMs = res.Reachable ? res.LatencyMs : null;
                row.RefreshLatencyDisplay();
            });

            var resList = await latencyTester.TestBatchAsync(targets, checkType, settings.LatencyTestUrl, settings.LatencyTestConcurrency, 4000, progress, ct);
            await serverRepo.UpsertManyAsync(targets, CancellationToken.None);
            var reachableCount = resList.Count(r => r.Reachable);
            var firstError = resList.FirstOrDefault(r => !r.Reachable && !string.IsNullOrWhiteSpace(r.ErrorMessage))?.ErrorMessage;
            StatusMessage = reachableCount == 0 && firstError is not null
                ? $"{checkType} tests finished (0/{targets.Count} reachable): {firstError}"
                : $"Completed {checkType} latency tests ({reachableCount}/{targets.Count} reachable).";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Latency test cancelled.";
        }
        finally
        {
            IsTesting = false;
        }
    }

    [RelayCommand]
    private async Task CreateGroupAsync()
    {
        if (string.IsNullOrWhiteSpace(NewGroupName)) return;
        await serverRepo.UpsertGroupAsync(new ServerGroup { Name = NewGroupName.Trim(), SortOrder = Groups.Count });
        NewGroupName = string.Empty;
        await LoadAsync();
    }
}
