using CoolingChan.Brain;
using CoolingChan.Core;
using CoolingChan.Hardware;
using Xunit;

namespace CoolingChan.Tests;

/// <summary>Regression tests for issues #6 to #18.</summary>
[Collection(SharedStateCollection.Name)]
public class IssueTests2
{
    private static SensorSample S(DateTime t, int cpu, int gpu, float load = 20) => new(t, cpu, gpu, 40, 3000, 3000, load);

    // ---- brain ------------------------------------------------------------------------

    // #8: selecting a mode/personality (Reset) must not cut the emergency short
    [Fact]
    public void Issue8_reset_keeps_the_emergency_and_its_calm_period()
    {
        var brain = new CoolingBrain(new BrainMemory());
        var t = DateTime.Now;
        for (int i = 0; i < 20; i++) brain.Tick(S(t = t.AddSeconds(2), 50, 45));
        brain.Tick(S(t = t.AddSeconds(2), 95, 45));
        brain.Tick(S(t = t.AddSeconds(2), 50, 45));
        Assert.True(brain.InEmergency);

        brain.Reset();
        var (cmd, _) = brain.Tick(S(t = t.AddSeconds(2), 50, 45));

        Assert.True(brain.InEmergency);
        Assert.Equal(FanMode.Max, cmd.Mode);
    }

    // #10: a long gap (sleep) during recovery restarts the 12 s calm requirement
    [Fact]
    public void Issue10_sleep_during_recovery_restarts_the_calm_timer()
    {
        // reference run: how many calm samples it takes to leave MAX
        static CoolingBrain Spiked(ref DateTime t)
        {
            var b = new CoolingBrain(new BrainMemory());
            for (int i = 0; i < 20; i++) b.Tick(S(t = t.AddSeconds(2), 50, 45));
            b.Tick(S(t = t.AddSeconds(2), 95, 45));
            return b;
        }
        var t1 = DateTime.Now;
        var reference = Spiked(ref t1);
        int toExit = 0;
        while (reference.InEmergency && toExit < 100) { reference.Tick(S(t1 = t1.AddSeconds(2), 50, 45)); toExit++; }
        Assert.True(toExit > 2 && toExit < 100);

        // same run, but the laptop sleeps for an hour one sample before the exit
        var t = DateTime.Now;
        var brain = Spiked(ref t);
        for (int i = 0; i < toExit - 1; i++) brain.Tick(S(t = t.AddSeconds(2), 50, 45));
        Assert.True(brain.InEmergency);
        brain.Tick(S(t = t.AddHours(1), 50, 45));
        Assert.True(brain.InEmergency); // the hour asleep is not "observed calm"

        for (int i = 0; i < 8; i++) brain.Tick(S(t = t.AddSeconds(2), 50, 45));
        Assert.False(brain.InEmergency); // 12 s of fresh calm observations end it
    }

    // #11: no lessons from samples taken while someone else drove the fans
    [Fact]
    public void Issue11_learning_waits_for_a_full_window_under_her_control()
    {
        var mem = new BrainMemory();
        var brain = new CoolingBrain(mem) { Learning = false };
        var t = DateTime.Now;
        for (int i = 0; i < 30; i++) brain.Tick(S(t = t.AddSeconds(2), 82, 50, 70));

        brain.Learning = true;
        brain.Reset();
        brain.Tick(S(t = t.AddSeconds(2), 82, 50, 70));
        Assert.Equal(0, mem.Lessons);

        for (int i = 0; i < 20; i++) brain.Tick(S(t = t.AddSeconds(2), 82, 50, 70));
        Assert.True(mem.Lessons > 0); // after a full window of her own control she learns
    }

    // #18 (design decision): with the dGPU off, its fan stays near the floor and only adds the
    // documented share of the CPU load kick (shared heatsink)
    [Fact]
    public void Issue18_absent_gpu_fan_stays_within_floor_plus_half_load_kick()
    {
        var brain = new CoolingBrain(new BrainMemory()) { Personality = Personality.Balanced };
        int floor = Profile.For(Personality.Balanced).Floor;
        var t = DateTime.Now;
        for (int i = 0; i < 20; i++) brain.Tick(S(t = t.AddSeconds(2), 50, 0, 20));
        FanCommand cmd = default;
        for (int i = 0; i < 3; i++) (cmd, _) = brain.Tick(S(t = t.AddSeconds(2), 50, 0, 100));

        Assert.InRange(cmd.GpuPercent, floor, floor + 8);
    }

