using System.Text.Json.Serialization;

namespace LlmLauncher.Core;

/// <summary>目录设置提交的改动：只包含待写入 config.json 的引擎目录与模型目录（空串 = 删除该键）。</summary>
public sealed class DirectoryOverrides
{
    [JsonPropertyName("引擎目录")] public string? EngineDir { get; set; }
    [JsonPropertyName("模型目录")] public string? ModelDir { get; set; }

    public DirectoryOverrides Clone() => new()
    {
        EngineDir = EngineDir,
        ModelDir = ModelDir,
    };
}
