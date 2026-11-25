using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace LlmLauncher.Core;

/// <summary>一次流式 chat 请求的完整测速读数（单轮原始数据，统计聚合由 BenchmarkRunner 做）。</summary>
public sealed class SingleBenchResult
{
    public bool Ok { get; init; }
    public bool Cancelled { get; init; }
    public string Error { get; init; } = "";
    /// <summary>服务级失败（连接被拒 / 401 / 404）：换场景重试也一样，编排层应终止剩余场景。</summary>
    public bool Fatal { get; init; }
    public double TtftMs { get; init; } = -1;
    public double TotalMs { get; init; }              // 客户端墙钟（含网络与收流开销）
    public int PromptTokens { get; init; }
    public int CompletionTokens { get; init; }
    public int MaxTokens { get; init; }
    public double PrefillTokS { get; init; }
    public double DecodeTokS { get; init; }
    public double ItlP50Ms { get; init; } = -1;       // 内容 chunk 间隔中位（-1 = 不足两个内容块）
    public double ItlP95Ms { get; init; } = -1;
    /// <summary>每输出 token 均摊耗时：(总时长−TTFT)/(完成数−1)；单 token 轮为 -1。</summary>
    public double TpotMs { get; init; } = -1;
    public double CachePct { get; init; } = -1;       // <0 = 引擎没报
    public string FinishReason { get; init; } = "";
    public string SpecAccepted { get; init; } = "";
    public string Source { get; init; } = "";         // 引擎控制台行 / 响应 timings / 客户端估算 / 并发合计
    public string OutputText { get; init; } = "";     // 正文（复用测试第二轮要回灌 assistant 消息）
    /// <summary>逐 token 速度曲线：AtTok = token 位，TokS = 该 50-token 段的瞬时速度。
    /// 时间线按字符累计采样、用引擎自报 completion_tokens 标定 chars→token 比例后折算。</summary>
    public IReadOnlyList<(double AtTok, double TokS)> Curve { get; init; }
        = Array.Empty<(double, double)>();

    /// <summary>跑满判定：完成数 ≥ 98% max_tokens，或引擎明说 output limit
    /// （投机解码可能超出 max_tokens 几个，卡 100% 会把正常轮误判成未跑满）。</summary>
    public bool RanFull =>
        Ok && CompletionTokens > 0 &&
        (CompletionTokens >= MaxTokens * 0.98 || FinishReason.Contains("limit", StringComparison.OrdinalIgnoreCase));

    /// <summary>TPOT 口径：首 token 之后每个 token 的均摊耗时（含序列化开销）；单 token 轮 / 无 TTFT 返回 -1。</summary>
    internal static double TpotMsOf(double ttftMs, double totalMs, int completionTokens) =>
        completionTokens > 1 && ttftMs >= 0 && totalMs > ttftMs
            ? (totalMs - ttftMs) / (completionTokens - 1)
            : -1;

    /// <summary>内容 chunk 间隔分位（ITL 按 chunk 计：一个间隔可能携带多 token，含序列化开销；
    /// timeline[0] 是 TTFT 锚点，首个间隔不算 ITL）。不足两个内容块返回 -1。</summary>
    internal static (double P50, double P95) ChunkItl(List<(double Ms, int Chars)> timeline)
    {
        var gaps = new List<double>(timeline.Count);
        for (var i = 2; i < timeline.Count; i++) gaps.Add(timeline[i].Ms - timeline[i - 1].Ms);
        if (gaps.Count == 0) return (-1, -1);
        gaps.Sort();
        return (gaps[gaps.Count / 2],
                gaps[Math.Clamp((int)Math.Ceiling(0.95 * gaps.Count) - 1, 0, gaps.Count - 1)]);
    }
}

