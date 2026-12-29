# UI：主窗布局与事件

> 读者：要改主窗布局、加按钮、调交互行为或日志界面的人。
> 覆盖源码：`LlmLauncher.App/Views/MainView.axaml`、`LlmLauncher.App/Views/MainView.axaml.cs`、`LlmLauncher.App/Views/MonitorPanel.axaml`、`LlmLauncher.App/Views/MonitorPanel.axaml.cs`、`LlmLauncher.App/Views/MonitorWindow.axaml`、`LlmLauncher.App/Views/MonitorWindow.axaml.cs`、`LlmLauncher.App/ViewModels/MonitorViewModel.cs`、`LlmLauncher.App/Controls/MetricBar.cs`、`LlmLauncher.App/Controls/RingMeter.cs`、`LlmLauncher.App/Controls/TileHost.cs`、`LlmLauncher.App/Views/TestPanel.axaml`、`LlmLauncher.App/Views/TestPanel.axaml.cs`、`LlmLauncher.App/Views/LocalModelTestBank.cs`、`LlmLauncher.App/ViewModels/MainViewModel.cs`、`LlmLauncher.App/ViewModels/MainViewModel.ParamEditor.cs`、`LlmLauncher.App/App.axaml`、`LlmLauncher.App/App.axaml.cs`、`LlmLauncher.App/Services/DialogService.cs`、`LlmLauncher.App/Services/NotificationService.cs`、`LlmLauncher.App/Services/TrayIconService.cs`、`LlmLauncher.App/Dialogs/LoggingSettingsDialog.axaml`、`LlmLauncher.App/Dialogs/LoggingSettingsDialog.axaml.cs`、`LlmLauncher.App/Program.cs`、`LlmLauncher.Core/Launch/EngineOutputHub.cs`、`LlmLauncher.Core/Launch/LaunchPlan.cs`、`LlmLauncher.Core/Logging/LogFeed.cs`、`LlmLauncher.Core/Data/EngineCapabilities.cs`、`LlmLauncher.App/ViewModels/ClientConnectionViewModel.cs`、`LlmLauncher.App/ViewModels/MainViewModel.ClientConnection.cs`、`LlmLauncher.App/Views/ClientConnectionPanel.axaml`、`LlmLauncher.App/Views/ClientConnectionPanel.axaml.cs`、`LlmLauncher.Core/Launch/ClientConnectionInfo.cs`、`LlmLauncher.Core/Launch/ClientConnectionCheck.cs`、`LlmLauncher.Core/Launch/ClientConnectionCheck.SelfTest.cs`、`LlmLauncher.App/ViewModels/MainViewModel.Favorites.cs`、`LlmLauncher.Core/Selection/FavoriteSelection.cs`、`LlmLauncher.Core/Config/UiState.cs`
> 校对：176623e（2026-12-29 监控页 #77–#79 实现后文档同步）

> 目标视觉/布局与设计工作流见 [`calm-console-design-system.md`](calm-console-design-system.md)（Calm Console 画布）；**本页仍是已实现行为与控件契约的唯一入口**，画布尚未落地的内容不视为现状。

## 0. 一句话

Arc 操作台使用准备/运行/测速/监控/测试五档模式：选引擎/模型 → 核对启动摘要 → 启动 → 流式日志；测速与性能监控是同一窗体内的两个页，不再各弹独立窗；测试页只展示一份只读的调参任务书与分类固定题集，不启动任何测试。关窗经确认后可最小化到托盘（后台任务按实际状态继续运行）。
实时日志始终显示；磁盘日志由「日志设置…」独立控制，默认全关，细则见 [`../modules/logging.md`](../modules/logging.md)。

## 1. 窗体属性

| 属性 | 值 |
|---|---|
| `Title` | 固定 `"本地大模型启动器"`；窗口标题栏左侧显示「引擎 · 模型」上下文（`MainViewModel.cs:BottomEngine` / `MainViewModel.cs:BottomModel`，运行中取启动快照、空闲取当前选择），运行中的模型名另显示在托盘 tooltip（见 §7） |
| `Width` / `Height` | `MainWindow.axaml` 给定（`1360×860`）；**无 WinForms 的固定分区像素**（选择区/命令卡/底栏的高度由 Grid 行定义决定） |
| `MinWidth` / `MinHeight` | `860×700` |
| `WindowStartupLocation` | `CenterScreen` |
| DPI | Avalonia 默认 **per-monitor DPI aware**；布局用 **DIP**，不要 `Px()`，也不要放相互冲突的 `app.manifest` |
| 主题 | `Program.cs` 的 `WithTheme` 注册 `Theme/Palette.cs` 的 Calm Console REV 1.1 Arc 语义色；`Styles/CalmTokens.axaml` 提供补充色、字号/行高、间距、圆角与命中区资源，由 `App.axaml` 合并 |

**深色主题**：Avalonia + Arc 1.3.0 主题统一配色；Calm Console 颜色与共享视觉 token 只在
`Theme/Palette.cs`、`Styles/CalmTokens.axaml` 维护，本页不复制色值。
`EnvDialog` 等对话框继承全局主题，无需逐控件设色。

> **按钮**：不再自绘。`arc:Button` 由 `Styles/Foundation.axaml` 的共享样式统一驱动：`Variant` 支持
> `Primary` / `Secondary` / `Ghost` / `Text`（对应 Tertiary）/ `Danger`；`Size=Small` 为 Compact 32 DIP，
> 默认与 `Medium` 为 Standard 40 DIP；悬停/按下/禁用与焦点环统一由共享样式和 Arc 主题表达。
> 页面不再保留 `Button.primary-action` 这类私有主按钮样式。WinForms 的 `ThemedButton` 已删除。

> **下拉框**：用**普通 Avalonia `ComboBox`** 即可，主题自动套用；`OwnerDrawFixed` / `PaintComboItem`
> / `MakeDarkCombo()` 等自绘代码全部删除。

## 2. 主窗结构

现行状态：**UR-01..07 已实施并冻结**。

