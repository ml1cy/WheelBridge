# CLAUDE.md

Context for Claude Code working in this repo. Read this first; it says what is real, what is guesswork, and what to do next.

## What this is

**WheelBridge** makes an Xbox-only racing wheel work in any PC game. The owner has a **Thrustmaster Ferrari 458 Spider**
(an **Xbox One** wheel, with its included pedal set; no shifter or handbrake). On Windows it is exposed through `Windows.Gaming.Input.RacingWheel` (which Forza reads) but other
games ignore it. The **primary goal is Assetto Corsa on the NoHesi server**; "any game" is the stretch goal.

Approach: read the wheel via `Windows.Gaming.Input.RacingWheel`, apply calibration + button mapping, and write the result
to a virtual device: **vJoy** (DirectInput wheel, best for AC) or **ViGEm** (virtual Xbox 360 pad). A localhost web UI
configures it.

> **Key fact found on hardware (2026-12-02): on the owner's PC `RacingWheel.RacingWheels` lists the 458 Spider only to a
> LocalSystem process.** As the logged-in user, even elevated, the list is empty (XInput, WinMM and raw HID show nothing
> usable either). So the engine must run as a **LocalSystem Windows service** (as the old tool did), with the tray/UI in
> the user session. Today the host is still a per-user windowless process: as is, it **cannot see the wheel** on this
> PC. Changing that is the first job of Milestone 1. Details under "Hardware facts" → "How this was found".

Non-goals: writing a kernel driver (signing pain, no benefit); **force feedback** (the 458 Spider has no force-feedback
motor; confirmed on hardware: Windows exposes no `WheelMotor`).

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
**Confirmed on the 458 Spider** (bits 0-11; see the button map under Hardware facts).

## Commands

```bash
dotnet build WheelBridge.sln
dotnet run --project tests/WheelBridge.Tests                                  # 42 tests, all should pass
dotnet run --project src/WheelBridge.Host -- --simulate --dry-run --open      # full UI with a fake wheel, no hardware
dotnet run --project src/WheelBridge.Host -- --probe --simulate --seconds 3   # probe output with a fake wheel
WheelBridge.exe --devices --out devices.jsonl                                 # Windows: every controller WGI lists, any type
WheelBridge.exe --install    /    --uninstall                                 # Windows: the LocalSystem service (one UAC prompt)
pwsh scripts/build.ps1                                                        # Windows: single-file dist/WheelBridge.exe
```

`WheelBridge.Host.csproj` picks its target framework by OS: `net8.0-windows10.0.19041.0` on Windows (adds the ViGEm NuGet
package, defines `WB_WINDOWS`, compiles `Windows/`), plain `net8.0` elsewhere (simulated wheel, `--dry-run` backends).

**Sandboxes without NuGet access** (Claude Code on the web, etc.): restore fails on `api.nuget.org`. Use the offline config,
which works because nothing in the non-Windows build needs a package:
`dotnet restore WheelBridge.sln --configfile scripts/nuget.offline.config && dotnet build WheelBridge.sln --no-restore -p:UseAppHost=false`.
The Windows target cannot be built there.

**On the owner's PC** (Windows 11 25H2, build 26200): only the .NET 6/8 *runtimes* are installed, **no SDK**, so nothing
can be built there yet (`winget install Microsoft.DotNet.SDK.8` fixes it; ask first). The prebuilt `dist/WheelBridge.exe`
(CI artifact, 2026-12-02 20:02) is what all hardware results below came from. PowerShell's execution policy blocks
scripts, so run them as `powershell -NoProfile -ExecutionPolicy Bypass -File scripts\<name>.ps1`.

Reading the real wheel needs LocalSystem. Without admin, Claude Code cannot do this itself; the owner runs, in an admin
terminal (one-off task, deleted afterwards):

```powershell
schtasks /create /tn WBProbe /ru SYSTEM /sc once /st 23:59 /f /tr "C:\<repo>\dist\WheelBridge.exe --probe --seconds 5 --out C:\<repo>\probe-system.jsonl"; schtasks /run /tn WBProbe; Start-Sleep 10; schtasks /delete /tn WBProbe /f
```

