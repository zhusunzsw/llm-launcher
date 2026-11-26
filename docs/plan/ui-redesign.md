# UI 重构实施方案：Arc 操作台

> 读者：需要追溯已确认视觉、交互契约与 UR 实施状态的人。
> 覆盖源码：（无对应源码；本页是目标设计、交互契约与实施顺序，不改运行代码）
> 校对：04cb3ce（UR-07 最终回归）

## 0. 状态与结论

**视觉方向已确认**：深色 Arc 操作台，主窗使用“准备 / 运行”两个工作视图；监控、测速继续作为独立非模态窗口。HTML 中的弹层只用于单页预览，不改变正式窗口模型。

本页最初作为 **UR-00 设计基线**，实施期间每个 UR 工作包独立提交；完成后冻结为设计基线与实施历史。

当前实施状态：**UR-00..07 全部完成**。本页已冻结为设计基线与实施历史；现行控件行为以 `docs/ui/*` 和源码为准。

> **修订记录（2026-11-26，`2b7c42e`）**：导航栏改为**通高**——外层两列网格，栏跨三行（`RowSpan=3`）顶到标题栏下方，命令头 / 内容 / 状态栏都缩到右列，与 VS Code 活动栏、JetBrains 工具窗条同一形态。
>
> **修订记录（2026-11-26，`e71a00e`）**：四档切换为**左侧竖向导航栏**（88 DIP，展开时图标 + 文字；栏顶按钮可收起到 52 DIP 图标态；激活态 `AccentSubtle` / `AccentStrong`，栏底放「保存上次配置」与端点，收起时隐藏）。下文 §4.1 与 §7 的可访问性条目按此修订；其余视觉基线不变。
>
> **修订记录（2026-11-26，复核落地）**：栏底「保存上次配置 / 端点」两行删（行为文案读起来像按钮却不可点）；「最近使用」下拉删，只留模型卡下方 chips 并改名「最近」；「确认启动」模态删（命令行常驻摘要区折叠块）；运行页侧栏降为只读档案；显存充足不再挂横幅，改为摘要区常驻预算行。清单与判据见 [`ui-review-2026-11-26.md`](ui-review-2026-11-26.md)。
>
> **修订记录（2026-11-26，设置出口合并）**：命令头「更多」与摘要区「打开配置文件」并进**左侧导航栏底部的「设置」菜单**（打开配置文件 / 打开日志目录 / 导出日志 / 清空界面日志 / 配置诊断，向上弹出），命令头只留启动 / 停止 / 网页对话。下文 §6 表格「命令头」一行的入口清单按此修订。
> **修订记录（2026-11-26，EM-01..04）**：测速与性能监控已从独立非模态窗改为**主窗内的两个模式页**（模式条扩为准备/运行/测速/监控），性能监控另保留一个可选的独立壳 `MonitorWindow`。本页 §0 第 9 行、§5「独立窗口规格」与 §6 表格中的独立窗尺寸/列数保留为 UR 期规格，现行契约见 [`../ui/aux-forms.md`](../ui/aux-forms.md) 与 [`../ui/main-form.md`](../ui/main-form.md)。

固定视觉基准：

![准备页](../assets/ui-redesign-main.png)

![运行页](../assets/ui-redesign-run.png)

![性能监控](../assets/ui-redesign-monitor.png)

![测速](../assets/ui-redesign-bench.png)

HTML 交互原型属于临时验收材料，验收完成后已清理；正式验收以上面四张仓库内截图和 Avalonia 实际渲染为准。

## 1. 目标、边界与必须保住的行为

### 1.1 用户目标

1. 打开程序后，第一眼能判断当前引擎、模型、显存风险和主操作。
2. 选择模型后，不需要在长命令和大段参数里寻找启动摘要。
3. 启动后自动进入运行页，持续看到状态、日志和六项指标。
4. 运行中能快速打开监控、测速或网页对话，不把工具入口散落成文字墙。
5. 停止后仍可回看本次日志；下一次启动重新开始会话。

### 1.2 不变的服务语义

