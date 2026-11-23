using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;

namespace LlmLauncher.Core;

/// <summary>启动前的参数解析与端口探测：从最终参数列表里取 host/port/api-key，判断端口是否被占、
/// 找替代端口、查出占用者是谁。全是无状态纯函数（只读参数列表 + 系统调用），所以从 MainForm 里搬出来
/// —— 主窗不该既管界面又内嵌 netstat 文本解析。</summary>
public static class LaunchProbe
{
    /// <summary>从最终参数列表解析 --host/--port；找不到返回 null。</summary>
    public static (string Host, int Port)? FindHostPort(IReadOnlyList<string> args)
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
        return host != null && port > 0 ? (host, port) : null;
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

    /// <summary>网页对话地址：5 个引擎的 WebUI 都挂在 <c>GET /</c>（llama.cpp 的 --webui 默认 enabled；
    /// NInfer 的 --no-webui 不传即内嵌提供），所以一律 <c>http://host:port/</c>，无需额外 flag。
    /// 只做地址拼装，不带 <c>--api-key</c> —— 实测 WebUI 不需要它（<c>GET /</c> 无 key 返回 200，
    /// 而 <c>/v1/models</c> 无 key 返回 401），把 key 写进地址栏等于留在浏览器历史里，不做。</summary>
    public static string WebUiUrl(string host, int port, string path = "/")
    {
        // 0.0.0.0 / :: 表示「监听全部网卡」，浏览器连不上这两个地址，换回环；
        // 含冒号的 IPv6 字面量必须加方括号，否则端口会被解析成路径的一部分。
        var h = host is "0.0.0.0" or "::" or "[::]" ? "127.0.0.1" : host;
        if (h.Contains(':') && !h.StartsWith('[')) h = "[" + h + "]";
        var p = string.IsNullOrWhiteSpace(path) ? "/" : path.Trim();
        if (!p.StartsWith("/", StringComparison.Ordinal)) p = "/" + p;
        return $"http://{h}:{port}{p}";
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
