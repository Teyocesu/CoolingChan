namespace CoolingChan.UI;

/// <summary>
/// Typewriter text for Cooling-chan's messages. The full message is broken into lines first, so
/// revealing it letter by letter never makes a half-typed word jump to the next line.
/// </summary>
public static class TypeText
{
    /// <summary>Characters per second she "types".</summary>
    public const float Speed = 46f;

    /// <summary>Word-wraps text into at most maxLines lines (the last one ends in "…" if cut).</summary>
    public static List<string> Wrap(Graphics g, string text, Font font, float width, int maxLines = 3)
    {
        var lines = new List<string>();
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string line = "";
        for (int i = 0; i < words.Length; i++)
        {
            string attempt = line.Length == 0 ? words[i] : line + " " + words[i];
            if (line.Length > 0 && g.MeasureText(attempt, font).Width > width)
            {
                lines.Add(line);
                line = words[i];
                if (lines.Count == maxLines)
                {
                    // out of room: end the last line with an ellipsis
                    string last = lines[^1];
                    while (last.Length > 1 && g.MeasureText(last + "…", font).Width > width) last = last[..^1];
                    lines[^1] = last.TrimEnd() + "…";
                    return lines;
                }
            }
            else line = attempt;
        }
        if (line.Length > 0) lines.Add(line);
        return lines;
    }

    public static int Length(List<string> lines) => lines.Sum(l => l.Length);

    /// <summary>Draws the first `shown` characters of the wrapped lines, vertically centred in r.</summary>
    public static void Draw(Graphics g, List<string> lines, Font font, Brush brush, RectangleF r, int shown, float lineHeight)
    {
        float y = r.Y + (r.Height - lines.Count * lineHeight) / 2;
        foreach (var line in lines)
        {
            if (shown <= 0) break;
            string part = shown >= line.Length ? line : line[..shown];
            g.DrawText(part, font, brush, r.X, y);
            shown -= line.Length;
            y += lineHeight;
        }
    }

    /// <summary>Three dots bouncing one after another: "she is typing".</summary>
    public static void Dots(Graphics g, float cx, float cy, float t, Color color, float alpha = 1)
    {
        using var b = new SolidBrush(Color.FromArgb((int)(255 * alpha), color));
        for (int i = 0; i < 3; i++)
        {
            float phase = t * 7.5f - i * 0.9f;
            float lift = MathF.Max(0, MathF.Sin(phase)) * 3.2f;
            float size = 5.2f + MathF.Max(0, MathF.Sin(phase)) * 0.8f;
            g.FillEllipse(b, cx + (i - 1) * 9 - size / 2, cy - lift - size / 2, size, size);
        }
    }
}
