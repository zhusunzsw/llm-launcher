# 参数档规格与规范化

> 读者：要编辑参数档、导入旧 `.txt` 或改规范化逻辑的人。
> 覆盖源码：`LlmLauncher.Core/Catalog/ParamService.cs`、`LlmLauncher.Core/Catalog/ParamImportService.cs`、`LlmLauncher.Core/Selection/ParamSelectionReader.cs`、`LlmLauncher.Core/Data/Param.cs`、`LlmLauncher.Core/Data/EngineCapabilities.cs`
> 校对：4f19eca

## 0. 一句话

**参数档是唯一 `config.json` 的「参数档」节点**（[`config.md`](config.md) §2.1），每行一个参数 token，
只读旧 `.txt` 仅在首次启动由 `ParamImportService` 一次性导入，或由准备页「重新导入 .txt」重建；
运行时**不读 `.txt`**、原文件永不改写。准备页「编辑参数」直接改档并写回 `config.json`，
确认框与启动命令共用 `LaunchPlan`，看到的即执行的。

**有档且解析出参数就只用档，没有才用 `引擎.<名>.默认参数` —— 二选一，不叠加。**
（叠加会重复传 `--host` / `--port`。）

## 1. 参数档与旧 `.txt` 导入

| 项 | 规格 |
|---|---|
| 键 | 模型相对 `模型目录` 的路径（`ConfigService.ModelKey`）；`档` 下 `"默认"` 是默认档，其余为具名档 |
| `参数` | 规范化后的 token 数组，运行时拼命令只用它 |
| `来源` | 导入或编辑的来源描述 |
| `行` | 可选，编辑器草稿行（含禁用/注释），仅保真回显；编辑器把 `参数` 配成「参数名 / 数值」对，保存时每对写成一行（`--flag value` 或开关 `--flag`），数值留空回退引擎 `默认参数` 或不下发 |
| 切档 | 准备页「参数档」下拉；参数卡、确认框、实际启动同源（`ParamSelectionReader.Read`） |
| 缺档 | 具名档不存在时**不回落默认档**，改用引擎默认参数并出诊断 |
| 旧 `.txt` | 同名 `X.txt` = 默认档，`X.档名.txt` = 具名档；与模型**同目录**、只读 |
| 导入时机 | 仅「参数档」节点不存在时首启一次性导入；手动点「重新导入 .txt」才覆盖 |
| 配置类模型 | `ModelParameterMode=ConfigFile` 时模型文件本身就是参数来源，不生成也不读档 |

旧 `.txt` 解析沿用下列行规格与两种真实形态（导入后同样存进 `参数` token 数组）：

| 项 | 规格 |
|---|---|
| 行 | 每行 1 个或多个参数；`"..."` 内空格算同一个值；`#` **行首** = 整行注释；空行忽略 |
| 行尾 | 真实文件是 CRLF 且行尾可能带空格 ⇒ 每个 token 先 `Trim()` |
| 编码 | UTF-8（`File.ReadAllLines` 自动处理 BOM） |

**行首注释只认行首**：`trimmed.StartsWith("#")` —— 行中间的 `#` 不切，因为真实参数里有带 `#` 的值。

两种真实形态：第 1 行是完整命令行（带旧绝对路径 + exe 名），或纯参数行（模型走位置参数）。
具体引擎与参数档的当前示例看只读导出快照 `%LOCALAPPDATA%\LlmLauncher\export\param-profiles.md`；
本页不抄引擎表与参数清单。

## 2. 规范化流水线

`ParamService.ReadProfile`（运行时读结构化档）与 `ParamService.Read`（首次导入旧 `.txt`）
共用同一条规范化流水线，产物是 `Param`：

### 2.1 分词（`Tokenize`）
引号感知：双引号内的空格算同一个值，引号本身去掉；**未闭合的引号取到行尾**。
空引号 `""` 也保留为空 token（避免吞掉 flag 的值）。编辑器遇到未闭合引号直接拒绝保存。

### 2.2 去 exe 名（`StripEngineName`）
若第 1 个 token 的**主名**（去扩展名、忽略大小写）等于当前引擎的 `ExeName`（去扩展名），则删掉它。
真实旧 `.txt` 第 1 行常是完整命令行，exe 名必须去掉。

