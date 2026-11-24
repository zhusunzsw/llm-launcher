# 架构重构方案：运行会话、启动契约与统一发现

> 读者：准备拆分运行生命周期、启动契约、发现与日志链路的人。
> 覆盖源码：全局（`LlmLauncher/1.窗体界面/`、`LlmLauncher.Core/Data/`、`LlmLauncher/3.功能实现/` 的相关实现）。
> 校对：9b11864（AR-09 完成后同步；后续完成任一工作包必须继续更新“状态”表）
>
> 本文 AR-01..AR-09 为已完成的 WinForms 架构重构历史，已被 [`docs/plan/ui-framework-migration.md`](ui-framework-migration.md) 的 Avalonia 迁移取代；约束/结构树/构建命令仅作历史基线，不代表现状。

## 0. 结论

当前实现适合现有引擎表，不需要推倒重写。下一轮优化的目标只有一个：

**让“当前运行的到底是谁”只有一个事实源，让“接入一个什么样的引擎”能从配置读懂，不再散落在窗体和条件分支里。**

实施顺序必须是先安全、后抽象：

1. 先修运行身份和停止语义。
2. 再统一启动计划、子窗会话和日志流。
3. 然后把发现移出 UI 线程。
4. 最后扩引擎能力、模型形态与参数策略。

## 1. 约束与边界

- 继续使用 C# WinForms、.NET 10、x64。
- 不新增 NuGet；不引入 Web 后端、数据库、消息队列、DI 容器或插件 DLL 宿主。
- 不恢复 `Tests/`。可执行纯逻辑检查放进现有 `LlmLauncher/Program.cs:RunSelfTest`。
- 用户体验不变：仍是手动选引擎、选模型、选参数档、确认、启动、停止。
- 单实例、单引擎进程、参数文件只读、传感器缺失显示 `—` 等既定规则不变。
- Core 仍不得引用 WinForms；运行与发现结果通过不可变快照交给 UI。
- 每一步独立 commit，并同时满足构建、功能验证和文档防漂检查。

**暂不做**

- 多模型常驻、自动热切换、LRU 卸载、反向代理。
- 自动下载模型、容器后端、OCI 镜像管理。
- 每引擎一个 DLL、任意用户插件、脚本扩展宿主。
- 完整 YAML/TOML 配置迁移。现有 JSON 和 `.txt` 格式先保持兼容。

## 2. 目标结构

| 结构 | 责任 | 生命周期 | 谁来消费 |
|---|---|---|---|
| `CatalogSnapshot` | 一次发现得到的引擎、模型、参数档、元信息和诊断 | 每次刷新生成，只读 | 主窗选择与卡片 |
| `LaunchPlan` | 一次确认后真正要执行的 exe、cwd、参数、环境变量、端点、展示命令 | 从确认前生成，只读 | 确认框、启动、测速、监控、WebUI |
| `ActiveRun` | 当前唯一运行会话的 `RunId`、计划快照、状态、启动时间、退出结果 | 每次成功接受启动后创建 | 主窗、测速窗、监控窗、托盘 |
| `EngineCapabilities` | 引擎的有限能力声明：参数方式、日志解析、metrics、WebUI、stream 能力、停止策略 | 随引擎配置加载 | Planner、Parser、Bench、Monitor |
| `EngineOutputHub` | 有界日志环形缓冲、序号、分级、订阅分发和实时指标快照 | 跟随当前 `ActiveRun` | 所有需要日志或指标的面板 |

### 2.1 状态归属

主窗明确拆成三组状态，不再互相冒充：

- **选择态**：当前下拉里的引擎、模型、参数档，可随时改变，只影响下一次启动。
- **计划态**：`LaunchPlan`，确认框显示什么，启动就执行什么。
- **运行态**：`ActiveRun`，标题、托盘、测速、监控、WebUI 只认它。

`RunId` 在每次被接受的启动请求上单调递增。日志、退出、停止结果和子窗回调都必须携带它。任何旧 `RunId` 的迟到事件只能丢弃，不得清空新会话。

### 2.2 运行状态机

状态固定为：

`Idle → Starting → Running → Stopping → Idle`

失败退出走 `Starting/Running → Failed → Idle`。同一时刻只允许一个启动或停止转换；启动成功后必须再次核对进程是否已经退出。停止失败时保留进程引用和失败状态，允许重试，不显示“已停止”。

## 3. 工作包

