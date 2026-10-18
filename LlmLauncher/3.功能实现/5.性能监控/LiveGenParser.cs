using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace LlmLauncher.Core;

/// <summary>引擎实时读数（面板用）：实时 tok/s 与投机解码命中率。
/// 喂的是 LauncherService 的 LogLine 原始行（带 `0.29.965.203 I ` 时间戳+级别前缀），
/// 所以**所有正则一律不 ^ 锚定** —— 早期锚 ^ 被前缀打空、读数静默退回，是 BenchmarkService 踩过的坑。
/// 数据源按引擎族分（ninfer = NInfer；其余 = llama.cpp 系，**Strata 也走这一支**）：
///   llama.cpp 实时：`n_gen = 217, tg = 71.91 t/s, tg_3s = 72.25 t/s`（约 3s 一行，tg_3s 是近 3 秒窗口，比自算差分准）
///   llama.cpp draft：`draft acceptance = 0.99 (101 accepted / 102 generated), mean len = 3.5`
///   Strata   实时：`[strata] thinking: 12 of max 48 tokens, 15.7 tok/s, 3 s`（约 1s 一行；phase 另有
///                   `answering` / `writing a tool call: <名>` / `tool call complete`）
///   Strata   prefill：只在请求末行里（`[strata] request ... prefill 10.6 tok/s decode 15.9 tok/s`），
///                   且该行要 `STRATA_REQUEST_LINES=1` 才打 → 标「上一请求」
///   NInfer   实时：`throughput | 5.0s | decode 38.6 tok/s (193 tok) | ...`（约 5s 一行）
///   NInfer   draft：只在请求结束的 `req#N done` 行里（`mtp accepted 381/944 (40.4%)` /
///                   `mixed speculation accepted 4,057/9,096 (44.6%)`），实时行里没有 → 标为「上一请求」。
/// 注意：`/metrics` 的 counter 在请求结束前不更新（实测），**不能**做实时读数，故不在此接入。
/// Strata 的 draft 命中率**取不到**：它只在 HTTP 响应的 `timings.draft_n/draft_n_accepted` 里，
/// 控制台行（server.py 的 stdout）不含这两个数 → 面板该瓷砖对 Strata 恒为 `—`，不是解析失败。</summary>
public sealed class LiveGenParser
{
    // ── llama.cpp 系 ──
    private static readonly Regex RxLlamaTokS   = new(@"n_gen\s*=\s*(\d+),\s*tg\s*=\s*([\d.]+)\s*t/s,\s*tg_3s\s*=\s*([\d.]+)\s*t/s", RegexOptions.Compiled);
    private static readonly Regex RxLlamaDraft  = new(@"draft acceptance\s*=\s*([\d.]+)\s*\(\s*([\d,]+)\s*accepted\s*/\s*([\d,]+)\s*generated\s*\)", RegexOptions.Compiled);
    private static readonly Regex RxLlamaAccept = new(@"accepted\s+(\d+)/(\d+)\s+draft tokens", RegexOptions.Compiled);

    // llama.cpp 的 prefill 速度**只在请求结束行**里出现（`prompt eval time = ...`），
    // 实测 9k token 的长 prompt 全程没有任何中间进度行 → 只能标「上一请求」，不能冒充实时。
    // 第 1 组是这行最前面的毫秒数 —— 那就是首 token 延迟（处理完 prompt 才出第一个字，
    // 无缓存时 prompt eval 用时 ≈ TTFT）。以前只用 [\d.]+ 匹配、不捕获，白丢了一个读数。
    private static readonly Regex RxLlamaPromptEval = new(@"prompt eval time\s*=\s*([\d.]+)\s*ms\s*/\s*([\d,]+)\s*tokens\s*\(\s*[\d.]+\s*ms per token,\s*([\d.]+)\s*tokens per second\)", RegexOptions.Compiled);

