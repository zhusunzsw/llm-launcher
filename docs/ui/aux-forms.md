# UI：附属窗口（测速 / 监控 / 环境变量）

> 读者：要改测速窗、监控窗、环境变量对话框的人。
> 覆盖源码：`LlmLauncher/1.窗体界面/BenchForm.cs`、`LlmLauncher/1.窗体界面/BenchForm.Designer.cs`、`LlmLauncher/1.窗体界面/MonitorForm.cs`、`LlmLauncher/1.窗体界面/MonitorForm.Designer.cs`、`LlmLauncher/1.窗体界面/EnvDialog.cs`、`LlmLauncher/1.窗体界面/EnvDialog.Designer.cs`
> 校对：184b065

## 0. 一句话

三个非模态/模态附属窗，**与主窗同构：功能层 `.cs` + 界面层 `.Designer.cs`**（同 `MainForm` 范式）。

## 1. 共同规矩

| 规矩 | 做法 |
|---|---|
| 建窗体 | 功能层 `.cs` 只留行为，界面层 `.Designer.cs` 放色板/字体/控件字段/工厂/`InitializeComponent`；静态复用字体（`UiFont` / `BoldFont` / `MonoFont` / `SmallFont`）避免 GDI 句柄累积 |
| 构造函数 | 第一句 `InitializeComponent()`，之后只做依赖注入与事件接线（同 `MainForm`） |
| 只读字段 | 控件字段**不能 `readonly`** —— `InitializeComponent` 不是构造函数，赋只读字段编译报 CS0191 |
| 配色 | 同一套色板：`FormBg #101318` / `Surface #171b22` / `Well #12151c` / `BorderC #2a303b` / `TextC #d6dbe3` / `DimC #8b94a3` / `GreenC #3fb950` / `RedC #f85149` |
| 布局 | `Fill` 先加（z 序最前）；区块标题用独立 `Top` 停靠条 |
| 后台回调 | 一律 `Ui(() => ...)` 回 UI 线程；窗体 `IsDisposed` 后成为 no-op |
| 布局时机 | 瓷砖/面板在布局前宽度是 0，**只能在 `SizeChanged` 里补宽度** |

> **布局三铁律**（2026-10-08 修窗体错位时固化）：
> ① `DataGridView` 必须 `Dock = Fill` —— 漏了它就以默认尺寸（≈240×150）浮在左上角盖住选项区；
> ② 区块标题用独立 `Top` 停靠条（同主窗 `LogHead` 结构），不能用浮动 Label + `Fill` 内衬
> （`Fill` 先加入 = z 序最前，会把浮动标题整个盖住）；
> ③ 顶栏高度要容得下按钮行（140px：32 高按钮在 y=104 + 4px 底距）。

## 2. `BenchForm` —— 测速窗

**构造注入**：`LauncherService`（订阅 `LogLine` 喂引擎行，`FormClosed` 退订）、`host` / `port`
（主窗从最终参数解析）、**`isLlamaFamily`**（`Engine.IsLlamaFamily`；`true` ⇒ 请求带
`stream_options.include_usage`。**不再靠「引擎名含 `llama`」判** —— 判据只有一份）、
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
| 曲线（Bottom 188px = 标题条 24 + 曲线 164） | 标题条 + `Panel.Paint` 手绘折线 | 选中结果行 → 画该场景中位轮逐段 decode 速度（每 50 token 一段）；网格 3 档刻度 + 均值虚线 |

> 结果表的「语料」列已删 —— 场景名以语料开头，信息重复。

**运行流**：`开始` → `CollectOptions`（勾选项 + config 基线值 → `BenchOptions`）→ `new BenchmarkRunner(_svc, …)`
（`_svc` 是窗体持有的 `BenchmarkService`，**跨次运行复用**、行序号单调）→ `Task.Run(() => runner.Run(opt))`；
`LogLine` / `ScenarioDone` / `AllDone` 经 `Ui()` 回 UI 线程。

**关窗**：运行中先确认再 `runner.Stop()`。

**主窗重建路径**（引擎重启后点「测速」）：`CloseForRecreate()` **免确认**直接停 Runner 关窗
（后台回调经 `Ui()` 查 `IsDisposed` 成为 no-op，不会踩已释放控件）。

测速口径本身见 [`../modules/bench.md`](../modules/bench.md)。

## 3. `MonitorForm` —— 性能监控窗

**构造签名**：`MonitorForm(LauncherService launch, bool isLlamaFamily, string engineDisplay, string[] existingLog)`
—— `isLlamaFamily` 决定 `LiveGenParser` 走哪族规则（同一个 `Engine.IsLlamaFamily`，不另判）；
`existingLog` 是主窗当前日志快照
（先喂一遍，tok/s 行约每 3s 一条，不预热就白等一个周期）。

窗体 `ClientSize = 640×600`、`MinimumSize = 560×560`。布局与线程模型详见
[`../modules/monitor.md`](../modules/monitor.md)。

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
| 环境变量保存后变少 | 是否有一行缺 `=`（`Parse` 会整体返回 `null`，等于没保存） |
| 测速窗报错后窗已释放 | 后台回调是否走了 `Ui()` + `IsDisposed` 检查 |

> AI生成
