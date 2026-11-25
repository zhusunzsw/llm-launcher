using System;
using System.Collections.Generic;
using System.Linq;

namespace LlmLauncher.Data;

public enum ModelParameterMode { Positional, Flag, ConfigFile }
public enum LogParserFamily { None, Llama, NInfer, Strata, Basalt }
public enum MetricsSchema { None, Strata, Basalt, Prometheus }   // Prometheus = llama.cpp 家族的 --metrics 文本端点（显式 opt-in）

public sealed record EngineCapabilities(
    ModelParameterMode ModelParameterMode,
    string ModelArgFlag,
    LogParserFamily LogParser,
    bool SupportsStreamUsage,
    MetricsSchema Metrics,
    bool WebUiEnabled,
    string WebUiPath,
    string VersionTag,
    string AuxModelPrefix,
    IReadOnlyList<string> ModelFlags,
    IReadOnlyList<string> PathValueFlags)
{
    private static readonly string[] DefaultModelFlags =
    {
        "-m", "--model", "--hf", "-hf",
    };

    private static readonly string[] DefaultPathValueFlags =
    {
        "--mmproj", "--chat-template-file", "--grammar-file", "--prompt-file",
        "--lora", "--lora-scaled", "--draft-model", "--model-draft", "--mmproj-url",
    };

    public static EngineCapabilities Create(
        string modelFormat,
        string modelArgFlag,
        string logFamily,
        bool? supportsStreamUsage,
        string metricsMode,
        bool? webUiEnabled,
        string webUiPath,
        IReadOnlyList<string>? extraModelFlags,
        IReadOnlyList<string>? extraPathValueFlags,
        string? modelParameterMode = null,
        string auxModelPrefix = "",
        string versionTag = "")
    {
        var parser = ParseLogFamily(modelFormat, logFamily);
        var configuredMode = (modelParameterMode ?? string.Empty).Trim().ToLowerInvariant();
        var mode = configuredMode switch
        {
            "config" => ModelParameterMode.ConfigFile,
            "positional" => ModelParameterMode.Positional,
            "flag" => ModelParameterMode.Flag,
            _ => modelArgFlag.Equals("--config", StringComparison.OrdinalIgnoreCase)
                ? ModelParameterMode.ConfigFile
                : string.IsNullOrWhiteSpace(modelArgFlag)
                    ? ModelParameterMode.Positional
                    : ModelParameterMode.Flag,
        };

        var modelFlags = FreezeFlags(DefaultModelFlags, extraModelFlags, modelArgFlag);
        var pathFlags = FreezeFlags(DefaultPathValueFlags, extraPathValueFlags, null);
        var stream = supportsStreamUsage ??
                     parser is LogParserFamily.Llama or LogParserFamily.Strata or LogParserFamily.Basalt;
        var metrics = ParseMetrics(modelFormat, metricsMode);
        var path = string.IsNullOrWhiteSpace(webUiPath) ? "/" : webUiPath.Trim();
        if (!path.StartsWith("/", StringComparison.Ordinal)) path = "/" + path;

        return new EngineCapabilities(
            mode, modelArgFlag, parser, stream, metrics,
            webUiEnabled ?? true, path, versionTag.Trim(), auxModelPrefix.Trim(),
            modelFlags, pathFlags);
    }

    public bool ModelIsConfigFile => ModelParameterMode == ModelParameterMode.ConfigFile;

    private static LogParserFamily ParseLogFamily(string modelFormat, string logFamily)
    {
        var family = string.IsNullOrWhiteSpace(logFamily)
            ? modelFormat.Trim().ToLowerInvariant() switch
            {
                "ninfer" => "ninfer",
                "strata" or "cyber" => "strata",
                "basalt" => "basalt",
                "gguf" or "llama" => "llama",
                _ => "none",
            }
            : logFamily.Trim().ToLowerInvariant();
        return family switch
        {
            "none" => LogParserFamily.None,
            "llama" => LogParserFamily.Llama,
            "ninfer" => LogParserFamily.NInfer,
            "strata" => LogParserFamily.Strata,
            "basalt" => LogParserFamily.Basalt,
            _ => LogParserFamily.None,
        };
    }

    private static MetricsSchema ParseMetrics(string modelFormat, string metricsMode)
    {
        var value = metricsMode.Trim().ToLowerInvariant();
        if (value.Length > 0 && value != "auto")
            return value switch
            {
                "strata" => MetricsSchema.Strata,
                "basalt" => MetricsSchema.Basalt,
                "prometheus" => MetricsSchema.Prometheus,
                _ => MetricsSchema.None,
            };
        return modelFormat.Trim().ToLowerInvariant() switch
        {
            "strata" or "cyber" => MetricsSchema.Strata,
            "basalt" => MetricsSchema.Basalt,
            _ => MetricsSchema.None,
        };
    }

    private static IReadOnlyList<string> FreezeFlags(
        IReadOnlyList<string> defaults, IReadOnlyList<string>? extras, string? modelArgFlag)
    {
        var values = new List<string>(defaults);
        if (!string.IsNullOrWhiteSpace(modelArgFlag)) values.Add(modelArgFlag.Trim());
        if (extras != null)
            foreach (var extra in extras)
                if (!string.IsNullOrWhiteSpace(extra))
                    values.Add(extra.Trim());
        return Array.AsReadOnly(values
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
            .ToArray());
    }

    internal static void RunSelfTest()
    {
        var defaults = Create("ninfer", "", "", null, "", null, "", null, null);
        Check(defaults.ModelParameterMode == ModelParameterMode.Positional, "positional model mode");
        Check(defaults.LogParser == LogParserFamily.NInfer && !defaults.SupportsStreamUsage,
              "ninfer log and stream defaults");
        Check(defaults.Metrics == MetricsSchema.None, "ninfer has no engine metrics");

        var llama = Create("gguf", "-m", "", null, "", true, "/", null, null);
        Check(llama.LogParser == LogParserFamily.Llama && llama.SupportsStreamUsage &&
              llama.Metrics == MetricsSchema.None, "llama defaults");

        var strata = Create("strata", "--config", "strata", null, "", true, "/", null, null);
        Check(strata.LogParser == LogParserFamily.Strata && strata.SupportsStreamUsage &&
              strata.Metrics == MetricsSchema.Strata, "strata defaults");
        Check(Create("cyber", "--config", "", null, "", true, "/", null, null)
                  .LogParser == LogParserFamily.Strata, "cyber defaults to strata parser");

        var basalt = Create("basalt", "--model", "", null, "auto", true, "/chat", null, null);
        Check(basalt.LogParser == LogParserFamily.Basalt && basalt.SupportsStreamUsage,
              "basalt parser default");
        Check(basalt.Metrics == MetricsSchema.Basalt, "basalt metrics schema");
        var prom = Create("gguf", "--model", "", null, "prometheus", true, "/chat", null, null);
        Check(prom.Metrics == MetricsSchema.Prometheus, "explicit prometheus metrics schema");
        Check(basalt.WebUiEnabled && basalt.WebUiPath == "/chat", "web ui capability");

        var custom = Create("gguf", "-m", "llama", false, "none", false, "ui",
                            new[] { "--model-file" }, new[] { "--vision-file" },
                            versionTag: "engine-v2");
        Check(custom.LogParser == LogParserFamily.Llama && !custom.SupportsStreamUsage,
              "explicit stream capability wins");
        Check(custom.Metrics == MetricsSchema.None && !custom.WebUiEnabled &&
              custom.WebUiPath == "/ui", "metrics and web ui overrides");
        Check(custom.ModelFlags.Contains("--model-file") && custom.PathValueFlags.Contains("--vision-file"),
              "extra parameter flags");
        Check(custom.VersionTag == "engine-v2", "explicit engine version tag");
        var engine = new Engine { Capabilities = custom };
        Check(ReferenceEquals(engine.Capabilities, custom), "engine keeps one frozen capability instance");
        Check(Create("json", "--config", "strata", true, "auto", true, "/", null, null)
                  .ModelParameterMode == ModelParameterMode.ConfigFile,
              "config-file model mode");
        Check(Create("json", "--settings", "strata", true, "auto", true, "/",
                     null, null, "config").ModelParameterMode == ModelParameterMode.ConfigFile,
              "explicit config-file mode accepts custom flag");
        var noLogs = Create("gguf", "-m", "none", null, "auto", true, "/", null, null);
        Check(noLogs.LogParser == LogParserFamily.None && !noLogs.SupportsStreamUsage,
              "log parser can be disabled");
        var unknown = Create("mystery", "", "", null, "", true, "/", null, null);
        Check(unknown.LogParser == LogParserFamily.None && !unknown.SupportsStreamUsage &&
              unknown.Metrics == MetricsSchema.None, "unknown format fails closed");
    }

    private static void Check(bool condition, string name)
    {
        if (!condition)
            throw new InvalidOperationException("EngineCapabilities selftest failed: " + name);
    }
}
