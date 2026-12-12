using System.Globalization;
using System.IO;
using System.Net.Http.Headers;
using System.Text.Json;
using LauncherVI.Engine;
using Microsoft.VisualBasic;

namespace LauncherVI;

public sealed record LauncherDashboardCardOptions(
    bool ShowProjectProgress,
    bool ShowNewsTimeline,
    bool ShowEngineeringArchive)
{
    public static LauncherDashboardCardOptions Defaults { get; } = new(false, false, false);
    public bool AnyEnabled => ShowProjectProgress || ShowNewsTimeline || ShowEngineeringArchive;
}

public sealed class LauncherDashboardCardsChangedEventArgs : EventArgs
{
    public LauncherDashboardCardOptions Options { get; }
    public bool Saved { get; }

    public LauncherDashboardCardsChangedEventArgs(LauncherDashboardCardOptions options, bool saved)
    {
        Options = options;
        Saved = saved;
    }
}

internal sealed record LauncherDashboardEvent(string Title, string? Date, string? Url = null);

internal sealed record LauncherDashboardProject(string Repository, string Title, string? Progress, string? Status);

internal sealed record LauncherDashboardCardsSnapshot(
    bool IsStale,
    decimal? ProgressScore,
    string? FurthestMilestone,
    int? RankedCount,
    IReadOnlyList<LauncherDashboardEvent> Timeline,
    int? ProjectCount,
    int? ActiveThisWeek,
    IReadOnlyList<LauncherDashboardProject> Projects);

