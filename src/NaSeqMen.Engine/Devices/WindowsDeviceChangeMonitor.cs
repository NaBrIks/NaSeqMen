using System.Runtime.InteropServices;
using NaSeqMen.Core.Devices;

namespace NaSeqMen.Engine.Devices;

/// <summary>
/// Windows hot-plug monitor that listens for filtered <c>WM_DEVICECHANGE</c> interface broadcasts
/// on a dedicated hidden top-level message window and dispatches matching events via <see cref="DeviceChangeHub"/>.
/// </summary>
public sealed class WindowsDeviceChangeMonitor : IDeviceChangeMonitor, IDisposable
{
    private const int WmClose = 0x0010;
    private const int WmDestroy = 0x0002;
    private const int WmDeviceChange = 0x0219;

    private const int DbtDeviceArrival = 0x8000;
    private const int DbtDeviceRemoveComplete = 0x8004;
    private const int DbtDevTypDeviceInterface = 5;
    private const uint DeviceNotifyWindowHandle = 0x00000000;

    private static readonly (Guid ClassGuid, DeviceChangeCategory Category)[] MonitoredInterfaces =
    [
        (new Guid("4D1E55B2-F16F-11CF-88CB-001111000030"), DeviceChangeCategory.Hid),        // GUID_DEVINTERFACE_HID
        (new Guid("884B96C3-56EF-11D1-BC8C-00A0C91405DD"), DeviceChangeCategory.Keyboard),   // GUID_DEVINTERFACE_KEYBOARD
        (new Guid("378DE44C-56EF-11D1-BC8C-00A0C91405DD"), DeviceChangeCategory.Mouse),      // GUID_DEVINTERFACE_MOUSE
        (new Guid("86E0D1E0-8089-11D0-9CE4-08003E301F73"), DeviceChangeCategory.SerialPort), // GUID_DEVINTERFACE_COMPORT
        (new Guid("A5DCBF10-6530-11D2-901F-00C04FB951ED"), DeviceChangeCategory.UsbDevice),  // GUID_DEVINTERFACE_USB_DEVICE
        (new Guid("6994AD04-93EF-11D0-A3CC-00A0C9223196"), DeviceChangeCategory.Audio),      // KSCATEGORY_AUDIO
    ];

    private static readonly Dictionary<Guid, DeviceChangeCategory> CategoryByGuid =
        MonitoredInterfaces.ToDictionary(x => x.ClassGuid, x => x.Category);

    private readonly DeviceChangeHub _hub = new();
    private readonly List<nint> _notificationHandles = [];
    private readonly ManualResetEventSlim _ready = new(false);

    private WndProcDelegate? _wndProcDelegate;
    private Thread? _thread;
    private nint _hwnd;
    private int _disposed;

    public WindowsDeviceChangeMonitor()
    {
        if (!OperatingSystem.IsWindows())
            return;

        _thread = new Thread(MessageLoop)
        {
            IsBackground = true,
            Name = "NaSeqMen.DeviceChangeMonitor",
        };
        _thread.Start();
        _ready.Wait(TimeSpan.FromSeconds(2));
    }

    public IDisposable Subscribe(
        DeviceChangeCategory categories,
        Action<DeviceChangeEvent> handler,
        TimeSpan? debounce = null)
        => _hub.Subscribe(categories, handler, debounce);

    private void MessageLoop()
    {
        if (!OperatingSystem.IsWindows())
        {
            _ready.Set();
            return;
        }

        var className = $"NaSeqMenDeviceMonitor_{Guid.NewGuid():N}";
        var hInstance = GetModuleHandleW(null);
        _wndProcDelegate = WndProc;

        var wc = new WndClassExW
        {
            cbSize = (uint)Marshal.SizeOf<WndClassExW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProcDelegate),
            hInstance = hInstance,
            lpszClassName = className,
        };

        var atom = RegisterClassExW(ref wc);
        if (atom == 0)
        {
            _ready.Set();
            return;
        }

        // Top-level window (hwndParent = 0) is required to receive WM_DEVICECHANGE broadcasts;
        // HWND_MESSAGE windows do not receive system device broadcasts.
        _hwnd = CreateWindowExW(
            0,
            className,
            "NaSeqMen Device Change Monitor",
            0,
            0, 0, 0, 0,
            nint.Zero,
            nint.Zero,
            hInstance,
            nint.Zero);

