# 变更记录

## 0.3.3.9 · 2026-12-13

- 版本：`0.3.3.9`，文件版本：`0.3.3.9`。
- **合入 4 个社区 PR，感谢作者**：
  - 感谢 **@EMUMUI**：PR #92（设置每次保存滚动 `.bak`，退路不再依赖迁移）、PR #93（插件契约 v7/v8：`IPluginHost.Services` 服务分发与核心接口）、PR #95（Mod 层优化：依赖/冲突、覆盖备份、参数冲突可见、工作坊拆分）；
  - 感谢 **@shenfanfan212**：PR #96（仓库与版本介绍可独立展开和收起）。
- 说明：PR #95 与已合入的 #92 / #93 在 `CHANGELOG.md` 和 `tests/repository-builds/Program.cs` 上有重叠，已手动保留双方改动解决冲突，`RepositoryBuildChecks` 513 项全过。

- **插件契约 v8：核心接口 + 兼容承诺**。新增 `IPluginHostV8`（`Manifest` / `Log` / `Launcher` / `Services` / `HasCapability` / `RequestRefresh`），并把 `IPluginHost` **冻结**——19 个旧成员全部保留、不再新增、v9 之前不删。宿主 facade **同时实现两代接口**：v6/v7 插件拿到的 `IPluginHost` 仍是全功能对象（零改动），v8 插件用 `host.Services.Get<IPluginHostV8>()` 拿干净核心。契约 `Version` 7 → 8，测试新增 v8 历史条目断言。
- **Mod 层：依赖/冲突、覆盖备份、参数冲突可见、工作坊拆分**（详见 `docs/mod-layer-optimization-2026-12-13.md`）：
  - `ModDefinition` 新增 `DependsOn` / `ConflictsWith`，`ModContribution` 新增 `ActiveMods`；合并前先校验，**不合规整份拒绝**并把原因写进启动备注（以前是后写的赢、缺依赖静默失效）；
  - `Copy` 首次覆盖前把原件存成 `<file>.pre-mod`，新增 `ModFileActionKind.Restore` 供卸载还原（以前卸载后玩家的原文件永久变成 Mod 版本）；
  - 两个 Mod 给同一开关设不同值时写一条可见备注，**不重排 argv**（端口各自的解析方式不同，宿主擅自删改参数更容易坏事）；
  - 合并与文件操作抽到 `LauncherModMerge` / `LauncherModFiles`（纯 Engine，可测）；`LauncherWorkshopStore` 2356 行拆成 `partial` 三文件（1580 + 576 + 226），纯搬迁零行为变化；
  - 测试：`RepositoryBuildChecks` 479 → **507**（合并 10、文件 10、参数 8）。

## 0.3.3.8 · 2026-12-12

- 版本：`0.3.3.8`，文件版本：`0.3.3.8`。
- **修复：启动器仓库与在线版本差距过大而启动不了游戏的问题**（`LauncherRepositoryContractCache.cs`、`LauncherRepositories.cs`、`LauncherUpdates.cs`、`LauncherRepositoryInstall.cs`、仓库选择面板与仓库页）：
  - 根因：站点目录按保留策略裁掉旧版本甚至整个仓库后，本机已安装的旧版本在目录里没了条目，也就没了 `launch` / `settings` / `extras` / `shaderCache` 启动契约，游戏开不了，仓库列表里也看不到它。
  - 修复：为本机已安装的版本在数据目录保存一份启动契约快照（`repo-contract-cache.json`，只含目录里的公开条目）。仓库与版本仍在线上时以线上契约为准并刷新快照；版本被裁、整个仓库被删、目录 404 或服务器不可用时，用本地快照继续启动，仓库列表一直保留这个已装版本（整个仓库被删也一样），标注「已下架」，仅用于启动，不提供下载、不参与更新判定；本机卸载该版本后快照随之清理。
  - 验证：`RepositoryBuildChecks` 479 项全过（新增快照刷新、下架补回、整仓补回、卸载清理、目录不可用回退用例）。
- **合入 PR #91（感谢 @EMUMUI）**：设置收根——读路径统一到 DataDir，并加入设置布局迁移器与状态文件。
- 说明：快照只覆盖升级到本版本之后拉取过目录时仍在线上的已装版本；此前已被目录裁掉的旧版本无法凭空恢复。

## 0.3.3.7 · 2026-12-12

- 版本：`0.3.3.7`，文件版本：`0.3.3.7`。
- **合入 PR #89（感谢 @EMUMUI）**：兼容层 P0——插件契约版本双向边界、启动参数三源优先级、端口 registry 收敛、迁移状态机加固与能力判定统一入口（详见下方条目）。
- **合入 PR #88（感谢 @naixue2233）**：设置抽屉背后的主页实时高斯模糊（新增 Win2D 依赖）。
- **CI**：构建命令加 `-r win-x64`，满足 Win2D 对平台的要求。
- **发版载荷**：`Microsoft.Graphics.Canvas.dll` / `Microsoft.Graphics.Canvas.Interop.dll`（Win2D）归入启动器自有文件，随热更新 zip 下发，避免老用户热更新后缺库。

- **设置收根 · 步 1（读路径统一）**：`appearance.json` / `connection.json` 的读取改为「`DataDir` 下优先、缺失回退 `%LOCALAPPDATA%\Ramirinko`」；写入位置**不动**，所以这一步不碰任何用户数据，只是让代码先能读合并后的布局。`LAUNCHER_APPEARANCE_DIR` / `LAUNCHER_CONNECTION_DIR` 这类隔离运行的环境变量仍然优先，不受影响。4 条用例锁住语义（覆盖优先 / 新缺失回退 / 新存在优先 / 统一位置在数据目录下）。
- **端口画像收敛到一份 registry**：同一个端口的"家族判定 / 主进程名 / 存档 home / 无窗口入口"以前分散在四份手写清单里（`LauncherSaves.PortHints`、`LauncherPipelineWarmup.IsLarpRepo`、`LauncherWorkshopStore` 的进程名表、`LauncherHeadless.Known`）——新增端口要同时命中四张表才算完整支持，漏一张就是某个功能静默失效。现在表住在 `LauncherPortRegistry`，四处只做查询；19 条快照用例锁住每张表的项数、关键条目与匹配语义，防止搬家漏项。
- **设置收根迁移方案**（`docs/settings-consolidation-plan.md`）：外观 / 连接 / 托盘偏好目前钉在 `%LOCALAPPDATA%\Ramirinko`，"迁移数据目录"带不走它们。方案分三步（先统一读路径 → 迁移器 + 状态文件 + 旧档留名 → 收尾清理），核心规则：版本号驱动、逐份验证、新位置优先、旧文件改名留档、失败不写状态并下次重试，附 8 条测试矩阵。
- **tone 词表与画笔键收进契约**：`UiNode` 的 tone（text/muted/accent/danger/line/soft）以前是隐式的——渲染器接受任意字符串，宿主用自己的表映射，其中 `danger` 指向 `RepositoryNewBadgeBrush`，一个在契约画笔表与宿主可覆盖集合里都不存在的键。现在契约里新增 `UiNodeTones`（词表 + `PaletteKey` 映射）并把 `ThemeBrushKeys` 抽成不含 WinUI 的独立文件（补上 `Danger`），宿主只负责把契约键解析成画刷（唯一的宿主特例：`DangerBrush` 复用角标红色）。测试里 11 条用例把每个 tone 钉到契约键上。
- **迁移状态机**（设计审查里风险最高的一组）：
  - **设置迁移落盘**：`LauncherSettings.Load` 里的 v1/v2/v3 迁移以前只改内存、不写回，于是「只迁一次」实际是「每次启动重跑」——v3 清 `Compiled` 标记时只要中间任何一次 Save 失败，用户就永久回到「每次启动重新编译着色器」。现在迁移后立即 `Save`，并记一条日志；
  - **数据目录迁移失败不改指针**：`CopyDataTree` 现在返回成功/失败计数，只要有文件没复制成功就中止迁移、保留原 `data-root.txt` 并给出 `DataDirWarning`（以前是无条件写指针，半份数据 + 新指针 = 用户以为设置丢了）；锚点本身改成原子写；
  - **中断的目录替换自动恢复**：`ReplaceDirectory` 是「旧目录改名 `.rollback-<guid>` → 暂存目录改名进来 → 删备份」，中间断电留下的备份既不会被存档槽匹配到、也没有清扫。新增 `LauncherPaths.RecoverInterruptedReplacements`（目标缺失就移回、目标存在就清备份），在 `LauncherSaves.ListSlots` 首次访问每个存档根时跑一次。
  - 验证：`EngineOperationsChecks` 新增 5 条恢复用例（84 项全过）。
- **能力判定收敛成一个入口**：同一个问题（"这个插件能不能做 X"）以前有四个答案——facade 的 switch、宿主的 `CanThemeOverride`/`CanLoadMods`/`CanUseStorage`、存储服务的 `allowWrite` lambda、以及 `RestoreBrushOverrides` 里的一处内联判断。现在统一走 `PluginCapabilityPolicy.Decide`，规则明写为：免费能力（`theme.read` / `window.notify`）恒真 → 未知能力拒绝 → 未声明拒绝 → 需要玩家开关的由开关决定。契约侧补上 `PluginCapabilities.IsFree` / `PlayerSwitchFor` 两个语义函数（测试可链接），宿主侧只做组合。
  - 行为修正：`HasCapability("window.notify")` / `HasCapability("theme.read")` 现在恒为 true，与契约注释的 "Always granted" 一致（此前未声明就返回 false，等于文档与实现相反）。
  - 验证：`PluginManifestChecks` 83 → **90**（新增 7 条能力语义用例）。
