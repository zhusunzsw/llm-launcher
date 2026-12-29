using System;
using System.Collections.Generic;
using System.IO;

namespace LlmLauncher.Core;

/// <summary>程序自生状态的唯一根目录（%LOCALAPPDATA%\LlmLauncher），与 exe 所在目录解耦。
/// 唯一可写 config.json 与 ui-state.json、export/、logs/、bench-history.csv 都在此；
/// 旧 AppRoot config.json 首启非破坏合拢；runtime-overrides.json 不再读取或搬迁，仅由 ConfigService 给迁移诊断。</summary>
internal static class StateDirectory
{
    private static readonly string DefaultRoot = BuildRoot();
    private static string? _isolatedRoot;

    public static string Root => _isolatedRoot ?? DefaultRoot;

    /// <summary>测试/隔离启动：把状态根固定到指定目录；须在首次创建 ConfigService/UiState 前调用。</summary>
    internal static void UseRoot(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("State root cannot be empty.", nameof(path));
        _isolatedRoot = Path.GetFullPath(path);
    }

    private static readonly string[] StateFiles =
    {
        "ui-state.json",
        "bench-history.csv",
    };

    private static string BuildRoot()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(string.IsNullOrWhiteSpace(local) ? Path.GetTempPath() : local, "LlmLauncher");
    }

    /// <summary>首启非破坏式迁移：把 AppRoot 下的旧状态文件与 logs/ 复制到目标根，
    /// 保留原文件不删、同名目标不覆盖。成功返回 null；失败返回可操作诊断（写明旧位置）。</summary>
    public static string? Migrate(string appRoot, string stateRoot)
    {
        var sources = new List<string>();
        var oldLogs = string.Empty;
        try
        {
            if (string.IsNullOrWhiteSpace(appRoot) ||
                string.Equals(Path.GetFullPath(appRoot), Path.GetFullPath(stateRoot), StringComparison.OrdinalIgnoreCase))
                return null;

            foreach (var name in StateFiles)
            {
                var src = Path.Combine(appRoot, name);
                if (File.Exists(src)) sources.Add(src);
            }
            oldLogs = Path.Combine(appRoot, "logs");
            if (sources.Count == 0 && !Directory.Exists(oldLogs)) return null;

            Directory.CreateDirectory(stateRoot);
            foreach (var src in sources)
            {
                var dst = Path.Combine(stateRoot, Path.GetFileName(src));
                if (!File.Exists(dst)) File.Copy(src, dst);
            }
            if (Directory.Exists(oldLogs)) CopyDirectory(oldLogs, Path.Combine(stateRoot, "logs"));
            return null;
        }
        catch (Exception ex)
        {
            var where = sources.Count > 0 ? sources[0] : oldLogs;
            return $"状态目录迁移失败（{where} 等旧文件已保留在 {appRoot}，已回退到旧位置继续运行）：{ex.Message}。" +
                   "请检查旧文件占用与状态目录权限后重启程序。";
        }
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.GetFiles(source))
        {
            var dst = Path.Combine(target, Path.GetFileName(file));
            if (!File.Exists(dst)) File.Copy(file, dst);
        }
        foreach (var dir in Directory.GetDirectories(source))
            CopyDirectory(dir, Path.Combine(target, Path.GetFileName(dir)));
    }
}
