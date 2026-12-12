# 设置收根与旧数据自动迁移 · 方案

目标：把散在三个根目录的六份「设置」收到 `LauncherPaths.DataDir` 一处，并保证**任何旧数据都能自动升级**，
不需要用户手动搬文件、不需要重装、迁移失败也不丢东西。

---

## 1. 现状（问题是什么）

| 文件 | 现在的位置 | 跟着"数据目录"走吗 |
| --- | --- | --- |
| `settings.json` | `DataDir` | ✅ |
| `window-bounds.json` | `DataDir` | ✅ |
| `dashboard-cards.json` | `DataDir` | ✅ |
| `appearance.json` | `%LOCALAPPDATA%\Ramirinko\LauncherVI` | ❌ 钉死 |
| `connection.json` | `%LOCALAPPDATA%\Ramirinko\LauncherVI` | ❌ 钉死 |
| 托盘偏好 | 同上（注册表/文件） | ❌ 钉死 |

后果：「设置 → 通用 → 数据目录」显示"迁移完成"，但用户换机/换盘后外观、连接、托盘偏好**没跟过去**，
且 UI 没有任何地方说明这一点。用户看到的是"我的主题设置丢了"。

---

## 2. 目标布局

```
<DataDir>\
  settings.json            (已有)
  window-bounds.json       (已有)
  dashboard-cards.json     (已有)
  appearance.json          (新位置)
  connection.json          (新位置)
  tray-preferences.json    (新位置)
  migration-state.json     (新增：迁移状态，见下)
  ...
```

`%LOCALAPPDATA%\Ramirinko\LauncherVI\` 只保留**迁移期间的只读来源**，迁移成功后原样保留（不删，用户可核对）。

---

## 3. 迁移设计（核心）

### 3.1 状态文件

`<DataDir>\migration-state.json`：

```json
{
  "schema": 1,
  "settingsLayout": 2,          // 2 = 设置已收根
  "completedAt": "2026-12-12T10:00:00Z",
  "moved": ["appearance.json", "connection.json", "tray-preferences.json"],
  "keptStale": []
}
```

- **版本号驱动**：`settingsLayout < 2` 才迁移；等于 2 直接跳过（幂等，不重复搬运）。
- **原子写**：临时文件 + `File.Move(overwrite)`（复用 `LauncherPaths.WriteAllTextAtomic`）。
- 状态文件写成功才算"迁移完成"；没写成功 → 下次启动重试，旧文件保持不动。

### 3.2 单份文件的搬运（每份独立、可重入）

```
for each (legacyPath, targetPath):
    if !File.Exists(legacyPath):            # 没有旧数据：无需搬
        continue
    if File.Exists(targetPath):             # 两边都在：新位置是权威
        park(legacyPath)                    # 旧文件改名 .stale-<yyyyMMddHHmmss>，记日志
        continue
    copy(legacyPath, targetPath + ".tmp")   # 先写临时文件
    verify(tmp)                             # 反序列化一次，解析失败就中止这一份
    File.Move(tmp, targetPath)              # 原子落地
    record moved
```

规则：
- **新位置优先**：两边都有时不动新文件，只把旧的改名留档（避免"旧值覆盖新值"）。
- **逐份验证**：每份 JSON 搬过去前先解析一次；解析失败 → 这一份不搬、记 `keptStale`，其它照常。
- **不删旧文件**：全部保留（改名 `.stale-*`），迁移可回退、用户可核对。
- **失败不中断全局**：单份失败只影响它自己，`moved` 里不记它，下次启动重试。

### 3.3 触发时机

`App.OnLaunched` 的最早期（**在** `LauncherPaths` 完成解析之后、**在**任何 `Load()` 之前）：

```csharp
SettingsLayoutMigrator.EnsureCurrentLayout();   // 幂等，几毫秒
```

为什么不在 `LauncherAppearanceFile.Load()` 里顺手迁：`Load` 有 7 个调用点（含 UI 线程窗口构造），
迁移写在读的副作用里，将来加一步 schema 改写就会变成"随机位置的一次性写入"。迁移必须是**显式的一步**。

### 3.4 过渡期读取（迁移失败也不丢设置）

`LauncherAppearanceFile.Load()` / `LauncherConnectionSettings.Load()` 保留旧路径回退：

```
读 <DataDir>\appearance.json
  缺失 → 读 %LOCALAPPDATA%\Ramirinko\LauncherVI\appearance.json（只读，不写）
  都缺失 → 默认值
