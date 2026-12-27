using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Threading;
using LlmLauncher.Data;

namespace LlmLauncher.Core;

/// <summary>BO-03 引擎侧 Prometheus 读数（llama.cpp 家族 <c>GET /metrics</c>，需启动参数带 <c>--metrics</c>；
/// Basalt 的 <c>GET /metrics</c> 也提供 Prometheus 文本，需 <c>Accept: text/plain</c>，指标前缀 <c>basalt_</c>）。
/// 只当**第④读数源**用：进备注，不覆盖 ①req# 控制台行 / ②响应 timings / ③客户端估算 的优先级。
/// 计数器必须请求前后各抓一次做差分 —— 累计 counter 不是速率（spec_decode_* 同理）。
/// 名字前缀按引擎族区分：llama.cpp 为 <c>llamacpp:</c>，Basalt 为 <c>basalt_</c>；同名多标签取第一个（本批只读无标签的那几个）。</summary>
public static class PrometheusProbe
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(2) };

    public const string PredTotal = "llamacpp:tokens_predicted_total";
    public const string PredSecondsTotal = "llamacpp:tokens_predicted_seconds_total";
    public const string PredGauge = "llamacpp:predicted_tokens_seconds";
    public const string PromptTotal = "llamacpp:prompt_tokens_total";
    public const string PromptSecondsTotal = "llamacpp:prompt_seconds_total";
    public const string PromptGauge = "llamacpp:prompt_tokens_seconds";
    public const string DraftTotal = "llamacpp:spec_decode_num_draft_tokens_total";
    public const string AcceptedTotal = "llamacpp:spec_decode_num_accepted_tokens_total";
    public const string KvTokens = "llamacpp:kv_cache_tokens";

    public const string BasaltPredTotal = "basalt_generation_tokens_total";
    public const string BasaltPredSecondsTotal = "basalt_decode_seconds_total";
    public const string BasaltPredGauge = "basalt_decode_tokens_per_second";
    public const string BasaltPromptTotal = "basalt_prompt_tokens_total";
    public const string BasaltPromptSecondsTotal = "basalt_prompt_seconds_total";
    public const string BasaltPromptGauge = "basalt_prefill_tokens_per_second";
    public const string BasaltDraftTotal = "basalt_draft_tokens_total";
    public const string BasaltAcceptedTotal = "basalt_draft_tokens_accepted_total";
    public const string BasaltKvTokens = "basalt_kv_cache_used_tokens";

    /// <summary>一段抓取窗口的差分。<c>-1</c> = 这一项没有可用差分（计数没动或缺该指标）。</summary>
    public readonly record struct Delta(
        double PredTokS, double PromptTokS, double WindowSec,
        double PredGauge, double PromptGauge, double KvTokens,
        double DraftTokens, double AcceptedTokens)
    {
        public static readonly Delta None = new(-1, -1, 0, -1, -1, -1, 0, 0);
    }

    /// <summary>解析 Prometheus 文本：跳过 <c>#</c> 注释/空行，去掉 <c>{labels}</c> 后取末位数值。</summary>
    public static Dictionary<string, double> Parse(string text)
    {
        var values = new Dictionary<string, double>(StringComparer.Ordinal);
        ParseInto(text, values);
        return values;
    }

    /// <summary>与 <see cref="Parse(string)"/> 同语义，但按 <see cref="ReadOnlySpan{T}"/> 单遍扫描写入调用方字典：
    /// 不切整段、不建行字符串。重复 name 先到先得；调用方字典的 comparer 决定同名判定。</summary>
    public static void ParseInto(string text, Dictionary<string, double> values)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(values);
        var remaining = text.AsSpan();
        while (!remaining.IsEmpty)
        {
            var newline = remaining.IndexOf('\n');
            ReadOnlySpan<char> raw;
            if (newline < 0)
            {
                raw = remaining;
                remaining = default;
            }
            else
            {
                raw = remaining[..newline];
                remaining = remaining[(newline + 1)..];
            }

            var line = raw.Trim();
            if (line.IsEmpty || line[0] == '#') continue;

            ReadOnlySpan<char> name;
            ReadOnlySpan<char> rest;
            var brace = line.IndexOf('{');
            var close = line.LastIndexOf('}');
            if (brace >= 0 && close > brace)
            {
                name = line[..brace].Trim();
                rest = line[(close + 1)..].Trim();
            }
            else
            {
                var sp = line.LastIndexOf(' ');
                if (sp <= 0) continue;
                name = line[..sp].Trim();
                rest = line[(sp + 1)..].Trim();
            }

            var valueToken = rest;
            var space = valueToken.IndexOf(' ');
            if (space >= 0) valueToken = valueToken[..space];
            if (name.IsEmpty) continue;
            if (!double.TryParse(valueToken, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) continue;
            if (double.IsNaN(v) || double.IsInfinity(v)) continue;
            values.TryAdd(name.ToString(), v);
        }
    }

    /// <summary>抓一帧；不可达/未开启返回 null 并写明原因（调用方只记日志，不当失败）。</summary>
    public static Dictionary<string, double>? TryRead(EngineEndpoint endpoint, string? apiKey, out string error)
    {
        error = "";
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, endpoint.MetricsUri);
            // Basalt 按 Accept 协商：text/plain → Prometheus 文本；不声明时默认返回 JSON。
            req.Headers.Accept.ParseAdd("text/plain");
            if (!string.IsNullOrWhiteSpace(apiKey))
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + apiKey);
            using var resp = Http.Send(req);
            if (!resp.IsSuccessStatusCode)
            {
                error = "HTTP " + (int)resp.StatusCode;
                return null;
            }
            var text = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            if (text.Length == 0)
            {
                error = "空响应";
                return null;
            }
            if (text.IndexOf("llamacpp:", StringComparison.Ordinal) < 0 &&
                text.IndexOf("basalt_", StringComparison.Ordinal) < 0)
            {
                error = "不是可识别的 Prometheus 文本（llama.cpp 需启动参数带 --metrics；Basalt 需 Accept: text/plain）";
                return null;
            }
            return Parse(text);
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return null;
        }
    }

    /// <summary>前后两帧做差分。计数没动（<c>null</c>）表示这段窗口引擎侧没记录到请求。</summary>
    public static Delta? Diff(Dictionary<string, double> before, Dictionary<string, double> after)
    {
        var basalt = HasBasalt(after) || HasBasalt(before);
        var predTotal = basalt ? BasaltPredTotal : PredTotal;
        var predSec = basalt ? BasaltPredSecondsTotal : PredSecondsTotal;
        var predGauge = basalt ? BasaltPredGauge : PredGauge;
        var promptTotal = basalt ? BasaltPromptTotal : PromptTotal;
        var promptSec = basalt ? BasaltPromptSecondsTotal : PromptSecondsTotal;
        var promptGauge = basalt ? BasaltPromptGauge : PromptGauge;
        var draftTotal = basalt ? BasaltDraftTotal : DraftTotal;
        var acceptedTotal = basalt ? BasaltAcceptedTotal : AcceptedTotal;
        var kvTokens = basalt ? BasaltKvTokens : KvTokens;
        var dPred = Get(after, predTotal) - Get(before, predTotal);
        var dPredSec = Get(after, predSec) - Get(before, predSec);
        var dPrompt = Get(after, promptTotal) - Get(before, promptTotal);
        var dPromptSec = Get(after, promptSec) - Get(before, promptSec);
        if (dPred <= 0 && dPrompt <= 0) return null;
        return new Delta(
            PredTokS: dPred > 0 && dPredSec > 0 ? dPred / dPredSec : -1,
            PromptTokS: dPrompt > 0 && dPromptSec > 0 ? dPrompt / dPromptSec : -1,
            WindowSec: dPredSec + dPromptSec,
            PredGauge: Get(after, predGauge, -1),
            PromptGauge: Get(after, promptGauge, -1),
            KvTokens: Get(after, kvTokens, -1),
            DraftTokens: Math.Max(0, Get(after, draftTotal) - Get(before, draftTotal)),
            AcceptedTokens: Math.Max(0, Get(after, acceptedTotal) - Get(before, acceptedTotal)));
    }

    private static bool HasBasalt(IReadOnlyDictionary<string, double> values) =>
        values.ContainsKey(BasaltPredTotal) || values.ContainsKey(BasaltPromptTotal) ||
        values.ContainsKey(BasaltPredGauge);

    private static double Get(IReadOnlyDictionary<string, double> values, string name, double fallback = 0) =>
        values.TryGetValue(name, out var v) ? v : fallback;

    internal static void RunSelfTest()
    {
        const string text = "# HELP llamacpp:prompt_tokens_total x\n" +
                            "llamacpp:prompt_tokens_total 120\n" +
                            "llamacpp:tokens_predicted_total 500\n" +
                            "llamacpp:tokens_predicted_seconds_total 10\n" +
                            "llamacpp:predicted_tokens_seconds 50\n" +
                            "llamacpp:kv_cache_tokens{slot=\"0\"} 1024\n" +
                            "llamacpp:spec_decode_num_draft_tokens_total 40\n" +
                            "llamacpp:spec_decode_num_accepted_tokens_total 30\n" +
                            "garbage line\n\n";
        var parsed = Parse(text);
        Check(parsed.Count == 7, "prometheus parse keeps 7 samples");
        Check(parsed[KvTokens] == 1024, "prometheus parse strips labels");

        var after = new Dictionary<string, double>(parsed)
        {
            [PredTotal] = 600,
            [PredSecondsTotal] = 12,
            [PromptTotal] = 220,
            [PromptSecondsTotal] = 2,
            [DraftTotal] = 60,
            [AcceptedTotal] = 45,
        };
        var d = Diff(parsed, after);
        Check(d is not null, "prometheus diff available when counters move");
        Check(Math.Abs(d!.Value.PredTokS - 50) < 1e-9, "prometheus decode rate = tokens / engine seconds");
        Check(Math.Abs(d.Value.PromptTokS - 50) < 1e-9, "prometheus prefill rate = tokens / engine seconds");
        Check(d.Value.DraftTokens == 20 && d.Value.AcceptedTokens == 15, "prometheus spec decode diffs");
        Check(Diff(parsed, parsed) is null, "prometheus diff is null when counters stand still");
        Check(Parse("") .Count == 0, "prometheus parse tolerates empty body");

        const string basaltText =
            "# HELP basalt_prompt_tokens_total x\n" +
            "basalt_prompt_tokens_total 1000\n" +
            "basalt_prompt_seconds_total 10\n" +
            "basalt_generation_tokens_total 2000\n" +
            "basalt_decode_seconds_total 10\n" +
            "basalt_decode_tokens_per_second 80\n" +
            "basalt_prefill_tokens_per_second 600\n" +
            "basalt_kv_cache_used_tokens 1024\n" +
            "basalt_draft_tokens_total 100\n" +
            "basalt_draft_tokens_accepted_total 50\n";
        var bBefore = Parse(basaltText);
        var bAfter = new Dictionary<string, double>(bBefore)
        {
            [BasaltPredTotal] = 2128,
            [BasaltPredSecondsTotal] = 11.6,
            [BasaltPromptTotal] = 2149,
            [BasaltPromptSecondsTotal] = 12,
            [BasaltDraftTotal] = 116,
            [BasaltAcceptedTotal] = 58,
            [BasaltKvTokens] = 2048,
        };
        var bd = Diff(bBefore, bAfter);
        Check(bd is not null, "basalt prometheus diff available when counters move");
        Check(Math.Abs(bd!.Value.PredTokS - 80) < 1e-9, "basalt decode rate = tokens / engine seconds");
        Check(Math.Abs(bd.Value.PromptTokS - 574.5) < 1e-9, "basalt prefill rate = tokens / engine seconds");
        Check(Math.Abs(bd.Value.WindowSec - 3.6) < 1e-9, "basalt diff window seconds");
        Check(bd.Value.DraftTokens == 16 && bd.Value.AcceptedTokens == 8, "basalt spec decode diffs");
        Check(bd.Value.KvTokens == 2048, "basalt kv gauge");

        const string edgeText =
            "# comment\r\n" +
            "\r\n" +
            "labeled_metric{slot=\"0\"} 7.5\r\n" +
            "labeled_metric{slot=\"1\"} 8.5\r\n" +
            "plain_metric 2\r\n" +
            "plain_metric 999\r\n" +
            "nan_metric NaN\r\n" +
            "multi_token{a=\"b\"} 5 6\r\n";
        var into = new Dictionary<string, double>(StringComparer.Ordinal);
        ParseInto(edgeText, into);
        Check(into.Count == 3, "prometheus parseinto skips comments, blanks and NaN");
        Check(into["labeled_metric"] == 7.5, "prometheus parseinto strips labels and keeps first duplicate");
        Check(into["plain_metric"] == 2, "prometheus parseinto keeps first duplicate with no labels");
        Check(into["multi_token"] == 5, "prometheus parseinto takes first token after labels");
        Check(!into.ContainsKey("nan_metric"), "prometheus parseinto rejects NaN");
        var legacy = Parse(edgeText);
        var agree = legacy.Count == into.Count;
        foreach (var kv in into) agree &= legacy.TryGetValue(kv.Key, out var value) && value == kv.Value;
        Check(agree, "prometheus parseinto matches parse");
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("PrometheusProbe selftest failed: " + name);
    }
}
