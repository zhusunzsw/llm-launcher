namespace LLM启动器.Data;

/// <summary>模型。</summary>
public sealed class Model
{
    /// <summary>显示名：相对 `模型/models` 根的路径（去扩展名）。
    /// 用相对路径而非纯文件名 —— 真实仓库里 `mmproj-*.gguf` 等文件在子目录中重名，纯文件名无法区分。</summary>
    public string Display { get; init; } = string.Empty;

    /// <summary>模型文件绝对路径</summary>
    public string Path { get; init; } = string.Empty;

    /// <summary>格式："gguf" / "ninfer"（小写，不含点）</summary>
    public string Format { get; init; } = string.Empty;

    /// <summary>对应引擎标识（llama_cpp / NInfer）</summary>
    public string EngineName { get; init; } = string.Empty;

    /// <summary>同名 .txt 的绝对路径（= 模型路径换扩展名为 .txt）；不存在则为空</summary>
    public string ParamPath { get; init; } = string.Empty;

    public bool HasParamFile => !string.IsNullOrEmpty(ParamPath);
}
