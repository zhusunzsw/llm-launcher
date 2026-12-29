using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LibreHardwareMonitor.Hardware;

namespace LlmLauncher.Core;

/// <summary>电脑性能采样（LibreHardwareMonitor）：后台线程每秒 Update() 一次传感器，UI 只读快照。
/// 用进程内传感器而非每秒 spawn nvidia-smi —— 后者会每秒闪一个黑窗（llama-monitor README 的坑），
/// 且拿不到内存/CPU 分项。
///
/// 磁盘读写 / PCIe 吞吐也在这里取：LHM 0.9.6 的 Storage 组给「Read Rate / Write Rate」、GPU 给
/// 「GPU PCIe Rx / Tx」（都是 SensorType.Throughput，单位 B/s）—— 于是这两格不再依赖引擎自报，
/// 非 strata 引擎、甚至引擎没启动时也有读数。**Storage 组需要管理员**（SMART 走物理盘句柄），
/// 非管理员枚举不到盘 → 磁盘恒 null，面板回退引擎自报；GPU 的 PCIe 吞吐不需要管理员。
///
/// CPU 温度/功耗走 PawnIO 驱动通道。LHM 0.9.5 用 `\\.\PawnIO` 打开设备，在 PawnIO 2.x 上打不开；
/// 0.9.6 改成 `\\?\GLOBALROOT\Device\PawnIO` —— 这是「以管理员运行仍读不到 CPU 温度」的根因
/// （通道不通时 LHM 的 PawnIo.Execute() 静默返回全 0，所以表现为 0 而不是 null）。
/// 读不到的项一律 null，绝不用 0 顶替。</summary>
public sealed class SystemSampler : IAsyncDisposable
{
    /// <summary>有监控视图时的采样间隔（传感器全量 Update 一次约几毫秒到几十毫秒）。</summary>
    private const int ActiveIntervalMs = 1000;

    /// <summary>没有视图时只服务电费积分：2–5 秒一帧即可，EnergyMeter 按时间戳差积分，精度不受影响。</summary>
    private const int IdleIntervalMs = 3000;

    /// <summary>只有「有视图 + 会话在跑」才值得 1 秒全量 Update（要跟 tok/s 对齐）；
    /// 只是开着监控页看硬件时降到 2 秒 —— 实测 1 秒节拍的 LHM 全量 Update 占单核 12~14 个点。</summary>
    private const int WatchIntervalMs = 2000;

    /// <summary>一帧读数。null = 本机读不到该项。</summary>
    public readonly record struct Snapshot(
        double? CpuLoadPct,
        double? CpuTempC,
        double? CpuPowerW,
        double? MemUsedGb,
        double? MemTotalGb,
        double? MemAvailGb,
        double? GpuLoadPct,
        double? GpuMemUsedMib,
        double? GpuMemTotalMib,
        double? GpuTempC,
        double? GpuPowerW,
        double? GpuFanPct,
        double? GpuClockMhz,
        double? GpuMemTempC,
    double? SsdTempC,
        string? GpuName,
        double? DiskReadMbs,
        double? DiskWriteMbs,
        double? PcieRxMbs,
        double? PcieTxMbs,
        bool Available,
        string? Error);

    private readonly object _gate = new();
    private readonly ManualResetEventSlim _stop = new(false);
    private readonly object _disposeGate = new();
    private readonly TaskCompletionSource<bool> _stopped =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task? _disposeTask;

    // 空闲时不再轮询传感器；视图/会话重新出现时用它立刻打断等待，别让面板等满 3 秒。
    private readonly AutoResetEvent _wake = new(false);
    private volatile bool _sessionActive;
    private readonly Thread _thread;
    private Computer? _pc;
    private Snapshot _snap = Fail("正在初始化…");
    private volatile bool _viewActive = true;   // 默认按有视图起步，MonitorViewModel 构造后立刻按实际可见性改写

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

