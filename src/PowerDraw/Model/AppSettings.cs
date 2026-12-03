using System.Text.Json;

namespace PowerDraw.Model;

/// <summary>User settings plus the learned platform-power calibration, stored in %LOCALAPPDATA%\PowerDraw.</summary>
public sealed class AppSettings
{
    public double ChargerRatingW { get; set; } = 240;

    /// <summary>Don't query the graphics card (NVIDIA or AMD) while Windows has it powered down (avoids waking it and wasting battery).</summary>
    public bool DontWakeGpu { get; set; } = true;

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
                    s.ChargerRatingW = Math.Clamp(s.ChargerRatingW, 15, 500);
                    s.PlatformW = Math.Clamp(s.PlatformW, 2, 300);
                    return s;
                }
            }
        }
        catch
        {
            // Corrupt or unreadable settings: fall back to defaults.
        }
        return new AppSettings();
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
