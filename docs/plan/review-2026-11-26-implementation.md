# 实现复核报告（2026-11-26）

> 读者：下一次改动前后想知道「哪里欠账、先修什么」的人
> 覆盖源码：（无对应源码；带日期评审快照，冻结）
> 校对：822f97f

## 口径

五位专家并行复核、互不通信：Software Architect（分层与扩展）、Code Reviewer（代码级缺陷）、Performance Benchmarker（热路径与口径）、Application Security Engineer（输入面）、Reality Checker（验收兜底）。本文是主编汇总，**每条都回到源码重新核对过**；引用一律用 `文件:符号`，不用行号。

没做的事：没有运行时取证 —— 没启动真实引擎、没开监控窗、没量内存或 CPU；性能数字是沿代码路径的推算，逐条标「估算」。有一条专家主张经核对**不成立**，单独记账（§4）。

## 一句话结论

骨架是对的：`App → Core` 单向、层间传不可变快照（`CatalogSnapshot` / `ConfigLoadSnapshot` / `EngineOutputSnapshot`）、日志有单一所有者（`EngineOutputHub`）且生产侧不落盘（`LogFile` 有界队列）。这三条比多数同规模项目干净，**不要为了「更分层」去动它**。

要修的是 6 条会被用户看见的正确性或一致性问题（IR-01..06）和 3 条热路径浪费（IR-07..09）；没有 P0，没有必须重写的地方。最贵的一件事不是代码，是「就绪」有两套定义。

## 1. P1：先修，用户看得见

### IR-01 退出链：引擎没停掉也照常退出

- 位置：`LlmLauncher.App/App.axaml.cs:OnExit` 与 `ExitAsync`；`LlmLauncher.App/ViewModels/MainViewModel.cs:BeginDispose`；`LlmLauncher.Core/Launch/LauncherService.cs:StopAsync`。
- 事实：`OnExit` 是 `async void`；`ExitAsync` 里 `MarkClosing`、关监控窗、`await DisposeAsync()` 三处全 `catch { }`，随后 `finally` 立刻 `Shutdown`。`StopAsync` 的 taskkill 失败被吞，退回 `Kill(entireProcessTree)` 的结果也没回给调用方。
- 为什么：这是唯一会「留下占显存的后台进程、用户还不知道」的路径。下次启动只会提示「已有引擎在运行」，那时用户已经找不到是谁。
- 修法：`ExitAsync` 收下停止结果 —— 停掉就正常退；失败（进程仍在）写一条崩溃日志或状态提示，并再等一个有界超时。`OnExit` 改成有界等待（`MainWindow.Closing` 已判断 `IsRunning`，也可在那里同步停）。
- 验收：启动引擎 → 托盘「退出」→ 3 秒后任务管理器里没有引擎 PID；人为让 taskkill 失败后 `logs/` 有记录。

### IR-02 「就绪」有两套定义：TCP 能连不等于服务可用

- 位置：`LlmLauncher.App/ViewModels/MainViewModel.cs:ProbeReadyAsync`；`LlmLauncher.Core/Bench/BenchmarkService.cs:ProbeReadyAsync`。
- 事实：主窗裸 `TcpClient.ConnectAsync`，30 轮 ×（1 秒间隔 + 400 毫秒连接超时），文案写「30 秒未响应」；测速侧走 HTTP `GET /v1/models`，已把 401/403/404 分成永久失败并给中文原因。主窗不看 apiKey，也不区分端口被别的程序占着。
- 为什么：带 `--api-key` 的引擎会出现「主窗说已就绪、点测速立刻报 401」；端口被无关进程占用时主窗误报就绪。按轮数计时实际最长约 42 秒，且停止或关闭后探测还跑到轮数用完（没有取消令牌）。
- 修法：Core 出一个 `WaitReadyAsync(endpoint, apiKey, deadline, ct)`（HTTP 语义，复用 `BenchProbeResult`），主窗与测速窗都调它，删掉 TCP 版。
- 验收：带 key 引擎启动后两窗结论一致；端口让无关服务占用时主窗给「不是 OpenAI 兼容服务」；停止后 1 秒内探测任务归零。

### IR-03 Launch 与 Bench 互相依赖，还压在每行日志的热路径上

