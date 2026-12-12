using LauncherVI.Plugins;

namespace LauncherVI.Engine;

/// <summary>
/// Applies one mod file step inside the game directory, with the same fences the host used
/// (path containment, reparse points, copy source ownership) plus two things the host could not
/// give it: a backup of whatever the mod overwrites, and a way to put it back.
///
/// <para>Why the backup matters: <c>Copy</c> used to run <c>File.Copy(overwrite: true)</c> on
/// files the port itself ships (a <c>settings.ini</c>, a shader config). Uninstalling the mod then
/// left the player with the mod's version forever. Now the first overwrite of an existing target
/// is saved next to it as <c>&lt;file&gt;.pre-mod</c>, and <see cref="ModFileActionKind.Restore"/>
/// puts it back.</para>
/// </summary>
internal static class LauncherModFiles
{
    /// <summary>Suffix used for the "original content before a mod touched it" copy.</summary>
    internal const string BackupSuffix = ".pre-mod";

    internal static string BackupPathFor(string target) => target + BackupSuffix;

    internal static string Apply(string gameDirectory, ModFileAction action,
        string? pluginFolder = null, string? pluginDataDir = null)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory))
            return "游戏目录未知，文件操作已跳过";

        string root;
        try
        {
            root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameDirectory));
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return $"游戏目录无效：{error.Message}";
        }

        if (!LauncherPaths.TryResolveInside(root, Path.Combine(root, action.RelativeTarget ?? string.Empty), out string target))
            return $"拒绝越界写入：{action.RelativeTarget}";

        string targetParent = Path.GetDirectoryName(target) ?? string.Empty;
        if (targetParent.Length > 0 && LauncherPaths.HasReparsePoint(root, targetParent))
            return $"拒绝穿过符号链接写入：{action.RelativeTarget}";

        try
        {
            switch (action.Kind)
            {
                case ModFileActionKind.Copy:
                    if (string.IsNullOrWhiteSpace(action.SourcePath) || !File.Exists(action.SourcePath))
                        return $"源文件不存在：{action.SourcePath}";
                    if (!SourceIsOwnedByPlugin(action.SourcePath, pluginFolder, pluginDataDir))
                        return $"拒绝从插件目录之外复制：{action.SourcePath}";
                    if (File.Exists(target) && !action.Overwrite)
                        return string.Empty;
                    Directory.CreateDirectory(targetParent);
                    // 第一次覆盖前存下原件：卸载后还能还原，而不是把玩家的原文件永久换掉。
                    string backup = BackupPathFor(target);
                    if (File.Exists(target) && !File.Exists(backup))
                        File.Copy(target, backup, overwrite: false);
                    File.Copy(action.SourcePath, target, overwrite: action.Overwrite);
                    return string.Empty;

                case ModFileActionKind.Restore:
                    string original = BackupPathFor(target);
                    if (!File.Exists(original))
                        return $"没有可还原的备份：{action.RelativeTarget}";
                    Directory.CreateDirectory(targetParent);
                    File.Copy(original, target, overwrite: true);
                    File.Delete(original);
                    return string.Empty;

                case ModFileActionKind.EnsureDirectory:
                case ModFileActionKind.TouchDirectory:
                    Directory.CreateDirectory(target);
                    return string.Empty;

                case ModFileActionKind.Delete:
                    if (LauncherPaths.HasReparsePoint(root, target))
                        return $"拒绝删除符号链接：{action.RelativeTarget}";
                    if (File.Exists(target))
                        File.Delete(target);
                    else if (Directory.Exists(target))
                        Directory.Delete(target, recursive: true);
                    return string.Empty;

                default:
                    return $"未知文件操作：{action.Kind}";
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
                                          or ArgumentException or NotSupportedException)
        {
            return $"文件操作失败（{action.RelativeTarget}）：{error.Message}";
        }
    }

    /// <summary>A copy source may only come from the plugin's folder or its data folder.</summary>
    internal static bool SourceIsOwnedByPlugin(string sourcePath, string? pluginFolder, string? pluginDataDir)
    {
        // No ownership information (direct calls / tests): keep the old behaviour instead of
        // refusing everything. ApplyMods always passes both folders, so real launches are gated.
        if (string.IsNullOrEmpty(pluginFolder) && string.IsNullOrEmpty(pluginDataDir))
            return true;

        string full;
        try
        {
            full = Path.GetFullPath(sourcePath);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }

        return (!string.IsNullOrEmpty(pluginFolder) && LauncherPaths.IsInside(pluginFolder, full))
               || (!string.IsNullOrEmpty(pluginDataDir) && LauncherPaths.IsInside(pluginDataDir, full));
    }
}
