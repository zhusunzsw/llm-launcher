# 计划：测速功能优化（BO-00..07）

> 读者：要扩展测速窗能力、排实施优先级的人。
> 覆盖源码：（无对应源码；方案文档）
> 校对：aa57046（撰写时 HEAD；实施后由实际代码 commit 复校 [`../modules/bench.md`](../modules/bench.md)）
> 评审：2026-11-25 两线各 3 人（技术：架构/安全/现实校准；产品：需求/UX/实现成本）；修订并入 §3 各包与 §5/§6。

## 0. 一句话

在现有三级基准骨架上补六类能力：统计口径（均值±标准差）、真实题集引擎、客户端 ITL/TPOT 指标、
引擎侧 `/metrics` 读数、长稳/热衰减场景、历史对比。评审后 MVP 收缩为 `BO-00`（统计口径 + CSV 列清单
一次冻结）与 `BO-01`（客户端 ITL 分位）两包；其余按 §5 顺序放行，参数矩阵砍出本方案。现状与既有口径见
[`../modules/bench.md`](../modules/bench.md)，本文只写增量与判据。

## 1. 调研结论（2026-11-25）

三路并行调研：业界方法论、测速题集、同类工具；只保留对方案有直接依据的部分，来源随文内嵌。

### 1.1 口径与指标体系

- **llama-bench 是口径标杆**：`-p`（prefill）/`-n`（generate）/`-pg`（组合）三种测试；`-r` 默认 5 次给
  **均值±标准差**；默认自带预热（`--no-warmup` 可关）；`-d` 预填 KV 深度测长上下文；参数支持逗号列举与
  `first-last+step` 区间网格；导出 csv/json/md/sql。注意它**不含 tokenize 与 sampling 时间**，且只测单流。
  来源：<https://github.com/ggml-org/llama.cpp/blob/master/tools/llama-bench/README.md>
- **客户端可测**（OpenAI 兼容流式）：TTFT、ITL（相邻 chunk 间隔）、TPOT=(总时长−TTFT)/(N−1)、E2E、
  多请求聚合的 p50/p95、自建 N 路并发吞吐。所有数字须注明流式/非流式、是否含序列化开销。
- **仅引擎侧可测**：prefill/decode 内部速率、draft 接受率、slot/KV 状态、批处理占用、加载时长、热节流。
- **llama.cpp server 现成能力**（已核实官方 README）：`--metrics` 开 Prometheus `/metrics`（默认关），
  含 `prompt_tokens_seconds`、`predicted_tokens_seconds`、`n_tokens_max`、投机解码四项 `spec_decode_*`；
  `/slots` 逐槽速度；`--cache-reuse` 与 `/slots/{id}?action=save|restore` 可测 KV 复用收益。
  启动器自己拉起引擎，参数可控，接入成本低。
- **测量规程**：每点 ≥5 次（快测 ≥3）；报均值±标准差与 p50/p95；解码用 ≥256 token 长输出、prefill 用
  ≥512 token 提示压低计时噪声；一次只动一个变量；冷/热（加载后首跑 vs 稳定）分开标。

### 1.2 题集

- **lmsys-chat-1m**：100 万条真实对话、154 种语言；论文统计 prompt 均值 **69.5 token**、response 均值
  **214.5 token** —— 真实负载是「短 prompt 长尾」。许可 CC BY-NC 4.0（仅研究，不整库分发）。
  来源：<https://arxiv.org/abs/2309.11998>
- **MT-Bench**：80 题 × 2 轮、8 类各 10 题，随 FastChat（Apache-2.0）发布，适合作对话风格代表。
- **长上下文**：LongBench v1（21 任务含中文，MIT）、RULER（4K–128K 可参数化合成）、
  needle-in-a-haystack（草堆+针，按长度×深度扫描）、L-Eval（真实长文档）。
- **速度题集 ≠ 准确率评测**：lm-eval-harness/MMLU 固定 few-shot 判正确率，输出极短、耗时在判分，
  给不出吞吐结论；测速要可控、可复现的输入/输出长度，判分只需存在性检查。
- **题集维度**：短/中/长 prompt 桶、多轮对话（轮间 KV 复用）、中英混合（tokenizer 差异）、代码生成、
  长输出续写（decode 稳态）、thinking/CoT、结构化 JSON、系统提示词。输出长度必须显式约束。

