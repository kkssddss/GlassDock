using System.ComponentModel;
using System.Diagnostics;
using System.Security;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;

namespace GlassDock.Core;

/// <summary>
/// Running as administrator, so GlassDock can minimize, restore and close apps that run as administrator
/// (games and the tools that drive them): Windows keeps a normal program from touching their windows.
///
/// A scheduled task ("GlassDock") starts GlassDock with administrator rights at sign-in and whenever it's
/// opened. Making the task needs administrator rights once (Windows asks); after that it starts without
/// asking. The task runs the program file GlassDock was started from when it was turned on: a copy started
/// from somewhere else runs without administrator rights until it's turned on again from there.
/// </summary>
public static partial class AdminMode
{
    const string TaskName = "GlassDock";

    /// <summary>This process has administrator rights.</summary>
    public static bool Elevated { get; } = IsElevated();

    static bool IsElevated()
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch (Exception) { return false; }
    }

    /// <summary>The program file the task runs, or null when there's no task.</summary>
    public static string? TaskCommand()
    {
        var (code, output) = Schtasks($"/query /tn \"{TaskName}\" /xml ONE");
        if (code != 0) return null;
        var m = CommandTag().Match(output);
        return m.Success ? SecurityElement.FromString("<c>" + m.Groups[1].Value + "</c>")?.Text : null;
    }

    [GeneratedRegex("<Command>(.*?)</Command>", RegexOptions.Singleline)]
    private static partial Regex CommandTag();

    /// <summary>Turns it on from a copy without administrator rights: Windows asks, then the task is made and runs. False when the user said no.</summary>
    public static bool RequestOn(string exe)
    {
        try
        {
            Process.Start(new ProcessStartInfo(exe, "--admin-setup") { UseShellExecute = true, Verb = "runas", WorkingDirectory = Path.GetDirectoryName(exe) ?? "" })?.Dispose();
            return true;
        }
        catch (Win32Exception e)
        {
            Log.Write("admin mode: " + e.Message);   // the user said no at Windows' question
            return false;
        }
    }

    /// <summary>
    /// With administrator rights (--admin-setup): makes the task for <paramref name="exe"/>, leaves starting
    /// with Windows to it (not the Run key), and starts GlassDock through it.
    /// </summary>
    public static int Setup(string exe, bool run = true)
    {
        if (!Elevated) return 1;
        string user = WindowsIdentity.GetCurrent().Name;
        string xml = $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Description>GlassDock with administrator rights, so it can control apps that run as administrator.</Description></RegistrationInfo>
              <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>{SecurityElement.Escape(user)}</UserId><Delay>PT3S</Delay></LogonTrigger></Triggers>
              <Principals><Principal id="Author"><UserId>{SecurityElement.Escape(user)}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
              <Settings>
                <MultipleInstancesPolicy>Parallel</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowHardTerminate>true</AllowHardTerminate>
                <StartWhenAvailable>false</StartWhenAvailable>
                <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
                <IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <Hidden>false</Hidden>
                <RunOnlyIfIdle>false</RunOnlyIfIdle>
                <WakeToRun>false</WakeToRun>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>4</Priority>
              </Settings>
              <Actions Context="Author"><Exec><Command>{SecurityElement.Escape(exe)}</Command><Arguments>--admin</Arguments><WorkingDirectory>{SecurityElement.Escape(Path.GetDirectoryName(exe) ?? "")}</WorkingDirectory></Exec></Actions>
            </Task>
            """;
        string file = Path.Combine(Path.GetTempPath(), "glassdock-task.xml");
        try
        {
            File.WriteAllText(file, xml, Encoding.Unicode);
            var (code, output) = Schtasks($"/create /tn \"{TaskName}\" /xml \"{file}\" /f");
            if (code != 0) { Log.Write("admin mode: making the task failed: " + output.Trim()); return 1; }
        }
        finally { try { File.Delete(file); } catch (Exception) { } }
        try { Autostart.Enabled = false; } catch (Exception e) { Log.Write("admin mode, autostart: " + e.Message); }
        Log.Write("admin mode on: " + exe);
        return !run || RunTask() ? 0 : 1;
    }

    /// <summary>Starts GlassDock through the task (with administrator rights, without asking).</summary>
    public static bool RunTask() => Schtasks($"/run /tn \"{TaskName}\"").code == 0;

    /// <summary>
    /// Turns it off (with administrator rights, from the running GlassDock): the task goes, starting with
    /// Windows is the Run key's again, and a copy without administrator rights is started through Explorer
    /// (which starts programs without them). The caller quits so that copy can take over.
    /// </summary>
    public static void TurnOff(string exe)
    {
        var (code, output) = Schtasks($"/delete /tn \"{TaskName}\" /f");
        if (code != 0) Log.Write("admin mode: deleting the task failed: " + output.Trim());
        try { Autostart.Set(exe); } catch (Exception e) { Log.Write("admin mode, autostart: " + e.Message); }
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{exe}\"") { UseShellExecute = false })?.Dispose(); }
        catch (Exception e) { Log.Write("admin mode, restart: " + e.Message); }
        Log.Write("admin mode off");
    }

    static (int code, string output) Schtasks(string args)
    {
        try
        {
            var psi = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "schtasks.exe"), args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var p = Process.Start(psi)!;
            string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit(10000);
            return (p.ExitCode, output);
        }
        catch (Exception e) { return (-1, e.Message); }
    }
}
