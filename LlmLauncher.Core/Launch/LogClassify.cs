using System;

namespace LlmLauncher.Core;

public enum EngineLogLevel { Info, Warn, Error, Ok }

/// <summary>UI 框架无关的 RGB 颜色值（R/G/B 各 0..255）。各 UI 层自行映射到自己的 Color 类型。</summary>
public readonly record struct LogRgb(byte R, byte G, byte B)
{
    /// <summary>#RRGGBB，供按字符串解析颜色的 UI 框架直接用。</summary>
    public string ToHtml() => $"#{R:X2}{G:X2}{B:X2}";
}

/// <summary>日志行分级着色（**唯一一份**）。主窗（引擎控制台）与测速窗（自己的进度行）共用。
/// 原先两份实现已分叉：测速窗只有关键词表，看不到 llama.cpp 的 `E srv` / `W common` 单字母级别，
/// 也没有 `" ready"` 前导空格判据（缺了它，每 5 秒一次的 `decode-ready` 心跳被着成绿色）。</summary>
public static class LogClassify
{
    // AV-01：原 System.Drawing.Color 常量改成 UI 无关的 LogRgb，数值保持不变（#9AA4B2 / #D29922 / #F85149 / #3FB950）。
    public static readonly LogRgb Info = new(154, 164, 178);
    public static readonly LogRgb Warn = new(210, 153, 34);
    public static readonly LogRgb Err  = new(248, 81, 73);
    public static readonly LogRgb Ok   = new(63, 185, 80);

    public static EngineLogLevel ClassifyLevel(string line)
    {
        // llama.cpp 在时间戳后打**单个大写级别字母**：`E srv` / `W common` / `I cmn`。
        // 纯关键词表匹配不到它 —— 实测 2 条 `E srv` 错误、10 条 `W srv` 警告被着成了普通灰。
        // 判据收紧到「空格 + 单字母 + 空格 + 小写子系统名」，避免把正文里孤立的大写字母当级别。
        // 级别优先于关键词：显式标了 E 就是错误，哪怕正文没写 error。
        // 只扫行首 40 字符：级别标记总在时间戳之后，限定前缀可避免正文里的 "the E string" 被误判。
        var scanEnd = Math.Min(line.Length - 1, 40);
        for (var i = 1; i + 1 < scanEnd; i++)
        {
            if (line[i - 1] != ' ' || line[i + 1] != ' ') continue;
            var c = line[i];
            if (c != 'E' && c != 'W') continue;
            var j = i + 2;
            if (j >= line.Length || !char.IsLower(line[j])) continue;
            return c == 'E' ? EngineLogLevel.Error : EngineLogLevel.Warn;
        }

        if (line.Contains("错误") || line.Contains("失败") || line.Contains('✗') ||
            line.Contains("error", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("exception", StringComparison.OrdinalIgnoreCase)) return EngineLogLevel.Error;
        if (line.Contains("警告") || line.Contains('⚠') || line.Contains("取消") ||
            line.Contains("warn", StringComparison.OrdinalIgnoreCase)) return EngineLogLevel.Warn;
        // 必须带**前导空格**：`engine ready` / `weights ready` 才是就绪，
        // 而 `decode-ready` 是每 5 秒一次的心跳（实测 86 条 throughput 行里 56 条因此被着成绿）。
        if (line.Contains("就绪") || line.Contains("完成") || line.Contains("结束") ||
            line.Contains("复用生效") ||
            line.Contains(" ready", StringComparison.OrdinalIgnoreCase)) return EngineLogLevel.Ok;
        return EngineLogLevel.Info;
    }

    public static LogRgb ColorFor(EngineLogLevel level) => level switch
    {
        EngineLogLevel.Warn => Warn,
        EngineLogLevel.Error => Err,
        EngineLogLevel.Ok => Ok,
        _ => Info,
    };

    public static LogRgb Classify(string line) => ColorFor(ClassifyLevel(line));
}
