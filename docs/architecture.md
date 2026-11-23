# 架构与方案

> 读者：新接手的人、评审者。想先弄清「这东西是什么、边界在哪、怎么分层」时读这一篇。
> 覆盖源码：全局（`LlmLauncher/` 整体结构与启动流程）。
> 校对：5c30ae2（AR-07 后复校：EngineCapabilities 拆分日志、stream、metrics 与参数策略）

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
以及参考项目 `llama-monitor` 的 tee 代理 / live-gen 实时落盘 / 复活狗 / 上下文占用率（只取「电脑性能 + 面板读数」形态）。

**设计原则**：
- 引擎 = 可执行文件（按 `exe名` 识别，**不依赖目录名**）；
- 模型 = 文件，不同引擎对应不同格式；
- 参数文件 = **只读**（原文件永不改写，只在内存里规范化）；
- **best-effort**：配置缺失 / 参数文件缺失 / 读失败都**不 crash**，降级 + 提示；
- **引擎 ↔ 模型匹配**：选引擎后，模型列表只显示该引擎支持的格式。

## 1. 分层

```
┌──────────────────────────────────────────────┐
│  WinForm UI (MainForm / BenchForm / MonitorForm / EnvDialog)
└───────────────┬──────────────────────────────┘
                │ 事件 / 调用
┌───────────────▼──────────────────────────────┐
│  服务层 Core（纯逻辑，不引用 System.Windows.Forms）
└───┬────────────────────────────────┬─────────┘
    │ 读文件 / 起进程                 │
┌───▼──────────────┐          ┌──────▼────────────┐
│ 引擎目录/模型目录  │          │ 子进程 llama-server │
│ (仓库外，绝对路径) │          │ / ninfer-serve      │
└──────────────────┘          └─────────────────────┘
```

**UI 只做「选 + 显示」，全部逻辑在 `3.功能实现/`**；`3.功能实现/` 不引用 `System.Windows.Forms`。本版本只做**文件系统 + 进程**（无网络）。

## 2. 工程结构

```
llm-launcher/                    # 仓库根（**只放启动器本身**）
├── LlmLauncher/                 # 本工程（进 git）
│   ├── LlmLauncher.csproj · LlmLauncher.slnx · Directory.Build.props（TreatWarningsAsErrors，见下）
│   ├── Program.cs
│   ├── config.json（本机，不进 git）· config.json.example（模板，进 git，见下）
│   ├── 1.窗体界面/              # MainForm.cs / MainForm.Designer.cs（.resx 已删——图标资源已改嵌入资源，见下）
│   │                            #   BenchForm / MonitorForm / EnvDialog 各自的 .cs + .Designer.cs（功能与界面分层）
│   │                            #   ThemedButton.cs · IconService.cs = 窗体间共用 UI 件（自绘描边按钮 / 嵌入图标加载）
│   ├── 2.全局变量/              # Engine.cs · EngineCapabilities.cs · Model.cs · Param.cs
│   ├── 3.功能实现/              # 五个模块子目录，见下表
│   │   ├── 1.配置与状态/        # ConfigService.cs · UiState.cs
│   │   ├── 2.引擎与模型/        # CatalogService.cs · CatalogSnapshot.cs · EngineService.cs · ModelService.cs · ParamService.cs
│   │   ├── 3.启动与日志/        # LaunchPlan.cs · LauncherService.cs · EngineOutputHub.cs · LogFile.cs · LaunchProbe.cs · LogClassify.cs
│   │   ├── 4.测速基准/          # BenchmarkService.cs · BenchmarkRunner.cs · CorpusGen.cs
│   │   └── 5.性能监控/          # SystemSampler.cs · EngineMetrics.cs · LiveGenParser.cs
│   ├── Assets/Icons/            # 图标：SVG 设计源 → build_icons.py 出多尺寸 PNG/ICO；*.ico 嵌入 exe 资源
│   └── bench-history.csv        # 测速历史（运行时生成，git 忽略）
├── docs/                        # 本目录（文档主体）
└── AGENTS.md                    # 入口
```

