# LauncherVI 插件开发指南

插件让用户在不改动启动器源码的前提下，往主页画布添加自己的小组件、扩展启动器功能。
把插件文件夹丢进 `plugins/` 就生效，删掉文件夹就消失。

---

## 1. 两种插件

| 类型 | 需要编译 | 能做什​么 | 适合谁 |
| --- | --- | --- | --- |
| **声明式插件** | 不需要 | 用 JSON 描述小组件的外观，显示静态文字/图标/进度条 | 只想加一张卡片、写点提示、做主题化装饰 |
| **代码插件** | 需要 .NET 8 | 读启动器数据（存档、任务、项目进度）、响应点击、存自己的设置 | 想接数据、做交互 |

两种插件放在同一个目录结构下，启动器一视同仁。

---

## 2. 目录结构

```
plugins/
  com.yourname.myplugin/
    plugin.json          ← 必须有
    MyPlugin.dll         ← 代码插件才有
    settings.json        ← 插件自己存数据时自动生成
```

`plugins` 文件夹在启动器 exe 旁边。调试时就是：

```
bin/Debug/net8.0-windows10.0.22621.0/win-x64/plugins/
```

### 即拖即用

**运行中也能拖。** 把插件文件夹复制进 `plugins/` 之后，只要让启动器窗口重新获得焦点
（点一下任务栏图标或切回来），它就会重扫目录并把新插件挂到画布上——不用重启、不用改配置。
已加载的插件不会重复加载。

源码树里的 `plugins/` 会在编译时复制到输出目录，所以也可以直接放在源码树里。

---

## 3. 声明式插件：只用 JSON

最小可用插件 = 一个 `plugin.json`。把它放进 `plugins/<你的id>/` 即可，仓库里不再附带示例插件，下面就是完整格式。

```json
{
  "id": "com.yourname.hello",
  "name": "我的第一个插件",
  "version": "1.0.0",
  "author": "你的名字",
  "description": "往主页加一张提示卡",
  "contractVersion": 1,
  "widgets": [
    {
      "id": "hello",
      "title": "提示卡",
      "titles": { "en": "Hint card" },
      "glyph": "\uE8BD",
      "width": 280,
      "height": 104,
      "body": {
        "kind": "stack",
        "orientation": "vertical",
        "spacing": 4,
        "children": [
          { "kind": "text", "text": "标题", "fontSize": 12, "weight": "semibold", "tone": "accent" },
          { "kind": "text", "text": "正文内容", "fontSize": 11, "tone": "muted" },
          { "kind": "divider" },
          { "kind": "progress", "value": 60 }
        ]
      }
    }
  ]
}
```

### 清单字段

| 字段 | 必填 | 说明 |
| --- | --- | --- |
| `id` | ✅ | 全局唯一，建议反向域名。布局和设置都靠它做键 |
| `name` | ✅ | 显示名 |
| `version` | | 语义化版本 |
| `author` / `description` | | 显示用 |
| `contractVersion` | ✅ | 编译时对应的契约版本。**不写 = 0 = 未声明**：启动器仍会加载，但会记一条 Warn——它从此不知道这是哪个版本编译的，将来做破坏性变更时无法归因。高于启动器的会被拒绝加载 |
| `minimumContractVersion` | | 插件用到的**最低**契约版本（可选）。写 `6` 表示"我调了 v6 才有的成员"，旧启动器会明确拒绝而不是让插件在 `Initialize` 里抛 `MissingMethodException` |
| `entryAssembly` | | 代码插件的 DLL 文件名；留空 = 声明式插件 |
| `entryType` | | 实现 `ILauncherPlugin` 的完整类型名；留空则自动找 |
| `widgets` | | 声明式小组件数组 |

### 声明式组件接入画布与渲染契约

- 纯 JSON 声明式插件在 `plugin.json` 中声明的 `widgets[]` 会在加载时由宿主 `AllWidgets()` 自动展开为 `WidgetDescriptor`（含标题 / 多语标题 / 图标 / 尺寸 / `Body`），与代码插件一样直接进入主页画布与组件列表；
- `UiNode` 渲染唯一真相位于契约库 `LauncherVI.PluginApi` 的 `UiNodeRenderer`（旧宿主副本 `PluginUiRenderer.cs` 已移除），保证声明式与代码组件的渲染行为和节点深度上限一致；
- **没有画布插件时也会显示**：宿主的分页托管逻辑在没有任何 `ISurfaceProvider` 提供界面时，会自动接管主页并挂上内置的响应式组件面板（PortWatch 可玩性榜单 / 本机 FPS 估算 / **插件贡献的组件**）。所以声明式插件写一张卡片，玩家即便没装画布插件也能直接在主界面看到它；装了画布插件时，这些组件改由那个插件摆放。

