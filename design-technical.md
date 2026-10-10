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
```csharp
using System.Collections.Generic;

namespace LlmLauncher.Data;

/// <summary>引擎：由 config.json 的「引擎」节 + EngineService 搜索补全。</summary>
public sealed class Engine
{
    /// <summary>引擎标识："llama_cpp" / "NInfer"（与 config.json 键一致）</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>显示名："llama.cpp" / "NInfer"</summary>
    public string Display { get; init; } = string.Empty;

    /// <summary>模型格式："gguf" / "ninfer"（小写，不含点）</summary>
    public string ModelFormat { get; init; } = string.Empty;

    /// <summary>可执行文件绝对路径。config 显式指定优先；否则按 exe 名递归搜索</summary>
    public string BinaryPath { get; init; } = string.Empty;

    /// <summary>引擎 exe 主名（去扩展名），用于剔除 .txt 首行里的 exe 名（llama-server / ninfer-serve）</summary>
    public string BinaryName { get; init; } = string.Empty;

    /// <summary>传模型用的 flag：llama 是 "-m"；NInfer 是 ""（位置参数）。来自 config.json</summary>
    public string ModelArgFlag { get; init; } = string.Empty;

    /// <summary>引擎默认参数（**无同名 .txt 时**才用；来自 config.json）</summary>
    public IReadOnlyList<string> DefaultArgs { get; init; } = new List<string>();
}
```

### 3.2 `Data/Model.cs`
```csharp
namespace LlmLauncher.Data;

/// <summary>模型。</summary>
public sealed class Model
{
    /// <summary>显示名：相对 `models` 根的路径（去扩展名）。
    /// 用相对路径而非纯文件名 —— 真实仓库里 `mmproj-*.gguf` 等文件在子目录中重名，纯文件名无法区分。</summary>
    public string Display { get; init; } = string.Empty;

    /// <summary>模型文件绝对路径</summary>
    public string Path { get; init; } = string.Empty;

    // 格式由 engine.ModelFormat 决定，Model 自身不再重复存储

    /// <summary>同名 .txt 的绝对路径（= 模型路径换扩展名为 .txt）；不存在则为空</summary>
    public string ParamPath { get; init; } = string.Empty;

    public bool HasParamFile => !string.IsNullOrEmpty(ParamPath);
}
```

### 3.3 `Data/Param.cs`（规范化结果）
```csharp
using System.Collections.Generic;

namespace LlmLauncher.Data;

/// <summary>参数文件读取 + 规范化结果。</summary>
public sealed class Param
{
    /// <summary>规范化后的参数 token：引号已解析、绝对路径已重写、exe 名与模型参数已剔除。真正用于拼命令的就是它</summary>
    public List<string> Args { get; init; } = new();

    /// <summary>被重写的路径："旧 → 新"（UI 提示用）</summary>
    public List<string> Rewritten { get; init; } = new();

    /// <summary>无法解析的绝对路径等警告（UI 提示用）</summary>
    public List<string> Warnings { get; init; } = new();

    /// <summary>来源 .txt 绝对路径；无同名 .txt 时为空。
    /// **可写**（不是 init）：读取失败时要清空它，让 `HasFile` 变回 false、改用默认参数。</summary>
    public string SourceFile { get; set; } = string.Empty;

    public bool HasFile => !string.IsNullOrEmpty(SourceFile);
}
```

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

```csharp
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LlmLauncher.Core;

/// <summary>config.json 的强类型映射。</summary>
public sealed class Config
{
    [JsonPropertyName("引擎目录")] public string EngineDir { get; set; } = string.Empty;
    [JsonPropertyName("模型目录")] public string ModelDir { get; set; } = string.Empty;
    [JsonPropertyName("模板目录")] public string TemplateDir { get; set; } = string.Empty;
    [JsonPropertyName("引擎")]     public Dictionary<string, EngineConfig> Engines { get; set; } = new();
    [JsonPropertyName("模型")]     public Dictionary<string, ModelConfig>  Models  { get; set; } = new();
    [JsonPropertyName("测速")]     public BenchmarkConfig Benchmark { get; set; } = new();
}

public sealed class ModelConfig
{
    [JsonPropertyName("环境变量")] public Dictionary<string, string> EnvVars { get; set; } = new();
}

/// <summary>「测速」节点：见 §4.1 后补规格与 §8.5；语料生成在 CorpusGen（数数字/随机四位数/散文）。</summary>
public sealed class BenchmarkConfig
{
    [JsonPropertyName("prompt")]          public string Prompt { get; set; } = string.Empty;
    [JsonPropertyName("maxTokens")]       public int MaxTokens { get; set; } = 1000;
    [JsonPropertyName("model")]           public string Model { get; set; } = string.Empty;
    [JsonPropertyName("reasoningEffort")] public string ReasoningEffort { get; set; } = "none";
    [JsonPropertyName("rounds")]          public int Rounds { get; set; } = 3;
    [JsonPropertyName("timeoutSeconds")]  public int TimeoutSeconds { get; set; } = 300;
    /// <summary>bench-history.csv 只保留最近多少次运行（0 = 不裁）。</summary>
    [JsonPropertyName("historyRuns")]     public int HistoryRuns { get; set; } = 10;
}

public sealed class EngineConfig
{
    [JsonPropertyName("显示名")]   public string Display { get; set; } = string.Empty;
    [JsonPropertyName("模型格式")] public string ModelFormat { get; set; } = string.Empty;   // gguf / ninfer
    [JsonPropertyName("exe名")]    public string ExeName { get; set; } = string.Empty;       // 搜索用：llama-server.exe
    [JsonPropertyName("exe路径")]  public string ExePath { get; set; } = string.Empty;       // 显式指定则优先；可留空
    [JsonPropertyName("模型参数")] public string ModelArgFlag { get; set; } = string.Empty;  // "-m" 或 ""（位置参数）
    [JsonPropertyName("默认参数")] public List<string> DefaultArgs { get; set; } = new();
}

public sealed class ConfigService
{
    private static readonly JsonSerializerOptions Options = new()
    {
        ReadCommentHandling = JsonCommentHandling.Skip,  // 允许 config.json 写 // 注释
        AllowTrailingCommas = true,
    };

    /// <summary>路径基准 = 含 config.json 的目录（相对路径按它展开）；测试可注入临时目录</summary>
    public string AppRoot { get; }

    /// <summary>读取结果（读失败时是空配置 + Warnings，不抛异常）</summary>
    public Config Current { get; }

    /// <summary>配置缺失 / 解析失败等警告（UI 提示用）</summary>
    public List<string> Warnings { get; } = new();

    public string ConfigPath => Path.Combine(AppRoot, "config.json");

    public ConfigService(string? appRoot = null)
    {
        AppRoot = string.IsNullOrWhiteSpace(appRoot) ? FindRoot(AppContext.BaseDirectory) : appRoot;
        Current = Load();
    }

    /// <summary>定位**唯一一份** config.json：exe 所在目录优先（发布态），
    /// 否则从 exe 目录逐级向上找（开发态 exe 在 bin/ 下，配置留在工程目录）。
    /// 都没找到则回退 startDir —— Load() 会给出「未找到配置文件」警告。</summary>
    internal static string FindRoot(string startDir)
    {
        for (var dir = new DirectoryInfo(startDir); dir != null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "config.json")))
                return dir.FullName;
        }
        return startDir;
    }

    private Config Load()
    {
        if (!File.Exists(ConfigPath))
        {
            Warnings.Add($"未找到配置文件：{ConfigPath}");
            return new Config();
        }

        Config cfg;
        try
        {
            cfg = JsonSerializer.Deserialize<Config>(File.ReadAllText(ConfigPath), Options) ?? new Config();
        }
        catch (Exception ex)
        {
            Warnings.Add($"config.json 解析失败（已按空配置继续）：{ex.Message}");
            return new Config();
        }

        cfg.EngineDir   = Resolve(cfg.EngineDir);
        cfg.ModelDir    = Resolve(cfg.ModelDir);
        cfg.TemplateDir = Resolve(cfg.TemplateDir);
        foreach (var kv in cfg.Engines)
        {
            kv.Value.ExePath = Resolve(kv.Value.ExePath);
            kv.Value.ModelFormat = Normalize(kv.Value.ModelFormat);
        }
        return cfg;
    }

    /// <summary>"gguf" / ".GGUF" → "gguf"；空串保持空。</summary>
    public static string Normalize(string format) =>
        string.IsNullOrWhiteSpace(format) ? string.Empty
        : format.Trim().TrimStart('.').ToLowerInvariant();

    /// <summary>相对路径按 AppRoot 展开成绝对路径；空串原样返回。</summary>
    public string Resolve(string s) =>
        string.IsNullOrWhiteSpace(s) ? string.Empty
        : Path.IsPathRooted(s) ? s
        : Path.GetFullPath(Path.Combine(AppRoot, s));
}
```

