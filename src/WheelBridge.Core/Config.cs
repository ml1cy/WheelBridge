using System.Text.Json;
using System.Text.Json.Serialization;

namespace WheelBridge.Core;

public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        IncludeFields = true,
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() },
        PropertyNameCaseInsensitive = true,
    };

    public static readonly JsonSerializerOptions Pretty = new(Options) { WriteIndented = true };
}

/// <summary>Shaping applied to one axis.</summary>
public class AxisConfig
{
    public bool Invert { get; set; }

    /// <summary>Input below this fraction (0..0.9) reads as zero.</summary>
    public double Deadzone { get; set; }

    /// <summary>Input at or above this fraction reads as full.</summary>
    public double Saturation { get; set; } = 1.0;

    /// <summary>Response curve exponent. 1 = linear, &gt;1 softer near centre/released, &lt;1 more sensitive.</summary>
    public double Gamma { get; set; } = 1.0;

    internal void Clamp()
    {
        Deadzone = Fix(Deadzone, 0, 0.9, 0);
        Saturation = Fix(Saturation, Deadzone + 0.05, 1.0, 1.0);
        Gamma = Fix(Gamma, 0.2, 5.0, 1.0);
    }

    internal static double Fix(double v, double lo, double hi, double fallback)
    {
        if (!double.IsFinite(v)) return fallback;
        return Math.Clamp(v, lo, hi);
    }
}

public sealed class SteeringConfig : AxisConfig
{
    /// <summary>Fraction of the wheel's physical rotation that maps to full output lock. 1 = whole range.</summary>
    public double Range { get; set; } = 1.0;

    /// <summary>Added to the raw steering value before scaling, to correct an off-centre wheel (-0.5..0.5).</summary>
    public double Trim { get; set; }

    internal new void Clamp()
    {
        base.Clamp();
        Range = Fix(Range, 0.1, 1.0, 1.0);
        Trim = Fix(Trim, -0.5, 0.5, 0.0);
    }
}

/// <summary>
/// What one physical wheel actually reports at its end stops, measured by the calibration wizard. Applied to the raw
/// reading before the curves, so the curves always see a clean -1..1 / 0..1. Raw values; pedal inversion comes after.
/// </summary>
public sealed class WheelCalibration
{
    /// <summary>Raw steering at full left lock (-1..-0.2).</summary>
    public double SteerLeft { get; set; } = -1;
    /// <summary>Raw steering where the wheel rests when let go (-0.3..0.3). Becomes output 0.</summary>
    public double SteerCentre { get; set; }
    /// <summary>Raw steering at full right lock (0.2..1).</summary>
    public double SteerRight { get; set; } = 1;
    public double ThrottleMin { get; set; }
    public double ThrottleMax { get; set; } = 1;
    public double BrakeMin { get; set; }
    public double BrakeMax { get; set; } = 1;
    /// <summary>Physical lock-to-lock rotation in degrees, or 0 if unknown. Only used to tell the person the game's steering lock.</summary>
    public int RotationDegrees { get; set; }

    internal void Clamp()
    {
        SteerLeft = AxisConfig.Fix(SteerLeft, -1, -0.2, -1);
        SteerRight = AxisConfig.Fix(SteerRight, 0.2, 1, 1);
        SteerCentre = AxisConfig.Fix(SteerCentre, -0.3, 0.3, 0);
        ThrottleMin = AxisConfig.Fix(ThrottleMin, 0, 0.5, 0);
        ThrottleMax = AxisConfig.Fix(ThrottleMax, ThrottleMin + 0.2, 1, 1);
        BrakeMin = AxisConfig.Fix(BrakeMin, 0, 0.5, 0);
        BrakeMax = AxisConfig.Fix(BrakeMax, BrakeMin + 0.2, 1, 1);
        RotationDegrees = RotationDegrees <= 0 ? 0 : Math.Clamp(RotationDegrees, 90, 2520);
    }
}

/// <summary>Facts about specific wheels, keyed by <see cref="BridgeConfig.WheelKey"/>.</summary>
public static class KnownWheels
{
    /// <summary>Lock-to-lock rotation in degrees, or 0 if not known.</summary>
    public static int Rotation(string key) => key switch
    {
        "044F:B671" => 240, // Thrustmaster Ferrari 458 Spider (measured, matches Thrustmaster's spec)
        _ => 0,
    };
}

public sealed class BridgeConfig
{
    /// <summary>2: default vJoy button map packs the 12 buttons real wheels have into vJoy 1..12.</summary>
    public const int CurrentVersion = 2;

