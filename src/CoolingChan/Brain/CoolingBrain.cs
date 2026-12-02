using CoolingChan.Hardware;

namespace CoolingChan.Brain;

public enum Mood { Sleepy, Happy, Focused, Worried, Panic }

/// <summary>What Cooling-chan wants the fans to do right now.</summary>
public readonly record struct FanCommand(FanMode Mode, int CpuPercent, int GpuPercent);

/// <summary>Something worth telling the user about. Text is a Strings key plus arguments.</summary>
public sealed record Decision(DateTime Time, Mood Mood, string Key, object[] Args, FanCommand Command, bool Important)
{
    internal int Line { get; init; }
}

/// <summary>Learned state that survives restarts.</summary>
public sealed class BrainMemory
{
    public Dictionary<string, FanCurve> Curves { get; set; } = new();
    public double HoursObserved { get; set; }
    public int Lessons { get; set; }
    public int MaxCpuSeen { get; set; }
    public int MaxGpuSeen { get; set; }
}

/// <summary>
/// The decision maker. Every tick it:
///  1. smooths the temperatures and measures how fast they climb (°C/min),
///  2. predicts where they will be ~30 s ahead (also reacting early to CPU load spikes),
///  3. reads the learned fan curve at that predicted temperature and adds a correction
///     when the real temperature is already above the target,
///  4. ramps fans up immediately but lets them slow down gently (no annoying pumping),
///  5. jumps to MAX when a component approaches its throttling limit,
///  6. every 30 s grades its own work and bends the curve: more air where it ran hot,
///     less where it was wasting noise. That is how it "learns" this particular laptop.
/// </summary>
public sealed class CoolingBrain
{
    private const int SlopeWindow = 15;          // samples (~30 s at 2 s per tick)
    private const double LookaheadMinutes = 0.5;
    private static readonly TimeSpan LessonInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ChatterGap = TimeSpan.FromSeconds(20);

    private readonly Queue<SensorSample> _window = new();
    // The GPU sensor is optional (it reads 0 while the dGPU is powered down), so its trend uses
    // only valid readings and restarts when the sensor comes back (#3).
    private readonly Queue<(DateTime Time, int Temp)> _gpuWindow = new();
    private bool _gpuPresent;
    private readonly BrainMemory _memory;
    private double _cpuEma, _gpuEma, _loadEma, _loadEmaSlow;
    private double _cpuOut = -1, _gpuOut = -1;
    private bool _emergency;
    private DateTime _emergencyCalmSince = DateTime.MaxValue;
    private DateTime _lastLesson = DateTime.Now, _lastSpoke = DateTime.MinValue, _lastTick = DateTime.MinValue;
    private int _announcedCpu = -100, _announcedGpu = -100;
    private int _learnSamples; // consecutive samples taken while she drives the fans (#11)
    private Mood _lastMood = Mood.Happy;

    public Personality Personality { get; set; } = Personality.Balanced;
    /// <summary>Only learn while she actually drives the fans; otherwise lessons would be bogus.</summary>
    public bool Learning { get; set; } = true;
    public bool InEmergency => _emergency;
    /// <summary>Normal time between samples; gaps much longer than this count as a pause.</summary>
    public TimeSpan ExpectedInterval { get; set; } = TimeSpan.FromSeconds(2);
    public Profile Profile => Profile.For(Personality);
    public Mood Mood { get; private set; } = Mood.Happy;
    public double CpuSlope { get; private set; }
    public double GpuSlope { get; private set; }
    /// <summary>False while the GPU temperature sensor reports nothing (dGPU asleep).</summary>
    public bool GpuPresent => _gpuPresent;
    public FanCommand LastCommand { get; private set; } = new(FanMode.Auto, 0, 0);
    public BrainMemory Memory => _memory;

    public CoolingBrain(BrainMemory memory) => _memory = memory;

