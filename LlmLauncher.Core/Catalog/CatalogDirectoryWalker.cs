using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace LlmLauncher.Core;

internal enum CatalogDirectoryIssueKind
{
    FileEnumeration,
    DirectoryEnumeration,
    AttributeRead,
    ReparsePoint,
}

internal sealed record CatalogDirectoryIssue(
    CatalogDirectoryIssueKind Kind,
    string Path,
    string? Error = null);

internal sealed record CatalogDirectoryWalkResult(
    IReadOnlyList<string> Files,
    IReadOnlyList<CatalogDirectoryIssue> Issues);

/// <summary>配置根下的安全 DFS：取消原样传播，重解析点目录不递归，其余目录错误结构化返回。</summary>
internal static class CatalogDirectoryWalker
{
    internal static CatalogDirectoryWalkResult Walk(
        string root,
        string searchPattern,
        CancellationToken cancel)
    {
        var files = new List<string>();
        var issues = new List<CatalogDirectoryIssue>();
        var pending = new Stack<string>();
        pending.Push(root);

        while (pending.Count > 0)
        {
            cancel.ThrowIfCancellationRequested();
            var dir = pending.Pop();
            try
            {
                foreach (var file in Directory.EnumerateFiles(dir, searchPattern, SearchOption.TopDirectoryOnly))
                {
                    cancel.ThrowIfCancellationRequested();
                    files.Add(file);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                issues.Add(new CatalogDirectoryIssue(CatalogDirectoryIssueKind.FileEnumeration, dir, ex.Message));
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
                        issues.Add(new CatalogDirectoryIssue(CatalogDirectoryIssueKind.AttributeRead, child, ex.Message));
                        continue;
                    }

                    if ((attributes & FileAttributes.ReparsePoint) == 0)
                    {
                        pending.Push(child);
                    }
                    else
                    {
                        issues.Add(new CatalogDirectoryIssue(CatalogDirectoryIssueKind.ReparsePoint, child));
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                issues.Add(new CatalogDirectoryIssue(
                    CatalogDirectoryIssueKind.DirectoryEnumeration, dir, ex.Message));
            }
        }

        return new CatalogDirectoryWalkResult(files, issues);
    }

    internal static void RunSelfTest()
    {
        var root = Path.Combine(Path.GetTempPath(), "llm-walker-selftest-" + Guid.NewGuid().ToString("N"));
        var sub = Path.Combine(root, "sub");
        Directory.CreateDirectory(sub);
        try
        {
            File.WriteAllText(Path.Combine(root, "a.txt"), "a");
            File.WriteAllText(Path.Combine(sub, "b.txt"), "b");
            var result = Walk(root, "*.txt", CancellationToken.None);
            Check(result.Files.Count == 2 && result.Issues.Count == 0, "recursive files collected");

            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            var observed = false;
            try { Walk(root, "*", cancelled.Token); }
            catch (OperationCanceledException) { observed = true; }
            Check(observed, "cancellation propagates");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("CatalogDirectoryWalker selftest failed: " + name);
    }
}
