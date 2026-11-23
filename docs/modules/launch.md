# 模块：启动链

> 读者：要改命令行构建、进程管理、停止语义、日志落盘的人。
> 覆盖源码：`LlmLauncher/3.功能实现/3.启动与日志/LauncherService.cs`、`LlmLauncher/3.功能实现/3.启动与日志/LaunchPlan.cs`、`LlmLauncher/3.功能实现/3.启动与日志/LogFile.cs`、`LlmLauncher/3.功能实现/2.引擎与模型/ParamService.cs`
> 校对：4be94ab（对照 T6 增量复校：`ParamService` 改动 = 裸位置路径后缀集合参数化，其规则文档在 params.md §3；本页启动矩阵与 `--model-id` 段描述不受影响，文字无需改）

## 0. 一句话

`LaunchPlanBuilder.Build(...)` 形成不可变启动计划 → 确认框与实际启动**共用同一份** → `Process` 起子进程 →
stdout/stderr 逐行转发 → 停止时 `taskkill /F /T` 杀整棵进程树。

## 1. 启动计划与命令构建

| 引擎 | 最终命令 |
|---|---|
| llama 系（`ModelArgFlag = "-m"`） | `llama-server.exe -m {选中模型} {默认参数 **或** 同名 .txt}` |
| NInfer 系（`ModelArgFlag = ""`） | `ninfer-serve-*.exe {选中模型} {默认参数 **或** 同名 .txt}` |
| Strata（`ModelArgFlag = "--config"`） | `run-strata.bat --config {选中模型} {默认参数 **或** 同名 .txt}` |

**Strata 的 `exe路径` 是转发壳 `.bat`**（`run-strata.bat` = `cd /d "%~dp0"` + `.venv\Scripts\python.exe serve\server.py %*`）：
它的参数顺序必须是 `python serve\server.py <args>`，脚本路径得在最前，靠 `模型参数` 塞不进去。
实测 `ProcessStartInfo` 直接跑 `.bat` 可用 —— `ArgumentList` 的参数逐个到达、退出码透传、
`WorkingDirectory`（= exe 所在目录）生效，无需改 C#。故该引擎的「模型」= 它自己的运行配置 JSON。

`cyber-strata`（格式 `cyber`）走**同一条链**、同样以 `--config` 传运行配置，只是它那份
`run-strata.bat` 转发的是分发包自带源码检出里的 `serve\server.py`（见 `docs/reference/config.md` §2），
默认端口 8091 与 `strata` 分开。C# 侧无分支：两者都只是 `ModelArgFlag = "--config"` 的引擎。

拼装顺序（`LlmLauncher/3.功能实现/3.启动与日志/LaunchPlan.cs:BuildArgs`）：
1. `ModelArgFlag` 非空 → 先加 flag；**空串则不加** → 模型路径成为位置参数。
2. 加 `model.Path`（模型**永远由 UI 选中项决定**，只加这一次）。
3. **二选一**：`param.HasFile && param.Args.Count > 0` → 加 `param.Args`；否则 → 加 `engine.DefaultArgs`。
   **两个条件都要**：0 字节或全注释的 `.txt` 解析出空 `Args`，只看 `HasFile` 会把
   `--host/--port/--ngl` 整体吞掉、只剩 `-m <模型>`（引擎退到自身默认端口 → 测速/监控都拿不到 host/port）。
   `MainForm` 确认框侧用同一判据，保证「看到的 = 执行的」。
4. `portOverride` 非 null（第 4 个可选参数，默认 null）→ **替换**最后一个 `--port` 的值；
   参数里没有 `--port` 才追加一对。**替换而非追加**：追加会留下两个 `--port`，最终哪个生效取决于
   引擎的解析实现，不是可依赖的契约。用于「端口被占用 → 换一个空闲端口启动」。

**NInfer 不加 `--model-id`**：引擎读 `.ninfer` 内置 `model_id`；仅当 `.txt` 显式写了才覆盖。
（`--help` 原文：`--model-id overrides the artifact identity.model_id reported by the server`。）

