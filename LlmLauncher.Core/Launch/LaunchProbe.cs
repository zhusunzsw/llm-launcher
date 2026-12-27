using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace LlmLauncher.Core;

/// <summary>启动前的参数解析与端口探测：从最终参数列表里取 host/port/api-key，判断端口是否被占、
/// 找替代端口、查出占用者是谁。全是无状态纯函数（只读参数列表 + 系统调用），所以从 MainForm 里搬出来
/// —— 主窗不该既管界面又内嵌 netstat 文本解析。</summary>
public static class LaunchProbe
{
    /// <summary>从最终参数列表解析 --host/--port；找不到或端口越界返回 null。</summary>
    public static EngineEndpoint? FindEndpoint(IReadOnlyList<string> args)
    {
        string? host = null;
        var port = 0;
        for (var i = 0; i < args.Count; i++)
        {
            if (args[i] == "--host" && i + 1 < args.Count) host = args[++i];
            else if (args[i].StartsWith("--host=", StringComparison.Ordinal))
                host = args[i]["--host=".Length..];
            else if (args[i] == "--port" && i + 1 < args.Count && int.TryParse(args[++i], out var p))
                port = p;
            else if (args[i].StartsWith("--port=", StringComparison.Ordinal) &&
                     int.TryParse(args[i]["--port=".Length..], out var inlinePort))
                port = inlinePort;
        }
        return !string.IsNullOrWhiteSpace(host) && port is >= 1 and <= 65535
            ? new EngineEndpoint(host, port)
            : null;
    }

    /// <summary>从最终参数列表解析 <c>--api-key</c>，供测速请求带 Authorization 头。
    /// 引擎允许重复该 flag（多个 key 累加）与逗号分隔多 key（KVMem README「API keys are additive」），
    /// 客户端任选其一即可 —— 取最后一次出现的第一个 key。
    /// ponytail: 不解析 <c>--api-key-file</c>（读文件取 key）；现网模型 txt 只用 --api-key，
    /// 真有人用文件写法时在此处补 File.ReadAllLines 取首个非注释行即可。</summary>
    public static string? FindApiKey(IReadOnlyList<string> args)
    {
        string? key = null;
        for (var i = 0; i < args.Count; i++)
        {
            if (args[i] == "--api-key" && i + 1 < args.Count)
                key = args[++i].Split(',')[0].Trim();
            else if (args[i].StartsWith("--api-key=", StringComparison.Ordinal))
                key = args[i]["--api-key=".Length..].Split(',')[0].Trim();
        }

        return string.IsNullOrEmpty(key) ? null : key;
    }

    /// <summary>端口能不能 bind —— 比「进程在不在」更早、更准的启动前信号。
    /// 只做一次 try-listen 再立刻释放，不干扰真正要 bind 的子进程（时序上先于 Start）。
    /// ExclusiveAddressUse 显式置 true 只是消歧义（实测 .NET 下两种设置都会在已占用端口上抛
    /// SocketException，不存在「占用却 bind 成功」的误报）。</summary>
    public static bool IsPortFree(string host, int port)
    {
        try
        {
            var addr = System.Net.IPAddress.TryParse(host, out var ip)
                ? ip
                : System.Net.IPAddress.Loopback;
            var l = new TcpListener(addr, port) { ExclusiveAddressUse = true };
            l.Start();
            l.Stop();
            return true;
        }
        catch { return false; }   // 占用 / 权限 / 地址不可用：一律按「不空闲」提示
    }

    /// <summary>在 <paramref name="host"/> 上找一个空闲端口：从 <paramref name="from"/>+1 起试到 +50。
    /// 找不到返回 null（提示里就不提替代端口，绝不编一个可能也不空闲的号）。</summary>
    public static int? FindFreePort(string host, int from)
    {
        for (var p = from + 1; p <= from + 50 && p <= 65535; p++)
            if (IsPortFree(host, p)) return p;
        return null;
    }

