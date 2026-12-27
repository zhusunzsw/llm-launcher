using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace LlmLauncher.Core;

public enum BenchLevel { Fast, Standard, Full }

/// <summary>一次测速的全部选项（BenchForm 收集）。</summary>
public sealed class BenchOptions
{
    public BenchLevel Level { get; set; } = BenchLevel.Fast;
    public int Rounds { get; set; } = 3;                      // 正式轮数（预热 1 轮自动丢弃）
    public List<BenchCorpus> Corpora { get; } = new();        // 标准测起：三语料对照
    public List<int> LadderTokens { get; } = new();           // 长度阶梯（数数字）
    public bool ShortOut { get; set; } = true;                // 出 128 短出场景（TTFT 占比）
    public List<int> Concurrency { get; } = new();            // 全面测起：并发路数
    public bool ReuseTest { get; set; } = true;               // 全面测：第二轮复用
    public bool PagingTest { get; set; } = true;              // 全面测：超窗换页
    public string CustomPrompt { get; set; } = "";            // config「测速.prompt」非空时的自定义语料
    public int MaxTokens { get; set; } = 1000;                // 长出
    public int TimeoutSeconds { get; set; } = 300;
    public string ReasoningEffort { get; set; } = "none";
    public bool SendStreamOptions { get; set; }               // llama.cpp → true（流末 usage）
    public int KvPoolTokens { get; set; } = 16384;            // capacity 行解析结果，找不到用默认
    public string EngineDisplay { get; set; } = "";
    public string ModelDisplay { get; set; } = "";
    public string RequestModel { get; set; } = "";
    public string ParameterTier { get; set; } = "";
    public string HistoryFingerprint { get; set; } = "";
    /// <summary>引擎启动后首跑 = 冷。只落 CSV「冷/热」列，不参与运行指纹（进指纹会把趋势碎片化）。</summary>
    public bool ColdRun { get; set; }
    public string AppRoot { get; set; } = "";                 // bench-history.csv 落点
    /// <summary>历史 CSV 只保留最近多少次运行（0 = 不裁）。来自 config.json「测速.HistoryRuns」。</summary>
    public int HistoryRuns { get; set; }
    /// <summary>BO-04 长稳/热衰减（opt-in；不进默认三档，L3 文案不变）。</summary>
    public bool LongRun { get; set; }
    /// <summary>长稳时长（分钟，1..30）；场景硬上限 = 时长 + 120s。</summary>
    public int LongRunMinutes { get; set; } = 5;
    /// <summary>温度/功耗探针：由宿主接监控窗的快照（监控窗未开 = null，结果里注明未采）。
    /// Bench 不自己 new LHM（Computer 归 SystemSampler 独占，见 AGENTS 坑 6）。</summary>
    public Func<(double? CpuTempC, double? GpuTempC, double? GpuPowerW)?>? SensorProbe { get; set; }
    /// <summary>BO-02a 题集（opt-in 加挂；不进三级默认矩阵）。由宿主加载后传入，运行指纹用它的 id + 内容短哈希。</summary>
    public bool UseSuite { get; set; }
    public BenchSuite? Suite { get; set; }
}

/// <summary>一个场景的聚合结果。</summary>
public sealed class BenchScenarioResult
{
    public string Name { get; set; } = "";
    public string Corpus { get; set; } = "";
    public int PromptTokens { get; set; }            // 实际题面（中位轮）
    public int OutTokens { get; set; }
    public int Concurrency { get; set; } = 1;
    public int Rounds { get; set; }                  // 有效轮数
    public double TtftMed { get; set; } = -1;
    public double PrefillMed { get; set; } = -1;
    public double DecodeMed { get; set; } = -1;
    public double DecodeBest { get; set; } = -1;
    public double DecodeP95 { get; set; } = -1;
    public string SpecAccepted { get; set; } = "";
    public double CachePct { get; set; } = -1;
    public string Source { get; set; } = "";
    public string HistoryFingerprint { get; set; } = "";
    public string Notes { get; set; } = "";          // 警告与专项读数汇总
    public bool Failed { get; set; }
    /// <summary>服务级失败（连接被拒 / 401 / 404）：换场景重试也一样，编排层终止剩余场景。</summary>
    public bool Fatal { get; set; }
    public bool Cancelled { get; set; }
    public string Error { get; set; } = "";
    public IReadOnlyList<(double AtTok, double TokS)> Curve { get; set; }
        = Array.Empty<(double, double)>();
    public int SelectLines { get; set; } = -1;       // 换页场景：kvmem SELECT 行数（-1 = 未统计）
    /// <summary>实际完成 token 中位（区别于 OutTokens 上限；早停时会远小于上限）。</summary>
    public int CompletionMed { get; set; } = -1;
    /// <summary>BO-01：decode 均值与样本标准差（跑满轮；样本 <2 时 std 为 -1）。</summary>
    public double DecodeMean { get; set; } = -1;
    public double DecodeStd { get; set; } = -1;
    /// <summary>「冷」= 引擎启动后首跑；趋势读取默认滤掉冷行。</summary>
    public string ColdStart { get; set; } = "";
    /// <summary>ITL / TPOT / E2E 中位（跑满轮，ms）。ITL = 内容 chunk 间隔，TPOT = 每输出 token 均摊，E2E = 整轮墙钟。</summary>
    public double ItlP50Med { get; set; } = -1;
    public double ItlP95Med { get; set; } = -1;
    public double TpotMed { get; set; } = -1;
    public double E2eMed { get; set; } = -1;
    /// <summary>可读参数矩阵快照（12 位指纹不可反读，跨行对比靠它）。</summary>
    public string MatrixSnapshot { get; set; } = "";
    /// <summary>落 CSV 时写回该行的运行时间戳（BO-05 跨行对比要按时间找上一次运行）。</summary>
    public string Stamp { get; internal set; } = "";
}

/// <summary>基准矩阵编排：预热 + 多轮统计（中位/最优/p95）+ 三语料 + 长度阶梯 + 并发 +
/// 复用/换页专项 + bench-history.csv 追加。
/// Run() 阻塞（约定后台线程调用），进度经事件回报，事件在 Run 线程触发。</summary>
public sealed class BenchmarkRunner
{
    private readonly BenchmarkService _svc;
    private readonly EngineEndpoint _endpoint;
    private readonly string _model;
    private readonly string? _apiKey;                    // 启动参数里的 --api-key；空 = 不发 Authorization
    private readonly int _seed = Random.Shared.Next();   // 随机数语料的种子（本次运行内可复现）

    private readonly CancellationTokenSource _cts = new();
    private BenchOptions _opt = new();

    public event Action<string>? LogLine;
    public event Action<BenchScenarioResult>? ScenarioDone;
    public event Action<IReadOnlyList<BenchScenarioResult>>? AllDone;

    public BenchmarkRunner(BenchmarkService svc, EngineEndpoint endpoint, string model, string? apiKey = null)
    {
        _svc = svc; _endpoint = endpoint; _model = model; _apiKey = apiKey;
    }

    public void Stop() => _cts.Cancel();
    public CancellationToken CancelToken => _cts.Token;

    /// <summary>仅由 Run 收尾调用；此时结果集合已稳定，正常结束和取消都只写入一次。</summary>
    private void WriteHistory(IReadOnlyList<BenchScenarioResult> results)
    {
        // 不盲目重试：追加中途失败可能已写入部分行，再试一次会把整批重复追加进 CSV。
        if (!AppendHistoryCsv(results)) Log("[历史] 写入失败（不重试，避免部分写入后重复追加）");
    }

    /// <summary>场景总数（<see cref="Run"/> 开始后才有值；0 = 还没开跑）。
    /// L3 全面测跑半小时以上，UI 需要「第 N/M 个」才说得清还剩多久 —— 原先只打一行日志、算式在 runner 内部。</summary>
    public int ScenarioTotal { get; private set; }

