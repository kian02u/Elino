using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Data.Core.Plugins;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Elino.Desktop.Localization;
using Elino.Desktop.ViewModels;
using Elino.Desktop.Views;
using Elino.Domain.Interfaces;
using Elino.Infrastructure;
using Elino.Infrastructure.Windows;
using Microsoft.Extensions.DependencyInjection;

namespace Elino.Desktop;

public partial class App : Avalonia.Application
{
    public static SingleInstanceGuard? SingleInstance { get; set; }
    public static string[] LaunchArgs { get; set; } = [];
    public static ServiceProvider? Services { get; private set; }

    private bool _exitingExplicitly;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override async void OnFrameworkInitializationCompleted()
    {
        var sc = new ServiceCollection();
        sc.AddElinoCoreServices();
        sc.AddSingleton<LocalizationManager>();
        sc.AddSingleton<MainWindowViewModel>();
        sc.AddSingleton<DashboardViewModel>();
        sc.AddSingleton<ServersViewModel>();
        sc.AddSingleton<SubscriptionsViewModel>();
        sc.AddSingleton<RoutingViewModel>();
        sc.AddSingleton<TrafficMonitorViewModel>();
        sc.AddSingleton<ActiveConnectionsViewModel>();
        sc.AddSingleton<DnsSettingsViewModel>();
        sc.AddSingleton<LogsViewModel>();
        sc.AddSingleton<PersonalizationViewModel>();
        sc.AddSingleton<GeneralSettingsViewModel>();
        sc.AddSingleton<CoreManagementViewModel>();
        sc.AddSingleton<BackupRestoreViewModel>();
        sc.AddSingleton<DiagnosticsViewModel>();
        sc.AddSingleton<AboutViewModel>();
        Services = sc.BuildServiceProvider();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var mainVm = Services.GetRequiredService<MainWindowViewModel>();
            DataContext = mainVm;

            var startMinimized = LaunchArgs.Contains("--minimized", StringComparer.OrdinalIgnoreCase);
            SplashWindow? splash = null;
            if (!startMinimized)
            {
                splash = new SplashWindow();
                splash.Show();
            }

            try
            {
                splash?.UpdateStatus("Migrating database & recovering network state...");
                await mainVm.InitializeAsync();
            }
            catch (Exception ex)
            {
                mainVm.ShowBanner($"Initialization warning: {ex.Message}", isError: true);
            }

            var mainWindow = new MainWindow
            {
                DataContext = mainVm
            };
            desktop.MainWindow = mainWindow;
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            mainVm.ShowWindowRequested += (_, _) => ShowAndActivate(mainWindow);
            mainVm.ExitRequested += async (_, _) => await ExitCleanlyAsync(desktop);

            if (SingleInstance is not null)
            {
                SingleInstance.ActivationRequested += (_, _) => Dispatcher.UIThread.Post(() => ShowAndActivate(mainWindow));
            }

            mainWindow.Closing += async (_, e) =>
            {
                if (_exitingExplicitly) return;
                var settings = await Services.GetRequiredService<ISettingsStore>().GetAppSettingsAsync();
                if (settings.CloseToTray)
                {
                    e.Cancel = true;
                    mainWindow.Hide();
                }
                else
                {
                    e.Cancel = true;
                    await ExitCleanlyAsync(desktop);
                }
            };

            var appSettings = await Services.GetRequiredService<ISettingsStore>().GetAppSettingsAsync();
            if (!(startMinimized || appSettings.StartMinimized))
            {
                mainWindow.Show();
            }
            splash?.Close();
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static void ShowAndActivate(Window w)
    {
        if (!w.IsVisible) w.Show();
        if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
        w.Activate();
    }

    private async Task ExitCleanlyAsync(IClassicDesktopStyleApplicationLifetime desktop)
    {
        _exitingExplicitly = true;
        try
        {
            if (Services is not null)
            {
                var orchestrator = Services.GetRequiredService<IConnectionOrchestrator>();
                await orchestrator.DisconnectAsync();
                var helper = Services.GetRequiredService<PrivilegedHelperClient>();
                await helper.DisposeAsync();
                await Services.DisposeAsync();
            }
        }
        catch
        {
            // Ensure shutdown always completes
        }
        finally
        {
            desktop.Shutdown();
        }
    }
}
