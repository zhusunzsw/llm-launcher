# 模块：引擎与模型枚举

> 读者：要加引擎、排查「引擎/模型列表里没出现」的人。
> 覆盖源码：`LlmLauncher/3.功能实现/2.引擎与模型/EngineService.cs`、`LlmLauncher/3.功能实现/2.引擎与模型/ModelService.cs`、`LlmLauncher/2.全局变量/Engine.cs`、`LlmLauncher/2.全局变量/Model.cs`
> 校对：4be94ab（T6：Engine 表新增 `AuxModelPrefix`/`LogFamily`，`IsLlamaFamily` 经 `EffectiveFamily`；枚举第 4 步与排查清单的 mmproj 判据改为读 `辅助模型前缀`）

## 0. 一句话

`config.json` 的「引擎」节点 → 补全 exe 路径 → `Engine` 列表；选中的 `Engine` → 递归扫模型根 → 按格式过滤 → `Model` 列表。
**引擎↔模型靠 `模型格式` 对应**（`gguf` / `ninfer` / `strata` / `cyber`），不是靠名字。

## 1. `2.全局变量/Engine.cs`

由「引擎」节 + `EngineService` 搜索补全后的实体：

| 成员 | 含义 |
|---|---|
| `Name` | 引擎标识，与 `config.json` 键一致（如 `llama_cpp_CUDA`） |
| `Display` | 显示名（UI 下拉用） |
| `ModelFormat` | `gguf` / `ninfer` / `strata` / `cyber`（小写，不含点） |
| `BinaryPath` | 可执行文件绝对路径 |
| `BinaryName` | exe 主名（去扩展名），用于剔除 `.txt` 首行的 exe 名 |
| `ModelArgFlag` | 传模型的 flag：`-m`；**空串 = 位置参数** |
| `DefaultArgs` | 默认参数，**无同名 `.txt` 或 `.txt` 没解析出参数时**才用 |
| `AuxModelPrefix` | 来自 `辅助模型前缀`（T6）。模型枚举排除此前缀开头的文件（gguf = `mmproj-`）；空 = 不排除 |
| `LogFamily` | 来自 `日志族`（T6）。`llama`/`ninfer`/`strata`；空 = 按 `ModelFormat` 推断 |
| `IsLlamaFamily` | `!EffectiveFamily.Equals("ninfer", OrdinalIgnoreCase)`，其中 `EffectiveFamily` = `LogFamily` 非空取它、否则按格式推断（ninfer→ninfer，其余→llama）。**引擎族判据的唯一来源** —— 测速窗的 `stream_options.include_usage`、监控窗的实时读数解析、`LiveGenParser` 都读它，不再各自按引擎名/格式名重判。老配置（无 `日志族` 键）行为与 T6 之前逐字一致 |
| `ModelIsConfigFile` | `ModelArgFlag.Equals("--config", OrdinalIgnoreCase)`。**模型文件即配置文件**（strata / cyber-strata：`--config <json>`，引擎参数在那个 json 的 `args` 里，没有同名 `.txt` 这一说）。判据同样取自 flag 而非引擎名/格式名。`MainForm` 的「打开参数文件」与参数卡据此分支：直接开模型文件本身（记事本），不弹「新建 .txt」 |

## 2. `2.全局变量/Model.cs`

| 成员 | 含义 |
|---|---|
| `Display` | 显示名 = 相对模型根的路径去扩展名（`/` 分隔） |
| `Path` | 模型文件绝对路径 |
| `ParamPath` | 同名 `.txt` 绝对路径；不存在则空 |
| `HasParamFile` | `!string.IsNullOrEmpty(ParamPath)` |
| `SizeBytes` | 文件字节数，`-1` = 没取到。**`set` 可写** |
| `Modified` | 文件修改时间，`DateTime.MinValue` = 没取到。**`set` 可写** |
| `SizeText` | `"1.94 GB · 2026-08-14"`（大小 + 修改日期）；大小三档：<1 MB 按 KB、<1 GB 取整 MB、≥1 GB 两位小数 GB（strata 描述符只有几 KB，按 MB 会显示 `0 MB`）；取不到则空串 |

**模型格式不存进 `Model`** —— 由 `engine.ModelFormat` 决定，避免两处不一致。

