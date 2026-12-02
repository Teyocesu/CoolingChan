using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using CoolingChan.Brain;
using CoolingChan.Core;
using CoolingChan.Hardware;

namespace CoolingChan.UI;

/// <summary>
/// The dashboard: a borderless, hand-painted window in a bright anime-school style
/// (white cards, slanted labels, halo motifs, a chat feed for Cooling-chan).
/// No heavy controls; it only repaints while visible, and closing it hides it to the tray.
/// </summary>
public sealed class MainForm : Form
{
    private const int W = 940, H = 660, TitleH = 52;
    private static readonly RectangleF Portrait = new(17, 64, 279, 270);

    private readonly AppController _app;
    private readonly System.Windows.Forms.Timer _anim = new() { Interval = 65 };
    private readonly SpeechMotion _speech = new();
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private readonly List<(RectangleF Rect, Action Click)> _hits = new();
    private readonly List<(RectangleF Rect, Action<float> Drag)> _sliders = new();

    // hover descriptions: areas registered while painting, shown after a short rest
    private readonly List<(RectangleF Rect, string Key)> _tips = new();
    private readonly System.Windows.Forms.Timer _tipTimer = new() { Interval = 450 };
    private string? _tipHover, _tipShown;
    private PointF _tipAt;
    private RectangleF _tipRect;
    private Action<float>? _activeSlider;
    private PointF _mouse = new(-1, -1);
    private bool _startup;
    private float _t, _blink;
    private DateTime _nextBlink = DateTime.Now.AddSeconds(3);
    // UI zoom on top of Windows scaling: text was too small at 100 % on 1080p screens.
    // Shrinks automatically if the window would not fit the screen.
    // computed once per monitor/DPI change, not on every paint and mouse event
    private float _zoom = ComputeZoom(Screen.PrimaryScreen!, 96);
    private float Dpi => DeviceDpi / 96f * _zoom;

    private static float ComputeZoom(Screen screen, int dpi)
    {
        var wa = screen.WorkingArea;
        float fit = Math.Min(wa.Width * 0.95f / (W * dpi / 96f), wa.Height * 0.95f / (H * dpi / 96f));
        return Math.Clamp(Math.Min(1.2f, fit), 0.8f, 1.2f);
    }

    public bool ReallyClose { get; set; }
    public event Action? SettingsChanged;

