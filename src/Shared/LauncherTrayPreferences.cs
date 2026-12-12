using System;
using System.IO;
using System.Text.Json;

using LauncherVI.Engine;

namespace LauncherVI;

/// <summary>关闭窗口时做什么。Ask = 每次都问；Tray/Exit = 用户记住的默认动作。</summary>
internal enum LauncherCloseAction
{
    Ask = 0,
    Tray = 1,
    Exit = 2,
}

/// <summary>
/// 托盘相关的用户偏好。和 dashboard-cards.json 一样跟着启动器数据目录走，
/// 这样 LAUNCHER_VI_DATA 隔离运行或迁移目录时偏好不会丢。
/// </summary>
internal static class LauncherTrayPreferences
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>SkipClosePrompt 是 v0.2.3 的旧字段，读的时候仍然认，写的时候只写 CloseAction。</summary>
    private sealed record Stored(bool? SkipClosePrompt, string? CloseAction);

    /// <summary>用户记住的关闭动作；没记住就是 Ask。</summary>
    internal static LauncherCloseAction CloseAction(string? path = null)
    {
        if (Read(path) is not { } stored)
            return LauncherCloseAction.Ask;

        if (Parse(stored.CloseAction) is { } action)
            return action;

        // 旧版只存了布尔：勾过 = 收进托盘。
        return stored.SkipClosePrompt == true ? LauncherCloseAction.Tray : LauncherCloseAction.Ask;
    }

    /// <summary>记住这次的选择；传 Ask 就是恢复成每次询问。</summary>
    internal static bool SaveCloseAction(LauncherCloseAction action, string? path = null)
    {
        string? temporaryPath = null;
        try
        {
            var targetPath = path ?? FilePath();
            if (path is null)
                LauncherSettingsPaths.RollBeforeWrite("tray-preferences.json");
            Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
            temporaryPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";
            var stored = new Stored(action != LauncherCloseAction.Ask, action.ToString().ToLowerInvariant());
            using (var file = new FileStream(temporaryPath, FileMode.CreateNew))
                JsonSerializer.Serialize(file, stored, Json);
            File.Move(temporaryPath, targetPath, overwrite: true);
            temporaryPath = null;
            return true;
        }
        catch (Exception error) when (IsPathError(error))
        {
            LauncherLog.Write("tray", $"保存托盘偏好失败：{error.Message}");
            return false;
        }
        finally
        {
            if (temporaryPath is not null)
            {
                try { File.Delete(temporaryPath); }
                catch (Exception error) when (IsPathError(error)) { }
            }
        }
    }

    private static Stored? Read(string? path)
    {
        try
        {
            using var file = File.OpenRead(path ?? FilePath());
            return file.Length > 2048 ? null : JsonSerializer.Deserialize<Stored>(file, Json);
        }
        catch (Exception error) when (IsPathError(error) || error is JsonException)
        {
            return null;
        }
    }

    private static LauncherCloseAction? Parse(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "tray" => LauncherCloseAction.Tray,
        "exit" => LauncherCloseAction.Exit,
        "ask" => LauncherCloseAction.Ask,
        _ => null,
    };

    private static string FilePath()
    {
        string dataDir = LauncherPaths.DataDir;
        if (string.IsNullOrWhiteSpace(dataDir) || !Path.IsPathFullyQualified(dataDir))
            throw new IOException("The launcher data directory is unavailable.");
        return Path.Combine(dataDir, "tray-preferences.json");
    }

    private static bool IsPathError(Exception error) =>
        error is IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException;
}