**`3.功能实现/` 文件一览**（分组对齐 `docs/modules/` 的四个主题文档 + 配置状态）：

| 文件 | 职责 | 详见 |
|---|---|---|
| `1.配置与状态/ConfigService.cs` | 配置读取 + AppRoot 定位 + 运行覆盖兼容读取 | [`reference/config.md`](reference/config.md) |
| `1.配置与状态/RuntimeOverrideStore.cs` | 模型环境变量运行覆盖；原子写 + 跨进程锁 | [`reference/config.md`](reference/config.md) |
| `1.配置与状态/UiState.cs` | 界面状态（上次引擎/模型选择）读写 `ui-state.json` | [`reference/config.md`](reference/config.md) |
| `2.引擎与模型/EngineService.cs` | 引擎枚举（按已知 exe 名递归找） | [`modules/discovery.md`](modules/discovery.md) |
| `2.引擎与模型/ModelService.cs` | 模型枚举（递归）+ 格式判定 + 引擎对应 | [`modules/discovery.md`](modules/discovery.md) |
| `2.引擎与模型/CatalogService.cs` | 后台扫描门面：一次遍历模型根并合并配置/引擎/模型诊断 | [`modules/discovery.md`](modules/discovery.md) |
| `2.引擎与模型/CatalogSnapshot.cs` | 一次刷新的不可变引擎/模型/参数档/诊断快照 | [`modules/discovery.md`](modules/discovery.md) |
| `2.引擎与模型/ParamService.cs` | 同名 `.txt` 读取 + 规范化 | [`reference/params.md`](reference/params.md) |
| `2.全局变量/EngineCapabilities.cs` | 冻结参数策略、日志 parser、stream、metrics、WebUI 与 flags | [`modules/discovery.md`](modules/discovery.md) |
| `3.启动与日志/LaunchPlan.cs` | 不可变启动计划 + ActiveRun/RunId + 参数构建 + 端点/API key/能力快照 | [`modules/launch.md`](modules/launch.md) |
| `3.启动与日志/LauncherService.cs` | Process + 环境注入 + 日志 + 停止 | [`modules/launch.md`](modules/launch.md) |
| `3.启动与日志/EngineOutputHub.cs` | 当前会话有界原文、Seq/等级、订阅分发与唯一实时解析快照 | [`modules/launch.md`](modules/launch.md) |
| `3.启动与日志/LogFile.cs` | 引擎输出落盘 `logs/engine-<时间戳>.log`，只留最近 10 个 | [`modules/launch.md`](modules/launch.md) |
| `3.启动与日志/LaunchProbe.cs` | 命令行探测静态纯函数（host/port、api-key、端口占用、网页对话地址） | [`ui/main-form.md`](ui/main-form.md) |
| `3.启动与日志/LogClassify.cs` | 引擎行只分级一次；UI 把等级映射为颜色 | [`modules/launch.md`](modules/launch.md) |
| `4.测速基准/BenchmarkService.cs` | 单请求测速 + 按 RunId 查询 Hub / `req#` 行解析 | [`modules/bench.md`](modules/bench.md) |
| `4.测速基准/BenchmarkRunner.cs` | 场景编排（预热/语料/阶梯/并发/复用/换页/CSV） | [`modules/bench.md`](modules/bench.md) |
| `4.测速基准/CorpusGen.cs` | 三语料生成（数数字 / 随机四位数 / 散文） | [`modules/bench.md`](modules/bench.md) |
| `5.性能监控/SystemSampler.cs` | 硬件采样（每秒读 CPU/内存/GPU 传感器） | [`modules/monitor.md`](modules/monitor.md) |
| `5.性能监控/EngineMetrics.cs` | 引擎自报读数（`GET /metrics`，按 `MetricsSchema.Strata/Basalt` 解析） | [`modules/monitor.md`](modules/monitor.md) |
| `5.性能监控/LiveGenParser.cs` | 解析引擎控制台行拿 tok/s / prefill / draft / 首 token 延迟 | [`modules/monitor.md`](modules/monitor.md) |

