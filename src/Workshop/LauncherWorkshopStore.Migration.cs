using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LauncherVI.Engine;

namespace LauncherVI;
/// <summary>升级时把已登记的 Mod 迁到同一仓库的新构建（纯搬迁自 LauncherWorkshopStore.cs）。</summary>
internal static partial class LauncherWorkshopStore
{
    /// <summary>
    /// Automatically migrates tracked Workshop &amp; local Mods from older builds of the SAME repository
    /// when a new version/build is deployed, preserving enabled/disabled state and proxy DLL conflict protection.
    /// Never throws into repository installation if an individual file is locked or missing.
    /// </summary>
    internal static ModMigrationSummary MigrateModsOnRepoUpgrade(
        InstalledBuild newBuild,
        LauncherWorkshopRegistry? registry = null,
        Func<string, string?>? runningProcessChecker = null)
    {
        if (string.IsNullOrWhiteSpace(newBuild.Repo) ||
            string.IsNullOrWhiteSpace(newBuild.Directory) ||
            !Directory.Exists(newBuild.Directory))
        {
            return new ModMigrationSummary(0, 0, [], []);
        }

        var reg = registry ?? LauncherWorkshopRegistry.Default();
        var repoMods = reg.FindByRepo(newBuild.Repo);
        if (repoMods.Count == 0)
            return new ModMigrationSummary(0, 0, [], []);

        string newDirFull = LauncherWorkshopRegistry.NormalizePath(newBuild.Directory);
        var migratedNames = new List<string>();
        var warnings = new List<string>();
        int migrated = 0;
        int skipped = 0;

        string? lockedProc = CheckRunningProcess(newDirFull, newBuild.FileName, runningProcessChecker);
        if (!string.IsNullOrEmpty(lockedProc))
        {
            string warn = $"跳过迁移 {newBuild.Repo} 的 Mod：检测到进程 {lockedProc} 正在运行。";
            LauncherLog.Write("workshop", warn);
            warnings.Add(warn);
            return new ModMigrationSummary(0, repoMods.Count, migratedNames, warnings);
        }

        // Group by (Id, SourceType) so we migrate the latest record for each distinct mod.
        var groups = repoMods.GroupBy(r => $"{r.Id}|{r.SourceType}", StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups)
        {
            // Already recorded for this exact new build directory? Nothing to migrate.
            if (group.Any(r => LauncherWorkshopRegistry.MatchesBuildPath(r.InstalledPath, newDirFull)))
                continue;

            var sourceRec = group
                .OrderByDescending(r => r.InstalledAt, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault(IsRecordPresentOnDisk);
            if (sourceRec is null)
                continue;

            // appdata-mods lives outside version directories; just update version metadata.
            if (string.Equals(sourceRec.InstallLayout, LauncherWorkshopCatalogParser.LayoutAppDataMods, StringComparison.OrdinalIgnoreCase))
            {
                var updated = CloneRecord(sourceRec);
                updated.TargetVersion = newBuild.Version;
                updated.TargetBuildId = newBuild.BuildId;
                reg.ReplaceRecord(sourceRec, updated);
                continue;
            }

            try
            {
                var (ok, warnMsg, newRecord) = MigrateSingleModRecord(sourceRec, newBuild, newDirFull);
                if (ok && newRecord is not null)
                {
                    reg.ReplaceRecord(sourceRec, newRecord);
                    migrated++;
                    migratedNames.Add(newRecord.EffectiveDisplayName);
                    LauncherLog.Write("workshop",
                        $"Migrated mod {newRecord.Id} ({(newRecord.Enabled ? "enabled" : "disabled")}) -> {newBuild.Repo} ({newBuild.Version})");
                }
                else
                {
                    skipped++;
                    if (!string.IsNullOrWhiteSpace(warnMsg))
                    {
                        warnings.Add(warnMsg);
                        LauncherLog.Write("workshop", warnMsg);
                    }
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                skipped++;
                string warn = $"迁移 Mod {sourceRec.Id} 到 {newBuild.Repo} ({newBuild.Version}) 失败：{error.Message}";
                warnings.Add(warn);
                LauncherLog.Write("workshop", warn);
            }
        }

        return new ModMigrationSummary(migrated, skipped, migratedNames, warnings);
    }

    private static (bool Ok, string Warning, WorkshopInstalledRecord? Record) MigrateSingleModRecord(
        WorkshopInstalledRecord sourceRec,
        InstalledBuild newBuild,
        string newDirFull)
    {
        string oldRoot = Path.GetFullPath(sourceRec.InstalledPath);
        bool oldRootIsModsSubdir = string.Equals(
            Path.GetFileName(oldRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
            "mods",
            StringComparison.OrdinalIgnoreCase);

        bool targetUsesProxy = ShouldUseProxyLayout(sourceRec.InstallLayout, newBuild.Repo, newDirFull);

        // Build copy plan first so proxy conflicts abort cleanly before copying anything.
        var copyPlan = new List<(string SrcFull, string DstFull, string CanonicalRel, string ActualRel, bool IsDisabled, string? Sha256)>();
        var disabledSet = new HashSet<string>(sourceRec.DisabledFiles, StringComparer.OrdinalIgnoreCase);

        foreach (string rawRel in sourceRec.Files)
        {
            if (string.IsNullOrWhiteSpace(rawRel))
                continue;
            string rel = rawRel.Replace('\\', '/').TrimStart('/');
            bool isProxy = IsProxyRelativePath(rel, sourceRec.ProxyFiles);
            if (isProxy && !targetUsesProxy)
                continue;

            bool isDisabled = !sourceRec.Enabled &&
                (disabledSet.Contains(rel + DisabledSuffix) ||
                 (!File.Exists(Path.Combine(oldRoot, rel.Replace('/', Path.DirectorySeparatorChar))) &&
                  File.Exists(Path.Combine(oldRoot, (rel + DisabledSuffix).Replace('/', Path.DirectorySeparatorChar)))));

            string srcRel = isDisabled ? rel + DisabledSuffix : rel;
            if (!LauncherPaths.TryResolveFileInside(oldRoot, srcRel.Replace('/', Path.DirectorySeparatorChar), out string srcFull))
                continue;

            string canonicalDestRel = oldRootIsModsSubdir && !rel.StartsWith("mods/", StringComparison.OrdinalIgnoreCase) && !isProxy
                ? "mods/" + rel
                : rel;
            string actualDestRel = isDisabled ? canonicalDestRel + DisabledSuffix : canonicalDestRel;

            if (!LauncherPaths.TryResolveInside(newDirFull, actualDestRel.Replace('/', Path.DirectorySeparatorChar), out string dstFull) ||
                LauncherPaths.HasReparsePoint(newDirFull, Path.GetDirectoryName(dstFull) ?? newDirFull))
                continue;

            string fileSha = ComputeFileSha256(srcFull);

            // Proxy conflict check on the new build directory!
            if (isProxy)
            {
                string activeProxyFull = Path.Combine(newDirFull, canonicalDestRel.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(activeProxyFull))
                {
                    sourceRec.FileHashes.TryGetValue(rel, out string? trackedSha);
                    if (!IsOwnedProxyFile(activeProxyFull, sourceRec.ProxyMarker, trackedSha, fileSha))
                    {
                        return (false,
                            $"迁移 Mod {sourceRec.Id} 到 {newBuild.Repo} ({newBuild.Version}) 时跳过：检测到第三方代理文件 {Path.GetFileName(canonicalDestRel)}。",
                            null);
                    }
                }
            }

            copyPlan.Add((srcFull, dstFull, canonicalDestRel, actualDestRel, isDisabled, fileSha));
        }

        if (copyPlan.Count == 0)
            return (false, $"迁移 Mod {sourceRec.Id} 时未找到可复制的已追踪文件。", null);

        var newFiles = new List<string>(copyPlan.Count);
        var newDisabled = new List<string>();
        var newHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in copyPlan)
        {
            string? parent = Path.GetDirectoryName(entry.DstFull);
            if (!string.IsNullOrEmpty(parent))
                Directory.CreateDirectory(parent);
            File.Copy(entry.SrcFull, entry.DstFull, overwrite: true);
            newFiles.Add(entry.CanonicalRel);
            if (entry.IsDisabled)
                newDisabled.Add(entry.ActualRel);
            if (!string.IsNullOrEmpty(entry.Sha256))
                newHashes[entry.CanonicalRel] = entry.Sha256;
        }

        var migratedRec = CloneRecord(sourceRec);
        migratedRec.TargetVersion = newBuild.Version;
        migratedRec.TargetBuildId = newBuild.BuildId;
        migratedRec.InstalledPath = newDirFull;
        migratedRec.Files = newFiles;
        migratedRec.DisabledFiles = newDisabled;
        migratedRec.FileHashes = newHashes;
        migratedRec.InstalledAt = DateTimeOffset.UtcNow.ToString("O");
        return (true, string.Empty, migratedRec);
    }

    private static WorkshopInstalledRecord CloneRecord(WorkshopInstalledRecord src) => new()
    {
        Id = src.Id,
        Kind = src.Kind,
        SourceType = src.SourceType,
        DisplayName = src.DisplayName,
        Version = src.Version,
        Sha256 = src.Sha256,
        TargetRepo = src.TargetRepo,
        TargetVersion = src.TargetVersion,
        TargetBuildId = src.TargetBuildId,
        InstalledPath = src.InstalledPath,
        Files = [.. src.Files],
        FileHashes = new Dictionary<string, string>(src.FileHashes, StringComparer.OrdinalIgnoreCase),
        Enabled = src.Enabled,
        DisabledFiles = [.. src.DisabledFiles],
        InstallLayout = src.InstallLayout,
        ProxyFiles = [.. src.ProxyFiles],
        ProxyMarker = src.ProxyMarker,
        ConfigPath = src.ConfigPath,
        InstalledAt = src.InstalledAt,
    };
}
