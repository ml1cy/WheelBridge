using System.Diagnostics;
using System.Text.Json;

namespace WheelBridge.Core;

public sealed class EngineStatus
{
    public bool Running { get; set; }
    public bool Enabled { get; set; }
    public bool WheelConnected { get; set; }
    /// <summary>The wheel is present but has not reported yet (move any control).</summary>
    public bool WaitingForInput { get; set; }
    public DeviceInfo? Device { get; set; }
    public BackendKind Backend { get; set; }
    public bool BackendOk { get; set; }
    public string BackendMessage { get; set; } = "";
    public double LoopHz { get; set; }
    public WheelState Raw { get; set; }
    public OutputState Out { get; set; }
    public string ConfigPath { get; set; } = "";
    public string SaveError { get; set; } = "";
    /// <summary>"service" (LocalSystem Windows service) or "user" (started by the person).</summary>
    public string HostMode { get; set; } = "user";
    /// <summary>"VVVV:PPPP" of the wheel in use (the calibration key), or "".</summary>
    public string WheelKey { get; set; } = "";
    /// <summary>A saved calibration is being applied to this wheel.</summary>
    public bool Calibrated { get; set; }
    /// <summary>Lock-to-lock rotation WheelBridge knows for this wheel model, or 0.</summary>
    public int KnownRotationDegrees { get; set; }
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
    private bool _waiting;
    private bool _backendOk;
    private string _backendMessage = "Starting…";
    private BackendKind _backendKind;
    private double _hz;
    private string _saveError = "";

    /// <summary>Shown in the status: how the host runs ("service" or "user").</summary>
    public string HostMode { get; init; } = "user";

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
            _mapper = new Mapper(clean, _mapper.WheelKey);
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
            var key = _connected ? _mapper.WheelKey : "";
            return new EngineStatus
            {
                Running = _thread is { IsAlive: true },
                Enabled = _config.Enabled,
                WheelConnected = _connected,
                WaitingForInput = _waiting,
                Device = device,
                Backend = _backendKind,
                BackendOk = _backendOk,
                BackendMessage = _backendMessage,
                LoopHz = _hz,
                Raw = _raw,
                Out = _out,
                ConfigPath = _store?.Path ?? "",
                SaveError = _saveError,
                HostMode = HostMode,
                WheelKey = key,
                Calibrated = _config.CalibrationFor(key) != null,
                KnownRotationDegrees = KnownWheels.Rotation(key),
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
        var pacer = new LoopPacer(clock);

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

            // Each wheel model has its own calibration: rebuild the mapper when a different wheel appears.
            if (connected)
            {
                var key = BridgeConfig.WheelKey(_source.Device);
                if (key != mapper.WheelKey)
                {
                    lock (_gate)
                    {
                        if (_mapper.WheelKey != key) _mapper = new Mapper(_config, key);
                        mapper = _mapper;
                    }
                }
            }
            // Neutral (default) when unplugged or when the wheel has not reported yet: mapping its placeholder zeros
            // would apply trim and pedal inversion to input that does not exist.
            bool waiting = connected && raw.Waiting;
            var output = connected && !waiting ? mapper.Map(raw) : default;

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
                _waiting = waiting;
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

            pacer.Wait(cfg.PollHz, () => _stop);
        }

        CloseBackend();
        SetBackendStatus(BackendKind.Off, false, "Stopped.");
    }
}
