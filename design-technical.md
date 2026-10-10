# 大模型启动器 — 技术实现文档（C# WinForm · 双引擎）

> **定位**：本文件是代码规格（逐文件 + 实现顺序），照它写即可；方案层面见 `design.md`。
> **诚实声明**：本版已按**仓库真实文件**（真实模型树 / 真实引擎 exe / 真实 `.bat` / 引擎 `--help` 实测）逐条校对。
> **已验证**：§3–§8 与 §13 `TestRunner` 的代码块已从本文逐块抽出、在本机 `net10.0-windows` 下 `dotnet build` 编译通过（0 警告 0 错误）；
> §2 的 csproj/工程结构与零 NuGet 测试 runner 也已实测（父工程输出不含 `Tests/` 产物、`InternalsVisibleTo` 生效、`dotnet run --project LlmLauncher/Tests/Tests.csproj` 退出码 0；`config.json` 后改为唯一一份、不复制到输出目录）。**该 runner 与 `InternalsVisibleTo` 已随 `Tests/` 工程于 2026-09-24 移除；2026-10-10 起主工程也不再是零 NuGet。**
> **未验证**：§9 `MainForm.cs` 依赖 Designer 生成的控件字段，未单独编译；§13 用例清单里引用的测试类尚未实现（**该工程已移除，本节纯属历史**）。
> **同步状态（2026-09-25 优化批次）**：§8.2 / §9.2 的代码块已按仓库真实文件（`Core/LauncherService.cs`、`MainForm.cs`）整体重灌并逐字节校验一致；§3.1 / §3.2 / §5 / §6 已删掉实现里不存在的成员（`HasBinary` / `BinaryAmbiguous` / `Model.Format` / `Model.EngineName` / `ResolveBinary` 的 `out bool`）。
> 因此 §15 / §16 里的「行号区间」是编写时版本，会随本文行数变化而偏移 —— 定位请以函数名或 § 标题为准。
> **同步状态（2026-10-07 UI 批次）**：§9.2 代码块再次按 `MainForm.cs` **整体重灌**（顺带补齐此前「每模型环境变量」功能遗留的漂移）；§9.1 补记全局深色模式的取舍。
> **同步状态（2026-10-08 优化批次）**：§9.2 按 `MainForm.cs` 整体重灌（旧块缺托盘/测速接线/启动代数三块）；
> §8.5 补 HttpClient 单例与历史 CSV 17 列（题面tok + 语料种子）；§9.3 补测速窗重建与过程日志裁切。
> **同步状态（2026-10-10 监控批次）**：新增 §8.6（`SystemSampler` 硬件采样，含 PawnIO 版本门限与实测表）、
> §8.7（`LiveGenParser` 实时 tok/s / prefill / draft）、§9.4（`MonitorForm` 12 块瓷砖 + 进度条 + 陈旧读数守卫）；
> §1 依赖表与 §2 文件清单/csproj 同步（引入 `LibreHardwareMonitorLib` 0.9.6，**不再是零 NuGet**，
> 并删掉已随 `Tests/` 一起失效的 `<Compile Remove="Tests/**" />` 等三条）。
> 另：单测工程 `Tests/` 已于 2026-09-24 按用户要求移除（§13 开头已注明）；本文其余仍以现在时提到它的地方属历史记录，不再代表当前工程结构。
> 实现时以"能编译 + 测试全绿"为准；若与本文冲突，先改代码跑通，再回改本文（不许两边不一致）。
> **范围**：llama_cpp（`.gguf`）+ NInfer（`.ninfer`）双引擎；图形化选择；同名 `.txt` 参数文件（只读、**自动重写失效绝对路径**）；确认 → 启动 → 流式日志 → 停止。
> **.NET**：本机已装 .NET 10（10.0.401），目标框架 **`net10.0-windows`**（WinForms 必须带 `-windows`，否则报 NETSDK1136），x64。
> **工程命名**：`LlmLauncher`。
> **测试（历史记录，2026-09-24 前的做法）**：当时坚持零 NuGet，**不用 xunit / `dotnet test`**（`dotnet test` 必然拉 VSTest + 测试适配器）；
> 测试是零包引用的控制台工程：`dotnet run --project LlmLauncher/Tests/Tests.csproj`，退出码 `0` = 全绿（见 §13）。
> **该工程已于 2026-09-24 按用户要求移除**，§13 / §15 保留为历史记录；当前交付判据是
> `dotnet build LlmLauncher/LlmLauncher.csproj` 0 警告 0 错误 + 功能验证（见 AGENTS.md）。
>
> **本版相对旧版的关键修正（每条都有实测证据）**：
> 1. **默认参数取自"与磁盘模型对应的真实 bat"**：llama → `engines/llama-b10956-bin-win-cuda-13.3-x64/llamacpp-start.bat`
>    （`--host 127.0.0.1 --port 24548 -ngl 99 -c 4096 -t 8`）；NInfer → `engines/ninfer/build-vision/ninfer_start.bat`
>    （它对应的正是磁盘上唯一那个 `.ninfer` 模型）。
>    旧版误用了 `engines/ninfer/start_4090.bat` —— 那个 bat 跑的是 `qwen3_6_35b_a3b.ninfer`，本机并没有该模型。
> 2. **"默认参数"与"同名 `.txt`"是二选一，不是叠加**（与 `llamacpp-start.bat` 行为一致）：有 `.txt` 只用 `.txt`，没有才用默认。
> 3. **`.txt` 里的模型参数必须剔除**：实测 `llama-server.exe -m A -m B` →
>    `W DEPRECATED: argument '-m' specified multiple times ... (only last value will be used)`，
>    真实 `.txt` 第一行的 `-m "旧路径"` 会**顶掉** UI 选中的模型 → 规范化时必须删掉 `-m/--model/位置模型参数`。
> 4. **路径重写规则 = 按"相对路径尾"匹配配置根目录**，不是"先判断旧文件是否还在"。
>    证据：`C:\llama.cpp` 目录**存在**，但其下 `models\`、`templates\` **不存在** —— 靠 `File.Exists` 判定会碰运气。
> 5. **NInfer 的 `--model-id` 默认不传**（引擎读 `.ninfer` 内置 `model_id`；`--help` 原文：`--model-id overrides the artifact identity.model_id reported by the server`），仅 `.txt` 显式写才覆盖。
> 6. `-ncg` 不是合法 flag（实测 `llama-server.exe -ncg 99` → `error: invalid argument: -ncg`），旧版示例里的该参数已删除。

---

## 1. 技术栈与运行环境

| 层 | 选型 | 说明 |
|---|---|---|
| 语言/框架 | C#，.NET 10，WinForms | 本机 SDK 10.0.401；TFM `net10.0-windows` |
| 架构 | x64 | 引擎为 `.exe`，避免 AnyCPU 32 位问题 |
| UI | WinForms 标准控件 | 无第三方控件库 |
| 配置 | `System.Text.Json` | 只读 `config.json` |
| 参数 | `File.ReadAllText`（UTF-8） | 只读 `.txt`；**绝不写回** |
| 进程 | `System.Diagnostics.Process` | 启动 / 停 / 流式日志 |
| 依赖 | **1 个 NuGet 包** | `LibreHardwareMonitorLib` 0.9.6（监控窗硬件传感器）；其余全标准库。<br>2026-10-10 经用户放行打破原「零 NuGet」，理由见 §8.6 |

**配置只保留一份（`LlmLauncher/config.json`，进 git）**：程序 exe 位于 `LlmLauncher/bin/<配置>/net10.0-windows/`。
为消除「改了 A 文件、程序却读 B 文件」的双份配置，csproj **不再**把 `config.json` 复制到输出目录。
`ConfigService` 以 exe 目录为起点**向上逐级**找到第一份 `config.json`，并以它所在目录作为相对路径基准
（`AppRoot`）；发布态把 `config.json` 放在 exe 同目录即可（就近优先，不再向上找）。
`config.json` 里的目录键写**绝对路径**（如 `C:\llm-launcher\models`），避免相对路径歧义。

**编码与行尾**：全程 UTF-8。真实 `.txt` 是 **CRLF 且行尾可能带空格**，解析时每个 token 先 `Trim()`；`File.ReadAllText` 自动处理 BOM。

---

## 2. 项目文件清单

```
LlmLauncher/
├── LlmLauncher.csproj
├── Program.cs
├── config.json                   # 配置（见 §4）；唯一一份，不复制到输出目录
├── MainForm.cs                   # UI 逻辑（主窗：选择/启动/停止/日志）
├── MainForm.Designer.cs          # 主窗控件布局
├── BenchForm.cs                  # 测速窗（独立非模态；纯代码建窗，见 §9.3）
├── MonitorForm.cs                # 性能监控窗（独立非模态；纯代码建窗，见 §9.4）
├── EnvDialog.cs                  # 模型环境变量编辑器（纯代码建窗）
├── Data/
│   ├── Engine.cs                 # 引擎实体
│   ├── Model.cs                  # 模型实体
│   └── Param.cs                  # 参数读取 + 规范化结果
├── Core/
│   ├── ConfigService.cs          # 配置读取
│   ├── EngineService.cs          # 引擎枚举（按已知 exe 名递归找）
│   ├── ModelService.cs           # 模型枚举（递归）+ 格式判定 + 引擎对应
│   ├── ParamService.cs           # 同名 .txt 读取 + 规范化（引号 / 路径重写 / 去模型参数）
│   ├── LauncherService.cs        # 命令构建 + Process + 日志 + 停止
│   ├── BenchmarkService.cs       # 单请求测速引擎 + 引擎行收集/req# 行解析（见 §8.5）
│   ├── BenchmarkRunner.cs        # 场景编排：预热多轮/三语料/阶梯/并发/复用/换页/GPU/CSV（见 §8.5）
│   ├── CorpusGen.cs              # 三语料生成（数数字/随机四位数/散文）
│   ├── UiState.cs                # 界面状态（上次引擎/模型选择）读写 ui-state.json
│   ├── LogFile.cs                # 引擎输出落盘：logs/engine-<时间戳>.log，只留最近 10 个
│   ├── SystemSampler.cs          # 硬件采样：后台线程每秒读 CPU/内存/GPU 传感器（见 §8.6）
│   └── LiveGenParser.cs          # 实时读数：解析引擎控制台行拿 tok/s / prefill / draft（见 §8.7）
└── bench-history.csv             # 测速历史（运行时生成于 AppRoot，UTF-8 BOM；按 historyRuns 裁到最近 N 次）
```

运行时旁生文件（都在 AppRoot = config.json 所在目录，均不进仓库）：`ui-state.json`（界面状态）、
`config.json.bak`（`SaveModelEnv` 写回前备份，`JsonNode` 重写会丢注释）、`logs/`（引擎输出副本，留 10 个）。

> `Tests/` 已于 2026-09-24 按用户要求移除；`README.md` 未落地（文档即 design.md / design-technical.md）。

**`LlmLauncher.csproj`**：
```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>WinExe</OutputType>
    <TargetFramework>net10.0-windows</TargetFramework>
    <UseWindowsForms>true</UseWindowsForms>
    <ImplicitUsings>disable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <PlatformTarget>x64</PlatformTarget>
    <RootNamespace>LlmLauncher</RootNamespace>
    <AssemblyName>LlmLauncher</AssemblyName>
  </PropertyGroup>

  <ItemGroup>
    <!-- 性能监控窗的数据源：进程内读 CPU/内存/GPU 传感器，不每秒 spawn nvidia-smi（后者会闪黑窗）。
         版本必须 ≥0.9.6：0.9.5 用 `\\.\PawnIO` 打不开 PawnIO 2.x 设备，CPU 温度/功耗恒 0
         （管理员也一样）；0.9.6 改用 `\\?\GLOBALROOT\Device\PawnIO` 修掉（见 §8.6）。 -->
    <PackageReference Include="LibreHardwareMonitorLib" Version="0.9.6" />
  </ItemGroup>
