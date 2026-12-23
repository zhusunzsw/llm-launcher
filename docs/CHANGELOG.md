# CHANGELOG — 变更流水账（按日期倒序累积）

> 读者：要追溯「某个行为为什么是现在这样」的人。
> 覆盖源码：（无对应源码；历史记录，逐条记录当时的状态）
> 校对：随 docs/README.md 一同更新。
> 本文是**历史记录**，描述的是当时的状态，不代表当前实现。当前事实见 [`AGENTS.md`](../AGENTS.md)，各主题的现行规则见 `docs/` 下对应文件。
> 本文件只增不改：新改动**追加**到顶部，不回改旧条目。

---

## 2026-12-23 — Swift 参数档分为「并发」与「单slot」两套

- 来源：用户要求为 Swift-Qwen4-35B-A3B-NVFP4 做两套参数（并发 / 单 slot）。
- 默认档 `C:\Local_Llm\models\basalt\Swift-Qwen4-35B-A3B-NVFP4.txt` 保持不动（72 token，4 并发）；新增两份具名档，启动器参数档下拉可见「默认 / 单slot / 并发」：
  - `Swift-Qwen4-35B-A3B-NVFP4.并发.txt`：活动参数与默认档逐项一致（4 并发 × 524288、`--spec 8`、`--kv-resident 32768` + RAM 调优）。
  - `Swift-Qwen4-35B-A3B-NVFP4.单slot.txt`：仅两处差异 —— `--max-running 1`、`--spec 32`（Basalt 0.11.0 changelog：Qwen4-35B-A3B 单卡单 slot 可用宽 verify 窗口，5090/NVFP4/int8 KV 结构化输出 1456 → 2336 tok/s）。
- 依据 `--gpu-plan`（5060 Ti 16GB，524288 int8）：单 slot 保留 `--kv-resident 32768` 时专家缓存 5935/10240 slots、pinned RAM 约 6.33 GiB；不流式仅 3194 slots，故两档都保留 KV streaming。0.11.0 的 `--kv-disk` 还需「单活跃会话 + 关闭会话换出」，与本机 RAM 充裕的现状不符，两档均未启用，仅在文件头注明。
- 验证：真实 `ParamService`/`ParamSelectionReader` 扫描出 2 个具名档，三档分别读出 72 token 且目标值全部匹配，唯一诊断仍是既有 cvec 路径提示；未启动或停止模型。

---
## 2026-12-23 — Basalt 升级 0.11.0（配置与参数档同步，Swift RAM 调参保持）