### 2.3 剔除模型参数（`StripModelArgs`）—— **实测必须做**
`llama-server.exe -m A -m B` 实测输出 `W DEPRECATED: argument '-m' specified multiple times`
→ 参数里的旧 `-m "..."` 会**盖掉** UI 选中的模型。所以要剔除：

| 类别 | 处理 |
|---|---|
| **模型 flag**：`EngineCapabilities.ModelFlags`（内置 `-m/--model/--hf/-hf` + 当前模型 flag + 额外声明） | **连值一起丢** |
| `--model=xxx` / 自定义模型 flag 的 inline 形式 | 丢掉整个 token（按 `=` 前缀匹配 flag 名） |
| 裸位置模型路径（后缀 ∈ `CatalogSnapshot.ModelFormats`） | 丢掉（位置传参引擎用） |
| **取路径值的 flag**（`EngineCapabilities.PathValueFlags`） | 独立形式连值保留；inline `--flag=value` 整 token 保留 |

> ⚠️ 白名单不能只看后缀删模型扩展名：`--mmproj` 的值也可能是模型扩展名，
> 只按后缀判断会留下悬空的 `--mmproj`。处理顺序也重要 —— **先查 `PathValueFlags`，再查模型 flag**；inline 形式同理。
路径 flags 默认集合与 `路径参数` 配置追加项见 [`config.md`](config.md) §2。

### 2.4 路径重写（`RewritePaths` + `ResolveByTail`）—— 按「相对路径尾」匹配
**不是**「先判断旧文件还在不在」。旧根路径在本机多已不存在，靠 `File.Exists` 决定要不要重写是碰运气；
迁移引擎/模型目录后旧根必然全失效，只有尾匹配能自愈。

算法：把路径拆段（丢掉盘符与空段），从**长到短**逐级 `Path.Combine(root, 尾 k 段)` 试 `File.Exists`，
第一个命中即为新路径。根目录依次取 `模型目录`、`模板目录`，先到先得。

| 情形 | 处理 |
|---|---|
| 尾匹配命中 | 换成真实绝对路径；若与原值不同，记 `Param.Rewritten`（UI 展示「旧 → 新」） |
| 尾匹配失败，但路径**确实存在** | 原样保留（可能在配置根之外，合法），**不警告** |
| 尾匹配失败且不存在 | 原样保留 + 返回 `CatalogDiagnosticKind.Parameter`（启动可能失败） |
| URL（`http://` / `https://` / `file://`） | 不重写、不警告 |

「看起来像路径」的判据（`LooksLikePath`）：含 `\` 或 `/`，或形如 `C:` 的盘符开头。
> 拆段时**必须丢掉盘符**：否则 `Path.Combine(root, "C:\\x")` 会丢弃 `root`，等于没重写。

### 2.5 读失败与空结果兜底
读档/读取失败 → 返回结构化参数诊断、清空 `Args`、清空 `SourceFile` 与 `ProfileSource`，
让 `HasFile` 变回 `false`，从而**改用引擎默认参数**，而不是拿半截参数去启动。
读成功但一条参数都没解析出来（0 内容 / 全是注释或空行）→ `HasFile` 仍为 `true`、`Args` 为空；
所以调用方判据必须是 `HasFile && Args.Count > 0`，只看 `HasFile` 会吞掉 `--host/--port/--ngl`。

## 3. `Param` 的字段

| 成员 | 含义 |
|---|---|
| `Args` | 规范化后的参数 token。**真正用于拼命令的就是它** |
| `Rewritten` | 被重写的路径，`"旧 → 新"` 字符串，UI 提示用 |
| `SourceFile` | 旧 `.txt` 绝对路径；结构化档无此值 |
| `ProfileSource` | 结构化参数档的来源描述 |
| `HasFile` | `!string.IsNullOrEmpty(SourceFile) \|\| !string.IsNullOrEmpty(ProfileSource)`。**不代表 `Args` 非空** |

`ParamSelectionReader.Read` 将诊断保留在 `ParamSelection.Diagnostics`，与参数和启动计划一并返回；
主窗展示约定见 [`../ui/main-form.md`](../ui/main-form.md) §4。

## 4. 拼命令（消费方）

`LauncherService.BuildArgs` 用同一个 `Param` 同时喂**确认框**和**实际启动**，两者不可能不一致。
命令形状见 [`../modules/launch.md`](../modules/launch.md)。

> AI生成
