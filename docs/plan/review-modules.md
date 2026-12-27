# 评审模块：8 个单元、判据与基线

> 读者：开评审前想知道「评哪几块、每块拿什么证据」的用户与 AI。
> 覆盖源码：（无对应源码；纯清单与判据，数字见「基线快照」一节）
> 校对：随基线快照一同更新。

## 怎么切模块

**一个模块 = 一个能独立给出「过了 / 没过 + 证据」的单元。** 目录只是取证范围，不是切分理由。
⚠️ **纵向切片（一条功能链完不完整）与横向层（结构）分开评** —— 「解耦好不好」和「启动链全不全」是两种性质的问题，混在一起评会互相掩盖。

本项目规模小（24 个 Core 文件 + Avalonia App UI），切 **8 块**：结构 3 + 功能 4 + 效率 1。

## A 组 · 结构（3 个）

| # | 模块 | 覆盖 | 关键判据 | 取证 |
|---|---|---|---|---|
| **M1** | 架构基线与层规约 | [`../architecture.md`](../architecture.md)、AGENTS.md | `LlmLauncher.Core/` 内 `using System.Windows.Forms` / `Avalonia` = 0；UI→服务单向；无跨模块引用具体服务类（经接口/事件） | `grep -rn "System.Windows.Forms\|Avalonia" LlmLauncher.Core/` 须空 |
| **M2** | 配置与状态层 | `LlmLauncher.Core/Config/`、`config.json.example` | `config.json` 唯一一份（输出目录无副本）；键表与 [`../reference/config.md`](../reference/config.md) 一一对应；缺失路径全部走「降级不崩」（[`../decisions.md`](../decisions.md) §1 逐行有对应代码分支） | 手动：删 `config.json` 启动一次，看警告区 |
| **M3** | UI 层与线程约定 | `LlmLauncher.App/`（Views/ViewModels/Controls/Services） | 所有引擎事件回 UI 经 `Dispatcher.UIThread.Post`/`Invoke`/`InvokeAsync`（裸改控件 = 0，配 Closing guard + 吞 `ObjectDisposedException`）；布局遵守 [`../ui/main-form.md`](../ui/main-form.md) 布局铁律；自绘控件取证只用 `PrintWindow` + UIA 读真实文本，禁 `DrawToBitmap`（已知坑 5） | grep：`LlmLauncher.App/` 中 `.Invoke(` 的调用点逐个核对 + `PrintWindow`/UIA 取证 |

## B 组 · 功能（4 个）

| # | 模块 | 覆盖 | 关键判据 | 取证 |
|---|---|---|---|---|
| **M4** | 引擎/模型发现与对应 | `LlmLauncher.Core/Catalog/`（CatalogService/CatalogSnapshot/EngineService/ModelService/ParamService）、[`../modules/discovery.md`](../modules/discovery.md) | 一次后台扫描；格式/辅助前缀投影正确；显式 exe 错误失败关闭；扫不动目录返回结构化诊断且保留旧列表 | 手动：构造双同名 exe + 多格式模型 + 无权限目录，核对快照与诊断 |
| **M5** | 参数与启动链（核心纵向切片） | `LlmLauncher.Core/Catalog/ParamService.cs`、`LlmLauncher.Core/Data/EngineCapabilities.cs`、`LlmLauncher.Core/Launch/LauncherService.cs`、[`../modules/launch.md`](../modules/launch.md) | positional/flag/config 模式一致；`.txt` 永不写回；模型 flag 与路径 flags 来自能力；config 模式忽略外部 `.txt`；停止 = 进程树兜底；端口预检在确认框内 | 手动：旧 `-m`、inline `--mmproj=...`、`--config` 三类走全链核对命令行 |
| **M6** | 测速基准 | `LlmLauncher.Core/Bench/`、[`../modules/bench.md`](../modules/bench.md) | 三级矩阵每级场景可跑完；CSV 20 列稳定 + 旧表头原位迁移；趋势只比较同运行指纹/读数来源；口径快照启动即定格 | 手动：快测一遍 → 行数 +1、新行列数 =20；同/异参数档各一次看趋势隔离 |
| **M7** | 性能监控与硬件采样 | `LlmLauncher.Core/Monitor/`、[`../modules/monitor.md`](../modules/monitor.md) | LHM ≥0.9.6；读不到一律 `null`（用 0 顶替处 = 0）；CPU 温度/功耗有 `>0` 守卫；GPU 专用 `Computer` 只开一次、进程内不 Close（已知坑 6）；正则不 `^` 锚定（已知坑 2）；Freshness 区分 Live/LastRequest | 手动：监控窗开着点「启动服务」→ 面板不得整排变「—」；停止后实时瓷砖立即撤下 |

