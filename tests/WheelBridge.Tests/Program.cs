using System.Text.Json;
using WheelBridge.Core;

// Tiny dependency-free test runner (no NuGet needed). Exit code 1 if anything fails.
int passed = 0, failed = 0;

void Test(string name, Action body)
{
    try { body(); passed++; Console.WriteLine($"  ok    {name}"); }
    catch (Exception ex) { failed++; Console.WriteLine($"  FAIL  {name}\n        {ex.Message}"); }
}

void True(bool cond, string msg = "expected true") { if (!cond) throw new Exception(msg); }
void Near(double actual, double expected, double tol = 1e-4, string? what = null)
{
    if (Math.Abs(actual - expected) > tol) throw new Exception($"{what ?? "value"}: expected {expected}, got {actual}");
}
bool WaitFor(Func<bool> cond, int ms = 3000)
{
    var end = Environment.TickCount64 + ms;
    while (Environment.TickCount64 < end) { if (cond()) return true; Thread.Sleep(5); }
    return cond();
}

Console.WriteLine("Curves");
Test("pedal is linear by default", () =>
{
    var c = new AxisConfig();
    Near(Curves.Pedal(0, c), 0); Near(Curves.Pedal(0.5f, c), 0.5); Near(Curves.Pedal(1, c), 1);
});
Test("pedal deadzone and saturation", () =>
{
    var c = new AxisConfig { Deadzone = 0.1, Saturation = 0.9 };
    Near(Curves.Pedal(0.05f, c), 0); Near(Curves.Pedal(0.5f, c), 0.5); Near(Curves.Pedal(0.95f, c), 1);
});
Test("pedal gamma", () =>
{
    var c = new AxisConfig { Gamma = 2 };
    Near(Curves.Pedal(0.5f, c), 0.25);
});
Test("pedal invert", () =>
{
    var c = new AxisConfig { Invert = true };
    Near(Curves.Pedal(0, c), 1); Near(Curves.Pedal(1, c), 0); Near(Curves.Pedal(0.25f, c), 0.75);
});
Test("pedal clamps out-of-range and NaN", () =>
{
    var c = new AxisConfig();
    Near(Curves.Pedal(5, c), 1); Near(Curves.Pedal(-5, c), 0); Near(Curves.Pedal(float.NaN, c), 0);
});
Test("steering is linear and symmetric by default", () =>
{
    var c = new SteeringConfig();
    Near(Curves.Steer(-1, c), -1); Near(Curves.Steer(0, c), 0); Near(Curves.Steer(0.3f, c), 0.3); Near(Curves.Steer(-0.3f, c), -0.3);
});
Test("steering range 0.5 reaches full lock at half rotation", () =>
{
    var c = new SteeringConfig { Range = 0.5 };
    Near(Curves.Steer(0.25f, c), 0.5); Near(Curves.Steer(0.5f, c), 1); Near(Curves.Steer(0.9f, c), 1);
});
Test("steering trim shifts the centre", () =>
{
    var c = new SteeringConfig { Trim = 0.1 };
    Near(Curves.Steer(-0.1f, c), 0); Near(Curves.Steer(0, c), 0.1);
});
Test("steering invert and deadzone", () =>
{
    var c = new SteeringConfig { Invert = true, Deadzone = 0.1 };
    Near(Curves.Steer(0.05f, c), 0); True(Curves.Steer(0.5f, c) < 0, "inverted should be negative");
});