</Project>
```

> **历史注记（2026-10-10 前的 csproj）**：`Tests/` 已于 2026-09-24 移除，故 `<Compile Remove="Tests/**" />`、
> `<None Remove="Tests/**" />` 与 `InternalsVisibleTo Tests` 三条已从 csproj 删除；本文 §13 与 §15 的
> `Tests/` 内容保留为历史记录（当时的做法），**当前不再适用**。

> `ImplicitUsings` 已关闭 → **每个 `.cs` 文件顶部都要显式写 `using`**；本文所有代码块都带完整 using，可直接抄。

---

## 3. 数据层（Data）

### 3.1 `Data/Engine.cs`
> 代码见源码 `LlmLauncher/Data/Engine.cs`；字段说明见 [`docs/modules/discovery.md`](docs/modules/discovery.md)。

### 3.2 `Data/Model.cs`
> 代码见源码 `LlmLauncher/Data/Model.cs`；字段说明见 [`docs/modules/discovery.md`](docs/modules/discovery.md)。

### 3.3 `Data/Param.cs`（规范化结果）
> 代码见源码 `LlmLauncher/Data/Param.cs`；字段说明见 [`docs/reference/params.md`](docs/reference/params.md)。

---

## 4. 配置层（`ConfigService.cs`）

### 4.1 `config.json` 规格
```json
{
  "引擎目录": "C:\\llm-launcher\\engines",
  "模型目录": "C:\\llm-launcher\\models",
  "模板目录": "C:\\llm-launcher\\models\\templates",

  "引擎": {
    "llama_cpp": {
      "显示名": "llama.cpp",
      "模型格式": "gguf",
      "exe名": "llama-server.exe",
      "exe路径": "",
      "模型参数": "-m",
      "默认参数": ["--host", "127.0.0.1", "--port", "24548", "-ngl", "99", "-c", "4096", "-t", "8"]
    },
    "NInfer": {
      "显示名": "NInfer",
      "模型格式": "ninfer",
      "exe名": "ninfer-serve.exe",
      "exe路径": "C:\\llm-launcher\\engines\\ninfer\\build-vision\\apps\\ninfer-serve.exe",
      "模型参数": "",
      "默认参数": ["--host", "127.0.0.1", "--port", "8080", "--host-kv-mib", "2048", "--host-state-slots", "2",
                   "--max-context", "195000", "--kv-capacity", "auto", "--kv-dtype", "nvfp4",
                   "--max-concurrency", "1", "--spec", "dflash2", "--draft-tokens", "3",
                   "--lm-head-draft", "--wddm-evictable-budget", "--cors"]
    }
  }
}
```
> **目录**：`引擎目录` 下放两引擎；`模型目录` 是 `.gguf` + `.ninfer` 的**同一根**（递归扫描）；`模板目录` 放 chat 模板。
> **默认参数数组**：token 就写成数组，省掉一遍"字符串再分词"，也不会因空格/引号歧义出错。
> **llama 默认参数来源**：`engines/llama-b10956-bin-win-cuda-13.3-x64/llamacpp-start.bat` 的 `DEFAULT_HOST/PORT/NGL/CTX/THREADS`。
> **NInfer 默认参数来源**：`engines/ninfer/build-vision/ninfer_start.bat`（它对应的正是磁盘上唯一的 `.ninfer` 模型）。
> **`模型参数` 字段**：`-m` = 用 `-m <路径>` 传模型；空串 = **位置参数** `<路径>`（两个 bat 的实际写法）。
> **`exe路径` 必须显式写**（这是本仓库的实际情况）：`engines/ninfer/` 下有**两个** `ninfer-serve.exe`
> （`build/apps/` 与 `build-vision/apps/`，字节不同但 `--help` 完全一致）。同名文件无法靠搜索决定用哪个，
> 所以这里显式钉到 `build-vision`（与上面真实 bat、与磁盘上那个 `.ninfer` 模型同源）。**实现前请确认这个选择**；
> 留空则退化为"递归搜索 + 命中多个时取字典序第一个"并在 UI 报警告。
> **env 注入（已实现，后补）**：与磁盘模型对应的 `ninfer_start.bat` 本身不 `set CUDA_VISIBLE_DEVICES`（只有本机模型不存在的
> `start_4090.bat` 才设），但**现按「模型」维度注入环境变量**：写在各模型自己的 `环境变量` 对象里（`"变量名": "值"`），
> 由 `EnvBtn` 编辑（见 §9.1 / §9.2），启动时等效 `set VAR=VAL` 注入引擎进程。**本节原先"未做启动 env 注入、
> 将来往「引擎」节点加"的备注已作废**——实际落地按模型而非按引擎。
>
> **「测速」节点（2026-10-07 新增，2026-10-08 随测速窗扩展；可选，缺省即默认值）**：
> ```json
> "测速": {
>   "prompt": "",                // 非空 = 测速窗「自定义」语料勾选项；空 = 不提供
>   "maxTokens": 1000,           // 长出（短出 128 固定在场景里）
>   "model": "",                 // 空 = 不发该字段（llama-server 不匹配会 404）
>   "reasoningEffort": "none",   // 空 = 不发；none 防思考吃掉 max_tokens
>   "rounds": 3,                 // 每场景正式轮数（预热 1 轮自动丢弃）
>   "timeoutSeconds": 300,
>   "historyRuns": 10            // bench-history.csv 只保留最近多少次运行（0 = 不裁）
> }
> ```
> 口径对齐 NInfer 复现白皮书 §8.5「短测」：数数字语料（可预测输出 ⇒ 投机头 mtp/dflash2 全速发挥）+
> 1000 token 出 + `temperature=0`（代码固定）+ 关思考。散文/思考题面实测会把 decode 拉低 3~6 倍
> （投机接受率 91.5% vs 28.8%），测不出引擎真实速度。其余场景选项（语料/阶梯/并发/专项）在测速窗勾选，
> 不进 config。读数来源与解析见 §8.5。
>
> **历史裁剪（2026-10-08 新增 `historyRuns`）**：`BenchmarkRunner.TrimHistoryFile` 按「同一时间戳 =
> 同一次运行（一次运行写多行场景）」取末 N 组，并在每次落盘后重写整个文件——重写同时归一化老行的
> 时间列、清掉列错位修复留下的空行/残行。写入侧一次运行只取一次 `DateTime.Now`（原先逐行取，跨秒
> 即被切成两次运行）。

### 4.2 `ConfigService.cs`
> 用 `System.Text.Json` 的强类型反序列化（中文键名直接映射），**不要手工走 `JsonDocument`**：旧版正是在这里写出了
> `EnumerateProperties()`（不存在，编译不过）、`AppContext.ExecutablePath`（不存在）、以及字段初始化顺序 bug。

> 代码见源码 `LlmLauncher/Core/ConfigService.cs`；键规格见 [`docs/reference/config.md`](docs/reference/config.md)。

---

## 5. 引擎服务（`EngineService.cs`）

### 5.1 逻辑：exe 定位（config 显式优先，否则确定性搜索）
> 旧版 `FindBinary` 用"多层目录循环 + 后覆盖"选 exe：既漏掉 `引擎目录` 根层，又是**不确定**的
> —— 本仓库 `engines/ninfer/` 下正好有两个 `ninfer-serve.exe`（`build/apps` 与 `build-vision/apps`），
> 谁生效取决于枚举顺序。现在改成"收集全部命中 → 排序 → 取第一个 + 报警告"。

> 代码见源码 `LlmLauncher/Core/EngineService.cs`；exe 定位规则见 [`docs/modules/discovery.md`](docs/modules/discovery.md)。
> **exe 不存在** → 该引擎不进入列表，并在 `Warnings` 里说明原因（UI 显示）。

---

## 6. 模型服务（`ModelService.cs`）— 引擎↔模型对应

### 6.1 逻辑：**同一模型根**，**递归**，按**格式**过滤
> 代码见源码 `LlmLauncher/Core/ModelService.cs`；枚举规则见 [`docs/modules/discovery.md`](docs/modules/discovery.md)。
> **引擎↔模型对应**：UI 选引擎 → `GetModels(配置.模型目录, 引擎)` → 只列该引擎格式；两格式共用一根，靠格式过滤。
> **显示名**：相对根路径（如 `Qwen3.8-27B/Qwen3.8-27B-GSQ-RCO-IQ3_S`）。`mmproj-*.gguf` 等重名文件不会污染列表。
> **`ParamPath` 会先查存在性**：不存在就留空 → UI 明确显示"无同名 .txt ⇒ 使用引擎默认参数"（见 §8.1 的二选一规则），
> 不会再出现"给了个不存在的路径"这种事。真实仓库里 `bonsai2-27b-ternary.ninfer` 旁边就没有 `.txt`，走的正是默认参数。
> **递归**：模型嵌套在子目录（`models/Qwen3.8-27B/huihui/...`），必须 `AllDirectories`。

---

## 7. 参数服务（`ParamService.cs`）— 只读 + **规范化**

### 7.1 规范化规则
> 旧版这一节写了四条规则，但代码是半截的（`TryIn` 里有 `Substring(path.Length - 0)`、`EnumerateProperties()`），
> 而且规则本身有两处会真出事：**"先判断旧文件还在不在"** 和 **没有剔除 txt 里的模型参数**。下面是实测后的规则。

1. **引号感知分词**：一行可有多个 token；双引号内的空格算同一个值（`--mmproj "C:\...\mmproj x.gguf"`），引号本身去掉。未闭合的引号取到行尾。
2. **跳过空行与行首注释**：`Trim()` 后为空则跳过；以 `#` 开头则跳过（真实 txt 里就有 `#--no-mmproj-offload`）。**只认行首**，行中间不切。
3. **去 exe 名**：文件第 1 个 token 若等于当前引擎的 exe 主名（`llama-server` / `ninfer-serve`，忽略大小写、忽略扩展名）则删除
   —— 真实 `.txt` 第一行是**完整命令行**：`llama-server.exe -m "C:\llama.cpp\models\..." ...`。
