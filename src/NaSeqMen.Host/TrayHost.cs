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

        var targetDpi = OverlayWindowManager.GetMonitorDpiForPoint(anchor);
        if (_miniPanel is not null && !_miniPanel.IsDisposed && _miniPanel.BuiltDpi != targetDpi)
        {
            _miniPanel.Dispose();
            _miniPanel = null;
        }

        if (_miniPanel is null || _miniPanel.IsDisposed)
        {
            _miniPanel = new TrayMiniPanel(
                _engine,
                _overlay,
                OpenEditor,
                TogglePauseAsync,
                _requestExit,
                () => _miniPanelDeactivatedUtc = DateTime.UtcNow,
                targetDpi);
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

        private readonly FlowLayoutPanel _root;
        private readonly Panel _headerPanel;
        private readonly Label _brandLabel;
        private readonly Label _statusLabel;
        private readonly Label _statsLabel;
        private readonly Button _pauseBtn;
        private readonly Panel _overlaysHeader;
        private readonly Button _hideAllBtn;
        private readonly FlowLayoutPanel _overlaysList;
        private readonly Panel _footer;
        private readonly Label _ovCaption;
        private readonly Button _openEditorBtn;
        private readonly Button _exitBtn;
        private readonly ToolTip _toolTip;
        private readonly System.Windows.Forms.Timer _leaveCheckTimer;
        private readonly int _panelWidth;
        private readonly int _innerWidth;
        private readonly float _dpiScale;
        private DateTime _shownUtc;
        private DateTime? _cursorLeftUtc;
        private bool _hasEnteredBounds;

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public int BuiltDpi { get; }

        private bool IsRu => _overlay.UiLang == "ru";

        public TrayMiniPanel(
            FlowEngine engine,
            OverlayWindowManager overlay,
            Action openEditor,
            Func<Task> togglePause,
            Action requestExit,
            Action onDeactivated,
            int targetDpi)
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
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.Manual;
            KeyPreview = true;
            BackColor = Color.FromArgb(20, 24, 31);
            ForeColor = Color.FromArgb(226, 232, 240);

            _toolTip = new ToolTip
            {
                InitialDelay = 350,
                ReshowDelay = 120,
                AutoPopDelay = 5000,
                ShowAlways = true,
            };

            _leaveCheckTimer = new System.Windows.Forms.Timer { Interval = 100 };
            _leaveCheckTimer.Tick += OnLeaveCheckTick;

            _dpiScale = Math.Max(1f, (targetDpi >= 72 ? targetDpi : DeviceDpi) / 96f);
            BuiltDpi = targetDpi >= 72 ? targetDpi : DeviceDpi;
            var pad = S(16);
            _panelWidth = S(400);
            _innerWidth = _panelWidth - pad * 2;
            Padding = new Padding(pad);

            _root = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Location = new Point(pad, pad),
                MaximumSize = new Size(_innerWidth, 0),
                MinimumSize = new Size(_innerWidth, 0),
                Margin = Padding.Empty,
                Padding = Padding.Empty,
            };

            // Header bar (Brand + Status badge on left, Pause button on right)
            _headerPanel = new Panel
            {
                Width = _innerWidth,
                Height = S(36),
                Margin = new Padding(0, 0, 0, S(6)),
            };

            _brandLabel = new Label
            {
                Text = "NaSeqMen",
                Font = new Font("Segoe UI", 11f, FontStyle.Bold),
                ForeColor = Color.White,
                AutoSize = true,
                Location = new Point(0, S(4)),
            };

            _statusLabel = new Label
            {
                AutoSize = true,
                Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                Padding = new Padding(S(8), S(3), S(8), S(3)),
            };

            _pauseBtn = CreateFlatButton("", S(96), S(32));
            _pauseBtn.Dock = DockStyle.Right;
            _pauseBtn.Click += async (_, _) =>
            {
                await _togglePause();
                RefreshContent();
            };

            _headerPanel.Controls.Add(_brandLabel);
            _headerPanel.Controls.Add(_statusLabel);
            _headerPanel.Controls.Add(_pauseBtn);
            _brandLabel.SizeChanged += (_, _) =>
            {
                _statusLabel.Location = new Point(_brandLabel.Right + S(10), S(5));
            };

            _statsLabel = new Label
            {
                Width = _innerWidth,
                Height = S(22),
                Font = new Font("Segoe UI", 8.5f),
                ForeColor = Color.FromArgb(148, 163, 184),
                TextAlign = ContentAlignment.MiddleLeft,
                Margin = new Padding(0, 0, 0, S(10)),
            };

            var divider = new Panel
            {
                Width = _innerWidth,
                Height = 1,
                BackColor = Color.FromArgb(41, 50, 66),
                Margin = new Padding(0, 0, 0, S(10)),
            };

            // Overlays section header
            _overlaysHeader = new Panel
            {
                Width = _innerWidth,
                Height = S(26),
                Margin = new Padding(0, 0, 0, S(6)),
            };
            _ovCaption = new Label
            {
                Text = "OVERLAYS",
                Dock = DockStyle.Left,
                Width = S(160),
                Font = new Font("Segoe UI", 8f, FontStyle.Bold),
                ForeColor = Color.FromArgb(148, 163, 184),
                TextAlign = ContentAlignment.MiddleLeft,
            };
            _hideAllBtn = new Button
            {
                Text = "Hide all",
                Dock = DockStyle.Right,
                Width = S(96),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 8.5f),
                ForeColor = Color.FromArgb(147, 197, 253),
                BackColor = Color.Transparent,
                Cursor = Cursors.Hand,
                TextAlign = ContentAlignment.MiddleRight,
            };
            _hideAllBtn.FlatAppearance.BorderSize = 0;
            _hideAllBtn.Click += (_, _) =>
            {
                _overlay.Close();
                BeginInvoke(new Action(() =>
                {
                    if (!IsDisposed && Visible)
                        RefreshContent();
                }));
            };
            _overlaysHeader.Controls.Add(_hideAllBtn);
            _overlaysHeader.Controls.Add(_ovCaption);

            _overlaysList = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MaximumSize = new Size(_innerWidth, 0),
                MinimumSize = new Size(_innerWidth, 0),
                Margin = new Padding(0, 0, 0, S(10)),
                Padding = Padding.Empty,
            };

            // Footer bar (Open Editor on left filling space, Exit on right)
            _footer = new Panel
            {
                Width = _innerWidth,
                Height = S(38),
                Margin = new Padding(0, S(4), 0, 0),
            };

            _openEditorBtn = CreateFlatButton("Open Editor ↗", S(200), S(38));
            _openEditorBtn.Dock = DockStyle.Fill;
            _openEditorBtn.BackColor = Color.FromArgb(30, 58, 108);
            _openEditorBtn.ForeColor = Color.FromArgb(224, 242, 254);
            _openEditorBtn.FlatAppearance.BorderColor = Color.FromArgb(59, 130, 246);
            _openEditorBtn.Font = new Font("Segoe UI", 9.2f, FontStyle.Bold);
            _openEditorBtn.Click += (_, _) =>
            {
                Hide();
                _openEditor();
            };

            var spacer = new Panel { Dock = DockStyle.Right, Width = S(8) };

            _exitBtn = CreateFlatButton("Exit", S(94), S(38));
            _exitBtn.Dock = DockStyle.Right;
            _exitBtn.ForeColor = Color.FromArgb(252, 165, 165);
            _exitBtn.Click += (_, _) =>
            {
                Hide();
                _requestExit();
            };

            _footer.Controls.Add(_openEditorBtn);
            _footer.Controls.Add(spacer);
            _footer.Controls.Add(_exitBtn);

            _root.Controls.Add(_headerPanel);
            _root.Controls.Add(_statsLabel);
            _root.Controls.Add(divider);
            _root.Controls.Add(_overlaysHeader);
            _root.Controls.Add(_overlaysList);
            _root.Controls.Add(_footer);

            Controls.Add(_root);

            Deactivate += (_, _) =>
            {
                _onDeactivated();
                if (!Bounds.Contains(Cursor.Position))
                {
                    _leaveCheckTimer.Stop();
                    Hide();
                }
                else
                {
                    _hasEnteredBounds = true;
                    _cursorLeftUtc = null;
                    _leaveCheckTimer.Start();
                }
            };
            VisibleChanged += (_, _) =>
            {
                if (!Visible)
                {
                    _leaveCheckTimer.Stop();
                    _cursorLeftUtc = null;
                }
            };
            KeyDown += (_, e) =>
            {
                if (e.KeyCode == Keys.Escape)
                    Hide();
            };
        }

        private void OnLeaveCheckTick(object? sender, EventArgs e)
        {
            if (!Visible || IsDisposed)
            {
                _leaveCheckTimer.Stop();
                return;
            }

            var now = DateTime.UtcNow;
            if (Bounds.Contains(Cursor.Position))
            {
                _hasEnteredBounds = true;
                _cursorLeftUtc = null;
                return;
            }

            var delayMs = _hasEnteredBounds ? 700 : 2500;
            _cursorLeftUtc ??= _hasEnteredBounds ? now : _shownUtc;
            if ((now - _cursorLeftUtc.Value).TotalMilliseconds >= delayMs)
            {
                _leaveCheckTimer.Stop();
                Hide();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _leaveCheckTimer.Stop();
                _leaveCheckTimer.Dispose();
                _toolTip.Dispose();
            }
            base.Dispose(disposing);
        }

        private int S(int px) => Math.Max(1, (int)Math.Round(px * _dpiScale));

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using var pen = new Pen(Color.FromArgb(62, 75, 98), 1f);
            e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }

        public void RefreshAndShow(Point anchor)
        {
            RefreshContent();
            var wa = Screen.FromPoint(anchor).WorkingArea;
            var x = Math.Clamp(anchor.X - Width / 2, wa.Left + 8, wa.Right - Width - 8);
            var y = Math.Clamp(anchor.Y - Height - 12, wa.Top + 8, wa.Bottom - Height - 8);
            Location = new Point(x, y);
            _shownUtc = DateTime.UtcNow;
            _cursorLeftUtc = null;
            _hasEnteredBounds = Bounds.Contains(Cursor.Position);
            Show();
            Activate();
            _leaveCheckTimer.Start();
        }

        public void RefreshContent()
        {
            SuspendLayout();
            _root.SuspendLayout();

            var ru = IsRu;
            var paused = _engine.IsPaused;
            _statusLabel.Text = paused
                ? (ru ? "⏸ Пауза" : "⏸ Paused")
                : (ru ? "● Работает" : "● Running");
            _statusLabel.BackColor = paused ? Color.FromArgb(69, 44, 16) : Color.FromArgb(15, 58, 44);
            _statusLabel.ForeColor = paused ? Color.FromArgb(251, 191, 36) : Color.FromArgb(110, 231, 183);
            _statusLabel.PerformLayout();
            _statusLabel.Location = new Point(_brandLabel.Right + S(10), Math.Max(0, (_headerPanel.Height - _statusLabel.Height) / 2));

            _pauseBtn.Text = paused ? (ru ? "Пуск" : "Resume") : (ru ? "Пауза" : "Pause");
            _toolTip.SetToolTip(_pauseBtn, paused
                ? (ru ? "Возобновить работу графов" : "Resume flow engine")
                : (ru ? "Приостановить работу графов" : "Pause flow engine"));

            var flowCount = _engine.CurrentWorkspace.Flows.Count(f => f.Enabled);
            var runningCount = _engine.GetRunningNodeIds().Count();
            _statsLabel.Text = ru
                ? $"{flowCount} графов · {runningCount} узлов · 2× клик → редактор"
                : $"{flowCount} flows · {runningCount} nodes · 2× click → editor";

            _ovCaption.Text = ru ? "ОВЕРЛЕИ" : "OVERLAYS";
            _hideAllBtn.Text = ru ? "Скрыть все" : "Hide all";
            _openEditorBtn.Text = ru ? "Открыть редактор ↗" : "Open Editor ↗";
            _exitBtn.Text = ru ? "Выход" : "Exit";

            _overlaysList.Controls.Clear();
            var targets = _overlay.ListTrayTargets();
            var anyOpen = targets.Any(t => t.IsOpen);
            _hideAllBtn.Visible = anyOpen;

            if (targets.Count == 0)
            {
                _overlaysList.Controls.Add(new Label
                {
                    Text = ru ? "Нет настроенных оверлей-панелей" : "No overlay panels configured",
                    Width = _innerWidth,
                    Height = S(26),
                    ForeColor = Color.FromArgb(100, 116, 139),
                    Font = new Font("Segoe UI", 8.8f),
                    TextAlign = ContentAlignment.MiddleLeft,
                });
            }
            else
            {
                var bringTip = ru
                    ? "Показать и поднять окно поверх других окон"
                    : "Show and bring window to front";
                var toggleTip = ru
                    ? "Включить или скрыть это оверлей-окно"
                    : "Turn this overlay window on or off";

                foreach (var target in targets)
                {
                    var row = new Panel
                    {
                        Width = _innerWidth,
                        Height = S(40),
                        Margin = new Padding(0, 0, 0, S(6)),
                        BackColor = target.IsOpen ? Color.FromArgb(22, 42, 66) : Color.FromArgb(28, 33, 43),
                    };

                    var btn = CreateFlatButton(
                        target.IsOpen ? $"↗  {target.Title}" : $"    {target.Title}",
                        _innerWidth - S(58),
                        S(40));
                    btn.Dock = DockStyle.Fill;
                    btn.TextAlign = ContentAlignment.MiddleLeft;
                    btn.Font = new Font("Segoe UI", 9.2f);
                    btn.Padding = new Padding(S(10), 0, S(8), 0);
                    btn.BackColor = row.BackColor;
                    btn.ForeColor = target.IsOpen ? Color.FromArgb(224, 242, 254) : Color.FromArgb(196, 206, 220);
                    btn.FlatAppearance.BorderColor = target.IsOpen ? Color.FromArgb(56, 189, 248) : Color.FromArgb(48, 56, 70);
                    _toolTip.SetToolTip(btn, bringTip);

                    // Left button ALWAYS opens and brings the window to front (never accidentally closes it!)
                    btn.Click += (_, _) =>
                    {
                        _overlay.Open(target.NodeId, target.WindowId, activate: true);
                        BeginInvoke(new Action(() =>
                        {
                            if (!IsDisposed && Visible)
                                RefreshContent();
                        }));
                    };

                    var swHost = new Panel
                    {
                        Dock = DockStyle.Right,
                        Width = S(58),
                        BackColor = row.BackColor,
                        Padding = new Padding(S(4), S(8), S(8), S(8)),
                    };
                    var toggle = new PillToggleSwitch(target.IsOpen)
                    {
                        Dock = DockStyle.Fill,
                        Cursor = Cursors.Hand,
                    };
                    _toolTip.SetToolTip(toggle, toggleTip);
                    toggle.Click += (_, _) =>
                    {
                        _overlay.ToggleWindow(target.WindowId, target.NodeId, activate: false);
                        BeginInvoke(new Action(() =>
                        {
                            if (!IsDisposed && Visible)
                                RefreshContent();
                        }));
                    };
                    swHost.Controls.Add(toggle);

                    row.Controls.Add(btn);
                    row.Controls.Add(swHost);
                    _overlaysList.Controls.Add(row);
                }
            }

            _root.ResumeLayout(true);
            ResumeLayout(true);

            var rootPref = _root.GetPreferredSize(new Size(_innerWidth, 0));
            var totalH = Padding.Vertical + rootPref.Height + S(2);
            ClientSize = new Size(_panelWidth, Math.Max(S(180), totalH));
        }

        private sealed class PillToggleSwitch : Control
        {
            private readonly bool _isOn;

            public PillToggleSwitch(bool isOn)
            {
                _isOn = isOn;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
                BackColor = Color.Transparent;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;

                var h = Math.Max(14, Height - 4);
                var w = Math.Max(h * 2, Width - 4);
                var x = (Width - w) / 2f;
                var y = (Height - h) / 2f;

                using var trackPath = CreateRoundedRect(x, y, w, h, h / 2f);
                var trackColor = _isOn ? Color.FromArgb(16, 185, 129) : Color.FromArgb(60, 70, 86);
                using var trackBrush = new SolidBrush(trackColor);
                e.Graphics.FillPath(trackBrush, trackPath);

                var borderColor = _isOn ? Color.FromArgb(52, 211, 153) : Color.FromArgb(88, 100, 120);
                using var borderPen = new Pen(borderColor, 1f);
                e.Graphics.DrawPath(borderPen, trackPath);

                var pad = 2.5f;
                var knobSize = h - pad * 2f;
                var knobX = _isOn ? (x + w - knobSize - pad) : (x + pad);
                var knobY = y + pad;
                using var knobBrush = new SolidBrush(_isOn ? Color.White : Color.FromArgb(203, 213, 225));
                e.Graphics.FillEllipse(knobBrush, knobX, knobY, knobSize, knobSize);
            }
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
                Font = new Font("Segoe UI", 9f),
                Cursor = Cursors.Hand,
                Margin = Padding.Empty,
                UseCompatibleTextRendering = false,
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
