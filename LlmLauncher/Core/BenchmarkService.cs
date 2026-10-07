using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;

namespace LlmLauncher.Core;

/// <summary>一次测速（一条流式 chat 请求 + 引擎控制台读数）的结果。</summary>
public sealed class BenchmarkResult
{
    public double TtftMs { get; init; }          // 首 token 延迟
    public double TotalMs { get; init; }         // 整请求耗时（客户端计时）
    public int PromptTokens { get; init; }
    public int CompletionTokens { get; init; }
    public int MaxTokens { get; init; }          // 跑满校验用
    public double PrefillTokS { get; init; }
    public double DecodeTokS { get; init; }
    public double CachePct { get; init; } = -1;      // <0 = 引擎没报
    public string FinishReason { get; init; } = "";  // 引擎行口径：stop token / output limit …
    public string SpecAccepted { get; init; } = "";  // 投机解码接受 a/b (p%)
    public string Source { get; init; } = "";        // 读数来源：引擎控制台行 / 响应 timings / 客户端估算

    /// <summary>一行结果（日志/状态用）。</summary>
    public string Format()
    {
        var sb = new StringBuilder();
        sb.Append($"测速完成: TTFT {TtftMs:N0}ms · prefill {PromptTokens:N0} tok @ {PrefillTokS:N0} tok/s")
          .Append($" · decode {CompletionTokens:N0} tok @ {DecodeTokS:N0} tok/s（{Source}）")
          .Append($" · 总 {TotalMs / 1000:N1}s");
        if (CachePct >= 0)
            sb.Append(CachePct >= 5
                ? $" · ⚠ 前缀缓存命中 {CachePct:N1}%（prefill 非冷启动，读数偏高）"
                : $" · 前缀缓存命中 {CachePct:N1}%");
        if (SpecAccepted.Length > 0) sb.Append($" · 投机接受 {SpecAccepted}");
        // 没跑满 max_tokens ⇒ decode 没进入稳态，读数只作参考（判据三件套之一）
        if (CompletionTokens > 0 && CompletionTokens < MaxTokens)
            sb.Append($" · ⚠ 未跑满（{CompletionTokens:N0}/{MaxTokens:N0}），读数仅供参考");
        return sb.ToString();
    }
}

/// <summary>对已运行的服务发一条流式 chat 请求，测 prefill / decode 速度。
///
/// 口径对齐 NInfer 复现白皮书 §8.5「短测」：数数字语料（可预测输出 ⇒ 投机头全速发挥）、
/// 1000 token 进 / 1000 token 出、temperature=0、reasoning_effort=none（思考不吃掉 max_tokens）。
///
/// 读数三级优先：① 引擎控制台 req#N done 行（NInfer 权威口径，TTFT/prefill/decode/cache
/// 一次全齐——由调用方把 LauncherService 的日志行转发进 OfferEngineLine）；② 响应里的
/// timings 字段（llama.cpp：prompt_n/prompt_ms、predicted_n/predicted_ms）；③ 客户端计时
/// 估算（TTFT ≈ prefill 时间，总时长 − TTFT ≈ decode 时间）。
/// 事件都在调用 Run 的线程上触发——约定调用方在后台线程跑 Run，自己切回 UI。</summary>
public sealed class BenchmarkService
{
    public event Action<string>? LogLine;
    public event Action<BenchmarkResult>? Finished;
    public event Action<string>? Failed;

    public void Run(string host, int port, string prompt, string model, int maxTokens,
                    int timeoutSeconds, string reasoningEffort)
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
            // 关思考：思考型模型会把 max_tokens 全花在 reasoning 上、正文为空
            // （参考仓 verify 脚本的 S9-E 陷阱）；空 = 不发（llama.cpp 不认识该字段也无所谓）
            if (!string.IsNullOrEmpty(reasoningEffort)) root["reasoning_effort"] = reasoningEffort;
            if (!string.IsNullOrEmpty(model)) root["model"] = model;   // 缺省不发：llama-server 收到不匹配的 model 会 404

            // 发请求前记水位：水位之后出现的 req# started/done 行才是本次请求的
            var watermark = CurrentSeq();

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

            // NInfer 的权威读数在引擎控制台 req#N done 行里（llama.cpp 不打这种行，直接跳过、零等待）
            var done = WaitEngineDone(watermark);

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