Console.WriteLine("Mapper");
Test("default vJoy button mapping", () =>
{
    var m = new Mapper(BridgeConfig.CreateDefault());
    var s = new WheelState { Buttons = 1u << Array.IndexOf(PhysButtons.Names, "Button1") };
    True(m.Map(s).VJoyButtons == 1u, "Button1 -> vJoy 1");
    s.Buttons = 1u << Array.IndexOf(PhysButtons.Names, "Button6");
    True(m.Map(s).VJoyButtons == 1u << 5, "Button6 -> vJoy 6");
    s.Buttons = 1u << Array.IndexOf(PhysButtons.Names, "PreviousGear");
    True(m.Map(s).VJoyButtons == 1u << 6, "PreviousGear -> vJoy 7");
    s.Buttons = 1u << Array.IndexOf(PhysButtons.Names, "DPadRight");
    True(m.Map(s).VJoyButtons == 1u << 11, "DPadRight -> vJoy 12");
    s.Buttons = 1u << Array.IndexOf(PhysButtons.Names, "Button16");
    True(m.Map(s).VJoyButtons == 1u << 21, "Button16 -> vJoy 22");
});
Test("the 458 Spider's 12 buttons all fit in vJoy 1..12, each on its own", () =>
{
    var d = BridgeConfig.DefaultVJoyButtons();
    var real = new[] { "PreviousGear", "NextGear", "DPadUp", "DPadDown", "DPadLeft", "DPadRight", "Button1", "Button2", "Button3", "Button4", "Button5", "Button6" };
    True(real.Select(n => d[n]).OrderBy(v => v).SequenceEqual(Enumerable.Range(1, 12)), "1..12, no gaps or repeats");
    True(d.Values.Distinct().Count() == d.Count, "every default target is distinct");
});
Test("a version 1 config with the old default map is migrated; a customised one is kept", () =>
{
    var map = string.Join(",", Enumerable.Range(1, 16).Select(i => $"\"Button{i}\":{i}"));
    var oldDefault = "{\"version\":1,\"vJoyButtons\":{" + map + ",\"PreviousGear\":17,\"NextGear\":18,\"DPadUp\":19,\"DPadDown\":20,\"DPadLeft\":21,\"DPadRight\":22}}";
    var c = JsonSerializer.Deserialize<BridgeConfig>(oldDefault, Json.Options)!.Sanitize();
    True(c.Version == BridgeConfig.CurrentVersion, "version bumped");
    True(c.VJoyButtons["NextGear"] == 8 && c.VJoyButtons["DPadUp"] == 9, "old default replaced");
    var custom = oldDefault.Replace("\"NextGear\":18", "\"NextGear\":3");
    var k = JsonSerializer.Deserialize<BridgeConfig>(custom, Json.Options)!.Sanitize();
    True(k.VJoyButtons["NextGear"] == 3 && k.VJoyButtons["DPadUp"] == 19, "customised map left alone");
});
Test("default Xbox button mapping", () =>
{
    var m = new Mapper(BridgeConfig.CreateDefault());
    uint Bit(string n) => 1u << Array.IndexOf(PhysButtons.Names, n);
    True(m.Map(new WheelState { Buttons = Bit("Button3") }).XboxButtons == XboxButton.A);
    True(m.Map(new WheelState { Buttons = Bit("NextGear") }).XboxButtons == XboxButton.RightShoulder);
    True(m.Map(new WheelState { Buttons = Bit("DPadUp") | Bit("Button6") }).XboxButtons == (XboxButton.DPadUp | XboxButton.Y));
    True(m.Map(new WheelState { Buttons = Bit("Button10") }).XboxButtons == XboxButton.None);
});
Test("unassigned (0) button sends nothing; custom target works", () =>
{
    var cfg = BridgeConfig.CreateDefault();
    cfg.VJoyButtons["Button1"] = 0;
    cfg.VJoyButtons["Button2"] = 32;
    cfg.XboxButtons["Button2"] = "Guide";
    var m = new Mapper(cfg.Sanitize());
    True(m.Map(new WheelState { Buttons = 1u << 6 }).VJoyButtons == 0, "Button1 unassigned");
    var o = m.Map(new WheelState { Buttons = 1u << 7 });
    True(o.VJoyButtons == 1u << 31, "Button2 -> vJoy 32");
    True(o.XboxButtons == XboxButton.Guide, "Button2 -> Guide");
});
Test("two physical buttons may share a target", () =>
{
    var cfg = BridgeConfig.CreateDefault();
    cfg.VJoyButtons["Button1"] = 5; cfg.VJoyButtons["Button2"] = 5;
    var m = new Mapper(cfg.Sanitize());
    True(m.Map(new WheelState { Buttons = 0b11000000 }).VJoyButtons == 1u << 4);
});
Test("missing clutch/handbrake map to zero", () =>
{
    var m = new Mapper(BridgeConfig.CreateDefault());
    var o = m.Map(new WheelState { Clutch = 1, Handbrake = 1, HasClutch = false, HasHandbrake = false });
    Near(o.Clutch, 0); Near(o.Handbrake, 0);
    o = m.Map(new WheelState { Clutch = 1, Handbrake = 0.5f, HasClutch = true, HasHandbrake = true });
    Near(o.Clutch, 1); Near(o.Handbrake, 0.5);
});

