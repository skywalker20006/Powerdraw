using PowerDraw.Model;

namespace PowerDraw.Sensors;

/// <summary>
/// "Smart" desktop power supplies that report their own measurements over USB: Corsair HXi/RMi and NZXT E-series.
/// Their output power is measured by the PSU, which makes a desktop's total draw measured rather than estimated.
///
/// Protocols are as implemented by liquidctl (corsair_hid_psu.py, nzxt_epsu.py; GPL-3.0, protocol facts only).
/// Only reads are made: no command that changes the PSU's fan mode, fan speed, over-current protection or faults
/// is ever sent (see each class for the exact list of what is).
/// </summary>
internal abstract class SmartPsu : IDisposable
{
    protected readonly HidDevice Device;
    private PsuReading? _last;
    private int _failures;

    protected SmartPsu(HidDevice device) => Device = device;

    public abstract string Model { get; }
    public abstract double? RatingW { get; }

    /// <summary>Finds and opens the first supported smart PSU, or null (the normal case: most PCs have none).</summary>
    public static SmartPsu? Detect()
    {
        try
        {
            foreach (var (path, vid, pid) in HidDevice.Enumerate())
            {
                SmartPsu? psu = null;
                if (vid == CorsairPsu.VendorId && CorsairPsu.Models.ContainsKey(pid))
                    psu = HidDevice.Open(path, vid, pid) is { } d ? new CorsairPsu(d) : null;
                else if (vid == NzxtPsu.VendorId && NzxtPsu.Models.ContainsKey(pid))
                    psu = HidDevice.Open(path, vid, pid) is { } d ? new NzxtPsu(d) : null;
                // A PSU exposes one HID interface; if it doesn't answer, try the next match.
                if (psu is not null && psu.Read() is { OutputW: not null }) return psu;
                psu?.Dispose();
            }
        }
        catch
        {
            // No PSU support rather than a broken app.
        }
        return null;
    }

    /// <summary>Latest readings. After a failed read the last good one is kept for a few seconds (e.g. while the maker's app is busy with the PSU).</summary>
    public PsuReading? Read()
    {
        PsuReading? r = null;
        try { r = ReadNow(); } catch { }
        if (r is { OutputW: not null })
        {
            _failures = 0;
            return _last = r;
        }
        return ++_failures <= 3 ? _last : null;
    }

    protected abstract PsuReading? ReadNow();

    public void Dispose() => Device.Dispose();

    /// <summary>PMBus LINEAR11: 5-bit signed exponent, 11-bit signed mantissa, little-endian.</summary>
    protected static double Linear11(byte lo, byte hi)
    {
        int raw = lo | hi << 8;
        int exp = raw >> 11, mantissa = raw & 0x7FF;
        if (mantissa > 1023) mantissa -= 2048;
        if (exp > 15) exp -= 32;
        return mantissa * Math.Pow(2, exp);
    }

    /// <summary>PMBus ULINEAR16 with the exponent from VOUT_MODE (lower 5 bits, signed).</summary>
    protected static double ULinear16(byte lo, byte hi, int voutMode)
    {
        int exp = voutMode & 0x1F;
        if (exp > 15) exp -= 32;
        return (lo | hi << 8) * Math.Pow(2, exp);
    }

    protected static double? Plausible(double v, double min, double max) => double.IsFinite(v) && v >= min && v <= max ? v : null;
}

/// <summary>
/// Corsair HXi / RMi. Request = [0x02 | 1 (read), command]; the reply echoes those two bytes, then the value.
///
/// Sent to the PSU, and nothing else:
///  * [0xFE, 0x03] once when opening: the hello liquidctl and Corsair's own software send so the PSU answers;
///  * reads (0x03, cmd) of 0x88 input voltage, 0x8B/0x8C/0x96 rail volts/amps/watts, 0x8E temperature,
///    0x90 fan speed and 0xEE total output power;
///  * PAGE writes [0x02, 0x00, rail] that only choose which rail the next reads describe (and back to 0 afterwards).
/// Never sent: 0xD8 (over-current mode), 0xF0 (fan mode), 0x3B (fan speed), 0x03 (clear faults).
///
/// The PSU doesn't report its input (wall) power; it's estimated from Corsair's published efficiency for the
/// model, the same quadratic fits liquidctl uses, interpolated between 115 V and 230 V by the measured input voltage.
/// </summary>
internal sealed class CorsairPsu : SmartPsu
{
    public const ushort VendorId = 0x1B1C;
    private const byte ReadOp = 0x03, WriteOp = 0x02;
    private const byte Page = 0x00, ReadVin = 0x88, ReadVout = 0x8B, ReadIout = 0x8C, ReadTemp2 = 0x8E, ReadFan = 0x90,
        ReadPout = 0x96, TotalOutput = 0xEE;