| 票 | 内容 | 依赖 | 主要触点 |
|---|---|---|---|
| **AR-01** | 引入 `LaunchPlan`，统一预览、参数、环境变量、端口和端点 | 无 | `LlmLauncher.Core/Launch/LauncherService.cs:Start`、`LlmLauncher/1.窗体界面/MainForm.cs:OnStartClick`、`LlmLauncher.Core/Launch/LaunchProbe.cs:FindHostPort` |
| **AR-02** | 引入 `RunId`、`ActiveRun`、`StopAsync` 和可靠退出语义 | AR-01 | `LlmLauncher.Core/Launch/LauncherService.cs:Stop`、`LlmLauncher.Core/Launch/LauncherService.cs:OnExited`、`LlmLauncher/1.窗体界面/MainForm.cs:OnStartClick` |
| **AR-03** | 测速、监控、WebUI、托盘统一消费 `ActiveRun`，旧会话立即失效 | AR-02 | `LlmLauncher/1.窗体界面/MainForm.cs:OnBenchClick`、`LlmLauncher/1.窗体界面/MainForm.cs:OnMonitorClick`、`LlmLauncher/1.窗体界面/BenchForm.cs:OnRunClick` |
| **AR-04** | 建立 `EngineOutputHub`，统一日志回灌、分级、订阅和 UI 批量刷新 | AR-02 | `LlmLauncher.Core/Launch/EngineOutputHub.cs:Append`、`LlmLauncher/1.窗体界面/MainForm.cs:FlushOutput`、`LlmLauncher.Core/Bench/BenchmarkService.cs:RunOnce`、`LlmLauncher/1.窗体界面/MonitorForm.cs:Refresh_` |
| **AR-05** | 建立后台发现与不可变 `CatalogSnapshot`，返回结构化诊断 | 无 | `LlmLauncher.Core/Catalog/CatalogService.cs:Scan`、`LlmLauncher.Core/Catalog/EngineService.cs:Scan`、`LlmLauncher.Core/Catalog/ModelService.cs:Scan`、`LlmLauncher/1.窗体界面/MainForm.cs:RefreshAll` |
| **AR-06** | `config.json` 保持只读，环境变量迁到独立可写状态文件 | 无 | `LlmLauncher.Core/Config/ConfigService.cs:SaveModelEnv`、`LlmLauncher/1.窗体界面/MainForm.cs:OnEnvClick` |
| **AR-07** | 拆分 `EngineCapabilities`，去掉混合日志与 API 语义的布尔判断 | AR-01、AR-04 | `LlmLauncher.Core/Data/EngineCapabilities.cs:Create`、`LlmLauncher.Core/Catalog/ParamService.cs:Read`、`LlmLauncher.Core/Monitor/LiveGenParser.cs:Feed`、`LlmLauncher/1.窗体界面/MonitorForm.cs:Engine` |
| **AR-08** | 可选：目录/多文件模型与参数模板 | AR-07 | `LlmLauncher.Core/Catalog/ModelService.cs:Scan`、`LlmLauncher.Core/Launch/LauncherService.cs:Start` |
| **AR-09** | 可选：测速历史增加参数档与启动指纹 | AR-01、AR-06 | `LlmLauncher.Core/Bench/BenchmarkRunner.cs:Run`、bench CSV |

### AR-01：LaunchPlan

**目标**

确认框、进程启动、测速端点、监控端点和 WebUI 都从同一个 `LaunchPlan` 读取。主窗不再自行重算参数子集，也不再复制 host/port/API key。

**最小字段**

- `Engine`、`Model`、`Param` 的不可变副本。
- `BinaryPath`、`WorkingDirectory`、`Arguments`。
- `Environment`。
- `DisplayCommand`。
- `Endpoint`：host、port、WebUI 地址。
- `ApiKey`。
- `Capabilities`。
- 生成时的配置与参数档标识。

**实施**

1. 新增纯构建器，输入当前选择与配置快照，输出 `LaunchPlan`。
2. `LlmLauncher/1.窗体界面/MainForm.cs:OnStartClick` 只调用一次构建器，确认框和启动共享该对象。
3. 端口覆盖也先生成新计划，再由计划生成最终参数，不在窗体里修改 token 列表。
4. `LaunchProbe` 同时支持 `--port 1234` 与 `--port=1234`；找不到端点时返回显式“不可用”，不猜默认值。

**完成判据**

