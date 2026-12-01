using System.Text.Json;
using CoolingChan.Brain;

namespace CoolingChan.Core;

public enum ControlMode
{
    CoolingChan, // she decides
    Auto,        // firmware decides
    Max,
    Manual,
}

public sealed class Settings
{
    public ControlMode Control { get; set; } = ControlMode.CoolingChan;
    public Personality Personality { get; set; } = Personality.Balanced;
    /// <summary>Laptop profile to apply at start; null = leave whatever the firmware has.</summary>
    public CoolingChan.Hardware.PerfMode? PerfMode { get; set; }
    public int ManualCpu { get; set; } = 60;
    public int ManualGpu { get; set; } = 60;
    public bool ShowStrip { get; set; } = true;
    public bool ShowTrayTemps { get; set; } = true;
    public bool ChatBubbles { get; set; } = true;
    /// <summary>The keyboard's NitroSense key raises Cooling-chan (and closes the NitroSense window).</summary>
    public bool NitroKeyOpensChan { get; set; } = true;
    public int? StripX { get; set; }
    public int? StripY { get; set; }
    public string Language { get; set; } = "auto"; // auto | es | en
    public int PollSeconds { get; set; } = 2;

    /// <summary>Repairs values a hand-edited or old settings file may carry.</summary>
    public void Normalize()
    {
        // a zero or negative period turns System.Threading.Timer into a one-shot (#9)
        PollSeconds = PollSeconds < 1 ? 2 : Math.Min(PollSeconds, 60);
        ManualCpu = Math.Clamp(ManualCpu, 0, 100);
        ManualGpu = Math.Clamp(ManualGpu, 0, 100);
        if (Language is not ("auto" or "es" or "en")) Language = "auto";
    }

    // ---- persistence --------------------------------------------------------------
    public static string Folder { get; internal set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CoolingChan");

    /// <summary>Prefix for file names, e.g. "demo-" so demo mode never touches real learned data.</summary>
    public static string FilePrefix { get; set; } = "";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static T Load<T>(string file) where T : new()
    {
        try
        {
            string path = Path.Combine(Folder, FilePrefix + file);
            if (File.Exists(path))
                return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json) ?? new T();
        }
        catch { /* corrupt file: start fresh */ }
        return new T();
    }

    public static void Save<T>(string file, T value)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            string path = Path.Combine(Folder, FilePrefix + file), tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(value, Json));
            File.Move(tmp, path, overwrite: true);
        }
        catch { /* never crash over a settings write */ }
    }
}