```

这样即使迁移代码完全失效，老用户的设置仍然可用——只是还在旧位置。

### 3.5 用户可见的提示

迁移完成后（`moved.Count > 0`）用现有通知窗口弹一次：

> 设置已迁移到新的数据目录（外观 / 连接 / 托盘偏好）。旧文件保留在 `%LOCALAPPDATA%\Ramirinko\LauncherVI`，
> 确认无误后可以手动删除。

原则：**不静默搬运用户数据**，搬了就说。

### 3.6 数据目录本身迁移的联动

「设置 → 数据目录」换目录时，现在的问题是 UI 设置没跟着走。收根之后它们就在 `DataDir` 里，
自然跟着 `CopyDataTree` 走。另外补一条：迁移对话框里列清楚**这次会搬走什么**（当前是"设置、缓存、日志"，
收根后加上"外观、连接、托盘偏好"）。

---

## 4. 实施顺序（分三步，每步可独立发布）

| 步 | 内容 | 风险 | 前置 |
| --- | --- | --- | --- |
| 1 | 新路径 + 过渡期回退读取（先只读新路径，写入仍走旧路径） | 低 | 无 |
| 2 | 迁移器 + 状态文件（写新路径、旧文件改名留档、弹一次通知） | 中 | 步 1 |
| 3 | 删掉旧路径回退与 `.stale-*` 清理提示 | 低 | 步 2 稳定一个版本 |

步 1 的意义：先把"读哪里"改好，写入位置不变——用户数据完全不动，只是代码准备好双读。
步 2 才真正搬数据，且搬完保留旧档。

---

## 5. 测试矩阵（每项都要有，没有测试不动迁移代码）

| 用例 | 期望 |
| --- | --- |
| 全新用户（无旧文件、无状态文件） | 直接写状态 `settingsLayout=2`，不搬任何东西 |
| 旧文件存在、新文件不存在 | 搬到新位置，旧文件改名 `.stale-*`，`moved` 记录 |
| 两边都存在 | 新文件不动，旧文件改名留档，日志说明 |
| 旧文件损坏（JSON 解析失败） | 这一份不搬、记 `keptStale`，其它照常，状态仍写 2 |
| 迁移中途写入失败（模拟 IOException） | 不写状态文件，下次启动重试；已搬的份不重复搬 |
| 状态文件本身损坏 | 视为未迁移，重跑（幂等：已在新位置的文件被"两边都存在"分支跳过） |
| 迁移后旧路径被删除 | 读新路径正常，无回退 |
| 数据目录整体迁移（`data-root.txt` 变化） | 设置文件随 `CopyDataTree` 一起搬走，迁移器在新目录不重跑（状态文件已跟随） |

这些用例都能用临时目录 + `LAUNCHER_VI_DATA` 隔离跑，不需要真机。

---

## 6. 明确不做

- **不合并文件**：六份设置仍是六个文件（`appearance.json` 和 `settings.json` 语义不同，
  前者是"外观与展示"，后者是"启动与运行时"，合并会让任何一侧的 schema 改动都变成全局风险）。
- **不加密、不改格式**：迁移只搬位置，不动内容；格式变更属于另一个议题。
- **不自动删旧文件**：`.stale-*` 由用户在设置里点清理，或下个大版本再议。

---

## 7. 一句话

**读的路径先统一（步 1）→ 搬数据并留档（步 2）→ 收尾清理（步 3）。**
每一步都可回退，且"迁移失败"的默认行为是"保持现状 + 下次重试"，不是"数据丢失"。

---

## 8. 实施状态（2026-12-12）

| 步 | 状态 | 落地 |
| --- | --- | --- |
| 1 · 统一读路径 | ✅ 已合并 | `LauncherSettingsPaths.ForRead`（PR #91 / `da08b00`） |
| 2 · 迁移器 + 状态文件 | ✅ 已合并 | `SettingsLayoutMigrator`（PR #91 / `586fee6`） |
| 追加 · `.bak` 滚动备份 | ✅ 已开 PR | 每次保存前滚动一份（PR #92 / `8ac5904`） |
| 3 · 删回退路径 | ❌ 取消 | 保留作兜底，成本只有一次 `File.Exists` |

### 回退链（长期有效，不依赖迁移）

```
1. <DataDir>\<file>            正常
2. <DataDir>\<file>.bak        上次成功保存（新用户也有）
3. %LOCALAPPDATA%\Ramirinko\…  旧位置（迁移过/未迁移的用户）
4. 默认值
```

原方案里"稳定一版后再删回退"有一个漏洞：**它只对存量用户成立**。
新用户第一次装就是新布局、没有旧路径可回退——所以他们需要的是第 2 层（每次保存的滚动备份），
而不是"迁移期的临时兜底"。这就是追加 `.bak` 的原因。

### 步 3 降级后的剩余工作

- 设置页或通知里提示 `.stale-*`（迁移留档）与 `.bak`（滚动备份）的存在与可删除性；
- 本文档已写清覆盖范围，代码注释同步（见 `LauncherSettingsPaths` / `SettingsLayoutMigrator`）。

### 明确不做（补充）

- **不自动从 `.stale-*` 回退**：那是迁移留档，用户可能往里放任何东西，当配置源会引入不可预测行为；
- **不做多版本历史**：单份 `.bak` 已覆盖"最近一次写坏"，多版本需要 UI 与清理策略，属于另一个量级。

