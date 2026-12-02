using System.Diagnostics;

namespace CoolingChan.UI;

/// <summary>
/// Damped spring: moves toward a target with momentum, a touch of overshoot, then settles.
/// This is what makes motion feel organic instead of linear.
/// </summary>
public sealed class Spring
{
    public float Value, Velocity, Target;
    public float Stiffness, Damping;

    public Spring(float value, float stiffness = 170f, float damping = 22f)
    {
        Value = Target = value;
        Stiffness = stiffness;
        Damping = damping;
    }

    public bool Settled => MathF.Abs(Target - Value) < 0.01f && MathF.Abs(Velocity) < 0.01f;

    /// <summary>Advances the simulation; returns true while still moving.</summary>
    public bool Step(float dt)
    {
        if (Settled) { Value = Target; Velocity = 0; return false; }
        // fixed sub-steps keep it stable when a frame arrives late
        int n = Math.Clamp((int)MathF.Ceiling(dt / 0.008f), 1, 8);
        float h = dt / n;
        for (int i = 0; i < n; i++)
        {
            float force = Stiffness * (Target - Value) - Damping * Velocity;
            Velocity += force * h;
            Value += Velocity * h;
        }
        return true;
    }

    /// <summary>Jumps straight to a value (no animation), e.g. on the first frame.</summary>
    public void Snap(float value) { Value = Target = value; Velocity = 0; }

    /// <summary>Kicks the spring, e.g. a little hop when something happens.</summary>
    public void Impulse(float velocity) => Velocity += velocity;
}

public static class Ease
{
    public static float Clamp01(float t) => t < 0 ? 0 : t > 1 ? 1 : t;
    public static float OutCubic(float t) { t = Clamp01(t); float u = 1 - t; return 1 - u * u * u; }
    public static float InCubic(float t) { t = Clamp01(t); return t * t * t; }
    public static float InOutSine(float t) => -(MathF.Cos(MathF.PI * Clamp01(t)) - 1) / 2;

    /// <summary>Overshoots slightly before settling, like something light landing.</summary>
    public static float OutBack(float t, float s = 1.6f)
    {
        t = Clamp01(t) - 1;
        return t * t * ((s + 1) * t + s) + 1;
    }

    public static float Lerp(float a, float b, float t) => a + (b - a) * t;
}

/// <summary>
/// A frame clock for one window: ticks at ~60 fps only while someone asks for frames, and stops
/// by itself when everything has settled, so an idle UI costs nothing.
/// </summary>
public sealed class FrameClock : IDisposable
{
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 15 };
    private readonly Stopwatch _watch = new();
    private double _last;

    /// <summary>Called every frame with the elapsed seconds; return true to keep running.</summary>
    public event Func<float, bool>? Frame;

    public FrameClock()
    {
        _timer.Tick += (_, _) =>
        {
            double now = _watch.Elapsed.TotalSeconds;
            float dt = (float)Math.Clamp(now - _last, 0.001, 0.1); // never jump after a stall
            _last = now;
            bool keep = false;
            if (Frame != null)
                foreach (Func<float, bool> f in Frame.GetInvocationList()) keep |= f(dt);
            if (!keep) Stop();
        };
    }

    public bool Running => _timer.Enabled;

    /// <summary>Starts (or keeps) the clock running; cheap to call often.</summary>
    public void Wake()
    {
        if (_timer.Enabled) return;
        if (!_watch.IsRunning) _watch.Start();
        _last = _watch.Elapsed.TotalSeconds;
        _timer.Start();
    }

    public void Stop() => _timer.Stop();

    public void Dispose() => _timer.Dispose();
}