Console.WriteLine("Config");
Test("defaults survive a JSON round trip", () =>
{
    var a = BridgeConfig.CreateDefault();
    var b = JsonSerializer.Deserialize<BridgeConfig>(JsonSerializer.Serialize(a, Json.Options), Json.Options)!.Sanitize();
    True(JsonSerializer.Serialize(a, Json.Options) == JsonSerializer.Serialize(b, Json.Options));
});
Test("sanitize clamps wild values", () =>
{
    var c = new BridgeConfig { VJoyDevice = 99, PollHz = 5, Backend = (BackendKind)42 };
    c.Steering.Range = 0; c.Steering.Trim = 9; c.Throttle.Gamma = double.NaN; c.Brake.Deadzone = 5;
    c.VJoyButtons["Button1"] = 500;
    c.XboxButtons["Button1"] = "A, B";
    c.Sanitize();
    True(c.VJoyDevice == 16); True(c.PollHz == 30); True(c.Backend == BackendKind.VJoy);
    Near(c.Steering.Range, 0.1); Near(c.Steering.Trim, 0.5); Near(c.Throttle.Gamma, 1); Near(c.Brake.Deadzone, 0.9);
    True(c.VJoyButtons["Button1"] == 32); True(c.XboxButtons["Button1"] == "None");
});
Test("partial JSON is filled with defaults", () =>
{
    var c = JsonSerializer.Deserialize<BridgeConfig>("""{"backend":"Xbox360","steering":{"range":0.6},"vJoyButtons":{"Button1":9}}""", Json.Options)!.Sanitize();
    True(c.Backend == BackendKind.Xbox360); Near(c.Steering.Range, 0.6);
    True(c.VJoyButtons["Button1"] == 9); True(c.VJoyButtons["Button2"] == 2, "missing key gets default");
    True(c.XboxButtons["Button3"] == "A");
});
Test("config store saves, loads and quarantines a corrupt file", () =>
{
    var dir = Path.Combine(Path.GetTempPath(), "wb-test-" + Guid.NewGuid().ToString("N"));
    var store = new ConfigStore(Path.Combine(dir, "config.json"));
    True(store.Load().Backend == BackendKind.VJoy, "missing file -> defaults");
    var cfg = BridgeConfig.CreateDefault(); cfg.Backend = BackendKind.Xbox360; cfg.Steering.Range = 0.7;
    store.Save(cfg);
    var back = store.Load(); True(back.Backend == BackendKind.Xbox360); Near(back.Steering.Range, 0.7);
    File.WriteAllText(store.Path, "{ not json");
    True(store.Load().Backend == BackendKind.VJoy, "corrupt -> defaults");
    True(File.Exists(store.Path + ".bad"), "corrupt file kept as .bad");
    Directory.Delete(dir, true);
});
Test("OutputState equality ignores sub-resolution noise", () =>
{
    var a = new OutputState { Steering = 0.5f }; var b = new OutputState { Steering = 0.5f + 1e-7f };
    True(a == b); b.Steering = 0.51f; True(a != b);
    b = a; b.VJoyButtons = 1; True(a != b);
});

