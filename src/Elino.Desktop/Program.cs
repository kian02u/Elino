using Avalonia;
using Elino.Infrastructure.Windows;

namespace Elino.Desktop;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Contains("--elino-helper", StringComparer.OrdinalIgnoreCase))
        {
            var forwarded = args.Where(a => !string.Equals(a, "--elino-helper", StringComparison.OrdinalIgnoreCase)).ToArray();
            return PrivilegedHelperHost.RunAsync(forwarded).GetAwaiter().GetResult();
        }

        using var singleInstance = new SingleInstanceGuard();
        if (!singleInstance.IsPrimaryInstance)
        {
            SingleInstanceGuard.SignalExistingInstance();
            return 0;
        }

        App.SingleInstance = singleInstance;
        App.LaunchArgs = args;

        return BuildAvaloniaApp()
            .StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
