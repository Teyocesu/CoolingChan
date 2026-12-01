using System.Diagnostics;
using System.Security;

namespace CoolingChan.Core;

/// <summary>
/// Two scheduled tasks with highest privileges, so Cooling-chan runs elevated without a
/// UAC prompt every time:
///  - "CoolingChan": starts it hidden in the tray at logon ("Start with Windows").
///  - "CoolingChan Open": on demand only; a normal (non-elevated) launch such as the desktop
///    shortcut runs this task instead of asking for UAC.
/// Created from XML because plain schtasks flags would only start them while on AC power.
/// </summary>
public static class StartupTask
{
    private const string LogonTask = "CoolingChan";
    private const string OpenTask = "CoolingChan Open";

    /// <summary>"Start with Windows" is on exactly when the logon task exists.</summary>
    public static bool IsEnabled() => Exists(LogonTask);

    private static bool Exists(string task) => Run($"/Query /TN \"{task}\"") == 0;

    /// <summary>Starts the elevated on-demand task; false when it is not registered.</summary>
    public static bool RunOpenTask() => Run($"/Run /TN \"{OpenTask}\"") == 0;

    /// <summary>Requires administrator rights.</summary>
    public static bool Set(bool enabled)
    {
        if (!enabled)
        {
            // both must end up gone; a task that was already missing counts as removed (#17)
            bool open = Run($"/Delete /TN \"{OpenTask}\" /F") == 0 || !Exists(OpenTask);
            bool logon = Run($"/Delete /TN \"{LogonTask}\" /F") == 0 || !Exists(LogonTask);
            return open && logon;
        }
        return Create(LogonTask, atLogon: true, args: "--tray", policy: "IgnoreNew")
            && Create(OpenTask, atLogon: false, args: "", policy: "Parallel");
    }

    private static bool Create(string name, bool atLogon, string args, string policy)
    {
        string exe = SecurityElement.Escape(Environment.ProcessPath ?? Application.ExecutablePath);
        string user = SecurityElement.Escape($"{Environment.UserDomainName}\\{Environment.UserName}");
        string triggers = atLogon
            ? $"<Triggers><LogonTrigger><Enabled>true</Enabled><UserId>{user}</UserId><Delay>PT10S</Delay></LogonTrigger></Triggers>"
            : "<Triggers />";
        string arguments = args.Length > 0 ? $"<Arguments>{args}</Arguments>" : "";
        string xml = $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Description>Cooling-chan fan controller.</Description></RegistrationInfo>
              {triggers}
              <Principals><Principal id="Author"><UserId>{user}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
              <Settings>
                <MultipleInstancesPolicy>{policy}</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>7</Priority>
              </Settings>
              <Actions Context="Author"><Exec><Command>{exe}</Command>{arguments}</Exec></Actions>
            </Task>
            """;
        string tmp = Path.Combine(Path.GetTempPath(), $"coolingchan-task-{Guid.NewGuid():N}.xml");
        File.WriteAllText(tmp, xml, System.Text.Encoding.Unicode);
        try { return Run($"/Create /TN \"{name}\" /XML \"{tmp}\" /F") == 0; }
        finally { try { File.Delete(tmp); } catch { } }
    }

    /// <summary>schtasks runner (replaceable in tests).</summary>
    internal static Func<string, int> Runner { get; set; } = RunSchtasks;

    private static int Run(string args) => Runner(args);

    private static int RunSchtasks(string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("schtasks.exe", args)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });
            if (p == null) return -1;
            p.WaitForExit(5000);
            return p.ExitCode;
        }
        catch { return -1; }
    }
}
