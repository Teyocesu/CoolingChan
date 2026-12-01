using System.Management;

namespace CoolingChan.Hardware;

/// <summary>
/// Talks to the "AcerGamingFunction" WMI class (root\WMI), the same interface NitroSense
/// and PredatorSense use. Bit layouts follow the Linux acer-wmi driver
/// (drivers/platform/x86/acer-wmi.c) and were verified on an Acer Nitro AN17-41.
/// Requires administrator rights.
/// </summary>
public sealed class AcerWmi : IFanHardware
{
    // GetGamingSysInfo (method 5): command in bits 0-7, sensor id in bits 8-15.
    private const uint CmdSensorReading = 0x0001;
    private const int SensorCpuTemp = 0x01;
    private const int SensorCpuFan = 0x02;
    private const int SensorSysTemp = 0x03;
    private const int SensorGpuFan = 0x06;
    private const int SensorGpuTemp = 0x0A;

    // SetGamingFanBehavior (method 14): fan bitmap in bits 0-15, mode byte in bits 16-23.
    private const ulong FanBitCpu = 1 << 0;
    private const ulong FanBitGpu = 1 << 3;

    // SetGamingFanSpeed (method 16): fan id in bits 0-7, percent (0-100) in bits 8-15.
    private const ulong FanIdCpu = 0x01;
    private const ulong FanIdGpu = 0x04;

    // Get/SetGamingMiscSetting (methods 23/22): setting index in bits 0-7, value in bits 8-15.
    private const uint MiscSupportedProfiles = 0x0A; // bitmap of PerfMode values (flagged unreliable on some models)
    private const uint MiscPlatformProfile = 0x0B;

    private static readonly PerfMode[] UiOrder = { PerfMode.Eco, PerfMode.Quiet, PerfMode.Balanced, PerfMode.Performance, PerfMode.Turbo };

    private readonly ManagementObject _obj;
    private IReadOnlyList<PerfMode>? _supported;
    private readonly CpuLoadMeter _cpuLoad = new();

    public string Name => "Acer WMI";

    private AcerWmi(ManagementObject obj) => _obj = obj;

    /// <summary>Returns null when the interface is missing or access is denied.</summary>
    public static AcerWmi? TryOpen(out string? error)
    {
        error = null;
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT * FROM AcerGamingFunction");
            foreach (ManagementObject o in searcher.Get())
            {
                var wmi = new AcerWmi(o);
                wmi.ReadSensor(SensorCpuTemp); // smoke test
                return wmi;
            }
            error = "AcerGamingFunction WMI class not found.";
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }
        return null;
    }

    // CPU temperature is mandatory; the rest may be unavailable (e.g. the dGPU powered down)
    // and must not make the whole sample fail.
    public SensorSample Read() => new(
        DateTime.Now,
        ReadSensor(SensorCpuTemp),
        ReadOptional(SensorGpuTemp),
        ReadOptional(SensorSysTemp),
        ReadOptional(SensorCpuFan),
        ReadOptional(SensorGpuFan),
        _cpuLoad.Sample());

    private int ReadOptional(int sensor)
    {
        try { return ReadSensor(sensor); }
        catch { return 0; } // any failure of an optional channel (WMI errors included) (#7)
    }

    public void SetMode(FanMode mode)
    {
        ulong m = (ulong)mode;
        ulong modeByte = (m & 0b11) | ((m & 0b11) << 6); // CPU bits 1:0, GPU bits 7:6
        ulong input = (FanBitCpu | FanBitGpu) | (modeByte << 16);
        Invoke("SetGamingFanBehavior", input);
    }

    public void SetSpeed(int cpuPercent, int gpuPercent)
    {
        Invoke("SetGamingFanSpeed", FanIdCpu | ((ulong)Math.Clamp(cpuPercent, 0, 100) << 8));
        Invoke("SetGamingFanSpeed", FanIdGpu | ((ulong)Math.Clamp(gpuPercent, 0, 100) << 8));
    }

    public IReadOnlyList<PerfMode> SupportedModes => _supported ??= DetectModes();

    private IReadOnlyList<PerfMode> DetectModes()
    {
        try
        {
            ulong r = Invoke("GetGamingMiscSetting", MiscSupportedProfiles, asUInt32: true);
            uint bits = (uint)((r >> 8) & 0xFF);
            if ((r & 0xFF) == 0 && bits != 0)
                return UiOrder.Where(m => (bits & (1u << (int)m)) != 0).ToArray();
        }
        catch { }
        return new[] { PerfMode.Quiet, PerfMode.Balanced, PerfMode.Performance, PerfMode.Turbo };
    }

    public PerfMode? GetPerfMode()
    {
        ulong r = Invoke("GetGamingMiscSetting", MiscPlatformProfile, asUInt32: true);
        if ((r & 0xFF) != 0) return null;
        int v = (int)((r >> 8) & 0xFF);
        return Enum.IsDefined(typeof(PerfMode), v) ? (PerfMode)v : null;
    }

    public void SetPerfMode(PerfMode mode)
    {
        ulong r = Invoke("SetGamingMiscSetting", MiscPlatformProfile | ((ulong)mode << 8));
        if ((r & 0xFF) != 0) throw new IOException($"SetGamingMiscSetting returned status {r & 0xFF}");
    }

    private int ReadSensor(int sensor)
    {
        ulong r = Invoke("GetGamingSysInfo", CmdSensorReading | ((uint)sensor << 8), asUInt32: true);
        if ((r & 0xFF) != 0) throw new IOException($"Sensor 0x{sensor:X2} returned status {r & 0xFF}");
        return (int)((r >> 8) & 0xFFFF);
    }

    private ulong Invoke(string method, ulong input, bool asUInt32 = false)
    {
        lock (_obj) // polling thread and UI (mode buttons) may call at the same time
        {
            using var inParams = _obj.GetMethodParameters(method);
            inParams["gmInput"] = asUInt32 ? (uint)input : input;
            using var outParams = _obj.InvokeMethod(method, inParams, null);
            return Convert.ToUInt64(outParams["gmOutput"]);
        }
    }

    public void Dispose() => _obj.Dispose();
}