## C 组 · 效率（1 个）

| # | 模块 | 覆盖 | 关键判据 | 取证 |
|---|---|---|---|---|
| **M8** | 文档体系与防漂 + 构建门禁 | `docs/**`、AGENTS.md、Core/App 各自 csproj、`Directory.Build.props`、`scripts/` | `scripts/verify-docs.ps1` 通过（R1/R3/R5/R7、源码路径与符号、Markdown 本地链接、docs 清单覆盖）；R2/R4/R6 与源码漂移人工复核；无第二真源；`wc -l AGENTS.md` ≤100；Core/App 各自 csproj 显式 `TreatWarningsAsErrors=true`（根 `Directory.Build.props` 只放版本/产品元数据，`scripts/verify.ps1` 读取）；`Tests/` 不恢复（交付判据 = 构建 + 功能验证，不虚设单测指标） | `pwsh -NoProfile -File scripts/verify-docs.ps1` + `pwsh -NoProfile -File scripts/verify.ps1`（构建、`--selftest`、版本/许可证）+ 人工复核 R2/R4/R6 与源码漂移 |

## 性能与资源怎么评（M7 展开）

本项目**没有逐帧渲染**，「帧预算」口径不适用。对等口径是这三条：

1. **主线程每秒开销**——监控窗开启时 `SystemSampler` 一次采样占 UI 线程的毫秒数；>50ms 就会让日志区卡顿可见。
2. **长跑资源**——连续运行 ≥1 小时：句柄数不单调上涨（GPU `Computer` 复用，见已知坑 6）；`logs/` 只留最近 10 个；托盘驻留时内存稳定。
3. **降级完整性**——拔管理员 / 停 PawnIO / 无 strata 端点：每格读数走 `null`→「—」路径，无一格显示 0 或旧值冒充（Freshness 措辞正确）。

评法：改动前后各跑一次同场景（同一引擎 + 模型 + 监控窗开启），对比这三条。没有基线数字之前，第一次评审的任务就是**把基线量出来写进下面的快照**。

## 基线快照（2026-10-30，首轮全量评审轮）

> 本快照冻结于 WinForms 时代，迁移后基线另开新页；下列数字与路径仅作历史基线，不代表 Avalonia 迁移后的现状。
> 以后每轮回审只更新**变化的那几行**。数字口径见每行后面的出处。
> 首轮取证时无可用 shell；同轮后期 shell 恢复，构建与静态检查已补跑（见下）。**修复轮（同日）**：T3/T7 文档票闭环（检查一 0 命中）、T4（UiThread 合并）、T5（`--selftest` 入口实跑 exit 0）已提交。运行时全链与性能基线仍需真机。

