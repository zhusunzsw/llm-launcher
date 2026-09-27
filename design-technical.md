# 大模型启动器 — 技术实现文档（C# WinForm · 双引擎）

> **定位**：本文件是代码规格（逐文件 + 实现顺序），照它写即可；方案层面见 `design.md`。
> **诚实声明**：本版已按**仓库真实文件**（真实模型树 / 真实引擎 exe / 真实 `.bat` / 引擎 `--help` 实测）逐条校对。
> **已验证**：§3–§8 与 §13 `TestRunner` 的代码块已从本文逐块抽出、在本机 `net10.0-windows` 下 `dotnet build` 编译通过（0 警告 0 错误）；
> §2 的 csproj/工程结构与零 NuGet 测试 runner 也已实测（父工程输出不含 `Tests/` 产物、`InternalsVisibleTo` 生效、`dotnet run --project LlmLauncher/Tests/Tests.csproj` 退出码 0；`config.json` 后改为唯一一份、不复制到输出目录）。
> **未验证**：§9 `MainForm.cs` 依赖 Designer 生成的控件字段，未单独编译；§13 用例清单里引用的测试类尚未实现。
> 实现时以"能编译 + 测试全绿"为准；若与本文冲突，先改代码跑通，再回改本文（不许两边不一致）。
> **范围**：llama_cpp（`.gguf`）+ NInfer（`.ninfer`）双引擎；图形化选择；同名 `.txt` 参数文件（只读、**自动重写失效绝对路径**）；确认 → 启动 → 流式日志 → 停止。
> **.NET**：本机已装 .NET 10（10.0.401），目标框架 **`net10.0-windows`**（WinForms 必须带 `-windows`，否则报 NETSDK1136），x64。
> **工程命名**：`LlmLauncher`。
> **测试**：坚持零 NuGet，**不用 xunit / `dotnet test`**（`dotnet test` 必然拉 VSTest + 测试适配器）。
> 测试是零包引用的控制台工程：`dotnet run --project LlmLauncher/Tests/Tests.csproj`，退出码 `0` = 全绿（见 §13）。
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
| 依赖 | 零 | 无 NuGet 包；全部标准库（测试工程同样零包） |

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
├── MainForm.cs                   # UI 逻辑
├── MainForm.Designer.cs          # 控件布局
├── Data/
│   ├── Engine.cs                 # 引擎实体
│   ├── Model.cs                  # 模型实体
│   └── Param.cs                  # 参数读取 + 规范化结果
├── Core/
│   ├── ConfigService.cs          # 配置读取
│   ├── EngineService.cs          # 引擎枚举（按已知 exe 名递归找）
│   ├── ModelService.cs           # 模型枚举（递归）+ 格式判定 + 引擎对应
│   ├── ParamService.cs           # 同名 .txt 读取 + 规范化（引号 / 路径重写 / 去模型参数）
│   └── LauncherService.cs        # 命令构建 + Process + 日志 + 停止
├── Tests/                        # 测试工程（零包引用控制台程序，见 §13）
│   ├── Tests.csproj
│   ├── TestRunner.cs             # 手写断言 + 汇总 + 退出码
│   ├── EngineServiceTests.cs
│   ├── ModelServiceTests.cs
│   ├── ParamServiceTests.cs
│   └── LauncherServiceTests.cs
└── README.md
```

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
    <!-- config.json 不复制到输出目录：全工程只保留 LlmLauncher/config.json 一份，ConfigService 运行时定位 -->
    <!-- Tests/ 是独立工程：父工程默认的 **/*.cs 通配会把它一并编进 WinExe，必须排除 -->
    <Compile Remove="Tests/**" />
    <None Remove="Tests/**" />
    <!-- 让 Tests 工程能直接测 ParamService / LauncherService 的 internal 纯函数（§7、§13） -->
    <AssemblyAttribute Include="System.Runtime.CompilerServices.InternalsVisibleTo">
      <_Parameter1>Tests</_Parameter1>
    </AssemblyAttribute>
  </ItemGroup>
</Project>
```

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

    /// <summary>搜索时命中多个同名 exe 的警告（UI 提示用）</summary>
    public bool BinaryAmbiguous { get; init; }

    public bool HasBinary => !string.IsNullOrEmpty(BinaryPath);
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

    /// <summary>格式："gguf" / "ninfer"（小写，不含点）</summary>
    public string Format { get; init; } = string.Empty;

    /// <summary>对应引擎标识（llama_cpp / NInfer）</summary>
    public string EngineName { get; init; } = string.Empty;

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
> **未做启动 env 注入**：与磁盘模型对应的 `ninfer_start.bat` 并没有 `set CUDA_VISIBLE_DEVICES`（只有本机模型不存在的 `start_4090.bat` 才设），故不引入 env 机制；将来多卡真需要，再在 `引擎` 节点加一个 `环境变量` 对象即可。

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
            var bin = ResolveBinary(cfg, name, ec, out var ambiguous);
            if (bin == null)
            {
                Warnings.Add($"引擎 {name}：未找到 {ec.ExeName}，不列入列表");
                continue;
            }

            res.Add(new Engine
            {
                Name            = name,
                Display         = string.IsNullOrWhiteSpace(ec.Display) ? name : ec.Display,
                ModelFormat     = ec.ModelFormat,
                BinaryPath      = bin,
                BinaryName      = Path.GetFileNameWithoutExtension(bin),
                ModelArgFlag    = ec.ModelArgFlag,
                DefaultArgs     = ec.DefaultArgs,
                BinaryAmbiguous = ambiguous,
            });
        }
        return res;
    }

    /// <summary>exe 定位：<c>exe路径</c> 优先；否则在 引擎目录 下按 <c>exe名</c> 递归搜索。
    /// 命中多个时取**全路径字典序第一个**（确定性），并置 <paramref name="ambiguous"/>。</summary>
    private string? ResolveBinary(Config cfg, string engineName, EngineConfig ec, out bool ambiguous)
    {
        ambiguous = false;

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
            ambiguous = true;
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
                Display    = ToDisplay(modelRoot, f),
                Path       = f,
                Format     = engine.ModelFormat,
                EngineName = engine.Name,
                ParamPath  = File.Exists(txt) ? txt : string.Empty,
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
    private const int MaxLogLines = 2000;

    private readonly object _gate = new();
    private readonly List<string> _logs = new(MaxLogLines);
    private Process? _proc;

    /// <summary>子进程每产出一行日志触发。**在后台线程**，UI 必须 Invoke 回主线程（见 §9）</summary>
    public event Action<string>? LogLine;

    /// <summary>子进程退出时触发。**在后台线程**，参数 = 退出代码</summary>
    public event Action<int>? Exited;

    public bool IsRunning
    {
        get { lock (_gate) { return _proc != null && !_proc.HasExited; } }
    }

    public IReadOnlyList<string> LogLines { get { lock (_gate) return _logs.ToArray(); } }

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
        };
        foreach (var a in BuildArgs(engine, model, param)) psi.ArgumentList.Add(a);

        try
        {
            lock (_gate) { _logs.Clear(); }

            var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
            p.OutputDataReceived += OnOutput;     // DataReceivedEventHandler
            p.ErrorDataReceived  += OnError;
            p.Exited             += OnExited;     // EventHandler

            Append($"[cmd] {Preview(engine, model, param)}");
            if (!p.Start()) { error = "Process.Start 返回 false"; return false; }

            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            lock (_gate) { _proc = p; }
            return true;
        }
        catch (Exception ex)
        {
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
    private void OnError(object? s, DataReceivedEventArgs e)  => Append("[stderr] " + e.Data);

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
        lock (_gate)
        {
            _logs.Add(line);
            if (_logs.Count > MaxLogLines) _logs.RemoveAt(0);
        }
        LogLine?.Invoke(line);   // 注意：在后台线程触发
    }
}
```
> **工作目录** = 引擎 exe 所在目录（llama 要同目录 dll；NInfer 要同目录的 ffmpeg 等 dll）。
> **`EnableRaisingEvents = true` 是必须的**：否则不 WaitForExit 就收不到 `Exited`，`停止` 按钮的状态会永远不恢复。

---

## 9. UI 层（`MainForm.cs`）

### 9.1 布局（四区，与 `design.md` 的「UI 四区」一致）
| 区 | 控件 | 类型 | 说明 |
|---|---|---|---|
| ① 引擎 | `RefreshBtn` | Button | 重新扫描：重读 `config.json` → 引擎 → 模型 |
| ① | `EngineCb` | ComboBox | 引擎下拉；顺序 = `EngineService.GetEngines` 的返回顺序（按引擎名排序，稳定可预期） |
| ② 模型 | `ModelCb` | ComboBox | 只列**当前引擎格式**的模型；显示 `Model.Display`（相对模型根的路径，重名文件可区分） |
| ③ 参数 | `ParamBox` | RichTextBox | 参数卡（只读）：来源 `.txt` / 规范化后 token / 路径重写 / 警告；无 `.txt` 时写明"用默认参数"并列出默认参数 |
| ④ 操作 | `StartBtn` `StopBtn` | Button | 启动 / 停止；运行中互斥 |
| ④ | `LogBox` | RichTextBox | 流式日志（只读、`WordWrap = false`） |
| ④ | `StatusLbl` | Label | 状态 + 配置/引擎警告汇总 |

### 9.2 `MainForm.cs`（完整逻辑）
> 旧版这节有 4 个实质错误：① `_mod.GetModels(root, _selEngine.ModelFormat)` 用的是废弃签名；
> ② `_ps.Read(..., _selEngine.BinaryName)` 参数传错（契约要的是整个 `Engine`）；
> ③ 自写的 `DisplayCommand()` 重算了一遍命令行，**无同名 `.txt` 时把默认参数整个丢掉** → "确认框里看到的命令" ≠ "实际执行的命令"；
> ④ `LogLine` / `Exited` 在**后台线程**触发却直接改控件（跨线程操作 UI，随机抛异常）。

```csharp
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using LlmLauncher.Core;
using LlmLauncher.Data;