- 确认框显示的命令与 `ProcessStartInfo.ArgumentList` 来自同一对象。
- 现有 `.txt` 二选一、模型参数剔除、路径重写、环境变量注入行为不变。
- 伪配置或无 host/port 时，启动照常，测速/WebUI明确显示不可用原因。

### AR-02：RunId 与 StopAsync

**目标**

旧进程的迟到事件不得影响新进程；停止失败不得假装成功；关闭程序不得冻结 UI。

**实施**

1. `LauncherService` 自己持有 `RunId` 和 `ActiveRun` 状态，不再让主窗用多个字段推导运行事实。
2. `Start` 接受 `LaunchPlan`，成功返回 `RunId`；设置进程引用前就分配运行身份。
3. `LogLine`、`Exited`、`StateChanged` 事件均携带 `RunId`。
4. `Start` 返回前检查 `HasExited`，捕获“极快退出”的竞态。
5. `StopAsync` 依次执行 `taskkill /F /T`、`Kill(entireProcessTree: true)`、有界等待退出。
6. `Stop` 返回结构化结果：已退出、进程仍在、错误原因。只有确认退出才清空引用并释放进程对象。
7. 主窗停止时等待 `StopAsync`，关闭窗体时先禁用输入，后台停止完成后再真正关闭。
8. `LlmLauncher/1.窗体界面/UiThread.cs:Post` 捕获窗口关闭竞态产生的 `ObjectDisposedException` 与 `InvalidOperationException`，但不得吞掉业务异常。

**完成判据**

- 快速“启动 → 停止 → 再启动”后，旧 `Exited` 不能清空新会话。
- 两个强杀路径都失败时，界面显示停止失败，仍能再次尝试停止。
- 退出程序期间界面仍能刷新状态，不出现数秒无响应。
- 子窗回调携带旧 `RunId` 时直接丢弃。

### AR-03：子窗与 ActiveRun

**目标**

运行中改选引擎或模型只影响下一次启动，不得改变当前测速、监控、WebUI 的身份。

**实施**

1. `BenchForm` 接收当前 `ActiveRun` 或它的只读视图，不再接收散装 host/port/模型名。
2. 启动新会话时，主窗立即对旧测速窗调用失效处理：取消 readiness 探测、停止 `BenchmarkRunner`、禁止再次开跑。
3. `MonitorForm` 只显示 `ActiveRun` 的引擎名和日志解析族；新会话到来时重置解析器和 metrics 目标。
4. WebUI 地址只取 `ActiveRun.Plan.Endpoint`。
5. 主窗下拉变化时只更新“下次启动”提示，不触碰 `ActiveRun`。

**完成判据**

- 运行 A 时改选 B，再打开监控，标题、日志解析和端点仍属于 A。
- 引擎重启后旧测速窗无法继续使用旧端点。
- 无 host/port 的会话仍显示模型名和运行时长，只是测速、监控引擎端点、WebUI不可用。

### AR-04：EngineOutputHub

**目标**

主窗、测速窗、监控窗不再互相传过滤后的 RichTextBox 文本，也不再各自维护完整日志历史。

**最小行为**

- 每条记录包含序号、时间、原文、等级。
- 每个 `ActiveRun` 拥有一个有界环形缓冲，容量沿用现有 2000 行。
- 会话快照同时给出 `FirstSeq` / `LastSeq`；调用方知道当前还能回灌哪一段。
- 日志分级只做一次。
- 多个订阅者独立分发；一个订阅者异常不得中断其他订阅者或日志接收。
- 需要连续显示日志的主窗采用批量刷新：事件只置脏标记，UI 按自己的游标取新增段。
- 测速窗按 `RunId` 查询同一环形缓冲，不读取 `LogBox.Lines`；监控窗读取会话解析快照。
- `LiveGenParser` 快照由会话唯一维护；主窗指标条、监控窗复用同一快照。
- 主窗有独立的显示起点/消费游标；“清空日志”只移动该游标，不清会话缓冲。

**完成判据**

- 日志过滤为“仅错误”后再开监控，仍能从共享解析快照读到之前的 tok/s / prefill / draft；
  再开测速仍能从会话摘要拿到 capacity。
- 清空主窗视图不破坏会话缓冲；过滤切换遵守主窗游标，后开窗口仍能使用当前环形缓冲内存活的历史。
- 高速日志下内存有上限，关闭窗口后不再收到投递。
- `LlmLauncher.Core/Bench/BenchmarkService.cs:RunOnce`、
  `LlmLauncher/1.窗体界面/MonitorForm.cs:Refresh_` 和主窗指标不再各自维护第二份原文历史。

