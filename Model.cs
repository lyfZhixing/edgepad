using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace EdgePad
{
    public sealed class ActionSpec
    {
        public string Kind { get; set; } = "none";
        public string Value { get; set; } = "";
        public string Display { get; set; } = "未设置";
        public bool Enabled { get; set; } = true;

        public ActionSpec Clone()
        {
            return new ActionSpec { Kind = Kind, Value = Value, Display = Display, Enabled = Enabled };
        }
    }

    public sealed class BindingDef
    {
        public string Key;
        public string Edge;
        public string Dir;
        public string EdgeName;
        public string DirName;
        public string Group;   // swipe = 边缘滑动 / tap = 边缘与角落点击 / pad = 全板
    }

    public static class BindingDefs
    {
        public static readonly BindingDef[] All = new BindingDef[]
        {
            // 边缘滑动
            new BindingDef { Key = "L.up",    Edge = "L", Dir = "up",    EdgeName = "左边缘", DirName = "上滑", Group = "swipe" },
            new BindingDef { Key = "L.down",  Edge = "L", Dir = "down",  EdgeName = "左边缘", DirName = "下滑", Group = "swipe" },
            new BindingDef { Key = "R.up",    Edge = "R", Dir = "up",    EdgeName = "右边缘", DirName = "上滑", Group = "swipe" },
            new BindingDef { Key = "R.down",  Edge = "R", Dir = "down",  EdgeName = "右边缘", DirName = "下滑", Group = "swipe" },
            new BindingDef { Key = "T.left",  Edge = "T", Dir = "left",  EdgeName = "顶边缘", DirName = "左滑", Group = "swipe" },
            new BindingDef { Key = "T.right", Edge = "T", Dir = "right", EdgeName = "顶边缘", DirName = "右滑", Group = "swipe" },
            new BindingDef { Key = "B.left",  Edge = "B", Dir = "left",  EdgeName = "底边缘", DirName = "左滑", Group = "swipe" },
            new BindingDef { Key = "B.right", Edge = "B", Dir = "right", EdgeName = "底边缘", DirName = "右滑", Group = "swipe" },

            // 四条边缘的双击
            new BindingDef { Key = "L.tap2",  Edge = "L", Dir = "tap2",  EdgeName = "左边缘", DirName = "双击", Group = "tap" },
            new BindingDef { Key = "R.tap2",  Edge = "R", Dir = "tap2",  EdgeName = "右边缘", DirName = "双击", Group = "tap" },
            new BindingDef { Key = "T.tap2",  Edge = "T", Dir = "tap2",  EdgeName = "顶边缘", DirName = "双击", Group = "tap" },
            new BindingDef { Key = "B.tap2",  Edge = "B", Dir = "tap2",  EdgeName = "底边缘", DirName = "双击", Group = "tap" },

            // 四个角落：单独的触发区，支持双击 / 三击
            new BindingDef { Key = "TL.tap2", Edge = "TL", Dir = "tap2", EdgeName = "左上角", DirName = "双击", Group = "tap" },
            new BindingDef { Key = "TL.tap3", Edge = "TL", Dir = "tap3", EdgeName = "左上角", DirName = "三击", Group = "tap" },
            new BindingDef { Key = "TR.tap2", Edge = "TR", Dir = "tap2", EdgeName = "右上角", DirName = "双击", Group = "tap" },
            new BindingDef { Key = "TR.tap3", Edge = "TR", Dir = "tap3", EdgeName = "右上角", DirName = "三击", Group = "tap" },
            new BindingDef { Key = "BL.tap2", Edge = "BL", Dir = "tap2", EdgeName = "左下角", DirName = "双击", Group = "tap" },
            new BindingDef { Key = "BL.tap3", Edge = "BL", Dir = "tap3", EdgeName = "左下角", DirName = "三击", Group = "tap" },
            new BindingDef { Key = "BR.tap2", Edge = "BR", Dir = "tap2", EdgeName = "右下角", DirName = "双击", Group = "tap" },
            new BindingDef { Key = "BR.tap3", Edge = "BR", Dir = "tap3", EdgeName = "右下角", DirName = "三击", Group = "tap" },

            // 全板
            // 全板：三指固定手势（v1.1.0 原版，原样保留）+ 五指
            new BindingDef { Key = "PAD.drag3",     Edge = "PAD", Dir = "drag3",     EdgeName = "全板", DirName = "三指拖动",     Group = "pad" },
            new BindingDef { Key = "PAD.pinchin3",  Edge = "PAD", Dir = "pinchin3",  EdgeName = "全板", DirName = "三指向内捏合", Group = "pad" },
            new BindingDef { Key = "PAD.pinchout3", Edge = "PAD", Dir = "pinchout3", EdgeName = "全板", DirName = "三指向外捏合", Group = "pad" },
            new BindingDef { Key = "PAD.drag",      Edge = "PAD", Dir = "drag",      EdgeName = "全板", DirName = "五指拖动", Group = "pad" },
            new BindingDef { Key = "PAD.pinchin",   Edge = "PAD", Dir = "pinchin",   EdgeName = "全板", DirName = "五指向内捏合", Group = "pad" },
            new BindingDef { Key = "PAD.pinchout",  Edge = "PAD", Dir = "pinchout",  EdgeName = "全板", DirName = "五指向外捏合", Group = "pad" },
            new BindingDef { Key = "PAD.l",      Edge = "PAD", Dir = "l",      EdgeName = "双指", DirName = "画 L",   Group = "pad" },
            new BindingDef { Key = "PAD.x",      Edge = "PAD", Dir = "x",      EdgeName = "双指", DirName = "画 X",   Group = "pad" },
            new BindingDef { Key = "PAD.circle", Edge = "PAD", Dir = "circle", EdgeName = "双指", DirName = "画圈",  Group = "pad" },
            new BindingDef { Key = "PAD.z",      Edge = "PAD", Dir = "z",      EdgeName = "双指", DirName = "画 Z",   Group = "pad" },
            new BindingDef { Key = "PAD.s",      Edge = "PAD", Dir = "s",      EdgeName = "双指", DirName = "画 S",   Group = "pad" },
            // 三指轨迹：新增门类，与「三指手势」各用各的槽位（拖动让位规则见 Engine.HandleThree）
            new BindingDef { Key = "PAD.l3",      Edge = "PAD", Dir = "l3",      EdgeName = "三指", DirName = "画 L",   Group = "pad" },
            new BindingDef { Key = "PAD.x3",      Edge = "PAD", Dir = "x3",      EdgeName = "三指", DirName = "画 X",   Group = "pad" },
            new BindingDef { Key = "PAD.circle3", Edge = "PAD", Dir = "circle3", EdgeName = "三指", DirName = "画圈",  Group = "pad" },
            new BindingDef { Key = "PAD.z3",      Edge = "PAD", Dir = "z3",      EdgeName = "三指", DirName = "画 Z",   Group = "pad" },
            new BindingDef { Key = "PAD.s3",      Edge = "PAD", Dir = "s3",      EdgeName = "三指", DirName = "画 S",   Group = "pad" },
        };

        public static BindingDef Find(string key)
        {
            foreach (var d in All) if (d.Key == key) return d;
            return null;
        }

        /// <summary>三指槽位（固定手势 + 轨迹 + 自录三指模板）。系统三指手势仍会抢事件，设置这些动作时同样要提醒用户先关掉系统手势。</summary>
        public static bool IsThreeFinger(string key)
        {
            if (key == "PAD.drag3" || key == "PAD.pinchin3" || key == "PAD.pinchout3"
                || key == "PAD.l3" || key == "PAD.x3" || key == "PAD.circle3"
                || key == "PAD.z3" || key == "PAD.s3") return true;
            // 自录模板的三指绑定键（stroke3.*）同样走三指冲突提醒与确认流程
            return key != null && key.StartsWith("stroke3.", StringComparison.Ordinal);
        }
    }

    public static class Actions
    {
        public sealed class Preset
        {
            public string Id;
            public string Name;
            public string Kind = "keys";
            public string Value;
        }

        public static readonly Preset[] Presets = new Preset[]
        {
            new Preset { Id = "vol.up",     Name = "音量 +",          Value = "VolumeUp" },
            new Preset { Id = "vol.down",   Name = "音量 −",          Value = "VolumeDown" },
            new Preset { Id = "vol.mute",   Name = "静音",            Value = "VolumeMute" },
            new Preset { Id = "bright.up",   Name = "亮度 +",          Kind = "brightness", Value = "up" },
            new Preset { Id = "bright.down", Name = "亮度 −",          Kind = "brightness", Value = "down" },
            new Preset { Id = "media.prev", Name = "上一首",          Value = "MediaPrev" },
            new Preset { Id = "media.next", Name = "下一首",          Value = "MediaNext" },
            new Preset { Id = "media.play", Name = "播放 / 暂停",     Value = "MediaPlayPause" },
            new Preset { Id = "video.mode", Name = "视频模式（开/关）", Kind = "videomode", Value = "toggle" },
            new Preset { Id = "numpad.mode", Name = "数字小键盘（开/关）", Kind = "numpad", Value = "toggle" },
            new Preset { Id = "abstouch.mode", Name = "全屏触控·实验（开/关）", Kind = "abstouch", Value = "toggle" },
            new Preset { Id = "abstouch.target", Name = "全屏触控：切换全屏/活动窗口", Kind = "abstouch", Value = "target" },
            new Preset { Id = "tab.prev",   Name = "上一个标签",      Value = "Ctrl+Shift+Tab" },
            new Preset { Id = "tab.next",   Name = "下一个标签",      Value = "Ctrl+Tab" },
            new Preset { Id = "nav.back",   Name = "后退",            Value = "Alt+Left" },
            new Preset { Id = "nav.fwd",    Name = "前进",            Value = "Alt+Right" },

            // 鼠标按键：EdgePad 原来只有左键（拖动用），中键/右键/侧键是这次补上的。
            // 中键不单独设预设——沿用上游的 middleclick（圆盘编辑器也认它），避免下拉列表出现两条「中键」。
            new Preset { Id = "mouse.right",   Name = "鼠标右键",            Kind = "mouse", Value = "right" },
            new Preset { Id = "mouse.left",    Name = "鼠标左键单击",        Kind = "mouse", Value = "left" },
            new Preset { Id = "mouse.leftdouble", Name = "鼠标左键双击",      Kind = "mouse", Value = "leftdouble" },
            new Preset { Id = "mouse.lefthold", Name = "按住/松开鼠标左键（切换）", Kind = "mouse", Value = "lefthold" },
            new Preset { Id = "mouse.back",    Name = "鼠标后退键（侧键 1）", Kind = "mouse", Value = "back" },
            new Preset { Id = "mouse.forward", Name = "鼠标前进键（侧键 2）", Kind = "mouse", Value = "forward" },
            new Preset { Id = "wheel.left",    Name = "横向滚动 左",         Kind = "scroll", Value = "left" },
            new Preset { Id = "wheel.right",   Name = "横向滚动 右",         Kind = "scroll", Value = "right" },
            new Preset { Id = "windowdrag", Name = "拖动窗口",        Kind = "windowdrag", Value = "" },
            new Preset { Id = "mousedrag",  Name = "模拟左键拖拽",     Kind = "mousedrag", Value = "" },
            new Preset { Id = "middledrag", Name = "模拟中键拖拽",     Kind = "middledrag", Value = "" },
            new Preset { Id = "middleclick", Name = "模拟鼠标中键点击", Kind = "middleclick", Value = "" },
            new Preset { Id = "wincycle",   Name = "最大化⇄最小化",    Kind = "windowcycle", Value = "" },
            new Preset { Id = "winmaxwin",  Name = "最大化（当前窗口）", Kind = "windowmax", Value = "" },
            new Preset { Id = "scroll.up",   Name = "向上滚动",        Kind = "scroll", Value = "up" },
            new Preset { Id = "scroll.down", Name = "向下滚动",        Kind = "scroll", Value = "down" },
            new Preset { Id = "sys.lock",    Name = "锁屏",           Kind = "syslock", Value = "" },
            new Preset { Id = "sys.closewin", Name = "关闭当前窗口",   Value = "Alt+F4" },
            new Preset { Id = "win.max",    Name = "窗口最大化",      Value = "Win+Up" },
            new Preset { Id = "win.min",    Name = "窗口最小化",      Value = "Win+Down" },
            new Preset { Id = "win.left",   Name = "窗口贴左半屏",    Value = "Win+Left" },
            new Preset { Id = "win.right",  Name = "窗口贴右半屏",    Value = "Win+Right" },
            new Preset { Id = "taskview",   Name = "任务视图",        Value = "Win+Tab" },
            new Preset { Id = "desktop",    Name = "显示桌面",        Value = "Win+D" },
            new Preset { Id = "shot",       Name = "截图（框选）",     Value = "Win+Shift+S" },
            new Preset { Id = "shot.win",   Name = "窗口截图（Alt+PrtSc）",  Value = "Alt+PrintScreen" },
            new Preset { Id = "shot.full",  Name = "全屏截图（Ctrl+PrtSc）", Value = "Ctrl+PrintScreen" },
            new Preset { Id = "shot.prt",   Name = "全屏截图（PrtSc）",      Value = "PrintScreen" },
            new Preset { Id = "enter",      Name = "回车",            Value = "Enter" },
            new Preset { Id = "esc",        Name = "Esc",             Value = "Esc" },
        };

        public static Preset Find(string id)
        {
            foreach (var p in Presets) if (p.Id == id) return p;
            return null;
        }

        public static ActionSpec FromPreset(string id)
        {
            var p = Find(id);
            if (p == null) return new ActionSpec();
            return new ActionSpec { Kind = p.Kind, Value = p.Value, Display = p.Name };
        }

        public static ActionSpec None()
        {
            return new ActionSpec { Kind = "none", Value = "", Display = "未设置" };
        }
    }

    public sealed class PalmZoneRect
    {
        public string Name { get; set; } = "防误触区";
        public double X0 { get; set; } = 0.0;
        public double Y0 { get; set; } = 0.0;
        public double X1 { get; set; } = 0.24;
        public double Y1 { get; set; } = 0.30;
        public bool Enabled { get; set; } = true;

        public PalmZoneRect Clone()
        {
            return new PalmZoneRect { Name = Name, X0 = X0, Y0 = Y0, X1 = X1, Y1 = Y1, Enabled = Enabled };
        }

        public bool Contains(double nx, double ny)
        {
            return Enabled && nx >= X0 && nx <= X1 && ny >= Y0 && ny <= Y1;
        }

        public void Normalize()
        {
            if (string.IsNullOrWhiteSpace(Name)) Name = "防误触区";
            if (double.IsNaN(X0)) X0 = 0; if (double.IsNaN(Y0)) Y0 = 0;
            if (double.IsNaN(X1)) X1 = 0.24; if (double.IsNaN(Y1)) Y1 = 0.30;
            X0 = Math.Max(0.0, Math.Min(0.94, X0));
            Y0 = Math.Max(0.0, Math.Min(0.94, Y0));
            X1 = Math.Max(X0 + 0.06, Math.Min(1.0, X1));
            Y1 = Math.Max(Y0 + 0.06, Math.Min(1.0, Y1));
        }
    }

    public sealed class Settings
    {
        public double BandL { get; set; } = 0.10;
        public double BandR { get; set; } = 0.10;
        public double BandT { get; set; } = 0.10;
        public double BandB { get; set; } = 0.10;
        public double VideoBand { get; set; } = 0.15;          // 视频模式边缘宽度（默认 15%，提升盲操命中率）
        public int VideoNightBrightness { get; set; } = 30;    // 视频模式左边缘双击夜间预设亮度（%）
        public bool VideoImmersive { get; set; }               // 视频模式二级开关：全板沉浸锁（屏蔽中央区单指光标）
        public bool VideoStatusBadge { get; set; } = true;     // 视频模式激活时在屏幕右上角显示低透明度状态角标
        public string VideoPlayerPreset { get; set; } = "auto"; // auto / browser / potplayer / vlc / mpv / generic
        public bool VideoAutoEnable { get; set; }              // 按程序规则自动进入视频模式
        // 按程序自动开启规则：每条 = 进程名（留空 = 任意程序默认规则）+ 触发状态（仅全屏 / 最大化或全屏）
        public List<VideoAutoRule> VideoAutoRules { get; set; } = new List<VideoAutoRule>
        {
            new VideoAutoRule { Process = "", Trigger = SceneTriggerModes.Fullscreen }
        };
        // 旧版（全局触发条件 + 进程列表）字段，仅用于加载时迁移到 VideoAutoRules，迁移后清空
        public string VideoAutoTrigger { get; set; } = SceneTriggerModes.Fullscreen;
        public List<string> VideoAutoProcesses { get; set; } = new List<string>();
        public double NumpadMargin { get; set; } = 0.09;       // 数字小键盘外圈防误触留白比例（默认 9%）
        public bool NumpadRightAlign { get; set; }             // 数字小键盘右利手模式（有效区靠右占 75% 宽度）
        public bool NumpadSound { get; set; } = true;          // 数字小键盘按键轻触微音效
        public bool NumpadHotkey { get; set; } = true;         // 数字小键盘全局兜底快捷键（Alt+N）
        public bool NumpadAutoDim { get; set; } = true;        // 30 秒无操作自动降低悬浮窗透明度
        public bool NumpadAutoExit { get; set; }               // 30 秒无操作自动退出小键盘模式
        public bool NumpadTypingExit { get; set; } = true;     // 回归物理键盘连续打字自动退出小键盘模式

        // 实验性：全屏绝对映射触控模式（PT_TOUCH 虚拟触屏）
        public string AbsTouchTarget { get; set; } = "primary"; // primary（主屏）/ screen:N（指定显示器）/ monitor（跟随光标）/ window（活动窗口）
        public double AbsTouchPadding { get; set; } = 0.04;     // 四周边缘安全外延（3%~5% 推荐，默认 4%）
        public bool AbsTouchFilter { get; set; } = true;        // One Euro Filter 自适应防抖
        public bool AbsTouchOverlay { get; set; } = true;       // 自定义全屏透明光斑与拖尾浮窗
        public bool AbsTouchTwoFingerRightClick { get; set; } = true; // 双指轻点快捷右键
        public bool AbsTouchTapAndDrag { get; set; } = true;    // 单指双击按住拖拽（框选文字/文件）
        public bool AbsTouchHotkey { get; set; } = true;        // 全局一键开关/逃生热键 Ctrl+Alt+T
        public bool AbsTouchWarningDismissed { get; set; }      // 全屏触控开启风险提醒：是否已勾选「下次不再提醒」

        public bool Enabled { get; set; } = true;
        public bool FreezeCursor { get; set; } = true;
        public int Threshold { get; set; } = 90;
        public int VolumeStep { get; set; } = 25;
        public int BrightnessStep { get; set; } = 45;
        public int ScrollStep { get; set; } = 40;
        public double DragGain { get; set; } = 1.0;
        public double WheelSpeed { get; set; } = 1.0;     // 滚轮速度倍率（0.5~4.0×，默认 1.0× 与原行为一致）
        public double PointerSpeed { get; set; } = 1.0;   // 鼠标移动速度倍率（0.5~3.0×，作用于窗口拖动/缩放与模拟鼠标拖拽）
        public string WindowDragResizeKey { get; set; } = "Alt"; // 自定义按键/组合键（如 Alt、Ctrl+Alt、Ctrl+Shift+F6）；none=停用。按住它触发拖动窗口手势 = 调整窗口大小
        public bool WindowDragResizeFinger2 { get; set; }       // 三指拖动时抬起一根手指（剩二指）保持一段时间后切换为调整窗口大小
        public bool WindowDragResizeFinger1 { get; set; }       // 三指拖动时抬起两根手指（剩一指）保持一段时间后切换为调整窗口大小
        public bool WindowDragResizeHoldStill { get; set; }     // 三指拖动时保持不动（三指停在窗口上）一段时间后切换为调整窗口大小
        public int WindowDragResizeFinger2Ms { get; set; } = 300;        // 剩二指保持多久后进入调整大小（50~3000ms）
        public int WindowDragResizeFinger1Ms { get; set; } = 300;        // 剩一指保持多久后进入调整大小（50~3000ms）
        public int WindowDragResizeHoldStillMs { get; set; } = 600;      // 三指静止保持多久后进入调整大小（50~3000ms）
        public int WindowDragResizeFingerDelayMs { get; set; }           // 旧版共用延迟（仅兼容旧配置加载时迁移到上面两项，UI 不再使用）
        public List<string> WindowDragBlacklistProcesses { get; set; } = WindowDragBlacklist.DefaultProcesses(); // 窗口拖动/调整进程黑名单（不含 .exe 也按程序名匹配）
        public List<string> WindowDragBlacklistClasses { get; set; } = WindowDragBlacklist.DefaultClasses(); // 窗口拖动/调整窗口类黑名单（可粘贴 AltSnap 「标题|类名」）
        public bool ThreeFingerLiftContinue { get; set; } = true; // 三指拖动触发后抬起一两根手指仍继续拖动（三指全部抬起才结束）
        public bool TouchLeftHold { get; set; }                  // 触控板单指静止一段时间后模拟按住鼠标左键（移动即拖拽，抬手松开）
        public int TouchLeftHoldDelayMs { get; set; } = 280;     // 单指静止多久后触发按住左键（120~1000ms）
        public bool SnapEdges { get; set; } = true;
        public string LastTab { get; set; } = "edge";
        public bool PalmGuard { get; set; } = true;

        // 防误触区列表（归一化矩形，默认含右下角，用户可按需增删、开关与拖拽调整）
        // PalmX0 / PalmY0 仅保留用于兼容旧版 Schema < 9 配置与旧版手势方案迁移
        public double PalmX0 { get; set; } = 0.72;
        public double PalmY0 { get; set; } = 0.62;
        public bool PalmBlockPointer { get; set; } = true;     // 防误触区是否同时屏蔽系统指针移动与点击（默认全屏蔽）
        public List<PalmZoneRect> ExtraPalmZones { get; set; } = new List<PalmZoneRect>();

        public static PalmZoneRect CreateDefaultBottomRightPalmZone(double x0 = 0.72, double y0 = 0.62)
        {
            double cx0 = double.IsNaN(x0) || double.IsInfinity(x0) ? 0.72 : Math.Max(0.05, Math.Min(0.94, x0));
            double cy0 = double.IsNaN(y0) || double.IsInfinity(y0) ? 0.62 : Math.Max(0.05, Math.Min(0.94, y0));
            var z = new PalmZoneRect
            {
                Name = "右下防误触",
                X0 = cx0,
                Y0 = cy0,
                X1 = 1.0,
                Y1 = 1.0,
                Enabled = true
            };
            z.Normalize();
            return z;
        }
        public bool TypingGuard { get; set; } = true;
        public int TypingQuietMs { get; set; } = 400; // 键盘停下多久算“不在打字”
        public bool TypingPauseAll { get; set; } = true; // 打字期间暂停全部手势
        public bool SuppressEdgeTapClick { get; set; } = true; // 边缘双击时屏蔽系统的点按点击
        public bool ShakeCursor { get; set; } = true;          // 仿 macOS：快速晃动鼠标/光标自动放大定位
        public bool HudVisible { get; set; } = true;           // 手势速查表 HUD（常驻屏幕边，可关）
        public string HudEdge { get; set; } = "right";         // left / right / top / bottom / free（停在屏幕中间）
        public double HudOffset { get; set; } = 0.5;           // 沿这条边的位置，0~1（按可用高度/宽度比例存，换分辨率也不跑偏）
        public double HudFreeX { get; set; }                   // free 状态下的胶囊左上角，绝对屏幕坐标
        public double HudFreeY { get; set; }
        public bool StrokeEnabled { get; set; } = true;        // 双指画手势（模板匹配）
        public List<StrokeTemplate> StrokeTemplates { get; set; } = new List<StrokeTemplate>(); // 用户自录的模板
        public int StrokeMinScore { get; set; } = (int)StrokeMatcher.DefaultMinScore;
        public int StrokeMinGap { get; set; } = (int)StrokeMatcher.DefaultMinGap;
        public bool SoundFeedback { get; set; } = true;        // 手势声音回执（替代物理震动）
        public bool ClickSound { get; set; } = true;           // 触摸板点按的「哒」声（物理鼠标不响）
        public int SoundVolume { get; set; } = 60;             // 声音反馈音量 0~100
        public bool StartWithWindows { get; set; } = true;      // 开机自启（默认开启，写 HKCU Run，带 --tray 静默启动；用户可随时关闭）
        public bool RunAsAdministrator { get; set; }            // 管理员模式记忆：开启后登录时通过最高权限计划任务静默以管理员启动
        public bool MinimizeToTray { get; set; } = true;        // 最小化 / 关窗时收进托盘
        public bool AutoCheckUpdates { get; set; } = true;      // 启动后自动去 GitHub 查新版本
        public int Schema { get; set; }                         // 配置版本，用来做一次性迁移（0 = 老配置）

        // WebDAV 同步（密码用 DPAPI 加密后存）
        public string WebDavPlatform { get; set; } = "";      // jianguoyun / nextcloud / custom
        public string WebDavServer { get; set; } = "";        // Nextcloud 服务器地址 / 自定义目录
        public string WebDavUrl { get; set; } = "";           // 旧版的完整文件地址（迁移用）
        public string WebDavUser { get; set; } = "";
        public string WebDavPassword { get; set; } = "";
        public DateTime ProfileSavedAt { get; set; }            // 手势方案最后一次变化的时间（UTC）

        private string _fingerprint;                            // 上次保存时的手势方案指纹

        public Dictionary<string, ActionSpec> Bindings { get; set; } = new Dictionary<string, ActionSpec>(StringComparer.Ordinal);
        public RadialSettings Radial { get; set; } = RadialSettings.CreateDefault();

        // 多套触控板情景方案（按程序/最大化/全屏自动切换，或手动锁定）
        public List<SceneProfile> SceneProfiles { get; set; } = new List<SceneProfile>();
        public string ActiveSceneMode { get; set; } = "auto";  // "auto" / "global" / "<sceneId>"

        /// <summary>运行期当前生效的情景方案（null = 使用通用方案），不持久化。</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        public SceneProfile EffectiveScene { get; set; }

        public static string Path
        {
            get
            {
                string dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "EdgePad");
                return System.IO.Path.Combine(dir, "settings.json");
            }
        }

        public static Settings CreateDefault()
        {
            var s = new Settings();
            s.Schema = 9;
            s.ProfileSavedAt = DateTime.UtcNow;
            s.ExtraPalmZones = new List<PalmZoneRect> { CreateDefaultBottomRightPalmZone() };
            s.Bindings["L.up"] = Actions.FromPreset("vol.up");
            s.Bindings["L.down"] = Actions.FromPreset("vol.down");
            s.Bindings["R.up"] = Actions.FromPreset("scroll.up");
            s.Bindings["R.down"] = Actions.FromPreset("scroll.down");
            s.Bindings["T.left"] = Actions.FromPreset("bright.down");
            s.Bindings["T.right"] = Actions.FromPreset("bright.up");
            s.Bindings["B.left"] = Actions.FromPreset("nav.back");
            s.Bindings["B.right"] = Actions.FromPreset("nav.fwd");
            s.Bindings["L.tap2"] = Actions.FromPreset("vol.mute");
            s.Bindings["R.tap2"] = Actions.FromPreset("middleclick");   // 右边缘双击 = 中键（原来留空）
            s.Bindings["T.tap2"] = Actions.FromPreset("shot");
            s.Bindings["B.tap2"] = Actions.FromPreset("media.play");

            // 角落：左上角双击 = Esc，右上角双击 = 窗口截图、三击 = 全屏截图，左下角双击 = 下一首、三击 = 上一首，右下角默认不绑
            s.Bindings["TL.tap2"] = Actions.FromPreset("esc");
            s.Bindings["TL.tap3"] = Actions.None();
            s.Bindings["TR.tap2"] = Actions.FromPreset("shot.win");
            s.Bindings["TR.tap3"] = Actions.FromPreset("shot.full");
            s.Bindings["BL.tap2"] = Actions.FromPreset("media.next");
            s.Bindings["BL.tap3"] = Actions.FromPreset("media.prev");
            s.Bindings["BR.tap2"] = Actions.None();
            s.Bindings["BR.tap3"] = Actions.None();

            // 五指保留原始默认配置
            s.Bindings["PAD.drag"] = Actions.FromPreset("windowdrag");
            s.Bindings["PAD.pinchin"] = Actions.FromPreset("wincycle");
            s.Bindings["PAD.pinchout"] = Actions.FromPreset("winmaxwin");

            // 双指轨迹：画 L = 锁屏（启用），画 X = 关闭当前窗口（默认停用防误触），画圈 / 画 Z / 画 S = 未设置（默认停用）
            s.Bindings["PAD.l"] = Actions.FromPreset("sys.lock");
            var px = Actions.FromPreset("sys.closewin"); px.Enabled = false;
            s.Bindings["PAD.x"] = px;
            var pc = Actions.None(); pc.Enabled = false;
            s.Bindings["PAD.circle"] = pc;
            var pz = Actions.None(); pz.Enabled = false;
            s.Bindings["PAD.z"] = pz;
            var ps = Actions.None(); ps.Enabled = false;
            s.Bindings["PAD.s"] = ps;

            // 三指固定手势：默认全部留空（开启前需关闭系统三指手势）
            s.Bindings["PAD.drag3"] = Actions.None();
            s.Bindings["PAD.pinchin3"] = Actions.None();
            s.Bindings["PAD.pinchout3"] = Actions.None();

            // 三指轨迹：默认全部留空，避免和系统三指手势冲突时误动作
            s.Bindings["PAD.l3"] = Actions.None();
            s.Bindings["PAD.x3"] = Actions.None();
            s.Bindings["PAD.circle3"] = Actions.None();
            s.Bindings["PAD.z3"] = Actions.None();
            s.Bindings["PAD.s3"] = Actions.None();
            return s;
        }

        /// <summary>获取当前生效方案（含情景覆盖）的绑定动作。</summary>
        public ActionSpec Get(string key)
        {
            ActionSpec a;
            var sc = EffectiveScene;
            if (sc != null && sc.Bindings != null && sc.Bindings.TryGetValue(key, out a) && a != null)
                return a;
            if (Bindings != null && Bindings.TryGetValue(key, out a) && a != null) return a;
            return Actions.None();
        }

        /// <summary>获取「通用方案」的基础绑定（不受当前运行期自动切换的情景影响）。</summary>
        public ActionSpec GetBase(string key)
        {
            ActionSpec a;
            if (Bindings != null && Bindings.TryGetValue(key, out a) && a != null) return a;
            return Actions.None();
        }

        /// <summary>获取指定方案下的绑定（scene == null 表示通用方案），同时返回是否继承自通用方案。</summary>
        public ActionSpec GetForScene(SceneProfile scene, string key, out bool inherited)
        {
            if (scene != null && scene.Bindings != null)
            {
                ActionSpec ov;
                if (scene.Bindings.TryGetValue(key, out ov) && ov != null)
                {
                    inherited = false;
                    return ov;
                }
                inherited = true;
                return GetBase(key);
            }
            inherited = false;
            return GetBase(key);
        }

        public void SetForScene(SceneProfile scene, string key, ActionSpec spec)
        {
            if (scene != null)
            {
                if (scene.Bindings == null) scene.Bindings = new Dictionary<string, ActionSpec>(StringComparer.Ordinal);
                scene.Bindings[key] = spec;
                return;
            }
            Set(key, spec);
        }

        public ActionSpec SetEnabledForScene(SceneProfile scene, string key, bool enabled)
        {
            if (scene != null)
            {
                bool inherited;
                var cur = GetForScene(scene, key, out inherited);
                var target = inherited ? cur.Clone() : cur;
                target.Enabled = enabled;
                SetForScene(scene, key, target);
                return target;
            }
            return SetEnabled(key, enabled);
        }

        public bool ClearOverrideForScene(SceneProfile scene, string key)
        {
            if (scene == null || scene.Bindings == null) return false;
            return scene.Bindings.Remove(key);
        }

        public void Set(string key, ActionSpec spec)
        {
            if (Bindings == null) Bindings = new Dictionary<string, ActionSpec>(StringComparer.Ordinal);
            Bindings[key] = spec;
        }

        /// <summary>切换指定绑定键的启用状态并写回字典，避免未登记键仅修改临时对象导致重绘后回弹。</summary>
        public ActionSpec SetEnabled(string key, bool enabled)
        {
            var spec = GetBase(key);
            spec.Enabled = enabled;
            Set(key, spec);
            return spec;
        }

        /// <summary>
        /// 把旧版「全局触发条件 VideoAutoTrigger + 进程列表 VideoAutoProcesses」迁移为按程序规则 VideoAutoRules，
        /// 迁移后清空旧字段（新版本保存时不再写入旧值，因此重复加载是幂等的）。
        /// </summary>
        internal static void MigrateVideoAutoRules(Settings s)
        {
            if (s == null) return;
            if (s.VideoAutoRules == null) s.VideoAutoRules = new List<VideoAutoRule>();
            if (VideoAutoRule.IsLegacyCustom(s.VideoAutoTrigger, s.VideoAutoProcesses))
                s.VideoAutoRules = VideoAutoRule.FromLegacy(s.VideoAutoTrigger, s.VideoAutoProcesses);
            s.VideoAutoRules = VideoAutoRule.NormalizeList(s.VideoAutoRules);
            s.VideoAutoTrigger = SceneTriggerModes.Fullscreen;
            s.VideoAutoProcesses = new List<string>();
        }

        /// <summary>读配置。path 只给自检用，正常走 %APPDATA%\EdgePad\settings.json。</summary>
        public static Settings Load(string path = null)
        {
            if (path == null) path = Path;
            Settings s = null;
            try
            {
                if (File.Exists(path))
                {
                    string json = File.ReadAllText(path);
                    s = JsonSerializer.Deserialize<Settings>(json);
                }
            }
            catch { }

            if (s == null) return CreateDefault();

            if (s.Bindings == null) s.Bindings = new Dictionary<string, ActionSpec>(StringComparer.Ordinal);
            if (s.SceneProfiles == null) s.SceneProfiles = new List<SceneProfile>();
            for (int i = s.SceneProfiles.Count - 1; i >= 0; i--)
            {
                if (s.SceneProfiles[i] == null) s.SceneProfiles.RemoveAt(i);
                else s.SceneProfiles[i].Normalize();
            }
            if (string.IsNullOrWhiteSpace(s.ActiveSceneMode)) s.ActiveSceneMode = "auto";
            MigrateVideoAutoRules(s);
            if (s.ExtraPalmZones == null) s.ExtraPalmZones = new List<PalmZoneRect>();
            for (int i = s.ExtraPalmZones.Count - 1; i >= 0; i--)
            {
                if (s.ExtraPalmZones[i] == null) s.ExtraPalmZones.RemoveAt(i);
                else s.ExtraPalmZones[i].Normalize();
            }

            // 迁移 1：右边缘双击默认改为“未设置”（v1）
            if (s.Schema < 1)
            {
                var rt = s.Get("R.tap");
                if (rt != null && rt.Kind == "keys" && rt.Value == "VolumeMute")
                    s.Set("R.tap", Actions.None());
                s.Schema = 1;
            }

            // 迁移 2：画图模式已删除（v3）。之前绑到它的边缘双击清回“未设置”并关掉开关。
            // 老配置里这个键叫 R.tap，改名迁移（v4）之后才叫 R.tap2，两处都处理。
            if (s.Schema < 3)
            {
                foreach (var key in new[] { "R.tap", "R.tap2" })
                {
                    var rt = s.Get(key);
                    if (rt == null || rt.Kind != "drawmode") continue;
                    var none = Actions.None();
                    none.Enabled = false;
                    s.Set(key, none);
                }
                s.Schema = 3;
            }

            // 迁移 3：边缘双击从 "X.tap" 改名成 "X.tap2"，把老键搬过去（v4）
            if (s.Schema < 4)
            {
                foreach (var e in new[] { "L", "R", "T", "B" })
                {
                    string oldKey = e + ".tap";
                    string newKey = e + ".tap2";
                    ActionSpec a;
                    if (s.Bindings.TryGetValue(oldKey, out a) && a != null)
                    {
                        if (!s.Bindings.ContainsKey(newKey) || s.Bindings[newKey] == null) s.Bindings[newKey] = a;
                        s.Bindings.Remove(oldKey);
                    }
                }
                s.Schema = 4;
            }

            // 迁移 4：锁屏从“合成 Win+L”改成系统调用 LockWorkStation（v5）。合成 Win+L 系统会忽略。
            if (s.Schema < 5)
            {
                var pl = s.Get("PAD.l");
                if (pl != null && pl.Kind == "keys"
                    && "Win+L".Equals(pl.Value, StringComparison.OrdinalIgnoreCase))
                    s.Set("PAD.l", Actions.FromPreset("sys.lock"));
                s.Schema = 5;
            }

            // 迁移 5：上边缘左右滑动默认改为调节屏幕亮度（v6），仅迁移仍为旧默认值（后退/前进）的配置
            if (s.Schema < 6)
            {
                var tl = s.Get("T.left");
                var tr = s.Get("T.right");
                if (tl != null && tl.Kind == "keys" && "Alt+Left".Equals(tl.Value, StringComparison.OrdinalIgnoreCase)
                    && tr != null && tr.Kind == "keys" && "Alt+Right".Equals(tr.Value, StringComparison.OrdinalIgnoreCase))
                {
                    bool tlOn = tl.Enabled, trOn = tr.Enabled;
                    var bd = Actions.FromPreset("bright.down"); bd.Enabled = tlOn;
                    var bu = Actions.FromPreset("bright.up"); bu.Enabled = trOn;
                    s.Set("T.left", bd);
                    s.Set("T.right", bu);
                }
                s.Schema = 6;
            }

            // 迁移 7：右边缘双击的默认值只对「新装用户」生效（CreateDefault 给中键）。
            // 老配置缺这个键时显式钉住留空，防止后面的「缺键补默认」循环把中键塞进来：
            // 作者文档明确写过右边缘双击默认留空是刻意的（叠加容易误触），
            // 老用户已经习惯了留空行为，升级后被悄悄塞一个中键反而是惊吓。
            // 键已存在的一律不动（含被前面迁移清空/停用的，保留它们的开关状态）。
            // 注意：这里用 Schema < 8 且不提前升 Schema——否则会把下面上游的
            // 「Radial.HoldMs 240→400」（Schema < 7）变成死代码。统一在末尾升到 8。
            if (s.Schema < 8)
            {
                if (!s.Bindings.ContainsKey("R.tap2"))
                    s.Bindings["R.tap2"] = Actions.None();

                // 旧的「鼠标中键」预设（Kind=mouse, Value=middle）收敛到上游的 middleclick：
                // 圆盘编辑器只认 middleclick，下拉列表也不再有两条重复的中键。
                // 保留用户原来的启用状态。
                foreach (var key in new List<string>(s.Bindings.Keys))
                {
                    var b = s.Bindings[key];
                    if (b != null && b.Kind == "mouse"
                        && string.Equals(b.Value, "middle", StringComparison.OrdinalIgnoreCase))
                    {
                        bool en = b.Enabled;
                        var nc = Actions.FromPreset("middleclick");
                        nc.Enabled = en;
                        s.Bindings[key] = nc;
                    }
                }
            }

            // 迁移：新版本新增的绑定键从此补上，用户已改过的键保持不变
            var defaults = CreateDefault();
            foreach (var kv in defaults.Bindings)
            {
                if (!s.Bindings.ContainsKey(kv.Key) || s.Bindings[kv.Key] == null)
                    s.Bindings[kv.Key] = kv.Value;
            }
            if (s.Radial == null) s.Radial = RadialSettings.CreateDefault();
            else s.Radial.EnsureValid();

            // 迁移 6：圆盘底边缘默认长按时间从 240ms 提升至 400ms，减少与底边缘左右滑动冲突（v7）
            if (s.Schema < 7)
            {
                if (s.Radial.HoldMs == 240) s.Radial.HoldMs = 400;
            }

            // 迁移 8：右下角常驻防误触区并入统一防误触区列表（v9），支持按需开关、删除或重新添加
            if (s.Schema < 9)
            {
                bool hasBottomRight = false;
                for (int i = 0; i < s.ExtraPalmZones.Count; i++)
                {
                    var ez = s.ExtraPalmZones[i];
                    if (ez != null && ez.X1 >= 0.98 && ez.Y1 >= 0.98 && ez.X0 >= 0.45 && ez.Y0 >= 0.45)
                    {
                        hasBottomRight = true;
                        break;
                    }
                }
                if (!hasBottomRight)
                    s.ExtraPalmZones.Insert(0, CreateDefaultBottomRightPalmZone(s.PalmX0, s.PalmY0));
            }

            // 所有分步迁移跑完后统一升到当前版本号
            if (s.Schema < 9) s.Schema = 9;
            s.WindowDragResizeKey = DragResizeModifier.Normalize(s.WindowDragResizeKey);
            int legacyDelay = s.WindowDragResizeFingerDelayMs;
            if (s.WindowDragResizeFinger2Ms <= 0) s.WindowDragResizeFinger2Ms = legacyDelay > 0 ? legacyDelay : 300;
            if (s.WindowDragResizeFinger1Ms <= 0) s.WindowDragResizeFinger1Ms = legacyDelay > 0 ? legacyDelay : 300;
            if (s.WindowDragResizeHoldStillMs <= 0) s.WindowDragResizeHoldStillMs = 600;
            s.WindowDragResizeFinger2Ms = Math.Max(50, Math.Min(3000, s.WindowDragResizeFinger2Ms));
            s.WindowDragResizeFinger1Ms = Math.Max(50, Math.Min(3000, s.WindowDragResizeFinger1Ms));
            s.WindowDragResizeHoldStillMs = Math.Max(50, Math.Min(3000, s.WindowDragResizeHoldStillMs));
            s.WindowDragResizeFingerDelayMs = 0;
            s.WindowDragBlacklistProcesses = WindowDragBlacklist.NormalizeList(
                s.WindowDragBlacklistProcesses ?? WindowDragBlacklist.DefaultProcesses());
            s.WindowDragBlacklistClasses = WindowDragBlacklist.NormalizeList(
                s.WindowDragBlacklistClasses ?? WindowDragBlacklist.DefaultClasses());
            if (s.TouchLeftHoldDelayMs <= 0) s.TouchLeftHoldDelayMs = 280;
            s.TouchLeftHoldDelayMs = Math.Max(120, Math.Min(1000, s.TouchLeftHoldDelayMs));
            s.WheelSpeed = SpeedMath.ClampWheelSpeed(s.WheelSpeed);
            s.PointerSpeed = SpeedMath.ClampPointerSpeed(s.PointerSpeed);

            if (s.ProfileSavedAt == default(DateTime))
            {
                try { s.ProfileSavedAt = File.GetLastWriteTimeUtc(path); }
                catch { s.ProfileSavedAt = DateTime.UtcNow; }
            }
            s._fingerprint = s.ProfileFingerprint();
            return s;
        }

        public void Save(string filePath = null)
        {
            try
            {
                string path = filePath ?? Path;
                string dir = System.IO.Path.GetDirectoryName(path);
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);

                string fp = ProfileFingerprint();
                if (string.IsNullOrEmpty(_fingerprint)) _fingerprint = fp;
                else if (!string.Equals(fp, _fingerprint, StringComparison.Ordinal))
                {
                    _fingerprint = fp;
                    ProfileSavedAt = DateTime.UtcNow;
                }
                if (ProfileSavedAt == default(DateTime)) ProfileSavedAt = DateTime.UtcNow;

                File.WriteAllText(path, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { }
        }

        /// <summary>导入 / 从云端下载后使用：把时间戳写成方案自己的时间，本次保存不再改成 now。</summary>
        public void SaveWithTimestamp(DateTime savedAt, string filePath = null)
        {
            ProfileSavedAt = savedAt;
            _fingerprint = ProfileFingerprint();
            Save(filePath);
        }

        public string ProfileFingerprint()
        {
            try { return GestureProfile.Fingerprint(this); }
            catch { return ""; }
        }
    }
}