(Replace `C:\<repo>` with the repo folder. `/tr` is limited to 261 characters and the path must have no spaces; `probe-session.ps1` uses the ScheduledTasks
cmdlets instead, which have neither limit.)

## Verification status (be honest about this)

| Area | Status |
|---|---|
| Curves, mapper, config sanitising/round-trip, config store, engine (feeding, dedupe, hot config, backend swap, retry, neutral on unplug, shutdown) | **Tested** (unit tests) |
| `LoopPacer`, `IntervalStats`, `Probe` (device/edge/change/rate/summary lines, unplug/replug, waiting readings) | **Tested** (unit tests, 36 in total) |
| HTTP API, localhost/Origin/header guards, SSE stream, settings page (live bars, saving, flush on tab close, mobile layout) | **Tested** against a simulated wheel with a real browser (Playwright) |
| `Windows/*.cs` compile | **Compiles in CI** against the real Windows SDK and Nefarius.ViGEm.Client 1.21.256: 0 errors, 0 warnings (first run 2026-12-01). Compiling proves the API names and signatures exist, not that they behave as assumed. |
| Published `WheelBridge.exe` starts and runs `--probe` | CI smoke test on `windows-latest`, with the simulated wheel and with the real `RacingWheelSource` (no wheel attached there). |
| `RacingWheelSource` (reads the wheel) | **Reads the real 458 Spider, but only as LocalSystem** (2026-12-02 SYSTEM probe: detected in 90 ms, ~170 reports/s). As the normal or elevated user it sees no wheel. Ranges, pedals and all 12 buttons measured (22:07 session); `PhysButtons.Names` bit order confirmed. |
| `VJoyBackend` (P/Invoke into `vJoyInterface.dll`) | **Acquires vJoy device 1 from the LocalSystem service on the owner's PC** (2026-12-03, `backendOk`, "vJoy device 1 (8 buttons)"): the P/Invoke surface loads and works from session 0. **Confirmed in the user session** (2026-12-03): vJoy Device is listed in `joy.cpl` and its axes move with the wheel, so wheel → service (session 0) → vJoy → user desktop works end to end. The owner's vJoy had vJoy's default 8 buttons, hence the 12-button default map (config v2). |
| `Xbox360Backend` (Nefarius.ViGEm.Client 1.21.256) | **Never run.** API names from memory. |
| `TimerResolution` (1 ms timer + opt-out of Win11 timer throttling) | **Works on hardware** (via `--probe`, which enables it): windowless as LocalSystem the loop holds 250 / 500 / 1000 Hz with p99 4.5 / 2.1 / 1.0 ms. Not yet checked in the engine's own process. |
| `scripts/probe-session.ps1` (guided session) | **Run on hardware** (2026-12-02 22:07, LocalSystem mode): all steps produced live data, report matches the raw files. Self-elevates; each probe is a temporary SYSTEM scheduled task. Self-test `-Simulate -NoPrompt` passes. |
| Host / engine running as a LocalSystem service (`--install` / `--uninstall` / `--service`) | **Works on a CI Windows runner** (2026-12-03): installs to Program Files, runs as LocalSystem / auto start / restart on failure, serves the API with `hostMode: service`, config in `%ProgramData%\WheelBridge` locked to SYSTEM + Administrators (Users read-only, no inheritance), reinstall over the top and uninstall clean. **Works on the owner's PC with the wheel** (2026-12-03): status showed `hostMode: service`, wheel connected with live timestamps, engine at 250 Hz, vJoy backend OK. |
| Per-wheel calibration (`WheelCalibration`, keyed `VVVV:PPPP`, applied before the curves) and the settings-page wizard | Maths, sanitising, per-wheel selection in the engine: **tested** (unit tests, 42 in total). Wizard: **tested** end to end with the simulated wheel in Playwright (steps, retry messages, save, server applies it, clear, phone width). **Not yet run with the real wheel.** |
| Engine holds neutral until the wheel's first report (`WheelState.Waiting`, ts 0) | **Tested** (unit test); the 458 Spider's behaviour is from the hardware facts |
| Assetto Corsa / NoHesi actually seeing and driving with it | **Works** (2026-12-03): the owner drives on NoHesi with the vJoy device. The NoHesi launcher's own screen did not list vJoy at first; binding through AC's controls (which NoHesi uses) worked. **Acceptance session passed** (2026-12-03, 20+ min on NoHesi): no dropouts, full lock, full pedal travel, every bound button worked. Steering felt a little sensitive at first; the owner fixed it by tuning the existing steering settings on the settings page. Feel: **the same as Forza** (owner, 2026-12-03), which closes Milestone 0's latency check. The owner's tuned steering: deadzone 0.025, gamma 1.6, range 1, trim 0. |

