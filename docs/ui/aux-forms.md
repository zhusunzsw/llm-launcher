# UI：附属界面（测速 / 监控 / 环境变量 / 引擎与目录设置）

> 读者：要改测速页、监控页/独立监控壳、环境变量对话框的人。
> 覆盖源码：`LlmLauncher.App/Views/BenchPanel.axaml`、`LlmLauncher.App/Views/BenchPanel.axaml.cs`、`LlmLauncher.App/ViewModels/BenchViewModel.cs`、`LlmLauncher.App/Views/MonitorPanel.axaml`、`LlmLauncher.App/Views/MonitorPanel.axaml.cs`、`LlmLauncher.App/Views/MonitorWindow.axaml`、`LlmLauncher.App/Views/MonitorWindow.axaml.cs`、`LlmLauncher.App/ViewModels/MonitorViewModel.cs`、`LlmLauncher.App/Controls/MetricBar.cs`、`LlmLauncher.App/Controls/RingMeter.cs`、`LlmLauncher.App/Controls/TileHost.cs`、`LlmLauncher.App/Dialogs/EnvDialog.axaml`、`LlmLauncher.App/Dialogs/EnvDialog.axaml.cs`、`LlmLauncher.App/Dialogs/EngineDialog.axaml`、`LlmLauncher.App/Dialogs/EngineDialog.axaml.cs`、`LlmLauncher.App/Dialogs/DirectoryDialog.axaml`、`LlmLauncher.App/Dialogs/DirectoryDialog.axaml.cs`、`LlmLauncher.App/Services/WindowGeometry.cs`、`LlmLauncher.Core/Launch/EngineOutputHub.cs`、`LlmLauncher.Core/Launch/LaunchProbe.cs`、`LlmLauncher.Core/Bench/BenchmarkRunner.cs`、`LlmLauncher.Core/Data/EngineCapabilities.cs`
> 校对：176623e（2026-12-29 监控页 #77–#79 实现后文档同步）

> 目标视觉/布局与设计工作流见 [`calm-console-design-system.md`](calm-console-design-system.md)（Calm Console 画布）；**本页仍是已实现行为与控件契约的唯一入口**，画布尚未落地的内容不视为现状。

## 0. 一句话

测速与性能监控是**主窗内的两个模式页**（`BenchPanel` / `MonitorPanel`），不再各自弹独立窗；性能监控另保留一个可选的独立壳（`MonitorWindow`，里面装的仍是同一个 `MonitorPanel`）。环境变量、添加/编辑引擎、目录设置是主窗内的模态对话框。三者**与主窗同构：XAML（`.axaml`）+ 后台（`.axaml.cs`）+ ViewModel（VM）**；没有 WinForms 的 Designer 层。

## 1. 共同规矩

| 规矩 | 做法 |
|---|---|
| 建窗口 | `.axaml` 放布局/控件/主题资源，`.axaml.cs` 放窗口生命周期与交互，VM 放状态与命令；`InitializeComponent()` 由生成的 `InitializeComponent` 调用，**没有 `.Designer.cs`** |
| 构造函数 | 第一句 `InitializeComponent()`，之后只做依赖注入、设 `DataContext` 与事件接线 |
| 控件字段 | XAML 里 `x:Name` 生成的是内部字段，不需要手工声明、也不存在 `readonly` / CS0191 问题 |
| 配色 | `Program.cs` 的 `WithTheme` 注册 `Theme/Palette.cs` 的 Calm Console Arc 语义色；`Styles/CalmTokens.axaml` 承载补充色/字号/间距/圆角/命中区资源并由 `App.axaml` 合并，**本页不复制色值** |
| 布局 | `Grid` + `Border` 分区；尺寸全用 DIP，不写 `Px()`、不按 `DeviceDpi` 手工换算 |
| 按钮 | `arc:Button Variant`（`Primary` / `Secondary` / `Ghost` / `Text` / `Danger`）表达语义；`Size=Small` = Compact 32 DIP，默认/`Medium` = Standard 40 DIP；共享样式在 `Styles/Foundation.axaml`，不再 `MouseEnter`/`MouseLeave` 手工换底色或写页面私有主按钮样式 |
| 后台回调 | 一律 `Dispatcher.UIThread.Post/Invoke/InvokeAsync` 回 UI 线程；窗口 `Closing` 后投递要吞 `ObjectDisposedException` / `InvalidOperationException` |
| 窗口几何 | `LlmLauncher.App/Services/WindowGeometry.cs` 统一读写 `ui-state.json`；`Position` 是物理像素、`Width`/`Height` 是 DIP，屏幕信息用 `Avalonia.Platform.Screen` |
| 模态键盘 | 五个 `arc:Dialog` 对话框打开时焦点落在可见初始控件（默认关闭按钮），Tab 在对话框内循环、不逃到背景；Esc / 取消关闭后焦点回到触发入口（`EngineDialog` / `LoggingSettingsDialog` / `DirectoryDialog` / `ElectricityDialog` / `EnvDialog` 已走查） |
| 自绘 | 仅 `MetricBar`（进度条 + 60 点 sparkline）自绘；Arc `ChartSeries.Values` 缺值按 0，会破坏 `double?[]` 的 null=断点语义，故此处不用 Arc 曲线控件（已知坑 8） |