            Finished?.Invoke(new BenchmarkResult
            {
                TtftMs = ttftMs,
                TotalMs = total,
                PromptTokens = pTokF,
                CompletionTokens = cTokF,
                MaxTokens = maxTokens,
                PrefillTokS = prefill,
                DecodeTokS = decode,
                CachePct = done?.CachePct ?? -1,
                FinishReason = done?.FinishReason ?? "",
                SpecAccepted = done?.SpecAccepted ?? "",
                Source = source,
            });
        }
        catch (Exception ex)
        {
            Failed?.Invoke("测速失败：" + ex.Message);
        }
    }

    // ================= 引擎控制台行收集（NInfer 权威读数）=================

    private const int MaxEngineLines = 4096;   // 收集上限：测速只需最近几十行，防无界增长
    private const int DoneWaitMs = 3000;       // 等 req#N done 行的轮询上限
    private const int DonePollMs = 100;
    private const int DoneTailLines = 3;       // done 行被控制台折行时最多拼回 3 个物理行

    private readonly object _logGate = new();
    private readonly List<(long Seq, string Line)> _engineLines = new();
    private long _seq;

    /// <summary>引擎控制台行喂入口：调用方（MainForm）把 LauncherService 的 LogLine 直接转发过来，
    /// 后台线程调用安全。NInfer 的权威速度读数（TTFT/prefill/decode/cache%）打在 req# 行里、
    /// 不在 HTTP 响应里。</summary>
    public void OfferEngineLine(string line)
    {
        if (string.IsNullOrEmpty(line)) return;
        if (line.StartsWith("[stderr] ")) line = line[9..];   // LauncherService 给 stderr 行加的前缀，剥掉再匹配
        lock (_logGate)
        {
            _engineLines.Add((++_seq, line));
            if (_engineLines.Count > MaxEngineLines) _engineLines.RemoveRange(0, MaxEngineLines / 4);
        }
    }

    private long CurrentSeq() { lock (_logGate) return _seq; }

    private List<string> LinesAfter(long seq)
    {
        lock (_logGate) return _engineLines.Where(x => x.Seq > seq).Select(x => x.Line).ToList();
    }

    /// <summary>在水位之后的引擎行里找本次请求的 req#N done 行并解析。
    /// 先确认水位后出现过 req#N started（只有 NInfer 打这种行；llama.cpp 没有 → 不等待、零开销）。
    /// done 行由引擎在响应收尾时打、可能晚于客户端读完流，所以轮询等待，上限 3 秒。</summary>
    private EngineDone? WaitEngineDone(long watermark)
    {
        var lines = LinesAfter(watermark);
        var lastStart = -1;
        for (var i = lines.Count - 1; i >= 0; i--)
            if (RxReqStart.IsMatch(lines[i])) { lastStart = i; break; }
        if (lastStart < 0) return null;

        var n = RxReqStart.Match(lines[lastStart]).Groups[1].Value;
        LogLine?.Invoke($"[测速] 引擎请求编号 req#{n}，等控制台 done 行（最多 {DoneWaitMs / 1000:N0}s）…");
        for (var waited = 0; ; )
        {
            var joined = JoinDoneFor(LinesAfter(watermark), n);
            if (joined != null)
            {
                LogLine?.Invoke($"[测速] 引擎控制台: {joined}");
                return ParseDone(joined);
            }
            waited += DonePollMs;
            if (waited >= DoneWaitMs) return null;
            Thread.Sleep(DonePollMs);
        }
    }

    /// <summary>找 req#N done 行。控制台窄行会把一长行折成多个物理行（续行以缩进 + | 开头），
    /// 把后续续行拼回一行再解析；遇到下一个 req# 行停止。</summary>
    private static string? JoinDoneFor(List<string> lines, string n)
    {
        var head = new Regex("^req#" + n + @" done");
        for (var i = 0; i < lines.Count; i++)
        {
            if (!head.IsMatch(lines[i])) continue;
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

    /// <summary>req#N done 行解析结果（白皮书 §9.5 行格式；字段缺失 = -1 / 空串）。</summary>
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

    // req#1 started | openai-chat stream | 1 message | max output 131,072 | thinking xhigh
    private static readonly Regex RxReqStart  = new(@"^req#(\d+) started", RegexOptions.Compiled);
    // req#1 done | openai-chat | output limit | prompt 1,133 | output 1,000 | cache 0 (0.0%) |
    //   TTFT 396 ms | total 2.2s | prefill 2,870.0 tok/s | decode 571.9 tok/s | mtp accepted 12/13 (91.5%)
    // （数字可能带千分位逗号；done 行可被控制台折行，由 JoinDoneFor 拼回后再解析）
    private static readonly Regex RxReqHead   = new(@"^req#\d+ ", RegexOptions.Compiled);
    private static readonly Regex RxTailHint  = new(@"tok/s|accepted|cache", RegexOptions.Compiled);
    private static readonly Regex RxDoneReason  = new(@"done \| [^|]+ \| ([^|]+) \|", RegexOptions.Compiled);
    private static readonly Regex RxDonePrompt  = new(@"\| prompt ([\d,]+)", RegexOptions.Compiled);
    private static readonly Regex RxDoneOutput  = new(@"\| output ([\d,]+)", RegexOptions.Compiled);
    private static readonly Regex RxDoneCache   = new(@"\| cache [\d,]+ \(([\d.]+)%\)", RegexOptions.Compiled);
    private static readonly Regex RxDoneTtft    = new(@"\| TTFT ([\d,.]+) ms", RegexOptions.Compiled);
    private static readonly Regex RxDonePrefill = new(@"\| prefill ([\d,.]+) tok/s", RegexOptions.Compiled);
    private static readonly Regex RxDoneDecode  = new(@"\| decode ([\d,.]+) tok/s", RegexOptions.Compiled);
    private static readonly Regex RxDoneAccept  = new(@"accepted ([\d,]+)/([\d,]+)(?: \(([\d.]+)%\))?", RegexOptions.Compiled);

    private static EngineDone? ParseDone(string line)
    {
        static double? Num(Regex rx, string s) =>
            rx.Match(s) is { Success: true } m
                ? double.Parse(m.Groups[1].Value.Replace(",", ""), CultureInfo.InvariantCulture)
                : (double?)null;

        var ttft = Num(RxDoneTtft, line);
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
                : $"{a}/{b}";                                     // 无自报百分比：不算了，留 a/b
        }
        return d;
    }

    private static string Truncate(string s, int n)
        => s.Length <= n ? s : s[..n] + "…";
}
