using System.Drawing.Text;
using System.Runtime.InteropServices;
using CoolingChan.Brain;
using CoolingChan.Core;

namespace CoolingChan.UI;

/// <summary>
/// Notification-area icons: Cooling-chan herself (menu, double-click opens the dashboard)
/// and, optionally, two icons with the CPU and GPU temperature drawn as numbers.
/// Icons are only regenerated when the number or mood changes.
/// </summary>
public sealed class TrayIcons : IDisposable
{
    private readonly AppController _app;
    private readonly NotifyIcon _chan, _cpu, _gpu;
    private int _lastCpu = int.MinValue, _lastGpu = int.MinValue;
    private Mood? _lastMood;

    public event Action? OpenRequested;
    public event Action? ExitRequested;

    public TrayIcons(AppController app)
    {
        _app = app;
        _chan = new NotifyIcon { Text = "Cooling-chan", Visible = true };
        _cpu = new NotifyIcon { Text = "CPU" };
        _gpu = new NotifyIcon { Text = "GPU" };
        foreach (var n in new[] { _chan, _cpu, _gpu })
            n.MouseDoubleClick += (_, e) => { if (e.Button == MouseButtons.Left) OpenRequested?.Invoke(); };

        SetIcon(_chan, ChanIcon(Mood.Happy));
        _app.Updated += _ => Refresh();
        _app.Decided += d =>
        {
            if (_app.Settings.ChatBubbles && !_app.Settings.ShowStrip && d.Important)
                _chan.ShowBalloonTip(4000, "Cooling-chan", Strings.T(d.Key, d.Args), ToolTipIcon.None);
        };
    }

    /// <summary>(Re)creates the context menu, e.g. after a language change.</summary>
    public void Rebuild()
    {
        var old = _chan.ContextMenuStrip;
        var menu = new ContextMenuStrip { ShowImageMargin = false, Renderer = new DarkMenuRenderer() };
        menu.Items.Add(Strings.T("ui.open"), null, (_, _) => OpenRequested?.Invoke());
        menu.Items.Add(new ToolStripSeparator());
        foreach (var (mode, key) in new[] { (ControlMode.CoolingChan, "ui.ctl.chan"), (ControlMode.Auto, "ui.ctl.auto"), (ControlMode.Max, "ui.ctl.max") })
            menu.Items.Add(Strings.T(key), null, (_, _) => _app.SetControl(mode));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Strings.T("ui.exit"), null, (_, _) => ExitRequested?.Invoke());
        _chan.ContextMenuStrip = _cpu.ContextMenuStrip = _gpu.ContextMenuStrip = menu;
        old?.Dispose();
    }

    public void Refresh()
    {
        var s = _app.Latest;
        bool temps = _app.Settings.ShowTrayTemps;
        _cpu.Visible = _gpu.Visible = temps;

        var mood = _app.Settings.Control == ControlMode.CoolingChan ? _app.Brain.Mood : Mood.Happy;
        if (mood != _lastMood) { _lastMood = mood; SetIcon(_chan, ChanIcon(mood)); }
        bool stale = _app.TelemetryStale; // (#15)
        bool waiting = !stale && s.Time == default;
        string noData = Strings.T(waiting ? "ui.waitingData" : "ui.noData");
        stale |= waiting;
        _chan.Text = Trim(stale
            ? $"Cooling-chan · {noData}"
            : $"Cooling-chan · CPU {s.CpuTemp}° · GPU {s.GpuTemp}° · {s.CpuFanRpm}/{s.GpuFanRpm} rpm");

        if (!temps) return;
        int cpu = stale ? -1 : s.CpuTemp, gpu = stale ? -1 : s.GpuTemp;
        // icons are cached per value; the tooltips (RPM) refresh on every sample (#16)
        if (cpu != _lastCpu) { _lastCpu = cpu; SetIcon(_cpu, NumberIcon(cpu, Theme.Ice)); }
        if (gpu != _lastGpu) { _lastGpu = gpu; SetIcon(_gpu, NumberIcon(gpu, Theme.Gpu)); }
        _cpu.Text = stale ? $"CPU · {noData}" : $"CPU {s.CpuTemp}°C · {s.CpuFanRpm} rpm";
        _gpu.Text = stale ? $"GPU · {noData}" : $"GPU {s.GpuTemp}°C · {s.GpuFanRpm} rpm";
    }

    private static string Trim(string s) => s.Length > 127 ? s[..127] : s;

    private static int IconSize => Math.Max(16, SystemInformation.SmallIconSize.Width);

    private static Icon ChanIcon(Mood mood)
    {
        using var bmp = ChanRenderer.Render(IconSize, mood);
        return ToIcon(bmp);
    }

    /// <summary>Temperature as big digits with a coloured underline (cyan CPU, violet GPU).</summary>
    private static Icon NumberIcon(int value, Color accent)
    {
        int n = IconSize;
        using var bmp = new Bitmap(n, n);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            string text = value < 0 ? "--" : Math.Clamp(value, 0, 99).ToString();
            using var f = new Font(Theme.Family, n * 0.74f, FontStyle.Bold, GraphicsUnit.Pixel);
            var size = g.MeasureString(text, f, n, StringFormat.GenericTypographic);
            using var b = new SolidBrush(value < 0 ? Theme.Muted : Theme.TempColor(value) == Theme.Ice ? Color.White : Theme.TempColor(value));
            g.DrawString(text, f, b, (n - size.Width) / 2f, (n * 0.86f - size.Height) / 2f, StringFormat.GenericTypographic);
            using var bar = new SolidBrush(accent);
            g.FillRectangle(bar, n * 0.12f, n * 0.86f, n * 0.76f, Math.Max(2, n / 8f));
        }
        return ToIcon(bmp);
    }

    private static Icon ToIcon(Bitmap bmp)
    {
        IntPtr h = bmp.GetHicon();
        using var tmp = Icon.FromHandle(h);
        var icon = (Icon)tmp.Clone();
        DestroyIcon(h);
        return icon;
    }

    private static void SetIcon(NotifyIcon n, Icon icon)
    {
        var old = n.Icon;
        n.Icon = icon;
        old?.Dispose();
    }

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);

    public void Dispose()
    {
        foreach (var n in new[] { _chan, _cpu, _gpu }) { n.Visible = false; n.Icon?.Dispose(); n.Dispose(); }
    }
}

/// <summary>Dark context menu to match the app.</summary>
public sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
{
    public DarkMenuRenderer() : base(new DarkColors()) { }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = Theme.Text;
        base.OnRenderItemText(e);
    }

    private sealed class DarkColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Theme.Panel;
        public override Color MenuItemSelected => Theme.PanelHi;
        public override Color MenuItemBorder => Theme.Line;
        public override Color MenuBorder => Theme.Line;
        public override Color SeparatorDark => Theme.Line;
        public override Color SeparatorLight => Theme.Panel;
        public override Color ImageMarginGradientBegin => Theme.Panel;
        public override Color ImageMarginGradientMiddle => Theme.Panel;
        public override Color ImageMarginGradientEnd => Theme.Panel;
    }
}
