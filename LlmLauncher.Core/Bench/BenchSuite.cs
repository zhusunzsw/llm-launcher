using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LlmLauncher.Core;

/// <summary>题集里的一道题。套题默认单遍（<see cref="BenchSuiteConstants"/> 之外不再走「预热 + N 轮」管线），
/// Repeat 表示同一题连问几遍（复用预算给短题）。</summary>
public sealed class BenchSuiteItem
{
    public string Id { get; init; } = "";
    public string Bucket { get; init; } = "";
    public string Tags { get; init; } = "";
    public string Prompt { get; init; } = "";
    public int MaxOutputTokens { get; init; } = 256;
    public int Repeat { get; init; } = 1;
}

/// <summary>BO-02a 题集：**可选加挂**的第四种语料，不进三级默认矩阵、不改档位文案。
/// 内置 12 题；AppRoot/bench-suite/*.jsonl 存在时整组覆盖内置。外部文件是信任边界：
/// 坏行跳过并报「文件名:行号」，字段超上限跳行/截断，总题数封顶。</summary>
public sealed class BenchSuite
{
    public const string BuiltinId = "builtin-12";
    public const int MaxItems = 60;
    public const int MaxPromptChars = 200_000;
    public const int MaxOutTokens = 4096;
    public const int MaxRepeat = 5;

    public string Id { get; }
    /// <summary>内容短哈希（12 位 hex）：同文件名改了题面也不可比，进运行指纹。</summary>
    public string ContentHash { get; }
    public IReadOnlyList<BenchSuiteItem> Items { get; }
    /// <summary>加载备注（外部覆盖 / 坏行行号 / 回退原因），进运行日志。</summary>
    public string Note { get; }

    public BenchSuite(string id, IReadOnlyList<BenchSuiteItem> items, string note = "")
    {
        Id = id;
        Items = items;
        Note = note;
        ContentHash = HashOf(items);
    }

    /// <summary>加载题集：有外部 jsonl 就用外部，否则内置 12 题。读不到/全坏则回退内置并写明原因。</summary>
    public static BenchSuite Load(string appRoot)
    {
        if (string.IsNullOrWhiteSpace(appRoot)) return new BenchSuite(BuiltinId, Builtin());
        var dir = Path.Combine(appRoot, "bench-suite");
        if (!Directory.Exists(dir)) return new BenchSuite(BuiltinId, Builtin());
        var files = Directory.GetFiles(dir, "*.jsonl").OrderBy(x => x, StringComparer.Ordinal).ToList();
        if (files.Count == 0) return new BenchSuite(BuiltinId, Builtin());

        var items = new List<BenchSuiteItem>();
        var bad = new List<string>();
        foreach (var file in files)
        {
            var name = Path.GetFileName(file);
            string[] lines;
            try { lines = File.ReadAllLines(file); }
            catch (Exception ex)
            {
                bad.Add($"{name} 读不到（{ex.Message}）");
                continue;
            }
            for (var i = 0; i < lines.Length && items.Count < MaxItems; i++)
            {
                var line = lines[i].Trim();
                if (line.Length == 0 || line.StartsWith('#')) continue;
                var item = Parse(line, name, i + 1, bad);
                if (item != null) items.Add(item);
            }
            if (items.Count >= MaxItems)
            {
                bad.Add($"总题数封顶 {MaxItems}，后面的行未读");
                break;
            }
        }

        if (items.Count == 0)
            return new BenchSuite(BuiltinId, Builtin(),
                $"外部题集没有有效行：{string.Join("；", bad.Take(3))}（已回退内置 12 题）");

        var note = $"外部题集 {string.Join("+", files.Select(Path.GetFileName))}：{items.Count} 题";
        if (bad.Count > 0) note += $"；跳过 {bad.Count} 处（{string.Join("；", bad.Take(3))}）";
        return new BenchSuite("file-" + HashOf(items)[..6], items, note);
    }

