using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using NaSeqMen.Core.Graph;
using NaSeqMen.Engine;

namespace NaSeqMen.Host;

internal sealed record OverlayWindowStatus(
    string WindowId,
    bool Open,
    string NodeId,
    string View,
    string Layout,
    bool TopMost,
    bool AutoPopup,
    string Title);

internal sealed record OverlayManagerStatus(
    bool Open,
    string? NodeId,
    bool TopMost,
    bool AutoPopup,
    IReadOnlyList<OverlayWindowStatus> Windows);

internal sealed record OverlayTrayTarget(
    string WindowId,
    string NodeId,
    string Title,
    bool IsOpen);

internal sealed class OverlayWindowManager : IDisposable
{
    private sealed record OverlayWindowSettings(
        string WindowId,
        string NodeId,
        string View = "",
        string Layout = "",
        bool TopMost = true,
        bool AutoPopup = true,
        int Left = -1,
        int Top = -1,
        int Width = 640,
        int Height = 380,
        int Dpi = 0);

    private sealed record OverlayStoreFile(
        int Version = 2,
        string? LastWindowId = null,
        string? UiLang = null,
        Dictionary<string, OverlayWindowSettings>? Windows = null);

    private sealed class OverlayWindowInstance
    {
        public required string WindowId { get; init; }
        public required OverlayWindowSettings Settings { get; set; }
        public OverlayForm? Form { get; set; }
        public WebView2? WebView { get; set; }
        public bool WebViewReady { get; set; }
        public string? LoadedUrl { get; set; }
        public int LastPendingCount;
        public long LastOpenRequestSeq;
    }

    private readonly string _editorUrl;
    private readonly FlowEngine _engine;
    private readonly SynchronizationContext _uiSync;
    private readonly string _settingsPath;
    private readonly string _webViewDataDir;
    private readonly object _stateLock = new();
    private readonly CancellationTokenSource _watchCts = new();
    private readonly Dictionary<string, OverlayWindowInstance> _windows = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _lastOpenRequestByNode = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _lastPendingByNode = new(StringComparer.Ordinal);

    private string? _lastWindowId;
    private string _uiLang = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("ru", StringComparison.OrdinalIgnoreCase) ? "ru" : "en";
    private Task<CoreWebView2Environment>? _envTask;
    private Task? _watchTask;

    public OverlayWindowManager(string editorUrl, FlowEngine engine, SynchronizationContext uiSync)
    {
        _editorUrl = editorUrl.TrimEnd('/');
        _engine = engine;
        _uiSync = uiSync;
        var appData = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NaSeqMen");
        _settingsPath = Path.Combine(appData, "overlay-window.json");
        _webViewDataDir = Path.Combine(appData, "WebView2");

        LoadSettings();
        _watchTask = Task.Run(() => WatchEngineEventsAsync(_watchCts.Token));
    }

    public string UiLang
    {
        get { lock (_stateLock) return _uiLang; }
    }

    public void SetUiLang(string? lang)
    {
        var normalized = string.Equals((lang ?? "").Trim(), "ru", StringComparison.OrdinalIgnoreCase) ? "ru" : "en";
        lock (_stateLock)
        {
            if (_uiLang == normalized) return;
            _uiLang = normalized;
        }
        SaveSettings();
    }

    public string? DefaultNodeId
    {
        get
        {
            lock (_stateLock)
            {
                if (!string.IsNullOrWhiteSpace(_lastWindowId) && _windows.TryGetValue(_lastWindowId, out var inst))
                    return inst.Settings.NodeId;
            }
            return FindDefaultOverlayNodeId();
        }
    }

