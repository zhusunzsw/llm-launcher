using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading;

namespace LlmLauncher.Core;

/// <summary>引擎自报指标（strata 的 <c>GET /metrics</c> JSON）：后台线程每秒取一帧，UI 只读快照。
/// 只补 <see cref="SystemSampler"/> 拿不到的东西 —— 模型状态、上下文占用、专家缓存、功耗上限，
/// 以及 PCIe 的代数/宽度（LHM 只出吞吐，不出 link 规格）。
/// PCIe/磁盘**速率**本机也能采（见 SystemSampler 的 Throughput 传感器），那边优先；
/// 这里留着是为了拿引擎侧的语义读数，不是速率的主来源。
/// （旧注释说「LHM 0.9.6 没有 Throughput 传感器」是错的 —— 0.9.6 的 SensorType.Throughput 实测出数。）
///
/// 端点只在 strata 家族有：请求失败（连不上 / 404 / 解析失败）一律把整帧置为不可用，
/// 瓷砖照常显示「—」，**绝不沿用上一帧**（死进程的读数不该留在屏幕上）。
/// <c>/metrics</c> 的 JSON 分支只在引擎设了 <c>--api-key</c> 时才要 Bearer（server.py 的 _authorized）；
/// 带上 Accept: application/json 是为了不走 Prometheus 文本分支。</summary>
public sealed class EngineMetrics : IDisposable
{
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
        long? MaxTokens,
        long? MaxContext,
        long? ExpertSlots,
        double? ExpertCacheMib,
        double? ExpertCacheFullMib,
        double? GpuPowerLimitW,
        int? PcieGen,
        int? PcieWidth,
        double? PcieRxMbs,
        double? PcieTxMbs,
        double? DiskReadMbs,
        double? DiskWriteMbs,
        bool Available)
    {
        public static readonly Snapshot None = default;
    }

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(2) };

    private readonly object _gate = new();
    private readonly ManualResetEventSlim _stop = new(false);
    private readonly Thread _thread;
    private readonly Uri _url;
    private readonly string? _apiKey;
    private Snapshot _snap = Snapshot.None;

    public EngineMetrics(string host, int port, string? apiKey)
    {
        // 0.0.0.0 / :: 是「监听全部网卡」，本机连不上这两个地址，换回环；
        // 含冒号的 IPv6 字面量必须加方括号，否则端口会被解析成路径的一部分（与 LaunchProbe.WebUiUrl 同规矩）。
        var h = host is "0.0.0.0" or "::" or "[::]" ? "127.0.0.1" : host;
        if (h.Contains(':') && !h.StartsWith('[')) h = "[" + h + "]";
        _url = new Uri($"http://{h}:{port}/metrics");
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
            catch (Exception)
            {
                // 非 strata 引擎根本没有这个端点：别每秒撞一次，退避到 5s。
                s = Snapshot.None;
                wait = 5000;
            }

            lock (_gate) _snap = s;
            if (_stop.Wait(wait)) break;
        }
    }

    private Snapshot Fetch()
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, _url);
        req.Headers.Accept.ParseAdd("application/json");
        if (_apiKey != null) req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + _apiKey);

        using var resp = Http.Send(req);
        if (!resp.IsSuccessStatusCode) throw new HttpRequestException("HTTP " + (int)resp.StatusCode);

        using var stream = resp.Content.ReadAsStream();
        using var doc = JsonDocument.Parse(stream);
        var root = doc.RootElement;

        var live = Obj(root, "live");
        var eng = Obj(root, "engine");
        var hw = Obj(root, "hardware");
        if (live.ValueKind != JsonValueKind.Object) throw new JsonException("no live block");

        return new Snapshot(
            State: Str(live, "state"),
            Phase: Str(live, "phase"),
            PromptRead: Int(live, "prompt_read"),
            PromptTotal: Int(live, "prompt_total"),
            PromptTokens: Int(live, "prompt_tokens"),
            Generated: Int(live, "generated"),
            TokSPerSec: Num(live, "tok_s"),
            PrefillTokSPerSec: Num(live, "prefill_tok_s_mean"),
            MaxTokens: Int(live, "max_tokens"),
            MaxContext: Int(eng, "max_context"),
            ExpertSlots: Int(eng, "expert_slots"),
            ExpertCacheMib: Num(eng, "expert_cache_mib"),
            ExpertCacheFullMib: Num(eng, "expert_cache_full_mib"),
            GpuPowerLimitW: Num(hw, "gpu_power_limit"),
            PcieGen: IntOf(hw, "gpu_pcie_gen"),
            PcieWidth: IntOf(hw, "gpu_pcie_width"),
            PcieRxMbs: Num(hw, "gpu_pcie_rx_mb"),
            PcieTxMbs: Num(hw, "gpu_pcie_tx_mb"),
            DiskReadMbs: Num(hw, "disk_read_mb"),
            DiskWriteMbs: Num(hw, "disk_write_mb"),
            Available: true);
    }

    // ── JSON 取值：缺项 / 类型不符一律 null，不抛 ──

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

    public void Dispose()
    {
        _stop.Set();
        _thread.Join(3000);
        _stop.Dispose();
    }
}