    /// <summary>Product ID → model, rating, and input-power fits (a·x² + b·x + c, x = output W) at 115 V and 230 V.</summary>
    public static readonly Dictionary<ushort, (string Name, double Rating, double[] At115, double[] At230)> Models = new()
    {
        [0x1C05] = ("Corsair HX750i", 750, [0.00013153276902318052, 1.0118732314945875, 9.783796618886313], [9.268856467314546e-05, 1.0183515407387007, 8.279822175342481]),
        [0x1C06] = ("Corsair HX850i", 850, [0.00011552923724840388, 1.0111311876704099, 12.015296651918918], [8.126644224872423e-05, 1.0176256272095185, 10.290640442373850]),
        [0x1C07] = ("Corsair HX1000i", 1000, [9.48609754417109e-05, 1.0170509865269720, 11.619826520447452], [9.649987544008507e-05, 1.0018241767296636, 12.759957859756842]),
        [0x1C08] = ("Corsair HX1200i", 1200, [6.244705156199815e-05, 1.0234738310580973, 15.293509559389241], [5.9413179794350966e-05, 1.0023670927127724, 15.886126793547152]),
        [0x1C23] = ("Corsair HX1200i (ATX 3.1)", 1200, [9.930197967499293e-05, 1.003634953854399, 13.956713659543981], [4.716701557627399e-05, 1.031689131040792, 8.562560345390088]),
        [0x1C27] = ("Corsair HX1200i (ATX 3.1)", 1200, [8.701178559061476e-05, 1.0119502460041445, 12.725770701505295], [3.4692421780176756e-05, 1.0391630676290817, 7.429785098514605]),
        [0x1C0A] = ("Corsair RM650i", 650, [0.00017323493381072683, 1.0047044721686030, 12.376592422281606], [0.00012413136310310370, 1.0284317478987164, 9.465259079360674]),
        [0x1C0B] = ("Corsair RM750i", 750, [0.00015013694263596336, 1.0047044721686027, 14.280683564171110], [0.00010460621468919797, 1.0173089573727216, 11.495900706372142]),
        [0x1C0C] = ("Corsair RM850i", 850, [0.00012280002467981107, 1.0159421430340847, 13.555472968718759], [8.816054254801031e-05, 1.0234738318592156, 10.832902491655597]),
        [0x1C0D] = ("Corsair RM1000i", 1000, [0.00010018433053123574, 1.0272313660072225, 14.092187353321624], [8.600634771656125e-05, 1.0289245073649413, 13.701515390258626]),
        [0x1C1E] = ("Corsair HX1000i (2022)", 1000, [0.00012038623467957958, 0.9899868099948035, 13.125601514017152], [8.725695209710315e-05, 1.0017598021499974, 9.789546063300154]),
        [0x1C1F] = ("Corsair HX1500i", 1500, [6.605968230747892e-05, 1.0125991461405333, 17.96728350708451], [4.634428233657273e-05, 1.0183515407387007, 16.559644350684962]),
    };

    private static readonly (string Name, byte Page)[] Rails = [("+12V", 0), ("+5V", 1), ("+3.3V", 2)];

    private readonly (string Name, double Rating, double[] At115, double[] At230) _model;
    private int _tick;
    private IReadOnlyList<PsuRail> _rails = [];

    public CorsairPsu(HidDevice device) : base(device)
    {
        _model = Models[device.ProductId];
        // The hello; its reply carries nothing useful. Corsair's software and liquidctl send the same on connect.
        Device.Exchange([0xFE, 0x03], _ => true);
    }

    public override string Model => _model.Name;
    public override double? RatingW => _model.Rating;

    protected override PsuReading? ReadNow()
    {
        double? output = Value(TotalOutput) is { } o ? Plausible(o, 0, _model.Rating * 1.5) : null;
        if (output is null) return null;
        double? vin = Value(ReadVin) is { } v ? Plausible(v, 80, 300) : null;
        double? temp = Value(ReadTemp2) is { } t ? Plausible(t, 0, 150) : null;
        double? fan = Value(ReadFan) is { } f ? Plausible(f, 0, 5000) : null;

        // Rails change less and need page switching: every 5 seconds is plenty.
        if (_tick++ % 5 == 0) _rails = ReadRails();

        return new PsuReading(Model, output, InputPower(output.Value, vin), vin, temp, fan, _rails, _model.Rating);
    }

    private IReadOnlyList<PsuRail> ReadRails()
    {
        var rails = new List<PsuRail>();
        try
        {
            foreach (var (name, page) in Rails)
            {
                if (!SelectPage(page)) return _rails;
                rails.Add(new PsuRail(name,
                    Value(ReadVout) is { } v ? Plausible(v, 0, 20) : null,
                    Value(ReadIout) is { } a ? Plausible(a, 0, 200) : null,
                    Value(ReadPout) is { } w ? Plausible(w, 0, 2000) : null));
            }
        }
        finally
        {
            SelectPage(0); // leave the PSU as we found it
        }
        return rails;
    }

