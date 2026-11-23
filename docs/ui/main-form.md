# UI：主窗布局与事件

> 读者：要改主窗布局、加按钮、调交互行为的人。
> 覆盖源码：`LlmLauncher/1.窗体界面/MainForm.cs`、`LlmLauncher/1.窗体界面/MainForm.Designer.cs`、`LlmLauncher/Program.cs`
> 校对：4be94ab（对照 T6 增量复校：`ReloadParam()` 增加传参 `AllModelFormats()`（配置全部模型格式，供 ParamService 剔除裸位置路径）——「读取入口只有 ReloadParam」契约不变，本页描述仍准确，文字无需改）

## 0. 一句话

四个停靠面板拼成一屏：选引擎/模型 → 看参数卡 → 启动 → 流式日志。关窗缩到托盘，引擎继续跑。

## 1. 窗体属性

| 属性 | 值 |
|---|---|
| `Text` | 基础值 `"本地大模型启动器"`；**运行中追加 ` — <模型显示名>`**（`SetRunning()` → `UpdateTitle()`，见 §7） |
| `ClientSize` | `1020×720`（改造后：选择区 130 + 命令卡 212 + 底栏 56 = 398 固定高，余下给日志） |
| `MinimumSize` | `820×600` |
| `StartPosition` | `CenterScreen` |
| DPI 感知 | `PerMonitorV2`（`Program.cs` 的 `Application.SetHighDpiMode`） |
| 配色模式 | `Application.SetColorMode(SystemColorMode.Dark)`（`Program.cs`，.NET 10 全局深色开关） |

**深色模式**：`Program.cs` 在 `Application.EnableVisualStyles()` 之后调用，一次收干净原生浅色 ——
ComboBox 底 `#fdfdfd → #333333`、竖滚动条 `#f0f0f0 → #171717`、`EnvDialog` 这类未显式设色的对话框整窗自动变深色
（**故 `1.窗体界面/EnvDialog.cs` 零改动**）。

> **代价与解法**：系统会接管 `FlatStyle.Flat` 按钮的边框绘制 —— `FlatAppearance.BorderColor` 被静默忽略
> （边框像素恒为系统亮灰 `#9b9b9b`，StartBd / StopBd / BorderStrong 三个 token 一个都上不了屏），
> `MouseOverBackColor` 同样被接管。解法不是放弃描边：`1.窗体界面/ThemedButton.cs`（主窗/测速窗共用）
> 构造里 `BorderSize = 0` 让系统一条都不画，`OnPaint` 之后按 `Rim` 自绘 1px 边框（UI 评审 S3，
> 125% DPI PrintWindow 取像素实测）。`BackColor` / `ForeColor` 不受影响；悬停/按下仍由调用方改底色。

> **ComboBox 必须自绘**（UI 评审 S1）：深色模式接管原生绘制后，显式 `BackColor=Surface` 被静默忽略，
> 底色恒为系统 `#333333` —— 全屏唯一一块不属于这套皮肤的方块。主窗所有下拉框由 `MakeDarkCombo()` 创建：
> `OwnerDrawFixed` + `PaintComboItem` 自绘条目（框内与展开列表同一套色；用 `ComboBoxEdit` 位区分
> 「这一笔在框里」，只认 `Selected` 会让收起的下拉永远停在 hover 色）。系统只剩右侧 17px 箭头是原生的。

## 2. 四区结构

界面由 4 个停靠面板拼成（`1.窗体界面/MainForm.Designer.cs`）：

| 面板 | Dock | 高度 | 内容 |
|---|---|---|---|
| `SelectPanel` | `Top` | 130 | ① 引擎 + ② **模型卡片条**（原来 48 高、只放两个下拉） |
| `CmdPanel` | `Top` | 212 | ③ 参数卡 |
| `LogPanel` | `Fill` | 余下 | ④ 日志 |
| `BottomPanel` | `Bottom` | 56 | ④ 操作按钮 + 状态 |

**`Controls.Add` 是逆 z 序**：`LogPanel` → `BottomPanel` → `CmdPanel` → `SelectPanel`
（后加的在上层/更靠边）。`LogPanel` 内 `LogBox`（Fill）先加，`LogHead`（Top）后加，
最后加浮动 Label `LogHintLbl`（日志空态提示）并显式 `BringToFront()`。

> **布局铁律**：`Fill` 先加入 = z 序最前，会把后加的浮动 Label 整个盖住。区块标题必须用独立 `Top` 停靠条。
> **唯一例外**：`LogHintLbl` 是故意压在 `LogBox` 上的空态提示，靠 `BringToFront()` 抢到最上层；
> 它的 `BackColor` 必须是 `Well`（与日志井同色）而不是 `Transparent` —— 透明 Label 透出的是
> **父面板**的 `FormBg`，会在这块 Well 上露出一个异色方块。
>
> **不要用 `LogBox.Paint` 画空态**：`RichTextBox` 是原生控件，`Paint` 里画的内容会被原生重绘立刻擦掉。
> 空态提示只能叠独立 Label。

> **Tab 顺序**：`Controls.Add` 的加入顺序同时决定自动 `TabIndex` 编号，而这里**必须**逆 z 序加入，
> 于是自动编号恰好与视觉相反（Tab 从日志区起步、往上跳到底部按钮再到命令卡，最后才轮到最上面的
> 引擎/模型下拉）。所以四个面板与 `LogHead`/`LogBox` 都**显式**指定 `TabIndex` 对齐视觉自上而下。
> 新增面板/控件时别依赖自动编号。

## 3. 控件清单

