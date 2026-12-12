namespace LauncherVI.Plugins;

/// <summary>
/// The small, stable shape a plugin actually needs from the launcher (v8).
///
/// <para>Everything else is a service: <c>host.Services.TryGet&lt;IThemeService&gt;()</c> and friends.
/// This interface is deliberately tiny so it can stay unchanged for years — the previous
/// <see cref="IPluginHost"/> had grown to 19 members, and every new service had to touch it.</para>
///
/// <para><b>Compatibility contract:</b> <see cref="IPluginHost"/> is frozen, not deleted. A plugin
/// compiled against v6/v7 keeps every member it knows, because the host still implements the old
/// interface in full; the same host object also implements this one, so a plugin can move to v8
/// member by member without a second launcher build. Nothing breaks on either side.</para>
/// </summary>
public interface IPluginHostV8
{
    /// <summary>This plugin's manifest, already validated.</summary>
    PluginManifest Manifest { get; }

    IPluginLog Log { get; }

    /// <summary>Read-only launcher facts and data.</summary>
    ILauncherInfo Launcher { get; }

    /// <summary>Typed service container; absence means "not available, degrade gracefully".</summary>
    IPluginServices Services { get; }

    /// <summary>Whether the manifest declared <paramref name="capability"/> and the player kept it on.</summary>
    bool HasCapability(string capability);

    /// <summary>Asks the host to re-render this plugin's widgets (coalesced by the host).</summary>
    void RequestRefresh();
}