### 1.3 同类工具

| 工具 | 值得借鉴 | 来源 |
|---|---|---|
| llama-bench | 均值±标准差、默认预热、参数矩阵、多格式导出 | 官方 README |
| Ollama bench | TTFT 与显存同框、`-prompt-tokens` 跨模型对齐 prompt 长度 | <https://github.com/ollama/ollama/tree/main/cmd/bench> |
| Msty Nexus | Quick/Cluster/Compare 三档；warmup 不计；并发 1–32；结果两两对比自动标设置差异；CSV | <https://docs.msty.ai/nexus/benchmarks> |
| KoboldCpp | `--benchmark results.csv` 一条命令追加 CSV，与启动配置绑定 | 官方 docs |
| Jan | 消息级 tok/s 持久化；**教训** issue #6199：UI 渲染只跟到 ~300 tok/s，测速读数不能被前端限速 | <https://github.com/janhq/jan/issues/6199> |
| Open WebUI / LiteLLM | OTel / Prometheus 外部观测，可复用做回归看板 | 官方 docs |

## 2. 差距分析

| 能力 | 现状（见 bench.md） | 业界参照 | 差距 | 优先级 |
|---|---|---|---|---|
| 统计口径 | 中位/最优/p95 | llama-bench 均值±标准差 | 无均值与标准差列，跨帖不可比 | P0 |
| 冷/热标记 | 无 | warm/cold 分列 | 首次加载污染趋势线 | P0（列 + 趋势过滤） |
| 客户端指标 | TTFT/prefill/decode/逐段曲线 | ITL、TPOT、E2E、req/s | 缺 ITL 与 TPOT 分位 | P0 |
| UI 护栏 | 曲线每 50 token 采样 | Jan #6199 渲染限速教训 | ITL 聚合上 UI 前需节流 | P0 |
| 题集 | 3 种合成语料 | 真实分布题集 + 长上下文 | 无真实题集/多轮/中英/JSON/系统提示 | P1（opt-in 先行） |
| 引擎侧读数 | 控制台行 + timings | `/metrics`（默认关）+ `/slots` | 未读 Prometheus 计数器与投机四项 | P2（第三批） |
| 长稳/热节流 | 曲线能看出换页塌陷 | 5–10 分钟长稳 + 传感器对照 | 无长稳场景与联动提示 | P1（opt-in） |
| 历史对比 | 趋势线（指纹隔离） | Msty 两行对比 + Differs | 无并排对比与设置差异高亮 | P1（最小版） |
| 并发 | L3 ×2/4/8 合计吞吐 | 吞吐 + 单流 TPOT 双曲线 | 缺单流延迟劣化读数 | P2（条件触发） |
| 缓存专项 | 防盐 + 复用两针 | `--cache-reuse` + `/slots` 存取 | 只判两针，无定量收益 | P2（缓办/并入题集） |
| 参数矩阵 | 无 | llama-bench 区间网格 | 无 ngl/threads/fa 扫描 | 砍（需 ADR） |
| 导出 | CSV 20 列 | md/json 摘要 | 无 JSON/Markdown 导出 | 降级（复制 Markdown 表） |

## 3. 方案（BO-00..07）

### BO-00 统计口径补齐（P0，小）

- 每场景聚合补 decode 均值与标准差（现有 N 轮即可算）；结果表与 CSV 尾部加列。**本批次一次冻结 CSV 列清单**，
  后续 BO 不再改表头：均值、标准差、冷/热、ITL p50、ITL p95、TPOT、E2E、矩阵快照（BO-05 用）。
  新列只加尾部，`BenchHistoryStore.ReadTrend` 既有列号 0–19 不动。
- 评审修订：
  - 表头迁移必须把现行 20 列表头加进 `EnsureHeader` 可迁移集合（原位升级），否则升级后首跑静默拒绝追加、
    趋势清空（`BenchHistoryStore.cs:32-35,59-63`）；`RunSelfTest` 硬编码 20 列断言同步（`:208,221-225`）。
  - 冷/热列**不进运行指纹**（运行时状态会让趋势碎片化）；`ReadTrend` 加过滤参数，趋势线默认排除 cold 行，
    表内保留标记。
  - 均值/标准差分母 = 跑满轮（fullRounds）；`rounds<2` 显「—」；偶轮中位取偏低一侧统一口径。
  - CSV 卫生：首字符 `= + - @` 加单引号前缀防 Excel 公式注入；写入前剔除 `\r\n`。
