# AGENTS.md — 项目说明书（AI 新对话优先读取）

## 项目
- 本地大模型启动器（C# Avalonia 12.1.6 + TKCode.Arc 1.3.0，.NET 10 / 10.0.401，x64；NuGet = Avalonia Windows-only 六包 + Arc 五包 + LHM 0.9.6，版本矩阵见 `docs/plan/ui-framework-migration.md` §2）
- 仓库根目录：`C:\llm-launcher`（**全英文路径**；中文路径会导致部分引擎读不到模型文件）
- **引擎与模型不在仓库内** —— 本机放在 `C:\Local_Llm\engines` / `C:\Local_Llm\models`，由 `config.json` 的 `引擎目录` / `模型目录` / `模板目录` 三个绝对路径键指向。仓库只留启动器本身
- 工程目录：`LlmLauncher.App/LlmLauncher.App.csproj`（exe，AssemblyName=LlmLauncher）、`LlmLauncher.Core/LlmLauncher.Core.csproj`（类库）；solution：`LlmLauncher.slnx`（仓库根）。旧 WinForms 工程已删除（AV-09c）
- 功能：图形化选择推理引擎 → 选择该引擎对应的模型（**模型卡片条**：格式 / 大小 / 参数档数在点选之前就看得见）→ 读取参数文件（同模型可有多套「参数档」，并可一键切回最近 5 组「引擎 + 模型 + 档」）→ 确认（含端口占用与显存预检）
  → 启动 → 流式日志（可按等级过滤、一键跳下一条错误；日志区顶上常驻**运行指标条**：解码 / prefill / draft 命中，每秒刷新，无实时读数写「—」）→ 停止；
  运行中可开独立测速窗（三级基准矩阵：快测/标准测/全面测 + 逐段速度曲线 + 历史趋势折线 + bench-history.csv 历史回归）；
  可开独立性能监控窗（CPU/内存/GPU/显存 占用与余量 + 温度/功耗 + 实时 tok/s + prefill 速度 + draft 命中 + 模型存活时间；
  磁盘读写与 PCIe 吞吐由本机采样（磁盘需管理员），引擎没启动也有；另读 `GET /metrics` 补模型状态与进度、上下文填充、专家缓存、PCIe 代数宽度 —— Strata 家族与 Basalt 默认提供 JSON；llama.cpp 可在启动参数带 `--metrics` 并显式配置 `metrics格式=prometheus`，只补瞬时速度与 KV 填充；未配置该端点的引擎对应格显「—」）
- 引擎表：由 `LlmLauncher.App/config.json` 的「引擎」节点驱动（字典，可任意增删）；模板示例 9 条 —— `llama_cpp_CUDA` / `llama_cpp_CPU` / `llama-kvmem_cpp`（`.gguf`）+ `Kvmem_NInfer_SSS` / `Kvmem_NInfer`（`.ninfer`）+ `strata`（`.strata`，`exe路径` 是转发壳 `run-strata.bat`）+ `cyber-strata`（`.cyber`）+ `basalt-main`（`.basalt`，v0.11.0 发行版）—— **一个条目驱动全部 .basalt 模型**：模型专属参数一律写进模型同名 `.txt` / `.档名.txt`，引擎默认参数只留通用最小集（Qwen4 / Gemma 4 都认的 30 个 token）；转发壳都补 `serve` 子命令，日志族/metrics 都有 basalt 专用解析；引擎↔模型按 `模型格式` 过滤对应。详见 [`docs/reference/config.md`](docs/reference/config.md)
- 配置：**全工程只有一份 `LlmLauncher.App/config.json`**（**不进 git**，不进输出目录）；运行时 `ConfigService` 从 exe 目录向上逐级定位
  - **首次克隆必做**：`copy LlmLauncher.App\config.json.example LlmLauncher.App\config.json`。模板进 git，真配置含各引擎 exe 的本机绝对路径、随机器而变，故不进。缺失不崩 —— 返回配置诊断并按空配置继续
  - `config.json` 对程序只读；「模型」环境变量写入 AppRoot 下 `runtime-overrides.json`（原子替换 + 单份 `.bak`），旧 `config.json` 的「模型」节点只读兼容
- 界面状态：`ui-state.json`（AppRoot 下，与 config.json 同目录）记住上次的引擎/模型选择，仅界面状态、丢了无害
- 参数文件：模型同名 `.txt`，每行一个参数，行首 `#` 为注释，只读（不改写）
- 文档：见下方「文档地图」；变更历史见 [`docs/CHANGELOG.md`](docs/CHANGELOG.md)
- Git：仓库已初始化（`main` 分支）；`.gitignore` 仍保留 `models/` `engines/` 规则，防止大文件被误放回仓库；`.temp/` 下的 UI 原型仅本地参考，不进仓库

## 硬性规定（必须遵守）
1. **每次改动后必须创建对应的 Git commit** — 便于追踪和回滚。
   - 改代码/文档后执行 `git add` + `git commit`，提交信息说明本次改动内容。
   - 不空提交、不攒多个改动混一个提交；改动可被独立回滚。