| 区 | 控件 | 类型 | 说明 |
|---|---|---|---|
| ① 引擎 | `RefreshBtn` | Button | 重新扫描（下拉行右端）：重读 `config.json` → 引擎 → 模型；**并保留原引擎/模型选择** |
| ① | `EngineLbl` `EngineCb` | Label + ComboBox | 引擎下拉；由 `MakeDarkCombo()` 创建（自绘条目，见 §1）；顺序 = `EngineService.GetEngines` 的返回顺序（按引擎名排序，稳定可预期） |
| ② 模型 | `ModelCards` | **`ModelCardStrip`**（`MainForm.cs` 里的嵌套 `Panel`） | **模型卡片条**（替换原模型下拉）：只列**当前引擎格式**的模型，一张卡一个模型，卡上直接写 显示名 / 格式徽章 / 大小 / 参数档数。见 §3.1 |
| ③ 参数 | `CmdTitleLbl` | Label | 参数卡标题（「所见即所执行」） |
| ③ | `ParamBox` | RichTextBox | 参数卡（只读）：来源 `.txt` / 规范化后 token / 路径重写 / 警告；无 `.txt` 时写明「用默认参数」并列出。**满宽**（`Location.X = 0`，与 `LogBox` 共用左右基准）；正文左内边距靠 `SelectionIndent` 给，**不要靠右移控件**（见 §4） |
| ③ | `CopyBtn` `OpenParamBtn` | Button | 复制命令 / 用系统默认程序打开同名 `.txt`（无参数文件时给「打开所在文件夹」出路） |
| ③ | `PresetLbl` `PresetCb` | Label + ComboBox | **参数档**选择（标题行、「启动命令」右侧）：`默认` = 模型同名 `.txt`，其余 = 同目录 `模型名.档名.txt`。**没有预设档时两者都隐藏**（不常驻只有一个选项的下拉）。只决定「读哪一份」，参数文件仍然只读，见 [`../reference/params.md`](../reference/params.md) §1.1 |
| ③ | `RecentBtn` | Button | **最近使用**（「最近」按钮，标题行 `PresetCb` 右侧、左锚，**常显**）：点开现建菜单，列最近 5 组「引擎 + 模型 + 参数档」，一键切回。只在启动成功后记账（`RememberRecent`）；引擎已不在配置 / 模型文件已不在的条目**置灰而非隐藏**（要让用户知道那条为什么点了没反应）。见 §9 |
| ③ | `EnvBtn` | Button | 编辑**当前模型的环境变量**（写回 `config.json`「模型」节点，启动时注入） |
| ③ | `ConfigBtn` | Button | 用 `explorer /select` 定位 `config.json`（缺配置/加引擎时的常驻出路） |
| ④ 操作 | `LogTitleLbl` `LogFindBox` `LogDirBtn` `ExportBtn` `ClearLogBtn` | Label + TextBox + Button | 日志标题 + 查找框 + 日志目录 / 导出 / 清空（`ClearLog()` 同时归零行计数器并恢复 `LogHintLbl`） |
| ④ | `MetricsBar` + `MTpsK` `MTpsV` `MPfK` `MPfV` `MDraftK` `MDraftV` | Panel + Label ×6 | **运行指标条**（日志标题行**下方**、日志井**上方**，高 34）：解码 / prefill / draft 命中 三组「小字标签 + 大字读数」。读数**每秒**从主窗自己的 `LiveGenParser` 快照取，未运行或没有新鲜读数一律 `—`。见 §3.2 |
| ④ | `LogFilterCb` `ErrNavBtn` | ComboBox + Button | 日志**等级过滤**（全部等级 / 警告+错误 / 仅错误）+ **跳到下一条错误**（到底回绕）。过滤只决定「显示哪些行」，**不清空缓冲**；切过滤按缓冲整体重画，所以缓冲行号与可见行号分开记账（`_logLines` / `_logView`），`ClearLog()` 两处一起清。见 §6.2 |
| ④ | `LogHintLbl` | Label | 日志空态提示（「还没启动引擎 —— 点「启动服务」后日志会实时显示在这里」）：压在 `LogBox` 上的浮动 Label，首行日志到达时隐藏、`ClearLog()` 时恢复。措辞遵守**空态统一口径**（见 §3.1 末条）。见 §2 的 z 序与 `Paint` 说明 |
| ④ | `LogBox` | RichTextBox | 流式日志（`ReadOnly = true`、`WordWrap = false`、`DetectUrls = false`、**`HideSelection = false`**）；**按行批量裁切封顶 2000 行**（裁切后按缓冲整体重画，见 §6.2）。与 `ParamBox` 同为满宽井，正文左内边距靠 `SelectionIndent` 逐行给（见 `OnLogLine`），**不要靠右移控件** |
| ④ | `StatusDot` `StatusLbl` | Label | 状态点 + 状态/配置/引擎警告汇总。**有配置警告时状态行可点**（手型光标）→ `ShowConfigWarnings()` 弹窗列全文（与状态行 ToolTip 同一份 `_cfgWarnText`，只写一处）——状态行被 `AutoEllipsis` 截断，光挂 ToolTip 不悬停就看不到全貌 |
| ④ | `StartBtn` `StopBtn` `BenchBtn` `MonitorBtn` `WebBtn` | **ThemedButton**（`Button` 子类，自绘 `Rim` 描边，见 §1） | 启动 / 停止 / 测速 / 监控 / 网页对话 |
| 托盘 | `_trayIcon` `_trayToggle` `_trayWeb` `_trayExit` | NotifyIcon + ToolStripMenuItem ×3 | **代码里创建**（不在 Designer）；普通关窗弹三选一（最小化/退出/取消，见 §7.1）；菜单项见 §7.2（`_trayToggle` = 动态的「启动模型 / 停止模型」，`_trayWeb` = 动态的「打开网页对话」） |
| 测速窗 | `_benchForm` | BenchForm | 非模态独立窗（单实例；**引擎重启后重建**） |
| 监控窗 | `_monitorForm` | MonitorForm | 非模态独立窗（单实例；**不依赖服务**） |

底栏按钮顺序（右起）：`StartBtn` 110 / `StopBtn` 76 / `MonitorBtn` 70 / `BenchBtn` 70 / `WebBtn` 96，
`StatusLbl` 占余下宽度。**「网页对话」在最左**：它对应的是已跑起来的服务，与「测速」同属运行期功能，
排在启停之后、离状态行最近的一档，不与启动前的选择动作混在一起。
**启动与停止互斥**（测速、网页对话：服务未运行时灰字，点击被拦；**监控不依赖服务**，始终可点）。

