# 模块：测速页与三级基准矩阵

> 读者：要跑基准、读结果、改测速口径的人。
> 覆盖源码：`LlmLauncher.App/Views/BenchPanel.axaml`、`LlmLauncher.App/Views/BenchPanel.axaml.cs`、`LlmLauncher.Core/Bench/BenchmarkService.cs`、`LlmLauncher.Core/Bench/BenchmarkRunner.cs`、`LlmLauncher.Core/Bench/CorpusGen.cs`、`LlmLauncher.Core/Launch/EngineOutputHub.cs`、`LlmLauncher.Core/Launch/LaunchPlan.cs`、`LlmLauncher.Core/Data/EngineCapabilities.cs`、`LlmLauncher.App/ViewModels/BenchViewModel.cs`
> 校对：70b2cee（2026-12-15 已确认缺陷修复后复校）

## 0. 一句话

主窗「测速」档下的一级页（不再弹独立窗），一次点选档（快测/标准测/全面测），跑完给中位/最优/p95 与逐段速度曲线，汇总行追加到
`bench-history.csv` 供换版本后回归对比。页面随时可进：没有运行会话时用当前选择的引擎/模型建预览 VM（`RunId = 0`），完整面板照常显示，只有页内「开始测速」禁用。

**分层**：
- `BenchmarkService` = 单请求引擎（发一条流式 chat + 从 Hub 查询对应控制台行 + 收齐读数）；
- `BenchmarkRunner` = 场景编排（预热 / 多轮统计 / 并发 / 复用 / 换页 / 历史 CSV）；
- `CorpusGen` = 三语料生成；
- `BenchPanel` / `BenchViewModel` = 主窗内的测速页；VM 由 `MainViewModel` 按 `RunId` 持有，换会话即 Dispose（见 [`../ui/aux-forms.md`](../ui/aux-forms.md)）。

## 1. 单轮口径

对齐 NInfer 复现白皮书 §8.5「短测」（**外部文档，未入库**）：

| 项 | 值 | 为什么 |
|---|---|---|
| 语料 | 数数字（可预测输出） | 投机解码头（mtp/dflash2）全速发挥 |
| `max_tokens` | 1000（config `测速.maxTokens`） | 长出 |
| `temperature` | `0`（代码里固定，不进配置） | 可复现 |
| `reasoning_effort` | `none` | 关思考，防思考 token 吃掉 `max_tokens` |

散文 / 思考题面实测会把 decode 拉低 **3~6 倍**（投机接受率 **91.5% vs 28.8%**），测不出引擎真实速度。

## 2. `BenchmarkService` 接口

```csharp
public sealed class BenchmarkService
{
    public BenchmarkService(EngineOutputHub output, long runId);
    public SingleBenchResult RunOnce(BenchRequest rq);     // 一条流式请求的完整读数（阻塞，约定后台线程调用）
    public Task<BenchProbeResult> ProbeReadyAsync(EngineEndpoint endpoint, string? apiKey, CancellationToken cancel);
    public long CurrentSeq();                              // Hub 当前会话序号（做水位）
    public int CountSelectLines(long sinceSeq);            // kvmem_score: SELECT 行数（换页判据）
}
```

> KV 池容量由 `EngineLogLines.ParseKvCapacity` 解析（`LlmLauncher.Core/Launch/EngineOutputHub.cs`），
> `EngineOutputHub` 在收行时调用一次并把结果保存在会话摘要里；
> 测速页打开时直接读摘要，不受主窗过滤、清空或 2000 行裁切影响。

**开跑前先探测就绪**：`BenchViewModel` 调 `ProbeReadyAsync`（实现在 `ReadyProbe`，主窗同用同一口径）轮询 `GET /v1/models`（最多 120s），
200 才建 runner；401/403/404 判永久失败，连接拒绝/5xx 继续等。连接类失败与永久失败都不再跑六场景，
只弹一次原因；`BenchmarkRunner` 把这条失败标 Fatal 后立即收尾，CSV 备注写 `失败：<原因>`。

