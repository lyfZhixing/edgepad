using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace EdgePad
{
    /// <summary>
    /// 录制组合键：装一个低级键盘钩子（WH_KEYBOARD_LL），在钩子里直接读 vkCode。
    /// <para>
    /// 为什么不用 WPF 的 PreviewKeyDown：那条路依赖键盘焦点和路由，对话框里焦点一旦
    /// 落到 ComboBox / TextBox 上，组合键就可能被控件自己的命令吃掉（Ctrl+C 尤其典型），
    /// 表现就是「录不进去」。低级钩子在系统投递之前拿到按键，跟焦点无关。
    /// </para>
    /// <para>
    /// 录制期间**吞掉所有按键**（回调返回 1）：否则按 Ctrl+C 会真的把内容复制到剪贴板，
    /// 按 Win+D 会真的把桌面切出来，副作用很难解释。
    /// </para>
    /// <para>
    /// 和 <see cref="ClickSuppressor"/> 一样装在独立线程：钩子回调由装它的线程执行，
    /// 挂到界面线程上会让全系统的键盘都跟着界面卡顿。
    /// </para>
    /// </summary>
    public static class HotkeyCapture
    {
        private const int WH_KEYBOARD_LL = 13;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_KEYUP = 0x0101;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_SYSKEYUP = 0x0105;
        private const uint WM_QUIT = 0x0012;

        private const int VK_ESCAPE = 0x1B;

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
        private static extern short GetAsyncKeyState(int vk);

        private static readonly object Gate = new object();
        private static HookProc _proc;
        private static volatile IntPtr _hook = IntPtr.Zero;
        private static Thread _thread;
        private static int _threadId;
        private static volatile bool _initDone;
        private static volatile bool _active;
        private static volatile int _lastError;

        private static volatile bool _ctrl, _shift, _alt, _win;
        private static volatile bool _allowModifierOnly;   // 允许只按修饰键（如 Ctrl+Alt）就完成录制
        private static volatile bool _sideSpecific;        // 区分左右侧修饰键，并把 F23 记为 Copilot
        private static volatile bool _anyModifier;         // 本次录制期间是否按下过修饰键
        private static volatile bool _seenCtrl, _seenShift, _seenAlt, _seenWin;   // 本次录制期间按过哪些修饰键
        // 左右侧分开的按下状态与“本次录制期间按过”的状态（侧区分模式用）
        private static volatile bool _lCtrl, _rCtrl, _lShift, _rShift, _lAlt, _rAlt, _lWin, _rWin;
        private static volatile bool _seenLCtrl, _seenRCtrl, _seenLShift, _seenRShift, _seenLAlt, _seenRAlt, _seenLWin, _seenRWin;
        private static int _completed;                      // 本次录制是否已生成结果（钩子与轮询互斥，只触发一次）
        private static volatile bool _polling;
        private static Thread _pollThread;

        /// <summary>录到一组完整组合键。在钩子线程上触发，订阅方自己切回界面线程。</summary>
        public static event Action<string> Captured;

        /// <summary>修饰键状态变化（用于界面实时回显）。参数形如 "Ctrl Shift"。</summary>
        public static event Action<string> Modifiers;

        /// <summary>按 Esc 取消。</summary>
        public static event Action Cancelled;

        public static bool Active { get { return _active; } }
        public static bool Installed { get { return _hook != IntPtr.Zero; } }
        public static int LastError { get { return _lastError; } }

        /// <summary>开始录制。返回 false 表示钩子没装上（此时应回退到别的方式）。</summary>
        /// <param name="allowModifierOnly">true 时只按修饰键（如 Alt、Ctrl+Alt）并在松开后完成录制；false 时必须有主键。</param>
        /// <param name="sideSpecific">true 时区分左/右 Ctrl、Shift、Alt 并输出 LCtrl/RCtrl/LShift/RShift/LAlt/RAlt/LWin/RWin，Copilot 键记作 Copilot；false 保持原有通用名称。</param>
        public static bool Start(bool allowModifierOnly = false, bool sideSpecific = false)
        {
            EnsureThread();
            long until = Environment.TickCount64 + 1500;
            while (Environment.TickCount64 < until && !_initDone && _thread != null && _thread.IsAlive)
                Thread.Sleep(5);

            if (_hook == IntPtr.Zero) return false;

            // 起录时已经按着的修饰键也要算进去（用户可能先按住 Ctrl 再点录制）
            _lCtrl = Down(0xA2); _rCtrl = Down(0xA3);
            _lShift = Down(0xA0); _rShift = Down(0xA1);
            _lAlt = Down(0xA4); _rAlt = Down(0xA5);
            _lWin = Down(0x5B); _rWin = Down(0x5C);
            _ctrl = Down(0x11) || _lCtrl || _rCtrl;
            _shift = Down(0x10) || _lShift || _rShift;
            _alt = Down(0x12) || _lAlt || _rAlt;
            _win = _lWin || _rWin;
            _sideSpecific = sideSpecific;
            _allowModifierOnly = allowModifierOnly;
            _anyModifier = _ctrl || _shift || _alt || _win;
            _seenCtrl = _ctrl; _seenShift = _shift; _seenAlt = _alt; _seenWin = _win;
            _seenLCtrl = _lCtrl; _seenRCtrl = _rCtrl; _seenLShift = _lShift; _seenRShift = _rShift;
            _seenLAlt = _lAlt; _seenRAlt = _rAlt; _seenLWin = _lWin; _seenRWin = _rWin;

            _completed = 0;
            _active = true;
            // 纯修饰键录制额外起一个轻量轮询做兜底：即使键盘钩子没收到修饰键事件
            //（其它软件更早的钩子拦截、键盘固件合成事件等），也能按物理按下/松开完成录制。
            if (allowModifierOnly) StartModifierPoll();
            RaiseModifiers();
            return true;
        }

        private static void StartModifierPoll()
        {
            _polling = true;
            bool seenCtrl = _seenCtrl, seenShift = _seenShift, seenAlt = _seenAlt, seenWin = _seenWin;
            bool seenLC = _seenLCtrl, seenRC = _seenRCtrl, seenLS = _seenLShift, seenRS = _seenRShift;
            bool seenLA = _seenLAlt, seenRA = _seenRAlt, seenLW = _seenLWin, seenRW = _seenRWin;
            bool any = seenCtrl || seenShift || seenAlt || seenWin;
            var t = new Thread(() =>
            {
                while (_polling && _active)
                {
                    Thread.Sleep(12);
                    if (!_polling || !_active) break;
                    bool lc = Down(0xA2), rc = Down(0xA3), ls = Down(0xA0), rs = Down(0xA1);
                    bool la = Down(0xA4), ra = Down(0xA5), lw = Down(0x5B), rw = Down(0x5C);
                    bool c = Down(0x11) || lc || rc;
                    bool s = Down(0x10) || ls || rs;
                    bool a = Down(0x12) || la || ra;
                    bool w = lw || rw;
                    if (c) { seenCtrl = true; any = true; }
                    if (s) { seenShift = true; any = true; }
                    if (a) { seenAlt = true; any = true; }
                    if (w) { seenWin = true; any = true; }
                    if (lc) seenLC = true; if (rc) seenRC = true;
                    if (ls) seenLS = true; if (rs) seenRS = true;
                    if (la) seenLA = true; if (ra) seenRA = true;
                    if (lw) seenLW = true; if (rw) seenRW = true;
                    if (any && !(c || s || a || w))
                    {
                        string chord = _sideSpecific
                            ? BuildSideChord(seenLC, seenRC, seenLS, seenRS, seenLA, seenRA, seenLW, seenRW)
                            : KeyNames.ModifierChord(seenCtrl, seenShift, seenAlt, seenWin);
                        if (chord.Length > 0) TryComplete(chord);
                        else _active = false;
                        break;
                    }
                }
            })
            { IsBackground = true, Name = "EdgePad.KeyPoll" };
            _pollThread = t;
            t.Start();
        }

        /// <summary>钩子与轮询共用：保证一次录制只结算一次。</summary>
        private static bool TryComplete(string chord)
        {
            if (Interlocked.Exchange(ref _completed, 1) != 0) return false;
            _active = false;
            _allowModifierOnly = false;
            _polling = false;
            if (!string.IsNullOrEmpty(chord))
            {
                var h = Captured;
                if (h != null) h(chord);
            }
            return true;
        }

        public static void Stop()
        {
            _active = false;
            _allowModifierOnly = false;
            _sideSpecific = false;
            _polling = false;
            _completed = 1;
            _anyModifier = false;
            _seenCtrl = _seenShift = _seenAlt = _seenWin = false;
            _seenLCtrl = _seenRCtrl = _seenLShift = _seenRShift = false;
            _seenLAlt = _seenRAlt = _seenLWin = _seenRWin = false;
            _ctrl = _shift = _alt = _win = false;
            _lCtrl = _rCtrl = _lShift = _rShift = _lAlt = _rAlt = _lWin = _rWin = false;
            var pt = _pollThread;
            _pollThread = null;
            if (pt != null && pt != Thread.CurrentThread && pt.IsAlive)
            {
                try { pt.Join(120); } catch { }
            }
            // 停止录制 = 连钩子一起卸载。以前只置 _active=false，WH_KEYBOARD_LL 会一直挂到进程退出，
            // 之后全系统每次按键都要走一遍托管回调。下次 Start() 会重新装（EnsureThread 毫秒级）。
            Uninstall();
        }

        private static bool Down(int vk)
        {
            return (GetAsyncKeyState(vk) & 0x8000) != 0;
        }

        private static void EnsureThread()
        {
            lock (Gate)
            {
                if (_thread != null && _thread.IsAlive) return;
                _initDone = false;
                _hook = IntPtr.Zero;
                _thread = new Thread(HookThread) { IsBackground = true, Name = "EdgePad.KeyHook" };
                _thread.Start();
            }
        }

        private static void HookThread()
        {
            _threadId = GetCurrentThreadId();
            _proc = Callback;

            MSG peek;
            PeekMessageW(out peek, IntPtr.Zero, 0, 0, 0);   // 先把消息队列建出来

            IntPtr myHook = SetWindowsHookExW(WH_KEYBOARD_LL, _proc, GetModuleHandleW(null), 0);
            if (myHook == IntPtr.Zero)
                myHook = SetWindowsHookExW(WH_KEYBOARD_LL, _proc, IntPtr.Zero, 0);
            _lastError = myHook == IntPtr.Zero ? Marshal.GetLastWin32Error() : 0;
            _hook = myHook;
            _initDone = true;
            if (myHook == IntPtr.Zero)
            {
                Log.Write("键盘录制钩子安装失败 err=" + _lastError + "，将使用窗口内录制");
                return;
            }

            MSG msg;
            while (GetMessageW(out msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessageW(ref msg);
            }

            UnhookWindowsHookEx(myHook);
            if (_hook == myHook) _hook = IntPtr.Zero;
        }

        public static void Uninstall()
        {
            Thread t;
            int tid;
            lock (Gate) { t = _thread; tid = _threadId; }
            if (t == null) return;
            if (tid != 0) PostThreadMessageW(tid, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            t.Join(500);
            IntPtr leftover = _hook;
            if (leftover != IntPtr.Zero)
            {
                UnhookWindowsHookEx(leftover);
                _hook = IntPtr.Zero;
            }
            lock (Gate) { _thread = null; _threadId = 0; _initDone = false; }
        }

        private static void RaiseModifiers()
        {
            var h = Modifiers;
            if (h == null) return;
            h(_sideSpecific
                ? SideModifierText(_lCtrl, _rCtrl, _lShift, _rShift, _lAlt, _rAlt, _lWin, _rWin)
                : KeyNames.ModifierText(_ctrl, _shift, _alt, _win));
        }

        private enum ModKind { None, Ctrl, Shift, Alt, Win }

        private static ModKind KindOf(int vk)
        {
            switch (vk)
            {
                case 0x11: case 0xA2: case 0xA3: return ModKind.Ctrl;
                case 0x10: case 0xA0: case 0xA1: return ModKind.Shift;
                case 0x12: case 0xA4: case 0xA5: return ModKind.Alt;
                case 0x5B: case 0x5C: return ModKind.Win;
                default: return ModKind.None;
            }
        }

        /// <summary>低级钩子对修饰键有时给通用 VK（0x11/0x10/0x12）有时给具体侧 VK；按 VK + 扫描码/扩展位判左右。</summary>
        private static bool IsRightSide(int vk, int scanCode, int flags)
        {
            switch (vk)
            {
                case 0xA3: case 0xA5: case 0xA1: case 0x5C: return true;
                case 0xA2: case 0xA4: case 0xA0: case 0x5B: return false;
            }
            bool extended = (flags & 0x01) != 0;   // LLKHF_EXTENDED
            if (vk == 0x10) return extended || scanCode == 0x36;   // 右 Shift 扫描码 0x36
            if (vk == 0x11) return extended;                        // 右 Ctrl 带扩展位
            if (vk == 0x12) return extended;                        // 右 Alt 带扩展位
            return false;
        }

        private static string BuildSideChord(bool lc, bool rc, bool ls, bool rs, bool la, bool ra, bool lw, bool rw)
        {
            var sb = new StringBuilder();
            if (lc) sb.Append("LCtrl+");
            if (rc) sb.Append("RCtrl+");
            if (ls) sb.Append("LShift+");
            if (rs) sb.Append("RShift+");
            if (la) sb.Append("LAlt+");
            if (ra) sb.Append("RAlt+");
            if (lw) sb.Append("LWin+");
            if (rw) sb.Append("RWin+");
            return sb.Length > 0 ? sb.ToString(0, sb.Length - 1) : "";
        }

        private static string SideModifierText(bool lc, bool rc, bool ls, bool rs, bool la, bool ra, bool lw, bool rw)
        {
            var sb = new StringBuilder();
            if (lc) sb.Append("LCtrl ");
            if (rc) sb.Append("RCtrl ");
            if (ls) sb.Append("LShift ");
            if (rs) sb.Append("RShift ");
            if (la) sb.Append("LAlt ");
            if (ra) sb.Append("RAlt ");
            if (lw) sb.Append("LWin ");
            if (rw) sb.Append("RWin ");
            return sb.ToString().Trim();
        }

        private static bool AnyModifierDown()
        {
            return _lCtrl || _rCtrl || _lShift || _rShift || _lAlt || _rAlt || _lWin || _rWin
                || _ctrl || _shift || _alt || _win;
        }

        internal static bool IsModifierDown(int vk)
        {
            return Down(vk);
        }

        private static IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode < 0 || !_active)
                return CallNextHookEx(_hook, nCode, wParam, lParam);

            try
            {
                int msg = wParam.ToInt32();
                bool isDown = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN;
                bool isUp = msg == WM_KEYUP || msg == WM_SYSKEYUP;
                if (!isDown && !isUp) return CallNextHookEx(_hook, nCode, wParam, lParam);

                var info = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));
                int vk = info.vkCode;

                // 修饰键：只更新状态，不结束录制
                ModKind kind = KindOf(vk);
                if (kind != ModKind.None)
                {
                    bool v = isDown;
                    bool right = IsRightSide(vk, info.scanCode, info.flags);
                    if (v)
                    {
                        _anyModifier = true;
                        switch (kind)
                        {
                            case ModKind.Ctrl: _seenCtrl = true; if (right) _seenRCtrl = true; else _seenLCtrl = true; break;
                            case ModKind.Shift: _seenShift = true; if (right) _seenRShift = true; else _seenLShift = true; break;
                            case ModKind.Alt: _seenAlt = true; if (right) _seenRAlt = true; else _seenLAlt = true; break;
                            case ModKind.Win: _seenWin = true; if (right) _seenRWin = true; else _seenLWin = true; break;
                        }
                    }
                    switch (kind)
                    {
                        case ModKind.Ctrl: if (right) _rCtrl = v; else _lCtrl = v; _ctrl = _lCtrl || _rCtrl; break;
                        case ModKind.Shift: if (right) _rShift = v; else _lShift = v; _shift = _lShift || _rShift; break;
                        case ModKind.Alt: if (right) _rAlt = v; else _lAlt = v; _alt = _lAlt || _rAlt; break;
                        case ModKind.Win: if (right) _rWin = v; else _lWin = v; _win = _lWin || _rWin; break;
                    }
                    RaiseModifiers();
                    // 仅修饰键模式：按过修饰键且全部松开时，以当前修饰键组合完成录制；
                    // 侧区分模式输出 LCtrl/RCtrl/LAlt/RAlt 等，通用模式仍输出 Ctrl/Alt 等。
                    if (_allowModifierOnly && isUp && _anyModifier && !AnyModifierDown())
                    {
                        string modChord = _sideSpecific
                            ? BuildSideChord(_seenLCtrl, _seenRCtrl, _seenLShift, _seenRShift, _seenLAlt, _seenRAlt, _seenLWin, _seenRWin)
                            : KeyNames.ModifierChord(_seenCtrl, _seenShift, _seenAlt, _seenWin);
                        if (modChord.Length > 0) TryComplete(modChord);
                        else _active = false;
                    }
                    return new IntPtr(1);   // 吞掉，别让 Ctrl 漏给系统
                }

                if (!isDown) return new IntPtr(1);   // 主键的抬起也吞掉

                if (vk == VK_ESCAPE)
                {
                    _completed = 1;
                    _active = false;
                    _allowModifierOnly = false;
                    _polling = false;
                    var c = Cancelled;
                    if (c != null) c();
                    return new IntPtr(1);
                }

                if (_sideSpecific && vk == 0x86)
                {
                    // 标准 Copilot 键由固件发送 Win+Shift+F23，这里整体记作 Copilot
                    TryComplete("Copilot");
                    return new IntPtr(1);
                }

                string name = KeyNames.Of(vk);
                if (name == null)
                {
                    // 不认识的键：不结束录制，让用户换个键
                    return new IntPtr(1);
                }

                if (_sideSpecific)
                {
                    bool lc = _lCtrl || Down(0xA2), rc = _rCtrl || Down(0xA3);
                    bool ls = _lShift || Down(0xA0), rs = _rShift || Down(0xA1);
                    bool la = _lAlt || Down(0xA4), ra = _rAlt || Down(0xA5);
                    bool lw = _lWin || Down(0x5B), rw = _rWin || Down(0x5C);
                    string mods = BuildSideChord(lc, rc, ls, rs, la, ra, lw, rw);
                    TryComplete(mods.Length > 0 ? mods + "+" + name : name);
                    return new IntPtr(1);
                }

                // 同时参考当前修饰键物理态，防止修饰键按下消息被其他钩子吃掉时漏掉 Alt/Ctrl/Shift/Win
                bool ctrl = _ctrl || Down(0x11) || Down(0xA2) || Down(0xA3);
                bool shift = _shift || Down(0x10) || Down(0xA0) || Down(0xA1);
                bool alt = _alt || Down(0x12) || Down(0xA4) || Down(0xA5);
                bool win = _win || Down(0x5B) || Down(0x5C);

                string chord = KeyNames.Chord(ctrl, shift, alt, win, vk);
                TryComplete(chord);
                return new IntPtr(1);
            }
            catch
            {
                return CallNextHookEx(_hook, nCode, wParam, lParam);
            }
        }
    }
}