> **缩放重绘**：旧 WinForms 版需要在 `Resize` 里 `Invalidate(true)` 防梳齿状残影；Avalonia 由布局系统自动重绘，
> `MetricBar` 是 `Control` 自绘，**不需要** `Resize` / `Invalidate` 手动全量重绘（见 [`../modules/monitor.md`](../modules/monitor.md) §4 历史注记）。

## 2. `BenchPanel` —— 测速页

UR-05 已实施为 Arc 操作台：

- 宿主是 `BenchPanel.axaml:UserControl`，没有自己的窗口与 `TitleBar`；页名由主窗左侧导航栏的「测速」档体现，标题只出现一次。
- **空态**：无运行会话时只显示中央一张安静卡片（「先启动服务，再开始测速。」+ 当前预设说明 + 真实 `PlanChips` + 「未启动服务 · 耗时预期…」+「调整配置」）；有会话未开始显示「可以开始测速。」；无结果结束/失效各有真实说明。空态不渲染 KPI 卡、空表、空曲线，开始测速按钮禁用但保持 112×40 尺寸。
- **页头**：页标题「测速」+ 快测/标准测/全面测 `SegmentedControl` + 实时状态文本（Tooltip / `LiveSetting=Polite`）+ 历史 CSV（Ghost）；开始测速（Primary）/停止（Danger）共用一个位次，测速运行中显示「停止」。面板不再有独立页脚；会话身份由标题栏/运行页承担。
- **配置默认收起**：页头下方「测速配置」面板由 `IsOptionsOpen` / `ToggleOptionsCommand` 控制；语料、长度阶梯、轮数、最大输出 token、超时秒常显在展开区，专项、长稳、题集、自定义语料、复用、换页、并发收在同一「高级选项」`Accordion`。原「长稳（opt-in）」「题集（opt-in）」改为「长稳（可选）」「题集（可选）」；快测禁用项给出「标准测起可用」提示，非全面测禁用项给出「仅全面测可用」提示，自定义语料提示需先在 config 填写 prompt。
- **结果态**（有行或测速中）：一行配置摘要（档位 badge + PlanSummaryText + 调整配置）；**白话摘要卡**（`PlainSummaryHeadline` 是否正常 / 失败或取消场景数 / 提示数、`PlainSummaryTtft` 首字等待秒数与很快/正常/偏慢、`PlainSummarySpeed` 回答速度与流畅/正常/偏慢，缺读数显示「—」；右侧「原始指标」按钮展开 `RawSummaryText` 列出每行 decode P95、ITL P50/P95、TPOT 与首字延迟）；三张 KPI 卡与原始表格/详情保持原样：最佳 DECODE 中位（保留 1 位小数 / tok/s）、最低首字延迟（ms）、场景完成（已完成行数 / 全部有效或失败徽章 / 用时与总轮数）。
- **左右分栏**：左侧场景结果表 5 列（场景+长度 tag / 首字 ms / PREFILL / DECODE / 接受率；数值列宽 `64/72/68/92`，接受率列 92 以完整显示 `96/128 (75%)`），选中行蓝色洗底，底部显示选中提示与「N 行 · 成功 x · 失败 y」；完整场景名、备注与旧字段保留在 Tooltip / `BenchRow` 与 CSV。右侧所选场景「逐段 decode 速度」曲线（`arc:LineChart` + 均值虚线）、2×2 统计（中位 DECODE / 峰值 DECODE / 首字延迟 / 投机接受率）、底部 Prefill/输出摘要与「执行日志」切换（详情卡内切换执行日志 ListBox，再点收起）。
- **高度与窄窗**：结果内容放在纵向 ScrollViewer 中，主分栏 536 DIP 高；展开配置或窗口较矮时整块可滚动，结果表/曲线不被挤没。面板宽度 `<900 DIP`（约窗口 `<980`）时 `BenchPanel.axaml.cs` 的 SizeChanged 把 `ResultsLayout` 由两列（`1.48*,0.92*`）收为上下堆叠单列：`ResultsTableCard` 420 DIP 在上、`ResultsDetailCard` 536 DIP 在下、`RowSpacing=12`，宽窗恢复左右两列；窄窗下五列按 `*` + `64/72/68/92` 固定数值列可达，接受率列不裁切、行文本超长省略并保留 Tooltip。
- **空态/禁用原因**：`StartHint` 按会话、失效状态、档位与待选项给出真实原因（无会话先启动服务；缺待选提示至少勾选一个语料或长度阶梯；运行中提示可停止）；状态文本只在页头显示，不在空态再复述旧引导。

**构造注入**：`LauncherService`（运行身份校验与 Hub 查询入口）、`RunId`、
`LaunchPlan`（端点、API key、模型显示名与冻结 `EngineCapabilities`）、`BenchmarkConfig`、
`AppRoot`（历史 CSV 落点）、`IDialogService` 与 `INotificationService`、可空的监控传感器探针。这些由 `MainViewModel.cs:EnsureBenchVm` 传入，VM 由主窗持有（`BenchVm` 属性绑到面板 `DataContext`），并注册主窗为弹层 owner；换 `RunId` 时主窗先 `Dispose` 旧 VM 再建新的。