- `LlmLauncher.Core/` 的发现、参数、启动、日志、测速和传感器语义不变。
- 预览命令、确认框和真正执行的命令仍来自同一 `LaunchPlan`。
- `RunId` 隔离、日志 2000 行上限、指标 6 秒陈旧为 `—`、传感器缺失为 `null` 均不变。
- `config.json` 只读；环境变量仍写 `runtime-overrides.json`。
- 单实例、单引擎进程、关窗缩托盘和停止进程树不变。
- 不恢复 `Tests/`，不新增 NuGet，不引入 Blocks / Dock / AdvancedCharts。

### 1.3 本轮不做

- 不做浅色主题切换；视觉只交付当前深色主题。
- 不把监控、测速合并进主窗，也不改成模态窗口。
- 不新增模型下载、热切换、多实例、参数编辑或图表类型。
- 不把 HTML 中的模拟数据当作产品功能；所有数值仍来自现有 VM / Core。

## 2. 主窗信息架构

`MainWindow` 采用五段纵向结构：

| 区域 | 目标高度 | 内容 | 规则 |
|---|---:|---|---|
| Arc 标题栏 | 40 DIP | 品牌、当前引擎 + 模型、系统最小化/最大化/关闭 | 用 `ArcWindow` + `TitleBar`，不伪造系统按钮 |
| 命令头 | 64 至 68 DIP | 运行状态、当前运行快照、监控/测速/启动或停止/更多 | 主操作全域唯一；运行中显示危险色停止 |
| 左侧导航栏 | 88 DIP（收起 52） | 四个 `arc:Button`（竖排图标 + 文字，收起后只剩图标）：准备 / 运行 / 测速 / 监控；栏顶收起按钮，栏底端点与保存状态 | 四档随时可进；收起状态不持久（2026-11-26 由顶部 `SegmentedControl` 改此形态） |
| 内容区 | `*` | 准备页或运行页 | 只有内容区随模式切换 |
| 状态栏 | 28 至 32 DIP | 健康状态、当前模型摘要、日志路径 | 不长篇堆诊断；完整诊断走弹窗 |

默认窗口从当前 `1120×760` 调整为 **`1360×860`**，`MinWidth=860`、`MinHeight=700`。默认尺寸用于呈现三列模型卡和右侧摘要；最小尺寸使用单列堆叠。

### 2.1 准备页

准备页是两列工作区，不是卡片墙：

| 列 | 内容 | 宽度 |
|---|---|---|
| 选择区 | 引擎、参数档、最近使用、模型单选卡、最近组合 | `*`，最低 460 DIP |
| 摘要区 | 当前模型、端点、参数来源、环境变量、显存预算、警告、命令、文件操作 | 330 至 360 DIP |

选择区顺序固定：

1. 标题“选择本次要运行的模型”与“重新扫描”。
2. 引擎 `Select`、参数档 `Select`、最近使用菜单。
3. 模型 `RadioCards` 网格；每张卡展示名称、推荐、子目录、格式、量化、大小、档位数、上下文。
4. 最近五组组合的紧凑条目。

摘要区顺序固定：

1. 模型标题与上下文。
2. 服务端点、参数来源、环境变量数、显存预算。
3. `Alert`：显存不足用 Warning，充足用 Success；“运行口径定格”小字保留。
4. “查看启动命令”可折叠区；完整命令只在展开后显示。
5. 环境变量与参数文件两个次级动作。

启动按钮只放命令头，不在摘要区重复主按钮。

### 2.2 运行页

运行页由三层组成：

| 层 | 内容 | 数据来源 |
|---|---|---|
| 会话标题条 | 模型、状态、端点、参数档、显存、运行时长 | `ActiveRun.Plan` + 现有 VM 快照 |
| 指标带 | 解码、Prefill、Draft、KV、负载、运行时长 | `EngineOutputHub.Snapshot().Live` |
| 工作区 | 日志主面板 + 右侧会话工具 | 现有日志游标、过滤、命令和子窗入口 |

