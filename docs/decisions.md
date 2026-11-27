# 错误处理、风险与已定项

> 读者：要改错误处理策略、评估风险、查「为什么这么定」的人。
> 覆盖源码：（无对应源码；决策类文档，横跨全局）
> 校对：d6eea21（HEAD；日志决策随工作树实现复核）

## 0. 一句话

**降级不崩**：配置/引擎/模型/参数任一环节出错，都退到可用状态并留一条可读的警告，绝不让 UI 崩掉。
**单一来源**：风险表只有这一张。

## 1. 错误处理策略

| 场景 | 处理 |
|---|---|
| `config.json` 缺失 | `ConfigLoadSnapshot.Diagnostics` 返回结构化诊断，按空配置继续（引擎列表空 + UI 提示），**不抛异常** |
| `config.json` 解析失败 | 同上（catch + 提示） |
| `runtime-overrides.json` 读取/解析失败 | 返回候选快照诊断并忽略运行覆盖，旧 `config.json` 的「模型」节点继续生效；保留原文件，不用空快照覆盖 |
| `runtime-overrides.json` 写入失败 | `ModelEnvSaveResult.Success = false` + 结构化诊断；原文件不变，不放宽为仅内存保存 |
| `runtime-overrides.json` 并发保存 | 进程内锁 + `runtime-overrides.json.lock` 跨进程锁；在锁内重新读-改-写，避免后写覆盖前写 |
| 运行覆盖里的目录不存在 / 为空 | 回落 `config.json` 的同名键并写一条诊断；「目录设置」只允许保存存在且非空的引擎 / 模型目录，且只校验改动过的项 |
| 改目录后引擎名没变、模型列表还是旧的 | `MainViewModel.cs:ApplyCatalog` 在恢复选择之前显式重建当前引擎的模型集合（`OnEngineChanged`）——`SelectedEngineName` 值不变时 setter 不触发级联 |
| 已存在的运行覆盖文件损坏后再次保存 | 拒绝覆盖并报错；先由用户修复或用 `.bak` 恢复，避免丢掉其他模型 |
| 引擎 exe 不存在 | 该引擎不列入列表，`CatalogSnapshot.Diagnostics` 说明原因 |
| 同名 exe 命中多个 | 取全路径**字典序第一个**（确定性）+ 警告提示用 `exe路径` 明确指定 |
| `exe路径` 写了但不存在/格式非法 | **失败关闭**并诊断；不回退搜索另一份同名 exe |
| 模型目录为空 | UI 空态（「该引擎下未找到 *.<格式> 模型」） |
| 模型目录/子目录**扫不动**（IO/权限异常） | 返回 `CatalogDiagnostic`，其余目录继续扫描，主窗诊断区展示 |
| `config.json` 的「测速」被显式写成 `null` | `ConfigService.Load` 的 `??=` 兜底补成默认值（属性初始化器挡不住显式 `null`），不把 NRE 留给测速页 |
| 参数文件缺失 | 用引擎默认参数；参数卡明确写出「无同名 .txt → 使用默认参数」 |
| 参数文件存在但**解析不出参数**（0 字节 / 全注释） | 同样回退引擎默认参数 —— 判据是 `HasFile && Args.Count > 0`，只看 `HasFile` 会吞掉 `--host/--port/--ngl` |
| 参数文件读失败 | 视作无（`HasFile = false`）→ 改用默认参数 + 警告，不 crash |
| 路径重写未命中且文件不存在 | 原样保留 + `ParamReadResult.Diagnostics` 提示「启动可能失败」 |
| 模型文件不存在（启动时） | `Start` 返回 false + 明确文案，UI 恢复按钮 |
| 启动异常 | catch 后返回 false + 文案，UI 恢复按钮 |
| 已有引擎在运行 | 拒绝第二次启动（「已有引擎在运行，请先停止。」） |
| 进程退出 | `Exited` → UI 恢复按钮；启用相应 sink 时，软件审计与引擎结束页脚记录退出码，默认关闭不影响实时 UI |
| `taskkill` 失败 | 吞掉异常，改用 `Kill(entireProcessTree: true)` 兜底 |
| 传感器读不到 | 一律 `null`（**绝不用 0 顶替**）；CPU 温度/功耗额外加 `>0` 守卫（PawnIO 不通时 LHM 返回 0 而非 null） |
| 硬件监控打开失败 | 面板显示错误文案，5s 后重试，不抛给 UI |
| 日志文件写失败 | 引擎/软件 sink 故障熔断并报告健康；崩溃写入失败不阻断退出；引擎实时 Hub/UI 不中断，主流程与设置不因磁盘副本失败而崩溃（[`modules/logging.md`](modules/logging.md)） |
| 进程级未处理异常（UI 线程 / 后台线程 / 未观察的 Task） | 崩溃日志默认关闭；启用时 `CrashLog` 写月度 `logs/software/crash/` 目录并保留最近若干份。路径、旧根纳入清理与隐私边界见 [`modules/logging.md`](modules/logging.md) |
| 弹窗从后台线程发起 | `DialogService` 统一 `OnUiAsync`：Arc 的 `Dialog` / `Alert` 只能 UI 线程建控件，跨线程会走 `ModalSurface.get_Title` 的线程校验抛 `InvalidOperationException` 直接带走进程（2026-11-26 测速闪退） |
| `ui-state.json` 读写失败 | 读失败 → 全空（等于没记忆）；写失败静默。丢了无害 |
| 关闭窗口时引擎仍在跑 | 普通关窗 = 缩到托盘（引擎继续跑）；托盘「退出」才真退出 |
| 退出时停止引擎超过 10 秒 | 不为退出无限等待：最多等 10 秒，软件 sink 启用时审计记 `app.exit_timeout`；崩溃 sink 启用时另写「退出超时」备注。随后照样保存几何并 `Shutdown`，日志收尾细则见 [`modules/logging.md`](modules/logging.md) |

