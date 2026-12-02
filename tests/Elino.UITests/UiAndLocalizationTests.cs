using Avalonia;
using Avalonia.Headless;
using Avalonia.Media;
using Elino.Desktop.Localization;
using Elino.Desktop.Themes;
using Elino.Desktop.ViewModels;
using Elino.Desktop.Views;
using Elino.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Elino.UITests;

public sealed class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<Elino.Desktop.App>()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions());
}

public sealed class UiAndLocalizationTests
{
    [Fact]
    public void LocalizationManager_SwitchesEnglishLtrAndPersianRtl()
    {
        var loc = new LocalizationManager();
        Assert.Equal(FlowDirection.LeftToRight, loc.FlowDirection);
        Assert.Equal("Elino", loc["App.Name"]);

        loc.SetLanguage("fa");
        Assert.Equal(FlowDirection.RightToLeft, loc.FlowDirection);
        Assert.Equal("الینو", loc["App.Name"]);
        Assert.Equal("داشبورد", loc["Nav.Dashboard"]);
    }

    [Fact]
    public async Task HeadlessSession_RendersMainWindowAndThemesAndAll14Pages()
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(TestAppBuilder));
        await session.Dispatch(async () =>
        {
            foreach (var preset in ThemePresets.GetBuiltInPresets())
            {
                ThemeEngine.Apply(preset);
                Assert.Equal(preset.Id, ThemeEngine.CurrentTheme.Id);
            }

            var tempDir = Path.Combine(Path.GetTempPath(), $"elino-ui-{Guid.NewGuid():N}");
            var sc = new ServiceCollection();
            sc.AddElinoCoreServices(tempDir);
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

            await using var sp = sc.BuildServiceProvider();
            var vm = sp.GetRequiredService<MainWindowViewModel>();
            await vm.InitializeAsync();

            var window = new MainWindow { DataContext = vm };
            window.Show();

            foreach (var key in Enum.GetValues<PageKey>())
            {
                vm.Navigate(key);
                Assert.Equal(key, vm.ActivePage);
                Assert.NotNull(vm.CurrentPageViewModel);
            }

            window.Close();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(tempDir, recursive: true); } catch { /* ignore */ }
        }, CancellationToken.None);
    }
}
