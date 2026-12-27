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
| [`modules/client-connection.md`](modules/client-connection.md) | 现行 | 运行页连接卡、Base URL / 实际模型 ID / 密钥复制、调用示例、只读刷新与手动生成自检 | `LlmLauncher.App/ViewModels/ClientConnectionViewModel.cs`、`LlmLauncher.App/ViewModels/MainViewModel.ClientConnection.cs`、`LlmLauncher.App/Views/ClientConnectionPanel.axaml`、`LlmLauncher.App/Views/ClientConnectionPanel.axaml.cs`、`LlmLauncher.Core/Launch/ClientConnectionInfo.cs`、`LlmLauncher.Core/Launch/ClientConnectionCheck.cs`、`LlmLauncher.Core/Launch/ClientConnectionCheck.SelfTest.cs`、`LlmLauncher.Core/Launch/EngineEndpoint.cs`、`LlmLauncher.App/ViewModels/MainViewModel.cs`、`LlmLauncher.App/Views/MainView.axaml`、`LlmLauncher.App/Program.cs` |
| [`modules/logging.md`](modules/logging.md) | 现行 | **日志体系单一事实源**：三类独立开关、默认值、运行覆盖、目录/轮转/清理、隐私、导出与降级 | `LlmLauncher.Core/Logging/{LoggingConfig,LogStorage,SoftwareLog}.cs`、`LlmLauncher.Core/Config/{ConfigService,RuntimeOverrideStore}.cs`、`LlmLauncher.Core/Launch/{LogFile,LauncherService,LaunchPlan}.cs`、`LlmLauncher.App/Services/{CrashLog,DialogService}.cs`、`LlmLauncher.App/App.axaml.cs`、`LlmLauncher.App/Program.cs`、`LlmLauncher.App/ViewModels/{MainViewModel,BenchViewModel}.cs`、`LlmLauncher.App/Views/MainView.axaml`、`LlmLauncher.App/Dialogs/LoggingSettingsDialog.axaml`、`LlmLauncher.App/Dialogs/LoggingSettingsDialog.axaml.cs`、`LlmLauncher.App/config.json.example` |
| [`modules/bench.md`](modules/bench.md) | 现行 | 三级基准矩阵、Hub 水位、场景编排、CSV 20 列/运行指纹与历史裁剪 | `LlmLauncher.Core/Bench/{BenchmarkService,BenchmarkRunner,CorpusGen}.cs` |
| [`modules/monitor.md`](modules/monitor.md) | 现行 | 硬件采样语义、Hub 解析快照、已知坑 | `LlmLauncher.Core/Monitor/{SystemSampler,LiveGenParser}.cs`、`LlmLauncher.Core/Launch/EngineOutputHub.cs` |
| [`ui/main-form.md`](ui/main-form.md) | 现行 | 五页导航（准备/运行/测速/监控/测试）与测试页双分区（调参任务书 / 能力题集）、Arc Accordion 分类题集、Toast 复制反馈、Hub 日志游标、控件表、事件与线程约定、日志设置与导出 | `LlmLauncher.App/Views/MainView.axaml`、`LlmLauncher.App/Views/MainView.axaml.cs`、`LlmLauncher.App/Views/TestPanel.axaml`、`LlmLauncher.App/Views/TestPanel.axaml.cs`、`LlmLauncher.App/Views/LocalModelTestBank.cs`、`LlmLauncher.App/ViewModels/MainViewModel.cs`、`LlmLauncher.Core/Logging/LogFeed.cs`、`LlmLauncher.App/Controls/MetricBar.cs`、`LlmLauncher.App/Services/{TrayIconService,NotificationService,DialogService}.cs`、`LlmLauncher.App/Dialogs/LoggingSettingsDialog.axaml`、`LlmLauncher.App/Dialogs/LoggingSettingsDialog.axaml.cs`、`LlmLauncher.Core/Launch/EngineOutputHub.cs` |
| [`ui/aux-forms.md`](ui/aux-forms.md) | 现行 | 测速页/监控页与独立监控壳的约定与各自职责 | `LlmLauncher.App/Views/{BenchPanel,MonitorPanel,MonitorWindow}.axaml(.cs)`、`LlmLauncher.App/ViewModels/{BenchViewModel,MonitorViewModel}.cs`、`LlmLauncher.App/Controls/MetricBar.cs`、`LlmLauncher.App/Dialogs/EnvDialog.axaml(.cs)` |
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
引用一律写成 `路径/文件.cs:符号名`。

- ✅ `LlmLauncher.Core/Launch/LauncherService.cs:Start`
- ❌ 贴一整段 `Start` 的实现
- ❌ `LlmLauncher.Core/Launch/LauncherService.cs:120-180`（**裸行号区间禁止** —— 行号必然漂移）

检查只扫描声明了当前源码覆盖的页面；`grep -v ❌` 是为了放过本页上面那条反例：
```bash
for f in AGENTS.md docs/README.md docs/*.md docs/*/*.md; do
  [ -f "$f" ] || continue
  hdr=$(sed -n 's/^> 覆盖源码：//p' "$f" | head -1)
  case "$hdr" in （无对应源码*) continue;; esac
  grep -nE '[0-9]{3,4}\s*[–-]\s*[0-9]{3,4}' "$f" | grep -v '❌'
done
```
须无输出。

