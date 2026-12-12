using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LauncherVI.Engine;

/// <summary>Outcome of one <see cref="SettingsLayoutMigrator"/> run.</summary>
internal readonly record struct SettingsLayoutMigrationResult(
    int Layout,
    IReadOnlyList<string> Moved,
    IReadOnlyList<string> KeptStale)
{
    internal static readonly SettingsLayoutMigrationResult None = new(SettingsLayoutMigrator.TargetLayout, [], []);

    internal bool DidMoveAnything => Moved.Count > 0;
}

/// <summary>
/// Moves the "UI settings" files from the old <c>%LOCALAPPDATA%\Ramirinko\LauncherVI</c> root into
/// <see cref="LauncherPaths.DataDir"/>, once, with a state file so it never runs twice.
///
/// Design rules (docs/settings-consolidation-plan.md):
/// <list type="bullet">
/// <item><b>Version-driven</b> — <c>migration-state.json</c> records <c>settingsLayout</c>; when it
///   already reads <see cref="TargetLayout"/> the whole thing is a no-op.</item>
/// <item><b>Per-file verification</b> — each JSON file is parsed before it is moved; a broken file
///   is left alone (recorded as <c>keptStale</c>) and does not affect the others.</item>
/// <item><b>New location wins</b> — if both copies exist, the new one is authoritative and the old
///   one is renamed to <c>.stale-&lt;timestamp&gt;</c> instead of being overwritten or deleted.</item>
/// <item><b>Failure keeps the old state</b> — the state file is only written when the run completed;
///   a crash means the next start retries, and files already moved are skipped by the
///   "new location wins" rule.</item>
/// <item><b>Never deletes user data</b> — the old files stay on disk (parked), so a migration can be
///   undone by hand at any time.</item>
/// </list>
/// </summary>
internal static class SettingsLayoutMigrator
{
    /// <summary>Layout version that means "setting files live under the data directory".</summary>
    internal const int TargetLayout = 2;

    internal const string StateFileName = "migration-state.json";

    /// <summary>
    /// Files this migrator owns. <c>tray-preferences.json</c> already lives in the data directory;
    /// it is listed so an old copy from a pre-0.3 build is parked instead of silently shadowed.
    /// </summary>
    internal static readonly string[] FileNames =
    [
        "appearance.json",
        "connection.json",
        "dashboard-cards.json",
        "tray-preferences.json",
    ];

    /// <summary>Result of the last run in this process, for the window to turn into a notice.</summary>
    internal static SettingsLayoutMigrationResult LastResult { get; private set; } = SettingsLayoutMigrationResult.None;

    /// <summary>Runs the migration against the real paths. Idempotent.</summary>
    internal static SettingsLayoutMigrationResult EnsureCurrentLayout()
    {
        SettingsLayoutMigrationResult result = EnsureCurrentLayout(
            LauncherPaths.DataDir, LegacyRoot(), message => LauncherLog.Write("settings", message));
        LastResult = result;
        return result;
    }

