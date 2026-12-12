using System.IO;
using System.Text.Json;

namespace LauncherVI.Engine;

/// <summary>One build of a repository version that was downloaded and verified.</summary>
internal sealed class InstalledBuild
{
    public string Repo { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string BuildId { get; set; } = string.Empty;
    public string Directory { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public string Sha256 { get; set; } = string.Empty;
    public string InstalledAt { get; set; } = string.Empty;

    /// <summary>
    /// 该版本已落盘的 extras 文件清单（按 extra id 索引）。
    /// 同端口升级到新版本且在同一 NTFS 分卷内时，对同一内容归档（<c>SourceSha256</c>）的相同文件做硬链接复用，
    /// 避免数百个相同的着色器文件在每个版本目录里各占一份空间。
    /// </summary>
    public Dictionary<string, InstalledExtraManifest>? Extras { get; set; }
}

/// <summary>一条已落盘 extras 的文件清单，用来支持跨版本硬链接复用。</summary>
internal sealed class InstalledExtraManifest
{
    public string SourceSha256 { get; set; } = string.Empty;
    public string Target { get; set; } = string.Empty;
    public List<InstalledExtraFile> Files { get; set; } = [];
}

/// <summary>extras 落盘清单里的单个文件（相对 <see cref="InstalledExtraManifest.Target"/>）。</summary>
internal sealed class InstalledExtraFile
{
    public string RelativePath { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
}

/// <summary>
/// Local record of downloaded repository builds, keyed by repo + version + build.
/// Kept apart from the adapter deploy store: these come from the site catalog and
/// each build has its own EXE, hash and directory, so a version switch never mixes
/// two builds.
/// </summary>
internal static class LauncherInstalledBuilds
{
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    internal static string StoreFile => Path.Combine(LauncherPaths.DataDir, "launcher-builds.json");

    internal static IReadOnlyList<InstalledBuild> Load() => Load(forUpdate: false);

    private static IReadOnlyList<InstalledBuild> Load(bool forUpdate)
    {
        lock (Gate)
        {
            try
            {
                string json = System.IO.File.ReadAllText(StoreFile);
                var list = JsonSerializer.Deserialize<List<InstalledBuild>>(json, Options)
                    ?? throw new JsonException("Expected an installed-build array.");
                return list.Where(entry => entry is not null && !string.IsNullOrEmpty(entry.Repo) &&
                    !string.IsNullOrEmpty(entry.Version) && !string.IsNullOrEmpty(entry.BuildId) &&
                    !string.IsNullOrEmpty(entry.Directory) && !string.IsNullOrEmpty(entry.FileName)).ToArray();
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
            {
                return [];
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            {
                LauncherLog.Write("repository", $"读取已部署构建记录失败：{error.Message}");
                // A failed read is not an empty index. Never replace it with just the new record.
                if (forUpdate)
                    throw new IOException("无法读取已部署构建记录，已保留原文件。", error);
                return [];
            }
        }
    }

    /// <summary>The recorded build, but only while its EXE is still there at the recorded size.</summary>
    internal static InstalledBuild? Find(string repo, string version, string buildId)
    {
        InstalledBuild? entry = Load().FirstOrDefault(item =>
            string.Equals(item.Repo, repo, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(item.Version, version, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(item.BuildId, buildId, StringComparison.OrdinalIgnoreCase));
        return entry is not null && IsPresent(entry) ? entry : null;
    }

    private static bool IsPresent(InstalledBuild entry)
    {
        try
        {
            var file = new FileInfo(Path.Combine(entry.Directory, entry.FileName));
            return file.Exists && file.Length == entry.SizeBytes;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    internal static bool IsVersionInstalled(string repo, string version) =>
        Load().Any(item => string.Equals(item.Repo, repo, StringComparison.OrdinalIgnoreCase) &&
                           string.Equals(item.Version, version, StringComparison.OrdinalIgnoreCase) &&
                           IsPresent(item));

    // One snapshot per refresh, never shared across installs, removals or catalog requests.
    internal static Func<string, string, bool> CaptureInstalledVersions()
    {
        var byRepo = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in Load())
        {
            if (!IsPresent(entry)) continue;
            if (!byRepo.TryGetValue(entry.Repo, out var versions))
                byRepo[entry.Repo] = versions = new(StringComparer.OrdinalIgnoreCase);
            versions.Add(entry.Version);
        }
        return (repo, version) => byRepo.TryGetValue(repo, out var versions) && versions.Contains(version);
    }

    internal static InstalledBuild Record(InstalledBuild entry)
    {
        lock (Gate)
        {
            var list = Load(forUpdate: true).ToList();
            list.RemoveAll(item => Same(item, entry));
            list.Add(entry);
            Write(list);
            return entry;
        }
    }

    internal static bool Forget(string repo, string version, string buildId)
    {
        lock (Gate)
        {
            var list = Load(forUpdate: true).ToList();
            int removed = list.RemoveAll(item =>
                string.Equals(item.Repo, repo, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(item.Version, version, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(item.BuildId, buildId, StringComparison.OrdinalIgnoreCase));
            if (removed == 0)
                return false;
            Write(list);
            return true;
        }
    }

    /// <summary>
    /// 把某版本刚落盘好的 extras 清单记进 <c>launcher-builds.json</c>。
    /// 同一版本若登记了多个 build，会同步写到这些记录里；找不到对应版本记录时返回 false（不抛异常）。
    /// </summary>
    internal static bool RecordExtraManifest(string repo, string version, string extraId, InstalledExtraManifest manifest)
    {
        if (repo.Length == 0 || version.Length == 0 || extraId.Length == 0 || manifest.Files.Count == 0)
            return false;

        lock (Gate)
        {
            var list = Load().ToList();
            bool updated = false;
            foreach (InstalledBuild item in list)
            {
                if (!string.Equals(item.Repo, repo, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(item.Version, version, StringComparison.OrdinalIgnoreCase))
                    continue;
                item.Extras ??= new Dictionary<string, InstalledExtraManifest>(StringComparer.OrdinalIgnoreCase);
                item.Extras[extraId] = manifest;
                updated = true;
            }
            if (!updated)
                return false;
            try
            {
                Write(list);
                return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // Optional reuse metadata must not turn a successful extraction into a failure.
                return false;
            }
        }
    }

    /// <summary>
    /// 找已装版本里内容哈希一致、且不是当前 <paramref name="excludeTarget"/> 的 extras 清单，
    /// 供新版本解包时同分卷硬链接复用。同仓库优先，其余仓库（例如 larp 与 larp-amd 共用着色器）次之。
    /// </summary>
    internal static IReadOnlyList<InstalledExtraManifest> FindReusableExtraManifests(string repo, string extraId,
        string sourceSha256, string excludeTarget)
    {
        if (sourceSha256.Length == 0)
            return [];

        string excluded = NormalizeDir(excludeTarget);
        var sameRepo = new List<InstalledExtraManifest>();
        var otherRepo = new List<InstalledExtraManifest>();

        foreach (InstalledBuild item in Load())
        {
            if (item.Extras is null || item.Extras.Count == 0)
                continue;
            foreach (var (id, manifest) in item.Extras)
            {
                if (manifest?.Files is not { Count: > 0 } || string.IsNullOrEmpty(manifest.Target))
                    continue;
                if (!string.Equals(manifest.SourceSha256, sourceSha256, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (excluded.Length > 0 &&
                    string.Equals(NormalizeDir(manifest.Target), excluded, StringComparison.OrdinalIgnoreCase))
                    continue;

                bool matchesRepo = repo.Length > 0 &&
                                   string.Equals(item.Repo, repo, StringComparison.OrdinalIgnoreCase);
                if (matchesRepo && string.Equals(id, extraId, StringComparison.OrdinalIgnoreCase))
                    sameRepo.Add(manifest);
                else
                    otherRepo.Add(manifest);
            }
        }

        sameRepo.AddRange(otherRepo);
        return sameRepo;
    }

    private static string NormalizeDir(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return string.Empty;
        try
        {
            return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
    }

    private static bool Same(InstalledBuild left, InstalledBuild right) =>
        string.Equals(left.Repo, right.Repo, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(left.Version, right.Version, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(left.BuildId, right.BuildId, StringComparison.OrdinalIgnoreCase);

    private static void Write(List<InstalledBuild> list)
    {
        try
        {
            LauncherPaths.WriteAllTextAtomic(StoreFile, JsonSerializer.Serialize(list, Options));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            LauncherLog.Write("repository", $"写入已部署构建记录失败：{error.Message}");
            throw;
        }
    }
}