4. **剔除"模型"参数**（实测必须做）：`llama-server.exe -m A -m B` 实测输出
   `W DEPRECATED: argument '-m' specified multiple times, use comma-separated values instead (only last value will be used)`
   → txt 里的旧 `-m "C:\llama.cpp\..."` 会**盖掉** UI 选中的模型。所以 `-m` / `--model` / `--hf` / `-m=X` 形式、
   以及**裸位置 `.gguf`/`.ninfer` 路径**（NInfer 用位置参数传模型）一律剔除。
   注意：`--mmproj` 这类"取路径值"的 flag 必须**连值一起保留**，否则 `--mmproj` 变成悬空 flag
   （`mmproj-*.gguf` 也是 `.gguf`，光看后缀会误删）。
5. **路径重写 = 按"相对路径尾"匹配配置根目录**（不是"先看旧文件在不在"）：
   把路径拆段、丢掉盘符，然后**从长到短**逐级 `Path.Combine(root, 尾 k 段)`，第一个 `File.Exists` 命中即为新路径，根目录取 `模型目录`、`模板目录`。
   尾匹配失败时：路径**确实存在** → 原样保留（可能在配置根之外，合法）；**不存在** → 原样保留并记 `Warnings`。
   证据：`C:\llama.cpp` 目录**存在**，但 `C:\llama.cpp\models\...` 与 `C:\llama.cpp\templates\` 都不存在
   —— 靠 `File.Exists` 决定"要不要重写"是碰运气。
6. **只读**：全程不写回 `.txt`。GUI 展示的是**重写后**的真实命令（见 §9）。

### 7.2 `ParamService.cs`
> 代码见源码 `LlmLauncher/Core/ParamService.cs`；规范化规则见 [`docs/reference/params.md`](docs/reference/params.md)。
> **可测性**：`Tokenize` / `ResolveByTail` 是 `internal static`，测试工程通过 `InternalsVisibleTo`（见 §13）直接调用，无需反射。
> **`--mmproj` 与"模型参数"的区别**：`--mmproj` 只重写不删除；只有 `-m` / `--model` / 裸位置模型路径才删。

---

## 8. 启动服务（`LauncherService.cs`）— 核心

### 8.1 命令构建（两引擎）
| 引擎 | 最终命令 |
|---|---|
| llama_cpp | `llama-server.exe -m {选中模型} {默认参数 **或** 参数.txt}` |
| NInfer | `ninfer-serve.exe {选中模型} {默认参数 **或** 参数.txt}`（**无** `--model-id`） |

> **默认参数 / 同名 `.txt` 二选一**（与 `llamacpp-start.bat` 行为一致）：有 `.txt` → **只用** `.txt`（已重写、已剔除模型参数）；
> 没有 → **只用**引擎默认参数。旧版写成"默认 + 参数"叠加，会重复传 `--host/--port`。
> **模型永远由 UI 选中项决定**：`-m`（llama）/ 位置参数（NInfer）只加一次；`.txt` 里指向模型的参数已在 §7 剔除。
> **NInfer 不加 `--model-id`**（已确认决策）：引擎读 `.ninfer` 内置 `model_id`；仅当 `.txt` 显式写 `--model-id` 才覆盖。
> **用 `ProcessStartInfo.ArgumentList` 而不是拼命令行字符串**：路径带空格不用自己加引号；`Preview()` 只为 UI 展示。

### 8.2 `LauncherService.cs`
> 旧版这段有 4 处编译不过 / 会崩：`DataOutputReceivedEventArgs`、`ProcessExitEventArgs`（类型都不存在）、
> `p.Exited = OnEx`（**事件不能赋值**）、`taskkill` 用 `UseShellExecute = true` 同时 `RedirectStandardError = true`
> （运行时抛 `InvalidOperationException`）。下面已改正。

> 代码见源码 `LlmLauncher/Core/LauncherService.cs`；构建/进程/停止语义见 [`docs/modules/launch.md`](docs/modules/launch.md)。
> **工作目录** = 引擎 exe 所在目录（llama 要同目录 dll；NInfer 要同目录的 ffmpeg 等 dll）。
> **`EnableRaisingEvents = true` 是必须的**：否则不 WaitForExit 就收不到 `Exited`，`停止` 按钮的状态会永远不恢复。

### 8.5 测速（`BenchmarkService.cs` + `BenchmarkRunner.cs` + `CorpusGen.cs`）— 2026-10-07 新增，2026-10-08 改独立窗口 + 三级基准矩阵

**分层**：`BenchmarkService` = 单请求引擎（发一条流式 chat + 收齐读数 + 引擎行收集器）；
`BenchmarkRunner` = 场景编排（预热/多轮统计/并发/复用/换页/GPU 采样/历史 CSV）；
`CorpusGen` = 三语料生成；`BenchForm` = 独立测速窗（见 §9.3）。

**BenchmarkService 接口**（全线程安全；`RunOnce` 阻塞、约定后台线程调用。HTTP 层 = **静态单例 HttpClient**：
`SocketsHttpHandler` 连接池复用（每请求 new 会堆 TIME_WAIT + 重复 TCP 握手）；超时不设在 `HttpClient.Timeout`，
由每次请求的 linked CTS `CancelAfter` 控制——顺带覆盖读流中途卡死，取消/超时在 catch 过滤器里分流报错）：

```csharp
public sealed class BenchmarkService
{
    public SingleBenchResult RunOnce(BenchRequest rq);     // 一条流式请求的完整读数
    public void OfferEngineLine(string line);              // 引擎控制台行喂入口（含启动期历史行）
    public long CurrentSeq();                              // 行序号（做水位）
    public List<string> SnapshotLines();                   // 缓冲快照（解析 capacity 用）
    public int CountSelectLines(long sinceSeq);            // kvmem_score: SELECT 行数（换页判据）
    public static int? ParseKvCapacity(IEnumerable<string> lines);   // capacity | KV N tokens
}

public sealed class BenchRequest
{
    public required string Host, Port…;
    public string Prompt, Model, ReasoningEffort;   // Model/ReasoningEffort 空 = 不发
    public JsonArray? Messages;                     // 多轮（复用测试）；非空忽略 Prompt（内部 DeepClone）
    public int MaxTokens, TimeoutSeconds;
    public bool SendStreamOptions;                  // llama.cpp → stream_options.include_usage
    public bool UseEngineLine = true;               // 并发场景 false：req# 行对不上号
    public CancellationToken Cancel;                // 取消 → Dispose 响应流，长预填也能收手
}

public sealed class SingleBenchResult
{
    Ok/Cancelled/Error, TtftMs, TotalMs, PromptTokens/CompletionTokens/MaxTokens,
    PrefillTokS/DecodeTokS, CachePct(-1=没报), FinishReason, SpecAccepted, Source, OutputText,
    Curve = IReadOnlyList<(double AtTok, double TokS)>;   // 每 50 token 一段瞬时速度
    bool RanFull => CompletionTokens >= 98% MaxTokens || FinishReason 含 "limit";
}
```

**读数三级合并**（优先级从高到低；结果标注来源）：

| 级 | 来源 | 覆盖字段 | 引擎 |
|---|---|---|---|
| ① | 控制台 `req#N done` 行 | TTFT/prefill/decode/prompt/output/cache%/结束原因/投机接受率 | NInfer |
| ② | 响应 `timings` 字段 | `prompt_n/prompt_ms` → prefill；`predicted_n/predicted_ms`、`predicted_per_second` → decode | llama.cpp / NInfer |
| ③ | 客户端计时估算 | TTFT ≈ prefill；总时长 − TTFT ≈ decode | 兜底 |

**请求构造**：`stream=true`、`temperature=0`、`max_tokens`（默认 1000）、`reasoning_effort`（默认 `none`，空不发）、
`model`（空不发）、llama 系加 `stream_options.include_usage=true`；**prompt 首部拼随机盐** `【随机编号 NNNNNNNNN】`——
KV 前缀复用会让第二轮起 TTFT 塌到毫秒级，测的就是缓存命中而不是 prefill。TTFT 取首个非空 `delta.content`
或 `delta.reasoning_content`（推理模型先吐思考 token）。**逐段曲线**：delta 按字符累计采样，
用引擎自报 completion_tokens 标定 chars→token 比例，每 50 token 段线性插值出瞬时 tok/s。

**控制台行解析**（NInfer 路径；llama.cpp 不打 `req#` 行 → 水位后找不到 `started` → 不等待、零开销）：

1. `RunOnce` 发请求前记 `_seq` 水位，水位之后才认 `req#N started`（最近一条）与本请求对应；
2. 客户端读完 SSE 流后轮询（100ms × 上限 3s）等 `req#N done` 行——引擎打这行可能晚于客户端读完流；
3. 控制台窄行折行：续行以 `|` 或含 `tok/s|accepted|cache` 键拼回，最多拼 3 个物理行；
4. 正则逐项抽取（数字可能带千分位逗号，剥掉后再 `double.Parse(InvariantCulture)`）：

> ⚠ **不能 `^` 锚定**（2026-10-08 实测踩坑）：真实行带时间戳 + `INFO  ` 前缀
> （`2026-10-08 09:55:13.353  INFO  req#1 done | …`），早期版本锚了 `^` → req# 行全部匹配不上，
> 读数静默退回响应 timings（cache%/投机接受/结束原因全丢）。另：**TTFT ≥1s 时单位是 s 不是 ms**
> （`TTFT 1.6s`），需按单位归一到 ms。正则已用白皮书原始行 + 本机引擎实测行逐一验证。

