namespace CoolingChan.Brain;

/// <summary>
/// Fan percent per temperature bucket (40, 45 ... 95 °C). Cooling-chan starts from a
/// curve derived from the profile and bends it as she learns how this laptop behaves.
/// </summary>
public sealed class FanCurve
{
    public const int MinTemp = 40, Step = 5, Points = 12;

    public double[] Values { get; set; } = new double[Points];

    public static FanCurve Default(int target, int floor)
    {
        var c = new FanCurve();
        for (int i = 0; i < Points; i++)
        {
            int t = MinTemp + i * Step;
            // floor at (target-30), ~65 % at target, 100 % at target+10
            double v = t <= target
                ? floor + (65 - floor) * Math.Clamp((t - (target - 30)) / 30.0, 0, 1)
                : 65 + 35 * Math.Clamp((t - target) / 10.0, 0, 1);
            c.Values[i] = Math.Round(v, 1);
        }
        return c;
    }

    public double Eval(double temp)
    {
        double x = (temp - MinTemp) / Step;
        if (x <= 0) return Values[0];
        if (x >= Points - 1) return Values[^1];
        int i = (int)x;
        double f = x - i;
        return Values[i] * (1 - f) + Values[i + 1] * f;
    }

    public static int BucketOf(double temp) =>
        Math.Clamp((int)Math.Round((temp - MinTemp) / Step), 0, Points - 1);

    public static int TempOf(int bucket) => MinTemp + bucket * Step;

    /// <summary>Nudges one bucket (and half as much on its neighbours), keeping the curve monotonic.</summary>
    public void Nudge(int bucket, double delta, double floor)
    {
        Values[bucket] += delta;
        if (bucket > 0) Values[bucket - 1] += delta / 2;
        if (bucket < Points - 1) Values[bucket + 1] += delta / 2;

        for (int i = 0; i < Points; i++)
            Values[i] = Math.Round(Math.Clamp(Values[i], floor, 100), 1);
        // fans never spin slower at a higher temperature
        for (int i = 1; i < Points; i++)
            if (Values[i] < Values[i - 1]) Values[i] = Values[i - 1];
    }
}
