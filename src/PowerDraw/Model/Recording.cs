using System.Globalization;
using System.Text;

namespace PowerDraw.Model;

/// <summary>One second of a recording: the numbers the session report needs, taken from a <see cref="PowerSnapshot"/>.</summary>
public readonly record struct RecordSample(
    DateTime Time,
    PowerMode Mode,
    bool SystemMeasured,
    double SystemW,
    double ChargerW,
    double ChargerRatingW,
    /// <summary>Into the battery (negative = out of it).</summary>
    double BatteryFlowW,
    double? BatteryPct,
    /// <summary>Null when the CPU doesn't report its power.</summary>
    double? CpuW,
    double? CpuLoadPct,
    double? CpuMHz,
    /// <summary>Null when there's no supported graphics card; 0 while it's asleep.</summary>
    double? GpuW,
    bool GpuAwake,
    double? GpuTempC,
    double? GpuLoadPct,
    double? GpuMHz,
    double PlatformW,
    double ScreenW,
    double FansW,
    double OtherW,
    double UsbW,
    double? BrightnessPct,
    int? FanRpm)
{
    public static RecordSample From(PowerSnapshot s)
    {
        var g = s.Gpu;
        bool awake = g is { Awake: true };
        return new RecordSample(
            s.Time, s.Mode, s.SystemMeasured, s.SystemW, s.ChargerW, s.ChargerRatingW, s.BatteryFlowW, s.Battery?.Percent,
            s.Cpu?.PackageW, s.Cpu?.UtilizationPct, s.Cpu?.EffectiveMHz,
            g is null ? null : awake ? g.PowerW ?? 0 : 0, awake,
            awake ? g!.TemperatureC : null, awake ? g!.UtilizationPct : null, awake ? g!.CoreMHz : null,
            s.PlatformW, s.Screen?.Watts ?? 0, s.Fans?.Watts ?? 0, s.OtherW, s.Ports?.Watts ?? 0,
            s.Screen?.BrightnessPct, s.Fans is { Fans.Count: > 0 } f ? f.Fans.Max(x => x.Rpm) : null);
    }
}

/// <summary>
/// Records a session like HWiNFO's logging: one row a second, written straight to a CSV file in
/// %LOCALAPPDATA%\PowerDraw\Recordings (so nothing is lost if the app is closed or crashes), and kept in memory for the report.
/// </summary>
public sealed class Recorder : IDisposable
{
    /// <summary>A day of samples (~3 MB in memory); the recording stops by itself after that.</summary>
    public const int MaxSamples = 24 * 3600;

    private readonly List<RecordSample> _samples = new();
    private StreamWriter? _csv;

    public bool IsRecording { get; private set; }
    public DateTime StartedAt { get; private set; }
    public string? CsvPath { get; private set; }
    public IReadOnlyList<RecordSample> Samples => _samples;
    public TimeSpan Elapsed => IsRecording ? DateTime.Now - StartedAt : TimeSpan.Zero;

    public static string FolderPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PowerDraw", "Recordings");

    public void Start()
    {
        _samples.Clear();
        StartedAt = DateTime.Now;
        IsRecording = true;
        try
        {
            Directory.CreateDirectory(FolderPath);
            CsvPath = Path.Combine(FolderPath, $"PowerDraw-{StartedAt:yyyy-MM-dd-HHmmss}.csv");
            _csv = new StreamWriter(CsvPath, append: false, new UTF8Encoding(false));
            _csv.WriteLine(RecordingCsv.Header);
            _csv.Flush();
        }
        catch
        {
            // Can't write the file: still record in memory, so the report works.
            _csv = null;
            CsvPath = null;
        }
    }

    /// <summary>Adds a sample. Returns false when the recording is full and should be stopped.</summary>
    public bool Add(PowerSnapshot s)
    {
        if (!IsRecording) return true;
        var sample = RecordSample.From(s);
        _samples.Add(sample);
        try
        {
            _csv?.WriteLine(RecordingCsv.Row(sample));
            _csv?.Flush();
        }
        catch
        {
            _csv?.Dispose();
            _csv = null;
        }
        return _samples.Count < MaxSamples;
    }

    /// <summary>Stops recording and returns what was recorded (the samples stay valid after the next Start).</summary>
    public RecordedSession Stop()
    {
        IsRecording = false;
        _csv?.Dispose();
        _csv = null;
        return new RecordedSession(_samples.ToArray(), CsvPath);
    }

    public void Dispose()
    {
        _csv?.Dispose();
        _csv = null;
    }

    /// <summary>Saved recordings, newest first.</summary>
    public static IReadOnlyList<FileInfo> ListRecordings()
    {
        try
        {
            var dir = new DirectoryInfo(FolderPath);
            return dir.Exists ? dir.GetFiles("PowerDraw-*.csv").OrderByDescending(f => f.LastWriteTimeUtc).ToList() : [];
        }
        catch
        {
            return [];
        }
    }

    // ------------------------------------------------------------------ names