- 外层是 `LlmLauncher.App/MainWindow.axaml:ArcWindow` + Arc `TitleBar`，系统 caption buttons 由 Arc 驱动，关窗仍走托盘确认。
- 外层 `Grid ColumnDefinitions="Auto,*" RowDefinitions="68,*,30"`：左列是**通高导航栏**（`RowSpan=3`，顶到标题栏下方、底到窗口底），右列自上而下叠 68 DIP 命令头 / 内容 / 30 DIP 状态栏。
- 准备页为两列：左侧自上而下是页头（「准备」+「重新扫描」+「目录」）→ 主卡（推理引擎 `arc:Select` + 打开引擎目录与更多引擎操作两个图标动作；模型标题行只保留匹配计数与「打开模型目录 / 导入模型」；模型卡两列）→ 参数档独立一行（`arc:Select` + 元信息 + 「编辑参数」；就地展开的 token 编辑器在其下，当前档全部 token 两列紧凑排布、超长值独占整行）→ 「最近」32 DIP chips + 「固定当前组合」→ 常用组合（仅有固定项时显示）。右侧「启动摘要」卡片：顶部总体状态块 → 服务端点 / 参数档 / 显存预算 → 告警列表（每条为短标题 + 一句原因 + 一个行动链接）→ 可展开的「启动命令与完整路径」→ 底部低强调「环境变量 / 重新导入 .txt」。左侧导航栏「设置」菜单含：目录设置… / 电费设置… / 日志设置… / 打开配置文件 / 配置诊断。
- 目录就近：页头右端保留「重新扫描」与「目录」（`EditDirectoriesCommand` 开目录设置弹层）；引擎行只有「打开引擎目录」（`OpenEngineDirCommand`）与「更多引擎操作」两个图标动作，后者是 `arc:DropdownMenu`，菜单项「添加引擎… / 编辑当前引擎… / 删除当前引擎…」分别走 `AddEngineCommand` / `EditCurrentEngineCommand` / `DeleteCurrentEngineCommand`；模型标题行保留匹配计数 + 「打开模型目录 / 导入模型」。
- **空态与首启**：首启向导卡及其专用状态已删除。无引擎、无匹配模型时只显示唯一一张空态卡（标题/说明/行动按钮来自 `MainViewModel.cs:EmptyModelTitle` / `EmptyModelHint` / `EmptyModelActionText` / `EmptyModelActionCommand`，按分支给出下一步）：无引擎 → 标题「还没有推理引擎」+「添加引擎」；未选引擎 →「未选择推理引擎」无按钮；模型目录未设/不存在 →「未设置模型目录」+「设置目录」；目录为空 →「模型目录为空」+「导入 .<格式> 模型」；目录里只有其他格式模型 →「没有匹配的模型」+ 说明当前引擎需要的格式与已找到的格式 +「导入 .<格式> 模型」；目录有无关文件但无模型 →「没有匹配的模型」+ 无匹配格式说明。页头「目录 / 重新扫描」、模型标题行「打开模型目录 / 导入模型」照常保留。
- **模型导入**：准备页任意处可接收本地模型文件拖放（`DragDrop.AllowDrop` + `DragOver`/`Drop`，`MainView.axaml.cs:OnPrepareDrop`），拖入与「导入模型」共用 `MainViewModel.ImportModelPathsAsync`：先按当前引擎 `模型格式` 校验扩展名，再校验模型目录、同名文件与磁盘剩余空间（多文件累计），全部通过才开始复制；同一批同名文件直接拒绝。复制先写同目录 `.importing-*` 临时文件再原子改名，进度区显示当前文件/序号、百分比与已复制/总量（150 ms 节流），「取消导入」取消后删除临时文件、不留下半截可选模型；完成后重新扫描并选中最后一个成功导入的模型。运行中、启动中或已有导入进行时 `CanImportModel=false`（拖放拒绝、导入按钮禁用）。
- **引擎编辑/删除**：编辑保留原配置键，删除只移除引擎节点，不删模型与参数档。
- **参数档跟着模型走**：换模型就换一整套档位；参数档选择器独立于模型卡之外的一行（220 至 260 DIP），右侧是大小/档位数与「编辑参数」。
- **模型卡**：两列 `RadioButton.model-card`，标题完整换行显示，不截断；副行只保留 `格式 · 大小 · N 个参数档`（格式与引擎/目录重复的 `.basalt` 只出现一次）；选中态蓝色描边 + 对勾。卡片按模型相对键去重，避免引擎格式或目录造成的重复卡片。
- **最近与常用组合**：参数档行下方第一行是「最近」32 DIP chips，标签为「模型短名（去扩展名）· 参数档」，Tooltip 保留完整引擎/模型/档位，另带当前组合高亮；当前目录快照解析不可用的条目禁用并在下方一行写明原因（不隐藏、不回落默认档）。「固定当前组合」位于最近标题行；常用组合区只在已有固定项时渲染，无固定项时不显示标题与教学句。
- **启动摘要**：`MainViewModel.cs:SummaryIssues` 汇总显存不足与参数诊断（路径无法解析/参数已规范化等），`MainViewModel.cs:SummaryStatusTitle` 给出「可以启动 / 可以启动，有 N 项提示 / 还不能启动」（无提示时副句为「服务端点与显存预算已就绪。」）；显存告警的「调整参数档」链接聚焦参数档选择器，路径类告警的「查看完整路径」展开 `MainViewModel.cs:IsSummaryDetailsOpen` 详情（完整路径、参数来源、启动命令与复制入口）。
- 主操作只在命令头出现；准备页不再重复“启动服务”按钮。
- 运行期命令头常驻“网页对话”按钮；`CanOpenWeb` 为真时可用，窄窗自动收成带 Tooltip/UIA 名称的图标按钮。
- 小于 980 DIP 时摘要下移到左列下方（仍为一张卡片）；小于 1180 DIP 时命令头剩余按钮收成带 Tooltip 的图标按钮（监控/测速入口只在左侧导航栏，不再有独立按钮）。
- 运行页去掉页内标题条（页面身份由左侧导航承担）；顶部是一张五格指标带（解码 / Prefill / Draft 命中 / KV 占用 / 负载，全部复用现有运行会话遥测，无实时读数一律 `—`，运行时长只在命令头显示）；下方日志卡占满左侧，右侧两张卡：**当前会话**（模型、引擎/参数档、上下文、端点、显存读取，只读）与**连接到客户端**。窄窗（`<980 DIP`）收起右侧两张卡，改用日志上方单行会话条。
- **客户端连接卡**：运行页右侧下方常显卡「连接到客户端」，顶部选择客户端预设（通用 OpenAI 兼容 / Open WebUI / Jan / Chatbox / Cherry Studio）并显示进入该客户端设置的纯文本位置与「复制预设配置」（不含真实密钥）；下方按预设映射显示地址字段（`Base URL` 或 Cherry Studio 的主机根地址 `API Host（不含 /v1）`）、实际模型 ID、鉴权状态（`Bearer · ***` / `未配置密钥`）、复制调用示例、验证生成、取消自检与隐私说明；刷新连接信息收在卡头图标按钮。预设只做字段映射与剪贴板文本，不联网、不打开外部链接。复制反馈使用独立 `ClientConnectionViewModel.cs:CopyFeedbackText`（约 1.6 s 自动消失），不覆盖自检/刷新状态行 `StatusText`。详细行为、凭据边界、取消与会话隔离见 [客户端连接模块](../modules/client-connection.md)，不在测试页执行。
- “下一条错误”由 `MainViewModel.cs:NextErrorCommand` 发出视图请求，`MainView.axaml.cs:FindNextError` 从当前选区后回绕查找；不改变过滤、日志游标或 Hub 缓冲。
- 日志仍按 80ms 批量写入 `ObservableCollection`，封顶 2000 行；清空只推进本窗游标。
- 日志正文使用 12 DIP 等宽字体、19 DIP 行高；列表项去掉默认内边距/最小高度以保持紧凑；工具条与状态栏保持较小字号。日志卡底部常驻状态行：左为「自动跟随最新 / 已暂停自动跟随 · 80 ms 批量刷新」，右为「缓冲 N / 2,000 行」。
- “跟随末尾”是 compact 按钮（暂停/播放图标 + 文本），文本与 UIA 名称在「暂停跟随 / 跟随日志末尾」间切换；不再使用 Switch + 图标的组合。日志查找框及 `Ctrl+F` / `F3` 已移除。
- 准备页页头是「准备」+「重新扫描 / 目录」（对照 `Prepare.dc.html`）；其余页面不设页标题，页面身份由左侧导航承担。测速面板自己的档位条直接贴在页首，测试页顶部固定「当前引擎 / 当前模型 + 调参任务书/能力题集分区切换」，内容区各自滚动。
- 左侧导航栏五档：准备 / 运行 / 测速 / 监控 / 测试。五档**随时可进**，不再按会话禁用；测速页在无运行会话时**仍画出完整面板**（档位、选项、结果区、曲线都在），只有页内「开始测速」禁用。切走测速档不停止正在跑的测速；切走监控档后停止面板刷新，运行中的隐藏态能耗计量规则见[监控模块](../modules/monitor.md) §5；测试页无会话依赖，没选引擎/模型也能进。
- **左侧导航栏**（`LlmLauncher.App/Views/MainView.axaml`）：外层 `ColumnDefinitions="Auto,*"` 的左列，84 DIP 宽（按钮 68 + 两侧留白 8+8），`RowSpan=3` 通高，右侧 1 DIP 描边、`CalmChromeBrush` 底；命令头、内容、状态栏都在右列（`Grid.Column="1"`）。
  五档各是一个 `arc:Button Classes="rail-tab"`（68×58，竖排 18 DIP 图标 + 12 DIP SemiBold 文字），`Classes.active` 绑 `IsPrepareView` / `IsRunView` / `IsBenchView` / `IsMonitorView` / `IsTestView` 决定激活态（`AccentSubtle` 底 + 细强调描边 + `Accent` 字与图标），第五项「测试」用 `FlaskConical` 图标；
  点击走带参数的 `MainViewModel.cs:SwitchModeCommand`（参数 `prepare|run|bench|monitor|test`）；五个按钮显式设 `KeyboardNavigation.TabIndex` 0–4，键盘顺序与视觉顺序一致（导航在 XAML 里排在最后，不设就得先 Tab 过整页）。栏顶一个 40×32 图标按钮收起/展开（`ToggleRailCommand`，图标 `PanelLeftClose` ↔ `PanelLeftOpen`，`AutomationProperties.Name` / ToolTip 绑 `MainViewModel.cs:RailToggleActionText`，随状态切换「收起侧栏 / 展开侧栏」）。栏底只剩一个 `arc:DropdownMenu` 触发的「设置」（40×32 图标按钮 `rail-collapse`，不再带文字标签；`TabIndex` 5），菜单向上弹出，五项：目录设置… / 电费设置… / 日志设置… / 打开配置文件 / 配置诊断 —— 改目录也可从准备页「目录…」就近进入，导出日志是运行页日志工具条按钮，日志目录 / 清空界面日志收在右端「日志操作」下拉；「日志设置…」开常驻 Arc 对话框，保存到唯一 `config.json` 并立即应用（细则见 [`../modules/logging.md`](../modules/logging.md)）。「打开引擎目录 / 打开模型目录」按就近原则放在准备页的引擎行与模型标题行（一件事实一处）。
  **收起态**：栏宽 84 → 56 DIP、按钮 68×58 → 40×44，`rail-label` 文字整体隐藏，只留图标。收起状态只存在内存（`MainViewModel.IsRailExpanded`，默认展开），不写 `ui-state`。
  不用 `SegmentedControl`：Arc 没有 NavigationRail，段控只有水平排布；竖排按钮复用主题，也能直接给出每个档的 UIA 名称。
- **测试页**（`LlmLauncher.App/Views/TestPanel.axaml` + `.cs`）：内容区一个 `Grid`（`IsVisible` 绑 `IsTestView`）承载它，无 VM，直接继承主窗 `DataContext`；顶部固定常驻上下文条（`CurrentEngineDisplay` / `SelectedModelFile` + `arc:ToggleGroup` 切换「调参任务书 / 能力题集」，`MaxWidth=1040`）；其下一张固定「冒烟测试」卡（`SmokeTestViewModel`）：一键按「进程已起 / 模型就绪 / API 可达 / 推理成功」四阶段检查当前服务（`/v1/models` 就绪后读模型列表，再用 `ClientConnectionCheck` 固定短提示 `Reply with OK only.` 做最多 8 token 流式生成，不发送用户数据），进行中可取消；测试结果只做展示，不写入日志/历史，也不改任务书与题集内容。任务书页为 310px 左选项卡 + 右侧 `任务书预览` Markdown（`##` 标题 / 列表 / 行内 code / 占位符高亮，可选中）两列，左下「复制任务书」为唯一主操作，引擎或模型未选时禁用并显示 Warning 缺项说明；复制与预览共用同一份填充后的 `_promptText`（模板 `LlmLauncher.App/Views/TestPanel.axaml.cs:PromptText`）。能力题集用 `arc:Accordion`（`ExpandMode=Multiple`、`ExpandedIndex=0`，可收起全部）+ `UniformGrid Columns="2"` 两列题卡，逐题「复制题面 / 复制题面+检查点」与展开分类头「复制本类」经 `CopyTextAsync` 写剪贴板并用 Arc `Toast.Show` 反馈；不自动执行/评分。
- 关窗缩到托盘或最小化时暂停日志/指标 UI 刷新；从托盘或第二实例恢复时按 Hub 游标补齐日志并立即刷新指标。

以下旧四区说明保留为后续排查历史：

`MainView.axaml` 用**一个 6 行 `Grid`** 按行为分区（不再用 `DockPanel` / `Controls.Add` 逆 z 序）：

| Grid 行 | 高度 | 内容 |
|---|---|---|
| 0 | `Auto` | ① 引擎下拉 + ② `RadioCards` 模型网格 |
| 1 | `Auto` | ③ 模型卡下方的参数档 / 最近 + 启动摘要 |
| 2 | `Auto` | ③ 运行指标条（6 格读数）+ 日志标题 / 过滤 / 跟随 / 清空 |
| 3 | `*` | ④ 日志列表（`ListBox`） |
| 4 | `Auto` | ④ 操作按钮 + 状态 |
| 5 | `Auto` | 状态栏 |

每区用 `Border` 包一层做底色/描边，行高 `Auto` 或 `*`，**没有硬编码的 130 / 212 / 56**。
日志空态 overlays 放在 `Grid` 同一格里（叠在 `ListBox` 之上），由 `TextBlock.IsVisible` 控制显隐 —— 不需要
`BringToFront()`，也不能靠自绘（Avalonia 控件树按声明顺序+z 属性渲染，叠层用 `Panel` 即可）。