## First-run checklist (needs a Windows machine with the wheel)

**Fastest path:** `scripts/probe-session.ps1` (self-elevates; probes run as LocalSystem via temporary scheduled tasks, because the wheel is invisible to user processes, see Hardware facts) covers steps 2, 3, 4 (probe part) and 6 in one guided run (~5 min,
one physical action at a time). The owner can run it alone, with no Claude Code on the PC needed. It writes a folder
of probe files plus `report.md` in the same shape as "Hardware facts" below. Read the raw `.jsonl` files too: the
verdicts in the report are heuristics.

To do the steps by hand: use `--probe` (JSON lines you can read directly) with `--out <file>` and a `--seconds`
limit, then read the file. Ask the owner for **one physical action at a time**.

1. ~~CI green on the `windows` job~~ (done 2026-12-01). Download the `WheelBridge-win-x64` artifact from the latest run, or
   build with `pwsh scripts/build.ps1`.
**Status 2026-12-02: steps 2, 3, 4 and 6 are done** (as LocalSystem; results under "Hardware facts"). Steps 5 and 7 need
vJoy installed and a host that runs as LocalSystem. Any probe must run as LocalSystem on this PC, or it sees no wheel.
When a hold step starts measuring *after* the owner is already holding still, it gets no data (the wheel only reports
on change): start the probe first, then tell the owner to move.

2. ~~**Identity:**~~ (done) `WheelBridge.exe --probe --seconds 5 --out probe-id.jsonl` with the wheel plugged in. The `device` line
   gives name, VID:PID, `hasClutch`, `hasHandbrake`, `hasForceFeedback`. Record them under "Hardware facts".
3. ~~**Ranges and buttons:**~~ (done) start a 60 s probe, then ask the owner, one at a time: centre the wheel and let go; turn fully
   left and hold; fully right and hold; floor the throttle; floor the brake; then press every button once, slowly, in
   an order you dictate. Read `summary` for min/max, `press` lines for bit numbers. Any `bitN` name or a bit that does
   not match the button pressed means `PhysButtons.Names` is wrong: fix the table (and the JS `PHYS` list in
   `ui/index.html`). Also ask the owner the wheel's **lock-to-lock rotation in degrees** (Thrustmaster lists about 240° for the
   458 Spider; confirm it, because AC's steer lock must match it).
4. ~~**Background input:**~~ (done: yes, as LocalSystem; moot for a service, which has no focus) start the probe *without* a console window (e.g. `Start-Process WheelBridge.exe -ArgumentList
   '--probe','--seconds','40','--out','probe-bg.jsonl'`), then ask the owner to click into another window (ideally a
   game) and turn the wheel slowly for 30 s. If `reading` lines keep arriving and `rate.deviceUpdates` stays above 0
   while unfocused, background input works. If readings freeze when unfocused, this design needs a different input path
   (in order to try: the GameInput API, `RawGameController`, a per-user service). This is the biggest unproven
   assumption. Repeat it with the normal (non-probe) windowless build, because the engine's process differs.
5. vJoy: with device 1 configured, does `joy.cpl` / vJoy Monitor show the axes and buttons move? Does the status box
   say "vJoy device 1 (32 buttons)"?
