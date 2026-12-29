# 模块：启动链

> 读者：要改命令行构建、进程管理、停止语义或实时日志接线的人；磁盘日志细则见 `logging.md`。
> 覆盖源码：`LlmLauncher.Core/Launch/LauncherService.cs`、`LlmLauncher.Core/Launch/LaunchPlan.cs`、`LlmLauncher.Core/Launch/EngineOutputHub.cs`、`LlmLauncher.Core/Launch/LogClassify.cs`、`LlmLauncher.Core/Launch/LogFile.cs`、`LlmLauncher.Core/Launch/LaunchProbe.cs`、`LlmLauncher.Core/Catalog/ParamService.cs`、`LlmLauncher.Core/Data/EngineCapabilities.cs`、`LlmLauncher.App/ViewModels/MainViewModel.cs`
> 校对：a8ebc01（2026-12-15 源码复核）

## 0. 一句话

`LaunchPlanBuilder.Build(...)` 形成不可变启动计划 → 确认框与实际启动**共用同一份** → 分配 `RunId` →
`Process` 起子进程 → stdout/stderr 带 `RunId` 写入 `EngineOutputHub` → 视图按需读快照或游标 →
`StopAsync` 杀整棵进程树并等待结果。实时 Hub 始终可用；磁盘副本是可选 sink，见
[`logging.md`](logging.md)。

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

拼装顺序（`LlmLauncher.Core/Launch/LaunchPlan.cs:BuildArgs`）：
1. `ModelArgFlag` 非空 → 先加 flag；**空串则不加** → 模型路径成为位置参数。
2. 加 `model.Path`（模型**永远由 UI 选中项决定**，只加这一次）。
3. **二选一**：`param.HasFile && param.Args.Count > 0` → 加 `param.Args`；否则 → 加 `engine.DefaultArgs`。
   **两个条件都要**：0 字节或全注释的 `.txt` 解析出空 `Args`，只看 `HasFile` 会把
   `--host/--port/--ngl` 整体吞掉、只剩 `-m <模型>`（引擎退到自身默认端口 → 测速/监控都拿不到 host/port）。
   `MainViewModel` 确认框侧用同一判据，保证「看到的 = 执行的」。
4. `portOverride` 非 null（第 4 个可选参数，默认 null）→ **替换**最后一个 `--port` 的值；
   参数里没有 `--port` 才追加一对。**替换而非追加**：追加会留下两个 `--port`，最终哪个生效取决于
   引擎的解析实现，不是可依赖的契约。用于「端口被占用 → 换一个空闲端口启动」。
   `--host value` / `--host=value`、`--port value` / `--port=value`、`--api-key value` /
   `--api-key=value` 都按最后一次出现解析；端口覆盖同样保留原参数的写法。

**NInfer 不加 `--model-id`**：引擎读 `.ninfer` 内置 `model_id`；仅当 `.txt` 显式写了才覆盖。
（`--help` 原文：`--model-id overrides the artifact identity.model_id reported by the server`。）

**确认框与实际启动共用同一份 `LaunchPlan`**：`DisplayCommand`、`LogCommand`、`Arguments`、`Environment`、`Endpoint`
、`ApiKey` 与冻结的 `EngineCapabilities` 都由同一个对象提供。`DisplayCommand` 只为 UI 展示，用 `Quote()` 转义；
`LogCommand` 是它的脱敏版（`--api-key` 的值、键名含 key/token/secret 的环境变量值替换成 `***`），日志与界面预览只用它；复制命令仍给 `DisplayCommand`；
**真正启动走 `psi.ArgumentList`**，路径带空格不用自己加引号。
计划同时保存 `ParameterTier` 与 `LaunchFingerprint`，供测速历史区分参数档/参数/环境/模型/二进制变化。
`Endpoint` 是 `EngineEndpoint`：声明值用于 UI 显示，`BindHost` 用于端口预检，`ConnectHost` 用于 TCP/HTTP，
`MetricsUri` / `ModelsUri` / `ChatCompletionsUri` 统一处理回环替换和 IPv6 方括号，API key 不进入该值对象。

> **`DisplayCommand()` 式的自写重算必须避免**：另写一份命令行拼装会在**无同名 `.txt` 时把默认参数整个丢掉**，
> 造成确认框与实际执行不一致。命令行只有 `LaunchPlan` 一份来源。

