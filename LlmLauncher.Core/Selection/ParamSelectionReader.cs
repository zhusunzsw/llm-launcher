using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LlmLauncher.Data;

namespace LlmLauncher.Core;

/// <summary>一次选择读取的参数、诊断、模型环境变量与启动计划（预览与执行同源）。</summary>
public sealed record ParamSelection(
    Param? Param,
    IReadOnlyDictionary<string, string> Environment,
    LaunchPlan? Plan,
    IReadOnlyList<CatalogDiagnostic> Diagnostics);

/// <summary>
/// 把「读参数文件 + 读模型环境变量 + 生成启动计划」合成一次调用（IR-10）。
/// 先读后算，计划用的是本次读到的环境变量，不会拿到上一次的值。
/// </summary>
public static class ParamSelectionReader
{
    public static ParamSelection Read(
        ParamService paramService,
        ConfigService config,
        Engine? engine,
        Model? model,
        string? tierTag,
        string modelRoot,
        string templateRoot,
        IReadOnlyCollection<string> modelFormats,
        string parameterTier)
    {
        if (engine is null || model is null)
            return new ParamSelection(null, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                null, Array.Empty<CatalogDiagnostic>());

        var profile = config.GetParamProfile(modelRoot, model.Path, tierTag);
        var read = paramService.ReadProfile(profile, modelRoot, templateRoot, engine, modelFormats);
        var environment = config.ReadModelEnv(model.Path).Environment;
        var plan = LaunchPlanBuilder.Build(engine, model, read.Param, environment, null, parameterTier);
        return new ParamSelection(read.Param, environment, plan, read.Diagnostics);
    }

    internal static void RunSelfTest()
    {
        var root = Path.Combine(Path.GetTempPath(), "llm-selection-selftest-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root);
        }
        catch
        {
            root = Path.Combine(AppContext.BaseDirectory, "llm-selection-selftest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
        }
        try
        {
            File.WriteAllText(Path.Combine(root, "config.json"), "{}");
            var config = new ConfigService(root, root);
            var service = new ParamService();
            var formats = new[] { "gguf" };
            var model = new Model { Path = Path.Combine(root, "model.gguf") };
            File.WriteAllText(model.Path, "model");
            var engine = new Engine
            {
                Name = "selection-selftest",
                BinaryPath = Path.Combine(root, "engine.exe"),
                DefaultArgs = new[] { "--port", "8081" },
                Capabilities = EngineCapabilities.Create(
                    "gguf", "-m", "llama", false, "none", true, "/", null, null),
            };
            var absent = Read(service, config, engine, model, "", root, root, formats, "默认");
            Check(absent.Diagnostics.Count == 0 && absent.Param is { HasFile: false } &&
                  absent.Plan?.Arguments.SequenceEqual(new[] { "-m", model.Path, "--port", "8081" }) == true,
                  "absent file has no warning and uses defaults");

            var unresolvedPath = Path.Combine(root, "missing", "prompt.txt");
            Check(config.SaveParamProfiles(new Dictionary<string, ModelParamProfiles>
            {
                [ConfigService.ModelKey(root, model.Path)] = new()
                {
                    Tiers = new Dictionary<string, ParamProfile>
                    {
                        ["默认"] = new() { Args = new List<string> { "--port", "8090", "--prompt-file", unresolvedPath } },
                    },
                },
            }, out var saveError), "save structured profile: " + saveError);
            var unresolved = Read(service, config, engine, model, "", root, root, formats, "默认");
            Check(unresolved.Diagnostics.Any(d => d.Kind == CatalogDiagnosticKind.Parameter &&
                      d.Path == unresolvedPath) &&
                  unresolved.Plan?.Arguments.SequenceEqual(
                      new[] { "-m", model.Path, "--port", "8090", "--prompt-file", unresolvedPath }) == true,
                  "unresolved path diagnostic survives structured selection and plan preserves argument");

            // 同格式多引擎共享模型时，参数档里的旧模型 flag 必须按当前引擎重新剔除并给出诊断。
            Check(config.SaveParamProfiles(new Dictionary<string, ModelParamProfiles>
            {
                [ConfigService.ModelKey(root, model.Path)] = new()
                {
                    Tiers = new Dictionary<string, ParamProfile>
                    {
                        ["默认"] = new() { Args = new List<string> { "--model", "other.gguf", "--port", "8090" } },
                    },
                },
            }, out var sharedError), "save shared profile: " + sharedError);
            var shared = Read(service, config, engine, model, "", root, root, formats, "默认");
            Check(shared.Plan?.Arguments.SequenceEqual(new[] { "-m", model.Path, "--port", "8090" }) == true &&
                  shared.Diagnostics.Any(d => d.Kind == CatalogDiagnosticKind.Parameter && d.Message.Contains("不匹配") &&
                                             d.Message.Contains("已按当前引擎规范化")),
                  "structured profile re-normalizes model flags for current engine");

            Check(config.SaveParamProfiles(new Dictionary<string, ModelParamProfiles>
            {
                [ConfigService.ModelKey(root, model.Path)] = new()
                {
                    Tiers = new Dictionary<string, ParamProfile>
                    {
                        ["默认"] = new() { Args = new List<string> { "--port", "8090", "--prompt-file", unresolvedPath } },
                    },
                },
            }, out var restoreError), "restore unresolved profile: " + restoreError);
            var named = Read(service, config, engine, model, "fast", root, root, formats, "fast");
            Check(named.Param is { HasFile: false } &&
                  named.Plan?.Arguments.SequenceEqual(new[] { "-m", model.Path, "--port", "8081" }) == true,
                  "missing named tier does not fall back to another tier");

            foreach (var (selectedEngine, selectedModel) in new (Engine?, Model?)[]
                     { (null, model), (engine, null), (null, null) })
            {
                var empty = Read(service, config, selectedEngine, selectedModel, "", root, root, formats, "默认");
                Check(empty.Param is null && empty.Plan is null && empty.Environment.Count == 0 &&
                      empty.Diagnostics.Count == 0, "empty selection clears prior diagnostics and plan");
            }
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("ParamSelectionReader selftest failed: " + name);
    }
}