就绪探测的 200 响应同时带回第一个 `data[].id`。config「测速.model」为空时，`BenchViewModel` 用它作为 chat 请求的 `model`；不配这个兜底，Basalt 等要求 model 的服务会在正式请求时报 404 `model is required`（就绪探测仍 200，六个场景全 0 行）。config 显式填了 model 时以 config 为准。

全线程安全。HTTP 层是**静态单例 `HttpClient`** + `SocketsHttpHandler` 连接池复用
（每请求 new 会堆 TIME_WAIT + 重复 TCP 握手）。**超时不设在 `HttpClient.Timeout`**，
由每次请求的 linked CTS `CancelAfter` 控制 —— 顺带覆盖读流中途卡死；取消/超时在 `catch` 过滤器里分流报错。

**`BenchRequest`**：`Host` / `Port`（required）、`Prompt`、`Model`（空 = 不发，llama-server 不匹配会 404）、
`ReasoningEffort`（空 = 不发）、`Messages`（多轮，复用测试用；非空则忽略 `Prompt`，内部 `DeepClone`）、
`MaxTokens`、`TimeoutSeconds`、`SendStreamOptions`（只来自 `EngineCapabilities.SupportsStreamUsage`）、
`UseEngineLine`（并发场景 `false`：`req#` 行对不上号）、`ApiKey`、`Cancel`。

**`SingleBenchResult`**：`Ok` / `Cancelled` / `Error`、`TtftMs`、`TotalMs`（客户端墙钟，含网络与收流开销）、
`PromptTokens` / `CompletionTokens` / `MaxTokens`、`PrefillTokS` / `DecodeTokS`、
`CachePct`（`-1` = 引擎没报）、`FinishReason`、`SpecAccepted`、`Source`（引擎控制台行 / 响应 timings /
客户端估算 / 并发合计）、`OutputText`（正文，复用测试第二轮要回灌 assistant 消息）、
`Curve`（`IReadOnlyList<(double AtTok, double TokS)>`，每 50 token 一段瞬时速度）。

**跑满判据**：`RanFull => CompletionTokens >= 98% MaxTokens || FinishReason 含 "limit"`。

## 3. 读数三级合并

优先级从高到低，结果里标注来源（`Source`）：

| 级 | 来源 | 覆盖字段 | 引擎 |
|---|---|---|---|
| ① | 控制台 `req#N done` 行 | TTFT / prefill / decode / prompt / output / cache% / 结束原因 / 投机接受率 | NInfer |
| ①b | 引擎末行的 `acc=` / `dl=`（Hub 实时解析快照） | 投机接受率%、每窗口 token 数（`Slots 32..`） | Basalt / llama.cpp |
| ② | 响应 `timings` 字段 | `prompt_n`/`prompt_ms` → prefill；`predicted_n`/`predicted_ms`、`predicted_per_second` → decode | llama.cpp / NInfer |
| ③ | 客户端计时估算 | TTFT ≈ prefill；总时长 − TTFT ≈ decode | 兜底 |

并发场景 `req#` 行对不上号，主动降级到 ②③（`UseEngineLine = false`）。

## 4. 请求构造

`stream=true`、`temperature=0`、`max_tokens`、`reasoning_effort`、`model`（空不发），
`EngineCapabilities.SupportsStreamUsage=true` 才加 `stream_options.include_usage=true`；
日志解析族不参与这个判断。

**非对象 JSON 一律跳过**：`include_usage` 下 OpenAI 语义允许正文块写 `"usage": null`、真正的 usage 放末尾
`choices: []` 的单独块（Basalt 0.7.0 正是如此）；`JsonElement.TryGetProperty` 撞上 Non-Object 元素会**抛异常**
而不是返回 false，所以 `choices[i]`/`delta`/`usage`/`timings` 每层取值前都先验 `ValueKind`，顶层不是对象的心跳行直接跳过。

