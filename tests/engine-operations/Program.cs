using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using LauncherVI.Engine;
using Microsoft.Win32.SafeHandles;

bool focused = args.Length == 2 && args[1] == "--downloads-and-saves";
if ((args.Length != 1 && !focused) || !Path.IsPathFullyQualified(args[0]))
    throw new ArgumentException("Pass an absolute temporary test directory on the project drive [--downloads-and-saves].");

// Never clean the caller's directory. Each run owns only this fresh child.
string root = Path.Combine(Path.GetFullPath(args[0]), $"engine-checks-{Guid.NewGuid():N}");
Directory.CreateDirectory(root);
// 在任何 LauncherPaths 访问之前锁定数据目录，保证 launcher-builds.json 等测试写入完全隔离在临时目录内。
Environment.SetEnvironmentVariable("LAUNCHER_VI_DATA", Path.Combine(root, "launcher-data"));
int passed = 0;

// ---- 中断的目录替换恢复 ---------------------------------------------------------
// ReplaceDirectory 是「旧目录改名 .rollback-<guid> → 暂存目录改名进来 → 删备份」。
// 中间断电会留下 <name>.rollback-<guid>，而存档槽的匹配规则只认 <name>：
// 槽位从列表里凭空消失，且没有任何启动期清扫。
void TestInterruptedReplacementRecovery()
{
    string savesRoot = Path.Combine(root, "saves-recover");
    Directory.CreateDirectory(savesRoot);

    // 目标缺失：备份就是唯一的一份数据，必须移回去。
    string slotA = Path.Combine(savesRoot, "slot-a");
    string backupA = slotA + ".rollback-0123456789abcdef";
    Directory.CreateDirectory(backupA);
    File.WriteAllText(Path.Combine(backupA, "save.dat"), "x");
    int recovered = LauncherPaths.RecoverInterruptedReplacements(savesRoot);
    Check(Directory.Exists(slotA) && !Directory.Exists(backupA), "中断的目录替换被恢复成原目录");
    Check(File.Exists(Path.Combine(slotA, "save.dat")), "恢复后的目录带着原数据");
    Check(recovered == 1, "恢复计数为 1");

    // 目标已存在：备份是替换完成后的旧副本，清掉即可。
    string slotB = Path.Combine(savesRoot, "slot-b");
    string backupB = slotB + ".rollback-fedcba9876543210";
    Directory.CreateDirectory(slotB);
    Directory.CreateDirectory(backupB);
    LauncherPaths.RecoverInterruptedReplacements(savesRoot);
    Check(Directory.Exists(slotB) && !Directory.Exists(backupB), "目标已存在时多余备份被清理");

    // 不匹配的目录名不能被误动。
    string unrelated = Path.Combine(savesRoot, "notes.rollback");
    Directory.CreateDirectory(unrelated);
    LauncherPaths.RecoverInterruptedReplacements(savesRoot);
    Check(Directory.Exists(unrelated), "不符合 .rollback-<guid> 形态的目录不动");
}

void TestShaderCleanup()
{
    string cache = Path.Combine(root, "shader-cache");
    string Put(string relative)
    {
        string file = Path.Combine(cache, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, [1, 2, 3]);
        return file;
    }

    Check(LauncherShaderCleanup.Clear(cache, false).Files == 0 && !Directory.Exists(cache),
        "absent shader cache is a no-op");
    string shader = Put("shaders/gpu/abc.bin");
    string library = Put("pipelines/host-pipelines.bin");
    string done = Put("pipelines/warm-done.txt");
    string index = Put("pipelines/known-pipelines.bin");
    string save = Put("saves/slot1");
    string unrelated = Put("notes.txt");
    string other = Put("per-version/another/1/shaders/keep");
    string blob = Put("blobs-gpu/abc.blob");
    string source = Put("shaders/gpu/source.hlsl");
    string note = Put("blobs-gpu/notes.txt");
    string manifest = Put("warm-manifest-v1.bin");
    string drawn = Put("drawn-pipelines.txt");
    bool Rejected(string path, params string[] protect)
    {
        try { LauncherShaderCleanup.Clear(path, false, protect); }
        catch (InvalidOperationException) { return true; }
        return false;
    }
    Check(Rejected(cache, Path.GetDirectoryName(save)!) && File.Exists(shader), "reject protected folders before cleanup");
    Check(Rejected(Path.Combine(cache, "shaders", "..")) && File.Exists(shader), "reject parent traversal before cleanup");
    var normal = LauncherShaderCleanup.Clear(cache, false);
    Check(normal is { Files: 3, Bytes: 9, Failed: 0 } && !File.Exists(shader) && !File.Exists(library) && !File.Exists(done),
        "clear translated shaders and generated pipelines");
    Check(new[] { index, save, unrelated, other, blob, manifest, drawn }.All(File.Exists),
        "preserve pipeline inputs, other caches and unrelated files");
    Check(LauncherShaderCleanup.Clear(cache, false).Files == 0, "repeat shader cleanup is harmless");
    Check(LauncherShaderCleanup.Clear(cache, true).Files == 2 && !File.Exists(blob) && !File.Exists(manifest) && File.Exists(drawn),
        "clear Larp blobs and manifest but retain input lists");
    Check(File.Exists(note) && File.Exists(source), "keep notes and shader source inside cache directories");
    if (OperatingSystem.IsWindows())
    {
        string locked = Put("shaders/locked.bin");
        using var handle = File.Open(locked, FileMode.Open, FileAccess.Read, FileShare.None);
        Check(LauncherShaderCleanup.Clear(cache, false).Failed > 0 && File.Exists(locked),
            "report locked cache files instead of claiming success");
    }
}