### AR-05：CatalogSnapshot

**目标**

发现不阻塞 UI，诊断与数据一起返回，“列表为空”永远能说明原因。

**实施**

1. 新增发现门面，一次扫描模型根并复用目录结果。
2. `CatalogSnapshot` 包含引擎、按引擎分组的模型、参数档、尺寸/时间、格式和诊断。
3. 所有 `Warnings` 从服务字段改为返回值中的诊断列表。
4. 扫描在后台执行；每次刷新带 generation，只有最新结果可以应用到 UI。
5. 刷新期间保留旧列表并显示进度，不先清空界面。
6. 模型卡档数、`FillPresets` 与参数选择共用扫描阶段生成的 `Model.Presets`，窗体不再二次访盘。

**完成判据**

- 锁定或无权限的模型子目录会让主窗保持响应，其余可读目录继续扫描并显示结构化诊断。
- 首次加载、手动刷新和切换引擎都只消费当前 `CatalogSnapshot`，不在 UI 线程递归枚举。
- 大模型目录刷新期间旧列表仍可选择；新请求取消旧请求，迟到结果不能覆盖新配置。
- 显式 `exe路径` 错误时该引擎失败关闭，不得回退到另一份同名 exe。
- 引擎路径显式配置错误时，默认策略必须明确：失败关闭，或在用户显式允许后搜索；不得静默启动另一份同名 exe。

### AR-06：运行状态与环境变量

**目标**

程序不再改写手写 `config.json`。用户配置与程序状态彻底分文件。

**文件职责**

- `config.json`：只读配置。缺失、注释、本机绝对路径和未知字段都安全。
- `ui-state.json`：可选界面状态，丢了无害。
- `runtime-overrides.json`：程序可写，保存模型环境变量等运行覆盖；写入采用临时文件加原子替换。

**实施**

1. 新文件按键值与 `config.json` 的「模型」节点兼容，便于一次性迁移。
2. 读取时优先 `runtime-overrides.json`；旧 `config.json` 的「模型」节点作为只读兼容入口。
3. 保存环境变量只写 `runtime-overrides.json`，不再调用 `LlmLauncher.Core/Config/ConfigService.cs:SaveModelEnv`。
4. 首次成功保存后提示用户旧配置仍保留但不再自动更新；不自动删除用户内容。
5. 路径解析、JSON 解析和写回异常全部进入诊断，不越过异常边界让程序崩溃。

**完成判据**

- 编辑环境变量后 `config.json` 字节不变。
- 保存失败不产生半截文件；成功后重启仍能读到新值。
- 旧配置中的环境变量在迁移前继续生效。

### AR-07：EngineCapabilities

**目标**

把“日志格式”“API 能力”“模型参数方式”“metrics schema”拆开。新引擎只在能力不足时扩展解析器，不再继续复制 `IsLlamaFamily`。

**最小能力字段**

- 模型参数策略：flag 或位置参数、值是否必须、路径值 flags。
- 日志解析族。
- OpenAI stream usage 支持。
- metrics schema 或“不支持”。
- WebUI 路径。
- 停止策略：当前统一进程树停止作为默认值。

**实施**

1. 配置新增字段全部可选，缺省映射到现有 7 个引擎的当前行为。
2. `LlmLauncher.Core/Catalog/ParamService.cs:Read` 只剔除能力明确声明的模型参数和路径值 flags。
3. `BenchmarkService` 不再根据日志族决定是否发送 `stream_options`。
4. `LiveGenParser` 按日志解析族选择；未知族退回一个明确的“无实时解析”实现，不误用 llama 规则。
5. `EngineMetrics` 按 schema 选择，不识别时整路不可用并显示原因。

**完成判据**

- llama 系、NInfer、Strata、Basalt 四类现有行为逐项不变。
- 一个“日志像 llama、但不支持 stream_options”的测试配置不会发送该字段。
- 新增已知能力族引擎仍只需配置；只有全新日志或 metrics 格式才改解析器。

### AR-08：目录与多文件模型

**触发条件**

只有实际接入首个目录模型、safetensors 目录、多分片 GGUF、独立 tokenizer 或多资产引擎时实施。

**方向**

- 将 `Model` 从“文件路径”扩展为带 `Kind` 的模型工件。
- 支持单文件、目录、清单和分片集合。
- 参数模板必须能声明模型资产出现的位置。
- 现有 `*.扩展名` 单文件模式保持默认。