2. **每次改动后必须通过构建与功能验证，交付前确保验证通过**
   - 交付前 `dotnet build LlmLauncher.slnx` 必须 **0 错误 0 警告**（Core/App 各自 csproj 显式 `TreatWarningsAsErrors=true`；旧 Directory.Build.props 已随旧工程删除），且功能验证（引擎↔模型选择、参数读取、启动/停止）通过，方可算完成。
   - 单测工程 `Tests/` **不恢复**（用户要求）。
3. **文档不复制源码** — 见「文档规则」。

## 文档地图
- [`docs/README.md`](docs/README.md) — 文档索引 + 维护规则（**改文档前先读这个**）
- [`docs/architecture.md`](docs/architecture.md) — 目标与边界、技术栈、工程结构、端到端启动流程、技术选型
- [`docs/reference/config.md`](docs/reference/config.md) — `config.json` 全部键 + 定位规则
- [`docs/reference/params.md`](docs/reference/params.md) — 参数文件规格 + 规范化规则
- [`docs/reference/import-engine.md`](docs/reference/import-engine.md) — 新引擎 / 新模型导入流程与验证清单
- [`docs/modules/discovery.md`](docs/modules/discovery.md) — 后台目录快照、引擎/模型枚举与诊断
- [`docs/modules/launch.md`](docs/modules/launch.md) — 参数规范化与启动链
- [`docs/modules/bench.md`](docs/modules/bench.md) — 测速窗与三级基准矩阵
- [`docs/modules/monitor.md`](docs/modules/monitor.md) — 性能监控采样与实时读数解析
- [`docs/ui/main-form.md`](docs/ui/main-form.md) — 主窗布局与事件
- [`docs/ui/aux-forms.md`](docs/ui/aux-forms.md) — 附属窗口（测速/监控/环境变量）
- [`docs/decisions.md`](docs/decisions.md) — 错误处理、风险与对策、已定项
- [`docs/plan/manual-check.md`](docs/plan/manual-check.md) — 交付手工清单（自动化门禁跑不到的 UI/托盘/进程树路径）
- [`docs/plan/review-standard.md`](docs/plan/review-standard.md) — 评审标准（七维尺子 + 评审节奏）
- [`docs/plan/review-modules.md`](docs/plan/review-modules.md) — 评审模块清单、判据与基线快照
- [`docs/plan/review-2026-10-30.md`](docs/plan/review-2026-10-30.md) — 首轮全量评审评分卡（带日期快照，不随源码更新）
- [`docs/plan/architecture-refactor.md`](docs/plan/architecture-refactor.md) — 架构重构方案（历史基线，已被 UI 迁移取代）
- [`docs/plan/ui-framework-migration.md`](docs/plan/ui-framework-migration.md) — UI 框架迁移方案与 AV-00..10 状态（版本矩阵 / 控件映射 / 验收矩阵）
- [`docs/plan/ui-redesign.md`](docs/plan/ui-redesign.md) — 已实施并冻结的 Arc 操作台视觉、准备/运行双视图、附属窗规格与 UR-00..07 记录
- [`docs/plan/architecture-optimization.md`](docs/plan/architecture-optimization.md) — 架构与资源优化基线、AO-00..08 实施结果与 AO-09 冻结项
- [`docs/plan/bench-optimization.md`](docs/plan/bench-optimization.md) — 测速优化方案（调研结论 + 12 项差距 + BO-00..07 + 题集规格）
- [`docs/plan/monitor-optimization.md`](docs/plan/monitor-optimization.md) — 性能监控页优化方案（对标 Strata；MO-01..07，P0 三项 + 不做清单）
- [`docs/plan/ai-tuning-protocol.md`](docs/plan/ai-tuning-protocol.md) — AI 调参协议（新引擎 / 新模型 → 参数档：阶段 0..5、失败归因、任务与 CLI 契约）
- [`docs/plan/ui-review-2026-11-26.md`](docs/plan/ui-review-2026-11-26.md) — UI 复核报告（带日期快照，冻结）：15 条问题 + 专家裁决 + 实施顺序
- [`docs/plan/review-2026-11-26-implementation.md`](docs/plan/review-2026-11-26-implementation.md) — 实现复核报告（带日期快照，冻结）：12 张票 IR-01..12 + 实施顺序
- [`docs/plan/review-2026-12-14-implementation.md`](docs/plan/review-2026-12-14-implementation.md) — 实现复核快照（b4f1047）；继续修测速、参数诊断或监控缺陷前先读，按验收条件接手
- [`docs/CHANGELOG.md`](docs/CHANGELOG.md) — 变更流水账（历史，不代表当前）
- [`docs/research/feature-opportunities-2026-11-30.md`](docs/research/feature-opportunities-2026-11-30.md) — 在线功能机会调研（16 条想法 + 一手出处，带日期快照，冻结）
- [`docs/history/tests-and-order.md`](docs/history/tests-and-order.md) — 已失效的历史计划（冻结）