- 位置：`LlmLauncher.Core/Launch/EngineOutputHub.cs:Append` 调 `BenchmarkService.ParseKvCapacity`；反向 `LlmLauncher.Core/Bench/BenchmarkService.cs` 构造函数吃 `EngineOutputHub`。
- 事实：两个方向在同一程序集里，编译器不管；`ParseKvCapacity` 是纯静态函数，所以没有死锁，但归属错了 —— 启动层的日志 hub 认识测速模块。每行日志还要构造一个单元素数组，并在 KV 命中前反复跑同一条正则。
- 为什么：日志格式一改就要动测速模块，测速一重构就要动启动日志。这是加第三种日志家族时会爆炸的地方。
- 修法：把 `ParseKvCapacity` 搬到解析器一侧（`LiveGenParser` 或同文件的 `EngineLogLines`），`Append` 直接传 `line`；测速侧改调用点或留一个转发。
- 验收：`rg BenchmarkService LlmLauncher.Core/Launch` 为空；`--selftest` 里 KV 容量断言继续绿；启动一次真引擎，KV 行仍进指标条。

### IR-04 「跳下一条错误」只搜界面上还留着的 2000 行

- 位置：`LlmLauncher.App/Views/MainView.axaml.cs:FindNextError`；窗口上限在 `LlmLauncher.App/ViewModels/MainViewModel.cs:MaxUiLogLines`。
- 事实：只看 `LogLines`，而它被裁到最近 2000 行（一次裁 200）。错误滚出窗口后永远跳不到，提示语却和「真的没有错误」是同一句。
- 为什么：长跑一条日志几千行是常态；用户点「下一条错误」得到「没有错误」，会把真实故障当成没事。
- 修法：按 seq 去 `EngineOutputHub` 的全量会话行里找下一条 Error；或者退一步，区分「当前窗口无错误」与「更早的错误已滚出窗口」。
- 验收：造 2500 行且第 100 行是错误，点「下一条错误」能定位，或明确提示已滚出。

### IR-05 `--api-key` 明文进运行日志与界面日志区

- 位置：`LlmLauncher.Core/Launch/LaunchPlan.cs:DisplayCommand`；`LlmLauncher.Core/Launch/LauncherService.cs:Start` 里 `Append("[cmd] " + plan.DisplayCommand)`，`[env]` 行同样原样写。
- 事实：参数文件里写 `--api-key=sk-...`，启动后整行进 `logs/` 与界面日志；环境变量覆盖里的 token 也一样。
- 为什么：日志会被截图、贴给同事、进 issue。密钥是本机的，但泄露链路是真的。
- 修法：加 `LaunchPlan.LogCommand`（脱敏版：`--api-key` 后一个 token、`--api-key=` 后的值、env 里键名含 key/token/secret 的值都替换成 `***`），预览与日志读它，启动仍用原始 `Arguments`。
- 验收：txt 里加 `--api-key=sk-test-123`，日志与预览显示 `***`，引擎仍能鉴权通过。

### IR-06 `RefreshAll` 是 `async void`，且 `try` 外还有会抛的语句

- 位置：`LlmLauncher.App/ViewModels/MainViewModel.cs:RefreshAll`。
- 事实：`try` 从 `Task.Run` 前一行才开始，前面的 `_refreshCts?.Cancel()` 与两次 `_ui` 读取在 `try` 外；同一文件 `BeginDispose` 里同样的 `Cancel` 却包了 `try`。函数体里 `prevEngine` / `prevModel` 算完从未使用（`ApplyCatalog` 又算一遍）。
- 为什么：今天只在 UI 线程调用所以还没炸，属于「将来谁在 try 外加一个 await 就崩进程」的定时炸弹，而且两处写法自相矛盾。
- 修法：`private async Task RefreshAllAsync()`，语句移进 `try`，命令处 `_ = RefreshAllAsync()`；顺手删掉两个死变量。
- 验收：构建 0 警告；对已释放的 CTS 调 `Cancel` 也不再崩（可加一条 selftest 断言）。

## 2. P2：有数字才改，先修再说收益

### IR-07 日志热路径三处白做：全表找下标、双拷贝、每次重算投影

- 位置：`LlmLauncher.Core/Launch/EngineOutputHub.cs:EntriesAfter`；`LlmLauncher.App/ViewModels/MainViewModel.cs:FlushOutput`。
- 事实：① `EntriesAfter` 用 `FindIndex(x => x.Seq > seq)` 从头扫（缓冲区头部一直在被裁，等于每次白扫），再 `GetRange` 拷一份、`ToArray` 再拷一份；seq 连续自增，「裁剪后首行 seq」就是可用保单。② 裁剪用循环 `RemoveAt(0)`，一次最多 200 次集合通知。③ `RefreshLogProjection` 每次 flush 无条件跑两遍 `Count(predicate)` 并重建摘要字符串 —— 这处估算只有几十微秒，不是热点，但可顺手增量。
- 修法：下标换算 `seq - Lines[0].Seq + 1`，返回 `IReadOnlyList` 去掉 `ToArray`；裁剪改一次 `RemoveRange`；警告与错误计数在追加、裁行时增减，只在真的追加过时刷投影。
- 验收：selftest 断言「随机增删后增量计数 == 全量重算」；2000 行时 `EntriesAfter` 单次不产生新数组（`GC.GetAllocatedBytesForCurrentThread` 前后差）。