    /// <summary>IR-09：监控页/独立壳打开时回 1 秒；没人看时降到 3 秒（积分仍按时间戳，不受影响）。</summary>
    public bool ViewActive
    {
        set
        {
            _viewActive = value;
            if (value) _wake.Set();
        }
    }

    /// <summary>P1：会话在跑（启动/运行/停止中）才需要传感器；停掉且没人看时整段跳过 Update，只留线程待命。</summary>
    public bool SessionActive
    {
        set
        {
            _sessionActive = value;
            if (value) _wake.Set();
        }
    }

    private void Publish(Snapshot s)
    {
        lock (_gate) _snap = s;
    }

    private void Loop()
    {
        while (!_stop.IsSet)
        {
            // 没有视图也没有会话：不碰 LHM（每秒全量 Update 是常驻 CPU 的大头），等唤醒即可。
            if (!_viewActive && !_sessionActive)
            {
                _wake.WaitOne(IdleIntervalMs);
                continue;
            }

            if (_pc == null)
            {
                try
                {
                    var pc = new Computer
                    {
                        IsCpuEnabled = true, IsGpuEnabled = true, IsMemoryEnabled = true,
                        IsStorageEnabled = true,   // 磁盘读写速率（Throughput「Read Rate / Write Rate」）只有这个组给
                    };
                    pc.Open();
                    _pc = pc;
                }
                catch (Exception ex)
                {
                    Publish(Fail("硬件监控不可用：" + ex.Message));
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
                Publish(Fail(ex.Message));
            }

            _wake.WaitOne(_viewActive
                ? _sessionActive ? ActiveIntervalMs : WatchIntervalMs
                : IdleIntervalMs);
        }

        try { _pc?.Close(); } catch { /* 关闭驱动失败无所谓，进程要退了 */ }
        finally
        {
            _wake.Dispose();
            _stop.Dispose();
            _stopped.TrySetResult(true);
        }
    }

    private static Snapshot Fail(string error) => new(
        null, null, null, null, null, null, null, null, null, null, null,         // CPU+内存(6) / GPU 占用/显存/温度/功耗(5)
        null, null, null,                                                         // 风扇 / 核心频率 / 显存结温
        null,                                                                     // SSD 温度
        null,                                                                     // GPU 名字
        null, null, null, null,                                                   // 磁盘读写 / PCIe 收发
        false, error);

    private static Snapshot Build(Computer pc)
    {
        double? cpuLoad = null, cpuTemp = null, cpuPower = null;
        double? memUsed = null, memTotal = null, memAvail = null;
        double? gpuLoad = null, gpuMemUsed = null, gpuMemTotal = null, gpuTemp = null, gpuPower = null;
        double? gpuFan = null, gpuClock = null, gpuMemTemp = null;
        double? ssdTemp = null;
        string? gpuName = null;
        // 以下是 LHM 的 Throughput 传感器原值，单位 **字节/秒**（不是 MiB/s，换算放在返回处）。
        double? diskReadBps = null, diskWriteBps = null, pcieRxBps = null, pcieTxBps = null;

        // 多 GPU 机器只从同一块主 GPU 取所有字段，避免把核显的占用和独显的显存拼成一张快照。
        var primaryGpu = pc.Hardware
            .Where(h => h.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel)
            .OrderByDescending(h => h.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd ? 1 : 0)
            .ThenByDescending(h => Sensor(h, SensorType.SmallData, "GPU Memory Total") ?? 0)
            .FirstOrDefault();

        foreach (var hw in pc.Hardware)
        {
            switch (hw.HardwareType)
            {
                case HardwareType.Cpu:
                    cpuLoad ??= Sensor(hw, SensorType.Load, "CPU Total");

                    // PawnIO 通道不通时 LHM 返回 0 而不是 null（PawnIo.Execute 失败即 return new long[]）。
                    // 0 °C / 0 W 对一颗在跑的 CPU 不可能，按读不到处理，免得把假 0 画成真读数。
                    var t = Sensor(hw, SensorType.Temperature, "Core (Tctl/Tdie)")
                         ?? Sensor(hw, SensorType.Temperature, "Core (Tctl)")
                         ?? Sensor(hw, SensorType.Temperature, "Core (Tdie)");
                    if (t is > 0) cpuTemp ??= t;

                    if (Sensor(hw, SensorType.Power, "Package") is { } pw and > 0) cpuPower ??= pw;
                    break;

                case HardwareType.Memory:
                    // LHM 给两个 Memory 节点：「Virtual Memory」和「Total Memory」（物理）。
                    // 只取物理，否则面板显示的是页面文件大小（本机 11.9/55.6 GB 而非 8.5/31.6 GB）。
                    if (hw.Name != "Total Memory") break;
                    memUsed ??= Sensor(hw, SensorType.Data, "Memory Used");
                    // Available 就是 Windows 的「可用」（含 standby），比「总量 − 已用」更贴近任务管理器那一栏；
                    // 面板的「余 X GB」优先用它。拿不到时面板退回相减。
                    memAvail ??= Sensor(hw, SensorType.Data, "Memory Available");
                    if (memTotal == null && memUsed is { } used && memAvail is { } free)
                        memTotal = used + free;
                    break;

                case HardwareType.GpuNvidia:
                case HardwareType.GpuAmd:
                case HardwareType.GpuIntel:
                    if (!ReferenceEquals(hw, primaryGpu)) break;
                    gpuName = hw.Name;
                    gpuLoad ??= Sensor(hw, SensorType.Load, "GPU Core");
                    gpuTemp ??= Sensor(hw, SensorType.Temperature, "GPU Core");
                    gpuMemTotal ??= Sensor(hw, SensorType.SmallData, "GPU Memory Total");
                    gpuMemUsed ??= Sensor(hw, SensorType.SmallData, "GPU Memory Used");
                    gpuPower ??= Sensor(hw, SensorType.Power, "GPU Package")
                              ?? Sensor(hw, SensorType.Power, "GPU Power");
                    pcieRxBps ??= Sensor(hw, SensorType.Throughput, "GPU PCIe Rx");
                    pcieTxBps ??= Sensor(hw, SensorType.Throughput, "GPU PCIe Tx");
                    // 风扇：NVIDIA 的 Fan 传感器值本身是百分比。**0 是合法读数**（风扇停转），不套 CPU 那条 >0 守卫。
                    gpuFan ??= SensorLike(hw, SensorType.Fan, "Fan");
                    // 核心频率只认 "GPU Core"，"GPU Memory" 是显存时钟，差一个数量级。
                    gpuClock ??= Sensor(hw, SensorType.Clock, "GPU Core");
                    // 显存结温（GDDR6X 才有）；没有就退到热点温度，再没有留 null。
                    gpuMemTemp ??= SensorLike(hw, SensorType.Temperature, "Memory Junction")
                                ?? SensorLike(hw, SensorType.Temperature, "Hot Spot");
                    break;

                case HardwareType.Storage:
                    // 每个物理盘一条，全盘相加 —— 与 strata（psutil.disk_io_counters）的合计口径一致。
                    // 非管理员时 LHM 枚举不到盘，这里恒 null，面板退回引擎自报（strata）或显「—」。
                    if (Sensor(hw, SensorType.Throughput, "Read Rate") is { } rr) diskReadBps = (diskReadBps ?? 0) + rr;
                    if (Sensor(hw, SensorType.Throughput, "Write Rate") is { } ww) diskWriteBps = (diskWriteBps ?? 0) + ww;
                    // SSD 温度：**只取复合温度**。LHM 的 Storage 组把 SMART 里几路温度都摊成传感器：
                    // 「Composite Temperature」（真实读数）、「Temperature 2」（第二路，驱动未初始化时常是怪值）、
                    // 以及「Warning / Critical Temperature」—— 那是**告警阈值**不是读数。
                    // 曾按「所有 Temperature 取最大」实现，于是 WD SN770 报出 87 ℃（= 它的告警阈值），
                    // 而 CrystalDiskInfo 同时只显示 45 ℃。多盘仍然取最热的盘：要盯的是过热的那个。
                    var driveTemp = PickDriveTemp(hw.Sensors
                        .Where(x => x.SensorType == SensorType.Temperature)
                        .Select(x => (x.Name, (double?)x.Value)));
                    if (driveTemp is { } dt && (ssdTemp is null || dt > ssdTemp)) ssdTemp = dt;
                    break;
            }
        }

        // B/s → MiB/s（面板按「MB/s」显示；strata 自报也是 KB/1024 折出来的同一量级）。
        return new Snapshot(cpuLoad, cpuTemp, cpuPower, memUsed, memTotal, memAvail,
                            gpuLoad, gpuMemUsed, gpuMemTotal, gpuTemp, gpuPower,
                            gpuFan, gpuClock, gpuMemTemp, ssdTemp, gpuName,
                            diskReadBps / 1048576.0, diskWriteBps / 1048576.0,
                            pcieRxBps / 1048576.0, pcieTxBps / 1048576.0,
                            cpuLoad != null || memUsed != null, null);
    }

    /// <summary>按「类型 + 名称」取传感器值。LHM 的 Value 是 float?，NaN 视为读不到。</summary>
    private static double? Sensor(IHardware hw, SensorType type, string name)
    {
        foreach (var s in hw.Sensors)
            if (s.SensorType == type && s.Name == name && s.Value is { } v && !float.IsNaN(v))
                return v;
        return null;
    }

    /// <summary>按「类型 + 名称包含子串」取传感器值：风扇/热点这类名字带序号或平台差异（"GPU Fan"、"Hot Spot"），
    /// 用全等匹配会整天读不到。仍只在本机传感器上做一次线性扫描，不新增反射。</summary>
    /// <summary>
    /// 从一台盘的若干温度传感器里挑出「当前温度」。优先复合温度，其次叫 Temperature 的那一路；
    /// 都缺时退化为「非阈值传感器里的最低值」—— 宁可少报，也不能把未初始化的传感器当成过热。
    /// </summary>
    internal static double? PickDriveTemp(IEnumerable<(string Name, double? Value)> sensors)
    {
        double? fallback = null;
        foreach (var (name, value) in sensors)
        {
            if (value is not { } v) continue;
            if (string.Equals(name, "Composite Temperature", StringComparison.OrdinalIgnoreCase)) return v;
            if (string.Equals(name, "Temperature", StringComparison.OrdinalIgnoreCase)) return v;
            if (IsThresholdSensor(name)) continue;
            if (fallback is null || v < fallback) fallback = v;
        }
        return fallback;
    }

    /// <summary>自检：SN770 同时给 Composite 45 与 Warning 87，必须取 45。</summary>
    internal static void RunSelfTest()
    {
        static void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException("SystemSampler selftest " + message);
        }

        Check(PickDriveTemp(new[] { ("Composite Temperature", (double?)45), ("Warning Temperature", (double?)87) }) == 45,
            "复合温度优先于告警阈值");
        Check(PickDriveTemp(new[] { ("Temperature", (double?)41), ("Temperature 2", (double?)87) }) == 41,
            "宁可取 Temperature 也不取 Temperature 2");
        Check(PickDriveTemp(new[] { ("Warning Temperature", (double?)87), ("Critical Temperature", (double?)92) }) is null,
            "只有阈值传感器时返回 null 而不是 87");
        Check(PickDriveTemp(new[] { ("Temperature 2", (double?)38), ("Temperature 3", (double?)41) }) == 38,
            "退化路径取最低值");
        Check(PickDriveTemp(Array.Empty<(string, double?)>()) is null, "空输入");
    }

