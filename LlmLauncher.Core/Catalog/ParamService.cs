using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using LlmLauncher.Data;

namespace LlmLauncher.Core;

public sealed record ParamReadResult(
    Param Param,
    IReadOnlyList<CatalogDiagnostic> Diagnostics);

/// <summary>同名 .txt 读取 + 规范化。只读，绝不写回文件。</summary>
public sealed class ParamService
{
    /// <param name="paramPath">同名 .txt 绝对路径；为空或不存在 → 返回"无参数文件"结果（<c>HasFile == false</c>）</param>
    /// <param name="modelRoot">模型根：路径重写目标之一</param>
    /// <param name="templateRoot">模板根：路径重写目标之一</param>
    /// <param name="engine">当前引擎：提供 exe 名（去掉首 token 的 exe 名）与 模型参数 flag</param>
    /// <param name="modelFormats">配置里全部「模型格式」（已归一化）：裸位置模型路径按此后缀集合剔除
    /// （T6：原先写死 .gguf/.ninfer，新格式如 .strata/.cyber 接不上）</param>
    public ParamReadResult Read(string paramPath, string modelRoot, string templateRoot, Engine engine,
                                IReadOnlyCollection<string> modelFormats)
    {
        var p = new Param();
        var diagnostics = new List<CatalogDiagnostic>();
        if (string.IsNullOrWhiteSpace(paramPath) || !File.Exists(paramPath))
            return new ParamReadResult(p, diagnostics); // HasFile == false ⇒ 调用方改用引擎默认参数

        p.SourceFile = paramPath;
        try
        {
            var tokens = new List<string>();
            foreach (var raw in File.ReadAllLines(paramPath))
            {
                var trimmed = raw.Trim();
                if (trimmed.Length == 0) continue;                                // 空行
                if (trimmed.StartsWith("#", StringComparison.Ordinal)) continue;   // 行首注释
                tokens.AddRange(Tokenize(raw));
            }

            var args = StripEngineName(tokens, engine?.BinaryName);
            args = StripModelArgs(args, engine?.Capabilities, modelFormats);
            args = RewritePaths(args, modelRoot, templateRoot, p, diagnostics);
            p.Args.AddRange(args);
        }
        catch (Exception ex)
        {
            diagnostics.Add(new CatalogDiagnostic(
                CatalogDiagnosticKind.Parameter,
                $"参数文件读取失败（已忽略该文件，改用引擎默认参数）：{ex.Message}",
                paramPath));
            p.Args.Clear();
            p.SourceFile = string.Empty;    // 视作"无参数文件"，让默认参数生效
        }
        return new ParamReadResult(p, diagnostics);
    }

    /// <summary>读 config.json 里的结构化档：只做路径重写与诊断，不再读 .txt。</summary>
    public ParamReadResult ReadProfile(ParamProfile? profile, string modelRoot, string templateRoot)
    {
        var p = new Param();
        var diagnostics = new List<CatalogDiagnostic>();
        if (profile is null || profile.Args is null || profile.Args.Count == 0)
            return new ParamReadResult(p, diagnostics);
        p.ProfileSource = string.IsNullOrWhiteSpace(profile.Source) ? "config.json" : profile.Source;
        var args = RewritePaths(profile.Args, modelRoot, templateRoot, p, diagnostics);
        p.Args.AddRange(args);
        return new ParamReadResult(p, diagnostics);
    }

    /// <summary>引号感知分词：双引号内（含空格）算一个 token，引号去掉；未闭合的引号取到行尾。</summary>
    internal static List<string> Tokenize(string line)
    {
        var list = new List<string>();
        var i = 0;
        while (i < line.Length)
        {
            while (i < line.Length && char.IsWhiteSpace(line[i])) i++;
            if (i >= line.Length) break;

            var sb = new StringBuilder();
            var inQuote = false;
            while (i < line.Length)
            {
                var c = line[i];
                if (c == '"') { inQuote = !inQuote; i++; continue; }
                if (!inQuote && char.IsWhiteSpace(c)) break;
                sb.Append(c);
                i++;
            }
            list.Add(sb.ToString());   // 空引号 "" 也保留为空 token，避免吞掉 flag 的值
        }
        return list;
    }

    /// <summary>删除文件开头的引擎 exe 名（真实 .txt 第一行是完整命令行）。</summary>
    private static List<string> StripEngineName(List<string> tokens, string? binaryName)
    {
        if (tokens.Count == 0 || string.IsNullOrWhiteSpace(binaryName)) return tokens;
        var head = Path.GetFileNameWithoutExtension(tokens[0]);
        return string.Equals(head, binaryName.Trim(), StringComparison.OrdinalIgnoreCase)
            ? tokens.Skip(1).ToList()
            : tokens;
    }

