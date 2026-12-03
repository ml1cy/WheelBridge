#if WB_WINDOWS
using System.Text.Json;
using Windows.Gaming.Input;
using WheelBridge.Core;

namespace WheelBridge.Host;

/// <summary>
/// `--devices`: lists every game controller Windows.Gaming.Input knows about, under every type it offers, with one
/// raw reading each. This is the diagnostic for "the wheel is not detected": it shows whether Windows sees the
/// wheel at all, and if so whether it classes it as a racing wheel, a gamepad, or only a generic controller.
/// </summary>
internal static class DeviceList
{
    public static void Run(TextWriter output, int waitMs)
    {
        void Emit(object line)
        {
            output.WriteLine(JsonSerializer.Serialize(line, Json.Options));
            output.Flush();
        }

        // The collections fill asynchronously after the first access, so subscribe and give them time.
        int added = 0;
        RawGameController.RawGameControllerAdded += (_, _) => Interlocked.Increment(ref added);
        Gamepad.GamepadAdded += (_, _) => Interlocked.Increment(ref added);
        RacingWheel.RacingWheelAdded += (_, _) => Interlocked.Increment(ref added);
        _ = RawGameController.RawGameControllers;
        _ = Gamepad.Gamepads;
        _ = RacingWheel.RacingWheels;
        var end = Environment.TickCount64 + waitMs;
        while (Environment.TickCount64 < end) Thread.Sleep(100);

        int Count(Func<int> f) { try { return f(); } catch { return -1; } }
        Emit(new
        {
            type = "collections",
            waitedMs = waitMs,
            addedEvents = added,
            rawGameControllers = Count(() => RawGameController.RawGameControllers.Count),
            racingWheels = Count(() => RacingWheel.RacingWheels.Count),
            gamepads = Count(() => Gamepad.Gamepads.Count),
            arcadeSticks = Count(() => ArcadeStick.ArcadeSticks.Count),
            flightSticks = Count(() => FlightStick.FlightSticks.Count),
            uiNavigationControllers = Count(() => UINavigationController.UINavigationControllers.Count),
        });

        IReadOnlyList<RawGameController> raws;
        try { raws = RawGameController.RawGameControllers.ToList(); }
        catch (Exception ex) { Emit(new { type = "error", where = "RawGameControllers", message = ex.Message }); return; }

        int index = 0;
        foreach (var raw in raws)
        {
            object? reading = null;
            try
            {
                var buttons = new bool[raw.ButtonCount];
                var switches = new GameControllerSwitchPosition[raw.SwitchCount];
                var axes = new double[raw.AxisCount];
                ulong ts = raw.GetCurrentReading(buttons, switches, axes);
                reading = new
                {
                    timestamp = ts,
                    axes = axes.Select(a => Math.Round(a, 4)).ToArray(),
                    buttonsDown = Enumerable.Range(0, buttons.Length).Where(i => buttons[i]).ToArray(),
                    switches = switches.Select(s => s.ToString()).ToArray(),
                };
            }
            catch (Exception ex) { reading = new { error = ex.Message }; }

            bool Is(Func<object?> f) { try { return f() != null; } catch { return false; } }
            Emit(new
            {
                type = "controller",
                index = index++,
                name = SafeStr(() => raw.DisplayName),
                vidPid = SafeStr(() => $"{raw.HardwareVendorId:X4}:{raw.HardwareProductId:X4}"),
                nonRoamableId = SafeStr(() => raw.NonRoamableId),
                isWireless = SafeStr(() => raw.IsWireless.ToString()),
                axisCount = Count(() => raw.AxisCount),
                buttonCount = Count(() => raw.ButtonCount),
                switchCount = Count(() => raw.SwitchCount),
                asRacingWheel = Is(() => RacingWheel.FromGameController(raw)),
                asGamepad = Is(() => Gamepad.FromGameController(raw)),
                asArcadeStick = Is(() => ArcadeStick.FromGameController(raw)),
                asFlightStick = Is(() => FlightStick.FromGameController(raw)),
                asUiNavigation = Is(() => UINavigationController.FromGameController(raw)),
                reading,
            });
        }

        // Typed views, in case one exists without a matching raw entry.
        foreach (var w in SafeOr(() => RacingWheel.RacingWheels.ToList(), new List<RacingWheel>()))
        {
            object r;
            try
            {
                var x = w.GetCurrentReading();
                r = new { wheel = Math.Round(x.Wheel, 4), throttle = Math.Round(x.Throttle, 4), brake = Math.Round(x.Brake, 4), buttons = (uint)x.Buttons };
            }
            catch (Exception ex) { r = new { error = ex.Message }; }
            Emit(new { type = "racingWheel", maxWheelAngle = SafeNum(() => w.MaxWheelAngle), hasClutch = SafeBool(() => w.HasClutch), reading = r });
        }
        foreach (var g in SafeOr(() => Gamepad.Gamepads.ToList(), new List<Gamepad>()))
        {
            object r;
            try
            {
                var x = g.GetCurrentReading();
                r = new
                {
                    leftX = Math.Round(x.LeftThumbstickX, 4), leftY = Math.Round(x.LeftThumbstickY, 4),
                    leftTrigger = Math.Round(x.LeftTrigger, 4), rightTrigger = Math.Round(x.RightTrigger, 4),
                    buttons = x.Buttons.ToString(),
                };
            }
            catch (Exception ex) { r = new { error = ex.Message }; }
            Emit(new { type = "gamepad", reading = r });
        }
        Emit(new { type = "done", controllers = raws.Count });
    }

    private static string SafeStr(Func<string> f)
    {
        try { return f(); } catch (Exception ex) { return "error: " + ex.Message; }
    }

    private static T SafeOr<T>(Func<T> f, T fallback)
    {
        try { return f(); } catch { return fallback; }
    }

    private static object SafeNum(Func<double> f)
    {
        try { return Math.Round(f(), 2); } catch { return "unknown"; }
    }

    private static object SafeBool(Func<bool> f)
    {
        try { return f(); } catch { return "unknown"; }
    }
}
#endif