    public FanCurve CurveFor(string fan)
    {
        string key = $"{Personality}.{fan}";
        if (!_memory.Curves.TryGetValue(key, out var curve))
        {
            var p = Profile;
            curve = FanCurve.Default(fan == "cpu" ? p.CpuTarget : p.GpuTarget, p.Floor);
            _memory.Curves[key] = curve;
        }
        return curve;
    }

    /// <summary>Feeds a sample; returns the fan command plus an optional decision to show.</summary>
    public (FanCommand Command, Decision? Decision) Tick(SensorSample s)
    {
        var p = Profile;
        Observe(s);
        if (!Learning) _learnSamples = 0;
        else if (++_learnSamples == 1) _lastLesson = s.Time;

        double cpuPred = _cpuEma + Math.Max(CpuSlope, CpuSlope * 0.5) * LookaheadMinutes;
        double gpuPred = _gpuEma + Math.Max(GpuSlope, GpuSlope * 0.5) * LookaheadMinutes;

        // A sudden load jump heats the CPU a few seconds later: get ahead of it.
        double loadKick = Math.Clamp((_loadEma - _loadEmaSlow - 15) * 0.6, 0, 15);

        Decision? decision = null;

        // ---- Emergency handling -------------------------------------------------------
        // A valid reading at the limit triggers MAX in the same tick (#2); the smoothed value and
        // the trend still catch fast climbs early.
        bool cpuDanger = s.CpuTemp >= p.CpuLimit || _cpuEma >= p.CpuLimit
            || (cpuPred >= p.CpuLimit + 2 && CpuSlope > 10);
        bool gpuDanger = _gpuPresent && (s.GpuTemp >= p.GpuLimit || _gpuEma >= p.GpuLimit
            || (gpuPred >= p.GpuLimit + 2 && GpuSlope > 10));
        if (!_emergency && (cpuDanger || gpuDanger))
        {
            _emergency = true;
            _emergencyCalmSince = DateTime.MaxValue;
            decision = Say(Mood.Panic, cpuDanger ? "d.maxCpu" : "d.maxGpu",
                new object[] { cpuDanger ? s.CpuTemp : s.GpuTemp }, new(FanMode.Max, 100, 100), true);
        }
        else if (_emergency)
        {
            bool gpuCalm = !_gpuPresent || (_gpuEma < p.GpuLimit - 6 && s.GpuTemp < p.GpuLimit && GpuSlope <= 0.5);
            bool calm = _cpuEma < p.CpuLimit - 6 && s.CpuTemp < p.CpuLimit && CpuSlope <= 0.5 && gpuCalm;
            if (!calm) _emergencyCalmSince = DateTime.MaxValue;
            else if (_emergencyCalmSince == DateTime.MaxValue) _emergencyCalmSince = s.Time;
            else if (s.Time - _emergencyCalmSince > TimeSpan.FromSeconds(12))
            {
                _emergency = false;
                _cpuOut = _gpuOut = 90; // step down from max gently
                decision = Say(Mood.Focused, "d.leaveMax", new object[] { s.Hottest }, new(FanMode.Custom, 90, 90), true);
            }
        }

        if (_emergency)
        {
            Mood = Mood.Panic;
            LastCommand = new(FanMode.Max, 100, 100);
            return (LastCommand, decision);
        }

        // ---- Normal control -----------------------------------------------------------
        double cpuWant = Want(CurveFor("cpu"), cpuPred, _cpuEma, p.CpuTarget, p.Floor) + loadKick;
        double gpuWant = (_gpuPresent ? Want(CurveFor("gpu"), gpuPred, _gpuEma, p.GpuTarget, p.Floor) : p.Floor)
            + loadKick * 0.5;

        _cpuOut = Smooth(_cpuOut, cpuWant, CpuSlope, p);
        _gpuOut = Smooth(_gpuOut, gpuWant, GpuSlope, p);

        int cpu = (int)Math.Round(_cpuOut), gpu = (int)Math.Round(_gpuOut);
        LastCommand = new(FanMode.Custom, cpu, gpu);
        Mood = PickMood(s, p);

        decision ??= Learn(s, p);
        decision ??= Announce(s, cpu, gpu);

        _lastMood = Mood;
        return (LastCommand, decision);
    }