### UI 节点类型

`body` 是一棵 `UiNode` 树。支持这些 `kind`：

| kind | 字段 | 说明 |
| --- | --- | --- |
| `stack` | `orientation`(`vertical`/`horizontal`)、`spacing`、`children` | 容器 |
| `text` | `text`、`fontSize`、`weight`(`normal`/`semibold`/`bold`)、`tone` | 文本 |
| `icon` | `glyph`、`fontSize`、`tone` | Segoe Fluent 图标 |
| `progress` | `value`(0–100) | 进度条 |
| `button` | `text`、`command` | 按钮，`command` 对应插件声明的命令 id |
| `divider` | — | 分隔线 |
| `spacer` | `value`(像素高度) | 空白 |

`tone` 取 `text` / `muted` / `accent` / `danger`，颜色跟随启动器主题，不用自己写死色值。

未知的 `kind` 会渲染成 `[kind]` 占位，不会崩。

---

## 4. 代码插件

### 4.1 建项目

```bash
dotnet new classlib -n MyPlugin -f net8.0
cd MyPlugin
dotnet add reference <启动器目录>/LauncherVI.PluginApi/LauncherVI.PluginApi.csproj
```

> 只引用 `LauncherVI.PluginApi`，**不要**引用 `LauncherVI` 主程序或 WinUI。
> 契约层故意不依赖 WinUI：WinUI 3 无法在一个进程里加载两次，插件若绑定
> 不同版本的 Windows App SDK，会在运行时把启动器带崩。

### 4.2 写插件

```csharp
using LauncherVI.Plugins;

public sealed class MyPlugin : ILauncherPlugin, IWidgetProvider
{
    private IPluginHost? _host;

    public void Initialize(IPluginHost host)
    {
        _host = host;
        host.Log.Info("插件已就绪");
    }

    public void Shutdown() { }

    public IEnumerable<WidgetDescriptor> GetWidgets()
    {
        yield return new WidgetDescriptor
        {
            Id = "stats",
            Title = "我的统计",
            Glyph = "\uE9D2",
            PreferredWidth = 280,
            PreferredHeight = 110,
            Render = context =>
            {
                var info = context.Launcher;
                return new UiNode
                {
                    Kind = "stack",
                    Orientation = "vertical",
                    Spacing = 4,
                    Children =
                    {
                        new UiNode { Kind = "text", Text = $"仓库 {info.RepositoryCount} 个",
                                     FontSize = 15, Weight = "semibold" },
                        new UiNode { Kind = "text", Text = $"已部署 {info.DeployedCount} 个",
                                     FontSize = 11, Tone = "muted" },
                        new UiNode { Kind = "text", Text = $"存档 {info.SaveSlots.Count} 个",
                                     FontSize = 11, Tone = "muted" },
                    },
                };
            },
        };
    }
}
```

### 4.3 清单

```json
{
  "id": "com.yourname.stats",
  "name": "我的统计",
  "version": "1.0.0",
  "contractVersion": 1,
  "entryAssembly": "MyPlugin.dll",
  "entryType": "MyPlugin.MyPlugin"
}
```

`Render` 在 UI 线程上调用，必须快速返回，不要阻塞、不要做重活。
数据变化时调用 `host.RequestRefresh()` 让启动器重画。

### 4.4 构建与放置

把编译产物直接输出到插件目录：

```bash
cd plugins/com.yourname.myplugin/src
dotnet build MyPlugin.csproj -c Release -o ../     # 注意是 ../，输出到插件根
```

两个坑：

1. **不要把 `-o` 指向一个已经有旧 DLL 的目录再增量编译。** 如果第一次编译因为引用错误失败过，
   留下的空产物会被当成"最新"，后续编译直接跳过，得到一个 4 KB、没有任何类型的 DLL，
   启动器会报「找不到类型」。改完引用或怀疑产物不对时，先 `rm -rf obj bin` 再编译。
