# 计划：测速功能优化（BO-00..07）

> 读者：要扩展测速窗能力、排实施优先级的人。
> 覆盖源码：（无对应源码；方案文档）
> 校对：aa57046（撰写时 HEAD；实施后由实际代码 commit 复校 [`../modules/bench.md`](../modules/bench.md)）

## 0. 一句话

在现有三级基准骨架上补六类能力：统计口径（均值±标准差）、真实题集引擎、客户端 ITL/TPOT 指标、
引擎侧 `/metrics` 读数、长稳/热衰减场景、历史对比视图。现状与既有口径见 [`../modules/bench.md`](../modules/bench.md)，
本文只写增量与判据。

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
| 冷/热标记 | 无 | warm/cold 分列 | 首次加载污染趋势线 | P0 |
| 客户端指标 | TTFT/prefill/decode/逐段曲线 | ITL、TPOT、E2E、req/s | 缺 ITL 与 TPOT 分位 | P0 |
| UI 护栏 | 曲线每 50 token 采样 | Jan #6199 渲染限速教训 | ITL 聚合上 UI 前需节流 | P0 |
| 题集 | 3 种合成语料 | 真实分布题集 + 长上下文 | 无真实题集/多轮/中英/JSON/系统提示 | P1 |
| 引擎侧读数 | 控制台行 + timings | `/metrics`（默认关）+ `/slots` | 未读 Prometheus 计数器与投机四项 | P1 |
| 长稳/热节流 | 曲线能看出换页塌陷 | 5–10 分钟长稳 + 传感器对照 | 无长稳场景与联动提示 | P1 |
| 历史对比 | 趋势线（指纹隔离） | Msty 两行对比 + Differs | 无并排对比与设置差异高亮 | P1 |
| 并发 | L3 ×2/4/8 合计吞吐 | 吞吐 + 单流 TPOT 双曲线 | 缺单流延迟劣化读数 | P2 |
| 缓存专项 | 防盐 + 复用两针 | `--cache-reuse` + `/slots` 存取 | 只判两针，无定量收益 | P2 |
| 参数矩阵 | 无 | llama-bench 区间网格 | 无 ngl/threads/fa 扫描 | P2 |
| 导出 | CSV 20 列 | md/json 摘要 | 无 JSON/Markdown 导出 | P2 |

## 3. 方案（BO-00..07）

### BO-00 统计口径补齐（P0，小）

- 每场景聚合补 decode 均值与标准差（现有 N 轮数据即可算），结果表与 CSV 尾部加两列（20→22 列）。
- 新列**只加尾部**：`BenchHistoryStore.ReadTrend` 既有列号 0–19 不动；表头原位迁移沿用现有机制。
- 运行标记加冷/热列（引擎启动后首跑 = cold）。
- 验收：标准测跑完新列有值；旧趋势线不受影响；`dotnet build` 0 错误 0 警告。

### BO-01 客户端指标补齐（P0，小-中）

- `BenchmarkService` 收流时记录每个 delta 到达时刻（曲线采样已按 50 token，可复用时间基准），
  聚合 ITL p50/p95、TPOT、E2E，写入结果与 CSV 尾部列。
- 验收：同工况下客户端 decode 与引擎 timings 偏差 <5%；ITL 只聚合值上 UI。

### BO-02 题集引擎（P1，中-大）

- 内置题集 JSON 作嵌入资源；AppRoot 下 `bench-suite/*.jsonl` 存在时整体覆盖。
- `BenchCorpus` 增「题集」语料；三级基准按 bucket/tags 选题（题量与组合见 §4）。
- 数数字/随机四位数语料**保留**（投机解码专项），题集只是新增勾选项，不替换旧行为。
- 验收：同题集两次 warm 运行 DecodeMed 差 <3%；外部 jsonl 坏行跳过并报行号。

### BO-03 引擎侧 /metrics 读数（P1，中）

- llama_cpp 家族：`/metrics` 可达时读 `prompt_tokens_seconds`/`predicted_tokens_seconds`/`spec_decode_*`，
  作第④读数源（仅入备注或新列，**不覆盖**既有①②③优先级）。