**防缓存命中**：prompt 首部拼随机盐 `【随机编号 NNNNNNNNN】` —— KV 前缀复用会让第二轮起 TTFT 塌到毫秒级，
测的就成了缓存命中而不是 prefill。`cache% ≥ 5%` 时结果行追加警告。
**复用测试两轮不加盐**（前缀必须逐字节一致，那正是要测的东西）。

**TTFT** = 首个非空 `delta.content` 或 `delta.reasoning_content`（推理模型先吐思考 token）。

**逐段曲线**：delta 按字符累计采样，用引擎自报 `completion_tokens` 标定 chars→token 比例，
每 50 token 段线性插值出瞬时 tok/s。能看出换页塌陷、收尾掉速这类**终值会掩盖**的退化。

## 5. 控制台行解析（NInfer 路径）

llama.cpp 不打 `req#` 行 → 水位后找不到 `started` → 不等待、零开销。

1. `RunOnce` 发请求前直接取 `EngineOutputHub` 当前 `LastSeq` 作为水位；水位之后才认
   `req#N started`（最近一条）与本请求对应。水位不依赖后台消费线程，避免队列积压把请求前的旧行算进来；
2. 客户端读完 SSE 流后轮询（100ms × 上限 3s）等 `req#N done` 行 —— 引擎打这行可能晚于客户端读完流；
3. 控制台窄行折行：续行以 `|` 或含 `tok/s|accepted|cache` 键拼回，最多拼 3 个物理行；
4. 正则逐项抽取（数字可能带千分位逗号，剥掉后再 `double.Parse(InvariantCulture)`）：

```
RxReqStart   = req#(\d+) started              // 不锚 ^：时间戳+INFO 前缀
RxDoneReason = done \| [^|]+ \| ([^|]+) \|
RxDonePrompt = \| prompt ([\d,]+)
RxDoneOutput = \| output ([\d,]+)
RxDoneCache  = \| cache [\d,]+ \(([\d.]+)%\)
RxDoneTtft   = \| TTFT ([\d,.]+) ?(ms|s)\b   // 单位自适应：s → ×1000 归一到 ms
RxDonePrefill= \| prefill ([\d,.]+) tok/s
RxDoneDecode = \| decode ([\d,.]+) tok/s
RxDoneAccept = accepted ([\d,]+)/([\d,]+)(?: \(([\d.]+)%\))?
RxSelect     = kvmem_score:\s*SELECT
```

真实行样例：
```
2026-10-08 09:55:13.353  INFO  req#1 done | openai-chat | output limit | prompt 1,141 | output 200 | cache 0 (0.0%) |
  TTFT 1.6s | total 3.6s | prefill 715.8 tok/s | decode 101.5 tok/s | mtp accepted 173/176 (98.3%)
```

> ⚠️ **不能 `^` 锚定**：真实行带时间戳 + `INFO  ` 前缀，锚了 `^` 则 `req#` 行全部匹配不上，
> 读数**静默**退回响应 timings（cache% / 投机接受 / 结束原因全丢）。
> 另：**TTFT ≥1s 时单位是 s 不是 ms**（`TTFT 1.6s`），需按单位归一到 ms。

**会话数据源**：`BenchViewModel` 只把自己的 `RunId` 和 Hub 交给 `BenchmarkService`。
查询时会剥掉 `[stderr] ` 前缀，并只读该 `RunId` 的原始环形缓冲；不存在测速页自己的第二份日志列表。
若 `watermark + 1 < FirstSeq`，说明水位后的第一行已被环形缓冲淘汰；`req#` 等待会放弃而不是猜测错配。
`CountSelectLines` 只统计当前仍存活的 SELECT 行，不做越界补偿。

