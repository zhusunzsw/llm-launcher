# 模块：性能监控采样与实时读数

> 读者：要看硬件占用/余量、实时 tok/s、prefill、draft 命中、模型存活时间的人。
> 覆盖源码：`LlmLauncher/3.功能实现/5.性能监控/SystemSampler.cs`、`LlmLauncher/3.功能实现/5.性能监控/LiveGenParser.cs`、`LlmLauncher/1.窗体界面/MonitorForm.cs`、`LlmLauncher/1.窗体界面/MonitorForm.Designer.cs`
> 校对：112d7bf（Strata 规则加入 LiveGenParser.cs，本页 §2 已同步）

## 0. 一句话

两条独立数据源：**硬件**走 `SystemSampler`（进程内 LHM 传感器，每秒一帧），
**生成速度**走 `LiveGenParser`（喂引擎控制台行）。两者在 `MonitorForm` 的 1 秒定时器里合成显示。

**监控面板不依赖服务运行** —— 未启动时照常看 CPU / 内存 / GPU，那正是它的一半用途。

## 1. `SystemSampler` —— 硬件采样

**唯一的 NuGet 依赖**：`LibreHardwareMonitorLib` **0.9.6**。

> ⚠️ **必须 ≥0.9.6**：0.9.5 打不开 PawnIO 2.x，CPU 温度/功耗恒 0（管理员也一样）。
> 且它**不 P/Invoke `PawnIOLib.dll`**，直接 `CreateFile` 设备 —— 「预加载 DLL 就能修」是错方向。

选它而不是每秒 spawn `nvidia-smi`：后者在 WinExe 下每秒闪一个黑窗，
而 LHM 在进程内读传感器，无子进程、无窗口。

**线程模型**：后台线程 `Loop`（`IsBackground = true`，`Name = "sys-sampler"`）每秒 `Update()` 一次传感器，
UI 只读快照。`_pc` **惰性打开**：`Open()` 失败要能重试（失败后 5s 再试，别空转），
非 NVIDIA / 无驱动也不抛给 UI。

```csharp
public readonly record struct Snapshot(
    double? CpuLoadPct, double? CpuTempC, double? CpuPowerW,
    double? MemUsedGb, double? MemTotalGb, double? MemLoadPct,
    double? GpuLoadPct, double? GpuMemUsedMib, double? GpuMemTotalMib,
    double? GpuTempC, double? GpuPowerW, string? GpuName,
    bool Available, string? Error);
```

**读不到的项一律 `null`，绝不用 0 顶替**。`Read()` 不阻塞（采样线程没跟上时给的是上一帧）。

> **CPU 温度 / 功耗额外加 `> 0` 守卫**：PawnIO 不通时 LHM 返回 **0 而非 null**。
> 这是本项目「null 不用 0 顶替」规则的唯一例外补丁。

## 2. `LiveGenParser` —— 实时 tok/s / prefill / draft

数据源是**引擎控制台行**（`LauncherService.LogLine`，后台线程），不额外开 HTTP 轮询。
按 `Engine.IsLlamaFamily` 分两族（`ninfer` → NInfer 规则，其余 → llama.cpp 规则）；
ctor 收 `bool isLlamaFamily` 而不是格式名，**判据只有 `Engine.IsLlamaFamily` 一份**。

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
| llama | prefill | `prompt eval time\s*=\s*[\d.]+\s*ms\s*/\s*([\d,]+)\s*tokens\s*\(\s*[\d.]+\s*ms per token,\s*([\d.]+)\s*tokens per second\)` |
| Strata | 实时 tok/s | `\[strata\]\s.*?\d[\d,]*\s+of max\s+\d[\d,]*\s+tokens,\s+([\d.]+)\s+tok/s` |
| Strata | prefill | `\[strata\]\s+request prompt\s+(\d[\d,]*)\s+cached\s+(\d[\d,]*)\s+output\s+\d[\d,]*\s+prompt_read\s+[\d.]+\s+ms\s+total\s+[\d.]+\s+ms\s+prefill\s+([\d.]+)\s+tok/s\s+decode\s+[\d.]+\s+tok/s` |
| NInfer | decode | `\|\s*decode\s+([\d.]+)\s*tok/s` |
| NInfer | prefill | `\|\s*prefill\s+([\d.]+)\s*tok/s\s*\(\s*([\d,]+)\s*tok\)` |
| NInfer | mtp 接受 | `mtp accepted\s+([\d,]+)/([\d,]+)` |
| NInfer | mixed 接受 | `mixed speculation accepted\s+([\d,]+)/([\d,]+)` |