    public int Version { get; set; } = CurrentVersion;

    /// <summary>When false nothing is emitted and the virtual device is released.</summary>
    public bool Enabled { get; set; } = true;

    public BackendKind Backend { get; set; } = BackendKind.VJoy;

    /// <summary>vJoy device number (1..16).</summary>
    public int VJoyDevice { get; set; } = 1;

    /// <summary>How often the wheel is polled, in Hz.</summary>
    public int PollHz { get; set; } = 250;

    public SteeringConfig Steering { get; set; } = new();
    public AxisConfig Throttle { get; set; } = new();
    public AxisConfig Brake { get; set; } = new();
    public AxisConfig Clutch { get; set; } = new();
    public AxisConfig Handbrake { get; set; } = new();

    /// <summary>Physical button name to vJoy button number (1..32); 0 means unassigned.</summary>
    public Dictionary<string, int> VJoyButtons { get; set; } = DefaultVJoyButtons();

    /// <summary>Physical button name to an <see cref="XboxButton"/> name, or "None".</summary>
    public Dictionary<string, string> XboxButtons { get; set; } = DefaultXboxButtons();

    /// <summary>Per-wheel calibration, keyed by <see cref="WheelKey"/> ("VVVV:PPPP", upper-case hex).</summary>
    public Dictionary<string, WheelCalibration> Calibrations { get; set; } = new();

    public const int MaxCalibrations = 32;

    /// <summary>"044F:B671" for a device, or "" when there is none.</summary>
    public static string WheelKey(DeviceInfo? d) => d == null ? "" : $"{d.VendorId & 0xFFFF:X4}:{d.ProductId & 0xFFFF:X4}";

    private static bool IsWheelKey(string? k) =>
        k is { Length: 9 } && k[4] == ':' && k.Where((c, i) => i != 4).All(Uri.IsHexDigit) && k == k.ToUpperInvariant();

    /// <summary>The calibration for this wheel, or null.</summary>
    public WheelCalibration? CalibrationFor(string key) =>
        key.Length > 0 && Calibrations != null && Calibrations.TryGetValue(key, out var c) ? c : null;

    /// <summary>
    /// Every button a real wheel has lands in vJoy 1..12, so it works even when vJoy is set up with few buttons
    /// (its default is 8; the 458 Spider has 12): face/menu buttons 1..6 (Menu, View, A, B, X, Y on the 458 Spider),
    /// gear paddles 7..8, D-pad 9..12. Button7..16, which the 458 Spider never reports, follow at 13..22.
    /// </summary>
    public static Dictionary<string, int> DefaultVJoyButtons()
    {
        var d = new Dictionary<string, int>();
        for (int i = 1; i <= 6; i++) d[$"Button{i}"] = i;
        d["PreviousGear"] = 7;
        d["NextGear"] = 8;
        d["DPadUp"] = 9;
        d["DPadDown"] = 10;
        d["DPadLeft"] = 11;
        d["DPadRight"] = 12;
        for (int i = 7; i <= 16; i++) d[$"Button{i}"] = i + 6;
        return d;
    }

    // The version 1 default (Button1..16 -> 1..16, paddles 17-18, D-pad 19-22). Paddles and D-pad were lost on a
    // vJoy device with fewer than 22 buttons.
    private static Dictionary<string, int> DefaultVJoyButtonsV1()
    {
        var d = new Dictionary<string, int>();
        for (int i = 1; i <= 16; i++) d[$"Button{i}"] = i;
        d["PreviousGear"] = 17; d["NextGear"] = 18;
        d["DPadUp"] = 19; d["DPadDown"] = 20; d["DPadLeft"] = 21; d["DPadRight"] = 22;
        return d;
    }

    public static Dictionary<string, string> DefaultXboxButtons()
    {
        var d = new Dictionary<string, string>();
        foreach (var n in PhysButtons.Names) d[n] = nameof(XboxButton.None);
        d["DPadUp"] = nameof(XboxButton.DPadUp);
        d["DPadDown"] = nameof(XboxButton.DPadDown);
        d["DPadLeft"] = nameof(XboxButton.DPadLeft);
        d["DPadRight"] = nameof(XboxButton.DPadRight);
        d["NextGear"] = nameof(XboxButton.RightShoulder);
        d["PreviousGear"] = nameof(XboxButton.LeftShoulder);
        d["Button1"] = nameof(XboxButton.Start);
        d["Button2"] = nameof(XboxButton.Back);
        d["Button3"] = nameof(XboxButton.A);
        d["Button4"] = nameof(XboxButton.B);
        d["Button5"] = nameof(XboxButton.X);
        d["Button6"] = nameof(XboxButton.Y);
        return d;
    }

