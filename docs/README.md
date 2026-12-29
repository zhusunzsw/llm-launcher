# 文档索引（docs/）

> 读者：所有人。**改任何文档之前先读这一页。**
> 覆盖源码：（无对应源码；本文只描述文档组织与规则）
> 校对：随 `AGENTS.md` 一同更新。

## 这是什么

本目录是 `llm-launcher` 的文档主体。顶层只有 [`AGENTS.md`](../AGENTS.md) 一个入口文件，其余全部在这里，按**读者**分四层：

| 层 | 目录 | 谁读 | 何时读 |
|---|---|---|---|
| 入口 | [`AGENTS.md`](../AGENTS.md) | AI 新对话 / 新接手的人 | 每次 |
| 规格 | `docs/reference/` | 要改配置、调参数的人 | 按需查阅 |
| 模块 | `docs/modules/`、`docs/ui/` | 要改某个功能的人 | 按需 |
| 协作 | `docs/agents/`、`docs/plan/` 流程页 | 操作 issue/triage、评审、交付的 AI / 维护者 | 按对应任务 |
| 归档 | `docs/history/`、[`CHANGELOG.md`](CHANGELOG.md) | 考古 / 追责 | 极少 |

## 文档清单

| 文件 | 状态 | 内容 | 覆盖源码 |
|---|---|---|---|
| [`architecture.md`](architecture.md) | 现行 | 目标与边界、技术栈与运行环境、工程结构树、端到端启动流程、技术选型、MPV 范围 | 全局（LlmLauncher.App/、LlmLauncher.Core/ 与 LlmLauncher.slnx） |
| [`reference/config.md`](reference/config.md) | 现行 | 唯一 `config.json` 键表与 schema、首启生成、只读导出快照；不抄引擎表/参数清单 | `LlmLauncher.Core/Config/{ConfigService,ConfigExport,StateDirectory,AtomicJson,RuntimeOverrideStore,UiState}.cs`、`LlmLauncher.Core/Logging/LoggingConfig.cs`、`LlmLauncher.Core/Data/EngineCapabilities.cs`、`LlmLauncher.App/config.json.example` |
| [`reference/params.md`](reference/params.md) | 现行 | 结构化参数档 schema、旧 `.txt` 导入与能力驱动规范化规则；不抄参数清单 | `LlmLauncher.Core/Catalog/{ParamService,ParamImportService}.cs`、`LlmLauncher.Core/Selection/ParamSelectionReader.cs`、`LlmLauncher.Core/Data/{Param,EngineCapabilities}.cs` |
| [`reference/import-engine.md`](reference/import-engine.md) | 现行 | **新引擎 / 新模型导入流程**：探针打法、能力选择、功能矩阵、验证清单 | `LlmLauncher.Core/Catalog/{CatalogService,CatalogSnapshot,EngineService,ModelService}.cs`、`LlmLauncher.Core/Data/EngineCapabilities.cs`、`LlmLauncher.Core/Launch/{LaunchProbe,LauncherService,EngineOutputHub}.cs`、`LlmLauncher.Core/Bench/BenchmarkService.cs`、`LlmLauncher.Core/Monitor/LiveGenParser.cs` |
| [`modules/discovery.md`](modules/discovery.md) | 现行 | 后台 CatalogSnapshot、EngineCapabilities、实体字段、目录枚举与结构化诊断 | `LlmLauncher.Core/Data/`、`LlmLauncher.Core/Catalog/{CatalogService,CatalogSnapshot,EngineService,ModelService}.cs` |
| [`modules/launch.md`](modules/launch.md) | 现行 | 参数规范化、启动链、RunId/ActiveRun、EngineOutputHub 与磁盘日志接线 | `LlmLauncher.Core/Catalog/ParamService.cs`、`LlmLauncher.Core/Launch/{LaunchPlan,LauncherService,EngineOutputHub,LogFile}.cs`、`LlmLauncher.App/ViewModels/MainViewModel.cs` |
| [`modules/client-connection.md`](modules/client-connection.md) | 现行 | 运行页连接卡、客户端预设（Open WebUI / Jan / Chatbox / Cherry Studio 等）、Base URL / 实际模型 ID / 密钥复制、调用示例、只读刷新与手动生成自检 | `LlmLauncher.App/ViewModels/ClientConnectionViewModel.cs`、`LlmLauncher.App/ViewModels/MainViewModel.ClientConnection.cs`、`LlmLauncher.App/Views/ClientConnectionPanel.axaml`、`LlmLauncher.App/Views/ClientConnectionPanel.axaml.cs`、`LlmLauncher.Core/Launch/ClientConnectionInfo.cs`、`LlmLauncher.Core/Launch/ClientConnectionPreset.cs`、`LlmLauncher.Core/Launch/ClientConnectionCheck.cs`、`LlmLauncher.Core/Launch/ClientConnectionCheck.SelfTest.cs`、`LlmLauncher.Core/Launch/EngineEndpoint.cs`、`LlmLauncher.App/ViewModels/MainViewModel.cs`、`LlmLauncher.App/Views/MainView.axaml`、`LlmLauncher.App/Program.cs` |
| [`modules/logging.md`](modules/logging.md) | 现行 | **日志体系单一事实源**：三类独立开关、默认值、运行覆盖、目录/轮转/清理、隐私、导出与降级 | `LlmLauncher.Core/Logging/{LoggingConfig,LogStorage,SoftwareLog}.cs`、`LlmLauncher.Core/Config/{ConfigService,RuntimeOverrideStore}.cs`、`LlmLauncher.Core/Launch/{LogFile,LauncherService,LaunchPlan}.cs`、`LlmLauncher.App/Services/{CrashLog,DialogService}.cs`、`LlmLauncher.App/App.axaml.cs`、`LlmLauncher.App/Program.cs`、`LlmLauncher.App/ViewModels/{MainViewModel,BenchViewModel}.cs`、`LlmLauncher.App/Views/MainView.axaml`、`LlmLauncher.App/Dialogs/LoggingSettingsDialog.axaml`、`LlmLauncher.App/Dialogs/LoggingSettingsDialog.axaml.cs`、`LlmLauncher.App/config.json.example` |
| [`modules/bench.md`](modules/bench.md) | 现行 | 三级基准矩阵、Hub 水位、场景编排、CSV 20 列/运行指纹与历史裁剪 | `LlmLauncher.Core/Bench/{BenchmarkService,BenchmarkRunner,CorpusGen}.cs` |
| [`modules/monitor.md`](modules/monitor.md) | 现行 | 硬件采样语义、Hub 解析快照、已知坑 | `LlmLauncher.Core/Monitor/{SystemSampler,LiveGenParser}.cs`、`LlmLauncher.Core/Launch/EngineOutputHub.cs` |
| [`ui/main-form.md`](ui/main-form.md) | 现行 | 五页导航（准备/运行/测速/监控/测试）与测试页双分区（调参任务书 / 能力题集）、Arc Accordion 分类题集、Toast 复制反馈、Hub 日志游标、控件表、事件与线程约定、日志设置与导出 | `LlmLauncher.App/Views/MainView.axaml`、`LlmLauncher.App/Views/MainView.axaml.cs`、`LlmLauncher.App/Views/TestPanel.axaml`、`LlmLauncher.App/Views/TestPanel.axaml.cs`、`LlmLauncher.App/Views/LocalModelTestBank.cs`、`LlmLauncher.App/ViewModels/MainViewModel.cs`、`LlmLauncher.Core/Logging/LogFeed.cs`、`LlmLauncher.App/Controls/MetricBar.cs`、`LlmLauncher.App/Services/{TrayIconService,NotificationService,DialogService}.cs`、`LlmLauncher.App/Dialogs/LoggingSettingsDialog.axaml`、`LlmLauncher.App/Dialogs/LoggingSettingsDialog.axaml.cs`、`LlmLauncher.Core/Launch/EngineOutputHub.cs` |
| [`ui/aux-forms.md`](ui/aux-forms.md) | 现行 | 测速页/监控页与独立监控壳的约定与各自职责 | `LlmLauncher.App/Views/{BenchPanel,MonitorPanel,MonitorWindow}.axaml(.cs)`、`LlmLauncher.App/ViewModels/{BenchViewModel,MonitorViewModel}.cs`、`LlmLauncher.App/Controls/MetricBar.cs`、`LlmLauncher.App/Dialogs/EnvDialog.axaml(.cs)` |
| [`ui/calm-console-design-system.md`](ui/calm-console-design-system.md) | 现行 | **Calm Console 设计画布入口**：Open Artifacts 画布路径、14 个 board 地图、UI 实施追踪 #54–#58（非 wayfinder 地图）、设计→实现→验证→维护流程；不含源码与色值副本 | （无对应源码；设计画布与流程） |
| [`agents/domain.md`](agents/domain.md) | 现行 | 领域文档约定（single-context）：`GLOSSARY.md` 与 `docs/adr/` 的读取、术语使用与懒创建 | （无对应源码；技能配置） |
| [`agents/issue-tracker.md`](agents/issue-tracker.md) | 现行 | GitHub Issue 操作约定：`gh` 用法、原生 sub-issue / blocked-by 关系、实现追踪与 wayfinder 的分界 | （无对应源码；技能配置） |
| [`agents/triage-labels.md`](agents/triage-labels.md) | 现行 | triage 标签角色（状态 / 类别 / 主题）与冲突处理规则 | （无对应源码；技能配置） |
| [`release-notes.md`](release-notes.md) | 现行 | 面向最终用户的发行说明：下载与运行、签名决策、发行包体积、首次使用、本版重点、已知限制、许可 | （无对应源码；发行说明） |
| [`decisions.md`](decisions.md) | 现行 | 错误处理策略、风险与对策、已定项 | 全局 |
| [`plan/manual-check.md`](plan/manual-check.md) | 现行 | **交付手工清单**：自动化门禁跑不到的 UI/托盘/进程树冒烟路径 | （无对应源码；手工清单） |
| [`plan/review-standard.md`](plan/review-standard.md) | 现行 | **评审标准**：七维评分尺子、证据铁律、评审节奏 | （无对应源码；纯流程） |
| [`plan/review-modules.md`](plan/review-modules.md) | 现行 | **评审模块**：8 个评审单元 + 判据 + 基线快照 | （无对应源码；纯清单与判据） |
| [`plan/review-2026-10-30.md`](plan/review-2026-10-30.md) | 冻结 | **评分卡**：首轮全量评审结果、逐维证据与票 T1–T6 | （无对应源码；带日期快照，冻结） |
| [`plan/ui-review-2026-11-26.md`](plan/ui-review-2026-11-26.md) | 冻结 | **UI 复核报告**：15 条问题（重复信息 / 入口分叉 / 字号与文案）、专家裁决、实施顺序与验收 | （无对应源码；带日期快照，冻结） |
| [`plan/review-2026-11-26-implementation.md`](plan/review-2026-11-26-implementation.md) | 冻结 | **实现复核报告**：12 张票（退出链 / 就绪口径 / Launch↔Bench 环 / 日志热路径 / 门禁缺口）、被证伪结论与实施顺序 | （无对应源码；带日期快照，冻结） |
| [`plan/review-2026-12-14-implementation.md`](plan/review-2026-12-14-implementation.md) | 冻结 | **实现复核快照**（基线 b4f1047）：测速、参数诊断或监控缺陷接手时先读，含确认问题、清理项、待验证风险和验收条件 | （无对应源码；带日期快照，冻结） |
| [`plan/architecture-refactor.md`](plan/architecture-refactor.md) | 冻结 | **架构重构方案**：运行会话、启动契约、统一发现与分阶段验收 | （无对应源码；WinForms 历史方案，已被 Avalonia 迁移取代） |
| [`plan/ui-framework-migration.md`](plan/ui-framework-migration.md) | 冻结 | **UI 框架迁移方案**：WinForms → Avalonia 12.1.6 + Arc 1.3.0；版本矩阵、控件映射、AV-00..10 工作包与验收矩阵（全部完成） | （无对应源码；迁移方案） |
| [`plan/ui-redesign.md`](plan/ui-redesign.md) | 冻结 | **UI 重构实施方案（已实施并冻结）**：Arc 操作台视觉、准备/运行双视图、附属窗规格、UR-00..07 工作包与验收矩阵 | （无对应源码；设计基线与实施历史） |
| [`plan/architecture-optimization.md`](plan/architecture-optimization.md) | 冻结 | **架构与资源优化方案（已实施）**：体积/内存基线、AO-00..08 结果、AO-09 冻结项与验收矩阵 | （无对应源码；优化基线与实施记录） |
| [`plan/bench-optimization.md`](plan/bench-optimization.md) | 冻结 | **测速优化方案**：三路调研结论、12 项差距、BO-00..07 工作包、三级题集规格 | （无对应源码；方案文档） |
| [`plan/bench-monitor-embed.md`](plan/bench-monitor-embed.md) | 冻结 | **测速/监控并入主窗方案（已实施）**：现状事实、四方案对比、生命周期与所有权、EM-01..05 与验收 | （无对应源码；方案文档） |
| [`plan/monitor-optimization.md`](plan/monitor-optimization.md) | 冻结 | **性能监控页优化方案**：对标 Strata 监控页的结论、5 项差距（上下文格 / 请求表 / 刷新收口 / 传感器 / 首字）、MO-01..07 工作包与验收 | （无对应源码；方案文档） |
| [`plan/ai-tuning-protocol.md`](plan/ai-tuning-protocol.md) | 现行 | **AI 调参协议**：新引擎 / 新模型 → 参数档的阶段 0..5（准备 / 探针 / 预算 / 基线 / 搜索 / 验收）、失败归因表、任务契约与 CLI 契约 | （无对应源码；方法与流程） |
| [`research/feature-opportunities-2026-11-30.md`](research/feature-opportunities-2026-11-30.md) | 冻结 | **功能机会调研**：16 条想法的在线调研快照，每条带一手 URL、成本与用户价值 | （无对应源码；带日期快照，冻结） |
| [`research/release-readiness-2026-12-26.md`](research/release-readiness-2026-12-26.md) | 冻结 | **发行就绪差距调研**：基线 `dc6be6f` 的已就绪项、P0/P1/P2 差距与可检查验收判据（对应 GitHub [#1 发行就绪整改](https://github.com/zhusunzsw/llm-launcher/issues/1)） | （无对应源码；带日期快照，冻结） |
| [`history/tests-and-order.md`](history/tests-and-order.md) | 历史 | 已失效的历史计划（`Tests/` 形态 + 逐文件实现顺序），**冻结** | 历史 |
| [`CHANGELOG.md`](CHANGELOG.md) | 历史 | 按日期的变更流水账（含 commit hash），**只增不改** | 历史 |

## 现行与冻结

文档清单按状态分两类，不因历史堆积而重写或搬移：

- **现行**：状态列为「现行」，随源码同步更新。
- **冻结 / 历史**：状态列为「冻结」或「历史」，只作决策依据考古，**不随源码更新、不改写**。

新增文档先按 R4 确认没有重复来源，再更新本表。
状态从「现行」转为「冻结」时只改这一格。

## 文档规则（违反即视为缺陷）

### R1 文档不复制源码
源码引用一律写成 `路径/文件.cs:符号名`，禁止纯数字行号或行号区间（行号必然漂移）。

- ✅ `LlmLauncher.Core/Launch/LauncherService.cs:Start`
- ❌ 贴一整段 `Start` 的实现
- ❌ 纯数字行号或行号区间

源码页的路径与符号存在性由 `scripts/verify-docs.ps1` 检查。

### R2 代码块白名单
只允许四类：
1. 命令 / 路径
2. `config.json` 样例
3. 引擎原始输出行（线格式，源码里没有）
4. 显式标注「接口草图，非源码副本」的签名块

### R3 围栏块 ≤ 20 行
超过即违规，由 `scripts/verify-docs.ps1` 检查。

### R4 单一来源
一个事实只写在一个文件，其他文件只放链接。发现重复时**合并**，不要两边各留一份。

### R5 防漂头
每个 `docs/` Markdown（[`release-notes.md`](release-notes.md) 除外）都需要「读者 / 覆盖源码 / 校对」元数据，位于文档开头（标题前或紧随标题）；具体排版不强制前三行。

- `校对`：描述实现的页面必须是 **7 位 commit**；无对应源码的页面可写 `不适用` 或说明，不强制 commit。
- `覆盖源码`：写全本页覆盖的文件（跨页写 `全局`；不在 git 的文件写其进 git 的模板，如 `config.json.example`）；无对应源码的页面写说明，如 `（无对应源码；…）`。

元数据格式由 `scripts/verify-docs.ps1` 检查；它不判断源码是否过期。

### R6 一个逻辑改动一个 commit
沿用 [`AGENTS.md`](../AGENTS.md) 硬性规定 1：一个逻辑改动一个 commit；代码与对应现行文档可在同一个 commit，无关文档不混入；画布不入 git，按备份/导出交付。

### R7 `AGENTS.md` 上限 100 行
任何带日期的叙述一律进 [`CHANGELOG.md`](CHANGELOG.md)。检查：`wc -l AGENTS.md`。

## 文档校验

- **结构与引用**：`pwsh -NoProfile -File scripts/verify-docs.ps1` 检查 R1 / R3 / R5 / R7、源码路径与符号存在、Markdown 本地链接、docs 清单覆盖，以及 reference 页不得手抄引擎表/参数清单的禁用词。它只验证结构与引用存在性，**不判断源码是否过期**；R2 / R4 其余部分 / R6 与源码漂移复核仍需人工。
- **交付门禁**：`pwsh -NoProfile -File scripts/verify.ps1` 覆盖构建（Core/App 各自 csproj 的 `TreatWarningsAsErrors=true`）、`--selftest`、版本/许可证检查（版本取自根 `Directory.Build.props`），并调用 `scripts/verify-docs.ps1`。`--selftest` 校验内置默认模板与仓库模板文件、字段 schema 的一致性，并在临时目录做配置生成与导出快照往返校验；真实用户状态目录中的配置与导出快照不参与校验。
- **人工复核**：R2 代码块白名单、R4 单一来源、R6 提交边界，以及源码变更后受影响页面是否仍与事实一致（并更新对应「校对」）。

> 不引入文档站工具链（Docusaurus / Vale / markdownlint）。

> AI生成