> **焦点顺序**：用 XAML 声明顺序 + `KeyboardNavigation.TabIndex` 显式对齐视觉自上而下，
> 别依赖容器默认顺序。

## 3. 控件清单

| 区 | 控件 | 类型 | 说明 |
|---|---|---|---|
| 页头 | `EditDirectoriesCommand` `RefreshCommand` | Button | 「准备」页标题 + 「重新扫描」（后台重读配置并建立新 `CatalogSnapshot`，扫描中保留旧列表，新请求取消旧请求）+ 「目录」（打开三行目录设置弹层） |
| 空态 | `EmptyModelTitle` `EmptyModelHint` `EmptyModelActionText` | Border 卡片 + Button | 无引擎或无匹配模型时只渲染唯一一张空态卡；标题/说明/行动按钮随「无引擎 / 未选引擎 / 未设目录 / 目录为空 / 格式不匹配」分支变化，按钮走对应命令（添加引擎 / 设置目录 / 导入模型） |
| ① 引擎 | `EngineChoices` `SelectedEngineIndex` | `arc:Select` + 两个图标按钮 | 引擎下拉（顺序 = `CatalogSnapshot.Engines` 的引擎名序数顺序）；右侧「打开引擎目录」与「更多引擎操作」`arc:DropdownMenu`（添加引擎… / 编辑当前引擎… / 删除当前引擎…） |
| ② 模型 | `Cards` / `SelectedModelKey` | `RadioButton.model-card` 两列 | 只列**当前引擎格式**的模型，按相对键去重；模型标题行只留匹配计数 + 「打开模型目录」「导入模型」；准备页支持拖入本地模型文件导入，复制中显示进度与「取消导入」；见 §3.1 |
| ③ 参数档 | `Presets` `SelectedPresetIndex` `ParamTierMetaText` | `arc:Select` + Label + Button | 独立一行：参数档下拉 + 大小/档位数 + 「编辑参数 / 收起参数编辑」；规则见 [`../reference/params.md`](../reference/params.md) §1 |
| ③ 参数编辑 | `IsParamEditorOpen` + `ParamLines` | Border + ItemsControl（参数名 / 数值两栏 + 单一删除按钮） | 就地在参数档行下方展开参数编辑器：每行一个参数（左参数名输入框、右数值输入框、单个 × 删除整个参数），勾选启用、添加参数、恢复默认与保存/取消；数值留空时使用默认值（优先引擎 `默认参数`，开关参数只留参数名，其余不下发由引擎内置默认）；行首 `#` 为注释行；`RestoreDefaultParamDraftCommand` 用当前引擎默认参数填充当前档草稿，保存只替换当前档、不删除其他档位；`SaveParamDraftCommand` 拒绝未闭合引号，缺有效 `--host/--port` 时强确认（纯命令行引擎可显式「仍然保存」豁免）；`ParamDraftDiagnosticText` / `ParamDraftPreviewText` 实时显示诊断与草稿命令；切换引擎/模型/参数档前若有未保存草稿，弹「保存 / 放弃 / 取消」确认 |
| ③ 最近 | `Recents` + `RecentChoice` | 32 DIP Button chips | 位于参数档下方第一行，标签 = 模型短名（去扩展名）· 参数档；`MainViewModel.cs:ResolveRecent` 预检引擎/模型/参数档；失效项禁用并在 `RecentUnavailableText` 一行写原因；`PinFavoriteCommand` 在「最近」标题行；见 §9 |
| ③ 常用组合 | `Favorites` `HasFavorites` | ItemsControl | 仅在已有固定项时显示；条目含名称、引擎/模型/档位、备注、失效原因与编辑/取消固定；无固定项时不显示标题与教学句 |
| ③ 启动摘要 | `SummaryIssues` `SummaryStatusTitle` `EndpointValue` `SummaryPresetText` `VramText` | Border 卡片 + ItemsControl | 顶部总体状态（可启动 / 有 N 项提示 / 还不能启动）；服务端点 / 参数档 / 显存预算三行；告警每条 = 短标题 + 一句原因 + 一个行动链接（「调整参数档」走 `FocusParamCommand` 聚焦参数档选择器；路径类「查看完整路径」展开详情）；详情展示模型文件、参数来源、完整诊断、启动命令与「复制启动命令」；底部低强调「环境变量」「重新导入 .txt」 |
| 运行页连接 | `ClientConnectionPanel` | Border 卡片 + 独立 `ClientConnectionViewModel` | 运行页右侧下方常显「连接到客户端」卡；客户端预设选择 + 设置位置 + 「复制预设配置」；Base URL（或 Cherry Studio 根地址）/ 模型 ID / 鉴权三行按预设改名取值 + 复制调用示例 / 验证生成 / 取消自检 + 隐私说明；复制反馈 `CopyFeedbackText` 独立于自检状态 `StatusText`；详细契约见 [客户端连接模块](../modules/client-connection.md) |
| ④ 操作 | 日志标题 + `log-badge` + 过滤 + `ErrNavBtn` + 跟随 + 导出 + 日志操作 | Label / `Border` / `SegmentedControl` / Button / Dropdown | 工具条从左到右：标题 → **告警徽章** → 等级过滤 → 下一条错误 → 暂停/跟随 → 导出 → **日志操作**（图标下拉：打开日志目录 / 清空界面日志）。徽章 0 警告 0 错误时隐藏（`HasLogIssues`），有错误切 Danger（`HasLogErrors`）；清空仍只推进本窗游标 |
| ④ | 指标条 | `Border` 卡片 + `UniformGrid` + `TextBlock` ×5 | **运行页顶部指标带**：解码 / Prefill / Draft 命中 / KV 占用 / 负载 5 项「小字标签 + 24 DIP 读数」。读数**每秒**从 `EngineOutputHub.Snapshot()` 取，未运行或没有新鲜读数一律 `—`。**5 格全是 `string`**（Arc `MetricCard.Value` 是 `double`，表达不了陈旧的 `—`）。运行时长不在此重复，只在命令头显示一次。见 §3.2 |
| ④ | 过滤 `SegmentedControl` `ErrNavBtn` | SegmentedControl + Button | 日志**等级过滤**（全部等级 / 警告+错误 / 仅错误）+ **跳到下一条错误**（图标 + 2 字标签，紧贴过滤右侧，到底回绕）。过滤只改变当前投影，**不移动清空边界、不清会话缓冲**；切过滤从 Hub 按本窗起点重建。见 §6.2 |
| ④ | 日志空态 | Label | 浮动 Label 绑定 `MainViewModel.cs:LogEmptyText`：无会话「还没有运行日志」；启动中/运行中（含清空后）「等待引擎输出…」；正在停止「正在停止，等待引擎退出…」；失败/停止按最终状态提示；活动会话过滤档无匹配时「当前过滤档下没有匹配日志」。首行日志到达时隐藏。见 §2 的 z 序与 `Paint` 说明 |
| ④ | `LogBox` | `ListBox`（`ItemsSource` 绑定可见行） | 流式日志；长行不折行，底部横向滚动条查看完整内容；只保存当前通过过滤的可见行，封顶 2000 行；新行由 `DispatcherTimer`（80ms）从 Hub 批量取。过滤/等级着色由 VM 维护的条目对象负责，不靠原生 RichTextBox 选择高亮 |
| ④ | `StatusDot` `StatusLbl` | Label | 状态点 + 状态/配置/引擎/模型诊断汇总。**有诊断时状态行可点**（手型光标）→ `ShowConfigWarnings()` 弹窗列全文（与 ToolTip 同一份 `_cfgWarnText`）——状态行被 `AutoEllipsis` 截断，光挂 ToolTip 不悬停就看不到全貌 |
| ④ | `LogPathText` | `TextBlock` | 状态栏的引擎磁盘 sink 状态：已有文件路径时显示相对 AppRoot 的写入路径（自定义日志根目录在 AppRoot 之外则显示绝对路径）；否则按开关显示「将在下次启动创建」或「已关闭」。UI 实时日志不随该状态关闭 |
| 设置 | `LoggingSettingsDialogHost` | `arc:Dialog` | 左侧导航「日志设置…」的常驻宿主；对话框含共用日志文件夹（浏览 / 打开）、三类开关、保留参数、取消 / 恢复默认 / 保存。保存结果即时应用，目录与保留细则见 [`../modules/logging.md`](../modules/logging.md) |
| 命令头 | `StartButton` `StopButton` `WebAction` | **`arc:Button`**（`Variant` 表达主/次/危险，见 §1） | 宽窗三枚按钮均为 Standard 40 DIP（`Size` 缺省）并显式设 `AutomationProperties.Name`（网页对话 / 启动服务 / 停止服务）；`StartButton.IsVisible=!IsSessionActive`、`IsEnabled=CanStart`、`Command=StartCommand`；`StopButton.IsVisible=IsSessionActive`、`IsEnabled=CanStop`、`Command=StopCommand`；`WebAction.IsEnabled=CanOpenWeb`；测速与监控只在左侧导航，不重复给按钮 |
| 托盘 | 托盘图标 + 菜单 | `TrayIcon` + `NativeMenu`（`App.axaml` / `TrayIconService.cs`） | 普通关窗弹三选一（最小化到托盘/退出/取消，见 §7.1）；菜单项见 §7.2（「打开性能监控」与动态「启动模型 / 停止模型」） |
| 测速页 | `BenchPanel` | `LlmLauncher.App/Views/BenchPanel.axaml` + `BenchViewModel.cs` | 模式条「测速」档；VM 由主窗按 `RunId` 缓存，换会话即 Dispose 重建。**无会话时用当前选择的引擎/模型建「预览」VM**（`RunId=0`），面板照常显示，`CanStart` 为假所以「开始测速」禁用 |
| 监控页 | `MonitorPanel` | `LlmLauncher.App/Views/MonitorPanel.axaml` + `MonitorViewModel.cs` | 模式条「监控」档；VM 单实例上移到主窗（**不依赖服务**），采样按可见性启停；「独立窗口」入口在监控页右上（与壳内置顶按钮同排）开 `MonitorWindow`，壳开后自动隐藏 |
| 测试页 | `TestPanel` | `LlmLauncher.App/Views/TestPanel.axaml` + `.cs`、`LocalModelTestBank.cs`（**无 VM**） | 左侧导航「测试」档；继承主窗 `DataContext`，只读显示 `CurrentEngineDisplay` / `SelectedModelFile`；`arc:ToggleGroup` 切换「调参任务书 / 能力题集」，任务书以 `TestPanel.axaml.cs:PromptText` 为模板，填入当前引擎/模型/显存/模型名与目标/档名/次数/分钟/显存备选单选选项后同时用于显示与「复制任务书」（选中选项即时重填，复制无需手改）；题集用 `arc:Accordion` 分类折叠、逐题可复制；复制结果用 Arc Toast 提示；不自动执行/评分 |

