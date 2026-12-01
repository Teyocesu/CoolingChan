using System.Diagnostics;
using System.Security.Principal;
using CoolingChan.Core;
using CoolingChan.Hardware;
using CoolingChan.UI;

namespace CoolingChan;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // build-time helpers
        if (args.Length == 2 && args[0] == "--export-icon") { AppIcon.Export(args[1]); return 0; }
        if (args.Length == 2 && args[0] == "--export-moods") { AppIcon.ExportMoodSheet(args[1]); return 0; }

        bool demo = args.Contains("--demo");
        bool tray = args.Contains("--tray");

        // one-shot: register "Start with Windows" + the no-UAC open task, then exit
        if (args.Contains("--register-startup"))
        {
            if (!IsAdmin()) return Relaunch(args) ? 0 : 1;
            return StartupTask.Set(true) ? 0 : 2;
        }

        // a --demo instance gets its own show/exit events, like its own mutex (#5)
        if (demo) Signals.Suffix = ".Demo";

        // clean shutdown of a running instance (used by updates): fans go back to Auto
        if (args.Contains("--exit")) return Signals.Send(Signals.Exit) ? 0 : 1;

        // already running? just bring its window up (works without elevation)
        if (!demo && !tray && Signals.Send(Signals.Show)) return 0;

        // a normal (non-elevated) launch, e.g. the desktop shortcut: go through the elevated
        // on-demand task so there is no UAC prompt; fall back to UAC if it isn't registered
        if (!demo && !IsAdmin())
            return (!tray && StartupTask.RunOpenTask()) || Relaunch(args) ? 0 : 1;

        using var mutex = new Mutex(true, demo ? "CoolingChan.Demo" : "CoolingChan.Single", out bool first);
        if (!first)
        {
            // already running: bring its window up instead of starting a second copy
            if (!tray) Signals.Send(Signals.Show);
            return 0;
        }

        ApplicationConfiguration.Initialize();
        if (demo) Settings.FilePrefix = "demo-";
        // install the UI sync context now: AppController captures it to marshal sensor events
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        var settings = Settings.Load<Settings>("settings.json");
        settings.Normalize();
        string? langArg = args.FirstOrDefault(a => a.StartsWith("--lang="))?[7..];
        Strings.Init(langArg ?? settings.Language);

        IFanHardware? hw = null;
        Mutex? demoMutex = null;
        if (!demo)
        {
            hw = AcerWmi.TryOpen(out var error);
            if (hw == null)
            {
                var answer = MessageBox.Show(Strings.T("err.body", error ?? "?"), Strings.T("err.title"),
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                if (answer != DialogResult.Yes) return 1;
                // From here this process is a demo: give the real controller's slot back so a
                // normal launch can still start it once WMI works (#12), and take the demo's
                // mutex, events, data files (#4) and language instead.
                // releasing ownership is not enough: while a handle stays open the name exists and
                // a new launch sees createdNew == false (#12)
                mutex.ReleaseMutex();
                mutex.Dispose();
                demoMutex = new Mutex(true, "CoolingChan.Demo", out bool demoFirst);
                Signals.Suffix = ".Demo";
                if (!demoFirst)
                {
                    Signals.Send(Signals.Show);
                    demoMutex.Dispose();
                    return 0;
                }
                Settings.FilePrefix = "demo-";
                settings = Settings.Load<Settings>("settings.json");
                settings.Normalize();
                Strings.Init(langArg ?? settings.Language);
            }
        }
        hw ??= new DemoHardware();

        int snap = Array.IndexOf(args, "--snap"); // dev helper: save screenshots and exit
        using var ctx = new CoolingChanContext(hw, settings, showWindow: !tray,
            snapDir: snap >= 0 && snap + 1 < args.Length ? args[snap + 1] : null);
        Application.Run(ctx);
        demoMutex?.Dispose();
        return 0;
    }

    private static bool IsAdmin()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static bool Relaunch(string[] args)
    {
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, string.Join(' ', args.Select(a => $"\"{a}\"")))
            {
                UseShellExecute = true,
                Verb = "runas",
            });
            return true;
        }
        catch { return false; } // user said no to UAC
    }
}

/// <summary>Wires the controller, tray icons, mini bar and dashboard together.</summary>
internal sealed class CoolingChanContext : ApplicationContext
{
    private readonly EventWaitHandle _showEvent = Signals.Create(Signals.Show);
    private readonly EventWaitHandle _exitEvent = Signals.Create(Signals.Exit);
    private readonly RegisteredWaitHandle _showWait, _exitWait;
    private readonly AppController _app;
    private readonly TrayIcons _tray;
    private readonly TaskbarStrip _strip;
    private readonly MainForm _main;
    private readonly NitroKeyHook _nitroKey;
    private readonly System.Windows.Forms.Timer _topmost = new() { Interval = 4000 };

