using Avalonia;
using Avalonia.Styling;

namespace BarengIn.Desktop.Logic;

/// <summary>Light, Dark or System appearance, remembered between runs in a small file next to the user's app data.</summary>
public static class ThemeSettings
{
    public static readonly string[] Modes = { "Light", "Dark", "System" };

    public static string Mode { get; private set; } = "Light";

    private static string FilePath
    {
        get
        {
            string dir = Environment.GetEnvironmentVariable("BARENGIN_SETTINGS_DIR")
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BarengIn");
            return Path.Combine(dir, "theme.txt");
        }
    }

    /// <summary>Reads the saved choice and applies it. Missing or unreadable file means Light.</summary>
    public static void Load()
    {
        string saved = "Light";
        try
        {
            if (File.Exists(FilePath))
            {
                saved = File.ReadAllText(FilePath).Trim();
            }
        }
        catch
        {
            // Fall back to Light.
        }

        Apply(saved, save: false);
    }

    public static void Apply(string mode, bool save = true)
    {
        Mode = Modes.FirstOrDefault(m => m.Equals(mode, StringComparison.OrdinalIgnoreCase)) ?? "Light";
        if (Application.Current is { } app)
        {
            app.RequestedThemeVariant = Mode switch
            {
                "Dark" => ThemeVariant.Dark,
                "System" => ThemeVariant.Default,
                _ => ThemeVariant.Light,
            };
        }

        if (!save)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, Mode);
        }
        catch
        {
            // The choice still applies for this run.
        }
    }
}