    // ---- settings ---------------------------------------------------------------------

    // #9: a broken poll interval must not turn the loop into a one-shot timer
    [Theory]
    [InlineData(0, 2)]
    [InlineData(-5, 2)]
    [InlineData(int.MaxValue, 60)]
    [InlineData(3, 3)]
    public void Issue9_poll_interval_is_normalized(int stored, int expected)
    {
        var s = new Settings { PollSeconds = stored };
        s.Normalize();
        Assert.Equal(expected, s.PollSeconds);
    }

    // ---- controller -------------------------------------------------------------------

    // #7: an invalid optional GPU reading must not hide a CPU emergency
    [Fact]
    public void Issue7_invalid_gpu_reading_does_not_hide_a_cpu_emergency()
    {
        using var env = new TestEnvironment();
        var hw = new ScriptedHardware();
        using var app = env.Controller(hw);
        app.SetControl(ControlMode.Manual);
        app.SetManual(30, 30);

        hw.Next = (55, 50);
        app.TickForTest();
        Assert.Equal(FanMode.Custom, hw.Mode);

        hw.Next = (95, 120); // GPU out of range, CPU at the limit
        app.TickForTest();
        Assert.Equal(FanMode.Max, hw.Mode);
    }

    // #13: a half-applied command (mode ok, speed failed) must not leave a stale MAX cached
    [Fact]
    public void Issue13_partial_apply_is_reasserted_on_the_next_emergency()
    {
        using var env = new TestEnvironment();
        var hw = new ScriptedHardware();
        using var app = env.Controller(hw);

        hw.Next = (95, 50);
        app.TickForTest();
        Assert.Equal(FanMode.Max, hw.Mode);

        hw.FailSetSpeed = true; // leaving MAX: Custom is accepted, the speed is not
        hw.Next = (50, 45);
        for (int i = 0; i < 12; i++) app.TickForTest();
        Assert.Equal(FanMode.Custom, hw.Mode);

        hw.Next = (95, 50); // new spike
        app.TickForTest();
        Assert.Equal(FanMode.Max, hw.Mode);
    }

    // #14: the firmware mode is re-asserted every 30 s even if the speed keeps changing
    [Fact]
    public void Issue14_mode_is_reasserted_while_speeds_keep_changing()
    {
        using var env = new TestEnvironment();
        var hw = new ScriptedHardware();
        using var app = env.Controller(hw);
        var clock = DateTime.Now;
        app.Now = () => clock;
        app.SetControl(ControlMode.Manual);

        hw.Next = (55, 50);
        for (int i = 0; i <= 16; i++)
        {
            app.SetManual(i % 2 == 0 ? 30 : 35, 30);
            app.TickForTest();
            clock = clock.AddSeconds(2);
        }

        Assert.True(hw.ModeWrites >= 2, $"expected the mode to be re-asserted, got {hw.ModeWrites} mode writes");
    }

    // #15: losing telemetry is visible, and recovers with the next good reading
    [Fact]
    public void Issue15_telemetry_loss_is_reported_and_clears()
    {
        using var env = new TestEnvironment();
        var hw = new ScriptedHardware();
        using var app = env.Controller(hw);

        hw.Next = (55, 50);
        app.TickForTest();
        Assert.False(app.TelemetryStale);

        hw.FailReads = true;
        app.TickForTest();
        app.TickForTest();
        Assert.True(app.TelemetryStale);

        hw.FailReads = false;
        app.TickForTest();
        Assert.False(app.TelemetryStale);
    }

