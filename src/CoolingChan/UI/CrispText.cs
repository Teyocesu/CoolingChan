namespace CoolingChan.UI;

/// <summary>
/// Sharp text for opaque surfaces. GDI+ DrawString uses grayscale antialiasing that looks soft
/// at small sizes; this routes text through GDI (TextRenderer, ClearType), the same renderer native
/// Windows apps use. GDI ignores the Graphics world transform, so positions are mapped to device
/// pixels and fonts are re-created at the device size (cached).
/// Not for layered/transparent bitmaps: ClearType needs an opaque background.
/// </summary>
public static class CrispText
{
    private const TextFormatFlags Base =
        TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.PreserveGraphicsClipping;

    private static readonly Dictionary<(string, float, FontStyle), Font> Fonts = new();

    private static float ScaleOf(Graphics g) => g.Transform.Elements[0];

    private static Font DeviceFont(Font f, float scale)
    {
        // points → device pixels at the current scale, independent of the DC's own DPI
        float px = (float)Math.Round(f.SizeInPoints * 96f / 72f * scale * 2) / 2;
        var key = (f.FontFamily.Name, px, f.Style);
        if (!Fonts.TryGetValue(key, out var font))
        {
            if (Fonts.Count > 64) { foreach (var old in Fonts.Values) old.Dispose(); Fonts.Clear(); }
            font = new Font(f.FontFamily, px, f.Style, GraphicsUnit.Pixel);
            Fonts[key] = font;
        }
        return font;
    }

    private static PointF ToDevice(Graphics g, PointF p)
    {
        var pts = new[] { p };
        g.Transform.TransformPoints(pts);
        return pts[0];
    }

    private static Rectangle ToDevice(Graphics g, RectangleF r)
    {
        var pts = new[] { r.Location, new PointF(r.Right, r.Bottom) };
        g.Transform.TransformPoints(pts);
        return Rectangle.FromLTRB((int)Math.Round(pts[0].X), (int)Math.Round(pts[0].Y), (int)Math.Round(pts[1].X), (int)Math.Round(pts[1].Y));
    }

    private static Color ColorOf(Brush b) => b is SolidBrush sb ? sb.Color : Theme.Text;

    public static void DrawText(this Graphics g, string s, Font f, Brush b, float x, float y) =>
        g.DrawText(s, f, b, new PointF(x, y));

    public static void DrawText(this Graphics g, string s, Font f, Brush b, PointF at)
    {
        if (b is not SolidBrush) { g.DrawString(s, f, b, at); return; }
        var p = ToDevice(g, at);
        TextRenderer.DrawText(g, s, DeviceFont(f, ScaleOf(g)), new Point((int)Math.Round(p.X), (int)Math.Round(p.Y)), ColorOf(b), Base);
    }

    public static void DrawText(this Graphics g, string s, Font f, Brush b, RectangleF r) =>
        g.DrawText(s, f, b, r, null);

    public static void DrawText(this Graphics g, string s, Font f, Brush b, RectangleF r, StringFormat? fmt)
    {
        if (b is not SolidBrush) { if (fmt != null) g.DrawString(s, f, b, r, fmt); else g.DrawString(s, f, b, r); return; }

        bool singleLine = fmt != null && fmt.FormatFlags.HasFlag(StringFormatFlags.NoWrap);
        var flags = Base | (singleLine ? TextFormatFlags.SingleLine : TextFormatFlags.WordBreak);
        if (fmt != null)
        {
            flags |= fmt.Alignment switch
            {
                StringAlignment.Center => TextFormatFlags.HorizontalCenter,
                StringAlignment.Far => TextFormatFlags.Right,
                _ => TextFormatFlags.Left,
            };
            flags |= fmt.Trimming switch
            {
                StringTrimming.EllipsisWord => TextFormatFlags.WordEllipsis,
                StringTrimming.EllipsisCharacter or StringTrimming.EllipsisPath => TextFormatFlags.EndEllipsis,
                _ => 0,
            };
        }

        var font = DeviceFont(f, ScaleOf(g));
        var rect = ToDevice(g, r);
        var v = fmt?.LineAlignment ?? StringAlignment.Near;
        if (v != StringAlignment.Near)
        {
            // GDI only centres single lines vertically; do it by hand for wrapped text
            var size = TextRenderer.MeasureText(g, s, font, new Size(rect.Width, int.MaxValue), flags & ~TextFormatFlags.EndEllipsis & ~TextFormatFlags.WordEllipsis);
            int h = Math.Min(size.Height, rect.Height);
            int dy = v == StringAlignment.Center ? (rect.Height - h) / 2 : rect.Height - h;
            rect = new Rectangle(rect.X, rect.Y + dy, rect.Width, h);
        }
        TextRenderer.DrawText(g, s, font, rect, ColorOf(b), flags);
    }

    /// <summary>Size in logical units, measured with the same renderer that draws it.</summary>
    public static SizeF MeasureText(this Graphics g, string s, Font f, int maxWidth = 0)
    {
        float scale = ScaleOf(g);
        var font = DeviceFont(f, scale);
        var flags = Base | (maxWidth > 0 ? TextFormatFlags.WordBreak : TextFormatFlags.SingleLine);
        var proposed = maxWidth > 0 ? new Size((int)(maxWidth * scale), int.MaxValue) : new Size(int.MaxValue, int.MaxValue);
        var size = TextRenderer.MeasureText(g, s, font, proposed, flags);
        return new SizeF(size.Width / scale, size.Height / scale);
    }
}
