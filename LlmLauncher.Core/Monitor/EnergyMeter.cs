using System;

namespace LlmLauncher.Core;

/// <summary>
/// 电量表：按「功率 × 时长」积分出 Wh（`Σ P(t)·Δt`），电费由调用方乘单价。
/// 某一路这一秒没有读数（传感器读不到 / 引擎没自报）就**不计**那一路 —— 宁可少算，不拿 0 顶替，
/// 所以金额是「有读数的那些时段」的下限估计，而不是凭空猜整机功耗。
/// 会话级：换会话由调用方 <see cref="Reset"/>。
/// </summary>
public sealed class EnergyMeter
{
    /// <summary>两次采样间隔超过这个数就当断档（界面切走、机器休眠），既不累加也不把缺口当满载。</summary>
    private const double MaxGapSeconds = 30;

    private DateTime? _last;

    public double GpuWh { get; private set; }
    public double CpuWh { get; private set; }

    /// <summary>至少有一路读数的累计秒数 —— 用来告诉用户这段金额覆盖了多长。</summary>
    public double CoveredSeconds { get; private set; }

    /// <summary>没读数或断档的段数（用于「部分」标注）。</summary>
    public int Gaps { get; private set; }

    public double TotalWh => GpuWh + CpuWh;

    public bool HasReading => CoveredSeconds > 0;

    public void Reset()
    {
        _last = null;
        GpuWh = 0;
        CpuWh = 0;
        CoveredSeconds = 0;
        Gaps = 0;
    }

    /// <summary>恢复上次会话的累计读数（重启后仍能显示「上次会话」）。_last 置空：重启后的首帧只定新基线，不跨进程续积。</summary>
    public void Restore(double gpuWh, double cpuWh, double coveredSeconds, int gaps)
    {
        GpuWh = Math.Max(0, gpuWh);
        CpuWh = Math.Max(0, cpuWh);
        CoveredSeconds = Math.Max(0, coveredSeconds);
        Gaps = Math.Max(0, gaps);
        _last = null;
    }

    /// <param name="gpuW">显卡功耗（瓦）；null = 这次没读到。</param>
    /// <param name="cpuW">CPU 功耗（瓦）；null = 这次没读到（非管理员 + PawnIO 不通时恒 null）。</param>
    /// <param name="now">采样时刻（同一时基，调用方给 DateTime.Now）。</param>
    public void Sample(double? gpuW, double? cpuW, DateTime now)
    {
        if (_last is { } previous)
        {
            var seconds = (now - previous).TotalSeconds;
            if (seconds > MaxGapSeconds)
            {
                Gaps++;
            }
            else if (seconds > 0)
            {
                var counted = false;
                if (gpuW is { } g && g > 0)
                {
                    GpuWh += g * seconds / 3600.0;
                    counted = true;
                }
                if (cpuW is { } c && c > 0)
                {
                    CpuWh += c * seconds / 3600.0;
                    counted = true;
                }
                if (counted) CoveredSeconds += seconds;
                else Gaps++;
            }
        }

        _last = now;
    }
}
