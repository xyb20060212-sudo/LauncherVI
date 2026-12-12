using System.Net;
using System.Security.Cryptography;
using LauncherVI;

string workspace = Path.GetFullPath(Environment.CurrentDirectory);
while (!File.Exists(Path.Combine(workspace, "LauncherVI.csproj")))
{
    var parent = Directory.GetParent(workspace) ?? throw new InvalidOperationException("Launch checks from the launcher project workspace.");
    workspace = parent.FullName;
}
int passed = 0;
void Check(bool condition, string name)
{
    if (!condition) throw new InvalidOperationException("FAIL: " + name);
    passed++;
    Console.WriteLine("PASS: " + name);
}

string data = Path.Combine(Path.GetTempPath(), $"connection-check-{Guid.NewGuid():N}");
Environment.SetEnvironmentVariable("LAUNCHER_VI_DATA", data);
Environment.SetEnvironmentVariable("LAUNCHER_CONNECTION_DIR", null);
var defaults = LauncherConnectionSettings.Defaults;
Check(defaults.ManualSource == LauncherConnectionSource.GitHub && defaults.AutomaticSource &&
      defaults.ProxyMode == LauncherProxyMode.System && defaults.ProxyDownloads && !defaults.ProxyWebsite,
    "Defaults enable automatic route selection and system proxy for downloads while keeping website direct");
Check(defaults.ProxyFor(LauncherNetworkScope.Download) == (LauncherProxyMode.System, null) &&
      defaults.ProxyFor(LauncherNetworkScope.PublicWebsite) == (LauncherProxyMode.Disabled, null),
    "Default system proxy applies to downloads while keeping public website direct");
Check((defaults with { ProxyMode = LauncherProxyMode.Disabled }).ProxyFor(LauncherNetworkScope.Download) == (LauncherProxyMode.Disabled, null),
    "Proxy disabled forces a direct download route");
var system = defaults with { ProxyMode = LauncherProxyMode.System, ProxyDownloads = false, ProxyWebsite = true };
Check(system.ProxyFor(LauncherNetworkScope.PublicWebsite).Mode == LauncherProxyMode.System &&
      system.ProxyFor(LauncherNetworkScope.Download).Mode == LauncherProxyMode.Disabled, "System proxy applies only to explicitly enabled scopes");
var custom = defaults with { ProxyMode = LauncherProxyMode.Custom, ProxyDownloads = false, ProxyWebsite = true,
    ProxyProtocol = LauncherProxyProtocol.Socks5, ProxyHost = "[::1]", ProxyPort = 1080 };
var customWebsite = custom.ProxyFor(LauncherNetworkScope.PublicWebsite);
Check(customWebsite.Mode == LauncherProxyMode.Custom && customWebsite.Address?.Scheme == "socks5" && customWebsite.Address.Host == "[::1]" && customWebsite.Address.Port == 1080 &&
      custom.ProxyFor(LauncherNetworkScope.Download).Mode == LauncherProxyMode.Disabled, "Custom SOCKS5 proxy and independent effective switches");
Check(LauncherConnectionSettings.TryNormalizeHost("  EXAMPLE.org ", out var host) && host == "example.org", "Normalize DNS hosts");
Check(!LauncherConnectionSettings.TryNormalizeHost("user:pass@example.org", out _) &&
      !LauncherConnectionSettings.TryNormalizeHost("https://example.org", out _) &&
      !LauncherConnectionSettings.TryNormalizeHost("2001:db8::1%eth0", out _), "Reject URL, credential and scoped-IPv6 proxy host injection");
Check(LauncherConnectionSettings.TryParsePort("65535", out int maximum) && maximum == 65535 &&
      !LauncherConnectionSettings.TryParsePort("65536", out _) && !LauncherConnectionSettings.TryParsePort("7890/path", out _), "Validate proxy ports strictly");