- **`vodka-mfg` 那 62 行端口专用补丁改成数据描述**：`ApplyVodkaMfgRule` 里硬编码了 6 类端口专有事实（`LARP_XESS_FG` / `LARP_MFG_UNLOCKER` 两个环境变量、`mfg/MFGUnlocker.dll` 与 `streamline/sl.interposer.dll` 两条路径、`dlssInt8` 这个互斥选项、`2x/3x/4x` 的 XeSS 倍率表、以及 `RTX40MFG-UI.ini` 这个 sidecar 名）。现在这些都住在 `launch-profiles.json` 的 `sidecarRule` 里，C# 只留一个按 `kind` 找实现的通用求值器——第二个端口要同类行为时改 JSON，不用在这个文件里写第二份 62 行。
  - 顺带修掉一个数据/代码不一致：默认 DLL 路径来自 JSON（正斜杠），进环境变量前现在会 `Path.GetFullPath` 规范化成本机分隔符，`LARP_MFG_UNLOCKER` 不再出现 `...\mfg/MFGUnlocker.dll` 这种混合分隔符。
  - 测试：VODKA 那条 9 个条件的 `&&` 断言拆成逐条（失败时能直接看出是哪一项），另加 2 条规则解析断言。`RepositoryBuildChecks` 421 → **431**。

- **修正 LEONIDA 的 `balanced` 渲染比例**：无端口配置档的 leonida 家族端口走 C# 里的画面映射，`balanced` 档曾写成 `0.6`，而 mandy 配置档里是 DLSS 官方的 `0.58`——同一台机器两条路径给不同的值。映射表（分辨率 / 渲染比例 / 帧率上限 / 撕裂 / 光追）整体搬进 `LauncherLaunchMerge` 的纯函数，`BuildLeonidaParamEnv` 只做取值与拼装；配 21 条用例把每个档位钉住，改一边另一边会先红。

- **插件契约的版本边界改成双向**：`IsLoadable` 以前只拒绝「契约版本太高」，从不拒绝「太低」——插件用了 v6 才有的成员、宿主又太旧时，会被放行然后在 `Initialize` 里抛 `MissingMethodException`，只剩一条"加载失败"日志。现在清单可以声明 `minimumContractVersion`，宿主低于它就直接拒绝并给出明确原因；同时拒绝「`contractVersion` 低于 `minimumContractVersion`」的自相矛盾清单。
- **`contractVersion` 的缺省值从「宿主当前版本」改成 0（= 未声明）**：旧缺省值让版本门禁形同虚设——忘记写这个字段的清单永远通过检查，且每次升版本都会静默"变成"新版本，宿主从此失去"这是哪个版本编译的"这条归因信息。现在 0 表示未声明，照常加载但记一条 Warn。
- **契约版本历史变成数据**：`PluginContract.History` 记录每个版本新增了什么，`tests/plugin-manifest` 断言「历史递增 + 终点与 `Version` 一致 + 每条有说明」——只 bump `Version` 不写历史会直接构建失败。
- 附带：`docs/design-review-compat-2026-12-12.md`（兼容层设计审查：插件契约 / 端口契约 / 存档设置迁移三路，36 条问题与优先级）。
- 验证：`LauncherVI.csproj` Debug 0 警告 0 错误；`PluginManifestChecks` **83/83**（新增 7 条版本边界与历史一致性用例）、`AdapterContractChecks` 55/55、`RepositoryBuildChecks` 388/388。
- **启动参数的三源合并优先级写下来了，并用真实配置档冻结**：`version.json`（契约）/ `adapters.json`（适配器）/ `launch-profiles.json`（端口配置档）三方会给同一个环境变量或参数赋值，此前的胜负由「配置档在不在」这种存在性判断隐式决定，且只写在控制流里。现在新增 `LauncherLaunchMerge`：
  - 优先级顺序作为数据（`PrecedenceOrder` + `DescribePrecedence()`）：**端口配置档（玩家选择） > 契约预设（启动参数页） > 契约默认值**；
  - 两个隐式表达式提取成命名函数并写清语义：`AppliesContractPresets`（有配置档时不再叠加契约预设，避免同一设置被推两次）、`ProtectedEnvKeysFor`（契约替玩家显式开的 `--set` 发出的环境变量，配置档不许覆盖）；
  - 行为**不变**，只是把策略从控制流里搬到一处可读、可测、可文档化的地方。
- **测试**：用内置真实的 `vodka` 配置档冻结了四条合并行为（配置档 env 覆盖契约 env、`protectedEnvKeys` 反向保护、argv 前缀保留、exe/工作目录不变），再加 7 条策略语义用例（三态组合、大小写不敏感的键集合、空集合不产生保护）。`RepositoryBuildChecks` 从 388 → **400**。
- 验证：`LauncherVI.csproj` Debug 0 警告 0 错误；`PluginManifestChecks` 73/73、`AdapterContractChecks` 55/55、`RepositoryBuildChecks` 400/400。

## 0.3.3.6 · 2026-12-12

- 版本：`0.3.3.6`，文件版本：`0.3.3.6`。
- **合入社区 PR #85 / #86（感谢 @naixue2233）**：问候语/昵称不再淡入，按钮模板在 Normal 状态显式还原透明度；动态称号改用 XAML 渐变绘制，缓解登录后界面局部变暗。
- **合入社区 PR #87（感谢 @EMUMUI）**：见下方插件相关条目。

- **插件设置页的键盘/读屏可达性补齐**：动态生成的设置控件（开关 / 数字框 / 下拉 / 文本框）现在会登记进焦点链，外壳的焦点霜化与方向键顺序能看到它们；「⋯」菜单里的操作按钮补了 `AutomationId`（`PluginMenu_<插件id>_openFolder|toggle|reload`）与明确的 `Name`，不再靠按钮文字猜。
- **开场动画结束后重算浮层可见性**：浮层可见性依赖 `ThemePlayback.HasLauncherRun` 这个瞬态值，而没有任何事件通知它变化——开场动画期间只要发生一次无关重算，浮层就被收起且本会话不再恢复（弹幕整场消失）。现在开场动画的 `finally` 里补一次 `ApplyOverlayVisibility()`。
- **插件文档补「信任模型」一节**：写明插件与启动器同进程、能力开关与文件围栏都是防误操作而非安全沙箱，并给出「只装信任来源的插件」的结论与真隔离需要的方案（独立进程 + IPC / AppContainer）。
- 验证：`LauncherVI.csproj` Debug 0 警告 0 错误；`PluginManifestChecks` 73/73、`AdapterContractChecks`、`RepositoryBuildChecks` 388/388。
- 文档补充：`plugins/README.md` 写清「没有画布插件时宿主内置组件面板会显示插件组件」。实机验证（Debug 构建 + 纯 JSON 插件）截图确认主界面出现了 `JSON 卡片 / hello from json / declarative widget`——声明式组件不需要画布插件就能显示，之前「组件只在装了画布插件时才可见」的说法不成立。

## 0.3.3.5 · 2026-12-12

- 版本：`0.3.3.5`，文件版本：`0.3.3.5`（正式 Release 紧急热修）。

- **彻底修复 `0.3.2.0` 起高发的启动期 `0xC000027B / Microsoft.UI.Xaml.dll+0x3A7515 (E_UNEXPECTED)` 闪退（Issue #82）**（`LauncherNvidiaProfile.cs`、`LauncherProcess.cs`、`PrecompilePane.xaml.cs`、`GameDirectoryPane.xaml.cs`、`MainWindow.Launch.cs`、`MainWindow.Tray.cs`、`MainWindow.CustomRepository.cs`、`LauncherArchive.cs`、`LauncherPrecompile.cs`、`LauncherDownloaderExtras.cs`）：
  - 根因：`PrecompilePane.Loaded` 在首帧 XAML Tick 内同步调用 `LauncherNvidiaProfile.ProbeAsync()` → `Process.WaitForExitAsync()`，`.NET 8` 在 `[STAThread]` 主线程上经 `ProcessManager.HasExited` → `WaitHandle.WaitOne(0)` 触发 `combase!CoWaitForMultipleHandles` 泵送 Win32 消息，导致 `CoreMessagingXP!DispatcherQueueTimer` 重入同一 XAML 帧 Tick 触发 `E_UNEXPECTED` FailFast；同时隐藏的 `GameDirectoryPane.Loaded` 在首帧后台遍历大体积着色器缓存目录进一步拉长 I/O 竞争窗口。
  - 修复：`LauncherNvidiaProfile.ProbeAsync` / `RunProcessAsync` / `ApplyAsync` 与全部 `Process.WaitForExitAsync` 入口脱离 STA 线程执行；新增基于 `WaitForSingleObject(..., 0)` 的无泵送进程存活检测 `LauncherProcess.IsRunningNoPump` 替换 UI 线程上的 `Process.HasExited`；隐藏态的「预编译」与「目录」设置子页不再在启动首帧触发子进程探测或 20 万文件缓存扫盘；托盘释放内存的 `GC.WaitForPendingFinalizers()` 移出 UI 定时器线程。
- **修复可选组件（如 `larp` 必需的 `shaders`）偶发校验失败后被锁死 30 分钟的问题**（`MainWindow.Launch.cs`）：
  - 下载失败仅在同一次部署/启动点击流程内去重，不再持久化 30 分钟 `failed@` 退避，并自动清理旧版本遗留的 `failed@` 标记，用户重新点击「启动游戏」即可立即重试补齐组件。
- **合入社区 PR #83 / PR #84（感谢 @naixue2233）**：
  - 支持在「设置 → 目录 / 预编译」一键清理当前所选端口的着色器与管线缓存，含占用检测、路径保护、清理确认弹窗（已接入 `LauncherDialog.ShowSerializedAsync` 串行排队）与四语文案；
  - 仓库选择面板遮罩层保持纯色淡入动画消除闪烁，入场动画改用 `FillBehavior.HoldEnd` 避免中断后元素停留在半透明残留状态。

## 0.3.3.1 · 2026-12-12