### AR-09：测速历史指纹

**触发条件**

当同一引擎和模型存在多个参数档、多个后端版本，历史趋势开始不可比时实施。

**方向**

- CSV 增加参数档标识、引擎显示名、二进制版本或路径指纹、能力配置指纹。
- 趋势默认只比较相同指纹。
- CSV 表头迁移显式做版本识别，不清空旧历史。

## 4. 实施顺序

建议固定为以下提交序列：

1. 本文档与索引。
2. AR-01：`LaunchPlan`，保持所有现有行为。
3. AR-02：`RunId`、`ActiveRun`、`StopAsync`。
4. AR-03：子窗全部改吃 `ActiveRun`。
5. AR-04：`EngineOutputHub`，先主窗与监控，再测速。
6. AR-05：后台发现与 `CatalogSnapshot`。
7. AR-06：运行覆盖文件，停止改写 `config.json`。
8. AR-07：能力拆分与参数策略。
9. AR-08、AR-09 仅在触发条件出现后单独开票。

每一票都必须可独立回滚。不得把 AR-02 与 AR-07 混在一个提交，也不得在引入新路径的同时保留两套长期并行真相。

## 5. 验收矩阵

| 场景 | 操作 | 预期 |
|---|---|---|
| 正常启动 | 选择引擎与模型，确认并启动 | 预览命令与执行参数一致，状态进入运行 |
| 快速重启 | 启动后立即停止，再立即启动 | 旧退出事件不影响新 `RunId` |
| 停止失败 | 模拟 taskkill 与 Kill 均失败 | 显示停止失败，保留进程引用并可重试 |
| 运行中改选 | A 运行，切到 B，再开监控与测速 | 仍使用 A 的计划、端点和日志族 |
| 子窗跨代 | 打开测速窗后重启引擎 | 旧测速立即取消，不能继续跑旧端点 |
| 过滤后开监控 | 日志切到“仅错误”再开监控 | 会话解析快照中的历史 tok/s / prefill / draft 仍可用 |
| 过滤后开测速 | 日志切到“仅错误”再开测速 | KV capacity 与 `req#` 查询仍使用 Hub 原文/摘要，不受主窗过滤影响 |
| 清空后开窗 | 主窗清空日志后再开测速/监控 | 监控仍读解析快照；测速仍可查询当前环形缓冲内存活的历史 |
| 旧会话迟到 | 新 `RunId` 建立后投递旧记录 | 新会话原文、解析快照和日志文件都不变 |
| 订阅者异常 | 一个 UI/收集订阅回调主动抛异常 | 其它订阅者继续收到后续记录，引擎不受影响 |
| 高速日志 | 持续输出大量行 | UI 有批量刷新，内存有界，关窗后无投递 |
| 慢盘扫描 | 模型位于慢盘或网络盘 | 主窗响应，旧列表可用，可取消或等待最新快照 |
| 连续刷新 | 扫描中再次点重新扫描 | 旧请求取消，只有最新 generation 可提交 |
| 显式 exe 错误 | `exe路径` 指向不存在或非法路径 | 该引擎不出现并显示诊断，不回退搜索同名 exe |
| 无权限目录 | 锁定一个子目录 | 列表给出诊断，不静默空白 |
| 非法配置路径 | 写入非法或超长路径 | 记警告并降级，不崩溃 |
| 环境变量保存 | 修改某模型环境变量 | `config.json` 不变，新状态文件原子更新 |
| 旧配置兼容 | 仅存在旧「模型」环境变量节点 | 启动仍能读到；首次新保存后提示迁移 |
| 测速模型发现 | `model` 留空 | 仍从 `/v1/models` 取首个 id |
| 监控窗口存在 | 点启动触发显存预检 | 不关闭共享 LHM，面板不整排变 `—` |
| 历史跨配置 | 同模型换参数档/args/环境后跑测速 | 新行带参数档、运行指纹与来源；趋势只画同口径，旧行保留 |

## 6. 代码检查与自检

不恢复测试工程。每个工作包至少增加一条可自动执行的纯逻辑检查：