    // A recording's name lives in its file name, so it also shows in File Explorer:
    // "PowerDraw-2026-12-05-153000.csv" unnamed, "PowerDraw-2026-12-05-153000 - Elden Ring.csv" named.
    private const string NameSeparator = " - ";
    public const int MaxNameLength = 60;
    private static readonly System.Text.RegularExpressions.Regex StampedName =
        new(@"^(PowerDraw-\d{4}-\d{2}-\d{2}-\d{6})(?: - (.+))?$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    private static readonly char[] InvalidNameChars = Path.GetInvalidFileNameChars();

    /// <summary>The name given to a recording, or null if it only has its date.</summary>
    public static string? NameOf(string path)
    {
        var m = StampedName.Match(Path.GetFileNameWithoutExtension(path));
        return m.Success && m.Groups[2].Success ? m.Groups[2].Value : null;
    }

    /// <summary>Removes characters a file name can't contain, and trims it to <see cref="MaxNameLength"/>.</summary>
    public static string CleanName(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (char c in name)
            if (Array.IndexOf(InvalidNameChars, c) < 0) sb.Append(c);
        var clean = System.Text.RegularExpressions.Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
        if (clean.Length > MaxNameLength) clean = clean[..MaxNameLength].TrimEnd();
        return clean.TrimEnd('.', ' '); // Windows drops trailing dots and spaces from file names
    }

    /// <summary>
    /// Names a recording (an empty name goes back to just the date) and returns its new path. A report image saved
    /// from it is renamed too, so the two stay together. Throws IOException if the file is open elsewhere (e.g. in Excel).
    /// </summary>
    public static string Rename(string path, string? name)
    {
        string clean = CleanName(name ?? "");
        string dir = Path.GetDirectoryName(path)!;
        string oldStem = Path.GetFileNameWithoutExtension(path);
        var m = StampedName.Match(oldStem);
        string stamp = m.Success ? m.Groups[1].Value : $"PowerDraw-{File.GetCreationTime(path):yyyy-MM-dd-HHmmss}";
        string newStem = clean.Length == 0 ? stamp : stamp + NameSeparator + clean;
        if (newStem == oldStem) return path;

        string newPath = Path.Combine(dir, newStem + ".csv");
        for (int i = 2; File.Exists(newPath) && !string.Equals(newPath, path, StringComparison.OrdinalIgnoreCase); i++)
            newPath = Path.Combine(dir, $"{newStem} ({i}).csv");
        File.Move(path, newPath);

        string oldImage = Path.Combine(dir, oldStem + ".png");
        string newImage = Path.ChangeExtension(newPath, ".png");
        try { if (File.Exists(oldImage) && !File.Exists(newImage)) File.Move(oldImage, newImage); }
        catch (IOException) { } // the image is a convenience; the recording itself was renamed
        return newPath;
    }
}

public sealed record RecordedSession(IReadOnlyList<RecordSample> Samples, string? CsvPath);

/// <summary>The recording file format: plain CSV with invariant numbers, readable by Excel and back by PowerDraw.</summary>
public static class RecordingCsv
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public const string Header =
        "Time,Mode,System W,System measured,Charger W,Charger rating W,Battery flow W,Battery %," +
        "CPU W,CPU load %,CPU clock MHz,GPU W,GPU awake,GPU temp C,GPU load %,GPU clock MHz," +
        "Platform W,Screen W,Fans W,Other W,USB W,Brightness %,Fan RPM";

    public static string Row(RecordSample s) => string.Join(',',
        s.Time.ToString("yyyy-MM-dd HH:mm:ss", Inv), s.Mode.ToString(), F(s.SystemW), s.SystemMeasured ? "1" : "0",
        F(s.ChargerW), F(s.ChargerRatingW), F(s.BatteryFlowW), F(s.BatteryPct),
        F(s.CpuW), F(s.CpuLoadPct), F(s.CpuMHz, "0"), F(s.GpuW), s.GpuAwake ? "1" : "0", F(s.GpuTempC, "0"), F(s.GpuLoadPct, "0"), F(s.GpuMHz, "0"),
        F(s.PlatformW), F(s.ScreenW), F(s.FansW), F(s.OtherW), F(s.UsbW), F(s.BrightnessPct, "0"), s.FanRpm?.ToString(Inv) ?? "");

    private static string F(double? v, string format = "0.00") => v is { } x && double.IsFinite(x) ? x.ToString(format, Inv) : "";

    /// <summary>Reads a recording back. Rows that can't be read are skipped.</summary>
    public static RecordedSession Load(string path)
    {
        var samples = new List<RecordSample>();
        foreach (var line in File.ReadLines(path).Skip(1))
        {
            var c = line.Split(',');
            if (c.Length < 23) continue;
            if (!DateTime.TryParseExact(c[0], "yyyy-MM-dd HH:mm:ss", Inv, DateTimeStyles.None, out var time)) continue;
            if (!Enum.TryParse<PowerMode>(c[1], out var mode)) continue;
            samples.Add(new RecordSample(
                time, mode, c[3] == "1", D(c[2]), D(c[4]), D(c[5]), D(c[6]), N(c[7]),
                N(c[8]), N(c[9]), N(c[10]), N(c[11]), c[12] == "1", N(c[13]), N(c[14]), N(c[15]),
                D(c[16]), D(c[17]), D(c[18]), D(c[19]), D(c[20]), N(c[21]), int.TryParse(c[22], NumberStyles.Integer, Inv, out int rpm) ? rpm : null));
            if (samples.Count >= Recorder.MaxSamples) break;
        }
        return new RecordedSession(samples, path);
    }

    private static double? N(string s) => double.TryParse(s, NumberStyles.Float, Inv, out double v) ? v : null;
    private static double D(string s) => N(s) ?? 0;
}