    /// <summary>占用端口的进程名 + PID，用于提示里说清「谁占着」。取不到返回 null（不猜）。
    /// 用系统自带 netstat，不引新依赖；失败一律静默降级成「只知道被占」。
    /// ponytail: 只解析 IPv4/TCP（netstat -p TCP）；IPv6-only 监听会解析不到 → 返回 null，
    /// 提示退化成「端口被占用」不说占用者，不影响换端口这个主要动作。</summary>
    public static string? OccupierOf(int port)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName               = Path.Combine(Environment.SystemDirectory, "netstat.exe"),
                UseShellExecute        = false,
                CreateNoWindow         = true,
                RedirectStandardOutput = true,
            };
            psi.ArgumentList.Add("-ano");
            psi.ArgumentList.Add("-p");
            psi.ArgumentList.Add("TCP");
            using var np = Process.Start(psi);
            if (np == null) return null;
            var outp = np.StandardOutput.ReadToEnd();   // netstat -ano 秒回，不必异步
            np.WaitForExit(3000);

            // 列：协议 本地地址 外部地址 状态 PID。**状态在第 4 列、PID 在第 5 列** ——
            // 不能拿行尾判状态（行尾是 PID）。状态名在中文 Windows 上仍是英文 LISTENING。
            var suffix = ":" + port;
            foreach (var line in outp.Split('\n'))
            {
                var cols = line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (cols.Length < 5) continue;                        // 表头 / UDP / TIME_WAIT 行
                if (cols[3] != "LISTENING") continue;                 // 只看监听中的
                if (!cols[1].EndsWith(suffix, StringComparison.Ordinal)) continue;  // 避免 :80801 误配 :8080
                var pid = cols[^1];
                try
                {
                    using var op = Process.GetProcessById(int.Parse(pid));
                    return $"{op.ProcessName} (PID {pid})";
                }
                catch { return $"PID {pid}"; }   // 拿不到名字（权限）也别丢 PID
            }
        }
        catch { }
        return null;
    }
}

/// <summary>探针给出的能力初值与逐条依据；null 字段 = 无证据，留给人工确认。</summary>
public sealed record EngineProbeSuggestion(
    string? ModelFormat,
    string? ModelArgFlag,
    string? ModelParameterMode,
    string? LogFamily,
    string? MetricsMode,
    bool? SupportsStreamUsage,
    string? WebUiPath,
    string Evidence,
    string ProbeCommand);

public sealed record EngineProbeResult(
    bool Success,
    string RawOutput,
    string? Error,
    EngineProbeSuggestion? Suggestion)
{
    public static EngineProbeResult Failure(string raw, string reason) => new(false, raw, reason, null);
}

/// <summary>「添加引擎」用的两档探针：先 --help，信息不足再空跑（限时并杀进程树，防止把服务真起起来）。
/// 只给初值与依据，不猜能力；失败返回原始输出与手工填写指引，绝不生成条目。</summary>
public static class EngineProbe
{
    private const int HelpTimeoutMs = 6000;
    private const int DryRunTimeoutMs = 3500;
    private const int MaxOutputChars = 32768;

    public static async Task<EngineProbeResult> ProbeAsync(string exePath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            return EngineProbeResult.Failure(string.Empty, $"exe路径不存在或为空：{exePath}");
        var ext = Path.GetExtension(exePath).ToLowerInvariant();
        if (ext is not (".exe" or ".bat" or ".cmd"))
            return EngineProbeResult.Failure(string.Empty, $"仅支持 .exe 与 .bat/.cmd 转发壳，当前为 {ext}");

        var help = await RunAsync(exePath, new[] { "--help" }, HelpTimeoutMs, ct).ConfigureAwait(false);
        var raw = help;
        var command = "--help";
        if (!LooksInformative(help))
        {
            var dry = await RunAsync(exePath, Array.Empty<string>(), DryRunTimeoutMs, ct).ConfigureAwait(false);
            raw = string.IsNullOrWhiteSpace(help)
                ? dry
                : help + "\n--- 空跑 ---\n" + dry;
            command = "--help + 空跑";
        }

        if (!LooksInformative(raw))
            return EngineProbeResult.Failure(raw,
                $"探针（{command}）未返回可判定的参数信息；不生成条目、不猜能力。" +
                " 请按 docs/reference/import-engine.md 手工填写，或检查 exe路径 是否正确。");

        var lines = raw.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToArray();
        var evidence = lines.Where(IsEvidenceLine).Take(6).ToArray();
        return new EngineProbeResult(true, raw, null, new EngineProbeSuggestion(
            InferModelFormat(lines),
            InferModelArgFlag(lines, out var mode),
            mode,
            InferLogFamily(lines),
            InferMetrics(lines),
            InferStreamUsage(lines),
            HasFlag(lines, "--host") && HasFlag(lines, "--port") ? "/" : null,
            string.Join("\n", evidence),
            command));
    }

