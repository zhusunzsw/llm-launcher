# AGENTS.md — 项目说明书（AI 新对话优先读取）

## 项目
- 本地大模型启动器（C# WinForm，.NET 10 / 10.0.401，WinForms，x64，零 NuGet 依赖）
- 仓库根目录：`C:\llm-launcher`（**全英文路径**；中文路径会导致部分引擎读不到模型文件）
- 工程目录：`LlmLauncher/LlmLauncher.csproj`
- 功能：图形化选择推理引擎 → 选择该引擎对应的模型 → 读取同名参数文件 → 确认 → 启动 → 流式日志 → 停止；
  运行中可开独立测速窗（三级基准矩阵：快测/标准测/全面测 + 逐段速度曲线 + bench-history.csv 历史回归）
- 引擎表：由 `LlmLauncher/config.json` 的「引擎」节点驱动（字典，可任意增删）；当前含 llama_cpp / llama-kvmem_cpp（`.gguf`）+ NInfer（`.ninfer`）；引擎↔模型按 `模型格式` 过滤对应
- 配置：**全工程只有一份 `LlmLauncher/config.json`**（不进输出目录）；运行时 `ConfigService` 从 exe 目录向上逐级定位
  - 写回「模型」环境变量前会覆盖式备份一份 `config.json.bak`（`JsonNode` 整树重写必然丢掉 `//` 注释，注释只能从备份找回）
- 界面状态：`ui-state.json`（AppRoot 下，与 config.json 同目录）记住上次的引擎/模型选择，仅界面状态、丢了无害
- 参数文件：模型同名 `.txt`，每行一个参数，行首 `#` 为注释，只读（不改写）
- 设计文档：`design.md`（方案）、`design-technical.md`（代码规格，含逐文件实现顺序）
- Git：仓库已初始化（`main` 分支），`models/` `engines/` 被 `.gitignore` 忽略

## 硬性规定（必须遵守）
1. **每次改动后必须创建对应的 Git commit** — 便于追踪和回滚。
   - 改代码/文档后执行 `git add` + `git commit`，提交信息说明本次改动内容。
   - 不空提交、不攒多个改动混一个提交；改动可被独立回滚。
2. **每次改动后必须通过构建与功能验证，交付前确保验证通过**
   - 交付前 `dotnet build LlmLauncher/LlmLauncher.csproj` 必须 0 错误（0 警告为佳），且功能验证（引擎↔模型选择、参数读取、启动/停止）通过，方可算完成。
   - （2026-09-24：零 NuGet 单测工程 `Tests/` 已按用户要求移除；此前单测命令为 `dotnet run --project LlmLauncher/Tests/Tests.csproj`，退出码 0 = 全绿。）

## 当前状态
- 代码已实现并交付（技术实现文档 §15 的阶段 1–7 全部完成，含集成验证）。
- 单测工程 `Tests/` 已于 2026-09-24 按用户要求移除；后续改动遵守上述两条硬性规定。
- 2026-10-08：测速改为独立窗口（`BenchForm`，纯代码建窗）+ 三级基准矩阵（`BenchmarkRunner`/`CorpusGen`/
  `BenchmarkService`）；主窗只负责开窗与传参（引擎重启后启动代数不一致时会重建测速窗，防旧口径读数）。
  测速历史落在 `LlmLauncher/bench-history.csv`（AppRoot = config.json 所在目录；17 列含题面tok 与语料种子）。
- 2026-10-08 优化批次：修复历史 CSV 列错位（b36246a 起数据行漏写题面tok 致整行相对表头左移一格，
  存量 24 行已脚本右移修复）；测速窗随引擎重启重建；`BenchmarkService` 改静态 HttpClient 连接池 +
  每请求 CTS 超时；测速窗过程日志封顶 2000 行；GPU 采样排空 stderr 防卡死。
- 2026-10-08 P0 批次（评审后落地，每项独立 commit）：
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

> AI生成