using System;

namespace EdgePad
{
    /// <summary>
    /// 滚轮速度 / 鼠标移动速度的倍率换算（纯函数，便于自检）。
    /// 默认 1.0× 时与改造前完全一致：滚轮每档仍是 120，指针位移不做任何缩放。
    /// </summary>
    public static class SpeedMath
    {
        public const double DefaultSpeed = 1.0;
        public const double MinWheelSpeed = 0.5;
        public const double MaxWheelSpeed = 4.0;
        public const double MinPointerSpeed = 0.5;
        public const double MaxPointerSpeed = 3.0;

        /// <summary>系统滚轮一档（WHEEL_DELTA）。</summary>
        public const int WheelNotchDelta = 120;

        /// <summary>单次滚轮事件最多发出的 delta（10 档），避免异常值被应用截断。</summary>
        public const int MaxWheelDeltaPerEvent = 1200;

        public static double ClampWheelSpeed(double v)
        {
            if (double.IsNaN(v) || double.IsInfinity(v) || v <= 0) return DefaultSpeed;
            return Math.Max(MinWheelSpeed, Math.Min(MaxWheelSpeed, v));
        }

        public static double ClampPointerSpeed(double v)
        {
            if (double.IsNaN(v) || double.IsInfinity(v) || v <= 0) return DefaultSpeed;
            return Math.Max(MinPointerSpeed, Math.Min(MaxPointerSpeed, v));
        }

        /// <summary>
        /// 把「整数档 × 倍率」换算成实际发出的滚轮 delta（120 的整数倍），
        /// 不足一档的余量留在 carry 里，下次继续累计；方向反转时丢弃旧余量。
        /// 1.0× 时直接返回 notches × 120 并清空 carry（与原行为一致）。
        /// </summary>
        public static int ScaleWheelDelta(int notches, double speed, ref double carry)
        {
            if (notches == 0) return 0;
            speed = ClampWheelSpeed(speed);
            if (Math.Abs(speed - DefaultSpeed) < 1e-9)
            {
                carry = 0;
                return ClampEventDelta(notches * WheelNotchDelta);
            }

            double dir = Math.Sign(notches);
            if (carry != 0 && Math.Sign(carry) != Math.Sign(dir)) carry = 0;

            double total = carry + notches * (double)WheelNotchDelta * speed;
            int whole = (int)Math.Truncate(total / WheelNotchDelta);   // 向零取整：正负方向对称
            double rest = total - whole * WheelNotchDelta;
            int raw = whole * WheelNotchDelta;
            int delta = ClampEventDelta(raw);
            // 被单次上限截断时不再保留余量，避免下一次突然补发一大截
            carry = delta == raw ? rest : 0;
            return delta;
        }

        private static int ClampEventDelta(int delta)
        {
            if (delta > MaxWheelDeltaPerEvent) return MaxWheelDeltaPerEvent;
            if (delta < -MaxWheelDeltaPerEvent) return -MaxWheelDeltaPerEvent;
            return delta;
        }
    }
}
