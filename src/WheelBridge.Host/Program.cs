using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using WheelBridge.Core;
using WheelBridge.Host;

var opts = Options.Parse(args);
if (opts.Help)
{
    Platform.AttachParentConsole();
    Console.WriteLine(Options.HelpText);
    return 0;
}

if (opts.Probe) return RunProbe(opts);
if (opts.Devices) return RunDevices(opts);

Log.Init();
Log.Info($"WheelBridge starting (simulate={opts.Simulate}, dry-run={opts.DryRun}, port={opts.Port})");

// Only one engine per user session: two would fight over the same virtual device.
using var singleInstance = Platform.TryAcquireSingleInstance();
if (singleInstance == null)
{
    Log.Info("Another WheelBridge is already running; exiting.");
    if (opts.Open) Platform.OpenBrowser(opts.Url);
    return 0;
}

using var timer = Platform.BeginHighResolutionTimer();

var store = new ConfigStore(opts.ConfigPath ?? ConfigStore.DefaultPath);
var config = store.Load();
using var source = Platform.CreateSource(opts.Simulate);
using var engine = new BridgeEngine(source, Platform.CreateBackendFactory(opts.DryRun), store, config);
engine.Start();

var builder = WebApplication.CreateSlimBuilder();
builder.Logging.ClearProviders();
builder.WebHost.UseUrls(opts.Url);
var app = builder.Build();

var allowedHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
{
    $"127.0.0.1:{opts.Port}", $"localhost:{opts.Port}",
};

// This server controls input devices, so refuse anything that is not our own page talking to us:
// wrong Host header (DNS rebinding), foreign Origin, or a state-changing request without our header.
app.Use(async (ctx, next) =>
{
    var req = ctx.Request;
    if (!allowedHosts.Contains(req.Host.Value ?? ""))
    {
        ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }
    if (req.Headers.TryGetValue("Origin", out var origin) && origin.Count > 0)
    {
        // "null" (sandboxed frames) or anything unparsable is rejected too.
        if (!Uri.TryCreate(origin.ToString(), UriKind.Absolute, out var originUri) || !allowedHosts.Contains(originUri.Authority))
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
    }
    if (!HttpMethods.IsGet(req.Method) && req.Headers["X-WheelBridge"] != "1")
    {
        ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }
    await next();
});

static async Task WriteJson(HttpContext ctx, object value, int status = 200)
{
    ctx.Response.StatusCode = status;
    ctx.Response.ContentType = "application/json; charset=utf-8";
    ctx.Response.Headers.CacheControl = "no-store";
    await ctx.Response.WriteAsync(JsonSerializer.Serialize(value, Json.Options));
}

string? indexHtml = null;
app.MapGet("/", async ctx =>
{
    indexHtml ??= LoadEmbedded("index.html");
    ctx.Response.ContentType = "text/html; charset=utf-8";
    ctx.Response.Headers.CacheControl = "no-store";
    await ctx.Response.WriteAsync(indexHtml);
});

app.MapGet("/api/status", ctx => WriteJson(ctx, engine.GetStatus()));
app.MapGet("/api/config", ctx => WriteJson(ctx, engine.GetConfig()));

app.MapPut("/api/config", async ctx =>
{
    BridgeConfig? incoming;
    try { incoming = await JsonSerializer.DeserializeAsync<BridgeConfig>(ctx.Request.Body, Json.Options); }
    catch (JsonException ex) { await WriteJson(ctx, new { error = ex.Message }, 400); return; }
    if (incoming == null) { await WriteJson(ctx, new { error = "Empty body" }, 400); return; }
    await WriteJson(ctx, engine.ApplyConfig(incoming));
});

app.MapPost("/api/config/reset", ctx => WriteJson(ctx, engine.ResetConfig()));

// Server-sent events: live status for the page, about 30 times a second.
app.MapGet("/api/stream", async ctx =>
{
    ctx.Response.Headers.ContentType = "text/event-stream";
    ctx.Response.Headers.CacheControl = "no-store";
    ctx.Response.Headers.Connection = "keep-alive";
    var ct = ctx.RequestAborted;
    try
    {
        while (!ct.IsCancellationRequested)
        {
            var json = JsonSerializer.Serialize(engine.GetStatus(), Json.Options);
            await ctx.Response.WriteAsync($"data: {json}\n\n", ct);
            await ctx.Response.Body.FlushAsync(ct);
            await Task.Delay(33, ct);
        }
    }
    catch (OperationCanceledException) { /* page closed */ }
});

app.Lifetime.ApplicationStarted.Register(() =>
{
    Log.Info($"Open {opts.Url} to configure the wheel.");
    if (opts.Open) Platform.OpenBrowser(opts.Url);
});

try
{
    app.Run();
}
catch (Exception ex)
{
    Log.Info("Fatal: " + ex);
    return 1;
}
return 0;

// Milestone 0 hardware probe: no web server, no virtual device, no single-instance lock (reading the wheel
// alongside a running WheelBridge is fine), so it can run while a game and the bridge are both up.
static int RunProbe(Options opts)
{
    if (opts.ProbeOut == null) Platform.AttachParentConsole();
    TextWriter output;
    try
    {
        output = opts.ProbeOut == null
            ? Console.Out
            // Let other programs read the file while the probe is still writing it (Windows locks it otherwise).
            : new StreamWriter(new FileStream(opts.ProbeOut, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) { AutoFlush = true };
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine("Cannot write " + opts.ProbeOut + ": " + ex.Message);
        return 2;
    }

    using var timer = Platform.BeginHighResolutionTimer();
    using var source = Platform.CreateSource(opts.Simulate);
    var probe = new Probe(source, output)
    {
        Hz = opts.ProbeHz,
        Duration = TimeSpan.FromSeconds(opts.ProbeSeconds),
    };
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; probe.Stop(); };
    try
    {
        probe.Run();
    }
    finally
    {
        if (!ReferenceEquals(output, Console.Out)) output.Dispose();
    }
    return 0;
}

// Diagnostic for "wheel not detected": what does Windows.Gaming.Input see, under every controller type?
static int RunDevices(Options opts)
{
    if (opts.ProbeOut == null) Platform.AttachParentConsole();
    using var output = opts.ProbeOut == null
        ? null
        : new StreamWriter(new FileStream(opts.ProbeOut, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) { AutoFlush = true };
    var w = output ?? Console.Out;
#if WB_WINDOWS
    DeviceList.Run(w, waitMs: 3000);
#else
    w.WriteLine("{\"type\":\"error\",\"message\":\"--devices needs Windows\"}");
#endif
    return 0;
}

static string LoadEmbedded(string name)
{
    using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
                  ?? throw new InvalidOperationException("Missing embedded resource " + name);
    using var r = new StreamReader(s);
    return r.ReadToEnd();
}
