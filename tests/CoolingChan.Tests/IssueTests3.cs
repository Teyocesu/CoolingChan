using CoolingChan.Brain;
using CoolingChan.Core;
using CoolingChan.Hardware;
using Xunit;

namespace CoolingChan.Tests;

/// <summary>Regression tests for issues #19 to #23.</summary>
[Collection(SharedStateCollection.Name)]
public class IssueTests3
{
    private static SensorSample S(DateTime t, int cpu, int gpu, float load = 20) => new(t, cpu, gpu, 40, 3000, 3000, load);

    // #19: with the slowest allowed poll (60 s) a normal sample is not a "sleep gap"
    [Fact]
    public void Issue19_slow_polling_still_leaves_max()
    {
        var brain = new CoolingBrain(new BrainMemory()) { ExpectedInterval = TimeSpan.FromSeconds(60) };
        var t = DateTime.Now;
        brain.Tick(S(t, 95, 45));
        Assert.True(brain.InEmergency);
        for (int i = 0; i < 20; i++) brain.Tick(S(t = t.AddSeconds(60), 50, 45));
        Assert.False(brain.InEmergency);
    }

    [Fact]
    public void Issue19_a_real_pause_is_still_detected_at_slow_polling()
    {
        var brain = new CoolingBrain(new BrainMemory()) { ExpectedInterval = TimeSpan.FromSeconds(60) };
        var t = DateTime.Now;
        for (int i = 0; i < 6; i++) brain.Tick(S(t = t.AddSeconds(60), 50 + i * 4, 45));
        Assert.True(brain.CpuSlope > 1);
        brain.Tick(S(t = t.AddHours(2), 50, 45));
        Assert.Equal(0, brain.CpuSlope);
    }

    // #21: a read that never returns makes the data stale and triggers one Auto attempt
    [Fact]
    public void Issue21_hung_read_is_detected_and_auto_is_attempted()
    {
        using var env = new TestEnvironment();
        var hw = new ScriptedHardware();
        var app = env.Controller(hw);
        var clock = DateTime.Now;
        app.Now = () => clock;
        app.SetControl(ControlMode.Manual);
        app.SetManual(30, 30);
        hw.Next = (55, 50);
        app.TickForTest();
        Assert.Equal(FanMode.Custom, hw.Mode);

        hw.BlockNextRead();
        var stuck = Task.Run(app.TickForTest);
        Assert.True(hw.ReadEntered.Wait(5000));
        for (int i = 0; i < 4; i++) { clock = clock.AddSeconds(2); app.TickForTest(); }

        Assert.True(app.TelemetryStale);
        var until = DateTime.Now.AddSeconds(5);
        while (hw.Mode != FanMode.Auto && DateTime.Now < until) Thread.Sleep(20);
        Assert.Equal(FanMode.Auto, hw.Mode);
        Assert.True(hw.Calls.Count(c => c == "SetMode(Auto)") <= 1, "Auto attempts must not pile up");

        hw.ReleaseRead();
        Assert.True(stuck.Wait(5000));
        app.Dispose();
    }

    [Fact]
    public void Issue24_first_read_can_time_out_and_recover()
    {
        using var env = new TestEnvironment();
        var hw = new ScriptedHardware();
        using var app = env.Controller(hw);
        var clock = DateTime.Now;
        app.Now = () => clock;
        var reader = new Thread(app.TickForTest);
        hw.BlockNextRead();
        reader.Start();
        try
        {
            Assert.True(hw.ReadEntered.Wait(5000));
            clock = clock.AddSeconds(4);
            app.TickForTest();
            Assert.False(app.TelemetryStale);

            clock = clock.AddSeconds(4);
            app.TickForTest();
            Assert.True(app.TelemetryStale);
            Assert.True(SpinWait.SpinUntil(() =>
            {
                lock (hw.Calls) return hw.Calls.Contains("SetMode(Auto)");
            }, 5000));
        }
        finally
        {
            hw.ReleaseRead();
            Assert.True(reader.Join(5000));
        }
        Application.DoEvents();
        Assert.False(app.TelemetryStale);
        Assert.Equal(hw.Next.Cpu, app.Latest.CpuTemp);
        Assert.Single(app.Log.Where(d => d.Key == "d.sensorsHung"));
        Assert.Single(app.Log.Where(d => d.Key == "d.sensorsBack"));
    }

    // #22: no lessons while the hardware refuses every command
    [Fact]
    public void Issue22_no_learning_while_commands_are_refused()
    {
        using var env = new TestEnvironment();
        var hw = new ScriptedHardware { FailSetMode = true };
        using var app = env.Controller(hw);
        hw.Next = (82, 50);
        for (int i = 0; i < 60; i++) app.TickForTest();
        Assert.Equal(0, app.Brain.Memory.Lessons);
    }

    // #20: an unconfirmed fan state is not presented as Auto
    [Fact]
    public void Issue20_unconfirmed_state_is_not_reported_as_auto()
    {
        using var env = new TestEnvironment();
        var hw = new ScriptedHardware();
        using var app = env.Controller(hw);
        app.SetControl(ControlMode.Manual);
        hw.Next = (55, 50);
        app.TickForTest();
        Assert.True(app.FanStateKnown);

        hw.FailSetSpeed = true;
        app.SetManual(40, 40);
        app.TickForTest(); // speed refused: physical state unknown
        Assert.False(app.FanStateKnown);

        hw.FailSetSpeed = false;
        app.TickForTest();
        Assert.True(app.FanStateKnown);
        Assert.Equal(FanMode.Custom, app.Current.Mode);
    }

    // #23: choosing Auto again hands the fans back after an external change, once
    [Fact]
    public void Issue23_reselecting_auto_resends_it_once()
    {
        using var env = new TestEnvironment();
        var hw = new ScriptedHardware();
        using var app = env.Controller(hw);
        var clock = DateTime.Now;
        app.Now = () => clock;
        app.SetControl(ControlMode.Auto);
        hw.Next = (55, 50);
        app.TickForTest();
        Assert.Equal(1, hw.ModeWrites);

        hw.ExternalSetMode(FanMode.Custom); // NitroSense took over
        for (int i = 0; i < 60; i++) { clock = clock.AddSeconds(2); app.TickForTest(); }
        Assert.Equal(FanMode.Custom, hw.Mode); // respected

        app.SetControl(ControlMode.Auto); // explicit request
        app.TickForTest();
        Assert.Equal(FanMode.Auto, hw.Mode);
        int writes = hw.ModeWrites;
        for (int i = 0; i < 30; i++) { clock = clock.AddSeconds(2); app.TickForTest(); }
        Assert.Equal(writes, hw.ModeWrites); // and hands-off again afterwards
    }

    // #12: the demo-from-dialog must close the real mutex handle, not just release it
    [Fact]
    public void Issue12_only_closing_the_mutex_frees_the_controller_slot()
    {
        string name = "CoolingChan.Test." + Guid.NewGuid().ToString("N");

        var released = new Mutex(true, name, out _);
        released.ReleaseMutex(); // ownership given up, handle still open
        Task.Run(() => { using var m = new Mutex(true, name, out bool created); Assert.False(created); }).Wait();

        released.Dispose(); // what the fix does
        Task.Run(() => { using var m = new Mutex(true, name, out bool created); Assert.True(created); m.ReleaseMutex(); }).Wait();
    }
}