## 2. `Start` 的前置检查

1. `_proc != null && !_proc.HasExited` → 报「已有引擎在运行，请先停止。」（**单实例**）。
2. `plan.BinaryPath` 不存在 → 报错返回 `0`。
3. `plan.ModelPath` 不存在 → 报错返回 `0`。
4. 启动成功返回单调递增的 `RunId`；`0` 表示失败。

## 3. `ProcessStartInfo` 关键设置

| 属性 | 值 | 为什么 |
|---|---|---|
| `UseShellExecute` | `false` | 必须，否则拿不到 stdout/stderr |
| `CreateNoWindow` | `true` | 不弹控制台窗 |
| `WorkingDirectory` | `LaunchPlan.WorkingDirectory` | 生成计划时取 exe 所在目录；llama 要同目录 dll，NInfer 要同目录 ffmpeg 等 dll |
| `RedirectStandardOutput` / `Error` | `true` | 流式日志 |
| `StandardOutputEncoding` / `StandardErrorEncoding` | **UTF-8** | 两个引擎都输出 UTF-8；不设则 WinExe 无控制台时按系统 ANSI(936) 解码 → 中文乱码 |

**环境变量注入**：`UseShellExecute = false` 时子进程继承本进程环境，逐条写 `psi.Environment[kv.Key] = kv.Value`，
等效于终端里先 `set 变量名=值` 再启动引擎。每条同时 `Append("[env] {key}={value}")` 进实时 Hub；
键名含 key / token / secret / password 的（如 `HF_TOKEN`）值写 `***`。这些行在引擎磁盘开关开启时也会进入
引擎副本；**软件审计只记环境变量键名，不记值**，边界见 [`logging.md`](logging.md) §7。

**启动竞态**：启动前先在锁内分配 `RunId`、创建 `ActiveRun(Starting)` 并置 `_proc = p`，事件处理器捕获该
`RunId`，之后才 `p.Start()`。启动完成后只有当前会话仍为 `Starting` 时才转 `Running`；
极快退出时 `Exited` 已把状态转成终态，不会被启动线程覆盖回 `Running`。
旧会话的日志、退出和停止结果都因 `RunId` 不匹配而被丢弃。
`RunChanged(Starting)` 在第一条 `[env]`/`[cmd]` 日志和 `p.Start()` 之前发布，
让监控等订阅者先切换解析器与 metrics 目标，再接收新会话输出。

**启动前先记一行 `[cmd]`**（`LaunchPlan.LogCommand`，脱敏）进日志。

## 4. 停止语义（`StopAsync`）

1. 取 `_proc`。
2. 把当前 `ActiveRun` 状态切到 `Stopping`，登记 `_stopRequestedFor = p`。
3. 后台执行 `taskkill.exe /F /T /PID {id}`，`WaitForExit(5000)`。
   - `/T` = **杀整个进程树**（引擎的子进程也要清）。
   - `taskkill` 自己也必须 `UseShellExecute = false` —— 若为 `true` 则不允许重定向，会抛 `InvalidOperationException`。
   - 失败进入错误汇总，继续下一步。
4. 兜底：仍未退出 → `p.Kill(entireProcessTree: true)`，再有界等待 3 秒。
5. 确认退出 → `FinalizeExit` 清 `_proc`、写退出码、触发状态/退出事件，返回成功。
6. 仍未退出 → 状态回到 `Running` 并附错误，保留 `_proc` 供下一次停止重试，返回失败。

`Stop()` 是同步兼容入口，内部等待 `StopAsync()`；主窗停止和关窗流程直接等待异步版本。

> 只有确认进程退出才清引用。不得再用「吞掉异常后无条件 `_proc = null`」的旧语义。

## 5. 日志转发与线程模型

| 事件 | 触发线程 | 说明 |
|---|---|---|
| `EngineOutputHub.SessionChanged` | 启动线程 | 参数 = 新 `RunId`；旧 `RunId` 或更低 `RunId` 不替换当前会话 |
| `EngineOutputHub.LineAdded` | **后台线程** | 参数 = `EngineLogEntry`；只读通知，UI 不得逐行 `Dispatcher.UIThread.Post`（Avalonia 无 `BeginInvoke`） |
| `LogLine`（`Action<long, string>`） | **后台线程** | 兼容低层入口；窗体现在统一消费 Hub |
| `Exited`（`Action<long, int, bool>`） | **后台线程** | 参数 = `RunId` + 退出代码 + `userRequested`（是否我方停止） |
| `RunChanged`（`Action<ActiveRun>`） | **可能后台线程** | 启动、停止、退出引起状态变化；订阅方自行切线程 |

