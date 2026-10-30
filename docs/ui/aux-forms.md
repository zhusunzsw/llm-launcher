# UI：附属窗口（测速 / 监控 / 环境变量）

> 读者：要改测速窗、监控窗、环境变量对话框的人。
> 覆盖源码：`LlmLauncher/1.窗体界面/BenchForm.cs`、`LlmLauncher/1.窗体界面/BenchForm.Designer.cs`、`LlmLauncher/1.窗体界面/MonitorForm.cs`、`LlmLauncher/1.窗体界面/MonitorForm.Designer.cs`、`LlmLauncher/1.窗体界面/EnvDialog.cs`、`LlmLauncher/1.窗体界面/EnvDialog.Designer.cs`
> 校对：f559022（对照 T4 增量复校：测速窗 `Ui()` 合并为委托 `1.窗体界面/UiThread.cs:Post`，语义逐字相同（已释放/未建句柄→静默丢弃），本页「`Ui()` 回 UI 线程 / IsDisposed 后 no-op」的描述仍准确，文字无需改）

## 0. 一句话

三个非模态/模态附属窗，**与主窗同构：功能层 `.cs` + 界面层 `.Designer.cs`**（同 `MainForm` 范式）。

## 1. 共同规矩

| 规矩 | 做法 |
|---|---|
| 建窗体 | 功能层 `.cs` 只留行为，界面层 `.Designer.cs` 放色板/字体/控件字段/工厂/`InitializeComponent`；静态复用字体（`UiFont` / `BoldFont` / `MonoFont` / `SmallFont`）避免 GDI 句柄累积 |
| 构造函数 | 第一句 `InitializeComponent()`，之后只做依赖注入与事件接线（同 `MainForm`） |
| 只读字段 | 控件字段**不能 `readonly`** —— `InitializeComponent` 不是构造函数，赋只读字段编译报 CS0191 |
| 配色 | 同一套色板：`FormBg #101318` / `Surface #171b22` / `Well #12151c` / `BorderC #2a303b` / `TextC #d6dbe3` / `DimC #8b94a3` / `GreenC #3fb950` / `RedC #f85149`；**外加五个**（见下方「色板扩充」） |
| 布局 | `Fill` 先加（z 序最前）；区块标题用独立 `Top` 停靠条 |
| 后台回调 | 一律 `Ui(() => ...)` 回 UI 线程；窗体 `IsDisposed` 后成为 no-op |
| 布局时机 | 瓷砖/面板在布局前宽度是 0，**只能在 `SizeChanged` 里补宽度** |
| 缩放重绘 | 自绘内容按当前 `ClientSize` **全幅重算**的窗体（监控窗的 `root`、测速窗整窗），必须在 `Resize` 里 `Invalidate(true)` 失效整棵子树 —— 否则 Windows 只重画新露出的窄带，旧内容留在屏幕上（§2 / §5） |

> **布局三铁律**：
> ① `DataGridView` 必须 `Dock = Fill` —— 漏了它就以默认尺寸（≈240×150）浮在左上角盖住选项区；
> ② 区块标题用独立 `Top` 停靠条（同主窗 `LogHead` 结构），不能用浮动 Label + `Fill` 内衬
> （`Fill` 先加入 = z 序最前，会把浮动标题整个盖住）；
> ③ 顶栏高度要容得下按钮行（140px：32 高按钮在 y=104 + 4px 底距）。

### 色板扩充（可读性实算后定）

`BorderC #2a303b` 对 `FormBg` 的对比度只有 **1.40**（等于没画），
主按钮字色 `#f5f7fa` 压 `#238636` 只有 **3.33**（不达 WCAG AA 4.5）。故新增：

| token | 值 | 用途 | 对比度 |
|---|---|---|---|
| `BodyC` | `#a3adbb` | 正文级：表格正文 / 日志正文 / 参数元信息 / 状态行 | 7.13 on `FormBg` |
| `Raise` | `#1f242e` | 幽灵按钮常态底 | 1.20 vs `FormBg` |
| `RaiseHi` | `#262d38` | 幽灵按钮 hover | 1.34 |
| `RaiseLo` | `#171b22` | 幽灵按钮按下 | — |
| `BorderStrong` | `#3a4453` | 容器轮廓（面板边、分隔条、表格网格、瓷砖描边） | 1.89 on `FormBg` / 1.75 on `Surface` |
| `TrackC` | `#232a35` | 监控窗进度条轨道（无数据的空槽） | 1.20 vs 瓷砖底 |

`BorderC #2a303b` **降级**为表格内部细横线专用；主按钮字色改**纯白** `#ffffff`（4.63 on `#238636`）。

