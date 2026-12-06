// DesktopBouncingBall
// A top-most, per-pixel-alpha floating ball on the desktop.  Pure Win32 + P/Invoke,
// no WinForms / WPF / System.Drawing, so it can be published with Native AOT as a
// small self-contained exe that needs no .NET runtime on the target machine.
//
//   * falls under gravity and bounces off *window frames* (the non-client area of any
//     visible HWND) and off *controls inside windows* (buttons, toolbars, edit boxes...);
//   * a window is treated as a hollow box: its frame is a wall, its client area is open
//     interior, so the ball may be inside a window and bounce around among its HWNDs;
//   * when a window moves and hits the ball, the collision is resolved with momentum
//     conservation (finite window mass, configurable mass ratio);
//   * the frame (title bar included) is never pierceable: the only way into a window is
//     dragging the ball there with the mouse;
//   * mouse-draggable; physics is completely suspended while dragging.
//
// Build:  dotnet publish -c Release      (Native AOT, see build.ps1 / README)

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace BouncingBall
{
    internal static class Native
    {
        public struct RECT { public int Left, Top, Right, Bottom; }
        public struct POINT { public int X, Y; }
        public struct SIZE { public int cx, cy; }
        public struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

        public struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam, lParam;
            public uint time;
            public POINT pt;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct WNDCLASSEX
        {
            public uint cbSize;
            public uint style;
            public IntPtr lpfnWndProc;
            public int cbClsExtra, cbWndExtra;
            public IntPtr hInstance, hIcon, hCursor, hbrBackground;
            public string lpszMenuName, lpszClassName;
            public IntPtr hIconSm;
        }

        public struct BITMAPINFOHEADER
        {
            public uint biSize;
            public int biWidth, biHeight;
            public ushort biPlanes, biBitCount;
            public uint biCompression, biSizeImage;
            public int biXPelsPerMeter, biYPelsPerMeter;
            public uint biClrUsed, biClrImportant;
        }

        public struct RGBQUAD { public byte b, g, r, a; }

        public struct BITMAPINFO
        {
            public BITMAPINFOHEADER bmiHeader;
            public RGBQUAD bmiColors;
        }

        public struct ICONINFO
        {
            [MarshalAs(UnmanagedType.Bool)] public bool fIcon;
            public int xHotspot, yHotspot;
            public IntPtr hbmMask, hbmColor;
        }

        public struct MONITORINFO
        {
            public uint cbSize;
            public RECT rcMonitor, rcWork;
            public uint dwFlags;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct NOTIFYICONDATA
        {
            public int cbSize;
            public IntPtr hWnd;
            public uint uID;
            public uint uFlags;
            public uint uCallbackMessage;
            public IntPtr hIcon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
            public uint dwState, dwStateMask;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
            public uint uVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
            public uint dwInfoFlags;
            public Guid guidItem;
            public IntPtr hBalloonIcon;
        }

        public delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
        public delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, IntPtr rect, IntPtr data);

        // ---------- layered window / gdi ----------
        public const int ULW_ALPHA = 2;
        public const byte AC_SRC_OVER = 0;
        public const byte AC_SRC_ALPHA = 1;
        public const uint DIB_RGB_COLORS = 0;
        public const int BI_RGB = 0;

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize,
            IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);

        [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr hdc);
        [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);
        [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr h);
        [DllImport("gdi32.dll")] public static extern IntPtr GetStockObject(int i);
        [DllImport("gdi32.dll", SetLastError = true)]
        public static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO pbmi, uint usage,
            out IntPtr ppvBits, IntPtr hSection, uint offset);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateBitmap(int w, int h, uint planes, uint bits, IntPtr data);

        // ---------- window management ----------
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr CreateWindowExW(int exStyle, string className, string windowName, int style,
            int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern ushort RegisterClassExW(ref WNDCLASSEX wc);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] public static extern bool DestroyWindow(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int cmd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetMessageW(ref MSG msg, IntPtr hWnd, uint min, uint max);
        [DllImport("user32.dll")] public static extern bool TranslateMessage(ref MSG msg);
        [DllImport("user32.dll")] public static extern IntPtr DispatchMessageW(ref MSG msg);
        [DllImport("user32.dll")] public static extern void PostQuitMessage(int code);
        [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern bool IsDialogMessageW(IntPtr hDlg, ref MSG msg);
        [DllImport("user32.dll")] public static extern UIntPtr SetTimer(IntPtr hWnd, IntPtr id, uint elapse, IntPtr proc);
        [DllImport("user32.dll")] public static extern bool KillTimer(IntPtr hWnd, IntPtr id);
        [DllImport("user32.dll")] public static extern IntPtr SetCapture(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool ReleaseCapture();
        [DllImport("user32.dll")] public static extern bool GetCursorPos(ref POINT pt);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT rc);
        [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr hWnd, out RECT rc);
        [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr hWnd, ref POINT pt);
        [DllImport("user32.dll")] public static extern bool ScreenToClient(IntPtr hWnd, ref POINT pt);
        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc proc, IntPtr lParam);
        [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc proc, IntPtr lParam);
        [DllImport("user32.dll")] public static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc proc, IntPtr data);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFO info);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetClassNameW(IntPtr hWnd, StringBuilder name, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern bool GetWindowTextW(IntPtr hWnd, StringBuilder text, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern bool SetWindowTextW(IntPtr hWnd, string text);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT pt);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, int flags);
        [DllImport("user32.dll")] public static extern int GetSystemMetrics(int index);
        [DllImport("user32.dll")] public static extern bool EnableWindow(IntPtr hWnd, bool enable);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool SetFocus(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr SendMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern uint RegisterWindowMessageW(string name);
        [DllImport("user32.dll")] public static extern IntPtr LoadCursorW(IntPtr instance, IntPtr name);
        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr CreateIconIndirect(ref ICONINFO info);
        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr icon);
        [DllImport("gdi32.dll")] public static extern int GetDeviceCaps(IntPtr hdc, int index);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr CreateMutexW(IntPtr attrs, bool initialOwner, string name);
        [DllImport("kernel32.dll")] public static extern bool ReleaseMutex(IntPtr mutex);
        [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr GetModuleHandleW(string name);

        // ---------- menus ----------
        [DllImport("user32.dll")] public static extern IntPtr CreatePopupMenu();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern bool AppendMenuW(IntPtr menu, uint flags, IntPtr id, string text);
        [DllImport("user32.dll")] public static extern bool DestroyMenu(IntPtr menu);
        [DllImport("user32.dll")] public static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hWnd, IntPtr tpm);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool Shell_NotifyIconW(uint message, ref NOTIFYICONDATA data);

        [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);
        [DllImport("winmm.dll")] public static extern uint timeBeginPeriod(uint ms);
        [DllImport("winmm.dll")] public static extern uint timeEndPeriod(uint ms);

        public static readonly IntPtr HWND_TOPMOST = (IntPtr)(-1);
        public const int SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOACTIVATE = 0x0010, SWP_NOOWNERZORDER = 0x0200;
        public const int DWMWA_CLOAKED = 14;
    }

    /// <summary>
    /// Where the program keeps its files. Portable mode: if a settings.ini sits next to the exe it
    /// wins and every file (settings, log, marker) stays in that folder. Otherwise everything lives
    /// in %APPDATA%\BouncingBall.
    /// </summary>
    internal static class Paths
    {
        private static string _dir;
        private static bool _portable;

        public static string ExeDirectory
        {
            get
            {
                try
                {
                    string p = Environment.ProcessPath;
                    if (!string.IsNullOrEmpty(p))
                    {
                        string d = Path.GetDirectoryName(p);
                        if (!string.IsNullOrEmpty(d)) return d;
                    }
                }
                catch { }
                return AppContext.BaseDirectory;
            }
        }

        private static void Probe()
        {
            if (_dir != null) return;
            string exe = ExeDirectory;
            if (File.Exists(Path.Combine(exe, "settings.ini")))
            {
                _dir = exe;
                _portable = true;
            }
            else
            {
                _dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BouncingBall");
                _portable = false;
            }
        }

        public static bool Portable
        {
            get { Probe(); return _portable; }
        }

        public static string DataDir
        {
            get
            {
                Probe();
                try { Directory.CreateDirectory(_dir); } catch { }
                return _dir;
            }
        }

        /// <summary>Absolute path of a file inside the data directory.</summary>
        public static string InDataDir(string name)
        {
            return Path.Combine(DataDir, name);
        }
    }

    /// <summary>Append-only diagnostics log, next to settings.ini.</summary>
    internal static class Log
    {
        private static readonly object Sync = new object();
        private static string _path;

        private static string Path_
        {
            get
            {
                if (_path == null)
                {
                    _path = Paths.InDataDir("diagnostics.log");
                }
                return _path;
            }
        }

        public static void Write(string text)
        {
            lock (Sync)
            {
                try
                {
                    FileInfo fi = new FileInfo(Path_);
                    if (fi.Exists && fi.Length > 512 * 1024) File.Delete(Path_);
                    File.AppendAllText(Path_, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "  " + text + "\r\n");
                }
                catch { }
            }
        }
    }

    internal static class SettingsStore
    {
        private static string _stamp;   // file identity at the last Load(), used to detect hand edits

        public static string FilePath
        {
            get
            {
                return Paths.InDataDir("settings.ini");
            }
        }

        /// <summary>Create the documented template on first run, so there is always a file to edit.</summary>
        public static void EnsureFile()
        {
            try
            {
                if (File.Exists(FilePath)) return;
                File.WriteAllLines(FilePath, TemplateLines(), new UTF8Encoding(false));
                _stamp = CurrentStamp();
            }
            catch { }
        }

        private static string CurrentStamp()
        {
            try
            {
                FileInfo fi = new FileInfo(FilePath);
                return fi.Exists ? (fi.LastWriteTimeUtc.Ticks.ToString() + ":" + fi.Length.ToString()) : "";
            }
            catch { return ""; }
        }

        public static Dictionary<string, double> Load()
        {
            _stamp = CurrentStamp();
            Dictionary<string, double> map = new Dictionary<string, double>();
            try
            {
                if (File.Exists(FilePath))
                {
                    foreach (string line in File.ReadAllLines(FilePath))
                    {
                        if (line.TrimStart().StartsWith("#", StringComparison.Ordinal)) continue;
                        int eq = line.IndexOf('=');
                        if (eq <= 0) continue;
                        string key = line.Substring(0, eq).Trim();
                        string val = line.Substring(eq + 1).Trim();
                        double d;
                        if (double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) map[key] = d;
                    }
                }
            }
            catch { }
            return map;
        }

        /// <summary>True when settings.ini changed on disk since the last Load().</summary>
        public static bool PollChanged()
        {
            return CurrentStamp() != _stamp;
        }

        /// <summary>
        /// Rewrite a single key in place. Comments and any other hand-edited keys are left alone,
        /// so the program never clobbers values it does not own.
        /// </summary>
        public static void SaveKey(string key, double value)
        {
            try
            {
                List<string> lines = File.Exists(FilePath)
                    ? new List<string>(File.ReadAllLines(FilePath))
                    : new List<string>(TemplateLines());

                bool replaced = false;
                for (int i = 0; i < lines.Count; i++)
                {
                    string line = lines[i];
                    if (line.TrimStart().StartsWith("#", StringComparison.Ordinal)) continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    if (string.Equals(line.Substring(0, eq).Trim(), key, StringComparison.OrdinalIgnoreCase))
                    {
                        lines[i] = key + "=" + Format(value);
                        replaced = true;
                        break;
                    }
                }
                if (!replaced) lines.Add(key + "=" + Format(value));

                File.WriteAllLines(FilePath, lines.ToArray(), new UTF8Encoding(false));
                _stamp = CurrentStamp();
            }
            catch { }
        }

        private static string Format(double value)
        {
            return value.ToString("0.###", CultureInfo.InvariantCulture);
        }

        private static string[] TemplateLines()
        {
            return new string[]
            {
                "# DesktopBouncingBall settings",
                "# gravity: screen pixels per second^2 (980 ~ 9.8 m/s^2 when 100 px = 1 m)",
                "gravity=980",
                "# radius: ball radius in screen pixels",
                "radius=24",
                "# restitution: bounciness of the ball against window frames / controls, 0..1",
                "restitution=0.72",
                "# windowMassRatio: window mass / ball mass, used by the momentum-conserving",
                "# collision. Larger = windows barely slow down when they hit the ball.",
                "windowMassRatio=200",
                "# solidChildArea: child HWNDs (buttons, toolbars, edit boxes) larger than this area",
                "# in px^2 are treated as background canvas and not as solid bumps",
                "solidChildArea=500000"
            };
        }
    }

    /// <summary>Plain Win32 window that owns the ball.  All state is static; there is exactly one ball.</summary>
    internal static class Ball
    {
        // ---------- window styles / messages ----------
        private const int WS_POPUP = unchecked((int)0x80000000);
        private const int WS_VISIBLE = 0x10000000;
        private const int WS_CHILD = 0x40000000;
        private const int WS_EX_LAYERED = 0x00080000;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_TOPMOST = 0x00000008;
        private const int WS_EX_NOACTIVATE = 0x08000000;

        private const uint WM_NCHITTEST = 0x0084;
        private const uint WM_LBUTTONDOWN = 0x0201;
        private const uint WM_LBUTTONUP = 0x0202;
        private const uint WM_MOUSEMOVE = 0x0200;
        private const uint WM_CAPTURECHANGED = 0x0215;
        private const uint WM_MOUSEACTIVATE = 0x0021;
        private const uint WM_TIMER = 0x0113;
        private const uint WM_DESTROY = 0x0002;
        private const uint WM_DISPLAYCHANGE = 0x007E;
        private const uint WM_NULL = 0x0000;
        private const uint WM_APP = 0x8000;
        private const uint WM_TRAY = WM_APP + 1;

        private const int HTTRANSPARENT = -1;
        private const int HTCLIENT = 1;      // NOT 0: 0 is HTNOWHERE, which swallows the click entirely
        private const int MA_NOACTIVATE = 3;

        private const int SW_SHOWNOACTIVATE = 4;
        private const int SW_HIDE = 0;

        // tray icon
        private const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2;
        private const uint NIF_MESSAGE = 0x01, NIF_ICON = 0x02, NIF_TIP = 0x04;
        private const int WM_RBUTTONUP = 0x0205;
        private const int WM_LBUTTONDBLCLK = 0x0203;

        // menu
        private const uint MF_STRING = 0x0000, MF_SEPARATOR = 0x0800, MF_CHECKED = 0x0008;
        private const uint TPM_LEFTALIGN = 0x0000, TPM_TOPALIGN = 0x0000, TPM_RIGHTBUTTON = 0x0002, TPM_RETURNCMD = 0x0100;
        private const int ID_PAUSE = 1001, ID_GRAVITY = 1002, ID_RESET = 1003, ID_ABOUT = 1004, ID_EXIT = 1005;

        // tuning
        private static double _gravity = 980.0;         // screen px / s^2
        private static double _restitution = 0.72;      // ball vs window frames / controls
        private static double _wallRestitution = 0.55;  // ball vs the screen/work-area border
        private static int _radius = 24;                // ball radius, px
        private static double _windowMassRatio = 200.0; // m(window) / m(ball) -> momentum transfer
        private static double _solidChildArea = 500000.0; // px^2, bigger child HWNDs are "background"
        private const int Pad = 2;                      // transparent margin around the ball in the bitmap
        private const double Friction = 0.995;

        // physics state (screen coordinates, pixels, seconds)
        private static double _bx, _by;
        private static double _vx, _vy;
        private static bool _paused;
        private static bool _dragging;
        private static bool _dirty;
        private static int _tickCount;
        private static int _lastObstacleCount;
        private static bool _watchdogFired;
        private static readonly Stopwatch _clock = Stopwatch.StartNew();
        private static double _lastTick;

        // drag bookkeeping
        private static double _dragOffX, _dragOffY;
        private static readonly List<double> _sTimes = new List<double>();
        private static readonly List<Native.POINT> _sPoints = new List<Native.POINT>();

        // shell
        private static IntPtr _hwnd = IntPtr.Zero;
        private static IntPtr _screenDc, _memDc, _hBmp, _bits;
        private static int _surfaceSize;
        private static IntPtr _trayIcon = IntPtr.Zero;
        private static IntPtr _mutex = IntPtr.Zero;
        private static bool _shutdownDone;
        private static bool _started;
        private static IntPtr _maskBitmap = IntPtr.Zero;
        private static IntPtr _trayColorBitmap = IntPtr.Zero;
        private static uint _taskbarCreatedMsg;
        private static Native.WndProcDelegate _wndProc;   // keep the delegate alive
        private static string _className = "DesktopBouncingBallWnd";

        // monitor cache
        private static readonly List<Native.RECT> _monitorWork = new List<Native.RECT>();
        private static long _monitorsStampMs;

        // per-HWND motion tracking, used for momentum-conserving collisions
        private sealed class Motion
        {
            public Native.RECT Rect;
            public long Ms;
            public double Vx, Vy;
        }
        private static readonly Dictionary<IntPtr, Motion> _motion = new Dictionary<IntPtr, Motion>();

        /// <summary>One solid piece: a window frame band (wall) or a control rectangle (bump).</summary>
        private sealed class Obstacle
        {
            public Native.RECT Rc;
            public double Vx, Vy;     // screen velocity of the body that owns this rect
            public bool Wall;         // window frame band
            public IntPtr Hwnd;
        }

        private static readonly string[] BlacklistedClasses = new string[]
        {
            "Progman",                     // desktop
            "WorkerW",                     // desktop / wallpaper host
            "TaskListThumbnailWnd",        // alt-tab thumbnails
            "Windows.UI.Core.CoreWindow",  // hidden UWP shell cores
            "IME",
            "MSCTFIME UI",
            "GDI+ Hook Window Class",
            "ForegroundStaging",
            "MultitaskingViewFrame",
            "ToolTip20",
            "tooltips_class32"
        };

        // =====================================================================
        //  start-up / shutdown
        // =====================================================================
        public static bool Start()
        {
            // single instance: two balls fighting over the same pixels is never what you want
            _mutex = Native.CreateMutexW(IntPtr.Zero, false, "Local\\DesktopBouncingBall_SingleInstance");
            if (_mutex == IntPtr.Zero || Marshal.GetLastWin32Error() == 183 /* ERROR_ALREADY_EXISTS */)
            {
                Log.Write("SECOND INSTANCE DETECTED, exiting.");
                Native.MessageBoxW(IntPtr.Zero, "桌面弹球已经在运行了。\r\n请使用托盘图标操作它。",
                    "桌面弹球", 0x00000040 /* MB_ICONINFORMATION */);
                return false;
            }

            SettingsStore.EnsureFile();
            ApplySettings(SettingsStore.Load(), false);

            _wndProc = WndProc;
            Native.WNDCLASSEX wc = new Native.WNDCLASSEX();
            wc.cbSize = (uint)Marshal.SizeOf<Native.WNDCLASSEX>();
            wc.style = 0;
            wc.lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc);
            wc.hInstance = Native.GetModuleHandleW(null);
            wc.hCursor = Native.LoadCursorW(IntPtr.Zero, (IntPtr)32512);  // IDC_ARROW
            wc.lpszClassName = _className;
            ushort atom = Native.RegisterClassExW(ref wc);
            if (atom == 0)
            {
                Log.Write("REGISTERCLASS FAILED err=" + Marshal.GetLastWin32Error());
                return false;
            }

            _taskbarCreatedMsg = Native.RegisterWindowMessageW("TaskbarCreated");

            int d = _radius * 2 + Pad * 2;
            _hwnd = Native.CreateWindowExW(
                WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_TOPMOST | WS_EX_NOACTIVATE,
                _className, "DesktopBouncingBall", WS_POPUP, 0, 0, d, d,
                IntPtr.Zero, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
            if (_hwnd == IntPtr.Zero)
            {
                Log.Write("CREATEWINDOW FAILED err=" + Marshal.GetLastWin32Error());
                return false;
            }

            RefreshMonitors(true);
            Native.RECT mon = MonitorBounds();
            _bx = mon.Left + (mon.Right - mon.Left) / 2.0;
            _by = mon.Top + 120.0;

            BuildSurface();
            InitTray();

            Log.Write("START  virtualScreen=" + VirtualScreenText()
                + "  workArea=" + RcText(mon)
                + "  monitors=" + _monitorWork.Count
                + "  radius=" + _radius + " g=" + _gravity + " mRatio=" + _windowMassRatio
                + " dpi=" + DpiScale());
            Log.Write("DATA DIR: " + Paths.DataDir + "  (" + (Paths.Portable ? "portable" : "roaming") + ")");
            Log.Write("PREVIOUS RUN: " + LastRunMarker());

            ApplyWindow();
            Native.ShowWindow(_hwnd, SW_SHOWNOACTIVATE);

            Log.Write("AFTER-FIRST-DRAW " + DescribeState());

            _lastTick = _clock.Elapsed.TotalSeconds;
            Native.timeBeginPeriod(1);
            Native.SetTimer(_hwnd, (IntPtr)1, 8, IntPtr.Zero);   // 8 ms physics tick
            _started = true;
            return true;
        }

        /// <summary>
        /// Apply values from settings.ini. Called at start-up and again whenever the file changes on
        /// disk, so hand-editing settings.ini takes effect without restarting.
        /// </summary>
        private static void ApplySettings(Dictionary<string, double> cfg, bool allowRebuild)
        {
            bool radiusChanged = false;

            if (cfg.ContainsKey("radius"))
            {
                int r = (int)Clamp(cfg["radius"], 8.0, 200.0);
                if (r != _radius) { _radius = r; radiusChanged = true; }
            }
            if (cfg.ContainsKey("gravity")) _gravity = Clamp(cfg["gravity"], 1.0, 50000.0);
            if (cfg.ContainsKey("restitution")) _restitution = Clamp(cfg["restitution"], 0.0, 1.0);
            if (cfg.ContainsKey("windowMassRatio")) _windowMassRatio = Clamp(cfg["windowMassRatio"], 1.0, 100000.0);
            if (cfg.ContainsKey("solidChildArea")) _solidChildArea = Clamp(cfg["solidChildArea"], 0.0, 100000000.0);

            if (allowRebuild && radiusChanged && _hwnd != IntPtr.Zero)
            {
                BuildSurface();
                ApplyWindow();
                Log.Write("RADIUS CHANGED -> " + _radius + " px, surface rebuilt");
            }
        }

        /// <summary>Orderly teardown; safe to call twice (WM_DESTROY does it while the window still exists).</summary>
        public static void Shutdown()
        {
            if (_shutdownDone) return;
            _shutdownDone = true;

            // never let a rejected second instance touch the first instance's settings / marker
            if (!_started) return;

            Log.Write("FORM-CLOSING " + DescribeState());
            WriteRunMarker(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " clean close (tray/AI closed the window)");
            Native.KillTimer(_hwnd, (IntPtr)1);
            Native.timeEndPeriod(1);
            InitTray_Destroy();
        }

        private static void ReleaseGraphics()
        {
            if (_memDc != IntPtr.Zero) { Native.DeleteDC(_memDc); _memDc = IntPtr.Zero; }
            if (_hBmp != IntPtr.Zero) { Native.DeleteObject(_hBmp); _hBmp = IntPtr.Zero; _bits = IntPtr.Zero; }
            if (_screenDc != IntPtr.Zero) { Native.ReleaseDC(IntPtr.Zero, _screenDc); _screenDc = IntPtr.Zero; }
        }

        public static void Stop()
        {
            Shutdown();
            ReleaseGraphics();
            if (_mutex != IntPtr.Zero) { Native.ReleaseMutex(_mutex); Native.CloseHandle(_mutex); _mutex = IntPtr.Zero; }
        }

        private static string LastRunMarker()
        {
            string path = Paths.InDataDir("run.marker");
            try
            {
                if (File.Exists(path)) return File.ReadAllText(path).Trim();
            }
            catch { }
            return "(none)";
        }

        public static void MarkStart()
        {
            WriteRunMarker("started at " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
                + " / pid " + Process.GetCurrentProcess().Id);
        }

        private static void WriteRunMarker(string text)
        {
            string path = Paths.InDataDir("run.marker");
            try { File.WriteAllText(path, text); }
            catch { }
        }

        // =====================================================================
        //  window procedure
        // =====================================================================
        private static IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                switch (msg)
                {
                    case WM_NCHITTEST:
                        {
                            int packed = unchecked((int)(long)lParam);
                            Native.POINT p = new Native.POINT();
                            p.X = (short)(packed & 0xFFFF);
                            p.Y = (short)((packed >> 16) & 0xFFFF);
                            Native.ScreenToClient(hWnd, ref p);
                            double dx = p.X - (_radius + Pad);
                            double dy = p.Y - (_radius + Pad);
                            if (dx * dx + dy * dy > (double)_radius * _radius) return (IntPtr)HTTRANSPARENT;
                            return (IntPtr)HTCLIENT;
                        }

                    case WM_MOUSEACTIVATE:
                        return (IntPtr)MA_NOACTIVATE;

                    case WM_LBUTTONDOWN:
                        OnMouseDown();
                        return IntPtr.Zero;

                    case WM_MOUSEMOVE:
                        if (_dragging) OnMouseMove();
                        return IntPtr.Zero;

                    case WM_LBUTTONUP:
                        if (_dragging) OnMouseUp();
                        return IntPtr.Zero;

                    case WM_CAPTURECHANGED:
                        if (_dragging)
                        {
                            Log.Write("CAPTURE LOST while dragging");
                            OnMouseUp();
                        }
                        return IntPtr.Zero;

                    case WM_TIMER:
                        if ((long)wParam == 1) OnTick();
                        return IntPtr.Zero;

                    case WM_DISPLAYCHANGE:
                        RefreshMonitors(true);
                        Log.Write("DISPLAYCHANGE " + DescribeState());
                        return IntPtr.Zero;

                    case WM_TRAY:
                        {
                            int evt = unchecked((int)(long)lParam);
                            if (evt == WM_RBUTTONUP) ShowTrayMenu();
                            else if (evt == WM_LBUTTONDBLCLK) TogglePause();
                            return IntPtr.Zero;
                        }

                    case WM_DESTROY:
                        Shutdown();
                        Native.PostQuitMessage(0);
                        return IntPtr.Zero;
                }

                if (_taskbarCreatedMsg != 0 && msg == _taskbarCreatedMsg)
                {
                    // explorer.exe restarted: the tray icon is gone, put it back
                    InitTray_Create();
                    return IntPtr.Zero;
                }
            }
            catch (Exception ex)
            {
                Log.Write("WNDPROC-EXCEPTION msg=0x" + msg.ToString("X4") + " " + ex.ToString().Replace("\r\n", " | "));
            }

            return Native.DefWindowProcW(hWnd, msg, wParam, lParam);
        }

        // =====================================================================
        //  rendering (pure managed pixel maths -> 32bpp premultiplied DIB)
        // =====================================================================
        private static unsafe void BuildSurface()
        {
            int d = _radius * 2 + Pad * 2;

            if (_memDc != IntPtr.Zero) Native.DeleteDC(_memDc);
            if (_hBmp != IntPtr.Zero) Native.DeleteObject(_hBmp);
            _memDc = IntPtr.Zero; _hBmp = IntPtr.Zero; _bits = IntPtr.Zero;

            Native.BITMAPINFO bmi = new Native.BITMAPINFO();
            bmi.bmiHeader.biSize = (uint)Marshal.SizeOf<Native.BITMAPINFOHEADER>();
            bmi.bmiHeader.biWidth = d;
            bmi.bmiHeader.biHeight = -d;          // top-down
            bmi.bmiHeader.biPlanes = 1;
            bmi.bmiHeader.biBitCount = 32;
            bmi.bmiHeader.biCompression = (uint)Native.BI_RGB;

            if (_screenDc == IntPtr.Zero) _screenDc = Native.GetDC(IntPtr.Zero);
            _memDc = Native.CreateCompatibleDC(_screenDc);            _hBmp = Native.CreateDIBSection(_screenDc, ref bmi, Native.DIB_RGB_COLORS, out _bits, IntPtr.Zero, 0);
            if (_bits == IntPtr.Zero)
            {
                Log.Write("CREATEDIBSECTION FAILED err=" + Marshal.GetLastWin32Error());
                return;
            }
            Native.SelectObject(_memDc, _hBmp);
            _surfaceSize = d;

            RenderBall(d, _radius, Pad);
        }

        /// <summary>Shaded sphere with a soft drop shadow, written straight into the layered bitmap.</summary>
        private static unsafe void RenderBall(int d, int radius, int pad)
        {
            byte* px = (byte*)_bits;
            if (px == null) return;

            double cx = pad + radius;
            double cy = pad + radius;

            // light direction and half vector for the specular term
            double lx = -0.42, ly = -0.55, lz = 0.72;
            double ln = Math.Sqrt(lx * lx + ly * ly + lz * lz);
            lx /= ln; ly /= ln; lz /= ln;
            double hx = lx, hy = ly, hz = lz + 1.0;
            double hn = Math.Sqrt(hx * hx + hy * hy + hz * hz);
            hx /= hn; hy /= hn; hz /= hn;

            for (int y = 0; y < d; y++)
            {
                for (int x = 0; x < d; x++)
                {
                    double dxp = x + 0.5 - cx;
                    double dyp = y + 0.5 - cy;
                    double dist = Math.Sqrt(dxp * dxp + dyp * dyp);

                    // soft ellipse shadow sitting under the ball
                    double sx = dxp / (radius * 0.95);
                    double sy = (dyp - radius * 1.02) / (radius * 0.30);
                    double sh = 1.0 - (sx * sx + sy * sy);
                    double shadowA = sh > 0 ? 0.26 * Math.Pow(sh, 1.4) : 0.0;

                    double a = 0, rr = 0, gg = 0, bb = 0;
                    if (dist <= radius + 0.5)
                    {
                        double aa = radius + 0.5 - dist;
                        if (aa > 1.0) aa = 1.0;
                        if (aa > 0)
                        {
                            double nx = dxp / radius;
                            double ny = dyp / radius;
                            double nz2 = 1.0 - nx * nx - ny * ny;
                            if (nz2 < 0) nz2 = 0;
                            double nz = Math.Sqrt(nz2);

                            double diff = nx * lx + ny * ly + nz * lz;
                            if (diff < 0) diff = 0; else if (diff > 1) diff = 1;
                            double t = Math.Pow(diff, 0.85);

                            rr = 14 + (150 - 14) * t;
                            gg = 52 + (215 - 52) * t;
                            bb = 120 + (255 - 120) * t;

                            double sp = nx * hx + ny * hy + nz * hz;
                            if (sp < 0) sp = 0; else if (sp > 1) sp = 1;
                            double spec = Math.Pow(sp, 30) * 220;
                            rr += spec; gg += spec; bb += spec;

                            double rim = Math.Pow(1 - nz, 4) * 0.5;
                            rr += 26 * rim; gg += 58 * rim; bb += 92 * rim;

                            a = aa;
                        }
                    }

                    if (rr > 255) rr = 255;
                    if (gg > 255) gg = 255;
                    if (bb > 255) bb = 255;

                    double fa = a + shadowA * (1 - a);
                    if (fa > 1) fa = 1;
                    // premultiplied BGRA
                    px[0] = (byte)(bb * a + 24 * shadowA * (1 - a));
                    px[1] = (byte)(gg * a + 8 * shadowA * (1 - a));
                    px[2] = (byte)(rr * a);
                    px[3] = (byte)(fa * 255);
                    px += 4;
                }
            }
        }

        /// <summary>Push the current ball bitmap to the layered window at the current position.</summary>
        private static void ApplyWindow()
        {
            if (_surfaceSize <= 0) return;

            Native.POINT dst = new Native.POINT();
            dst.X = (int)Math.Round(_bx - _radius - Pad);
            dst.Y = (int)Math.Round(_by - _radius - Pad);

            Native.SIZE size = new Native.SIZE();
            size.cx = _surfaceSize;
            size.cy = _surfaceSize;

            Native.POINT src = new Native.POINT();
            src.X = 0; src.Y = 0;

            Native.BLENDFUNCTION blend = new Native.BLENDFUNCTION();
            blend.BlendOp = Native.AC_SRC_OVER;
            blend.BlendFlags = 0;
            blend.SourceConstantAlpha = 255;
            blend.AlphaFormat = Native.AC_SRC_ALPHA;

            if (!Native.UpdateLayeredWindow(_hwnd, _screenDc, ref dst, ref size, _memDc, ref src, 0, ref blend, Native.ULW_ALPHA))
                Log.Write("UPDATELAYEREDWINDOW FAILED err=" + Marshal.GetLastWin32Error());
        }

        // =====================================================================
        //  tray icon / menu
        // =====================================================================
        private static void InitTray()
        {
            InitTray_Create();
        }

        private static unsafe void InitTray_Create()
        {
            if (_trayIcon == IntPtr.Zero)
            {
                int d = 32;
                Native.BITMAPINFO bmi = new Native.BITMAPINFO();
                bmi.bmiHeader.biSize = (uint)Marshal.SizeOf<Native.BITMAPINFOHEADER>();
                bmi.bmiHeader.biWidth = d;
                bmi.bmiHeader.biHeight = -d;
                bmi.bmiHeader.biPlanes = 1;
                bmi.bmiHeader.biBitCount = 32;
                bmi.bmiHeader.biCompression = (uint)Native.BI_RGB;

                IntPtr bits;
                IntPtr screenDc = Native.GetDC(IntPtr.Zero);
                _trayColorBitmap = Native.CreateDIBSection(screenDc, ref bmi, Native.DIB_RGB_COLORS, out bits, IntPtr.Zero, 0);
                Native.ReleaseDC(IntPtr.Zero, screenDc);

                if (_trayColorBitmap != IntPtr.Zero && bits != IntPtr.Zero)
                {
                    byte* px = (byte*)bits;
                    for (int i = 0; i < d * d; i++) { px[0] = 0; px[1] = 0; px[2] = 0; px[3] = 0; px += 4; }

                    // reuse the ball shader into a temporary window-sized buffer, then scale-free copy:
                    // simplest is to render a small ball with the same routine into this DIB by
                    // temporarily swapping the target pointer.
                    IntPtr saveBits = _bits;
                    int saveSize = _surfaceSize;
                    _bits = bits;
                    _surfaceSize = d;
                    RenderBall(d, 13, 3);
                    _bits = saveBits;
                    _surfaceSize = saveSize;

                    _maskBitmap = Native.CreateBitmap(d, d, 1, 1, IntPtr.Zero);

                    Native.ICONINFO info = new Native.ICONINFO();
                    info.fIcon = true;
                    info.hbmColor = _trayColorBitmap;
                    info.hbmMask = _maskBitmap;
                    _trayIcon = Native.CreateIconIndirect(ref info);
                }
                if (_trayIcon == IntPtr.Zero)
                    Log.Write("TRAY ICON CREATION FAILED err=" + Marshal.GetLastWin32Error());
            }

            Native.NOTIFYICONDATA data = NewTrayData();
            data.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP;
            data.uCallbackMessage = WM_TRAY;
            data.hIcon = _trayIcon;
            data.szTip = TrayTip();
            if (!Native.Shell_NotifyIconW(NIM_ADD, ref data))
            {
                Log.Write("SHELL_NOTIFYICON ADD FAILED err=" + Marshal.GetLastWin32Error());
                // second chance: maybe it was already there from an earlier run
                Native.Shell_NotifyIconW(NIM_MODIFY, ref data);
            }
        }

        private static void InitTray_Destroy()
        {
            if (_hwnd != IntPtr.Zero)
            {
                Native.NOTIFYICONDATA data = NewTrayData();
                Native.Shell_NotifyIconW(NIM_DELETE, ref data);
            }
            if (_trayIcon != IntPtr.Zero) { Native.DestroyIcon(_trayIcon); _trayIcon = IntPtr.Zero; }
            if (_trayColorBitmap != IntPtr.Zero) { Native.DeleteObject(_trayColorBitmap); _trayColorBitmap = IntPtr.Zero; }
            if (_maskBitmap != IntPtr.Zero) { Native.DeleteObject(_maskBitmap); _maskBitmap = IntPtr.Zero; }
        }

        private static Native.NOTIFYICONDATA NewTrayData()
        {
            Native.NOTIFYICONDATA data = new Native.NOTIFYICONDATA();
            data.cbSize = Marshal.SizeOf<Native.NOTIFYICONDATA>();
            data.hWnd = _hwnd;
            data.uID = 1;
            return data;
        }

        private static string TrayTip()
        {
            return _paused ? "桌面弹球（已暂停）" : "桌面弹球";
        }

        private static void UpdateTrayTip()
        {
            Native.NOTIFYICONDATA data = NewTrayData();
            data.uFlags = NIF_TIP;
            data.szTip = TrayTip();
            Native.Shell_NotifyIconW(NIM_MODIFY, ref data);
        }

        private static void ShowTrayMenu()
        {
            IntPtr menu = Native.CreatePopupMenu();
            Native.AppendMenuW(menu, MF_STRING | (_paused ? MF_CHECKED : 0), (IntPtr)ID_PAUSE, _paused ? "继续" : "暂停");
            Native.AppendMenuW(menu, MF_STRING, (IntPtr)ID_GRAVITY, "重力设置…");
            Native.AppendMenuW(menu, MF_STRING, (IntPtr)ID_RESET, "重置位置");
            Native.AppendMenuW(menu, MF_SEPARATOR, IntPtr.Zero, null);
            Native.AppendMenuW(menu, MF_STRING, (IntPtr)ID_ABOUT, "关于");
            Native.AppendMenuW(menu, MF_STRING, (IntPtr)ID_EXIT, "退出");

            Native.POINT pt = new Native.POINT();
            Native.GetCursorPos(ref pt);

            // required so the menu closes when the user clicks elsewhere
            Native.SetForegroundWindow(_hwnd);
            int cmd = Native.TrackPopupMenuEx(menu, TPM_LEFTALIGN | TPM_TOPALIGN | TPM_RIGHTBUTTON | TPM_RETURNCMD,
                pt.X, pt.Y, _hwnd, IntPtr.Zero);
            Native.PostMessageW(_hwnd, WM_NULL, IntPtr.Zero, IntPtr.Zero);
            Native.DestroyMenu(menu);

            switch (cmd)
            {
                case ID_PAUSE: TogglePause(); break;
                case ID_GRAVITY: EditGravity(); break;
                case ID_RESET: ResetPosition(); break;
                case ID_ABOUT: ShowAbout(); break;
                case ID_EXIT: Native.DestroyWindow(_hwnd); break;
            }
        }

        private static void TogglePause()
        {
            _paused = !_paused;
            _vx = 0; _vy = 0;
            UpdateTrayTip();
        }

        private static void ResetPosition()
        {
            Native.RECT mon = MonitorBounds();
            _bx = mon.Left + (mon.Right - mon.Left) / 2.0;
            _by = mon.Top + 120.0;
            _vx = 0; _vy = 0;
            ApplyWindow();
        }

        private static void EditGravity()
        {
            double value;
            if (GravityDialog.Show(_hwnd, _gravity, out value))
            {
                _gravity = value;
                SettingsStore.SaveKey("gravity", _gravity);
                Log.Write("GRAVITY SET TO " + _gravity);
            }
        }

        private static void ShowAbout()
        {
            Native.MessageBoxW(_hwnd,
                "DesktopBouncingBall\n\n"
                + "球可以进到窗口内部，与窗口边框（非客户区）和窗口内的控件（按钮/工具栏/输入框等）碰撞；\n"
                + "窗口边框（含标题栏上边缘）是不可穿透的墙，球只能靠鼠标把它拖进窗口；\n"
                + "窗口被拖动撞到球时按动量守恒传递速度（窗口质量比 " + _windowMassRatio.ToString("0.#") + "）。\n\n"
                + "当前参数：g = " + _gravity.ToString("0.###") + " px/s²，半径 " + _radius + " px，弹性 "
                + _restitution.ToString("0.##") + "\n配置文件：" + SettingsStore.FilePath,
                "关于", 0x00000040 /* MB_ICONINFORMATION */);
        }

        // =====================================================================
        //  input: drag = no physics updates
        // =====================================================================
        private static void OnMouseDown()
        {
            Native.POINT p = new Native.POINT();
            if (!Native.GetCursorPos(ref p)) return;

            _dragOffX = _bx - p.X;
            _dragOffY = _by - p.Y;
            _dragging = true;
            _vx = 0; _vy = 0;
            _sTimes.Clear(); _sPoints.Clear();
            AddSample(p);
            Native.SetCapture(_hwnd);
        }

        private static void OnMouseMove()
        {
            Native.POINT p = new Native.POINT();
            if (!Native.GetCursorPos(ref p)) return;

            _bx = p.X + _dragOffX;
            _by = p.Y + _dragOffY;

            Native.RECT mon = MonitorBounds();
            _bx = Clamp(_bx, mon.Left + _radius, mon.Right - _radius);
            _by = Clamp(_by, mon.Top + _radius, mon.Bottom - _radius);

            AddSample(p);
            ApplyWindow();   // dragging updates position only, physics is skipped in OnTick
        }

        private static void OnMouseUp()
        {
            _dragging = false;
            Native.ReleaseCapture();

            double now = _clock.Elapsed.TotalSeconds;
            int i = 0;
            while (i < _sTimes.Count - 1 && now - _sTimes[i] > 0.1) i++;
            if (_sTimes.Count > 1 && i < _sTimes.Count - 1)
            {
                double dt = _sTimes[_sTimes.Count - 1] - _sTimes[i];
                if (dt > 0.004)
                {
                    double svx = (_sPoints[_sPoints.Count - 1].X - _sPoints[i].X) / dt;
                    double svy = (_sPoints[_sPoints.Count - 1].Y - _sPoints[i].Y) / dt;
                    double sp = Math.Sqrt(svx * svx + svy * svy);
                    double max = 2500.0;
                    if (sp > max) { svx = svx / sp * max; svy = svy / sp * max; }
                    _vx = svx; _vy = svy;
                }
            }
            _lastTick = _clock.Elapsed.TotalSeconds;
        }

        private static void AddSample(Native.POINT p)
        {
            _sTimes.Add(_clock.Elapsed.TotalSeconds);
            _sPoints.Add(p);
            while (_sTimes.Count > 16)
            {
                _sTimes.RemoveAt(0);
                _sPoints.RemoveAt(0);
            }
        }

        // =====================================================================
        //  main loop
        // =====================================================================
        private static void OnTick()
        {
            double now = _clock.Elapsed.TotalSeconds;
            double dt = now - _lastTick;
            _lastTick = now;
            if (dt <= 0) return;
            if (dt > 0.05) dt = 0.05;   // ignore long stalls (modal dialog, sleep...)

            try
            {
                if (!_dragging && !_paused) Step(dt);

                if (_dirty)
                {
                    ApplyWindow();
                    _dirty = false;
                }

                CheckBallOnScreen();

                _tickCount++;

                if (_tickCount % 30 == 0 && SettingsStore.PollChanged())
                {
                    Dictionary<string, double> cfg = SettingsStore.Load();
                    ApplySettings(cfg, true);
                    Log.Write("SETTINGS RELOADED g=" + _gravity + " radius=" + _radius
                        + " e=" + _restitution + " mRatio=" + _windowMassRatio + " childArea=" + _solidChildArea);
                }

                if (_tickCount % 60 == 0) Log.Write("TICK " + DescribeState());
            }
            catch (Exception ex)
            {
                Log.Write("TICK-EXCEPTION " + ex.ToString().Replace("\r\n", " | "));
                _tickCount = 5;
            }
        }

        private static string DescribeState()
        {
            Native.RECT wr;
            Native.GetWindowRect(_hwnd, out wr);
            Native.RECT mon = MonitorBounds();

            Native.POINT pt = CenterPoint();
            IntPtr atCenter = Native.WindowFromPoint(pt);
            string atCenterName = (atCenter == _hwnd) ? "SELF" : ("0x" + atCenter.ToInt64().ToString("X") + ":" + GetClassName(atCenter));

            return "ball=" + _bx.ToString("0.0") + "," + _by.ToString("0.0")
                + " v=" + _vx.ToString("0.0") + "," + _vy.ToString("0.0")
                + " winRect=" + wr.Left + "," + wr.Top + "," + wr.Right + "," + wr.Bottom
                + " mon=" + RcText(mon)
                + " atCenter=" + atCenterName
                + " obstacles=" + _lastObstacleCount
                + " visible=" + Native.IsWindowVisible(_hwnd) + " paused=" + _paused + " drag=" + _dragging;
        }

        /// <summary>Keep the ball on screen; keep it above the taskbar's z-order.</summary>
        private static void CheckBallOnScreen()
        {
            if (_tickCount % 60 == 0)
            {
                Native.POINT c = CenterPoint();
                IntPtr before = Native.WindowFromPoint(c);
                Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0,
                    Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER);
                if (before != _hwnd && before != IntPtr.Zero)
                    Log.Write("ZORDER: center was covered by " + GetClassName(before) + ", re-asserted topmost");
            }

            Native.RECT wr;
            if (!Native.GetWindowRect(_hwnd, out wr)) return;

            int vx = Native.GetSystemMetrics(76), vy = Native.GetSystemMetrics(77);   // SM_XVIRTUALSCREEN, SM_YVIRTUALSCREEN
            int vw = Native.GetSystemMetrics(78), vh = Native.GetSystemMetrics(79);   // SM_CXVIRTUALSCREEN, SM_CYVIRTUALSCREEN
            bool onScreen = wr.Right > vx + 2 && wr.Left < vx + vw - 2
                         && wr.Bottom > vy + 2 && wr.Top < vy + vh - 2;

            if (double.IsNaN(_bx) || double.IsNaN(_by) || double.IsInfinity(_bx) || double.IsInfinity(_by))
            {
                Log.Write("WATCHDOG: non-finite position, resetting. " + DescribeState());
                ResetPosition();
                return;
            }

            if (!onScreen)
            {
                if (!_watchdogFired) Log.Write("WATCHDOG: window off virtual screen, resetting. " + DescribeState());
                _watchdogFired = true;
                ResetPosition();
            }
            else if (_watchdogFired)
            {
                Log.Write("WATCHDOG: back on screen.");
                _watchdogFired = false;
            }
        }

        private static void Step(double dt)
        {
            double speed = Math.Sqrt(_vx * _vx + _vy * _vy);
            double reach = speed * dt + _radius + 32.0;
            Native.RECT mon = MonitorBounds();
            List<Obstacle> obstacles = CollectObstacles(reach, mon);
            _lastObstacleCount = obstacles.Count;

            int steps = (int)Math.Ceiling(dt / 0.004);
            if (steps < 1) steps = 1;
            if (steps > 40) steps = 40;
            double h = dt / steps;

            for (int s = 0; s < steps; s++)
            {
                _vy += _gravity * h;
                _bx += _vx * h;
                _by += _vy * h;
                ResolveCollisions(obstacles, mon);
                ClampToMonitor(mon);
            }
            _dirty = true;
        }

        // =====================================================================
        //  collision
        // =====================================================================
        private static void ResolveCollisions(List<Obstacle> obstacles, Native.RECT mon)
        {
            double r = _radius;
            for (int pass = 0; pass < 2; pass++)
            {
                bool any = false;
                for (int i = 0; i < obstacles.Count; i++)
                {
                    Obstacle ob = obstacles[i];
                    Native.RECT rc = ob.Rc;
                    double cx = Clamp(_bx, rc.Left, rc.Right);
                    double cy = Clamp(_by, rc.Top, rc.Bottom);
                    double dx = _bx - cx;
                    double dy = _by - cy;
                    double d2 = dx * dx + dy * dy;
                    if (d2 >= r * r) continue;
                    any = true;

                    double nx, ny, pen;
                    if (d2 > 1e-6)
                    {
                        double d = Math.Sqrt(d2);
                        nx = dx / d;
                        ny = dy / d;
                        pen = r - d;
                    }
                    else
                    {
                        // centre is inside the solid: escape through the nearest face that stays on screen
                        double toLeft = _bx - (rc.Left - r);
                        double toRight = (rc.Right + r) - _bx;
                        double toTop = _by - (rc.Top - r);
                        double toBottom = (rc.Bottom + r) - _by;
                        double best = double.MaxValue;
                        nx = 0; ny = 0;
                        if (toLeft < best && _bx - toLeft >= mon.Left + r - 1) { best = toLeft; nx = -1; ny = 0; }
                        if (toRight < best && _bx + toRight <= mon.Right - r + 1) { best = toRight; nx = 1; ny = 0; }
                        if (toTop < best && _by - toTop >= mon.Top + r - 1) { best = toTop; nx = 0; ny = -1; }
                        if (toBottom < best && _by + toBottom <= mon.Bottom - r + 1) { best = toBottom; nx = 0; ny = 1; }
                        if (nx == 0 && ny == 0) continue;   // nowhere to go, ignore
                        pen = best + 0.01;
                    }

                    double vnBall = _vx * nx + _vy * ny;
                    double vnWin = ob.Vx * nx + ob.Vy * ny;

                    // Window frames (title bar included) are NOT pierceable: no matter how fast the ball
                    // is, it bounces off. The only way into a window is dragging the ball there.
                    // positional correction: push the ball out of the solid along the contact normal
                    _bx += nx * (pen + 0.01);
                    _by += ny * (pen + 0.01);

                    double vrel = vnBall - vnWin;
                    if (vrel < 0)   // bodies approaching -> momentum-conserving impulse
                    {
                        double M = _windowMassRatio;   // m(window) / m(ball)
                        double e = _restitution;
                        double vnNew = ((1 - e * M) * vnBall + (1 + e) * M * vnWin) / (1 + M);
                        if (Math.Abs(vnNew) < 4 && Math.Abs(vnWin) < 60) vnNew = 0;   // settle, no micro-jitter

                        double tx = -ny, ty = nx;
                        double vtBall = _vx * tx + _vy * ty;
                        double vtWin = ob.Vx * tx + ob.Vy * ty;
                        double vtNew = (vtBall + 0.12 * (vtWin - vtBall)) * Friction;

                        _vx = tx * vtNew + nx * vnNew;
                        _vy = ty * vtNew + ny * vnNew;

                        LimitSpeed();
                    }
                }
                if (!any) break;
            }
        }

        private static void LimitSpeed()
        {
            double sp = Math.Sqrt(_vx * _vx + _vy * _vy);
            const double Max = 4000.0;
            if (sp > Max) { _vx = _vx / sp * Max; _vy = _vy / sp * Max; }
        }

        private static void ClampToMonitor(Native.RECT mon)
        {
            double r = _radius;
            if (_by < mon.Top + r) { _by = mon.Top + r; if (_vy < 0) _vy = -_vy * _wallRestitution; }
            if (_bx < mon.Left + r) { _bx = mon.Left + r; if (_vx < 0) _vx = -_vx * _wallRestitution; }
            if (_bx > mon.Right - r) { _bx = mon.Right - r; if (_vx > 0) _vx = -_vx * _wallRestitution; }
            if (_by > mon.Bottom - r)
            {
                _by = mon.Bottom - r;
                if (_vy > 0)
                {
                    _vy = -_vy * _wallRestitution;
                    if (Math.Abs(_vy) < 8.0) _vy = 0;
                }
            }
        }

        // =====================================================================
        //  HWND enumeration: window frames become walls, inner controls become bumps
        // =====================================================================
        private static List<Obstacle> CollectObstacles(double reach, Native.RECT mon)
        {
            List<Obstacle> list = new List<Obstacle>();
            IntPtr self = _hwnd;
            uint ownPid;
            Native.GetWindowThreadProcessId(self, out ownPid);
            long now = (long)_clock.Elapsed.TotalMilliseconds;

            Native.RECT ballBox = new Native.RECT();
            ballBox.Left = (int)Math.Floor(_bx - _radius - reach);
            ballBox.Top = (int)Math.Floor(_by - _radius - reach);
            ballBox.Right = (int)Math.Ceiling(_bx + _radius + reach);
            ballBox.Bottom = (int)Math.Ceiling(_by + _radius + reach);

            Native.EnumWindowsProc topProc = delegate(IntPtr hWnd, IntPtr lParam)
            {
                if (hWnd == self) return true;
                if (!Native.IsWindowVisible(hWnd)) return true;

                Native.RECT rc;
                if (!Native.GetWindowRect(hWnd, out rc)) return true;
                if (rc.Right - rc.Left <= 0 || rc.Bottom - rc.Top <= 0) return true;
                if (!IsUsableWindow(hWnd, ownPid)) return true;

                // Track every visible window (not just the nearby ones) so that a window dragged
                // towards the ball already has a correct velocity on its very first contact frame.
                double vx, vy;
                TrackVelocity(hWnd, rc, now, out vx, out vy);

                if (!Near(rc, ballBox)) return true;     // far away this frame: nothing to add

                // hollow box: the non-client frame is the wall, the client area is open interior
                Native.RECT cli;
                if (Native.GetClientRect(hWnd, out cli) && cli.Right > 0 && cli.Bottom > 0)
                {
                    Native.POINT origin = new Native.POINT();
                    origin.X = 0; origin.Y = 0;
                    if (Native.ClientToScreen(hWnd, ref origin))
                    {
                        int cl = origin.X, ct = origin.Y;
                        int cr = origin.X + cli.Right, cb = origin.Y + cli.Bottom;

                        AddWall(list, rc.Left, rc.Top, rc.Right, ct, vx, vy, hWnd);        // caption
                        AddWall(list, rc.Left, cb, rc.Right, rc.Bottom, vx, vy, hWnd);     // bottom border
                        AddWall(list, rc.Left, ct, cl, cb, vx, vy, hWnd);                  // left border
                        AddWall(list, cr, ct, rc.Right, cb, vx, vy, hWnd);                 // right border
                    }
                }

                Native.EnumChildWindows(hWnd, delegate(IntPtr child, IntPtr lp)
                {
                    if (child == self) return true;
                    Native.RECT cr2;
                    if (!Native.GetWindowRect(child, out cr2)) return true;
                    int w = cr2.Right - cr2.Left;
                    int h = cr2.Bottom - cr2.Top;
                    if (w <= 0 || h <= 0) return true;
                    if ((double)w * h > _solidChildArea) return true;  // big canvas/panel = background, not a bump
                    if (!Near(cr2, ballBox)) return true;
                    if (!IsUsableWindow(child, ownPid)) return true;

                    double cvx, cvy;
                    TrackVelocity(child, cr2, now, out cvx, out cvy);
                    if (Math.Abs(cvx) + Math.Abs(cvy) < 1.0) { cvx = vx; cvy = vy; }  // inherit the window's motion
                    Obstacle o = new Obstacle();
                    o.Rc = cr2; o.Vx = cvx; o.Vy = cvy; o.Wall = false; o.Hwnd = child;
                    list.Add(o);
                    return true;
                }, IntPtr.Zero);

                return true;
            };

            Native.EnumWindows(topProc, IntPtr.Zero);
            PruneMotion(now);
            return list;
        }

        private static void AddWall(List<Obstacle> list, int l, int t, int r, int b, double vx, double vy, IntPtr h)
        {
            if (r - l < 1 || b - t < 1) return;
            Obstacle o = new Obstacle();
            o.Rc.Left = l; o.Rc.Top = t; o.Rc.Right = r; o.Rc.Bottom = b;
            o.Vx = vx; o.Vy = vy;
            o.Wall = true;
            o.Hwnd = h;
            list.Add(o);
        }

        private static bool Near(Native.RECT rc, Native.RECT box)
        {
            return rc.Left <= box.Right && rc.Right >= box.Left && rc.Top <= box.Bottom && rc.Bottom >= box.Top;
        }

        /// <summary>Per-HWND velocity, from the frame-to-frame movement of the rect centre.</summary>
        private static void TrackVelocity(IntPtr h, Native.RECT rc, long now, out double vx, out double vy)
        {
            Motion m;
            if (!_motion.TryGetValue(h, out m))
            {
                m = new Motion();
                m.Rect = rc;
                m.Ms = now;
                _motion[h] = m;
            }

            double cx = (rc.Left + rc.Right) * 0.5;
            double cy = (rc.Top + rc.Bottom) * 0.5;
            double pcx = (m.Rect.Left + m.Rect.Right) * 0.5;
            double pcy = (m.Rect.Top + m.Rect.Bottom) * 0.5;

            double dt = (now - m.Ms) / 1000.0;
            if (dt > 0.002 && dt < 0.2)
            {
                double nvx = (cx - pcx) / dt;
                double nvy = (cy - pcy) / dt;
                if (Math.Abs(nvx) > 3000) nvx = 0;    // jump = reposition/restore, not a drag
                if (Math.Abs(nvy) > 3000) nvy = 0;
                double a = dt < 0.05 ? 0.6 : 0.25;
                m.Vx = m.Vx * (1 - a) + nvx * a;
                m.Vy = m.Vy * (1 - a) + nvy * a;
            }
            else if (dt >= 0.2)
            {
                m.Vx = 0; m.Vy = 0;
            }

            m.Rect = rc;
            m.Ms = now;
            vx = m.Vx;
            vy = m.Vy;
        }

        private static void PruneMotion(long now)
        {
            List<IntPtr> dead = null;
            foreach (KeyValuePair<IntPtr, Motion> kv in _motion)
                if (now - kv.Value.Ms > 2000)
                {
                    if (dead == null) dead = new List<IntPtr>();
                    dead.Add(kv.Key);
                }
            if (dead != null)
                for (int i = 0; i < dead.Count; i++) _motion.Remove(dead[i]);
        }

        private static bool ThisProcessIs(IntPtr hWnd, uint pid)
        {
            uint wpid;
            Native.GetWindowThreadProcessId(hWnd, out wpid);
            return wpid == pid;
        }

        private static bool IsUsableWindow(IntPtr hWnd, uint ownPid)
        {
            if (!Native.IsWindowVisible(hWnd)) return false;
            if (Native.IsIconic(hWnd)) return false;
            if (ThisProcessIs(hWnd, ownPid)) return false;

            int cloaked;
            if (Native.DwmGetWindowAttribute(hWnd, Native.DWMWA_CLOAKED, out cloaked, sizeof(int)) == 0 && cloaked != 0)
                return false;

            string cls = GetClassName(hWnd);
            for (int i = 0; i < BlacklistedClasses.Length; i++)
                if (cls == BlacklistedClasses[i]) return false;

            return true;
        }

        private static string GetClassName(IntPtr hWnd)
        {
            StringBuilder sb = new StringBuilder(256);
            Native.GetClassNameW(hWnd, sb, sb.Capacity);
            return sb.ToString();
        }

        // =====================================================================
        //  helpers
        // =====================================================================
        private static Native.POINT CenterPoint()
        {
            Native.POINT p = new Native.POINT();
            p.X = (int)Math.Round(_bx);
            p.Y = (int)Math.Round(_by);
            return p;
        }

        private static float DpiScale()
        {
            try
            {
                if (_screenDc == IntPtr.Zero) return 1f;
                return Native.GetDeviceCaps(_screenDc, 88 /* LOGPIXELSX */) / 96f;   // 88 = LOGPIXELSX
            }
            catch { return 1f; }
        }

        private static string RcText(Native.RECT rc)
        {
            return rc.Left + "," + rc.Top + "," + rc.Right + "," + rc.Bottom;
        }

        private static string VirtualScreenText()
        {
            return Native.GetSystemMetrics(76) + "," + Native.GetSystemMetrics(77) + ","
                + Native.GetSystemMetrics(78) + "x" + Native.GetSystemMetrics(79);
        }

        private static void RefreshMonitors(bool force)
        {
            long now = (long)_clock.Elapsed.TotalMilliseconds;
            if (!force && now - _monitorsStampMs < 2000) return;
            _monitorsStampMs = now;
            _monitorWork.Clear();

            Native.MonitorEnumProc proc = delegate(IntPtr hMon, IntPtr hdc, IntPtr rect, IntPtr data)
            {
                Native.MONITORINFO mi = new Native.MONITORINFO();
                mi.cbSize = (uint)Marshal.SizeOf<Native.MONITORINFO>();
                if (Native.GetMonitorInfoW(hMon, ref mi)) _monitorWork.Add(mi.rcWork);
                return true;
            };
            Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, proc, IntPtr.Zero);

            if (_monitorWork.Count == 0)
            {
                Native.RECT fallback;
                fallback.Left = 0; fallback.Top = 0;
                fallback.Right = Native.GetSystemMetrics(0);
                fallback.Bottom = Native.GetSystemMetrics(1);
                _monitorWork.Add(fallback);
            }
        }

        /// <summary>
        /// The box the ball lives in: the working area of the monitor it is on (monitor bounds minus the
        /// taskbar). Using the working area instead of the raw monitor bounds is what keeps the ball
        /// from ending up under the taskbar, which always keeps itself on top of other top-most windows.
        /// </summary>
        private static Native.RECT MonitorBounds()
        {
            RefreshMonitors(false);

            int px = (int)Math.Round(_bx);
            int py = (int)Math.Round(_by);
            Native.RECT best = _monitorWork[0];
            double bestDist = double.MaxValue;

            for (int i = 0; i < _monitorWork.Count; i++)
            {
                Native.RECT b = _monitorWork[i];
                double dx = 0, dy = 0;
                if (px < b.Left) dx = b.Left - px; else if (px > b.Right) dx = px - b.Right;
                if (py < b.Top) dy = b.Top - py; else if (py > b.Bottom) dy = py - b.Bottom;
                double dist = dx * dx + dy * dy;
                if (dist < bestDist) { bestDist = dist; best = b; }
            }
            return best;
        }

        private static double Clamp(double v, double lo, double hi)
        {
            if (v < lo) return lo;
            if (v > hi) return hi;
            return v;
        }
    }

    /// <summary>
    /// Modal "enter a number" window built out of plain child controls.  There is no dialog
    /// template in this binary (AOT friendly), so the tab / enter / escape handling is explicit.
    /// </summary>
    internal static class GravityDialog
    {
        private const int WS_POPUP = unchecked((int)0x80000000);
        private const int WS_CAPTION = 0x00C00000;
        private const int WS_SYSMENU = 0x00080000;
        private const int WS_CHILD = 0x40000000;
        private const int WS_VISIBLE = 0x10000000;
        private const int WS_TABSTOP = 0x00010000;
        private const int WS_BORDER = 0x00800000;
        private const int ES_AUTOHSCROLL = 0x0080;
        private const int BS_DEFPUSHBUTTON = 0x0001;

        private const uint WM_CREATE = 0x0001;
        private const uint WM_COMMAND = 0x0111;
        private const uint WM_CLOSE = 0x0010;
        private const uint WM_DESTROY = 0x0002;
        private const uint WM_SETFONT = 0x0030;
        private const uint WM_GETDLGCODE = 0x0087;
        private const uint WM_KEYDOWN = 0x0100;
        private const uint EM_SETSEL = 0x00B1;
        private const int IDOK = 1, IDCANCEL = 2;
        private const int SW_SHOW = 5;
        private const int DLGC_WANTALLKEYS = 0x0004;

        private const int DlgW = 372, DlgH = 152;      // outer size
        private static readonly IntPtr DefaultFont = Native.GetStockObject(17); // DEFAULT_GUI_FONT

        private static IntPtr _dlg;
        private static IntPtr _edit;
        private static IntPtr _label;
        private static IntPtr _owner;
        private static bool _closed;
        private static bool _ok;
        private static double _result;
        private static double _initial;
        private static double _min = 0.1, _max = 50000.0;
        // one delegate for the process lifetime: the window class keeps a raw function pointer,
        // so the thunk must never be collected
        private static readonly Native.WndProcDelegate _proc = DlgProc;
        private static bool _classRegistered;
        private static string _class = "DesktopBouncingBallDialog";

        public static bool Show(IntPtr owner, double initial, out double value)
        {
            value = initial;
            _owner = owner;
            _initial = initial;
            _closed = false;
            _ok = false;
            _result = initial;

            Native.WNDCLASSEX wc = new Native.WNDCLASSEX();
            wc.cbSize = (uint)Marshal.SizeOf<Native.WNDCLASSEX>();
            wc.lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc);
            wc.hInstance = Native.GetModuleHandleW(null);
            wc.hCursor = Native.LoadCursorW(IntPtr.Zero, (IntPtr)32512);
            wc.lpszClassName = _class;
            if (!_classRegistered)
            {
                if (Native.RegisterClassExW(ref wc) == 0)
                    Log.Write("DIALOG REGISTERCLASS err=" + Marshal.GetLastWin32Error());
                _classRegistered = true;
            }

            int x = 0, y = 0;
            Native.POINT pt = new Native.POINT();
            if (Native.GetCursorPos(ref pt))
            {
                x = pt.X - DlgW / 2;
                y = pt.Y - DlgH / 2;
            }

            Native.EnableWindow(owner, false);
            _dlg = Native.CreateWindowExW(0x00000008 /*WS_EX_TOPMOST*/, _class, "重力设置",
                WS_POPUP | WS_CAPTION | WS_SYSMENU, x, y, DlgW, DlgH,
                owner, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
            if (_dlg == IntPtr.Zero)
            {
                Native.EnableWindow(owner, true);
                Log.Write("GRAVITY DIALOG CREATE FAILED err=" + Marshal.GetLastWin32Error());
                return false;
            }

            Native.ShowWindow(_dlg, SW_SHOW);
            Native.SetFocus(_edit);
            Native.SendMessageW(_edit, EM_SETSEL, IntPtr.Zero, (IntPtr)(-1));

            Native.MSG msg = new Native.MSG();
            while (!_closed)
            {
                int r = Native.GetMessageW(ref msg, IntPtr.Zero, 0, 0);
                if (r == 0 || r == -1) break;

                if (msg.message == WM_KEYDOWN)
                {
                    int vk = unchecked((int)(long)msg.wParam);
                    if (vk == 0x0D) { CloseWith(true); continue; }         // VK_RETURN
                    if (vk == 0x1B) { CloseWith(false); continue; }        // VK_ESCAPE
                }
                if (Native.IsDialogMessageW(_dlg, ref msg)) continue;
                Native.TranslateMessage(ref msg);
                Native.DispatchMessageW(ref msg);
            }

            Native.EnableWindow(owner, true);
            Native.SetForegroundWindow(owner);

            if (_ok) value = _result;
            return _ok;
        }

        private static bool CloseWith(bool ok)
        {
            if (ok)
            {
                double v;
                string text = ReadEdit();
                if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && v >= _min && v <= _max)
                {
                    _result = v;
                    _ok = true;
                    Native.DestroyWindow(_dlg);
                    return true;
                }
                Native.MessageBoxW(_dlg, "请输入 " + _min.ToString("0.###") + " ~ " + _max.ToString("0.###") + " 之间的数字。",
                    "输入无效", 0x00000030 /* MB_ICONWARNING */);
                Native.SendMessageW(_edit, EM_SETSEL, IntPtr.Zero, (IntPtr)(-1));
                Native.SetFocus(_edit);
                return false;
            }
            Native.DestroyWindow(_dlg);
            return true;
        }

        private static string ReadEdit()
        {
            StringBuilder sb = new StringBuilder(64);
            Native.GetWindowTextW(_edit, sb, sb.Capacity);
            return sb.ToString().Trim();
        }

        private static IntPtr DlgProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            switch (msg)
            {
                case WM_CREATE:
                    {
                        _label = Native.CreateWindowExW(0, "STATIC",
                            "重力加速度 g（屏幕像素/秒²，默认 980 ≈ 9.8 m/s²）",
                            WS_CHILD | WS_VISIBLE, 14, 12, 340, 20, hWnd, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                        _edit = Native.CreateWindowExW(0x00000200 /*WS_EX_CLIENTEDGE*/, "EDIT",
                            _initial.ToString("0.###", CultureInfo.InvariantCulture),
                            WS_CHILD | WS_VISIBLE | WS_TABSTOP | WS_BORDER | ES_AUTOHSCROLL,
                            14, 38, 340, 26, hWnd, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                        IntPtr ok = Native.CreateWindowExW(0, "BUTTON", "确定",
                            WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_DEFPUSHBUTTON,
                            196, 78, 76, 28, hWnd, (IntPtr)IDOK, IntPtr.Zero, IntPtr.Zero);
                        IntPtr cancel = Native.CreateWindowExW(0, "BUTTON", "取消",
                            WS_CHILD | WS_VISIBLE | WS_TABSTOP,
                            282, 78, 76, 28, hWnd, (IntPtr)IDCANCEL, IntPtr.Zero, IntPtr.Zero);

                        IntPtr[] kids = new IntPtr[] { _label, _edit, ok, cancel };
                        for (int i = 0; i < kids.Length; i++)
                            Native.SendMessageW(kids[i], WM_SETFONT, DefaultFont, (IntPtr)1);
                        return IntPtr.Zero;
                    }

                case WM_COMMAND:
                    {
                        int id = unchecked((int)(long)wParam) & 0xFFFF;
                        if (id == IDOK) { CloseWith(true); return IntPtr.Zero; }
                        if (id == IDCANCEL) { CloseWith(false); return IntPtr.Zero; }
                        return IntPtr.Zero;
                    }

                case WM_CLOSE:
                    CloseWith(false);
                    return IntPtr.Zero;

                case WM_DESTROY:
                    _closed = true;
                    _dlg = IntPtr.Zero;
                    return IntPtr.Zero;
            }
            return Native.DefWindowProcW(hWnd, msg, wParam, lParam);
        }
    }

    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            Log.Write("=== process start " + Environment.OSVersion + " / clr " + Environment.Version
                + " / exe " + Environment.ProcessPath + " ===");
            Ball.MarkStart();

            try
            {
                if (!Ball.Start()) return;

                Native.MSG msg = new Native.MSG();
                while (true)
                {
                    int r = Native.GetMessageW(ref msg, IntPtr.Zero, 0, 0);
                    if (r == 0 || r == -1) break;
                    try
                    {
                        Native.TranslateMessage(ref msg);
                        Native.DispatchMessageW(ref msg);
                    }
                    catch (Exception ex)
                    {
                        Log.Write("DISPATCH-EXCEPTION " + ex.ToString().Replace("\r\n", " | "));
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Write("FATAL " + ex.ToString().Replace("\r\n", " | "));
                Native.MessageBoxW(IntPtr.Zero, "启动失败：\r\n" + ex.Message + "\r\n\r\n详情已写入 diagnostics.log",
                    "桌面弹球", 0x00000010 /* MB_ICONERROR */);
            }
            finally
            {
                Ball.Stop();
                Log.Write("=== process exit ===");
            }
        }
    }
}