- 版本：`0.3.3.1`，文件版本：`0.3.3.1`（正式 Release；合并此前撤包的 `0.3.3` 全部内容与自更新可靠性修复）。

- **6 端口数据驱动专项启动配置档引擎**（`launch-profiles.json`、`LauncherPortProfiles.cs`、`LauncherPortIniStore.cs`、`LauncherControlsIni.cs`、`LaunchParamsPane.PortProfile.cs`、`LaunchParamsPane.Keybinds.cs`）：
  - 内置 6 套经二进制实测核对的四语专项配置档，覆盖 **VODKA**（完整对齐 29 项图形 + 81 项高级引擎 + 30 项启动/主题/侧载配置 + `bindings.ini`）、**Larp-D**（三区含 HDR 与光线重建 + `bindings.ini`）、**ReVIctory**（含 `overlay.txt` / `bindings.txt`）、**Mandy**（`LEONIDA_*`）、**VIda**（仅覆盖式 `VICTORY_*` 叠加，保留底层调优变量）与 **Larp 上游**（含 `controls.ini`）；
  - 专项「启动参数」页支持分段导航、81 项高级引擎参数实时搜索与「仅看已修改」筛选、4 位小数鼠标灵敏度精度及交互式实时按键捕获面板；
  - 支持在线目录 `repos.json` / `version.json` 的 `launchProfile` 声明（内置 ID / `"none"` / `false` / `extends` 增量补丁 / 完整内联对象），未命中配置档的仓库（如 Darner 等）保持经典启动参数界面与启动行为 100% 不变。
- **首次启动专项配置弹窗与加载动画不断流**（`PortProfileFirstLaunchDialog.cs`、`MainWindow.Launch.cs`、`MainWindow.Themes.cs`、`MainWindow.Larp.cs`、`LauncherSettings.cs`）：
  - 命中专项配置档的端口在首次启动前弹出快捷配置窗，提供「保存并启动」「前往完整专项设置」「暂不设置，直接启动」三种操作；端口后续更新保持静默不重复打扰，仅在卸载端口后重置，升级启动器后对既有已部署专项端口补弹一次；
  - 可选组件下载弹窗（`RepositoryExtrasDialog`）、首次启动专项配置弹窗与 NVIDIA 着色器缓存提示弹窗现直接浮层覆盖在当前游戏加载动画之上，不再撕裂、中断或重启加载舞台，并同步保护 ESC 返回与 60 秒超时守卫。
- **插件层收尾修复合并（PR #81，感谢 @EMUMUI）**（`LauncherPluginHost.cs`、`LauncherPluginServices.cs`、`MainWindow.CustomRepository.cs`、`MainWindow.Overlay.cs`、`MainWindow.PluginSession.cs`、`PluginsPane.xaml.cs`）：
  - 纯 JSON 声明式插件组件正式展开为 `WidgetDescriptor` 进入主页画布与组件目录；幂等收口早退/强停后的启动会话；插件设置文件改用可逆 `Uri.EscapeDataString`（超长 ID 补 SHA-256 后缀）加锁落盘并将损坏文件备份为 `.corrupt-*`；插件设置页仅在画刷颜色真实变化时重建避免丢输入；浮层命中测试逐层控制保持空白穿透；移除零引用死代码 `src/Plugins/PluginUiRenderer.cs`。
- **内置原生弹幕插件（`com.launcher.danmaku`）全面升级**（`plugins/com.launcher.danmaku/src/*.cs`、`assets/whale/whale_{2,3,4}.png`、`tests/DanmakuChecks.*`）：
  - 同步接入哦鲸鲸回复全量直达跳转按钮（覆盖 9 个新增页面键）及思考 / 推理 / 输出阶段实时状态推进；
  - 引入原版 `dsh-go` 三套鲸尾精灵图（`whale_2.png` / `whale_3.png` / `whale_4.png`），还原四档形态速率与 320ms 平滑交叉淡变并消除状态刷新闪烁；同时在 `LauncherVI.csproj` 排除 `plugins/**/tests/**` 避免测试源码混入发布载荷。
- **自更新可靠性加固、启动失败自动回退看门狗与脱敏崩溃回执闭环**（`Updates/UpdateHealthReporter.cs`、`Updates/UpdateFeedClient.cs`、`Updates/UpdateWatchdog.cs`、`Updates/UpdateHelper/*`、`src/Engine/LauncherCrashReporter.cs`、`src/App/App.xaml.cs`、`src/MainWindow/MainWindow.{xaml,Updates,Themes}.cs`）：
  - 修复 `0.3.2.0 → 0.3.3.0` 升级握手期间 `UpdateHelper` 通过 `Process.MainModule` 触发的 PEB 竞态（改用 `QueryFullProcessImageNameW` + 重试、先建管道再起子进程、主程序握手移至后台线程并在插件/音频预热前完成）以及 `OverlayJournal.Rollback()` 遇锁文件立即中止导致半回滚坏包的问题（改为两轮非中止重试 + 原子替换，并将更新助手日志持久化至 `.launchervi-update-runtime/update-helper.log`）；
  - 新增 **15 秒更新后稳定性看门狗**（`pending-update.json`）：新版本启动失败或连续未通过观察期崩溃时自动触发 `UpdateHelper --rollback-pending` 全量原子回退至上一稳定版，并写入 `rollback-state.json` 屏蔽问题版本避免死循环更新；
  - 新增 **脱敏崩溃回执离线队列与延迟上报**（`LauncherCrashReporter`）：崩溃或自动回退时本地落盘严格脱敏（抹去本机用户名、目录与令牌/Cookie，≤32 KB）的匿名回执并在下次启动非阻塞上报至 `vi` / `vix` 私密待处理队列。
- **同步补齐全部新增界面的简体中文、繁體中文、English、日本語四语文案与配套发布/维护文档**。

## 0.3.2 · 2026-12-12

- 版本：`0.3.2`，文件版本：`0.3.2.0`（正式 Release）。

- **四源并发测速自动更新与更新源开关**（`Updates/trust.alpha.json`、`Updates/UpdateFeedClient.cs`、`Updates/UpdateTrustConfiguration.cs`、`MainWindow.Updates.cs`、`UpdatePane.xaml*`、`LauncherSettings.cs`）：
  - 启动器更新源扩展至 **4 个受信任 HTTPS 节点**（Cloudflare R2、`vi.ramirinko.top`、`vix.ramirinko.top`、GitHub Releases），检查更新时并发测速并优先从延迟最低的可用源拉取清单与更新包，失败自动按延迟序回退，且仅对 GitHub Release 资产放行受信任 HTTPS 跳转；
  - 更新页新增 **「自动测速」开关**（默认开启）：开启时展示四节点实时延迟与最快源；关闭后不再每次测速，支持直接点击四源胶囊固定首选源（不可用时仍自动回退其他源）。
- **NVIDIA 着色器缓存配置检测与一键应用（缓解 8 GB 显卡 `0x887A0005` 设备重置崩溃）**（`LauncherNvidiaProfile.cs`、`PrecompilePane.xaml*`、`MainWindow.Larp.cs`、`MainWindow.Launch.cs`、`MainWindow.Notifications.cs`）：
  - 支持双协议探测（`nvprofile` / `nv-profile`），覆盖 Larp / VODKA 系等使用自定义着色器堆的移植仓库；
  - 检测到驱动着色器缓存堆仍停留在默认 512 MB 时，提供启动前提醒弹窗（含「一键应用 / 暂不应用 / 不再提醒」）、预编译设置页状态与一键 UAC 提权应用卡片，以及命中 `0x887A0005` / `0x887A0006` 崩溃弹窗内的直接修复入口。
- **设置页视觉改版（关于 / 更新 / 存档）**（`SettingsPane.xaml*`、`UpdatePane.xaml*`、`LauncherRepositoryPane.xaml*`、`LauncherRepositoryPane.Saves.cs`）：
  - **关于页**：重排为品牌 Hero 卡片、4 项快捷外链条、创作者卡片、贡献者双列网格与开源/运行环境元信息卡，消除长用户名与窄屏元信息截断；
  - **更新页**：整合版本/渠道/状态与操作按钮为单张 Hero 主卡，内嵌四源测速与切换栏，并收紧下方「仓库更新」布局层次；
  - **存档页**：移除重复的「导出此档」按钮，将 8 项常用操作按语义清晰分组（标题栏 `刷新 / 打开目录`、已选存档栏 `设为默认 / 导出存档 / 删除`、备份与迁移卡 `立即备份 / 还原备份 / 导入存档`），并将「选择目录」收拢至底部路径条；
  - 同步补齐全部新增界面的简体中文、繁體中文、English、日本語四语文案。
- **插件层审计修复合并（PR #80，感谢 @EMUMUI）**：合入声明式插件加载、会话启动/退出记账、路径防逃逸与主题覆盖并发安全加固。

## 0.3.1.1 · 2026-12-11

- 版本：`0.3.1.1`，文件版本：`0.3.1.1`（正式 Release 热修复）。

- **插件跨线程改画刷安全修复（PR #79，感谢 @EMUMUI）**（`MainWindow.HomeCanvas.cs`、`LauncherPluginHost.cs`）：
  - `IThemeService.OverrideBrush` 现在可从任意后台线程安全调用，重绘统一通过 `DispatcherQueue.TryEnqueue` 合并排队到 UI 线程（并用原子标志防并发竞态），不再抛出 `COMException 0x8001010E`（`RPC_E_WRONG_THREAD`）或重入 `ApplyAppearance()` 导致栈溢出；
  - 主题通知期间收到的重绘请求记为 `_pendingRepaint` 并在通知结束后补刷一次，相同颜色与持有者写入直接跳过，避免逐帧重设调色板时的无效重绘。