```csharp
// 2026-10-08 09:55:13.353  INFO  req#1 done | openai-chat | output limit | prompt 1,141 | output 200 | cache 0 (0.0%) |
//   TTFT 1.6s | total 3.6s | prefill 715.8 tok/s | decode 101.5 tok/s | mtp accepted 173/176 (98.3%)
RxReqStart   = req#(\d+) started              // 不锚 ^：时间戳+INFO 前缀
RxDoneReason = done \| [^|]+ \| ([^|]+) \|
RxDonePrompt = \| prompt ([\d,]+)
RxDoneOutput = \| output ([\d,]+)
RxDoneCache  = \| cache [\d,]+ \(([\d.]+)%\)
RxDoneTtft   = \| TTFT ([\d,.]+) ?(ms|s)\b   // 单位自适应：s → ×1000 归一到 ms
RxDonePrefill= \| prefill ([\d,.]+) tok/s
RxDoneDecode = \| decode ([\d,.]+) tok/s
RxDoneAccept = accepted ([\d,]+)/([\d,]+)(?: \(([\d.]+)%\))?
RxSelect     = kvmem_score:\s*SELECT
RxCapacity   = capacity\s*\|\s*KV ([\d,]+) tokens
```

**收行器**：`OfferEngineLine` 剥 `[stderr] ` 前缀后入 `(Seq, Line)` 列表（锁保护，封顶 4096 行、超出裁前 1/4）——
测速只需最近几十行，防无界增长。BenchForm 开窗时把主窗日志快照（`LogBox.Lines`，含启动期 capacity 行）喂进去。

**BenchmarkRunner**（事件 `LogLine` / `ScenarioDone` / `AllDone`，在 Run 线程触发；`Stop()` 取消）：

- **场景集**（`BuildScenarios`）：L1 快测 = 数数字 pp≈1100 出1000；L2 标准测 = 三语料（数数字/随机四位数/散文）
  + 长度阶梯（pp128/4k/16k/64k 勾选）+ 短出 128；L3 全面测 = 再加并发 ×2/4/8 + 超窗（KV 池 ×1.25/×2.5/×5，
  统计 SELECT 行）+ 复用测试（随机四位数长题面问两针，判据 cache ≥90% 且第二轮 TTFT 塌缩过半，针答打分）。
- **每场景**：预热 1 轮丢弃（JIT/显存分配/GPU 升频）→ 正式 N 轮（config `rounds`，默认 3）→
  中位/最优/p95 聚合；曲线与投机接受取中位轮。**decode 只统计「跑满」轮**（完成 ≥98% max 或
  finish=output limit）：早停轮的几个 token 瞬时速度是噪声——全部早停 → decode 置 -1（界面显示「-」）
  并在备注给出 finish 原因；部分早停 → 只统计跑满轮并备注丢弃数。TTFT/prefill 不受早停影响用全部轮。
  并发轮 = N 条并行请求（`UseEngineLine=false`），decode 报合计吞吐、prefill 位列单路中位。
- **语料**（`CorpusGen`）：数数字 = `1 2 3 … N` + **带终点的续数指令**（「一直数到 N+10000 为止」——
  无界的「接着往下数」会被部分模型（实测 Swift-RCO IQ3_S，贪心）理解成一问一答，输出「301」就 EOS，
  4/1000 未跑满 decode 全废；带终点后同模型同参数跑满、finish=length）；随机四位数 = 种子随机列表 +
  复述指令（不可预测输出 ⇒ 投机头最差情形，返回数字列表供复用测试打分）；散文 = 固定题面（~100 token）。
  真实题面 token 以引擎自报为准。
- **GPU 采样**：`nvidia-smi --query-gpu=utilization.gpu,memory.used,temperature.gpu,power.draw,clocks.sm
  --format=csv -l 1` 后台进程，收尾杀掉并汇总峰值（显存/温度/功耗）与平均利用率；启动失败记日志不中断。
- **历史 CSV**：跑完把汇总行追加 `<AppRoot>\bench-history.csv`（UTF-8 BOM；17 列 = 时间/引擎/模型/场景/
  **题面tok**/**出tok=实际完成中位**/并发/轮数/TTFT中位/prefill中位/decode 中位·最优·p95/投机接受/cache%/
  **语料种子**/备注；种子+场景长度可复现随机数语料）——换引擎版本或改参数后跑一轮即可对比；
  **速度数连同口径一起入行**。2026-10-08 修复：b36246a 起数据行漏写题面tok（整行相对表头左移一格），
  已补列并把存量 24 行错位数据脚本右移修复（题面列留空——该值当时未落盘）。
  **落盘后按 `测速.historyRuns`（默认 10）裁剪**：同一时间戳 = 同一次运行，取末 N 组，其余删除；
  重写时同步归一化老行时间列（`2026/10/8 9:41` → `2026-10-08 09:41:00`，避免 Excel 排序失真）
  并丢弃时间列为空的脏行/残行。写入侧一次运行只调一次 `DateTime.Now`（原先逐行取，跨秒即被当成两次运行）。

### 8.6 `SystemSampler.cs`（性能监控硬件采样）— 2026-10-10 新增

**唯一的 NuGet 依赖**：`LibreHardwareMonitorLib` **0.9.6**（用户 2026-10-10 明确放行打破零依赖）。
选它而不是每秒 spawn `nvidia-smi`：后者在 WinExe 下每秒闪一个黑窗（参考项目 README §六.5 的原话教训），
而 LHM 在进程内读传感器，无子进程、无窗口。

> 代码见源码 `LlmLauncher/Core/SystemSampler.cs`；采样与 null 语义见 [`docs/modules/monitor.md`](docs/modules/monitor.md)。

> `Available` = `CpuLoadPct != null || MemUsedGb != null`（**不含 GPU**）：非 NVIDIA 机器没 GPU 传感器
> 但面板仍应显示 CPU/内存，副标题据此决定是否提示「读不到」。

**本机实测（2026-10-10，AMD Ryzen 5 7500F + RTX 5060 Ti + 31.6 GiB）**：

| 项 | 读得到？ | 说明 |
|---|---|---|
| CPU `Load/CPU Total` | ✅ | 非管理员也有值 |
| CPU `Temperature/Core (Tctl/Tdie)` | ⚠️ | **非管理员恒 0**（PawnIO 需提权）；0.9.5 时**管理员也恒 0**（设备路径 bug） |
| CPU `Power/Package` | ⚠️ | 同上 |
| Memory `Total Memory` | ✅ | 物理内存 8.5/31.6 GB（`Virtual Memory` 是页面文件，必须排除） |
| GPU `Temperature/GPU Core` | ✅ | 40 °C |
| GPU `Load/GPU Core` / `SmallData/GPU Memory Used` / `Power/GPU Package` | ✅ | 全部有效 |

**版本门限（必须 ≥0.9.6）**：0.9.5 的 `PawnIo.LoadModuleFromResource()` 用
`PInvoke.CreateFile(@"\\.\PawnIO", ...)` 打开驱动设备，对 **PawnIO 2.x** 打不开；
`PawnIo.Execute()` 在 `!IsLoaded` 时 **静默 `return new long[outLength]`（全 0，不抛异常）**，
于是 LHM 把 0 写进 `Temperature/Core (Tctl/Tdie)`、`Power/Package`、`Clock/*` —— **症状是 0 而非 null**，
这就是 `SystemSampler` 要加 `>0` 守卫的原因。0.9.6 把该行改为 `@"\\?\GLOBALROOT\Device\PawnIO"`，
即上游 commit `7caca8877` "Fix for new PawnIO release. (#2222)"（该 commit 同时换了
`PawnIO_setup.exe`，暗示可能还要求更新的驱动；本机驱动 2.0.1.0）。

> **勿重复的死路**：LHM **不** P/Invoke `PawnIOLib.dll` —— 它直接 `CreateFile` 设备 + `DeviceIoControl`
> 载入内嵌 `.bin` 模块（DLL 里 `PawnIOLib`/`pawnio_open` 命中数为 0）。所以「预加载 `PawnIOLib.dll`
> 就能修好」是错方向（实测 `NativeLibrary.TryLoad` 返回成功，CPU 温度仍 0）。
> 另：判断设备是否存在只能靠 `QueryDosDevice`（`PawnIO` → `\Device\PawnIO`），**不能**靠 `CreateFile`
> 的返回值 —— 该会话的文件沙箱会伪造设备打开失败（必然存在的 `\\.\PhysicalDrive0` 也返回 `err=2`）。

### 8.7 `LiveGenParser.cs`（实时 tok/s / prefill / draft）— 2026-10-10 新增

数据源是**引擎控制台行**（`LauncherService.LogLine`，后台线程），不额外开 HTTP 轮询。
按 `Engine.ModelFormat` 分两族：`ninfer` → NInfer 规则，其余 → llama.cpp 规则。

> 代码见源码 `LlmLauncher/Core/LiveGenParser.cs`；正则与新鲜度见 [`docs/modules/monitor.md`](docs/modules/monitor.md)。

**格式串（实测来源）**：

| 引擎 | 实时 tok/s | prefill | draft |
|---|---|---|---|
| llama.cpp | `slot print_timing: id 3 \| task 1 \| n_gen = 217, tg = 71.91 t/s, tg_3s = 72.25 t/s`（约 3s 一行） | `prompt eval time = 412.16 ms / 2410 tokens (0.17 ms per token, 5847.30 tokens per second)`（**仅请求结束**） | `draft acceptance = 0.99020 (101 accepted / 102 generated), mean len = 3.50`（仅启用投机解码时出现） |
| NInfer | `throughput \| 5.0s \| decode 38.6 tok/s (193 tok) \| running 1 \| ...`（约 5s 一行） | 同一行的 `prefill 235.9 tok/s (1,177 tok)`（prefill 阶段通常只一两个窗口） | 实时行里**没有** draft 字段；只能取 `req#N done` 行的 `mtp accepted 101/102 (99.0%)` → 标 LastRequest |

