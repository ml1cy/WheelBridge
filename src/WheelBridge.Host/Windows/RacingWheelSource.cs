#if WB_WINDOWS
using Windows.Gaming.Input;
using WheelBridge.Core;

namespace WheelBridge.Host;

/// <summary>
/// Reads the wheel through Windows.Gaming.Input.RacingWheel, the API that Microsoft's own games use
/// and the one Windows exposes Xbox-style wheels through.
/// </summary>
internal sealed class RacingWheelSource : IWheelSource
{
    private readonly object _lock = new();
    private RacingWheel? _wheel;
    private DeviceInfo? _info;
    private bool _hasClutch;
    private bool _hasHandbrake;
    private long _lastScan;

    public RacingWheelSource()
    {
        // Events are the fast path; TryRead also rescans every half second in case they never fire
        // for a window-less process.
        RacingWheel.RacingWheelAdded += (_, _) => Rescan();
        RacingWheel.RacingWheelRemoved += (_, _) => Rescan();
        Rescan();
    }

    public DeviceInfo? Device
    {
        get { lock (_lock) return _info; }
    }

    private void Rescan()
    {
        lock (_lock)
        {
            _lastScan = Environment.TickCount64;
            var wheels = RacingWheel.RacingWheels;
            // Most recently connected wheel wins.
            RacingWheel? w = wheels.Count > 0 ? wheels[wheels.Count - 1] : null;
            if (Equals(w, _wheel)) return;

            _wheel = w;
            if (w == null)
            {
                _info = null;
                _hasClutch = _hasHandbrake = false;
                Log.Info("Wheel disconnected.");
                return;
            }

            _info = Describe(w);
            try { _hasClutch = w.HasClutch; } catch { _hasClutch = false; }
            try { _hasHandbrake = w.HasHandbrake; } catch { _hasHandbrake = false; }
            Log.Info($"Wheel connected: {_info.Name} (VID {_info.VendorId:X4}, PID {_info.ProductId:X4}), " +
                     $"clutch={_hasClutch}, handbrake={_hasHandbrake}, force-feedback motor={_info.HasForceFeedback}");
        }
    }

    private static DeviceInfo Describe(RacingWheel w)
    {
        var info = new DeviceInfo { Name = "Racing wheel" };
        try
        {
            var raw = RawGameController.FromGameController(w);
            if (raw != null)
            {
                info.Name = string.IsNullOrWhiteSpace(raw.DisplayName) ? info.Name : raw.DisplayName;
                info.VendorId = raw.HardwareVendorId;
                info.ProductId = raw.HardwareProductId;
            }
        }
        catch { /* identity is nice to have, not required */ }
        try { info.HasForceFeedback = w.WheelMotor != null; } catch { }
        return info;
    }

    public bool TryRead(out WheelState state)
    {
        state = default;
        RacingWheel? w;
        bool hasClutch, hasHandbrake;
        lock (_lock)
        {
            if (Environment.TickCount64 - _lastScan > 500) Rescan();
            w = _wheel;
            hasClutch = _hasClutch;
            hasHandbrake = _hasHandbrake;
        }
        if (w == null) return false;

        RacingWheelReading r;
        try
        {
            r = w.GetCurrentReading();
        }
        catch
        {
            Rescan();
            return false;
        }

        state.Steering = (float)r.Wheel;
        state.Throttle = (float)r.Throttle;
        state.Brake = (float)r.Brake;
        state.Clutch = (float)r.Clutch;
        state.Handbrake = (float)r.Handbrake;
        // RacingWheelButtons is a flags enum whose bit order should match PhysButtons.Names. Keep every bit so
        // --probe can reveal unexpected ones; the Mapper ignores bits beyond PhysButtons.Mask.
        state.Buttons = (uint)r.Buttons;
        state.Timestamp = r.Timestamp;
        // The wheel reports only on change; until its first report the reading is all zeros with timestamp 0.
        state.Waiting = r.Timestamp == 0;
        state.HasClutch = hasClutch;
        state.HasHandbrake = hasHandbrake;
        return true;
    }

    public void Dispose() { }
}
#endif
