# 错误处理、风险与已定项

> 读者：要改错误处理策略、评估风险、查「为什么这么定」的人。
> 覆盖源码：（无对应源码；决策类文档，横跨全局）
> 校对：4570ac3

## 0. 一句话

**降级不崩**：配置/引擎/模型/参数任一环节出错，都退到可用状态并留一条可读的警告，绝不让 UI 崩掉。
**单一来源**：风险表只有这一张。

## 1. 错误处理策略

| 场景 | 处理 |
|---|---|
| `config.json` 缺失 | `Warnings` 记录，按空配置继续（引擎列表空 + UI 提示），**不抛异常** |
| `config.json` 解析失败 | 同上（catch + 提示） |
| 引擎 exe 不存在 | 该引擎不列入列表，`EngineService.Warnings` 说明原因 |
| 同名 exe 命中多个 | 取全路径**字典序第一个**（确定性）+ 警告提示用 `exe路径` 明确指定 |
| `exe路径` 写了但不存在 | 警告 + **回退**到按 `exe名` 搜索 |
| 模型目录为空 | UI 空态（「该引擎下未找到 *.<格式> 模型」） |
| 模型目录**扫不动**（IO/权限异常） | `ModelService.Warnings` 记原因 + 主窗警告区展示，**不再静默返回空**（否则「没模型」与「扫不动」不可分） |
| `config.json` 的「测速」被显式写成 `null` | `ConfigService.Load` 的 `??=` 兜底补成默认值（属性初始化器挡不住显式 `null`），不把 NRE 留给测速窗 |
| 参数文件缺失 | 用引擎默认参数；参数卡明确写出「无同名 .txt → 使用默认参数」 |
| 参数文件存在但**解析不出参数**（0 字节 / 全注释） | 同样回退引擎默认参数 —— 判据是 `HasFile && Args.Count > 0`，只看 `HasFile` 会吞掉 `--host/--port/--ngl` |
| 参数文件读失败 | 视作无（`HasFile = false`）→ 改用默认参数 + 警告，不 crash |
| 路径重写未命中且文件不存在 | 原样保留 + `Param.Warnings` 提示「启动可能失败」 |
| 模型文件不存在（启动时） | `Start` 返回 false + 明确文案，UI 恢复按钮 |
| 启动异常 | catch 后返回 false + 文案，UI 恢复按钮 |
| 已有引擎在运行 | 拒绝第二次启动（「已有引擎在运行，请先停止。」） |
| 进程退出 | 日志写退出码；`Exited` → UI 恢复按钮 |
| `taskkill` 失败 | 吞掉异常，改用 `Kill(entireProcessTree: true)` 兜底 |
| 传感器读不到 | 一律 `null`（**绝不用 0 顶替**）；CPU 温度/功耗额外加 `>0` 守卫（PawnIO 不通时 LHM 返回 0 而非 null） |
| 硬件监控打开失败 | 面板显示错误文案，5s 后重试，不抛给 UI |
| 日志文件写失败 | 吞掉；副本失败绝不影响引擎启动或界面 |
| `ui-state.json` 读写失败 | 读失败 → 全空（等于没记忆）；写失败静默。丢了无害 |
| 关闭窗口时引擎仍在跑 | 普通关窗 = 缩到托盘（引擎继续跑）；托盘「退出」才真退出 |

## 2. 风险与对策