> **为什么用 `tg_3s` 而不是 `tg`**：`tg` 是本次生成开始至今的全程均值，`tg_3s` 是近 3 秒滑动窗口 ——
> 面板要回答的是「现在多快」，窗口值才对。
>
> **为什么不用 `/metrics`**：llama.cpp 的 `/metrics` 需 `--metrics` 才启用（默认 501），且实测
> counter 在**请求结束前不更新**（t=2s..16s `tokens_predicted_total` 一直是上一轮的值）→ 不能做实时读数。
> `/slots` 自 b10956 起默认启用，其 `next_token[0].n_decoded` 确实实时递增，但日志解析已够用且不改配置。
>
> **`speculative` 字段不可信**：实测 `/slots` 的 `speculative` 恒 `false`，且 `draft acceptance` 行一次未出现
> —— **本机 draft 解析未经真实投机解码端到端验证**，面板该瓷砖可能长期显示「—」。

---

## 9. UI 层（`MainForm.cs`）

### 9.1 布局（四区，与 `design.md` 的「UI 四区」一致）

界面由 4 个停靠面板拼成（`SelectPanel` / `CmdPanel` / `LogPanel` / `BottomPanel`），逻辑上仍是四区：

| 区 | 控件 | 类型 | 说明 |
|---|---|---|---|
| ① 引擎 | `RefreshBtn` | Button | 重新扫描（下拉行右端）：重读 `config.json` → 引擎 → 模型；**并保留原引擎/模型选择**（见下） |
| ① | `EngineLbl` `EngineCb` | Label + ComboBox | 引擎下拉；顺序 = `EngineService.GetEngines` 的返回顺序（按引擎名排序，稳定可预期） |
| ② 模型 | `ModelLbl` `ModelCb` | Label + ComboBox | 只列**当前引擎格式**的模型；显示 `Model.Display`（相对模型根的路径，重名文件可区分） |
| ③ 参数 | `CmdTitleLbl` | Label | 参数卡标题（"所见即所执行"，见下）。原卡下方那行「参数来自同名 .txt…」提示已删：来源在卡内已有「参数文件: <路径>」一行，重复占高只会挤日志区 |
| ③ | `ParamBox` | RichTextBox | 参数卡（只读）：来源 `.txt` / 规范化后 token / 路径重写 / 警告；无 `.txt` 时写明"用默认参数"并列出默认参数 |
| ③ | `CopyBtn` `OpenParamBtn` | Button | 复制命令 / 用系统默认程序打开同名 `.txt`（无参数文件时禁用） |
| ③ | `EnvBtn` | Button | 编辑**当前模型的环境变量**（写回 `config.json`「模型」节点，启动时注入；见 §4.1） |
| ④ 操作 | `LogTitleLbl` `ClearLogBtn` | Label + Button | 日志标题 + 清空日志（`ClearLog()` 同时归零行计数器） |
| ④ | `LogBox` | RichTextBox | 流式日志（**`ReadOnly = true`**、`WordWrap = false`、`DetectUrls = false`）；**按行批量裁切封顶 2000 行** |
| ④ | `StatusDot` `StatusLbl` | Label | 状态点 + 状态/配置/引擎警告汇总 |
| ④ | `StartBtn` `StopBtn` `BenchBtn` `MonitorBtn` | Button | 启动 / 停止 / 测速 / 监控；启动与停止互斥（测速：服务未运行时灰字，点击被拦；**监控不依赖服务**，始终可点） |
| 托盘 | `_trayIcon` `_trayExit` | NotifyIcon + ToolStripMenuItem | **代码里创建**（不在 Designer）；普通关窗 = 缩小到托盘，托盘菜单 = 退出 |
| 测速窗 | `_benchForm` | BenchForm | 点 `BenchBtn` 打开的**非模态独立窗**（单实例，重复点只置前；**引擎重启后重建**：`_benchRunGen`/`_benchFormGen` 代数不一致 → `CloseForRecreate()` 关旧开新，防旧口径读数记错 CSV）；见 §9.3 |
| 监控窗 | `_monitorForm` | MonitorForm | 点 `MonitorBtn` 打开的**非模态独立窗**（单实例，重复点只置前）；**不依赖服务**，未启动也能看 CPU/内存/GPU；见 §9.4 |

> 窗体：`Text = "本地大模型启动器"`、`MinimumSize = 820×600`、`StartPosition = CenterScreen`、DPI 感知 = `PerMonitorV2`。
> **深色模式（全局开关）**：`Program.cs` 在 `Application.EnableVisualStyles()` 之后调用 `Application.SetColorMode(SystemColorMode.Dark)`（.NET 10 WinForms 的全局深色开关，非实验 API，无需 `#pragma`）。
> 它一次收干净原生浅色：ComboBox 底 `#fdfdfd → #333333`、竖滚动条 `#f0f0f0 → #171717`、`EnvDialog` 这类未显式设色的对话框整窗自动变深色（**故 `EnvDialog.cs` 零改动**）。
> **代价**：系统会接管 Flat 按钮显式设置的 `FlatAppearance.BorderColor`（全部落到 `#9b9b9b`），所以「按 token 精确描边」与「一次收干净原生浅色」二者只能取一 —— 本项目取后者；`BackColor` / `ForeColor` 不受影响。

### 9.2 `MainForm.cs`（完整逻辑）
> 旧版这节有 4 个实质错误：① `_mod.GetModels(root, _selEngine.ModelFormat)` 用的是废弃签名；
> ② `_ps.Read(..., _selEngine.BinaryName)` 参数传错（契约要的是整个 `Engine`）；
> ③ 自写的 `DisplayCommand()` 重算了一遍命令行，**无同名 `.txt` 时把默认参数整个丢掉** → "确认框里看到的命令" ≠ "实际执行的命令"；
> ④ `LogLine` / `Exited` 在**后台线程**触发却直接改控件（跨线程操作 UI，随机抛异常）。
>
> **同步状态（2026-10-08 优化批次重灌）**：以下代码块已按当前 `MainForm.cs` 整体重灌——比上一版多三块：
> 托盘（`SetupTray`：普通关窗=缩小到托盘、引擎继续运行；托盘菜单=退出）、测速接线（`OnBenchClick`：从最终
> 参数解析 `--host/--port` 后 `new BenchForm(...).Show(this)` 非模态单实例）、启动代数（`_benchRunGen`/
> `_benchFormGen`：引擎重启后再点「测速」会 `CloseForRecreate()` 关旧窗重建，防旧口径读数）。

> 代码见源码 `LlmLauncher/MainForm.cs`；布局/事件/日志流见 [`docs/ui/main-form.md`](docs/ui/main-form.md)。
> **所见即所执行**：确认框、参数卡、真正启动三处都用 `LauncherService.Preview` / `BuildArgs`（§8），不再各写一份。
> **状态文字随状态变色**：`SetStatus(text, color)` 带色重载——过渡黄 `CWarn`、运行绿 `COk`、失败红 `CErr`（圆点同步变色），提示类文案走无色的默认灰重载。原先文字恒灰，运行中/启动失败都只能靠圆点间接读。
> **参数卡首行加粗**：`UpdateParamCard` 末尾把「将执行…」那一行（到首个 `\n`）设成 `CmdLineFont`（静态 `Consolas 9.5F Bold`）+ `TextC`，与下面的元数据/参数明细拉开层次；字体静态复用是为了不给每次选择模型都留一个 GDI 句柄等 GC。
> **跨线程**：`LogLine` / `Exited` 都在后台线程触发，统一走 `Ui()` 的 `BeginInvoke`。
> **停止不卡 UI**：`Stop()` 等 taskkill 最多 5 秒，包在 `Task.Run` 里。
> **关闭窗口先停引擎**：`FormClosing` 里确认后 `Stop()`，避免留下占显存的孤儿进程；`OnFormClosed` 再 `_launch.Dispose()` + `_copyTimer.Dispose()`。
> **日志封顶按行批量裁切**：`OnLogLine` 用 `_logLineCount` 计数，超过 `MaxUiLogLines`(2000) 时一次性删最旧的 `LogTrimChunk`(200) 行 —— `GetFirstCharIndexFromLine` 取字符边界，`Select` + `SelectedText = ""` 删除，**不再每行取 `LogBox.Text` 全文重建**（旧写法是 O(n²)；而且 RichTextBox 内部用 `\n` 表示换行，旧代码按 `Environment.NewLine`(`\r\n`) 切分只会得到 1 段，**2000 行上限其实从未生效**）。
> **`ReadOnly` 会吞掉删除**：对 `ReadOnly = true` 的 RichTextBox，`SelectedText = ""` 是**空操作**（写入非空内容却生效）。裁切时必须临时 `ReadOnly = false`，删完按原值恢复。`ClearLogBtn` 与启动新引擎统一走 `ClearLog()`，同时把 `_logLineCount` 归零，否则计数器与文本行数脱节。
> **重扫保留选择**：`RefreshAll()` 重读 `config.json` 后按「引擎名 / 模型全路径」回填原选择（`RestoreSelection`）；回填放在 `SetStatus` 之前，避免级联文案盖掉配置/引擎警告。
> **`_copyTimer` 是单例**：字段初始化只建一个（旧代码每次点「复制」都 `new` 一个 Timer，旧实例永不释放）。

### 9.3 `BenchForm.cs`（测速窗，2026-10-08 新增）— 纯代码建窗体（同 `EnvDialog` 先例，不写 Designer）

**构造注入**：`LauncherService`（订阅 `LogLine` 喂引擎行，`FormClosed` 退订）、`host/port`（主窗从最终参数解析）、
引擎名/显示名（引擎名含 "llama" ⇒ 请求带 `stream_options.include_usage`）、模型显示名、`BenchmarkConfig`、
`AppRoot`（历史 CSV 落点）、`LogBox.Lines` 启动期日志快照（喂收行器 + 解析 `capacity | KV N tokens` 得 KV 池，
找不到用默认 16384 并在就绪日志里说明）。

**布局**（Dock 逆 z 序：结果表 Fill 先加；窗体 ClientSize 1080×760，MinimumSize 940×660）：

> 布局三铁律（2026-10-08 修窗体错位时固化）：① DataGridView 必须 `Dock = Fill`——漏了它就以默认
> 尺寸（≈240×150）浮在左上角盖住选项区；② 区块标题用独立 Top 停靠条（同主窗 LogHead 结构），
> 不能用浮动 Label + Fill 内衬（Fill 先加入 = z 序最前，会把浮动标题整个盖住）；③ 顶栏高度要容得下
> 按钮行（140px：32 高按钮在 y=104 + 4px 底距）。

