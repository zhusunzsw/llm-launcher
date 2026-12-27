# AGENTS.md — 项目说明书（AI 新对话优先读取）

## 项目
- 本地大模型启动器（C# Avalonia 12.1.6 + TKCode.Arc 1.3.0，.NET 10 / 10.0.401，x64；NuGet = Avalonia Windows-only 六包 + Arc 五包 + LHM 0.9.6，版本矩阵见 `docs/plan/ui-framework-migration.md` §2）
- 仓库根目录：`C:\llm-launcher`（**全英文路径**；中文路径会导致部分引擎读不到模型文件）
- **引擎与模型不在仓库内** —— 本机放在 `C:\Local_Llm\engines` / `C:\Local_Llm\models`，由 `config.json` 的 `引擎目录` / `模型目录` / `模板目录` 三个绝对路径键指向。仓库只留启动器本身
- 工程目录：`LlmLauncher.App/LlmLauncher.App.csproj`（exe，AssemblyName=LlmLauncher）、`LlmLauncher.Core/LlmLauncher.Core.csproj`（类库）；solution：`LlmLauncher.slnx`（仓库根）。旧 WinForms 工程已删除（AV-09c）
- 功能：图形化选择推理引擎 → 选择该引擎对应的模型（**模型卡片条**：格式 / 大小 / 参数档数在点选之前就看得见）→ 读取结构化参数档（同模型可有多套「参数档」，准备页可就地编辑 token 行，并可一键切回最近 5 组「引擎 + 模型 + 档」）→ 确认（含端口占用与显存预检）
  → 启动 → 流式日志（可按等级过滤、一键跳下一条错误；日志区顶上常驻**运行指标条**：解码 / prefill / draft 命中，每秒刷新，无实时读数写「—」）→ 停止；
  运行中可开独立测速窗（三级基准矩阵：快测/标准测/全面测 + 逐段速度曲线 + 历史趋势折线 + bench-history.csv 历史回归）；
  可开独立性能监控窗（CPU/内存/GPU/显存 占用与余量 + 温度/功耗 + 实时 tok/s + prefill 速度 + draft 命中 + 模型存活时间；
  磁盘读写与 PCIe 吞吐由本机采样（磁盘需管理员），引擎没启动也有；另读 `GET /metrics` 补模型状态与进度、上下文填充、专家缓存、PCIe 代数宽度 —— Strata 家族与 Basalt 默认提供 JSON；llama.cpp 可在启动参数带 `--metrics` 并显式配置 `metrics格式=prometheus`，只补瞬时速度与 KV 填充；未配置该端点的引擎对应格显「—」）
- 引擎表与参数档示例：**不手抄在文档里**，看唯一 `config.json` 导出的只读快照 `%LOCALAPPDATA%\LlmLauncher\export\engines.md` / `param-profiles.md`；引擎↔模型按 `模型格式` 过滤对应。详见 [`docs/reference/config.md`](docs/reference/config.md)
- 配置：**全工程只有一份可写 `%LOCALAPPDATA%\LlmLauncher\config.json`**（`ConfigService.ConfigPath` / `StateRoot`，不进 git、不进发布包）；`AppRoot` 仅作相对路径基准（开发态 `LlmLauncher.App/`，发布态 exe 目录）
  - **首启自动生成**：`ConfigService.EnsureConfig` 用内置脱敏模板（来自进 git 的 `LlmLauncher.App/config.json.example`）生成，并非破坏合拢旧 AppRoot `config.json` 与历史 `runtime-overrides.json`；无需手工复制模板
  - 引擎条目、参数档、目录、日志与模型环境变量全部原子写回这一份 `config.json`；旧 `runtime-overrides.json` 只读兼容
- 界面状态：`ui-state.json`（StateRoot 下，与 config.json 同目录）记住上次的引擎/模型选择，仅界面状态、丢了无害
- 参数档：结构化存在 `config.json` 的「参数档」节点；旧模型同名 `.txt` 只读，仅首启导入或手动「重新导入 .txt」，运行时不读
- Git：仓库已初始化（`main` 分支，origin `zhusunzsw/llm-launcher`）；`.gitignore` 仍保留 `models/` `engines/` 规则，防止大文件被误放回仓库；`.temp/` 下的 UI 原型仅本地参考，不进仓库

## 硬性规定（必须遵守）
1. **每次改动后必须创建对应的 Git commit** — 便于追踪和回滚。
   - 改代码/文档后执行 `git add` + `git commit`，提交信息说明本次改动内容。
   - 不空提交、不攒多个改动混一个提交；改动可被独立回滚。