---

## 5. 引擎服务（`EngineService.cs`）

### 5.1 逻辑：exe 定位（config 显式优先，否则确定性搜索）
> 旧版 `FindBinary` 用"多层目录循环 + 后覆盖"选 exe：既漏掉 `引擎目录` 根层，又是**不确定**的
> —— 本仓库 `engines/ninfer/` 下正好有两个 `ninfer-serve.exe`（`build/apps` 与 `build-vision/apps`），
> 谁生效取决于枚举顺序。现在改成"收集全部命中 → 排序 → 取第一个 + 报警告"。

```csharp
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LlmLauncher.Data;

namespace LlmLauncher.Core;

/// <summary>把 config.json 的「引擎」节点变成 Engine 列表（补全 exe 路径）。</summary>
public sealed class EngineService
{
    /// <summary>最近一次 GetEngines 产生的警告（exe 缺失 / 命中多个 / 目录不存在），供 UI 提示</summary>
    public List<string> Warnings { get; } = new();

    public List<Engine> GetEngines(Config cfg)
    {
        Warnings.Clear();
        var res = new List<Engine>();

        if (cfg.Engines.Count == 0)
        {
            Warnings.Add("config.json 的「引擎」节点为空");
            return res;
        }
        if (string.IsNullOrWhiteSpace(cfg.EngineDir) || !Directory.Exists(cfg.EngineDir))
            Warnings.Add($"引擎目录不存在：{cfg.EngineDir}");

        // 按引擎名排序 → UI 里顺序稳定可预期
        foreach (var kv in cfg.Engines.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            var name = kv.Key;
            var ec = kv.Value;
            var bin = ResolveBinary(cfg, name, ec);
            if (bin == null)
            {
                Warnings.Add($"引擎 {name}：未找到 {ec.ExeName}，不列入列表");
                continue;
            }

            res.Add(new Engine
            {
                Name         = name,
                Display      = string.IsNullOrWhiteSpace(ec.Display) ? name : ec.Display,
                ModelFormat  = ec.ModelFormat,
                BinaryPath   = bin,
                BinaryName   = Path.GetFileNameWithoutExtension(bin),
                ModelArgFlag = ec.ModelArgFlag,
                DefaultArgs  = ec.DefaultArgs,
            });
        }
        return res;
    }

    /// <summary>exe 定位：<c>exe路径</c> 优先；否则在 引擎目录 下按 <c>exe名</c> 递归搜索。
    /// 命中多个时取**全路径字典序第一个**（确定性），并记一条 <see cref="Warnings"/>。</summary>
    private string? ResolveBinary(Config cfg, string engineName, EngineConfig ec)
    {
        if (!string.IsNullOrWhiteSpace(ec.ExePath))
        {
            if (File.Exists(ec.ExePath)) return ec.ExePath;
            Warnings.Add($"引擎 {engineName}：exe路径 不存在（{ec.ExePath}），改为按 exe名 搜索");
        }

        if (string.IsNullOrWhiteSpace(ec.ExeName) || !Directory.Exists(cfg.EngineDir))
            return null;

        var hits = Directory
            .EnumerateFiles(cfg.EngineDir, ec.ExeName, SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();

        if (hits.Count == 0) return null;
        if (hits.Count > 1)
        {
            Warnings.Add($"引擎 {engineName}：在 引擎目录 下找到 {hits.Count} 个 {ec.ExeName}，" +
                         $"已取字典序第一个：{hits[0]}；请在 config.json 用 exe路径 明确指定。");
        }
        return hits[0];
    }
}
```
> **exe 不存在** → 该引擎不进入列表，并在 `Warnings` 里说明原因（UI 显示）。

---

## 6. 模型服务（`ModelService.cs`）— 引擎↔模型对应

