using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace EdgePad
{
    /// <summary>
    /// 在极短时间窗内吞掉鼠标左键事件，用于抑制系统“点按即点击”合成的那次点击。
    /// <para>
    /// 钩子装在**独立线程**上：低级鼠标钩子的回调是由“安装它的那个线程”执行的消息，
    /// 只要挂在那儿，全系统的每一次鼠标事件（包括移动）都要先排到那个线程。
    /// 以前它装在 WPF 界面线程上——界面每帧重绘几毫秒，全系统的鼠标就跟着卡几毫秒，
    /// 表现就是“正常操作明显发飘/卡顿”。现在那个线程只做一件事：等消息、判时间窗。
    /// </para>
    /// <para>
    /// 起线程/装钩子都不在调用方等待：实测第一次 SetWindowsHookEx 前后能卡住调用线程 1 秒以上，
    /// 而调用方是“收到触控板报文”的输入线程——那 1 秒就是一次肉眼可见的卡死。
    /// </para>
    /// </summary>
    public static class ClickSuppressor
    {
        private const int WH_MOUSE_LL = 14;
        private const int WM_MOUSEMOVE = 0x0200;
        private const int WM_LBUTTONDOWN = 0x0201;
        private const int WM_LBUTTONUP = 0x0202;
        private const int WM_LBUTTONDBLCLK = 0x0203;
        private const int WM_RBUTTONDOWN = 0x0204;
        private const int WM_RBUTTONUP = 0x0205;
        private const int WM_RBUTTONDBLCLK = 0x0206;
        private const int WM_MBUTTONDOWN = 0x0207;
        private const int WM_MBUTTONUP = 0x0208;
        private const int WM_MBUTTONDBLCLK = 0x0209;
        private const int WM_MOUSEWHEEL = 0x020A;
        private const int WM_XBUTTONDOWN = 0x020B;
        private const int WM_MOUSEHWHEEL = 0x020E;
        private const uint WM_QUIT = 0x0012;

        private const int LLMHF_INJECTED = 0x00000001;
        private const int LLMHF_LOWER_IL_INJECTED = 0x00000002;
        private const ulong MI_WP_SIGNATURE = 0xFF515700UL;
        private const ulong MI_WP_SIGNATURE_MASK = 0xFFFFFF00UL;

        [StructLayout(LayoutKind.Sequential)]
        private struct MSLLHOOKSTRUCT
        {
            public POINT pt;
            public int mouseData;
            public int flags;
            public int time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int x, y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam;
            public IntPtr lParam;
            public int time;
            public int ptX;
            public int ptY;
        }

        private delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookExW(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);
        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")]
        private static extern int GetMessageW(out MSG msg, IntPtr hWnd, uint min, uint max);
        [DllImport("user32.dll")]
        private static extern bool PeekMessageW(out MSG msg, IntPtr hWnd, uint min, uint max, uint remove);
        [DllImport("user32.dll")]
        private static extern bool TranslateMessage(ref MSG msg);
        [DllImport("user32.dll")]
        private static extern IntPtr DispatchMessageW(ref MSG msg);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool PostThreadMessageW(int threadId, uint msg, IntPtr w, IntPtr l);
        [DllImport("kernel32.dll")]
        private static extern int GetCurrentThreadId();
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandleW(string name);

        private static readonly object Gate = new object();

        private static HookProc _proc;          // 必须持有委托，否则会被 GC 回收
        private static volatile IntPtr _hook = IntPtr.Zero;
        private static Thread _thread;
        private static int _threadId;
        private static long _suppressUntilMs;
        private static long _suppressNativeLeftUntilMs;   // 单指静止按住左键松开后，吞掉系统补发的原生轻点点击
        private static long _freezeUntilMs;
        private static long _absTouchFreezeUntilMs;
        private static long _externalMouseUntilMs;
        private static int _swallowed;
        private static int _nativeLeftSwallowed;
        private static long _installMs = -1;
        private static long _startAt = -1;

        public static int Swallowed { get { return _swallowed; } }
        public static int NativeLeftSwallowed { get { return System.Threading.Volatile.Read(ref _nativeLeftSwallowed); } }
        public static int HookThreadId { get { return _threadId; } }
        public static bool Installed { get { return _hook != IntPtr.Zero; } }
        /// <summary>钩子装好用了多久（毫秒，-1 = 还没装完）。</summary>
        public static long InstallMs { get { return _installMs; } }

        public static event Action<string> Log;

        /// <summary>
        /// 独立鼠标钩子线程上的高频移动回调 (x, y, tickMs)。
        /// 订阅方必须极快返回（纯算术/无分配），切勿阻塞钩子线程。
        /// </summary>
        public static Action<int, int, long> MouseMoved;

        /// <summary>起钩子线程（幂等、不阻塞）。启动时调一次，之后全系统鼠标事件都走那个空闲线程。</summary>
        public static void EnsureInstalled()
        {
            if (_hook != IntPtr.Zero) return;
            lock (Gate)
            {
                if (_thread != null && _thread.IsAlive) return;
                _startAt = Environment.TickCount64;
                _thread = new Thread(HookThread) { IsBackground = true, Name = "EdgePad.MouseHook" };
                _thread.Start();
            }
        }

        /// <summary>等钩子装好（只给自检用；正常路径不要等）。</summary>
        public static bool WaitInstalled(int ms)
        {
            EnsureInstalled();
            long until = Environment.TickCount64 + Math.Max(0, ms);
            while (Environment.TickCount64 < until)
            {
                if (_hook != IntPtr.Zero) return true;
                Thread.Sleep(5);
            }
            return _hook != IntPtr.Zero;
        }

        public static void Uninstall()
        {
            Thread t;
            int tid;
            lock (Gate) { t = _thread; tid = _threadId; }
            if (t == null) return;
            if (tid != 0) PostThreadMessageW(tid, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            t.Join(600);
            lock (Gate) { _thread = null; _threadId = 0; }
        }

        private static void HookThread()
        {
            long t0 = Environment.TickCount64;
            _threadId = GetCurrentThreadId();
            _proc = Callback;

            MSG peek;
            PeekMessageW(out peek, IntPtr.Zero, 0, 0, 0);   // 先把消息队列建出来

            _hook = SetWindowsHookExW(WH_MOUSE_LL, _proc, GetModuleHandleW(null), 0);
            _installMs = Environment.TickCount64 - _startAt;

            if (_hook == IntPtr.Zero)
            {
                Raise("鼠标钩子安装失败，错误码 " + Marshal.GetLastWin32Error() + "（边缘双击会带出系统点击）");
                return;
            }
            Raise("鼠标钩子已装在独立线程 " + _threadId + "，装上耗时 " + _installMs + "ms");

            MSG msg;
            while (GetMessageW(out msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessageW(ref msg);
            }

            if (_hook != IntPtr.Zero) { UnhookWindowsHookEx(_hook); _hook = IntPtr.Zero; }
        }

        /// <summary>在随后 ms 毫秒内吞掉左键按下/抬起（不阻塞，钩子没好就只是不吞）。</summary>
        public static void Arm(int ms)
        {
            EnsureInstalled();
            Volatile.Write(ref _suppressUntilMs, Environment.TickCount64 + Math.Max(0, ms));
        }

        /// <summary>
        /// 在随后 ms 毫秒内只吞掉「非 EdgePad 注入」的左键事件（外接实体鼠标除外）。
        /// 用于「触控板单指静止按住左键」松开后，避免 Windows 精准触控板把这次长按仍判定为轻点、
        /// 在抬手时再合成一次多余的点击。EdgePad 自己注入的抬起带 <see cref="ClickSound.Tag"/>，正常放行。
        /// </summary>
        public static void SuppressNativeTouchLeft(int ms)
        {
            EnsureInstalled();
            long until = Environment.TickCount64 + Math.Max(0, ms);
            long cur = Volatile.Read(ref _suppressNativeLeftUntilMs);
            if (until > cur) Volatile.Write(ref _suppressNativeLeftUntilMs, until);
        }

        internal static bool ShouldSwallowNativeTouchLeft(
            int msg, long nowMs, long untilMs, long externalMouseUntilMs, bool tagged)
        {
            if (tagged) return false;
            if (nowMs <= externalMouseUntilMs) return false;
            if (nowMs > untilMs) return false;
            return msg == WM_LBUTTONDOWN || msg == WM_LBUTTONUP || msg == WM_LBUTTONDBLCLK;
        }

        public static void Disarm() { Volatile.Write(ref _suppressUntilMs, 0L); }

        /// <summary>
        /// 在随后 ms 毫秒内冻结光标移动并吞掉左右键点击（用于数字小键盘单指触控期间）。
        /// 仅在触控板单指活跃时持续刷新短窗口，抬手后迅速到期，不干扰外接鼠标。
        /// </summary>
        public static void FreezePointer(int ms)
        {
            EnsureInstalled();
            long until = Environment.TickCount64 + Math.Max(0, ms);
            Volatile.Write(ref _freezeUntilMs, until);
            if (until > Volatile.Read(ref _suppressUntilMs))
                Volatile.Write(ref _suppressUntilMs, until);
        }

        /// <summary>立即解除光标移动冻结（例如双指滚动或退出小键盘模式）。</summary>
        public static void DisarmPointerFreeze()
        {
            Volatile.Write(ref _freezeUntilMs, 0L);
        }

        /// <summary>
        /// 全屏绝对触控模式专用拦截窗口：
        /// 吞掉精密触控板原生合成的光标移动、点击与纵横滚轮，同时放行：
        /// 1. 由 PT_TOUCH 注入提升（promote）而来的鼠标事件（LLMHF_INJECTED 或 MI_WP_SIGNATURE）；
        /// 2. 外接实体物理鼠标（通过 RAWMOUSE 识别）。
        /// </summary>
        public static void FreezeForAbsoluteTouch(int ms)
        {
            EnsureInstalled();
            Volatile.Write(ref _absTouchFreezeUntilMs, Environment.TickCount64 + Math.Max(0, ms));
        }

        public static void DisarmAbsoluteTouch()
        {
            Volatile.Write(ref _absTouchFreezeUntilMs, 0L);
        }

        private const int ExternalMouseWindowMs = 350;

        /// <summary>收到外接物理鼠标 RAWMOUSE 报文时调用，临时放行鼠标钩子避免误伤外接鼠标。</summary>
        public static void NotifyExternalMouse(long nowMs)
        {
            Volatile.Write(ref _externalMouseUntilMs, nowMs + ExternalMouseWindowMs);
        }

        /// <summary>
        /// 判定钩子是否应吞掉某条鼠标消息（纯函数，供钩子热路径与自检复用）。
        /// 优先级：外接实体鼠标活跃期 > 防误触/小键盘/全屏触控光标冻结与点击抑制。
        /// </summary>
        internal static bool ShouldSwallow(
            int msg,
            long nowMs,
            long absFreezeUntil,
            long freezeUntil,
            long suppressUntil,
            long externalMouseUntil,
            bool injected,
            bool fromTouch)
        {
            // 外接实体物理鼠标活跃期间：一律放行，不被防误触区或其他触控板冻结窗口卡死
            if (nowMs <= externalMouseUntil) return false;

            if (nowMs <= absFreezeUntil)
            {
                if (msg == WM_MOUSEMOVE
                    || msg == WM_LBUTTONDOWN || msg == WM_LBUTTONUP || msg == WM_LBUTTONDBLCLK
                    || msg == WM_RBUTTONDOWN || msg == WM_RBUTTONUP || msg == WM_RBUTTONDBLCLK
                    || msg == WM_MBUTTONDOWN || msg == WM_MBUTTONUP || msg == WM_MBUTTONDBLCLK
                    || msg == WM_MOUSEWHEEL || msg == WM_MOUSEHWHEEL)
                {
                    if (!injected && !fromTouch) return true;
                }
            }

            if (msg == WM_MOUSEMOVE && nowMs <= freezeUntil)
                return true;

            if ((msg == WM_RBUTTONDOWN || msg == WM_RBUTTONUP || msg == WM_RBUTTONDBLCLK) && nowMs <= freezeUntil)
                return true;

            if ((msg == WM_LBUTTONDOWN || msg == WM_LBUTTONUP || msg == WM_LBUTTONDBLCLK) && nowMs <= suppressUntil)
                return true;

            return false;
        }

        private static void Raise(string s)
        {
            var h = Log;
            if (h != null) h(s);
        }

        private static IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();
                long now = Environment.TickCount64;
                long extUntil = Volatile.Read(ref _externalMouseUntilMs);
                long absUntil = Volatile.Read(ref _absTouchFreezeUntilMs);
                long frzUntil = Volatile.Read(ref _freezeUntilMs);
                long supUntil = Volatile.Read(ref _suppressUntilMs);

                bool injected = false;
                bool fromTouch = false;
                if (now > extUntil && now <= absUntil)
                {
                    var info = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
                    injected = (info.flags & (LLMHF_INJECTED | LLMHF_LOWER_IL_INJECTED)) != 0;
                    fromTouch = (((ulong)info.dwExtraInfo.ToInt64()) & MI_WP_SIGNATURE_MASK) == MI_WP_SIGNATURE;
                }

                long nlUntil = Volatile.Read(ref _suppressNativeLeftUntilMs);
                if (nlUntil != 0 && now <= nlUntil && now > extUntil
                    && (msg == WM_LBUTTONDOWN || msg == WM_LBUTTONUP || msg == WM_LBUTTONDBLCLK))
                {
                    var infoL = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
                    bool tagged = infoL.dwExtraInfo == ClickSound.Tag;
                    if (ShouldSwallowNativeTouchLeft(msg, now, nlUntil, extUntil, tagged))
                    {
                        _swallowed++;
                        Interlocked.Increment(ref _nativeLeftSwallowed);
                        return new IntPtr(1);
                    }
                }

                if (ShouldSwallow(msg, now, absUntil, frzUntil, supUntil, extUntil, injected, fromTouch))
                {
                    _swallowed++;
                    return new IntPtr(1);
                }

                if (msg == WM_MOUSEMOVE)
                {
                    var cb = MouseMoved;
                    if (cb != null)
                    {
                        int x = Marshal.ReadInt32(lParam, 0);
                        int y = Marshal.ReadInt32(lParam, 4);
                        cb(x, y, now);
                    }
                }
                else if (msg == WM_LBUTTONDOWN || msg == WM_LBUTTONDBLCLK
                    || msg == WM_RBUTTONDOWN || msg == WM_MBUTTONDOWN || msg == WM_XBUTTONDOWN)
                {
                    // 没被吞掉的按键按下 = 一次真实点击，补一声「哒」（外接鼠标由 ClickSound 内部过滤不发声）
                    EchoClick(msg, lParam);
                }
            }
            return CallNextHookEx(_hook, nCode, wParam, lParam);
        }

        /// <summary>按键按下时的声音回执。只对触摸板来的点击发声，判据在 <see cref="ClickSound"/> 里。</summary>
        private static void EchoClick(int msg, IntPtr lParam)
        {
            try
            {
                var info = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
                ClickSound.OnButtonDown(Environment.TickCount64, info.dwExtraInfo, msg, info.pt.x, info.pt.y);
            }
            catch { }
        }
    }
}