> Strata 的 phase 段用 `.*?` 吸收（`writing a tool call: <名>` 含冒号，钉不死），只锚尾部
> 无歧义的 `N of max M tokens, X tok/s`。`done:` 行（`[strata] done: 120 tokens in 10 s (20.0 tok/s)`）
> **故意不匹配** —— 它没有 `of max` 结构，是全程均值而非瞬时窗口，命中会覆盖掉最后一条实时读数。
> Strata 的 prefill token 数取 `prompt − cached`（缓存命中部分没被重新处理，与 llama.cpp 口径一致）。

> ⚠️ **不 `^` 锚定**：引擎行带时间戳 + 级别前缀（`2026-10-08 09:55:13.353  INFO  …`），
> 锚定会**静默失配**。数字可能带千分位逗号，剥掉后再 `double.Parse(InvariantCulture)`。

## 3. `MonitorForm` 显示

`TableLayoutPanel` 2 列 × 8 行（6 个 `100F/6F` 行 + 状态行 26px + 副标题行 20px），
`ClientSize = 640×740`、`MinimumSize = 560×778`。

| 行 | 左列 | 右列 |
|---|---|---|
| 0 | CPU 占用 | 内存 |
| 1 | CPU 温度 | CPU 功耗 |
| 2 | GPU 利用率 | 显存 |
| 3 | GPU 温度 | GPU 功耗 |
| 4 | 实时生成速度 | prefill 速度 |
| 5 | draft 命中 | 模型存活时间 |
| 6 | 状态行（跨两列） | |
| 7 | 副标题（跨两列） | |

**瓷砖结构**（`MakeTile`）：`Panel`（`Surface` 底 + `Paint` 画 `BorderStrong` 边框）内含
标题 `Label`(BoldFont, 12,8) + 值 `Label`(Consolas 15F Bold, 12,26, 高 26, `AutoEllipsis`)
+ 进度条 `Bar`(12,54, 高 10) + 备注 `Label`(SmallFont, 12,68, 高 14, `TextAlign=MiddleRight`)。
`Panel.SizeChanged` 里统一把宽度设为 `Math.Max(10, p.Width - 24)` ——
**瓷砖在布局前宽度是 0，只能在 `SizeChanged` 里补**；纵向也在同一处重排（备注贴底、
条在其上、值在标题与条之间居中），所以上面的 y 只是初始值。

**行高下限 96px，否则进度条会被值 Label 盖掉**：条顶 = `H - 22 - 8 - 10`，必须 ≥ 值 Label 底边
`26 + 26 = 52`（实测取 56）→ `H ≥ 96`。行高不足时 `bar.Top` 被钳到标题底、落进值 Label 的
矩形内，而值 Label 是不透明底且 z 序在上，重绘会用父面板底色把条整个抹掉 ——
屏幕上**一条都看不到**（这正是「进度条消失了」的真实原因，代码从未被删）。
窗体的 `ClientSize`/`MinimumSize` 必须按这个下限配，改纵向堆叠时要一起改。

**进度条只画有天然上限的项**：`fraction == null` 时**整条隐藏** ——
功耗 / 速度 / 存活时间没有上限，画个空槽会被读成「0%」。

**配色 / 格式辅助**：`LoadColor(pct)` = ≥90 红 / ≥70 黄 / 其余绿；`TempColor(c)` 同档；
`Fmt(TimeSpan)` = ≥1 天 `"{d}天 hh:mm:ss"`，否则 `hh:mm:ss`。