## 当前状态
- AR-01..09 已完成（AR-08 条件触发未启用），UI 迁移 AV-00..10 全部完成。
- 交付判据：`dotnet build LlmLauncher.slnx` **0 错误 0 警告** + 功能验证（引擎↔模型选择、参数读取、启动/停止）。
- 主窗五页（准备/运行/测速/监控/测试）已去掉页内标题条，页面身份由左侧导航承担；监控页「独立窗口」入口在页面右上（与独立壳置顶按钮同排，壳打开后自动隐藏）。测试页只读：顶部固定显示当前引擎/模型，并用「调参任务书 / 能力题集」两个分区切换；任务书可选中复制、右上「复制任务书」，不建 VM、不启动测试；题集用 Arc Accordion 按八类折叠展示 16 道固定题（默认展开第一类、可多开、可全部收起，题面/检查点/依据逐题可复制），只供人工判读，不自动执行/评分；复制结果用 Arc Toast 提示。
- 实现复核（2026-11-26）：IR-01..09、IR-11、IR-12 已实施；IR-10 的 Core `LogFeed` / `ParamSelectionReader` 抽取与自检已完成（9fa8d8b）。票面「VM <1500 行」与「其余保持原位」冲突，忽略行数门槛；日志 UI 手工路径仍按 [`docs/plan/manual-check.md`](docs/plan/manual-check.md) 第 5 项在交付前实测。门禁 `scripts/verify.ps1`。
- 架构重构历史以 `docs/plan/architecture-refactor.md` 为准（已被 UI 迁移取代）；历史验收矩阵见 `docs/plan/ui-framework-migration.md` §8/§10。
- UI 重构 UR-01..07 已完成；现行主窗/附属窗契约以 `docs/ui/main-form.md`、`docs/ui/aux-forms.md` 为准，设计基线冻结在 `docs/plan/ui-redesign.md`。
- 架构与资源优化 AO-00..08 已完成；AO-09（Trim/AOT）保持冻结，结果见 `docs/plan/architecture-optimization.md`。
- UI 框架迁移：AV-00..10 全部完成（5d468cf / 908cb44 / a73009d / abe0204 / 0753c23 / e85dc48 / 0511284 / 3dfd927 / 8078752 / 88a720d / 0ff68eb / 86a255e）。
- 运行时常驻旁生文件（均不进仓库）：`ui-state.json` / `runtime-overrides.json`（含 `.bak` / `.lock`）/ `logs/` / `bench-history.csv`；旧版本可能遗留 `config.json.bak*`。AppRoot 现为 config.json 所在目录：开发态 `LlmLauncher.App/`，发布态 exe 同目录。
- `config.json` 本身也不进仓库（含本机绝对路径），进的是模板 `LlmLauncher.App/config.json.example`。

## 已知坑（一句话版，详情见对应文档）
1. **LHM 必须 ≥0.9.6**：0.9.5 打不开 PawnIO 2.x，CPU 温度/功耗恒 0（管理员也一样）；且它不 P/Invoke `PawnIOLib.dll`，直接 `CreateFile` 设备 —— 「预加载 DLL 就能修」是错方向。
2. **解析引擎输出行的正则一律不 `^` 锚定** —— 引擎行带时间戳+级别前缀，锚定会静默失配。
3. **传感器读不到一律 `null`，绝不用 0 顶替**；CPU 温度/功耗额外加 `>0` 守卫（PawnIO 不通时 LHM 返回 0 而非 null）。
4. **测速口径在启动那一刻定格为快照** —— 运行中改选会把另一个模型的显示名写进仍在跑的进程那几行。
5. **UI 验证别靠截图肉眼判读** —— Win32 `PrintWindow(hwnd, hdc, 2)` + UIA 读 Avalonia 控件真实文本；仓库带 Low 完整性标签，托盘等外壳验证统一用 `C:\Temp` Medium 副本。
6. **LHM 的 `Ring0` 是进程级共享，`Computer.Close()` 是毒药** —— 同进程里还活着的、带 CPU 组的 `Computer` 之后每次 `Update()` 都抛 `NullReferenceException` 且**永不恢复**。所以显存预检那只 GPU 专用 `Computer` **只开一次、进程内复用、绝不 Close**（监控窗开着时点「启动服务」曾把面板永久打成整排「—」）。
7. **Lucide 绑定的 `Kind` 必须在 csproj 写 `<LucideIcon Include="..." />`** —— 否则 ARCL002 警告 + `TreatWarningsAsErrors` 直接构建失败。
8. **Arc `ChartSeries.Values` 缺值按 0** —— 监控 Bar 必须自绘，保留 `double?[]` 的 `null`=断线语义。
9. **`UiState` 全进程只 `Load` 一次并共享** —— App / 主窗 / 监控窗共用同一实例，避免整文件覆写互相覆盖。

## Agent skills

### Issue tracker

GitHub Issues（`zhusunzsw/llm-launcher`），通过 `gh` CLI 操作。 See `docs/agents/issue-tracker.md`.

### Triage labels

默认五角色标签：`needs-triage` / `needs-info` / `ready-for-agent` / `ready-for-human` / `wontfix`。 See `docs/agents/triage-labels.md`.

### Domain docs

single-context（一个仓库共用一份根目录的 GLOSSARY.md，架构决定放 docs/adr/）。 See `docs/agents/domain.md`.

> AI生成