- **补齐 VODKA / Larp 衍生仓库的管线索引与存档直挂识别**（`LauncherPipelineWarmup.cs`、`LauncherSaves.cs`）：
  - 将 `skuza-oss/vodka`、`recklessfish/CNF-Larp`、`Decbuan/Larp-D`、`Androtim/MiniXS`、`kodachromez/nerr-kodachrome` 纳入 `IsLarpRepo()` 识别，读取 `<cacheDir>/pipelines/created-pipelines.bin` 与 `blobs*` / `warm-manifest-v1.bin`，消除启动日志与诊断报告中误报「没有 `known-pipelines.bin` / `0 pipelines known`」的问题；
  - 同步将 `vodka` / `minixs` / `nerr` 纳入 `LauncherSaves.PortHints`（`UsesDirectDataDir`），与在线契约 `LARP_DATA_DIR={dataDir}` 的直挂存档路径保持一致。

- **插件层审计修复（三批，详见 `docs/plugin-layer-audit-2026-12-11.md`）**：
  - **边界收敛**：`IsLoadable` 放行「没有入口程序集、但带了 widgets」的声明式插件（此前该分支永远不可达，README 承诺的「一个 plugin.json 就能用」实际装不上）；`ActivateThemePack` 补 `theme.override` 检查；存储写权限改为每次现读（关掉开关立即生效）；`FolderFor` 找不到插件时返回空而不是回退到共享根；`UiNodeRenderer` 补空值兜底与深度/节点上限；`Guard` 接到 surface / overlay 创建点，失败计数真正开始工作。
  - **启动与退出记账**：新增 `MainWindow.PluginSession` 会话助手（`BeginPluginLaunch` / `MarkPluginSessionStarted` / `EndPluginSession`），自定义仓库启动、Series S 重试、Larp 恢复启动统一走它——此前自定义仓库完全绕过插件管线却仍会发出 Exited，重试则有 Started 无 Launching；强停与关窗时补发一次 `NotifyExited`（退出码 -1），插件不再永远停在 running。
  - **安全与语义**：Mod 文件操作改用 `LauncherPaths.TryResolveInside` / `HasReparsePoint`（修掉尾分隔符误拒与 junction 穿透），复制源限定为插件目录或数据目录；主题覆盖表加锁；总线注释改为「同步、在发布线程执行」并写明 64 000 字符截断；高对比度下忽略插件画刷覆盖；`LoadOne` 失败路径不再重复登记插件。
  - 验证：Debug 构建 0 警告 0 错误；`PluginManifestChecks` **73/73**（新增 4 条声明式插件用例）、`RepositoryBuildChecks` 303/303、`AdapterContractChecks` 55/55；实机替换本地构建后：后台线程压力插件 230 轮零 `RPC_E_WRONG_THREAD`、纯 JSON 插件成功加载（`已加载声明式插件（1 个组件）`）、`storage.write` 写入照常。

## 0.3.1 · 2026-12-11

- 版本：`0.3.1`，文件版本：`0.3.1.0`（正式 Release）。

- **启动体验优化**（`MainWindow.Launch.cs`、`RepositoryOptionDialog.cs`）：点击「启动游戏」不再自动弹出启动配置对话框，「由启动器覆盖游戏配置」默认关闭，用户仍可在「设置 → 启动参数」随时手动打开调整。
- **账号登录状态持久性与卸载注册表同步**（`LauncherAccountSession.cs`、`LauncherAccountClient.cs`、`MainWindow.Account.cs`、`SettingsPane.xaml.cs`、`LauncherUninstallRegistry.cs`）：
  - 修复隔夜开机遇到临时网络/代理波动时误清 7 天宽限期内可续期令牌导致强制重登的问题，仅在服务端明确拒绝或超过宽限期时清理令牌；
  - 新增有效令牌 `.bak` 兜底备份与过期账号昵称 / UID 友好提示（含四语文案）；
  - 启动时自动校准 Windows「应用和功能」卸载注册表 `DisplayVersion` 与当前热更新版本保持一致。
- **界面渲染优化（PR #78，感谢 @naixue2233）**：遮罩层改为纯色动画并移除画刷摘挂循环，消除开关抽屉 / 弹窗时的背景闪烁与残留方块，同时完整保留面板亚克力毛玻璃效果。

## 0.3.0.1 · 2026-12-11

- 版本：`0.3.0.1`，文件版本：`0.3.0.1`（正式 Release）。

- **创意工坊多仓库 Mod 安装弹窗**（`WorkshopPane.xaml.cs`、`WorkshopModDialogs.cs`）：「选择适配仓库」升级为「安装 / 管理安装」，支持多选已部署仓库一次安装、展开手动勾选其他已部署仓库，以及在同一弹窗内勾选补装或取消勾选卸载。
- **完整 Mod 系统 5 项能力升级**（`LauncherWorkshopStore.cs`、`LauncherWorkshopCatalog.cs`、`ModsPane.xaml*`、`LauncherRepositoryInstall.cs`、`LauncherRepositoryPane.xaml.cs`）：
  - **v2 多仓台账**：同一 Mod 支持跨多个已部署仓库独立登记与管理，自动兼容迁移旧版 v1 台账。
  - **仓库升级自动迁移 Mod**：更新端口仓库版本时自动保留并迁移已安装的 Mod 与启用状态，避免更新后重复手动安装。
  - **分仓独立启用 / 禁用开关**：可在「已安装 Mod」页按仓库粒度独立启停 Mod，无需整包卸载。
  - **进程占用检测与 `winmm.dll` 冲突保护**：安装、启停或卸载前自动检测端口进程占用，并在写入 `winmm.dll` 等注入入口时保护第三方非工坊文件不被误覆盖。
  - **本地 `.zip/.dll` 导入与实用联动**：支持导入本地 Mod 压缩包或单 DLL、一键打开 Mod 配置目录、首次安装/变更存档备份提醒，以及前置依赖 Mod 自动检测联动。
- **内置弹幕插件同步 `dsh-go` 思考状态与鲸尾动画**（`plugins/com.launcher.danmaku/*`）：同步 `dsh-go` 瞬时思考速度驱动的鲸尾摆动频率与一句话状态文案，补齐全阶段激活显示，并在流重连时自动清理陈旧状态。

## 0.2.6.5 · 2026-12-11

- 版本：`0.2.6.5`，文件版本：`0.2.6.5`（正式 Release）。

- **仓库更新跟随「同仓库同显卡品牌的最新版」**（`LauncherUpdates.cs`）：更新判定改用仓库面板同一套排序口径（目录自定义版本号优先、构建时间兜底），不再按版本名里的当天序号比较——此前已装最新的 `v1.3.1-rc.3` 会被序号更大的 `v1.3.1-rc.3-test1`（更早构建的测试包）误判成「有更新」。候选只看与已装构建同显卡品牌的版本，测试构建不当作更新推荐；点「更新」装的就是检查时算出的那个目标版本。
- **顶栏「N 个仓库可更新」直达新版本**（`MainWindow.PortUpdates.cs`、`LauncherRepositoryPickerPanel.xaml.cs`）：点击后打开首页仓库目录，进入对应仓库的版本页，选中并聚焦新版本。

## 0.2.6.4 · 2026-12-11

- 版本：`0.2.6.4`，文件版本：`0.2.6.4`（正式 Release）。
- **仓库更新全面切换至自有镜像目录**（`LauncherUpdates.cs`、`MainWindow.PortUpdates.cs`、`RepositoryManagePane.xaml.cs`）：仓库更新检查与下载改走 `api.ramirinko.top` / R2 目录，不再直连 GitHub Releases；修复「仓库」页着色器缓存显示 `0 B` 及按 GPU 兼容版本误报「有更新」的问题。
- **星探众测高精度遥测升级**（`LauncherFrameSampler.cs`、`LauncherBenchmarkCollector.cs`、`LauncherTelemetryClient.cs`）：
  - **WASD / 手柄方向键门控 + 进世界/编译期过滤**：需玩家前台 WASD（5 秒内按 6 次或单次长按 ≥ 1 秒）或手柄摇杆长推 ≥ 1.2 秒才开始计时记帧，且在菜单/加载（`draws/frame < 500`）与后台大量编译管线（`being made > 50`）期间自动暂停采样。
  - **全量画质与负载参数采集**：精准捕获实际内部渲染分辨率（`renderResolution`）、输出分辨率、DLSS/FSR 超分档位、HDR、光追（`rayTracing`）、XSX/XSS 主机档位（`consoleProfile`）、帧率上限与锁帧检测、卡顿率（`stutterPct`）、GPU 占用率（`gpuBusyPct`）、专用显存与共享内存溢出峰值（`peakSharedVramGb` / `vramStreamPressure`），以及无管理员权限时的 P99 1% Low 兜底。
  - **双帧率与误报修复**：移除 `nvngx_dlssg.dll` 预加载模块扫描导致的假阳性插帧判定；真实开启帧生成时同时区分原生帧率与输出帧率。
- **众测隐私授权弹窗与构建同步修复**（`MainWindow.Telemetry.cs`、`SettingsPane.xaml`、`tools/Sync-InfoHostPayload.ps1`）：更新隐私授权弹窗与设置页采集范围说明（`ConsentVersion = 2`）；修复开发增量构建时未覆盖旧版 `LauncherVI.InfoHost.*` 的问题。

## 0.2.6.3 · 2026-12-11

