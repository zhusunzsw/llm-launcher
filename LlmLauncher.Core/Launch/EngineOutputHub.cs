using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using LlmLauncher.Data;

namespace LlmLauncher.Core;

public sealed record EngineLogEntry(
    long RunId,
    long Seq,
    DateTimeOffset At,
    string Text,
    EngineLogLevel Level);

/// <summary>引擎控制台行的解析（IR-03：KV 容量属于启动日志，不属于测速模块）。</summary>
public static class EngineLogLines
{
    // 早期版本 ^ 锚定会被时间戳前缀打空，这里同样不锚定。
    private static readonly Regex RxCapacity = new(@"capacity\s*\|\s*KV ([\d,]+) tokens", RegexOptions.Compiled);

    /// <summary>NInfer 启动行 `capacity | KV 17,920 tokens, …` → 17920；其它行返回 null。</summary>
    public static int? ParseKvCapacity(string line)
    {
        var m = RxCapacity.Match(line);
        return m.Success && int.TryParse(m.Groups[1].Value.Replace(",", ""), out var kv) ? kv : null;
    }
}

public sealed record EngineLiveSnapshot(
    double? TokSPerSec,
    LiveGenParser.Freshness TokSFreshness,
    DateTime TokSAt,
    double? PrefillTokSPerSec,
    LiveGenParser.Freshness PrefillFreshness,
    DateTime PrefillAt,
    long? PrefillTokens,
    double? PrefillMs,
    double? DraftPct,
    double? DraftLength,
    long? DraftAccepted,
    long? DraftGenerated,
    LiveGenParser.Freshness DraftFreshness,
    double? LoadPercent,
    double? LoadGib,
    long? PromptRead,
    long? PromptTotal,
    long? Generated,
    double? ExpertCacheHitPct)
{
    public static EngineLiveSnapshot Empty { get; } = new(
        null, LiveGenParser.Freshness.None, default,
        null, LiveGenParser.Freshness.None, default, null, null,
        null, null, null, null, LiveGenParser.Freshness.None,
        null, null, null, null, null, null);
}

public sealed record EngineOutputSnapshot(
    long RunId,
    long FirstSeq,
    long LastSeq,
    int? KvCapacity,
    EngineLiveSnapshot Live,
    int TrimmedErrors = 0)
{
    public static EngineOutputSnapshot Empty { get; } = new(0, 0, 0, null, EngineLiveSnapshot.Empty);
}

/// <summary>Owns the bounded raw output of the current run and its single live parser.</summary>
public sealed class EngineOutputHub
{
    private const int DefaultCapacity = 2000;
    private const int TrimChunk = 200;

    private readonly object _gate = new();
    private readonly object _appendGate = new();
    private readonly int _capacity;
    private Session? _session;

    public event Action<long>? SessionChanged;
    public event Action<EngineLogEntry>? LineAdded;

    internal EngineOutputHub(int capacity = DefaultCapacity)
    {
        if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
        _capacity = capacity;
    }

    internal void BeginRun(ActiveRun run)
    {
        lock (_appendGate)
        {
            lock (_gate)
            {
                if (_session?.RunId == run.RunId) return;
                if (_session != null && run.RunId < _session.RunId) return;
                _session = new Session(
                    run.RunId,
                    run.Plan?.Capabilities.LogParser ?? LogParserFamily.None);
            }
            RaiseSessionChanged(run.RunId);
        }
    }

    internal void Append(long runId, string? line)
    {
        if (string.IsNullOrEmpty(line)) return;

        lock (_appendGate)
        {
            EngineLogEntry entry;
            lock (_gate)
            {
                var session = _session;
                if (session == null || session.RunId != runId) return;

                session.Live.Feed(line);
                session.KvCapacity ??= EngineLogLines.ParseKvCapacity(line);
                var seq = ++session.LastSeq;
                entry = new EngineLogEntry(runId, seq, DateTimeOffset.Now, line,
                                           LogClassify.ClassifyLevel(line));
                session.Lines.Add(entry);
                if (session.Lines.Count > _capacity)
                {
                    var drop = Math.Min(TrimChunk, session.Lines.Count - _capacity);
                    for (var i = 0; i < drop; i++)
                        if (session.Lines[i].Level == EngineLogLevel.Error) session.TrimmedErrors++;
                    session.Lines.RemoveRange(0, drop);
                }
            }
            RaiseLineAdded(entry);
        }
    }

    public EngineOutputSnapshot Snapshot()
    {
        lock (_gate)
        {
            var session = _session;
            if (session == null) return EngineOutputSnapshot.Empty;
            var live = session.Live;
            return new EngineOutputSnapshot(
                session.RunId, session.Lines.Count > 0 ? session.Lines[0].Seq : 0,
                session.LastSeq, session.KvCapacity,
                new EngineLiveSnapshot(
                    live.TokSPerSec, live.TokSFreshness, live.TokSAt,
                    live.PrefillTokSPerSec, live.PrefillFreshness, live.PrefillAt,
                    live.PrefillTokens, live.PrefillMs,
                    live.DraftPct, live.DraftLength, live.DraftAccepted, live.DraftGenerated, live.DraftFreshness,
                    live.LoadPercent, live.LoadGib, live.PromptRead, live.PromptTotal,
                    live.Generated, live.ExpertCacheHitPct), session.TrimmedErrors);
        }
    }