- `OnOutput` 直接 `Append(e.Data)`。
- `OnError` **必须先判空**：`DataReceivedEventArgs.Data` 在**流结束时为 `null`**，不判空就会拼出非空的
  `"[stderr] "`，`Append` 的空值短路失效 → 日志里每次收流都多一条伪 stderr 行。
- `Append` 对空/ null 短路，先写 `EngineOutputHub`，再分发兼容 `LogLine`。
- `MainViewModel` 另行订阅 `LineAdded`，按当前 `RunId` 把同一条目送入可选 `LogFile` sink；磁盘队列满或写失败不会回压 Hub。
- `SessionChanged` 在首条输出前绑定磁盘 sink。`StartAsync` 的 `ClearLog()` 只移动主窗显示游标，不删除、关闭或重建磁盘文件。
- `OnExited`：取 `ExitCode`（失败记 `-1`）→ `FinalizeExit` 校验 `RunId`/Process 仍是当前会话 →
  清理 `_proc` → `Dispose` → 记 `[done] 进程已退出，退出代码: {code}`（主动停止时追加「（用户请求停止）」）→
  触发 `RunChanged` 与 `Exited`。
- 旧会话迟到 `Exited`：只释放自己的 `Process`，不修改当前 `ActiveRun`，也不向 UI 抛退出事件。

### 5.1 `EngineOutputHub` 会话与订阅

- 每个当前 `RunId` 只有一个 `EngineOutputHub.Session`；新会话替换旧会话，旧 `RunId` 的后续写入直接丢弃。
- 每条 `EngineLogEntry` 含 `RunId`、会话内单调 `Seq`、时间、原文和 `EngineLogLevel`；
  等级由 `LogClassify.ClassifyLevel` 只计算一次，颜色由 UI 映射。
- 原文环形缓冲容量 **2000 条**；超出后一次淘汰最旧一段。`EngineOutputSnapshot.FirstSeq/LastSeq`
  同时给出当前可回灌范围，调用方不得把已淘汰的水位当成仍可查询。
- 会话同时维护唯一的 `LiveGenParser` 和 KV capacity 摘要；主窗指标条、监控页、测速页都从
  `EngineOutputHub.Snapshot()` 读同一份派生状态。
- `Append` 由独立发布锁串行化“分配 Seq → 更新原文/解析器 → 分发通知”，因此订阅者看到的 Seq 有序；
  `BeginRun` 也走同一把锁，旧会话事件不会跨进新会话。
- 每个订阅者单独 `try/catch`；一个订阅者抛异常不阻断其他订阅者，也不影响引擎读取。
- 需要连续显示日志的视图把事件当脏通知，再按自己的游标批量读取 `EntriesAfter(runId, seq)`；
  具体 UI 节拍归各窗体文档。主窗清空只把它自己的游标推进到当前 `LastSeq`。
- 测速页按 `RunId` 查询现存范围并维护请求水位；监控页读会话解析快照；都不读取 `LogBox.Lines`。

> **为什么 `Exited` 必须带 `userRequested`**：引擎被 `taskkill` 杀掉时退出代码同样是 **1**
> （实测 `taskkill` 掉的进程退出码就是 1，正常跑满几十分钟的长会话也一样）。只按 `code != 0` 判失败，
> 会让每次「停止」都以红点 + 失败文案收场。`_stopRequestedFor` 用 **Process 实例**比对而非布尔量：布尔量在新旧进程交接时
> 会串味（旧进程的 `Exited` 晚到，会把新进程的崩溃误判成主动停止）。登记在 `Stop()` 里**动手杀之前**完成
> —— `Exited` 可能在 taskkill 返回前后任意时刻到达，晚登记就会漏标。

## 6. 存活时间（监控页数据源）

| 成员 | 含义 |
|---|---|
| `ActiveRun` | 最近一次会话快照：`RunId`、状态、计划、启动时刻、退出码与错误。**锁保护** |
| `StartedAt` | 当前进程启动时刻；未运行为 `null`。**锁保护** |
| `Uptime` | `DateTime.Now - ActiveRun.StartedAt`；未运行为 `null`。**锁保护** |
| `IsRunning` | `_proc != null && !HasExited`。`HasExited` 抛异常（已 `Dispose`）→ `false`，不抛给调用方 |