    private bool SelectPage(byte page) =>
        Device.Exchange([WriteOp, Page, page], r => r.Length >= 2 && r[0] == WriteOp && r[1] == Page) is not null;

    private double? Value(byte command)
    {
        var reply = Device.Exchange([ReadOp, command], r => r.Length >= 4 && r[0] == ReadOp && r[1] == command);
        return reply is null ? null : Linear11(reply[2], reply[3]);
    }

    private double? InputPower(double output, double? vin)
    {
        if (output <= 0) return null;
        static double Fit(double[] c, double x) => c[0] * x * x + c[1] * x + c[2];
        double at115 = Fit(_model.At115, output), at230 = Fit(_model.At230, output);
        double volts = Math.Clamp(vin ?? 230, 100, 240);
        double input = at115 + (at230 - at115) * (volts - 115) / 115;
        return input >= output ? input : null; // a PSU can't put out more than it takes in
    }
}

/// <summary>
/// NZXT E500 / E650 / E850 (made by Seasonic). Every request is a read: block reads [0xAD, 0, len+1, 0x01, 0x60, cmd]
/// and page-plus-reads [0xAD, 0, len+2, 0x04, 0x60, 0x06, 0x02, page, cmd], answered with 0xAA, length, data.
/// Read: rail voltage mode (0x20) and voltage (0x8B), current (0x8C), power (0x96) on rails 0–4, temperature (0x8E)
/// and fan speed (0x90). These PSUs don't report a total or input power; the total is the sum of the rails.
/// </summary>
internal sealed class NzxtPsu : SmartPsu
{
    public const ushort VendorId = 0x7793;

    public static readonly Dictionary<ushort, (string Name, double Rating)> Models = new()
    {
        [0x5911] = ("NZXT E500", 500),
        [0x5912] = ("NZXT E650", 650),
        [0x2500] = ("NZXT E850", 850),
    };

    private static readonly string[] RailNames = ["+12V peripherals", "+12V CPU", "+12V motherboard/PCIe", "+5V", "+3.3V"];

    private readonly (string Name, double Rating) _model;

    public NzxtPsu(HidDevice device) : base(device) => _model = Models[device.ProductId];

    public override string Model => _model.Name;
    public override double? RatingW => _model.Rating;

    protected override PsuReading? ReadNow()
    {
        var rails = new List<PsuRail>();
        for (byte page = 0; page < RailNames.Length; page++)
        {
            double? watts = PageRead(page, 0x96, 2) is { } w ? Plausible(Linear11(w[0], w[1]), 0, 2000) : null;
            // Not answering: stop here rather than spend seconds on retries every sample.
            if (page == 0 && watts is null) return null;
            double? volts = null;
            if (PageRead(page, 0x20, 1) is { } mode && mode[0] >> 5 == 0 && PageRead(page, 0x8B, 2) is { } v)
                volts = Plausible(ULinear16(v[0], v[1], mode[0]), 0, 20);
            double? amps = PageRead(page, 0x8C, 2) is { } a ? Plausible(Linear11(a[0], a[1]), 0, 200) : null;
            rails.Add(new PsuRail(RailNames[page], volts, amps, watts));
        }
        if (rails.All(r => r.Watts is null)) return null;

        double? temp = BlockRead(0x8E, 2) is { } t ? Plausible(Linear11(t[0], t[1]), 0, 150) : null;
        double? fan = BlockRead(0x90, 2) is { } f ? Plausible(Linear11(f[0], f[1]), 0, 5000) : null;
        return new PsuReading(Model, rails.Sum(r => r.Watts ?? 0), null, null, temp, fan, rails, _model.Rating);
    }

    private byte[]? BlockRead(byte command, int length) =>
        Attempt([0xAD, 0x00, (byte)(length + 1), 0x01, 0x60, command],
            r => r.Length >= 2 + length && r[0] == 0xAA && r[1] == length + 1, 2, length);

    private byte[]? PageRead(byte page, byte command, int length) =>
        Attempt([0xAD, 0x00, (byte)(length + 2), 0x04, 0x60, 0x06, 0x02, page, command],
            r => r.Length >= 3 + length && r[0] == 0xAA && r[1] == length + 2 && r[2] == length, 3, length);

    private byte[]? Attempt(byte[] request, Func<byte[], bool> isReply, int offset, int length)
    {
        for (int i = 0; i < 3; i++)
        {
            Thread.Sleep(3); // the PSU needs ~2.5 ms between requests
            if (Device.Exchange(request, isReply, timeoutMs: 100) is { } reply) return reply.AsSpan(offset, length).ToArray();
        }
        return null;
    }
}
