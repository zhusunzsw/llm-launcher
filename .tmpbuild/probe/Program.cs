using System.Threading;
using LibreHardwareMonitor.Hardware;

static Computer Open(string tag, bool gpuOnly)
{
    var c = new Computer { IsCpuEnabled = !gpuOnly, IsGpuEnabled = true, IsMemoryEnabled = !gpuOnly, IsStorageEnabled = !gpuOnly };
    c.Open();
    Console.WriteLine("  open " + tag + (gpuOnly ? " (GPU only)" : " (4 groups)"));
    return c;
}

static string Tick(Computer c, string tag)
{
    try
    {
        foreach (var hw in c.Hardware) hw.Update();
        var cpu = c.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.Cpu);
        var gpu = c.Hardware.FirstOrDefault(h => h.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel);
        var load = cpu?.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Load && s.Name == "CPU Total")?.Value;
        var vram = gpu?.Sensors.FirstOrDefault(s => s.SensorType == SensorType.SmallData && s.Name == "GPU Memory Used")?.Value;
        return tag + " OK  cpu=" + (load?.ToString() ?? "—") + " vram=" + (vram?.ToString() ?? "—");
    }
    catch (Exception ex) { return tag + " FAIL  " + ex.GetType().Name; }
}

Console.WriteLine("【2】A(4组) 开着，B(GPU) 开着不关 —— A 还能读吗？");
var a2 = Open("A", false); var b2 = Open("B", true);
Thread.Sleep(300);
Console.WriteLine("  " + Tick(a2, "A tick0")); Thread.Sleep(200);
Console.WriteLine("  " + Tick(a2, "A tick1"));
try { b2.Close(); } catch { }
Console.WriteLine("  (测试结束，A/B 都关掉)");
try { a2.Close(); } catch { }

Thread.Sleep(500);
Console.WriteLine("【3】B(GPU) 自开自关之后，A(4组) 新开 —— 还能读吗？");
var b3 = Open("B", true); Tick(b3, "B tick0"); b3.Close(); Console.WriteLine("  close B");
var a3 = Open("A", false); Thread.Sleep(300);
Console.WriteLine("  " + Tick(a3, "A tick0")); Thread.Sleep(200);
Console.WriteLine("  " + Tick(a3, "A tick1"));
try { a3.Close(); } catch { }

Thread.Sleep(500);
Console.WriteLine("【4】A 开着；B 开着（不关）；A 被关掉 —— B 还活着吗？");
var a4 = Open("A", false); var b4 = Open("B", true); Thread.Sleep(300);
Console.WriteLine("  " + Tick(b4, "B tick0"));
a4.Close(); Console.WriteLine("  close A");
Thread.Sleep(200);
Console.WriteLine("  " + Tick(b4, "B tick1"));
try { b4.Close(); } catch { }