2. **插件目录里不要放 `LauncherVI.PluginApi.dll` 的副本。** 契约程序集由启动器共享，
   放副本会让插件加载到第二份接口类型，实例化时被判为"未实现契约"。
   项目文件里用：

   ```xml
   <ProjectReference Include="../../../LauncherVI.PluginApi/LauncherVI.PluginApi.csproj">
     <Private>false</Private>
     <ExcludeAssets>runtime</ExcludeAssets>
   </ProjectReference>
   ```

   编译完如果目录里还是出现了 `LauncherVI.PluginApi.*`，删掉它们。

验证加载结果：看日志 `%LOCALAPPDATA%\LauncherVI\logs\launcher.log`，应出现

```
[plugins] com.yourname.myplugin：已加载（1 个组件，0 个命令）
[plugins] 组件目录：9 个可用（2 个插件已启用）
```

---

## 5. 可用的宿主服务

`Initialize` 拿到的 `IPluginHost`：

| 成员 | 说明 |
| --- | --- |
| `Manifest` | 已校验的清单 |
| `Log` | `Info` / `Warn` / `Error`，写进启动器日志 |
| `Launcher` | 只读数据快照，见下表 |
| `RequestRefresh()` | 请求重画本插件的组件 |
| `ExecuteCommand(id)` | 触发自己声明的命令 |

`ILauncherInfo`：

| 成员 | 说明 |
| --- | --- |
| `Version` / `Language` | 启动器版本、当前语言 |
| `RepositoryCount` / `DeployedCount` | 仓库总数、已部署数 |
| `SelectedRepository` | 当前选中的仓库 id |
| `ProjectProgress` / `ProgressMilestone` | 云端档案的总体进度 |
| `SaveSlots` | 本机存档槽（`Id`/`Title`/`Modified`/`SizeBytes`/`IsActive`） |
| `ActiveJobs` | 正在跑的任务（`Id`/`Label`/`Percent`） |

`Render` 的 `IWidgetContext` 额外给：`Language`、`Text(key)`、`Settings`、`Placement`。

### 插件设置

每个插件有自己的 `IPluginSettings`，由宿主按插件 ID 隔离保存到 `%LOCALAPPDATA%\LauncherVI\plugin-settings\<转义后id>.json`（使用可逆 `Uri.EscapeDataString` 转义并在超长 ID 时附加哈希后缀，防止不同 ID 撞名覆盖；读写加锁防并发丢键，文件损坏时自动改名为 `.corrupt-<时间戳>` 保留现场，不会静默覆写为空字典；旧位置插件目录下的 `settings.json` 仍兼容回退读取）：

```csharp
context.Settings.SetNumber("maxItems", 5);
context.Settings.Save();
double max = context.Settings.GetNumber("maxItems", 3);
```

---

## 5.1 主题：读调色板，或替换单个画刷（契约 v4）

`host.Theme` 给出的是**外壳此刻真正在用的调色板**，不是一份副本：读过之后你拿到的颜色
和界面上的颜色是同一个值。

```csharp
public sealed class AccentPeek : ILauncherPlugin
{
    private IPluginHost? _host;

    public void Initialize(IPluginHost host)
    {
        _host = host;
        var theme = host.Theme.Current;
        host.Log.Info($"深色={theme.IsDark} 强调色=#{theme.AccentHex} 材质={theme.Material}");

        // 外观、主题包、窗口风格变化时（在 UI 线程上）：
        host.Theme.Changed += (_, e) => host.Log.Info($"主题变了：{e.Snapshot.WindowStyle}");
    }

    public void Shutdown() { }
}
```

`ThemeSnapshot` 里能读到的：

| 字段 | 说明 |
| --- | --- |
| `IsDark` / `HighContrast` | 当前明暗与高对比 |
| `Rounded` / `WindowStyle` | Win11 圆角档位 / `Windows10` 或 `Windows11` |
| `Material` | `Solid` / `Mica` / `MicaAlt` / `AcrylicThin` / `AcrylicBase` |
| `MotionEffects` | `Full` / `Speed` |
| `UiScale` | 界面缩放（1 = 100%） |
| `Palette` / `ColorOf(key)` | 全部调色板颜色，键名同 `ThemeBrushKeys` |
| `AccentHex` / `Accent` | 强调色 |

**改颜色**只有一条路：`Theme.OverrideBrush(key, color)`。它和宿主自己的画刷走同一张表，
所以改完整个界面立刻一致；写进插件自己的 `settings.json`，重启后仍然生效。

