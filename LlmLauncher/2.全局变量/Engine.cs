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

    /// <summary>引擎默认参数（**无同名 .txt 时**才用；来自 config.json）</summary>
    public IReadOnlyList<string> DefaultArgs { get; init; } = new List<string>();

    /// <summary>Frozen effective capabilities; built once by EngineService from config.</summary>
    public EngineCapabilities Capabilities { get; init; } = EngineCapabilities.Create(
        string.Empty, string.Empty, string.Empty, null, string.Empty,
        null, "/", null, null);

    public string AuxModelPrefix => Capabilities.AuxModelPrefix;

    /// <summary>引擎把「模型文件」当配置读 —— 传模型的 flag 是配置文件类（strata：`--config &lt;json&gt;`，
    /// 真正的引擎参数在那个 json 的 `args` 里，不在同名 .txt 里）。此时「参数文件」就是模型文件本身：
    /// 「打开参数文件」直接开它，参数卡也照实说，不再提示「无同名 .txt」。
    /// 判据来自显式模型参数能力，而不是引擎名/格式名。</summary>
    public bool ModelIsConfigFile => Capabilities.ModelIsConfigFile;
}
