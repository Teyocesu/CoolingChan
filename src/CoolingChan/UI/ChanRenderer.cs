using System.Drawing.Drawing2D;
using CoolingChan.Brain;

namespace CoolingChan.UI;

/// <summary>
/// Draws Cooling-chan: an original chibi girl with icy hair, twin tails and a snowflake clip.
/// Pure vector (GDI+), so it scales from tray size to the dashboard portrait.
/// Coordinates below live in a 100×100 box.
/// </summary>
public static class ChanRenderer
{
    private static readonly Color HairLight = Color.FromArgb(214, 244, 255);
    private static readonly Color HairMid = Color.FromArgb(150, 214, 245);
    private static readonly Color HairDark = Color.FromArgb(86, 158, 214);
    private static readonly Color HairLine = Color.FromArgb(50, 104, 160);
    private static readonly Color Skin = Color.FromArgb(255, 236, 226);
    private static readonly Color SkinShade = Color.FromArgb(246, 210, 200);
    private static readonly Color Ink = Color.FromArgb(38, 48, 84);
    private static readonly Color IrisTop = Color.FromArgb(40, 90, 200);
    private static readonly Color IrisBottom = Color.FromArgb(96, 232, 255);
    private static readonly Color Blush = Color.FromArgb(110, 255, 120, 150);
    private static readonly Color Mouth = Color.FromArgb(196, 72, 96);

    /// <param name="blink">0 = eyes open, 1 = closed.</param>
    /// <param name="t">seconds, drives small idle motions.</param>
    public static void Draw(Graphics g, RectangleF r, Mood mood, float blink = 0, float t = 0)
    {
        if (ChanSprites.Available)
        {
            DrawSprite(g, r, mood, t);
            return;
        }
        var state = g.Save();
        Theme.Smooth(g);
        float s = Math.Min(r.Width, r.Height) / 100f;
        g.TranslateTransform(r.X + (r.Width - 100 * s) / 2, r.Y + (r.Height - 100 * s) / 2);
        g.ScaleTransform(s, s);

        float bob = mood == Mood.Panic ? MathF.Sin(t * 30) * 0.8f : MathF.Sin(t * 2.2f) * 0.6f;
        g.TranslateTransform(0, bob);

        DrawBackHair(g, t);
        DrawFace(g);
        DrawEyes(g, mood, blink);
        DrawMouth(g, mood, t);
        DrawBlush(g, mood);
        DrawBangs(g);
        DrawBrows(g, mood);
        DrawClip(g, t);
        DrawExtras(g, mood, t);

        g.Restore(state);
    }

    /// <summary>Full-body pose standing on the bottom of the rectangle; falls back to the face.</summary>
    /// <param name="lift">extra vertical offset in logical px (her hop when she speaks)</param>
    /// <param name="alpha">0..1, used to cross-fade between moods</param>
    public static void DrawBody(Graphics g, RectangleF r, Mood mood, float blink = 0, float t = 0, float lift = 0, float alpha = 1)
    {
        float scale = g.Transform.Elements[0];
        var bmp = ChanSprites.BodiesAvailable ? ChanSprites.GetBody(mood, (int)Math.Round(r.Height * scale)) : null;
        if (bmp == null) { Draw(g, r, mood, blink, t); return; }
        float h = r.Height, w = bmp.Width / scale;
        float bob = mood == Mood.Panic ? MathF.Abs(MathF.Sin(t * 9)) * -5f : MathF.Sin(t * 2.0f) * 2.2f;
        var dest = new RectangleF(r.X + (r.Width - w) / 2, r.Y + bob + lift, w, h);
        var state = g.Save();
        if (alpha >= 0.999f)
        {
            // the sprite is pre-scaled to exactly this size: copy it 1:1 at a whole-pixel position
            // instead of resampling it every frame (several times cheaper, same look)
            var pts = new[] { dest.Location };
            g.Transform.TransformPoints(pts);
            g.ResetTransform();
            g.DrawImageUnscaled(bmp, (int)MathF.Round(pts[0].X), (int)MathF.Round(pts[0].Y));
        }
        else if (alpha > 0.001f)
        {
            // cross-fading between moods (a fraction of a second): needs the alpha blend
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
            using var attrs = new System.Drawing.Imaging.ImageAttributes();
            attrs.SetColorMatrix(new System.Drawing.Imaging.ColorMatrix { Matrix33 = alpha });
            g.DrawImage(bmp, Rectangle.Round(dest), 0, 0, bmp.Width, bmp.Height, GraphicsUnit.Pixel, attrs);
        }
        g.Restore(state);
    }

