using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using ModelContextProtocol.AspNetCore;
using NaSeqMen.Core.Devices;
using NaSeqMen.Core.Graph;
using NaSeqMen.Engine;
using NaSeqMen.Engine.Devices;
using NaSeqMen.Host;
using NaSeqMen.Nodes.Basic;
using NaSeqMen.Nodes.Controls;
using NaSeqMen.Nodes.Scripting;

var builder = WebApplication.CreateBuilder(args);

var jsonOptions = new JsonSerializerOptions
{
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
};

builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
});

var registry = new NodeRegistry();

// Built-in base modules
registry.RegisterPlugin(new BasicNodesPlugin(), source: "built-in");
registry.RegisterPlugin(new ControlsNodesPlugin(), source: "built-in");
registry.RegisterPlugin(new ScriptingNodesPlugin(), source: "built-in");

// Dynamically discovered external plugins from <AppDir>\plugins\ (plus %APPDATA%\NaSeqMen\plugins\ when installed)
var pluginsDir = Environment.GetEnvironmentVariable("NASEQMEN_PLUGINS_DIR")
    ?? Path.Combine(AppContext.BaseDirectory, "plugins");
PluginLoader.LoadFromDirectory(pluginsDir, registry);

var appDataDir = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
    "NaSeqMen");
var userPluginsDir = Path.Combine(appDataDir, "plugins");
if (Directory.Exists(userPluginsDir) &&
    !string.Equals(Path.GetFullPath(userPluginsDir), Path.GetFullPath(pluginsDir), StringComparison.OrdinalIgnoreCase))
{
    PluginLoader.LoadFromDirectory(userPluginsDir, registry);
}

var isPortable = File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.mode"));
var repoRootLocal = Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, "..", "..", "local"));
var workspacePath = Environment.GetEnvironmentVariable("NASEQMEN_WORKSPACE");
if (string.IsNullOrWhiteSpace(workspacePath))
{
    if (Directory.Exists(repoRootLocal))
    {
        workspacePath = Path.Combine(repoRootLocal, "workspace-v2.json");
    }
    else if (isPortable)
    {
        workspacePath = Path.Combine(AppContext.BaseDirectory, "workspace.json");
    }
    else
    {
        Directory.CreateDirectory(appDataDir);
        workspacePath = Path.Combine(appDataDir, "workspace.json");
    }
}

using var deviceMonitor = new WindowsDeviceChangeMonitor();
var store = new WorkspaceStore(workspacePath);
var engine = new FlowEngine(registry, deviceMonitor);
var devProjectsRoot = Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, ".."));
var hasDevSlnx = File.Exists(Path.Combine(devProjectsRoot, "NaSeqMen.slnx"));
var localization = new NodeLocalizationService(
    registry,
    AppContext.BaseDirectory,
    hasDevSlnx ? devProjectsRoot : null);

builder.Services.AddSingleton(registry);
builder.Services.AddSingleton<IDeviceChangeMonitor>(deviceMonitor);
builder.Services.AddSingleton(localization);
builder.Services.AddSingleton(store);
builder.Services.AddSingleton(engine);
builder.Services.AddMcpServer().WithHttpTransport(options => options.SessionMode = HttpServerSessionMode.Stateless)
    .WithTools<DiagnosticsTools>()
    .WithTools<NodeConfigTools>();

var port = Environment.GetEnvironmentVariable("NASEQMEN_PORT") ?? "17980";
var editorUrl = $"http://127.0.0.1:{port}";
builder.WebHost.UseUrls(editorUrl);

var app = builder.Build();

var initialWorkspace = await store.LoadOrCreateDefaultAsync();
await engine.DeployAsync(initialWorkspace);

var noTray = args.Any(a => string.Equals(a, "--no-tray", StringComparison.OrdinalIgnoreCase));
var noBrowser = noTray ||
    args.Any(a => string.Equals(a, "--no-browser", StringComparison.OrdinalIgnoreCase)) ||
    string.Equals(Environment.GetEnvironmentVariable("NASEQMEN_NO_BROWSER"), "1", StringComparison.OrdinalIgnoreCase);

TrayHost? tray = null;
if (!noTray)
{
    tray = new TrayHost(editorUrl, engine, () => app.Lifetime.StopApplication());
    tray.Start();
}

if (!noBrowser)
{
    app.Lifetime.ApplicationStarted.Register(() =>
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = editorUrl, UseShellExecute = true });
        }
        catch
        {
            // Ignore shell open errors
        }
    });
}

app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx =>
    {
        ctx.Context.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
        ctx.Context.Response.Headers.Pragma = "no-cache";
    },
});

app.MapMcp("/mcp").RequireHost("127.0.0.1", "localhost").AddEndpointFilter(async (context, next) =>
{
    var request = context.HttpContext.Request;
    if (request.Headers.TryGetValue("Origin", out var origin) &&
        !string.Equals(origin.ToString(), $"{request.Scheme}://{request.Host}", StringComparison.Ordinal))
        return Results.StatusCode(StatusCodes.Status403Forbidden);

    return await next(context);
});

