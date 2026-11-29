using Microsoft.Win32;

namespace TaskHawk.Services;

/// <summary>"Start TaskHawk when I sign in to Windows" (HKCU Run key; starts in the notification area).</summary>
public static class StartupService
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static void Apply(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true) ?? Registry.CurrentUser.CreateSubKey(RunKey);
            if (key.GetValue("Taskflare") != null) key.DeleteValue("Taskflare"); // the name before 1.2.0
            if (enabled) key.SetValue("TaskHawk", $"\"{Environment.ProcessPath}\" --background");
            else if (key.GetValue("TaskHawk") != null) key.DeleteValue("TaskHawk");
        }
        catch { }
    }
}
