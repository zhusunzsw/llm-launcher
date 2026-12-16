# 模块：引擎与模型枚举

> 读者：要加引擎、排查「引擎/模型列表里没出现」或修改目录扫描的人。
> 覆盖源码：`LlmLauncher.Core/Catalog/CatalogService.cs`、`LlmLauncher.Core/Catalog/CatalogSnapshot.cs`、`LlmLauncher.Core/Catalog/CatalogDirectoryWalker.cs`、`LlmLauncher.Core/Catalog/EngineService.cs`、`LlmLauncher.Core/Catalog/ModelService.cs`、`LlmLauncher.Core/Data/Engine.cs`、`LlmLauncher.Core/Data/EngineCapabilities.cs`、`LlmLauncher.Core/Data/Model.cs`
> 校对：a8ebc01（2026-12-15 目录与能力源码复核）

## 0. 一句话

配置读取完成后，`CatalogService` 在后台补全引擎、一次遍历模型根、缓存模型元信息并发现参数档路径，
最后发布不可变 `CatalogSnapshot`。主窗只消费快照，不在 UI 线程递归扫目录。
**引擎↔模型仍只靠 `模型格式` 对应**。

## 1. 数据实体

### 1.1 `Engine`

| 成员 | 含义 |
|---|---|
| `Name` / `Display` | 配置键 / UI 显示名 |
| `ModelFormat` | 该引擎可接受的单一格式（`gguf` / `ninfer` / `strata` / `cyber` / `basalt`） |
| `BinaryPath` / `BinaryName` | 已解析 exe 绝对路径 / 去扩展名主名 |
| `DefaultArgs` | 只读默认参数；无有效 `.txt` 时使用 |
| `Capabilities` | 扫描时构造一次的冻结能力对象；所有调用方只读它 |

同一个 exe 可以配成多个引擎条目，只要 `Name` 和 `ModelFormat` 不同；每个条目仍只表达一个格式。

### 1.2 `EngineCapabilities` 默认映射

| 格式 / 族 | 日志解析 | stream usage | metrics | 模型参数 | WebUI |
|---|---|---:|---|---|---|
| `gguf` | Llama | true | none | flag / `-m` | 启用 `/` |
| `ninfer` | NInfer | false | none | positional | 启用 `/` |
| `strata` / `cyber` | Strata | true | Strata | config / `--config` | 启用 `/` |
| `basalt` | Basalt | true | Basalt | flag / `--model` | 启用 `/` |
| 未知格式且未声明日志族 | none | false | none | 按 flag 空/非空 | 启用 `/` |

显式 `日志族`、`流式用量`、`metrics格式`、`网页对话` 等字段优先于上表；非法显式日志族落 none，
不再猜成 llama。能力里的 `ModelFlags`、`PathValueFlags`、`AuxModelPrefix` 都是只读集合，
发布后修改原配置列表不会改变快照。
`metrics格式=auto` 默认只为 Strata/Cyber 和 Basalt 选择 schema；其他格式（含 gguf）默认是 none。
显式配置 `metrics格式=prometheus` 可为 llama.cpp 启用 Prometheus schema。
包装脚本可配 `引擎版本`；它冻结进能力并参与测速启动指纹，用于识别同一壳路径下的底层升级。

### 1.3 `Model`

| 成员 | 含义 |
|---|---|
| `Display` | 相对模型根、去扩展名的路径（`/` 分隔） |
| `Path` | 模型文件绝对路径 |
| `ParamPath` | 同目录默认参数文件；不存在则为空 |
| `Presets` | `ParamTier` 只读列表，扫描阶段一次发现并按档名排序 |
| `SizeBytes` / `Modified` | 扫描阶段定格的元信息；不是 UI 惰性 stat |
| `SizeText` / `HasParamFile` | 由上述字段派生 |

`SizeBytes`、`Modified`、`Presets` 都是 `init`，发布后不再由窗体写回。
`ModelIsConfigFile` 引擎的 `ParamPath`/`Presets` 强制为空：同名 `.txt` 即使存在也不进入命令。
参数档的命名与读取规则只在 [`../reference/params.md`](../reference/params.md) §1.1 定义。

## 2. `CatalogSnapshot`

`CatalogSnapshot` 是一次刷新的不可变结果：

