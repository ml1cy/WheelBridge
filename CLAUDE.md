# CLAUDE.md

Context for Claude Code working in this repo. Read this first; it says what is real, what is guesswork, and what to do next.

## What this is

**WheelBridge** makes an Xbox-only racing wheel work in any PC game. The owner has a **Thrustmaster Ferrari 458 Spider**
(an **Xbox One** wheel, with its included pedal set; no shifter or handbrake). On Windows it is exposed through `Windows.Gaming.Input.RacingWheel` (which Forza reads) but other
games ignore it. The **primary goal is Assetto Corsa on the NoHesi server**; "any game" is the stretch goal.

Approach: read the wheel via `Windows.Gaming.Input.RacingWheel`, apply calibration + button mapping, and write the result
to a virtual device: **vJoy** (DirectInput wheel, best for AC) or **ViGEm** (virtual Xbox 360 pad). A windowless background
process hosts the engine and a localhost web UI for configuration.

Non-goals: writing a kernel driver (signing pain, no benefit); **force feedback** (the 458 Spider has no force-feedback motor; confirm what `WheelMotor` reports on first run).

**The plan lives in [PLAN.md](PLAN.md)** (milestones, decisions, acceptance checks). Work through it in order.

## Architecture

```
IWheelSource ──> BridgeEngine (own thread, ~250 Hz) ──> Mapper (curves + button map) ──> IOutputBackend
 (Host/Windows/RacingWheelSource)                         (Core)                          VJoyBackend | Xbox360Backend
                                                                                          (Host/Windows)
Host/Program.cs: Kestrel on 127.0.0.1:5885  →  GET / (ui/index.html embedded), /api/status, /api/stream (SSE),
                 /api/config (GET/PUT), /api/config/reset (POST)
```

- `src/WheelBridge.Core` (net8.0, **no dependencies, platform-neutral**): `Types.cs` (state structs, interfaces, enums),
  `Config.cs` (config model + JSON + `Sanitize()` + `ConfigStore`), `Mapping.cs` (`Curves`, `Mapper`),
  `Engine.cs` (`BridgeEngine`: poll → map → send only on change, live config apply, backend retry), `Pacer.cs`
  (`LoopPacer`, shared by engine and probe; `IntervalStats` for jitter), `Probe.cs` (`--probe` JSON-lines hardware
  probe), `Simulated.cs` (`SimulatedWheelSource`, `NullBackend`).
- `src/WheelBridge.Host`: `Program.cs` (HTTP API + guards), `Support.cs` (`Options`, `Log`, `Platform` switchboard),
  `ui/index.html` (single file, vanilla JS, embedded as a resource, no build step, no external requests),
  `Windows/*.cs` (only compiled on Windows, behind `#if WB_WINDOWS`).
- `tests/WheelBridge.Tests`: custom dependency-free runner (exit code 1 on failure).

Physical button names/bit order live in `PhysButtons.Names` and **must match the bit order of
`Windows.Gaming.Input.RacingWheelButtons`** (PreviousGear=bit0, NextGear, DPadUp/Down/Left/Right, Button1..Button16=bit6..21).
That equivalence is assumed from the docs and is not yet confirmed on hardware.

## Commands

```bash
dotnet build WheelBridge.sln
dotnet run --project tests/WheelBridge.Tests                                  # 32 tests, all should pass
dotnet run --project src/WheelBridge.Host -- --simulate --dry-run --open      # full UI with a fake wheel, no hardware
dotnet run --project src/WheelBridge.Host -- --probe --simulate --seconds 3   # probe output with a fake wheel
pwsh scripts/build.ps1                                                        # Windows: single-file dist/WheelBridge.exe
```

`WheelBridge.Host.csproj` picks its target framework by OS: `net8.0-windows10.0.19041.0` on Windows (adds the ViGEm NuGet
package, defines `WB_WINDOWS`, compiles `Windows/`), plain `net8.0` elsewhere (simulated wheel, `--dry-run` backends).

**Sandboxes without NuGet access** (Claude Code on the web, etc.): restore fails on `api.nuget.org`. Use the offline config,
which works because nothing in the non-Windows build needs a package:
`dotnet restore WheelBridge.sln --configfile scripts/nuget.offline.config && dotnet build WheelBridge.sln --no-restore -p:UseAppHost=false`.
The Windows target cannot be built there.

## Verification status (be honest about this)