    private static void DrawSprite(Graphics g, RectangleF r, Mood mood, float t)
    {
        // pixel size on screen (the dashboard draws through a DPI scale transform)
        float scale = g.Transform.Elements[0];
        int px = (int)Math.Round(Math.Min(r.Width, r.Height) * scale);
        var bmp = ChanSprites.Get(mood, px);
        if (bmp == null) return;
        float bob = mood == Mood.Panic ? MathF.Sin(t * 30) * 0.012f : MathF.Sin(t * 2.2f) * 0.008f;
        float side = Math.Min(r.Width, r.Height);
        var dest = new RectangleF(r.X + (r.Width - side) / 2, r.Y + (r.Height - side) / 2 + bob * side, side, side);
        var state = g.Save();
        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
        g.DrawImage(bmp, dest);
        g.Restore(state);
    }

    // ---------------------------------------------------------------------------------

    private static void DrawBackHair(Graphics g, float t)
    {
        using var pen = new Pen(HairLine, 1.4f) { LineJoin = LineJoin.Round };

        // twin tails swinging a little
        float sw = MathF.Sin(t * 1.6f) * 1.5f;
        foreach (int side in new[] { -1, 1 })
        {
            using var tail = new GraphicsPath();
            float x = 50 + side * 36;
            tail.AddBezier(x - side * 4, 30, x + side * 12 + sw, 44, x + side * 10 + sw, 70, x + side * 2 + sw, 92);
            tail.AddBezier(x + side * 2 + sw, 92, x - side * 4 + sw, 76, x - side * 6, 56, x - side * 8, 40);
            tail.CloseFigure();
            using var br = new LinearGradientBrush(new RectangleF(x - 14, 28, 28, 66), HairMid, HairDark, 90f);
            g.FillPath(br, tail);
            g.DrawPath(pen, tail);
            // scrunchie
            using var band = new SolidBrush(Theme.IceDeep);
            g.FillEllipse(band, x - side * 6 - 4, 31, 8, 7);
        }

        using var back = new GraphicsPath();
        back.AddEllipse(13, 8, 74, 78);
        using var bb = new LinearGradientBrush(new RectangleF(13, 8, 74, 78), HairMid, HairDark, 90f);
        g.FillPath(bb, back);
        g.DrawPath(pen, back);
    }

    private static void DrawFace(Graphics g)
    {
        using var face = new GraphicsPath();
        face.AddBezier(22, 44, 21, 70, 36, 86, 50, 87);
        face.AddBezier(50, 87, 64, 86, 79, 70, 78, 44);
        face.AddBezier(78, 44, 76, 22, 24, 22, 22, 44);
        face.CloseFigure();
        using var br = new LinearGradientBrush(new RectangleF(20, 24, 60, 64), Skin, SkinShade, 90f);
        g.FillPath(br, face);
        using var pen = new Pen(Color.FromArgb(214, 160, 150), 1f);
        g.DrawPath(pen, face);
    }

