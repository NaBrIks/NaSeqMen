using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using NaSeqMen.Engine;

namespace NaSeqMen.Host;

internal sealed record OverlayStatus(bool Open, string? NodeId, bool TopMost, bool AutoPopup);

internal sealed class OverlayWindowManager : IDisposable
{
    private sealed record OverlaySettings(
        string? NodeId = null,
        bool TopMost = true,
        bool AutoPopup = true,
        int Left = -1,
        int Top = -1,
        int Width = 640,
        int Height = 380);

    private readonly string _editorUrl;
    private readonly FlowEngine _engine;
    private readonly SynchronizationContext _uiSync;
    private readonly string _settingsPath;
    private readonly string _webViewDataDir;
    private readonly object _stateLock = new();
    private readonly CancellationTokenSource _watchCts = new();

    private OverlayForm? _form;
    private WebView2? _webView;
    private Task<CoreWebView2Environment>? _envTask;
    private bool _webViewReady;
    private string? _loadedNodeId;
    private string? _nodeId;
    private bool _topMost = true;
    private bool _autoPopup = true;
    private int _lastPendingCount;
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

    public string? DefaultNodeId =>
        _nodeId ?? FindDefaultOverlayNodeId();

    public OverlayStatus GetStatus()
    {
        lock (_stateLock)
        {
            var isOpen = _form is { IsDisposed: false, Visible: true };
            return new OverlayStatus(isOpen, _nodeId ?? FindDefaultOverlayNodeId(), _topMost, _autoPopup);
        }
    }

    public OverlayStatus Open(string? nodeId = null, bool? topMost = null, bool? autoPopup = null, bool activate = true)
    {
        var resolvedNodeId = string.IsNullOrWhiteSpace(nodeId) ? (_nodeId ?? FindDefaultOverlayNodeId()) : nodeId.Trim();
        if (string.IsNullOrWhiteSpace(resolvedNodeId))
            return GetStatus();

        lock (_stateLock)
        {
            _nodeId = resolvedNodeId;
            if (topMost.HasValue) _topMost = topMost.Value;
            if (autoPopup.HasValue) _autoPopup = autoPopup.Value;
        }
        SaveSettings();

        _uiSync.Post(_ => ShowOnUiThread(resolvedNodeId, activate), null);
        return new OverlayStatus(true, resolvedNodeId, _topMost, _autoPopup);
    }

    public OverlayStatus Close()
    {
        _uiSync.Post(_ =>
        {
            if (_form is { IsDisposed: false, Visible: true })
                _form.Hide();
        }, null);
        return GetStatus() with { Open = false };
    }

    private string? FindDefaultOverlayNodeId()
    {
        foreach (var flow in _engine.CurrentWorkspace.Flows)
        {
            var panel = flow.Nodes.FirstOrDefault(n => n.Enabled && n.TypeId == "desktop.chat-panel");
            if (panel is not null)
                return panel.Id;
        }
        return null;
    }

    private void ShowOnUiThread(string nodeId, bool activate)
    {
        EnsureFormCreated();
        if (_form is null || _form.IsDisposed)
            return;

        _form.TopMost = _topMost;

        var targetUrl = $"{_editorUrl}/overlay/{Uri.EscapeDataString(nodeId)}";
        if (_webViewReady && _webView?.CoreWebView2 is not null)
        {
            if (!string.Equals(_loadedNodeId, nodeId, StringComparison.Ordinal))
            {
                _loadedNodeId = nodeId;
                _webView.CoreWebView2.Navigate(targetUrl);
            }
        }
        else if (_webView is not null)
        {
            _ = InitializeWebViewAsync(_webView, nodeId, targetUrl);
        }

        if (!_form.Visible)
        {
            if (activate)
                _form.Show();
            else
                _form.ShowNoActivate();
        }
        else if (activate)
        {
            _form.Activate();
        }
    }