```csharp
// 需要清单声明 "theme.override"，且玩家没有在设置里关掉"允许插件替换界面主题的颜色"。
bool ok = host.Theme.OverrideBrush(ThemeBrushKeys.Accent, Color.FromArgb(255, 0x2F, 0xE6, 0xD0));
host.Theme.ClearBrushOverride(ThemeBrushKeys.Accent);   // 交还给玩家的主题
```

规则（宿主强制执行，不是建议）：

- 可覆盖的键就是外壳真正在画的那 18 个（`Theme.OverridableBrushKeys`），写别的键会被拒并记日志。
- 同一个键先到先得：第二个插件来抢会被告知"已被 xxx 占用"，不会两边互相覆盖。
- `SurfaceBrush` / `TextBrush` / `MutedBrush` 不允许设成全透明 —— 那会让界面不可读，直接拒绝。
- 玩家在**设置 → 插件 → 插件能力**里关掉开关后，正在运行的插件也立刻失去写权限。

`Theme.Packs` / `Theme.ActivateThemePack(id)` 可以读已装的主题包并切换（切换会走外壳
自己的主题刷新路径，主题包不存在时返回 `false`）。

## 5.2 启动时挂载 Mod（契约 v4）

启动器不知道"Mod"对每个端口意味着什么：有的要多一个命令行开关，有的读游戏目录里的一个
文件夹，有的只看环境变量。所以契约只承诺启动器真能做到的三件事 —— **加参数、加环境变量、
在游戏目录里放文件**：

```csharp
public sealed class MyMods : ILauncherPlugin, IModProvider
{
    private IPluginHost? _host;

    public void Initialize(IPluginHost host) => _host = host;
    public void Shutdown() { }

    public IEnumerable<ModDefinition> GetMods() =>
    [
        new ModDefinition
        {
            Id = "fastloader",
            Name = "快速加载",
            Version = "1.0.0",
            Description = "跳过部分启动检查",
            RepositoryId = "victory",     // 空 = 所有仓库都适用
        },
    ];

    public ModContribution? Contribute(ModLaunchContext context)
    {
        if (!context.Settings.GetFlag("fastLoader", true))
            return null;                  // 玩家在插件设置里关掉了

        var contribution = new ModContribution();
        contribution.Arguments.Add("--fast-load");
        contribution.Environment["MY_MOD_ROOT"] = Path.Combine(context.GameDirectory, "mods");
        contribution.Files.Add(new ModFileAction
        {
            Kind = ModFileActionKind.Copy,
            SourcePath = Path.Combine(_host!.Storage.Directory, "fastloader.dll"),
            RelativeTarget = "mods/fastloader.dll",
            Overwrite = true,
        });
        contribution.Notes.Add("已加载 快速加载 1.0.0");
        return contribution;
    }
}
```

清单里同时声明，设置页才能在插件**关着**的时候也列出它有什么 Mod：

```json
{
  "id": "com.example.mymmods",
  "name": "我的 Mod",
  "contractVersion": 2,
  "entryAssembly": "MyMods.dll",
  "entryType": "MyMods.MyMods",
  "capabilities": ["mods.launch", "storage.write"],
  "mods": [
    { "id": "fastloader", "name": "快速加载", "version": "1.0.0", "repositoryId": "victory" }
  ]
}
```

宿主在**每次启动前**调用 `Contribute`，然后把贡献合并进真实的 argv / 环境 / 文件：

- 参数只追加不覆盖，重复的同一串只加一次。
- `Files` 的目标路径必须落在游戏目录内：`..`、绝对路径、盘符都会被拒并记日志。
- 插件抛异常 = 少这一份贡献，启动照常继续；失败会写进启动任务日志。
- 玩家在**设置 → 插件 → 插件能力**里关掉「允许插件挂载 Mod」后，`Contribute` 根本不会被调用。

## 5.3 启动/退出钩子（契约 v4）

只想"知道游戏开了/关了"（录制、HUD、服务器地址切换）的插件实现 `ILaunchObserver` 就行，
不用假装提供 Mod：

```csharp
public sealed class MyRecorder : ILauncherPlugin, ILaunchObserver
{
    public void Initialize(IPluginHost host) { }
    public void Shutdown() { }

    public void OnGameLaunching(LaunchSessionInfo session) { }   // 参数已合并完，进程还没起
    public void OnGameStarted(LaunchSessionInfo session)         // 进程已起来，session.ProcessId 有效
        => Console.WriteLine($"pid={session.ProcessId}");

    public void OnGameExited(GameExitInfo exit)                   // 退出码与运行时长
        => Console.WriteLine($"{exit.RepositoryId} 退出 0x{exit.ExitCode:X8}，跑了 {exit.DurationSeconds:0}s");
}
```