2. **每次改动后必须通过构建与功能验证，交付前确保验证通过**
   - 交付前 `dotnet build LlmLauncher.slnx` 必须 **0 错误 0 警告**（Core/App 各自 csproj 显式 `TreatWarningsAsErrors=true`；旧 Directory.Build.props 已随旧工程删除），且功能验证（引擎↔模型选择、参数读取、启动/停止）通过，方可算完成。
   - 门禁 `scripts/verify.ps1`（含内置默认模板与导出快照一致性校对）；覆盖源码与引用检查见 `docs/README.md`（人工执行，非门禁）。
   - 单测工程 `Tests/` **不恢复**（用户要求）。
3. **文档不复制源码** — 见「文档规则」。

## 文档指针（按需读取）
- **改任何文档前先读** [`docs/README.md`](docs/README.md)：唯一清单、R1..R7 规则与「现行 / 冻结 / 历史」状态。
- **改配置、参数或导入引擎** → `docs/reference/`；**改某模块或界面** → `docs/modules/`、`docs/ui/`。
- **继续修测速、参数诊断或监控缺陷** → [`docs/plan/review-2026-12-14-implementation.md`](docs/plan/review-2026-12-14-implementation.md)（基线 b4f1047，按验收条件接手）。
- **做交付手工验证** → [`docs/plan/manual-check.md`](docs/plan/manual-check.md)；**评审** → `docs/plan/review-standard.md`、`docs/plan/review-modules.md`。
- **新增引擎 / 模型调参** → `docs/plan/ai-tuning-protocol.md`；**追溯历史决策** → `docs/README.md` 标为「冻结 / 历史」的页面与 `docs/CHANGELOG.md`。

## 当前状态
- 交付判据：`dotnet build LlmLauncher.slnx` **0 错误 0 警告** + 功能验证（引擎↔模型选择、参数读取、启动/停止）。
- 现行界面契约以 `docs/ui/main-form.md`、`docs/ui/aux-forms.md` 为准；已完结方案与设计基线见 `docs/README.md` 的「冻结 / 历史」清单。
- 运行时常驻旁生文件（均在 `%LOCALAPPDATA%\LlmLauncher\`，不进仓库）：`config.json`（含 `.bak` / `.lock`）/ `ui-state.json` / 只读兼容的 `runtime-overrides.json` / `logs/` / `bench-history.csv` / `export\`（只读引擎表与参数档快照）；旧版本可能遗留 `config.json.bak*` 或 AppRoot 下的旧状态文件。

## 已知坑（一句话版，详情见对应文档）
1. **LHM 必须 ≥0.9.6**：0.9.5 打不开 PawnIO 2.x，CPU 温度/功耗恒 0（管理员也一样）；且它不 P/Invoke `PawnIOLib.dll`，直接 `CreateFile` 设备 —— 「预加载 DLL 就能修」是错方向。
2. **解析引擎输出行的正则用非锚定匹配** —— 引擎行带时间戳+级别前缀，`^` 锚定会静默失配。
3. **传感器读不到写 `null`**；CPU 温度/功耗额外加 `>0` 守卫（PawnIO 不通时 LHM 返回 0 而非 null）。
4. **测速口径在启动那一刻定格为快照** —— 运行中改选会把另一个模型的显示名写进仍在跑的进程那几行。
5. **UI 验证用 Win32 `PrintWindow(hwnd, hdc, 2)` + UIA 读 Avalonia 控件真实文本**；托盘等外壳验证统一用 `C:\Temp` Medium 副本（仓库带 Low 完整性标签）。
6. **LHM 的 `Ring0` 是进程级共享，显存预检那只 GPU 专用 `Computer` 只开一次、进程内复用** —— 不调 `Computer.Close()`：同进程存活的带 CPU 组 `Computer` 会因每次 `Update()` 抛 `NullReferenceException` 永久失效（监控窗开着时点「启动服务」曾把面板打成整排「—」）。
7. **Lucide 绑定的 `Kind` 必须在 csproj 写 `<LucideIcon Include="..." />`** —— 否则 ARCL002 警告 + `TreatWarningsAsErrors` 直接构建失败。
8. **Arc `ChartSeries.Values` 缺值按 0** —— 监控 Bar 必须自绘，保留 `double?[]` 的 `null`=断线语义。
9. **`UiState` 全进程只 `Load` 一次并共享** —— App / 主窗 / 监控窗共用同一实例，避免整文件覆写互相覆盖。

## Agent skills
- **用 `gh` 操作 Issue / PR / wayfinder 票或 triage 标签** → [`docs/agents/issue-tracker.md`](docs/agents/issue-tracker.md)、[`docs/agents/triage-labels.md`](docs/agents/triage-labels.md)。默认五角色标签 `needs-triage` / `needs-info` / `ready-for-agent` / `ready-for-human` / `wontfix` 与仓库标签同名。
- **探索术语或架构决策** → [`docs/agents/domain.md`](docs/agents/domain.md)：single-context（根目录 `GLOSSARY.md` + `docs/adr/`），文件缺失时静默继续，由 `/domain-modeling` 懒创建。

> AI生成
