using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using CoolingChan.Brain;
using CoolingChan.Core;
using CoolingChan.Hardware;

namespace CoolingChan.UI;

/// <summary>
/// Small always-on-top bar that sits just above the taskbar (next to the clock by default):
/// Cooling-chan's face, CPU/GPU temps and fan speed. When she decides something a speech
/// bubble appears for a few seconds. Drag it anywhere; double-click opens the dashboard.
///
/// It is a per-pixel-alpha layered window (UpdateLayeredWindow), so the rounded white bar
/// and its soft shadow blend cleanly over any taskbar or wallpaper. It only re-renders when
/// data changes, plus a short animation while she is talking.
/// </summary>
public sealed class TaskbarStrip : Form
{
    private const int BarW = 252, BarH = 42, BubbleH = 50, Pad = 8; // logical px

    private readonly AppController _app;
    private readonly FrameClock _clock = new();
    private float _t, _renderAcc;
    private Surface? _surface;
    private Bitmap? _flat;

    // speech bubble timeline (seconds since it appeared): pop in → "typing…" dots → letters
    // appear → stays long enough to read → fades out sliding down
    private const float AppearTime = 0.32f, DotsUntil = 0.62f, Grow = 0.22f, ExitTime = 0.34f;
    private const float TypeAt = DotsUntil + Grow; // the dots pill widens into the full bubble, then she types
    private Decision? _bubble;
    private float _bubbleAge, _bubbleExitAt, _bubbleFrom = 0.6f;
    private List<string>? _bubbleLines;
    private readonly Spring _hop = new(0, stiffness: 320, damping: 15); // her little jump when she speaks
    // numbers roll when they change: the old one slides up and fades, the new one rises in
    private const float TickTime = 0.34f;
    private readonly Dictionary<string, (string? Prev, string Cur, float Age)> _ticks = new();
    private Point _dragFrom;
    private bool _dragging, _hover;

    public event Action? OpenRequested;

    private float Dpi => DeviceDpi / 96f * 1.15f; // slightly larger than 1:1 for readable text
    private Size Logical => new(BarW + Pad * 2, BarH + BubbleH + Pad * 2);