    /// <summary>SMART 里的告警/临界阈值是「传感器」，但它是限值不是当前读数。</summary>
    private static bool IsThresholdSensor(string name) =>
        name.Contains("Warning", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Critical", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Threshold", StringComparison.OrdinalIgnoreCase);

    private static double? SensorLike(IHardware hw, SensorType type, string fragment)
    {
        foreach (var s in hw.Sensors)
            if (s.SensorType == type && s.Name.Contains(fragment, StringComparison.OrdinalIgnoreCase)
                && s.Value is { } v && !float.IsNaN(v))
                return v;
        return null;
    }

    /// <summary>「启动前显存预检」独占的 GPU 专用 Computer：**只开一次、进程内一直复用、绝不 Close**。
    /// 这不是图省事 —— LHM 的 Ring0 是**进程级共享**状态，**任何** Computer.Close() 都会把它关掉，
    /// 而同进程里还活着的、带 CPU 组的采样 Computer 之后每次 hw.Update() 都抛 NullReferenceException
    /// 且**永不恢复**：监控窗开着时点「启动服务」，每次启动都把面板永久打成一排「—」、底栏只剩一句 NRE。
    /// GPU 专用实例与别人互不伤害：实测 CPU 组实例被关掉后它照样读，它自己不关就谁也伤不到。
    /// 代价是这个驱动句柄留到进程退出 —— 相对「面板永久变瞎」不值一提。
    /// 只在 UI 线程调用（唯一调用点是「确认启动」），与采样线程不同步，故不加锁。</summary>
    private static Computer? _probe;

