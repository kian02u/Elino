using CommunityToolkit.Mvvm.ComponentModel;
using Elino.Desktop.Localization;

namespace Elino.Desktop.ViewModels;

public enum PageKey
{
    Dashboard,
    Servers,
    Subscriptions,
    Routing,
    TrafficMonitor,
    ActiveConnections,
    DnsSettings,
    Logs,
    Personalization,
    GeneralSettings,
    CoreManagement,
    BackupRestore,
    Diagnostics,
    About
}

public abstract class ViewModelBase(LocalizationManager loc) : ObservableObject
{
    public LocalizationManager Loc { get; } = loc;
}
