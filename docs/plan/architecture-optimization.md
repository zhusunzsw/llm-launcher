# 架构与资源优化实施方案

> 读者：准备继续收敛项目结构、内存和发布体积的人。
> 覆盖源码：（无对应源码；本页是审查基线、实施顺序与验收方案）
> 校对：fbdf23d（四路架构复核基线）

## 0. 状态与结论

**当前状态：AO-00..08 已实施；AO-09 保持冻结。**

四路复核分别覆盖架构分层、内存与生命周期、依赖与发布体积、UI/ViewModel 复用。共同结论：

1. 现有 App/Core 分层方向正确，不更换 Avalonia、Arc，不重写主窗。
2. 先修退出生命周期和日志双通道，再做低风险复用与死代码清理。
3. 项目代码不是发布体积主体。自写程序集约 0.36 MiB，压缩包主体是 .NET、Avalonia、Arc、Skia 和 LHM。
4. 当前最大的可控内存问题在日志对象/画刷、附属窗生命周期和单文件发布形式，不在 2000 行日志上限本身。
5. 不把优化扩成全面 MVVM 重构。`MainViewModel` 只在确有复用收益时局部抽离。

本方案继续遵守 AGENTS.md：不恢复 `Tests/`，`config.json` 只读，保留 `LaunchPlan`、`RunId`、日志 2000 行、指标 6 秒陈旧、传感器 `null` 和 LHM `Computer` 生命周期语义，构建必须 0 错误 0 警告。

## 1. 审查基线

### 1.1 体积基线

| 对象 | 当前值 | 口径 |
|---|---:|---|
| 项目目录 | 4.8 MiB | 清理后，含 `.git`、文档和运行数据 |
| 源码与 XAML | 53 文件，约 1.26 万有效行 | App/Core 的 cs/axaml/csproj/json |
| 自写程序集 | 约 0.36 MiB | `LlmLauncher.dll` + `LlmLauncher.Core.dll` |
| 框架依赖目录发布 | 41.83 MiB | win-x64，不含 native PDB |
| 自包含普通目录 | 118.50 MiB | win-x64，不含 native PDB |
| 自包含单文件 exe | 52.28 MiB | 压缩、单文件、无 native PDB |
| 单文件 ZIP | 46.65 MiB | 仅含最终 exe |

### 1.2 运行基线

测试环境：当前开发机，Release 框架依赖副本，加载完整 `config.json`，未启动模型引擎。

| 场景 | 工作集 | 私有内存 | 句柄/线程 | 备注 |
|---|---:|---:|---:|---|
| 主窗空闲 30 秒 | 213.7 至 214.5 MiB | 215.2 至 216.7 MiB | 约 793 至 807 / 69 至 74 | 空闲 CPU 约系统总量 0.03% |
| 首次打开监控窗 | 228.4 MiB | 227.0 MiB | 879 / 78 | 相对主窗增加约 15 MiB |
| 首次关闭监控窗后 | 242.9 MiB | 232.9 MiB | 855 / 72 | 工作集未及时归还系统 |
| 连续开关第二轮 | 243.3 至 246.7 MiB | 228.4 至 243.7 MiB | 约 866 至 885 / 73 至 75 | 句柄稳定在约 866，未观察到第二轮继续累积 |

> 工作集不回落不等于托管泄漏。Avalonia/Skia、LHM 驱动缓存和 .NET 保留内存需要分别归因。当前只能确认：普通关闭路径已解除主要订阅，但仍需做 20 次循环和 1 小时长跑验证。

### 1.3 已确认的高价值问题