- 版本：`0.2.6.3`，文件版本：`0.2.6.3`（正式 Release）。
- **修复默认安装目录热更新自锁**（`LauncherPaths.cs`）：`EnsureDataOutsideInstallation` 仅拦截数据目录等于或位于安装目录内部，放行 Inno Setup 默认安装布局（`%LOCALAPPDATA%\LauncherVI\app` 位于默认数据目录 `%LOCALAPPDATA%\LauncherVI` 内），同时数据迁移时自动跳过 `app\` 目录。
- **修复运行游戏后自动最小化异常退出**（`MainWindow.Launch.cs`、`MainWindow.Sizing.cs`）：改用 `Low` 优先级 Win32 `ShowWindow(SW_SHOWMINNOACTIVE)` 最小化并在最小化期间跳过 `OverlappedPresenter.IsMaximizable` 变更，消除 `CoreMessagingXP.dll` `0xC000027B`（`E_INVALIDARG`）崩溃。
- **性能帧率采集排除管线预编译期**（`LauncherFrameSampler.cs`、`LauncherBenchmarkCollector.cs`）：新增零注入 `PlayerActivityGate`，在游戏窗口处于前台且玩家首次于 5 秒内输入至少 3 次键盘按键或手柄操作后才开启帧率采样，直至游戏结束，避免管线预编译与加载等待污染帧率样本。
- **插件契约升到 v6（纯增量，v1–v5 插件照旧加载，感谢 @EMUMUI #74）**：`IPluginHost` 新增 `ShowNotice` / `CopyToClipboard` / `Files` / `Bus`，`IThemeService` 新增主题包安装 / 卸载；`LauncherPowerShell` 兜底补充 Microsoft Store 版 PowerShell 7 路径。

## 0.2.6.2 · 2026-12-11

- 版本：`0.2.6.2`，文件版本：`0.2.6.2`（正式 Release）。
- **星探众测真实帧率、1% Low 与峰值显存采集**（新增 `LauncherFrameSampler.cs`，更新 `LauncherBenchmarkCollector.cs`、`MainWindow.Launch.cs`）：
  - **零注入高精度 ETW 帧率采样**：使用纯 Win32 原生 ETW 实时订阅 `Microsoft-Windows-DXGI` Present 事件（跳过前 15 秒预热期），零 DLL 注入、零第三方依赖，精准计算 `AvgFps`、`1% Low` 与 `0.1% Low`；
  - **零权限兜底 FPS 采样**：无 ETW 权限时自动从游戏窗口标题栏与端口 stdout 日志提取实时 FPS / 帧时间计算平均帧率与 1% Low；
  - **零权限进程峰值显存采样**：通过 Windows 原生 PDH `GPU Process Memory → Dedicated Usage` 每 5 秒采样游戏进程专用显存峰值并上报至官网 `/stats/` 大盘。
- **在线心跳附带启动器版本**（`MainWindow.GreetingProfile.cs`）：心跳请求头附带 `X-Launcher-Version`，驱动官网 `/stats/` 实时在线来源与启动器版本分布饼状图。

## 0.2.6.1 · 2026-12-11

- 版本：`0.2.6.1`，文件版本：`0.2.6.1`（正式 Release 热修复）。
- **自动清理旧版自由画布插件**（`LauncherPluginHost.cs`）：启动时自动检测并删除安装目录与数据目录中热更新残留的旧版 `com.launcher.canvas`（及 `com.launcher.portwatch`）插件目录与禁用列表残留；即便目录位于受保护路径暂无法删除，也会在加载阶段硬拦截不加载、不显示，彻底避免与内置原生小组件冲突。

## 0.2.6 · 2026-12-11

- 版本：`0.2.6`，文件版本：`0.2.6.0`（正式 Release）。
- **首页原生小组件系统（替代自由画布插件）**（`src/Widgets/`、`SettingsPane.Widgets.cs`）：
  - 移除旧版自由画布插件，在主程序内置原生响应式 WinUI 3 小组件画布，支持随窗口比例自适应排版、自由拖拽定位与顶部一键「锁定排版」，并保留 `IWidgetProvider` 接口供第三方插件注册自定义小组件。
  - **PortWatch 可玩性榜单**：内置在线人数显示、冠军皇冠加粗主卡与第 2 / 3 名双列紧凑排布；
  - **仓库 FPS 估算**：实时联动当前选中仓库，融合 PortWatch 与官网众测数据（含 GPU 跑分归一化换算），无数据时自动隐藏不占位；全链路自动跟随启动器代理设置。
- **星探众测计划与星探飞船上报弹窗**（`MainWindow.Telemetry.cs`、`LauncherBenchmarkCollector.cs`、`InfoHost`）：
  - 首次启动或旧版升级弹出原生 WinUI 3 隐私授权弹窗，展示实时已加入人数与原生「星探」金属徽章，可在「设置 → 账号」随时开关；同意并登录官网账号后自动点亮并装备「星探」头衔与星探紫弹幕主题色，关闭时自动收回。
  - 零驱动 SMBIOS Type 17 内存规格采集（DDR 代际 / 频率 / 通道）与零注入游戏运行遥测（分辨率、显示模式、峰值内存、超分/帧生成探测、脱敏崩溃摘要），仅在游戏运行 ≥ 10 秒退出后静默上报。
  - **InfoHost 星探飞船进度弹窗**：沿用原生 InfoHost 壳体与滑入滑出动效，叠加星探紫慢速呼吸贴边描边与进度条流光扫光，标题实时显示 `星探飞船收集中（xx%）`，跟随真实采集、查日志与发报阶段推进。
- **游戏启动自动最小化到任务栏 & 退出自动恢复**（`MainWindow.Launch.cs`）：游戏窗口就绪后启动器自动最小化到任务栏释放渲染与前台资源，游戏退出后自动恢复窗口。
- **设置面板重组与窗口体验升级**（`SettingsPane`、`LauncherWindowBounds.cs`、`MainWindow.Sizing.cs`）：
  - 「个性化」下方新增「小组件」独立设置页；
  - 「通用」移除冗余数据目录、旧版缓存与首页信息卡片，新增默认开启的「记住上次窗口大小与位置」，并将「界面缩放」移入通用；
  - 窗口比例新增「自由」模式（含防内容挤压最小尺寸保护）；「端口更新」更名为「仓库更新」并合入「更新」页。
- **视觉材质与交互修复**：
  - 首页小组件、仓库选择按钮、弹幕按钮与画面参数按钮全面适配 Mica / Acrylic 透明材质；
  - 修复任务栏托盘右键重复弹出双菜单与点击外部不收回的问题；
  - 修复在弹幕中切换佩戴身份标签后主界面昵称旁徽章不实时刷新的问题；
  - 修复冷启动偶发弹幕「弹」按钮未挂载的问题。

## 0.2.5.1 · 2026-12-10

- 版本：`0.2.5.1`，文件版本：`0.2.5.1`（正式 Release 热修复）。
- **修复托盘恢复后点关闭无法退出进程**（`MainWindow.Tray.cs`）：修复收进托盘再打开主窗口后，点击右上角 `X` → 「关闭程序」时进程未退出的问题（改在下一帧安全退出主窗与 `Application.Current.Exit()`，并取消后台生命周期令牌）。
- **修复高 DPI 下托盘右键菜单底部被裁切**（`LauncherTrayMenu.cs`）：按窗口实际 DPI（`GetDpiForWindow`）换算物理像素尺寸并自适应跟随当前深浅主题重建菜单，彻底解决「设置」「退出」条目在 150%/175% 缩放屏下被截断的问题。

## 0.2.5 · 2026-12-10

- 版本：`0.2.5`，文件版本：`0.2.5.0`。
- **匿名设备安装统计与仓库部署排名上报**（新增 `LauncherTelemetryClient`）：读取本机 `MachineGuid` 加盐计算 64 位 SHA-256 哈希（不上传原始机器码，同设备重复打开自动去重），启动时静默上报安装计数至官网 `/api/launcher/telemetry/install`，仓库部署完成后上报至 `/api/launcher/telemetry/repo-deploy`，驱动官网首页实时滚动安装计数器与社区仓库部署人数排名。
- **`ramirinkovi://` 深度协议扩展与创意工坊安全确认导入**（扩展 `LauncherProtocol`、`LauncherSingleInstance`、`MainWindow.Protocol`，新增 `LauncherWorkshopImport`）：
  - 支持从新版官网与创意工坊一键唤起 `ramirinkovi://repo/<owner>/<name>`、`ramirinkovi://theme/<id>`、`ramirinkovi://plugin/<id>` 与 `ramirinkovi://mod/<id>`；
  - 已运行实例通过单实例命名管道无缝接管并前置窗口，弹出原生 WinUI 3 `ContentDialog` 展示来源、作者、权限/适配仓库与 SHA-256 摘要，经用户确认后仅从白名单官方域下载、校验 SHA-256 与防路径穿越解压导入。
- 补齐 `tests/version-display/Checks.cs.in` 深度协议正反例与路径穿越拦截校验。

## 0.2.4 · 2026-12-10

- 版本：`0.2.4`，文件版本：`0.2.4.0`。

- 弹幕插件里的身份标签改成直接问宿主要（插件契约 v5 的 `IPluginHost.Badges`）：以前弹幕卡片自己画了一份
  静态渐变徽章，没有主界面那枚的金属薄膜动效，所以「标签不会动」。现在用的是同一枚控件，动效、Win11 / Win10
  圆角与高对比度策略全部跟主界面一致；认不出的 `rankId` 仍退回自绘。`contractVersion` 3 → 5。
- **身份标签跟着弹幕字号缩放**：`IRankBadgeService` 新增带默认实现的
  `Create(rankId, colorId, fontSize)`（契约仍为 v5，旧两参路径二进制与行为不变）。`LauncherRankBadgeData`
  加了 `FontSize`，按 8–16 钳制后行高 ×1.16、左右内边距 ×0.28、上下 ×0.11、圆角 clamp 2–3.5 等比缩放；
  弹幕里传 `0.84 × 头部字号`（默认约 9.7 DIP，总高 15.5 DIP，略低于 18 DIP 头像，对齐官网
  `.danmaku-rank` 的 15–16px）。主界面 `44px` 大昵称那枚传 12 DIP，总高 18.5（原常量算出 19），
  差 0.5 DIP 属于公式统一后的必然结果，没有为它单开分支。
- **共创徽章恢复随色**：`DanmakuChip.BuildBadge` 重新把 `colorId` 透传给宿主（此前只传了 `rankId`），
  `LauncherRankBadgeStyles` 里那 13 种共创金属随色方案重新生效。