### R2 代码块白名单
只允许四类：
1. 命令 / 路径
2. `config.json` 样例
3. 引擎原始输出行（线格式，源码里没有）
4. 显式标注「接口草图，非源码副本」的签名块

### R3 围栏块 ≤ 20 行
超过即违规。检查：
```bash
awk '/^```/{if(f&&n>20)print FILENAME":L"NR" "n"行"; f=!f; n=0; next} f{n++}' docs/*.md docs/*/*.md
```

### R4 单一来源
一个事实只写在一个文件，其他文件只放链接。发现重复时**合并**，不要两边各留一份。

### R5 防漂头
每个 `docs/` 文件顶部三行：
```
> 读者：…
> 覆盖源码：…
> 校对：<7位 commit>
```
`校对` 是**上次核对源码时的 commit**，不是本文档最后一次修改的 commit。
不描述实现的页（本文、[`decisions.md`](decisions.md)、`history/`）`覆盖源码` 写 **`（无对应源码；…）`** —— 这个前缀是检查一的豁免标记，缺了会被误报。
`覆盖源码` 是**检查一的比对范围**，所以要写全：跨页的页写 `全局`；只覆盖部分文件的页逐个列出（不在 git 的文件写它进 git 的模板，如 `config.json.example`）。

### R6 新增功能 → 文档与代码同一个 commit
沿用 [`AGENTS.md`](../AGENTS.md) 硬性规定 1。

### R7 `AGENTS.md` 上限 100 行
任何带日期的叙述一律进 [`CHANGELOG.md`](CHANGELOG.md)。检查：`wc -l AGENTS.md`。

## 防漂检查（交付前人工跑，0 输出 = 通过；非门禁脚本）

模板与导出快照的一致性校对已并入 `scripts/verify.ps1`（内置默认模板 == 仓库 `config.json.example`、
模板字段 ⊆ Core schema、导出快照 == 当前唯一 `config.json`），下面两段仍人工跑：

**检查一：哪些文档覆盖的源码在它上次校对之后被改过**
```bash
for f in AGENTS.md docs/README.md docs/*.md docs/*/*.md; do
  [ -f "$f" ] || continue
  hdr=$(sed -n 's/^> 覆盖源码：//p' "$f" | head -1)
  [ -n "$hdr" ] || continue
  case "$hdr" in （无对应源码*) continue;; esac   # 不描述实现的页豁免，见 R5
  c=$(sed -n 's/^> 校对：\([0-9a-f]\{7\}\).*/\1/p' "$f" | head -1)
  [ -n "$c" ] || continue
  case "$hdr" in
    全局*) spec="LlmLauncher/ LlmLauncher.App/ LlmLauncher.Core/ LlmLauncher.slnx";;  # 全局页 = 整个工程
    *)     spec=$(printf '%s' "$hdr" | grep -oE '(LlmLauncher|LlmLauncher\.Core|LlmLauncher\.App)/[^`]+\.(cs|axaml|json|example)' | tr '\n' ' ');;
  esac
  [ -n "$spec" ] || continue
  hit=$(git diff --name-only "$c"..HEAD -- $spec)
  [ -n "$hit" ] && printf '%s (校对于 %s) 受影响:\n%s\n' "$f" "$c" "$hit"
done
```
> 比对范围取每页**自己声明的** `覆盖源码`，不是整个工程 —— 否则改一份
> `config.json`（或任何与本页无关的文件）会让全部页一起误报，检查立刻变成噪音。
> 副作用：不在 git 的文件（如 `config.json`）不会出现在 `git diff` 里，所以覆盖它的页
> 应把**进 git 的模板**也列进 `覆盖源码`（`config.md` 已如此）。

**检查二：引用有效性**
```bash
for f in AGENTS.md docs/README.md docs/*.md docs/*/*.md; do
  [ -f "$f" ] || continue
  hdr=$(sed -n 's/^> 覆盖源码：//p' "$f" | head -1)
  case "$hdr" in （无对应源码*) continue;; esac
  grep -hoE '(LlmLauncher\.Core|LlmLauncher\.App)/[^ `））、，]+\.(cs|axaml):[A-Za-z_][A-Za-z0-9_]*' "$f"
done | sort -u |
while IFS=: read -r p s; do
  [ -f "$p" ] || { echo "缺文件: $p"; continue; }
  grep -q "\b$s\b" "$p" || echo "缺符号: $p:$s"
done
```
> 路径字符类必须放行中文与数字，并覆盖 Core/App 两套目录（如 `LlmLauncher.Core/Launch/`、
> `LlmLauncher.App/Views/`）；旧的 `[A-Za-z/]` 会静默漏掉全部这类引用（漏检 = 检查形同不存在）。
> 只检查声明了源码覆盖的页面；标为「无对应源码」的历史快照、方案和索引页会跳过，因为其中的符号名描述当时基线或接口草案。

> 不引入文档站工具链（Docusaurus / Vale / markdownlint）。上面两段覆盖了可自动化的部分，零新依赖；等文档过 50 个文件再考虑。

> AI生成