> **按钮三档**（一律不设 `FlatAppearance.BorderColor` —— 会被深色模式接管，见 `main-form.md` §1）：
> 主 = `StartBg #238636` + 纯白字 + 9.5 Bold + 高 32；停止 = `Surface #171b22` + `RedC` 字；
> 幽灵 = `Raise #1f242e` + `TextC` + 高 28。
> 按钮一律用 `ThemedButton`；hover/按下靠 `MouseEnter`/`MouseLeave`/`MouseDown`/`MouseUp` 手工换底色，
> 新底色 = `Lighten(底色, 1.18 / 0.85)` —— **只提亮/压暗亮度、保持色相**（UI 评审 S3）。
> 对幽灵按钮 1.18 ≈ `RaiseHi`、0.85 ≈ `RaiseLo`（观感不变）；对绿色主按钮得到亮绿/暗绿——
> 旧写法 hover 无条件换成 `RaiseHi`，绿色主按钮一悬停就变深灰，三档只剩填充色差。光标移出时底色改回常态。
>
> **不做**：自绘圆角/阴影、任何动画、自定义标题栏、给 `CheckBox`/`RadioButton` 设 `FlatStyle = Flat`、
> 结果表斑马纹、瓷砖渐变底 —— 收益低于维护成本。

## 2. `BenchForm` —— 测速窗

**构造注入**：`LauncherService`（订阅 `LogLine` 喂引擎行，`FormClosed` 退订）、`host` / `port`
（主窗从最终参数解析）、**`isLlamaFamily`**（`Engine.IsLlamaFamily`；`true` ⇒ 请求带
`stream_options.include_usage`。**不靠「引擎名含 `llama`」判** —— 判据只有一份）、
模型显示名、`BenchmarkConfig`、`AppRoot`（历史 CSV 落点）、`LogBox.Lines` 启动期日志快照
（喂收行器用）、**`kvCapacity`**（可空，主窗启动期边收边解析的 KV 池大小；`null` 才退回默认
16384 并在就绪日志里说明）、`ApiKey`。

> KV 池**不从 `existingLog` 里解析**：那份快照可能已被 2000 行裁切或「清空」冲掉，
> 回头找会静默退回 16384。主窗在 `OnLogLine` 里解析一次并常驻，这里直接读结果
> （见 [`main-form.md`](main-form.md) §6）。

窗体 `ClientSize = 1080×760`、`MinimumSize = 880×540`（`OnLoad` 里按当前显示器工作区夹取）。

| 区 | 控件 | 说明 |
|---|---|---|
| 顶选项（Top 140px） | 级别单选（快测 / 标准测 / 全面测）+ 轮数 `NumericUpDown`（1-10，初值 config `rounds`） | 级别切换解锁选项：标准测起 = 语料 / 长度阶梯 / 短出；全面测再 = 并发 / 复用 / 换页 |
| | 语料勾选：数数字 / 随机四位数 / 散文 / 自定义（config `prompt` 空则禁用） | 三语料对照 = 投机解码真实收益 |
| | 长度阶梯：pp128 / pp4k / pp16k / pp64k + 短出 128 | 默认勾 4k / 16k（64k 需引擎上下文允许） |
| | 并发 ×2 / ×4 / ×8 路 + 复用测试 + 超窗换页 | L3 专项 |
| | `开始`（绿）/ `停止`（红）/ `打开历史CSV` + 状态标签 | 停止 = 取消当前场景、收尾中请求及时返回 |
| 过程日志（Top 120px = 标题条 30 + 分隔线 1 + 日志 89） | 标题条 + RichTextBox（Consolas，按内容着色：失败红 / 警告黄 / 结束绿） | **封顶 2000 行批量裁切**（同主窗策略，一次删最旧 200 行） |
| 结果表（Fill） | `DataGridView` **13 列**：场景 / 题面tok / 出tok（实际完成中位）/ 并发 / 轮数 / TTFT中位 / prefill中位 / decode中位·最优·p95 / 投机接受 / cache% / 备注 | 行随 `ScenarioDone` 追加并滚到最新；失败行红、取消行灰、含 ⚠ 备注黄；备注全文 Tooltip |
| 曲线（Bottom 188px = 标题条 24 + 曲线 164） | 标题条（右端 `_trendBtn`「历史趋势」）+ `Panel.Paint` 手绘折线 | 选中结果行 → 画该场景中位轮逐段 decode 速度（每 50 token 一段）；网格 3 档刻度 + 均值虚线。点「历史趋势」改画历次运行折线（见下） |

> 结果表不设「语料」列 —— 场景名以语料开头，信息重复。

