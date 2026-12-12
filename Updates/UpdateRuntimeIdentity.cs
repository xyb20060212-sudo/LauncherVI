using System.Diagnostics;

namespace LauncherVI.Updates;

/// <summary>
/// 更新包不携带运行时：自更新 zip 里只有启动器自己的东西，.NET 运行时 / Windows App SDK /
/// Windows SDK 投影仍然用安装目录里那一份。于是必须先能回答一个问题 ——
/// 「这台机器上装的运行时，和我准备覆盖的那份代码所假设的运行时，是不是同一份？」
///
/// 指纹取三个文件的版本：coreclr.dll（.NET 补丁级）、Microsoft.ui.xaml.dll
/// （WinUI / Windows App SDK）、Microsoft.Windows.SDK.NET.dll（Windows SDK 投影）。
/// 任一文件读不到就返回空串；空串永远不等于任何清单值，也就是退化成「请用安装包重装」。
/// 这是有意的安全默认：宁可让用户重装，也不要拿新代码去配旧运行时。
/// </summary>
public static class UpdateRuntimeIdentity
{
    // The delta package cannot repair these files. Check presence separately
    // so the three-component release fingerprint remains wire-compatible.
    private static readonly string[] RequiredFiles =
    [
        "hostfxr.dll", "hostpolicy.dll", "System.Private.CoreLib.dll",
        "Microsoft.WindowsAppRuntime.dll", "Microsoft.WindowsAppRuntime.pri", "WinRT.Runtime.dll",
    ];

    private static readonly (string Label, string FileName)[] Components =
    [
        ("net", "coreclr.dll"),
        ("winui", "Microsoft.ui.xaml.dll"),
        ("sdk", "Microsoft.Windows.SDK.NET.dll"),
    ];

    /// <summary>
    /// 按安装目录里的运行时文件算指纹，例如 <c>net=8.0.3126.42015;winui=3.1.8.2503;sdk=10.0.22621.55</c>。
    /// 缺任何一个文件、或版本号异常，返回空串（= 不可用于 zip 更新）。
    /// </summary>
    public static string Capture(string installDirectory)
    {
        if (string.IsNullOrWhiteSpace(installDirectory)) return string.Empty;
        foreach (string fileName in RequiredFiles)
        {
            try
            {
                var file = new FileInfo(Path.Combine(installDirectory, fileName));
                if (!file.Exists || file.Length == 0) return string.Empty;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
            {
                return string.Empty;
            }
        }
        var parts = new List<string>(Components.Length);
        foreach ((string label, string fileName) in Components)
        {
            string version;
            try
            {
                string path = Path.Combine(installDirectory, fileName);
                if (!File.Exists(path)) return string.Empty;
                version = Normalize(FileVersionInfo.GetVersionInfo(path).FileVersion);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
            {
                return string.Empty;
            }
            if (version.Length == 0) return string.Empty;
            parts.Add(label + "=" + version);
        }
        return string.Join(";", parts);
    }

    /// <summary>本地指纹与清单里的指纹是否一致（空串永不匹配）。</summary>
    public static bool Matches(string installed, string? expected) =>
        expected is { Length: > 0 } && StringComparer.Ordinal.Equals(installed, expected);

    /// <summary>
    /// 把 FileVersion 归一成点分数字：coreclr 给的是 <c>8,0,3126,42015 @Commit: …</c>，
    /// WinUI 给的是 <c>3.1.8.2503 (build-id)</c>。空格之后丢掉，逗号换成点，其余非数字点一律
    /// 判定为异常（返回空串）。
    /// </summary>
    internal static string Normalize(string? fileVersion)
    {
        if (string.IsNullOrWhiteSpace(fileVersion)) return string.Empty;
        string head = fileVersion;
        int space = head.IndexOf(' ');
        if (space >= 0) head = head[..space];
        head = head.Replace(',', '.');
        foreach (char ch in head)
            if (!char.IsAsciiDigit(ch) && ch != '.') return string.Empty;
        return head;
    }
}

/// <summary>
/// 清单要求的运行时与本机安装的运行时不一致：zip 覆盖上去只会得到一个起不来的安装，
/// 必须让用户走安装包（首次安装/重装那条路）。
/// </summary>
public sealed class UpdateRuntimeChangedException(string installed, string required)
    : InvalidOperationException(
        $"Update requires runtime '{required}' but the installation provides '{installed}'.")
{
    public string Installed { get; } = installed;
    public string Required { get; } = required;
}