| 优先级 | 问题 | 证据 | 影响 |
|---|---|---|---|
| P0 | 退出未确定性停止/释放引擎服务 | `LlmLauncher.App/App.axaml.cs:OnExit`、`LlmLauncher.App/ViewModels/MainViewModel.cs:Dispose`、`LlmLauncher.Core/Launch/LauncherService.cs:Dispose` | 引擎子进程、模型内存、显存和驱动句柄可能遗留 |
| P0 | 日志存在 Hub 与兼容 `LogLine` 两条通道 | `LlmLauncher.Core/Launch/LauncherService.cs:Append`、`LlmLauncher.App/ViewModels/MainViewModel.cs:OnLaunchLogLine` | 同一行可能显示 `[日志]` 与原文两份，并产生双投影 |
| P0 | 每行日志都回投 UI Dispatcher | `LlmLauncher.App/ViewModels/MainViewModel.cs:OnOutputLineAdded` | 高频日志产生大量 DispatcherOperation、闭包和延迟 |
| P0 | 日志落盘位于 UI 刷新路径 | `LlmLauncher.App/ViewModels/MainViewModel.cs:FlushOutput`、`LlmLauncher.Core/Launch/LogFile.cs:Write` | `AutoFlush` 和磁盘抖动可阻塞 UI |
| P0 | 显存预检在一次状态更新中执行两次 | `LlmLauncher.App/ViewModels/MainViewModel.cs:UpdateRunState` | 每次可能多耗时约 0.3 秒，并重复驱动访问 |
| P1 | 每行日志创建独立 `SolidColorBrush` | `LlmLauncher.App/ViewModels/MainViewModel.cs:AppendVisible`、`LlmLauncher.App/ViewModels/BenchViewModel.cs:AppendLog` | 两窗同时可达约 4000 个等价画刷并制造 GC 压力 |
| P1 | 附属窗 Show 失败不释放已创建 VM | `LlmLauncher.App/ViewModels/MainViewModel.cs:OpenBench`、`LlmLauncher.App/ViewModels/MainViewModel.cs:OpenMonitor` | 异常重试可能遗留线程、订阅和 LHM 对象 |
| P1 | 主视图卸载会永久移除挂接 | `LlmLauncher.App/Views/MainView.axaml.cs:OnUnloaded` | Hide/Show 或宿主变化后可能失去滚动、跳错和响应式布局 |
| P1 | 弹层 owner 固定为主窗 | `LlmLauncher.App/Services/DialogService.cs:Attach` | 主窗隐藏时，测速窗确认框没有可靠宿主 |
| P1 | 发布参数未固化 | `LlmLauncher.App/LlmLauncher.App.csproj` | 52.28/46.65 MiB 不能仅从仓库稳定复现 |

## 2. 不复用的边界

以下边界继续保留，不能用“减少对象”或“统一逻辑”为由合并：

- `EngineConfig` 与 `EngineCapabilities` 不合并。前者是外部 JSON DTO，后者是校验后的冻结能力。
- `LaunchPlan`、`ActiveRun.Plan` 与准备页当前选择不合并。启动快照必须与后续选择隔离。
- `EngineOutputHub` 与 `LogFile` 不合并。内存窗口和持久化 sink 的生命周期、清空和裁剪语义不同。
- `SystemSampler` 实例与静态 `ProbeVram` 的 GPU 专用 `Computer` 不合并。LHM Ring0/Close 约束优先。
- `EngineMetrics` 与 `BenchmarkService` 的 `HttpClient` 不强行共用。短轮询与长流式请求的超时、取消、连接池策略不同。
- `BenchmarkService` 与 `BenchmarkRunner` 保持分层。只移出历史 CSV 存储和纯解析原语。
- 主窗、测速窗、监控窗的 View/ViewModel 不合并。仅共享无状态 UI 线程桥、命令、画刷和窗口协调逻辑。
- 16 个监控瓦片暂不改成动态 `ItemsControl`。现有布局和稳定 UIA 标识优先。
- `MetricBar` 不改成 Arc Chart。自绘用于保留 `double?[]` 的 `null` 断线语义。

## 3. 实施原则

1. 先行为正确，再复用压缩，最后实验 Trim/AOT。
2. 每个工作包独立提交；不得把日志、UI 和发布改动混进同一个提交。
3. 可见界面默认不变。若必须改 UI，以 PrintWindow + UIA 对照验收。
4. 可测量指标必须前后对比，不用“感觉更快”作为完成条件。
5. 任何缓存必须有上限；任何后台队列必须有界；任何等待必须有超时和取消。
6. 新抽象只在至少两个真实调用点复用，或能消除一组超过 100 行的重复规则时引入。

## 4. 工作包

