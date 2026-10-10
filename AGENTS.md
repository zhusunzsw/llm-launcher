# AGENTS.md — 项目说明书（AI 新对话优先读取）

## 项目
- 本地大模型启动器（C# WinForm，.NET 10 / 10.0.401，WinForms，x64，唯一 NuGet 包 = LibreHardwareMonitorLib）
- 仓库根目录：`C:\llm-launcher`（**全英文路径**；中文路径会导致部分引擎读不到模型文件）
- 工程目录：`LlmLauncher/LlmLauncher.csproj`
- 功能：图形化选择推理引擎 → 选择该引擎对应的模型 → 读取同名参数文件 → 确认 → 启动 → 流式日志 → 停止；
  运行中可开独立测速窗（三级基准矩阵：快测/标准测/全面测 + 逐段速度曲线 + bench-history.csv 历史回归）；
  可开独立性能监控窗（CPU/内存/GPU 占用与余量 + 实时 tok/s + prefill 速度 + draft 命中 + 模型存活时间）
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
- 2026-10-08 P1 批次（用户答复「历史保留最近 10 次 / 不做试聊 / 无分发需求，其余按你想法来」后落地）：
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
- 2026-10-10 性能监控窗（参考 `denjhang/llama-monitor`，但**不移植 Python**：只取「常驻采样 + 面板」形态）：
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

> AI生成