    // #6: a tick still in flight during shutdown must not touch the hardware afterwards
    [Fact]
    public void Issue6_tick_in_flight_cannot_write_after_dispose()
    {
        using var env = new TestEnvironment();
        var hw = new ScriptedHardware();
        var app = env.Controller(hw);
        app.SetControl(ControlMode.Manual);
        app.SetManual(30, 30);
        hw.Next = (55, 50);

        hw.BlockNextRead();
        var tick = Task.Run(() => app.TickForTest());
        Assert.True(hw.ReadEntered.Wait(5000));

        // synchronous on purpose: the test thread carries a WinForms sync context that is never
        // pumped, so an await here would never resume
        // the read outlives the shutdown (stuck WMI call): Dispose gives up waiting after 3 s,
        // returns the fans to Auto and releases the adapter; only then does the read finish
        var dispose = Task.Run(app.Dispose);
        Assert.True(dispose.Wait(10000));
        hw.ReleaseRead();
        Assert.True(tick.Wait(10000));

        Assert.Equal("SetMode(Auto)", hw.Calls.Last(c => c.StartsWith("Set")));
        Assert.DoesNotContain(hw.Calls.SkipWhile(c => c != "Dispose").Skip(1), c => c.StartsWith("Set"));
    }

    // ---- startup tasks ----------------------------------------------------------------

    // #17: a half-done enable/disable reports failure, and the toggle shows the real state
    [Fact]
    public void Issue17_partial_task_results_are_reported_honestly()
    {
        var registered = new HashSet<string>();
        string? failOn = null;
        var old = StartupTask.Runner;
        StartupTask.Runner = args =>
        {
            string name = args.Split('"')[1];
            if (failOn != null && args.Contains(failOn) && args.Contains(name)) return 1;
            if (args.StartsWith("/Create")) { registered.Add(name); return 0; }
            if (args.StartsWith("/Delete")) return registered.Remove(name) ? 0 : 1;
            if (args.StartsWith("/Query")) return registered.Contains(name) ? 0 : 1;
            return 1;
        };
        try
        {
            failOn = "/Create /TN \"CoolingChan Open\"";
            Assert.False(StartupTask.Set(true));      // second task failed
            Assert.True(StartupTask.IsEnabled());      // ...but logon start is really on

            failOn = "/Delete /TN \"CoolingChan Open\"";
            registered.Add("CoolingChan Open");
            Assert.False(StartupTask.Set(false));      // open task could not be removed
            Assert.False(StartupTask.IsEnabled());     // logon start is off
        }
        finally { StartupTask.Runner = old; }
    }
}

/// <summary>Hardware double that returns scripted readings and records every call.</summary>
internal sealed class ScriptedHardware : IFanHardware
{
    private readonly ManualResetEventSlim _release = new(true);
    private DateTime _time = DateTime.Now;

    public (int Cpu, int Gpu) Next { get; set; } = (55, 50);
    public bool FailReads { get; set; }
    public bool FailSetSpeed { get; set; }
    public bool FailSetMode { get; set; }
    /// <summary>Simulates another tool (NitroSense) changing the mode behind our back.</summary>
    public void ExternalSetMode(FanMode mode) => Mode = mode;
    public FanMode Mode { get; private set; } = FanMode.Auto;
    public int ModeWrites { get; private set; }
    public List<string> Calls { get; } = new();
    public ManualResetEventSlim ReadEntered { get; } = new(false);
    public string Name => "Scripted";

    public void BlockNextRead() { _release.Reset(); ReadEntered.Reset(); }
    public void ReleaseRead() => _release.Set();

    public SensorSample Read()
    {
        ReadEntered.Set();
        _release.Wait();
        lock (Calls) Calls.Add("Read");
        if (FailReads) throw new IOException("sensor down");
        _time = _time.AddSeconds(2);
        return new SensorSample(_time, Next.Cpu, Next.Gpu, 40, 3000, 3000, 20);
    }

    public void SetMode(FanMode mode)
    {
        lock (Calls) Calls.Add($"SetMode({mode})");
        if (FailSetMode) throw new IOException("mode refused");
        Mode = mode;
        ModeWrites++;
    }

    public void SetSpeed(int cpuPercent, int gpuPercent)
    {
        lock (Calls) Calls.Add("SetSpeed");
        if (FailSetSpeed) throw new IOException("speed refused");
    }

    public IReadOnlyList<PerfMode> SupportedModes { get; } = new[] { PerfMode.Balanced };
    public PerfMode? GetPerfMode() => PerfMode.Balanced;
    public void SetPerfMode(PerfMode mode) { }
    public void Dispose() { lock (Calls) Calls.Add("Dispose"); }
}
