#if WB_WINDOWS
using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Targets;
using Nefarius.ViGEm.Client.Targets.Xbox360;
using WheelBridge.Core;

namespace WheelBridge.Host;

/// <summary>
/// Presents the wheel as a standard Xbox 360 controller through the ViGEmBus driver.
/// Steering is the left stick, brake/throttle are the triggers, clutch and handbrake go to the right stick.
/// </summary>
internal sealed class Xbox360Backend : IOutputBackend
{
    private static readonly (XboxButton Ours, Xbox360Button Theirs)[] ButtonTable =
    {
        (XboxButton.DPadUp, Xbox360Button.Up),
        (XboxButton.DPadDown, Xbox360Button.Down),
        (XboxButton.DPadLeft, Xbox360Button.Left),
        (XboxButton.DPadRight, Xbox360Button.Right),
        (XboxButton.Start, Xbox360Button.Start),
        (XboxButton.Back, Xbox360Button.Back),
        (XboxButton.LeftThumb, Xbox360Button.LeftThumb),
        (XboxButton.RightThumb, Xbox360Button.RightThumb),
        (XboxButton.LeftShoulder, Xbox360Button.LeftShoulder),
        (XboxButton.RightShoulder, Xbox360Button.RightShoulder),
        (XboxButton.Guide, Xbox360Button.Guide),
        (XboxButton.A, Xbox360Button.A),
        (XboxButton.B, Xbox360Button.B),
        (XboxButton.X, Xbox360Button.X),
        (XboxButton.Y, Xbox360Button.Y),
    };

    private readonly ViGEmClient _client;
    private readonly IXbox360Controller _pad;
    private bool _disposed;

    public string Description => "Virtual Xbox 360 controller (ViGEm)";

    public Xbox360Backend()
    {
        try
        {
            _client = new ViGEmClient();
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                "Could not connect to the ViGEmBus driver (" + ex.Message + "). Install ViGEmBus, then WheelBridge will connect automatically.");
        }

        try
        {
            _pad = _client.CreateXbox360Controller();
            _pad.AutoSubmitReport = false;
            _pad.Connect();
        }
        catch
        {
            _client.Dispose();
            throw;
        }
    }

    private static short Axis(float v) => (short)Math.Round(Math.Clamp(v, -1f, 1f) * 32767f);
    private static byte Trigger(float v) => (byte)Math.Round(Math.Clamp(v, 0f, 1f) * 255f);

    public void Send(in OutputState s)
    {
        _pad.SetAxisValue(Xbox360Axis.LeftThumbX, Axis(s.Steering));
        _pad.SetSliderValue(Xbox360Slider.LeftTrigger, Trigger(s.Brake));
        _pad.SetSliderValue(Xbox360Slider.RightTrigger, Trigger(s.Throttle));
        _pad.SetAxisValue(Xbox360Axis.RightThumbY, Axis(s.Clutch));
        _pad.SetAxisValue(Xbox360Axis.RightThumbX, Axis(s.Handbrake));
        foreach (var (ours, theirs) in ButtonTable)
            _pad.SetButtonState(theirs, (s.XboxButtons & ours) != 0);
        _pad.SubmitReport();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _pad.Disconnect(); } catch { }
        try { _client.Dispose(); } catch { }
    }
}
#endif