    /// <summary>Parses a single Xbox button name. Anything else (unknown, several flags) is None.</summary>
    public static XboxButton ParseXbox(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return XboxButton.None;
        if (!Enum.TryParse<XboxButton>(name.Trim(), ignoreCase: true, out var v)) return XboxButton.None;
        // Reject numeric strings and comma-separated flag combinations.
        if (!Enum.IsDefined(v)) return XboxButton.None;
        return v;
    }

    /// <summary>Clamps everything into valid ranges and fills missing entries with defaults. Returns this.</summary>
    public BridgeConfig Sanitize()
    {
        // Migration 1 -> 2: replace the old default button map, but only if the person never changed it.
        if (Version < 2 && VJoyButtons != null && DefaultVJoyButtonsV1().All(kv => VJoyButtons.TryGetValue(kv.Key, out var v) && v == kv.Value))
            VJoyButtons = DefaultVJoyButtons();
        Version = CurrentVersion;
        if (!Enum.IsDefined(Backend)) Backend = BackendKind.VJoy;
        VJoyDevice = Math.Clamp(VJoyDevice, 1, 16);
        PollHz = Math.Clamp(PollHz, 30, 1000);

        Steering ??= new SteeringConfig();
        Throttle ??= new AxisConfig();
        Brake ??= new AxisConfig();
        Clutch ??= new AxisConfig();
        Handbrake ??= new AxisConfig();
        Steering.Clamp();
        Throttle.Clamp();
        Brake.Clamp();
        Clutch.Clamp();
        Handbrake.Clamp();

        var vjDefaults = DefaultVJoyButtons();
        var vj = new Dictionary<string, int>();
        foreach (var n in PhysButtons.Names)
        {
            if (VJoyButtons != null && VJoyButtons.TryGetValue(n, out var v)) vj[n] = Math.Clamp(v, 0, 32);
            else vj[n] = vjDefaults.GetValueOrDefault(n);
        }
        VJoyButtons = vj;

        var xbDefaults = DefaultXboxButtons();
        var xb = new Dictionary<string, string>();
        foreach (var n in PhysButtons.Names)
        {
            string? raw = null;
            if (XboxButtons != null && XboxButtons.TryGetValue(n, out var s)) raw = s;
            else raw = xbDefaults.GetValueOrDefault(n);
            xb[n] = ParseXbox(raw).ToString();
        }
        XboxButtons = xb;

        // Calibrations: well-formed keys only, a bounded number, every value clamped.
        var cal = new Dictionary<string, WheelCalibration>();
        if (Calibrations != null)
            foreach (var (k, v) in Calibrations)
            {
                if (v == null || !IsWheelKey(k) || cal.Count >= MaxCalibrations) continue;
                v.Clamp();
                cal[k] = v;
            }
        Calibrations = cal;
        return this;
    }

    public BridgeConfig Clone() =>
        JsonSerializer.Deserialize<BridgeConfig>(JsonSerializer.Serialize(this, Json.Options), Json.Options)!.Sanitize();

    public static BridgeConfig CreateDefault() => new BridgeConfig().Sanitize();
}

/// <summary>Loads and saves the config as JSON.</summary>
public sealed class ConfigStore
{
    public string Path { get; }

    public ConfigStore(string path) => Path = path;

    public static string DefaultPath => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WheelBridge", "config.json");

    /// <summary>Returns the saved config, or defaults if missing or unreadable (a broken file is kept as .bad).</summary>
    public BridgeConfig Load()
    {
        try
        {
            if (!File.Exists(Path)) return BridgeConfig.CreateDefault();
            var text = File.ReadAllText(Path);
            var cfg = JsonSerializer.Deserialize<BridgeConfig>(text, Json.Options);
            return (cfg ?? new BridgeConfig()).Sanitize();
        }
        catch
        {
            try { File.Copy(Path, Path + ".bad", overwrite: true); } catch { /* best effort */ }
            return BridgeConfig.CreateDefault();
        }
    }

    public void Save(BridgeConfig config)
    {
        var dir = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = Path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(config, Json.Pretty));
        File.Move(tmp, Path, overwrite: true);
    }
}
