using System.Diagnostics;
using CoolingChan.Brain;
using CoolingChan.Hardware;

namespace CoolingChan.Core;

/// <summary>
/// Owns the polling loop: reads sensors on a background timer, asks the brain,
/// applies fan commands (only when they change) and raises UI events on the UI thread.
/// </summary>
public sealed class AppController : IDisposable
{
    public const int HistoryLength = 300; // 10 minutes at 2 s

    private readonly IFanHardware _hw;
    private readonly SynchronizationContext _ui;
    private readonly System.Threading.Timer _timer;
    private readonly SensorSample[] _history = new SensorSample[HistoryLength];
    private readonly object _lock = new();
    private readonly object _brainLock = new(); // brain runs on the timer thread, UI reads it
    private int _historyCount, _historyHead, _errors;
    private FanCommand? _applied;
    private DateTime _lastApply = DateTime.MinValue, _lastSave = DateTime.Now;
    private int _busy;

    public Settings Settings { get; }
    public CoolingBrain Brain { get; }
    public bool IsDemo => _hw is DemoHardware;
    public SensorSample Latest { get; private set; }
    public FanCommand Current => _applied ?? new FanCommand(FanMode.Auto, 0, 0);
    public List<Decision> Log { get; } = new();
    public bool NitroSenseRunning { get; private set; }

    /// <summary>Profile the firmware currently reports (null until read / unsupported).</summary>
    public PerfMode? PerfMode { get; private set; }
    public IReadOnlyList<PerfMode> PerfModes => _hw.SupportedModes;
    private int _perfPoll;

    public event Action<SensorSample>? Updated;
    public event Action<Decision>? Decided;

    public AppController(IFanHardware hw, Settings settings)
    {
        _hw = hw;
        _ui = SynchronizationContext.Current as WindowsFormsSynchronizationContext
              ?? throw new InvalidOperationException("AppController must be created on the UI thread.");
        Settings = settings;
        Brain = new CoolingBrain(Settings.Load<BrainMemory>("brain.json")) { Personality = settings.Personality };
        NitroSenseRunning = Process.GetProcessesByName("NitroSense").Length > 0;
        // restore the user's laptop profile so NitroSense isn't needed after boot
        try
        {
            if (settings.PerfMode is { } wanted && _hw.SupportedModes.Contains(wanted)) _hw.SetPerfMode(wanted);
            PerfMode = _hw.GetPerfMode();
        }
        catch { /* profile control is optional */ }
        _timer = new System.Threading.Timer(_ => Tick(), null, 300, settings.PollSeconds * 1000);
    }

    public SensorSample[] History()
    {
        lock (_lock)
        {
            var arr = new SensorSample[_historyCount];
            int start = (_historyHead - _historyCount + HistoryLength) % HistoryLength;
            for (int i = 0; i < _historyCount; i++) arr[i] = _history[(start + i) % HistoryLength];
            return arr;
        }
    }

    public void SetControl(ControlMode mode)
    {
        Settings.Control = mode;
        lock (_brainLock) Brain.Reset();
        _applied = null; // force re-apply
        string key = mode switch
        {
            ControlMode.Auto => "d.ctlAuto",
            ControlMode.Max => "d.ctlMax",
            ControlMode.Manual => "d.ctlManual",
            _ => "d.ctlChan",
        };
        Publish(new Decision(DateTime.Now, mode == ControlMode.Max ? Mood.Focused : Mood.Happy, key,
            Array.Empty<object>(), Current, true));
        SaveAll();
    }

    public void SetPersonality(Personality p)
    {
        Settings.Personality = p;
        lock (_brainLock) { Brain.Personality = p; Brain.Reset(); }
        SaveAll();
    }

    public void SetPerfMode(PerfMode mode)
    {
        try
        {
            _hw.SetPerfMode(mode);
            PerfMode = _hw.GetPerfMode() ?? mode;
            Settings.PerfMode = PerfMode;
            Publish(new Decision(DateTime.Now, Mood.Happy, "d.perf", new object[] { Strings.PerfName(PerfMode.Value) }, Current, true));
            SaveAll();
        }
        catch { /* firmware refused; keep the old value */ }
    }

    /// <summary>Closes NitroSense completely (its window and resident background processes).</summary>
    public void CloseNitroSense()
    {
        foreach (var p in Process.GetProcessesByName("NitroSense"))
        {
            try { p.Kill(entireProcessTree: true); p.WaitForExit(2000); }
            catch { /* already gone or protected */ }
            finally { p.Dispose(); }
        }
        NitroSenseRunning = Process.GetProcessesByName("NitroSense").Length > 0;
        if (!NitroSenseRunning) Say("d.nitroClosed");
    }

    public void SetManual(int cpu, int gpu)
    {
        Settings.ManualCpu = cpu;
        Settings.ManualGpu = gpu;
    }

    public void Say(string key) =>
        Publish(new Decision(DateTime.Now, Mood.Happy, key, Array.Empty<object>(), Current, true));

    public void Greet() =>
        Publish(new Decision(DateTime.Now, Mood.Happy, "d.hello", Array.Empty<object>(), Current, true));