### 3.1 模型卡片条（`ModelCardStrip`）

原来是一个 `ComboBox`：不点开只看得到名字。而「选哪个模型」是整屏风险最高的决定（选错 = 显存爆或跑不起来），
格式 / 大小 / 有几个参数档恰恰是**点之前**就得看见的三件事。所以换成横向卡片条。

| 项 | 值 |
|---|---|
| 卡片尺寸 | 236×72，间距 8 —— 尺寸**按 96 DPI 写** |
| 缩放 | 绘制与命中判定一律过 `Px(v) = round(v × DeviceDpi / 96)`。`AutoScaleMode.Dpi` 只缩控件外框，**不会缩自绘内容**；少了 `Px` 就是字变大卡不变大、字被裁 |
| 卡上内容 | 标题 = **模型文件名**（`Path.GetFileNameWithoutExtension`）；副标题 = **相对模型目录的子目录**（模型就在模型目录根下时不写 —— 标题已经是文件名，再写一遍是小字浪费；有子目录才写，用来区分不同子目录下的同名模型）；底行 = 格式徽章 + 大小 + `N 档参数`／「仅默认档」 |
| 为什么标题不用 `Model.Display` | 真实仓库里模型都在子目录（`models\Qwen3.8-27B\kvmem_ninfer\xxx.ninfer`）：用相对路径当标题既跟副标题重复，又会被卡片宽度从**右边**截断 —— 几张同目录模型的前缀一模一样，区分全在被截掉那段（实测三张卡只剩 `Qwen3.8-27B/kvmem_ninfer/…`）。文件名 + 子目录合起来仍然唯一，全路径在 ToolTip 里 |
| 空态 | `EmptyText`：未选引擎写「还没选择引擎 —— 用上面「引擎」下拉挑一个」，选了引擎但一个模型都没有写「该引擎下没有 *.<格式> 模型 —— 放进模型目录后点右上角「重新扫描」」；此时整条 `Enabled = false` |
| 空态统一口径 | **「为什么空 —— 怎么办」一句写全**，`DimC` 一档色，与 `LogHintLbl`、参数井 `ParamEmptyHint`、监控瓷砖的小字行同一句读法。只写「为什么」（如旧的「先选择引擎」）或只写「怎么办」都算不合口径 |
| 交互 | 点选 / `←``→`·`Home`·`End` / 横向滚轮 / 悬停 ToolTip（全路径 + 档数说明）；选中卡 = 绿边 + 左侧 3px 绿条。**焦点可见**（UI 评审 S2，WCAG 2.4.7）：整条是 `TabStop`，Tab 进入时在「当前卡」外侧 2px 画 1px 近白焦点圈（`DrawFocusRing`，圈套在卡片内侧会和已有边框/绿条糊成一团）；无选中时焦点圈落第一张，与 `→` 键从 -1 起跳的口径一致。`AccessibleName=「模型列表」`+`AccessibleRole=List` —— 自绘控件对屏幕阅读器完全不透明，不设就只能报「面板」 |

**索引即模型索引**：卡片按 `_models` 同序生成，`SelectedIndex` 直接当 `_models` 下标用（`OnModelChanged` 只有这一条映射）。
所以卡片列表一变（换引擎、重新扫描）就整批重给：`SetCards(cards)` 一律**全不选**（旧下标对新列表没有意义）；
`RestoreSelection` 把「上次选的模型」换算成下标再给回去，与手工点一次卡走同一条路径。

**`SelectedIndex` setter 同值短路**：`RefreshAll()` 会用同样的下标重给一遍卡片，不短路就会连带白读一次参数文件。

> **Designer 序列化**：`SelectedIndex` / `EmptyText` 是运行期状态、不是设计期属性，必须标
> `[DesignerSerializationVisibility(Hidden)]` —— 否则 WinForms 分析器按「公开可写属性」检查时报 `WFO1000`，**编译直接失败**。

### 3.2 运行指标条（`MetricsBar`）

日志标题行**下面**一条 34 高的条，三组读数：**解码**（tok/s）、**prefill**（tok/s）、**draft 命中**（%）。
数据源是主窗**自己**的一份 `LiveGenParser`（不是监控窗那份），由 `OnLogLine` 在**日志落盘之后**顺带 `Feed` ——
于是指标条与监控窗/测速窗吃的是同一族正则，判据只有一份（见 [`../modules/monitor.md`](../modules/monitor.md) §2）。

- **每秒刷一次**（`_metricsTimer`，1s）：锁内取一次快照 → 写 label 文本；文本与上次相同就直接返回（`SetMetric` 短路）。
- **没有实时读数一律写 `—`**：`_launch.IsRunning` 为假、新鲜度不是 `Live`、**或者这条读数已经超过 6 秒没更新**
  （`MetricStaleAfter`），三者占一个就写 `—` 转暗色；全通过才写 `{v:0.0} tok/s` / `{v:0} %` 转绿。
  **绝不把上一趟的值留在屏幕上冒充实时** —— 新鲜度只说明「最后是从哪种行读到的」（实时行 / 请求末行），
  **不说明「多久以前」**：生成一停，tok/s 几秒后照样是 `Live` 但早已过期。窗口取 6s，与监控窗的 `StaleAfter` 同口径。
  draft 与 prefill 同一行到达，共用 `PrefillAt`（解析器只有这一个时刻）。
- **换引擎 / 每次启动都重置解析器**：`new LiveGenParser(IsLlamaFamily)` —— 不重置就是拿上一族的解析器去读新引擎的行。
- **线程**：跨线程只有两个入口 —— `OnLogLine`（后台线程）喂行、UI 线程读快照，两边走同一把 `_liveGate` 锁；
  **替换解析器实例也在锁里**。

## 4. 参数卡（`UpdateParamCard`）

**读取入口只有 `ReloadParam()` 一个**：读生效的参数文件 + 刷参数卡。选中模型、点「启动」前、
点「复制」前各调一次。读哪一份由 `CurrentParamPath()` 决定：选了预设档 → 那个档文件；
否则 → 模型同名 `.txt`。档文件在选完之后被删掉时退回同名 `.txt`（`File.Exists` 守卫）。

