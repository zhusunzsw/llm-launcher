using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using LlmLauncher.Data;

namespace LlmLauncher.Core;

/// <summary>引擎实时读数（面板用）：实时 tok/s 与投机解码命中率。
/// 喂的是 LauncherService 的 LogLine 原始行（带 `0.29.965.203 I ` 时间戳+级别前缀），
/// 所以**所有正则一律不 ^ 锚定** —— 早期锚 ^ 被前缀打空、读数静默退回，是 BenchmarkService 踩过的坑。
/// 数据源按显式 <see cref="LogParserFamily"/> 选择；不再把日志格式和 API 能力混成一个 bool。
///   llama.cpp 实时：`n_gen = 217, tg = 71.91 t/s, tg_3s = 72.25 t/s`（约 3s 一行，tg_3s 是近 3 秒窗口，比自算差分准）
///   llama.cpp draft：`draft acceptance = 0.99 (101 accepted / 102 generated), mean len = 3.5`
///   Strata   实时：`[strata] thinking: 12 of max 48 tokens, 15.7 tok/s, 3 s`（约 1s 一行；phase 另有
///                   `answering` / `writing a tool call: <名>` / `tool call complete`）
///   Strata   prefill：只在请求末行里（`[strata] request ... prefill 10.6 tok/s decode 15.9 tok/s`），
///                   且该行要 `STRATA_REQUEST_LINES=1` 才打 → 标「上一请求」
///   NInfer   实时：`throughput | 5.0s | decode 38.6 tok/s (193 tok) | ...`（约 5s 一行）
///   NInfer   draft：只在请求结束的 `req#N done` 行里（`mtp accepted 381/944 (40.4%)` /
///                   `mixed speculation accepted 4,057/9,096 (44.6%)`），实时行里没有 → 标为「上一请求」。
///   Basalt   实时：`[server] live | s1 tg=85/119522 40.4t/s | total 40t/s`（每 2s 一行；total 是各槽合计）
///   Basalt   读取：`[server] s1 read  pp=50/205 10t/s 5s`（每约 1s；pp=已读/总 prompt token）
///   Basalt   末行：`[server] s1 done  pp=205/0c 14.9s  tg=39 36.1t/s acc=0% dl=2.4  ttft=15.0s  end=stop  hit=60.3% pcie=0.0%`
///   Basalt   加载：`[server] loading model weights [===> ] 23.0/51.7 GiB 3756 MB/s`（非 TTY 无方括号）
///            `acc` 是草稿接受率、`hit` 是专家缓存命中率（**不是** draft 命中，别混）；两者都只在该行出现。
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

    // ── Basalt ──
    // read（约 1s）：`[server] s1 read  pp=50/205 10t/s 5s`（总数为未知时引擎只给已读数）
    private static readonly Regex RxBasaltRead = new(
        @"\[server\]\s+\S+\s+read\s+pp=(\d[\d,]*)(?:/(\d[\d,]*))?(?:\s+([\d.]+)t/s)?",
        RegexOptions.Compiled);
    // live（每 2s）：`[server] live | s1 tg=85/119522 40.4t/s | total 40t/s`（分母可能是字面量 None）
    private static readonly Regex RxBasaltLiveTg = new(
        @"\[server\]\s+live\b[^\r\n]*?\btg=(\d[\d,]*)(?:/(?:\d[\d,]*|None))?",
        RegexOptions.Compiled);
    private static readonly Regex RxBasaltLiveTotal = new(
        @"\[server\]\s+live\b[^\r\n]*?\btotal\s+([\d.]+)t/s",
        RegexOptions.Compiled);
    // done（请求末行）：pp=总数/缓存c [读耗时] [读速率]  tg=生成数 [生成速率]  acc=..%  ttft=..s  hit=..%
    private static readonly Regex RxBasaltDone = new(
        @"\[server\]\s+\S+\s+done\s+pp=(\d[\d,]*)/(\d[\d,]*)c\s+(?:([\d.]+)s\s+)?(?:([\d.]+)t/s\s+)?tg=(\d[\d,]*)(?:\s+([\d.]+)t/s)?",
        RegexOptions.Compiled);
    private static readonly Regex RxBasaltTtft = new(
        @"\[server\]\s+\S+\s+done\b[^\r\n]*?\bttft=([\d.]+)s", RegexOptions.Compiled);
    private static readonly Regex RxBasaltAcc = new(
        @"\[server\]\s+\S+\s+done\b[^\r\n]*?\bacc=([\d.]+)%", RegexOptions.Compiled);
    private static readonly Regex RxBasaltHit = new(
        @"\[server\]\s+\S+\s+done\b[^\r\n]*?\bhit=([\d.]+)%", RegexOptions.Compiled);
    // dl= 每个投机窗口命中的 token 数（引擎 legend：dl=tokens per window；社区表的 draft_len_* 同一口径）
    private static readonly Regex RxBasaltDl = new(
        @"\[server\]\s+\S+\s+done\b[^\r\n]*?\bdl=([\d.]+)", RegexOptions.Compiled);
    // loading：TTY 带方括号、非 TTY 不带；总量后面必须有 GiB，才不会被 TTY 的 per-card 小字（3.1/12.5，无 GiB）冒充
    private static readonly Regex RxBasaltLoad = new(
        @"\[server\]\s+loading model weights[^\r\n]*?([\d.]+)\s*/\s*([\d.]+)\s*GiB", RegexOptions.Compiled);
    private static readonly Regex RxBasaltLoadGib = new(
        @"\[server\]\s+loading model weights\s+([\d.]+)\s+GiB", RegexOptions.Compiled);
    // 加载结束把进度清掉：`[server] weights  loaded, ...` / `[server] ready ...` / `[server] swap: M ready in X s`
    private static readonly Regex RxBasaltLoaded = new(
        @"\[server\]\s+(?:weights\s+loaded|ready\b|swap:.*\bready)", RegexOptions.Compiled);

    // ── Strata ──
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

    private readonly LogParserFamily _family;

    public LiveGenParser(LogParserFamily family) => _family = family;

    /// <summary>最近一次实时生成速度（tok/s）；null = 还没读到过。</summary>
    public double? TokSPerSec { get; private set; }
    public Freshness TokSFreshness { get; private set; } = Freshness.None;
    /// <summary>该读数的采集时刻（本地时钟），UI 用它判过期（生成停下后数字不该一直亮着）。</summary>
    public DateTime TokSAt { get; private set; }

    /// <summary>投机解码命中率（%）；null = 该引擎本次没启用投机解码，或本机没跑过。</summary>
    public double? DraftPct { get; private set; }
    public long? DraftAccepted { get; private set; }
    public long? DraftGenerated { get; private set; }
    /// <summary>每个投机窗口的 token 数（Basalt 末行 dl=，社区表 draft_len_* 同口径）；null = 没读到。</summary>
    public double? DraftLength { get; private set; }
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

    // ── Basalt ──
    /// <summary>加载进度的日志兜底：percent 0..100，gib = 已放置 GiB。
    /// /metrics 的 live.load 才是主来源，这里给 401 / 老服务端留一条。</summary>
    public double? LoadPercent { get; private set; }
    public double? LoadGib { get; private set; }

    /// <summary>提示词读取进度（read 行的 pp=已读/总数）；总数为空 = 引擎没给。</summary>
    public long? PromptRead { get; private set; }
    public long? PromptTotal { get; private set; }
    /// <summary>当前/刚结束请求的生成 token 数（live 行 tg=，多槽时取第一个槽）。</summary>
    public long? Generated { get; private set; }
    /// <summary>专家缓存命中率（done 行 hit=，**不是** draft 命中率）。</summary>
    public double? ExpertCacheHitPct { get; private set; }

    public void Feed(string line)
    {
        if (string.IsNullOrEmpty(line)) return;
        switch (_family)
        {
            case LogParserFamily.Llama: FeedLlama(line); break;
            case LogParserFamily.NInfer: FeedNInfer(line); break;
            case LogParserFamily.Strata: FeedStrata(line); break;
            case LogParserFamily.Basalt: FeedBasalt(line); break;
        }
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

    }

    private void FeedStrata(string line)
    {
        // 进度行约 1s 一条，是真正的实时窗口 → Live。
        var m = RxStrataTokS.Match(line);
        if (m.Success && D(m.Groups[1].Value) is { } st && st > 0)
        {
            TokSPerSec = st;
            TokSFreshness = Freshness.Live;
            TokSAt = DateTime.Now;
        }

        // 引擎自己的 prefill 速率只在请求末行出现一次（且要 STRATA_REQUEST_LINES=1）→ LastRequest。
        m = RxStrataRequest.Match(line);
        if (m.Success && D(m.Groups[5].Value) is { } spf)
        {
            PrefillTokSPerSec = spf;
            PrefillMs = D(m.Groups[3].Value);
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

    private void FeedBasalt(string line)
    {
        // ── 加载权重（只有 Basalt 打这一行；非 TTY 没有方括号）──
        var m = RxBasaltLoad.Match(line);
        if (m.Success && D(m.Groups[1].Value) is { } have && D(m.Groups[2].Value) is { } plan && plan > 0)
        {
            LoadGib = have;
            // 日志里的比例是「已放置 / 计划」，与 /metrics 的 percent 同口径（上限截到 100）。
            LoadPercent = Math.Clamp(have / plan * 100.0, 0, 100);
        }
        else if ((m = RxBasaltLoadGib.Match(line)).Success && D(m.Groups[1].Value) is { } gibOnly)
        {
            LoadGib = gibOnly;
            LoadPercent = null;   // 没有总量就不编百分比
        }
        else if (RxBasaltLoaded.IsMatch(line))
        {
            LoadGib = null;
            LoadPercent = null;
        }

        // ── 读提示词（约 1s 一条 → 真实时；done 行只在请求末出现）──
        m = RxBasaltRead.Match(line);
        if (m.Success)
        {
            PromptRead = L(m.Groups[1].Value);
            PromptTotal = L(m.Groups[2].Value);
            if (D(m.Groups[3].Value) is { } readRate && readRate > 0)
            {
                PrefillTokSPerSec = readRate;
                PrefillFreshness = Freshness.Live;
                PrefillAt = DateTime.Now;
            }
        }

        // ── 生成中（每 2s）：tg= 给本槽 token 数，total 给各槽合计速率 ──
        m = RxBasaltLiveTg.Match(line);
        if (m.Success && L(m.Groups[1].Value) is { } gen)
        {
            Generated = gen;
            if (RxBasaltLiveTotal.Match(line) is { Success: true } tm && D(tm.Groups[1].Value) is { } tps)
            {
                TokSPerSec = tps;
                TokSFreshness = Freshness.Live;
                TokSAt = DateTime.Now;
            }
        }

        // ── 请求末行：prefill 速率/耗时、tg 速率、draft 接受率、专家命中率都只在这里 ──
        m = RxBasaltDone.Match(line);
        if (!m.Success) return;

        var total = L(m.Groups[1].Value);
        var cached = L(m.Groups[2].Value);
        PromptTotal = total;
        if (L(m.Groups[5].Value) is { } doneGen) Generated = doneGen;
        // 与 llama.cpp 的 prompt tokens 同口径：缓存命中的部分没被重新读入。
        PrefillTokens = total is { } tt && cached is { } cc ? Math.Max(0, tt - cc) : total;
        // 末行属于已经结束的那个请求 → 有速率就标 LastRequest，面板写明「上一请求」而不是冒充实时。
        // 长 prompt 的末行可能不带 t/s，此时别动 read 行留下的 Live 读数。
        if (D(m.Groups[4].Value) is { } ppRate)
        {
            PrefillTokSPerSec = ppRate;
            PrefillFreshness = Freshness.LastRequest;
            PrefillAt = DateTime.Now;
        }
        if (D(m.Groups[6].Value) is { } tgRate)
        {
            TokSPerSec = tgRate;
            TokSFreshness = Freshness.LastRequest;
            TokSAt = DateTime.Now;
        }
        if (RxBasaltTtft.Match(line) is { Success: true } ttft && D(ttft.Groups[1].Value) is { } secs)
            PrefillMs = secs * 1000.0;
        if (RxBasaltAcc.Match(line) is { Success: true } acc && D(acc.Groups[1].Value) is { } accPct)
        {
            DraftPct = accPct;
            DraftFreshness = Freshness.LastRequest;
            // 只有百分比，没有 accepted/offered 计数 → 计数保持 null，别编。
        }
        if (RxBasaltDl.Match(line) is { Success: true } dl && D(dl.Groups[1].Value) is { } dlv)
            DraftLength = dlv;
        if (RxBasaltHit.Match(line) is { Success: true } hit && D(hit.Groups[1].Value) is { } hitPct)
            ExpertCacheHitPct = hitPct;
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
        var p = new LiveGenParser(LogParserFamily.Llama);
        p.Feed(llamaTokS);
        Check("llama tg_3s", p.TokSPerSec is { } v && Math.Abs(v - 72.25) < 0.001);
        Check("llama tok/s 应标 Live", p.TokSFreshness == Freshness.Live);

        p = new LiveGenParser(LogParserFamily.Llama);
        p.Feed("0.30.1.2 I slot print_timing: id  3 | task 1 | draft acceptance = 0.99020 (  101 accepted /   102 generated), mean len =   3.50");
        Check("llama draft pct", p.DraftPct is { } d && Math.Abs(d - 99.02) < 0.01);
        Check("llama draft 计数", p.DraftAccepted == 101 && p.DraftGenerated == 102);

        p = new LiveGenParser(LogParserFamily.Llama);
        p.Feed("1.2.3.4 I slot launch_slot_: id 3 | task 0 | accepted 101/102 draft tokens");
        Check("llama accept 兜底", p.DraftPct is { } d2 && Math.Abs(d2 - 99.019) < 0.01);

        p = new LiveGenParser(LogParserFamily.NInfer);
        p.Feed("INFO  throughput | 5.0s | decode 38.6 tok/s (193 tok) | running 1 (decode-ready 1) | batch 1.00 | host 2.3% (114 ms)");
        Check("ninfer decode", p.TokSPerSec is { } n && Math.Abs(n - 38.6) < 0.001);
        p.Feed("INFO  throughput | 5.0s | prefill 235.9 tok/s (1,177 tok) | decode 20.4 tok/s (102 tok) | running 1");
        Check("ninfer prefill", p.PrefillTokSPerSec is { } pf && Math.Abs(pf - 235.9) < 0.001);
        Check("ninfer prefill 应标 Live", p.PrefillFreshness == Freshness.Live);
        Check("ninfer prefill token 数", p.PrefillTokens == 1177);
        Check("ninfer 首 token 延迟（token 数 ÷ 速率）", p.PrefillMs is { } nms && Math.Abs(nms - 1177 / 235.9 * 1000) < 0.5);

        // llama.cpp 的 prefill 只在请求结束行里 —— 必须标 LastRequest，不能冒充实时
        p = new LiveGenParser(LogParserFamily.Llama);
        p.Feed("0.31.700.319 I slot print_timing: id  3 | task 0 | prompt eval time =     412.16 ms /  2410 tokens (    0.17 ms per token,  5847.30 tokens per second)");
        Check("llama prefill", p.PrefillTokSPerSec is { } lp && Math.Abs(lp - 5847.30) < 0.01);
        Check("llama prefill 应标 LastRequest", p.PrefillFreshness == Freshness.LastRequest);
        Check("llama prefill token 数", p.PrefillTokens == 2410);
        Check("llama 首 token 延迟", p.PrefillMs is { } lms && Math.Abs(lms - 412.16) < 0.01);

        p = new LiveGenParser(LogParserFamily.NInfer);
        p.Feed("req#7 done | openai-chat | stop | mixed speculation accepted 4,057/9,096 (44.6%) | ngram 863/2,933 accepted, 107 rounds");
        Check("ninfer mixed draft", p.DraftPct is { } md && Math.Abs(md - 44.6) < 0.05);
        Check("ninfer draft 应标 LastRequest", p.DraftFreshness == Freshness.LastRequest);

        // 空闲行不该产出读数（NInfer 空闲只打 running 0，没有 decode 字段）
        p = new LiveGenParser(LogParserFamily.NInfer);
        p.Feed("INFO  throughput | 5.0s | running 0 | batch 1.00 | host 5.2% (262 ms)");
        Check("ninfer 空闲无读数", p.TokSPerSec == null && p.DraftPct == null);

        p = new LiveGenParser(LogParserFamily.Llama);
        p.Feed("[strata] thinking: 12 of max 48 tokens, 15.7 tok/s, 3 s");
        p.Feed("[server] live | s1 tg=85/119522 40.4t/s | total 40t/s");
        Check("llama parser 不串用 Strata/Basalt 规则",
              p.TokSPerSec == null && p.Generated == null);

        // ── Strata ──
        // 行首带真实前缀：正则若误加 ^ 锚定，这里必然失败
        p = new LiveGenParser(LogParserFamily.Strata);
        p.Feed("2026-10-11 00:01:23,456 [strata] thinking: 12 of max 48 tokens, 15.7 tok/s, 3 s");
        Check("strata 进度 tok/s", p.TokSPerSec is { } sv && Math.Abs(sv - 15.7) < 0.001);
        Check("strata 进度应标 Live", p.TokSFreshness == Freshness.Live);

        // phase 含冒号的那两种（工具调用）也必须命中 —— 这是 `.*?` 吸收 phase 段的理由
        p = new LiveGenParser(LogParserFamily.Strata);
        p.Feed("2026-10-11 00:01:24,456 [strata] writing a tool call: read_file 41 of max 48 tokens, 14.0 tok/s, 5 s");
        Check("strata 工具调用 tok/s", p.TokSPerSec is { } sv2 && Math.Abs(sv2 - 14.0) < 0.001);

        // token 数带千分位逗号（长回复时 server.py 用 `%d`，但缓存/总数走格式化路径时可能带逗号）
        p = new LiveGenParser(LogParserFamily.Strata);
        p.Feed("[strata] answering: 1,234 of max 4,096 tokens, 9.5 tok/s, 12 s");
        Check("strata 带逗号 tok/s", p.TokSPerSec is { } sv3 && Math.Abs(sv3 - 9.5) < 0.001);

        // 请求末行 → prefill 标 LastRequest，token 数 = 总数 - 缓存命中
        p = new LiveGenParser(LogParserFamily.Strata);
        p.Feed("[strata] request prompt 58 cached 0 output 32 prompt_read 5472 ms total 7488 ms prefill 10.6 tok/s decode 15.9 tok/s");
        Check("strata prefill", p.PrefillTokSPerSec is { } sp && Math.Abs(sp - 10.6) < 0.001);
        Check("strata prefill 应标 LastRequest", p.PrefillFreshness == Freshness.LastRequest);
        Check("strata prefill token 数（总-缓存）", p.PrefillTokens == 58);
        Check("strata 首 token 延迟取 prompt_read", p.PrefillMs is { } sms && Math.Abs(sms - 5472) < 0.01);
        Check("strata 末行不覆盖实时 tok/s", p.TokSPerSec == null);

        p = new LiveGenParser(LogParserFamily.Strata);
        p.Feed("[strata] request prompt 1,024 cached 512 output 8 prompt_read 900 ms total 1200 ms prefill 240.5 tok/s decode 12.0 tok/s");
        Check("strata 末行带缓存时 token 数", p.PrefillTokens == 512);

        // 非读数行不得误命中（phase 文本里没有 `of max ... tokens, X tok/s` 结构）
        p = new LiveGenParser(LogParserFamily.Strata);
        p.Feed("[strata] model unloaded after 600 s idle; the next request starts the engine again");
        Check("strata 非读数行无 tok/s", p.TokSPerSec == null && p.PrefillTokSPerSec == null);

        // ── Basalt ──
        // 行首带真实前缀：正则若误加 ^ 锚定，这里必然失败
        p = new LiveGenParser(LogParserFamily.Basalt);
        p.Feed("2026-11-23 12:00:00,123 [server] s1 read  pp=50/205 10t/s 5s");
        Check("basalt read 进度", p.PromptRead == 50 && p.PromptTotal == 205);
        Check("basalt read 速率", p.PrefillTokSPerSec is { } br1 && Math.Abs(br1 - 10.0) < 0.001);
        Check("basalt read 应标 Live", p.PrefillFreshness == Freshness.Live);

        p = new LiveGenParser(LogParserFamily.Basalt);
        p.Feed("INFO [server] live | s1 tg=85/119522 40.4t/s | total 40t/s");
        Check("basalt live tok/s（取合计）", p.TokSPerSec is { } bl1 && Math.Abs(bl1 - 40.0) < 0.001);
        Check("basalt live 已生成", p.Generated == 85);
        Check("basalt live 应标 Live", p.TokSFreshness == Freshness.Live);

        // 多槽：合计速率才是面板上的 tok/s，单槽 tg= 只当生成数
        p = new LiveGenParser(LogParserFamily.Basalt);
        p.Feed("[server] live | s1 tg=10/4096 20.0t/s | s2 tg=30/4096 60.0t/s | total 80t/s");
        Check("basalt 多槽合计 tok/s", p.TokSPerSec is { } bl2 && Math.Abs(bl2 - 80.0) < 0.001);

        p = new LiveGenParser(LogParserFamily.Basalt);
        p.Feed("I [server] s1 done  pp=205/0c 14.9s  tg=39 36.1t/s acc=0% dl=2.4  ttft=15.0s  end=stop  hit=60.3%  pcie=0.0%");
        Check("basalt done token 数（总-缓存）", p.PrefillTokens == 205 && p.PromptTotal == 205);
        Check("basalt done 首 token 延迟", p.PrefillMs is { } bm && Math.Abs(bm - 15000.0) < 0.01);
        Check("basalt done tg 速率", p.TokSPerSec is { } bt && Math.Abs(bt - 36.1) < 0.001);
        Check("basalt done 应标 LastRequest", p.TokSFreshness == Freshness.LastRequest);
        Check("basalt done draft 接受率", p.DraftPct is { } da && Math.Abs(da - 0.0) < 0.001);
        Check("basalt acc 只是百分比，不编计数", p.DraftAccepted == null && p.DraftGenerated == null);
        Check("basalt done 专家命中率", p.ExpertCacheHitPct is { } bh && Math.Abs(bh - 60.3) < 0.01);
        Check("basalt done 每窗口 token（dl=，社区表 draft_len 同口径）", p.DraftLength is { } bdl && Math.Abs(bdl - 2.4) < 0.001);

        // 带读速率的 done 行（短 prompt 才有 t/s）
        p = new LiveGenParser(LogParserFamily.Basalt);
        p.Feed("[server] s1 done  pp=96/89c 0.1s 14.9t/s  tg=1720 119.6t/s acc=65% dl=2.9  ttft=0.1s  end=stop  hit=89.7%  pcie=39.3%");
        Check("basalt done 读速率", p.PrefillTokSPerSec is { } bd && Math.Abs(bd - 14.9) < 0.001);
        Check("basalt done 缓存命中的 token 数", p.PrefillTokens == 7);

        // 加载：TTY 带方括号 / 非 TTY 不带，两种都要命中；TTY 的 per-card 小字（3.1/12.5，无 GiB）不能当总量
        p = new LiveGenParser(LogParserFamily.Basalt);
        p.Feed("I [server] loading model weights [==========>             ]  23.0/51.7 GiB  3756 MB/s");
        Check("basalt 加载 GiB", p.LoadGib is { } bg && Math.Abs(bg - 23.0) < 0.001);
        Check("basalt 加载百分比", p.LoadPercent is { } bp && Math.Abs(bp - 23.0 / 51.7 * 100) < 0.01);

        p = new LiveGenParser(LogParserFamily.Basalt);
        p.Feed("I [server] loading model weights  23.0/51.7 GiB  3756 MB/s");
        Check("basalt 非 TTY 加载", p.LoadGib is { } bg2 && Math.Abs(bg2 - 23.0) < 0.001);

        p = new LiveGenParser(LogParserFamily.Basalt);
        p.Feed("[server] loading model weights: cuda0 3.1/12.5 23.0/51.7 GiB 3756 MB/s");
        Check("basalt TTY 加载取 GiB 那对", p.LoadGib is { } bg3 && Math.Abs(bg3 - 23.0) < 0.001);

        p = new LiveGenParser(LogParserFamily.Basalt);
        p.Feed("I [server] loading model weights  23.0 GiB  3756 MB/s");
        Check("basalt 无总量时只有 GiB", p.LoadGib == 23.0 && p.LoadPercent == null);

        p.Feed("[server] weights  loaded, ctx=8192 images=off");
        Check("basalt 加载完成清进度", p.LoadGib == null && p.LoadPercent == null);

        // read 行没给总数时只记已读，不编分母
        p = new LiveGenParser(LogParserFamily.Basalt);
        p.Feed("[server] s1 read  pp=50 10t/s 5s");
        Check("basalt read 无总数", p.PromptRead == 50 && p.PromptTotal == null);

        if (errs.Count > 0)
            throw new InvalidOperationException("LiveGenParser 自检失败：" + string.Join("；", errs));
    }
}
