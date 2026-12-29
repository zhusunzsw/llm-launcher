# 架构与方案

> 读者：新接手的人、评审者。想先弄清「这东西是什么、边界在哪、怎么分层」时读这一篇。
> 覆盖源码：全局（LlmLauncher.App/、LlmLauncher.Core/ 与 LlmLauncher.slnx）。
> 校对：a8ebc01（2026-12-15 源码复核）

## 0. 目标与边界

**目标（图形化界面，手动选择 + 启动）**：
1. 读取 `引擎目录` 中的**多个推理引擎** → 界面下拉手动选择（配置驱动，可任意增删）；
2. 读取 `模型目录` 中的**多个模型** → 界面下拉手动选择（当前 4 种格式：`.gguf` / `.ninfer` / `.strata` / `.cyber`；
   格式就是扩展名，由配置声明 —— 接新格式不改代码，见 [`reference/import-engine.md`](reference/import-engine.md)）；
3. 读取模型的**同名参数文件** `.txt` → 只读展示（规范化后的结果）；
   **配置类引擎**（`Engine.ModelIsConfigFile`，如 Strata）没有同名 `.txt`，参数就在模型文件（JSON）的 `args` 里；
4. 选择引擎 + 模型后**必须能对应上**（按格式过滤）→ 确认 → 启动 → 流式日志 → 停止。

**引擎（配置驱动）**：`llama_cpp`（`llama-server.exe`，`.gguf`）、`llama-kvmem_cpp`（`llama-kvmem-server.exe`，`.gguf`）、
`NInfer`（`ninfer-serve` 系 exe，`.ninfer`）、`Strata`（转发壳 `run-strata.bat` 拉起 `serve\server.py`，`.strata`）、
`Cyber-Strata`（分发包内 `strata.exe`，`.cyber`）。
前三者用同名 `.txt` 作参数文件；Strata / Cyber-Strata 是配置类引擎（`ModelIsConfigFile`），用它自己的运行配置 JSON 当模型。

**参数取值规则（关键）**：**同名 `.txt` 与引擎默认参数是「二选一」，不是叠加** ——
有 `.txt` 就**只用** `.txt`（已按其规则规范化），没有就**只用** `config.json` 里的默认参数。
这与 `llamacpp-start.bat` 的实际行为一致；叠加会重复传 `--host/--port`。

**不做**：其他引擎（接口已预留）；多实例并发；自动下载；直接启动模式（bat 的命令行指定模型）；桌面壳之外；
以及参考项目 `llama-monitor` 的常驻 tee 代理、自动逐行落盘、复活狗 / 上下文占用率。
启动器自己的三类日志独立、默认全关，按 [`modules/logging.md`](modules/logging.md) 管理；实时 UI 日志不依赖落盘。

**设计原则**：
- 引擎 = 可执行文件（按 `exe名` 识别，**不依赖目录名**）；
- 模型 = 文件，不同引擎对应不同格式；
- 参数文件 = **只读**（原文件永不改写，只在内存里规范化）；
- **best-effort**：配置缺失 / 参数文件缺失 / 读失败都**不 crash**，降级 + 提示；
- **引擎 ↔ 模型匹配**：选引擎后，模型列表只显示该引擎支持的格式。

## 1. 分层

```
┌──────────────────────────────────────────────┐
│  Avalonia + Arc UI (MainView / BenchPanel / MonitorPanel / MonitorWindow / EnvDialog)
└───────────────┬──────────────────────────────┘
                │ 事件 / 调用
┌───────────────▼──────────────────────────────┐
│  服务层 Core（纯逻辑，不引用 Avalonia/WinForms/System.Windows.Forms）
└───┬────────────────────────────────┬─────────┘
    │ 读文件 / 起进程                 │
┌───▼──────────────┐          ┌──────▼────────────┐
│ 引擎目录/模型目录  │          │ 子进程 llama-server │
│ (仓库外，绝对路径) │          │ / ninfer-serve      │
└──────────────────┘          └─────────────────────┘
```

