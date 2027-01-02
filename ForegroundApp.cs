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

        // 前台轮询每 250ms 一次；同一窗口反复 Process.GetProcessById 会不停开进程句柄
        // （装了安全软件时还可能被逐个拦截，拖慢界面线程）。按 PID 缓存 2 秒。
        private static readonly object ProcNameGate = new object();
        private static uint _procNamePid;
        private static string _procNameValue = "";
        private static long _procNameAtMs;

        private static string GetProcessNameByPid(uint pid)
        {
            long now = Environment.TickCount64;
            lock (ProcNameGate)
            {
                if (_procNamePid == pid && _procNameValue.Length > 0 && now - _procNameAtMs < 2000)
                    return _procNameValue;
            }
            string raw = "";
            try
            {
                using (var proc = Process.GetProcessById((int)pid))
                    raw = proc.ProcessName ?? "";
            }
            catch { }
            lock (ProcNameGate)
            {
                _procNamePid = pid;
                _procNameValue = raw;
                _procNameAtMs = now;
            }
            return raw;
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

                string rawProc = pid != 0 ? GetProcessNameByPid(pid) : "";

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

        /// <summary>进程友好名称缓存（proc → 文件说明/产品名），用于拾取器与选中标签展示。</summary>
        private static readonly Dictionary<string, string> FriendlyNameCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static readonly object FriendlyGate = new object();

        /// <summary>读取进程主模块版本信息中的友好名称（如 微信 / Microsoft Edge / Visual Studio Code），失败回退进程名。</summary>
        private static string ResolveFriendlyName(Process p)
        {
            string fallback = "";
            try { fallback = p.ProcessName ?? ""; } catch { }
            try
            {
                string path = null;
                try { path = p.MainModule != null ? p.MainModule.FileName : null; } catch { }
                if (!string.IsNullOrEmpty(path) && System.IO.File.Exists(path))
                {
                    var vi = FileVersionInfo.GetVersionInfo(path);
                    string fd = (vi.FileDescription ?? "").Trim();
                    string prod = (vi.ProductName ?? "").Trim();
                    if (fd.Length > 0) return fd;
                    if (prod.Length > 0) return prod;
                }
            }
            catch { }
            return string.IsNullOrEmpty(fallback) ? "" : NormalizeProc(fallback);
        }

        /// <summary>记录某进程的友好名称（拾取时顺手缓存，后续离线展示也能显示中文名）。</summary>
        public static void RememberFriendlyName(string proc, string friendly)
        {
            string key = NormalizeProc(proc);
            if (string.IsNullOrEmpty(key) || string.IsNullOrWhiteSpace(friendly)) return;
            lock (FriendlyGate)
            {
                if (FriendlyNameCache.Count > 512) FriendlyNameCache.Clear();   // 上限保护：长期运行不无限增长
                FriendlyNameCache[key] = friendly.Trim();
            }
        }

        /// <summary>获取进程友好名称；未缓存时尝试在当前运行进程中查找并解析文件说明，最终回退进程名。</summary>
        public static string GetFriendlyName(string proc)
        {
            string key = NormalizeProc(proc);
            if (string.IsNullOrEmpty(key)) return "";
            lock (FriendlyGate)
            {
                string cached;
                if (FriendlyNameCache.TryGetValue(key, out cached) && !string.IsNullOrEmpty(cached)) return cached;
            }
            string friendly = "";
            try
            {
                // 优先用保留连字符的原始进程名查询（如 mpc-hc64 / tvbox-desktop），未命中再退回归一化名
                string raw = (proc ?? "").Trim();
                if (raw.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    raw = raw.Substring(0, raw.Length - 4);
                var candidates = !string.IsNullOrEmpty(raw) && !string.Equals(raw, key, StringComparison.OrdinalIgnoreCase)
                    ? new[] { raw, key }
                    : new[] { key };
                foreach (var cname in candidates)
                {
                    foreach (var p in Process.GetProcessesByName(cname))
                    {
                        try
                        {
                            friendly = ResolveFriendlyName(p);
                            if (!string.IsNullOrEmpty(friendly) && !string.Equals(friendly, key, StringComparison.OrdinalIgnoreCase)) break;
                        }
                        catch { }
                        finally { try { p.Dispose(); } catch { } }
                    }
                    if (!string.IsNullOrEmpty(friendly)) break;
                }
            }
            catch { }
            if (string.IsNullOrEmpty(friendly)) friendly = key;
            lock (FriendlyGate)
            {
                if (FriendlyNameCache.Count > 512) FriendlyNameCache.Clear();
                FriendlyNameCache[key] = friendly;
            }
            return friendly;
        }

        /// <summary>格式化程序展示名：中文/友好名 + 进程名，如「微信（wechat）」；无友好名时仅显示进程名。</summary>
        public static string GetAppDisplayLabel(string proc)
        {
            string key = NormalizeProc(proc);
            if (string.IsNullOrEmpty(key)) return "";
            string friendly = GetFriendlyName(key);
            if (string.IsNullOrEmpty(friendly) || string.Equals(friendly, key, StringComparison.OrdinalIgnoreCase))
                return key;
            return friendly + "（" + key + "）";
        }

        /// <summary>
        /// 按屏幕物理坐标获取其下方真实顶层窗口（跳过本进程窗口、不可见/最小化/工具窗口与桌面外壳），
        /// 用于全屏拾取遮罩在自身覆盖屏幕时仍能准确识别鼠标所指的目标程序。
        /// </summary>
        public static bool TryDescribeWindowAtPoint(int screenX, int screenY, out string proc, out string friendly, out string title)
        {
            proc = ""; friendly = ""; title = "";
            IntPtr found = IntPtr.Zero;
            string foundProc = "", foundFriendly = "", foundTitle = "";
            try
            {
                Native.EnumWindows((h, lp) =>
                {
                    if (h == IntPtr.Zero || !Native.IsWindowVisible(h) || Native.IsIconic(h)) return true;
                    uint pid;
                    Native.GetWindowThreadProcessId(h, out pid);
                    if (pid == 0 || pid == (uint)SelfPid) return true;

                    int ex = Native.GetWindowLong(h, GWL_EXSTYLE);
                    if ((ex & 0x00000080) != 0) return true; // WS_EX_TOOLWINDOW
                    if ((ex & 0x08000000) != 0) return true; // WS_EX_NOACTIVATE 悬浮提示类窗口

                    int cloaked = 0;
                    try { if (Native.DwmGetWindowAttribute(h, 14, out cloaked, sizeof(int)) == 0 && cloaked != 0) return true; }
                    catch { }

                    Native.RECT r;
                    if (!Native.GetWindowRect(h, out r)) return true;
                    if (screenX < r.Left || screenX >= r.Right || screenY < r.Top || screenY >= r.Bottom) return true;

                    var cls = new StringBuilder(128);
                    Native.GetClassNameW(h, cls, cls.Capacity);
                    string clsName = cls.ToString();
                    if (clsName == "Progman" || clsName == "WorkerW" || clsName == "Shell_TrayWnd"
                        || clsName == "Shell_SecondaryTrayWnd" || clsName == "EdgeUiInputTopWndClass")
                        return true;

                    string raw = "";
                    try
                    {
                        using (var p = Process.GetProcessById((int)pid))
                        {
                            raw = NormalizeProc(p.ProcessName);
                            foundFriendly = ResolveFriendlyName(p);
                        }
                    }
                    catch { }
                    if (string.IsNullOrEmpty(raw)) return true;

                    found = h;
                    foundProc = raw;
                    foundTitle = ReadWindowText(h);
                    return false; // 找到 z 序最靠前的目标窗口
                }, IntPtr.Zero);
            }
            catch { }
            if (found == IntPtr.Zero || string.IsNullOrEmpty(foundProc)) return false;
            proc = foundProc;
            friendly = string.IsNullOrEmpty(foundFriendly) ? GetFriendlyName(foundProc) : foundFriendly;
            title = foundTitle ?? "";
            RememberFriendlyName(proc, friendly);
            return true;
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
                return NormalizeProc(GetProcessNameByPid(pid));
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
            // 进程名不含空格/连字符：用户从显示名录入（如「TVBox Desktop」→ tvboxdesktop、
            // 「MPC-HC64」→ mpchc64）时与真实进程名 mpc-hc64 / tvbox-desktop 等价匹配
            if (s.IndexOf(' ') >= 0 || s.IndexOf('\t') >= 0 || s.IndexOf('-') >= 0)
                s = s.Replace(" ", "").Replace("\t", "").Replace("-", "");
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

        /// <summary>当前前台窗口在水平方向上的贴边状态（纯函数判定，便于自检）。</summary>
        internal enum SnapHalfSide { None = 0, Left = 1, Right = 2 }

        /// <summary>
        /// 判断窗口是否已经贴在某侧半屏：要求可见边界与当前显示器工作区左右半屏吻合（容差 6px）。
        /// 最大化 / 全屏不视为半屏贴边，交给系统原生 Win+方向键处理。
        /// </summary>
        internal static SnapHalfSide ClassifySnapHalf(
            Native.RECT work, Native.RECT frame, bool hasFrame, bool isZoomed, bool isFullscreen)
        {
            if (!hasFrame || isZoomed || isFullscreen) return SnapHalfSide.None;
            int workW = Math.Max(1, work.Right - work.Left);
            if (frame.Right - frame.Left < workW / 3) return SnapHalfSide.None; // 明显窄于半屏的普通窗口
            const int tol = 6;
            bool topBottomOk = Math.Abs(frame.Top - work.Top) <= tol
                && Math.Abs(frame.Bottom - work.Bottom) <= tol;
            if (!topBottomOk) return SnapHalfSide.None;

            int mid = work.Left + workW / 2;
            bool leftOk = Math.Abs(frame.Left - work.Left) <= tol
                && Math.Abs(frame.Right - mid) <= tol;
            if (leftOk) return SnapHalfSide.Left;

            bool rightOk = Math.Abs(frame.Left - mid) <= tol
                && Math.Abs(frame.Right - work.Right) <= tol;
            if (rightOk) return SnapHalfSide.Right;
            return SnapHalfSide.None;
        }

        /// <summary>
        /// 窗口贴左 / 贴右半屏请求：
        /// 恢复系统原生 Win+Left / Win+Right 注入 —— 动画、两步切换（先还原成窗口化，再贴另一侧）全部由 Windows 自身处理，
        /// 且只是把按键异步投递到注入线程，不在 UI 线程同步等待其他进程窗口（解决 Edge 多标签时连续贴边卡顿数秒）。
        /// 仅对“已经贴在同侧半屏”的重复请求做幂等拦截，避免 Win11 循环贴边把已贴左窗口甩到右半屏（Excel 跳反修复保留）。
        /// </summary>
        public static bool RequestSnapHalf(bool left)
        {
            string chord = left ? "Win+Left" : "Win+Right";
            try
            {
                IntPtr hwnd = Native.GetForegroundWindow();
                if (hwnd != IntPtr.Zero)
                {
                    IntPtr root = Native.GetAncestor(hwnd, 2); // GA_ROOT
                    if (root != IntPtr.Zero) hwnd = root;

                    var cls = new StringBuilder(128);
                    Native.GetClassNameW(hwnd, cls, cls.Capacity);
                    if (!SystemWindowTarget.IsSystemWindowClass(cls.ToString()))
                    {
                        bool zoomed = Native.IsZoomed(hwnd);
                        IntPtr mon = Native.MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
                        Native.MONITORINFO mi = new Native.MONITORINFO { cbSize = Marshal.SizeOf(typeof(Native.MONITORINFO)) };
                        if (mon != IntPtr.Zero && Native.GetMonitorInfoW(mon, ref mi))
                        {
                            Native.RECT winRect = new Native.RECT();
                            Native.RECT extFrame = new Native.RECT();
                            bool hasWin = Native.GetWindowRect(hwnd, out winRect);
                            bool hasExt = false;
                            if (hasWin)
                                hasExt = Native.DwmGetWindowAttribute(
                                    hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out extFrame, Marshal.SizeOf(typeof(Native.RECT))) == 0;
                            Native.RECT frame = hasExt ? extFrame : winRect;
                            bool hasFrame = hasWin || hasExt;
                            bool fullscreen = !hasFrame ? false
                                : frame.Left <= mi.rcMonitor.Left + 2 && frame.Top <= mi.rcMonitor.Top + 2
                                  && frame.Right >= mi.rcMonitor.Right - 2 && frame.Bottom >= mi.rcMonitor.Bottom - 2;
                            var side = ClassifySnapHalf(mi.rcWork, frame, hasFrame, zoomed, fullscreen);
                            if ((left && side == SnapHalfSide.Left) || (!left && side == SnapHalfSide.Right))
                                return true; // 已贴在该侧半屏：吞掉重复请求，保持原状不跳反
                        }
                    }
                }
            }
            catch { }
            return KeySender.SendChord(chord);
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