## 2. 风险与对策

| 风险 | 对策 |
|---|---|
| `.txt` 里写着旧模型的 `-m`，把 UI 选中的模型顶掉 | 剔除模型参数（实测：重复 `-m` 是「后值盖前值」） |
| 默认参数与 `.txt` 叠加导致重复 `--host/--port` | **二选一**，不叠加（与 `llamacpp-start.bat` 一致） |
| 路径重写误命中（同名文件很多） | 只按**相对尾**（含父目录）匹配 + 要求 `File.Exists`；未命中保持原样 + 警告 |
| `mmproj-*.gguf` 被当成模型 / `--mmproj` 被剔成悬空 | 前缀排除；`PathValueFlags` **连值保留** |
| NInfer `--model-id` | 默认不传，读 `.ninfer` 内置；仅 `.txt` 显式写才覆盖 |
| 日志像 llama 但服务端拒绝 `stream_options` | `EngineCapabilities.SupportsStreamUsage=false` 独立关闭，日志解析仍可保持 Llama |
| 新日志/metrics 格式不认识 | `日志族=none` / `metrics格式=none` 显式关闭；未知格式默认不猜 llama 或轮询 `/metrics` |
| 配置类模型旁有同名 `.txt` | `ModelParameterMode=config` 时忽略默认/预设参数文件，命令只传模型配置本身 |
| 自定义模型/路径 flag | `额外模型参数` / `路径参数` 进入冻结能力；inline `--flag=value` 不会被裸后缀规则误删 |
| 同名模型换参数档 / args / 环境 / 后端后趋势失真 | CSV 追加参数档与启动指纹；趋势默认只比较同指纹；旧行保留但不混画 |
| 包装脚本路径不变但底层引擎升级 | 配置 `引擎版本` 显式参与启动指纹 |
| 历史 CSV 被占用 / 空文件 / 未知表头 | 写入重试一次；空文件补表头；未知布局拒绝追加并保留原因，不误标已落盘 |
| 两个 `ninfer-serve.exe` 无法靠搜索决定 | `config.json` 的 `exe路径` 显式钉死 + 命中多个时警告 |
| 路径基准用错 API（`AppContext.ExecutablePath` 并不存在） | 统一 `AppContext.BaseDirectory` + `config.json` 唯一一份、运行时向上定位 |
| 双份 `config.json`（源文件 + 输出目录副本）导致改了不生效 | 去复制，`ConfigService.FindRoot` 只认第一份命中的 `config.json` |
| 程序保存环境变量时改写手写配置、丢注释 | 配置只读；环境变量写独立 `runtime-overrides.json`，原子替换并保留单份 `.bak` |
| 运行覆盖文件写一半或两个实例互相覆盖 | 同目录临时文件 + 刷盘 + 原子替换；进程内锁 + 文件锁内重读再写 |
| 清空环境变量后旧 `config.json` 的值又“复活” | 保存空环境变量时保留空覆盖节点，按“键存在即整组优先”屏蔽旧值 |
| 换模型目录后 `ui-state.json` / 环境变量键失配 | 模型键一律「相对模型目录」，换目录即视为全新清单；旧键不迁移、不串用，界面回到默认选择 |
| 目录设置弹窗把不可用的路径写进运行覆盖 | 改动过的引擎 / 模型目录必须非空且存在才允许应用；清空某项 = 删掉该项覆盖、回到配置值 |
| 大模型首启动慢 / 看不到进度 | 异步 + 流式日志（`BeginOutputReadLine`） |
| 进程树未清（llama-server 会有子进程） | `taskkill /F /T` + `Kill(entireProcessTree: true)` 兜底 |
| 跨线程改控件 | 事件统一经 `Dispatcher.UIThread.Post`/`Invoke`/`InvokeAsync` 回 UI 线程，配 Closing guard 并吞 `ObjectDisposedException`（见 [`architecture.md`](architecture.md) §2 共用 UI 件） |
| 端口冲突 | `config.json` 改默认端口；启动前 try-listen 预检并写进确认框 |
| 中文路径/文件名 | 全程 UTF-8；`ArgumentList` 自动处理引号与空格 |
| CPU 温度/功耗在管理员下也读不到（PawnIO 通道不通） | `LibreHardwareMonitorLib` **≥0.9.6**（0.9.5 用 `\\.\PawnIO` 打不开 PawnIO 2.x）；仍为 0 则更新 PawnIO 驱动；面板不显示 0 只显示 `—` |
| 传感器读不到被当成 0 展示 | `SystemSampler` 读不到一律 `null`；CPU 温度/功耗加 `>0` 守卫 |
| 面板把「上一请求」的 prefill/draft 冒充实时 | `LiveGenParser.Freshness` 区分 `Live` / `LastRequest`，面板分别措辞 |
| 死进程的读数挂在面板上 | 三块实时瓷砖统一 `!_launch.IsRunning` 守卫，服务一停立刻撤下 |
| 进度条空槽被读成「0%」 | 只画有天然上限的 6 项，其余整条 `Visible = false` |
| 自绘控件截图空白导致误判功能失效 | 用 `PrintWindow(hwnd,hdc,2)` 抓真窗口 + UIA 读控件真实文本，不用 `DrawToBitmap`；Avalonia 控件须从 UIA 树取值，不信截图肉眼判读 |
| 非 NVIDIA 机器无 GPU 传感器 | `Available` 只看 CPU/内存；GPU 项显示 `—`，不抛异常 |
| 测速读数被 KV 缓存命中污染 | prompt 首部拼随机盐（复用测试除外，它就是要测缓存） |
| 引擎控制台行解析静默失配 | 正则**一律不 `^` 锚定**（行带时间戳 + 级别前缀） |
| 测速页/CSV 记录错误口径 | 启动那一刻的 `LaunchPlan` 快照 + `BenchViewModel.RunId` / `CurrentRunId` 比对 |
| 深色主题下写死的控件配色与主题不一致 | 统一走 Arc 语义 token（主色、面板、边框、文字、状态浅底与图表系列），按钮用 `arc:Button Variant`，下拉与选择用 Arc 语义控件；**以 `PrintWindow` 取的像素 + UIA 读的真实文本为准**，别信赋过值 |
| 空态只留一个「—」/ 一片空白，不说为什么 | 统一口径**「为什么空 —— 怎么办」**：原因写在读数同一行的次级小字上（Arc token `TextSecondary`/`TextMuted`，原 `DimC`；卡片条空态文本／日志空态提示／参数井空态提示／监控瓷砖 note） |
| 同进程第二个 LHM `Computer` 被 `Close()`，打死还活着的第一个 | 显存预检 `ProbeVram` 的 GPU 专用 `Computer` 提成静态 `_probe`：**只开一次、进程内复用、绝不 `Close()`**（LHM 的 `Ring0` 进程级共享，任何 `Close()` 都会关掉它 —— 监控页开着时点「启动服务」曾让面板永久变瞎） |
| 文档与实现漂移 | 见 [`README.md`](README.md) 的 R1–R7；**冲突时先改代码跑通，再回改文档** |