| 区 | 控件 | 说明 |
|---|---|---|
| 顶选项（Top 140px） | 级别单选（快测/标准测/全面测）+ 轮数 `NumericUpDown`（1-10，初值 config `rounds`） | 级别切换解锁选项：标准测起=语料/长度阶梯/短出；全面测再=并发/复用/换页/GPU |
| | 语料勾选：数数字/随机四位数/散文/自定义（config `prompt` 空则禁用） | 三语料对照 = 投机解码真实收益 |
| | 长度阶梯：pp128/pp4k/pp16k/pp64k + 短出128 | 默认勾 4k/16k（64k 需引擎上下文允许） |
| | 并发 ×2/×4/×8 路 + 复用测试 + 超窗换页 + GPU采样 | L3 专项 |
| | `开始`（绿）/`停止`（红）/`打开历史CSV` + 状态标签 | 停止 = 取消当前场景、收尾中请求及时返回 |
| 过程日志（Top 120px = 标题条 30 + 分隔线 1 + 日志 89） | 标题条 + RichTextBox（Consolas，按内容着色：失败红/警告黄/结束绿）；**封顶 2000 行批量裁切**（同主窗策略，一次删最旧 200 行） | Runner 的 `LogLine` 经 `Ui()` 回 UI 线程 |
| 结果表（Fill） | DataGridView 13 列：场景/题面tok/出tok（实际完成中位）/并发/轮数/TTFT中位/prefill中位/decode中位·最优·p95/投机接受/cache%/备注（语料列已删——场景名以语料开头，信息重复） | 行随 `ScenarioDone` 追加并滚到最新；失败行红、取消行灰、含 ⚠ 备注黄；备注全文 Tooltip |
| 曲线（Bottom 188px = 标题条 24 + 曲线 164） | 标题条 + `Panel.Paint` 手绘折线 | 选中结果行 → 画该场景中位轮逐段 decode 速度（每 50 token 一段）；网格 3 档刻度 + 均值虚线 |

**运行流**：`开始` → `CollectOptions`（勾选项 + config 基线值 → `BenchOptions`）→ `new BenchmarkRunner(_svc, …)`
（`_svc` 是窗体持有的 `BenchmarkService`，跨次运行复用、行序号单调）→ `Task.Run(() => runner.Run(opt))`；
`LogLine/ScenarioDone/AllDone` 经 `Ui()` 回 UI 线程。**关窗**：运行中先确认再 `runner.Stop()`；
**主窗重建路径**（引擎重启后点「测速」）：`CloseForRecreate()` 免确认直接停 Runner 关窗
（后台回调经 `Ui()` 查 `IsDisposed` 成为 no-op，不会踩已释放控件）。

**深色主题**与 MainForm 同一套色板（`FormBg/Surface/Well/BorderC/TextC/DimC/GreenC/RedC`）；字体静态复用
（`UiFont/BoldFont/MonoFont/SmallFont`），避免 GDI 句柄累积。

---

### 9.4 `MonitorForm.cs`（性能监控窗，2026-10-10 新增）— 纯代码建窗体

**构造签名**：`MonitorForm(LauncherService launch, string modelFormat, string engineDisplay, string[] existingLog)`
—— `modelFormat` 决定 `LiveGenParser` 走哪族规则；`existingLog` 是主窗当前日志快照（先喂一遍，
tok/s 行约每 3s 一条，不预热就白等一个周期）。

**布局**：`TableLayoutPanel` 2 列 × 8 行（6 个 `100F/6F` 行 + 状态行 26px + 副标题行 20px），
`Padding = (16,16,16,8)`、`ClientSize = 640×600`、`MinimumSize = 560×560`。

| 行 | 左列 | 右列 |
|---|---|---|
| 0 | CPU 占用 | 内存 |
| 1 | CPU 温度 | CPU 功耗 |
| 2 | GPU 利用率 | 显存 |
| 3 | GPU 温度 | GPU 功耗 |
| 4 | 实时生成速度 | prefill 速度 |
| 5 | draft 命中 | 模型存活时间 |
| 6 | 状态行（跨两列） | |
| 7 | 副标题（跨两列） | |

**瓷砖结构**（`MakeTile`）：`Panel`（`Surface` 底 + `Paint` 画 `BorderC` 边框）内含
标题 `Label`(BoldFont, 12,6) + 值 `Label`(`ValueFont = Consolas 15F Bold`, 12,24, 高 26, `AutoEllipsis`)
+ 进度条 `Bar`(12,52, 高 6) + 备注 `Label`(SmallFont, 12,60, 高 14, `TextAlign=MiddleRight`)。
`Panel.SizeChanged` 里统一把宽度设为 `Math.Max(10, p.Width - 24)` —— **瓷砖在布局前宽度是 0，
只能在 `SizeChanged` 里补**。

```csharp
/// <summary>进度条：只画有天然上限的项。fraction=null 时整条隐藏 ——
/// 功耗/速度/存活时间没有上限，画个空槽会被读成「0%」。</summary>
private sealed class Bar : Panel
{
    private Color _fill = GreenC;
    private double? _fraction;

    public Bar()
    {
        BackColor = Well;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint
               | ControlStyles.OptimizedDoubleBuffer, true);
    }

    public void Set(double? fraction, Color fill)
    {
        _fraction = fraction;
        _fill = fill;
        Visible = fraction != null;   // 没有上限的项整条不显示，而不是显示 0%
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Well);
        if (_fraction is not { } f) return;
        var w = (int)Math.Round(Math.Clamp(f, 0, 1) * Width);
        if (w <= 0) return;
        using var b = new SolidBrush(_fill);
        e.Graphics.FillRectangle(b, 0, 0, w, Height);
    }
}
```

**配色/格式辅助**：`LoadColor(pct)` = ≥90 红 / ≥70 黄 / 其余绿；`TempColor(c)` = ≥85 红 / ≥70 黄 / 其余绿；
`Fmt(TimeSpan)` = ≥1 天 `"{d}天 hh:mm:ss"`，否则 `hh:mm:ss`。

**线程模型**（与 BenchForm 同规矩）：
- `_launch.LogLine += OnEngineLine` —— **后台线程触发，只 `lock (_liveGate) _live.Feed(line)`，绝不碰控件**；
- 1s `System.Windows.Forms.Timer` 里 `Refresh_()`：读 `_sampler.Read()` 快照 + 读解析器属性 → `SetValue/SetBar/SetNote`；
- `FormClosed`：`_timer.Stop()` + `_launch.LogLine -= OnEngineLine` + `_sampler.Dispose()`。

**陈旧读数守卫**（三块实时瓷砖统一）：
```csharp
// 生成停下后 tok/s 会一直停在最后一次读数上 —— 超过 StaleAfter 就灰掉，别冒充实时。
// 服务已停则立刻撤下（不等 6s）：死进程的读数一分钟都不该留在屏幕上。
// _liveSinceOpen 挡住「开窗前回灌的历史行」：那些行没经过 OnEngineLine。
var stale = !_liveSinceOpen || !_launch.IsRunning || tpsFresh != LiveGenParser.Freshness.Live
            || DateTime.Now - tpsAt > StaleAfter;
```
`StaleAfter = 6s`。prefill 的 Live 分支同判据；draft 与 prefill 的 `LastRequest` 分支只判 `!_launch.IsRunning`
（它们天然不新鲜，用文字写明「上一请求」而不是靠过期灰掉）。

**限定词放小字行**：数值行只放 `{p:F1} tok/s` / `{d:F1} %`，`上一请求 · 101/102`、`1,177 tok`
放 note。数值行加长会被 `AutoEllipsis` 截成 `99.0 %（上一请...`。

**存活时间**：`_launch.Uptime is { } up` → 绿色 `Fmt(up)` + note `启动于 {st:HH:mm:ss}`；否则 `—` + note `服务未运行`。
数据源是 `LauncherService.StartedAt`/`Uptime`（**面板不自己数秒**）。

**副标题**（诚实措辞）：`s.CpuTempC == null && s.CpuPowerW == null` 时追加
`" · CPU 温度/功耗需以管理员运行（依赖 PawnIO 驱动）"`。

**主窗接线**（`MainForm.cs`）：`OnMonitorClick` 非模态单实例（`_monitorForm is { IsDisposed: false }` 则只置前）；
**与「测速」不同，面板不依赖服务** —— 未启动也能看 CPU/内存/GPU，故不加 `IsRunning` 前置判据。
`_selEngine?.ModelFormat ?? string.Empty` 传给 `MonitorForm`。底栏按钮顺序（右起）：
`StartBtn` 110 / `StopBtn` 76 / `MonitorBtn` 70 / `BenchBtn` 70，`StatusLbl` 占余下宽度。

**验证方法**：`Control.DrawToBitmap` **会漏画后加入/自绘的控件**（进度条会拍成空白），
必须用 `PrintWindow(hwnd, hdc, 2)`（PW_RENDERFULLCONTENT）抓真窗口；
判定读数是否真的显示要**读控件的 `Label.Text`**，不能靠截图肉眼判断。

---

## 10. 引擎↔模型对应 — 详细逻辑

| 选引擎 | 模型根 | 格式 | 排除 | 结果 |
|---|---|---|---|---|
| `llama_cpp` | `模型目录`（统一） | `.gguf` | `mmproj-`（递归，任意层级） | 只列 llama 模型 |
| `NInfer` | `模型目录`（统一） | `.ninfer` | — | 只列 NInfer 模型 |

- **引擎→模型**：`ModelService.GetModels(cfg.ModelDir, engine)`，`pattern = "*." + engine.ModelFormat`；同一根、递归、按格式过滤。
- **模型→参数**：`Path.ChangeExtension(模型路径, ".txt")`（**换扩展名**，真实文件是 `X.gguf` + `X.txt`，不是 `X.gguf.txt`），再用 `File.Exists` 确认；不存在则 `ParamPath = ""`。
- **模型→显示名**：`Model.Display` = 相对模型根的路径去扩展名（如 `Qwen3.8-27B/huihui/Huihui-...-mtp`）。
  本仓库 `mmproj-Qwen3.8-27B-BF16.gguf`、`mmproj-Qwen3.8-27B-Q5_K-MIX.gguf` 等**在不同子目录重名**，纯文件名无法区分，故必须带父目录。
- **启动**：`(engine, model, param)` 三元组 → `LauncherService.BuildArgs`。

---

## 11. 参数文件约定（本版）

