using System.Management;
using System.Runtime.InteropServices;
using System.Text;

namespace PowerDraw.Sensors;

/// <summary>What PowerDraw found on this laptop when it started: shown on the help page and in the hardware report.</summary>
internal sealed record SensorStatus(
    string CpuName,
    /// <summary>The CPU reports its own power (Windows Energy Meter counters).</summary>
    bool CpuPowerReported,
    bool CpuLoadReported,
    /// <summary>Name of the graphics card whose power is read (NVIDIA or AMD), or null.</summary>
    string? GpuName,
    /// <summary>Where its readings come from, e.g. "NVIDIA's driver (NVML)", or null.</summary>
    string? GpuSource,
    IReadOnlyList<DisplayAdapter> DisplayAdapters,
    int FanCount,
    bool HasBattery,
    bool HasScreen,
    string Maker,
    /// <summary>Set when POWERDRAW_SIMULATE hides sensors for testing (e.g. "nocpu,nogpu,nofans").</summary>
    string? Simulated,
    /// <summary>The smart power supply found (e.g. "Corsair HX850i"), or null.</summary>
    string? PsuModel = null);

internal sealed record DisplayAdapter(string Name, string VendorId, string DeviceId, string? DriverVersion)
{
    public string Vendor => VendorId switch
    {
        "10DE" => "NVIDIA",
        "1002" => "AMD",
        "8086" => "Intel",
        "5143" or "4D4F" => "Qualcomm",
        _ => VendorId.Length > 0 ? "vendor " + VendorId : "unknown vendor",
    };

    /// <summary>
    /// Graphics built into the CPU (Intel UHD/Iris/Arc in Core Ultra, AMD Radeon Graphics in Ryzen), as opposed to a
    /// separate card. Judged from the name: Intel Arc A-series and Radeon RX/Pro cards are separate.
    /// </summary>
    public bool IsBuiltIn => Vendor switch
    {
        "Intel" => !System.Text.RegularExpressions.Regex.IsMatch(Name, @"Arc(\(TM\))?\s+(Pro\s+)?[AB]\d"),
        "AMD" => !System.Text.RegularExpressions.Regex.IsMatch(Name, @"\b(RX|Pro|FirePro|R9|R7)\b"),
        "Qualcomm" => true,
        _ => false,
    };
}