// --- REST API ---

app.MapGet("/api/catalog", (string? lang, NodeLocalizationService loc) => Results.Ok(loc.GetLocalizedCatalog(lang)));

app.MapGet("/api/statuses", (string? lang, NodeLocalizationService loc) => Results.Ok(loc.GetLocalizedStatuses(lang)));

app.MapGet("/api/languages", (NodeLocalizationService loc) => Results.Ok(loc.GetAvailableLanguages()));

app.MapGet("/api/docs/{typeId}", (string typeId, string? lang, NodeLocalizationService loc) =>
{
    var doc = loc.GetNodeDocumentation(typeId, lang);
    return doc is null ? Results.NotFound(new { error = $"Unknown node type '{typeId}'." }) : Results.Ok(doc);
});

app.MapGet("/api/plugins", (NodeRegistry reg) => Results.Ok(new
{
    pluginsDirectory = pluginsDir,
    plugins = reg.GetLoadedPlugins(),
}));

app.MapPost("/api/plugins/{pluginId}/{action}", async (string pluginId, string action, HttpRequest req, NodeRegistry reg, CancellationToken ct) =>
{
    JsonElement? body = null;
    if (req.ContentLength is > 0)
    {
        try
        {
            body = await JsonSerializer.DeserializeAsync<JsonElement>(req.Body, cancellationToken: ct);
        }
        catch
        {
            // Ignore empty/malformed optional body
        }
    }

    var (found, result) = await reg.InvokePluginActionAsync(pluginId, action, body, ct);
    if (!found)
        return Results.NotFound(new { ok = false, error = $"Plugin '{pluginId}' not loaded" });

    return Results.Ok(result ?? new { ok = true });
});

app.MapGet("/api/workspace", (FlowEngine eng) => Results.Ok(eng.CurrentWorkspace));

app.MapGet("/api/state", (FlowEngine eng) => Results.Ok(new
{
    paused = eng.IsPaused,
    runningNodeIds = eng.GetRunningNodeIds(),
    widgets = eng.GetWidgetStates(),
    statuses = eng.GetNodeStatuses(),
}));

app.MapGet("/api/engine/status", (FlowEngine eng) => Results.Ok(new { paused = eng.IsPaused }));

app.MapPost("/api/engine/pause", async (FlowEngine eng, CancellationToken ct) =>
{
    await eng.PauseAsync(ct);
    return Results.Ok(new { paused = true });
});

app.MapPost("/api/engine/resume", async (FlowEngine eng, CancellationToken ct) =>
{
    await eng.ResumeAsync(ct);
    return Results.Ok(new { paused = false });
});

app.MapPost("/api/workspace/deploy", async (WorkspaceDocument doc, WorkspaceStore st, FlowEngine eng, CancellationToken ct) =>
{
    await st.SaveAsync(doc, ct);
    await eng.DeployAsync(doc, ct);
    return Results.Ok(new { ok = true, timestamp = DateTimeOffset.UtcNow });
});

app.MapPost("/api/workspace/reset", async (WorkspaceStore st, FlowEngine eng, CancellationToken ct) =>
{
    var starter = WorkspaceStore.CreateStarterWorkspace();
    await st.SaveAsync(starter, ct);
    await eng.DeployAsync(starter, ct);
    return Results.Ok(starter);
});

app.MapPost("/api/nodes/{nodeId}/trigger", async (string nodeId, TriggerRequest? body, FlowEngine eng, CancellationToken ct) =>
{
    var ok = await eng.TriggerNodeAsync(nodeId, body?.Payload, ct);
    return ok ? Results.Ok(new { ok = true }) : Results.NotFound(new { ok = false, error = "Node not running" });
});

app.MapGet("/overlay/{nodeId}", (string nodeId) =>
{
    var file = Path.Combine(app.Environment.WebRootPath ?? Path.Combine(AppContext.BaseDirectory, "wwwroot"), "overlay.html");
    return File.Exists(file) ? Results.File(file, "text/html; charset=utf-8") : Results.NotFound();
});

app.MapGet("/api/overlay/status", () =>
    Results.Ok(tray?.Overlay?.GetStatus() ?? new OverlayManagerStatus(false, null, true, true, [])));

app.MapPost("/api/overlay/open", (OverlayOpenRequest? body) =>
{
    if (tray?.Overlay is null)
        return Results.BadRequest(new { ok = false, error = "tray_disabled" });
    var st = tray.Overlay.Open(
        body?.NodeId,
        body?.WindowId,
        body?.View,
        body?.Layout,
        body?.TopMost,
        body?.AutoPopup,
        activate: true,
        skipReload: body?.SkipReload ?? false);
    return Results.Ok(st);
});

app.MapPost("/api/overlay/close", async (HttpRequest req, string? windowId, CancellationToken ct) =>
{
    if (tray?.Overlay is null)
        return Results.Ok(new OverlayManagerStatus(false, null, true, true, []));

    var targetWindowId = windowId;
    if (string.IsNullOrWhiteSpace(targetWindowId) && req.HasJsonContentType() && (req.ContentLength is null || req.ContentLength > 0))
    {
        try
        {
            var body = await JsonSerializer.DeserializeAsync<OverlayCloseRequest>(req.Body, cancellationToken: ct);
            targetWindowId = body?.WindowId;
        }
        catch
        {
            // Ignore empty/malformed optional body
        }
    }

    return Results.Ok(tray.Overlay.Close(targetWindowId));
});