    /// <summary>内置 12 题：短×3、≤512×3、2K×2、8K×2、长输出×1、JSON×1。</summary>
    public static IReadOnlyList<BenchSuiteItem> Builtin() => new List<BenchSuiteItem>
    {
        new() { Id = "tiny-zh", Bucket = "tiny", Tags = "zh_en", MaxOutputTokens = 64,
                Prompt = "用一句不超过 20 字的中文说明什么是 KV 缓存。" },
        new() { Id = "tiny-en", Bucket = "tiny", Tags = "zh_en", MaxOutputTokens = 64,
                Prompt = "In one short sentence, name two causes of slow token decoding." },
        new() { Id = "tiny-code", Bucket = "tiny", Tags = "code", MaxOutputTokens = 96,
                Prompt = "Write a single C# expression that returns the larger of a and b. No explanation." },
        new() { Id = "short-zh", Bucket = "short", Tags = "zh_en", MaxOutputTokens = 256,
                Prompt = "用 200 字左右解释 prefill 与 decode 的计算特征差异，并各举一个优化手段。" },
        new() { Id = "short-en", Bucket = "short", Tags = "zh_en", MaxOutputTokens = 256,
                Prompt = "Explain in about 150 words why batching improves GPU utilization during decoding." },
        new() { Id = "short-json", Bucket = "short", Tags = "json", MaxOutputTokens = 128,
                Prompt = "只输出一个 JSON 对象，含 name、age、tags 三个字段（tags 是字符串数组），不要解释。" },
        new() { Id = "mid-2k-zh", Bucket = "mid", Tags = "zh_en", MaxOutputTokens = 128,
                Prompt = Fill(2048, "上面这段文字的主题是什么？用一句话回答。") },
        new() { Id = "mid-2k-recall", Bucket = "mid", Tags = "zh_en", MaxOutputTokens = 64,
                Prompt = Fill(2048, "上面反复提到哪个硬件指标？只回答两个汉字。") },
        new() { Id = "long-8k-zh", Bucket = "long", Tags = "zh_en", MaxOutputTokens = 128,
                Prompt = Fill(8192, "把上面文字提到的三个阶段按顺序列出来，用逗号分隔。") },
        new() { Id = "long-8k-longout", Bucket = "long", Tags = "zh_en,long_output", MaxOutputTokens = 512,
                Prompt = Fill(8192, "写 300 字以上总结上面文字，分条列出。") },
        new() { Id = "longout-1024", Bucket = "long_output", Tags = "long_output", MaxOutputTokens = 1024,
                Prompt = "写一份 600 字以上的 GPU 推理优化清单，分条列出，每条一句话。" },
        new() { Id = "json-512", Bucket = "json", Tags = "json", MaxOutputTokens = 512,
                Prompt = "输出一个 JSON 数组，含 10 个对象，每个对象有 id（从 1 开始）与 name 两个字段，不要解释。" },
    };

    /// <summary>长题草堆：按目标 token 近似重复（中文字/ token 比例因分词器而异，真实题面长度以引擎自报为准）。</summary>
    private const string Haystack =
        "推理服务的内存带宽决定了 decode 阶段的实际上限：每生成一个 token 都要把全部权重读一遍，" +
        "KV 缓存再叠加线性增长的读写；批处理能把权重读取摊薄，却会让单条请求的首 token 延迟上升。" +
        "prefill 阶段更像一次大矩阵乘，算术强度高、受算力约束；decode 阶段是逐 token 的访存受限过程。";

    private static string Fill(int approxTokens, string question)
    {
        var chars = Math.Max(400, (int)(approxTokens * 1.2));
        var reps = Math.Max(1, chars / Haystack.Length);
        var sb = new StringBuilder(reps * (Haystack.Length + 8) + 64);
        for (var i = 0; i < reps; i++) sb.Append('（').Append(i + 1).Append('）').Append(Haystack);
        sb.Append('\n').Append(question);
        return sb.ToString();
    }

