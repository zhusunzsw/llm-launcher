# AGENTS.md — 项目说明书（AI 新对话优先读取）

## 项目
- 本地大模型启动器（C# Avalonia + TKCode.Arc，.NET 10，x64；依赖与版本以 `LlmLauncher.App/LlmLauncher.App.csproj`、`LlmLauncher.Core/LlmLauncher.Core.csproj` 与根 `Directory.Build.props` 为源 —— 根 `Directory.Build.props` 只放版本/产品元数据，`scripts/verify.ps1` 读取它；旧 `LlmLauncher/` 的 props 已删除）
- 仓库根目录：`C:\llm-launcher`（**全英文路径**；中文路径会导致部分引擎读不到模型文件）
- **引擎与模型不在仓库内** —— 本机放在 `C:\Local_Llm\engines` / `C:\Local_Llm\models`，由 `config.json` 的 `引擎目录` / `模型目录` / `模板目录` 三个绝对路径键指向。仓库只留启动器本身
- 工程目录：`LlmLauncher.App/LlmLauncher.App.csproj`（exe，AssemblyName=LlmLauncher）、`LlmLauncher.Core/LlmLauncher.Core.csproj`（类库）；solution：`LlmLauncher.slnx`（仓库根）。旧 WinForms 工程已删除（AV-09c）
- 功能：图形化选择推理引擎 → 选择该引擎对应的模型（**模型卡片条**：格式 / 大小 / 参数档数在点选之前就看得见）→ 读取结构化参数档（同模型可有多套「参数档」，准备页可就地编辑 token 行，并可一键切回最近 5 组「引擎 + 模型 + 档」）→ 确认（含端口占用与显存预检）
  → 启动 → 流式日志（可按等级过滤、一键跳下一条错误；日志区顶上常驻**运行指标条**：解码 / prefill / draft 命中，每秒刷新，无实时读数写「—」）→ 停止；
  测速与监控是主窗的两页：测速页提供三级基准矩阵（快测/标准测/全面测 + 逐段速度曲线 + 历史趋势折线 + bench-history.csv 历史回归）；
  监控页按画板 `MonitorStrata.dc.html`（REV 1.12）分为 01 硬件（GPU 主卡：利用率环 / 功耗 / 温度 / 显存 + 参数带；主机卡：CPU / 内存 / 磁盘 / SSD 温度）与 02 模型使用（引擎运行 + 三速卡、仅 Basalt/strata 有字段时的专家缓存卡、上下文环卡），下接最近请求卡（仅主窗页：8 列、最新 12 条、缓存复用环 + 生成中）；页头为「性能监控 + 实时 · 1s 刷新」、电费胶囊与主窗右上「独立窗口」入口；
  磁盘读写与 PCIe 吞吐由本机采样（磁盘需管理员），引擎没启动也有；另读 `GET /metrics` 补模型状态与进度、上下文填充、专家缓存、请求记录、PCIe 代数宽度 —— Strata 家族与 Basalt 默认提供 JSON；llama.cpp 可在启动参数带 `--metrics` 并显式配置 `metrics格式=prometheus`，只补瞬时速度与 KV 填充、无请求表且专家缓存整卡隐藏；未配置该端点的引擎对应格显「—」。仅监控页可另开可选独立监控壳（不带最近请求卡）
- 引擎表与参数档示例：**不手抄在文档里**，看唯一 `config.json` 导出的只读快照 `%LOCALAPPDATA%\LlmLauncher\export\engines.md` / `param-profiles.md`；引擎↔模型按 `模型格式` 过滤对应。详见 [`docs/reference/config.md`](docs/reference/config.md)
- 配置：**全工程只有一份可写 `%LOCALAPPDATA%\LlmLauncher\config.json`**（`ConfigService.ConfigPath` / `StateRoot`，不进 git、不进发布包）；`AppRoot` 仅作相对路径基准（开发态 `LlmLauncher.App/`，发布态 exe 目录）
  - **首启自动生成**：`ConfigService.EnsureConfig` 用内置脱敏模板（来自进 git 的 `LlmLauncher.App/config.json.example`）生成，并首启非破坏合拢旧 AppRoot `config.json`；无需手工复制模板
  - 引擎条目、参数档、目录、日志与模型环境变量全部原子写回这一份 `config.json`；v0.2 起旧 `runtime-overrides.json` 不再读取或更新（文件存在时配置诊断提示手工迁移，原文件保留不动）