- `LaunchPlan` 对 flag、位置参数、`--config`、缺 host/port 四类输入的输出。
- `--port 1234` 与 `--port=1234` 的端点解析。
- 旧 `RunId` 事件过滤。
- `EngineOutputHub` 的环形上限、Seq 顺发、订阅异常隔离与旧会话拒绝。
- `CatalogSnapshot` 的格式投影、辅助前缀、参数档、元信息、快照只读性与诊断去重。
- `EngineCapabilities` 的旧引擎默认表、显式 stream=false、未知日志族 none、metrics schema 与 WebUI 路径。
- 测速 JSON 在 capability=false 时不生成 `stream_options`，参数规范化保留 inline 路径参数。
- 历史表头从已知旧布局迁移到 20 列；运行指纹随参数档/args/env/模型/二进制/测速矩阵变化，读数来源单列。
- `StopAsync` 失败时保留状态的结构化结果。
- `CatalogSnapshot` 对乱序警告和空列表原因的组装。
- 能力配置缺省值映射到现有引擎行为。

检查入口继续使用 `LlmLauncher/Program.cs:RunSelfTest`。需要文件系统的检查使用临时目录，完成后清理。

## 7. 交付门禁

每个工作包完成时必须全部满足：

- `dotnet build LlmLauncher.slnx` 为 0 警告 0 错误。
- `LlmLauncher.exe --selftest` 退出码 0。
- 受影响的验收矩阵行通过。
- `docs/README.md` 的 R1、R3、R5、检查一、检查二通过。
- 对应 `docs/` 主题页和本文“状态”表在同一提交更新。
- 本工作包单独 commit，工作树干净。

## 8. 状态

| 票 | 状态 | 提交 | 备注 |
|---|---|---|---|
| 方案 | 已落文档 | 待填 | 本轮只新增方案，不改运行代码 |
| AR-01 | 已完成 | 0c4c10a + 8f6922f | 启动计划统一预览、环境、端点与实际进程参数 |
| AR-02 | 已完成 | 2b44da1 | RunId、ActiveRun、StopAsync、旧事件隔离 |
| AR-03 | 已完成 | 8b7a2ef | 子窗绑定 RunId/LaunchPlan；Monitor 跟随 ActiveRun |
| AR-04 | 已完成 | 31e4f7c | Hub 统一有界原文、分级、订阅与解析快照；测速直接查询 Hub；主窗游标批量刷新 |
| AR-05 | 已完成 | 0406ff5 | 后台 CatalogSnapshot、一次模型树遍历、结构化诊断、取消/generation、参数档与元信息预取 |
| AR-06 | 已完成 | c94edb5 | config 只读；环境变量写 runtime-overrides.json |
| AR-07 | 已完成 | b0f0173 + 5c30ae2 + 67fb364 | 冻结能力对象；日志族/stream/metrics/WebUI/参数策略分离；显式模式进入命令构建 |
| AR-08 | 条件触发 | | 首个目录/多文件模型接入时实施 |
| AR-09 | 已完成 | 8643b59 + 0d1c7fc + 868a81a + 9b11864 | CSV 20 列；有效参数档 + 运行指纹 + 来源；迁移/写盘/毫秒身份加固 |

## 9. 外部参考

| 项目 | 借鉴 | 不照搬 |
|---|---|---|
| [llama-swap](https://github.com/mostlygeek/llama-swap) | 每模型命令模板、动态端口、readiness、停止策略 | 反向代理、多模型热切换、matrix DSL |
| [Ollama](https://docs.ollama.com/modelfile) | 模型描述、目录/分片资产、参数与模板 | daemon、registry、自动调度 |
| [LocalAI](https://localai.io/docs/models/backends/) | 后端注册、能力声明、统一健康握手 | OCI 安装、自动下载、分布式生态 |
| [TextGen](https://github.com/oobabooga/textgen) | 参数 schema 驱动 UI 与校验 | Python 全局状态、单体扩展宿主 |
| [llama.cpp server](https://github.com/ggml-org/llama.cpp/blob/master/tools/server/README.md) | 参数优先级、模型级配置、health/metrics | 多模型 router 与 LRU 调度 |
| [KoboldCpp](https://github.com/LostRuins/koboldcpp) | 便携分发与可分享预设 | 单进程多模态单体 |

## 相关

- 当前架构与边界 → [`../architecture.md`](../architecture.md)
- 评审尺子 → [`review-standard.md`](review-standard.md)
- 评审模块与基线 → [`review-modules.md`](review-modules.md)
- 配置规格 → [`../reference/config.md`](../reference/config.md)
- 启动链 → [`../modules/launch.md`](../modules/launch.md)
- 测速与监控 → [`../modules/bench.md`](../modules/bench.md)、[`../modules/monitor.md`](../modules/monitor.md)

> AI生成