- 验收：预置 20 列旧文件 → 表头原位升级 + 追加成功 + 旧行不混入新趋势（进 `RunSelfTest`）；
  标准测新列非空率 100%；`dotnet build` 0 错误 0 警告。

### BO-01 客户端指标补齐（P0，小-中）

- 收流时按 delta 记录到达时刻，聚合 ITL p50/p95、TPOT=(TotalMs−TTFT)/(N−1)、E2E；与 BO-00 同一 commit
  （同一次 schema 冻结）。
- 口径：ITL 按 **chunk** 间隔计（一个 delta 可能含多 token、空 chunk 跳过），文档必须写明含序列化开销。
- 验收：本地回环、decode ≤150 tok/s 工况下，TPOT 推算 decode 与引擎 timings 偏差 <5%；超限工况如实标注、
  不判失败。UI 只上聚合后的 ITL 分位，主表列不动（防截断，`aux-forms.md:35`）。

### BO-02 题集引擎（P1，opt-in 先行；中-大）

- **02a**：内置题集 + 外部 `bench-suite/*.jsonl` 作 **opt-in 新语料**；不改三级默认矩阵与档位文案
  （否则场景名/指纹变化 → 旧趋势断档），场景名带 suite 标识。数数字/随机四位数语料**保留**。
- **02b**：默认题量待 02a 实测三档耗时后再评审，本批不先定；题集是「可选加挂」，不重定义 L1/L2/L3 语义。
- 指纹：`RunFingerprint` 加 `suite=id:内容短哈希`（同文件名改内容也不可比）。
- `BuildPrompt`/`Display` 为新语料加显式分支，禁止默认臂静默回退到自定义语料
  （`BenchmarkRunner.cs:367-373`、`CorpusGen.cs:52-58`）。
- 外部 jsonl 是信任边界：`target_tokens ≤131072`、`max_output_tokens ≤8192`、`turns ≤16`、`repeat ≤5`，
  文件大小/条数/坏行数上限；越界跳行并报行号。
- 防盐：题集每题首问拼盐，多轮会话仅首轮拼一次（轮间 KV 复用语义写明），不得每轮重盐。
- 题集行 decode：EOS 早停行显式标记并按 TPOT 口径聚合（跑满判据不适用）；<3% 门先采样校准（n≥3）再设。
- 验收：换题集内容指纹必变；坏行跳过报行号；旧三级行为逐位一致。

### BO-03 引擎侧 /metrics 读数（P2，第三批）

- 计数器**前后差分**：请求前/后各抓一次，按差分入列；禁止拿累计 counter 当速率。
  llama_cpp 家族读 `prompt_tokens_seconds`/`predicted_tokens_seconds`/`spec_decode_*`，
  作第④读数源（仅入备注或新列，**不覆盖**既有①②③优先级）。
- `MetricsSchema` 增 `Prometheus`，解析器独立于 Strata/Basalt 的 JSON 路径，按 schema 门控；
  自检 `llama=None` 断言同步（`EngineCapabilities.cs:9,145`）。
- 家族边界先定：无 `--metrics` 的引擎（如 NInfer）第④列显「—」，验收写明预期。
- 不可达/未开启给「把 --metrics 加进默认参数」指引，不留空格；测速是运行中旁窗，不改用户启动参数。
- 验收：差分值对拍 `/slots`；`/metrics` 关闭时零异常且①②③读数与改前逐位一致。

### BO-04 长稳/热衰减（P1，opt-in，第二批）

- 机制：固定题面循环短请求，每 30s 汇窗口；场景显式 `TimeoutSeconds = 时长 + 120`（默认 300s 必撞）。
- 数值判据：末窗/首窗 <0.9 判掉速并写备注；传感器经快照/事件引用监控窗，不直连其 ViewModel
  （LHM 进程级共享，AGENTS 坑 6）。不进默认三档；L3 时长预期 +5–10min 需在文案注明。