**UI 只做「选 + 显示」，全部逻辑在 `LlmLauncher.Core/`**；Core 不引用 `Avalonia` / `WinForms` / `System.Windows.Forms`。本版本只做**文件系统 + 进程**（无网络）。

## 2. 工程结构

```
llm-launcher/                    # 仓库根（只放启动器本身）
├── LlmLauncher.slnx             # solution（只含 Core + App 两工程）
├── LlmLauncher.Core/            # 纯逻辑，零 UI 框架引用
│   ├── Config/                  # ConfigService · DirectoryOverrides · UiState
│   ├── Catalog/                 # CatalogService · CatalogSnapshot · EngineService · ModelService · ParamService
│   ├── Launch/                  # LaunchPlan · LauncherService · EngineOutputHub · LogFile · LogClassify · LaunchProbe
│   ├── Logging/                 # LoggingConfig · LogStorage · SoftwareLog
│   ├── Bench/                   # BenchmarkService · BenchmarkRunner · CorpusGen
│   ├── Monitor/                 # SystemSampler · EngineMetrics · LiveGenParser
│   └── Data/                    # Engine · EngineCapabilities · Model · Param（+ AssemblyInfo.cs）
├── LlmLauncher.App/             # Avalonia + Arc UI；AppRoot = config.json 所在目录
│   ├── App.axaml(.cs) · Program.cs · MainWindow.axaml(.cs)
│   ├── Views/                   # MainView · BenchPanel · MonitorPanel · MonitorWindow（各 .axaml + .axaml.cs）
│   ├── ViewModels/              # MainViewModel · BenchViewModel · MonitorViewModel
│   ├── Controls/                # MetricBar
│   ├── Services/                # DialogService · NotificationService · TrayIconService · WindowGeometry · CrashLog
│   ├── Dialogs/                 # EnvDialog · LoggingSettingsDialog（各 .axaml + .axaml.cs）
│   ├── Assets/Icons/            # 嵌入图标（应用 / 托盘）
│   └── config.json.example      # 模板进 git；真实 config.json 不进 git
```

**`LlmLauncher.Core/` 文件一览**（分组对齐 `docs/modules/` 的四个主题文档 + 配置状态）：