## 3. 已定项（用户已答）

1. **引擎范围**：✅ `llama_cpp` + `llama-kvmem_cpp` + NInfer 系；都要能启动。
   当前引擎表见 [`reference/config.md`](reference/config.md)。
2. **模型格式**：✅ `.gguf` + `.ninfer`，都要扫（统一根、递归）。
3. **.NET 版本**：✅ 本机 .NET 10（10.0.401）；TFM = `net10.0-windows`。
4. **工程命名**：✅ `LlmLauncher`（`LlmLauncher.csproj`）。
5. **参数规格**：✅ 同名 `.txt`；**只读**；引号感知 + 去 exe 名 + 去模型参数 + 路径重写；
   无 → **改用**默认参数（不叠加）。
6. **引擎/模型对应**：✅ 选引擎后模型按**格式**过滤（统一 `模型目录` 递归）。
7. **NInfer `--model-id`**：✅ 默认读 `.ninfer` 内置；仅 `.txt` 显式写才覆盖。
8. **默认参数来源**：✅ 本机真实 bat，**不是** `start_4090.bat`（那个模型本机没有）。
9. **性能监控**：✅ 参考 `denjhang/llama-monitor` 但**只做「电脑性能 + 面板读数」**，
   不移植其 tee 代理 / live-gen 落盘 / 复活狗 / 上下文占用率；
   ✅ **放行打破零 NuGet**，引 `LibreHardwareMonitorLib` 0.9.6；
   ✅ 面板含实时 tok/s、prefill 速度、draft 命中、模型存活时间；✅ 进度条只画有天然上限的项。
