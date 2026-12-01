# WheelBridge

Makes an Xbox-only racing wheel (built for the Thrustmaster Ferrari 458 Spider, an Xbox One wheel) usable in any PC game, with
Assetto Corsa / NoHesi as the main target.

These wheels show up to Windows as a *racing wheel* through `Windows.Gaming.Input`, which Microsoft's own games
(Forza) read, but most other games only look for DirectInput or XInput gamepads and ignore them. WheelBridge reads
the wheel the Microsoft way and re-publishes it as a virtual device those games do understand.

```
 physical wheel ──> Windows.Gaming.Input.RacingWheel ──> calibrate + remap ──┬─> vJoy      (DirectInput wheel)
                                                                             └─> ViGEm     (Xbox 360 pad)
                                      settings page  http://127.0.0.1:5885  <─┘
```

> **Status:** the engine, calibration, button mapping and settings page are tested. The three pieces that touch
> Windows and real hardware (reading the wheel, vJoy output, ViGEm output) have **not yet been run on a real
> machine**. See [CLAUDE.md](CLAUDE.md) for exactly what is verified and the first-run checklist.

## Use it

**Requirements:** Windows 10/11, and a **signed** vJoy build for the DirectInput output. The original vJoy's driver
is not signed for current Windows; the njz3 fork's README points to
[BrunnerInnovation/vJoy](https://github.com/BrunnerInnovation/vJoy/releases) as the place for the signed Windows 10/11
build (it names version 2.2.2.0). Check that page for the current installer before downloading anything. ViGEmBus is
only needed for the Xbox 360 output, and it is retired upstream (it still works, but receives no updates).

1. Install vJoy, open **Configure vJoy**, and set up **device 1** with axes **X, Y, Z, Rx, Ry** and **32 buttons**
   (no POV hats, no force feedback). Apply.
2. Get `WheelBridge.exe`: build it with `scripts\build.ps1` (output in `dist\`), or download the artifact from the
   latest successful run under the repo's **Actions** tab.
3. Run `WheelBridge.exe --open`. It runs in the background with no window and opens the settings page.
4. On the page, confirm your wheel appears at the top (with its USB IDs) and that the live bars move.
5. In **Assetto Corsa** (or Content Manager), choose the *vJoy Device* and assign steering to the X axis, throttle
   to Y, brake to Z by moving each control on the wheel.

To start it at sign-in: `scripts\autostart.ps1` (undo with `-Remove`). Re-open the page any time with
`WheelBridge.exe --open`. Settings are saved to `%AppData%\WheelBridge\config.json` and logs to
`%AppData%\WheelBridge\wheelbridge.log`.

## What you can tune

- **Steering:** lock range (how much wheel rotation = full lock), centre trim, deadzone, saturation, response curve, invert.
- **Pedals** (and clutch / handbrake if your wheel has them): deadzone, saturation, response curve, invert.
- **Buttons:** press a wheel button, see its row light up, choose the vJoy button and Xbox button it becomes.
- **Output:** vJoy wheel, virtual Xbox 360 controller, or off.

## Limits

- **No force feedback.** The 458 Spider has no force-feedback motor, so games cannot push back on the wheel.
- Windows only for real use. On Linux/macOS the host runs with a simulated wheel for development.

## Develop

```
dotnet build WheelBridge.sln
dotnet run --project tests/WheelBridge.Tests
dotnet run --project src/WheelBridge.Host -- --simulate --dry-run --open    # no hardware needed
```

Flags: `--open`, `--port <n>`, `--config <path>`, `--simulate` (fake wheel), `--dry-run` (no virtual device), `--help`.

## Layout

| Path | What |
|---|---|
| `src/WheelBridge.Core` | Platform-neutral engine: config, calibration maths, button mapping, polling loop. No dependencies. |
| `src/WheelBridge.Host` | The background process: HTTP API + settings page (`ui/index.html`) and, under `Windows/`, the wheel reader and the vJoy / ViGEm backends. |
| `tests/WheelBridge.Tests` | Dependency-free test runner (27 tests). |
| `scripts/` | `build.ps1`, `autostart.ps1`, `nuget.offline.config`. |

## Background

Inspired by [camren-m/XboxWheelCompatibility](https://github.com/camren-m/XboxWheelCompatibility) (MIT, archived),
which injects a fake gamepad via `InputInjector`. This is a from-scratch rewrite that shares no code with it; it
fixes the bugs found in that code (stop never stopped the loop, starting twice duplicated handlers, constant
injection, no calibration or mapping) and adds a DirectInput output, which is what Assetto Corsa wants.