    private void Observe(SensorSample s)
    {
        // after sleep/hibernate the old samples say nothing about the current trend
        // a pause (sleep, hung sensors) is a gap well beyond the normal cadence; with slow polling
        // (up to 60 s) every normal sample must not look like one (#19)
        var pause = TimeSpan.FromTicks(Math.Max(TimeSpan.FromSeconds(30).Ticks, ExpectedInterval.Ticks * 3));
        if (_lastTick != DateTime.MinValue && s.Time - _lastTick > pause)
        {
            _window.Clear();
            _gpuWindow.Clear();
            _emergencyCalmSince = DateTime.MaxValue; // time asleep is not observed calm (#10)
        }
        if (_window.Count == 0)
        {
            _cpuEma = s.CpuTemp; _loadEma = _loadEmaSlow = s.CpuLoad;
        }
        _cpuEma += (s.CpuTemp - _cpuEma) * 0.35;
        _loadEma += (s.CpuLoad - _loadEma) * 0.4;
        _loadEmaSlow += (s.CpuLoad - _loadEmaSlow) * 0.05;

        _window.Enqueue(s);
        while (_window.Count > SlopeWindow) _window.Dequeue();
        CpuSlope = Slope(_window.Select(x => (x.Time, x.CpuTemp)));

        if (s.GpuTemp > 0)
        {
            if (!_gpuPresent || _gpuWindow.Count == 0)
            {
                // sensor (re)appeared: start a fresh trend from this reading
                _gpuWindow.Clear();
                _gpuEma = s.GpuTemp;
                _gpuPresent = true;
            }
            _gpuEma += (s.GpuTemp - _gpuEma) * 0.35;
            _gpuWindow.Enqueue((s.Time, s.GpuTemp));
            while (_gpuWindow.Count > SlopeWindow) _gpuWindow.Dequeue();
            GpuSlope = Slope(_gpuWindow);
        }
        else
        {
            _gpuPresent = false; // keep the CPU watched, ignore the missing GPU
            GpuSlope = 0;
        }

        if (_lastTick != DateTime.MinValue)
            _memory.HoursObserved += Math.Min((s.Time - _lastTick).TotalHours, 0.01);
        _lastTick = s.Time;
        _memory.MaxCpuSeen = Math.Max(_memory.MaxCpuSeen, s.CpuTemp);
        if (_gpuPresent) _memory.MaxGpuSeen = Math.Max(_memory.MaxGpuSeen, s.GpuTemp);
    }

    /// <summary>Least-squares slope of the window, in °C per minute.</summary>
    private static double Slope(IEnumerable<(DateTime Time, int Temp)> samples)
    {
        var list = samples as ICollection<(DateTime, int)> ?? samples.ToList();
        if (list.Count < 4) return 0;
        var t0 = list.First().Item1;
        double n = 0, sx = 0, sy = 0, sxx = 0, sxy = 0;
        foreach (var (time, temp) in list)
        {
            double x = (time - t0).TotalMinutes, y = temp;
            n++; sx += x; sy += y; sxx += x * x; sxy += x * y;
        }
        double d = n * sxx - sx * sx;
        return d < 1e-9 ? 0 : (n * sxy - sx * sy) / d;
    }

    private static double Want(FanCurve curve, double predicted, double now, int target, int floor)
    {
        double v = curve.Eval(predicted);
        if (now > target) v += (now - target) * 4; // already too hot: push harder
        return Math.Clamp(v, floor, 100);
    }

    private static double Smooth(double current, double want, double slope, Profile p)
    {
        want = Math.Clamp(want, p.Floor, 100);
        if (current < 0) return want;
        if (want > current + 2) return want;                       // up: right away
        if (want < current - 4 && slope <= 1.5)                     // down: only when not heating
            return Math.Max(want, current - p.RampDownPerTick);
        return current;                                             // dead band: hold
    }