| 风险 | 对策 |
|---|---|
| `.txt` 里写着旧模型的 `-m`，把 UI 选中的模型顶掉 | 剔除模型参数（实测：重复 `-m` 是「后值盖前值」） |
| 默认参数与 `.txt` 叠加导致重复 `--host/--port` | **二选一**，不叠加（与 `llamacpp-start.bat` 一致） |
| 路径重写误命中（同名文件很多） | 只按**相对尾**（含父目录）匹配 + 要求 `File.Exists`；未命中保持原样 + 警告 |
| `mmproj-*.gguf` 被当成模型 / `--mmproj` 被剔成悬空 | 前缀排除；`PathValueFlags` **连值保留** |
| NInfer `--model-id` | 默认不传，读 `.ninfer` 内置；仅 `.txt` 显式写才覆盖 |
| 两个 `ninfer-serve.exe` 无法靠搜索决定 | `config.json` 的 `exe路径` 显式钉死 + 命中多个时警告 |
| 路径基准搞错（旧版用了不存在的 `AppContext.ExecutablePath`） | 统一 `AppContext.BaseDirectory` + `config.json` 唯一一份、运行时向上定位 |
| 双份 `config.json`（源文件 + 输出目录副本）导致改了不生效 | 去复制，`ConfigService.FindRoot` 只认第一份命中的 `config.json` |
| 大模型首启动慢 / 看不到进度 | 异步 + 流式日志（`BeginOutputReadLine`） |
| 进程树未清（llama-server 会有子进程） | `taskkill /F /T` + `Kill(entireProcessTree: true)` 兜底 |
| 跨线程改控件 | 事件统一经 `Ui()` → `BeginInvoke` |
| 端口冲突 | `config.json` 改默认端口；启动前 try-listen 预检并写进确认框 |
| 中文路径/文件名 | 全程 UTF-8；`ArgumentList` 自动处理引号与空格 |
| CPU 温度/功耗在管理员下也读不到（PawnIO 通道不通） | `LibreHardwareMonitorLib` **≥0.9.6**（0.9.5 用 `\\.\PawnIO` 打不开 PawnIO 2.x）；仍为 0 则更新 PawnIO 驱动；面板不显示 0 只显示 `—` |
| 传感器读不到被当成 0 展示 | `SystemSampler` 读不到一律 `null`；CPU 温度/功耗加 `>0` 守卫 |
| 面板把「上一请求」的 prefill/draft 冒充实时 | `LiveGenParser.Freshness` 区分 `Live` / `LastRequest`，面板分别措辞 |
| 死进程的读数挂在面板上 | 三块实时瓷砖统一 `!_launch.IsRunning` 守卫，服务一停立刻撤下 |
| 进度条空槽被读成「0%」 | 只画有天然上限的 6 项，其余整条 `Visible = false` |
| 自绘控件截图空白导致误判功能失效 | 用 `PrintWindow(..., 2)` 抓真窗口 + 读控件 `Text`，不用 `DrawToBitmap` |
| 非 NVIDIA 机器无 GPU 传感器 | `Available` 只看 CPU/内存；GPU 项显示 `—`，不抛异常 |
| 测速读数被 KV 缓存命中污染 | prompt 首部拼随机盐（复用测试除外，它就是要测缓存） |
| 引擎控制台行解析静默失配 | 正则**一律不 `^` 锚定**（行带时间戳 + 级别前缀） |
| 测速窗/CSV 记录错误口径 | 启动那一刻定格快照 + `_benchRunGen`/`_benchFormGen` 代数比对 |
| 文档与实现漂移 | 见 [`README.md`](README.md) 的 R1–R8；**冲突时先改代码跑通，再回改文档** |

## 3. 已定项（用户已答）

1. **引擎范围**：✅ `llama_cpp` + `llama-kvmem_cpp` + NInfer 系；都要能启动。
   （后续扩展为 5 个引擎条目，见 [`reference/config.md`](reference/config.md)）
2. **模型格式**：✅ `.gguf` + `.ninfer`，都要扫（统一根、递归）。
3. **.NET 版本**：✅ 本机 .NET 10（10.0.401）；TFM = `net10.0-windows`。
4. **工程命名**：✅ `LlmLauncher`（`LlmLauncher.csproj`）。
5. **参数规格**：✅ 同名 `.txt`；**只读**；引号感知 + 去 exe 名 + 去模型参数 + 路径重写；
   无 → **改用**默认参数（不叠加）。
6. **引擎/模型对应**：✅ 选引擎后模型按**格式**过滤（统一 `模型目录` 递归）。
7. **NInfer `--model-id`**：✅ 默认读 `.ninfer` 内置；仅 `.txt` 显式写才覆盖。
8. **测试（历史）**：原为「✅ 零 NuGet `Tests/` 控制台程序」；**已于 2026-09-24 移除**。
   当前交付判据 = `dotnet build` 0 警告 0 错误 + 功能验证。详见 [`history/tests-and-order.md`](history/tests-and-order.md)。
9. **默认参数来源**：✅ 本机真实 bat，**不是** `start_4090.bat`（那个模型本机没有）。
10. **性能监控（2026-10-10）**：✅ 参考 `denjhang/llama-monitor` 但**只做「电脑性能 + 面板读数」**，
    不移植其 tee 代理 / live-gen 落盘 / 复活狗 / 上下文占用率；
    ✅ **放行打破零 NuGet**，引 `LibreHardwareMonitorLib` 0.9.6；
    ✅ 面板含实时 tok/s、prefill 速度、draft 命中、模型存活时间；✅ 进度条只画有天然上限的项；
    ✅ **CPU 温度在管理员下已实测可显示**（本机 PawnIO 2.0.1.0 + LHM 0.9.6，2026-10-10 用户实测）。
11. **文档拆分（2026-10-10）**：✅ 采用「先减重（删源码副本）→ 再按读者分层 → 最后上防漂规则」，
    而非按功能块或 UI/功能二分；✅ 最终删除 `design.md` / `design-technical.md`，不留 stub。
12. **评审修复范围（2026-10-10）**：✅ 修 —— 空/全注释 `.txt` 回退默认参数、测速窗重复跑不清表、
    `测速: null` 的 NRE、KV 池容量透传、`ModelService` 告警不再静默、日志着色合并为一处、
    日志文件名加毫秒、`MainForm` 静态纯函数外搬、`ConfigService` 线程约定写入注释、删 `--cors`。
    ❌ **不做**（用户裁决）—— ① `--api-key` / `[env]` 明文进日志：纯本地单机运行，接受；
    ② 「停止后 1 秒内重启可能双实例」：不接受这种极限时序作为修复理由。

## 4. 当前未决项

**无。** 全部功能已实现并交付；原先唯一挂着的「CPU 温度在管理员下能否显示」已于 2026-10-10
由用户提权实测确认**可显示**（本机 PawnIO 2.0.1.0 + `LibreHardwareMonitorLib` 0.9.6）。

> AI生成
