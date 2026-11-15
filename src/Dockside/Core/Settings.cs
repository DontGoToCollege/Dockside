using System.Text.Json;
using Microsoft.Win32;

namespace Dockside.Core;

public class Settings
{
    /// <summary>Leave the engine (and so every app) running when the Dockside window is closed.</summary>
    public bool KeepRunning { get; set; } = true;

    static string File => Path.Combine(Engine.DataDir, "settings.json");

    public static Settings Load()
    {
        try { return JsonSerializer.Deserialize<Settings>(System.IO.File.ReadAllText(File)) ?? new(); }
        catch { return new(); } // first run, or an unreadable file: defaults
    }

    public void Save()
    {
        Directory.CreateDirectory(Engine.DataDir);
        System.IO.File.WriteAllText(File, JsonSerializer.Serialize(this));
    }

    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    /// <summary>At sign-in, Windows runs "Dockside.exe --background": it starts the engine (apps come back by themselves) and exits.</summary>
    public static bool StartWithWindows
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue("Dockside") != null;
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) key.SetValue("Dockside", $"\"{Environment.ProcessPath}\" --background");
            else key.DeleteValue("Dockside", false);
        }
    }
}