- 验收：长稳跑满无超时中断；掉速判定与备注值一致；监控关闭时注明未采。

### BO-05 历史对比（P1，最小版，第二批）

- 前置：矩阵快照列随 BO-00 一次加，逐字段 diff；异指纹显式「不可直接比」警告。
- 呈现：表下差异文本 / 两行并排最小版（学 Msty Differs）；不新建双趋势视图。
- 验收：差异字段来自矩阵快照列且逐项正确；异指纹时给警告而非静默并排。

### BO-06 并发单流延迟（P2，条件触发）

- 每路 TTFT/TPOT 保留（现被聚合丢弃），仅出数字、不上第二条曲线（UI 成本 > 已验证价值）。
- 触发条件：出现「把启动器当多客户端网关」的实际用法再回 P1。

### BO-07（砍 / 降级）

- **07b 参数矩阵砍**：ngl/threads/fa 是启动参数，换参 = 换 RunId = 旁窗失效，且撞「参数文件只读」契约；
  要做须先立 App 级编排器 ADR（重启 → 就绪探测 → 跑单组合），不在本方案范围。
- **07a 导出降级**：只留「复制当前结果为 Markdown 表」，不做 JSON/MD 文件导出（CSV 已是既有工作流）。

## 4. 题集设计

### 4.1 桶与标签

| bucket | 目标长度 | 主要测什么 |
|---|---|---|
| tiny | ≤64 tok | 首 token 延迟（TTFT） |
| short | ≤512 tok | 典型对话 prefill |
| mid | ≤2K tok | 中等 prefill |
| long | ≤8K tok | 长 prefill、KV 压力 |
| xlong | >8K tok | 超长 prefill、换页 |

标签：`multi_turn` / `zh_en` / `code` / `long_output` / `thinking` / `json` / `sysprompt`。

### 4.2 题量与耗时（评审修正）

题集是可选加挂，**不并入三档默认**；三档语义与 `aux-forms.md:58-61` 的文案承诺不变。

| 档位 | 题集 | 组合 | 参考耗时 |
|---|---|---|---|
| 小集（先行） | 12 题 | 短×3、≤512×3、2K×2、8K×2、长输出×1、JSON×1 | ≈3–4min（GPU，warm） |
| 全集（上限/自定义） | 53 题 | 六桶各 4 = 24、NIAH 扫描 9（8K/16K/32K × 3 深度）、8 轮对话×4、长输出 2048×4、thinking×4、JSON×4、系统对照×4 | ≈14–25min（GPU）；CPU 引擎 ×5–10 |

- 算术修正：标准测组合合计 **25** 题（原写 24）；全面测组合合计 **53** 题（原写 ≈70，70 只作自定义上限）。
- 每题轮数：默认单遍（`rounds=1`），套题前整体预热一次；重复由题面 `repeat` 控制，**不**每题走
  「预热 + N 轮」管线（否则耗时 ×(N+1)，这是原方案最大的未定义点）。
- 耗时给公式与参考机数字（prefill 715.8 / decode 101.5 tok/s，`bench.md:124-125`）；不写死固定秒数，
  避免与实测矛盾；档位文案保持原区间写法。

采样：固定 seed 顺序遍历；按桶分层抽样；重复预算优先给短题（方差最大）。

### 4.3 存储格式

内置题集随 exe；外部覆盖 `bench-suite/*.jsonl`（UTF-8 无 BOM，坏行跳过并报行号）。每行一条：

```json
{"id":"mid-001","bucket":"mid","tags":["zh_en","chat"],"system":null,
 "turns":[{"role":"user","content":"…"}],"max_output_tokens":256,"repeat":2,
 "filler":{"kind":"niah","target_tokens":32768}}
```

长 prompt 用 `filler` 引用内置 NIAH 合成器，不把 32K 文本写进 jsonl。

字段数值上限与坏行策略见 §3 BO-02（外部 jsonl 是信任边界）。

### 4.4 来源与许可

- 内置题：自拟中英混合题 + MT-Bench 风格改写（Apache-2.0 可参考）；lmsys/ShareGPT 仅参考长度分布，
  不整库分发（CC BY-NC）。
