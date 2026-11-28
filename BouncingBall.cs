// DesktopBouncingBall
// A top-most, per-pixel-alpha floating ball on the desktop.
//
//   * falls under gravity and bounces off *window frames* (the non-client area of any
//     visible HWND) and off *controls inside windows* (buttons, toolbars, edit boxes...);
//   * a window is treated as a hollow box: its frame is a wall, its client area is open
//     interior, so the ball may be inside a window and bounce around among its HWNDs;
//   * when a window moves and hits the ball, the collision is resolved with momentum
//     conservation (finite window mass, configurable mass ratio), so dragging a window
//     into the ball knocks it away;
//   * a fast enough ball punctures a window frame instead of bouncing (configurable speed);
//   * mouse-draggable; physics is completely suspended while dragging.
//
// Build:  csc /target:winexe /win32manifest:app.manifest /out:BouncingBall.exe BouncingBall.cs
// Run:    just start BouncingBall.exe (tray icon appears in the notification area)

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace FloatingBall
{
    internal static class Native
    {
        public struct RECT { public int Left, Top, Right, Bottom; }
        public struct POINT { public int X, Y; }
        public struct SIZE { public int cx, cy; }
        public struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

        public const int ULW_ALPHA = 2;
        public const byte AC_SRC_OVER = 0;
        public const byte AC_SRC_ALPHA = 1;

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize,
            IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);

        [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr hdc);
        [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);
        [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr h);

        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
        [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
        [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);
        [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
        [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);
        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr hIcon);
        [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT pt);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, int flags);
        public static readonly IntPtr HWND_TOPMOST = (IntPtr)(-1);
        public const int SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOACTIVATE = 0x0010, SWP_NOOWNERZORDER = 0x0200;

        public const int DWMWA_CLOAKED = 14;
    }

    /// <summary>Append-only diagnostics log: %APPDATA%\FloatingBall\diagnostics.log</summary>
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
                    string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FloatingBall");
                    Directory.CreateDirectory(dir);
                    _path = Path.Combine(dir, "diagnostics.log");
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
        public static string FilePath
        {
            get
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FloatingBall");
                Directory.CreateDirectory(dir);
                return Path.Combine(dir, "settings.ini");
            }
        }

        public static Dictionary<string, double> Load()
        {
            Dictionary<string, double> map = new Dictionary<string, double>();
            try
            {
                if (File.Exists(FilePath))
                {
                    foreach (string line in File.ReadAllLines(FilePath))
                    {
                        int eq = line.IndexOf('=');
                        if (eq <= 0) continue;
                        string key = line.Substring(0, eq).Trim();
                        string val = line.Substring(eq + 1).Trim();
                        double d;
                        if (double.TryParse(val, out d)) map[key] = d;
                    }
                }
            }
            catch { }
            return map;
        }

        public static void Save(double gravity, double radius, double restitution,
                                double windowMassRatio, double solidChildArea)
        {
            try
            {
                File.WriteAllText(FilePath,
                    "# DesktopBouncingBall settings\r\n" +
                    "# gravity: screen pixels per second^2 (980 ~ 9.8 m/s^2 when 100 px = 1 m)\r\n" +
                    "gravity=" + gravity.ToString("0.###") + "\r\n" +
                    "# radius: ball radius in screen pixels\r\n" +
                    "radius=" + radius.ToString("0.###") + "\r\n" +
                    "# restitution: bounciness of the ball against window frames / controls, 0..1\r\n" +
                    "restitution=" + restitution.ToString("0.###") + "\r\n" +
                    "# windowMassRatio: window mass / ball mass, used by the momentum-conserving\r\n" +
                    "# collision. Larger = windows barely slow down when they hit the ball.\r\n" +
                    "windowMassRatio=" + windowMassRatio.ToString("0.###") + "\r\n" +
                    "# solidChildArea: child HWNDs (buttons, toolbars, edit boxes) larger than this area\r\n" +
                    "# in px^2 are treated as background canvas and not as solid bumps\r\n" +
                    "solidChildArea=" + solidChildArea.ToString("0.###") + "\r\n");
            }
            catch { }
        }
    }

    internal class NumberDialog : Form
    {
        private readonly TextBox _box;
        private readonly double _min, _max;
        public double Value;

        public NumberDialog(string caption, string prompt, double initial, double min, double max)
        {
            _min = min; _max = max;
            Text = caption;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(340, 118);
            Font = new Font("Microsoft YaHei UI", 9f);

            Label lbl = new Label();
            lbl.Text = prompt;
            lbl.SetBounds(14, 12, 312, 20);
            lbl.AutoSize = false;

            _box = new TextBox();
            _box.Text = initial.ToString("0.###");
            _box.SetBounds(14, 38, 312, 26);
            _box.SelectAll();

            Button ok = new Button();
            ok.Text = "确定";
            ok.SetBounds(174, 78, 76, 28);
            ok.Click += delegate
            {
                double v;
                if (double.TryParse(_box.Text.Trim(), out v) && v >= _min && v <= _max)
                {
                    Value = v;
                    DialogResult = DialogResult.OK;
                    Close();
                }
                else
                {
                    MessageBox.Show(this, "请输入 " + _min.ToString("0.###") + " ~ " + _max.ToString("0.###") + " 之间的数字。",
                        "输入无效", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    _box.SelectAll();
                }
            };

            Button cancel = new Button();
            cancel.Text = "取消";
            cancel.SetBounds(256, 78, 76, 28);
            cancel.DialogResult = DialogResult.Cancel;

            Controls.Add(lbl);
            Controls.Add(_box);
            Controls.Add(ok);
            Controls.Add(cancel);
            AcceptButton = ok;
            CancelButton = cancel;
        }
    }

    internal class BallForm : Form
    {
        // ---------- layer ----------
        private const int WS_EX_LAYERED = 0x00080000;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_TOPMOST = 0x00000008;
        private const int WS_EX_NOACTIVATE = 0x08000000;

        // ---------- tuning ----------
        private double _gravity = 980.0;         // screen px / s^2
        private double _restitution = 0.72;      // ball vs window frames / controls
        private double _wallRestitution = 0.55;  // ball vs the screen/work-area border
        private int _radius = 24;                // ball radius, px
        private double _windowMassRatio = 200.0; // m(window) / m(ball) -> momentum transfer
        private double _solidChildArea = 500000.0; // px^2, bigger child HWNDs are "background"
        private const int Pad = 2;               // transparent margin around the ball in the bitmap
        private const double Friction = 0.995;

        // ---------- physics state (screen coordinates, pixels, seconds) ----------
        private double _bx, _by;   // ball centre
        private double _vx, _vy;
        private bool _paused;
        private bool _dragging;
        private bool _dirty;
        private int _tickCount;
        private int _lastObstacleCount;
        private bool _watchdogFired;

        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private double _lastTick;

        // drag bookkeeping
        private double _dragOffX, _dragOffY;
        private readonly List<double> _sTimes = new List<double>();
        private readonly List<Point> _sPoints = new List<Point>();

        // drawing / shell
        private Bitmap _surface;
        private Timer _timer;
        private NotifyIcon _tray;
        private ToolStripMenuItem _pauseItem;
        private Icon _trayIcon;
        private IntPtr _trayIconHandle = IntPtr.Zero;
        private Bitmap _trayBitmap;

        // per-HWND motion tracking, used for momentum-conserving collisions
        private sealed class Motion
        {
            public Native.RECT Rect;
            public long Ms;
            public double Vx, Vy;
        }
        private readonly Dictionary<IntPtr, Motion> _motion = new Dictionary<IntPtr, Motion>();

        /// <summary>One solid piece: a window frame band (wall) or a control rectangle (bump).</summary>
        private sealed class Obstacle
        {
            public Native.RECT Rc;
            public double Vx, Vy;     // screen velocity of the body that owns this rect
            public bool Wall;         // window frame band -> can be pierced at high speed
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

        public BallForm()
        {
            Dictionary<string, double> cfg = SettingsStore.Load();
            if (cfg.ContainsKey("gravity")) _gravity = Clamp(cfg["gravity"], 1.0, 50000.0);
            if (cfg.ContainsKey("radius")) _radius = (int)Clamp(cfg["radius"], 8.0, 200.0);
            if (cfg.ContainsKey("restitution")) _restitution = Clamp(cfg["restitution"], 0.0, 1.0);
            if (cfg.ContainsKey("windowMassRatio")) _windowMassRatio = Clamp(cfg["windowMassRatio"], 1.0, 100000.0);
            if (cfg.ContainsKey("solidChildArea")) _solidChildArea = Clamp(cfg["solidChildArea"], 0.0, 100000000.0);

            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            BackColor = Color.Black;
            Size = new Size(_radius * 2 + Pad * 2, _radius * 2 + Pad * 2);

            BuildSurface();
            InitTray();

            Rectangle mon = MonitorBounds();
            _bx = mon.Left + mon.Width / 2.0;
            _by = mon.Top + 120.0;

            _timer = new Timer();
            _timer.Interval = 8;
            _timer.Tick += OnTick;
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_TOPMOST | WS_EX_NOACTIVATE;
                return cp;
            }
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);

            StringBuilder env = new StringBuilder();
            env.Append("START  virtualScreen=" + SystemInformation.VirtualScreen
                + "  workArea=" + MonitorBounds());
            foreach (Screen s in Screen.AllScreens)
                env.Append("  screen[" + s.DeviceName + "]=" + s.Bounds + " work=" + s.WorkingArea + " primary=" + s.Primary);
            env.Append("  radius=" + _radius + " g=" + _gravity + " mRatio=" + _windowMassRatio
                + " dpiScale=" + DpiScale());
            Log.Write(env.ToString());
            Log.Write("PREVIOUS RUN: " + LastRunMarker());

            ApplyWindow();
            Log.Write("AFTER-FIRST-DRAW " + DescribeState());
            _lastTick = _clock.Elapsed.TotalSeconds;
            _timer.Start();
        }

        private static string LastRunMarker()
        {
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FloatingBall", "run.marker");
            try
            {
                if (File.Exists(path)) return File.ReadAllText(path).Trim();
            }
            catch { }
            return "(none)";
        }

        internal static void MarkStart()
        {
            WriteRunMarker("started at " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
                + " / pid " + Process.GetCurrentProcess().Id);
        }

        private static void WriteRunMarker(string text)
        {
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FloatingBall", "run.marker");
            try { File.WriteAllText(path, text); }
            catch { }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            Log.Write("FORM-CLOSING " + DescribeState());
            WriteRunMarker(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " clean close (tray/AI closed the form)");
            _timer.Stop();
            if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
            if (_trayIconHandle != IntPtr.Zero) { Native.DestroyIcon(_trayIconHandle); _trayIconHandle = IntPtr.Zero; }
            if (_trayBitmap != null) { _trayBitmap.Dispose(); _trayBitmap = null; }
            SettingsStore.Save(_gravity, _radius, _restitution, _windowMassRatio, _solidChildArea);
            base.OnFormClosing(e);
        }

        // =====================================================================
        //  rendering
        // =====================================================================
        private static Bitmap RenderBall(int radius, int pad)
        {
            int d = radius * 2 + pad * 2;
            Bitmap bmp = new Bitmap(d, d, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.Clear(Color.Transparent);

                RectangleF rc = new RectangleF(pad, pad, radius * 2f, radius * 2f);
                using (GraphicsPath path = new GraphicsPath())
                {
                    path.AddEllipse(rc);

                    using (PathGradientBrush brush = new PathGradientBrush(path))
                    {
                        brush.CenterPoint = new PointF(pad + radius * 0.72f, pad + radius * 0.62f);
                        brush.CenterColor = Color.FromArgb(255, 168, 218, 255);
                        brush.SurroundColors = new Color[] { Color.FromArgb(255, 16, 62, 132) };
                        g.FillPath(brush, path);
                    }

                    using (GraphicsPath hi = new GraphicsPath())
                    {
                        hi.AddEllipse(pad + radius * 0.30f, pad + radius * 0.16f, radius * 0.62f, radius * 0.48f);
                        using (PathGradientBrush hb = new PathGradientBrush(hi))
                        {
                            hb.CenterColor = Color.FromArgb(230, 255, 255, 255);
                            hb.SurroundColors = new Color[] { Color.FromArgb(0, 255, 255, 255) };
                            g.FillPath(hb, hi);
                        }
                    }

                    using (Pen pen = new Pen(Color.FromArgb(120, 218, 240, 255), Math.Max(1f, radius / 20f)))
                    {
                        g.DrawPath(pen, path);
                    }

                    using (GraphicsPath sh = new GraphicsPath())
                    {
                        sh.AddEllipse(pad + radius * 0.18f, pad + radius * 1.02f, radius * 1.64f, radius * 0.72f);
                        using (PathGradientBrush sbp = new PathGradientBrush(sh))
                        {
                            sbp.CenterColor = Color.FromArgb(55, 0, 0, 40);
                            sbp.SurroundColors = new Color[] { Color.FromArgb(0, 0, 0, 0) };
                            g.FillPath(sbp, sh);
                        }
                    }
                }
            }
            return bmp;
        }

        private void BuildSurface()
        {
            if (_surface != null) _surface.Dispose();
            _surface = RenderBall(_radius, Pad);
            Size = _surface.Size;
        }

        /// <summary>Push the current ball bitmap to the layered window at the current position.</summary>
        private void ApplyWindow()
        {
            if (_surface == null) return;

            Native.POINT dst = new Native.POINT();
            dst.X = (int)Math.Round(_bx - _radius - Pad);
            dst.Y = (int)Math.Round(_by - _radius - Pad);

            Native.SIZE size = new Native.SIZE();
            size.cx = _surface.Width;
            size.cy = _surface.Height;

            Native.POINT src = new Native.POINT();
            src.X = 0; src.Y = 0;

            Native.BLENDFUNCTION blend = new Native.BLENDFUNCTION();
            blend.BlendOp = Native.AC_SRC_OVER;
            blend.BlendFlags = 0;
            blend.SourceConstantAlpha = 255;
            blend.AlphaFormat = Native.AC_SRC_ALPHA;

            IntPtr screenDc = Native.GetDC(IntPtr.Zero);
            IntPtr memDc = Native.CreateCompatibleDC(screenDc);
            IntPtr hBmp = IntPtr.Zero;
            IntPtr oldBmp = IntPtr.Zero;
            try
            {
                hBmp = _surface.GetHbitmap(Color.FromArgb(0));
                oldBmp = Native.SelectObject(memDc, hBmp);
                Native.UpdateLayeredWindow(Handle, screenDc, ref dst, ref size, memDc, ref src, 0, ref blend, Native.ULW_ALPHA);
            }
            finally
            {
                if (oldBmp != IntPtr.Zero) Native.SelectObject(memDc, oldBmp);
                if (hBmp != IntPtr.Zero) Native.DeleteObject(hBmp);
                Native.DeleteDC(memDc);
                Native.ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        // =====================================================================
        //  tray icon / menu
        // =====================================================================
        private void InitTray()
        {
            _tray = new NotifyIcon();
            _trayBitmap = RenderBall(15, 1);
            _trayIconHandle = _trayBitmap.GetHicon();
            _trayIcon = Icon.FromHandle(_trayIconHandle);
            _tray.Icon = _trayIcon;
            _tray.Text = "桌面弹球";
            _tray.Visible = true;
            _tray.DoubleClick += delegate { TogglePause(); };

            ContextMenuStrip menu = new ContextMenuStrip();

            _pauseItem = new ToolStripMenuItem("暂停");
            _pauseItem.Click += delegate { TogglePause(); };

            ToolStripMenuItem gravityItem = new ToolStripMenuItem("重力设置…");
            gravityItem.Click += delegate { EditGravity(); };

            ToolStripMenuItem resetItem = new ToolStripMenuItem("重置位置");
            resetItem.Click += delegate
            {
                Rectangle mon = MonitorBounds();
                _bx = mon.Left + mon.Width / 2.0;
                _by = mon.Top + 120.0;
                _vx = 0; _vy = 0;
                ApplyWindow();
            };

            ToolStripMenuItem aboutItem = new ToolStripMenuItem("关于");
            aboutItem.Click += delegate
            {
                MessageBox.Show("DesktopBouncingBall\n\n"
                    + "球可以进到窗口内部，与窗口边框（非客户区）和窗口内的控件（按钮/工具栏/输入框等）碰撞；\n"
                    + "窗口边框（含标题栏上边缘）是不可穿透的墙，球只能靠鼠标把它拖进窗口；\n"
                    + "窗口被拖动撞到球时按动量守恒传递速度（窗口质量比 " + _windowMassRatio.ToString("0.#") + "）。\n\n"
                    + "当前参数：g = " + _gravity.ToString("0.###") + " px/s²，半径 " + _radius + " px，弹性 "
                    + _restitution.ToString("0.##") + "\n配置文件：" + SettingsStore.FilePath,
                    "关于", MessageBoxButtons.OK, MessageBoxIcon.Information);
            };

            ToolStripMenuItem exitItem = new ToolStripMenuItem("退出");
            exitItem.Click += delegate { Close(); };

            menu.Items.Add(_pauseItem);
            menu.Items.Add(gravityItem);
            menu.Items.Add(resetItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(aboutItem);
            menu.Items.Add(exitItem);
            _tray.ContextMenuStrip = menu;
        }

        private void TogglePause()
        {
            _paused = !_paused;
            _vx = 0; _vy = 0;
            _pauseItem.Text = _paused ? "继续" : "暂停";
            _tray.Text = _paused ? "桌面弹球（已暂停）" : "桌面弹球";
        }

        private void EditGravity()
        {
            using (NumberDialog dlg = new NumberDialog("重力设置", "重力加速度 g（屏幕像素/秒²，默认 980 ≈ 9.8 m/s²）", _gravity, 0.1, 50000))
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    _gravity = dlg.Value;
                    SettingsStore.Save(_gravity, _radius, _restitution, _windowMassRatio, _solidChildArea);
                }
            }
        }

        // =====================================================================
        //  input: drag = no physics updates
        // =====================================================================
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;

            Point screenPt = PointToScreen(e.Location);
            _dragOffX = _bx - screenPt.X;
            _dragOffY = _by - screenPt.Y;
            _dragging = true;
            _vx = 0; _vy = 0;
            _sTimes.Clear(); _sPoints.Clear();
            AddSample(screenPt);
            Capture = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!_dragging) return;

            Point screenPt = PointToScreen(e.Location);
            _bx = screenPt.X + _dragOffX;
            _by = screenPt.Y + _dragOffY;

            Rectangle mon = MonitorBounds();
            _bx = Clamp(_bx, mon.Left + _radius, mon.Right - _radius);
            _by = Clamp(_by, mon.Top + _radius, mon.Bottom - _radius);

            AddSample(screenPt);
            ApplyWindow();   // dragging updates position only, physics is skipped in OnTick
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left || !_dragging) return;
            _dragging = false;
            Capture = false;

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

        private void AddSample(Point p)
        {
            _sTimes.Add(_clock.Elapsed.TotalSeconds);
            _sPoints.Add(p);
            while (_sTimes.Count > 16)
            {
                _sTimes.RemoveAt(0);
                _sPoints.RemoveAt(0);
            }
        }

        /// <summary>Per-pixel hit test: clicks on the transparent corners fall through to the window below.</summary>
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0084) // WM_NCHITTEST
            {
                int packed = m.LParam.ToInt32();
                int sx = (short)(packed & 0xFFFF);
                int sy = (short)((packed >> 16) & 0xFFFF);
                Point client = PointToClient(new Point(sx, sy));
                double dx = client.X - (_radius + Pad);
                double dy = client.Y - (_radius + Pad);
                if (dx * dx + dy * dy > (double)_radius * _radius)
                {
                    m.Result = (IntPtr)(-1); // HTTRANSPARENT
                    return;
                }
            }
            base.WndProc(ref m);
        }

        // =====================================================================
        //  main loop
        // =====================================================================
        private void OnTick(object sender, EventArgs e)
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
                if (_tickCount % 60 == 0) Log.Write("TICK " + DescribeState());
            }
            catch (Exception ex)
            {
                Log.Write("TICK-EXCEPTION " + ex.ToString().Replace("\r\n", " | "));
                if (_tickCount < 5) MessageBox.Show("内部异常：\r\n" + ex.Message, "桌面弹球", MessageBoxButtons.OK, MessageBoxIcon.Error);
                _tickCount = 5;
            }
        }

        private string DescribeState()
        {
            Native.RECT wr;
            Native.GetWindowRect(Handle, out wr);
            Rectangle mon = MonitorBounds();

            Native.POINT pt = CenterPoint();
            IntPtr atCenter = Native.WindowFromPoint(pt);
            string atCenterName = (atCenter == Handle) ? "SELF" : ("0x" + atCenter.ToInt64().ToString("X") + ":" + GetClassName(atCenter));

            return "ball=" + _bx.ToString("0.0") + "," + _by.ToString("0.0")
                + " v=" + _vx.ToString("0.0") + "," + _vy.ToString("0.0")
                + " winRect=" + wr.Left + "," + wr.Top + "," + wr.Right + "," + wr.Bottom
                + " mon=" + mon.Left + "," + mon.Top + "," + mon.Right + "," + mon.Bottom
                + " atCenter=" + atCenterName
                + " obstacles=" + _lastObstacleCount
                + " visible=" + Native.IsWindowVisible(Handle) + " paused=" + _paused + " drag=" + _dragging;
        }

        /// <summary>Keep the ball on screen; keep it above the taskbar's z-order.</summary>
        private void CheckBallOnScreen()
        {
            if (_tickCount % 60 == 0)
            {
                Native.POINT c = CenterPoint();
                IntPtr before = Native.WindowFromPoint(c);
                Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0,
                    Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER);
                if (before != Handle && before != IntPtr.Zero)
                    Log.Write("ZORDER: center was covered by " + GetClassName(before) + ", re-asserted topmost");
            }

            Native.RECT wr;
            if (!Native.GetWindowRect(Handle, out wr)) return;

            Rectangle vs = SystemInformation.VirtualScreen;
            bool onScreen = wr.Right > vs.Left + 2 && wr.Left < vs.Right - 2
                         && wr.Bottom > vs.Top + 2 && wr.Top < vs.Bottom - 2;

            if (double.IsNaN(_bx) || double.IsNaN(_by) || double.IsInfinity(_bx) || double.IsInfinity(_by))
            {
                Log.Write("WATCHDOG: non-finite position, resetting. " + DescribeState());
                Rectangle mon0 = MonitorBounds();
                _bx = mon0.Left + mon0.Width / 2.0;
                _by = mon0.Top + 120.0;
                _vx = 0; _vy = 0;
                ApplyWindow();
                return;
            }

            if (!onScreen)
            {
                if (!_watchdogFired) Log.Write("WATCHDOG: window off virtual screen, resetting. " + DescribeState());
                _watchdogFired = true;
                Rectangle mon = MonitorBounds();
                _bx = mon.Left + mon.Width / 2.0;
                _by = mon.Top + 120.0;
                _vx = 0; _vy = 0;
                ApplyWindow();
            }
            else if (_watchdogFired)
            {
                Log.Write("WATCHDOG: back on screen.");
                _watchdogFired = false;
            }
        }

        private void Step(double dt)
        {
            double speed = Math.Sqrt(_vx * _vx + _vy * _vy);
            double reach = speed * dt + _radius + 32.0;
            Rectangle mon = MonitorBounds();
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
        private void ResolveCollisions(List<Obstacle> obstacles, Rectangle mon)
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

        private void LimitSpeed()
        {
            double sp = Math.Sqrt(_vx * _vx + _vy * _vy);
            const double Max = 4000.0;
            if (sp > Max) { _vx = _vx / sp * Max; _vy = _vy / sp * Max; }
        }

        private void ClampToMonitor(Rectangle mon)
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
        private List<Obstacle> CollectObstacles(double reach, Rectangle mon)
        {
            List<Obstacle> list = new List<Obstacle>();
            IntPtr self = Handle;
            uint ownPid;
            Native.GetWindowThreadProcessId(self, out ownPid);
            long now = Environment.TickCount;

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
        private void TrackVelocity(IntPtr h, Native.RECT rc, long now, out double vx, out double vy)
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

        private void PruneMotion(long now)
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
            Native.GetClassName(hWnd, sb, sb.Capacity);
            return sb.ToString();
        }

        // =====================================================================
        //  helpers
        // =====================================================================
        private Native.POINT CenterPoint()
        {
            Native.POINT p = new Native.POINT();
            p.X = (int)Math.Round(_bx);
            p.Y = (int)Math.Round(_by);
            return p;
        }

        private static float DpiScale()
        {
            try { using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) return g.DpiX / 96f; }
            catch { return 1f; }
        }

        /// <summary>
        /// The box the ball lives in: the working area of the screen it is on (monitor bounds minus the
        /// taskbar). Using the working area instead of the raw monitor bounds is what keeps the ball
        /// from ending up under the taskbar, which always keeps itself on top of other top-most windows.
        /// </summary>
        private Rectangle MonitorBounds()
        {
            Point p = new Point((int)Math.Round(_bx), (int)Math.Round(_by));
            Rectangle best = Screen.PrimaryScreen.WorkingArea;
            double bestDist = double.MaxValue;
            foreach (Screen s in Screen.AllScreens)
            {
                Rectangle b = s.Bounds;
                double dx = 0, dy = 0;
                if (p.X < b.Left) dx = b.Left - p.X; else if (p.X > b.Right) dx = p.X - b.Right;
                if (p.Y < b.Top) dy = b.Top - p.Y; else if (p.Y > b.Bottom) dy = p.Y - b.Bottom;
                double dist = dx * dx + dy * dy;
                if (dist < bestDist) { bestDist = dist; best = s.WorkingArea; }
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

    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            Log.Write("=== process start " + Environment.OSVersion + " / clr " + Environment.Version
                + " / exe " + Application.ExecutablePath + " ===");
            BallForm.MarkStart();

            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object s, System.Threading.ThreadExceptionEventArgs e)
            {
                Log.Write("THREAD-EXCEPTION " + e.Exception.ToString().Replace("\r\n", " | "));
                MessageBox.Show("界面线程异常：\r\n" + e.Exception.Message + "\r\n\r\n详情已写入 diagnostics.log",
                    "桌面弹球", MessageBoxButtons.OK, MessageBoxIcon.Error);
            };
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
            {
                Log.Write("UNHANDLED " + e.ExceptionObject.ToString().Replace("\r\n", " | "));
            };

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new BallForm());
            Log.Write("=== process exit (Application.Run returned) ===");
        }
    }
}
