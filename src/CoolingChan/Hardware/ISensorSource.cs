namespace CoolingChan.Hardware;

/// <summary>One snapshot of everything Cooling-chan watches.</summary>
public readonly record struct SensorSample(
    DateTime Time,
    int CpuTemp,
    int GpuTemp,
    int SysTemp,
    int CpuFanRpm,
    int GpuFanRpm,
    float CpuLoad)
{
    public int Hottest => Math.Max(CpuTemp, GpuTemp);
}

public enum FanMode
{
    Auto = 1,   // firmware decides
    Max = 2,    // "turbo"
    Custom = 3, // fixed percentages set through SetFanSpeed
}

/// <summary>Abstraction over the hardware so the UI can run in demo mode.</summary>
public interface IFanHardware : IDisposable
{
    string Name { get; }
    SensorSample Read();
    void SetMode(FanMode mode);
    void SetSpeed(int cpuPercent, int gpuPercent);
}
