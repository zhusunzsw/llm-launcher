using System;
using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace LlmLauncher.Core;

/// <summary>IR-02：就绪探测的唯一实现。「就绪」= HTTP GET /v1/models 应答成功，不是 TCP 能连；
/// 主窗与测速窗共用，带 --api-key 的引擎不会再出现「主窗说就绪、测速报 401」。</summary>
public static class ReadyProbe
{
    private const int AttemptTimeoutSeconds = 3;

    // 每次探测复用连接；超时由每次请求的 linked CTS 控制（HttpClient.Timeout 是全局的，不适合）。
    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
    })
    { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>单次探测：GET /v1/models（有 key 就带 Bearer）。不跑生成请求，不占模型算力。</summary>
    public static async Task<BenchProbeResult> ProbeAsync(EngineEndpoint endpoint, string? apiKey, CancellationToken cancel)
    {
        var url = endpoint.ModelsUri.AbsoluteUri;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        cts.CancelAfter(TimeSpan.FromSeconds(AttemptTimeoutSeconds));
        try
        {
            using var reqMsg = new HttpRequestMessage(HttpMethod.Get, url);
            if (!string.IsNullOrEmpty(apiKey))
                reqMsg.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            using var resp = await Http.SendAsync(reqMsg, HttpCompletionOption.ResponseHeadersRead, cts.Token)
                                      .ConfigureAwait(false);
            var code = (int)resp.StatusCode;
            if (resp.IsSuccessStatusCode)
            {
                var modelsJson = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                string? modelId = null;
                try
                {
                    using var doc = JsonDocument.Parse(modelsJson);
                    if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
                        foreach (var item in data.EnumerateArray())
                            if (item.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String)
                            {
                                modelId = id.GetString();
                                break;
                            }
                }
                catch (JsonException)
                {
                    // 不是标准 /v1/models JSON 也算服务就绪；model 留空，由调用方按原配置处理。
                }
                return new BenchProbeResult { Ready = true, StatusCode = code, Reason = "服务已就绪", ModelId = modelId };
            }

            var body = Truncate((await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false)).Trim(), 200);
            if (code is 401 or 403)
                return new BenchProbeResult
                {
                    StatusCode = code,
                    Permanent = true,
                    Reason = $"服务要求鉴权（HTTP {code}）：引擎启动参数 --api-key 与测速窗不一致"
                           + (string.IsNullOrEmpty(apiKey) ? "（测速请求没有带 key）" : "（带了 key，但引擎不认）") + "。",
                };
            if (code == 404)
                return new BenchProbeResult
                {
                    StatusCode = code,
                    Permanent = true,
                    Reason = $"探测端点 {url} 返回 404：这个端口不是 OpenAI 兼容服务，或引擎不提供 /v1/models。",
                };
            if (code >= 500)
                return new BenchProbeResult
                {
                    StatusCode = code,
                    Reason = $"服务端错误（HTTP {code}）：{body}",
                };
            return new BenchProbeResult
            {
                StatusCode = code,
                Permanent = true,
                Reason = $"探测请求被拒（HTTP {code}）：{body}",
            };
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            throw;                                    // 调用方取消：原样抛
        }
        catch (OperationCanceledException)
        {
            return new BenchProbeResult { Reason = $"探测超时（>{AttemptTimeoutSeconds}s 无响应）：{url}" };
        }
        catch (HttpRequestException ex) when (IsConnectionRefused(ex))
        {
            return new BenchProbeResult
            {
                Reason = $"连接被拒（{url} 没有服务监听）：服务没启动，或引擎还在加载模型。",
            };
        }
        catch (HttpRequestException ex)
        {
            return new BenchProbeResult { Reason = $"无法连接 {url}：{ex.Message}" };
        }
        catch (Exception ex)
        {
            return new BenchProbeResult { Permanent = true, Reason = $"就绪探测失败：{ex.Message}" };
        }
    }

    /// <summary>按截止时间轮询：成功或永久失败（401/403/404）立刻返回，绝不空等满 deadline；取消随 token 归零。</summary>
    public static async Task<BenchProbeResult> WaitAsync(EngineEndpoint endpoint, string? apiKey,
                                                         TimeSpan deadline, CancellationToken cancel)
    {
        var started = Stopwatch.GetTimestamp();
        while (true)
        {
            var last = await ProbeAsync(endpoint, apiKey, cancel).ConfigureAwait(false);
            if (last.Ready || last.Permanent) return last;
            if (Stopwatch.GetElapsedTime(started) >= deadline)
                return new BenchProbeResult
                {
                    Reason = $"{(int)deadline.TotalSeconds} 秒未响应（{endpoint.Display}）：{last.Reason}",
                };
            await Task.Delay(TimeSpan.FromSeconds(1), cancel).ConfigureAwait(false);
        }
    }

    /// <summary>连接被拒判定：SocketException 最准；文案兜底（不同 .NET / 语言环境的 message 不同）。</summary>
    internal static bool IsConnectionRefused(Exception ex)
    {
        for (Exception? e = ex; e != null; e = e.InnerException)
            if (e is SocketException { SocketErrorCode: SocketError.ConnectionRefused }) return true;
        return ex.Message.Contains("refused", StringComparison.OrdinalIgnoreCase)
            || ex.Message.Contains("拒绝", StringComparison.Ordinal);
    }

    internal static string Truncate(string s, int n)
        => s.Length <= n ? s : s[..n] + "…";

    public static void RunSelfTest()
    {
        // 真起一个只回一行的最小 HTTP 服务：证明判定依据是 HTTP 应答，不是端口能连。
        var ok = ServeOnce(200, "OK", "{\"data\":[{\"id\":\"selftest-model\"}]}");
        var ready = WaitAsync(new EngineEndpoint("127.0.0.1", ok.Port), "selftest-key",
                              TimeSpan.FromSeconds(3), CancellationToken.None).GetAwaiter().GetResult();
        ok.Done.GetAwaiter().GetResult();
        Check(ready.Ready && ready.ModelId == "selftest-model", "ready probe uses http");

        // 端口能连但回 404：判永久失败并立刻返回，不空等到 deadline。
        var missing = ServeOnce(404, "Not Found", "");
        var started = Stopwatch.GetTimestamp();
        var rejected = WaitAsync(new EngineEndpoint("127.0.0.1", missing.Port), null,
                                 TimeSpan.FromSeconds(30), CancellationToken.None).GetAwaiter().GetResult();
        missing.Done.GetAwaiter().GetResult();
        Check(!rejected.Ready && rejected.Permanent && rejected.StatusCode == 404,
              "ready probe fails fast on 404");
        Check(Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(10), "ready probe does not wait out deadline");
    }

    private static (int Port, Task Done) ServeOnce(int code, string reason, string body)
    {
        var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        var done = Task.Run(async () =>
        {
            try
            {
                using var client = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                var stream = client.GetStream();
                var buffer = new byte[2048];
                var read = 0;
                while (read < buffer.Length)
                {
                    var n = await stream.ReadAsync(buffer.AsMemory(read)).ConfigureAwait(false);
                    if (n == 0) break;
                    read += n;
                    if (read >= 4 && buffer.AsSpan(read - 4, 4).SequenceEqual("\r\n\r\n"u8)) break;
                }
                var payload = Encoding.UTF8.GetBytes(body);
                var head = $"HTTP/1.1 {code} {reason}\r\nContent-Type: application/json\r\nContent-Length: {payload.Length}\r\nConnection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(head)).ConfigureAwait(false);
                if (payload.Length > 0) await stream.WriteAsync(payload).ConfigureAwait(false);
            }
            finally
            {
                listener.Stop();
            }
        });
        return (port, done);
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("ReadyProbe selftest failed: " + name);
    }
}
