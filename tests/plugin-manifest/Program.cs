using System.Text.Json;
using LauncherVI.Plugins;

namespace LauncherVI.PluginManifestChecks;

/// <summary>
/// 插件清单与契约门禁的回归检查。
///
/// 只覆盖纯逻辑：清单能不能加载、为什么不能。真正"坏插件不影响启动"的执行路径在
/// LauncherPluginHost（依赖 WinUI，无法在控制台里跑），但那条路径的每个拒绝点都先经过
/// 这里的判定 —— 判定错了，启动器就会去加载一个本该被拒的插件。
/// </summary>
internal static class Program
{
    private static int _pass;
    private static int _fail;

    private static void Check(string name, bool condition, string? detail = null)
    {
        if (condition)
        {
            _pass++;
            Console.WriteLine($"PASS  {name}");
            return;
        }
        _fail++;
        Console.WriteLine($"FAIL  {name}{(detail is null ? "" : $"  ({detail})")}");
    }

    private static int Main()
    {
        GoodManifestLoads();
        MissingFieldsAreRejected();
        FutureContractIsRejected();
        JsonRoundTrip();
        MalformedJsonDoesNotThrow();
        DefaultOffIsOptIn();
        SettingsSectionIsOptional();
        SettingsFieldsAreTolerant();
        SettingsLabelsFollowLanguage();
        SettingsDefaultsAreStrings();
        DanmakuManifestSettingsAreRenderable();
        ModsRoundTrip();
        CapabilitiesAreClassified();
        TonesMapToPaletteKeys();
        DeclarativePluginIsLoadable();

        Console.WriteLine();
        Console.WriteLine(_fail == 0 ? $"ALL PASS  ({_pass})" : $"FAILED: {_fail} / {_pass + _fail}");
        return _fail == 0 ? 0 : 1;
    }

    private static void GoodManifestLoads()
    {
        var manifest = new PluginManifest
        {
            Id = "com.example.clock",
            Name = "Clock",
            EntryAssembly = "Example.dll",
            EntryType = "Example.ClockPlugin",
        };
        Check("完整清单可加载", manifest.IsLoadable(out string reason), reason);
        Check("完整清单无拒绝原因", reason.Length == 0, reason);
    }

    private static void MissingFieldsAreRejected()
    {
        var noId = new PluginManifest { EntryAssembly = "a.dll", EntryType = "A.B" };
        Check("缺少 id 被拒", !noId.IsLoadable(out string r1), r1);
        Check("缺 id 的原因可读", r1.Length > 0, r1);

        var noAssembly = new PluginManifest { Id = "com.example.a", EntryType = "A.B" };
        Check("缺少入口程序集被拒", !noAssembly.IsLoadable(out string r2), r2);

        var noType = new PluginManifest { Id = "com.example.a", EntryAssembly = "a.dll" };
        Check("缺少入口类型被拒", !noType.IsLoadable(out string r3), r3);

        var blank = new PluginManifest { Id = "   ", EntryAssembly = "a.dll", EntryType = "A.B" };
        Check("空白 id 被拒", !blank.IsLoadable(out string r4), r4);
    }

    private static void FutureContractIsRejected()
    {
        var future = new PluginManifest
        {
            Id = "com.example.future",
            EntryAssembly = "f.dll",
            EntryType = "F.Plugin",
            ContractVersion = PluginContract.Version + 1,
        };
        Check("更高契约版本被拒", !future.IsLoadable(out string reason), reason);

        var current = new PluginManifest
        {
            Id = "com.example.current",
            EntryAssembly = "c.dll",
            EntryType = "C.Plugin",
            ContractVersion = PluginContract.Version,
        };
        Check("当前契约版本可加载", current.IsLoadable(out string ok), ok);

        var older = new PluginManifest
        {
            Id = "com.example.older",
            EntryAssembly = "o.dll",
            EntryType = "O.Plugin",
            ContractVersion = 0,
        };
        Check("更低契约版本可加载（向后兼容）", older.IsLoadable(out string ok2), ok2);
    }

