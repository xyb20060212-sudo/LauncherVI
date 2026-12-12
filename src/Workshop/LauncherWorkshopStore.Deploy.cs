using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LauncherVI.Engine;

namespace LauncherVI;
/// <summary>把 Mod 包部署到目标构建目录（纯搬迁自 LauncherWorkshopStore.cs）。</summary>
internal static partial class LauncherWorkshopStore
{
    private static WorkshopOperationResult DeployModPackageToTarget(
        string packagePath,
        string packageFileName,
        string packageSha256,
        string id,
        string displayName,
        string version,
        string sourceType,
        string installLayout,
        IReadOnlyList<string> proxyFiles,
        string proxyMarker,
        string configPath,
        ModTargetBuild target,
        LauncherWorkshopRegistry registry,
        Func<string, string?>? runningProcessChecker,
        string language)
    {
        string layout = LauncherWorkshopCatalogParser.NormalizeInstallLayout(installLayout);
        bool isAppDataMods = string.Equals(layout, LauncherWorkshopCatalogParser.LayoutAppDataMods, StringComparison.OrdinalIgnoreCase);

        string baseDir = isAppDataMods
            ? ResolveAppDataModsDir(target.Repo, id)
            : target.Directory;

        string? running = CheckRunningProcess(target.Directory, target.FileName, runningProcessChecker);
        if (!string.IsNullOrEmpty(running))
        {
            return new WorkshopOperationResult(
                false,
                FormatProcessLocked(language, target.Repo, running),
                baseDir,
                ProcessLocked: true);
        }

        LauncherPaths.EnsureDir(baseDir);
        string baseFull = Path.GetFullPath(baseDir);
        var deployMode = ResolveDeployMode(layout, target.Repo, baseFull);
        bool useProxy = deployMode == ResolvedModDeployMode.ProxyRoot;
        var previous = registry.FindForTarget("mod", id, target.Repo, baseFull);
        var proxySet = new HashSet<string>(proxyFiles, StringComparer.OrdinalIgnoreCase);

        // Stage extraction plan into a temporary folder first so we can verify hashes & proxy conflicts BEFORE touching target!
        string stagingDir = LauncherPaths.EnsureDir(Path.Combine(LauncherPaths.CacheDir, "workshop-staging"));
        string tempStage = Path.Combine(stagingDir, $"stage-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempStage);

        try
        {
            var plannedFiles = new List<(string StagedPath, string TargetRel, bool IsProxy, string Sha256)>();

            if (packageFileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                BuildZipDeployPlan(
                    packagePath,
                    tempStage,
                    deployMode,
                    proxySet,
                    plannedFiles);
            }
            else
            {
                string safeFile = Path.GetFileName(packageFileName);
                if (string.IsNullOrWhiteSpace(safeFile) || safeFile.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                    return new WorkshopOperationResult(false, "Mod 文件名不安全。");

                bool isProxyFile = useProxy && proxySet.Contains(safeFile);
                string rel = deployMode switch
                {
                    ResolvedModDeployMode.AppDataMods => safeFile,
                    ResolvedModDeployMode.ProxyRoot => safeFile,
                    ResolvedModDeployMode.DllLoaderDir => "DLL_Loader/dlls/" + safeFile,
                    _ => "mods/" + safeFile,
                };
                string staged = Path.Combine(tempStage, safeFile);
                File.Copy(packagePath, staged, overwrite: true);
                plannedFiles.Add((staged, rel, isProxyFile, ComputeFileSha256(staged)));
            }

            if (plannedFiles.Count == 0)
            {
                return new WorkshopOperationResult(false, Loc(language,
                    "压缩包中没有适用于该仓库布局的 Mod 文件。",
                    "壓縮檔中沒有適用於該倉庫佈局的 Mod 檔案。",
                    "Archive contains no mod files matching this repository layout.",
                    "このリポジトリ配置に適用できる Mod ファイルがアーカイブ内にありません。"));
            }

            // Preflight: validate paths & proxy conflict BEFORE modifying anything on disk!
            foreach (var pf in plannedFiles)
            {
                if (!LauncherPaths.TryResolveInside(baseFull, pf.TargetRel.Replace('/', Path.DirectorySeparatorChar), out string resolvedDest))
                    return new WorkshopOperationResult(false, $"Mod 目标路径校验失败：{pf.TargetRel}");
                if (LauncherPaths.HasReparsePoint(baseFull, Path.GetDirectoryName(resolvedDest) ?? baseFull))
                    return new WorkshopOperationResult(false, $"目标目录包含不安全的符号链接：{pf.TargetRel}");

                if (pf.IsProxy && File.Exists(resolvedDest))
                {
                    string? trackedSha = null;
                    previous?.FileHashes.TryGetValue(pf.TargetRel, out trackedSha);
                    if (!IsOwnedProxyFile(resolvedDest, proxyMarker, trackedSha, pf.Sha256))
                    {
                        string conflict = FormatProxyConflict(language, Path.GetFileName(pf.TargetRel), target.Repo);
                        LauncherLog.Write("workshop", $"Proxy conflict blocked for {id} in {target.Repo}: {resolvedDest}");
                        return new WorkshopOperationResult(false, conflict, baseFull, ProxyConflict: true);
                    }
                }
            }

            // Clean up previously tracked files for this exact target build (safe proxy check inside CleanupTrackedModFiles).
            bool preserveDisabledState = previous is not null && !previous.Enabled;
            if (previous is not null)
                CleanupTrackedModFiles(previous);

            // Commit staged files atomically per file.
            var trackedRelFiles = new List<string>(plannedFiles.Count);
            var disabledRelFiles = new List<string>();
            var fileHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var deployedProxyNames = new List<string>();

            foreach (var pf in plannedFiles)
            {
                bool writeDisabled = preserveDisabledState && IsToggleableDll(pf.TargetRel);
                string actualRel = writeDisabled ? pf.TargetRel + DisabledSuffix : pf.TargetRel;
                string destFull = Path.Combine(baseFull, actualRel.Replace('/', Path.DirectorySeparatorChar));
                string? destParent = Path.GetDirectoryName(destFull);
                if (!string.IsNullOrEmpty(destParent))
                    Directory.CreateDirectory(destParent);
                File.Copy(pf.StagedPath, destFull, overwrite: true);

                trackedRelFiles.Add(pf.TargetRel);
                if (writeDisabled)
                    disabledRelFiles.Add(actualRel);
                fileHashes[pf.TargetRel] = pf.Sha256;
                if (pf.IsProxy)
                {
                    string pName = Path.GetFileName(pf.TargetRel);
                    if (!deployedProxyNames.Contains(pName, StringComparer.OrdinalIgnoreCase))
                        deployedProxyNames.Add(pName);
                }
            }

            var modRecord = new WorkshopInstalledRecord
            {
                Id = id,
                Kind = "mod",
                SourceType = sourceType,
                DisplayName = displayName,
                Version = version,
                Sha256 = packageSha256,
                TargetRepo = target.Repo,
                TargetVersion = target.Version,
                TargetBuildId = target.BuildId,
                InstalledPath = baseFull,
                Files = trackedRelFiles,
                FileHashes = fileHashes,
                Enabled = !preserveDisabledState,
                DisabledFiles = disabledRelFiles,
                InstallLayout = layout,
                ProxyFiles = deployedProxyNames.Count > 0 ? deployedProxyNames : [.. proxyFiles],
                ProxyMarker = proxyMarker,
                ConfigPath = LauncherWorkshopCatalogParser.NormalizeSafeConfigPathToken(configPath),
                InstalledAt = DateTimeOffset.UtcNow.ToString("O"),
            };

            if (previous is not null)
                registry.ReplaceRecord(previous, modRecord);
            else
                registry.Upsert(modRecord);

            LauncherLog.Write("workshop",
                $"Deployed mod {id} ({version}, layout={layout}, proxy={useProxy}, {trackedRelFiles.Count} files) -> {target.Repo} ({baseFull})");

            return new WorkshopOperationResult(true, Loc(language,
                $"Mod「{displayName}」已安装至 {target.Repo}。",
                $"Mod「{displayName}」已安裝至 {target.Repo}。",
                $"Mod \"{displayName}\" installed to {target.Repo}.",
                $"Mod「{displayName}」を {target.Repo} にインストールしました。"), baseFull, modRecord);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            LauncherLog.Write("workshop", $"Deploy mod {id} to {target.Repo} failed: {error.Message}");
            return new WorkshopOperationResult(false, Loc(language,
                $"部署到 {target.Repo} 失败：{error.Message}",
                $"部署到 {target.Repo} 失敗：{error.Message}",
                $"Deploy to {target.Repo} failed: {error.Message}",
                $"{target.Repo} への配置に失敗しました：{error.Message}"), baseFull);
        }
        finally
        {
            LauncherPaths.DeleteTree(tempStage);
        }
    }

    private static void BuildZipDeployPlan(
        string zipPath,
        string tempStage,
        ResolvedModDeployMode deployMode,
        HashSet<string> proxySet,
        List<(string StagedPath, string TargetRel, bool IsProxy, string Sha256)> plannedFiles)
    {
        using var archive = ZipFile.OpenRead(zipPath);
        var validEntries = new List<(ZipArchiveEntry Entry, string NormName)>();
        long totalUncompressed = 0;

        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name))
                continue;
            string norm = entry.FullName.Replace('\\', '/').TrimStart('/');
            if (norm.Length == 0 || norm.StartsWith("__MACOSX/", StringComparison.OrdinalIgnoreCase))
                continue;
            totalUncompressed += entry.Length;
            if (totalUncompressed > MaxPackageBytes * 2)
                throw new InvalidDataException("压缩包解压后体积超出安全上限。");
            validEntries.Add((entry, norm));
        }