internal static class LauncherDashboardCardsPreferences
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private sealed record StoredOptions(bool? ShowProjectProgress, bool? ShowNewsTimeline, bool? ShowEngineeringArchive);

    internal static LauncherDashboardCardOptions Load(string? path = null)
    {
        try
        {
            using var file = File.OpenRead(path ?? FilePath());
            if (file.Length > 2048 || JsonSerializer.Deserialize<StoredOptions>(file, Json) is not { } stored)
                return LauncherDashboardCardOptions.Defaults;
            return new LauncherDashboardCardOptions(stored.ShowProjectProgress ?? false,
                stored.ShowNewsTimeline ?? false, stored.ShowEngineeringArchive ?? false);
        }
        catch (Exception error) when (IsPathError(error) || error is JsonException)
        {
            return LauncherDashboardCardOptions.Defaults;
        }
    }

    internal static bool Save(LauncherDashboardCardOptions options, string? path = null)
    {
        string? temporaryPath = null;
        try
        {
            var targetPath = path ?? FilePath();
            if (path is null)
                LauncherSettingsPaths.RollBeforeWrite("dashboard-cards.json");
            Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
            temporaryPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";
            using (var file = new FileStream(temporaryPath, FileMode.CreateNew))
                JsonSerializer.Serialize(file, new StoredOptions(options.ShowProjectProgress,
                    options.ShowNewsTimeline, options.ShowEngineeringArchive), Json);
            File.Move(temporaryPath, targetPath, overwrite: true);
            temporaryPath = null;
            return true;
        }
        catch (Exception error) when (IsPathError(error))
        {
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

    private static string FilePath()
    {
        // Keep the card switches with the rest of the launcher's own files. They used to
        // sit under %LocalAppData%\Ramirinko, so an isolated run (LAUNCHER_VI_DATA) or a
        // relocated data folder forgot them on the next start.
        string dataDir = LauncherPaths.DataDir;
        if (string.IsNullOrWhiteSpace(dataDir) || !Path.IsPathFullyQualified(dataDir))
            throw new IOException("The launcher data directory is unavailable.");
        // 旧位置的 dashboard-cards.json 由 SettingsLayoutMigrator 统一搬（带状态文件与留档），
        // 这里不再各写一份「copy if absent」。
        return Path.Combine(dataDir, "dashboard-cards.json");
    }

    private static bool IsPathError(Exception error) => error is IOException or UnauthorizedAccessException
        or ArgumentException or NotSupportedException or System.Security.SecurityException;
}

/// <summary>
/// Decides whether the "网站数据可能已过期" badge is warranted.
/// The site's own <c>stale</c> flag is not that answer: it flips while the GitHub
/// counters wait for the next rate-limited refresh, and the payload's own
/// <c>warning</c> keeps saying that news and descriptions are current. Only the age of
/// the document — its <c>generatedAt</c> — is evidence that what the cards show is old.
/// </summary>
internal static class LauncherDashboardFreshness
{
    internal static TimeSpan Ttl => TimeSpan.FromMinutes(
        Math.Max(5, LauncherSettingsStore.Current.Cloud.ManifestTtlMinutes));

    internal static bool IsStale(string? generatedAt)
    {
        if (string.IsNullOrWhiteSpace(generatedAt) ||
            !DateTime.TryParse(generatedAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var generated))
            return true;
        return DateTime.UtcNow - generated.ToUniversalTime() >= Ttl;
    }
}

internal static class LauncherDashboardCardsClient
{
    private const int MaximumPayloadBytes = 1_048_576;

    // The cards are drawn behind the shell, so a slow first request may wait longer
    // than the old 8s budget instead of being replaced by the offline archive.
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);

    internal static async Task<LauncherDashboardCardsSnapshot> FetchAsync(string language, CancellationToken cancellation)
    {
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        attempt.CancelAfter(RequestTimeout);
        var origin = LauncherData.ServiceOrigin("LAUNCHER_SITE_ORIGIN", "https://vi.ramirinko.top");
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(origin, "/api/dashboard"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        var data = await LauncherData.RequestAsync(request, MaximumPayloadBytes, attempt.Token).ConfigureAwait(false);
        using var document = JsonDocument.Parse(data, new JsonDocumentOptions { MaxDepth = 32 });
        return Parse(document.RootElement, language);
    }

    internal static LauncherDashboardCardsSnapshot Parse(JsonElement root, string language)
    {
        if (root.ValueKind != JsonValueKind.Object)
            return Empty;

        var progress = TryProperty(root, "progress", out var progressValue) && progressValue.ValueKind == JsonValueKind.Object
            ? progressValue : default;
        decimal? score = TryNumber(progress, "score", out var parsedScore) && parsedScore is >= 0 and <= 100
            ? parsedScore : null;
        var stage = ReadString(progress, "furthestMilestoneLabel", language);
        if (string.IsNullOrWhiteSpace(stage))
            stage = ReadString(progress, "leaderReachedLabel", language);
        int? rankedCount = TryInt(progress, "rankedCount", out var parsedRankedCount) && parsedRankedCount <= 100_000
            ? parsedRankedCount : null;

        var stats = TryProperty(root, "stats", out var statsValue) && statsValue.ValueKind == JsonValueKind.Object
            ? statsValue : default;
        int? projectCount = TryInt(stats, "total", out var parsedProjectCount) && parsedProjectCount <= 100_000
            ? parsedProjectCount : null;
        if (projectCount is null && TryProperty(root, "projects", out var projects) && projects.ValueKind == JsonValueKind.Array)
            projectCount = Math.Min(projects.GetArrayLength(), 100_000);
        int? activeThisWeek = TryInt(stats, "activeWeek", out var parsedActive) && parsedActive <= 100_000 &&
            (projectCount is null || parsedActive <= projectCount.Value) ? parsedActive : null;

        bool isStale = LauncherDashboardFreshness.IsStale(ReadString(root, "generatedAt", language));
        var timeline = ReadTimeline(root, language);
        var projectsList = ReadProjects(root, language);
        return new LauncherDashboardCardsSnapshot(isStale, score, EmptyToNull(stage), rankedCount,
            timeline, projectCount, activeThisWeek, projectsList);
    }

    private static IReadOnlyList<LauncherDashboardEvent> ReadTimeline(JsonElement root, string language)
    {
        if (!TryProperty(root, "timeline", out var timeline) || timeline.ValueKind != JsonValueKind.Array)
            return Array.Empty<LauncherDashboardEvent>();

        var entries = new List<LauncherDashboardEvent>();
        foreach (var entry in timeline.EnumerateArray().Take(400))
        {
            if (entry.ValueKind != JsonValueKind.Object)
                continue;
            var title = EmptyToNull(ReadString(entry, "title", language));
            if (title is null)
                continue;
            var rawDate = EmptyToNull(ReadString(entry, "date", language));
            var rawUrl = EmptyToNull(ReadString(entry, "url", language));
            entries.Add(new LauncherDashboardEvent(BoundText(title, 500),
                rawDate is null ? null : BoundText(rawDate, 80),
                rawUrl is null ? null : BoundText(rawUrl, 500)));
        }
        return entries;
    }

    private static IReadOnlyList<LauncherDashboardProject> ReadProjects(JsonElement root, string language)
    {
        var entries = new List<LauncherDashboardProject>();
        AddProjects(root, "projects", language, entries, 500);
        AddProjects(root, "privateRepositories", language, entries, 500 - entries.Count);
        return entries;
    }

    private static void AddProjects(JsonElement root, string property, string language,
        List<LauncherDashboardProject> entries, int limit)
    {
        if (limit <= 0 || !TryProperty(root, property, out var projects) || projects.ValueKind != JsonValueKind.Array)
            return;

        foreach (var project in projects.EnumerateArray().Take(limit))
        {
            if (project.ValueKind != JsonValueKind.Object)
                continue;
            var title = EmptyToNull(ReadString(project, "title", language));
            var repository = EmptyToNull(ReadString(project, "repo", language)) ??
                EmptyToNull(ReadString(project, "slug", language)) ??
                EmptyToNull(ReadString(project, "id", language)) ?? title;
            if (repository is null)
                continue;
            title ??= repository;
            var progress = EmptyToNull(ReadString(project, "progress", language)) ??
                EmptyToNull(ReadString(project, "summary", language));
            var status = EmptyToNull(ReadString(project, "statusLabel", language));
            entries.Add(new LauncherDashboardProject(BoundText(repository, 180), BoundText(title, 300),
                progress is null ? null : BoundText(progress, 400), status is null ? null : BoundText(status, 80)));
        }
    }

    private static string BoundText(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..(maxLength - 1)].TrimEnd() + "…";

    private static string? ReadString(JsonElement element, string property, string language)
    {
        if (TryProperty(element, "translations", out var translations) && translations.ValueKind == JsonValueKind.Object)
        {
            var languageKeys = language switch
            {
                "zh-Hant" => new[] { "zh-Hant", "zh-TW", "zh-CN" },
                "en" => new[] { "en", "zh-CN" },
                "ja" => new[] { "ja", "zh-CN" },
                _ => new[] { "zh-CN" }
            };
            foreach (var key in languageKeys)
            {
                if (TryProperty(translations, key, out var localized) && localized.ValueKind == JsonValueKind.Object &&
                    TryProperty(localized, property, out var translated) && translated.ValueKind == JsonValueKind.String)
                    return TranslateChinese(translated.GetString() ?? string.Empty, language);
            }
        }
        return TryProperty(element, property, out var value) && value.ValueKind == JsonValueKind.String
            ? TranslateChinese(value.GetString() ?? string.Empty, language) : null;
    }

    private static bool TryNumber(JsonElement element, string property, out decimal number)
    {
        number = 0;
        return TryProperty(element, property, out var value) && value.ValueKind == JsonValueKind.Number &&
               value.TryGetDecimal(out number);
    }

    private static bool TryInt(JsonElement element, string property, out int number)
    {
        number = 0;
        return TryProperty(element, property, out var value) && value.ValueKind == JsonValueKind.Number &&
               value.TryGetInt32(out number) && number >= 0;
    }

    private static bool TryProperty(JsonElement element, string property, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
            return element.TryGetProperty(property, out value);
        value = default;
        return false;
    }

    private static string? EmptyToNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string TranslateChinese(string value, string language) => language == "zh-Hant"
        ? Strings.StrConv(value, VbStrConv.TraditionalChinese, 0x0404) ?? value
        : value;

    private static LauncherDashboardCardsSnapshot Empty { get; } = new(false, null, null, null, Array.Empty<LauncherDashboardEvent>(), null, null, Array.Empty<LauncherDashboardProject>());
}
