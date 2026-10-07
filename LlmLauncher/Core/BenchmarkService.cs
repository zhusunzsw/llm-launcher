using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LlmLauncher.Core;

/// <summary>一次测速（一条流式 chat 请求）的结果。</summary>
public sealed class BenchmarkResult
{
    public double TtftMs { get; init; }          // 首 token 延迟（客户端计时）
    public double TotalMs { get; init; }         // 整请求耗时（客户端计时）
    public int PromptTokens { get; init; }       // 来自响应 usage，不客户端数
    public int CompletionTokens { get; init; }
    public double PrefillTokS { get; init; }
    public double DecodeTokS { get; init; }
    public bool PrefillFromEngine { get; init; } // true = 引擎自报 timings；false = 客户端估算
    public bool DecodeFromEngine { get; init; }

    /// <summary>一行结果（日志/状态用）。</summary>
    public string Format()
    {
        var pre = PrefillFromEngine ? "引擎自报" : "估算";
        var dec = DecodeFromEngine ? "引擎自报" : "估算";
        return $"测速完成: TTFT {TtftMs:N0}ms · prefill {PromptTokens} tok @ {PrefillTokS:N0} tok/s（{pre}）"
             + $" · decode {CompletionTokens} tok @ {DecodeTokS:N0} tok/s（{dec}）· 总 {TotalMs / 1000:N1}s";
    }
}

/// <summary>对已运行的服务发一条流式 chat 请求，测 prefill / decode 速度。
/// 口径：优先读响应里的 timings 字段（llama.cpp 报 prompt_n/prompt_ms、predicted_n/predicted_ms；
/// NInfer 报 timings.predicted_per_second），缺失时退回客户端计时
/// （TTFT ≈ prefill 时间，总时长 − TTFT ≈ decode 时间）。
/// 事件都在调用 Run 的线程上触发——约定调用方在后台线程跑 Run，自己切回 UI。</summary>
public sealed class BenchmarkService
{
    public event Action<string>? LogLine;
    public event Action<BenchmarkResult>? Finished;
    public event Action<string>? Failed;

    public void Run(string host, int port, string prompt, string model, int maxTokens, int timeoutSeconds)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            // 随机盐放在 prompt 最前：引擎的 KV 前缀复用会让第二轮起 TTFT 掉到毫秒级，
            // 那测的是缓存命中速度而不是 prefill 速度
            var salt = $"【随机编号 {Random.Shared.Next(1_000_000_000):D9}】";
            var root = new JsonObject
            {
                ["messages"] = new JsonArray(new JsonObject
                {
                    ["role"] = "user",
                    ["content"] = salt + prompt,
                }),
                ["max_tokens"] = maxTokens,
                ["stream"] = true,
                ["temperature"] = 0,
            };
            if (!string.IsNullOrEmpty(model)) root["model"] = model;   // 缺省不发：llama-server 收到不匹配的 model 会 404

            LogLine?.Invoke($"[测速] 发送流式请求 http://{host}:{port}/v1/chat/completions（max_tokens={maxTokens}）…");

            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(timeoutSeconds) };
            using var req = new HttpRequestMessage(HttpMethod.Post, $"http://{host}:{port}/v1/chat/completions")
            {
                Content = new StringContent(root.ToJsonString(), Encoding.UTF8, "application/json"),
            };
            using var resp = http.Send(req, HttpCompletionOption.ResponseHeadersRead);
            if (!resp.IsSuccessStatusCode)
            {
                var body = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                throw new Exception($"HTTP {(int)resp.StatusCode}：{Truncate(body, 300)}");
            }

            var ttft = -1.0;
            var pTok = 0;
            var cTok = 0;
            double? engPrefill = null;
            double? engDecode = null;

            using var reader = new StreamReader(resp.Content.ReadAsStream(), Encoding.UTF8);
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                if (!line.StartsWith("data:")) continue;
                var data = line.Substring(5).Trim();
                if (data == "[DONE]") break;

                using var doc = JsonDocument.Parse(data);
                var r = doc.RootElement;

                // 首个非空 delta（content 或 reasoning_content）→ TTFT：
                // 推理模型先吐思考 token，只认 content 会把 TTFT 记大
                if (ttft < 0
                    && r.TryGetProperty("choices", out var ch)
                    && ch.ValueKind == JsonValueKind.Array && ch.GetArrayLength() > 0
                    && ch[0].TryGetProperty("delta", out var delta))
                {
                    string? txt = null;
                    if (delta.TryGetProperty("content", out var c1) && c1.ValueKind == JsonValueKind.String) txt = c1.GetString();
                    else if (delta.TryGetProperty("reasoning_content", out var c2) && c2.ValueKind == JsonValueKind.String) txt = c2.GetString();
                    if (!string.IsNullOrEmpty(txt))
                    {
                        ttft = sw.Elapsed.TotalMilliseconds;
                        LogLine?.Invoke($"[测速] 首 token 到达（TTFT {ttft:N0}ms）");
                    }
                }

                // token 数优先取 usage；NInfer 的流式响应没有 usage，退回 timings 的 prompt_n/predicted_n
                if (r.TryGetProperty("usage", out var u))
                {
                    if (u.TryGetProperty("prompt_tokens", out var pt)) pTok = pt.GetInt32();
                    if (u.TryGetProperty("completion_tokens", out var ct)) cTok = ct.GetInt32();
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
            var prefill = engPrefill ?? (ttft > 0 && pTok > 0 ? pTok / ttft * 1000 : 0);
            var decode = engDecode ?? (total > ttft && cTok > 0 ? cTok / (total - ttft) * 1000 : 0);

            Finished?.Invoke(new BenchmarkResult
            {
                TtftMs = ttft < 0 ? total : ttft,
                TotalMs = total,
                PromptTokens = pTok,
                CompletionTokens = cTok,
                PrefillTokS = prefill,
                DecodeTokS = decode,
                PrefillFromEngine = engPrefill != null,
                DecodeFromEngine = engDecode != null,
            });
        }
        catch (Exception ex)
        {
            Failed?.Invoke("测速失败：" + ex.Message);
        }
    }

    private static string Truncate(string s, int n)
        => s.Length <= n ? s : s[..n] + "…";
}
