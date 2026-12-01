using System.Reflection;
using CoolingChan.Brain;

namespace CoolingChan.UI;

/// <summary>
/// Optional bitmap portraits (Assets/chan/{mood}.png, embedded at build time).
/// When present they replace the vector face; the vector renderer stays as a fallback.
/// Scaled copies are cached per size so repaints stay cheap.
/// </summary>
public static class ChanSprites
{
    private static readonly Dictionary<Mood, Bitmap> Originals = Load("");
    private static readonly Dictionary<Mood, Bitmap> Bodies = Load("body_");
    private static readonly Dictionary<(Mood, int), Bitmap> Cache = new();
    private static readonly Dictionary<(Mood, int), Bitmap> BodyCache = new();

    public static bool Available => Originals.Count == Enum.GetValues<Mood>().Length;
    public static bool BodiesAvailable => Bodies.Count == Enum.GetValues<Mood>().Length;

    private static Dictionary<Mood, Bitmap> Load(string prefix)
    {
        var result = new Dictionary<Mood, Bitmap>();
        var asm = Assembly.GetExecutingAssembly();
        foreach (var mood in Enum.GetValues<Mood>())
        {
            using var stream = asm.GetManifestResourceStream($"CoolingChan.chan.{prefix}{mood.ToString().ToLowerInvariant()}.png");
            if (stream != null) result[mood] = new Bitmap(stream);
        }
        return result;
    }

    /// <summary>Full-body pose pre-scaled to the given pixel height (width follows the aspect).</summary>
    public static Bitmap? GetBody(Mood mood, int height)
    {
        if (!Bodies.TryGetValue(mood, out var src) || height <= 0) return null;
        height = Math.Min(height, 1024);
        if (BodyCache.TryGetValue((mood, height), out var hit)) return hit;
        int width = Math.Max(1, (int)Math.Round(src.Width * (double)height / src.Height));
        var bmp = new Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            Theme.Smooth(g);
            g.DrawImage(src, 0, 0, width, height);
        }
        if (BodyCache.Count > 20) BodyCache.Clear();
        BodyCache[(mood, height)] = bmp;
        return bmp;
    }

    /// <summary>High-quality pre-scaled sprite that fits a square of the given pixel size.</summary>
    public static Bitmap? Get(Mood mood, int size)
    {
        if (!Originals.TryGetValue(mood, out var src) || size <= 0) return null;
        size = Math.Min(size, 512);
        if (Cache.TryGetValue((mood, size), out var hit)) return hit;

        float k = Math.Min((float)size / src.Width, (float)size / src.Height);
        var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            Theme.Smooth(g);
            float w = src.Width * k, h = src.Height * k;
            g.DrawImage(src, (size - w) / 2, (size - h) / 2, w, h);
        }
        if (Cache.Count > 40) Cache.Clear();
        Cache[(mood, size)] = bmp;
        return bmp;
    }
}