命令头（68 DIP，`CalmCommandbarBrush` 底，左 28 / 右 24 内边距）按钮（右起）：启动/停止 一个位次 + 网页对话 —— 原「更多」菜单已整体移入左侧导航栏「设置」。宽窗三枚按钮为 Standard 40 DIP（网页对话 Secondary、启动 Primary、停止 Danger）。启动与停止**共用一个位次**：未运行时是 Primary「启动服务」，会话活着（启动中 / 运行中）换成 Danger「停止服务」，两者永不同时出现。启动不可用时按钮禁用并把原因写进 Tooltip（`StartHint`）；左侧状态药丸（运行中绿 / 启动中琥珀 / 运行失败与停止失败红 / 空闲中性），右侧一行 `CommandMeta`：运行中为唯一一处「运行时长 HH:MM:SS」；空闲且可启动、启动中为空（不再复述「用当前选择启动服务」）；只有被阻塞时才写 `StartHint` 的阻塞原因。
测速与监控**只由左侧导航栏进入**，命令头、紧凑会话条、会话侧栏都不再放同名入口（原三处入口按钮已删除，避免与分页重复）。
**启动与停止互斥**（网页对话：服务未运行或能力不足时灰字；测速页可随时进、页内开测才判会话；**监控不依赖服务**，始终可点）。

### 3.1 模型卡片（`RadioButton.model-card`）

模型选择使用同组 `RadioButton`（`GroupName="ModelCards"`），`IsChecked` 双向绑定 `ModelCard.IsSelected`，保留单选、方向键、空格与 UIA SelectionItem 语义；`MainViewModel.cs:OnCardSelected` 与 `MainViewModel.cs:SyncCardSelection` 负责与 `SelectedModelKey` 同步（含未保存参数草稿切换确认）。

| 项 | 值 |
|---|---|
| 布局 | `UniformGrid Columns=2`；卡片 `Padding=14,13,14,12`、`MinHeight=92`；选中态 `AccentSubtle` 底 + `Accent` 描边 + 右上圆形对勾 |
| 卡上内容 | 标题 = 模型文件名（完整换行，不截断）；副行 = `格式 · 量化（可空）· 大小 · N 个参数档`；不再重复显示与格式同名的目录 |
| 数据来源 | `Model.SizeBytes` / `Presets` 来自 `CatalogSnapshot`，卡片构建不额外访问磁盘；模型按 `ConfigService.ModelKey` 去重、引擎按 Name 去重 |
| 推荐标记 | **不显示**。不再从第一张卡生成 `★ 推荐`，也不保留隐藏字段 |
| 空态 | 未选引擎或没有匹配格式时只显示唯一一张空态卡，标题/说明/行动按钮按分支变化（见 §2 空态与首启）；模型组禁用 |
| 交互 | 点选/UIA 选中即同步摘要与最近高亮；ToolTip 显示模型完整相对路径与元信息 |

### 3.2 运行指标带（`MetricsBar`）

运行页**顶部**一张 `Surface` 圆角卡片，`UniformGrid Columns=5` 排五格读数：**解码**、**Prefill**、**Draft 命中**、**KV 占用**、**负载**；各格用左分隔线，标签 11 DIP SemiBold，读数 24 DIP Display SemiBold（解码用 Accent 前景）。运行时长只在命令头显示一次，不在指标带重复；不显示画布中的示例性「近 1 分钟中位 / 活跃请求」等无数据来源副句。
**5 格全是 `string`**（Arc `MetricCard.Value` 是 `double`，无法表达陈旧态的 `—`，所以这里不用 `MetricCard`）。
数据源是 `EngineOutputHub.Snapshot().Live`：每个 `RunId` 只有一份 `LiveGenParser`，
主窗指标带与监控页读同一份字段快照（解析正则与新鲜度定义见 [`../modules/monitor.md`](../modules/monitor.md) §2）。

- **每秒刷一次**（`DispatcherTimer`，1s）：取一次 Hub 快照 → 写 `TextBlock.Text`；文本与上次相同就直接返回（短路）。
- **没有实时读数一律写 `—`**：`_launch.IsRunning` 为假、新鲜度不是 `Live`、**或者这条读数已经超过 6 秒没更新**
  （`MetricStaleAfter`）；三格生成类读数（解码 / Prefill / Draft）都无新鲜值时整带 `MetricsOpacity=0.55`，任一新值恢复 `1.0`。
  **绝不把上一趟的值留在屏幕上冒充实时** —— 新鲜度只说明「最后是从哪种行读到的」（实时行 / 请求末行），
  **不说明「多久以前」**：生成一停，tok/s 几秒后照样是 `Live` 但早已过期。窗口取 6s，与监控页的 `StaleAfter` 同口径。
  draft 与 prefill 同一行到达，共用 `PrefillAt`（解析器只有这一个时刻）。
- **会话隔离**：Hub 在新 `RunId` 时新建解析器；主窗不再持有 `_live` 或 `_liveGate`。

## 4. 参数卡与参数编辑器

**读取入口只有 `ReloadParam()` 一个**：它调用 `ParamSelectionReader.Read`，从唯一 `config.json` 的「参数档」节点读取当前模型 + 当前档（`ConfigService.GetParamProfile`），按当前引擎与格式重新规范化并生成 `LaunchPlan`。切换引擎/模型/参数档、点「复制」前和启动前都走这一条；预览与实际启动同源。

**换模型 = 换一整套档位**：`OnModelChanged` 里先 `FillPresets()` 再 `ReloadParam()`。
档位选择按模型路径记在 `_presetPick` 里（仅本次会话，不落 `ui-state.json`）——
切回来还是上次那档，重启后回默认档。

**启动摘要**：`LlmLauncher.App/ViewModels/MainViewModel.cs:ReloadParam` 更新 `LaunchCommandText`、当前模型环境变量缓存和启动摘要。完整命令只在「启动摘要」底部的「启动命令与完整路径」展开区展示（`IsSummaryDetailsOpen`），与命令头「启动服务」实际执行的是同一个 `LaunchPlan`。
本次选择的诊断进入 `SummaryIssues`（路径无法解析、参数已规范化等各自成为一条「短标题 + 原因 + 行动链接」），同时保留 `ParamDiagnosticText` 供展开详情显示原始全文；显存不足也由 `MainViewModel.cs:UpdateVramSummary` 汇总成同一条告警（行动链接「调整参数档」聚焦参数档选择器）。读取失败时警告说明已使用默认参数，无法解析的路径继续原样进入预览与启动计划；参数规范化和回退规则见 [`../reference/params.md`](../reference/params.md)。

**就地参数编辑器**（`IsParamEditorOpen`）：由参数档行的「编辑参数」在左侧参数档行下方就地展开，把 `config.json` 当前档的 token 序列配成「参数名 / 数值」成对行（左参数名、右数值，各自等宽输入框；行首 `#` 为注释行；每行只有一个 × 按钮，点击删除整个参数；勾选启用）。数值留空时使用默认值：优先回退当前引擎 `默认参数` 里该参数的值，开关参数（无值）只留参数名，其余留空项不下发（由引擎使用内置默认）；多个值用空格分隔、含空格的值加引号。标题行显示与 `ParamLines` 同源的项数；工具栏为自适应 `DockPanel`：按钮固定在右、标题占剩余宽度自动折行，窄窗（<980 DIP 摘要下移）下「恢复默认参数档 / 添加参数 / 取消 / 保存」仍完整可见可点。保留添加参数与 `ParamDraftDiagnosticText` / `ParamDraftPreviewText` 实时草稿诊断与命令。保存（`SaveParamDraftCommand`）前拒绝引号未闭合；缺少有效 `--host` / `--port` 时弹出强确认，纯命令行引擎可显式选择「仍然保存（仅命令行使用）」豁免。切换引擎/模型/参数档前若存在未保存草稿，先弹出「保存 / 放弃 / 取消」确认，不静默丢弃。`RestoreDefaultParamDraftCommand` 用当前引擎的 `默认参数` 填充当前档草稿；保存只替换当前档，不删除模型的其他具名档位。每个参数行的启用勾选、参数名/数值输入框与删除按钮带随序号与参数名摘要变化的 `AutomationProperties.Name`（如「启用第 1 项参数 --host」「第 1 项参数值 --host」「删除第 1 项参数 --host」），增删后自动重排。

## 5. 事件

### 5.0 扫描刷新（`RefreshAll`）

1. 每次点击新建 `CancellationTokenSource` 并递增 generation，取消上一次扫描；按钮文案切「扫描中…」。
2. `ConfigService.LoadSnapshot` 与 `CatalogService.Scan` 一起在后台执行；期间旧引擎/模型列表仍可选。
3. 只有最新 generation、未取消且窗口仍存活时，才原子发布配置候选与 `CatalogSnapshot`。
4. 选择恢复用 **引擎名 + 模型相对键**，并优先读取扫描完成瞬间用户仍选中的组合；模型根迁移或盘符变化不丢选择。
5. 扫描失败保留旧列表，只在状态行显示原因；不先清空界面。

### 5.1 启动（`OnStartClick`）
1. 未选引擎或模型 → 提示返回。
2. **`ReloadParam()`** —— 重读 `config.json` 的当前参数档并重新规范化，让摘要区预览与真正执行的命令都用同一份参数（见 §4）。
3. **没有「确认启动」模态**：完整命令行常驻在摘要区的折叠块里，模态只是把同一段字再念一遍；
   唯一还会停下来问的路口是端口被占用（见下）。
4. `ClearLog()` 只推进本窗游标并刷新 `LogPathText`，**不解除旧 RunId、不预建磁盘文件** →
   状态转「正在启动…」（黄）。
