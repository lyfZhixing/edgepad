using System;
using System.Collections.Generic;
using System.Text;

namespace EdgePad
{
    /// <summary>
    /// 键名的唯一真相来源：录制（VK → 名字）和发送（名字 → VK）共用一张表。
    /// <para>
    /// 以前 <c>KeySender.KeyName</c> 和 <c>KeySender.BuildChord</c> 各有一份映射，
    /// 而且不对称：KeyName 会把 OemPlus 输出成 "+"，但 Map 里根本没有 "+" 这个键，
    /// 于是录进去的 Ctrl+- / Ctrl+/ 存得下、发不出（BuildChord 返回 null，静默失败）。
    /// 更糟的是 BuildChord 用 '+' 当分隔符，"Ctrl++" 会被切碎。
    /// 这里把 Oem 键统一改成不带符号的名字（Plus / Minus / Slash…），从根上避免分隔符冲突。
    /// </para>
    /// <para>
    /// 老配置里可能还留着 "+" "-" "/" 这些旧名字，作为别名保留，保证历史配置不失效。
    /// </para>
    /// </summary>
    public static class KeyNames
    {
        private static readonly Dictionary<string, ushort> ByName =
            new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase);

        private static readonly Dictionary<ushort, string> ByVk = new Dictionary<ushort, string>();

        static KeyNames()
        {
            for (int i = 0; i < 26; i++) Add(((char)('A' + i)).ToString(), (ushort)(0x41 + i));
            for (int i = 0; i < 10; i++) Add(((char)('0' + i)).ToString(), (ushort)(0x30 + i));
            for (int i = 1; i <= 24; i++) Add("F" + i, (ushort)(0x70 + i - 1));

            // 通用修饰键（左右不分：SendInput 发左修饰键即可，系统会归一）
            Add("Ctrl", 0x11); Add("Control", 0x11);
            Add("Shift", 0x10);
            Add("Alt", 0x12); Add("Menu", 0x12);
            Add("Win", 0x5B); Add("Windows", 0x5B); Add("LWin", 0x5B); Add("RWin", 0x5C);

            // 区分左右侧的修饰键与 Copilot 键（F23）：用于需要“只认左/右 Ctrl、Alt”的配置（如窗口拖动调整键）
            Add("LCtrl", 0xA2); Add("LeftCtrl", 0xA2); Add("LControl", 0xA2); Add("LeftControl", 0xA2);
            Add("RCtrl", 0xA3); Add("RightCtrl", 0xA3); Add("RControl", 0xA3); Add("RightControl", 0xA3);
            Add("LShift", 0xA0); Add("LeftShift", 0xA0);
            Add("RShift", 0xA1); Add("RightShift", 0xA1);
            Add("LAlt", 0xA4); Add("LeftAlt", 0xA4); Add("LMenu", 0xA4);
            Add("RAlt", 0xA5); Add("RightAlt", 0xA5); Add("RMenu", 0xA5);
            Add("Copilot", 0x86); Add("CopilotKey", 0x86);   // 标准 Copilot 键固件发送 Win+Shift+F23

            // 编辑与导航
            Add("Tab", 0x09);
            Add("Enter", 0x0D); Add("Return", 0x0D);
            Add("Esc", 0x1B); Add("Escape", 0x1B);
            Add("Space", 0x20);
            Add("Backspace", 0x08); Add("Back", 0x08);
            Add("Delete", 0x2E); Add("Del", 0x2E);
            Add("Insert", 0x2D); Add("Ins", 0x2D);
            Add("Up", 0x26); Add("Down", 0x28); Add("Left", 0x25); Add("Right", 0x27);
            Add("Home", 0x24); Add("End", 0x23);
            Add("PgUp", 0x21); Add("PageUp", 0x21);
            Add("PgDn", 0x22); Add("PageDown", 0x22);
            Add("CapsLock", 0x14); Add("NumLock", 0x90); Add("ScrollLock", 0x91);
            Add("Apps", 0x5D); Add("ContextMenu", 0x5D);

            // 小键盘
            for (int i = 0; i <= 9; i++) Add("Num" + i, (ushort)(0x60 + i));
            Add("NumPlus", 0x6B); Add("NumMinus", 0x6D);
            Add("NumStar", 0x6A); Add("NumSlash", 0x6F);
            Add("NumDot", 0x6E); Add("NumEnter", 0x0D);

            // 主键区符号键：名字不带符号，避免和 '+' 分隔符打架
            Add("Plus", 0xBB); Add("Minus", 0xBD);
            Add("Comma", 0xBC); Add("Period", 0xBE);
            Add("Slash", 0xBF); Add("Semicolon", 0xBA);
            Add("Quote", 0xDE); Add("LBracket", 0xDB);
            Add("RBracket", 0xDD); Add("Backslash", 0xDC);
            Add("Tilde", 0xC0); Add("Oem102", 0xE2);

            // 媒体与系统键
            Add("PrintScreen", 0x2C); Add("PrtSc", 0x2C); Add("PrtScn", 0x2C); Add("Snapshot", 0x2C);
            Add("MediaPlayPause", 0xB3); Add("MediaNext", 0xB0);
            Add("MediaPrev", 0xB1); Add("MediaStop", 0xB2);
            Add("VolumeUp", 0xAF); Add("VolumeDown", 0xAE); Add("VolumeMute", 0xAD);

            // 老配置兼容：这些是旧版 KeyName 会输出、但旧 Map 解析不了的写法
            ByName["+"] = 0xBB; ByName["-"] = 0xBD;
            ByName[","] = 0xBC; ByName["."] = 0xBE;
            ByName["/"] = 0xBF; ByName[";"] = 0xBA;
            ByName["'"] = 0xDE; ByName["["] = 0xDB;
            ByName["]"] = 0xDD; ByName["\\"] = 0xDC;
            ByName["`"] = 0xC0;
        }

