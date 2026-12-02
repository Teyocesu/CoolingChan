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
    private readonly System.Windows.Forms.Timer _anim = new() { Interval = 33 };
    private readonly SpeechMotion _speech = new();
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private Decision? _bubble;
    private DateTime _bubbleUntil, _bubbleStart;
    private float _t;
    private Bitmap? _frame, _textLayer;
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

        _app.Updated += _ => Render();
        _app.Decided += OnDecided;
        _anim.Tick += (_, _) => Animate();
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
        if (!Visible)
        {
            _anim.Stop();
            _bubble = null;
        }
        else Render();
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
        _speech.Start(Dialogue.Text(d));
        _bubble = d;
        _bubbleStart = DateTime.Now;
        _bubbleUntil = DateTime.Now + TimeSpan.FromSeconds(d.Important ? 7 : 5);
        _anim.Start();
        Render();
    }

    private void Animate()
    {
        _t = (float)(_clock.Elapsed.TotalSeconds % (Math.PI * 10));
        bool talking = _bubble != null && DateTime.Now < _bubbleUntil;
        if (!talking) _bubble = null;
        bool panic = Mood() == Brain.Mood.Panic;
        if (!talking && !panic) _anim.Stop();
        Render();
    }

    private Mood Mood() => _app.Settings.Control == ControlMode.CoolingChan ? _app.Brain.Mood : Brain.Mood.Happy;

    // ---- rendering --------------------------------------------------------------------
    private void Render()
    {
        if (!IsHandleCreated || !Visible) return;
        int w = Width, h = Height;
        if (_frame == null || _frame.Width != w || _frame.Height != h)
        {
            _frame?.Dispose();
            _textLayer?.Dispose();
            _frame = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            _textLayer = new Bitmap(w, h, PixelFormat.Format32bppRgb);
        }
        var bmp = _frame;
        var flat = _textLayer!;
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            Theme.Smooth(g);
            g.ScaleTransform(Dpi, Dpi);
            var textAreas = DrawStrip(g, crispText: false);

            // ClearType needs an opaque background, so text is drawn on an opaque copy and
            // pasted back only inside the white bar/bubble interiors (which are opaque anyway)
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
        Push(bmp);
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
            var now = DateTime.Now;
            float fadeIn = (float)(now - _bubbleStart).TotalMilliseconds / 220;
            float fadeOut = (float)(_bubbleUntil - now).TotalMilliseconds / 250;
            float progress = Math.Clamp(Math.Min(fadeIn, fadeOut), 0, 1);
            float pop = progress * progress * (3 - 2 * progress);
            var br = new RectangleF(Pad + 2, Pad + 4 + (1 - pop) * 6, BarW - 4, BubbleH - 14);
            var textRect = new RectangleF(br.X + 10, br.Y + 2, br.Width - 16, br.Height - 2);
            bool opaque = pop >= 1;
            if (!textOnly) {
            Theme.Shadow(g, br, 10, 18);
            using var path = Theme.Round(br, 10);
            using (var fill = new SolidBrush(Color.FromArgb((int)(255 * pop), 255, 255, 255))) g.FillPath(fill, path);
            using (var pen = new Pen(Color.FromArgb((int)(255 * pop), Mood() == Brain.Mood.Panic ? Theme.Hot : Theme.Ice), 1.5f)) g.DrawPath(pen, path);
            // tail toward her face
            var tail = new[] { new PointF(br.X + 22, br.Bottom - 1), new PointF(br.X + 34, br.Bottom - 1), new PointF(br.X + 22, br.Bottom + 8) };
            using (var tb2 = new SolidBrush(Color.FromArgb((int)(255 * pop), 255, 255, 255))) g.FillPolygon(tb2, tail);
            using (var tp = new Pen(Color.FromArgb((int)(255 * pop), Mood() == Brain.Mood.Panic ? Theme.Hot : Theme.Ice), 1.5f))
            {
                g.DrawLine(tp, tail[0].X, tail[0].Y, tail[2].X, tail[2].Y);
                g.DrawLine(tp, tail[1].X, tail[1].Y, tail[2].X, tail[2].Y);
            }
            }
            using var f = Theme.F(8.25f, FontStyle.Bold);
            using var tb = new SolidBrush(Color.FromArgb((int)(255 * pop), Theme.Text));
            var fmt = new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisWord };
            string msg = Dialogue.Text(_bubble);
            if (crispText && opaque) g.DrawText(msg, f, tb, textRect, fmt);
            else if (!crispText && !opaque) g.DrawString(msg, f, tb, textRect, fmt); // fading in: soft text is fine
            if (opaque) areas.Add(RectangleF.Inflate(textRect, 2, 0));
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
        float nod = _bubble == null ? 0 : _speech.Nod();
        ChanRenderer.Draw(g, new RectangleF(bar.X + 2 + shake, bar.Y - 16 - 1.8f * nod, 54, 54), mood, 0, _t);
        using (var tick = Theme.Slant(new RectangleF(bar.Right - 22, bar.Y + 12, 7, bar.Height - 24), 3))
        using (var yb = new SolidBrush(Theme.Yellow))
            g.FillPath(yb, tick);
        }
        areas.Add(new RectangleF(bar.X + 58, bar.Y + 3, bar.Width - 84, bar.Height - 6));
        if (!crispText) return areas;

        float x = bar.X + 62;
        bool stale = _app.TelemetryStale; // never show an old reading as current (#15)
        int cpuT = stale ? 0 : s.CpuTemp, gpuT = stale ? 0 : s.GpuTemp;
        x = Reading(g, x, bar.Y, "CPU", cpuT == 0 ? "--" : $"{cpuT}°", cpuT == 0 ? Theme.Muted : Theme.TempColor(cpuT));
        x = Reading(g, x, bar.Y, "GPU", gpuT == 0 ? "--" : $"{gpuT}°", gpuT == 0 ? Theme.Muted : Theme.TempColor(gpuT));

        var cmd = _app.Current;
        string fan = !_app.FanStateKnown ? "?" : cmd.Mode switch // (#20)
        {
            FanMode.Max => "MAX",
            FanMode.Custom => $"{Math.Max(cmd.CpuPercent, cmd.GpuPercent)}%",
            _ => "AUTO",
        };
        x = Reading(g, x, bar.Y, "FAN", fan, cmd.Mode == FanMode.Max ? Theme.Hot : Theme.IceDeep);
        return areas;
    }

    private static float Reading(Graphics g, float x, float top, string label, string value, Color c)
    {
        using var small = Theme.F(6.5f, FontStyle.Bold | FontStyle.Italic);
        using var muted = new SolidBrush(Theme.Muted);
        using var val = Theme.F(12f, FontStyle.Bold | FontStyle.Italic);
        using var vb = new SolidBrush(c);
        g.DrawText(label, small, muted, x, top + 5);
        g.DrawText(value, val, vb, x - 2, top + 15);
        return x + 54;
    }

    private static Color MoodColor(Mood m) => m switch
    {
        Brain.Mood.Panic => Theme.Hot, Brain.Mood.Worried => Theme.Warn, Brain.Mood.Sleepy => Theme.Gpu, _ => Theme.Ice,
    };

    /// <summary>Renders the strip (with the latest message as a bubble) for screenshots.</summary>
    public Bitmap Snapshot(Color background)
    {
        var keep = _bubble;
        var oldStart = _bubbleStart;
        var oldUntil = _bubbleUntil;
        _bubbleUntil = DateTime.Now.AddSeconds(5);
        _bubble ??= _app.Log.FirstOrDefault();
        _bubbleStart = DateTime.Now.AddSeconds(-1);
        var bmp = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(background);
            Theme.Smooth(g);
            g.ScaleTransform(Dpi, Dpi);
            DrawStrip(g);
        }
        _bubble = keep;
        _bubbleStart = oldStart;
        _bubbleUntil = oldUntil;
        return bmp;
    }

    /// <summary>Hands the bitmap to the window manager.</summary>
    private void Push(Bitmap bmp)
    {
        IntPtr screenDc = GetDC(IntPtr.Zero), memDc = CreateCompatibleDC(screenDc);
        IntPtr hBmp = bmp.GetHbitmap(Color.FromArgb(0)), old = SelectObject(memDc, hBmp);
        try
        {
            var size = new SIZE { cx = bmp.Width, cy = bmp.Height };
            var src = new POINT();
            var dst = new POINT { x = Left, y = Top };
            var blend = new BLENDFUNCTION { BlendOp = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };
            UpdateLayeredWindow(Handle, screenDc, ref dst, ref size, memDc, ref src, 0, ref blend, 2);
        }
        finally
        {
            SelectObject(memDc, old);
            DeleteObject(hBmp);
            DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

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
        if (disposing)
        {
            _anim.Dispose();
            _frame?.Dispose();
            _textLayer?.Dispose();
        }
        base.Dispose(disposing);
    }
}