- 日志标题行保留过滤、查找、跟随、清空、下一条错误；不增加新快捷键。
- 日志空态写“为什么空 + 怎么办”，不显示装饰性插画。
- 右侧会话面板放监控、测速、网页对话、参数档、上下文和退出策略。
- 小于 980 DIP 时，右侧工具折叠为日志上方的一条紧凑工具栏，日志仍占主空间。
- 运行页首次进入后保留到本轮结束；停止后显示“已停止”和本次日志，不自动跳回准备页。

### 2.3 启动与状态转换

状态仍然来自 `LauncherService`，UI 只负责投影：

`Idle → 用户确认 → Starting → Running → Stopping → Idle/Failed`

| 当前状态 | 命令头主按钮 | 准备页选择 | 模式条 |
|---|---|---|---|
| Idle | 启动服务，Primary | 可选 | 准备可用；运行在首次启动前禁用 |
| 启动中 | 停止服务，Danger | 禁用 | 自动切到运行 |
| 运行中 | 停止服务，Danger | 禁用 | 两页可切换，但选择只读 |
| 停止中 | 停止中，Disabled | 禁用 | 保持运行页 |
| 停止失败 | 重试停止，Danger | 禁用 | 保持运行页并显示错误 |
| 已停止 / 失败 | 启动服务，Primary | 可选 | 保持运行页，允许回准备 |

**已接受的交互变化**：运行中准备页的引擎、模型、参数档只读；要改下一轮先停止。这样当前运行快照和“下次启动”选择不会同时出现在同一屏，符合已确认预览。

HTML 为演示自动启动；正式程序仍必须先弹启动确认。确认框改为“摘要 + 风险 + 可展开命令”，端口占用和显存预检仍保留。

## 3. 视觉系统

### 3.1 设计 token

所有新视图使用 Arc 语义 token，禁止继续写十六进制颜色。主映射：

| 用途 | Arc token |
|---|---|
| 窗口底 / 最深井 | `Background` |
| 普通面板 | `Surface` |
| 抬升面板 / 输入 | `SurfaceRaised` |
| 次级面板 / 工具条 | `SurfaceMuted` |
| 分隔线 / 普通边框 / 强边框 | `BorderSubtle` / `Border` / `BorderStrong` |
| 主文字 / 次文字 / 弱文字 | `Foreground` / `TextSecondary` / `TextMuted` |
| 主操作与运行成功 | `Accent` / `Success` |
| 警告与危险 | `Warning` / `Danger` |
| 选中底色与状态浅底 | `AccentSubtle` / `SuccessSubtle` / `WarningSubtle` / `DangerSubtle` |
| 图表辅助系列 | `Series1` / `Series2` |

`LlmLauncher.App/Program.cs:Palette` 是颜色值的唯一代码入口；UR-01 按已确认截图校准色值，其他 XAML 只引用 token。日志等级颜色仍以 `LlmLauncher.Core/Launch/LogClassify.cs:ColorFor` 为单一来源。

### 3.2 字号与间距

| 语义 | 目标字号 |
|---|---:|
| 弱元信息、状态小字 | 11 DIP |
| 正文、按钮、标签 | 12 DIP |
| 卡片标题、强调正文 | 13 DIP |
| 区块标题 | 15 DIP |
| 页面主标题 | 21 DIP |
| 关键数值 | 18 至 24 DIP |

禁止 10 DIP 以下正文。间距只使用 4、6、8、10、12、14、16、18、22、24 DIP；面板圆角 6-8 DIP，窗口外壳由 Arc 主题决定。卡片不嵌套卡片；页面按分隔线和底色分区。

### 3.3 图标与控件形态

- 图标统一 Lucide；图标按钮必须有 `AutomationProperties.Name` 和 Tooltip。
- 一个表面只保留一个 Primary 按钮。
- 主操作、停止、危险、Ghost、Text 分别使用 `arc:Button Variant`。
- 下拉使用 Arc `Select`，模型选择使用 `RadioCards`，模式切换使用左侧导航栏（`arc:Button Classes="rail-tab"` + `SwitchModeCommand`，`ToggleRailCommand` 收起；2026-11-26 起不再用 `SegmentedControl`）。
- 禁止用文字符号、自绘 SVG 或 CSS 图形替代图标。