    // ── NInfer ──
    private static readonly Regex RxNInferDecode = new(@"\|\s*decode\s+([\d.]+)\s*tok/s", RegexOptions.Compiled);
    private static readonly Regex RxNInferPrefill = new(@"\|\s*prefill\s+([\d.]+)\s*tok/s\s*\(\s*([\d,]+)\s*tok\)", RegexOptions.Compiled);
    private static readonly Regex RxNInferMtp    = new(@"mtp accepted\s+([\d,]+)/([\d,]+)", RegexOptions.Compiled);
    private static readonly Regex RxNInferMixed  = new(@"mixed speculation accepted\s+([\d,]+)/([\d,]+)", RegexOptions.Compiled);

    // ── Strata ──（引擎族判据把它算进 llama 系，但格式串与 llama.cpp 无交集，故并列而不冲突）
    // server.py 自己的 stdout 每约 1s 打一行进度（`_progress`，`serve/server.py:3402`）：
    //   `[strata] thinking: 12 of max 48 tokens, 15.7 tok/s, 3 s`
    // phase 取 `thinking` / `answering` / `writing a tool call: <名>` / `tool call complete`，
    // 后者含冒号，所以 phase 段用 `.*?` 吸收，只钉住尾部无歧义的 `N of max M tokens, X tok/s`。
    private static readonly Regex RxStrataTokS = new(
        @"\[strata\]\s.*?\d[\d,]*\s+of max\s+\d[\d,]*\s+tokens,\s+([\d.]+)\s+tok/s", RegexOptions.Compiled);

    // 请求末行（`serve/server.py:406`，需 `STRATA_REQUEST_LINES=1` 才打）：
    //   `[strata] request prompt 58 cached 0 output 32 prompt_read 5472 ms total 7488 ms prefill 10.6 tok/s decode 15.9 tok/s`
    // 引擎自己的 prefill 速率只在这里出现一次 → 标 LastRequest（decode 那一项不取：见 FeedLlama 的注释）。
    private static readonly Regex RxStrataRequest = new(
        @"\[strata\]\s+request prompt\s+(\d[\d,]*)\s+cached\s+(\d[\d,]*)\s+output\s+\d[\d,]*\s+prompt_read\s+([\d.]+)\s+ms\s+total\s+([\d.]+)\s+ms\s+prefill\s+([\d.]+)\s+tok/s\s+decode\s+[\d.]+\s+tok/s",
        RegexOptions.Compiled);

    /// <summary>本次读数来自实时行还是「上一请求结束」的汇总行。</summary>
    public enum Freshness { None, Live, LastRequest }

    private readonly bool _llama;

    /// <param name="isLlamaFamily">是否 llama.cpp 系（<see cref="Data.Engine.IsLlamaFamily"/>），
    /// 决定解析哪一族格式串。**不在这里按引擎名/格式名重判** —— 判据只有一份。</param>
    public LiveGenParser(bool isLlamaFamily) => _llama = isLlamaFamily;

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

