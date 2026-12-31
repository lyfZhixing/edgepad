using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace EdgePad
{
    /// <summary>
    /// 仅当「窗口拖动调整键」配置为 Copilot 键时启用的窄范围键盘钩子。
    /// <para>
    /// 标准 Copilot 键由键盘固件发送 Win+Shift+F23（F23 = 0x86）；系统收到这个组合会拉起 Copilot，
    /// 松开 Win 还可能弹出开始菜单。这里只做两件事：
    /// 1) 吞掉 F23（按下/抬起），系统与其它程序都收不到它 → 不会拉起 Copilot；
    /// 2) 在 F23 按下时补发一个未分配虚拟键（0xE8）→ 告诉 Explorer 这是一次多键组合，避免松开 Win 时弹出开始菜单。
    /// 其它按键（包括正常的 Win、Shift 及其组合）完全原样放行，不做任何延迟或拦截。
    /// 钩子装在独立线程，回调里只做判断与一次 SendInput，不阻塞全系统键盘。
    /// </para>
    /// </summary>
    internal static class CopilotGuard
    {
        private const int WH_KEYBOARD_LL = 13;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_KEYUP = 0x0101;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_SYSKEYUP = 0x0105;
        private const uint WM_QUIT = 0x0012;
        private const int VK_F23 = 0x86;
        private const ushort DummyVk = 0xE8;   // 未分配的虚拟键，仅用于打断“Win 单独按下”的判定
        private const int LLKHF_INJECTED = 0x10;

        [StructLayout(LayoutKind.Sequential)]
        private struct KBDLLHOOKSTRUCT
        {
            public int vkCode;
            public int scanCode;
            public int flags;
            public int time;
            public IntPtr dwExtraInfo;
        }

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
        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);
        private static bool Down(int vk) { return (GetAsyncKeyState(vk) & 0x8000) != 0; }
        private static bool ModsDown() { return Down(0x5B) || Down(0x5C) || Down(0x10) || Down(0xA0) || Down(0xA1); }

        private static readonly object Gate = new object();
        private static HookProc _proc;
        private static volatile IntPtr _hook = IntPtr.Zero;
        private static Thread _thread;
        private static int _threadId;
        private static volatile bool _initDone;
        private static volatile bool _active;
        private static volatile bool _f23Down;
        private static volatile bool _sawMods;   // 按下 F23 期间见过 Win/Shift 处于按下（标准 Copilot 固件会同时按住它们）

        public static bool Active { get { return _hook != IntPtr.Zero; } }

        /// <summary>
        /// Copilot 键（F23）当前是否按下。F23 被吞掉后系统异步键表不更新，检测调整键时读这里。
        /// 兜底：标准 Copilot 键会同时按住 Win+Shift，若 Win/Shift 都已松开而 F23 抬起事件丢失
        /// （被其它钩子吞掉、切到锁屏/安全桌面等），自动复位，避免一直误判为按住调整键。
        /// </summary>
        public static bool IsDown
        {
            get
            {
                if (!_f23Down) return false;
                if (ModsDown())
                {
                    _sawMods = true;
                    return true;
                }
                if (_sawMods)
                {
                    _f23Down = false;
                    _sawMods = false;
                    return false;
                }
                return true;   // 仅发 F23 的固件：没有伴随 Win/Shift，只能依赖 keyup 事件复位
            }
        }

        public static bool Start()
        {
            lock (Gate)
            {
                if (_hook != IntPtr.Zero && _thread != null && _thread.IsAlive) return true;
                _initDone = false;
                _hook = IntPtr.Zero;
                _f23Down = false;
                _sawMods = false;
                _active = true;
                _thread = new Thread(HookThread) { IsBackground = true, Name = "EdgePad.CopilotGuard" };
                _thread.Start();
            }
            long until = Environment.TickCount64 + 1200;
            while (Environment.TickCount64 < until && !_initDone && _thread != null && _thread.IsAlive)
                Thread.Sleep(5);
            return _hook != IntPtr.Zero;
        }

        public static void Stop()
        {
            Thread t;
            int tid;
            lock (Gate)
            {
                _active = false;
                _f23Down = false;
                _sawMods = false;
                t = _thread;
                tid = _threadId;
            }
            if (t == null) return;
            if (tid != 0) PostThreadMessageW(tid, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            if (t != Thread.CurrentThread)
            {
                try { t.Join(400); } catch { }
            }
            IntPtr leftover = _hook;
            if (leftover != IntPtr.Zero)
            {
                UnhookWindowsHookEx(leftover);
                _hook = IntPtr.Zero;
            }
            lock (Gate)
            {
                if (_thread == t) { _thread = null; _threadId = 0; }
                _initDone = false;
            }
            _f23Down = false;
            _sawMods = false;
        }

        private static void HookThread()
        {
            _threadId = GetCurrentThreadId();
            _proc = Callback;

            MSG peek;
            PeekMessageW(out peek, IntPtr.Zero, 0, 0, 0);
            IntPtr myHook = SetWindowsHookExW(WH_KEYBOARD_LL, _proc, GetModuleHandleW(null), 0);
            if (myHook == IntPtr.Zero)
                myHook = SetWindowsHookExW(WH_KEYBOARD_LL, _proc, IntPtr.Zero, 0);
            if (myHook == IntPtr.Zero)
            {
                Log.Write("Copilot 键拦截钩子安装失败 err=" + Marshal.GetLastWin32Error() + "（按 Copilot 键仍可作为调整键，但系统 Copilot 可能同时响应）");
                _active = false;
                _initDone = true;
                return;
            }
            _hook = myHook;
            _initDone = true;

            MSG msg;
            while (GetMessageW(out msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessageW(ref msg);
            }

            UnhookWindowsHookEx(myHook);
            if (_hook == myHook)
            {
                _hook = IntPtr.Zero;
                _f23Down = false;
                _sawMods = false;
            }
        }

        private static void InjectDummy()
        {
            try
            {
                var arr = new Native.INPUT[2];
                arr[0].type = 1;                       // INPUT_KEYBOARD
                arr[0].u.ki.wVk = DummyVk;
                arr[0].u.ki.dwFlags = 0;
                arr[1].type = 1;
                arr[1].u.ki.wVk = DummyVk;
                arr[1].u.ki.dwFlags = 0x0002;          // KEYEVENTF_KEYUP
                Native.SendInput(2, arr, Marshal.SizeOf(typeof(Native.INPUT)));
            }
            catch { }
        }

        private static IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode < 0) return CallNextHookEx(_hook, nCode, wParam, lParam);
            try
            {
                if (_active)
                {
                    int msg = wParam.ToInt32();
                    if (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN || msg == WM_KEYUP || msg == WM_SYSKEYUP)
                    {
                        var info = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));
                        if ((info.flags & LLKHF_INJECTED) == 0 && info.vkCode == VK_F23)
                        {
                            bool down = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN;
                            if (down)
                            {
                                if (!_f23Down)
                                {
                                    InjectDummy();
                                    _sawMods = ModsDown();
                                }
                                _f23Down = true;
                            }
                            else
                            {
                                _f23Down = false;
                                _sawMods = false;
                            }
                            CallNextHookEx(_hook, nCode, wParam, lParam);   // 让录制钩子等仍能看到
                            return new IntPtr(1);                            // 吞掉，系统/应用收不到 F23
                        }
                    }
                }
            }
            catch { }
            return CallNextHookEx(_hook, nCode, wParam, lParam);
        }
    }
}
