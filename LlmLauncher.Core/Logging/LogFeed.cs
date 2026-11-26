using System;
using System.Collections.Generic;
using System.Threading;

namespace LlmLauncher.Core;

/// <summary>一次 flush 的账：本批新进窗口的可见行 + 因超窗被裁掉的行数（按最旧优先）。</summary>
public readonly record struct LogAppendResult(
    IReadOnlyList<EngineLogEntry> Added,
    int Trimmed)
{
    public bool HasChanges => Added.Count > 0 || Trimmed > 0;
}

/// <summary>
/// 日志窗口簿记（IR-10）：游标、等级过滤、2000 行窗口与计数全在这里，UI 只负责把
/// <see cref="LogAppendResult.Added"/> 映射成控件行、按 <see cref="LogAppendResult.Trimmed"/> 删头。
/// 除 Pending 标记外，所有成员只在 UI 线程调用。
/// </summary>
public sealed class LogFeed
{
    /// <summary>与 <see cref="EngineOutputHub"/> 的环形缓冲同宽：UI 窗口不会比源更小。</summary>
    public const int MaxVisibleLines = 2000;

    /// <summary>一次裁 200 行，而不是每进一行裁一行（避免 ObservableCollection 抖动）。</summary>
    public const int TrimChunk = 200;

    private readonly List<EngineLogEntry> _visible = new();
    private int _filter;
    private int _pending;
    private long _startSeq;

    /// <summary>已消费到的引擎行序号：下一批从 Seq &gt; Cursor 开始。</summary>
    public long Cursor { get; private set; }

    public int VisibleCount => _visible.Count;

    /// <summary>窗口内最早 / 最新的可见行序号；空窗口为 null。</summary>
    public long? FirstVisibleSeq => _visible.Count == 0 ? null : _visible[0].Seq;

    public long? LastVisibleSeq => _visible.Count == 0 ? null : _visible[^1].Seq;

    public int WarningCount { get; private set; }

    public int ErrorCount { get; private set; }

    /// <summary>是否曾把错误行裁出窗口（IR-04：跳错要能区分「没有」与「已滚出」）。</summary>
    public bool TrimmedErrors { get; private set; }

    /// <summary>0=全部，1=警告+错误，2=仅错误；切换后由调用方 Restart() 重建投影。</summary>
    public int Filter
    {
        get => _filter;
        set => _filter = value;
    }

    /// <summary>日志线程只置位；UI 定时器每次消费一次。</summary>
    public void MarkPending() => Interlocked.Exchange(ref _pending, 1);

    public bool ConsumePending() => Interlocked.Exchange(ref _pending, 0) != 0;

    /// <summary>换会话：从该会话首行重新投影，窗口与计数清零。</summary>
    public void Start(long firstSeq)
    {
        _startSeq = firstSeq;
        Cursor = Math.Max(0, firstSeq - 1);
        ResetProjection();
    }

    /// <summary>原地重建（切过滤档 / 重放历史）：游标回到本次会话起点之前。</summary>
    public void Restart()
    {
        Cursor = Math.Max(0, _startSeq - 1);
        ResetProjection();
    }

    /// <summary>清屏：把起点挪到当前末行，之后的 flush 只显示新行。</summary>
    public void Clear(long lastSeq)
    {
        _startSeq = lastSeq;
        Cursor = lastSeq;
        ResetProjection();
    }

    /// <summary>消费一批引擎行（游标无条件前进，过滤只决定是否进窗口），最后统一裁剪一次。</summary>
    public LogAppendResult Append(IReadOnlyList<EngineLogEntry> entries)
    {
        List<EngineLogEntry>? added = null;
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            Cursor = entry.Seq;
            if (!PassesFilter(entry.Level)) continue;
            (added ??= new List<EngineLogEntry>()).Add(entry);
            _visible.Add(entry);
            if (entry.Level == EngineLogLevel.Warn) WarningCount++;
            else if (entry.Level == EngineLogLevel.Error) ErrorCount++;
        }

        var trimmed = 0;
        while (_visible.Count > MaxVisibleLines)
        {
            var n = Math.Min(TrimChunk, _visible.Count - MaxVisibleLines);
            for (var i = 0; i < n; i++)
            {
                var first = _visible[0];
                if (first.Level == EngineLogLevel.Warn) WarningCount--;
                else if (first.Level == EngineLogLevel.Error) { ErrorCount--; TrimmedErrors = true; }
                _visible.RemoveAt(0);
            }
            trimmed += n;
        }