**历史趋势**（`ToggleTrend` / `LoadTrend` / `PaintTrend`）：把同一**引擎 + 模型 + 场景**在
`bench-history.csv` 里的历次运行画成折线 —— y = 第 11 列 decode 中位，x = **第几次运行等距排列**
（不是时间轴：中间隔一周也不会把那一段拉宽，图上等距 = 「第 N 次」）。带均值虚线、首末 `MM-dd HH:mm` 刻度，
以及最新一次相对上次的涨跌（tok/s + 百分比，绿涨红跌）。再点一次按钮、或点选任意结果行，即回到逐段曲线
（`OnGridSelectionChanged` 里 `_trend = null`）；没选中行、或匹配到的点少于 2 个，只提示不切视图。
CSV 用自写的 `SplitCsv` 拆（写入侧每格都带引号，直接 `Split(',')` 会把带逗号的场景名切坏）；
表头与坏行跳过，同一时间戳只留一行（一次运行的多场景共用同一时间戳）。

**空态**：结果表无行时 `_grid.Paint` 居中画「尚未运行 · 点「开始」后每个场景一行结果」，
曲线区同样居中画提示；此时 `LayoutCurveArea()` 把 `curveWrap` 收到 **96px**（有行时恢复 188px），
免得空窗里一块 164px 的空白曲线区占着地方。

**DPI 列宽**：列宽按 96dpi 逻辑值写死（`_colWidth96` 首次 `LayoutGridArea()` 时抄下），
再按 `DeviceDpi / 96` 缩放，总宽 1022。**表头高维持 `AutoSizeMode` 不写死** ——
写死会改动 `LayoutGridArea()` 里 143 这个已记进文档的锚点数。
（列宽不跟着窗口拉伸，多出来的宽度交给横向滚动条；表格控件本身是满窗宽的。）

**缩放时整棵子树要 `Invalidate(true)`**：`Resize += (_, _) => Invalidate(true);`。
空态文案（`_grid.Paint` 按 `_grid.ClientSize.Width` 居中）与曲线网格线（`OnCurvePaint` 按
`_curvePanel.ClientSize.Width` 铺满）都是**按当前尺寸全幅重算**的，而 Windows 缩放窗口只把新露出的
那条带标为待重绘 → 旧位置的内容没人擦，屏幕上留下重影。实测：把窗宽从 1368 拖到 2068 后，
空态文案停在放大前的中心 `x=700`（静置 3 秒不变），强制全量重绘才回到 `x=1037`（窗宽中点 1034）；
加上这行后「静置图 vs 强制重绘图」逐像素比 **0/2 682 196**。见 §5。

**运行流**：`开始` → `CollectOptions`（勾选项 + config 基线值 → `BenchOptions`）→ `new BenchmarkRunner(_svc, …)`
（`_svc` 是窗体持有的 `BenchmarkService`，**跨次运行复用**、行序号单调）→ `Task.Run(() => runner.Run(opt))`；
`LogLine` / `ScenarioDone` / `AllDone` 经 `Ui()` 回 UI 线程。

**关窗**：运行中先确认再 `runner.Stop()`。

**主窗重建路径**（引擎重启后点「测速」）：`CloseForRecreate()` **免确认**直接停 Runner 关窗
（后台回调经 `Ui()` 查 `IsDisposed` 成为 no-op，不会踩已释放控件）。

测速口径本身见 [`../modules/bench.md`](../modules/bench.md)。

## 3. `MonitorForm` —— 性能监控窗

**构造签名**：`MonitorForm(LauncherService launch, bool isLlamaFamily, string engineDisplay, string[] existingLog, Func<(string Host, int Port, string? ApiKey)?> endpoints, UiState ui, string appRoot)`
—— `isLlamaFamily` 决定 `LiveGenParser` 走哪族规则（同一个 `Engine.IsLlamaFamily`，不另判）；
`existingLog` 是主窗当前日志快照
（先喂一遍，tok/s 行约每 3s 一条，不预热就白等一个周期）；
`endpoints` 是**每次刷新现取**的端点工厂（不传死值）—— 引擎重启换端口后不会继续连旧服务，
未启动 / 参数里没有 `--host`/`--port` 时返回 `null`，面板就只显示硬件那半；
`ui`/`appRoot` 用来读写窗口几何与置顶（存 `ui-state.json`）。

**右键菜单**有三项：`窗口置顶`（`CheckOnClick` → 直接写 `TopMost`）、`重置窗口位置`、`峰值清零`
（清空各瓷砖的峰值记录 `_peak[]` 并立刻刷新——峰值小字从下一次采样重新累积）。
位置/大小/置顶在 `FormClosed` 存盘、ctor 里还原，**还原前先判矩形是否还落在某块屏幕内**（换了分辨率、
拔了副屏就回 `CenterParent`，否则窗口会跑到看不见又没法自愈）。详见
[`../modules/monitor.md`](../modules/monitor.md) §4.3。

