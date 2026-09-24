using System;
using System.Collections.Generic;

namespace Tests;

/// <summary>零依赖测试运行器：注册用例 → 全跑 → 汇总 → 退出码。</summary>
public static class TestRunner
{
    private static readonly List<(string Name, Action Body)> Cases = new();
    private static int _failed;

    public static void Case(string name, Action body) => Cases.Add((name, body));

    public static int RunAll()
    {
        foreach (var (name, body) in Cases)
        {
            try { body(); Console.WriteLine($"[PASS] {name}"); }
            catch (Exception ex)
            {
                _failed++;
                Console.WriteLine($"[FAIL] {name}: {ex.Message}");
            }
        }

        Console.WriteLine($"{Cases.Count - _failed}/{Cases.Count} passed");
        return _failed == 0 ? 0 : 1;
    }
}

/// <summary>手写断言。</summary>
public static class Check
{
    public static void True(bool cond, string msg)
    {
        if (!cond) throw new Exception(msg);
    }

    public static void Equal<T>(T expected, T actual, string msg)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception($"{msg}：期望 <{expected}>，实际 <{actual}>");
    }

    public static void Seq(IEnumerable<string> expected, IEnumerable<string> actual, string msg)
        => Equal(string.Join(" | ", expected), string.Join(" | ", actual), msg);
}