| Area | Status |
|---|---|
| Curves, mapper, config sanitising/round-trip, config store, engine (feeding, dedupe, hot config, backend swap, retry, neutral on unplug, shutdown) | **Tested** (unit tests) |
| `LoopPacer`, `IntervalStats`, `Probe` (device/edge/change/rate/summary lines, unplug/replug) | **Tested** (unit tests, 32 in total) |
| HTTP API, localhost/Origin/header guards, SSE stream, settings page (live bars, saving, flush on tab close, mobile layout) | **Tested** against a simulated wheel with a real browser (Playwright) |
| `Windows/*.cs` compile | **Compiles in CI** against the real Windows SDK and Nefarius.ViGEm.Client 1.21.256: 0 errors, 0 warnings (first run 2026-12-01). Compiling proves the API names and signatures exist, not that they behave as assumed. |
| Published `WheelBridge.exe` starts and runs `--probe` | CI smoke test on `windows-latest`, with the simulated wheel and with the real `RacingWheelSource` (no wheel attached there). |
| `RacingWheelSource` (reads the wheel) | **Never run with a wheel.** Only constructed on a CI runner with no wheel attached. |
| `VJoyBackend` (P/Invoke into `vJoyInterface.dll`) | **Never run.** Signatures/enum values/axis usages are from memory of the vJoy SDK. |
| `Xbox360Backend` (Nefarius.ViGEm.Client 1.21.256) | **Never run.** API names from memory. |
| `TimerResolution` (1 ms timer + opt-out of Win11 timer throttling) | **Never run.** |
| Assetto Corsa / NoHesi actually seeing and driving with it | **Not tried.** |

## First-run checklist (needs a Windows machine with the wheel)

**Fastest path:** `scripts/probe-session.ps1` covers steps 2, 3, 4 (probe part) and 6 in one guided run (~5 min,
one physical action at a time). The owner can run it alone, with no Claude Code on the PC needed. It writes a folder
of probe files plus `report.md` in the same shape as "Hardware facts" below. Read the raw `.jsonl` files too: the
verdicts in the report are heuristics.

To do the steps by hand: use `--probe` (JSON lines you can read directly) with `--out <file>` and a `--seconds`
limit, then read the file. Ask the owner for **one physical action at a time**.

1. ~~CI green on the `windows` job~~ (done 2026-12-01). Download the `WheelBridge-win-x64` artifact from the latest run, or
   build with `pwsh scripts/build.ps1`.
2. **Identity:** `WheelBridge.exe --probe --seconds 5 --out probe-id.jsonl` with the wheel plugged in. The `device` line
   gives name, VID:PID, `hasClutch`, `hasHandbrake`, `hasForceFeedback`. Record them under "Hardware facts".
3. **Ranges and buttons:** start a 60 s probe, then ask the owner, one at a time: centre the wheel and let go; turn fully
   left and hold; fully right and hold; floor the throttle; floor the brake; then press every button once, slowly, in
   an order you dictate. Read `summary` for min/max, `press` lines for bit numbers. Any `bitN` name or a bit that does
   not match the button pressed means `PhysButtons.Names` is wrong: fix the table (and the JS `PHYS` list in
   `ui/index.html`). Also ask the owner the wheel's **lock-to-lock rotation in degrees** (Thrustmaster lists about 240° for the
   458 Spider; confirm it, because AC's steer lock must match it).
4. **Background input:** start the probe *without* a console window (e.g. `Start-Process WheelBridge.exe -ArgumentList
   '--probe','--seconds','40','--out','probe-bg.jsonl'`), then ask the owner to click into another window (ideally a
   game) and turn the wheel slowly for 30 s. If `reading` lines keep arriving and `rate.deviceUpdates` stays above 0
   while unfocused, background input works. If readings freeze when unfocused, this design needs a different input path
   (in order to try: the GameInput API, `RawGameController`, a per-user service). This is the biggest unproven
   assumption. Repeat it with the normal (non-probe) windowless build, because the engine's process differs.
5. vJoy: with device 1 configured, does `joy.cpl` / vJoy Monitor show the axes and buttons move? Does the status box
   say "vJoy device 1 (32 buttons)"?
6. **Timing:** probe at `--hz 250` and `--hz 1000` for 20 s each, windowless. `rate.loopHz` near the target and
   `intervalP99Ms` close to the period mean the timer works; ~64 Hz means the Win11 timer opt-out in
   `TimerResolution.cs` is not working. `deviceUpdates` per second is the wheel's own report rate: polling faster than
   that gains nothing. Also check `engine: N Hz` on the settings page.
7. Assetto Corsa: select the vJoy device, bind steering/throttle/brake, drive. Then try NoHesi.

## Hardware facts

