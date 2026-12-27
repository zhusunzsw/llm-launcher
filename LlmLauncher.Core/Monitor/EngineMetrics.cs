using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using LlmLauncher.Data;

namespace LlmLauncher.Core;

/// <summary>引擎自报指标（<c>GET /metrics</c> JSON，strata 家族与 Basalt 都有）：后台线程每秒取一帧，UI 只读快照。
/// 只补 <see cref="SystemSampler"/> 拿不到的东西 —— 模型状态、上下文占用、专家缓存、加载进度、功耗上限，
/// 以及 PCIe 的代数/宽度（LHM 只出吞吐，不出 link 规格）。
/// PCIe/磁盘**速率**本机也能采（见 SystemSampler 的 Throughput 传感器），那边优先；
/// 这里留着是为了拿引擎侧的语义读数，不是速率的主来源。
/// （旧注释说「LHM 0.9.6 没有 Throughput 传感器」是错的 —— 0.9.6 的 SensorType.Throughput 实测出数。）
///
/// 两个引擎不是一个 schema，取法按「先每卡、再顶层」两级：
///   strata：功耗/PCIe 在 hardware 顶层（gpu_power_limit / gpu_pcie_gen / gpu_pcie_rx_mb …）；
///   Basalt：在 hardware.gpus[0]（power / power_limit / pcie_gen / pcie_width / pcie_rx_mb / pcie_tx_mb）。
/// 加载进度只有 Basalt 有（live.load，kind==weights 时才带 percent/gib）；
/// 专家总槽位 Basalt 在 engine.expert_total、落盘专家在 engine.spill（{experts,total,bytes}）。
/// 缺失一律 null，不用 0 顶替。
///
/// 请求失败（连不上 / 404 / 401 / 解析失败）一律把整帧置为不可用，
/// 瓷砖照常显示「—」，**绝不沿用上一帧**（死进程的读数不该留在屏幕上）。
/// <c>/metrics</c> 的 JSON 分支只在引擎设了 <c>--api-key</c> 时才要 Bearer（server.py 的 _authorized）；
/// 401 说明启动参数里的密钥与引擎不一致 —— 抛 UnauthorizedAccessException、消息写明「API key 被拒」，
/// 并与「端点不存在」分开：前者记进 <see cref="Snapshot.Error"/> 让面板照抄，后者只当没有读数。
/// 带上 Accept: application/json 是为了不走 Prometheus 文本分支。</summary>
public sealed class EngineMetrics : IDisposable
{
    /// <summary>一条已完成的请求（strata 家族的 <c>/metrics.requests[]</c>，最近 12 条，最新在前）。
    /// 其他引擎没有这张表 → <see cref="Snapshot.Requests"/> 为 null，面板整表降级而不是逐格「—」。</summary>
    public readonly record struct RequestRecord(
        DateTimeOffset StartedAt,
        double DurationS,
        string? Finish,
        long? PromptTokens,
        long? Reused,
        long? OutputTokens,
        double? PromptMs,
        double? DecodeTokSPerSec);

