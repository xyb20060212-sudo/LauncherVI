using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LauncherVI.Engine;

namespace LauncherVI;

internal enum ResolvedModDeployMode
{
    NativeModsDir,
    DllLoaderDir,
    ProxyRoot,
    AppDataMods,
}

internal enum WorkshopInstallState
{
    NotInstalled,
    Installed,
    UpdateAvailable,
    BuiltIn,
    RepoExtraOnly,
}

internal sealed record ModTargetBuild(
    string Repo,
    string Version,
    string BuildId,
    string Directory,
    string FileName = "");

internal sealed class WorkshopInstalledRecord
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("kind")]
    public string Kind { get; set; } = "plugin";

    [JsonPropertyName("sourceType")]
    public string SourceType { get; set; } = "workshop";

    [JsonPropertyName("displayName")]
    public string DisplayName { get; set; } = string.Empty;

    [JsonPropertyName("version")]
    public string Version { get; set; } = string.Empty;

    [JsonPropertyName("sha256")]
    public string Sha256 { get; set; } = string.Empty;

    [JsonPropertyName("targetRepo")]
    public string TargetRepo { get; set; } = string.Empty;

    [JsonPropertyName("targetVersion")]
    public string TargetVersion { get; set; } = string.Empty;

    [JsonPropertyName("targetBuildId")]
    public string TargetBuildId { get; set; } = string.Empty;

    [JsonPropertyName("installedPath")]
    public string InstalledPath { get; set; } = string.Empty;

    [JsonPropertyName("files")]
    public List<string> Files { get; set; } = [];

    [JsonPropertyName("fileHashes")]
    public Dictionary<string, string> FileHashes { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;

    [JsonPropertyName("disabledFiles")]
    public List<string> DisabledFiles { get; set; } = [];

    [JsonPropertyName("installLayout")]
    public string InstallLayout { get; set; } = LauncherWorkshopCatalogParser.LayoutModsDir;

    [JsonPropertyName("proxyFiles")]
    public List<string> ProxyFiles { get; set; } = [];

    [JsonPropertyName("proxyMarker")]
    public string ProxyMarker { get; set; } = string.Empty;

    [JsonPropertyName("configPath")]
    public string ConfigPath { get; set; } = string.Empty;

    [JsonPropertyName("installedAt")]
    public string InstalledAt { get; set; } = string.Empty;

    [JsonIgnore]
    internal string EffectiveDisplayName =>
        !string.IsNullOrWhiteSpace(DisplayName) ? DisplayName : Id;
}

internal sealed record WorkshopOperationResult(
    bool Ok,
    string Message,
    string? InstalledPath = null,
    WorkshopInstalledRecord? Record = null,
    bool ProxyConflict = false,
    bool ProcessLocked = false);

internal sealed record ModRepoOperationDetail(
    string Repo,
    string Directory,
    bool Ok,
    string Action,
    string Message,
    bool ProxyConflict = false,
    bool ProcessLocked = false);

internal sealed record ModBatchOperationResult(
    bool Ok,
    string Summary,
    int InstalledCount,
    int UninstalledCount,
    int FailedCount,
    IReadOnlyList<ModRepoOperationDetail> Details,
    bool ShowBackupNotice = false);

internal sealed record WorkshopModInstallSummary(
    IReadOnlyList<WorkshopInstalledRecord> ActiveRecords,
    int InstalledRepoCount,
    int OutdatedRepoCount,
    int EnabledRepoCount,
    bool HasUpdate);