**共用 UI 件在 `1.窗体界面/`**（UI 层内部共享，不违反「`3.功能实现/` 不引用 WinForms」的方向规则）：
`ThemedButton.cs` = 自绘描边按钮（主窗 + 测速窗共用，深色模式接管边框绘制后的唯一解，见
[`ui/main-form.md`](ui/main-form.md) §1）；`IconService.cs` = 从嵌入资源加载应用/托盘图标
（**单份加载并缓存**——每处各 `new Icon(...)` 会重复吃 GDI 句柄，长跑泄漏）；
`UiThread.cs` = 后台线程→UI 线程投递守卫（已释放→静默丢弃 / UI 线程直接执行 / 其它线程 `BeginInvoke`），
各窗体的私有 `Ui()` 只是它的一行委托。

**exe 定位**：`config.json` 的 `exe路径` 优先；留空则按 `exe名` 递归搜索，命中多个时取**字典序第一个**并警告。
同名 exe 重名问题真实存在（引擎目录下同名 exe 各有一份、字节不同），
所以各引擎的 `exe路径` 显式钉到具体目录。

> **引擎与模型不在仓库内**：本机放在 `C:\Local_Llm\engines` / `C:\Local_Llm\models`，由 `config.json` 的
> `引擎目录` / `模型目录` / `模板目录` 三个绝对路径键指向。仓库根只留 `LlmLauncher/` 与 `docs/`。
> `.gitignore` 仍留着 `engines/` `models/` 两条规则，是防止大文件被误放回仓库的兜底。

## 3. 技术栈与运行环境

| 层 | 选型 | 说明 |
|---|---|---|
| 语言/框架 | C#，.NET 10（10.0.401），WinForms | TFM `net10.0-windows`（`UseWindowsForms=true` 必须带 `-windows`，否则 NETSDK1136） |
| 架构 | x64 | 引擎为 `.exe`，避免 AnyCPU 32 位问题 |
| UI | WinForms 标准控件 | 无第三方控件库 |
| 配置 | `System.Text.Json` | 强类型反序列化 |
| 参数 | `File.ReadAllText`（UTF-8） | 只读 `.txt`；**绝不写回** |
| 进程 | `System.Diagnostics.Process` | 启动 / 停 / 流式日志 |
| 硬件传感器 | `LibreHardwareMonitorLib` **0.9.6** | 监控窗数据源；**唯一的 NuGet 包** |
| 测试 | 无（`Tests/` 不恢复） | 交付判据 = `dotnet build` 0 警告 0 错误 + 功能验证 |

**依赖极简**：.NET 标准库 + WinForms + 1 个 NuGet 包。引 LHM 是为了**进程内读传感器**，
而不是每秒 spawn `nvidia-smi`（后者在 WinExe 下每秒闪一个黑窗）。详见 [`decisions.md`](decisions.md)。

**编码与行尾**：全程 UTF-8。真实 `.txt` 是 **CRLF 且行尾可能带空格**，解析时每个 token 先 `Trim()`。

**`ImplicitUsings` 已关闭** → 每个 `.cs` 文件顶部都要显式写 `using`。

**`Directory.Build.props`**：`TreatWarningsAsErrors=true`，把「0 警告」由构建强制
（否则 CS8602 这类可空警告会一路留到交付）。放在 `LlmLauncher/` 而**不是仓库根** —— 仓库根的 props 会沿目录树被引擎目录下 vendored
的第三方源码继承，不该拿本项目的规则去卡它们。

## 4. 端到端启动流程