**换模型 = 换一整套档位**：`OnModelChanged` 里先 `FillPresets()` 再 `ReloadParam()`。
档位选择按模型路径记在 `_presetPick` 里（仅本次会话，不落 `ui-state.json`）——
切回来还是上次那档，重启后回默认档。

> 为什么启动前要重读：在记事本里改完 `.txt` 直接点「启动」是最常见的用法，**不会重选模型**。
> 若只在选中模型时读一次，改完的参数既不会进确认框、也不会进真正执行的命令 ——
> 「看到的 = 执行的」在那一刻就不成立。复制命令同理（复制的必须是将要执行的那条）。

> **参数井空态**：未选齐「引擎 + 模型」时由 `ShowParamEmpty()` 写一句固定提示
> （const `ParamEmptyHint`，`DimC` 一档色，口径见 §3.1 末条），替代此前三个分支各自 `ParamBox.Clear()` ——
> 空框和不合口径的旧文案是两回事。写完 `Select(0, 0)`：只读框的插入点也要收进左上角，
> 不然空态提示正中间杵着一条系统光标。

**「将执行」放首屏第一行** —— 它是点「启动服务」前唯一必须核对的一行，
否则会被下面的参数明细挤出 168px 框的可视区。
该行加粗提亮（`CmdLineFont` + `TextC`），与下面的元数据拉开层次。

内容顺序：
1. `将执行: {LaunchPlan.DisplayCommand}` —— 运行中且选中模型 ≠ 运行中模型时，追加
   `（重启后生效，当前运行的是另一个模型）`（**下拉运行期不禁用**）。
2. 模型 `Display` / 大小（`SizeText` 非空才写；**1 MB 以下按 KB** —— 与卡片条同一口径，见 §3.1）/ 文件绝对路径。
3. 有同名 `.txt` → `参数文件: {路径}` + 规范化后 token（**空格连接**，不逐 token 换行 ——
   参数文件一行可能含多个 token，拆行会平白多出几十行）+ 已重写路径；
   否则 → `（无同名 .txt → 启动时使用引擎默认参数）` + 默认参数。
4. 环境变量（`GetModelEnv`，与启动时注入的是**同一份**）。
5. 警告（**无条件渲染** —— 读失败时 `SourceFile` 清空但 `Warnings` 有内容）。

**参数串三色**（`ColorArgs`）：那行 token 串按类型染色 —— **开关**（`-` 开头且第二个字符是字母或又一个 `-`）蓝、
**路径**（含 `\` `/` 或 `X:`）绿、其余（数值 / 枚举）正文色。`-1` 这类负数**不是**开关。
染色起点必须定在 `参数文件:` **之后**：首行「将执行」预览里带着同一串 token，
按整篇查找会把上面那段元信息行也一起染了（已踩过）。

## 5. 事件

### 5.1 启动（`OnStartClick`）
1. 未选引擎或模型 → 提示返回。
2. **`ReloadParam()`** —— 重读 `.txt`，让确认框与真正执行的命令都用改后的参数（见 §4）。
3. 拼确认框内容：`LaunchPlan.DisplayCommand` + `Environment` + **参数来源**（`ParamSourceFile` 或「无同名 .txt → 引擎默认参数」）
   + **显存预检** + **端口占用警告**。
4. 确认后：`ClearLog()` → `_logFile.Begin(...)` → 状态转「正在启动…」（黄）。
5. `_launch.Start(plan, ...)`：
   - 成功 → `_benchRunGen = RunId`（旧测速窗口径作废）→ **定格 `_benchSnapshot`** → 状态「运行中」（绿）
     → `ProbeReadyAsync`（若解析出 host/port）→ **`RememberRecent()`**（把这一组引擎+模型+参数档记进「最近」，见 §9）。
   - 失败 → 状态点转红（**不回落成「已停止」的灰**）+ 弹错误框。

**测速口径定格在启动这一瞬**：`_benchSnapshot = (IsLlamaFamily, EngineDisplay, ModelDisplay, Host, Port, ApiKey)`，
此后用户改下拉不再影响已跑起来的服务，测速窗与 CSV 记录的永远是真正被启动的那个组合。
首字段是 `Engine.IsLlamaFamily`（**唯一**引擎族判据），不是引擎名或格式名 —— 见 [`../modules/discovery.md`](../modules/discovery.md)。

> `FindHostPort` **只认参数里的 `--host` / `--port`**；`.txt` 没写就退化成「不可测速」
> （引擎自身默认端口不猜）。`FindApiKey` 取最后一次 `--api-key` 的逗号首段。
> 这三个（含 `IsPortFree` / `FindFreePort` / `OccupierOf`）都是**静态纯函数**，住在
> `LlmLauncher/3.功能实现/3.启动与日志/LaunchProbe.cs:FindHostPort` 等，不占 `MainForm` 行数。

**端口占用预检**（`IsPortFree`）：`TcpListener{ExclusiveAddressUse=true}` 做一次 try-listen 再立刻释放，
不干扰真正要 bind 的子进程（时序上先于 `Start`）。**占用时给出可执行动作**，而不是只把结论写进确认框
让用户自己从引擎日志的 bind 失败里反推（端口撞车时引擎毫秒级即 `couldn't bind HTTP server socket` 退出）：

1. `FindFreePort(host, port)` 从 `port+1` 起试到 `+50`，找到一个**确实空闲**的端口（找不到返回 null）。
2. `OccupierOf(port)` 用系统自带 `netstat -ano -p TCP` 解析出占用者「进程名 (PID N)」，失败静默返回 null。
   **状态在第 4 列、PID 在第 5 列** —— 不能拿行尾判状态（行尾是 PID）。
3. 弹「端口被占用（谁占着）→ 是否改用空闲端口 N 启动？」，**是** → 用 `portOverride` 重建整份
   `LaunchPlan`；**否** → 仍按原端口启动（用户可能故意要先起来）。
   只改这一次，**不写回 `.txt`**（参数文件只读）。