/// <summary>一次流式 chat 请求的参数。</summary>
public sealed class BenchRequest
{
    public required EngineEndpoint Endpoint { get; init; }
    public string Model { get; init; } = "";              // 空 = 不发（llama-server 不匹配会 404）
    /// <summary>启动参数里的 <c>--api-key</c>：非空则请求带 <c>Authorization: Bearer</c>。
    /// 引擎开了鉴权而这里不发 → 所有测速请求 401，读数全空。</summary>
    public string? ApiKey { get; init; }
    public string Prompt { get; init; } = "";
    /// <summary>多轮消息（复用测试）：非空时忽略 Prompt；RunOnce 内部 DeepClone，可跨轮复用。</summary>
    public JsonArray? Messages { get; init; }
    public int MaxTokens { get; init; } = 1000;
    public int TimeoutSeconds { get; init; } = 300;
    public string ReasoningEffort { get; init; } = "none"; // 空 = 不发；none 防思考吃掉 max_tokens
    /// <summary>llama.cpp：stream_options.include_usage=true 拿流末 usage；
    /// NInfer 不发（未知键兼容性没验过，读数走控制台行更权威）。</summary>
    public bool SendStreamOptions { get; init; }
    /// <summary>并发场景置 false：多请求的 req# 行互相穿插，对不上号。</summary>
    public bool UseEngineLine { get; init; } = true;
    public CancellationToken Cancel { get; init; }
}

/// <summary>一次就绪探测（<c>GET /v1/models</c>）的结构化结果。只回答「服务在不在、认不认我们、
/// 端点对不对」，不跑生成请求、不占模型算力。</summary>
public sealed class BenchProbeResult
{
    public bool Ready { get; init; }
    /// <summary>HTTP 状态码；-1 = 没拿到响应（连接被拒 / 超时）。</summary>
    public int StatusCode { get; init; } = -1;
    /// <summary>可直接显示给用户的中文原因。</summary>
    public string Reason { get; init; } = "";
    /// <summary>失败已确定、等待不会自愈（401/403/404）：测速前不必空等满 120 秒。</summary>
    public bool Permanent { get; init; }
    /// <summary>`/v1/models` 返回的第一个模型 id；config「测速.model」为空时改用它。
    /// Basalt 等 OpenAI 服务要求 chat 请求带 model（缺了直接 404 model is required）。</summary>
    public string? ModelId { get; init; }
}

