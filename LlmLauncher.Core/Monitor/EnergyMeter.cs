using System;

namespace LlmLauncher.Core;

/// <summary>
/// 电量表：按「功率 × 时长」积分出 Wh（`Σ P(t)·Δt`）。
/// 某一路这次没有读数就**不计**那一路 —— 宁可少算，不拿 0 顶替。
/// 进程级：打开程序开始累计，退出即清零，不持久化（调用方在 UI 上只显示一个总量）。
/// </summary>
public sealed class EnergyMeter
{
    private DateTime? _last;

    public double GpuWh { get; private set; }
    public double CpuWh { get; private set; }

    public double TotalWh => GpuWh + CpuWh;

    public bool HasReading => TotalWh > 0;

    /// <param name="gpuW">显卡功耗（瓦）；null = 这次没读到。</param>
    /// <param name="cpuW">CPU 功耗（瓦）；null = 这次没读到（非管理员 + PawnIO 不通时恒 null）。</param>
    /// <param name="now">采样时刻（同一时基，调用方给 DateTime.Now）。</param>
    public void Sample(double? gpuW, double? cpuW, DateTime now)
    {
        if (_last is { } previous)
        {
            var seconds = (now - previous).TotalSeconds;
            if (seconds > 0)
            {
                if (gpuW is { } g && g > 0) GpuWh += g * seconds / 3600.0;
                if (cpuW is { } c && c > 0) CpuWh += c * seconds / 3600.0;
            }
        }

        _last = now;
    }
}
