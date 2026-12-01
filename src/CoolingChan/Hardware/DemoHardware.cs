namespace CoolingChan.Hardware;

/// <summary>
/// Fake laptop with a simple thermal model, used with --demo (no admin, no Acer hardware).
/// Load follows a slow script: idle, gaming burst, render spike, cool-down.
/// </summary>
public sealed class DemoHardware : IFanHardware
{
    private readonly DateTime _start = DateTime.Now;
    private double _cpu = 48, _gpu = 42;
    private FanMode _mode = FanMode.Auto;
    private int _cpuPct = 40, _gpuPct = 40;

    public string Name => "Demo";

    public SensorSample Read()
    {
        double t = (DateTime.Now - _start).TotalSeconds % 240;
        double load = t < 40 ? 8 : t < 120 ? 70 : t < 170 ? 98 : 12;
        double fanCpu = _mode switch { FanMode.Max => 100, FanMode.Custom => _cpuPct, _ => Math.Clamp(load, 30, 80) };
        double fanGpu = _mode switch { FanMode.Max => 100, FanMode.Custom => _gpuPct, _ => Math.Clamp(load, 30, 80) };

        double cpuTarget = 38 + load * 0.62 - fanCpu * 0.18;
        double gpuTarget = 36 + load * 0.55 - fanGpu * 0.16;
        _cpu += (cpuTarget - _cpu) * 0.08 + Random.Shared.NextDouble() - 0.5;
        _gpu += (gpuTarget - _gpu) * 0.06 + Random.Shared.NextDouble() - 0.5;

        return new SensorSample(DateTime.Now, (int)_cpu, (int)_gpu, (int)(_cpu * 0.7),
            (int)(fanCpu * 52), (int)(fanGpu * 50), (float)(load + Random.Shared.Next(-4, 4)));
    }

    private PerfMode _perf = PerfMode.Balanced;
    public IReadOnlyList<PerfMode> SupportedModes { get; } =
        new[] { PerfMode.Eco, PerfMode.Quiet, PerfMode.Balanced, PerfMode.Performance, PerfMode.Turbo };
    public PerfMode? GetPerfMode() => _perf;
    public void SetPerfMode(PerfMode mode) => _perf = mode;

    public void SetMode(FanMode mode) => _mode = mode;
    public void SetSpeed(int cpuPercent, int gpuPercent) { _cpuPct = cpuPercent; _gpuPct = gpuPercent; }
    public void Dispose() { }
}
