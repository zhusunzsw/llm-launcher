using System;
using System.Threading;
using LibreHardwareMonitor.Hardware;

namespace LlmLauncher.Core;

/// <summary>电脑性能采样（LibreHardwareMonitor）：后台线程每秒 Update() 一次传感器，UI 只读快照。
/// 用进程内传感器而非每秒 spawn nvidia-smi —— 后者会每秒闪一个黑窗（llama-monitor README 的坑），
/// 且拿不到内存/CPU 分项。
/// 非管理员运行时 CPU 温度与 Package 功耗恒 0（AMD 需 SMU 权限），故**不采集**这两项，
/// 面板显示「—」而不是假 0。GPU 温度/显存不受影响。
/// 读不到的项一律 null，绝不用 0 顶替。</summary>
public sealed class SystemSampler : IDisposable
{
    /// <summary>一帧读数。null = 本机读不到该项。</summary>
    public readonly record struct Snapshot(
        double? CpuLoadPct,
        double? MemUsedGb,
        double? MemTotalGb,
        double? MemLoadPct,
        double? GpuLoadPct,
        double? GpuMemUsedMib,
        double? GpuMemTotalMib,
        double? GpuTempC,
        double? GpuPowerW,
        string? GpuName,
        bool Available,
        string? Error);

    private readonly object _gate = new();
    private readonly ManualResetEventSlim _stop = new(false);
    private readonly Thread _thread;
    private Computer? _pc;
    private Snapshot _snap = new(null, null, null, null, null, null, null, null, null, null, false, "正在初始化…");

    public SystemSampler()
    {
        _thread = new Thread(Loop) { IsBackground = true, Name = "sys-sampler" };
        _thread.Start();
    }

    /// <summary>取最近一帧（不阻塞；采样线程没跟上时给的是上一帧）。</summary>
    public Snapshot Read()
    {
        lock (_gate) return _snap;
    }

    private void Publish(Snapshot s)
    {
        lock (_gate) _snap = s;
    }

    private void Loop()
    {
        while (!_stop.IsSet)
        {
            if (_pc == null)
            {
                try
                {
                    var pc = new Computer { IsCpuEnabled = true, IsGpuEnabled = true, IsMemoryEnabled = true };
                    pc.Open();
                    _pc = pc;
                }
                catch (Exception ex)
                {
                    Publish(new Snapshot(null, null, null, null, null, null, null, null, null, null, false,
                                        "硬件监控不可用：" + ex.Message));
                    if (_stop.Wait(5000)) break;
                    continue;
                }
            }

            try
            {
                foreach (var hw in _pc.Hardware)
                {
                    hw.Update();
                    foreach (var sub in hw.SubHardware) sub.Update();
                }
                Publish(Build(_pc));
            }
            catch (Exception ex)
            {
                Publish(new Snapshot(null, null, null, null, null, null, null, null, null, null, false, ex.Message));
            }

            if (_stop.Wait(1000)) break;
        }

        try { _pc?.Close(); } catch { /* 关闭驱动失败无所谓，进程要退了 */ }
    }

    private static Snapshot Build(Computer pc)
    {
        double? cpuLoad = null;
        double? memUsed = null, memTotal = null, memLoad = null;
        double? gpuLoad = null, gpuMemUsed = null, gpuMemTotal = null, gpuTemp = null, gpuPower = null;
        string? gpuName = null;

        foreach (var hw in pc.Hardware)
        {
            switch (hw.HardwareType)
            {
                case HardwareType.Cpu:
                    cpuLoad ??= Sensor(hw, SensorType.Load, "CPU Total");
                    break;

                case HardwareType.Memory:
                    // LHM 给两个 Memory 节点：「Virtual Memory」和「Total Memory」（物理）。
                    // 只取物理，否则面板显示的是页面文件大小（本机 11.9/55.6 GB 而非 8.5/31.6 GB）。
                    if (hw.Name != "Total Memory") break;
                    memUsed ??= Sensor(hw, SensorType.Data, "Memory Used");
                    memLoad ??= Sensor(hw, SensorType.Load, "Memory");
                    if (memTotal == null && memUsed is { } used && Sensor(hw, SensorType.Data, "Memory Available") is { } free)
                        memTotal = used + free;
                    break;

                case HardwareType.GpuNvidia:
                case HardwareType.GpuAmd:
                case HardwareType.GpuIntel:
                    gpuName ??= hw.Name;
                    gpuLoad ??= Sensor(hw, SensorType.Load, "GPU Core");
                    gpuTemp ??= Sensor(hw, SensorType.Temperature, "GPU Core");
                    gpuMemTotal ??= Sensor(hw, SensorType.SmallData, "GPU Memory Total");
                    gpuMemUsed ??= Sensor(hw, SensorType.SmallData, "GPU Memory Used");
                    gpuPower ??= Sensor(hw, SensorType.Power, "GPU Package")
                              ?? Sensor(hw, SensorType.Power, "GPU Power");
                    break;
            }
        }

        return new Snapshot(cpuLoad, memUsed, memTotal, memLoad, gpuLoad, gpuMemUsed, gpuMemTotal,
                            gpuTemp, gpuPower, gpuName, cpuLoad != null || memUsed != null, null);
    }

    /// <summary>按「类型 + 名称」取传感器值。LHM 的 Value 是 float?，NaN 视为读不到。</summary>
    private static double? Sensor(IHardware hw, SensorType type, string name)
    {
        foreach (var s in hw.Sensors)
            if (s.SensorType == type && s.Name == name && s.Value is { } v && !float.IsNaN(v))
                return v;
        return null;
    }

    public void Dispose()
    {
        _stop.Set();
        _thread.Join(3000);   // 等它 Close() 掉驱动句柄再走，别让退出时留半开的 LHM
        _stop.Dispose();
    }
}
