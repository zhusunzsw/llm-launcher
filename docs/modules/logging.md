# 模块：日志体系

> 读者：要改日志开关、落盘、保留策略、导出或隐私边界的人。
> 覆盖源码：`LlmLauncher.Core/Logging/LoggingConfig.cs`、`LlmLauncher.Core/Logging/LogStorage.cs`、`LlmLauncher.Core/Logging/SoftwareLog.cs`、`LlmLauncher.Core/Config/ConfigService.cs`、`LlmLauncher.Core/Config/RuntimeOverrideStore.cs`、`LlmLauncher.Core/Launch/LogFile.cs`、`LlmLauncher.Core/Launch/LauncherService.cs`、`LlmLauncher.Core/Launch/LaunchPlan.cs`、`LlmLauncher.App/Services/CrashLog.cs`、`LlmLauncher.App/Services/DialogService.cs`、`LlmLauncher.App/App.axaml.cs`、`LlmLauncher.App/Program.cs`、`LlmLauncher.App/ViewModels/MainViewModel.cs`、`LlmLauncher.App/ViewModels/BenchViewModel.cs`、`LlmLauncher.App/Views/MainView.axaml`、`LlmLauncher.App/Dialogs/LoggingSettingsDialog.axaml`、`LlmLauncher.App/Dialogs/LoggingSettingsDialog.axaml.cs`、`LlmLauncher.App/config.json.example`
> 校对：4ba6cea（2026-12-27 日志默认与唯一配置复校）

## 0. 一句话

引擎、软件、崩溃三类日志各有独立开关：**内置默认模板中引擎日志默认开启（只保留最近一次引擎会话），软件、崩溃默认关闭**；代码级兜底（节点缺失或「恢复默认」）三类均关。UI 实时引擎日志不依赖磁盘开关。
三类日志共用一个可自定义的根目录（「日志 → 文件夹」，默认 `StateRoot/logs`（`%LOCALAPPDATA%\LlmLauncher\logs`）），设置保存在唯一 `config.json` 的「日志」节点；旧 `runtime-overrides.json` 仅只读兼容。

## 1. 三类日志与默认值

| 类别 | 记录内容 | 默认开关 | 默认保留策略 |
|---|---|---|---|
| 引擎 | 当前引擎会话的 stdout/stderr 文本副本 | 模板开（代码兜底关） | 模板 14 天；单文件 32 MiB；总计 128 MiB；最多 8 文件（代码兜底 512 MiB / 64 文件） |
| 软件 | 启动器自身的生命周期、关键操作、诊断与降级事件 | 关 | 30 天；单文件 8 MiB；总计 128 MiB；最多 128 文件 |
| 崩溃 | UI、AppDomain、未观察 Task 的未处理异常堆栈，以及退出超时备注 | 关 | 全局最近 5 份 |

对应 JSON 结构固定为「日志 → 文件夹 / 引擎 / 软件 / 崩溃」。「文件夹」是三类日志共用的根目录：
留空（或省略）用 `StateRoot/logs`；相对路径按 `StateRoot` 解析，绝对路径原样使用。引擎与软件都含
`启用`、`保留天数`、`单文件字节`、`总容量字节`、`文件数上限`；崩溃只含
`启用`、`保留份数`。字节数以整数保存，设置对话框用 MiB 展示与编辑。

默认值的单一事实源是 `LlmLauncher.Core/Logging/LoggingConfig.cs:LoggingConfig`；
`config.json.example` 与上表只是该定义的模板和文档展示，其他页面不重复维护这组数字。

## 2. 配置来源、优先级与保存

### 2.1 优先级

1. `config.json` 存在有效「日志」节点时以它为准（节点内各字段归一化）；旧 `runtime-overrides.json` 仅在 `config.json` 缺少「日志」节点或解析失败时整组只读兜底，不按字段合并。
2. 两者都没有有效值时使用代码默认值（三类均关），并保留配置诊断。
3. `config.json` 的「日志」单独解析与归一化：该节点损坏只让日志回落默认值，
   不拖垮引擎、模型、目录或测速配置。
4. `config.json` 是唯一可写载体。UI 保存设置或「恢复默认」+保存都写回 `config.json` 的「日志」节点；旧 `runtime-overrides.json` 不再更新。

