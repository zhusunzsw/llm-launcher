using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using LlmLauncher.Data;

namespace LlmLauncher.Core;

public sealed record EngineScanResult(
    IReadOnlyList<Engine> Engines,
    IReadOnlyList<CatalogDiagnostic> Diagnostics);

/// <summary>把 config.json 的「引擎」节点变成 Engine 列表（补全 exe 路径）。</summary>
public sealed class EngineService
{
    public EngineScanResult Scan(Config cfg, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        var res = new List<Engine>();
        var diagnostics = new List<CatalogDiagnostic>();

        if (cfg.Engines.Count == 0)
        {
            diagnostics.Add(new CatalogDiagnostic(
                CatalogDiagnosticKind.Config, "未检测到任何可用引擎，请检查 config.json 的「引擎」节点。"));
            return new EngineScanResult(res, diagnostics);
        }
        if (string.IsNullOrWhiteSpace(cfg.EngineDir) || !Directory.Exists(cfg.EngineDir))
            diagnostics.Add(new CatalogDiagnostic(
                CatalogDiagnosticKind.Engine, $"引擎目录不存在：{cfg.EngineDir}", cfg.EngineDir));

        // 按引擎名排序 → UI 里顺序稳定可预期
        foreach (var kv in cfg.Engines.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            cancel.ThrowIfCancellationRequested();
            var name = kv.Key;
            var ec = kv.Value;
            if (ec == null)
            {
                diagnostics.Add(new CatalogDiagnostic(
                    CatalogDiagnosticKind.Config, $"引擎 {name}：配置节点为空，不列入列表", Engine: name));
                continue;
            }
            if (string.IsNullOrWhiteSpace(ec.ModelFormat))
            {
                diagnostics.Add(new CatalogDiagnostic(
                    CatalogDiagnosticKind.Config, $"引擎 {name}：模型格式为空，不列入列表", Engine: name));
                continue;
            }
            var bin = ResolveBinary(cfg, name, ec, diagnostics, cancel);
            if (bin == null)
            {
                if (string.IsNullOrWhiteSpace(ec.ExePath))
                    diagnostics.Add(new CatalogDiagnostic(
                        CatalogDiagnosticKind.Engine,
                        $"引擎 {name}：未找到 {ec.ExeName}，不列入列表", Engine: name));
                continue;
            }

            var capabilities = EngineCapabilities.Create(
                ec.ModelFormat, ec.ModelArgFlag, ec.LogFamily,
                ec.SupportsStreamUsage, ec.MetricsMode, ec.WebUiEnabled, ec.WebUiPath,
                ec.ExtraModelFlags, ec.ExtraPathValueFlags, ec.ModelParameterMode,
                ec.AuxModelPrefix, ec.VersionTag);
            res.Add(new Engine
            {
                Name           = name,
                Display        = string.IsNullOrWhiteSpace(ec.Display) ? name : ec.Display,
                ModelFormat    = ec.ModelFormat,
                BinaryPath     = bin,
                BinaryName     = Path.GetFileNameWithoutExtension(bin),
                DefaultArgs    = Array.AsReadOnly(ec.DefaultArgs.ToArray()),
                Capabilities   = capabilities,
            });
        }
        return new EngineScanResult(res, diagnostics);
    }

    /// <summary>exe 定位：<c>exe路径</c> 优先；否则在 引擎目录 下按 <c>exe名</c> 递归搜索。
    /// 命中多个时取全路径字典序第一个并返回诊断。</summary>
    private string? ResolveBinary(Config cfg, string engineName, EngineConfig ec,
                                  List<CatalogDiagnostic> diagnostics, CancellationToken cancel)
    {
        if (ec.ExePathInvalid)
        {
            diagnostics.Add(new CatalogDiagnostic(
                CatalogDiagnosticKind.Engine,
                $"引擎 {engineName}：显式 exe路径 格式无效，已停止该引擎；请修正路径或删除该字段后再搜索",
                Engine: engineName));
            return null;
        }
        if (!string.IsNullOrWhiteSpace(ec.ExePath))
        {
            if (File.Exists(ec.ExePath)) return ec.ExePath;
            diagnostics.Add(new CatalogDiagnostic(
                CatalogDiagnosticKind.Engine,
                $"引擎 {engineName}：显式 exe路径 不存在（{ec.ExePath}），已停止该引擎；请修正路径或删除该字段后再搜索",
                ec.ExePath, engineName));
            return null;
        }

        if (string.IsNullOrWhiteSpace(ec.ExeName) || !Directory.Exists(cfg.EngineDir))
            return null;

        var hits = FindExecutables(cfg.EngineDir, ec.ExeName, engineName, diagnostics, cancel);

        if (hits.Count == 0) return null;
        if (hits.Count > 1)
        {
            diagnostics.Add(new CatalogDiagnostic(
                CatalogDiagnosticKind.Engine,
                $"引擎 {engineName}：在 引擎目录 下找到 {hits.Count} 个 {ec.ExeName}，" +
                $"已取字典序第一个：{hits[0]}；请在 config.json 用 exe路径 明确指定。",
                hits[0], engineName));
        }
        return hits[0];
    }

    private static List<string> FindExecutables(
        string root, string exeName, string engineName,
        List<CatalogDiagnostic> diagnostics, CancellationToken cancel)
    {
        var hits = new List<string>();
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            cancel.ThrowIfCancellationRequested();
            var dir = pending.Pop();
            try
            {
                foreach (var file in Directory.EnumerateFiles(dir, exeName, SearchOption.TopDirectoryOnly))
                    hits.Add(file);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                diagnostics.Add(new CatalogDiagnostic(
                    CatalogDiagnosticKind.Engine,
                    $"引擎 {engineName}：枚举目录文件失败（{dir}）：{ex.Message}",
                    dir, engineName));
            }

            try
            {
                foreach (var child in Directory.EnumerateDirectories(dir, "*", SearchOption.TopDirectoryOnly))
                {
                    cancel.ThrowIfCancellationRequested();
                    FileAttributes attributes;
                    try { attributes = File.GetAttributes(child); }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        diagnostics.Add(new CatalogDiagnostic(
                            CatalogDiagnosticKind.Engine,
                            $"引擎 {engineName}：读取目录属性失败（{child}）：{ex.Message}",
                            child, engineName));
                        continue;
                    }

                    if ((attributes & FileAttributes.ReparsePoint) == 0)
                        pending.Push(child);
                    else
                        diagnostics.Add(new CatalogDiagnostic(
                            CatalogDiagnosticKind.Engine,
                            $"引擎 {engineName}：已跳过重解析点目录（避免循环）：{child}",
                            child, engineName));
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                diagnostics.Add(new CatalogDiagnostic(
                    CatalogDiagnosticKind.Engine,
                    $"引擎 {engineName}：枚举子目录失败（{dir}）：{ex.Message}",
                    dir, engineName));
            }
        }
        hits.Sort(StringComparer.Ordinal);
        return hits;
    }
}
