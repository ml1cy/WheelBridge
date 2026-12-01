using System.Diagnostics;

namespace WheelBridge.Core;

/// <summary>
/// Paces a polling loop to a target rate. Sleep(1) covers the bulk of each wait and a yield-spin covers the last
/// stretch, which is as precise as Windows allows without burning a core. Used by the engine and the probe so the
/// probe measures exactly the timing the engine gets.
/// </summary>
public sealed class LoopPacer
{
    private readonly Stopwatch _clock;
    private TimeSpan _next;

    public LoopPacer(Stopwatch clock)
    {
        _clock = clock;
        _next = clock.Elapsed;
    }

    /// <summary>Blocks until the next tick at <paramref name="hz"/> is due, or <paramref name="stop"/> returns true.</summary>
    public void Wait(int hz, Func<bool> stop)
    {
        _next += TimeSpan.FromSeconds(1.0 / Math.Max(30, hz));
        // Fell far behind (debugger, sleep/resume, starved CPU): resynchronise instead of bursting to catch up.
        if (_next < _clock.Elapsed - TimeSpan.FromMilliseconds(50)) _next = _clock.Elapsed;
        while (!stop())
        {
            var remaining = _next - _clock.Elapsed;
            if (remaining <= TimeSpan.Zero) break;
            if (remaining > TimeSpan.FromMilliseconds(1.5)) Thread.Sleep(1);
            else Thread.Yield();
        }
    }
}

/// <summary>Summary of loop-to-loop intervals, for measuring jitter.</summary>
public readonly record struct IntervalSummary(int Count, double MeanMs, double StdMs, double P99Ms, double MaxMs);

/// <summary>Collects intervals (in milliseconds) and summarises them.</summary>
public sealed class IntervalStats
{
    private readonly List<double> _ms = new();

    public int Count => _ms.Count;

    public void Add(double ms)
    {
        if (double.IsFinite(ms) && ms >= 0) _ms.Add(ms);
    }

    public void Clear() => _ms.Clear();

    public IntervalSummary Summarise()
    {
        if (_ms.Count == 0) return new IntervalSummary(0, 0, 0, 0, 0);
        double mean = _ms.Average();
        double var = _ms.Sum(x => (x - mean) * (x - mean)) / _ms.Count;
        var sorted = _ms.OrderBy(x => x).ToArray();
        // Nearest-rank percentile.
        int rank = (int)Math.Ceiling(0.99 * sorted.Length) - 1;
        double p99 = sorted[Math.Clamp(rank, 0, sorted.Length - 1)];
        return new IntervalSummary(_ms.Count, mean, Math.Sqrt(var), p99, sorted[^1]);
    }
}