### 2.2 原子写与兼容

`ConfigService.SaveLoggingSettings` 先归一化，再经 `MutateConfig` 原子写回唯一 `config.json` 的「日志」节点；
保存沿用进程内锁、跨进程 `.lock`、临时文件刷盘与原子替换。模型环境变量、目录、参数档与日志共用这一写入口，
保存任一类都会保留其他根节点（包括未识别节点）。保存失败时保留原配置与内存设置；历史 `runtime-overrides.json` 只读兼容。

### 2.3 校验边界

- 设置对话框：保留天数 1–365；单文件 1–1024 MiB；总容量 1–65536 MiB 且不得小于单文件；
  文件数 1–100000；崩溃保留 1–10000 份。MiB 可输入小数，未编辑的原字节值不会被显示舍入反向改写。
- 「文件夹」在对话框里只能填目录路径（指向已有文件时拒绝保存），可留空；手写 JSON 会去掉首尾空白，
  空白归一有配置诊断，但空串与绝对路径都保持原样（不校验存在性，不创建目录）。
- 手写 JSON 的保留天数归一化范围为 1–36500；单文件 1–1073741824 字节；总容量
  1–68719476736 字节；文件数 1–100000。非法值回落对应默认值，总容量小于单文件时抬到单文件值。
- 对话框比 JSON 更窄的天数范围是当前 UI 约束；不要据此推断手写配置也只能用 365 天。

## 3. 设置入口与运行时切换

入口是左侧导航栏「设置 → 日志设置…」。顶部是共用的「日志文件夹」（输入框 + 浏览… + 打开），
其余分别提供三类开关与保留参数，以及「取消 / 恢复默认 / 保存」；
「恢复默认」只重置表单，点「保存」后才持久化并应用。
三类开关关闭时，其保留字段禁用（`IsEnabled=false`，禁用用色不叠透明度）且保存时跳过解析/校验、保留 `_current` 的旧值；重新开启后恢复可编辑。
「打开」留空时解析为默认日志根目录；目录不存在时在 `ValidationAlert` 内联写明路径并聚焦「日志文件夹」输入框，不再静默返回（#47）。

保存成功后，`MainViewModel.ApplyLoggingSettings` 在当前进程立即重新配置三个 sink：

| 变更 | 当前进程行为 |
|---|---|
| 日志文件夹 | 立即重建软件日志会话与崩溃 sink；引擎正在运行则结束当前分段，下一次启动/开启时写入新根目录。旧文件留在原处不迁移 |
| 软件开关或参数 | 立即重建软件日志会话；关闭后停止后续写入 |
| 崩溃开关或份数 | 立即更新异常 sink；关闭后后续崩溃事件与退出超时备注都不落盘 |
| 引擎关→开，且当前会话仍在启动/运行 | 以**同一 RunId** 新建磁盘分段；实时 Hub 会话不变 |
| 引擎开→关 | 结束当前磁盘分段并写结束页脚；当前 RunId 后续输出只进实时 Hub/UI |
| 引擎开关保持开启，只改数值参数 | 结束当前磁盘分段并以**同一 RunId**新建分段，使新参数立即生效；当前未在启动/运行时则下一次启动生效 |
| 尚未启动引擎时开启 | 不预先创建文件；下一次真实启动建立会话时才创建 |

关闭任何一类都**不删除既有文件**。软件和崩溃日志也没有“仅 UI 回退”的替代落盘通道；
它们关闭时就是磁盘不写。

## 4. 目录、文件名与轮转

根目录由「日志 → 文件夹」决定：留空时用 `StateRoot/logs`；相对路径按 `StateRoot` 解析，
绝对路径原样使用。下面表格中的 `logs` 即该根目录（默认位置），均不进仓库：

| 类别 | 目录（相对日志根目录） | 文件名形状 |
|---|---|---|
| 引擎 | `engine/yyyy/MM/` | `engine-yyyyMMdd-HHmmss-fff-pid{PID}-r{RunId}-s{part}.log` |
| 软件 | `software/yyyy/MM/` | `software-yyyyMMdd-HHmmss-fff-pid{PID}-s{part}.log` |
| 崩溃 | `software/crash/yyyy/MM/` | `crash-yyyyMMdd-HHmmss-fff-pid{PID}-{sequence}.log` |