### 6.1 逻辑：**同一模型根**，**递归**，按**格式**过滤
```csharp
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LlmLauncher.Data;

namespace LlmLauncher.Core;

/// <summary>模型枚举 + 引擎对应。</summary>
public sealed class ModelService
{
    /// <summary>列出某引擎可用的模型：在同一模型根下递归扫描，按引擎格式过滤。</summary>
    public List<Model> GetModels(string modelRoot, Engine engine)
    {
        var res = new List<Model>();
        if (engine == null || string.IsNullOrWhiteSpace(engine.ModelFormat)) return res;
        if (string.IsNullOrWhiteSpace(modelRoot) || !Directory.Exists(modelRoot)) return res;

        var pattern = "*." + engine.ModelFormat;   // *.gguf / *.ninfer

        foreach (var f in Directory.EnumerateFiles(modelRoot, pattern, SearchOption.AllDirectories))
        {
            var baseName = Path.GetFileNameWithoutExtension(f);
            if (string.IsNullOrWhiteSpace(baseName)) continue;

            // 视觉辅助模型 mmproj-*.gguf 不是可启动模型，排除
            if (baseName.StartsWith("mmproj-", StringComparison.OrdinalIgnoreCase)) continue;

            // 同名 .txt = **换扩展名**（真实文件是 X.gguf 配 X.txt，不是 X.gguf.txt）
            var txt = Path.ChangeExtension(f, ".txt");

            res.Add(new Model
            {
                Display   = ToDisplay(modelRoot, f),
                Path      = f,
                ParamPath = File.Exists(txt) ? txt : string.Empty,
            });
        }

        return res.OrderBy(m => m.Display, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>显示名 = 相对模型根、去扩展名的路径（`/` 分隔）。
    /// 用相对路径而不是纯文件名 —— 同名文件分布在不同子目录时才能区分。</summary>
    private static string ToDisplay(string modelRoot, string filePath)
    {
        var relDir = Path.GetRelativePath(modelRoot, Path.GetDirectoryName(filePath) ?? string.Empty)
                         .Replace('\\', '/');
        var name = Path.GetFileNameWithoutExtension(filePath);
        return relDir == "." || relDir.Length == 0 ? name : relDir + "/" + name;
    }
}
```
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
```csharp
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using LlmLauncher.Data;

namespace LlmLauncher.Core;

/// <summary>同名 .txt 读取 + 规范化。只读，绝不写回文件。</summary>
public sealed class ParamService
{
    /// <summary>"取路径值"的 flag：它后面那个 token 是路径，必须连值一起保留；
    /// `mmproj-*.gguf` 同样是 `.gguf`，只按后缀判断会误删。</summary>
    private static readonly string[] PathValueFlags =
    {
        "--mmproj", "--chat-template-file", "--grammar-file", "--prompt-file",
        "--lora", "--lora-scaled", "--draft-model", "--model-draft", "--mmproj-url",
    };

    /// <summary>指向"模型"的 flag：一律剔除（模型由 UI 选中项决定）。</summary>
    private static readonly string[] ModelFlags = { "-m", "--model", "--hf", "-hf" };

    /// <param name="paramPath">同名 .txt 绝对路径；为空或不存在 → 返回"无参数文件"结果（<c>HasFile == false</c>）</param>
    /// <param name="modelRoot">模型根：路径重写目标之一</param>
    /// <param name="templateRoot">模板根：路径重写目标之一</param>
    /// <param name="engine">当前引擎：提供 exe 名（去掉首 token 的 exe 名）与 模型参数 flag</param>
    public Param Read(string paramPath, string modelRoot, string templateRoot, Engine engine)
    {
        var p = new Param();
        if (string.IsNullOrWhiteSpace(paramPath) || !File.Exists(paramPath))
            return p;                       // HasFile == false ⇒ 调用方改用引擎默认参数

        p.SourceFile = paramPath;
        try
        {
            var tokens = new List<string>();
            foreach (var raw in File.ReadAllLines(paramPath))
            {
                var trimmed = raw.Trim();
                if (trimmed.Length == 0) continue;                                // 空行
                if (trimmed.StartsWith("#", StringComparison.Ordinal)) continue;   // 行首注释
                tokens.AddRange(Tokenize(raw));
            }

            var args = StripEngineName(tokens, engine?.BinaryName);
            args = StripModelArgs(args, engine?.ModelArgFlag);
            args = RewritePaths(args, modelRoot, templateRoot, p);
            p.Args.AddRange(args);
        }
        catch (Exception ex)
        {
            p.Warnings.Add($"参数文件读取失败（已忽略该文件，改用引擎默认参数）：{ex.Message}");
            p.Args.Clear();
            p.SourceFile = string.Empty;    // 视作"无参数文件"，让默认参数生效
        }
        return p;
    }

    /// <summary>引号感知分词：双引号内（含空格）算一个 token，引号去掉；未闭合的引号取到行尾。</summary>
    internal static List<string> Tokenize(string line)
    {
        var list = new List<string>();
        var i = 0;
        while (i < line.Length)
        {
            while (i < line.Length && char.IsWhiteSpace(line[i])) i++;
            if (i >= line.Length) break;

            var sb = new StringBuilder();
            var inQuote = false;
            while (i < line.Length)
            {
                var c = line[i];
                if (c == '"') { inQuote = !inQuote; i++; continue; }
                if (!inQuote && char.IsWhiteSpace(c)) break;
                sb.Append(c);
                i++;
            }
            if (sb.Length > 0) list.Add(sb.ToString());
        }
        return list;
    }

    /// <summary>删除文件开头的引擎 exe 名（真实 .txt 第一行是完整命令行）。</summary>
    private static List<string> StripEngineName(List<string> tokens, string? binaryName)
    {
        if (tokens.Count == 0 || string.IsNullOrWhiteSpace(binaryName)) return tokens;
        var head = Path.GetFileNameWithoutExtension(tokens[0]);
        return string.Equals(head, binaryName.Trim(), StringComparison.OrdinalIgnoreCase)
            ? tokens.Skip(1).ToList()
            : tokens;
    }

    /// <summary>剔除指向"模型"的参数，避免 txt 里的旧模型顶掉 UI 选中模型。</summary>
    private static List<string> StripModelArgs(List<string> tokens, string? modelFlag)
    {
        var modelFlags = new List<string>(ModelFlags);
        if (!string.IsNullOrWhiteSpace(modelFlag)) modelFlags.Add(modelFlag.Trim());

        var res = new List<string>();
        for (var i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];

            // 1) 取路径值的 flag：连值一起保留
            if (PathValueFlags.Any(f => string.Equals(f, t, StringComparison.OrdinalIgnoreCase)))
            {
                res.Add(t);
                if (i + 1 < tokens.Count) res.Add(tokens[++i]);
                continue;
            }

            // 2) 模型 flag：连值一起丢弃
            if (modelFlags.Any(f => string.Equals(f, t, StringComparison.OrdinalIgnoreCase)))
            {
                if (i + 1 < tokens.Count) i++;
                continue;
            }

            // 3) `--model=xxx` 形式
            var eq = t.IndexOf('=');
            if (eq > 0)
            {
                var name = t.Substring(0, eq);
                if (modelFlags.Any(f => string.Equals(f, name, StringComparison.OrdinalIgnoreCase)))
                    continue;
            }

            // 4) 裸位置模型路径（NInfer：`ninfer-serve.exe X.ninfer ...`）
            if (LooksLikeModelPath(t)) continue;

            res.Add(t);
        }
        return res;
    }

    private static bool LooksLikeModelPath(string t) =>
        t.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase) ||
        t.EndsWith(".ninfer", StringComparison.OrdinalIgnoreCase);

    /// <summary>把绝对路径重写到当前配置根目录（规则见 §7.1 第 5 条）。</summary>
    private static List<string> RewritePaths(List<string> tokens, string modelRoot,
                                            string templateRoot, Param param)
    {
        var res = new List<string>(tokens.Count);
        foreach (var tok in tokens)
        {
            if (!LooksLikePath(tok)) { res.Add(tok); continue; }

            var hit = ResolveByTail(tok, modelRoot, templateRoot);
            if (hit != null)
            {
                res.Add(hit);
                if (!string.Equals(hit, tok, StringComparison.OrdinalIgnoreCase))
                    param.Rewritten.Add($"重写路径: {tok} → {hit}");
                continue;
            }

            res.Add(tok);   // 尾匹配失败：存在就合法保留，不存在才警告
            if (!File.Exists(tok) && !Directory.Exists(tok))
                param.Warnings.Add($"路径无法解析（保持原样，启动可能失败）: {tok}");
        }
        return res;
    }

    /// <summary>是否"看起来像路径"：含分隔符，或形如 `C:` 的盘符开头。</summary>
    private static bool LooksLikePath(string t)
    {
        if (t.Length == 0) return false;
        if (t.IndexOf('\\') >= 0 || t.IndexOf('/') >= 0) return true;
        return t.Length >= 2 && t[1] == ':' && char.IsLetter(t[0]);
    }

    /// <summary>按"相对路径尾"匹配：尾段从最多到只剩文件名，逐级 <c>Path.Combine(root, tail)</c> 试 <c>File.Exists</c>；
    /// 多个 root 依次尝试，先到先得。命中返回绝对路径，否则 null。</summary>
    internal static string? ResolveByTail(string path, params string[] roots)
    {
        // 拆段时丢掉盘符（`C:`）与空段，保证拼出来的一定是相对路径
        // —— 否则 Path.Combine(root, "C:\\x") 会丢弃 root，等于没重写。
        var segs = path.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries)
                       .Where(s => !(s.Length == 2 && s[1] == ':'))
                       .ToArray();
        if (segs.Length == 0) return null;

        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;

            for (var k = segs.Length; k >= 1; k--)   // k 由大到小 ⇒ 优先最长（最精确）的尾
            {
                var candidate = Path.Combine(new[] { root }.Concat(segs.Skip(segs.Length - k)).ToArray());
                if (File.Exists(candidate)) return Path.GetFullPath(candidate);
            }
        }
        return null;
    }
}
```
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