- **新增「AI 纪委」金属箔样式**：`ByRank["ai"]` 按官网 `danmaku.css` 的色值实现，四语文案键 `rankAi`
  （AI 纪委 / AI 紀委 / AI Mod / AI 委員）。`LauncherPreferenceLabels.IsTitle("ai")` 保持 `false`，
  玩家个人资料里仍选不到，只有弹幕身份走特判构造。
- **思考徽章不再是「雷霆椭圆」**：`DanmakuTheme.PillRadius` 改为按实际高度折半（方角模式返回 0），
  徽章头行用 `SizeChanged` 动态重算，全仓库不再有 `CornerRadius(999)`；徽章内换成短阶段名
  （思考中 / 等待回复 / 输出中 / 调用工具中 / 查看技能 / 等待重试），字号 `10.5 × 缩放`、
  鲸尾 `18 × 14.4 × 缩放`。
- **鲸尾改 Alpha 掩码动态染色**（新增 `DanmakuWhaleAnimation`）：首次使用时从 `assets/whale` 的
  60 帧 28×28 PNG 解出单通道 Alpha（约 47 KB），按颜色懒合成预乘 BGRA 位图并保留最近 3 套颜色，
  换深浅色 / 高对比度即时换肤。此前帧是按深色预染的 `#D0E8FF`，叠在浅色主题 `#E8F1FD` 上对比度只有
  1.15:1，等于看不见。关动效、系统减弱动态或资产缺失时切回官网同源矢量鲸尾，且不起 50ms 定时器。
- **输入框上方详细思考框**：完整解析 SSE `activity` 载荷（`turnStartedAt` / `phaseStartedAt` /
  `rateLimited` / `cps` / `firstThinking` / `toolName`），移植官网的 7 种阶段标题、固定副标题、
  4 秒确定性轮播副标题池（夜间 / 长考 30s·1m·5m / 首次思考 / 周末）、`本轮 / 本步 m:ss` 计时与
  多问 `×N` 汇总。打开历史 / 样式 / 管理 / 艾特浮层时自动隐藏，`LayoutEverything` 按
  输入栏 → 思考框 → 复核轻浮窗 → 弹幕区 逐层让位；AI 回复到达、消息撤回或 125s 兜底时清理。
- **`@` 艾特补全**：删掉空查询短路（只敲 `@` 必然「没有匹配」的根因），候选缓存 60s → 8s
  （空查询 5s），在线心跳 45s → 20s（此前正好撞上服务端 45s 在线 TTL，每轮都会短暂掉进离线分组），
  防抖 220ms → 140ms，按官网 `BEFORE_MENTION` 规则判触发（`abc@`、`test@a` 不误触发）。
  候选改在线 / 离线分组 + `弹幕纪委` 徽章 + 离线行降权，`PointerPressed` 取代会丢事件的点击，
  拖滚动条或点弹窗空白不再误关，上下键只在可用项之间移动并自动滚入视口。
- **接入网页那套弹幕管理**：`/api/launcher/danmaku/status` 读 `canModerate` / `staff` / `gold`，
  底栏出现暖金 `管` 徽章（普通账号、未登录、降权后完全不可见），管理面板分「人工复核」「禁言管理」
  两个 Tab；新增共用禁言时长弹窗（8 档 + 自定义 1–4320 小时 / 1–180 天，默认 30 分钟），实时弹幕与
  历史卡片右键都挂「管理封禁…」。待复核优先走 `/api/launcher/danmaku/admin/events` SSE，未部署或
  连续断线自动降级 20s 轮询（非前台 60s）。权限撤销四条对账路径：心跳每 3 拍（约 60s）、SSE 401/403、
  轮询 `NotPermitted`、每次打开面板；瞬时 429 / 5xx 只记日志，不再误当作降权把入口收掉。
- **思考计时、WinUI 管理图标与长连防掉线**：
  - 修复不带 `activity` 的 `ai-thinking` 帧把 `TurnStartedAt`/`PhaseStartedAt` 填为 `0` 且阶段退回 `waiting` 导致计时卡死在 `本轮 0:00`、副标题永久停在 `等候首字` 的问题（现对齐站点 `danmaku.js:506`，默认走 `thinking` 并沿用本地起算时间）；同步读取 SSE 握手 `Date` 头与帧到达时刻对齐服务端时钟偏移，定时器改 250ms 采样 + 整秒去重并保证显示态必启定时器。
  - 底栏管理入口按 WinUI 3 原生风格重绘：去掉暖金圆底「管」字，改为与历史（`↑`）/ 样式（`🎨`）统一的 30×32 Subtle IconButton + Segoe MDL2/Fluent 盾牌轮廓图标（`\uEA18`），有待复核时轻点亮图标并挂右上角 WinUI `InfoBadge` 风格数字角标，同时纳入底栏展开/收起贝塞尔动画。
  - 弹幕长连稳定性与登录态同步：`SocketsHttpHandler` 开启 25s HTTP/2 KeepAlive Ping；`DanmakuStream` 监听系统网络变化立即唤醒重连、缩短死链检测至 60s（退避 1/2/4/8/15/25s），断连时输入框提示「弹幕重连中…」且重连后立即对账权限；宿主 `PluginAccountService` + `MainWindow.Account` 接入单飞 401 抢救：收到 401 时先静默续期（GET 请求无缝重试一次），仅在服务端明确拒绝续期时同步退回未登录态，临时网络抖动不踢下线。
  - 按 Enter 发送弹幕后不再丢焦点：发送中改为 `IsReadOnly = true`（不禁用正在持焦的 `TextBox`），发送结束后若输入框仍展开且未打开其它浮层则把焦点归还输入框。
- 验证：`LauncherVI` Debug 0 警告 0 错误；`PluginManifestChecks` 69/69、`RepositoryBuildChecks` 303/303、
  `AdapterContractChecks` 55/55 通过。
- 验证（本批）：`LauncherVI` Debug 0 警告 0 错误（25.24s）、插件 `LauncherV.Danmaku` Debug 0 警告 0 错误、
  `PluginManifestChecks` 69/69 全过。**未启动真实 GUI**：`管` 入口、管理面板、思考框、`@` 弹窗的视觉与
  交互仍需真机验收（深色 / 浅色 / 高对比度、Win11 圆角 / Win10 方角、最小宽度窗口、权限撤销与
  `/admin/*` 未部署时的降级）。

## 0.2.3 · 2026-12-10

- 版本：`0.2.3`，文件版本：`0.2.3.0`。发布标签从这一版起不带 `-alpha` / `-rc` 后缀，`0.2.3` 对应四段 `0.2.3.0`。
- 版本列表排序改为**自定义版本号优先、构建时间兜底、版本名最后**。版本名 `20261209_8` 只是「当天第 8 次
  构建」，补发 AMD / Arc 包时序号被填得比语义版本更靠后，于是更旧的 `v1.3.0-amd-rc.2` 压在新发布的
  `v1.3.1` 上面，看着像「正序」；NVIDIA 那条线序号和发布时间刚好一致，所以只有 AMD / Intel 暴露出来。
  仓库页的版本下拉改成同一口径（之前直接按目录顺序）。`RepositoryBuildChecks` 新增 6 项（303/303）。
- 仓库版本列表改为**跟随右上角选中的显卡牌子**（原先按本机实测适配器判断：笔记本核显 + 独显同时存在时，
  列表里会同时留着 `arc` 与 `nvidia` 版本，选 NVIDIA 也看不出为什么，像是没接上）。选 NVIDIA 就只留
  NVIDIA 构建，通用构建仍算可选，**已部署的版本永远保留**；仓库页的默认构建也按选中牌子挑；装机前的
  兼容闸仍按真实适配器（浏览口径与放行口径分开）。空态文案改为「没有适配所选显卡的版本」（四语）。
  `RepositoryBuildChecks` 新增 10 项（297/297）。
- 仓库选择器：底栏「自定义仓库」左边新增刷新按钮，重新拉取仓库目录（复用原有加载路径，没有另写请求）；
  刷新中按钮禁用并显示进度环，失败时在底栏说明行给出原因（HTTP 码 / 超时 / 断网 / 目录格式），
  并保留上一次的列表而不是清空（以前失败会把列表清成空表，看着像数据丢失）。
- 首页仓库列表新增未读「New」红标：按仓库指纹（版本标识、自定义版本号、构建时间、可用构建数）与
  `<数据目录>\repository-seen.json` 里「上次看到」的快照比较，有更新且未点开时在仓库名右侧显示红色小胶囊；
  点开该仓库（进版本页）即视为已读并写回快照，手动刷新命中新变化会重新点亮。目录里首次出现的仓库
  只记基线、不打标记。标记用 10px 半粗、字距略宽、13% 同色底 + 1px 描边，行高不变。
- 仓库行「可部署 / 已部署」标签改用调色板语义色（可部署 = 强调色、已部署 = 低饱和绿、New = 红），
  按标签自身淡底算到 ≥4.5:1，不再借用系统警示色（浅色模式下那片黄几乎看不清）；深浅色各一套起点，
  换主题色跟着走，高对比模式走同一道闸。
- 仓库行状态标签的版本号改用自定义版本号（`RepositoryVersion.DisplayName`），与点开后的版本列表一致，
  不再显示 `20261203_1` 这类内部标识；目录没写自定义版本号时回落到内部标识。