| 项 | 当前值 | 出处 |
|---|---|---|
| `dotnet build` 警告/错误 | **0 警告 0 错误**（2026-10-30 实测，4.15 s） | 构建输出 |
| 防漂检查一（文档漂移） | **0 命中**（2026-10-30 修复轮：T7 逐页复校 8 页后升头，提交 3f24c1d；T5 后 main-form.md 随 f559022 同步） | `.tmpbuild/check1.sh`（照抄 README 循环） |
| 防漂检查二（引用有效性） | 通过：全部 `文件.cs:符号` 引用存在（脚本复跑 0 输出） | dsh-doc-check.sh |
| R1 裸行号区间 | 0（评分卡页两处命中已改写为符号名后复跑=0）；其余命中仅 CHANGELOG/README 反例与时间戳行 | ops_grep 同口径 |
| R3 围栏块 >20 行 | 0（16 页全扫） | 多行正则扫描 |
| R5 防漂头 | 读者 16/16 ✅；校对 16/16 ✅（T3 已补 CHANGELOG 头；T7 已升 8 页头） | 逐文件 grep |
| R7 AGENTS.md 行数 | 65 ≤ 100 ✅ | 文件行数 |
| M1：`3.功能实现/` 内 WinForms 引用 | **0**（15 文件）；`using System.Drawing` 仅 `LogClassify.cs:2`（为返回 Color，属设计内接缝，见 ui/main-form.md） | grep |
| M1：服务层互引 | 0（仅 4 处 `using LlmLauncher.Data` 实体命名空间） | grep `^using LlmLauncher` |
| M3：线程约定 | `Ui(Action)` 统一委托到 `1.窗体界面/UiThread.cs:Post`（原两份拷贝已合并）；控件上裸 `.Invoke(` = 0；`DrawToBitmap` = 0 | grep |
| M5：启动链守卫 | `HasFile && Args.Count>0`（`LauncherService.cs:70`）、taskkill 进程树 + `Kill(entireProcessTree:true)`（`LauncherService.cs:Stop`）、`ModelFlags`/`PathValueFlags`（`ParamService.cs:17-22`）、参数零写回（服务层无 WriteAll*） | grep + 读码 |
| M7：已知坑静态核验 | 解析正则 27 条**无一 `^` 锚定**；`Computer.Close()` 仅进程退出路径（`SystemSampler.cs:107`，注释「进程要退了」）；GPU 预检 `_probe` 单例只开不关（`SystemSampler.cs:ProbeVram`）；CPU 温度/功耗 `>0` 守卫（`SystemSampler.cs:136,138`）；`return 0` 顶替 = 0；`LiveGenParser.cs` 自带 `Check` 断言组，已接 `--selftest` 入口（`Program.cs:RunSelfTest`，实跑 exit 0） | grep + 读码 |
| M7：采样一次占主线程 | **未量**（需真机） | M7 口径 1 |
| M7：连续 1h 句柄增长 | **未量**（需真机） | M7 口径 2 |
| LHM 版本钉死 | `LlmLauncher.Core/LlmLauncher.Core.csproj` 引用 `LibreHardwareMonitorLib` **0.9.6**，注释写明 0.9.5 的 PawnIO 2.x 失效原因（已知坑 1 的构建侧固化） | 读 csproj |
| `Tests/` 不在位 / `config.json.example` 在位 | 均符合 AGENTS.md（单测不恢复；模板进 git） | glob |
| 三级测速矩阵 / 模型卡片条 / 托盘与指标条 | 均在位：`BenchmarkRunner.cs` 的 Level 判定、`MainForm.Designer.cs:MetricsBar`、`MainForm.cs` 托盘与状态同步、模型卡片渲染 32 处 | grep |
| M5 参数链全链码证 | 分词→剥 exe 名→模型 flag 连值剔除/路径 flag 连值保留→路径重写（`ParamService.cs:Tokenize/StripEngineName/StripModelArgs/RewritePaths`）；读取失败→引擎默认参数（`:51-56`） | 读码 |

## 相关

- 评审方法与七维 → [`review-standard.md`](review-standard.md)
- 文档规则 → [`../README.md`](../README.md)
- 风险与已知坑 → [`../decisions.md`](../decisions.md)、AGENTS.md「已知坑」

> AI生成
