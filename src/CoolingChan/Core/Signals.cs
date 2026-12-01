using System.Security.AccessControl;
using System.Security.Principal;

namespace CoolingChan.Core;

/// <summary>
/// Named events the running (elevated) instance listens to: "show" raises the dashboard,
/// "exit" shuts down cleanly (fans back to Auto). They carry a medium integrity label and an
/// ACL for the current user, so a normal non-elevated process (a shortcut, an updater,
/// "CoolingChan.exe --exit") can signal them without UAC.
/// </summary>
public static class Signals
{
    /// <summary>".Demo" for a --demo instance, so it never answers for the real controller (#5).</summary>
    public static string Suffix { get; set; } = "";
    public static string Show => @"Local\CoolingChan.Show" + Suffix;
    public static string Exit => @"Local\CoolingChan.Exit" + Suffix;

    public static EventWaitHandle Create(string name)
    {
        string user = WindowsIdentity.GetCurrent().User!.Value;
        var security = new EventWaitHandleSecurity();
        // full access for the user, SYSTEM and admins; medium label so non-elevated callers may signal
        security.SetSecurityDescriptorSddlForm($"D:(A;;0x1F0003;;;{user})(A;;0x1F0003;;;SY)(A;;0x1F0003;;;BA)S:(ML;;NW;;;ME)",
            AccessControlSections.Access);
        try
        {
            var h = EventWaitHandleAcl.Create(false, EventResetMode.AutoReset, name, out _, security);
            TryLowerLabel(h);
            return h;
        }
        catch
        {
            return new EventWaitHandle(false, EventResetMode.AutoReset, name);
        }
    }

    /// <summary>Signals a running instance; false when none is listening.</summary>
    public static bool Send(string name)
    {
        try
        {
            if (!EventWaitHandle.TryOpenExisting(name, out var h)) return false;
            using (h) return h.Set();
        }
        catch { return false; }
    }

    // An elevated creator stamps the object with a High integrity label, which blocks medium
    // processes from signalling it ("no write up"). Re-label it Medium.
    private static void TryLowerLabel(EventWaitHandle h)
    {
        try
        {
            if (!ConvertStringSecurityDescriptorToSecurityDescriptor("S:(ML;;NW;;;ME)", 1, out var sd, out _)) return;
            try
            {
                if (GetSecurityDescriptorSacl(sd, out bool present, out var sacl, out _) && present)
                    SetSecurityInfo(h.SafeWaitHandle.DangerousGetHandle(), 6 /* SE_KERNEL_OBJECT */,
                        0x10 /* LABEL_SECURITY_INFORMATION */, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, sacl);
            }
            finally { LocalFree(sd); }
        }
        catch { }
    }

    [System.Runtime.InteropServices.DllImport("advapi32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(string sddl, int revision, out IntPtr sd, out uint size);

    [System.Runtime.InteropServices.DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetSecurityDescriptorSacl(IntPtr sd, out bool present, out IntPtr sacl, out bool defaulted);

    [System.Runtime.InteropServices.DllImport("advapi32.dll", SetLastError = true)]
    private static extern uint SetSecurityInfo(IntPtr handle, int type, uint info, IntPtr owner, IntPtr group, IntPtr dacl, IntPtr sacl);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr mem);
}