| 工作包 | 主题 | 优先级 | 状态 |
|---|---|---|---|
| AO-00 | 基线与守护 | P0 | 已完成：基线已记录，性能脚本已落地 |
| AO-01 | 退出生命周期 | P0 | 已完成：异步停止、幂等释放、stub 进程树验证 |
| AO-02 | 日志单通道与有界写入 | P0 | 已完成：Hub 单源、后台 sink、10 万行验证 |
| AO-03 | 采样与活动运行快照 | P0 | 已完成：单次预检、运行快照隔离 |
| AO-04 | 死代码与基础复用 | P1 | 已完成：删除旧模型条/隐形预览/旧选择器状态与冗余声明 |
| AO-05 | 窗口、弹层与通知生命周期 | P1 | 已完成：重新挂接、owner、异常释放、通知封顶 |
| AO-06 | Core 协议与扫描复用 | P1 | 已完成：EngineEndpoint、BenchHistoryStore、遍历器 |
| AO-07 | 监控分配与托盘驻留 | P2 | 已完成：日志画刷缓存、监控少一次数组分配、隐藏暂停投影 |
| AO-08 | 发布配置与包体 | P1 | 已完成：两个 Profile、Windows-only 资产、PDB 排除 |
| AO-09 | 裁剪与 AOT 研究 | P3 | 冻结 |

### AO-00 基线与守护

**优先级**：P0；**风险**：低；**依赖**：无。

- 在本页维护运行、包体和文档基线。
- 零依赖性能脚本位于 `tools/perf-smoke.ps1`（pwsh 7），记录工作集、私有内存、句柄、线程、空闲 CPU 和关键窗口开关结果，并对窗口开关、空闲 CPU（默认 ≤5%）、句柄增长（≤32）与线程增长（≤8）做阈值断言（可用参数覆盖）；通过稳定 AutomationId（`Nav.Monitor` → `Monitor.OpenStandalone` / `Monitor.Window`）驱动当前监控页与独立窗口。
- 脚本只操作临时发布副本，并通过 `--state-root` 把状态根隔离到临时目录，不改正式 `%LOCALAPPDATA%\LlmLauncher` 下的 `config.json`、`ui-state.json`、日志和 `bench-history.csv`。
- 截图/UIA 取证统一走 `tools/ui-capture.ps1`（PID 定位、PrintWindow、UIA 树、空图校验、JSON 结果）与 `tools/canvas-shot.mjs`（CDP 参数化截图）；工具静态漂移检查在 `scripts/verify-tools.ps1` 并由 `verify.ps1` 执行。
- 建立 fake child 场景，用于退出、日志洪水和停止流程测试，不依赖真实模型。
- 验收：已完成一次主窗/监控窗开关实测；默认 3 次、长跑 20 次仍作为后续回归口径。

### AO-01 退出生命周期

**优先级**：P0；**风险**：中；**依赖**：AO-00。

- 退出入口先阻止新操作，再异步停止引擎，设置明确超时，并以进程树 Kill 兜底。
- `MainViewModel` 的释放链补齐 `LauncherService`、`LogFile` 和刷新取消源。
- 关闭确认文案与实际退出行为保持一致；不得在 UI 线程同步等待长任务。
- 验收：启动可控 stub 子进程后退出启动器，父进程和子进程树全部消失；端口释放；下次启动正常。
- 不改变正常运行时的停止按钮语义和 `RunId` 单调规则。
- 实施结果：退出入口已改为异步、异常隔离和重复调用保护；`MainViewModel` 共用一条异步释放链；可控 `cmd.exe` 子进程及孙子进程在运行中退出后全部结束。

### AO-02 日志单通道与有界写入

**优先级**：P0；**风险**：中低；**依赖**：AO-00。

- 以 `EngineOutputHub` 为日志唯一事实源，移除 UI 对兼容 `LogLine` 的二次投影。
- 后台日志到达只置 dirty flag，不再逐行 `Dispatcher.Post`。
- 80ms UI 刷新继续批量读取 Hub；过滤、跟随、清空、跳错和 2000 行上限保持。
- 文件落盘移到独立有界后台 sink；队列满时丢弃副本并记录诊断，不能阻塞引擎 stdout。
- 验收：fake child 连续产生 10 万行，不出现 `[日志]` 与原文双份；UI 不冻结；Hub/UI 均有界；日志文件轮转仍只保留最近 10 个。
- 不删除 Hub 的历史回放能力，不改变日志等级分类规则。
- 实施结果：兼容 `LogLine` 通道已删除，后台 dirty flag 不再逐行回拨 UI；文件 sink 使用每会话 16384 行有界队列。假 child 10 万行实测首行、尾行和 `[done]` 全部落盘，未出现 `[日志]` 双投影，未触发 dropped。