构造时用 `RunId` 建立 `BenchmarkService(EngineOutputHub, RunId)`；KV 池从 Hub 会话摘要读取，`null` 才退回默认 16384 并在就绪日志里说明。

| 区 | 控件 | 说明 |
|---|---|---|
| 顶选项 | 页头 `SegmentedControl` 档位 + 折叠配置面板 | 展开后所有既有语料/长度/轮数/最大输出 token/超时/并发/专项/长稳/题集仍可编辑；级别切换解锁关系不变 |
| | 语料勾选：数数字 / 随机四位数 / 散文 / 自定义（config `prompt` 空则禁用） | 三语料对照 = 投机解码真实收益 |
| | 长度阶梯：pp128 / pp4k / pp16k / pp64k + 短出 128 | 默认勾 4k / 16k（64k 需引擎上下文允许） |
| | 并发 ×2 / ×4 / ×8 路 + 复用测试 + 超窗换页 | L3 专项 |
| | `arc:Button`：`开始`（Primary）/ `停止`（Secondary）/ `历史 CSV` / `历史趋势`（Ghost）+ 状态标签 | 停止 = 取消当前场景、收尾中请求及时返回 |
| 结果表 | `ListBox.bench-table`（`SelectedItem` 绑定 `SelectedRow`），主表 **5 列**：场景+长度 tag / 首字 ms / PREFILL / DECODE / 接受率 | 行随 `ScenarioDone` 追加；选中行蓝色洗底；完整场景名/备注 tooltip；旧输入/输出/并发/轮等字段保留在 `BenchRow` 与 CSV |
| 曲线/详情 | `arc:LineChart` + 两条 `arc:ChartSeries` + 2×2 统计 | 逐段曲线与历史趋势共用图表；详情卡显示中位/峰值 DECODE、首字、接受率与 Prefill/输出摘要；没有 DPI 计算、没有 `Panel.Paint` |
| 过程日志 | 详情卡「执行日志」切换（`IsLogOpen` / `ToggleLogCommand`） | `ListBox` 绑定 `Logs`，文本按等级着色，封顶 2000 行批量裁切；未打开时不占结果高度 |

> 结果表不设「语料」列 —— 场景名以语料开头，信息重复。

**档位提示原文（必须照抄，禁止 HTML 原型里的 15s/2min/6min）**：
`快测≈1分钟 · 标准测≈5-10分钟 · 全面测 30 分钟以上（含长预填，别中途关引擎）`；
并发提示：`仅全面测可用 · 并发受引擎 --max-concurrency 限制时为串行排队`。
两条都写在 `BenchPanel.axaml` 的 `TextBlock.Text` 上：档位提示只在档位选择器下方留一份，并发提示在高级选项区内留一份。

**历史趋势**（`ToggleTrendCommand` / `LoadTrend`）：把同一**引擎 + 模型 + 场景 + 运行指纹 + 读数来源**在
`bench-history.csv` 里的历次运行画成折线 —— y = 第 11 列 decode 中位，x = **第几次运行等距排列**
（不是时间轴：中间隔一周也不会把那一段拉宽，图上等距 = 「第 N 次」）。带均值虚线、首末 `MM-dd HH:mm` 刻度，
以及最新一次相对上次的涨跌（tok/s + 百分比，绿涨红跌）。再点一次按钮、或点选任意结果行，即回到逐段曲线
（`OnTableSelectionChanged` 里清趋势状态）；没选中行、或匹配到的点少于 2 个，只提示不切视图。
CSV 由 `BenchHistoryStore.ReadTrend` 解析（引号感知，App 不再维护 `SplitCsv` 或列号）；
表头与坏行跳过，同一时间戳只留一行（一次运行的多场景共用同一时间戳）。
旧 17/19 列行缺少完整运行指纹或来源，不混入新曲线；标题显示当前结果行的短指纹与来源。

**空态**：无结果且不在测速时显示空态卡；`ShowEmptyState = !HasRows && !IsRunning`，`ShowResultsState = HasRows || IsRunning`。有行后不再显示空态卡；运行中无行时结果表显示「测速进行中 · 正在等待第一个场景完成…」。

**运行流**：开跑前校验 `RunId == LauncherService.CurrentRunId` 且服务仍运行 →
`CollectOptions`（勾选项 + config 基线值 → `BenchOptions`）→ `new BenchmarkRunner(_svc, …)`
（`_svc` 绑定本窗 `RunId`，每次查询 Hub 当前会话原文）→ `Task.Run(() => runner.Run(opt))`；
`LogLine` / `ScenarioDone` / `AllDone` 经 `Dispatcher.UIThread.Post` 回 UI 线程。
`BenchOptions.SendStreamOptions` 只取 `LaunchPlan.Capabilities.SupportsStreamUsage`。

**关页/退出**：面板没有自己的关闭按钮。测速运行中点主窗「停止」或关主窗，由主窗先 `ConfirmBenchCloseAsync()` 询问（取消则不停止/不退出），确认后 `StopCommand` 走正常停止链；换会话直接 `Dispose` VM，不再有「免确认关窗重建」这一步。