0. `Program.cs` 最前面拦 `--selftest`：不建窗口、直接跑解析器/目录快照/参数/启动计划断言后退出（见 [`ui/main-form.md`](ui/main-form.md) §8.1）；
   否则做**单实例**判定：已有一个实例在跑 → 叫醒它（`ShowFromTray`）后自己立即退出；
   否则进入 `Application.Run`。详见 [`ui/main-form.md`](ui/main-form.md) §8。
0.1 `RefreshAll` 在后台建立 `CatalogSnapshot`：一次扫描模型根，缓存模型元信息/参数档，
    以 generation + 取消令牌只发布最新结果；旧列表在扫描期间保持可用。详见 [`modules/discovery.md`](modules/discovery.md)。
1. UI 点**启动** → 校验选中项 → 生成不可变 `LaunchPlan` 并弹确认框。
2. 确认后 → 检查 exe / 模型文件存在 → 启动前端口占用预检（`TcpListener` try-listen）。
3. `Process` 启动（重定向输出先记 `[cmd]`，再写入当前 `RunId` 的 `EngineOutputHub` 环形缓冲）。
4. 主窗按显示游标批量读取 Hub；监控读同一会话的解析快照，测速按 `RunId` 查询原始行。
5. 按 `RunId` 探活 host:port（最多 30s，**只改状态行；探活失败不算启动失败**）。
6. 点**停止** → `StopAsync`（后台执行，UI 不卡）→ `taskkill /F /T` → 兜底 `Kill(entireProcessTree: true)` →
   确认退出才恢复按钮；失败保留进程并提示。
7. 进程自行退出 → 日志写退出码 → 恢复按钮。
8. 失败（exe/模型缺失、参数错、已在运行）→ 明确提示，UI 状态恢复，**不 crash、不阻塞**。
9. 关闭窗口时若引擎仍在跑 → 弹框确认 → 禁用窗口并后台停止 → 成功后才关闭（不留占显存的孤儿进程）。

> 线程：记录发布在引擎读线程，Hub 以 `RunId + Seq` 串行化并逐订阅者隔离异常；UI 不逐行投递，
> 由 timer 按视图游标批量刷新。测速窗绑定启动时的 `RunId + LaunchPlan`；
> 监控窗跟随最新 `ActiveRun`，但解析读数始终来自 Hub。

## 5. 运行时旁生文件

都在 **AppRoot**（`config.json` 所在目录，即 `LlmLauncher/`），**均不进仓库**：

| 文件 | 内容 |
|---|---|
| `ui-state.json` | 界面状态（上次引擎/模型选择）；丢了无害 |
| `runtime-overrides.json` | 程序可写的模型环境变量覆盖；`config.json` 保持只读 |
| `runtime-overrides.json.bak` | 运行覆盖的上一版备份 |
| `runtime-overrides.json.lock` | 跨进程保存锁文件 |
| `config.json.bak*` | 旧版本遗留备份，不再由当前保存流程创建 |
| `logs/engine-<时间戳>.log` | 引擎输出副本，只留最近 10 个 |
| `bench-history.csv` | 测速历史（UTF-8 BOM，Excel 友好；按 `historyRuns` 裁到最近 N 次） |

## 6. 范围清单（做 / 不做）

**做**：WinForm 四区（引擎 + 模型 + 参数卡 + 启动/停止/测速/监控/日志/状态）；枚举引擎与模型；
引擎↔模型按格式对应；读同名 `.txt`（只读、内存规范化、路径重写），无则用默认参数；
确认（显示真实命令）→ 启动 → 流式日志 → 停止（清进程树）；每模型环境变量（编辑 + 启动注入）；
独立测速窗（三级基准矩阵 + 逐段速度曲线 + 历史趋势折线 + 历史 CSV）；独立性能监控窗；
关窗缩托盘 + 托盘菜单与气泡播报（测速完成 / 引擎异常退出）；空态与错误友好提示；`config.json`。

**不做**：其他引擎（接口预留）；多实例并发；自动下载；直接启动模式；参数编辑（只读）；桌面壳之外。

> AI生成