Console.WriteLine("Wheel calibration");
Test("calibration scales each steering side to its own end stop around the measured centre", () =>
{
    var c = new WheelCalibration { SteerLeft = -0.9, SteerCentre = -0.05, SteerRight = 0.95 };
    Near(Curves.CalibrateSteer(-0.05f, c), 0, 1e-6, "centre");
    Near(Curves.CalibrateSteer(-0.9f, c), -1, 1e-6, "left stop");
    Near(Curves.CalibrateSteer(0.95f, c), 1, 1e-6, "right stop");
    Near(Curves.CalibrateSteer(0.45f, c), 0.5, 1e-6, "halfway right");
    Near(Curves.CalibrateSteer(-1f, c), -1, 1e-6, "past the stop clamps");
    Near(Curves.CalibrateSteer(float.NaN, c), 0);
});
Test("calibration maps pedals between released and floored", () =>
{
    Near(Curves.CalibratePedal(0.1f, 0.1, 0.9), 0); Near(Curves.CalibratePedal(0.5f, 0.1, 0.9), 0.5);
    Near(Curves.CalibratePedal(0.95f, 0.1, 0.9), 1); Near(Curves.CalibratePedal(0f, 0.1, 0.9), 0);
});
Test("mapper applies the calibration of its own wheel only, before the curves", () =>
{
    var cfg = BridgeConfig.CreateDefault();
    cfg.Calibrations["044F:B671"] = new WheelCalibration { SteerCentre = -0.05, ThrottleMax = 0.8 };
    cfg.Sanitize();
    var raw = new WheelState { Steering = -0.05f, Throttle = 0.8f };
    var cal = new Mapper(cfg, "044F:B671").Map(raw);
    Near(cal.Steering, 0, 1e-6, "rest offset removed"); Near(cal.Throttle, 1, 1e-6, "floored = full");
    var other = new Mapper(cfg, "045E:0B12").Map(raw);
    Near(other.Steering, -0.05, 1e-6, "other wheel uncalibrated"); Near(other.Throttle, 0.8, 1e-6);
    cfg.Throttle.Invert = true;
    Near(new Mapper(cfg, "044F:B671").Map(new WheelState { Throttle = 0.8f }).Throttle, 0, 1e-6, "invert after calibration");
});
Test("sanitize drops malformed calibration keys and clamps values", () =>
{
    var cfg = JsonSerializer.Deserialize<BridgeConfig>(
        "{\"calibrations\":{\"044F:B671\":{\"steerLeft\":0.5,\"steerCentre\":9,\"steerRight\":-3,\"throttleMin\":0.9,\"throttleMax\":0.1,\"rotationDegrees\":5},\"../x\":{},\"044f:b671\":{},\"044F:B67\":{}}}",
        Json.Options)!.Sanitize();
    True(cfg.Calibrations.Count == 1 && cfg.Calibrations.ContainsKey("044F:B671"), string.Join(",", cfg.Calibrations.Keys));
    var c = cfg.Calibrations["044F:B671"];
    True(c.SteerLeft <= -0.2 && c.SteerRight >= 0.2 && c.SteerCentre <= 0.3, "steering clamped");
    True(c.ThrottleMin <= 0.5 && c.ThrottleMax >= c.ThrottleMin + 0.2 - 1e-9, "pedal span kept");
    True(c.RotationDegrees == 90, $"rotation clamped, got {c.RotationDegrees}");
    var many = BridgeConfig.CreateDefault();
    for (int i = 0; i < 100; i++) many.Calibrations[$"{i:X4}:0001"] = new WheelCalibration();
    True(many.Sanitize().Calibrations.Count == BridgeConfig.MaxCalibrations, "bounded");
    var rt = JsonSerializer.Deserialize<BridgeConfig>(JsonSerializer.Serialize(cfg, Json.Options), Json.Options)!.Sanitize();
    Near(rt.Calibrations["044F:B671"].SteerCentre, c.SteerCentre, 1e-9, "round trip");
});
Test("wheel key and known rotation", () =>
{
    True(BridgeConfig.WheelKey(new DeviceInfo { VendorId = 0x044F, ProductId = 0xB671 }) == "044F:B671");
    True(BridgeConfig.WheelKey(null) == "");
    True(KnownWheels.Rotation("044F:B671") == 240 && KnownWheels.Rotation("0000:0000") == 0);
});

