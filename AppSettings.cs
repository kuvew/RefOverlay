using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;

namespace RefOverlay;

public enum AppTheme { System, Light, Dark }

/// <summary>Remembers the last image and where it was, so the next session picks up where you left off.</summary>
public sealed class AppSettings
{
    public string? ImagePath { get; set; }
    public int Rotation { get; set; }
    public double Scale { get; set; } = 1.0;
    public double Opacity { get; set; } = 0.5;
    public bool FlipH { get; set; }
    public bool Grayscale { get; set; }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public LineArtMode LineMode { get; set; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public LineColor LineColor { get; set; } = LineColor.Blue;
    public double LineStrength { get; set; } = 0.6;

    /// <summary>False if the picture was switched off to work with the perspective guides alone.</summary>
    public bool ImageVisible { get; set; } = true;
    public GuidesState Guides { get; set; } = new();

    /// <summary>Overlay top-left corner, in physical screen pixels.</summary>
    public int? OverlayX { get; set; }
    public int? OverlayY { get; set; }

    public int TimerSeconds { get; set; } = 300;
    /// <summary>Top-left corner of the countdown clock, in physical screen pixels.</summary>
    public int? ClockX { get; set; }
    public int? ClockY { get; set; }

    public double? PanelLeft { get; set; }
    public double? PanelTop { get; set; }
    public bool PanelTopmost { get; set; }

    /// <summary>Names of the panel sections that are folded away.</summary>
    public List<string> FoldedSections { get; set; } = [];

    // ---------- preferences, from the settings window ----------

    /// <summary>Hotkeys changed from the default: action name → keys, "" for none.</summary>
    public Dictionary<string, string> Hotkeys { get; set; } = new();
    public double OpacityStep { get; set; } = 0.05;
    public double ZoomStep { get; set; } = 0.1;
    public bool DoubleClickLocks { get; set; } = true;
    public bool ShowTips { get; set; } = true;
    public bool TimerSound { get; set; } = true;
    public bool RestoreLastImage { get; set; } = true;
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public AppTheme Theme { get; set; }

    [JsonIgnore]
    public ThemeMode ThemeMode => Theme switch
    {
        AppTheme.Light => ThemeMode.Light,
        AppTheme.Dark => ThemeMode.Dark,
        _ => ThemeMode.System,
    };

    /// <summary>Everything in this section except the hotkeys, which HotkeyManager looks after.</summary>
    public void ResetPreferences()
    {
        var defaults = new AppSettings();
        OpacityStep = defaults.OpacityStep;
        ZoomStep = defaults.ZoomStep;
        DoubleClickLocks = defaults.DoubleClickLocks;
        ShowTips = defaults.ShowTips;
        TimerSound = defaults.TimerSound;
        RestoreLastImage = defaults.RestoreLastImage;
        Theme = defaults.Theme;
    }

    public static string Folder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RefOverlay");

    static string FilePath => Path.Combine(Folder, "settings.json");

    /// <summary>Pasted images are saved here so they come back next time too.</summary>
    public static string ClipboardImagePath => Path.Combine(Folder, "clipboard.png");

    public static string ScreenshotPath => Path.Combine(Folder, "screenshot.png");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
        }
        catch
        {
            // A broken settings file just means starting fresh.
        }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // Not being able to save settings should never block closing the app.
        }
    }
}
