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
    private readonly object _applyLock = new(); // _applied is a multi-field struct shared by both threads
    private readonly object _perfLock = new();  // UI mode changes vs. the periodic external-change check
    private static readonly object SaveLock = new();
    private volatile bool _forceApply;
    private int _historyCount, _historyHead, _errors;
    private bool _releasedToAuto; // Auto confirmed by the firmware during the current sensor outage
    private readonly object _hwLock = new(); // fan writes vs. shutdown
    private volatile bool _stopping;          // set by Dispose: no fan writes afterwards (#6)
    private DateTime _lastModeWrite = DateTime.MinValue;
    private FanCommand? _applied;
    private DateTime _lastApply = DateTime.MinValue, _lastSave = DateTime.Now;
    private int _busy;

    public Settings Settings { get; }
    public CoolingBrain Brain { get; }
    public bool IsDemo => _hw is DemoHardware;
    public SensorSample Latest { get; private set; }
    public FanCommand Current { get { lock (_applyLock) return _applied ?? new FanCommand(FanMode.Auto, 0, 0); } }
    public List<Decision> Log { get; } = new();
    private readonly Dialogue _dialogue = new();
    public bool NitroSenseRunning { get; private set; }

    /// <summary>Profile the firmware currently reports (null until read / unsupported).</summary>
    public PerfMode? PerfMode { get; private set; }
    public IReadOnlyList<PerfMode> PerfModes => _hw.SupportedModes;
    private int _perfPoll;

    /// <summary>Clock used for re-assert timing (replaceable in tests).</summary>
    internal Func<DateTime> Now { get; set; } = () => DateTime.Now;

    /// <summary>True while sensor reads are failing: the shown sample is old (#15).</summary>
    /// <summary>False while the physical fan state could not be confirmed (half-applied or
    /// refused writes, or before the first write): the UI must not show it as Auto (#20).</summary>
    public bool FanStateKnown { get { lock (_applyLock) return _applied != null; } }
    public bool TelemetryStale
    {
        get
        {
            long since = Volatile.Read(ref _telemetryBaselineTicks);
            return Volatile.Read(ref _errors) >= 2 || (since != 0 && Now().Ticks - since > StaleAfter.Ticks);
        }
    }

    private TimeSpan StaleAfter => TimeSpan.FromSeconds(Math.Max(6, Settings.PollSeconds * 3));
    // Start at the first read attempt, then advance only when a valid sample arrives.
    private long _telemetryBaselineTicks;
    private bool _lastApplyOk;      // the last fan write was accepted (#22)
    private bool _hungReported;
    private int _autoAttempt;       // at most one background Auto attempt in flight (#21)

    public event Action<SensorSample>? Updated;
    public event Action<Decision>? Decided;

    public AppController(IFanHardware hw, Settings settings) : this(hw, settings, startTimer: true) { }

    /// <summary>startTimer: false lets tests drive ticks by hand.</summary>
    internal AppController(IFanHardware hw, Settings settings, bool startTimer)
    {
        _hw = hw;
        _ui = SynchronizationContext.Current as WindowsFormsSynchronizationContext
              ?? throw new InvalidOperationException("AppController must be created on the UI thread.");
        Settings = settings;
        Settings.Normalize();
        Brain = new CoolingBrain(Settings.Load<BrainMemory>("brain.json"))
        {
            Personality = settings.Personality,
            ExpectedInterval = TimeSpan.FromSeconds(Settings.PollSeconds),
        };
        NitroSenseRunning = IsNitroSenseRunning();
        // restore the user's laptop profile so NitroSense isn't needed after boot
        try
        {
            if (settings.PerfMode is { } wanted && _hw.SupportedModes.Contains(wanted)) _hw.SetPerfMode(wanted);
            PerfMode = _hw.GetPerfMode();
        }
        catch { /* profile control is optional */ }
        _timer = new System.Threading.Timer(_ => Tick(), null,
            startTimer ? 300 : Timeout.Infinite, startTimer ? Settings.PollSeconds * 1000 : Timeout.Infinite);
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
        if (mode == Settings.Control)
        {
            _forceApply = true;
            return;
        }
        Settings.Control = mode;
        lock (_brainLock) Brain.Reset();
        _forceApply = true;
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
        if (p == Settings.Personality) return;
        Settings.Personality = p;
        lock (_brainLock) { Brain.Personality = p; Brain.Reset(); }
        SaveAll();
    }

    public void SetPerfMode(PerfMode mode)
    {
        try
        {
            lock (_perfLock)
            {
                _hw.SetPerfMode(mode);
                PerfMode = _hw.GetPerfMode() ?? mode;
                Settings.PerfMode = PerfMode;
            }
            Publish(new Decision(DateTime.Now, Mood.Happy, "d.perf", new object[] { PerfMode.Value }, Current, true));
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
        NitroSenseRunning = IsNitroSenseRunning();
        if (!NitroSenseRunning) Say("d.nitroClosed");
    }

    private static bool IsNitroSenseRunning()
    {
        var list = Process.GetProcessesByName("NitroSense");
        foreach (var p in list) p.Dispose();
        return list.Length > 0;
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

    internal void TickForTest() => Tick();

    private void Tick()
    {
        if (_stopping) return;
        if (Interlocked.Exchange(ref _busy, 1) == 1)
        {
            OnTickBlocked();
            return;
        }
        try
        {
            SensorSample s;
            try
            {
                Interlocked.CompareExchange(ref _telemetryBaselineTicks, Now().Ticks, 0);
                s = _hw.Read();
                if (_stopping) return; // shutdown began while the read was in flight (#6)
                // only the CPU temperature is mandatory; a bad optional channel is dropped on its
                // own so it can't hide a CPU emergency (#7)
                if (s.CpuTemp <= 0 || s.CpuTemp > 115) throw new IOException("implausible CPU reading");
                if (s.GpuTemp < 0 || s.GpuTemp > 115) s = s with { GpuTemp = 0 };
                if (s.SysTemp < 0 || s.SysTemp > 115) s = s with { SysTemp = 0 };
                bool wasLost = _errors >= 3 || _hungReported;
                _errors = 0;
                _releasedToAuto = false;
                _hungReported = false;
                Volatile.Write(ref _telemetryBaselineTicks, Now().Ticks);
                if (wasLost) Publish(new Decision(DateTime.Now, Mood.Happy, "d.sensorsBack", Array.Empty<object>(), Current, true));
            }
            catch
            {
                int errors = Interlocked.Increment(ref _errors);
                // telemetry loss is reported on its own, whether or not Auto succeeds (#15)
                if (errors == 3)
                    Publish(new Decision(DateTime.Now, Mood.Worried, "d.sensorsLost", Array.Empty<object>(), Current, true));
                // from the 3rd consecutive failure on, keep trying until the firmware takes over (#1)
                if (errors >= 3 && !_releasedToAuto) Fallback();
                if (errors >= 2) { var last = Latest; _ui.Post(_ => Updated?.Invoke(last), null); }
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
                Brain.Learning = Settings.Control == ControlMode.CoolingChan && _lastApplyOk;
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
                    lock (_perfLock)
                    {
                    var now = _hw.GetPerfMode();
                    if (now != null && PerfMode != null && now != PerfMode)
                    {
                        Settings.PerfMode = now; // changed outside (mode key / NitroSense): follow it
                        Publish(new Decision(DateTime.Now, Mood.Focused, "d.perfExternal", new object[] { now.Value }, Current, false));
                    }
                    PerfMode = now ?? PerfMode;
                    }
                }
                catch { }
            }
            _ui.Post(_ => Updated?.Invoke(s), null);

            if (_perfPoll % 15 == 0) // every ~30 s
                NitroSenseRunning = IsNitroSenseRunning();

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
        FanCommand? last;
        lock (_applyLock) last = _applied;
        var now = Now();
        bool force = _forceApply;
        bool changed = force || last is not { } a || a != cmd;
        // the firmware mode is re-asserted every 30 s from its last write, even while the
        // percentages keep changing, in case another tool switched it (#14). Auto means
        // "hands off": it is sent once and then other tools are left alone.
        bool modeDue = cmd.Mode != FanMode.Auto && now - _lastModeWrite >= TimeSpan.FromSeconds(30);
        if (!changed && !modeDue) return;

        lock (_hwLock)
        {
            if (_stopping) return;
            try
            {
                if (force || last?.Mode != cmd.Mode || modeDue)
                {
                    _hw.SetMode(cmd.Mode);
                    _lastModeWrite = now;
                }
                if (cmd.Mode == FanMode.Custom && (changed || modeDue)) _hw.SetSpeed(cmd.CpuPercent, cmd.GpuPercent);
                lock (_applyLock) _applied = cmd;
                _forceApply = false;
                _lastApply = now;
                _lastApplyOk = true;
            }
            catch
            {
                // half applied (e.g. mode accepted, speed refused): the real state is unknown,
                // so forget the cache and re-assert everything next tick (#13)
                lock (_applyLock) _applied = null;
                _forceApply = true;
                _lastApplyOk = false;
            }
        }
    }

    /// <summary>
    /// The previous tick is still inside a sensor read (stuck WMI call). Once the data is older
    /// than StaleAfter: refresh the UI as "no data", say so once, and make a single background
    /// attempt to hand the fans to the firmware. The attempt may wait behind the stuck call;
    /// it is never repeated while one is in flight, so calls can't pile up (#21).
    /// </summary>
    private void OnTickBlocked()
    {
        if (!TelemetryStale) return;
        var last = Latest;
        _ui.Post(_ => Updated?.Invoke(last), null);
        if (!_hungReported)
        {
            _hungReported = true;
            Publish(new Decision(DateTime.Now, Mood.Worried, "d.sensorsHung", Array.Empty<object>(), Current, true));
        }
        if (!_releasedToAuto && Interlocked.CompareExchange(ref _autoAttempt, 1, 0) == 0)
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { Fallback(); }
                finally { Volatile.Write(ref _autoAttempt, 0); }
            });
        }
    }

    /// <summary>
    /// Hands the fans to the firmware while the sensors are down. Auto is recorded only once the
    /// firmware accepted it; until then the last confirmed command stays and the next failed
    /// tick tries again (#1).
    /// </summary>
    private void Fallback()
    {
        lock (_hwLock)
        {
            if (_stopping) return;
            try { _hw.SetMode(FanMode.Auto); }
            catch { return; }
        }
        _releasedToAuto = true;
        var auto = new FanCommand(FanMode.Auto, 0, 0);
        lock (_applyLock) _applied = auto;
        Publish(new Decision(DateTime.Now, Mood.Worried, "d.autoSafe", Array.Empty<object>(), auto, true));
    }

    private void Publish(Decision d) => _ui.Post(_ =>
    {
        d = _dialogue.Choose(d);
        Log.Insert(0, d);
        if (Log.Count > 50) Log.RemoveAt(Log.Count - 1);
        Decided?.Invoke(d);
    }, null);

    public void SaveAll()
    {
        // timer thread and UI both save; they share the same temp file names
        lock (SaveLock)
        {
            Settings.Save("settings.json", Settings);
            lock (_brainLock) Settings.Save("brain.json", Brain.Memory);
        }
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
        _stopping = true; // from here on no tick writes to the fans (#6)
        _timer.Dispose();
        // wait for an in-flight tick, but never hang the exit on a stuck WMI call
        var until = DateTime.Now.AddSeconds(3);
        while (Volatile.Read(ref _busy) == 1 && DateTime.Now < until) Thread.Sleep(10);
        lock (_hwLock)
        {
            try { _hw.SetMode(FanMode.Auto); } catch { }
        }
        SaveAll();
        lock (_hwLock) _hw.Dispose();
    }
}