### AO-03 采样与活动运行快照

**优先级**：P0；**风险**：中低；**依赖**：AO-00。

- 一次状态更新只执行一次显存采样，并把同一结果传给摘要、告警和启动确认。
- 显存采样仍停留在用户停止的选择/确认路口，不加入高频 UI 路径。
- 运行标题、端点、参数档、上下文、网页对话和托盘统一从当前 `ActiveRun.Plan` 投影。
- 准备页继续使用当前选择；运行页不得受运行中改选引擎或模型影响。
- 验收：运行中切换选择，网页按钮和运行摘要仍来自启动快照；点击启动确认只观察到一次预检。
- 实施结果：状态刷新只执行一次 `ProbeVram`；启动确认文案提取为独立构造方法；运行页上下文和网页对话路径统一读取 `ActiveRun.Plan`，准备页仍绑定当前选择。

### AO-04 死代码与基础复用

**优先级**：P1；**风险**：低；**依赖**：AO-02、AO-03。

- 删除无引用 `CardStripPanel`，同步更新架构和主窗文档。
- 删除无绑定 `ParamPreview`、`CopyButtonText`、复制复位定时器、旧 Popup 列表状态及相关死命令。
- 清理未使用的 Lucide 声明、App 中冗余的直接 LHM 引用、未调用 helper 和失效的额外 friend assembly 声明。
- 提取共享 `RelayCommand`、`UiThread.PostIfAlive`、语义状态画刷和日志有界集合 helper。
- 主窗和测速窗共享日志条目/画刷缓存，但保留各自面板和生命周期。
- 验收：源码净减少数百行；UIA 可见控件、自动化 ID 和视觉布局不变；日志颜色与 2000 行上限不变。
- 实施结果：已删除 `CardStripPanel`、`ParamPreview`、复制提示定时器、旧 Popup 状态、未绑定选择命令、19 个未使用 Lucide 声明、App 重复 LHM 引用、失效 friend、无调用 Toast/屏外 helper 和两个附属窗无效命令；当前选择仍由 `arc:Select` / `RadioCards` 驱动，最近组合命令保留。

### AO-05 窗口、弹层与通知生命周期

**优先级**：P1；**风险**：中；**依赖**：AO-04。

- 附属窗创建后若 Show 失败，立即释放 VM、订阅和采样线程。
- 同一运行中监控窗始终激活复用；换运行由 Monitor VM 原地切换。测速窗仍按固定 `RunId` 失效重建。
- `MainView` 的 Loaded/Unloaded 挂接必须对称，Hide/Show 后滚动、快捷键事件和响应式布局仍有效。
- 配置警告更新时同步刷新 Tooltip。
- Dialog owner 改为调用窗口或活动窗口，不再固定依赖主窗。
- 通知队列和隐藏态回显设上限，保留最近 20 至 50 条。
- 验收：监控和测速分别开关 20 次，线程/句柄不单调增长；主窗隐藏再显示后功能完整；附属窗确认框宿主正确。
- 实施结果：`MainView` 的 Loaded/Unloaded 已对称挂接；附属窗 Show 失败会释放 VM；监控窗跨运行复用同一采样器，测速窗仍按 RunId 失效；Bench 弹层使用自身窗口 owner；隐藏通知队列与回显封顶 30 条；配置诊断 Tooltip 改为绑定属性并在刷新时通知。

### AO-06 Core 协议与扫描复用

**优先级**：P1；**风险**：中；**依赖**：AO-03、AO-04。

