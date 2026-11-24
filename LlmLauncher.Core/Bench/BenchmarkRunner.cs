using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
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
    public string AppRoot { get; set; } = "";                 // bench-history.csv 落点
    /// <summary>历史 CSV 只保留最近多少次运行（0 = 不裁）。来自 config.json「测速.HistoryRuns」。</summary>
    public int HistoryRuns { get; set; }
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
}

/// <summary>基准矩阵编排：预热 + 多轮统计（中位/最优/p95）+ 三语料 + 长度阶梯 + 并发 +
/// 复用/换页专项 + bench-history.csv 追加。
/// Run() 阻塞（约定后台线程调用），进度经事件回报，事件在 Run 线程触发。</summary>
public sealed class BenchmarkRunner
{
    private readonly BenchmarkService _svc;
    private readonly string _host;
    private readonly int _port;
    private readonly string _model;
    private readonly string? _apiKey;                    // 启动参数里的 --api-key；空 = 不发 Authorization
    private readonly int _seed = Random.Shared.Next();   // 随机数语料的种子（本次运行内可复现）

    private readonly CancellationTokenSource _cts = new();
    private BenchOptions _opt = new();

    public event Action<string>? LogLine;
    public event Action<BenchScenarioResult>? ScenarioDone;
    public event Action<IReadOnlyList<BenchScenarioResult>>? AllDone;

    public BenchmarkRunner(BenchmarkService svc, string host, int port, string model, string? apiKey = null)
    {
        _svc = svc; _host = host; _port = port; _model = model; _apiKey = apiKey;
    }

    public void Stop() => _cts.Cancel();
    public CancellationToken CancelToken => _cts.Token;

    private bool _historyWritten;   // 本轮是否已落过 CSV：取消时落一次，免得正常收尾又落一次整表