    private static void JsonRoundTrip()
    {
        const string json = """
        {
          "id": "com.test.roundtrip",
          "name": "往返",
          "version": "2.1.0",
          "author": "someone",
          "description": "desc",
          "contractVersion": 1,
          "entryAssembly": "Rt.dll",
          "entryType": "Rt.Plugin"
        }
        """;

        PluginManifest? manifest = null;
        try
        {
            manifest = JsonSerializer.Deserialize<PluginManifest>(json,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch (JsonException error)
        {
            Check("合法 plugin.json 可解析", false, error.Message);
            return;
        }

        Check("合法 plugin.json 可解析", manifest is not null);
        Check("id 正确", manifest?.Id == "com.test.roundtrip", manifest?.Id);
        Check("entryAssembly 正确", manifest?.EntryAssembly == "Rt.dll", manifest?.EntryAssembly);
        if (manifest is null)
        {
            Check("可加载", false, "manifest 为 null");
            return;
        }
        Check("可加载", manifest.IsLoadable(out string reason), reason);
    }

    /// <summary>
    /// 契约 v2 的 mods 段：清单里能把 mod 描述清楚，设置页才能在插件关着的时候也列出它。
    /// </summary>
    private static void ModsRoundTrip()
    {
        const string json = """
        {
          "id": "com.test.mods",
          "name": "Mods",
          "contractVersion": 2,
          "entryAssembly": "M.dll",
          "entryType": "M.Plugin",
          "capabilities": ["theme.override", "mods.launch"],
          "mods": [
            {
              "id": "fastloader",
              "name": "Fast loader",
              "version": "1.2.0",
              "description": "shorter load screens",
              "repositoryId": "victory",
              "enabledByDefault": true
            }
          ]
        }
        """;

        PluginManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<PluginManifest>(json,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch (JsonException error)
        {
            Check("带 mods 的清单可解析", false, error.Message);
            return;
        }

        Check("带 mods 的清单可解析", manifest is not null);
        if (manifest is null)
            return;

        Check("mods 数量正确", manifest.Mods.Count == 1, manifest.Mods.Count.ToString());
        Check("mod 字段正确", manifest.Mods[0].Id == "fastloader", manifest.Mods[0].Id);
        Check("mod 目标仓库正确", manifest.Mods[0].RepositoryId == "victory");
        Check("mod 默认启用", manifest.Mods[0].EnabledByDefault);
        Check("带 mods 的清单可加载", manifest.IsLoadable(out string reason), reason);
    }

    /// <summary>能力声明是"没写就等于拒绝"的判据，认错一个就会放行一个越权插件。</summary>
    /// <summary>
    /// tone 词表与画笔键在契约里只有一份：渲染器用它决定颜色，宿主只负责把契约键解析成画刷。
    /// 在这之前 tone 是隐式的、danger 指向了一个两边表里都没有的键。
    /// </summary>
    private static void TonesMapToPaletteKeys()
    {
        Check("tone 词表 6 项", UiNodeTones.All.Length == 6, UiNodeTones.All.Length.ToString());
        foreach (string tone in UiNodeTones.All)
        {
            string key = UiNodeTones.PaletteKey(tone);
            Check($"tone {tone} 映射到契约画笔键", ThemeBrushKeys.All.Contains(key), key);
        }
        Check("未知 tone 回落到文本色", UiNodeTones.PaletteKey("bogus") == ThemeBrushKeys.Text);
        Check("空 tone 回落到文本色", UiNodeTones.PaletteKey(null) == ThemeBrushKeys.Text);
        Check("Danger 在画笔键表里", ThemeBrushKeys.All.Contains(ThemeBrushKeys.Danger));
        Check("画笔键表 9 项", ThemeBrushKeys.All.Length == 9, ThemeBrushKeys.All.Length.ToString());
    }

    private static void CapabilitiesAreClassified()
    {
        var manifest = new PluginManifest
        {
            Id = "com.test.caps",
            EntryAssembly = "C.dll",
            EntryType = "C.Plugin",
            Capabilities = ["mods.launch", "net:https://example.com", "made.up"],
        };

        Check("声明过的能力可查到", manifest.HasCapability(PluginCapabilities.ModsLaunch));
        Check("能力名不区分大小写", manifest.HasCapability("MODS.LAUNCH"));
        Check("未声明的能力被拒", !manifest.HasCapability(PluginCapabilities.ThemeOverride));

        var unknown = manifest.UnknownCapabilities();
        Check("未知能力被识别出来", unknown.Count == 1 && unknown[0] == "made.up",
            string.Join(",", unknown));
        Check("网络能力前缀被认作已知", PluginCapabilities.IsKnown("net:https://example.com"));
        Check("契约版本为 8", PluginContract.Version == 8, PluginContract.Version.ToString());

        // 版本历史是单一真相：只 bump Version 不写 History 的改动必须在这里失败。
        Check("契约版本历史非空", PluginContract.History.Length > 0);
        Check("契约版本历史递增",
            PluginContract.History.Zip(PluginContract.History.Skip(1))
                .All(pair => pair.First.Version < pair.Second.Version));
        Check("v8 引入了核心接口",
            PluginContract.History.Any(entry => entry.Version == 8 && entry.Added.Contains("IPluginHostV8")),
            "History 里应有 v8 的 IPluginHostV8 条目");
        Check("v7 引入了服务分发",
            PluginContract.History.Any(entry => entry.Version == 7 && entry.Added.Contains("Services")),
            "History 里应有 v7 的 Services 条目");
        Check("契约版本历史终点与 Version 一致",
            PluginContract.History[^1].Version == PluginContract.Version,
            $"history={PluginContract.History[^1].Version} version={PluginContract.Version}");
        Check("契约版本历史每条都有说明",
            PluginContract.History.All(entry => !string.IsNullOrWhiteSpace(entry.Added)));

        // 双向版本边界：太低 / 太高 / 自相矛盾都必须被拒。
        // 每个用例都带上入口信息，确保被拒的原因是版本而不是"清单缺入口"。
        PluginManifest Plumbing(int contractVersion, int minimumContractVersion) => new()
        {
            Id = "x",
            Name = "x",
            EntryAssembly = "x.dll",
            EntryType = "X.Plugin",
            ContractVersion = contractVersion,
            MinimumContractVersion = minimumContractVersion,
        };

        Check("契约版本过高被拒", !Plumbing(PluginContract.Version + 1, 0).IsLoadable(out _));
        Check("最低契约高于宿主被拒", !Plumbing(0, PluginContract.Version + 1).IsLoadable(out _));
        Check("清单自相矛盾被拒", !Plumbing(3, 5).IsLoadable(out _));
        Check("未声明 contractVersion 仍可加载",
            Plumbing(0, 0).IsLoadable(out string undeclaredReason), undeclaredReason);
        Check("contractVersion 缺省为 0（不再默认成宿主版本）", new PluginManifest().ContractVersion == 0);
        Check("未声明版本但声明了最低版本，仍按最低版本放行",
            Plumbing(0, PluginContract.Version).IsLoadable(out string minOnlyReason), minOnlyReason);
        // 能力判定单点化之后，「免费能力」与「绑定玩家开关」这两个语义必须可从契约读到：
        // 宿主侧 PluginCapabilityPolicy 只做组合，不再自己维护第二张表。
        Check("theme.read 是免费能力", PluginCapabilities.IsFree(PluginCapabilities.ThemeRead));
        Check("window.notify 是免费能力", PluginCapabilities.IsFree(PluginCapabilities.WindowNotify));
        Check("theme.override 不是免费能力", !PluginCapabilities.IsFree(PluginCapabilities.ThemeOverride));
        Check("mods.launch 绑定玩家开关", PluginCapabilities.PlayerSwitchFor(PluginCapabilities.ModsLaunch) is not null);
        Check("storage.write 绑定玩家开关", PluginCapabilities.PlayerSwitchFor(PluginCapabilities.StorageWrite) is not null);
        Check("theme.read 没有玩家开关", PluginCapabilities.PlayerSwitchFor(PluginCapabilities.ThemeRead) is null);
        Check("net: 能力没有玩家开关",
            PluginCapabilities.PlayerSwitchFor(PluginCapabilities.NetworkPrefix + "https://example.com") is null);

    }

    /// <summary>
    /// 只写 JSON 的声明式插件：没有入口程序集时，只要带了 widgets 就必须能加载。
    /// 这条规则曾被 IsLoadable 的「必须有 entryAssembly」判据挡住，导致 README 承诺的
    /// 「一个 plugin.json 就能用」实际装不上。
    /// </summary>
    private static void DeclarativePluginIsLoadable()
    {
        var withWidget = new PluginManifest
        {
            Id = "com.test.declarative",
            Name = "Declarative",
            ContractVersion = PluginContract.Version,
            Widgets =
            [
                new DeclarativeWidget { Id = "hello", Title = "Hi" },
            ],
        };
        Check("声明式插件（无入口程序集）可加载", withWidget.IsLoadable(out string reason1), reason1);

        var empty = new PluginManifest
        {
            Id = "com.test.empty",
            Name = "Empty",
        };
        Check("既无入口也无 widgets 的清单被拒", !empty.IsLoadable(out string reason2), reason2);

        var halfWritten = new PluginManifest
        {
            Id = "com.test.half",
            Name = "Half",
            EntryAssembly = "Half.dll",
        };
        Check("只写 entryAssembly 的清单被拒", !halfWritten.IsLoadable(out string reason3), reason3);

        var typesOnly = new PluginManifest
        {
            Id = "com.test.types",
            Name = "Types",
            EntryType = "X.Y",
        };
        Check("只写 entryType 的清单被拒", !typesOnly.IsLoadable(out string reason4), reason4);
    }

    private static void MalformedJsonDoesNotThrow()
    {
        const string broken = "{ this is not json";
        bool threw = false;
        try
        {
            JsonSerializer.Deserialize<PluginManifest>(broken,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch (JsonException)
        {
            threw = true;
        }
        // 解析失败本身是会抛的；宿主在调用点捕获并跳过该插件。这里只确认异常类型可预期，
        // 不会变成 StackOverflow / OutOfMemory 这类抓不住的东西。
        Check("坏 JSON 抛的是 JsonException", threw);

        var empty = new PluginManifest();
        bool emptyLoadable = empty.IsLoadable(out string emptyReason);
        Check("空清单被拒（不会尝试加载）", !emptyLoadable, emptyReason);
    }

    /// <summary>
    /// 清单多了 defaultEnabled 之后，"装进去先关着"必须仍然是可判定的：宿主拿这个
    /// 字段决定要不要记进禁用列表，解析错了就会有一个联网插件自己亮起来。
    /// </summary>
    private static void DefaultOffIsOptIn()
    {
        Check("缺省 defaultEnabled = 开始启用", new PluginManifest().DefaultEnabled);

        const string json = """
        {
          "id": "com.test.off",
          "entryAssembly": "Off.dll",
          "entryType": "Off.Plugin",
          "defaultEnabled": false
        }
        """;

        PluginManifest? manifest = JsonSerializer.Deserialize<PluginManifest>(json,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Check("defaultEnabled:false 可解析", manifest is { DefaultEnabled: false });
        string reason = "清单为 null";
        bool loadable = manifest is not null && manifest.IsLoadable(out reason);
        Check("默认关闭的清单仍可加载", loadable, reason);

        var required = new PluginManifest
        {
            Id = "com.test.net",
            EntryAssembly = "Net.dll",
            EntryType = "Net.Plugin",
            DefaultEnabled = false,
        };
        Check("默认关闭不影响可加载性", required.IsLoadable(out string requiredReason), requiredReason);
    }

    // —— 清单的 settings 段（插件「⋯」菜单的表单） ——

    /// <summary>没有 settings 段的清单（画布插件就是这样）必须照旧可用。</summary>
    private static void SettingsSectionIsOptional()
    {
        var manifest = new PluginManifest
        {
            Id = "com.test.nosettings",
            EntryAssembly = "N.dll",
            EntryType = "N.Plugin",
        };
        Check("没有 settings 段时 Settings 为 null", manifest.Settings is null);
        Check("没有 settings 段仍可加载", manifest.IsLoadable(out string reason), reason);
        Check("没有 settings 段时表单为空", (manifest.Settings?.UsableFields().Count ?? 0) == 0);
    }

    /// <summary>坏字段只丢自己：未知类型回落 string，枚举没选项 / 缺 key / 重名都被过滤。</summary>
    private static void SettingsFieldsAreTolerant()
    {
        const string json = """
        {
          "id": "com.test.settings",
          "entryAssembly": "S.dll",
          "entryType": "S.Plugin",
          "settings": {
            "title": "外观",
            "fields": [
              { "key": "size", "type": "number", "default": 120, "min": 50, "max": 200 },
              { "key": "weird", "type": "colour-picker", "default": "x" },
              { "key": "mode", "type": "enum", "options": [] },
              { "key": "  ", "type": "string" },
              { "key": "size", "type": "number", "default": 999 },
              { "key": "on", "type": "bool", "default": true },
              { "key": "mode2", "type": "enum", "options": [ { "value": "a", "label": "A" } ] }
            ]
          }
        }
        """;

        PluginManifest? manifest = JsonSerializer.Deserialize<PluginManifest>(json,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Check("带 settings 的清单可解析", manifest?.Settings is not null);
        var section = manifest?.Settings;
        if (section is null)
            return;

        var usable = section.UsableFields();
        Check("坏字段被过滤（7 个声明只留 4 个）", usable.Count == 4, usable.Count.ToString());
        Check("重名 key 只留第一个", usable.Count(field => field.Key == "size") == 1);
        Check("保序：先声明的排前面", usable[0].Key == "size" && usable[1].Key == "weird" && usable[2].Key == "on");
        Check("未知类型回落 string", usable.All(field => field.NormalizedType != "colour-picker"));
        Check("未知类型按 string 处理", usable.Single(field => field.Key == "weird").NormalizedType == PluginSettingTypes.String);
        Check("bool 字段类型正确", usable.Single(field => field.Key == "on").NormalizedType == PluginSettingTypes.Bool);
        Check("重名时保留先声明的默认值", usable[0].DefaultText() == "120", usable[0].DefaultText());
        Check("number 上下限可读", usable[0].Min == 50 && usable[0].Max == 200);
        Check("枚举字段的选项可读", usable.Single(field => field.Key == "mode2").Options.Count == 1);
        Check("坏清单不影响可加载性", manifest!.IsLoadable(out string reason), reason);
    }

    private static void SettingsLabelsFollowLanguage()
    {
        const string json = """
        {
          "id": "com.test.labels",
          "entryAssembly": "L.dll",
          "entryType": "L.Plugin",
          "settings": {
            "titles": { "zh-CN": "外观", "en": "Appearance" },
            "fields": [
              { "key": "onlyzh", "type": "string", "label": "只有中文", "labels": { "zh-CN": "只有中文" } },
              { "key": "plain", "type": "string", "label": "纯文本标签" },
              { "key": "nohint", "type": "string", "hints": { "en": "English hint" } },
              { "key": "enum", "type": "enum",
                "options": [ { "value": "a", "labels": { "en": "Choice A", "zh-CN": "选项 A" } }, { "value": "b" } ] }
            ]
          }
        }
        """;

        var section = JsonSerializer.Deserialize<PluginManifest>(json,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!.Settings!;

        Check("标题按语言取", section.TitleFor("zh-CN") == "外观" && section.TitleFor("en") == "Appearance");
        Check("标题缺语言时回落到第一个非空", section.TitleFor("ja").Length > 0, section.TitleFor("ja"));

        var fields = section.UsableFields();
        Check("标签按语言取", fields[0].LabelFor("zh-CN") == "只有中文");
        Check("标签缺当前语言时回落到已有语言", fields[0].LabelFor("en") == "只有中文", fields[0].LabelFor("en"));
        Check("没有 labels 时用单语言 label", fields[1].LabelFor("ja") == "纯文本标签", fields[1].LabelFor("ja"));
        Check("没有标签时退到 key", fields[2].LabelFor("en") == "nohint", fields[2].LabelFor("en"));
        Check("提示按语言取", fields[2].HintFor("en") == "English hint", fields[2].HintFor("en"));
        Check("选项标签按语言取", fields[3].Options[0].LabelFor("en") == "Choice A");
        Check("选项缺当前语言时回落到已有语言", fields[3].Options[0].LabelFor("ja") == "Choice A", fields[3].Options[0].LabelFor("ja"));
        Check("选项完全没有标签时退到 value", fields[3].Options[1].LabelFor("ja") == "b", fields[3].Options[1].LabelFor("ja"));
        Check("zh-Hant 缺条目时回落到简体同语族", fields[0].LabelFor("zh-Hant") == "只有中文");
    }

    /// <summary>默认值要能变成 settings.json 里的那个字符串——数字、布尔、字符串三种写法都要认。</summary>
    private static void SettingsDefaultsAreStrings()
    {
        const string json = """
        {
          "id": "com.test.defaults",
          "entryAssembly": "D.dll",
          "entryType": "D.Plugin",
          "settings": {
            "fields": [
              { "key": "n", "type": "number", "default": 0.72 },
              { "key": "i", "type": "number", "default": 12 },
              { "key": "b", "type": "bool", "default": false },
              { "key": "s", "type": "string", "default": "https://example.test/events" },
              { "key": "none", "type": "string" }
            ]
          }
        }
        """;

        var section = JsonSerializer.Deserialize<PluginManifest>(json,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!.Settings!;
        var fields = section.UsableFields().ToDictionary(field => field.Key);

        Check("小数默认值", fields["n"].DefaultText() == "0.72", fields["n"].DefaultText());
        Check("整数默认值", fields["i"].DefaultText() == "12", fields["i"].DefaultText());
        Check("布尔默认值", fields["b"].DefaultText() == "false", fields["b"].DefaultText());
        Check("字符串默认值", fields["s"].DefaultText() == "https://example.test/events");
        Check("没有默认值时为空串", fields["none"].DefaultText().Length == 0);
    }

    /// <summary>
    /// 交付的弹幕插件用的就是这份清单：它的每一项都必须能画出来，否则「⋯」菜单里会出现
    /// 一个空壳或者一半字段。
    /// </summary>
    private static void DanmakuManifestSettingsAreRenderable()
    {
        string? root = FindRepositoryRoot();
        if (root is null)
        {
            Console.WriteLine("SKIP  com.launcher.danmaku 清单检查（找不到仓库根目录）");
            return;
        }

        string path = Path.Combine(root, "plugins", "com.launcher.danmaku", "plugin.json");
        if (!File.Exists(path))
        {
            Check("com.launcher.danmaku 清单存在", false, path);
            return;
        }

        var manifest = JsonSerializer.Deserialize<PluginManifest>(File.ReadAllText(path),
            new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                ReadCommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });
        Check("com.launcher.danmaku 清单可解析", manifest is not null);
        if (manifest is null)
            return;

        Check("com.launcher.danmaku 可加载", manifest.IsLoadable(out string reason), reason);
        Check("com.launcher.danmaku 声明了 settings", manifest.Settings is not null);
        var fields = manifest.Settings?.UsableFields() ?? [];
        Check("弹幕插件的 15 个配置项全部可渲染", fields.Count == 15, fields.Count.ToString());
        Check("每个配置项都有四语言标签",
            fields.All(field => (field.Labels?.Count ?? 0) >= 4),
            string.Join(',', fields.Where(field => (field.Labels?.Count ?? 0) < 4).Select(field => field.Key)));
        Check("每个配置项的 key 与插件读的键对得上", fields.All(field =>
            field.Key is "fontScale" or "opacity" or "lanes" or "speed" or "motion" or "effects" or "showGuests"
                or "blockedWords" or "streamUrl" or "allowSend" or "useAccount" or "groupTag"
                or "showAvatars" or "showBadges" or "showLikes"));
        Check("数值项都写了上下限", fields.Where(field => field.NormalizedType == PluginSettingTypes.Number)
            .All(field => field.Min is not null && field.Max is not null));
    }

    /// <summary>从 bin 目录往上找 LauncherVI.csproj：测试的当前目录取决于怎么跑。</summary>
    private static string? FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        for (int depth = 0; depth < 8 && directory is not null; depth++)
        {
            if (File.Exists(Path.Combine(directory.FullName, "LauncherVI.csproj")))
                return directory.FullName;
            directory = directory.Parent;
        }
        return null;
    }
}
