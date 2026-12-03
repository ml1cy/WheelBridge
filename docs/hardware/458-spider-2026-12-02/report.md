## Hardware facts (probe session 2026-12-02 22:12)

| Fact | Value | How measured |
|---|---|---|
| Windows display name | Xbox One Game Controller | `device.name` |
| VID:PID | 044F:B671 | `device.vidPid` |
| HasClutch / HasHandbrake / WheelMotor | True / False / False | `device` line |
| Steering full left / centre / full right | -0.9998 / -0.0301..-0.0279 / 1 | live readings (ts != 0) |
| Throttle released (min..max) / floored | 0..0 / 1 | live readings (ts != 0) |
| Brake released (min..max) / floored | 0..0 / 1 | live readings (ts != 0) |
| Resting noise (max-min) steer / throttle / brake | 0.0022 / 0 / 0 | 5 s hands off |
| Physical rotation, lock to lock | 240 deg (owner) | owner / manual |
| Loop at 250 Hz | 250 Hz, p99 4.478 ms, max 4.517 ms, 221.5 wheel reports/s | windowless probe, 10 s |
| Loop at 1000 Hz | 1000 Hz, p99 1.018 ms, max 3.539 ms, 191 wheel reports/s | windowless probe, 10 s |
| Input keeps arriving with another window focused | YES: input kept arriving with another window focused | windowless probe, 30 s while unfocused |

Button map (label on the wheel -> bit -> `PhysButtons.Names`):

| Label | Bit(s) |
|---|---|
| X | bit 10 = Button5 |
| Y | bit 11 = Button6 |
| A | bit 8 = Button3 |
| B | bit 9 = Button4 |
| View | bit 7 = Button2 |
| Menu | bit 6 = Button1 |
| Dpad Up | bit 2 = DPadUp |
| Dpad Down | bit 3 = DPadDown |
| Dpad Left | bit 4 = DPadLeft |
| Dpad Right | bit 5 = DPadRight |
| Right Paddle | bit 1 = NextGear |
| Left Paddle | bit 0 = PreviousGear |
| Menu | bit 6 = Button1 |
