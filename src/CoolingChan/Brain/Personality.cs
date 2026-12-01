namespace CoolingChan.Brain;

public enum Personality
{
    Silent,   // tolerates heat, keeps fans quiet
    Balanced, // default
    Chill,    // keeps everything cool, louder
}

/// <summary>Temperature goals and limits Cooling-chan works with.</summary>
public sealed record Profile(
    int CpuTarget, int GpuTarget,   // where she tries to keep things under load
    int CpuLimit, int GpuLimit,     // throttling zone: emergency MAX
    int Floor,                      // minimum fan percent she will ever pick
    double RampDownPerTick)         // how fast she lets fans slow down (percent per tick)
{
    // Ryzen 7 7735HS throttles at 95 °C, RTX 4050 Laptop starts dropping clocks around 87 °C.
    public static Profile For(Personality p) => p switch
    {
        Personality.Silent => new(85, 80, 92, 85, 20, 1.0),
        Personality.Chill => new(70, 67, 90, 83, 35, 3.0),
        _ => new(78, 74, 91, 84, 25, 2.0),
    };
}
