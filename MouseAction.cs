using System;
using System.Collections.Generic;

namespace EdgePad
{
    /// <summary>
    /// 鼠标按键注入。EdgePad 原来只有左键（拖动窗口 / 模拟左键拖拽要用），
    /// 中键、右键、侧键（X1 / X2）和横向滚轮一个都没有——所以「绑中键」不是没绑，是根本没这个能力。
    /// <para>
    /// 全部走 <see cref="Injector"/> 异步队列：实测 SendInput 一次会阻塞 0.8ms（P99 9ms），
    /// 同步调用会把处理触控板报文的线程堵住。
    /// </para>
    /// </summary>
    public static class MouseAction
    {
        private const uint LEFT_DOWN = 0x0002, LEFT_UP = 0x0004;
        private const uint RIGHT_DOWN = 0x0008, RIGHT_UP = 0x0010;
        private const uint MIDDLE_DOWN = 0x0020, MIDDLE_UP = 0x0040;
        private const uint X_DOWN = 0x0080, X_UP = 0x0100;
        private const uint WHEEL = 0x0800, HWHEEL = 0x1000;

        private const uint XBUTTON1 = 0x0001, XBUTTON2 = 0x0002;

        /// <summary>value 的合法取值。</summary>
        public static readonly string[] Kinds =
        {
            "left", "leftdouble", "lefthold", "right", "middle", "back", "forward",
            "wheelup", "wheeldown", "wheelleft", "wheelright"
        };

        private static int _leftHeld;
        private static int _touchLeftHeld;

        /// <summary>左键是否正被“按住/松开”动作保持在按下状态。</summary>
        public static bool LeftHeld { get { return System.Threading.Volatile.Read(ref _leftHeld) != 0; } }

        /// <summary>触控板单指静止模拟的“按住左键”是否处于按下状态。</summary>
        public static bool TouchLeftHeld { get { return System.Threading.Volatile.Read(ref _touchLeftHeld) != 0; } }

        /// <summary>
        /// 触控板单指静止触发：按下左键并保持，直到显式调用 <see cref="TouchLeftUp"/>。
        /// 与「按住/松开」动作各自记录状态，互不覆盖；注入走 critical 队列项，抬起不会被队列限流丢弃。
        /// </summary>
        public static bool TouchLeftDown()
        {
            if (LeftHeld) return false;     // 已有切换式按住，避免两套状态互相提前松开
            if (System.Threading.Interlocked.CompareExchange(ref _touchLeftHeld, 1, 0) != 0) return true;
            Injector.Post(new[] { Button(LEFT_DOWN, 0) }, null, 0, true);
            return true;
        }

        public static void TouchLeftUp()
        {
            if (System.Threading.Interlocked.Exchange(ref _touchLeftHeld, 0) == 0) return;
            Injector.Post(new[] { Button(LEFT_UP, 0) }, null, 0, true);
        }

