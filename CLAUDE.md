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
  `Engine.cs` (`BridgeEngine`: poll → map → send only on change, live config apply, backend retry), `Simulated.cs`
  (`SimulatedWheelSource`, `NullBackend`).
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
dotnet run --project tests/WheelBridge.Tests                                  # 27 tests, all should pass
dotnet run --project src/WheelBridge.Host -- --simulate --dry-run --open      # full UI with a fake wheel, no hardware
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
| Curves, mapper, config sanitising/round-trip, config store, engine (feeding, dedupe, hot config, backend swap, retry, neutral on unplug, shutdown) | **Tested** (27 tests) |
| HTTP API, localhost/Origin/header guards, SSE stream, settings page (live bars, saving, flush on tab close, mobile layout) | **Tested** against a simulated wheel with a real browser (Playwright) |
| `Windows/*.cs` compile | Type-checked against hand-written stubs only. The **GitHub Actions `windows` job is the first real compile**: check its result. |
| `RacingWheelSource` (reads the wheel) | **Never run.** API usage is from memory of the docs. |
| `VJoyBackend` (P/Invoke into `vJoyInterface.dll`) | **Never run.** Signatures/enum values/axis usages are from memory of the vJoy SDK. |
| `Xbox360Backend` (Nefarius.ViGEm.Client 1.21.256) | **Never run.** API names from memory. |
| `TimerResolution` (1 ms timer + opt-out of Win11 timer throttling) | **Never run.** |
| Assetto Corsa / NoHesi actually seeing and driving with it | **Not tried.** |

## First-run checklist (needs a Windows machine with the wheel)

1. CI green on the `windows` job (fixes any real-API compile errors first).
2. `WheelBridge.exe --open`: does the wheel appear with a sensible name and VID/PID? Record the IDs here once known.
3. Do the live bars move and do wheel buttons light the right chips? If chips are off by some offset, `PhysButtons.Names`
   does not match `RacingWheelButtons` bit order: fix the table.
4. **Background input:** with another window focused (a game, ideally), do the live bars still move? WGI may only
   deliver input to the foreground app. If readings freeze when unfocused, this design needs a different input path
   (options: a hidden always-present window, `RawGameController`, the GameInput API, or running as a service like the
   original project did). This is the biggest unproven assumption.
5. vJoy: with device 1 configured, does `joy.cpl` / vJoy Monitor show the axes and buttons move? Does the status box
   say "vJoy device 1 (32 buttons)"?
6. Is the loop really ~250 Hz while the process is windowless (status shows `engine: N Hz`)? If it is ~64 Hz, the Win11
   timer opt-out in `TimerResolution.cs` is not working.
7. Assetto Corsa: select the vJoy device, bind steering/throttle/brake, drive. Then try NoHesi.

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
