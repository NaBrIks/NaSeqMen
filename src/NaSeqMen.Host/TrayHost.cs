using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using NaSeqMen.Engine;

namespace NaSeqMen.Host;

internal sealed class TrayHost : IDisposable
{
    private readonly string _editorUrl;
    private readonly FlowEngine _engine;
    private readonly Action _requestExit;
    private Thread? _uiThread;
    private ApplicationContext? _appContext;
    private NotifyIcon? _notifyIcon;
    private ToolStripMenuItem? _pauseItem;
    private Icon? _activeIcon;
    private Icon? _pausedIcon;
    private SynchronizationContext? _syncContext;
    private OverlayWindowManager? _overlay;
    private System.Windows.Forms.Timer? _singleClickTimer;
    private TrayMiniPanel? _miniPanel;
    private Point _pendingClickPos;
    private DateTime _miniPanelDeactivatedUtc;

    public OverlayWindowManager? Overlay => _overlay;

    public TrayHost(string editorUrl, FlowEngine engine, Action requestExit)
    {
        _editorUrl = editorUrl;
        _engine = engine;
        _requestExit = requestExit;
    }

    public void Start()
    {
        _uiThread = new Thread(RunTrayLoop)
        {
            IsBackground = true,
            Name = "NaSeqMen.TrayIcon",
        };
        _uiThread.SetApartmentState(ApartmentState.STA);
        _uiThread.Start();
    }

    private void RunTrayLoop()
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        _activeIcon = CreateNeonNTrayIcon(paused: false);
        _pausedIcon = CreateNeonNTrayIcon(paused: true);

        var menu = new ContextMenuStrip();

        var openItem = new ToolStripMenuItem($"Open Editor ({_editorUrl})");
        openItem.Font = new Font(openItem.Font, FontStyle.Bold);
        openItem.Click += (_, _) => OpenEditor();

        var overlaysMenu = new ToolStripMenuItem("Overlays");
        overlaysMenu.DropDownItems.Add(new ToolStripMenuItem("(empty)") { Enabled = false });
        overlaysMenu.DropDownOpening += (_, _) => PopulateOverlaysMenu(overlaysMenu);

        _pauseItem = new ToolStripMenuItem("Pause Engine");
        _pauseItem.Click += (_, _) =>
        {
            _ = Task.Run(async () =>
            {
                if (_engine.IsPaused) await _engine.ResumeAsync();
                else await _engine.PauseAsync();
            });
        };

        var exitItem = new ToolStripMenuItem("Exit NaSeqMen");
        exitItem.Click += (_, _) => _requestExit();

        menu.Items.Add(openItem);
        menu.Items.Add(overlaysMenu);
        menu.Items.Add(_pauseItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(exitItem);

        _notifyIcon = new NotifyIcon
        {
            Icon = _engine.IsPaused ? _pausedIcon : _activeIcon,
            Text = "NaSeqMen — Running (Click: Panel, Double-click: Editor)",
            ContextMenuStrip = menu,
            Visible = true,
        };

        _singleClickTimer = new System.Windows.Forms.Timer
        {
            Interval = Math.Clamp(SystemInformation.DoubleClickTime / 2, 160, 240),
        };
        _singleClickTimer.Tick += (_, _) =>
        {
            _singleClickTimer.Stop();
            ToggleMiniPanel(_pendingClickPos);
        };

        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button != MouseButtons.Left)
                return;

            // Clicking the tray icon while the mini-panel is open triggers Deactivate first;
            // treat that recent deactivate as a dismiss rather than reopening the panel.
            if (_miniPanel is { IsDisposed: false, Visible: true } ||
                (DateTime.UtcNow - _miniPanelDeactivatedUtc).TotalMilliseconds < 280)
            {
                _singleClickTimer.Stop();
                if (_miniPanel is { IsDisposed: false, Visible: true })
                    _miniPanel.Hide();
                return;
            }