**会话失效**：新运行 / 停止 / 引擎退出时 `BenchViewModel.cs:OnRunChanged` 订阅 `LauncherService.RunChanged`
立即处理：取消 readiness、停止 Runner、禁止再次开跑并写明原因；旧 `RunId` 日志与迟到结果不能污染本页。
主窗 `OnRunChanged` 见 `RunId` 变化就直接 `Dispose` 旧 VM 并置空，用户再点「测速」时按当前会话内存建。

测速口径本身见 [`../modules/bench.md`](../modules/bench.md)。

## 3. `MonitorPanel` / `MonitorWindow` —— 性能监控页与可选独立壳

UR-04 已实施为 Arc 操作台；#77–#80 按画板 `MonitorStrata.dc.html`（REV 1.12）重排为「页头 → 01 硬件 → 02 模型使用 → 最近请求 → 页脚」。本页是监控面板布局 / 控件 / 独立壳视觉契约的唯一来源；读数采样与格式化口径见 [`../modules/monitor.md`](../modules/monitor.md) §4，主窗接线见 [`main-form.md`](main-form.md) §5.4。

- 主窗内是 `MonitorPanel.axaml:UserControl`（无窗口壳）。`MonitorPanel.axaml.cs:ShowWindowActions`（默认 `False`）控制页头右侧「置顶 / 清峰值 / 复位」是否显示：`MonitorWindow.axaml` 置 `True`，主窗内嵌保持 `False`；`MonitorPanel.axaml.cs:ShowRequestTable`（默认 `True`）控制整张最近请求卡（`MonitorPanel.axaml:RequestCard`，含「生成中」、缓存复用环与四态空态）：独立壳 `False`，主窗内嵌 `True`。
- 独立壳 `MonitorWindow.axaml:ArcWindow`（`Width=940` `Height=660`、`MinWidth=760` `MinHeight=560`，`AutomationId=Monitor.Window`）只负责 `TitleBar`（固定标题「性能监控」+ `SessionContextText`）与承载同一个 `MonitorPanel`（`ShowWindowActions="True" ShowRequestTable="False"`）；面板、VM、采样计数与主窗共享。壳内 `TitleBar` 已有页面标题，面板页头在独立壳里不重复显示标题、只保留「实时 · 1s 刷新」指示（主窗内嵌时标题与刷新指示都在）。
- **面板自上而下**：根 `Grid` 第 0 行是固定 32 高页头（左「性能监控」+「实时 · 1s 刷新」；右电费胶囊 + 最右 102 DIP 窗口槽位：主窗叠「独立窗口」按钮，独立壳放 `WindowActions`）→ 第 1 行唯一 `ScrollViewer`（禁用横向滚动）内 `ContentStack`（顶部不再有页面级 `arc:Alert`）：①「01 硬件 · HARDWARE」标题 + `HardwareGrid`：GPU 主卡（卡头徽标 + `GPU0` + `GpuNameText` + `GpuTotalText`；主区 4 列 = GPU 利用率 88 px `RingMeter` / 当前功耗大字 + `GpuPowerStatsText` + 火花条 / 温度大字 + 火花条 / 显存大字 + 单位 + 火花条；底部 28 px 参数带 4 格 = 显存温度 / GPU 频率 / 风扇 / PCIe，均只显示 `Value`，格间与参数带顶部不画分隔线）与主机卡（2 列 × 3 行 = CPU 占用 / CPU 温度 / CPU 功耗 / SSD 温度 / 内存 / 磁盘 I/O；每格 = 标题 + `Value`，CPU 占用与内存另带 4 px 占比条，无 Note 绑定、无管理员锁图标）→ ②「02 模型使用 · MODEL USAGE」标题 + `ModelUsageGrid`：引擎运行卡（卡头 = 徽标 + 引擎名 + 状态胶囊 + 阶段文案 + 模型/版本；右上「已运行」+ `Tiles[15]`；状态胶囊背景取 `Border.engine-state` 的 `SurfaceMuted`，边框 / 圆点 / 文字取 `Tiles[0].ValueBrush`；下方三张速度卡 = 解码 / 预填充 / DRAFT 命中，各为大字 + 30 px 火花条 + 小字，**`Note` 仅在这三张速度卡绑定**）、专家缓存卡（76 px 命中环 + 显存专家 / 缓存 / 落盘三行）、上下文环卡（104 px 环 + 标签 + 已用/上限）→ ③ 全宽最近请求卡 → ④ 页脚（`StatusText` + `StatusSubText`，`ToolTip` 绑定 `HardwareTip` 显示 GPU 型号）。
- **专家缓存卡显示条件**：仅当引擎家族 `MetricsSchema` 为 Basalt 或 Strata，且 `/metrics` 给出任一专家数字段（槽位 / 槽位总数 / 缓存 / 缓存总量 / 落盘）**或**引擎输出 done 行 `hit=` 命中率（`LiveGenParser.ExpertCacheHitPct`，来自日志、不是 /metrics 字段）任一存在时显示（`HasExpertCard`）；缺项写「—」不写 0，llama.cpp 整卡隐藏（桌面 `ModelUsageGrid` 回退为 `*,160`，引擎卡自动变宽）。专家卡不占 20 项 tile。
- **最近请求卡与四态**：无会话 → 右上「服务未运行」+ 空态引导；无 `/metrics` → 右上「该引擎无 /metrics」、隐藏空表与引导；可达但无 `requests` 字段 → 右上「该引擎的 /metrics 不提供请求记录」、隐藏空表与引导；有数组 0 行 → 右上「还没有完成的请求」+ 空态引导。有行 → 显示表头与 8 列全宽表格（时间 72 / 状态 60 / 提示词 1.3* / 复用 1* / 输出 0.9* / 解码 tok/s 0.9* / 首字 0.8* / 时长 0.8*），卡头固定「最近 12 条」、原因隐藏；最多 12 条、最新在前。「生成中」（绿点 +「生成中」，`IsGenerating`）仅引擎状态为 `generating` 时在卡头显示。缓存复用环在卡头最右，仅在引擎提供 `requests` 表时显示（`ShowCacheReuseRing`；无会话 / 无 `/metrics` / 无 `requests` 字段随环隐藏），成功绿描边，缺项显示轨道环 +「—」。
- **一次归因与唯一例外**：监控页顶部**不再显示页面级 `arc:Alert`**——无运行会话 / 无 `/metrics` / 读取失败（原 `e.Error` 文案）/ 不提供请求记录 / 缺管理员（「部分硬件读数不可用」）均不提示；VM 的 `EngineNotice*` / `AdminNoticeVisible` 属性与 `DescribeEngineNotice` 自检保留但面板不渲染。20 个 `MetricTile` 缺读数只写 `—`、不重复原因，无管理员锁图标；**唯一例外**是最近请求卡：无行时右上仍按四态显示 `RequestsNote` 原因（见上条）。无读数环用同尺寸轨道环 + `—` 占位，不写伪 `0%`。
- **窄窗规则**：`MonitorPanel.axaml.cs:ApplyLayout` 以面板实测宽 `<1140 DIP` 切窄窗（`Grid.panel-root.narrow`），只切桌面 / 窄窗两档，不按像素逐列推算：`HardwareGrid` 单列（GPU 主卡高 188 → 主机卡高 184，行距 2）；`ModelUsageGrid` 纵向单列（引擎运行卡高 184 → 专家缓存卡 106 → 上下文环卡 106，行距 8；专家隐藏时上下文上移、只剩两行）；`ContentStack` 间距 2、上边距 0。窄窗 02 两张派生卡改横向条（专家：环 68 px 居左 + 标题内嵌 + 三组键值横排；上下文：环 82 px 居左 + 标签/值两行），请求表沿用同一 8 列并收紧列宽（复用环 46 px）。860×700 最小窗口的纵向顺序固定为 硬件（GPU 主卡 → 主机卡）→ 模型使用（引擎运行 → 专家缓存 → 上下文环）→ 最近请求，只纵向滚动。
- **20 个 tile AutomationId 契约**：`T_STATE=0 … T_SSD=19` 共 20 个 `MetricTile` 全部保留并各由一处 `TileHost` 挂载，`AutomationId` 为 `tile-00`…`tile-19`（`Index` 与屏幕位置无关），`AccessibleName` 为「标题 + 当前读数」；`TileHost` 无模板，只为让 `tile-NN` 与可读名进入 UIA 树。GPU 利用率 / 专家命中 / 上下文 / 缓存复用环用自绘 `LlmLauncher.App/Controls/RingMeter.cs:RingMeter`（整圆轨道 + 占比弧，无值只画轨道），速度 / 功耗 / 显存 / 主机占用条用 `LlmLauncher.App/Controls/MetricBar.cs:MetricBar`；两者仅按是否显式设置 `AutomationProperties.Name` 决定是否创建 `AutomationPeer`（不判断读数；已命名的无读数环/条仍在 UIA 树中，名称带「—」；未命名装饰环/条不出现），环形与火花条的可读名是同义读数文本（如「上下文占用 37%，3,072 / 8K」「解码速度趋势：当前 42.6 tok/s，均值 41.2 · 峰值 47.8」）。`MetricBar.ShowBaseline` 只影响无有效 series 分支（`Series` 为 null 或长度 <2 时决定是否画基线）；有效 series（≥2 点）只画折线、面积与末端点，不画底基线（与画板一致）。`MetricBar.Fraction/Series/Fill` 与 `RingMeter.Value/Stroke/Track` 均为 `StyledProperty`（AVLN3000：XAML 绑定不认普通 CLR 属性）；无天然上限的项不画空槽，`null` 时整条隐藏。
- **电费胶囊**：面板页头右侧 `Border.status-pill info` + Zap 图标 + `EnergyText`（`HasEnergy=false` 整枚隐藏；电价 ≤ 0 只显 Wh，不足一分显 `＜¥0.01`）；按 GPU+CPU 实际功耗积分，进程内累计、退出清零、不持久化（悬停 `EnergyNote` 写明口径）。
- **样式与字体**：局部字号 / 表格 / 专家 / 页头样式定义在 `MonitorPanel.axaml` 的 `UserControl.Styles`；共享样式（`.section-title`、`.metric-value`、`.meta`、`Border.status-pill`、`.eyebrow`）与 Arc 设计令牌来自 `Styles/Foundation.axaml`，面板通过 `ArcDesignTokenResource` 引用。字体按画板：页头 `page-title` 用 `CalmDisplayFontFamily`（Display），上下文 / 专家标签用 UI 字体（`CalmUiFontFamily`，非 mono），其余等宽读数用 `CalmMonoFontFamily`。VM 的读数 / 状态 / 填充颜色统一取 Calm Console 语义 token（单一来源 `LlmLauncher.App/Theme/Palette.cs:Tokens`，不再硬编码 RGB）；具体色值、逐控件颜色与阈值见 [`../modules/monitor.md`](../modules/monitor.md) §4。
- **旧视觉已移除**：旧模型栏 5 卡、旧硬件 `TilePanel` / 紧凑带与「白话摘要卡」不再渲染；`MonitorViewModel.cs:PlainModelStatusText` / `PlainVramSummaryText` 与 selftest 保留。
- 模型身份与上下文摘要**不在面板里**，由准备页/运行页承担；传感器读不到仍显示 `—`，不写 0%。主读数继续用字符串块，`MetricBar` 继续接收 `double?[]`，缺值保留断线语义。
- 自动化契约：主窗导航监控页入口 `Nav.Monitor`、监控页「独立窗口」入口 `Monitor.OpenStandalone`、独立壳窗口 `Monitor.Window`（UIA AutomationId）。