    private static void DrawBangs(Graphics g)
    {
        using var bangs = new GraphicsPath();
        bangs.AddBezier(16, 52, 12, 20, 34, 6, 50, 7);
        bangs.AddBezier(50, 7, 68, 6, 90, 20, 84, 52);
        // jagged strands across the forehead, right to left
        bangs.AddLine(84, 52, 78, 34);
        bangs.AddLine(78, 34, 73, 41);
        bangs.AddLine(73, 41, 66, 26);
        bangs.AddLine(66, 26, 59, 38);
        bangs.AddLine(59, 38, 52, 25);
        bangs.AddLine(52, 25, 45, 38);
        bangs.AddLine(45, 38, 38, 26);
        bangs.AddLine(38, 26, 31, 41);
        bangs.AddLine(31, 41, 26, 33);
        bangs.AddLine(26, 33, 16, 52);
        bangs.CloseFigure();
        using var br = new LinearGradientBrush(new RectangleF(12, 5, 76, 48), HairLight, HairMid, 90f);
        g.FillPath(br, bangs);
        using var pen = new Pen(HairLine, 1.4f) { LineJoin = LineJoin.Round };
        g.DrawPath(pen, bangs);

        // shine band
        using var shine = new Pen(Color.FromArgb(200, 255, 255, 255), 2.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawArc(shine, 26, 13, 48, 26, 200, 50);
        g.DrawArc(shine, 26, 13, 48, 26, 268, 22);

        // ahoge
        using var ahoge = new GraphicsPath();
        ahoge.AddBezier(50, 8, 46, -2, 56, -6, 60, 0);
        ahoge.AddBezier(60, 0, 55, -2, 52, 2, 52, 8);
        ahoge.CloseFigure();
        g.FillPath(br, ahoge);
        g.DrawPath(pen, ahoge);
    }

    private static void DrawClip(Graphics g, float t)
    {
        var state = g.Save();
        g.TranslateTransform(76, 26);
        g.RotateTransform(t * 12 % 360);
        using var pen = new Pen(Color.White, 2.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        using var glow = new Pen(Theme.Ice, 4f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        for (int i = 0; i < 6; i++)
        {
            float a = i * MathF.PI / 3;
            var p = new PointF(MathF.Cos(a) * 6, MathF.Sin(a) * 6);
            g.DrawLine(glow, 0, 0, p.X, p.Y);
        }
        for (int i = 0; i < 6; i++)
        {
            float a = i * MathF.PI / 3;
            float cx = MathF.Cos(a), sy = MathF.Sin(a);
            g.DrawLine(pen, 0, 0, cx * 6, sy * 6);
            // little branches
            var m = new PointF(cx * 3.6f, sy * 3.6f);
            float b = a + 0.9f, c = a - 0.9f;
            g.DrawLine(pen, m.X, m.Y, m.X + MathF.Cos(b) * 1.8f, m.Y + MathF.Sin(b) * 1.8f);
            g.DrawLine(pen, m.X, m.Y, m.X + MathF.Cos(c) * 1.8f, m.Y + MathF.Sin(c) * 1.8f);
        }
        g.Restore(state);
    }

    private static void DrawEyes(Graphics g, Mood mood, float blink)
    {
        if (mood == Mood.Sleepy) blink = 1;
        foreach (float cx in new[] { 37f, 63f })
        {
            if (mood == Mood.Panic) { DrawPanicEye(g, cx); continue; }
            if (blink > 0.85f) { DrawClosedEye(g, cx, mood == Mood.Sleepy); continue; }

            float open = 1 - blink;
            float h = 20 * open, w = 14.5f;
            float top = 58 - h / 2;
            if (mood == Mood.Focused) { top += 2.5f; h -= 2.5f; }  // determined, slightly narrowed
            var eye = new RectangleF(cx - w / 2, top, w, Math.Max(h, 1));

            using (var white = new SolidBrush(Color.White)) g.FillEllipse(white, eye);
            using (var iris = new LinearGradientBrush(new RectangleF(eye.X, eye.Y - 1, eye.Width, eye.Height + 2), IrisTop, IrisBottom, 90f))
                g.FillEllipse(iris, eye.X + 1, eye.Y + 0.5f, eye.Width - 2, eye.Height - 1);
            using (var pupil = new SolidBrush(Ink))
                g.FillEllipse(pupil, cx - 2.8f, eye.Y + eye.Height * 0.35f, 5.6f, eye.Height * 0.42f);
            using (var hl = new SolidBrush(Color.White))
            {
                g.FillEllipse(hl, cx - 4.5f, eye.Y + eye.Height * 0.16f, 4.4f, Math.Max(eye.Height * 0.26f, 0.5f));
                g.FillEllipse(hl, cx + 1.5f, eye.Y + eye.Height * 0.62f, 2.2f, Math.Max(eye.Height * 0.14f, 0.5f));
            }
            // upper lash line
            using var lash = new Pen(Ink, 2.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawArc(lash, eye.X - 1, eye.Y, eye.Width + 2, eye.Height, 195, 150);
            if (mood == Mood.Focused) g.DrawLine(lash, eye.X - 1, eye.Y + 1.5f, eye.Right + 1, eye.Y + 1.5f);
        }
    }

    private static void DrawClosedEye(Graphics g, float cx, bool sleepy)
    {
        using var pen = new Pen(Ink, 2.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        if (sleepy) g.DrawArc(pen, cx - 6, 54, 12, 8, 10, 160);   // relaxed ‿
        else g.DrawArc(pen, cx - 6, 56, 12, 6, 190, 160);          // blink ⌒
    }

    private static void DrawPanicEye(Graphics g, float cx)
    {
        using var pen = new Pen(Ink, 2.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        float dir = cx < 50 ? 1 : -1; // > <
        g.DrawLines(pen, new[] { new PointF(cx - 5 * dir, 53), new PointF(cx + 4 * dir, 58), new PointF(cx - 5 * dir, 63) });
    }

    private static void DrawBrows(Graphics g, Mood mood)
    {
        using var pen = new Pen(HairLine, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        switch (mood)
        {
            case Mood.Focused:   // angled down toward the centre
                g.DrawLine(pen, 31, 45, 42, 48); g.DrawLine(pen, 69, 45, 58, 48); break;
            case Mood.Worried:
            case Mood.Panic:     // raised inner ends
                g.DrawLine(pen, 31, 47, 42, 44); g.DrawLine(pen, 69, 47, 58, 44); break;
        }
    }

    private static void DrawMouth(Graphics g, Mood mood, float t)
    {
        using var pen = new Pen(Mouth, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        switch (mood)
        {
            case Mood.Happy:
                g.DrawArc(pen, 45, 70, 10, 6, 10, 160);
                break;
            case Mood.Sleepy:
                using (var b = new SolidBrush(Mouth)) g.FillEllipse(b, 48, 73, 4, 3);
                break;
            case Mood.Focused:
                g.DrawLine(pen, 46.5f, 74, 53.5f, 74);
                break;
            case Mood.Worried:
                g.DrawBezier(pen, 45, 75, 47.5f, 72.5f, 50, 76.5f, 52.5f, 73.5f);
                g.DrawLine(pen, 52.5f, 73.5f, 55, 75);
                break;
            case Mood.Panic:
                float open = 5 + MathF.Abs(MathF.Sin(t * 14)) * 2;
                using (var b = new SolidBrush(Mouth)) g.FillEllipse(b, 46, 71, 8, open);
                break;
        }
    }

    private static void DrawBlush(Graphics g, Mood mood)
    {
        int a = mood == Mood.Panic ? 170 : mood == Mood.Sleepy ? 70 : 110;
        using var b = new SolidBrush(Color.FromArgb(a, Blush));
        g.FillEllipse(b, 25, 66, 11, 5);
        g.FillEllipse(b, 64, 66, 11, 5);
    }

    private static void DrawExtras(Graphics g, Mood mood, float t)
    {
        if (mood is Mood.Worried or Mood.Panic)
        {
            float y = 38 + (t * 8 % 10);
            using var drop = new GraphicsPath();
            drop.AddBezier(84, y, 80, y + 6, 80, y + 10, 84, y + 10);
            drop.AddBezier(84, y + 10, 88, y + 10, 88, y + 6, 84, y);
            using var b = new SolidBrush(Color.FromArgb(220, 140, 220, 255));
            g.FillPath(b, drop);
            using var p = new Pen(Color.FromArgb(70, 140, 200), 0.8f);
            g.DrawPath(p, drop);
        }
        if (mood == Mood.Sleepy)
        {
            using var f = new Font(Theme.Family, 9, FontStyle.Bold, GraphicsUnit.Pixel);
            using var b = new SolidBrush(Color.FromArgb(220, Theme.Ice));
            float k = t % 3;
            g.DrawString("z", f, b, 84, 22 - k * 2);
            using var f2 = new Font(Theme.Family, 12, FontStyle.Bold, GraphicsUnit.Pixel);
            g.DrawString("Z", f2, b, 90, 10 - k * 2);
        }
    }

    /// <summary>Renders the face into a bitmap (app icon, tray, previews).</summary>
    public static Bitmap Render(int size, Mood mood, float blink = 0, float t = 0)
    {
        var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Transparent);
        Draw(g, new RectangleF(0, 0, size, size), mood, blink, t);
        return bmp;
    }
}