    /// <summary>把**已完成**的场景落进历史 CSV，并保证一轮只落一次。
    /// 取消路径原先直接跳过写盘（`if (!_cts.IsCancellationRequested)`），L3 全面测跑半小时被点停止
    /// 就整批结果蒸发 —— 已跑完的场景一个都不留。改为取消时也落盘：语义上「已经量到的数」没有理由丢。</summary>
    public void FlushHistory()
    {
        if (_historyWritten) return;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (AppendHistoryCsv(_results))
            {
                _historyWritten = true;
                return;
            }
            if (attempt == 0)
            {
                Log("[历史] 首次写入失败，250ms 后重试一次");
                Thread.Sleep(250);
            }
        }
    }

    private readonly List<BenchScenarioResult> _results = new();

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
    }

    public void Run(BenchOptions opt)
    {
        _opt = opt;
        var swAll = Stopwatch.StartNew();
        var scenarios = BuildScenarios(opt);
        ScenarioTotal     = scenarios.Count;
        ScenarioDoneCount = 0;
        Log($"基准矩阵：{scenarios.Count} 个场景 × 预热 1 轮丢弃 + 正式 {opt.Rounds} 轮 · "
          + $"KV 池 {opt.KvPoolTokens:N0} tok · 语料种子 {_seed}");

        var results = _results;   // 字段持有：取消路径要靠它落盘已完成的部分
        try
        {
            foreach (var sc in scenarios)
            {
                if (_cts.IsCancellationRequested) { Log("[取消] 收到停止请求，结束后续场景"); break; }
                BenchScenarioResult r;
                try { r = sc.Reuse ? RunReuseTest() : RunScenario(sc); }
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
            FlushHistory();   // 正常结束与中途停止都落一次（取消不再吞掉已完成场景）
        }
        finally
        {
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
        return list;
    }

    // ================= 单场景执行 =================

    private BenchScenarioResult RunScenario(Scenario sc)
    {
        Log($"—— {sc.Name} ——");
        var selectWatermark = sc.Paging ? _svc.CurrentSeq() : 0;

        // 预热 1 轮丢弃（JIT/显存分配/GPU 升频；并发场景也先发单条预热再进并发轮）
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
        }

        var rounds = new List<SingleBenchResult>();
        var errors = new List<string>();
        var fatal = false;
        for (var r = 1; r <= _opt.Rounds; r++)
        {
            if (_cts.IsCancellationRequested) break;
            if (sc.Concurrency == 1)
            {
                var res = Request(sc, sc.OutTokens);
                if (res.Cancelled) break;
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
                if (agg == null) break;                       // 取消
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
        result.Notes = string.Join("；", notes);
        return result;
    }

    private SingleBenchResult Request(Scenario sc, int outTokens, JsonArray? messages = null, bool useEngineLine = true) =>
        _svc.RunOnce(new BenchRequest
        {
            Host = _host,
            Port = _port,
            Model = _model,
            ApiKey = _apiKey,
            Prompt = messages == null ? BuildPrompt(sc) : "",
            Messages = messages,
            MaxTokens = outTokens,
            TimeoutSeconds = _opt.TimeoutSeconds,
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
        try { Task.WaitAll(tasks.ToArray()); }
        catch (AggregateException) { /* 单任务异常已收进 result.Error */ }
        sw.Stop();
        if (_cts.IsCancellationRequested) return null;

        var ok = tasks.Select(t => t.Result).Where(r => r.Ok).ToList();
        if (ok.Count == 0)
        {
            var first = tasks[0].Result;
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
            MaxTokens = sc.OutTokens,
            PrefillTokS = singleMed,
            DecodeTokS = totalTok / sw.Elapsed.TotalSeconds,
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
            Source = r1.Source,
            Notes = $"第二轮 TTFT {r2.TtftMs:N0}ms · cache {Math.Max(r2.CachePct, 0):N1}% ⇒ {(reuseOk ? "复用生效（判据：cache≥90% 且 TTFT 塌缩过半）" : "复用未生效/不确定")}"
                  + (notes.Count > 0 ? "；" + string.Join("；", notes) : ""),
        };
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

    /// <summary>取 decode 中位那一轮（曲线与投机接受率从它身上取，避免拿最优轮的曲线装中位）。</summary>
    private static SingleBenchResult PickMedianRound(List<SingleBenchResult> rounds)
    {
        var sorted = rounds.OrderBy(x => x.DecodeTokS).ToList();
        return sorted[sorted.Count / 2];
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
        foreach (var corpus in options.Corpora.OrderBy(x => x)) Add("corpus", corpus.ToString());
        foreach (var tokens in options.LadderTokens.OrderBy(x => x))
            Add("ladder", tokens.ToString(CultureInfo.InvariantCulture));
        foreach (var concurrency in options.Concurrency.OrderBy(x => x))
            Add("concurrency", concurrency.ToString(CultureInfo.InvariantCulture));

        return Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()))[..6]);
    }

    // ================= 历史 CSV（BOM，Excel 友好）=================

    private const string HistoryHeader =
        "时间,引擎,模型,场景,题面tok,出tok,并发,轮数,TTFT中位ms,prefill中位tok/s,decode中位,decode最优,decodep95,投机接受,cache%,语料种子,备注,参数档,运行指纹,读数来源";
    private const string LegacyHistoryHeader =
        "时间,引擎,模型,场景,题面tok,出tok,并发,轮数,TTFT中位ms,prefill中位tok/s,decode中位,decode最优,decodep95,投机接受,cache%,语料种子,备注";
    private const string Previous19HistoryHeader =
        "时间,引擎,模型,场景,题面tok,出tok,并发,轮数,TTFT中位ms,prefill中位tok/s,decode中位,decode最优,decodep95,投机接受,cache%,语料种子,备注,参数档,启动指纹";

    /// <summary>历史只保留最近 <paramref name="keepRuns"/> 次**测速运行**（同一时间戳 = 同一次运行，
    /// 一次运行会写多行场景），顺手丢掉空行/脏行。每次落盘后都重写一遍（文件很小），
    /// 这样存量脏行——老版本列错位修复留下的空行——也会被这次重写清掉。
    /// 失败不让测速报错（历史是附带产物），但**必须把原因回传**：静默吞掉正是本函数
    /// 一度因为调用点持有文件句柄而整段失效、却无人察觉的原因。</summary>
    /// <returns>空串 = 成功；否则为失败原因。</returns>
    internal static string TrimHistoryFile(string path, int keepRuns)
    {
        if (keepRuns <= 0 || !File.Exists(path)) return string.Empty;
        try
        {
            var lines = File.ReadAllLines(path);
            if (lines.Length == 0) return string.Empty;

            var header = lines[0];
            var data   = new List<(string Stamp, string Line)>();
            var runs   = new List<string>();               // 出现顺序 = 写入顺序 = 时间顺序
            foreach (var line in lines.Skip(1))
            {
                // 脏行（`,,,,,,` 与列错位残留 `,,,,,,,,,,,12,,,`）的真特征是**时间列为空**，
                // 而不是「没有逗号」——它们逗号一个不少，用 Contains(',') 判会全部漏过。
                var raw = StampOf(line);
                if (raw.Length == 0) continue;
                // 老行用当前区域性的 ToString() 写成 `2026/10/8 9:41`，新行固定写 `yyyy-MM-dd HH:mm:ss`。
                // 同列两种写法会让 Excel 按时间排序时把它们分成两组（实测 103 行 vs 12 行），
                // 而排序正是回归对比的第一步 —— 能解析的一律归一，解析不了的原样保留。
                var stamp = NormalizeStamp(raw);
                if (!runs.Contains(stamp)) runs.Add(stamp);
                data.Add((stamp, line));
            }

            var orderedRuns = runs
                .Select((stamp, index) => new
                {
                    Stamp = stamp,
                    Index = index,
                    At = ParseStamp(stamp),
                })
                .OrderBy(x => x.At ?? DateTime.MinValue)
                .ThenBy(x => x.Index)
                .Select(x => x.Stamp)
                .ToList();
            var kept = new HashSet<string>(orderedRuns.Skip(Math.Max(0, orderedRuns.Count - keepRuns)));

            var outLines = new List<string>(data.Count + 1) { header };
            foreach (var (stamp, line) in data)
            {
                if (!kept.Contains(stamp)) continue;
                outLines.Add(stamp == StampOf(line) ? line : ReplaceFirstField(line, stamp));
            }
            File.WriteAllLines(path, outLines, new UTF8Encoding(true));
            return string.Empty;
        }
        catch (Exception ex) { return ex.Message; }
    }

    /// <summary>把时间列归一到 <c>yyyy-MM-dd HH:mm:ss</c>；解析不了就原样返回（宁可留着也不猜）。</summary>
    private static string NormalizeStamp(string raw)
    {
        // 用当前区域性能解析老格式，因为老行正是同一个 ToString() 的产物
        if (DateTime.TryParse(raw, CultureInfo.CurrentCulture, DateTimeStyles.None, out var dt) ||
            DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
            return dt.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
        return raw;
    }

    private static DateTime? ParseStamp(string raw) =>
        DateTime.TryParse(raw, CultureInfo.CurrentCulture, DateTimeStyles.None, out var local)
            ? local
            : DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out local)
                ? local
                : null;

    /// <summary>换掉 CSV 行的时间列（第一个字段），其余原样保留 —— 不重排、不重算任何指标。</summary>
    private static string ReplaceFirstField(string line, string stamp)
    {
        var end = line.IndexOf(',');
        return "\"" + stamp + "\"" + line[end..];
    }

    private static string StampOf(string line)
    {
        var end = line.IndexOf(',');
        return (end < 0 ? line : line[..end]).Trim('"').Trim();
    }

    private bool AppendHistoryCsv(List<BenchScenarioResult> rows)
    {
        // 取消行（Rounds=0、全指标 -1）没有可比的数，落进历史只会变成一排空壳污染回归对比：
        // 取消路径现在会落盘，所以这道过滤是必需的（不是可选清理）。
        var real = rows.Where(r => !r.Cancelled).ToList();
        if (real.Count != rows.Count)
            Log($"[历史] 跳过 {rows.Count - real.Count} 个未跑完（已取消）的场景行");
        rows = real;
        if (rows.Count == 0 || string.IsNullOrWhiteSpace(_opt.AppRoot)) return true;
        try
        {
            var path = Path.Combine(_opt.AppRoot, "bench-history.csv");
            var newFile = !File.Exists(path);
            if (!newFile && !EnsureCurrentHistoryHeader(path))
            {
                Log("[历史] 表头无法识别，未追加本次结果：" + path);
                return false;
            }
            // 写入器必须收进显式作用域：TrimHistoryFile 要重写同一个文件，句柄没释放就会被
            // IOException（文件正由另一进程使用）挡下，再被它自己的 catch 吞掉——裁剪会静默失效。
            using (var w = new StreamWriter(path, append: true, new UTF8Encoding(true)))
            {
                if (newFile)
                    w.WriteLine(HistoryHeader);
                // 出tok = 实际完成中位（旧文件此列是配置上限；上限在场景名「出1000」与未跑满备注里都有）。
                // 题面tok / 语料种子 = 2026-10-08 补列：b36246a 起数据行漏写题面tok，整行相对表头左移一格
                // （存量 24 行已脚本右移修复，题面列留空——该值当时就没落盘；种子让随机数语料可复现）。
                // 一次运行 = 一个时间戳：**在循环外取一次**。原先每行各取一次 DateTime.Now，一次跑几分钟的运行
                // 会跨越秒边界、被切成「两次运行」（实测存量文件就有 20:30:53 一行 + 20:30:54 五行），
                // 而「同一时间戳 = 同一次运行」正是保留最近 N 次所依赖的分组口径。
                var stamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
                foreach (var r in rows)
                    w.WriteLine(string.Join(",",
                        Csv(stamp),
                        Csv(_opt.EngineDisplay), Csv(_opt.ModelDisplay), Csv(r.Name),
                        Num(r.PromptTokens),
                        Num(r.CompletionMed >= 0 ? r.CompletionMed : r.OutTokens), Num(r.Concurrency), Num(r.Rounds),
                        F(r.TtftMed), F(r.PrefillMed), F(r.DecodeMed), F(r.DecodeBest), F(r.DecodeP95),
                        Csv(r.SpecAccepted), F(r.CachePct < 0 ? -1 : r.CachePct), Num(_seed),
                        Csv(r.Failed ? "失败：" + r.Error : r.Notes),
                        Csv(_opt.ParameterTier), Csv(_opt.HistoryFingerprint), Csv(r.Source)));

                static string Csv(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";
                static string Num(double v) => v < 0 ? "" : v.ToString("0", CultureInfo.InvariantCulture);
                static string F(double v) => v < 0 ? "" : v.ToString("F1", CultureInfo.InvariantCulture);
            }
            Log($"历史已追加到 {path}");

            // 落盘后裁到最近 N 次运行，避免历史无限增长（N 见 config.json「测速」节点 HistoryRuns）。
            // 放在 using 之外：此刻写入器已释放，重写同一文件才不会撞锁。
            if (_opt.HistoryRuns > 0)
            {
                var err = TrimHistoryFile(path, _opt.HistoryRuns);
                if (err.Length > 0) Log("[历史] 裁剪失败：" + err);
            }
            return true;
        }
        catch (Exception ex)
        {
            Log("历史 CSV 写入失败：" + ex.Message);
            return false;
        }
    }

    private void Log(string line) => LogLine?.Invoke(line);

    internal static bool EnsureCurrentHistoryHeader(string path)
    {
        try
        {
            var lines = File.ReadAllLines(path);
            if (lines.Length == 0 || lines.All(x => string.IsNullOrWhiteSpace(x)))
            {
                File.WriteAllLines(path, new[] { HistoryHeader }, new UTF8Encoding(true));
                return true;
            }
            if (lines[0] == HistoryHeader) return true;
            if (lines[0] != LegacyHistoryHeader && lines[0] != Previous19HistoryHeader) return false;
            lines[0] = HistoryHeader;
            File.WriteAllLines(path, lines, new UTF8Encoding(true));
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal static void RunSelfTest()
    {
        var root = Path.Combine(Path.GetTempPath(), "llm-history-selftest-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root);
        }
        catch
        {
            root = Path.Combine(AppContext.BaseDirectory,
                                "llm-history-selftest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
        }
        try
        {
            var path = Path.Combine(root, "bench-history.csv");
            const string oldHeader =
                "时间,引擎,模型,场景,题面tok,出tok,并发,轮数,TTFT中位ms,prefill中位tok/s,decode中位,decode最优,decodep95,投机接受,cache%,语料种子,备注";
            const string row = "\"2026-01-01 00:00:00\",\"engine\",\"model\",\"scene\",1,2,1,1,3,4,5,6,7,\"\",0,8,\"ok\"";
            File.WriteAllLines(path, new[] { oldHeader, row }, new UTF8Encoding(true));
            Check(EnsureCurrentHistoryHeader(path), "legacy header migrated");
            var lines = File.ReadAllLines(path);
            Check(lines.Length == 2 && lines[0].EndsWith(",参数档,运行指纹,读数来源", StringComparison.Ordinal) &&
                  lines[1] == row, "legacy data preserved");
            Check(TrimHistoryFile(path, 10).Length == 0, "trim accepts mixed-width legacy rows");

            var previous = Path.Combine(root, "previous.csv");
            File.WriteAllLines(previous,
                new[]
                {
                    "时间,引擎,模型,场景,题面tok,出tok,并发,轮数,TTFT中位ms,prefill中位tok/s,decode中位,decode最优,decodep95,投机接受,cache%,语料种子,备注,参数档,启动指纹",
                    row,
                }, new UTF8Encoding(true));
            Check(EnsureCurrentHistoryHeader(previous) &&
                  File.ReadAllLines(previous)[0] ==
                  "时间,引擎,模型,场景,题面tok,出tok,并发,轮数,TTFT中位ms,prefill中位tok/s,decode中位,decode最优,decodep95,投机接受,cache%,语料种子,备注,参数档,运行指纹,读数来源",
                  "previous 19-column header migrated");

            var empty = Path.Combine(root, "empty.csv");
            File.WriteAllText(empty, string.Empty);
            Check(EnsureCurrentHistoryHeader(empty) &&
                  File.ReadAllText(empty).StartsWith("时间,引擎,", StringComparison.Ordinal),
                  "empty CSV gets current header");

            var unknown = Path.Combine(root, "unknown.csv");
            File.WriteAllLines(unknown, new[] { "时间,引擎,未知列", row });
            Check(!EnsureCurrentHistoryHeader(unknown), "unknown header is not rewritten");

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
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    private static void Check(bool condition, string name)
    {
        if (!condition)
            throw new InvalidOperationException("BenchmarkRunner selftest failed: " + name);
    }
}
