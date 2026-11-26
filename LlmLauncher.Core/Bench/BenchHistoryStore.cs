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
        "时间,引擎,模型,场景,题面tok,出tok,并发,轮数,TTFT中位ms,prefill中位tok/s,decode中位,decode最优,decodep95,投机接受,cache%,语料种子,备注,参数档,运行指纹,读数来源,decode均值,decode标准差,冷/热,ITL中位ms,ITL p95ms,TPOT中位ms,E2E中位ms,矩阵快照";
    /// <summary>BO-01 前的 20 列旧头：迁移白名单成员（旧数据行原样保留，仍可参与趋势）。</summary>
    internal const string Legacy20Header =
        "时间,引擎,模型,场景,题面tok,出tok,并发,轮数,TTFT中位ms,prefill中位tok/s,decode中位,decode最优,decodep95,投机接受,cache%,语料种子,备注,参数档,运行指纹,读数来源";
    internal const string Legacy17Header =
        "时间,引擎,模型,场景,题面tok,出tok,并发,轮数,TTFT中位ms,prefill中位tok/s,decode中位,decode最优,decodep95,投机接受,cache%,语料种子,备注";
    internal const string Legacy19Header =
        "时间,引擎,模型,场景,题面tok,出tok,并发,轮数,TTFT中位ms,prefill中位tok/s,decode中位,decode最优,decodep95,投机接受,cache%,语料种子,备注,参数档,启动指纹";

    internal static bool EnsureHeader(string path)
    {
        try
        {
            var first = ReadFirstLine(path);
            if (first == HistoryHeader) return true;
            if (string.IsNullOrWhiteSpace(first))
            {
                var lines = File.ReadAllLines(path);
                if (lines.Length == 0 || lines.All(string.IsNullOrWhiteSpace))
                {
                    File.WriteAllLines(path, new[] { HistoryHeader }, new UTF8Encoding(true));
                    return true;
                }
                return false;
            }
            if (first != Legacy17Header && first != Legacy19Header && first != Legacy20Header) return false;
            var all = File.ReadAllLines(path);
            all[0] = HistoryHeader;
            File.WriteAllLines(path, all, new UTF8Encoding(true));
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>只读首行（自动识别 BOM；空文件返回 null）——表头判断不该整读历史文件。</summary>
    private static string? ReadFirstLine(string path)
    {
        using var reader = new StreamReader(path, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadLine();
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
                    row.Stamp = stamp;
                    writer.WriteLine(string.Join(",",
                        Csv(stamp),
                        Csv(options.EngineDisplay), Csv(options.ModelDisplay), Csv(row.Name),
                        Num(row.PromptTokens),
                        Num(row.CompletionMed >= 0 ? row.CompletionMed : row.OutTokens),
                        Num(row.Concurrency), Num(row.Rounds),
                        F(row.TtftMed), F(row.PrefillMed), F(row.DecodeMed), F(row.DecodeBest), F(row.DecodeP95),
                        Csv(row.SpecAccepted), F(row.CachePct < 0 ? -1 : row.CachePct), Num(seed),
                        Csv(row.Failed ? "失败：" + row.Error : row.Notes),
                        Csv(options.ParameterTier), Csv(options.HistoryFingerprint), Csv(row.Source),
                        F(row.DecodeMean), F(row.DecodeStd), Csv(row.ColdStart),
                        F(row.ItlP50Med), F(row.ItlP95Med), F(row.TpotMed), F(row.E2eMed),
                        Csv(row.MatrixSnapshot)));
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

        static string Csv(string s)
        {
            s = s.Replace("\r", " ").Replace("\n", " ");   // 换行会伪造出 CSV 新行
            if (s.Length > 0 && (s[0] == '=' || s[0] == '+' || s[0] == '-' || s[0] == '@'))
                s = "'" + s;                               // Excel 公式注入防护
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }
        static string Num(double value) => value < 0 ? "" : value.ToString("0", CultureInfo.InvariantCulture);
        static string F(double value) => value < 0 ? "" : value.ToString("F1", CultureInfo.InvariantCulture);
    }

    internal static IReadOnlyList<BenchTrendPoint> ReadTrend(
        string path,
        string engine,
        string model,
        string scenario,
        string fingerprint,
        string source,
        bool excludeCold = true)
    {
        var byStamp = new Dictionary<string, BenchTrendPoint>(StringComparer.Ordinal);
        if (!File.Exists(path) || !EnsureHeader(path)) return Array.Empty<BenchTrendPoint>();

        foreach (var line in File.ReadLines(path).Skip(1))
        {
            var cells = SplitCsv(line);
            if (cells.Count < 20) continue;
            if (excludeCold && cells.Count > 22 && cells[22] == "冷") continue;   // 引擎启动后首跑，读数不稳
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

    /// <summary>BO-05：同一场景、早于 <paramref name="beforeStamp"/> 的最近一次运行。
    /// 旧 20 列行没有矩阵快照列 → Snapshot 为空串，调用方要自己给「上次行没有快照」的说法。</summary>
    internal static (string Stamp, string Fingerprint, string Snapshot)? PreviousRun(
        string path, string engine, string model, string scenario, string beforeStamp)
    {
        if (!File.Exists(path) || !EnsureHeader(path)) return null;
        string bestStamp = "";
        (string Stamp, string Fingerprint, string Snapshot)? best = null;
        foreach (var line in File.ReadLines(path).Skip(1))
        {
            var cells = SplitCsv(line);
            if (cells.Count < 20) continue;
            if (cells[1] != engine || cells[2] != model || cells[3] != scenario) continue;
            if (string.CompareOrdinal(cells[0], beforeStamp) >= 0) continue;
            if (string.CompareOrdinal(cells[0], bestStamp) <= 0) continue;
            bestStamp = cells[0];
            best = (cells[0], cells[18], cells.Count >= 28 ? cells[^1] : "");   // 矩阵快照永远是最后一列
        }
        return best;
    }

    /// <summary>BO-05：逐字段比较矩阵快照（"级=Fast,出=512"），只列不同项：「键 旧 → 新」，
    /// 一方没有的键标「新增/消失」。比较对象是 BO-00 就随行落盘的矩阵快照列。</summary>
    internal static IReadOnlyList<string> DiffMatrixSnapshot(string previous, string current)
    {
        static Dictionary<string, string> Parse(string s)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var part in s.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                var at = part.IndexOf('=');
                if (at <= 0) continue;
                map[part[..at].Trim()] = part[(at + 1)..].Trim();
            }
            return map;
        }
        var a = Parse(previous);
        var b = Parse(current);
        var diffs = new List<string>();
        foreach (var (key, oldValue) in a)
        {
            if (!b.TryGetValue(key, out var newValue)) { diffs.Add($"{key} 消失（{oldValue}）"); continue; }
            if (!string.Equals(oldValue, newValue, StringComparison.Ordinal))
                diffs.Add($"{key} {oldValue} → {newValue}");
        }
        foreach (var (key, newValue) in b)
            if (!a.ContainsKey(key)) diffs.Add($"{key} 新增（{newValue}）");
        return diffs;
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

            var legacy20 = Path.Combine(root, "legacy20.csv");
            File.WriteAllLines(legacy20, new[] { Legacy20Header, legacyRow }, new UTF8Encoding(true));
            Check(EnsureHeader(legacy20), "legacy 20-col header migrated");
            Check(File.ReadAllLines(legacy20)[0] == HistoryHeader && File.ReadAllLines(legacy20)[1] == legacyRow,
                "legacy 20-col row preserved");

            var opts = new BenchOptions { EngineDisplay = "e", ModelDisplay = "m", HistoryFingerprint = "fp", HistoryRuns = 0 };
            var injectRow = new BenchScenarioResult
            {
                Name = "注入", PromptTokens = 1, Rounds = 1, DecodeMed = 5, DecodeMean = 4, DecodeStd = 1,
                ColdStart = "热", ItlP50Med = 20, ItlP95Med = 40, TpotMed = 10, E2eMed = 2000,
                MatrixSnapshot = "级=Fast,轮=1", Notes = "=1+1\n第二行",
            };
            Check(Append(legacy20, opts, new[] { injectRow }, 8, null), "append to migrated file");
            var appended = File.ReadAllLines(legacy20);
            Check(appended.Length == 3 && SplitCsv(appended[2]).Count == HistoryHeader.Split(',').Length,
                "appended row matches 28 columns");
            Check(appended[2].Contains("'=1+1 第二行", StringComparison.Ordinal), "csv injection defused");

            var cold = Path.Combine(root, "cold.csv");
            File.WriteAllLines(cold, new[]
            {
                HistoryHeader,
                "\"2026-01-01 00:00:00.000\",\"e\",\"m\",\"s\",1,2,1,1,3,4,5,6,7,\"\",0,8,\"ok\",\"p\",\"fp\",\"src\",\"\",\"\",\"热\",\"\",\"\",\"\",\"\",\"\",\"\"",
                "\"2026-01-03 00:00:00.000\",\"e\",\"m\",\"s\",1,2,1,1,3,4,9,6,7,\"\",0,8,\"ok\",\"p\",\"fp\",\"src\",\"\",\"\",\"冷\",\"\",\"\",\"\",\"\",\"\",\"\"",
            }, new UTF8Encoding(true));
            Check(ReadTrend(cold, "e", "m", "s", "fp", "src").Count == 1, "trend excludes cold rows");
            Check(ReadTrend(cold, "e", "m", "s", "fp", "src", excludeCold: false).Count == 2, "trend can include cold rows");

            Check(DiffMatrixSnapshot("级=Fast,出=512,语料=数数字", "级=Standard,出=256,语料=数数字")
                    .SequenceEqual(new[] { "级 Fast → Standard", "出 512 → 256" }), "matrix diff fields");
            Check(DiffMatrixSnapshot("", "").Count == 0, "matrix diff empty");

            var prev = Path.Combine(root, "prev.csv");
            File.WriteAllLines(prev, new[]
            {
                HistoryHeader,
                "\"2026-01-05 00:00:00.000\",\"e\",\"m\",\"s\",1,2,1,1,3,4,5,6,7,\"\",0,8,\"ok\",\"p\",\"fp1\",\"src\",\"\",\"\",\"热\",\"\",\"\",\"\",\"\",\"\",\"级=Fast,出=512\"",
                "\"2026-01-06 00:00:00.000\",\"e\",\"m\",\"s\",1,2,1,1,3,4,5,6,7,\"\",0,8,\"ok\",\"p\",\"fp2\",\"src\",\"\",\"\",\"热\",\"\",\"\",\"\",\"\",\"\",\"级=Standard,出=256\"",
            }, new UTF8Encoding(true));
            var previous = PreviousRun(prev, "e", "m", "s", "2026-02-01 00:00:00.000");
            Check(previous is { } pv && pv.Fingerprint == "fp2" && pv.Snapshot.Contains("级=Standard", StringComparison.Ordinal),
                "previous run lookup");
            Check(PreviousRun(prev, "e", "m", "s", "2026-01-05 00:00:00.000") is null, "previous run respects stamp");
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