    private static async Task<string> RunAsync(string exePath, IReadOnlyList<string> args, int timeoutMs,
        CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            WorkingDirectory = Path.GetDirectoryName(exePath)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        try
        {
            using var proc = Process.Start(psi);
            if (proc is null) return string.Empty;
            var stdout = proc.StandardOutput.ReadToEndAsync();
            var stderr = proc.StandardError.ReadToEndAsync();
            using var reg = ct.Register(() => TryKill(proc));
            var exit = proc.WaitForExitAsync(ct);
            if (await Task.WhenAny(exit, Task.Delay(timeoutMs, ct)).ConfigureAwait(false) != exit)
            {
                TryKill(proc);
                await Task.WhenAny(exit, Task.Delay(1000)).ConfigureAwait(false);
            }
            var text = (await stdout.ConfigureAwait(false)) + "\n" + (await stderr.ConfigureAwait(false));
            return text.Length > MaxOutputChars ? text[..MaxOutputChars] + "\n...（输出已截断）" : text;
        }
        catch (OperationCanceledException)
        {
            return string.Empty;
        }
        catch (Exception ex)
        {
            return "探针执行失败：" + ex.Message;
        }
    }

    private static void TryKill(Process proc)
    {
        try { proc.Kill(entireProcessTree: true); } catch { }
    }

    private static bool LooksInformative(string text) =>
        text.IndexOf("--model", StringComparison.OrdinalIgnoreCase) >= 0 ||
        text.IndexOf("--config", StringComparison.OrdinalIgnoreCase) >= 0 ||
        text.IndexOf("--host", StringComparison.OrdinalIgnoreCase) >= 0 ||
        text.IndexOf("--port", StringComparison.OrdinalIgnoreCase) >= 0 ||
        text.IndexOf("usage:", StringComparison.OrdinalIgnoreCase) >= 0 ||
        text.IndexOf("options:", StringComparison.OrdinalIgnoreCase) >= 0 ||
        Regex.IsMatch(text, @"(^|\s)-m(\s|$)");

    private static bool HasFlag(IReadOnlyList<string> lines, string flag) =>
        lines.Any(l => l.IndexOf(flag, StringComparison.OrdinalIgnoreCase) >= 0);

    private static bool IsEvidenceLine(string line) =>
        line.IndexOf("--model", StringComparison.OrdinalIgnoreCase) >= 0 ||
        line.IndexOf("--config", StringComparison.OrdinalIgnoreCase) >= 0 ||
        line.IndexOf("--host", StringComparison.OrdinalIgnoreCase) >= 0 ||
        line.IndexOf("--port", StringComparison.OrdinalIgnoreCase) >= 0 ||
        line.IndexOf("--metrics", StringComparison.OrdinalIgnoreCase) >= 0 ||
        line.IndexOf("usage:", StringComparison.OrdinalIgnoreCase) >= 0 ||
        Regex.IsMatch(line, @"(^|\s)-m(\s|$)");

    private static string? InferModelArgFlag(IReadOnlyList<string> lines, out string? mode)
    {
        if (HasFlag(lines, "--config")) { mode = "config"; return "--config"; }
        if (HasFlag(lines, "--model")) { mode = "flag"; return "--model"; }
        if (lines.Any(l => Regex.IsMatch(l, @"(^|\s)-m(\s|$)"))) { mode = "flag"; return "-m"; }
        // 有 HTTP 选项但没看到模型 flag：不猜 flag，也不擅自判位置参数。
        mode = null;
        return null;
    }

