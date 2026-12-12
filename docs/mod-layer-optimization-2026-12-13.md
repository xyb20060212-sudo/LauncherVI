# Mod 层优化说明（2026-12-13）

对应计划表：`阶段 0 冻结 → 1 依赖冲突 → 2 文件备份 → 3 参数冲突提示 → 4 工作坊拆分`。
全部改动都在 `feat/mod-layer-optimization` 分支，一个 PR。

---

## 0. 为什么做这些

Mod 层（契约 + 管线 + 工作坊 + 两个 UI 面板）结构上是完整的：`IModProvider.Contribute`
返回贡献对象、每个插件独立 try、文件围栏（路径/reparse/复制源）都在、能力门也接上了。

缺的是**「Mod 之间」的语义**：

| 缺口 | 后果 |
| --- | --- |
| 没有依赖/冲突声明 | 两个 Mod 改同一文件 → 后写的赢；依赖缺失 → 静默失效 |
| 覆盖游戏文件不备份 | 卸载 Mod 后玩家的 `settings.ini` 永久变成 Mod 版本 |
| 同一开关被两个 Mod 设了不同值 | argv 里两条并存，游戏取哪个取决于它自己的解析顺序 |
| 工作坊 2356 行单文件 | 台账 / 部署 / 迁移 / 批量挤在一起，改一处翻两千行 |

这不是性能问题，是**玩家能感知的正确性**问题。

---

## 1. 阶段 0：先把合并逻辑抽出来（可测）

**问题**：`ApplyMods` 在 `LauncherPluginHost` 里，而 host 绑定 WinUI（`IPluginHost` /
`IThemeService` / 窗口类型），控制台测试项目链接不了 → 任何改动都只能靠编译和真机冒烟。

**做法**：把「合并 + 校验」抽到 `src/Engine/LauncherModMerge.cs`（纯 Engine，只依赖
`LaunchPlan` 与契约 POCO）：

```csharp
internal static class LauncherModMerge
{
    internal sealed record Contribution(string PluginId, ModContribution Payload,
        IReadOnlyList<ModDefinition> Declared);
    internal sealed record Refusal(string PluginId, string Reason);
    internal sealed record Result(IReadOnlyList<Refusal> Refusals, IReadOnlyList<string> Notes,
        IReadOnlyList<Contribution> Applied);

    internal static Result Apply(LaunchPlan plan, IReadOnlyList<Contribution> contributions);
    internal static bool Validate(Contribution contribution, out string reason);
    internal static void Merge(LaunchPlan plan, ModContribution contribution, string pluginId,
        Dictionary<string, (string Argument, string PluginId)> switches, List<string> notes);
    internal static string? SwitchNameOf(string argument);
}
```

host 的 `ApplyMods` 变成三步：**收集贡献 → `LauncherModMerge.Apply` → 给通过者应用文件动作**。

**验证**：10 条用例先冻结原行为（参数整串去重、环境覆盖、`IsEmpty`、被拒贡献不污染 plan），
再覆盖新增的依赖/冲突校验。

---

## 2. 阶段 1：依赖与冲突

### 契约（纯加法，二进制兼容）

```csharp
public sealed class ModDefinition
{
    public List<string> DependsOn { get; set; } = [];       // 同插件的其它 mod id
    public List<string> ConflictsWith { get; set; } = [];
}

public sealed class ModContribution
{
    public List<string> ActiveMods { get; } = [];            // 这次真正加载了哪些 mod
}
```

### 为什么需要 `ActiveMods`

`Contribute` 是**插件级** API，宿主看不到插件内部"玩家开了哪几个 mod"。所以由插件在贡献里声明
本次激活的 mod id，宿主才能拿 `GetMods()` 的声明图去校验——否则依赖/冲突根本无从判起。

### 校验规则（`LauncherModMerge.Validate`）

| 情况 | 处理 |
| --- | --- |
| 激活了未在 `GetMods()` 登记的 id | 拒绝（插件两处说法不一致） |
| 声明的 `DependsOn` 不在本次激活集合里 | 拒绝，原因写进启动备注 |
| `ConflictsWith` 与另一个激活的 mod 撞上 | 拒绝 |
| 通过 | 整份应用 |

**整份拒绝，不应用一半**——半个 Mod 比没有更糟。

---

## 3. 阶段 2：文件备份与还原

`Copy` 以前是 `File.Copy(overwrite: true)`，直接盖掉端口自带的文件。现在：

| 时机 | 行为 |
| --- | --- |
| 首次覆盖一个已存在的目标 | 先把原件存成 `<file>.pre-mod` |
| 二次覆盖 | 备份**不动**（永远是最初的原件） |
| `ModFileActionKind.Restore` | 把 `.pre-mod` 复制回目标并删除备份 |
| 没有备份时 `Restore` | 返回错误（不静默成功） |

实现抽到 `src/Engine/LauncherModFiles.cs`（同样为了可测），host 的 `ApplyModFileAction`
只剩一行转发。原有围栏全部保留：路径包含、reparse 检查、复制源必须来自插件目录/数据目录。