internal sealed record ModMigrationSummary(
    int MigratedCount,
    int SkippedCount,
    IReadOnlyList<string> MigratedModNames,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Persists exact installed Workshop plugin &amp; mod records in <c>workshop-installed.json</c> (v2 schema,
/// fully backward-compatible with v1 root-array files) so multi-repo installs, toggles, migrations,
/// updates, and uninstalls only touch tracked files and never damage user-placed mod files.
/// </summary>
internal sealed class LauncherWorkshopRegistry
{
    internal const int CurrentSchemaVersion = 2;

    private static readonly object s_gate = new();
    private static readonly JsonSerializerOptions s_jsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _filePath;

    internal LauncherWorkshopRegistry(string filePath)
    {
        _filePath = filePath;
    }

    internal static LauncherWorkshopRegistry Default() =>
        new(Path.Combine(LauncherPaths.DataDir, "workshop-installed.json"));

    private sealed class RegistryEnvelopeV2
    {
        [JsonPropertyName("schemaVersion")]
        public int SchemaVersion { get; set; } = CurrentSchemaVersion;

        [JsonPropertyName("records")]
        public List<WorkshopInstalledRecord> Records { get; set; } = [];
    }

    internal List<WorkshopInstalledRecord> Load()
    {
        lock (s_gate)
        {
            return LoadCore();
        }
    }

    private List<WorkshopInstalledRecord> LoadCore()
    {
        if (!File.Exists(_filePath))
            return [];
        try
        {
            string raw = File.ReadAllText(_filePath);
            if (string.IsNullOrWhiteSpace(raw))
                return [];

            List<WorkshopInstalledRecord>? list = null;
            using (var doc = JsonDocument.Parse(raw))
            {
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    list = JsonSerializer.Deserialize<List<WorkshopInstalledRecord>>(raw, s_jsonOptions);
                }
                else if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    var envelope = JsonSerializer.Deserialize<RegistryEnvelopeV2>(raw, s_jsonOptions);
                    list = envelope?.Records;
                }
            }

            if (list is null)
                return [];

            var normalized = new List<WorkshopInstalledRecord>(list.Count);
            foreach (var r in list)
            {
                if (r is null || string.IsNullOrWhiteSpace(r.Id))
                    continue;
                NormalizeRecord(r);
                normalized.Add(r);
            }
            return normalized;
        }
        catch
        {
            return [];
        }
    }

    private static void NormalizeRecord(WorkshopInstalledRecord r)
    {
        r.Kind = string.IsNullOrWhiteSpace(r.Kind) ? "plugin" : r.Kind.Trim().ToLowerInvariant();
        r.SourceType = string.Equals(r.SourceType, "local", StringComparison.OrdinalIgnoreCase) ? "local" : "workshop";
        r.InstallLayout = LauncherWorkshopCatalogParser.NormalizeInstallLayout(r.InstallLayout);
        r.Files ??= [];
        r.DisabledFiles ??= [];
        r.ProxyFiles ??= [];
        var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (r.FileHashes is not null)
        {
            foreach (var pair in r.FileHashes)
            {
                if (!string.IsNullOrWhiteSpace(pair.Key) && !string.IsNullOrWhiteSpace(pair.Value))
                    hashes[pair.Key.Replace('\\', '/')] = pair.Value.Trim().ToLowerInvariant();
            }
        }
        r.FileHashes = hashes;
        r.ConfigPath = LauncherWorkshopCatalogParser.NormalizeSafeConfigPathToken(r.ConfigPath);
    }

    internal void Save(IReadOnlyList<WorkshopInstalledRecord> records)
    {
        lock (s_gate)
        {
            SaveCore(records);
        }
    }

    private void SaveCore(IReadOnlyList<WorkshopInstalledRecord> records)
    {
        string? dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        var envelope = new RegistryEnvelopeV2
        {
            SchemaVersion = CurrentSchemaVersion,
            Records = records.ToList(),
        };
        string json = JsonSerializer.Serialize(envelope, s_jsonOptions);
        LauncherPaths.WriteAllTextAtomic(_filePath, json);
    }

    internal WorkshopInstalledRecord? Find(string kind, string id) =>
        Load().FirstOrDefault(r =>
            string.Equals(r.Kind, kind, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase));

    internal List<WorkshopInstalledRecord> FindAll(string kind, string id) =>
        Load().Where(r =>
            string.Equals(r.Kind, kind, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase)).ToList();

    internal WorkshopInstalledRecord? FindForTarget(string kind, string id, string targetRepo, string? installedPath = null) =>
        Load().FirstOrDefault(r => MatchesModTarget(r, kind, id, targetRepo, installedPath));

    internal List<WorkshopInstalledRecord> FindByRepo(string targetRepo) =>
        Load().Where(r =>
            string.Equals(r.Kind, "mod", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(r.TargetRepo, targetRepo, StringComparison.OrdinalIgnoreCase)).ToList();

    internal void Upsert(WorkshopInstalledRecord record)
    {
        NormalizeRecord(record);
        lock (s_gate)
        {
            var list = LoadCore();
            int idx = FindMatchingIndex(list, record);
            if (idx >= 0)
                list[idx] = record;
            else
                list.Add(record);
            SaveCore(list);
        }
    }

    internal void ReplaceRecord(WorkshopInstalledRecord previous, WorkshopInstalledRecord replacement)
    {
        NormalizeRecord(replacement);
        lock (s_gate)
        {
            var list = LoadCore();
            int oldIdx = FindExactIndex(list, previous);
            if (oldIdx >= 0)
                list.RemoveAt(oldIdx);
            int dupIdx = FindMatchingIndex(list, replacement);
            if (dupIdx >= 0)
                list[dupIdx] = replacement;
            else
                list.Add(replacement);
            SaveCore(list);
        }
    }

    internal bool Remove(string kind, string id)
    {
        lock (s_gate)
        {
            var list = LoadCore();
            int removed = list.RemoveAll(r =>
                string.Equals(r.Kind, kind, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase));
            if (removed > 0)
                SaveCore(list);
            return removed > 0;
        }
    }

    internal bool RemoveForTarget(string kind, string id, string targetRepo, string? installedPath)
    {
        lock (s_gate)
        {
            var list = LoadCore();
            int removed = list.RemoveAll(r => MatchesModTarget(r, kind, id, targetRepo, installedPath));
            if (removed > 0)
                SaveCore(list);
            return removed > 0;
        }
    }

    internal bool RemoveRecord(WorkshopInstalledRecord target)
    {
        lock (s_gate)
        {
            var list = LoadCore();
            int idx = FindExactIndex(list, target);
            if (idx < 0)
                return false;
            list.RemoveAt(idx);
            SaveCore(list);
            return true;
        }
    }

    private static int FindMatchingIndex(List<WorkshopInstalledRecord> list, WorkshopInstalledRecord record)
    {
        if (!string.Equals(record.Kind, "mod", StringComparison.OrdinalIgnoreCase))
        {
            return list.FindIndex(r =>
                string.Equals(r.Kind, record.Kind, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(r.Id, record.Id, StringComparison.OrdinalIgnoreCase));
        }

        return list.FindIndex(r => MatchesModTarget(r, record.Kind, record.Id, record.TargetRepo, record.InstalledPath));
    }

    private static int FindExactIndex(List<WorkshopInstalledRecord> list, WorkshopInstalledRecord target) =>
        list.FindIndex(r =>
            string.Equals(r.Kind, target.Kind, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(r.Id, target.Id, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(r.TargetRepo, target.TargetRepo, StringComparison.OrdinalIgnoreCase) &&
            SameNormalizedPath(r.InstalledPath, target.InstalledPath));

    internal static bool MatchesModTarget(
        WorkshopInstalledRecord record,
        string kind,
        string id,
        string targetRepo,
        string? installedPath)
    {
        if (!string.Equals(record.Kind, kind, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(record.Id, id, StringComparison.OrdinalIgnoreCase))
            return false;

        if (!string.Equals(kind, "mod", StringComparison.OrdinalIgnoreCase))
            return true;

        if (!string.Equals(record.TargetRepo, targetRepo, StringComparison.OrdinalIgnoreCase))
            return false;

        if (string.IsNullOrWhiteSpace(installedPath))
            return true;

        return MatchesBuildPath(record.InstalledPath, installedPath);
    }

    internal static bool MatchesBuildPath(string? recordedPath, string? buildOrModsPath)
    {
        if (SameNormalizedPath(recordedPath, buildOrModsPath))
            return true;
        if (string.IsNullOrWhiteSpace(recordedPath) || string.IsNullOrWhiteSpace(buildOrModsPath))
            return false;

        // Treat legacy v1 "<buildDir>/mods" as belonging to the same build as "<buildDir>".
        string a = NormalizePath(recordedPath);
        string b = NormalizePath(buildOrModsPath);
        string aMods = NormalizePath(Path.Combine(a, "mods"));
        string bMods = NormalizePath(Path.Combine(b, "mods"));
        return string.Equals(a, bMods, StringComparison.OrdinalIgnoreCase)
            || string.Equals(aMods, b, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool SameNormalizedPath(string? left, string? right) =>
        string.Equals(NormalizePath(left), NormalizePath(right), StringComparison.OrdinalIgnoreCase);

    internal static string NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return string.Empty;
        try
        {
            return Path.GetFullPath(path.Trim()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
    }
}

/// <summary>
/// Safe download, SHA-256 verification, multi-repo deployment, process-lock detection,
/// proxy DLL conflict protection, per-repo enable/disable, repo-upgrade auto-migration,
/// local .zip/.dll import, and exact-ledger uninstall engine for Workshop extensions.
/// Themes delegate to <see cref="LauncherThemePackStore"/>.
/// </summary>
internal static partial class LauncherWorkshopStore
{
    internal const long MaxPackageBytes = 128L * 1024 * 1024;
    internal const string DisabledSuffix = ".disabled";

    private static readonly HashSet<string> s_nativeModsRepos = new(StringComparer.OrdinalIgnoreCase)
    {
        "gamingwithhomie/larp",
        "Decbuan/Larp-D",
        "iceboerg00/larp-amd",
        "DelusionalWizard/DelusionFix",
        "kodachromez/nerr-kodachrome",
        "skuza-oss/vodka",
        "Androtim/MiniXS",
    };

    private static readonly HashSet<string> s_proxyRequiredRepos = new(StringComparer.OrdinalIgnoreCase)
    {
        "recklessfish/CNF-Larp",
    };

    // 端口主进程名只有一份：LauncherPortRegistry。
    private static readonly HashSet<string> s_knownPortProcessNames =
        new(LauncherPortRegistry.KnownProcessNames, StringComparer.OrdinalIgnoreCase);

    internal static IReadOnlyList<ModTargetBuild> LoadDeployedBuilds()
    {
        var result = new List<ModTargetBuild>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var build in LauncherInstalledBuilds.Load()
            .OrderByDescending(b => b.InstalledAt, StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(build.Repo) || string.IsNullOrWhiteSpace(build.Directory))
                continue;
            if (!Directory.Exists(build.Directory))
                continue;
            if (!string.IsNullOrWhiteSpace(build.FileName))
            {
                string exePath = Path.Combine(build.Directory, build.FileName);
                if (!File.Exists(exePath))
                    continue;
            }
            string key = $"{build.Repo}|{LauncherWorkshopRegistry.NormalizePath(build.Directory)}";
            if (!seen.Add(key))
                continue;
            result.Add(new ModTargetBuild(build.Repo, build.Version, build.BuildId, build.Directory, build.FileName));
        }
        return result;
    }

    internal static string ResolveAppDataModsDir(string? repo, string fallbackId) =>
        Path.Combine(LauncherPaths.DataDir, "mods", LauncherPaths.SafeSegment(string.IsNullOrWhiteSpace(repo) ? fallbackId : repo));

    /// <summary>
    /// Layout-aware match between a tracked Mod ledger record and a deployed repository build.
    /// For <c>appdata-mods</c> (stored under <c>&lt;DataDir&gt;/mods/&lt;safeRepoSegment&gt;</c>), matches by
    /// repo + expected appdata-mods path; for build-local layouts, matches by repo + build directory (incl. v1 <c>mods/</c>).
    /// </summary>
    internal static bool MatchesTargetBuild(WorkshopInstalledRecord record, ModTargetBuild build)
    {
        if (!string.Equals(record.Kind, "mod", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(record.TargetRepo, build.Repo, StringComparison.OrdinalIgnoreCase))
            return false;

        if (string.Equals(record.InstallLayout, LauncherWorkshopCatalogParser.LayoutAppDataMods, StringComparison.OrdinalIgnoreCase))
        {
            string expectedAppData = ResolveAppDataModsDir(build.Repo, record.Id);
            return LauncherWorkshopRegistry.SameNormalizedPath(record.InstalledPath, expectedAppData);
        }

        return LauncherWorkshopRegistry.MatchesBuildPath(record.InstalledPath, build.Directory);
    }

    internal static WorkshopModInstallSummary InspectModInstalls(
        WorkshopItem item,
        IReadOnlyList<WorkshopInstalledRecord> records)
    {
        var active = new List<WorkshopInstalledRecord>();
        int outdated = 0;
        int enabled = 0;
        foreach (var r in records)
        {
            if (!string.Equals(r.Kind, "mod", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(r.Id, item.Id, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!IsRecordPresentOnDisk(r))
                continue;
            active.Add(r);
            if (r.Enabled)
                enabled++;
            if (!string.IsNullOrWhiteSpace(item.Version) &&
                !string.Equals(r.Version, item.Version, StringComparison.OrdinalIgnoreCase))
                outdated++;
        }

        return new WorkshopModInstallSummary(
            ActiveRecords: active,
            InstalledRepoCount: active.Count,
            OutdatedRepoCount: outdated,
            EnabledRepoCount: enabled,
            HasUpdate: outdated > 0);
    }

    internal static bool IsRecordPresentOnDisk(WorkshopInstalledRecord record)
    {
        if (string.IsNullOrWhiteSpace(record.InstalledPath) || !Directory.Exists(record.InstalledPath))
            return false;

        if (record.Files.Count == 0 && record.DisabledFiles.Count == 0)
            return true;

        string root = Path.GetFullPath(record.InstalledPath);
        foreach (string rel in record.Files)
        {
            if (TryResolveExistingRelative(root, rel, out _))
                return true;
            if (TryResolveExistingRelative(root, rel + DisabledSuffix, out _))
                return true;
        }
        foreach (string rel in record.DisabledFiles)
        {
            if (TryResolveExistingRelative(root, rel, out _))
                return true;
        }
        return false;
    }

    internal static WorkshopInstallState ComputeState(
        WorkshopItem item,
        IReadOnlyList<WorkshopInstalledRecord> records,
        IReadOnlySet<string> builtInPluginIds,
        IReadOnlyDictionary<string, RecordedInstall>? themeRecords,
        IReadOnlySet<string>? installedThemeIds)
    {
        if (string.Equals(item.PackageMode, "builtin", StringComparison.OrdinalIgnoreCase) ||
            (string.Equals(item.Kind, "plugin", StringComparison.OrdinalIgnoreCase) && builtInPluginIds.Contains(item.Id)))
            return WorkshopInstallState.BuiltIn;

        if (string.Equals(item.Kind, "theme", StringComparison.OrdinalIgnoreCase))
        {
            if (installedThemeIds is not null && installedThemeIds.Contains(item.Id))
            {
                if (themeRecords is not null &&
                    themeRecords.TryGetValue(item.Id, out var themeRec) &&
                    !string.IsNullOrWhiteSpace(item.Version) &&
                    !string.Equals(themeRec.Version, item.Version, StringComparison.OrdinalIgnoreCase))
                    return WorkshopInstallState.UpdateAvailable;
                return WorkshopInstallState.Installed;
            }
            return WorkshopInstallState.NotInstalled;
        }

        if (string.Equals(item.Kind, "mod", StringComparison.OrdinalIgnoreCase))
        {
            var summary = InspectModInstalls(item, records);
            if (summary.InstalledRepoCount > 0)
                return summary.HasUpdate ? WorkshopInstallState.UpdateAvailable : WorkshopInstallState.Installed;
            return string.IsNullOrWhiteSpace(item.PackageUrl)
                ? WorkshopInstallState.RepoExtraOnly
                : WorkshopInstallState.NotInstalled;
        }

        var existing = records.FirstOrDefault(r =>
            string.Equals(r.Kind, item.Kind, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(r.Id, item.Id, StringComparison.OrdinalIgnoreCase));
        if (existing is not null && Directory.Exists(existing.InstalledPath))
        {
            if (!string.IsNullOrWhiteSpace(item.Version) &&
                !string.Equals(existing.Version, item.Version, StringComparison.OrdinalIgnoreCase))
                return WorkshopInstallState.UpdateAvailable;
            return WorkshopInstallState.Installed;
        }

        if (string.IsNullOrWhiteSpace(item.PackageUrl))
            return WorkshopInstallState.RepoExtraOnly;

        return WorkshopInstallState.NotInstalled;
    }

    /// <summary>
    /// Resolves the concrete deployment mode for a target repository build:
    /// native <c>mods/</c>, <c>DLL_Loader/dlls/</c> (for CNF-Larp when DLL_Loader is present),
    /// <c>proxy-root</c> (standalone <c>winmm.dll</c> beside the port EXE), or <c>appdata-mods</c>.
    /// </summary>
    internal static ResolvedModDeployMode ResolveDeployMode(string? installLayout, string? targetRepo, string? buildDir)
    {
        string layout = LauncherWorkshopCatalogParser.NormalizeInstallLayout(installLayout);
        if (string.Equals(layout, LauncherWorkshopCatalogParser.LayoutAppDataMods, StringComparison.OrdinalIgnoreCase))
            return ResolvedModDeployMode.AppDataMods;
        if (string.Equals(layout, LauncherWorkshopCatalogParser.LayoutProxyRoot, StringComparison.OrdinalIgnoreCase))
            return ResolvedModDeployMode.ProxyRoot;
        if (!string.Equals(layout, LauncherWorkshopCatalogParser.LayoutAutoLarp, StringComparison.OrdinalIgnoreCase))
            return ResolvedModDeployMode.NativeModsDir;

        bool hasDllLoader = !string.IsNullOrWhiteSpace(buildDir) && Directory.Exists(Path.Combine(buildDir, "DLL_Loader"));
        if (!string.IsNullOrWhiteSpace(targetRepo))
        {
            string trimmed = targetRepo.Trim();
            if (s_nativeModsRepos.Contains(trimmed))
                return ResolvedModDeployMode.NativeModsDir;
            if (s_proxyRequiredRepos.Contains(trimmed))
                return hasDllLoader ? ResolvedModDeployMode.DllLoaderDir : ResolvedModDeployMode.ProxyRoot;
        }

        return hasDllLoader ? ResolvedModDeployMode.DllLoaderDir : ResolvedModDeployMode.NativeModsDir;
    }

    internal static bool ShouldUseProxyLayout(string? installLayout, string? targetRepo, string? buildDir) =>
        ResolveDeployMode(installLayout, targetRepo, buildDir) == ResolvedModDeployMode.ProxyRoot;

    /// <summary>
    /// Detects whether any game/port executable is currently running inside <paramref name="repoDir"/>
    /// (or matches <c>game_scarlett_master.exe</c> / a locked executable belonging to that directory).
    /// Returns the running process filename (e.g. <c>larp.exe</c>), or <c>null</c> if clear.
    /// </summary>
    internal static string? FindRunningProcessLockingRepo(string? repoDir, string? expectedExeName = null)
    {
        if (string.IsNullOrWhiteSpace(repoDir))
            return null;

        string normalizedDir = LauncherWorkshopRegistry.NormalizePath(repoDir);
        var repoExeNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(expectedExeName))
        {
            string stem = Path.GetFileNameWithoutExtension(expectedExeName.Trim());
            if (stem.Length > 0)
                repoExeNames.Add(stem);
        }

        if (Directory.Exists(normalizedDir))
        {
            try
            {
                foreach (string exe in Directory.EnumerateFiles(normalizedDir, "*.exe", SearchOption.TopDirectoryOnly))
                {
                    string stem = Path.GetFileNameWithoutExtension(exe);
                    if (stem.Length > 0)
                        repoExeNames.Add(stem);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // Best-effort directory scan.
            }
        }

        Process[] processes;
        try
        {
            processes = Process.GetProcesses();
        }
        catch
        {
            return null;
        }

        int currentPid = Environment.ProcessId;
        try
        {
            foreach (Process proc in processes)
            {
                if (proc.Id == currentPid)
                    continue;

                string procName;
                try
                {
                    procName = proc.ProcessName;
                }
                catch
                {
                    continue;
                }

                if (string.Equals(procName, "game_scarlett_master", StringComparison.OrdinalIgnoreCase))
                    return "game_scarlett_master.exe";

                string? modulePath = null;
                bool moduleReadable = false;
                try
                {
                    modulePath = proc.MainModule?.FileName;
                    moduleReadable = !string.IsNullOrWhiteSpace(modulePath);
                }
                catch
                {
                    moduleReadable = false;
                }

                if (moduleReadable && !string.IsNullOrWhiteSpace(modulePath))
                {
                    if (LauncherPaths.IsInside(normalizedDir, modulePath))
                        return Path.GetFileName(modulePath);
                    continue;
                }

                // MainModule could not be read (e.g. elevated process): match conservatively against exes in repoDir.
                if (repoExeNames.Contains(procName) && s_knownPortProcessNames.Contains(procName))
                    return procName + ".exe";
            }
        }
        finally
        {
            foreach (Process proc in processes)
            {
                try { proc.Dispose(); } catch { }
            }
        }

        return null;
    }

    /// <summary>
    /// Inspects an existing proxy DLL on disk (e.g. <c>winmm.dll</c>) to determine whether it belongs to
    /// our tracked Mod (matching <paramref name="expectedMarker"/>, <paramref name="trackedSha256"/>, or
    /// <paramref name="incomingSha256"/>). Returns <c>true</c> only when it is safe to overwrite/toggle/remove.
    /// </summary>
    internal static bool IsOwnedProxyFile(
        string filePath,
        string? expectedMarker,
        string? trackedSha256,
        string? incomingSha256 = null)
    {
        if (!File.Exists(filePath))
            return true;

        try
        {
            string actualSha = ComputeFileSha256(filePath);
            if (!string.IsNullOrWhiteSpace(trackedSha256) &&
                string.Equals(actualSha, trackedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
                return true;

            if (!string.IsNullOrWhiteSpace(incomingSha256) &&
                string.Equals(actualSha, incomingSha256.Trim(), StringComparison.OrdinalIgnoreCase))
                return true;

            if (!string.IsNullOrWhiteSpace(expectedMarker) &&
                FileContainsMarker(filePath, expectedMarker.Trim()))
                return true;

            return false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static bool FileContainsMarker(string filePath, string marker)
    {
        if (string.IsNullOrWhiteSpace(marker) || !File.Exists(filePath))
            return false;

        var info = new FileInfo(filePath);
        if (info.Length <= 0 || info.Length > MaxPackageBytes)
            return false;

        byte[] utf8Needle = Encoding.UTF8.GetBytes(marker.ToLowerInvariant());
        byte[] utf16Needle = Encoding.Unicode.GetBytes(marker.ToLowerInvariant());
        if (utf8Needle.Length == 0)
            return false;

        byte[] data = File.ReadAllBytes(filePath);
        return ContainsAsciiCaseInsensitive(data, utf8Needle) || ContainsUtf16LeCaseInsensitive(data, utf16Needle);
    }

    private static bool ContainsAsciiCaseInsensitive(ReadOnlySpan<byte> haystack, ReadOnlySpan<byte> lowerNeedle)
    {
        if (lowerNeedle.Length == 0 || haystack.Length < lowerNeedle.Length)
            return false;

        int limit = haystack.Length - lowerNeedle.Length;
        byte first = lowerNeedle[0];
        for (int i = 0; i <= limit; i++)
        {
            byte b = ToAsciiLower(haystack[i]);
            if (b != first)
                continue;
            bool match = true;
            for (int j = 1; j < lowerNeedle.Length; j++)
            {
                if (ToAsciiLower(haystack[i + j]) != lowerNeedle[j])
                {
                    match = false;
                    break;
                }
            }
            if (match)
                return true;
        }
        return false;
    }

    private static bool ContainsUtf16LeCaseInsensitive(ReadOnlySpan<byte> haystack, ReadOnlySpan<byte> lowerNeedle)
    {
        if (lowerNeedle.Length < 2 || haystack.Length < lowerNeedle.Length)
            return false;

        int limit = haystack.Length - lowerNeedle.Length;
        for (int i = 0; i <= limit; i++)
        {
            bool match = true;
            for (int j = 0; j < lowerNeedle.Length; j += 2)
            {
                byte lo = haystack[i + j];
                byte hi = haystack[i + j + 1];
                if (hi != lowerNeedle[j + 1])
                {
                    match = false;
                    break;
                }
                if (hi == 0 && ToAsciiLower(lo) != lowerNeedle[j])
                {
                    match = false;
                    break;
                }
                if (hi != 0 && lo != lowerNeedle[j])
                {
                    match = false;
                    break;
                }
            }
            if (match)
                return true;
        }
        return false;
    }

    private static byte ToAsciiLower(byte b) => (b >= (byte)'A' && b <= (byte)'Z') ? (byte)(b + 32) : b;

    /// <summary>
    /// Downloads and verifies a Mod package ONCE, deploys to all selected target repos,
    /// and cleanly uninstalls any unselected existing repos — preserving proxy protection
    /// and process-lock checks on every target.
    /// </summary>
    internal static async Task<ModBatchOperationResult> SyncModAcrossReposAsync(
        WorkshopItem item,
        IReadOnlyList<ModTargetBuild> installTargets,
        IReadOnlyList<WorkshopInstalledRecord> removeRecords,
        IProgress<double>? progress,
        CancellationToken cancellation,
        LauncherWorkshopRegistry? registry = null,
        HttpClient? httpClientOverride = null,
        Func<string, string?>? runningProcessChecker = null,
        string language = "zh-CN")
    {
        var reg = registry ?? LauncherWorkshopRegistry.Default();
        bool wasPreviouslyInstalled = reg.FindAll("mod", item.Id).Any(IsRecordPresentOnDisk);
        var details = new List<ModRepoOperationDetail>();
        int installedCount = 0;
        int uninstalledCount = 0;
        int failedCount = 0;

        string? downloadedFile = null;
        string actualHash = string.Empty;
        string fileName = LauncherPaths.SafeSegment(item.Id) + ".zip";

        try
        {
            if (installTargets.Count > 0)
            {
                if (!LauncherWorkshopCatalogParser.IsAllowedPackageUrl(item.PackageUrl, out var uri))
                {
                    string msg = Loc(language,
                        "该 Mod 没有可信下载地址。",
                        "該 Mod 沒有可信下載位址。",
                        "This mod has no trusted download URL.",
                        "この Mod には信頼できるダウンロード URL がありません。");
                    return new ModBatchOperationResult(false, msg, 0, 0, installTargets.Count, []);
                }

                // Pre-check process locks across install targets before downloading if ALL are locked.
                var unlockedTargets = new List<ModTargetBuild>(installTargets.Count);
                foreach (var target in installTargets)
                {
                    string? running = CheckRunningProcess(target.Directory, target.FileName, runningProcessChecker);
                    if (!string.IsNullOrEmpty(running))
                    {
                        failedCount++;
                        string msg = FormatProcessLocked(language, target.Repo, running);
                        details.Add(new ModRepoOperationDetail(target.Repo, target.Directory, false, "install", msg, ProcessLocked: true));
                    }
                    else
                    {
                        unlockedTargets.Add(target);
                    }
                }

                if (unlockedTargets.Count > 0)
                {
                    string stagingDir = LauncherPaths.EnsureDir(Path.Combine(LauncherPaths.CacheDir, "workshop-staging"));
                    string rawFileName = Path.GetFileName(uri!.AbsolutePath);
                    if (!string.IsNullOrWhiteSpace(rawFileName) && rawFileName.IndexOfAny(Path.GetInvalidFileNameChars()) < 0)
                        fileName = rawFileName;

                    downloadedFile = Path.Combine(stagingDir, $"{Guid.NewGuid():N}-{fileName}");
                    var (dlOk, dlErr, sha) = await DownloadAndVerifyAsync(
                        uri!, downloadedFile, item.PackageSha256, progress, cancellation, httpClientOverride, language).ConfigureAwait(false);
                    if (!dlOk)
                    {
                        foreach (var t in unlockedTargets)
                        {
                            failedCount++;
                            details.Add(new ModRepoOperationDetail(t.Repo, t.Directory, false, "install", dlErr));
                        }
                        return new ModBatchOperationResult(false, dlErr, 0, 0, failedCount, details);
                    }
                    actualHash = sha;

                    string displayName = item.LocalizedTitle(language);
                    foreach (var target in unlockedTargets)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        var res = DeployModPackageToTarget(
                            packagePath: downloadedFile,
                            packageFileName: fileName,
                            packageSha256: actualHash,
                            id: item.Id,
                            displayName: displayName,
                            version: item.Version,
                            sourceType: "workshop",
                            installLayout: item.InstallLayout,
                            proxyFiles: item.EffectiveProxyFiles,
                            proxyMarker: item.ProxyMarker,
                            configPath: item.ConfigPath,
                            target: target,
                            registry: reg,
                            runningProcessChecker: runningProcessChecker,
                            language: language);
                        if (res.Ok)
                            installedCount++;
                        else
                            failedCount++;
                        details.Add(new ModRepoOperationDetail(
                            target.Repo, target.Directory, res.Ok, "install", res.Message,
                            ProxyConflict: res.ProxyConflict, ProcessLocked: res.ProcessLocked));
                    }
                }
            }

            foreach (var rec in removeRecords)
            {
                cancellation.ThrowIfCancellationRequested();
                var res = UninstallModRecord(rec, reg, runningProcessChecker, language);
                if (res.Ok)
                    uninstalledCount++;
                else
                    failedCount++;
                details.Add(new ModRepoOperationDetail(
                    rec.TargetRepo, rec.InstalledPath, res.Ok, "uninstall", res.Message,
                    ProxyConflict: res.ProxyConflict, ProcessLocked: res.ProcessLocked));
            }

            progress?.Report(1.0);
            bool overallOk = failedCount == 0 && (installedCount > 0 || uninstalledCount > 0 || details.Count == 0);
            string summary = BuildBatchSummary(language, item.LocalizedTitle(language), installedCount, uninstalledCount, failedCount, details);
            bool showBackupNotice = item.BackupNotice && !wasPreviouslyInstalled && installedCount > 0;
            return new ModBatchOperationResult(overallOk, summary, installedCount, uninstalledCount, failedCount, details, showBackupNotice);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            LauncherLog.Write("workshop", $"SyncModAcrossReposAsync failed for {item.Id}: {error.Message}");
            string msg = Loc(language,
                $"操作失败：{error.Message}",
                $"操作失敗：{error.Message}",
                $"Operation failed: {error.Message}",
                $"操作に失敗しました：{error.Message}");
            return new ModBatchOperationResult(false, msg, installedCount, uninstalledCount, failedCount + 1, details);
        }
        finally
        {
            if (!string.IsNullOrEmpty(downloadedFile))
            {
                try { if (File.Exists(downloadedFile)) File.Delete(downloadedFile); } catch { }
            }
        }
    }

    /// <summary>
    /// Imports a local <c>.zip</c> or <c>.dll</c> Mod file into one or more deployed repositories,
    /// recording each installation in v2 <c>workshop-installed.json</c> with <c>sourceType = "local"</c>
    /// so it supports per-repo enable/disable, clean uninstall, and repo-upgrade auto-migration.
    /// </summary>
    internal static ModBatchOperationResult ImportLocalModToRepos(
        string sourceFilePath,
        IReadOnlyList<ModTargetBuild> targetBuilds,
        string? displayNameOverride = null,
        LauncherWorkshopRegistry? registry = null,
        Func<string, string?>? runningProcessChecker = null,
        string language = "zh-CN")
    {
        if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
        {
            string msg = Loc(language,
                "找不到要导入的本地 Mod 文件。",
                "找不到要匯入的本機 Mod 檔案。",
                "Local mod file not found.",
                "インポートするローカル Mod ファイルが見つかりません。");
            return new ModBatchOperationResult(false, msg, 0, 0, 1, []);
        }

        string ext = Path.GetExtension(sourceFilePath);
        if (!string.Equals(ext, ".zip", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(ext, ".dll", StringComparison.OrdinalIgnoreCase))
        {
            string msg = Loc(language,
                "仅支持导入 .zip 压缩包或 .dll 文件。",
                "僅支援匯入 .zip 壓縮檔或 .dll 檔案。",
                "Only .zip archives or .dll files can be imported.",
                ".zip アーカイブまたは .dll ファイルのみインポートできます。");
            return new ModBatchOperationResult(false, msg, 0, 0, 1, []);
        }

        var fileInfo = new FileInfo(sourceFilePath);
        if (fileInfo.Length <= 0 || fileInfo.Length > MaxPackageBytes)
        {
            string msg = Loc(language,
                "本地 Mod 文件为空或超过 128 MB 安全上限。",
                "本機 Mod 檔案為空或超過 128 MB 安全上限。",
                "Local mod file is empty or exceeds the 128 MB safety limit.",
                "ローカル Mod ファイルが空か、128 MB の安全上限を超えています。");
            return new ModBatchOperationResult(false, msg, 0, 0, 1, []);
        }

        if (targetBuilds.Count == 0)
        {
            string msg = Loc(language,
                "请至少选择一个已部署仓库。",
                "請至少選擇一個已部署倉庫。",
                "Select at least one deployed repository.",
                "デプロイ済みリポジトリを少なくとも 1 つ選択してください。");
            return new ModBatchOperationResult(false, msg, 0, 0, 1, []);
        }

        string sha = ComputeFileSha256(sourceFilePath);
        string stem = Path.GetFileNameWithoutExtension(sourceFilePath);
        string slug = LauncherPaths.Slugify(stem);
        string id = $"local.{slug}-{sha[..8]}";
        string displayName = string.IsNullOrWhiteSpace(displayNameOverride) ? stem : displayNameOverride.Trim();
        string fileName = Path.GetFileName(sourceFilePath);

        // Detect if local zip carries proxy/ entries (auto-larp) or standard mods-dir.
        string layout = LauncherWorkshopCatalogParser.LayoutModsDir;
        List<string> detectedProxyFiles = [];
        if (string.Equals(ext, ".zip", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                using var archive = ZipFile.OpenRead(sourceFilePath);
                foreach (var entry in archive.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name))
                        continue;
                    string norm = entry.FullName.Replace('\\', '/').TrimStart('/');
                    if (norm.StartsWith("proxy/", StringComparison.OrdinalIgnoreCase))
                    {
                        layout = LauncherWorkshopCatalogParser.LayoutAutoLarp;
                        string proxyName = Path.GetFileName(norm);
                        if (!string.IsNullOrWhiteSpace(proxyName) &&
                            !detectedProxyFiles.Contains(proxyName, StringComparer.OrdinalIgnoreCase))
                            detectedProxyFiles.Add(proxyName);
                    }
                }
            }
            catch (InvalidDataException)
            {
                string msg = Loc(language,
                    "压缩包已损坏或不是有效的 ZIP 文件。",
                    "壓縮檔已損壞或不是有效的 ZIP 檔案。",
                    "The archive is corrupted or not a valid ZIP file.",
                    "アーカイブが破損しているか、有効な ZIP ファイルではありません。");
                return new ModBatchOperationResult(false, msg, 0, 0, 1, []);
            }
        }

        var reg = registry ?? LauncherWorkshopRegistry.Default();
        var details = new List<ModRepoOperationDetail>(targetBuilds.Count);
        int installedCount = 0;
        int failedCount = 0;

        foreach (var target in targetBuilds)
        {
            var res = DeployModPackageToTarget(
                packagePath: sourceFilePath,
                packageFileName: fileName,
                packageSha256: sha,
                id: id,
                displayName: displayName,
                version: "local",
                sourceType: "local",
                installLayout: layout,
                proxyFiles: detectedProxyFiles,
                proxyMarker: string.Empty,
                configPath: string.Empty,
                target: target,
                registry: reg,
                runningProcessChecker: runningProcessChecker,
                language: language);
            if (res.Ok)
                installedCount++;
            else
                failedCount++;
            details.Add(new ModRepoOperationDetail(
                target.Repo, target.Directory, res.Ok, "import", res.Message,
                ProxyConflict: res.ProxyConflict, ProcessLocked: res.ProcessLocked));
        }

        string summary = BuildBatchSummary(language, displayName, installedCount, 0, failedCount, details);
        return new ModBatchOperationResult(failedCount == 0 && installedCount > 0, summary, installedCount, 0, failedCount, details);
    }

    internal static async Task<WorkshopOperationResult> InstallOrUpdateExtensionAsync(
        WorkshopItem item,
        string? requestedRepo,
        IProgress<double>? progress,
        CancellationToken cancellation,
        LauncherWorkshopRegistry? registry = null,
        string? userPluginsRootOverride = null,
        Func<string?, string>? modDestinationResolver = null,
        HttpClient? httpClientOverride = null,
        Func<string, string?>? runningProcessChecker = null,
        string language = "zh-CN")
    {
        if (!LauncherWorkshopCatalogParser.IsAllowedPackageUrl(item.PackageUrl, out var uri))
            return new WorkshopOperationResult(false, Loc(language,
                "该扩展没有可信下载地址。",
                "該擴充功能沒有可信下載位址。",
                "This extension has no trusted download URL.",
                "この拡張機能には信頼できるダウンロード URL がありません。"));

        var reg = registry ?? LauncherWorkshopRegistry.Default();
        string stagingDir = LauncherPaths.EnsureDir(Path.Combine(LauncherPaths.CacheDir, "workshop-staging"));
        string fileName = Path.GetFileName(uri!.AbsolutePath);
        if (string.IsNullOrWhiteSpace(fileName) || fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            fileName = LauncherPaths.SafeSegment(item.Id) + ".zip";
        string tempFile = Path.Combine(stagingDir, $"{Guid.NewGuid():N}-{fileName}");

        try
        {
            var (dlOk, dlErr, actualHash) = await DownloadAndVerifyAsync(
                uri!, tempFile, item.PackageSha256, progress, cancellation, httpClientOverride, language).ConfigureAwait(false);
            if (!dlOk)
                return new WorkshopOperationResult(false, dlErr);

            string title = item.LocalizedTitle(language);
            if (string.Equals(item.Kind, "plugin", StringComparison.OrdinalIgnoreCase))
            {
                string pluginsRoot = LauncherPaths.EnsureDir(userPluginsRootOverride ?? LauncherPluginHost.UserPluginRoot());
                string targetDir = Path.Combine(pluginsRoot, LauncherPaths.SafeSegment(item.Id));
                if (!LauncherPaths.TryResolveInside(pluginsRoot, targetDir, out string resolvedTarget))
                    return new WorkshopOperationResult(false, "插件目标路径校验失败。");

                string extractTemp = Path.Combine(stagingDir, $"extract-{Guid.NewGuid():N}");
                Directory.CreateDirectory(extractTemp);
                List<string> trackedFiles;
                try
                {
                    trackedFiles = ExtractZipSafely(tempFile, extractTemp);
                    LauncherPaths.ReplaceDirectory(extractTemp, resolvedTarget);
                }
                finally
                {
                    LauncherPaths.DeleteTree(extractTemp);
                }

                var record = new WorkshopInstalledRecord
                {
                    Id = item.Id,
                    Kind = "plugin",
                    SourceType = "workshop",
                    DisplayName = title,
                    Version = item.Version,
                    Sha256 = actualHash,
                    TargetRepo = string.Empty,
                    InstalledPath = resolvedTarget,
                    Files = trackedFiles,
                    Enabled = true,
                    InstalledAt = DateTimeOffset.UtcNow.ToString("O"),
                };
                reg.Upsert(record);
                progress?.Report(1.0);
                LauncherLog.Write("workshop", $"Installed plugin {item.Id} ({item.Version}) -> {resolvedTarget}");
                return new WorkshopOperationResult(true, Loc(language,
                    $"插件「{title}」已安装到用户插件目录。",
                    $"外掛「{title}」已安裝至使用者外掛目錄。",
                    $"Plugin \"{title}\" installed to user plugins folder.",
                    $"プラグイン「{title}」をユーザープラグインフォルダにインストールしました。"), resolvedTarget, record);
            }

            // Single-target mod install compatibility path
            string targetRepo = requestedRepo ?? item.TargetRepos.FirstOrDefault() ?? string.Empty;
            ModTargetBuild? targetBuild = null;
            if (modDestinationResolver is not null)
            {
                string dest = modDestinationResolver(targetRepo);
                targetBuild = new ModTargetBuild(targetRepo, string.Empty, string.Empty, dest);
            }
            else if (!string.IsNullOrWhiteSpace(targetRepo))
            {
                targetBuild = LoadDeployedBuilds()
                    .FirstOrDefault(b => string.Equals(b.Repo, targetRepo, StringComparison.OrdinalIgnoreCase));
            }

            if (targetBuild is null)
            {
                string fallbackDest = ResolveModDestination(targetRepo, item.Id);
                targetBuild = new ModTargetBuild(targetRepo, string.Empty, string.Empty, fallbackDest);
            }

            var res = DeployModPackageToTarget(
                packagePath: tempFile,
                packageFileName: fileName,
                packageSha256: actualHash,
                id: item.Id,
                displayName: title,
                version: item.Version,
                sourceType: "workshop",
                installLayout: item.InstallLayout,
                proxyFiles: item.EffectiveProxyFiles,
                proxyMarker: item.ProxyMarker,
                configPath: item.ConfigPath,
                target: targetBuild,
                registry: reg,
                runningProcessChecker: runningProcessChecker,
                language: language);
            if (res.Ok)
                progress?.Report(1.0);
            return res;
        }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            LauncherLog.Write("workshop", $"Install failed for {item.Id}: {error.Message}");
            return new WorkshopOperationResult(false, $"安装失败：{error.Message}");
        }
        finally
        {
            try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
        }
    }

    internal static WorkshopOperationResult SetModEnabled(
        WorkshopInstalledRecord record,
        bool enable,
        LauncherWorkshopRegistry? registry = null,
        Func<string, string?>? runningProcessChecker = null,
        string language = "zh-CN")
    {
        var reg = registry ?? LauncherWorkshopRegistry.Default();
        if (!string.Equals(record.Kind, "mod", StringComparison.OrdinalIgnoreCase))
            return new WorkshopOperationResult(false, "仅 Mod 支持分仓库启用/禁用切换。");

        string? running = CheckRunningProcess(record.InstalledPath, null, runningProcessChecker);
        if (!string.IsNullOrEmpty(running))
        {
            return new WorkshopOperationResult(
                false,
                FormatProcessLocked(language, record.TargetRepo, running),
                record.InstalledPath,
                record,
                ProcessLocked: true);
        }

        if (string.IsNullOrWhiteSpace(record.InstalledPath) || !Directory.Exists(record.InstalledPath))
            return new WorkshopOperationResult(false, Loc(language,
                "Mod 安装目录不存在，无法切换状态。",
                "Mod 安裝目錄不存在，無法切換狀態。",
                "Mod install directory does not exist.",
                "Mod のインストール先フォルダが存在しません。"));

        string rootFull = Path.GetFullPath(record.InstalledPath);
        var moved = new List<(string From, string To)>();

        try
        {
            if (!enable)
            {
                var disabledList = new List<string>();
                foreach (string rel in record.Files)
                {
                    if (!IsToggleableDll(rel))
                        continue;
                    if (!LauncherPaths.TryResolveInside(rootFull, rel.Replace('/', Path.DirectorySeparatorChar), out string src) ||
                        LauncherPaths.HasReparsePoint(rootFull, src))
                        continue;

                    string disabledRel = rel + DisabledSuffix;
                    if (!LauncherPaths.TryResolveInside(rootFull, disabledRel.Replace('/', Path.DirectorySeparatorChar), out string dst) ||
                        LauncherPaths.HasReparsePoint(rootFull, Path.GetDirectoryName(dst) ?? rootFull))
                        continue;

                    if (File.Exists(src))
                    {
                        if (IsProxyRelativePath(rel, record.ProxyFiles))
                        {
                            record.FileHashes.TryGetValue(rel, out string? trackedSha);
                            if (!IsOwnedProxyFile(src, record.ProxyMarker, trackedSha))
                            {
                                RollbackMoves(moved);
                                string conflict = FormatProxyConflict(language, Path.GetFileName(rel), record.TargetRepo);
                                return new WorkshopOperationResult(false, conflict, record.InstalledPath, record, ProxyConflict: true);
                            }
                        }

                        File.Move(src, dst, overwrite: true);
                        moved.Add((src, dst));
                        disabledList.Add(disabledRel);
                    }
                    else if (File.Exists(dst))
                    {
                        disabledList.Add(disabledRel);
                    }
                }

                record.Enabled = false;
                record.DisabledFiles = disabledList;
                reg.Upsert(record);
                LauncherLog.Write("workshop", $"Disabled mod {record.Id} in {record.TargetRepo} ({disabledList.Count} dlls)");
                return new WorkshopOperationResult(true, Loc(language,
                    $"已禁用「{record.EffectiveDisplayName}」（保留配置与文件）。",
                    $"已停用「{record.EffectiveDisplayName}」（保留設定與檔案）。",
                    $"Disabled \"{record.EffectiveDisplayName}\" (configs preserved).",
                    $"「{record.EffectiveDisplayName}」を無効化しました（設定は保持）。"), record.InstalledPath, record);
            }
            else
            {
                var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string d in record.DisabledFiles)
                {
                    if (d.EndsWith(DisabledSuffix, StringComparison.OrdinalIgnoreCase))
                        candidates.Add(d);
                }
                foreach (string rel in record.Files)
                {
                    if (IsToggleableDll(rel))
                        candidates.Add(rel + DisabledSuffix);
                }

                foreach (string disabledRel in candidates)
                {
                    string enabledRel = disabledRel[..^DisabledSuffix.Length];
                    if (!LauncherPaths.TryResolveInside(rootFull, disabledRel.Replace('/', Path.DirectorySeparatorChar), out string src) ||
                        LauncherPaths.HasReparsePoint(rootFull, src))
                        continue;
                    if (!LauncherPaths.TryResolveInside(rootFull, enabledRel.Replace('/', Path.DirectorySeparatorChar), out string dst) ||
                        LauncherPaths.HasReparsePoint(rootFull, Path.GetDirectoryName(dst) ?? rootFull))
                        continue;

                    if (!File.Exists(src))
                        continue;

                    if (File.Exists(dst) && IsProxyRelativePath(enabledRel, record.ProxyFiles))
                    {
                        record.FileHashes.TryGetValue(enabledRel, out string? trackedSha);
                        if (!IsOwnedProxyFile(dst, record.ProxyMarker, trackedSha))
                        {
                            RollbackMoves(moved);
                            string conflict = FormatProxyConflict(language, Path.GetFileName(enabledRel), record.TargetRepo);
                            return new WorkshopOperationResult(false, conflict, record.InstalledPath, record, ProxyConflict: true);
                        }
                    }

                    File.Move(src, dst, overwrite: true);
                    moved.Add((src, dst));
                }

                record.Enabled = true;
                record.DisabledFiles = [];
                reg.Upsert(record);
                LauncherLog.Write("workshop", $"Enabled mod {record.Id} in {record.TargetRepo}");
                return new WorkshopOperationResult(true, Loc(language,
                    $"已启用「{record.EffectiveDisplayName}」。",
                    $"已啟用「{record.EffectiveDisplayName}」。",
                    $"Enabled \"{record.EffectiveDisplayName}\".",
                    $"「{record.EffectiveDisplayName}」を有効化しました。"), record.InstalledPath, record);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            RollbackMoves(moved);
            LauncherLog.Write("workshop", $"Toggle mod {record.Id} failed: {error.Message}");
            string msg = Loc(language,
                $"文件被占用，请先关闭游戏后重试：{error.Message}",
                $"檔案被佔用，請先關閉遊戲後重試：{error.Message}",
                $"File is in use. Close the game and retry: {error.Message}",
                $"ファイルが使用中です。ゲームを終了してから再試行してください：{error.Message}");
            return new WorkshopOperationResult(false, msg, record.InstalledPath, record, ProcessLocked: true);
        }
    }

    internal static WorkshopOperationResult UninstallModRecord(
        WorkshopInstalledRecord record,
        LauncherWorkshopRegistry? registry = null,
        Func<string, string?>? runningProcessChecker = null,
        string language = "zh-CN")
    {
        var reg = registry ?? LauncherWorkshopRegistry.Default();
        string? running = CheckRunningProcess(record.InstalledPath, null, runningProcessChecker);
        if (!string.IsNullOrEmpty(running))
        {
            return new WorkshopOperationResult(
                false,
                FormatProcessLocked(language, record.TargetRepo, running),
                record.InstalledPath,
                record,
                ProcessLocked: true);
        }

        try
        {
            CleanupTrackedModFiles(record);
            reg.RemoveRecord(record);
            LauncherLog.Write("workshop", $"Uninstalled mod {record.Id} from {record.TargetRepo} ({record.InstalledPath})");
            return new WorkshopOperationResult(true, Loc(language,
                $"已从 {record.TargetRepo} 卸载「{record.EffectiveDisplayName}」。",
                $"已從 {record.TargetRepo} 解除安裝「{record.EffectiveDisplayName}」。",
                $"Uninstalled \"{record.EffectiveDisplayName}\" from {record.TargetRepo}.",
                $"{record.TargetRepo} から「{record.EffectiveDisplayName}」をアンインストールしました。"), record.InstalledPath, record);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            string msg = Loc(language,
                $"卸载失败（文件可能被占用，请先关闭游戏）：{error.Message}",
                $"解除安裝失敗（檔案可能被佔用，請先關閉遊戲）：{error.Message}",
                $"Uninstall failed (files may be in use; close the game first): {error.Message}",
                $"アンインストールに失敗しました（ゲームを終了してから再試行してください）：{error.Message}");
            return new WorkshopOperationResult(false, msg, record.InstalledPath, record, ProcessLocked: true);
        }
    }

    internal static WorkshopOperationResult UninstallExtension(
        string kind,
        string id,
        LauncherWorkshopRegistry? registry = null,
        string? userPluginsRootOverride = null,
        Func<string, string?>? runningProcessChecker = null,
        string language = "zh-CN")
    {
        var reg = registry ?? LauncherWorkshopRegistry.Default();

        if (string.Equals(kind, "plugin", StringComparison.OrdinalIgnoreCase))
        {
            string pluginsRoot = userPluginsRootOverride ?? LauncherPluginHost.UserPluginRoot();
            string candidate = Path.Combine(pluginsRoot, LauncherPaths.SafeSegment(id));
            if (LauncherPaths.TryResolveInside(pluginsRoot, candidate, out string resolved) && Directory.Exists(resolved))
            {
                LauncherPaths.DeleteTree(resolved);
            }
            reg.Remove("plugin", id);
            LauncherLog.Write("workshop", $"Uninstalled plugin {id}");
            return new WorkshopOperationResult(true, Loc(language,
                $"已卸载插件「{id}」。",
                $"已解除安裝外掛「{id}」。",
                $"Uninstalled plugin \"{id}\".",
                $"プラグイン「{id}」をアンインストールしました。"));
        }

        var records = reg.FindAll("mod", id);
        if (records.Count == 0)
            return new WorkshopOperationResult(false, Loc(language,
                "未找到该 Mod 的安装记录。",
                "找不到該 Mod 的安裝記錄。",
                "No installation record found for this mod.",
                "この Mod のインストール記録が見つかりません。"));

        int removed = 0;
        foreach (var rec in records)
        {
            var res = UninstallModRecord(rec, reg, runningProcessChecker, language);
            if (!res.Ok)
                return res;
            removed++;
        }

        LauncherLog.Write("workshop", $"Uninstalled mod {id} across {removed} repo(s)");
        return new WorkshopOperationResult(true, Loc(language,
            $"已卸载 Mod「{id}」。",
            $"已解除安裝 Mod「{id}」。",
            $"Uninstalled mod \"{id}\".",
            $"Mod「{id}」をアンインストールしました。"));
    }

    private static string FormatProcessLocked(string language, string repo, string procName) => Loc(language,
        $"检测到 {procName} 正在运行（{repo}），请先关闭游戏再操作 Mod。",
        $"偵測到 {procName} 正在執行（{repo}），請先關閉遊戲再操作 Mod。",
        $"{procName} is currently running ({repo}). Close the game before modifying mods.",
        $"{procName} が実行中です（{repo}）。Mod を変更する前にゲームを終了してください。");

    private static string FormatProxyConflict(string language, string proxyFile, string repo) => Loc(language,
        $"在 {repo} 中检测到第三方代理文件「{proxyFile}」（可能来自其他解锁器或工具），为避免破坏现有组件已取消覆盖。",
        $"在 {repo} 中偵測到第三方代理檔案「{proxyFile}」（可能來自其他解鎖器或工具），為避免破壞現有元件已取消覆蓋。",
        $"Detected a third-party proxy \"{proxyFile}\" in {repo}. Overwrite aborted to protect existing tools.",
        $"{repo} にサードパーティ製プロキシ「{proxyFile}」が見つかったため、上書きを中止しました。");

    private static string BuildBatchSummary(
        string language,
        string displayName,
        int installed,
        int uninstalled,
        int failed,
        IReadOnlyList<ModRepoOperationDetail> details)
    {
        if (failed > 0 && installed == 0 && uninstalled == 0)
        {
            var firstErr = details.FirstOrDefault(d => !d.Ok)?.Message;
            return !string.IsNullOrWhiteSpace(firstErr)
                ? firstErr
                : Loc(language, $"「{displayName}」操作失败。", $"「{displayName}」操作失敗。", $"Operation failed for \"{displayName}\".", $"「{displayName}」の操作に失敗しました。");
        }

        var parts = new List<string>();
        if (installed > 0)
            parts.Add(Loc(language, $"已安装/更新 {installed} 个仓库", $"已安裝/更新 {installed} 個倉庫", $"Installed/updated {installed} repo(s)", $"{installed} 件のリポジトリに導入/更新"));
        if (uninstalled > 0)
            parts.Add(Loc(language, $"已卸载 {uninstalled} 个仓库", $"已解除安裝 {uninstalled} 個倉庫", $"Uninstalled {uninstalled} repo(s)", $"{uninstalled} 件のリポジトリから削除"));
        if (failed > 0)
        {
            string? firstErr = details.FirstOrDefault(d => !d.Ok)?.Message;
            parts.Add(Loc(language,
                $"失败 {failed} 项（{firstErr}）",
                $"失敗 {failed} 項（{firstErr}）",
                $"{failed} failed ({firstErr})",
                $"{failed} 件失敗（{firstErr}）"));
        }
        return $"「{displayName}」" + string.Join(" · ", parts);
    }

    private static string Loc(string language, string zhCn, string zhTw, string en, string ja) =>
        language.ToLowerInvariant() switch
        {
            "zh-hant" or "zh-tw" => zhTw,
            "en" => en,
            "ja" => ja,
            _ => zhCn,
        };
}