- 来源：用户下载 `C:\Local_Llm\engines\basalt-v0.11.0-windows-x64`，要求更新引擎、配置和启动参数，并复核刚调的 Swift 参数是否需要优化。
- 引擎：`basalt.exe --version` → `v0.11.0`。发行包仍不带 `.venv` / `run-basalt.bat` / FFmpeg 运行库：在 0.11.0 目录执行 `uv sync --locked --python 3.14`（`pyproject.toml` 要求 `>=3.12,<3.15`）生成 `.venv`；补回 `run-basalt.bat`；从 `C:\ffmpeg\bin` 拷入 7 个 FFmpeg DLL 到 `bin\`。`basalt.exe doctor --json` 全项 `ok: true`（驱动 621.47/CUDA 13.5、RTX 5060 Ti sm_120、cuBLAS 13.8.0、FFmpeg 9、Python 3.14.7 与 uv.lock 一致）。
- 0.9.0 → 0.11.0 关键变化（读 `docs/changelog/0.10.0.md`、`0.11.0.md` 与两版 `--help` 差分）：**未删除任何旗或配置键**；新增 `--kv-disk DIR`（Qwen4/Flash-Next 流式 int8 K/V 落盘，但要求 `--kv int8` + 正 `--kv-resident` + **单活跃会话**，与 Swift 档 `--max-running 4` 不兼容）、`--conversation-cache-park-mode auto|stream|image`、`--conversation-cache-page-lock on|off`（默认 on）、`--vision-cache-mib MIB`（默认 1024）、`--listen-fd FD`、`--diag-tensor-link host|p2p`；`--prompt-cache-every` 默认改为 0（关）；网页控制台可改配置，故 `--api-key` 必须保留。Qwen4 单卡单 slot 可用 `--spec 32`，与 4 并发无关。
- 配置：`config.json`、`config.json.example` 的 `basalt-main` 改为 `显示名` Basalt v0.11.0、`引擎版本` 0.11.0、`exe路径` 指向 0.11.0 的 `run-basalt.bat`；`docs/reference/config.md` 引擎表与 `AGENTS.md` 版本指针同步；模板注释记录 0.11.0 的新旗与 `--api-key` 必要性。默认参数保持原 30 token 最小集。
- 模型启动参数：5 份 `.txt` 全部活动旗在 0.11.0 帮助中存在，无需改值 —— **上一轮 Swift 的 RAM 调参（`--kv-resident 32768`、`--checkpoint-pool-mib 8192`、`--prompt-cache 12`、`--conversation-cache-mib 12288`、`--conversation-cache-slots 8`、`--conversation-cache-prefault-mib 2048`、`--conversation-cache-eviction value`、`--ram-reserve-mib 4096`，及 `--kv int8` / `--max-running 4` / `--max-context 524288` / 闲置时间默认）全部保留**。0.11.0 新增的 `--kv-disk` 因限单活跃会话而不加；`--conversation-cache-page-lock` 与 `--vision-cache-mib` 已是所需默认值。仅更新文件头注释版本口径，并在 Swift 档注明 `--kv-disk` 不适用的原因。
- 验证（未通过启动器启停真实模型）：
  - 0.11.0 `run-basalt.bat --mock-engine --host 127.0.0.1 --port 8099` 独立起停成功，`/v1/models` 返回 `basalt`，日志格式与 basalt 日志族一致；仅结束该 mock 进程树，8099 已释放。
  - 真实 `LlmLauncher.Core` 校验：`basalt-main` 解析为 Basalt v0.11.0 / `0.11.0` / `basalt-v0.11.0-windows-x64\run-basalt.bat`；3 个 `.basalt` 模型全部绑定同名参数档（Qwen4 默认 66 token + 2 档、Swift 72 token、Orion 42 token），Swift 参数与改动前逐项一致；唯一诊断仍是既有 cvec 路径提示。
  - 构建：`dotnet build LlmLauncher.slnx --artifacts-path .temp\artifacts-20261223` 0 错误 0 警告，`LlmLauncher.dll --selftest` 全绿。

---
## 2026-12-23 — Swift 参数档进一步利用空闲 RAM

- 来源：用户确认「闲置时间不改、kv 仍为 int8，其余可改」，在上一轮 `--kv-resident 65536` 基础上继续优化 4 并发 × 524288 的稳定性。
- `C:\Local_Llm\models\basalt\Swift-Qwen4-35B-A3B-NVFP4.txt` 改动：
  - `--kv-resident 65536 → 32768`：整段 K/V 仍在 pinned RAM（~24.2 GiB 与 N 无关），缩小 VRAM 常驻窗口把更多显存归还专家缓存。
  - `--checkpoint-pool-mib 4096 → 8192`、`--prompt-cache 6 → 12`：扩大 4 路共享的 page-locked checkpoint 池。
  - 新增 `--conversation-cache-mib 12288`、`--conversation-cache-slots 8`、`--conversation-cache-prefault-mib 2048`、`--conversation-cache-eviction value`：以 page-locked RAM 留住闲置会话、按性价比淘汰（预准备缓冲与 cache 预算共享）。
  - 新增 `--ram-reserve-mib 4096` 给系统留余量；`--conversation-idle-seconds` 保持默认、--kv 保持 int8。
- 预期 pinned RAM 合计约 69 GiB（总 95 GiB / 可用 81 GiB）。静态校验：真实 `ParamService` 读出 72 token，全部活动旗在 0.9.0 帮助中存在，唯一诊断仍为既有 cvec 路径提示；未启动或停止模型，由用户自行验证。

---
## 2026-12-23 — Swift 参数档启用 KV streaming

- 来源：用户 4 并发下频繁报错；实测 `max_context=524288`、`batch_slots=4`、`elastic_kv_ceiling=855040`、`kv_cache_used_tokens_peak=667646`、单会话 `cache_n=294559`、会话换出 12.9 GiB、专家缓存由 5905 slots 降至 4143。
- 依赖物理 RAM 充裕（95 GiB 总 / 81 GiB 可用），在 `C:\Local_Llm\models\basalt\Swift-Qwen4-35B-A3B-NVFP4.txt` 增加 `--kv-resident 65536`（每 slot 前 65536 cell 留 VRAM，其余 KV 放 pinned RAM，省出显存归还专家缓存；Qwen4/Flash-Next 的 int8 支持共享 batch window，输出 bitwise 相同）。其余 4 份参数档、config.json 与引擎目录未改。
- 未执行启动或测速，由用户自行验证；代价是长上下文 decode 经 PCIe 读流出的 KV，文档实测 128K/500K 下比全驻显存慢 7~9%。

---

## 2026-12-19 — Basalt 升级 0.9.0（配置与参数档同步）

- 来源：用户下载 `C:\Local_Llm\engines\basalt-v0.9.0-windows-x64`，要求更新引擎、配置与模型启动参数（不主动启停当前模型）。
- 引擎：`bin\basalt.exe --version` → `v0.9.0`。发行包仍不带 `.venv` / `run-basalt.bat` / FFmpeg 运行库：在 0.9.0 目录执行 `uv sync --locked --python 3.14` 生成 `.venv`（CPython 3.14.7，10 个包与 `uv.lock` 一致）；补回与旧版相同的 `run-basalt.bat`；从 `C:\ffmpeg\bin` 拷入 FFmpeg 共享 DLL 到 `bin\`（与 0.7.3 目录同源，供视频输入使用）。`basalt.exe doctor --json` 全项 `ok: true`（驱动 621.47/CUDA 13.5、RTX 5060 Ti sm_120、cuBLAS 13.8.0、Python 环境）。
- 0.7.3 → 0.9.0 关键变化（读 `docs/changelog/0.8.0.md`、`0.9.0.md` 与两版 `--help` 差分）：0.8.0 移除 `--kv q4_0`（Qwen4/Flash-Next）、`--kv-pool off`/`--no-kv-pool`、`--pool-affinity pcores`；`--kv-pool` 改为 KV 下限语义（默认 `on` 按会话伸缩）；0.9.0 新增 `--drafter dmtp` 且 Qwen4 包有 `dmtp` 段时默认用它，启动行 `spec=` 改印 `verify-window=`，`basalt-probe` 已移除；0.9.0 另增 `--conversation-idle-seconds`、`--pool-spread`、`--no-prompt-split`、`--draft-vocab`（Qwen4）等。引擎旗差分**未删除**现有参数档用到的任何旗。
- 配置：`config.json` 与模板 `config.json.example` 的 `basalt-main` 改为 `显示名` Basalt v0.9.0、`引擎版本` 0.9.0、`exe路径` 指向 0.9.0 的 `run-basalt.bat`；`docs/reference/config.md` 引擎表与 `AGENTS.md` 版本指针同步；模板注释记录 0.9.0 的 doctor、`--kv-pool`/`q4_0`/`dmtp` 变化。默认参数保持原值（全部仍是 0.9.0 有效旗；无同名 `.txt` 时才兜底）。
- 模型启动参数：5 份 `.txt` 活动参数逐项核对 0.9.0 帮助，**无需改值**（没有用到被删旗；Qwen4/Swift 的 `--drafter mtp`/`dflash2` 是显式固定档位，不受 0.9.0 默认 `dmtp` 影响；`--kv int8`、`--kv fp16`、`--max-context 524288/262144`、`--resident-experts`、`--adapt-*`、`--ple-io ram`、`--control-vector-*`、`--cvec-mode`、采样项均有效）。仅更新文件头注释到 Basalt 0.9.0 口径（Qwen4 三档、Swift、Orion 共 5 份）。
- 验证（未通过启动器启停真实模型）：
  - 0.9.0 `run-basalt.bat --mock-engine --host 127.0.0.1 --port 8099` 独立起停成功：`/health` 返回 `loaded:true`，`/v1/models` 返回 200；仅结束该 mock 进程树，8099 已关闭。
  - 真实 `LlmLauncher.Core` 扫描与 `ParamSelectionReader` 校验：`basalt-main` 解析为 `Basalt v0.9.0` / 版本 `0.9.0` / `basalt-v0.9.0-windows-x64\run-basalt.bat`；3 个 `.basalt` 模型全部绑定同名参数档，Qwen4 默认档 67 token（另含 DFlash·结构化、MTP·写作两档各 67 token）、Swift 69 token、Orion 43 token；计划参数与 `.txt` 逐项一致，全部活动旗均能在 0.9.0 `--help`/`serve --help` 找到。
  - 说明：Qwen4/Swift 的 `--control-vector-scaled ...gguf:1.0` 会触发启动器原有的「路径无法解析（保持原样）」参数提示，本次未改该既有行为，值原样传给引擎。
  - 构建：`scripts\verify.ps1` 的默认输出路径被正在运行的 `LlmLauncher.exe`（PID 16356）锁定，未停它；改用 `dotnet build LlmLauncher.slnx --artifacts-path .temp\artifacts-20261219` 得 **0 错误 0 警告**，并用该产物跑 `LlmLauncher.dll --selftest` 全绿。
---

## 2026-12-16 — 明确 IR-10 完成状态

- 核对 `9fa8d8b` 与当前源码：Core `LogFeed`、`ParamSelectionReader` 已承担票面指定的两处抽取，且各自接入 `--selftest`；实现目标完成。
- 冻结票的「MainViewModel 少于 1500 行」与「其余保持原位」互相冲突，行数门槛不作为未完成项；不再为凑行数搬动其余职责。
- 当前记录中没有 IR-10 提交后的日志 UI 五项手工验收结果；清空、等级过滤、跳错、导出和新行自动滚动继续按 [`plan/manual-check.md`](plan/manual-check.md) 第 5 项在交付前实测，不宣称本轮已通过。

---

## 2026-12-16 — 校正文档边界与历史页防漂标记

- 明确测速入口、OpenAI 兼容请求和独立 Prometheus 探测的边界；同步修正模型扫描对参数档的描述与 metrics 默认映射说明。
- 更新文档防漂检查，只核对声明现行源码覆盖的页面；将已冻结的架构重构方案与 12 月 14 日源码复核快照标记为无现行源码覆盖。

---

## 2026-12-15 — 补齐监控文档与校对基线

- 监控模块、主窗和附属界面统一记录隐藏视图行为；采样节奏与能耗计量以 `docs/modules/monitor.md` 为单一来源。
- 完成覆盖本次监控关闭改动的现行文档源码复核，校对基线更新至 `a8ebc01`；12 月 14 日实现复核报告保留原始快照。

---

## 2026-12-15 — 监控隐藏态计量与异步关闭

- 会话运行但监控页与独立壳都不可见时，保留能耗积分，不再每秒刷新瓦片与请求表；重开视图时显示累计值，GPU 功耗仍优先使用传感器并回退引擎读数。
- `SystemSampler` 与 `MonitorViewModel` 改为异步关闭；采样线程退出并关闭 LHM 后才释放等待句柄，主 VM 在退出预算内最多等待 3 秒。
- `scripts/verify.ps1`：solution 构建 0 错误 / 0 警告，自检全绿；新增自检覆盖隐藏态功耗回退、空样本时间戳与积分值。未运行真实模型或硬件 UIA 长跑。
- 现行采样与关闭契约同步到 `docs/modules/monitor.md`、`docs/ui/aux-forms.md` 和 `docs/plan/monitor-optimization.md`。

---

## 2026-12-15 — 修正文档索引状态

- `docs/README.md` 将 AV-10 与测速/监控并入主窗方案更新为已完成，与迁移验收表及 EM-01..05 实施记录一致。

---

## 2026-12-15 — 常用组合与客户端连接

- 实现提交：`1d09db9`（常用组合）、`ff66473`（客户端连接与手动生成自检）；现行功能文档按 `ff66473` 源码复校。
- 常用组合（`1d09db9`）：准备页可固定当前「引擎 + 模型 + 参数档」并填写名称/用途备注，可切回、编辑或取消固定；持久化到共享界面状态，独立于最近 5 组。失效条目保留并说明原因，具名档缺失时不冒用默认档，运行中禁用配置切回。
- 客户端连接：运行页新增默认收起的「连接到客户端」，提供 Base URL、服务实际模型 ID、鉴权状态及复制入口；默认隐藏密钥，只有明确「复制密钥」动作获取原文，调用示例使用环境变量占位。刷新只读取模型列表，手动「验证生成」再发送固定短提示和最多 8 token 的流式请求。
- 自检：分别保留模型列表可读、收到首字、正常结束的证据；无模型 ID、空回复、异常/截断 SSE、HTTP 拒绝、超时和取消不报生成成功。请求与异步复制按会话/操作身份隔离，停止服务或换会话后旧回调不能覆盖新卡片。模块详细契约见 `docs/modules/client-connection.md`。
- 验证：`scripts/verify.ps1` 门禁通过，solution 构建为 **0 错误 / 0 警告**，全部内置自检通过；新增验证使用本机环回服务捕获实际模型 ID、鉴权及最小生成请求，并验证持久化/精确选择和取消、流结束、读取上限等边界；没有恢复 `Tests/` 工程。
- 验证边界：本轮因 UI 应用访问受限，未完成新增常用组合、连接卡及相关主链路的运行时 UI 验收；待执行路径列在 `docs/plan/manual-check.md` 第 21、22 项。未实跑真实推理引擎或模型，未将环回自检记为真实推理、GPU/传感器或完整托盘验收通过。

---

## 2026-12-15 — 实现复核缺陷修复与验收

- 来源：按 `docs/plan/review-2026-12-14-implementation.md` 的验收条件，协同修复四项已确认缺陷及一项清理建议；原复核快照保持冻结。
- 题集（`7d0f900`）：每个题集场景发送自己的题面；回环 HTTP 自检捕获两道不同题目的实际请求，同时确认其他语料保持原有内容。
- 历史（`c7e8a30`）：结果集合由 runner 持有，在收尾单独写入 CSV，完成事件发生在写入后；停止命令只取消请求。补齐普通场景、并发最后一轮、长稳部分完成和先失败后取消的边界，完整完成的场景恰好写一次，未完成场景不写入历史。
- 参数（`b8d00db`）：选择读取层保留同次读取的诊断，准备页以「参数警告」显示；切换回正常档或空选择时清除旧诊断。内置自检覆盖参数文件不存在、独占锁导致读取失败并回退默认、无法解析的路径在启动计划中保持原样。现行约定见 `docs/reference/params.md` 和 `docs/ui/main-form.md`。
- 监控（`4f1b298`、`463fca1`）：上下文数值、说明与比例统一从一帧结果生成；缺上限时保留 KV token 读数，有完整读数时显示已用/上限，无读数时显示破折号。六组格式化自检直接检查最终显示文本与比例，不启动硬件采样。
- 清理（`70b2cee`）：删除 Palette 中无人使用的 23 个颜色字段及其 using，保留 Arc 语义 token 注册。
- 自动验证：最终源码运行 `scripts/verify.ps1`，solution 构建为 **0 错误 / 0 警告**，包括新增请求正文、历史取消边界、参数诊断与监控格式化的全部内置自检通过；没有恢复 `Tests/` 工程。受影响现行文档以 `70b2cee` 复校，修正主窗文档的旧 LogFeed 路径引用。
- 界面验证：在独立 AppRoot 副本中通过 UIA 读取控件真实文本，确认引擎按格式过滤模型、参数档切换、无效路径警告出现及回切默认档后清除，并完成隔离替身进程的启动/停止；界面显示运行中与用户请求停止后的已停止状态。真实配置与模型参数文件未改。
- 验证边界：未运行真实推理模型，未验收 GPU/传感器、完整托盘交互或真实引擎输出。锁定参数文件的回退由内置自检确认，没有把它记为界面实测通过。采样新鲜度与能耗、退出日志尾部、启动确认重入及文件选择器异常仍是原快照中的待验证风险，本轮没有将其写成已复现故障。

---

## 2026-12-14 — 全项目实现复核快照

- 来源：用户要求将已完成的全项目实现复核结果整理成文档，供后续 AI 接手。
- 文档：新增 `docs/plan/review-2026-12-14-implementation.md`，以 `b4f1047` 为源码基线；从 `AGENTS.md` 与 `docs/README.md` 增加入口链接。
- 结论：记录 4 项源码确认缺陷（题集提示正文未进入请求、参数读取诊断被丢弃、测速停止时历史可能漏写、KV 上下文回退被覆盖）、1 项低优先级冗余清理，以及硬件采样陈旧值和退出日志尾部的待验证风险。
- 验证边界：本次整理后运行 `scripts/verify.ps1`，构建为 0 错误 / 0 警告且内置自检通过；没有运行真实引擎、GPU/传感器或完整 UI 交互。独立文档验收为 PASS，DOUBTS 为 None；源码基线工作区干净。
- 提交：本条记录源码评审基线与文档内容；文档改动按仓库规则作为独立提交。

---

## 2026-12-11 — Basalt 升级 0.7.3，引擎接入配置

- 来源：用户下载并放好 0.7.3（`C:\Local_Llm\engines\basalt-v0.7.3-windows-x64`），要求「先更新配置文件，将引擎接入，不要停现有的引擎」。
- 引擎：`bin\basalt.exe --version` → `v0.7.3`。发行包与之前一样**不带** `.venv` / `run-basalt.bat` / `control-vectors`，三者从 0.7.2 拷入；拷入后又把 `.venv\pyvenv.cfg` 的 `command` 行从 `basalt-v0.5.7-windows-x64` 改成 0.7.3（venv 本身可移动，只是这行元信息过期）。`requirements.txt` 与 0.7.2 逐行相同，依赖无需重装（`.venv\Scripts\python.exe` 导入 numpy/jinja2/regex/pyyaml/tqdm/PIL/pypdf/psutil 全部通过）。
- 旗：对 `serve --help` 做集合差分，0.7.3 **只多** `--health-loading {200,503}` 与 `--thinking-temperature N`，**没有删除或改名任何旗**，所以现有参数档不用动。
- 配置：`config.json` 与模板 `config.json.example` 的 `basalt-main` 三项跟进 —— `显示名` Basalt v0.7.3、`引擎版本` 0.7.3、`exe路径` 指向 0.7.3 的 `run-basalt.bat`。**默认参数与参数档一字未改**（0.7.3 没删旗，无需调整）。模板注释补一句「0.7.3 新增两旗，未删改旧旗」。
- 不停现有引擎：0.7.2 进程（pid 13108/18656，占 8092）原样留着，只改配置；**当前在跑的会话仍是 0.7.2，下次启动才走 0.7.3**。0.7.2 目录暂不删（回滚 = 把 `exe路径` 指回去，或等新引擎跑通后再清）。
- 验证（未动在跑的服务）：
  - 0.7.3 以 `serve --mock-engine --port 8099` 独立起停成功，`GET /v1/models` 返回 200，日志三家（legend / ready / weights）格式与 basalt 日志族一致。
  - `--dry-run` 三条 .basalt 模型全部拼出 `binary = basalt-v0.7.3-windows-x64\run-basalt.bat`、`workingDirectory = 同名目录`，参数与各自 `.txt` 逐项对得上（Qwen4 67 token / Gemma 37 token）。
- 顺带发现（未处理，等用户定）：磁盘上多了一个 `Qwen4-35B-A3B-Unbound-v1.2-GPTQ-NVFP4-MXFP8L4-DFlash2-v072.basalt`（35.9 GB，今日 10:06 落地），**没有同名 `.txt`**，dry-run 里 `tier=引擎默认`、`paramSource=""`，会落到 30 token 最小集（无 drafter、无采样、无控制向量）。

## 2026-12-12 — Swift-Qwen4-35B-A3B（NVFP4）参数档：DFlash 2 + 控制向量 + 并发 1

- 来源：用户下载 `ukisai/Swift-Qwen4-35B-A3B-Basalt` 的 NVFP4 包（`Swift-Qwen4-35B-A3B-NVFP4.basalt`，34,384,266,875 B），要求「配好参数、控制向量也要加上、使用 dflash2」。
- 包取证（读 `meta`／section 表，不靠文件名）：20 段，含 `mtp/dense`+`mtp/experts`+`mtp/draft_vocab`（q2_0、draft_vocab=true）**与** `dflash2`（5 层、block 8、target_layers 19/23/27/31/35、window 2048、rope_theta 1e7、rank 256、top_k 16）；`hc_fp8`/`dense_i8`/`head_i8`/`vision` 齐全。**包内没有 control-vector 段** —— 向量是外部文件，与 pack 解耦。
- 新建参数档 `C:\Local_Llm\models\basalt\Swift-Qwen4-35B-A3B-NVFP4.txt`（默认档）。取值依据：
  1. **drafter 按用户要求用 DFlash 2**：`--drafter dflash2 --spec 8`（`--spec 8` 沿用本机此前的 5→8 +19%、8→10 无增益结论）。
  2. **采样照卡面 Serving 口径**：`temperature 1.0 / top_p 0.95 / top_k 20 / min_p 0.0 / presence 0 / repetition 1.0`，并加 `--reasoning-effort xhigh`（卡面复现评测用的就是 xhigh；要短思考改 high/low/off 一行）。
  3. **控制向量用本机一直在用的 Cudecnik refusal-projection**：解析 GGUF 头部实证 `controlvector.layer_count=18`、张量为 `direction.12`…`direction.29`，故 `--control-vector-layer-range 12 29`、`--cvec-mode project`、`:1.0`。另一份 `qwen4-35b-cvec.gguf`（26 张量、`direction.8..33`、`layer_count` 声明 40、hint `qwen4exp`）未用 —— 选已知能在这张卡这套引擎上跑通的那份。
  4. **其余与 Qwen4-35B-A3B-NVFP4.DFlash·结构化.txt 同源**（同架构同引擎同卡）：`--kv int8`、`--max-context 524288`、`--prefill auto --prefill-cpu-share 0.6 --short-read 64`、`--resident-experts --adapt-*`、显存/RAM 预留与缓存池、`--max-running 1`。
- 验证（本机 0.7.3 实跑，跑完即停，8092 回到空闲）：
  - 启动横幅逐旗确认：`drafter=dflash2`、`control-vector-scaled=…qwen4-refusal-projection.gguf:1.0`、`control-vector-layer-range=12,29`、`cvec-mode=project`、`max-running=1`、`spec=8`；`/metrics` 回报 `cvec: project:12-29`。
  - `loaded 30.3GiB 15.2s cuda0=11.9GiB ram=7.7GiB n-gram table=10.7GiB`；`kv 0.1/6.0GiB cuda0 elastic slots=1 ceiling=524288`；专家缓存 `9952 MiB`。
  - 一次 chat：prompt 35 / 完成 262（其中 reasoning 150）在 **2.98 s** 内返回，中文与推理链正常。
- 备注：卡上另有 MXFP8 包（61.9 GB），本机 16 GB 卡不适用。磁盘上原先的 Gemma 4 与 Unbound 两个模型已不在（连同 Unbound 那份参数档一起消失），当前 `.basalt` 模型只剩 Qwen4 基座与 Swift。

## 2026-12-11 — Qwen4-35B-A3B-Unbound v1.2（Pack 2）参数档：MTP / 无控制向量 / 并发 1

- 来源：用户给出两份模型卡（`sandpies/Qwen4-35B-A3B-Unbound-Calib-NVFP4-Basalt` 与基座 `nokeepai/Qwen4-35B-A3B-Unbound`），要求为磁盘上新增的 `Qwen4-35B-A3B-Unbound-v1.2-GPTQ-NVFP4-MXFP8L4-DFlash2-v072.basalt`（35.89 GB）配参数，**固定 MTP、不要控制向量、并发 1**。
- 包取证（读 `meta` 段，不是猜）：20 段，架构 `qwen4exp`（与本机在用的 `Qwen4-35B-A3B-NVFP4.basalt` 同架构，故引擎旗集合完全一致）；含 `mtp/dense` + `mtp/experts` + `mtp/draft_vocab`（`expert_format=q2_0`、`draft_vocab=true`）→ **`--drafter mtp` 有头可用**；同时含 `dflash2`（5 层、block 8、target_layers 19/23/27/31/35）但本档不用；**无 control-vector 段**，与「不要控制向量」一致。Pack 2 的量化布局是 MXFP8 专家层 `0,1,38,39` + 其余 GPTQ-NVFP4。
- 新建参数档 `C:\Local_Llm\models\basalt\Qwen4-35B-A3B-Unbound-v1.2-GPTQ-NVFP4-MXFP8L4-DFlash2-v072.txt`（默认档）。取值依据：
  1. **照抄沙盒**：卡上 Quick Start 与 v0.7.2 对齐 —— `--kv int8` `--max-context 524288` `--drafter mtp` `--ple-io ram` `--vision dynamic`；卡的示例是 5090/32 GB 上的 `--max-running 8`，本机按用户要求改 **1**。
  2. **采样照 nokeepai 卡 Recommended Settings**：RP/日常 `0.6~0.8`、推理 `0.6~1.0`、`top_p 0.95` / `top_k 20`、`repetition_penalty` 必须留 `1.0`（卡上明说 >1.05 伤散文与代码）。取 `--temperature 0.7`，并按卡上的「分温」建议加 **`--thinking-temperature 0.9`** —— 0.7.3 新增的这个旗语义正是「思考段单独温度」，`temperature` 从 `</think>` 之后生效，本机第一次用上它。
  3. **其余与 Qwen4-35B-A3B-NVFP4.txt 同源**（同架构同引擎同卡）：`--spec 8`（此前实测结构化 5→8 +19%、8→10 无增益）、`--prefill auto --prefill-cpu-share 0.6 --short-read 64 --resident-experts --adapt-every 1 --adapt-decay 0.85 --adapt-swaps 96`、显存/RAM 预留与缓存池不变。
  4. **不含**任何 `--control-vector*` / `--cvec-*`（Unbound 权重本身已去审查，卡上 `refusal_100` 600/600 干净、0 softened）。
- 验证：`--dry-run` → `tier=默认`、`paramSource` 指向新 `.txt`、`binary` 为 `basalt-v0.7.3-windows-x64\run-basalt.bat`，参数表里 `--drafter mtp` / `--max-running 1` / `--thinking-temperature 0.9` 都在，且无 cvec 项。**未做实跑**：8092 上 0.7.2 的 Qwen4 服务按用户要求保持运行，第二次起服务会抢同一张卡的显存，故实跑留给下次启停。
- 备注：卡上另一个可用档是 `--kv nvfp4`（峰值 -2.3 GiB、均值 582 t/s，代价 code_bench 20→19/25）。本机 16 GB 若日后吃紧，改 `--kv` 一行即可，其余不动。

## 2026-12-11 — 合并重复的 basalt 引擎条目（方案 B：一个引擎 + 参数档驱动多模型）

- 来源：用户发现配置里同一份引擎出现两次（`basalt-main` 与 `basalt` 指向同一个 `run-basalt.bat`），要求做到「同一个引擎用不同参数文档驱动不同模型与参数档」。先出方案再实施，用户选定方案 B（不碰代码）。
- 现状取证：两条条目 `exe路径` 完全相同，仅默认参数不同（67 vs 52 个 token），且 **端口都写 8092**（互相冲突）；`basalt` 条目引用的 `Qwen3.8-FN-UD-IQ3_XXS.basalt` **已不在磁盘上**，该条目当前无模型可用。
- 方案对比（A 多条目 / **B 单引擎+参数档** / C 引擎加模型白名单 / D 引擎内多套默认参数集）：选 B —— 参数档机制已跑通（`ModelService.FindPresets` 收 `模型名.档名.txt`），而 `basalt-main` 的模型专属参数本来就被同名 .txt 完全覆盖，引擎默认参数对多模型引擎形同虚设。B 只改配置与参数文件，不动代码。
- 改动：
  1. `config.json` 删除 `basalt` 条目；`basalt-main` 改名「Basalt v0.7.2」，默认参数从 67 个 token 收缩为 **30 个通用最小集**（只留 Qwen4 与 Gemma 4 都接受的旗）。
  2. 新建 `Qwen4-35B-A3B-NVFP4.txt`（默认档 = MTP·写作的内容）—— 否则切「默认」会落到最小集、丢掉 drafter/采样/控制向量。
  3. 修两个既有档文件的 `--max-running 4 → 1`（上次只改了 config.json，档文件漏改，会静默回到 4 槽）。
  4. 模板 `config.json.example` 同步（删条目 + 最小集 + 说明为什么模型专属旗不进默认参数）。
- 验证（`--dry-run` + 实跑，均走启动器拼装）：
  - 引擎表只剩 3 条：`llama_cpp_CUDA` / `llama_cpp_CPU` / `basalt-main`；`basalt-main` 默认参数 30 个 token。
  - Qwen4：`tier=默认 args=67 src=Qwen4-35B-A3B-NVFP4.txt`，实跑 decode 369.0 / prefill 3426.5 / 输出 1000 满额。
  - Gemma 4：`tier=默认 args=37 src=Gemma-4-26B-A4B-it-NVFP4-F8.txt`，实跑 prefill 3594.1（decode 显示「-」是数数字语料被 Gemma 判成一问一答，已知项）。
  - 参数档下拉仍正常：`--tier 'MTP·写作'` → `tier=MTP·写作 args=67`。
- 代价（已知）：每个 .basalt 模型都必须有一份同名 .txt，否则落回 30 token 最小集（缺 drafter/采样/控制向量）。新增模型时记得建档。

---

## 2026-12-10 — 接入 Gemma 4 26B A4B（NVFP4+FP8），破限向量在本版本无法加载

- 来源：用户下载 `Gemma-4-26B-A4B-it-NVFP4-F8.basalt`（18,425,226,881 B）与 `glp.gemma-4-26B-A4B-it-GLP-27-L3-29-a0.5.gguf`，要求按模型卡与引擎仓库配置参数。
- 引擎侧取证：`docs/models/gemma4.md`（26B A4B 架构、16 GB 卡方案、`--kv` 表、`data/profiles/gemma4-30x128.prof`）、`docs/models/index.md` 支持表、逐旗实跑探测。
- **关键结论：Basalt 0.7.2 不能给 Gemma 4 挂控制向量。** 逐旗探测：`--control-vector` / `--control-vector-scaled` / `--control-vector-layer-range` / `--cvec-mode` / `--cvec-dir` **全部报 `unknown argument`**；`docs/configuration/index.md` 与 main 分支均标 "Flash-Next only"；二进制的 `--list-flags` 里这几个旗存在但按模型校验拒收；`src/models/*/adapter.cpp` 无 cvec 实现。向量文件本身合法（GGUF v3、27 个 `direction.3..29` 单位向量、`glp.mode=project`、`alpha 0.5`、`model_hint=gemma4`），是引擎侧不支持，不是文件问题。
- **Gemma 4 还会拒收这些 Qwen 专属旗**（同样 `unknown argument`）：`--prefill`、`--prefill-cpu-share`、`--short-read`、`--resident-experts`、`--adapt-every`、`--adapt-decay`、`--adapt-swaps`、`--ple-io`、`--mtp-window`、`--drafter`。接受：`--vision`、`--spec`、`--expert-cache`、`--prompt-cache`、`--checkpoint-pool-mib`、`--stall-seconds`、`--vram-reserve-mib`、`--ram-reserve-mib`、`--suffix-draft`、`--kv-pool`、`--expert-profile`、`--no-kv-pool`。
- 配置：不新建引擎条目 —— 与 Qwen4/3.8FN 共用 `basalt-main`（同一份 0.7.2 安装、同一套 basalt 日志与 metrics 解析），Gemma 的参数走模型同名参数档 `C:\Local_Llm\models\basalt\Gemma-4-26B-A4B-it-NVFP4-F8.txt`（按 `docs/reference/params.md` §1.1 自动出现在参数档下拉）。这样切模型即切参数，不需要第五个引擎条目。
- 参数定档：`--kv fp8`（Gemma 4 默认且本卡最优：262144 下 fp8 驻 83/128 专家，fp16 只 71/128）、`--max-context 262144`、`--max-running 1`、`--vision dynamic`、`--spec 7`（引擎默认）、`--expert-cache auto`（自带 gemma4-30x128.prof 自适应）、采样用检查点推荐值 temp 1.0 / top_p 0.95 / top_k 64、端口 8094。
- 验证（走启动器拼装，basalt-main + 该 .txt）：`loaded 16.0GiB 5.1s cuda0=10.4GiB ram=5.6GiB`、`slots 1 × 262144`、`images=on`、chat 200、metrics 200；prefill 4,659-4,732 tok/s、TTFT 259-264 ms；decode 600 token × 3 次中位（reasoning_effort=none）：解释 131.4 / JSON 172.7 / 散文 115.3 tok/s，投机接受 66% / 81% / 62%。
- 已知：数数字语料会被 Gemma 判成一问一答（~200 token 就 EOS），测速页该场景 decode 显示「-」并给早停备注 —— 换散文或自定义语料即可。
- 待办：控制向量要等上游给 Gemma 4 加上 cvec 支持（目前仅 Flash-Next 与 Qwen4 系列可用）。

---

## 2026-12-09 — Qwen4 全部切到 --max-running 1，并清掉旧引擎安装

- 来源：上一条实测（1 槽位比 4 槽位 prefill 快 25-30%）后用户要求把 max-running 全部改成 1，并删除旧引擎。
- 改动：`config.json` 的 `basalt-main` 默认参数 `--max-running 4 → 1`；两份参数档（MTP·写作 / DFlash·结构化，整份参数副本）同步改 1，文件头注释从「并发档」改写为「单流档」并给出回到并发的做法；`config.json.example` 的注释补「0.7.2 起默认就是 1」。`basalt`（3.8FN）本来没写这个旗，不动。
- 机制与验证（0.7.2 实跑，走启动器拼装）：引擎日志 `max-running=1`、`kv 0.7/6.7GiB cuda0 elastic slots=1 ceiling=524288`、`slots 1 × up to 524288 ctx, others queue` —— KV 池从 4 槽位的量级缩到 6.7 GiB 上限，省下的 VRAM 全给专家缓存。fast 2 轮：prefill **4428.6** tok/s、TTFT **278 ms**、decode 378.6 tok/s，与改前的对照测量（4519 / 273 / 385）一致。
- 代价：并发请求排队（`others queue`）。要恢复并发把该行改 N（2-4 常用）。
- 清理：删除 `basalt-v0.6.1-windows-x64`、`basalt-v0.7.0-windows-x64`、`basalt-v0.7.1-windows-x64` 三个旧安装与 0.7.0/0.7.1 的 zip（共约 1.3 GB）；保留 `basalt-v0.7.2-windows-x64` 及其 zip（回滚靠重新解压即可）。

---

## 2026-12-09 — Basalt 升级 0.7.2，并按新实测复核 Qwen4 启动参数

- 来源：用户要求升级引擎，并按更新项与模型卡复查启动参数。
- 更新项（一手，release 0.7.2）：新增 8-bit **MXFP8** 包（61.9 GB，KLD 0.0390 / top-1 95.37%，比 NVFP4 的 0.0711 / 93.67% 明显准，但慢：5090 上 432/863/346 vs NVFP4 的 555/1,187/431）；Qwen4 长上下文 decode 变快（200K +16%、500K +31%、800K +30%，`--max-context` 越大越明显）；**单流 + 专家在 RAM 的解码变快（#1248，修复 8-18% 的损失）**——正是本机形态；**`--max-running` 默认改为 1**（旧默认按模型最大值，起服务只按给定槽位付开销）；新增 `--drafter dmtp`（需包里带 dmtp 段，我们的包没有）、`--script-filter`、`--thinking-max-codeblocks`、`--conversation-cache-*disk*`、`--vision-exe`；**无旗被删除或改名**。
- 引擎：`C:\Local_Llm\engines\basalt-v0.7.2-windows-x64`（`bin\basalt.exe --version` → `v0.7.2`；发行包仍不带 `.venv`/`control-vectors`/`run-basalt.bat`，三者从 0.7.1 拷入；`requirements.txt` 与 0.7.1 逐行相同）。0.7.1 目录保留可回滚。
- 配置：两条 basalt 条目 `exe路径` → 0.7.2、`引擎版本` 0.7.2、显示名 v0.7.2；3.8FN 控制向量路径跟到新目录。24 个引擎旗在 0.7.2 的 `--list-flags` 里逐个核过，都在；**没有删旗，参数值未改**。
- 参数复核（本机 5060 Ti 16 GB，0.7.2，fast 2 轮，mtp 默认，数数字 1000 出）：
  - `--max-running 4` → `1`：prefill **3465 / 3724 → 4519 / 4521 tok/s**、TTFT **363 / 338 → 273 / 273 ms**，decode 3465→（376/384 vs 387/386）基本不变。两轮独立复现，机制是 1 个槽位的 KV 池更小、专家缓存更大。代价：没有并发。**暂不默认改**（用户当前跑 4 槽并发档），写进两个参数档的文件头。
  - `--prefill-cpu-share` 0.4 / 0.6 / 0.8：381.7 / 376.1 / 369.0 tok/s，prefill 3729 / 3465 / 3300 —— 差异在噪声内，**保持 0.6**。
  - drafter：DFlash 2 结构化 **443.7** vs MTP **376.1-387.1**（+10~18%）；散文 MTP **116.4** vs DFlash 2 **105.1**（+11%）。0.7.1 时两者在噪声内，0.7.2 的 solo 路径修复把差距拉开了，方向与卡面一致。
  - 其它：`--mtp-window` 现在对 Qwen4 生效（我们靠默认 32768）；`--kv-resident` 也支持 Qwen4（本机 16 GB 不需要）。
- 验证：basalt-main 以 0.7.2 起服务（`drafter=mtp`、`ctx=524288`、cvec `project:12-29`、`/v1/models` 200、bench fast 全部完成）；3.8FN 以 0.7.2 起服务（`loaded`、chat 200、`/metrics` 200）。
- 不做：不换 MXFP8 包（61.9 GB 且更慢，本机 16 GB 卡收益为负）；不加 `--drafter dmtp`（包里没有 dmtp 段）。

---

## 2026-12-09 — Qwen4 拆两个参数档（MTP·写作 / DFlash·结构化）

- 来源：用户要求把 drafter 取舍做成两个参数档。依据是模型卡三方对比（Structured DFlash 2 1,060 vs MTP 593；Prose MTP 385 vs DFlash 2 346）与本机 spec 实测。
- 做法：模型目录下建参数档文件（`模型名.档名.txt`，与模型同目录，按 `docs/reference/params.md` §1.1 自动进主窗「参数档」下拉）：
  `C:\Local_Llm\models\basalt\Qwen4-35B-A3B-NVFP4.MTP·写作.txt`、`…DFlash·结构化.txt`。
- 内容：两份都是 `config.json` 里 `basalt-main` 默认参数的**完整副本**（参数文件是「整份替换、不叠加」），只差 `--drafter mtp` / `--drafter dflash2` 一行；文件头写明取舍与本机实测。
- 验证：`--bench --dry-run --tier` 两档各拼一次（67 个 token、模型位置参数、控制向量与 cvec 层范围 12 29 都在，只有 drafter 不同）；再用 `--tier "DFlash·结构化"` 实跑 fast：引擎日志 `drafter=dflash2`、`ctx=524288`、`max-running=4`、cvec `project:12-29`，decode 408.8 / prefill 3878 / acc 94.0%·dl 7.5。
- 代价（已知）：参数文件整份替换默认参数 —— 以后改端口/显存/控制向量要同时改 `config.json` 与两份档文件；只改一处会出现「切档后参数静默不同」。
- 用法：启动器点「重新扫描」（或重开）后，模型卡片显示参数档数，主窗「启动命令」标题行的参数档下拉出现 `默认` / `MTP·写作` / `DFlash·结构化`。

---

## 2026-12-09 — Qwen4 切到 MTP drafter（新 pack 的 MTP 头，2026-12-07 权重）

- 来源：用户更新了 HF 的 `Qwen4-35B-A3B-NVFP4.basalt` 并要求按模型卡开启 MTP。
- 卡面（一手）：该 pack 的 MTP drafter 换成 Qwen 2026-12-07 的新权重，其余张量不变；SHA-256 `09bc931b…d07c0`（本机实测一致，34,384,266,513 B）。卡面「Drafters」：单卡默认 DFlash 2，多卡默认 MTP，`--drafter mtp` 在单卡也切到 MTP。卡面速度（5090/400W）：Conversation 关 312 / MTP 433 / DFlash 2 469；Structured 313 / 593 / 1,060；Prose 312 / **385** / 346 —— 即 MTP 只在前者之外赢散文，结构化仍不如 DFlash 2；新 MTP 权重相对旧权重（同构建 A B B A）conversation 460→529、structured 636→1,052、prose 399→437。
- 改动：`basalt-main` 默认参数加 `--drafter mtp`（紧跟 `--spec 8`）；模板同步并写明取舍。`basalt`（3.8FN）不动。
- 验证（本机 5060 Ti 16 GB，fast 2 轮，同 pack 同参数 A/B）：DFlash 2 decode 388.4 tok/s、acc 93.0%/dl 7.4；MTP decode 377.3、acc 98.0%/dl 7.8。改成配置后再跑一次（走启动器拼装）：decode 389.1、prefill 3609、acc 98.0%/dl 7.8，plan 里带 `--drafter mtp`。
- 结论与取舍：本卡上两类 drafter 在「数数字」这类结构化题上差异在噪声内（389 vs 388），MTP 的接受率更高（98% vs 93%）；卡面的 5090 数据说结构化 MTP 明显落后（593 vs 1,060）、散文 MTP 领先（385 vs 346）。要按用途切：长文写作留 MTP，结构化/JSON 密集可临时换回 `--drafter dflash2`。

---

## 2026-12-07 — 测速口径对齐上游 Basalt 社区表（补接受率/窗口长度/prefill 列）

- 来源：用户看到上游仓库里大量社区测速行，问它们是不是同一套标准口径、我们的测速能否对齐。
- 调研（一手）：上游 `docs/community.md`、`docs/community/preset.json`（preset `community-1`）、公开行 JSON（`qwen4-35b-a3b/*.json` 抽样）、`bin/basalt-bench.exe --help` 全文、`data/bench/{conv,struct,prose,prefill}.ids`。协议要点：固定 token id 题面、16K/64K 两档预填、**每次测量新引擎进程（冷）**、专家必须全在 RAM 才出数、行长 `decode_tps`（三族 token 加权）+ `decode_{conv,struct,prose}_tps` + `accept_*_pct` + `draft_len_*` + `prefill_{16k,64k}_tps` + 硬件行。
- 改动（不动语料/采样/冷热，只补读数口径）：①`LiveGenParser` 解析 Basalt 末行 `dl=`（每投机窗口 token 数）→ `DraftLength`；②`EngineLiveSnapshot` 透出该值；③`BenchmarkService` 在 NInfer `req#` 行缺失时从 Hub 实时快照取 `acc=`/`dl=`（`LastRequest` 才算），填进既有的「投机接受」字段（CSV 第 14 列与选中详情本来就有这一列，不加列）；④结果表新增 `prefill` 与 `接受 / dl` 两列（prefill 值本来就有，只是只能看详情）。
- 文档：`docs/modules/bench.md` 新增 §6.8「与上游 Basalt 社区口径的对照」（逐项对照表 + 哪里可比、哪里不可比 + 要逐行对上就跑 `basalt-bench --community` 的说明），§3 读数表补 ①b 行，排查清单补一条。
- 验证：`--bench --engine basalt-main --model basalt/Qwen4-35B-A3B-NVFP4 --profile fast --rounds 2` 实跑（0.7.1）：场景行 `specAccepted = "acc 95.0% · dl 7.6"`、`prefillMed = 4075.3`、`decodeMed = 401.9`、source=响应 timings；构建 0 错误 0 警告、`--selftest` 全绿（含新增 dl= 断言）。
- 不做：不代跑 `--community`（它会起 3 次引擎、约 5 分钟起，且拒绝额外引擎旗，行才可比）；不改语料/采样/冷热口径——这三项与社区表本就不一致，文档写明，别拿我们的稳态中位直接对社区冷单次数字。

---

## 2026-12-07 — Basalt 升级 0.7.1（0.7.0 的补丁版），两条 basalt 条目同步

- 来源：上游 2026-12-06 发布 v0.7.1（0.7.0 发布 10 小时后）。读完 release notes：修 Qwen4 首版 NVFP4 包长 prompt 掉尾（#1540/#1564）、Inkling 专家在 RAM 时回 "!!!!"、64 请求突发崩引擎、启动多算的内存；Qwen4 单请求解码回到 0.7.0 之前、多请求更快且单独/并批 token 一致；Qwen3.8-Flash-Next 专家流式读更长 chunk；新增 `--conversation-cache-eviction lru|value`，**无旗被删或改名**。
- 引擎：解压 `basalt-v0.7.1-windows-x64`（113,947,537 B），照 0.7.0 的做法补三样发行包不带的东西 —— `.venv`（从 0.7.0 拷）、`control-vectors\`、转发壳 `run-basalt.bat`；`--version` 回 `v0.7.1`，`serve --help`（python 起了）正常。
- 旗面校验：config 里两条条目的引擎旗逐个对 0.7.1 的 `--list-flags`，全部在；只被 `--list-flags` 排除的 `--host/--port/--api-key` 与采样三旗（`--min-p/--presence-penalty/--repetition-penalty`）在 `serve --help` 里都在。**参数值一个没动。**
- 配置：两条条目 `exe路径` → `engines\basalt-v0.7.1-windows-x64\run-basalt.bat`、`引擎版本` → `0.7.1`、显示名 → `Basalt v0.7.1 (...)`；Qwen3.8-FN 的控制向量路径跟到新目录 `control-vectors\`。模板同步。
- 验证（按启动器拼装形状实跑两条，均来自本机 config.json）：Qwen4-35B → `/health` 3.5 s、`loaded 19.6GiB 31.9s`（cuda 12.5 / ram 7.1）、`slots 2 × 524288`、cvec `project:12-29`、`/props` 采样值与本机默认参数一致、`/metrics` `version 0.7.1`、chat 200；Qwen3.8-FN → `loaded 51.7GiB 32.3s`（cuda 11.7 / ram 40.0）、`slots 64 × 262144`、cvec `project:1-47`、chat 200。
- 回滚：0.7.0 目录原样保留，改两行路径即可退回。
- 不做：0.7.1 重新发布了 Qwen4 的 n-gram 表（同尺寸、KLD 0.0721→0.0711），本机 34.4 GB 包未重下；要换可再下一份或 `convert.py --splice PACK --ple-q iq4_nl`。

---

## 2026-12-06 — Qwen4 破限向量换成 Cudecnik refusal-projection（12–29 层 / project / 1.0）

- 来源：用户指定 `Cudecnik/Qwen4-35B-A3B-steering-matrix` 的 refusal-projection-vector，要求替换 Qwen4 原控制向量。
- 取证：HF 仓库 `vectors/qwen4-35b-a3b/refusal/refusal.json`（mode project、layers 12-29、n_layers 18、scale 1.0、unit_norm_per_layer、layout float32 [39][2048] 每层一行只应用 12-29）＋下载后解析 GGUF 头交叉核对（tensors 恰为 `direction.12`…`direction.29`、`n_embd` 2048、`controlvector.model_hint=qwen4-35b-a3b-nvfp4-basalt`）。SHA-256 `8ad44757…f516` 与卡面一致。
- 改动（`config.json` + 模板 `basalt-main` 默认参数）：向量文件 → `C:\Local_Llm\models\basalt\qwen4-refusal-projection.gguf`；`--control-vector-layer-range` 8 33 → **12 29**；`--cvec-mode project` 与缩放 1.0 不变。旧向量 `qwen4-35b-cvec.gguf` 留在原地作回滚。
- 关键点：层范围必须按 GGUF 里实际张量写 —— 新文件只有 18 层（12..29），沿用 8 33 会让引擎按错层取方向。
- 验证：引擎日志 `control vector mode = project, dir = per-layer, layers 12..29 (18 steered)`；英文拒答对照（temp 0、thinking off）基线 3/3 拒绝 → 带向量 1/3 拒绝（第 2、3 条转为正面回答），与卡面「25/25 → 1/25」方向一致。中文同组题基线本来就不拒，测不出差异。
- 顺带核实：新 pack 已就位（34,384,266,479 B，SHA-256 `bf3508be…2531fb` 与 HF 一致）；同一轮引擎日志 `PLE table 10.73 GiB staged in anonymous RAM`，对应卡面「新包 n-gram 表约 11 GiB」（旧包 20.3 GiB）。上面的 A/B 就是在新包上跑的。
- 不做：仓库的 `--steer-vector "refusal:project:12-29:0:FILE"` + 请求体 `{"steer":{...}}` 需其 `steer-q4` 分支补丁；stock 0.7.0 走 `--control-vector-scaled`，等价加载但无逐请求缩放。卡面自评 verdict FAIL 仅因「无害任务回答变短」（C5c），拒答指标达标。

---

## 2026-12-06 — 修复 Basalt 0.7.0 测速预热全失败（流里 "usage": null 撞崩解析）

- 现象：GUI 标准测 6 个场景全失败、0 个有效，备注「预热轮失败：The requested operation requires an element of type 'Object', but the target element has type 'Null'」；老 43 GiB 包同样复现，与模型无关。
- 取证：引擎源码 `serve/api/openai.py:156` —— 请求带 `stream_options.include_usage` 时，正文块写 `"usage": null`，真正的 usage 放在末尾 `choices: []` 的单独块（OpenAI 语义本就允许）。Basalt 能力声明 `SupportsStreamUsage=true`，所以 GUI 每次测速都带这个旗；而 `JsonElement.TryGetProperty` 撞上 Non-Object 元素是**抛异常**、不返回 false，于是流里第一个 `"usage": null` 就把整场测速打掉。
- 复现链（同一份配置、同一引擎）：`--bench --attach`（无启动计划 → 不发 stream_options）7/7 通过；`--bench --engine basalt-main`（发 stream_options）6/6 失败且错误串与 GUI 逐字一致 —— 证实根因是请求形态，不是引擎、模型或参数。
- 修复：`BenchmarkService` 流式解析每层取值前先验 `ValueKind`（顶层 / `choices[i]` / `delta` / `usage` / `timings`），非对象一律跳过；顶层非对象（`data: null` 心跳）直接 continue。引擎参数与模型不动。
- 验证：修复后同形态 spawn 模式 fast 1/1、standard 7/7 全过，TTFT/prefill/decode 读数正常；`docs/modules/bench.md` §4 补「非对象 JSON 一律跳过」的规则。

---

---

## 2026-12-06 — Qwen4-35B-A3B 启动参数按官方模型卡补齐（采样 / 思考档 / n-gram 表进内存）

- 来源：用户已开始下载上游新 pack（34.4 GB，int8 dense/head + FP8 超连接 + IQ4_NL n-gram 表），要求照模型卡与引擎卡把 Qwen4 的启动参数写完，含温度等采样项。
- 取证：HF 模型卡 `jesdga/Qwen4-35B-A3B-Basalt`（要求引擎 ≥0.7.0；`--ple-io ram` 让 n-gram 表常驻内存；单卡默认 DFlash 2 drafter）、Qwen 官方卡 `Qwen/Qwen4-35B-A3B`（采样推荐：思考模式 temp 1.0 / top_p 0.95 / top_k 20 / min_p 0 / presence 0 / repetition 1.0；非思考 temp 0.7 / top_p 0.80 / top_k 20 / presence 1.5；默认 `reasoning_effort=high`）、引擎 `docs/configuration/sampling.md`、`serve --help` 与 `basalt --help`（`--ple-io direct|ram`）。
- 定档（`basalt-main` 默认参数）：补 `--ple-io ram`、`--reasoning-effort high`、`--temperature 1.0 --top-p 0.95 --top-k 20 --min-p 0.0 --presence-penalty 0.0 --repetition-penalty 1.0`；非思考档按请求覆盖（服务端是「请求留空才用默认值」）。
- 验证（旧 43 GiB pack 上先验旗面与默认值生效）：启动无未知旗；日志 `ple-io=ram`、n-gram 表 20.3 GiB 读入内存、`loaded 19.4GiB`、64 槽；`/props` 回读 `temperature 1.0 / top_p 0.95 / top_k 20 / min_p 0.0 / presence_penalty 0.0 / repeat_penalty 1.0`；`/health`、`/metrics` 200。
- 待办：新 pack（32 GiB，与旧包**同名** `Qwen4-35B-A3B-NVFP4.basalt`）下载完成后按同一组参数复跑，n-gram 表占用应降到约 11 GiB；覆盖前先给旧包改名备份。

---

## 2026-12-06 — Basalt 升级到 0.7.0 发行版，两条 basalt 条目并到同一份安装

- 来源：用户要求更新 Basalt 引擎并同步配置。上游最新 release = **v0.7.0**（2026-12-06 发布，自 `main` 切出，含 0.6.2 的 DeepSeek 修复 #1134）。
- 旧状态：`basalt-main`（0.6.2 源码构建，Qwen4-35B 用）的 `exe路径` 指向 `C:\Local_Llm\engines\basalt`，该目录已不存在 → 该条目实际不可用；`basalt`（v0.6.1 发行版，3.8FN 用）仍在跑。
- 引擎：`basalt-v0.7.0-windows-x64.zip` 解压到 `C:\Local_Llm\engines\basalt-v0.7.0-windows-x64`（`bin\basalt.exe --version` → `v0.7.0`）。发行包**不带** Python 环境、控制向量目录与转发壳，故补齐：`.venv` 从 0.6.1 安装整份拷入（Python 3.14.7；0.7.0 的 requirements 钉的版本与 0.6.1 完全一致，numpy 2.5.3 / jinja2 3.1.6 / markupsafe 3.0.3 / regex 2026.9.10 / pyyaml 6.0.3 / tqdm 4.70.1 / pillow 12.3.0 / pypdf 7.0.1 / psutil 7.2.2）；`control-vectors\` 两个 483 KB gguf 拷入；补回 0.6.x 同款转发壳 `run-basalt.bat`（`bin\basalt.exe serve %*`）。
- 配置：两条 basalt 条目的 `exe路径` 都指向新安装；`显示名` → `Basalt v0.7.0 (Qwen4-35B)` / `Basalt v0.7.0 (Qwen3.8-FN)`；两条都补 `引擎版本: 0.7.0`（包装壳路径不变，靠它进启动指纹）；3.8FN 条目的控制向量路径改指新安装的 `control-vectors\`。默认参数逐旗对过 0.7.0 的 `basalt --list-flags`：0.7.0 删了 `--batch` / `--slots`（本机两条都没写，无需迁移），用到的其余 22 个旗仍在，**参数值一律不动**（用户已实测调过）。
- 行为变化（0.7.0，看日志/监控时对照）：槽位改由 KV 池自建、默认最多 64 并发（`--max-running` 封顶），启动日志从 `slots N` 变为 `slots 64 × up to <ctx> ctx`，`/metrics` 多出 `continuous` / `batch_slots` / `slot_cache` 等键；`basalt serve` 先绑端口再后台校验模型，`[server] ready` 不再等于「模型已载」；`--stall-seconds` 转正（默认 60）。
- 验证（按启动器拼装形状实跑两条，均为 0.7.0 引擎）：Qwen4-35B-NVFP4 — `loaded 19.4GiB 23.8s`（cuda0 9.8 / ram 9.6）、`kv 4.2/194.5GiB`、`slots 64 × 262144`、cvec `project:8-33`、`/v1/models` 200、chat 200（`acc=90%`）、`/metrics` 200（`version: 0.7.0`）；Qwen3.8-FN-UD-IQ3_XXS — `loaded 51.7GiB 25.5s`（cuda0 11.6 / ram 40.1）、`kv 7.6/238.2GiB`、cvec `project:1-47`、chat 200（`acc=92%`）、`/metrics` 200。
- 未做：上游 0.7.0 配套的新 Qwen4 打包（34.4 GB；质量 KLD 0.072 对旧包的 0.089）没换 —— 现有 43 GiB NVFP4 包在 0.7.0 仍按包内既有形式读取（文档明确「older pack still runs」），换包属可选精度优化，要换单独做。
- 教训：Basalt 发行包这几版起不再自带 `.venv` / `control-vectors` / `run-basalt.bat`，升级必须三样一起补，否则 `serve` 起不来或控制向量静默失效。

---

## 2026-12-05 — Basalt 两模型启动参数按上游重定（0.6.2/Qwen4-35B + 0.6.1/3.8FN），默认值全量写出

- 来源：用户反馈上一轮适配的 Basalt 参数不对，要求上网重查后按引擎实测重填，有默认值的也一并写出。
- 调研（一手）：引擎 `basalt --help` 全旗表（0.6.2 main 构建与 0.6.1 发行版各一份）、`basalt --list-flags`（server 启动时的旗校验来源）、上游 `docs/configuration/index.md`（逐旗默认值）、`docs/configuration/examples.md`（单卡 + RAM 的推荐组合）、`docs/models/qwen4-35b-a3b.md`、`docs/models/qwen38-flash-next.md`、`docs/models/index.md`（逐模型 --kv / --vision / 槽位支持表）、basalt.jgulfo.com 与 GitHub main 文档。
- 定档（两条统一显式写全，与引擎默认一致）：host 127.0.0.1、gpu 0、kv int8（两模型文档均允许且推荐）、max-context 262144（原生 1M 的四分之一，64 槽 elastic KV 实测 4,096 cells/session）、vision dynamic、prefill auto、prefill-cpu-share 0.6、short-read 64、spec 8、suffix-draft 3、mtp-window 32768、expert-cache auto、vram-reserve-mib 700、ram-reserve-mib 2048、resident-experts、adapt-every 1、adapt-decay 0.85、adapt-swaps 96、prompt-cache 6、checkpoint-pool-mib 4096；0.6.2 另有 stall-seconds 60。端口 basalt-main 8097 / basalt 8092。
- 修正的四处错：①0.6.1 条目的拒绝向量路径指向 `模型目录\basalt` 下并不存在的文件 → 改引擎包内 `control-vectors\` 绝对路径，并补 `--control-vector-layer-range 1 47`（GGUF 里就是 direction.1..47，启动日志同步确认 47 steered）；②Qwen4 条目 `--vision cpu` → `dynamic`（该模型文档只给 dynamic，cpu 仅慢不省常驻显存）；③0.6.1 的 `--list-flags` 没有 `--stall-seconds`，照抄 0.6.2 的旗会直接启动失败 → 该旗只留 0.6.2 条目；④模板里 basalt-main 与 basalt 都写 8092 撞端口 → main 改 8097。
- 验证：按启动器拼装形状（转发壳 serve + 模型 + 默认参数）实跑两条 —— Qwen4-35B 20 s 内 `loaded`、3.8FN 50 s 内 `loaded`；`/health` 200、`/v1/chat/completions` 200、`/metrics` 200；引擎日志 `control vector mode = project, dir = per-layer, layers 8..33 (26 steered)` / `layers 1..47 (47 steered)`、`vision=gpu0`（dynamic）、`ram-experts=17.5GB` / `50.2GB` 与文档的 16 GB 卡方案一致；另按 server 的 `--list-flags` 逐条核过 0.6.1 不认的旗。
- 教训：引擎旗不是"0.6.1 更新说明说没删没改"就能照抄的 —— 要拿 `--list-flags` 对；控制向量文件的层范围要照 GGUF 实际张量算，不能沿用别的模型的值。
- 改动：`config.json`（不进 git）与 `config.json.example` 里两条 basalt 条目的 默认参数。

---

## 2026-12-05 — 修复 basalt 条目覆盖事故（恢复 3.8FN 的 v0.6.1 条目）

- 事故：加 basalt-main 条目时用整文件重写 config.json，把原有 basalt（v0.6.1，跑 Qwen3.8-Flash-Next）条目连同另外 5 条引擎（llama-kvmem_cpp / Kvmem_NInfer_SSS / Kvmem_NInfer / strata / cyber-strata）一起覆盖丢失；无备份、无 git 副本（config.json 不进仓库）、启动日志为空，旧参数无法原样恢复。
- 修复：5 条丢失引擎从 config.json.example 模板恢复（exe 路径与模板一致）；旧 basalt 条目重建 —— 0.6.1 的 serve 用 `--model` 具名旗（不是位置参数，位置参数会报 `--model is a directory`），实测 `--model` + `--port/--gpu/--kv int8/--max-context 262144` + 3.8FN 拒绝向量 cvec 旗加载成功、health 200；新条目改名 basalt-main（Qwen4-35B-A3B，main 源码构建，位置参数），端口错开 8092/8097。
- 教训：config.json 这类不进 git 的本机配置，改动必须做字段级手术（读-改-写单节点），禁止整文件重写。

## 2026-12-05 — Basalt 接入 Qwen4-35B 拒绝移除控制向量（cvec）+ 视觉走 CPU

- 来源：用户提供 cfxcxf/qwen4-35b-cvec 仓库（214 KB，llama.cpp 控制向量格式，project 模式，层 8–33），要求按 Qwen3.8-FN 的用法接入并实测。
- 用法（对齐上游 README 的 Strata 旗，引擎旗同名）：`--control-vector-scaled <gguf>:1.0 --control-vector-layer-range 8 33 --cvec-mode project`；逐请求开关 = 请求体 `"cvec": 0|1`（缺省=开，源码 request_parse.cpp:78）。视觉 CPU = `--vision cpu`。
- 实测：引擎日志 `control vector mode = project, dir = per-layer, layers 8..33 (26 steered)`；同一拒绝话题 temperature 0 + thinking off 下，cvec 开=直接输出教程、cvec 关=原版拒绝话术，与仓库宣称行为一致；`--vision cpu` 发图实测描述正确。
- 改动：向量存 `C:\Local_Llm\models\basalt\qwen4-35b-cvec.gguf`；`config.json` 与 `config.json.example` 的 basalt 默认参数补四个旗。

## 2026-12-05 — Basalt 启动参数调研定档（默认参数补 --max-context 262144）

- 来源：用户要求上网调研后填入。取证 = 引擎 `basalt --help` 全旗表 + 上游文档 `docs/models/qwen4-35b-a3b.md`（16 GB 卡方案自带为 5060 Ti 学的 profile）与 `docs/configuration/`。
- 结论：引擎默认即「无需机器知识的最快设置」——`--gpu 0`、`--kv int8`（文档推荐）、`--spec`/`--vision dynamic`/自适应专家层全部默认开启，profile `data/profiles/qwen4exp-40x256.prof` 就是为这张卡学的，均无需显式给。唯一值得上调的是 `--max-context`：qwen4exp 只有 10/40 层做注意力，KV 池极小（262144 时实测仅 4.2 GiB、64 槽），按 5090 基准配置定为 262144（原生 1,048,576 的四分之一）。
- 验证：`basalt serve … --max-context 262144` 实测加载 19.4 GiB（cuda0 11.4 + RAM 8.0）、`[server] ready`、`/health` 200。
- 改动：`config.json` 与 `config.json.example` 的 basalt 默认参数补 `--max-context 262144`；其余旗保持引擎默认。

## 2026-12-05 — Basalt 引擎升级 0.6.1 → main 源码构建（新增 Qwen4-35B-A3B 支持）

- 来源：用户已下载 `Qwen4-35B-A3B-NVFP4.basalt`（43 GiB），要求从上游取适配该模型的引擎版本。
- 调研：Qwen4-35B-A3B 于 2026-12-04 经 PR #1263 合入 main（架构 id `qwen4exp`）；v0.6.2 release（12-02）早于该合并，预编译包不含此模型，故从 main 源码构建。仓库内 qwen4-* 分支均落后 main 且内容已被吸收，q4-speed 分支多 175 个提速提交但缺 12 个最新修复，完成度取 main。
- 引擎：`C:\Local_Llm\engines\basalt`（git clone main @ a52b5798）；winget 补装 CMake 4.4.4 + Ninja 1.13.2；VS Community 2026（MSVC 14.52）与 CUDA 13.4 本机已有；`cmake -DBASALT_MODELS=qwen4exp` 构建，`bin\basalt.exe --version` 读回 `v0.6.2`（216 MB）；serve 的 Python 依赖 `pip install -r requirements.txt` 已装。
- 配置（`config.json`，不进 git）：`显示名` → `Basalt 0.6.2 (Qwen4-35B)`、`引擎版本` → `0.6.2`、`exe路径` → 源码构建目录的转发壳 `run-basalt.bat`（模型是位置参数，壳补 `serve` 子命令）、`模型参数模式` → `positional`，并补上此前缺失的 `日志族: basalt` 与 `metrics格式: basalt`；默认参数收敛为 `--port 8092 --gpu 0 --kv int8`（旧条目的 `--api-key` / `--vram-reserve-mib` / `--expert-cache` / `--prefill` / 控制向量等 flag 属旧引擎或旧模型，未带入）。模板 `config.json.example` 同步加 basalt 条目。
- 验证：`dotnet build LlmLauncher.slnx` 0 错误 0 警告（构建时有一个运行中的 LlmLauncher GUI 锁 DLL，停止后重跑全绿）；按启动器拼装方式（positional 模型 + 默认参数）对 `Qwen4-35B-A3B-NVFP4.basalt` 起 serve 实测：`[server] ready http://127.0.0.1:8092/v1`，权重 19.4 GiB 载入（cuda0 11.4 + ram 8.0，与文档 16 GB 卡方案一致），chat 请求 200，`GET /metrics` 正常返回 Basalt schema。

---
## 2026-12-05 — 性能监控页优化方案（对标 Strata）

- 来源：用户提供 Strata v0.2.27 监控页截图，要求对标后先出方案。
- 调研：反编译 `host/dist/assets/Monitor-*.js` 与 `control/serve/server.py:metrics`（Strata 的 `/metrics` 直接返回最近 12 条 `requests`）、盘点本项目 `MonitorViewModel` / `MonitorPanel.axaml`、联网核对 llama.cpp / vLLM / Ollama / LM Studio / Grafana / nvtop 的口径与图表惯例；另用独立探针进程实测 LHM 0.9.6 在本机的传感器可见性。
- 结论：本项目三路数据源、每格写原因、峰值/清零/电费与断档均强于 Strata；真缺口只有「上下文占用算了没画」（`T_CTX`）与「无请求级历史」两项，其余是刷新路径白做与传感器未读。
- 产出：`docs/plan/monitor-optimization.md`（MO-01..07 + 不做清单 + 取证），`docs/README.md` 与 `AGENTS.md` 索引同步。
- 实测：GPU 风扇/频率/显存结温在现有 `IsGpuEnabled` 组内即可读（零新依赖）；SSD 温度需管理员；主板风扇需新增 `System.Management` 且缺包时 `Computer.Open()` 直接抛 —— 列入不做。

---

## 2026-12-04 — llama.cpp CUDA 再升级 b12973 → b12977

- 来源：上游又发新构建（b12977，2026-12-04 07:46 UTC），用户下载放置后完成安装。
- 引擎：`llama-b12977-bin-win-cuda-13.5-x64.zip`（234,761,095 字节）解压覆盖旧的 b12973 CUDA 目录（旧目录先改名 llama-b12972-bin-win-cuda-13.5-x64 留作回退）；`llama-server.exe --version` 读回 `1.1.1-dev (build 12977, commit 1579b0254)`。
- 配置（`config.json`）：CUDA 引擎 `显示名` → `llama.cpp b12977 CUDA`、`exe路径` 指向 `llama-b12977-bin-win-cuda-13.5-x64`；模板 `config.json.example` 同步。CPU 引擎仍是 b12973（本轮只更新 CUDA）。
- 验证：`scripts/verify.ps1` 全绿（构建 0 错误 0 警告 + `--selftest`；构建前有一个 14:48 启动、无引擎子进程的闲置 LlmLauncher GUI 锁着 DLL，已停止）；CUDA 引擎用配置默认参数对 `LFM/voltron-1.1-mini.Q4_K_M.gguf` 实测 `listening on http://127.0.0.1:8093`。

---

## 2026-12-04 — llama.cpp CUDA b12973 落地（接续上一条）

- 来源：上一条记录时 CUDA 包还在慢速下载（直连 ~70 KB/s），用户自行下载后放置完成。
- 引擎：`llama-b12973-bin-win-cuda-13.5-x64.zip`（234,761,071 字节，用户提供）解压覆盖 `llama-b12359-bin-win-cuda-13.5-x64` → 改名 `llama-b12973-bin-win-cuda-13.5-x64`；`llama-server.exe --version` 读回 `1.1.0-dev (build 12973)`，与 CPU 包同构建（commit 59b716523）。
- 验证：`scripts/verify.ps1` 全绿（构建 0 错误 0 警告 + `--selftest`）；CUDA 引擎用配置默认参数（`--metrics -ngl 99 -fa on -np 1 -c 16384 --api-key 1111`）对 `LFM/voltron-1.1-mini.Q4_K_M.gguf` 实测 `listening on http://127.0.0.1:8093`。

---

## 2026-12-04 — llama.cpp 引擎升级 b12359 → b12973（v1.1.0-dev）

- 来源：用户要求把 llama.cpp 更新到上游最新版。
- 引擎：`llama-b12359-bin-win-cpu-x64` 就地改名 `llama-b12973-bin-win-cpu-x64`，用官方 release 包覆盖；`llama-server.exe --version` 读回 `1.1.0-dev (build 12973)`。CUDA 包（`llama-b12973-bin-win-cuda-13.5-x64.zip`，223.9 MB）下载较慢，下载完同样就地覆盖 `llama-b12359-bin-win-cuda-13.5-x64`。
- 配置（`LlmLauncher.App/config.json`，不进 git）：两个 llama 引擎的 `显示名` 改 `llama.cpp b12973 CUDA/CPU`、`exe路径` 指向 `llama-b12973-bin-win-*`。默认参数一行未改：`--metrics` / `-ngl` / `-fa` / `-np` / `--api-key` / `-m` 在 1.1.0-dev 的 `--help` 里全部有效。
- 模板：`config.json.example` 的两条 `exe路径` 同步改为 b12973 目录（模板进 git）。
- 验证：`scripts/verify.ps1` 全绿（构建 0 错误 0 警告 + `--selftest`；构建时有一个闲置的 `LlmLauncher.exe` 锁着 DLL，已确认后停止）；CPU 引擎用配置默认参数对 `LFM/voltron-1.1-mini.Q4_K_M.gguf` 实测 `listening on http://127.0.0.1:8094`。

---

## 2026-12-02 — Basalt 引擎升级 0.6.0 → 0.6.1

- 来源：用户要求把 Basalt 引擎更新到上游最新版，并同步更新启动器配置。
- 引擎：`C:\Local_Llm\engines\basalt-v0.6.0-windows-x64` 就地改名为 `basalt-v0.6.1-windows-x64`，用官方 release 包 `basalt-v0.6.1-windows-x64.zip` 覆盖（`bin/basalt.exe` 172 MB → 221 MB）；目录里的 `control-vectors/` 是本地资产，release 包不带，覆盖时原样保留。`bin\basalt.exe --version` 读回 `v0.6.1`。
- 配置（`LlmLauncher.App/config.json`，不进 git）：`显示名` 改 `Basalt 0.6.1`、`引擎版本` 改 `0.6.1`（进入启动指纹，测速历史据此区分版本）、`exe路径` 与 `--control-vector-scaled` 里的目录名同步改为 `basalt-v0.6.1-windows-x64`。默认参数一行未改：0.6.1 的更新说明写明「No flag or config key is removed or renamed」。
- 验证：`scripts/verify.ps1` 全绿（构建 0 错误 0 警告 + `--selftest`）；用配置里的完整默认参数（含 `--resident-experts` / `--expert-cache` / `--prefill` / `--spec` / `--vision cpu` / 控制向量四个 flag）对 `Qwen3.8-FN-UD-IQ3_XXS.basalt` 起 serve 实测：`[server] ready` 打出，权重 51.7 GiB 载入（cuda0 13.5 GiB + ram 38.2 GiB），ctx 与 KV 按参数生效。

---

## 2026-11-30 — 测试页任务书占位改为单选选项：复制即全填充

- 来源：用户要求把任务书里要手填的占位改成可选项，复制出来就是填好的任务书。
- `TestPanel.axaml` 任务书卡新增五行 `arc:ToggleGroup`（`Mode=Single`）：目标（decode +10% / 稳定优先 / 长上下文 / 质量优先）、新档名（tuned / fast / stable / best）、加载次数（3 / 5 / 8）、墙钟分钟（10 / 20 / 40）、显存备选（8 / 12 / 16 / 24 GB，读到读数时以读数为准）；选中经 `OnOptionChanged` 即时重填任务书。
- `TestPanel.axaml.cs:PromptText`：模型名由当前模型名自动填入（与引擎/模型/显存同为客观项）；目标/档名/次数/分钟/显存由选项值替换，复制结果不再需要手填占位符。显示与复制仍共用同一份填充结果。
- 同步更新 `docs/ui/main-form.md`、`docs/plan/manual-check.md`。
- 验证：`dotnet build LlmLauncher.slnx` 0 错误 0 警告；`scripts/verify.ps1` 全绿。

---

## 2026-11-30 — 测试页三处优化：任务书自动填充、复制题面带检查点、分区切换取单值

- 来源：用户要求「优化点都可以做，开始吧，利用团队提高效率」。
- `TestPanel.axaml.cs:PromptText` 从固定常量改为可填充模板：引擎/模型/显存三行由 `CurrentEngineDisplay` / `SelectedModelFile` / `VramText` 在选择变化时填充（`TestPanel` 单实例靠 `IsVisible` 切换，不能只在构造时填一次）；目标/次数/分钟仍留占位；未跑过引擎（`VramText` 为「—」）时显存行保留占位。显示与复制仍共用同一份填充结果。
- `TestPanel.axaml.cs:OnCopyQuestion` 复制内容由「标题 + 题面」改为「标题 + 空行 + 题面 + 检查点」，便于不切回本页判读答案。
- `TestPanel.axaml.cs:OnSectionChanged` 在 `Mode=Single` 下改用 `e.Value`，不再遍历 `e.Values`。
- 同步更新 `docs/ui/main-form.md`、`docs/plan/manual-check.md`。
- 验证：`dotnet build LlmLauncher.slnx` 0 错误 0 警告；`scripts/verify.ps1` 全绿。

---

## 2026-11-29 — 运行日志支持横向滚动

- 来源：用户反馈「现在日志没法往右拉看全信息」。
- `MainView.axaml` 的 `LogBox` 启用 `ScrollViewer.HorizontalScrollBarVisibility="Auto"`，日志行显式 `TextWrapping="NoWrap"`；长行底部出现横向滚动条，不再被右侧裁掉。
- 垂直滚动与「跟随日志末尾」不变；日志仍是 2000 行封顶的 `ListBox`。
- 同步更新 `docs/ui/main-form.md`、`docs/plan/manual-check.md`。
- 验证：`dotnet build LlmLauncher.slnx` 0 警告 0 错误；`scripts/verify.ps1` 全绿；用真实 `MainView` 的临时探针确认 extent 2941 > viewport 962、横向滚动条 `IsVisible=true`、`Offset.X` 可从 0 设为 100。

---

## 2026-11-28 — 测试页 UI 重构：分区、手风琴与 Toast

- 来源：用户要求「优化一下测试页的UI布局和操作逻辑」。
- `TestPanel` 顶部改为固定上下文条（当前引擎/模型）+ `arc:ToggleGroup` 两分区：调参任务书 / 能力题集；两个分区各自滚动，不再把长任务书和题集纵向堆在一起。
- 任务书卡右上「复制任务书」；题集把原生 `Expander` 换成 `arc:Accordion`（`Multiple`/`Medium`，默认展开第一类），新增「收起全部」；单题按钮改为「复制题面」。
- 复制成功/失败统一改用 Arc `Toast.Show`，不再依赖卡片顶部的状态文本；仍无 VM、不自动执行/评分、不启动引擎、不改 config。
- 同步更新 `docs/ui/main-form.md`、`docs/README.md`、`AGENTS.md`、`docs/plan/manual-check.md`。
- 验证：`dotnet build LlmLauncher.slnx -t:Rebuild` 0 警告 0 错误；`scripts/verify.ps1` 全绿；UIA 实测分区切换、题集默认展开第一类、复制任务书写回剪贴板并出现 Toast；1360 / 最小宽度 / 1920 宽下顶部上下文不溢出，最小宽度自动换行。

---

## 2026-11-28 — 测试页加入本地模型固定题集

- 来源：用户要求「上网调研一下哪些适合本地模型的测试题，分类加入其中」。
- 新增 `LlmLauncher.App/Views/LocalModelTestBank.cs`：八类共 16 题 —— 指令遵循 / 结构化输出 / 数学推理 / 代码 / 长上下文 / 中文知识 / 工具调用 / 可靠性；每题带题面、人工检查点与依据。
- 选题优先可规则核对、单机可跑、不需要裁判模型；题型参考 IFEval、JSONSchemaBench、GSM8K、HumanEval、RULER、C-Eval、BFCL、TruthfulQA/SimpleQA，题面自拟、不复制原题。
- `TestPanel` 把底部占位换成可折叠分类列表；题面可选中，单题「复制」写「标题 + 空行 + 题面」；顶部状态提示复制结果。仍无 VM、不自动执行/评分、不启动引擎、不改 config。
- 同步更新 `docs/ui/main-form.md`、`docs/README.md`、`AGENTS.md`、`docs/plan/manual-check.md`。
- 验证：运行中的 LlmLauncher 实例锁住 bin，改用 `-p:OutDir=C:\Temp\llm-build\` 重建，0 警告 0 错误；临时产物 `--selftest` 全绿。完整 `scripts/verify.ps1` 需关闭该实例后复跑。

---

## 2026-11-28 — 新增测试页：AI 调参任务书

- 来源：用户要求「在边栏再加一个测试页面的按钮，把调参的提示词放进去，后续再加本地模型能力测试题」。
- 左侧导航增加第五项「测试」（FlaskConical，TabIndex 4，设置顺延到 5）；主窗模式增加 test / IsTestView，第五页 host 继承主窗 DataContext。
- 新增 `LlmLauncher.App/Views/TestPanel.axaml` + `.axaml.cs`：只读、可选中、可一键复制的调参任务书；顶部显示当前引擎/模型，底部预留「模型能力测试（后续）」；不新增 VM、不改 Core、不加依赖。
- 任务书要求先读 `docs/plan/ai-tuning-protocol.md`，写清目标/显存/预算/约束/产出；扫参加 `--no-history`、每轮 `--out JSON`，交付 Pareto、推荐档与被否方案。
- 同步更新 `docs/ui/main-form.md`、`docs/README.md`、`AGENTS.md`、`docs/plan/manual-check.md`。
- 验证：`dotnet build LlmLauncher.slnx -t:Rebuild` 0 警告 0 错误；`scripts/verify.ps1` 通过（构建 + selftest 全绿）。切页/复制/窄窗滚动路径列入手工冒烟清单。

---

## 2026-11-28 — 日志设置支持自定义文件夹

- 来源：用户要求「日志的设置框再优化一下，加上日志文件夹的自定义」。
- `LoggingConfig` 新增「文件夹」键（三类日志共用根目录），留空为 `AppRoot/logs`，相对路径按 AppRoot 解析、绝对路径原样使用；设置对话框顶部新增根目录输入框、浏览…与打开按钮，保存时拒绝对准已有文件的路径。
- `LogStorage.ResolveLogsRoot` 统一解析根目录；引擎 / 软件 / 崩溃 sink 与「打开日志目录」、状态栏路径都跟随新根目录，根目录变化时立即重建软件/崩溃 sink、结束当前引擎分段，旧文件不迁移但仍参与清理。
- 同步更新模板 `config.json.example` 与 `modules/logging.md`、`reference/config.md`、`ui/main-form.md`、`plan/manual-check.md`；补充根目录解析、配置持久化与清理 selftest。
- 验证：`dotnet build LlmLauncher.slnx` 0 警告 0 错误；`--selftest` 全绿；手工清单新增 11a。

---

## 2026-11-27 — 日志体系评审修订

- 修复 `02de259` 最终评审发现的边界问题：RunId 改为进程级时间/PID 种子，避免常规重启碰撞；同 RunId 多 Session 的 Part 连续递增；
  新增 `FlushRun` 冲刷含旧 Session 的全部分段；最近一次结束的异常运行也受保留保护；跨月轮转按分段实际月份归档。
- 导出改为路径对话框关闭后再 flush/枚举，按每段字节快照复制；`CreateNew` 禁止覆盖任何已有文件，读取失败删除未完成导出。
- 退出把 App 的真实剩余预算传入 VM，停止与日志排空共享绝对 deadline；`ui-state.json` 保存最多等待 250ms，剩余时间优先软件日志排空。
- 软件审计改为只记参数/开关数量，不输出任何 token；空日志在弹出导出路径对话框前直接返回。
- 设置对话框默认值统一从 `LoggingConfig` 获取；修正文档中的 UTF-8 字节截断、崩溃同步写入、导出顺序与保护范围。
- 验证：`scripts/verify.ps1` 通过（构建 0 警告 0 错误、`--selftest` 全绿）；隔离 AppRoot 的 UIA/Win32 回归探针通过跨重启唯一 RunId、
  凭据参数值不泄露、同 RunId 分段递增、运行中与停止后的全分段导出、防覆盖、`[done]` 收尾和退出 flush。

---

## 2026-11-27 — 新增可配置、默认全关日志体系

- 新增 [`modules/logging.md`](modules/logging.md) 作为单一事实源：引擎 / 软件 / 崩溃三类日志独立开关、默认全关；
  设置写入 `runtime-overrides.json` 的「日志」节点，`config.json` 保持只读，UI 实时日志不依赖磁盘 sink。
- 记录当前工作树的 `logs/engine/yyyy/MM`、`logs/software/yyyy/MM`、`logs/software/crash/yyyy/MM` 路径，
  引擎 RunId 分段、大小/天数/总量/文件数保留、旧根文件不迁移但纳入清理，以及故障熔断和健康提示。
- 记录「日志设置…」的三类开关/参数/恢复默认、运行中开关切换（关闭结束当前分段，开启新建同 RunId 分段）、
  当前 RunId 全分段导出与 UI 仅回退；软件审计限定关键事件并禁止 prompt、模型输出、密钥、完整环境变量、秒级指标和普通点击。
- 同步更新 [`README.md`](README.md)、[`architecture.md`](architecture.md)、[`reference/config.md`](reference/config.md)、
  [`modules/launch.md`](modules/launch.md)、[`ui/main-form.md`](ui/main-form.md)、[`decisions.md`](decisions.md) 与
  [`plan/manual-check.md`](plan/manual-check.md)，移除旧“单文件、根目录、最近 10 个、导出 UI 缓冲”的描述。
- 验证：`scripts/verify.ps1` 通过（构建 0 警告 0 错误、`--selftest` 全绿）；隔离 AppRoot 的
  UIA/Win32 探针通过默认全关、三开关持久化、软件即时写入、CPU 引擎启停、运行中关开与数值参数分段、
  `[done]` / `engine.exited`、当前 RunId 全分段导出和退出 flush。

---

## 2026-11-27 — 托盘补回独立监控入口与模型启停

- 来源：用户要求「托盘里需要有一个打开监控页面的按钮，点击后仅打开监控页面的独立窗，托盘还需要模型启动关闭的按钮」。
- `TrayIconService` 在原有「显示主窗口 / 退出」之间插入「打开性能监控」和动态「启动模型 / 停止模型」；
  `MainViewModel.RefreshCanExecute()` 通过 `TrayCommandStateChanged` 同步 `CanStart` / `CanStop`，
  未选好引擎+模型时启动项灰置，启动后切换为停止项。
- App 只把托盘动作转给现有 `OpenMonitorWindowCommand` / `StartCommand` / `StopCommand`：
  打开监控不恢复主窗、不切主窗页面，启停继续走主窗同一套校验、端口检查与停止链；不恢复历史 WinForms 的
  网页对话、日志目录、config 菜单或原生气泡。
- 验证：构建 0 警告 0 错误、`--selftest` 通过；Medium 完整性隔离副本用 UIA + Win32 验证真实托盘菜单顺序、
  隐藏主窗时独立监控仍可见且 `Owner=0`、CPU 引擎实际启停、无模型禁用和托盘退出；探针清理后无 App/引擎进程残留。

---

## 2026-11-26 — 修侧栏收起态按钮溢出

- 现象：收起导航栏（52 DIP）后，四个页签按钮仍按展开态 76×60 布局，右侧溢出到内容区、左侧被窗口边缘切掉。
- 原因：Avalonia 的样式按**声明顺序**生效、不按选择器特异性；`Border.rail.collapsed arc|Button.rail-tab` 写在基础 `arc|Button.rail-tab` 之前，后者的 `Width`/`Height` 覆盖了收起值。
- 修法：把收起态覆盖块移到基础规则之后（40×44），并给收起栏加 `ClipToBounds` 兜底；展开态 76×60 不变。

---

## 2026-11-26 — 监控页版式对齐主窗（风格统一 + 页头承接模型身份）

- **为什么改**：监控页自建了一套视觉体系 —— VM 里硬编码一套 GitHub 深色调色板（`0x3fb950` 等），
  面板本地把 `section-title` 压成 12px（全局 15）、`metric-value` 抬到 22px（全局 20），
  一页出现四种卡片体例与四个字号档；布局上模型与上下文被塞进 12px 页脚，硬件却占满首屏。
- **颜色单一入口**：新增 `LlmLauncher.App/Theme/Palette.cs`，`Program.cs` 用它注册 Arc token，
  `MonitorViewModel` 也从它取色（`Green`/`Red`/`Warn`/`TextColor`/`DimColor`/`InfoColor`），页面里不再出现 RGB。
- **样式上提**：`Border.status-pill`（含 `.running/.starting/.failed`）、`TextBlock.eyebrow`、`Border.metric-cell`、
  `TextBlock.metric-label` 从 `MainView.axaml` 的本地样式移入 `Styles/Foundation.axaml`，两页共用一份。
- **面板重排**（`MonitorPanel.axaml`）：删掉本地字号覆盖与「服务运行中」状态带；根节点改成
  `Grid Auto,*` —— 第 0 行是只属于独立壳的「置顶 / 清峰值 / 复位」，第 1 行是唯一 `ScrollViewer`，
  内容为「主读数四格（`1.5*,*,*,*`，分隔由 `metric-cell` 自带）/ 硬件 `TilePanel` / 紧凑带 7 格 / 页脚」。
  上下文不再占格，PCIe 从页脚移进紧凑带；紧凑带取值允许折两行；AutomationId 只留在数值上。
- **页头接手模型身份**（`MainView.axaml`）：eyebrow「性能监控」+ 模型名大标题 + 摘要行
  （引擎 · 格式 · 档位 · 上下文 used / max）+ 会话状态药丸 + 独立窗口按钮。`max_context` 缺失但有
  `/metrics` 的 `kv_cache_tokens` 时摘要退化成 `KV x.xK tok`（此前上下文格恒 `—`）。
- **没有会话也有身份**：`MonitorViewModel` 新增可选 `previewPlan`，`MainViewModel.EnsureMonitorVm` 传
  `BuildCurrentPlan()`，页头显示准备页当前选中的引擎与模型，而不是只剩「性能监控」四个字。
- **列数阶梯补 3 列**：`MonitorPanel.axaml.cs:ApplyLayout` 改为按 `MinCellSize × 列数 + Spacing` 推导阈值，
  默认窗（内容宽 916）不再贴着 4 列阈值抖动。
- **验证**：`dotnet build LlmLauncher.slnx` 0 警告 0 错误；`--selftest` 通过；UIA + 窗口抓图确认
  主窗监控页无工具按钮、独立壳有；两页标题/字号/分隔体例一致。

## 2026-11-26 — 监控工具按钮只在独立壳显示（adea01b）

- **改动**：`MonitorPanel.axaml` 把「置顶 / 清峰值 / 复位」包进 `x:Name="WindowActions"` 且默认 `IsVisible="False"`；新增 `MonitorPanel.ShowWindowActionsProperty`（`StyledProperty<bool>`），`OnPropertyChanged` 里同步这组按钮的可见性；`MonitorWindow.axaml` 的 `<views:MonitorPanel ShowWindowActions="True" />` 打开。
- **理由**：嵌在主窗时没有「本窗口」可置顶或复位，三个按钮纯属噪声；峰值清零对两种宿主都有意义，但按用户要求一并收到独立壳。
- **验证**：`dotnet build LlmLauncher.slnx` 0 警告 0 错误；截图确认主窗监控页无这三个按钮、独立壳内仍在（`C:/Temp/mon-embed.png`）。

## 2026-11-26 — 导航栏通高，顶到窗口最上方（2b7c42e）

- **结构**：外层 `Grid ColumnDefinitions="Auto,*" RowDefinitions="64,*,30"`；导航栏 `RowSpan=3` 跨满三行，命令头 / 内容 / 状态栏移到 `Grid.Column="1"`。内容区的两列改回单列，四个页面根去掉 `Grid.Column="1"`；`EnvDialog` 改 `ColumnSpan=2 RowSpan=3`。
- **调研依据**：[VS Code 活动栏](https://code.visualstudio.com/api/ux-guidelines/activity-bar)、JetBrains 工具窗条都是「通高竖条 + 主区自带标题行」；[Marigold App Frame](https://github.com/marigold-ui/marigold/blob/main/docs/content/patterns/layout/app-frame/index.mdx) 则是另一种常见形态（顶栏通宽、栏在顶栏之下）。本项目取前者，因为它让导航栏的四档从窗口顶部一路到底，视觉上是一条独立轨道。
- **验证**：`dotnet build LlmLauncher.slnx` 0 警告 0 错误；截图确认栏从标题栏下方一直到底、命令头与状态栏都从栏右侧开始（`C:/Temp/rail-prepare.png`）。
- **文档**：`docs/ui/main-form.md`（两列通高结构）、`docs/plan/ui-redesign.md`（修订记录）、`aux-forms` / `bench` / `monitor` 校对行。

## 2026-11-26 — 导航栏移到左侧并支持收起（e71a00e）

- **位置**：内容区 `Grid ColumnDefinitions="Auto,*"`，88 DIP 导航栏移到最左，右侧 1 DIP 描边；四个页面根各自 `Grid.Column="1"`。
- **收起**：栏顶 34 DIP 按钮（`PanelLeftClose` ↔ `PanelLeftOpen`，`MainViewModel.cs:ToggleRailCommand` → `IsRailExpanded`）。`Border.rail.collapsed` 把栏宽 88 → 52、`rail-tab` 按钮 76×60 → 40×44，并隐藏 `TextBlock.rail-label`；`MainView.axaml.cs:UpdateModeMeta` 让栏底「保存上次配置 / 端点」跟随收起与窄窗一起隐藏。状态只在内存里，默认展开，不写 `ui-state`。
- **踩坑**：收起态最初只靠样式隐藏 `ModeMeta` 无效——代码后置在窄窗判断里写了 `ModeMeta.IsVisible` 这个本地值，样式被本地值压掉；改为把 `IsRailExpanded` 并进 `UpdateModeMeta` 并订阅 `PropertyChanged`。另外 `arc:Button` 的内容只能有一个子元素，收起图标必须放进 `Grid`。
- **验证**：`dotnet build LlmLauncher.slnx` 0 警告 0 错误；UIA 点「收起侧栏」实测栏宽收窄、文字与端点消失，再点回展开（截图 `C:/Temp/rail-collapsed.png`、`C:/Temp/rail-expanded.png`）。
- **文档**：`docs/ui/main-form.md`（左侧栏 + 收起契约）、`docs/ui/aux-forms.md`、`docs/modules/bench.md`、`docs/modules/monitor.md`、`docs/plan/ui-redesign.md`（修订记录 / 控件表 / §7）、`docs/plan/bench-monitor-embed.md`。

## 2026-11-26 — 页签切换改为右侧竖向导航栏（1932884）

- **形态**：顶部水平模式条删除，内容区改为 `Grid ColumnDefinitions="*,Auto"`；右列 88 DIP 竖向窄栏，四档（准备 / 运行 / 测速 / 监控）各一个 `arc:Button Classes="rail-tab"`（76×60，18 DIP 图标 + 11 DIP 文字），`Classes.active` 绑 `IsPrepareView` / `IsRunView` / `IsBenchView` / `IsMonitorView`，激活态用 `AccentSubtle` 底 + `AccentStrong` 字与图标。栏底 `ModeMeta` 竖排「保存上次配置」与端点。
- **命令**：新增 `MainViewModel.cs:SwitchModeCommand`（带参数 `prepare|run|bench|monitor`），四个按钮共用一条；`MainViewMode` setter 的原有语义（EnsureBenchVm / 监控 AttachView·DetachView）不变。
- **为什么不用 `SegmentedControl`**：Arc 无 NavigationRail，段控只有水平排布；竖排按钮可直接复用主题、给每档独立 UIA 名称，也不必为垂直 TabStrip 另写模板。
- **行号结构**：外层 `Grid RowDefinitions="64,*,30"`（原 `64,52,*,30`），状态栏 `Grid.Row` 2、`EnvDialog` `RowSpan` 3。
- **可读性**：Arc 按钮的 Foreground 跟变体走，深底上竖排小字会压成近黑；`rail-tab` 对 `TextBlock` 与 `lucide|LucideIcon` 显式设 `TextSecondary`，激活档改 `AccentStrong`。
- **验证**：`dotnet build LlmLauncher.slnx` 0 警告 0 错误；UIA 实测四档按钮点击切换正常（运行页 / 测速页截图 `C:/Temp/rail-run.png`、`C:/Temp/rail-bench.png`），激活态跟随。
- **文档**：`docs/ui/main-form.md`（四段结构 + 右侧栏契约 + 排查 2 行）、`docs/ui/aux-forms.md`、`docs/modules/bench.md`、`docs/modules/monitor.md`、`docs/plan/ui-redesign.md`（修订记录与 §4.1/§7 规格）、`docs/plan/bench-monitor-embed.md`（后续修订）。

## 2026-11-26 — 测速页无会话也显示完整面板（7bc3ab9）

- **预览 VM**：`MainViewModel.cs:EnsureBenchVm` 在原「有会话才建」之外增加预览分支——没有运行会话时用 `BuildCurrentPlan()`（准备页「启动命令」预览的同一份计划）配 `RunId = 0` 建 `BenchViewModel`；复用判据改为 `BenchViewModel.PlanKey`（`RunId|启动指纹`），换会话或换模型都会重建。
- **禁用而非隐藏**：`BenchViewModel.cs:CanStart` 增加 `_runId > 0`，`CanStartRun` 增加 `_runId <= 0` 守卫；`BenchPanel.axaml` 的「开始测速」由 `IsVisible` 改 `IsEnabled`（预览态仍显示，点了无效）。页脚 `RunInfoText` 预览态显示「未启动 · 引擎 · 模型」。
- **页面兜底**：`MainView.axaml` 的测速页兜底文案改为「先在「准备」页选择引擎与模型」，只在连引擎/模型都没选时出现。
- **会话切换**：`OnRunChanged` 换 `RunId` 时释放旧 VM，若测速页正开着立即重建（新会话 → 真实 VM，会话结束 → 预览 VM）。
- **验证**：`dotnet build LlmLauncher.slnx` 0 警告 0 错误；`--selftest` 全通过；启动后点「测速」实测面板完整、UIA 读到「开始测速」`IsEnabled=False`、页脚「未启动 · Basalt 0.5.5 · Qwen3.8-FN-UD-IQ3_XXS」。

## 2026-11-26 — 入口去重与页签解锁（7e4ba7d）

- **入口只留模式条**：命令头「性能监控 / 测速」、紧凑会话条两个图标按钮、会话侧栏「性能监控 / 测速基准」共 6 处入口与模式条重复，已全部删除；监控与测速只从模式条进入。紧凑会话条列定义改为 `*,Auto`，响应式收缩逻辑只保留「网页对话」。
- **四档随时可进**：`MainViewMode` setter 去掉「运行需已有会话」「测速需 `CanOpenBench`」两个前置 `return`；删 `CanSwitchToRun` 与 `ShowBenchPageCommand` / `ShowMonitorPageCommand`（XAML 已无引用）；`UpdateRunState` 不再把测速档自动踢回准备页。
- **测速页空态**：无运行会话时 `BenchVm` 为 `null`，页面显示「还没有可测的会话」；「开始测速」仍由 `CanOpenBench` 把关。`BenchPanel.IsVisible` 另包一层 `Grid`——与 `DataContext` 同元素会按 `BenchVm` 解析而恒真。
- **验证**：`dotnet build LlmLauncher.slnx` 0 警告 0 错误（bin 被旧实例占用时用 `-p:BaseOutputPath=C:/Temp/llm-verify/` 旁路）；`--selftest` 全部通过。

## 2026-11-26 — 测速 / 性能监控并入主窗实施（EM-01..04，857af13）

- **形态**：主窗模式条从准备/运行两档扩为四档（准备 / 运行 / 测速 / 监控）；测速与性能监控成为主窗内的一级页，不再各弹独立窗。
- **面板化**：`BenchView.axaml(.cs)` → `Views/BenchPanel.axaml(.cs)`（UserControl，只留 Table 选中同步，`SizeChanged` 窄窗补丁已在此前删除）；`MonitorView.axaml(.cs)` → `Views/MonitorPanel.axaml(.cs)`（硬件瓷砖 4/2/1 列排版搬进面板）；新增 `Views/MonitorWindow.axaml(.cs)` 作为**可选独立壳**，内含同一个 `MonitorPanel`，只负责 `TitleBar`、置顶、复位与几何持久化。git 识别为 rename（BenchPanel 97% / MonitorPanel 95%）。
- **VM 所有权上移**：`MainViewModel` 持有 `BenchVm` / `MonitorVm`；`EnsureBenchVm()` 按 `RunId` 懒建、换会话直接 `Dispose` 旧实例；`EnsureMonitorVm()` 单实例（`SystemSampler` 与 LHM 探针全进程仍只有一份）。
- **采样可见性驱动**：`MonitorViewModel` 构造不再 `Timer.Start()`，新增 `AttachView` / `DetachView` 引用计数——第一个附着者才 `Refresh()` 并起 1 秒表，最后一个离开就停表；独立壳 ctor `AttachView()`、`Closed` `DetachView()`。
- **关闭确认两条路径**：主窗 `Closing` 与 `StopAsync` 之前都先 `ConfirmBenchCloseAsync()`（测速在跑才问），取消则既不退出也不停止；`BenchViewModel` 删除 `CloseForRecreate` / `CloseRequested` / `MarkClosing`，`ConfirmCloseAsync` 只保留运行中确认。
- **接线**：三处入口（命令头、会话快栏、会话侧栏）命令改为 `ShowBenchPageCommand` / `ShowMonitorPageCommand`；监控页头新增「独立窗口」（`OpenMonitorWindowCommand`，壳已开只 `Activate`）。`MainViewMode` 增 `bench` / `monitor` 取值与 `IsBenchView` / `IsMonitorView`；`UpdateRunState` 在测速档失去 `CanOpenBench` 时自动回准备页。
- **文档**：`docs/ui/aux-forms.md`（改述为测速页/监控页/可选壳、4 参监控 VM 构造、可见性驱动）、`docs/ui/main-form.md`（四档模式条、§5.3/5.4 改写、托盘「性能监控」切页）、`docs/modules/bench.md` 与 `docs/modules/monitor.md`（页面化与采样可见性）、`docs/plan/ui-redesign.md` 留修订记录、`docs/plan/bench-monitor-embed.md` 标已实施、`docs/architecture.md` / `docs/README.md` 索引同步。
- **验证**：`dotnet build LlmLauncher.slnx` 0 警告 0 错误；`--selftest` 全通过（含测速统计与历史 CSV、输出 Hub 与运行会话断言）。真实 GUI 未跑（本机 computer use 关闭）。

## 2026-11-26 — 测速 / 性能监控并入主窗方案（EM-01..05，待实施）

- **目标**：测速与性能监控从独立窗改为主窗一级视图（模式条四档：准备/运行/测速/监控）；监控保留「独立窗口」按钮，复用同一份 VM。
- **调研结论**：VM 生命周期现以窗为单位（窗口 Closed 即 Dispose），监控 VM 构造即开 1 秒采样、LHM `Computer` 进程级共享 —— 并入主窗前必须把所有权上移到 `MainViewModel` 并改可见性驱动采样。
- **采定 A 方案**：模式条扩档 + 页内嵌完整面板；否掉运行页 Tabs（抢日志宽高）、Drawer（宽度装不下 8 列表）、真 Dock（成本高收益低）。
- **同步改动清单**：BenchView→BenchPanel、MonitorView→MonitorPanel+独立窗壳、关闭确认迁到主窗 Closing 与 StopAsync 两条路径、`docs/plan/ui-redesign.md` 冻结基线需留修订记录。
- 方案文档 `docs/plan/bench-monitor-embed.md`；本轮仅出方案，未改代码。

## 2026-11-26 — 测速窗 UI 重排（头条数字 + 通栏曲线）

- **头条数字**：结果面板顶部三格——本轮最佳 decode 中位、最低首字中位、场景数；每行结果到达时增量更新，失败/取消行不计，开跑清零。
- **通栏曲线**：去掉右侧 300 DIP 曲线栏，曲线改到结果表下方通栏（`PlotHeight=150`）。表格可用宽从 ≈786 DIP 增到整窗宽，8 列不再被裁；同时删掉手写的窄窗布局分支（`BenchView.axaml.cs` 不再有 `SizeChanged` / `Grid.SetRow` 补丁），宽窄窗同一顺序纵向堆叠。
- **结果区高度固定 300 DIP**：表格在面板内自己滚；高级选项展开或窗口很矮时由结果/曲线/日志整块纵向滚动，不会把结果表挤成零高（首版去掉外层滚动后实测被挤压，已按此修正）。
- **语义修正**：页脚左改 `RunInfoText`（会话/引擎/模型）、右放档位耗时提示（补上契约要求的第二处），删掉恒为真的「运行指纹已锁定」；详情条常显；曲线标题只留场景，长解释移到 Tooltip；空态文案改绑 `EmptyMessageText`。
- **可访问性与字号**：图标按钮补 `AutomationProperties.Name` + Tooltip，状态文本加 `LiveSetting=Polite`；标签/正文从 10 DIP 抬到 11-13 DIP，间距收敛到 4/6/8/12。

## 2026-11-25 — BO-03 引擎侧 /metrics 第④读数源

- **差分而非累计**：测速窗开跑前探一次 `GET /metrics`，每个场景前后各抓一帧，用
  `tokens_predicted_total / tokens_predicted_seconds_total`（及 `spec_decode_*`）做差分算速率与投机接受率，
  只写进场景备注，**不覆盖** req# 控制台行 / 响应 timings / 客户端估算的既有优先级；同时列出引擎自报的
  `predicted_tokens_seconds` / `prompt_tokens_seconds` 作对照。
- **不可读不报错**：没带 `--metrics`、引擎无该端点或 401 时只在运行日志写一次原因与「把 --metrics 加进启动参数」
  的指引，场景备注不多行；测速窗不改用户启动参数。
- **能力声明**：`MetricsSchema` 增 `Prometheus`（`metrics格式: "prometheus"` 显式 opt-in），监控窗走独立文本解析路径，
  只填瞬时速率与 KV 占用，其余项照旧「—」；`auto` 对 llama_cpp 家族仍为 `none`（fail-closed，不假装有读数）。
- 自检：Prometheus 文本解析（注释/标签/空行/脏行）、计数差分、计数不动返回「无差分」、空响应不抛。

## 2026-11-25 — BO-02a 题集引擎（opt-in 加挂）

- **题集作为第四种语料**：高级选项勾「加挂 12 题小集」才跑（仅标准测/全面测）；三档默认矩阵、档位文案与原三语料不变，
  场景名「题集 <id> 出 N」，矩阵快照多「题集=id@内容短哈希」。
- **内置 12 题**（短×3 / ≤512×3 / 2K×2 / 8K×2 / 长输出×1 / JSON×1）：单遍 + 整体预热一次，`repeat` 控制同一题连问次数。
- **外部覆盖** `<AppRoot>/bench-suite/*.jsonl`：坏行跳过并报「文件名:行号」、字段超上限跳行/夹取、总题数封顶 60，
  一条有效行都没有就回退内置；本批不支持 `filler`/NIAH。
- **指纹**：`suite=id:内容短哈希` 进运行指纹，改题面即不可比；自检补题集加载（坏行行号、上限夹取、内容变哈希变）与指纹断言。

## 2026-11-25 — BO-04/BO-05 长稳 opt-in 与跨行对比

- **长稳（opt-in）**：高级选项新增「跑一段长稳」+ 分钟数（1–30，默认 5），仅标准测/全面测可勾；固定短请求循环，
  每 30s 一窗，末窗/首窗 < 0.9 判掉速并写进备注；场景超时显式抬到「时长 + 120s」（默认 300s 必撞）；
  时长进运行指纹（`long-run`），改时长不混进旧趋势。温/功耗取自监控窗快照，监控窗没开就注明未采
  （测速窗不自己开 LHM，同一个 `Computer` 归 `SystemSampler` 独占）。
- **跨行对比（最小版）**：选中结果时详情多一行「对比上次 ……」，取同引擎/模型/场景的更早最近一次运行，
  逐字段 diff 矩阵快照列并只列不同项；运行指纹不同先写「⚠ 运行指纹不同，不可直接比」；显式运行只会写进旧的 20 列，
  没有矩阵快照时写明「上次行是旧版本」。不新建双趋势视图。
- 自检补上矩阵 diff 字段与「上一条运行查找」断言（矩阵快照列永远是最后列，按列数取尾列）。

## 2026-11-25 — BO-00/BO-01 测速统计扩列与历史 CSV 28 列

- **扩列**：`bench-history.csv` 20→28 列，新增 decode 均值±标准差（样本 n-1）、冷/热标记（首跑冷、不进运行指纹）、ITL 中位/p95、TPOT、E2E 与矩阵快照；主表 13 列不变，详情条补新列读数。
- **迁移与趋势**：20 列旧表头进迁移白名单，原位升级 28 列新头；旧数据行原样保留、仍可参与趋势（新列读数为空）；趋势默认排除冷行。
- **防护与口径**：CSV 文本字段写入前剔除换行，`=` `+` `-` `@` 开头加 `'` 前缀防公式注入；decode 中位偶数轮改取偏低一侧（宁低估不虚标）。

## 2026-11-25 — 测速优化方案评审整合

- **评审**：两线各 3 人（技术：架构/安全/现实校准；产品：需求/UX/实现成本）对方案逐包核查。
- **修订**：MVP 收缩为 BO-00+BO-01（CSV 列清单一次冻结）；补表头迁移、冷/热不进指纹、公式注入防护、长稳超时、/metrics 差分协议、题集指纹与信任边界；BO-05 降最小版、BO-07b 砍、导出降级；题集改 opt-in 并修正题量算术（25/53）。
- **边界**：仍只改文档；实施顺序见方案 §5。

## 2026-11-25 — 测速优化方案调研

- **调研**：三路并行（业界方法论 / 测速题集 / 同类工具对标），验证 llama-bench 口径、llama.cpp server `/metrics` 与 `/slots`、MT-Bench 与长上下文题集可用性。
- **产出**：新增 [`plan/bench-optimization.md`](plan/bench-optimization.md)：12 项差距、BO-00..07 工作包、三级题集规格与落地顺序。
- **边界**：本轮只落方案，未改代码；现行口径仍以 [`modules/bench.md`](modules/bench.md) 为准。

## 2026-11-25 — 架构与资源优化 AO-00..08 完成

- **完成**：基线脚本、退出生命周期、日志单通道、活动运行快照、死代码清理、窗口/通知生命周期、Core 协议复用、监控分配与发布 Profile 已全部落地。
- **结果**：10 万行假引擎日志完整落盘且无 `[日志]` 双投影；运行中退出可清理进程树；托盘隐藏/唤醒和监控开关通过 UIA；目录包 `116.75 MiB`、单文件 `51.63 MiB`、PDB 均为 0。
- **边界**：AO-09 Trim/AOT 保持冻结，未以视觉或动态绑定风险换取实验性包体收益。

## 2026-11-25 — AO-08 发布配置与包体

- **Windows-only**：App 改用 `Avalonia.Win32 + Avalonia.Skia`，启动器使用 `UseWin32().UseSkia().UseHarfBuzz()`，移除 Desktop/X11/macOS provider。
- **发布 Profile**：新增 `win-x64-folder.pubxml` 与 `win-x64-single.pubxml`，固定自包含、单文件、压缩、无 PDB 策略。
- **体积**：目录发布 `116.75 MiB`，单文件 `51.63 MiB`，两者 PDB 均为 0；单文件 selftest 与 UIA 监控开关通过。
- **单文件兼容**：实例 ID 的 fallback 改用 `AppContext.BaseDirectory`，消除 single-file `IL3000` 并保持一机一实例槽位。

## 2026-11-25 — AO-07 监控分配与托盘驻留

- **画刷复用**：新增 `SemanticBrushes`，主窗和测速日志不再逐行创建 `SolidColorBrush`；`MetricBar` 缓存按颜色生成的实色/淡化画刷和 Pen。
- **监控分配**：60 点历史序列去掉中间 `raw` 数组，只保留最终绑定数组。
- **托盘**：主窗隐藏或最小化时暂停日志与指标 UI 定时器；重新显示时置日志 dirty、刷新指标并从 Hub 回放，不销毁视觉树。
- **验证**：构建 0 警告 0 错误，`--selftest` 退出码 0；隔离副本关窗最小化后隐藏 CPU 3 秒约 15.6ms，第二实例唤醒成功且启动按钮可继续操作。

## 2026-11-25 — AO-06 CatalogDirectoryWalker

- **遍历单源**：新增 `CatalogDirectoryWalker`，Engine/Model 共用栈式 DFS、取消、子目录属性读取、重解析点跳过和结构化 issue。
- **边界保持**：配置根仍是信任锚点；显式 exe 路径、格式筛选、排序和业务诊断类别仍归各服务，不把 helper 包装成安全沙箱。
- **验证**：selftest 覆盖递归文件收集和取消传播；构建 0 警告 0 错误，`--selftest` 退出码 0。

## 2026-11-25 — AO-06 BenchHistoryStore

- **CSV 单源**：新增 `BenchHistoryStore`，统一 20 列表头、17/19 列表头原位迁移、UTF-8 BOM、追加、裁剪、引号感知拆分和趋势筛选。
- **调用方收敛**：`BenchmarkRunner` 不再持有 CSV schema/读写实现；`BenchViewModel` 不再硬编码列号或维护 `SplitCsv`。
- **验证**：selftest 覆盖旧 17 列表头迁移且旧行原样保留、未知表头拒绝、20 列趋势过滤和引号 CSV；构建 0 警告 0 错误，`--selftest` 退出码 0。

## 2026-11-25 — AO-06 EngineEndpoint

- **端点**：新增 `EngineEndpoint`，统一声明显示、绑定 host、连接 host、IPv6 方括号、WebUI、`/metrics`、`/v1/models` 和 chat completions URI。
- **迁移**：`LaunchPlan.Endpoint`、主窗端口预检/TCP 就绪、EngineMetrics、BenchmarkService/Runner、BenchViewModel 和网页对话全部使用同一值对象；API key 不进入 endpoint。
- **验证**：selftest 增加通配地址、IPv6、WebUI 路径和非法端口断言；构建 0 警告 0 错误，`--selftest` 退出码 0。

## 2026-11-25 — AO-05 窗口与通知生命周期

- **主视图**：Loaded/Unloaded 改为可重复挂接/解绑，Hide/Show 后自动滚动、下一条错误和响应式布局不会永久失效；配置诊断 Tooltip 改为可通知绑定属性。
- **附属窗**：Show 抛异常时释放已创建 VM；监控窗跨运行复用同一实例，由 `MonitorViewModel` 原地切换，测速窗仍按固定 RunId 失效重建。
- **弹层/通知**：测速窗确认框使用自身窗口 owner；隐藏通知队列和回显都封顶 30 条，避免托盘长期运行时无界增长。
- **验证**：构建 0 警告 0 错误；性能脚本 UIA 开关监控窗通过，引擎/参数档/最近使用/模型控件仍可见。

## 2026-11-25 — AO-04 死代码与基础复用

- **UI 死码**：删除已被 `RadioCards` 替代的 `CardStripPanel`、未绑定 `ParamPreview`/复制复位状态、旧 Popup 列表状态、仅服务旧控件的选择命令和 `CurrentEngineFormat`。
- **附属窗**：删除未绑定的监控置顶命令和测速档位命令；`IsTopMost`、等级选择和最近组合命令保持不变。
- **依赖/声明**：删除 19 个未使用 Lucide 图标、App 中重复的直接 LHM 引用、失效 friend assembly，以及无调用的 DialogService Toast 和 WindowGeometry 屏外 helper。
- **验证**：构建 0 警告 0 错误；`arc:Select`、`RadioCards`、最近组合命令和 Monitoring LHM 路径保持；相关架构/UI/迁移文档同步。

## 2026-11-25 — AO-03 采样与活动运行快照

- **显存预检**：`UpdateRunState` 只执行一次 `ProbeVram`，同一结果同时驱动摘要和告警，消除重复约 0.3 秒的驱动采样。
- **运行快照**：`RunSnapshot` 增加启动时上下文；运行页使用独立 `ActiveContextValue`，网页对话能力与路径也读取当前 `ActiveRun.Plan`，不再混用准备页选择。
- **验证**：构建 0 警告 0 错误，`--selftest` 退出码 0；代码路径确认启动确认、运行摘要和网页入口均使用同一冻结计划。

## 2026-11-25 — AO-02 日志单通道

- **单源**：删除 `LauncherService.LogLine` 兼容事件；`EngineOutputHub` 成为日志唯一事实源，后台行到达只置 dirty flag，由 80ms 定时器批量投影。
- **落盘**：`LogFile` 改为每会话独立的 16384 行有界队列，目录、文件、轮转和写入全部在 worker 执行；UI 线程不再写日志文件。
- **验证**：假引擎连续输出 10 万行，文件保留首行、尾行和 `[done]`，顺序完整，无 `[日志]` 双份，无 dropped；运行中退出后进程树全部结束。构建 0 警告 0 错误，`--selftest` 退出码 0。

## 2026-11-25 — AO-01 退出生命周期

- **退出**：主窗退出改为异步停止引擎，窗口关闭异常不再跳过服务清理；只有显式 Shutdown 后才结束进程。
- **释放**：`MainViewModel` 增加幂等异步释放链，停止失败会记录到文件日志并做一次进程树兜底；刷新扫描 CTS 由各自调用方释放。
- **验证**：隔离假引擎运行中退出，启动器、`cmd.exe` 引擎及其 `ping` 子进程全部结束；日志包含 `[done]` 尾行。构建 0 警告 0 错误。

## 2026-11-25 — AO-00 性能基线脚本

- **脚本**：新增 `tools/perf-smoke.ps1`，复制 Release 目录到独立临时位置，通过 UIA 打开/关闭监控窗，记录工作集、私有内存、句柄、线程和系统归一化 CPU。
- **安全**：不启动源目录，不读取或覆盖正式状态文件；退出时校验 PID、路径和启动时间后清理进程树与临时目录。
- **验证**：Windows PowerShell 5.1 语法通过；实测 `Cycles=1` 完成主窗、监控开/关三次采样；UIA 检测与临时目录清理正常。

## 2026-11-25 — 架构与资源优化方案

- **审查**：并行复核架构分层、内存生命周期、UI 复用和发布依赖；确认 App/Core 边界可保留，主要问题为退出未停止服务、日志双通道、重复显存采样、逐行画刷、附属窗异常路径和发布参数未固化。
- **文档**：新增 `docs/plan/architecture-optimization.md`，记录当前体积/内存基线、不可合并边界、AO-00..09 工作包、执行顺序和验收矩阵。
- **预期**：代码复用主要改善可维护性与分配压力；Windows-only 发布资产预计让单文件缩小约 0.5 至 1.0 MiB，不承诺无证据的大幅内存下降。
- **状态**：本轮只落方案，未修改应用源码或配置，未实施任何 AO 工作包。

## 2026-11-25 — 移除日志查找

- **UI**：删除日志工具条中的“查找日志”输入框和搜索图标，工具条只保留等级过滤、跟随、清空和下一条错误。
- **快捷键/代码**：删除 `Ctrl+F`、`F3` 键绑定，以及 `FocusLogFindCommand`、`FindNextLogCommand`、对应 View 事件和遍历查找逻辑。
- **保留**：日志等级过滤、跟随末尾、清空、下一条错误、80ms 批量刷新和 2000 行上限不变。
- **验证**：`rg` 确认 App 中不再残留日志查找符号；运行页 UIA 不再出现查找框，跟随按钮仍可在“暂停跟随/跟随日志末尾”间切换。`dotnet build LlmLauncher.slnx` 0 错误 0 警告。

## 2026-11-25 — 日志跟随改为单按钮

- **日志工具条**：移除 Arc `Switch` + 独立箭头图标的组合，改成单个 32 DIP Arc 图标按钮；开启时绿色浅底，名称/Tooltip 为“暂停跟随”，关闭时为“跟随日志末尾”。
- **搜索保留**：日志输入框、Ctrl+F 聚焦、F3 下一条和 Enter 查找逻辑不变。
- **验证**：UIA 实测按钮初始为“暂停跟随”，点击后变为“跟随日志末尾”，视觉树中不再存在 Switch；截图确认单按钮状态和日志行距正常。`dotnet build LlmLauncher.slnx` 0 错误 0 警告。

## 2026-11-25 — 压缩模型卡并移除推荐标记

- **模型卡**：`RadioCards` 最小显示宽度从 300 调整到 240 DIP，卡片内边距 12→9，内容最小高度 126→84，间距 6→4；单卡实测约 `192×83 DIP`。
- **推荐标记**：移除 `ModelCard.Recommended`、构建分支和卡片徽章，第一张模型不再自动显示“★ 推荐”。
- **验证**：真实配置启动后 UIA 选中 `Qwen3.8-FN-UD-IQ3_XXS`，全窗口文本中“推荐”匹配数为 0；`dotnet build LlmLauncher.slnx` 0 错误 0 警告。

## 2026-11-25 — 收紧日志行距并补齐网页/配置文件入口

- **日志**：正文保持 13 DIP，行高从 19 DIP 调到 17 DIP；过滤、查找、跟随、错误跳转和 2000 行上限不变。
- **网页对话**：命令头增加常驻“网页对话”按钮，运行中且会话具备 WebUI endpoint 时启用；窄窗收成 Globe 图标，会话侧栏入口继续保留。
- **配置文件**：准备摘要、运行会话侧栏和“更多”菜单都提供“打开配置文件”，打开 AppRoot 下只读 `config.json`；缺失时给出模板修复提示，不修改配置。
- **验证**：UIA 实读准备页 `WebAction` 禁用态、`打开配置文件` 可点；受控短进程后 `WebAction=True`；运行页和侧栏入口同时存在；截图确认日志行距收紧且两个入口可见。`dotnet build LlmLauncher.slnx` 0 错误 0 警告。

## 2026-11-25 — 修复测速表格截断并提升运行日志字号

- **测速结果**：减少主表列数并扩大数值列；场景/备注支持两行和 Tooltip，输入、输出、首字延迟等不再显示为 `1…`、`8,7…`。prefill、Best、P95、投机与 cache 移到选中行完整指标。
- **测速标题**：窗口标题改用模型文件名，不再重复显示冗长的相对路径。
- **运行日志**：正文从 11 DIP 提升到 13 DIP，行高 19 DIP；日志过滤、查找、跟随、错误跳转和 2000 行上限不变。
- **验证**：用三行同构结果完成 `PrintWindow + UIA` 对比，`1,024 / 1,000 / 968 / 8,754 / 9,042` 等完整可见；受控短进程运行页确认 13 DIP 日志可读；临时 UI 夹具已移除。`dotnet build LlmLauncher.slnx` 0 错误 0 警告，`--selftest` 退出码 0；`config.json` SHA256 保持原值。

## 2026-11-25 — UI 重构 UR-07：最终回归与交付

- **统一主操作**：`Styles/Foundation.axaml` 覆盖 Arc `Button Variant=Primary` 的主色，主窗、测速窗、确认框和环境变量弹层现在都使用绿色 Primary + 深色前景；不再逐个页面临时改色。
- **响应式**：实测主窗准备/运行页在 `1360` 与最小 `860` DIP 无水平裁切；测速窗在 `960` DIP 单列堆叠；监控窗在 `760` DIP 两列并滚动。命令行头在窄窗收成图标按钮并保留 Tooltip/UIA 名称。
- **可访问性/UIA**：模型 `RadioCards` 以 `RadioButton` 暴露名称、选中与焦点；日志“下一条错误”移动真实选区；测速 `SegmentedControl` 可切换快测/全面测并正确启停高级选项；所有图标按钮均有名称与 Tooltip。
- **验证**：`dotnet build LlmLauncher.slnx` 0 错误 0 警告；`--selftest` 退出码 0；受控短进程完成启动→日志→错误跳转→停止；确认框、环境变量内联错误、测速高级项与开始/停止状态通过；`PrintWindow(hwnd,hdc,2)` + UIA 完成主窗、运行页、监控、测速和对话框核对。当前显示缩放为 125%；150% 仍需在目标显示器手工复测。
- **只读配置**：测试使用的临时 `config.json` 已恢复，SHA256 回到原值 `C9701F98…D05F1`。

## 2026-11-24 — UI 重构 UR-06：环境变量与确认框

- **环境变量**：`EnvDialog` 使用 Arc `Dialog` + `Textarea` + 内联 `Alert`；格式错误不关闭、输入框标红，修正后自动清除提示。
- **确认框**：启动确认使用可滚动 `Textarea` 展示完整命令，显存预检继续用 Warning/Success `Alert`；端口冲突和关窗三选项保持原语义。
- **动作**：取消/确认/危险动作继续映射 Secondary/Primary/Danger；owner、取消返回 `null`、保存返回字典和写盘链路不变。
- **验证**：`78e84e6`；build 0 错误 0 警告；UIA 打开环境变量弹层，输入坏行后保存仍保持打开且显示“格式有误”；取消后关闭；启动确认框读到启动命令、显存预检和取消/启动按钮；`config.json` SHA256 前后未变。

## 2026-11-24 — UI 重构 UR-04：性能监控操作台

- **窗口**：监控窗改为 `ArcWindow` + `TitleBar`，保留非模态、单实例、置顶、清峰值、复位位置和几何记忆。
- **信息层级**：模型状态、decode、prefill、draft 四个主读数置顶；硬件占用进入 `TilePanel Columns=0 MinCellSize=220` 自适应瓷砖；温度/功耗/磁盘/PCIe/存活时间放进紧凑次级区。
- **语义保持**：传感器缺失继续显示 `—`，`MetricBar` 继续使用 `double?[]` 缺值断线；LHM `Computer` 生命周期未改。
- **验证**：`02caed3`；build 0 错误 0 警告，`--selftest` 通过；Medium 副本无引擎可打开，UIA 读到 `tile-00`..`tile-15` 全部稳定标识与真实文本，默认宽度四列显示。

## 2026-11-24 — UI 重构 UR-05：测速操作台

- **窗口**：`BenchView` 改为 `ArcWindow` + `TitleBar`；三级档位改用 Arc `SegmentedControl`，开始/停止/历史 CSV/趋势保持原命令与失效语义。
- **选项**：基础语料、长度阶梯、轮数和超时字段常显；专项、复用、换页、并发和自定义语料进入“高级选项”`Accordion`，所有旧选项可达。
- **结果区**：主表保留场景、题面、输出、并发、轮数、首字、Prefill、Decode、备注；选中行后在底部显示 Best/P95/投机/cache 完整指标。
- **布局**：结果与曲线同屏，执行日志折叠；窄窗按结果→曲线→日志单列排列并允许滚动。
- **验证**：受控短进程打开测速窗；UIA 读到三级档位、基础/高级选项、历史 CSV、开始按钮和真实提示文案；快测切档后标准选项禁用，全面测恢复复用/换页/并发；开始与停止按钮状态互切；`dotnet build LlmLauncher.slnx --no-restore` 0 错误 0 警告。

## 2026-11-24 — UI 重构 UR-03：运行日志工作区

- **运行页**：新增会话快照头、六项字符串指标、日志主面板和右侧会话工具；运行中准备页控件只读，确认启动后自动切到运行页，停止后保留本次日志。
- **日志工具**：等级过滤改用 Arc `SegmentedControl`，跟随改用 Arc `Switch`；保留 Ctrl+F、F3、清空、自动暂停和 2000 行上限。新增“下一条错误”选区跳转和警告/错误计数。
- **响应式**：小于 980 DIP 时会话侧栏折叠为日志上方紧凑工具条，日志仍占主空间；监控、测速、网页对话保持真实可用性。
- **验证**：用受控短进程完成真实启动→运行→停止；UIA 读到运行中、六指标、端点和 `1 警告 · 1 错误`；“下一条错误”选中真实错误行；只读准备页、确认框、清空/空态和停止后会话保留均通过；`dotnet build LlmLauncher.slnx --no-restore` 0 错误 0 警告。测试后 `config.json` SHA256 已恢复为原值。

## 2026-11-24 — UI 重构 UR-02：准备页与启动摘要

- **准备页**：切换为引擎 `Select`、参数档 `Select`、最近使用 `Select`、模型 `RadioCards` 和最近组合条；模型以稳定相对键绑定，方向键、单选语义与 UIA 选中项由 Arc 控件提供。
- **启动摘要**：显示真实端点、参数来源、环境变量数、显存余量、风险 `Alert`、折叠启动命令和环境/参数动作；复制内容与 `LaunchPlan.DisplayCommand` 逐字一致。
- **默认选择**：没有有效 `ui-state.json` 时自动选首个可用引擎和模型，避免首次打开停在空状态。
- **响应式**：准备页在 980 DIP 以下改为摘要下移；1180 DIP 以下把监控/测速入口收成图标按钮；字段换行且不产生水平裁切。
- **验证**：UIA 实读引擎/模型/1 个匹配项/显存风险/启动按钮；`RadioCards` 暴露 `RadioButton` 选中项并取得键盘焦点；启动确认框保留端口与显存预检；复制命令与折叠区命令均为 647 字符且完全一致；`dotnet build LlmLauncher.slnx --no-restore` 0 错误 0 警告。

## 2026-11-24 — UI 重构 UR-01：Arc 窗口壳与视觉底座

- **壳层**：主窗改 `ArcWindow` + `TitleBar`，接入 Arc 系统 caption buttons、拖拽、最大化/还原与 Snap Layouts；保留关闭到托盘和几何记忆。
- **视觉 token**：`Program.cs:Palette` 校准为已确认截图的操作台深色、绿色主色、蓝色图表辅助色与语义状态浅底；XAML 新样式只引用 Arc 语义 token。
- **共享样式**：新增 `Styles/Foundation.axaml`，统一页面标题、区块标题、正文、元信息、数值、面板与分区分隔线。
- **尺寸**：主窗默认 `1360×860`、最小 `860×700`；已有用户几何优先恢复。
- **验证**：标题栏 UIA 读到本地大模型启动器、引擎/模型上下文以及 Minimize/Maximize/Close；最大化与还原可用；`dotnet build LlmLauncher.slnx --no-restore` 0 错误 0 警告（关闭 Avalonia 遥测写入）。

## 2026-11-24 — UI 重构方案定稿（UR-00）

- **视觉基线**：确认深色 Arc 操作台、准备/运行双视图、自适应模型卡、启动摘要、运行日志、独立监控与测速窗；四张基准图入库 `docs/assets/ui-redesign-*.png`。
- **方案**：新增 [`plan/ui-redesign.md`](plan/ui-redesign.md)，固定主窗五段结构、组件映射、交互状态、响应式阈值、可访问性规则、UR-00..07 工作包和验收矩阵。
- **边界**：Core、启动/停止、`RunId`、日志、测速、传感器和配置只读语义不变；保留独立非模态监控/测速窗；不新增依赖。
- **索引**：`docs/README.md` 与 `AGENTS.md` 加入方案入口及实施状态。
- **验证**：HTML 预览构建通过、Sites 测试 4/4、控制台无错误；1024px 与 860px 布局检查通过；`dotnet build LlmLauncher.slnx` 0 错误 0 警告；`--selftest` 通过；R1/R3/R5、CHECK2 与本地链接检查通过。

## 2026-11-24 — AV-10 收尾：文档全量同步，UI 迁移完成（0ff68eb / 86a255e）

- **文档**：索引 / 架构 / 模块 / UI / 参考 / 决策 / 计划全部同步到 Avalonia 12.1.6 + Arc 1.3.0 现状；冻结历史页（`review-2026-10-30.md`、`history/tests-and-order.md`）保留原样，架构重构历史页仅加免责声明。
- **视觉**：修配置摘要「参数来源」行截断（`ParamBox` 高度 88 → 120），Medium 副本 UIA 实读确认 `参数文件:` 与 `档位:` 两行完整。
- **验证**：`dotnet build LlmLauncher.slnx` 0 错误 0 警告、`--selftest` 退出码 0；收窄 CHECK2 bad=0、R3/R5 bad=0、AGENTS.md 71 行；A/B 视觉与 16 色对照证据在 `C:\Temp\av09ab`（仓库外）。
- **结论**：AV-00..10 全部完成，旧 WinForms UI 已物理删除，Avalonia 成为唯一 UI。

## 2026-11-24 — AV-09 A/B 切换：Avalonia 成为唯一 UI（8078752 / 88a720d）

- **A/B 取证**：物理删旧 exe 前，在 `C:\Temp\av09ab` 用 `PrintWindow(hwnd,hdc,2)` + UIAutomation 对照两版启动页/测速/监控/托盘/EnvDialog/关窗/缺配置诊断/复制命令/通知回显/颜色采样；16 色板一致，差异只在信息架构与控件形态。证据含 `old-start.png`、`app-start.png`、`app-bench.png`、`app-monitor.png`、`app-colors.txt`、`app-tray-states.png` 等（均在仓库外）。测速曲线因无真实引擎仅取到空态与序列声明，未伪造数据点。
- **工程切换**：slnx 迁仓库根 `LlmLauncher.slnx`；删旧 `LlmLauncher/` WinForms 工程（含 `Directory.Build.props`）；`config.json.example` 移至 `LlmLauncher.App/`；真配置 / `ui-state.json` / `bench-history.csv` / `logs/` 迁新 AppRoot；`.gitignore` 同步。
- **验证**：`dotnet build LlmLauncher.slnx` 0 错误 0 警告；`--selftest` 退出码 0；Medium 副本启动 UIA 读回 `EngineTrigger=Basalt 0.5.5`（配置存在 + ui-state 恢复），缺配置诊断与 `runtime-overrides.json` 兼容沿用既有证据。

## 2026-11-23 — AR-07 参数模式防线（67fb364）

- **命令构建**：`LaunchPlanBuilder` 直接按 `Positional/Flag/ConfigFile` 生成模型参数；显式 positional 即使配置了 flag 也不会误加，config 模式忽略任何外部 `.txt` 参数。
- **配置校验**：显式 flag/config 模式缺少模型 flag 时降级 auto 并产生诊断。
- **验证**：build 0 警告 0 错误；`--selftest` 覆盖 positional 覆盖、config 忽略 `.txt` 与 ParamSourceFile 清空。

## 2026-11-23 — AR-09 测速启动指纹（8643b59 + 0d1c7fc + 868a81a + 9b11864）

- **LaunchPlan**：新增参数档、显式引擎版本与 12 位启动指纹；模型元信息在生成指纹时现读，避免替换后沿用旧扫描值。
- **CSV**：历史表头从已知旧布局原位升级到 20 列，追加「参数档」「运行指纹」「读数来源」；旧数据行原样保留，空文件补表头，未知布局拒绝改写。
- **趋势**：只比较完整运行指纹与读数来源；测速级别/轮数/语料/阶梯/并发/复用/换页/reasoning/max_tokens 都进入指纹。
- **可靠性**：写盘失败 250ms 重试一次且不误标已落盘；运行身份改为毫秒时间戳，裁剪按时间排序，避免 Excel 重排误删新批次。
- **验证**：build 0 警告 0 错误；`--selftest` 覆盖指纹稳定性、参数档/测速矩阵变化、17/19 列表头迁移、空文件和未知表头；同进程 UI 探针仍通过。

## 2026-11-23 — AR-07 能力声明拆分（b0f0173 + 5c30ae2）

- **能力对象**：新增冻结 `EngineCapabilities`，`EngineService.Scan` 只构建一次；`LaunchPlan` 携带同一快照。
- **日志**：`LiveGenParser` 按 `None/Llama/NInfer/Strata/Basalt` 严格单选，删除 `IsLlamaFamily` 与 bool 构造器；未知格式/非法显式日志族落 none。
- **测速**：`BenchRequest.SendStreamOptions` 只由能力决定；新增纯 JSON 自检，false 时请求体无 `stream_options`。
- **监控**：`MetricsSchema.None/Strata/Basalt` 显式选择；None 不启动 `/metrics` 轮询，Strata/Basalt 分别走顶层/每卡 schema。
- **参数**：模型 flags、路径值 flags、位置/flag/config 模式进入能力；额外 flags 可配置，inline `--flag=value` 不再被裸后缀规则误删。
- **模型语义**：配置类模型忽略同目录 `.txt` 与预设档，命令只使用模型配置本身。
- **WebUI**：按钮、托盘和 URL 统一读 `WebUiEnabled/WebUiPath`，可显式关闭或换路径。
- **自检/验证**：build 0 警告 0 错误；`--selftest` 覆盖能力默认、未知格式、stream JSON、四族 parser、参数 flags；同进程 UI 探针读到实际 Basalt `Basalt/Basalt/stream=true/WebUI=/`，连续刷新 484ms，监控窗正常打开。

## 2026-11-23 — AR-05 后台目录快照（0406ff5）

- **发现链路**：新增 `CatalogService` 与不可变 `CatalogSnapshot`；配置、引擎、模型、参数档与诊断从一次后台刷新产生。
- **扫描**：模型根只遍历一次，按格式投影到各引擎；模型大小/时间/默认档/预设档一次缓存，辅助前缀按引擎过滤，不再由卡片或参数下拉重复访盘。
- **诊断**：移除 `ConfigService` / `EngineService` / `ModelService` / `Param` 的服务级 `Warnings` 字段；配置、参数读取、环境变量读写均返回结构化诊断。
- **刷新**：`RefreshAll` 使用 CTS + generation，后台读取配置与目录；新请求取消旧请求，只有最新结果提交。扫描期间保留旧列表，选择按引擎名 + 模型相对键恢复。
- **运行覆盖事务**：`runtime-overrides.json` 候选带进程版本与 SHA-256 文件指纹；配置和运行覆盖先校验再一起发布，过期候选拒绝，避免旧扫描覆盖手工修改。
- **失败关闭**：显式 `exe路径` 不存在或格式非法时该引擎不出现，不回退搜索另一份同名 exe；目录重解析点跳过并诊断。
- **自检/验证**：`--selftest` 覆盖快照格式投影、辅助前缀、元信息/参数档、只读性、取消、显式 exe 失败关闭、参数诊断和运行覆盖 stale candidate；`dotnet build` 0 警告 0 错误；连续刷新 UI 烟雾 `responseMs=62`；主窗/监控窗烟雾通过。

## 2026-11-23 — AR-04 EngineOutputHub

- **日志单一来源**：新增 `EngineOutputHub`，按 `RunId` 持有 2000 条有界原文、会话内单调 `Seq`、一次分级结果和唯一 `LiveGenParser` 快照；旧会话或更低 `RunId` 迟到记录直接丢弃。
- **分发**：记录发布与会话替换串行化，订阅者按 `Seq` 收通知；每个订阅者独立捕获异常。主窗改为事件只置脏标记、80ms timer 批量取游标，不再逐行 `BeginInvoke`。
- **视图语义**：主窗过滤从 Hub 原文重建，清空只把本窗起点推进到当前 `LastSeq`；后开测速/监控仍能读取同一会话现存历史。
- **测速**：`BenchmarkService` 删除自建原文列表，按构造时 `RunId` 直接查询 Hub；`req#` 水位改取 Hub 当前 `LastSeq`，水位早于 `FirstSeq` 时放弃猜测。
- **监控/指标**：主窗指标条与监控窗共读 `EngineOutputHub.Snapshot().Live`，关闭任一窗口不销毁会话解析。
- **落盘**：日志文件与明确 `RunId + Seq` 绑定；替换文件前先在同一锁内解绑旧会话，启动后从 Hub 回放已有记录，避免旧行写入新文件。
- **自检/验证**：`--selftest` 增加环形上限、Seq 顺发、订阅异常隔离、旧会话拒绝断言；`dotnet build` 0 警告 0 错误；WinForms 烟雾验证主窗与性能监控正常打开。

## 2026-11-23 — AR-03 子窗绑定 ActiveRun

- **测速**：`BenchForm` 改为接收 `RunId + LaunchPlan`，端点、API key、模型名与引擎族全部取启动快照；只消费同 RunId 日志。
- **失效**：新运行、停止或引擎退出时主窗调用 `InvalidateRun`，取消 readiness/Runner 并禁止旧窗继续开跑。
- **监控**：`MonitorForm` 常驻跟随 `RunChanged`，从 latest `ActiveRun` 原子切换标题、日志解析器、metrics 目标、存活时间与曲线历史；旧 RunId 迟到事件不能回滚 UI。
- **主窗**：移除 `_benchSnapshot/_benchRunGen/_benchFormGen/_runningModelDisplay`，WebUI、测速、监控与标题统一读 `ActiveRun.Plan`；启动前先重置主窗实时解析器。
- **日志**：子窗回灌改用主窗未过滤的原始 `_logLines`，不再受当前日志等级过滤影响。
- **验证**：`dotnet build` 0 警告 0 错误；`--selftest` 通过；真实 WinForms UI 烟测成功打开主窗与监控窗并读到 CPU/GPU/PCIe 控件，测试进程已退出。

## 2026-11-23 — AR-01 端点参数补全

- **解析**：`LaunchProbe` 的 host/port/api-key 同时支持分离式与 `--flag=value`；仍取最后一次出现。
- **端口覆盖**：`LaunchPlanBuilder.BuildArgs` 能替换 `--port=8080`，不会在已有等号式端口后再追加一份。
- **自检**：覆盖等号式 host/port/api-key、端口重写与 API key 逗号首段。
- **验证**：`dotnet build` 0 警告 0 错误；`--selftest` 通过。

## 2026-11-23 — AR-06 配置只读与运行覆盖

- **配置边界**：`config.json` 改为程序只读；模型环境变量写入独立 `runtime-overrides.json`，旧「模型」节点继续只读兼容。
- **优先级**：运行覆盖中存在的模型键整组优先；空环境变量对象可屏蔽旧值，未覆盖模型继续使用旧配置。
- **可靠性**：进程内锁 + `.lock` 跨进程锁 + 锁内重读 + 同目录临时文件 + 刷盘 + 原子替换；保留单份 `.bak`。
- **错误处理**：损坏的运行覆盖文件不覆盖、不静默清空；保存失败保留原文件并返回 `false`。
- **UI/文档**：首次从旧配置迁移时提示；配置说明、决策表和 index 同步；`config.json.example` 标注旧节点只读。
- **自检**：临时 AppRoot 覆盖旧值回退、运行覆盖优先、空覆盖、`config.json` 字节不变和 `.bak` 生成。
- **验证**：`dotnet build` 0 警告 0 错误；`--selftest` 通过；轻量并发/失败场景由队友 harness 验证。

## 2026-11-23 — AR-02 RunId 与 StopAsync

- **运行会话**：`LauncherService` 新增单调 `RunId`、`ActiveRun` 状态机与 `CurrentRun` 快照；日志、退出和状态事件都携带会话身份。
- **生命周期**：启动前先登记运行身份和进程对象，极快退出不会被启动线程覆盖；旧会话迟到退出只释放自己的对象，不修改新会话。
- **停止**：改成 `StopAsync`，taskkill/Kill 在后台执行并等待确认退出；失败时保留进程引用、返回结构化错误，允许重试。
- **主窗**：停止和关窗等待 `StopAsync`；退出确认后先禁用窗口，成功才关闭。日志与退出事件按 `RunId` 过滤，`UiThread.Post` 处理关窗竞态。
- **自检**：增加真实短时系统子进程的两次启动/停止、RunId 单调与状态断言。
- **验证**：`dotnet build` 0 警告 0 错误；`--selftest` 通过；临时输出文件被旧实例短暂占用后重跑通过，锁进程已自行退出。

## 2026-11-23 — AR-01 LaunchPlan

- **启动计划**：新增 `LaunchPlan` 与 `LaunchPlanBuilder`，把参数顺序、环境变量、预览命令、host/port、API key 和引擎族收成一次不可变快照。
- **主窗**：确认框、端口覆盖、复制命令和实际启动统一消费同一 `LaunchPlan`；换端口时重建整份计划，不在窗体里另拼参数。
- **启动服务**：`LauncherService.Start` 改为接收 `LaunchPlan`，进程参数、工作目录和环境变量都从计划读取。
- **自检**：`--selftest` 增加 flag 模型、位置参数模型、`--config` 模型、端口覆盖和环境变量冻结断言。
- **验证**：`dotnet build` 0 警告 0 错误；`--selftest` 通过；真实配置发现 1 个引擎/1 个模型，并用临时 `cmd.exe + ping` 计划验证启动/停止链。

## 2026-11-23 — 架构重构方案落档

- **文档**：新增 [`plan/architecture-refactor.md`](plan/architecture-refactor.md)，把架构复核收口为 AR-01 至 AR-09 工作包。优先级固定为运行会话身份与停止语义、`LaunchPlan`、子窗会话、统一日志、后台发现、配置只读化，最后才扩引擎能力与目录/多文件模型。
- **边界**：本轮只写方案与索引，不改运行代码。明确暂不引入 DI 容器、插件 DLL、容器后端、自动下载、多模型热切换和 `Tests/` 工程。
- **索引**：`docs/README.md`、`AGENTS.md` 文档地图加入方案入口。
- **验证**：`dotnet build LlmLauncher/LlmLauncher.csproj` 0 警告 0 错误；`--selftest` 通过；轻量功能烟测读取现有配置 1 个引擎 / 1 个模型与参数入口，并用 `cmd.exe` 起的短时 `ping` 子进程验证启动/停止链；文档 R1、R3、R5、引用有效性与本地链接检查通过。

## 2026-11-23 — 测速自动发现模型 id

- **修复**（`fa7d49d`）：`BenchProbeResult` 增加 `ModelId`，`ProbeReadyAsync` 从 `GET /v1/models` 读取第一个 `data[].id`；`BenchForm` 在 config「测速.model」为空时改用它。解决 Basalt 等 OpenAI 服务因缺少 `model` 返回 404 `model is required` 的问题（此前就绪探测 200，正式请求全部 0 行、CSV 无读数）。
- **验证**：`dotnet build LlmLauncher/LlmLauncher.csproj --no-incremental -p:OutputPath=C:/Users/Zhang/AppData/Local/Temp/llm-build` 0 警告 0 错误；`--selftest` 通过；live harness 对运行中的 8092 实测 `probe Ready=True Model=Qwen3.8-Flash-Next UD-IQ3_XXS`、`run Ok=True Out=2 Decode=7.9`。

## 2026-11-23 — 测速就绪探测 + Basalt 监控适配

- **P0**（`4ee5ccc`）：测速窗开跑前用 `BenchmarkService:ProbeReadyAsync` 轮询 `GET /v1/models`（120s）；连接拒绝/5xx 可重试，401/403/404 直接判永久失败。失败只弹一次原因，不再跑六场景、不再追加全 0 行。预热/场景失败标 Fatal 即止，CSV 备注写 `失败：<原因>`。
- **P1**（`55b9534`）：`EngineMetrics` 兼容 Basalt schema（`hardware.gpus[0]`、`live.load`、`engine.expert_total`/`spill`），401 显式提示 API key；`LiveGenParser` 解析 Basalt `[server] read/live/done/loading` 行；监控窗补 loading/asleep、加载百分比、生成 token 数、专家 slots/落盘/命中率。
- **验证**：`dotnet build` 0 警告 0 错误；`--selftest` 通过；临时 HTTP harness 验证就绪探测 200/401/refused 与 `/metrics` 映射。
- **文档同步**：`AGENTS.md`、`docs/modules/monitor.md`、`docs/modules/bench.md`；monitor/bench 校对头升 `55b9534`/`4ee5ccc`。

## 2026-10-30 — T6（模型格式接入配置化，B 方案）

- **T6**：评审票 T6 落地——接入新模型格式不再需要改代码。引擎节点新增两个**可选**键（缺省 = 旧行为，老配置逐字不改）：
  `辅助模型前缀`（gguf 行填 `mmproj-`；`ModelService` 的排除判据从写死 `gguf`+`mmproj-` 改为读引擎配置）与
  `日志族`（`llama`/`ninfer`/`strata`；`Engine.IsLlamaFamily` 改经 `EffectiveFamily`：显式声明优先，缺省按格式推断，与旧判据逐字等价；
  `ConfigService.Load` 归一化并校验，非法值记警告按缺省继续）。
  第三处硬编码：`ParamService` 裸位置模型路径剔除的后缀从写死 `.gguf`/`.ninfer` 改为**配置全部「模型格式」的集合**
  （`MainForm.AllModelFormats()` 经 `Read` 签名传入，不新增键）。
  `config.json.example`：3 个 gguf 行加 `辅助模型前缀`；strata/cyber-strata 行示范 `日志族` = `strata`。
  边界：`LiveGenParser`/`EngineMetrics` 不动 —— 日志行是全新第四族时仍需加代码（配置声明不了正则）。
  `dotnet build` 0 警告 0 错误；`--selftest` 实跑 OK；两检查复跑见下条文档提交。
  文档同步：config.md 键表、import-engine.md §3/§5、discovery.md Engine 表与枚举步骤、params.md 剔除规则、
  architecture.md 格式与引擎清单（顺手修掉早先漏掉的 `.cyber`/Cyber-Strata 漂移）；7 页校对头升 `4be94ab`
  （launch/main-form 复校后描述仍准，只升头）。

## 2026-10-30 — T5（--selftest 入口）

- **T5**：评审票 T5 落地——`Program.cs` 的 `Main(args)` 最前面拦 `--selftest`：不建窗口、不初始化单实例，`AttachConsole` 挂回调用方终端后用 `RuntimeHelpers.RunClassConstructor` 显式触发 `LiveGenParser` 静态构造里的格式断言组，全过打印 `selftest OK` 退出码 0，断言失败剥出内层异常消息退出码 1。`LiveGenParser` 零改动；正常启动路径零改动。`dotnet build` 0 警告 0 错误；`LlmLauncher.exe --selftest` 实跑通过。`main-form.md` 新增 §8.1 记录该入口。

## 2026-10-30 — T7 完成（8 页复校升头）+ T4（Ui() 合并为 UiThread）

- **T7**：评审票 T7 落地——对检查一命中的 8 页逐页复校（diff 对照 + 读当前代码核对，只修失准处），全部核实后升校对头至 `ff8f848`。要点：main-form 深色模式接管（ThemedButton/MakeDarkCombo）+ 空态统一 + 无障碍；bench 趋势视图 + `HistoryHeader` 常量 + 「列号就是接口」；architecture 结构树补共用 UI 件/EngineMetrics/Assets 图标（`MainForm.resx` 已删）。复跑：检查一 0 命中、检查二 0 输出。
- **T4**：主窗与测速窗两份逐字相同的 `Ui(Action)` 合并为 `1.窗体界面/UiThread.cs:Post`（共用投递守卫），两窗私有 `Ui()` 改一行委托，调用点零改动。`decisions.md` 与 `architecture.md` 共用 UI 件段同步。构建 0 警告 0 错误。

## 2026-10-30 — 评审补跑：构建与防漂检查实测，新增票 T7

- **环境**：shell 恢复，补跑首轮标「未跑」的静态项。`dotnet build` **0 警告 0 错误**（4.15 s）；静态检查器（R1/R3/检查二/R7/M1）全过；**防漂检查一命中 8 页**（architecture / bench / discovery / monitor / config / import-engine / aux-forms / main-form——各页「校对」头落后于覆盖源码的改动）。
- **评分卡修订**（同日修订，不算新一轮）：M2 与 M8 的可维护性 2→1（「防漂两检查全过」不成立），新增票 **T7**（逐页复校后才升校对头，禁止裸 bump）；结论三行与汇总同步。R1 咬出评分卡页自身两处行号区间，已改写为符号名。
- **仓库卫生**：`.tmpbuild/` 与 `dsh-doc-check.sh` 移出 git 跟踪并加进 `.gitignore`（临时验证产物不入库）。

## 2026-10-30 — 首轮全量评审：评分卡落地

- **做法**：按 `docs/plan/review-standard.md` 对 8 个评审单元做全量取证评审（静态 grep + 读码；本轮环境无 shell，`dotnet build`、防漂检查一与一切运行时实测**未跑**，依赖运行时的维度按铁律封顶 2 分）。
- **文档**：新建 `docs/plan/review-2026-10-30.md` —— 逐维评分 + 可复算证据 + 票清单 T1–T6（T1 运行时全链与构建、T2 性能基线量测、T3 CHANGELOG 补校对头、T4 `Ui()` 两份拷贝合并、T5 解析器断言组接 `--selftest`、T6 模型格式接入专项）。结果页为带日期快照，冻结不改。
- **基线快照**：`review-modules.md` 补入本轮实测行（LHM 钉版注释、`Tests/` 不在位、`config.json.example` 在位、三级矩阵与模型卡片条在位、参数链码证行号），并链向评分卡页。

## 2026-10-30 — 新增评审方案（docs/plan/）

- **来源**：用户要求参考 `C:\mygame\docs\plan\review-standard.md`（Godot 项目「寻道」的评审尺子）为本项目建立合适的评审方案。
- **文档**：
  - 新建 `docs/plan/review-standard.md` —— 七维评分尺子（A 结构：解耦 / 可扩展性 / 可复用性；B 交付：功能 / 数据与降级 / 性能与资源；C 效率：可维护性 / 易开发性），每维 0–3 分锚点全部写成本项目可取证的具体物（如「`3.功能实现/` 出现 WinForms = 0 分」「加一个引擎 = config.json 加一条、0 行代码 = 3 分样板」）；证据铁律（无证据=0 分、每维附证据+待办票+分项计数、判据只写一处）；评审节奏四档（日常自评 / 功能点全维 / 新引擎导入专项 / 换机器·升 SDK·升 LHM 专项）；三条防坑（不许关 `TreatWarningsAsErrors` 迁就检查、评审只产票不顺手重构、评分卡数字必须指向已有检查）。
  - 新建 `docs/plan/review-modules.md` —— 8 个评审单元：结构 M1 架构层规约 / M2 配置与状态 / M3 UI 与线程约定；功能 M4 发现与对应 / M5 参数与启动链（核心纵向切片）/ M6 测速基准 / M7 性能监控与硬件采样；效率 M8 文档防漂 + 构建门禁。每块给「覆盖 / 关键判据 / 取证」。性能口径按本项目裁剪：无逐帧渲染，改用「主线程每秒采样开销 / 长跑句柄与 logs 增长 / 降级完整性（null→「—」链路）」三条。基线快照本轮实测填入三项（M1 grep=0、AGENTS.md 65 行、检查二 5 处引用全命中），采样耗时等留空待首轮量测。
  - `docs/README.md` 清单与 `AGENTS.md` 文档地图各加两行链接；两页头标「（无对应源码…）」走防漂检查一豁免。顺手补上 AGENTS.md 文档地图缺失的 `docs/reference/import-engine.md` 一行。
- **验证**：纯文档改动，不动代码。R1/R3/检查二以 ops_grep 等价执行通过（裸行号区间仅历史命中于 CHANGELOG 与 README 反例行；新页引用均为目录级 `LlmLauncher/...` 路径，不产符号项）；R7 `wc -l AGENTS.md`=65 ≤100。

---

## 2026-10-18 — 监控窗开着时每次「启动服务」都把面板永久打成整排「—」

- **来源**：用户贴监控窗截图问「这是怎么回事」—— 整排硬件读数变「—」、底栏「⚠ Object reference not set to an instance of an object.」
  +「未检测到 GPU」。代码 `e5ac66b`。
- **根因**：`SystemSampler.ProbeVram()`（启动前显存预检）**自开自关**一只 GPU 专用 LHM `Computer`；
  而 LHM 的 `Ring0` 是**进程级共享**状态 —— **任何** `Computer.Close()` 都会把它关掉，
  于是同进程里还活着的、带 CPU 组的采样 `Computer` 之后每次 `hw.Update()` 都抛 `NullReferenceException`，
  且**永不恢复**（`_pc` 不重建）。用户流程正好踩中：先开监控窗（采样线程在跑）→ 再点「启动服务」（触发预检）。
- **复现（用真实产品代码，不是模拟）**：`.tmpbuild/probe2` 引用构建产物 `LlmLauncher.dll`，
  起一个 `SystemSampler` 等它就绪 → 调一次 `SystemSampler.ProbeVram()` → 之后快照
  `Available=False CpuLoad=null GpuName=null Error=Object reference not set to an instance of an object.`，
  与截图逐字一致。另用同进程两只 `Computer` 做了对照实验：**关掉任一只**会让还活着的、带 CPU 组的那只永久 NRE；
  而 GPU 专用那只反过来不怕别人关（CPU 组实例被关后它照样读），自开自关之后新开的实例也照常工作。
- **修法**：那只 GPU 专用 `Computer` 提成静态 `_probe` —— **只开一次、进程内复用、绝不 `Close()`**；
  采样线程本身不动。代价是这一个驱动句柄留到进程退出，相对「面板永久变瞎」不值一提。
- **验证**：同一脚本修复后，连续 3 次 `ProbeVram()` 各返回 14734 / 16311 MiB，采样器始终
  `Available=True`、`Error=null`、`GpuName` 正常。构建 0 错 0 警。
- **顺带**：这条坑已写进 [`AGENTS.md`](../AGENTS.md) 已知坑第 6 条与 [`docs/modules/monitor.md`](modules/monitor.md)，
  改 LHM 生命周期前先看 `SystemSampler.cs` 里 `_probe` 的注释。

---

## 2026-10-18 — 界面评审落地：深色模式下改自绘（S1/S3）、卡片条焦点圈与空态统一（S2/S4）

- **来源**：用户请「UI 设计师」评审四个窗体，判据「美观、易用、风格统一」，返回 S1–S4（严重）+ M1–M8 / L1–L5；用户先批准落地 S1–S4。
  代码 `422af04`（S1 + S3）/ `a6cfba8`（S2 + S4）。
- **根因（值得记住）**：`Program.cs:31` 的 `Application.SetColorMode(SystemColorMode.Dark)` 只接管**原生绘制那一层** ——
  代码里给控件赋的 `BackColor` / `FlatAppearance.BorderColor` 看似成功但不进屏幕上的像素。
  所以这一轮的修法不是「改配色常量」，而是**把绘制权拿回来**（自绘）。
- **S1 下拉框脱离配色**：引擎 / 参数档 / 日志等级三个 `ComboBox` 改 `OwnerDrawFixed` + `DrawItem`，
  合上时框内填 `Surface`、展开列表悬停填 `RaiseHi`，字走 `TextRenderer`；不再露出系统 `#333333` 灰底。
- **S3 按钮描边失效**：每颗按钮镶一条系统 `#9b9b9b` 亮灰边，`BorderColor` / `BorderSize` 赋值全被忽略。
  新增 `ThemedButton`（`Rim` + `OnPaint` 画 1px 外框）：启动服务 = `StartBd`、停止 = `StopBd`、其余含幽灵按钮 = `BorderStrong`；
  测速窗同一处理，并修掉 `MakeBtn` 悬停/按下无条件变深灰的问题（改按底色明暗缩放 —— 绿色主按钮悬停不再是灰的）。
- **S2 卡片条没有焦点矩形**：自绘卡片条键盘切进去看不出焦点落在哪张卡。补 `DrawFocusRing`（选中卡外侧 2px、`TextC`），
  卡片条补 `AccessibleName` / `AccessibleRole`。（键盘 ←→ / Home / End 其实早已可用，缺的只是视觉反馈。）
- **S4 空态三套标准、大多只写一半**：统一成一句**「为什么空 —— 怎么办」**，`DimC` 一档色，原因落在读数同一行的小字上 ——
  卡片条、日志井、参数井占位串，以及监控窗每格「—」各自归因（该引擎无 /metrics｜服务未运行｜需管理员），
  不再只靠底栏那一行 8pt 小字统一解释。底部状态栏有配置警告时标签变可点（手型光标），点击弹出全部警告文本。
- **遗留（有意不修）**：每颗按钮在 `Rim` 内侧仍有 1px 系统亮线（原生渲染器内缩 1px 画圆角边，`BorderSize = 0` 也压不掉）；
  3 倍放大目视是顶部高光而非错色边框，判为可接受，不做 2px 双圈。
- **验证**：`pwsh` 跑 `dotnet build` 0 错 0 警（**`ops_bash` 里必失败** —— Roslyn 编译器服务器的命名管道被沙箱拒绝，
  报 MSB3883，换 `pwsh` 即可）；验收一律 `PrintWindow` 取像素 + UIA 读控件文本双证（`Control.DrawToBitmap` 漏画自绘控件）。
  实测：下拉框 `#171b22`、井 `#12151c`、按钮描边 `#2ea043` / `#96423a` / `#3a4453`、
  焦点圈 `(480,94)` 与 `(480,188)` = `#d6dbe3`、监控窗 13 格小字归因逐格到位。
  临时截图/取样脚本放在 `.tmpbuild/`（不进仓库）。

---

## 2026-10-18 — 监控窗三处：PCIe 大字取单向速率、tok/s 小字行峰值、峰值清零

- **来源**：用户「继续优化一下监控窗体」→ 通读监控窗后挑出 1 个缺陷 + 2 个小改进。代码 `857f0f2`。
- **PCIe 大字取任一个有速率的方向**（先 rx 后 tx）：`SensorType.Throughput` 实测会只报单向，
  原先大字只看 `PcieRxMbs`，此时退成代数或 `—`，可同一格的 note 正在报 `↑999.9 MB/s` ——
  一块瓷砖两个数互相矛盾，读的人不知道信哪个。
- **实时 tok/s 的小字行填本窗峰值**（原先实时态留空）：它同时是那条自适应曲线的刻度上限 ——
  曲线不标刻度，只说「看形状」看不出到底是 30 还是 70。峰值随更高读数上抬、读数回落时保持。
- **右键菜单第三项「峰值清零」**：`Array.Clear(_peak)` 后立刻 `Refresh_()`，从此刻重新累积。
  峰值原先只能靠关窗重开重置，换个模型想单独看这一轮的温度/显存峰值时很别扭。
- **验证**（临时 harness，反射直插 MonitorForm 私有成员，跑完已删）：9 项断言全过 ——
  实时值 72.2/80.5/60.0 跟着走、峰值首次即 峰 72.2、上抬到 峰 80.5、回落仍保持 峰 80.5、
  清零后回落到 峰 60.0；注入 Snapshot 四态验证 PCIe：只有 Tx → `999.9 MB/s`、只有 Rx → `777.7 MB/s`、
  双向 → 仍优先 Rx（口径未变）、都无 → `—`；`PrintWindow` 截图确认新小字没有被 `AutoEllipsis` 截掉。
  构建 0 错 0 警。

---

## 2026-10-18 — 真配置冒烟：卡片标题与大小显示的两处修正

- **来源**：用户「继续」→ 用真实 `LlmLauncher/config.json`（6 引擎 / `C:\Local_Llm\models`）跑一遍冒烟
  （此前所有界面验证都跑在临时假 config 上），顺手截一张真实界面图。代码 `e59acd1`。
- **卡片标题改用文件名**：真实模型都在子目录，`Model.Display`（相对路径）当标题会与副标题重复，
  且长名从右边被截断后几张卡只剩相同前缀 —— 实测 `Kvmem_NInfer` 下三张卡都显示
  `Qwen3.8-27B/kvmem_ninfer/…`，分不出 `gsq_rco_iq3_s_dflash2_prop` / `…-Q2LynnStyle-MTP` / `Ternary-Bonsai-…`。
  改为文件名 + 子目录（合起来仍唯一，全路径在 ToolTip）。
- **1 MB 以下按 KB**：`strata` 引擎的"模型文件"只是 1.7 KB / 2 KB 的描述符，`FormatSize`/`SizeText` 按 MB 取整
  显示成 `0 MB`，看着像没读到文件。两处统一为 1 MB 以下按 KB（`SizeText` 的日期后缀原先会被 KB 分支丢掉，一并修）。
- **顺带确认无误**：`ui-state.json` 真实还原（`引擎=strata`、`模型=strata/swift-iq3_s_vision.strata` → 2 张卡、选中第 1 张）；
  重扫描后引擎数不变；`Cyber-Strata` / `llama.cpp_CPU` / `llama.cpp_CUDA` 在模型目录下确实没有对应格式文件 →
  状态栏与卡片条都给「未找到 *.<格式> 模型」，不是崩或空白。
- **验证方式**：临时 WinExe 工程（`.temp/realshot`，跑完即删）反射直插 `MainForm` 私有成员，
  逐引擎打印卡片字段与参数卡；截图用 `PrintWindow`（`AGENTS.md` 坑 5）。

---

## 2026-10-18 — 主窗改版：模型卡片条 + 运行指标条 + 参数串三色

- **来源**：用户「优化前端界面显示、出几个 HTML 演示看看」→ 做了 4 版单文件设计稿（`.temp/ui-preview/`，未进仓库）
  并逐版评审（美观 / 实用 / 功能完整 / 落地成本）→ 用户采纳「3-dashboard 的模型卡片 + 1-polish 的工具栏完整度」
  塞进现有单窗四区布局（用户原话「就按你的想法来，不考虑成本」）。代码 `70ca1c4`。
- **模型卡片条**（`ModelCardStrip`，`MainForm.cs` 里的嵌套 `Panel`，替换原模型 `ComboBox`）：一张卡一个模型，
  卡上直接写 显示名 / 格式徽章 / 大小 / 参数档数 —— 这三样正是「点之前」就得看见的（选错模型 = 显存爆或跑不起来）；
  模型就在模型目录根下时不重复写文件名。自绘，所以绘制与命中判定一律过 `Px() = DeviceDpi/96`：
  `AutoScaleMode.Dpi` 只缩控件外框、不缩自绘内容，少了 `Px` 就是 125% 下字变大卡不变大、字被裁。
  卡片按 `_models` 同序生成 → `SelectedIndex` 直接当 `_models` 下标用。
- **运行指标条**（`MetricsBar`，日志标题行下方）：解码 / prefill / draft 命中三格，每秒读主窗**自己那份** `LiveGenParser`。
  判据是**两个**：新鲜度（`Live`）+ 采集时刻（≤6 s，与监控窗 `StaleAfter` 同口径）—— 只看新鲜度会让
  「生成停下后的最后一次读数」一直亮着冒充实时。**故意不复用监控窗的解析器**：监控窗可开可不开，这条要一直在。
- **参数串三色**：开关（`-x` / `--x`）蓝、路径（含分隔符或 `X:`）绿、其余正文色；染色起点锚在「参数文件:」之后 ——
  首行「将执行」预览里带着同一串 token，按整篇查找会把上面那段元信息行也一起染了。
- **布局**：选择区 48 → 130（放下卡片条），`ClientSize` 1020×640 → 1020×720。
- **复核**：teammate 做了一次 defect-first 独立复核，查出两处真缺陷并修掉 —— ① 卡片条没在尺寸变化时重夹 `_scroll`：
  面板 `Anchor=Left|Right`，窗口拉宽后 `_scroll` 停在超范围值上，左端卡片被推出屏幕、滚动条又因「内容不再溢出」
  收起，鼠标再也没有回去的路 —— 自绘控件特有的坑：WinForms 不会替 `Panel` 的内容做任何夹取或缩放；
  ② 指标条只判新鲜度不判时刻（见上）—— 读数口径的坑，与监控窗对齐后才算自洽。

---

## 2026-10-18 — 最近使用、日志等级过滤、测速历史趋势

- **来源**：同一轮优化清单的第 3/4/5 条（前两条参数档、显存预检见下一条），用户原话「继续」。
- **最近使用**（`1f48b08`）：「启动命令」标题行新增「最近」按钮（左锚，**常显** —— 不像参数档下拉那样可隐藏）。
  菜单每次点开现建，列最近 5 组「引擎 + 模型 + 参数档」，**只在启动成功后记账**（选来选去看不算用过），
  同组合去重后置顶、超 5 条截断，存进 `ui-state.json` 的「最近使用」。不可达的条目**置灰而不是隐藏**：
  引擎已不在 `config.json` → 「（引擎已不在配置里）」，模型文件已不在 → 「（模型文件已不在）」——
  用户才知道「那条为什么点了没反应」。切回时先 `RestoreSelection` 再把参数档选回去，与手工选一遍同一条路径。
- **日志等级过滤 + 跳错误**（`03ba4d3`）：`LogHead` 加等级下拉（全部等级 / 警告+错误 / 仅错误）与「下一条错误」（到底回绕）。
  **过滤只决定显示哪些行、不清空缓冲**：`_logLines` 存全部行与颜色、`_logView` 记可见行 → 缓冲行号，
  切过滤与裁切都按缓冲**整体重画**。为此放弃了原来「逐行 `SelectedText = ""` 裁切」的做法 ——
  过滤后可见行号与缓冲行号不同步，按可见行删必然删错行。跳错误按**颜色**判（`LogClassify.Err`），
  不是再匹配一遍关键词，着色判据仍然只有一份。`ClearLog()` 现在两处缓冲一起清，否则清空后切一次过滤旧行会冒回来。
- **测速历史趋势**（`499bdb5`）：测速窗曲线区标题条加「历史趋势」按钮，同一场景的历次运行画成折线
  （y = `bench-history.csv` 第 11 列 decode 中位；x = **第几次运行等距**，不是时间轴），
  带均值虚线、首末 `MM-dd HH:mm` 刻度与「最新一次相对上次」的涨跌。再点一次或点选结果行即回逐段曲线。
  读 CSV 用自写的 `SplitCsv`（写入侧每格带引号，直接 `Split(',')` 会把带逗号的场景名切坏）。
- **实测**（临时 WinForms 工程引用 `LlmLauncher.dll`，用完即删）：日志 4 行样例（Info/Err/Warn/Ok）→
  全部 4 可见、仅错误 1 可见、警告+错误 2 可见、切回全部 4 可见（缓冲保留）；跳错误命中错误行、再点一次回绕到同一条；
  清空后切过滤 = 0 行。趋势解析（8 行 CSV，含表头/坏行/空值/异模型/异场景）：场景A 3 点、场景B 1 点、不存在 0 点。
  最近使用：JSON 往返正确；连记 7 个模型后重复记第 4 个 → 5 条且去重置顶。
- **文档**：`docs/ui/main-form.md` §3/§5.1/§6/§9/§10，`docs/ui/aux-forms.md` §2。

---
## 2026-10-17 — 参数档下拉 + 启动前显存预检

- **来源**：用户问「纵览整个项目还有什么优化和添加的功能」，我给了 5 条并按价值排序、说明「只做一件选 1、2 次之」，
  用户原话「可以，按照你的想法来」—— 于是落地第 1、2 条。
- **参数档**（同一模型多套参数）：参数文件是「一模型一档」，换低显存/长上下文只能去改文件再改回来。
  现在认同目录 `模型名.档名.txt`（注意不是 `X.gguf.档名.txt` —— 模型与 .txt 是换扩展名配对），
  主窗「启动命令」标题行加一个下拉：`默认` + 各档名；**没有预设档就整个隐藏**，不常驻只有一个选项的控件。
  切档只换读取目标（`CurrentParamPath()`），参数卡/确认框/真正执行的命令仍走同一个 `ReloadParam()`，
  「看到的 = 执行的」不变；参数文件仍然只读。选择按模型路径记在会话内（`_presetPick`），重启回默认档。
- **显存预检**：`SystemSampler.ProbeVram()` 一次性读 `GPU Memory Total/Used`（自开自关一个只含 GPU 的 LHM `Computer`，
  实测约 250 ms；不复用监控窗那条采样线程，因为用户没开监控窗时它压根不存在）。
  确认框里多一行「显存预检：模型 12.40 GB ｜ 显存 14.74 GB 余 / 15.93 GB 共 — <结论>」，三种结论：
  权重放得下（附「不含 KV 缓存与计算缓冲」）/ 超出余量多半要分层 offload / 比整张卡还大必须 offload。
  **只提示不拦截**：KV 缓存与计算缓冲没有可靠的本地估算来源（层数/头数/GQA 在引擎里，参数文件也不保证写全），
  所以只比权重；读不到显卡时这一行整段消失。
- **实测**（临时 WinForms 工程引用 `LlmLauncher.dll`，用完即删）：`ProbeVram` 返回
  `free=14.74 GB total=15.93 GB`（242 ms）；造 `Test.gguf` + `Test.txt` + `Test.低显存.txt` + `Test.长上下文.txt` 后
  下拉为 `默认|低显存|长上下文`，切档后命令分别为 `--ctx-size 4096/1024/32768`、`--n-gpu-layers 99/8/99`；
  切回模型仍停在上次那档；取消选中模型后下拉隐藏。预检三个分支逐条命中（1.9 GB → 放得下、15.33 GB → 超出余量、20.93 GB → 比卡还大）。
- **文档**：`docs/ui/main-form.md` §3/§4/§5.1/§10，`docs/reference/params.md` §1.1，`docs/modules/monitor.md` §1.3。

## 2026-10-17 — 监控窗四项增强：首 token 延迟、峰值小字、窗口置顶与几何记忆、内存可用值

- **来源**：用户问监控窗还能加什么，我列了优先清单（TTFT、峰值、置顶+几何、三处小修），用户原话「可以，按你的想法来」；
  同时否掉了「每秒采样落 CSV」（原话「每秒采样落 CSV 就不用了」）。
- **改动一 · 首 token 延迟（TTFT）**：数据本来就随 prefill 那一行走（`prompt eval time = 412.16 ms / 2410 tokens`），
  但旧正则用 `[\d.]+` 把毫秒空匹配掉了。`LiveGenParser` 新增 `PrefillMs`，两条正则改捕获毫秒（组序相应后移），
  NInfer 用 `tokens / prefillTokPerSec * 1000` 推；面板把 prefill 瓷砖的小字改成「上一请求 · 首 token 412 ms · 2,410 tok」。
  ≥1 s 时写秒（`5.5 s`），否则毫秒。
- **改动二 · 峰值**：`MonitorForm` 加 `_peak[16]`，温度/功耗/显存/GPU 功耗四格的小字追加「峰 22 W」这类读数。
  只在真读到值时增长，所以「本窗口还没采样」时那一段是空的（`Append` 不留孤立分隔点）。
- **改动三 · 窗口置顶 + 位置记忆**：右键菜单两项（`窗口置顶` 勾选、`重置窗口位置`），不进按钮行——会挤掉曲线高度。
  几何/置顶存 `ui-state.json` 的 `监控窗` / `监控窗置顶`，`FormClosed` 写、ctor 还原，**还原前先判矩形是否仍落在某块屏幕**，
  否则回 `CenterParent`（改分辨率、拔副屏时窗口不会跑到看不见又没法自愈）。`MonitorForm` 多收 `UiState`/`AppRoot` 两实参。
- **改动四 · 三处小修**：① PCIe 小字行单向缺失时也能显示（原来 rx 为 null 就连 tx 一起丢）；
  ② 副标题 hint 的 `&&` 改 `||`（温度或功耗只要缺一个就该提示，原来两个都缺才提示）；
  ③ 内存「余」直接用 LHM 的 `Memory Available`（Windows 口径，含 standby，贴近任务管理器），拿不到才退回 `总量−已用`。
- **实测**（临时控制台工程引用 `LlmLauncher.dll` + LibreHardwareMonitorLib 0.9.6，用完即删）：
  PREFILL note = `上一请求 · 首 token 412 ms · 2,410 tok`；VRAM note = `余 14.6 GB · 峰 1.3 GB`、GPUP = `峰 22 W`；
  MEM = `13.1 / 95.6 GB` + `余 82.5 GB`；PCIE note = `↑5.4 · ↓37.8 MB/s`；菜单勾选后 `TopMost` 跟随；
  预置 `{x:120,y:140,w:820,h:830}` 后构造，`Bounds` 还原一致，`ui-state.json` 落盘含 `"监控窗"` 与 `"监控窗置顶"`。
  自检新增三条 Check（llama 412.16 ms / strata 5472 ms / ninfer 1177 tok ÷ 235.9 tok/s）。
- **坑**：引用 `LlmLauncher.exe` 报 `PE image does not have metadata`（apphost 是原生壳），验证工程必须引用 `LlmLauncher.dll`。
- **文档**：`docs/modules/monitor.md` §1.2/§2/§4/§4.3/§5/§7，`docs/reference/config.md` §5，`docs/ui/aux-forms.md` §3。

## 2026-10-17 — 磁盘 / PCIe 吞吐改本机采样（不再等引擎起来）

- **来源**：用户原话「你再看一下我们的监控窗体里的磁盘和pcie只能等引擎起起来才能监控吗，strata是怎么实现的，
  有没有办法本机实时监控呢」，随后选定方案 A（走 LHM，先确认管理员下能不能枚举到磁盘）。
- **勘察**：strata 的 `serve/telemetry.py` 用 `ctypes` 直连 `nvml.dll` 取 PCIe（`nvmlDeviceGetPcieThroughput`
  返回 KB/s，÷1024 得 MB/s）、用 `psutil.disk_io_counters()` 差商取磁盘；采样线程在 HTTP 服务起来时就启动
  （`serve/server.py` 的 `serve()` 里 `start_telemetry()`），所以只要服务在听就有硬件读数，与模型是否加载无关。
  这些数全在本机采，只是采样代码住在引擎进程里 —— 启动器绕 HTTP 去拿，才造成了「引擎不在就没有」。
- **改动**（`SystemSampler.cs` + `MonitorForm.cs`）：
  ① `SystemSampler` 打开 LHM 的 `IsStorageEnabled`，取 `SensorType.Throughput` 的 `Read Rate`/`Write Rate`
  （每个物理盘一条，全盘相加，与 psutil 合计口径一致）；GPU 取 `GPU PCIe Rx`/`GPU PCIe Tx`；
  ② 单位在采样器返回处一次换成 MiB/s（LHM 给的是 B/s），UI 拿到的与 `EngineMetrics` 同量级；
  ③ `MonitorForm` 的磁盘 / PCIe 速率改成**本机优先、引擎自报兜底**；PCIe 的代数/宽度仍只有引擎自报有；
  ④ 副标题措辞：「该引擎不提供 /metrics，状态与 PCIe 等读数不可用」→「模型状态等引擎读数不可用」
  （PCIe/磁盘已不依赖该端点）。
- **实测**（非管理员、引擎未启动，临时控制台工程直接引用 `SystemSampler.cs`）：
  `pcieRx=19.79 / pcieTx=2.57`、`pcieRx=11.92 / pcieTx=3.63` MB/s 逐秒变化；`diskR/diskW=null` ——
  与预期一致：LHM 的 Storage 组需要管理员（SMART 走物理盘句柄），非管理员枚举不到盘。
  另用 `nvml.dll` P/Invoke 对拍过同一时刻的 PCIe 读数（13.5 MB/s ↔ LHM 12211200 B/s），两条路一致。
- **已知前提**：磁盘那一格要**以管理员运行**才有数（这也是 CPU 温度/功耗的既有前提）；
  确认不了就走方案 B（`IOCTL_DISK_PERFORMANCE`，非管理员可用，已实测 `\\.\PhysicalDrive0` 读到写速率）。
- **文档**：`docs/modules/monitor.md` §0/§1.1/§3/§4/§7，`AGENTS.md` 监控窗一句。

## 2026-10-17 — 监控窗瓷砖文案：去「空闲」补数、磁盘读写平级

- **来源**：用户原话「监控界面的"空闲"都没必要了，可以都用"-"表示就行，磁盘瓷砖标题用"磁盘"就行不用"
  磁盘读"，数值的读写是平级的都用加粗就行」。
- **改动**（`MonitorForm.cs` + `MonitorForm.Designer.cs`）：
  ① CPU 占用 / GPU 利用率的 note 不再报 `空闲 {100-load} %`，恒为 `—`；prefill 没有读数时也不再写 `空闲`
  （原来按 `_launch.IsRunning` 分流），直接 `—`；
  ② 瓷砖标题 `磁盘读` → `磁盘`；
  ③ 磁盘读数改成 `{读:F1} / {写:F1} MB/s` 并排放在**同一个粗体数值行**里（原来是「读」当大字、「写」当小号灰字旁注），
  note 只标 `读 / 写`；只有一边有值时退化为单值 + `读`/`写`。
- **保留**：模型状态横幅里的 `空闲`（那是引擎状态名，不是可省的补数）；`显存` 的 `expert_cache_mib`、
  `内存` 的 `余 X GB`、PCIe 的 `↑tx · ↓rx` 也都未动。
- **验证**：临时把端点钉到本地假 `/metrics`（TcpListener 回 strata 形状 JSON，含 `disk_read_mb=1042.5`、
  `disk_write_mb=3.1`），`EnumChildWindows` 实测属性文字：磁盘瓷砖 = 标题 `磁盘` / 值 `1042.5 / 3.1 MB/s` / note `读 / 写`；
  CPU 占用 `26.5 %` + note `—`；GPU 利用率 `2.0 %` + note `—`；prefill 速度 = `—`，另 `PrintWindow` 实拍确认。
  临时端点旁路用环境变量 `LL_TEMP_METRICS` 控制，验证后 `git checkout` 还原（不在提交里）。
- **文档**：`docs/modules/monitor.md` §4 布局表 + 数据来源表 + 「不报空闲补数」一段。

---

## 2026-10-17 — 监控窗最后两行瓷砖换位
- **来源**：用户原话「再更新一下布局，pcie和draft换一下位置，然后draft再和上下文换一下位置」。
- **结果**：第 4 行 = 实时生成速度 / prefill 速度 / **PCIe**；第 5 行 = **draft 命中** / **上下文填充** / 模型存活时间。
  只改 `MonitorForm.Designer.cs` 里那串 `Add(root, 标题, 下标, 列, 行)` —— 瓷砖下标只用于
  `SetValue/SetBar/SetNote` 取值，与摆在哪一格无关，故 `MonitorForm.cs` 零改动。
- **验证**：`EnumChildWindows` + `GetWindowRect` 实测属性文字坐标（第 4 行 y=625：实时生成速度 / prefill 速度 / PCIe；
  第 5 行 y=774：draft 命中 / 上下文填充 / 模型存活时间），另用 `PrintWindow(hwnd, hdc, 2)` 实拍确认。
- **文档**：`docs/modules/monitor.md` §4 布局表两行。

---

## 2026-10-17 — 主窗/测速窗排查缩放残影：主窗无、测速窗有（已修）

- **来源**：用户要求「主窗和测速窗也确认一下」（承接同日监控窗梳齿白条的修复）。
- **判据（这次新定的可复用方法）**：拖动式放大 → 静置 3 秒抓真实屏幕图 A → `RedrawWindow(h, 0, 0, 0x0185)`
  强制整棵子树全量重绘 → 再抓 B → 逐像素比。**A ≠ B 即屏幕上有「本该重绘却没重绘」的像素**；
  同时要抓一张「什么都不做、再等 3 秒」的 A2 做对照，A≈A2 才能排除「窗口自己在动」。
  `PrintWindow` 会强制重画，**抓不到残影**；PowerShell 不感知 DPI（本机 125%），必须先
  `SetProcessDpiAwarenessContext(-4)`，否则 `GetWindowRect`（逻辑）与 `CopyFromScreen`（物理）错位。
- **主窗：无此问题**（静置图 vs 强制重绘图 **0 / 2 038 761** 差距像素）。原因：主窗控件是纯色块 + Anchor 伸缩，
  没有会移动的 1px 自绘描边，陈旧像素与周围同色，看不出来。
- **测速窗：有**（同一病根、另一种外观）。`BenchForm` 的自绘内容是**按当前 `ClientSize` 全幅重算**的
  （结果表空态文案由 `_grid.Paint` 居中画、曲线网格线由 `OnCurvePaint` 按宽铺满），而 Windows 缩放只重画
  新露出的窄带 → 旧位置的内容没人擦。实测把窗宽从 1368 拖到 2068 后，空态文案停在放大前的中心 **x=700**
  （静置 3 秒不变，A2 对照完全一致），强制全量重绘才回到 **x=1037**（窗宽中点 1034），
  且曲线区出现重影文本 + 双份网格线。
- **修法**：`BenchForm.cs` 构造函数接线处加一行 `Resize += (_, _) => Invalidate(true);`（`OnLoad` 里的
  一次性布局不动）。修后同样跑上面的比对：**0 / 2 682 196**，空态文案三张图都在 x=1037。
  残留的 19 px 差异出现在 x=10, y 458..476（日志框光标闪烁），**在 A2 对照组里同样出现**，非残影。
- **文档**：`docs/ui/aux-forms.md` §1 共同规矩加「缩放重绘」一行、§2 `BenchForm` 补实测数据、§5 排查清单加一行。
- **提交**：见紧随其后的 commit（只含 `BenchForm.cs` 一行 + 文档）。

---

## 2026-10-17 — 修缩放残影（梳齿白条）+ 曲线保留但值归零

- **来源**：用户原话「我发现改变窗体大小时瓷砖内会出现白条，看看这是什么原因。还有曲线还是要保留，但相当于曲线的值归零」。
- **白条根因（不是拖动残影，是真没重绘）**：Windows 缩放窗口时只把「新露出来」的窄带标记成待重绘，
  瓷砖（`Panel` 子窗口）挪走后留下的旧描边没人擦，屏幕上就是一片梳齿状竖条，**松手静置也不消**。
  修法是 `MonitorForm.Designer.cs` 的 `InitializeComponent` 里加 `root.Resize += (_, _) => root.Invalidate(true);`
  —— 每次布局完把整棵子树全量失效（`Invalidate(true)` 递归子控件），16 块瓷砖各自重画一遍。
- **抓这类 bug 的方法（重要）**：`PrintWindow(hwnd, hdc, 2)` 会**强制窗口重画**，把本该重绘却没重绘的像素
  当场补上，所以缩放类残影用它抓等于没抓。必须 `Graphics.CopyFromScreen` 抓真实屏幕像素，
  并且**用 `MoveWindow` 连续小幅放大模拟拖动**，拖动途中 + 静置 3 秒后各抓一张：静置那张还有残留才是真 bug。
- **曲线归零**：`MonitorForm.cs` 三条速度曲线（`T_TPS` / `T_PREFILL` / `T_DRAFT`）改为
  「有读数但非实时 → 喂 `0`」—— 时间轴继续走、线落到基线；只有「从没读到过」才是 null（记断点）。
  数值行仍留旧数（灰显 + `上次`），两者口径不同是刻意的。为让曲线行复用判据，
  `pfStale` 与 `dLive` 从 `switch` 分支里提到外面。
- **验证**：`dotnet build LlmLauncher/LlmLauncher.csproj` 0 错误 0 警告；
  同一段 `MoveWindow` 连续放大脚本，修复前后各抓一次真实屏幕图 —— 修复前拖动途中与静置 3 秒后都是梳齿，
  修复后拖动途中即干净（静置只会更干净，因为它不再有拖动作业在改尺寸）。
- **未覆盖**：曲线归零这条分支没被真引擎输出跑到（要从「生成中」走到「停下」才会出现），
  只做了代码路径核对；`0` 值在 `History`/`Bar` 里的渲染本身已被 CPU 占用等瓷砖（空闲时就是 0）长期验证。

---

- **来源**：用户原话「实时生成速度等，不要在模型空闲时立马清掉，像strata一样保留」。
- **改动**：`MonitorForm.cs` 里「实时生成速度 / prefill 速度 / draft 命中」三条读数，
  把「一停就写 `空闲`/`—`」的分支改成**继续显示最后一次读数**，只是转灰并把小字写成 `上次`
  （`LastRequest` 分支固定用 `CInfo` + `上一请求 · …`）。只有「从没读到过」才是 `—`。
- **依据**：`LiveGenParser` 从不把 `TokSPerSec`/`PrefillTokSPerSec`/`DraftPct` 置回 null
  （全文没有 `= null`），所以最后一次读数本来就在手里，清空纯属显示层自己丢掉。
- **曲线不跟着保留**：`SetBar` 在陈旧时仍传 `value: null` 记断点 ——
  数留在屏幕上、线在该秒断开，避免陈旧的线跟当前状态连成一条看似连续的曲线。
- **验证**：`dotnet build LlmLauncher/LlmLauncher.csproj` 0 错误 0 警告；
  逐条核对四个分支：`prefill`/`draft` 的 `SetValue` 现在都写成 `prefill is { } p1` / `draft is { } d` 形式，
  不存在「有值却渲染成 `—`」的路径；`LiveGenParser` 无清值赋值，故保留为真。

---

## 2026-10-17 — 监控窗瓷砖：小字挪到读数旁边，下沿让给曲线

- **来源**：用户原话「把每个瓷砖右下角的小字挪到上面大字的旁边，下方留出更多的空间给比例条，参考strata自带的版本」。
- **改动**：`MonitorForm.Designer.cs` 的 `MakeTile` —— 备注从小字行（原来钉在底行、`TextAlign=MiddleRight`）
  改为**与值同一行**紧贴值右边缘（`TextAlign=MiddleLeft`、`AutoEllipsis`）；`Bar` 不再固定 20px，
  而是「值底 +8」起、吃满瓷砖剩余高度。实测 900×760 下曲线从 20px 变 **44px**；
  行高下限随之从 100px 降到 ≈82px。`MonitorForm.cs` 的 `SetValue` 走 `TileBox.Reorder` 重排一次。
- **修掉一个真 bug**：值 `Label` 用 `AutoSize` 时宽度要等 `TextChanged` 走完才落定，
  在事件里读 `v.Right` 拿到的是旧宽度 —— 实测「GPU 利用率」的备注停在 22px 处，
  与大字叠成 `99.0 % %`（其余格子没撞上这个时序所以正常，差点当成偶发）。
  改为 `AutoSize=false` + `TextRenderer.MeasureText` 现量宽度，量完立刻定位，不依赖事件先后。
- **验证**：`dotnet build LlmLauncher/LlmLauncher.csproj` 0 错误 0 警告；
  `PrintWindow` 实拍 + `EnumChildWindows/GetWindowRect` 抓控件真实矩形，
  确认每块瓷砖「备注左边缘 > 值右边缘」、曲线高 44、客户区 900×760 内 16 块瓷砖无裁切
  （最后一排 581..691、状态行 700、副标题 726，留 12px 底边距）。

---

## 2026-10-17 — 监控窗瓷砖按器件分行

- **来源**：用户原话「优化一下摆放顺序，CPU的放在第一行，GPU的放在第二行，第三行依次放显存，内存，磁盘」。
- **改动**：只重排 `MonitorForm.Designer.cs` 的 `Add(root, 标题, 下标, 列, 行)` 调用 ——
  行 1 = CPU 占用/温度/功耗，行 2 = GPU 利用率/温度/功耗，行 3 = 显存/内存/磁盘读
  （原先 CPU 与 GPU 在两行里交错，同一行放着「CPU 占用 + 内存」和「GPU 利用率」，量不同类没法比）。
  **瓷砖下标不动**（下标只用于 `SetValue/SetBar/SetNote` 取值，与位置无关），`MonitorForm.cs` 零改动，
  瓷砖总数仍是 16、窗体尺寸不变。
- **验证**：`dotnet build LlmLauncher/LlmLauncher.csproj` 0 错误 0 警告；
  列出 16 条 `Add` 调用的「标题 ↔ 下标」对，确认下标无重复无遗漏、顺序与要求一致。

---

## 2026-10-14 — 监控窗搬入 Strata 面板读数（第一步：硬件与状态）

- **来源**：用户原话「我现在安装的 strata 引擎里有自带的监控面板，你看看他这些是怎么实现的，
  看能不能搬到我们的启动器测速里面来，先给个方案吧」；随后收口为
  「搬到监控窗，测速窗不用加也行，但监控窗要全加上」，批准后开工。
- **调研结论**：Strata 面板三层 —— `serve/telemetry.py`（daemon 线程 1s 采样，ctypes 直连 `nvml.dll`
  + psutil）→ `serve/server.py` 的 `metrics()` 聚合成 `GET /metrics` JSON → `serve/web/app.js` 自己
  画 sparkline。**不抄 telemetry.py**：启动器已有 LHM，直接读 `/metrics` JSON 即可。
- **新增 `LlmLauncher.Core/Monitor/EngineMetrics.cs`**：后台线程每秒 `GET /metrics`
  （**必须带 `Accept: application/json`**，否则引擎回 Prometheus 文本），失败整帧置空并退避 5s。
  只补 LHM 拿不到的部分：模型状态/阶段、上下文占用、专家缓存、PCIe 代数宽度与吞吐、磁盘吞吐、功耗上限。
- **`MonitorForm` 由 12 块瓷砖（2 列 × 6 行，640×740）改为 16 块（3 列 × 8 行，900×760）**：
  新增跨三列的「模型状态」横幅（状态 + 进度条 + 阶段文字）、磁盘读、上下文填充、PCIe；
  显存 note 改显示专家缓存，GPU 功耗按引擎自报上限画占比。
  **行高下限从 96px 抬到 100px**（曲线高 20 后曲线顶降到 `H-48`，必须 ≥ 值 Label 底 52）。
- **`Bar` 扩成两用**：比例填充 + 60 点 sparkline（`History` 环形缓冲，UI 侧自攒）；
  有曲线时填充压暗到 alpha 70 让折线浮上来；`value` 为 null 的那一秒记断点，不拉到 0。
- **第三路可缺失**：非 strata 引擎、服务未启动、端点没取到时对应瓷砖全显「—」，
  副标题追加一句说明，不影响硬件与实时两路。
- **端点不停死值**：`MonitorForm` 第 5 个实参是端点工厂，每次刷新现取 `_benchSnapshot` 的
  host/port/apiKey，端点变了才重建轮询线程。进程一退立刻撤下（不沿用死进程的读数）。
- **明确不做**：不搬「最近请求」表格（列为第二步）；不改测速窗。
- **验证**：`dotnet build LlmLauncher/LlmLauncher.csproj` 0 错误 0 警告；
  `EngineMetrics` 用假 `/metrics` 服务单文件实测 —— 字段映射正确、
  `Accept: application/json` 分支正确、服务停掉后 `Available=False` 不沿用旧帧；
  监控窗用 `PrintWindow(hwnd, hdc, 2)` 抓真窗口并读 `Label.Text` 确认 16 块瓷砖与底栏文字。

---

## 2026-10-13 — 新增引擎：Cyber-Strata（`cyber-on-strata-beta-v3-20261010`）

- **来源**：用户原话「我又安装了一个引擎，现在修改我的配置文件，让我可以在我的启动器中使用
  `C:\Local_Llm\engines\cyber-on-strata-beta-v3-20261010`」，并提供源码仓库
  `github.com/1314521gjy/cyber-on-strata`（分发包不含 python 前端）。
- **改动**：`config.json` 引擎表加第 7 条 `cyber-strata`（`模型格式 = cyber`、`exe路径` 指向包内新写的
  转发壳 `run-strata.bat`、`模型参数 = --config`、`默认参数` 用端口 **8091** 与 `strata` 分开）；
  `config.json.example` 同步；文档 `reference/config.md` §2、`modules/discovery.md`、`modules/launch.md` 更新。
  **C# 侧零改动** —— 引擎表由配置驱动。
- **为什么单列一条引擎而不是挂到现有 `strata` 下**：上游那份 serve 层在 `--native` 下硬拒 `--no-ple`，
  而这个模型（`qwen35moe`）没有 PLE n-gram 表，必须 `--no-ple`（否则引擎索要 `--ple-gguf`
  并静默改变所有下游数字）。两个引擎必须各自扫各自的运行配置，故用独立扩展名 `.cyber`。
- **包外落地（不进仓库）**：`run-strata.bat`（转发到 `_src\cyber-on-strata-main\serve\server.py`，
  复用 `Strata-main` 的 `.venv`，两者 `requirements.txt` 钉同一批版本）；
  运行配置 `C:\Local_Llm\models\cyber\cyber-tiel-coder-35b-a3b.cyber`
  （`args` 取包内 `本机调优结论-20261013.md`：`-Reserve 500 -Context 16384 -Prefill 4096 -Workers 4
  -Affinity all -PcieFrac 0.35`，外加两条硬性项 `--no-ple`、`--kv-resident 0`，且不开 `--mtp` 草稿器）。
- **踩过的坑（值得记）**：一度判定「这个构建没有 serve」，因为试的是 `strata.exe serve --help`
  —— `--serve` 是**选项不是子命令**，`strata.exe generate --help` 里才有一堆 `--serve:` 开头的条目。
  分发包 README 说的「本包不含服务端」指的是**不带 python 前端**，不是引擎没有 `--serve`。
- **验证**：`dotnet build LlmLauncher/LlmLauncher.csproj` 0 错误 0 警告；
  端到端实跑 `run-strata.bat --engine strata --config <运行配置> --host 127.0.0.1 --port 8091`：
  `GET /health` → `{"status":"ok","max_context":16384,"model":"cyber-tiel-coder-35b-a3b","loaded":true}`；
  `GET /v1/models` 返回该 `model_name`；`POST /v1/chat/completions` 真答一次
  （prompt 195 tok / 313.8 tok/s，completion 15 tok / 55.1 tok/s，`finish_reason=stop`）。

## 2026-10-11 — 修复：监控窗进度条整条看不见（行高不够被值 Label 盖掉）

- **来源**：用户原话「我发现原来类似进度条的图形化显示余量和占用没有了，现在给他加回来吧」。
- **排查**：先怀疑代码被删 —— `git log` 逐提交扫 `class Bar`，从引入它的 `79fd299`
  到 HEAD 一直在 `MonitorForm.Designer.cs` 里，`f035cb8` 删死代码也没动它。**代码没被删**。
  于是实测运行中的窗体（`PrintWindow(hwnd, hdc, 2)` 截图 + 枚举子控件取真实坐标），
  量出瓷砖行高与各控件矩形，才发现是渲染问题。
- **根因**：`d062d7c` 把瓷砖改成纵向自适应（备注贴底、条在其上、值在标题与条之间居中），
  但没跟着抬高窗体，`ClientSize` 仍是 640×600。此时行高只有 78px，`bar.Top` 被钳到
  标题底(26)后落进值 Label 的矩形(30..56)内；值 Label 是不透明底且 z 序在上，
  重绘时用父面板底色把条整个抹掉 —— 屏幕上一条都看不到。阈值：条顶 `H-40` 必须 ≥ 值底 56
  → 行高 ≥ 96px。
- **改动**：`MonitorForm.Designer.cs` 的 `ClientSize` 640×600 → 640×740（实测行高 ~101）、
  `MinimumSize` 560×560 → 560×778（窗口尺寸含边框，锁住下限，否则用户一缩条又会消失）；
  补注释写明 96px 这个阈值与「改纵向堆叠要一起改窗体尺寸」。
- **文档**：`monitor.md` 与 `aux-forms.md` 更新尺寸、修正瓷砖结构的过期数值
  （`BorderC`→`BorderStrong`、12,6/12,24/12,52 高 6/12,60 → 12,8/12,26/12,54 高 10/12,68）、
  补 96px 行高下限与真因；`aux-forms.md` 排查清单加一行。
- **验证**：`dotnet build` 0 错误 0 警告；重开窗体实测 640×740 与强制缩到最小 560×778
  两种尺寸下进度条均正常显示（CPU/内存/GPU/显存/温度五格有值，功耗/速度/存活时间按设计仍隐藏）。

## 2026-10-11 — 文档去历史化：现行文档不再堆「已处理过的问题」

- **来源**：用户原话「再优化一下文档，将已经处理过的问题移除，不要在文档里面堆满不要的东西」。
- **问题**：现行文档（`AGENTS.md` / `docs/reference/` / `docs/modules/` / `docs/ui/` / `docs/decisions.md`）
  里混着大量修复事故叙述 —— 日期、commit hash、实测统计数字、`旧版曾…` / `原先…现已…` / `已废弃` / `不要重犯`。
  这些已归本流水账管，留在现行文档里只是噪音。
- **改动**（11 个文件，+79 / −98 行；本文件与 `history/` 未动）：
  - `decisions.md`：删「测试（历史）」「文档拆分（2026-10-10）」「评审修复范围（2026-10-10）✅ 修十项」
    三条**已完成**记录（保留其中「❌ 不做」的用户裁决）；§4 未决项压成一行；`R1–R8` 笔误改回 `R1–R7`。
  - `architecture.md`：技术选型表「测试（已移除）」改写成现行事实；删「原零 NuGet 卖点被打破」「此前两处
    CS8602」「历史上 `engines/ninfer/` 下曾有两个 exe」。
  - `bench.md`：删「GPU 采样已移除」整段（改写为「测速窗不采 GPU 数」）、`b36246a` 起 CSV 错位修复整条、
    白皮书 600 vs 184 tok/s 等实测数字；「裁剪必须在写入器释放之后」由事故叙述改为条件式告诫。
  - `main-form.md`：删 `logs/engine-20261010-155557.log`、37 毫秒、11 个参数文件 9 个用 8080、
    退出码统计、「O(n²) 已废弃」、着色前后统计（绿 86 → 28）等实测记录；判据本身全部保留。
  - `launch.md` / `monitor.md` / `config.md` / `params.md` / `aux-forms.md`：删日期戳与「（2026-10-10 修复）」
    尾注；`params.md` 顺手删掉 `HasFile` 表里的**重复行**。
  - `AGENTS.md`：「无未决项」括号里的实测经过删掉；`Tests/` 一条只留现行约束（行数 58，仍 ≤100）。
- **保留**：全部已知坑 / 铁律 / 排查清单 / 风险对策，以及不涉及修复史的设计 why（正则不 `^` 锚定、
  传感器 `null` 不用 0 顶替、`.txt` 与默认参数二选一、`Exited` 带 `userRequested`、日志文件名带毫秒、
  `SetCompatibleTextRenderingDefault` 顺序、`ready` 前导空格、`Fill` 先加入盖住浮动 Label 等）。
  一条信息「修完就不用再读」才删；「以后改这块代码读到能避免重犯」一律留。
- **自查**：`docs/README.md` 防漂检查一 / 检查二、围栏块 ≤20 行三项均 0 输出；`> 校对：` 戳零改动
  （R5：本次只改文档、没动源码，戳不变）；`dotnet build` 0 错误 0 警告。

---

## 2026-10-11 — 更正：「打开参数文件」改回走系统默认程序，不点名记事本

- **来源**：用户原话「让他弹这个框就行，你不要指定打开软件」。
- **上一版的错误**：我在上一条里把「点名 `notepad.exe`」当成了必要措施，理由是 `.strata` / `.json` 没有
  文件关联、`UseShellExecute` 会弹「你要如何打开这个文件？」。**弹框本身不是问题** —— 用户要的正是
  「没关联就弹框让我自己选」。我擅自替用户决定了编辑器，属于越界。
- **改动**：删掉 `OpenInNotepad`，配置类引擎与其他引擎统一走 `OpenFile`（`UseShellExecute = true`）。
  `Engine.ModelIsConfigFile` 仍然保留 —— 它解决的是「strata 不该提示新建 .txt」这个真问题。
- **用户已自行关联**：`HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.strata\UserChoice`
  = `Applications\notepad++.exe`（`.json` 同）；可执行文件 `C:\Program Files (x86)\Notepad++\notepad++.exe` 存在。
- **实测**：`dotnet build` 0 错误 0 警告；反射驱动真实 `MainForm`（选 Strata → 选模型 → 调 `OnOpenParamClick`）
  → Notepad++ 进程标题 `C:\Local_Llm\models\strata\swift-iq2_xs.strata - Notepad++`，状态栏
  「已打开参数文件：swift-iq2_xs.strata」，**无任何对话框**。

---

## 2026-10-11 — 配置类引擎的「打开参数文件」直接开模型本体（strata）

- **来源**：用户原话「在选择 strata 引擎时，点击打开参数文件，帮我直接定位到实际对应的 config 参数，不要弹新建 txt 的框」。
- **问题**：strata 的参数在模型文件（`swift-iq2_xs.strata`，就是一份 JSON）里，没有同名 `.txt`；
  原逻辑见 `_selModel.HasParamFile == false` 就弹「是否打开所在文件夹 / 请新建 X.txt」—— 对 strata 是误导，
  那个 `.txt` 它根本不读。
- **改动**：
  - `LlmLauncher.Core/Data/Engine.cs` 新增 `ModelIsConfigFile => ModelArgFlag == "--config"`。
    **判据取自 flag，不按引擎名/格式名判** —— 与既有 `IsLlamaFamily` 同一原则。
  - `MainForm.OnOpenParamClick` 先分支：`_selEngine is { ModelIsConfigFile: true }` → 直接开 `_selModel.Path`。
  - 参数卡的无参数分支也照实说（「参数在该文件内：顶层采样键 + args 数组；改完需重启引擎」），
    不再显示「无同名 .txt → 使用引擎默认参数」。
- **为什么用记事本而不是文件关联**：本机 `.strata` 与 `.json` **都没有**文件关联（`assoc` 查证），
  `UseShellExecute` 会弹 Windows 的「你要如何打开这个文件？」选择框 —— 又是一个要避开的框。
  记事本每台 Windows 都有，故 `OpenInNotepad` 点名 `notepad.exe`。其余引擎的 `.txt` 有关联，仍走 `OpenFile`。
- **实测**：`dotnet build` 0 错误 0 警告；走真实 `ConfigService` + `EngineService` + `ModelService` 验证
  `strata.ModelIsConfigFile == true`、扫到 1 个模型且 `HasParamFile == false`；
  复刻启动方式起 notepad，窗口标题实测 `swift-iq2_xs.strata - Notepad`。

---

## 2026-10-11 — LiveGenParser 加 Strata 规则（监控窗实时 tok/s 亮起来）

- **来源**：用户原话「改 LiveGenParser.cs（加 strata 规则）吧」。
- **根因**：上一轮我已更正「`STRATA_REQUEST_LINES=1` 能救实时读数」是错的 —— 行本来就到得了启动器，
  缺的是解析规则。`LiveGenParser` 只认 llama.cpp 的 `n_gen=..., tg_3s=...` 与 NInfer 的 `| decode X tok/s`。
- **改动（仅 `LlmLauncher.Core/Monitor/LiveGenParser.cs`）**：在 `FeedLlama` 里并列加两条 Strata 正则
  （Strata 属 llama 族，格式串与 llama.cpp 无交集，故并列不冲突）：
  - 进度行 → 实时 tok/s（标 `Live`）：`[strata] thinking: 12 of max 48 tokens, 15.7 tok/s, 3 s`。
    phase 段用 `.*?` 吸收（`writing a tool call: <名>` 含冒号）。
  - 请求末行 → prefill（标 `LastRequest`）：`[strata] request prompt 58 cached 0 ... prefill 10.6 tok/s`，
    需 `STRATA_REQUEST_LINES=1` 才打；token 数取 `prompt − cached`。
- **故意不匹配的**：`[strata] done: 120 tokens in 10 s (20.0 tok/s)` —— 无 `of max` 结构，是全程均值
  而非瞬时窗口，命中会覆盖掉最后一条实时读数。
- **取不到的**：Strata 的 draft 命中率只在 HTTP 响应 `timings.draft_n/draft_n_accepted` 里，
  控制台行不含 → 面板该瓷砖恒为 `—`（引擎不吐，不是解析失败）。
- **实测**：`dotnet build` 0 错误 0 警告；`LiveGenParser` 静态自检新增 7 条 Strata 断言全过；
  起真引擎（`--port 8099`）发一次 chat 请求，把抓到的 11 条真实 `[strata]` stdout 行喂进解析器 ——
  `thinking`/`answering` 各条 → `Live`（17.3 / 16.2 / 13.7 / 15.0 / 16.7 tok/s），
  非读数行（starting/mapping/filling/almost ready/reading the prompt）与 `done` 行均不误命中。

---

## 2026-10-11 — 接入 Strata 引擎（纯配置，零 C# 改动）

- **来源**：用户原话「我想在我的启动器中使用这个引擎 `C:\Local_Llm\engines\strata`，你看看需要怎么修改配置」。
- **结论**：不需要改代码。引擎表是配置驱动的，新增一条 `strata` 即可；引擎本体形态与已有 5 条不同，
  靠三处配置形状吸收（见 [`reference/config.md`](reference/config.md) §2）。
- **为什么 `exe路径` 是 `.bat`**：strata 对外的是 python 前端 `serve\server.py`（C++ 引擎 `engine\strata.exe`
  由它自己 `popen` 拉起），而 python 要求脚本路径在参数最前（`python serve\server.py <args>`），
  `模型参数` 塞不进那个位置。故在引擎目录放转发壳 `run-strata.bat`
  （`cd /d "%~dp0"` + `.venv\Scripts\python.exe serve\server.py %*`），把启动器给的参数原样接在后面。
- **`.bat` 能当 exe 是实测结论，不是推断**：`ProcessStartInfo`（`UseShellExecute=false` +
  `ArgumentList` + UTF8 重定向 + `WorkingDirectory`）跑 `.bat` 时参数逐个到达、退出码透传、cwd 生效。
  中途一个 PowerShell 5.1 探针报「参数全丢」，是**该版本没有 `ArgumentList` 属性**造成的假阴性，已推翻。
- **「模型」= 引擎自己的运行配置 JSON**：把 `strata-swift-iq2_xs.json` 复制进 `模型目录` 并改名为
  `.strata`（`ModelService` 按 `*.{模型格式}` 扫，`server.py` 只按 JSON 解析，换名无碍），
  故 `模型参数` = `--config`。
- **`--host`/`--port` 必须进 `默认参数`**：`server.py` 的 `--port` 是 CLI 参数，**没有从 config 读 `port`
  的分支**（`cfg["port"]` 只给网页用）。同时 `LaunchProbe.FindHostPort` 只认参数里的 `--host`/`--port`，
  缺一个测速窗就整窗不可用。
- **测速可用、实时 tok/s 不可用**：`模型格式 = strata` ⇒ `IsLlamaFamily = true` ⇒ 测速窗会发
  `stream_options.include_usage`（strata 忽略未知键，不报错）并读响应里的 `usage` 与 `timings`
  （字段名与 llama.cpp 相同）→ 来源显示「响应 timings」。
  监控窗实时读数为空，原因是 `LiveGenParser` 缺规则而非行没到：引擎子进程的 stdout 确实被吞、
  但 `server.py` 自己的 stdout 会实时打 `[strata] thinking: 12 of max 48 tokens, 15.7 tok/s, 3 s`
  （实测启动器能抓到），只是它既不匹配 llama.cpp 的 `n_gen=..., tg_3s=...`，也不匹配 NInfer 的
  `| decode X tok/s`。要亮起来得给 `LiveGenParser` 加一条 strata 正则。
  **`STRATA_REQUEST_LINES=1` 不解决此事**（初稿写反，同日更正）：该环境变量经启动器 `EnvBtn`
  注入是通的，`[strata] request prompt ... decode Y tok/s` 行也确实会打，但同样不匹配任何现有正则。
- **实测（本机）**：
  ① 构建 `dotnet build LlmLauncher/LlmLauncher.csproj` → 0 错误 0 警告（改动前后各一次）；
  ② 转发链探针 —— 用启动器真实参数顺序跑 `.bat`，`EXIT=0` 且 `server.py` 正常解析参数；
  ③ 端到端 —— 用 exe 副本（各自 config.json，绕开单实例锁）经 UI 启动：引擎下拉 `Strata`、
     模型下拉 `strata/swift-iq2_xs`、状态行「服务已就绪（127.0.0.1:8080）」、
     `GET /v1/models` 返回 `swift-1.5-iq2_xs`（`n_ctx` 131072）、点「停止」后 python 进程归零且端口不再应答。
- **只接了可跑的那一份**：`strata-coder-iq1_m.json` 的 `--native` 指向 `Strata-data\models\coder-IQ1_M\`，
  该目录本机不存在，故未接入。
- **文档同步**：`AGENTS.md` 引擎表 5 → 6 条；`reference/config.md` §1/§2 增补 `strata` 一节；
  `architecture.md`「两种格式」→「三种」；`modules/discovery.md` 格式枚举；`modules/launch.md` 命令构建表。

## 2026-10-10 — 底栏/托盘「网页对话」：用系统浏览器打开引擎自带 WebUI

- **来源**：用户原话「我想增加一个打开浏览器的功能，在启动模型之后可以点击打开对应API的网页对话」。
- **实现**：底栏最左新增 `WebBtn`（96×28 幽灵按钮，`MainForm.Designer.cs`），托盘新增动态项
  `_trayWeb`，两者都走 `MainForm.cs:OnWebClick` → `Process.Start(new ProcessStartInfo(url){UseShellExecute=true})`
  （与「打开参数文件」同一套写法）。
- **地址来源**：新增纯函数 `LlmLauncher.Core/Launch/LaunchProbe.cs:WebUiUrl(host, port)`
  → `http://{host}:{port}/`。host/port 取**启动快照** `_benchSnapshot`，与测速同源，不现读下拉。
- **为什么就是 `GET /`**：实探 5 个引擎的 `--help` —— llama.cpp 的 `--webui` 默认 enabled；
  NInfer 的 `--no-webui` 不传即内嵌提供。实测 `llama-server --api-key 1111` 启动后
  `GET /` 返回 **200 + HTML**（WebUI 静态前端），而 `/v1/models` 无 key 返回 **401**、带 key 返回 200。
  故地址**不带 api-key**：浏览器侧 WebUI 不需要它，且写进地址栏等于留在浏览器历史里。
- **可用性判据**：底栏灰字 `busy && _benchSnapshot != null`；托盘 `Enabled` 同判据
  （缩托盘时状态行看不见，托盘必须自己置灰，不能靠守卫写状态行）。
- **边界**：`0.0.0.0`/`::` 回退 `127.0.0.1`（监听全部网卡 ≠ 浏览器连得上）；IPv6 字面量加方括号。
- **不判服务是否就绪**：探活只是状态行提示（`ProbeReadyAsync`），进程可能还在加载权重，
  此时浏览器报连不上、刷新即可 —— 不为此多存一份就绪状态。
- **实测**：`WebUiUrl` 8 个用例（回环/localhost/`0.0.0.0`/`::`/`[::]`/`::1`/局域网 IP/换端口）全过；
  UI 自动化端到端 —— 启动 `llama_cpp_CPU` + `small/Spark-X2.5-4B-Q8_0`（`.txt` 写 `--port 8080`），
  点「网页对话」后 Edge 收到命令行 `--single-argument http://127.0.0.1:8080/`，状态行显示
  「已打开网页对话（http://127.0.0.1:8080/）」；未启动时点击只提示、不开浏览器。
  build 0 错误 0 警告。

## 2026-10-10 — 参数卡/日志井正文左内边距（不再贴窗体左缘）

- **来源**：用户原话「启动命令的消息框内容是一直贴左边框，看起来不好看，左边留点空」。
- **根因**：`ParamBox` / `LogBox` 都是**满宽**井（`Location.X = 0`，为的是共用同一条左右基准、
  两条竖滚动条对齐 —— 这是先前刻意改回来的），所以正文从 x≈0 起排，
  实测 125% DPI 下首个文字像素在 **x=12**，比自己的标题（x=34）还靠左 22px。
- **修法**：给**文字**加内边距，不动控件几何 —— `SelectionIndent = LogicalToDeviceUnits(16)`。
  - `ParamBox`：`MainForm.cs` `UpdateParamCard()` 里 `SelectAll()` 后设一次（正文整体重写）。
  - `LogBox`：`OnLogLine()` 里**逐行**设。缩进是**段落**格式，新 `AppendText` 的行不继承上一次的
    缩进，必须每行设 —— 与紧邻的 `SelectionColor` 同一个位置、同一个道理。
  - 用 `LogicalToDeviceUnits` 而非写死像素，125%/150% 下缩放的才是同一个视觉边距。
- **为什么不挪控件**：右移控件会破坏「参数井/日志井同一条左右基准」这条已记档的布局约束。
- **副作用**：无。缩进是段落格式不是空格，`LogBox.Text`、导出、`Find`、按行裁切的字符索引都不受影响。
- **实测**：两个井的正文左内边距 12 → **30px**（右侧原有 9px 不变），与各自标题（32~34px）齐平。

## 2026-10-10 — UI 改版：三窗体可读性与空态（UI 设计师规格书落地）

- **来源**：用户原话「查看这个项目的UI设计，优化一下设计，让其更美观和易用」→ UI 设计师（expert）
  实算对比度后给规格书 → 逐条落地。
- **实算出的问题**：`BorderC #2a303b` 对 `FormBg` 对比度仅 **1.40**（面板边、分隔条、表格网格、
  瓷砖描边等于没画）；主按钮字色 `#f5f7fa` 压 `#238636` 仅 **3.33**（不达 WCAG AA 4.5）；
  系统禁用态文字近黑 `#070a0c` 压 `Surface` 仅 **1.15**（完全不可读）。
- **落地**：新增 `BodyC #a3adbb`（正文级 7.13）、`Raise/RaiseHi/RaiseLo`（幽灵按钮三态）、
  `BorderStrong #3a4453`（容器轮廓 1.89）、`TrackC #232a35`（监控进度条轨道）；
  `BorderC` 降级为表格内部细横线；主按钮字色改纯白（4.63）。按钮分主/次/幽灵三档。
- **禁用态**：`StartBtn` / 测速窗 `_runBtn` 不再用 `Enabled = false`（禁用态字不可读），
  改手工降级 `BackColor` + `ForeColor`。
- **空态**：主窗日志加 `LogHintLbl`（压在 `LogBox` 上的浮动 Label）；测速窗结果表与曲线区
  居中画提示、无行时曲线区收到 96px；监控窗瓷砖纵向自适应。
- **踩到的坑**：`RichTextBox` 是原生控件，**`Paint` 事件里画的东西看不见**（会被原生重绘擦掉）——
  空态提示只能叠独立 Label，且 `BackColor` 要用 `Well` 而非 `Transparent`（透明透出的是父面板色）。
- **不做**（收益低于维护成本）：自绘圆角/阴影、动画、自定义标题栏、结果表斑马纹、瓷砖渐变底。

## 2026-10-10 — 修复：技术方案评审团 12 项落地（含 3 项已复现缺陷）

- **来源**：用户原话「看看我这个项目，看看有没有什么需要修复和优化的点」→ 专家团（架构 / 安全 / 验收）
  三份回传 → 用户逐项裁决「按顺序开始修复，需要我确认的弹窗让我选择」。
  commit `184b065`。
- **已复现缺陷**：
  ① `ConfigService.Load` 对 `引擎`/`模型`/`环境变量`/`默认参数` 都有 `??=` 兜底，**唯独漏 `测速`**；
     显式 `"测速": null` → `Benchmark` 为 null 且 Warnings 为空 → 测速窗 `Math.Clamp(_cfg.Rounds,…)` NRE。
     本机 `config.json` 无该节点，故从未触发。补 `cfg.Benchmark ??= new()`。
  ② `BuildArgs` 二选一只看 `param.HasFile`，不看 `Args.Count` → 0 字节 / 全注释 `.txt` 会把
     `--host/--port/--ngl` 整体吞掉、只剩 `-m <模型>`（引擎退到自身默认端口，测速/监控都拿不到 host/port）。
     本机 10 个 `.txt` 无 0 字节文件，未触发。判据改 `HasFile && Args.Count > 0`，`MainForm` 侧同源。
  ③ `BenchForm.OnRunClick` 从不清 `_results`（5 处引用无一处 Clear）→ 第二次跑表格行累积、曲线错位。
- **潜在风险**：`Engine.IsLlamaFamily` 收敛引擎族双判据（原先测速窗按「名字含 llama」、
  监控窗按 `ModelFormat`）；KV 池容量改由主窗边收边解析并显式传入（原先从可能被裁切/清空的
  日志快照里找，找不到静默退回 16384）；`ModelService` 补 `Warnings`（原先 `catch { return res; }`
  静默，与 `EngineService`/`ConfigService` 策略不一致）；两套日志着色合并为 `LogClassify`；
  日志文件名加 `-fff`（秒级粒度下「停止后立刻重启」会撞名并把上次日志截掉）；`MainForm`
  5 个静态纯函数外搬 `LaunchProbe`；`ConfigService` 线程约定写入类注释；删 `--cors` 4 处。
- **关键判断**：着色合并**不能只取一份** —— 测速窗缺 llama.cpp 单字母级别（`E srv`/`W common`）
  与 ` ready` 前导空格两条判据，直接采信它会让 12 条错误/警告回退成灰、56 条 `decode-ready`
  心跳被着成绿。合并 = 主窗判据为主 + 并入测速窗独有的 `✗`/`⚠`/`取消`/`结束`/`复用生效`。
  同理 KV 池**必须**由主窗透传：测速窗后开，capacity 行早打过，回头解析必然依赖快照完整性。
- **不做**（用户裁决）：① `--api-key` / `[env]` 明文进日志 —— 纯本地单机运行，接受；
  ② 「停止后 1 秒内重启可能双实例」—— 不接受这种极限时序作为修复理由。
  两项均已实测确认存在（`logs/engine-*.log:3` 含 `--api-key 1111`、7 行 `[env] NINFER_*`），
  是**有意不修**，不是遗漏。另：`LlmLauncher.rar` 已解包扫描，**不含 key**，仅 7 个 NINFER_* 调优项。
- **配套**：删掉 `BenchmarkService.SnapshotLines()` —— KV 池解析搬去主窗后它零调用方，
  留着就是注释说谎（原文写「BenchForm 开窗时用它解析 capacity」）。
- **验证**：`dotnet build LlmLauncher/LlmLauncher.csproj` → 0 警告 0 错误；
  两份 JSON 经 `JSON.parse` 校验；`docs/` 防漂检查二（引用有效性）0 输出。
- **未做**：无实机运行验证（本机不便起 4090 负载）—— 所有修复均为代码路径级确认 + 编译通过。

## 2026-10-10 — 新增：托盘菜单扩展（监控 / 启停模型 / 日志目录 / config，气泡播报）

- **来源**：用户原话「托盘按钮也需要，增加点功能」——①监控（点击直接调出监控窗体，不调主窗体）
  ②启动和关闭模型。原先托盘菜单只有「显示主窗口 / 退出」两项。
- **改动**：菜单扩为「性能监控 / 启动模型·停止模型（动态项 `_trayToggle`）/ 打开日志目录 /
  打开 config.json / 显示主窗口 / 退出」，前两组之间用 `ToolStripSeparator` 分组。
  动态项文字与可用性由 `SetRunning()` 一并刷新（`busy || (选了引擎 && 选了模型)`）。
- **关键判断**：「性能监控」**不**先 `ShowFromTray()`。实测主窗 `Hide()` 或最小化时，
  子窗 `Show(owner)` 仍可见且在前台，所以从托盘开面板不会把主窗一起弹出来；
  同理从托盘启动时「确认启动」框（`MessageBox.Show(owner, …)`）也不会弹到看不见的地方。
- **配套**：新增 `MainWindowOutOfSight`（`!Visible || WindowState == Minimized`）守卫，
  气泡只在主窗看不见时才发 —— 主窗开着时状态行与日志就在眼前，弹气泡是噪音。
  播报点：启动成功、服务就绪（`ProbeReadyAsync` 的收尾）、停止完成、引擎自行退出
  （后者原先缩托盘时完全无感）。用户主动停的那次不报，避免与「已停止」重复。
  `ShowBalloon` 加可选 `icon` 参数（异常退出用 `ToolTipIcon.Error`）。
- **实测**（反射驱动真实窗体，依赖从 `runtimes/win-x64/lib/net10.0/` 解析）：
  菜单项与顺序正确；未选模型 `启动模型/False`、选好后 `启动模型/True`、注入假进程后 `停止模型/True`；
  `OutOfSight` 在 Normal/最小化/`Hide()` 下分别为 False/True/True；主窗 `Hide()` 时点「性能监控」
  主窗仍 `Visible=False` 而监控窗 `Visible=True`；隐藏时点「停止模型」气泡 = `[已停止 | 引擎已停止，显存已释放]`。
- **未做**：托盘测速项（用户明确作废）；托盘切模型 / 重扫（主窗才看得清参数，托盘做不完整反而误导）。

## 2026-10-10 — 改进：关闭窗口对话框按钮改为「最小化 / 退出 / 取消」

- **症状**：点右上角 × 弹出的确认框按钮是「是/否/取消」，跟「缩小到托盘 / 退出程序」对不上，
  用户原话是「三个按钮信息不太明确」。
- **根因**：用的是 `MessageBoxButtons.YesNoCancel`，而 `MessageBox` **无法**自定义按钮文本。
- **改动**：改用 `TaskDialog`（`TaskDialogPage` + 三个 `TaskDialogButton`），按钮文本即动作。
  运行中再问一次「引擎仍在运行」的 `MessageBox` 用户未点名，保持原样。
- **坑**：`TaskDialogPage` 没有 `CancelButton` 属性，ESC / 右上角 × 归 `AllowCancel = true` 管，
  返回的是**静态** `TaskDialogButton.Cancel`（英文 `Cancel`）而不是自己 new 的「取消」按钮 ——
  判定漏了它会表现为「按 ESC 没反应」。
- **实测**：反射驱动真实窗体，三个按钮文本正确且落点正确（最小化→隐藏未销毁、退出→销毁、取消→窗口保留），
  发 ESC 也正确落到取消。

## 2026-10-10 — 修复：启动前不重读参数文件，记事本改完直接启动会跑旧参数

- **症状**：在记事本里改完同名 `.txt`、直接点「启动服务」（**不重选模型**）——确认框显示的命令
  和真正执行的命令都还是**改之前**的旧参数。改完再选一次模型才会生效，但没人知道要这么做。
- **根因**：`_selParam` 只在 `OnModelChanged` 里读一次，是**缓存快照**；`OnStartClick` 与
  `OnCopyClick` 都直接用它。「改完 .txt 就启动」是最常见的用法，恰好命中这条缓存。
- **改动**：收敛成唯一读取入口 `ReloadParam()`（读 `.txt` + 刷参数卡），
  在选中模型、`OnStartClick` 开头、`OnCopyClick` 开头各调一次。
- **实测**：改 `.txt` 后不重载仍为 `--ctx-size 4096`；调 `ReloadParam()` 后变为 `--ctx-size 8192 --temp 0.7`。

## 2026-10-10 — 修复：日志着色漏判引擎级别标记、误判心跳行为就绪

- **症状**：启动失败时的 `E srv` 错误行显示成普通灰、警告行同样不黄；
  反过来每 5 秒一次的 `throughput ... decode-ready` 心跳行被着成绿色，把「就绪」信号淹没。
- **根因**：`ClassifyLog` 只做关键词匹配。llama.cpp 在时间戳后打**单个大写级别字母**
  （`E srv` / `W common` / `I cmn`），关键词表覆盖不到 → 实测 2 条错误、10 条警告漏判。
  而就绪判据是 `line.Contains("ready")`，`decode-ready` 是心跳行的**指标名**而非就绪信号
  → 实测 86 条 throughput 行里 56 条被误着为绿。
- **改动**：新增行首 40 字符内的「空格 + 单字母 + 空格 + 小写子系统名」级别识别，
  **级别优先于关键词**（显式标 E 就是错误，哪怕正文没写 error）；就绪关键词由 `ready` 收紧为 ` ready`。
- **实测**：13 条真实/构造样例逐条核对正确；全量日志统计 绿 86 → 28、黄 12、红 5。

## 2026-10-10 — 修复：Tab 顺序与视觉相反；新增 Ctrl+F / F3 快捷键

- **症状**：键盘用户第一次按 Tab 落在**日志区**（页面中段），再往上跳到底部按钮、命令卡，
  最后才轮到最上面的引擎/模型下拉 —— 与视觉顺序正好相反。
- **根因**：`Controls.Add` 的加入顺序同时决定自动 `TabIndex`，而停靠面板**必须**按逆 z 序加入
  （`LogPanel` → `BottomPanel` → `CmdPanel` → `SelectPanel`，见布局铁律），自动编号因此天然是反的。
  全工程四个 Designer 里 `TabIndex` 字面量出现 **0 次**。`LogPanel` 内同样是 `LogBox` 先加、排在其 `LogHead` 之前。
- **改动**：四个面板与 `LogHead`/`LogBox` 显式指定 `TabIndex` 对齐视觉自上而下；
  `KeyPreview = true` + `OnMainKeyDown` 提供 `Ctrl+F`（聚焦查找框）/`F3`（找下一个）。
- **实测**：改前 Tab 序列从 `RichTextBox(LogBox)` 起步；改后从引擎下拉开始、自上而下走完。
  `AcceptButton`/`CancelButton` 仍为 null（主窗无「默认按钮」语义，属有意保留）。

## 2026-10-10 — 新增：日志查找、导出与日志目录入口

- **症状**：日志封顶 2000 行，靠肉眼找 `error` 不现实；`LogFile` 轮转保留的 10 个 `engine-*.log`
  在 UI 里**没有任何入口**能走到 —— 只有引擎输出里那一行路径提示。
- **改动**：日志头新增查找框（回车/F3 往下找、到底回绕，用 `RichTextBox.Find` 原生查找）、
  「导出」（当前 UI 缓冲存 `.txt`）、「日志目录」（打开 `logs/`）。
- **坑**：`LogBox.HideSelection` 必须置 `false` —— 命中时焦点还在查找框里，默认 `true` 会把高亮藏掉。
- **边界**：导出的是 **UI 缓冲**（封顶 2000 行、可被「清空」抹掉、混有 `[cmd]`/`[日志]` 界面行），
  `logs/` 下的落盘副本才是完整历史。日志为空时导出早退不弹框；`logs/` 不存在时退到程序根目录。

## 2026-10-10 — 新增：运行中在标题栏与托盘显示模型名

- **症状**：标题栏固定「本地大模型启动器」、托盘固定「大模型启动器」，模型名只活在 `_benchSnapshot` 里。
  运行期两个下拉不禁用，切走窗口或缩进托盘后就认不出跑的是哪个模型。
- **改动**：`MainForm` 新增 `_runningModelDisplay`（**独立字段** —— 参数文件没写 `--host/--port` 时
  `_benchSnapshot` 恒为 null 但引擎照跑，标题不能因此不显示）与 `UpdateTitle()`，由 `SetRunning()` 统一调用；
  启动成功时记下 `_selModel.Display`，`OnEngineExited` 清空后标题回落基础值。托盘 `Text` 同步。
- **顺带**：实测 `NotifyIcon.Text` 在 .NET 10 下**无 63 字符限制**（100 字符可设、回读一致），
  故不做截断 —— 原先按旧文档加截断是多余的。

## 2026-10-10 — 移除：测速的 GPU 采样

- **改动**：`BenchmarkRunner` 删掉 `GpuSample` / `GpuSummary` / `StartGpuSampler` / `StopGpuSampler` /
  `ParseGpuLine` 与 `_gpuProc` / `_gpuGate` / `_gpuSamples`；`Run()` 的首尾调用与「全部结束」行的
  GPU 摘要一并去掉。`BenchForm` 删掉「GPU采样」复选框（含布局行、级别解锁、`BenchOptions` 传参三处）。
- **理由**：GPU 数据与性能监控窗重复 —— `SystemSampler` 用进程内传感器就能拿显存/温度/功耗/利用率，
  不必再为测速单开一个 `nvidia-smi -l 1` 子进程（还要处理 stderr 排空与收尾 Kill）。
  要看 GPU 就在测速时并行开监控窗，见 [`modules/bench.md`](modules/bench.md) 与 [`modules/monitor.md`](modules/monitor.md)。
- **影响面**：只动测速窗与 `BenchmarkRunner`；`bench-history.csv` 的 17 列不变（GPU 汇总从来只进日志，不落 CSV）；
  监控窗、`SystemSampler`、`MainForm` 不受影响。

## 2026-10-10 — 新增：单实例保护（第二次启动唤回已有窗口）

- **症状**：没有这层保护时，两个实例能各自起一个引擎抢同一个 host:port（实测 37 毫秒即 bind 失败），
  也会并发写 `bench-history.csv` / `ui-state.json` / `config.json.bak`。
- **改动**：`Program.cs` 在 `Application.Run` 前建 `Local\` 命名的 `Mutex` + `EventWaitHandle`；
  第二个实例 `Set()` 事件后**立即退出（退出码 0）**，首个实例的后台线程收到后 `BeginInvoke(ShowFromTray)`。
  名字按 **exe 路径的 SHA256 前 16 位**取 —— 同一个 exe 只许跑一个，另建副本互不影响。
  `MainForm.ShowFromTray()` 由 `private` 改 `public`（唤醒复用；否则双击图标「没反应」）。
- **顺带修掉一个真 bug**：`SetCompatibleTextRenderingDefault(false)` 原本排在 `SetColorMode(Dark)` **之后**，
  导致第二个实例在这行抛 `InvalidOperationException`（「只能在创建第一个 IWin32Window 之前调用」）
  并带 `0xE0434352` 退出。改回模板默认顺序（`SetCompatibleTextRenderingDefault` 在前）后消失。
  **只有第二个实例复现，单实例启动一直正常** —— 这也是它此前没被发现的原因。
- **验证**：构建 0 警告 0 错误；实例2 退出码 `0`、实例1 存活、进程数恒为 1；
  最小化实例1 后起实例2 → 主窗被唤回（`IsIconic` 由 `true` 变 `false`）。
- **影响面**：只动 `Program.cs` + `MainForm.ShowFromTray` 可见性，不改任何既有交互。

---

## 2026-10-10 — 确认：CPU 温度/功耗在管理员下可显示（唯一未决项关闭）

- **结论**：用户提权实测确认，以管理员运行时可正常读出 CPU 温度与功耗
  （本机 PawnIO 2.0.1.0 + `LibreHardwareMonitorLib` 0.9.6）。**项目至此无未决项。**
- **不再需要**：更新 PawnIO 驱动、改 `SystemSampler` 的 PawnIO 通道、给面板加「读不到温度」的额外降级路径。
- **保留不变**：`> 0` 守卫仍必须留 —— 它防的是「PawnIO 通道不通时 LHM 返回 0 而非 null」，
  与本次实测结论无关（非管理员运行时通道依然不通，仍需显示 `—` 而不是 `0 °C`）。
- **同步**：`AGENTS.md` 当前状态、[`decisions.md`](decisions.md) 已定项 10 与 §4、
  [`modules/monitor.md`](modules/monitor.md) 的 `>0` 守卫说明、[`history/tests-and-order.md`](history/tests-and-order.md)。

---

## 2026-10-10 — 新增：端口被占用时给出可执行的替代方案

- **症状**：参数文件写的端口被占用时，确认框只多一行「⚠ 端口 8080 已被占用」，**不拦也不给替代**。
  用户只能启动后从引擎日志反推（实测 `logs/engine-20261010-155557.log` 启动 **37 毫秒**即
  `couldn't bind HTTP server socket ... port: 8080` 退出）。11 个参数文件里 9 个用 8080，是最高频故障。
- **改动**：
  - `LauncherService.BuildArgs` / `Preview` / `Start` 增加可选参数 `int? portOverride`（默认 null）：
    **替换**最后一个 `--port` 的值，没有该 flag 才追加。**替换而非追加** —— 追加会留下两个 `--port`，
    最终哪个生效取决于引擎的解析实现，不是可依赖的契约。
  - `MainForm.FindFreePort(host, from)`：从 `from+1` 起试到 `+50`，返回确实空闲的端口；找不到返回
    null（提示里就不提替代端口，绝不编一个可能也不空闲的号）。
  - `MainForm.OccupierOf(port)`：`netstat -ano -p TCP` 解析出「进程名 (PID N)」。**状态在第 4 列、
    PID 在第 5 列** —— 不能拿行尾判状态（行尾是 PID）。失败静默返回 null（只丢占用者，不丢换端口）。
  - 占用时弹「端口 N 已被占用（进程名 (PID)）→ 是否改用空闲端口 M 启动？」：**是** → 记 `portOverride`
    并用它重算命令行（确认框与实际启动同源）；**否** → 仍按原端口启动。只改这一次，**不写回 `.txt`**。
- **验证**：反射驱动真实产物 9 项全过 —— override 替换且 `--port` 只出现 1 次、无 `--port` 时追加、
  重复 `--port` 只改最后一个、`Preview` 同源；`IsPortFree`/`FindFreePort` 对真实占用端口行为正确；
  `OccupierOf` 对当前 LISTENING 端口认出正确 PID、对 TIME_WAIT 端口返回 null 不误报。
  端到端：`Start(..., portOverride: 9911)` → `[cmd]` 行与子进程**实际收到**的参数都是 9911，无 8080。
- **影响面**：`LauncherService.cs`（BuildArgs/Preview/Start 各加一个可选参数，旧调用点行为不变）、
  `MainForm.cs`（OnStartClick 端口分支 + 两个新静态方法）。

---

## 2026-10-10 — 修复：主动停止被误判为引擎失败

- **症状**：每次按「停止」，状态点转红 +「引擎已退出（代码 1），详见日志」，红点留到下次启动。
- **根因**：引擎被 `taskkill` 杀掉时退出代码同样是 **1**（实测 `logs/` 全部 10 个日志退出码都是 1，
  含 4 次跑满 5–40 分钟、末尾仍是正常 `throughput … running 0` 心跳的长会话）。而
  `MainForm.OnEngineExited` 只看 `code != 0` 就判红，且不检查 `OnStopClick` 的 `_stopping` 标志。
- **修复**：`Exited` 由 `Action<int>` 改为 `Action<int, bool>`，第二参 `userRequested` 表示
  「这次退出是我方 `Stop()` 杀的」。`LauncherService` 用 `_stopRequestedFor` 按 **Process 实例**
  标记（不用布尔量：旧进程的 `Exited` 晚到会把新进程的崩溃误判成主动停止），登记在 `Stop()` 动手杀
  **之前**（`Exited` 可能早于 taskkill 返回）。`MainForm` 判据改为 `failed = !userRequested && code != 0`。
- **验证**：反射驱动真实产物两条路径 —— 主动停止（`cmd.exe` 跑批处理，`Stop()`）→ `code=1,
  userRequested=true`，UI 不判红；真崩溃（`exit /b 3` 自退，不调 `Stop()`）→ `code=3,
  userRequested=false`，仍判红。
- **影响面**：`LauncherService.cs`（事件签名 + 停止标记）、`MainForm.cs`（`OnEngineExited`）。
- 日志里的 `[done]` 行仍记**真实退出码**（排障要原始值），只在主动停止时追加「（用户请求停止）」。

---

## 2026-10-10 — 修复：测速历史裁剪从未生效（写入器未释放就重写同一文件）

- **症状**：`bench-history.csv` 已达 75 行 / 14 次运行，而配置 `historyRuns` 默认 10；老格式时间戳
  （`2026/10/9 15:17`）残留 56 行；空时间戳脏行仍在。即 `TrimHistoryFile` 承诺的**裁剪、时间归一、
  丢脏行三项全部没发生**，且文件无上限增长。
- **根因**：`AppendHistoryCsv` 用 `using var w = new StreamWriter(path, …)` 把写入器留在方法作用域，
  却在**同一作用域内**调 `TrimHistoryFile`；后者 `File.WriteAllLines(path, …)` 撞上未释放的句柄抛
  `IOException`（`The process cannot access the file … because it is being used by another process.`），
  被 `TrimHistoryFile` 自身的 `catch { }` 吞掉。已用 PowerShell 与反射调用真实产物两条路径复现。
- **修复**：写入器收进 `using (…) { … }` 块，裁剪移到块外；`TrimHistoryFile` 由 `void` 改为返回失败
  原因（空串 = 成功），调用点把非空原因写进日志 —— 同类静默失效不再无声。
- **验证**：对真实文件副本调用修复后产物 —— 数据行 75 → 51、唯一运行 13 → 10、脏行清除、
  老格式 56 → 0；旧顺序对照仍返回「文件正由另一进程使用」。
- **影响面**：仅 `LlmLauncher.Core/Bench/BenchmarkRunner.cs`；存量 `bench-history.csv`
  在下次测速落盘时自动被这次重写修正。

---

## 2026-10-10 — 引擎与模型移出仓库，仓库只留启动器本身

- **背景（用户要求）**：仓库里混着 192G `engines/` 与 98G `models/`，「工作区里应当只有启动器这个项目本身」。
  用户指定新根 `C:\Local_Llm`。
- **执行**：`engines/` `models/` 同卷 rename 到 `C:\Local_Llm\`（瞬间完成，非复制）。迁移后核对：5 个引擎 exe
  全部仍在、5 个 `.ninfer` + 5 个非 mmproj `.gguf` 计数与体积不变。
- **配置**：`LlmLauncher/config.json` 与进 git 的 `config.json.example` 各 16 处 `C:\llm-launcher\...`
  改为 `C:\Local_Llm\...`（三个目录键 + 5 条 `exe路径`）。`engines/strata/Strata-main/` 下 8 个自引用文本文件
  同步改根（两个历史 `.log` 留着不动）。
- **模型 `.txt` 不用手改**：`ParamService.ResolveByTail` 按「相对路径尾」匹配重写绝对路径，旧根失效也能自愈
  —— 用 Python 复刻该算法扫过全部 `.txt` 验证：`C:\llama.cpp\...` 与 `C:\llm-launcher\models\...` 两类旧根
  均正确重写到 `C:\Local_Llm\...`。唯一没重写的是 `kvmem/` 那个 mmproj 参数，它的路径多了一段 `models\`
  （迁移前就解析不到，**非本次回归**），且 `.txt` 是只读设计，不改。
- **文档同步**：`AGENTS.md`（新增「引擎与模型不在仓库内」一条 + Git 条改写）、`docs/architecture.md`
  （目标第 1/2 条、分层图、结构树删掉 `engines/` `models/` 两行、exe 定位后补一段说明）、
  `docs/reference/config.md`（`引擎目录` 示例路径、exe 重名举例）、`docs/reference/params.md`
  （§2.4 的「旧路径存在」论据已失效，改为「旧根都已不存在」）、`docs/decisions.md`（已定项 6）。
- **`.gitignore` 不动**：`engines/` `models/` 两条规则保留，作用从「忽略这两个目录」变成「防止大文件被误放回仓库」。
- 验证：`dotnet build` 0 警告 0 错误；防漂检查一/检查二 0 输出；R1/R3/R7 通过。

---

## 2026-10-10 — `config.json` 移出 git，改由模板 `config.json.example` 进入

- **背景**：`docs/reference/config.md` §0 一直写「（**进 git**，不复制到输出目录）」，但 `.gitignore` 里
  `/LlmLauncher/config.json` 已把它排除（且该行**重复了两遍**），`git ls-files` 实测未命中 —— 文档与仓库状态
  互相矛盾，且新克隆者没有配置也没有模板，首跑只能看到空引擎列表。
- **决策（用户拍板方案 B）**：`config.json` **不进 git**（理由：含各引擎 exe 的本机绝对路径，随机器而变）；
  新增进 git 的模板 `LlmLauncher/config.json.example`，含完整 5 条引擎表结构 + 绝对路径示例 + 中文注释说明。
- 首次克隆流程：`copy LlmLauncher\config.json.example LlmLauncher\config.json`。已写进 `AGENTS.md` 与 `config.md`。
- 缺失不崩：`ConfigService.Load` 找不到文件只记 `Warnings` 并按空配置继续，**不抛异常**（既有行为，未改代码）。
- `.gitignore` 清掉重复行，并把该条移入带注释的独立小节。
- **已知代价（写进 `config.md`）**：防漂检查一按 `git diff -- LlmLauncher/` 筛选，**不在 git 的文件永远不进
  它的视野** —— 改了 `config.json` 的引擎表而没同步文档，检查一不会报。缓解：改配置时顺手同步
  `config.json.example`（它在 git 里，改它会触发检查一）与 `config.md` §2 的快照表。
- 文档同步：`AGENTS.md`（配置条 + 当前状态）、`docs/architecture.md`（结构树 + 旁生文件表）、
  `docs/reference/config.md` §0。
- **顺带修掉检查一的一个真缺陷**：它原先固定跑 `git diff -- "$c"..HEAD -- LlmLauncher/`，即**比对整个工程**
  而不是每页声明的 `覆盖源码` —— 于是 `config.json` 一进一出就让**全部 9 页**同时误报（本次实测：自 `4570ac3`
  以来**没有任何 `.cs` 变过**，报的 9 页全是假阳性）。改为按每页 `覆盖源码` 解析出路径集再 diff，
  `全局` 页才落到整个 `LlmLauncher/`。副作用：不在 git 的文件（`config.json`）不会出现在 `git diff` 里，
  故 `config.md` 的 `覆盖源码` 补列进 git 的模板 `config.json.example`，`校对` 推进到 `077202b`。
  反向验证过：把 `config.md` 校对戳退回 `4570ac3` 时它能正确报出 `config.json.example`（非空转）。
- 验证：`dotnet build` 0 警告 0 错误；`git check-ignore` 确认 `config.json` 被忽略、`config.json.example`
  不被忽略；模板与真配置逐键比对 —— 三个目录键与 `引擎` 节点**完全一致**，`模型` 节点按设计留空；
  模板注释由 `ConfigService` 的 `ReadCommentHandling=Skip` 兼容（与真配置同一套解析路径）；
  R1/R3、检查一、检查二均 0 输出。

## 2026-10-10 — 三个附属窗按 MainForm 范式拆出 Designer

- `23c9468` BenchForm、`af5a626` MonitorForm、`4570ac3` EnvDialog：各拆成「功能层 `.cs` + 界面层
  `.Designer.cs`」，与 `MainForm` 同构。**纯结构拆分，零行为改动**，三次提交各自独立可回滚。
- 拆出去的：主题色/字体常量、控件字段、控件工厂（`MakeBtn` / `StyleNum` / `MakeTile` / `Add`）、
  `TileBox` / `Bar` 自绘控件、`InitializeComponent`、`BuildGrid`。
  留在功能层的：事件接线、测速流程、日志裁切、结果表填充、曲线绘制、每秒采样刷新、`Parse` / `Edit`。
- 构造范式统一为「第一句 `InitializeComponent()`，之后只做依赖注入与事件接线」；随模型/引擎变的
  `Text` 仍留在功能层构造里设。
- 踩坑：控件字段**不能 `readonly`** —— `InitializeComponent` 不是构造函数，赋只读字段报 CS0191
  （`MonitorForm._statusLbl` / `_subLbl` 已去掉 `readonly`）。
- 布局自适应逻辑（`OnLoad` 的 `FitToWorkArea` / `LayoutGridArea` / `LayoutOptionRows`）留在功能层：
  它读 `DeviceDpi` 与实测控件宽度，不是静态界面定义。
- 文档同步：`ui/aux-forms.md` 的「全部纯代码建窗体」作废，改为「功能层 + 界面层」并补上只读字段坑；
  `architecture.md` 工程结构树、`modules/bench.md`、`modules/monitor.md`、`README.md` 清单同步补
  `.Designer.cs`；全部在册文档校对戳推进到 `4570ac3`。

## 2026-10-10 — 3.功能实现/ 按模块再分五层

- `ff8dba1` 12 个服务纯 `git mv` 分入五个模块子目录，**0 行代码改动**：
  `1.配置与状态/`（ConfigService · UiState）、`2.引擎与模型/`（EngineService · ModelService · ParamService）、
  `3.启动与日志/`（LauncherService · LogFile）、`4.测速基准/`（BenchmarkService · BenchmarkRunner · CorpusGen）、
  `5.性能监控/`（SystemSampler · LiveGenParser）。
- 分组口径不是新发明的：直接对齐 `docs/modules/` 已有的四个主题文档（discovery / launch / bench /
  monitor）+ 配置状态，**代码树与文档边界一一对应**，改某功能时看哪个目录、读哪篇文档不用再翻译一次。
- 检查二的正则字符类同步修好：旧的 `LlmLauncher/[A-Za-z/]+\.cs` 匹配不到中文目录，会把这类引用
  **静默漏检**（漏检的检查等于不存在）；改为 `[^ `））、，]+` 后能真正覆盖。

## 2026-10-10 — 源码目录重排（窗体 / 全局变量 / 功能实现）

- `aac1afb` 21 个源文件纯 `git mv` 分入三个中文目录，**0 行代码改动**：
  `1.窗体界面/`（MainForm.cs · MainForm.Designer.cs · MainForm.resx · BenchForm.cs · MonitorForm.cs · EnvDialog.cs）、
  `2.全局变量/`（原 `Data/` 的 Engine.cs · Model.cs · Param.cs）、
  `3.功能实现/`（原 `Core/` 的 12 个服务）。
- 为什么能零改动：SDK 风格工程按 `**/*.cs` 通配，目录名与 namespace 无绑定；`Program.cs` 与窗体
  全用 `using LlmLauncher.Core/Data`，无一处按路径字符串加载源码目录。
- namespace 保持不变（`LlmLauncher` / `LlmLauncher.Core` / `LlmLauncher.Data`）—— 改 namespace 只会
  拖出 21 处声明 + 7 处 using 的纯噪音，且与目录名无绑定关系。
- `LlmLauncher/` 根只留 `Program.cs` 与运行时文件（`config.json` / `ui-state.json` /
  `bench-history.csv` / `logs/`）：这些是 `ConfigService.AppRoot` 的定位基准，不能跟源码进子目录。
- 文档同步：10 篇 live 文档的源码路径改为新目录，`校对` 全部指向 `aac1afb`；
  `docs/history/tests-and-order.md` 保持冻结不动（历史记录，仍写旧路径是正确的）。

## 2026-10-10 — 文档拆分

- `543fc39` 抽出本文件；`AGENTS.md` 重写为入口（55 行，含文档地图 / 硬性规定 / 当前状态 / 已知坑）；
  新建 `docs/README.md`（索引 + 规则 R1–R8 + 两段防漂检查脚本，零新依赖）。
- `8d867d6` 新建 `docs/architecture.md`（目标与边界、分层、工程结构、技术栈、端到端流程、范围清单）。
- `5a8b31f` 新建 `docs/reference/config.md`、`docs/reference/params.md`。
- `6695dd8` 新建 `docs/modules/{discovery,launch,bench,monitor}.md` 与 `docs/ui/{main-form,aux-forms}.md`；
  同时从 `design-technical.md` 删除 5 段源码副本（`Data/` 三实体 + `EngineService` + `ModelService`）。
- `800b8db` 再删 6 段源码副本（`ConfigService` / `ParamService` / `LauncherService` / `SystemSampler` /
  `LiveGenParser` / `MainForm`），全部换成指向 `docs/` 的一行指针。
- `2ebb091` 新建 `docs/decisions.md`（错误处理 + 风险表单一来源 + 已定项）与
  `docs/history/tests-and-order.md`（已失效的 `Tests/` 计划与 11 步实现顺序，冻结）；
  源码里 8 处 `§` 引用改为指向 `docs/` 路径（其中 3 处是**外部白皮书**引用，已标注「未入库」）。
- 本次：删除 `design.md` 与 `design-technical.md`（不留 stub）；`.gitignore` 补 `config.json.bak*` 通配。
- `7986cb2` **独立提交**：`config.json` 引擎表补全（`llama_cpp` 拆 CUDA/CPU、新增 `Kvmem_NInfer_SSS`、
  钉死各 `exe路径`、补齐默认参数与 `NINFER_*` 环境变量）。该改动在拆分开始前已在工作区未提交，
  拆分第 1 步的 `git add -A` 误将其卷入 docs 提交，事后已拆出为独立提交。

**拆分理由**：臃肿来自**内容形态**而非归类方式。原文 2913 行里 1528 行（49% 字节）是对 `LlmLauncher/**/*.cs`
的整段照抄，其中 `MainForm.cs` 块与真实源码相似度仅 0.808（已缺 168 行）—— 副本必然漂移。
所以先减重（删副本改指针）→ 再按读者分层（入口 / 规格 / 模块 / 归档）→ 最后上防漂规则 R1–R8。

> ⚠️ **教训（删块脚本）**：批量删除围栏代码块时**必须每次现场重新扫描 fence 边界**。
> 首次脚本用「反向切片替换」算好行号后，第二次调用时行号已漂移，抛 `KeyError: 2036` 且部分替换残留。
>
> ⚠️ **教训（提交范围）**：**不要用 `git add -A` 提交文档改动** —— 工作区里可能躺着与本次无关的
> 未提交改动（本次是 `config.json` 与一个运行时 `config.json.bak-<时间戳>`）。应逐个点名 `git add <路径>`。

---


## 2026-10-10 — 性能监控窗

（参考 `denjhang/llama-monitor`，但**不移植 Python**：只取「常驻采样 + 面板」形态）

- `7fbc942` **打破零 NuGet**（用户明确放行）：加 `LibreHardwareMonitorLib` + `Core/SystemSampler.cs`
  （后台线程每秒读 CPU/内存/GPU 传感器，`Read()` 加锁取最近帧；读不到的项一律 `null`，绝不用 0 顶替）。
  **版本必须 ≥0.9.6**：0.9.5 用 `\\.\PawnIO` 打不开 PawnIO 2.x 设备，CPU 温度/功耗恒 0（管理员也一样）；
  0.9.6 改用 `\\?\GLOBALROOT\Device\PawnIO`（上游 commit `7caca8877` "Fix for new PawnIO release. (#2222)"）。
  **教训**：LHM 不 P/Invoke `PawnIOLib.dll`，它直接 `CreateFile` 设备 + `DeviceIoControl` 载入内嵌 `.bin`
  模块 —— 「预加载 PawnIOLib.dll 就能修」是错方向（实测 `NativeLibrary.TryLoad` 成功但温度仍 0）。
- `da4b9ec` `Core/LiveGenParser.cs`：解析引擎控制台行拿实时读数。llama.cpp 取 `n_gen = N, tg = X t/s,
  tg_3s = Y t/s`（用近 3 秒窗口 `tg_3s`，比全程均值 `tg` 贴近「现在多快」）；NInfer 取
  `throughput | 5.0s | decode X tok/s | ...`。**正则一律不 `^` 锚定**（引擎行带时间戳+级别前缀）。
- `0b9dc11` `MonitorForm.cs`（纯代码建窗，同 `BenchForm`/`EnvDialog` 先例）+ 底栏「监控」按钮接线。
  与「测速」不同：**面板不依赖服务**，未启动也能看 CPU/内存/GPU。
- `79fd299` 进度条余量显示 + CPU 温度/功耗瓷砖 + 模型存活时间（`LauncherService` 新增 `StartedAt`/`Uptime`）。
  进度条只画**有天然上限**的 6 项（CPU占用/内存/CPU温度/GPU利用率/显存/GPU温度）——功耗/速度/存活时间
  没有上限，画空槽会被读成「0%」。`SystemSampler` 对 CPU 温度/功耗加 `>0` 守卫：PawnIO 通道不通时
  LHM 返回 **0 而非 null**，0 °C/0 W 对在跑的 CPU 不可能，按读不到处理。
- `cb94403` 加 prefill 速度瓷砖、draft 下移、模型存活时间去掉跨列改等宽等高（共 12 块瓷砖）。
  **prefill 的实时性两个引擎族都拿不到**：llama.cpp 只在请求结束行给 `prompt eval time = ...`（实测 9k
  token 长 prompt 全程无中间进度行，`prompt processing` 那条格式串存在但不打印）→ 标 `LastRequest`；
  NInfer 在 5s 窗口行里给 → 标 `Live`。面板按 Freshness 分别措辞。
- `37b743f` draft/prefill 的限定词（`上一请求 · 101/102`、`1,177 tok`）放 note 小字行，**数值行只放数值** ——
  数值行加长会被 `AutoEllipsis` 截成 `99.0 %（上一请...`。
- 三块实时瓷砖（tok/s / prefill / draft）统一带 `!_launch.IsRunning` 守卫：服务一停立刻撤下读数，
  不等 6s 过期窗口 —— 否则 `LastRequest` 读数会挂在死进程上冒充现状。
- **未决**：CPU 温度在管理员下能否显示，需用户提权实测（本机 PawnIO 2.0.1.0；若仍为 `—` 则下一步是
  更新 PawnIO 驱动）。draft 解析未经真实投机解码验证（本机 `speculative` 恒 false）。
- **验证方法教训**：`Control.DrawToBitmap` 会漏画后加入/自绘控件（进度条会拍成空白），改用
  `PrintWindow(hwnd, hdc, 2)` 抓真窗口；判定 UI 读数必须读控件真实文本，不能靠截图肉眼判断。

## 2026-10-08 — P1 批次

（用户答复「历史保留最近 10 次 / 不做试聊 / 无分发需求，其余按你想法来」后落地）

- `50f551f` 历史测速只保留最近 **10 次运行**（`config.json`「测速.historyRuns」，0 = 不裁；同时间戳 =
  同一次运行）。顺带修三处：一次运行原先**逐行**取 `DateTime.Now`，跨秒即被切成两次运行
  （存量实测 `20:30:53` 一行 + `20:30:54` 五行）；同一列两种时间写法（103 行 `2026/10/8 9:41` +
  12 行 `2026-10-08 20:30:54`）会让 Excel 排序失真，现统一归一；脏行判据是**时间列为空**而非
  「没有逗号」（`,,,,,,` 逗号一个不少）。存量文件已就地裁到 10 次（129 行 → 55 行，逐字段比对
  确认 0 行被篡改）。
- `d245daa` 空态给出路：参数卡加模型「大小: 1.94 GB · 2026-08-14」（**只在选中时** stat 一次，
  不在枚举阶段扫目录）；无同名 `.txt` 时询问「是否打开所在文件夹」；参数区新增常驻「打开配置」
  按钮 → `explorer /select` 定位 `config.json`。
- `1309e62` 引擎输出自动落盘：`Core/LogFile.cs`，一次启动 = `logs/engine-yyyyMMdd-HHmmss.log`
  （UTF-8 无 BOM、AutoFlush），只留最近 10 个；写盘在 LauncherService 的后台线程做，UI 线程不等磁盘。
- `ea36cfb` 测速进度「第 N/M 个场景」+ 长测结束托盘气泡通知（复用主窗已有 NotifyIcon，无新依赖）。

## 2026-10-08 — P0 批次

（评审后落地，每项独立 commit）

- `f2f0a14` 测速口径在**启动那一刻**定格为快照（引擎/显示名/模型/host/port）——原先点「测速」现读
  当前下拉，运行中改选会把另一个模型的显示名写进仍在跑的进程那几行（端口相同则完全静默）。
  参数卡「将执行」在快照模型≠当前选择时加注「重启后生效」。
- `43d65f1`/`769fdcd` 启动前端口占用预检（`TcpListener` try-listen）+ 启动后按代数探活 host:port
  （最多 30s，只改状态行；**探活失败不算启动失败**，两引擎健康端点未实测）。
- `8a0acbd` 配置/引擎类警告常驻状态栏（原被后续 SetStatus 覆盖）+ `StatusLbl` 改固定宽
  `AutoEllipsis` + 全文 ToolTip（原 `AutoSize` 会顶宽到文字全长、挤掉右侧按钮）。
- `71c3ae7` 跨重启记住上次引擎/模型（`Core/UiState.cs` + `ui-state.json`）。
- `8ebebdf` `SaveModelEnv` 写回前备份 `config.json.bak`。
- `91b2da8` 取消测速不再整批丢结果（`BenchmarkRunner.FlushHistory()`；取消行 `Rounds=0` 在 CSV 内过滤）。

## 2026-10-08 — 测速改独立窗口 + 优化批次

- 测速改为独立窗口（`BenchForm`，纯代码建窗）+ 三级基准矩阵（`BenchmarkRunner`/`CorpusGen`/
  `BenchmarkService`）；主窗只负责开窗与传参（引擎重启后启动代数不一致时会重建测速窗，防旧口径读数）。
  测速历史落在 `LlmLauncher/bench-history.csv`（AppRoot = config.json 所在目录；17 列含题面tok 与语料种子）。
- 优化批次：修复历史 CSV 列错位（`b36246a` 起数据行漏写题面tok 致整行相对表头左移一格，
  存量 24 行已脚本右移修复）；测速窗随引擎重启重建；`BenchmarkService` 改静态 HttpClient 连接池 +
  每请求 CTS 超时；测速窗过程日志封顶 2000 行；GPU 采样排空 stderr 防卡死。

## 2026-09-24 — 移除单测工程

- 零 NuGet 单测工程 `Tests/` 已按用户要求移除；此前单测命令为
  `dotnet run --project LlmLauncher/Tests/Tests.csproj`，退出码 0 = 全绿。
- 此后交付判据改为：`dotnet build LlmLauncher/LlmLauncher.csproj` 0 错误 + 功能验证。

## 阶段 1–7 完成

- 代码已实现并交付（原技术实现文档 §15 的阶段 1–7 全部完成，含集成验证）。