| 文件 | 职责 | 详见 |
|---|---|---|
| `LlmLauncher.Core/Config/ConfigService.cs` | 配置读取 + AppRoot 定位 + 模型/目录/日志运行覆盖兼容读取 | [`reference/config.md`](reference/config.md) |
| `LlmLauncher.Core/Config/DirectoryOverrides.cs` | 目录设置写入 `config.json` 的引擎 / 模型目录改动载体 | [`reference/config.md`](reference/config.md) |
| `LlmLauncher.Core/Config/UiState.cs` | 界面状态（上次引擎/模型选择）读写 `ui-state.json` | [`reference/config.md`](reference/config.md) |
| `LlmLauncher.Core/Catalog/EngineService.cs` | 引擎枚举（按已知 exe 名递归找） | [`modules/discovery.md`](modules/discovery.md) |
| `LlmLauncher.Core/Catalog/ModelService.cs` | 模型枚举（递归）+ 格式判定 + 引擎对应 | [`modules/discovery.md`](modules/discovery.md) |
| `LlmLauncher.Core/Catalog/CatalogService.cs` | 后台扫描门面：一次遍历模型根并合并配置/引擎/模型诊断 | [`modules/discovery.md`](modules/discovery.md) |
| `LlmLauncher.Core/Catalog/CatalogSnapshot.cs` | 一次刷新的不可变引擎/模型/参数档/诊断快照 | [`modules/discovery.md`](modules/discovery.md) |
| `LlmLauncher.Core/Catalog/ParamService.cs` | 同名 `.txt` 读取 + 规范化 | [`reference/params.md`](reference/params.md) |
| `LlmLauncher.Core/Logging/LoggingConfig.cs` | 三类开关、默认值、校验范围与深拷贝 | [`modules/logging.md`](modules/logging.md) |
| `LlmLauncher.Core/Logging/LogStorage.cs` | 月度目录、有界写队列、RunId 分组与保留清理 | [`modules/logging.md`](modules/logging.md) |
| `LlmLauncher.Core/Logging/SoftwareLog.cs` | 软件关键事件的分段/轮转日志与健康状态 | [`modules/logging.md`](modules/logging.md) |
| `LlmLauncher.Core/Data/EngineCapabilities.cs` | 冻结参数策略、日志 parser、stream、metrics、WebUI 与 flags | [`modules/discovery.md`](modules/discovery.md) |
| `LlmLauncher.Core/Launch/LaunchPlan.cs` | 不可变启动计划 + ActiveRun/RunId + 参数构建 + 端点/API key/能力/参数档指纹快照 | [`modules/launch.md`](modules/launch.md) |
| `LlmLauncher.Core/Launch/LauncherService.cs` | Process + 环境注入 + 日志 + 停止 | [`modules/launch.md`](modules/launch.md) |
| `LlmLauncher.Core/Launch/EngineOutputHub.cs` | 当前会话有界原文、Seq/等级、订阅分发与唯一实时解析快照 | [`modules/launch.md`](modules/launch.md) |
| `LlmLauncher.Core/Launch/LogFile.cs` | 可选引擎磁盘 sink：RunId 分段、默认关闭、UI 实时链路独立 | [`modules/logging.md`](modules/logging.md) |
| `LlmLauncher.Core/Launch/LaunchProbe.cs` | 命令行探测静态纯函数（host/port、api-key、端口占用、网页对话地址） | [`ui/main-form.md`](ui/main-form.md) |
| `LlmLauncher.Core/Launch/LogClassify.cs` | 引擎行只分级一次；UI 把等级映射为颜色 | [`modules/launch.md`](modules/launch.md) |
| `LlmLauncher.Core/Bench/BenchmarkService.cs` | 单请求测速 + 按 RunId 查询 Hub / `req#` 行解析 | [`modules/bench.md`](modules/bench.md) |
| `LlmLauncher.Core/Bench/BenchmarkRunner.cs` | 场景编排（预热/语料/阶梯/并发/复用/换页/CSV） | [`modules/bench.md`](modules/bench.md) |
| `LlmLauncher.Core/Bench/CorpusGen.cs` | 三语料生成（数数字 / 随机四位数 / 散文） | [`modules/bench.md`](modules/bench.md) |
| `LlmLauncher.Core/Monitor/SystemSampler.cs` | 硬件采样（每秒读 CPU/内存/GPU 传感器） | [`modules/monitor.md`](modules/monitor.md) |
| `LlmLauncher.Core/Monitor/EngineMetrics.cs` | 引擎自报读数（`GET /metrics`，按 `MetricsSchema.Strata/Basalt` 解析） | [`modules/monitor.md`](modules/monitor.md) |
| `LlmLauncher.Core/Monitor/LiveGenParser.cs` | 解析引擎控制台行拿 tok/s / prefill / draft / 首 token 延迟 | [`modules/monitor.md`](modules/monitor.md) |

**共用 UI 件在 `LlmLauncher.App/Services/` 与 `LlmLauncher.App/Controls/`**（UI 层内部共享，不违反「Core 不引用 UI 框架」的方向规则）：
`Controls/MetricBar.cs` = 监控自绘折线（null 断线，见 [`modules/monitor.md`](modules/monitor.md)）；
`Services/DialogService.cs` = 对话框 / 剪贴板 / 导出统一收口；
`Services/NotificationService.cs` = 托盘不可见时的双通道通知（可见直接 Show + 不可见入队 + 状态栏回显）；
`Services/TrayIconService.cs` = 托盘图标与原生菜单；`Services/WindowGeometry.cs` = 主窗与独立监控壳几何持久化；
`Core/Logging/SoftwareLog.cs` / `Services/CrashLog.cs` = UI 进程的软件/崩溃 sink，生命周期、隐私与故障语义见
[`modules/logging.md`](modules/logging.md)；`Dialogs/LoggingSettingsDialog` = 三类日志开关与保留参数。
线程约定：引擎事件经 `Dispatcher.UIThread.Post`/`Invoke`/`InvokeAsync` 回 UI 线程，配 Closing guard 并吞
`ObjectDisposedException` / `InvalidOperationException`（见 [`ui/main-form.md`](ui/main-form.md) 线程约定）。