**显存预检**（`VramBudgetNote` → `SystemSampler.ProbeVram()`）：确认框里一行
`显存预检：模型 12.40 GB ｜ 显存 14.74 GB 余 / 15.93 GB 共 — <结论>`。
比的是**权重文件大小**与当前显存余量，三种结论：权重放得下（附「不含 KV 缓存与计算缓冲」）、
超出余量多半要分层 offload、比整张卡还大必须 offload。
**只提示不拦截**：KV 缓存与计算缓冲没有可靠的本地估算来源（层数/头数/GQA 在引擎里，参数文件也不保证写全），
所以措辞只说权重；读不到显卡（`ProbeVram()` 返回 null）时这一行整段消失，绝不挡住启动。
探测是**同步一次性**的（自开自关一个只含 GPU 的 LHM `Computer`，实测约 250 ms），
放在「确认启动」这个本来就停下来的路口 —— 别挪到高频路径上。最多 30×1s TCP 连接，**只改状态行、探活失败不算启动失败**
（两个引擎的健康端点未实测，进程可能只是还在加载权重）。代数比对保证期间又启动了一代/已停止时，
晚到的结论直接丢弃。

### 5.2 停止（`OnStopClick`）
**防连点不用 `StopBtn.Enabled = false`**：WinForms 给禁用的 Flat 按钮画的是近黑文字
（实测 `#070a0c` 压在 `#171b22` 上 ≈1.1:1），底栏会出现一个只有红框、看不见字的空按钮。
改用 `_stopping` 重入标志，让「停止」始终以 `#f85149` 可读（5.2:1）；未运行时点击是 no-op。
`StopAsync()` 在后台执行 taskkill/Kill 和有界等待。成功才显示「已停止」；失败保留进程、红点，
并把错误显示给用户，允许再次停止。

**停止后的状态灯**（`OnEngineExited(long runId, int code, bool userRequested)`）：先校验 `runId` 仍是当前
`_benchRunGen`，旧会话退出直接丢弃。引擎被 taskkill 杀掉时退出代码
同样是 **1**，所以「主动停止」**不能**靠 `code != 0` 判定 —— 否则每次按「停止」都以红点 + 失败文案收场。
判据是 `failed = !userRequested && code != 0`：主动停止 → 灰点 +「已停止（用户请求）」；
引擎自己非 0 退出 → 红点 +「引擎异常退出（代码 N），详见日志」；自己以 0 退出 → 灰点。

### 5.3 测速（`OnBenchClick`）
1. 服务未运行 → 提示；`_benchSnapshot == null` → 提示「启动参数里没有 --host/--port」。
2. 已有窗且 `_benchFormGen == _benchRunGen` → 只置前。
3. **代数不一致 → `CloseForRecreate()` 关旧开新**：引擎重启过则旧窗固化的 host/port/模型显示名/KV 池全部过期
   （端口没变时能跑但 CSV 里引擎/模型列记错，端口变了直接连错服务）。
4. `new BenchForm(...)` 传入 `LogBox.Lines` 启动期日志快照（含 capacity 行，用于解析 KV 池容量）。

### 5.4 监控（`OnMonitorClick`）
非模态单实例；**不加 `IsRunning` 前置判据**。详见 [`../modules/monitor.md`](../modules/monitor.md)。

### 5.5 网页对话（`OnWebClick`）
用系统默认浏览器打开**引擎自带的 WebUI**（`Process.Start` + `UseShellExecute = true`，
与「打开参数文件」同一套做法）。地址 = `LlmLauncher/3.功能实现/3.启动与日志/LaunchProbe.cs:WebUiUrl`
给出的 `http://{host}:{port}/`：

- 5 个引擎的 WebUI 都挂在 `GET /`，无需额外 flag —— llama.cpp 的 `--webui` 默认 enabled，
  NInfer 不传 `--no-webui` 即内嵌提供（两个 `--help` 均有明文，实测 `GET /` 返回 200 HTML）。
- **host/port 取启动快照 `_benchSnapshot`**，与测速同源，不现读下拉（见 §5.1 的口径定格）。
- **地址里不带 `--api-key`**：实测带 `--api-key 1111` 启动时 `GET /` 仍返回 200，只有
  `/v1/*` 需要 `Authorization: Bearer`；把 key 写进地址栏等于留在浏览器历史里，不做。
- 服务未运行 / 快照为 null → 状态行提示并返回，不开浏览器。
- **不判服务是否已就绪**：探活只是状态行的提示（§5.1），进程可能还在加载权重，
  此时浏览器报连不上、刷新即可 —— 不为此多存一份就绪状态。

`WebUiUrl` 对 `0.0.0.0` / `::` 回退成 `127.0.0.1`（监听全部网卡不等于浏览器连得上），
IPv6 字面量加方括号（`http://[::1]:8080/`）。

### 5.6 其他
- **打开参数文件**：分两种情况。
  - **配置类引擎**（`Engine.ModelIsConfigFile`，即 `模型参数 == --config`，如 strata）：模型文件**本身**就是
    参数文件（引擎参数在它的 `args` 里），直接打开它，不提示「无同名 .txt」、不给新建框。
  - **其余引擎**：无同名 `.txt` 时提示并给「打开所在文件夹」（光给路径没用，用户得自己一层层点进去）；
    有则打开同名 `.txt`。
  - **两者都走系统默认程序**（`UseShellExecute = true`），**不点名任何编辑器**：扩展名没有关联时
    由 Windows 弹「你要如何打开这个文件？」让用户自己选（用户明确要求如此，不要替他决定用什么软件）。
    本机 `.strata` / `.json` 已由用户关联到 Notepad++（`HKCU\...\FileExts\.strata\UserChoice`）。
- **打开 config**：`explorer /select,"{ConfigPath}"` 一次调用就够（会打开目录并高亮文件）。
- **清空日志**：`ClearLog()` 必须**同时归零行计数器**，否则下一次裁切会按过期的行号算错位置。
- **复制命令**：`Clipboard.SetText(LaunchPlan.DisplayCommand)` + 按钮文案变「已复制 ✓」，
  `_copyTimer.Stop()` + `Start()` 重置倒数（重复点击 = 重新计时）。

