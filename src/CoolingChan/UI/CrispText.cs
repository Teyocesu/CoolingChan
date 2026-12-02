namespace CoolingChan.UI;

/// <summary>
/// Text drawing used by every painted surface. GDI+ with full (horizontal and vertical)
/// grayscale antialiasing and no grid fitting: GDI ClearType looked jagged on bold italics and
/// AntiAliasGridFit looked smeared at small sizes. Works on transparent bitmaps too.
/// </summary>
public static class CrispText
{
    private static readonly StringFormat Point = CreatePointFormat();

    private static StringFormat CreatePointFormat()
    {
        var f = (StringFormat)StringFormat.GenericDefault.Clone();
        f.FormatFlags |= StringFormatFlags.NoClip;
        return f;
    }

    private static T With<T>(Graphics g, Func<T> draw)
    {
        var hint = g.TextRenderingHint;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
        try { return draw(); }
        finally { g.TextRenderingHint = hint; }
    }

    public static void DrawText(this Graphics g, string s, Font f, Brush b, float x, float y) =>
        g.DrawText(s, f, b, new PointF(x, y));

    public static void DrawText(this Graphics g, string s, Font f, Brush b, PointF at) =>
        With(g, () => { g.DrawString(s, f, b, at, Point); return 0; });

    public static void DrawText(this Graphics g, string s, Font f, Brush b, RectangleF r) =>
        With(g, () => { g.DrawString(s, f, b, r); return 0; });

    public static void DrawText(this Graphics g, string s, Font f, Brush b, RectangleF r, StringFormat? fmt) =>
        With(g, () => { if (fmt != null) g.DrawString(s, f, b, r, fmt); else g.DrawString(s, f, b, r); return 0; });

    /// <summary>
    /// How far right of the start of s, drawn at a point, character <paramref name="index"/>
    /// begins: drawing s[index..] that much to the right lands its glyphs where they were.
    /// </summary>
    public static float CharOffset(this Graphics g, string s, Font f, int index) =>
        index <= 0 ? 0 : With(g, () =>
        {
            using var fmt = (StringFormat)Point.Clone();
            fmt.SetMeasurableCharacterRanges(new[] { new CharacterRange(0, 1), new CharacterRange(index, 1) });
            var regions = g.MeasureCharacterRanges(s, f, new RectangleF(0, 0, 1000, 1000), fmt);
            float offset = regions[1].GetBounds(g).Left - regions[0].GetBounds(g).Left;
            foreach (var r in regions) r.Dispose();
            return offset;
        });

    /// <summary>Size in logical units, measured with the same settings that draw it.</summary>
    public static SizeF MeasureText(this Graphics g, string s, Font f, int maxWidth = 0) =>
        With(g, () => maxWidth > 0 ? g.MeasureString(s, f, maxWidth) : g.MeasureString(s, f));
}