    /// <summary>已完成场景数（含失败/取消，成功与否则由 UI 分列）。</summary>
    public int ScenarioDoneCount { get; private set; }

    // ================= 场景编排 =================

    private sealed class Scenario
    {
        public string Name = "";
        public BenchCorpus Corpus;
        public int TargetPromptTokens;
        public int OutTokens;
        public int Concurrency = 1;
        public bool Paging;
        public bool Reuse;
        public bool LongRun;
        public BenchSuiteItem? Item;          // 非空 = 题集里的这一题
    }

    private bool _suiteWarmed;
    private bool _metricsOn;
    private bool _metricsRetryLogged;

    public void Run(BenchOptions opt)
    {
        _opt = opt;
        _suiteWarmed = false;
        _metricsOn = false;
        _metricsRetryLogged = false;
        if (PrometheusProbe.TryRead(_endpoint, _apiKey, out var metricsError) != null)
        {
            _metricsOn = true;
            Log("引擎侧 /metrics：可读（第④读数源，只记备注，不覆盖 req#/timings/估算 的优先级）");
        }
        else
        {
            // 模型加载期 /metrics 可能返回 503；warmup 完成后再补抓一次，不把暂态当永久不可读。
            Log($"引擎侧 /metrics 暂不可读（{metricsError}）：warmup 后重试");
        }
        if (opt.UseSuite)
            Log(opt.Suite == null ? "⚠ 题集已勾选但未加载，跳过题集场景" : "题集：" + opt.Suite.Note);
        var swAll = Stopwatch.StartNew();
        var scenarios = BuildScenarios(opt);
        ScenarioTotal     = scenarios.Count;
        ScenarioDoneCount = 0;
        Log($"基准矩阵：{scenarios.Count} 个场景 × 预热 1 轮丢弃 + 正式 {opt.Rounds} 轮 · "
          + $"KV 池 {opt.KvPoolTokens:N0} tok · 语料种子 {_seed}");

        var results = new List<BenchScenarioResult>();
        try
        {
            foreach (var sc in scenarios)
            {
                if (_cts.IsCancellationRequested) { Log("[取消] 收到停止请求，结束后续场景"); break; }
                BenchScenarioResult r;
                try { r = sc.Reuse ? RunReuseTest() : sc.LongRun ? RunLongRun(sc) : RunScenario(sc); }
                catch (Exception ex) { r = Failed(sc.Name, ex.Message); }
                results.Add(r);
                ScenarioDoneCount = results.Count;
                ScenarioDone?.Invoke(r);
                if (r.Fatal)
                {
                    Log("[终止] 服务连接/鉴权失败，剩余场景不再执行（避免再写一排同样的失败行）");
                    break;
                }
            }
        }
        finally
        {
            WriteHistory(results);
            Log($"全部结束：{results.Count} 个场景 · 总用时 {swAll.Elapsed.TotalMinutes:N1} 分钟");
            AllDone?.Invoke(results);
        }
    }

    private List<Scenario> BuildScenarios(BenchOptions o)
    {
        var list = new List<Scenario>();
        if (o.Level == BenchLevel.Fast)
        {
            list.Add(new Scenario { Name = "数数字 pp≈1100 出" + o.MaxTokens, Corpus = BenchCorpus.Counting, TargetPromptTokens = 1133, OutTokens = o.MaxTokens });
            if (!string.IsNullOrWhiteSpace(o.CustomPrompt))
                list.Add(new Scenario { Name = "自定义语料 出" + o.MaxTokens, Corpus = BenchCorpus.Custom, OutTokens = o.MaxTokens });
            return list;
        }

        // 标准测起：三语料对照（1k 题面）
        foreach (var c in o.Corpora)
            list.Add(new Scenario
            {
                Name = $"{CorpusGen.Display(c)} pp≈{(c == BenchCorpus.Prose ? "100" : "1100")} 出{o.MaxTokens}",
                Corpus = c,
                TargetPromptTokens = c == BenchCorpus.Prose ? 100 : 1133,
                OutTokens = o.MaxTokens,
            });
        if (!string.IsNullOrWhiteSpace(o.CustomPrompt) && o.Corpora.Contains(BenchCorpus.Custom))
            list.Add(new Scenario { Name = "自定义语料 出" + o.MaxTokens, Corpus = BenchCorpus.Custom, OutTokens = o.MaxTokens });

        // 长度阶梯（数数字；1k 已由语料行覆盖，阶梯从 128 起勾）
        foreach (var len in o.LadderTokens)
            list.Add(new Scenario { Name = $"数数字 pp≈{len} 出{o.MaxTokens}", Corpus = BenchCorpus.Counting, TargetPromptTokens = len, OutTokens = o.MaxTokens });

        if (o.ShortOut)
            list.Add(new Scenario { Name = "数数字 pp≈1100 出128（短出）", Corpus = BenchCorpus.Counting, TargetPromptTokens = 1133, OutTokens = 128 });

        if (o.Level == BenchLevel.Full)
        {
            foreach (var cc in o.Concurrency)
                list.Add(new Scenario { Name = $"数数字 pp≈1100 ×{cc}路 出256", Corpus = BenchCorpus.Counting, TargetPromptTokens = 1133, OutTokens = 256, Concurrency = cc });
            if (o.PagingTest)
                foreach (var m in new[] { 1.25, 2.5, 5.0 })
                {
                    var target = (int)(o.KvPoolTokens * m);
                    list.Add(new Scenario { Name = $"超窗×{m:N1} 数数字 pp≈{target} 出256", Corpus = BenchCorpus.Counting, TargetPromptTokens = target, OutTokens = 256, Paging = true });
                }
            if (o.ReuseTest)
                list.Add(new Scenario { Name = "复用测试 随机四位数 出64", Corpus = BenchCorpus.RandomDigits, Reuse = true });
        }
        // 长稳/热衰减（opt-in；快测没有这一段，三档默认文案不变）
        if (o.LongRun && o.Level != BenchLevel.Fast)
            list.Add(new Scenario
            {
                Name = $"长稳 {Math.Clamp(o.LongRunMinutes, 1, 30)} 分钟 数数字 pp≈1100 出256",
                Corpus = BenchCorpus.Counting, TargetPromptTokens = 1133, OutTokens = 256, LongRun = true,
            });

        // 题集（opt-in 加挂；不进默认三档，场景名带 suite 标识；数数字/随机四位数语料保留）
        if (o.UseSuite && o.Suite != null)
            foreach (var item in o.Suite.Items)
                for (var k = 0; k < item.Repeat; k++)
                    list.Add(new Scenario
                    {
                        Name = $"题集 {item.Id} 出{item.MaxOutputTokens}" + (item.Repeat > 1 ? $" #{k + 1}" : ""),
                        Corpus = BenchCorpus.Suite, Item = item, OutTokens = item.MaxOutputTokens,
                    });

        return list;
    }

    // ================= 单场景执行 =================

    /// <summary>warmup 后补抓 /metrics：加载期 503 只算暂不可读，加载完成后仍可进入第④读数源。</summary>
    private Dictionary<string, double>? ReadMetricsBeforeRound()
    {
        var before = PrometheusProbe.TryRead(_endpoint, _apiKey, out var error);
        if (before != null)
        {
            if (!_metricsOn)
            {
                _metricsOn = true;
                Log("引擎侧 /metrics：可读（warmup 后；第④读数源，只记备注，不覆盖 req#/timings/估算 的优先级）");
            }
            return before;
        }
        if (!_metricsOn && !_metricsRetryLogged)
        {
            _metricsRetryLogged = true;
            Log($"引擎侧 /metrics 仍不可读（{error}）：本次基准不采第④读数源");
        }
        return null;
    }

