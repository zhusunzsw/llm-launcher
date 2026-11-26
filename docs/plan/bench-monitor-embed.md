> 读者：要决定或实施「测速与性能监控并入主窗体」的人。
> 覆盖源码：（无对应源码；方案文档）
> 校对：857af13（EM-01..05 实施完成）

# 测速 / 性能监控并入主窗体（方案）

## 1. 目标与非目标

目标：

- 测速与性能监控改成主窗内的一级视图，不再各自弹独立窗。
- 性能监控保留一个「独立窗口」按钮：主窗内是常驻页，另有一个入口把同一份数据放进可置顶的小窗。
- 引擎/模型选择、启动/停止、日志主流程不变；准备/运行双视图的既有文案与操作顺序不变。

非目标（本轮不做）：

- 不自由拖拽停靠（Dock / tear-off），不做多面板分割。
- 不改测速口径、CSV 列、题集与运行指纹。
- 不合并测速与监控的采样来源（监控仍走 SystemSampler，/metrics 各自读）。
- 不动准备页。

## 2. 现状事实（调研结论）

| 组件 | 位置 | 尺寸 / 几何 | 生命周期 | 共享状态 |
|---|---|---|---|---|
| 主窗 | MainWindow.axaml | ArcWindow 1360×860，Min 860×700；内容 MainView 行 64/52/*/30 | 单实例，App 持有 | MainViewMode（prepare / run） |
| 运行页 | MainView.axaml 运行视图 | 左日志 + 右 264 会话栏；顶部运行指标条 + 四格指标 | 绑定常驻 | 日志 Hub 游标、CanOpenBench |
| 测速窗 | BenchView.axaml(.cs) | 1120×860，Min 960×700，CenterOwner，**不存几何** | MainViewModel 缓存 _benchView/_benchVm；Closed 时 Dispose VM | UiState 不参与 |
| 监控窗 | MonitorView.axaml(.cs) | 940×660，Min 760×560，可置顶 | 同上缓存 _monitorView/_monitorVm；Closed 时 Dispose VM | UiState.MonitorWindow / MonitorTopMost |

要点（调研中确认、会影响怎么做的事实）：

- **VM 生命周期现在是「以窗为单位」**：MainViewModel.cs:OpenBench 与 OpenMonitor 各自 new VM、new View，窗口 Closed 就 Dispose；MainViewModel 的关闭路径只发 CloseForRecreate。
- **测速 VM 绑单会话**：BenchViewModel 的 RunId 与 LaunchPlan 由构造注入，RunChanged 换会话即 Invalidate；关闭路径里有 ConfirmCloseAsync（运行中先问是否停止）。
- **监控 VM 构造即开采样**：MonitorViewModel 构造建 SystemSampler + 1 秒 DispatcherTimer 并首帧 Refresh，Dispose 才停表——并入主窗后必须改为可见性驱动，否则常驻 1 秒采样。
- **LHM 的 Computer 是进程级共享**（AGENTS 坑 6）：全进程只能有一个 SystemSampler，监控 VM 必须单实例，小窗与内嵌页共用一个。
- **硬件区列数跟窗宽走**：MonitorView.axaml.cs:OnSizeChanged 按可用宽算 TilePanel 列数（4 / 1-2 列）与行高，这段逻辑要随内容一起搬进面板。
- **Arc 可用容器**：Tabs/TabItem、FluidTabControl、Drawer、ResizablePanels、BottomSheet、SegmentedControl、EmptyState、Alert；没有 FreeDock。

## 3. 方案对比

| 方案 | 形态 | 改动面 | 空间 | 风险 | 结论 |
|---|---|---|---|---|---|
| A 模式条扩档 | 准备 / 运行 / 测速 / 监控 四档切换，页内嵌完整面板 | 中：拆两个 View 成面板 + 主窗加两页 | 内容区 1360×714（最小 860×700）足够，测速页整页滚动 | 生命周期与关闭确认要重做 | **推荐** |
| B 运行页内 Tabs | 运行页里日志/测速/监控分页 | 小 | 日志与测速抢同一块宽高 | 日志是主对象，切页会打断看日志；表格宽度被 264 侧栏挤掉 | 否 |
| C Drawer 抽屉 | 右侧拉出监控/测速 | 中 | 抽屉宽 ≤ 480，测速表格 8 列放不下 | 遮罩、焦点、快捷键都要处理 | 否 |
| D 真 Dock | ResizablePanels 自由拖拽 + 布局持久化 | 大 | 好 | 布局状态、最小尺寸、多屏 | 本轮不做 |

选 A 的理由：测速与监控都是「要盯一段时间」的页面，不是临时浮层；A 的空间最大、交互最少（一次点击切换），且与现有准备/运行双视图同一套语言（SegmentedControl + 页内 IsVisible）。

## 4. 采定形态

### 4.1 模式条

- 四档：准备 | 运行 | 测速 | 监控（测速在监控前，按使用频率）。
- 测速档 IsEnabled = CanOpenBench（无引擎端点时灰掉，Tooltip 给原因）；监控档恒可用（无引擎也能看硬件）。
- 命令头「测速」与会话工具的「测速基准」= 切到测速页（不再开窗）；命令头「性能监控」= 切到监控页（见 §10 D3）。
- 测速未就绪时页内显示 EmptyState（「还没启动带网络端点的引擎」+「回准备页」按钮），不是一片灰。

### 4.2 测速页

- 沿用现 BenchView 的内容与顺序：档位条 → 选项带（含高级选项折叠）→ 结果面板（固定 300，表内自滚）→ 通栏曲线 → 日志折叠。
- 页内的「开始测速 / 停止」保留一套即可：主窗命令头已有「启动服务 / 停止服务」，是不同语义，不算重复；但不要在页内再放一份「历史 CSV / 趋势」之外的主操作。
- 整页仍包在 ScrollViewer 里（主窗内容高只有 714，高级选项展开后必然要滚）。

### 4.3 监控页

- 现 MonitorView 内容原样成页：会话状态头 + 16 格（硬件区 TilePanel 4 列，窄窗退化 2/1 列）+ 峰值与清除。
- 与运行页顶部运行指标条（decode / prefill / draft）重叠的部分不删任何一格：指标条是一眼摘要，监控页是明细。
- 页头右上「独立窗口」按钮：开小窗（保留置顶、几何、UiState 行为）。

## 5. 生命周期与所有权（关键）

- **MonitorViewModel 单实例上移到 MainViewModel**（懒建）；内嵌页与小窗共用同一个 DataContext。小窗关闭只解绑视图，不 Dispose VM。
- **采样改可见性驱动**：VM 增加视图计数（AttachView / DetachView，或 SetVisible(bool)），主窗监控页可见或小窗打开时启动 1 秒刷新；两者都不可见时停表（并停止 Refresh）；Dispose 只在 MainViewModel 关闭时调用。打开页面首帧立即 Refresh，避免空白。
- **BenchViewModel 同样上移**：按 RunId 缓存，进入测速页时按当前 CurrentRunId 懒建；RunId 变化先 Dispose 旧实例（CloseForRecreate 的确认语义保留给「测速运行中引擎被停」）。
- **关闭确认迁移**：现在在 BenchView.Closing；改为两条路径——主窗 Closing 事件、停止服务（StopAsync 之前）——若测速在跑，弹同一个 ConfirmCloseAsync；确认后 MarkClosing + Dispose。
- **MainViewModel.DisposeAsync 直接 Dispose 两个 VM**，不再依赖窗口 Closed 事件（否则内嵌页永不关窗，定时器泄漏）。

| 场景 | 期望行为 |
|---|---|
| 无引擎会话 | 监控页可用；测速档灰掉，页内 EmptyState |
| 启动引擎（新 RunId） | 测速档解禁；旧测速 VM 若存在先 Dispose |
| 切 RunId（重开引擎） | 测速 VM 重建；监控 VM 原地跟随（现有 RunChanged 逻辑） |
| 停止服务 | 测速在跑 → 先确认；确认后 Dispose VM、停监控采样仅当无其他视图 |
| 关主窗 | 测速在跑 → 先确认；随后 Dispose 两个 VM 与采样 |
| 开监控小窗 | 采样 +1；小窗与页同数据 |
| 关监控小窗 | 采样 -1；主窗页仍可见则继续采 |
| 切到别的页 | 测速继续跑（不取消）；监控页不可见且无小窗 → 停采样 |

## 6. 改造点清单（文件级）

1. `LlmLauncher.App/Views/BenchView.axaml(.cs)` → 拆出 `Views/Panels/BenchPanel.axaml(.cs)`（UserControl）：搬 Styles 与内容；代码后置只留 Table 选中同步；窗口专属逻辑（Closing / Closed / CloseRequested）删掉，BenchView 整个删除。
2. `LlmLauncher.App/Views/MonitorView.axaml(.cs)` → 拆出 `Views/Panels/MonitorPanel.axaml(.cs)`：搬内容 + OnSizeChanged 的 TilePanel 计算；MonitorView 保留为 ArcWindow 壳（内含 MonitorPanel）供独立窗口用，几何/置顶逻辑留在壳里。
3. `LlmLauncher.App/Views/MainView.axaml`：模式条加两档；内容区加测速页与监控页（各包一个 Panel，IsVisible 绑定 IsBenchView / IsMonitorView）；命令头与会话侧栏的三处入口改绑新命令。
4. `LlmLauncher.App/ViewModels/MainViewModel.cs`：MainViewMode 增 bench / monitor 取值与 IsBenchView / IsMonitorView；新增 ShowBenchPage / ShowMonitorPage / OpenMonitorWindow 命令；VM 所有权与 Dispose 路径按 §5 改造。
5. `LlmLauncher.App/ViewModels/MonitorViewModel.cs`：采样生命周期 API（AttachView / DetachView 或 Start / Stop），去掉「构造即 Timer.Start」。
6. `LlmLauncher.App/Views/MonitorView.axaml.cs`：壳只做几何 / 置顶 / 复位，不再影响 VM 存活。
7. UiState（类名以仓库实际为准，实现前先 grep 类 UiState）：可选新增「上次主视图页」；MonitorWindow / MonitorTopMost 语义不变。
8. 文档：`docs/ui/main-form.md`（模式条四档 + 两页契约）、`docs/ui/aux-forms.md`（测速窗删除、监控窗只剩独立壳）、`docs/plan/ui-redesign.md`（冻结基线要加一条修订记录）、`docs/CHANGELOG.md`。

## 7. 风险与对策

1. **两个 SystemSampler**：监控 VM 必须单实例，小窗与内嵌页共用。验收时全仓库检查只有一处 new SystemSampler。
2. **采样常开成本**：去掉构造即启动后，页面不可见就要停表；否则并入主窗等于全程 1 秒采样。
3. **主窗最小 700 高**：测速页内容约 900 DIP，保留整页滚动；结果表仍固定 300，不要在页内再嵌星号行（会重演「高级选项挤掉表格」）。
4. **Arc Table 在 Collapsed 时不布局**：切回测速页由 Grid 重排自动恢复；若列宽首次塌陷，切一次页即可，不需要额外代码。
5. **关闭确认遗漏**：主窗 Closing 与 StopAsync 两条路径都要走 ConfirmCloseAsync，否则测速被静默丢弃。
6. **设计基线冲突**：`docs/plan/ui-redesign.md` 冻结的是「准备/运行双视图 + 附属窗」。本方案是显式修订，必须在该文档留修订记录，否则后续评审按偏离处理。
7. **既有审计基线**：BenchView 删除后，其 AutomationProperties.Name 与三处入口名称要同步到面板/主窗，避免自动化验证找不到控件。
8. **UiState 旧字段**：删测速窗后「测速窗几何」无意义（原本就没存）；监控窗几何与置顶保留；旧配置的废弃键忽略即可（稀疏读取）。
9. **指标条与监控页重叠**：保留指标条并明确它只是摘要，不删监控页任何一格。
10. **验证手段受限**：本机 computer use 关闭，UI 只能人工看；Core 不受影响，--selftest 照旧覆盖统计与 CSV。

## 8. 验收标准（可测）

1. 无引擎会话时主窗可见「监控」页且 16 格有硬件读数；「测速」档灰掉并说明原因。
2. 启动带端点引擎后「测速」可点；点命令头「测速」直接切到测速页，无新窗口弹出。
3. 测速在跑时切到准备/运行页，测速继续跑；切回结果、头条数字、曲线都在。
4. 测速在跑时关主窗或停止服务 → 弹确认；取消则两者都不发生。
5. 监控页可见时数值每秒变；切走 5 分钟再回来仍秒级刷新，期间无每秒采样抖动。
6. 点「独立窗口」开小窗，数值与主窗页一致且同步；关小窗后主窗页继续刷新；关主窗无残留定时器/进程。
7. 全仓库只有一处 new SystemSampler。
8. `dotnet build LlmLauncher.slnx` 0 错误 0 警告；`--selftest` 全通过。

## 9. 实施顺序与估算

> **实施状态（2026-11-26）**：EM-01..04 已实施并提交 `857af13`；EM-05 文档同日提交。
> 实际落地：`Views/BenchPanel.axaml(.cs)`、`Views/MonitorPanel.axaml(.cs)`、`Views/MonitorWindow.axaml(.cs)`（面板直接放在 `Views/` 下，未再套 `Panels/` 子目录）；
> `MonitorViewModel` 用 `AttachView`/`DetachView` 引用计数驱动 1 秒表；`BenchViewModel` 删掉 `CloseForRecreate`/`CloseRequested`，改由主窗直接 `Dispose`；
> 关闭确认走主窗 `Closing` 与 `StopAsync` 两条路径。D1 未做（不记上次页），D2 未做（档位旁无圆点），D4 按用户裁决不做。
> 后续修订（`e71a00e`）：四档切换落成**左侧竖向导航栏**（88 DIP，竖排图标 + 文字，可收起到 52 DIP 图标态），不再用顶部水平 `SegmentedControl`；下文「模式条」一律按此读。
>
> 后续修订（`7e4ba7d`）：命令头 / 紧凑会话条 / 会话侧栏的监控与测速按钮与模式条重复，已全部删除，D3 只剩「模式条切页」一条入口；四档不再按会话禁用，测速页无会话显示空态。

| 工作包 | 内容 | 估算 |
|---|---|---|
| EM-01 面板化（已实施） | BenchView→BenchPanel、MonitorView→MonitorPanel+壳；行为不变，build 0/0 | ~2h |
| EM-02 生命周期（已实施） | VM 所有权上移 + 可见性驱动采样；仍是独立窗形态，便于单独验证 | ~2h |
| EM-03 四档模式条（已实施） | 主窗加两页 + 三处入口改命令 + 删测速窗（功能切换点，可整体回归） | ~2h |
| EM-04 关闭确认（已实施） | 主窗 Closing / StopAsync 走 ConfirmCloseAsync + Dispose 路径 | ~1h |
| EM-05 文档（已实施） | main-form / aux-forms / ui-redesign 修订 / CHANGELOG / 校对行 | ~1h |

合计约 1 个工作日，无新增依赖；每个工作包一次独立 commit（AGENTS 硬规 1）。

## 10. 待定（需要拍板）

- **D1** 模式条是否记住上次页（UiState 新键）？建议记，默认运行页。
- **D2** 测速后台运行时的提示形态：档位标签旁小圆点 / 页脚文字 / 不做。
- **D3** 命令头「性能监控」按钮：切页（推荐）还是直接开小窗、由页内按钮开窗。
- **D4** 测速页是否也保留「独立窗口」入口：用户已说不需；日后想多屏盯曲线再加。

