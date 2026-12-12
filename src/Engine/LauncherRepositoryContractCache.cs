using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LauncherVI.Engine;

/// <summary>
/// 已装版本的「启动契约」本地快照。
///
/// 站点目录（<c>repos.json</c>）会按保留策略裁掉旧版本，甚至整个仓库下架。目录里的版本条目同时是
/// 「能下载什么」和「已装版本怎么启动」——条目一没，本机那份还躺在磁盘上的旧版本就失去
/// <c>launch</c> / <c>settings</c> / <c>extras</c> / <c>shaderCache</c> 契约，既开不了游戏，仓库列表里也看不到它。
///
/// 这里把「已装版本」对应的目录条目原样存一份：
/// <list type="bullet">
/// <item>仓库和版本仍在线上目录里：线上为准（契约有修订就跟着更新），并刷新本地快照；</item>
/// <item>版本被裁、整个仓库被删、目录 404 / 服务器不可用：用本地快照补回，界面标「已下架」，
/// 只用于启动，不再提供下载与更新；</item>
/// <item>该版本在本机被卸载（磁盘上已无构建）：快照随之清掉，不留孤儿。</item>
/// </list>
/// 快照只存目录里公开的条目，不含令牌、账号或本机路径。
/// </summary>
internal static class LauncherRepositoryContractCache
{
    private const int SchemaVersion = 1;

    private static readonly object Gate = new();

    internal static string StoreFile => Path.Combine(LauncherPaths.DataDir, "repo-contract-cache.json");

    /// <summary>一个已装版本的快照：仓库级字段 + 只含该版本的 <c>versions</c> 数组。</summary>
    internal sealed record Entry(string Repo, string Version, string SavedAt, JsonObject Item);

    // ------------------------------------------------------------------ 对外入口

