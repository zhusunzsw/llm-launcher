using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace LlmLauncher.Core;

/// <summary>引擎实时读数（面板用）：实时 tok/s 与投机解码命中率。
/// 喂的是 LauncherService 的 LogLine 原始行（带 `0.29.965.203 I ` 时间戳+级别前缀），
/// 所以**所有正则一律不 ^ 锚定** —— 早期锚 ^ 被前缀打空、读数静默退回，是 BenchmarkService 踩过的坑。
/// 数据源按引擎族分（gguf = llama.cpp 系，ninfer = NInfer）：
///   llama.cpp 实时：`n_gen = 217, tg = 71.91 t/s, tg_3s = 72.25 t/s`（约 3s 一行，tg_3s 是近 3 秒窗口，比自算差分准）
///   llama.cpp draft：`draft acceptance = 0.99 (101 accepted / 102 generated), mean len = 3.5`
///   NInfer   实时：`throughput | 5.0s | decode 38.6 tok/s (193 tok) | ...`（约 5s 一行）
///   NInfer   draft：只在请求结束的 `req#N done` 行里（`mtp accepted 381/944 (40.4%)` /
///                   `mixed speculation accepted 4,057/9,096 (44.6%)`），实时行里没有 → 标为「上一请求」。
/// 注意：`/metrics` 的 counter 在请求结束前不更新（实测），**不能**做实时读数，故不在此接入。</summary>
public sealed class LiveGenParser
{
    // ── llama.cpp 系 ──
    private static readonly Regex RxLlamaTokS   = new(@"n_gen\s*=\s*(\d+),\s*tg\s*=\s*([\d.]+)\s*t/s,\s*tg_3s\s*=\s*([\d.]+)\s*t/s", RegexOptions.Compiled);
    private static readonly Regex RxLlamaDraft  = new(@"draft acceptance\s*=\s*([\d.]+)\s*\(\s*([\d,]+)\s*accepted\s*/\s*([\d,]+)\s*generated\s*\)", RegexOptions.Compiled);
    private static readonly Regex RxLlamaAccept = new(@"accepted\s+(\d+)/(\d+)\s+draft tokens", RegexOptions.Compiled);

    // llama.cpp 的 prefill 速度**只在请求结束行**里出现（`prompt eval time = ...`），
    // 实测 9k token 的长 prompt 全程没有任何中间进度行 → 只能标「上一请求」，不能冒充实时。
    private static readonly Regex RxLlamaPromptEval = new(@"prompt eval time\s*=\s*[\d.]+\s*ms\s*/\s*([\d,]+)\s*tokens\s*\(\s*[\d.]+\s*ms per token,\s*([\d.]+)\s*tokens per second\)", RegexOptions.Compiled);

    // ── NInfer ──
    private static readonly Regex RxNInferDecode = new(@"\|\s*decode\s+([\d.]+)\s*tok/s", RegexOptions.Compiled);
    private static readonly Regex RxNInferPrefill = new(@"\|\s*prefill\s+([\d.]+)\s*tok/s\s*\(\s*([\d,]+)\s*tok\)", RegexOptions.Compiled);
    private static readonly Regex RxNInferMtp    = new(@"mtp accepted\s+([\d,]+)/([\d,]+)", RegexOptions.Compiled);
    private static readonly Regex RxNInferMixed  = new(@"mixed speculation accepted\s+([\d,]+)/([\d,]+)", RegexOptions.Compiled);

    /// <summary>本次读数来自实时行还是「上一请求结束」的汇总行。</summary>
    public enum Freshness { None, Live, LastRequest }

    private readonly bool _llama;

    /// <param name="modelFormat">引擎的「模型格式」（`gguf` / `ninfer`），决定解析哪一族格式串。</param>
    public LiveGenParser(string? modelFormat) => _llama = !string.Equals(modelFormat, "ninfer", StringComparison.OrdinalIgnoreCase);

    /// <summary>最近一次实时生成速度（tok/s）；null = 还没读到过。</summary>
    public double? TokSPerSec { get; private set; }
    public Freshness TokSFreshness { get; private set; } = Freshness.None;
    /// <summary>该读数的采集时刻（本地时钟），UI 用它判过期（生成停下后数字不该一直亮着）。</summary>
    public DateTime TokSAt { get; private set; }