> 监控页的「模型存活时间」读的就是这两个属性，**面板不自己数秒**。

## 7. 可选磁盘 sink（接线层）

`LogFile` 不再是每次启动必开的单文件副本。默认关闭；只有引擎日志开启时，`MainViewModel` 才在
`OnOutputSessionChanged` 中调用 `BeginEngineLogLocked`，把后续 `LineAdded` 写入同一 `RunId` 的后台队列。
关闭、队列饱和或 IO 故障都只影响磁盘副本，实时 Hub/UI 仍照常消费。

运行中关→开会以同一 `RunId` 新建分段；开→关会结束当前分段。设置优先级、分段与保留策略、
旧根文件清理、健康降级和当前 RunId 导出均以 [`logging.md`](logging.md) 为单一事实源，本页不重复细则。

## 8. 启动失败恢复动作与脱敏诊断包

- 启动失败（`MainViewModel.cs:StartAsync` 异常或 `Start` 返回失败）与引擎非 0 异常退出（`OnEngineExited`）弹出失败对话框：复制错误 / 打开日志目录 / 导出脱敏诊断包 / 关闭。
- 诊断包由 `DiagnosticsPackage.BuildSummary` 与 `DiagnosticsPackage.ExportZip`（`LlmLauncher.Core/Diagnostics/DiagnosticsPackage.cs`）生成，写到 `StateRoot\diagnostics\LlmLauncher-diagnostics-<yyyyMMdd-HHmmss>.zip`，内含 `summary.txt` 与 `recent-errors.log`。
- 脱敏规则：`LaunchPlan.RedactArguments` 遮罩 `--api-key` 等开关值；环境变量名含 key/token/secret/password 时值写 `***`；错误文本与日志行再经 `DiagnosticsPackage.Redact` 擦除已知密钥、`Bearer <token>`、`api_key=...` 等模式。
- 「打开日志目录」先解析并创建日志根目录，失败则回退 `StateRoot`（`ResolveLogDirectorySafe`）；日志目录为空或不可建时不再出现空路径死路。

## 9. 排查清单

| 现象 | 查什么 |
|---|---|
| 引擎日志中文乱码 | `StandardOutputEncoding` / `StandardErrorEncoding` 是否被改成默认 |
| 日志里每次收流多一条空的 `[stderr]` | `OnError` 的判空被删了 |
| 停止后仍有占显存的进程 | `/T` 是否还在；`Kill(entireProcessTree: true)` 兜底是否还在；失败时 `_proc` 是否被错误清空 |
| 确认框命令与实际执行不一致 | 确认框和 `Start` 是否都消费同一个 `LaunchPlan`（别自写重算） |
| 旧会话退出把新会话打成已停止 | `FinalizeExit` 是否同时校验 `RunId` 与 Process 实例 |
| 启动失败但进程已起来 | `Start` 的竞态顺序（`RunId`/`_proc` 必须先于 `p.Start()` 和事件绑定） |
| 新日志文件混入上一轮尾部 | `SessionChanged` 是否在首行前更新 sink 的 RunId，`LineAdded` 是否按 RunId 过滤 |
| 引擎磁盘关闭后 UI 也没日志 | 是否误把 UI Hub/LogFeed 接到磁盘 sink 状态；实时链路必须独立 |
| 引擎日志写不出去但界面正常 | 查 `LogFile` 健康快照与降级提示；不得让 sink 异常回压 stdout 或阻断 Hub |
| 运行中开/关日志没有同 RunId 新分段 | 查 `ApplyLoggingSettings` 的开关切换分支，以及 `_logFileRunId` 是否仍是当前会话 |
| 高速日志下 UI 卡顿 | 是否仍逐行 `Dispatcher.UIThread.Post`；应从 Hub 游标批量读取，事件只置脏标记 |
| 后开测速缺历史行 | 是否按 RunId 查询 Hub 的现存缓冲；不要从 `LogBox.Lines` 或主窗过滤结果回灌 |
| 后开监控缺历史读数 | 是否读 `EngineOutputHub.Snapshot().Live`；不要新建窗体私有解析器 |

> AI生成

