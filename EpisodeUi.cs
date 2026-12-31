using System;
using System.Windows.Automation;

namespace EdgePad
{
    /// <summary>
    /// 通过 Windows UI Automation 调用播放器界面上的「上一集 / 下一集」按钮。
    /// 面向没有键盘切集快捷键的播放器（如 TVBox Desktop）以及网页播放器：
    /// 只对目标窗口做无障碍 Invoke，不移动鼠标、不抢焦点、不注入按键，
    /// 因此不会影响目标程序的正常键鼠操作与其他功能。
    /// </summary>
    internal static class EpisodeUi
    {
        // 顺序按命中优先级排列：中文播放器最常见的按钮名在前。
        private static readonly string[] NextNames =
        {
            "下一集", "下一话", "下一期", "下一P", "下一个",
            "Next episode", "Next Episode", "Next video", "Next Video"
        };

        private static readonly string[] PrevNames =
        {
            "上一集", "上一话", "上一期", "上一P", "上一个",
            "Previous episode", "Previous Episode", "Previous video", "Previous Video", "Prev episode", "Prev Episode"
        };

        public static string[] Names(bool next)
        {
            return next ? NextNames : PrevNames;
        }

        public static string PrimaryName(bool next)
        {
            return next ? "下一集" : "上一集";
        }

        public static bool NameMatches(string candidate, bool next)
        {
            if (string.IsNullOrWhiteSpace(candidate)) return false;
            string c = candidate.Trim();
            var names = Names(next);
            for (int i = 0; i < names.Length; i++)
            {
                if (string.Equals(c, names[i], StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>在指定顶层窗口（通常是前台窗口）的无障碍树里查找并 Invoke 切集按钮。找不到返回 false。</summary>
        public static bool TryInvoke(IntPtr hwnd, bool next)
        {
            if (hwnd == IntPtr.Zero) return false;
            try
            {
                var root = AutomationElement.FromHandle(hwnd);
                if (root == null) return false;

                var names = Names(next);
                // 优先只接受 Button 类型，避免误触同名的普通文本/链接
                for (int i = 0; i < names.Length; i++)
                {
                    if (TryInvokeByName(root, names[i], true)) return true;
                }
                // 少数控件框架不暴露 Button 类型，但只有支持 InvokePattern 的元素才会被点击
                for (int i = 0; i < names.Length; i++)
                {
                    if (TryInvokeByName(root, names[i], false)) return true;
                }
            }
            catch { }
            return false;
        }

        private static bool TryInvokeByName(AutomationElement root, string name, bool requireButton)
        {
            try
            {
                Condition cond = new PropertyCondition(AutomationElement.NameProperty, name);
                if (requireButton)
                    cond = new AndCondition(cond, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
                var el = root.FindFirst(TreeScope.Descendants, cond);
                if (el == null) return false;
                try
                {
                    if (!el.Current.IsEnabled) return false;
                }
                catch { return false; }

                object pattern;
                if (el.TryGetCurrentPattern(InvokePattern.Pattern, out pattern))
                {
                    ((InvokePattern)pattern).Invoke();
                    return true;
                }
                return false;
            }
            catch { return false; }
        }
    }
}
