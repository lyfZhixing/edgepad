using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace EdgePad
{
    /// <summary>
    /// 点击回声：给触摸板的「点按」补一声「哒」。
    /// <para>
    /// 为什么需要单独做：触摸板点按是 Windows 精准触摸板驱动在输入栈里直接合成成鼠标点击的，
    /// 既不经过 EdgePad 的手势判定（中间区域的触点在 Engine.OnSample 里就被丢掉了），
    /// 也没有任何物理机构发出声音——所以它点起来是「哑」的，用惯了实体鼠标会觉得没反馈。
    /// </para>
    /// <para>
    /// 实现复用已有的全局鼠标钩子（<see cref="ClickSuppressor"/>），在按键按下的那一刻发声，
    /// 不加任何额外的钩子、不增加系统输入延迟。
    /// </para>
    /// <para>
    /// 两条判定，避免「响错」和「响两次」：
    /// 1. 只对触摸板来的点击发声——物理鼠标自己有咔哒声，再叠一层是噪音。
    ///    判据不再是「最近碰过板子」这种宽松的时间窗（那会把鼠标点击也放进来），
    ///    而是 <see cref="OnTouchFrame"/> 从 125Hz HID 流里认出的「一次真实轻点」：
    ///    手指按下后很快抬起才算轻点；手指一直搭在板上不算。
    ///    另外 Windows 把触摸/笔提升成鼠标消息时会在 dwExtraInfo 打签名，作为硬证据。
    /// 2. 自己注入的点击不发声（<see cref="Tag"/> 写在 dwExtraInfo 里）——
    ///    这类点击是手势动作的产物，手势本身已经响过了。
    /// </para>
    /// </summary>
    public static class ClickSound
    {
        /// <summary>轻点抬手后多久内的点击仍算「触摸板点的」。
        /// Windows PTP 开启「轻点两下并拖动」时合成 WM_LBUTTONDOWN 可能延迟 200~300ms，留 360ms 窗口避免时响时不响。</summary>
        public const long WindowMs = 360;

        /// <summary>手指静止停在触控板上时不一定会持续上报 HID 帧，随后按压物理键仍应发声。</summary>
        private const long ActiveHoldWindowMs = 1500;

        /// <summary>一次触点持续超过这个时间就是「手指搭着」，不算轻点（不会产生点击）。
        /// 700ms 与 Windows PTP 自己的 tap 判定窗口对齐：慢速轻点也算。</summary>
        public const long MaxTapMs = 700;

        /// <summary>点击可能比「抬手那一帧」先被分发到钩子，留一点提前量。</summary>
        private const long LookBehindMs = 60;

        /// <summary>同一次点击可能连发多个按下消息，这段时间内只响一次。</summary>
        private const long DebounceMs = 45;

        /// <summary>写在注入事件的 dwExtraInfo 里，用来认出「这是我们自己发的」。</summary>
        // 注意：必须用 long 构造。用 int 构造会在 x64 上符号扩展成 FFFFFFFFE0DD0001，
        // 而 SendInput 传出去的是 00000000E0DD0001，两边就对不上了（实测踩过这个坑）。
        public static readonly IntPtr Tag = new IntPtr(unchecked((long)0xE0DD0001));

        // 鼠标消息号：单击 / 双击第二下 / 右键 / 中键 / 侧键
        public const int MsgLeft = 0x0201, MsgLeftDouble = 0x0203, MsgRight = 0x0204,
                        MsgMiddle = 0x0207, MsgX = 0x020B;

        // Windows 触摸/笔提升成鼠标消息时打的签名（GetMessageExtraInfo / dwExtraInfo）
        private const long SignatureMask = 0xFFFFFF00L;
        private const long Signature = 0xFF515700L;

        /// <summary>对应设置里的「点击音效」。</summary>
        public static bool Enabled = true;

        /// <summary>给自检用：最近一次进入判定时的 dwExtraInfo（十六进制）。</summary>
        public static string LastExtra = "";

        /// <summary>给自检用：最近一次判定出的音色。</summary>
        public static string LastSound = "";

        /// <summary>给诊断用：最近一次为什么不响（mouse / tagged / debounce / middle / play）。</summary>
        public static string LastDecision = "";

        [DllImport("user32.dll")]
        private static extern uint GetDoubleClickTime();

        private static long _lastTouch = long.MinValue / 4;
        private static long _touchStartMs = long.MinValue / 4;
        private static long _lastTapLiftMs = long.MinValue / 4;
        private static long _lastPlay = long.MinValue / 4;
        private static long _lastLeftMs = long.MinValue / 4;
        private static int _lastLeftX = int.MinValue, _lastLeftY = int.MinValue;
        private static int _touchActive;        // 当前板上有没有手指
        private static int _everTouched;        // 本次运行有没有见过触点
        private static int _plays;

        /// <summary>本次运行里响过多少次（自检 / 诊断用）。</summary>
        public static int Plays { get { return _plays; } }

        /// <summary>触摸板每帧调一次，count 是本帧触点数（0 = 手已离开）。</summary>
        /// <remarks>
        /// EdgePad 自己以 125Hz 直读 PTP HID，所以能精确认出「一次轻点」，
        /// 而不是靠「最近 400ms 碰过板子」这种会把鼠标点击也放进去的模糊判据。
        /// </remarks>
        public static void OnTouchFrame(long now, int count)
        {
            if (count > 0)
            {
                if (Volatile.Read(ref _touchActive) == 0)
                {
                    Volatile.Write(ref _touchStartMs, now);
                    Volatile.Write(ref _touchActive, 1);
                }
                Volatile.Write(ref _lastTouch, now);
                if (Volatile.Read(ref _everTouched) == 0) Volatile.Write(ref _everTouched, 1);
            }
            else if (Volatile.Read(ref _touchActive) != 0)
            {
                Volatile.Write(ref _touchActive, 0);
                long dur = now - Volatile.Read(ref _touchStartMs);
                // 只有短按才是 tap-to-click 的那一下；手指搭着再松开不会产生点击
                if (dur >= 0 && dur <= MaxTapMs)
                    Volatile.Write(ref _lastTapLiftMs, now);
            }
        }

        /// <summary>兼容旧调用与自检：只记一笔触点，等价于一次正在进行的轻点。</summary>
        public static void NoteTouch(long now) { OnTouchFrame(now, 1); }

        /// <summary>清空判定状态（只给自检 / 诊断用）。</summary>
        internal static void ResetForTest()
        {
            Volatile.Write(ref _touchActive, 0);
            Volatile.Write(ref _everTouched, 0);
            Volatile.Write(ref _touchStartMs, long.MinValue / 4);
            Volatile.Write(ref _lastTapLiftMs, long.MinValue / 4);
            Volatile.Write(ref _lastTouch, long.MinValue / 4);
            Volatile.Write(ref _lastPlay, long.MinValue / 4);
            Volatile.Write(ref _lastLeftMs, long.MinValue / 4);
            Volatile.Write(ref _plays, 0);
            LastSound = "";
            LastDecision = "";
        }

        /// <summary>这个时刻的点击是不是触摸板产生的。物理鼠标一律 false。</summary>
        public static bool FromTouchpad(long now, IntPtr extraInfo)
        {
            // 1. Windows 把触摸/笔提升成鼠标消息时打的签名，是最硬的证据
            if ((extraInfo.ToInt64() & SignatureMask) == Signature) return true;

            // 2. 刚完成一次轻点：PTP 的 tap-to-click 就在抬手时合成点击
            long sinceLift = now - Volatile.Read(ref _lastTapLiftMs);
            if (sinceLift >= -LookBehindMs && sinceLift <= WindowMs) return true;

            // 3. 手指还在板上：按在板上按物理键（主流点击方式之一）也是触摸板点击，
            //    不限停留时长——上一版限 350ms 把这类点击全误杀了（用户反馈"点击没声了"）。
            //    手指搭板 + 用鼠标点的误响场景很罕见，两害相权取其轻。
            if (Volatile.Read(ref _touchActive) != 0
                && now - Volatile.Read(ref _lastTouch) <= ActiveHoldWindowMs) return true;

            // 注意：这里没有「从没见过触点就一律发声」的兜底。
            // 那个兜底正是「鼠标点击也响」的元凶——功能宁可不响，也不能乱响。
            return false;
        }

        public static bool FromTouchpad(long now) { return FromTouchpad(now, IntPtr.Zero); }

        /// <summary>钩子回调里调：鼠标按键按下。msg 决定用哪一种点击音。</summary>
        public static void OnButtonDown(long now, IntPtr extraInfo, int msg, int x, int y)
        {
            LastExtra = extraInfo.ToInt64().ToString("X");
            if (!Enabled || !SoundFx.Enabled) { LastDecision = "off"; return; }
            if (extraInfo == Tag)
            {
                Volatile.Write(ref _lastTagged, now);   // 自己发的
                LastDecision = "tagged";
                return;
            }
            if (!FromTouchpad(now, extraInfo)) { LastDecision = "mouse"; return; }
            if (now - Volatile.Read(ref _lastPlay) < DebounceMs) { LastDecision = "debounce"; return; }

            // 先决定响哪一种，再计数——中键/侧键根本不响，不能把次数也算进去
            int kind = 0;      // 1=单击 2=双击 3=右键
            if (msg == MsgLeftDouble)
            {
                // 低层钩子看到的是原始按下，WM_LBUTTONDBLCLK 是窗口类翻译出来的，
                // 正常走不到这里。真到这里就用单次判定兜底。
                kind = 2;
            }
            else if (msg == MsgLeft)
            {
                // 双击要自己判：低层钩子拿不到系统翻译后的 DBLCLK 消息。
                // 时间窗用系统的双击设置，位置容差 5px（手抖 / 触控板微移都算双击）。
                bool isDouble = now - Volatile.Read(ref _lastLeftMs) <= GetDoubleClickTime()
                             && Math.Abs(x - _lastLeftX) <= 5 && Math.Abs(y - _lastLeftY) <= 5;
                Volatile.Write(ref _lastLeftMs, now);
                _lastLeftX = x; _lastLeftY = y;
                kind = isDouble ? 2 : 1;
            }
            else if (msg == MsgRight) kind = 3;

            if (kind == 0) { LastSound = "none"; LastDecision = "middle"; return; }   // 中键 / 侧键静音

            if (now - Volatile.Read(ref _lastPlay) < DebounceMs) { LastDecision = "debounce"; return; }
            Volatile.Write(ref _lastPlay, now);
            _plays++;

            LastDecision = "play";
            if (kind == 2) { LastSound = "double"; SoundFx.ClickDouble(); }
            else if (kind == 3) { LastSound = "right"; SoundFx.ClickRight(); }
            else { LastSound = "left"; SoundFx.ClickLeft(); }
        }

        /// <summary>给自检用：直接判一次，不发声。</summary>
        internal static bool WouldPlay(long now, IntPtr extraInfo)
        {
            if (!Enabled || !SoundFx.Enabled) return false;
            if (extraInfo == Tag) return false;
            if (!FromTouchpad(now, extraInfo)) return false;
            return now - Volatile.Read(ref _lastPlay) >= DebounceMs;
        }

        /// <summary>把注入事件打上标记（MouseAction / WindowDrag 构造 INPUT 后调）。</summary>
        public static void Mark(ref Native.INPUT input)
        {
            input.u.mi.dwExtraInfo = Tag;
        }

        private static long _lastTagged = long.MinValue / 4;
    }
}