- 新增 Core 端点值对象，统一 `0.0.0.0`、IPv6、WebUI、`/metrics`、`/v1/models` 和 API key 的基址规则。
- 提取 `BenchHistoryStore` 和强类型历史行，统一表头迁移、BOM、裁剪、读取和趋势解析；App 不再硬编码 CSV 列号。
- 提取内部安全目录遍历器，统一取消、重解析点规避和诊断；Engine/Model 仅保留文件筛选与业务映射。
- 评估 `UiStateStore`：保留共享对象，统一原子写和防抖；不并入 `ConfigService`。
- 验收：旧 17/19 列表头迁移通过；同运行指纹趋势隔离不变；重解析点目录不递归；窗口几何仍能恢复。
- 实施结果：`EngineEndpoint` 已统一 WebUI、metrics、测速请求、端口预检和 TCP 就绪 host；`BenchHistoryStore` 已统一 20 列表头、17/19 列表头迁移、追加、裁剪、BOM 和趋势筛选；Engine/Model 已共用 `CatalogDirectoryWalker`。经复核，本阶段不引入 `UiStateStore`。

### AO-07 监控分配与托盘驻留

**优先级**：P2；**风险**：中低；**依赖**：AO-05、AO-06。

- 监控 60 点历史先去掉中间 `raw` 数组；是否复用结果缓冲由控件刷新协议决定，不能只改引用等待属性通知。
- 缓存 `MetricBar` 的 Brush/Pen 和日志画刷，避免每秒或每行创建等价对象。
- 主窗隐藏到托盘时暂停 UI 可见投影和指标刷新；保留 Hub、文件日志和磁盘历史，重新显示时按游标重建。
- 不销毁主窗，不改变“关窗缩托盘”行为。
- 验收：监控运行 1 小时，私有内存和句柄无单调增长；托盘隐藏 1 小时稳定；恢复后日志和指标完整。
- 实施结果：日志与测速 `SolidColorBrush` 按等级缓存；`MetricBar` 缓存 Fill/淡色 Fill/Pen；监控历史不再分配中间 `raw` 数组；主窗隐藏/最小化时暂停日志和指标 UI 定时器，重新显示后从 Hub 补投影并立即刷新指标。隐藏 3 秒 CPU 实测约 15.6ms，第二实例唤醒恢复成功。

### AO-08 发布配置与包体

**优先级**：P1；**风险**：中低；**依赖**：AO-01、AO-04。

- 固定 `win-x64` 发布 Profile，至少提供“自包含目录版”和“自包含单文件版”两个 SKU。
- 显式从 publish 文件集合排除 `*.pdb`，防止 `libSkiaSharp.pdb` 和 `libHarfBuzzSharp.pdb` 重新进入目录包。
- 实验 Windows-only Avalonia 包集：`Avalonia.Win32 + Avalonia.Skia + Avalonia.HarfBuzz`，移除 X11/Native/FreeDesktop 路径。
- 清理与传递依赖重合的直接引用只改善依赖图，不作为包体收益承诺。
- 单文件优先便利性；目录版优先启动速度和较低内存。默认主 SKU 在实测后确定。
- 验收：单文件无 PDB；预计缩小 0.5 至 1.0 MiB；目标区间 51.3 至 51.8 MiB；目录版仍可从仓库复现。
- 不在本工作包启用 Trim、AOT、软件渲染或字体替换。
- 实施结果：`.pubxml` 固定目录版/单文件版；目录包 `116.75 MiB`、PDB `0`；单文件 `51.63 MiB`、PDB `0`，selftest 和 UIA 冒烟通过。Windows-only 包集比旧目录包减少约 `1.75 MiB`。
- 发布统一走 `scripts/publish.ps1`（`-Sku folder|single`）；裸 `dotnet publish` 会带 `libSkiaSharp.pdb` 与 `libHarfBuzzSharp.pdb`（约 100 MB），不要用。

### AO-09 裁剪与 AOT 研究（冻结）

**优先级**：P3；**风险**：高；**依赖**：单独决策。

- 先完成编译绑定改造和反射边界清单，再实验 `PublishTrimmed`。
- Native AOT、软件渲染去 ANGLE、移除 Inter/Arc Fonts 都作为独立实验分支。
- 不以牺牲视觉、动态 DataTemplate、LHM 或 Arc 行为换取未经验证的包体收益。
- 若无法给出全量 UIA、测速、监控和发布包验收，本工作包保持冻结。

## 5. 执行顺序

| 波次 | 工作包 | 目标 |
|---|---|---|
| 1 | AO-00、AO-01 | 先消除退出遗留和不可重复测量 |
| 2 | AO-02、AO-03 | 消除日志双通道、UI 高频回投和重复显存采样 |
| 3 | AO-04、AO-05 | 清理死代码，收敛 UI 基础件和窗口生命周期 |
| 4 | AO-06、AO-08 | 收敛 Core 协议并固化发布策略 |
| 5 | AO-07 | 做需要长跑数据的分配和托盘优化 |
| 6 | AO-09 | 只有独立批准时实验裁剪/AOT |

