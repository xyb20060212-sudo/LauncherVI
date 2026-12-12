namespace LauncherVI.Engine;

/// <summary>
/// Where the "UI settings" files live, and how to read them while they are moving.
///
/// <c>appearance.json</c> and <c>connection.json</c> were pinned to
/// <c>%LOCALAPPDATA%\Ramirinko\LauncherVI</c>, which means "migrate the data directory" never
/// carried them along. The plan (docs/settings-consolidation-plan.md) moves them under
/// <see cref="LauncherPaths.DataDir"/> in three steps.
///
/// Reads can fall back to a backup or the legacy location. Writes always target the live
/// file, unless an explicit override isolates the settings from the data directory.
/// </summary>
internal static class LauncherSettingsPaths
{
    /// <summary>The consolidated location under the data directory.</summary>
    internal static string Current(string fileName) => Path.Combine(LauncherPaths.DataDir, fileName);

    /// <summary>
    /// The rolling backup next to the live file: <c>&lt;file&gt;.bak</c>.
    ///
    /// Written on every save (last good content), so a brand-new user — who never had a legacy
    /// layout and therefore gets nothing from the migration — still has a way back if the live
    /// file is ever written badly or deleted.
    /// </summary>
    internal static string Backup(string fileName) => $"{Current(fileName)}.bak";

    /// <summary>
    /// Read path for <paramref name="fileName"/>, longest chain first:
    /// live file → rolling <c>.bak</c> → legacy location.
    ///
    /// Callers must keep their own environment-variable override working (isolated test runs set
    /// it): when the override is present it wins outright and no fallback is attempted.
    /// </summary>
    internal static string ForRead(string fileName, string? environmentOverride, Func<string> legacyPath)
    {
        if (!string.IsNullOrEmpty(environmentOverride))
            return legacyPath();

        string current = Current(fileName);
        if (File.Exists(current))
            return current;

        string backup = Backup(fileName);
        if (File.Exists(backup))
            return backup;

        return legacyPath();
    }

    /// <summary>Prepare a save without ever treating a read fallback as the write target.</summary>
    internal static string ForWrite(string fileName, string? environmentOverride, Func<string> overridePath)
    {
        if (!string.IsNullOrEmpty(environmentOverride))
            return overridePath();

        RollBeforeWrite(fileName);
        return Current(fileName);
    }

    /// <summary>
    /// Rolls the live file into <c>.bak</c> before it is overwritten. Best effort: a failure must
    /// never block saving the user's new choice.
    /// </summary>
    internal static void RollBeforeWrite(string fileName)
    {
        try
        {
            string current = Current(fileName);
            if (!File.Exists(current))
                return;
            File.Copy(current, Backup(fileName), overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
                                          or NotSupportedException or ArgumentException)
        {
            LauncherLog.Write("settings", $"滚动备份失败（{fileName}）：{error.Message}");
        }
    }
}