app.MapGet("/api/ui/lang", () =>
    Results.Ok(new { lang = tray?.Overlay?.UiLang ?? "en" }));

app.MapPost("/api/ui/lang", (UiLangRequest body) =>
{
    tray?.Overlay?.SetUiLang(body.Lang);
    return Results.Ok(new { lang = tray?.Overlay?.UiLang ?? body.Lang });
});

app.MapPost("/api/nodes/{nodeId}/interact", async (string nodeId, InteractRequest body, FlowEngine eng, CancellationToken ct) =>
{
    var ok = await eng.InteractNodeAsync(nodeId, body.Action, body.Data, ct);
    return ok ? Results.Ok(new { ok = true }) : Results.NotFound(new { ok = false, error = "Node not running" });
});

app.MapPost("/api/nodes/{nodeId}/parameters", async (string nodeId, UpdateNodeParametersRequest body, FlowEngine eng, WorkspaceStore st, CancellationToken ct) =>
{
    var result = await eng.UpdateNodeParametersAsync(nodeId, body.Parameters, body.ResetToDefaults, ct);
    if (!result.Found)
        return Results.NotFound(new { ok = false, found = false, error = "Node not found" });

    await st.SaveAsync(eng.CurrentWorkspace, ct);
    return Results.Ok(new
    {
        ok = true,
        found = result.Found,
        running = result.Running,
        hotReloaded = result.HotReloaded,
        status = result.Status,
        widgetState = result.WidgetState,
    });
});

app.MapGet("/api/debug", (FlowEngine eng) => Results.Ok(eng.GetDebugHistory()));

app.MapDelete("/api/debug", (string? flowId, FlowEngine eng) =>
{
    eng.ClearDebugHistory(flowId);
    return Results.Ok(new { ok = true });
});

app.MapGet("/api/nodes/{nodeId}/port-values", async (string nodeId, HttpContext ctx, FlowEngine eng, CancellationToken ct) =>
{
    using var stream = eng.ObservePorts(nodeId);
    ctx.Response.Headers.ContentType = "text/event-stream";
    ctx.Response.Headers.CacheControl = "no-store";
    await ctx.Response.WriteAsync(": observing\n\n", ct);
    await ctx.Response.Body.FlushAsync(ct);

    await foreach (var sample in stream.Reader.ReadAllAsync(ct))
    {
        await ctx.Response.Body.WriteAsync("data: "u8.ToArray(), ct);
        await ctx.Response.Body.WriteAsync(PortValueJson.Serialize(sample), ct);
        await ctx.Response.Body.WriteAsync("\n\n"u8.ToArray(), ct);
        await ctx.Response.Body.FlushAsync(ct);
    }
});

// --- Server-Sent Events stream for live wire activity, widgets, debug entries & status ---

app.MapGet("/api/events", async (HttpContext ctx, FlowEngine eng, CancellationToken ct) =>
{
    ctx.Response.Headers.ContentType = "text/event-stream";
    ctx.Response.Headers.CacheControl = "no-cache";
    ctx.Response.Headers.Connection = "keep-alive";

    var (subId, reader) = eng.Subscribe();
    try
    {
        var initJson = JsonSerializer.Serialize(new { kind = "engine.state", data = new { paused = eng.IsPaused, runningNodeIds = eng.GetRunningNodeIds() } }, jsonOptions);
        await ctx.Response.WriteAsync($"data: {initJson}\n\n", ct);
        await ctx.Response.Body.FlushAsync(ct);

        await foreach (var evt in reader.ReadAllAsync(ct))
        {
            var json = JsonSerializer.Serialize(evt, jsonOptions);
            await ctx.Response.WriteAsync($"data: {json}\n\n", ct);
            await ctx.Response.Body.FlushAsync(ct);
        }
    }
    catch (OperationCanceledException)
    {
        // Client disconnected
    }
    finally
    {
        eng.Unsubscribe(subId);
    }
});

app.Lifetime.ApplicationStopping.Register(() =>
{
    tray?.Dispose();
    engine.DisposeAsync().AsTask().GetAwaiter().GetResult();
});

await app.RunAsync();

public sealed record TriggerRequest(object? Payload);
public sealed record InteractRequest(string Action, JsonElement? Data = null);
public sealed record UpdateNodeParametersRequest(Dictionary<string, JsonElement?>? Parameters = null, bool ResetToDefaults = false);
public sealed record OverlayOpenRequest(
    string? NodeId = null,
    string? WindowId = null,
    string? View = null,
    string? Layout = null,
    bool? TopMost = null,
    bool? AutoPopup = null,
    bool SkipReload = false);
public sealed record OverlayCloseRequest(string? WindowId = null);
public sealed record UiLangRequest(string Lang);
