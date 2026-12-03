using System.Diagnostics;
using WheelBridge.Core;

namespace WheelBridge.Host;

internal sealed class Options
{
    public int Port { get; private set; } = 5885;
    public bool Simulate { get; private set; }
    public bool DryRun { get; private set; }
    public bool Open { get; private set; }
    public bool Help { get; private set; }
    public string? ConfigPath { get; private set; }
    public bool Probe { get; private set; }
    public bool Devices { get; private set; }
    public int ProbeHz { get; private set; } = 500;
    public double ProbeSeconds { get; private set; }
    public string? ProbeOut { get; private set; }
    public string Url => $"http://127.0.0.1:{Port}/";

    public const string HelpText = """
        WheelBridge - make an Xbox-only racing wheel work in any PC game.

          --open          open the settings page in your browser once started
          --port <n>      port for the settings page (default 5885, localhost only)
          --config <path> use a different config file
          --simulate      use a fake wheel (sweeps its axes) instead of real hardware
          --dry-run       do not create any virtual device (preview only)
          --help          show this text

        Hardware probe (prints what the wheel reports as JSON lines, then exits; no settings page,
        no virtual device, safe to run while WheelBridge is running):
          --probe           start the probe
          --hz <n>          probe loop rate, 30..1000 (default 500)
          --seconds <n>     stop after n seconds (default: run until Ctrl+C)
          --out <path>      write the JSON lines to a file instead of the console
          e.g.  WheelBridge.exe --probe --seconds 20 --out probe.jsonl

          --devices         list every game controller Windows reports (any type) with one reading each,
                            as JSON lines, then exit. Use it when the wheel is not detected. Takes --out.
        """;

    public static Options Parse(string[] args)
    {
        var o = new Options();
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "--open": o.Open = true; break;
                case "--simulate": o.Simulate = true; break;
                case "--dry-run": o.DryRun = true; break;
                case "--help": case "-h": case "/?": o.Help = true; break;
                case "--port" when i + 1 < args.Length && int.TryParse(args[i + 1], out var p) && p is > 0 and < 65536:
                    o.Port = p; i++; break;
                case "--config" when i + 1 < args.Length:
                    o.ConfigPath = args[++i]; break;
                case "--probe": o.Probe = true; break;
                case "--devices": o.Devices = true; break;
                case "--hz" when i + 1 < args.Length && int.TryParse(args[i + 1], out var hz):
                    o.ProbeHz = Math.Clamp(hz, 30, 1000); i++; break;
                case "--seconds" when i + 1 < args.Length && double.TryParse(args[i + 1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var sec):
                    o.ProbeSeconds = Math.Max(0, sec); i++; break;
                case "--out" when i + 1 < args.Length:
                    o.ProbeOut = args[++i]; break;
            }
        }
        return o;
    }
}

internal static class Log
{
    private static string? _path;
    private static readonly object L = new();

    public static void Init()
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WheelBridge");
            Directory.CreateDirectory(dir);
            _path = Path.Combine(dir, "wheelbridge.log");
            // Keep the log from growing without bound.
            if (File.Exists(_path) && new FileInfo(_path).Length > 512 * 1024) File.Move(_path, _path + ".old", overwrite: true);
        }
        catch { _path = null; }
    }

    public static void Info(string message)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}";
        try { Console.WriteLine(line); } catch { /* no console in a windowed build */ }
        if (_path == null) return;
        try { lock (L) File.AppendAllText(_path, line + Environment.NewLine); } catch { }
    }
}

/// <summary>Everything that differs between Windows and the hardware-free build.</summary>
internal static class Platform
{
    public static IWheelSource CreateSource(bool simulate)
    {
#if WB_WINDOWS
        if (!simulate) return new RacingWheelSource();
#else
        if (!simulate) Log.Info("Not running on Windows: using the simulated wheel.");
#endif
        return new SimulatedWheelSource();
    }

    public static BackendFactory CreateBackendFactory(bool dryRun) => (kind, cfg) =>
    {
        if (dryRun) return new NullBackend($"Dry run: nothing is sent ({kind})");
#if WB_WINDOWS
        return kind switch
        {
            BackendKind.VJoy => new VJoyBackend(cfg.VJoyDevice),
            BackendKind.Xbox360 => new Xbox360Backend(),
            _ => throw new InvalidOperationException("No output selected."),
        };
#else
        throw new PlatformNotSupportedException("Virtual devices need Windows. Start with --dry-run to preview the UI.");
#endif
    };

    public static IDisposable? TryAcquireSingleInstance()
    {
        if (!OperatingSystem.IsWindows()) return new NoopDisposable();
        var m = new Mutex(initiallyOwned: true, name: @"Local\WheelBridge.Host", out bool created);
        if (created) return m;
        m.Dispose();
        return null;
    }

    public static IDisposable BeginHighResolutionTimer()
    {
#if WB_WINDOWS
        return TimerResolution.Begin();
#else
        return new NoopDisposable();
#endif
    }

    /// <summary>
    /// The Windows build is a windowed (WinExe) program, so it has no console of its own. When run from a terminal
    /// for console output (--probe, --help), attach to the terminal's console. Output that is already redirected
    /// to a pipe or file (as when Claude Code runs it) works without this.
    /// </summary>
    public static void AttachParentConsole()
    {
#if WB_WINDOWS
        try
        {
            if (Console.IsOutputRedirected) return;
            if (AttachConsole(-1)) // ATTACH_PARENT_PROCESS
                Console.SetOut(new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true });
        }
        catch { /* no console available; --out still works */ }
#endif
    }

#if WB_WINDOWS
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int processId);
#endif

    public static void OpenBrowser(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Info("Could not open the browser: " + ex.Message); }
    }

    private sealed class NoopDisposable : IDisposable { public void Dispose() { } }
}
