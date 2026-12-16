using System.Reflection;
using Microsoft.Win32;

namespace NotesOtuTom.App.Services;

/// <summary>Správa spouštění po přihlášení (HKCU\Software\Microsoft\Windows\CurrentVersion\Run).</summary>
public static class AutoStart
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Notes OtuTom";

    /// <summary>Vrací true, pokud je Notes OtuTom zapsaná ve spouštění po přihlášení.</summary>
    public static bool Get()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false);
            string? value = key?.GetValue(ValueName) as string;
            return !string.IsNullOrWhiteSpace(value);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Zapne nebo vypne spouštění po přihlášení.</summary>
    public static void Set(bool enabled)
    {
        using RegistryKey? key = Registry.CurrentUser.CreateSubKey(RunKeyPath, true);
        if (key == null) return;
        if (enabled)
        {
            string? exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe))
                exe = Assembly.GetEntryAssembly()?.Location;
            if (string.IsNullOrWhiteSpace(exe)) return;
            key.SetValue(ValueName, "\"" + exe + "\"", RegistryValueKind.String);
        }
        else
        {
            key.DeleteValue(ValueName, false);
        }
    }
}
