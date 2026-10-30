using System;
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

    /// <summary>辅助模型文件的前缀（如 gguf 的 <c>mmproj-</c>）：模型枚举据此排除视觉投影文件，
    /// 不当成可选模型。来自 config.json「辅助模型前缀」，空 = 不排除（旧行为里这条判据写死在
    /// ModelService 里只认 gguf+mmproj-；现由配置声明，见 docs/reference/config.md §2）。</summary>
    public string AuxModelPrefix { get; init; } = string.Empty;

    /// <summary>日志族："llama" / "ninfer" / "strata"；空 = 按模型格式推断（见 <see cref="EffectiveFamily"/>）。
    /// 来自 config.json「日志族」。新引擎若日志行格式与现有某族相同，声明它即可复用解析，不必改代码。</summary>
    public string LogFamily { get; init; } = string.Empty;

    /// <summary>引擎把「模型文件」当配置读 —— 传模型的 flag 是配置文件类（strata：`--config &lt;json&gt;`，
    /// 真正的引擎参数在那个 json 的 `args` 里，不在同名 .txt 里）。此时「参数文件」就是模型文件本身：
    /// 「打开参数文件」直接开它，参数卡也照实说，不再提示「无同名 .txt」。
    /// 判据取自 <see cref="ModelArgFlag"/> 而不是引擎名/格式名 —— 与 <see cref="IsLlamaFamily"/> 同一原则。</summary>
    public bool ModelIsConfigFile =>
        ModelArgFlag.Equals("--config", StringComparison.OrdinalIgnoreCase);

    /// <summary>生效引擎族：显式「日志族」优先；缺省按模型格式推断（ninfer → ninfer，其余 → llama）
    /// —— 与 T6 之前写死的判据逐字等价，老配置行为不变。</summary>
    private string EffectiveFamily =>
        LogFamily.Length > 0 ? LogFamily
        : ModelFormat.Equals("ninfer", StringComparison.OrdinalIgnoreCase) ? "ninfer" : "llama";

    /// <summary>是否 llama.cpp 系（解析族选择与 stream_options 发送的唯一判据）。
    /// 生效族取自 <see cref="EffectiveFamily"/>：配置「日志族」优先，缺省按格式推断。
    /// 测速窗据此决定发不发 <c>stream_options.include_usage</c>，<see cref="Core.LiveGenParser"/>
    /// 据此选解析族。别在别处再写一份按名字判的。</summary>
    public bool IsLlamaFamily => !EffectiveFamily.Equals("ninfer", StringComparison.OrdinalIgnoreCase);
}