| 项 | 规格 |
|---|---|
| 文件名 | 与模型同名（**换扩展名**为 `.txt`），如 `Qwen3.8-27B-GSQ-RCO-IQ3_S.txt` |
| 位置 | 与模型**同目录** |
| 格式 | 每行 1 个或多个参数；`"..."` 内空格=同一个值；`#` **行首**=注释；空行忽略 |
| 行尾 | 真实文件是 **CRLF + 行尾可能带空格** ⇒ 每个 token 都要 `Trim()` |
| 只读 | 原文件**永不改写**；只在内存里规范化（去 exe 名 / 去模型参数 / 重写路径） |
| 无文件 | **整个改用** `config.json` 的「默认参数」数组（不是叠加！见 §8.1） |
| 编码 | UTF-8 |
| 首 token | 若第 1 个 token 是引擎 exe 主名（`llama-server` / `ninfer-serve`）则删掉（真实 `.txt` 第 1 行是完整命令行） |
| 模型参数 | 剔除 `-m` / `--model` / `--hf` / `-hf` **及其值**，以及裸的 `.gguf`/`.ninfer` 路径 —— 模型永远由 UI 选中项决定 |
| 保留的路径参数 | `--mmproj` / `--chat-template-file` / `--grammar-file` / `--prompt-file` / `--lora` / `--lora-scaled` / `--draft-model` / `--model-draft` **连值一起保留**（并重写路径） |
| 路径重写 | 绝对路径按**相对尾**在 `模型目录` / `模板目录` 下匹配；命中→替换为真实路径；未命中→原样保留 + 记警告 |

> **默认参数**（来源见 §4）：`llama_cpp` = `--host 127.0.0.1 --port 24548 -ngl 99 -c 4096 -t 8`；
> `NInfer` = `--host 127.0.0.1 --port 8080 --host-kv-mib 2048 --host-state-slots 2 --max-context 195000 --kv-capacity auto --kv-dtype nvfp4 --max-concurrency 1 --spec dflash2 --draft-tokens 3 --lm-head-draft --wddm-evictable-budget --cors`。
> 旧 `.txt` 里那些 `C:\llama.cpp\...` 路径在本机**已经不存在**，所以路径重写是必须的，不是可选优化。

---

## 12. 错误处理

| 场景 | 处理 |
|---|---|
| `config.json` 缺失 | `Warnings` 记录，按空配置继续（引擎列表空 + UI 提示），**不抛异常** |
| `config.json` 解析失败 | 同上（catch + 提示） |
| 引擎 exe 不存在 | 该引擎不列入列表，`EngineService.Warnings` 说明原因 |
| 同名 exe 命中多个 | 取全路径**字典序第一个**（确定性）+ 警告提示用 `exe路径` 明确指定 |
| `exe路径` 写了但不存在 | 警告 + 回退到按 `exe名` 搜索 |
| 模型目录为空 | UI 空态（"该引擎下未找到 *.<格式> 模型"） |
| 参数文件缺失 | 用引擎默认参数；参数卡明确写出"无同名 .txt → 使用默认参数" |
| 参数文件读失败 | 视作无（`HasFile = false`）→ 改用默认参数 + 警告，不 crash |
| 路径重写未命中且文件不存在 | 原样保留 + `Param.Warnings` 提示"启动可能失败" |
| 模型文件不存在（启动时） | `Start` 返回 false + 明确文案，UI 恢复按钮 |
| 启动异常 | catch 后返回 false + 文案，UI 恢复按钮 |
| 已有引擎在运行 | 拒绝第二次启动（"已有引擎在运行，请先停止。"） |
| 进程退出 | 日志写退出码；`Exited` → UI 恢复按钮 |
| `taskkill` 失败 | 吞掉异常，改用 `Kill(entireProcessTree: true)` 兜底 |
| 关闭窗口时引擎仍在跑 | 弹框确认；确认则先 `Stop()` 再退出 |

---

## 13. 测试计划（**历史记录**：`Tests/` 零 NuGet 手写断言 + 退出码）

> 注（2026-09-24）：单测工程 `Tests/` 已按用户要求从仓库移除；本节保留为设计记录，**不代表当前工程结构**。
> 当前交付判据 = `dotnet build LlmLauncher/LlmLauncher.csproj` 0 警告 0 错误 + 功能验证（AGENTS.md 硬性规定）。

### 13.1 形态
`LlmLauncher/Tests/Tests.csproj` 是**零包引用**的控制台程序（`OutputType=Exe`、`net10.0-windows`、`UseWindowsForms=true`、
`ProjectReference` 指父工程），不引 xunit / MSTest / VSTest —— 当时的设计取舍是「项目卖点 = 零 NuGet」。
（**该工程已移除**；2026-10-10 起主工程本身也不再是零 NuGet，见 §8.6。）

```
dotnet run --project LlmLauncher/Tests/Tests.csproj
```
**退出码 0 = 全绿**（有失败则打印失败用例并返回非 0）。这就是 AGENTS.md 硬性规定 2 里"交付前必须通过"的命令。

### 13.2 `TestRunner.cs`（极简骨架，可照抄）
```csharp
using System;
using System.Collections.Generic;

namespace Tests;

/// <summary>零依赖测试运行器：注册用例 → 全跑 → 汇总 → 退出码。</summary>
public static class TestRunner
{
    private static readonly List<(string Name, Action Body)> Cases = new();
    private static int _failed;

    public static void Case(string name, Action body) => Cases.Add((name, body));

    public static int RunAll()
    {
        foreach (var (name, body) in Cases)
        {
            try { body(); Console.WriteLine($"[PASS] {name}"); }
            catch (Exception ex)
            {
                _failed++;
                Console.WriteLine($"[FAIL] {name}\n       {ex.Message}");
            }
        }
        Console.WriteLine(_failed == 0 ? $"全部通过（{Cases.Count}）" : $"失败 {_failed} / {Cases.Count}");
        return _failed == 0 ? 0 : 1;
    }
}

/// <summary>手写断言。</summary>
public static class Check
{
    public static void True(bool cond, string msg)
    {
        if (!cond) throw new Exception(msg);
    }

    public static void Equal<T>(T expected, T actual, string msg)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception($"{msg}：期望 <{expected}>，实际 <{actual}>");
    }

    public static void Seq(IEnumerable<string> expected, IEnumerable<string> actual, string msg)
        => Equal(string.Join(" | ", expected), string.Join(" | ", actual), msg);
}
```
```csharp
// Tests/Program.cs
using Tests;

EngineServiceTests.Register();
ModelServiceTests.Register();
ParamServiceTests.Register();
LauncherServiceTests.Register();
return TestRunner.RunAll();
```
> 父 csproj 已加 `InternalsVisibleTo`（§2），所以 `Tokenize` / `StripModelArgs` / `ResolveByTail` 这些 `internal` 纯函数能直接测。

### 13.3 用例清单（阶段 1：纯逻辑，全部离线可跑）
| 测试类 | 用例 |
|---|---|
| `EngineServiceTests` | ① 两引擎都列（exe 都存在）；② exe 不存在 → 不列 + `Warnings` 有原因；③ 同名 exe 多个 → 取字典序第一个 + `ambiguous`；④ `exe路径` 优先于搜索 |
| `ModelServiceTests` | ① 按 `Engine` 格式过滤（gguf/ninfer 各一次）；② **递归**枚举到子目录；③ `mmproj-` 前缀排除；④ `X.gguf` 配 `X.txt` 命中同名参数（**换扩展名**，不是 `X.gguf.txt`）；⑤ 无同名 `.txt` → `ParamPath` 为空；⑥ `Display` 含父目录、去扩展名、`/` 分隔 |
| `ParamServiceTests` | ① 引号内空格 = 一个 token；② `#` 行首整行忽略、空行忽略、行尾空格被 `Trim`；③ 首 token 是 `llama-server.exe` → 删除；④ `-m "旧路径.gguf"` 被剔除（连值）；⑤ `--mmproj "旧路径.gguf"` **被保留**且路径重写；⑥ `ResolveByTail` 处理含盘符的 `C:\llama.cpp\a\b\x.gguf` → 命中 `<root>\...\a\b\x.gguf`；⑦ 未命中且文件不存在 → 原样保留 + `Warnings` |
| `LauncherServiceTests` | ① llama：`-m` + 模型路径 + `.txt` 参数；② llama 无 `.txt`：`-m` + 模型路径 + **默认参数**；③ NInfer：位置参数（无 `-m`）+ 默认参数；④ NInfer **绝不出现 `--model-id`**（除非 `.txt` 显式写）；⑤ 有 `.txt` 时**不叠加**默认参数（不出现两次 `--port`） |
| `ConfigServiceTests` | ① 缺 `config.json` → 空配置 + `Warnings`，不抛；② 相对路径按 `AppRoot` 展开（传临时目录）；③ `模型格式` 带点/大写被 `Normalize` 成小写无点 |

> **测试数据**：用例自己在临时目录里造假的 `engines/`、`models/`（含嵌套子目录、重名 `mmproj-*.gguf`）、`models/templates/`，跑完删掉。
> **不需要真engines/真模型**：命令构建只拼字符串、不启动进程；真机验证放在 §15 第 11 步。

---

## 14. 风险与对策

