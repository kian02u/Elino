using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Elino.Desktop.Controls;
using Elino.Desktop.Localization;
using Elino.Domain.Entities;
using Elino.Domain.Interfaces;

namespace Elino.Desktop.ViewModels;

public sealed partial class SubscriptionItemViewModel(Subscription model) : ObservableObject
{
    public Subscription Model { get; } = model;
    public Guid Id => Model.Id;
    public string Name => Model.Name;
    public string Url => Model.Url;
    public int ServerCount => Model.ServerCount;
    public bool AutoRefresh => Model.AutoRefresh;
    public int IntervalMinutes => Model.RefreshIntervalMinutes;
    public string LastUpdatedText => Model.LastUpdatedUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "Never";
    public string NextUpdateText => Model.NextUpdateUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "Manual";
    public string ExpireText => Model.ExpireAtUtc?.ToLocalTime().ToString("yyyy-MM-dd") ?? "Unlimited / Unknown";
    public string LastStatus => Model.LastStatus;
    public string? LastError => Model.LastError;

    public string QuotaText
    {
        get
        {
            var used = (Model.UploadUsedBytes ?? 0) + (Model.DownloadUsedBytes ?? 0);
            if (Model.TotalQuotaBytes is > 0)
            {
                var rem = Math.Max(0, Model.TotalQuotaBytes.Value - used);
                return $"Used {ByteFormatHelper.FormatBytes(used)} / {ByteFormatHelper.FormatBytes(Model.TotalQuotaBytes.Value)} (Rem: {ByteFormatHelper.FormatBytes(rem)})";
            }
            return used > 0 ? $"Up: {ByteFormatHelper.FormatBytes(Model.UploadUsedBytes ?? 0)} | Down: {ByteFormatHelper.FormatBytes(Model.DownloadUsedBytes ?? 0)}" : "Quota not reported";
        }
    }

    public double QuotaPercent
        => Model.TotalQuotaBytes is > 0
            ? Math.Clamp(((Model.UploadUsedBytes ?? 0) + (Model.DownloadUsedBytes ?? 0)) * 100.0 / Model.TotalQuotaBytes.Value, 0, 100)
            : 0;
}

public sealed partial class SubscriptionsViewModel(
    LocalizationManager loc,
    ISubscriptionRepository subRepo,
    ISubscriptionService subService,
    IServerRepository serverRepo,
    ServersViewModel serversVm) : ViewModelBase(loc)
{
    [ObservableProperty] private string _inputName = string.Empty;
    [ObservableProperty] private string _inputUrl = string.Empty;
    [ObservableProperty] private int _inputIntervalMinutes = 360;
    [ObservableProperty] private bool _inputAutoRefresh = true;
    [ObservableProperty] private ServerGroup? _selectedGroup;
    [ObservableProperty] private Guid? _editingId;
    [ObservableProperty] private SubscriptionItemViewModel? _selectedSubscription;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private bool _isBusy;

    public ObservableCollection<SubscriptionItemViewModel> Subscriptions { get; } = [];
    public ObservableCollection<ServerGroup> Groups { get; } = [];
    public ObservableCollection<SubscriptionUpdateRecord> SelectedHistory { get; } = [];

    public async Task LoadAsync()
    {
        Groups.Clear();
        foreach (var g in await serverRepo.GetGroupsAsync()) Groups.Add(g);

        Subscriptions.Clear();
        foreach (var sub in await subRepo.GetAllAsync())
        {
            Subscriptions.Add(new SubscriptionItemViewModel(sub));
        }

        if (SelectedSubscription is not null)
        {
            SelectedSubscription = Subscriptions.FirstOrDefault(x => x.Id == SelectedSubscription.Id);
        }
    }

    partial void OnSelectedSubscriptionChanged(SubscriptionItemViewModel? value)
    {
        SelectedHistory.Clear();
        if (value is null) return;
        foreach (var h in value.Model.UpdateHistory.OrderByDescending(x => x.TimestampUtc))
        {
            SelectedHistory.Add(h);
        }
    }

    [RelayCommand]
    private async Task SaveSubscriptionAsync()
    {
        if (string.IsNullOrWhiteSpace(InputName) || string.IsNullOrWhiteSpace(InputUrl))
        {
            StatusMessage = "Subscription Name and URL are required.";
            return;
        }

        if (!Uri.TryCreate(InputUrl.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            StatusMessage = "Subscription URL must be a valid http:// or https:// URL.";
            return;
        }

        var existing = EditingId.HasValue ? await subRepo.GetByIdAsync(EditingId.Value) : null;
        var sub = existing ?? new Subscription();
        sub.Name = InputName.Trim();
        sub.Url = InputUrl.Trim();
        sub.AutoRefresh = InputAutoRefresh;
        sub.RefreshIntervalMinutes = Math.Clamp(InputIntervalMinutes, 15, 10080);
        sub.GroupId = SelectedGroup?.Id;

        await subRepo.UpsertAsync(sub);
        var isNew = existing is null;
        EditingId = null;
        InputName = string.Empty;
        InputUrl = string.Empty;

        if (isNew)
        {
            await RefreshOneByIdAsync(sub.Id);
        }
        else
        {
            await LoadAsync();
            StatusMessage = $"Updated subscription settings for '{sub.Name}'.";
        }
    }

    [RelayCommand]
    private void BeginEdit(SubscriptionItemViewModel? item)
    {
        if (item is null) return;
        EditingId = item.Id;
        InputName = item.Name;
        InputUrl = item.Url;
        InputAutoRefresh = item.AutoRefresh;
        InputIntervalMinutes = item.IntervalMinutes;
        SelectedGroup = Groups.FirstOrDefault(g => g.Id == item.Model.GroupId);
    }

    [RelayCommand]
    private async Task RefreshOneAsync(SubscriptionItemViewModel? item)
    {
        if (item is null) return;
        await RefreshOneByIdAsync(item.Id);
    }

    private async Task RefreshOneByIdAsync(Guid id)
    {
        IsBusy = true;
        try
        {
            var rec = await subService.RefreshAsync(id);
            await LoadAsync();
            await serversVm.LoadAsync();
            StatusMessage = rec.Succeeded
                ? $"Refreshed subscription ({rec.ImportedCount} servers, {rec.RemovedDuplicates} duplicates removed)."
                : $"Refresh failed (last valid servers kept): {rec.ErrorMessage}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RefreshAllAsync()
    {
        IsBusy = true;
        try
        {
            var all = await subRepo.GetAllAsync();
            var okCount = 0;
            var failCount = 0;
            foreach (var s in all)
            {
                var r = await subService.RefreshAsync(s.Id);
                if (r.Succeeded) okCount++; else failCount++;
            }
            await LoadAsync();
            await serversVm.LoadAsync();
            StatusMessage = $"Updated {okCount} subscription(s); {failCount} failed.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task DeleteSubscriptionAsync(SubscriptionItemViewModel? item)
    {
        if (item is null) return;
        await subRepo.DeleteAsync(item.Id);
        await LoadAsync();
        await serversVm.LoadAsync();
        StatusMessage = $"Deleted subscription '{item.Name}'.";
    }
}
