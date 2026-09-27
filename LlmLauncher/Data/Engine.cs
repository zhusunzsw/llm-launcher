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