```csharp
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using LlmLauncher.Data;

namespace LlmLauncher.Core;

/// <summary>启动引擎、转发日志、停止进程树。</summary>
public sealed class LauncherService : IDisposable
{
    private readonly object _gate = new();
    private Process? _proc;

    /// <summary>子进程每产出一行日志触发。**在后台线程**，UI 必须 Invoke 回主线程（见 §9）</summary>
    public event Action<string>? LogLine;

    /// <summary>子进程退出时触发。**在后台线程**，参数 = 退出代码</summary>
    public event Action<int>? Exited;

    public bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                var p = _proc;
                if (p == null) return false;
                try { return !p.HasExited; }
                catch { return false; }   // 已 Dispose 的 Process：不抛，视为已停（启动竞态兜底）
            }
        }
    }

    /// <summary>拼参数。确认对话框与真正启动**共用这一份**，保证"看到的 = 执行的"。</summary>
    public static List<string> BuildArgs(Engine engine, Model model, Param? param)
    {
        var args = new List<string>();

        // 传模型：llama 用 "-m <path>"；NInfer 的 ModelArgFlag 为空 ⇒ 位置参数 "<path>"
        if (!string.IsNullOrWhiteSpace(engine.ModelArgFlag))
            args.Add(engine.ModelArgFlag);
        args.Add(model.Path);

        // 二选一：有同名 .txt 只用 .txt；没有才用引擎默认参数
        if (param != null && param.HasFile)
            args.AddRange(param.Args);
        else
            args.AddRange(engine.DefaultArgs);

        return args;
    }

    /// <summary>可读命令行（仅为 UI 展示；启动走 ArgumentList）。</summary>
    public static string Preview(Engine engine, Model model, Param? param) =>
        engine.BinaryPath + " " + string.Join(" ", BuildArgs(engine, model, param).Select(Quote));

    private static string Quote(string a) =>
        a.Length > 0 && !a.Any(char.IsWhiteSpace) && a.IndexOf('"') < 0
            ? a
            : "\"" + a.Replace("\"", "\\\"") + "\"";

    public bool Start(Engine engine, Model model, Param? param, out string error)
    {
        error = string.Empty;

        lock (_gate)
        {
            if (_proc != null && !_proc.HasExited)
            {
                error = "已有引擎在运行，请先停止。";
                return false;
            }
        }

        if (!File.Exists(engine.BinaryPath)) { error = $"找不到可执行文件: {engine.BinaryPath}"; return false; }
        if (!File.Exists(model.Path))        { error = $"模型文件不存在: {model.Path}"; return false; }

        var psi = new ProcessStartInfo
        {
            FileName               = engine.BinaryPath,
            UseShellExecute        = false,   // 必须 false，否则拿不到 stdout/stderr
            CreateNoWindow         = true,
            WorkingDirectory       = Path.GetDirectoryName(engine.BinaryPath) ?? Environment.CurrentDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError  = true,
            // 两个引擎都输出 UTF-8；不设则 WinExe 无控制台时按系统 ANSI(936) 解码 → 中文乱码
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding  = System.Text.Encoding.UTF8,
        };
        foreach (var a in BuildArgs(engine, model, param)) psi.ArgumentList.Add(a);

        var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        p.OutputDataReceived += OnOutput;     // DataReceivedEventHandler
        p.ErrorDataReceived  += OnError;
        p.Exited             += OnExited;     // EventHandler

        try
        {
            Append($"[cmd] {Preview(engine, model, param)}");
            if (!p.Start())
            {
                p.Dispose();
                error = "Process.Start 返回 false";
                return false;
            }
            // 先置位 _proc 再 Begin*：子进程即使极快退出，OnExited 也能
            // ReferenceEquals(_proc, p) 命中并置 _proc=null，避免把已 Dispose 的
            // Process 挂到 _proc 上（启动竞态）。
            lock (_gate) { _proc = p; }
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            return true;
        }
        catch (Exception ex)
        {
            // Begin* 可能因子进程已退出而抛：清掉 _proc、dispose p，不留孤儿。
            lock (_gate) { if (ReferenceEquals(_proc, p)) _proc = null; }
            p?.Dispose();
            error = $"启动异常: {ex.Message}";
            return false;
        }
    }

    /// <summary>停止：先 taskkill 杀**整个进程树**（子进程也要清），再兜底 Kill。</summary>
    public void Stop()
    {
        Process? p;
        lock (_gate) { p = _proc; }

        if (p != null)
        {
            try
            {
                if (!p.HasExited)
                {
                    // UseShellExecute 必须 false：true 时不允许重定向，会抛 InvalidOperationException
                    var psi = new ProcessStartInfo
                    {
                        FileName              = Path.Combine(Environment.SystemDirectory, "taskkill.exe"),
                        UseShellExecute       = false,
                        CreateNoWindow        = true,
                        RedirectStandardError = true,
                    };
                    psi.ArgumentList.Add("/F");
                    psi.ArgumentList.Add("/T");
                    psi.ArgumentList.Add("/PID");
                    psi.ArgumentList.Add(p.Id.ToString());
                    using var tk = Process.Start(psi);
                    tk?.WaitForExit(5000);
                }
            }
            catch { /* taskkill 失败不致命，下面还有 Kill */ }

            try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }
        }

        lock (_gate)
        {
            var done = _proc;
            _proc = null;
            done?.Dispose();
        }
    }

    public void Dispose() => Stop();

    private void OnOutput(object? s, DataReceivedEventArgs e) => Append(e.Data);

    private void OnError(object? s, DataReceivedEventArgs e)
    {
        // DataReceivedEventArgs.Data 在**流结束时为 null**。不判空就会拼出非空的
        // "[stderr] "，Append 的空值短路失效 → 日志里每次收流都多一条伪 stderr 行。
        if (string.IsNullOrEmpty(e.Data)) return;
        Append("[stderr] " + e.Data);
    }

    private void OnExited(object? s, EventArgs e)
    {
        var code = -1;
        var p = s as Process;
        try { if (p != null) code = p.ExitCode; } catch { }

        lock (_gate) { if (ReferenceEquals(_proc, p)) _proc = null; }
        p?.Dispose();

        Append($"[done] 进程已退出，退出代码: {code}");
        Exited?.Invoke(code);
    }

    private void Append(string? line)
    {
        if (string.IsNullOrEmpty(line)) return;
        LogLine?.Invoke(line);   // 注意：在后台线程触发；切回 UI 线程由 MainForm 负责
    }
}
```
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