    /// <summary>投机解码命中率（%）；null = 该引擎本次没启用投机解码，或本机没跑过。</summary>
    public double? DraftPct { get; private set; }
    public long? DraftAccepted { get; private set; }
    public long? DraftGenerated { get; private set; }
    public Freshness DraftFreshness { get; private set; } = Freshness.None;

    /// <summary>prefill（提示词处理）速度（tok/s）；null = 还没读到过。
    /// 与 tok/s 不同，两个引擎族都拿不到「持续实时」的 prefill：llama.cpp 只在请求结束行里给，
    /// NInfer 在 5s 窗口行里给（prefill 阶段通常就一两个窗口）。所以这里也带 Freshness，
    /// 面板要按 Live / LastRequest 分别措辞，不能一律标成实时。</summary>
    public double? PrefillTokSPerSec { get; private set; }
    public Freshness PrefillFreshness { get; private set; } = Freshness.None;
    /// <summary>该读数的采集时刻，UI 用它判过期。</summary>
    public DateTime PrefillAt { get; private set; }
    /// <summary>本次 prefill 处理的 token 数（NInfer 的 `(N tok)` / llama.cpp 的 prompt tokens）。</summary>
    public long? PrefillTokens { get; private set; }

    public void Feed(string line)
    {
        if (string.IsNullOrEmpty(line)) return;
        if (_llama) FeedLlama(line); else FeedNInfer(line);
    }

    private void FeedLlama(string line)
    {
        var m = RxLlamaTokS.Match(line);
        if (m.Success)
        {
            // tg_3s（第 3 组）是近 3 秒滑动窗口速度，比全程均值 tg 更贴近「现在有多快」。
            if (D(m.Groups[3].Value) is { } t3s && t3s > 0)
            {
                TokSPerSec = t3s;
                TokSFreshness = Freshness.Live;
                TokSAt = DateTime.Now;
            }
        }

        // prompt eval time 只在请求结束那一下打印 → 一律标 LastRequest（实测长 prompt 也没有中间行）。
        m = RxLlamaPromptEval.Match(line);
        if (m.Success && D(m.Groups[2].Value) is { } pf)
        {
            PrefillTokSPerSec = pf;
            PrefillTokens = L(m.Groups[1].Value);
            PrefillFreshness = Freshness.LastRequest;
            PrefillAt = DateTime.Now;
        }

        m = RxLlamaDraft.Match(line);
        if (m.Success)
        {
            DraftAccepted = L(m.Groups[2].Value);
            DraftGenerated = L(m.Groups[3].Value);
            DraftPct = D(m.Groups[1].Value) is { } f ? f * 100.0 : Ratio(DraftAccepted, DraftGenerated);
            DraftFreshness = Freshness.Live;
            return;
        }

        m = RxLlamaAccept.Match(line);
        if (m.Success)
        {
            DraftAccepted = L(m.Groups[1].Value);
            DraftGenerated = L(m.Groups[2].Value);
            DraftPct = Ratio(DraftAccepted, DraftGenerated);
            DraftFreshness = Freshness.Live;
        }
    }

    private void FeedNInfer(string line)
    {
        var m = RxNInferDecode.Match(line);
        if (m.Success && D(m.Groups[1].Value) is { } d)
        {
            TokSPerSec = d;
            TokSFreshness = Freshness.Live;
            TokSAt = DateTime.Now;
        }

        m = RxNInferPrefill.Match(line);
        if (m.Success && D(m.Groups[1].Value) is { } p)
        {
            PrefillTokSPerSec = p;
            PrefillTokens = L(m.Groups[2].Value);
            PrefillFreshness = Freshness.Live;
            PrefillAt = DateTime.Now;
        }

        // draft 只在请求结束行里出现 —— 标 LastRequest，面板要写明「上一请求」而不是冒充实时。
        m = RxNInferMtp.Match(line);
        if (!m.Success) m = RxNInferMixed.Match(line);
        if (m.Success)
        {
            DraftAccepted = L(m.Groups[1].Value);
            DraftGenerated = L(m.Groups[2].Value);
            DraftPct = Ratio(DraftAccepted, DraftGenerated);
            DraftFreshness = Freshness.LastRequest;
        }
    }