        bool hasModsFolder = validEntries.Any(e => e.NormName.StartsWith("mods/", StringComparison.OrdinalIgnoreCase));
        bool hasProxyFolder = validEntries.Any(e => e.NormName.StartsWith("proxy/", StringComparison.OrdinalIgnoreCase));

        var seenRel = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int stageIdx = 0;

        foreach (var (entry, norm) in validEntries)
        {
            string? targetRel = null;
            bool isProxy = false;

            switch (deployMode)
            {
                case ResolvedModDeployMode.AppDataMods:
                {
                    if (norm.StartsWith("proxy/", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (hasModsFolder && !norm.StartsWith("mods/", StringComparison.OrdinalIgnoreCase))
                        continue;
                    string stripped = norm.StartsWith("mods/", StringComparison.OrdinalIgnoreCase)
                        ? norm["mods/".Length..]
                        : norm;
                    if (string.IsNullOrWhiteSpace(stripped) || proxySet.Contains(Path.GetFileName(stripped)))
                        continue;
                    targetRel = stripped;
                    break;
                }
                case ResolvedModDeployMode.NativeModsDir:
                {
                    if (norm.StartsWith("proxy/", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (hasModsFolder)
                    {
                        if (!norm.StartsWith("mods/", StringComparison.OrdinalIgnoreCase))
                            continue;
                        targetRel = norm;
                    }
                    else
                    {
                        string fileName = Path.GetFileName(norm);
                        if (proxySet.Contains(fileName) && !norm.Contains('/'))
                            continue;
                        targetRel = "mods/" + norm;
                    }
                    break;
                }
                case ResolvedModDeployMode.DllLoaderDir:
                {
                    if (norm.StartsWith("proxy/", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (hasModsFolder)
                    {
                        if (!norm.StartsWith("mods/", StringComparison.OrdinalIgnoreCase))
                            continue;
                        string stripped = norm["mods/".Length..];
                        if (string.IsNullOrWhiteSpace(stripped))
                            continue;
                        targetRel = "DLL_Loader/dlls/" + stripped;
                    }
                    else
                    {
                        string fileName = Path.GetFileName(norm);
                        if (proxySet.Contains(fileName) && !norm.Contains('/'))
                            continue;
                        targetRel = "DLL_Loader/dlls/" + norm;
                    }
                    break;
                }
                case ResolvedModDeployMode.ProxyRoot:
                {
                    if (hasProxyFolder)
                    {
                        // Unified archive with dedicated standalone proxy/ folder (e.g. proxy/winmm.dll):
                        // deploy ONLY proxy/* directly to repo root, skipping mods/* and root metadata files.
                        if (!norm.StartsWith("proxy/", StringComparison.OrdinalIgnoreCase))
                            continue;
                        string stripped = norm["proxy/".Length..];
                        if (string.IsNullOrWhiteSpace(stripped))
                            continue;
                        targetRel = stripped;
                        isProxy = proxySet.Count == 0
                            ? stripped.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && !stripped.Contains('/')
                            : proxySet.Contains(Path.GetFileName(stripped)) && !stripped.Contains('/');
                    }
                    else if (hasModsFolder)
                    {
                        // Archive has mods/* + root proxy DLL (no proxy/ folder).
                        string fileName = Path.GetFileName(norm);
                        if (!norm.Contains('/') && proxySet.Contains(fileName))
                        {
                            targetRel = norm;
                            isProxy = true;
                        }
                        else if (norm.StartsWith("mods/", StringComparison.OrdinalIgnoreCase))
                        {
                            targetRel = norm;
                        }
                    }
                    else
                    {
                        // Flat proxy-root archive.
                        string fileName = Path.GetFileName(norm);
                        bool matchesProxy = !norm.Contains('/') && proxySet.Contains(fileName);
                        targetRel = norm;
                        isProxy = matchesProxy;
                    }
                    break;
                }
            }

            if (string.IsNullOrWhiteSpace(targetRel))
                continue;

            string cleanRel = targetRel.Replace('\\', '/').TrimStart('/');
            if (cleanRel.Length == 0 || !seenRel.Add(cleanRel))
                continue;

            string stagedFile = Path.Combine(tempStage, $"{stageIdx++}-{Path.GetFileName(cleanRel)}");
            if (!LauncherPaths.TryResolveInside(tempStage, stagedFile, out string resolvedStage))
                throw new InvalidDataException($"压缩包包含非法路径：{entry.FullName}");

            entry.ExtractToFile(resolvedStage, overwrite: true);
            plannedFiles.Add((resolvedStage, cleanRel, isProxy, ComputeFileSha256(resolvedStage)));
        }
    }

    private static async Task<(bool Ok, string Error, string Sha256)> DownloadAndVerifyAsync(
        Uri uri,
        string tempFile,
        string? expectedSha256,
        IProgress<double>? progress,
        CancellationToken cancellation,
        HttpClient? httpClientOverride,
        string language)
    {
        var client = httpClientOverride ?? LauncherHttpAccess.Client;
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        long? contentLength = response.Content.Headers.ContentLength;
        if (contentLength is > MaxPackageBytes)
        {
            return (false, Loc(language,
                "安装包体积超过安全上限（128 MB）。",
                "安裝包體積超過安全上限（128 MB）。",
                "Package exceeds the 128 MB safety limit.",
                "パッケージサイズが 128 MB の安全上限を超えています。"), string.Empty);
        }

        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long total = 0;
        await using (var remote = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false))
        await using (var local = new FileStream(tempFile, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
        {
            byte[] buffer = new byte[81920];
            int read;
            while ((read = await remote.ReadAsync(buffer, cancellation).ConfigureAwait(false)) > 0)
            {
                total += read;
                if (total > MaxPackageBytes)
                {
                    return (false, Loc(language,
                        "安装包体积超过安全上限（128 MB）。",
                        "安裝包體積超過安全上限（128 MB）。",
                        "Package exceeds the 128 MB safety limit.",
                        "パッケージサイズが 128 MB の安全上限を超えています。"), string.Empty);
                }
                sha.AppendData(buffer, 0, read);
                await local.WriteAsync(buffer.AsMemory(0, read), cancellation).ConfigureAwait(false);
                if (contentLength is > 0)
                    progress?.Report(Math.Clamp((double)total / contentLength.Value, 0.0, 0.90));
            }
        }

        string actualHash = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
        if (!string.IsNullOrEmpty(expectedSha256) &&
            !string.Equals(actualHash, expectedSha256, StringComparison.OrdinalIgnoreCase))
        {
            return (false, Loc(language,
                "安装包 SHA-256 校验失败，已中止导入。",
                "安裝包 SHA-256 校驗失敗，已中止匯入。",
                "Package SHA-256 verification failed; installation aborted.",
                "パッケージの SHA-256 検証に失敗したため中止しました。"), string.Empty);
        }

        return (true, string.Empty, actualHash);
    }

    internal static string ResolveModDestination(string? repoId, string itemId)
    {
        if (!string.IsNullOrWhiteSpace(repoId))
        {
            var installed = LauncherInstalledBuilds.Load()
                .FirstOrDefault(b => string.Equals(b.Repo, repoId, StringComparison.OrdinalIgnoreCase) && Directory.Exists(b.Directory));
            if (installed is not null)
                return installed.Directory;
        }
        return Path.Combine(LauncherPaths.DownloadDir, "workshop-mods", LauncherPaths.SafeSegment(itemId));
    }

    internal static List<string> ExtractZipSafely(string zipPath, string destinationRoot)
    {
        var tracked = new List<string>();
        using var archive = ZipFile.OpenRead(zipPath);
        long totalUncompressed = 0;
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name))
                continue;
            totalUncompressed += entry.Length;
            if (totalUncompressed > MaxPackageBytes * 2)
                throw new InvalidDataException("压缩包解压后体积超出安全上限。");
            string candidate = Path.Combine(destinationRoot, entry.FullName);
            if (!LauncherPaths.TryResolveInside(destinationRoot, candidate, out string resolved))
                throw new InvalidDataException($"压缩包包含非法路径：{entry.FullName}");
            string? dir = Path.GetDirectoryName(resolved);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            entry.ExtractToFile(resolved, overwrite: true);
            string relative = Path.GetRelativePath(destinationRoot, resolved).Replace('\\', '/');
            tracked.Add(relative);
        }
        return tracked;
    }

    private static void CleanupTrackedModFiles(WorkshopInstalledRecord record)
    {
        if (string.IsNullOrWhiteSpace(record.InstalledPath) || !Directory.Exists(record.InstalledPath))
            return;

        string rootFull = Path.GetFullPath(record.InstalledPath);
        var toRemove = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string rel in record.Files)
        {
            if (string.IsNullOrWhiteSpace(rel))
                continue;
            string norm = rel.Replace('\\', '/');
            toRemove.Add(norm);
            if (IsToggleableDll(norm))
                toRemove.Add(norm + DisabledSuffix);
        }
        foreach (string rel in record.DisabledFiles)
        {
            if (!string.IsNullOrWhiteSpace(rel))
                toRemove.Add(rel.Replace('\\', '/'));
        }

        foreach (string rel in toRemove)
        {
            string candidate = Path.Combine(rootFull, rel.Replace('/', Path.DirectorySeparatorChar));
            if (!LauncherPaths.TryResolveInside(rootFull, candidate, out string resolved))
                continue;
            if (!File.Exists(resolved) || LauncherPaths.HasReparsePoint(rootFull, resolved))
                continue;

            string canonicalRel = rel.EndsWith(DisabledSuffix, StringComparison.OrdinalIgnoreCase)
                ? rel[..^DisabledSuffix.Length]
                : rel;

            // Never delete a third-party proxy DLL (e.g. if user replaced winmm.dll with MFG Unlocker).
            if (IsProxyRelativePath(canonicalRel, record.ProxyFiles))
            {
                record.FileHashes.TryGetValue(canonicalRel, out string? trackedSha);
                if (!IsOwnedProxyFile(resolved, record.ProxyMarker, trackedSha))
                {
                    LauncherLog.Write("workshop", $"Skipped deleting third-party proxy file during cleanup: {resolved}");
                    continue;
                }
            }

            File.Delete(resolved);
            PruneEmptyParents(Path.GetDirectoryName(resolved), rootFull);
        }
    }

    private static void PruneEmptyParents(string? dir, string stopAtRoot)
    {
        while (!string.IsNullOrWhiteSpace(dir))
        {
            string full = Path.GetFullPath(dir);
            if (string.Equals(full.TrimEnd(Path.DirectorySeparatorChar), stopAtRoot.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                break;
            if (!Directory.Exists(full) || Directory.EnumerateFileSystemEntries(full).Any())
                break;
            try { Directory.Delete(full); } catch { break; }
            dir = Path.GetDirectoryName(full);
        }
    }

    private static bool TryResolveExistingRelative(string rootFull, string rel, out string resolved)
    {
        resolved = string.Empty;
        if (string.IsNullOrWhiteSpace(rel))
            return false;
        string candidate = Path.Combine(rootFull, rel.Replace('/', Path.DirectorySeparatorChar));
        return LauncherPaths.TryResolveInside(rootFull, candidate, out resolved) && File.Exists(resolved);
    }

    private static bool IsToggleableDll(string relativePath) =>
        !string.IsNullOrWhiteSpace(relativePath) &&
        relativePath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);

    private static bool IsProxyRelativePath(string relativePath, IReadOnlyList<string> proxyFiles)
    {
        if (proxyFiles.Count == 0 || string.IsNullOrWhiteSpace(relativePath))
            return false;
        string norm = relativePath.Replace('\\', '/').TrimStart('/');
        // Proxy files live at the root of the repo build directory (not under mods/).
        if (norm.Contains('/'))
            return false;
        return proxyFiles.Any(p => string.Equals(p, norm, StringComparison.OrdinalIgnoreCase));
    }

    private static string? CheckRunningProcess(string? repoDir, string? expectedExeName, Func<string, string?>? customChecker)
    {
        if (string.IsNullOrWhiteSpace(repoDir))
            return null;
        return customChecker is not null
            ? customChecker(repoDir)
            : FindRunningProcessLockingRepo(repoDir, expectedExeName);
    }

    private static void RollbackMoves(List<(string From, string To)> moved)
    {
        for (int i = moved.Count - 1; i >= 0; i--)
        {
            try
            {
                if (File.Exists(moved[i].To) && !File.Exists(moved[i].From))
                    File.Move(moved[i].To, moved[i].From, overwrite: false);
            }
            catch
            {
                // Best-effort rollback.
            }
        }
    }

    internal static string ComputeFileSha256(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        byte[] hash = SHA256.HashData(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