## 5.4 窗口 / 存储 / 系统 / 事件 / 标签（契约 v5）

| 服务 | 能给什么 |
| --- | --- |
| `host.Window` | `IsActive`（前台）、`IsMinimized`、`ActiveChanged` / `MinimizedChanged`、`ShowNotice(title, detail)`（弹启动器自己的通知窗） |
| `host.Storage` | 插件私有数据目录：`Directory`、`Resolve`、`TryReadText`、`TryWriteText`、`TryDelete`、`Exists` |
| `host.System` | `ProcessorCount`、`OsVersion`、`ReadLoad()`（和硬件监控共用同一个采样器） |
| `host.Events` | `LanguageChanged`、`RepositoryChanged` |
| `host.Badges` | `Create(rankId, colorId)`：给一枚**主界面昵称旁那枚**身份标签（带金属薄膜动效，跟随窗口圆角与高对比度）。`rankId` 是站点 `rankTags` 的键，认不出返回 `null` |

`Storage` 的路径一律相对，`..`、`/` 开头、盘符都被拒绝（返回空串或 `false`），
目录在 `plugins/<插件 id>/data/`，删插件时跟着一起走。

```csharp
if (!host.Storage.TryReadText("cache.json", out string cache))
    host.Storage.TryWriteText("cache.json", "{}");

host.Window.MinimizedChanged += (_, minimized) =>
{
    host.Log.Info($"前台={host.Window.IsActive} 最小化={minimized}");
};

// 需要玩家真的看见的提示走启动器自己的通知窗，而不是塞进日志
host.Window.ShowNotice("组件已就绪", "时钟组件已经接上宿主采样器");

// 身份标签别自己画一份静帧：主界面那枚带金属薄膜动效，圆角和高对比度也归宿主管
if (host.Badges.Create("vice-city") is { } badge)
    panel.Children.Add(badge);
```

## 5.6 通知与剪贴板（契约 v6）

插件想让玩家知道一件事时，别去自己弹窗口：`host.ShowNotice` 弹的是启动器自己的通知窗，
样式一致，而且游戏跑起来之后它仍然在最上面。`host.CopyToClipboard` 用来给玩家一份能粘出去的
文本（日志、配置片段、诊断信息）。

```csharp
host.ShowNotice("我的插件", "已加载 3 个 Mod");
host.CopyToClipboard(string.Join(Environment.NewLine, lines));
```

两个调用都由宿主封送到 UI 线程，插件在工作线程里直接调也安全。

## 5.7 文件与文件夹选择（契约 v6）

要玩家挑一个 mod 文件、一个存档目录、或者给导出文件选位置，用 `host.Files`。
弹的是启动器自己的原生对话框（不是插件自己拼的窗口），会记住上次打开的目录。

```csharp
string? modPath = await host.Files.PickFileAsync("选择 Mod 文件",
    [new FilePickerFilter("Mod 库", "*.dll", "*.pak")]);

string? folder = await host.Files.PickFolderAsync("选择存档目录");

string? exportPath = await host.Files.SaveFileAsync("导出配置", "my-plugin.json",
    [new FilePickerFilter("JSON", "*.json")]);
```

取消时返回 `null`——那不是错误，按“什么都没发生”处理即可。筛选器里写 `*.dll` 或 `dll` 都行，
宿主会补成 `*.dll`。

## 5.8 插件间总线（契约 v6）

两个插件要协作（主题插件改完颜色通知 HUD、Mod 插件告诉统计插件加载了几份）时，不必互相引用：
`host.Bus` 是一张进程内的主题订阅表。消息在 UI 线程按发布顺序送达，一个订阅者抛异常只记日志，
不影响其它订阅者。

```csharp
// 发布
host.Bus.Publish("theme.accent", "#2FE6D0");

// 订阅（记得 Dispose 退订；"*" 可以听全部主题，调试覆盖层常用）
using IDisposable subscription = host.Bus.Subscribe("theme.accent", (publisherId, payload) =>
    host.Log.Info($"{publisherId} 把强调色改成了 {payload}"));

foreach (string topic in host.Bus.KnownTopics)
    host.Log.Info($"有人发布过：{topic}");   // 诊断用
```

