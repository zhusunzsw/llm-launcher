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
        string paramPath,
        string modelRoot,
        string templateRoot,
        IReadOnlyCollection<string> modelFormats,
        string parameterTier)
    {
        if (engine is null || model is null)
            return new ParamSelection(null, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                null, Array.Empty<CatalogDiagnostic>());

        var read = paramService.Read(paramPath, modelRoot, templateRoot, engine, modelFormats);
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
            var paramPath = Path.ChangeExtension(model.Path, ".txt");
            var absent = Read(service, config, engine, model, paramPath, root, root, formats, "默认");
            Check(absent.Diagnostics.Count == 0 && absent.Param is { HasFile: false } &&
                  absent.Plan?.Arguments.SequenceEqual(new[] { "-m", model.Path, "--port", "8081" }) == true,
                  "absent file has no warning and uses defaults");

            var unresolvedPath = Path.Combine(root, "missing", "prompt.txt");
            File.WriteAllText(paramPath, $"--port 8090 --prompt-file \"{unresolvedPath}\"");
            var unresolved = Read(service, config, engine, model, paramPath, root, root, formats, "默认");
            Check(unresolved.Diagnostics.Any(d => d.Kind == CatalogDiagnosticKind.Parameter &&
                      d.Path == unresolvedPath) &&
                  unresolved.Plan?.Arguments.SequenceEqual(
                      new[] { "-m", model.Path, "--port", "8090", "--prompt-file", unresolvedPath }) == true,
                  "unresolved path diagnostic survives selection and plan preserves argument");

            using (var heldFile = new FileStream(paramPath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var unreadable = Read(service, config, engine, model, paramPath, root, root, formats, "默认");
                Check(unreadable.Diagnostics.Any(d => d.Kind == CatalogDiagnosticKind.Parameter &&
                          d.Path == paramPath && d.Message.Contains("参数文件读取失败", StringComparison.Ordinal)) &&
                      unreadable.Param is { HasFile: false, Args.Count: 0 } &&
                      unreadable.Plan?.Arguments.SequenceEqual(
                          new[] { "-m", model.Path, "--port", "8081" }) == true,
                      "unreadable file diagnostic survives selection and plan uses defaults");
            }

            foreach (var (selectedEngine, selectedModel) in new (Engine?, Model?)[]
                     { (null, model), (engine, null), (null, null) })
            {
                var empty = Read(service, config, selectedEngine, selectedModel, paramPath, root, root, formats, "默认");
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