    public TaskbarStrip(AppController app)
    {
        _app = app;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        Size = new Size((int)(Logical.Width * Dpi), (int)(Logical.Height * Dpi));

        _app.Updated += _ => { if (!_clock.Running) Render(); };
        _app.Decided += OnDecided;
        _clock.Frame += OnFrame;
        PlaceDefault();
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x00080000;  // WS_EX_LAYERED: per-pixel alpha
            cp.ExStyle |= 0x80;        // WS_EX_TOOLWINDOW: no Alt+Tab entry
            cp.ExStyle |= 0x08000000;  // WS_EX_NOACTIVATE: never steals focus
            return cp;
        }
    }

    protected override bool ShowWithoutActivation => true;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Render();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible) Render();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        Size = new Size((int)(Logical.Width * Dpi), (int)(Logical.Height * Dpi));
        Render();
    }

    private void PlaceDefault()
    {
        var s = _app.Settings;
        var wa = Screen.PrimaryScreen!.WorkingArea;
        var pos = new Point(s.StripX ?? wa.Right - Width - 4, s.StripY ?? wa.Bottom - Height + (int)(2 * Dpi));
        if (!Screen.AllScreens.Any(sc => sc.WorkingArea.IntersectsWith(new Rectangle(pos, Size))))
            pos = new Point(wa.Right - Width - 4, wa.Bottom - Height);
        Location = pos;
    }

    private void OnDecided(Decision d)
    {
        if (!_app.Settings.ChatBubbles || !Visible) return;
        // a new line while one is still showing pops the bubble again instead of starting over
        _bubbleFrom = _bubble != null && _bubbleAge < _bubbleExitAt ? 0.9f : 0.6f;
        _bubble = d;
        _bubbleAge = 0;
        _bubbleLines = null; // wrapped on the next render, when a Graphics is at hand
        string text = Dialogue.Text(d);
        float read = Math.Clamp(text.Length / 16f, 2.4f, 6f) + (d.Important ? 1.2f : 0);
        _bubbleExitAt = TypeAt + text.Length / TypeText.Speed + read;
        _hop.Impulse(-150);
        _clock.Wake();
    }

    private bool OnFrame(float dt)
    {
        _t += dt;
        bool busy = _hop.Step(dt);
        if (_bubble != null)
        {
            _bubbleAge += dt;
            if (_bubbleAge >= _bubbleExitAt + ExitTime) { _bubble = null; _bubbleLines = null; }
            else busy = true;
        }
        busy |= Mood() == Brain.Mood.Panic; // trembling face
        foreach (var k in _ticks.Keys.ToList())
        {
            var tk = _ticks[k];
            if (tk.Age >= TickTime) continue;
            _ticks[k] = tk with { Age = tk.Age + dt };
            busy = true;
        }
        // full frame rate while the bubble pops in/out or she hops; ~30 fps while typing is plenty
        bool quick = !_hop.Settled || (_bubble != null && (_bubbleAge < AppearTime || (_bubbleAge > DotsUntil && _bubbleAge < TypeAt) || _bubbleAge > _bubbleExitAt));
        _renderAcc += dt;
        if (quick || _renderAcc >= 0.03f || !busy) { _renderAcc = 0; Render(); }
        return busy;
    }

    private Mood Mood() => _app.Settings.Control == ControlMode.CoolingChan ? _app.Brain.Mood : Brain.Mood.Happy;

    // ---- rendering --------------------------------------------------------------------
    private void Render()
    {
        if (!IsHandleCreated || !Visible) return;
        int w = Width, h = Height;
        if (_surface == null || _surface.Width != w || _surface.Height != h)
        {
            _surface?.Dispose();
            _flat?.Dispose();
            _surface = new Surface(w, h);
            _flat = new Bitmap(w, h, PixelFormat.Format32bppRgb);
        }
        var bmp = _surface.Bitmap;
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            Theme.Smooth(g);
            g.ScaleTransform(Dpi, Dpi);
            var textAreas = DrawStrip(g, crispText: false);

            // ClearType needs an opaque background, so text is drawn on an opaque copy and
            // pasted back only inside the white bar/bubble interiors (which are opaque anyway)
            var flat = _flat!;
            using (var gf = Graphics.FromImage(flat))
            {
                gf.Clear(Color.White);
                gf.DrawImageUnscaled(bmp, 0, 0);
                Theme.Smooth(gf);
                gf.ScaleTransform(Dpi, Dpi);
                DrawStrip(gf, crispText: true, textOnly: true);
            }
            g.ResetTransform();
            g.CompositingMode = CompositingMode.SourceCopy;
            foreach (var r in textAreas)
            {
                var dev = Rectangle.Round(new RectangleF(r.X * Dpi, r.Y * Dpi, r.Width * Dpi, r.Height * Dpi));
                g.DrawImage(flat, dev, dev, GraphicsUnit.Pixel);
            }
        }
        Push(_surface);
    }

    /// <summary>
    /// Draws the strip. Returns the opaque interior areas where text lives.
    /// crispText: draw text with GDI/ClearType (opaque targets only); textOnly: skip shapes.
    /// </summary>
    private List<RectangleF> DrawStrip(Graphics g, bool crispText = true, bool textOnly = false)
    {
        var areas = new List<RectangleF>();
        var s = _app.Latest;
        var mood = Mood();
        var bar = new RectangleF(Pad, Pad + BubbleH, BarW, BarH);

        // ---- bubble ----------------------------------------------------------------
        if (_bubble != null)
        {
            float age = _bubbleAge;
            // pop in with a little overshoot, then on the way out fade and sink
            float scale = Ease.Lerp(_bubbleFrom, 1f, Ease.OutBack(age / AppearTime, 2.2f));
            float alpha = Ease.OutCubic(age / (AppearTime * 0.7f));
            float sink = 0;
            if (age > _bubbleExitAt)
            {
                float e = Ease.InCubic((age - _bubbleExitAt) / ExitTime);
                alpha *= 1 - e;
                sink = e * 7;
                scale *= 1 - e * 0.04f;
            }
            var full = new RectangleF(Pad + 2, Pad + 4 + sink, BarW - 4, BubbleH - 14);
            // while she "types" the bubble is a small pill; then it widens to fit the message
            float grow = Ease.OutCubic((age - DotsUntil) / Grow);
            var br = new RectangleF(full.X, full.Y, Ease.Lerp(60, full.Width, grow), full.Height);
            var textRect = new RectangleF(full.X + 10, full.Y + 1, full.Width - 18, full.Height - 2);
            bool steady = age >= TypeAt && age <= _bubbleExitAt; // full size and opaque
            Color edge = Mood() == Brain.Mood.Panic ? Theme.Hot : Theme.Ice;
            using var f = Theme.F(8.25f, FontStyle.Bold);
            _bubbleLines ??= TypeText.Wrap(g, Dialogue.Text(_bubble), f, textRect.Width, maxLines: 2);

            var state = g.Save();
            if (MathF.Abs(scale - 1) > 0.001f)
            {
                // grow out of the tail, which points at her face
                var anchor = new PointF(br.X + 26, br.Bottom + 6);
                g.TranslateTransform(anchor.X, anchor.Y);
                g.ScaleTransform(scale, scale);
                g.TranslateTransform(-anchor.X, -anchor.Y);
            }
            if (!textOnly)
            {
                Theme.Shadow(g, br, 10, (int)(18 * alpha));
                using var path = Theme.Round(br, 10);
                using (var fill = new SolidBrush(Color.FromArgb((int)(255 * alpha), 255, 255, 255))) g.FillPath(fill, path);
                using (var pen = new Pen(Color.FromArgb((int)(255 * alpha), edge), 1.5f)) g.DrawPath(pen, path);
                var tail = new[] { new PointF(br.X + 22, br.Bottom - 1), new PointF(br.X + 34, br.Bottom - 1), new PointF(br.X + 22, br.Bottom + 8) };
                using (var tb2 = new SolidBrush(Color.FromArgb((int)(255 * alpha), 255, 255, 255))) g.FillPolygon(tb2, tail);
                using (var tp = new Pen(Color.FromArgb((int)(255 * alpha), edge), 1.5f))
                {
                    g.DrawLine(tp, tail[0].X, tail[0].Y, tail[2].X, tail[2].Y);
                    g.DrawLine(tp, tail[1].X, tail[1].Y, tail[2].X, tail[2].Y);
                }
                if (age < TypeAt)
                    TypeText.Dots(g, br.X + 30, br.Y + br.Height / 2, age, Theme.Muted, alpha * (1 - grow));
            }

            int shown = age < TypeAt ? 0 : (int)((age - TypeAt) * TypeText.Speed);
            if (shown > 0)
            {
                using var tb = new SolidBrush(Color.FromArgb((int)(255 * alpha), Theme.Text));
                // crisp (ClearType) pass only while the bubble is steady and opaque
                if (crispText == steady)
                    TypeText.Draw(g, _bubbleLines, f, tb, textRect, shown, f.GetHeight(g) * 0.98f);
                if (steady) areas.Add(RectangleF.Inflate(textRect, 2, 0));
            }
            g.Restore(state);
        }

        // ---- bar ---------------------------------------------------------------------
        if (!textOnly) {
        Theme.Shadow(g, bar, bar.Height / 2, 22);
        using (var path = Theme.Round(bar, bar.Height / 2))
        {
            using var bg = new SolidBrush(Color.White);
            g.FillPath(bg, path);
            using var pen = new Pen(_hover ? Theme.Ice : Theme.Line, 1.2f);
            g.DrawPath(pen, path);
        }
        // mood-coloured slanted accent behind the face
        using (var acc = Theme.Slant(new RectangleF(bar.X + 6, bar.Y + 6, 48, bar.Height - 12), 8))
        using (var ab = new SolidBrush(Theme.Alpha(MoodColor(mood), 40)))
            g.FillPath(ab, acc);
        float shake = mood == Brain.Mood.Panic ? MathF.Sin(_t * 40) * 1.2f : 0;
        bool typing = _bubble != null && _bubbleLines != null && _bubbleAge > TypeAt
            && (_bubbleAge - TypeAt) * TypeText.Speed < TypeText.Length(_bubbleLines);
        float chatter = typing ? MathF.Abs(MathF.Sin(_t * 16)) * -1.4f : 0; // tiny nods while she "talks"
        ChanRenderer.Draw(g, new RectangleF(bar.X + 2 + shake, bar.Y - 16 + _hop.Value + chatter, 54, 54), mood, 0, _t);
        using (var tick = Theme.Slant(new RectangleF(bar.Right - 22, bar.Y + 12, 7, bar.Height - 24), 3))
        using (var yb = new SolidBrush(Theme.Yellow))
            g.FillPath(yb, tick);
        }
        areas.Add(new RectangleF(bar.X + 58, bar.Y + 3, bar.Width - 84, bar.Height - 6));
        if (!crispText) return areas;

        float x = bar.X + 62;
        bool stale = _app.TelemetryStale; // never show an old reading as current (#15)
        int cpuT = stale ? 0 : s.CpuTemp, gpuT = stale ? 0 : s.GpuTemp;
        x = Reading(g, x, bar.Y, bar.Bottom - 3, "CPU", cpuT == 0 ? "--" : $"{cpuT}°", cpuT == 0 ? Theme.Muted : Theme.TempColor(cpuT));
        x = Reading(g, x, bar.Y, bar.Bottom - 3, "GPU", gpuT == 0 ? "--" : $"{gpuT}°", gpuT == 0 ? Theme.Muted : Theme.TempColor(gpuT));

        var cmd = _app.Current;
        string fan = !_app.FanStateKnown ? "?" : cmd.Mode switch // (#20)
        {
            FanMode.Max => "MAX",
            FanMode.Custom => $"{Math.Max(cmd.CpuPercent, cmd.GpuPercent)}%",
            _ => "AUTO",
        };
        x = Reading(g, x, bar.Y, bar.Bottom - 3, "FAN", fan, cmd.Mode == FanMode.Max ? Theme.Hot : Theme.IceDeep);
        return areas;
    }

    private float Reading(Graphics g, float x, float top, float bottom, string label, string value, Color c)
    {
        using var small = Theme.F(6.5f, FontStyle.Bold | FontStyle.Italic);
        using var muted = new SolidBrush(Theme.Muted);
        using var val = Theme.F(12f, FontStyle.Bold | FontStyle.Italic);
        g.DrawText(label, small, muted, x, top + 5);

        if (!_ticks.TryGetValue(label, out var tk)) _ticks[label] = tk = (null, value, TickTime);
        else if (tk.Cur != value) { _ticks[label] = tk = (tk.Cur, value, 0); _clock.Wake(); }
        float e = Ease.OutCubic(tk.Age / TickTime);
        if (e >= 1 || tk.Prev == null)
        {
            using var vb = new SolidBrush(c);
            g.DrawText(value, val, vb, x - 2, top + 15);
            return x + 54;
        }
        // odometer: characters that did not change (the 4 in 41°→40°, the ° itself) stay put,
        // only the ones in between roll; each part is drawn on its own, right where it sits
        var at = new PointF(x - 2, top + 15);
        int same = 0, tail = 0;
        if (tk.Prev.Length == value.Length)
        {
            while (same < value.Length && tk.Prev[same] == value[same]) same++;
            while (tail < value.Length - same && tk.Prev[^(tail + 1)] == value[^(tail + 1)]) tail++;
        }
        using (var vb = new SolidBrush(c))
        {
            if (same > 0) g.DrawText(value[..same], val, vb, at);
            if (tail > 0) g.DrawText(value[^tail..], val, vb, at.X + g.CharOffset(value, val, value.Length - tail), at.Y);
        }
        float mx = at.X + g.CharOffset(value, val, same);
        var state = g.Save();
        g.IntersectClip(new RectangleF(x - 6, top + 12, 58, bottom - top - 12)); // the digits roll inside the bar
        using (var ob = new SolidBrush(Color.FromArgb((int)(255 * (1 - e)), c)))
            g.DrawText(tk.Prev[same..^tail], val, ob, mx, at.Y - 9 * e);
        using (var nb = new SolidBrush(Color.FromArgb((int)(255 * e), c)))
            g.DrawText(value[same..^tail], val, nb, mx, at.Y + 9 * (1 - e));
        g.Restore(state);
        return x + 54;
    }

    private static Color MoodColor(Mood m) => m switch
    {
        Brain.Mood.Panic => Theme.Hot, Brain.Mood.Worried => Theme.Warn, Brain.Mood.Sleepy => Theme.Gpu, _ => Theme.Ice,
    };

    /// <summary>Renders the strip (with the latest message as a bubble) for screenshots.</summary>
    public Bitmap Snapshot(Color background)
    {
        var (keep, keepAge, keepExit, keepLines) = (_bubble, _bubbleAge, _bubbleExitAt, _bubbleLines);
        if (_bubble == null) { _bubble = _app.Log.FirstOrDefault(); _bubbleLines = null; }
        // a fully typed, steady bubble
        _bubbleAge = 30;
        _bubbleExitAt = 60;
        var bmp = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(background);
            Theme.Smooth(g);
            g.ScaleTransform(Dpi, Dpi);
            DrawStrip(g);
        }
        (_bubble, _bubbleAge, _bubbleExitAt, _bubbleLines) = (keep, keepAge, keepExit, keepLines);
        return bmp;
    }

    /// <summary>Hands the frame to the window manager (per-pixel alpha, no copies).</summary>
    private void Push(Surface surface)
    {
        IntPtr screenDc = GetDC(IntPtr.Zero);
        try
        {
            var size = new SIZE { cx = surface.Width, cy = surface.Height };
            var src = new POINT();
            var dst = new POINT { x = Left, y = Top };
            var blend = new BLENDFUNCTION { BlendOp = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };
            UpdateLayeredWindow(Handle, screenDc, ref dst, ref size, surface.Dc, ref src, 0, ref blend, 2);
        }
        finally { ReleaseDC(IntPtr.Zero, screenDc); }
    }

    /// <summary>
    /// A premultiplied 32-bit DIB section selected into a memory DC once. GDI+ draws straight
    /// into its pixels and UpdateLayeredWindow reads them from the DC: no per-frame allocation,
    /// no GetHbitmap copy.
    /// </summary>
    private sealed class Surface : IDisposable
    {
        public readonly int Width, Height;
        public readonly IntPtr Dc;
        public readonly Bitmap Bitmap;
        private readonly IntPtr _hBitmap, _old;

        public Surface(int width, int height)
        {
            Width = width;
            Height = height;
            Dc = CreateCompatibleDC(IntPtr.Zero);
            var bi = new BITMAPINFOHEADER
            {
                biSize = Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = width, biHeight = -height, // top-down
                biPlanes = 1, biBitCount = 32,
            };
            _hBitmap = CreateDIBSection(Dc, ref bi, 0, out IntPtr bits, IntPtr.Zero, 0);
            _old = SelectObject(Dc, _hBitmap);
            Bitmap = new Bitmap(width, height, width * 4, PixelFormat.Format32bppPArgb, bits);
        }

        public void Dispose()
        {
            Bitmap.Dispose();
            SelectObject(Dc, _old);
            DeleteObject(_hBitmap);
            DeleteDC(Dc);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public int biSize, biWidth, biHeight;
        public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);

    // ---- input ----------------------------------------------------------------------
    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left) { _dragging = true; _dragFrom = e.Location; }
        base.OnMouseDown(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_dragging)
        {
            Location = new Point(Left + e.X - _dragFrom.X, Top + e.Y - _dragFrom.Y);
            Render();
        }
        else if (!_hover) { _hover = true; Render(); }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hover = false;
        Render();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (_dragging)
        {
            _dragging = false;
            _app.Settings.StripX = Left;
            _app.Settings.StripY = Top;
        }
        base.OnMouseUp(e);
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e) => OpenRequested?.Invoke();

    private bool _hiddenForFullscreen;

    /// <summary>
    /// Keeps it above the taskbar, but steps aside while a fullscreen app (game, video) owns
    /// the monitor the strip is on, instead of floating over it.
    /// </summary>
    public void KeepOnTop(bool wanted)
    {
        bool fullscreen = wanted && ForegroundIsFullscreen();
        if (!wanted || fullscreen)
        {
            if (Visible) { Hide(); _hiddenForFullscreen = fullscreen; }
            return;
        }
        if (!Visible) { Show(); _hiddenForFullscreen = false; }
        SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
    }

    private bool ForegroundIsFullscreen()
    {
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == Handle || fg == GetShellWindow() || fg == GetDesktopWindow()) return false;
        var cls = new System.Text.StringBuilder(64);
        GetClassName(fg, cls, cls.Capacity);
        if (cls.ToString() is "WorkerW" or "Progman" or "Shell_TrayWnd") return false; // desktop / taskbar
        if (!GetWindowRect(fg, out var r)) return false;
        var screen = Screen.FromHandle(fg);
        if (!screen.Bounds.IntersectsWith(Bounds)) return false; // other monitor
        var b = screen.Bounds;
        return r.L <= b.Left && r.T <= b.Top && r.R >= b.Right && r.B >= b.Bottom;
    }

    // ---- native ---------------------------------------------------------------------
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int x, y; }
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int L, T, R, B; }
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetDesktopWindow();
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, System.Text.StringBuilder sb, int n);
    [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int cx, cy; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

    [DllImport("user32.dll")] private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize, IntPtr hdcSrc, ref POINT pprSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hDC);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObject);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _clock.Dispose(); _surface?.Dispose(); _flat?.Dispose(); }
        base.Dispose(disposing);
    }
}