    public OverlayManagerStatus GetStatus()
    {
        OverlayManagerStatus status;
        lock (_stateLock)
        {
            var list = new List<OverlayWindowStatus>(_windows.Count);
            foreach (var inst in _windows.Values)
            {
                var isOpen = inst.Form is { IsDisposed: false, Visible: true };
                var title = ResolveNodeTitle(inst.Settings.NodeId) ?? inst.Settings.NodeId;
                list.Add(new OverlayWindowStatus(
                    inst.WindowId,
                    isOpen,
                    inst.Settings.NodeId,
                    inst.Settings.View,
                    inst.Settings.Layout,
                    inst.Settings.TopMost,
                    inst.Settings.AutoPopup,
                    title));
            }

            var primary = list.FirstOrDefault(w => w.Open)
                ?? (!string.IsNullOrWhiteSpace(_lastWindowId) ? list.FirstOrDefault(w => w.WindowId == _lastWindowId) : null)
                ?? list.FirstOrDefault();

            status = new OverlayManagerStatus(
                list.Any(w => w.Open),
                primary?.NodeId ?? FindDefaultOverlayNodeId(),
                primary?.TopMost ?? true,
                primary?.AutoPopup ?? true,
                list);
        }
        return status;
    }

    public IReadOnlyList<OverlayTrayTarget> ListTrayTargets()
    {
        var items = new List<OverlayTrayTarget>();
        var seenWindowIds = new HashSet<string>(StringComparer.Ordinal);

        lock (_stateLock)
        {
            foreach (var flow in _engine.CurrentWorkspace.Flows)
            {
                foreach (var node in flow.Nodes)
                {
                    if (!node.Enabled || (node.TypeId != "controls.overlay-panel" && node.TypeId != "desktop.chat-panel"))
                        continue;

                    var wid = node.Id;
                    var isOpen = _windows.TryGetValue(wid, out var inst) && inst.Form is { IsDisposed: false, Visible: true };
                    var title = string.IsNullOrWhiteSpace(node.Title) ? node.Id : node.Title;
                    items.Add(new OverlayTrayTarget(wid, node.Id, title, isOpen));
                    seenWindowIds.Add(wid);
                }
            }

            foreach (var inst in _windows.Values)
            {
                if (!seenWindowIds.Add(inst.WindowId))
                    continue;
                var isOpen = inst.Form is { IsDisposed: false, Visible: true };
                var baseTitle = ResolveNodeTitle(inst.Settings.NodeId) ?? inst.Settings.NodeId;
                var suffix = string.IsNullOrWhiteSpace(inst.Settings.View) ? "" : $" ({inst.Settings.View})";
                items.Add(new OverlayTrayTarget(inst.WindowId, inst.Settings.NodeId, baseTitle + suffix, isOpen));
            }
        }

        return items;
    }

    public OverlayManagerStatus ToggleWindow(string windowId, string? nodeId = null, bool activate = true)
    {
        bool shouldClose;
        string? resolvedNodeId;
        lock (_stateLock)
        {
            shouldClose = _windows.TryGetValue(windowId, out var inst) && inst.Form is { IsDisposed: false, Visible: true };
            resolvedNodeId = nodeId ?? inst?.Settings.NodeId;
        }
        return shouldClose
            ? Close(windowId)
            : Open(resolvedNodeId, windowId, activate: activate);
    }

    public OverlayManagerStatus Open(
        string? nodeId = null,
        string? windowId = null,
        string? view = null,
        string? layout = null,
        bool? topMost = null,
        bool? autoPopup = null,
        bool activate = true,
        bool skipReload = false)
    {
        var fallbackNodeId = DefaultNodeId;
        var resolvedNodeId = string.IsNullOrWhiteSpace(nodeId) ? fallbackNodeId : nodeId.Trim();
        if (string.IsNullOrWhiteSpace(resolvedNodeId))
            return GetStatus();

        var resolvedWindowId = string.IsNullOrWhiteSpace(windowId) ? resolvedNodeId : windowId.Trim();

        OverlayWindowSettings updatedSettings;
        lock (_stateLock)
        {
            var nodeConfig = FindNodeConfig(resolvedNodeId);
            if (!_windows.TryGetValue(resolvedWindowId, out var inst))
            {
                var defaultTopMost = GetBoolParam(nodeConfig, "topMost", true);
                var defaultAutoPopup = GetBoolParam(nodeConfig, "autoPopup", nodeConfig?.TypeId == "desktop.chat-panel");
                var defaultView = NormalizeView(view ?? GetStringParam(nodeConfig, "view") ?? "");
                var defaultLayout = NormalizeLayout(layout ?? GetStringParam(nodeConfig, "layout") ?? "");

                inst = new OverlayWindowInstance
                {
                    WindowId = resolvedWindowId,
                    Settings = new OverlayWindowSettings(
                        resolvedWindowId,
                        resolvedNodeId,
                        defaultView,
                        defaultLayout,
                        topMost ?? defaultTopMost,
                        autoPopup ?? defaultAutoPopup),
                };
                _windows[resolvedWindowId] = inst;
            }
            else
            {
                var s = inst.Settings;
                inst.Settings = s with
                {
                    NodeId = resolvedNodeId,
                    View = view is not null ? NormalizeView(view) : s.View,
                    Layout = layout is not null ? NormalizeLayout(layout) : s.Layout,
                    TopMost = topMost ?? s.TopMost,
                    AutoPopup = autoPopup ?? s.AutoPopup,
                };
            }

            updatedSettings = inst.Settings;
            _lastWindowId = resolvedWindowId;
        }

        SaveSettings();
        _uiSync.Post(_ => ShowOnUiThread(resolvedWindowId, updatedSettings, activate, skipReload), null);

        var status = BuildProjectedOpenStatus(resolvedWindowId);
        _engine.PublishHostEvent("overlay.status", status);
        return status;
    }