    /// <summary>一帧读数。null = 该项本次没有读数。</summary>
    public readonly record struct Snapshot(
        string? State,
        string? Phase,
        long? PromptRead,
        long? PromptTotal,
        long? PromptTokens,
        long? Generated,
        double? TokSPerSec,
        double? PrefillTokSPerSec,
        long? ReusedTokens,
        long? MaxTokens,
        long? MaxContext,
        double? LoadPercent,
        double? LoadGib,
        long? ExpertSlots,
        long? ExpertTotal,
        double? ExpertCacheMib,
        double? ExpertCacheFullMib,
        double? SpillMib,
        double? GpuPowerW,
        double? GpuPowerLimitW,
        int? PcieGen,
        int? PcieWidth,
        double? PcieRxMbs,
        double? PcieTxMbs,
        double? DiskReadMbs,
        double? DiskWriteMbs,
        bool Available,
        string? Error = null,
        IReadOnlyList<RequestRecord>? Requests = null)
    {
        public static readonly Snapshot None = default;
    }

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(2) };

    private readonly object _gate = new();
    private readonly ManualResetEventSlim _stop = new(false);
    private readonly Thread _thread;
    private readonly Uri _url;
    private readonly string? _apiKey;
    private readonly MetricsSchema _schema;
    private Snapshot _snap = Snapshot.None;

    public EngineMetrics(EngineEndpoint endpoint, string? apiKey, MetricsSchema schema)
    {
        if (schema == MetricsSchema.None)
            throw new ArgumentOutOfRangeException(nameof(schema), "metrics schema is disabled");
        _schema = schema;
        _url = endpoint.MetricsUri;
        _apiKey = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey;

        _thread = new Thread(Loop) { IsBackground = true, Name = "engine-metrics" };
        _thread.Start();
    }

    /// <summary>取最近一帧（不阻塞）。</summary>
    public Snapshot Read()
    {
        lock (_gate) return _snap;
    }

    private void Loop()
    {
        var wait = 1000;
        while (!_stop.IsSet)
        {
            Snapshot s;
            try
            {
                s = Fetch();
                wait = 1000;
            }
            catch (UnauthorizedAccessException ex)
            {
                // 401 不是「没有该端点」：把「密钥被拒」留在快照里，面板才不会被误导成引擎不提供 /metrics。
                s = Snapshot.None with { Error = ex.Message };
                wait = 5000;
            }
            catch (Exception ex)
            {
                // 能力声明了 schema 但端点失败：保留原因，退避到 5s，不假装“没有 /metrics”。
                s = Snapshot.None with { Error = ex.Message };
                wait = 5000;
            }

            lock (_gate) _snap = s;
            if (_stop.Wait(wait)) break;
        }
    }

    /// <summary>llama.cpp Prometheus 文本：只填有对应指标的项（瞬时速率、KV 占用），其余留 null，不编 0。</summary>
    private static Snapshot PrometheusSnapshot(string text)
    {
        var v = new Dictionary<string, double>(StringComparer.Ordinal);
        PrometheusProbe.ParseInto(text, v);
        double? M2(string name) => v.TryGetValue(name, out var x) ? x : null;
        long? L2(string name) => v.TryGetValue(name, out var x) ? (long)Math.Round(x) : null;
        return new Snapshot(
            State: null, Phase: null, PromptRead: null, PromptTotal: null,
            PromptTokens: L2(PrometheusProbe.KvTokens), Generated: null,
            TokSPerSec: M2(PrometheusProbe.PredGauge), PrefillTokSPerSec: M2(PrometheusProbe.PromptGauge),
            ReusedTokens: null,
            MaxTokens: null, MaxContext: null, LoadPercent: null, LoadGib: null,
            ExpertSlots: null, ExpertTotal: null, ExpertCacheMib: null, ExpertCacheFullMib: null,
            SpillMib: null, GpuPowerW: null, GpuPowerLimitW: null, PcieGen: null, PcieWidth: null,
            PcieRxMbs: null, PcieTxMbs: null, DiskReadMbs: null, DiskWriteMbs: null,
            Available: true, Error: null);
    }

    private Snapshot Fetch()
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, _url);
        req.Headers.Accept.ParseAdd("application/json");
        if (_apiKey != null) req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + _apiKey);

        using var resp = Http.Send(req);
        if (resp.StatusCode == HttpStatusCode.Unauthorized)
            throw new UnauthorizedAccessException("API key 被拒（/metrics 401），检查启动参数里的 --api-key");
        if (!resp.IsSuccessStatusCode) throw new HttpRequestException("HTTP " + (int)resp.StatusCode);

        // Prometheus 是文本端点（llama.cpp 家族，需 --metrics），走独立解析路径，不碰 JSON 分支。
        if (_schema == MetricsSchema.Prometheus)
            return PrometheusSnapshot(resp.Content.ReadAsStringAsync().GetAwaiter().GetResult());

        using var stream = resp.Content.ReadAsStream();
        using var doc = JsonDocument.Parse(stream);
        var root = doc.RootElement;

        var live = Obj(root, "live");
        var eng = Obj(root, "engine");
        var hw = Obj(root, "hardware");
        if (live.ValueKind != JsonValueKind.Object) throw new JsonException("no live block");
        // Basalt 的每卡读数在 hardware.gpus[0]（主卡在前）；strata 只有顶层字段 → 后者作回退。
        var gpu = default(JsonElement);
        if (_schema == MetricsSchema.Basalt)
        {
            var gpus = Arr(hw, "gpus");
            if (gpus.ValueKind == JsonValueKind.Array && gpus.GetArrayLength() > 0)
                gpu = gpus[0];
        }
        // 加载进度只有 Basalt 有；kind==wake（睡眠唤醒）时 percent/gib 没有意义。
        var load = Obj(live, "load");
        var weights = _schema == MetricsSchema.Basalt && Str(load, "kind") == "weights";
        var spill = Obj(eng, "spill");
        var reqs = Arr(root, "requests");

        return new Snapshot(
            State: Str(live, "state"),
            Phase: Str(live, "phase"),
            PromptRead: Int(live, "prompt_read"),
            PromptTotal: Int(live, "prompt_total"),
            PromptTokens: Int(live, "prompt_tokens"),
            Generated: Int(live, "generated"),
            TokSPerSec: Num(live, "tok_s"),
            PrefillTokSPerSec: Num(live, "prefill_tok_s_mean"),
            ReusedTokens: Int(live, "reused"),
            MaxTokens: Int(live, "max_tokens"),
            MaxContext: Int(eng, "max_context"),
            LoadPercent: weights ? Num(load, "percent") : null,
            LoadGib: weights ? Num(load, "gib") : null,
            ExpertSlots: Int(eng, "expert_slots"),
            ExpertTotal: Int(eng, "expert_total"),
            ExpertCacheMib: Num(eng, "expert_cache_mib"),
            ExpertCacheFullMib: Num(eng, "expert_cache_full_mib"),
            // spill 是 {experts,total,bytes}；bytes → MiB，null（无落盘）保持 null。
            SpillMib: Num(spill, "bytes") is { } sb ? sb / (1024.0 * 1024.0) : null,
            GpuPowerW: Num(gpu, "power"),
            GpuPowerLimitW: Num(gpu, "power_limit") ?? Num(hw, "gpu_power_limit"),
            PcieGen: IntOf(gpu, "pcie_gen") ?? IntOf(hw, "gpu_pcie_gen"),
            PcieWidth: IntOf(gpu, "pcie_width") ?? IntOf(hw, "gpu_pcie_width"),
            PcieRxMbs: Num(gpu, "pcie_rx_mb") ?? Num(hw, "gpu_pcie_rx_mb"),
            PcieTxMbs: Num(gpu, "pcie_tx_mb") ?? Num(hw, "gpu_pcie_tx_mb"),
            DiskReadMbs: Num(hw, "disk_read_mb"),
            DiskWriteMbs: Num(hw, "disk_write_mb"),
            Available: true,
            Requests: ReadRequests(reqs));
    }

    private static IReadOnlyList<RequestRecord>? ReadRequests(JsonElement array)
    {
        if (array.ValueKind != JsonValueKind.Array) return null;
        var list = new List<RequestRecord>(array.GetArrayLength());
        foreach (var r in array.EnumerateArray())
        {
            if (r.ValueKind != JsonValueKind.Object) continue;
            var seconds = Num(r, "time");
            list.Add(new RequestRecord(
                StartedAt: seconds is { } sec && sec > 0
                    ? DateTimeOffset.FromUnixTimeSeconds((long)sec).ToLocalTime()
                    : default,
                DurationS: Num(r, "duration_s") ?? 0,
                Finish: Str(r, "finish"),
                PromptTokens: Int(r, "prompt_tokens"),
                Reused: Int(r, "reused"),
                OutputTokens: Int(r, "output_tokens"),
                PromptMs: Num(r, "prompt_ms"),
                DecodeTokSPerSec: Num(r, "decode_tok_s")));
        }
        return list;
    }

    // ── JSON 取值：缺项 / 类型不符一律 null，不抛 ──

    private static JsonElement Arr(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object
        && parent.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v : default;

    private static JsonElement Obj(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object
        && parent.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object
            ? v : default;

    private static double? Num(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object
        && parent.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number
        && v.TryGetDouble(out var d) ? d : null;

    private static long? Int(JsonElement parent, string name) =>
        Num(parent, name) is { } d ? (long)Math.Round(d) : null;

    private static int? IntOf(JsonElement parent, string name) =>
        Num(parent, name) is { } d ? (int)Math.Round(d) : null;

    private static string? Str(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object
        && parent.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() : null;

    private int _disposed;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _stop.Set();
        // 线程仍在 Fetch/解析时不要提前释放 wait handle，否则后台线程可能抛 ObjectDisposedException。
        // Join 超时就留给 GC 回收句柄；重复 Dispose 由 _disposed 拦住。
        if (_thread.Join(3000)) _stop.Dispose();
    }
}