10. **不做**（用户裁决）—— ① `--api-key` / `[env]` 明文进日志：2026-11-26 **已推翻**（IR-05）。
    现日志与参数预览用 `LaunchPlan.LogCommand` 脱敏（凭据 flag 名不分大小写，分离与 `=` 两种写法都打 `***`；环境变量键名含 key/token/secret/password 的值打码），「复制命令」按钮仍给原文；
    ② 「停止后 1 秒内重启可能双实例」：不接受这种极限时序作为修复理由。
11. **UI 重构方向**：✅ 按已确认的深色 Arc 操作台实施；主窗使用 `ArcWindow` + `TitleBar`，
    准备/运行双视图，监控与测速保持独立非模态窗。运行中选择控件只读，要改下一轮先停止；
    此交互变化是已确认设计，实施时不得静默改回可编辑。
12. **Core 的平台与供应商依赖**：✅ 2026-11-26 定：`LlmLauncher.Core` 继续钉 `net10.0-windows`
    并引用 `LibreHardwareMonitorLib` 0.9.6（全库只有 `SystemSampler` 用它），**不拆** `LlmLauncher.Hardware` 工程（IR-12）。
    理由：硬件采样只有一个消费点，单工程层级更简单，拆工程只增加引用面；代价是 Core 暂不可跨平台复用 ——
    将来 Core 要跨平台或被第二个宿主引用时再拆。

## 4. 当前未决项

**无未决项。**

> AI生成
