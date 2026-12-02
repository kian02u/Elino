using Elino.Application.Services;
using Elino.Cores.Abstractions;
using Elino.Domain.Interfaces;
using Elino.Infrastructure.Diagnostics;
using Elino.Infrastructure.Networking;
using Elino.Infrastructure.Persistence;
using Elino.Infrastructure.Security;
using Elino.Infrastructure.Subscriptions;
using Elino.Infrastructure.Updates;
using Elino.Infrastructure.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;

namespace Elino.Infrastructure;

/// <summary>Registers all Elino core, persistence, security, and Windows networking services.</summary>
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddElinoCoreServices(this IServiceCollection services, string? customDataDir = null)
    {
        var paths = new AppPaths(customDataDir);
        services.AddSingleton(paths);

        var serilogLogger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.File(
                Path.Combine(paths.LogsDirectory, "elino-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14,
                shared: true)
            .CreateLogger();

        services.AddLogging(b =>
        {
            b.ClearProviders();
            b.AddSerilog(serilogLogger, dispose: true);
        });

        services.AddSingleton<ISecretProtector, DpapiSecretProtector>();
        services.AddSingleton<ILogRedactor, LogRedactor>();

        services.AddSingleton<SqliteDatabaseContext>();
        services.AddSingleton<IDatabaseMaintenanceService>(sp => sp.GetRequiredService<SqliteDatabaseContext>());
        services.AddSingleton<IServerRepository, SqliteServerRepository>();
        services.AddSingleton<ISubscriptionRepository, SqliteSubscriptionRepository>();
        services.AddSingleton<IRoutingRepository, SqliteRoutingRepository>();
        services.AddSingleton<ITrafficRepository, SqliteTrafficRepository>();
        services.AddSingleton<ISettingsStore, SqliteSettingsStore>();
        services.AddSingleton<IThemeRepository, SqliteThemeRepository>();

        services.AddSingleton<PrivilegedHelperClient>();
        services.AddSingleton<ITunProcessLauncher>(sp => sp.GetRequiredService<PrivilegedHelperClient>());
        services.AddSingleton<IKillSwitchManager>(sp => sp.GetRequiredService<PrivilegedHelperClient>());
        services.AddSingleton<ISystemProxyManager, WindowsSystemProxyManager>();

        services.AddSingleton<ICoreManager, CoreManager>();
        services.AddSingleton<IServerUriParser, ServerUriParser>();
        services.AddSingleton<ISubscriptionParser, SubscriptionParser>();
        services.AddSingleton<ISubscriptionService, SubscriptionService>();
        services.AddSingleton<ILatencyTester, LatencyTester>();
        services.AddSingleton<IBackupService, BackupService>();
        services.AddSingleton<IDiagnosticsService, DiagnosticsService>();
        services.AddSingleton<IUpdateService>(_ => new GitHubUpdateService());

        services.AddSingleton<IConnectionOrchestrator>(sp => new ConnectionOrchestrator(
            sp.GetRequiredService<ICoreManager>(),
            sp.GetRequiredService<ISettingsStore>(),
            sp.GetRequiredService<IServerRepository>(),
            sp.GetRequiredService<IRoutingRepository>(),
            sp.GetRequiredService<ITrafficRepository>(),
            sp.GetRequiredService<ISystemProxyManager>(),
            sp.GetRequiredService<IKillSwitchManager>(),
            sp.GetRequiredService<ILogRedactor>(),
            sp.GetRequiredService<ILogger<ConnectionOrchestrator>>(),
            paths.RuntimeDirectory));

        return services;
    }
}
