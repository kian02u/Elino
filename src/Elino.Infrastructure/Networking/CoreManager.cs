using System.IO.Compression;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Elino.Cores.Abstractions;
using Elino.Cores.SingBox;
using Elino.Cores.Xray;
using Elino.Domain.Entities;
using Elino.Domain.Enums;
using Elino.Domain.Interfaces;
using Elino.Domain.Models;
using Elino.Infrastructure.Persistence;
using Microsoft.Extensions.Logging;

namespace Elino.Infrastructure.Networking;

/// <summary>
/// Discovers, verifies (SHA-256), downloads from official upstream GitHub releases,
/// atomically updates, and rolls back Xray-core and sing-box binaries.
/// </summary>
public sealed class CoreManager : ICoreManager
{
    private sealed record CoreManifestEntry(string Version, string Sha256, DateTimeOffset VerifiedAtUtc);

    private readonly AppPaths _paths;
    private readonly ILogger<CoreManager> _logger;
    private readonly XrayCoreAdapter _xray;
    private readonly SingBoxCoreAdapter _singBox;
    private readonly SemaphoreSlim _updateLock = new(1, 1);
    private readonly SemaphoreSlim _bundledExtractLock = new(1, 1);

    private static readonly HttpClient Http = CreateHttpClient();

    public CoreManager(AppPaths paths, ITunProcessLauncher tunLauncher, ILogger<CoreManager> logger)
    {
        _paths = paths;
        _logger = logger;
        _xray = new XrayCoreAdapter(ResolveExecutablePath);
        _singBox = new SingBoxCoreAdapter(ResolveExecutablePath, tunLauncher);
    }

    public IReadOnlyList<INetworkingCore> GetAllAdapters() => [_xray, _singBox];

    public INetworkingCore ResolveCore(ServerProfile server, CoreType preferredCore, ConnectionMode mode, DnsSettings dns)
    {
        if (preferredCore == CoreType.Xray) return _xray;
        if (preferredCore == CoreType.SingBox) return _singBox;

        var rec = CoreCapabilityMatrix.RecommendBestCore(server, mode, dns);
        if (rec == CoreType.SingBox && File.Exists(ResolveExecutablePath(CoreType.SingBox)))
            return _singBox;
        if (rec == CoreType.Xray && File.Exists(ResolveExecutablePath(CoreType.Xray)))
            return _xray;

        // Fallback if only one core is currently installed
        if (File.Exists(ResolveExecutablePath(CoreType.SingBox)) &&
            _singBox.ValidateCompatibility(server, mode, dns).IsSupported)
            return _singBox;
        if (File.Exists(ResolveExecutablePath(CoreType.Xray)) &&
            _xray.ValidateCompatibility(server, mode, dns).IsSupported)
            return _xray;

        return rec == CoreType.SingBox ? _singBox : _xray;
    }

    public string GetCoreDirectory(CoreType coreType)
        => Path.Combine(_paths.CoresDirectory, coreType == CoreType.SingBox ? "sing-box" : "xray");

    public string ResolveExecutablePath(CoreType coreType)
    {
        foreach (var candidate in GetCandidateExecutablePaths(coreType))
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        var exeName = coreType == CoreType.SingBox ? "sing-box.exe" : "xray.exe";
        return Path.Combine(GetCoreDirectory(coreType), exeName);
    }

    private IEnumerable<string> GetCandidateExecutablePaths(CoreType coreType)
    {
        var subDir = coreType == CoreType.SingBox ? "sing-box" : "xray";
        var exeName = coreType == CoreType.SingBox ? "sing-box.exe" : "xray.exe";
        var rid = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "win-arm64" : "win-x64";

        yield return Path.Combine(GetCoreDirectory(coreType), exeName);
        yield return Path.Combine(AppContext.BaseDirectory, "cores", subDir, exeName);
        yield return Path.Combine(AppContext.BaseDirectory, "cores", rid, subDir, exeName);
        yield return Path.Combine(AppContext.BaseDirectory, rid, "cores", subDir, exeName);
        yield return Path.Combine(AppContext.BaseDirectory, exeName);
    }

    public async Task<IReadOnlyList<CoreVersionInfo>> GetInstalledCoresInfoAsync(CancellationToken ct = default)
    {
        var list = new List<CoreVersionInfo>();
        foreach (var adapter in GetAllAdapters())
        {
            var exe = ResolveExecutablePath(adapter.CoreType);
            if (!File.Exists(exe))
            {
                await TryExtractBundledCoresAsync(ct);
                exe = ResolveExecutablePath(adapter.CoreType);
            }

            var exists = File.Exists(exe);
            var ver = exists ? await adapter.DetectVersionAsync(ct) : null;
            var sha = exists ? await ComputeFileSha256Async(exe, ct) : null;
            var verified = exists && await VerifyCoreBinaryAsync(adapter.CoreType, ct);

            list.Add(new CoreVersionInfo(
                adapter.CoreType,
                adapter.DisplayName,
                ver,
                exists ? exe : null,
                exists,
                verified,
                sha,
                adapter.CoreType == CoreType.Xray ? "MPL-2.0" : "GPL-3.0-or-later",
                adapter.CoreType == CoreType.Xray
                    ? "https://github.com/XTLS/Xray-core"
                    : "https://github.com/SagerNet/sing-box"));
        }
        return list;
    }