### IR-08 日志文件每行一次 flush（在专用 writer 线程上）

- 位置：`LlmLauncher.Core/Launch/LogFile.cs:WriteLoop`。
- 事实：`StreamWriter` 开了 `AutoFlush = true`。生产侧是对的 —— `Write` 只入有界队列，满则丢弃并计数，绝不回压引擎（这条被误报过，见 §4）；但 writer 线程对每行做一次系统调用。
- 为什么：1000 行/秒就是 1000 次系统调用；被杀软或机械盘放大后，日志线程常年占一两个百分点，还拖慢停止时最后几行的落盘。
- 修法：缓冲流（32–64 KB）+ 每 ≤1 秒或满缓冲 flush，`Dispose` 兜底；保留掉行计数与结束时 `# dropped N lines`。
- 验收：同一段 1 万行日志，写入 CPU 时间下降；文件内容完整、`dropped` 行仍在。

### IR-09 没打开监控页时，采样也是 1 秒一次全量 LHM

- 位置：`LlmLauncher.Core/Monitor/SystemSampler.cs:Loop`；`LlmLauncher.App/ViewModels/MainViewModel.cs:OnRunChanged`（起监控 VM 的注释：为电费积分）。
- 事实：会话一开始就起采样，每秒对所有 hardware 与 subhardware 调 `Update()`；LHM 的 CPU 组是已知偏贵的驱动查询（估算 5–40 毫秒/次，需埋点确认）。
- 为什么：电费只需要功率的时间积分，`EnergyMeter.Sample` 已按时间戳积分、断档超过 30 秒才丢段，所以 2–5 秒一次不损精度。
- 修法：无监控视图时降到 2–5 秒，监控页或独立壳打开时回 1 秒；间隔做成常量。
- 验收：关着监控页跑 10 分钟，launcher 的 CPU 占用下降；同场景电量 Wh 与 1 秒采样相差 <2%。

## 3. P3：结构，按需再做

### IR-10 `MainViewModel` 2096 行：只值得抽两处，其余别动

- 位置：`LlmLauncher.App/ViewModels/MainViewModel.cs`。
- 事实：21 条命令、8 个构造依赖、2 个定时器、4 个 Core 事件订阅、目录扫描、选择级联、日志管道、退出编排全在一个类。但很大比例是 Arc 绑定的扁平属性，拆 partial 只是换个地方堆。
- 修法：只抽两处有独立状态的边界：① `LogFeed`（显示游标、过滤、裁剪、计数，可进 Core 并被 selftest 覆盖）；② 选择摘要（`ReloadParam` 与 `UpdateParamCard` 合成一次 Core 调用，读文件与规划一起返回）。其余保持原位。
- 验收：`MainViewModel` 小于 1500 行；`LogFeed` 的 selftest（追加 2500 → 窗口 2000 → 裁剪保留尾部 → 切过滤档后计数正确）绿；UI 五条手工路径逐条过（清空、过滤、跳错、导出、自动滚动）。

### IR-11 交付门禁只有构建，`--selftest` 靠人记得跑；App 层测不到

- 位置：`LlmLauncher.App/Program.cs:Main`（`--selftest` 在 Avalonia 初始化前 `Environment.Exit`）；各 `RunSelfTest` 定义分散在 Catalog / Launch / Bench / Config。
- 事实：`--selftest` 串起 11 个 `RunSelfTest` 入口，覆盖 Config（含目录覆盖回落、坏 JSON 拒写、电费数学）、Launch、Bench、Catalog、LogFile；`UiState`、`CrashLog`、托盘、日志过滤与跳错、退出链零覆盖，而且**结构上测不到**（App 层代码在 selftest 里跑不到）。
- 为什么：两个会写盘的持久化写者里，运行时覆盖有断言、`ui-state.json` 没有；历史上被打坏过的正是这类地方。
- 修法：① 加 `scripts/verify.ps1`：`dotnet build` + `LlmLauncher.exe --selftest`，退出码 0 或非 0，一条命令当门禁；② 能搬的纯逻辑搬进 Core 再补断言（`UiState` 序列化往返、`CrashLog` 的噪声分类表、日志投影增量计数）；③ App 层保留固定手工清单兜底。
- 验收：脚本退出码 0；故意改坏一条断言后脚本必须非 0；手工清单含启动、停止、退出后无孤儿、托盘、日志五路径。