自定义根目录后，旧默认目录里的既有文件不迁移：保留策略仍枚举默认根下旧文件，
但新写入只发生在当前配置的根目录。

- 引擎按 **RunId 建会话**，RunId 使用进程启动时间与 PID 生成工程上跨进程去重的种子，常规重启不会从 1 复用。
  达到单文件上限或文件名冲突时递增 `part`；同一 RunId 的设置切换 Session 继承已有最大 Part，保证顺序不交错。
  一次运行可以有多段；跨月的新分段使用新分段创建时的月份目录。文件头写 RunId、引擎、模型、参数档、时间、Part 与 PID。
- 软件在日期变化或达到单文件上限时轮转；午夜后第一次写入切换到新日期目录。
- 崩溃每次事件独立一份，不轮转、不追加；同毫秒递增序号，已有完整文件名不会被覆盖。
- 引擎与软件日志是 UTF-8 无 BOM，在后台线程写盘；崩溃日志沿用 UTF-8 BOM，由异常路径同步独立写入，避免崩溃时再依赖队列。

## 5. 保留与旧文件

保留策略只在对应日志**启用时**执行，清理是 best-effort，不承诺后台定时扫描：

- 引擎：在会话结束、轮转或替换会话时清理。带 RunId 的新文件按整组删除，避免只剩半个运行；
  活动会话与最近一次结束的 RunId（不论正常或异常）受保护，避免刚结束的最新故障证据立即被清掉。
- 软件：按文件的新旧顺序清理，活动文件路径受保护；轮转和会话结束时执行。
- 崩溃：安装、运行时配置或每次写入后，按 `LastWriteTimeUtc` 全局只留最近 N 份。
- 旧根目录的 `logs/engine-*.log` 与 `logs/crash-*.log` **留在原处，不迁移**，但分别纳入
  引擎和崩溃的保留计算。新软件日志没有旧根目录迁移分支。

天数、总字节和文件数三个限制同时生效；文件被独占打开或删除失败时跳过，不阻断主流程。
目录为空后是否保留由文件系统行为决定，不把空目录当作业务数据维护。

## 6. 实时日志与磁盘 sink 的关系

`LauncherService` 始终把输出写入 `EngineOutputHub`；主窗经 `LogFeed` 按游标批量读取。
引擎磁盘 sink 只是 `LineAdded` 的额外订阅者，关闭、降级或写失败都不会移除实时日志。

- Hub 当前会话原文封顶 2000 条；主窗可见/过滤缓冲也封顶 2000 行，两者都不等于完整历史。
- 引擎 sink 队列封顶 16384 条 / 16 MiB 字符串估算；满时丢最新并计数，不回压 stdout。
- 单条引擎原文格式化后超过 32768 UTF-8 字节时截断并计数；软件字段转义反斜杠、换行、制表符与控制字符。
- 引擎错误行、软件 Error/Fatal 行触发立即 flush；普通行最长约 1 秒刷一次。
- 写盘不可恢复时该会话熔断；健康快照记录降级、丢弃、截断、失败次数与最后错误。
  主窗提示降级，但设置、实时日志、测速与监控继续工作。
- 退出使用单一 10 秒 deadline：引擎停止与引擎日志排空共享 VM 剩余预算；`ui-state.json` 保存最多等待 250ms，
  其余时间优先留给软件日志排空。超时崩溃备注也先于 UI 状态保存尝试，且最多等待 250ms。

更细的 Hub/线程模型见 [`launch.md`](launch.md) §5；主窗节拍与清空语义见
[`../ui/main-form.md`](../ui/main-form.md) §6。

## 7. 软件日志的内容与隐私边界

软件日志只收关键事件，不做逐秒采样或普通点击审计。当前接线包括：

