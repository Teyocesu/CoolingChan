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

        // a normal (non-elevated) launch, e.g. the desktop shortcut: go through the elevated
        // on-demand task so there is no UAC prompt; fall back to UAC if it isn't registered
        if (!demo && !IsAdmin())
            return (!tray && StartupTask.RunOpenTask()) || Relaunch(args) ? 0 : 1;

        using var mutex = new Mutex(true, demo ? "CoolingChan.Demo" : "CoolingChan.Single", out bool first);
        if (!first)
        {
            // already running: bring its window up instead of starting a second copy
            if (!tray && EventWaitHandle.TryOpenExisting(CoolingChanContext.ShowEventName, out var show))
                using (show) show.Set();
            return 0;
        }

        ApplicationConfiguration.Initialize();
        if (demo) Settings.FilePrefix = "demo-";
        // install the UI sync context now: AppController captures it to marshal sensor events
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        var settings = Settings.Load<Settings>("settings.json");
        string? langArg = args.FirstOrDefault(a => a.StartsWith("--lang="))?[7..];
        Strings.Init(langArg ?? settings.Language);

        IFanHardware? hw = null;
        if (!demo)
        {
            hw = AcerWmi.TryOpen(out var error);
            if (hw == null)
            {
                var answer = MessageBox.Show(Strings.T("err.body", error ?? "?"), Strings.T("err.title"),
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                if (answer != DialogResult.Yes) return 1;
            }
        }
        hw ??= new DemoHardware();

        int snap = Array.IndexOf(args, "--snap"); // dev helper: save screenshots and exit
        using var ctx = new CoolingChanContext(hw, settings, showWindow: !tray,
            snapDir: snap >= 0 && snap + 1 < args.Length ? args[snap + 1] : null);
        Application.Run(ctx);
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
    public const string ShowEventName = @"Local\CoolingChan.Show";

    private readonly EventWaitHandle _showEvent = new(false, EventResetMode.AutoReset, ShowEventName);
    private readonly RegisteredWaitHandle _showWait;
    private readonly AppController _app;
    private readonly TrayIcons _tray;
    private readonly TaskbarStrip _strip;
    private readonly MainForm _main;
    private readonly System.Windows.Forms.Timer _topmost = new() { Interval = 4000 };

    public CoolingChanContext(IFanHardware hw, Settings settings, bool showWindow, string? snapDir = null)
    {
        _app = new AppController(hw, settings);
        _main = new MainForm(_app);
        _strip = new TaskbarStrip(_app);
        _tray = new TrayIcons(_app);

        _tray.OpenRequested += ShowMain;
        _strip.OpenRequested += ShowMain;
        _tray.ExitRequested += Exit;
        _main.SettingsChanged += ApplySettings;
        _topmost.Tick += (_, _) => _strip.KeepOnTop();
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
        if (_app.Settings.ShowStrip) _strip.Show(); else _strip.Hide();
        _tray.Rebuild();
        _tray.Refresh();
    }

    private void ShowMain()
    {
        _main.Show();
        if (_main.WindowState == FormWindowState.Minimized) _main.WindowState = FormWindowState.Normal;
        _main.Activate();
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
        _showWait.Unregister(null);
        _showEvent.Dispose();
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
