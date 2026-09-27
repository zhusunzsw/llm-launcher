using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LlmLauncher.Data;

namespace LlmLauncher.Core;

/// <summary>把 config.json 的「引擎」节点变成 Engine 列表（补全 exe 路径）。</summary>
public sealed class EngineService
{
    /// <summary>最近一次 GetEngines 产生的警告（exe 缺失 / 命中多个 / 目录不存在），供 UI 提示</summary>
    public List<string> Warnings { get; } = new();

    public List<Engine> GetEngines(Config cfg)
    {
        Warnings.Clear();
        var res = new List<Engine>();

        if (cfg.Engines.Count == 0)
        {
            Warnings.Add("config.json 的「引擎」节点为空");
            return res;
        }
        if (string.IsNullOrWhiteSpace(cfg.EngineDir) || !Directory.Exists(cfg.EngineDir))
            Warnings.Add($"引擎目录不存在：{cfg.EngineDir}");

        // 按引擎名排序 → UI 里顺序稳定可预期
        foreach (var kv in cfg.Engines.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            var name = kv.Key;
            var ec = kv.Value;
            if (ec == null)
            {
                Warnings.Add($"引擎 {name}：配置节点为空，不列入列表");
                continue;
            }
            var bin = ResolveBinary(cfg, name, ec, out var ambiguous);
            if (bin == null)
            {
                Warnings.Add($"引擎 {name}：未找到 {ec.ExeName}，不列入列表");
                continue;
            }

            res.Add(new Engine
            {
                Name            = name,
                Display         = string.IsNullOrWhiteSpace(ec.Display) ? name : ec.Display,
                ModelFormat     = ec.ModelFormat,
                BinaryPath      = bin,
                BinaryName      = Path.GetFileNameWithoutExtension(bin),
                ModelArgFlag    = ec.ModelArgFlag,
                DefaultArgs     = ec.DefaultArgs,
                BinaryAmbiguous = ambiguous,
            });
        }
        return res;
    }

    /// <summary>exe 定位：<c>exe路径</c> 优先；否则在 引擎目录 下按 <c>exe名</c> 递归搜索。
    /// 命中多个时取**全路径字典序第一个**（确定性），并置 <paramref name="ambiguous"/>。</summary>
    private string? ResolveBinary(Config cfg, string engineName, EngineConfig ec, out bool ambiguous)
    {
        ambiguous = false;

        if (!string.IsNullOrWhiteSpace(ec.ExePath))
        {
            if (File.Exists(ec.ExePath)) return ec.ExePath;
            Warnings.Add($"引擎 {engineName}：exe路径 不存在（{ec.ExePath}），改为按 exe名 搜索");
        }

        if (string.IsNullOrWhiteSpace(ec.ExeName) || !Directory.Exists(cfg.EngineDir))
            return null;

        List<string> hits = new();
        try
        {
            hits = Directory
                .EnumerateFiles(cfg.EngineDir, ec.ExeName, SearchOption.AllDirectories)
                .OrderBy(p => p, StringComparer.Ordinal)
                .ToList();
        }
        catch (Exception ex)
        {
            Warnings.Add($"引擎 {engineName}：枚举引擎目录失败（{ex.Message}），不列入列表");
            return null;
        }

        if (hits.Count == 0) return null;
        if (hits.Count > 1)
        {
            ambiguous = true;
            Warnings.Add($"引擎 {engineName}：在 引擎目录 下找到 {hits.Count} 个 {ec.ExeName}，" +
                         $"已取字典序第一个：{hits[0]}；请在 config.json 用 exe路径 明确指定。");
        }
        return hits[0];
    }
}