## 4. 控件与数据契约

| 预览元素 | Avalonia / Arc 实现 | 数据与行为 |
|---|---|---|
| 自定义标题栏 | `ArcWindow` + `TitleBar` | 系统 caption buttons；双屏/贴靠/最大化由 Arc 管 |
| 顶部状态胶囊 | `Border` + 圆点 + `TextBlock` | Idle / Starting / Running / Failed |
| 当前运行标题 | 独立快照 VM | 读取 `ActiveRun.Plan`，不读当前下拉 |
| 准备 / 运行 / 测速 / 监控 | 左侧导航栏按钮 | `SwitchModeCommand` + `Classes.active` 绑 `IsPrepareView`…；启动成功自动切运行 |
| 引擎 | `arc:Select` + `SelectItem` | 现有 `EngineChoices`；显示名称 + 格式 |
| 模型 | `arc:RadioCards` + 自定义 `ItemTemplate` | `SelectedValueBinding` 绑定稳定模型 key；保留键盘单选语义 |
| 参数档 / 最近 | `Select` / `DropdownMenu` | 现有 `Presets`、`Recents`；无效最近项仍置灰 |
| 环境 / 参数 / 导出 / 目录 | `DropdownMenu` + `MenuEntry` | 低频操作从主工具栏移入更多菜单 |
| 启动摘要 | `Grid` + `TextBlock` | 复用现有 `BottomEngine/BottomModel/BottomPreset/PortText/VramText` 所需事实 |
| 显存风险 | `arc:Alert Tone=Warning` | 预检只提示、不拦启动；无风险时隐藏或成功色 |
| 启动命令 | `AccordionItem` + 只读 `TextBox` | 保留完整可选择文本与复制按钮 |
| 六项指标 | 自定义等宽栅格 + `TextBlock` | 值仍是 `string`，不得换成只接受 `double` 的 `MetricCard` |
| 日志 | 现有 `ListBox` + 虚拟化 | 80ms 批量、2000 行、过滤重建和清空游标不变 |
| 日志查找 | `SearchField` 或现有 `TextBox` | Ctrl+F 聚焦，F3 下一条，行为不变 |
| 会话工具 | `ButtonGroup` / 纵向工具按钮 | Monitor 始终可用；Bench/Web 的可用性明确 |
| 监控瓷砖 | `TilePanel Columns=0 MinCellSize=220` | 自适应列数；不再固定 4 列 Auto 行 |
| 测速档位 | `SegmentedControl` | 快测 / 标准测 / 全面测；时间文案沿用真实口径 |
| 测速高级项 | `Accordion` | 完整保留现有语料、长度、专项、并发和数值项 |
| 测速结果 | `arc:Table` + `LineChart` | 结果表、曲线、趋势和 CSV 数据口径不变 |
| 环境变量 | `arc:Dialog` + `Textarea` + `Alert` | 解析失败保持打开并内联提示 |

### 4.1 ViewModel 增量

允许在 `LlmLauncher.App/ViewModels/MainViewModel.cs` 增加纯 UI 投影，不把逻辑移出 Core：

- `MainViewMode`：`Prepare` / `Run`。
- `HasRunSession`：首次启动请求后为真，用于解锁运行页。
- `ActiveEngineSnapshot` / `ActiveModelSnapshot`：运行中显示启动时口径。
- `IsBenchAvailable` / `IsWebAvailable`：运行 + endpoint + 能力共同决定。
- `SessionWarningCount` / `SessionErrorCount`：当前日志投影计数；新 `RunId` 重置。

`MonitorViewModel`、`BenchViewModel` 不改变数据来源。只增加显示层属性和布局状态。

### 4.2 必须保持的绑定

