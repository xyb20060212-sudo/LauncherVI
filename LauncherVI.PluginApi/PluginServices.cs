namespace LauncherVI.Plugins;

/// <summary>
/// Typed access to the launcher's services, so <see cref="IPluginHost"/> can stop growing.
///
/// <para>v7 adds this as the preferred way to reach a service. The old properties on
/// <see cref="IPluginHost"/> still work in v7 — nothing was removed — but they are scheduled to
/// go away in v8, and a plugin written against <c>Services</c> is the one that survives that.</para>
///
/// <para><b>Capability filtering is part of the contract</b>: a service whose capability the
/// manifest did not declare (or the player switched off) is absent from this container, so
/// <see cref="TryGet{T}"/> returns <c>null</c>. A plugin should treat that as "feature not
/// available on this machine" rather than as an error — it is the same answer
/// <see cref="IPluginHost.HasCapability"/> gives, in object form.</para>
/// </summary>
public interface IPluginServices
{
    /// <summary>
    /// The service of type <typeparamref name="T"/>, or <c>null</c> when this host does not
    /// offer it or this plugin may not use it.
    /// </summary>
    T? TryGet<T>() where T : class;

    /// <summary>
    /// The service of type <typeparamref name="T"/>. Throws <see cref="InvalidOperationException"/>
    /// when it is not available — use <see cref="TryGet{T}"/> when "not available" is a normal
    /// outcome for your plugin.
    /// </summary>
    T Get<T>() where T : class;

    /// <summary>Whether <see cref="TryGet{T}"/> would return something.</summary>
    bool Has<T>() where T : class;
}
