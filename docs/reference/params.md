# 参数文件规格与规范化

> 读者：要写 / 改模型同名 `.txt` 参数文件的人，以及要改规范化逻辑的人。
> 覆盖源码：`LlmLauncher.Core/Catalog/ParamService.cs`、`LlmLauncher.Core/Selection/ParamSelectionReader.cs`、`LlmLauncher.Core/Data/Param.cs`、`LlmLauncher.Core/Data/EngineCapabilities.cs`
> 校对：70b2cee（2026-12-15 已确认缺陷修复后复校）

## 0. 一句话

参数文件 = 与模型**同名**、**换扩展名**为 `.txt`、**同目录**的文本文件，**只读**。
原文件永不改写，只在内存里规范化后拼进启动命令。

**有 `.txt` 就只用 `.txt`，没有就只用 `config.json` 的 `默认参数` —— 二选一，不叠加。**
（叠加会重复传 `--host` / `--port`。）

## 1. 文件规格

| 项 | 规格 |
|---|---|
| 文件名 | 与模型同名，换扩展名为 `.txt`（`Path.ChangeExtension(模型, ".txt")`），如 `X.gguf` + `X.txt` |
| 位置 | 与模型**同目录** |
| 格式 | 每行 1 个或多个参数；`"..."` 内空格算同一个值；`#` **行首** = 整行注释；空行忽略 |
| 行尾 | 真实文件是 **CRLF 且行尾可能带空格** ⇒ 每个 token 先 `Trim()` |
| 编码 | UTF-8（`File.ReadAllText` / `ReadAllLines` 自动处理 BOM） |
| 只读 | 原文件**永不改写** |

### 1.1 参数档（同一模型的几套参数）

同一模型可以有多套参数，只影响**读哪一份**，不影响规格本身：

| 档 | 文件名 | 说明 |
|---|---|---|
| 默认 | `X.txt` | 模型 `X.gguf` 换扩展名；就是上面那张表说的那一个 |
| 预设 | `X.低显存.txt`、`X.长上下文.txt` … | 与模型**同目录**，命名 = `模型名.档名.txt`（档名即 `X.` 与 `.txt` 之间的部分，可含中文） |

主窗「启动命令」标题行有个**参数档**下拉（`默认` + 各档名）。切档只是换读取目标，
参数卡、确认框、真正执行的命令三者仍同源（都走 `ReloadParam()`）—— 「看到的 = 执行的」不变。
档名不是 `X.gguf.低显存.txt`：模型文件是换扩展名配对，档文件也按同一个 basename 展开。
所有档一律**只读**，与默认档同一套规范化流水线。
参数档与模型元信息由后台 `CatalogSnapshot` 一次发现；新建/删除档文件后点「重新扫描」刷新列表。

**行首注释只认行首**：`trimmed.StartsWith("#")` —— 行中间的 `#` 不切，因为真实参数里有带 `#` 的值。
真实 `.txt` 里就有 `#--no-mmproj-offload` 这样的行。

**两种真实形态都要能处理**：

llama 系（第 1 行是**完整命令行 + 旧绝对路径**）：
```
llama-server.exe -m "C:\llama.cpp\models\...\X.gguf" --mmproj "C:\llama.cpp\...\mmproj-...gguf"
  -c 80000 -ngl 99 --threads 6 --host 127.0.0.1 --port 24548 --jinja
```

NInfer 系（纯参数行，不以 exe 名开头，模型走**位置参数**）：
```
--mmproj "C:\llama.cpp\...\mmproj-...gguf" -c 64000 -ngl 99 --threads 6 --host 127.0.0.1 --port 24548
```

> 旧 `.txt` 里那些 `C:\llama.cpp\...` 路径在本机**不存在**，所以路径重写是必须的，不是可选优化。

## 2. 规范化流水线

`ParamService.Read(paramPath, modelRoot, templateRoot, engine)` 按序做四件事，产物是 `Param`：

### 2.1 分词（`Tokenize`）
引号感知：双引号内的空格算同一个值，引号本身去掉；**未闭合的引号取到行尾**。
空引号 `""` 也保留为空 token（避免吞掉 flag 的值）。

### 2.2 去 exe 名（`StripEngineName`）
若第 1 个 token 的**主名**（去扩展名、忽略大小写）等于当前引擎的 `BinaryName`（`llama-server` / `ninfer-serve` 等），
则删掉它。真实 `.txt` 第 1 行是完整命令行，`llama-server.exe` 必须去掉。

