using CoolingChan.Brain;
using CoolingChan.Core;
using CoolingChan.Hardware;
using Xunit;

namespace CoolingChan.Tests;

/// <summary>Regression tests for the issues reported on GitHub (#1 to #3).</summary>
[Collection(SharedStateCollection.Name)]
public class IssueTests
{
    private static SensorSample S(DateTime t, int cpu, int gpu, float load = 20) => new(t, cpu, gpu, 40, 3000, 3000, load);

    // #2: a valid reading at the limit must trigger MAX in that same tick
    [Fact]
    public void Issue2_first_reading_at_the_limit_triggers_max()
    {
        var brain = new CoolingBrain(new BrainMemory()) { Personality = Personality.Balanced };
        var t = DateTime.Now;
        for (int i = 0; i < 20; i++) brain.Tick(S(t = t.AddSeconds(2), 50, 45));

        var (cmd, _) = brain.Tick(S(t = t.AddSeconds(2), 95, 45, 100));

        Assert.True(brain.InEmergency);
        Assert.Equal(FanMode.Max, cmd.Mode);
    }

    [Fact]
    public void Issue2_gpu_reading_at_the_limit_triggers_max()
    {
        var brain = new CoolingBrain(new BrainMemory()) { Personality = Personality.Balanced };
        var t = DateTime.Now;
        for (int i = 0; i < 20; i++) brain.Tick(S(t = t.AddSeconds(2), 50, 45));

        brain.Tick(S(t = t.AddSeconds(2), 55, 86));

        Assert.True(brain.InEmergency);
    }

    // #3: a GPU coming back from "absent" (0) at a steady temperature is not a heat spike
    [Fact]
    public void Issue3_gpu_returning_from_absent_does_not_trigger_max()
    {
        var brain = new CoolingBrain(new BrainMemory()) { Personality = Personality.Balanced };
        var t = DateTime.Now;
        for (int i = 0; i < 20; i++) brain.Tick(S(t = t.AddSeconds(2), 50, 0));

        FanCommand cmd = default;
        for (int i = 0; i < 4; i++) (cmd, _) = brain.Tick(S(t = t.AddSeconds(2), 50, 50));

        Assert.False(brain.InEmergency);
        Assert.Equal(FanMode.Custom, cmd.Mode);
        Assert.True(Math.Abs(brain.GpuSlope) < 5, $"GPU slope should be ~0, was {brain.GpuSlope:0.0}");
    }

    [Fact]
    public void Issue3_cpu_is_still_watched_while_the_gpu_is_absent()
    {
        var brain = new CoolingBrain(new BrainMemory()) { Personality = Personality.Balanced };
        var t = DateTime.Now;
        for (int i = 0; i < 20; i++) brain.Tick(S(t = t.AddSeconds(2), 50, 0));

        brain.Tick(S(t = t.AddSeconds(2), 93, 0, 100));

        Assert.True(brain.InEmergency);
    }

    // #1: if the switch back to Auto fails, keep retrying while telemetry is down
    [Fact]
    public void Issue1_retries_auto_until_the_firmware_accepts_it()
    {
        using var env = new TestEnvironment();
        var hw = new FakeHardware { FailReads = true, FailSetModeTimes = 1 };
        using var app = env.Controller(hw);

        app.SetControl(ControlMode.Manual);
        app.SetManual(30, 30);
        hw.FailReads = false;
        app.TickForTest();                       // manual 30 % applied
        Assert.Equal(FanMode.Custom, hw.LastMode);

        hw.FailReads = true;
        for (int i = 0; i < 3; i++) app.TickForTest(); // 3rd failure: Auto attempt fails
        Assert.Equal(FanMode.Custom, hw.LastMode);
        Assert.NotEqual(FanMode.Auto, app.Current.Mode); // not reported as Auto

        app.TickForTest();                       // 4th failure: retried, succeeds
        Assert.Equal(FanMode.Auto, hw.LastMode);
        Assert.Equal(FanMode.Auto, app.Current.Mode);
    }
}

/// <summary>Scriptable hardware for controller tests.</summary>
internal sealed class FakeHardware : IFanHardware
{
    public bool FailReads { get; set; }
    public int FailSetModeTimes { get; set; }
    public FanMode LastMode { get; private set; } = FanMode.Auto;
    public string Name => "Fake";

    public SensorSample Read()
    {
        if (FailReads) throw new IOException("sensor down");
        return new SensorSample(DateTime.Now, 55, 50, 40, 3000, 3000, 20);
    }

    public void SetMode(FanMode mode)
    {
        if (mode == FanMode.Auto && FailSetModeTimes > 0) { FailSetModeTimes--; throw new IOException("WMI busy"); }
        LastMode = mode;
    }

    public void SetSpeed(int cpuPercent, int gpuPercent) { }
    public IReadOnlyList<PerfMode> SupportedModes { get; } = new[] { PerfMode.Balanced };
    public PerfMode? GetPerfMode() => PerfMode.Balanced;
    public void SetPerfMode(PerfMode mode) { }
    public void Dispose() { }
}

/// <summary>Temporary settings folder and a UI sync context for AppController.</summary>
internal sealed class TestEnvironment : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "coolingchan-tests-" + Guid.NewGuid().ToString("N"));
    private readonly string _oldFolder = Settings.Folder;

    public TestEnvironment()
    {
        Settings.Folder = _dir;
        SynchronizationContext.SetSynchronizationContext(new System.Windows.Forms.WindowsFormsSynchronizationContext());
    }

    public AppController Controller(IFanHardware hw) => new(hw, new Settings(), startTimer: false);

    public void Dispose()
    {
        Settings.Folder = _oldFolder;
        try { Directory.Delete(_dir, true); } catch { }
    }
}
