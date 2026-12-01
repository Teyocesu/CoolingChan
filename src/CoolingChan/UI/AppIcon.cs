using CoolingChan.Brain;

namespace CoolingChan.UI;

/// <summary>Window/app icon rendered from the vector face, plus an .ico exporter used at build time.</summary>
public static class AppIcon
{
    private static Icon? _icon;

    public static Icon Get()
    {
        if (_icon != null) return _icon;
        try
        {
            _icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? Application.ExecutablePath);
        }
        catch { }
        if (_icon == null)
        {
            using var bmp = ChanRenderer.Render(64, Mood.Happy);
            _icon = Icon.FromHandle(bmp.GetHicon());
        }
        return _icon;
    }

    /// <summary>Writes a multi-size PNG-compressed .ico (16…256 px).</summary>
    public static void Export(string path)
    {
        int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 128, 256 };
        var images = sizes.Select(s =>
        {
            using var bmp = ChanRenderer.Render(s, Mood.Happy);
            using var ms = new MemoryStream();
            bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
            return ms.ToArray();
        }).ToArray();

        using var fs = File.Create(path);
        using var w = new BinaryWriter(fs);
        w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
        int offset = 6 + 16 * sizes.Length;
        for (int i = 0; i < sizes.Length; i++)
        {
            w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
            w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
            w.Write((byte)0); w.Write((byte)0);
            w.Write((short)1); w.Write((short)32);
            w.Write(images[i].Length); w.Write(offset);
            offset += images[i].Length;
        }
        foreach (var img in images) w.Write(img);
    }

    /// <summary>Saves a sheet with every mood (used for the README).</summary>
    public static void ExportMoodSheet(string path, int size = 160)
    {
        var moods = Enum.GetValues<Mood>();
        using var bmp = new Bitmap(size * moods.Length, size);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Transparent);
        for (int i = 0; i < moods.Length; i++)
            ChanRenderer.Draw(g, new RectangleF(i * size, 0, size, size), moods[i], 0, 0.7f);
        bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
    }
}
