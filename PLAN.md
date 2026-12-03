# WheelBridge plan

Goal: the Thrustmaster Ferrari 458 Spider (Xbox One) works in **any PC game**, with Assetto Corsa / NoHesi first, and the
tool is good enough to **release publicly**. Built and tested by Claude Code running on the owner's Windows PC with the
wheel plugged in.

## How it should work (the owner's answers)

| Question | Answer |
|---|---|
| Wheel | Xbox One 458 Spider, with its own pedals; no shifter or handbrake |
| Games | Any game from day one: vJoy (DirectInput wheel) **and** virtual Xbox 360 pad, chosen per game |
| Profiles | Switch **automatically** when a known game is running; a default profile otherwise |
| Daily use | **Tray icon**, starts with Windows; settings page opens from the tray |
| Audience | **Public release**: installer, license, docs, other Xbox wheels welcome |
| Testing | Claude Code on the owner's PC; the owner presses and moves controls on request |
| Old tool's problems | All of: games didn't see it, lag/jitter, dropouts needing restart/replug, wrong feel |

The four old problems are the acceptance bar. Each milestone below says which ones it closes.

## Milestone 0: Prove the hardware assumptions (do first, nothing else depends on guesses)

Everything touching Windows and the wheel is unrun so far. This milestone replaces guesses with facts.

1. Push the repo to GitHub, confirm the Actions **windows** job compiles, and fix real-API compile errors.
2. Add `WheelBridge.exe --probe`: a console mode that prints wheel identity, raw axes and button bits as JSON lines,
   plus the actual loop rate. Claude Code uses it to see what the wheel reports.
3. With the owner's help, record in CLAUDE.md:
   - name, VID/PID, and whether Windows reports `HasClutch`, `HasHandbrake` or `WheelMotor`
   - axis ranges: full left/right steering, pedals released/floored (do they rest at exactly 0? any noise?)
   - the **button map**: press each button once and note which bit lights up (validates `PhysButtons.Names`)
   - the wheel's **physical rotation in degrees** (lock to lock), needed to set AC's steer lock correctly
4. **Background-input test (the big one):** do readings keep updating while a game window has focus, while running as a
   tray app? If not, try in order: the GameInput API, `RawGameController`, a per-user service. Choose before Milestone 1.
5. **Latency and jitter baseline:** log reading timestamps at 250 and 1000 Hz and measure loop jitter. Compare against
   Forza's feel subjectively.

**Exit:** a short "Hardware facts" section in CLAUDE.md, the input path decided, and the button table fixed.

**Status 2026-12-02: done** (except the subjective Forza feel comparison, deferred until the bridge drives a game).
- Hardware facts recorded in CLAUDE.md: steering -1..+1 over 240°, pedals exactly 0 at rest and 1.0 floored, 12 buttons
  (bits 0-11) matching `PhysButtons.Names` and the default Xbox mapping, ~170-250 reports/s, no force feedback.
- **Input path decided: `Windows.Gaming.Input.RacingWheel` from a LocalSystem service.** On the owner's PC the wheel is
  listed *only* to LocalSystem; as the user (even elevated) it is invisible. This is how the old tool worked.
- Loop timing as LocalSystem: 1000 Hz with p99 1.0 ms, so the Win11 timer opt-out works.

## Milestone 1: Rock-solid in Assetto Corsa / NoHesi (closes: not detected, lag, dropouts, feel)

**Status 2026-12-03:** service mode done and working on the owner's PC; the owner drives NoHesi through vJoy. The
20-minute acceptance session **passed** (no dropouts, full lock, full pedal travel, every bound button worked; steering
needed some tuning to feel right). Feel: the same as Forza. Calibration wizard built (needs a run on the real wheel). Open: vJoy setup check, dropout recovery (unplug/sleep paths
are not yet exercised).

- **Done 2026-12-03 (from Milestone 0): run the engine as a LocalSystem Windows service**, because the wheel is not visible
  otherwise. The service hosts the wheel reader, engine, outputs and the localhost API/UI; config moves to
  `%ProgramData%\WheelBridge`; the per-user exe becomes a launcher (and later the tray). Verify vJoy/ViGEm from session 0.
- Treat a reading with timestamp 0 as "no data yet" (the wheel only reports on change).

- **Not detected:** vJoy setup check on startup (installed? device 1 has X/Y/Z + buttons?) with a fix-it message; a
  "Test in joy.cpl" button. Confirm AC and Content Manager list "vJoy Device"; document binding steps with screenshots.