        public static bool IsHoldToggle(string value)
        {
            return string.Equals((value ?? "").Trim(), "lefthold", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsValid(string value)
        {
            if (string.IsNullOrEmpty(value)) return false;
            foreach (var k in Kinds) if (string.Equals(k, value, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        public static string DisplayName(string value)
        {
            switch ((value ?? "").ToLowerInvariant())
            {
                case "left": return "鼠标左键";
                case "leftdouble": return "鼠标左键双击";
                case "lefthold": return "按住/松开鼠标左键";
                case "right": return "鼠标右键";
                case "middle": return "鼠标中键";
                case "back": return "鼠标后退键";
                case "forward": return "鼠标前进键";
                case "wheelup": return "滚轮上";
                case "wheeldown": return "滚轮下";
                case "wheelleft": return "横向滚动左";
                case "wheelright": return "横向滚动右";
                default: return "鼠标按键";
            }
        }

        /// <summary>按下 + 抬起，一次 SendInput 原子提交（不会出现「按下了但没抬起来」的中间态）。</summary>
        public static bool Click(string value)
        {
            string v = (value ?? "").Trim().ToLowerInvariant();
            if (v == "leftdouble")
            {
                // 两次单击之间留 ~45ms（系统双击时间窗内）：同一注入线程顺序发送，
                // 既保证被目标程序识别为双击，也不会打乱其它按键/鼠标事件的顺序。
                Injector.Post(Pair(LEFT_DOWN, LEFT_UP, 0));
                Injector.Post(Pair(LEFT_DOWN, LEFT_UP, 0), null, 45);
                return true;
            }
            if (v == "lefthold") return ToggleLeftHold();
            var batch = BuildClick(v);
            if (batch == null) return false;
            Injector.Post(batch);
            return true;
        }

        /// <summary>左键按住/松开切换：按下后一直保持，直到再次触发或程序退出。</summary>
        public static bool ToggleLeftHold()
        {
            bool held = LeftHeld;
            if (held)
            {
                Injector.Post(new[] { Button(LEFT_UP, 0) });
                System.Threading.Volatile.Write(ref _leftHeld, 0);
            }
            else
            {
                Injector.Post(new[] { Button(LEFT_DOWN, 0) });
                System.Threading.Volatile.Write(ref _leftHeld, 1);
            }
            return true;
        }

        /// <summary>释放可能残留的按住状态（关机/退出/关闭总开关时调用，避免系统里留着按下的左键）。</summary>
        public static void ReleaseHeld()
        {
            if (LeftHeld)
            {
                Injector.Post(new[] { Button(LEFT_UP, 0) });
                System.Threading.Volatile.Write(ref _leftHeld, 0);
            }
            TouchLeftUp();
        }

        public static Native.INPUT[] BuildClick(string value)
        {
            string v = (value ?? "").ToLowerInvariant();
            switch (v)
            {
                case "left": return Pair(LEFT_DOWN, LEFT_UP, 0);
                case "leftdouble":
                    return new[]
                    {
                        Button(LEFT_DOWN, 0), Button(LEFT_UP, 0),
                        Button(LEFT_DOWN, 0), Button(LEFT_UP, 0)
                    };
                case "right": return Pair(RIGHT_DOWN, RIGHT_UP, 0);
                case "middle": return Pair(MIDDLE_DOWN, MIDDLE_UP, 0);
                case "back": return Pair(X_DOWN, X_UP, XBUTTON1);
                case "forward": return Pair(X_DOWN, X_UP, XBUTTON2);
                case "wheelup": return WheelBatch(WHEEL, 120);
                case "wheeldown": return WheelBatch(WHEEL, -120);
                case "wheelleft": return WheelBatch(HWHEEL, -120);
                case "wheelright": return WheelBatch(HWHEEL, 120);
                default: return null;
            }
        }

        /// <summary>只按下（给「按住中键拖动」这类用法留的口子）。</summary>
        public static bool Down(string value)
        {
            uint flags = FlagsFor((value ?? "").ToLowerInvariant(), true, out uint data);
            if (flags == 0) return false;
            Injector.Post(new[] { Button(flags, data) });
            return true;
        }

        /// <summary>只抬起。必须与 Down 配对，否则系统里会留一个「卡住的按键」。</summary>
        public static bool Up(string value)
        {
            uint flags = FlagsFor((value ?? "").ToLowerInvariant(), false, out uint data);
            if (flags == 0) return false;
            Injector.Post(new[] { Button(flags, data) });
            return true;
        }

        private static uint FlagsFor(string v, bool down, out uint data)
        {
            data = 0;
            switch (v)
            {
                case "left": return down ? LEFT_DOWN : LEFT_UP;
                case "right": return down ? RIGHT_DOWN : RIGHT_UP;
                case "middle": return down ? MIDDLE_DOWN : MIDDLE_UP;
                case "back": data = XBUTTON1; return down ? X_DOWN : X_UP;
                case "forward": data = XBUTTON2; return down ? X_DOWN : X_UP;
                default: return 0;
            }
        }

        private static Native.INPUT[] Pair(uint down, uint up, uint data)
        {
            return new[] { Button(down, data), Button(up, data) };
        }

        private static Native.INPUT[] WheelBatch(uint flag, int delta)
        {
            return new[] { Wheel(flag, delta) };
        }

        private static Native.INPUT Button(uint flags, uint data)
        {
            var one = new Native.INPUT[1];
            one[0].type = 0;                 // INPUT_MOUSE
            one[0].u.mi.dwFlags = flags;
            one[0].u.mi.mouseData = data;
            ClickSound.Mark(ref one[0]);     // 手势触发的点击不再补点击音（手势音已经响过）
            return one[0];
        }

        private static Native.INPUT Wheel(uint flag, int delta)
        {
            var one = new Native.INPUT[1];
            one[0].type = 0;
            one[0].u.mi.dwFlags = flag;
            one[0].u.mi.mouseData = unchecked((uint)delta);
            return one[0];
        }
    }
}
