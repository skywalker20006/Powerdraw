using System.Management;
using System.Runtime.InteropServices;
using PowerDraw.Model;
using WinBattery = Windows.Devices.Power.Battery;

namespace PowerDraw.Sensors;

/// <summary>
/// Battery and AC state. Charge/discharge rate and capacities come from the Windows battery API;
/// voltage comes from the WMI BatteryStatus class (polled less often, it's slower).
/// </summary>
internal sealed class BatterySensor
{
    private int _tick;
    private double? _voltage;
    private double? _wmiRateW;

    public (bool OnAc, bool? Adequate, BatteryReading? Battery) Read()
    {
        bool onAc = false;
        bool hasBattery = true;
        if (GetSystemPowerStatus(out var sps))
        {
            onAc = sps.ACLineStatus == 1;
            hasBattery = (sps.BatteryFlag & 128) == 0; // 128 = no system battery
        }

        bool? adequate = null;
        try
        {
            var supply = Windows.System.Power.PowerManager.PowerSupplyStatus;
            adequate = supply switch
            {
                Windows.System.Power.PowerSupplyStatus.Adequate => true,
                Windows.System.Power.PowerSupplyStatus.Inadequate => false,
                _ => null,
            };
        }
        catch { }

        if (_tick++ % 5 == 0) ReadWmi();

        if (!hasBattery) return (onAc, adequate, null);

        try
        {
            var report = WinBattery.AggregateBattery.GetReport();
            double? remaining = report.RemainingCapacityInMilliwattHours / 1000.0;
            double? full = report.FullChargeCapacityInMilliwattHours / 1000.0;
            double? design = report.DesignCapacityInMilliwattHours / 1000.0;
            double? rate = report.ChargeRateInMilliwatts / 1000.0 ?? _wmiRateW;
            if (rate is { } r && Math.Abs(r) > 500) rate = null; // impossible for a laptop battery: a glitch
            double? pct = remaining is not null && full is > 0 ? Math.Clamp(remaining.Value / full.Value * 100, 0, 100) : null;

            string status = report.Status switch
            {
                Windows.System.Power.BatteryStatus.Charging => "Charging",
                Windows.System.Power.BatteryStatus.Discharging => "Discharging",
                Windows.System.Power.BatteryStatus.Idle => "Idle",
                Windows.System.Power.BatteryStatus.NotPresent => "Not present",
                _ => "Unknown",
            };

            if (report.Status == Windows.System.Power.BatteryStatus.NotPresent)
                return (onAc, adequate, null);

            return (onAc, adequate, new BatteryReading(pct, remaining, full, design, rate, _voltage, status));
        }
        catch
        {
            return (onAc, adequate, null);
        }
    }

    private void ReadWmi()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\wmi",
                "SELECT Voltage, ChargeRate, DischargeRate, Charging, Discharging FROM BatteryStatus");
            foreach (ManagementObject mo in searcher.Get())
            {
                using (mo)
                {
                    if (mo["Voltage"] is uint mv && mv > 0) _voltage = mv / 1000.0;
                    var charge = mo["ChargeRate"] is int c ? c : 0;
                    var discharge = mo["DischargeRate"] is int d ? d : 0;
                    _wmiRateW = (charge - discharge) / 1000.0;
                }
                break;
            }
        }
        catch
        {
            // WMI battery class not available on this machine.
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);
}