    public CoolingChanContext(IFanHardware hw, Settings settings, bool showWindow, string? snapDir = null)
    {
        _app = new AppController(hw, settings);
        _main = new MainForm(_app);
        _strip = new TaskbarStrip(_app);
        _tray = new TrayIcons(_app);
        _nitroKey = new NitroKeyHook(() => _app.Settings.NitroKeyOpensChan && !_app.IsDemo);
        var started = DateTime.Now;
        _nitroKey.Triggered += () =>
        {
            // NitroSense may pop its own window at logon: close it, but don't open the
            // dashboard unless the key is pressed after startup has settled
            if (DateTime.Now - started < TimeSpan.FromSeconds(60)) return;
            ShowMain();
            _app.Say("d.nitroKey");
        };

        _tray.OpenRequested += ShowMain;
        _strip.OpenRequested += ShowMain;
        _tray.ExitRequested += Exit;
        _main.SettingsChanged += ApplySettings;
        _topmost.Interval = 1500;
        _topmost.Tick += (_, _) => _strip.KeepOnTop(_app.Settings.ShowStrip);
        _topmost.Start();

        ApplySettings();
        if (showWindow) ShowMain();
        _app.Greet();
        Application.ApplicationExit += (_, _) => Shutdown();
        // never leave the fans pinned at a low custom speed if we die or Windows shuts down
        AppDomain.CurrentDomain.UnhandledException += (_, _) => _app.EmergencyRelease();
        Application.ThreadException += (_, e) => { _app.EmergencyRelease(); MessageBox.Show(e.Exception.Message, "Cooling-chan"); };
        Microsoft.Win32.SystemEvents.SessionEnding += (_, _) => { _app.EmergencyRelease(); _app.SaveAll(); };
        if (snapDir != null) ScheduleSnapshot(snapDir);

        // a second launch (shortcut, tray-less start) signals this event to show the window
        var ui = SynchronizationContext.Current!;
        _showWait = ThreadPool.RegisterWaitForSingleObject(_showEvent,
            (_, _) => ui.Post(_ => ShowMain(), null), null, Timeout.Infinite, executeOnlyOnce: false);
        _exitWait = ThreadPool.RegisterWaitForSingleObject(_exitEvent,
            (_, _) => ui.Post(_ => Exit(), null), null, Timeout.Infinite, executeOnlyOnce: true);
    }

    private void ScheduleSnapshot(string dir)
    {
        var t = new System.Windows.Forms.Timer { Interval = 26000 };
        t.Tick += (_, _) =>
        {
            t.Dispose();
            Directory.CreateDirectory(dir);
            using (var bmp = new Bitmap(_main.Width, _main.Height))
            {
                _main.DrawToBitmap(bmp, new Rectangle(Point.Empty, _main.Size));
                bmp.Save(Path.Combine(dir, "dashboard.png"));
            }
            foreach (var (bg, name) in new[] { (Color.FromArgb(32, 32, 32), "strip-dark.png"), (Color.FromArgb(238, 242, 248), "strip-light.png") })
            {
                using var shot = _strip.Snapshot(bg);
                shot.Save(Path.Combine(dir, name));
            }
            Exit();
        };
        t.Start();
    }

    private void ApplySettings()
    {
        _strip.KeepOnTop(_app.Settings.ShowStrip);
        _tray.Rebuild();
        _tray.Refresh();
    }

    private void ShowMain()
    {
        _main.Show();
        if (_main.WindowState == FormWindowState.Minimized) _main.WindowState = FormWindowState.Normal;
        // Windows may refuse a plain Activate() from a background app; a brief TopMost pops it up
        _main.TopMost = true;
        _main.Activate();
        _main.TopMost = false;
    }

    private void Exit()
    {
        _main.ReallyClose = true;
        ExitThread();
    }

    private bool _down;
    private void Shutdown()
    {
        if (_down) return;
        _down = true;
        _nitroKey.Dispose();
        _showWait.Unregister(null);
        _exitWait.Unregister(null);
        _showEvent.Dispose();
        _exitEvent.Dispose();
        _topmost.Dispose();
        _tray.Dispose();
        _app.Dispose(); // fans back to Auto
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { Shutdown(); _strip.Dispose(); _main.Dispose(); }
        base.Dispose(disposing);
    }
}