    public MainForm(AppController app)
    {
        _app = app;
        Text = "Cooling-chan";
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        DoubleBuffered = true;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size((int)(W * Dpi), (int)(H * Dpi));
        Icon = AppIcon.Get();

        _startup = StartupTask.IsEnabled();
        _app.Updated += _ => { if (Visible && WindowState != FormWindowState.Minimized) Invalidate(); };
        _app.Decided += d =>
        {
            if (!Visible || WindowState == FormWindowState.Minimized) return;
            _speech.Start(Dialogue.Text(d));
            _anim.Interval = 33;
            Invalidate();
        };
        _anim.Tick += (_, _) => Animate();
        _tipTimer.Tick += (_, _) =>
        {
            _tipTimer.Stop();
            _tipShown = _tipHover;
            _tipAt = _mouse;
            Invalidate();
        };
        VisibleChanged += (_, _) => { if (Visible) _anim.Start(); else _anim.Stop(); };
        Resize += (_, _) => { if (WindowState == FormWindowState.Minimized) _anim.Stop(); else if (Visible) _anim.Start(); };
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.Style |= 0x00020000;      // WS_MINIMIZEBOX: taskbar click minimizes/restores
            cp.ClassStyle |= 0x00020000; // CS_DROPSHADOW
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int round = 2; // DWMWCP_ROUND: Windows 11 rounded corners
        DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int));
        int border = ColorTranslator.ToWin32(Theme.Line);
        DwmSetWindowAttribute(Handle, 34, ref border, sizeof(int));
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        _zoom = ComputeZoom(Screen.FromHandle(Handle), DeviceDpi);
        ClientSize = new Size((int)(W * Dpi), (int)(H * Dpi));
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!ReallyClose && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
        }
        base.OnFormClosing(e);
    }

    private void Animate()
    {
        _t = (float)(_clock.Elapsed.TotalSeconds % (Math.PI * 10));
        if (!_speech.Active && _anim.Interval != 65) _anim.Interval = 65;
        var now = DateTime.Now;
        if (now >= _nextBlink)
        {
            double ms = (now - _nextBlink).TotalMilliseconds;
            _blink = ms < 170 ? (float)Math.Sin(ms / 170 * Math.PI) : 0;
            if (ms >= 170) _nextBlink = now.AddSeconds(2.5 + Random.Shared.NextDouble() * 3);
        }
        Invalidate(Rectangle.Round(Scaled(Portrait)));
    }

    private RectangleF Scaled(RectangleF r) => new(r.X * Dpi, r.Y * Dpi, r.Width * Dpi, r.Height * Dpi);

    private Mood CurrentMood => _app.Settings.Control == ControlMode.CoolingChan ? _app.Brain.Mood : Mood.Happy;

    // =================================================================================
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.Smooth(g);
        g.ScaleTransform(Dpi, Dpi);
        var mood = CurrentMood;

        // animation frames only invalidate the portrait
        if (Rectangle.Round(Scaled(Portrait)).Contains(e.ClipRectangle))
        {
            DrawShowcase(g, mood);
            DrawTooltip(g);
            return;
        }

        _hits.Clear();
        _sliders.Clear();
        _tips.Clear();
        var s = _app.Latest;

        Theme.Backdrop(g, new RectangleF(0, 0, W, H));
        DrawTitleBar(g);
        DrawChanCard(g, mood);
        DrawCards(g, s);
        DrawChart(g);
        DrawPerfModes(g);
        DrawControls(g);
        DrawCurve(g);
        DrawToggles(g);
        DrawTooltip(g);
    }

    private void Tip(RectangleF r, string key) => _tips.Add((r, key));

    /// <summary>Navy bubble with a short explanation of what is under the mouse.</summary>
    private void DrawTooltip(Graphics g)
    {
        if (_tipShown == null) { _tipRect = RectangleF.Empty; return; }
        string text = Strings.T(_tipShown);
        using var f = Theme.F(8.5f);
        const float pad = 10, maxW = 250;
        var size = g.MeasureText(text, f, (int)maxW);
        var box = new RectangleF(_tipAt.X + 12, _tipAt.Y + 20, size.Width + pad * 2, size.Height + pad * 2 - 2);
        if (box.Right > W - 8) box.X = W - 8 - box.Width;
        if (box.Bottom > H - 8) box.Y = _tipAt.Y - 12 - box.Height; // flip above the cursor
        if (box.X < 8) box.X = 8;
        Theme.Shadow(g, box, 8, 30);
        using (var p = Theme.Round(box, 8))
        using (var b = new SolidBrush(Color.FromArgb(246, Theme.Text)))
            g.FillPath(b, p);
        using (var p = Theme.Slant(new RectangleF(box.X + 10, box.Y - 3, 22, 4), 2))
        using (var y = new SolidBrush(Theme.Yellow))
            g.FillPath(y, p);
        using var tb = new SolidBrush(Color.White);
        g.DrawText(text, f, tb, new RectangleF(box.X + pad, box.Y + pad - 1, size.Width + 2, size.Height + 2));
        _tipRect = RectangleF.Inflate(box, 8, 8);
    }

    private void HideTip()
    {
        _tipTimer.Stop();
        _tipHover = null;
        if (_tipShown != null)
        {
            _tipShown = null;
            Invalidate(Rectangle.Round(Scaled(_tipRect)));
        }
    }

    // ---- title bar ------------------------------------------------------------------
    private void DrawTitleBar(Graphics g)
    {
        ChanRenderer.Draw(g, new RectangleF(14, 8, 38, 38), Mood.Happy);
        using var title = Theme.F(15, FontStyle.Bold | FontStyle.Italic);
        using var tb = new SolidBrush(Theme.Text);
        g.DrawText("COOLING-CHAN", title, tb, 54, 11);
        float x = 54 + g.MeasureText("COOLING-CHAN", title).Width + 4;

        using var chipF = Theme.F(7.5f, FontStyle.Bold | FontStyle.Italic);
        if (_app.IsDemo) x = Theme.Chip(g, Strings.T("ui.demo"), chipF, x, 19, Theme.Warn, solid: true) + 6;
        if (_app.NitroSenseRunning)
        {
            // warning + one-click close button right next to it
            using var btnF = Theme.F(7.5f, FontStyle.Bold | FontStyle.Italic);
            string btn = Strings.T("ui.closeNitro").ToUpperInvariant();
            float btnW = g.MeasureText(btn, btnF).Width + 16;
            float right = Theme.Chip(g, "! " + Strings.T("ui.nitroWarn"), chipF, x, 19, Theme.Warn, maxWidth: W - 110 - x - btnW - 6);
            var br = new RectangleF(right + 4, 18, btnW, 20);
            bool hover = br.Contains(_mouse);
            using (var p = Theme.Slant(br, 5))
            using (var b = new SolidBrush(hover ? Theme.Lerp(Theme.Warn, Color.Black, 0.15f) : Theme.Warn))
                g.FillPath(b, p);
            using var wb = new SolidBrush(Color.White);
            g.DrawText(btn, btnF, wb, br, new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center });
            _hits.Add((br, () => { _app.CloseNitroSense(); Invalidate(); }));
        }

        TitleButton(g, new RectangleF(W - 92, 10, 36, 30), false, () => WindowState = FormWindowState.Minimized);
        TitleButton(g, new RectangleF(W - 50, 10, 36, 30), true, Hide);
    }

    private void TitleButton(Graphics g, RectangleF r, bool close, Action click)
    {
        bool hover = r.Contains(_mouse);
        if (hover)
        {
            using var p = Theme.Round(r, 6);
            using var b = new SolidBrush(close ? Theme.Hot : Theme.PanelHi);
            g.FillPath(b, p);
        }
        using var pen = new Pen(hover && close ? Color.White : Theme.Text, 1.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        float cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2;
        if (close) { g.DrawLine(pen, cx - 5, cy - 5, cx + 5, cy + 5); g.DrawLine(pen, cx + 5, cy - 5, cx - 5, cy + 5); }
        else g.DrawLine(pen, cx - 6, cy, cx + 6, cy);
        _hits.Add((r, click));
    }

    // ---- Cooling-chan card ----------------------------------------------------------
    private void DrawChanCard(Graphics g, Mood mood)
    {
        var card = new RectangleF(16, 64, 280, 580);
        Theme.Card(g, card, 12);
        DrawShowcase(g, mood);

        // name plate
        using var nf = Theme.F(12, FontStyle.Bold | FontStyle.Italic);
        var plate = new RectangleF(28, 340, 162, 30);
        using (var p = Theme.Slant(plate, 10)) using (var b = new SolidBrush(Theme.Text)) g.FillPath(b, p);
        using (var p = Theme.Slant(new RectangleF(plate.Right + 3, plate.Y, 12, 30), 10)) using (var b = new SolidBrush(Theme.Yellow)) g.FillPath(b, p);
        using var wb = new SolidBrush(Color.White);
        g.DrawText("Cooling-chan", nf, wb, plate.X + 16, plate.Y + 4);
        using var cf = Theme.F(7.5f, FontStyle.Bold | FontStyle.Italic);
        float chipRight = Theme.Chip(g, MoodName(mood).ToUpperInvariant(), cf, 212, 346, MoodColor(mood), solid: true);
        Tip(new RectangleF(212, 344, chipRight - 212, 22), "tip.mood");

        // chat feed (oldest at the top, newest at the bottom, like a messaging app)
        Tip(Theme.Header(g, "CHAT", 28, 384), "tip.chat");
        using var tf = Theme.F(7, FontStyle.Italic);
        using var mb = new SolidBrush(Theme.Muted);
        using (var sep = new Pen(Theme.Line, 1)) g.DrawLine(sep, 28, 411, card.Right - 12, 411);

        using var bf = Theme.F(8.25f);
        var msgs = _app.Log.Take(4).ToArray(); // newest first
        // fit as many recent messages as possible, then stack them top-down (oldest first)
        var placed = new List<(Decision D, RectangleF Bubble, string Text)>();
        float room = card.Bottom - 14 - 422, used = 0;
        foreach (var d in msgs)
        {
            string text = Dialogue.Text(d);
            var size = g.MeasureText(text, bf, 176);
            float h = Math.Max(30, size.Height + 12);
            if (used + h > room) break;
            placed.Add((d, new RectangleF(64, 0, Math.Min(size.Width + 22, 196), h), text));
            used += h + 10;
        }
        placed.Reverse();
        float yy = 422;
        for (int i = 0; i < placed.Count; i++)
        {
            var b0 = placed[i].Bubble;
            placed[i] = (placed[i].D, new RectangleF(b0.X, yy, b0.Width, b0.Height), placed[i].Text);
            yy += b0.Height + 10;
        }
        placed.Reverse(); // index 0 = newest again
        for (int i = 0; i < placed.Count; i++)
        {
            var (d, bubble, text) = placed[i];
            bool newest = i == 0;
            var av = new RectangleF(26, bubble.Bottom - 30, 30, 30);
            using (var ap = new GraphicsPath())
            {
                ap.AddEllipse(av);
                using var ab = new SolidBrush(Theme.PanelHi);
                g.FillPath(ab, ap);
                var st = g.Save();
                g.SetClip(ap);
                ChanRenderer.Draw(g, new RectangleF(av.X - 5, av.Y - 3, av.Width + 10, av.Height + 10), d.Mood);
                g.Restore(st);
                using var ring = new Pen(newest ? Theme.Ice : Theme.Line, 1.5f);
                g.DrawEllipse(ring, av);
            }
            using (var p = Theme.Round(bubble, 10))
            {
                if (newest) { using var b = new LinearGradientBrush(bubble, Theme.Ice, Theme.IceDeep, 90f); g.FillPath(b, p); }
                else { using var b = new SolidBrush(Theme.PanelHi); g.FillPath(b, p); }
            }
            using (var textBrush = new SolidBrush(newest ? Color.White : Theme.Text))
                g.DrawText(text, bf, textBrush, new RectangleF(bubble.X + 11, bubble.Y + 6, bubble.Width - 16, bubble.Height - 8));
            var ts = d.Time.ToString("HH:mm");
            g.DrawText(ts, tf, mb, Math.Min(bubble.Right + 4, card.Right - 32), bubble.Bottom - 13);
        }
    }

    /// <summary>The top of the character card: sky backdrop, halo, full-body pose.</summary>
    private void DrawShowcase(Graphics g, Mood mood)
    {
        var area = new RectangleF(16.5f, 64.5f, 279, 268);
        var st = g.Save();
        using (var clip = Theme.Round(new RectangleF(16.5f, 64.5f, 279, 320), 12))
        {
            g.SetClip(clip);
            g.SetClip(area, CombineMode.Intersect);
        }
        using (var sky = new LinearGradientBrush(area, Color.FromArgb(198, 227, 255), Color.FromArgb(246, 251, 255), 90f))
            g.FillRectangle(sky, area);
        using (var stripe = new SolidBrush(Color.FromArgb(70, Color.White)))
            for (int i = 0; i < 7; i++)
            {
                float x0 = area.X + i * 64 + 40;
                g.FillPolygon(stripe, new[] { new PointF(x0, area.Y), new PointF(x0 + 22, area.Y),
                    new PointF(x0 - 70, area.Bottom), new PointF(x0 - 92, area.Bottom) });
            }
        Theme.Glow(g, new RectangleF(36, 90, 240, 230), MoodColor(mood), 70);
        // soft floor: a pale ellipse she stands on, fading into the white card
        using (var fade = new LinearGradientBrush(new RectangleF(area.X, area.Bottom - 46, area.Width, 47), Color.FromArgb(0, 255, 255, 255), Color.White, 90f))
            g.FillRectangle(fade, area.X, area.Bottom - 46, area.Width, 47);
        using (var floor = new SolidBrush(Color.FromArgb(40, Theme.IceDeep)))
            g.FillEllipse(floor, 96, 314, 120, 12);

        // halo above her head, gently floating
        float hy = 71 + MathF.Sin(_t * 1.8f) * 2;
        using (var glowPen = new Pen(Theme.Alpha(Theme.Yellow, 70), 7f)) g.DrawEllipse(glowPen, 124, hy, 64, 14);
        using (var halo = new Pen(Theme.Yellow, 2.4f)) g.DrawEllipse(halo, 124, hy, 64, 14);

        ChanRenderer.DrawBody(g, new RectangleF(36, 84 - 3.5f * _speech.Nod(), 240, 240), mood, _blink, _t);
        g.Restore(st);
    }

    private static Color MoodColor(Mood m) => m switch
    {
        Mood.Panic => Theme.Hot, Mood.Worried => Theme.Warn, Mood.Sleepy => Theme.Gpu, Mood.Focused => Theme.IceDeep, _ => Theme.Ice,
    };

    private static string MoodName(Mood m) => (m, Strings.Spanish) switch
    {
        (Mood.Sleepy, true) => "Dormilona", (Mood.Sleepy, false) => "Sleepy",
        (Mood.Happy, true) => "Contenta", (Mood.Happy, false) => "Happy",
        (Mood.Focused, true) => "Concentrada", (Mood.Focused, false) => "Focused",
        (Mood.Worried, true) => "Preocupada", (Mood.Worried, false) => "Worried",
        (_, true) => "¡Pánico!", _ => "Panic!",
    };

    // ---- stat cards -----------------------------------------------------------------
    private void DrawCards(Graphics g, SensorSample s)
    {
        float x = 312, w = 146, gap = 12;
        Tip(new RectangleF(x, 64, w, 116), "tip.cpu");
        Tip(new RectangleF(x + (w + gap), 64, w, 116), "tip.gpu");
        Tip(new RectangleF(x + 2 * (w + gap), 64, w, 116), "tip.fans");
        Tip(new RectangleF(x + 3 * (w + gap), 64, w, 116), "tip.load");
        // while telemetry is lost the last sample is not presented as current (#15)
        bool stale = _app.TelemetryStale;
        bool waiting = !stale && s.Time == default;
        string noData = Strings.T(waiting ? "ui.waitingData" : "ui.noData").ToUpperInvariant();
        stale |= waiting;
        GaugeCard(g, new RectangleF(x, 64, w, 116), Strings.T("ui.cpu"), stale ? 0 : s.CpuTemp, stale ? noData : $"{s.CpuFanRpm} RPM", Theme.Ice);
        GaugeCard(g, new RectangleF(x + (w + gap), 64, w, 116), Strings.T("ui.gpu"), stale ? 0 : s.GpuTemp, stale ? noData : $"{s.GpuFanRpm} RPM", Theme.Gpu);

        var cmd = _app.Current;
        bool known = _app.FanStateKnown; // (#20)
        string fan = !known ? "?" : cmd.Mode switch { FanMode.Max => "MAX", FanMode.Custom => $"{Math.Max(cmd.CpuPercent, cmd.GpuPercent)}%", _ => "AUTO" };
        string fanFoot = !known ? Strings.T("ui.unconfirmed").ToUpperInvariant()
            : cmd.Mode == FanMode.Custom ? $"CPU {cmd.CpuPercent}% · GPU {cmd.GpuPercent}%" : $"{Strings.T("ui.system")} {s.SysTemp}°";
        ValueCard(g, new RectangleF(x + 2 * (w + gap), 64, w, 116), Strings.T("ui.fans"), fan,
            cmd.Mode == FanMode.Max ? Theme.Hot : Theme.Ice, fanFoot,
            cmd.Mode == FanMode.Max ? 1f : cmd.Mode == FanMode.Custom ? Math.Max(cmd.CpuPercent, cmd.GpuPercent) / 100f : -1);
        ValueCard(g, new RectangleF(x + 3 * (w + gap), 64, w, 116), Strings.T("ui.load"), $"{s.CpuLoad:0}%",
            Theme.IceDeep, $"{_app.Brain.CpuSlope:+0.0;-0.0} °C/min", s.CpuLoad / 100f);
    }

    private static void CardLabel(Graphics g, RectangleF r, string label, Color accent)
    {
        using (var p = Theme.Slant(new RectangleF(r.X, r.Y + 13, 6, 15), 3)) using (var b = new SolidBrush(accent)) g.FillPath(b, p);
        using var f = Theme.F(8.5f, FontStyle.Bold | FontStyle.Italic);
        using var tb = new SolidBrush(Theme.Text);
        g.DrawText(label.ToUpperInvariant(), f, tb, r.X + 12, r.Y + 11);
    }

    private void GaugeCard(Graphics g, RectangleF r, string label, int temp, string sub, Color accent)
    {
        Theme.Card(g, r);
        CardLabel(g, r, label, accent);

        var ring = new RectangleF(r.Right - 62, r.Y + 38, 48, 48);
        using (var bgp = new Pen(Theme.PanelHi, 7) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawArc(bgp, ring, 135, 270);
        if (temp > 0)
        {
            float sweep = Math.Max(2, 270 * Math.Clamp((temp - 30) / 70f, 0, 1));
            using var fp = new Pen(Theme.TempColor(temp), 7) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawArc(fp, ring, 135, sweep);
        }

        using var vf = Theme.F(26, FontStyle.Bold | FontStyle.Italic);
        using var vb = new SolidBrush(temp > 0 ? Theme.TempColor(temp) : Theme.Muted);
        g.DrawText(temp > 0 ? $"{temp}°" : "--", vf, vb, r.X + 6, r.Y + 36);
        using var sf = Theme.F(7.5f, FontStyle.Bold);
        using var mb = new SolidBrush(Theme.Muted);
        g.DrawText(sub, sf, mb, r.X + 12, r.Y + 92);
    }

    private void ValueCard(Graphics g, RectangleF r, string label, string value, Color c, string foot, float bar)
    {
        Theme.Card(g, r);
        CardLabel(g, r, label, c);
        using var vf = Theme.F(24, FontStyle.Bold | FontStyle.Italic);
        using var vb = new SolidBrush(c);
        g.DrawText(value, vf, vb, r.X + 7, r.Y + 34);

        if (bar >= 0)
        {
            int segs = 12;
            float sw = (r.Width - 28 - (segs - 1) * 3) / segs;
            int lit = (int)Math.Round(Math.Clamp(bar, 0, 1) * segs);
            for (int i = 0; i < segs; i++)
            {
                var seg = new RectangleF(r.X + 14 + i * (sw + 3), r.Y + 80, sw, 6);
                using var p = Theme.Slant(seg, 2);
                using var b = new SolidBrush(i < lit ? c : Theme.PanelHi);
                g.FillPath(b, p);
            }
        }
        using var sf = Theme.F(7.5f, FontStyle.Bold);
        using var mb = new SolidBrush(Theme.Muted);
        g.DrawText(foot, sf, mb, r.X + 12, r.Y + 92);
    }

    // ---- history chart --------------------------------------------------------------
    private void DrawChart(Graphics g)
    {
        var r = new RectangleF(312, 192, 620, 140);
        Theme.Card(g, r);
        Tip(Theme.Header(g, Strings.T("ui.history").ToUpperInvariant(), r.X + 12, r.Y + 12), "tip.history");

        using var lf = Theme.F(7.5f, FontStyle.Bold | FontStyle.Italic);
        using var mb = new SolidBrush(Theme.Muted);
        float lx = r.Right - 190;
        foreach (var (name, c) in new[] { ("CPU", Theme.Ice), ("GPU", Theme.Gpu), ("RPM", Theme.Sky) })
        {
            using var b = new SolidBrush(c);
            using var p = Theme.Slant(new RectangleF(lx, r.Y + 17, 14, 7), 3);
            g.FillPath(b, p);
            g.DrawText(name, lf, mb, lx + 17, r.Y + 13);
            lx += 60;
        }

        var plot = new RectangleF(r.X + 40, r.Y + 44, r.Width - 54, r.Height - 60);
        using var grid = new Pen(Theme.Line, 1);
        using var axf = Theme.F(7f, FontStyle.Italic);
        for (int t = 40; t <= 100; t += 20)
        {
            float y = plot.Bottom - (t - 30) / 70f * plot.Height;
            g.DrawLine(grid, plot.X, y, plot.Right, y);
            g.DrawText($"{t}°", axf, mb, r.X + 12, y - 7);
        }

        var p0 = _app.Brain.Profile;
        float YT(double t) => plot.Bottom - (float)Math.Clamp((t - 30) / 70.0, 0, 1) * plot.Height;
        using (var tp = new Pen(Theme.Yellow, 1.5f) { DashStyle = DashStyle.Dash })
            g.DrawLine(tp, plot.X, YT(p0.CpuTarget), plot.Right, YT(p0.CpuTarget));
        using (var tf = Theme.F(6.75f, FontStyle.Bold | FontStyle.Italic))
        using (var tb = new SolidBrush(Theme.Warn))
            g.DrawText(Strings.Spanish ? "OBJETIVO" : "TARGET", tf, tb, plot.X + 4, YT(p0.CpuTarget) - 13);

        var hist = _app.History();
        if (hist.Length < 2) return;
        int n = AppController.HistoryLength;
        float X(int i) => plot.Right - (hist.Length - 1 - i) * plot.Width / (n - 1);

        var state = g.Save();
        g.SetClip(new RectangleF(plot.X, plot.Y - 4, plot.Width + 2, plot.Height + 6));
        var rpm = new List<PointF> { new(X(0), plot.Bottom) };
        for (int i = 0; i < hist.Length; i++)
            rpm.Add(new PointF(X(i), plot.Bottom - Math.Clamp(Math.Max(hist[i].CpuFanRpm, hist[i].GpuFanRpm) / 7000f, 0, 1) * plot.Height));
        rpm.Add(new PointF(X(hist.Length - 1), plot.Bottom));
        using (var ab = new SolidBrush(Theme.Alpha(Theme.Sky, 150))) g.FillPolygon(ab, rpm.ToArray());

        var gpu = hist.Select((h, i) => new PointF(X(i), YT(h.GpuTemp))).ToArray();
        var cpu = hist.Select((h, i) => new PointF(X(i), YT(h.CpuTemp))).ToArray();
        AreaLine(g, gpu, plot, Theme.Gpu);
        AreaLine(g, cpu, plot, Theme.Ice);
        g.Restore(state);

        foreach (var (pts, c) in new[] { (gpu, Theme.Gpu), (cpu, Theme.Ice) })
        {
            var last = pts[^1];
            using var ring = new SolidBrush(Color.White);
            g.FillEllipse(ring, last.X - 5, last.Y - 5, 10, 10);
            using var dot = new SolidBrush(c);
            g.FillEllipse(dot, last.X - 3, last.Y - 3, 6, 6);
        }
    }

    private static void AreaLine(Graphics g, PointF[] pts, RectangleF plot, Color c)
    {
        if (pts.Length < 2) return;
        using var area = new GraphicsPath();
        area.AddLine(pts[0].X, plot.Bottom, pts[0].X, pts[0].Y);
        area.AddCurve(pts, 0.35f);
        area.AddLine(pts[^1].X, pts[^1].Y, pts[^1].X, plot.Bottom);
        area.CloseFigure();
        using (var fill = new LinearGradientBrush(new RectangleF(plot.X, plot.Y - 1, plot.Width, plot.Height + 2), Theme.Alpha(c, 55), Theme.Alpha(c, 0), 90f))
            g.FillPath(fill, area);
        using var pen = new Pen(c, 2.2f) { LineJoin = LineJoin.Round };
        g.DrawCurve(pen, pts, 0.35f);
    }

    // ---- laptop mode (firmware profile) -----------------------------------------------
    private void DrawPerfModes(Graphics g)
    {
        var r = new RectangleF(312, 344, 620, 46);
        Theme.Card(g, r);
        Tip(Theme.Header(g, Strings.T("ui.perf").ToUpperInvariant(), r.X + 12, r.Y + 13), "tip.perf");

        var modes = _app.PerfModes;
        var current = _app.PerfMode;
        int sel = current is { } c ? IndexOf(modes, c) : -1;
        Segmented(g, new RectangleF(r.X + 188, r.Y + 8, r.Width - 200, 30),
            modes.Select(Strings.PerfName).ToArray(), sel,
            i => { _app.SetPerfMode(modes[i]); Invalidate(); },
            tips: modes.Select(m => "tip.perf." + m.ToString().ToLowerInvariant()).ToArray(),
            selected2: current == PerfMode.Turbo ? Theme.Hot : current == PerfMode.Eco ? Color.FromArgb(34, 180, 120) : null);
    }

    private static int IndexOf(IReadOnlyList<PerfMode> list, PerfMode m)
    {
        for (int i = 0; i < list.Count; i++) if (list[i] == m) return i;
        return -1;
    }

    // ---- controls -------------------------------------------------------------------
    private void DrawControls(Graphics g)
    {
        var r = new RectangleF(312, 402, 304, 242);
        Theme.Card(g, r);

        Tip(Theme.Header(g, Strings.T("ui.control").ToUpperInvariant(), r.X + 12, r.Y + 12), "tip.control");
        Segmented(g, new RectangleF(r.X + 12, r.Y + 38, r.Width - 24, 30),
            new[] { "ui.ctl.chan", "ui.ctl.auto", "ui.ctl.max", "ui.ctl.manual" }.Select(k => Strings.T(k)).ToArray(),
            (int)_app.Settings.Control, i => { _app.SetControl((ControlMode)i); Invalidate(); },
            tips: new[] { "tip.ctl.chan", "tip.ctl.auto", "tip.ctl.max", "tip.ctl.manual" });

        Tip(Theme.Header(g, Strings.T("ui.personality").ToUpperInvariant(), r.X + 12, r.Y + 80), "tip.personality");
        Segmented(g, new RectangleF(r.X + 12, r.Y + 106, r.Width - 24, 30),
            new[] { "ui.p.silent", "ui.p.balanced", "ui.p.chill" }.Select(k => Strings.T(k)).ToArray(),
            (int)_app.Settings.Personality, i => { _app.SetPersonality((Personality)i); Invalidate(); },
            tips: new[] { "tip.p.silent", "tip.p.balanced", "tip.p.chill" });

        if (_app.Settings.Control == ControlMode.Manual)
        {
            Slider(g, new RectangleF(r.X + 14, r.Y + 148, r.Width - 28, 40), "CPU", _app.Settings.ManualCpu, Theme.Ice,
                v => _app.SetManual(v, _app.Settings.ManualGpu));
            Slider(g, new RectangleF(r.X + 14, r.Y + 192, r.Width - 28, 40), "GPU", _app.Settings.ManualGpu, Theme.Gpu,
                v => _app.SetManual(_app.Settings.ManualCpu, v));
            return;
        }

        var p = _app.Brain.Profile;
        float tw = (r.Width - 24 - 16) / 3f, ty = r.Y + 148;
        var t1 = new RectangleF(r.X + 12, ty, tw, 46);
        var t2 = new RectangleF(r.X + 20 + tw, ty, tw, 46);
        var t3 = new RectangleF(r.X + 28 + 2 * tw, ty, tw, 46);
        Tile(g, t1, Strings.Spanish ? "OBJETIVO" : "TARGET", $"{p.CpuTarget}°/{p.GpuTarget}°", Theme.Ice);
        Tile(g, t2, Strings.Spanish ? "MÁX. A" : "MAX AT", $"{p.CpuLimit}°/{p.GpuLimit}°", Theme.Hot);
        Tile(g, t3, Strings.Spanish ? "MÍNIMO" : "FLOOR", $"{p.Floor}%", Theme.Gpu);
        Tip(t1, "tip.target");
        Tip(t2, "tip.maxat");
        Tip(t3, "tip.floor");

        // what she has learned so far, as plain numbers
        var m = _app.Brain.Memory;
        float sx = r.X + 14, sy = r.Y + 204;
        float s0 = sx;
        sx = Stat(g, sx, sy, Strings.Spanish ? "LECCIONES" : "LESSONS", m.Lessons.ToString());
        Tip(new RectangleF(s0, sy, sx - s0 - 10, 30), "tip.lessons");
        s0 = sx;
        sx = Stat(g, sx, sy, Strings.Spanish ? "HORAS" : "HOURS", m.HoursObserved.ToString("0.0"));
        Tip(new RectangleF(s0, sy, sx - s0 - 10, 30), "tip.hours");
        s0 = sx;
        sx = Stat(g, sx, sy, Strings.Spanish ? "PICO CPU/GPU" : "PEAK CPU/GPU", $"{m.MaxCpuSeen}°/{m.MaxGpuSeen}°");
        Tip(new RectangleF(s0, sy, sx - s0 - 10, 30), "tip.peak");
    }

    private static float Stat(Graphics g, float x, float y, string label, string value)
    {
        using var lf = Theme.F(6.5f, FontStyle.Bold | FontStyle.Italic);
        using var mb = new SolidBrush(Theme.Muted);
        using var vf = Theme.F(9.5f, FontStyle.Bold | FontStyle.Italic);
        using var vb = new SolidBrush(Theme.Text);
        g.DrawText(label, lf, mb, x, y);
        g.DrawText(value, vf, vb, x, y + 13);
        return x + Math.Max(g.MeasureText(label, lf).Width, g.MeasureText(value, vf).Width) + 18;
    }

    private static void Tile(Graphics g, RectangleF r, string label, string value, Color c)
    {
        using (var p = Theme.Round(r, 6))
        using (var b = new SolidBrush(Theme.PanelHi))
            g.FillPath(b, p);
        using (var p = Theme.Slant(new RectangleF(r.X, r.Y + 7, 4, 12), 2)) using (var b = new SolidBrush(c)) g.FillPath(b, p);
        using var lf = Theme.F(6.75f, FontStyle.Bold | FontStyle.Italic);
        using var mb = new SolidBrush(Theme.Muted);
        g.DrawText(label, lf, mb, r.X + 8, r.Y + 6);
        using var vf = Theme.F(11.5f, FontStyle.Bold | FontStyle.Italic);
        using var vb = new SolidBrush(c);
        g.DrawText(value, vf, vb, r.X + 6, r.Y + 20);
    }

    /// <summary>Row of slanted buttons; the selected one is solid blue.</summary>
    private void Segmented(Graphics g, RectangleF r, string[] items, int selected, Action<int> pick,
        Color? selected2 = null, string[]? tips = null)
    {
        using var f = Theme.F(8.25f, FontStyle.Bold | FontStyle.Italic);
        var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        var widths = items.Select(t => g.MeasureText(t, f).Width + 18).ToArray();
        float gap = 4, k = (r.Width - gap * (items.Length - 1)) / widths.Sum(), x = r.X;
        for (int i = 0; i < items.Length; i++)
        {
            float w = widths[i] * k;
            var cell = new RectangleF(x, r.Y, w, r.Height);
            x += w + gap;
            bool sel = i == selected, hover = cell.Contains(_mouse);

            using (var shadow = Theme.Slant(new RectangleF(cell.X + 1, cell.Y + 2, cell.Width, cell.Height), 8))
            using (var sb = new SolidBrush(Color.FromArgb(sel ? 50 : 16, 20, 80, 160)))
                g.FillPath(sb, shadow);
            using var p = Theme.Slant(cell, 8);
            if (sel)
            {
                var top = selected2 ?? Theme.Ice;
                using var b = new LinearGradientBrush(cell, top, selected2 is { } sc ? Theme.Lerp(sc, Color.Black, 0.18f) : Theme.IceDeep, 90f);
                g.FillPath(b, p);
            }
            else
            {
                using var b = new SolidBrush(hover ? Theme.PanelHi : Color.White);
                g.FillPath(b, p);
                using var pen = new Pen(Theme.Line, 1);
                g.DrawPath(pen, p);
            }
            using var tb = new SolidBrush(sel ? Color.White : Theme.Text);
            g.DrawText(items[i], f, tb, cell, fmt);
            int idx = i;
            _hits.Add((cell, () => pick(idx)));
            if (tips != null && i < tips.Length) Tip(cell, tips[i]);
        }
    }

    private void Slider(Graphics g, RectangleF r, string label, int value, Color c, Action<int> set)
    {
        using var lf = Theme.F(8.25f, FontStyle.Bold | FontStyle.Italic);
        using var tb = new SolidBrush(Theme.Text);
        using var vb = new SolidBrush(c);
        g.DrawText(label, lf, tb, r.X, r.Y);
        g.DrawText($"{value}%", lf, vb, r.Right - 36, r.Y);
        var track = new RectangleF(r.X, r.Y + 24, r.Width, 6);
        using (var p = Theme.Round(track, 3)) using (var b = new SolidBrush(Theme.PanelHi)) g.FillPath(b, p);
        var fill = new RectangleF(track.X, track.Y, Math.Max(6, track.Width * value / 100f), track.Height);
        using (var p = Theme.Round(fill, 3)) using (var b = new SolidBrush(c)) g.FillPath(b, p);
        Theme.Shadow(g, new RectangleF(fill.Right - 8, track.Y - 5, 16, 16), 8, 20);
        using (var b = new SolidBrush(Color.White)) g.FillEllipse(b, fill.Right - 8, track.Y - 5, 16, 16);
        using (var pen = new Pen(c, 2)) g.DrawEllipse(pen, fill.Right - 8, track.Y - 5, 16, 16);
        var hit = new RectangleF(track.X - 6, track.Y - 10, track.Width + 12, 26);
        _sliders.Add((hit, fx =>
        {
            set((int)Math.Round(Math.Clamp((fx - track.X) / track.Width, 0, 1) * 100 / 5) * 5);
            Invalidate();
        }));
    }

    // ---- learned curve --------------------------------------------------------------
    private void DrawCurve(Graphics g)
    {
        var r = new RectangleF(628, 402, 304, 110);
        Theme.Card(g, r);
        Tip(Theme.Header(g, Strings.T("ui.curve").ToUpperInvariant(), r.X + 12, r.Y + 12), "tip.curve");

        var plot = new RectangleF(r.X + 16, r.Y + 44, r.Width - 32, r.Height - 64);
        using var grid = new Pen(Theme.Line, 1);
        for (int i = 0; i <= 2; i++) g.DrawLine(grid, plot.X, plot.Y + i * plot.Height / 2, plot.Right, plot.Y + i * plot.Height / 2);
        using var axf = Theme.F(6.75f, FontStyle.Italic);
        using var mb = new SolidBrush(Theme.Muted);
        g.DrawText("40°", axf, mb, plot.X - 4, plot.Bottom + 3);
        g.DrawText("95°", axf, mb, plot.Right - 18, plot.Bottom + 3);

        var s = _app.Latest;
        if (s.CpuTemp > 0)
        {
            float x = plot.X + Math.Clamp((s.CpuTemp - 40) / 55f, 0, 1) * plot.Width;
            using var band = new SolidBrush(Theme.Alpha(Theme.Yellow, 80));
            using var p = Theme.Slant(new RectangleF(x - 6, plot.Y, 12, plot.Height), 3);
            g.FillPath(band, p);
        }
        foreach (var (fan, c) in new[] { ("gpu", Theme.Gpu), ("cpu", Theme.Ice) })
        {
            var v = _app.CurveSnapshot(fan);
            var pts = v.Select((y, i) => new PointF(plot.X + i * plot.Width / (v.Length - 1), plot.Bottom - (float)y / 100f * plot.Height)).ToArray();
            AreaLine(g, pts, plot, c);
            using var b = new SolidBrush(c);
            using var wb = new SolidBrush(Color.White);
            foreach (var pt in pts) { g.FillEllipse(b, pt.X - 3, pt.Y - 3, 6, 6); g.FillEllipse(wb, pt.X - 1.3f, pt.Y - 1.3f, 2.6f, 2.6f); }
        }
    }

    // ---- settings -------------------------------------------------------------------
    private void DrawToggles(Graphics g)
    {
        var r = new RectangleF(628, 524, 304, 120);
        Theme.Card(g, r);
        var st = _app.Settings;
        float c1 = r.X + 14, c2 = r.X + 158, cw = 136;
        Toggle(g, new RectangleF(c1, r.Y + 5, cw, 28), Strings.T("ui.strip"), st.ShowStrip, () => { st.ShowStrip = !st.ShowStrip; Changed(); });
        Toggle(g, new RectangleF(c2, r.Y + 5, cw, 28), Strings.T("ui.trayTemps"), st.ShowTrayTemps, () => { st.ShowTrayTemps = !st.ShowTrayTemps; Changed(); });
        Toggle(g, new RectangleF(c1, r.Y + 32, cw, 28), Strings.T("ui.bubbles"), st.ChatBubbles, () => { st.ChatBubbles = !st.ChatBubbles; Changed(); });
        Toggle(g, new RectangleF(c1, r.Y + 59, cw * 2, 28), Strings.T("ui.nitroKey"), st.NitroKeyOpensChan, () => { st.NitroKeyOpensChan = !st.NitroKeyOpensChan; Changed(); });
        Tip(new RectangleF(c1, r.Y + 59, cw * 2, 28), "tip.nitroKey");
        Tip(new RectangleF(c1, r.Y + 5, cw, 28), "tip.strip");
        Tip(new RectangleF(c2, r.Y + 32, cw, 28), "tip.startup");
        Tip(new RectangleF(c2, r.Y + 90, cw - 4, 24), "tip.reset");
        Toggle(g, new RectangleF(c2, r.Y + 32, cw, 28), Strings.T("ui.startup"), _startup, () =>
        {
            // the switch shows what is really registered, even after a half-done change (#17)
            if (!StartupTask.Set(!_startup)) _app.Say("d.startupPartial");
            _startup = StartupTask.IsEnabled();
            Invalidate();
        });
        SlantButton(g, new RectangleF(c1, r.Y + 90, cw - 4, 24), Strings.T("ui.language"), () =>
        {
            st.Language = Strings.Spanish ? "en" : "es";
            Strings.Init(st.Language);
            Changed();
        });
        SlantButton(g, new RectangleF(c2, r.Y + 90, cw - 4, 24), Strings.T("ui.resetBrain"), () =>
        {
            if (MessageBox.Show(this, Strings.T("ui.resetAsk"), "Cooling-chan", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
            {
                _app.ResetBrain();
                Invalidate();
            }
        });
    }

    private void Changed()
    {
        _app.SaveAll();
        SettingsChanged?.Invoke();
        Invalidate();
    }

    private void Toggle(Graphics g, RectangleF r, string text, bool on, Action click)
    {
        var sw = new RectangleF(r.X, r.Y + (r.Height - 17) / 2, 32, 17);
        using (var p = Theme.Round(sw, 8.5f))
        using (var b = new SolidBrush(on ? Theme.Ice : Theme.Line))
            g.FillPath(b, p);
        using (var b = new SolidBrush(Color.White))
            g.FillEllipse(b, on ? sw.Right - 15 : sw.X + 2, sw.Y + 2, 13, 13);
        using var f = Theme.F(7.75f, FontStyle.Bold);
        using var tb = new SolidBrush(r.Contains(_mouse) ? Theme.Ice : Theme.Text);
        g.DrawText(text, f, tb, new RectangleF(r.X + 38, r.Y, r.Width - 38, r.Height),
            new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisWord });
        _hits.Add((r, click));
    }

    private void SlantButton(Graphics g, RectangleF r, string text, Action click)
    {
        bool hover = r.Contains(_mouse);
        using (var p = Theme.Slant(r, 7))
        {
            using var b = new SolidBrush(hover ? Theme.Ice : Color.White);
            g.FillPath(b, p);
            using var pen = new Pen(Theme.Ice, 1.2f);
            g.DrawPath(pen, p);
        }
        using var f = Theme.F(7.75f, FontStyle.Bold | FontStyle.Italic);
        using var tb = new SolidBrush(hover ? Color.White : Theme.Ice);
        g.DrawText(text, f, tb, r, new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap });
        _hits.Add((r, click));
    }

    // ---- input ----------------------------------------------------------------------
    private PointF Logical(Point p) => new(p.X / Dpi, p.Y / Dpi);

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        HideTip();
        if (e.Button != MouseButtons.Left) return;
        var p = Logical(e.Location);
        foreach (var (rect, drag) in _sliders)
            if (rect.Contains(p)) { _activeSlider = drag; drag(p.X); return; }
        foreach (var (rect, click) in _hits.ToArray())
            if (rect.Contains(p)) { click(); return; }

        if (p.Y < TitleH)
        {
            ReleaseCapture();
            SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero); // drag window by its title area
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = Logical(e.Location);
        if (_activeSlider != null) { _activeSlider(p.X); return; }

        // repaint only when the hovered control changes, not on every mouse move
        var before = HoveredRect(_mouse);
        var after = HoveredRect(p);
        _mouse = p;

        string? tip = null;
        for (int i = _tips.Count - 1; i >= 0; i--) // later = more specific (an option inside a row)
            if (_tips[i].Rect.Contains(p)) { tip = _tips[i].Key; break; }
        if (tip != _tipHover)
        {
            HideTip();
            _tipHover = tip;
            if (tip != null) _tipTimer.Start();
        }
        Cursor = after != null ? Cursors.Hand : Cursors.Default;
        if (before != after)
        {
            if (before is { } b0) Invalidate(Rectangle.Round(Scaled(RectangleF.Inflate(b0, 4, 4))));
            if (after is { } a0) Invalidate(Rectangle.Round(Scaled(RectangleF.Inflate(a0, 4, 4))));
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        HideTip();
        _mouse = new PointF(-1, -1);
        Invalidate();
    }

    private RectangleF? HoveredRect(PointF p)
    {
        foreach (var h in _hits) if (h.Rect.Contains(p)) return h.Rect;
        foreach (var s in _sliders) if (s.Rect.Contains(p)) return s.Rect;
        return null;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_activeSlider != null) { _activeSlider = null; _app.SaveAll(); }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _anim.Dispose(); _tipTimer.Dispose(); }
        base.Dispose(disposing);
    }
}