**会话失效**：主窗启动新运行、停止或引擎退出时，`BenchViewModel.cs:OnRunChanged` 订阅 `LauncherService.RunChanged` 立即处理。若 Runner 或 readiness
仍在跑会立即取消；旧的“开始”按钮不再有效，迟到结果不能覆盖失效状态。

## 6. `BenchmarkRunner` 场景编排

事件 `LogLine` / `ScenarioDone` / `AllDone`（在 Run 线程触发）；`Stop()` 取消。

### 6.1 场景集（`BuildScenarios`）

| 级别 | 场景 |
|---|---|
| **L1 快测**（≈1 分钟） | 数数字 pp≈1100 出 1000 |
| **L2 标准测**（≈5-10 分钟） | 三语料（数数字 / 随机四位数 / 散文）+ 长度阶梯（pp128 / 4k / 16k / 64k 勾选）+ 短出 128 |
| **L3 全面测**（30 分钟以上） | 再加并发 ×2/4/8 + 超窗换页（KV 池 ×1.25/×2.5/×5，统计 SELECT 行）+ 复用测试 |

长稳（热衰减）是高级选项里的 **opt-in**（标准测/全面测可勾，快测没有），不属于上面任何一档的默认场景。

### 6.2 每场景

**预热 1 轮丢弃**（JIT / 显存分配 / GPU 升频）→ **正式 N 轮**（config `rounds`，默认 3）→
中位 / 最优 / p95 聚合（decode 中位在偶数轮取偏低一侧，宁低估不虚标）；曲线与投机接受取中位轮。

**decode 只统计「跑满」轮**：早停轮的几个 token 瞬时速度是噪声。
- 全部早停 → decode 置 `-1`（界面显示「-」）并在备注给出 finish 原因与实际输出数；
- 部分早停 → 只统计跑满轮并备注丢弃数。

**TTFT / prefill 不受早停影响**，用全部轮。

**并发轮** = N 条并行请求（`UseEngineLine = false`），decode 报**合计吞吐**，prefill 位列**单路中位**。

**超窗换页**：题面 = KV 池 ×1.25 / ×2.5 / ×5，用 `CountSelectLines` 统计 `kvmem_score: SELECT` 行数验证换页在跑。

**复用测试**：随机四位数长题面问两针，判据 `cache ≥90%` 且第二轮 TTFT 塌缩过半，针答打分不只数 token。
结论**只写进备注字段**（`Notes`）—— 曾有的一轮专用结构化字段（第二轮 TTFT / cache% / 命中布尔）已删：
一行的结论塞一行备注就够，结果表与 CSV 不为单场景加列。

**测速页不采 GPU 数**：要看显存/温度/功耗/利用率，用并行的性能监控页 —— 它走 `SystemSampler`
进程内传感器，见 [`monitor.md`](monitor.md)。热降频会让后几轮变慢，没监控会误判成引擎问题，
这条建议依然成立。

### 6.3 语料（`CorpusGen`）

```csharp
public enum BenchCorpus { Counting, RandomDigits, Prose, Custom }
public static class CorpusGen
{
    public static string CountInstruction(int lastNumber);          // 带终点的续数指令
    public static string Counting(int targetTokens);                // 1 2 3 … N
    public static (string Prompt, int[] Numbers) RandomFourList(int targetTokens, int seed); // 种子随机四位数（复用测试要对「第 N 个数字」打分，返回数字列表）
    public static string Display(BenchCorpus c);
}
```

| 语料 | 形态 | 用途 |
|---|---|---|
| 数数字 | `1 2 3 … N` + **带终点的续数指令**（「一直数到 N+10000 为止」） | 可预测输出 ⇒ 投机头全速 |
| 随机四位数 | 种子随机列表 + 复述指令（返回数字列表供复用测试打分） | 不可预测 ⇒ 投机头最差情形 |
| 散文 | 固定题面（~100 token） | 居中对照 |