```csharp
using System;
using System.Threading;
using LibreHardwareMonitor.Hardware;

namespace LlmLauncher.Core;

/// <summary>电脑性能采样：后台线程每秒 Update() 一次传感器，UI 只读快照。
/// 读不到的项一律 null，绝不用 0 顶替。</summary>
public sealed class SystemSampler : IDisposable
{
    /// <summary>一帧读数。null = 本机读不到该项。</summary>
    public readonly record struct Snapshot(
        double? CpuLoadPct, double? CpuTempC, double? CpuPowerW,
        double? MemUsedGb, double? MemTotalGb, double? MemLoadPct,
        double? GpuLoadPct, double? GpuMemUsedMib, double? GpuMemTotalMib,
        double? GpuTempC, double? GpuPowerW, string? GpuName,
        bool Available, string? Error);

    private readonly object _gate = new();
    private readonly ManualResetEventSlim _stop = new(false);
    private readonly Thread _thread;
    private Computer? _pc;                                  // 惰性打开：Open() 失败要能重试
    private Snapshot _snap = Fail("正在初始化…");

    public SystemSampler()
    {
        _thread = new Thread(Loop) { IsBackground = true, Name = "sys-sampler" };
        _thread.Start();
    }

    /// <summary>取最近一帧（不阻塞；采样线程没跟上时给的是上一帧）。</summary>
    public Snapshot Read() { lock (_gate) return _snap; }

    private void Publish(Snapshot s) { lock (_gate) _snap = s; }

    private static Snapshot Fail(string error) =>
        new(null, null, null, null, null, null, null, null, null, null, null, null, false, error);

    private void Loop()
    {
        while (!_stop.IsSet)
        {
            if (_pc == null)
            {
                try
                {
                    var pc = new Computer { IsCpuEnabled = true, IsGpuEnabled = true, IsMemoryEnabled = true };
                    pc.Open();
                    _pc = pc;
                }
                catch (Exception ex)
                {
                    Publish(Fail("硬件监控不可用：" + ex.Message));   // 非 NVIDIA / 无驱动也不抛给 UI
                    if (_stop.Wait(5000)) break;                      // 失败后 5s 再试，别空转
                    continue;
                }
            }

            try
            {
                foreach (var hw in _pc.Hardware)
                {
                    hw.Update();
                    foreach (var sub in hw.SubHardware) sub.Update();   // 内存/主板传感器挂在 SubHardware 下
                }
                Publish(Build(_pc));
            }
            catch (Exception ex) { Publish(Fail(ex.Message)); }

            if (_stop.Wait(1000)) break;
        }

        try { _pc?.Close(); } catch { /* 关闭驱动失败无所谓，进程要退了 */ }
    }

    private static Snapshot Build(Computer pc)
    {
        double? cpuLoad = null, cpuTemp = null, cpuPower = null;
        double? memUsed = null, memTotal = null, memLoad = null;
        double? gpuLoad = null, gpuMemUsed = null, gpuMemTotal = null, gpuTemp = null, gpuPower = null;
        string? gpuName = null;

        foreach (var hw in pc.Hardware)
        {
            switch (hw.HardwareType)
            {
                case HardwareType.Cpu:
                    cpuLoad ??= Sensor(hw, SensorType.Load, "CPU Total");

                    // PawnIO 通道不通时 LHM 返回 0 而不是 null（PawnIo.Execute 失败即 return new long[]）。
                    // 0 °C / 0 W 对一颗在跑的 CPU 不可能，按读不到处理，免得把假 0 画成真读数。
                    var t = Sensor(hw, SensorType.Temperature, "Core (Tctl/Tdie)")
                         ?? Sensor(hw, SensorType.Temperature, "Core (Tctl)")
                         ?? Sensor(hw, SensorType.Temperature, "Core (Tdie)");
                    if (t is > 0) cpuTemp ??= t;

                    if (Sensor(hw, SensorType.Power, "Package") is { } pw and > 0) cpuPower ??= pw;
                    break;

                case HardwareType.Memory:
                    // LHM 给两个 Memory 节点：「Virtual Memory」和「Total Memory」（物理）。
                    // 只取物理，否则面板显示的是页面文件大小（本机 11.9/55.6 GB 而非 8.5/31.6 GB）。
                    if (hw.Name != "Total Memory") break;
                    memUsed ??= Sensor(hw, SensorType.Data, "Memory Used");
                    memLoad ??= Sensor(hw, SensorType.Load, "Memory");
                    if (memTotal == null && memUsed is { } used
                        && Sensor(hw, SensorType.Data, "Memory Available") is { } free)
                        memTotal = used + free;
                    break;

                case HardwareType.GpuNvidia:
                case HardwareType.GpuAmd:
                case HardwareType.GpuIntel:
                    gpuName ??= hw.Name;
                    gpuLoad ??= Sensor(hw, SensorType.Load, "GPU Core");
                    gpuTemp ??= Sensor(hw, SensorType.Temperature, "GPU Core");
                    gpuMemTotal ??= Sensor(hw, SensorType.SmallData, "GPU Memory Total");
                    gpuMemUsed ??= Sensor(hw, SensorType.SmallData, "GPU Memory Used");
                    gpuPower ??= Sensor(hw, SensorType.Power, "GPU Package")
                              ?? Sensor(hw, SensorType.Power, "GPU Power");
                    break;
            }
        }

        return new Snapshot(cpuLoad, cpuTemp, cpuPower, memUsed, memTotal, memLoad,
                            gpuLoad, gpuMemUsed, gpuMemTotal, gpuTemp, gpuPower, gpuName,
                            cpuLoad != null || memUsed != null, null);
    }

    /// <summary>按「类型 + 名称」取传感器值。LHM 的 Value 是 float?，NaN 视为读不到。</summary>
    private static double? Sensor(IHardware hw, SensorType type, string name)
    {
        foreach (var s in hw.Sensors)
            if (s.SensorType == type && s.Name == name && s.Value is { } v && !float.IsNaN(v))
                return v;
        return null;
    }

    public void Dispose()
    {
        _stop.Set();
        _thread.Join(3000);   // 等采样线程退出再 Close，避免关驱动句柄时它还在 Update
        try { _pc?.Close(); } catch { }
        _stop.Dispose();
    }
}
```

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

```csharp
using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace LlmLauncher.Core;

/// <summary>从引擎控制台行解析实时读数。全部正则**不 `^` 锚定** —— 引擎行带时间戳 + 级别前缀
/// （早期锚定 `^` 被前缀打空，读数静默退回响应 timings）。</summary>
public sealed class LiveGenParser
{
    /// <summary>读数新鲜度：Live = 引擎周期性打印的实时窗口；LastRequest = 只在该请求结束时打印一次。</summary>
    public enum Freshness { None, Live, LastRequest }

    private static readonly Regex RxLlamaTokS = new(
        @"n_gen\s*=\s*(\d+),\s*tg\s*=\s*([\d.]+)\s*t/s,\s*tg_3s\s*=\s*([\d.]+)\s*t/s", RegexOptions.Compiled);
    private static readonly Regex RxLlamaDraft = new(
        @"draft acceptance\s*=\s*([\d.]+)\s*\(\s*([\d,]+)\s*accepted\s*/\s*([\d,]+)\s*generated\s*\)", RegexOptions.Compiled);
    private static readonly Regex RxLlamaAccept = new(@"accepted\s+(\d+)/(\d+)\s+draft tokens", RegexOptions.Compiled);
    // llama.cpp 的 prefill 只在请求结束行出现（实测 9k token 长 prompt 全程无中间进度行）
    private static readonly Regex RxLlamaPromptEval = new(
        @"prompt eval time\s*=\s*[\d.]+\s*ms\s*/\s*([\d,]+)\s*tokens\s*\(\s*[\d.]+\s*ms per token,\s*([\d.]+)\s*tokens per second\)",
        RegexOptions.Compiled);

    private static readonly Regex RxNInferDecode = new(@"\|\s*decode\s+([\d.]+)\s*tok/s", RegexOptions.Compiled);
    private static readonly Regex RxNInferPrefill = new(
        @"\|\s*prefill\s+([\d.]+)\s*tok/s\s*\(\s*([\d,]+)\s*tok\)", RegexOptions.Compiled);
    private static readonly Regex RxNInferMtp = new(@"mtp accepted\s+([\d,]+)/([\d,]+)", RegexOptions.Compiled);
    private static readonly Regex RxNInferMixed = new(@"mixed speculation accepted\s+([\d,]+)/([\d,]+)", RegexOptions.Compiled);

    private readonly bool _llama;

    public LiveGenParser(string? modelFormat) =>
        _llama = !string.Equals(modelFormat, "ninfer", StringComparison.OrdinalIgnoreCase);

    public double? TokSPerSec { get; private set; }
    public Freshness TokSFreshness { get; private set; } = Freshness.None;
    public DateTime TokSAt { get; private set; }
    public double? PrefillTokSPerSec { get; private set; }
    public Freshness PrefillFreshness { get; private set; } = Freshness.None;
    public DateTime PrefillAt { get; private set; }
    public long? PrefillTokens { get; private set; }
    public double? DraftPct { get; private set; }
    public long? DraftAccepted { get; private set; }
    public long? DraftGenerated { get; private set; }
    public Freshness DraftFreshness { get; private set; } = Freshness.None;

    // 静态构造里跑内嵌样例行自检：格式串对不上就当场抛，别等到面板显示「—」才发现解析器是坏的。
    static LiveGenParser() { /* 见源码：覆盖 llama tg_3s / draft / prefill 与 ninfer decode / prefill / mtp */ }

    public void Feed(string line) { /* 见源码：按 _llama 分派，命中即更新属性与 At 时刻 */ }
}
```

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

