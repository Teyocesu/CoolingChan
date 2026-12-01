using System.Runtime.InteropServices;

namespace CoolingChan.Hardware;

/// <summary>Whole-CPU load from GetSystemTimes: a single syscall, no performance counters.</summary>
public sealed class CpuLoadMeter
{
    private ulong _idle, _kernel, _user;

    public float Sample()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user)) return 0;
        ulong i = idle.Value, k = kernel.Value, u = user.Value;
        ulong di = i - _idle, total = (k - _kernel) + (u - _user); // kernel time includes idle
        bool first = _idle == 0;
        _idle = i; _kernel = k; _user = u;
        if (first || total == 0) return 0;
        return Math.Clamp(100f * (total - di) / total, 0, 100);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint Low, High;
        public ulong Value => ((ulong)High << 32) | Low;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out FileTime idle, out FileTime kernel, out FileTime user);
}