**构造签名**：`MonitorViewModel(LauncherService launch, UiState ui, string appRoot, INotificationService notify)`（无运行会话时面板只显示硬件指标，身份看准备页/运行页）
—— 窗口不绑定某个旧引擎选择，而是订阅 `LauncherService.RunChanged`，持续读取最新 `ActiveRun`：
新 `RunId` 到达时按 `MetricsSchema` 切换 `EngineMetrics` 目标（None 不建线程）、标题与状态；速度卡读数 / 均值 / 峰值 / 火花线跨运行常驻（仅上下文缓存清零，口径见 [`../modules/monitor.md`](../modules/monitor.md) §4）；**全进程只有一个 VM 与一个 `SystemSampler`**（主窗持有，页面与独立壳共用），不因换运行关闭重建；实时读数始终读
`EngineOutputHub.Snapshot()`，不再接收主窗日志数组。`ui` 是**全进程唯一一份共享 `UiState`**，`appRoot` 用来读写窗口几何与置顶。

**壳页头三动作**（`WindowActions`，仅独立壳可见）：窗口置顶（`ToggleButton`，写 `IsTopMost`，随几何存 `MonitorTopMost`）、清峰值（`ClearPeaksCommand`：清空 `_peak` 后立即 `Refresh()`，以当前帧读数立刻重建峰值并继续累积——不是等下一次采样；均值累计与 60 点曲线历史不清；Toast「性能监控 / 本轮峰值已清零」）、复位（`ResetBoundsCommand` → `ResetBoundsRequested`，壳设回 940×660 并在当前屏幕居中）。**界面刷新由可见性驱动**：主窗「监控」页与独立壳各自 `AttachView`/`DetachView` 计数，第一个附着者才 `Refresh()` 并开始面板刷新；最后一个离开后不再刷新瓦片和请求表。会话仍运行时保留隐藏态能耗计量，具体节奏见 [`../modules/monitor.md`](../modules/monitor.md) §5。
位置/大小/置顶只属于独立壳：`WindowGeometry` 在壳的 `Closing` 存盘、ctor 里还原；`LlmLauncher.App/Services/WindowGeometry.cs:Restore` 只有旧矩形与某块屏幕 `WorkingArea` 在 X/Y 两轴都至少保留 64 px 相交（`MinVisible`）才沿用，否则忽略旧几何并回退居中（换了分辨率、拔了副屏不会跑到看不见的地方）。详见 [`../modules/monitor.md`](../modules/monitor.md) §4.3。