    private Mood PickMood(SensorSample s, Profile p)
    {
        double cpuGap = _cpuEma - p.CpuTarget, gpuGap = _gpuPresent ? _gpuEma - p.GpuTarget : double.MinValue;
        double gap = Math.Max(cpuGap, gpuGap);
        if (gap > 0) return Mood.Worried;
        if (gap > -6 || Math.Max(CpuSlope, GpuSlope) > 6) return Mood.Focused;
        if (s.Hottest < 52 && _loadEma < 15) return Mood.Sleepy;
        return Mood.Happy;
    }

    /// <summary>Every 30 s: judge the last half-minute and bend the curve.</summary>
    private Decision? Learn(SensorSample s, Profile p)
    {
        if (!Learning || _learnSamples < SlopeWindow || s.Time - _lastLesson < LessonInterval) return null;
        _lastLesson = s.Time;

        Decision? d = null;
        d = LearnFan("cpu", _cpuEma, CpuSlope, p.CpuTarget, _cpuOut, p) ?? d;
        if (_gpuPresent && _gpuWindow.Count >= SlopeWindow)
            d = LearnFan("gpu", _gpuEma, GpuSlope, p.GpuTarget, _gpuOut, p) ?? d;
        return d;
    }

    private Decision? LearnFan(string fan, double ema, double slope, int target, double output, Profile p)
    {
        var curve = CurveFor(fan);
        int bucket = FanCurve.BucketOf(ema);
        string label = fan.ToUpperInvariant();

        if (ema > target + 2 && slope >= 0)
        {
            curve.Nudge(bucket, +3, p.Floor);
            _memory.Lessons++;
            return Say(Mood.Focused, "d.learnMore",
                new object[] { label, FanCurve.TempOf(bucket), (int)curve.Values[bucket] }, LastCommand, false);
        }
        if (ema < target - 8 && slope <= 0 && output > p.Floor + 5)
        {
            curve.Nudge(bucket, -2, p.Floor);
            _memory.Lessons++;
            return Say(Mood.Happy, "d.learnLess",
                new object[] { label, FanCurve.TempOf(bucket), (int)curve.Values[bucket] }, LastCommand, false);
        }
        return null;
    }

    private Decision? Announce(SensorSample s, int cpu, int gpu)
    {
        bool bigChange = Math.Abs(cpu - _announcedCpu) >= 10 || Math.Abs(gpu - _announcedGpu) >= 10;
        bool moodChange = Mood != _lastMood && Mood != Mood.Happy;
        if (!bigChange && !moodChange) return null;

        string key = Mood switch
        {
            Mood.Worried => "d.hot",
            Mood.Sleepy => "d.sleepy",
            _ when cpu > _announcedCpu || gpu > _announcedGpu => (Math.Max(CpuSlope, GpuSlope) > 4 ? "d.rising" : "d.up"),
            _ => "d.down",
        };
        var d = Say(Mood, key, new object[] { s.CpuTemp, s.GpuTemp, cpu, gpu }, LastCommand, false);
        if (d != null) { _announcedCpu = cpu; _announcedGpu = gpu; }
        return d;
    }

    private Decision? Say(Mood mood, string key, object[] args, FanCommand cmd, bool important)
    {
        var now = DateTime.Now;
        if (!important && now - _lastSpoke < ChatterGap) return null;
        _lastSpoke = now;
        return new Decision(now, mood, key, args, cmd, important);
    }

    /// <summary>Forget output state, e.g. after the user switches back to her control.</summary>
    public void Reset()
    {
        // Selecting a mode or personality must not cut an emergency short (#8): only the output
        // memory is cleared; the emergency and its calm timer stay as they are.
        _cpuOut = _gpuOut = -1;
        _announcedCpu = _announcedGpu = -100;
        _learnSamples = 0;
    }
}