窗体 `ClientSize = 900×760`、`MinimumSize = 760×798`，**3 列 × 8 行共 16 块瓷砖**
（行 0 是跨三列的「模型状态」横幅，Absolute 88px）。布局与线程模型详见
[`../modules/monitor.md`](../modules/monitor.md)。

**瓷砖纵向自适应**：`MakeTile` 的 `Layout()` 按瓷砖宽高重排（由 `p.SizeChanged` 与
`SetValue` 触发的 `TileBox.Reorder` 两条路进来）：值 `Label` 自己量文字宽度
（`AutoSize=false` + `TextRenderer.MeasureText`）→ 备注紧贴其右、**同一行** → `bar` 从「值底 +8」起、
**吃满瓷砖剩余高度**（`bar.Height = p.Height - bar.Top - 10`）。备注不占纵向空间，
所以行高下限从 100 降到 **≈82**（标题 18 + 间距 2 + 值 26 + 间距 8 + 曲线 ≥10 + 底边距 10）。
曾经踩过两个：① 值 `Label` 用 `AutoSize=true` 时，宽度要等 `TextChanged` **走完**才落定，
在那之前读到的是旧宽度（`—` 的 22px），备注会停在 22px 处跟大字叠成 `99.0 % %`；
② 行高不足时条会落进值 `Label` 的矩形，而不透明底的值 Label z 序在上，重绘用父面板底色把条整个盖掉，
屏幕上一条都看不到（「进度条消失」的真因）。
进度条轨道用 `TrackC`（**不是** `Well` —— 它在瓷砖底上，`Well` 与瓷砖底几乎同色，空槽会被读成「0%」）。
有进度条的格子，数值色 = 条色（`LoadColor`）。

**缩放时布局容器要 `Invalidate(true)`**：`MonitorForm` 的 `root.Resize += (_, _) => root.Invalidate(true);`
—— 否则缩放时旧描边会留在屏幕上（梳齿状竖条，静置也不消）。详见
[`../modules/monitor.md`](../modules/monitor.md) §4。

## 4. `EnvDialog` —— 环境变量编辑器

**模态对话框**，每行一条「变量名=值」，等效于调起引擎前 `set 变量名=值`。

| 项 | 规格 |
|---|---|
| 窗体 | `FixedDialog`、不可最大化/最小化、`CenterParent`、`ShowInTaskbar = false`、`ClientSize = 620×400` |
| 编辑框 | `TextBox`，`Multiline`、`Dock = Fill`、`ScrollBars = Both`、`WordWrap = false`、Consolas 10F |
| 输入格式 | 每行 `变量名=值`；**空行与 `#` 开头行忽略**；容忍行首 `set ` 前缀（可直接粘贴终端命令） |
| 解析 | `EnvDialog.Parse(text)`：后行覆盖同名；**出现没有 `=` 或变量名为空的行 → 整体返回 `null`**（宁可拒绝也不猜） |
| 打开 | `EnvDialog.Edit(owner, modelDisplay, current)`：保存 → 字典，取消 → `null` |

`1.窗体界面/EnvDialog.cs` **零深色适配代码** —— `SetColorMode(Dark)` 自动接管未显式设色的对话框。

## 5. 排查清单

| 现象 | 查什么 |
|---|---|
| 结果表浮在左上角盖住选项 | `DataGridView` 是否 `Dock = Fill` |
| 区块标题看不见 | 是否用了浮动 Label 而不是 `Top` 停靠条 |
| 按钮行被切掉一半 | 顶栏高度是否 ≥140px |
| 进度条/瓷砖宽度是 0 | 宽度是否只在 `SizeChanged` 里补 |
| 监控窗进度条整条看不见 | 瓷砖行高是否 <≈82px（条被不透明底的值 Label 盖掉）；`ClientSize`/`MinimumSize` 是否够高 |
| 缩放监控窗时瓷砖里出现竖条、静置也不消 | 布局容器的 `Resize` 是否漏了 `Invalidate(true)`（`PrintWindow` 抓不到，得真实屏幕抓图） |
| 缩放测速窗后空态文案/曲线网格线留重影（位置停在放大前） | 同上：`BenchForm` 的 `Resize += (_, _) => Invalidate(true);` 是否被删；判据 = 静置截图 vs `RedrawWindow(…, 0x0185)` 后重截逐像素比应为 0 |
| 监控窗空槽被读成 0% | 轨道色是否误用 `Well`（应 `TrackC`）；无上限的格子是否传了 `null` 走 `SetBar` |
| 结果表表头截断 | 列宽是否只按 96dpi 写死、漏了 `DeviceDpi/96` 缩放 |
| 环境变量保存后变少 | 是否有一行缺 `=`（`Parse` 会整体返回 `null`，等于没保存） |
| 测速窗报错后窗已释放 | 后台回调是否走了 `Ui()` + `IsDisposed` 检查 |

> AI生成