> ⚠️ **数数字指令必须带终点**：无界的「接着往下数」会被部分模型（如 Swift-RCO IQ3_S，贪心）
> 理解成一问一答，输出几百 token 就 EOS —— decode 全废、跑不满。带终点后同模型同参数跑满、
> finish=length。三者一起才能说清投机解码的真实收益。

真实题面 token 以**引擎自报**为准，不靠客户端估算。

### 6.4 历史 CSV

Runner 在正常结束或取消后的收尾路径中，把已完成的汇总行追加 `<AppRoot>\bench-history.csv`（**UTF-8 BOM**，Excel 友好），未完成的取消行不入库。停止命令只发送取消；写盘完成后才通知 UI 结束，因此重复停止不会重复写入或提前截断结果集合。

**表头（28 列，常量 `BenchHistoryStore.HistoryHeader`）**：
```
时间,引擎,模型,场景,题面tok,出tok,并发,轮数,TTFT中位ms,prefill中位tok/s,decode中位,decode最优,decodep95,投机接受,cache%,语料种子,备注,参数档,运行指纹,读数来源,decode均值,decode标准差,冷/热,ITL中位ms,ITL p95ms,TPOT中位ms,E2E中位ms,矩阵快照
```

> **CSV schema 只在 `BenchHistoryStore`**：测速页的「历史趋势」通过 `BenchHistoryStore.ReadTrend` 读取
> （第 0 列时间、第 1–3 列引擎/模型/场景过滤、第 10 列 decode 中位、第 18 列运行指纹、第 19 列读数来源）——
> 写侧与读侧改列必须同步，表头串与读侧都只认位置不认列名。

- `出tok` = **实际完成中位**（非上限）；
- `参数档` = 默认/预设档名/配置内参数/引擎默认；
- `运行指纹` = 启动指纹 + 当前测速矩阵（级别/轮数/语料/阶梯/并发/复用/换页/reasoning/max_tokens等）的稳定短哈希；
- `读数来源` = 引擎控制台行 / 响应 timings / 客户端估算 / 并发合计；
- **语料种子** + 场景长度可复现随机数语料；
- **速度数连同口径（引擎/模型/场景/并发）一起入行** —— 缺口径的数不许进结论。

**新增 8 列（第 20–27 列）口径**（列序固定追加在原 20 列之后，旧列位置与含义不动）：
- `decode均值`：跑满轮 decode 速度的均值；
- `decode标准差`：同口径的标准差，样本 n-1，样本 <2 写空；
- `冷/热`：引擎启动后首跑记「冷」（不参与运行指纹），其余记「热」；
- `ITL中位ms`：内容 chunk 间隔的中位（首个间隔是 TTFT→首块，不算；按 chunk 计、含序列化开销，一个间隔可能携带多 token）；
- `ITL p95ms`：同口径的 p95；
- `TPOT中位ms`：(总时长−TTFT)/(完成数−1) 的中位；
- `E2E中位ms`：整轮墙钟；
- `矩阵快照`：可读参数矩阵（级/轮/pp≈/出/并发/语料/超时/reasoning/流usage/kv池，换页/复用场景附加标记）。

**趋势同时比较同一运行指纹与读数来源**。参数档、命令行、环境变量、模型/二进制、测速矩阵或读数口径变化后，
旧点不会混进新曲线；标题显示短指纹与来源。旧 17/19 列历史行仍保留，但缺少完整口径，不进入新趋势。
趋势读数默认排除「冷/热=冷」的行（内部有开关可包含）。

**表头迁移不在测速前清空文件**：追加新结果前，已知旧表头（含 20 列 `Legacy20Header` 白名单）原位升级为 28 列新头，旧数据行原样保留。
零字节文件会先补表头；未知列布局拒绝追加。读历史时 20 列旧行与 28 列新行可共存；20 列旧行没有新列读数（为空），仍可参与趋势。

**一次运行的身份用毫秒时间戳**，裁剪按时间列排序而不是文件出现顺序，避免 Excel 重排后误删新批次。