### 2.3 剔除模型参数（`StripModelArgs`）—— **实测必须做**
`llama-server.exe -m A -m B` 实测输出：
```
W DEPRECATED: argument '-m' specified multiple times, use comma-separated values instead (only last value will be used)
```
→ `.txt` 里的旧 `-m "C:\llama.cpp\..."` 会**盖掉** UI 选中的模型。所以要剔除：

| 类别 | 处理 |
|---|---|
| **模型 flag**：`EngineCapabilities.ModelFlags`（内置 `-m/--model/--hf/-hf` + 当前模型 flag + 额外声明） | **连值一起丢** |
| `--model=xxx` / 自定义模型 flag 的 inline 形式 | 丢掉整个 token（按 `=` 前缀匹配 flag 名） |
| 裸位置模型路径（后缀 ∈ `CatalogSnapshot.ModelFormats`） | 丢掉（NInfer 用位置参数传模型；新格式无需改代码） |
| **取路径值的 flag**（`EngineCapabilities.PathValueFlags`） | 独立形式连值保留；inline `--flag=value` 整 token 保留 |

默认路径 flags = `--mmproj` / `--chat-template-file` / `--grammar-file` / `--prompt-file` /
`--lora` / `--lora-scaled` / `--draft-model` / `--model-draft` / `--mmproj-url`；
`路径参数` 配置可追加引擎专属项。

> ⚠️ 这个白名单是**必须的**，不能只看后缀删 `.gguf`：`--mmproj` 的值 `mmproj-*.gguf` 也是 `.gguf`，
> 只按后缀判断会把值删掉，留下悬空的 `--mmproj`。处理顺序也重要 —— **先查 `PathValueFlags`，再查模型 flag**。
> inline 形式同样要先查路径 flag；否则 `--mmproj=aux.gguf` 会被“裸模型后缀”规则整个删掉。

**配置类模型例外**：`ModelParameterMode=ConfigFile` 时，模型文件本身就是参数来源；
同名 `.txt` / 预设档即使存在也不进入 `Model.ParamPath`/`Presets`，更不会拼进命令。

### 2.4 路径重写（`RewritePaths` + `ResolveByTail`）—— 按「相对路径尾」匹配
**不是**「先判断旧文件还在不在」。证据：`.txt` 里那些旧根路径（`C:\llama.cpp\...`、
`C:\llm-launcher\models\...`）在本机**都已经不存在** —— 靠 `File.Exists` 决定「要不要重写」是碰运气；
而且迁移引擎/模型目录后旧根必然全失效，只有尾匹配能自愈。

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

### 2.5 读失败兜底
`File.ReadAllLines` 抛异常 → 返回一条结构化参数诊断、清空 `Args`、并把 `SourceFile` **清空**
—— 让 `HasFile` 变回 `false`，从而**改用引擎默认参数**，而不是拿半截参数去启动。
（`Param.SourceFile` 因此是**可写**的 `set`，不是 `init`。）

### 2.6 空结果也算「没有参数」
读成功但一条参数都没解析出来（0 字节 / 全是注释或空行）→ `HasFile` 仍为 `true`、`Args` 为空。
所以**调用方的判据必须是 `HasFile && Args.Count > 0`**，只看 `HasFile` 会把 `--host/--port/--ngl`
整体吞掉、只剩模型路径（`LauncherService.BuildArgs` 与 `MainViewModel` 确认框两侧同源）。

## 3. `Param` 的字段

| 成员 | 含义 |
|---|---|
| `Args` | 规范化后的参数 token。**真正用于拼命令的就是它** |
| `Rewritten` | 被重写的路径，`"旧 → 新"` 字符串，UI 提示用 |
| `SourceFile` | 来源 `.txt` 绝对路径；无同名 `.txt` 时为**空**。`set` 可写 |
| `HasFile` | `!string.IsNullOrEmpty(SourceFile)`。**不代表 `Args` 非空** —— 见 §2.6 |

`Read` 返回 `ParamReadResult(Param, Diagnostics)`。在 `paramPath` 为空或文件不存在时
`Param.HasFile == false`，调用方改用默认参数；读取/路径诊断随结果返回，不再存进 `Param` 字段。
`LlmLauncher.Core/Selection/ParamSelectionReader.cs:Read` 将这些诊断保留在 `ParamSelection.Diagnostics`，与同次读取的参数和
启动计划一并返回；主窗展示约定见 [`../ui/main-form.md`](../ui/main-form.md) §4。

## 4. 拼命令（消费方）

`LauncherService.BuildArgs` 用同一个 `Param` 同时喂**确认框**和**实际启动**，两者不可能不一致。
命令形状见 [`../modules/launch.md`](../modules/launch.md)。

> AI生成
