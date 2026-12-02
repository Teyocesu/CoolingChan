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
    // ---- motion ------------------------------------------------------------------------
    // One frame clock drives everything; each frame only the areas that move are repainted.
    private readonly FrameClock _clock = new();
    private static readonly RectangleF CardsArea = new(306, 58, 632, 128);
    private static readonly RectangleF ChatArea = new(17, 400, 279, 243);
    private float _portraitAcc;
    private Bitmap? _showcaseBg;
    private (Color Glow, float Dpi) _showcaseKey;
    private Mood _shownMood = Mood.Happy, _prevMood = Mood.Happy;
    private float _moodFade = 1;
    private readonly Spring _hop = new(0, stiffness: 300, damping: 14);
    // critically damped: numbers glide to the new value without wobbling, settled in ~0.6 s
    private readonly Spring _cpuT = new(0, 140, 24), _gpuT = new(0, 140, 24), _fanV = new(0, 140, 24), _loadV = new(0, 140, 24);
    private float _valuesAcc, _chatAcc;
    private (float, float, float, float) _shownValues;
    private Bitmap? _backdrop;
    private float _backdropDpi;
    private bool _valuesReady;
    private readonly Dictionary<string, (Spring X, Spring W, RectangleF Row)> _seg = new();
    private readonly Dictionary<RectangleF, float> _hoverAmt = new();
    private readonly Dictionary<string, Spring> _knobs = new();
    private float _tipFade;
    private readonly Dictionary<Decision, ChatAnim> _chat = new(ReferenceEqualityComparer.Instance);
    private readonly List<RectangleF> _dirty = new();
    private bool _collect = true;
    private Graphics? _paintG;

    /// <summary>Per-message animation: slide into place, "typing…" dots, then letters.</summary>
    private sealed class ChatAnim
    {
        public float Age;
        public bool Animate;
        public readonly Spring Y = new(0, stiffness: 170, damping: 19);
        public List<string>? Lines;
        public int Length;
        public SizeF? Size; // measured once, not every frame
    }

    private const float ChatAppear = 0.28f, ChatDots = 0.6f, ChatGrow = 0.2f;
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
        _app.Updated += _ =>
        {
            if (!Visible || WindowState == FormWindowState.Minimized) return;
            SetValueTargets();
            Invalidate();
            _clock.Wake();
        };
        _app.Decided += _ =>
        {
            if (!Visible) return;
            _hop.Impulse(-170); // she hops a little when she speaks
            Invalidate();
            _clock.Wake();
        };
        _clock.Frame += OnFrame;
        _tipTimer.Tick += (_, _) =>
        {
            _tipTimer.Stop();
            _tipShown = _tipHover;
            _tipAt = _mouse;
            _tipFade = 0;
            Invalidate();
            _clock.Wake();
        };
        VisibleChanged += (_, _) => { if (Visible) { SetValueTargets(); _clock.Wake(); } else _clock.Stop(); };
        Resize += (_, _) => { if (WindowState == FormWindowState.Minimized) _clock.Stop(); else if (Visible) _clock.Wake(); };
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

    /// <summary>
    /// One frame: advance every animation, collect the areas that moved, repaint only those.
    /// The portrait breathes at ~30 fps; everything else runs at the full frame rate while it
    /// is moving and stops costing anything once it settles.
    /// </summary>
    private bool OnFrame(float dt)
    {
        if (!Visible || WindowState == FormWindowState.Minimized) return false;
        _t += dt;
        var now = DateTime.Now;
        if (now >= _nextBlink)
        {
            double ms = (now - _nextBlink).TotalMilliseconds;
            _blink = ms < 170 ? (float)Math.Sin(ms / 170 * Math.PI) : 0;
            if (ms >= 170) _nextBlink = now.AddSeconds(2.5 + Random.Shared.NextDouble() * 3);
        }

        _dirty.Clear();
        _cpuT.Step(dt); _gpuT.Step(dt); _fanV.Step(dt); _loadV.Step(dt);
        // repaint the cards only when a visible digit, ring or bar actually moves (≥ 30 fps cap)
        var shownKey = (MathF.Round(_cpuT.Value * 4), MathF.Round(_gpuT.Value * 4), MathF.Round(_fanV.Value * 200), MathF.Round(_loadV.Value * 200));
        _valuesAcc += dt;
        if (shownKey != _shownValues && _valuesAcc >= 1 / 30f) { _valuesAcc = 0; _shownValues = shownKey; _dirty.Add(CardsArea); }
        // the arrival pops at full frame rate; typing and sliding look the same at ~30 fps
        _chatAcc += dt;
        if (StepChat(dt) && (ChatArriving() || _chatAcc >= 0.03f)) { _chatAcc = 0; _dirty.Add(ChatArea); }

        foreach (var (x, w, row) in _seg.Values)
            if (x.Step(dt) | w.Step(dt)) _dirty.Add(RectangleF.Inflate(row, 4, 4));
        bool knobs = false;
        foreach (var k in _knobs.Values) knobs |= k.Step(dt);
        if (knobs) _dirty.Add(new RectangleF(628, 524, 304, 120));

        foreach (var r in _hoverAmt.Keys.ToList())
        {
            float target = r.Contains(_mouse) ? 1 : 0, v = _hoverAmt[r];
            if (v == target) continue;
            _hoverAmt[r] = target > v ? MathF.Min(target, v + dt * 9) : MathF.Max(target, v - dt * 6);
            _dirty.Add(RectangleF.Inflate(r, 3, 3));
        }
        if (_tipShown != null && _tipFade < 1)
        {
            _tipFade = MathF.Min(1, _tipFade + dt * 7);
            _dirty.Add(_tipRect.IsEmpty ? new RectangleF(0, 0, W, H) : _tipRect);
        }

        bool portraitBusy = _hop.Step(dt);
        if (_moodFade < 1) { _moodFade = MathF.Min(1, _moodFade + dt * 3.2f); portraitBusy = true; }
        _portraitAcc += dt;
        if (portraitBusy || _portraitAcc >= 0.03f) { _portraitAcc = 0; _dirty.Add(Portrait); } // ~32 fps on the 15.6 ms timer

        foreach (var r in _dirty) Invalidate(Rectangle.Round(Scaled(r)));
        return true; // the portrait keeps breathing while the window is shown
    }

    /// <summary>Advances the chat: slides, "typing…" dots and letters. True while anything moves.</summary>
    private bool StepChat(float dt)
    {
        bool moving = false;
        foreach (var a in _chat.Values)
        {
            moving |= a.Y.Step(dt);
            if (!a.Animate) continue;
            a.Age += dt;
            float typedAt = ChatDots + ChatGrow * 0.6f + (a.Lines == null ? 99 : a.Length / TypeText.Speed);
            if (a.Age < typedAt + 0.1f) moving = true;
            else a.Animate = false; // finished: from now on it is drawn as a plain message
        }
        return moving;
    }

    private bool ChatArriving() => _chat.Values.Any(a => a.Animate && a.Age < ChatDots + ChatGrow);

    /// <summary>New sensor values become targets the numbers glide toward.</summary>
    private void SetValueTargets()
    {
        var s = _app.Latest;
        bool stale = _app.TelemetryStale || s.Time == default;
        var cmd = _app.Current;
        float fan = !_app.FanStateKnown ? 0 : cmd.Mode switch { FanMode.Max => 1, FanMode.Custom => Math.Max(cmd.CpuPercent, cmd.GpuPercent) / 100f, _ => 0 };
        float cpu = stale ? 0 : s.CpuTemp, gpu = stale ? 0 : s.GpuTemp, load = stale ? 0 : s.CpuLoad / 100f;
        if (!_valuesReady && !stale)
        {
            _cpuT.Snap(cpu); _gpuT.Snap(gpu); _fanV.Snap(fan); _loadV.Snap(load);
            _valuesReady = true;
            return;
        }
        // small jitter (±1 °C, a few %) just changes; only visible jumps glide
        Glide(_cpuT, cpu, 2); Glide(_gpuT, gpu, 2); Glide(_fanV, fan, 0.03f); Glide(_loadV, load, 0.03f);
        if (stale) { _cpuT.Snap(0); _gpuT.Snap(0); } // "no data" shows at once, no fake glide
    }

    private static void Glide(Spring s, float target, float minJump)
    {
        if (MathF.Abs(target - s.Value) < minJump && s.Settled) s.Snap(target);
        else s.Target = target;
    }

    /// <summary>Fade amount (0..1) of the hover highlight for a control.</summary>
    private float Hover(RectangleF r)
    {
        if (!_hoverAmt.TryGetValue(r, out float v))
        {
            if (_hoverAmt.Count > 120) _hoverAmt.Clear();
            _hoverAmt[r] = v = r.Contains(_mouse) ? 1 : 0;
        }
        return v;
    }

    private void Hit(RectangleF r, Action click) { if (_collect) _hits.Add((r, click)); }

    // Windows merges pending areas into one bounding box, but the real clip is the exact region:
    // ask the region, so a frame touching the portrait and the cards doesn't repaint the chart
    private bool Need(RectangleF r) => _paintG?.IsVisible(RectangleF.Inflate(r, -0.5f, -0.5f)) ?? true;

    private RectangleF Scaled(RectangleF r) => new(r.X * Dpi, r.Y * Dpi, r.Width * Dpi, r.Height * Dpi);

    private Mood CurrentMood => _app.Settings.Control == ControlMode.CoolingChan ? _app.Brain.Mood : Mood.Happy;

    // =================================================================================
    protected override void OnPaint(PaintEventArgs e)
    {
        _paintG = e.Graphics;
        try { PaintFrame(e); }
        finally { _paintG = null; } // never keep a Graphics that is about to be disposed
    }

    private void PaintFrame(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.Smooth(g);
        g.ScaleTransform(Dpi, Dpi);
        var mood = CurrentMood;
        var c = e.ClipRectangle;

        // animation frames that only touch the portrait take the cheap path
        bool onlyPortrait = !Need(new RectangleF(0, 0, W, 64)) && !Need(new RectangleF(16, 334, 280, 326))
            && !Need(new RectangleF(298, 52, 642, 608));
        if (onlyPortrait)
        {
            DrawShowcase(g, mood);
            DrawTooltip(g);
            return;
        }

        // hit areas and descriptions are only rebuilt by full repaints; partial frames reuse them
        _collect = c.Contains(ClientRectangle);
        if (_collect)
        {
            _hits.Clear();
            _sliders.Clear();
            _tips.Clear();
        }
        var s = _app.Latest;

        DrawBackdrop(g);
        if (Need(new RectangleF(0, 0, W, TitleH))) DrawTitleBar(g);
        if (Need(new RectangleF(16, 64, 280, 580))) DrawChanCard(g, mood);
        if (Need(CardsArea)) DrawCards(g, s);
        if (Need(new RectangleF(306, 186, 632, 152))) DrawChart(g);
        if (Need(new RectangleF(306, 338, 632, 58))) DrawPerfModes(g);
        if (Need(new RectangleF(306, 396, 316, 254))) DrawControls(g);
        if (Need(new RectangleF(622, 396, 316, 122))) DrawCurve(g);
        if (Need(new RectangleF(622, 518, 316, 132))) DrawToggles(g);
        DrawTooltip(g);
    }

    private void Tip(RectangleF r, string key) { if (_collect) _tips.Add((r, key)); }

    /// <summary>The window background never changes: render it once per DPI and blit it.</summary>
    private void DrawBackdrop(Graphics g)
    {
        if (_backdrop == null || _backdropDpi != Dpi)
        {
            _backdrop?.Dispose();
            _backdrop = new Bitmap(Math.Max(1, ClientSize.Width), Math.Max(1, ClientSize.Height), System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using var bg = Graphics.FromImage(_backdrop);
            Theme.Smooth(bg);
            bg.ScaleTransform(Dpi, Dpi);
            Theme.Backdrop(bg, new RectangleF(0, 0, W, H));
            _backdropDpi = Dpi;
        }
        var st = g.Save();
        g.ResetTransform();
        g.DrawImageUnscaled(_backdrop, 0, 0);
        g.Restore(st);
    }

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
        _tipRect = RectangleF.Inflate(box, 8, 14);
        // fades in while rising a few pixels into place
        float a = Ease.OutCubic(_tipFade);
        box.Y += (1 - a) * 6;
        Theme.Shadow(g, box, 8, (int)(30 * a));
        using (var p = Theme.Round(box, 8))
        using (var b = new SolidBrush(Color.FromArgb((int)(246 * a), Theme.Text)))
            g.FillPath(b, p);
        using (var p = Theme.Slant(new RectangleF(box.X + 10, box.Y - 3, 22, 4), 2))
        using (var y = new SolidBrush(Color.FromArgb((int)(255 * a), Theme.Yellow)))
            g.FillPath(y, p);
        using var tb = new SolidBrush(Color.FromArgb((int)(255 * a), Color.White));
        g.DrawText(text, f, tb, new RectangleF(box.X + pad, box.Y + pad - 1, size.Width + 2, size.Height + 2));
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
            float hover = Hover(br);
            using (var p = Theme.Slant(br, 5))
            using (var b = new SolidBrush(Theme.Lerp(Theme.Warn, Theme.Lerp(Theme.Warn, Color.Black, 0.15f), hover)))
                g.FillPath(b, p);
            using var wb = new SolidBrush(Color.White);
            g.DrawText(btn, btnF, wb, br, new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center });
            Hit(br, () => { _app.CloseNitroSense(); Invalidate(); });
        }

        TitleButton(g, new RectangleF(W - 92, 10, 36, 30), false, () => WindowState = FormWindowState.Minimized);
        TitleButton(g, new RectangleF(W - 50, 10, 36, 30), true, Hide);
    }

    private void TitleButton(Graphics g, RectangleF r, bool close, Action click)
    {
        float hover = Hover(r);
        if (hover > 0.01f)
        {
            using var p = Theme.Round(r, 6);
            using var b = new SolidBrush(Color.FromArgb((int)(255 * hover), close ? Theme.Hot : Theme.PanelHi));
            g.FillPath(b, p);
        }
        using var pen = new Pen(close ? Theme.Lerp(Theme.Text, Color.White, hover) : Theme.Text, 1.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        float cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2;
        if (close) { g.DrawLine(pen, cx - 5, cy - 5, cx + 5, cy + 5); g.DrawLine(pen, cx + 5, cy - 5, cx - 5, cy + 5); }
        else g.DrawLine(pen, cx - 6, cy, cx + 6, cy);
        Hit(r, click);
    }

    // ---- Cooling-chan card ----------------------------------------------------------
    private void DrawChanCard(Graphics g, Mood mood)
    {
        var card = new RectangleF(16, 64, 280, 580);
        Theme.Card(g, card, 12);
        if (Need(Portrait)) DrawShowcase(g, mood);
        if (!_collect && !Need(new RectangleF(16, 334, 280, 66)) && !Need(ChatArea)) return;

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
        if (!_collect && !Need(ChatArea)) return; // the chat is the costly part: skip it unless it changes
        using var tf = Theme.F(7, FontStyle.Italic);
        using var mb = new SolidBrush(Theme.Muted);
        using (var sep = new Pen(Theme.Line, 1)) g.DrawLine(sep, 28, 411, card.Right - 12, 411);

        using var bf = Theme.F(8.25f);
        var msgs = _app.Log.Take(4).ToArray(); // newest first
        // remember each message's animation; only a message that just arrived plays it
        foreach (var d in msgs)
            if (!_chat.ContainsKey(d))
                _chat[d] = new ChatAnim { Animate = d == msgs[0] && (DateTime.Now - d.Time).TotalSeconds < 3 };
        if (_chat.Count > 24)
            foreach (var old in _chat.Keys.Where(k => !msgs.Contains(k)).ToList()) _chat.Remove(old);
        // fit as many recent messages as possible, then stack them top-down (oldest first)
        var placed = new List<(Decision D, RectangleF Bubble, string Text)>();
        float room = card.Bottom - 14 - 422, used = 0;
        foreach (var d in msgs)
        {
            string text = Dialogue.Text(d);
            var anim0 = _chat[d];
            var size = anim0.Size ??= g.MeasureText(text, bf, 176);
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
            // each message glides to its slot; a brand-new one rises from a little below
            var anim = _chat[placed[i].D];
            if (anim.Y.Value == 0 && anim.Y.Target == 0) anim.Y.Snap(anim.Animate ? yy + 22 : yy);
            anim.Y.Target = yy;
            placed[i] = (placed[i].D, new RectangleF(b0.X, anim.Y.Value, b0.Width, b0.Height), placed[i].Text);
            yy += b0.Height + 10;
        }
        placed.Reverse(); // index 0 = newest again
        var chatClip = g.Save();
        g.SetClip(new RectangleF(17, 412, 278, card.Bottom - 413));
        for (int i = placed.Count - 1; i >= 0; i--)
        {
            var (d, full, text) = placed[i];
            bool newest = i == 0;
            var anim = _chat[d];
            anim.Lines ??= TypeText.Wrap(g, text, bf, full.Width - 20, maxLines: 8);
            anim.Length = TypeText.Length(anim.Lines);
            float age = anim.Animate ? anim.Age : 99;

            // arrival: fade/scale in, show "typing…" in a small bubble, grow, then type the text
            float a = Ease.OutCubic(age / ChatAppear);
            float pop = Ease.Lerp(0.82f, 1f, Ease.OutBack(age / (ChatAppear + 0.08f), 2f));
            float grow = Ease.OutCubic((age - ChatDots) / ChatGrow);
            var small = new RectangleF(full.X, full.Bottom - 30, 54, 30);
            var bubble = new RectangleF(full.X, Ease.Lerp(small.Y, full.Y, grow),
                Ease.Lerp(small.Width, full.Width, grow), Ease.Lerp(small.Height, full.Height, grow));
            int shown = age >= 90 ? anim.Length : (int)((age - ChatDots - ChatGrow * 0.6f) * TypeText.Speed);
            bool typing = shown < anim.Length && age < 90;

            var st = g.Save();
            if (pop < 0.999f)
            {
                g.TranslateTransform(26, bubble.Bottom);
                g.ScaleTransform(pop, pop);
                g.TranslateTransform(-26, -bubble.Bottom);
            }
            var av = new RectangleF(26, bubble.Bottom - 30 + (typing ? MathF.Abs(MathF.Sin(_t * 14)) * -1.5f : 0), 30, 30);
            using (var ap = new GraphicsPath())
            {
                ap.AddEllipse(av);
                using var ab = new SolidBrush(Color.FromArgb((int)(255 * a), Theme.PanelHi));
                g.FillPath(ab, ap);
                var cs = g.Save();
                g.SetClip(ap, CombineMode.Intersect);
                ChanRenderer.Draw(g, new RectangleF(av.X - 5, av.Y - 3, av.Width + 10, av.Height + 10), d.Mood);
                g.Restore(cs);
                using var ring = new Pen(Color.FromArgb((int)(255 * a), newest ? Theme.Ice : Theme.Line), 1.5f);
                g.DrawEllipse(ring, av);
            }
            using (var p = Theme.Round(bubble, 10))
            {
                if (newest)
                {
                    using var b = new LinearGradientBrush(RectangleF.Inflate(bubble, 0, 1),
                        Color.FromArgb((int)(255 * a), Theme.Ice), Color.FromArgb((int)(255 * a), Theme.IceDeep), 90f);
                    g.FillPath(b, p);
                }
                else { using var b = new SolidBrush(Color.FromArgb((int)(255 * a), Theme.PanelHi)); g.FillPath(b, p); }
            }
            if (age < ChatDots + ChatGrow * 0.5f)
                TypeText.Dots(g, small.X + 27, small.Y + 15, age, newest ? Color.White : Theme.Muted, a * (1 - grow));
            else
            {
                using var textBrush = new SolidBrush(newest ? Color.White : Theme.Text);
                TypeText.Draw(g, anim.Lines, bf, textBrush, new RectangleF(full.X + 11, full.Y + 6, full.Width - 16, full.Height - 12),
                    shown, bf.GetHeight(g) * 1.0f);
            }
            g.Restore(st);
            if (!typing)
            {
                var ts = d.Time.ToString("HH:mm");
                g.DrawText(ts, tf, mb, Math.Min(full.Right + 4, card.Right - 32), full.Bottom - 13);
            }
        }
        g.Restore(chatClip);
    }

    /// <summary>The top of the character card: sky backdrop, halo, full-body pose.</summary>
    private void DrawShowcase(Graphics g, Mood mood)
    {
        if (mood != _shownMood)
        {
            // cross-fade to the new pose instead of switching abruptly
            _prevMood = _shownMood;
            _shownMood = mood;
            _moodFade = 0;
            _clock.Wake();
        }

        // the static backdrop (sky, light rays, glow, floor) is rendered once and reused, so
        // each animation frame only draws the halo and her body
        var area = new RectangleF(16.5f, 64.5f, 279, 268);
        var bg = ShowcaseBackground(MoodColor(mood), area);
        var dev = Scaled(area);
        var st = g.Save();
        g.ResetTransform();
        g.DrawImageUnscaled(bg, (int)MathF.Round(dev.X), (int)MathF.Round(dev.Y));
        g.Restore(st);

        st = g.Save();
        g.SetClip(area);
        // halo above her head, floating and following her little hops
        float hy = 71 + MathF.Sin(_t * 1.8f) * 2 + _hop.Value * 0.6f;
        float glowA = 60 + MathF.Sin(_t * 2.4f) * 20; // the halo's glow gently pulses
        using (var glowPen = new Pen(Theme.Alpha(Theme.Yellow, (int)glowA), 7f)) g.DrawEllipse(glowPen, 124, hy, 64, 14);
        using (var halo = new Pen(Theme.Yellow, 2.4f)) g.DrawEllipse(halo, 124, hy, 64, 14);

        var body = new RectangleF(36, 84, 240, 240);
        if (_moodFade < 1)
        {
            float f = Ease.InOutSine(_moodFade);
            ChanRenderer.DrawBody(g, body, _prevMood, _blink, _t, _hop.Value, 1 - f);
            ChanRenderer.DrawBody(g, body, mood, _blink, _t, _hop.Value, f);
        }
        else ChanRenderer.DrawBody(g, body, mood, _blink, _t, _hop.Value);
        g.Restore(st);
    }

    private Bitmap ShowcaseBackground(Color glow, RectangleF area)
    {
        if (_showcaseBg != null && _showcaseKey == (glow, Dpi)) return _showcaseBg;
        _showcaseBg?.Dispose();
        var dev = Scaled(area);
        var bmp = new Bitmap(Math.Max(1, (int)MathF.Ceiling(dev.Width) + 1), Math.Max(1, (int)MathF.Ceiling(dev.Height) + 1),
            System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            Theme.Smooth(g);
            g.TranslateTransform(-(dev.X - MathF.Round(dev.X)), -(dev.Y - MathF.Round(dev.Y)));
            g.ScaleTransform(Dpi, Dpi);
            g.TranslateTransform(-area.X, -area.Y);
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
            Theme.Glow(g, new RectangleF(36, 90, 240, 230), glow, 70);
            using (var fade = new LinearGradientBrush(new RectangleF(area.X, area.Bottom - 46, area.Width, 47), Color.FromArgb(0, 255, 255, 255), Color.White, 90f))
                g.FillRectangle(fade, area.X, area.Bottom - 46, area.Width, 47);
            using (var floor = new SolidBrush(Color.FromArgb(40, Theme.IceDeep)))
                g.FillEllipse(floor, 96, 314, 120, 12);
        }
        _showcaseBg = bmp;
        _showcaseKey = (glow, Dpi);
        return bmp;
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
        if (!_valuesReady && !stale) SetValueTargets();
        var cmd0 = _app.Current;
        DrawCardsChrome(g, _app.FanStateKnown && cmd0.Mode == FanMode.Max ? Theme.Hot : Theme.Ice);
        GaugeCard(g, new RectangleF(x, 64, w, 116), Strings.T("ui.cpu"), stale ? 0 : _cpuT.Value, stale ? noData : $"{s.CpuFanRpm} RPM", Theme.Ice);
        GaugeCard(g, new RectangleF(x + (w + gap), 64, w, 116), Strings.T("ui.gpu"), stale || s.GpuTemp == 0 ? 0 : _gpuT.Value, stale ? noData : $"{s.GpuFanRpm} RPM", Theme.Gpu);

        var cmd = _app.Current;
        bool known = _app.FanStateKnown; // (#20)
        string fan = !known ? "?" : cmd.Mode switch { FanMode.Max => "MAX", FanMode.Custom => $"{Math.Max(cmd.CpuPercent, cmd.GpuPercent)}%", _ => "AUTO" };
        string fanFoot = !known ? Strings.T("ui.unconfirmed").ToUpperInvariant()
            : cmd.Mode == FanMode.Custom ? $"CPU {cmd.CpuPercent}% · GPU {cmd.GpuPercent}%" : $"{Strings.T("ui.system")} {s.SysTemp}°";
        ValueCard(g, new RectangleF(x + 2 * (w + gap), 64, w, 116), Strings.T("ui.fans"), fan,
            cmd.Mode == FanMode.Max ? Theme.Hot : Theme.Ice, fanFoot,
            known && cmd.Mode != FanMode.Auto ? _fanV.Value : -1);
        ValueCard(g, new RectangleF(x + 3 * (w + gap), 64, w, 116), Strings.T("ui.load"), stale ? "--" : $"{_loadV.Value * 100:0}%",
            Theme.IceDeep, $"{_app.Brain.CpuSlope:+0.0;-0.0} °C/min", stale ? 0 : _loadV.Value);
    }

    private Bitmap? _cardsChrome;
    private (float Dpi, bool Es, Color Fan) _cardsKey;

    /// <summary>Card backgrounds, labels and ring tracks never move: render them once and blit.</summary>
    private void DrawCardsChrome(Graphics g, Color fanAccent)
    {
        var key = (Dpi, Strings.Spanish, fanAccent);
        if (_cardsChrome == null || _cardsKey != key)
        {
            _cardsChrome?.Dispose();
            var dev = Scaled(CardsArea);
            _cardsChrome = new Bitmap(Math.Max(1, (int)MathF.Ceiling(dev.Width) + 1), Math.Max(1, (int)MathF.Ceiling(dev.Height) + 1),
                System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using var cg = Graphics.FromImage(_cardsChrome);
            cg.Clear(Color.Transparent);
            Theme.Smooth(cg);
            cg.TranslateTransform(-(dev.X - MathF.Round(dev.X)), -(dev.Y - MathF.Round(dev.Y)));
            cg.ScaleTransform(Dpi, Dpi);
            cg.TranslateTransform(-CardsArea.X, -CardsArea.Y);
            float x = 312, w = 146, gap = 12;
            var labels = new[] { ("ui.cpu", Theme.Ice), ("ui.gpu", Theme.Gpu), ("ui.fans", fanAccent), ("ui.load", Theme.IceDeep) };
            for (int i = 0; i < 4; i++)
            {
                var r = new RectangleF(x + i * (w + gap), 64, w, 116);
                Theme.Card(cg, r);
                CardLabel(cg, r, Strings.T(labels[i].Item1), labels[i].Item2);
                if (i < 2)
                {
                    var ring = new RectangleF(r.Right - 62, r.Y + 38, 48, 48);
                    using var bgp = new Pen(Theme.PanelHi, 7) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                    cg.DrawArc(bgp, ring, 135, 270);
                }
            }
            _cardsKey = key;
        }
        var d = Scaled(CardsArea);
        var st = g.Save();
        g.ResetTransform();
        g.DrawImageUnscaled(_cardsChrome, (int)MathF.Round(d.X), (int)MathF.Round(d.Y));
        g.Restore(st);
    }

    private static void CardLabel(Graphics g, RectangleF r, string label, Color accent)
    {
        using (var p = Theme.Slant(new RectangleF(r.X, r.Y + 13, 6, 15), 3)) using (var b = new SolidBrush(accent)) g.FillPath(b, p);
        using var f = Theme.F(8.5f, FontStyle.Bold | FontStyle.Italic);
        using var tb = new SolidBrush(Theme.Text);
        g.DrawText(label.ToUpperInvariant(), f, tb, r.X + 12, r.Y + 11);
    }

    private void GaugeCard(Graphics g, RectangleF r, string label, float tempValue, string sub, Color accent)
    {
        // card, label and ring track come from the cached chrome
        int temp = (int)MathF.Round(tempValue);
        var ring = new RectangleF(r.Right - 62, r.Y + 38, 48, 48);
        if (temp > 0)
        {
            float sweep = Math.Max(2, 270 * Math.Clamp((tempValue - 30) / 70f, 0, 1));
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
        // card and label come from the cached chrome
        using var vf = Theme.F(24, FontStyle.Bold | FontStyle.Italic);
        using var vb = new SolidBrush(c);
        g.DrawText(value, vf, vb, r.X + 7, r.Y + 34);

        if (bar >= 0)
        {
            int segs = 12;
            float sw = (r.Width - 28 - (segs - 1) * 3) / segs;
            float fill = Math.Clamp(bar, 0, 1) * segs;
            for (int i = 0; i < segs; i++)
            {
                var seg = new RectangleF(r.X + 14 + i * (sw + 3), r.Y + 80, sw, 6);
                using var p = Theme.Slant(seg, 2);
                float amount = Math.Clamp(fill - i, 0, 1);
                using var b = new SolidBrush(Theme.Lerp(Theme.PanelHi, c, amount));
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
            selected2: current == PerfMode.Turbo ? Theme.Hot : current == PerfMode.Eco ? Color.FromArgb(34, 180, 120) : null,
            key: "perf");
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
            tips: new[] { "tip.ctl.chan", "tip.ctl.auto", "tip.ctl.max", "tip.ctl.manual" }, key: "ctl");

        Tip(Theme.Header(g, Strings.T("ui.personality").ToUpperInvariant(), r.X + 12, r.Y + 80), "tip.personality");
        Segmented(g, new RectangleF(r.X + 12, r.Y + 106, r.Width - 24, 30),
            new[] { "ui.p.silent", "ui.p.balanced", "ui.p.chill" }.Select(k => Strings.T(k)).ToArray(),
            (int)_app.Settings.Personality, i => { _app.SetPersonality((Personality)i); Invalidate(); },
            tips: new[] { "tip.p.silent", "tip.p.balanced", "tip.p.chill" }, key: "pers");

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
    /// <summary>Row of slanted buttons; the selection is a blue plate that slides between them.</summary>
    private void Segmented(Graphics g, RectangleF r, string[] items, int selected, Action<int> pick,
        Color? selected2 = null, string[]? tips = null, string key = "")
    {
        using var f = Theme.F(8.25f, FontStyle.Bold | FontStyle.Italic);
        var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        var widths = items.Select(t => g.MeasureText(t, f).Width + 18).ToArray();
        float gap = 4, k = (r.Width - gap * (items.Length - 1)) / widths.Sum(), x = r.X;
        var cells = new RectangleF[items.Length];
        for (int i = 0; i < items.Length; i++)
        {
            float w = widths[i] * k;
            cells[i] = new RectangleF(x, r.Y, w, r.Height);
            x += w + gap;
        }

        // plain buttons, with a soft hover fade
        for (int i = 0; i < items.Length; i++)
        {
            var cell = cells[i];
            float hover = Hover(cell);
            using (var shadow = Theme.Slant(new RectangleF(cell.X + 1, cell.Y + 2, cell.Width, cell.Height), 8))
            using (var sb = new SolidBrush(Color.FromArgb(16, 20, 80, 160)))
                g.FillPath(sb, shadow);
            using var p = Theme.Slant(cell, 8);
            using (var b = new SolidBrush(Theme.Lerp(Color.White, Theme.PanelHi, hover))) g.FillPath(b, p);
            using var pen = new Pen(Theme.Line, 1);
            g.DrawPath(pen, p);
        }

        // the selection plate glides to the chosen option with a springy overshoot
        RectangleF? plate = null;
        if (selected >= 0 && selected < cells.Length)
        {
            var target = cells[selected];
            if (!_seg.TryGetValue(key, out var sp))
            {
                sp = (new Spring(target.X, 260, 24), new Spring(target.Width, 260, 24), r);
                _seg[key] = sp;
            }
            sp.X.Target = target.X;
            sp.W.Target = target.Width;
            if (!sp.X.Settled || !sp.W.Settled) _clock.Wake();
            var pr = new RectangleF(sp.X.Value, r.Y, sp.W.Value, r.Height);
            plate = pr;
            using (var shadow = Theme.Slant(new RectangleF(pr.X + 1, pr.Y + 2, pr.Width, pr.Height), 8))
            using (var sb = new SolidBrush(Color.FromArgb(50, 20, 80, 160)))
                g.FillPath(sb, shadow);
            using var pp = Theme.Slant(pr, 8);
            var top = selected2 ?? Theme.Ice;
            using var b = new LinearGradientBrush(pr, top, selected2 is { } sc ? Theme.Lerp(sc, Color.Black, 0.18f) : Theme.IceDeep, 90f);
            g.FillPath(b, pp);
        }

        for (int i = 0; i < items.Length; i++)
        {
            var cell = cells[i];
            // text turns white as the plate slides under it
            float under = 0;
            if (plate is { } pl)
            {
                float overlap = MathF.Min(cell.Right, pl.Right) - MathF.Max(cell.X, pl.X);
                under = Math.Clamp(overlap / MathF.Max(1, cell.Width * 0.6f), 0, 1);
            }
            using var tb = new SolidBrush(Theme.Lerp(Theme.Text, Color.White, under));
            g.DrawText(items[i], f, tb, cell, fmt);
            int idx = i;
            Hit(cell, () => pick(idx));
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
        if (_collect) _sliders.Add((hit, fx =>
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
        // the knob slides (with a little squash) and the track colour follows it
        if (!_knobs.TryGetValue(text, out var knob)) _knobs[text] = knob = new Spring(on ? 1 : 0, 300, 22);
        knob.Target = on ? 1 : 0;
        if (!knob.Settled) _clock.Wake();
        float kv = Math.Clamp(knob.Value, -0.1f, 1.1f);
        using (var p = Theme.Round(sw, 8.5f))
        using (var b = new SolidBrush(Theme.Lerp(Theme.Line, Theme.Ice, Math.Clamp(kv, 0, 1))))
            g.FillPath(b, p);
        float stretch = MathF.Min(MathF.Abs(knob.Velocity) * 0.9f, 4);
        using (var b = new SolidBrush(Color.White))
        using (var kp = Theme.Round(new RectangleF(sw.X + 2 + kv * (sw.Width - 17) - stretch / 2, sw.Y + 2, 13 + stretch, 13), 6.5f))
            g.FillPath(b, kp);
        using var f = Theme.F(7.75f, FontStyle.Bold);
        using var tb = new SolidBrush(Theme.Lerp(Theme.Text, Theme.Ice, Hover(r)));
        g.DrawText(text, f, tb, new RectangleF(r.X + 38, r.Y, r.Width - 38, r.Height),
            new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisWord });
        Hit(r, click);
    }

    private void SlantButton(Graphics g, RectangleF r, string text, Action click)
    {
        float hover = Hover(r);
        using (var p = Theme.Slant(r, 7))
        {
            using var b = new SolidBrush(Theme.Lerp(Color.White, Theme.Ice, hover));
            g.FillPath(b, p);
            using var pen = new Pen(Theme.Ice, 1.2f);
            g.DrawPath(pen, p);
        }
        using var f = Theme.F(7.75f, FontStyle.Bold | FontStyle.Italic);
        using var tb = new SolidBrush(Theme.Lerp(Theme.Ice, Color.White, hover));
        g.DrawText(text, f, tb, r, new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap });
        Hit(r, click);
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
        if (before != after) _clock.Wake(); // hover highlights fade in and out on the frame clock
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
        if (disposing) { _clock.Dispose(); _tipTimer.Dispose(); _showcaseBg?.Dispose(); _backdrop?.Dispose(); _cardsChrome?.Dispose(); }
        base.Dispose(disposing);
    }
}