Console.WriteLine("Engine");

// A scriptable wheel for engine tests.
var fake = new FakeSource();
Test("engine drives the backend with mapped values, and only when they change", () =>
{
    var made = new List<NullBackend>();
    var engine = new BridgeEngine(fake, (k, c) => { var b = new NullBackend("fake " + k); made.Add(b); return b; }, null, BridgeConfig.CreateDefault());
    fake.State = new WheelState { Steering = 0.5f, Throttle = 1f, Buttons = 1u << 6 };
    fake.Connected = true;
    engine.Start();
    try
    {
        True(WaitFor(() => made.Count == 1 && made[0].Last.Throttle == 1f), "backend created and fed");
        Near(made[0].Last.Steering, 0.5); True(made[0].Last.VJoyButtons == 1u);
        int sends = made[0].Sends;
        Thread.Sleep(150);
        True(made[0].Sends == sends, $"no sends while nothing changes (was {sends}, now {made[0].Sends})");
        True(engine.GetStatus().BackendOk && engine.GetStatus().WheelConnected);
        True(WaitFor(() => engine.GetStatus().LoopHz > 100, 3000), "loop rate reported");
    }
    finally { engine.Dispose(); }
});
Test("wheel unplugged sends neutral", () =>
{
    var nb = new NullBackend("x");
    var engine = new BridgeEngine(fake, (k, c) => nb, null, BridgeConfig.CreateDefault());
    fake.State = new WheelState { Steering = 0.8f, Brake = 1f }; fake.Connected = true;
    engine.Start();
    try
    {
        True(WaitFor(() => nb.Last.Brake == 1f));
        fake.Connected = false;
        True(WaitFor(() => nb.Last.Brake == 0f && nb.Last.Steering == 0f), "neutral after unplug");
        True(!engine.GetStatus().WheelConnected);
    }
    finally { engine.Dispose(); }
});
Test("a wheel that has not reported yet gives neutral output, then live input", () =>
{
    var nb = new NullBackend("x");
    var cfg = BridgeConfig.CreateDefault();
    cfg.Steering.Trim = 0.2; cfg.Throttle.Invert = true; // mapping zeros would give steering 0.2 and full throttle
    var engine = new BridgeEngine(fake, (k, c) => nb, null, cfg);
    fake.State = new WheelState { Waiting = true }; fake.Connected = true;
    engine.Start();
    try
    {
        True(WaitFor(() => nb.Sends > 0 && engine.GetStatus().WaitingForInput), "waiting reported");
        True(nb.Last == default, $"neutral while waiting (steer {nb.Last.Steering}, throttle {nb.Last.Throttle})");
        True(engine.GetStatus().WheelConnected, "still counts as connected");
        fake.State = new WheelState { Steering = 0.1f, Timestamp = 5 };
        True(WaitFor(() => Math.Abs(nb.Last.Steering - 0.3f) < 1e-3), "live input mapped once it arrives");
        True(!engine.GetStatus().WaitingForInput);
    }
    finally { engine.Dispose(); }
});
Test("config change is applied live and backend is swapped", () =>
{
    var kinds = new List<BackendKind>();
    var engine = new BridgeEngine(fake, (k, c) => { kinds.Add(k); return new NullBackend(k.ToString()); }, null, BridgeConfig.CreateDefault());
    fake.State = new WheelState(); fake.Connected = true;
    engine.Start();
    try
    {
        True(WaitFor(() => kinds.Count == 1 && kinds[0] == BackendKind.VJoy));
        var cfg = engine.GetConfig(); cfg.Backend = BackendKind.Xbox360;
        engine.ApplyConfig(cfg);
        True(WaitFor(() => kinds.Count == 2 && kinds[1] == BackendKind.Xbox360), "swapped to Xbox360");
        cfg.Enabled = false; engine.ApplyConfig(cfg);
        True(WaitFor(() => !engine.GetStatus().BackendOk && engine.GetStatus().BackendMessage.Contains("disabled")), "disabled releases device");
        cfg.Enabled = true; cfg.Backend = BackendKind.VJoy; cfg.VJoyDevice = 3; engine.ApplyConfig(cfg);
        True(WaitFor(() => kinds.Count == 3), "re-enabled");
        cfg.VJoyDevice = 4; engine.ApplyConfig(cfg);
        True(WaitFor(() => kinds.Count == 4), "changing the vJoy device id rebuilds the backend");
    }
    finally { engine.Dispose(); }
});
Test("calibration changes take effect without restarting", () =>
{
    var nb = new NullBackend("x");
    var engine = new BridgeEngine(fake, (k, c) => nb, null, BridgeConfig.CreateDefault());
    fake.State = new WheelState { Steering = 0.25f }; fake.Connected = true;
    engine.Start();
    try
    {
        True(WaitFor(() => Math.Abs(nb.Last.Steering - 0.25f) < 1e-3));
        var cfg = engine.GetConfig(); cfg.Steering.Range = 0.5; engine.ApplyConfig(cfg);
        True(WaitFor(() => Math.Abs(nb.Last.Steering - 0.5f) < 1e-3), "range halved -> steering doubled");
    }
    finally { engine.Dispose(); }
});
Test("engine applies the connected wheel's calibration and reports it", () =>
{
    var nb = new NullBackend("x");
    var src = new FakeSource { Info = new DeviceInfo { Name = "458", VendorId = 0x044F, ProductId = 0xB671 } };
    var cfg = BridgeConfig.CreateDefault();
    cfg.Calibrations["044F:B671"] = new WheelCalibration { SteerCentre = -0.05, SteerRight = 0.55 };
    var engine = new BridgeEngine(src, (k, c) => nb, null, cfg);
    src.State = new WheelState { Steering = 0.25f, Timestamp = 1 }; src.Connected = true;
    engine.Start();
    try
    {
        True(WaitFor(() => Math.Abs(nb.Last.Steering - 0.5f) < 1e-3), $"calibrated (got {nb.Last.Steering})");
        var st = engine.GetStatus();
        True(st.WheelKey == "044F:B671" && st.Calibrated && st.KnownRotationDegrees == 240, "status");
        src.Info = new DeviceInfo { Name = "other", VendorId = 0x046D, ProductId = 0xC24F };
        True(WaitFor(() => Math.Abs(nb.Last.Steering - 0.25f) < 1e-3), "another wheel is not calibrated");
        True(WaitFor(() => !engine.GetStatus().Calibrated));
        var c2 = engine.GetConfig(); c2.Calibrations["046D:C24F"] = new WheelCalibration { SteerRight = 0.5 };
        engine.ApplyConfig(c2);
        True(WaitFor(() => Math.Abs(nb.Last.Steering - 0.5f) < 1e-3), "saving a calibration applies at once");
    }
    finally { engine.Dispose(); }
});
Test("a failing backend is reported, retried, and recovers", () =>
{
    int attempts = 0; var nb = new NullBackend("recovered");
    var engine = new BridgeEngine(fake, (k, c) => { if (++attempts < 3) throw new InvalidOperationException("vJoy not installed"); return nb; }, null, BridgeConfig.CreateDefault())
    { RetryDelay = TimeSpan.FromMilliseconds(40) };
    fake.State = new WheelState { Throttle = 0.5f }; fake.Connected = true;
    engine.Start();
    try
    {
        True(WaitFor(() => engine.GetStatus().BackendMessage.Contains("vJoy not installed")), "error surfaced");
        True(WaitFor(() => engine.GetStatus().BackendOk && attempts == 3), "recovered after retries");
        True(WaitFor(() => Math.Abs(nb.Last.Throttle - 0.5f) < 1e-3), "fed after recovery");
    }
    finally { engine.Dispose(); }
});
Test("a backend that throws on Send is dropped and rebuilt", () =>
{
    int made = 0;
    var engine = new BridgeEngine(fake, (k, c) => { made++; return new ThrowOnce(); }, null, BridgeConfig.CreateDefault())
    { RetryDelay = TimeSpan.FromMilliseconds(40) };
    fake.State = new WheelState { Throttle = 1f }; fake.Connected = true;
    engine.Start();
    try { True(WaitFor(() => made >= 2), "rebuilt after Send failure"); }
    finally { engine.Dispose(); }
});
Test("dispose centres the device and disposes the backend", () =>
{
    var nb = new TrackingBackend();
    var engine = new BridgeEngine(fake, (k, c) => nb, null, BridgeConfig.CreateDefault());
    fake.State = new WheelState { Steering = 1f, Throttle = 1f }; fake.Connected = true;
    engine.Start();
    True(WaitFor(() => nb.Last.Throttle == 1f));
    engine.Dispose();
    True(nb.Disposed, "disposed"); True(nb.Last.Throttle == 0f && nb.Last.Steering == 0f, "neutral sent before dispose");
});
Test("applying a config persists it", () =>
{
    var dir = Path.Combine(Path.GetTempPath(), "wb-test-" + Guid.NewGuid().ToString("N"));
    var store = new ConfigStore(Path.Combine(dir, "config.json"));
    var engine = new BridgeEngine(fake, (k, c) => new NullBackend("x"), store, BridgeConfig.CreateDefault());
    var cfg = engine.GetConfig(); cfg.Steering.Gamma = 1.7; engine.ApplyConfig(cfg);
    Near(store.Load().Steering.Gamma, 1.7); True(engine.GetStatus().SaveError == "");
    Directory.Delete(dir, true);
});