- 模型切换仍走现有 `OnModelChanged` 语义：先刷参数档，再重读参数。
- 启动和复制命令仍调用 `ReloadParam()`。
- 停止按钮仍调用后台 `StopAsync`，失败时不得显示“已停止”。
- 监控、测速、网页对话仍从 `ActiveRun` 读取身份和端点。
- 子窗几何仍写同一份 `UiState`，不拆成第二份实例。

## 5. 独立窗口规格（UR 期基线；EM-01..04 后测速窗与监控窗已并入主窗，见 §0 修订记录）

### 5.1 性能监控

- 继续使用 `MonitorView`，非模态、单实例、可置顶。
- 外层改 `ArcWindow` + `TitleBar`；标题只出现一次。
- 内容顺序：运行状态 + 四个主指标 → 硬件占用自适应瓷砖 → 温度/功耗/磁盘/存活时间紧凑行 → 状态脚注。
- 主指标用自定义三行块保留 `—`、颜色和上下文；不用 `MetricCard.Value`。
- 硬件区用 `TilePanel` 自动列数；小于 860 DIP 时自然降为两列。
- `MetricBar` 保留 `double?[]` null 断线语义；LHM 探针生命周期不变。
- 默认窗口约 `940×660`，最小 `760×560`；内容超出时滚动，不让下半屏留固定空白。

### 5.2 测速

- 继续使用 `BenchView`，非模态、单实例、会话失效后重建。
- 外层改 `ArcWindow`；标题显示模型和会话。
- 顶部 = 三级档位 + 历史 CSV + 开始/停止；档位提示沿用真实耗时口径。
- 基础选项常显；专项、并发、复用、换页放入高级折叠区，但不删除任何现有选项。
- 结果表默认突出场景、输入、输出、并发、轮数、TTFT、Prefill、Decode 中位、备注；Best/P95/投机/cache 通过“完整指标”行详情或列切换呈现，底层数据和 CSV 不改。
- 曲线和结果表同屏；过程日志折叠在底部，不再固定 84 DIP。
- 窄窗口单列堆叠并滚动，不允许横向裁掉主按钮。

### 5.3 环境变量

- 保持 `arc:Dialog` 模态。
- 顶部说明 + 多行 `Textarea` + 内联 `Alert`；解析失败不关闭。
- 取消/保存仍返回 `null` / 字典，写盘链路不变。

## 6. 响应式规则

| 内容区宽度 | 准备页 | 运行页 | 监控/测速 |
|---|---|---|---|
| `>=1180` | 选择区 + 360 摘要；模型 3 列 | 日志 + 264 工具面板 | 4 列监控；测速通栏（表/曲线/日志） |
| `980 至 1179` | 选择区 + 330 摘要；模型 2 列 | 日志 + 235 工具面板 | 4 列或按 `MinCellSize`；测速通栏（表/曲线/日志） |
| `860 至 979` | 摘要下移；模型 2 列 | 工具面板折叠成日志上方工具条 | 监控 2 至 3 列；测速单列 |

高度低于 760 DIP 时允许内容区滚动，但命令头、右侧导航栏和状态栏固定；日志区不得被子项挤出可视区。

## 7. 可访问性规则

- `RadioCards` 负责模型组的单 Tab、方向键和选中环；不能保留只暴露文本的自绘卡片。
- 左侧导航栏四个档位按钮必须各有 `AutomationProperties.Name`（准备/运行/测速/监控）、可键盘聚焦、Enter/Space 可激活，并用 `Classes.active` 表达当前档。
- 所有图标按钮提供可读名称和 Tooltip。
- 焦点环不得被 Border 裁切；主按钮、停止按钮、对话框动作保持标准 Tab 顺序。
- 空态和错误同时提供文字，不仅靠颜色。
- 运行中状态切换由 `AutomationProperties.LiveSetting=Polite` 的文本播报区更新；日志仍按现有方式。
- 正式验收至少覆查 125% 与 150% 缩放；不声明完整 WCAG 合规，只记录本轮已验证项。

## 8. 工作包

