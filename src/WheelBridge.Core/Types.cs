namespace WheelBridge.Core;

/// <summary>One snapshot of the physical wheel, already normalised.</summary>
public struct WheelState
{
    /// <summary>-1 (full left) .. +1 (full right).</summary>
    public float Steering;
    /// <summary>0 (released) .. 1 (floored).</summary>
    public float Throttle;
    public float Brake;
    public float Clutch;
    public float Handbrake;
    /// <summary>Bit i is pressed when <see cref="PhysButtons.Names"/>[i] is held.</summary>
    public uint Buttons;
    /// <summary>
    /// The source's own timestamp for this reading (microseconds, arbitrary epoch), or 0 if it has none.
    /// It changes when the device delivers a new report, so a frozen value means no fresh input is arriving.
    /// Not part of the mapped output.
    /// </summary>
    public ulong Timestamp;
    /// <summary>
    /// True when the wheel is present but has not sent a report yet. Some wheels (the 458 Spider) report only on
    /// change, so right after start-up every value reads 0 until a control moves. Those zeros are not real input:
    /// the engine holds neutral output instead of mapping them.
    /// </summary>
    public bool Waiting;
    public bool HasClutch;
    public bool HasHandbrake;
}

/// <summary>Names of the physical buttons Windows reports for a racing wheel, in bit order.</summary>
public static class PhysButtons
{
    public static readonly string[] Names =
    {
        "PreviousGear", "NextGear", "DPadUp", "DPadDown", "DPadLeft", "DPadRight",
        "Button1", "Button2", "Button3", "Button4", "Button5", "Button6", "Button7", "Button8",
        "Button9", "Button10", "Button11", "Button12", "Button13", "Button14", "Button15", "Button16",
    };

    public static int Count => Names.Length;

    /// <summary>Mask covering every defined physical button bit.</summary>
    public static uint Mask => (1u << Count) - 1u;
}

public sealed class DeviceInfo
{
    public string Name { get; set; } = "";
    public int VendorId { get; set; }
    public int ProductId { get; set; }
    /// <summary>True when Windows exposes a force-feedback motor for this wheel.</summary>
    public bool HasForceFeedback { get; set; }
}

[Flags]
public enum XboxButton : ushort
{
    None = 0,
    DPadUp = 1 << 0,
    DPadDown = 1 << 1,
    DPadLeft = 1 << 2,
    DPadRight = 1 << 3,
    Start = 1 << 4,
    Back = 1 << 5,
    LeftThumb = 1 << 6,
    RightThumb = 1 << 7,
    LeftShoulder = 1 << 8,
    RightShoulder = 1 << 9,
    Guide = 1 << 10,
    A = 1 << 12,
    B = 1 << 13,
    X = 1 << 14,
    Y = 1 << 15,
}

public enum BackendKind
{
    /// <summary>Do not emit anything.</summary>
    Off,
    /// <summary>Virtual DirectInput joystick/wheel via vJoy. Best for Assetto Corsa.</summary>
    VJoy,
    /// <summary>Virtual Xbox 360 controller via ViGEmBus.</summary>
    Xbox360,
}

/// <summary>What gets sent to the virtual device after calibration/mapping.</summary>
public struct OutputState : IEquatable<OutputState>
{
    /// <summary>-1..+1</summary>
    public float Steering;
    /// <summary>0..1</summary>
    public float Throttle;
    public float Brake;
    public float Clutch;
    public float Handbrake;
    /// <summary>Bit n-1 set means vJoy button n is down (1..32).</summary>
    public uint VJoyButtons;
    public XboxButton XboxButtons;

    private const float Epsilon = 1f / 65536f;

    public readonly bool Equals(OutputState o) =>
        VJoyButtons == o.VJoyButtons && XboxButtons == o.XboxButtons &&
        Close(Steering, o.Steering) && Close(Throttle, o.Throttle) && Close(Brake, o.Brake) &&
        Close(Clutch, o.Clutch) && Close(Handbrake, o.Handbrake);

    public override readonly bool Equals(object? obj) => obj is OutputState o && Equals(o);
    public override readonly int GetHashCode() => HashCode.Combine(VJoyButtons, XboxButtons);
    public static bool operator ==(OutputState a, OutputState b) => a.Equals(b);
    public static bool operator !=(OutputState a, OutputState b) => !a.Equals(b);

    private static bool Close(float a, float b) => MathF.Abs(a - b) < Epsilon;
}

/// <summary>Reads the physical wheel.</summary>
public interface IWheelSource : IDisposable
{
    /// <summary>Fills <paramref name="state"/>; returns false when no wheel is present.</summary>
    bool TryRead(out WheelState state);

    /// <summary>Description of the wheel currently in use, or null.</summary>
    DeviceInfo? Device { get; }
}

/// <summary>A virtual device that games can see.</summary>
public interface IOutputBackend : IDisposable
{
    string Description { get; }

    /// <summary>Called when something changed. May throw if the device went away.</summary>
    void Send(in OutputState state);
}

/// <summary>Creates a backend. Must throw an exception with a helpful message if it cannot.</summary>
public delegate IOutputBackend BackendFactory(BackendKind kind, BridgeConfig config);