    /// <summary>首 token 延迟（毫秒）：处理完提示词、吐出第一个字之前等了多久。
    /// llama.cpp 取 `prompt eval time` 的毫秒数；strata 取请求末行的 `prompt_read`；
    /// NInfer 没有毫秒字段，用「prefill token 数 ÷ prefill 速率」折算。
    /// 与 <see cref="PrefillTokSPerSec"/> 同源同行，所以新鲜度/采集时刻共用 <see cref="PrefillFreshness"/> 与 <see cref="PrefillAt"/>。</summary>
    public double? PrefillMs { get; private set; }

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
        if (m.Success && D(m.Groups[3].Value) is { } pf)
        {
            PrefillTokSPerSec = pf;
            PrefillTokens = L(m.Groups[2].Value);
            PrefillMs = D(m.Groups[1].Value);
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

        // ── Strata（同属 llama 系，但格式串独立）──
        // 进度行约 1s 一条，是真正的实时窗口 → Live。与 llama.cpp 的 tg_3s 同义（引擎自算的速率）。
        m = RxStrataTokS.Match(line);
        if (m.Success && D(m.Groups[1].Value) is { } st && st > 0)
        {
            TokSPerSec = st;
            TokSFreshness = Freshness.Live;
            TokSAt = DateTime.Now;
        }

        // 引擎自己的 prefill 速率只在请求末行出现一次（且要 STRATA_REQUEST_LINES=1）→ LastRequest。
        // 不取该行的 decode：实时进度行已经在给同一件事，且标成 LastRequest 会让面板在请求结束那刻
        // 从绿色读数跳成「空闲」，丢掉本可继续显示的实时值。
        m = RxStrataRequest.Match(line);
        if (m.Success && D(m.Groups[5].Value) is { } spf)
        {
            PrefillTokSPerSec = spf;
            // prompt_read 是「读完提示词」的毫秒数，即首 token 延迟；total 是整个请求，不取。
            PrefillMs = D(m.Groups[3].Value);
            // 第 1 组是 prompt 总 token 数、第 2 组是缓存命中数 —— 本次真正读入的是两者之差，
            // 与 llama.cpp 的 prompt tokens 口径一致（命中部分没被重新处理）。
            var total = L(m.Groups[1].Value);
            var cached = L(m.Groups[2].Value);
            PrefillTokens = total is { } tt && cached is { } cc ? Math.Max(0, tt - cc) : total;
            PrefillFreshness = Freshness.LastRequest;
            PrefillAt = DateTime.Now;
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
            // NInfer 的窗口行不给毫秒，只有「速率 + token 数」—— 两者一除就是这批 token 用了多久，
            // 与 llama.cpp 的 prompt eval time 同口径（同一次 prefill 的吞吐 × 数量）。
            PrefillMs = p > 0 && PrefillTokens is { } pt && pt > 0 ? pt / p * 1000.0 : null;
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
        var p = new LiveGenParser(true);
        p.Feed(llamaTokS);
        Check("llama tg_3s", p.TokSPerSec is { } v && Math.Abs(v - 72.25) < 0.001);
        Check("llama tok/s 应标 Live", p.TokSFreshness == Freshness.Live);

        p = new LiveGenParser(true);
        p.Feed("0.30.1.2 I slot print_timing: id  3 | task 1 | draft acceptance = 0.99020 (  101 accepted /   102 generated), mean len =   3.50");
        Check("llama draft pct", p.DraftPct is { } d && Math.Abs(d - 99.02) < 0.01);
        Check("llama draft 计数", p.DraftAccepted == 101 && p.DraftGenerated == 102);

        p = new LiveGenParser(true);
        p.Feed("1.2.3.4 I slot launch_slot_: id 3 | task 0 | accepted 101/102 draft tokens");
        Check("llama accept 兜底", p.DraftPct is { } d2 && Math.Abs(d2 - 99.019) < 0.01);

        p = new LiveGenParser(false);
        p.Feed("INFO  throughput | 5.0s | decode 38.6 tok/s (193 tok) | running 1 (decode-ready 1) | batch 1.00 | host 2.3% (114 ms)");
        Check("ninfer decode", p.TokSPerSec is { } n && Math.Abs(n - 38.6) < 0.001);
        p.Feed("INFO  throughput | 5.0s | prefill 235.9 tok/s (1,177 tok) | decode 20.4 tok/s (102 tok) | running 1");
        Check("ninfer prefill", p.PrefillTokSPerSec is { } pf && Math.Abs(pf - 235.9) < 0.001);
        Check("ninfer prefill 应标 Live", p.PrefillFreshness == Freshness.Live);
        Check("ninfer prefill token 数", p.PrefillTokens == 1177);
        Check("ninfer 首 token 延迟（token 数 ÷ 速率）", p.PrefillMs is { } nms && Math.Abs(nms - 1177 / 235.9 * 1000) < 0.5);

        // llama.cpp 的 prefill 只在请求结束行里 —— 必须标 LastRequest，不能冒充实时
        p = new LiveGenParser(true);
        p.Feed("0.31.700.319 I slot print_timing: id  3 | task 0 | prompt eval time =     412.16 ms /  2410 tokens (    0.17 ms per token,  5847.30 tokens per second)");
        Check("llama prefill", p.PrefillTokSPerSec is { } lp && Math.Abs(lp - 5847.30) < 0.01);
        Check("llama prefill 应标 LastRequest", p.PrefillFreshness == Freshness.LastRequest);
        Check("llama prefill token 数", p.PrefillTokens == 2410);
        Check("llama 首 token 延迟", p.PrefillMs is { } lms && Math.Abs(lms - 412.16) < 0.01);

        p = new LiveGenParser(false);
        p.Feed("req#7 done | openai-chat | stop | mixed speculation accepted 4,057/9,096 (44.6%) | ngram 863/2,933 accepted, 107 rounds");
        Check("ninfer mixed draft", p.DraftPct is { } md && Math.Abs(md - 44.6) < 0.05);
        Check("ninfer draft 应标 LastRequest", p.DraftFreshness == Freshness.LastRequest);

        // 空闲行不该产出读数（NInfer 空闲只打 running 0，没有 decode 字段）
        p = new LiveGenParser(false);
        p.Feed("INFO  throughput | 5.0s | running 0 | batch 1.00 | host 5.2% (262 ms)");
        Check("ninfer 空闲无读数", p.TokSPerSec == null && p.DraftPct == null);

        // ── Strata（走 llama 族分支，但格式串是它自己的）──
        // 行首带真实前缀：正则若误加 ^ 锚定，这里必然失败
        p = new LiveGenParser(true);
        p.Feed("2026-10-11 00:01:23,456 [strata] thinking: 12 of max 48 tokens, 15.7 tok/s, 3 s");
        Check("strata 进度 tok/s", p.TokSPerSec is { } sv && Math.Abs(sv - 15.7) < 0.001);
        Check("strata 进度应标 Live", p.TokSFreshness == Freshness.Live);

        // phase 含冒号的那两种（工具调用）也必须命中 —— 这是 `.*?` 吸收 phase 段的理由
        p = new LiveGenParser(true);
        p.Feed("2026-10-11 00:01:24,456 [strata] writing a tool call: read_file 41 of max 48 tokens, 14.0 tok/s, 5 s");
        Check("strata 工具调用 tok/s", p.TokSPerSec is { } sv2 && Math.Abs(sv2 - 14.0) < 0.001);

        // token 数带千分位逗号（长回复时 server.py 用 `%d`，但缓存/总数走格式化路径时可能带逗号）
        p = new LiveGenParser(true);
        p.Feed("[strata] answering: 1,234 of max 4,096 tokens, 9.5 tok/s, 12 s");
        Check("strata 带逗号 tok/s", p.TokSPerSec is { } sv3 && Math.Abs(sv3 - 9.5) < 0.001);

        // 请求末行 → prefill 标 LastRequest，token 数 = 总数 - 缓存命中
        p = new LiveGenParser(true);
        p.Feed("[strata] request prompt 58 cached 0 output 32 prompt_read 5472 ms total 7488 ms prefill 10.6 tok/s decode 15.9 tok/s");
        Check("strata prefill", p.PrefillTokSPerSec is { } sp && Math.Abs(sp - 10.6) < 0.001);
        Check("strata prefill 应标 LastRequest", p.PrefillFreshness == Freshness.LastRequest);
        Check("strata prefill token 数（总-缓存）", p.PrefillTokens == 58);
        Check("strata 首 token 延迟取 prompt_read", p.PrefillMs is { } sms && Math.Abs(sms - 5472) < 0.01);
        Check("strata 末行不覆盖实时 tok/s", p.TokSPerSec == null);

        p = new LiveGenParser(true);
        p.Feed("[strata] request prompt 1,024 cached 512 output 8 prompt_read 900 ms total 1200 ms prefill 240.5 tok/s decode 12.0 tok/s");
        Check("strata 末行带缓存时 token 数", p.PrefillTokens == 512);

        // 非读数行不得误命中（phase 文本里没有 `of max ... tokens, X tok/s` 结构）
        p = new LiveGenParser(true);
        p.Feed("[strata] model unloaded after 600 s idle; the next request starts the engine again");
        Check("strata 非读数行无 tok/s", p.TokSPerSec == null && p.PrefillTokSPerSec == null);

        if (errs.Count > 0)
            throw new InvalidOperationException("LiveGenParser 自检失败：" + string.Join("；", errs));
    }
}