- 界面状态：`ui-state.json`（StateRoot 下，与 config.json 同目录）记住上次的引擎/模型选择，仅界面状态、丢了无害
- 参数档：结构化存在 `config.json` 的「参数档」节点；旧模型同名 `.txt` 只读，仅首启导入或手动「重新导入 .txt」，运行时不读
- Git：仓库已初始化（`main` 分支，origin `zhusunzsw/llm-launcher`）；`.gitignore` 仍保留 `models/` `engines/` 规则，防止大文件被误放回仓库；`.temp/` 下的 UI 原型仅本地参考，不进仓库

## 硬性规定（必须遵守）
1. **每个逻辑改动一个 Git commit** — 提交仓库跟踪的交付文件，便于追踪和回滚。
   - 代码改动与对应的现行文档可在同一个 commit；无关文档不混入，不空提交、不把多个逻辑改动攒成一个提交。
   - 只读复核不 commit；`.gitignore` 忽略的画布不入 git，按备份/导出交付。
2. **每次改动后必须通过构建与功能验证，交付前确保验证通过**
   - Core/App 各自 csproj 显式 `TreatWarningsAsErrors=true`；交付前 `dotnet build LlmLauncher.slnx` 必须 **0 错误 0 警告**，且功能验证（引擎↔模型选择、参数读取、启动/停止）通过，方可算完成。
   - 校验命令 `pwsh -NoProfile -File scripts/verify.ps1`：含构建、`--selftest`、版本/许可证检查与 `scripts/verify-docs.ps1`（文档结构校验：R1/R3/R5/R7、源码路径与符号、Markdown 本地链接、docs 清单覆盖）；文档与源码漂移审阅仍需人工（见 `docs/README.md`）。
   - 交付手工验证按 `docs/plan/manual-check.md` 分层执行；单测工程 `Tests/` **不恢复**（用户要求）。
3. **文档不复制源码** — 见「文档规则」。

## 文档指针（按需读取）
- **改任何文档前先读** [`docs/README.md`](docs/README.md)：唯一清单、R1..R7 规则与「现行 / 冻结 / 历史」状态。
- **改配置、参数或导入引擎** → `docs/reference/`；**改某模块或界面** → `docs/modules/`、`docs/ui/`。
- **改 UI 视觉/布局或落 Calm Console 设计** → [`docs/ui/calm-console-design-system.md`](docs/ui/calm-console-design-system.md)（画布路径与工作流；实施追踪地图（非 wayfinder 地图））；已实现行为仍以 `main-form.md` / `aux-forms.md` 为准。
- **继续修测速、参数诊断或监控缺陷** → [`docs/plan/review-2026-12-14-implementation.md`](docs/plan/review-2026-12-14-implementation.md)（基线 b4f1047，按验收条件接手）。
- **做交付手工验证** → [`docs/plan/manual-check.md`](docs/plan/manual-check.md)；**评审** → `docs/plan/review-standard.md`、`docs/plan/review-modules.md`。
- **新增引擎 / 模型调参** → `docs/plan/ai-tuning-protocol.md`；**追溯历史决策** → `docs/README.md` 标为「冻结 / 历史」的页面与 `docs/CHANGELOG.md`。

## 当前状态
- 现行界面契约以 `docs/ui/main-form.md`、`docs/ui/aux-forms.md` 为准；已完结方案与设计基线见 `docs/README.md` 的「冻结 / 历史」清单。
- 监控页按画板 `MonitorStrata.dc.html` REV 1.12 重构（实施追踪 #75，子票 #77–#80）；现行结构见 `docs/ui/main-form.md` §5.4、`docs/ui/aux-forms.md` §3，读数口径见 `docs/modules/monitor.md` §4；Token 使用记录 / Magpie 式用量面板属独立后续票 #76（Phase 2）。
- 运行时常驻旁生文件（均在 `%LOCALAPPDATA%\LlmLauncher\`，不进仓库）：`config.json`（含 `.bak` / `.lock`）/ `ui-state.json` / `logs/` / `bench-history.csv` / `export\`（只读引擎表与参数档快照）/ `diagnostics\`（脱敏诊断包）；旧版本可能遗留 `runtime-overrides.json*`、`config.json.bak*` 或 AppRoot 下的旧状态文件（不再读取/更新，存在时给迁移诊断）。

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
- **用 `gh` 操作 Issue / PR / wayfinder 票或 triage 标签** → [`docs/agents/issue-tracker.md`](docs/agents/issue-tracker.md)、[`docs/agents/triage-labels.md`](docs/agents/triage-labels.md)（triage 标签角色与规则见该页）。
- **探索术语或架构决策** → [`docs/agents/domain.md`](docs/agents/domain.md)：single-context（根目录 `GLOSSARY.md` + `docs/adr/`），文件缺失时静默继续，由 `/domain-modeling` 懒创建。

> AI生成