/// <summary>发一条流式 chat 请求并收齐读数。读数三级优先：
/// ① 引擎控制台 req#N done 行（NInfer 权威口径，TTFT/prefill/decode/cache/投机接受一次全齐，
///    由本服务按 RunId 从 EngineOutputHub 查询）；
/// ② 响应 timings 字段（llama.cpp：prompt_n/prompt_ms、predicted_n/predicted_ms；NInfer：predicted_per_second）；
/// ③ 客户端计时估算（TTFT ≈ prefill，总时长 − TTFT ≈ decode）。
/// 所有读取都走 Hub 的线程安全快照；RunOnce 是阻塞调用，
/// 约定在后台线程跑。</summary>
public sealed class BenchmarkService
{
    // 连接复用（静态单实例）：每请求 new HttpClient → 每条请求一次 TCP 握手 + 引擎侧 TIME_WAIT 堆积
    // （L3 全面测几百个请求）。超时不设在 HttpClient.Timeout 上——那是全局的，且 ResponseHeadersRead
    // 语义下对「读流中途卡死」覆盖不明确；改由每次请求的 linked CTS CancelAfter 控制（见 RunOnce）。
    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
    })
    { Timeout = Timeout.InfiniteTimeSpan };

    private const int ProbeTimeoutSeconds = 3;

    private readonly EngineOutputHub _output;
    private readonly long _runId;

    public BenchmarkService(EngineOutputHub output, long runId)
    {
        _output = output;
        _runId = runId;
    }

    /// <summary>轻量就绪探测：GET /v1/models（有 key 就带 Bearer）。不跑生成请求，不占模型算力。
    /// 调用方每秒调一次、最多等 120 秒 —— 引擎加载模型期间端口可能还没开始监听。</summary>
    public async Task<BenchProbeResult> ProbeReadyAsync(EngineEndpoint endpoint, string? apiKey, CancellationToken cancel)
    {
        var url = endpoint.ModelsUri.AbsoluteUri;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        cts.CancelAfter(TimeSpan.FromSeconds(ProbeTimeoutSeconds));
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
            throw;                                    // 用户取消：原样抛给调用方
        }
        catch (OperationCanceledException)
        {
            return new BenchProbeResult { Reason = $"探测超时（>{ProbeTimeoutSeconds}s 无响应）：{url}" };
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

    /// <summary>连接被拒判定：SocketException 最准；文案兜底（不同 .NET / 语言环境的 message 不同）。</summary>
    private static bool IsConnectionRefused(Exception ex)
    {
        for (Exception? e = ex; e != null; e = e.InnerException)
            if (e is SocketException { SocketErrorCode: SocketError.ConnectionRefused }) return true;
        return ex.Message.Contains("refused", StringComparison.OrdinalIgnoreCase)
            || ex.Message.Contains("拒绝", StringComparison.Ordinal);
    }

    /// <summary>非 2xx 响应：带状态码，便于把 401/404 这类「换场景也不会好」的失败单独标出来。</summary>
    private sealed class BenchHttpException : Exception
    {
        public int StatusCode { get; }
        public BenchHttpException(int statusCode, string message) : base(message) => StatusCode = statusCode;
    }

    // ================= 单请求 =================

    public SingleBenchResult RunOnce(BenchRequest rq)
    {
        var sw = Stopwatch.StartNew();
        // 超时 + 取消合成一个 token（声明在 try 外：catch 过滤器要靠它区分「用户取消」与「超时」）。
        // 读流期间靠注册的 Dispose 回调掩断——HttpClient.Timeout 覆盖不了这条路径。
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(rq.Cancel);
        cts.CancelAfter(TimeSpan.FromSeconds(rq.TimeoutSeconds));
        try
        {
            // 随机盐放最前：KV 前缀复用会让第二轮起 TTFT 掉到毫秒级，测的是缓存命中不是 prefill
            var salt = $"【随机编号 {Random.Shared.Next(1_000_000_000):D9}】";
            var messages = rq.Messages?.DeepClone() as JsonArray
                           ?? new JsonArray(new JsonObject
                           {
                               ["role"] = "user",
                               ["content"] = salt + rq.Prompt,
                           });
            var root = BuildRequestJson(rq, messages);

            // 发请求前记水位：水位之后出现的 req# started/done 行才是本次请求的
            var watermark = rq.UseEngineLine ? CurrentSeq() : 0L;

            using var reqMsg = new HttpRequestMessage(HttpMethod.Post, rq.Endpoint.ChatCompletionsUri)
            {
                Content = new StringContent(root.ToJsonString(), Encoding.UTF8, "application/json"),
            };
            // 引擎开了 --api-key 时，无头请求一律 401（KVMem README：clients send Authorization: Bearer）
            if (!string.IsNullOrEmpty(rq.ApiKey))
                reqMsg.Headers.Authorization = new AuthenticationHeaderValue("Bearer", rq.ApiKey);
            using var resp = Http.Send(reqMsg, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            if (!resp.IsSuccessStatusCode)
            {
                var code = (int)resp.StatusCode;
                var body = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                throw new BenchHttpException(code, $"HTTP {code}：{Truncate(body, 300)}");
            }

            var respStream = resp.Content.ReadAsStream();
            // 取消/超时 → Dispose 流：ReadLine 立刻抛 IOException，长预填也能及时收手
            using var reg = cts.Token.Register(() => { try { respStream.Dispose(); } catch { } });

            var ttft = -1.0;
            var pTok = 0;
            var cTok = 0;
            double? engPrefill = null;
            double? engDecode = null;
            var outText = new StringBuilder();
            // 曲线时间线：(距请求发起 ms, 累计输出字符)
            var timeline = new List<(double Ms, int Chars)>();

            using var reader = new StreamReader(respStream, Encoding.UTF8);
            string? line;
            while (!cts.Token.IsCancellationRequested && (line = reader.ReadLine()) != null)
            {
                if (!line.StartsWith("data:")) continue;
                var data = line.Substring(5).Trim();
                if (data == "[DONE]") break;

                using var doc = JsonDocument.Parse(data);
                var r = doc.RootElement;

                // 首个非空 delta（content 或 reasoning_content）→ TTFT：
                // 推理模型先吐思考 token，只认 content 会把 TTFT 记大
                if (r.TryGetProperty("choices", out var ch)
                    && ch.ValueKind == JsonValueKind.Array && ch.GetArrayLength() > 0
                    && ch[0].TryGetProperty("delta", out var delta))
                {
                    string? txt = null;
                    var isContent = delta.TryGetProperty("content", out var c1) && c1.ValueKind == JsonValueKind.String;
                    if (isContent) txt = c1.GetString();
                    else if (delta.TryGetProperty("reasoning_content", out var c2) && c2.ValueKind == JsonValueKind.String) txt = c2.GetString();
                    if (!string.IsNullOrEmpty(txt))
                    {
                        if (ttft < 0)
                        {
                            ttft = sw.Elapsed.TotalMilliseconds;
                            timeline.Add((ttft, 0));
                        }
                        timeline.Add((sw.Elapsed.TotalMilliseconds, timeline[^1].Chars + txt.Length));
                        if (isContent) outText.Append(txt);      // 只回灌正文，思考不灌
                    }
                }

                // token 数优先取 usage；NInfer 流式无 usage 时退回 timings 的 prompt_n/predicted_n
                if (r.TryGetProperty("usage", out var u))
                {
                    if (u.TryGetProperty("prompt_tokens", out var pt) && pt.ValueKind == JsonValueKind.Number) pTok = pt.GetInt32();
                    if (u.TryGetProperty("completion_tokens", out var ct) && ct.ValueKind == JsonValueKind.Number) cTok = ct.GetInt32();
                }

                if (r.TryGetProperty("timings", out var t))
                {
                    double? pn = null, pms = null, dn = null, dms = null;
                    if (t.TryGetProperty("prompt_n", out var a) && a.ValueKind == JsonValueKind.Number) pn = a.GetDouble();
                    if (t.TryGetProperty("prompt_ms", out var b) && b.ValueKind == JsonValueKind.Number) pms = b.GetDouble();
                    if (t.TryGetProperty("predicted_n", out var c) && c.ValueKind == JsonValueKind.Number) dn = c.GetDouble();
                    if (t.TryGetProperty("predicted_ms", out var d) && d.ValueKind == JsonValueKind.Number) dms = d.GetDouble();
                    if (pn != null) pTok = Math.Max(pTok, (int)pn.Value);
                    if (dn != null) cTok = Math.Max(cTok, (int)dn.Value);
                    if (pn is > 0 && pms is > 0) engPrefill = pn / pms * 1000;
                    if (dn is > 0 && dms is > 0) engDecode = dn / dms * 1000;
                    // NInfer：timings.predicted_per_second 直接就是 decode tok/s
                    if (engDecode == null && t.TryGetProperty("predicted_per_second", out var pps)
                        && pps.ValueKind == JsonValueKind.Number)
                        engDecode = pps.GetDouble();
                }
            }

            var total = sw.Elapsed.TotalMilliseconds;

            // 掐在两行之间的窄竞态：token 恰在 ReadLine 返回之后、循环条件判定之前触发——
            // 不判的话会拿着半截数据当成功结果返回
            if (cts.IsCancellationRequested)
                return rq.Cancel.IsCancellationRequested
                    ? new SingleBenchResult { Ok = false, Cancelled = true, Error = "已取消", MaxTokens = rq.MaxTokens }
                    : new SingleBenchResult { Ok = false, Error = $"请求超时（>{rq.TimeoutSeconds}s）", MaxTokens = rq.MaxTokens };

            // NInfer 权威读数在控制台 req#N done 行（llama.cpp 不打这种行 → 不等待、零开销）
            var done = rq.UseEngineLine ? WaitEngineDone(watermark) : null;

            // 三级合并：控制台行 > 响应 timings > 客户端估算
            var ttftMs = done is { TtftMs: > 0 } ? done.TtftMs : (ttft > 0 ? ttft : total);
            var pTokF  = done is { PromptTokens: > 0 } ? done.PromptTokens : pTok;
            var cTokF  = done is { OutputTokens: > 0 } ? done.OutputTokens : cTok;
            var prefill = done is { PrefillTokS: > 0 } ? done.PrefillTokS
                        : engPrefill ?? (ttft > 0 && pTokF > 0 ? pTokF / ttft * 1000 : 0);
            var decode = done is { DecodeTokS: > 0 } ? done.DecodeTokS
                       : engDecode ?? (total > ttft && cTokF > 0 ? cTokF / (total - ttft) * 1000 : 0);
            var source = done != null ? "引擎控制台行"
                       : engPrefill != null || engDecode != null ? "响应 timings"
                       : "客户端估算";

            var (itlP50, itlP95) = SingleBenchResult.ChunkItl(timeline);
            return new SingleBenchResult
            {
                Ok = true,
                TtftMs = ttftMs,
                TotalMs = total,
                PromptTokens = pTokF,
                CompletionTokens = cTokF,
                MaxTokens = rq.MaxTokens,
                PrefillTokS = prefill,
                DecodeTokS = decode,
                ItlP50Ms = itlP50,
                ItlP95Ms = itlP95,
                TpotMs = SingleBenchResult.TpotMsOf(ttftMs, total, cTokF),
                CachePct = done?.CachePct ?? -1,
                FinishReason = done?.FinishReason ?? "",
                SpecAccepted = done?.SpecAccepted ?? "",
                Source = source,
                OutputText = outText.ToString(),
                Curve = BuildCurve(timeline, cTokF),
            };
        }
        catch (Exception) when (rq.Cancel.IsCancellationRequested)
        {
            return new SingleBenchResult { Ok = false, Cancelled = true, Error = "已取消", MaxTokens = rq.MaxTokens };
        }
        catch (Exception) when (cts.IsCancellationRequested)   // 用户没取消但 token 触发 = 超时
        {
            return new SingleBenchResult { Ok = false, Error = $"请求超时（>{rq.TimeoutSeconds}s）", MaxTokens = rq.MaxTokens };
        }
        catch (BenchHttpException ex)
        {
            return new SingleBenchResult
            {
                Ok = false,
                Error = ex.Message,
                Fatal = ex.StatusCode is 401 or 403 or 404,
                MaxTokens = rq.MaxTokens,
            };
        }
        catch (HttpRequestException ex) when (IsConnectionRefused(ex))
        {
            return new SingleBenchResult
            {
                Ok = false,
                Error = "连接被拒（服务未启动或仍在加载）",
                Fatal = true,
                MaxTokens = rq.MaxTokens,
            };
        }
        catch (Exception ex)
        {
            return new SingleBenchResult { Ok = false, Error = ex.Message, MaxTokens = rq.MaxTokens };
        }
    }

    /// <summary>时间线 → 逐 token 速度曲线：把字符累计按引擎自报 token 数标定成 token 位，
    /// 每 50 token 一段报瞬时速度（段边界时间线性插值）。样本太少 / 没拿到 token 数 → 空曲线。</summary>
    private static IReadOnlyList<(double AtTok, double TokS)> BuildCurve(
        List<(double Ms, int Chars)> timeline, int completionTokens)
    {
        if (timeline.Count < 4 || completionTokens < 50) return Array.Empty<(double, double)>();
        var charsPerTok = timeline[^1].Chars / (double)completionTokens;
        if (charsPerTok <= 0) return Array.Empty<(double, double)>();

        const double step = 50;
        var pts = new List<(double, double)>();
        var bucketStartMs = timeline[0].Ms;
        var boundary = step;
        for (var i = 1; i < timeline.Count && boundary <= completionTokens; i++)
        {
            var (prevMs, prevCh) = timeline[i - 1];
            var (curMs, curCh) = timeline[i];
            var tokHere = curCh / charsPerTok;
            while (tokHere >= boundary && boundary <= completionTokens)
            {
                var chB = boundary * charsPerTok;
                var span = curCh - prevCh;
                if (span <= 0) { boundary += step; continue; }
                var frac = (chB - prevCh) / span;
                var msB = prevMs + frac * (curMs - prevMs);
                var tokS = step / Math.Max(msB - bucketStartMs, 0.001) * 1000;
                pts.Add((boundary, tokS));
                bucketStartMs = msB;
                boundary += step;
            }
        }
        return pts;
    }

    // ================= 引擎控制台行收集（NInfer 权威读数）=================

    private const int DoneWaitMs = 3000;       // 等 req#N done 行的轮询上限
    private const int DonePollMs = 100;
    private const int DoneTailLines = 3;       // done 行被控制台折行时最多拼回 3 个物理行

    /// <summary>当前行序号（做水位用）。</summary>
    public long CurrentSeq()
    {
        var snapshot = _output.Snapshot();
        return snapshot.RunId == _runId ? snapshot.LastSeq : 0;
    }

    /// <summary>统计 sinceSeq 之后出现过多少条 kvmem_score: SELECT 行（超窗换页在跑的判据；
    /// 题面小于窗口时本来就没有，不是故障）。</summary>
    public int CountSelectLines(long sinceSeq) => LinesAfter(sinceSeq).Count(RxSelect.IsMatch);

    /// <summary>从引擎行里解析 KV 池容量（NInfer 启动行 `capacity | KV 17,920 tokens, …`）；
    /// 找不到（llama.cpp / 日志已滚掉）返回 null。</summary>
    public static int? ParseKvCapacity(IEnumerable<string> lines)
    {
        foreach (var l in lines)
        {
            var m = RxCapacity.Match(l);
            if (m.Success && int.TryParse(m.Groups[1].Value.Replace(",", ""), out var kv))
                return kv;
        }
        return null;
    }

    private List<string> LinesAfter(long seq)
    {
        var snapshot = _output.Snapshot();
        if (snapshot.RunId != _runId) return new List<string>();
        return _output.EntriesAfter(_runId, seq)
                      .Select(x => x.Text.StartsWith("[stderr] ", StringComparison.Ordinal)
                          ? x.Text[9..] : x.Text)
                      .ToList();
    }

    /// <summary>在水位之后的引擎行里找本次请求的 req#N done 行并解析。
    /// 先确认水位后出现过 req#N started（只有 NInfer 打这种行；llama.cpp 没有 → 不等待、零开销）。
    /// done 行由引擎在响应收尾时打、可能晚于客户端读完流，所以轮询等待，上限 3 秒。</summary>
    private EngineDone? WaitEngineDone(long watermark)
    {
        var snapshot = _output.Snapshot();
        if (snapshot.RunId != _runId || snapshot.FirstSeq > watermark + 1) return null;
        var lines = LinesAfter(watermark);
        var lastStart = -1;
        for (var i = lines.Count - 1; i >= 0; i--)
            if (RxReqStart.IsMatch(lines[i])) { lastStart = i; break; }
        if (lastStart < 0) return null;

        var n = RxReqStart.Match(lines[lastStart]).Groups[1].Value;
        for (var waited = 0; ; )
        {
            var joined = JoinDoneFor(LinesAfter(watermark), n);
            if (joined != null) return ParseDone(joined);
            waited += DonePollMs;
            if (waited >= DoneWaitMs) return null;
            Thread.Sleep(DonePollMs);
        }
    }

    /// <summary>找 req#N done 行。行首带时间戳 + "INFO  " 前缀（实测：
    /// `2026-10-08 09:55:13.353  INFO  req#1 done | …`），所以不能 ^ 锚定；
    /// 「req#1 done」也不会误匹配「req#11 done」（req#1 后必须紧跟空格+d）。
    /// 控制台窄行会把一长行折成多个物理行（续行以缩进 + | 开头），拼回后再解析；
    /// 遇到下一个 req# 行停止。</summary>
    private static string? JoinDoneFor(List<string> lines, string n)
    {
        // Contains 与原不锚定 IsMatch 等价；「req#1 done」不会误中「req#11 done」
        // （后者 req#1 后面跟的是「1」不是空格）。避免等待轮询里每 100ms 重复编译 Regex。
        var head = "req#" + n + " done";
        for (var i = 0; i < lines.Count; i++)
        {
            if (!lines[i].Contains(head, StringComparison.Ordinal)) continue;
            var sb = new StringBuilder(lines[i]);
            for (var j = i + 1; j < lines.Count && j <= i + DoneTailLines; j++)
            {
                var t = lines[j];
                if (RxReqHead.IsMatch(t)) break;                     // 下一个请求的行：停
                var trimmed = t.Trim();
                // 续行特征：以 | 续段，或含 done 行特有键（折行位置不定，两种都认）
                if (trimmed.Length == 0 || (!trimmed.StartsWith("|") && !RxTailHint.IsMatch(trimmed))) break;
                sb.Append(' ').Append(trimmed);
            }
            return sb.ToString();
        }
        return null;
    }

    /// <summary>req#N done 行解析结果（外部 NInfer 复现白皮书 §9.5 行格式，白皮书未入库；字段缺失 = -1 / 空串）。</summary>
    private sealed class EngineDone
    {
        public double TtftMs { get; set; } = -1;
        public double PrefillTokS { get; set; } = -1;
        public double DecodeTokS { get; set; } = -1;
        public int PromptTokens { get; set; } = -1;
        public int OutputTokens { get; set; } = -1;
        public double CachePct { get; set; } = -1;
        public string FinishReason { get; set; } = "";
        public string SpecAccepted { get; set; } = "";
    }

    internal static JsonObject BuildRequestJson(BenchRequest rq, JsonArray messages)
    {
        var root = new JsonObject
        {
            ["messages"] = messages,
            ["max_tokens"] = rq.MaxTokens,
            ["stream"] = true,
            ["temperature"] = 0,
        };
        if (!string.IsNullOrEmpty(rq.ReasoningEffort)) root["reasoning_effort"] = rq.ReasoningEffort;
        if (!string.IsNullOrEmpty(rq.Model)) root["model"] = rq.Model;
        if (rq.SendStreamOptions)
            root["stream_options"] = new JsonObject { ["include_usage"] = true };
        return root;
    }

    internal static void RunSelfTest()
    {
        static JsonArray Messages() =>
            new(new JsonObject { ["role"] = "user", ["content"] = "x" });

        var rq = new BenchRequest { Endpoint = new EngineEndpoint("127.0.0.1", 1), MaxTokens = 1 };
        var off = BuildRequestJson(rq, Messages());
        Check(!off.ContainsKey("stream_options"), "stream_options absent when capability is false");
        var on = BuildRequestJson(new BenchRequest
        {
            Endpoint = new EngineEndpoint("127.0.0.1", 1), MaxTokens = 1, SendStreamOptions = true,
        }, Messages());
        Check(on["stream_options"] is JsonObject { } options &&
              options["include_usage"]?.GetValue<bool>() == true,
              "stream_options enabled explicitly");
    }

    private static void Check(bool condition, string name)
    {
        if (!condition)
            throw new InvalidOperationException("BenchmarkService selftest failed: " + name);
    }

    // 实测行格式（时间戳 + INFO 前缀；TTFT ≥1s 时单位是 s 不是 ms）：
    // 2026-10-08 09:51:01.276  INFO  req#1 started | openai-chat non-stream | 1 message | max output 200 | thinking off
    // 2026-10-08 09:55:13.353  INFO  req#1 done | openai-chat | output limit | prompt 1,141 | output 200 | cache 0 (0.0%) |
    //   TTFT 1.6s | total 3.6s | prefill 715.8 tok/s | decode 101.5 tok/s | mtp accepted 173/176 (98.3%)
    // （数字可能带千分位逗号；done 行可被控制台折行，由 JoinDoneFor 拼回后再解析。
    //  匹配一律不 ^ 锚定——早期版本锚了 ^，被时间戳+INFO 前缀全部打空，读数静默退回响应 timings。）
    private static readonly Regex RxReqStart  = new(@"req#(\d+) started", RegexOptions.Compiled);
    private static readonly Regex RxReqHead   = new(@"req#\d+ (?:done|started)", RegexOptions.Compiled);
    private static readonly Regex RxTailHint  = new(@"tok/s|accepted|cache", RegexOptions.Compiled);
    private static readonly Regex RxSelect    = new(@"kvmem_score:\s*SELECT", RegexOptions.Compiled);
    private static readonly Regex RxCapacity  = new(@"capacity\s*\|\s*KV ([\d,]+) tokens", RegexOptions.Compiled);
    private static readonly Regex RxDoneReason  = new(@"done \| [^|]+ \| ([^|]+) \|", RegexOptions.Compiled);
    private static readonly Regex RxDonePrompt  = new(@"\| prompt ([\d,]+)", RegexOptions.Compiled);
    private static readonly Regex RxDoneOutput  = new(@"\| output ([\d,]+)", RegexOptions.Compiled);
    private static readonly Regex RxDoneCache   = new(@"\| cache [\d,]+ \(([\d.]+)%\)", RegexOptions.Compiled);
    /// <summary>TTFT 单位自适应：<1s 打「632 ms」、≥1s 打「1.6s」（s → ×1000 归一到 ms）。</summary>
    private static readonly Regex RxDoneTtft    = new(@"\| TTFT ([\d,.]+) ?(ms|s)\b", RegexOptions.Compiled);
    private static readonly Regex RxDonePrefill = new(@"\| prefill ([\d,.]+) tok/s", RegexOptions.Compiled);
    private static readonly Regex RxDoneDecode  = new(@"\| decode ([\d,.]+) tok/s", RegexOptions.Compiled);
    private static readonly Regex RxDoneAccept  = new(@"accepted ([\d,]+)/([\d,]+)(?: \(([\d.]+)%\))?", RegexOptions.Compiled);

    private static EngineDone? ParseDone(string line)
    {
        static double? Num(Regex rx, string s) =>
            rx.Match(s) is { Success: true } m
                ? double.Parse(m.Groups[1].Value.Replace(",", ""), CultureInfo.InvariantCulture)
                : (double?)null;

        // TTFT 带单位（ms / s）：归一到 ms
        static double? Ttft(string s) =>
            RxDoneTtft.Match(s) is { Success: true } m
                ? double.Parse(m.Groups[1].Value.Replace(",", ""), CultureInfo.InvariantCulture)
                  * (m.Groups[2].Value == "s" ? 1000 : 1)
                : (double?)null;

        var ttft = Ttft(line);
        var pre  = Num(RxDonePrefill, line);
        var dec  = Num(RxDoneDecode, line);
        if (ttft == null && pre == null && dec == null) return null;   // 形不对：不是有效 done 行

        var d = new EngineDone
        {
            TtftMs = ttft ?? -1,
            PrefillTokS = pre ?? -1,
            DecodeTokS = dec ?? -1,
            PromptTokens = (int)(Num(RxDonePrompt, line) ?? -1),
            OutputTokens = (int)(Num(RxDoneOutput, line) ?? -1),
            CachePct = Num(RxDoneCache, line) ?? -1,
        };
        var fr = RxDoneReason.Match(line);
        if (fr.Success) d.FinishReason = fr.Groups[1].Value.Trim();

        var ac = RxDoneAccept.Match(line);
        if (ac.Success)
        {
            var a = ac.Groups[1].Value;
            var b = ac.Groups[2].Value;
            d.SpecAccepted = ac.Groups[3].Success
                ? $"{a}/{b} ({ac.Groups[3].Value}%)"
                : $"{a}/{b}";                                     // 无自报百分比：留 a/b
        }
        return d;
    }

    internal static string Truncate(string s, int n)
        => s.Length <= n ? s : s[..n] + "…";
}