void Check(bool condition, string name)
{
    if (!condition)
        throw new InvalidOperationException("FAIL: " + name);
    passed += 1;
    Console.WriteLine("PASS: " + name);
}

try
{
    TestShaderCleanup();
    string download = Path.Combine(root, "optional.zip");
    await ServeDownloadAsync(async url =>
    {
        try
        {
            // The same timeout covers the initial loopback handshake and the body.
            // Leave headroom for cold startup before the fixture stalls after two bytes.
            await LauncherNet.DownloadAsync(url, download, 100, null, CancellationToken.None,
                idleTimeout: TimeSpan.FromSeconds(4));
            throw new InvalidOperationException("The stalled download completed.");
        }
        catch (IOException)
        {
            Check(!File.Exists(download) && File.Exists(download + ".part") &&
                await File.ReadAllTextAsync(download + ".part") == "ab",
                "stalled downloads keep the received bytes without publishing an incomplete archive");
        }
    }, "HTTP/1.1 200 OK\r\nContent-Length: 4\r\n\r\nab", stall: true);
    await ServeDownloadAsync(async url =>
    {
        await LauncherNet.DownloadAsync(url, download, 100, null, CancellationToken.None,
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData("abcd"u8)),
            idleTimeout: TimeSpan.FromSeconds(2));
        Check(await File.ReadAllTextAsync(download) == "abcd" && !File.Exists(download + ".part"),
            "the next mirror resumes the partial archive and verifies it before publishing");
    }, "HTTP/1.1 206 Partial Content\r\nContent-Range: bytes 2-3/4\r\nContent-Length: 2\r\n\r\ncd", expectedRange: "Range: bytes=2-");

    File.Move(download, download + ".part");
    await ServeDownloadAsync(async url =>
    {
        await LauncherNet.DownloadAsync(url, download, 100, null, CancellationToken.None,
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData("abcd"u8)),
            idleTimeout: TimeSpan.FromSeconds(2));
        Check(await File.ReadAllTextAsync(download) == "abcd" && !File.Exists(download + ".part"),
            "HTTP 416 recovers a completed partial only after its hash matches");
    }, "HTTP/1.1 416 Range Not Satisfiable\r\nContent-Range: bytes */4\r\nContent-Length: 0\r\n\r\n", expectedRange: "Range: bytes=4-");

    const string repo = "TrustNo1/Darner";
    const string oldSlot = "SARC0001~1111111111111111";
    const string chosenSlot = "SARC0015~f3ad35e1a05a7da0";
    string sourceSaves = Path.Combine(root, "imported");
    string gameSaves = Path.Combine(root, "runtime");
    string archiveSaves = Path.Combine(root, "save-archive");
    string runtimeFile = SaveFixture(gameSaves, chosenSlot, "old runtime save");
    SaveFixture(sourceSaves, oldSlot, "previous selection");
    SaveFixture(archiveSaves, chosenSlot, "new save");
    string saveArchive = Path.Combine(root, "save.zip");
    ZipFile.CreateFromDirectory(archiveSaves, saveArchive);
    var settings = new LauncherSettings();
    settings.Saves.BackupDir = Path.Combine(root, "save-backups");
    var import = await LauncherSaves.ImportArchiveAsync(settings, saveArchive, sourceSaves, null, CancellationToken.None);
    Check(import.Ok && import.Slots.Select(slot => slot.Id).SequenceEqual([chosenSlot]),
        "import returns the slots written from the archive, excluding the previous selection");

    settings.Saves.ActiveSlots[repo] = chosenSlot;
    settings.Saves.PendingSlotSources[repo] = sourceSaves;
    var applied = LauncherSaves.ApplyPendingSlot(settings, repo, gameSaves, () => true);
    Check(applied is { Ok: true } && File.ReadAllText(runtimeFile) == "new save" &&
          Directory.EnumerateFiles(settings.Saves.BackupDir, "*before-activate.zip").Any(),
        "next launch backs up the old game save and applies the selected imported data even when the slot IDs match");

    File.WriteAllText(runtimeFile, "game progressed");
    Check(LauncherSaves.ApplyPendingSlot(settings, repo, gameSaves, () => true) is null &&
          File.ReadAllText(runtimeFile) == "game progressed",
        "later launches do not copy the imported snapshot over progress written by the game");

    // 单槽位导出与全量导出计数校验
    string exportSource = Path.Combine(root, "saves-export-src");
    string slot0 = "SARC0000~0123456789abcdef";
    string slot1 = "SARC0001~fedcba9876543210";
    SaveFixture(exportSource, slot0, "slot-zero");
    SaveFixture(exportSource, slot1, "slot-one");
    string playerDir = Path.Combine(exportSource, "0009000000000001", "test-user", "Player~0011223344556677", "v1");
    Directory.CreateDirectory(playerDir);
    File.WriteAllText(Path.Combine(playerDir, "0"), "profile-blob");

    string allZip = Path.Combine(root, "all-saves.zip");
    var allExport = LauncherSaves.Export(settings, exportSource, allZip);
    Check(allExport.Ok && allExport.Imported == 2 && File.Exists(allZip),
        "full save export reports exact slot count");

    string oneZip = Path.Combine(root, "single-slot.zip");
    var singleExport = LauncherSaves.Export(settings, exportSource, oneZip, [slot1]);
    Check(singleExport.Ok && singleExport.Imported == 1 && File.Exists(oneZip),
        "single-slot save export succeeds with Imported == 1");

    string importTarget = Path.Combine(root, "saves-export-dst");
    Directory.CreateDirectory(importTarget);
    var reimport = await LauncherSaves.ImportArchiveAsync(settings, oneZip, importTarget, null, CancellationToken.None);
    Check(reimport.Ok && reimport.Slots.Count == 1
        && string.Equals(reimport.Slots[0].Id, slot1, StringComparison.OrdinalIgnoreCase)
        && File.Exists(Path.Combine(importTarget, "0009000000000001", "test-user", "Player~0011223344556677", "v1", "0")),
        "single-slot exported zip restores the selected slot and sibling player container");

    // *_DATA_DIR 直接数据目录（larp / mandy / ReVIctory / foxhound / jaxe）解析、发现与同步
    string larpDataRoot = Path.Combine(root, "larp-data");
    string larpDirectSaves = Path.Combine(larpDataRoot, "7952987A", "saves");
    string traditionalSaves = Path.Combine(larpDataRoot, "data", "7952987A", "saves");
    Directory.CreateDirectory(traditionalSaves);
    var larpEnv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["LARP_DATA_DIR"] = larpDataRoot,
        ["LARP_HOME"] = larpDataRoot,
    };
    string resolvedLarpRuntime = LauncherSaves.ResolveRuntimeSavesDir(larpEnv, larpDataRoot);
    Check(string.Equals(resolvedLarpRuntime, larpDirectSaves, StringComparison.OrdinalIgnoreCase),
        "ResolveRuntimeSavesDir uses <LARP_DATA_DIR>/<titleId>/saves instead of data/<titleId>/saves");

    var mandyEnv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["LEONIDA_HOME"] = larpDataRoot,
        ["LEONIDA_DATA_DIR"] = larpDataRoot,
    };
    Check(string.Equals(LauncherSaves.ResolveRuntimeSavesDir(mandyEnv, larpDataRoot), larpDirectSaves, StringComparison.OrdinalIgnoreCase),
        "ResolveRuntimeSavesDir honors LEONIDA_DATA_DIR over LEONIDA_HOME for ProjectLeonida/mandy");

    var jaxeEnv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["JAXE_HOME"] = larpDataRoot,
        ["JAXE_DATA_DIR"] = Path.Combine(larpDataRoot, "data"),
    };
    Check(string.Equals(LauncherSaves.ResolveRuntimeSavesDir(jaxeEnv, larpDataRoot), traditionalSaves, StringComparison.OrdinalIgnoreCase),
        "ResolveRuntimeSavesDir resolves <dataDir>/data *_DATA_DIR to <dataDir>/data/<titleId>/saves");

    var darnerEnv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["DARNER_HOME"] = larpDataRoot,
    };
    string resolvedDarnerRuntime = LauncherSaves.ResolveRuntimeSavesDir(darnerEnv, larpDataRoot);
    Check(string.Equals(resolvedDarnerRuntime, traditionalSaves, StringComparison.OrdinalIgnoreCase),
        "ResolveRuntimeSavesDir keeps <DARNER_HOME>/data/<titleId>/saves for non-larp ports");

    const string larpRepo = "gamingwithhomie/larp";
    settings.Saves.ActiveSlots[larpRepo] = chosenSlot;
    settings.Saves.PendingSlotSources[larpRepo] = sourceSaves;
    var larpApplied = LauncherSaves.ApplyPendingSlot(settings, larpRepo, resolvedLarpRuntime, () => true);
    Check(larpApplied is { Ok: true }
        && LauncherSaves.DescribeDirectRoot(larpDataRoot) is { Slots: 1 } directRoot
        && string.Equals(directRoot.SavesDir, larpDirectSaves, StringComparison.OrdinalIgnoreCase),
        "ApplyPendingSlot syncs selected save into larp direct <titleId>/saves and DescribeDirectRoot discovers it");
    Check(LauncherSaves.UsesDirectDataDir(larpRepo)
        && LauncherSaves.UsesDirectDataDir("iceboerg00/larp-amd")
        && LauncherSaves.UsesDirectDataDir("DelusionalWizard/DelusionFix")
        && LauncherSaves.UsesDirectDataDir("recklessfish/CNF-Larp")
        && LauncherSaves.UsesDirectDataDir("Decbuan/Larp-D")
        && LauncherSaves.UsesDirectDataDir("skuza-oss/vodka")
        && LauncherSaves.UsesDirectDataDir("Androtim/MiniXS")
        && LauncherSaves.UsesDirectDataDir("kodachromez/nerr-kodachrome")
        && LauncherSaves.UsesDirectDataDir("ProjectLeonida/mandy")
        && !LauncherSaves.UsesDirectDataDir("TrustNo1/Darner")
        && !LauncherSaves.UsesDirectDataDir("ReTerryDavis/ReVIctory")
        && !LauncherSaves.UsesDirectDataDir("eikkapine/jaxe"),
        "UsesDirectDataDir matches larp-family (including VODKA, MiniXS, Larp-nerr) and mandy repositories without matching *_HOME or data-subpath ports");

    if (focused)
    {
        Console.WriteLine($"PASS: {passed} engine operation checks (focused)");
        return;
    }

    string port = Path.Combine(root, "ports", "owner_repo");
    string executable = Path.Combine(port, "runtime", "game.exe");
    Directory.CreateDirectory(Path.GetDirectoryName(executable)!);
    await File.WriteAllTextAsync(executable, "inside");
    string outside = Path.Combine(root, "outside.exe");
    await File.WriteAllTextAsync(outside, "outside");

    Check(LauncherPaths.TryResolveFileInside(port, "runtime/game.exe", out var resolved) && resolved == executable,
        "resolve an existing executable beneath its deployment root");
    Check(!LauncherPaths.TryResolveFileInside(port, outside, out _) &&
          !LauncherPaths.TryResolveFileInside(port, "..\\..\\outside.exe", out _),
        "reject absolute and traversal executable paths outside the deployment root");

    string destination = Path.Combine(root, "replace-me");
    string staging = destination + ".staging";
    Directory.CreateDirectory(destination);
    await File.WriteAllTextAsync(Path.Combine(destination, "old.txt"), "old");
    Directory.CreateDirectory(staging);
    await File.WriteAllTextAsync(Path.Combine(staging, "new.txt"), "new");
    LauncherPaths.ReplaceDirectory(staging, destination);
    Check(!File.Exists(Path.Combine(destination, "old.txt")) &&
          await File.ReadAllTextAsync(Path.Combine(destination, "new.txt")) == "new",
        "replace a directory without merging stale files from the previous install");

    string zipPath = Path.Combine(root, "safe.zip");
    using (var file = File.Create(zipPath))
    using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
    {
        using var content = new StreamWriter(zip.CreateEntry("bin/game.exe").Open());
        content.Write("zip payload");
    }
    string zipOutput = Path.Combine(root, "zip-output");
    await LauncherArchive.ExtractAsync(zipPath, zipOutput, null, CancellationToken.None);
    Check(await File.ReadAllTextAsync(Path.Combine(zipOutput, "bin/game.exe")) == "zip payload",
        "extract a valid ZIP through the managed extractor");

    string traversalZip = Path.Combine(root, "traversal.zip");
    using (var file = File.Create(traversalZip))
    using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
    using (var content = new StreamWriter(zip.CreateEntry("../escaped.txt").Open()))
        content.Write("escape");
    bool rejected = false;
    try
    {
        await LauncherArchive.ExtractAsync(traversalZip, Path.Combine(root, "reject-output"), null,
            CancellationToken.None);
    }
    catch (InvalidDataException)
    {
        rejected = true;
    }
    Check(rejected && !File.Exists(Path.Combine(root, "escaped.txt")),
        "reject ZIP traversal before writing outside the extraction root");

    string tarPath = Path.Combine(root, "small.tar.gz");
    await using (var output = File.Create(tarPath))
    await using (var gzip = new GZipStream(output, CompressionLevel.SmallestSize))
    using (var tar = new TarWriter(gzip))
    {
        tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "tar-file.txt")
        {
            DataStream = new MemoryStream("tar payload"u8.ToArray()),
        });
    }
    string tarOutput = Path.Combine(root, "tar-output");
    await LauncherArchive.ExtractAsync(tarPath, tarOutput, null, CancellationToken.None);
    Check(await File.ReadAllTextAsync(Path.Combine(tarOutput, "tar-file.txt")) == "tar payload",
        "extract a valid TAR.GZ through the bounded external extractor");

    foreach (var (ext, expectedKind) in new[]
             {
                 ("saves.zip", "zip"),
                 ("saves.7z", "7z"),
                 ("saves.rar", "rar"),
                 ("saves.tar", "tar"),
                 ("saves.tar.gz", "tar.gz"),
                 ("saves.tgz", "tar.gz"),
                 ("saves.tar.bz2", "tar.bz2"),
                 ("saves.tbz2", "tar.bz2"),
                 ("saves.tar.xz", "tar.xz"),
                 ("saves.txz", "tar.xz"),
                 ("saves.tar.zst", "tar.zst"),
                 ("saves.tzst", "tar.zst"),
                 ("saves.cab", "cab"),
                 ("saves.iso", "iso"),
             })
    {
        Check(LauncherArchive.KindOf(ext) == expectedKind && LauncherArchive.IsExtractable(ext),
            $"recognize mainstream archive format {ext} -> {expectedKind}");
    }

    string sourceDir = Path.Combine(root, "pack-src");
    Directory.CreateDirectory(sourceDir);
    await File.WriteAllTextAsync(Path.Combine(sourceDir, "slot.txt"), "archive payload");
    string tarTool = LauncherProcess.SystemTool("tar.exe") ?? "tar";
    foreach (var (fileName, flag) in new[]
             {
                 ("pack.tar.bz2", "-cjf"),
                 ("pack.tar.xz", "-cJf"),
                 ("pack.tar.zst", "--zstd -cf"),
             })
    {
        string archivePath = Path.Combine(root, fileName);
        var tarArgs = flag.Split(' ', StringSplitOptions.RemoveEmptyEntries).Concat([archivePath, "-C", sourceDir, "slot.txt"]);
        using var pack = System.Diagnostics.Process.Start(LauncherProcess.StartInfo(tarTool, tarArgs));
        if (pack is not null)
        {
            await pack.WaitForExitAsync();
            if (pack.ExitCode == 0)
            {
                string outDir = Path.Combine(root, "out-" + fileName);
                await LauncherArchive.ExtractAsync(archivePath, outDir, null, CancellationToken.None);
                Check(await File.ReadAllTextAsync(Path.Combine(outDir, "slot.txt")) == "archive payload",
                    $"extract {fileName} via LauncherArchive");
            }
        }
    }

    // ---------------------------------------------------------------- 旧布局按版本缓存：识别 / 保留 / 删除边界
    string dataRoot = Path.Combine(root, "data");
    string portsRoot = Path.Combine(dataRoot, "ports");
    string portBody = Path.Combine(portsRoot, "trustno1-darner");
    string[] versions = ["20261129_2", "20261204_3", "20261204_4", "20261207_1"];
    string CacheOf(string version) => Path.Combine(portBody, version, "home", "cache");
    foreach (string version in versions)
    {
        Directory.CreateDirectory(CacheOf(version));
        for (int index = 0; index < 3; index += 1)
            await File.WriteAllBytesAsync(Path.Combine(CacheOf(version), $"shader-{index}.bin"), new byte[4096]);
        // 端口本体与 home 下的其它内容：清理绝不能碰。
        Directory.CreateDirectory(Path.Combine(portBody, version, "payload", "bin"));
        await File.WriteAllTextAsync(Path.Combine(portBody, version, "payload", "bin", "port.exe"), "port");
        await File.WriteAllTextAsync(Path.Combine(portBody, version, "home", "settings.json"), "{}");
    }
    // 假存档 + 数据目录里的设置与日志：清理只删 home\cache，这些都得还在。
    string fakeSave = Path.Combine(dataRoot, "save-backups", "slot-1", "v1", "0");
    Directory.CreateDirectory(Path.GetDirectoryName(fakeSave)!);
    await File.WriteAllTextAsync(fakeSave, "save payload");
    await File.WriteAllTextAsync(Path.Combine(dataRoot, "settings.json"), "{\"schema\":1}");

    var keep = new Dictionary<string, IReadOnlyCollection<string>>(StringComparer.OrdinalIgnoreCase)
    {
        ["trustno1-darner"] = new[] { "20261207_1" },
    };
    var plan = LauncherDataCleanup.Scan(portsRoot, keep);
    Check(plan.HasWork && plan.Count == 3
          && plan.Removable.Select(item => item.Version).OrderBy(value => value, StringComparer.Ordinal)
              .SequenceEqual(["20261129_2", "20261204_3", "20261204_4"])
          && plan.Removable.All(item => item.Bytes == 3 * 4096)
          && plan.RemovableBytes == 3 * 3 * 4096,
        "scan keeps the registered version (and the newest) and lists only the other version caches");
    Check(plan.Kept.Count == 1 && plan.Kept[0].Version == "20261207_1",
        "the registered version is reported as kept with a reason");
    Check(plan.Removable.All(item => item.CacheDir.EndsWith(Path.Combine("home", "cache"), StringComparison.OrdinalIgnoreCase)),
        "every removable path ends with \\ports\\<port>\\<version>\\home\\cache");
    Check(LauncherDataCleanup.Describe(plan).Contains("3 份", StringComparison.Ordinal),
        "the plan summary states how many caches are removable");

    // 保护 1：形状不对的目录（新布局 / 不在 ports 下）一份都不能列进来。
    string newLayout = Path.Combine(portBody, "home", "cache");
    Directory.CreateDirectory(newLayout);
    string outsidePorts = Path.Combine(root, "not-ports", "port", "20260101_1", "home", "cache");
    Directory.CreateDirectory(outsidePorts);
    var shapePlan = LauncherDataCleanup.Scan(portsRoot, keep);
    Check(!shapePlan.Removable.Any(item => item.CacheDir == newLayout || item.CacheDir == outsidePorts),
        "the new per-port layout and anything outside <ports> is never a cleanup candidate");
    Check(!LauncherDataCleanup.TryParseVersionCachePath(portsRoot, newLayout, out _, out _) &&
          !LauncherDataCleanup.TryParseVersionCachePath(portsRoot, outsidePorts, out _, out _) &&
          LauncherDataCleanup.TryParseVersionCachePath(portsRoot, CacheOf("20261129_2"), out var parsedPort, out var parsedVersion)
          && parsedPort == "trustno1-darner" && parsedVersion == "20261129_2",
        "path shape check accepts only <ports>\\<port>\\<version>\\home\\cache");

    // 保护 2：登记版本与"最新版本"都不能删；计划外的路径也不能删。
    Check(!LauncherDataCleanup.IsSafeToDelete(plan, CacheOf("20261207_1"), "trustno1-darner", "20261207_1", out _),
        "a registered version is refused even when someone hands it to the deleter");
    Check(!LauncherDataCleanup.IsSafeToDelete(plan, Path.Combine(portBody, "20261204_3", "payload"),
            "trustno1-darner", "20261204_3", out _) &&
          !LauncherDataCleanup.IsSafeToDelete(plan, newLayout, "trustno1-darner", "home", out _),
        "the port body and the new layout are refused by the delete guard");

    var outcome = LauncherDataCleanup.Run(plan);
    Check(outcome.Deleted == 3 && outcome.Failed == 0 && outcome.FreedBytes == 9 * 4096,
        "cleanup deletes exactly the three stale caches and reports the freed bytes");
    Check(versions.Where(version => version != "20261207_1").All(version => !Directory.Exists(CacheOf(version)))
          && Directory.Exists(CacheOf("20261207_1")),
        "stale home\\cache folders are gone while the registered version's cache survives");
    Check(File.Exists(Path.Combine(portBody, "20261204_3", "payload", "bin", "port.exe"))
          && File.Exists(Path.Combine(portBody, "20261204_3", "home", "settings.json"))
          && File.Exists(fakeSave) && File.Exists(Path.Combine(dataRoot, "settings.json")),
        "the port body, its settings and the save archive are untouched");
    Check(Directory.Exists(Path.Combine(portBody, "20261204_3", "home")),
        "only home\\cache is removed, the home folder itself stays");

    var again = LauncherDataCleanup.Run(plan);
    Check(again.Deleted == 0 && again.Failed == 3,
        "replaying a stale plan deletes nothing (its paths are already gone)");

    var noRegistration = LauncherDataCleanup.Scan(portsRoot, keepVersions: null);
    Check(!noRegistration.Removable.Any(item => item.Version == "20261207_1")
          && noRegistration.Kept.Any(item => item.Version == "20261207_1"),
        "without any registration the newest version is still kept");

    // ------------------------------------------------------------------ extras P0-1 & P0-2（目录 marker + 同分卷硬链接）
    string extrasRoot = Path.Combine(root, "extras-p0");
    string verADir = Path.Combine(extrasRoot, "20261208_1");
    string verBDir = Path.Combine(extrasRoot, "20261208_2");
    string verCDir = Path.Combine(extrasRoot, "20261208_3");
    Directory.CreateDirectory(verADir);
    Directory.CreateDirectory(verBDir);
    Directory.CreateDirectory(verCDir);
    File.WriteAllText(Path.Combine(verADir, "larp.exe"), "v1");
    File.WriteAllText(Path.Combine(verBDir, "larp.exe"), "v2");
    File.WriteAllText(Path.Combine(verCDir, "larp.exe"), "v3");

    // P0-1：旧版装完后 state = done；切到新版时目录里已有 larp.exe（非空），但没有 shader-replace/ 目录。
    // IsSettledState 必须按 marker 判，不能因为目录非空就跳过 extras 安装。
    Check(!RepositoryExtras.MarkerPresent(verBDir, "shader-replace"),
        "a version directory with only larp.exe does not satisfy a directory marker");
    Check(!RepositoryExtras.IsSettledState(RepositoryExtras.DoneState, verBDir, "shader-replace"),
        "IsSettledState returns false on a new version directory even when state=done and larp.exe exists");

    // P0-2：同分卷跨版本硬链接复用 + launcher-builds.json 清单落盘。
    string extrasArchivePath = Path.Combine(extrasRoot, "shaders.zip");
    using (var zip = ZipFile.Open(extrasArchivePath, ZipArchiveMode.Create))
    {
        using (var writer = new StreamWriter(zip.CreateEntry("a.compute.dxil").Open(), Encoding.UTF8))
            writer.Write("shader-payload-a");
        using (var writer = new StreamWriter(zip.CreateEntry("heap-2097152/b.dxil").Open(), Encoding.UTF8))
            writer.Write("shader-payload-b");
    }
    string zipSha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(extrasArchivePath))).ToLowerInvariant();
    foreach (var (ver, dir) in new[] { ("20261208_1", verADir), ("20261208_2", verBDir), ("20261208_3", verCDir) })
    {
        LauncherInstalledBuilds.Record(new InstalledBuild
        {
            Repo = "gamingwithhomie/larp",
            Version = ver,
            BuildId = "universal",
            Directory = dir,
            FileName = "larp.exe",
            SizeBytes = 2,
            Sha256 = "00",
            InstalledAt = "2026-12-08T00:00:00Z",
        });
    }

    var extra = new RepositoryExtra
    {
        Id = "shaders",
        Target = "{installDir}",
        Marker = "shader-replace",
        Source = new RepositoryExtraSource
        {
            Kind = "zip",
            Url = "https://example.invalid/shaders.zip",
            Sha256 = zipSha,
            Entries = [],
            Dir = "shader-replace",
            KeepLayout = true,
        },
    };

    var logsA = new List<string>();
    var outcomeA = RepositoryExtras.ExtractArchive(extra, extra.Source, extrasArchivePath, verADir,
        (line, _) => logsA.Add(line), CancellationToken.None, "gamingwithhomie/larp", "20261208_1", zipSha);
    Check(outcomeA.Ok, "version A extracts extras cleanly");
    Check(RepositoryExtras.IsSettledState(RepositoryExtras.DoneState, verADir, "shader-replace"),
        "IsSettledState becomes true once the shader-replace directory marker exists");
    var recordedA = LauncherInstalledBuilds.Load()
        .FirstOrDefault(item => item.Repo == "gamingwithhomie/larp" && item.Version == "20261208_1");
    Check(recordedA?.Extras is not null
          && recordedA.Extras.TryGetValue("shaders", out var manifestA)
          && manifestA.SourceSha256 == zipSha
          && manifestA.Files.Count == 2,
        "launcher-builds.json records the extracted extras manifest for version A");

    var logsB = new List<string>();
    var outcomeB = RepositoryExtras.ExtractArchive(extra, extra.Source, extrasArchivePath, verBDir,
        (line, _) => logsB.Add(line), CancellationToken.None, "gamingwithhomie/larp", "20261208_2", zipSha);
    Check(outcomeB.Ok, "version B installs extras cleanly");
    Check(logsB.Any(line => line.Contains("同分卷硬链接复用 2 个", StringComparison.Ordinal)),
        "version B reuses both identical shader files via same-volume hardlinks");
    string fileA = Path.Combine(verADir, "shader-replace", "a.compute.dxil");
    string fileB = Path.Combine(verBDir, "shader-replace", "a.compute.dxil");
    Check(File.Exists(fileB) && SharesSameNtfsFile(fileA, fileB, out uint linksB) && linksB >= 2,
        "version B shader file shares the same NTFS file index as version A (hardlink)");

    // 删掉旧版里的一个文件：新版应硬链接复用完好文件，缺的那一个自动退回普通解包补齐。
    File.Delete(Path.Combine(verADir, "shader-replace", "heap-2097152", "b.dxil"));
    File.Delete(Path.Combine(verBDir, "shader-replace", "heap-2097152", "b.dxil"));
    var logsC = new List<string>();
    var outcomeC = RepositoryExtras.ExtractArchive(extra, extra.Source, extrasArchivePath, verCDir,
        (line, _) => logsC.Add(line), CancellationToken.None, "gamingwithhomie/larp", "20261208_3", zipSha);
    Check(outcomeC.Ok
          && logsC.Any(line => line.Contains("同分卷硬链接复用 1 个，新解出 1 个", StringComparison.Ordinal))
          && File.Exists(Path.Combine(verCDir, "shader-replace", "heap-2097152", "b.dxil")),
        "version C hardlinks intact files and falls back to normal extraction for missing entries");

    // UrlCandidates: only GitHub hosts receive ghproxy prefixes; custom CDN stays direct.
    var ghCandidates = RepositoryExtras.UrlCandidates(
        "https://github.com/org/repo/releases/download/v1/dlss.zip",
        "https://ghproxy.net/");
    Check(ghCandidates.Count >= 4
          && ghCandidates[0] == "https://ghproxy.net/https://github.com/org/repo/releases/download/v1/dlss.zip"
          && ghCandidates.Contains("https://github.com/org/repo/releases/download/v1/dlss.zip"),
        "GitHub URLs receive preferred mirror and fallback candidates");
    var cdnCandidates = RepositoryExtras.UrlCandidates(
        "https://dl.ramirinko.top/Streamline/2.14.16/streamline-sdk-v2.14.16.zip",
        "https://ghproxy.net/");
    Check(cdnCandidates.Count == 1
          && cdnCandidates[0] == "https://dl.ramirinko.top/Streamline/2.14.16/streamline-sdk-v2.14.16.zip",
        "custom CDN URLs bypass ghproxy mirror prefixing");

    // GPU-aware filtering & readiness checks.
    var nvidiaOnly = new[] { new GpuAdapter("Nvidia", "GeForce RTX 40", "Ada", "RTX 4070") };
    var amdOnly = new[] { new GpuAdapter("AMD", "Radeon RX 7900 XTX", "RDNA 3", "RX 7900 XTX") };
    var fsrExtra = new RepositoryExtra
    {
        Id = "fsr",
        Target = "{installDir}",
        Marker = "fsr/amd_fidelityfx.dll",
        Source = new RepositoryExtraSource { Kind = "files", Url = "https://example.invalid/fsr", SizeBytes = 1024 }
    };
    var dlssExtra = new RepositoryExtra
    {
        Id = "dlss",
        Target = "{installDir}",
        Marker = "dlss/nvngx_dlss.dll",
        Source = new RepositoryExtraSource { Kind = "zip", Url = "https://example.invalid/dlss.zip", SizeBytes = 2048 }
    };
    Check(RepositoryExtras.ShouldSkipForGpu(fsrExtra, new Dictionary<string, string> { ["fgType"] = "auto" }, nvidiaOnly, out _),
        "NVIDIA-only GPU skips FSR extra when fgType is auto");
    Check(!RepositoryExtras.ShouldSkipForGpu(fsrExtra, new Dictionary<string, string> { ["fgType"] = "fsr" }, nvidiaOnly, out _),
        "NVIDIA-only GPU keeps FSR extra when user explicitly selects FSR");
    Check(RepositoryExtras.ShouldSkipForGpu(dlssExtra, new Dictionary<string, string>(), amdOnly, out _),
        "AMD-only GPU skips DLSS extra");
    Check(!RepositoryExtras.ShouldSkipForGpu(dlssExtra, new Dictionary<string, string>(), Array.Empty<GpuAdapter>(), out _),
        "unknown GPU adapters do not skip extras");

    string readinessDir = Path.Combine(root, "extra-readiness");
    Directory.CreateDirectory(readinessDir);
    var readinessVersion = new RepositoryVersion { Name = "v1", Extras = [dlssExtra] };
    var readinessContext = new VersionContractContext { InstallDir = readinessDir };
    Check(RepositoryExtras.CheckExtraReadiness(readinessVersion, readinessContext, new Dictionary<string, string>(), "dlss")
          == RepositoryExtras.ExtraReadiness.PendingDownload,
        "extra readiness reports PendingDownload when marker and skip state are absent");
    Check(RepositoryExtras.CheckExtraReadiness(readinessVersion, readinessContext,
          new Dictionary<string, string> { ["extra.dlss"] = RepositoryExtras.SkipState }, "dlss")
          == RepositoryExtras.ExtraReadiness.Skipped,
        "extra readiness reports Skipped when extra.<id> is skip");
    Directory.CreateDirectory(Path.Combine(readinessDir, "dlss"));
    File.WriteAllBytes(Path.Combine(readinessDir, "dlss", "nvngx_dlss.dll"), [1]);
    Check(RepositoryExtras.CheckExtraReadiness(readinessVersion, readinessContext, new Dictionary<string, string>(), "dlss")
          == RepositoryExtras.ExtraReadiness.Ready,
        "extra readiness reports Ready once marker exists");

    TestInterruptedReplacementRecovery();

