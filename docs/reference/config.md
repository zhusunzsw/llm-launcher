# `config.json` 规格

> 读者：要增删引擎、改参数档、调测速口径或理解日志配置来源的人。
> 覆盖源码：`LlmLauncher.Core/Config/ConfigService.cs`、`LlmLauncher.Core/Config/ConfigExport.cs`、`LlmLauncher.Core/Config/StateDirectory.cs`、`LlmLauncher.Core/Config/AtomicJson.cs`、`LlmLauncher.Core/Config/DirectoryOverrides.cs`、`LlmLauncher.Core/Config/UiState.cs`、`LlmLauncher.Core/Logging/LoggingConfig.cs`、`LlmLauncher.Core/Data/EngineCapabilities.cs`、`LlmLauncher.App/config.json.example`
> 校对：4ba6cea

## 0. 一句话

**全工程只有一份可写 `config.json`**：`%LOCALAPPDATA%\LlmLauncher\config.json`
（`ConfigService.ConfigPath` / `StateRoot`），与程序所在目录解耦。**不进 git，也不放进发布包**。
正常启动固定使用该状态根；测试/隔离启动可显式传入 `LlmLauncher.exe --state-root <目录>`，把 `config.json`、`ui-state.json`、日志与导出快照全部转到该目录（`Program.cs` 在首次创建 `ConfigService` 前调用 `StateDirectory.UseRoot`）。
首次启动由 `ConfigService.EnsureConfig` 从内置脱敏默认模板（嵌入资源 `LlmLauncher.Core.DefaultConfig.json`，
唯一来源为 [`LlmLauncher.App/config.json.example`](../../LlmLauncher.App/config.json.example)）自动生成，
并把旧 AppRoot `config.json` 非破坏合拢进来，原文件字节不动；v0.2 起旧 `runtime-overrides.json` 不再读取或合拢。
缺失、解析失败或生成失败都返回结构化诊断并按默认继续，不抛异常、不阻断其余引擎。

`AppRoot` 仍是相对路径基准（`ConfigService.FindRoot` / `Resolve`，开发态 `LlmLauncher.App/`，发布态 exe 目录）；
UI 的「添加引擎」「目录设置」「日志设置」「参数档编辑」与模型环境变量全部写回这一份 `config.json`，
经 `AtomicJson` 原子替换 + `.lock` 跨进程串行化。v0.2 起配置读写只走这一份 `config.json`；旧 `runtime-overrides.json` 不再读取或更新，仅在存在时给迁移诊断（见 §3）。

引擎表与参数档示例由 `ConfigExport` 从唯一 `config.json` 导出为只读快照：
`%LOCALAPPDATA%\LlmLauncher\export\engines.md` 与 `param-profiles.md`。
仓库内只留规则文档与脱敏默认模板，运行时绝不写回工作区；`scripts/verify.ps1` 校对模板与导出快照的一致性。
内置脱敏默认模板中「引擎」日志默认开启（只保留最近一次引擎会话），「软件」「崩溃」默认关闭；其结构、优先级、落盘与保留细则以 [`../modules/logging.md`](../modules/logging.md) 为单一事实源。

## 1. 全部键

| 键 | 类型 | 含义 |
|---|---|---|
| `引擎目录` | string | 引擎根目录，写绝对路径（示例 `C:\Local_Llm\engines`），避免相对路径歧义 |
| `模型目录` | string | 模型根目录，递归扫描，按 `模型格式` 过滤 |
| `模板目录` | string | chat 模板目录（`--chat-template-file` 的重写目标之一） |
| `引擎` | object | **字典**，键 = 引擎内部名（可任意增删）。每项见 §2 |
| `模型` | object | 字典，键 = 相对 `模型目录` 的路径（`/` 分隔、含扩展名）；值含 `环境变量`。见 §3 |
| `参数档` | object | 可选。按模型相对键索引的结构化参数档；`null` = 尚未首启导入（不回退读 `.txt`）。见 §2.1 与 [`params.md`](params.md) |
| `测速` | object | 可选，缺省即默认值。见 §4 |
| `日志` | object | 可选，引擎 / 软件 / 崩溃三组独立开关，默认全关。完整键与范围见 [`../modules/logging.md`](../modules/logging.md) |

三个目录键与 `引擎.<名>.exe路径` 都经 `ConfigService.Resolve` 展开（非空相对路径按 `AppRoot` 拼接）；
`模型格式` 经 `Normalize` 归一化（`"gguf"` / `".GGUF"` → `"gguf"`，空串保持空）。

