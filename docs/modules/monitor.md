# 模块：性能监控页采样与实时读数

> 读者：要看硬件占用/余量、实时 tok/s、prefill、draft 命中、模型存活时间的人。
> 覆盖源码：`LlmLauncher.App/Views/MonitorPanel.axaml`、`LlmLauncher.App/Views/MonitorPanel.axaml.cs`、`LlmLauncher.App/Views/MonitorWindow.axaml`、`LlmLauncher.App/Views/MonitorWindow.axaml.cs`、`LlmLauncher.Core/Monitor/SystemSampler.cs`、`LlmLauncher.Core/Monitor/EngineMetrics.cs`、`LlmLauncher.Core/Monitor/LiveGenParser.cs`、`LlmLauncher.Core/Launch/EngineOutputHub.cs`、`LlmLauncher.Core/Data/EngineCapabilities.cs`、`LlmLauncher.App/ViewModels/MonitorViewModel.cs`、`LlmLauncher.App/Controls/MetricBar.cs`
> 校对：a8ebc01（2026-12-15 隐藏态计量实现后复校）

## 0. 一句话

三条独立数据源由 `MonitorViewModel` 合成：有视图时，1 秒 `DispatcherTimer` 刷新面板；无视图但会话仍运行时，该 timer 只积分能耗；无视图且无活动会话时停止。硬件采样器按可见性与会话状态调整节拍：