    private static string? InferModelFormat(IReadOnlyList<string> lines)
    {
        var text = string.Join("\n", lines);
        foreach (var (ext, keyword) in new[]
                 {
                     ("gguf", ".gguf"), ("ninfer", ".ninfer"), ("strata", ".strata"),
                     ("basalt", ".basalt"), ("cyber", ".cyber"), ("json", ".json"),
                 })
            if (text.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0) return ext;
        return null;
    }

    private static string? InferLogFamily(IReadOnlyList<string> lines)
    {
        var text = string.Join("\n", lines);
        if (text.Contains("n_gen =", StringComparison.Ordinal)) return "llama";
        if (text.Contains("INFO  throughput", StringComparison.Ordinal) ||
            text.Contains("n_predict", StringComparison.Ordinal)) return "ninfer";
        if (text.Contains("thinking:", StringComparison.Ordinal)) return "strata";
        if (text.Contains("[server] live", StringComparison.Ordinal)) return "basalt";
        return null;
    }

    private static string? InferMetrics(IReadOnlyList<string> lines)
    {
        var text = string.Join("\n", lines);
        if (text.IndexOf("--metrics", StringComparison.OrdinalIgnoreCase) >= 0 &&
            text.IndexOf("prometheus", StringComparison.OrdinalIgnoreCase) >= 0) return "prometheus";
        if (text.Contains("basalt", StringComparison.OrdinalIgnoreCase)) return "basalt";
        if (text.Contains("strata", StringComparison.OrdinalIgnoreCase)) return "strata";
        return null;
    }

    private static bool? InferStreamUsage(IReadOnlyList<string> lines)
    {
        var text = string.Join("\n", lines);
        if (text.IndexOf("stream_options", StringComparison.OrdinalIgnoreCase) >= 0 ||
            text.IndexOf("timings", StringComparison.OrdinalIgnoreCase) >= 0) return true;
        return null;
    }

    internal static void RunSelfTest()
    {
        var help = new EngineProbeSuggestion("gguf", "-m", "flag", "llama", "prometheus", true, "/", "e", "--help");
        Check(help.ModelArgFlag == "-m" && help.MetricsMode == "prometheus", "probe suggestion fields");
        var failed = EngineProbeResult.Failure("raw", "reason");
        Check(!failed.Success && failed.Suggestion is null, "probe failure never guesses capabilities");
        var missing = ProbeAsync(Path.Combine(Path.GetTempPath(), "missing-probe-" + Guid.NewGuid().ToString("N") + ".exe"),
            CancellationToken.None).GetAwaiter().GetResult();
        Check(!missing.Success && missing.Suggestion is null, "missing exe fails closed");

        var dir = Path.Combine(Path.GetTempPath(), "llm-launcher-probe-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            var helpBat = Path.Combine(dir, "fake-engine.bat");
            File.WriteAllText(helpBat,
                "@echo off\necho usage: fake --model path/to/model.gguf --host 127.0.0.1 --port 8080 --metrics prometheus\n");
            var ok = ProbeAsync(helpBat, CancellationToken.None).GetAwaiter().GetResult();
            var hint = ok.Suggestion;
            Check(ok.Success && hint is not null && hint.ModelArgFlag == "--model" &&
                  hint.ModelFormat == "gguf" && hint.WebUiPath == "/" &&
                  hint.MetricsMode == "prometheus", "probe infers fields from --help");
            Check(hint is not null && hint.Evidence.Contains("--model"), "probe carries evidence lines");

            var emptyBat = Path.Combine(dir, "empty.bat");
            File.WriteAllText(emptyBat, "@echo off\n");
            var fail = ProbeAsync(emptyBat, CancellationToken.None).GetAwaiter().GetResult();
            Check(!fail.Success && fail.Suggestion is null && !string.IsNullOrWhiteSpace(fail.Error),
                "uninformative probe fails closed without guessing");
        }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("EngineProbe selftest failed: " + name);
    }
}