**`SizeBytes` / `Modified` 为什么是惰性填的**：枚举阶段对整个模型目录做 `stat`，模型多时（几十上百 GB 权重躺在盘上）
会让**切引擎卡在 UI 线程**。所以只在**选中**时才填，取不到就留 `-1` / `MinValue`。
`SizeText` 取不到时返回**空串**（参数卡里显示一行空白，比显示 `0 B` 好）。

## 3. `EngineService.GetEngines(cfg)`

流程：
1. `cfg.Engines` 为空 → 记警告「「引擎」节点为空」，返回空列表。
2. `引擎目录` 为空或不存在 → 记警告（**不中止**，仍继续尝试）。
3. 按**引擎名的序数排序**遍历 → UI 里顺序稳定可预期（不依赖 JSON 书写顺序）。
4. 每项：配置节点为 `null` → 记警告并跳过；`ResolveBinary` 返回 `null` → 记警告并跳过。
5. 否则造 `Engine`：`Display` 为空时退回 `Name`；`BinaryName = Path.GetFileNameWithoutExtension(bin)`。

**`ResolveBinary` 的定位顺序**：
1. `exe路径` 非空 → 存在就用它；**不存在** → 记警告，**降级**为按 `exe名` 搜索（不是直接失败）。
2. `exe名` 为空或 `引擎目录` 不存在 → 返回 `null`。
3. `Directory.EnumerateFiles(引擎目录, exe名, AllDirectories)`，按**全路径字典序**排序。
4. 0 个命中 → `null`（调用方记「未找到」）。
5. 多个命中 → 取**字典序第一个**（确定性，不再「看枚举顺序」）+ 记警告，提示用 `exe路径` 明确指定。
6. 枚举本身抛异常（`IOException` / `UnauthorizedAccessException`）→ 记警告 + `null`，不崩。

**警告都进 `EngineService.Warnings`**（每次 `GetEngines` 开头清空），由 UI 在引擎区下方的 `Label` 展示。

## 4. `ModelService.GetModels(modelRoot, engine)`

1. `engine` 为空 / `ModelFormat` 为空 / `modelRoot` 不存在 → 返回空列表（不抛）。
2. `pattern = "*." + engine.ModelFormat` → `Directory.EnumerateFiles(modelRoot, pattern, AllDirectories)`。
   **枚举失败不崩 UI，但也不静默**：记进 `ModelService.Warnings`（每次 `GetModels` 开头清空），
   由主窗并入警告区展示 —— 与 `EngineService` / `ConfigService` 同一套策略。
   静默返回空会让用户看到「没模型」却不知是扫不动还是真没有。
3. 跳过主名为空的文件。
4. **排除辅助模型**（T6 起判据来自配置）：`engine.AuxModelPrefix` 非空且文件名主名以它开头 → 跳过。
   gguf 引擎配 `mmproj-`：`mmproj-*.gguf` 是视觉辅助模型，不是可启动模型。键缺省 = 不排除。
5. 同名参数 = `Path.ChangeExtension(f, ".txt")` —— **换扩展名**，真实文件是 `X.gguf` + `X.txt`，
   **不是** `X.gguf.txt`。存在才记 `ParamPath`。
6. 按 `Display` 序数不区分大小写排序返回。

**`ToDisplay` = 相对模型根、去扩展名的路径（`\` 换成 `/`）**。
用相对路径而不是纯文件名：真实仓库里 `mmproj-Qwen3.8-27B-BF16.gguf` 这类文件**在不同子目录重名**，
纯文件名无法区分。相对路径为 `.` 时退回纯文件名。

## 5. 排查清单：某引擎/模型没出现

| 现象 | 查什么 |
|---|---|
| 引擎整个不在列表 | `引擎目录` 是否存在；`exe路径` 是否写错（写错会降级为搜索，搜不到就整个不列）；`exe名` 是否拼错 |
| 引擎在但顺序怪 | 按引擎名序数排序，与 JSON 书写顺序无关 |
| 模型不在列表 | 引擎的 `模型格式` 与实际扩展名是否一致；文件是否在 `模型目录` 下；文件名是否命中 `辅助模型前缀`（会被排除，gguf 默认配 `mmproj-`） |
| 模型在但参数卡说「无同名 .txt」 | 同名 `.txt` 是否**同目录同主名**（`X.gguf` 配 `X.txt`，不是 `X.gguf.txt`） |
| 列表里有重复显示名 | 显示名带父目录，理论上不会重；若重说明两个文件相对路径真相同 |

> AI生成