## 6. 日志流（`OnLogLine`）

1. `_logFile.Write(line)` —— **先落盘**，UI 只是副本。
2. `Ui(() => ...)` 切回主线程：按内容分级着色（`LogClassify.Classify`）→ `AppendText`。
   同一步顺带 `if (_kvCapacity == null) _kvCapacity = BenchmarkService.ParseKvCapacity(new[] { line });`
   —— KV 池容量**边收边解析**并常驻，测速窗直接读这个值（见 [`aux-forms.md`](aux-forms.md) §2）。
   从 `LogBox.Lines` 快照里回头找是不行的：capacity 行会被 2000 行裁切或「清空」冲掉。
3. **按行批量裁切**：`RichTextBox` 没有内建行数上限。先把行存进**缓冲**（`_logLines`：行文本 + 颜色），
   超过 `MaxUiLogLines`（2000）时一次删掉最旧的 `LogTrimChunk` 行，摊还到每行只承担 `1/LogTrimChunk` 次原生删除，
   再调 `RebuildLog()` 按缓冲重画（有了等级过滤后，可见行号与缓冲行号不再一一对应，**必须**能整体重画）。
   > 原来的「逐行 `SelectedText = ""` 裁切」已废弃：那是按**可见行**删，过滤开着时删的是错的行。
   > **别用「取全文 `Split` + `Join` 重建」**：每来一行就重建全文是 O(n²)（2000 行时每行约 200KB 字符串）。
4. **删除期间临时摘掉 `ReadOnly`**：`ReadOnly` 的 `RichTextBox` 会**吞掉** `SelectedText = ""`
   （实测置空无效，反而写入非空内容会生效），删完立刻恢复。

着色逻辑**只有一份**，在 `LlmLauncher/3.功能实现/3.启动与日志/LogClassify.cs:Classify`，
主窗与测速窗共用（两份各自维护必然分叉：一份缺单字母级别与 ` ready` 前导空格判据）。分两级：

1. **引擎级别标记优先**：行首 40 字符内扫「空格 + 单字母 + 空格 + 小写子系统名」，
   `E` → 红、`W` → 黄。llama.cpp 在时间戳后打的就是这种单字母级别（`E srv` / `W common`），
   纯关键词表**匹配不到**它。
2. **关键词**：含「错误/失败/error/exception」→ 红；「警告/warn/⚠/取消」→ 黄；
   「就绪/完成/` ready`/结束/复用生效」→ 绿；其余灰。

> `ready` 必须带**前导空格**：`engine ready` / `weights ready` 才是就绪，
> 而 `decode-ready` 是每 5 秒一次的心跳，不带前导空格会把心跳整片着成绿。

### 6.1 查找 / 导出 / 日志目录 / 快捷键

- **查找**（`LogFindBox` + `FindNextLog`）：回车或 F3 从**当前选区末尾**往下找下一个，到底**回绕**到开头；
  未命中只在状态栏提示。用 `RichTextBox.Find` 原生查找，不自己遍历文本。
  `LogBox.HideSelection = false` 是必需的 —— 命中时焦点还在查找框里，默认 `true` 会把高亮藏掉。
- **导出**（`OnExportClick`）：`SaveFileDialog` 存 `LogBox.Text`（UTF-8 无 BOM），默认文件名带时间戳、
  默认目录 `logs/`。日志为空时早退，不弹对话框。
- **日志目录**（`OnOpenLogsClick`）：打开 `logs/`；**还没启动过时目录不存在**，此时退到程序根目录，
  而不是弹「目录不存在」把人堵死（与「打开配置」同一处理）。
- **快捷键**（`KeyPreview = true` + `OnMainKeyDown`）：`Ctrl+F` 聚焦查找框并全选，`F3` 找下一个 ——
  焦点在**任意控件**上都生效（否则焦点落进日志正文时快捷键就失灵了）。查找框内回车等同于 F3。
- ⚠ **导出的是 UI 缓冲，不是完整历史**：`LogBox` 封顶 2000 行、且「清空」一键即清，
  还混有 `[cmd]`/`[日志]` 这类界面行；`logs/` 下轮转保留的 10 个 `engine-*.log` 才是历次启动的完整副本。
  要完整历史走「日志目录」。

### 6.2 等级过滤与跳错误

- **过滤**（`LogFilterCb` → `PassFilter(Color)`）：三档 —— 全部等级 / 警告+错误 / 仅错误。
  判据是 `LogClassify.Classify` 算出的**颜色**，不是再匹配一遍关键词：着色逻辑仍然只有一份（§6）。
- **切过滤 = 整体重画**（`RebuildLog()`）：`LogBox.Clear()` 后按 `_logLines` 逐行重画，颜色与左内边距
  由 `AppendRendered` 重给（`SelectionColor` + `SelectionIndent`，与首画同一段代码，不复制一份绘制路径）。
  `_logView` 记「第几可见行 = 缓冲第几行」，`_logLineCount` 取 `_logView.Count`。
- **过滤不清空缓冲**：切回「全部等级」时被藏起来的行原样回来。所以 `ClearLog()` 必须**同时清 `_logLines` 与 `_logView`**，
  否则清空后切一次过滤，旧行会从缓冲里冒回来。
- **跳下一条错误**（`ErrNavBtn` → `OnLogErrClick`）：从当前选区所在行的下一行往下找第一条颜色 == `LogClassify.Err` 的行，
  **到底回绕**；命中后选中整行（`GetFirstCharIndexFromLine`）并 `ScrollToCaret`，状态行写行号与前 60 字。
  找不到（日志里一条错误都没有）只在状态行说明，不动选区。

## 7. 托盘（`SetupTray`）

代码里创建 `NotifyIcon`（不在 Designer）：`Text = BaseTitle`（`"本地大模型启动器"`）、`Icon = Icon ?? SystemIcons.Application`。
双击图标 = 显示主窗口。菜单结构见 §7.2。