5. `_launch.Start(plan, ...)`：
   - Hub 在第一条 `[env]`/`[cmd]` 前建立新会话，原文与解析器一起从空开始。
   - 主窗的 `OnOutputSessionChanged` 在首行前绑定当前 `RunId` 的磁盘 sink；引擎开关关闭时不建立磁盘会话，UI 仍照常工作。
   - 成功 → 按新 `RunId` 从 Hub 回放启动期日志 → 主窗先 `Dispose` 旧测速 VM（换 `RunId`）→ 状态「运行中」（绿）
     → `ReadyProbe.WaitAsync`（HTTP GET /v1/models，最多 30 秒，停止即取消；若解析出 host/port）→ **`RememberRecent()`**（把这一组引擎+模型+参数档记进「最近」，见 §9）。
   - 失败但已建立新 `RunId` → 同样回放已产生的错误日志；状态点转红（**不回落成「已停止」的灰**）+ 弹错误框。

**运行口径定格在启动这一瞬**：`ActiveRun.Plan` 同时包含模型、host/port、API key、引擎族和显示名。
此后用户改下拉不再影响已跑起来的服务；测速、监控、WebUI 与 CSV 都读同一份快照。

> `LaunchProbe.FindEndpoint` **只认参数里的 `--host` / `--port`**；`.txt` 没写或端口越界就退化成「不可测速」
> （引擎自身默认端口不猜）。`FindApiKey` 取最后一次 `--api-key` 的逗号首段。
> 这三个（含 `IsPortFree` / `FindFreePort` / `OccupierOf`）都是**静态纯函数**，住在
> `LlmLauncher.Core/Launch/LaunchProbe.cs:FindEndpoint` 与 `EngineEndpoint` 等，不占 `MainViewModel` 行数。

**端口占用预检**（`IsPortFree`）：`TcpListener{ExclusiveAddressUse=true}` 做一次 try-listen 再立刻释放，
不干扰真正要 bind 的子进程（时序上先于 `Start`）。**占用时给出可执行动作**，而不是只把结论写进摘要区的一行灰字
让用户自己从引擎日志的 bind 失败里反推（端口撞车时引擎毫秒级即 `couldn't bind HTTP server socket` 退出）：

1. `FindFreePort(host, port)` 从 `port+1` 起试到 `+50`，找到一个**确实空闲**的端口（找不到返回 null）。
2. `OccupierOf(port)` 用系统自带 `netstat -ano -p TCP` 解析出占用者「进程名 (PID N)」，失败静默返回 null。
   **状态在第 4 列、PID 在第 5 列** —— 不能拿行尾判状态（行尾是 PID）。
3. 弹「端口被占用（谁占着）→ 是否改用空闲端口 N 启动？」，**是** → 用 `portOverride` 重建整份
   `LaunchPlan`；**否** → 仍按原端口启动（用户可能故意要先起来）。
   只改这一次，**不写回 `.txt`**（参数文件只读）。

**显存预算**（`VramBudgetNote` → `SystemSampler.ProbeVram()`）：摘要区常驻一行
`显存预算 12.4 / 14.7 GB 可用 ✓`（余量 / 权重），比的是**权重文件大小**与当前显存余量。
**充足时不挂横幅**（同一组数字说两遍，成功色的信息量等于零）；只有不足才亮 Warning Alert
「显存可能不足 · 模型权重约 N GB，可用显存少 X GB」，未知（读不到显卡 / `SizeBytes` 为 -1）把原因写进这一行的 ToolTip，两者都**只提示不拦截**。
**只提示不拦截**：KV 缓存与计算缓冲没有可靠的本地估算来源（层数/头数/GQA 在引擎里，参数文件也不保证写全），
所以措辞只说权重；读不到显卡（`ProbeVram()` 返回 null）时这一行整段消失，绝不挡住启动。
探测是**同步一次性**的（进程内复用同一只 GPU `Computer`，见已知坑 6），只在 `MainViewModel.cs:UpdateRunState`
里跟着状态刷新走 —— 别挪到每秒刷新的指标路径上。最多 30×1s TCP 连接，**只改状态行、探活失败不算启动失败**
（两个引擎的健康端点未实测，进程可能只是还在加载权重）。`RunId` 比对保证期间又启动了一代/已停止时，
晚到的结论直接丢弃。

### 5.2 停止（`OnStopClick`）
**防连点不用禁用按钮**：WinForms 给禁用的 Flat 按钮画近黑文字（底栏出现只有红框、看不见字的空按钮）。
Avalonia 的禁用按钮由 Arc 主题画成可读的弱化态，但这里仍保留 `_stopping` 重入标志 ——
停止始终以危险色可读；未运行时点击是 no-op。
`StopAsync()` 在后台执行 taskkill/Kill 和有界等待。成功才显示「已停止」；失败保留进程、红点，
并把错误显示给用户，允许再次停止。

**停止后的状态灯**（`OnEngineExited(long runId, int code, bool userRequested)`）：先校验 `runId` 仍是
`LauncherService.CurrentRunId`，旧会话退出直接丢弃；同时失效对应测速页的 VM（换 `RunId` 时已 Dispose）。引擎被 taskkill 杀掉时退出代码
同样是 **1**，所以「主动停止」**不能**靠 `code != 0` 判定 —— 否则每次按「停止」都以红点 + 失败文案收场。
判据是 `failed = !userRequested && code != 0`：主动停止 → 灰点 +「已停止（用户请求）」；
引擎自己非 0 退出 → 红点 +「引擎异常退出（代码 N），详见日志」；自己以 0 退出 → 灰点。

**启动失败 / 异常退出恢复动作**：`StartAsync` 抛异常、`Start` 返回失败或引擎非 0 意外退出时，弹同一个失败对话框，提供「复制错误」「打开日志目录」「导出脱敏诊断包」「关闭」四个动作。错误文本与诊断材料统一走 `DiagnosticsPackage.Redact`（API key/token 打码，环境变量凭据类值遮罩）；导出包写到 `StateRoot\diagnostics\LlmLauncher-diagnostics-<时间戳>.zip`，含 `summary.txt`（启动器版本、引擎/模型名、脱敏启动参数、GPU/显存、端口、最近 20 条错误）与 `recent-errors.log`。日志目录不存在时先创建；创建失败回退 `StateRoot`，不出现空路径死路。

### 5.3 测速页（左侧导航栏「测速」档）
1. 切档不设前置条件：`MainViewMode = "bench"` 直接可进，setter 里调 `EnsureBenchVm()`。
2. `EnsureBenchVm()`：有运行会话就用会话的 `LaunchPlan`；没有会话时退回 `BuildCurrentPlan()`（准备页「启动命令」预览的同一份计划，带 Endpoint 与指纹），
   用 `RunId = 0` 建**预览 VM**，页面照常显示档位/选项/结果区；只有连引擎或模型都没选时才返回 `null`，由兜底文案顶替。
   复用判据是 `BenchViewModel.PlanKey`（`RunId|启动指纹`），换会话或换模型都会重建；换 VM 前先 `Dispose` 旧的，并把主窗注册为弹层 owner。
3. 页内「开始测速」由 `BenchViewModel.CanStart`（`RunId > 0` + 未运行 + 未失效）把关，预览态按钮可见但禁用；
   `CanStartRun` 另有一道 `_runId <= 0` 守卫，防止绕过按钮直接触发。
   切页本身不启动、不停止任何测速任务，运行中的测速在切走期间照常跑。
4. 新 `RunId`（重启动/停止/引擎退出）由 `OnRunChanged` 立即 `Dispose` 旧 VM；若测速页正开着就立刻 `EnsureBenchVm()` 换成新会话（或会话结束后的预览）VM，
   旧会话的日志与迟到结果不会污染新页。

### 5.4 监控页（左侧导航栏「监控」档 / `OpenMonitorWindowCommand`）
主窗的监控页只是 `MonitorPanel` 的宿主：左侧导航「监控」档切页（`MainViewMode = "monitor"`），VM 单实例、由主窗持有，**不加 `IsRunning` 前置判据**（与测速页同：页可随时进）。切到监控档时 `AttachView()`、离开时 `DetachView()`（引用计数）——第一个附着者立即 `Refresh()` 并起 1 秒表，最后一个离开后停表（会话仍运行时只保留后台能耗积分）；隐藏态计量规则见[监控模块](../modules/monitor.md) §5。VM 常驻并跟随 `LauncherService.RunChanged`：新 `RunId` 到达时重建 metrics 目标、标题、曲线与峰值历史；实时解析单元始终读 Hub 的会话快照。

监控页右上「独立窗口」按钮（`Monitor.OpenStandalone`，`IsVisible` 绑定 `!IsMonitorStandaloneOpen`）由 `MainView.axaml` 叠在面板页头最右 102 DIP 槽位上，与电费胶囊同排不重叠；点击开 `MonitorWindow`（同一 VM + 同一 `MonitorPanel`），壳已打开则只 `Activate()`；壳打开期间按钮自动隐藏、关闭壳后恢复。托盘「打开性能监控」复用同一条 `OpenMonitorWindowCommand`，**不切主窗页面、也不先把主窗从托盘/最小化恢复**。

页面身份由左侧导航承担；监控面板的分区布局、页头、最近请求卡、独立壳契约见 [`aux-forms.md`](aux-forms.md) §3，读数口径见 [`../modules/monitor.md`](../modules/monitor.md) §4。

### 5.5 测试页（左侧导航栏「测试」档）

页面顶部固定上下文条与「冒烟测试」卡（四阶段结果 + 开始/取消），下方两个只读分区各自滚动；任务书与题集内容未变。