**独立壳不设 `Owner`**：`MainViewModel.cs:OpenMonitorWindow` 用无 owner 的 `Show()` 打开，不能调用 `Show(owner)`；Windows 的从属窗口会随主窗一起最小化或隐藏，正是「主窗缩托盘后监控也不见」的原因。没有有效旧几何时，按主窗所在屏幕居中；主程序退出仍由 `MainViewModel.cs:BeginDispose` 显式关闭独立壳，不依赖 owner 自动销毁；采样线程退出由异步关闭路径等待，等待受主程序退出预算限制。托盘「打开性能监控」复用同一条命令，**不先恢复主窗，也不切主窗页面**。

**瓷砖下标只用于取值、与位置无关**：`T_STATE=0 … T_SSD=19` 的 20 个 `MetricTile` 下标与数据来源见 [`../modules/monitor.md`](../modules/monitor.md) §4，采样与线程模型见同文档 §4.1。布局只切桌面 / 窄窗两档（见上），没有 `TextRenderer.MeasureText` / `Invalidate` 那一套 WinForms 宽度补偿。

## 4. `EnvDialog` —— 环境变量编辑器

**模态对话框**：`LlmLauncher.App/Dialogs/EnvDialog.axaml` 用 **`arc:Dialog`**（不是独立 `Window`，
常驻主窗视觉树、未打开时不占空间），`Width=620` `Height=500`，`Dialog.Actions` 两个
`arc:Button`：`取消`（`Variant=Ghost`、`arc:Dialog.Result="cancel"`）与
`保存`（`Variant=Primary`、`arc:Dialog.Result="save"`）。编辑框是 Arc `Textarea`，保留多行、等宽、自动滚动与字段说明。