### 3.1 线程模型（与 `BenchForm` 同规矩）

- `_launch.LogLine += OnEngineLine` —— **后台线程触发，只 `lock (_liveGate) _live.Feed(line)`，绝不碰控件**；
- 1s `System.Windows.Forms.Timer` 里 `Refresh_()`：读 `_sampler.Read()` 快照 + 读解析器属性 → `SetValue/SetBar/SetNote`；
- `FormClosed`：`_timer.Stop()` + `_launch.LogLine -= OnEngineLine` + `_sampler.Dispose()`。

### 3.2 陈旧读数守卫

```csharp
// 生成停下后 tok/s 会一直停在最后一次读数上 —— 超过 StaleAfter 就灰掉，别冒充实时。
// 服务已停则立刻撤下（不等 6s）：死进程的读数一分钟都不该留在屏幕上。
// _liveSinceOpen 挡住「开窗前回灌的历史行」：那些行没经过 OnEngineLine。
var stale = !_liveSinceOpen || !_launch.IsRunning || tpsFresh != LiveGenParser.Freshness.Live
            || DateTime.Now - tpsAt > StaleAfter;
```

`StaleAfter = 6s`。prefill 的 `Live` 分支同判据；draft 与 prefill 的 `LastRequest` 分支**只判
`!_launch.IsRunning`** —— 它们天然不新鲜，用文字写明「上一请求」而不是靠过期灰掉。

**限定词放小字行**：数值行只放 `{p:F1} tok/s` / `{d:F1} %`，`上一请求 · 101/102`、`1,177 tok` 放 note。
数值行加长会被 `AutoEllipsis` 截成 `99.0 %（上一请...`。

**存活时间**读 `_launch.Uptime`（`LauncherService.StartedAt`），**面板不自己数秒**。
运行中 → 绿色 `Fmt(up)` + note `启动于 {st:HH:mm:ss}`；未运行 → `—` + note `服务未运行`。

**副标题**（诚实措辞）：`s.CpuTempC == null && s.CpuPowerW == null` 时追加
`" · CPU 温度/功耗需以管理员运行（依赖 PawnIO 驱动）"`。

## 4. 主窗接线

`MainForm.OnMonitorClick`：非模态单实例（`_monitorForm is { IsDisposed: false }` 则只置前）；
**不加 `IsRunning` 前置判据**（与「测速」不同）。
`_selEngine?.ModelFormat ?? string.Empty` 传给 `MonitorForm` —— 引擎族决定解析哪一族实时格式串；
未启动时按当前下拉选中的引擎给，够用 —— **面板起来后引擎重启也不换族**（用户重开面板即可）。
`LogBox.Lines` 作为 `existingLog` 快照先喂一遍（tok/s 行约每 3s 一条，不预热就白等一个周期）。

底栏按钮顺序（右起）：`StartBtn` 110 / `StopBtn` 76 / `MonitorBtn` 70 / `BenchBtn` 70，
`StatusLbl` 占余下宽度。

## 5. 验证方法

`Control.DrawToBitmap` **会漏画后加入 / 自绘的控件**（进度条会拍成空白），
必须用 `PrintWindow(hwnd, hdc, 2)`（`PW_RENDERFULLCONTENT`）抓真窗口。
判定读数是否真的显示要**读控件的 `Label.Text`**，不能靠截图肉眼判断。

## 6. 排查清单

| 现象 | 查什么 |
|---|---|
| CPU 温度/功耗恒 0 | LHM 版本是否 ≥0.9.6；是否管理员运行；PawnIO 是否装了 |
| 所有读数恒空 | `ModelFormat` 是否传对（族选错）；引擎行是否根本没进 `Feed` |
| tok/s 停在最后一次不归零 | 陈旧守卫是否被删 |
| 进度条拍出来是空白 | 用的是 `DrawToBitmap` 而不是 `PrintWindow` |
| 实时速度不显示 | `_liveSinceOpen` 是否挡住（历史回灌行不算） |

> AI生成
