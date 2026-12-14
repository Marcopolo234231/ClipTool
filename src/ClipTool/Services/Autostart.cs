using ClipTool.Core;
using Microsoft.Win32;

namespace ClipTool.Services;

/// <summary>Trägt ClipTool beim Windows-Start ein oder aus (nur für deinen Benutzer, ohne Adminrechte).</summary>
public static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "ClipTool";

    public static void Apply(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey, true);
            if (enabled && Environment.ProcessPath is { } exe)
                key.SetValue(Name, $"\"{exe}\" --minimized");
            else
                key.DeleteValue(Name, false);
        }
        catch (Exception ex)
        {
            Log.Write("Autostart konnte nicht gesetzt werden: " + ex.Message);
        }
    }
}