UR-06 已实施：

- 顶部说明、`Textarea`、内联 `Alert` 同一层级；解析失败不关闭对话框，并把输入框标为 invalid。
- 取消 / Esc / 遮罩仍返回 `null`；保存返回完整字典；保存结果写回唯一 `config.json`。
- 启动确认框用可滚动 Arc `Textarea` 显示完整命令，并保留显存预检 `Alert`；端口占用仍以 Warning `Alert` 呈现。
- 确认框取消动作是 Secondary，普通确认是 Primary，危险确认是 Danger。

| 项 | 规格 |
|---|---|
| 输入格式 | 每行 `变量名=值`；**空行与 `#` 开头行忽略**；容忍行首 `set ` 前缀（可直接粘贴终端命令） |
| 解析 | `LlmLauncher.App/Dialogs/EnvDialog.axaml.cs:Parse`：后行覆盖同名；**出现没有 `=` 或变量名为空的行 → 整体返回 `null`**（宁可拒绝也不猜，逐字移植旧版规则） |
| 打开 | `EnvDialog.Edit(owner, modelDisplay, current)`：保存 → 字典，取消 → `null`；`Closing` 时若解析为 null 则拒绝关闭并提示 |
| 写回 | 主窗 `LlmLauncher.App/ViewModels/MainViewModel.cs:OpenEnvironmentAsync` 拿到字典后调 `LlmLauncher.Core/Config/ConfigService.cs:SaveModelEnv`，写回唯一 `config.json` 的「模型」节点（原子替换）；v0.2 起不再读取旧运行覆盖文件 |

## 5. `EngineDialog` —— 添加 / 编辑引擎

- 常驻 `arc:Dialog`（`Size=Large`，打开时 `Surface.MaxWidth=900`、`MaxHeight=Math.Max(360, Math.Min(760, 视口高-48))`；窄窗由 ModalHost 自动收窄，860 窗口下实测 828 宽），由 `DialogService.EditEngineAsync` 打开；`AddEngineCommand` 走添加（标题「添加引擎」），`EditCurrentEngineCommand` 走编辑（标题「编辑引擎」并回填当前引擎配置）。`Dlg.Description` 显示用户向提示（添加/修改引擎信息，保存后重新扫描），不暴露内部配置键。
- **三 Tab**（`arc:Tabs`）：`基本配置` / `启动与协议` / `默认参数`。每个 Tab 内容各自包一层 `ScrollViewer`（打开时按 `MaxHeight - 420` 动态设上限）；`取消`（Ghost）/`保存并重新扫描`（Primary，带 Check 图标）固定在 `arc:Dialog.Actions`，不随内容滚动。
- **基本配置**：`PresetBox`（四类家族模板 +「自定义（不使用模板）」，占位符「选择引擎家族模板（可选，不联网下载）」）；exe 路径 +「浏览…」+「运行探针」；探针状态 `StatusAlert`（运行中「探针」/ 成功「探针给出初值」/ 失败「探针失败 · 未生成条目」）+ `EvidenceText`（`探针（{ProbeCommand}）依据：…`）+ `RawBox`（Textarea 120px）；两列字段：显示名 / 模型格式 / 模型参数 / 引擎版本 / 日志族 / metrics格式；底部默认参数摘要（项数、前 3 组 `--flag value` 摘要、「编辑默认参数」切到默认参数 Tab）。
- **启动与协议**：网页路径 / 流式用量三态 `CheckBox`（未定 = 不声明）/ 额外模型参数 / 路径参数（逗号分隔，可空）；`EndpointAlert`（Warning「缺少服务端点」）与 `ConfirmNoEndpoint`；`ConflictAlert`（Warning「模型格式冲突」）与 `ConfirmConflict`。
- **默认参数**：两列可编辑 token 列表（`ItemsControl` + `UniformGrid Columns=2`，每项 `TextBox` 双向绑定 `EngineTokenLine.Text`；任一行改动即时刷新项数/摘要与端点校验）；「恢复默认」（有选中的模板则用模板默认值，否则回落上次载入的原值）与「＋ 添加行」（追加一行空 token）。
- `PresetBox` 说明：**llama.cpp CUDA / llama.cpp CPU**（gguf、`-m`、日志族 llama、metrics prometheus）、**NInfer**（ninfer、位置参数、日志族 ninfer）、**Strata**（strata、`--config`、日志族/metrics strata）、**Basalt**（basalt、位置参数、日志族/metrics basalt）。模板只预填本机引擎约定与默认参数（含 `--host`/`--port`），不下载、不联网、不引用外部链接。
- 探针（`EngineProbe.ProbeAsync`）可对本地 exe / 转发壳执行 `--help` 或空跑，给出建议字段、原始输出与依据；已人工改过的字段锁定，不被后续探针覆盖。
- 保存前校验：exe 路径存在、显示名非空、模型格式为无空格扩展名；默认参数缺少有效 `--host` / `--port` 时必须勾选「仅命令行使用」确认；模型格式与已有其他引擎相同必须勾选确认共用同一模型目录。校验失败保持对话框打开并显示 `StatusAlert`（Danger「无法保存」），自动切到含首错的 Tab、标 `IsInvalid` 并把焦点滚到首错控件；字段编辑会清掉自身红框。
- 长说明文字统一收进标题后的 `?` 小图标（`ToolTip.Tip` 原文 + 可读 `AutomationProperties.Name`），不再铺正文段落。
- 编辑模式回填全部字段并保留原配置键；模型参数模式按 `--config` → config、空串 → positional、否则 flag 推导；保存结果由主窗写回唯一 `config.json` 的「引擎」节点。

