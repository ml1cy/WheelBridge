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
    public string Url => $"http://127.0.0.1:{Port}/";

    public const string HelpText = """
        WheelBridge - make an Xbox-only racing wheel work in any PC game.

          --open          open the settings page in your browser once started
          --port <n>      port for the settings page (default 5885, localhost only)
          --config <path> use a different config file
          --simulate      use a fake wheel (sweeps its axes) instead of real hardware
          --dry-run       do not create any virtual device (preview only)
          --help          show this text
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

    public static void OpenBrowser(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Info("Could not open the browser: " + ex.Message); }
    }

    private sealed class NoopDisposable : IDisposable { public void Dispose() { } }
}