namespace LlmLauncher;

public partial class MainForm : Form
{
    private readonly ConfigService   _cfg    = new();     // 路径基准 = 含 config.json 的目录（向上定位）
    private readonly EngineService   _eng    = new();
    private readonly ModelService    _mod    = new();
    private readonly ParamService    _ps     = new();
    private readonly LauncherService _launch = new();

    private List<Engine> _engines = new();
    private List<Model>  _models  = new();
    private Engine? _selEngine;
    private Model?  _selModel;
    private Param?  _selParam;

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

        // 这两个事件在**后台线程**触发（见 §8），必须切回 UI 线程
        _launch.LogLine += OnLogLine;
        _launch.Exited  += OnEngineExited;

        SetRunning(false);
    }

    private void OnFormClosing(object? s, FormClosingEventArgs e)
    {
        if (!_launch.IsRunning) return;
        var r = MessageBox.Show("引擎仍在运行，退出将强制停止它。继续？", "确认退出",
            MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
        if (r != DialogResult.Yes) { e.Cancel = true; return; }
        _launch.Stop();   // 不留孤儿进程（llama-server / ninfer-serve 会一直占显存）
    }

    // ---------------- 扫描 / 刷新 ----------------
    private void RefreshAll()
    {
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
        SetStatus(warn.Count > 0 ? string.Join("；", warn) : $"已加载 {_engines.Count} 个引擎");

        SetRunning(_launch.IsRunning);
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

        SetRunning(_launch.IsRunning);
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
        SetRunning(_launch.IsRunning);
    }

    private void UpdateParamCard()
    {
        if (_selModel == null) { ParamBox.Clear(); return; }

        var sb = new StringBuilder();
        sb.AppendLine("模型: " + _selModel.Display);
        sb.AppendLine("文件: " + _selModel.Path);

        if (_selParam is not { HasFile: true })
        {
            sb.AppendLine();
            sb.AppendLine("（无同名 .txt → 启动时使用引擎默认参数）");
            sb.AppendLine(string.Join(" ", _selEngine?.DefaultArgs ?? new List<string>()));
        }
        else
        {
            sb.AppendLine("参数文件: " + _selParam.SourceFile);
            sb.AppendLine();
            sb.AppendLine(string.Join("\n", _selParam.Args));

            if (_selParam.Rewritten.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("已重写路径:");
                foreach (var r in _selParam.Rewritten) sb.AppendLine("  " + r);
            }
            if (_selParam.Warnings.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("警告:");
                foreach (var w in _selParam.Warnings) sb.AppendLine("  " + w);
            }
        }

        sb.AppendLine();
        sb.AppendLine("将执行: " + (_selEngine == null ? string.Empty : LauncherService.Preview(_selEngine, _selModel, _selParam)));
        ParamBox.Text = sb.ToString();
        ParamBox.SelectionStart = 0;
    }

    // ---------------- 启动 / 停止 ----------------
    private void OnStartClick(object? s, EventArgs e)
    {
        if (_selEngine == null || _selModel == null) { SetStatus("请先选择引擎和模型"); return; }

        // 确认框里显示的就是真正要执行的命令：与 §8 的 BuildArgs 同源，不另写一份
        var cmd = LauncherService.Preview(_selEngine, _selModel, _selParam);
        var src = _selParam is { HasFile: true } ? _selParam.SourceFile : "无同名 .txt → 引擎默认参数";

        var ans = MessageBox.Show(
            $"即将执行：\n\n{cmd}\n\n参数来源：{src}\n\n确认启动？",
            "确认启动", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
        if (ans != DialogResult.Yes) return;

        LogBox.Clear();
        SetStatus("正在启动…");

        if (_launch.Start(_selEngine, _selModel, _selParam, out var err))
        {
            SetRunning(true);
            SetStatus("运行中");
        }
        else
        {
            SetRunning(false);
            SetStatus("启动失败：" + err);
            MessageBox.Show(err, "启动失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private async void OnStopClick(object? s, EventArgs e)
    {
        StopBtn.Enabled = false;          // 防连点
        SetStatus("正在停止…");

        // Stop() 里等 taskkill 最多 5 秒 → 放后台，别冻住 UI
        await Task.Run(() => _launch.Stop());

        SetRunning(false);
        SetStatus("已停止");
    }

    // ---------------- 全局状态 ----------------
    private void SetRunning(bool running)
    {
        var busy = running || _launch.IsRunning;
        StartBtn.Enabled = !busy && _selEngine != null && _selModel != null;
        StopBtn.Enabled  = busy;
    }

    private void SetStatus(string text) => StatusLbl.Text = text;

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
        LogBox.AppendText(line + Environment.NewLine);
        LogBox.SelectionStart = LogBox.TextLength;
        LogBox.ScrollToCaret();
    });

    private void OnEngineExited(int code) => Ui(() =>
    {
        SetRunning(false);
        SetStatus(code == 0 ? "引擎已退出（代码 0）" : $"引擎已退出（代码 {code}），详见日志");
    });
}
```
> **所见即所执行**：确认框、参数卡底部、真正启动三处都用 `LauncherService.Preview` / `BuildArgs`（§8），不再各写一份。
> **跨线程**：`LogLine` / `Exited` 都在后台线程触发，统一走 `Ui()` 的 `BeginInvoke`。
> **停止不卡 UI**：`Stop()` 等 taskkill 最多 5 秒，包在 `Task.Run` 里。
> **关闭窗口先停引擎**：`FormClosing` 里确认后 `Stop()`，避免留下占显存的孤儿进程。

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

## 13. 测试计划（**零 NuGet**：手写断言 + 退出码）

> 注（2026-09-24）：单测工程 `Tests/` 已按用户要求从仓库移除；本节保留为设计记录。

### 13.1 形态
`LlmLauncher/Tests/Tests.csproj` 是**零包引用**的控制台程序（`OutputType=Exe`、`net10.0-windows`、`UseWindowsForms=true`、
`ProjectReference` 指父工程），不引 xunit / MSTest / VSTest —— 项目卖点就是"零 NuGet"。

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

**下一步**：按 §15 顺序开始实现阶段 1（核心只读服务 + 零 NuGet 单测），每步一次 commit。