每个工作包可拆多次提交，但每次提交必须满足：单一目的、可独立回滚、构建 0 警告 0 错误、对应 UIA/selftest 通过。

## 6. 验收矩阵

| 项 | 放行条件 |
|---|---|
| 构建 | `dotnet build LlmLauncher.slnx` 0 错误、0 警告 |
| 自检 | `LlmLauncher.exe --selftest` 退出码 0 |
| 日志洪水 | 10 万行无重复投影，Hub/UI 有界，UI 可操作，文件轮转正常 |
| 显存预检 | 单次更新只采样一次；监控窗开着点启动后不得整排变 `—` |
| 退出 | stub 引擎及子进程树全部结束，端口释放，日志关闭 |
| 附属窗 | 监控/测速各开关 20 次，句柄和线程不单调增长 |
| 长跑 | 主窗隐藏 1 小时、监控运行 1 小时，私有内存和句柄稳定 |
| UI | PrintWindow + UIA 读取真实文本；可见布局和自动化 ID 不退化 |
| CSV | 20 列新表、旧 17/19 列表头迁移和趋势隔离均通过 |
| 配置 | `config.json` SHA256 不变；正式状态文件不被测试覆盖 |
| 发布 | 目录包无 PDB；单文件无 PDB；体积和 SHA 可复现 |
| 文档 | docs/README.md 的防漂检查、引用检查、围栏和行数限制全部通过 |

### 6.1 性能记录规则

- 每个工作包记录：工作集、私有内存、句柄、线程、空闲 CPU、日志分配压力、监控开关轮次。
- 单次数字只作参考；至少连续 3 次同场景取中位数。
- 内存变化低于测量噪声时，记录“无显著变化”，不得包装成收益。
- 不以工作集单次下降作为完成条件；优先看私有内存趋势、句柄趋势和分配率。

## 7. 预期收益

| 方向 | 现实预期 |
|---|---|
| 可维护性 | `MainViewModel` 死面和重复基础件减少数百行；日志、窗口、发布规则各有单一入口 |
| 行为正确性 | 退出不遗留引擎；运行页使用启动快照；日志不再双份 |
| UI 响应 | 删除逐行 Dispatcher.Post 和 UI 线程刷盘，日志洪水下更稳 |
| 托管分配 | 日志画刷、监控历史临时数组和重复字符串明显减少 |
| 驻留内存 | 首轮争取个位数至十余 MiB 的可测改善；不得承诺超过证据的数字 |
| 发布体积 | Windows-only 资产预计让单文件缩小约 0.5 至 1.0 MiB |
| 单文件缓存 | 保留单文件便利性时仍会向 `%TEMP%\.net\LlmLauncher` 解压 native 资产 |

主窗基座仍由 .NET、Avalonia、Arc、Skia 和 LHM 决定，合理预期仍在 200 MiB 量级。若不接受该基座，需要更换 UI 技术栈，不属于本方案。

## 8. 暂不决定

- 默认发布主 SKU 选目录版还是单文件版。
- Windows-only Avalonia 包集是否影响 Arc 动画、字体和托盘视觉。
- 托盘隐藏时暂停投影的收益是否足够大。
- 是否值得进行编译绑定和 Trim 改造。
- SDK 文档版本 10.0.401 与当前实际 SDK 10.0.403 的固定策略。

这些决定必须在 AO-00 基线和对应工作包实测后更新本页，不在计划阶段预设答案。

## 9. 当前交付状态

- AO-00..08 已完成并分别提交；AO-09 未实施。
- 最终验证：解决方案 0 警告 0 错误；selftest 0；日志 10 万行、退出进程树、托盘唤醒、监控开关和两套发布包均已实测。
- 发布结果：自包含目录 `116.75 MiB`，自包含单文件 `51.63 MiB`，两者 PDB 均为 0。
- 后续若启动 AO-09，必须单独开任务并重新评估编译绑定、Trim/AOT 和视觉回归，不沿用本页完成状态。