    /// <summary>
    /// 线上目录拉取成功后调用：刷新已装版本的快照，再把「线上已没有、本机还装着」的版本并回目录。
    /// 任何缓存读写失败都只记日志，绝不影响目录本身。
    /// </summary>
    internal static RepositoryCatalog Apply(string liveJson, RepositoryCatalog live)
    {
        try
        {
            lock (Gate)
            {
                var cache = Load();
                var isInstalled = LauncherInstalledBuilds.CaptureInstalledVersions();
                var refreshed = Refresh(cache, liveJson, isInstalled);
                if (!SameEntries(cache, refreshed))
                    Save(refreshed);
                return Merge(live, refreshed, isInstalled);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException
                                          or InvalidDataException or InvalidOperationException)
        {
            LauncherLog.Write("repository", $"启动契约快照处理失败（沿用线上目录）：{error.Message}");
            return live;
        }
    }

    /// <summary>
    /// 线上目录拿不到（断网 / 404 / 解析失败）时：只用本地快照拼一份目录。
    /// 没有任何仍在本机的已装版本快照时返回 null，由调用方照原样报错。
    /// </summary>
    internal static RepositoryCatalog? LoadOffline()
    {
        try
        {
            lock (Gate)
            {
                var cache = Load();
                if (cache.Count == 0)
                    return null;
                var merged = Merge(new RepositoryCatalog(), cache, LauncherInstalledBuilds.CaptureInstalledVersions());
                return merged.Repositories.Count > 0 ? merged : null;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException
                                          or InvalidDataException or InvalidOperationException)
        {
            LauncherLog.Write("repository", $"读取启动契约快照失败：{error.Message}");
            return null;
        }
    }

    // ------------------------------------------------------------------ 纯逻辑（测试直接调）

    /// <summary>
    /// 以线上目录 JSON 为准刷新快照：先丢掉本机已不再安装的，再对仍装着且线上还有的版本换成线上最新条目。
    /// 线上没有的版本原样保留旧快照。
    /// </summary>
    internal static IReadOnlyList<Entry> Refresh(IReadOnlyList<Entry> cache, string liveJson,
        Func<string, string, bool> isInstalled)
    {
        var result = new List<Entry>();
        foreach (Entry entry in cache)
            if (isInstalled(entry.Repo, entry.Version))
                result.Add(entry);

        JsonNode? root;
        try
        {
            root = JsonNode.Parse(liveJson, documentOptions: new JsonDocumentOptions { MaxDepth = 64 });
        }
        catch (JsonException)
        {
            return result;
        }

        string now = DateTime.UtcNow.ToString("o", System.Globalization.CultureInfo.InvariantCulture);
        foreach (JsonObject item in ItemsOf(root))
        {
            string repo = TextOf(item["repo"]);
            if (repo.Length == 0 || item["versions"] is not JsonArray versions)
                continue;
            foreach (JsonNode? node in versions)
            {
                if (node is not JsonObject version)
                    continue;
                string name = TextOf(version["name"]);
                if (name.Length == 0 || !isInstalled(repo, name))
                    continue;

                var fresh = SnapshotItem(item, version);
                int index = result.FindIndex(entry => Same(entry.Repo, repo) && Same(entry.Version, name));
                if (index >= 0)
                {
                    // 内容没变就不动 savedAt，避免每次拉目录都改写文件。
                    if (result[index].Item.ToJsonString() != fresh.ToJsonString())
                        result[index] = new Entry(repo, name, now, fresh);
                }
                else
                {
                    result.Add(new Entry(repo, name, now, fresh));
                }
            }
        }
        return result;
    }

    /// <summary>
    /// 把「线上目录里已经没有」的快照版本并回目录，并标记 <see cref="RepositoryVersion.Retired"/>。
    /// 仓库还在线上：把下架的版本追加进该仓库；整个仓库不在：用快照里的仓库信息整仓补回。
    /// </summary>
    internal static RepositoryCatalog Merge(RepositoryCatalog live, IReadOnlyList<Entry> cache,
        Func<string, string, bool> isInstalled)
    {
        var missing = cache
            .Where(entry => isInstalled(entry.Repo, entry.Version))
            .Where(entry => live.Find(entry.Repo)?.Versions.Any(version => Same(version.Name, entry.Version)) != true)
            .ToList();
        if (missing.Count == 0)
            return live;

        // 同仓库的多个下架版本合并成一个条目，再交给同一个容错解析器。
        var grouped = new JsonArray();
        foreach (var group in missing.GroupBy(entry => entry.Repo, StringComparer.OrdinalIgnoreCase))
        {
            var first = group.First();
            var item = (JsonObject)first.Item.DeepClone();
            var versions = new JsonArray();
            foreach (Entry entry in group)
                if (entry.Item["versions"] is JsonArray array)
                    foreach (JsonNode? node in array)
                        if (node is not null)
                            versions.Add(node.DeepClone());
            item["versions"] = versions;
            grouped.Add(item);
        }

        RepositoryCatalog retired = RepositoryCatalog.Parse(grouped.ToJsonString());
        var repositories = new List<RepositoryRecord>(live.Repositories);
        foreach (RepositoryRecord record in retired.Repositories)
        {
            foreach (RepositoryVersion version in record.Versions)
                version.Retired = true;

            int index = repositories.FindIndex(item => Same(item.Repo, record.Repo));
            if (index >= 0)
                repositories[index] = repositories[index].WithVersions(
                    repositories[index].Versions.Concat(record.Versions).ToList());
            else
                repositories.Add(record);
        }
        return new RepositoryCatalog { Repositories = repositories };
    }

    // ------------------------------------------------------------------ 内部

    private static IEnumerable<JsonObject> ItemsOf(JsonNode? root)
    {
        JsonArray? list = root switch
        {
            JsonArray array => array,
            JsonObject obj when obj["repos"] is JsonArray repos => repos,
            _ => null,
        };
        if (list is null)
            yield break;
        foreach (JsonNode? node in list)
            if (node is JsonObject item)
                yield return item;
    }

    private static JsonObject SnapshotItem(JsonObject item, JsonObject version)
    {
        var clone = (JsonObject)item.DeepClone();
        clone["versions"] = new JsonArray(version.DeepClone());
        return clone;
    }

    private static string TextOf(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue(out string? text) ? text ?? string.Empty : string.Empty;

    private static bool Same(string left, string right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static bool SameEntries(IReadOnlyList<Entry> left, IReadOnlyList<Entry> right)
    {
        if (left.Count != right.Count)
            return false;
        for (int index = 0; index < left.Count; index++)
            if (!Same(left[index].Repo, right[index].Repo) || !Same(left[index].Version, right[index].Version)
                || left[index].Item.ToJsonString() != right[index].Item.ToJsonString())
                return false;
        return true;
    }

    private static List<Entry> Load()
    {
        try
        {
            if (!File.Exists(StoreFile))
                return [];
            JsonNode? root = JsonNode.Parse(File.ReadAllText(StoreFile));
            var list = new List<Entry>();
            if (root is JsonObject obj && obj["entries"] is JsonArray entries)
            {
                foreach (JsonNode? node in entries)
                {
                    if (node is not JsonObject entry || entry["item"] is not JsonObject item)
                        continue;
                    string repo = TextOf(entry["repo"]);
                    string version = TextOf(entry["version"]);
                    if (repo.Length > 0 && version.Length > 0)
                        list.Add(new Entry(repo, version, TextOf(entry["savedAt"]), (JsonObject)item.DeepClone()));
                }
            }
            return list;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            // 快照坏了就当没有：宁可退回线上目录，也不让坏文件拦住启动。
            LauncherLog.Write("repository", $"启动契约快照不可读，已忽略：{error.Message}");
            return [];
        }
    }

    private static void Save(IReadOnlyList<Entry> entries)
    {
        var array = new JsonArray();
        foreach (Entry entry in entries)
        {
            array.Add(new JsonObject
            {
                ["repo"] = entry.Repo,
                ["version"] = entry.Version,
                ["savedAt"] = entry.SavedAt,
                ["item"] = entry.Item.DeepClone(),
            });
        }
        var root = new JsonObject { ["schema"] = SchemaVersion, ["entries"] = array };
        Directory.CreateDirectory(Path.GetDirectoryName(StoreFile)!);
        LauncherPaths.WriteAllTextAtomic(StoreFile,
            root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }
}