    private BenchScenarioResult RunScenario(Scenario sc)
    {
        Log($"—— {sc.Name} ——");
        var selectWatermark = sc.Paging ? _svc.CurrentSeq() : 0;

        // 预热 1 轮丢弃（JIT/显存分配/GPU 升频；并发场景也先发单条预热再进并发轮）。
        // 套题只在第一题前预热一次（单遍 + 整体预热，否则耗时 ×(N+1)）。
        if (!(sc.Item != null && _suiteWarmed))
        {
            var warm = Request(sc, sc.OutTokens);
            if (warm.Cancelled) return Cancelled(sc);
            if (!warm.Ok)
            {
                var failed = Failed(sc.Name, "预热轮失败：" + warm.Error);
                failed.Notes = warm.Error;             // 备注列 / 历史 CSV 里必须看得到真实原因
                failed.Fatal = warm.Fatal;
                return failed;
            }
            Log($"  预热轮（丢弃）: decode {warm.DecodeTokS:N1} tok/s（{warm.Source}）");
            if (sc.Item != null) _suiteWarmed = true;
        }

        // warmup 已经完成模型加载；此时再抓 /metrics，加载期 503 不会把整次基准永久记为不可读。
        var metricsBefore = ReadMetricsBeforeRound();

        var rounds = new List<SingleBenchResult>();
        var errors = new List<string>();
        var fatal = false;
        var interrupted = false;
        var roundTotal = sc.Item != null ? 1 : _opt.Rounds;   // 套题单遍（计划口径）
        for (var r = 1; r <= roundTotal; r++)
        {
            if (_cts.IsCancellationRequested) { interrupted = true; break; }
            if (sc.Concurrency == 1)
            {
                var res = Request(sc, sc.OutTokens);
                if (res.Cancelled) { interrupted = true; break; }
                if (!res.Ok)
                {
                    errors.Add(res.Error);
                    Log($"  第{r}轮失败：{res.Error}");
                    if (res.Fatal) { fatal = true; break; }
                    continue;
                }
                rounds.Add(res);
                Log($"  第{r}轮: TTFT {res.TtftMs:N0}ms · prefill {res.PrefillTokS:N0} · decode {res.DecodeTokS:N1} tok/s（{res.Source}）");
            }
            else
            {
                var agg = RunConcurrentRound(sc, r);
                if (agg == null) { interrupted = true; break; }
                if (agg.Error.Length > 0)
                {
                    errors.Add(agg.Error);
                    if (agg.Fatal) { fatal = true; break; }
                    continue;
                }
                rounds.Add(agg);
                Log($"  第{r}轮: {sc.Concurrency} 路合计 decode {agg.DecodeTokS:N1} tok/s · 单路中位 {agg.PrefillTokS:N1}（墙钟 {agg.TotalMs / 1000:N1}s）");
            }
        }

        if (interrupted) return Cancelled(sc);
        if (rounds.Count == 0)
        {
            var failed = errors.Count > 0
                ? Failed(sc.Name, string.Join("；", errors.Take(3)))
                : Cancelled(sc);
            failed.Fatal = fatal;
            return failed;
        }

        // decode 只对「跑满」的轮有意义：提前停止的轮 decode 未进入稳态，几个 token 的
        // 瞬时速度是噪声。TTFT/prefill 不受早停影响，仍用全部轮。
        var fullRounds = rounds.Where(x => x.RanFull).ToList();
        var decodeSrc = fullRounds.Count > 0 ? fullRounds : rounds;
        var decodeValid = fullRounds.Count > 0;

        var result = new BenchScenarioResult
        {
            Name = sc.Name,
            Corpus = CorpusGen.Display(sc.Corpus),
            OutTokens = sc.OutTokens,
            CompletionMed = (int)Median(rounds.Select(x => (double)x.CompletionTokens).ToList()),
            Concurrency = sc.Concurrency,
            Rounds = rounds.Count,
            PromptTokens = (int)Median(rounds.Select(x => (double)x.PromptTokens).ToList()),
            TtftMed = Median(rounds.Select(x => x.TtftMs).ToList()),
            PrefillMed = Median(rounds.Select(x => x.PrefillTokS).ToList()),
            DecodeMed = decodeValid ? Median(fullRounds.Select(x => x.DecodeTokS).ToList()) : -1,
            DecodeBest = decodeValid ? fullRounds.Max(x => x.DecodeTokS) : -1,
            DecodeP95 = decodeValid ? P95(fullRounds.Select(x => x.DecodeTokS).ToList()) : -1,
            DecodeMean = decodeValid ? fullRounds.Average(x => x.DecodeTokS) : -1,
            DecodeStd = Std(fullRounds.Select(x => x.DecodeTokS).ToList()),
            ItlP50Med = decodeValid ? Median(fullRounds.Select(x => x.ItlP50Ms).ToList()) : -1,
            ItlP95Med = decodeValid ? Median(fullRounds.Select(x => x.ItlP95Ms).ToList()) : -1,
            TpotMed = decodeValid ? Median(fullRounds.Select(x => x.TpotMs).ToList()) : -1,
            E2eMed = decodeValid ? Median(fullRounds.Select(x => x.TotalMs).ToList()) : -1,
            ColdStart = _opt.ColdRun ? "冷" : "热",
            MatrixSnapshot = MatrixSnapshot(sc),
            SpecAccepted = PickMedianRound(decodeSrc).SpecAccepted,
            CachePct = PickMedianRound(decodeSrc).CachePct,
            Source = PickMedianRound(decodeSrc).Source,
            Curve = PickMedianRound(decodeSrc).Curve,
            SelectLines = sc.Paging ? _svc.CountSelectLines(selectWatermark) : -1,
            HistoryFingerprint = _opt.HistoryFingerprint,
        };

        var notes = new List<string>();
        if (sc.Concurrency > 1)
        {
            notes.Add("decode = 多路合计吞吐；prefill 列显示单路中位（粗估）；req# 行不可用（多请求穿插），读数走响应/估算");
            notes.Add("受引擎 --max-concurrency 限制时表现为串行排队（合计≈单路）");
        }
        if (!decodeValid)
        {
            var medRound = PickMedianRound(rounds);
            notes.Add($"⚠ decode 读数无效：{rounds.Count} 轮全部提前停止（实际输出 {rounds.Min(x => x.CompletionTokens)}/{sc.OutTokens}"
                + (medRound.FinishReason.Length > 0 ? $"，finish={medRound.FinishReason}" : "")
                + "）——多见于模型把语料理解成一问一答（输出几个 token 就 EOS）；TTFT/prefill 仍有效");
        }
        else if (fullRounds.Count < rounds.Count)
        {
            notes.Add($"⚠ 丢弃 {rounds.Count - fullRounds.Count} 个未跑满轮（decode 只统计跑满轮；TTFT/prefill 用全部轮）");
        }
        if (decodeValid && fullRounds.Any(x => x.CompletionTokens < sc.OutTokens))
            notes.Add($"⚠ 跑满轮实际输出 {fullRounds.Min(x => x.CompletionTokens)}/{sc.OutTokens}，decode 读数仅供参考");
        if (rounds.Any(x => x.CachePct >= 5))
            notes.Add("⚠ 前缀缓存命中 ≥5%（prefill 非冷启动）");
        if (sc.Paging)
            notes.Add(result.SelectLines > 0
                ? $"kvmem SELECT 行 {result.SelectLines}（超窗换页在跑）"
                : "0 条 SELECT 行（题面可能未超窗，或引擎非 kvmem 系列）");
        if (metricsBefore != null)
        {
            var metricsAfter = PrometheusProbe.TryRead(_endpoint, _apiKey, out _);
            if (metricsAfter != null && PrometheusProbe.Diff(metricsBefore, metricsAfter) is { } metricsDelta)
                notes.Add(DescribeMetrics(metricsDelta));
        }
        result.Notes = string.Join("；", notes);
        return result;
    }

