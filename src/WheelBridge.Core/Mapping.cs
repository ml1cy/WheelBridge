namespace WheelBridge.Core;

/// <summary>Calibration maths shared by the engine (and mirrored by the web UI's curve preview).</summary>
public static class Curves
{
    /// <summary>Deadzone, saturation and gamma applied to a 0..1 magnitude.</summary>
    public static float ShapeUnit(float x, double deadzone, double saturation, double gamma)
    {
        if (float.IsNaN(x)) return 0;
        x = Math.Clamp(x, 0f, 1f);
        double dz = Math.Clamp(deadzone, 0, 0.9);
        double sat = Math.Clamp(saturation, dz + 0.05, 1.0);
        if (x <= dz) return 0;
        double t = Math.Clamp((x - dz) / (sat - dz), 0, 1);
        double g = Math.Clamp(gamma, 0.2, 5.0);
        return (float)Math.Pow(t, g);
    }

    /// <summary>
    /// Wheel calibration: raw steering to -1..1 around the measured centre (each side scaled to its own end stop),
    /// raw pedals to 0..1 between the measured released and floored values.
    /// </summary>
    public static float CalibrateSteer(float raw, WheelCalibration c)
    {
        if (float.IsNaN(raw)) return 0;
        double v = raw < c.SteerCentre
            ? (raw - c.SteerCentre) / (c.SteerCentre - c.SteerLeft)
            : (raw - c.SteerCentre) / (c.SteerRight - c.SteerCentre);
        return (float)Math.Clamp(v, -1, 1);
    }

    public static float CalibratePedal(float raw, double min, double max)
    {
        if (float.IsNaN(raw)) return 0;
        return (float)Math.Clamp((raw - min) / (max - min), 0, 1);
    }

    /// <summary>Pedal: 0..1 in, 0..1 out.</summary>
    public static float Pedal(float raw, AxisConfig c)
    {
        raw = float.IsNaN(raw) ? 0 : Math.Clamp(raw, 0f, 1f);
        if (c.Invert) raw = 1f - raw;
        return ShapeUnit(raw, c.Deadzone, c.Saturation, c.Gamma);
    }

    /// <summary>Steering: -1..1 in, -1..1 out.</summary>
    public static float Steer(float raw, SteeringConfig c)
    {
        if (float.IsNaN(raw)) raw = 0;
        double v = c.Invert ? -raw : raw;
        v = (v + c.Trim) / Math.Clamp(c.Range, 0.1, 1.0);
        v = Math.Clamp(v, -1, 1);
        float mag = ShapeUnit((float)Math.Abs(v), c.Deadzone, c.Saturation, c.Gamma);
        return v < 0 ? -mag : mag;
    }
}

/// <summary>Turns raw wheel readings into output values for a given (immutable) config.</summary>
public sealed class Mapper
{
    private readonly BridgeConfig _c;
    private readonly WheelCalibration? _cal;

    /// <summary>The wheel this mapper was built for (selects the calibration).</summary>
    public string WheelKey { get; }
    private readonly int[] _vjoy = new int[PhysButtons.Count];
    private readonly XboxButton[] _xbox = new XboxButton[PhysButtons.Count];

    /// <summary>The config must not be modified after it is passed in.</summary>
    public Mapper(BridgeConfig config, string wheelKey = "")
    {
        _c = config;
        WheelKey = wheelKey;
        _cal = config.CalibrationFor(wheelKey);
        for (int i = 0; i < PhysButtons.Count; i++)
        {
            var name = PhysButtons.Names[i];
            _vjoy[i] = config.VJoyButtons.TryGetValue(name, out var v) && v >= 1 && v <= 32 ? v : 0;
            _xbox[i] = config.XboxButtons.TryGetValue(name, out var x) ? BridgeConfig.ParseXbox(x) : XboxButton.None;
        }
    }

    public OutputState Map(in WheelState input)
    {
        var s = input;
        if (_cal != null)
        {
            s.Steering = Curves.CalibrateSteer(s.Steering, _cal);
            s.Throttle = Curves.CalibratePedal(s.Throttle, _cal.ThrottleMin, _cal.ThrottleMax);
            s.Brake = Curves.CalibratePedal(s.Brake, _cal.BrakeMin, _cal.BrakeMax);
        }
        var o = new OutputState
        {
            Steering = Curves.Steer(s.Steering, _c.Steering),
            Throttle = Curves.Pedal(s.Throttle, _c.Throttle),
            Brake = Curves.Pedal(s.Brake, _c.Brake),
            Clutch = s.HasClutch ? Curves.Pedal(s.Clutch, _c.Clutch) : 0f,
            Handbrake = s.HasHandbrake ? Curves.Pedal(s.Handbrake, _c.Handbrake) : 0f,
        };

        uint b = s.Buttons & PhysButtons.Mask;
        for (int i = 0; b != 0 && i < PhysButtons.Count; i++, b >>= 1)
        {
            if ((b & 1u) == 0) continue;
            if (_vjoy[i] > 0) o.VJoyButtons |= 1u << (_vjoy[i] - 1);
            o.XboxButtons |= _xbox[i];
        }
        return o;
    }
}