    /// <summary>一次性读显存（MiB）：启动前的预算检查用，复用 <see cref="_probe"/>（理由见上）。
    /// 读不到一律 null（无显卡 / 驱动不给 SmallData / LHM 打不开），调用方据此**不提示**。
    /// ponytail: 同步调用、约 0.3 s，只放在「确认启动」这种已经停下来的路口；要放到高频路径上就得改成后台。</summary>
    public static (double FreeMib, double TotalMib)? ProbeVram()
    {
        var gpu = ProbeGpu();
        return gpu is null ? null : (gpu.Value.FreeMib, gpu.Value.TotalMib);
    }

    /// <summary>一次性读显卡名称与显存（MiB）；与 <see cref="ProbeVram"/> 共用同一只 GPU 专用实例，同样不开第二次、不 Close。</summary>
    public static (string Name, double FreeMib, double TotalMib)? ProbeGpu()
    {
        try
        {
            var pc = _probe ??= OpenProbe();
            foreach (var hw in pc.Hardware)
            {
                if (hw.HardwareType is not (HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel))
                    continue;
                hw.Update();
                foreach (var sub in hw.SubHardware) sub.Update();
                var total = Sensor(hw, SensorType.SmallData, "GPU Memory Total");
                var used = Sensor(hw, SensorType.SmallData, "GPU Memory Used");
                if (total is { } t && t > 0 && used is { } u)
                    return (hw.Name ?? string.Empty, Math.Max(0, t - u), t);
            }
            return null;
        }
        catch { return null; }
        // 注意：这里**没有** Close —— 见 _probe 的说明，关掉它会打死还活着的监控窗采样线程。
    }

    private static Computer OpenProbe()
    {
        var pc = new Computer { IsGpuEnabled = true };
        pc.Open();
        return pc;
    }

    public ValueTask DisposeAsync()
    {
        lock (_disposeGate)
        {
            if (_disposeTask is null)
            {
                try { _stop.Set(); } catch (ObjectDisposedException) { }
                try { _wake.Set(); } catch (ObjectDisposedException) { }
                _disposeTask = _stopped.Task;
            }
            return new ValueTask(_disposeTask);
        }
    }
}