| 事件族 | 记录范围 |
|---|---|
| 应用生命周期 | `app.starting` / `app.started` / `app.exit_requested` / `app.exit_timeout` / `app.exited`，含版本、PID、系统与 AppRoot |
| 配置诊断 | 诊断总数与非引擎警告数，不复制诊断全文 |
| 引擎启停与退出 | 请求、端口冲突、启动成功/失败、会话、停止请求/失败、退出码与是否用户主动停止 |
| 环境变量保存 | 模型显示名、数量与**键名**；不写值。`engine.session` 只写参数与开关数量及环境变量键名，不输出任何参数 token |
| 设置保存 | 目录、日志、电费等设置的关键摘要，不写环境变量值 |
| 测速 | 档位、语料数、阶梯数、轮数，以及有效/失败/取消场景数；不写逐秒指标 |
| 导出 | 请求、成功（RunId、分段数、字节数或 UI 行数）与失败摘要 |
| 收尾与降级 | 停止/排空超时、异常，以及引擎 sink 降级；软件 sink 自身故障通过 UI 健康提示 |

**禁止写入**：prompt、模型输出、密钥、完整环境变量、秒级指标、普通点击。
调用方必须遵守 `MainViewModel.Audit` 的隐私注释；字段转义只解决日志注入，不能代替内容审查。
引擎磁盘日志是引擎原文副本，不套用软件审计的白名单；需要转发排障内容时仍应自行确认敏感性。

## 8. 导出

运行页「日志操作 → 导出日志」优先读取**当前 RunId** 的全部磁盘分段，按全局递增的 Part
与路径顺序拼接，并在段间加分隔标题；不会把软件日志、其他 RunId 或崩溃日志混入。
路径对话框关闭后才对该 RunId 的所有 Session（包括设置切换时已结束但仍在排空的旧 Session）
插入 2 秒落盘屏障并重新枚举分段；屏障超时会记录警告并取消导出，不生成可能不完整的文件。
每个分段只复制枚举时确定的字节前缀，活动文件后续追加不会让导出无限读取；任一读取失败都会取消导出并删除未完成文件。
没有磁盘分段时才回退到主窗 `LogLines`，因此回退结果可能已被过滤、清空或裁到 2000 行。

导出为 UTF-8 无 BOM 的 `.txt`。点击后打开 Arc 路径对话框，默认文件名为时间戳、默认目录为桌面；
用户可粘贴完整路径。空日志不弹对话框；取消或路径为空不产生文件。目标文件必须不存在，
使用 `CreateNew` 防止覆盖原日志、其他运行日志或任意已有文件。导出请求、成功与失败进入软件审计。

## 9. 代码地图与自检接线

| 关注点 | 入口 |
|---|---|
| 默认值、JSON 键、归一化、深拷贝 | `LlmLauncher.Core/Logging/LoggingConfig.cs:LoggingConfig` |
| 根目录解析、路径、有界队列、RunId 分组、清理 | `LlmLauncher.Core/Logging/LogStorage.cs:LogStorage.ResolveLogsRoot`、`LlmLauncher.Core/Logging/LogStorage.cs:LogStorage` |
| 跨进程去重 RunId 与无 token 审计摘要 | `LlmLauncher.Core/Launch/LauncherService.cs`、`LlmLauncher.Core/Launch/LaunchPlan.cs:LogArgumentNames` |
| 引擎分段与健康状态 | `LlmLauncher.Core/Launch/LogFile.cs:LogFile` |
| 软件会话、按天/大小轮转 | `LlmLauncher.Core/Logging/SoftwareLog.cs:SoftwareLog` |
| 崩溃安装、运行时切换、全局保留 | `LlmLauncher.App/Services/CrashLog.cs:CrashLog` |
| 配置优先级与原子保存 | `LlmLauncher.Core/Config/ConfigService.cs:SaveLoggingSettings`、`LlmLauncher.Core/Config/RuntimeOverrideStore.cs:LoadSnapshot` |
| 设置应用、运行中切换、导出 | `LlmLauncher.App/ViewModels/MainViewModel.cs:ApplyLoggingSettings`、`LlmLauncher.App/ViewModels/MainViewModel.cs:ExportLogAsync` |
| 设置对话框 | `LlmLauncher.App/Dialogs/LoggingSettingsDialog.axaml.cs:LoggingSettingsDialog` |

`--selftest` 已接线配置、日志默认值/归一化、存储清理、引擎顺序/分段/故障、软件轮转/故障、
崩溃开关/旧根清理/重名保护等断言。自动门禁与 UI 手工判据分别见
[`../plan/manual-check.md`](../plan/manual-check.md)；本页不把“已接线”写成“已通过”。

> AI生成