- **没有 VM**：视图直接继承主窗 `DataContext`，读 `CurrentEngineDisplay` / `SelectedModelFile` / `VramText`；`TestPanel` 是单实例、靠 `IsVisible` 切换，任务书在 `DataContext` 选择变化时重新填充（不只在构造时填一次）；未选引擎/模型时两项分别为「未选择」与「—」，预览里的 `【引擎名】` / `【模型文件名】` / `【模型名】` 原样保留，不再把「未选择」当引擎名填进去。目标/档名/次数/分钟/显存备选由左侧五个 `arc:ToggleGroup` 单选选项填入（`GoalGroup` / `TierGroup` / `LoadsGroup` / `MinutesGroup` / `VramGroup`）；显存备选始终可选，`VramText` 有读数时优先用读数首数，无读数才用备选值。选项变更即重填预览与剪贴板内容。
- **分区切换**：顶部 `arc:ToggleGroup`（`Mode=Single`、`Size=Small`，`x:Name="SectionGroup"`）的 `ValueChanged` 只控制两个 `ScrollViewer` 的 `IsVisible`，初始显示任务书，题集不预加载引擎，也不启动任何测试，两个分区各自保留滚动位置。
- **任务书单一来源**：`LlmLauncher.App/Views/TestPanel.axaml.cs:PromptText` 是一份可填充模板；填好的 `_promptText` 同时喂给右侧 Markdown 预览与剪贴板。预览用只读 `SelectableTextBlock`（`md` / `md-h` / `md-item` 与 `Run.md-code` / `Run.md-ph` 样式）渲染 `##` 标题、`-` 列表、有序列表、行内 code（等宽）与琥珀色占位符，文本可选中复制。协议正文只在 [`../plan/ai-tuning-protocol.md`](../plan/ai-tuning-protocol.md)，本页不写参数档、不碰 `config.json`。
- **复制任务书**：唯一主按钮位于左侧 310px 选项卡底部（`CopyPromptButton`，带 Copy 图标）。引擎或模型未选（仍含占位符）时按钮禁用（`IsEnabled=false`，Foundation 禁用色无叠透明度）并在上方显示 `arc:Alert`（Warning）缺项说明：缺引擎与模型 / 只缺引擎 / 只缺模型三套文案；选中后点击走 `OnCopyPrompt` → 共用 `CopyTextAsync` 写 `TopLevel.GetTopLevel(this)?.Clipboard`。成功/失败走 Arc `Toast.Show`（成功文案「已复制任务书」；失败「复制失败：剪贴板不可用」或「复制失败：{msg}」），不抛异常；无「复制模板」按钮，无页面顶部复制入口。
- **固定题集**：`LlmLauncher.App/Views/LocalModelTestBank.cs` 按指令遵循 / 结构化输出 / 数学推理 / 代码 / 长上下文 / 中文知识 / 工具调用 / 可靠性八类组织，共 16 题；`arc:Accordion` 用 `ExpandMode=Multiple`、`Size=Medium`、`ExpandedIndex=0`，默认展开第一类、可同时展开多类，右上「收起全部」调用 `CollapseAll()`；展开内容用 `UniformGrid Columns="2"` 两列题卡（标题 + 题面 `SelectableTextBlock` + 检查点 + 依据 + 右下操作）。整类复制「复制本类」只在**展开**的分类头右侧显示（绑定 `$parent[arc:AccordionItem].IsExpanded`），Click 设 `e.Handled=true` 防冒泡折叠；格式与「复制题面+检查点」同源（每题「标题 + 空行 + 题面 + 空行 + 检查点」，题间空行分隔、不含依据），成功 Toast 标题「已复制本类题面」+ 副文案分类名。
- **逐题复制**：`复制题面`（Secondary compact）只写「标题 + 空行 + 纯题面」，不含检查点与依据；`复制题面+检查点`（Ghost compact）写「标题 + 空行 + 题面 + 空行 + 检查点」，不含依据；两者按钮可见名、Tooltip、`AutomationProperties.Name`、成功 Toast 标题保持一致（Toast 副文案为题名）。题面/整类复制与模型会话无关，未选模型时不禁用（只有「复制任务书」受引擎/模型选择门控）。
- **冒烟测试**：`SmokeTestViewModel`（`MainViewModel.SmokeTest`）复用 `ReadyProbe.WaitAsync` 与 `ClientConnectionCheck.ReadModelsAsync/CheckAsync`：启动中最多等 15 秒进程就绪，模型就绪探测 45 秒，模型列表 15 秒，固定短提示生成 45 秒；阶段失败时后续阶段标「跳过」，会话变化（RunId 改变）或取消即中止并保留已通过阶段。
- **布局**：根 `Grid RowDefinitions="Auto,Auto,*"`；顶部上下文条为 `MaxWidth=1040` 卡片（`Margin=24,14,24,0`），其下冒烟测试卡 `MaxWidth=1040`（`Margin=24,10,24,0`）；任务书内容 `MaxWidth=1040` 两列（左 310px 选项卡 + 右 * 预览卡，`ColumnSpacing=16`），题集单列 `MaxWidth=1040` 纵向滚动；宽度 `<980 DIP` 时（`TestPanel.axaml.cs:OnTestSizeChanged`）任务书两列收为单列：选项卡在上、预览在下、`RowSpacing=12`，宽窗恢复两列；切换分区不互相重置滚动位置。切到「测试」档不启动、不停止引擎，也不建测速 VM。
### 5.6 网页对话（`OnWebClick`）
用系统默认浏览器打开**引擎自带的 WebUI**（`Process.Start` + `UseShellExecute = true`，
与「打开参数文件」同一套做法）。地址 = `LlmLauncher.Core/Launch/EngineEndpoint.cs:WebUiUrl`
给出 `http://{host}:{port}{WebUiPath}`：

- 旧引擎能力缺省 `网页对话=true`、路径 `/`，行为不变；新引擎可显式关闭或改路径。
- **host/port 取 `ActiveRun.Plan.Endpoint`**，与测速、监控同源，不现读下拉（见 §5.1 的口径定格）。
- `WebUiEnabled=false` 时主窗网页对话按钮不可用；路径只取 `ActiveRun.Plan.Capabilities.WebUiPath`。
- **地址里不带 `--api-key`**：实测带 `--api-key 1111` 启动时 `GET /` 仍返回 200，只有
  `/v1/*` 需要 `Authorization: Bearer`；把 key 写进地址栏等于留在浏览器历史里，不做。
- 服务未运行 / 快照为 null → 状态行提示并返回，不开浏览器。
- **不判服务是否已就绪**：探活只是状态行的提示（§5.1），进程可能还在加载权重，
  此时浏览器报连不上、刷新即可 —— 不为此多存一份就绪状态。

`EngineEndpoint.WebUiUrl` 对 `0.0.0.0` / `::` 回退成 `127.0.0.1`（监听全部网卡不等于浏览器连得上），
IPv6 字面量加方括号（`http://[::1]:8080/`）。

### 5.7 其他
- **日志设置**：`EditLoggingSettingsCommand` 打开 `LoggingSettingsDialog`；对话框顶部可改三类共用的日志根目录（输入框 / 浏览… / 打开）。
  取消不改内存或文件，保存先经 `ConfigService.SaveLoggingSettings` 原子写唯一 `config.json`，再由 `ApplyLoggingSettings` 立即应用。
  保存失败保留旧设置并提示。改根目录会让软件/崩溃 sink 立即指向新目录，运行中引擎结束当前分段、下次启动写入新目录；
  运行中引擎关→开 / 开→关分别新建同 RunId 分段或结束当前分段，详见 [`../modules/logging.md`](../modules/logging.md) §3–§4。
  三类开关关闭时保留字段禁用、不参与校验并保留原值；「打开」留空解析默认根目录，不存在时内联提示并聚焦输入框（#47）。
- **打开参数文件**：分两种情况。
  - **配置类引擎**（`Engine.ModelIsConfigFile`，即 `模型参数 == --config`，如 strata）：模型文件**本身**就是
    参数文件（引擎参数在它的 `args` 里），直接打开它，不提示「无同名 .txt」、不给新建框。
  - **其余引擎**：无同名 `.txt` 时提示并给「打开所在文件夹」（光给路径没用，用户得自己一层层点进去）；
    有则打开同名 `.txt`。
  - **两者都走系统默认程序**（`UseShellExecute = true`），**不点名任何编辑器**：扩展名没有关联时
    由 Windows 弹「你要如何打开这个文件？」让用户自己选（用户明确要求如此，不要替他决定用什么软件）。
    本机 `.strata` / `.json` 已由用户关联到 Notepad++（`HKCU\...\FileExts\.strata\UserChoice`）。
- **打开 config**：`explorer /select,"{ConfigPath}"` 一次调用就够（会打开目录并高亮文件）。
- **清空日志**：`ClearLog()` 把 `_displayStartSeq/_displayCursor` 推到 Hub 当前 `LastSeq`，
  只清本窗可见行；后开窗口仍能回灌完整现存会话。
- **复制命令**：`LlmLauncher.App/ViewModels/MainViewModel.cs:CopyCommandLineAsync` 用
  `await TopLevel.GetTopLevel(Owner)?.Clipboard?.SetTextAsync(plan.DisplayCommand)` **只复制命令本身、不带任何前缀**；
  成功后按钮文案与 UIA 名称变「已复制 ✓」、状态栏提示「已复制启动命令」，`_copyFeedbackTimer.Stop()` + `Start()` 重置倒数（1.6 秒后恢复，重复点击 = 重新计时）；失败时按钮恢复原文、状态栏标红「复制失败：剪贴板不可用」并发 Error 通知（不展示命令内容或密钥）。
  配置诊断零警告时弹轻量「配置诊断 / 当前配置没有警告。」对话框并在状态栏提示，≥1 条警告保持「N 项配置警告」弹窗；状态栏 `StatusText` 带 `AutomationProperties.LiveSetting="Polite"` 供读屏播报。

## 6. 日志流

1. `EngineOutputHub.LineAdded` 在后台线程发布只读条目；`MainViewModel` 订阅后按当前 `RunId` 送入可选
   磁盘 sink，并调用 `LogFeed.MarkPending` 置脏。磁盘关闭或降级不影响 UI。**不再为每条日志 `Dispatcher.UIThread.Post`**。
2. `DispatcherTimer`（80ms，`MainViewModel.cs` 的 `_logTimer`）取一次
   `EngineOutputHub.EntriesAfter(runId, LogFeed.Cursor)`，交给 `LlmLauncher.Core/Logging/LogFeed.cs:Append`；
   游标推进、等级过滤、2000 行窗口（一次裁 200）与告警/错误计数都在 Core，UI 只把返回的
   `LogAppendResult.Added` 映射成 `LogLineVm`、按 `Trimmed` 删头 —— 一次 UI 投递可吸收任意多条引擎输出。
3. 等级已经由 Hub 在收行时计算一次；主窗只调用 `LogClassify.ColorFor(level)` 取颜色，
   不重复跑关键词/正则。过滤不通过的行也推进游标，但不进 `LogLines`（`LogFeed.PassesFilter`）。
4. `LogBox` 没有内建行数上限，上限由 `LogFeed.MaxVisibleLines` 管；清空/切档/换会话分别走
   `LogFeed.Clear` / `Restart` / `Start`；
   Hub 的会话原文缓冲不随主窗裁切或清空变化，容量与淘汰规则见
   [`../modules/launch.md`](../modules/launch.md) §5.1。

