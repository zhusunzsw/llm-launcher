# 模块：性能监控页采样与实时读数

> 读者：要看硬件占用/余量、实时 tok/s、prefill、draft 命中、模型存活时间的人。
> 覆盖源码：`LlmLauncher.App/Views/MonitorPanel.axaml`、`LlmLauncher.App/Views/MonitorPanel.axaml.cs`、`LlmLauncher.App/Views/MonitorWindow.axaml`、`LlmLauncher.App/Views/MonitorWindow.axaml.cs`、`LlmLauncher.Core/Monitor/SystemSampler.cs`、`LlmLauncher.Core/Monitor/EngineMetrics.cs`、`LlmLauncher.Core/Monitor/LiveGenParser.cs`、`LlmLauncher.Core/Launch/EngineOutputHub.cs`、`LlmLauncher.Core/Data/EngineCapabilities.cs`、`LlmLauncher.App/ViewModels/MonitorViewModel.cs`、`LlmLauncher.App/Controls/MetricBar.cs`、`LlmLauncher.App/Controls/RingMeter.cs`、`LlmLauncher.App/Controls/TileHost.cs`
> 校对：176623e（2026-12-29 监控页 #77–#79 实现后文档同步）

## 0. 一句话

三条独立数据源由 `MonitorViewModel` 合成：有视图时，1 秒 `DispatcherTimer` 刷新面板；无视图但会话仍运行时，该 timer 只积分能耗；无视图且无活动会话时停止。硬件采样器按可见性与会话状态调整节拍：

