using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace LlmLauncher.Core;

internal sealed record BenchTrendPoint(DateTime At, double DecodeMedian);

/// <summary>bench-history.csv 的唯一 schema、迁移、追加、裁剪和趋势读取入口。</summary>
internal static class BenchHistoryStore
{
    internal const string HistoryHeader =
        "时间,引擎,模型,场景,题面tok,出tok,并发,轮数,TTFT中位ms,prefill中位tok/s,decode中位,decode最优,decodep95,投机接受,cache%,语料种子,备注,参数档,运行指纹,读数来源";
    internal const string Legacy17Header =
        "时间,引擎,模型,场景,题面tok,出tok,并发,轮数,TTFT中位ms,prefill中位tok/s,decode中位,decode最优,decodep95,投机接受,cache%,语料种子,备注";
    internal const string Legacy19Header =
        "时间,引擎,模型,场景,题面tok,出tok,并发,轮数,TTFT中位ms,prefill中位tok/s,decode中位,decode最优,decodep95,投机接受,cache%,语料种子,备注,参数档,启动指纹";

    internal static bool EnsureHeader(string path)
    {
        try
        {
            var lines = File.ReadAllLines(path);
            if (lines.Length == 0 || lines.All(string.IsNullOrWhiteSpace))
            {
                File.WriteAllLines(path, new[] { HistoryHeader }, new UTF8Encoding(true));
                return true;
            }
            if (lines[0] == HistoryHeader) return true;
            if (lines[0] != Legacy17Header && lines[0] != Legacy19Header) return false;
            lines[0] = HistoryHeader;
            File.WriteAllLines(path, lines, new UTF8Encoding(true));
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal static bool Append(
        string path,
        BenchOptions options,
        IReadOnlyList<BenchScenarioResult> rows,
        int seed,
        Action<string>? log)
    {
        var real = rows.Where(r => !r.Cancelled).ToList();
        if (real.Count != rows.Count)
            log?.Invoke($"[历史] 跳过 {rows.Count - real.Count} 个未跑完（已取消）的场景行");
        if (real.Count == 0) return true;

        try
        {
            var newFile = !File.Exists(path);
            if (!newFile && !EnsureHeader(path))
            {
                log?.Invoke("[历史] 表头无法识别，未追加本次结果：" + path);
                return false;
            }

            var stamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
            using (var writer = new StreamWriter(path, append: true, new UTF8Encoding(true)))
            {
                if (newFile) writer.WriteLine(HistoryHeader);
                foreach (var row in real)
                {
                    writer.WriteLine(string.Join(",",
                        Csv(stamp),
                        Csv(options.EngineDisplay), Csv(options.ModelDisplay), Csv(row.Name),
                        Num(row.PromptTokens),
                        Num(row.CompletionMed >= 0 ? row.CompletionMed : row.OutTokens),
                        Num(row.Concurrency), Num(row.Rounds),
                        F(row.TtftMed), F(row.PrefillMed), F(row.DecodeMed), F(row.DecodeBest), F(row.DecodeP95),
                        Csv(row.SpecAccepted), F(row.CachePct < 0 ? -1 : row.CachePct), Num(seed),
                        Csv(row.Failed ? "失败：" + row.Error : row.Notes),
                        Csv(options.ParameterTier), Csv(options.HistoryFingerprint), Csv(row.Source)));
                }
            }

            log?.Invoke($"历史已追加到 {path}");
            if (options.HistoryRuns > 0)
            {
                var error = Trim(path, options.HistoryRuns);
                if (error.Length > 0) log?.Invoke("[历史] 裁剪失败：" + error);
            }
            return true;
        }
        catch (Exception ex)
        {
            log?.Invoke("历史 CSV 写入失败：" + ex.Message);
            return false;
        }

        static string Csv(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";
        static string Num(double value) => value < 0 ? "" : value.ToString("0", CultureInfo.InvariantCulture);
        static string F(double value) => value < 0 ? "" : value.ToString("F1", CultureInfo.InvariantCulture);
    }

    internal static IReadOnlyList<BenchTrendPoint> ReadTrend(
        string path,
        string engine,
        string model,
        string scenario,
        string fingerprint,
        string source)
    {
        var byStamp = new Dictionary<string, BenchTrendPoint>(StringComparer.Ordinal);
        if (!File.Exists(path) || !EnsureHeader(path)) return Array.Empty<BenchTrendPoint>();

        foreach (var line in File.ReadLines(path).Skip(1))
        {
            var cells = SplitCsv(line);
            if (cells.Count < 20) continue;
            if (!DateTime.TryParseExact(cells[0], "yyyy-MM-dd HH:mm:ss.fff",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)) continue;
            if (cells[1] != engine || cells[2] != model || cells[3] != scenario) continue;
            if (cells[18] != fingerprint || cells[19] != source) continue;
            if (!double.TryParse(cells[10], NumberStyles.Float, CultureInfo.InvariantCulture, out var decode) ||
                decode <= 0) continue;
            byStamp[cells[0]] = new BenchTrendPoint(at, decode);
        }
        return byStamp.Values.OrderBy(x => x.At).ToArray();
    }

    internal static string Trim(string path, int keepRuns)
    {
        if (keepRuns <= 0 || !File.Exists(path)) return string.Empty;
        try
        {
            var lines = File.ReadAllLines(path);
            if (lines.Length == 0) return string.Empty;

            var data = new List<(string Stamp, string Line)>();
            var runOrder = new List<string>();
            foreach (var line in lines.Skip(1))
            {
                var raw = StampOf(line);
                if (raw.Length == 0) continue;
                var stamp = NormalizeStamp(raw);
                if (!runOrder.Contains(stamp)) runOrder.Add(stamp);
                data.Add((stamp, line));
            }

            var ordered = runOrder.Select((stamp, index) => new
                {
                    Stamp = stamp,
                    Index = index,
                    At = ParseStamp(stamp),
                })
                .OrderBy(x => x.At ?? DateTime.MinValue)
                .ThenBy(x => x.Index)
                .Select(x => x.Stamp)
                .ToList();
            var keep = new HashSet<string>(ordered.Skip(Math.Max(0, ordered.Count - keepRuns)));

            var output = new List<string>(data.Count + 1) { lines[0] };
            foreach (var (stamp, line) in data)
            {
                if (!keep.Contains(stamp)) continue;
                output.Add(stamp == StampOf(line) ? line : ReplaceFirstField(line, stamp));
            }
            File.WriteAllLines(path, output, new UTF8Encoding(true));
            return string.Empty;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    internal static List<string> SplitCsv(string line)
    {
        var cells = new List<string>();
        var sb = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (quoted)
            {
                if (ch == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                    else quoted = false;
                }
                else sb.Append(ch);
            }
            else if (ch == '"') quoted = true;
            else if (ch == ',') { cells.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(ch);
        }
        cells.Add(sb.ToString());
        return cells;
    }

    internal static void RunSelfTest()
    {
        var root = Path.Combine(Path.GetTempPath(), "llm-history-selftest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var legacy = Path.Combine(root, "legacy.csv");
            const string legacyRow =
                "\"2026-01-01 00:00:00.000\",\"engine\",\"model\",\"scene\",1,2,1,1,3,4,5,6,7,\"\",0,8,\"ok\"";
            File.WriteAllLines(legacy, new[] { Legacy17Header, legacyRow }, new UTF8Encoding(true));
            Check(EnsureHeader(legacy), "legacy header migrated");
            Check(File.ReadAllLines(legacy)[1] == legacyRow, "legacy row preserved");

            var unknown = Path.Combine(root, "unknown.csv");
            File.WriteAllText(unknown, "时间,引擎,未知\n");
            Check(!EnsureHeader(unknown), "unknown header rejected");

            var trend = Path.Combine(root, "trend.csv");
            File.WriteAllLines(trend, new[]
            {
                HistoryHeader,
                "\"2026-01-01 00:00:00.000\",\"e\",\"m\",\"s\",1,2,1,1,3,4,5,6,7,\"\",0,8,\"ok\",\"p\",\"fp\",\"src\"",
                "\"2026-01-02 00:00:00.000\",\"e\",\"m\",\"s\",1,2,1,1,3,4,6,7,8,\"\",0,8,\"ok\",\"p\",\"fp\",\"src\"",
            }, new UTF8Encoding(true));
            var points = ReadTrend(trend, "e", "m", "s", "fp", "src");
            Check(points.Count == 2 && points[1].DecodeMedian == 6, "trend filters current schema");
            Check(SplitCsv("\"a,b\",\"c\"\"d\"").SequenceEqual(new[] { "a,b", "c\"d" }), "csv parser");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    private static string NormalizeStamp(string raw)
    {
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

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("BenchHistoryStore selftest failed: " + name);
    }
}