    private static double? Ratio(long? a, long? b) =>
        a is { } x && b is { } y && y > 0 ? 100.0 * x / y : null;

    private static double? D(string s) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

    private static long? L(string s) =>
        long.TryParse(s.Replace(",", ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;

    // ────────── 自检：静态构造时跑一遍真实样例行，格式串对不上就当场炸，别等面板显示空白 ──────────
    static LiveGenParser()
    {
        var errs = new List<string>();
        void Check(string what, bool ok) { if (!ok) errs.Add(what); }

        // 行首带真实前缀：正则若误加 ^ 锚定，这里必然失败
        const string llamaTokS = "0.29.965.203 I slot print_timing: id  3 | task 1 | n_gen =    217, tg =  71.91 t/s, tg_3s =  72.25 t/s";
        var p = new LiveGenParser("gguf");
        p.Feed(llamaTokS);
        Check("llama tg_3s", p.TokSPerSec is { } v && Math.Abs(v - 72.25) < 0.001);
        Check("llama tok/s 应标 Live", p.TokSFreshness == Freshness.Live);

        p = new LiveGenParser("gguf");
        p.Feed("0.30.1.2 I slot print_timing: id  3 | task 1 | draft acceptance = 0.99020 (  101 accepted /   102 generated), mean len =   3.50");
        Check("llama draft pct", p.DraftPct is { } d && Math.Abs(d - 99.02) < 0.01);
        Check("llama draft 计数", p.DraftAccepted == 101 && p.DraftGenerated == 102);

        p = new LiveGenParser("gguf");
        p.Feed("1.2.3.4 I slot launch_slot_: id 3 | task 0 | accepted 101/102 draft tokens");
        Check("llama accept 兜底", p.DraftPct is { } d2 && Math.Abs(d2 - 99.019) < 0.01);

        p = new LiveGenParser("ninfer");
        p.Feed("INFO  throughput | 5.0s | decode 38.6 tok/s (193 tok) | running 1 (decode-ready 1) | batch 1.00 | host 2.3% (114 ms)");
        Check("ninfer decode", p.TokSPerSec is { } n && Math.Abs(n - 38.6) < 0.001);
        p.Feed("INFO  throughput | 5.0s | prefill 235.9 tok/s (1,177 tok) | decode 20.4 tok/s (102 tok) | running 1");
        Check("ninfer prefill", p.PrefillTokSPerSec is { } pf && Math.Abs(pf - 235.9) < 0.001);
        Check("ninfer prefill 应标 Live", p.PrefillFreshness == Freshness.Live);
        Check("ninfer prefill token 数", p.PrefillTokens == 1177);

        // llama.cpp 的 prefill 只在请求结束行里 —— 必须标 LastRequest，不能冒充实时
        p = new LiveGenParser("gguf");
        p.Feed("0.31.700.319 I slot print_timing: id  3 | task 0 | prompt eval time =     412.16 ms /  2410 tokens (    0.17 ms per token,  5847.30 tokens per second)");
        Check("llama prefill", p.PrefillTokSPerSec is { } lp && Math.Abs(lp - 5847.30) < 0.01);
        Check("llama prefill 应标 LastRequest", p.PrefillFreshness == Freshness.LastRequest);
        Check("llama prefill token 数", p.PrefillTokens == 2410);

        p = new LiveGenParser("ninfer");
        p.Feed("req#7 done | openai-chat | stop | mixed speculation accepted 4,057/9,096 (44.6%) | ngram 863/2,933 accepted, 107 rounds");
        Check("ninfer mixed draft", p.DraftPct is { } md && Math.Abs(md - 44.6) < 0.05);
        Check("ninfer draft 应标 LastRequest", p.DraftFreshness == Freshness.LastRequest);

        // 空闲行不该产出读数（NInfer 空闲只打 running 0，没有 decode 字段）
        p = new LiveGenParser("ninfer");
        p.Feed("INFO  throughput | 5.0s | running 0 | batch 1.00 | host 5.2% (262 ms)");
        Check("ninfer 空闲无读数", p.TokSPerSec == null && p.DraftPct == null);

        if (errs.Count > 0)
            throw new InvalidOperationException("LiveGenParser 自检失败：" + string.Join("；", errs));
    }
}