    public OverlayManagerStatus Close(string? windowId = null)
    {
        var targetId = string.IsNullOrWhiteSpace(windowId) ? null : windowId.Trim();

        _uiSync.Post(_ =>
        {
            List<OverlayWindowInstance> toHide = [];
            lock (_stateLock)
            {
                if (targetId is not null)
                {
                    if (_windows.TryGetValue(targetId, out var inst) && inst.Form is { IsDisposed: false, Visible: true })
                        toHide.Add(inst);
                }
                else
                {
                    foreach (var inst in _windows.Values)
                    {
                        if (inst.Form is { IsDisposed: false, Visible: true })
                            toHide.Add(inst);
                    }
                }
            }

            foreach (var inst in toHide)
            {
                if (inst.Form is not null)
                {
                    SaveBoundsIfReady(inst, inst.Form);
                    inst.Form.Hide();
                }
            }
        }, null);

        OverlayManagerStatus status;
        lock (_stateLock)
        {
            var baseStatus = GetStatus();
            var updatedList = baseStatus.Windows
                .Select(w => targetId is null || w.WindowId == targetId ? w with { Open = false } : w)
                .ToList();
            status = baseStatus with
            {
                Open = updatedList.Any(w => w.Open),
                Windows = updatedList,
            };
        }

        _engine.PublishHostEvent("overlay.status", status);
        return status;
    }

    private OverlayManagerStatus BuildProjectedOpenStatus(string openedWindowId)
    {
        var baseStatus = GetStatus();
        var updatedList = baseStatus.Windows
            .Select(w => w.WindowId == openedWindowId ? w with { Open = true } : w)
            .ToList();
        var opened = updatedList.FirstOrDefault(w => w.WindowId == openedWindowId);
        return baseStatus with
        {
            Open = updatedList.Any(w => w.Open),
            NodeId = opened?.NodeId ?? baseStatus.NodeId,
            TopMost = opened?.TopMost ?? baseStatus.TopMost,
            AutoPopup = opened?.AutoPopup ?? baseStatus.AutoPopup,
            Windows = updatedList,
        };
    }

    private string? FindDefaultOverlayNodeId()
    {
        foreach (var flow in _engine.CurrentWorkspace.Flows)
        {
            var panel = flow.Nodes.FirstOrDefault(n => n.Enabled && n.TypeId == "desktop.chat-panel");
            if (panel is not null)
                return panel.Id;
        }
        foreach (var flow in _engine.CurrentWorkspace.Flows)
        {
            var overlay = flow.Nodes.FirstOrDefault(n => n.Enabled && n.TypeId == "controls.overlay-panel");
            if (overlay is not null)
                return overlay.Id;
        }
        return null;
    }

    private NodeInstance? FindNodeConfig(string nodeId)
    {
        foreach (var flow in _engine.CurrentWorkspace.Flows)
        {
            var found = flow.Nodes.FirstOrDefault(n => n.Id == nodeId);
            if (found is not null)
                return found;
        }
        return null;
    }