        private static void Add(string name, ushort vk)
        {
            if (!ByName.ContainsKey(name)) ByName[name] = vk;
            if (!ByVk.ContainsKey(vk)) ByVk[vk] = name;
        }

        /// <summary>VK → 规范名字。不认识的键返回 null。</summary>
        public static string Of(int vk)
        {
            string n;
            return ByVk.TryGetValue((ushort)vk, out n) ? n : null;
        }

        /// <summary>名字 → VK。不认识的返回 0。</summary>
        public static ushort Vk(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return 0;
            ushort vk;
            return ByName.TryGetValue(name.Trim(), out vk) ? vk : (ushort)0;
        }

        public static bool IsModifier(int vk)
        {
            return vk == 0x11 || vk == 0x10 || vk == 0x12 || vk == 0x5B || vk == 0x5C
                || vk == 0xA0 || vk == 0xA1 || vk == 0xA2 || vk == 0xA3 || vk == 0xA4 || vk == 0xA5;
        }

        /// <summary>按固定顺序拼组合键：Ctrl → Shift → Alt → Win → 主键。</summary>
        public static string Chord(bool ctrl, bool shift, bool alt, bool win, int vk)
        {
            var sb = new StringBuilder();
            if (ctrl) sb.Append("Ctrl+");
            if (shift) sb.Append("Shift+");
            if (alt) sb.Append("Alt+");
            if (win) sb.Append("Win+");
            sb.Append(Of(vk) ?? ("VK" + vk.ToString("X2")));
            return sb.ToString();
        }

        public static string ModifierText(bool ctrl, bool shift, bool alt, bool win)
        {
            var sb = new StringBuilder();
            if (ctrl) sb.Append("Ctrl ");
            if (shift) sb.Append("Shift ");
            if (alt) sb.Append("Alt ");
            if (win) sb.Append("Win ");
            return sb.ToString().Trim();
        }

        /// <summary>只有修饰键的组合（如 Ctrl+Alt），用于录制“纯修饰键”组合。</summary>
        public static string ModifierChord(bool ctrl, bool shift, bool alt, bool win)
        {
            var sb = new StringBuilder();
            if (ctrl) sb.Append("Ctrl+");
            if (shift) sb.Append("Shift+");
            if (alt) sb.Append("Alt+");
            if (win) sb.Append("Win+");
            return sb.Length > 0 ? sb.ToString(0, sb.Length - 1) : "";
        }

        /// <summary>拆 "Ctrl+Shift+C"。任何一段解析不出来就整条判为无效，避免发出半截键。</summary>
        public static bool TryParse(string spec, out List<ushort> mods, out ushort key)
        {
            mods = new List<ushort>();
            key = 0;
            if (string.IsNullOrWhiteSpace(spec)) return false;

            string s = spec.Trim();

            // 加号键本身要单独处理：它是分隔符，所以 "Ctrl++" 里最后那个 '+' 属于主键。
            // "Ctrl+" 这种只有一个尾巴的，当作残缺写法拒掉（否则分不清是漏写还是加号）。
            bool plusKey = false;
            if (s == "+") { key = 0xBB; return true; }
            if (s.EndsWith("+"))
            {
                string cut = s.Substring(0, s.Length - 1);
                if (!cut.EndsWith("+")) return false;
                plusKey = true;
                s = cut;
            }

            var parts = new List<string>(s.Split('+'));
            while (parts.Count > 0 && parts[parts.Count - 1].Trim().Length == 0) parts.RemoveAt(parts.Count - 1);

            for (int i = 0; i < parts.Count; i++)
            {
                string t = parts[i].Trim();
                if (t.Length == 0) return false;
                ushort vk = Vk(t);
                if (vk == 0) return false;
                mods.Add(vk);
            }

            if (plusKey)
            {
                key = 0xBB;
                return true;
            }

            if (mods.Count == 0) return false;
            key = mods[mods.Count - 1];
            mods.RemoveAt(mods.Count - 1);
            return key != 0;
        }
    }
}