- 不可达显示「—」；文档指引把 `--metrics` 加进引擎「默认参数」。测速是运行中旁窗，不改用户启动参数。
- 验收：llama_cpp 与 NInfer 各跑一次，读数来源如实标注；`/metrics` 关闭时零异常。

### BO-04 长稳/热衰减（P1，小-中）

- L3 可选「长稳」场景：持续生成 5–10 分钟，每 30s 窗口 tok/s 序列进曲线；结果备注引用监控窗温度/功耗。
- 验收：后段掉速可见；监控窗开着时备注有传感器读数，关闭时注明未采。

### BO-05 历史对比视图（P1，中）

- 历史表选两行并排对比；拆运行指纹成分（引擎/参数档/矩阵/读数来源）自动高亮差异（学 Msty Differs）。
- 验收：两行差异字段可见且判断正确。

### BO-06 并发单流延迟（P2，小）

- 并发场景每路另记单流 TTFT/TPOT；吞吐与单流延迟双曲线并排。
- 验收：×1 与 ×4 的 TPOT 差异可见。

### BO-07 参数矩阵与导出（P2，中）

- L3 可选矩阵：ngl/threads/fa 全排列，每组合一行结果（llama-bench 式）。
- 结果导出 JSON/Markdown 摘要。
- 验收：2×2 矩阵产出 4 行；导出文件可直接阅读。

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

### 4.2 三级题量配置

| 级别 | 题量 | 组合 | 预计耗时 |
|---|---|---|---|
| 快测 | 10 | 短×3、512×2、8K×2、长输出×2、JSON×1 | ≈40s |
| 标准测 | 24 | 六桶各 2、多轮×2、中英×2、代码×2、长输出×2、thinking×1、JSON×2、系统对照×2 | 2–3min |
| 全面测 | ≈70 | 六桶各 4、NIAH 扫描 9（8K/16K/32K × 3 深度）、8 轮对话×4、长输出 2048×4、thinking×4、JSON×4、系统对照×4 | 10min+ |

采样：固定 seed 顺序遍历；按桶分层抽样；重复预算优先给短题（方差最大）。

### 4.3 存储格式

内置题集随 exe；外部覆盖 `bench-suite/*.jsonl`（UTF-8 无 BOM，坏行跳过并报行号）。每行一条：

```json
{"id":"mid-001","bucket":"mid","tags":["zh_en","chat"],"system":null,
 "turns":[{"role":"user","content":"…"}],"max_output_tokens":256,"repeat":2,
 "filler":{"kind":"niah","target_tokens":32768}}
```

长 prompt 用 `filler` 引用内置 NIAH 合成器，不把 32K 文本写进 jsonl。

### 4.4 来源与许可

- 内置题：自拟中英混合题 + MT-Bench 风格改写（Apache-2.0 可参考）；lmsys/ShareGPT 仅参考长度分布，
  不整库分发（CC BY-NC）。
- 长上下文由程序合成（草堆+针），无版权问题。

## 5. 落地顺序

| 阶段 | 工作包 | 交付判据 |
|---|---|---|
| 1（P0） | BO-00 + BO-01 | 统计与客户端指标同一 commit，bench.md 同步复校 |
| 2 | BO-03 | /metrics 第④源，关闭时零异常 |
| 3 | BO-02 + BO-04 | 题集与长稳场景 |
| 4 | BO-05 + BO-06 + BO-07 | 对比、并发单流、矩阵与导出 |

每阶段：`dotnet build LlmLauncher.slnx` 0 错误 0 警告 + 功能验证 + 独立 commit；
config 新增键与 `docs/reference/config.md` §4 同 commit。

## 6. 风险与边界

- `/metrics` 默认关闭且仅 llama_cpp 家族有；不自动改用户启动参数，只读 + 文档指引。
- 题集不替换现有专项语料；三级勾选项默认值与旧行为一致，避免回归。
- CSV 加列只在尾部；任何插队必须同步 `ReadTrend` 列号（读侧只认位置）。
- ITL 只聚合后上 UI，不逐 token 刷新（Jan #6199）。
- 回归门：同一 warm 工况两次运行 decode 中位差 <3% 才可用于版本回归结论。

> AI生成