    /// <summary>剔除指向"模型"的参数，避免 txt 里的旧模型顶掉 UI 选中模型。</summary>
    private static List<string> StripModelArgs(List<string> tokens, EngineCapabilities? capabilities,
                                               IReadOnlyCollection<string> modelFormats)
    {
        var modelFlags = capabilities?.ModelFlags ?? Array.Empty<string>();
        var pathValueFlags = capabilities?.PathValueFlags ?? Array.Empty<string>();

        var res = new List<string>();
        for (var i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];

            // 1) 取路径值的 flag：连值一起保留
            if (pathValueFlags.Any(f => string.Equals(f, t, StringComparison.OrdinalIgnoreCase)))
            {
                res.Add(t);
                if (i + 1 < tokens.Count) res.Add(tokens[++i]);
                continue;
            }

            // 2) 模型 flag：连值一起丢弃
            if (modelFlags.Any(f => string.Equals(f, t, StringComparison.OrdinalIgnoreCase)))
            {
                if (i + 1 < tokens.Count) i++;
                continue;
            }

            // 3) `--model=xxx` 形式
            var eq = t.IndexOf('=');
            if (eq > 0)
            {
                var name = t.Substring(0, eq);
                if (modelFlags.Any(f => string.Equals(f, name, StringComparison.OrdinalIgnoreCase)))
                    continue;
                if (pathValueFlags.Any(f => string.Equals(f, name, StringComparison.OrdinalIgnoreCase)))
                {
                    res.Add(t);
                    continue;
                }
            }

            // 4) 裸位置模型路径（NInfer：`ninfer-serve.exe X.ninfer ...`）
            if (LooksLikeModelPath(t, modelFormats)) continue;

            res.Add(t);
        }
        return res;
    }

    /// <summary>裸 token 是否像模型文件：后缀 ∈ 配置全部「模型格式」（T6：原先写死 .gguf/.ninfer）。
    /// 格式串已由 ConfigService 归一化（小写去点），这里只补 "." 比较。</summary>
    private static bool LooksLikeModelPath(string t, IReadOnlyCollection<string> formats)
    {
        foreach (var f in formats)
        {
            if (f.Length > 0 && t.EndsWith("." + f, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>把绝对路径重写到当前配置根目录（规则见 docs/reference/params.md 的「路径重写」）。</summary>
    private static List<string> RewritePaths(List<string> tokens, string modelRoot,
                                             string templateRoot, Param param,
                                             List<CatalogDiagnostic> diagnostics)
    {
        var res = new List<string>(tokens.Count);
        foreach (var tok in tokens)
        {
            if (!LooksLikePath(tok)) { res.Add(tok); continue; }

            var hit = ResolveByTail(tok, modelRoot, templateRoot);
            if (hit != null)
            {
                res.Add(hit);
                if (!string.Equals(hit, tok, StringComparison.OrdinalIgnoreCase))
                    param.Rewritten.Add($"重写路径: {tok} → {hit}");
                continue;
            }

            res.Add(tok);   // 尾匹配失败：存在就合法保留，不存在才警告
            if (LooksLikePath(tok) && !IsUrl(tok) && !File.Exists(tok) && !Directory.Exists(tok))
                diagnostics.Add(new CatalogDiagnostic(
                    CatalogDiagnosticKind.Parameter,
                    $"路径无法解析（保持原样，启动可能失败）: {tok}", tok));
        }
        return res;
    }

    /// <summary>是否 URL（http/https/file）：不是本地路径，不需要重写也不该警告。</summary>
    private static bool IsUrl(string t) =>
        t.StartsWith("http://", StringComparison.Ordinal) ||
        t.StartsWith("https://", StringComparison.Ordinal) ||
        t.StartsWith("file://", StringComparison.Ordinal);

    /// <summary>是否"看起来像路径"：含分隔符，或形如 `C:` 的盘符开头。</summary>
    private static bool LooksLikePath(string t)
    {
        if (t.Length == 0) return false;
        if (t.IndexOf('\\') >= 0 || t.IndexOf('/') >= 0) return true;
        return t.Length >= 2 && t[1] == ':' && char.IsLetter(t[0]);
    }

    /// <summary>按"相对路径尾"匹配：尾段从最多到只剩文件名，逐级 <c>Path.Combine(root, tail)</c> 试 <c>File.Exists</c>；
    /// 多个 root 依次尝试，先到先得。命中返回绝对路径，否则 null。</summary>
    internal static string? ResolveByTail(string path, params string[] roots)
    {
        // 拆段时丢掉盘符（`C:`）与空段，保证拼出来的一定是相对路径
        // —— 否则 Path.Combine(root, "C:\\x") 会丢弃 root，等于没重写。
        var segs = path.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries)
                       .Where(s => !(s.Length == 2 && s[1] == ':'))
                       .ToArray();
        if (segs.Length == 0) return null;

        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;

            for (var k = segs.Length; k >= 1; k--)   // k 由大到小 ⇒ 优先最长（最精确）的尾
            {
                var candidate = Path.Combine(new[] { root }.Concat(segs.Skip(segs.Length - k)).ToArray());
                if (File.Exists(candidate)) return Path.GetFullPath(candidate);
            }
        }
        return null;
    }

    internal static void RunSelfTest()
    {
        var root = Path.Combine(Path.GetTempPath(), "llm-param-selftest-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root);
        }
        catch
        {
            root = Path.Combine(AppContext.BaseDirectory,
                                "llm-param-selftest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
        }
        try
        {
            var model = Path.Combine(root, "model.gguf");
            var param = Path.ChangeExtension(model, ".txt");
            var missing = Path.Combine(root, "missing-" + Guid.NewGuid().ToString("N") + ".bin");
            File.WriteAllText(model, "model");
            File.WriteAllText(param,
                $"engine.exe -m old.gguf --host 127.0.0.1 --port 8080 --mmproj=vision.gguf --prompt-file \"{missing}\"");

            var engine = new Engine
            {
                Name = "selftest",
                BinaryName = "engine",
                Capabilities = EngineCapabilities.Create(
                    "gguf", "-m", "llama", false, "none", true, "/", null, null),
            };
            var result = new ParamService().Read(param, root, root, engine, new[] { "gguf" });
            Check(result.Param.HasFile && result.Param.Args.Contains("--host"), "parameter tokens parsed");
            Check(!result.Param.Args.Contains("old.gguf"), "old model token stripped");
            Check(result.Param.Args.Contains("--mmproj=vision.gguf"), "inline path flag retained");
            Check(result.Diagnostics.Any(x => x.Kind == CatalogDiagnosticKind.Parameter),
                  "parameter diagnostics returned");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("ParamService selftest failed: " + name);
    }
}
