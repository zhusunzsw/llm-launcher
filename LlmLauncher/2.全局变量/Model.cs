using System;

namespace LlmLauncher.Data;

/// <summary>模型。</summary>
public sealed class Model
{
    /// <summary>显示名：相对 `模型/models` 根的路径（去扩展名）。
    /// 用相对路径而非纯文件名 —— 真实仓库里 `mmproj-*.gguf` 等文件在子目录中重名，纯文件名无法区分。</summary>
    public string Display { get; init; } = string.Empty;

    /// <summary>模型文件绝对路径</summary>
    public string Path { get; init; } = string.Empty;

    // 格式由 engine.ModelFormat 决定，Model 自身不再重复存储

    /// <summary>同名 .txt 的绝对路径（= 模型路径换扩展名为 .txt）；不存在则为空</summary>
    public string ParamPath { get; init; } = string.Empty;

    public bool HasParamFile => !string.IsNullOrEmpty(ParamPath);

    /// <summary>文件字节数（-1 = 没取到）。只在**选中**时才填：枚举阶段对整个模型目录做 stat，
    /// 模型多时（几十上百 GB 权重躺在盘上）会让切引擎卡在 UI 线程。</summary>
    public long SizeBytes { get; set; } = -1;

    /// <summary>文件修改时间（<see cref="DateTime.MinValue"/> = 没取到）。同 <see cref="SizeBytes"/>，惰性填。</summary>
    public DateTime Modified { get; set; } = DateTime.MinValue;

    /// <summary>「1.94 GB · 2026-08-14」；取不到则空串（参数卡里显示一行空白比显示 "0 B" 好）。</summary>
    public string SizeText
    {
        get
        {
            if (SizeBytes < 0) return string.Empty;
            // 与主窗 FormatSize 同一口径：1 MB 以下按 KB（strata 的描述符只有几 KB，按 MB 取整会是 "0 MB"）
            var size = SizeBytes < 1048576
                ? (SizeBytes / 1024.0).ToString("0.#") + " KB"
                : SizeBytes / 1073741824.0 >= 1
                    ? $"{SizeBytes / 1073741824.0:0.00} GB"
                    : $"{SizeBytes / 1048576.0:0} MB";
            return Modified == DateTime.MinValue ? size : $"{size} · {Modified:yyyy-MM-dd}";
        }
    }
}
