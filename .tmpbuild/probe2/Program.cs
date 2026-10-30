using System.Threading;
using LlmLauncher.Core;

// 复现用户那一步：监控窗开着（采样线程在跑） -> 点「启动服务」前的显存预检 ProbeVram
var s = new SystemSampler();
Thread.Sleep(2500);
var before = s.Read();
Console.WriteLine("预检前：Available=" + before.Available + " CpuLoad=" + (before.CpuLoadPct?.ToString() ?? "null")
    + " GpuName=" + (before.GpuName ?? "null") + " Error=" + (before.Error ?? "null"));

for (int i = 0; i < 3; i++)
{
    Console.WriteLine("第 " + (i + 1) + " 次调用 ProbeVram() …");
    var vram = SystemSampler.ProbeVram();
    Console.WriteLine("  ProbeVram 返回 " + (vram is { } v ? v.FreeMib.ToString("F0") + " / " + v.TotalMib.ToString("F0") + " MiB" : "null"));
    Thread.Sleep(600);
}

Thread.Sleep(1200);
var after = s.Read();
Console.WriteLine("预检后：Available=" + after.Available + " CpuLoad=" + (after.CpuLoadPct?.ToString() ?? "null")
    + " GpuName=" + (after.GpuName ?? "null") + " Error=" + (after.Error ?? "null"));
Console.WriteLine(after.Available && after.CpuLoadPct != null
    ? "结论：面板在显存预检之后仍然活着 ✅"
    : "结论：面板被显存预检打死了 ❌");
s.Dispose();