```csharp
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using LlmLauncher.Core;
using LlmLauncher.Data;

namespace LlmLauncher;

public partial class MainForm : Form
{
    private const int MaxUiLogLines = 2000;
    private const int LogTrimChunk  = 200;    // 一次多裁几行，摊还掉 RichTextBox 前部删除的搬移成本

    private readonly ConfigService   _cfg    = new();     // 路径基准 = AppContext.BaseDirectory
    private readonly EngineService   _eng    = new();
    private readonly ModelService    _mod    = new();
    private readonly ParamService    _ps     = new();
    private readonly LauncherService _launch = new();
    private BenchForm? _benchForm;             // 测速窗口（非模态，单实例：重复点「测速」只是置前）
    private int _benchRunGen;                  // 引擎启动代数：每次成功 Start 自增
    private int _benchFormGen;                 // 现测速窗创建时的启动代数；不一致 = 窗内口径已过期，须重建

    private List<Engine> _engines = new();
    private List<Model>  _models  = new();
    private Engine? _selEngine;
    private Model?  _selModel;
    private Param?  _selParam;
    private readonly System.Windows.Forms.Timer _copyTimer = new() { Interval = 1200 };
    private int _logLineCount;                // LogBox 当前行数：RichTextBox 没有内建行数上限，只能自己记账
    private bool _stopping;                   // 「停止」重入保护（替代 StopBtn.Enabled=false，原因见 OnStopClick）

    // ---------------- 托盘（关闭可选「缩小到托盘」，引擎继续运行）----------------
    private NotifyIcon? _trayIcon;
    private bool _trayExit;   // true = 从托盘菜单点「退出」，真退出；false = 普通关窗

    // 日志分级配色（对应原型 B 风格）
    private static readonly Color CInfo = Color.FromArgb(154, 164, 178);
    private static readonly Color CWarn = Color.FromArgb(210, 153, 34);
    private static readonly Color CErr  = Color.FromArgb(248, 81, 73);
    private static readonly Color COk   = Color.FromArgb(63, 185, 80);

    /// <summary>参数卡首行「将执行」的字体。静态复用：SelectionFont 每次赋值都新建 Font，
    /// 按模型切换频率新建会一路留下 GDI 句柄等 GC 收。</summary>
    private static readonly Font CmdLineFont = new("Consolas", 9.5F, FontStyle.Bold);

    public MainForm()
    {
        InitializeComponent();

        Load        += (_, _) => RefreshAll();
        FormClosing += OnFormClosing;

        RefreshBtn.Click              += (_, _) => RefreshAll();
        EngineCb.SelectedIndexChanged += (_, _) => OnEngineChanged();
        ModelCb.SelectedIndexChanged  += (_, _) => OnModelChanged();
        StartBtn.Click                += OnStartClick;
        StopBtn.Click                 += OnStopClick;
        CopyBtn.Click                 += OnCopyClick;
        OpenParamBtn.Click            += OnOpenParamClick;
        EnvBtn.Click                  += OnEnvClick;
        ClearLogBtn.Click             += OnClearLogClick;

        // 「已复制 ✓」1.2 秒后还原。Timer 只在这里建一次（字段初始化），
        // 点多少次都只是重新计时，不再每点一次就 new 一个把旧的丢掉。
        _copyTimer.Tick += (_, _) =>
        {
            _copyTimer.Stop();
            if (!IsDisposed) CopyBtn.Text = "复制";
        };

        // 这两个事件在**后台线程**触发（见 §8），必须切回 UI 线程
        _launch.LogLine += OnLogLine;
        _launch.Exited  += OnEngineExited;

        BenchBtn.Click += OnBenchClick;

        SetupTray();
        SetRunning();
    }

    // ---------------- 托盘 ----------------
    private void SetupTray()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("显示主窗口", null, (_, _) => ShowFromTray());
        menu.Items.Add("退出",       null, (_, _) => ExitFromTray());

        _trayIcon = new NotifyIcon
        {
            Text   = "大模型启动器",
            Icon   = Icon ?? SystemIcons.Application,
            ContextMenuStrip = menu,
            Visible = true,
        };
        _trayIcon.DoubleClick += (_, _) => ShowFromTray();
    }

    private void ShowFromTray()
    {
        if (IsDisposed) return;
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    private void ExitFromTray()
    {
        _trayExit = true;
        Close();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _trayIcon?.Visible = false;   // 真退出才走这里；先隐藏再释放，避免任务栏残留图标
        _trayIcon?.Dispose();

        // _launch / _copyTimer 都活到窗体销毁。Dispose(bool) 已被 Designer 占用（只
        // Dispose components），所以在这里一并收口，否则是句柄与进程对象的泄漏。
        _launch.Dispose();            // 内部 => Stop()：顺带兜底不留占显存的孤儿进程
        _copyTimer.Dispose();

        base.OnFormClosed(e);
    }

    private void OnFormClosing(object? s, FormClosingEventArgs e)
    {
        // 普通关窗（点右上角 ×）：问一句「缩小到托盘还是退出」；
        // 从托盘菜单「退出」点过来（_trayExit）则直接走真退出流程。
        if (!_trayExit && e.CloseReason == CloseReason.UserClosing)
        {
            var r = MessageBox.Show(
                "缩小到托盘（引擎继续运行），还是退出程序？", "大模型启动器",
                MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (r == DialogResult.Cancel) { e.Cancel = true; return; }
            if (r == DialogResult.Yes)    { e.Cancel = true; Hide(); return; }   // 缩小到托盘
            // No = 退出 → 继续往下走
        }

        if (!_launch.IsRunning) return;
        var r2 = MessageBox.Show("引擎仍在运行，退出将强制停止它。继续？", "确认退出",
            MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
        if (r2 != DialogResult.Yes) { e.Cancel = true; return; }
        _launch.Stop();   // 不留孤儿进程（llama-server / ninfer-serve 会一直占显存）
    }

    // ---------------- 扫描 / 刷新 ----------------
    private void RefreshAll()
    {
        // 重扫前记住当前选择（用引擎名 / 模型全路径，而不是下拉索引——重扫后顺序可能变），
        // 重扫后尽量回填。否则用户每点一次「重新扫描」都得把引擎和模型重选一遍。
        var prevEngineName = _selEngine?.Name;
        var prevModelPath  = _selModel?.Path;

        _cfg.Reload();   // 刷新 = 重读 config.json（§9.1），再重扫引擎目录
        _engines = _eng.GetEngines(_cfg.Current);

        EngineCb.Items.Clear();
        foreach (var en in _engines) EngineCb.Items.Add(en.Display);
        EngineCb.SelectedIndex = -1;
        EngineCb.Enabled = _engines.Count > 0;

        _models = new List<Model>();
        ModelCb.Items.Clear();
        ModelCb.Enabled = false;
        _selEngine = null; _selModel = null; _selParam = null;
        ParamBox.Clear();

        var warn = new List<string>();
        warn.AddRange(_cfg.Warnings);      // 缺 config.json / 解析失败
        warn.AddRange(_eng.Warnings);      // exe 找不到 / 命中多个
        if (_engines.Count == 0) warn.Add("未检测到任何可用引擎，请检查 config.json 的「引擎」节点。");

        // 回填放在写状态**之前**：回填会经 OnEngineChanged / OnModelChanged 级联，而它们
        // 各自会写自己的状态文案；警告必须最后写，否则会被级联文案盖掉、界面上再也看不到。
        RestoreSelection(prevEngineName, prevModelPath);

        SetStatus(warn.Count > 0 ? string.Join("；", warn) : $"已加载 {_engines.Count} 个引擎",
                  warn.Count > 0 ? CWarn : CDim);

        SetRunning();
    }

    /// <summary>重扫后按名字回填原选择。逐级赋 SelectedIndex，让既有的
    /// OnEngineChanged / OnModelChanged 照常级联刷新模型列表与参数卡，不另写一份逻辑。</summary>
    private void RestoreSelection(string? engineName, string? modelPath)
    {
        if (engineName == null) return;

        var ei = _engines.FindIndex(e => e.Name == engineName);
        if (ei < 0) return;                     // 该引擎已从 config.json 拿掉 → 保持未选
        EngineCb.SelectedIndex = ei;            // → OnEngineChanged：填 _models 与 ModelCb

        if (modelPath == null) return;

        var mi = _models.FindIndex(m => m.Path == modelPath);
        if (mi < 0) return;                     // 模型文件已不在 → 停在引擎级
        ModelCb.SelectedIndex = mi;             // → OnModelChanged：读参数、刷参数卡
    }

    // ---------------- 选引擎 → 刷模型 ----------------
    private void OnEngineChanged()
    {
        _selEngine = EngineCb.SelectedIndex >= 0 ? _engines[EngineCb.SelectedIndex] : null;
        _selModel = null; _selParam = null;

        ModelCb.Items.Clear();
        ParamBox.Clear();

        _models = _selEngine == null
            ? new List<Model>()
            : _mod.GetModels(_cfg.Current.ModelDir, _selEngine);   // 传整个 Engine，不硬编码格式

        foreach (var m in _models) ModelCb.Items.Add(m.Display);
        ModelCb.SelectedIndex = -1;
        ModelCb.Enabled = _models.Count > 0;

        if (_selEngine == null)       SetStatus("请选择引擎");
        else if (_models.Count == 0)  SetStatus($"「{_selEngine.Display}」下未找到 *.{_selEngine.ModelFormat} 模型");
        else                          SetStatus($"「{_selEngine.Display}」：{_models.Count} 个模型");

        SetRunning();
    }

    // ---------------- 选模型 → 读参数 ----------------
    private void OnModelChanged()
    {
        _selModel = ModelCb.SelectedIndex >= 0 ? _models[ModelCb.SelectedIndex] : null;
        _selParam = null;

        if (_selModel != null)
        {
            _selParam = _ps.Read(
                _selModel.ParamPath,          // 无同名 .txt 时为空 → 返回 HasFile = false
                _cfg.Current.ModelDir,
                _cfg.Current.TemplateDir,
                _selEngine!);                 // 契约：整个 Engine（用于剔除 exe 名与模型参数）
        }

        UpdateParamCard();
        SetRunning();
    }

    private void UpdateParamCard()
    {
        if (_selModel == null) { ParamBox.Clear(); return; }

        var sb = new StringBuilder();

        // 「将执行」是点「启动服务」前唯一必须核对的一行 —— 放首屏，
        // 否则会被下面的参数明细挤到 168px 框的可视区之外（实测只看得见 1/7 内容）。
        sb.AppendLine("将执行: " + (_selEngine == null ? string.Empty : LauncherService.Preview(_selEngine, _selModel, _selParam)));
        sb.AppendLine();

        sb.AppendLine("模型: " + _selModel.Display);
        sb.AppendLine("文件: " + _selModel.Path);

        if (_selParam is { HasFile: true } pf)
        {
            sb.AppendLine("参数文件: " + pf.SourceFile);
            sb.AppendLine();
            // 空格连接而非逐 token 换行：参数文件一行可能含多个 token，拆行会平白多出几十行。
            sb.AppendLine(string.Join(" ", pf.Args));

            if (pf.Rewritten.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("已重写路径:");
                foreach (var r in pf.Rewritten) sb.AppendLine("  " + r);
            }
        }
        else
        {
            sb.AppendLine();
            sb.AppendLine("（无同名 .txt → 启动时使用引擎默认参数）");
            sb.AppendLine(string.Join(" ", _selEngine?.DefaultArgs ?? new List<string>()));
        }

        // 模型环境变量（config.json「模型」节点，「环境变量」按钮编辑）——
        // 与启动时注入 LauncherService 的是同一份（GetModelEnv），保证"看到的 = 执行的"。
        var env = _cfg.GetModelEnv(_selModel.Path);
        sb.AppendLine();
        sb.AppendLine(env.Count > 0 ? $"环境变量 ({env.Count}):" : "环境变量: （无，点「环境变量」添加）");
        foreach (var kv in env) sb.AppendLine("  " + kv.Key + "=" + kv.Value);

        // 缺陷#4：Warnings 无条件渲染 — 读失败时 SourceFile 清空但 Warnings 有内容。
        // 用模式匹配取非空实例，而不是先把 hasFile 收进 bool：后者编译器无法据此收窄
        // _selParam，会留下两处 CS8602（解引用可能出现空引用）。
        if (_selParam is { Warnings.Count: > 0 } pw)
        {
            sb.AppendLine();
            sb.AppendLine("警告:");
            foreach (var w in pw.Warnings) sb.AppendLine("  " + w);
        }

        ParamBox.Text = sb.ToString();

        // 首行「将执行」加粗提亮：它是启动前唯一必须核对的一行，要与下面的元数据/参数明细
        // 拉开层次（原先同色同字重，视线落不到真正要执行的命令上）。WordWrap 下命令行会折行，
        // 但按逻辑换行符取首行即可，折行处仍属同一段。
        var firstLineEnd = ParamBox.Text.IndexOf('\n');
        if (firstLineEnd > 0)
        {
            ParamBox.Select(0, firstLineEnd);
            ParamBox.SelectionFont  = CmdLineFont;
            ParamBox.SelectionColor = TextC;
            ParamBox.Select(0, 0);           // 收起选区：只读框也会把选区画成高亮
        }
    }

    // ---------------- 启动 / 停止 ----------------
    private void OnStartClick(object? s, EventArgs e)
    {
        if (_selEngine == null || _selModel == null) { SetStatus("请先选择引擎和模型"); return; }

        // 确认框里显示的就是真正要执行的命令与注入的环境变量：与 §8 的 BuildArgs
        // 及 Start 里的 psi.Environment 同源，不另写一份
        var cmd = LauncherService.Preview(_selEngine, _selModel, _selParam);
        var src = _selParam is { HasFile: true } ? _selParam.SourceFile : "无同名 .txt → 引擎默认参数";
        var env = _cfg.GetModelEnv(_selModel.Path);

        var envNote = new StringBuilder();
        if (env.Count > 0)
        {
            envNote.AppendLine("环境变量（调起前等效 set）:");
            foreach (var kv in env) envNote.AppendLine("  " + kv.Key + "=" + kv.Value);
            envNote.AppendLine();
        }

        var ans = MessageBox.Show(
            $"即将执行：\n\n{cmd}\n\n{envNote}参数来源：{src}\n\n确认启动？",
            "确认启动", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
        if (ans != DialogResult.Yes) return;

        ClearLog();
        StatusDot.ForeColor = CWarn;   // 启动中 → 黄
        SetStatus("正在启动…", CWarn);

        if (_launch.Start(_selEngine, _selModel, _selParam, env, out var err))
        {
            _benchRunGen++;   // 新一代运行：旧测速窗（若有）固化的 host/port/模型/KV 池作废
            SetRunning();
            SetStatus("运行中", COk);
        }
        else
        {
            SetRunning();
            StatusDot.ForeColor = CErr;    // 启动失败 → 红，不再回落成「已停止」的灰
            SetStatus("启动失败：" + err, CErr);
            MessageBox.Show(err, "启动失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private async void OnStopClick(object? s, EventArgs e)
    {
        // 防连点不用 StopBtn.Enabled=false：WinForms 给禁用的 Flat 按钮画的是近黑文字
        // （实测 #070a0c 压在 #171b22 上 ≈1.1:1），底栏会出现一个只有红框、看不见字的空按钮。
        // 改用重入标志，让「停止」始终以 #f85149 可读（5.2:1）；未运行时点击是 no-op。
        if (_stopping || !_launch.IsRunning) return;
        _stopping = true;
        try
        {
            SetStatus("正在停止…", CWarn);

            // Stop() 里等 taskkill 最多 5 秒 → 放后台，别冻住 UI
            await Task.Run(() => _launch.Stop());

            SetRunning();
            SetStatus("已停止");
        }
        finally { _stopping = false; }
    }

    // ---------------- 测速（独立窗口：选项/过程/结果都在里面）----------------
    private void OnBenchClick(object? s, EventArgs e)
    {
        if (!_launch.IsRunning) { SetStatus("请先启动服务再测速"); return; }
        if (_selEngine == null || _selModel == null) { SetStatus("请先选择引擎和模型"); return; }
        if (_benchForm is { IsDisposed: false } && _benchFormGen == _benchRunGen)
        { _benchForm.Show(); _benchForm.Activate(); return; }

        // 引擎重启过（换引擎/换模型/改参数）→ 旧测速窗固化的 host/port/模型显示名/KV 池全部过期：
        // 端口没变时能跑但 CSV 里引擎/模型列记错，端口变了直接连错服务。强制关旧窗重建。
        if (_benchForm is { IsDisposed: false }) _benchForm.CloseForRecreate();
        _benchForm = null;

        // 正在运行的服务就是按当前选择启动的：从最终参数列表（参数文件覆盖引擎默认）解析 --host/--port
        var args = _selParam is { HasFile: true } ? _selParam.Args : _selEngine.DefaultArgs;
        var hp = FindHostPort(args);
        if (hp == null) { SetStatus("参数里没找到 --host/--port，无法测速", CWarn); return; }

        // LogBox.Lines：把引擎启动期日志（含 capacity 行）的快照带过去——测速窗后开，
        // 实时行只能收到之后的，capacity 靠这份历史解析 KV 池容量
        _benchForm = new BenchForm(_launch, hp.Value.Host, hp.Value.Port, _selEngine.Name, _selEngine.Display,
            _selModel.Display, _cfg.Current.Benchmark, _cfg.AppRoot, LogBox.Lines);
        _benchFormGen = _benchRunGen;
        _benchForm.Show(this);
        SetStatus("测速窗口已打开");
    }

    /// <summary>从最终参数列表解析 --host/--port；找不到返回 null。</summary>
    private static (string Host, int Port)? FindHostPort(IReadOnlyList<string> args)
    {
        string? host = null;
        var port = 0;
        for (var i = 0; i + 1 < args.Count; i++)
        {
            if (args[i] == "--host") host = args[i + 1];
            else if (args[i] == "--port" && int.TryParse(args[i + 1], out var p)) port = p;
        }
        return host != null && port > 0 ? (host, port) : null;
    }

    // ---------------- 全局状态 ----------------
    private static readonly Color CDim = Color.FromArgb(139, 148, 163);

    /// <summary>按引擎的真实运行状态刷新按钮与状态灯。
    /// 不再接收调用方传入的 running：那个形参与 <c>_launch.IsRunning</c> 恒等
    /// （Start 返回 true 时 _proc 已置位），是死参数。</summary>
    private void SetRunning()
    {
        var busy = _launch.IsRunning;
        StartBtn.Enabled = !busy && _selEngine != null && _selModel != null;
        // 「停止」故意不置灰：禁用态文字不可读（见 OnStopClick），未运行时由 _stopping/IsRunning 守成 no-op。
        // 改用灰色文字表示「当前没有可停的服务」，读得出且不抢眼（#8b94a3 压在 #171b22 上 ≈5.6:1）。
        StopBtn.ForeColor = busy ? RedC : CDim;
        // 「测速」同理：服务未运行时灰字提示不可用（点下去会被 OnBenchClick 拦下）
        BenchBtn.ForeColor = busy ? TextC : CDim;
        StatusDot.ForeColor = busy ? COk : CDim;
    }

    /// <summary>状态文字默认灰（提示类文案）；强调型状态用带色重载——过渡黄、运行绿、失败红。
    /// 原先文字恒灰、只有圆点变色，运行中/启动失败都得靠圆点间接读。</summary>
    private void SetStatus(string text) => SetStatus(text, CDim);

    private void SetStatus(string text, Color color)
    {
        StatusLbl.Text = text;
        StatusLbl.ForeColor = color;
    }

    /// <summary>把动作切回 UI 线程（事件来自后台线程）。</summary>
    private void Ui(Action action)
    {
        if (IsDisposed || !IsHandleCreated) return;
        if (InvokeRequired) BeginInvoke(action);
        else action();
    }

    // ---------------- 日志 / 退出（**后台线程 → Ui()**）----------------
    private void OnLogLine(string line) => Ui(() =>
    {
        // 按内容分级着色：错误红 / 警告黄 / 就绪绿，其余默认灰
        LogBox.SelectionStart = LogBox.TextLength;
        LogBox.SelectionColor = ClassifyLog(line);
        LogBox.AppendText(line + Environment.NewLine);
        _logLineCount++;

        // RichTextBox 没有内建行数上限（缺陷#7），这里按**行**裁切：一次删掉最旧的
        // LogTrimChunk 行，摊还到每行只承担 1/LogTrimChunk 次原生删除。旧实现是每来一行
        // 就取全文 Split + Join 重建（2000 行时每行约 200KB 字符串 → O(n²)），已废弃。
        if (_logLineCount >= MaxUiLogLines)
        {
            var keep = MaxUiLogLines - LogTrimChunk;
            var cut  = LogBox.GetFirstCharIndexFromLine(_logLineCount - keep);
            if (cut > 0)
            {
                // ReadOnly 的 RichTextBox 会**吞掉** SelectedText = ""（实测：置空无效，
                // 反而写入非空内容会生效），所以删除期间临时摘掉 ReadOnly，删完立刻恢复。
                var readOnly = LogBox.ReadOnly;
                LogBox.ReadOnly = false;
                LogBox.Select(0, cut);              // 从行首起、含该行末尾换行符一起删
                LogBox.SelectedText = string.Empty;
                LogBox.ReadOnly = readOnly;
                _logLineCount = keep;
            }
        }

        LogBox.SelectionStart = LogBox.TextLength;
        LogBox.ScrollToCaret();
    });

    private static Color ClassifyLog(string line)
    {
        if (line.Contains("错误") || line.Contains("失败") ||
            line.Contains("error", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("exception", StringComparison.OrdinalIgnoreCase)) return CErr;
        if (line.Contains("警告") ||
            line.Contains("warn", StringComparison.OrdinalIgnoreCase)) return CWarn;
        if (line.Contains("就绪") || line.Contains("完成") ||
            line.Contains("ready", StringComparison.OrdinalIgnoreCase)) return COk;
        return CInfo;
    }

    // ---------------- 复制命令 / 清空日志 ----------------
    private void OnCopyClick(object? s, EventArgs e)
    {
        if (_selEngine == null || _selModel == null) { SetStatus("未选择模型，无可复制的命令"); return; }

        Clipboard.SetText(LauncherService.Preview(_selEngine, _selModel, _selParam));
        CopyBtn.Text = "已复制 ✓";

        _copyTimer.Stop();   // 重复点击 = 重新计时（Stop+Start 才会重置倒数）
        _copyTimer.Start();
    }

    /// <summary>清空日志。必须同时归零行计数，否则下一次裁切会按过期的行号算错位置。</summary>
    private void ClearLog()
    {
        LogBox.Clear();
        _logLineCount = 0;
    }

    private void OnClearLogClick(object? s, EventArgs e) => ClearLog();

    // ---------------- 打开参数文件 ----------------
    private void OnOpenParamClick(object? s, EventArgs e)
    {
        if (_selModel == null) { SetStatus("请先选择模型"); return; }

        // ParamPath 仅在「同名 .txt 存在」时非空，见 ModelService
        if (!_selModel.HasParamFile)
        {
            var want = Path.ChangeExtension(_selModel.Path, ".txt");
            SetStatus("该模型没有同名参数文件", CWarn);
            MessageBox.Show(
                $"模型「{_selModel.Display}」没有同名参数文件，启动时将使用引擎默认参数。\n\n查找路径：{want}",
                "无参数文件", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(_selModel.ParamPath) { UseShellExecute = true });
            SetStatus("已打开参数文件：" + Path.GetFileName(_selModel.ParamPath));
        }
        catch (Exception ex)
        {
            SetStatus("打开参数文件失败：" + ex.Message, CErr);
            MessageBox.Show(ex.Message, "打开失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    // ---------------- 环境变量 ----------------
    private void OnEnvClick(object? s, EventArgs e)
    {
        if (_selModel == null) { SetStatus("请先选择模型"); return; }

        var edited = EnvDialog.Edit(this, _selModel.Display, _cfg.GetModelEnv(_selModel.Path));
        if (edited == null) return;                      // 取消

        if (_cfg.SaveModelEnv(_selModel.Path, edited))
        {
            SetStatus($"已保存「{_selModel.Display}」的环境变量（{edited.Count} 条）");
            UpdateParamCard();                           // 参数卡立即反映新配置
        }
        else
        {
            var why = _cfg.Warnings.Count > 0 ? _cfg.Warnings[^1] : "未知错误";
            SetStatus("保存失败：" + why, CErr);
            MessageBox.Show(why, "保存失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void OnEngineExited(int code) => Ui(() =>
    {
        SetRunning();
        // 非 0 退出是失败信号，和「启动失败」用同一种红；0 正常退出回落成灰
        if (code != 0) StatusDot.ForeColor = CErr;
        SetStatus(code == 0 ? "引擎已退出（代码 0）" : $"引擎已退出（代码 {code}），详见日志",
                  code == 0 ? CDim : CErr);
    });
}
```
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