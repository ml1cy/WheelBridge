# WheelBridge

Makes Xbox racing wheels work in **any PC game**. It was built for the Thrustmaster Ferrari 458 Spider (an Xbox One
wheel), and Assetto Corsa / NoHesi is the first target.

Xbox wheels show up in Windows as a *racing wheel* through `Windows.Gaming.Input`. Microsoft's own games (Forza)
read that, but most other games only look for DirectInput or XInput devices and ignore the wheel. WheelBridge reads
the wheel the way Microsoft's games do and re-publishes it as a virtual device those other games understand.

```
 physical wheel ──> Windows.Gaming.Input.RacingWheel ──> calibrate + remap ──┬─> vJoy      (DirectInput wheel)
                                                                             └─> ViGEm     (Xbox 360 pad)
                                      settings page  http://127.0.0.1:5885  <─┘
```

> **Status: early, but it drives Assetto Corsa on NoHesi** (2026-12-03, Thrustmaster 458 Spider).
> On Windows 11 25H2 the wheel is invisible to normal user programs, so WheelBridge runs as a Windows **SYSTEM**
> service and feeds a vJoy device. That path works end to end on real hardware. Not done yet: a calibration wizard,
> recovery from unplug/sleep without a restart, and the Xbox 360 (ViGEm) output, which has never been run.
> See [PLAN.md](PLAN.md) for the roadmap and [CLAUDE.md](CLAUDE.md) for exactly what has been verified.

## Use it