## 6. `DirectoryDialog` —— 目录设置

- 常驻 `arc:Dialog`，由准备页「目录…」或设置菜单「目录设置…」打开；三行路径：**引擎目录 / 模型目录 / 模板目录**，每行各带浏览与打开按钮。
- 保存前只校验改动过的项：引擎目录、模型目录改动后不能为空且目录必须存在；模板目录可留空，非空时须存在。失败内联 `ValidationAlert` 提示，不另弹窗。
- 目录直接写入唯一 `config.json`（无覆盖提示、无「恢复配置值」按钮）；保存失败内联 `ValidationAlert` 并保持对话框打开；取消 / Esc / 遮罩返回 `null`，不保存。

## 7. `LoggingSettingsDialog` —— 日志设置

- 常驻 `arc:Dialog`（`Size=Large`；打开时按视口动态约束 `Surface.MaxWidth=780`、`Surface.MaxHeight=Math.Max(360, Math.Min(820, 视口高-48))`、正文 `BodyScroll.MaxHeight=Math.Max(120, surfaceMaxH-228)`，860×700 实测 footer 可见、正文滚动），由设置菜单「日志设置…」经 `DialogService.EditLoggingSettingsAsync(current, stateRoot)` 打开；返回 `LoggingConfig?`，取消 / Esc / 遮罩返回 null。
- 顶部共用「日志文件夹」：`arc:Input` 占位符「留空 = %LOCALAPPDATA%\LlmLauncher\logs」（默认路径只在此处出现一次），? tooltip 只写「可填相对路径或绝对路径。」，页头不再复述分区与单位；右侧「浏览…」「打开」；「打开」留空时按 `stateRoot\logs` 解析，目录不存在时 `ValidationAlert`（Title「无法打开日志目录」）内联写明路径并聚焦输入框（#47）。
- 三类日志（引擎 / 软件 / 崩溃）各自：标题 + `?` 小图标（`ToolTip.Tip` 原说明，`AutomationProperties.Name` 可读）+ `arc:Switch` + 保留参数行（单位列独立：天 / 份 / MiB）。开关关闭时，该组输入 `IsEnabled=false`（Foundation 禁用色，opacity 1）、保存跳过该组解析与校验并保留 `_current` 原值；重新开启恢复可编辑。
- 默认值：引擎 14 / 64 / 32 MiB / 512 MiB，软件 30 / 128 / 8 MiB / 128 MiB，崩溃 5 份（`LoggingConfig` 是唯一事实源）。
- Footer 在 `arc:Dialog.Actions`（固定，不随正文滚动）：左 `?` 提示「这些开关只影响写入磁盘的日志，运行页的实时日志不受影响。」，右「取消 / 恢复默认 / 保存」（Standard 40，保存最右 Primary）。
- 校验失败：`ValidationAlert` Tone=Danger、Title「无法保存」，聚焦第一错字段；保存成功返回克隆，走 `SaveLoggingSettings` → `ApplyLoggingSettings`。

## 8. 排查清单

| 现象 | 查什么 |
|---|---|
| 结果表盖住选项区 / 标题看不见 | `Grid` 行高与 `Border` 分区是否正确；Avalonia 没有 `Dock=Fill` 或浮动 Label 抢 z 序 |
| 按钮行被切掉一半 | 顶栏 `RowDefinition.Height` 是否够放下按钮（`Auto` 通常自适应） |
| 进度条/瓷砖宽度是 0 | 检查 `MetricBar` 的 `StyledProperty` 是否用 `AvaloniaProperty.Register`（普通 CLR 属性 XAML 绑定不认，AVLN3000） |
| 监控页进度条整条看不见 | `Fraction` 是否误传 `null`（无上限项应隐藏，不是画空槽读成「0%」）；`Series` 里 `null` 是否被当断点而非 0 |
| 曲线不显示 | `ChartPoints` 是否至少 2 个点；`ChartSeries.ValueBinding` 是否指向正确属性 |
| 缩放窗口后留下残影 | Avalonia 由布局系统处理；若仍出现，先查自绘逻辑是否漏了重画，不要套 WinForms 的 `Invalidate(true)` |
| 环境变量保存后变少 | 是否有一行缺 `=`（`Parse` 会整体返回 `null`，等于没保存） |
| 测速页报错后控件已释放 | 后台回调是否走了 `Dispatcher.UIThread.Post` 并吞 `ObjectDisposedException` / `InvalidOperationException`；VM 是否已被主窗 `Dispose` |
| 测速结果里引擎/模型列记错 | `BenchViewModel.RunId` 与 `ActiveRun.RunId` 是否一致；`BenchViewModel.cs:OnRunChanged` 是否触发 |

> AI生成
