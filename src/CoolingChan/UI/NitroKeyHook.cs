using System.Diagnostics;
using System.Runtime.InteropServices;

namespace CoolingChan.UI;

/// <summary>
/// Repurposes the keyboard's NitroSense key. Acer's service handles that key by bringing the
/// (always resident) NitroSense window to the front, so instead of decoding the key we listen
/// for that window becoming the foreground window, close it the polite way (WM_CLOSE, like its
/// own X button, the process keeps running) and raise Cooling-chan.
///
/// Uses an out-of-context WinEvent hook: Windows calls us only when the foreground window
/// changes, so it costs nothing while idle. Must be created on the UI thread.
/// </summary>
public sealed class NitroKeyHook : IDisposable
{
    private const uint EventSystemForeground = 0x0003;
    private const uint WineventOutOfContext = 0x0000;
    private const int WmClose = 0x0010;

    private readonly WinEventProc _proc; // keep the delegate alive while hooked
    private readonly IntPtr _hook;
    private readonly Func<bool> _enabled;

    public event Action? Triggered;

    public NitroKeyHook(Func<bool> enabled)
    {
        _enabled = enabled;
        _proc = OnForeground;
        _hook = SetWinEventHook(EventSystemForeground, EventSystemForeground, IntPtr.Zero, _proc, 0, 0, WineventOutOfContext);
    }

    private void OnForeground(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (hwnd == IntPtr.Zero || !_enabled()) return;
        try
        {
            GetWindowThreadProcessId(hwnd, out uint pid);
            using var p = Process.GetProcessById((int)pid);
            if (!p.ProcessName.Equals("NitroSense", StringComparison.OrdinalIgnoreCase)) return;
            PostMessage(hwnd, WmClose, IntPtr.Zero, IntPtr.Zero);
            Triggered?.Invoke();
        }
        catch { /* process vanished between the event and the lookup */ }
    }

    public void Dispose()
    {
        if (_hook != IntPtr.Zero) UnhookWinEvent(_hook);
    }

    private delegate void WinEventProc(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint pid, uint thread, uint flags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);
}