    public IReadOnlyList<EngineLogEntry> EntriesAfter(long runId, long seq)
    {
        lock (_gate)
        {
            var session = _session;
            if (session == null || session.RunId != runId || session.Lines.Count == 0)
                return Array.Empty<EngineLogEntry>();

            // IR-07：Seq 连续自增、裁剪只从头部丢，首行 Seq 就是保单 —— 不必从头 FindIndex。
            var first = session.Lines[0].Seq;
            if (seq < first) return session.Lines.GetRange(0, session.Lines.Count);
            var delta = seq - first;                 // seq ≥ first，差值非负，不会溢出
            if (delta >= session.Lines.Count - 1) return Array.Empty<EngineLogEntry>();
            var start = (int)delta + 1;
            return session.Lines.GetRange(start, session.Lines.Count - start);
        }
    }

    private void RaiseSessionChanged(long runId)
    {
        var handlers = SessionChanged;
        if (handlers == null) return;
        foreach (Action<long> handler in handlers.GetInvocationList())
        {
            try { handler(runId); }
            catch { }
        }
    }

    private void RaiseLineAdded(EngineLogEntry entry)
    {
        var handlers = LineAdded;
        if (handlers == null) return;
        foreach (Action<EngineLogEntry> handler in handlers.GetInvocationList())
        {
            try { handler(entry); }
            catch { }
        }
    }

    internal static void RunSelfTest()
    {
        var plan = new LaunchPlan
        {
            EngineName = "selftest",
            EngineDisplay = "selftest",
            ModelDisplay = "selftest",
            ModelPath = "model",
            ModelFormat = "bin",
            BinaryPath = "engine",
            WorkingDirectory = ".",
            Arguments = Array.Empty<string>(),
            Environment = new Dictionary<string, string>(),
            DisplayCommand = "engine model",
            LogCommand = "engine model",
            LaunchFingerprint = "selftest",
            Capabilities = EngineCapabilities.Create(
                "bin", string.Empty, string.Empty, null, string.Empty, null, "/", null, null),
        };
        var first = new ActiveRun(1, RunState.Starting, plan, null, null, false, null);
        var hub = new EngineOutputHub(3);
        var sessions = 0;
        var delivered = 0;
        hub.SessionChanged += _ => sessions++;
        hub.LineAdded += _ => throw new InvalidOperationException("subscriber failure");
        hub.LineAdded += _ => delivered++;

        hub.BeginRun(first);
        hub.Append(1, "capacity | KV 17,920 tokens");
        hub.Append(1, "warning");
        hub.Append(1, " ready");
        var snapshot = hub.Snapshot();
        Check(snapshot.RunId == 1 && snapshot.LastSeq == 3, "current session snapshot");
        Check(snapshot.KvCapacity == 17920, "capacity parsed once");
        Check(hub.EntriesAfter(1, 0).Count == 3, "entries replayed");
        Check(hub.EntriesAfter(1, 0)[1].Level == EngineLogLevel.Warn, "level classified once");
        Check(hub.EntriesAfter(1, 1).Count == 2 && hub.EntriesAfter(1, 1)[0].Seq == 2, "entries after seq arithmetic");
        Check(hub.EntriesAfter(1, 99).Count == 0, "entries after last seq");

        hub.Append(1, "error");
        var bounded = hub.EntriesAfter(1, 0);
        Check(bounded.Count == 3 && bounded[0].Seq == 2 && hub.Snapshot().FirstSeq == 2,
              "ring buffer bounded");

        var trimmer = new EngineOutputHub(2);
        trimmer.BeginRun(first with { RunId = 4 });
        trimmer.Append(4, "error");
        trimmer.Append(4, "info");
        trimmer.Append(4, "info");
        Check(trimmer.Snapshot().TrimmedErrors == 1, "trimmed errors counted");
        Check(delivered == 4, "one subscriber failure isolated");

        hub.Append(9, "stale");
        Check(hub.Snapshot().LastSeq == 4, "old run rejected");
        hub.BeginRun(first with { RunId = 2, State = RunState.Running });
        Check(sessions == 2 && hub.Snapshot().RunId == 2 && hub.Snapshot().LastSeq == 0,
              "new session starts empty");
        Check(hub.EntriesAfter(1, 0).Count == 0, "old entries unavailable");
        hub.BeginRun(first);
        Check(hub.Snapshot().RunId == 2, "older session ignored");

        var ordered = new EngineOutputHub(8);
        var order = new List<long>();
        var orderGate = new object();
        ordered.BeginRun(first with { RunId = 3 });
        ordered.LineAdded += e => { lock (orderGate) order.Add(e.Seq); };
        System.Threading.Tasks.Parallel.Invoke(
            () => ordered.Append(3, "first"),
            () => ordered.Append(3, "second"));
        Check(order.Count == 2 && order[0] == 1 && order[1] == 2, "line dispatch preserves seq order");
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("EngineOutputHub selftest failed: " + name);
    }

    private sealed class Session
    {
        internal Session(long runId, LogParserFamily parserFamily)
        {
            RunId = runId;
            Live = new LiveGenParser(parserFamily);
        }

        internal long RunId { get; }
        internal LiveGenParser Live { get; }
        internal List<EngineLogEntry> Lines { get; } = new();
        internal long LastSeq { get; set; }
        internal int? KvCapacity { get; set; }
        internal int TrimmedErrors { get; set; }
    }
}