Fill this in during Milestone 0 from probe output (keep the probe files' key numbers, not the files).

| Fact | Value | How measured |
|---|---|---|
| Windows display name | *unknown*. **First run (2026-12-03): `RacingWheel.RacingWheels` stayed empty for 5 s with the wheel plugged in.** Next: `--devices` shows whether Windows lists it as a gamepad, a raw controller, or not at all. | `device.name`, `--devices` |
| VID:PID | *unknown* | `device.vidPid` |
| HasClutch / HasHandbrake / WheelMotor | *unknown* | `device` line |
| Steering at full left / centre / full right | *unknown* | `summary.steering`, `reading` at rest |
| Throttle and brake released / floored, resting noise | *unknown* | `summary`, `reading` lines at rest |
| Physical rotation, lock to lock | *unknown* (~240° per Thrustmaster's spec; confirm) | owner / manual |
| Wheel report rate (fresh reports per second) | *unknown* | `rate.deviceUpdates` |
| Loop jitter at 500 Hz (owner's PC, Windows 11 build 26200) | **500 Hz, p99 2.03 ms, max 2.52 ms, std ≤ 0.18 ms** (2026-12-03). The Win11 timer opt-out works. 250 / 1000 Hz not measured yet. | windowless probe, 5 s, no wheel seen |
| Input keeps arriving with a game focused | *unknown* | step 4 above |

Button map (physical label on the wheel → bit → `PhysButtons.Names` entry): *not recorded yet*.

## Conventions

- Keep **Core free of Windows and packages** so it stays testable anywhere. New hardware/OS code goes in
  `Host/Windows/` behind `#if WB_WINDOWS` (not `#if WINDOWS`).
- Backends **throw `InvalidOperationException` with a message a non-programmer can act on** ("vJoy is not installed…");
  the engine shows it in the UI and retries every 2 s. Do not swallow errors silently.
- Config changes go through `BridgeConfig.Sanitize()` (clamps, fills missing button entries). Bump `Version` and migrate
  if the shape changes incompatibly. Never mutate a config after handing it to `Mapper` (the engine clones).
- Anything new in `Curves` must be mirrored in the JS `shapeUnit/pedal/steer` in `ui/index.html` (curve preview).
- **Do not weaken the HTTP guards in `Program.cs`** (Host header allow-list, Origin check, `X-WheelBridge: 1` on
  non-GET). The server controls input devices and any website can reach localhost.
- Add tests to `tests/WheelBridge.Tests/Program.cs` with the `Test(name, () => …)` helper. It is deliberately
  dependency-free because package restore is blocked in some sandboxes; switching to xunit is fine on a normal machine.
- Commit messages: short imperative subject, body explains why.

## Known risks and facts worth remembering

- vJoy driver: needs a **signed** build for Win 10/11. njz3/vJoy's README says the latest signed one (2.2.2.0) is under
  BrunnerInnovation/vJoy; the releases page looked empty when checked, so confirm the source on first setup. The P/Invoke
  surface used here (`vJoyEnabled`, `GetVJDStatus`, `AcquireVJD`, `SetAxis`, `SetBtn`, ...) is from the 2.1.x SDK and is
  assumed unchanged in 2.2.x. `vJoyInterface.dll` is looked up next to the exe, then in
  `%ProgramFiles%\vJoy\x64`. The vJoy device must have axes X, Y, Z (required) and Rx, Ry (optional) enabled, plus
  buttons; the backend reports missing axes in the UI.
- ViGEmBus is **retired/archived upstream** (works, no updates). Keep vJoy as the default output.
- The 458 Spider has **no force feedback**; do not promise it. The UI shows whether Windows exposes a `WheelMotor`.
- NoHesi is an Assetto Corsa server, so it uses AC's own controls: if AC works, NoHesi works.
- The original project (camren-m/XboxWheelCompatibility, MIT, archived) injects a fake gamepad with `InputInjector` from a
  LocalSystem service. Its bugs, for context: `LifecycleManager.Stop()` has an inverted check so it never stops; calling
  `Start()` twice duplicates loops and handlers; it injects every ~1 ms even when idle; the config UI polls the service
  every 1 ms and crashes if it is not running; no calibration, no clutch/handbrake, buttons beyond 12 dropped. No code
  was copied from it.

- With the old tool the owner hit **all four** failure types: games not detecting it, lag/jitter, dropouts that needed a
  restart or replug, and steering/pedals/buttons that felt wrong. Every milestone in PLAN.md has a check against these.
- Microsoft games (Forza etc.) already read the real wheel. Running a virtual device at the same time can cause
  **double input** there, so the default profile for those games is bridge Off.

## Decisions already made by the owner

- Wheel: Xbox One **458 Spider** + its pedals. Primary game: Assetto Corsa / NoHesi.
- Scope: **any game from the start**: vJoy wheel, virtual Xbox 360 pad, and per-game profiles.
- Profiles switch **automatically** by detecting the running game's process; a default profile otherwise.
- Daily use: **tray icon + start with Windows**; the settings page opens from the tray.
- Audience: **public release**, so it needs an installer, a license, docs and support for other Xbox wheels.
- Testing: **Claude Code runs on the owner's Windows PC with the wheel plugged in.** You can build, run, read logs and
  query `http://127.0.0.1:5885/api/status` yourself; ask the owner to move/press specific controls when you need input,
  and say exactly what to do ("turn fully left and hold", "press the A button once").

## Next steps

See [PLAN.md](PLAN.md). Start at Milestone 0; do not skip the hardware probe.