**运行中托盘提示与标题栏同步显示模型名**（`UpdateTitle()`）：运行期两个下拉不禁用，改选后界面各处
说的都是「下次启动」；标题若只写固定文案，切走窗口或缩进托盘后就认不出跑的是哪个模型。
模型名取自 `_runningModelDisplay`（**独立字段**，不用 `_benchSnapshot` —— 参数文件没写 `--host/--port`
时后者恒为 null 但引擎照跑）。进程退出时随 `OnEngineExited` 清空，标题回落基础值。
**普通关窗 = 缩小到托盘，引擎继续运行**；只有托盘菜单「退出」才真退出。

### 7.1 关窗确认框（`OnFormClosing`）

点右上角 × 时弹 `TaskDialog`（**不是 `MessageBox`** —— 后者的按钮文本固定为「是/否/取消」，
跟三个动作对不上，这正是「信息不太明确」的来源），三个按钮文本即动作：

| 按钮 | 结果 |
|---|---|
| 最小化 | `e.Cancel = true` + `Hide()`，缩进托盘，引擎继续跑 |
| 退出 | 继续往下走真退出流程（引擎在跑则再问一次，见下） |
| 取消 | `e.Cancel = true`，什么都不做 |

> **ESC / 右上角 × 的坑**：`TaskDialogPage` **没有** `CancelButton` 属性，取消语义由 `AllowCancel = true` 接管，
> 而它返回的是**静态** `TaskDialogButton.Cancel`（Text 恒为英文 `Cancel`），**不是**我们自己 new 的「取消」按钮。
> 所以判定必须写成 `r == btnNone || r == TaskDialogButton.Cancel`，漏掉后者会让 ESC 静默无响应。
引擎仍在运行时点「退出」会再弹一次 `MessageBox`（`YesNo`）确认强制停止。确认后先 `e.Cancel = true`，
禁用主窗并在后台 `await StopAsync()`；成功才真正 `Close()`，失败则恢复窗口并显示错误。

`ShowBalloon(title, body, icon = Info)`：借用托盘图标弹气泡（5000ms），供测速窗的 `Notify` 事件与
本窗的状态播报用；托盘被关了（真退出路径）就跳过。

### 7.2 托盘菜单

| 项 | 行为 |
|---|---|
| 性能监控 | 直接开监控窗（复用 `OnMonitorClick`），**不**先把主窗拉出来 |
| 启动模型 / 停止模型 | **动态项**（`_trayToggle`）：文字与可用性由 `SetRunning()` 刷新 |
| 打开网页对话 | **动态项**（`_trayWeb`）：复用 `OnWebClick`；`Enabled = busy && _benchSnapshot != null` |
| 打开日志目录 | 复用 `OnOpenLogsClick`（`logs/` 不存在则退程序根目录） |
| 打开 config.json | 复用 `OnOpenConfigClick`（`explorer /select`） |
| 显示主窗口 | `ShowFromTray()` |
| 退出 | `ExitFromTray()`（`_trayExit = true` → 真退出） |

「性能监控」**不需要**先 `ShowFromTray()`：主窗 `Hide()` 或最小化时，子窗
`Show(owner)` 仍可见且在前台（见下表），所以从托盘开面板不会把主窗一起弹出来。

| 主窗状态 | 子窗 `Show(owner)` | 结果 |
|---|---|---|
| `Hide()` | 不 `Activate()` | 可见、在前台 |
| 最小化 | `+ Activate()` | 可见、在前台 |
| `Hide()` 时弹 `MessageBox.Show(owner, …)` | — | 可见、在前台（所以从托盘启动的「确认启动」框不会弹到看不见的地方） |

动态项可用性 = `busy || (_selEngine != null && _selModel != null)`，即**运行中才能停、选好引擎+模型才能启**；
未选好时 `Enabled = false`（`ToolStripMenuItem` 的禁用态是灰字、读得出，不像 Flat 按钮那样近乎全黑，
所以这里可以放心用 `Enabled`）。运行中一律可点（点下去走 `OnStopClick`）。

「打开网页对话」是第二个动态项，判据比启停更严：`Enabled = busy && _benchSnapshot != null` ——
它只对应**正在跑的服务**，没在跑或不知道 host/port 时置灰。托盘必须自己置灰、不能像底栏那样
靠 `OnWebClick` 的守卫把原因写进状态行（主窗缩进托盘时那行字根本看不见）。

**气泡只在主窗看不见时才发**（`MainWindowOutOfSight` = `!Visible || WindowState == Minimized`）——
主窗开着时状态行与日志就在眼前，再弹气泡是噪音。三个播报点：

| 时机 | 气泡 | 备注 |
|---|---|---|
| 启动成功 | 「已启动 · 正在加载…」 | 从托盘启动时确认框点完就没了，这是唯一反馈 |
| 服务就绪（`ProbeReadyAsync`） | 「服务已就绪 · host:port 已可连接」 | 是上一条的收尾 |
| 停止完成（`OnStopClick`） | 「已停止 · 显存已释放」 | |
| 引擎自行退出（`OnEngineExited`，非用户请求） | 「引擎异常退出 · 退出代码 N」（`ToolTipIcon.Error`） | 缩托盘时没有别的反馈；用户主动停的那次不报，避免与上一条重复 |

## 8. 单实例保护（`Program.cs`）