**exe 定位**：`config.json` 的 `exe路径` 优先；留空则按 `exe名` 递归搜索，命中多个时取**字典序第一个**并警告。
同名 exe 重名问题真实存在（引擎目录下同名 exe 各有一份、字节不同），
所以各引擎的 `exe路径` 显式钉到具体目录。

> **引擎与模型不在仓库内**：本机放在 `C:\Local_Llm\engines` / `C:\Local_Llm\models`，由 `config.json` 的
> `引擎目录` / `模型目录` / `模板目录` 三个绝对路径键指向。仓库根只留 `LlmLauncher.slnx`、`LlmLauncher.Core/`、`LlmLauncher.App/` 与 `docs/`。
> `.gitignore` 仍留着 `engines/` `models/` 两条规则，是防止大文件被误放回仓库的兜底。

## 3. 技术栈与运行环境

| 层 | 选型 | 说明 |
|---|---|---|
| 语言/框架 | C#，.NET 10（10.0.401），Avalonia 12.1.6 + Arc 1.3.0 | TFM `net10.0-windows` |
| 架构 | x64 | 引擎为 `.exe`，避免 AnyCPU 32 位问题 |
| UI | Avalonia 标准控件 + TKCode.Arc 1.3.0 | Dialog / Toast / Table / LineChart / Sparkline / MetricCard |
| 配置 | `System.Text.Json` | 强类型反序列化 |
| 参数 | `File.ReadAllText`（UTF-8） | 只读 `.txt`；**绝不写回** |
| 进程 | `System.Diagnostics.Process` | 启动 / 停 / 流式日志 |
| 硬件传感器 | `LibreHardwareMonitorLib` **0.9.6** | 监控页数据源；0.9.5 打不开 PawnIO 2.x（见已知坑 1） |
| 测试 | 无（`Tests/` 不恢复） | 交付判据 = `dotnet build LlmLauncher.slnx` 0 警告 0 错误 + 功能验证 |

**依赖**：.NET 标准库 + Avalonia Windows-only 六包 + Arc 五包 + LHM；版本锁定见框架迁移方案 §2。引 LHM 是为了**进程内读传感器**，
而不是每秒 spawn `nvidia-smi`（后者在 WinExe 下每秒闪一个黑窗）。详见 [`decisions.md`](decisions.md)。

**编码与行尾**：全程 UTF-8。真实 `.txt` 是 **CRLF 且行尾可能带空格**，解析时每个 token 先 `Trim()`。

**`ImplicitUsings` 已关闭** → 每个 `.cs` 文件顶部都要显式写 `using`。

**`TreatWarningsAsErrors=true`**：Core / App 在**各自 csproj** 显式开启，把「0 警告」由构建强制
（否则 CS8602 这类可空警告会一路留到交付）。原 `Directory.Build.props` 位于旧工程目录，已随 AV-09 删除 —— 仓库根的 props 会沿目录树被引擎目录下 vendored
的第三方源码继承，不该拿本项目的规则去卡它们。

## 4. 端到端启动流程

0. `Program.cs` 最前面拦 `--selftest`：不建窗口、直接跑解析器/目录快照/参数/启动计划断言后退出（见 [`ui/main-form.md`](ui/main-form.md) §8.1）；
   否则做**单实例**判定：已有一个实例在跑 → 叫醒它（`ShowFromTray`）后自己立即退出；
   否则进入 `StartWithClassicDesktopLifetime`。详见 [`ui/main-form.md`](ui/main-form.md) §8。
