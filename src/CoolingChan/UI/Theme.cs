using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace CoolingChan.UI;

/// <summary>
/// Bright "anime school UI" look: airy white/sky-blue surfaces, navy ink, slanted
/// parallelogram labels and buttons, one yellow accent, soft shadows and halo motifs.
/// </summary>
public static class Theme
{
    public static readonly Color Bg = Color.FromArgb(242, 247, 253);
    public static readonly Color Panel = Color.White;
    public static readonly Color PanelHi = Color.FromArgb(234, 244, 255);
    public static readonly Color Line = Color.FromArgb(220, 230, 243);
    public static readonly Color Text = Color.FromArgb(35, 58, 92);      // navy ink
    public static readonly Color Muted = Color.FromArgb(128, 146, 174);
    public static readonly Color Ice = Color.FromArgb(28, 146, 255);     // primary blue
    public static readonly Color IceDeep = Color.FromArgb(20, 100, 214);
    public static readonly Color Sky = Color.FromArgb(206, 233, 255);
    public static readonly Color Gpu = Color.FromArgb(132, 104, 255);
    public static readonly Color Yellow = Color.FromArgb(255, 200, 52);
    public static readonly Color Warn = Color.FromArgb(255, 150, 30);
    public static readonly Color Hot = Color.FromArgb(255, 72, 104);

    public static readonly FontFamily Family = PickFamily();
    public static Font F(float size, FontStyle style = FontStyle.Regular) => new(Family, size, style, GraphicsUnit.Point);

    private static FontFamily PickFamily()
    {
        using var fonts = new InstalledFontCollection();
        foreach (var name in new[] { "Segoe UI", "Segoe UI Variable Display" })
            if (fonts.Families.Any(f => f.Name == name)) return new FontFamily(name);
        return FontFamily.GenericSansSerif;
    }

    /// <summary>Cool → warm colour for a temperature.</summary>
    public static Color TempColor(int t) =>
        t < 60 ? Ice : t < 75 ? Lerp(Ice, Warn, (t - 60) / 15f) : t < 88 ? Lerp(Warn, Hot, (t - 75) / 13f) : Hot;

    public static Color Lerp(Color a, Color b, float f)
    {
        f = Math.Clamp(f, 0, 1);
        return Color.FromArgb((int)(a.A + (b.A - a.A) * f), (int)(a.R + (b.R - a.R) * f),
            (int)(a.G + (b.G - a.G) * f), (int)(a.B + (b.B - a.B) * f));
    }

    public static Color Alpha(Color c, int a) => Color.FromArgb(a, c);