    private static BenchSuiteItem? Parse(string line, string file, int lineNo, List<string> bad)
    {
        BenchSuiteItem? Skip(string why)
        {
            bad.Add($"{file}:{lineNo} {why}");
            return null;
        }

        JsonDocument doc;
        try { doc = JsonDocument.Parse(line); }
        catch (JsonException) { return Skip("不是合法 JSON"); }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return Skip("不是 JSON 对象");
            var id = Str(root, "id");
            if (id.Length == 0) return Skip("缺 id");
            var prompt = Str(root, "prompt");
            if (prompt.Length == 0 && root.TryGetProperty("turns", out var turns) && turns.ValueKind == JsonValueKind.Array)
            {
                var sb = new StringBuilder();
                foreach (var turn in turns.EnumerateArray())
                {
                    if (turn.ValueKind != JsonValueKind.Object) continue;
                    var content = Str(turn, "content");
                    if (content.Length == 0) continue;
                    var role = Str(turn, "role");
                    sb.Append(role.Length > 0 ? role : "user").Append(": ").Append(content).Append('\n');
                }
                prompt = sb.ToString().TrimEnd();
            }
            if (prompt.Length == 0) return Skip("缺 prompt（或 turns 全空）");
            if (prompt.Length > MaxPromptChars) return Skip($"prompt 超长（{prompt.Length} > {MaxPromptChars} 字符）");
            return new BenchSuiteItem
            {
                Id = id,
                Bucket = Str(root, "bucket"),
                Tags = TagsOf(root),
                Prompt = prompt,
                MaxOutputTokens = Int(root, "max_output_tokens", 256, 1, MaxOutTokens),
                Repeat = Int(root, "repeat", 1, 1, MaxRepeat),
            };
        }
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static string TagsOf(JsonElement root)
    {
        if (!root.TryGetProperty("tags", out var tags)) return "";
        switch (tags.ValueKind)
        {
            case JsonValueKind.String: return tags.GetString() ?? "";
            case JsonValueKind.Array:
                return string.Join(",", tags.EnumerateArray()
                    .Where(x => x.ValueKind == JsonValueKind.String)
                    .Select(x => x.GetString()));
            default: return "";
        }
    }

    private static int Int(JsonElement e, string name, int fallback, int min, int max)
    {
        if (!e.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.Number) return fallback;
        if (!v.TryGetInt32(out var n)) return fallback;
        return Math.Clamp(n, min, max);
    }

    private static string HashOf(IReadOnlyList<BenchSuiteItem> items)
    {
        var sb = new StringBuilder();
        foreach (var it in items)
            sb.Append(it.Id).Append('\u0001').Append(it.Prompt).Append('\u0001')
              .Append(it.MaxOutputTokens).Append('\u0001').Append(it.Repeat).Append('\n');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()))[..6]);
    }

    internal static void RunSelfTest()
    {
        var builtin = new BenchSuite(BuiltinId, Builtin());
        Check(builtin.Items.Count == 12, "builtin suite has 12 items");
        Check(builtin.Items.All(x => x.Prompt.Length > 0), "builtin prompts non-empty");
        Check(builtin.Items.Select(x => x.Id).Distinct().Count() == 12, "builtin ids unique");

        var root = Path.Combine(Path.GetTempPath(), "bench-suite-" + Guid.NewGuid().ToString("N"));
        var dir = Path.Combine(root, "bench-suite");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "extra.jsonl");
        try
        {
            File.WriteAllLines(file, new[]
            {
                "{\"id\":\"x1\",\"bucket\":\"tiny\",\"tags\":[\"zh_en\"],\"prompt\":\"只回答 OK\",\"max_output_tokens\":64}",
                "这不是 json",
                "{\"id\":\"x2\",\"prompt\":\"" + new string('字', MaxPromptChars + 1) + "\"}",
                "{\"id\":\"x3\",\"prompt\":\"clamp\",\"max_output_tokens\":99999,\"repeat\":99}",
            });
            var loaded = Load(root);
            Check(loaded.Items.Count == 2, "external suite keeps valid lines only");
            Check(loaded.Items[0].Id == "x1" && loaded.Items[0].MaxOutputTokens == 64, "external suite parses id/out tokens");
            Check(loaded.Items[1].MaxOutputTokens == MaxOutTokens && loaded.Items[1].Repeat == MaxRepeat,
                  "external suite clamps out tokens and repeat");
            Check(loaded.Note.Contains("extra.jsonl:2") && loaded.Note.Contains("extra.jsonl:3"),
                  "external suite reports bad line numbers");
            var before = loaded.ContentHash;
            File.WriteAllLines(file, new[] { "{\"id\":\"x1\",\"prompt\":\"只回答 OK！\"}" });
            Check(Load(root).ContentHash != before, "suite hash follows content");
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { /* 自检清理失败无害 */ }
        }
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("BenchSuite selftest failed: " + name);
    }
}