> `capacity`、`tok/s` 等派生数据由 Hub 的会话摘要/解析器维护；主窗不再从 `LogBox.Lines` 回头找，
> 因而过滤、清空和 2000 行裁切都不会破坏测速窗或监控页的数据。

着色等级**只有一份**，在 `LlmLauncher.Core/Launch/LogClassify.cs:ClassifyLevel`，
主窗与测速窗共用。分两级：

1. **引擎级别标记优先**：行首 40 字符内扫「空格 + 单字母 + 空格 + 小写子系统名」，
   `E` → 红、`W` → 黄。llama.cpp 在时间戳后打的就是这种单字母级别（`E srv` / `W common`），
   纯关键词表**匹配不到**它。
2. **关键词**：含「错误/失败/error/exception」→ 红；「警告/warn/⚠/取消」→ 黄；
   「就绪/完成/` ready`/结束/复用生效」→ 绿；其余灰。

> `ready` 必须带**前导空格**：`engine ready` / `weights ready` 才是就绪，
> 而 `decode-ready` 是每 5 秒一次的心跳，不带前导空格会把心跳整片着成绿。

### 6.1 导出 / 日志目录

- 入口：**运行页日志工具条右端「日志操作」下拉**（打开日志目录 / 导出日志 / 清空界面日志）；导航栏「设置」菜单为电费设置… / 日志设置… / 打开配置文件 / 配置诊断。日志设置归设置菜单，导出与目录归日志操作，不重复入口。
- **日志查找已移除**：主窗不再显示查找框，也不注册 `Ctrl+F` / `F3`；日志筛选只保留左侧的等级过滤。
- **导出**（`LlmLauncher.App/ViewModels/MainViewModel.cs:ExportLogAsync`）：先打开 Arc 路径对话框；确认后对当前 `RunId`
  的所有 Session 做 2 秒落盘屏障、重新枚举全部分段，再按全局 Part 顺序拼接为 UTF-8 无 BOM 文本。
  每个活动分段只复制枚举时的字节前缀，避免持续输出导致导出无法结束；默认文件名带时间戳、默认目录为桌面。
  没有磁盘分段才回退到当前 `LogLines`（可能已被过滤、清空或裁到 2000 行）。
  日志为空时早退，不弹对话框；取消或路径为空不产生文件；目标文件必须不存在，`CreateNew` 防止覆盖任何已有文件。
- **日志目录**（`OnOpenLogsClick`）：打开当前配置的日志根目录（默认 `StateRoot/logs`，`%LOCALAPPDATA%\LlmLauncher\logs`；自定义时按「日志 → 文件夹」解析）。当前实现不创建或探测该目录，也没有“不存在时回退 AppRoot”的逻辑。
- ⚠ **只有磁盘日志开启并产生过分段时，导出才覆盖当前 RunId 的完整历史**；关闭引擎磁盘日志后仍可用「导出日志」，
  但拿到的是 UI 回退内容。要跨运行查历史请打开 `logs/`。三类目录、旧根文件与保留策略见 [`../modules/logging.md`](../modules/logging.md) §4–§5。

### 6.2 等级过滤与跳错误

- **过滤**（过滤控件 → `PassFilter(EngineLogLevel)`）：三档 —— 全部等级 / 警告+错误 / 仅错误。
  判据是 Hub 已算好的 `EngineLogLevel`，不是再匹配一遍关键词。
- **切过滤 = 从 Hub 重建本窗投影**（`RebuildLog()`）：以 `_displayStartSeq` 为下限取现存记录，
  通过过滤的行进入 `_visibleLog` 并绘制；同时把 `_displayCursor` 推到实际读取的最后一条 `Seq`。
- **过滤不移动清空边界**：切回「全部等级」时，清空点之后被藏起来的行会回来；清空点之前的行不会。
- **跳下一条错误**（`ErrNavBtn` → `OnLogErrClick`）：从当前选中行的下一行往下找第一条
  `Level == EngineLogLevel.Error` 的可见记录，**到底回绕**；命中后在 `ListBox` 里选中该项并滚动到它
  （`ListBox.ScrollIntoView`），状态行写行号与前 60 字。
  找不到（日志里一条错误都没有）只在状态行说明，不动选区。

## 7. 托盘（`App.axaml` + `TrayIconService`）

托盘在 `LlmLauncher.App/App.axaml` 声明 `TrayIcon`（图标用 `Assets/Icons/` 下的资源），
XAML 只放固定的「显示主窗口 / 退出」；`LlmLauncher.App/Services/TrayIconService.cs` 在 `Attach()` 时把
「打开性能监控」和动态「启动模型 / 停止模型」插到「退出」前，并负责图标、tooltip 与启停项可用性。
双击图标 = 显示主窗口。菜单结构见 §7.2。

**运行中托盘 tooltip 显示当前模型名**：模型名取 `LauncherService.CurrentRun.Plan.ModelDisplay`，
`RequestTray()` 在启动那一刻取快照；运行中改选不会改写正在跑的模型身份。停止后回到基础文案。
**普通关窗 = 隐藏窗口到托盘，引擎继续运行**；只有托盘菜单「退出」才真退出。

### 7.1 关窗确认框

点右上角 × 时由 `LlmLauncher.App/Services/DialogService.cs:ShowCloseAsync(hasRunningEngine, hasRunningBench)` 弹**三按钮对话框**
（Arc `Dialog` + `DialogAction[]`，**不用只支持「是/否」的MessageBox**），按钮文本即动作。说明按真实后台任务分支：空闲时「最小化到托盘，还是退出程序？」；引擎运行或测速进行中时「最小化到托盘（后台任务继续运行），还是退出程序？」。

| 按钮 | 结果 |
|---|---|
| 最小化到托盘 | `e.Cancel = true` + `Hide()`，缩进托盘；后台任务按实际状态继续运行 |
| 退出 | 继续往下走真退出流程（引擎在跑则再问一次，见下） |
| 取消 | `e.Cancel = true`，什么都不做 |

Esc / 点遮罩 = 取消（Arc `Dialog` 的 cancel 语义，不再是 WinForms `TaskDialogButton.Cancel` 的坑）。
引擎仍在运行时点「退出」会再弹一次确认框确认强制停止；确认后先置 `_exitRequested` 放行 Closing，
再由 `App.ExitAsync()` 统一停止引擎、关闭独立监控壳并结束桌面生命周期，不在视图层另写一套停止链。

`LlmLauncher.App/Services/NotificationService.cs`：主窗可见时走窗口内 Toast；主窗隐藏/最小化时先排队，
等 `ShowFromTrayCore()` 恢复主窗后再回显到状态栏。当前 Avalonia 实现**没有原生托盘气泡**，
不要按历史 WinForms 文档理解。

### 7.2 托盘菜单

| 项 | 行为 |
|---|---|
| 显示主窗口 | `ShowFromTrayCore()` → `MainWindow.ShowFromTray()`：显示、还原、激活，并回显隐藏期间排队的通知 |
| 打开性能监控 | `OpenMonitorWindowCommand`：只创建/激活无 owner 的 `MonitorWindow`；不切主窗页面，也不恢复主窗 |
| 启动模型 / 停止模型 | **单项动态切换**：运行时点击交给现有 `StartCommand` / `StopCommand`，沿用主窗的校验、端口检查与停止链 |
| 退出 | `App.ExitAsync()`：停止引擎、关闭独立监控壳、异步释放 VM 与硬件采样器（受退出预算限制）后结束进程 |

启停项的状态来自 VM 的 `CanStart` / `CanStop`：`RefreshCanExecute()` 每次刷新都发
`TrayCommandStateChanged`，App 转交 `TrayIconService.SetCommandState()` 更新 `NativeMenuItem.Header` 与
`IsEnabled`。因此未选引擎或模型时「启动模型」灰置；启动中/运行中切为「停止模型」；停止过程中两项判定
均为假，项灰置，结束后恢复为可用状态。**托盘不另写一套启停业务**，也不提供主窗没有的网页对话、日志目录
或 config 菜单。

「打开性能监控」与页右上「独立窗口」复用同一个 `OpenMonitorWindow()`：已有壳只 `Activate()`，
没有壳才创建。壳不设 `Owner`，所以主窗 `Hide()` 或最小化不会把它一起隐藏（详见
[`aux-forms.md`](aux-forms.md) §3）。主窗保持隐藏时从托盘启动/停止也不会主动弹出主窗；
若启动遇到端口占用或失败，仍由 `DialogService` 显示诊断对话框。

当前通知只走窗口内 Toast / 隐藏时排队回显，**没有原生托盘气泡**。主窗开着时状态行与日志就在眼前；
隐藏期间的播报在下次恢复主窗时回显，避免重复实现一套气泡 API。

## 8. 单实例保护（`Program.cs`）

