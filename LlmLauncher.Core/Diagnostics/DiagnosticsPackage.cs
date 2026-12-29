using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace LlmLauncher.Core;

/// <summary>一次故障的脱敏诊断输入；ApiKey 只用于精确擦除，从不直接输出。</summary>
public sealed class DiagnosticsContext
{
    public string LauncherVersion { get; init; } = string.Empty;
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.Now;
    public string FailureTitle { get; init; } = string.Empty;
    public string FailureMessage { get; init; } = string.Empty;
    public string FailureHint { get; init; } = string.Empty;
    public int? ExitCode { get; init; }
    public string EngineDisplay { get; init; } = string.Empty;
    public string ModelDisplay { get; init; } = string.Empty;
    public string Preset { get; init; } = string.Empty;
    public string BinaryPath { get; init; } = string.Empty;
    public string ModelPath { get; init; } = string.Empty;
    public string Endpoint { get; init; } = string.Empty;
    public IReadOnlyList<string> Arguments { get; init; } = Array.Empty<string>();
    public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();
    public string GpuName { get; init; } = string.Empty;
    public double? VramFreeMib { get; init; }
    public double? VramTotalMib { get; init; }
    public string LogsDirectory { get; init; } = string.Empty;
    public string EngineLogPath { get; init; } = string.Empty;
    public IReadOnlyList<string> RecentErrors { get; init; } = Array.Empty<string>();
    public string? ApiKey { get; init; }
}

/// <summary>启动失败/异常退出的脱敏诊断包：汇总文本 + 最近错误日志，全部经同一套凭据擦除。</summary>
public static class DiagnosticsPackage
{
    public const int RecentErrorLimit = 20;
    public const string SummaryEntryName = "summary.txt";
    public const string RecentErrorsEntryName = "recent-errors.log";

    private static readonly Regex SecretFlagPattern = new(
        @"(?i)(--(?:api[-_]?key|token|password|secret|auth[-_]?token)\s*(?:=\s*|\s+))(""[^""]*""|'[^']*'|\S+)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex KeyValuePattern = new(
        @"(?i)((?:api[_-]?key|access[_-]?token|refresh[_-]?token|token|password|secret)\s*[=:]\s*)(""[^""]*""|'[^']*'|[^\s,;]+)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex BearerPattern = new(
        @"(?i)\bBearer\s+[A-Za-z0-9._~+/=-]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>擦除自由文本中的凭据：已知密钥原样替换 + 开关值 / key=value / Bearer 令牌规则。</summary>
    public static string Redact(string text, IEnumerable<string>? knownSecrets = null)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var result = text;
        if (knownSecrets is not null)
        {
            foreach (var secret in knownSecrets)
            {
                if (string.IsNullOrWhiteSpace(secret) || secret.Length < 3) continue;
                result = result.Replace(secret, "***", StringComparison.Ordinal);
            }
        }
        result = BearerPattern.Replace(result, "Bearer ***");
        result = SecretFlagPattern.Replace(result, "$1***");
        result = KeyValuePattern.Replace(result, "$1***");
        return result;
    }

