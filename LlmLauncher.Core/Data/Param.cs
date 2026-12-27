using System.Collections.Generic;

namespace LlmLauncher.Data;

/// <summary>参数文件读取 + 规范化结果。</summary>
public sealed class Param
{
    /// <summary>规范化后的参数 token：引号已解析、绝对路径已重写、exe 名与模型参数已剔除。真正用于拼命令的就是它</summary>
    public List<string> Args { get; init; } = new();

    /// <summary>被重写的路径："旧 → 新"（UI 提示用）</summary>
    public List<string> Rewritten { get; init; } = new();

    /// <summary>来源 .txt 绝对路径；无同名 .txt 时为空。
    /// **可写**（不是 init）：读取失败时要清空它，让 `HasFile` 变回 false、改用默认参数。</summary>
    public string SourceFile { get; set; } = string.Empty;

    /// <summary>结构化参数档的来源描述（config.json 的「参数档」）；非空即表示有档可用。</summary>
    public string ProfileSource { get; set; } = string.Empty;

    public bool HasFile => !string.IsNullOrEmpty(SourceFile) || !string.IsNullOrEmpty(ProfileSource);
}
