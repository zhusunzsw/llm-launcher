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
    [JsonPropertyName("exe路径")]  public string ExePath { get; set; } = string.Empty;       // 显式指定优先；可空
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
