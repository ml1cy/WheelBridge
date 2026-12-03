using System.Diagnostics;
using System.Text.Json;

namespace WheelBridge.Core;

/// <summary>
/// Hardware probe: reads a wheel source in a tight loop and writes what it sees as JSON lines.
/// It is how the real wheel's identity, ranges, button bits and timing get measured (PLAN.md Milestone 0).
///
/// Line types (field "type"):
///   start    the settings of this run
///   device   wheel identity, whenever it appears, changes or disappears ("connected": false)
///   reading  a raw reading, written only when an axis or button changed
///   press / release   a button edge, with its bit number and name
///   rate     once a second: loop rate, loop-interval jitter, and how many fresh device reports arrived
///   summary  at the end: min/max seen per axis (waiting readings excluded), every button seen, clutch/handbrake flags
/// </summary>
public sealed class Probe
{
    private readonly IWheelSource _source;
    private readonly TextWriter _out;

    public int Hz { get; init; } = 500;

    /// <summary>Stop after this long. Zero or negative means run until <see cref="Stop"/> is called.</summary>
    public TimeSpan Duration { get; init; }

    /// <summary>Readings whose axes all differ by less than this from the last written one are not written.</summary>
    public float AxisEpsilon { get; init; } = 0.0005f;

    private volatile bool _stop;

    public Probe(IWheelSource source, TextWriter output)
    {
        _source = source;
        _out = output;
    }

    public void Stop() => _stop = true;

    private void Emit(object line)
    {
        _out.WriteLine(JsonSerializer.Serialize(line, Json.Options));
        _out.Flush();
    }

    private static double R(double v, int digits = 4) => Math.Round(v, digits);