| 票 | 目标 | 主要触点 | 依赖 | 状态 |
|---|---|---|---|---|
| **UR-00** | 方案、截图、索引、状态 | `docs/plan/ui-redesign.md`、`docs/assets/`、`docs/README.md`、`AGENTS.md` | — | 已完成 |
| **UR-01** | Arc 窗口壳、token、共享样式、响应式骨架 | `LlmLauncher.App/MainWindow.axaml(.cs)`、`LlmLauncher.App/App.axaml`、`LlmLauncher.App/Program.cs`、`LlmLauncher.App/Styles/` | UR-00 | 已完成 |
| **UR-02** | 准备页：引擎、模型卡、参数档、摘要、风险、命令 | `LlmLauncher.App/Views/MainView.axaml(.cs)`、`LlmLauncher.App/ViewModels/MainViewModel.cs` | UR-01 | 已完成 |
| **UR-03** | 运行页：模式切换、运行态、指标、日志、会话工具 | 同 UR-02；日志相关符号保持 | UR-02 | 已完成 |
| **UR-04** | 监控窗重排与自适应瓷砖 | `LlmLauncher.App/Views/MonitorView.axaml(.cs)`、`LlmLauncher.App/ViewModels/MonitorViewModel.cs` | UR-01 | 已完成 |
| **UR-05** | 测速窗重排、高级项、结果与曲线 | `LlmLauncher.App/Views/BenchView.axaml(.cs)`、`LlmLauncher.App/ViewModels/BenchViewModel.cs` | UR-01 | 已完成 |
| **UR-06** | 环境变量、确认框和通用弹层统一 | `LlmLauncher.App/Dialogs/EnvDialog.axaml(.cs)`、`LlmLauncher.App/Services/DialogService.cs` | UR-01 | 已完成 |
| **UR-07** | 响应式、可访问性、视觉对照与文档收尾 | 全部 UI 文件、`docs/ui/*`、本页状态表 | UR-02..06 | 已完成 |

### UR-00 设计基线

完成判据：本页、四张基准图、索引和 AGENTS 入口入库；不改运行 XAML。

### UR-01 窗口壳与视觉底座

完成判据：主窗和附属窗可打开；Arc 标题栏的系统拖拽、最小化、最大化、关闭正常；托盘、单实例、关窗确认不变；XAML 中不再新增十六进制色值；构建 0 错误 0 警告。

`ArcWindow` 若与当前 Arc 1.3.0 / Avalonia 12.1.6 出现系统按钮或贴靠回归，只能单独提交修复；不得在未对齐视觉的情况下退回普通标题栏并继续后续票。

### UR-02 准备页

完成判据：引擎↔模型过滤正确；三张模型卡内容与截图一致；`RadioCards` 支持方向键；扫描中保留旧列表；显存警告与摘要显示真实值；命令复制与 `LaunchPlan.DisplayCommand` 一致。

已实施：无保存状态时自动选择首个可用引擎和模型；模型选择使用稳定模型键；摘要中的上下文仅从当前生效参数解析，不伪造卡片的上下文元信息。

### UR-03 运行页

完成判据：点击启动先出确认框；成功后自动切运行；六指标 stale 6 秒变 `—`；日志过滤、查找、清空、跟随和错误跳转保持；停止失败不伪装成功；运行中准备控件只读；停止后可回准备页。

已实施：确认通过后立即进入运行页；`NextErrorCommand` 只移动日志选区，不改变过滤或 Hub 缓冲；窄窗把会话侧栏收成日志上方工具条。

### UR-04 监控窗

完成判据：不依赖引擎也能打开；运行开关后仍看到 CPU 温度/功耗；自适应列数不产生空白尾行；传感器缺失显示 `—`；置顶、清峰值、复位位置和几何记忆通过。

### UR-05 测速窗

完成判据：三级档位真实文案；所有旧选项可达；结果选择仍驱动曲线；趋势按钮行为不变；新运行立即失效旧窗；CSV 20 列与运行指纹不变。

### UR-06 对话框与提示

