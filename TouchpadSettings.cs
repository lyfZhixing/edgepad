using System;
using Microsoft.Win32;

namespace EdgePad
{
    /// <summary>
    /// 读 Windows 精准触摸板的系统手势开关（HKCU\...\PrecisionTouchPad）。
    /// <para>
    /// 用途：双指 / 三指轨迹的 ⚠ 冲突提醒和确认弹窗，只在系统手势确实开着时才出现——
    /// 用户已经按提示把系统手势关掉后，警告就不该再纠缠。
    /// </para>
    /// <para>
    /// 键名实测（Windows 11）：ThreeFingerSlideEnabled（三指滑动：切换应用 / 任务视图 / 无）、
    /// PanEnabled（双指滚动）。0 = 关，非 0 = 开（未显式设置时是 0xFFFF / 0xFFFFFFFF 这类默认值，同样算开）。
    /// 读不到键（非精准触摸板 / 权限异常）时按「开着」处理：宁可多提醒，不可静默冲突。
    /// </para>
    /// </summary>
    public static class TouchpadSettings
    {
        private const string KeyPath = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad";

        /// <summary>系统三指滑动是否开着（1=切换应用 2=任务视图 …，0=无）。</summary>
        public static bool ThreeFingerSlideOn()
        {
            return FlagOn("ThreeFingerSlideEnabled");
        }

        /// <summary>系统双指滚动是否开着（PanEnabled，0 = 关）。</summary>
        public static bool TwoFingerScrollOn()
        {
            return FlagOn("PanEnabled");
        }

        /// <summary>三指冲突提醒是否还需要：滑动开着就算需要（三指点击无轨迹，不打断画手势）。</summary>
        public static bool ThreeFingerConflict()
        {
            return ThreeFingerSlideOn();
        }

        private static bool FlagOn(string name)
        {
            try
            {
                object v = Registry.GetValue(KeyPath, name, null);
                if (v is int i) return i != 0;
                if (v != null && int.TryParse(v.ToString(), out int n)) return n != 0;
                return true;    // 键不存在 = 无法确认，按开着处理
            }
            catch { return true; }
        }
    }
}
