using Elino.Infrastructure.Windows;

namespace Elino.PrivilegedHelper;

/// <summary>
/// Standalone elevated helper executable entry point delegating to <see cref="PrivilegedHelperHost"/>.
/// </summary>
public static class Program
{
    public static Task<int> Main(string[] args) => PrivilegedHelperHost.RunAsync(args);
}