- 弹幕插件（`com.launcher.danmaku` 1.2.0）：
  - **历史弹幕支持右键菜单**：历史面板每条卡片都带 `MenuFlyout`，能力集合与在屏卡片一致 —— 点赞、引用回复；
    做不到的项（管理公告不能点赞、关掉「允许发送」后不能引用）显示为禁用而不是隐藏。菜单开着期间
    历史列表不吃滚动与点击穿透，一次右键只发一声 `selected`；子菜单把父浮层连带关掉时，点完赞会把
    历史面板放回来（「引用」是故意收起的）。站点没有撤回 / 删除弹幕的接口，本轮没有新增该项。
  - **样式与「设置 → 账号 → 同步网站弹幕偏好」收敛成一份数据**：插件 🎨 面板不再自己保留一份样式，
    颜色与身份标签一律读写 `/api/launcher/preferences` 的 `color` / `rankTags`。新增 `DanmakuPreferenceHub`：
    15 秒 TTL 缓存 + 单飞读 + 写穿（保存成功即以服务器回执回填缓存），失效点覆盖保存成功、账号切换、
    TTL 到期、心跳发现服务端值变化、样式面板打开。插件里改 → 启动器设置页与账号色块 / 主题色跟着变；
    设置页改 → 打开 🎨 立即重读、心跳 45 秒内生效、发送前按 TTL 保鲜。
  - **离线 / 未登录 / 5xx 明确回落**：未登录不发请求并提示先登录；离线与 408/429/5xx 把这一笔排进
    「待同步」（最后一笔覆盖，恢复后自动补发，不静默丢），面板如实说明；400/403 不排队、回滚到服务器值
    并显示站点给的原因；401 提示重新登录。读失败不改缓存，面板显示上次读到的值并标注「当前离线」。
  - 四语文案补齐：偏好面板标题与状态、「已排队」「离线显示上次值」、身份标签显示名（站长 / 管理 / 纪委 /
    共创 / 星探 / 罪都，原先硬编码中文）。
- 文案：`launcher-strings.json` 四语各新增 8 个键（`repositoryPickerRefresh*` 7 个 + `repositoryNewBadge`），
  资源已重压。
- 验证：`LauncherVI.csproj` Debug 构建 0 警告 0 错误；`RepositoryBuildChecks` 287/287、
  `AdapterContractChecks` 55/55、`PluginManifestChecks` 69/69 通过。仓库面板与弹幕面板的真机观感
  （深浅色、New 胶囊手感、右键菜单）未做逐项肉眼验收。
- 合并 PR #71（`@EMUMUI`，插件契约扩充至 v4）：
  - `IPluginHost` 新增 `Theme` / `Storage` / `System` / `Events` / `Mods` / `HasCapability`；`Window` 仍是 `IHostWindowState`（只多一个 `ShowNotice`），已编译的旧插件不受影响。另新增 `IModProvider`、`ILaunchObserver`、`IThemeService` 等接口。
  - **主题**：插件可读外壳调色板（`ThemeSnapshot`），订阅主题变化并用 `OverrideBrush` 替换单个画刷，覆盖值随插件设置持久化。
  - **Mod 与启动钩子**：启动前可贡献参数、环境变量与受限于游戏目录内的文件操作，并支持启动前/已启动/已退出回调。
  - **能力与开关**：清单 `capabilities` 成为白名单；设置 → 插件新增「插件能力」卡片，三项敏感能力可逐个关闭并立即生效。
- 版本：`0.2.2-alpha.8`，文件版本：`0.2.2.8`。
- 合并 PR #70（`@fhaaaxxx`，`fix/preflight-incomplete-scarlett-folder`）：
  - 启动前拦截「只有主程序 `game_scarlett_master.exe`、没有任何 `.rpf` 归档」的残缺游戏目录，并新增 `FindArchiveSetBeside` 自动定位并排文件夹里的整套归档与缺失的随附标题 DLL（修复 #65 启动即崩 `0x80000003 at larp-image-*.dll+0x2237178`）。
  - 崩溃诊断新增 `Failure.CommitExhausted` 识别 Windows 提交内存（RAM + 页面文件）耗尽（`os error 1455` / `ERROR_COMMITMENT_LIMIT` / `commit headroom fell below`），不再误判为 `0xC0000409` 安全 Cookie 破坏或盲目降 `--stream-budget` 重启；`crashes.log`、端口日志与转储副本按本次进程启动时间与记录头分块过滤，避免旧崩溃偏移串台。
  - 验证：`RepositoryBuildChecks` 281/281 通过、`LauncherVI.csproj` Debug 构建 0 警告 0 错误。
- 版本：`0.2.2-rc.7`，文件版本：`0.2.2.7`。
- 修复 `larp` 全系（`larp` / `larp-amd` / `DelusionFix` / `CNF-Larp`）、`ProjectLeonida/mandy`、`ReVIctory`、`foxhound`、`jaxe` 等端口的存档发现、导入导出、备份与启动同步失效问题：
  - `LauncherSaves` 通用支持 `*_DATA_DIR` 直接布局（`<*_DATA_DIR>/<titleId>/saves`）与传统 `*_HOME` 布局（`<*_HOME>/data/<titleId>/saves`），并把 `larp` / `jaxe` / `foxhound` 纳入历史全局目录扫描；
  - `LauncherVersionContract` 为契约未声明 `<PREFIX>_DATA_DIR` 的端口自动补齐 `<DataDir>\data`（保留 `larp` / `mandy` 原有契约值），防止仅识别 `*_DATA_DIR` 的端口逃逸至 `%LOCALAPPDATA%\<port>\data`；
  - 存档管理页优先展示当前仓库实际生效目录的存档（确保可检测到游戏内新建存档），未手动锁定存档路径时按 `槽位 ID + 标题 + 大小` 去重补充其它目录差异存档并精准标出「当前存档」，同时修复备份按钮未随当前仓库切换目录的问题。
- 版本：`0.2.2-rc.6`，文件版本：`0.2.2.6`。
- 修复退出诊断把「Windows 提交内存（RAM + 页面文件）耗尽」误报成 `0xC0000409 安全 Cookie 被改写或快速失败`：
  - `LauncherLarpLaunch` 新增 `Failure.CommitExhausted`，识别 `os error 1455` / `ERROR_COMMITMENT_LIMIT` / `commit headroom fell below` / `0x800705AA` / 「页面文件太小」，弹窗改为直接说明系统提交内存不足并建议把页面文件调大（四语文案）；
  - 这类崩溃不再自动用「降低 `--stream-budget`」重启一次：提交内存不会因为显存预算变小而变多，重试只会在两三分钟后再崩一次；
  - `0xC0000409` 的退出说明补上「`abort()` / `__fastfail`，以及日志里出现页面文件不足时先查提交内存」。
- 崩溃证据（`crashes.log`、端口日志、转储副本）改按本次进程的启动时间过滤：不再把上一次运行留下的旧崩溃记录安到本次崩溃上（此前的 30 分钟宽窗口会让 `0x80000003` 旧偏移串台）。
- `crashes.log` 解析改为按每条记录的 `unix time` 头分块，并且只接受本次启动之后的块：最新一条只有「host GPU failure」、没有 `unhandled exception` 时，不再把上一块的 `#0` 偏移当成本次证据。
- 「内存分配失败」的弹窗文案补上处置顺序：先降纹理质量/分辨率，日志里同时有 `commit headroom / os error 1455` 时则是页面文件不足。
- 修复 `larp` 游戏内超分与主机档位被启动器锁死：`LauncherLarpLaunch.Prepare` 仅注入 `LARP_DLSS_PATH` / `LARP_FSR_PATH` 让端口自动发现组件，不再强行注入 `LARP_UPSCALER` 或 `--console series-s --stream-budget`，让玩家在游戏内菜单自由切换 DLSS / FSR 与 Series X/S。
- 新增退出码 `78 (0x4E)` 诊断说明：明确提示显卡硬件不支持 DX12 SM 6.6 的 Mesh Shaders / SV_Barycentrics（如 GTX 10 系、RX 5000 / Vega 与多数核显）。
- 修复启动前归档预检把「只有主程序、没有任何归档」的游戏目录当成「别的游戏」放行（issue #65 的 `0x80000003 at larp-image-*.dll+0x2237178`）：
  - 目录里已经有 `game_scarlett_master.exe` 时，一个 `.rpf` 都没有即判定为目录不完整，启动前直接拦下，不再等 larp 在 System Init 阶段绑定失败后弹出「运行时不支持」；
  - 主程序与 Xbox 本体分成两个包、解到并排文件夹时，预检会指出整套 `.rpf` 在隔壁哪一层，并点名缺的随附标题 DLL（日志里的「0 title, N missing」）——这两样缺任何一样都会让标题在初始化阶段触发断点；
  - 退出对话框对 `0x80000003` 的说明补上「System Init 立即崩溃先查随附标题 DLL」这一条。
- 版本：`0.2.2-rc.5`，文件版本：`0.2.2.5`。
- 预编译容错与诊断增强：
  - 预编译进程非 0 退出时默认记录 `warn` 并继续启动游戏（不拦启动、不误打已预热标记），仅在契约显式声明 `requireBeforeLaunch: true` 时终止启动；新增 `0xC0000135`、`0xC000007B` 与 `no recorded pipeline catalog` 人话日志提示，并将 `DelusionalWizard/DelusionFix` 纳入 larp 家族识别。
- 合并 PR #69（`@Taffy-yffaT`）：
  - 下载与 extras：非 GitHub 自建 CDN（如 `dl.ramirinko.top`）不再误拼接 `ghproxy` 镜像；新增按显卡厂商智能跳过不适用组件（N 卡跳过 `fsr`、非 N 卡跳过 `dlss`）与带体积说明的三按钮弹窗；归档缓存上限由 500 MB 提升至 2048 MB。
  - 崩溃诊断与设置提示：`crashes.log` 改为 `RegexOptions.RightToLeft` 取最新一次崩溃证据（修复 #65 报旧地址）；补齐随附标题 DLL 预检；设置页与启动参数浮层新增 `dlss` / `fsr` 组件未安装或已跳过提醒（#63）。
  - 工程与打包：`Compress-Resources.ps1` 幂等化不再无故改写 `.gz`；`Build-Portable.ps1` 与 `Test-InstalledRuntime.ps1` 补齐自包含运行时强校验并新增手动便携版构建工作流（#67）。