    public static GraphicsPath Round(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        if (d <= 0) { p.AddRectangle(r); return p; }
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    /// <summary>Parallelogram leaning right, the signature shape of this theme.</summary>
    public static GraphicsPath Slant(RectangleF r, float skew = 8)
    {
        var p = new GraphicsPath();
        p.AddPolygon(new[]
        {
            new PointF(r.X + skew, r.Y), new PointF(r.Right, r.Y),
            new PointF(r.Right - skew, r.Bottom), new PointF(r.X, r.Bottom),
        });
        return p;
    }

    /// <summary>Cheap soft shadow: a few expanding translucent rounded rects.</summary>
    public static void Shadow(Graphics g, RectangleF r, float radius, int strength = 14)
    {
        for (int i = 4; i >= 1; i--)
        {
            var sr = new RectangleF(r.X - i + 1, r.Y - i + 3, r.Width + 2 * i - 2, r.Height + 2 * i - 2);
            using var p = Round(sr, radius + i);
            using var b = new SolidBrush(Color.FromArgb(strength / i, 40, 80, 140));
            g.FillPath(b, p);
        }
    }

    /// <summary>White card with soft shadow and hairline border.</summary>
    public static void Card(Graphics g, RectangleF r, float radius = 10)
    {
        Shadow(g, r, radius);
        using var path = Round(r, radius);
        using (var b = new SolidBrush(Panel)) g.FillPath(b, path);
        using var pen = new Pen(Line, 1);
        g.DrawPath(pen, path);
    }

    /// <summary>Section header: navy slanted plate with white italic text and a yellow tick.</summary>
    public static RectangleF Header(Graphics g, string text, float x, float y)
    {
        using var f = F(8f, FontStyle.Bold | FontStyle.Italic);
        var size = g.MeasureText(text, f);
        var r = new RectangleF(x, y, size.Width + 18, 19);
        using (var p = Slant(r, 6)) using (var b = new SolidBrush(Text)) g.FillPath(b, p);
        using (var p = Slant(new RectangleF(r.Right + 2, y, 9, 19), 6)) using (var b = new SolidBrush(Yellow)) g.FillPath(b, p);
        using var tb = new SolidBrush(Color.White);
        g.DrawText(text, f, tb, x + 9, y + 1.5f);
        return new RectangleF(x, y, r.Width + 13, r.Height);
    }

    /// <summary>Soft radial light (halo backdrops).</summary>
    public static void Glow(Graphics g, RectangleF r, Color c, int alpha)
    {
        using var path = new GraphicsPath();
        path.AddEllipse(r);
        using var b = new PathGradientBrush(path) { CenterColor = Alpha(c, alpha), SurroundColors = new[] { Alpha(c, 0) } };
        g.FillPath(b, path);
    }

    /// <summary>Small rounded label; returns its right edge.</summary>
    public static float Chip(Graphics g, string text, Font f, float x, float y, Color c, float maxWidth = 1000, bool solid = false)
    {
        var size = g.MeasureText(text, f);
        float w = Math.Min(size.Width + 14, maxWidth);
        var r = new RectangleF(x, y, w, size.Height + 4);
        using (var p = Slant(r, 5))
        {
            using var b = new SolidBrush(solid ? c : Alpha(c, 30));
            g.FillPath(b, p);
        }
        using var tb = new SolidBrush(solid ? Color.White : c);
        g.DrawText(text, f, tb, new RectangleF(r.X + 7, r.Y + 2, r.Width - 10, r.Height),
            new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap });
        return r.Right;
    }

    /// <summary>Airy background: sky gradient, big pale triangles, halo rings, dot grid.</summary>
    public static void Backdrop(Graphics g, RectangleF all)
    {
        using (var bg = new LinearGradientBrush(all, Color.FromArgb(250, 252, 255), Color.FromArgb(232, 242, 253), 90f))
            g.FillRectangle(bg, all);

        using (var tri = new SolidBrush(Color.FromArgb(36, Sky)))
        {
            g.FillPolygon(tri, new[] { new PointF(all.Right - 380, all.Y), new PointF(all.Right, all.Y), new PointF(all.Right, all.Y + 300) });
            g.FillPolygon(tri, new[] { new PointF(all.X, all.Bottom - 260), new PointF(all.X + 420, all.Bottom), new PointF(all.X, all.Bottom) });
        }
        using (var tri2 = new SolidBrush(Color.FromArgb(22, Ice)))
            g.FillPolygon(tri2, new[] { new PointF(all.Right - 220, all.Y), new PointF(all.Right, all.Y), new PointF(all.Right, all.Y + 150) });

        using (var ring = new Pen(Color.FromArgb(30, Ice), 1.5f))
        {
            g.DrawEllipse(ring, all.Right - 250, all.Bottom - 210, 300, 300);
            g.DrawEllipse(ring, all.Right - 210, all.Bottom - 170, 220, 220);
        }

        using var dot = new SolidBrush(Color.FromArgb(26, Text));
        for (float x = all.X + 12; x < all.X + 180; x += 12)
            for (float y = all.Y + 60; y < all.Y + 140; y += 12)
                g.FillRectangle(dot, x, y, 1.4f, 1.4f);
    }

    public static void Smooth(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
    }
}