- 长上下文由程序合成（草堆+针），无版权问题。

## 5. 落地顺序

| 阶段 | 工作包 | 交付判据 |
|---|---|---|
| 0（先于一切） | 证据与校准 | 本机 `bench-history.csv` 三档占比/取消率统计（n=1）；<3% 回归门：同机型 5 组 warm 基线 |
| 1（MVP） | BO-00 + BO-01 | 已实施（2026-11-25）：CSV 列清单一次冻结（+8 列）；表头 20 列迁移修复；自检更新；公式注入防护 |
| 2 | BO-05 最小版 + BO-04 opt-in | 已实施（2026-11-25）：矩阵快照逐项 diff + 异指纹「不可直接比」；长稳场景超时=时长+120s，掉速按首/末 30s 窗判并写备注 |
| 3 | BO-02a 小集 → 实测三档耗时 → 02b 评审 | 02a 已实施（2026-11-25）：内置 12 题 + 外部 `bench-suite/*.jsonl` 覆盖，opt-in 加挂、单遍 + 整体预热，指纹含 `suite=id:内容短哈希`；02b 待实测三档耗时后评审 |
| 4 | BO-03 /metrics | 已实施（2026-11-25）：前后差分进备注（不覆盖①②③）、不可读只记指引、`MetricsSchema` 增 `Prometheus` 显式 opt-in；差分值对拍 `/slots` |
| 缓/砍 | BO-06 条件触发；BO-07b 砍（需 ADR）；07a 降级复制 | — |

每阶段：`dotnet build LlmLauncher.slnx` 0 错误 0 警告 + 功能验证 + 独立 commit；
config 新增键与 `docs/reference/config.md` §4 同 commit。

## 6. 风险与边界

- **表头迁移断链（阻断）**：改 `HistoryHeader` 必须同时把现行 20 列表头加进 `EnsureHeader` 迁移集合，
  并更新 `RunSelfTest` 断言；否则升级后首跑静默不落盘（`BenchHistoryStore.cs:32-35,59-63`）。
- **冷/热不进指纹**：由 `ReadTrend` 过滤参数隔离，否则指纹分裂、趋势碎片化。
- **CSV 注入**：备注/场景名可能带引擎错误体；`= + - @` 首字符加单引号、剔除换行（`BenchHistoryStore.cs:98`）。
- **长稳必撞超时**：默认 300s，长稳场景显式抬到时长 + 120s。
- **BO-07b 契约冲突**：启动参数矩阵与「测速窗单 RunId 快照」互斥，砍出本方案，需 ADR 才能重启。
- **题集信任边界**：外部 jsonl 有数值/长度/条数上限，越界跳行；内置题集随 exe。
- **/metrics 边界**：仅 llama_cpp 家族、默认关闭、只读不改启动参数；计数器必须差分。
- **ITL 口径**：按 chunk 计、含序列化开销；<5% 判据只在回环低速工况成立。
- **三档文案**：题集 opt-in，不改 `aux-forms.md:58-61` 的档位承诺；改档位含义须同 commit 改文案。
- **既有问题（非本方案引入，另立）**：api-key 明文进日志窗与剪贴板
  （`LauncherService.cs:145`、`MainViewModel.cs:1092,1376`），需掩码修复。
- 回归门：同一 warm 工况两次运行 decode 中位差 <3% 才可用于版本回归结论（先校准后设门）。

## 7. 评审记录（2026-11-25）

- 技术线（架构/安全/现实校准）与产品线（需求/UX/实现成本）各 3 人，结论已并入 §3 各包与 §5/§6。
- 一致性结论：MVP = BO-00 + BO-01 同一 commit；BO-05 最小版须排在 BO-00 后；题集降为 opt-in 小集、
  不重定义三档；参数矩阵砍、导出降级为复制 Markdown。
- 分歧与裁决：冷/热列「进指纹」（现实校准）vs「不进指纹、读侧过滤」（安全/架构）→ 取后者；
  题集是否并入三档——产品线三方均反对，取「可选加挂」。
- 待拍板（不阻塞本方案）：题集默认题量（需 02a 实测）、长稳是否进 L3 文案、/metrics 用户开启率无数据。

> AI生成