- 合并 PR #68（`@Taffy-yffaT`）：
  - 修复主页仪表卡片、自由画布与侧边设置栏重叠；设置页抽屉与标签切换迁移至 Composition 动画；修复项目选择器打开闪烁；仓库卸载新增文件/目录删除进度条；弹幕新增右侧气泡飘出与持续循环模式。
- README 版本徽章改为跟随最新 GitHub Release（含预发布）。
- 验证：`RepositoryBuildChecks` 272/272、`EngineOperationsChecks` 64/64、`PluginManifestChecks` 57/57、`PrecompileProgressChecks` 全部通过，`LauncherVI.csproj` 编译 0 警告 0 错误。
- 版本：`0.2.2-rc.4`，文件版本：`0.2.2.4`。
- `larp` 管线预热、实时进度与缓存复用：
  - 新增 `larp` 跨版本共享管线缓存目录（未开启「版本隔离」时默认复用同仓库缓存），升级版本自动识别本地已有 `shaders/` 或 `blobs*` / `warm-manifest-v1.bin`，不再无谓退回「编译着色器」。
  - 新增社区预置管线清单（`drawn-pipelines.txt`）按行去重无损合并与内容哈希结算，保留本地已有记录并自动同步新增条目。
  - 新增 `larp` 实机运行日志管线进度解析（`listed=N queued=M` 与每 5 秒输出的 `(N being made)`），在启动器加载界面实时显示编译进度。
  - 新增预编译/管线预热半成品中断防护（`.launcher-shaders-incomplete` / `.launcher-pipelines-incomplete`）：中途按 Esc 取消或异常退出后不再把半成品缓存或半截 `warm-done.txt` 误判为「已就绪/已预热」，下次启动自动接着补完。
- 诊断与显存预检修复：
  - 合并 PR #64（`@asppithug`）：`LauncherTitleDumps.Find` 同时扫描旧布局 `data/<titleId>/temp` 与 `larp` 的直接数据目录 `<LARP_DATA_DIR>/<titleId>/temp`，避免漏收 `.dmp` 与 `.crash.log` 崩溃上下文，并处理同名冲突。
  - 合并 PR #62（`@asppithug`）：NVIDIA 着色器堆预检容忍 Windows 略低于标称值的显存上报（如 8 GB 卡报 8151 MiB）。
- 验证：`PrecompileProgressChecks` 全部通过，`RepositoryBuildChecks` 264/264 通过，`LauncherVI.csproj` 编译 0 警告 0 错误。
- 版本：`0.2.2-rc.3`，文件版本：`0.2.2.3`。
- 原生弹幕插件全面对齐网站原版并完成四路代码审计加固：
  - 接入启动器账号弹幕通道（`/api/launcher/danmaku/*` 与 `/api/launcher/preferences`），登录后以真实账号头像、角色徽章、自选气泡颜色及 `1群`–`8群` 群标签发言；服务端未部署时按 5 分钟 TTL 自动回落公开通道。
  - 新增弹幕样式面板（`🎨`）、在屏右键菜单（点赞 / 引用回复）、历史面板每条卡片 `引用` 按钮与引用预览条、展开预载 `/recent` 错峰回放、45 秒在线心跳、历史实时插队/点赞同步/撤回移除、`event: availability` 实时开关与 202 含链接审核轮询。
  - 渲染真实成员头像（按来源分键缓存 + 60 秒失败冷却）、群标签、正文可点击 `Hyperlink` 与 AI 回复来源链接胶囊；`allowSend` 默认开启，控制条按主窗口布局对齐。
  - 修复点赞时气泡位置漂移与飘心错位（全量迁至 `Visual.Translation` + `LinearEasingFunction`，包括「哦鲸鲸思考中…」行）；修复思考中 50ms 定时器与视觉树泄漏、中文/日文输入法组合回车误发、`async void` 与后台 `TryEnqueue` 竞态崩溃、SSE 退避顺序与 95 秒读空闲看门狗、清空 `streamUrl` 误重置全部设置、头像 URL 协议校验、`@` 补全缓存乱序与浅色主题可见性等 P0/P1 问题。
  - 验证：`LauncherV.Danmaku.csproj` 与 `LauncherVI.csproj` 编译 0 警告 0 错误，`PluginManifestChecks` 57/57 通过。
- 版本：`0.2.2-alpha.2`，文件版本：`0.2.2.2`。
- 修复 extras 跨版本结算判定（P0-1）：`IsSettledState` 改为按 `marker`（兼容目录标记）判定，修复装过旧版后切新版本时因目录非空而跳过 extras 安装的问题。
- 新增 extras 同分卷硬链接复用（P0-2 进阶）：解包后将文件清单记入 `launcher-builds.json`，同分卷升级版本时对相同内容文件直接硬链接复用，缺失或跨分卷自动退回普通解包。
- 修复游戏内菜单被环境变量锁死（Issue #60）：新增「由启动器覆盖游戏内设置」开关（默认关闭），一键启动不再强制注入画面与 S/X 模式预设环境变量、也不再覆写 F1 菜单配置文件，保留运行路径与用户自定义 `ExtraArgs`/`ExtraSets`。
- 验证：`RepositoryBuildChecks` 240/240、`EngineOperationsChecks` 55/55、`AdapterContractChecks` 55/55 全部通过；四语资源已重压。
- 修「窗口拖不动」：显示器比例不再决定标题栏形态。非 16:9 / 16:10 的屏幕（21:9 带鱼屏、3:2 平板本等）此前会被判「不兼容」，改用自绘兜底标题栏并靠顶层 HWND 的 `WM_NCHITTEST` 返回 `HTCAPTION` 拖动；但 WinUI 3 的 XAML 内容住在 `Microsoft.UI.Content.DesktopChildSiteBridge` 子窗口里，且该子窗口覆盖整个客户区（含 48px 标题栏），真实鼠标命中到不了顶层回调，窗口既拖不动也最大不了。现在比例只决定能不能最大化，标题栏一律走框架的 `SetTitleBar`；兼容比例扩到 5:4 / 4:3 / 3:2 / 16:10 / 16:9 / 21:9 / 32:9，按 5% 相对容差判定（标称 21:9 的面板实际是 64:27 或 43:18，按精确比例永远对不上）。
- 目录页的缓存清理改为后台执行，清理期间禁用按钮并显示进度，完成后再刷新缓存占用，避免大目录删除阻塞主线程。
- 修复目录页「打开」调用 Explorer 的参数传递，改为显式 Shell 启动并处理低完整性或无效路径失败。
- 补齐 0.2.2-alpha.1 携带的运行时修复：崩溃弹窗截图诱饵、extras 内容缓存与目录 marker、启动占位符和缺运行库守卫、按契约查询更新源，以及控制台缺失时不误杀游戏或中止编译。
- 启动器焦点导航加入中心点缓存和动画节流，快速连按方向键时不再因重复布局和动画造成界面卡顿。
- 调试副本固定到 `LauncherVI-devtools` 并配套清理脚本；更新测试工程补齐 staging 编译项。
- 版本：`0.2.2-alpha.1`，文件版本：`0.2.2.1`。本轮发布使用自包含安装包与应用层自更新 zip，未部署前不上传产物。

- 设置中的「游戏目录」改为「目录」。游戏位置保留浏览、扫描和打开入口，移除独立的目录检查卡片。存储位置改为仓库位置、着色器缓存位置和启动器数据位置，仓库与着色器提示为“默认不需要修改”，三项均提供浏览与打开按钮。
- 缓存方式改为「版本隔离」开关。开启时按仓库与版本分别保存缓存，关闭时所有端口共用缓存根；保留旧配置值兼容，缓存路径切换不会自动删除旧目录。
- 合并 PR 59，修复焦点霜化层的内外圆角同步、焦点边框恢复以及相关设置页控件的圆角登记。
- 验证：`dotnet build LauncherVI.csproj -c Debug --no-restore` 通过，0 错误、4 个 NuGet 漏洞缓存写入警告；适配器契约检查 55 项通过；资源压缩脚本通过；四语资源键检查通过。未部署。

- 界面重构来自 #11（作者 Taffy~），经 #12 整合落地：运行日志改为应用内面板、启动按钮旁新增画面参数浮层、一行显示项目图标、仓库选择器加入开启动效并修正搜索框对齐、预编译与游戏目录的目录统计移出 UI 线程、设置面板改为先显示后填充，并移除源码编译链路。
- 设置页沿用两段式毛玻璃二级页与既有动效，日志面板和参数浮层共用同一套配色；菜单按「基础 / 游戏 / 启动器」分组：基础为通用、账号、个性化、连接，游戏为游戏目录、启动参数、存档、预编译，启动器为更新、关于。

## 0.1.0-alpha.1 · 2026-11-29

- 整理 Launcher VI 桌面端、通知宿主、签名更新客户端与 Launcher VI 控制台为独立项目源码。
- 设置页包括连接、个性化、账号、游戏路径、仓库与存档预览；支持键盘方向导航、界面缩放和 16:9/16:10 窗口约束。
- 首页加入账号菜单、欢迎语、网站信息卡片和通知入口。
- 仓库页面使用内存模拟进度；启动另一仓库的演示时先清除上一行的残留进度，避免同时显示多个过期状态。
- 明确仓库安装、存档读写和路径选择仍处于前端预览阶段，没有接入真实磁盘操作。
- 控制台支持仓库元数据、问候语、背景、更新日志与客户端接入文档。
- 验证：Launcher 控制台/服务与更新清单 Node.js 定向测试 15/15 通过；更新部署计划 dry-run 通过。尝试重新编译 WinUI 时发现当前环境未安装 .NET SDK，最终一行仓库演示状态修复未能在本机重编译；此前的 WinUI Debug 构建记录不替代本次复编译。未部署生产服务。