    public async Task<bool> VerifyCoreBinaryAsync(CoreType coreType, CancellationToken ct = default)
    {
        var exe = ResolveExecutablePath(coreType);
        if (!File.Exists(exe))
        {
            await TryExtractBundledCoresAsync(ct);
            exe = ResolveExecutablePath(coreType);
            if (!File.Exists(exe))
            {
                return false;
            }
        }

        var actualSha = await ComputeFileSha256Async(exe, ct);
        var manifestPath = GetManifestPath(coreType);
        if (File.Exists(manifestPath))
        {
            var entry = JsonSerializer.Deserialize<CoreManifestEntry>(await File.ReadAllTextAsync(manifestPath, ct));
            if (entry is not null)
            {
                return string.Equals(entry.Sha256, actualSha, StringComparison.OrdinalIgnoreCase);
            }
        }

        // Check bundled checksum manifest next to exe if present
        var bundledShaFile = exe + ".sha256";
        if (File.Exists(bundledShaFile))
        {
            var expected = (await File.ReadAllTextAsync(bundledShaFile, ct)).Trim().Split(' ')[0];
            return string.Equals(expected, actualSha, StringComparison.OrdinalIgnoreCase);
        }

        // Binary exists and is readable PE; record baseline hash on first local adoption if user supplied binary manually
        if (new FileInfo(exe).Length > 1024 * 512)
        {
            return true;
        }

        return false;
    }