**落盘后按 `测速.historyRuns`（默认 10）裁剪**（`BenchHistoryStore.Trim`）：同一时间戳 = 同一次运行，取末 N 组。
每次落盘后重写整个文件（文件很小），顺带：
- 归一化老行时间列（`2026/10/8 9:41` → `2026-10-08 09:41:00`）—— 同列两种写法会让 Excel 排序把它们分成两组；
- 丢弃脏行/残行 —— **真特征是「时间列为空」**，不是「没有逗号」（列错位残留行逗号一个不少）。

> **裁剪必须在写入器释放之后调用**：`AppendHistoryCsv` 里若把写入器留在方法作用域内又同域调
> `BenchHistoryStore.Trim`，后者 `File.WriteAllLines` 同一路径撞上未释放的句柄会抛 `IOException` 并被自身
> `catch { }` 吞掉 —— 裁剪、归一化、丢脏行**三项一起静默失效**，文件无上限增长。故写入器用
> `using (…) { … }` 块包住，裁剪移到块外；`BenchHistoryStore.Trim` 返回失败原因（空串 = 成功），
> 调用点把非空原因记进日志，不再无声。

写入侧一次运行只调一次 `DateTime.Now`（逐行取会跨秒被切成两次运行）。

文本字段写入前剔除换行；以 `=` `+` `-` `@` 开头的字段加 `'` 前缀（Excel 公式注入防护）。

### 6.5 长稳（opt-in）与跨行对比

**长稳**：固定「数数字 pp≈1100 出 256」短请求循环 N 分钟（1–30，默认 5），每 30s 成一个窗口；
末窗/首窗 < 0.9 判掉速，备注写两个窗口的均值与百分比（判据也写进去）。场景硬上限 = 时长 + 120s，
单请求超时仍是「超时秒」——长稳跑的是短请求循环，不会被它截断；用户中止时只统计已跑完的轮。
温/功耗由宿主接监控页快照；监控页没在采样就记「监控页未开，温/功耗未采」（测速页不自己开 LHM，
同一个 `Computer` 归 `SystemSampler` 独占）。长稳时长进运行指纹（`long-run` 键），改时长不会混进旧趋势。

**跨行对比（最小版）**：选中一条结果时，表下详情多一行「对比上次 ……」。取同引擎/模型/场景、
时间戳更早的最近一次运行，逐字段比较矩阵快照列（级 / 轮 / pp≈ / 出 / 并发 / 语料 / 超时 / reasoning /
流usage / kv池，以及换页 / 复用 / 时长标记），只列不同项；两行运行指纹不同时先写
「⚠ 运行指纹不同，不可直接比」，不静默并排。上次行是 20 列旧版本时写「没有矩阵快照」。

### 6.6 题集（opt-in）

题集是**第四种语料**，高级选项里勾「加挂 12 题小集」才跑（只挂标准测/全面测，快测没有）；
三档默认矩阵、档位文案与「数数字/随机四位数/散文」三语料都保持原样。场景名形如「题集 mid-2k-zh 出128」，
矩阵快照多一项「题集=id@内容短哈希」。
每个题集请求使用对应题目的正文；配置里的自定义提示词只用于自定义语料场景。

- **单遍 + 整体预热**：第一题前预热一次，之后每题只跑 1 遍（不复用「预热 + N 轮」管线，否则耗时 ×(N+1)）；
  题面里的 `repeat` 控制同一题连问几遍（上限 5），场景名加 `#k` 区分。
- **内置 12 题**：短×3、≤512×3、2K×2、8K×2、长输出×1、JSON×1；长题由内置草堆按目标 token 重复拼出
  （中文字/ token 比例因分词器而异，真实题面长度以引擎自报为准）。