/// <summary>
/// One-off, read-only probes of the hardware and of what Windows offers, for the hardware report.
/// Nothing here calls a method on a device or a driver: it only lists what exists.
/// </summary>
internal static class HardwareInfo
{
    /// <summary>Display adapters from WMI, with only the vendor/device part of their IDs (no instance or serial parts).</summary>
    public static IReadOnlyList<DisplayAdapter> DisplayAdapters()
    {
        var list = new List<DisplayAdapter>();
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name, PNPDeviceID, DriverVersion FROM Win32_VideoController");
            foreach (ManagementObject mo in searcher.Get())
            {
                using (mo)
                {
                    string id = mo["PNPDeviceID"] as string ?? "";
                    list.Add(new DisplayAdapter(
                        (mo["Name"] as string ?? "Unknown adapter").Trim(),
                        Between(id, "VEN_", 4), Between(id, "DEV_", 4), mo["DriverVersion"] as string));
                }
            }
        }
        catch
        {
            // WMI unavailable: report none.
        }
        return list;
    }

    /// <summary>Instances of the Windows power-reporting counter sets ("Energy Meter" is where CPU power comes from).</summary>
    public static IReadOnlyList<string> CounterInstances(string counterObject)
    {
        try
        {
            uint counterLen = 0, instanceLen = 0;
            uint status = PdhEnumObjectItemsW(null, null, counterObject, null, ref counterLen, null, ref instanceLen, PerfDetailWizard, 0);
            const uint PdhMoreData = 0x800007D2;
            if (status != PdhMoreData && status != 0) return [];
            var counters = new char[Math.Max(counterLen, 1)];
            var instances = new char[Math.Max(instanceLen, 1)];
            if (PdhEnumObjectItemsW(null, null, counterObject, counters, ref counterLen, instances, ref instanceLen, PerfDetailWizard, 0) != 0)
                return [];
            return new string(instances).Split('\0', StringSplitOptions.RemoveEmptyEntries).Distinct().ToList();
        }
        catch
        {
            return [];
        }
    }

    /// <summary>Which vendors' GPU monitoring libraries are installed (just checks the files exist; nothing is loaded).</summary>
    public static IReadOnlyList<string> GpuLibraries()
    {
        (string File, string What)[] known =
        [
            ("nvml.dll", "NVIDIA NVML"),
            ("amdadlx64.dll", "AMD ADLX"),
            ("atiadlxx.dll", "AMD ADL"),
            ("ControlLib.dll", "Intel IGCL"),
        ];
        return known.Where(k => File.Exists(Path.Combine(Environment.SystemDirectory, k.File)))
            .Select(k => $"{k.What} ({k.File})").ToList();
    }

    /// <summary>
    /// Names of laptop makers' WMI classes (ASUS, Lenovo, HP, Dell/Alienware, MSI, Acer…). These are how each brand's
    /// own app reads fan speeds, so the list shows which fan reader a laptop would need. Only class names are listed.
    /// </summary>
    public static IReadOnlyList<string> VendorWmiClasses()
    {
        // Brand prefixes as the makers write them, plus "Fan"/"Thermal" anywhere (case-sensitive, so that e.g.
        // "MSiSCSI" or "TraceRecord" don't match "MSI" or "acer").
        var match = new System.Text.RegularExpressions.Regex(
            "^(Asus|ASUS|Atk|ATK|Lenovo|LENOVO|GameZone|Legion|HP|Hp|hpq|Omen|OMEN|Dell|DELL|DCIM|AWCC|Alienware|MSI_|Msi_|Acer|ACER|" +
            "Predator|GB_|GBT|Gigabyte|GIGABYTE|Aorus|AORUS|Razer|RAZER|Clevo|CLEVO|Samsung|SAMSUNG|Huawei|HUAWEI|Xiaomi)|Fan|Thermal");
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var searcher = new ManagementObjectSearcher(new ManagementScope(@"root\wmi"), new SelectQuery("meta_class"));
            foreach (ManagementClass c in searcher.Get())
            {
                using (c)
                {
                    string name = c["__CLASS"] as string ?? "";
                    if (!name.StartsWith("__") && match.IsMatch(name)) names.Add(name);
                }
            }
        }
        catch
        {
        }
        return names.ToList();
    }

    /// <summary>ACPI fan devices Windows knows about (standard fans report speed on some newer laptops).</summary>
    public static IReadOnlyList<string> AcpiFans()
    {
        var list = new List<string>();
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT Name, PNPDeviceID FROM Win32_PnPEntity WHERE PNPDeviceID LIKE 'ACPI\\\\PNP0C0B%' OR PNPDeviceID LIKE 'ACPI\\\\INT3404%' OR PNPDeviceID LIKE 'ACPI\\\\INTC1048%'");
            foreach (ManagementObject mo in searcher.Get())
            {
                using (mo)
                {
                    string id = mo["PNPDeviceID"] as string ?? "";
                    int slash = id.LastIndexOf('\\');
                    list.Add($"{mo["Name"]} ({(slash > 0 ? id[..slash] : id)})");
                }
            }
        }
        catch
        {
        }
        // Laptops often list several identical fan devices: show each kind once, with a count.
        return list.GroupBy(x => x).Select(g => g.Count() > 1 ? $"{g.Count()} × {g.Key}" : g.Key).ToList();
    }

    // ------------------------------------------------------------------ about my device (Settings)

    /// <summary>One line of "About my device": e.g. ("CPU", "Intel Core i7-13620H", "10 cores · 16 threads").</summary>
    internal sealed record DeviceItem(string Label, string Value, string? Detail = null);

    /// <summary>A friendly summary of the PC for Settings. Shown on screen only, never written to a report. Slow-ish (WMI).</summary>
    public static IReadOnlyList<DeviceItem> DeviceSummary()
    {
        var items = new List<DeviceItem>();
        string model = CrashLog.LaptopModel();
        items.Add(new DeviceItem("Device name", Environment.MachineName, model.Length > 0 ? model : null));
        items.Add(new DeviceItem("Windows", CrashLog.WindowsVersion()));

        // CPU
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name, NumberOfCores, NumberOfLogicalProcessors FROM Win32_Processor");
            foreach (ManagementObject mo in searcher.Get())
                using (mo)
                    items.Add(new DeviceItem("Processor", Tidy(mo["Name"] as string ?? "CPU"),
                        $"{mo["NumberOfCores"]} cores · {mo["NumberOfLogicalProcessors"]} threads"));
        }
        catch
        {
            items.Add(new DeviceItem("Processor", Tidy(CrashLog.ReadHklm("HARDWARE\\DESCRIPTION\\System\\CentralProcessor\\0", "ProcessorNameString"))));
        }

        // Graphics, with video memory from the driver's registry entry (WMI caps it at 4 GB).
        var vram = VideoMemory();
        foreach (var a in DisplayAdapters())
        {
            // Built-in graphics report a slice of RAM as "video memory", which would be misleading to show.
            bool builtIn = a.IsBuiltIn;
            string? detail = builtIn ? "Built-in graphics (shares the RAM)"
                : vram.TryGetValue(a.Name, out long bytes) && bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.#} GB video memory" : null;
            items.Add(new DeviceItem("Graphics", Tidy(a.Name), detail));
        }

        // Memory
        try
        {
            long total = 0;
            int modules = 0;
            uint speed = 0, type = 0;
            using var searcher = new ManagementObjectSearcher("SELECT Capacity, ConfiguredClockSpeed, Speed, SMBIOSMemoryType FROM Win32_PhysicalMemory");
            foreach (ManagementObject mo in searcher.Get())
            {
                using (mo)
                {
                    total += Convert.ToInt64(mo["Capacity"] ?? 0L);
                    modules++;
                    speed = Math.Max(speed, Convert.ToUInt32(mo["ConfiguredClockSpeed"] ?? mo["Speed"] ?? 0u));
                    type = Convert.ToUInt32(mo["SMBIOSMemoryType"] ?? 0u);
                }
            }
            if (total > 0)
            {
                string kind = type switch
                {
                    20 => "DDR", 21 => "DDR2", 24 => "DDR3", 26 => "DDR4", 27 => "LPDDR", 28 => "LPDDR2", 29 => "LPDDR3",
                    30 => "LPDDR4", 34 => "DDR5", 35 => "LPDDR5", _ => "",
                };
                var detail = new List<string>();
                if (speed > 0) detail.Add($"{speed} MT/s");
                if (modules > 0) detail.Add(modules == 1 ? "1 module" : $"{modules} modules");
                items.Add(new DeviceItem("Memory (RAM)", $"{total / (double)(1L << 30):0.#} GB {kind}".Trim(), string.Join(" · ", detail)));
            }
        }
        catch
        {
        }

        // Storage: internal drives (Windows' storage view knows NVMe vs SATA and SSD vs HDD).
        int drives = 0;
        try
        {
            using var searcher = new ManagementObjectSearcher(new ManagementScope(@"root\Microsoft\Windows\Storage"),
                new ObjectQuery("SELECT FriendlyName, Size, MediaType, BusType FROM MSFT_PhysicalDisk"));
            foreach (ManagementObject mo in searcher.Get())
            {
                using (mo)
                {
                    uint bus = Convert.ToUInt32(mo["BusType"] ?? 0u);
                    if (bus is 7 or 12 or 14) continue; // USB, SD card, virtual
                    string media = Convert.ToUInt32(mo["MediaType"] ?? 0u) switch { 3 => "HDD", 4 => "SSD", _ => "" };
                    string busName = bus switch { 17 => "NVMe", 11 => "SATA", 3 => "ATA", 18 => "SCM", _ => "" };
                    string kind = (busName + " " + media).Trim();
                    long size = Convert.ToInt64(mo["Size"] ?? 0L);
                    string name = Tidy(mo["FriendlyName"] as string ?? "Drive");
                    if (name.StartsWith("NVMe ", StringComparison.OrdinalIgnoreCase)) name = name[5..]; // said in the detail line
                    items.Add(new DeviceItem("Storage", name,
                        (DriveSize(size) + (kind.Length > 0 ? " " + kind : "")).Trim()));
                    drives++;
                }
            }
        }
        catch
        {
        }
        if (drives == 0)
        {
            try
            {
                using var searcher = new ManagementObjectSearcher("SELECT Model, Size, InterfaceType FROM Win32_DiskDrive WHERE InterfaceType <> 'USB'");
                foreach (ManagementObject mo in searcher.Get())
                    using (mo)
                        items.Add(new DeviceItem("Storage", Tidy(mo["Model"] as string ?? "Drive"), DriveSize(Convert.ToInt64(mo["Size"] ?? 0L))));
            }
            catch
            {
            }
        }

        return items;
    }

    /// <summary>Drive sizes the way they're sold: decimal GB/TB.</summary>
    private static string DriveSize(long bytes) =>
        bytes <= 0 ? "" : bytes >= 1_000_000_000_000 * 0.95 ? $"{bytes / 1e12:0.#} TB" : $"{bytes / 1e9:0} GB";

    /// <summary>"(R)", "(TM)" and doubled spaces removed: "Intel(R) Core(TM) i7" → "Intel Core i7".</summary>
    private static string Tidy(string s) =>
        System.Text.RegularExpressions.Regex.Replace(s.Replace("(R)", "").Replace("(TM)", "").Replace("(tm)", ""), @"\s{2,}", " ").Trim();

    /// <summary>Video memory per adapter name, from the display drivers' registry entries (read-only).</summary>
    private static Dictionary<string, long> VideoMemory()
    {
        var map = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var cls = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}", writable: false);
            if (cls is null) return map;
            foreach (var sub in cls.GetSubKeyNames().Where(n => n.All(char.IsDigit)))
            {
                try
                {
                    using var k = cls.OpenSubKey(sub, writable: false);
                    if (k?.GetValue("DriverDesc") is not string name) continue;
                    long bytes = k.GetValue("HardwareInformation.qwMemorySize") switch
                    {
                        long l => l,
                        byte[] { Length: >= 8 } b => BitConverter.ToInt64(b, 0),
                        int i => (uint)i,
                        byte[] { Length: >= 4 } b4 => BitConverter.ToUInt32(b4, 0),
                        _ => 0,
                    };
                    if (bytes == 0 && k.GetValue("HardwareInformation.MemorySize") is { } old)
                        bytes = old switch { int i => (uint)i, byte[] { Length: >= 4 } b => BitConverter.ToUInt32(b, 0), _ => 0 };
                    if (bytes > 0) map[name] = Math.Max(map.GetValueOrDefault(name), bytes);
                }
                catch
                {
                    // Some subkeys aren't readable without admin: skip them.
                }
            }
        }
        catch
        {
        }
        return map;
    }

    private static string Between(string s, string tag, int length)
    {
        int i = s.IndexOf(tag, StringComparison.OrdinalIgnoreCase);
        return i >= 0 && i + tag.Length + length <= s.Length ? s.Substring(i + tag.Length, length).ToUpperInvariant() : "";
    }

    private const uint PerfDetailWizard = 400;

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhEnumObjectItemsW(string? dataSource, string? machineName, string objectName,
        [Out] char[]? counterList, ref uint counterListLength, [Out] char[]? instanceList, ref uint instanceListLength,
        uint detailLevel, uint flags);
}