    /// <summary>第④读数源的可读摘要（只进备注；对不上时如实写引擎自报值，不替换既有列）。</summary>
    private static string DescribeMetrics(PrometheusProbe.Delta m)
    {
        var sb = new StringBuilder("引擎侧 /metrics 差分");
        if (m.PredTokS >= 0) sb.Append($"：decode {m.PredTokS:N1} tok/s" + (m.PredGauge >= 0 ? $"（引擎自报 {m.PredGauge:N1}）" : ""));
        if (m.PromptTokS >= 0) sb.Append($" · prefill {m.PromptTokS:N1} tok/s" + (m.PromptGauge >= 0 ? $"（引擎自报 {m.PromptGauge:N1}）" : ""));
        if (m.WindowSec > 0) sb.Append($" · 引擎计秒 {m.WindowSec:N1}s");
        if (m.DraftTokens > 0) sb.Append($" · 投机接受 {m.AcceptedTokens / m.DraftTokens * 100:N1}%（{m.AcceptedTokens:N0}/{m.DraftTokens:N0}）");
        return sb.ToString();
    }

    private SingleBenchResult Request(Scenario sc, int outTokens, JsonArray? messages = null, bool useEngineLine = true,
                                      int? timeoutSeconds = null) =>
        _svc.RunOnce(new BenchRequest
        {
            Endpoint = _endpoint,
            Model = _model,
            ApiKey = _apiKey,
            Prompt = messages == null ? BuildPrompt(sc) : "",
            Messages = messages,
            MaxTokens = outTokens,
            TimeoutSeconds = timeoutSeconds ?? _opt.TimeoutSeconds,
            ReasoningEffort = _opt.ReasoningEffort,
            SendStreamOptions = _opt.SendStreamOptions,
            UseEngineLine = useEngineLine,
            Cancel = _cts.Token,
        });

    private string BuildPrompt(Scenario sc) => sc.Corpus switch
    {
        BenchCorpus.Counting    => CorpusGen.Counting(sc.TargetPromptTokens),
        BenchCorpus.RandomDigits => CorpusGen.RandomFourList(sc.TargetPromptTokens, _seed).Prompt,
        BenchCorpus.Prose       => CorpusGen.ProsePrompt,
        BenchCorpus.Suite       => sc.Item?.Prompt ?? string.Empty,
        _                       => _opt.CustomPrompt,
    };

    /// <summary>并发一轮：N 条请求同时发，测合计吞吐。req# 行对不上号 → 客户端/响应口径。</summary>
    private SingleBenchResult? RunConcurrentRound(Scenario sc, int roundNo)
    {
        var n = sc.Concurrency;
        var sw = Stopwatch.StartNew();
        var tasks = new List<Task<SingleBenchResult>>();
        for (var i = 0; i < n; i++)
            tasks.Add(Task.Run(() => Request(sc, sc.OutTokens, useEngineLine: false)));
        return CompleteConcurrentRound(sc, tasks, sw);
    }

    private SingleBenchResult? CompleteConcurrentRound(Scenario sc, IReadOnlyList<Task<SingleBenchResult>> tasks, Stopwatch sw)
    {
        try { Task.WaitAll(tasks.ToArray()); }
        catch (AggregateException) { /* 单任务异常已收进 result.Error */ }
        sw.Stop();
        // 请求已完成后到达的停止信号不改变结果；只有本轮确有请求被取消才中止场景。
        var results = tasks.Select(t => t.Result).ToList();
        if (results.Any(r => r.Cancelled)) return null;

        var ok = results.Where(r => r.Ok).ToList();
        if (ok.Count == 0)
        {
            var first = results[0];
            return new SingleBenchResult { Ok = false, Error = first.Error, Fatal = first.Fatal };
        }

        var singleMed = Median(ok.Select(x => x.DecodeTokS).ToList());     // 借 PrefillTokS 位传单路中位
        var totalTok = ok.Sum(x => x.CompletionTokens);
        var ttftMax = ok.Max(x => x.TtftMs);
        return new SingleBenchResult
        {
            Ok = true,
            TtftMs = ttftMax,
            TotalMs = sw.Elapsed.TotalMilliseconds,
            PromptTokens = (int)Median(ok.Select(x => (double)x.PromptTokens).ToList()),
            CompletionTokens = totalTok,
            MaxTokens = sc.OutTokens * ok.Count,
            AllRoutesFull = ok.Count == results.Count && ok.All(r => r.RanFull),
            PrefillTokS = singleMed,
            DecodeTokS = totalTok / sw.Elapsed.TotalSeconds,
            ItlP50Ms = Median(ok.Select(x => x.ItlP50Ms).Where(x => x >= 0).ToList()),
            ItlP95Ms = Median(ok.Select(x => x.ItlP95Ms).Where(x => x >= 0).ToList()),
            TpotMs = Median(ok.Select(x => x.TpotMs).Where(x => x >= 0).ToList()),
            Source = "并发合计",
        };
    }