边界：topic 最长 128 字符、不能含控制字符；payload 超过 64 KB 会被截断并记日志。
这是协作工具，不是传大数据的通道——要传文件就走 `host.Storage` 或路径。

## 5.9 主题包的安装与卸载（契约 v6）

`host.Theme` 除了改画刷，也能装卸 `.vitheme` 主题包（和设置页里那个导入按钮做同一件事）：

```csharp
string? archive = await host.Files.PickFileAsync("选择主题包",
    [new FilePickerFilter("主题包", "*.vitheme")]);
if (archive is not null)
{
    ThemePackInfo? installed = await host.Theme.InstallThemePackAsync(archive);
    if (installed is not null)
        host.Theme.ActivateThemePack(installed.Id);
}

host.Theme.UninstallThemePack("some-theme");
```

两件事都受 `theme.override` 能力与「允许插件替换界面主题的颜色」开关约束：装上或卸掉一个主题包
对整个界面的改动，和替换画刷是同一级别。装上后 `Theme.Packs` 立刻能看到新的包。

## 5.5 能力（capabilities）与设置里的开关（契约 v4）

清单的 `capabilities` 是"没写就等于没有"的白名单；其中三项还要玩家在
**设置 → 插件 → 插件能力**里放行，默认开启：

| 能力 | 作用 | 玩家可关 |
| --- | --- | --- |
| `theme.read` | 读调色板与外观 | 否（只读） |
| `theme.override` | 替换画刷 | 是：「允许插件替换界面主题的颜色」 |
| `mods.launch` | 启动时挂载 Mod | 是：「允许插件在启动游戏时挂载 Mod」 |
| `storage.write` | 读写自己的数据目录 | 是：「允许插件写自己的数据目录」 |
| `window.notify` | 弹通知窗 | 否 |
| `net:<前缀>` | 允许访问的外部地址前缀（如 `net:https://example.com`） | 由连接设置决定 |

插件可以自查，别对玩家许诺一个已被关掉的功能：

```csharp
if (host.HasCapability(PluginCapabilities.ModsLaunch))
    // 提供 Mod 相关界面
```

未知能力名不会让插件加载失败，只会记一行日志并按"拒绝"处理 —— 老启动器遇到新能力名
时行为可预期。

## 5.6 服务分发（契约 v7）

`IPluginHost` 以前是一个 19 个成员的巨型接口——每加一个服务它就要长一截。v7 加了 `Services`：

```csharp
if (host.Services.TryGet<IThemeService>() is { } theme)
{
    // 有就用；没有就是"这台机器不提供 / 没声明能力"，属于正常结果
}
else
{
    // 降级：不画主题相关的东西
}

var storage = host.Services.Get<IStorageService>();   // 拿不到会抛，适合"必须有"的服务
bool hasBadges = host.Services.Has<IRankBadgeService>();
```

**能力过滤是契约的一部分**：没声明（或被玩家关掉）对应能力的服务**不在容器里**——
`TryGet` 返回 `null`，和 `HasCapability` 给的是同一个答案，只是换成了对象形式。

| 服务 | 需要的能力 |
| --- | --- |
| `IThemeService` | `theme.read`（免费） |
| `IStorageService` | `storage.write`（需声明 + 玩家开关） |
| `ISystemService` / `ILauncherEvents` / `IRankBadgeService` / `IFilePickerService` / `IPluginBus` / `IHostWindowState` / `IPluginAccount` / `IHttpAccess` | 无 |

**v7 不删任何东西**：旧的 `host.Theme` / `host.Storage` … 在 v7 里照常可用。
新插件写 `Services`，旧插件一行不用改。

### v8：核心接口 + 兼容承诺

v8 加了 `IPluginHostV8`（只有 6 个成员），并把 `IPluginHost` **冻结**：

| 接口 | 成员 | 状态 |
| --- | --- | --- |
| `IPluginHostV8` | `Manifest` / `Log` / `Launcher` / `Services` / `HasCapability` / `RequestRefresh` | 新插件用这个 |
| `IPluginHost`（v6 形状） | 19 个成员 | **冻结**：全部照常可用，不再新增，v9 之前不删 |

**同一个宿主对象同时实现两代接口**，所以：