> 注意：`.pre-mod` 会留在游戏目录里。这是有意的——它得和源文件在同一个文件系统上，
> 且玩家能直接看到"哪些文件被 Mod 改过"。卸载时 `Restore` 会清掉它。

---

## 4. 阶段 3：同一开关的取值冲突改为「可见」而不是「重排」

原计划是"按开关名合并、后写覆盖前写"。实际做的时候改成了**只提示、不改 argv**，原因：

- 端口的 argv 解析方式各不相同（`--res 1440`、`--res=1440`、`--set res=1440` 都出现过），
  宿主擅自删改一个已存在的参数，可能让端口把后面的值当成"下一个开关的输入"；
- 而"两个 Mod 设同一个开关"本身就不常见，收益不足以承担这个风险。

现在：`SwitchNameOf` 识别 `--name` / `-n` / `--name=value`，两个贡献给同一开关不同值时，
往启动备注里写一条 `p2：参数 --res 与 p1 的取值不同，以这次为准`。玩家看得见，argv 不动。

---

## 5. 阶段 4：工作坊拆分（纯搬迁）

`LauncherWorkshopStore.cs` 2356 行 → 三个 `partial` 文件：

| 文件 | 行数 | 内容 |
| --- | --- | --- |
| `LauncherWorkshopStore.cs` | 1580 | 台账周边、匹配、部署模式、进程锁、代理检测、批量、安装/卸载入口 |
| `LauncherWorkshopStore.Deploy.cs` | 576 | 部署包到目标构建（`DeployModPackageToTarget`、`BuildZipDeployPlan`、解压/清理/回滚） |
| `LauncherWorkshopStore.Migration.cs` | 226 | 仓库升级时的 Mod 迁移（`MigrateModsOnRepoUpgrade`、`MigrateSingleModRecord`、`CloneRecord`） |

用 `partial` 而不是拆成新类，是刻意的：**零调用点改动、零行为风险**，能验证拆分是否漏搬的唯一
标准就是编译 + 测试数字不变。

---

## 6. 审计（自查）

| 检查项 | 结果 |
| --- | --- |
| 拆分后方法定义唯一 | `DeployModPackageToTarget` / `MigrateModsOnRepoUpgrade` / `MigrateSingleModRecord` / `BuildZipDeployPlan` / `CleanupTrackedModFiles` / `RollbackMoves` / `InstallOrUpdateExtensionAsync` / `ComputeState` 各 1 处 |
| 漏搬能被发现 | 漏搬会编译失败（`partial` 类共享成员解析）；构建 0 错误 |
| `ApplyMods` 行为等价 | 原有 10 条冻结用例（参数去重/环境覆盖/被拒不污染）全绿 |
| 被拒绝的贡献不写 plan | 专门一条用例：`bad.Arguments` 里的值不会出现在 argv |
| 文件围栏未被削弱 | 越界写入、插件目录外的复制源两条用例仍被拒绝 |
| 备份不会被二次覆盖 | 「二次覆盖不覆盖备份」用例 |
| 契约纯加法 | 只新增属性/枚举值，没有改签名、没有删成员 |

---

## 7. 测试矩阵（前后对比）

| 测试套 | 改动前 | 改动后 |
| --- | --- | --- |
| `PluginManifestChecks` | 103 | 103（未触碰） |
| `AdapterContractChecks` | 55 | 55 |
| `RepositoryBuildChecks` | 479 | **507**（+28：合并 10、文件 10、参数 8） |
| `EngineOperationsChecks` | 84 | 84 |

`LauncherVI.csproj` Debug 构建：0 错误（Win2D 的 AnyCPU 提示是上游依赖带来的，与本次无关）。

---

## 8. 兼容性

| 对象 | 影响 |
| --- | --- |
| 现有插件（不写 `DependsOn` / `ConflictsWith` / `ActiveMods`） | 空集合 → 校验直接通过，行为与以前完全一致 |
| 现有插件（不返回贡献） | 不变 |
| 已安装的 Mod（工作坊台账） | 拆分不碰台账格式，`CurrentSchemaVersion` 未变 |
| 游戏目录 | 首次覆盖会多出 `.pre-mod` 文件（`Restore` 时删除），不影响端口读取 |

契约版本：这套改动是**加法**，没有 provenance 上的破坏；是否记入 v9 由上游决定（本 PR 不动版本号）。

---

## 9. 未做（明确留下）

| 项 | 原因 |
| --- | --- |
| `ApplyMods` 异步化 | 必须在进程拉起前定稿 argv/env，异步只会引入竞态 |
| Mod 版本号/更新检查 | 属于工作坊的发行问题，不是加载管线 |
| 重写 `IModProvider` | 现在的"返回贡献对象"形态是对的 |
| 把 `.pre-mod` 收进插件数据目录 | 跨文件系统复制会破坏"原子还原"的假设 |
