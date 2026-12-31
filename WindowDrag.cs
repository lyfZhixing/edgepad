using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace EdgePad
{
    public enum SnapZone { None, Left, Right, Maximize, TopLeft, TopRight, BottomLeft, BottomRight }

    /// <summary>拖动目标抽象，便于自检替换。</summary>
    public interface IWindowTarget
    {
        int ScreenWidth { get; }
        int ScreenHeight { get; }
        bool TryCapture(out IntPtr hwnd, out int x, out int y);
        void Move(IntPtr hwnd, int x, int y);
        SnapZone EvaluateSnap(IntPtr hwnd);
        void ApplySnap(IntPtr hwnd, SnapZone zone);
        bool TryCurrent(out IntPtr hwnd);
        bool CycleWindow(IntPtr hwnd);
        bool MaximizeWindow(IntPtr hwnd);
        bool TryGetCursor(out int x, out int y);
        bool TryGetVirtualScreen(out int x, out int y, out int width, out int height);
        bool TryGetWindowRect(IntPtr hwnd, out int x, out int y, out int width, out int height);
        void SetCursor(int x, int y);
        void MouseDown();
        void MouseMoveTo(int x, int y);
        void MouseUp();
        void MiddleMouseDown();
        void MiddleMouseUp();
        bool IsMaximized(IntPtr hwnd);
        void Restore(IntPtr hwnd);
        void SetWindowRect(IntPtr hwnd, int x, int y, int width, int height);
        bool TryGetWorkArea(IntPtr hwnd, out int x, out int y, out int width, out int height);
    }

    /// <summary>
    /// “按住自定义按键/组合键 + 拖动窗口手势 = 调整窗口大小”的按键配置与检测。
    /// 配置为规范化组合键字符串（如 Alt、Ctrl+Alt、Ctrl+Shift+F6）或 none（停用），由用户录制，不写死候选。
    /// 只用 GetAsyncKeyState 读取物理按键状态，不注入任何键盘事件，也不拦截按键，
    /// 因此不会影响游戏/输入法/Office/浏览器等其它软件的原生按键与组合键。
    /// </summary>
    public static class DragResizeModifier
    {
        public const string None = "none";
        public const string Default = "Alt";
        public const string Copilot = "Copilot";

        // 规范化输出顺序：区分左右侧的修饰键在前，通用修饰键在后（老配置的“左右任一侧”语义保持不变）
        private static readonly string[] ModifierOrder =
        {
            "LCtrl", "RCtrl", "Ctrl", "LShift", "RShift", "Shift", "LAlt", "RAlt", "Alt", "Win"
        };

        /// <summary>
        /// 规范化为组合键字符串：区分左/右 Ctrl、Alt、Shift（LCtrl/RCtrl/LAlt/RAlt/LShift/RShift），
        /// 通用 Ctrl/Shift/Alt/Win 仍表示“左右任一侧”；Copilot 键（系统固件发送 Win+Shift+F23）统一记为 Copilot。
        /// </summary>
        public static string Normalize(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) return Default;
            string raw = key.Trim();
            if (string.Equals(raw, None, StringComparison.OrdinalIgnoreCase)
                || raw == "不启用" || raw == "未启用" || raw == "停用")
                return None;

            var mods = new List<string>();
            var others = new List<string>();
            bool sawWin = false, sawShift = false, sawCopilot = false;

            foreach (string part in raw.Split('+'))
            {
                string t = part.Trim();
                if (t.Length == 0) return None;
                switch (t.ToLowerInvariant())
                {
                    case "lctrl": case "leftctrl": case "lcontrol": case "leftcontrol":
                        AddUnique(mods, "LCtrl"); continue;
                    case "rctrl": case "rightctrl": case "rcontrol": case "rightcontrol":
                        AddUnique(mods, "RCtrl"); continue;
                    case "lshift": case "leftshift":
                        AddUnique(mods, "LShift"); sawShift = true; continue;
                    case "rshift": case "rightshift":
                        AddUnique(mods, "RShift"); sawShift = true; continue;
                    case "lalt": case "leftalt": case "lmenu":
                        AddUnique(mods, "LAlt"); continue;
                    case "ralt": case "rightalt": case "rmenu":
                        AddUnique(mods, "RAlt"); continue;
                    case "ctrl": case "control":
                        AddUnique(mods, "Ctrl"); continue;
                    case "shift":
                        AddUnique(mods, "Shift"); sawShift = true; continue;
                    case "alt": case "menu":
                        AddUnique(mods, "Alt"); continue;
                    case "win": case "windows": case "lwin": case "rwin":
                        AddUnique(mods, "Win"); sawWin = true; continue;
                    case "copilot": case "copilotkey":
                        sawCopilot = true; continue;
                }

                ushort vk = KeyNames.Vk(t);
                if (vk == 0) return None;
                if (vk == 0x86) { sawCopilot = true; continue; }   // F23 即 Copilot 键的固件按键
                if (vk == 0xA2) { AddUnique(mods, "LCtrl"); continue; }
                if (vk == 0xA3) { AddUnique(mods, "RCtrl"); continue; }
                if (vk == 0xA0) { AddUnique(mods, "LShift"); continue; }
                if (vk == 0xA1) { AddUnique(mods, "RShift"); continue; }
                if (vk == 0xA4) { AddUnique(mods, "LAlt"); continue; }
                if (vk == 0xA5) { AddUnique(mods, "RAlt"); continue; }
                string name = KeyNames.Of(vk);
                if (name == null) return None;
                if (!others.Contains(name)) others.Add(name);
            }

            // Copilot 键在系统里就是 Win+Shift+F23（老版本录制结果也长这样）：识别为标准 Copilot 键
            if (sawCopilot)
            {
                if (mods.Count == 0 || (mods.Count == 2 && sawWin && sawShift)) return Copilot;
                if (!others.Contains(Copilot)) others.Add(Copilot);
            }
            if (mods.Count == 0 && others.Count == 0) return None;

            var sb = new StringBuilder();
            foreach (string m in ModifierOrder)
                if (mods.Contains(m)) sb.Append(m).Append('+');
            foreach (string o in others) sb.Append(o).Append('+');
            if (sb.Length == 0) return None;
            return sb.ToString(0, sb.Length - 1);
        }

        private static void AddUnique(List<string> list, string token)
        {
            if (!list.Contains(token)) list.Add(token);
        }

        public static string DisplayName(string key)
        {
            string norm = Normalize(key);
            if (norm == None) return "不启用";
            var sb = new StringBuilder();
            foreach (string token in norm.Split('+'))
            {
                string label;
                switch (token)
                {
                    case "LCtrl": label = "左Ctrl"; break;
                    case "RCtrl": label = "右Ctrl"; break;
                    case "LShift": label = "左Shift"; break;
                    case "RShift": label = "右Shift"; break;
                    case "LAlt": label = "左Alt"; break;
                    case "RAlt": label = "右Alt"; break;
                    case "Copilot": label = "Copilot键"; break;
                    default: label = token; break;
                }
                if (sb.Length > 0) sb.Append('+');
                sb.Append(label);
            }
            return sb.ToString();
        }

        /// <summary>组合键里的每个按键都处于按下状态才算命中（LCtrl/RCtrl 等只认指定那一侧；通用 Ctrl/Alt 左右任一侧均可）。</summary>
        public static bool IsHeld(string key, Func<int, bool> isDown)
        {
            if (isDown == null) return false;
            string norm = Normalize(key);
            if (norm == None) return false;
            foreach (string token in norm.Split('+'))
                if (!IsTokenDown(token, isDown)) return false;
            return true;
        }

        private static bool IsTokenDown(string token, Func<int, bool> isDown)
        {
            switch (token)
            {
                case "LCtrl": return isDown(0xA2);
                case "RCtrl": return isDown(0xA3);
                case "Ctrl": return isDown(0x11) || isDown(0xA2) || isDown(0xA3);
                case "LShift": return isDown(0xA0);
                case "RShift": return isDown(0xA1);
                case "Shift": return isDown(0x10) || isDown(0xA0) || isDown(0xA1);
                case "LAlt": return isDown(0xA4);
                case "RAlt": return isDown(0xA5);
                case "Alt": return isDown(0x12) || isDown(0xA4) || isDown(0xA5);
                case "Win": return isDown(0x5B) || isDown(0x5C);
                case "Copilot": return isDown(0x86);
                default:
                    ushort vk = KeyNames.Vk(token);
                    return vk != 0 && isDown(vk);
            }
        }

        public static bool IsHeld(string key)
        {
            // Copilot 键的 F23 由 CopilotGuard 吞掉后系统键盘状态表不会更新，同时读守卫维护的物理按下状态
            return IsHeld(key, vk => (Native.GetAsyncKeyState(vk) & 0x8000) != 0
                || (vk == 0x86 && CopilotGuard.IsDown));
        }

        /// <summary>该调整键配置是否用到了 Copilot 键（用到时需启用拦截守卫，避免按下时系统拉起 Copilot/开始菜单）。</summary>
        public static bool UsesCopilot(string key)
        {
            string norm = Normalize(key);
            return norm == Copilot || norm.StartsWith(Copilot + "+", StringComparison.Ordinal);
        }
    }

    /// <summary>窗口缩放几何计算（纯函数，便于自检覆盖）。</summary>
    public static class WindowResizeMath
    {
        public const int EdgeLeft = 1, EdgeTop = 2, EdgeRight = 4, EdgeBottom = 8;
        public const int DefaultGrip = 24;
        public const int MinWidth = 160, MinHeight = 110;

        /// <summary>靠近哪条/哪几条边：角落返回两条边，中心返回 0（由拖动方向决定）。</summary>
        public static int ClassifyEdges(int cursorX, int cursorY, int wx, int wy, int ww, int wh, int grip = DefaultGrip)
        {
            if (grip < 4) grip = 4;
            int left = cursorX - wx, right = wx + ww - cursorX;
            int top = cursorY - wy, bottom = wy + wh - cursorY;
            int gx = Math.Min(grip, Math.Max(4, ww / 4));
            int gy = Math.Min(grip, Math.Max(4, wh / 4));
            int mask = 0;
            if (left <= gx || right <= gx)
            {
                if (left <= right) mask |= EdgeLeft; else mask |= EdgeRight;
            }
            if (top <= gy || bottom <= gy)
            {
                if (top <= bottom) mask |= EdgeTop; else mask |= EdgeBottom;
            }
            return mask;
        }

        /// <summary>拖动角度落在方向扇区内（tan 22.5°≈0.414）：偏斜超过该比例才算斜向，避免轻微抖动误判成对角。</summary>
        private const double DiagonalRatio = 0.41421356;
        private const double DirectionDeadzone = 4;

        /// <summary>
        /// 按拖动方向返回 8 个方向：右/左/下/上 + 右下/左下/右上/左上。
        /// 主方向占绝对优势时只调一条边，两轴位移接近（角度在 22.5°~67.5° 之间）时两轴同时生效，形成对角缩放。
        /// </summary>
        public static int DirectionalEdges(double dx, double dy)
        {
            double ax = Math.Abs(dx), ay = Math.Abs(dy);
            if (ax < DirectionDeadzone && ay < DirectionDeadzone) return 0;
            if (ax >= ay * (1.0 / DiagonalRatio)) return dx > 0 ? EdgeRight : EdgeLeft;
            if (ay >= ax * (1.0 / DiagonalRatio)) return dy > 0 ? EdgeBottom : EdgeTop;
            return (dx > 0 ? EdgeRight : EdgeLeft) | (dy > 0 ? EdgeBottom : EdgeTop);
        }

        /// <summary>
        /// 从窗口中部起拖的渐进方向判定：先出现的主轴立即生效，之后另一轴位移也足够大再追加，
        /// 因此「先横后斜」也能平滑进入对角缩放；已生效的轴不撤销，避免窗口尺寸跳变。
        /// </summary>
        public static int UpdateDirectionalEdges(int prev, double dx, double dy)
        {
            if (prev == 0) return DirectionalEdges(dx, dy);
            int mask = prev;
            double ax = Math.Abs(dx), ay = Math.Abs(dy);
            bool hasH = (mask & (EdgeLeft | EdgeRight)) != 0;
            bool hasV = (mask & (EdgeTop | EdgeBottom)) != 0;
            // 第二轴需同时满足绝对位移 ≥ 6px 且与主轴夹角足够大，防止手抖把直线拖动变成斜向
            if (!hasH && ax >= 6 && (ay <= 0 || ax >= ay * DiagonalRatio))
                mask |= dx > 0 ? EdgeRight : EdgeLeft;
            if (!hasV && ay >= 6 && (ax <= 0 || ay >= ax * DiagonalRatio))
                mask |= dy > 0 ? EdgeBottom : EdgeTop;
            return mask;
        }

        /// <summary>按基准矩形和累计位移计算缩放后的矩形，保证不小于最小宽高。</summary>
        public static void ApplyResize(int mask, int baseX, int baseY, int baseW, int baseH,
            int dx, int dy, out int x, out int y, out int w, out int h)
        {
            x = baseX; y = baseY; w = baseW; h = baseH;
            if (baseW < 1) baseW = 1;
            if (baseH < 1) baseH = 1;

            if ((mask & EdgeLeft) != 0)
            {
                int right = baseX + baseW;
                int nx = baseX + dx;
                if (nx > right - MinWidth) nx = right - MinWidth;
                x = nx;
                w = right - nx;
            }
            else if ((mask & EdgeRight) != 0)
            {
                w = Math.Max(MinWidth, baseW + dx);
            }

            if ((mask & EdgeTop) != 0)
            {
                int bottom = baseY + baseH;
                int ny = baseY + dy;
                if (ny > bottom - MinHeight) ny = bottom - MinHeight;
                y = ny;
                h = bottom - ny;
            }
            else if ((mask & EdgeBottom) != 0)
            {
                h = Math.Max(MinHeight, baseH + dy);
            }
        }

        /// <summary>
        /// 把缩放结果夹取在工作区内（防止窗口被拖出屏幕/盖住任务栏）。按实际生效的缩放边保持对边锚定：
        /// 拖左边时右边界保持不动、左边界不小于工作区左缘；拖右边时右边界不超过工作区右缘；上下同理。
        /// 对侧边被拖出工作区时直接卡在工作区边缘，不会反过来移动整扇窗口。
        /// </summary>
        public static void ClampToWorkArea(ref int x, ref int y, ref int w, ref int h, int mask,
            int baseX, int baseY, int baseW, int baseH,
            int workLeft, int workTop, int workRight, int workBottom)
        {
            int areaW = workRight - workLeft;
            int areaH = workBottom - workTop;
            if (areaW <= 0 || areaH <= 0) return;
            int minW = Math.Min(MinWidth, areaW);
            int minH = Math.Min(MinHeight, areaH);

            if ((mask & EdgeLeft) != 0)
            {
                int right = Math.Min(baseX + baseW, workRight);
                if (right - workLeft < minW) right = workLeft + minW;
                if (right > workRight) right = workRight;
                if (x < workLeft) x = workLeft;
                if (x > right - minW) x = right - minW;
                w = Math.Max(minW, right - x);
                if (x + w > workRight) w = Math.Max(minW, workRight - x);
            }
            else if ((mask & EdgeRight) != 0)
            {
                if (x < workLeft) x = workLeft;
                int maxW = Math.Max(minW, workRight - x);
                if (w > maxW) w = maxW;
                if (w < minW) w = minW;
            }
            else
            {
                if (w > areaW) w = areaW;
                if (x < workLeft) x = workLeft;
                if (x + w > workRight) x = Math.Max(workLeft, workRight - w);
            }

            if ((mask & EdgeTop) != 0)
            {
                int bottom = Math.Min(baseY + baseH, workBottom);
                if (bottom - workTop < minH) bottom = workTop + minH;
                if (bottom > workBottom) bottom = workBottom;
                if (y < workTop) y = workTop;
                if (y > bottom - minH) y = bottom - minH;
                h = Math.Max(minH, bottom - y);
                if (y + h > workBottom) h = Math.Max(minH, workBottom - y);
            }
            else if ((mask & EdgeBottom) != 0)
            {
                if (y < workTop) y = workTop;
                int maxH = Math.Max(minH, workBottom - y);
                if (h > maxH) h = maxH;
                if (h < minH) h = minH;
            }
            else
            {
                if (h > areaH) h = areaH;
                if (y < workTop) y = workTop;
                if (y + h > workBottom) y = Math.Max(workTop, workBottom - h);
            }
        }
    }

    /// <summary>
    /// 窗口缩放的耗时遥测（只写日志，约每 2 秒 1 行）：把“不跟手”拆成输入帧间隔、后台定位排队、SetWindowPos 调用耗时，
    /// 便于判断延迟在触控采样、线程调度还是目标窗口本身。仅在实际缩放手势进行时产生日志。
    /// </summary>
    internal static class ResizeTelemetry
    {
        private const double LogEveryMs = 2000;
        private const double IdleResetMs = 1000;
        private static readonly object Gate = new object();
        private static long _lastFrameTs, _windowStartTs, _lastLogTs, _prevFrameTs;
        private static int _frames, _calls;
        private static double _gapSum, _gapMax, _callSum, _callMax, _queueSum, _queueMax;

        private static double Ms(long ticks) { return ticks * 1000.0 / Stopwatch.Frequency; }

        /// <summary>每个进入缩放的输入帧调用一次（StepWindowResize）。</summary>
        public static void MarkFrame()
        {
            long now = Stopwatch.GetTimestamp();
            string line = null;
            lock (Gate)
            {
                if (_windowStartTs == 0 || Ms(now - _lastFrameTs) > IdleResetMs)
                {
                    _windowStartTs = now; _lastLogTs = now; _prevFrameTs = 0;
                    _frames = 0; _gapSum = _gapMax = 0;
                    _calls = 0; _callSum = _callMax = _queueSum = _queueMax = 0;
                }
                if (_prevFrameTs != 0)
                {
                    double gap = Ms(now - _prevFrameTs);
                    if (gap > 0 && gap < 500) { _gapSum += gap; if (gap > _gapMax) _gapMax = gap; }
                }
                _prevFrameTs = now;
                _lastFrameTs = now;
                _frames++;
                if (Ms(now - _lastLogTs) >= LogEveryMs)
                {
                    double durSec = Math.Max(1, Ms(now - _windowStartTs)) / 1000.0;
                    line = "缩放遥测 " + durSec.ToString("0.0") + "s: 输入帧=" + _frames
                         + "(" + (_frames / durSec).ToString("0") + "fps) 帧间隔均值="
                         + Avg(_gapSum, Math.Max(0, _frames - 1)).ToString("0.0") + "ms 峰值=" + _gapMax.ToString("0.0") + "ms"
                         + " · 定位调用=" + _calls + "次 耗时均值=" + Avg(_callSum, _calls).ToString("0.00") + "ms 峰值=" + _callMax.ToString("0.0") + "ms"
                         + " 排队均值=" + Avg(_queueSum, _calls).ToString("0.00") + "ms 峰值=" + _queueMax.ToString("0.0") + "ms";
                    _windowStartTs = now; _lastLogTs = now; _prevFrameTs = 0;
                    _frames = 0; _gapSum = _gapMax = 0;
                    _calls = 0; _callSum = _callMax = _queueSum = _queueMax = 0;
                }
            }
            if (line != null) Log.Write(line);
        }

        /// <summary>后台缩放线程每发一次 SetWindowPos 调用一次。</summary>
        public static void Record(long postedTs, long callStartTs, long callEndTs)
        {
            double queue = Ms(callStartTs - postedTs);
            double call = Ms(callEndTs - callStartTs);
            if (queue < 0) queue = 0;
            if (call < 0) call = 0;
            lock (Gate)
            {
                _calls++;
                _queueSum += queue; if (queue > _queueMax) _queueMax = queue;
                _callSum += call; if (call > _callMax) _callMax = call;
            }
        }

        private static double Avg(double sum, int n) { return n > 0 ? sum / n : 0; }
    }

    /// <summary>
    /// 窗口拖动/调整黑名单：进程名或窗口类名命中时，三指/五指拖动不会抓取该窗口（也不会进入调整大小）。
    /// 默认列表参考 AltSnap 公开的默认黑名单（系统壳层、远程桌面、屏幕键盘、虚拟机窗口、任务切换器、弹出菜单/浮层等），
    /// 用户可在设置页自行增删；窗口类可直接粘贴 AltSnap 的「标题|类名」格式（自动取 | 后面的类名）。
    /// </summary>
    public static class WindowDragBlacklist
    {
        public static List<string> DefaultProcesses()
        {
            return new List<string>
            {
                "StartMenuExperienceHost.exe", "SearchApp.exe", "mstsc.exe", "msrdc.exe", "osk.exe",
                "Virtual PC.exe", "LeagueClient.exe", "LeagueClientUx.exe", "LeagueClientUxRender.exe", "yui.exe"
            };
        }

        public static List<string> DefaultClasses()
        {
            return new List<string>
            {
                // AltSnap 默认窗口黑名单（Program Manager|Progman、*|MultitaskingViewFrame、Volume Control|Tray Volume …）中的类名
                "Progman", "MultitaskingViewFrame", "Tray Volume", "TaskSwitcherWnd", "TaskSwitcherOverlayWnd",
                "WorkerW", "Shell_TrayWnd", "BaseBar", "#32768", "XamlExplorerHostIslandWindow",
                "MozillaDropShadowWindowClass", "VistaSwitcher_SwitcherWnd", "TaskListThumbnailWnd",
                "NotifyIconOverflowWindow", "Windows.UI.Core.CoreWindow", "NativeHWNDHost",
                "Xaml_WindowedPopupClass", "Shell_SecondaryTrayWnd",
                "SimpleWindowSwitcher_{BEA057BB-66C7-4758-A610-FAE6013E9F98}", "YuiWnd"
            };
        }

        private static volatile string[] _procEntries = NormalizeList(DefaultProcesses()).ToArray();
        private static volatile string[] _classEntries = NormalizeList(DefaultClasses()).ToArray();

        public static void Configure(Settings s)
        {
            Configure(s != null ? s.WindowDragBlacklistProcesses : null,
                      s != null ? s.WindowDragBlacklistClasses : null);
        }

        public static void Configure(IEnumerable<string> processes, IEnumerable<string> classes)
        {
            _procEntries = NormalizeList(processes ?? DefaultProcesses()).ToArray();
            _classEntries = NormalizeList(classes ?? DefaultClasses()).ToArray();
        }

        public static List<string> ParseEntries(string text, bool process)
        {
            var list = new List<string>();
            if (string.IsNullOrEmpty(text)) return list;
            string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("# ", StringComparison.Ordinal)) continue;
                list.Add(process ? NormalizeProcess(line) : NormalizeClass(line));
            }
            list.RemoveAll(string.IsNullOrEmpty);
            return NormalizeList(list);
        }

        public static List<string> NormalizeList(IEnumerable<string> src)
        {
            var dst = new List<string>();
            if (src == null) return dst;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in src)
            {
                if (raw == null) continue;
                string v = raw.Trim();
                if (v.Length == 0) continue;
                if (seen.Add(v)) dst.Add(v);
                if (dst.Count >= 128) break;
            }
            return dst;
        }

        private static string NormalizeProcess(string name)
        {
            string s = (name ?? "").Trim().Trim('"').Trim();
            if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                s = s.Substring(0, s.Length - 4);
            return s.Trim();
        }

        private static string NormalizeClass(string name)
        {
            string s = (name ?? "").Trim();
            int bar = s.LastIndexOf('|');
            if (bar >= 0)
            {
                // AltSnap 格式「窗口标题|窗口类」：只取类名部分；支持 *|Class、|Class、进程:标题|Class
                string tail = s.Substring(bar + 1).Trim();
                if (tail.Length > 0) s = tail;
            }
            return s;
        }

        public static bool IsBlocked(string className, string processName)
        {
            return Matches(className, processName, _procEntries, _classEntries);
        }

        public static bool Matches(string className, string processName, IEnumerable<string> processes, IEnumerable<string> classes)
        {
            string proc = NormalizeProcess(processName);
            if (proc.Length > 0 && processes != null)
            {
                foreach (string p in processes)
                {
                    if (p == null) continue;
                    string np = NormalizeProcess(p);
                    if (np.Length > 0 && string.Equals(np, proc, StringComparison.OrdinalIgnoreCase)) return true;
                }
            }
            string cls = (className ?? "").Trim();
            if (cls.Length > 0 && classes != null)
            {
                foreach (string c in classes)
                {
                    if (c == null) continue;
                    string nc = NormalizeClass(c);
                    if (nc.Length > 0 && string.Equals(nc, cls, StringComparison.OrdinalIgnoreCase)) return true;
                }
            }
            return false;
        }
    }

    public sealed class SystemWindowTarget : IWindowTarget
    {
        private const uint GA_ROOT = 2;
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;
        // 跨进程 SetWindowPos 默认同步 SendMessage（实测 WPF 单次 ~13ms）；v1.10.6 曾改成 ASYNC 后每帧无脑投递：
        // 手势帧率高于目标窗口处理速度时，消息会在目标窗口队列里越积越多 → 延迟随时间越来越大、
        // 目标窗口连续处理 resize 来不及重绘 → 扩大区域出现白块/黑块。
        // 现在改为「单帧在途 + 目标矩形确认 + 限频」：同一时刻只允许一帧异步 SetWindowPos 在途，
        // 轮询 GetWindowRect（不阻塞）等目标应用后再投下一帧（始终取最新矩形合并中间帧），
        // 并保证两帧间隔 ≥ ResizeMinIntervalMs 给目标窗口留出 WM_PAINT 时间。
        // 这样既不阻塞手势采样线程、不会消息堆积，也能让窗口全程紧跟手指且正常重绘。
        private const uint SWP_ASYNCWINDOWPOS = 0x4000;
        // 限频下限压到 10ms（100Hz）：单帧在途已保证消息不堆积，再给每帧留出一次目标窗口消息循环空隙，
        // 既不会饿死 WM_PAINT，又能紧跟 125Hz 触控采样（多数目标窗口自身布局耗时 10~20ms）。
        private const double ResizeMinIntervalMs = 10;
        // 目标窗口没按请求变化（被 min/max 约束、忽略 SetWindowPos 等）时等待 40ms 就发下一帧，
        // 原来的 100ms 会在这种窗口上把缩放拖成 10Hz 的卡顿。
        private const double ResizeInFlightTimeoutMs = 40;
        private IntPtr _capturedHwnd;
        private int _capturedX;
        private int _capturedY;

        // 缩放专用后台线程：输入线程只更新最新目标矩形，后台线程按目标窗口的消化速度逐帧应用。
        private readonly object _resizeGate = new object();
        private Thread _resizeThread;
        private bool _resizePending;
        private IntPtr _resizeHwnd;
        private int _resizeX, _resizeY, _resizeW, _resizeH;
        private long _resizePostedTs;
        private long _resizeLastActivityTs;
        private bool _resizeTimerRaised;

        public int ScreenWidth { get { return Native.GetSystemMetrics(0); } }
        public int ScreenHeight { get { return Native.GetSystemMetrics(1); } }

        public bool TryCapture(out IntPtr hwnd, out int x, out int y)
        {
            hwnd = IntPtr.Zero;
            x = 0;
            y = 0;

            Native.POINT p;
            if (!Native.GetCursorPos(out p)) return false;

            IntPtr h = Native.WindowFromPoint(p);
            if (h == IntPtr.Zero) return false;

            IntPtr root = Native.GetAncestor(h, GA_ROOT);
            if (root != IntPtr.Zero) h = root;
            if (h == IntPtr.Zero) return false;

            // 桌面/任务栏/开始菜单以及用户黑名单内的窗口不可拖动/调整大小
            if (IsBlockedForDrag(h)) return false;

            // 延迟还原最大化窗口：不要在 TryCapture 刚抓取时就 SW_RESTORE，
            // 否则三指/五指捏合触发「最大化⇄最小化」前窗口已被还原，会直接误判成最小化。
            Native.RECT r;
            if (!Native.GetWindowRect(h, out r)) return false;

            hwnd = h;
            x = r.Left;
            y = r.Top;
            _capturedHwnd = h;
            _capturedX = x;
            _capturedY = y;
            return true;
        }

        public void Move(IntPtr hwnd, int x, int y)
        {
            if (hwnd == IntPtr.Zero) return;
            if (Native.IsZoomed(hwnd))
            {
                // 真正产生拖动位移后才还原最大化窗口，避免捏合期间微抖动误还原
                if (hwnd == _capturedHwnd && Math.Abs(x - _capturedX) < 6 && Math.Abs(y - _capturedY) < 6)
                    return;
                Native.ShowWindow(hwnd, 9);   // SW_RESTORE
            }
            Native.SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
        }

        private const uint MONITOR_DEFAULTTONEAREST = 2;
        private const uint SWP_SHOWWINDOW = 0x0040;

        private static bool WorkArea(IntPtr hwnd, out Native.RECT work)
        {
            work = new Native.RECT();
            IntPtr mon = Native.MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            if (mon == IntPtr.Zero) return false;
            var mi = new Native.MONITORINFO();
            mi.cbSize = Marshal.SizeOf(typeof(Native.MONITORINFO));
            if (!Native.GetMonitorInfoW(mon, ref mi)) return false;
            work = mi.rcWork;
            return true;
        }

        public SnapZone EvaluateSnap(IntPtr hwnd)
        {
            Native.RECT r, w;
            if (!Native.GetWindowRect(hwnd, out r)) return SnapZone.None;
            if (!WorkArea(hwnd, out w)) return SnapZone.None;

            int t = (int)(24.0 * Native.GetDpiForWindow(hwnd) / 96.0);
            if (t < 12) t = 12;

            bool left = r.Left <= w.Left + t;
            bool right = r.Right >= w.Right - t;
            bool top = r.Top <= w.Top + t;
            bool bottom = r.Bottom >= w.Bottom - t;

            if (top && left) return SnapZone.TopLeft;
            if (top && right) return SnapZone.TopRight;
            if (top) return SnapZone.Maximize;
            if (bottom && left) return SnapZone.BottomLeft;
            if (bottom && right) return SnapZone.BottomRight;
            if (left) return SnapZone.Left;
            if (right) return SnapZone.Right;
            return SnapZone.None;
        }

        public void ApplySnap(IntPtr hwnd, SnapZone zone)
        {
            if (zone == SnapZone.None) return;
            if (zone == SnapZone.Maximize) { Native.ShowWindow(hwnd, 3); return; }

            Native.RECT w;
            if (!WorkArea(hwnd, out w)) return;

            int halfW = (w.Right - w.Left) / 2;
            int halfH = (w.Bottom - w.Top) / 2;
            int x = w.Left, y = w.Top, cx = halfW, cy = w.Bottom - w.Top;

            switch (zone)
            {
                case SnapZone.Left: break;
                case SnapZone.Right: x = w.Left + halfW; break;
                case SnapZone.TopLeft: cy = halfH; break;
                case SnapZone.TopRight: x = w.Left + halfW; cy = halfH; break;
                case SnapZone.BottomLeft: y = w.Top + halfH; cy = halfH; break;
                case SnapZone.BottomRight: x = w.Left + halfW; y = w.Top + halfH; cy = halfH; break;
            }

            Native.SetWindowPos(hwnd, IntPtr.Zero, x, y, cx, cy, SWP_NOZORDER | SWP_NOACTIVATE | SWP_SHOWWINDOW);
        }

        public bool TryCurrent(out IntPtr hwnd)
        {
            hwnd = IntPtr.Zero;
            Native.POINT p;
            if (!Native.GetCursorPos(out p)) return false;
            IntPtr h = Native.WindowFromPoint(p);
            if (h == IntPtr.Zero) return false;
            IntPtr root = Native.GetAncestor(h, GA_ROOT);
            if (root != IntPtr.Zero) h = root;
            if (h == IntPtr.Zero) return false;
            if (IsSystemWindow(h)) return false;
            hwnd = h;
            return true;
        }

        /// <summary>最大化 → 还原；否则 → 最小化。</summary>
        public bool CycleWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            // 跨进程调用必须用 ShowWindowAsync：同步 ShowWindow 会阻塞在手势线程里，
            // 且目标窗口的缩小动画/状态切换可能没走完，之后从任务视图/任务栏恢复时会出现
            // “先显示成任务栏小缩略图再放大”的突兀过渡。异步投递让目标窗口按原生路径完成最小化。
            if (Native.IsZoomed(hwnd)) return Native.ShowWindowAsync(hwnd, 9);    // SW_RESTORE
            return Native.ShowWindowAsync(hwnd, 6);                               // SW_MINIMIZE
        }

        public bool MaximizeWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            return Native.ShowWindowAsync(hwnd, 3);                               // SW_MAXIMIZE
        }

        public bool IsMaximized(IntPtr hwnd)
        {
            return hwnd != IntPtr.Zero && Native.IsZoomed(hwnd);
        }

        public void Restore(IntPtr hwnd)
        {
            if (hwnd != IntPtr.Zero) Native.ShowWindow(hwnd, 9);
        }

        public void SetWindowRect(IntPtr hwnd, int x, int y, int width, int height)
        {
            if (hwnd == IntPtr.Zero) return;
            lock (_resizeGate)
            {
                _resizeHwnd = hwnd;
                _resizeX = x; _resizeY = y; _resizeW = width; _resizeH = height;
                _resizePending = true;
                _resizePostedTs = Stopwatch.GetTimestamp();
                _resizeLastActivityTs = _resizePostedTs;
                if (!_resizeTimerRaised)
                {
                    // 缩放松手 500ms 后会自动恢复系统默认计时器精度
                    try { Native.TimeBeginPeriod(1); _resizeTimerRaised = true; } catch { }
                }
                if (_resizeThread == null)
                {
                    _resizeThread = new Thread(ResizeLoop) { IsBackground = true, Name = "EdgePad.WindowResize", Priority = ThreadPriority.AboveNormal };
                    _resizeThread.Start();
                }
                Monitor.Pulse(_resizeGate);
            }
        }

        private static double ElapsedMs(long fromTs, long toTs)
        {
            return (toTs - fromTs) * 1000.0 / Stopwatch.Frequency;
        }

        private void ResizeLoop()
        {
            IntPtr lastHwnd = IntPtr.Zero;
            int lastX = 0, lastY = 0, lastW = 0, lastH = 0;
            long lastSendTs = 0;

            bool inFlight = false;
            IntPtr flightHwnd = IntPtr.Zero;
            int sentX = 0, sentY = 0, sentW = 0, sentH = 0;
            int beforeX = 0, beforeY = 0, beforeW = 0, beforeH = 0;
            bool hadBefore = false;
            long flightTs = 0;

            while (true)
            {
                // 1) 上一帧还在目标窗口队列里：轮询窗口实际矩形，等它应用后再发下一帧（绝不堆积消息）
                if (inFlight)
                {
                    bool applied = false;
                    Native.RECT ar;
                    if (Native.GetWindowRect(flightHwnd, out ar))
                    {
                        int aw = ar.Right - ar.Left;
                        int ah = ar.Bottom - ar.Top;
                        bool matchesSent = Math.Abs(ar.Left - sentX) <= 1 && Math.Abs(ar.Top - sentY) <= 1
                            && Math.Abs(aw - sentW) <= 1 && Math.Abs(ah - sentH) <= 1;
                        bool changed = hadBefore && (ar.Left != beforeX || ar.Top != beforeY
                            || aw != beforeW || ah != beforeH);
                        applied = matchesSent || changed;
                    }
                    if (!applied && ElapsedMs(flightTs, Stopwatch.GetTimestamp()) < ResizeInFlightTimeoutMs)
                    {
                        Thread.Sleep(1);
                        continue;
                    }
                    inFlight = false;
                }

                // 2) 限频：给目标窗口留出重绘时间，避免连续 resize 把 WM_PAINT 饿死出现白块/黑块
                double waitMs = ResizeMinIntervalMs - ElapsedMs(lastSendTs, Stopwatch.GetTimestamp());
                if (waitMs > 0)
                {
                    if (waitMs >= 2) Thread.Sleep(1);
                    else Thread.Yield();
                    continue;
                }

                // 3) 取最新一帧目标矩形（期间到达的中间帧已被覆盖）
                IntPtr hwnd;
                int x, y, w, h;
                long postedTs;
                bool has = false;
                lock (_resizeGate)
                {
                    if (_resizePending)
                    {
                        hwnd = _resizeHwnd;
                        x = _resizeX; y = _resizeY; w = _resizeW; h = _resizeH;
                        postedTs = _resizePostedTs;
                        _resizePending = false;
                        has = true;
                    }
                    else
                    {
                        hwnd = IntPtr.Zero; x = y = w = h = 0; postedTs = 0;
                        if (_resizeTimerRaised
                            && ElapsedMs(_resizeLastActivityTs, Stopwatch.GetTimestamp()) >= 500)
                        {
                            try { Native.TimeEndPeriod(1); } catch { }
                            _resizeTimerRaised = false;
                        }
                        Monitor.Wait(_resizeGate, 20);
                    }
                }
                if (!has || hwnd == IntPtr.Zero) continue;
                if (hwnd == lastHwnd && x == lastX && y == lastY && w == lastW && h == lastH) continue;
                if (Native.IsHungAppWindow(hwnd)) continue;   // 目标无响应时不往它队列里塞消息

                Native.RECT br;
                hadBefore = Native.GetWindowRect(hwnd, out br);
                if (hadBefore)
                {
                    beforeX = br.Left; beforeY = br.Top;
                    beforeW = br.Right - br.Left; beforeH = br.Bottom - br.Top;
                }

                long callStart = Stopwatch.GetTimestamp();
                Native.SetWindowPos(hwnd, IntPtr.Zero, x, y, w, h,
                    SWP_NOZORDER | SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS);
                long nowTs = Stopwatch.GetTimestamp();
                ResizeTelemetry.Record(postedTs, callStart, nowTs);

                lastHwnd = hwnd; lastX = x; lastY = y; lastW = w; lastH = h;
                lastSendTs = nowTs;

                inFlight = true;
                flightHwnd = hwnd;
                sentX = x; sentY = y; sentW = w; sentH = h;
                flightTs = nowTs;
            }
        }

        public bool TryGetCursor(out int x, out int y)
        {
            Native.POINT p;
            if (!Native.GetCursorPos(out p)) { x = 0; y = 0; return false; }
            x = p.X;
            y = p.Y;
            return true;
        }

        public bool TryGetVirtualScreen(out int x, out int y, out int width, out int height)
        {
            x = Native.GetSystemMetrics(76);                     // SM_XVIRTUALSCREEN
            y = Native.GetSystemMetrics(77);                     // SM_YVIRTUALSCREEN
            width = Native.GetSystemMetrics(78);                 // SM_CXVIRTUALSCREEN
            height = Native.GetSystemMetrics(79);                // SM_CYVIRTUALSCREEN
            if (width <= 0 || height <= 0)
            {
                x = 0;
                y = 0;
                width = Math.Max(1, ScreenWidth);
                height = Math.Max(1, ScreenHeight);
            }
            return true;
        }

        public bool TryGetWorkArea(IntPtr hwnd, out int x, out int y, out int width, out int height)
        {
            x = 0; y = 0; width = ScreenWidth; height = ScreenHeight;
            if (hwnd == IntPtr.Zero) return false;
            IntPtr mon = Native.MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            if (mon == IntPtr.Zero) return false;
            var mi = new Native.MONITORINFO { cbSize = Marshal.SizeOf(typeof(Native.MONITORINFO)) };
            if (!Native.GetMonitorInfoW(mon, ref mi)) return false;
            Native.RECT r = mi.rcWork;
            x = r.Left; y = r.Top;
            width = Math.Max(1, r.Right - r.Left);
            height = Math.Max(1, r.Bottom - r.Top);
            return width > 0 && height > 0;
        }

        public bool TryGetWindowRect(IntPtr hwnd, out int x, out int y, out int width, out int height)
        {
            x = 0;
            y = 0;
            width = 1;
            height = 1;
            if (hwnd == IntPtr.Zero) return false;

            Native.RECT r;
            if (!Native.GetWindowRect(hwnd, out r)) return false;

            x = r.Left;
            y = r.Top;
            width = Math.Max(1, r.Right - r.Left);
            height = Math.Max(1, r.Bottom - r.Top);
            return true;
        }

        public void SetCursor(int x, int y)
        {
            Native.SetCursorPos(x, y);
        }

        public void MouseDown()
        {
            var arr = new Native.INPUT[1];
            arr[0].type = 0;                  // INPUT_MOUSE
            arr[0].u.mi.dwFlags = 0x0002;     // MOUSEEVENTF_LEFTDOWN
            ClickSound.Mark(ref arr[0]);      // 打标记：别给这次「程序发起的按下」再补一声点击音
            Injector.Post(arr);
        }

        public void MouseMoveTo(int x, int y)
        {
            int vx = Native.GetSystemMetrics(76);                    // SM_XVIRTUALSCREEN
            int vy = Native.GetSystemMetrics(77);                    // SM_YVIRTUALSCREEN
            int vw = Math.Max(2, Native.GetSystemMetrics(78));       // SM_CXVIRTUALSCREEN
            int vh = Math.Max(2, Native.GetSystemMetrics(79));       // SM_CYVIRTUALSCREEN

            int ax = (int)Math.Round((x - vx) * 65535.0 / (vw - 1));
            int ay = (int)Math.Round((y - vy) * 65535.0 / (vh - 1));
            if (ax < 0) ax = 0; else if (ax > 65535) ax = 65535;
            if (ay < 0) ay = 0; else if (ay > 65535) ay = 65535;

            var arr = new Native.INPUT[1];
            arr[0].type = 0;
            arr[0].u.mi.dx = ax;
            arr[0].u.mi.dy = ay;
            arr[0].u.mi.dwFlags = 0x0001 | 0x8000 | 0x4000;          // MOVE | ABSOLUTE | VIRTUALDESK
            Injector.Post(arr);
        }

        public void MouseUp()
        {
            var arr = new Native.INPUT[1];
            arr[0].type = 0;                  // INPUT_MOUSE
            arr[0].u.mi.dwFlags = 0x0004;     // MOUSEEVENTF_LEFTUP
            Injector.Post(arr);
        }

        /// <summary>构造单个中键按下/抬起事件，并打上点击音标记（手势音已响过，不重复）。</summary>
        internal static Native.INPUT BuildMiddleButton(uint flag)
        {
            var one = new Native.INPUT[1];
            one[0].type = 0;                  // INPUT_MOUSE
            one[0].u.mi.dwFlags = flag;
            ClickSound.Mark(ref one[0]);
            return one[0];
        }

        public void MiddleMouseDown()
        {
            Injector.Post(new[] { BuildMiddleButton(0x0020) });   // MOUSEEVENTF_MIDDLEDOWN
        }

        public void MiddleMouseUp()
        {
            Injector.Post(new[] { BuildMiddleButton(0x0040) });   // MOUSEEVENTF_MIDDLEUP
        }

        private const int GWL_STYLE = -16;
        private const int GWL_EXSTYLE = -20;
        private const int WS_CAPTION = 0x00C00000;
        private const int WS_THICKFRAME = 0x00040000;
        private const int WS_EX_TOPMOST = 0x00000008;
        private const int WS_EX_TOOLWINDOW = 0x00000080;

        private static string ProcessNameOf(IntPtr h)
        {
            try
            {
                uint pid;
                Native.GetWindowThreadProcessId(h, out pid);
                if (pid != 0)
                {
                    using (var p = Process.GetProcessById((int)pid))
                        return p.ProcessName ?? "";
                }
            }
            catch { }
            return "";
        }

        private static bool IsBlockedForDrag(IntPtr h)
        {
            if (IsSystemWindow(h)) return true;
            var cls = new StringBuilder(128);
            Native.GetClassNameW(h, cls, cls.Capacity);
            return WindowDragBlacklist.IsBlocked(cls.ToString(), ProcessNameOf(h));
        }

        private static bool IsSystemWindow(IntPtr h)
        {
            var cls = new StringBuilder(128);
            Native.GetClassNameW(h, cls, cls.Capacity);
            string className = cls.ToString();
            if (IsSystemWindowClass(className)) return true;

            int style = Native.GetWindowLong(h, GWL_STYLE);
            int exStyle = Native.GetWindowLong(h, GWL_EXSTYLE);

            Native.RECT winRect = new Native.RECT();
            Native.RECT monRect = new Native.RECT();
            bool hasMonitor = false;
            if (Native.GetWindowRect(h, out winRect))
            {
                IntPtr mon = Native.MonitorFromWindow(h, MONITOR_DEFAULTTONEAREST);
                if (mon != IntPtr.Zero)
                {
                    var mi = new Native.MONITORINFO { cbSize = Marshal.SizeOf(typeof(Native.MONITORINFO)) };
                    if (Native.GetMonitorInfoW(mon, ref mi))
                    {
                        monRect = mi.rcMonitor;
                        hasMonitor = true;
                    }
                }
            }

            string procName = ProcessNameOf(h);

            return IsNonDraggableWindow(className, procName, style, exStyle, winRect, monRect, hasMonitor);
        }

        /// <summary>
        /// 判定窗口是否属于不可拖动的系统宿主或全屏截屏遮罩层（纯函数，便于自检覆盖）。
        /// </summary>
        internal static bool IsNonDraggableWindow(
            string className,
            string processName,
            int style,
            int exStyle,
            Native.RECT winRect,
            Native.RECT monitorRect,
            bool hasMonitor)
        {
            if (IsSystemWindowClass(className)) return true;

            bool topmost = (exStyle & WS_EX_TOPMOST) != 0;
            bool toolWin = (exStyle & WS_EX_TOOLWINDOW) != 0;
            bool hasCaption = (style & WS_CAPTION) == WS_CAPTION;
            bool hasThickFrame = (style & WS_THICKFRAME) != 0;
            bool coversMonitor = hasMonitor
                && winRect.Left <= monitorRect.Left + 2
                && winRect.Top <= monitorRect.Top + 2
                && winRect.Right >= monitorRect.Right - 2
                && winRect.Bottom >= monitorRect.Bottom - 2;

            // 1. 通用全屏无边框置顶遮罩规则：覆盖 Win11/Win10 截图遮罩、SnowShot/Snipaste/PixPin/微信QQ截图等浮层
            if (topmost && !hasCaption && !hasThickFrame && coversMonitor) return true;

            // 2. 系统截图进程显式兜底：ScreenClippingHost 一律不可拖；SnippingTool 放行普通编辑器主窗，拦截其置顶/无缩放边框/工具浮层
            if (!string.IsNullOrEmpty(processName))
            {
                if (string.Equals(processName, "ScreenClippingHost", StringComparison.OrdinalIgnoreCase))
                    return true;
                if (string.Equals(processName, "SnippingTool", StringComparison.OrdinalIgnoreCase)
                    && (topmost || toolWin || !hasThickFrame || coversMonitor))
                    return true;
            }

            return false;
        }

        /// <summary>判定窗口类名是否属于桌面、任务栏、任务视图、系统截屏等不可拖动的系统宿主窗口。</summary>
        internal static bool IsSystemWindowClass(string className)
        {
            if (string.IsNullOrEmpty(className)) return false;
            return className == "Progman"
                || className == "WorkerW"
                || className == "Shell_TrayWnd"
                || className == "Shell_SecondaryTrayWnd"
                || className == "Windows.UI.Core.CoreWindow"
                || className == "XamlExplorerHostIslandWindow"          // Win11 任务视图 / Alt+Tab / 系统 XAML 浮层
                || className == "MultitaskingViewFrame"                 // Win10 任务视图 / Alt+Tab
                || className == "ForegroundStaging"                     // 系统切换过渡宿主
                || className == "TopLevelWindowForOverflowXamlIsland"   // Win11 任务栏溢出托盘
                || className == "TaskListThumbnailWnd"                  // 任务栏缩略图预览
                || className == "Microsoft-Windows-SnippingTool"        // Win11 截图工具遮罩宿主
                || className == "ScreenClippingWindow"                  // 系统屏幕剪辑浮层
                || className == "SnippingTool.CaptureOverlay"           // Win11 截图工具捕获覆盖层
                || className == "Xaml_WindowedPopupClass";              // WinUI3 系统浮层工具条（如截图顶部工具栏）
        }

        public static string ZoneName(SnapZone z)
        {
            switch (z)
            {
                case SnapZone.Left: return "左半屏";
                case SnapZone.Right: return "右半屏";
                case SnapZone.Maximize: return "最大化";
                case SnapZone.TopLeft: return "左上 1/4";
                case SnapZone.TopRight: return "右上 1/4";
                case SnapZone.BottomLeft: return "左下 1/4";
                case SnapZone.BottomRight: return "右下 1/4";
                default: return "无";
            }
        }

        public static string TitleOf(IntPtr h)
        {
            var sb = new StringBuilder(256);
            Native.GetWindowTextW(h, sb, sb.Capacity);
            string t = sb.ToString();
            return string.IsNullOrEmpty(t) ? "(无标题)" : t;
        }
    }
}
