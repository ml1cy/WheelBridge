using System.Diagnostics;
using System.Text.Json;

namespace WheelBridge.Core;

public sealed class EngineStatus
{
    public bool Running { get; set; }
    public bool Enabled { get; set; }
    public bool WheelConnected { get; set; }
    public DeviceInfo? Device { get; set; }
    public BackendKind Backend { get; set; }
    public bool BackendOk { get; set; }
    public string BackendMessage { get; set; } = "";
    public double LoopHz { get; set; }
    public WheelState Raw { get; set; }
    public OutputState Out { get; set; }
    public string ConfigPath { get; set; } = "";
    public string SaveError { get; set; } = "";
}

/// <summary>
/// Polls the wheel, calibrates/maps it and pushes the result to a virtual device.
/// Runs on its own thread. Config changes are applied live.
/// </summary>
public sealed class BridgeEngine : IDisposable
{
    private readonly IWheelSource _source;
    private readonly BackendFactory _factory;
    private readonly ConfigStore? _store;
    private readonly object _gate = new();

    private BridgeConfig _config;
    private Mapper _mapper;
    private Thread? _thread;
    private volatile bool _stop;

    // Telemetry, guarded by _gate.
    private WheelState _raw;
    private OutputState _out;
    private bool _connected;
    private bool _backendOk;
    private string _backendMessage = "Starting…";
    private BackendKind _backendKind;
    private double _hz;
    private string _saveError = "";

    /// <summary>How long to wait before retrying a backend that failed to open.</summary>
    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(2);

    public BridgeEngine(IWheelSource source, BackendFactory factory, ConfigStore? store, BridgeConfig initial)
    {
        _source = source;
        _factory = factory;
        _store = store;
        _config = initial.Clone();
        _mapper = new Mapper(_config);
    }

    public BridgeConfig GetConfig()
    {
        lock (_gate) return _config.Clone();
    }

    /// <summary>Validates, applies and (if a store is set) saves a new config. Returns the config actually in effect.</summary>
    public BridgeConfig ApplyConfig(BridgeConfig incoming)
    {
        var clean = incoming.Clone();
        lock (_gate)
        {
            _config = clean;
            _mapper = new Mapper(clean);
        }
        Persist(clean);
        return clean.Clone();
    }

    public BridgeConfig ResetConfig() => ApplyConfig(BridgeConfig.CreateDefault());

    private void Persist(BridgeConfig cfg)
    {
        if (_store == null) return;
        try
        {
            _store.Save(cfg);
            lock (_gate) _saveError = "";
        }
        catch (Exception ex)
        {
            lock (_gate) _saveError = ex.Message;
        }
    }

    public EngineStatus GetStatus()
    {
        var device = _source.Device;
        lock (_gate)
        {
            return new EngineStatus
            {
                Running = _thread is { IsAlive: true },
                Enabled = _config.Enabled,
                WheelConnected = _connected,
                Device = device,
                Backend = _backendKind,
                BackendOk = _backendOk,
                BackendMessage = _backendMessage,
                LoopHz = _hz,
                Raw = _raw,
                Out = _out,
                ConfigPath = _store?.Path ?? "",
                SaveError = _saveError,
            };
        }
    }

    public void Start()
    {
        if (_thread != null) return;
        _stop = false;
        _thread = new Thread(Loop) { Name = "WheelBridge.Engine", IsBackground = true, Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    public void Dispose()
    {
        _stop = true;
        _thread?.Join(2000);
        _thread = null;
    }

    private void SetBackendStatus(BackendKind kind, bool ok, string message)
    {
        lock (_gate)
        {
            _backendKind = kind;
            _backendOk = ok;
            _backendMessage = message;
        }
    }

    private void Loop()
    {
        var clock = Stopwatch.StartNew();
        IOutputBackend? backend = null;
        BackendKind curKind = BackendKind.Off;
        int curDevice = 0;
        TimeSpan nextRetry = TimeSpan.Zero;
        OutputState last = default;
        bool haveLast = false;

        long frames = 0;
        TimeSpan rateStart = clock.Elapsed;
        TimeSpan nextTick = clock.Elapsed;

        void CloseBackend()
        {
            if (backend == null) return;
            try { backend.Send(default); } catch { /* device may already be gone */ }
            try { backend.Dispose(); } catch { }
            backend = null;
            haveLast = false;
        }

        while (!_stop)
        {
            BridgeConfig cfg;
            Mapper mapper;
            lock (_gate) { cfg = _config; mapper = _mapper; }

            var desired = cfg.Enabled ? cfg.Backend : BackendKind.Off;

            // (Re)build the backend when the choice changed.
            if (backend != null && (curKind != desired || curDevice != cfg.VJoyDevice))
                CloseBackend();

            if (backend == null)
            {
                if (desired == BackendKind.Off)
                {
                    SetBackendStatus(BackendKind.Off, false, cfg.Enabled ? "Output is set to Off." : "Bridge is disabled.");
                }
                else if (clock.Elapsed >= nextRetry)
                {
                    try
                    {
                        backend = _factory(desired, cfg);
                        curKind = desired;
                        curDevice = cfg.VJoyDevice;
                        haveLast = false;
                        SetBackendStatus(desired, true, backend.Description);
                    }
                    catch (Exception ex)
                    {
                        backend = null;
                        nextRetry = clock.Elapsed + RetryDelay;
                        SetBackendStatus(desired, false, ex.Message);
                    }
                }
            }

            bool connected = _source.TryRead(out var raw);
            var output = connected ? mapper.Map(raw) : default;

            if (backend != null && (!haveLast || output != last))
            {
                try
                {
                    backend.Send(output);
                    last = output;
                    haveLast = true;
                }
                catch (Exception ex)
                {
                    CloseBackend();
                    nextRetry = clock.Elapsed + RetryDelay;
                    SetBackendStatus(desired, false, "Lost the virtual device: " + ex.Message);
                }
            }

            lock (_gate)
            {
                _connected = connected;
                _raw = connected ? raw : default;
                _out = output;
            }

            frames++;
            var now = clock.Elapsed;
            if (now - rateStart >= TimeSpan.FromSeconds(1))
            {
                double hz = frames / (now - rateStart).TotalSeconds;
                lock (_gate) _hz = hz;
                frames = 0;
                rateStart = now;
            }

            // Pace the loop. Sleep(1) for the bulk of the wait, then yield for the last stretch.
            nextTick += TimeSpan.FromSeconds(1.0 / Math.Max(30, cfg.PollHz));
            if (nextTick < clock.Elapsed - TimeSpan.FromMilliseconds(50)) nextTick = clock.Elapsed; // fell behind; do not burst
            while (!_stop)
            {
                var remaining = nextTick - clock.Elapsed;
                if (remaining <= TimeSpan.Zero) break;
                if (remaining > TimeSpan.FromMilliseconds(1.5)) Thread.Sleep(1);
                else Thread.Yield();
            }
        }

        CloseBackend();
        SetBackendStatus(BackendKind.Off, false, "Stopped.");
    }
}