| 风险 | 对策 |
|---|---|
| `.txt` 里写着旧模型的 `-m`，把 UI 选中的模型顶掉 | §7 剔除模型参数（实测：重复 `-m` 是"后值盖前值"） |
| 默认参数与 `.txt` 叠加导致重复 `--host/--port` | 二选一，不叠加（与 `llamacpp-start.bat` 一致） |
| 路径重写误命中（同名文件很多） | 只按**相对尾**（含父目录）匹配 + 要求 `File.Exists`；未命中保持原样 + 警告 |
| `mmproj-*.gguf` 被当成模型 / `--mmproj` 被剔成悬空 | 前缀排除；`PathValueFlags` 连值保留（§7） |
| NInfer `--model-id` | 默认不传，读 `.ninfer` 内置；仅 `.txt` 显式写才覆盖 |
| 两个 `ninfer-serve.exe` 无法靠搜索决定 | `config.json` 的 `exe路径` 显式钉死 + 命中多个时警告 |
| 路径基准搞错（旧版用了不存在的 `AppContext.ExecutablePath`） | 统一 `AppContext.BaseDirectory` + `config.json` 唯一一份、运行时向上定位 |
| 双份 `config.json`（源文件 + 输出目录副本）导致改了不生效 | 去复制，`ConfigService.FindRoot` 只认第一份命中的 `config.json` |
| 大模型首启动慢 / 看不到进度 | 异步 + 流式日志（`BeginOutputReadLine`） |
| 进程树未清（llama-server 会有子进程） | `taskkill /F /T` + `Kill(entireProcessTree: true)` 兜底 |
| 跨线程改控件 | 事件统一经 `Ui()` → `BeginInvoke`（§9） |
| 端口冲突 | `config.json` 改默认端口 |
| 中文路径/文件名 | 全程 UTF-8；`ArgumentList` 自动处理引号与空格 |
| CPU 温度/功耗在管理员下也读不到（PawnIO 通道不通） | `LibreHardwareMonitorLib` **≥0.9.6**（0.9.5 用 `\\.\PawnIO` 打不开 PawnIO 2.x）；仍为 0 则更新 PawnIO 驱动；面板不显示 0 只显示 `—`（§8.6） |
| 传感器读不到被当成 0 展示 | `SystemSampler` 读不到一律 `null`；CPU 温度/功耗加 `>0` 守卫（LHM 通道不通时返回 **0 而非 null**）（§8.6） |
| 面板把「上一请求」的 prefill/draft 冒充实时 | `LiveGenParser.Freshness` 区分 Live / LastRequest，面板分别措辞（§8.7） |
| 死进程的读数挂在面板上 | 三块实时瓷砖统一 `!_launch.IsRunning` 守卫，服务一停立刻撤下（§9.4） |
| 进度条空槽被读成「0%」 | 只画有天然上限的 6 项，其余整条 `Visible = false`（§9.4） |
| 自绘控件截图空白导致误判功能失效 | 用 `PrintWindow(..., 2)` 抓真窗口 + 读控件 `Text`，不用 `DrawToBitmap`（§9.4） |
| 非 NVIDIA 机器无 GPU 传感器 | `Available` 只看 CPU/内存；GPU 项显示 `—`，不抛异常（§8.6） |
| 文档与实现漂移 | 本文所有说法都标了实测来源；实现时若冲突，**先改代码跑通，再回改文档** |

---

## 15. 实现顺序（逐文件，每步一次提交）

| 步 | 文件 | 完成判据 |
|---|---|---|
| 1 | `LlmLauncher.csproj` | `dotnet build` 通过 |
| 2 | `Data/Engine.cs` `Model.cs` `Param.cs` | 编译通过 |
| 3 | `config.json` + `Core/ConfigService.cs` | 缺/坏配置不抛异常 |
| 4 | `Core/EngineService.cs` | 两引擎能列出；缺 exe 有警告 |
| 5 | `Core/ModelService.cs` | 递归 + 格式过滤 + `mmproj-` 排除 |
| 6 | `Core/ParamService.cs` | 引号/注释/去 exe 名/去模型参数/路径重写 |
| 7 | `Core/LauncherService.cs` | `BuildArgs` 两引擎都正确 |
| 8 | `Tests/`（零包引用 runner + 测试类） | `dotnet run --project LlmLauncher/Tests/Tests.csproj` 退出码 0 |
| 9 | `MainForm.cs` + `MainForm.Designer.cs` | 四区可用；选引擎→模型→参数卡；确认框显示真实命令 |
| 10 | `Program.cs` | 能开窗 |
| 11 | 集成验证（真实引擎 + 真实模型） | 两引擎各起停一次；日志流式；停止后进程树清干净 |

> 遵守 AGENTS.md：**每步一次 commit**（可独立回滚）；**代码与对应测试同一次提交**；第 8 步的命令在交付前必须退出码 0。

### 15.1 批次执行计划（一批次一会话，避免上下文过载）

上述 11 步拆成 **7 个批次**顺序执行，每批在独立会话中进行；**每批只读本文档对应章节**（行号以本节编写时版本为准），代码块照抄。每步一次 commit；按 AGENTS.md 规定测试与代码同批提交，因此 **Tests 工程骨架前移到第 3 步建立**，各服务测试类随该服务同批提交，第 8 步相应改为「补齐 LauncherServiceTests + 全绿验证」。

| 批次 | 步 | 文件 | 读本章节（行号） | 完成判据 |
|---|---|---|---|---|
| 1 | 1–2 | `LlmLauncher.csproj`；`Data/Engine.cs` `Model.cs` `Param.cs` | §2、§3（51–205） | `dotnet build` 通过 |
| 2 | 3–4 | `config.json` + `Core/ConfigService.cs`；`Tests/Tests.csproj` + `TestRunner.cs` 骨架；`Core/EngineService.cs` + 对应测试 | §4、§5、§13（206–447、1272–1357） | 缺/坏配置不抛异常；两引擎能列出，缺 exe 有警告 |
| 3 | 5 | `Core/ModelService.cs` + ModelServiceTests | §6（448–514） | 递归扫描 + 格式过滤 + `mmproj-` 排除 |
| 4 | 6 | `Core/ParamService.cs` + ParamServiceTests | §7（515–743） | 引号/注释/去 exe 名/去模型参数/路径重写全部正确 |
| 5 | 7–8 | `Core/LauncherService.cs` + LauncherServiceTests | §8、§16（744–949、1398–1424） | `BuildArgs` 与 §16 参考表一致；`dotnet run --project LlmLauncher/Tests/Tests.csproj` 退出码 0 |
| 6 | 9–10 | `MainForm.cs` + `MainForm.Designer.cs`；`Program.cs` | §9（950–1212） | 四区可用；确认框显示真实命令；能开窗 |
| 7 | 11 | 集成验证（无新文件；修复单独提交） | §12、§15 | 两引擎各起停一次；日志流式；停止后进程树清干净 |

> 每批体量约 1–2 个源文件 + 一份测试类，单轮上下文可容纳。批次 5 结束时 Tests 必须全绿（退出码 0）；批次 7 功能验证通过才算整体交付。

---

## 16. 命令构建参考表（用本机真实文件，照抄可验证）

**① llama_cpp + 真实 `.txt`**（`models/.../Qwen3.8-27B-GSQ-RCO-IQ3_S-mtp/`；路径已重写、模型参数已剔除）：
```
引擎\llama-b10956-bin-win-cuda-13.3-x64\llama-server.exe
  -m "模型\models\Qwen3.8-27B\Qwen3.8-27B-GSQ-RCO-IQ3_S-mtp\Qwen3.8-27B-GSQ-RCO-IQ3_S-mtp.gguf"
  --mmproj "模型\models\Qwen3.8-27B\...\mmproj-Qwen3.8-27B-BF16.gguf"
  -c 80000 -ngl 99 --threads 6 --host 127.0.0.1 --port 24548 --jinja
  --chat-template-file "模型\templates\chat_template.jinja" ...
```
> `-m` 只出现**一次**（由启动器加）；`.txt` 里指向旧模型的那个 `-m` 已被剔除。

**② llama_cpp，无 `.txt`**（默认参数来自 `llamacpp-start.bat`）：
```
llama-server.exe -m "<模型.gguf>" --host 127.0.0.1 --port 24548 -ngl 99 -c 4096 -t 8
```

**③ NInfer，无 `.txt`**（`bonsai2-27b-ternary.ninfer` 旁边确实没有 `.txt`；默认参数来自 `ninfer_start.bat`）：
```
引擎\ninfer\build-vision\apps\ninfer-serve.exe
  "模型\models\Qwen3.8-27B\bonsai2-27b-ternary.ninfer"
  --host 127.0.0.1 --port 8080 --host-kv-mib 2048 --host-state-slots 2 --max-context 195000
  --kv-capacity auto --kv-dtype nvfp4 --max-concurrency 1 --spec dflash2 --draft-tokens 3
  --lm-head-draft --wddm-evictable-budget --cors
```
> **无** `--model-id`（引擎读 `.ninfer` 内置 id）；**无** env 注入（真实 bat 没设 `CUDA_VISIBLE_DEVICES`）。
> 上面的换行只为阅读，实际是**一行**。

---

## 17. 已定（用户已答）

1. **引擎**：✅ llama_cpp + NInfer，都要启动。
2. **模型格式**：✅ `.gguf` + `.ninfer`，都要扫（统一根、递归）。
3. **.NET**：✅ 本机 .NET 10（10.0.401）；TFM 用 `net10.0-windows`。
4. **工程命名**：✅ `LlmLauncher`。
5. **参数**：✅ 同名 `.txt`，只读（原文件不改写，只在内存规范化）；**引号感知 + 去 exe 名 + 去模型参数 + 路径重写**；无 → **改用**默认参数。
6. **引擎↔模型对应**：✅ 选引擎后按格式过滤。
7. **NInfer model-id**：✅ 默认读 `.ninfer` 内置；仅 `.txt` 显式写 `--model-id` 才覆盖。
8. **测试**：✅ 零 NuGet —— `Tests/` 零包引用控制台程序，手写断言 + 退出码（不用 xunit / `dotnet test`）。
9. **目录**：✅ 两引擎放 `engines/`；两格式放 `models/`；模板放 `models/templates/`。
10. **默认参数来源**：✅ 取本机真实 bat —— `engines/llama-b10956-bin-win-cuda-13.3-x64/llamacpp-start.bat` 与 `engines/ninfer/build-vision/ninfer_start.bat`（**不是** `start_4090.bat`，那个模型本机没有）。
11. **性能监控（2026-10-10）**：✅ 参考 `denjhang/llama-monitor` 但**只做「电脑性能 + 面板读数」**，不移植其 tee 代理 /
    live-gen 落盘 / 复活狗 / 上下文占用率；✅ **放行打破零 NuGet**，引 `LibreHardwareMonitorLib` 0.9.6；
    ✅ 面板含实时 tok/s、prefill 速度、draft 命中、模型存活时间；✅ 进度条只画有天然上限的项；
    ⏳ **CPU 温度在管理员下能否显示待用户实测**（本机 PawnIO 2.0.1.0 + LHM 0.9.6）。

**下一步（历史记录）**：原计划按 §15 顺序实现阶段 1（核心只读服务 + 零 NuGet 单测），每步一次 commit。
该计划早已完成；`Tests/` 步骤已随工程移除而失效 —— **当前唯一未决项是 CPU 温度在管理员下能否显示**（见 §17.11）。
> **注**：§15 与 §13 里的 `Tests/` 步骤是**历史记录**（该工程已于 2026-09-24 移除），当前不再适用；
> 现在的前置条件是 `dotnet build LlmLauncher/LlmLauncher.csproj` 0 警告 0 错误（见 AGENTS.md 硬性规定）。

> AI生成