- **外部覆盖**：`<AppRoot>/bench-suite/*.jsonl` 存在时整组替换内置。每行一题：
  `{"id":"mid-001","bucket":"mid","tags":["zh_en"],"prompt":"…","max_output_tokens":256,"repeat":2}`，
  也可以给 `turns:[{role,content}]`（会被拼成一题）；空行与 `#` 注释跳过。
- **信任边界**：坏行跳过并在日志写「文件名:行号 原因」；`prompt` 超 200,000 字符、缺 id/prompt 跳行；
  `max_output_tokens` 夹到 1–4096、`repeat` 夹到 1–5、总题数封顶 60；一条有效行都没有就回退内置并写明原因。
  本批不支持 `filler`/NIAH 合成字段（长题靠内置草堆）。
- **指纹**：`suite=id:内容短哈希` 进运行指纹——同文件名改了题面也不可比；只勾选不跑的档位不受影响。

### 6.7 引擎侧 /metrics（第④读数源）

llama.cpp 家族带 `--metrics` 启动时，`GET /metrics` 是一份 Prometheus 文本；测速页开跑前探一次，
可读就每个场景**请求前后各抓一帧做差分**，只写进备注，**不覆盖** ①req# 控制台行 / ②响应 timings / ③客户端估算
的优先级。累计 counter 不是速率——`tokens_predicted_total / tokens_predicted_seconds_total` 与
`spec_decode_num_accepted_tokens_total / spec_decode_num_draft_tokens_total` 都必须差分。
备注里同时给引擎自报的 `predicted_tokens_seconds` / `prompt_tokens_seconds` 作对照。

- 不可读（没带 `--metrics`、引擎不提供、401）时：只在运行日志写一次原因与「把 --metrics 加进启动参数」的指引，
  场景备注不多一行——测速页只是运行中的旁页，**不改**用户的启动参数。
- `MetricsSchema` 增 `Prometheus`：`metrics格式` 显式写 `prometheus` 才让监控页按文本端点解析
  （只填瞬时速率与 KV 占用，其余项照旧「—」）；`auto` 对 llama_cpp 家族仍是 `none`（默认不开 `--metrics`，
  不假装有读数）。
- 验收口径：`/metrics` 关闭时零异常、①②③ 读数与改前逐位一致；差分值与 `/slots` / 引擎自报值同量级才算对上。

### 6.8 与上游 Basalt 社区口径的对照

上游把「标准测速」固定成一条命令：`basalt-bench --community`（preset `community-1`）。协议写死在工具里，
所以公开表里的每一行都可比：

| 项 | 上游 `basalt-bench --community` |
|---|---|
| 语料 | 固定 token id 文件 `data/bench/{conv,struct,prose}.ids`（已过聊天模板、thinking off），每人同一份 |
| 三族 | conv（1200 tok 解释题，采样 temp 0.6 + `--seed`）、struct（JSON 数组题，贪心）、prose（散文，采样） |
| 预填 | 两个固定深度：16K 与 64K，题面由 40k 字填充 + 4 个随机 id 打散提示缓存 |
| 冷热 | **每次测量一个新引擎进程**（三族与两个深度各起一次），每个数都是冷的 |
| 前置条件 | 专家必须全在 RAM（有任何专家读盘就拒绝出数），并记录硬件行（CPU/RAM 读速/每卡 PCIe 与 H2D） |
| 出数 | `decode_tps`（三族按 token 加权）、`decode_{conv,struct,prose}_tps`、`accept_*_pct`、`draft_len_*`、`prefill_16k_tps`、`prefill_64k_tps` |

**我们与它的关系（改前/改后）**：