**`null` 节点兜底**（`config.json` 显式写 `null` 会绕过 C# 默认值）：`引擎` / `模型` / `参数档` 为 null → 空；
某个引擎项为 `null` → 跳过；`默认参数` 为 `null` → 空数组；`环境变量` 为 `null` → 空字典；
**`测速` 为 `null` → 默认 `BenchmarkConfig`**；`日志` 为 `null` 或损坏 → 日志单独回落默认，不影响其余配置。
这些分支都由 `ConfigService.Load` 处理，全部不抛异常。

## 2. `引擎.<名>` 的字段

| 字段 | 含义 |
|---|---|
| `显示名` | UI 下拉里显示的名字 |
| `模型格式` | 扩展名小写（`gguf` / `ninfer` / `strata` / `cyber` / `basalt` 等），**引擎↔模型的唯一连接键** |
| `exe名` | 搜索用文件名，按文件名识别引擎，不依赖目录名 |
| `exe路径` | **显式指定优先**；留空才按 `exe名` 递归搜索。写了但不存在/格式非法 = 失败关闭，不回退 |
| `占位` | 可选 bool。模板占位条目：不参与引擎发现、首启向导判定与格式冲突检查；用户添加的真实引擎不写该字段 |
| `模型参数` | `-m` = 用 `-m <路径>` 传模型；**空串 = 位置参数** `<路径>` |
| `模型参数模式` | 可选 `auto` / `flag` / `positional` / `config`。缺省 auto；自定义配置类 flag 显式写 config |
| `默认参数` | **token 数组**。仅当所选参数档无结构化参数时使用（**二选一，不叠加**） |
| `辅助模型前缀` | 可选。模型枚举排除以此前缀开头的文件（如 `mmproj-`）。缺省 = 不排除 |
| `日志族` | 可选。`none` / `llama` / `ninfer` / `strata` / `basalt`，只选择实时日志解析器；未知显式值落 none |
| `流式用量` | 可选 bool。控制测速是否发送 `stream_options.include_usage`；缺省按日志族兼容旧行为 |
| `metrics格式` | 可选。`auto` / `none` / `strata` / `basalt` / `prometheus`；none 不启动 `/metrics` 轮询 |
| `网页对话` | 可选 bool，缺省 true |
| `网页对话路径` | 可选，缺省 `/` |
| `引擎版本` | 可选。转发壳/同一路径底层升级时显式标识版本；进入启动指纹 |
| `额外模型参数` | 可选 token 数组。额外声明指向模型的 flag，参数规范化时连值剔除 |
| `路径参数` | 可选 token 数组。额外声明值必须保留的路径 flag，兼容 inline `--flag=value` |

能力字段缺省映射保持老配置行为：完整默认表见 [`../modules/discovery.md`](../modules/discovery.md) §2。
**引擎表与默认参数示例不写在本页**，看导出快照 `%LOCALAPPDATA%\LlmLauncher\export\engines.md`；
新增引擎走准备页「添加引擎」与探针（[`import-engine.md`](import-engine.md)）。
`exe路径` 必须显式写的原因（同名 exe 重名、转发壳、多引擎共享 `exe名`）与 `.bat` 转发壳接法见 [`import-engine.md`](import-engine.md) §1.2。

**添加/编辑引擎与目录设置**：准备页「添加引擎 / 编辑」打开 `EngineDialog`，提供 llama.cpp CUDA/CPU、NInfer、Strata、Basalt 四类家族模板与自定义，模板预填格式/模型参数/日志族/metrics/默认参数（含 `--host`/`--port`），可跑 `--help` 或空跑探针；保存前校验 exe 存在、显示名、模型格式无空格、缺有效端点的仅命令行确认与同格式冲突确认，编辑模式回填并保留原配置键。目录设置由「目录…」或设置菜单打开 `DirectoryDialog`，三行修改引擎目录 / 模型目录 / 模板目录，保存前只校验改动项（模板目录可留空）。对话框细节见 [`../ui/aux-forms.md`](../ui/aux-forms.md) §5、§6。

### 2.1 `参数档` schema

| 层级 | 键 | 含义 |
|---|---|---|
| 1 | 模型相对 `模型目录` 的路径（`/` 分隔、含扩展名） | 与 `ConfigService.ModelKey` 同口径 |
| 2 | `档` | 字典，键 `"默认"` 是默认档，其余为具名档（避免空属性名） |
| 3 | `参数` | 规范化后的 token 数组，运行时拼命令只用它 |
| 3 | `来源` | 来源描述（如首次从 `.txt` 导入或编辑器保存） |
| 3 | `行` | 可选，准备页编辑器草稿行（含禁用/注释），仅保真回显 |

具体示例看只读导出快照 `%LOCALAPPDATA%\LlmLauncher\export\param-profiles.md`；规范化规则与旧 `.txt` 导入见 [`params.md`](params.md)。