    private void EnsureFormCreated()
    {
        if (_form is { IsDisposed: false })
            return;

        var saved = ReadSettingsFile();
        var form = new OverlayForm
        {
            Text = "NaSeqMen Overlay",
            FormBorderStyle = FormBorderStyle.SizableToolWindow,
            ShowInTaskbar = false,
            TopMost = _topMost,
            AutoScaleMode = AutoScaleMode.Dpi,
            StartPosition = FormStartPosition.Manual,
            BackColor = Color.FromArgb(18, 21, 27),
            MinimumSize = new Size(340, 220),
            Size = new Size(Math.Clamp(saved.Width, 340, 1600), Math.Clamp(saved.Height, 220, 1200)),
        };

        var wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
        var x = saved.Left >= wa.Left && saved.Left < wa.Right - 80 ? saved.Left : Math.Max(wa.Left, wa.Right - form.Width - 20);
        var y = saved.Top >= wa.Top && saved.Top < wa.Bottom - 80 ? saved.Top : Math.Max(wa.Top, wa.Bottom - form.Height - 20);
        form.Location = new Point(x, y);

        var webView = new WebView2
        {
            Dock = DockStyle.Fill,
            DefaultBackgroundColor = Color.FromArgb(18, 21, 27),
        };
        form.Controls.Add(webView);
        form.Layout += (_, _) =>
        {
            if (!webView.IsDisposed)
                webView.Bounds = form.ClientRectangle;
        };
        form.DpiChanged += (_, _) =>
        {
            if (!webView.IsDisposed)
                webView.Bounds = form.ClientRectangle;
        };

        form.FormClosing += (_, e) =>
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                form.Hide();
            }
        };
        form.Move += (_, _) => SaveBoundsIfReady(form);
        form.ResizeEnd += (_, _) => SaveBoundsIfReady(form);

        _form = form;
        _webView = webView;
    }

    private async Task InitializeWebViewAsync(WebView2 webView, string nodeId, string url)
    {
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
            _webViewReady = true;
            _loadedNodeId = nodeId;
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

                string? targetId;
                bool autoPopup;
                lock (_stateLock)
                {
                    targetId = _nodeId ?? FindDefaultOverlayNodeId();
                    autoPopup = _autoPopup;
                }

                if (string.IsNullOrWhiteSpace(targetId))
                    continue;

                try
                {
                    var json = JsonSerializer.SerializeToElement(evt.Data);
                    if (!json.TryGetProperty("nodeId", out var nidProp) ||
                        nidProp.GetString() != targetId ||
                        !json.TryGetProperty("state", out var stProp) ||
                        !stProp.TryGetProperty("counts", out var countsProp))
                        continue;

                    var attention = countsProp.TryGetProperty("attention", out var a) ? a.GetInt32() : 0;
                    var ready = countsProp.TryGetProperty("ready", out var r) ? r.GetInt32() : 0;
                    var pending = attention + ready;
                    var prev = Interlocked.Exchange(ref _lastPendingCount, pending);

                    if (autoPopup && pending > prev && pending > 0)
                        Open(targetId, activate: false);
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

    private void SaveBoundsIfReady(Form form)
    {
        if (form.WindowState != FormWindowState.Normal || !form.Visible)
            return;
        SaveSettings(form);
    }

    private void LoadSettings()
    {
        var s = ReadSettingsFile();
        lock (_stateLock)
        {
            _nodeId = s.NodeId;
            _topMost = s.TopMost;
            _autoPopup = s.AutoPopup;
        }
    }

    private OverlaySettings ReadSettingsFile()
    {
        try
        {
            if (File.Exists(_settingsPath))
                return JsonSerializer.Deserialize<OverlaySettings>(File.ReadAllText(_settingsPath)) ?? new OverlaySettings();
        }
        catch
        {
        }
        return new OverlaySettings();
    }

    private void SaveSettings(Form? form = null)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_settingsPath)!);
            var existing = ReadSettingsFile();
            OverlaySettings next;
            lock (_stateLock)
            {
                next = existing with
                {
                    NodeId = _nodeId,
                    TopMost = _topMost,
                    AutoPopup = _autoPopup,
                    Left = form is { IsDisposed: false } ? form.Left : existing.Left,
                    Top = form is { IsDisposed: false } ? form.Top : existing.Top,
                    Width = form is { IsDisposed: false } ? form.Width : existing.Width,
                    Height = form is { IsDisposed: false } ? form.Height : existing.Height,
                };
            }
            File.WriteAllText(_settingsPath, JsonSerializer.Serialize(next));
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
            _webView?.Dispose();
            _form?.Dispose();
        }, null);
    }

    private sealed class OverlayForm : Form
    {
        private const int SwShowNoActivate = 4;
        private const int HwndTopMost = -1;
        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpNoActivate = 0x0010;

        public void ShowNoActivate()
        {
            ShowWindow(Handle, SwShowNoActivate);
            if (TopMost)
                SetWindowPos(Handle, HwndTopMost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
        }

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(nint hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);
    }
}