| 维度 | 本启动器 | 与上游可比性 |
|---|---|---|
| 投机接受率 / 每窗口 token | 改前：只有 NInfer 的 `mtp accepted` 进 `投机接受` 列；Basalt 的 `acc=`/`dl=` 只喂监控页指标条 | 改后：Basalt/llama.cpp 的末行 `acc=..% dl=..` 也进 `接受 / dl` 列与 CSV 的「投机接受」列 —— 与 `accept_*_pct` / `draft_len_*` 同口径 |
| prefill | 阶梯行 pp≈16384 / pp≈65536 的 **prefill 中位**（值本来就有，但只能看选中详情） | 改后：结果表新增 `prefill` 列，这两行的值直接对应 `prefill_16k_tps` / `prefill_64k_tps` |
| 冷热 | 预热 1 轮丢弃 + 正式 3 轮取中位（**稳态**） | 不一致：上游是冷单次。稳态数字一般更高，不能直接与社区表并列 |
| 语料 | 数数字 / 随机四位数 / 散文 / 题集（自造 + 随机盐防缓存） | 不一致：题面不同，绝对值不可逐行比 |
| 采样 | 固定 `temperature=0`（复现） | 不一致：上游 conv/prose 是 temp 0.6 采样 |
| 硬件行 | 不采集 | 不一致：对比硬件请用监控页或上游 `basalt-bench --hardware` |

**要逐行对上社区表**，只能跑上游工具本身（它会拒绝我们的额外旗，行才可比）：
`basalt-bench --community --model <PACK> --submitter <名> --community-dir <目录>`，跑完在该目录
`runs/<模型>/<id>.json`。启动器不代跑它——它要 3 次冷启动（约 5 分钟起）且改不了引擎参数。

## 7. 排查清单

| 现象 | 查什么 |
|---|---|
| cache% / 投机接受 / 结束原因全是空 | 正则是否被 `^` 锚定了（必须不锚） |
| Basalt 行的「接受 / dl」是「-」 | 引擎末行是否带 `acc=`/`dl=`（0.7.x 的 `s1 done` 才有）；并发场景按设计不取 |
| decode 显示「-」 | 是否全部轮早停；看备注里的 finish 原因 |
| 数数字场景 output 只有几百 token | 续数指令是否带终点 |
| 第二轮 TTFT 塌到毫秒级 | 随机盐是否还在拼 |
| CSV 列错位 | 表头 28 列与写入 `string.Join` 的字段数是否一致 |
| 历史趋势跳过旧数据 | 正常：旧行没有完整运行指纹/来源，不与新配置混画 |
| Excel 占用 CSV 导致本轮没落盘 | 写盘失败会 250ms 重试一次；仍失败时本轮不标记已写，日志保留原因 |
| 换页测试恒为 0 个 SELECT | 题面是否真超过 KV 池；`ParseKvCapacity` 是否解析到池大小 |
| 长稳备注写「监控页未开，温/功耗未采」 | 正常：测速页不自己开 LHM；要看温度就同时切到监控页再跑 |
| 长稳没判掉速 | 看备注里的首窗/末窗与轮数；样本不足 30s 分窗时会退化成三段并注明 |
| 「对比上次」写没有上一次运行 | 同场景历史是否被裁剪（`historyRuns`）；旧 20 列行没有矩阵快照 |
| 题集场景一个都没出现 | 是否勾了「加挂 12 题小集」且档位不是快测；日志是否写「题集已勾选但未加载」 |
| 备注里没有「引擎侧 /metrics」 | 启动参数没带 `--metrics`，或引擎不提供该端点；日志里有写原因 |
| 「引擎侧 /metrics」差分与 req# 读数差很远 | 差分窗口含预热轮与排队时间；先对 `/slots` 的引擎计秒再下结论 |
| 外部题集没生效 | 看日志「题集：外部题集 …」的题数与「跳过 N 处（文件名:行号）」；全坏会回退内置 12 题 |
| 测速显示默认 KV 池 | Hub 会话摘要是否没解析到 capacity 行；不要把主窗 `LogBox` 当数据源 |
| `req#` 权威读数偶发退回响应 timings | 当前服务是否仍用同一 `RunId` 查询 Hub；是否出现 `watermark + 1 < FirstSeq` |

> AI生成