### IR-12 Core 声明「UI 框架无关」，实际钉死 Windows 与 LHM

- 位置：`LlmLauncher.Core/LlmLauncher.Core.csproj`（`net10.0-windows`、`LibreHardwareMonitorLib`）；只有 `SystemSampler` 用 LHM。
- 事实：目标框架与包依赖让「类库与 UI 框架无关」只对 UI 成立、对平台不成立。
- 修法：二选一 —— 抽 `LlmLauncher.Hardware` 工程，或写进 `docs/decisions.md` 明确「Core 允许平台与供应商依赖，换单工程简单」。先记决策，别拆。
- 验收：要么 Core 工程无 LHM 且构建 0 警告；要么决策表有一条带日期的条目。

## 4. 被证伪的一条（记账）

「日志每行在引擎 stdout 线程同步写盘、反向拖慢引擎」—— **不成立**。`LogFile.Write` 只做队列写入（有界、满则丢弃并计数），真正的写盘在独立 `WriteLoop` 线程。要修的是该线程的每行 flush（IR-08），不是回压。

同轮另两条修正：

- 「80 毫秒刷新两次全表 Count 是热点」——量级只有几十微秒，且 `OnLogTimerTick` 有脏标记早退；真开销是同函数里的裁剪循环（IR-07）。
- 「能量表可能按 UI tick 重复累加」——`EnergyMeter.Sample` 按采样时刻差积分并显式处理超过 30 秒的断档，口径是对的。

## 5. 已核查合理，别动

- 进程启动一律 `psi.ArgumentList.Add` 且 `UseShellExecute=false`（`LauncherService.cs:Start`）—— 没有字符串拼命令行，引号不会破防；`Quote()` 只服务预览。
- CSV 已有转义：换行改空格、公式前缀加单引号、引号双写，且有 selftest 断言（`BenchHistoryStore.cs:Csv`）。
- `RuntimeOverrideStore` 用版本号加文件指纹做乐观锁、锁内重读-改-写、原子替换 —— 全项目最正面的样本。
- 日志生产侧有界队列加掉行计数；`_logPending` 脏标记早退；`EntriesAfter` 在锁内拷贝，调用方可以安全遍历。
- 所有跨线程回调带 run-id 守卫；`_stopRequestedFor` 区分「用户停止」与「崩溃」（两者退出码都是 1）。
- 目录扫描可取消且有 generation 守卫；`RefreshAll` 里两个前值变量未使用，属可删死代码（随 IR-06 顺手）。

## 6. 没验证的（别当结论）

- 测速是否丢弃首轮、取均值还是中位数（`BenchmarkRunner` 未逐行读）；每请求前缀随机盐使 prefill 全是冷 KV，是设计选择，但文档没写，容易被读成稳态吞吐。
- 趋势图是否真按运行指纹、档位、出、src 四列过滤（CSV 存了这四列，画图侧未核）。
- `EngineMetrics` 出错退避 5 秒期间的读数在 UI 上没有陈旧标记，看起来像实时。
- `docs/decisions.md` 里「目录设置只校验改动过的项」未在对话框里核到完整实现。
- 引擎侧包装脚本（`run-strata.bat` 等）不在仓库内，参数是否安全展开未验证。
- 性能数字全部是推算，没有 dotnet-counters 或 ETW 实测。

## 7. 实施顺序（每批一个提交，可独立回滚）

1. 批一（半小时，本机可验）：IR-06 → IR-04 → IR-05 → IR-03，改完跑构建与 `--selftest`。
2. 批二（半天，需真机）：IR-02 → IR-01，启动、停止、退出三条路径手工验。
3. 批三（半天，带测量）：IR-07 → IR-08 → IR-09，每项改前改后各跑一次同一场景。
4. 批四（按需）：IR-11 门禁 → IR-10 抽 `LogFeed`；IR-12 只写决策记录。

## 8. 取证覆盖

- 专家：Software Architect / Code Reviewer / Performance Benchmarker / Application Security Engineer / Reality Checker 各一轮；主编对全部引用位置做了二次核对（读源码或 grep）。
- 覆盖：Catalog / Launch / Bench / Config / Monitor 主链，加 App 的启动、退出、日志、托盘。
- 未覆盖：`Views/*.axaml` 的视觉层（上一轮 UI 复核已做）、`EnvDialog` 与 `DirectoryDialog` 全逻辑、真实运行时取证。

> AI生成