        if (_hwnd == nint.Zero)
        {
            UnregisterClassW(className, hInstance);
            _ready.Set();
            return;
        }

        try
        {
            foreach (var (guid, _) in MonitoredInterfaces)
            {
                var filter = new DevBroadcastDeviceInterfaceW
                {
                    dbcc_size = Marshal.SizeOf<DevBroadcastDeviceInterfaceW>(),
                    dbcc_devicetype = DbtDevTypDeviceInterface,
                    dbcc_reserved = 0,
                    dbcc_classguid = guid,
                    dbcc_name = '\0',
                };

                var handle = RegisterDeviceNotificationW(_hwnd, ref filter, DeviceNotifyWindowHandle);
                if (handle != nint.Zero)
                    _notificationHandles.Add(handle);
            }

            _ready.Set();

            while (GetMessageW(out var msg, nint.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessageW(ref msg);
            }
        }
        finally
        {
            foreach (var handle in _notificationHandles)
                UnregisterDeviceNotification(handle);
            _notificationHandles.Clear();

            if (_hwnd != nint.Zero)
            {
                DestroyWindow(_hwnd);
                _hwnd = nint.Zero;
            }

            UnregisterClassW(className, hInstance);
        }
    }

    private nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == WmDeviceChange && lParam != nint.Zero)
        {
            var eventCode = unchecked((int)(long)wParam);
            if (eventCode is DbtDeviceArrival or DbtDeviceRemoveComplete)
            {
                var size = Marshal.ReadInt32(lParam, 0);
                var devType = Marshal.ReadInt32(lParam, 4);

                if (devType == DbtDevTypDeviceInterface && size >= 28)
                {
                    var guidBytes = new byte[16];
                    Marshal.Copy(lParam + 12, guidBytes, 0, 16);
                    var classGuid = new Guid(guidBytes);

                    if (CategoryByGuid.TryGetValue(classGuid, out var category))
                    {
                        var devicePath = size > 28 ? Marshal.PtrToStringUni(lParam + 28) : null;
                        var kind = eventCode == DbtDeviceArrival
                            ? DeviceChangeKind.Arrived
                            : DeviceChangeKind.Removed;

                        _hub.Publish(new DeviceChangeEvent(category, kind, devicePath, DateTimeOffset.UtcNow));
                    }
                }
            }
        }
        else if (msg == WmClose)
        {
            DestroyWindow(hwnd);
            return nint.Zero;
        }
        else if (msg == WmDestroy)
        {
            PostQuitMessage(0);
            return nint.Zero;
        }

        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        if (_hwnd != nint.Zero)
            PostMessageW(_hwnd, WmClose, nint.Zero, nint.Zero);

        _thread?.Join(TimeSpan.FromSeconds(2));
        _thread = null;
        _ready.Dispose();
        _hub.Dispose();
    }

    private delegate nint WndProcDelegate(nint hwnd, uint msg, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassExW
    {
        public uint cbSize;
        public uint style;
        public nint lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public nint hInstance;
        public nint hIcon;
        public nint hCursor;
        public nint hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public nint hIconSm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DevBroadcastDeviceInterfaceW
    {
        public int dbcc_size;
        public int dbcc_devicetype;
        public int dbcc_reserved;
        public Guid dbcc_classguid;
        public char dbcc_name;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMsg
    {
        public nint hwnd;
        public uint message;
        public nint wParam;
        public nint lParam;
        public uint time;
        public int ptX;
        public int ptY;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandleW(string? lpModuleName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW([In] ref WndClassExW lpWndClass);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool UnregisterClassW(string lpClassName, nint hInstance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowExW(
        uint dwExStyle,
        string lpClassName,
        string lpWindowName,
        uint dwStyle,
        int x,
        int y,
        int nWidth,
        int nHeight,
        nint hWndParent,
        nint hMenu,
        nint hInstance,
        nint lpParam);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(nint hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool PostMessageW(nint hWnd, uint msg, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int nExitCode);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint DefWindowProcW(nint hWnd, uint msg, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern int GetMessageW(out NativeMsg lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage([In] ref NativeMsg lpMsg);

    [DllImport("user32.dll")]
    private static extern nint DispatchMessageW([In] ref NativeMsg lpMsg);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint RegisterDeviceNotificationW(
        nint hRecipient,
        ref DevBroadcastDeviceInterfaceW notificationFilter,
        uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterDeviceNotification(nint handle);
}