| 路 | 来源 | 采样 | 覆盖 |
|---|---|---|---|
| 硬件 | `SystemSampler`（进程内 LHM 传感器） | **有视图且会话在跑 1s / 只有视图 2s / 隐藏但会话运行 3s / 隐藏且无会话时暂停** | CPU/内存/GPU/显存/温度/功耗/**磁盘读写/PCIe 吞吐**，**所有引擎**（引擎没启动也有） |
| 实时 | `EngineOutputHub` 托管的 `LiveGenParser` 快照 | 引擎行到达时解析 | tok/s / prefill / draft 命中 |
| 引擎自报 | `EngineMetrics`（`GET /metrics`） | 后台线程 1s | Strata/Basalt 默认 JSON；llama.cpp 需显式启用 Prometheus。可读字段见 §3 |

**监控面板不依赖服务运行** —— 未启动时照常看 CPU / 内存 / GPU，那正是它的一半用途。
第三路不可用时对应瓷砖显「—」；**原因只在页面级 Alert 说明一次**（「服务未运行 · 仅显示本机采样」／「该引擎无 /metrics」／
「引擎 /metrics 读取失败」（保留真实 `e.Error`）／「该引擎的 /metrics 不提供请求记录」／「部分硬件读数不可用」），
格内只保留 `—` 或极短原因（管理员锁图标）。不报错、不影响另外两路。
**磁盘与 PCIe 速率两条路都有**（本机 LHM 采 + 引擎自报），本机优先 —— 引擎没启动时这两格照样有数（§1.1）。


## 1. `SystemSampler` —— 硬件采样

传感器侧的 NuGet 依赖：`LibreHardwareMonitorLib` **0.9.6**（UI 侧另有 Avalonia / Arc 11 包）。

> ⚠️ **必须 ≥0.9.6**：0.9.5 打不开 PawnIO 2.x，CPU 温度/功耗恒 0（管理员也一样）。
> 且它**不 P/Invoke `PawnIOLib.dll`**，直接 `CreateFile` 设备 —— 「预加载 DLL 就能修」是错方向。

选它而不是每秒 spawn `nvidia-smi`：后者在 WinExe 下每秒闪一个黑窗，
而 LHM 在进程内读传感器，无子进程、无窗口。

**节拍三档（实测依据）**：LHM 全量 `Update()` 在 1 秒节拍下占单核 **12~14 个点**（监控页开着的整进程 CPU 18~21%），降到 2 秒后是 **9.5%**。所以 1 秒只留给「有视图 + 会话在跑」——那时读数要和 tok/s 对齐；只是看硬件时 2 秒足够。

**线程模型**：后台线程 `Loop`（`IsBackground = true`，`Name = "sys-sampler"`）按可见性 `Update()` 传感器 —— 监控页或独立壳打开时 1 秒一次，没人看时降到 3 秒（IR-09；只服务电费积分，`EnergyMeter` 按时间戳差积分，精度不受影响），
**没有视图也没有运行会话时整段跳过 `Update()`**（P1，线程只等待，不碰 LHM）；视图或会话重新出现时用 `AutoResetEvent` 立即唤醒，不用等满 3 秒。
UI 只读快照。`_pc` **惰性打开**：`Open()` 失败要能重试（失败后 5s 再试，别空转），
非 NVIDIA / 无驱动也不抛给 UI。

> ⚠️ **同进程只许有一个「带 CPU 组」的 `Computer`，且 `Close()` 是毒药**：LHM 的 `Ring0` 是**进程级共享**状态，
> **任何** `Computer.Close()` 都会把它关掉 —— 同进程里还活着的采样 `Computer` 之后每次 `hw.Update()` 都抛
> `NullReferenceException` 且**永不恢复**（面板整排「—」、底栏只剩一句 NRE、「未检测到 GPU」）。
> 所以「启动前显存预检」`ProbeVram` 的那只 GPU 专用 `Computer` **只开一次、进程内复用、绝不 `Close()`**
> （实测：CPU 组实例被关掉后它照样读，它自己不关就谁也伤不到；代价是这一个驱动句柄留到进程退出）。
> 动这里之前先读 `SystemSampler.cs` 里 `_probe` 的注释。

```csharp
// 接口草图，非源码副本
public readonly record struct Snapshot(
    double? CpuLoadPct, double? CpuTempC, double? CpuPowerW,
    double? MemUsedGb, double? MemTotalGb,
    double? GpuLoadPct, double? GpuMemUsedMib, double? GpuMemTotalMib,
    double? GpuTempC, double? GpuPowerW, string? GpuName,
    double? DiskReadMbs, double? DiskWriteMbs, double? PcieRxMbs, double? PcieTxMbs,
    bool Available, string? Error);
```

**读不到的项一律 `null`，绝不用 0 顶替**。`Read()` 不阻塞（采样线程没跟上时给的是上一帧）。

**GPU 风扇 / 核心频率 / 显存温度**（`GpuFanPct` / `GpuClockMhz` / `GpuMemTempC`）在同一只 `_pc` 上读，
分别取 `SensorType.Fan` 名字含 `Fan`、`Clock` 精确 `GPU Core`（不是 `GPU Memory`）、
`Temperature` 含 `Memory Junction`（没有退 `Hot Spot`）。**风扇的 0 是真值**（停转），
不能套 CPU 温度那条 `>0` 守卫 —— 这是本项目「0 不顶替 null」规则的第二个例外，理由不同：
CPU 那个 0 是 PawnIO 不通的假零，风扇这个 0 是显卡真的停转。

### 1.1 磁盘与 PCIe —— 本机就能采，不必等引擎

这两项原先只有引擎自报（`GET /metrics`），于是非 strata 引擎、或引擎没启动时恒「—」。
现在同一台机器的 `SystemSampler` 自己采，**面板不依赖服务在跑**：

| 读数 | LHM 传感器 | 权限 | 口径 |
|---|---|---|---|
| SSD 温度 | Storage 组 `SensorType.Temperature` 的 **`Composite Temperature`** | **需要管理员** | 只取复合温度；`Warning` / `Critical Temperature` 是**告警阈值不是读数**（SN770 的 87 ℃ 就是阈值，实测 CrystalDiskInfo 同机为 45 ℃），名字带 Warning/Critical/Threshold 一律跳过，退化路径取最低值。多盘取最热 |
| 磁盘读/写 | `HardwareType.Storage` 的 `SensorType.Throughput`：`Read Rate` / `Write Rate` | **需要管理员**（SMART 走物理盘句柄，非管理员枚举不到盘） | 每个物理盘一条，**全盘相加** = `psutil.disk_io_counters()` 的合计口径 |
| PCIe 收发 | GPU 的 `SensorType.Throughput`：`GPU PCIe Rx` / `GPU PCIe Tx` | 不需要 | 单卡；多卡只取第一张 |

**单位是字节/秒，不是 MiB/s** —— 换算（`/1048576`）在 `SystemSampler` 的返回处一次做完，
面板拿到的就是 MiB/s，与 `EngineMetrics` 的 KB/1024 同一量级。

> 别被 `EngineMetrics` 旧注释误导：LHM 0.9.6 **有** `SensorType.Throughput`，GPU 的 PCIe 收发实测出数。
> 「LHM 没有 Throughput 传感器」是错的。
>
> 非管理员下 Storage 组为空 → 磁盘回退引擎自报（strata 有），PCIe 仍由本机供给。
> 所以「磁盘恒 —」最可能是没以管理员运行，而不是没开引擎。

> **CPU 温度 / 功耗额外加 `> 0` 守卫**：PawnIO 不通时 LHM 返回 **0 而非 null**。
> 这是本项目「null 不用 0 顶替」规则的唯一例外补丁。

### 1.2 内存「可用」

LHM 的 `Total Memory` 节点给 `Memory Used` 与 `Memory Available` 两个 `Data` 传感器（单位 GB）。
`Snapshot.MemAvailGb` 直接取 Available —— 那是 Windows 的「可用」（含 standby），
比 `总量 − 已用` 更贴近任务管理器那一栏；拿不到时面板才退回相减。
`MemTotalGb` 在 LHM 不给总量时用 `Used + Available` 拼出来。

### 1.3 一次性显存探测（启动前预算）

`SystemSampler.ProbeVram()` 是**静态**方法，与采样线程无关：它复用一个**进程内单例**的 GPU 专用 LHM
`Computer`（`_probe`，只开一次、**绝不** `Close()`——原因见本页开头的 ⚠️ 框），读
`GPU Memory Total/Used`（SmallData，MiB），返回 `(FreeMib, TotalMib)?`。
不复用采样线程，因为那条线程归监控页 —— 监控页没在采样时它压根不存在，而启动前的检查必须永远可用。

耗时实测约 **250 ms**，所以只放在「确认启动」这种本来就停下来的路口（见
[`../ui/main-form.md`](../ui/main-form.md) §5.1）。读不到一律返回 `null`（无显卡 / 驱动不给 SmallData /
LHM 打不开）→ 调用方不显示那一行，**绝不让预算检查挡住启动**。

## 2. `LiveGenParser` —— 实时 tok/s / prefill / draft

数据源是**引擎控制台行**（`LauncherService` 写入 `EngineOutputHub`），不额外开 HTTP 轮询。
每个 `RunId` 只有一份 `LiveGenParser`；主窗指标条和监控页都读同一份字段快照，不各喂一份。
parser 按冻结能力 `EngineCapabilities.LogParser` 严格选择
`None/Llama/NInfer/Strata/Basalt` 五族之一；不再从一个 bool 或格式名临时猜。

> **Strata 走 llama 族这一支**（`模型格式 = strata` ≠ `ninfer`）。但它的格式串与 llama.cpp 无交集，
> 所以是在 `FeedLlama` 里**并列加一组规则**，不是塞进既有正则。Strata 的读数来自 `serve/server.py`
> **自己的 stdout**（引擎子进程的 stdout 被 `_pump` 吞掉、stderr 写进 cfg 的 `log` 文件，都到不了启动器）。
> 两种行：进度行约 **1s** 一条（`[strata] <phase>: N of max M tokens, X tok/s, K s`，phase ∈
> `thinking` / `answering` / `writing a tool call: <名>` / `tool call complete` → 实时 tok/s，标 `Live`）；
> 请求末行（`[strata] request ... prefill X tok/s decode Y tok/s`，**要 `STRATA_REQUEST_LINES=1` 才打**
> → prefill，标 `LastRequest`）。
> **Strata 的 draft 命中率取不到** —— 只在 HTTP 响应的 `timings.draft_n/draft_n_accepted` 里，
> 控制台行不含 → 面板该瓷砖对 Strata 恒为 `—`，这是引擎不吐而非解析失败。

| 属性 | 含义 |
|---|---|
| `TokSPerSec` / `TokSFreshness` / `TokSAt` | 实时生成速度（tok/s）+ 新鲜度 + 时刻 |
| `PrefillTokSPerSec` / `PrefillFreshness` / `PrefillAt` / `PrefillTokens` | prefill 速度 + 新鲜度 + 时刻 + token 数 |
| `PrefillMs` | **首 token 延迟**（毫秒）。与上两者同源同行，共用 `PrefillFreshness`/`PrefillAt` |
| `DraftPct` / `DraftAccepted` / `DraftGenerated` / `DraftFreshness` | 投机接受率与计数 |

**新鲜度**（`Freshness`）：
- `Live` = 引擎**周期性**打印的实时窗口（llama 的 `n_gen=… tg=… t/s, tg_3s=…` 每次 decode 刷新；
  Strata 的 `thinking/answering` 进度行约 1s 一条）；
- `LastRequest` = **只在该请求结束时打印一次**（llama.cpp 的 prefill 只在请求结束行出现 ——
  长 prompt 全程无中间进度行；NInfer 的 prefill / draft 也是请求末一行；
  Strata 的 `prefill` 同理）；
- `None` = 本族不产这个读数。

**正则**（全部 `RegexOptions.Compiled`，**一律不 `^` 锚定**）：

| 族 | 读数 | 正则 |
|---|---|---|
| llama | 实时 tok/s | `n_gen\s*=\s*(\d+),\s*tg\s*=\s*([\d.]+)\s*t/s,\s*tg_3s\s*=\s*([\d.]+)\s*t/s` |
| llama | draft 接受 | `draft acceptance\s*=\s*([\d.]+)\s*\(\s*([\d,]+)\s*accepted\s*/\s*([\d,]+)\s*generated\s*\)` |
| llama | draft 计数 | `accepted\s+(\d+)/(\d+)\s+draft tokens` |
| llama | prefill + 首 token | `prompt eval time\s*=\s*([\d.]+)\s*ms\s*/\s*([\d,]+)\s*tokens\s*\(\s*[\d.]+\s*ms per token,\s*([\d.]+)\s*tokens per second\)`（组 1 = 毫秒，组 2 = token，组 3 = token/s） |
| Strata | 实时 tok/s | `\[strata\]\s.*?\d[\d,]*\s+of max\s+\d[\d,]*\s+tokens,\s+([\d.]+)\s+tok/s` |
| Strata | prefill + 首 token | `\[strata\]\s+request prompt\s+(\d[\d,]*)\s+cached\s+(\d[\d,]*)\s+output\s+\d[\d,]*\s+prompt_read\s+([\d.]+)\s+ms\s+total\s+([\d.]+)\s+ms\s+prefill\s+([\d.]+)\s+tok/s\s+decode\s+[\d.]+\s+tok/s`（组 3 = `prompt_read` 毫秒） |
| NInfer | decode | `\|\s*decode\s+([\d.]+)\s*tok/s` |
| NInfer | prefill | `\|\s*prefill\s+([\d.]+)\s*tok/s\s*\(\s*([\d,]+)\s*tok\)` |
| NInfer | mtp 接受 | `mtp accepted\s+([\d,]+)/([\d,]+)` |
| NInfer | mixed 接受 | `mixed speculation accepted\s+([\d,]+)/([\d,]+)` |
| Basalt | 读取进度 | `\[server\]\s+\S+\s+read\s+pp=(\d[\d,]*)(?:/(\d[\d,]*))?...` |
| Basalt | 实时合计 | `\[server\]\s+live\b...\btotal\s+([\d.]+)t/s` |
| Basalt | 请求末行 | `\[server\]\s+\S+\s+done\s+pp=...tg=...acc=...ttft=...hit=...` |

> Strata 的 phase 段用 `.*?` 吸收（`writing a tool call: <名>` 含冒号，钉不死），只锚尾部
> 无歧义的 `N of max M tokens, X tok/s`。`done:` 行（`[strata] done: 120 tokens in 10 s (20.0 tok/s)`）
> **故意不匹配** —— 它没有 `of max` 结构，是全程均值而非瞬时窗口，命中会覆盖掉最后一条实时读数。
> Strata 的 prefill token 数取 `prompt − cached`（缓存命中部分没被重新处理，与 llama.cpp 口径一致）。

**首 token 延迟（`PrefillMs`）就是 prefill 那一行里的毫秒数**，不需要新数据源：
llama.cpp 取 `prompt eval time = 412.16 ms`、Strata 取 `prompt_read 5472 ms`（`total` 是整个请求，不取）、
Basalt 取 done 行的 `ttft=15.0s`。
NInfer 的窗口行只有「速率 + token 数」，用 `tokens / tok/s × 1000` 折算 —— 同一批 token 的吞吐 × 数量，
四族都是**请求/窗口粒度**，所以新鲜度跟着 prefill 走（多为 `LastRequest`）。

> ⚠️ **不 `^` 锚定**：引擎行带时间戳 + 级别前缀（`2026-10-08 09:55:13.353  INFO  …`），
> 锚定会**静默失配**。数字可能带千分位逗号，剥掉后再 `double.Parse(InvariantCulture)`。

## 3. `EngineMetrics` —— 引擎自报（按 schema）

照 `SystemSampler` 的骨架：后台线程 + 锁 + 快照 + `ManualResetEventSlim`，UI 只 `Read()`。

```csharp
public EngineMetrics(string host, int port, string? apiKey, MetricsSchema schema);
public readonly record struct Snapshot(
    string? State, string? Phase,
    long? PromptRead, long? PromptTotal, long? PromptTokens, long? Generated,
    double? TokSPerSec, double? PrefillTokSPerSec, long? MaxTokens,
    long? MaxContext, double? LoadPercent, double? LoadGib,
    long? ExpertSlots, long? ExpertTotal, double? ExpertCacheMib, double? ExpertCacheFullMib, double? SpillMib,
    double? GpuPowerW, double? GpuPowerLimitW, int? PcieGen, int? PcieWidth,
    double? PcieRxMbs, double? PcieTxMbs, double? DiskReadMbs, double? DiskWriteMbs,
    bool Available, string? Error = null);