- v6/v7 插件：`Initialize(IPluginHost host)` 拿到的还是全功能对象，**一行不用改**；
- v8 插件：`host.Services.Get<IPluginHostV8>()`（或 `host is IPluginHostV8`）拿到干净的核心；
- 两者可以混用——一个插件可以先只用 `Services`，把旧成员留在那里不用，等 v9 再清理。

这就是"兼容器"的实际形态：**不是给老插件换一个适配器，而是让新老接口指向同一个实现**。
v9 若真要删旧成员，那一步才需要为 `contractVersion < 9` 的插件单独构造适配器；在那之前，
没有任何插件会因为接口演进而失效。

## 6. 安全与隔离

- 每个插件在自己的 `AssemblyLoadContext` 里加载，依赖互不干扰。
- 契约程序集由启动器共享，所以接口类型能对得上。
- 插件构造、`Initialize`、`Render`、命令执行全部包了异常保护：**抛错只会禁用该插件并记日志，启动器继续运行**。
- 同一插件连续失败 3 次后不再重复记日志，避免刷屏。
- 启动器不联网安装插件，也不执行插件目录里的脚本 —— 插件就是它自己的 DLL/JSON。
- 浮层命中测试按浮层逐个设置（`Element.IsHitTestVisible` 随各自 `WantsHitTest` 生效），容器无背景，空白区域保持鼠标穿透，单个可点击浮层不会遮挡主页按钮；启动会话由宿主幂等收口，进程早退或强停后会确保触发 `OnGameExited`。

### 信任模型（务必先读这一节）

插件与启动器**同进程、同一用户身份**运行。这意味着：

- 清单里的 `capabilities` 和设置里的「允许插件…」开关是**防误操作**（别把玩家主题改坏、别写错目录），
  **不是安全沙箱**。插件代码可以直接 `System.IO` 读写任意路径、可以直接碰宿主里的一切；
- 「Mod 只能写游戏目录」「`Storage` 只能写自己的 data 目录」这类文件围栏，约束的是**正常用法**，
  挡不住有意为之的插件；
- 插件加载器拒绝从插件目录加载 WinUI / Windows SDK 副本，是为了**类型身份一致**（一个进程只能有一份
  WinUI），同样也不是安全边界。

所以：**只装你信任来源的插件**。真想给不信任的代码划隔离，得走独立进程 + IPC 或 AppContainer，
当前契约不提供——这是设计取舍，不是遗漏。

排查问题时看启动器日志：

```
%LOCALAPPDATA%\LauncherVI\logs\launcher.log
```

搜 `[plugins]` 开头的行。

---

## 7. 主页画布

组件被添加后会出现在主页画布上，玩家可以：

**进入方式**：在主界面空白处**按住鼠标约 3 秒**（长按），画布进入编辑模式。
不需要先点某个按钮，也不需要改配置——长按就是唯一的入口。

- **拖动**：按住卡片拖，自动吸附到 8px 网格
- **改大小**：选中后拖卡片右下角，或用工具条里的 `-` / `+` 按钮按步长调整
- **透明度**：选中后工具条上的滑块（20%–100%）
- **删除**：选中后工具条上的垃圾桶
- **添加**：底部按钮栏，列出所有插件和内置组件（内置：项目进度、最新事件、工程档案、硬件监控、时钟、便签）
- **移动主界面其余部分**：欢迎语/账号区、仓库选择与启动按钮区同样可以拖动，位置一并保存
- **恢复默认**：编辑模式右上角的「恢复默认布局」
- **退出**：编辑模式右上角的「完成布局编辑」

主页的一切都会存进 `canvas.json`（组件位置、尺寸、透明度、便签文字，以及主界面各块的偏移），
下次打开直接是上次的布局，不需要重新编辑。

进入编辑模式会自动选中第一个组件，工具条立刻可用。
编辑模式会隐藏底部启动栏，长按不会误触；拖动超过 12px 会取消长按。

布局存在 `%LOCALAPPDATA%\LauncherVI\canvas.json`，可以手工编辑或备份。
文件损坏或组件所属插件被删掉时，画布显示占位提示而不是报错。

---

## 8. 自由画布就是一个插件

画布本身（`plugins/com.launcher.canvas/`）是完整的插件示例，也是仓库里最复杂的那个：它实现了
`ISurfaceProvider`，自己造界面、自己存布局。

启动器核心**不含任何画布代码**。它只做三件事：发现插件、把 `ISurfaceContext` 交出去、把返回的
`FrameworkElement` 放进主页。删掉这个插件，主页就退回固定卡片布局。

