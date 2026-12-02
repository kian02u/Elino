using System.Security.AccessControl;
using System.Security.Principal;

namespace Elino.Infrastructure.Persistence;

/// <summary>Resolves portable or standard LocalAppData directory paths with restricted user permissions.</summary>
public sealed class AppPaths
{
    public bool IsPortable { get; }
    public string BaseDataDirectory { get; }
    public string DatabasePath => Path.Combine(BaseDataDirectory, "elino.db");
    public string CoresDirectory => Path.Combine(BaseDataDirectory, "cores");
    public string LogsDirectory => Path.Combine(BaseDataDirectory, "logs");
    public string BackupsDirectory => Path.Combine(BaseDataDirectory, "backups");
    public string RuntimeDirectory => Path.Combine(BaseDataDirectory, "runtime");
    public string ProxySnapshotPath => Path.Combine(BaseDataDirectory, "proxy-rollback.json");

    public AppPaths(string? customDataDir = null)
    {
        if (!string.IsNullOrWhiteSpace(customDataDir))
        {
            BaseDataDirectory = customDataDir;
            IsPortable = true;
        }
        else
        {
            var exeDir = AppContext.BaseDirectory;
            var portableFlag = Path.Combine(exeDir, "portable.flag");
            var portableData = Path.Combine(exeDir, "ElinoData");
            if (File.Exists(portableFlag) || Directory.Exists(portableData))
            {
                IsPortable = true;
                BaseDataDirectory = portableData;
            }
            else
            {
                IsPortable = false;
                BaseDataDirectory = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Elino");
            }
        }

        EnsureSecureDirectory(BaseDataDirectory);
        EnsureSecureDirectory(CoresDirectory);
        EnsureSecureDirectory(LogsDirectory);
        EnsureSecureDirectory(BackupsDirectory);
        EnsureSecureDirectory(RuntimeDirectory);
    }

    public static void EnsureSecureDirectory(string path)
    {
        Directory.CreateDirectory(path);
        try
        {
            var dirInfo = new DirectoryInfo(path);
            var security = dirInfo.GetAccessControl();
            var user = WindowsIdentity.GetCurrent().User;
            if (user is not null)
            {
                security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
                security.AddAccessRule(new FileSystemAccessRule(
                    user,
                    FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                    PropagationFlags.None,
                    AccessControlType.Allow));
                security.AddAccessRule(new FileSystemAccessRule(
                    new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                    FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                    PropagationFlags.None,
                    AccessControlType.Allow));
                dirInfo.SetAccessControl(security);
            }
        }
        catch
        {
            // Ignore ACL failures on filesystems without NTFS ACL support (e.g. exFAT USB sticks in portable mode)
        }
    }
}