| 路 | 来源 | 采样 | 覆盖 |
|---|---|---|---|
| 硬件 | `SystemSampler`（进程内 LHM 传感器） | **有视图且会话在跑 1s / 只有视图 2s / 隐藏但会话运行 3s / 隐藏且无会话时暂停** | CPU/内存/GPU/显存/温度/功耗/**磁盘读写/PCIe 吞吐**，**所有引擎**（引擎没启动也有） |
| 实时 | `EngineOutputHub` 托管的 `LiveGenParser` 快照 | 引擎行到达时解析 | tok/s / prefill / draft 命中 |
| 引擎自报 | `EngineMetrics`（`GET /metrics`） | 后台线程 1s | Strata/Basalt 默认 JSON；llama.cpp 需显式启用 Prometheus。可读字段见 §3 |

**监控面板不依赖服务运行** —— 未启动时照常看 CPU / 内存 / GPU，那正是它的一半用途。
第三路不可用时对应瓷砖显「—」；**监控页顶部不再显示页面级 `arc:Alert`**（无会话 / 无 `/metrics` / 读取失败（原 `e.Error` 文案）/ 不提供请求记录 / 缺管理员均不提示；`MonitorViewModel.cs:EngineNoticeTitle` / `EngineNoticeBody` / `EngineNoticeWarnOpen` / `EngineNoticeInfoOpen` / `AdminNoticeVisible` 与 `DescribeEngineNotice` 自检保留但面板不渲染）。
20 个 tile 缺读数只写 `—`、不重复原因；唯一例外是最近请求卡：无行时右上仍按四态显示 `RequestsNote` 原因（见 §4）。不报错、不影响另外两路。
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

## 4. `MonitorPanel` 读数口径

面板布局、卡片/控件与独立壳结构见 [`../ui/aux-forms.md`](../ui/aux-forms.md) §3；本节只写采样来源、格式化与读数口径。20 个瓷砖下标常量 `T_STATE=0 … T_SSD=19` 与位置无关。

| 项 | 口径 |
|---|---|
| 模型状态 / 进度 | `MonitorViewModel.cs:DescribeRunStatus`：状态文本优先引擎 `e.State`（loading 加载中 / reading 读取提示词 / generating 生成中 / idle 空闲 / unloaded 未载入 / asleep 休眠），否则会话状态（正在启动 / 正在停止 / 已停止 / 运行失败），运行中无状态写「运行中」，无会话「—」；`RunState.Running` 且带 Error →「运行中 · 停止失败」。进度：loading 用 `load_percent/100`（阶段小字 `{load_gib:F1} GiB`）；reading 用 `prompt_read/prompt_total`（`{read:N0} / {total:N0} tokens`）；generating 有 `max_tokens>0` 用 `generated/max_tokens`，否则阶段写「已生成 N tokens」、无进度条；小字 = 有进度时的阶段文案，否则 `run.Error`。颜色：生成 / 读取 / 加载与 Running → `Success`；Failed 或停止失败 → `Danger`；其余有状态文字 → `Foreground`；无状态 → `TextMuted`（状态胶囊背景固定 `SurfaceMuted`，边框 / 圆点 / 文字取同一状态色） |
| 上下文填充 | `MonitorViewModel.cs:FormatContext`：已用 = `prompt_tokens + generated`（缺 `generated` 按 0）；有 `max_context` 时值为 `{已用} / {上限 K}` —— 已用 `<10,000` 给精确 token（如 `134 / 8K`），`≥10,000` 按 `/1024` 给一位小数 K（如 `24.6K / 512K`）；仅上限时 `— / 8K`，两者都缺「—」。小字为 `ShortTokens(已用) / ShortTokens(上限)`（`≥1,000` 给 K、`≥1,000,000` 给 M 一位小数），fraction = 已用/上限；无上限但有 `prompt_tokens` 时降级 `KV 2.0K tok` +「KV 占用 · 上限未知」（无 fraction）；都没有「—」+ 空小字。环可读名 `ContextRingName`：有 fraction 为「上下文占用 {pct}，{value}」，无 fraction 为「上下文占用 —」或「上下文占用 —，{value}」。**常驻**：同一运行会话内请求结束/空闲/停止后保留最后一次有效上下文读数（值、fraction 与环）直到新读数覆盖；新 `RunId` 到达时清空上下文缓存（不把上一模型的占用带到新会话） |
| 显存 | 大字 `VramMainText` = `GpuMemUsedMib/1024` 一位小数 GiB；单位 `VramUnitText` = `/ 总量 GiB · 占比%`（总量 `GpuMemTotalMib/1024` 一位小数，占比 `F0`）；`Tiles[7].Value` 同步为 `已用 / 总量 GiB · 占比%`；缺显存读数时大字「—」、单位空。**旧 VRAM 专家副注（`expert_cache_mib`/`expert_slots`）已移除**，专家信息只进专家缓存卡；显存卡不显示余量/峰值小字 |
| 专家缓存 | 字段来自 `/metrics` 的专家数字段（槽位 / 槽位总数 / 缓存 / 缓存总量 / 落盘）与引擎输出 done 行 `hit=` 命中率（`LiveGenParser.ExpertCacheHitPct`，来自日志、不是 /metrics 字段）。命中率 `F0%`（缺写「—」，环可读名「专家命中率 78%」/「专家命中率 —」）；显存专家 = `slots / total`（千分位；缺 total 只写 slots，缺 slots「—」）；缓存 = `FmtGiB(cache) / FmtGiB(full) GiB`（缺 full 只写 `{cache} GiB`）；落盘 = `{FmtGiB} GiB`。`MonitorViewModel.cs:FmtGiB`：`MiB/1024` 后 `0<GiB<0.01` 保三位小数（仍为 0.000 则四位），否则 `≥0.1` 一位、其余两位 —— 6 MiB 显示 `0.006 GiB`，不写成 0.00。显示条件见 [`../ui/aux-forms.md`](../ui/aux-forms.md) §3 |
| GPU 功耗 | 值取本机 `GpuPowerW`，缺则回退引擎自报 `e.GpuPowerW`（值用 `Foreground`）；大字 + `GpuPowerStatsText` = `均值 X W · 峰值 Y W`（缺读数「—」）+ 火花条（刻度优先引擎上限 `gpu_power_limit`，无上限时固定下限 250 W / 峰值×1.25）；**不画占比条、不显示上限/「引擎自报」小字**。均值按 900 ms 门槛累计，不被额外 `Refresh` 拉偏；峰值经 `Peak()` |
| 三速卡 | 解码 `Tiles[10]`：日志实时（`Freshness==Live` 且未 stale）→ `Foreground` `{v:F1} tok/s`；否则引擎自报正数（`state==generating` 且 `>0`）→ `Foreground`；否则最后一次日志读数 `TextMuted`；否则「—」。小字 `FmtStat` = `均值 X · 峰值 Y`（缺值 `—`），均值按 900 ms 门槛累计、峰值经 `Peak()`。预填充 `Tiles[11]`：`Live` → `Foreground`（过期 `TextMuted`）/ `LastRequest`（上次）→ `TextMuted` / `None` 用引擎自报正数（`Foreground`）否则「—」；小字 `FmtStat`（均值/峰值口径同解码）。Draft `Tiles[12]`：`Live` 时仅当 `_liveSinceOpen && isLive && draft>0` → `Success`、否则 `TextMuted`；`LastRequest` → `TextSecondary`；`None` 用保留的末值 `TextMuted` 否则「—」；**无 6 秒 stale 降级、无均值/峰值**；小字 `FmtDraftCounts` = `接受 {accepted:N0} / 生成 {generated:N0}`，缺任一项「—」。**常驻**：三路读数（含 Draft 计数）缓存最后一次有效值（`_lastTps` / `_lastPrefill` / `_lastDraft` / `_lastDraftAccepted` / `_lastDraftGenerated`），空闲、停止、换 `RunId` 后仍显示为 `TextMuted` 直到新读数覆盖；均值/峰值累计也不随新 `RunId` 清零 |
| 火花条 | 只用真实样本：解码 `tpsSample` = 日志 Live（未 stale，`LiveSparkSample`）优先、缺日志实时行时用引擎 `/metrics` 自报正数（`state==generating`）；预填充 `pfSpark` = 日志 Live 或引擎 `/metrics` 自报正数；Draft `draftFeed` = 日志 Live（未 stale）。`SetBar(..., advance)` 仅在拿到真实样本时推进 `History`；空闲 / 停止 / 换 `RunId` 时 `advance=false` 冻结上一段曲线（不推 `null`、不补 0、不塌缩），历史不随新 `RunId` 清空，因此火花线常驻到新样本覆盖。解码与预填充的均值/峰值允许「日志实时优先、引擎自报兜底」的样本，同样按 900 ms 门槛累计 |
| 清峰值 | `MonitorViewModel.cs:ClearPeaks` 清空 `_peak` 后立即 `Refresh()`，以当前帧读数立刻重建峰值并继续累积（不是等下一次采样），并 Toast「性能监控 / 本轮峰值已清零」；均值累计与 60 点曲线历史不清。可见的峰值在 GPU 功耗（`GpuPowerStatsText` 的峰值）与解码 / 预填充小字（`FmtStat` 的峰值） |
| 内存 | 值 = `MemUsedGb / MemTotalGb`（`F1 / F1 GB`）；缺任一读数「—」。内存格不显示余量/峰值小字 |
| 其它硬件值 | CPU 占用 / GPU 利用率 / CPU 温度 / GPU 温度 / CPU 功耗 / GPU 风扇 / GPU 频率 / 显存温度 / SSD 温度 / 显存均由 `SystemSampler` 或引擎快照读数格式化进 `MetricTile.Value`；读不到为「—」。**硬件格当前不显示 Note 小字，也没有管理员锁图标**（缺读数 / 缺权限只显示「—」，页面顶部不弹 Alert） |
| 磁盘 | 值 = **本机 LHM 的 `DiskReadMbs`/`DiskWriteMbs` 优先，取不到才回退** `disk_read_mb`/`disk_write_mb`；两者都有时并排 `读 / 写 MB/s`（`F1 / F1 MB/s`），只有一边时单值 + 单位；都缺「—」 |
| PCIe | 值 = 速率 **本机 `PcieRxMbs`/`PcieTxMbs` 优先，回退** `gpu_pcie_rx_mb`/`gpu_pcie_tx_mb`（先 rx 后 tx，`F1 MB/s`）；无速率时退到引擎自报 `Gen{gen} x{width}`；都无「—」。UI 只显示该 `Value`（无 note） |
| 存活时间 | 读 `ActiveRun.StartedAt`（`LauncherService` 记住启动时刻，面板不自己数秒）：运行中 / 停止中 → `TextSecondary` `Fmt(up)`（≥1 天 `{d}天 hh:mm:ss`，否则 `hh:mm:ss`），其余「—」（`TextMuted`） |
| 请求表 | 行字段与格式（`MonitorViewModel.cs:RequestRow`）：时间 `HH:mm:ss`（缺「—」）；状态 `stop`/`eos` →「完成」（`Success`）、`length` →「最大词元」（`Warning`）、`cancel` →「取消」（`Warning`）、空「—」、其它原样（`TextMuted`）；提示词 / 复用 / 输出 `N0`；解码 `F1`；首字 `FmtTtft`（≥1000 ms → `F1 s`，否则 `F0 ms`）；时长 `DurationS>0` → `F1 s`，否则「—」。最多 12 条、最新在前（`BuildRequestRows`，`MaxRequestRows=12`） |
| 缓存复用率 | `MonitorViewModel.cs:DescribeCacheReuse`：有 requests 行时取首行 `reused ÷ prompt_tokens`；表尚无行且当前 `generating` 时改用同帧 live `reused_tokens ÷ prompt_tokens`；两者皆无、分母 ≤0、`reused` 缺失/为负/大于 prompt → 轨道环 +「—」（不画伪 0%）。百分比 `F0%`，可读名「缓存复用率 84%，9,412 ÷ 11,204」/「缓存复用率 —」；无 requests 表 / 无会话 / 无 `/metrics` 整环隐藏（`ShowCacheReuseRing`） |
| 状态与归因 | **监控页顶部不再显示页面级 `arc:Alert`**（无会话 / 无 `/metrics` / 读取失败保留原 `e.Error` 文案 / 不提供请求记录 / 缺管理员均不提示）；`MonitorViewModel.cs:DescribeEngineNotice` 与 `EngineNotice*` / `AdminNoticeVisible` 属性及自检保留但面板不渲染。**20 个 tile 缺读数只写 `—`、不重复原因**；**唯一例外**是最近请求卡：无行时右上仍按四态显示 `RequestsNote` 原因（四态见 [`../ui/aux-forms.md`](../ui/aux-forms.md) §3） |

**配色 / 字体 / 格式辅助（Calm Console，画板 MonitorStrata REV 1.12）**：VM 不再写硬编码 RGB —— 读数 / 状态 / 填充颜色统一取 Calm Console 语义 token（单一来源 `LlmLauncher.App/Theme/Palette.cs:Tokens`，由 `Program.cs` 注册到 Arc 设计令牌）：`Success #63DBA7`、`Warning #F1B966`、`Danger #FF8A96`、`Foreground #EDF4FA`、`TextSecondary #B9C8D8`、`TextMuted #8296AB`、`Accent #74ACFF`、`Violet #B8A9FF`。逐控件口径：

- **01 硬件 · GPU 主卡**：GPU 温度正常 `Success`（≥70 `Warning`、≥85 `Danger`）；显存正常 `Foreground`（≥70 `Warning`、≥90 `Danger`）；GPU 功耗值 `Foreground`（不随负载变色）。三条火花条用固定指标色：功耗 `Warning`、温度 `Danger`、显存 `Accent`。底部参数带 4 个值统一 `TextSecondary`。
- **01 硬件 · 主机卡**：6 格数值正常 `Foreground` —— CPU 占用 / 内存 ≥70 `Warning`、≥90 `Danger`；CPU 温度 / SSD 温度 ≥70 `Warning`、≥85 `Danger`；CPU 占用 / 内存 4 px 占比条正常 `Accent`（≥70 `Warning`、≥90 `Danger`）；CPU 功耗与磁盘 I/O 固定 `Foreground`。
- **02 模型使用**：解码 / 预填充 live 或引擎自报值 `Foreground`，stale / 上次读数 `TextMuted`；Draft live `Success`、上次（`LastRequest`）`TextSecondary`；「已运行」值 `TextSecondary`；状态胶囊沿用现有语义（`Success` / `Danger` / `Foreground` / `TextMuted`）。
- **阈值辅助**：`LoadColor(pct)` = ≥90 `Danger` / ≥70 `Warning` / 其余 `Foreground`（CPU 占用、内存、GPU 利用率）；`VramColor(pct)` 同阈值用于显存（正常 `Foreground`）；`HostTempColor(c)`（CPU / SSD 温度）与 `TempColor(c)`（GPU 温度）= ≥85 `Danger` / ≥70 `Warning` / 正常时主机温度 `Foreground`、GPU 温度 `Success`；`CtxColor(pct)` = **≥95 `Danger` / ≥85 `Warning`** / 其余 `Success`（上下文满了不是「慢」而是直接截断，阈值必须更早）；主机 CPU 占用 / 内存 4 px 条的 `LoadFill` 同阈：正常 `Accent`、≥70 `Warning`、≥90 `Danger`。
- **环与字体**：环描边沿用现有 token —— GPU 利用率环 / 上下文环 `Accent`、缓存复用环 `Success`、专家命中环 `CalmTelemetryBrush`，无读数只画轨道（`ControlTrack`）；页头 `page-title` 用 `CalmDisplayFontFamily`（Display 字体），上下文 / 专家标签用 UI 字体（`CalmUiFontFamily`，非 mono），其余等宽读数用 `CalmMonoFontFamily`，按画板。
- **格式**：`Pct` 给 `F1 %`；`FmtTtft` 首字 ≥1 s 写 `F1 s`、否则 `F0 ms`。

**60 点历史在 UI 侧自攒**（`History` 环形缓冲，每块瓷砖一条，= 最近 60 个采样点），**不读引擎自报的 `history`** —— 那样只对 strata 家族有效，而 LHM 本来就在出数，两条路混着画会得出不同时间基准。`SetBar(index, fraction, fill, seriesIndex, value, max, advance=true)` 的 `max` 是曲线刻度：百分比给 100、显存给总量、功耗优先给引擎自报上限 `gpu_power_limit`（`MonitorViewModel.cs:GpuPowerSeriesScale`）；没有上限时用固定下限 250 W，窗口峰值超过 200 W 才按 `峰值×1.25` 放大（空闲 20 W 不会被窗口峰值自适应拉成满格）。`MetricBar` 火花条不画底基线（仅折线 + 面积填充 + 末端点，与画板一致）。`value` 为 null 且 `advance=true` 时该秒记一个断点（曲线断开而不是拉到 0）；速度卡 `advance=false` 时不推进历史（冻结常驻）。控件绘制与 UIA 契约见 [`../ui/aux-forms.md`](../ui/aux-forms.md) §3。

> 历史坑（WinForms 时代）：旧实现在 `InitializeComponent` 里挂 `root.Resize += Invalidate(true)`，
> 否则缩放会留梳齿状竖条。Avalonia 由布局系统自动重绘，`MetricBar` 是 `Control` 自绘，不再需要
> `Resize` / `Invalidate` 手动全量重绘；相关截图取证条目见「排查清单」的历史注记。

### 4.1 线程模型（与 `BenchViewModel` 同规矩）
- `EngineOutputHub` 在引擎读线程内更新该会话唯一的 `LiveGenParser`；每条新记录给监控页一次
  轻量回调，只把 `_liveSinceOpen` 置真，不投递 UI、**不碰控件**；
- `DispatcherTimer`（1 秒）里 `MonitorViewModel.cs:OnTick`：有视图附着（`_viewCount>0`）时调 `Refresh()`，读 `_sampler.Read()`、`Engine()?.Read()` 与
  `EngineOutputHub.Snapshot()` 更新数值 / 曲线 / 小字；无视图但会话仍运行只读硬件与引擎功耗快照积分 `EnergyMeter`，不更新界面属性；
- 主窗切页 / 独立壳关闭走 `AttachView()` / `DetachView()` 引用计数（最后一个离开且无运行会话才停表）；主程序退出时 `DisposeAsync` 停表、退订 Hub 通知与 `RunChanged`、释放 sampler/metrics。

**`Engine()` 只在端点变化时才重建轮询线程**：每次 `Refresh_()` 都 `new EngineMetrics(...)` 等于每秒
起一个新线程再扔掉一个。端点由 ctor 注入的 `Func<...>` 现取，取到的值和 `_engineTarget` 不同才动手 ——
引擎重启换了端口，面板不会继续连旧服务。

### 4.2 陈旧读数守卫

生成停下后 tok/s 会一直停在最后一次读数上。解码按 `StaleAfter = 6s`（超时、服务不再运行、新鲜度不是 `Live`、或 `!_liveSinceOpen` 视为 stale）；预填充的 `Live` 分支用同一 6 秒判据；Draft 不做 6 秒 stale 降级（`dLive` 只判 `_liveSinceOpen && isLive && draft>0`）。`LastRequest` 是请求末读数，不套 6 秒新鲜度：预填充用 `TextMuted`、Draft 用 `TextSecondary`，并在服务停止后继续保留。

| 数值行 | 显示口径 |
|---|---|
| 解码 `Tiles[10]` | 日志 `Live` 且未 stale → `Foreground`；否则引擎自报正数（`state==generating && >0`）→ `Foreground`；否则最后一次日志读数 → `TextMuted`；否则「—」 |
| 预填充 `Tiles[11]` | `Live` → `Foreground`（过期则 `TextMuted`）；`LastRequest`（上次）→ `TextMuted`；`None` 有引擎自报正数 → `Foreground`、否则「—」 |
| Draft 命中 `Tiles[12]` | `Live` 且 `_liveSinceOpen && isLive && draft>0` → `Success`，否则 `TextMuted`；`LastRequest` → `TextSecondary`；`None` → 保留的末值 `TextMuted`（从未有读数才是「—」） |

- 陈旧读数保留末值并转 `TextMuted`，只有「从没读到过」才是 `—`；不再写「上次 / 上一请求」文字标注，小字统一为均值·峰值（解码 / 预填充）或接受·生成（Draft）。
- 火花条（`SetBar`）：只接受真实样本（解码 = 日志 `Live` 且未 stale 优先、引擎 `/metrics` 自报正数兜底；预填充 = 日志 `Live` 或引擎自报正数；Draft = 日志 `Live` 且未 stale，沿用解码判据）；不喂 0。非实时时 `advance=false` 冻结上一段曲线（不推 `null`），空闲/停止/换会话后火花线常驻不塌缩；新样本到达时继续写入，60 点后滚动覆盖。
- Draft 不显示均值 / 峰值，只显示 `接受 a / 生成 g` 计数（缺任一项「—」）；均值与峰值只用于 GPU 功耗、解码、预填充（`Accumulate` 900 ms 门槛 + `Peak()`）。
- 不报「空闲 X %」补数：没有读数的格只显示 `—`（监控页顶部不再显示页面级 Alert，缺读数原因不在页面显示）；只有模型状态胶囊保留引擎状态名「空闲」。

**存活时间**读 `ActiveRun.StartedAt`（`LauncherService` 记住启动时刻，面板不自己数秒）：运行中 / 停止中 → `TextSecondary` `Fmt(up)`（≥1 天 `{d}天 hh:mm:ss`，否则 `hh:mm:ss`），其余「—」（`TextMuted`）。

**一次归因（已下线）**：`MonitorViewModel.cs:DescribeEngineNotice` 仍计算 `EngineNotice*`（无会话 / 无 `/metrics` / 读取失败保留 `e.Error` 原文 / 无请求记录）与 `AdminNoticeVisible`（缺管理员），自检也保留，但**面板不再渲染任何页面级 `arc:Alert`**，这些原因不在页面顶部提示。20 个 tile 缺读数只写 `—`、不重复原因；**唯一例外**是最近请求卡无行时右上仍按四态显示 `RequestsNote` 原因（四态见 [`../ui/aux-forms.md`](../ui/aux-forms.md) §3）。


### 4.3 窗口状态（置顶 / 位置记忆，只属于独立壳）

独立壳的置顶 / 清峰值 / 复位按钮（`WindowActions`）、`ShowWindowActions` / `ShowRequestTable` 契约与几何还原规则（`LlmLauncher.App/Services/WindowGeometry.cs:Restore`：与某块屏幕 `WorkingArea` 在 X/Y 两轴都至少保留 64 px 相交才沿用，否则回退居中）见 [`../ui/aux-forms.md`](../ui/aux-forms.md) §3。清峰值涉及的读数口径见 §4：`ClearPeaks` 只清 `_peak`、立即 `Refresh()` 并以当前帧重建峰值，均值累计与曲线历史不清。

独立壳的位置 / 大小 / 置顶存 `ui-state.json`（`UiState` 的「监控窗」键 + `MonitorTopMost`），由 `LlmLauncher.App/Services/WindowGeometry.cs` 在壳的 `Closing` 里写（仅一次；`Closed` 只退订、`DetachView()`）、ctor 里还原。注意 `Position` 是物理像素、`Width`/`Height` 是 DIP，屏幕信息用 `Avalonia.Platform.Screen`。独立壳必须无 owner；`Show(owner)` 会让 Windows 随主窗最小化/隐藏监控窗。主窗最小化或缩托盘时监控壳保持可见，主程序退出由 `MainViewModel.cs:BeginDispose` 显式关闭它。
`MonitorViewModel` 是**全进程唯一一份**（主窗持有，页面与独立壳共用，`SystemSampler`/LHM `Computer` 也随之只有一份），
接收**全进程唯一一份共享 `UiState`**（由 `App.axaml.cs` 只 `Load` 一次并注入主窗，避免整文件覆写互相覆盖）与 `appRoot`；
引擎会话与解析快照分别从
`LauncherService.CurrentRun` / `RunChanged` 和 `EngineOutputHub.Snapshot` 动态读取。

## 5. 主窗接线

主窗切页、右上「独立窗口」按钮与托盘命令的接线见 [`../ui/main-form.md`](../ui/main-form.md) §5.4；模型身份由准备页/运行页承担，监控面板只显示指标；VM 单实例懒建、**不加 `IsRunning` 前置判据**（测速页同样可随时进，只是页内开测要会话）。
**界面刷新按可见性驱动**：切到监控页 `AttachView()`、离开 `DetachView()`（引用计数），第一个附着者才 `Refresh()` 并起 1 秒表，
最后一个离开后不再更新瓦片与请求表；独立壳在 ctor `AttachView()`、`Closed` `DetachView()`。
**会话在跑时保留后台计量**：1 秒表只读最近的硬件与引擎功耗快照并积分 `EnergyMeter`，不更新界面属性；硬件采样器无人看时降到 3 秒一帧。重新附着视图时刷新并显示累计值。
电量与电费（进程级）：`累计 N Wh · 金额`，金额 = Wh ÷ 1000 × 单价（元/kWh，取 `ui-state.json` 的「电费 → 单价」），不到一分显示「＜¥0.01」；Wh 按量级给小数位（≥1000 写 kWh，≥10 一位，否则两位）。
单价与币种存 `ui-state.json` 的「电费」，单价 0 = 只显 Wh（悬停说明）。口径与 Strata 一致：只算显卡与 CPU 的**实测功耗**，不推算整机与电源损耗；**进程内累计、退出清零、不持久化**（没有「上次电量」存档）。监控页或独立壳开着且未启动模型时也照常积分，胶囊显示「累计」。电费胶囊在 `MonitorPanel` 页头右侧，主窗页与独立壳共用。
主窗不再传日志数组；VM 常驻并订阅 `RunChanged`，解析数据始终查同一个
`EngineOutputHub.Snapshot()`。新 `RunId` 到达时只更新 UI 一次：丢弃旧 `EngineMetrics` 并重建新会话目标、刷新标题与状态；速度卡读数 / 均值 / 峰值 / 火花线跨 `RunId` 保留（用户要求「有运行后就常驻」），仅上下文缓存随新 `RunId` 清零。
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

`LlmLauncher.App/ViewModels/MonitorViewModel.cs:RunSelfTest` 不创建 VM、窗口或硬件采样线程：覆盖上下文格格式（含 <10K 精确 token 与 ≥10K 一位小数 K）、引擎卡头、状态胶囊与进度、专家缓存显示条件与 `FmtGiB` 极小数、火花条实时样本门槛与可读名、请求表四态 / 12 条上限 / 缓存复用环口径、白话摘要与隐藏视图能耗积分的传感器回退。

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
| 速度类读数是灰的 | 正常：停下后刻意保留最后一次读数并转灰，不是实时（想确认是不是还在测就开一次生成）；解码 / 预填充小字为均值·峰值，Draft 为接受·生成，不再写「上次」 |
| 速度类读数从没出现、一直是 `—` | Hub 快照是否从未收到该引擎行；或该族根本没有解析规则；或引擎自报为空（`state` 非 generating 时不采 0） |
| 刚开监控时速度数值是灰的 | 正常：Hub 中已有的历史快照不算本窗实时，收到新记录后才转为 `Foreground`（Draft 为 `Success`）；火花条只喂本窗实时样本 |
| 监控与主窗指标条数值不一致 | 两者是否都读 `EngineOutputHub.Snapshot()`；不应再有窗体私有 `LiveGenParser` |
| 进度条拍出来是空白 | 抓图方式不对：要用 `PrintWindow(hwnd,hdc,2)` 而非只截控件内容 |
| 状态/专家缓存恒 `—`（strata 引擎） | 请求是否带 `Accept: application/json`（否则拿到 Prometheus 文本解析失败）；`ActiveRun.Plan.Endpoint` 是否存在 |
| 磁盘恒 `—`（所有引擎） | 是否**以管理员运行**（LHM 非管理员枚举不到 Storage 组）；再看是否装盘控/盘是否被 SMART 拒 |
| PCIe 速率恒 `—` | LHM 是否出 `GPU PCIe Rx/Tx`（非 NVIDIA / 驱动不同可能没有），非 strata 引擎时没有退路 |
| 字号比别的页小一档或大一档 | 面板里是否又加了本地 `TextBlock.metric-value` / `.section-title` 覆盖；这两条只在 `Styles/Foundation.axaml` 定义 |
| 主窗监控页出现置顶/清峰值/复位 | `MonitorPanel.axaml.cs:ShowWindowActions` 是否被误开；内嵌时必须留在默认 `False` |
| 主窗监控页没有最近请求卡 | 是否被误设 `ShowRequestTable=False`（只有独立壳关它）；或当前会话的引擎无 `requests` 表 |
| 专家缓存卡不出现 | 引擎家族不是 Basalt/Strata，或 `/metrics` 未给出任一专家数字段且日志 done 行也无 `hit=` 命中率（llama.cpp 正常整卡隐藏） |
| 缓存复用环不显示 / 显示 `—` | 无会话、无 `/metrics` 或无 `requests` 表时整环隐藏；有表但首行 `prompt_tokens` ≤ 0、`reused` 缺失/为负/大于 prompt 时显示轨道环 +「—」（`—` 也是无有效值的正常态） |
| 信号/状态停在旧值 | 失败帧是否被沿用（应当整帧 `Snapshot.None`） |
| 首 token 延迟恒不显示 | llama.cpp 只在**请求结束行**打 `prompt eval time`；Strata 的 `request` 末行要 `STRATA_REQUEST_LINES=1` 才打（否则整族都拿不到）；NInfer 要同一行里既有 `prefill X tok/s` 又有 `(N tok)` |
| 速度卡 / 功耗峰值一直为 `—` | `_peak` 本窗口还没读到值（只在拿到读数时增长），或该路读数没读通；峰值只在 GPU 功耗 `GpuPowerStatsText` 与解码 / 预填充 `FmtStat` 中显示 |
| 硬件格没有余量/峰值小字、没有管理员锁图标、功耗没有占比条/上限小字 | 正常：01 硬件格只绑 `Value`（CPU 占用 / 内存另带 4 px 占比条），Note 只在三速卡绑定；监控页顶部不显示页面级 `arc:Alert`，缺权限 / 缺读数只显示 `—`；最近请求卡无行时右上仍按四态显示原因 |
| 监控页顶部没有无会话 / 无 `/metrics` / 缺管理员提示 | 正常：页面级 `arc:Alert` 已移除（VM 的 `EngineNotice*` / `AdminNoticeVisible` 与 `DescribeEngineNotice` 自检仍保留但不渲染）；缺读数显示 `—`，仅最近请求卡无行时右上显示四态原因 |
| 读数颜色与画板 / token 不一致 | 核对 VM 颜色是否取 Calm Console 语义 token（`LlmLauncher.App/Theme/Palette.cs:Tokens` 单一来源，不再硬编码 RGB）；逐控件颜色与阈值见 §4 配色段 |
| 曲线不出现 | `History` 有效点是否 <2（至少 2 个真实样本才画线）；解码/预填充只认日志 `Live` 或引擎 `/metrics` 自报正数、Draft 只认日志 `Live` 且未 stale；空闲/停止/换会话时曲线冻结常驻而不是清空，新样本会继续追加 |
| （历史坑，WinForms 时代）缩放窗口时瓷砖里出现竖条「梳齿」、静置也不消 | 旧实现靠 `Resize += Invalidate(true)` 修；Avalonia 布局系统自动重绘，MetricBar 自绘无需此法 —— 若仍见残影，先查是不是自绘逻辑漏了重画，而不是套旧方案 |

> AI生成