完成判据：环境变量解析失败内联提示且不关闭；确认框保留端口占用和显存预检；Toast 只用于短结果；配置文件 SHA256 不变。

### UR-07 最终验收

完成判据：三档窗口尺寸、125% / 150% 缩放、键盘、UIA 文本、截图对照均通过；`docs/ui/main-form.md`、`docs/ui/aux-forms.md`、本页状态和 CHANGELOG 同步。

## 9. 验收矩阵

| 场景 | 证据 | 通过条件 |
|---|---|---|
| 构建 | `dotnet build LlmLauncher.slnx` | 0 错误 0 警告 |
| 自检 | `LlmLauncher.exe --selftest` | 退出码 0 |
| 引擎↔模型 | UIA 读引擎、格式、卡片数量 | 每次切换只出现匹配模型 |
| 参数预览 | UIA 读摘要与命令展开 | 预览命令 = 确认框 = 执行计划 |
| 启动/停止 | 真实引擎或受控短进程 | 状态、日志、按钮互斥正确 |
| 快速重启 | 启动 → 停止 → 再启动 | 旧 RunId 不污染新会话 |
| 监控共存 | 监控窗开着点启动 | CPU 温度/功耗不清空为整排 `—` |
| 测速跨代 | 测速后重启引擎 | 旧窗失效，不写旧端点 |
| 视觉 | `PrintWindow(hwnd,hdc,2)` + UIA | 四张基准图的层级、密度、状态一致 |
| 窄窗 | 1360×860 / 1024×768 / 860×700 | 无横向滚动、无文字截断、主操作始终可见 |
| 高 DPI | 125% / 150% | 不裁切、不重叠、图标和焦点环完整 |
| 文档 | R1–R7、引用有效性、本地链接 | 0 输出 / 0 坏链 |

视觉验收不能只看截图；每个状态同时读取 UIA 文本，确认按钮、状态、指标和空态真实存在。

## 10. 风险与对策

| 风险 | 对策 |
|---|---|
| `ArcWindow` 改变系统标题栏行为 | UR-01 单独验证拖拽、双击最大化、Snap Layouts、关闭到托盘 |
| 截图字号在 125% / 150% 下偏小 | 使用 DIP 和最小 11 DIP 元信息；高 DPI 实测后再校准 |
| `RadioCards` 自定义 ItemTemplate 丢失选择语义 | 使用 `SelectedValueBinding`；方向键和 UIA 名称逐项验收 |
| 13 列测速表塞不下 | 主表只显示决策列，完整指标进入行详情/列切换；CSV 结构不动 |
| 监控 `MetricBar` 断线错误 | 保留 `double?[]` StyledProperty，缺值为 null，不转 0 |
| 图标按钮 `ARCL002` | 所有动态/绑定图标加入 `<LucideIcon Include="..." />` |
| 运行中禁用选择造成功能争议 | 这是已确认预览行为；若改回可编辑，必须另开视觉决策，不能实现时静默改变 |
| 主题色与旧 token 冲突 | UR-01 先更新 `Program.cs:Palette` 并全窗验收，再改页面结构 |

## 11. 文档同步

- UR-01 完成后更新本页状态和 `docs/decisions.md` 的视觉/窗口决策。
- UR-02 / UR-03 完成后更新 `docs/ui/main-form.md`，不在此页复制控件细节。
- UR-04 / UR-05 / UR-06 完成后更新 `docs/ui/aux-forms.md`。
- 每次工作包更新 `docs/CHANGELOG.md` 和本页状态表。
- 本页在 UR-07 完成后冻结为实现历史；当前行为以 `docs/ui/*` 和源码为准。

## 相关

- 当前主窗契约 → [`../ui/main-form.md`](../ui/main-form.md)
- 当前附属窗契约 → [`../ui/aux-forms.md`](../ui/aux-forms.md)
- Arc 版本与迁移边界 → [`ui-framework-migration.md`](ui-framework-migration.md)
- 风险与降级规则 → [`../decisions.md`](../decisions.md)
- 文档规则 → [`../README.md`](../README.md)

> AI生成
