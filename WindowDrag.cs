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
        /// <summary>等待此前提交的移动/缩放全部落地（同步目标实现；假目标可为空操作）。</summary>
        void FlushPlacement(IntPtr hwnd);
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
            if (string.IsNullOrEmpty(norm)) return false;
            foreach (var tok in norm.Split('+'))
            {
                if (tok == Copilot) return true;
            }
            return false;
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
    /// 窗口缩放的耗时遥测（只写日志，约每 2 秒 1 行）：把“不跟手”拆成输入帧间隔、期望矩形排队/合并耗时、
    /// 目标窗口处理耗时（同步 SetWindowPos 阻塞时长），便于判断延迟在触控采样、合并等待还是目标窗口本身。
    /// 仅在实际缩放手势进行时产生日志。
    /// </summary>
    internal static class ResizeTelemetry
    {
        private const double LogEveryMs = 2000;
        private const double IdleResetMs = 1000;
        private static readonly object Gate = new object();
        private static long _lastFrameTs, _windowStartTs, _lastLogTs, _prevFrameTs;
        private static int _frames, _calls;
        private static bool _heavy, _moveOnly;
        private static string _label = "缩放遥测";
        private static double _gapSum, _gapMax, _callSum, _callMax, _queueSum, _queueMax;

        private static double Ms(long ticks) { return ticks * 1000.0 / Stopwatch.Frequency; }

        /// <summary>每个进入缩放的输入帧调用一次（StepWindowResize）。</summary>
        public static void MarkFrame() { Mark("缩放遥测"); }

        /// <summary>每个进入窗口拖动的输入帧调用一次（Move）。</summary>
        public static void MarkMoveFrame() { Mark("拖动摇测"); }

        private static void Mark(string label)
        {
            long now = Stopwatch.GetTimestamp();
            string line = null;
            lock (Gate)
            {
                _label = label;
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
                    line = _label + " " + durSec.ToString("0.0") + "s: 输入帧=" + _frames
                         + "(" + (_frames / durSec).ToString("0") + "fps) 帧间隔均值="
                         + Avg(_gapSum, Math.Max(0, _frames - 1)).ToString("0.0") + "ms 峰值=" + _gapMax.ToString("0.0") + "ms"
                         + " · 发帧=" + _calls + "(" + (_calls / durSec).ToString("0") + "fps) 目标处理均值="
                         + Avg(_callSum, _calls).ToString("0.0") + "ms 峰值=" + _callMax.ToString("0.0") + "ms"
                         + " 合并等待均值=" + Avg(_queueSum, _calls).ToString("0.0") + "ms 峰值=" + _queueMax.ToString("0.0") + "ms"
                         + " 模式=" + (_moveOnly ? "移动·" : "缩放·") + (_heavy ? "重内容(节流)" : "普通");
                    _windowStartTs = now; _lastLogTs = now; _prevFrameTs = 0;
                    _frames = 0; _gapSum = _gapMax = 0;
                    _calls = 0; _callSum = _callMax = _queueSum = _queueMax = 0;
                }
            }
            if (line != null) Log.Write(line);
        }

        /// <summary>后台放置线程每发一次同步 SetWindowPos 调用一次（同步调用时长即目标窗口处理耗时）。</summary>
        public static void Record(long postedTs, long callStartTs, long callEndTs, bool heavy, bool moveOnly)
        {
            double queue = Ms(callStartTs - postedTs);
            double call = Ms(callEndTs - callStartTs);
            if (queue < 0) queue = 0;
            if (call < 0) call = 0;
            lock (Gate)
            {
                _heavy = heavy;
                _moveOnly = moveOnly;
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

    /// <summary>
    /// 缩放发帧节流策略（纯函数，便于自检覆盖）。
    /// 普通窗口按最小间隔 + 目标单帧处理耗时自适应；Chrome/Edge/Electron/WebView2 这类把内容交给自己
    /// 合成/渲染进程的窗口，SetWindowPos 的 UI 线程调用很快返回、但真正的新画面要等渲染端异步呈现，
    /// 若按 100Hz 灌给它，渲染端来不及出帧 → 扩大区域先黑一大片、内容很久才跟上，且程序被拖得严重卡顿；
    /// 因此这类窗口限制到约 30fps，单帧跨度越大（快速甩动）越放宽间隔，让渲染端每一帧都能追上。
    /// </summary>
    internal static class WindowResizePacing
    {
        public const double LightMinPeriodMs = 10;     // 轻量窗口最小发帧间隔（约 100Hz，贴近 125Hz 触控采样）
        public const double HeavyMinPeriodMs = 32;     // 异步合成窗口最小发帧间隔（约 30fps）
        public const double ApplyFactor = 1.35;        // 按实测目标处理耗时自适应放宽（ema × 1.35）
        public const double AdaptiveMaxMs = 50;        // 自适应上限，避免慢窗口被压到极低帧率
        public const double PaintGapMs = 3;            // 同步返回后留出的空隙，让目标消息循环能处理 WM_PAINT
        public const double RefusedBackoffMs = 25;     // 目标未采纳（被最小/最大尺寸约束等）时的退避
        public const double HeavyJumpFactor = 0.15;    // 重内容窗口：单帧跨度每 1px 额外放宽的时间
        public const double HeavyJumpMaxMs = 28;       // 重内容窗口：跨度额外放宽上限

        /// <summary>窗口类（顶层或子窗口）是否属于 Chromium/Electron/WebView2 这类异步合成内容宿主。</summary>
        public static bool IsHeavyFrameworkClass(string className)
        {
            if (string.IsNullOrEmpty(className)) return false;
            string c = className.Trim();
            if (c.StartsWith("Chrome_WidgetWin", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(c, "Chrome_RenderWidgetHostHWND", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>两帧发出的最小间隔（毫秒）。jumpPx 为本次目标矩形相对上一帧的跨度之和。</summary>
        public static double PeriodMs(bool heavy, double emaApplyMs, int jumpPx)
        {
            double period = heavy ? HeavyMinPeriodMs : LightMinPeriodMs;
            double adaptive = Math.Min(AdaptiveMaxMs, Math.Max(0, emaApplyMs) * ApplyFactor);
            if (adaptive > period) period = adaptive;
            if (heavy && jumpPx > 0)
            {
                double extra = Math.Min(HeavyJumpMaxMs, jumpPx * HeavyJumpFactor);
                if (HeavyMinPeriodMs + extra > period) period = HeavyMinPeriodMs + extra;
            }
            return period;
        }

        // 拖动移动（SWP_NOSIZE）比缩放便宜：窗口内容随 DWM 图层整体平移，不需要目标窗口重排重绘，
        // 因此最小间隔更短，轻量窗口 4ms 起、重内容窗口 14ms 起（约 60fps），再按实测处理耗时自适应。
        public const double LightMoveMinPeriodMs = 4;
        public const double HeavyMoveMinPeriodMs = 14;
        public const double MoveAdaptiveFactor = 1.15;
        public const double MoveAdaptiveMaxMs = 40;

        /// <summary>拖动移动两帧发出的最小间隔（毫秒）。jumpPx 为本次位置相对上一帧的跨度（像素）。</summary>
        public static double MovePeriodMs(bool heavy, double emaApplyMs, int jumpPx)
        {
            double period = heavy ? HeavyMoveMinPeriodMs : LightMoveMinPeriodMs;
            double adaptive = Math.Min(MoveAdaptiveMaxMs, Math.Max(0, emaApplyMs) * MoveAdaptiveFactor);
            if (adaptive > period) period = adaptive;
            if (heavy && jumpPx > 0)
            {
                // 快速甩动重内容窗口时略放宽，让它的界面线程有机会处理 WM_MOVE 后的重绘
                double extra = Math.Min(6.0, jumpPx * 0.02);
                if (HeavyMoveMinPeriodMs + extra > period) period = HeavyMoveMinPeriodMs + extra;
            }
            return period;
        }
    }

    /// <summary>
    /// 主窗口挪动/缩放后“整窗重绘”自愈的节拍（纯函数，便于自检）。
    /// 连续移动时至少每隔 HealEveryMs 补一次重绘，停下后再等 SettleMs 做最后一轮兜底：
    /// WPF 只按脏区重画，快速拖动/缩放极端时可能留下旧帧残影（用户看到的“整窗叠影”）。
    /// </summary>
    public static class WindowSurfaceHealPolicy
    {
        public const int SettleMs = 90;
        public const int HealEveryMs = 250;

        /// <summary>距上次整窗重绘已达间隔（或还没重绘过）→ true：立刻补一次。</summary>
        public static bool HealNow(long nowMs, long lastHealMs)
        {
            if (lastHealMs == 0) return true;
            return nowMs - lastHealMs >= HealEveryMs;
        }

        /// <summary>
        /// 用户手动拖边框调整大小（WM_ENTERSIZEMOVE 模态循环）期间不补整窗重绘：
        /// 此时 WPF 本来就每帧全量重画，再插入整窗重绘只会白白拖慢调整大小的响应；
        /// 手动拖动也不会出现“后台 SetWindowPos 与渲染握手竞态”的旧帧，无需兜底。
        /// 手势拖动/缩放（代码路径 SetWindowPos）仍按上面节拍自愈。
        /// </summary>
        public static bool HealNow(long nowMs, long lastHealMs, bool inUserSizeMove)
        {
            if (inUserSizeMove) return false;
            return HealNow(nowMs, lastHealMs);
        }
    }

    /// <summary>
    /// 手动拖边框调整大小期间的“内容跟手”提交判定（纯函数，便于自检）。
    /// 模态循环里每个鼠标报文（每秒可达上百个）原本都触发 WPF 全量重排 + 渲染目标改尺寸 + 整窗重组，
    /// 200% DPI 渲染跟不上提交速率时积压会在拖动期间累积，松手后要消化几秒才“到位”。
    /// 做法：WM_SIZING 只记录最新目标矩形，每渲染帧至多提交一次（有挂起且目标 ≠ 当前才提交），
    /// 渲染线程永远只有一个在途帧，积压不可能累积。
    /// 提交本身再分两级（第四轮）：尺寸提交（SetWindowPos，树保持冻结）每帧都做保证边框跟手；
    /// 真实排版（全树解冻重排）按 LayoutPeriodMs 节流——真实设置页树很大，逐帧全量排版
    /// 会占满界面线程，窗口只能低频挪动，这就是“边框不跟手”的主因。
    /// </summary>
    public static class ResizeFollowPolicy
    {
        /// <summary>拖动期间真实排版的节流周期：边框每帧提交跟手，内容按此节拍分批追上，松手时必做一次收尾排版。</summary>
        public const int LayoutPeriodMs = 120;

        /// <summary>渲染帧到点：有挂起矩形且目标尺寸与当前不同 → 提交一次（改尺寸 + 真实排版）。</summary>
        public static bool ShouldApplyPending(bool hasPending, int wantW, int wantH, int curW, int curH)
        {
            if (!hasPending) return false;
            return wantW != curW || wantH != curH;
        }

        /// <summary>该帧是否顺带做一次真实排版：距上次排版超过节流周期即做（lastLayoutMs &lt;= 0 视为拖动开始后的第一次）。</summary>
        public static bool ShouldLayoutNow(long nowMs, long lastLayoutMs)
            => lastLayoutMs <= 0 || nowMs - lastLayoutMs >= LayoutPeriodMs;
    }

    /// <summary>
    /// 「最大化⇄最小化」的状态判定（纯函数，便于自检）。
    /// 不能只看 IsZoomed：最大化窗口被还原后如果面积仍接近铺满、或窗口用了自绘最大化/无边框全屏，
    /// IsZoomed 都是 false，按旧逻辑会把“看起来最大化的窗口”直接最小化，用户看到的就是
    /// “从最大化直接变成最小化”。这里把“铺满工作区”的窗口也按最大化处理，优先还原。
    /// </summary>
    public static class WindowCycleMath
    {
        public enum CycleAction { Restore, Minimize }

        // 窗口覆盖工作区宽/高的比例达到该值且四边贴住工作区，视为“最大化样”（含阴影外扩容差）
        public const double CoverRatio = 0.96;

        public static bool CoversWorkArea(int winL, int winT, int winR, int winB,
            int workL, int workT, int workR, int workB)
        {
            int ww = workR - workL, wh = workB - workT;
            int w = winR - winL, h = winB - winT;
            if (ww <= 0 || wh <= 0 || w <= 0 || h <= 0) return false;
            int tolX = Math.Max(12, ww / 50);   // 2% 且至少 12px：容纳最大化窗口阴影外扩，半屏/四分之一屏不会被误判
            int tolY = Math.Max(12, wh / 50);
            bool left = winL <= workL + tolX;
            bool right = winR >= workR - tolX;
            bool top = winT <= workT + tolY;
            bool bottom = winB >= workB - tolY;
            return left && right && top && bottom && w >= ww * CoverRatio && h >= wh * CoverRatio;
        }

        /// <summary>
        /// 决策：最小化中的窗口 → 还原；最大化 / 铺满工作区 / 刚请求过最大化尚未落地 → 还原；其余 → 最小化。
        /// </summary>
        public static CycleAction Decide(bool isIconic, bool isZoomed, bool coversWorkArea, bool maximizedPending)
        {
            if (isIconic) return CycleAction.Restore;
            if (isZoomed || coversWorkArea || maximizedPending) return CycleAction.Restore;
            return CycleAction.Minimize;
        }

        /// <summary>把“非最大化却铺满工作区”的窗口还原成居中的窗口化矩形（工作区的 ratio 比例，最小 640×400，不超过工作区）。</summary>
        public static void CenteredWindowRect(int workL, int workT, int workR, int workB,
            out int x, out int y, out int w, out int h, double ratio = 0.72)
        {
            int ww = workR - workL, wh = workB - workT;
            if (ww <= 0 || wh <= 0)
            {
                x = workL; y = workT;
                w = Math.Max(1, ww); h = Math.Max(1, wh);
                return;
            }
            if (ratio < 0.2) ratio = 0.2; else if (ratio > 0.95) ratio = 0.95;
            w = (int)Math.Round(ww * ratio);
            h = (int)Math.Round(wh * ratio);
            if (w < 640) w = Math.Min(ww, 640);
            if (h < 400) h = Math.Min(wh, 400);
            if (w > ww) w = ww;
            if (h > wh) h = wh;
            x = workL + (ww - w) / 2;
            y = workT + (wh - h) / 2;
        }
    }

    public sealed class SystemWindowTarget : IWindowTarget
    {
        private const uint GA_ROOT = 2;
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;
        // 窗口放置策略（拖动移动 / 缩放共用）：
        // 跨进程 SetWindowPos 默认同步阻塞到目标窗口处理完（实测 WPF 一次约 13ms）；曾经改成 SWP_ASYNCWINDOWPOS
        // 后每帧无脑投递：手势 125Hz 快于目标处理速度时，消息会在目标窗口队列里越积越多 → 拖得越久延迟越大、
        // 目标来不及重绘 → 白块/黑块；之后改成「异步单帧在途 + 40ms 超时」仍会在目标窗口单帧处理超过 40ms 时
        // 不断补发，队列再次堆积（快速拖动边缘抖动、操作一阵后要好几秒才排空）。
        // 现在改为真正的背压：后台线程一次只发一帧「同步」SetWindowPos（返回即目标处理完），
        // 输入线程只覆盖最新目标，中间帧自然合并；发帧速率由目标窗口的消化速度决定，
        // 目标再慢也只会降帧、绝不会在它队列里排队。
        // 拖动移动早期在触控采样线程（WPF UI 线程）上直接同步 SetWindowPos：目标一慢就把 WM_INPUT
        // 报文全堵在 EdgePad 自己的消息队列里 → 快速拖动一会儿后延迟越来越大、停手后窗口还在滑行。
        // 现在移动与缩放走同一条放置队列，输入线程只写目标位置，同样不再阻塞。
        // 节流参数与「重内容窗口」识别见 WindowResizePacing。
        private const double ResizeSyncStuckMs = 800;     // 同步调用卡住且目标无响应 → 看门狗放弃该工作线程
        private const double ResizeIdleTimerMs = 300;     // 停止放置多久后恢复系统默认计时器精度
        private IntPtr _capturedHwnd;
        private int _capturedX;
        private int _capturedY;
        // 当前目标是否为异步合成类窗口（Chrome/Edge/Electron/WebView2），按窗口缓存
        private IntPtr _heavyCheckedHwnd;
        private bool _heavyCheckedResult;

        // 放置专用后台线程：输入线程只更新最新目标矩形/位置，后台线程同步逐帧应用。
        private readonly object _placeGate = new object();
        private Thread _placeThread;
        private Thread _placeWatchdog;
        private bool _placePending;
        private IntPtr _placeHwnd;
        private int _placeX, _placeY, _placeW, _placeH;
        private bool _placeMoveOnly;
        private bool _placeRestoreZoomed;
        private long _placePostedTs;
        private long _placeLastActivityTs;
        private bool _placeTimerRaised;
        private long _placePostedSeq;
        private long _placeDoneSeq;
        // 当前正在同步调用（ShowWindow/SetWindowPos）的工作线程与起始时间，供看门狗识别目标窗口无响应导致的卡死
        private Thread _syncThread;
        private IntPtr _syncHwnd;
        private long _syncStartTs;
        // 「最大化⇄最小化」状态记忆：连击防抖 + 刚请求过最大化但状态尚未落地时的意图判定
        private readonly object _cycleGate = new object();
        private IntPtr _lastCycleHwnd;
        private long _lastCycleTs;
        private IntPtr _maxCmdHwnd;
        private long _maxCmdTs;
        private const double CycleRepeatGuardMs = 500;
        private const double MaximizePendingMs = 1500;

        /// <summary>
        /// EdgePad 自己的窗口（同进程）被拖动/缩放时的同步放置入口，由界面线程注册（见 MainWindow.PlaceOwnWindow）。
        /// WPF 的窗口位置切换（WM_WINDOWPOSCHANGING/CHANGED 里禁用-启用渲染目标的握手）发生在界面线程，
        /// 从后台放置线程跨线程挪自己的窗口会和它竞态，偶发整窗叠影/残影；自己的窗口改在界面线程直接 SetWindowPos。
        /// 返回 true 表示已接管；未注册（null）或返回 false 时仍走后台放置队列。
        /// </summary>
        public static Func<IntPtr, int, int, int, int, bool, bool, bool> OwnWindowPlace;

        /// <summary>窗口是否属于当前进程（EdgePad 自己创建的窗口）。</summary>
        public static bool IsOwnProcessWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            uint pid;
            if (Native.GetWindowThreadProcessId(hwnd, out pid) == 0) return false;
            return pid == (uint)Environment.ProcessId;
        }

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
            bool restore = false;
            if (Native.IsZoomed(hwnd))
            {
                // 真正产生拖动位移后才还原最大化窗口，避免捏合期间微抖动误还原
                if (hwnd == _capturedHwnd && Math.Abs(x - _capturedX) < 6 && Math.Abs(y - _capturedY) < 6)
                    return;
                restore = true;
            }
            // 不在触控采样线程（UI 线程）上同步 SetWindowPos / ShowWindow：
            // 目标窗口一慢就会把后续 WM_INPUT 报文全堵在消息队列里（拖一会儿后延迟越积越大、停手还在滑行）。
            // 这里只登记最新目标位置，由后台放置线程合并中间帧后同步逐帧应用（还原最大化也在后台完成）。
            EnqueuePlacement(hwnd, x, y, 0, 0, moveOnly: true, restoreZoomed: restore);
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
            // 最大化用异步投递：同步 ShowWindow 是跨进程调用，目标无响应时会把界面线程（连带低级鼠标钩子）一起卡住
            if (zone == SnapZone.Maximize) { Native.ShowWindowAsync(hwnd, 3); return; }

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

            // 走统一放置队列并等待落地（最多 150ms）：既保证随后的“指针落到吸附后窗口里”读到新矩形，
            // 又不会在目标窗口无响应时无限阻塞界面线程。
            EnqueuePlacement(hwnd, x, y, cx, cy, moveOnly: false, restoreZoomed: false);
            FlushPlacement(hwnd);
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

            long now = Stopwatch.GetTimestamp();
            bool iconic = Native.IsIconic(hwnd);
            bool zoomed = Native.IsZoomed(hwnd);

            // 非最大化但外框铺满工作区（自绘最大化 / 无边框全屏 / 还原后仍近乎满屏）
            bool covers = false;
            Native.RECT wr, wa;
            if (!iconic && !zoomed
                && Native.GetWindowRect(hwnd, out wr) && WorkArea(hwnd, out wa))
            {
                covers = WindowCycleMath.CoversWorkArea(wr.Left, wr.Top, wr.Right, wr.Bottom,
                    wa.Left, wa.Top, wa.Right, wa.Bottom);
            }

            bool maxPending;
            double sinceLast = double.MaxValue;
            lock (_cycleGate)
            {
                if (_lastCycleHwnd == hwnd && _lastCycleTs != 0)
                    sinceLast = ElapsedMs(_lastCycleTs, now);
                maxPending = _maxCmdHwnd == hwnd && _maxCmdTs != 0
                    && ElapsedMs(_maxCmdTs, now) < MaximizePendingMs;
            }

            // 同一窗口极短时间内连续触发：异步切换还没落地时再按旧状态切一次会把“还原”误判成“最小化”
            if (sinceLast < CycleRepeatGuardMs)
            {
                Log.Write("最大化切换 窗口=" + TitleOf(hwnd) + " 忽略连击（间隔 "
                    + sinceLast.ToString("0") + "ms）");
                return true;
            }

            var act = WindowCycleMath.Decide(iconic, zoomed, covers, maxPending && !zoomed);
            string stateText = iconic ? "最小化中" : zoomed ? "最大化" : covers ? "铺满工作区(非最大化)" : "窗口化";
            lock (_cycleGate)
            {
                _lastCycleHwnd = hwnd;
                _lastCycleTs = now;
                if (act == WindowCycleMath.CycleAction.Restore) { _maxCmdHwnd = IntPtr.Zero; _maxCmdTs = 0; }
            }

            // 跨进程调用必须用 ShowWindowAsync：同步 ShowWindow 会阻塞在手势线程里，
            // 且目标窗口的缩小动画/状态切换可能没走完，之后从任务视图/任务栏恢复时会出现
            // “先显示成任务栏小缩略图再放大”的突兀过渡。异步投递让目标窗口按原生路径完成最小化。
            if (act == WindowCycleMath.CycleAction.Restore)
            {
                bool ok = Native.ShowWindowAsync(hwnd, 9);    // SW_RESTORE
                Log.Write("最大化切换 窗口=" + TitleOf(hwnd) + " 状态=" + stateText
                    + (maxPending && !zoomed && !covers && !iconic ? "·刚请求最大化" : "") + " -> 还原");
                // 自绘最大化 / 满屏窗口不是真正的 WS_MAXIMIZE，SW_RESTORE 不会改变尺寸：稍后检查并缩回窗口化
                if (!iconic && !zoomed && covers) ScheduleFakeMaxRestore(hwnd);
                return ok;
            }

            bool mok = Native.ShowWindowAsync(hwnd, 6);       // SW_MINIMIZE
            Log.Write("最大化切换 窗口=" + TitleOf(hwnd) + " 状态=" + stateText + " -> 最小化");
            return mok;
        }

        /// <summary>
        /// 对“非最大化却铺满工作区”的窗口：SW_RESTORE 后稍等检查，若仍铺满就把外框缩回居中的窗口化矩形，
        /// 避免看起来像最大化的窗口还原后毫无变化、再次触发却被判成最小化。
        /// </summary>
        private void ScheduleFakeMaxRestore(IntPtr hwnd)
        {
            try
            {
                var t = new Thread(() =>
                {
                    Thread.Sleep(220);
                    try
                    {
                        if (!Native.IsWindow(hwnd) || Native.IsIconic(hwnd) || Native.IsZoomed(hwnd)) return;
                        Native.RECT r, w;
                        if (!Native.GetWindowRect(hwnd, out r) || !WorkArea(hwnd, out w)) return;
                        if (!WindowCycleMath.CoversWorkArea(r.Left, r.Top, r.Right, r.Bottom,
                                w.Left, w.Top, w.Right, w.Bottom)) return;
                        int x, y, width, height;
                        WindowCycleMath.CenteredWindowRect(w.Left, w.Top, w.Right, w.Bottom, out x, out y, out width, out height);
                        Log.Write("最大化切换 窗口=" + TitleOf(hwnd) + " 非最大化满屏 → 缩回窗口化 ("
                            + width + "×" + height + " @" + x + "," + y + ")");
                        EnqueuePlacement(hwnd, x, y, width, height, moveOnly: false, restoreZoomed: false);
                    }
                    catch { }
                }) { IsBackground = true, Name = "EdgePad.FakeMaxRestore" };
                t.Start();
            }
            catch { }
        }

        public bool MaximizeWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            long now = Stopwatch.GetTimestamp();
            lock (_cycleGate)
            {
                _maxCmdHwnd = hwnd;
                _maxCmdTs = now;
                // 刚点了最大化/刚弹出菜单时，之前的连击计时作废
                if (_lastCycleHwnd == hwnd) _lastCycleTs = 0;
            }
            return Native.ShowWindowAsync(hwnd, 3);                               // SW_MAXIMIZE
        }

        public bool IsMaximized(IntPtr hwnd)
        {
            return hwnd != IntPtr.Zero && Native.IsZoomed(hwnd);
        }

        public void Restore(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || Native.IsHungAppWindow(hwnd)) return;
            Native.ShowWindow(hwnd, 9);
        }

        private volatile bool _placeShutdown;

        /// <summary>退出应用时停止后台放置与看门狗线程，并恢复系统计时器精度。</summary>
        public void Shutdown()
        {
            lock (_placeGate)
            {
                _placeShutdown = true;
                _placePending = false;
                if (_placeTimerRaised)
                {
                    try { Native.TimeEndPeriod(1); } catch { }
                    _placeTimerRaised = false;
                }
                Monitor.PulseAll(_placeGate);
            }
        }

        public void SetWindowRect(IntPtr hwnd, int x, int y, int width, int height)
        {
            if (hwnd == IntPtr.Zero) return;
            EnqueuePlacement(hwnd, x, y, width, height, moveOnly: false, restoreZoomed: false);
        }

        /// <summary>
        /// 登记一个待应用的目标（移动或缩放）。只保留最新一份；后台线程合并中间帧后同步逐帧应用。
        /// 输入线程（触控采样 / UI 线程）只做一次加锁赋值，绝不等待目标窗口。
        /// </summary>
        private void EnqueuePlacement(IntPtr hwnd, int x, int y, int w, int h, bool moveOnly, bool restoreZoomed)
        {
            // 自己的窗口（例如本设置主窗口）：交给界面线程直接落地，避免后台线程跨线程挪 WPF 窗口造成整窗叠影
            var own = OwnWindowPlace;
            if (own != null && IsOwnProcessWindow(hwnd)
                && own(hwnd, x, y, w, h, moveOnly, restoreZoomed))
                return;

            lock (_placeGate)
            {
                _placeHwnd = hwnd;
                _placeX = x; _placeY = y; _placeW = w; _placeH = h;
                _placeMoveOnly = moveOnly;
                _placeRestoreZoomed = restoreZoomed;
                _placePending = true;
                _placePostedSeq++;
                _placePostedTs = Stopwatch.GetTimestamp();
                _placeLastActivityTs = _placePostedTs;
                if (!_placeTimerRaised)
                {
                    // 停止放置一小段时间后会自动恢复系统默认计时器精度
                    try { Native.TimeBeginPeriod(1); _placeTimerRaised = true; } catch { }
                }
                if (_placeThread == null)
                {
                    _placeThread = new Thread(PlacementLoop) { IsBackground = true, Name = "EdgePad.WindowPlace", Priority = ThreadPriority.Normal };
                    _placeThread.Start();
                }
                if (_placeWatchdog == null)
                {
                    _placeWatchdog = new Thread(PlacementWatchdogLoop) { IsBackground = true, Name = "EdgePad.WindowPlaceWatch" };
                    _placeWatchdog.Start();
                }
                Monitor.Pulse(_placeGate);
            }
        }

        /// <summary>
        /// 等待此前登记的目标（移动/缩放）全部应用完成。拖动结束判定吸附、切换缩放基准前调用，
        /// 保证读到的是最终窗口矩形；超时直接返回，不长时间阻塞界面。
        /// </summary>
        public void FlushPlacement(IntPtr hwnd) { FlushPlacement(hwnd, 150); }

        public void FlushPlacement(IntPtr hwnd, int timeoutMs)
        {
            long seq;
            lock (_placeGate)
            {
                if (hwnd != IntPtr.Zero && _placeHwnd != hwnd) return;
                seq = _placePostedSeq;
            }
            if (seq == 0) return;
            var sw = Stopwatch.StartNew();
            while (Volatile.Read(ref _placeDoneSeq) < seq && sw.ElapsedMilliseconds < timeoutMs)
                Thread.Sleep(1);
        }

        private static double ElapsedMs(long fromTs, long toTs)
        {
            return (toTs - fromTs) * 1000.0 / Stopwatch.Frequency;
        }

        private static long MsToTicks(double ms)
        {
            return (long)Math.Round(ms * Stopwatch.Frequency / 1000.0);
        }

        private bool IsCurrentPlacementWorker(Thread self)
        {
            lock (_placeGate) { return ReferenceEquals(_placeThread, self); }
        }

        private static string ClassNameOf(IntPtr h)
        {
            var sb = new StringBuilder(128);
            Native.GetClassNameW(h, sb, sb.Capacity);
            return sb.ToString();
        }

        /// <summary>
        /// 当前目标是否是 Chromium/Electron/WebView2 这类异步合成内容宿主（顶层类或子窗口类命中），
        /// 结果按窗口缓存，仅在切换目标窗口时重新判定一次。
        /// </summary>
        private bool IsHeavyContentWindow(IntPtr hwnd)
        {
            if (hwnd == _heavyCheckedHwnd) return _heavyCheckedResult;
            bool heavy = false;
            try
            {
                if (WindowResizePacing.IsHeavyFrameworkClass(ClassNameOf(hwnd))) heavy = true;
                else
                {
                    int seen = 0;
                    Native.EnumChildWindows(hwnd, (child, lp) =>
                    {
                        seen++;
                        if (WindowResizePacing.IsHeavyFrameworkClass(ClassNameOf(child))) { heavy = true; return false; }
                        return seen < 200;
                    }, IntPtr.Zero);
                }
            }
            catch { }
            _heavyCheckedHwnd = hwnd;
            _heavyCheckedResult = heavy;
            return heavy;
        }

        private void PlacementLoop()
        {
            Thread self = Thread.CurrentThread;
            IntPtr lastHwnd = IntPtr.Zero;
            int lastX = 0, lastY = 0, lastW = 0, lastH = 0;
            bool lastMoveOnly = false;
            long lastSendTs = 0, lastReturnTs = 0, refusedTs = 0;
            double emaApplyMs = 0;

            bool hasDesired = false;
            IntPtr dHwnd = IntPtr.Zero;
            int dx = 0, dy = 0, dw = 0, dh = 0;
            bool dMoveOnly = false, dRestore = false;
            long dPostedTs = 0, dSeq = 0;

            while (true)
            {
                // 退出或被看门狗放弃（卡在无响应的目标窗口上）后，旧线程返回时自行退出
                if (_placeShutdown || !IsCurrentPlacementWorker(self)) return;

                // 1) 取最新目标：输入线程 125Hz 写入，这里只拿最新一帧，中间帧被覆盖合并
                lock (_placeGate)
                {
                    if (_placeShutdown) return;
                    if (_placePending)
                    {
                        dHwnd = _placeHwnd;
                        dx = _placeX; dy = _placeY; dw = _placeW; dh = _placeH;
                        dMoveOnly = _placeMoveOnly;
                        dRestore = _placeRestoreZoomed;
                        dPostedTs = _placePostedTs;
                        dSeq = _placePostedSeq;
                        _placePending = false;
                        hasDesired = true;
                    }
                    else if (!hasDesired)
                    {
                        if (_placeTimerRaised)
                        {
                            if (ElapsedMs(_placeLastActivityTs, Stopwatch.GetTimestamp()) >= ResizeIdleTimerMs)
                            {
                                try { Native.TimeEndPeriod(1); } catch { }
                                _placeTimerRaised = false;
                            }
                            else
                            {
                                Monitor.Wait(_placeGate, 20);
                                continue;
                            }
                        }
                        // 计时器精度已恢复且无待处理目标：深度休眠直到下次 EnqueuePlacement / Shutdown 唤醒
                        Monitor.Wait(_placeGate);
                        continue;
                    }
                }
                if (!hasDesired) continue;
                if (dHwnd == IntPtr.Zero)
                {
                    hasDesired = false;
                    Volatile.Write(ref _placeDoneSeq, dSeq);
                    continue;
                }

                // 2) 与上一次发出的目标相同：不重复发
                if (dHwnd == lastHwnd && dMoveOnly == lastMoveOnly
                    && dx == lastX && dy == lastY
                    && (dMoveOnly || (dw == lastW && dh == lastH)))
                {
                    hasDesired = false;
                    Volatile.Write(ref _placeDoneSeq, dSeq);
                    continue;
                }

                // 3) 节流 + 重绘空隙（等待期间若有新目标会立刻醒来取最新；未采纳时退避）
                //    缩放：重内容窗口按约 30fps 且跨度越大越放宽；移动：同步调用本身已是天然背压，
                //    只留很小的最小间隔，重内容窗口略放宽（约 60fps 内），避免拖重窗口时把对方压卡。
                bool heavy = IsHeavyContentWindow(dHwnd);
                int jump = 0;
                if (lastSendTs != 0 && lastHwnd == dHwnd)
                {
                    jump = dMoveOnly
                        ? Math.Abs(dx - lastX) + Math.Abs(dy - lastY)
                        : Math.Abs(dx - lastX) + Math.Abs(dy - lastY) + Math.Abs(dw - lastW) + Math.Abs(dh - lastH);
                }
                long now = Stopwatch.GetTimestamp();
                long earliest = 0;
                if (lastSendTs != 0)
                {
                    double period = dMoveOnly
                        ? WindowResizePacing.MovePeriodMs(heavy, emaApplyMs, jump)
                        : WindowResizePacing.PeriodMs(heavy, emaApplyMs, jump);
                    earliest = Math.Max(earliest, lastSendTs + MsToTicks(period));
                }
                if (lastReturnTs != 0) earliest = Math.Max(earliest, lastReturnTs + MsToTicks(WindowResizePacing.PaintGapMs));
                if (refusedTs != 0) earliest = Math.Max(earliest, refusedTs + MsToTicks(WindowResizePacing.RefusedBackoffMs));
                if (now < earliest)
                {
                    lock (_placeGate)
                    {
                        if (!_placePending)
                        {
                            int wait = (int)Math.Ceiling(ElapsedMs(now, earliest));
                            Monitor.Wait(_placeGate, Math.Max(1, Math.Min(wait, 10)));
                        }
                    }
                    continue;
                }

                // 4) 目标窗口无响应：放弃本帧目标，避免持续空转、阻塞 FlushPlacement 及一直占用 1ms 系统时钟精度
                if (Native.IsHungAppWindow(dHwnd))
                {
                    hasDesired = false;
                    Volatile.Write(ref _placeDoneSeq, dSeq);
                    continue;
                }

                // 5) 窗口已等于目标或已不存在：不无谓触发目标重排
                Native.RECT cur;
                if (!Native.GetWindowRect(dHwnd, out cur))
                {
                    hasDesired = false;
                    Volatile.Write(ref _placeDoneSeq, dSeq);
                    continue;
                }
                int cw = cur.Right - cur.Left, ch = cur.Bottom - cur.Top;
                bool already = dMoveOnly
                    ? (cur.Left == dx && cur.Top == dy)
                    : (cur.Left == dx && cur.Top == dy && cw == dw && ch == dh);
                if (already)
                {
                    hasDesired = false;
                    lastHwnd = dHwnd; lastX = dx; lastY = dy; lastW = dw; lastH = dh; lastMoveOnly = dMoveOnly;
                    Volatile.Write(ref _placeDoneSeq, dSeq);
                    continue;
                }

                // 6) 同步 SetWindowPos：返回时目标窗口已处理完这一帧，形成天然背压——
                // 目标快则跟到 100Hz，目标慢就自动降帧，绝不堆积；触控采样线程完全不受阻塞。
                // 最大化窗口的还原也在这里（后台线程）做，和定位一起计入同步耗时。
                long callStart = Stopwatch.GetTimestamp();
                lock (_placeGate)
                {
                    _syncThread = self;
                    _syncHwnd = dHwnd;
                    Volatile.Write(ref _syncStartTs, callStart);
                }
                if (dRestore) Native.ShowWindow(dHwnd, 9);   // SW_RESTORE
                uint flags = dMoveOnly
                    ? (SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE)
                    : (SWP_NOZORDER | SWP_NOACTIVATE);
                Native.SetWindowPos(dHwnd, IntPtr.Zero, dx, dy, dMoveOnly ? 0 : dw, dMoveOnly ? 0 : dh, flags);
                long callEnd = Stopwatch.GetTimestamp();
                lock (_placeGate)
                {
                    if (ReferenceEquals(_syncThread, self))
                    {
                        _syncThread = null;
                        Volatile.Write(ref _syncStartTs, 0L);
                    }
                }
                ResizeTelemetry.Record(dPostedTs, callStart, callEnd, heavy, dMoveOnly);
                if (!IsCurrentPlacementWorker(self)) return;
                double applyMs = ElapsedMs(callStart, callEnd);
                if (applyMs < 0) applyMs = 0;
                if (applyMs > 200) applyMs = 200;
                emaApplyMs = emaApplyMs <= 0 ? applyMs : emaApplyMs * 0.75 + applyMs * 0.25;

                // 调用返回后窗口位置/尺寸一点没变 → 目标未采纳（通常被最小/最大尺寸约束），退避后再试
                Native.RECT after;
                bool applied = false;
                if (Native.GetWindowRect(dHwnd, out after))
                {
                    applied = dMoveOnly
                        ? (after.Left != cur.Left || after.Top != cur.Top)
                        : (after.Left != cur.Left || after.Top != cur.Top
                            || (after.Right - after.Left) != cw || (after.Bottom - after.Top) != ch);
                }
                refusedTs = applied ? 0 : callEnd;

                lastHwnd = dHwnd; lastX = dx; lastY = dy; lastW = dw; lastH = dh; lastMoveOnly = dMoveOnly;
                lastSendTs = callStart;
                lastReturnTs = callEnd;
                hasDesired = false;
                Volatile.Write(ref _placeDoneSeq, dSeq);
            }
        }

        /// <summary>
        /// 看门狗：同步调用对无响应窗口会一直阻塞，若超过阈值且目标确实无响应，
        /// 就放弃卡住的工作线程、换一个新线程继续服务后续拖动/缩放，避免其它窗口也无法操作。
        /// </summary>
        private void PlacementWatchdogLoop()
        {
            while (!_placeShutdown)
            {
                Thread.Sleep(400);
                if (_placeShutdown) return;
                long ts = Volatile.Read(ref _syncStartTs);
                if (ts == 0) continue;
                if (ElapsedMs(ts, Stopwatch.GetTimestamp()) < ResizeSyncStuckMs) continue;
                IntPtr h;
                lock (_placeGate) { h = _syncHwnd; }
                if (h == IntPtr.Zero || !Native.IsHungAppWindow(h)) continue;
                lock (_placeGate)
                {
                    if (_placeShutdown || Volatile.Read(ref _syncStartTs) != ts) continue;
                    _syncThread = null;
                    Volatile.Write(ref _syncStartTs, 0L);
                    // 推进完成序号，避免 FlushPlacement 卡在已被放弃的旧任务上
                    long posted = _placePostedSeq;
                    if (Volatile.Read(ref _placeDoneSeq) < posted) Volatile.Write(ref _placeDoneSeq, posted);
                    var t = new Thread(PlacementLoop) { IsBackground = true, Name = "EdgePad.WindowPlace", Priority = ThreadPriority.Normal };
                    _placeThread = t;
                    t.Start();
                }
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
            // 拖拽时每帧发一次绝对移动：允许注入队列把尚未发出的旧位置合并成最新位置，避免越拖越滞后
            Injector.Post(arr, coalesceKey: "abs-move");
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