Console.WriteLine("Timing");
Test("interval stats: mean, std, p99, max", () =>
{
    var st = new IntervalStats();
    True(st.Summarise().Count == 0, "empty is all zeros");
    for (int i = 0; i < 99; i++) st.Add(2.0);
    st.Add(12.0);
    st.Add(double.NaN); st.Add(-1); // ignored
    var s = st.Summarise();
    True(s.Count == 100, "count"); Near(s.MeanMs, 2.1); Near(s.MaxMs, 12); Near(s.P99Ms, 2.0);
    Near(s.StdMs, Math.Sqrt((99 * 0.01 + 98.01) / 100), 1e-9, "std");
});
Test("loop pacer holds roughly the requested rate", () =>
{
    var clock = System.Diagnostics.Stopwatch.StartNew();
    var pacer = new LoopPacer(clock);
    int n = 0;
    while (clock.ElapsedMilliseconds < 500) { pacer.Wait(200, () => false); n++; }
    True(n is > 70 and < 120, $"expected about 100 ticks in 0.5 s at 200 Hz, got {n}");
});
Test("loop pacer stops waiting when asked", () =>
{
    var clock = System.Diagnostics.Stopwatch.StartNew();
    var pacer = new LoopPacer(clock);
    pacer.Wait(30, () => true);
    True(clock.ElapsedMilliseconds < 20, "returned immediately");
});