    /// <summary>第二轮复用测试：长题面问一针，再同会话追问一针——看第二轮 TTFT 是否塌缩、cache% 是否 ≥90。
    /// 无预热（同题面预热会让第一轮就变缓存命中）；不加盐（两轮前缀必须逐字节一致才有意义）。</summary>
    private BenchScenarioResult RunReuseTest()
    {
        Log("—— 复用测试（host-backed 前缀复用判据）——");
        var target = Math.Max(_opt.KvPoolTokens * 2, 16384);
        var (prompt, nums) = CorpusGen.RandomFourList(target, _seed);
        var q1 = "问题：上述列表中第 7 个数字是多少？只回答这个数字。";
        var q2 = "追问：第 12 个数字是多少？只回答这个数字。";

        var msg1 = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = prompt + "\n" + q1 });
        var r1 = Request(new Scenario { Corpus = BenchCorpus.RandomDigits }, 64, msg1);
        if (r1.Cancelled) return Cancelled(new Scenario { Name = "复用测试" });
        if (!r1.Ok)
        {
            var failed = Failed("复用测试", "第一轮失败：" + r1.Error);
            failed.Fatal = r1.Fatal;
            return failed;
        }
        var a1 = r1.OutputText.Trim();
        var hit1 = a1.Contains(nums[6].ToString(), StringComparison.Ordinal);
        Log($"  第一轮（冷）: TTFT {r1.TtftMs:N0}ms · prefill {r1.PrefillTokS:N0} tok/s · 针答 {(hit1 ? "对" : "错")}（{BenchmarkService.Truncate(a1, 20)}）");

        var msg2 = new JsonArray(
            new JsonObject { ["role"] = "user", ["content"] = prompt + "\n" + q1 },
            new JsonObject { ["role"] = "assistant", ["content"] = a1 },
            new JsonObject { ["role"] = "user", ["content"] = q2 });
        var r2 = Request(new Scenario { Corpus = BenchCorpus.RandomDigits }, 64, msg2);
        if (r2.Cancelled) return Cancelled(new Scenario { Name = "复用测试" });
        if (!r2.Ok)
        {
            var failed = Failed("复用测试", "第二轮失败：" + r2.Error);
            failed.Fatal = r2.Fatal;
            return failed;
        }
        var hit2 = r2.OutputText.Trim().Contains(nums[11].ToString(), StringComparison.Ordinal);

        var reuseOk = r2.CachePct >= 90 && r2.TtftMs > 0 && r1.TtftMs > 0 && r2.TtftMs < r1.TtftMs * 0.5;
        Log($"  第二轮（复用）: TTFT {r2.TtftMs:N0}ms · cache {r2.CachePct:N1}% · 针答 {(hit2 ? "对" : "错")} ⇒ {(reuseOk ? "复用生效" : "复用未生效/不确定")}");

        var notes = new List<string>();
        if (!hit1 || !hit2) notes.Add("⚠ 有针答错：速度读数仍有效，但答案质量需关注（模型/量化层面问题）");
        if (r2.CachePct < 0) notes.Add("引擎没报 cache%（非 NInfer？），复用判定按 TTFT 塌缩近似");
        return new BenchScenarioResult
        {
            Name = $"复用测试 随机四位数 pp≈{target} 出64",
            Corpus = "随机四位数",
            PromptTokens = r1.PromptTokens,
            OutTokens = 64,
            CompletionMed = r2.CompletionTokens,
            Rounds = 1,
            TtftMed = r1.TtftMs,
            PrefillMed = r1.PrefillTokS,
            DecodeMed = r1.DecodeTokS,
            ColdStart = _opt.ColdRun ? "冷" : "热",
            MatrixSnapshot = MatrixSnapshot(new Scenario
                { Name = "复用测试", Corpus = BenchCorpus.RandomDigits, TargetPromptTokens = target, OutTokens = 64 }),
            Source = r1.Source,
            Notes = $"第二轮 TTFT {r2.TtftMs:N0}ms · cache {Math.Max(r2.CachePct, 0):N1}% ⇒ {(reuseOk ? "复用生效（判据：cache≥90% 且 TTFT 塌缩过半）" : "复用未生效/不确定")}"
                  + (notes.Count > 0 ? "；" + string.Join("；", notes) : ""),
        };
    }

    /// <summary>BO-04 长稳/热衰减（opt-in）：固定短请求循环 时长 分钟，每 30s 一窗；
    /// 末窗/首窗 <0.9 判掉速并写备注。场景硬上限 = 时长 + 120s（默认 300s 单请求超时不会截断短请求循环）。</summary>
    private BenchScenarioResult RunLongRun(Scenario sc)
    {
        var minutes = Math.Clamp(_opt.LongRunMinutes, 1, 30);
        var duration = TimeSpan.FromMinutes(minutes);
        var cap = duration + TimeSpan.FromSeconds(120);
        Log($"—— {sc.Name} ——");
        Log($"  长稳：{minutes} 分钟 · 每 30s 一窗 · 硬上限 {cap.TotalSeconds:N0}s · 单请求超时 {_opt.TimeoutSeconds}s");

        var warm = Request(sc, sc.OutTokens);
        if (warm.Cancelled) return Cancelled(sc);
        if (!warm.Ok)
        {
            var failed = Failed(sc.Name, "预热轮失败：" + warm.Error);
            failed.Notes = warm.Error;
            failed.Fatal = warm.Fatal;
            return failed;
        }

        var sensorFirst = ProbeSensors();
        var samples = new List<(double Sec, SingleBenchResult R)>();
        var errors = new List<string>();
        var sw = Stopwatch.StartNew();
        var interrupted = false;
        while (sw.Elapsed < duration)
        {
            if (_cts.IsCancellationRequested) { interrupted = true; break; }
            var remaining = cap - sw.Elapsed;
            if (remaining <= TimeSpan.Zero)
            {
                errors.Add("达到长稳硬上限，已停止");
                break;
            }
            var requestTimeout = Math.Max(1, Math.Min(_opt.TimeoutSeconds, (int)Math.Ceiling(remaining.TotalSeconds)));
            var res = Request(sc, sc.OutTokens, timeoutSeconds: requestTimeout);
            if (res.Cancelled) { interrupted = true; break; }
            if (!res.Ok)
            {
                errors.Add(res.Error);
                Log($"  第{samples.Count + errors.Count}轮失败：{res.Error}");
                if (res.Fatal) break;
                continue;
            }
            if (!res.RanFull) { errors.Add("提前停止轮（decode 不计）"); continue; }
            samples.Add((sw.Elapsed.TotalSeconds, res));
            if (samples.Count % 5 == 1)
                Log($"  第{samples.Count}轮 @{sw.Elapsed.TotalSeconds:N0}s: decode {res.DecodeTokS:N1} tok/s");
        }
        var sensorLast = ProbeSensors();

        if (samples.Count == 0)
            return !interrupted && errors.Count > 0
                ? Failed(sc.Name, string.Join("；", errors.Take(3)))
                : Cancelled(sc);

        var fulls = samples.Select(x => x.R).ToList();
        var notes = new List<string>();
        var (firstWin, lastWin, windowNote) = RunWindows(samples, duration.TotalSeconds);
        if (firstWin > 0 && lastWin > 0 && lastWin / firstWin < 0.9)
            notes.Add($"⚠ 掉速 {(1 - lastWin / firstWin) * 100:N1}%：{windowNote}（判据：末窗/首窗 <0.9）");
        else
            notes.Add(windowNote);
        if (errors.Count > 0) notes.Add($"⚠ {errors.Count} 轮失败/未跑满，已跳过");
        notes.Add(SensorNote(sensorFirst, sensorLast));
        if (interrupted) notes.Add("用户中止：只统计已跑完的轮，本场景不写入历史");

        var med = PickMedianRound(fulls);
        return new BenchScenarioResult
        {
            Name = sc.Name,
            Corpus = CorpusGen.Display(sc.Corpus),
            Cancelled = interrupted,
            PromptTokens = (int)Median(fulls.Select(x => (double)x.PromptTokens).ToList()),
            OutTokens = sc.OutTokens,
            Concurrency = 1,
            CompletionMed = (int)Median(fulls.Select(x => (double)x.CompletionTokens).ToList()),
            Rounds = fulls.Count,
            TtftMed = Median(fulls.Select(x => x.TtftMs).ToList()),
            PrefillMed = Median(fulls.Select(x => x.PrefillTokS).ToList()),
            DecodeMed = Median(fulls.Select(x => x.DecodeTokS).ToList()),
            DecodeBest = fulls.Max(x => x.DecodeTokS),
            DecodeP95 = P95(fulls.Select(x => x.DecodeTokS).ToList()),
            DecodeMean = fulls.Average(x => x.DecodeTokS),
            DecodeStd = Std(fulls.Select(x => x.DecodeTokS).ToList()),
            ItlP50Med = Median(fulls.Select(x => x.ItlP50Ms).ToList()),
            ItlP95Med = Median(fulls.Select(x => x.ItlP95Ms).ToList()),
            TpotMed = Median(fulls.Select(x => x.TpotMs).ToList()),
            E2eMed = Median(fulls.Select(x => x.TotalMs).ToList()),
            ColdStart = _opt.ColdRun ? "冷" : "热",
            MatrixSnapshot = MatrixSnapshot(sc),
            SpecAccepted = med.SpecAccepted,
            CachePct = med.CachePct,
            Source = med.Source,
            Curve = med.Curve,
            HistoryFingerprint = _opt.HistoryFingerprint,
            Notes = string.Join("；", notes),
        };
    }

    /// <summary>首 30s 窗 / 末 30s 窗的 decode 均值；窗内没样本时退化为三等分并注明。</summary>
    private static (double First, double Last, string Note) RunWindows(
        List<(double Sec, SingleBenchResult R)> samples, double durationSec)
    {
        static double Avg(IEnumerable<(double Sec, SingleBenchResult R)> v)
        {
            var list = v.Select(x => x.R.DecodeTokS).ToList();
            return list.Count == 0 ? -1 : list.Average();
        }
        var first = Avg(samples.Where(x => x.Sec < 30));
        var last = Avg(samples.Where(x => x.Sec >= Math.Max(0, durationSec - 30)));
        if (first > 0 && last > 0)
            return (first, last, $"首窗 {first:N1} → 末窗 {last:N1} tok/s（{last / first * 100:N1}%，{samples.Count} 轮）");
        var third = durationSec / 3;
        var f2 = Avg(samples.Where(x => x.Sec < third));
        var l2 = Avg(samples.Where(x => x.Sec >= third * 2));
        return f2 > 0 && l2 > 0
            ? (f2, l2, $"首 1/3 {f2:N1} → 末 1/3 {l2:N1} tok/s（{l2 / f2 * 100:N1}%，样本不足 30s 分窗，共 {samples.Count} 轮）")
            : (-1, -1, $"样本不足以判掉速（{samples.Count} 轮）");
    }

    private (double? CpuTempC, double? GpuTempC, double? GpuPowerW)? ProbeSensors()
    {
        try { return _opt.SensorProbe?.Invoke(); }
        catch { return null; }
    }

    private static string SensorNote(
        (double? CpuTempC, double? GpuTempC, double? GpuPowerW)? first,
        (double? CpuTempC, double? GpuTempC, double? GpuPowerW)? last)
    {
        static string V(double? v, string unit) => v is { } x ? $"{x:N0}{unit}" : "—";
        if (first is null && last is null) return "监控窗未开，温/功耗未采";
        var a = first ?? last!.Value;
        var b = last ?? first!.Value;
        return $"温度 CPU {V(a.CpuTempC, "°C")}→{V(b.CpuTempC, "°C")} · GPU {V(a.GpuTempC, "°C")}→{V(b.GpuTempC, "°C")}"
             + $" · 功耗 GPU {V(a.GpuPowerW, "W")}→{V(b.GpuPowerW, "W")}";
    }

    // ================= 统计与失败 =================

    private static double Median(List<double> v)
    {
        if (v.Count == 0) return -1;
        var s = v.OrderBy(x => x).ToList();
        return s.Count % 2 == 1 ? s[s.Count / 2] : (s[s.Count / 2 - 1] + s[s.Count / 2]) / 2;
    }

    private static double P95(List<double> v)
    {
        if (v.Count == 0) return -1;
        var s = v.OrderBy(x => x).ToList();
        var idx = (int)Math.Ceiling(0.95 * s.Count) - 1;
        return s[Math.Clamp(idx, 0, s.Count - 1)];
    }

    /// <summary>取 decode 中位那一轮（曲线与投机接受率从它身上取，避免拿最优轮的曲线装中位）。
    /// 偶数轮取偏低一侧：与「宁低估不虚标」的口径一致。</summary>
    private static SingleBenchResult PickMedianRound(List<SingleBenchResult> rounds)
    {
        var sorted = rounds.OrderBy(x => x.DecodeTokS).ToList();
        return sorted[(sorted.Count - 1) / 2];
    }

    /// <summary>样本标准差（n-1）；样本 <2 返回 -1（界面上显「-」）。</summary>
    private static double Std(List<double> v)
    {
        if (v.Count < 2) return -1;
        var mean = v.Average();
        return Math.Sqrt(v.Sum(x => (x - mean) * (x - mean)) / (v.Count - 1));
    }

    /// <summary>本轮参数矩阵的可读快照：对比两行是否同口径时，12 位指纹没法反读，看这列。</summary>
    private string MatrixSnapshot(Scenario sc)
    {
        var parts = new List<string>
        {
            "级=" + _opt.Level,
            "轮=" + _opt.Rounds,
            "pp≈" + sc.TargetPromptTokens,
            "出=" + sc.OutTokens,
            "并发=" + sc.Concurrency,
            "语料=" + CorpusGen.Display(sc.Corpus),
            "超时=" + _opt.TimeoutSeconds + "s",
            "reasoning=" + (string.IsNullOrEmpty(_opt.ReasoningEffort) ? "默认" : _opt.ReasoningEffort),
            "流usage=" + (_opt.SendStreamOptions ? "开" : "关"),
            "kv池=" + _opt.KvPoolTokens,
        };
        if (sc.LongRun) parts.Add("时长=" + Math.Clamp(_opt.LongRunMinutes, 1, 30) + "min");
        if (sc.Item != null) parts.Add("题集=" + sc.Item.Id + "@" + (_opt.Suite?.ContentHash ?? ""));
        if (sc.Paging) parts.Add("换页");
        if (sc.Reuse) parts.Add("复用");
        return string.Join(",", parts);
    }

    private BenchScenarioResult Failed(string name, string error)
    {
        Log($"  ✗ 失败：{error}");
        return new BenchScenarioResult { Name = name, Failed = true, Error = error, Rounds = 0 };
    }

    private BenchScenarioResult Cancelled(Scenario sc) =>
        new() { Name = sc.Name, Cancelled = true, Error = "已取消", Rounds = 0 };

    internal static string RunFingerprint(string launchFingerprint, BenchOptions options)
    {
        var sb = new StringBuilder();
        void Add(string key, string? value) =>
            sb.Append(key).Append(':').Append(value?.Length ?? -1).Append(':')
              .Append(value).Append('\n');

        Add("launch", launchFingerprint);
        Add("request-model", options.RequestModel);
        Add("level", options.Level.ToString());
        Add("rounds", options.Rounds.ToString(CultureInfo.InvariantCulture));
        Add("custom-prompt", options.CustomPrompt);
        Add("max-tokens", options.MaxTokens.ToString(CultureInfo.InvariantCulture));
        Add("timeout", options.TimeoutSeconds.ToString(CultureInfo.InvariantCulture));
        Add("reasoning", options.ReasoningEffort);
        Add("stream-usage", options.SendStreamOptions.ToString());
        Add("kv-pool", options.KvPoolTokens.ToString(CultureInfo.InvariantCulture));
        Add("short-out", options.ShortOut.ToString());
        Add("reuse", options.ReuseTest.ToString());
        Add("paging", options.PagingTest.ToString());
        if (options.LongRun) Add("long-run", Math.Clamp(options.LongRunMinutes, 1, 30).ToString(CultureInfo.InvariantCulture));
        if (options.UseSuite) Add("suite", (options.Suite?.Id ?? "missing") + ":" + (options.Suite?.ContentHash ?? ""));
        foreach (var corpus in options.Corpora.OrderBy(x => x)) Add("corpus", corpus.ToString());
        foreach (var tokens in options.LadderTokens.OrderBy(x => x))
            Add("ladder", tokens.ToString(CultureInfo.InvariantCulture));
        foreach (var concurrency in options.Concurrency.OrderBy(x => x))
            Add("concurrency", concurrency.ToString(CultureInfo.InvariantCulture));

        return Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()))[..6]);
    }

    private bool AppendHistoryCsv(IReadOnlyList<BenchScenarioResult> rows)
    {
        if (string.IsNullOrWhiteSpace(_opt.AppRoot)) return true;
        var path = Path.Combine(_opt.AppRoot, "bench-history.csv");
        return BenchHistoryStore.Append(path, _opt, rows, _seed, Log);
    }

    private void Log(string line) => LogLine?.Invoke(line);

    internal static void RunSelfTest()
    {
        BenchHistoryStore.RunSelfTest();
        BenchSuite.RunSelfTest();
        PrometheusProbe.RunSelfTest();
        var options = new BenchOptions
        {
            Level = BenchLevel.Standard,
            Rounds = 3,
            ReasoningEffort = "none",
            MaxTokens = 1000,
        };
        options.Corpora.Add(BenchCorpus.Counting);
        var fingerprint = RunFingerprint("launch", options);
        Check(fingerprint.Length == 12, "run fingerprint length");
        var changed = new BenchOptions
        {
            Level = BenchLevel.Standard,
            Rounds = 4,
            ReasoningEffort = "none",
            MaxTokens = 1000,
        };
        changed.Corpora.Add(BenchCorpus.Counting);
        Check(RunFingerprint("launch", changed) != fingerprint,
              "run matrix changes history fingerprint");
        var withSuite = new BenchOptions
        {
            Level = BenchLevel.Standard,
            Rounds = 3,
            ReasoningEffort = "none",
            MaxTokens = 1000,
            UseSuite = true,
            Suite = new BenchSuite("test", BenchSuite.Builtin()),
        };
        withSuite.Corpora.Add(BenchCorpus.Counting);
        Check(RunFingerprint("launch", withSuite) != fingerprint,
              "suite changes history fingerprint");
        RunRequestAndHistorySelfTest();
    }

    private static void RunRequestAndHistorySelfTest()
    {
        var root = Path.Combine(Path.GetTempPath(), "llm-bench-runner-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var items = new[]
            {
                new BenchSuiteItem { Id = "first", Prompt = "第一题：只回答一。", MaxOutputTokens = 8 },
                new BenchSuiteItem { Id = "second", Prompt = "Second question: answer two.", MaxOutputTokens = 8 },
            };
            using (var server = new SelfTestServer())
            {
                var runner = new BenchmarkRunner(new BenchmarkService(new EngineOutputHub(), 0), server.Endpoint, "test");
                var opt = new BenchOptions
                {
                    Level = BenchLevel.Standard, ShortOut = false, UseSuite = true,
                    Suite = new BenchSuite("selftest", items), AppRoot = root, TimeoutSeconds = 5,
                    CustomPrompt = "must not replace suite text",
                };
                var done = 0;
                runner.AllDone += results =>
                {
                    done++;
                    Check(results.Count == 2 && results.All(r => !r.Cancelled && !r.Failed),
                          "suite scenes complete normally");
                    Check(File.ReadAllLines(Path.Combine(root, "bench-history.csv")).Length == 3,
                          "history is complete before AllDone");
                };
                runner.Run(opt);
                runner.Stop();
                runner.Stop();
                Check(done == 1 && File.ReadAllLines(Path.Combine(root, "bench-history.csv")).Length == 3,
                      "normal completion and repeated stop write each scene once");
                Check(server.Prompts.SequenceEqual(new[] { items[0].Prompt, items[0].Prompt, items[1].Prompt }),
                      "warmup and official suite HTTP requests carry their own question text");

                var expected = new[]
                {
                    CorpusGen.Counting(64), CorpusGen.RandomFourList(64, runner._seed).Prompt,
                    CorpusGen.ProsePrompt, opt.CustomPrompt,
                };
                foreach (var corpus in new[] { BenchCorpus.Counting, BenchCorpus.RandomDigits, BenchCorpus.Prose, BenchCorpus.Custom })
                    Check(runnerWithoutCancellation(corpus).Ok, "non-suite request completes");
                Check(server.Prompts.Skip(3).SequenceEqual(expected), "non-suite HTTP request corpora remain unchanged");

                SingleBenchResult runnerWithoutCancellation(BenchCorpus corpus)
                {
                    var fresh = new BenchmarkRunner(new BenchmarkService(new EngineOutputHub(), 0), server.Endpoint, "test")
                    { _opt = opt };
                    // 随机语料的种子属于 runner；逐一按实际发送者计算预期。
                    if (corpus == BenchCorpus.RandomDigits) expected[1] = CorpusGen.RandomFourList(64, fresh._seed).Prompt;
                    return fresh.Request(new Scenario { Corpus = corpus, TargetPromptTokens = 64 }, 8);
                }
            }

            var cancelledRoot = Path.Combine(root, "cancelled");
            Directory.CreateDirectory(cancelledRoot);
            using (var server = new SelfTestServer(items[1].Prompt))
            {
                var runner = new BenchmarkRunner(new BenchmarkService(new EngineOutputHub(), 0), server.Endpoint, "test");
                var opt = new BenchOptions
                {
                    Level = BenchLevel.Standard, ShortOut = false, UseSuite = true,
                    Suite = new BenchSuite("selftest", items), AppRoot = cancelledRoot, TimeoutSeconds = 5,
                };
                IReadOnlyList<BenchScenarioResult>? final = null;
                runner.AllDone += results => final = results;
                var run = Task.Run(() => runner.Run(opt));
                try
                {
                    Check(server.Blocked.Wait(TimeSpan.FromSeconds(5)), "second scene is in flight before stop");
                    runner.Stop();
                    runner.Stop();
                }
                finally { server.Release.Set(); }
                Check(run.Wait(TimeSpan.FromSeconds(5)), "cancelled runner finishes");
                var rows = File.ReadAllLines(Path.Combine(cancelledRoot, "bench-history.csv"));
                Check(final is { Count: 2 } && !final[0].Cancelled && final[1].Cancelled,
                      "stop retains completed scene and marks in-flight scene cancelled");
                Check(rows.Length == 2 && BenchHistoryStore.SplitCsv(rows[1])[3] == "题集 first 出8",
                      "cancelled run writes completed scene exactly once and excludes unfinished scene");
                runner.Stop();
                Check(File.ReadAllLines(Path.Combine(cancelledRoot, "bench-history.csv")).Length == 2,
                      "stop after cancellation does not append history again");
            }

            foreach (var longRun in new[] { false, true })
            {
                var partialRoot = Path.Combine(root, longRun ? "partial-long" : "partial-rounds");
                Directory.CreateDirectory(partialRoot);
                using var server = new SelfTestServer(blockRequest: 3);
                var runner = new BenchmarkRunner(new BenchmarkService(new EngineOutputHub(), 0), server.Endpoint, "test");
                var opt = new BenchOptions
                {
                    Level = BenchLevel.Standard, ShortOut = false, Rounds = 3, MaxTokens = 8,
                    LongRun = longRun, LongRunMinutes = 1, AppRoot = partialRoot, TimeoutSeconds = 5,
                };
                if (!longRun) opt.Corpora.Add(BenchCorpus.Counting);
                IReadOnlyList<BenchScenarioResult>? final = null;
                runner.AllDone += results => final = results;
                var run = Task.Run(() => runner.Run(opt));
                try
                {
                    Check(server.Blocked.Wait(TimeSpan.FromSeconds(5)), "partial scene has a completed round before stop");
                    runner.Stop();
                }
                finally { server.Release.Set(); }
                Check(run.Wait(TimeSpan.FromSeconds(5)), "partial scene cancellation finishes");
                Check(final is { Count: 1 } && final[0].Cancelled &&
                      (!longRun || final[0].Rounds == 1), "unfinished scene is cancelled while long-run stats remain visible");
                Check(!File.Exists(Path.Combine(partialRoot, "bench-history.csv")),
                    "partially completed scene does not enter history");
            }

            using (var server = new SelfTestServer())
            {
                var runner = new BenchmarkRunner(new BenchmarkService(new EngineOutputHub(), 0), server.Endpoint, "test")
                { _opt = new BenchOptions { TimeoutSeconds = 5 } };
                var scene = new Scenario { Corpus = BenchCorpus.Counting, TargetPromptTokens = 64, OutTokens = 8, Concurrency = 2 };
                var elapsed = Stopwatch.StartNew();
                var requests = Enumerable.Range(0, scene.Concurrency)
                    .Select(_ => Task.Run(() => runner.Request(scene, scene.OutTokens, useEngineLine: false))).ToArray();
                Check(Task.WaitAll(requests, TimeSpan.FromSeconds(5)) && requests.All(t => t.Result.Ok),
                    "concurrent HTTP requests finish before late stop");
                runner.Stop();
                var completed = runner.CompleteConcurrentRound(scene, requests, elapsed);
                Check(completed is { Ok: true, CompletionTokens: 16 },
                    "late stop preserves completed concurrent requests");
                var interrupted = runner.CompleteConcurrentRound(scene, new[]
                {
                    requests[0], Task.FromResult(new SingleBenchResult { Cancelled = true, Error = "已取消" }),
                }, Stopwatch.StartNew());
                Check(interrupted is null, "actual cancelled concurrent request interrupts the scene");
            }

            var failedThenCancelledRoot = Path.Combine(root, "failed-then-cancelled-long");
            Directory.CreateDirectory(failedThenCancelledRoot);
            using (var server = new SelfTestServer(blockRequest: 3, failRequest: 2))
            {
                var runner = new BenchmarkRunner(new BenchmarkService(new EngineOutputHub(), 0), server.Endpoint, "test");
                var opt = new BenchOptions
                {
                    Level = BenchLevel.Standard, ShortOut = false, MaxTokens = 8,
                    LongRun = true, LongRunMinutes = 1, AppRoot = failedThenCancelledRoot, TimeoutSeconds = 5,
                };
                IReadOnlyList<BenchScenarioResult>? final = null;
                runner.AllDone += results => final = results;
                var run = Task.Run(() => runner.Run(opt));
                try
                {
                    Check(server.Blocked.Wait(TimeSpan.FromSeconds(5)), "long-run retries after failed first formal request");
                    runner.Stop();
                }
                finally { server.Release.Set(); }
                Check(run.Wait(TimeSpan.FromSeconds(5)), "long-run cancellation after failure finishes");
                Check(final is { Count: 1 } && final[0] is { Cancelled: true, Failed: false, Rounds: 0 },
                    "cancellation takes precedence over earlier errors without completed samples");
                Check(!File.Exists(Path.Combine(failedThenCancelledRoot, "bench-history.csv")),
                    "failed then cancelled long-run scene does not enter history");
            }

            var metricsRoot = Path.Combine(root, "metrics-retry");
            Directory.CreateDirectory(metricsRoot);
            using (var server = new SelfTestServer(basaltMetricsAfterWarmup: true))
            {
                var runner = new BenchmarkRunner(new BenchmarkService(new EngineOutputHub(), 0), server.Endpoint, "test");
                var logs = new List<string>();
                runner.LogLine += logs.Add;
                var opt = new BenchOptions
                {
                    Level = BenchLevel.Fast, Rounds = 1, MaxTokens = 8, AppRoot = metricsRoot, TimeoutSeconds = 5,
                };
                IReadOnlyList<BenchScenarioResult>? final = null;
                runner.AllDone += results => final = results;
                runner.Run(opt);
                Check(final is { Count: 1 } && final[0].Notes.Contains("引擎侧 /metrics 差分") &&
                      final[0].Notes.Contains("decode 80.0 tok/s") &&
                      final[0].Notes.Contains("prefill 574.5 tok/s") &&
                      final[0].Notes.Contains("引擎计秒 3.6s"),
                      "loading 503 retried after warmup and Basalt Prometheus metrics recorded");
                Check(logs.Any(l => l.Contains("暂不可读") && l.Contains("503")),
                      "loading 503 is reported as transient before warmup");
                Check(!logs.Any(l => l.Contains("不可读") && l.Contains("加 --metrics")),
                      "Basalt loading 503 is not misreported as missing --metrics");
            }
        }
        finally { try { Directory.Delete(root, recursive: true); } catch { } }
    }

    /// <summary>只在自检使用的回环 HTTP 服务；捕获真实发送正文，并用闸门复现请求进行中取消。</summary>
    private sealed class SelfTestServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly Task _loop;
        private readonly string? _blockPrompt;
        private readonly int _blockRequest;
        private readonly int _failRequest;
        private readonly bool _basaltMetricsAfterWarmup;
        private int _metricsOkCalls;
        private volatile bool _stopping;
        public readonly ManualResetEventSlim Blocked = new(false);
        public readonly ManualResetEventSlim Release = new(false);
        public List<string> Prompts { get; } = new();
        public EngineEndpoint Endpoint { get; }

        public SelfTestServer(string? blockPrompt = null, int blockRequest = 0, int failRequest = 0,
                              bool basaltMetricsAfterWarmup = false)
        {
            _blockPrompt = blockPrompt;
            _blockRequest = blockRequest;
            _failRequest = failRequest;
            _basaltMetricsAfterWarmup = basaltMetricsAfterWarmup;
            _listener.Start();
            Endpoint = new EngineEndpoint("127.0.0.1", ((IPEndPoint)_listener.LocalEndpoint).Port);
            _loop = Task.Run(Serve);
        }

        private void Serve()
        {
            try
            {
                while (!_stopping)
                {
                    using var client = _listener.AcceptTcpClient();
                    client.ReceiveTimeout = client.SendTimeout = 5000;
                    using var stream = client.GetStream();
                    var header = new StringBuilder();
                    while (header.Length < 65536 && !header.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
                    {
                        var b = stream.ReadByte();
                        if (b < 0) throw new IOException("selftest request headers ended early");
                        header.Append((char)b);
                    }
                    if (header.ToString().StartsWith("GET /metrics ", StringComparison.Ordinal))
                    {
                        if (!_basaltMetricsAfterWarmup || Prompts.Count == 0)
                        {
                            Reply(stream, "503 Service Unavailable", "loading", "text/plain");
                            continue;
                        }
                        _metricsOkCalls++;
                        var metrics = _metricsOkCalls == 1
                            ? "basalt_prompt_tokens_total 1000\nbasalt_prompt_seconds_total 10\n" +
                              "basalt_generation_tokens_total 2000\nbasalt_decode_seconds_total 10\n" +
                              "basalt_decode_tokens_per_second 80\nbasalt_prefill_tokens_per_second 600\n" +
                              "basalt_kv_cache_used_tokens 1024\nbasalt_draft_tokens_total 100\n" +
                              "basalt_draft_tokens_accepted_total 50\n"
                            : "basalt_prompt_tokens_total 2149\nbasalt_prompt_seconds_total 12\n" +
                              "basalt_generation_tokens_total 2128\nbasalt_decode_seconds_total 11.6\n" +
                              "basalt_decode_tokens_per_second 80\nbasalt_prefill_tokens_per_second 574.5\n" +
                              "basalt_kv_cache_used_tokens 2048\nbasalt_draft_tokens_total 116\n" +
                              "basalt_draft_tokens_accepted_total 58\n";
                        Reply(stream, "200 OK", metrics, "text/plain; version=0.0.4; charset=utf-8");
                        continue;
                    }
                    if (!header.ToString().StartsWith("POST ", StringComparison.Ordinal))
                    {
                        Reply(stream, "404 Not Found", "");
                        continue;
                    }
                    var lengthLine = header.ToString().Split("\r\n")
                        .Single(s => s.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase));
                    var body = new byte[int.Parse(lengthLine[(lengthLine.IndexOf(':') + 1)..], CultureInfo.InvariantCulture)];
                    stream.ReadExactly(body);
                    var request = JsonNode.Parse(body)!;
                    var salted = request["messages"]![0]!["content"]!.GetValue<string>();
                    var prompt = salted[(salted.IndexOf('】') + 1)..];
                    Prompts.Add(prompt);
                    if (prompt == _blockPrompt || Prompts.Count == _blockRequest)
                    {
                        Blocked.Set();
                        if (!Release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("selftest release timed out");
                    }
                    if (Prompts.Count == _failRequest)
                    {
                        Reply(stream, "500 Internal Server Error", "selftest transient failure");
                        continue;
                    }
                    var count = request["max_tokens"]!.GetValue<int>();
                    var chunk = new JsonObject
                    {
                        ["choices"] = new JsonArray(new JsonObject { ["delta"] = new JsonObject { ["content"] = "ok" } }),
                        ["usage"] = new JsonObject { ["prompt_tokens"] = 16, ["completion_tokens"] = count },
                        ["timings"] = new JsonObject { ["prompt_n"] = 16, ["prompt_ms"] = 1, ["predicted_n"] = count, ["predicted_ms"] = 10 },
                    };
                    try { Reply(stream, "200 OK", "data: " + chunk.ToJsonString() + "\n\ndata: [DONE]\n\n"); }
                    catch (IOException) when (_blockPrompt != null || _blockRequest > 0) { } // 被测取消关闭连接属于预期。
                }
            }
            catch (SocketException) when (_stopping) { }
            catch (ObjectDisposedException) when (_stopping) { }
        }

        private static void Reply(Stream stream, string status, string body, string contentType = "text/event-stream")
        {
            var data = Encoding.UTF8.GetBytes(body);
            var header = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: {contentType}\r\nContent-Length: {data.Length}\r\nConnection: close\r\n\r\n");
            stream.Write(header);
            stream.Write(data);
        }

        public void Dispose()
        {
            _stopping = true;
            Release.Set();
            _listener.Stop();
            Check(_loop.Wait(TimeSpan.FromSeconds(5)), "loopback server stops");
            Blocked.Dispose();
            Release.Dispose();
        }
    }

    private static void Check(bool condition, string name)
    {
        if (!condition)
            throw new InvalidOperationException("BenchmarkRunner selftest failed: " + name);
    }
}