    private string? ResolveNodeTitle(string nodeId)
    {
        var node = FindNodeConfig(nodeId);
        return string.IsNullOrWhiteSpace(node?.Title) ? null : node.Title;
    }

    private static string NormalizeView(string? view)
    {
        var v = (view ?? "").Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(v) || v == "auto")
            return "";
        var clean = new string(v.Where(c => char.IsLetterOrDigit(c) || c == '-' || c == '_').Take(48).ToArray());
        return clean;
    }

    private static string NormalizeLayout(string? layout)
    {
        var l = (layout ?? "").Trim().ToLowerInvariant();
        return l is "column" or "row" or "grid" ? l : "";
    }

    private static bool GetBoolParam(NodeInstance? node, string key, bool fallback)
    {
        if (node?.Parameters is null || !node.Parameters.TryGetValue(key, out var je))
            return fallback;
        if (je.ValueKind == JsonValueKind.True) return true;
        if (je.ValueKind == JsonValueKind.False) return false;
        if (je.ValueKind == JsonValueKind.String && bool.TryParse(je.GetString(), out var b)) return b;
        return fallback;
    }

    private static string? GetStringParam(NodeInstance? node, string key)
    {
        if (node?.Parameters is null || !node.Parameters.TryGetValue(key, out var je))
            return null;
        return je.ValueKind == JsonValueKind.String ? je.GetString() : je.ToString();
    }

    private string BuildTargetUrl(OverlayWindowSettings settings)
    {
        var lang = UiLang;
        var query = new List<string>
        {
            $"windowId={Uri.EscapeDataString(settings.WindowId)}",
            $"lang={Uri.EscapeDataString(lang)}",
        };
        if (!string.IsNullOrWhiteSpace(settings.View))
            query.Add($"view={Uri.EscapeDataString(settings.View)}");
        if (!string.IsNullOrWhiteSpace(settings.Layout))
            query.Add($"layout={Uri.EscapeDataString(settings.Layout)}");
        return $"{_editorUrl}/overlay/{Uri.EscapeDataString(settings.NodeId)}?{string.Join("&", query)}";
    }

    private void ShowOnUiThread(string windowId, OverlayWindowSettings settings, bool activate, bool skipReload)
    {
        OverlayWindowInstance? inst;
        int cascadeIndex;
        lock (_stateLock)
        {
            if (!_windows.TryGetValue(windowId, out inst))
                return;
            cascadeIndex = _windows.Keys.ToList().IndexOf(windowId);
        }

        EnsureFormCreated(inst, Math.Max(0, cascadeIndex));
        if (inst.Form is null || inst.Form.IsDisposed)
            return;

        inst.Form.TopMost = settings.TopMost;
        var title = ResolveNodeTitle(settings.NodeId) ?? settings.NodeId;
        inst.Form.Text = string.IsNullOrWhiteSpace(settings.View)
            ? $"{title} — NaSeqMen Overlay"
            : $"{title} ({settings.View}) — NaSeqMen Overlay";

        var targetUrl = BuildTargetUrl(settings);
        if (inst.WebViewReady && inst.WebView?.CoreWebView2 is not null)
        {
            if (!string.Equals(inst.LoadedUrl, targetUrl, StringComparison.Ordinal))
            {
                inst.LoadedUrl = targetUrl;
                if (!skipReload)
                    inst.WebView.CoreWebView2.Navigate(targetUrl);
            }
        }
        else if (inst.WebView is not null)
        {
            _ = InitializeWebViewAsync(inst, targetUrl);
        }

        if (!inst.Form.Visible)
        {
            if (activate)
                inst.Form.BringToForeground();
            else
                inst.Form.ShowNoActivate();
        }
        else if (activate)
        {
            inst.Form.BringToForeground();
        }
    }

    private static bool IsBoundsVisibleOnAnyScreen(Rectangle rect)
    {
        foreach (var screen in Screen.AllScreens)
        {
            var inter = Rectangle.Intersect(screen.WorkingArea, rect);
            if (inter.Width >= 80 && inter.Height >= 60)
                return true;
        }
        return false;
    }

    private void EnsureFormCreated(OverlayWindowInstance inst, int cascadeIndex)
    {
        if (inst.Form is { IsDisposed: false })
            return;

        var saved = inst.Settings;
        var rawW = Math.Clamp(saved.Width, 180, 7680);
        var rawH = Math.Clamp(saved.Height, 100, 4320);
        var rawRect = new Rectangle(saved.Left, saved.Top, rawW, rawH);
        var hasSavedPos = !(saved.Left == -1 && saved.Top == -1)
            && saved.Left != int.MinValue
            && saved.Top != int.MinValue
            && IsBoundsVisibleOnAnyScreen(rawRect);

        var primaryWa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
        var targetDpi = hasSavedPos ? GetMonitorDpiForRect(rawRect) : GetMonitorDpiForRect(primaryWa);
        var minW = Math.Max(180, (int)Math.Round(240.0 * targetDpi / 96.0));
        var minH = Math.Max(100, (int)Math.Round(120.0 * targetDpi / 96.0));

        Rectangle targetBounds;
        if (hasSavedPos)
        {
            var scaleRatio = saved.Dpi > 0 && saved.Dpi != targetDpi
                ? (double)targetDpi / saved.Dpi
                : 1.0;
            var w = Math.Clamp((int)Math.Round(rawW * scaleRatio), minW, 7680);
            var h = Math.Clamp((int)Math.Round(rawH * scaleRatio), minH, 4320);
            targetBounds = new Rectangle(saved.Left, saved.Top, w, h);
        }
        else
        {
            var w = Math.Clamp((int)Math.Round(640.0 * targetDpi / 96.0), minW, 7680);
            var h = Math.Clamp((int)Math.Round(380.0 * targetDpi / 96.0), minH, 4320);
            var margin = (int)Math.Round(20.0 * targetDpi / 96.0);
            var cascadeSpan = Math.Max(1, (int)Math.Round(240.0 * targetDpi / 96.0));
            var step = (int)Math.Round(36.0 * targetDpi / 96.0);
            var offset = (cascadeIndex * step) % cascadeSpan;
            targetBounds = new Rectangle(
                Math.Max(primaryWa.Left, primaryWa.Right - w - margin - offset),
                Math.Max(primaryWa.Top, primaryWa.Bottom - h - margin - offset),
                w,
                h);
        }

        var form = new OverlayForm
        {
            Text = "NaSeqMen Overlay",
            FormBorderStyle = FormBorderStyle.SizableToolWindow,
            ShowInTaskbar = false,
            TopMost = saved.TopMost,
            AutoScaleMode = AutoScaleMode.None,
            StartPosition = FormStartPosition.Manual,
            BackColor = Color.FromArgb(18, 21, 27),
            MinimumSize = new Size(minW, minH),
            SuppressDpiResize = true,
            Bounds = targetBounds,
        };

        var webView = new WebView2
        {
            Dock = DockStyle.Fill,
            DefaultBackgroundColor = Color.FromArgb(18, 21, 27),
        };
        form.Controls.Add(webView);

        var createdUtc = DateTime.UtcNow;
        form.Shown += (_, _) =>
        {
            try
            {
                if (form.Bounds != targetBounds && (DateTime.UtcNow - createdUtc).TotalMilliseconds < 800)
                {
                    form.SuppressDpiResize = true;
                    form.Bounds = targetBounds;
                }
            }
            finally
            {
                form.SuppressDpiResize = false;
            }
            if (!webView.IsDisposed)
                webView.Bounds = form.ClientRectangle;
            SaveBoundsIfReady(inst, form);
        };
        form.Layout += (_, _) =>
        {
            if (!webView.IsDisposed)
                webView.Bounds = form.ClientRectangle;
        };
        form.DpiChanged += (_, _) =>
        {
            if (!webView.IsDisposed)
                webView.Bounds = form.ClientRectangle;
            if (!form.SuppressDpiResize && (DateTime.UtcNow - createdUtc).TotalMilliseconds > 600)
                SaveBoundsIfReady(inst, form);
        };

        form.FormClosing += (_, e) =>
        {
            SaveBoundsIfReady(inst, form);
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                form.Hide();
                _engine.PublishHostEvent("overlay.status", GetStatus());
            }
        };
        form.Move += (_, _) =>
        {
            if ((DateTime.UtcNow - createdUtc).TotalMilliseconds > 600)
                SaveBoundsIfReady(inst, form);
        };
        form.ResizeEnd += (_, _) => SaveBoundsIfReady(inst, form);

        inst.Form = form;
        inst.WebView = webView;
    }

    private async Task InitializeWebViewAsync(OverlayWindowInstance inst, string url)
    {
        var webView = inst.WebView;
        if (webView is null || webView.IsDisposed)
            return;

        try
        {
            Directory.CreateDirectory(_webViewDataDir);
            _envTask ??= CoreWebView2Environment.CreateAsync(null, _webViewDataDir);
            var env = await _envTask;
            await webView.EnsureCoreWebView2Async(env);
            if (webView.IsDisposed || webView.CoreWebView2 is null)
                return;

            webView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
            webView.CoreWebView2.Settings.AreDevToolsEnabled = true;
            inst.WebViewReady = true;
            inst.LoadedUrl = url;
            webView.CoreWebView2.Navigate(url);
        }
        catch
        {
            // Keep host alive if WebView2 runtime is temporarily unavailable.
        }
    }

    private async Task WatchEngineEventsAsync(CancellationToken ct)
    {
        var (subId, reader) = _engine.Subscribe();
        try
        {
            await foreach (var evt in reader.ReadAllAsync(ct))
            {
                if (evt.Kind != "node.widget" || evt.Data is null)
                    continue;

                try
                {
                    var json = JsonSerializer.SerializeToElement(evt.Data);
                    if (!json.TryGetProperty("nodeId", out var nidProp) ||
                        !json.TryGetProperty("state", out var stProp))
                        continue;

                    var eventNodeId = nidProp.GetString();
                    if (string.IsNullOrWhiteSpace(eventNodeId))
                        continue;

                    if (stProp.TryGetProperty("openRequestSeq", out var seqProp) &&
                        seqProp.ValueKind == JsonValueKind.Number &&
                        seqProp.TryGetInt64(out var reqSeq) &&
                        reqSeq > 0)
                    {
                        var shouldOpen = false;
                        lock (_stateLock)
                        {
                            _lastOpenRequestByNode.TryGetValue(eventNodeId, out var prevSeq);
                            if (reqSeq > prevSeq)
                            {
                                _lastOpenRequestByNode[eventNodeId] = reqSeq;
                                shouldOpen = true;
                            }
                        }

                        if (shouldOpen)
                        {
                            Open(eventNodeId, eventNodeId, activate: true);
                        }
                    }

                    if (stProp.TryGetProperty("counts", out var countsProp))
                    {
                        var attention = countsProp.TryGetProperty("attention", out var a) ? a.GetInt32() : 0;
                        var ready = countsProp.TryGetProperty("ready", out var r) ? r.GetInt32() : 0;
                        var pending = attention + ready;

                        int prevPending;
                        List<(string WindowId, string NodeId)> autoTargets = [];
                        lock (_stateLock)
                        {
                            _lastPendingByNode.TryGetValue(eventNodeId, out prevPending);
                            _lastPendingByNode[eventNodeId] = pending;

                            if (pending > prevPending && pending > 0)
                            {
                                foreach (var inst in _windows.Values)
                                {
                                    if (!inst.Settings.AutoPopup)
                                        continue;
                                    if (MatchesWindowSource(inst.Settings.NodeId, eventNodeId))
                                        autoTargets.Add((inst.WindowId, inst.Settings.NodeId));
                                }

                                if (_windows.Count == 0)
                                {
                                    var defaultId = FindDefaultOverlayNodeId();
                                    if (string.Equals(defaultId, eventNodeId, StringComparison.Ordinal))
                                        autoTargets.Add((defaultId, defaultId));
                                }
                            }
                        }

                        foreach (var (wid, nid) in autoTargets)
                            Open(nid, wid, activate: false);
                    }
                }
                catch
                {
                    // Ignore malformed widget state payloads.
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _engine.Unsubscribe(subId);
        }
    }

    private bool MatchesWindowSource(string windowNodeId, string eventNodeId)
    {
        if (string.Equals(windowNodeId, eventNodeId, StringComparison.Ordinal))
            return true;

        var node = FindNodeConfig(windowNodeId);
        if (node?.TypeId != "controls.overlay-panel")
            return false;

        foreach (var flow in _engine.CurrentWorkspace.Flows)
        {
            if (flow.Edges.Any(e =>
                    string.Equals(e.ToNodeId, windowNodeId, StringComparison.Ordinal) &&
                    string.Equals(e.FromNodeId, eventNodeId, StringComparison.Ordinal) &&
                    (string.Equals(e.ToPortId, "widgets", StringComparison.Ordinal) ||
                     string.Equals(e.FromPortId, "__ui", StringComparison.Ordinal))))
            {
                return true;
            }
        }

        var raw = GetStringParam(node, "widgetNodeIds");
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        foreach (var part in raw.Split([',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (string.Equals(part, eventNodeId, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private void SaveBoundsIfReady(OverlayWindowInstance inst, Form form)
    {
        if (form.WindowState != FormWindowState.Normal || !form.Visible)
            return;

        var dpi = form.DeviceDpi > 0 ? form.DeviceDpi : 96;
        lock (_stateLock)
        {
            inst.Settings = inst.Settings with
            {
                Left = form.Left,
                Top = form.Top,
                Width = form.Width,
                Height = form.Height,
                Dpi = dpi,
            };
        }
        SaveSettings();
    }

    private void LoadSettings()
    {
        try
        {
            if (!File.Exists(_settingsPath))
                return;

            var text = File.ReadAllText(_settingsPath);
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return;

            lock (_stateLock)
            {
                if (root.TryGetProperty("Windows", out _) || root.TryGetProperty("windows", out _))
                {
                    var store = JsonSerializer.Deserialize<OverlayStoreFile>(text, new JsonSerializerOptions
                    {
                        PropertyNameCaseInsensitive = true,
                    });
                    if (store is not null)
                    {
                        _lastWindowId = store.LastWindowId;
                        if (!string.IsNullOrWhiteSpace(store.UiLang))
                            _uiLang = store.UiLang.Equals("ru", StringComparison.OrdinalIgnoreCase) ? "ru" : "en";
                    }
                    if (store?.Windows is not null)
                    {
                        foreach (var (key, val) in store.Windows)
                        {
                            if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(val.NodeId))
                                continue;
                            _windows[key] = new OverlayWindowInstance
                            {
                                WindowId = string.IsNullOrWhiteSpace(val.WindowId) ? key : val.WindowId,
                                Settings = val with { WindowId = string.IsNullOrWhiteSpace(val.WindowId) ? key : val.WindowId },
                            };
                        }
                    }
                    return;
                }

                // Migrate legacy v1 single-window overlay-window.json
                var legacyNodeId = root.TryGetProperty("NodeId", out var n1) ? n1.GetString()
                    : root.TryGetProperty("nodeId", out var n2) ? n2.GetString() : null;
                if (!string.IsNullOrWhiteSpace(legacyNodeId))
                {
                    var topMost = root.TryGetProperty("TopMost", out var tm) ? tm.GetBoolean() : true;
                    var autoPopup = root.TryGetProperty("AutoPopup", out var ap) ? ap.GetBoolean() : true;
                    var left = root.TryGetProperty("Left", out var l) ? l.GetInt32() : -1;
                    var top = root.TryGetProperty("Top", out var t) ? t.GetInt32() : -1;
                    var width = root.TryGetProperty("Width", out var w) ? w.GetInt32() : 640;
                    var height = root.TryGetProperty("Height", out var h) ? h.GetInt32() : 380;

                    _lastWindowId = legacyNodeId;
                    _windows[legacyNodeId] = new OverlayWindowInstance
                    {
                        WindowId = legacyNodeId,
                        Settings = new OverlayWindowSettings(
                            legacyNodeId, legacyNodeId, "", "", topMost, autoPopup, left, top, width, height),
                    };
                }
            }
        }
        catch
        {
            // Ignore corrupt settings file and start clean.
        }
    }

    private void SaveSettings()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_settingsPath)!);
            OverlayStoreFile payload;
            lock (_stateLock)
            {
                var dict = _windows.ToDictionary(
                    kvp => kvp.Key,
                    kvp => kvp.Value.Settings,
                    StringComparer.Ordinal);
                payload = new OverlayStoreFile(2, _lastWindowId, _uiLang, dict);
            }
            File.WriteAllText(_settingsPath, JsonSerializer.Serialize(payload, new JsonSerializerOptions
            {
                WriteIndented = true,
            }));
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        _watchCts.Cancel();
        try { _watchTask?.Wait(500); } catch { }
        _watchCts.Dispose();
        _uiSync.Post(_ =>
        {
            List<OverlayWindowInstance> all;
            lock (_stateLock)
                all = _windows.Values.ToList();

            foreach (var inst in all)
            {
                try { inst.WebView?.Dispose(); } catch { }
                try { inst.Form?.Dispose(); } catch { }
            }
        }, null);
    }

    public static int GetMonitorDpiForPoint(Point pt)
    {
        try
        {
            var winPt = new NativePoint { X = pt.X, Y = pt.Y };
            var hMon = MonitorFromPoint(winPt, MonitorDefaultToNearest);
            if (hMon != nint.Zero && GetDpiForMonitor(hMon, MdtEffectiveDpi, out var dpiX, out _) == 0 && dpiX >= 72)
                return (int)dpiX;
        }
        catch
        {
        }
        return 96;
    }

    private static int GetMonitorDpiForRect(Rectangle rect)
    {
        try
        {
            var winRect = new NativeRect
            {
                Left = rect.Left,
                Top = rect.Top,
                Right = rect.Right,
                Bottom = rect.Bottom,
            };
            var hMon = MonitorFromRect(ref winRect, MonitorDefaultToNearest);
            if (hMon != nint.Zero && GetDpiForMonitor(hMon, MdtEffectiveDpi, out var dpiX, out _) == 0 && dpiX >= 72)
                return (int)dpiX;
        }
        catch
        {
        }
        return 96;
    }

    private const uint MonitorDefaultToNearest = 2;
    private const int MdtEffectiveDpi = 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern nint MonitorFromPoint(NativePoint pt, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromRect(ref NativeRect lprc, uint dwFlags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(nint hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    private sealed class OverlayForm : Form
    {
        private const int SwShowNoActivate = 4;
        private const int SwShow = 5;
        private const int HwndTopMost = -1;
        private const int HwndTop = 0;
        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpNoActivate = 0x0010;

        private bool _nextShowWithoutActivation;

        protected override bool ShowWithoutActivation => _nextShowWithoutActivation;

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool SuppressDpiResize { get; set; }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            var minW = Math.Max(180, (int)Math.Round(240.0 * e.DeviceDpiNew / 96.0));
            var minH = Math.Max(100, (int)Math.Round(120.0 * e.DeviceDpiNew / 96.0));

            if (e.DeviceDpiNew < e.DeviceDpiOld)
                MinimumSize = new Size(minW, minH);

            if (!SuppressDpiResize && e.SuggestedRectangle.Width > 0 && e.SuggestedRectangle.Height > 0)
                Bounds = e.SuggestedRectangle;

            if (e.DeviceDpiNew >= e.DeviceDpiOld)
                MinimumSize = new Size(minW, minH);

            base.OnDpiChanged(e);
        }

        public void ShowNoActivate()
        {
            _nextShowWithoutActivation = true;
            try
            {
                if (!Visible)
                    Show();
                SetWindowPos(Handle, TopMost ? HwndTopMost : HwndTop, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
            }
            finally
            {
                _nextShowWithoutActivation = false;
            }
        }

        public void BringToForeground()
        {
            if (WindowState == FormWindowState.Minimized)
                WindowState = FormWindowState.Normal;
            _nextShowWithoutActivation = false;
            if (!Visible)
                Show();
            ShowWindow(Handle, SwShow);
            SetWindowPos(Handle, TopMost ? HwndTopMost : HwndTop, 0, 0, 0, 0, SwpNoMove | SwpNoSize);
            SetForegroundWindow(Handle);
            Activate();
        }

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(nint hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(nint hWnd);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);
    }
}
