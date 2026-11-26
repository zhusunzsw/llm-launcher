using System;
using System.Collections.Generic;
using LlmLauncher.Data;

namespace LlmLauncher.Core;

/// <summary>一次选择读取的三件套：参数文件、模型环境变量、启动计划（IR-10：预览与执行同源）。</summary>
public sealed record ParamSelection(
    Param? Param,
    IReadOnlyDictionary<string, string> Environment,
    LaunchPlan? Plan);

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
            return new ParamSelection(null, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase), null);

        var param = paramService.Read(paramPath, modelRoot, templateRoot, engine, modelFormats).Param;
        var environment = config.ReadModelEnv(model.Path).Environment;
        var plan = LaunchPlanBuilder.Build(engine, model, param, environment, null, parameterTier);
        return new ParamSelection(param, environment, plan);
    }
}
