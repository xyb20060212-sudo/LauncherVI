namespace LauncherVI.Plugins;

/// <summary>
/// Maps a service type to "how the facade produces it" and "which capability it needs".
///
/// This is the single table that makes <see cref="IPluginServices"/> work: adding a service is
/// one row here plus the facade property, with no change to <see cref="IPluginHost"/>.
/// Capability filtering goes through <see cref="PluginCapabilityPolicy"/>, so a service whose
/// capability the plugin never declared is simply absent from the container.
/// </summary>
internal static class PluginServiceBindings
{
    internal static readonly (Type Service, Func<PluginHostFacade, object?> Get, string? Capability)[] All =
    [
        (typeof(IThemeService), facade => facade.Theme, PluginCapabilities.ThemeRead),
        (typeof(IStorageService), facade => facade.Storage, PluginCapabilities.StorageWrite),
        (typeof(ISystemService), facade => facade.System, null),
        (typeof(ILauncherEvents), facade => facade.Events, null),
        (typeof(IRankBadgeService), facade => facade.Badges, null),
        (typeof(IFilePickerService), facade => facade.Files, null),
        (typeof(IPluginBus), facade => facade.Bus, null),
        (typeof(IHostWindowState), facade => facade.Window, null),
        (typeof(IPluginAccount), facade => facade.Account, null),
        (typeof(IHttpAccess), facade => facade.Http, null),
        // 核心接口（v8）也是一项「服务」：同一个 facade 同时满足两代接口，
        // v6/v7 插件拿 IPluginHost 全成员，v8 插件拿这个干净的核心。
        (typeof(IPluginHostV8), facade => facade, null),
    ];

    /// <summary>Resolves <paramref name="service"/> for <paramref name="facade"/>, or null when unavailable.</summary>
    internal static object? Resolve(Type service, PluginHostFacade facade)
    {
        foreach (var binding in All)
        {
            if (binding.Service != service)
                continue;

            if (binding.Capability is { } capability
                && !PluginCapabilityPolicy.Decide(facade.Manifest, capability, facade.OwnerGrants))
            {
                return null;
            }

            try
            {
                return binding.Get(facade);
            }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException)
            {
                // A service that cannot be built right now (window not ready, account not
                // attached) behaves like an absent service rather than taking the plugin down.
                return null;
            }
        }
        return null;
    }
}

/// <summary>Per-plugin view over <see cref="PluginServiceBindings"/>.</summary>
internal sealed class PluginServicesHandle(PluginHostFacade facade) : IPluginServices
{
    public T? TryGet<T>() where T : class => PluginServiceBindings.Resolve(typeof(T), facade) as T;

    public T Get<T>() where T : class =>
        TryGet<T>() ?? throw new InvalidOperationException(
            $"{typeof(T).Name} 不可用：宿主没有提供这个服务，或插件没有声明对应能力");

    public bool Has<T>() where T : class => TryGet<T>() is not null;
}
