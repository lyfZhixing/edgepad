using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace EdgePad
{
    public struct ForegroundWindowState
    {
        public IntPtr Hwnd;
        public string ProcessName;
        public string Title;
        public bool IsMaximized;
        public bool IsFullscreen;
        public bool IsSelf;
    }
    /// <summary>
    /// 前台窗口识别公共服务：提供进程名、窗口标题、友好应用名以及窗口置顶切换。
    /// 供 VideoMode、RadialMenuMode 等按软件分发的功能共用。
    /// </summary>
    public static class ForegroundApp
    {
        /// <summary>可注入的前台进程名获取器（测试用）。</summary>
        public static Func<string> ProcessResolver;
        /// <summary>可注入的前台窗口标题获取器（测试用）。</summary>
        public static Func<string> TitleResolver;

        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        private static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const int GWL_STYLE = -16;
        private const int GWL_EXSTYLE = -20;
        private const int WS_CAPTION = 0x00C00000;
        private const int WS_EX_TOPMOST = 0x00000008;
        private const uint MONITOR_DEFAULTTONEAREST = 2;
        private static readonly int SelfPid = Process.GetCurrentProcess().Id;

        /// <summary>纯函数判定窗口是否处于最大化或全屏状态（便于自检）。</summary>
        internal static void ClassifyWindowState(
            bool isZoomed,
            int style,
            Native.RECT winRect,
            Native.RECT monRect,
            Native.RECT workRect,
            bool hasMonitor,
            out bool isMaximized,
            out bool isFullscreen)
        {
            isMaximized = isZoomed;
            isFullscreen = false;
            if (!hasMonitor) return;

            bool coversMonitor = winRect.Left <= monRect.Left + 2
                && winRect.Top <= monRect.Top + 2
                && winRect.Right >= monRect.Right - 2
                && winRect.Bottom >= monRect.Bottom - 2;
            if (!coversMonitor) return;

            bool hasCaption = (style & WS_CAPTION) == WS_CAPTION;
            bool workSmallerThanMonitor = (workRect.Right - workRect.Left) < (monRect.Right - monRect.Left) - 2
                || (workRect.Bottom - workRect.Top) < (monRect.Bottom - monRect.Top) - 2;

            // 覆盖整个显示器（含任务栏）且无标题栏，或任务栏未自动隐藏时仍完整覆盖整个显示器（如 F11/播放器全屏）
            if (!hasCaption || workSmallerThanMonitor)
                isFullscreen = true;
        }

        /// <summary>读取当前前台窗口的进程、标题、最大化与全屏状态。</summary>
        public static ForegroundWindowState GetForegroundWindowState()
        {
            var st = new ForegroundWindowState { ProcessName = "", Title = "" };
            try
            {
                IntPtr hwnd = Native.GetForegroundWindow();
                if (hwnd == IntPtr.Zero) return st;
                IntPtr root = Native.GetAncestor(hwnd, 2); // GA_ROOT
                if (root != IntPtr.Zero) hwnd = root;
                st.Hwnd = hwnd;

                var cls = new StringBuilder(128);
                Native.GetClassNameW(hwnd, cls, cls.Capacity);
                string clsName = cls.ToString();
                // 桌面/任务栏视为无最大化与无全屏，回退通用方案
                if (clsName == "Progman" || clsName == "WorkerW" || clsName == "Shell_TrayWnd" || clsName == "Shell_SecondaryTrayWnd")
                    return st;

                uint pid;
                Native.GetWindowThreadProcessId(hwnd, out pid);
                if (pid == (uint)SelfPid)
                {
                    st.IsSelf = true;
                    st.ProcessName = "edgepad";
                    return st;
                }

                string rawProc = "";
                if (pid != 0)
                {
                    try
                    {
                        using (var proc = Process.GetProcessById((int)pid))
                            rawProc = proc.ProcessName ?? "";
                    }
                    catch { }
                }

                st.Title = ReadWindowText(hwnd);
                st.ProcessName = ResolveEffectiveProcess(rawProc, st.Title);

                bool zoomed = Native.IsZoomed(hwnd);
                int style = Native.GetWindowLong(hwnd, GWL_STYLE);
                Native.RECT winRect = new Native.RECT();
                Native.RECT monRect = new Native.RECT();
                Native.RECT workRect = new Native.RECT();
                bool hasMon = false;
                if (Native.GetWindowRect(hwnd, out winRect))
                {
                    IntPtr mon = Native.MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
                    if (mon != IntPtr.Zero)
                    {
                        var mi = new Native.MONITORINFO { cbSize = Marshal.SizeOf(typeof(Native.MONITORINFO)) };
                        if (Native.GetMonitorInfoW(mon, ref mi))
                        {
                            monRect = mi.rcMonitor;
                            workRect = mi.rcWork;
                            hasMon = true;
                        }
                    }
                }
                ClassifyWindowState(zoomed, style, winRect, monRect, workRect, hasMon, out st.IsMaximized, out st.IsFullscreen);
            }
            catch { }
            return st;
        }

        /// <summary>枚举当前正在运行的有主窗口进程名（已去重排序，排除 EdgePad 自身），用于方案程序拾取器。</summary>
        public static List<string> ListRunningAppProcesses()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var p in Process.GetProcesses())
                {
                    try
                    {
                        if (p.Id == SelfPid) continue;
                        if (p.MainWindowHandle == IntPtr.Zero) continue;
                        if (string.IsNullOrWhiteSpace(p.MainWindowTitle)) continue;
                        string name = NormalizeProc(p.ProcessName);
                        if (!string.IsNullOrEmpty(name)) set.Add(name);
                    }
                    catch { }
                    finally { try { p.Dispose(); } catch { } }
                }
            }
            catch { }
            var list = new List<string>(set);
            list.Sort(StringComparer.OrdinalIgnoreCase);
            return list;
        }

        public static string GetProcessName()
        {
            if (ProcessResolver != null)
            {
                try { return NormalizeProc(ProcessResolver()); }
                catch { return ""; }
            }
            try
            {
                IntPtr hwnd = Native.GetForegroundWindow();
                if (hwnd == IntPtr.Zero) return "";
                uint pid;
                Native.GetWindowThreadProcessId(hwnd, out pid);
                if (pid == 0) return "";
                using (var proc = Process.GetProcessById((int)pid))
                    return NormalizeProc(proc.ProcessName);
            }
            catch { return ""; }
        }

        public static string GetWindowTitle()
        {
            if (TitleResolver != null)
            {
                try { return TitleResolver() ?? ""; }
                catch { return ""; }
            }
            try
            {
                IntPtr hwnd = Native.GetForegroundWindow();
                if (hwnd == IntPtr.Zero) return "";
                string title = ReadWindowText(hwnd);
                if (string.IsNullOrWhiteSpace(title))
                {
                    IntPtr root = Native.GetAncestor(hwnd, 2); // GA_ROOT
                    if (root != IntPtr.Zero && root != hwnd)
                        title = ReadWindowText(root);
                }
                return title;
            }
            catch { return ""; }
        }

        private static string ReadWindowText(IntPtr hwnd)
        {
            var sb = new StringBuilder(512);
            Native.GetWindowTextW(hwnd, sb, sb.Capacity);
            return sb.ToString();
        }

        /// <summary>
        /// 结合窗口标题解析实际生效的逻辑进程名：
        /// 解决 WPS Office 整合模式（All-in-One）下文字/表格/演示/PDF 共用 wps.exe 进程导致全部误判为 Word 的问题。
        /// </summary>
        public static string ResolveEffectiveProcess(string rawProc, string windowTitle)
        {
            string proc = NormalizeProc(rawProc);
            if (proc != "wps" && proc != "wpsoffice" && proc != "ksolaunch")
                return proc;

            string title = windowTitle ?? "";
            if (string.IsNullOrWhiteSpace(title)) return proc;

            // 1. WPS 表格（Excel）
            if (HasExtension(title, ".xlsx") || HasExtension(title, ".xls")
                || HasExtension(title, ".xlsm") || HasExtension(title, ".xlsb")
                || HasExtension(title, ".et") || HasExtension(title, ".ett")
                || HasExtension(title, ".csv")
                || ContainsIgnoreCase(title, "WPS 表格") || ContainsIgnoreCase(title, "WPS表格")
                || ContainsIgnoreCase(title, "Spreadsheets") || ContainsIgnoreCase(title, "工作簿"))
            {
                return "et";
            }

            // 2. WPS 演示（PowerPoint）
            if (HasExtension(title, ".pptx") || HasExtension(title, ".ppt")
                || HasExtension(title, ".pptm") || HasExtension(title, ".dps")
                || HasExtension(title, ".dpt") || HasExtension(title, ".potx")
                || ContainsIgnoreCase(title, "WPS 演示") || ContainsIgnoreCase(title, "WPS演示")
                || ContainsIgnoreCase(title, "Presentation") || ContainsIgnoreCase(title, "演示文稿"))
            {
                return "wpp";
            }

            // 3. WPS PDF（不误匹配 Word，回落到通用配置或用户自定义 PDF 配置）
            if (HasExtension(title, ".pdf") || ContainsIgnoreCase(title, "WPS PDF"))
            {
                return "wpspdf";
            }

            // 4. WPS 文字（Word）
            return "wps";
        }

        private static bool ContainsIgnoreCase(string text, string value)
        {
            return text.IndexOf(value, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>匹配文件扩展名（要求扩展名后为字符串结尾或非字母数字边界，避免 .et 误匹配 .net 等）。</summary>
        private static bool HasExtension(string title, string ext)
        {
            int idx = 0;
            while (idx < title.Length)
            {
                int pos = title.IndexOf(ext, idx, StringComparison.OrdinalIgnoreCase);
                if (pos < 0) return false;
                // 扩展名前不能紧跟另一个点（如 ..et）
                bool leftOk = pos > 0 && title[pos - 1] != '.';
                int end = pos + ext.Length;
                bool rightOk = end >= title.Length || !char.IsLetterOrDigit(title[end]);
                if (leftOk && rightOk) return true;
                idx = pos + 1;
            }
            return false;
        }

        public static string NormalizeProc(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "";
            string s = name.Trim().ToLowerInvariant();
            if (s.EndsWith(".exe", StringComparison.Ordinal))
                s = s.Substring(0, s.Length - 4);
            return s;
        }

        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_SHOWWINDOW = 0x0040;
        private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;

        /// <summary>计算窗口幂等贴左/右半屏的目标窗口矩形（含 DWM 隐形边框补偿，纯函数便于自检）。</summary>
        internal static Native.RECT ComputeSnapHalfRect(
            Native.RECT work,
            Native.RECT winRect,
            Native.RECT extFrame,
            bool hasExtFrame,
            bool left)
        {
            int workW = Math.Max(1, work.Right - work.Left);
            int halfW = workW / 2;
            int tx = left ? work.Left : (work.Left + halfW);
            int tw = left ? halfW : (work.Right - tx);
            int ty = work.Top;
            int th = Math.Max(1, work.Bottom - work.Top);

            int padL = 0, padT = 0, padR = 0, padB = 0;
            if (hasExtFrame)
            {
                padL = ClampPad(extFrame.Left - winRect.Left);
                padT = ClampPad(extFrame.Top - winRect.Top);
                padR = ClampPad(winRect.Right - extFrame.Right);
                padB = ClampPad(winRect.Bottom - extFrame.Bottom);
            }

            return new Native.RECT
            {
                Left = tx - padL,
                Top = ty - padT,
                Right = tx + tw + padR,
                Bottom = ty + th + padB
            };
        }

        private static int ClampPad(int v)
        {
            if (v < 0) return 0;
            if (v > 24) return 24;
            return v;
        }

        /// <summary>
        /// 幂等将当前前台窗口贴到当前显示器左半屏或右半屏：
        /// 避免 Windows 原生 Win+Left / Win+Right 的循环切换导致已贴左窗口再左滑被甩到右半屏。
        /// </summary>
        public static bool SnapForegroundHalf(bool left)
        {
            try
            {
                IntPtr hwnd = Native.GetForegroundWindow();
                if (hwnd == IntPtr.Zero) return false;
                IntPtr root = Native.GetAncestor(hwnd, 2); // GA_ROOT
                if (root != IntPtr.Zero) hwnd = root;

                var cls = new StringBuilder(128);
                Native.GetClassNameW(hwnd, cls, cls.Capacity);
                if (SystemWindowTarget.IsSystemWindowClass(cls.ToString())) return false;

                if (Native.IsZoomed(hwnd))
                    Native.ShowWindow(hwnd, 9); // SW_RESTORE

                IntPtr mon = Native.MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
                if (mon == IntPtr.Zero) return false;
                var mi = new Native.MONITORINFO { cbSize = Marshal.SizeOf(typeof(Native.MONITORINFO)) };
                if (!Native.GetMonitorInfoW(mon, ref mi)) return false;

                Native.RECT winRect = new Native.RECT();
                Native.RECT extFrame = new Native.RECT();
                bool hasWin = Native.GetWindowRect(hwnd, out winRect);
                bool hasExt = hasWin
                    && Native.DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out extFrame, Marshal.SizeOf(typeof(Native.RECT))) == 0;

                var dst = ComputeSnapHalfRect(mi.rcWork, winRect, extFrame, hasExt, left);
                return Native.SetWindowPos(hwnd, IntPtr.Zero, dst.Left, dst.Top,
                    Math.Max(1, dst.Right - dst.Left), Math.Max(1, dst.Bottom - dst.Top),
                    SWP_NOZORDER | SWP_NOACTIVATE | SWP_SHOWWINDOW);
            }
            catch { return false; }
        }

        /// <summary>直接最大化当前前台窗口（即使窗口当前处于左/右半屏贴边状态也会真正最大化，不会变成 1/4 屏）。</summary>
        public static bool MaximizeForegroundWindow()
        {
            try
            {
                IntPtr hwnd = Native.GetForegroundWindow();
                if (hwnd == IntPtr.Zero) return false;
                IntPtr root = Native.GetAncestor(hwnd, 2); // GA_ROOT
                if (root != IntPtr.Zero) hwnd = root;
                return Native.ShowWindow(hwnd, 3); // SW_MAXIMIZE
            }
            catch { return false; }
        }

        /// <summary>在最大化与还原之间切换当前前台窗口。</summary>
        public static bool ToggleForegroundMaximize()
        {
            try
            {
                IntPtr hwnd = Native.GetForegroundWindow();
                if (hwnd == IntPtr.Zero) return false;
                IntPtr root = Native.GetAncestor(hwnd, 2); // GA_ROOT
                if (root != IntPtr.Zero) hwnd = root;
                return Native.ShowWindow(hwnd, Native.IsZoomed(hwnd) ? 9 : 3); // SW_RESTORE : SW_MAXIMIZE
            }
            catch { return false; }
        }

        /// <summary>切换当前前台窗口的置顶状态（WS_EX_TOPMOST）。返回切换后是否置顶。</summary>
        public static bool ToggleForegroundTopmost(out bool isTopmost)
        {
            isTopmost = false;
            try
            {
                IntPtr hwnd = Native.GetForegroundWindow();
                if (hwnd == IntPtr.Zero) return false;
                int ex = Native.GetWindowLong(hwnd, GWL_EXSTYLE);
                bool currentlyTop = (ex & WS_EX_TOPMOST) != 0;
                IntPtr insertAfter = currentlyTop ? HWND_NOTOPMOST : HWND_TOPMOST;
                bool ok = Native.SetWindowPos(hwnd, insertAfter, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
                isTopmost = !currentlyTop;
                return ok;
            }
            catch { return false; }
        }
    }
}
