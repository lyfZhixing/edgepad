using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace EdgePad
{
    public enum SnapZone { None, Left, Right, Maximize, TopLeft, TopRight, BottomLeft, BottomRight }

    /// <summary>拖动目标抽象，便于自检替换。</summary>
    public interface IWindowTarget
    {
        int ScreenWidth { get; }
        int ScreenHeight { get; }
        bool TryCapture(out IntPtr hwnd, out int x, out int y);
        void Move(IntPtr hwnd, int x, int y);
        SnapZone EvaluateSnap(IntPtr hwnd);
        void ApplySnap(IntPtr hwnd, SnapZone zone);
        bool TryCurrent(out IntPtr hwnd);
        bool CycleWindow(IntPtr hwnd);
        bool MaximizeWindow(IntPtr hwnd);
        bool TryGetCursor(out int x, out int y);
        bool TryGetVirtualScreen(out int x, out int y, out int width, out int height);
        bool TryGetWindowRect(IntPtr hwnd, out int x, out int y, out int width, out int height);
        void SetCursor(int x, int y);
        void MouseDown();
        void MouseMoveTo(int x, int y);
        void MouseUp();
        void MiddleMouseDown();
        void MiddleMouseUp();
    }

    public sealed class SystemWindowTarget : IWindowTarget
    {
        private const uint GA_ROOT = 2;
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;
        private IntPtr _capturedHwnd;
        private int _capturedX;
        private int _capturedY;

        public int ScreenWidth { get { return Native.GetSystemMetrics(0); } }
        public int ScreenHeight { get { return Native.GetSystemMetrics(1); } }

        public bool TryCapture(out IntPtr hwnd, out int x, out int y)
        {
            hwnd = IntPtr.Zero;
            x = 0;
            y = 0;

            Native.POINT p;
            if (!Native.GetCursorPos(out p)) return false;

            IntPtr h = Native.WindowFromPoint(p);
            if (h == IntPtr.Zero) return false;

            IntPtr root = Native.GetAncestor(h, GA_ROOT);
            if (root != IntPtr.Zero) h = root;
            if (h == IntPtr.Zero) return false;

            // 桌面/任务栏/开始菜单不是可拖动窗口
            if (IsSystemWindow(h)) return false;

            // 延迟还原最大化窗口：不要在 TryCapture 刚抓取时就 SW_RESTORE，
            // 否则三指/五指捏合触发「最大化⇄最小化」前窗口已被还原，会直接误判成最小化。
            Native.RECT r;
            if (!Native.GetWindowRect(h, out r)) return false;

            hwnd = h;
            x = r.Left;
            y = r.Top;
            _capturedHwnd = h;
            _capturedX = x;
            _capturedY = y;
            return true;
        }

        public void Move(IntPtr hwnd, int x, int y)
        {
            if (hwnd == IntPtr.Zero) return;
            if (Native.IsZoomed(hwnd))
            {
                // 真正产生拖动位移后才还原最大化窗口，避免捏合期间微抖动误还原
                if (hwnd == _capturedHwnd && Math.Abs(x - _capturedX) < 6 && Math.Abs(y - _capturedY) < 6)
                    return;
                Native.ShowWindow(hwnd, 9);   // SW_RESTORE
            }
            Native.SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
        }

        private const uint MONITOR_DEFAULTTONEAREST = 2;
        private const uint SWP_SHOWWINDOW = 0x0040;

        private static bool WorkArea(IntPtr hwnd, out Native.RECT work)
        {
            work = new Native.RECT();
            IntPtr mon = Native.MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            if (mon == IntPtr.Zero) return false;
            var mi = new Native.MONITORINFO();
            mi.cbSize = Marshal.SizeOf(typeof(Native.MONITORINFO));
            if (!Native.GetMonitorInfoW(mon, ref mi)) return false;
            work = mi.rcWork;
            return true;
        }

        public SnapZone EvaluateSnap(IntPtr hwnd)
        {
            Native.RECT r, w;
            if (!Native.GetWindowRect(hwnd, out r)) return SnapZone.None;
            if (!WorkArea(hwnd, out w)) return SnapZone.None;

            int t = (int)(24.0 * Native.GetDpiForWindow(hwnd) / 96.0);
            if (t < 12) t = 12;

            bool left = r.Left <= w.Left + t;
            bool right = r.Right >= w.Right - t;
            bool top = r.Top <= w.Top + t;
            bool bottom = r.Bottom >= w.Bottom - t;

            if (top && left) return SnapZone.TopLeft;
            if (top && right) return SnapZone.TopRight;
            if (top) return SnapZone.Maximize;
            if (bottom && left) return SnapZone.BottomLeft;
            if (bottom && right) return SnapZone.BottomRight;
            if (left) return SnapZone.Left;
            if (right) return SnapZone.Right;
            return SnapZone.None;
        }

        public void ApplySnap(IntPtr hwnd, SnapZone zone)
        {
            if (zone == SnapZone.None) return;
            if (zone == SnapZone.Maximize) { Native.ShowWindow(hwnd, 3); return; }

            Native.RECT w;
            if (!WorkArea(hwnd, out w)) return;

            int halfW = (w.Right - w.Left) / 2;
            int halfH = (w.Bottom - w.Top) / 2;
            int x = w.Left, y = w.Top, cx = halfW, cy = w.Bottom - w.Top;

            switch (zone)
            {
                case SnapZone.Left: break;
                case SnapZone.Right: x = w.Left + halfW; break;
                case SnapZone.TopLeft: cy = halfH; break;
                case SnapZone.TopRight: x = w.Left + halfW; cy = halfH; break;
                case SnapZone.BottomLeft: y = w.Top + halfH; cy = halfH; break;
                case SnapZone.BottomRight: x = w.Left + halfW; y = w.Top + halfH; cy = halfH; break;
            }

            Native.SetWindowPos(hwnd, IntPtr.Zero, x, y, cx, cy, SWP_NOZORDER | SWP_NOACTIVATE | SWP_SHOWWINDOW);
        }

        public bool TryCurrent(out IntPtr hwnd)
        {
            hwnd = IntPtr.Zero;
            Native.POINT p;
            if (!Native.GetCursorPos(out p)) return false;
            IntPtr h = Native.WindowFromPoint(p);
            if (h == IntPtr.Zero) return false;
            IntPtr root = Native.GetAncestor(h, GA_ROOT);
            if (root != IntPtr.Zero) h = root;
            if (h == IntPtr.Zero) return false;
            if (IsSystemWindow(h)) return false;
            hwnd = h;
            return true;
        }

        /// <summary>最大化 → 还原；否则 → 最小化。</summary>
        public bool CycleWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            if (Native.IsZoomed(hwnd)) return Native.ShowWindow(hwnd, 9);    // SW_RESTORE
            return Native.ShowWindow(hwnd, 6);                               // SW_MINIMIZE
        }

        public bool MaximizeWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            return Native.ShowWindow(hwnd, 3);                               // SW_MAXIMIZE
        }

        public bool TryGetCursor(out int x, out int y)
        {
            Native.POINT p;
            if (!Native.GetCursorPos(out p)) { x = 0; y = 0; return false; }
            x = p.X;
            y = p.Y;
            return true;
        }

        public bool TryGetVirtualScreen(out int x, out int y, out int width, out int height)
        {
            x = Native.GetSystemMetrics(76);                     // SM_XVIRTUALSCREEN
            y = Native.GetSystemMetrics(77);                     // SM_YVIRTUALSCREEN
            width = Native.GetSystemMetrics(78);                 // SM_CXVIRTUALSCREEN
            height = Native.GetSystemMetrics(79);                // SM_CYVIRTUALSCREEN
            if (width <= 0 || height <= 0)
            {
                x = 0;
                y = 0;
                width = Math.Max(1, ScreenWidth);
                height = Math.Max(1, ScreenHeight);
            }
            return true;
        }

        public bool TryGetWindowRect(IntPtr hwnd, out int x, out int y, out int width, out int height)
        {
            x = 0;
            y = 0;
            width = 1;
            height = 1;
            if (hwnd == IntPtr.Zero) return false;

            Native.RECT r;
            if (!Native.GetWindowRect(hwnd, out r)) return false;

            x = r.Left;
            y = r.Top;
            width = Math.Max(1, r.Right - r.Left);
            height = Math.Max(1, r.Bottom - r.Top);
            return true;
        }

        public void SetCursor(int x, int y)
        {
            Native.SetCursorPos(x, y);
        }

        public void MouseDown()
        {
            var arr = new Native.INPUT[1];
            arr[0].type = 0;                  // INPUT_MOUSE
            arr[0].u.mi.dwFlags = 0x0002;     // MOUSEEVENTF_LEFTDOWN
            ClickSound.Mark(ref arr[0]);      // 打标记：别给这次「程序发起的按下」再补一声点击音
            Injector.Post(arr);
        }

        public void MouseMoveTo(int x, int y)
        {
            int vx = Native.GetSystemMetrics(76);                    // SM_XVIRTUALSCREEN
            int vy = Native.GetSystemMetrics(77);                    // SM_YVIRTUALSCREEN
            int vw = Math.Max(2, Native.GetSystemMetrics(78));       // SM_CXVIRTUALSCREEN
            int vh = Math.Max(2, Native.GetSystemMetrics(79));       // SM_CYVIRTUALSCREEN

            int ax = (int)Math.Round((x - vx) * 65535.0 / (vw - 1));
            int ay = (int)Math.Round((y - vy) * 65535.0 / (vh - 1));
            if (ax < 0) ax = 0; else if (ax > 65535) ax = 65535;
            if (ay < 0) ay = 0; else if (ay > 65535) ay = 65535;

            var arr = new Native.INPUT[1];
            arr[0].type = 0;
            arr[0].u.mi.dx = ax;
            arr[0].u.mi.dy = ay;
            arr[0].u.mi.dwFlags = 0x0001 | 0x8000 | 0x4000;          // MOVE | ABSOLUTE | VIRTUALDESK
            Injector.Post(arr);
        }

        public void MouseUp()
        {
            var arr = new Native.INPUT[1];
            arr[0].type = 0;                  // INPUT_MOUSE
            arr[0].u.mi.dwFlags = 0x0004;     // MOUSEEVENTF_LEFTUP
            Injector.Post(arr);
        }

        /// <summary>构造单个中键按下/抬起事件，并打上点击音标记（手势音已响过，不重复）。</summary>
        internal static Native.INPUT BuildMiddleButton(uint flag)
        {
            var one = new Native.INPUT[1];
            one[0].type = 0;                  // INPUT_MOUSE
            one[0].u.mi.dwFlags = flag;
            ClickSound.Mark(ref one[0]);
            return one[0];
        }

        public void MiddleMouseDown()
        {
            Injector.Post(new[] { BuildMiddleButton(0x0020) });   // MOUSEEVENTF_MIDDLEDOWN
        }

        public void MiddleMouseUp()
        {
            Injector.Post(new[] { BuildMiddleButton(0x0040) });   // MOUSEEVENTF_MIDDLEUP
        }

        private const int GWL_STYLE = -16;
        private const int GWL_EXSTYLE = -20;
        private const int WS_CAPTION = 0x00C00000;
        private const int WS_THICKFRAME = 0x00040000;
        private const int WS_EX_TOPMOST = 0x00000008;
        private const int WS_EX_TOOLWINDOW = 0x00000080;

        private static bool IsSystemWindow(IntPtr h)
        {
            var cls = new StringBuilder(128);
            Native.GetClassNameW(h, cls, cls.Capacity);
            string className = cls.ToString();
            if (IsSystemWindowClass(className)) return true;

            int style = Native.GetWindowLong(h, GWL_STYLE);
            int exStyle = Native.GetWindowLong(h, GWL_EXSTYLE);

            Native.RECT winRect = new Native.RECT();
            Native.RECT monRect = new Native.RECT();
            bool hasMonitor = false;
            if (Native.GetWindowRect(h, out winRect))
            {
                IntPtr mon = Native.MonitorFromWindow(h, MONITOR_DEFAULTTONEAREST);
                if (mon != IntPtr.Zero)
                {
                    var mi = new Native.MONITORINFO { cbSize = Marshal.SizeOf(typeof(Native.MONITORINFO)) };
                    if (Native.GetMonitorInfoW(mon, ref mi))
                    {
                        monRect = mi.rcMonitor;
                        hasMonitor = true;
                    }
                }
            }

            string procName = "";
            try
            {
                uint pid;
                Native.GetWindowThreadProcessId(h, out pid);
                if (pid != 0)
                {
                    using (var p = Process.GetProcessById((int)pid))
                        procName = p.ProcessName ?? "";
                }
            }
            catch { }

            return IsNonDraggableWindow(className, procName, style, exStyle, winRect, monRect, hasMonitor);
        }

        /// <summary>
        /// 判定窗口是否属于不可拖动的系统宿主或全屏截屏遮罩层（纯函数，便于自检覆盖）。
        /// </summary>
        internal static bool IsNonDraggableWindow(
            string className,
            string processName,
            int style,
            int exStyle,
            Native.RECT winRect,
            Native.RECT monitorRect,
            bool hasMonitor)
        {
            if (IsSystemWindowClass(className)) return true;

            bool topmost = (exStyle & WS_EX_TOPMOST) != 0;
            bool toolWin = (exStyle & WS_EX_TOOLWINDOW) != 0;
            bool hasCaption = (style & WS_CAPTION) == WS_CAPTION;
            bool hasThickFrame = (style & WS_THICKFRAME) != 0;
            bool coversMonitor = hasMonitor
                && winRect.Left <= monitorRect.Left + 2
                && winRect.Top <= monitorRect.Top + 2
                && winRect.Right >= monitorRect.Right - 2
                && winRect.Bottom >= monitorRect.Bottom - 2;

            // 1. 通用全屏无边框置顶遮罩规则：覆盖 Win11/Win10 截图遮罩、SnowShot/Snipaste/PixPin/微信QQ截图等浮层
            if (topmost && !hasCaption && !hasThickFrame && coversMonitor) return true;

            // 2. 系统截图进程显式兜底：ScreenClippingHost 一律不可拖；SnippingTool 放行普通编辑器主窗，拦截其置顶/无缩放边框/工具浮层
            if (!string.IsNullOrEmpty(processName))
            {
                if (string.Equals(processName, "ScreenClippingHost", StringComparison.OrdinalIgnoreCase))
                    return true;
                if (string.Equals(processName, "SnippingTool", StringComparison.OrdinalIgnoreCase)
                    && (topmost || toolWin || !hasThickFrame || coversMonitor))
                    return true;
            }

            return false;
        }

        /// <summary>判定窗口类名是否属于桌面、任务栏、任务视图、系统截屏等不可拖动的系统宿主窗口。</summary>
        internal static bool IsSystemWindowClass(string className)
        {
            if (string.IsNullOrEmpty(className)) return false;
            return className == "Progman"
                || className == "WorkerW"
                || className == "Shell_TrayWnd"
                || className == "Shell_SecondaryTrayWnd"
                || className == "Windows.UI.Core.CoreWindow"
                || className == "XamlExplorerHostIslandWindow"          // Win11 任务视图 / Alt+Tab / 系统 XAML 浮层
                || className == "MultitaskingViewFrame"                 // Win10 任务视图 / Alt+Tab
                || className == "ForegroundStaging"                     // 系统切换过渡宿主
                || className == "TopLevelWindowForOverflowXamlIsland"   // Win11 任务栏溢出托盘
                || className == "TaskListThumbnailWnd"                  // 任务栏缩略图预览
                || className == "Microsoft-Windows-SnippingTool"        // Win11 截图工具遮罩宿主
                || className == "ScreenClippingWindow"                  // 系统屏幕剪辑浮层
                || className == "SnippingTool.CaptureOverlay"           // Win11 截图工具捕获覆盖层
                || className == "Xaml_WindowedPopupClass";              // WinUI3 系统浮层工具条（如截图顶部工具栏）
        }

        public static string ZoneName(SnapZone z)
        {
            switch (z)
            {
                case SnapZone.Left: return "左半屏";
                case SnapZone.Right: return "右半屏";
                case SnapZone.Maximize: return "最大化";
                case SnapZone.TopLeft: return "左上 1/4";
                case SnapZone.TopRight: return "右上 1/4";
                case SnapZone.BottomLeft: return "左下 1/4";
                case SnapZone.BottomRight: return "右下 1/4";
                default: return "无";
            }
        }

        public static string TitleOf(IntPtr h)
        {
            var sb = new StringBuilder(256);
            Native.GetWindowTextW(h, sb, sb.Capacity);
            string t = sb.ToString();
            return string.IsNullOrEmpty(t) ? "(无标题)" : t;
        }
    }
}