            _pendingClickPos = Cursor.Position;
            _singleClickTimer.Stop();
            _singleClickTimer.Start();
        };

        _notifyIcon.MouseDoubleClick += (_, e) =>
        {
            if (e.Button != MouseButtons.Left)
                return;
            _singleClickTimer.Stop();
            if (_miniPanel is { IsDisposed: false, Visible: true })
                _miniPanel.Hide();
            OpenEditor();
        };

        _syncContext = new WindowsFormsSynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(_syncContext);
        _overlay = new OverlayWindowManager(_editorUrl, _engine, _syncContext);

        _engine.PausedChanged += OnEnginePausedChanged;

        _appContext = new ApplicationContext();
        Application.Run(_appContext);

        _singleClickTimer.Stop();
        _singleClickTimer.Dispose();
        _miniPanel?.Dispose();
        _overlay?.Dispose();
        _engine.PausedChanged -= OnEnginePausedChanged;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _activeIcon.Dispose();
        _pausedIcon.Dispose();
    }

    private void PopulateOverlaysMenu(ToolStripMenuItem menu)
    {
        menu.DropDownItems.Clear();
        if (_overlay is null)
            return;

        var targets = _overlay.ListTrayTargets();
        if (targets.Count == 0)
        {
            menu.DropDownItems.Add(new ToolStripMenuItem("No overlay panels found") { Enabled = false });
            return;
        }

        var anyOpen = false;
        foreach (var t in targets)
        {
            if (t.IsOpen) anyOpen = true;
            var item = new ToolStripMenuItem(t.Title) { Checked = t.IsOpen };
            item.Click += (_, _) => _overlay.ToggleWindow(t.WindowId, t.NodeId);
            menu.DropDownItems.Add(item);
        }

        if (anyOpen)
        {
            menu.DropDownItems.Add(new ToolStripSeparator());
            var hideAll = new ToolStripMenuItem("Hide All Overlays");
            hideAll.Click += (_, _) => _overlay.Close();
            menu.DropDownItems.Add(hideAll);
        }
    }

    private void ToggleMiniPanel(Point anchor)
    {
        if (_overlay is null)
            return;

        if (_miniPanel is { IsDisposed: false, Visible: true })
        {
            _miniPanel.Hide();
            return;
        }

        if (_miniPanel is null || _miniPanel.IsDisposed)
        {
            _miniPanel = new TrayMiniPanel(
                _engine,
                _overlay,
                OpenEditor,
                TogglePauseAsync,
                _requestExit,
                () => _miniPanelDeactivatedUtc = DateTime.UtcNow);
        }

        _miniPanel.RefreshAndShow(anchor);
    }

    private Task TogglePauseAsync()
        => Task.Run(async () =>
        {
            if (_engine.IsPaused) await _engine.ResumeAsync();
            else await _engine.PauseAsync();
        });

    private void OnEnginePausedChanged(bool paused)
    {
        _syncContext?.Post(_ =>
        {
            if (_notifyIcon is null || _pauseItem is null)
                return;

            _notifyIcon.Icon = paused ? _pausedIcon : _activeIcon;
            _notifyIcon.Text = paused ? "NaSeqMen — Paused" : "NaSeqMen — Running";
            _pauseItem.Text = paused ? "Resume Engine" : "Pause Engine";
            if (_miniPanel is { IsDisposed: false, Visible: true })
                _miniPanel.RefreshContent();
        }, null);
    }

    private sealed class TrayMiniPanel : Form
    {
        private readonly FlowEngine _engine;
        private readonly OverlayWindowManager _overlay;
        private readonly Action _openEditor;
        private readonly Func<Task> _togglePause;
        private readonly Action _requestExit;
        private readonly Action _onDeactivated;

        private readonly Label _statusLabel;
        private readonly Label _statsLabel;
        private readonly Button _pauseBtn;
        private readonly Panel _overlaysHeader;
        private readonly Button _hideAllBtn;
        private readonly FlowLayoutPanel _overlaysList;

        public TrayMiniPanel(
            FlowEngine engine,
            OverlayWindowManager overlay,
            Action openEditor,
            Func<Task> togglePause,
            Action requestExit,
            Action onDeactivated)
        {
            _engine = engine;
            _overlay = overlay;
            _openEditor = openEditor;
            _togglePause = togglePause;
            _requestExit = requestExit;
            _onDeactivated = onDeactivated;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.Manual;
            KeyPreview = true;
            BackColor = Color.FromArgb(20, 24, 31);
            ForeColor = Color.FromArgb(226, 232, 240);
            Padding = new Padding(12);
            Width = 316;

            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Margin = Padding.Empty,
                Padding = Padding.Empty,
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            // Header row
            var header = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                ColumnCount = 2,
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 6),
            };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            var titleStack = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                AutoSize = true,
                Margin = Padding.Empty,
            };

            var brand = new Label
            {
                Text = "NaSeqMen",
                Font = new Font("Segoe UI", 10.5f, FontStyle.Bold),
                ForeColor = Color.White,
                AutoSize = true,
                Margin = new Padding(0, 2, 8, 0),
            };

            _statusLabel = new Label
            {
                AutoSize = true,
                Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                Padding = new Padding(6, 2, 6, 2),
                Margin = new Padding(0, 2, 0, 0),
            };

            titleStack.Controls.Add(brand);
            titleStack.Controls.Add(_statusLabel);

            _pauseBtn = CreateFlatButton("", 76, 26);
            _pauseBtn.Click += async (_, _) =>
            {
                await _togglePause();
                RefreshContent();
            };

            header.Controls.Add(titleStack, 0, 0);
            header.Controls.Add(_pauseBtn, 1, 0);

            _statsLabel = new Label
            {
                AutoSize = true,
                Font = new Font("Segoe UI", 8.5f),
                ForeColor = Color.FromArgb(148, 163, 184),
                Margin = new Padding(0, 0, 0, 10),
            };

            // Overlays section header
            _overlaysHeader = new Panel
            {
                Height = 20,
                Dock = DockStyle.Top,
                Margin = new Padding(0, 0, 0, 4),
            };
            var ovCaption = new Label
            {
                Text = "OVERLAYS",
                Font = new Font("Segoe UI", 7.8f, FontStyle.Bold),
                ForeColor = Color.FromArgb(148, 163, 184),
                AutoSize = true,
                Location = new Point(0, 3),
            };
            _hideAllBtn = new Button
            {
                Text = "Hide all",
                AutoSize = true,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 8f),
                ForeColor = Color.FromArgb(147, 197, 253),
                BackColor = Color.Transparent,
                Cursor = Cursors.Hand,
                Dock = DockStyle.Right,
                Padding = new Padding(4, 0, 4, 0),
            };
            _hideAllBtn.FlatAppearance.BorderSize = 0;
            _hideAllBtn.Click += (_, _) =>
            {
                _overlay.Close();
                RefreshContent();
            };
            _overlaysHeader.Controls.Add(_hideAllBtn);
            _overlaysHeader.Controls.Add(ovCaption);

            _overlaysList = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Top,
                Margin = new Padding(0, 0, 0, 10),
            };

            // Footer row
            var footer = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                ColumnCount = 2,
                AutoSize = true,
                Margin = new Padding(0, 4, 0, 0),
            };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            var openEditorBtn = CreateFlatButton("Open Editor ↗", 190, 30);
            openEditorBtn.Dock = DockStyle.Fill;
            openEditorBtn.BackColor = Color.FromArgb(30, 58, 108);
            openEditorBtn.ForeColor = Color.FromArgb(224, 242, 254);
            openEditorBtn.FlatAppearance.BorderColor = Color.FromArgb(59, 130, 246);
            openEditorBtn.Font = new Font("Segoe UI", 9f, FontStyle.Bold);
            openEditorBtn.Margin = new Padding(0, 0, 6, 0);
            openEditorBtn.Click += (_, _) =>
            {
                Hide();
                _openEditor();
            };

            var exitBtn = CreateFlatButton("Exit", 72, 30);
            exitBtn.ForeColor = Color.FromArgb(252, 165, 165);
            exitBtn.Click += (_, _) =>
            {
                Hide();
                _requestExit();
            };

            footer.Controls.Add(openEditorBtn, 0, 0);
            footer.Controls.Add(exitBtn, 1, 0);

            root.Controls.Add(header);
            root.Controls.Add(_statsLabel);
            root.Controls.Add(_overlaysHeader);
            root.Controls.Add(_overlaysList);
            root.Controls.Add(footer);

            Controls.Add(root);

            Deactivate += (_, _) =>
            {
                _onDeactivated();
                Hide();
            };
            KeyDown += (_, e) =>
            {
                if (e.KeyCode == Keys.Escape)
                    Hide();
            };
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using var pen = new Pen(Color.FromArgb(56, 68, 88), 1f);
            e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }

        public void RefreshAndShow(Point anchor)
        {
            RefreshContent();
            var wa = Screen.FromPoint(anchor).WorkingArea;
            var x = Math.Clamp(anchor.X - Width / 2, wa.Left + 8, wa.Right - Width - 8);
            var y = Math.Clamp(anchor.Y - Height - 12, wa.Top + 8, wa.Bottom - Height - 8);
            Location = new Point(x, y);
            Show();
            Activate();
        }

        public void RefreshContent()
        {
            SuspendLayout();
            var paused = _engine.IsPaused;
            _statusLabel.Text = paused ? "⏸ Paused" : "● Running";
            _statusLabel.BackColor = paused ? Color.FromArgb(69, 44, 16) : Color.FromArgb(15, 58, 44);
            _statusLabel.ForeColor = paused ? Color.FromArgb(251, 191, 36) : Color.FromArgb(110, 231, 183);
            _pauseBtn.Text = paused ? "Resume" : "Pause";

            var flowCount = _engine.CurrentWorkspace.Flows.Count(f => f.Enabled);
            var runningCount = _engine.GetRunningNodeIds().Count();
            _statsLabel.Text = $"{flowCount} active flows · {runningCount} running nodes · double-click tray for browser";

            _overlaysList.Controls.Clear();
            var targets = _overlay.ListTrayTargets();
            var anyOpen = targets.Any(t => t.IsOpen);
            _hideAllBtn.Visible = anyOpen;

            if (targets.Count == 0)
            {
                _overlaysList.Controls.Add(new Label
                {
                    Text = "No overlay panels configured",
                    AutoSize = true,
                    ForeColor = Color.FromArgb(100, 116, 139),
                    Font = new Font("Segoe UI", 8.5f),
                    Margin = new Padding(0, 2, 0, 2),
                });
            }
            else
            {
                var btnWidth = ClientSize.Width - Padding.Horizontal;
                foreach (var target in targets)
                {
                    var btn = CreateFlatButton($"{(target.IsOpen ? "●" : "○")}  {target.Title}", btnWidth, 30);
                    btn.TextAlign = ContentAlignment.MiddleLeft;
                    btn.Padding = new Padding(8, 0, 8, 0);
                    btn.Margin = new Padding(0, 0, 0, 4);
                    if (target.IsOpen)
                    {
                        btn.BackColor = Color.FromArgb(22, 42, 66);
                        btn.ForeColor = Color.FromArgb(224, 242, 254);
                        btn.FlatAppearance.BorderColor = Color.FromArgb(56, 189, 248);
                    }
                    else
                    {
                        btn.BackColor = Color.FromArgb(28, 33, 43);
                        btn.ForeColor = Color.FromArgb(180, 192, 208);
                        btn.FlatAppearance.BorderColor = Color.FromArgb(48, 56, 70);
                    }

                    btn.Click += (_, _) =>
                    {
                        _overlay.ToggleWindow(target.WindowId, target.NodeId);
                        BeginInvoke(new Action(() =>
                        {
                            if (!IsDisposed && Visible)
                                RefreshContent();
                        }));
                    };
                    _overlaysList.Controls.Add(btn);
                }
            }

            ResumeLayout(true);
            var pref = PreferredSize;
            ClientSize = new Size(Math.Max(Width, 316), Math.Max(140, pref.Height));
        }

        private static Button CreateFlatButton(string text, int width, int height)
        {
            var btn = new Button
            {
                Text = text,
                Width = width,
                Height = height,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(30, 36, 47),
                ForeColor = Color.FromArgb(226, 232, 240),
                Font = new Font("Segoe UI", 8.8f),
                Cursor = Cursors.Hand,
                Margin = Padding.Empty,
            };
            btn.FlatAppearance.BorderSize = 1;
            btn.FlatAppearance.BorderColor = Color.FromArgb(54, 65, 82);
            return btn;
        }
    }

    private void OpenEditor()
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = _editorUrl,
                UseShellExecute = true,
            });
        }
        catch
        {
            // Ignore shell open errors
        }
    }

    private static Icon CreateNeonNTrayIcon(bool paused)
    {
        using var bmp = new Bitmap(32, 32, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);

            using var rectPath = CreateRoundedRect(1f, 1f, 30f, 30f, 7f);
            using var bgBrush = new LinearGradientBrush(
                new PointF(0, 0),
                new PointF(32, 32),
                Color.FromArgb(255, 30, 35, 45),
                Color.FromArgb(255, 18, 22, 30));
            g.FillPath(bgBrush, rectPath);

            var borderColor = paused
                ? Color.FromArgb(255, 217, 119, 6)
                : Color.FromArgb(255, 62, 74, 96);
            using var borderPen = new Pen(borderColor, 1.4f);
            g.DrawPath(borderPen, rectPath);

            var mint = paused ? Color.FromArgb(255, 251, 191, 36) : Color.FromArgb(255, 110, 231, 183);
            var sky = paused ? Color.FromArgb(255, 245, 158, 11) : Color.FromArgb(255, 125, 211, 252);
            var lav = paused ? Color.FromArgb(255, 253, 224, 71) : Color.FromArgb(255, 196, 181, 253);
            var peach = paused ? Color.FromArgb(255, 217, 119, 6) : Color.FromArgb(255, 253, 186, 116);

            const float x1 = 9.5f, x2 = 22.5f, y1 = 8.5f, y2 = 23.5f, sw = 2.8f;

            using (var bLeft = new LinearGradientBrush(new PointF(x1, y1), new PointF(x1, y2), mint, sky))
            using (var pLeft = new Pen(bLeft, sw) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawLine(pLeft, x1, y2, x1, y1);

            using (var bDiag = new LinearGradientBrush(new PointF(x1, y1), new PointF(x2, y2), mint, peach))
            {
                bDiag.InterpolationColors = new ColorBlend(3)
                {
                    Colors = [mint, lav, peach],
                    Positions = [0f, 0.5f, 1f],
                };
                using var pDiag = new Pen(bDiag, sw) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawBezier(pDiag, x1, y1, 15.5f, y1, 16.5f, y2, x2, y2);
            }

            using (var bRight = new LinearGradientBrush(new PointF(x2, y1), new PointF(x2, y2), lav, peach))
            using (var pRight = new Pen(bRight, sw) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawLine(pRight, x2, y2, x2, y1);

            using var coreBrush = new SolidBrush(Color.FromArgb(255, 22, 26, 34));
            foreach (var (cx, cy, col) in new[] { (x1, y1, mint), (x1, y2, sky), (x2, y2, peach), (x2, y1, lav) })
            {
                g.FillEllipse(coreBrush, cx - 2.6f, cy - 2.6f, 5.2f, 5.2f);
                using var sp = new Pen(col, 1.6f);
                g.DrawEllipse(sp, cx - 2.6f, cy - 2.6f, 5.2f, 5.2f);
            }
        }

        var hIcon = bmp.GetHicon();
        using var temp = Icon.FromHandle(hIcon);
        var cloned = (Icon)temp.Clone();
        DestroyIcon(hIcon);
        return cloned;
    }

    private static GraphicsPath CreateRoundedRect(float x, float y, float w, float h, float r)
    {
        var p = new GraphicsPath();
        var d = r * 2f;
        p.AddArc(x, y, d, d, 180, 90);
        p.AddArc(x + w - d, y, d, d, 270, 90);
        p.AddArc(x + w - d, y + h - d, d, d, 0, 90);
        p.AddArc(x, y + h - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool DestroyIcon(nint hIcon);

    public void Dispose()
    {
        _syncContext?.Post(_ => _appContext?.ExitThread(), null);
    }
}
