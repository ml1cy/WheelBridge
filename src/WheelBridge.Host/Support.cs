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
    public bool Service { get; private set; }
    public bool Install { get; private set; }
    public bool Uninstall { get; private set; }
    /// <summary>No message boxes and no browser (for scripts and CI).</summary>
    public bool Quiet { get; private set; }
    public string Url => $"http://127.0.0.1:{Port}/";

    /// <summary>Where settings and the log live: per machine for the service, per user otherwise.</summary>
    public string DataDir => Service || Install || Uninstall
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "WheelBridge")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WheelBridge");

    public const string HelpText = """
        WheelBridge - make an Xbox-only racing wheel work in any PC game.

          --open          open the settings page in your browser once started
          --port <n>      port for the settings page (default 5885, localhost only)
          --config <path> use a different config file
          --simulate      use a fake wheel (sweeps its axes) instead of real hardware
          --dry-run       do not create any virtual device (preview only)
          --help          show this text

        Windows service (needed for wheels that only the SYSTEM account can see, like the 458 Spider on
        Windows 11; asks for admin rights):
          --install       copy WheelBridge to Program Files, run it as a service that starts with Windows,
                          and open the settings page. Run it again to update to a newer exe.
          --uninstall     stop and remove the service (settings in %ProgramData%\WheelBridge are kept)
          --quiet         with --install / --uninstall: no message boxes, no browser
          --service       (used by the service itself; not for running by hand)

        Started without options while the service is running, it just opens the settings page.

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
                case "--service": o.Service = true; break;
                case "--install": o.Install = true; break;
                case "--uninstall": o.Uninstall = true; break;
                case "--quiet": o.Quiet = true; break;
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

    public static string? FilePath => _path;

    public static void Init(string dir)
    {
        try
        {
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

    /// <summary>
    /// One engine per machine: the service (session 0) and a per-user copy must not both drive the virtual device,
    /// so the lock is Global. A mutex the service created may be unopenable for a normal user; that also means
    /// "already running".
    /// </summary>
    public static IDisposable? TryAcquireSingleInstance()
    {
        if (!OperatingSystem.IsWindows()) return new NoopDisposable();
        try
        {
            var m = new Mutex(initiallyOwned: true, name: @"Global\WheelBridge.Host", out bool created);
            if (created) return m;
            m.Dispose();
            return null;
        }
        catch (UnauthorizedAccessException) { return null; }
    }

    /// <summary>True when a WheelBridge (usually the service) already answers on this URL.</summary>
    public static bool InstanceAnswers(string baseUrl, int timeoutMs = 1500)
    {
        try
        {
            using var http = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromMilliseconds(timeoutMs) };
            var body = http.GetStringAsync(baseUrl + "api/status").GetAwaiter().GetResult();
            return body.Contains("\"backendMessage\"", StringComparison.Ordinal);
        }
        catch { return false; }
    }

    /// <summary>Shows a message to the person: console if there is one, a message box otherwise. Always logged.</summary>
    public static void Tell(string message, bool error, bool quiet)
    {
        Log.Info(message);
#if WB_WINDOWS
        if (quiet || Console.IsOutputRedirected) return;
        try { MessageBoxW(IntPtr.Zero, message, "WheelBridge", error ? 0x10u : 0x40u); } catch { }
#endif
    }

#if WB_WINDOWS
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);
#endif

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
