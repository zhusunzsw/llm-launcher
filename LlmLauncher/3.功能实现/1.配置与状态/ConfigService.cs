using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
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

/// <summary>「测速」节点（可选，缺省即默认值）。口径对齐 NInfer 复现白皮书 §8.5「短测」（外部文档，未入库）：
/// 数数字语料（可预测输出 ⇒ 投机头 mtp/dflash2 全速发挥）+ 1000 token 出 + temperature 0 +
/// 关思考——散文/思考题面实测会把 decode 拉低 3~6 倍（投机接受率 91.5% vs 28.8%）。
/// prompt 非空 = 自定义语料（测速窗「自定义」勾选项）；model 缺省不发给引擎
/// （llama-server 收到不匹配的 model 名会 404）；reasoningEffort 空 = 不发该字段；
/// rounds = 每场景正式轮数（预热 1 轮自动丢弃）；timeoutSeconds 防挂死。</summary>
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
    [JsonPropertyName("exe路径")]  public string ExePath { get; set; } = string.Empty;       // 显式指定优先；可空
    [JsonPropertyName("模型参数")] public string ModelArgFlag { get; set; } = string.Empty;  // "-m" 或 ""（位置参数）
    [JsonPropertyName("默认参数")] public List<string> DefaultArgs { get; set; } = new();
    /// <summary>辅助模型前缀（如 "mmproj-"）：模型枚举排除此前缀的文件。可空，空 = 不排除。</summary>
    [JsonPropertyName("辅助模型前缀")] public string AuxModelPrefix { get; set; } = string.Empty;
    /// <summary>日志族 "llama"/"ninfer"/"strata"。可空，空 = 按模型格式推断（ninfer→ninfer，其余→llama）。</summary>
    [JsonPropertyName("日志族")] public string LogFamily { get; set; } = string.Empty;
}

/// <summary>config.json 的读取与写回。
/// <para><b>线程约定</b>：本类无锁，<see cref="Current"/> 是整体替换的引用，
/// <see cref="SaveModelEnv"/> 是读-改-写。**只允许 UI 线程访问**；将来若引入后台线程读配置，
/// 必须先加锁或改为不可变快照，否则会读到半旧半新的对象或丢写。</para></summary>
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
    public Config Current { get; private set; } = new();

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

    /// <summary>重新读取 config.json（刷新按钮调用）；清空旧警告后再加载。</summary>
    public void Reload()
    {
        Warnings.Clear();
        Current = Load();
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

        // null 节点兜底：JSON 显式写 null 会把属性置 null（绕过默认值），
        // 否则下游 foreach / AddRange 抛 NReferenceException/ArgumentNullException。
        cfg.Engines ??= new();
        foreach (var kv in cfg.Engines)
        {
            if (kv.Value == null) continue;              // {"引擎":{"x":null}} 不崩
            kv.Value.ExePath     = Resolve(kv.Value.ExePath);
            kv.Value.ModelFormat = Normalize(kv.Value.ModelFormat);
            kv.Value.DefaultArgs ??= new();              // {"默认参数":null} 不崩
            // T6 两个可选键：缺省保持旧行为（不排除辅助文件 / 按格式推断族）。
            kv.Value.AuxModelPrefix = (kv.Value.AuxModelPrefix ?? string.Empty).Trim();
            kv.Value.LogFamily = Normalize(kv.Value.LogFamily);
            if (kv.Value.LogFamily.Length > 0 &&
                kv.Value.LogFamily is not ("llama" or "ninfer" or "strata"))
            {
                Warnings.Add($"引擎 {kv.Key}：日志族 \"{kv.Value.LogFamily}\" 不是 llama/ninfer/strata，按缺省（按模型格式推断）继续");
                kv.Value.LogFamily = string.Empty;
            }
        }

        cfg.Models ??= new();
        foreach (var kv in cfg.Models)
        {
            if (kv.Value == null) continue;              // {"模型":{"x":null}} 不崩
            kv.Value.EnvVars ??= new();                  // {"环境变量":null} 不崩
        }

        cfg.Benchmark ??= new();                         // {"测速":null} 不崩（属性初始化器挡不住显式 null）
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

    private static readonly IReadOnlyDictionary<string, string> EmptyEnv = new Dictionary<string, string>();

    /// <summary>模型在 config.json「模型」节点的键 = 相对 模型目录 的路径（/ 分隔、含扩展名），
    /// 与磁盘文件一一对应，换根目录也不串键。</summary>
    public static string ModelKey(string modelDir, string modelPath) =>
        string.IsNullOrWhiteSpace(modelDir) ? modelPath.Replace('\\', '/')
        : Path.GetRelativePath(modelDir, modelPath).Replace('\\', '/');

    /// <summary>读某模型配置的环境变量；未配置 → 空字典。</summary>
    public IReadOnlyDictionary<string, string> GetModelEnv(string modelPath)
    {
        if (Current.Models.TryGetValue(ModelKey(Current.ModelDir, modelPath), out var mc) &&
            mc?.EnvVars is { Count: > 0 })
            return mc.EnvVars;
        return EmptyEnv;
    }

    /// <summary>把模型环境变量写回 config.json 的「模型」节点（其余节点原样保留；// 注释会丢失）。
    /// env 为空 → 删除该模型的节点。成功后 Reload，Current 与磁盘保持一致。</summary>
    public bool SaveModelEnv(string modelPath, IReadOnlyDictionary<string, string> env)
    {
        try
        {
            // 直接在原始 JSON 树上只改「模型」节点，而不是把强类型 Config 序列化回去 ——
            // 后者会把未知节点和注释一并抹掉。
            var root = JsonNode.Parse(File.ReadAllText(ConfigPath), documentOptions: new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            }) as JsonObject ?? throw new InvalidDataException("config.json 根节点不是 JSON 对象");

            var models   = root["模型"] as JsonObject ?? new JsonObject();
            var key      = ModelKey(Current.ModelDir, modelPath);
            var entries  = env.Where(kv => !string.IsNullOrWhiteSpace(kv.Key)).ToList();

            if (entries.Count == 0)
            {
                models.Remove(key);
            }
            else
            {
                var vars = new JsonObject();
                foreach (var kv in entries) vars[kv.Key] = kv.Value;
                models[key] = new JsonObject { ["环境变量"] = vars };
            }

            if (models.Count > 0) root["模型"] = models; else root.Remove("模型");

            // 写回前留一份备份：JsonNode 整树重写会丢掉 config.json 里的 // 注释（见上面方法注释），
            // 用户手写的参数说明只能从这里找回。覆盖式单份 —— 只保证「上一次的配置」还在。
            try { File.Copy(ConfigPath, ConfigPath + ".bak", overwrite: true); } catch { /* 备份失败不阻断保存 */ }

            File.WriteAllText(ConfigPath, root.ToJsonString(new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,   // 中文/路径不转义成 \uXXXX
            }));
        }
        catch (Exception ex)
        {
            Warnings.Add($"config.json 写入失败：{ex.Message}");
            return false;
        }
        Reload();
        return true;
    }
}