**确认框与实际启动共用同一份 `LaunchPlan`**：`DisplayCommand`、`Arguments`、`Environment`、`Endpoint`
和 `ApiKey` 都由同一个对象提供。`DisplayCommand` 只为 UI 展示，用 `Quote()` 转义；
**真正启动走 `psi.ArgumentList`**，路径带空格不用自己加引号。

> **`DisplayCommand()` 式的自写重算必须避免**：另写一份命令行拼装会在**无同名 `.txt` 时把默认参数整个丢掉**，
> 造成确认框与实际执行不一致。命令行只有 `LaunchPlan` 一份来源。

## 2. `Start` 的前置检查

1. `_proc != null && !_proc.HasExited` → 报「已有引擎在运行，请先停止。」（**单实例**）。
2. `plan.BinaryPath` 不存在 → 报错返回 `false`。
3. `plan.ModelPath` 不存在 → 报错返回 `false`。

## 3. `ProcessStartInfo` 关键设置

| 属性 | 值 | 为什么 |
|---|---|---|
| `UseShellExecute` | `false` | 必须，否则拿不到 stdout/stderr |
| `CreateNoWindow` | `true` | 不弹控制台窗 |
| `WorkingDirectory` | `LaunchPlan.WorkingDirectory` | 生成计划时取 exe 所在目录；llama 要同目录 dll，NInfer 要同目录 ffmpeg 等 dll |
| `RedirectStandardOutput` / `Error` | `true` | 流式日志 |
| `StandardOutputEncoding` / `StandardErrorEncoding` | **UTF-8** | 两个引擎都输出 UTF-8；不设则 WinExe 无控制台时按系统 ANSI(936) 解码 → 中文乱码 |

**环境变量注入**：`UseShellExecute = false` 时子进程继承本进程环境，逐条写 `psi.Environment[kv.Key] = kv.Value`，
等效于终端里先 `set 变量名=值` 再启动引擎。每条同时 `Append("[env] {key}={value}")` 进日志。

**启动竞态**：**先 `p.Start()`，再在锁里置 `_proc = p; _startedAt = DateTime.Now;`，最后才 `BeginOutputReadLine()`**。
子进程即使极快退出，`OnExited` 也能靠 `ReferenceEquals(_proc, p)` 命中并把 `_proc` 置 `null`，
不会把已 `Dispose` 的 `Process` 挂在 `_proc` 上。`Begin*` 抛异常时也走 `ReferenceEquals` 清理 + `Dispose`，不留孤儿。

**启动前先记一行 `[cmd]`**（`LaunchPlan.DisplayCommand`）进日志。

## 4. 停止语义（`Stop`）

1. 取 `_proc`。
2. 未退出 → 起 `taskkill.exe /F /T /PID {id}`，`WaitForExit(5000)`。
   - `/T` = **杀整个进程树**（引擎的子进程也要清）。
   - `taskkill` 自己也必须 `UseShellExecute = false` —— 若为 `true` 则不允许重定向，会抛 `InvalidOperationException`。
   - 失败不致命（`catch` 吞掉），继续下一步。
3. 兜底：仍未退出 → `p.Kill(entireProcessTree: true)`。
4. 锁内置 `_proc = null`、`_startedAt = null`，`Dispose` 旧进程。

`Dispose()` 就是 `Stop()`。

> UI 侧把 `Stop()` 放 `Task.Run` 里（最多等 5 秒 taskkill），别冻住 UI。

## 5. 日志转发与线程模型

| 事件 | 触发线程 | 说明 |
|---|---|---|
| `LogLine`（`Action<string>`） | **后台线程** | 子进程每产出一行。UI 必须 `Invoke`/`BeginInvoke` 回主线程 |
| `Exited`（`Action<int, bool>`） | **后台线程** | 参数 = 退出代码 + `userRequested`（是否我方 `Stop()` 杀的） |

- `OnOutput` 直接 `Append(e.Data)`。
- `OnError` **必须先判空**：`DataReceivedEventArgs.Data` 在**流结束时为 `null`**，不判空就会拼出非空的
  `"[stderr] "`，`Append` 的空值短路失效 → 日志里每次收流都多一条伪 stderr 行。
