using System.Diagnostics;

namespace WheelBridge.Core;

/// <summary>A fake wheel that sweeps its axes and presses buttons. For testing without hardware.</summary>
public sealed class SimulatedWheelSource : IWheelSource
{
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    public DeviceInfo? Device { get; } = new DeviceInfo
    {
        Name = "Simulated wheel (no hardware)",
        VendorId = 0,
        ProductId = 0,
        HasForceFeedback = false,
    };

    public bool TryRead(out WheelState state)
    {
        double t = _clock.Elapsed.TotalSeconds;
        state = new WheelState
        {
            Steering = (float)(Math.Sin(t * 0.7) * 0.95),
            Throttle = (float)Math.Clamp(Math.Sin(t * 0.45) * 1.3, 0, 1),
            Brake = (float)Math.Clamp(-Math.Sin(t * 0.45) * 1.3, 0, 1),
            HasClutch = false,
            HasHandbrake = false,
            // Like a real wheel, a new report roughly every 4 ms.
            Timestamp = (ulong)(_clock.Elapsed.Ticks / TimeSpan.TicksPerMillisecond / 4 * 4000),
        };
        int slot = (int)(t / 1.2) % (PhysButtons.Count + 2);
        if (slot < PhysButtons.Count && (t % 1.2) < 0.6) state.Buttons = 1u << slot;
        return true;
    }

    public void Dispose() { }
}

/// <summary>A backend that accepts everything and sends it nowhere. For previews and tests.</summary>
public sealed class NullBackend : IOutputBackend
{
    public NullBackend(string description) => Description = description;
    public string Description { get; }
    public OutputState Last { get; private set; }
    public int Sends { get; private set; }

    public void Send(in OutputState state)
    {
        Last = state;
        Sends++;
    }

    public void Dispose() { }
}