    public void Run()
    {
        Emit(new { type = "start", hz = Hz, seconds = R(Duration.TotalSeconds, 1), os = Environment.OSVersion.VersionString, utc = DateTime.UtcNow });

        var clock = Stopwatch.StartNew();
        var pacer = new LoopPacer(clock);
        var intervals = new IntervalStats();

        DeviceInfo? lastDevice = null;
        bool everConnected = false, wasConnected = false;
        WheelState last = default;
        bool haveLast = false;

        var min = new float[5];
        var max = new float[5];
        bool haveRange = false;
        uint buttonsSeen = 0;
        bool hasClutch = false, hasHandbrake = false;

        long frames = 0, changes = 0, deviceUpdates = 0;
        ulong lastTs = 0;
        var rateStart = clock.Elapsed;
        var prevTick = clock.Elapsed;

        while (!_stop && (Duration <= TimeSpan.Zero || clock.Elapsed < Duration))
        {
            var now = clock.Elapsed;
            if (frames > 0) intervals.Add((now - prevTick).TotalMilliseconds);
            prevTick = now;

            bool connected = _source.TryRead(out var s);
            var device = _source.Device;
            double t = R(now.TotalMilliseconds, 2);

            if (connected != wasConnected || (connected && !SameDevice(device, lastDevice)))
            {
                if (connected && device != null)
                    Emit(new
                    {
                        type = "device", t, connected = true, name = device.Name,
                        vendorId = device.VendorId, productId = device.ProductId,
                        vidPid = $"{device.VendorId:X4}:{device.ProductId:X4}",
                        hasClutch = s.HasClutch, hasHandbrake = s.HasHandbrake, hasForceFeedback = device.HasForceFeedback,
                    });
                else if (!connected)
                    Emit(new { type = "device", t, connected = false });
                wasConnected = connected;
                lastDevice = connected ? device : null;
                haveLast = false;
            }

            if (connected)
            {
                everConnected = true;
                hasClutch |= s.HasClutch;
                hasHandbrake |= s.HasHandbrake;
                if (s.Timestamp != 0 && s.Timestamp != lastTs) { deviceUpdates++; lastTs = s.Timestamp; }

                // A waiting reading (no report from the wheel yet) is placeholder zeros, not a measurement.
                if (!s.Waiting)
                {
                    float[] axes = { s.Steering, s.Throttle, s.Brake, s.Clutch, s.Handbrake };
                    for (int i = 0; i < 5; i++)
                    {
                        if (!haveRange || axes[i] < min[i]) min[i] = axes[i];
                        if (!haveRange || axes[i] > max[i]) max[i] = axes[i];
                    }
                    haveRange = true;
                }
                buttonsSeen |= s.Buttons;

                uint edges = haveLast ? s.Buttons ^ last.Buttons : s.Buttons;
                for (int bit = 0; edges != 0 && bit < 32; bit++, edges >>= 1)
                {
                    if ((edges & 1u) == 0) continue;
                    bool down = ((s.Buttons >> bit) & 1u) != 0;
                    Emit(new { type = down ? "press" : "release", t, bit, name = NameOf(bit) });
                }

                if (!haveLast || Changed(s, last))
                {
                    changes++;
                    Emit(new
                    {
                        type = "reading", t, ts = s.Timestamp, waiting = s.Waiting,
                        steering = R(s.Steering), throttle = R(s.Throttle), brake = R(s.Brake),
                        clutch = R(s.Clutch), handbrake = R(s.Handbrake),
                        buttons = s.Buttons, pressed = Pressed(s.Buttons),
                    });
                    last = s;
                    haveLast = true;
                }
            }

            frames++;
            if (now - rateStart >= TimeSpan.FromSeconds(1))
            {
                var sum = intervals.Summarise();
                Emit(new
                {
                    type = "rate", t, connected,
                    loopHz = R(frames / (now - rateStart).TotalSeconds, 1),
                    intervalMeanMs = R(sum.MeanMs, 3), intervalStdMs = R(sum.StdMs, 3),
                    intervalP99Ms = R(sum.P99Ms, 3), intervalMaxMs = R(sum.MaxMs, 3),
                    deviceUpdates, changes,
                });
                intervals.Clear();
                frames = 0; changes = 0; deviceUpdates = 0;
                rateStart = now;
            }

            pacer.Wait(Hz, () => _stop);
        }

        object Range(int i) => haveRange ? new { min = R(min[i]), max = R(max[i]) } : null!;
        Emit(new
        {
            type = "summary", connected = everConnected, seconds = R(clock.Elapsed.TotalSeconds, 2),
            steering = Range(0), throttle = Range(1), brake = Range(2), clutch = Range(3), handbrake = Range(4),
            hasClutch, hasHandbrake,
            buttonsSeen = Pressed(buttonsSeen),
            unknownBitsSeen = buttonsSeen & ~PhysButtons.Mask,
        });
    }

    private bool Changed(in WheelState a, in WheelState b) =>
        a.Buttons != b.Buttons || a.Waiting != b.Waiting ||
        MathF.Abs(a.Steering - b.Steering) >= AxisEpsilon || MathF.Abs(a.Throttle - b.Throttle) >= AxisEpsilon ||
        MathF.Abs(a.Brake - b.Brake) >= AxisEpsilon || MathF.Abs(a.Clutch - b.Clutch) >= AxisEpsilon ||
        MathF.Abs(a.Handbrake - b.Handbrake) >= AxisEpsilon;

    private static bool SameDevice(DeviceInfo? a, DeviceInfo? b) =>
        ReferenceEquals(a, b) ||
        (a != null && b != null && a.Name == b.Name && a.VendorId == b.VendorId && a.ProductId == b.ProductId);

    private static string NameOf(int bit) => bit < PhysButtons.Count ? PhysButtons.Names[bit] : $"bit{bit}";

    private static string[] Pressed(uint bits)
    {
        var list = new List<string>();
        for (int bit = 0; bits != 0 && bit < 32; bit++, bits >>= 1)
            if ((bits & 1u) != 0) list.Add(NameOf(bit));
        return list.ToArray();
    }
}