```

`MonitorViewModel` 只在 `EngineCapabilities.Metrics` 非 `None` 时创建轮询线程；`None` 根本不发 `/metrics`，不会每 5 秒撞一次 404。Strata/Basalt 使用 JSON schema；llama.cpp 只有显式设 `metrics格式=prometheus` 且启动参数带 `--metrics` 时才走 Prometheus 文本解析，限于瞬时速度与 KV 填充，其他字段保持 null。JSON schema 明确选择 `hardware.gpus[0]` 或顶层字段路径；测速的差分读数见[测速模块](bench.md) §6.7。

**为什么自己读 `/metrics` 而不搬 strata 的 `telemetry.py`**：后者用 ctypes 直连 `nvml.dll` + psutil
自己采一遍硬件，而启动器已经有 LHM 了。这里只取引擎侧的语义读数 —— 模型状态、上下文占用、
专家缓存、功耗上限，以及 PCIe 的代数/宽度（LHM 只出吞吐，不出 link 规格）。
速率类（磁盘读/写、PCIe 收发）本机也采得到，见 §1.1，**本机优先、引擎兜底**。

> ⚠️ **必须带 `Accept: application/json`**：`serve/server.py` 的 `/metrics` 在 `Accept` 含 `text/plain`
> 或 `openmetrics`、或 query 含 `format=prometheus` 时走 Prometheus 文本分支（`serve/prometheus.py`
> 的 `wants_prometheus`），不带这个头就拿到一坨非 JSON。
> 鉴权只在引擎设了 `--api-key` 时才要：`Authorization: Bearer <key>` 或 `x-api-key`，空 key 直接放行。
> 401 说明启动器的 key 与引擎不一致，`EngineMetrics` 会把它记进 `Snapshot.Error`，面板底栏照抄原因。

> Basalt 与 Strata 的 JSON 不是同一 schema：功耗/PCIe 在 `hardware.gpus[0]`；加载进度在 `live.load`
> （仅 `kind == weights` 带 percent/gib）；专家总槽位在 `engine.expert_total`，落盘专家在 `engine.spill.bytes`。
> 取法按「先每卡、再顶层」两级，缺失保持 null。

**失败即整帧置空，绝不沿用上一帧**：连不上 / 404 / 解析失败 / 顶层没有 `live` 块 —— 一律 `Snapshot.None`。
死进程的读数一分钟都不该留在屏幕上。失败后退避到 **5s** 一次（不提供该端点的引擎，
不该每秒撞一次）。

**`live` 块与 counter 的区别**（容易踩）：`LiveGenParser.cs` 的类注释写过「`/metrics` 的 counter
在请求结束前不更新，不能做实时读数」—— 那说的是**计数器类**指标；`live` 块是引擎每帧现填的状态，
`s.engine == generating` 时 `tok_s` 就是实时值，可以用。

**`requests[]`（最近请求表）**：strata 家族的 `/metrics` 顶层还带 `requests`（最近 12 条，最新在前，引擎侧保留 500 条），
每条有 `time` / `duration_s` / `finish` / `prompt_tokens` / `reused` / `output_tokens` /
`prompt_ms`（首字）/ `decode_tok_s`。JSON 分支把它读成 `EngineMetrics.RequestRecord` 列表塞进
`Snapshot.Requests`；**Prometheus 分支与没有该字段的引擎一律 null**，面板整表降级成一行原因，
不逐格「—」，也不拿控制台行去拼（口径不同，拼出来是假数据）。

## 4. `MonitorPanel` 显示

面板是**主窗监控页与独立壳共用的 `UserControl`**：最外一层 `Grid RowDefinitions="Auto,*"` —— 第 0 行左是电费胶囊
（`Border.status-pill info` + Zap 图标 + `EnergyText`，`HasEnergy=false` 时整枚隐藏），右是独立壳专用的「置顶 / 清峰值 / 复位」
（`x:Name="WindowActions"`，只有独立壳用 `ShowWindowActions="True"` 打开，主窗内嵌时整行不可见）；第 1 行是唯一的 `ScrollViewer`。
几何只属于独立壳（`WindowGeometry` 写 `ui-state.json` 的「监控窗」键），主窗页不存几何；瓷砖下标常量 `T_STATE=0 … T_SSD=19`（20 块，位置与下标无关）。

| 区域 | 内容 |
|---|---|
| 页面级 Alert | 一次归因（#49）：无会话 Info「服务未运行 · 仅显示本机采样」；运行中无 `/metrics` Warning「该引擎无 /metrics」；读失败 Warning「引擎 /metrics 读取失败」并保留 `e.Error` 原文；有 `/metrics` 无 `requests` 字段 Info「该引擎的 /metrics 不提供请求记录」；缺管理员 Warning「部分硬件读数不可用」。同一原因不在格内重复 |
| 模型栏 | 5 卡 `Grid ColumnDefinitions="1.4*,*,*,*,*"`：**模型状态**（64 px `arc:Gauge` 环心百分比 + 右侧上下两行：状态值 + 进度小字，无火花条；无会话/无进度时环心与状态显示 `—`，模型存活时间在卡右上角 `Tiles[15]`）/ 解码速度 `T_TPS` / Prefill 速度 `T_PREFILL` / Draft 命中 `T_DRAFT`（数值 + 8 px `MetricBar` 火花条）/ **上下文**（76 px 环 + 值 + 小字） |
| 硬件占用 | 标题 + 右侧「1 秒刷新」；`arc:TilePanel x:Name="HardwareTilePanel"` **5 张环卡**（CPU 占用 / GPU 利用率 / 内存 / 显存 / GPU 风扇），每卡 = 左上标题 + 居中 92 px 环 + 环心百分比 + 环下单行小字（峰值 / 占用总量 / RPM）+ 底部 18 px 火花条；`ApplyLayout` 按实测宽度动态 1～5 列（每列 ≥ 220 DIP + 8 间距），卡高 162，无读数时环位用同尺寸轨道环 + `—` 占位 |
| 紧凑带 | 两栏 `CompactGpuPanel`（5 格：GPU 温度 / 显存温度 / GPU 功耗 / GPU 频率 / PCIe）与 `CompactSysPanel`（4 格：CPU 温度 / CPU 功耗 / SSD 温度 / 磁盘 I/O），每栏独立 1～5 列（每格 ≥ 150 DIP，行高 78）；每格 = 左标签 + 右数值 + 右小字（`需管理员` 时换锁图标）+ 14 px 火花条（`MetricBar`） |
| 最近请求 | 只有主窗监控页显示（`ShowRequestTable`，独立壳 `False`）：8 列表格 时间 / 状态 / 提示词 / 复用 / 输出 / 词元/秒 / 首字 / 时长；四态由 `DescribeRequests` 决定：无会话 → 右上「服务未运行」+ 空态「启动服务并完成一次对话后，这里按请求显示最近记录。」；无 `/metrics` → 右上「该引擎无 /metrics」并隐藏空表；可达但无 `requests` 数组 → 右上「该引擎的 /metrics 不提供请求记录」并隐藏空表（不教用户启动对话）；有数组 0 行 → 右上「还没有完成的请求」+ 空态说明；有行 → 表格 |
| 页脚 | `StatusText`（硬件监控正常 / 未就绪 / 采样异常 + 真实 `s.Error`）+ `StatusSubText`（「引擎在线 · 硬件采样正常」等简短状态）；GPU 型号在页脚 Tooltip（`HardwareTip`）；管理员与 `/metrics` 原因不再放页脚 |
**字号与颜色不再本地覆盖**：`.section-title` / `.metric-value` / `.meta` / `.metric-label` /
`Border.metric-cell` / `Border.status-pill` / `TextBlock.eyebrow` 都定义在 `Styles/Foundation.axaml`，面板只引用；
VM 也不写 RGB —— 颜色统一取 `LlmLauncher.App/Theme/Palette.cs`（`Program.cs` 注册 Arc token 用的同一张表），
否则监控页迟早长出一套自己的调色板（这一轮就是这么长出来的）。

**页头与摘要行都已去掉**：主窗监控页只有 `MonitorPanel`（`Views/MainView.axaml` 的画布承担）；「独立窗口」按钮在监控页右上、与独立壳「置顶」按钮同排（壳打开后自动隐藏，关掉再出现），会话状态看命令头药丸与面板「模型状态」瓦片。独立壳仍用 `TitleBar` 显示 `性能监控 — 引擎` 与 `SessionContextText`。
**不许裸数字**）。

**新增瓷砖的数据来源**（其余 9 块仍是 `SystemSampler` / `LiveGenParser`）：

| 瓷砖 | 口径 |
|---|---|
| 模型状态 | `live.state` → loading/reading/generating/idle/unloaded/asleep 中文；64 px `arc:Gauge`：reading 用 `prompt_read/prompt_total`，loading 用 `live.load.percent`（小字写 GiB），generating 有 `max_tokens` 才画 `generated/max_tokens`（小字写 `{generated:N0} / {max_tokens:N0} tokens`），否则环心 `—` 并写「已生成 N tokens」；无会话或读不到进度时环心与状态都写 `—`，不写 0%；模型存活时间在卡右上角（`Tiles[15]`） |
| 显存 note | `expert_cache_mib` + `expert_slots` 代替「余 X GB」—— 有才知道 14.9 GB 里装了什么；无专家缓存字段回退余量 |
| GPU 功耗条 | 有 `gpu_power_limit` 才按上限画占比并注明「上限 180 W」，否则不画（无天然上限的满格条毫无意义） |
| 磁盘 | **本机 LHM 的 `DiskReadMbs`/`DiskWriteMbs` 优先，取不到才回退** `disk_read_mb`/`disk_write_mb`；两者**并排放在同一个粗体读数**里（读写平级），note 只标 `读 / 写`；只有一边有值时退化成单值 + `读`/`写` |
| 上下文填充 | `prompt_tokens + generated` / `max_context`（缺 `generated` 时按 0）；有最大上下文时显示「已用 / 上限」，note 放对应 token 数；缺 `max_context` 但有 `prompt_tokens` 时降级显示 KV 占用并标注上限未知；两者都缺时显示「—」且小字为空（原因在页面级 Alert 一次说明）。占模型栏第 5 卡（`T_CTX`，76 px 环；无 fraction 时用轨道环 + `—` 占位，不写伪 0%）；下标与曲线历史保持不变 |
| PCIe | 速率 **本机 `PcieRxMbs`/`PcieTxMbs` 优先，回退** `gpu_pcie_rx_mb`/`gpu_pcie_tx_mb`；代数/宽度只有引擎自报有 → 无自报时只显示速率。note 放 `↑tx · ↓rx · Gen5 x8`（**代数/宽度才是瓶颈，速率是结果**）。**大字取任一个有速率的方向**（先 rx 后 tx）：`SensorType.Throughput` 实测会只报单向，只看 rx 时大字退成代数或 `—`，而同一格的 note 正在报 ↑ 速率 —— 一块瓷砖两个数互相矛盾 |
| 实时 tok/s / prefill | 解析器没有而引擎自报有（`state == generating`）时用引擎那份，note 注明「引擎自报」—— 两个来源混着显示而不说，就没法判断该信哪个 |
| prefill note | `上一请求 · 首 token 5.5 s · 2,410 tok`：首 token **≥1 s 写秒、否则写毫秒**（长上下文的 5.5 s 与预热后的 412 ms 都要读得懂），`FmtTtft` |
| 峰值 note | CPU 温度 / GPU 温度 / GPU 功耗 / 显存 / **实时 tok/s** 的小字行填**开窗以来最大值**（`Peak()` + `_peak[16]`），如 `余 14.6 GB · 峰 13.2 GB`、`上限 180 W · 峰 123 W`、`峰 72.2 tok/s`。瞬时值答不了「这一轮冲到多少」—— 显存峰值决定下一轮会不会 OOM，tok/s 峰值同时是那条自适应曲线的刻度上限（曲线不标刻度，「看形状」看不出是 30 还是 70） |
| 内存 note | `余 X GB` 优先取 LHM 的 `Memory Available`（Windows 的可用内存，含 standby），拿不到才 `总量 − 已用` |

**瓷砖结构**（`MonitorPanel.axaml` 的 `Border.tile` + 标题/数值/小字 `TextBlock`）：数值与备注同排，
整条下沿让给曲线。曲线由 `LlmLauncher.App/Controls/MetricBar.cs:Render` 自绘 —— 同时画
fraction 填充与 60 点 sparkline，并**保留 `double?[]` 的 `null` = 断点语义**；不能用 Arc
`ChartSeries`，其 `Values` 缺值按 0 处理会把断点拉到 0（已知坑 8）。
`MetricBar.Fraction/Series/Fill` 必须是 `StyledProperty`（`AvaloniaProperty.Register<MetricBar,T>`），
类型分别 `double?` / `double?[]?` / `Color`（AVLN3000：XAML 绑定不认普通 CLR 属性）。
无天然上限的项（功耗 / 速度 / 存活时间）不画空槽，`null` 时整条隐藏。

**`Bar` 两用**：有 `fraction` 画比例填充（有曲线时压暗到 alpha 70，让折线浮在上面），
同时叠加 60 点 sparkline。两者都为 null 时 `Visible = false` ——
功耗 / 速度 / 存活时间没有上限，画个空槽会被读成「0%」。

**60 点历史在 UI 侧自攒**（`History` 环形缓冲，每块瓷砖一条，= 最近 60 秒），**不读引擎自报的
`history`** —— 那样只对 strata 家族有效，而 LHM 本来就在出数，两条路混着画会得出不同时间基准。
`SetBar(index, fraction, fill, seriesIndex, value, max)` 的 `max` 是曲线刻度：百分比给 100、
显存给总量、功耗给上限，没有绝对上限的给 null → 按窗口峰值自适应。`value` 为 null 时该秒记一个
**断点**（曲线断开而不是拉到 0）。

**配色 / 格式辅助**：`LoadColor(pct)` = ≥90 红 / ≥70 黄 / 其余绿；`TempColor(c)` 同档；
`CtxColor(pct)` = **≥95 红 / ≥85 黄**（上下文满了不是「慢」而是直接截断，阈值必须更早）；
`Fmt(TimeSpan)` = ≥1 天 `"{d}天 hh:mm:ss"`，否则 `hh:mm:ss`。

> 历史坑（WinForms 时代）：旧实现在 `InitializeComponent` 里挂 `root.Resize += Invalidate(true)`，
> 否则缩放会留梳齿状竖条。Avalonia 由布局系统自动重绘，`MetricBar` 是 `Control` 自绘，不再需要
> `Resize` / `Invalidate` 手动全量重绘；相关截图取证条目见「排查清单」的历史注记。

### 4.1 线程模型（与 `BenchViewModel` 同规矩）
- `EngineOutputHub` 在引擎读线程内更新该会话唯一的 `LiveGenParser`；每条新记录给监控页一次
  轻量回调，只把 `_liveSinceOpen` 置真，不投递 UI、**不碰控件**；
- `DispatcherTimer`（1 秒）里 `MonitorViewModel.cs:Refresh`：读 `_sampler.Read()`、`Engine()?.Read()` 与
  `EngineOutputHub.Snapshot()` → 更新数值 / 曲线 / 小字；
- `Closed`：停 timer、退订 Hub 通知与 `RunChanged`、释放 sampler/metrics。

**`Engine()` 只在端点变化时才重建轮询线程**：每次 `Refresh_()` 都 `new EngineMetrics(...)` 等于每秒
起一个新线程再扔掉一个。端点由 ctor 注入的 `Func<...>` 现取，取到的值和 `_engineTarget` 不同才动手 ——
引擎重启换了端口，面板不会继续连旧服务。

### 4.2 陈旧读数守卫

生成停下后 tok/s 会一直停在最后一次读数上；超过 `StaleAfter = 6s`、服务不再运行、新鲜度不是 `Live`，
或开窗后还没收到任何新记录（`!_liveSinceOpen`）时都按陈旧处理。prefill 的 `Live` 分支同判据；
draft 与 prefill 的 `LastRequest` 分支不再套 6 秒新鲜度 —— 它们天然是请求末读数，
用文字写明「上一请求」并在服务停止后继续保留。

**陈旧 = 转灰 + 小字标来路，绝不置空**（`LiveGenParser` 从不清值，只有「从没读到过」才是 `—`）：
生成停下 / 服务已停 / 过期，都继续显示最后一次读数，只是转 Arc `TextMuted` 画笔并把 note 写成 `上次`，
`LastRequest` 用 `CInfo` + `上一请求 · …`。照 strata 面板的摆法 ——
生成一结束就把刚测出来的 tok/s 抹成「空闲」，等于这一趟白测。
（早期版本是「服务已停立刻撤下」，用户看到测完的数一闪就没，要求改成保留。）

| 瓷砖 | 实时 | 陈旧 |
|---|---|---|
| 实时 tok/s | 绿 | 灰 + `上次` |
| prefill | 绿 / `CInfo` | 灰 + `上次` / `CInfo` + `上一请求 · 首 token 5.5 s · N tok` |
| draft 命中 | 绿 | 灰 + `上次` / `CInfo` + `上一请求 · a/g` |

曲线（`SetBar`）**保留时间轴但值归零**：有读数却非实时（停下 / 过期 / 服务已停）就喂 `0`，
线落到基线继续走；只有「从没读到过」才是 null（记断点）—— 否则会平白画出一条「一直是 0」的假线。
数值行留旧数、曲线归零是刻意的：两者口径不同，一个说「上次测到多少」，一个说「这一秒没在生成」。

**限定词放小字行**：数值行只放 `{p:F1} tok/s` / `{d:F1} %`，`上一请求 · 101/102`、`首 token 5.5 s · 1,177 tok`、实时的 `峰 72.2 tok/s` 放 note。
数值行加长会被 `AutoEllipsis` 截成 `99.0 %（上一请...`。

**不报「空闲 X %」补数**：占用率瓷砖的 note 恒为 `—`，不再显示 `100 - load` 的余量（用户 2026-10-17：
没必要）；prefill 没有读数时也直接是 `—`，不再分「服务在跑就写 `空闲`」。**只有模型状态横幅里的
`空闲` 保留** —— 那是引擎状态名（`live.state` → 中文），不是可省掉的补数。
（`显存` 的 `expert_cache_mib`、`内存` 的 `余 X GB`、磁盘的 `读 / 写`、PCIe 的 `↑tx · ↓rx` 都不受影响。）

**存活时间**读 `_launch.Uptime`（`LauncherService.StartedAt`），**面板不自己数秒**；只在模型状态卡右上角显示（`Tiles[15]`）。
运行中 → 绿色 `Fmt(up)`；未运行 → `—`。

**一次归因（#49）**：`DescribeEngineNotice` 把「无会话 / 该引擎无 `/metrics` / 读取失败（保留 `e.Error` 原文）/ `/metrics` 不提供请求记录」归到页面级 `arc:Alert`；`AdminNoticeVisible` 把缺管理员（`s.CpuTempC == null || s.CpuPowerW == null`）归到单独 Warning Alert「部分硬件读数不可用」。格内不再重复原因，只留 `—` 或锁图标。

### 4.3 窗口状态（置顶 / 位置记忆，只属于独立壳）

面板头部的「置顶 / 清峰值 / 复位」三个按钮只在独立壳出现（`MonitorPanel.ShowWindowActions`，`MonitorWindow` 置 `True`；主窗内嵌时 `IsVisible=False`），
否则内嵌页会出现点了没有对应窗口的按钮。

监控页是「开着看」的常驻面板，主窗内不再有窗口开关；独立壳 `MonitorWindow` 仍把「置顶 / 清峰值 / 复位」
放在面板头部（`MonitorPanel.ShowWindowActions` 只在独立壳为 `True`）：置顶写 `TopMost`，清峰值立刻 `Refresh()`
并从此刻重新累积，复位回默认尺寸并居中于当前屏幕（不建立 owner 关系）。托盘菜单另有「打开性能监控」，
只负责创建/激活独立壳，不控制置顶或峰值。

独立壳的位置/大小/置顶存 `ui-state.json`（`UiState` 的「监控窗」键 + `MonitorTopMost`），由
`LlmLauncher.App/Services/WindowGeometry.cs` 在 `Closed` 里写、ctor 里还原：**只有矩形与某块屏幕的
`WorkingArea` 相交才沿用**，否则（改了分辨率、拔了副屏）老老实实回居中 —— 否则窗口会跑到看不见的地方，
且用户无法自愈。注意 `Position` 是物理像素、`Width`/`Height` 是 DIP，屏幕信息用 `Avalonia.Platform.Screen`。
独立壳必须无 owner；`Show(owner)` 会让 Windows 随主窗最小化/隐藏监控窗。主窗最小化或缩托盘时监控壳保持可见，
主程序退出由 `MainViewModel.cs:BeginDispose` 显式关闭它。

`MonitorViewModel` 是**全进程唯一一份**（主窗持有，页面与独立壳共用，`SystemSampler`/LHM `Computer` 也随之只有一份），
接收**全进程唯一一份共享 `UiState`**（由 `App.axaml.cs` 只 `Load` 一次并注入主窗，避免整文件覆写互相覆盖）与 `appRoot`；
引擎会话与解析快照分别从
`LauncherService.CurrentRun` / `RunChanged` 和 `EngineOutputHub.Snapshot` 动态读取。

## 5. 主窗接线

主窗左侧导航栏「监控」档切页（`MainViewMode = "monitor"`）、监控页右上「独立窗口」按钮 `OpenMonitorWindowCommand`（`IsMonitorStandaloneOpen` 为 true 时隐藏） 开独立壳（壳已开则只 `Activate()`）；
模型身份由准备页/运行页承担，监控面板只显示指标；
VM 单实例懒建、**不加 `IsRunning` 前置判据**（测速页同样可随时进，只是页内开测要会话）。
**界面刷新按可见性驱动**：切到监控页 `AttachView()`、离开 `DetachView()`（引用计数），第一个附着者才 `Refresh()` 并起 1 秒表，
最后一个离开后不再更新瓦片与请求表；独立壳在 ctor `AttachView()`、`Closed` `DetachView()`。
**会话在跑时保留后台计量**：1 秒表只读最近的硬件与引擎功耗快照并积分 `EnergyMeter`，不更新界面属性；硬件采样器无人看时降到 3 秒一帧。重新附着视图时刷新并显示累计值。
电量与电费（进程级）：`累计 N Wh · 金额`，金额 = Wh × `ui-state.json` 的「单价」，不到一分显示「＜¥0.01」（切走、休眠），整段不计并在悬停里说明。
单价与币种存 `ui-state.json` 的「电费」，单价 0 = 关闭金额显示。口径与 Strata 一致：只算显卡与 CPU 的**实测功耗**，不推算整机与电源损耗。会话停止或程序退出时读数另存「上次电量」，重启后显示「上次计量」（悬停带记录时间），新会话开始即清零，不会因关窗/重启凭空消失。没启动模型时监控页开着也照常积分，胶囊显示「累计」。
主窗不再传日志数组；VM 常驻并订阅 `RunChanged`，解析数据始终查同一个
`EngineOutputHub.Snapshot()`。新 `RunId` 到达时只更新 UI 一次：清峰值/曲线、
丢弃旧 `EngineMetrics` 并重建新会话目标、刷新标题与状态。
同一 `RunId` 的状态变化只更新 Starting/Running/Stopping/Stopped/Failed 文案。

端点、API key、引擎族和存活时间全部来自同一个 `ActiveRun.Plan` 快照；`EngineMetrics` 目标带 `RunId`，
所以同一端口快速重启也不会误复用旧轮询线程。metrics 线程释放放后台，避免切会话时 UI 等待 `Join`。

底栏按钮顺序（右起）：`启动` / `停止` / `性能监控` / `测速`（后两个都只切页），宽度由 XAML 网格列宽给定，
状态文字占余下宽度（无 WinForms 的固定像素值）。

**主窗指标条**（日志区上方那行 6 格读数，见 [`../ui/main-form.md`](../ui/main-form.md) §3.2）与监控页共用
`EngineOutputHub` 的同一份 `EngineLiveSnapshot`；离开监控页只停采样表，不影响 Hub 中的解析。
主窗每秒只把 解码 / prefill / draft 命中 三格刷新到日志区顶上那条小条上，
没有实时读数就 `—`，不把上一趟的值冒充实时。

## 6. 验证方法

`LlmLauncher.App/ViewModels/MonitorViewModel.cs:RunSelfTest` 不创建 VM、窗口或硬件采样线程：验证上下文格格式，以及隐藏视图能耗积分的传感器回退、空样本时间戳和 Wh 结果。

Avalonia 自绘的 `MetricBar` 不能用控件截图 API 代替真实窗口抓图 —— 必须用
`PrintWindow(hwnd, hdc, 2)`（`PW_RENDERFULLCONTENT`）抓真窗口。
判定读数是否真的显示要**用 UIA 读控件的真实文本**（`Label`/`TextBlock` 等），不能靠截图肉眼判断。

**`EngineMetrics` 可以脱离引擎验**：起一个返回 strata 形状 JSON 的假 HTTP 服务（要认
`Accept: application/json`，否则回 Prometheus 文本），把 `EngineMetrics` 单文件编进一个临时控制台
程序跑断言 —— 字段映射、退出后的整帧置空都能这样测，不必真的拉起模型。

>（历史坑，WinForms 时代）**重绘残影只能真实屏幕抓图验**：`PrintWindow` 会强制窗口重画，
> 所以缩放类残影用它抓等于没抓；旧做法是用 `MoveWindow` 连续小幅放大，拖动途中与静置 3 秒后各抓一张比对。
> Avalonia 下由布局系统保证重绘，这套取证法仅作历史参考。

## 7. 排查清单

| 现象 | 查什么 |
|---|---|
| CPU 温度/功耗恒 0 | LHM 版本是否 ≥0.9.6；是否管理员运行；PawnIO 是否装了 |
| 所有读数恒空 | `ModelFormat` 是否传对（族选错）；引擎行是否根本没进 `Feed` |
| 速度类读数是灰的、旁边写着「上次」 | 正常：停下后刻意保留最后一次读数，不是实时（想确认是不是还在测就开一次生成） |
| 速度类读数从没出现、一直是 `—` | Hub 快照是否从未收到该引擎行；或该族根本没有解析规则 |
| 刚开监控时数值是灰的「上次」 | 正常：Hub 中已有的历史快照不算本窗实时，收到新记录后才转绿 |
| 监控与主窗指标条数值不一致 | 两者是否都读 `EngineOutputHub.Snapshot()`；不应再有窗体私有 `LiveGenParser` |
| 进度条拍出来是空白 | 抓图方式不对：要用 `PrintWindow(hwnd,hdc,2)` 而非只截控件内容 |
| 状态/专家缓存恒 `—`（strata 引擎） | 请求是否带 `Accept: application/json`（否则拿到 Prometheus 文本解析失败）；`ActiveRun.Plan.Endpoint` 是否存在 |
| 磁盘恒 `—`（所有引擎） | 是否**以管理员运行**（LHM 非管理员枚举不到 Storage 组）；再看是否装盘控/盘是否被 SMART 拒 |
| PCIe 速率恒 `—` | LHM 是否出 `GPU PCIe Rx/Tx`（非 NVIDIA / 驱动不同可能没有），非 strata 引擎时没有退路 |
| 字号比别的页小一档或大一档 | 面板里是否又加了本地 `TextBlock.metric-value` / `.section-title` 覆盖；这两条只在 `Styles/Foundation.axaml` 定义 |
| 主窗监控页出现置顶/清峰值/复位 | `MonitorPanel.ShowWindowActions` 是否被误开；内嵌时必须留在默认 `False` |
| 信号/状态停在旧值 | 失败帧是否被沿用（应当整帧 `Snapshot.None`） |
| 首 token 延迟恒不显示 | llama.cpp 只在**请求结束行**打 `prompt eval time`；Strata 的 `request` 末行要 `STRATA_REQUEST_LINES=1` 才打（否则整族都拿不到）；NInfer 要同一行里既有 `prefill X tok/s` 又有 `(N tok)` |
| 峰值小字行一直空 | 该格本窗口还没读到过值（`_peak` 只在拿到读数时增长），或温度/功耗本身就没读通 |
| 曲线不出现 | `History` 有效点是否 <2；该格是否每帧都传了 null |
| （历史坑，WinForms 时代）缩放窗口时瓷砖里出现竖条「梳齿」、静置也不消 | 旧实现靠 `Resize += Invalidate(true)` 修；Avalonia 布局系统自动重绘，MetricBar 自绘无需此法 —— 若仍见残影，先查是不是自绘逻辑漏了重画，而不是套旧方案 |

> AI生成