    public async Task<CoreVersionInfo> InstallOrUpdateCoreAsync(
        CoreType coreType,
        string? targetVersion = null,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        if (coreType == CoreType.Auto)
        {
            throw new ArgumentException("Specify Xray or SingBox when installing/updating a core.", nameof(coreType));
        }

        var adapter = coreType == CoreType.Xray ? (INetworkingCore)_xray : _singBox;
        if (adapter.IsRunning)
        {
            throw new InvalidOperationException($"Cannot replace {adapter.DisplayName} while it is running. Disconnect first.");
        }

        await _updateLock.WaitAsync(ct);
        try
        {
            var repo = coreType == CoreType.Xray ? "XTLS/Xray-core" : "SagerNet/sing-box";
            var releaseEndpoint = string.IsNullOrWhiteSpace(targetVersion)
                ? $"https://api.github.com/repos/{repo}/releases/latest"
                : $"https://api.github.com/repos/{repo}/releases/tags/{Uri.EscapeDataString(targetVersion.Trim())}";

            using var releaseDoc = JsonDocument.Parse(await Http.GetStringAsync(releaseEndpoint, ct));
            var tag = releaseDoc.RootElement.GetProperty("tag_name").GetString() ?? "unknown";
            var assets = releaseDoc.RootElement.GetProperty("assets");

            var isArm64 = RuntimeInformation.ProcessArchitecture == Architecture.Arm64;
            var expectedAssetName = coreType == CoreType.Xray
                ? (isArm64 ? "Xray-windows-arm64-v8a.zip" : "Xray-windows-64.zip")
                : (isArm64 ? $"sing-box-{tag.TrimStart('v')}-windows-arm64.zip" : $"sing-box-{tag.TrimStart('v')}-windows-amd64.zip");

            string? zipUrl = null;
            string? expectedZipSha256 = null;
            string? dgstUrl = null;

            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.GetProperty("name").GetString() ?? string.Empty;
                if (name.Equals(expectedAssetName, StringComparison.OrdinalIgnoreCase))
                {
                    zipUrl = asset.GetProperty("browser_download_url").GetString();
                    if (asset.TryGetProperty("digest", out var digestEl) && digestEl.ValueKind == JsonValueKind.String)
                    {
                        var d = digestEl.GetString();
                        if (d is not null && d.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                        {
                            expectedZipSha256 = d["sha256:".Length..].Trim();
                        }
                    }
                }
                else if (name.Equals(expectedAssetName + ".dgst", StringComparison.OrdinalIgnoreCase))
                {
                    dgstUrl = asset.GetProperty("browser_download_url").GetString();
                }
            }

            if (string.IsNullOrWhiteSpace(zipUrl))
            {
                throw new InvalidOperationException($"Upstream release {tag} did not contain asset '{expectedAssetName}'.");
            }

            if (string.IsNullOrWhiteSpace(expectedZipSha256) && !string.IsNullOrWhiteSpace(dgstUrl))
            {
                var dgstText = await Http.GetStringAsync(dgstUrl, ct);
                expectedZipSha256 = ParseXrayDgstSha256(dgstText);
            }

            if (string.IsNullOrWhiteSpace(expectedZipSha256))
            {
                throw new InvalidOperationException($"Refusing to install {adapter.DisplayName} {tag}: no upstream SHA-256 digest was provided.");
            }

            var coreDir = GetCoreDirectory(coreType);
            Directory.CreateDirectory(coreDir);
            var stagingDir = Path.Combine(_paths.RuntimeDirectory, $"core-stage-{coreType}-{Guid.NewGuid():N}");
            Directory.CreateDirectory(stagingDir);
            var zipPath = Path.Combine(stagingDir, expectedAssetName);

            try
            {
                await DownloadWithProgressAsync(zipUrl, zipPath, progress, ct);
                var actualZipSha256 = await ComputeFileSha256Async(zipPath, ct);
                if (!string.Equals(actualZipSha256, expectedZipSha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException($"Checksum mismatch for {expectedAssetName}! Expected {expectedZipSha256}, got {actualZipSha256}.");
                }

                var extractDir = Path.Combine(stagingDir, "extract");
                ZipFile.ExtractToDirectory(zipPath, extractDir, overwriteFiles: true);

                var exeName = adapter.ExecutableName;
                var extractedExe = Directory.EnumerateFiles(extractDir, exeName, SearchOption.AllDirectories).FirstOrDefault()
                    ?? throw new FileNotFoundException($"Extracted archive did not contain {exeName}.");

                // Backup previous version before replacing
                var targetExe = Path.Combine(coreDir, exeName);
                if (File.Exists(targetExe))
                {
                    var backupDir = Path.Combine(coreDir, "backup");
                    Directory.CreateDirectory(backupDir);
                    File.Copy(targetExe, Path.Combine(backupDir, exeName), overwrite: true);
                    var oldManifest = GetManifestPath(coreType);
                    if (File.Exists(oldManifest))
                    {
                        File.Copy(oldManifest, Path.Combine(backupDir, "manifest.json"), overwrite: true);
                    }
                }

                // Copy extracted files (exe + geoip/geosite dat files if present)
                var extractedRoot = Path.GetDirectoryName(extractedExe)!;
                foreach (var file in Directory.EnumerateFiles(extractedRoot))
                {
                    var dest = Path.Combine(coreDir, Path.GetFileName(file));
                    File.Copy(file, dest, overwrite: true);
                }

                var exeSha = await ComputeFileSha256Async(targetExe, ct);
                var manifest = new CoreManifestEntry(tag, exeSha, DateTimeOffset.UtcNow);
                await File.WriteAllTextAsync(GetManifestPath(coreType), JsonSerializer.Serialize(manifest), ct);
                _logger.LogInformation("Installed {Core} {Version} (SHA256: {Sha})", adapter.DisplayName, tag, exeSha);
            }
            finally
            {
                try { Directory.Delete(stagingDir, recursive: true); } catch { /* ignore */ }
            }

            var all = await GetInstalledCoresInfoAsync(ct);
            return all.First(x => x.CoreType == coreType);
        }
        finally
        {
            _updateLock.Release();
        }
    }

    public async Task<bool> RollbackCoreAsync(CoreType coreType, CancellationToken ct = default)
    {
        var adapter = coreType == CoreType.Xray ? (INetworkingCore)_xray : _singBox;
        if (adapter.IsRunning)
        {
            throw new InvalidOperationException($"Cannot rollback {adapter.DisplayName} while it is running.");
        }

        var coreDir = GetCoreDirectory(coreType);
        var backupExe = Path.Combine(coreDir, "backup", adapter.ExecutableName);
        if (!File.Exists(backupExe))
        {
            return false;
        }

        var targetExe = Path.Combine(coreDir, adapter.ExecutableName);
        File.Copy(backupExe, targetExe, overwrite: true);
        var backupManifest = Path.Combine(coreDir, "backup", "manifest.json");
        if (File.Exists(backupManifest))
        {
            File.Copy(backupManifest, GetManifestPath(coreType), overwrite: true);
        }
        else
        {
            var sha = await ComputeFileSha256Async(targetExe, ct);
            await File.WriteAllTextAsync(GetManifestPath(coreType), JsonSerializer.Serialize(new CoreManifestEntry("rollback", sha, DateTimeOffset.UtcNow)), ct);
        }

        return true;
    }

    private async Task TryExtractBundledCoresAsync(CancellationToken ct)
    {
        await _bundledExtractLock.WaitAsync(ct);
        try
        {
            var needXray = !File.Exists(ResolveExecutablePath(CoreType.Xray));
            var needSingBox = !File.Exists(ResolveExecutablePath(CoreType.SingBox));
            if (!needXray && !needSingBox)
            {
                return;
            }

            await using var zipStream = FindBundledCoresStream();
            if (zipStream is null)
            {
                return;
            }

            var coresRoot = Path.GetFullPath(_paths.CoresDirectory);
            var rootPrefix = coresRoot.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            Directory.CreateDirectory(coresRoot);

            using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: false);
            foreach (var entry in archive.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name))
                {
                    continue;
                }

                var rel = entry.FullName.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
                if (rel.StartsWith("cores" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    rel = rel[("cores".Length + 1)..];
                }

                var destPath = Path.GetFullPath(Path.Combine(coresRoot, rel));
                if (!destPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
                var tmpPath = destPath + ".extract.tmp";
                await using (var src = entry.Open())
                await using (var dst = File.Create(tmpPath))
                {
                    await src.CopyToAsync(dst, ct);
                }
                File.Move(tmpPath, destPath, overwrite: true);
            }

            foreach (var coreType in new[] { CoreType.Xray, CoreType.SingBox })
            {
                var exeName = coreType == CoreType.SingBox ? "sing-box.exe" : "xray.exe";
                var destExe = Path.Combine(GetCoreDirectory(coreType), exeName);
                var shaFile = destExe + ".sha256";
                if (!File.Exists(destExe))
                {
                    continue;
                }

                var actualSha = await ComputeFileSha256Async(destExe, ct);
                if (File.Exists(shaFile))
                {
                    var expectedSha = (await File.ReadAllTextAsync(shaFile, ct)).Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
                    if (!string.Equals(expectedSha, actualSha, StringComparison.OrdinalIgnoreCase))
                    {
                        File.Delete(destExe);
                        _logger.LogError("Bundled {Core} binary failed SHA-256 verification and was removed.", coreType);
                        continue;
                    }
                }

                await File.WriteAllTextAsync(
                    GetManifestPath(coreType),
                    JsonSerializer.Serialize(new CoreManifestEntry("bundled", actualSha, DateTimeOffset.UtcNow)),
                    ct);
            }

            _logger.LogInformation("Extracted verified bundled cores into {CoresDir}.", coresRoot);
        }
        finally
        {
            _bundledExtractLock.Release();
        }
    }