    public static string BuildRedactedCommand(DiagnosticsContext context)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(context.BinaryPath)) parts.Add(QuoteIfNeeded(context.BinaryPath));
        parts.AddRange(LaunchPlanBuilder.RedactArguments(context.Arguments).Where(a => a.Length > 0).Select(QuoteIfNeeded));
        return string.Join(" ", parts);
    }

    public static string FormatEnvironment(IReadOnlyDictionary<string, string> environment)
    {
        if (environment.Count == 0) return "（无）";
        var builder = new StringBuilder();
        foreach (var pair in environment.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            builder.AppendLine($"  {pair.Key}={LaunchPlanBuilder.LogEnvValue(pair.Key, pair.Value)}");
        return builder.ToString().TrimEnd();
    }

    public static IReadOnlyList<string> TakeRecentErrors(IEnumerable<string> lines)
        => lines.Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => l.TrimEnd()).TakeLast(RecentErrorLimit).ToArray();

    public static string BuildSummary(DiagnosticsContext context)
    {
        var builder = new StringBuilder();
        builder.AppendLine("LlmLauncher 诊断包");
        builder.AppendLine("生成时间: " + context.Timestamp.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture));
        builder.AppendLine("启动器版本: " + Or(context.LauncherVersion));
        builder.AppendLine("故障类型: " + Or(context.FailureTitle));
        if (context.ExitCode is { } exitCode)
            builder.AppendLine("退出代码: " + exitCode.ToString(CultureInfo.InvariantCulture));
        builder.AppendLine("错误信息: " + Or(context.FailureMessage));
        if (!string.IsNullOrWhiteSpace(context.FailureHint))
            builder.AppendLine("提示: " + context.FailureHint);
        builder.AppendLine();
        builder.AppendLine("[引擎与模型]");
        builder.AppendLine("引擎: " + Or(context.EngineDisplay));
        builder.AppendLine("模型: " + Or(context.ModelDisplay));
        builder.AppendLine("参数档: " + Or(context.Preset));
        builder.AppendLine("可执行文件: " + Or(context.BinaryPath));
        builder.AppendLine("模型文件: " + Or(context.ModelPath));
        builder.AppendLine("端口/端点: " + Or(context.Endpoint));
        builder.AppendLine();
        builder.AppendLine("[启动参数（已脱敏）]");
        builder.AppendLine(Or(BuildRedactedCommand(context)));
        builder.AppendLine();
        builder.AppendLine("[环境变量（凭据类已脱敏）]");
        builder.AppendLine(FormatEnvironment(context.Environment));
        builder.AppendLine();
        builder.AppendLine("[显卡与显存]");
        builder.AppendLine("GPU: " + Or(context.GpuName));
        builder.AppendLine("显存: " + FormatVram(context));
        builder.AppendLine();
        builder.AppendLine("[日志]");
        builder.AppendLine("日志目录: " + Or(context.LogsDirectory));
        builder.AppendLine("本次引擎日志: " + Or(context.EngineLogPath));
        builder.AppendLine();
        builder.AppendLine($"[最近 {RecentErrorLimit} 条错误]");
        builder.Append(BuildRecentErrors(context));
        return Redact(builder.ToString(), Secrets(context));
    }

    public static string BuildRecentErrors(DiagnosticsContext context)
    {
        var lines = context.RecentErrors.Where(l => !string.IsNullOrWhiteSpace(l))
            .TakeLast(RecentErrorLimit).ToArray();
        if (lines.Length == 0) return "（未捕获到错误行）" + Environment.NewLine;
        var secrets = Secrets(context);
        return string.Join(Environment.NewLine, lines.Select(l => Redact(l, secrets))) + Environment.NewLine;
    }

    /// <summary>写出 zip 诊断包并返回完整路径；文件名按时间戳去重。</summary>
    public static string ExportZip(DiagnosticsContext context, string directory)
    {
        if (string.IsNullOrWhiteSpace(directory)) throw new ArgumentException("诊断包输出目录为空", nameof(directory));
        Directory.CreateDirectory(directory);
        var stamp = context.Timestamp.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var path = Path.Combine(directory, $"LlmLauncher-diagnostics-{stamp}.zip");
        var suffix = 2;
        while (File.Exists(path))
            path = Path.Combine(directory, $"LlmLauncher-diagnostics-{stamp}-{suffix++}.zip");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        WriteEntry(archive, SummaryEntryName, BuildSummary(context));
        WriteEntry(archive, RecentErrorsEntryName, BuildRecentErrors(context));
        return path;
    }

    private static void WriteEntry(ZipArchive archive, string name, string content)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
        using var stream = entry.Open();
        var bytes = new UTF8Encoding(false).GetBytes(content);
        stream.Write(bytes, 0, bytes.Length);
    }

    private static IReadOnlyList<string> Secrets(DiagnosticsContext context)
        => string.IsNullOrEmpty(context.ApiKey) ? Array.Empty<string>() : new[] { context.ApiKey };

    private static string FormatVram(DiagnosticsContext context)
        => context.VramFreeMib is { } free && context.VramTotalMib is { } total
            ? $"{free / 1024d:0.0} / {total / 1024d:0.0} GB 可用"
            : "—";

    private static string Or(string value) => string.IsNullOrWhiteSpace(value) ? "—" : value;

    private static string QuoteIfNeeded(string value)
        => value.Length == 0
            ? string.Empty
            : !value.Any(char.IsWhiteSpace) && value.IndexOf('"') < 0
                ? value
                : "\"" + value.Replace("\"", "\\\"") + "\"";

    public static void RunSelfTest()
    {
        const string secret = "sk-selftest-secret-123";
        var context = new DiagnosticsContext
        {
            LauncherVersion = "0.1.0+selftest",
            Timestamp = new DateTimeOffset(2026, 12, 29, 8, 0, 0, TimeSpan.FromHours(8)),
            FailureTitle = "启动失败",
            FailureMessage = "启动失败 Authorization: Bearer " + secret,
            FailureHint = "请检查引擎路径与参数。",
            ExitCode = 1,
            EngineDisplay = "Basalt v0.11.0",
            ModelDisplay = "Selftest-Model",
            Preset = "默认",
            BinaryPath = @"C:\selftest\basalt.exe",
            ModelPath = @"C:\selftest\model.gguf",
            Endpoint = "127.0.0.1:8092",
            Arguments = new[] { "-m", @"C:\selftest\model.gguf", "--api-key", secret, "--port", "8092" },
            Environment = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["LLM_API_KEY"] = secret,
                ["HOME"] = @"C:\Users\demo",
            },
            GpuName = "Selftest GPU",
            VramFreeMib = 12288,
            VramTotalMib = 16384,
            LogsDirectory = @"C:\selftest\logs",
            EngineLogPath = @"C:\selftest\logs\engine.log",
            RecentErrors = new[] { "error: api_key=" + secret, "warn: port busy", "error: exit code 1" },
            ApiKey = secret,
        };

        var summary = BuildSummary(context);
        Check(!summary.Contains(secret, StringComparison.Ordinal), "diagnostics summary redacts secret");
        Check(summary.Contains("--api-key ***", StringComparison.Ordinal), "diagnostics redacts secret flag value");
        Check(summary.Contains("8092", StringComparison.Ordinal) && summary.Contains("Selftest GPU", StringComparison.Ordinal), "diagnostics keeps non-secret context");
        Check(summary.Contains("LLM_API_KEY=***", StringComparison.Ordinal), "diagnostics redacts secret env");
        Check(summary.Contains(@"HOME=C:\Users\demo", StringComparison.Ordinal), "diagnostics keeps non-secret env");
        Check(summary.Contains("error: api_key=***", StringComparison.Ordinal), "diagnostics redacts recent error lines");
        Check(summary.Contains("12.0 / 16.0 GB 可用", StringComparison.Ordinal), "diagnostics includes vram");
        Check(Redact("--token topsecret") == "--token ***", "diagnostics redacts inline token");
        Check(Redact("Authorization: Bearer abc.def-ghi") == "Authorization: Bearer ***", "diagnostics redacts bearer");

        var limit = TakeRecentErrors(Enumerable.Range(1, 25).Select(i => "err " + i));
        Check(limit.Count == RecentErrorLimit && limit[0] == "err 6" && limit[^1] == "err 25", "diagnostics keeps last N errors");

        var directory = Path.Combine(Path.GetTempPath(), "llm-diag-selftest-" + Guid.NewGuid().ToString("N"));
        try
        {
            var zipPath = ExportZip(context, directory);
            Check(File.Exists(zipPath), "diagnostics zip exported");
            using var archive = ZipFile.OpenRead(zipPath);
            Check(archive.GetEntry(SummaryEntryName) is not null && archive.GetEntry(RecentErrorsEntryName) is not null,
                "diagnostics zip entries present");
            foreach (var entry in archive.Entries)
            {
                using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
                var content = reader.ReadToEnd();
                Check(!content.Contains(secret, StringComparison.Ordinal), "diagnostics zip contains no secret");
            }
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch { }
        }
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("DiagnosticsPackage selftest " + message);
    }
}