0.1 `RefreshAll` 在后台建立 `CatalogSnapshot`：一次扫描模型根，缓存模型元信息/参数档，
    以 generation + 取消令牌只发布最新结果；旧列表在扫描期间保持可用。详见 [`modules/discovery.md`](modules/discovery.md)。
1. UI 点**启动** → 校验选中项 → 生成不可变 `LaunchPlan` 并弹确认框。
2. 确认后 → 检查 exe / 模型文件存在 → 启动前端口占用预检（`TcpListener` try-listen）。
3. `Process` 启动（重定向输出先记 `[cmd]`，再写入当前 `RunId` 的 `EngineOutputHub` 环形缓冲）；
   引擎日志开启时，主窗在 `SessionChanged`、首条输出前绑定同一 RunId 的磁盘 sink，详见 [`modules/logging.md`](modules/logging.md)。
4. 主窗按显示游标批量读取 Hub；监控读同一会话的解析快照，测速按 `RunId` 查询原始行。
5. 按 `RunId` 探活 host:port（最多 30s，**只改状态行；探活失败不算启动失败**）。
6. 点**停止** → `StopAsync`（后台执行，UI 不卡）→ `taskkill /F /T` → 兜底 `Kill(entireProcessTree: true)` →
   确认退出才恢复按钮；失败保留进程并提示。
7. 进程自行退出 → 日志写退出码 → 恢复按钮。
8. 失败（exe/模型缺失、参数错、已在运行）→ 明确提示，UI 状态恢复，**不 crash、不阻塞**。
9. 关闭窗口时若引擎仍在跑 → 弹框确认 → 禁用窗口并后台停止 → 成功后才关闭（不留占显存的孤儿进程）。

> 线程：记录发布在引擎读线程，Hub 以 `RunId + Seq` 串行化并逐订阅者隔离异常；UI 不逐行投递，
> 由 timer 按视图游标批量刷新。测速页绑定启动时的 `RunId + LaunchPlan`；
> 监控页跟随最新 `ActiveRun`，但解析读数始终来自 Hub。

## 5. 运行时旁生文件

都在 **AppRoot**（`config.json` 所在目录：开发态 `LlmLauncher.App/`，发布态 exe 同目录），**均不进仓库**：

| 文件 | 内容 |
|---|---|
| `ui-state.json` | 界面状态（上次引擎/模型选择）；丢了无害 |
| `runtime-overrides.json` | 程序可写的模型环境变量、引擎/模型目录与日志设置；`config.json` 保持只读 |
| `runtime-overrides.json.bak` | 运行覆盖的上一版备份 |
| `runtime-overrides.json.lock` | 跨进程保存锁文件 |
| `config.json.bak*` | 旧版本遗留备份，不再由当前保存流程创建 |
| `logs/engine/`、`logs/software/`、`logs/software/crash/` | 三类日志，按月分目录；开关默认全关，旧根日志不迁移但纳入清理（[`modules/logging.md`](modules/logging.md)） |
| `bench-history.csv` | 测速历史（UTF-8 BOM，Excel 友好；按 `historyRuns` 裁到最近 N 次） |

## 6. 范围清单（做 / 不做）

**做**：Avalonia 四区（引擎 + 模型 + 参数卡 + 启动/停止/测速/监控/日志/状态）；枚举引擎与模型；
引擎↔模型按格式对应；读同名 `.txt`（只读、内存规范化、路径重写），无则用默认参数；
确认（显示真实命令）→ 启动 → 流式日志 → 停止（清进程树）；每模型环境变量（编辑 + 启动注入）；
主窗内测速页（三级基准矩阵 + 逐段速度曲线 + 历史趋势折线 + 历史 CSV）与性能监控页（另可选独立壳）；
关窗缩托盘 + 托盘菜单与隐藏时排队通知（恢复主窗后回显：测速完成 / 引擎异常退出）；空态与错误友好提示；
可配置、默认全关的引擎/软件/崩溃日志与当前 RunId 导出；`config.json`。

**不做**：其他引擎（接口预留）；多实例并发；自动下载；直接启动模式；参数编辑（只读）；桌面壳之外。

> AI生成
