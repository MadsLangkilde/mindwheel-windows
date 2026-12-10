using Microsoft.Win32;

namespace Mindmill.Platform.Windows;

/// <summary>Starting Mindmill at sign-in: a value under HKCU\...\Run, which needs no admin rights and no package.</summary>
public static class StartupEntry
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "Mindmill";

    public static void Set(bool on, string executable)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
        if (on) key.SetValue(Name, $"\"{executable}\" --background");
        else key.DeleteValue(Name, throwOnMissingValue: false);
    }

    public static bool IsOn()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(Name) is string;
    }
}