- **Lag/jitter:** default 500 Hz if Milestone 0 allows; send on change only (already done); keep the Win11 timer opt-out;
  optional light smoothing, **off by default**. Target: no extra latency a driver can feel versus Forza.
- **Dropouts:** survive unplug/replug, sleep/resume, and the vJoy device being grabbed by another app, with no restart.
  Watchdog: if readings stop changing for N seconds while a wheel is reported, re-acquire it. Log every reconnect.
- **Feel:** a **calibration wizard** in the settings page (centre, full left, full right, each pedal released and
  floored), stored per wheel. Set steering range from the measured degrees and tell the user the matching AC steer lock.
- **Acceptance:** the owner drives a NoHesi session of 20+ minutes with no dropouts, correct full lock, full pedal
  travel, and every button bindable in AC.

## Milestone 2: Tray app and autostart

- Tray icon with status colour (green = wheel + output OK, amber = waiting for wheel, red = error) and a menu:
  Open settings, Active profile (shows auto-picked name), Pause bridge, Start with Windows ✓, Open log folder, Quit.
- Balloon/toast on wheel connected/lost and on output errors (rate-limited).
- Single instance (exists); starting it again opens the settings page.
- Re-check Milestone 0's background-input result with the tray build. A tray icon adds a hidden window, which can change it.
  (Since the wheel reader now lives in a LocalSystem service, the tray is a separate user-session process that talks to
  the service over the localhost API; focus no longer affects input.)
- "Start with Windows" = the service's start type (auto) plus a per-user autostart entry for the tray.

## Milestone 3: Any game, with automatic profiles

- **Profiles:** each profile = output (vJoy / Xbox pad / Off) + calibration + button map. Matched by game `.exe` name.
- **Auto-switch:** watch running processes (about once a second); when a mapped game starts, switch, and switch back
  to default when it exits. If several mapped games are running, the foreground one wins. Show the active profile in the tray.
- **Built-in presets:** Assetto Corsa (`acs.exe`, vJoy), **Forza / Microsoft games** (bridge **Off**, because they read
  the wheel natively and a virtual device could double up), plus a generic XInput preset (Xbox pad) for games that
  only see controllers. Add more presets as games are tested.
- **Xbox pad mode:** verify ViGEmBus output in an XInput-only game. Decide whether to use **HidHide** to hide the
  virtual device from games that should not see it.
- Settings page: profile list, "Add the game that's running now", duplicate/rename/delete, import/export a profile as JSON.
- **Acceptance:** start AC, then Forza, then an XInput game; the right profile is picked each time without touching
  anything, and no game gets double input.

## Milestone 4: Public release

- **Installer** (Inno Setup or WiX): installs WheelBridge, sets autostart, and checks for vJoy (and ViGEmBus if Xbox pad
  mode is used). It links to the official download pages rather than bundling them, until redistribution terms are checked.
- **Releases:** GitHub Actions builds the installer on tags (`v1.0.0`) and attaches it to a GitHub Release.
- **Docs:** README quick start, AC/CM binding guide with screenshots, troubleshooting, a **compatible wheels table**
  (VID/PID, tested by whom), and issue templates asking for `--probe` output.
- Other Xbox wheels: the code is already generic via `RacingWheel`. Add a "report your wheel" flow that copies probe output.
- Privacy: no telemetry; everything stays on the PC; the settings page is bound to localhost only.

## Milestone 5: Later / nice to have

- Rumble or other output to the wheel if `WheelMotor` exists on some wheels.
- Sequential shifter / handbrake support for wheels that report them (code paths exist, untested).
- Native settings window instead of the browser page, only if users ask.

## Decisions still needed from the owner (before Milestone 4)

1. **License.** Recommended: MIT (simple, matches the original project). Alternative: GPL-3.0 if you want forks to stay open.
2. **Code signing.** Without it, Windows SmartScreen warns on download. Options: ship unsigned with a note (free), or
   pay for a signing service. Decide at release time.
3. **Name.** Check that "WheelBridge" isn't already used by a similar tool before going public.
4. **Repo visibility.** Private until Milestone 1 passes, then public? Or public now?

## Working rules for Claude Code

- Follow the milestones in order; don't build Milestone 3 on unproven Milestone 0 assumptions.
- After each milestone: tests pass, CI green, CLAUDE.md "Verification status" table updated, one commit per logical change.
- When you need the owner, ask for one physical action at a time and say exactly what to do.