**Requirements:** Windows 10/11, and a **signed** vJoy build for the DirectInput output. The original vJoy driver
is not signed for current Windows. The njz3 fork's README points to
[BrunnerInnovation/vJoy](https://github.com/BrunnerInnovation/vJoy/releases) for the signed Windows 10/11
build (it names version 2.2.2.0). Check that page for the current installer before downloading anything. ViGEmBus is
only needed for the Xbox 360 output; it is retired upstream (it still works, but gets no updates).

1. Install vJoy, open **Configure vJoy**, and set up **device 1** with axes **X, Y, Z, Rx, Ry** and **32 buttons**
   (no POV hats, no force feedback). Apply.
2. Get `WheelBridge.exe`: download the `WheelBridge-win-x64` artifact from the latest successful run under the repo's
   **Actions** tab, or build it yourself with `scripts\build.ps1` (output in `dist\`).
3. Run `WheelBridge.exe --install` and approve the admin prompt. It copies itself to `C:\Program Files\WheelBridge`,
   runs as a Windows service that starts with Windows, and opens the settings page. (A service is needed because
   Windows 11 shows some Xbox wheels, including the 458 Spider, only to the SYSTEM account.) Later, double-clicking
   `WheelBridge.exe` just opens the settings page. To update, run `--install` with the newer exe; to remove,
   `--uninstall`.
4. On the page, check that your wheel appears at the top (with its USB IDs) and that the live bars move.
5. In **Assetto Corsa** (or Content Manager), choose the *vJoy Device* and assign steering to the X axis, throttle
   to Y and brake to Z by moving each control on the wheel. Set AC's steering lock to your wheel's rotation (240° for
   the 458 Spider). **NoHesi** uses AC's own controls: bind in AC/Content Manager, even if the NoHesi launcher's
   screen does not list vJoy.

The service's settings are saved to `%ProgramData%\WheelBridge\config.json` and its log to
`%ProgramData%\WheelBridge\wheelbridge.log`. (Without the service, e.g. for development, WheelBridge runs as your user
with settings in `%AppData%\WheelBridge`; `scripts\autostart.ps1` starts that version at sign-in.)

## What you can tune

- **Calibration wizard:** about a minute: let the wheel come to rest three times, turn to each lock, press each pedal.
  It measures your wheel's real centre and end stops, suggests a deadzone that keeps the car straight when you let go,
  and tells you the steering lock to set in the game (240° for the 458 Spider).
- **Steering:** lock range (how much wheel rotation gives full lock), centre trim, deadzone, saturation, response curve, invert.
- **Pedals** (and clutch / handbrake if your wheel has them): deadzone, saturation, response curve, invert.
- **Buttons:** press a wheel button, see its row light up, and choose which vJoy button and Xbox button it becomes.
- **Output:** vJoy wheel, virtual Xbox 360 controller, or off.

## Hardware probe

`--probe` prints exactly what Windows reports for your wheel, as one JSON object per line. It creates no virtual
device and opens no settings page, so it is safe to run alongside WheelBridge or a game.

```
WheelBridge.exe --probe --seconds 20 --out probe.jsonl
```

| Line `type` | What it tells you |
|---|---|
| `device` | Wheel name, USB vendor/product ID, and whether Windows reports a clutch, handbrake or force-feedback motor |
| `reading` | Raw steering (-1..1), pedals (0..1) and button bits, written only when something changes |
| `press` / `release` | Which button bit changed and its name (unknown bits show as `bitN`) |
| `rate` | Once a second: loop rate, loop-interval jitter (mean / std / p99 / max in ms), fresh reports from the wheel |
| `summary` | At the end: min/max seen on every axis, and every button seen |

Options: `--hz <n>` (30..1000, default 500), `--seconds <n>` (default: until Ctrl+C), `--out <file>`.

**Guided session:** `scripts\probe-session.ps1` runs the probe through every measurement the project needs (centre,
full lock both ways, each pedal floored, each button, input while a game has focus, timing). It asks for one action
at a time, takes about 5 minutes, and writes a folder of probe files plus a `report.md` summary. It asks for admin
rights once: some wheels (the 458 Spider on Windows 11 25H2) are only visible to the SYSTEM account, so each probe runs
as SYSTEM through a temporary scheduled task that is removed afterwards. Use `-AsUser` to probe as yourself instead.

### Report your wheel

Any wheel Windows lists as a racing wheel should work, not just the 458 Spider. If you have a different Xbox wheel,
run `scripts\probe-session.ps1` (or the probe for 30 seconds while you turn fully left and right, press each pedal
all the way, and press every button once). Then open an issue with the output and your wheel's model name. It contains no personal data,
only what the wheel reports.

## Limits

- **No force feedback.** The 458 Spider has no force-feedback motor, so games cannot push back on the wheel.
- **Windows only** for real use. On Linux/macOS the host runs with a simulated wheel, for development.
- **Microsoft games** (Forza and others) already read the wheel natively. Turn the bridge off while playing them, or
  the game may see the wheel twice. Automatic per-game profiles that handle this are planned.

## Roadmap

From [PLAN.md](PLAN.md):

0. **Prove the hardware assumptions** *(done 2026-12-02)*: the real wheel was probed, its ranges and button map
   recorded, and the input path decided (read it from a SYSTEM-account service).
1. **Rock-solid in Assetto Corsa / NoHesi** *(next)*: run as a SYSTEM service, vJoy setup checks, reconnect after
   unplug or sleep, a calibration wizard.
2. **Tray app:** status icon, start with Windows, notifications.
3. **Any game:** per-game profiles that switch automatically when a game starts.
4. **Public release:** installer, signed releases, docs and a compatible wheels table.

## Develop

```bash
dotnet build WheelBridge.sln
dotnet run --project tests/WheelBridge.Tests                                    # 42 tests
dotnet run --project src/WheelBridge.Host -- --simulate --dry-run --open      # settings page with a fake wheel
dotnet run --project src/WheelBridge.Host -- --probe --simulate --seconds 3   # probe with a fake wheel
```

Flags: `--open`, `--port <n>`, `--config <path>`, `--simulate` (fake wheel), `--dry-run` (no virtual device),
`--probe` (see above), `--help`.

| Path | What |
|---|---|
| `src/WheelBridge.Core` | Platform-neutral engine: config, calibration maths, button mapping, polling loop, probe. No dependencies. |
| `src/WheelBridge.Host` | The background process: HTTP API and settings page (`ui/index.html`) and, under `Windows/`, the wheel reader and the vJoy / ViGEm backends. |
| `tests/WheelBridge.Tests` | Dependency-free test runner. |
| `scripts/` | `build.ps1`, `autostart.ps1`, `probe-session.ps1` (guided hardware session), `nuget.offline.config`. |

CI (GitHub Actions) builds and tests on Windows and Linux, runs the probe as a smoke test, and uploads
`WheelBridge.exe` as an artifact.

## Privacy

No telemetry. Everything stays on your PC. The settings page listens on `127.0.0.1` only and refuses requests from
other websites.

## Background

Inspired by [camren-m/XboxWheelCompatibility](https://github.com/camren-m/XboxWheelCompatibility) (MIT, archived),
which injects a fake gamepad through `InputInjector`. WheelBridge is a from-scratch rewrite that shares no code with
it. It avoids the bugs found in that code (stop never stopped the loop, starting twice duplicated handlers, constant
injection, no calibration or mapping) and adds a DirectInput output, which is what Assetto Corsa wants.

## License

Not chosen yet (MIT is the current recommendation; see PLAN.md). Until a license is added, all rights are reserved.