`Program.cs` 在 `Application.Run` 之前建两个 `Local\` 命名内核对象：
`Mutex("…SingleInstance." + id)` 判首个实例，`EventWaitHandle("…Activate." + id)` 用来叫醒它。
`id` = exe 路径（小写）的 SHA256 前 16 位十六进制 —— **同一个 exe 只许跑一个**，
仓库里另建一份副本（各自的 `config.json`、指向不同引擎/端口）互不影响。

| 情况 | 行为 |
|---|---|
| 首个实例 | `isFirst = true` → 起后台线程 `activate.WaitOne()` → `form.BeginInvoke(ShowFromTray)`，然后 `Application.Run` |
| 第二个实例 | `activate.Set()` 后**立即 return（退出码 0）**，不弹「已有实例」提示 —— 双击图标想要的就是把窗口拿出来 |

被唤醒的实例若主窗缩在托盘或最小化，`ShowFromTray()`（`public`，见 §7）负责 `Show` + `Normal` + `Activate`。
`form.IsHandleCreated` 为假 = 自己还在启动中，这次唤醒丢弃即可。

> **调用顺序铁律**：`SetCompatibleTextRenderingDefault(false)` 必须在 `SetColorMode(Dark)` **之前**。
> 顺序反过来时第二个实例会在 `SetCompatibleTextRenderingDefault` 抛 `InvalidOperationException`
> （「只能在创建第一个 IWin32Window 之前调用」）并带 `0xE0434352` 退出 —— 只有第二个实例复现，单实例启动正常。

### 8.1 `--selftest` 入口（评审票 T5）

`Main(args)` 最前面拦一条参数：`LlmLauncher.exe --selftest` **不建任何窗口**，
用 `RuntimeHelpers.RunClassConstructor` 显式触发 `LiveGenParser` 的静态构造
（格式断言就在那里面，见 [`../modules/monitor.md`](../modules/monitor.md)），
全过打印 `selftest OK` 退出码 0；当前同时覆盖 `LiveGenParser`、`LaunchPlan` 和
`LauncherService` 的 RunId/启动/停止链。断言失败时异常被包成
`TypeInitializationException`，剥出内层消息打印，退出码 1。
WinExe 默认没有控制台，所以先 `AttachConsole(ATTACH_PARENT_PROCESS)` 挂回调用方的终端。
这条路径在 DPI/主题/单实例初始化**之前**返回，正常启动行为零改动。

## 9. UI 状态记忆（`UiState`）

- 构造时 `UiState.Load(_cfg.AppRoot)` 恢复上次选的引擎/模型。
- 选择变化时 `_ui.Save(_cfg.AppRoot)`，**只在真的选中模型时才写**
  （重扫/清空下拉会途经 `_selModel == null`，那时写盘等于把记忆擦掉）。
- `_ui.Model` 存 `ConfigService.ModelKey(ModelDir, modelPath)`（相对路径，`/` 分隔）。
- **`Recents`（最近使用）**：`List<UiState.Recent>`，每条 = 引擎名 + 模型相对键 + 参数档名，
  最多 5 条。写入只在**启动成功后**（`RememberRecent()`）—— 只是选来选去不算「用过」；
  同组合先 `RemoveAll` 再 `Insert(0)`（去重 + 置顶），超长截断。读回时 `ApplyRecent` 先 `RestoreSelection`
  再把参数档选回去，与手工选一遍走**同一条路径**（所以档名已消失 / 模型已删时也只会退回默认档，不会报错）。
  菜单条目按可用性**置灰**：引擎不在 `_engines` → 「（引擎已不在配置里）」；`PathFromModelKey` 返回 null →「（模型文件已不在）」。

## 10. 排查清单

| 现象 | 查什么 |
|---|---|
| 控件被盖住 / 标题看不见 | `Fill` 是否先加了；标题是否用了浮动 Label |
| 底栏出现只有红框的空按钮 | 是否把 `StopBtn.Enabled` 设成了 `false` |
| 日志清空后裁切位置错乱 | `ClearLog()` 是否归零 `_logLineCount` |
| 日志空态提示不显示 | `LogHintLbl` 是否 `BringToFront()`；`BackColor` 是否误用 `Transparent`；是否误改成 `LogBox.Paint`（原生控件画不上） |
| 日志删不掉旧行 | 删除期间是否临时摘掉 `ReadOnly` |
| 切过滤后行少了 / 清空后旧行又冒回来 | 是否还在按「可见行」删（应删 `_logLines` 缓冲）；`ClearLog()` 是否同时清了 `_logLines` 与 `_logView` |
| 「下一条错误」跳过第一条错误 | 起点是否从**当前选区行**算起（第一行错误之前就已经在看它时，自然从下一条找） |
| 「最近」菜单全是灰的 | 那条记忆里的引擎是否还在 `config.json`、模型文件是否还在模型根下；菜单条目**故意置灰不隐藏** |
| 切回「最近」某一组后参数档不对 | 档名已不存在（`_presetTags.IndexOf` 越界回默认档）或记档时还没选档 |
| 测速结果里引擎/模型列记错 | `CloseForRecreate` 的代数比对是否还在 |
| 确认框命令与实际执行不一致 | 确认框是否仍调 `Preview` |
| 参数档下拉不出现 | 同目录有没有 `模型名.档名.txt`（`FillPresets` 在 `OnModelChanged` 里跑）；**只认换扩展名的配对**，`X.gguf.档名.txt` 不算 |
| 选了参数档但命令没变 | `ReloadParam` 是否还在读 `_selModel.ParamPath`（应当读 `CurrentParamPath()`） |
| 确认框里没有显存预检那一行 | 模型 `SizeBytes` 是否为 -1（`FileInfo` 失败）；`ProbeVram()` 是否返回 null（无显卡/驱动不给 SmallData）；预检只提示、不拦启动 |
| 关窗后引擎还在跑 | 这是设计行为（缩到托盘）；查托盘菜单「退出」 |
| 托盘里「启动/停止模型」点不动 | 未运行时需先选好引擎+模型；查 `SetRunning()` 里的 `_trayToggle.Enabled` |
| 托盘里「打开网页对话」点不动 | 同上，且多一条：`.txt` 里没写 `--host`/`--port` 时快照为 null → 地址无从确定 |
| 打开网页对话开错端口 / 连错服务 | 地址必须取 `_benchSnapshot`（启动那刻定格），不能现读下拉 |
| 引擎崩了但没看到气泡 | 气泡只在主窗隐藏/最小化时发（`MainWindowOutOfSight`）；主窗开着看状态行 |
| 双击图标「没反应」 | 第二个实例唤回失败：`ShowFromTray` 是否还是 `public`、`Program.cs` 的 `SetCompatibleTextRenderingDefault` 是否仍在 `SetColorMode` 之前 |
| 第二个实例带 `0xE0434352` 退出 | 同上 —— `SetCompatibleTextRenderingDefault` 被 `SetColorMode` 拖到「已建窗口」之后调用 |

> AI生成