    private void Tick()
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            SensorSample s;
            try
            {
                s = _hw.Read();
                if (s.CpuTemp <= 0 || s.CpuTemp > 115 || s.GpuTemp > 115) throw new IOException("implausible reading");
                _errors = 0;
            }
            catch
            {
                if (++_errors == 3) Fallback();
                return;
            }

            lock (_lock)
            {
                _history[_historyHead] = s;
                _historyHead = (_historyHead + 1) % HistoryLength;
                _historyCount = Math.Min(_historyCount + 1, HistoryLength);
            }
            Latest = s;

            // the brain always thinks (and learns) so its mood and memory stay current
            FanCommand cmd; Decision? decision;
            bool emergency;
            lock (_brainLock)
            {
                Brain.Learning = Settings.Control == ControlMode.CoolingChan;
                (cmd, decision) = Brain.Tick(s);
                emergency = Brain.InEmergency;
            }
            cmd = Settings.Control switch
            {
                ControlMode.Auto => new FanCommand(FanMode.Auto, 0, 0),
                ControlMode.Max => new FanCommand(FanMode.Max, 100, 100),
                // safety net: manual speeds never win over a component reaching its limit
                ControlMode.Manual when emergency => new FanCommand(FanMode.Max, 100, 100),
                ControlMode.Manual => new FanCommand(FanMode.Custom, Settings.ManualCpu, Settings.ManualGpu),
                _ => cmd,
            };
            Apply(cmd);

            bool manualOverride = Settings.Control == ControlMode.Manual && decision?.Mood == Mood.Panic;
            if (decision != null && (Settings.Control == ControlMode.CoolingChan || manualOverride)) Publish(decision);

            if (++_perfPoll % 5 == 0)
            {
                try
                {
                    var now = _hw.GetPerfMode();
                    if (now != null && PerfMode != null && now != PerfMode)
                    {
                        Settings.PerfMode = now; // changed outside (mode key / NitroSense): follow it
                        Publish(new Decision(DateTime.Now, Mood.Focused, "d.perfExternal", new object[] { Strings.PerfName(now.Value) }, Current, false));
                    }
                    PerfMode = now ?? PerfMode;
                }
                catch { }
            }
            _ui.Post(_ => Updated?.Invoke(s), null);

            if (_perfPoll % 15 == 0) // every ~30 s
                NitroSenseRunning = Process.GetProcessesByName("NitroSense").Length > 0;

            if (DateTime.Now - _lastSave > TimeSpan.FromMinutes(5))
            {
                _lastSave = DateTime.Now; // was never reset: saved every tick after the first 5 min
                SaveAll();
            }
        }
        finally { Volatile.Write(ref _busy, 0); }
    }

    /// <summary>Sends the command to the hardware when it changed, and re-asserts it every 30 s
    /// in case another tool (NitroSense) overwrote it.</summary>
    private void Apply(FanCommand cmd)
    {
        bool changed = _applied is not { } a || a != cmd;
        if (!changed && DateTime.Now - _lastApply < TimeSpan.FromSeconds(30)) return;
        try
        {
            if (_applied?.Mode != cmd.Mode || !changed) _hw.SetMode(cmd.Mode);
            if (cmd.Mode == FanMode.Custom) _hw.SetSpeed(cmd.CpuPercent, cmd.GpuPercent);
            _applied = cmd;
            _lastApply = DateTime.Now;
        }
        catch { /* try again next tick */ }
    }

    private void Fallback()
    {
        try { _hw.SetMode(FanMode.Auto); } catch { }
        _applied = new FanCommand(FanMode.Auto, 0, 0);
        Publish(new Decision(DateTime.Now, Mood.Worried, "d.error", Array.Empty<object>(), _applied.Value, true));
    }

    private void Publish(Decision d) => _ui.Post(_ =>
    {
        Log.Insert(0, d);
        if (Log.Count > 50) Log.RemoveAt(Log.Count - 1);
        Decided?.Invoke(d);
    }, null);

    public void SaveAll()
    {
        Settings.Save("settings.json", Settings);
        lock (_brainLock) Settings.Save("brain.json", Brain.Memory);
    }

    /// <summary>Copy of a learned curve for drawing.</summary>
    public double[] CurveSnapshot(string fan)
    {
        lock (_brainLock) return (double[])Brain.CurveFor(fan).Values.Clone();
    }

    public void ResetBrain()
    {
        lock (_brainLock)
        {
            Brain.Memory.Curves.Clear();
            Brain.Memory.Lessons = 0;
            Brain.Reset();
        }
        SaveAll();
    }

    /// <summary>Last-resort reset used on crashes and Windows shutdown.</summary>
    public void EmergencyRelease()
    {
        try { _hw.SetMode(FanMode.Auto); } catch { }
    }

    /// <summary>Stops the loop and hands the fans back to the firmware.</summary>
    public void Dispose()
    {
        _timer.Dispose();
        while (Volatile.Read(ref _busy) == 1) Thread.Sleep(10);
        try { _hw.SetMode(FanMode.Auto); } catch { }
        SaveAll();
        _hw.Dispose();
    }
}
