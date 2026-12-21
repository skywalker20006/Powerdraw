using System.Text.Json;

namespace PowerDraw.Model;

/// <summary>The ways the main area can show the live power picture.</summary>
public enum PowerViewKind
{
    /// <summary>The orb diagram.</summary>
    PowerFlow,
    /// <summary>A gaming desktop seen through its glass side panel.</summary>
    Rig,
    /// <summary>The inside of a gaming laptop, seen from above.</summary>
    XRay,
    /// <summary>Totals and bars: the lightest view, no drawing canvas.</summary>
    Simple,
}

/// <summary>
/// The window's normal (not maximized) position and size in screen pixels, and whether it was maximized.
/// </summary>
public sealed class WindowPlacement
{
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public bool Maximized { get; set; }
}

/// <summary>User settings plus the learned platform-power calibration, stored in %LOCALAPPDATA%\PowerDraw.</summary>
public sealed class AppSettings
{
    public double ChargerRatingW { get; set; } = 240;

    /// <summary>Don't query the graphics card (NVIDIA or AMD) while Windows has it powered down (avoids waking it and wasting battery).</summary>
    public bool DontWakeGpu { get; set; } = true;

    /// <summary>Which picture the main area shows (see <see cref="PowerViewKind"/>).</summary>
    public PowerViewKind View { get; set; } = PowerViewKind.PowerFlow;

    /// <summary>Animate at 60 fps instead of 30 while plugged in (or on a desktop) and in front. Off: lighter on the CPU.</summary>
    public bool SmoothAnimation { get; set; }

    /// <summary>Show the total watts as an icon in the taskbar's notification area.</summary>
    public bool ShowTrayWatts { get; set; }

    /// <summary>The welcome guide has been seen (or skipped).</summary>
    public bool WelcomeShown { get; set; }

    /// <summary>
    /// True when there was no settings file yet: PowerDraw is being opened for the first time on this PC.
    /// Not saved. People who already had PowerDraw before the welcome guide existed don't count as new.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsFirstRun { get; private init; }

    /// <summary>Show the SCREEN circle in the diagram (display only: the reading still counts towards the totals).</summary>
    public bool ShowScreen { get; set; } = true;

    /// <summary>Show the FANS circle in the diagram (display only).</summary>
    public bool ShowFans { get; set; } = true;

    /// <summary>Show the USB PORTS circle, whose watts are an estimate (display only).</summary>
    public bool ShowUsbPorts { get; set; } = true;

    /// <summary>Learned watts used by everything except the CPU and discrete GPU.</summary>
    public double PlatformW { get; set; } = 14;

    public int CalibrationSamples { get; set; }

    /// <summary>Platform model training data (see <see cref="PlatformModel"/>).</summary>
    public double[]? ModelS { get; set; }
    public double[]? ModelT { get; set; }
    public double? ModelPriorBase { get; set; }

    /// <summary>Training data of the model "with CPU", used when the CPU doesn't report its power (see <see cref="PlatformModel"/>).</summary>
    public double[]? CpuModelS { get; set; }
    public double[]? CpuModelT { get; set; }

    /// <summary>Typical watts each external USB device (by Windows container ID) was seen drawing on battery.</summary>
    public Dictionary<string, double> PortLearnedW { get; set; } = new();

    /// <summary>Where the window was when PowerDraw was last closed, to reopen it there. Null: centred at the default size.</summary>
    public WindowPlacement? Window { get; set; }

    private static string FolderPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PowerDraw");

    private static string FilePath => Path.Combine(FolderPath, "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), JsonOptions);
                if (s is not null)
                {
                    s.ChargerRatingW = Math.Clamp(s.ChargerRatingW, 15, 2000); // up to big desktop power supplies
                    s.PlatformW = Math.Clamp(s.PlatformW, 2, 300);
                    return s;
                }
            }
        }
        catch
        {
            // Corrupt or unreadable settings: fall back to defaults (but this isn't a first run).
            return new AppSettings();
        }
        return new AppSettings { IsFirstRun = !File.Exists(FilePath) };
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(FolderPath);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonOptions));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch
        {
            // Settings are a convenience; never crash over them.
        }
    }
}