    /// <summary>The previous location of the UI settings files.</summary>
    internal static string LegacyRoot()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return string.IsNullOrWhiteSpace(local) || !Path.IsPathFullyQualified(local)
            ? string.Empty
            : Path.Combine(local, "Ramirinko", "LauncherVI");
    }

    /// <summary>Runs the migration against explicit roots (tests pass temporary directories).</summary>
    internal static SettingsLayoutMigrationResult EnsureCurrentLayout(string dataDir, string legacyRoot,
        Action<string>? log = null)
    {
        if (string.IsNullOrWhiteSpace(dataDir) || !Path.IsPathFullyQualified(dataDir))
            return SettingsLayoutMigrationResult.None;

        string statePath = Path.Combine(dataDir, StateFileName);
        if (ReadLayout(statePath) >= TargetLayout)
            return SettingsLayoutMigrationResult.None;

        var moved = new List<string>();
        var kept = new List<string>();

        foreach (string file in FileNames)
        {
            if (string.IsNullOrWhiteSpace(legacyRoot))
                break;

            string legacy = Path.Combine(legacyRoot, file);
            string target = Path.Combine(dataDir, file);
            if (string.Equals(Path.GetFullPath(legacy), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
                continue;
            if (!File.Exists(legacy))
                continue;

            if (File.Exists(target))
            {
                // 新位置是权威：旧文件留档，不覆盖、不删除。
                Park(legacy, log);
                kept.Add(file);
                continue;
            }

            if (CopyVerified(legacy, target, log))
            {
                // 搬完把旧文件改名留档：迁移随时可以手工回退，用户也能核对。
                Park(legacy, log);
                moved.Add(file);
            }
            else
            {
                kept.Add(file);
            }
        }

        bool stateWritten = WriteState(statePath, legacyRoot, moved, kept, log);
        if (!stateWritten)
        {
            // 状态没写成功 = 这次不算完成：下次启动会重试，已搬的文件会被「新位置优先」跳过。
            log?.Invoke($"迁移状态未写入，下次启动会重试：{statePath}");
        }

        if (moved.Count > 0)
            log?.Invoke($"设置已迁移到数据目录：{string.Join(", ", moved)}");
        if (kept.Count > 0)
            log?.Invoke($"以下设置沿用新位置（旧文件已留档 .stale-*）：{string.Join(", ", kept)}");

        return new SettingsLayoutMigrationResult(TargetLayout, moved, kept);
    }

    private static int ReadLayout(string statePath)
    {
        try
        {
            if (!File.Exists(statePath))
                return 0;
            using var stream = File.OpenRead(statePath);
            var state = JsonSerializer.Deserialize<State>(stream, Json);
            return state?.SettingsLayout ?? 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            // 状态文件坏了就当没迁移过：重跑一次，靠「新位置优先」保证幂等。
            return 0;
        }
    }

    private static bool CopyVerified(string source, string target, Action<string>? log)
    {
        string temporary = $"{target}.{Guid.NewGuid():N}.tmp";
        try
        {
            string text = File.ReadAllText(source);
            // 先解析一次：搬过去一个坏文件，比不搬更糟（新位置会一直覆盖旧位置）。
            using (JsonDocument.Parse(text))
            {
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllText(temporary, text);
            File.Move(temporary, target, overwrite: false);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException
                                          or ArgumentException or NotSupportedException)
        {
            log?.Invoke($"跳过一份设置的迁移（{Path.GetFileName(source)}）：{error.Message}");
            return false;
        }
        finally
        {
            try
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static void Park(string legacy, Action<string>? log)
    {
        try
        {
            string parked = legacy + ".stale-" + DateTime.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
            File.Move(legacy, parked, overwrite: false);
            log?.Invoke($"旧设置已留档：{Path.GetFileName(parked)}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            log?.Invoke($"旧设置留档失败（{Path.GetFileName(legacy)}）：{error.Message}");
        }
    }

    private static bool WriteState(string statePath, string legacyRoot, IReadOnlyList<string> moved,
        IReadOnlyList<string> kept, Action<string>? log)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(statePath)!);
            var state = new State
            {
                Schema = 1,
                SettingsLayout = TargetLayout,
                LegacyRoot = legacyRoot,
                CompletedAt = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                Moved = moved.ToList(),
                KeptStale = kept.ToList(),
            };
            string temporary = $"{statePath}.{Guid.NewGuid():N}.tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(state, Json));
            File.Move(temporary, statePath, overwrite: true);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            log?.Invoke($"迁移状态写入失败：{error.Message}");
            return false;
        }
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private sealed class State
    {
        public int Schema { get; set; }
        public int SettingsLayout { get; set; }

        /// <summary>Where the files came from. Kept so a human can find the old copies later.</summary>
        public string? LegacyRoot { get; set; }
        public string? CompletedAt { get; set; }
        public List<string> Moved { get; set; } = [];
        public List<string> KeptStale { get; set; } = [];
    }
}