6. ~~**Timing:**~~ (done for the probe; repeat for the engine once it is a service) probe at `--hz 250` and `--hz 1000` for 20 s each, windowless. `rate.loopHz` near the target and
   `intervalP99Ms` close to the period mean the timer works; ~64 Hz means the Win11 timer opt-out in
   `TimerResolution.cs` is not working. `deviceUpdates` per second is the wheel's own report rate: polling faster than
   that gains nothing. Also check `engine: N Hz` on the settings page.
7. Assetto Corsa: select the vJoy device, bind steering/throttle/brake, drive. Then try NoHesi.

## Hardware facts

Measured 2026-12-02 on the owner's PC (Windows 11 25H2, build 26200.9974), all as LocalSystem. The final session's raw data and
report are in [`docs/hardware/458-spider-2026-12-02/`](docs/hardware/458-spider-2026-12-02/) (`raw-probes.tar.gz` holds
`probe-session-20261202-220709/` and the first SYSTEM probe `probe-system.jsonl`). An earlier run (21:56) had empty
hold steps because they started after the owner was already holding still; it was not kept.

| Fact | Value | How measured |
|---|---|---|
| Windows display name | "Xbox One Game Controller" (not the model name) | `device.name`, SYSTEM probe 2026-12-02 |
| VID:PID | `044F:B671` (Thrustmaster); PnP "Xbox Gaming Device", driver `dc1-controller.inf` (Microsoft, 10.0.26100.9818) plus an `IG_00` HID child | `Get-PnpDevice` and `device.vidPid` (2026-12-02) |
| HasClutch / HasHandbrake / WheelMotor | **clutch = true but always 0** (the two-pedal set has no clutch; the axis exists, nothing drives it), handbrake = false, no WheelMotor | `device` line + every probe's `summary.clutch` |
| Steering at full left / centre / full right | **-1 (-0.9998) / about -0.026..-0.056 at rest / +1** (full ±1 reached and saturates; the hands-off value differs per run, so centre trim / calibration matters) | 22:07 session: steer-left/right, rest; earlier rest probes |
| Throttle and brake released / floored, resting noise | released = **exactly 0, no noise**; floored = **exactly 1.0** (both). Clutch 0 throughout | 22:07 session: throttle, brake, rest |
| Physical rotation, lock to lock | **240°** (owner, matches Thrustmaster's spec) | owner |
| Wheel report rate (fresh reports per second) | ~170-195/s at rest, ~210-250/s while turning. **Reports only on change**: a process that starts while the controls are held still gets an empty reading (`ts` 0, all zero) until something moves | `rate.deviceUpdates` |
| Loop jitter at 250 / 1000 Hz (p99, max) | 250 Hz: p99 4.51 ms, max 4.52 ms. 500 Hz: p99 2.03-2.15 ms, max 2.5 ms. 1000 Hz: p99 1.005 ms, max 4.19 ms. First second of a probe can spike to ~13-15 ms | `rate` lines, SYSTEM probes |
| Input keeps arriving with a game focused | **Yes** as LocalSystem (expected: a service has no focus) | background probe 21:59, 40 s |

Button map (physical label on the wheel → bit → `PhysButtons.Names` entry), 22:07 session, one press each, no unknown bits:

| Label | Bit | Name | Default Xbox mapping (`Config.DefaultXboxButtons`) |
|---|---|---|---|
| Left paddle | 0 | PreviousGear | LeftShoulder |
| Right paddle | 1 | NextGear | RightShoulder |
| D-pad Up / Down / Left / Right | 2 / 3 / 4 / 5 | DPadUp / DPadDown / DPadLeft / DPadRight | same |
| Menu | 6 | Button1 | Start |
| View | 7 | Button2 | Back |
| A | 8 | Button3 | A |
| B | 9 | Button4 | B |
| X | 10 | Button5 | X |
| Y | 11 | Button6 | Y |

The table in `PhysButtons.Names` and the JS `PHYS` list is **correct as is**, and the default Xbox mapping already matches
the printed labels. Button7-16 never fire on this wheel. The Xbox (guide) button is not reported through
`RacingWheelButtons` (Windows reserves it).

**Milestone 0 status (2026-12-02):** hardware facts recorded, button table confirmed. **Input path decided: Windows.Gaming.Input
`RacingWheel` read from a LocalSystem service** (the only context that sees this wheel here). Still open from Milestone 0:
the subjective latency comparison against Forza. Follow-ups for Milestone 1: (1) run the engine as a LocalSystem service with
the UI/tray in the user session; (2) treat a reading with `Timestamp == 0` as "no data yet" (hold neutral, don't count it
as a fresh report), since the wheel only reports on change.

### How this was found (2026-12-02 investigation, keep for the next person)

**Symptom.** Two `probe-session.ps1` runs as the normal user reported `connected:false` throughout, while the wheel was
plugged in, its PnP status OK and its Xbox-button LED lit. Loop timing itself was fine.

**Answer.** Run the same probe as **LocalSystem** (one-off scheduled task): wheel found in 90 ms, live readings. The old
tool (camren-m/XboxWheelCompatibility) ran as a LocalSystem service, which is why it always worked. Its shipped installer
(`WheelCompatibilityInstaller.exe`, unpacked with 7-Zip, never run) contains the same code as its GitHub source: it only
polls `RacingWheel.RacingWheels` + `GetCurrentReading()` and injects a gamepad with `InputInjector`. No raw HID, no
VID/PID matching, no other trick. The owner confirms that tool still works on this PC (installed 2026-11-24, after the
November updates).

**Ruled out, with evidence (do not re-investigate):**

| Theory | Test | Result |
|---|---|---|
| WheelBridge's detection code is wrong | PowerShell's own WinRT projection (`RacingWheel`, `Gamepad`, `RawGameController`, STA and MTA) as the user | Also empty, so not WheelBridge-specific |
| `GameInputSvc` stopped (it serves XInput/WGI on 24H2+) | Started it as admin, replugged | No change. It is demand-start and normally stopped when idle |
| `XboxGipSvc` stopped | Started it as admin, replugged (21:04) | No change |
| Windows' controller input broken system-wide | Plugged in an Xbox Series pad (`045E:0B12`), **same `dc1-controller` driver** | Pad works for the user in XInput (slot 0), WGI Gamepad/RawGameController and WinMM |
| November update KB5132061 / KB5132688 broke the wheel (the 11-11 update replaced `dc1-controller` with 10.0.26100.9818 and deleted the old package) | Owner: the old tool still works after it | **Not the cause** |
| Missing admin rights | `--probe` from an elevated terminal | Still `connected:false`. Admin is not enough; it must be LocalSystem |
| Read the wheel as raw HID instead | `HidP_GetCaps` on the wheel's `IG_00` child | Empty descriptor (usage 0x00, input report length 0). No HID data path. Probably normal for a wheel (wheels have no XInput mapping); it is **not** a sign that Windows can't see the wheel |
| Legacy joystick API | `joyGetPosEx` ids 0-15 as the user | Nothing (the pad shows up there, the wheel never does) |

**Device stack for reference:** `USB\VID_044F&PID_B671` → matched by the generic `USB\MS_COMP_XGIP10` →
`dc1-controller` driver with `xboxgip` as upper filter (same as the Xbox pad). The wheel was first installed 2026-09-19.

**Why only LocalSystem sees it** is not known. It is probably an access rule in the Xbox accessory stack for this device
class. It does not matter for the design, but if a user-mode path is ever wanted, the GameInput API is the next thing to try.

**Second gotcha (probe-session, 21:56 run):** the wheel only sends a report when something changes. A process that starts
while every control is still gets one empty reading (`ts` 0, all axes 0) and nothing else. The hold steps of that run
started after the owner was already holding still, so they recorded only zeros. `probe-session.ps1` now starts
measuring first, then says GO, and ignores `ts` 0 readings. The engine needs the same rule (Milestone 1).

## Service mode (Milestone 1)

`--install` (self-elevates) copies the running exe to `%ProgramFiles%\WheelBridge\`, registers service `WheelBridge`
(LocalSystem, auto start, restart on failure) with binPath `"...\WheelBridge.exe" --service`, copies per-user settings
over on first install, starts it and opens the page. Run it again with a newer exe to update. `--uninstall` stops and
deletes it and removes the Program Files copy; settings stay. Code: `Host/Windows/ServiceSetup.cs`, `Program.cs`.

- **Never point the service at a user-writable exe** (Downloads, the repo's `dist\`): any program could replace it and
  run as SYSTEM. Only the Program Files copy is registered.
- The service's data folder (`%ProgramData%\WheelBridge`: `config.json`, `wheelbridge.log`) is re-secured at every start
  (SYSTEM + Administrators full, Users read). Any user can pre-create folders in %ProgramData%, so don't trust its ACL.
- The HTTP API is now served by a SYSTEM process. Keep it to config and status: **never add an endpoint that takes a
  file path, runs a program, or reads arbitrary files**, on top of keeping the existing guards.
- The single-instance mutex is `Global\WheelBridge.Host`, so the service and a per-user copy never both drive vJoy.
  Started by the person while the service answers, the exe only opens the page.
- To read the service's log: `%ProgramData%\WheelBridge\wheelbridge.log` (readable without admin).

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

- **The 458 Spider is visible only to LocalSystem** on the owner's PC (see Hardware facts). Any tool, probe or test that
  reads the real wheel must run as LocalSystem, or it silently sees "no wheel". Other Xbox wheels on other PCs may behave
  the same, so the public release must ship the service, not a per-user app.
- **The wheel reports only on change.** At startup the reading is empty (`ts` 0) until a control moves.
- The wheel reports a clutch axis (`HasClutch = true`) that stays 0 with the two-pedal set. Don't show "clutch detected"
  as if a pedal exists; consider showing it only once it has moved.
- The rest position of the steering is a little left of 0 (-0.026..-0.056 in the probes, -0.088 seen through the service
  on 2026-12-03; it differs every time the bungee re-centres), so calibration matters and a fixed trim cannot fully fix it.
- vJoy's own default device has **8 buttons**. Config v2's default map puts all 12 real buttons in vJoy 1..12 and the
  backend warns when the device has fewer than 12; tell users to set 32 anyway.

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

Milestone 0 is done (the owner reports the same feel as Forza). **Milestone 1 status (2026-12-03):** the
LocalSystem service, the `Waiting` rule and the 12-button vJoy map are done, and the owner drives NoHesi through vJoy.
Remaining, in order:

1. ~~**Acceptance session**~~ **passed 2026-12-03**: 20+ min on NoHesi, no dropouts, full lock, full pedal travel,
   every bound button worked, same feel as Forza. Steering was a little sensitive until the owner tuned it (deadzone
   0.025, gamma 1.6). Defaults left alone: gamma is personal taste, and the wizard now suggests the deadzone.
2. ~~**Calibration wizard**~~ (built 2026-12-03, needs a run on the real wheel): `Calibration` section of the settings
   page. Three let-go rests (mean = centre, spread → suggested deadzone, capped at 10%), full left, full right, each
   pedal; saved as `calibrations["044F:B671"]` in config.json, trim reset to 0. Rotation (known: 240° for `044F:B671`
   in `KnownWheels`) and the matching game steering lock (rotation × range) are shown. Calibration happens in
   `Mapper.Map` before the curves; JS mirrors it in `calSteer` / `calPedal`.
3. **vJoy setup check** with a fix-it message (installed? device has X/Y/Z? at least 12 buttons?) and a short AC /
   Content Manager / NoHesi binding guide in the README (bind in AC's Controls; NoHesi uses AC's `controls.ini`).
4. **Dropouts:** survive unplug/replug, sleep/resume and vJoy being grabbed by another app without a restart; watchdog
   that re-acquires the wheel if readings stop changing while it is reported; log every reconnect.
5. Build environment on the owner's PC (.NET 8 SDK, ask first) is optional: CI artifacts have been enough so far.
