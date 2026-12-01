using CoolingChan.Brain;
using CoolingChan.Hardware;
using Xunit;

namespace CoolingChan.Tests;

public class FanCurveTests
{
    [Fact]
    public void Default_curve_is_monotonic_and_bounded()
    {
        var c = FanCurve.Default(78, 25);
        for (int i = 1; i < FanCurve.Points; i++) Assert.True(c.Values[i] >= c.Values[i - 1]);
        Assert.All(c.Values, v => Assert.InRange(v, 25, 100));
        Assert.Equal(100, c.Values[^1]);
    }

    [Fact]
    public void Nudge_keeps_curve_monotonic_and_above_floor()
    {
        var c = FanCurve.Default(78, 25);
        c.Nudge(FanCurve.BucketOf(60), -80, 25);
        Assert.All(c.Values, v => Assert.True(v >= 25));
        for (int i = 1; i < FanCurve.Points; i++) Assert.True(c.Values[i] >= c.Values[i - 1]);
    }

    [Fact]
    public void Eval_interpolates_and_clamps()
    {
        var c = FanCurve.Default(78, 25);
        Assert.Equal(c.Values[0], c.Eval(10));
        Assert.Equal(c.Values[^1], c.Eval(120));
        double mid = c.Eval(62.5);
        Assert.InRange(mid, Math.Min(c.Values[4], c.Values[5]), Math.Max(c.Values[4], c.Values[5]));
    }
}

public class CoolingBrainTests
{
    private static SensorSample S(DateTime t, int cpu, int gpu, float load = 20) => new(t, cpu, gpu, 40, 3000, 3000, load);

    [Fact]
    public void Goes_to_max_when_cpu_reaches_limit_and_recovers_later()
    {
        var brain = new CoolingBrain(new BrainMemory());
        var t = DateTime.Now;
        FanCommand cmd = default;
        for (int i = 0; i < 10; i++) (cmd, _) = brain.Tick(S(t = t.AddSeconds(2), 95, 70, 100));
        Assert.Equal(FanMode.Max, cmd.Mode);
        Assert.Equal(Mood.Panic, brain.Mood);

        for (int i = 0; i < 40; i++) (cmd, _) = brain.Tick(S(t = t.AddSeconds(2), 60, 55, 20));
        Assert.Equal(FanMode.Custom, cmd.Mode);
    }

    [Fact]
    public void Never_goes_below_floor_and_is_quiet_when_idle()
    {
        var brain = new CoolingBrain(new BrainMemory()) { Personality = Personality.Silent };
        var t = DateTime.Now;
        FanCommand cmd = default;
        for (int i = 0; i < 200; i++) (cmd, _) = brain.Tick(S(t = t.AddSeconds(2), 42, 38, 3));
        Assert.Equal(FanMode.Custom, cmd.Mode);
        Assert.Equal(Profile.For(Personality.Silent).Floor, cmd.CpuPercent);
        Assert.Equal(Mood.Sleepy, brain.Mood);
    }

    [Fact]
    public void Ramps_up_immediately_but_down_slowly()
    {
        var brain = new CoolingBrain(new BrainMemory());
        var t = DateTime.Now;
        for (int i = 0; i < 20; i++) brain.Tick(S(t = t.AddSeconds(2), 50, 45));
        FanCommand hot = default;
        for (int i = 0; i < 3; i++) (hot, _) = brain.Tick(S(t = t.AddSeconds(2), 86, 80, 90));
        Assert.True(hot.CpuPercent >= 80, $"expected fast ramp up within 6 s of sustained heat, got {hot.CpuPercent}");
        var (next, _) = brain.Tick(S(t = t.AddSeconds(2), 50, 45, 5));
        Assert.True(hot.CpuPercent - next.CpuPercent <= Profile.For(Personality.Balanced).RampDownPerTick + 0.01);
    }

    [Fact]
    public void Learns_more_air_when_running_hot_but_not_when_learning_is_off()
    {
        var mem = new BrainMemory();
        var brain = new CoolingBrain(mem);
        var before = (double[])brain.CurveFor("cpu").Values.Clone();
        var t = DateTime.Now;
        brain.Learning = false;
        for (int i = 0; i < 40; i++) brain.Tick(S(t = t.AddSeconds(2), 84, 60, 70));
        Assert.Equal(before, brain.CurveFor("cpu").Values);

        brain.Learning = true;
        for (int i = 0; i < 40; i++) brain.Tick(S(t = t.AddSeconds(2), 84, 60, 70));
        Assert.True(mem.Lessons > 0);
        Assert.True(brain.CurveFor("cpu").Values[FanCurve.BucketOf(84)] > before[FanCurve.BucketOf(84)]);
    }

    [Fact]
    public void Forgets_the_trend_after_a_sleep_gap()
    {
        var brain = new CoolingBrain(new BrainMemory());
        var t = DateTime.Now;
        for (int i = 0; i < 15; i++) brain.Tick(S(t = t.AddSeconds(2), 50 + i * 2, 45)); // climbing fast
        Assert.True(brain.CpuSlope > 30);
        brain.Tick(S(t = t.AddHours(3), 45, 40)); // laptop woke up hours later
        Assert.Equal(0, brain.CpuSlope);
    }
}