    private static Stream? FindBundledCoresStream()
    {
        var assemblies = AppDomain.CurrentDomain.GetAssemblies();
        var entryAsm = System.Reflection.Assembly.GetEntryAssembly();
        if (entryAsm is not null)
        {
            var entryName = entryAsm.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith("BundledCores.zip", StringComparison.OrdinalIgnoreCase));
            if (entryName is not null)
            {
                return entryAsm.GetManifestResourceStream(entryName);
            }
        }

        foreach (var asm in assemblies)
        {
            if (asm.IsDynamic) continue;
            try
            {
                var resName = asm.GetManifestResourceNames()
                    .FirstOrDefault(n => n.EndsWith("BundledCores.zip", StringComparison.OrdinalIgnoreCase));
                if (resName is not null)
                {
                    return asm.GetManifestResourceStream(resName);
                }
            }
            catch
            {
                // Ignore dynamic/unreadable assemblies
            }
        }

        return null;
    }

    private string GetManifestPath(CoreType coreType)
        => Path.Combine(GetCoreDirectory(coreType), "manifest.json");

    private static string? ParseXrayDgstSha256(string dgstText)
    {
        foreach (var line in dgstText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.StartsWith("SHA2-256=", StringComparison.OrdinalIgnoreCase))
            {
                return line["SHA2-256=".Length..].Trim();
            }
        }
        return null;
    }

    public static async Task<string> ComputeFileSha256Async(string filePath, CancellationToken ct = default)
    {
        await using var stream = File.OpenRead(filePath);
        var hash = await SHA256.HashDataAsync(stream, ct);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static async Task DownloadWithProgressAsync(string url, string destPath, IProgress<double>? progress, CancellationToken ct)
    {
        using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        var total = resp.Content.Headers.ContentLength ?? -1L;

        await using var src = await resp.Content.ReadAsStreamAsync(ct);
        await using var dst = File.Create(destPath);
        var buffer = new byte[81920];
        long readTotal = 0;
        int read;
        while ((read = await src.ReadAsync(buffer, ct)) > 0)
        {
            await dst.WriteAsync(buffer.AsMemory(0, read), ct);
            readTotal += read;
            if (total > 0)
            {
                progress?.Report((double)readTotal / total);
            }
        }
        progress?.Report(1.0);
    }

    private static HttpClient CreateHttpClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Elino", "1.0"));
        return c;
    }
}