`Program.cs` 在 `StartWithClassicDesktopLifetime` 之前建两个 `Local\` 命名内核对象：
`Mutex("…SingleInstance." + id)` 判首个实例，`EventWaitHandle("…Activate." + id)` 用来叫醒它。
`id` = exe 路径（小写）的 SHA256 前 16 位十六进制 —— **同一个 exe 只许跑一个**，
仓库里另建一份副本（各自的 `config.json`、指向不同引擎/端口）互不影响。

| 情况 | 行为 |
|---|---|
| 首个实例 | `isFirst = true` → 起后台线程 `activate.WaitOne()` → `Dispatcher.UIThread.Post(ShowFromTray)`，然后 `StartWithClassicDesktopLifetime` |
| 第二个实例 | `activate.Set()` 后**立即 return（退出码 0）**，不弹「已有实例」提示 —— 双击图标想要的就是把窗口拿出来 |

被唤醒的实例若主窗缩在托盘或最小化，`ShowFromTray()`（见 §7）负责 `Show` + `WindowState.Normal` + `Activate`。
主窗尚未创建好时这次唤醒丢弃即可（要在 UI 线程调度后做存活/初始化守卫）。

> **投递必须在 UI 线程**：后台唤醒线程不能直接碰 Avalonia 控件，必须
> `Dispatcher.UIThread.Post/Invoke/InvokeAsync`；窗口 `Closing` 之后投递要吞
> `ObjectDisposedException` / `InvalidOperationException`（已知坑：窗口销毁竞态）。

### 8.1 `--selftest` 入口（评审票 T5）

`Program.cs` 最前面拦一条参数：`LlmLauncher.exe --selftest` **不建任何窗口**，
用 `RuntimeHelpers.RunClassConstructor` 显式触发 `LiveGenParser` 的静态构造
（格式断言就在那里面，见 [`../modules/monitor.md`](../modules/monitor.md)），
全过打印 `selftest OK` 退出码 0；当前同时覆盖 `LiveGenParser`、配置候选快照、目录/参数诊断、
`LaunchPlan`、`EngineOutputHub` 的有界缓冲/顺序/订阅隔离和 `LauncherService` 的 RunId/启动/停止链，
并接线日志默认值/归一化、存储清理、引擎分段、软件轮转与崩溃保留/重名等断言（细节见 [`../modules/logging.md`](../modules/logging.md) §9）。
断言失败时异常被包成
`TypeInitializationException`，剥出内层消息打印，退出码 1。
WinExe 默认没有控制台，所以先 `AttachConsole(ATTACH_PARENT_PROCESS)` 挂回调用方的终端。
这条路径在 DPI/主题/单实例初始化**之前**返回，正常启动行为零改动。

## 9. UI 状态记忆（`UiState`）

准备页参数档下先列「最近」、再列「常用组合」，两者各自保存。点「固定当前组合」填写名称和用途备注；
再次固定同一引擎、模型相对键与参数档会编辑已有项，不会重复。名称为单行 1 至 60 字符，备注最多 300 字符。
卡片显示名称、引擎/模型/档和备注；名称按钮只切回选择，不自动启动；编辑与取消固定只改 `ui-state.json`，
不会改参数文件或 `config.json`，环境变量继续按模型读取。运行期间不能切换组合，仍可编辑备注或取消固定。
引擎、模型或具名档已不在最新目录快照时，条目保留并说明原因、切回按钮置灰；具名档失效绝不回落到默认档。
切回前再次检查文件存在，防止扫描后文件被删除。行为入口为
`LlmLauncher.App/ViewModels/MainViewModel.Favorites.cs:ApplyFavorite`，身份匹配与目录解析为
`LlmLauncher.Core/Selection/FavoriteSelection.cs:Resolve`；旧版状态文件没有常用组合时按空列表继续。

- **`UiState` 全进程只 `Load` 一次**（`App.axaml.cs` 加载后注入主窗与独立监控壳共用同一实例，避免整文件覆写互相覆盖，
  见已知坑 9）；构造时用它恢复上次选的引擎/模型。
- 选择变化时 `_ui.Save()`，**只在真的选中模型时才写**
  （重扫/清空下拉会途经 `_selModel == null`，那时写盘等于把记忆擦掉）。
- `_ui.Model` 存 `ConfigService.ModelKey(ModelDir, modelPath)`（相对路径，`/` 分隔）。
- **`Recents`（最近使用）**：`List<UiState.Recent>`，每条 = 引擎名 + 模型相对键 + 参数档名，
  最多 5 条。写入只在**启动成功后**（`RememberRecent()`）—— 只是选来选去不算「用过」；
  同组合先 `RemoveAll` 再 `Insert(0)`（去重 + 置顶），超长截断。chips 标签只显示「模型短名（去扩展名）· 参数档」，
  Tooltip 保留完整引擎/模型/档位；当前组合高亮（`RecentChoice.IsCurrent`）。
  `MainViewModel.cs:ResolveRecent` 在点击前按当前 `CatalogSnapshot` 预检引擎、模型相对键与具名档；
  不可用项保留并**禁用**（`RecentChoice.IsAvailable=false`），在最近列表下方 `RecentUnavailableText` 写一行原因
  （引擎已不在当前配置 / 模型已不在当前目录 / 参数档已不存在），具名档消失绝不回落默认档。
  `ApplyRecentCore` 切回前再次预检并检查 `CanSelectConfiguration`。

## 10. 排查清单

| 现象 | 查什么 |
|---|---|
| 控件被盖住 / 标题看不见 | XAML 声明顺序 / `Panel.ZIndex` 是否把日志区压在叠层之上；标题是否放在独立 Grid 行 |
| 底栏出现看不见字的按钮 | 是否误设了禁用态；保留 `_stopping` 重入标志即可，Arc 主题禁用态本身可读 |
| 日志清空后后开窗口也缺历史 | `ClearLog()` 是否误清 Hub；正确行为只推进本窗游标 |
| 关闭引擎磁盘日志后实时日志也停 | UI 是否被接到 sink 状态；`LineAdded` 必须始终更新 Hub/LogFeed |
| 日志设置保存后不生效 | 查 `SaveLoggingSettings` 是否失败；保存成功必须走 `ApplyLoggingSettings`，不能只等未订阅的 `LoggingSettingsChanged` |
| 运行中开启引擎日志没有新分段 | 当前是否仍 IsRunning/IsStarting，且 `_logFileRunId` 是当前会话；新分段必须复用 RunId |
| 导出内容突然只剩 2000 行 | 当前 RunId 没有磁盘分段，已回退到 UI 缓冲；先确认引擎磁盘日志开启且该次运行已落盘 |
| 状态栏显示「已关闭」但 `logs/` 有旧文件 | 关闭只停止后续写入，不删除历史；状态栏描述当前 sink，不代表目录为空 |
| 打开日志目录报路径不存在 | 当前实现不创建日志根目录，也没有回退；确认「日志 → 文件夹」配置，先启用任一日志并产生事件，或手动建目录 |
| 日志空态提示不显示 | 叠在 `ListBox` 上的空态 `TextBlock.IsVisible` 绑定是否正确；不要试图自绘（Avalonia 叠层用 Panel） |
| 高速日志时界面卡顿 | 是否仍在每条 `LineAdded` 里 `Dispatcher.UIThread.Post`；应只置脏标记并由 80ms `DispatcherTimer` 批量取 |
| 切过滤后行少了 / 清空后旧行又冒回来 | 是否从 `_displayStartSeq` 之后的 Hub 记录重建；清空边界是否只前进不后退 |
| 主窗指标条与监控页不一致 | 两处是否都读 `EngineOutputHub.Snapshot().Live` |
| 「下一条错误」跳过第一条错误 | 起点是否从**当前选区行**算起（第一行错误之前就已经在看它时，自然从下一条找） |
| 「最近」菜单全是灰的 | 那条记忆里的引擎是否还在 `config.json`、模型文件是否还在模型根下；菜单条目**故意置灰不隐藏** |
| 切回「最近」某一组后参数档不对 | 档名不在当前 `Model.Presets`（越界回默认档）或记档时还没选档 |
| 测速结果里引擎/模型列记错 | `BenchViewModel.RunId` 与 `ActiveRun.RunId` 是否一致；新运行是否触发 `BenchViewModel.cs:OnRunChanged`，主窗 `OnRunChanged` 是否先 `Dispose` 旧 VM |
| 切到测速/监控档没有内容 | 左侧栏档位与 `BenchVm` / `MonitorVm` 是否为 null；面板 `DataContext` 是否绑到这两个属性 |
| 左侧栏文字发黑 / 看不清 | `rail-tab` 的 `TextBlock` 与 `lucide|LucideIcon` 是否仍带显式 `Foreground` 样式（Arc 按钮 Foreground 跟变体走，深底上会压成近黑） |
| 左侧栏点了没反应 | `SwitchModeCommand` 的参数是否写成了档位显示名（必须 `prepare` / `run` / `bench` / `monitor` / `test`） |
| 监控页没在看时还在采样 | 是否漏了 `DetachView()`；附着计数归零必须停 1 秒表 |
| 摘要区预览命令与实际执行不一致 | 预览是否仍走 `BuildCurrentPlan()`（而不是另拼一份）；「确认启动」模态已删除，别再加回来 |
| 参数档下拉不出现 | 同目录档文件是否被上次 `CatalogSnapshot` 扫到；新建/删除后点「重新扫描」 |
| 选了参数档但命令没变 | `ReloadParam` 是否还在读 `_selModel.ParamPath`（应当读 `CurrentParamPath()`） |
| 摘要区没有显存预算那一行 | 快照里的 `SizeBytes` 是否为 -1（扫描时元信息失败并应有诊断）；`ProbeVram()` 是否返回 null —— 两者都只让这一行与 ToolTip 写「未知」，不拦启动 |
| 关窗后引擎还在跑 | 这是设计行为（缩到托盘）；查托盘菜单「退出」 |
| 托盘里「启动 / 停止模型」点不动 | 未运行且未选好引擎+模型时启动项置灰；启动中/运行中显示停止项，停止中置灰。查 `CanStart` / `CanStop` → `TrayCommandStateChanged` → `SetCommandState()` 的刷新链 |
| 托盘打开监控后主窗也被恢复 | `OnOpenMonitor` 只执行 `OpenMonitorWindowCommand`，不能先调用 `ShowFromTrayCore()`；主窗内页与托盘入口复用同一个开壳方法 |
| 主窗最小化后独立监控也消失 | 独立壳 `Owner` 必须为 0；不能对主窗调用 `Show(owner)`，退出仍由 `BeginDispose()` 显式关闭壳 |
| 主窗「打开网页对话」点不动 | 未运行、无 endpoint，或 `EngineCapabilities.WebUiEnabled=false`；托盘没有网页项 |
| 打开网页对话开错端口 / 连错服务 | 地址取 `ActiveRun.Plan.Endpoint` + `Capabilities.WebUiPath`，不能现读下拉 |
| 引擎崩了但缩托盘时没看到气泡 | 当前 Avalonia 实现没有原生气泡；通知在隐藏时排队，恢复主窗后回显。查看状态行/日志或从托盘恢复窗口 |
| 双击图标「没反应」 | 第二个实例唤回失败：`ShowFromTray` 是否仍可调用；后台唤醒是否走了 `Dispatcher.UIThread.Post`（不能直接碰控件） |
| 唤醒时报 `ObjectDisposedException` / `InvalidOperationException` | 窗口 `Closing` 后仍投递 UI；对投递做守卫并吞这两个异常（窗口销毁竞态） |
| 测试页空白 / 复制失败 | 导航参数是否仍为 `test`（`IsTestView` 才亮）；分区是否停在预期的「调参任务书 / 能力题集」；复制失败看 Arc Toast 的错误文案 —— 显示与复制必须共用 `LlmLauncher.App/Views/TestPanel.axaml.cs:PromptText` 的同一份填充结果，不要另拼一份；单题复制失败同样看 Toast，题面来自 `LocalModelTestBank` 的当前项，不要另拼 |

> AI生成