- `Append` 对空/ null 短路，然后 `LogLine?.Invoke(line)`。
- `OnExited`：取 `ExitCode`（失败记 `-1`）→ 判 `userRequested`（`ReferenceEquals(_stopRequestedFor, p)`）→
  清理 `_proc` → `Dispose` → 记 `[done] 进程已退出，退出代码: {code}`（主动停止时追加「（用户请求停止）」）→ 触发 `Exited`。

> **为什么 `Exited` 必须带 `userRequested`**：引擎被 `taskkill` 杀掉时退出代码同样是 **1**
> （实测 `taskkill` 掉的进程退出码就是 1，正常跑满几十分钟的长会话也一样）。只按 `code != 0` 判失败，
> 会让每次「停止」都以红点 + 失败文案收场。`_stopRequestedFor` 用 **Process 实例**比对而非布尔量：布尔量在新旧进程交接时
> 会串味（旧进程的 `Exited` 晚到，会把新进程的崩溃误判成主动停止）。登记在 `Stop()` 里**动手杀之前**完成
> —— `Exited` 可能在 taskkill 返回前后任意时刻到达，晚登记就会漏标。

## 6. 存活时间（监控窗数据源）

| 成员 | 含义 |
|---|---|
| `StartedAt` | 引擎进程启动时刻；未运行为 `null`。**锁保护** |
| `Uptime` | `DateTime.Now - _startedAt`；未运行为 `null`。**锁保护** |
| `IsRunning` | `_proc != null && !HasExited`。`HasExited` 抛异常（已 `Dispose`）→ `false`，不抛给调用方 |

> 监控窗的「模型存活时间」读的就是这两个属性，**面板不自己数秒**。

## 7. 日志落盘（`LogFile`）

UI 的 `LogBox` 封顶 2000 行且「清空」一键即清，而 L3 全面测跑半小时以上 —— 启动期那几行
（KV 池容量、绑定端口、加载失败原因）恰恰最有用，却最先被裁掉。`LogFile` 给它们一份不被 UI 影响的副本。

- **一次引擎启动 = 一个文件**：`<AppRoot>/logs/engine-yyyyMMdd-HHmmss-fff.log`（`UTF8Encoding(false)`，无 BOM，`AutoFlush`）。
  时间戳带**毫秒**：秒级粒度下「停止后立刻重启」会撞进同一文件名，而 `StreamWriter` 是 `append: false`，
  直接把上一次的日志截掉。毫秒撞名对人工点击可忽略。
- 首行写 `# {时间} · {引擎显示名}`。
- **只保留最近 `KeepFiles = 10` 个** `engine-*.log`，按文件名排序（= 时间顺序）删最旧的。
- 写入发生在**后台线程**（`LogLine` 的触发线程）→ 内部加锁；**任何 IO 异常都吞掉** ——
  日志副本失败绝不能让引擎启动或界面受影响。
- 开文件失败 → `_w = null`、`Path = ""`，`Write` 变 no-op。

`MainForm` 在 `Start` 前调 `_logFile.Begin(_cfg.AppRoot, plan.EngineDisplay)`，
并把 `Path` 写一行进 UI 日志（`[日志] 本次输出的磁盘副本：…`）。

## 8. 排查清单

| 现象 | 查什么 |
|---|---|
| 引擎日志中文乱码 | `StandardOutputEncoding` / `StandardErrorEncoding` 是否被改成默认 |
| 日志里每次收流多一条空的 `[stderr]` | `OnError` 的判空被删了 |
| 停止后仍有占显存的进程 | `/T` 是否还在；`Kill(entireProcessTree: true)` 兜底是否还在 |
| 确认框命令与实际执行不一致 | 确认框和 `Start` 是否都消费同一个 `LaunchPlan`（别自写重算） |
| `logs/` 无限增长 | `TrimOld` 的 `KeepFiles` 与调用点 |
| 启动失败但进程已起来 | `Start` 的竞态顺序（`_proc` 必须在 `Begin*` 之前置位） |

> AI生成