Console.WriteLine($"PASS: {passed} engine operation checks");
}
finally
{
    LauncherPaths.DeleteTree(root);
}

static async Task ServeDownloadAsync(Func<string, Task> download, string response,
    bool stall = false, string? expectedRange = null)
{
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    Task server = RespondAsync();
    try
    {
        await download($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/component.zip")
            .WaitAsync(deadline.Token);
        if (!stall) await server;
    }
    finally
    {
        deadline.Cancel();
        listener.Stop();
        try { await server; }
        catch (OperationCanceledException) when (stall) { }
    }

    async Task RespondAsync()
    {
        using var connection = await listener.AcceptTcpClientAsync(deadline.Token);
        await using var stream = connection.GetStream();
        using var reader = new StreamReader(stream, leaveOpen: true);
        bool matches = expectedRange is null;
        while (await reader.ReadLineAsync(deadline.Token) is { Length: > 0 } line)
            matches |= string.Equals(line, expectedRange, StringComparison.OrdinalIgnoreCase);
        if (!matches) throw new InvalidOperationException("Missing expected resume Range.");
        await stream.WriteAsync(Encoding.ASCII.GetBytes(response), deadline.Token);
        if (stall) await Task.Delay(Timeout.Infinite, deadline.Token);
    }
}

static string SaveFixture(string root, string slot, string contents)
{
    string version = Path.Combine(root, "0009000000000001", "test-user", slot, "v1");
    Directory.CreateDirectory(version);
    string blob = Path.Combine(version, "0");
    File.WriteAllText(blob, contents);
    return blob;
}

static bool SharesSameNtfsFile(string pathA, string pathB, out uint linkCount)
{
    linkCount = 0;
    if (!OperatingSystem.IsWindows())
        return false;
    using var handleA = File.OpenHandle(pathA, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    using var handleB = File.OpenHandle(pathB, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    if (!GetFileInformationByHandle(handleA, out var infoA) || !GetFileInformationByHandle(handleB, out var infoB))
        return false;
    linkCount = infoB.NumberOfLinks;
    return infoA.VolumeSerialNumber == infoB.VolumeSerialNumber
           && infoA.FileIndexHigh == infoB.FileIndexHigh
           && infoA.FileIndexLow == infoB.FileIndexLow;
}

[DllImport("kernel32.dll", SetLastError = true)]
[return: MarshalAs(UnmanagedType.Bool)]
static extern bool GetFileInformationByHandle(SafeFileHandle hFile, out ByHandleFileInformation lpFileInformation);

[StructLayout(LayoutKind.Sequential)]
struct ByHandleFileInformation
{
    public uint FileAttributes;
    public long CreationTime;
    public long LastAccessTime;
    public long LastWriteTime;
    public uint VolumeSerialNumber;
    public uint FileSizeHigh;
    public uint FileSizeLow;
    public uint NumberOfLinks;
    public uint FileIndexHigh;
    public uint FileIndexLow;
}