        return new LogAppendResult(added is null ? Array.Empty<EngineLogEntry>() : added, trimmed);
    }

    public bool PassesFilter(EngineLogLevel level) => _filter switch
    {
        1 => level is EngineLogLevel.Warn or EngineLogLevel.Error,
        2 => level == EngineLogLevel.Error,
        _ => true,
    };

    private void ResetProjection()
    {
        _visible.Clear();
        WarningCount = 0;
        ErrorCount = 0;
        TrimmedErrors = false;
    }

    /// <summary>IR-10 自检：2500 行进 2000 行窗、保留尾部、计数与全量重算一致。</summary>
    public static void RunSelfTest()
    {
        static void Check(bool ok, string name)
        {
            if (!ok) throw new InvalidOperationException("LogFeed selftest failed: " + name);
        }

        static bool Passes(EngineLogLevel level, int filter) => filter switch
        {
            1 => level is EngineLogLevel.Warn or EngineLogLevel.Error,
            2 => level == EngineLogLevel.Error,
            _ => true,
        };

        static (int Count, int Warn, int Error) Recompute(List<EngineLogEntry> entries, int filter)
        {
            var passed = new List<EngineLogEntry>();
            foreach (var entry in entries)
            {
                if (Passes(entry.Level, filter)) passed.Add(entry);
            }
            var start = Math.Max(0, passed.Count - MaxVisibleLines);
            var warn = 0;
            var error = 0;
            for (var i = start; i < passed.Count; i++)
            {
                if (passed[i].Level == EngineLogLevel.Warn) warn++;
                else if (passed[i].Level == EngineLogLevel.Error) error++;
            }
            return (passed.Count, warn, error);
        }

        var entries = new List<EngineLogEntry>(2500);
        for (var seq = 1; seq <= 2500; seq++)
        {
            var level = seq % 10 == 0 ? EngineLogLevel.Error
                : seq % 5 == 0 ? EngineLogLevel.Warn
                : seq % 7 == 0 ? EngineLogLevel.Ok
                : EngineLogLevel.Info;
            entries.Add(new EngineLogEntry(7, seq, DateTimeOffset.UnixEpoch.AddSeconds(seq), "line " + seq, level));
        }

        var feed = new LogFeed();
        feed.Start(1);
        feed.MarkPending();
        Check(feed.ConsumePending(), "pending flag set");
        Check(!feed.ConsumePending(), "pending flag consumed once");

        var whole = feed.Append(entries);
        Check(whole.Added.Count == 2500 && whole.Trimmed == 500, "2500 lines -> trim 500");
        Check(feed.VisibleCount == LogFeed.MaxVisibleLines, "window holds 2000");
        Check(feed.FirstVisibleSeq == 501 && feed.LastVisibleSeq == 2500, "trim keeps the tail");
        Check(feed.Cursor == 2500, "cursor at last consumed seq");
        var expected = Recompute(entries, 0);
        Check(feed.WarningCount == expected.Warn && feed.ErrorCount == expected.Error,
            "unfiltered counts match full recomputation");
        Check(feed.TrimmedErrors, "trimming an error sets TrimmedErrors");

        // 两批 flush 与一批等价：先 2000 行（不裁），再 500 行（裁 500）。
        var split = new LogFeed();
        split.Start(1);
        split.Append(entries.GetRange(0, 2000));
        Check(split.VisibleCount == 2000 && split.TrimmedErrors == false, "full window needs no trim");
        var rest = split.Append(entries.GetRange(2000, 500));
        Check(rest.Trimmed == 500 && split.FirstVisibleSeq == 501, "second flush trims to the same tail");

        // 过滤档：窗口只裁可见行，计数与「过滤后重算、只留尾部 2000」一致。
        foreach (var filter in new[] { 1, 2 })
        {
            var filtered = new LogFeed { Filter = filter };
            filtered.Start(1);
            filtered.Append(entries);
            var want = Recompute(entries, filter);
            Check(filtered.VisibleCount == Math.Min(want.Count, MaxVisibleLines),
                "filter " + filter + " window matches full recomputation");
            Check(filtered.WarningCount == want.Warn && filtered.ErrorCount == want.Error,
                "filter " + filter + " counts match full recomputation");
        }

        // 过滤后仍超过 2000 行时也要裁尾部：全警告 2500 行 → 留 2000、裁 500。
        var allWarn = new List<EngineLogEntry>(2500);
        for (var seq = 1; seq <= 2500; seq++)
            allWarn.Add(new EngineLogEntry(7, seq, DateTimeOffset.UnixEpoch.AddSeconds(seq), "warn " + seq, EngineLogLevel.Warn));
        var heavy = new LogFeed { Filter = 1 };
        heavy.Start(1);
        var heavyBatch = heavy.Append(allWarn);
        Check(heavyBatch.Trimmed == 500 && heavy.WarningCount == 2000 && heavy.FirstVisibleSeq == 501,
            "filtered window trims to the tail too");
    }
}