Console.WriteLine("Probe");
List<JsonElement> RunProbe(IWheelSource src, double seconds, int hz = 500)
{
    var sw = new StringWriter();
    new Probe(src, sw) { Hz = hz, Duration = TimeSpan.FromSeconds(seconds) }.Run();
    return sw.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonDocument.Parse(l).RootElement.Clone()).ToList();
}
string Type(JsonElement e) => e.GetProperty("type").GetString()!;
Test("probe reports device, edges, changes only, rate and summary", () =>
{
    var src = new ScriptedSource();
    src.Script = t => t < 0.3
        ? new WheelState { Steering = -0.9f, Throttle = 0f, Timestamp = 1 }
        : new WheelState { Steering = 0.8f, Throttle = 1f, Buttons = (1u << 6) | (1u << 25), Timestamp = 2 };
    var lines = RunProbe(src, 1.2);
    True(Type(lines[0]) == "start", "start first");
    var dev = lines.First(l => Type(l) == "device");
    True(dev.GetProperty("vidPid").GetString() == "044F:B65E", "vid:pid formatted as hex");
    True(lines.Count(l => Type(l) == "reading") == 2, "only two distinct readings written");
    var presses = lines.Where(l => Type(l) == "press").Select(l => l.GetProperty("name").GetString()).ToList();
    True(presses.SequenceEqual(new[] { "Button1", "bit25" }), "press edges incl. unknown bit: " + string.Join(",", presses));
    var rate = lines.First(l => Type(l) == "rate");
    True(rate.GetProperty("loopHz").GetDouble() > 200, "loop rate measured");
    True(rate.GetProperty("deviceUpdates").GetInt64() == 2, "two distinct device timestamps");
    var sum = lines[^1];
    True(Type(sum) == "summary", "summary last");
    Near(sum.GetProperty("steering").GetProperty("min").GetDouble(), -0.9);
    Near(sum.GetProperty("steering").GetProperty("max").GetDouble(), 0.8);
    True(sum.GetProperty("unknownBitsSeen").GetUInt32() == 1u << 25, "unknown bits reported");
    True(sum.GetProperty("buttonsSeen").EnumerateArray().Any(b => b.GetString() == "Button1"));
});
Test("probe leaves waiting readings out of the ranges", () =>
{
    var src = new ScriptedSource();
    src.Script = t => t < 0.2 ? new WheelState { Waiting = true } : new WheelState { Steering = -0.5f, Throttle = 0.4f, Timestamp = 9 };
    var lines = RunProbe(src, 0.5);
    var sum = lines[^1];
    Near(sum.GetProperty("steering").GetProperty("max").GetDouble(), -0.5, 1e-6, "zeros not counted as steering max");
    Near(sum.GetProperty("throttle").GetProperty("min").GetDouble(), 0.4, 1e-6, "zeros not counted as throttle min");
    True(lines.Any(l => Type(l) == "reading" && l.GetProperty("waiting").GetBoolean()), "waiting reading still written");
});
Test("probe reports unplug and replug", () =>
{
    var src = new ScriptedSource();
    src.Script = t => t is > 0.1 and < 0.25 ? null : new WheelState { Brake = 0.5f };
    var lines = RunProbe(src, 0.4);
    var devs = lines.Where(l => Type(l) == "device").Select(l => l.GetProperty("connected").GetBoolean()).ToList();
    True(devs.SequenceEqual(new[] { true, false, true }), "connected, lost, connected: " + string.Join(",", devs));
});