## 3. 模型环境变量与旧运行覆盖迁移

键 = 相对 `模型目录` 的路径，与磁盘文件一一对应（换模型根目录也不串键，`ConfigService.ModelKey`）。
值是一个对象 `"变量名": "值"`，启动时等效 `set VAR=VAL` 注入引擎进程；由 `EnvDialog` 编辑并写回
`config.json` 的 `模型.<相对路径>.环境变量`（原子替换 + 单份 `.bak`）。

**按模型而非按引擎**：与磁盘模型对应的 `ninfer_start.bat` 本身不 `set CUDA_VISIBLE_DEVICES`
（只有跑本机不存在模型的 `start_4090.bat` 才设），所以环境变量挂在模型维度。

**v0.2 起不再读取 `runtime-overrides.json`**：`RuntimeOverrideStore` 与所有只读兼容分支已移除，`config.json` 缺键时也不从旧文件回填。
若在状态根或 AppRoot 发现 `runtime-overrides.json`（或 `.bak`），`ConfigService.LoadSnapshot` 返回一条配置诊断，列明文件路径并提示
把旧文件中的模型环境变量、日志与目录配置手工迁移到 `config.json`，确认后自行备份或删除；程序不改动、不解析该文件。
旧版本留下的 `config.json.bak*` 不再由当前保存流程创建。

## 4. `测速` 节点（可选）

```json
"测速": {
  "prompt": "",                // 非空 = 测速页「自定义」语料勾选项；空 = 不提供
  "maxTokens": 1000,           // 长出（短出 128 固定在场景里）
  "model": "",                 // 空 = 不发该字段（llama-server 不匹配会 404）
  "reasoningEffort": "none",   // 空 = 不发；none 防思考吃掉 max_tokens
  "rounds": 3,                 // 每场景正式轮数（预热 1 轮自动丢弃）
  "timeoutSeconds": 300,
  "historyRuns": 10            // bench-history.csv 只保留最近多少次运行（0 = 不裁）
}
```

`temperature=0` 在代码里固定，不进配置。其余场景选项（语料 / 阶梯 / 并发 / 专项）在测速页勾选，也不进配置。

**历史裁剪**（`historyRuns`）：`BenchmarkRunner.TrimHistoryFile` 按「同一时间戳 = 同一次运行（一次运行写多行场景）」
取末 N 组，每次落盘后重写整个文件 —— 重写同时归一化老行的时间列、清掉列错位残留的空行/残行。
写入侧一次运行**只取一次** `DateTime.Now`（逐行取会跨秒被切成两次运行）。

## 5. `UiState`（另一个文件，别混淆）

`ui-state.json` 在 **`StateRoot`** 下，**不进仓库**。它记的是**界面状态**（上次选的引擎/模型），不是配置。
`config.json` 与 `ui-state.json` 各管一类数据；写失败静默、丢了无害。

字段：`引擎`（引擎名）、`模型`（相对 `模型目录` 的键，同 §3）、
`常用组合`（每条含名称、备注、引擎名、模型相对键和参数档标签；空档标签表示默认档，
只保存选择引用，不复制参数或环境变量；界面行为见 [`../ui/main-form.md`](../ui/main-form.md) §9）、
`主窗` / `监控页`（`{x,y,w,h}`，两窗上次的位置与大小）、`监控页置顶`（bool）、
`动效级别`（`Full` / `Reduced` / `Off`，Arc 全局动效，非法值回落 `Full`）、
`电费`（`{单价, 币种}`：单价 = 每千瓦时金额，`0` = 不算钱、监控页不显示金额；币种 3 字母，空 = 跟随系统区域）。
`上次电量`（`{显卡Wh, CPUWh, 覆盖秒, 断档, 时间}`：最近一次停止/退出监控时的读数；重启后监控页仍显示「上次计量」，新会话开始即清零）。
几何字段由各窗在 `Closed` 写；还原前先判断矩形是否还与某块屏幕相交，改过分辨率/拔了副屏就回居中。
读不到 / 解析失败 → 全空（等于没有记忆）。

## 6. 只读 vs 可写

- `%LOCALAPPDATA%\LlmLauncher\config.json`：唯一可写事实源；程序初始化、UI 设置与探针条目都写它。
- `%LOCALAPPDATA%\LlmLauncher\export\`：由 `ConfigExport` 生成的只读快照，供人查看引擎表与参数档示例。
- `ui-state.json`：界面状态，读失败等于无记忆，写失败静默。
- 旧 `runtime-overrides.json`：v0.2 起不再读取或写入；存在时仅由配置诊断提示手工迁移，程序不改动原文件。

> AI生成