画布插件用到的东西，你自己的插件也能用：

| 能力 | 从哪里拿 |
| --- | --- |
| 主题画刷 | `context.Brush(ThemeBrushKeys.Text)` |
| 界面文案 | `context.Text("dashboardCardProgress")` |
| 仓库/进度/事件/统计 | `context.Launcher` |
| CPU/GPU/内存占用 | `context.Launcher.ReadMachineLoad()` |
| 自己的配置 | `context.Settings` |
| 布局文件放哪 | `context.DataDirectory` |
| 舞台尺寸 | `context.StageWidth` / `StageHeight` |
| 其他插件贡献的组件 | `context.Widgets` |
| 可移动的宿主元素 | `context.Movables` |

### 写一个 surface 插件

```csharp
public sealed class MyPlugin : ILauncherPlugin, ISurfaceProvider
{
    public void Initialize(IPluginHost host) { }

    public void Shutdown() { }

    public FrameworkElement? CreateSurface(ISurfaceContext context)
    {
        return new TextBlock
        {
            Text = context.Text("settings"),
            Foreground = context.Brush(ThemeBrushKeys.Text),
        };
    }
}
```

`CreateSurface` 只在 UI 线程调用一次，返回的元素归你所有：自己更新，宿主不会重建它。

### 两个必须知道的约束

1. **绝对不要在插件目录里放 WinUI 的副本**（`Microsoft.WinUI.dll`、`WinRT.Runtime.dll`、
   `Microsoft.Windows.SDK.NET.dll`、`Microsoft.Web.WebView2.*`、`*.pri`）。WinUI 一个进程只能
   加载一次；放副本会让插件拿到第二套 `FrameworkElement`，跨 DLL 的每个 cast 都失败。
   项目文件里用 `<Private>false</Private>` + `<ExcludeAssets>runtime</ExcludeAssets>` 引用契约，
   编译后把多余的 dll 删掉。启动器和宿主加载器也会拒绝从插件目录加载这些程序集。
2. **插件的 TFM 必须与启动器一致**：`net8.0-windows10.0.22621.0` + `<UseWinUI>true</UseWinUI>`。

## 9. 内置组件

启动器自己注册了这些组件，它们和插件组件的地位完全一样：

| 组件 | 内容 |
| --- | --- |
| 项目进度 | 云端档案的总体进度百分比 |
| 最新事件 | 最近一条工程动态 |
| 工程档案 | 收录项目数与本周活跃数 |
| 硬件监控 | CPU / GPU / 内存占用，三个环形进度条，绿→黄→红随占用变色 |
| 时钟 | 当前时间与日期 |
| 便签 | 自由文本，随布局一起保存 |

硬件监控每 2 秒刷新一次，只重画它自己，不会打断便签的输入。

## 10. 契约版本

`PluginContract.Version` 当前为 **6**。清单里写的 `contractVersion` 若高于启动器实现的版本，
插件会被拒绝加载并在日志里说明原因 —— 避免半加载导致的怪异行为。

v6 在 v5 基础上加了一组"插件替玩家做事"的能力：`host.ShowNotice`（通知窗）、
`host.CopyToClipboard`（剪贴板）、`host.Files`（原生文件/文件夹/另存为对话框）、
`host.Bus`（插件间主题订阅总线），以及 `IThemeService` 上的主题包安装 / 卸载。
依旧纯增量：v5 插件原样加载。

v5 在 v4 基础上加了一项：`IPluginHost.Badges`。要显示 `rankTags` 徽章的插件直接问宿主要一枚，
别再自绘 —— 自绘的那份没有金属薄膜动效（看着「不动」），也不跟随窗口圆角与高对比度。
认不出的 `rankId` 返回 `null`，插件自己决定退回什么。

v4 在 v3（浮层、网络与账号能力）基础上增量扩展：`IPluginHost` 新增 `Theme` / `Storage` / `System` / `Events` /
`Mods`，`Window` 的返回类型仍是 `IHostWindowState`（只多了 `ShowNotice`），
另新增 `IModProvider`、`ILaunchObserver`、`IThemeService` 等接口，
旧版插件继续按原有契约运行。声明 v4 的意义是“需要支持主题、Mod 与宿主服务的启动器”，让它在旧启动器上被干净地拒绝，而不是运行到某一行才 `MissingMethodException`。