Console.WriteLine($"\n{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

sealed class FakeSource : IWheelSource
{
    private volatile bool _connected;
    private WheelState _state;
    private readonly object _l = new();
    public bool Connected { get => _connected; set => _connected = value; }
    public WheelState State { get { lock (_l) return _state; } set { lock (_l) _state = value; } }
    private volatile DeviceInfo _info = new() { Name = "fake" };
    public DeviceInfo Info { get => _info; set => _info = value; }
    public DeviceInfo? Device => _info;
    public bool TryRead(out WheelState state) { state = State; return _connected; }
    public void Dispose() { }
}

/// <summary>A wheel driven by a function of time; null means unplugged.</summary>
sealed class ScriptedSource : IWheelSource
{
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    public Func<double, WheelState?> Script { get; set; } = _ => new WheelState();
    public DeviceInfo? Device { get; } = new DeviceInfo { Name = "scripted", VendorId = 0x044F, ProductId = 0xB65E };
    public bool TryRead(out WheelState state)
    {
        var s = Script(_clock.Elapsed.TotalSeconds);
        state = s ?? default;
        return s.HasValue;
    }
    public void Dispose() { }
}

sealed class ThrowOnce : IOutputBackend
{
    public string Description => "throws";
    public void Send(in OutputState state) { if (state.Throttle > 0) throw new InvalidOperationException("device vanished"); }
    public void Dispose() { }
}

sealed class TrackingBackend : IOutputBackend
{
    public string Description => "tracking";
    public OutputState Last; public bool Disposed;
    public void Send(in OutputState state) { Last = state; }
    public void Dispose() { Disposed = true; }
}
