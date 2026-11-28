using Microsoft.Win32;

namespace GlassDock.SystemInfo;

/// <summary>
/// Whether any app is using the microphone or camera right now, read from the same
/// registry data Windows uses for its own privacy indicator: an app is using the
/// device while its LastUsedTimeStart is set and LastUsedTimeStop is still 0.
/// </summary>
public static class Privacy
{
    const string Root = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\";

    /// <param name="capability">"microphone" or "webcam".</param>
    public static bool InUse(string capability)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(Root + capability);
            if (key is null) return false;
            foreach (var name in key.GetSubKeyNames())
            {
                using var app = key.OpenSubKey(name);
                if (app is null) continue;
                if (name == "NonPackaged")
                {
                    foreach (var exe in app.GetSubKeyNames())
                    {
                        using var e = app.OpenSubKey(exe);
                        if (Active(e)) return true;
                    }
                }
                else if (Active(app)) return true;
            }
        }
        catch (Exception) { }
        return false;
    }

    static bool Active(RegistryKey? k) =>
        k?.GetValue("LastUsedTimeStart") is long start && start != 0 && k.GetValue("LastUsedTimeStop") is long stop && stop == 0;
}