| 字段 | 内容 |
|---|---|
| `Generation` | 建立快照的刷新代号 |
| `EngineDir` / `ModelDir` / `TemplateDir` | 本次配置快照使用的目录 |
| `ModelFormats` | 配置中**全部声明格式**（包括暂时没找到 exe 的引擎） |
| `Engines` | 已成功解析的引擎只读列表 |
| `ModelsByEngine` / `ModelsFor` | 按引擎名分组的模型只读列表 |
| `Diagnostics` | 结构化、去重且稳定排序的 `CatalogDiagnostic` |
| `CreatedAt` | 快照建立时刻 |

`CatalogDiagnostic` 至少包含 `Kind`、`Message`，并按来源可选携带 `Path`、`Engine`。
配置问题、引擎定位、模型目录、模型文件和参数读取因此不再走服务级 `Warnings` 第二通道。

## 3. 扫描流程

1. `ConfigService.LoadSnapshot` 读取并归一化配置，诊断以结构化列表返回；此时不发布新配置。
2. Engine/Model 共用 `CatalogDirectoryWalker`：栈式 DFS、取消原样传播、重解析点目录不递归、错误以结构化 issue 返回；具体格式筛选和诊断文案仍归各自服务。
3. `EngineService.Scan` 按引擎名排序解析 exe：
   - 显式 `exe路径` 存在 → 直接使用；
   - 显式 `exe路径` **不存在或格式非法** → 失败关闭，不回退搜索；
   - 未写路径才按 `exe名` 递归搜索，命中多个取全路径字典序第一个并诊断；
   - 目录遍历跳过重解析点，无法读取的子目录记诊断后继续。
4. `ModelService.Scan` 对模型根做**一次**深度遍历：
   - 只收集配置中声明的模型扩展名和 `.txt`；
   - 对每个模型文件查询一次 `FileInfo`，取得大小与修改时间，并发现同目录默认参数文件和参数档路径；
   - 参数文件内容不在扫描时读取，而是在选择模型或参数档时读取；
   - 同一批 artifact 投影到各引擎，再按该引擎的 `AuxModelPrefix` 排除辅助文件；
   - 跳过重解析点、无法读取的目录和文件元信息失败都进入诊断。
5. `CatalogService` 合并配置/引擎/模型诊断，去重排序后发布快照。

扫描期间可取消；只有最新 generation 的结果能提交给 UI。具体交互见
[`../ui/main-form.md`](../ui/main-form.md) §5.0。

## 4. 空列表如何解释

| 现象 | 诊断/显示 |
|---|---|
| `引擎` 节点为空 | 配置诊断直接说明「未检测到任何可用引擎」 |
| 引擎目录不存在 | 引擎诊断带目录路径；仍继续处理显式可用的 exe |
| 显式 exe 路径错误 | 该引擎失败关闭，诊断提示修正路径或删除字段后再搜索 |
| 同名 exe 多个 | 取字典序第一个并提示用 `exe路径` 钉死 |
| 模型根不存在 | 模型目录诊断；所有已发现引擎返回空模型列表 |
| 某格式没有模型 | 主窗空态说明当前引擎没有 `*.<格式>` 模型及下一步操作 |
| 所有匹配文件都被辅助前缀排除 | 诊断给出引擎、数量和实际前缀 |
| 子目录/文件元信息读失败 | 对应目录或文件诊断；其余目录继续扫描 |

## 5. 排查清单

| 现象 | 查什么 |
|---|---|
| 引擎整个不在列表 | `exe路径` 是否写错；写错已失败关闭，不再偷偷搜索另一份同名 exe |
| 引擎在但顺序怪 | 引擎按配置键序数排序，与 JSON 书写顺序无关 |
| 模型不在列表 | `模型格式` 与实际扩展名是否一致；是否被当前引擎的 `辅助模型前缀` 排除 |
| 模型大小/档数不是最新 | 目录状态在刷新时定格；改文件后点「重新扫描」 |
| 某个 junction 下的模型没出现 | 遍历默认跳过重解析点并写诊断，避免循环 |
| 参数卡显示读取诊断 | 看参数卡「警告」段；诊断来自本次 `ParamReadResult`，不是窗体私有列表 |

> AI生成