string repo = "YunxiRamito/GTA6PC-PortTracker";
string revision = "00fac86450620e7fbe2e37e761c78e0bde661602";
Check(LauncherConnectionRoutes.All.Count == 5 && LauncherConnectionRoutes.All[0].ProbeUri.AbsoluteUri ==
      $"https://raw.githubusercontent.com/{repo}/{revision}/package.json" &&
      LauncherConnectionRoutes.All[1].ProbeUri.AbsoluteUri == $"https://ghproxy.net/https://raw.githubusercontent.com/{repo}/{revision}/package.json" &&
      LauncherConnectionRoutes.All[2].ProbeUri.Host == "gh-proxy.com" &&
      LauncherConnectionRoutes.All[3].ProbeUri.Host == "ghfast.top" &&
      LauncherConnectionRoutes.All[4].ProbeUri.AbsoluteUri == $"https://cdn.jsdelivr.net/gh/{repo}@{revision}/package.json" &&
      LauncherConnectionRoutes.All.All(route => route.ProbeUri.AbsolutePath.EndsWith("package.json", StringComparison.Ordinal)),
    "Five source probes are limited to the pinned public JSON fixture");

byte[] fixture = { 10, 20, 30, 40, 50, 60 };
byte[] digest = SHA256.HashData(fixture);
var routes = new[]
{
    new LauncherConnectionRoute(LauncherConnectionSource.GitHub, "direct", new Uri("https://fixture.test/direct")),
    new LauncherConnectionRoute(LauncherConnectionSource.GhproxyNet, "mirror", new Uri("https://fixture.test/mirror")),
    new LauncherConnectionRoute(LauncherConnectionSource.GhProxyCom, "bad hash", new Uri("https://fixture.test/bad-hash")),
    new LauncherConnectionRoute(LauncherConnectionSource.Ghfast, "redirect", new Uri("https://fixture.test/redirect")),
    new LauncherConnectionRoute(LauncherConnectionSource.JsDelivr, "slow", new Uri("https://fixture.test/slow")),
};
using var fakeHttp = new HttpClient(new FixtureHandler(fixture), disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
var samples = await LauncherConnectionRoutes.ProbeAsync(fakeHttp, routes, fixture.Length, digest, TimeSpan.FromMilliseconds(140), CancellationToken.None);
Check(samples[LauncherConnectionSource.GitHub].State == LauncherProbeState.Reachable &&
      samples[LauncherConnectionSource.GhproxyNet].State == LauncherProbeState.Reachable, "Validate response bytes rather than accepting HTTP success alone");
Check(samples[LauncherConnectionSource.GhProxyCom].State == LauncherProbeState.Unavailable &&
      samples[LauncherConnectionSource.Ghfast].State == LauncherProbeState.Unavailable, "Reject mismatched bodies and redirects");
Check(samples[LauncherConnectionSource.JsDelivr].State == LauncherProbeState.TimedOut, "Bound source latency probes with a shared timeout");
var onlyReachable = LauncherConnectionRoutes.Select(defaults with { AutomaticSource = true }, samples);
Check(onlyReachable is LauncherConnectionSource.GitHub or LauncherConnectionSource.GhproxyNet, "Automatic routing only considers validated reachable results");
Check(LauncherConnectionRoutes.Select(defaults with { AutomaticSource = false, ManualSource = LauncherConnectionSource.JsDelivr }, samples) == LauncherConnectionSource.JsDelivr,
    "Manual source remains selected when automatic mode is disabled");

using var canceled = new CancellationTokenSource();
canceled.Cancel();
bool cancellationRespected = false;
try { await LauncherConnectionRoutes.ProbeAsync(fakeHttp, routes, fixture.Length, digest, TimeSpan.FromSeconds(1), canceled.Token); }
catch (OperationCanceledException) { cancellationRespected = true; }
Check(cancellationRespected, "Honor cancellation without publishing a stale probe result");

static bool Accept(HttpMethod method, string url, bool cookie = false, bool auth = false)
{
    using var request = new HttpRequestMessage(method, new Uri(url));
    if (cookie) request.Headers.TryAddWithoutValidation("Cookie", "session=not-forwarded");
    if (auth) request.Headers.Authorization = new("Bearer", "fixture");
    return LauncherConnectionHttp.IsPublicWebsiteRequest(request);
}
Check(Accept(HttpMethod.Get, "https://vi.ramirinko.top/api/content?lang=zh-CN") &&
      Accept(HttpMethod.Get, "https://launcher.vi.ramirinko.top/api/launcher/config") &&
      Accept(HttpMethod.Post, "https://vi.ramirinko.top/api/traffic"), "Permit only anonymous allowlisted website content/config/count requests");
Check(!Accept(HttpMethod.Get, "https://evil.example/api/content") &&
      !Accept(HttpMethod.Get, "https://console.vi.ramirinko.top/api/launcher/auth/token") &&
      !Accept(HttpMethod.Get, "https://vi.ramirinko.top/admin/#/profile") &&
      !Accept(HttpMethod.Post, "https://vi.ramirinko.top/api/account/save") &&
      !Accept(HttpMethod.Post, "https://vi.ramirinko.top/api/traffic?scope=combined") &&
      !Accept(HttpMethod.Get, "https://vi.ramirinko.top/api/content", cookie: true) &&
      !Accept(HttpMethod.Get, "https://vi.ramirinko.top/api/content", auth: true), "Deny auth, admin, arbitrary origins, state-changing methods, cookies and bearer credentials from the public proxy path");

string tempPath = Path.Combine(workspace, ".build-state", "connection-smoke-fixture", Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(tempPath);
try
{
    Directory.CreateDirectory(data);
    string migrated = Path.Combine(data, "connection.json");
    File.WriteAllText(migrated, "{}");
    var migratedSettings = custom with { ProxyPort = 8123 };
    Check(LauncherConnectionFile.Save(migratedSettings) && LauncherConnectionFile.Load() == migratedSettings.Normalize(),
        "A migrated configuration remains writable and survives reload");
    string backup = migrated + ".bak";
    Check(File.ReadAllText(backup) == "{}", "Saving retains the previous live settings");
    string previous = File.ReadAllText(migrated);
    File.Move(migrated, backup, overwrite: true);
    Check(LauncherConnectionFile.Load() == migratedSettings.Normalize(), "Missing live file falls back to backup");
    var recovered = migratedSettings with { ProxyPort = 8124 };
    Check(LauncherConnectionFile.Save(recovered) && File.Exists(migrated) &&
        LauncherConnectionFile.Load() == recovered.Normalize() && File.ReadAllText(backup) == previous,
        "Saving after fallback recreates the live file without overwriting the backup");
    string current = File.ReadAllText(migrated);
    Environment.SetEnvironmentVariable("LAUNCHER_CONNECTION_DIR", tempPath);
    var stored = custom with { ProxyPort = 3128, AutomaticSource = true };
    Check(LauncherConnectionFile.Save(stored) && LauncherConnectionFile.Load() == stored.Normalize(),
        "Round-trip persisted proxy, independent scopes and route selection");
    Check(File.ReadAllText(migrated) == current && File.ReadAllText(backup) == previous,
        "Override leaves migrated settings and their backup untouched");
}
finally
{
    Environment.SetEnvironmentVariable("LAUNCHER_CONNECTION_DIR", null);
    string root = Path.GetFullPath(Path.Combine(workspace, ".build-state", "connection-smoke-fixture"));
    string target = Path.GetFullPath(tempPath);
    if (!target.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException("Refusing to clean up outside the connection smoke fixture directory.");
    Directory.Delete(target, recursive: true);
    if (Directory.Exists(data)) Directory.Delete(data, recursive: true);
}

Console.WriteLine($"CONNECTION SMOKE: {passed} passed, 0 failed.");

sealed class FixtureHandler(byte[] fixture) : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        return request.RequestUri!.AbsolutePath switch
        {
            "/direct" or "/mirror" => new(HttpStatusCode.OK) { Content = new ByteArrayContent(fixture) },
            "/bad-hash" => new(HttpStatusCode.OK) { Content = new ByteArrayContent("not the fixture"u8.ToArray()) },
            "/redirect" => new(HttpStatusCode.Redirect) { Headers = { Location = new Uri("https://fixture.test/direct") } },
            "/slow" => await SlowAsync(cancellationToken),
            _ => new(HttpStatusCode.NotFound),
        };
    }

    private static async Task<HttpResponseMessage> SlowAsync(CancellationToken cancellation)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellation);
        return new(HttpStatusCode.OK);
    }
}
