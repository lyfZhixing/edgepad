using System;
using System.Collections.Generic;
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
        bool IsMaximized(IntPtr hwnd);
        void Restore(IntPtr hwnd);
        void SetWindowRect(IntPtr hwnd, int x, int y, int width, int height);
    }

    /// <summary>
    /// “按住自定义按键/组合键 + 拖动窗口手势 = 调整窗口大小”的按键配置与检测。
    /// 配置为规范化组合键字符串（如 Alt、Ctrl+Alt、Ctrl+Shift+F6）或 none（停用），由用户录制，不写死候选。
    /// 只用 GetAsyncKeyState 读取物理按键状态，不注入任何键盘事件，也不拦截按键，
    /// 因此不会影响游戏/输入法/Office/浏览器等其它软件的原生按键与组合键。
    /// </summary>
    public static class DragResizeModifier
    {
        public const string None = "none";
        public const string Default = "Alt";

        /// <summary>规范化为“修饰键在前（Ctrl→Shift→Alt→Win）+ 其余按键按输入顺序”的组合键；无法识别时返回 none。</summary>
        public static string Normalize(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) return Default;
            string raw = key.Trim();
            if (string.Equals(raw, None, StringComparison.OrdinalIgnoreCase)
                || raw == "不启用" || raw == "未启用" || raw == "停用")
                return None;

            bool ctrl = false, shift = false, alt = false, win = false;
            var others = new List<string>();
            foreach (string part in raw.Split('+'))
            {
                string t = part.Trim();
                if (t.Length == 0) return None;
                ushort vk = KeyNames.Vk(t);
                if (vk == 0) return None;
                switch (vk)
                {
                    case 0x11: ctrl = true; break;
                    case 0x10: shift = true; break;
                    case 0x12: alt = true; break;
                    case 0x5B: case 0x5C: win = true; break;
                    default:
                        string name = KeyNames.Of(vk);
                        if (name == null) return None;
                        if (!others.Contains(name)) others.Add(name);
                        break;
                }
            }
            var sb = new StringBuilder();
            if (ctrl) sb.Append("Ctrl+");
            if (shift) sb.Append("Shift+");
            if (alt) sb.Append("Alt+");
            if (win) sb.Append("Win+");
            foreach (string o in others) sb.Append(o).Append('+');
            if (sb.Length == 0) return None;
            return sb.ToString(0, sb.Length - 1);
        }

        public static string DisplayName(string key)
        {
            string norm = Normalize(key);
            return norm == None ? "不启用" : norm;
        }

        /// <summary>组合键里的每个按键都处于按下状态才算命中（Ctrl/Shift/Alt/Win 左右任一侧按下均可）。</summary>
        public static bool IsHeld(string key, Func<int, bool> isDown)
        {
            if (isDown == null) return false;
            string norm = Normalize(key);
            if (norm == None) return false;
            foreach (string token in norm.Split('+'))
            {
                ushort vk = KeyNames.Vk(token);
                if (vk == 0 || !IsTokenDown(vk, isDown)) return false;
            }
            return true;
        }

        private static bool IsTokenDown(ushort vk, Func<int, bool> isDown)
        {
            switch (vk)
            {
                case 0x11: return isDown(0xA2) || isDown(0xA3) || isDown(0x11);   // VK_LCONTROL / VK_RCONTROL
                case 0x10: return isDown(0xA0) || isDown(0xA1) || isDown(0x10);   // VK_LSHIFT / VK_RSHIFT
                case 0x12: return isDown(0xA4) || isDown(0xA5) || isDown(0x12);   // VK_LMENU / VK_RMENU
                case 0x5B: case 0x5C: return isDown(0x5B) || isDown(0x5C);        // VK_LWIN / VK_RWIN
                default: return isDown(vk);
            }
        }

        public static bool IsHeld(string key)
        {
            return IsHeld(key, vk => (Native.GetAsyncKeyState(vk) & 0x8000) != 0);
        }
    }

    /// <summary>窗口缩放几何计算（纯函数，便于自检覆盖）。</summary>
    public static class WindowResizeMath
    {
        public const int EdgeLeft = 1, EdgeTop = 2, EdgeRight = 4, EdgeBottom = 8;
        public const int DefaultGrip = 24;
        public const int MinWidth = 160, MinHeight = 110;

        /// <summary>靠近哪条/哪几条边：角落返回两条边，中心返回 0（由拖动方向决定）。</summary>
        public static int ClassifyEdges(int cursorX, int cursorY, int wx, int wy, int ww, int wh, int grip = DefaultGrip)
        {
            if (grip < 4) grip = 4;
            int left = cursorX - wx, right = wx + ww - cursorX;
            int top = cursorY - wy, bottom = wy + wh - cursorY;
            int gx = Math.Min(grip, Math.Max(4, ww / 4));
            int gy = Math.Min(grip, Math.Max(4, wh / 4));
            int mask = 0;
            if (left <= gx || right <= gx)
            {
                if (left <= right) mask |= EdgeLeft; else mask |= EdgeRight;
            }
            if (top <= gy || bottom <= gy)
            {
                if (top <= bottom) mask |= EdgeTop; else mask |= EdgeBottom;
            }
            return mask;
        }

        /// <summary>从窗口中间起拖时，按拖动方向决定缩放的边。</summary>
        public static int DirectionalEdges(double dx, double dy)
        {
            if (dx == 0 && dy == 0) return 0;
            if (Math.Abs(dx) >= Math.Abs(dy)) return dx > 0 ? EdgeRight : EdgeLeft;
            return dy > 0 ? EdgeBottom : EdgeTop;
        }

        /// <summary>按基准矩形和累计位移计算缩放后的矩形，保证不小于最小宽高。</summary>
        public static void ApplyResize(int mask, int baseX, int baseY, int baseW, int baseH,
            int dx, int dy, out int x, out int y, out int w, out int h)
        {
            x = baseX; y = baseY; w = baseW; h = baseH;
            if (baseW < 1) baseW = 1;
            if (baseH < 1) baseH = 1;

            if ((mask & EdgeLeft) != 0)
            {
                int right = baseX + baseW;
                int nx = baseX + dx;
                if (nx > right - MinWidth) nx = right - MinWidth;
                x = nx;
                w = right - nx;
            }
            else if ((mask & EdgeRight) != 0)
            {
                w = Math.Max(MinWidth, baseW + dx);
            }

            if ((mask & EdgeTop) != 0)
            {
                int bottom = baseY + baseH;
                int ny = baseY + dy;
                if (ny > bottom - MinHeight) ny = bottom - MinHeight;
                y = ny;
                h = bottom - ny;
            }
            else if ((mask & EdgeBottom) != 0)
            {
                h = Math.Max(MinHeight, baseH + dy);
            }
        }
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
            // 跨进程调用必须用 ShowWindowAsync：同步 ShowWindow 会阻塞在手势线程里，
            // 且目标窗口的缩小动画/状态切换可能没走完，之后从任务视图/任务栏恢复时会出现
            // “先显示成任务栏小缩略图再放大”的突兀过渡。异步投递让目标窗口按原生路径完成最小化。
            if (Native.IsZoomed(hwnd)) return Native.ShowWindowAsync(hwnd, 9);    // SW_RESTORE
            return Native.ShowWindowAsync(hwnd, 6);                               // SW_MINIMIZE
        }

        public bool MaximizeWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            return Native.ShowWindowAsync(hwnd, 3);                               // SW_MAXIMIZE
        }

        public bool IsMaximized(IntPtr hwnd)
        {
            return hwnd != IntPtr.Zero && Native.IsZoomed(hwnd);
        }

        public void Restore(IntPtr hwnd)
        {
            if (hwnd != IntPtr.Zero) Native.ShowWindow(hwnd, 9);
        }

        public void SetWindowRect(IntPtr hwnd, int x, int y, int width, int height)
        {
            if (hwnd == IntPtr.Zero) return;
            Native.SetWindowPos(hwnd, IntPtr.Zero, x, y, width, height, SWP_NOZORDER | SWP_NOACTIVATE);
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
