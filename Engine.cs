using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows.Input;

namespace EdgePad
{
    public sealed class Engine
    {
        public Settings S = Settings.CreateDefault();
        /// <summary>指针/窗口跟随的最终位移倍率：内部增益 DragGain × 用户设置的「鼠标移动速度」。</summary>
        internal double PointerGain => S.DragGain * SpeedMath.ClampPointerSpeed(S.PointerSpeed);
        /// <summary>滚轮倍率来源（由主窗口接上当前设置；未接上时按 1.0× 原样发送，便于自检/基准测试）。</summary>
        public static Func<double> WheelSpeedSource;
        public bool DryRun;
        public event Action<string> Notify;
        public event Action<string, ActionSpec> Fired;
        public event Action<string> Trace;

        private bool _down, _multi, _armed, _latched, _frozen, _moved, _cornerSlideStarted;
        private string _edge;
        private double _sx, _sy;
        private int _steps;

        // 双指轨迹手势（L / X / 圈）：记录两指中点的轨迹，抬手时判定
        private bool _twoActive;
        private long _twoStartMs;
        private int _twoMaxX = 1800, _twoMaxY = 1275;
        private double _twoSep0 = 1, _twoSepMin, _twoSepMax;
        private readonly List<double> _twoX = new List<double>();
        private readonly List<double> _twoY = new List<double>();

        private int _fires;    // 本次手势已触发的动作次数（收尾日志用）
        private long _lastFeedbackMs;   // 上次手势执行音的时间（600ms 节流）
        private int _reversals; // 连续动作里反向的次数（抖动/手掌会一直来回）
        private long _firstRevMs;
        private int _lastDir;
        private bool _noisy;    // 已经判定为抖动，停止响应
        private double _rx0, _ry0, _rx, _ry;   // 起手/最后位置（设备坐标，只用于日志）
        private const int MaxStepsPerReport = 6;   // 单帧最多补几档，防止卡帧后一次性倾泻

        public IWindowTarget Target = new SystemWindowTarget();
        /// <summary>测试注入：判断用户设定的窗口缩放修饰键是否按下；null 时读真实键盘状态。</summary>
        internal Func<string, bool> DragResizeKeyHeld;

        private bool _dragging;
        private int _dragMouseButton;   // 0=窗口拖动 / 1=左键拖拽 / 2=中键拖拽
        private bool _fiveActive;
        private bool _fiveDragLocked;
        private long _fiveAtMs;
        private double _spread0, _c0x, _c0y, _fiveMaxDrift;
        private bool _pinchFired;
        private long _lastFiveMs;
        private const int DragArmMs = 150;
        private const double PinchInRatio = 0.78;
        private const double PinchOutRatio = 1.24;
        private const double MinPinchDelta = 0.022;
        private const double PinchMaxDrift = 0.045;
        private const double DragLockDrift = 0.020;
        private const int PinchCooldownMs = 350;
        private long _lastPinchFireMs = -10000;
        private const double MinSpread = 0.01;
        private IntPtr _dragHwnd;
        private double _dragCx, _dragCy;
        private int _dragX0, _dragY0;
        private ResizeDragState _dragResize;   // 五指拖动窗口时按住调整键 → 缩放窗口

        // 拖动窗口时让指针跟着窗口走：起手记下指针在窗口内的相对位置（抓取偏移），
        // 之后每帧把指针钉到“窗口左上角 + 偏移”。抬手后指针仍停在被拖的窗口上，
        // 下一次拖动抓到的还是它，不会因为指针留在原地而误抓窗口挪走后露出来的那个。
        private bool _grabCursor;
        private int _grabOffX, _grabOffY;
        private bool _clipSet;
        private int _clipX, _clipY;

        // 三指手势状态：拖动 / 向内捏合 / 向外捏合（v1.1.0 原版恢复）+ 质心轨迹（抬手按模板匹配）
        private bool _threeActive;
        private bool _threeDragging;
        private bool _threeDragLocked;
        private int _threeMouseButton;  // 0=窗口拖动 / 1=左键拖拽 / 2=中键拖拽
        private bool _threeFired;
        private bool _threePinchFired;
        private bool _threeStrokeInvalid;   // 捏合或拖动命中后，本次轨迹作废
        private long _threeStartMs;
        private long _threeAtMs;
        private long _lastThreeMs;
        private double _threeSpread0, _threeC0x, _threeC0y, _threeMaxDrift;
        private double _threeCx, _threeCy;
        private IntPtr _threeHwnd;
        private int _threeX0, _threeY0;
        private ResizeDragState _threeResize;  // 三指拖动窗口时按住调整键或手指切换 → 缩放窗口
        private long _threeFingerResizeAtMs;   // 抬指切换到 1/2 指后开始计时的起点（0=未在等待）
        private long _threeStillAtMs;          // 三指保持不动的起始时间（0=未在追踪）
        private double _threeStillX, _threeStillY;   // 保持不动判定的参考质心
        private const double ThreeStillMoveTol = 0.003;  // 三指质心位移超过该值视为仍在移动（重置静止计时）
        private int _threeDragFingers = 3;     // 三指拖动当前参与的手指（抬指续拖时变化）
        private const int ThreeArmMs = 70;
        private const double ThreeTriggerDist = 0.06;
        private int _threeMaxX = 1800, _threeMaxY = 1275;
        private readonly List<double> _threeX = new List<double>();
        private readonly List<double> _threeY = new List<double>();

        // 模拟鼠标拖拽的指针加速度状态（三指/五指共用）
        private double _dragLastCx, _dragLastCy;
        private long _dragLastMs;
        private double _dragCurX, _dragCurY;
        private double _dragVelEma;

        // 抬手接力（Drag Lock）：小触控板长距离拖拽时，抬手后短窗口内重新落指可无缝续拖
        private int _mouseRelayButton;      // 0=无 / 1=左键 / 2=中键
        private int _mouseRelayFingers;     // 3=三指 / 5=五指
        private long _mouseRelayAtMs;
        private long _mouseRelayOtherAtMs;
        private double _mouseRelayOtherX0, _mouseRelayOtherY0;
        internal const int MouseDragRelayMs = 360;
        private const int MouseRelayGraceMs = 60;
        private const double MouseRelayBreakDist = 0.02;

        private sealed class PalmTrack
        {
            public bool Palm;
        }

        /// <summary>窗口缩放拖动状态：记下抓取时的窗口矩形与缩放边，之后按累计位移调整矩形。</summary>
        private sealed class ResizeDragState
        {
            public int Edges;          // WindowResizeMath.Edge* 位掩码；0 表示从窗口中部起拖，待首次位移决定方向
            public bool Directional;   // 中部起拖：方向随拖动渐进判定，支持 8 方向（先横后斜也能追加另一轴）
            public int X0, Y0, W0, H0; // 抓取时的窗口矩形
            public double Cx0, Cy0;    // 抓取时的触点质心（归一化）
            public bool CheckedMax;    // 是否已处理“最大化窗口先还原”
            // 工作区缓存：起拖时查一次即可，避免每帧在触控采样线程里做 MonitorFromWindow + GetMonitorInfo
            public bool HasWork;
            public int WorkL, WorkT, WorkR, WorkB;
        }

        private readonly Dictionary<int, PalmTrack> _palm = new Dictionary<int, PalmTrack>();
        private readonly HashSet<int> _palmSeen = new HashSet<int>();
        private readonly List<int> _palmGone = new List<int>();
        private readonly List<Contact> _palmKept = new List<Contact>(8);
        private long _lastTwoTraceMs;   // 双指“未识别”日志限流用



        private long _lastKeyMs;
        private long _downAtMs, _lastSampleMs;

        // 触控板单指静止 → 模拟按住鼠标左键（轻点仍交给系统原生，不动边缘/多指手势）
        private bool _tlTracking;      // 正在跟踪一次单指接触
        private bool _tlCandidate;     // 仍满足「静止未移动」条件，可触发按住
        private bool _tlDownSent;      // 已注入左键按下（保持中）
        private int _tlId = -1;        // 当前跟踪的触点 Id
        private bool _tlBlock;         // 本次接触序列不再起算（多指/边缘/接管/功能关闭），等全部抬离才解除
        private long _tlStartMs, _tlLastReportMs;
        private double _tlX0, _tlY0, _tlMaxMove;
        private const double TouchLeftMoveTol = 0.02;   // 静止判定容差（归一化坐标）
        private const int TouchLeftStaleMs = 10000;      // 按住中长时间收不到报文的安全释放阈值
        internal Action<bool> TouchLeftInject;           // 自检注入钩子：true=按下 / false=松开
        internal bool TouchLeftDownDebug { get { return _tlDownSent; } }
        /// <summary>单指静止计时中（等待触发按住）：界面定时器保持 30fps，避免静止无报文时降频到 100ms 导致触发延迟。</summary>
        public bool TouchLeftPending { get { return _tlTracking && _tlCandidate && !_tlDownSent; } }

        public void NotifyKeystroke()
        {
            long now = Now();
            _lastKeyMs = now;
            if (_mouseRelayButton != 0) FlushMouseRelay("按键打断");
            if (NumpadMode.On) NumpadMode.OnPhysicalKeystroke(now, S);
        }

        public bool DebugDown { get { return _down; } }
        public double DebugSy { get { return _sy; } }
        public int DebugSteps { get { return _steps; } }

        // 方案级覆盖解析：当前生效方案若覆盖了四边宽度 / 防误触设置则优先使用，未覆盖（null）回落到通用方案全局值
        private double BandL() { var sc = S.EffectiveScene; return sc != null && sc.BandL.HasValue ? sc.BandL.Value : S.BandL; }
        private double BandR() { var sc = S.EffectiveScene; return sc != null && sc.BandR.HasValue ? sc.BandR.Value : S.BandR; }
        private double BandT() { var sc = S.EffectiveScene; return sc != null && sc.BandT.HasValue ? sc.BandT.Value : S.BandT; }
        private double BandB() { var sc = S.EffectiveScene; return sc != null && sc.BandB.HasValue ? sc.BandB.Value : S.BandB; }
        private bool PalmGuardOn() { var sc = S.EffectiveScene; return sc != null && sc.PalmGuard.HasValue ? sc.PalmGuard.Value : S.PalmGuard; }
        private bool PalmBlockPointerOn() { var sc = S.EffectiveScene; return sc != null && sc.PalmBlockPointer.HasValue ? sc.PalmBlockPointer.Value : S.PalmBlockPointer; }
        private List<PalmZoneRect> PalmZonesEff() { var sc = S.EffectiveScene; return sc != null && sc.PalmZones != null ? sc.PalmZones : S.ExtraPalmZones; }

        private double EffBand(double normal)
        {
            if (!VideoMode.On) return normal;
            double vb = S != null ? S.VideoBand : 0.15;
            if (vb < 0.08) vb = 0.08;
            if (vb > 0.25) vb = 0.25;
            return vb;
        }

        private bool InPalmZone(double nx, double ny)
        {
            // 视频模式下自动放行四条边缘带及四个角落，避免自定义左上/右上/左下/右下防误触区吞掉观影控制与四角双击
            if (VideoMode.On)
            {
                if (nx <= EffBand(BandL()) || nx >= 1 - EffBand(BandR())
                    || ny <= EffBand(BandT()) || ny >= 1 - EffBand(BandB()))
                    return false;
            }
            // 统一防误触区列表（默认含右下角，用户可自由增删、开关或拖拽调大小/位置）；优先取当前生效方案的覆盖列表
            var zones = PalmZonesEff();
            if (zones != null)
            {
                for (int i = 0; i < zones.Count; i++)
                {
                    var z = zones[i];
                    if (z != null && z.Contains(nx, ny)) return true;
                }
            }
            return false;
        }
        // 轻点链：zone 是 "L/R/T/B"（边缘）或 "TL/TR/BL/BR"（角落）
        private string _tapZone;
        private int _tapCount;
        private long _tapAtMs;
        private double _tapX, _tapY;

        // 有“三击”动作的区域，双击要等三击窗口过去再发，避免抢在第三次点击之前
        private string _pendingZone;
        private long _pendingAtMs;

        private const int TapMaxMs = 250;
        private const int DoubleTapMs = 500;
        private const int TripleTapMs = 500;    // 第二击到第三击的窗口，同时也是双击的延迟
        private const double MoveTol = 0.02;
        private const double TapNearTol = 0.06;
        // 角落起手的区域同时压在两条边缘带上：判定为“边缘滑动”前至少要走够这个位移（归一化），
        // 否则轻点/双击时手指在原地的滚动就会被当成音量/亮度/滚动滑动（非视频模式保留角落起手滑动走边缘的旧行为）
        private const double CornerSlideGuard = 0.05;

        public Func<long> Clock = () => Environment.TickCount64;
        private long Now() { return Clock(); }

        public bool Frozen { get { return _frozen; } }

        public void Reset()
        {
            ReleaseFreeze();
            _down = false;
            _multi = false;
            _armed = false;
            _latched = false;
            _moved = false;
            _cornerSlideStarted = false;
            _edge = null;
            _steps = 0;
            _fires = 0;
            _reversals = 0;
            _firstRevMs = 0;
            _lastDir = 0;
            _noisy = false;
        }

        /// <summary>抬手（或报文中断）时结算：判断这一段是不是一次轻点。</summary>
        private void EndGesture(long tUp)
        {
            if (_armed)
            {
                long dur = tUp - _downAtMs;
                bool isTap = !_multi && !_moved && !_latched && dur <= TapMaxMs;
                Trace?.Invoke("抬手 " + ZoneName(_tapZone ?? _edge) + " 时长=" + dur + "ms moved=" + _moved
                              + " latched=" + _latched + " tap=" + isTap
                              + (_fires > 0 ? " 触发=" + _fires + "次" : "")
                              + " 起=(" + Math.Round(_rx0) + "," + Math.Round(_ry0) + ")"
                              + " 终=(" + Math.Round(_rx) + "," + Math.Round(_ry) + ")"
                              + (_reversals > 0 ? " 反向=" + _reversals + "次" : ""));
                if (isTap) RegisterTap(_tapZone ?? _edge, tUp, _sx, _sy);
            }
            if (VideoMode.On) VideoMode.EndEdge();
            Reset();
        }

        /// <summary>一次轻点结束。同一区域、时间与位置都接得上就累加成双击/三击。</summary>
        private void RegisterTap(string zone, long tUp, double nx, double ny)
        {
            if (string.IsNullOrEmpty(zone)) return;

            bool chain = _tapCount > 0 && zone == _tapZone
                         && tUp - _tapAtMs <= DoubleTapMs
                         && Math.Abs(nx - _tapX) <= TapNearTol
                         && Math.Abs(ny - _tapY) <= TapNearTol;

            if (chain) _tapCount++;
            else
            {
                if (_tapCount > 0 && _tapAtMs != 0)
                    Trace?.Invoke("轻点未配对 间隔=" + (tUp - _tapAtMs) + "ms 区域=" + ZoneName(zone) + "/" + ZoneName(_tapZone));
                _tapCount = 1;
            }

            _tapZone = zone;
            _tapAtMs = tUp;
            _tapX = nx;
            _tapY = ny;

            if (_tapCount >= 3)
            {
                if (HasAction(zone + ".tap3"))
                {
                    Trace?.Invoke("三击触发 " + ZoneName(zone) + " 间隔=" + (tUp - _pendingAtMs) + "ms");
                    _pendingZone = null;          // 三击来了，双击作废
                    _tapCount = 0;
                    Fire(zone + ".tap3");
                    return;
                }
                _tapCount = 0;                    // 没配三击：第三次当新的一轮
                return;
            }

            if (_tapCount == 2)
            {
                // 视频模式下由 VideoMode 统一接管 9 个分区的双击动作
                if (VideoMode.On && VideoMode.TryHandleDoubleTap(zone, S, DryRun))
                {
                    _tapCount = 0;
                    _pendingZone = null;
                    Trace?.Invoke("视频模式：双击 " + ZoneName(zone));
                    return;
                }

                if (HasAction(zone + ".tap3"))
                {
                    // 这个区域还有三击：先挂起，等窗口过期再发双击（Tick 里发）
                    _pendingZone = zone;
                    _pendingAtMs = tUp;
                    Trace?.Invoke("双击待定 " + ZoneName(zone) + "（该区域配了三击，等 " + TripleTapMs + "ms）");
                    return;
                }
                _tapCount = 0;
                if (HasAction(zone + ".tap2"))
                {
                    Trace?.Invoke("双击触发 " + ZoneName(zone) + " 间隔=" + (tUp - _tapAtMs) + "ms");
                    Fire(zone + ".tap2");
                }
                else Trace?.Invoke("双击 " + ZoneName(zone) + "（该区域没配动作）");
                return;
            }
        }

        /// <summary>挂起的双击到点就发（由界面定时器驱动，不受报文有无影响）。</summary>
        private void TryFirePendingDouble(long now)
        {
            if (_pendingZone == null) return;
            if (now - _pendingAtMs < TripleTapMs) return;
            string zone = _pendingZone;
            _pendingZone = null;
            _tapCount = 0;
            if (!HasAction(zone + ".tap2")) return;
            Trace?.Invoke("双击触发 " + ZoneName(zone) + "（三击窗口到期）");
            Fire(zone + ".tap2");
        }

        private bool HasAction(string key)
        {
            var spec = S.Get(key);
            if (spec == null || !spec.Enabled || spec.Kind == "none") return false;
            if (spec.Kind == "windowcycle" || spec.Kind == "windowmax" || spec.Kind == "windowdrag"
                || spec.Kind == "mousedrag" || spec.Kind == "middledrag" || spec.Kind == "middleclick"
                || spec.Kind == "syslock" || spec.Kind == "numpad") return true;
            return !string.IsNullOrEmpty(spec.Value);
        }

        public static string ZoneName(string zone)
        {
            if (zone == "TL") return "左上角";
            if (zone == "TR") return "右上角";
            if (zone == "BL") return "左下角";
            if (zone == "BR") return "右下角";
            return EdgeName(zone);
        }


        // ===================== 触控板单指静止 → 模拟按住鼠标左键 =====================
        private int TouchLeftDelayMs()
        {
            int d = S.TouchLeftHoldDelayMs;
            if (d <= 0) d = 280;
            return Math.Max(120, Math.Min(1000, d));
        }

        private void TouchLeftInjectState(bool down)
        {
            var hook = TouchLeftInject;
            if (hook != null) { try { hook(down); } catch { } return; }
            if (DryRun) return;
            if (down) MouseAction.TouchLeftDown(); else MouseAction.TouchLeftUp();
        }

        private void InjectTouchLeftDown(long now)
        {
            if (_tlDownSent) return;
            if (MouseAction.LeftHeld) { _tlCandidate = false; return; }   // 已有切换式按住：不叠加，避免互相提前松开
            _tlDownSent = true;
            _tlCandidate = false;
            TouchLeftInjectState(true);
            Trace?.Invoke("触控板单指按住：注入左键按下 静止=" + (now - _tlStartMs)
                + "ms 设定=" + TouchLeftDelayMs() + "ms");
        }

        private void ReleaseTouchLeftDown(string reason, bool armSuppress)
        {
            bool wasDown = _tlDownSent;
            _tlTracking = false;
            _tlCandidate = false;
            _tlDownSent = false;
            _tlId = -1;
            if (!wasDown) return;
            // 静止按住后抬手：Windows 精准触控板可能把这次长按仍判成轻点再补一次原生点击，短暂吞掉它。
            // 拖拽中移动明显则系统本来就不会补轻点，无需拦截。
            if (!DryRun && armSuppress && _tlMaxMove <= 0.04)
                ClickSuppressor.SuppressNativeTouchLeft(120);
            TouchLeftInjectState(false);
            Trace?.Invoke("触控板单指松开左键：" + reason);
        }

        private void CancelTouchLeft(string reason, long now, bool fingersDown = true)
        {
            if (_tlTracking || _tlDownSent) ReleaseTouchLeftDown(reason, true);
            // 手指仍未抬离时置块等待全部抬手；已全部抬离时必须复位，避免下次单指按住整段被吞
            _tlBlock = fingersDown;
        }

        /// <summary>每帧喂入（已按防误触过滤后的）单指触点：静止达到设定延迟后按下左键，抬手/打断松开。</summary>
        private void UpdateTouchLeft(List<Contact> contacts, int n, int maxX, int maxY, long now)
        {
            if (!S.TouchLeftHold || (VideoMode.On && S.VideoImmersive))
            {
                if (_tlTracking || _tlDownSent) ReleaseTouchLeftDown(!S.TouchLeftHold ? "功能关闭" : "视频沉浸模式接管", true);
                _tlBlock = n > 0;
                return;
            }
            if (n == 0)
            {
                if (_tlTracking || _tlDownSent) ReleaseTouchLeftDown("抬手", true);
                _tlBlock = false;
                return;
            }
            if (n != 1)
            {
                if (_tlTracking || _tlDownSent) ReleaseTouchLeftDown("多指打断", true);
                _tlBlock = true;
                return;
            }
            var c = contacts[0];
            if (!c.Confidence)
            {
                if (_tlTracking || _tlDownSent) ReleaseTouchLeftDown("触点无效", true);
                _tlBlock = true;
                return;
            }
            double nx = c.X / Math.Max(1, maxX);
            double ny = c.Y / Math.Max(1, maxY);

            if (!_tlTracking)
            {
                if (_tlBlock) return;
                // 边缘/角落属于原有手势区，单指按住只在中间区域生效
                if (HitEdge(nx, ny) != null || HitCorner(nx, ny) != null) { _tlBlock = true; return; }
                _tlTracking = true;
                _tlCandidate = true;
                _tlDownSent = false;
                _tlId = c.Id;
                _tlStartMs = now;
                _tlLastReportMs = now;
                _tlX0 = nx; _tlY0 = ny;
                _tlMaxMove = 0;
                Trace?.Invoke("单指按住候选：开始计时 延迟=" + TouchLeftDelayMs() + "ms");
                return;
            }
            if (c.Id != _tlId)
            {
                ReleaseTouchLeftDown("触点切换", true);
                _tlBlock = true;
                return;
            }
            _tlLastReportMs = now;
            double mv = Math.Max(Math.Abs(nx - _tlX0), Math.Abs(ny - _tlY0));
            if (mv > _tlMaxMove) _tlMaxMove = mv;
            if (!_tlDownSent)
            {
                if (_tlCandidate && _tlMaxMove > TouchLeftMoveTol)
                {
                    _tlCandidate = false;
                    Trace?.Invoke("单指按住候选：位移超过容差，取消（仍是普通移动光标）");
                }
                if (_tlCandidate && now - _tlStartMs >= TouchLeftDelayMs())
                    InjectTouchLeftDown(now);
            }
        }

        /// <summary>定时器驱动：手指静止时部分触控板不再持续上报，需要在这里按时触发按住，并处理超时释放。</summary>
        private void TickTouchLeft(long now)
        {
            if (!S.Enabled || !S.TouchLeftHold)
            {
                if (_tlTracking || _tlDownSent)
                {
                    ReleaseTouchLeftDown(!S.Enabled ? "总开关关闭" : "功能关闭", true);
                    _tlBlock = true;
                }
                return;
            }
            if (!_tlTracking)
            {
                if (_tlDownSent) { ReleaseTouchLeftDown("状态复位", true); _tlBlock = true; }
                return;
            }
            if (!_tlDownSent && _tlCandidate)
            {
                if (now - _tlStartMs >= TouchLeftDelayMs()) InjectTouchLeftDown(now);
            }
            else if (_tlDownSent && now - _tlLastReportMs > TouchLeftStaleMs)
            {
                ReleaseTouchLeftDown("无报文超时", true);
                _tlBlock = true;
            }
        }

        /// <summary>没有报文时由界面定时器驱动，用来发现抬手。</summary>
        public void Tick()
        {
            long now = Now();
            TryFirePendingDouble(now);
            CheckMouseRelayTimeout(now);
            TickTouchLeft(now);
            if (AbsoluteTouchMode.On) AbsoluteTouchMode.Tick(now, S, DryRun);
            if (NumpadMode.On) NumpadMode.Tick(now, S, DryRun);
            if (RadialMenuMode.Tick(now, S, DryRun))
            {
                if (_down) Reset();
            }
            if (VideoMode.On) VideoMode.Tick(now, DryRun);
            if (now - _lastSampleMs <= 80) return;
            if (_twoActive) FinishTwo(_lastSampleMs);
            if (_threeDragging) EndThreeDrag(allowRelay: true, liftMs: _lastSampleMs);
            if (_threeActive) FinishThree(_lastSampleMs);
            if (_down) EndGesture(_lastSampleMs);
            if (_dragging) EndDrag(allowRelay: true, liftMs: _lastSampleMs);
            CheckMouseRelayTimeout(now);
            _fiveActive = false;
            _fiveDragLocked = false;
            if (_multi) { _multi = false; Trace?.Invoke("多指结束（无报文），恢复边缘判定"); }
        }

        /// <summary>识别并剔除“手掌”触点：起点在手掌区、且静止超过 150ms。</summary>
        private List<Contact> ApplyPalmGuard(List<Contact> all, int maxX, int maxY, long now, ref int ccEff)
        {
            if (!PalmGuardOn() || all == null) { _palm.Clear(); return all; }

            // 每帧都 new 一遍集合会在 125Hz 上白烧 GC：改成复用
            var seen = _palmSeen;
            seen.Clear();
            foreach (var c in all)
            {
                seen.Add(c.Id);
                double nx = c.X / Math.Max(1, maxX);
                double ny = c.Y / Math.Max(1, maxY);

                PalmTrack t;
                if (!_palm.TryGetValue(c.Id, out t))
                {
                    t = new PalmTrack();
                    _palm[c.Id] = t;

                    // 常驻防误触区（右下角或自定义防误触区）：起手就判手掌，不等静止、也不因移动而撤销
                    if (InPalmZone(nx, ny))
                    {
                        t.Palm = true;
                        Reset();
                        Trace?.Invoke("防误触：触点 " + c.Id + " 起手在防误触区，常驻忽略");
                    }
                }
            }

            var gone = _palmGone;
            gone.Clear();
            foreach (var kv in _palm) if (!seen.Contains(kv.Key)) gone.Add(kv.Key);
            foreach (var g in gone) _palm.Remove(g);

            int palms = 0;
            foreach (var c in all)
            {
                PalmTrack t;
                if (_palm.TryGetValue(c.Id, out t) && t.Palm) palms++;
            }
            if (palms == 0) return all;

            ccEff = Math.Max(0, ccEff - palms);
            var kept = _palmKept;
            kept.Clear();
            foreach (var c in all)
            {
                PalmTrack t;
                if (_palm.TryGetValue(c.Id, out t) && t.Palm) continue;
                kept.Add(c);
            }
            // 当板上全部触点都落在防误触区内（没有其它正常手指在操作）时，按开关决定是否同步拦截系统原生光标移动与点击
            if (!DryRun && PalmBlockPointerOn() && kept.Count == 0)
            {
                ClickSuppressor.FreezePointer(120);
            }
            return kept;
        }

        public void OnSample(List<Contact> contacts, int cc, int maxX, int maxY)
        {
            long now = Now();
            CheckMouseRelayTimeout(now);

            // 先把本帧触点数交给点击音判定（0 = 手已离开）。与后面要不要做手势无关：
            // 点按是系统驱动合成成鼠标点击的，只有在钩子里认出「一次真实轻点」才发声，
            // 手指一直搭在板上或纯鼠标点击都不响。空帧必须也传，否则看不到「抬手」。
            int rawCount = contacts == null ? 0 : contacts.Count;
            // 防误触区内的触点（手掌/误触）不参与点击音判定：否则用物理鼠标时手搭在防误触区，
            // 会被当成「触摸板正按着」从而给鼠标点击配一声触摸板点击音。
            int clickCount = rawCount;
            if (rawCount > 0 && PalmGuardOn())
            {
                clickCount = 0;
                for (int i = 0; i < contacts.Count; i++)
                {
                    var cc0 = contacts[i];
                    double pxN = cc0.X / Math.Max(1, maxX);
                    double pyN = cc0.Y / Math.Max(1, maxY);
                    if (!InPalmZone(pxN, pyN)) clickCount++;
                }
            }
            ClickSound.OnTouchFrame(now, clickCount);
            if (!DryRun && clickCount > 0 && (S.SoundFeedback || ClickSound.Enabled)) SoundFx.TouchWake();

            // 全屏绝对触控模式（实验性）：最高优先级独占接管（与数字小键盘、圆盘互斥）
            if (AbsoluteTouchMode.On)
            {
                CancelTouchLeft("全屏触控接管", now, cc > 0);
                if (!S.Enabled)
                {
                    AbsoluteTouchMode.Set(false, "总开关关闭", DryRun);
                    return;
                }
                if (_down || _fiveActive || _threeActive) Reset();
                if (_dragging) EndDrag();
                if (_threeDragging) EndThreeDrag();
                FlushMouseRelay("全屏触控接管");
                _lastSampleMs = now;
                AbsoluteTouchMode.HandleSample(contacts, cc, maxX, maxY, now, S, DryRun);
                return;
            }

            // 数字小键盘模式：最高优先级拦截（高于圆盘、视频模式与边缘手势，且不受右下角 PalmGuard 与自身按键 TypingGuard 干扰）
            if (NumpadMode.On)
            {
                CancelTouchLeft("数字小键盘接管", now, cc > 0);
                if (!S.Enabled)
                {
                    NumpadMode.Set(false);
                    return;
                }
                if (_down || _fiveActive || _threeActive) Reset();
                if (_dragging) EndDrag();
                if (_threeDragging) EndThreeDrag();
                FlushMouseRelay("数字小键盘接管");
                _lastSampleMs = now;
                NumpadMode.HandleSample(contacts, cc, maxX, maxY, now, S, DryRun);
                return;
            }

            // 圆盘菜单（已呼出态）：次高优先级完整接管，不受防误触与打字暂停打断
            if (RadialMenuMode.Active)
            {
                CancelTouchLeft("圆盘菜单接管", now, cc > 0);
                if (!S.Enabled)
                {
                    RadialMenuMode.Close("总开关关闭");
                    return;
                }
                if (_down || _fiveActive || _threeActive) Reset();
                if (_dragging) EndDrag();
                if (_threeDragging) EndThreeDrag();
                FlushMouseRelay("圆盘菜单接管");
                _lastSampleMs = now;
                RadialMenuMode.HandleSample(contacts, cc, maxX, maxY, now, S, DryRun);
                return;
            }

            // 打字期间整体暂停：全板都可能被手掌碰到，此时不接受任何新手势
            if (S.TypingGuard && S.TypingPauseAll && now - _lastKeyMs < S.TypingQuietMs)
            {
                CancelTouchLeft("打字暂停", now, cc > 0);
                if (_down || _fiveActive || _threeActive) Reset();
                if (_dragging) EndDrag();
                if (_threeDragging) CancelThreeDrag();
                FlushMouseRelay("打字暂停");
                _fiveActive = false;
                _threeActive = false;
                _threeX.Clear(); _threeY.Clear();
                return;
            }

            int ccEff = cc;
            var active = ApplyPalmGuard(contacts, maxX, maxY, now, ref ccEff);
            contacts = active;

            int n = contacts == null ? 0 : contacts.Count;

            if (!S.Enabled)
            {
                CancelTouchLeft("总开关关闭", now, n > 0);
                if (_down) EndGesture(now);
                EndDrag();
                if (_threeDragging) CancelThreeDrag();
                if (!DryRun) MouseAction.ReleaseHeld();
                FlushMouseRelay("总开关关闭");
                _fiveActive = false;
                _threeActive = false;
                _threeX.Clear(); _threeY.Clear();
                return;
            }

            if (_down && now - _lastSampleMs > 80) EndGesture(_lastSampleMs);
            _lastSampleMs = now;
            UpdateTouchLeft(contacts, n, maxX, maxY, now);

            // 抬手接力保持态：等待同指重新落板续拖，或超时/其它触点打断时松开按键
            if (_mouseRelayButton != 0)
            {
                if (n == 0)
                {
                    _mouseRelayOtherAtMs = 0;
                    return;
                }
                if (_mouseRelayFingers == 5 && n >= 5)
                {
                    ResumeFiveMouseRelay(contacts, maxX, maxY, now);
                    return;
                }
                if (_mouseRelayFingers == 3 && n == 3 && ccEff == 3)
                {
                    ResumeThreeMouseRelay(contacts, maxX, maxY, now);
                    return;
                }
                double rnx = contacts[0].X / Math.Max(1, maxX);
                double rny = contacts[0].Y / Math.Max(1, maxY);
                if (_mouseRelayOtherAtMs == 0)
                {
                    _mouseRelayOtherAtMs = now;
                    _mouseRelayOtherX0 = rnx;
                    _mouseRelayOtherY0 = rny;
                    return;
                }
                if (now - _mouseRelayOtherAtMs <= MouseRelayGraceMs
                    && Math.Max(Math.Abs(rnx - _mouseRelayOtherX0), Math.Abs(rny - _mouseRelayOtherY0)) < MouseRelayBreakDist)
                {
                    return;
                }
                FlushMouseRelay("其它触点打断");
            }

            // 圆盘菜单触发监测（底边缘中段单指长按 / 第二指零等待快开）
            if (RadialMenuMode.HandleSample(contacts, ccEff, maxX, maxY, now, S, DryRun))
            {
                CancelTouchLeft("圆盘菜单接管", now, n > 0);
                if (_down || _fiveActive || _threeActive) Reset();
                if (_twoActive) { _twoActive = false; _twoX.Clear(); _twoY.Clear(); }
                return;
            }

            // 双指/三指轨迹：手一离开就结算（必须放在 n==0 提前返回之前）
            if (_twoActive && n != 2) FinishTwo(now);

            // 三指拖动/缩放中抬起一两根手指：仿 ThreeFingerDrag，用剩下手指继续拖动，全部抬离才结束。
            // 启用了「手指切换触发调整大小」时（仅窗口拖动模式），即使用户没开抬指续拖，也要先接管剩余手指直到延迟判定。
            if (_threeDragging && n > 0 && n < 3
                && (S.ThreeFingerLiftContinue
                    || (_threeMouseButton == 0 && (_threeResize != null || FingerResizeArmed(n)))))
            {
                if (ContinueThreeDragResidual(contacts, maxX, maxY, now)) return;
            }

            // 三指期间短暂丢指（掉到 1~2 指、<50ms）：保持序列不中断，轨迹和拖动都不收。
            // 注意 n==3 是正常帧，必须继续往下走喂给 HandleThree。
            if (_threeActive && n > 0 && n != 3 && n < 4 && now - _lastThreeMs <= 50)
            {
                return;
            }

            // 切到四指以上：视为误操作，丢弃本次三指轨迹与拖动（不结算、不触发动作）
            if (n >= 4)
            {
                if (_threeDragging) CancelThreeDrag();
                if (_threeActive)
                {
                    _threeActive = false;
                    _threeX.Clear(); _threeY.Clear();
                    _threeStrokeInvalid = true;
                }
            }
            // 真抬手 / 丢指超窗：先收拖动再结算轨迹（真抬手时允许进入抬手接力窗口）
            else if (n != 3)
            {
                if (_threeDragging) EndThreeDrag(allowRelay: n == 0, liftMs: now);
                if (_threeActive) FinishThree(now);
            }

            if (n == 0)
            {
                if (VideoMode.On) VideoMode.TryHandleMulti(contacts, ccEff, maxX, maxY, now, S, DryRun);
                if (_down) EndGesture(now);          // EndGesture 内部 Reset 会清 _multi
                EndDrag(allowRelay: true, liftMs: now);   // 三指拖动的接力已在上方 n!=3 分支处理
                _fiveActive = false;
                _fiveDragLocked = false;
                _pinchFired = false;
                _fiveAtMs = 0;
                _threeDragLocked = false;
                _threeAtMs = 0;
                _threeFired = false;
                _threePinchFired = false;
                if (_multi) { _multi = false; Trace?.Invoke("多指结束，恢复边缘判定"); }
                return;
            }

            // 五指手势（拖动 / 捏合）：不属于边缘手势，单独处理
            if (n >= 5)
            {
                if (_threeDragging) CancelThreeDrag();
                _threeActive = false;
                _threeDragLocked = false;
                _threeFired = false;
                _threePinchFired = false;
                _lastFiveMs = now;
                HandleFive(contacts, maxX, maxY);
                return;
            }

            // 五指序列中短暂丢指（<80ms）：保持序列，别把捏合拦腰截断
            if (_fiveActive && now - _lastFiveMs <= 80)
            {
                Trace?.Invoke("五指：短暂丢指，保持序列");
                return;
            }

            _fiveActive = false;
            _fiveDragLocked = false;
            _pinchFired = false;
            _fiveAtMs = 0;
            if (_dragging) EndDrag();

            // 视频模式多指接管：双指长按 2×、双指捏合全屏、三指左右滑切集
            if (VideoMode.On && (n == 2 || n == 3) && VideoMode.TryHandleMulti(contacts, ccEff, maxX, maxY, now, S, DryRun))
            {
                _twoActive = false;
                _twoX.Clear();
                _twoY.Clear();
                if (_armed) Reset();
                _multi = true;
                return;
            }

            // 三指：记质心路径（抬手按模板匹配，PAD.*3 / stroke3.* 独立槽位），
            // 拖动/捏合实时判定在 HandleThree 内部与轨迹仲裁共存
            if (n == 3 && ccEff == 3) HandleThree(contacts, maxX, maxY, now);

            // 两指一起画 L / X / 圈：先记轨迹
            if (n == 2 && ccEff == 2) HandleTwo(contacts, maxX, maxY, now);

            if (n >= 2 || ccEff >= 2)
            {
                if (_armed) Notify?.Invoke("多指，取消");
                bool wasMulti = _multi;
                Reset();
                _multi = true;
                if (!wasMulti) Trace?.Invoke("多指：暂停边缘判定");
                return;
            }
            if (_multi) return;

            double nx = contacts[0].X / Math.Max(1, maxX);
            double ny = contacts[0].Y / Math.Max(1, maxY);

            if (!_down)
            {
                _down = true;
                _downAtMs = now;
                string corner = HitCorner(nx, ny);
                if (VideoMode.On && corner != null)
                {
                    // 视频模式四角是独立的双击触发区（全屏/退出/上集/下集），不再同时算作左/右/顶/底边缘的起手：
                    // 否则角落在两条边缘带交界处，轻点/双击时手指稍有一点竖向滚动就会被当成亮度/音量/进度/倍速滑动
                    _edge = corner;
                    _tapZone = corner;
                }
                else
                {
                    _edge = HitEdge(nx, ny);
                    _tapZone = corner ?? _edge;     // 角落优先：角落既是两块边缘的交界，也是独立触发区
                }
                if (_edge == null && VideoMode.On && S.VideoImmersive)
                {
                    _edge = "PAD";
                    _tapZone = "PAD";
                }
                Trace?.Invoke("按下 (" + Math.Round(nx * maxX) + "," + Math.Round(ny * maxY) + ") 区域="
                              + ZoneName(_tapZone) + " 带内=" + (_edge != null));
                if (_edge == null) { _multi = true; return; }
                _armed = true;
                _latched = false;
                _moved = false;
                _steps = 0;

                if (VideoMode.On) VideoMode.BeginEdge(_edge, nx, ny, now, DryRun, S.VideoPlayerPreset);

                // 该边缘绑定了双击动作（或处于视频模式）时，短暂屏蔽系统“点按即点击”合成的那次点击
                bool videoTap = VideoMode.On;
                if (S.SuppressEdgeTapClick && (videoTap || HasAction(_tapZone + ".tap2")))
                {
                    // 该区域还配了三击时，窗口要覆盖到三击，否则第三次轻点的系统点击会漏出去
                    int win = DoubleTapMs + (!videoTap && HasAction(_tapZone + ".tap3") ? TripleTapMs : 0) + 300;
                    ClickSuppressor.Arm(win);
                }
                _sx = nx; _sy = ny;
                _rx0 = contacts[0].X; _ry0 = contacts[0].Y;
                _rx = _rx0; _ry = _ry0;
                if (S.FreezeCursor || (VideoMode.On && _edge == "PAD")) Freeze();
                Notify?.Invoke("起手 " + EdgeName(_edge));
                return;
            }

            if (!_armed) return;

            if (_frozen && !DryRun && S.FreezeCursor) ClickSuppressor.FreezePointer(160);

            _rx = contacts[0].X; _ry = contacts[0].Y;

            bool movedAway = Math.Abs(nx - _sx) > MoveTol || Math.Abs(ny - _sy) > MoveTol;
            // 角落起手（两种模式通用）：手指仍在原角落区内的小幅滚动/抖动仍算轻点，只有移出该角落才算滑动，
            // 否则四角落在两条边缘带交界处，轻点/双击时稍有一点滚动就会被判成边缘滑动而打断双击
            if (movedAway && IsCornerZone(_tapZone))
                movedAway = HitCorner(nx, ny) != _tapZone;
            if (movedAway)
            {
                if (!_moved && S.SuppressEdgeTapClick) ClickSuppressor.Disarm();   // 变成滑动，不再需要屏蔽点击
                _moved = true;
            }

            if (VideoMode.On)
            {
                if (VideoMode.HandleEdgeDrag(_edge, nx, ny, maxX, maxY, now, S, DryRun))
                {
                    _latched = true;
                    _fires++;
                }
                return;
            }

            double dx = (nx - _sx) * maxX;
            double dy = (ny - _sy) * maxY;

            // 非视频模式的角落按在两条边缘带交界上：旧行为是“角落里起手滑动仍走边缘”，
            // 但轻点/双击的原地滚动不能立刻触发音量/亮度/滚动——先当作轻点候选，
            // 走够 CornerSlideGuard 才解锁为边缘滑动（解锁后按完整位移结算，与旧行为一致）
            if (IsCornerZone(_tapZone) && !IsCornerZone(_edge) && !_cornerSlideStarted)
            {
                if (Math.Abs(nx - _sx) <= CornerSlideGuard && Math.Abs(ny - _sy) <= CornerSlideGuard) return;
                _cornerSlideStarted = true;
                _moved = true;   // 已明确是滑动，抬手不再按轻点结算
            }

            if (_edge == "L" || _edge == "R")
            {
                if (Math.Abs(dx) > Math.Abs(dy)) return;
                HandleAxis(_edge, dy, true);
            }
            else
            {
                if (Math.Abs(dy) > Math.Abs(dx)) return;
                HandleAxis(_edge, dx, false);
            }
        }

        /// <summary>双指轨迹：记两指中点的路径。同时盯着两指间距，变化大的算捏合、不参与轨迹判定。</summary>
        private void HandleTwo(List<Contact> contacts, int maxX, int maxY, long now)
        {
            if (contacts.Count < 2) return;
            double x = (contacts[0].X + contacts[1].X) / 2;
            double y = (contacts[0].Y + contacts[1].Y) / 2;
            double sep = Math.Abs(contacts[0].X - contacts[1].X) + Math.Abs(contacts[0].Y - contacts[1].Y);

            if (!_twoActive)
            {
                _twoActive = true;
                _twoStartMs = now;
                _twoMaxX = maxX;
                _twoMaxY = maxY;
                _twoSep0 = Math.Max(1, sep);
                _twoSepMin = sep;
                _twoSepMax = sep;
                _twoX.Clear();
                _twoY.Clear();
            }

            if (sep < _twoSepMin) _twoSepMin = sep;
            if (sep > _twoSepMax) _twoSepMax = sep;
            if (_twoX.Count >= 400) return;
            _twoX.Add(x);
            _twoY.Add(y);
        }

        /// <summary>双指抬起（或换手）：判定轨迹并触发对应动作。</summary>
        private void FinishTwo(long now)
        {
            if (!_twoActive) return;
            _twoActive = false;

            int n = _twoX.Count;
            long dur = now - _twoStartMs;
            if (n < 10) { _twoX.Clear(); _twoY.Clear(); return; }

            bool pinchy = _twoSep0 > 1 && (_twoSepMax - _twoSepMin) / _twoSep0 > 0.6;
            var kind = pinchy ? Patterns.Kind.None : Patterns.Classify(_twoX, _twoY, _twoMaxX, _twoMaxY);

            // 模板匹配：内置 10 种形状 + 用户自录的模板。
            // 原来那套几何判定（L / X / 圈）保留做兜底，老配置不会因为打分阈值变动而突然失效。
            StrokeMatch sm = null;
            if (S.StrokeEnabled && !pinchy)
            {
                var templates = new List<StrokeTemplate>(StrokeMatcher.BuiltIn());
                if (S.StrokeTemplates != null) templates.AddRange(S.StrokeTemplates);
                sm = StrokeMatcher.Match(_twoX, _twoY, _twoMaxX, _twoMaxY,
                                         templates, S.StrokeMinScore, S.StrokeMinGap);
            }

            string label = sm != null && sm.Template != null ? "画 " + sm.Template.Name : KindName(kind);

            // 普通双指滚动每划一次就是一条“未识别”，日志会被刷满：未识别的限流到 2 秒一条
            bool log = label != "未识别" || now - _lastTwoTraceMs >= 2000;
            if (log && label == "未识别") _lastTwoTraceMs = now;
            if (log)
                Trace?.Invoke("双指轨迹：点 " + n + " 时长 " + dur + "ms 间距变化 "
                              + (_twoSep0 > 1 ? ((_twoSepMax - _twoSepMin) / _twoSep0).ToString("0.00") : "?")
                              + " → " + label
                              + (sm != null && sm.Template != null
                                 ? "（模板 " + sm.Score.ToString("0.0") + " 次优差 " + sm.Gap.ToString("0.0") + "）" : ""));
            _twoX.Clear();
            _twoY.Clear();

            if (sm != null && sm.Template != null)
            {
                var t = sm.Template;
                Notify?.Invoke(label);
                if (t.Action != null && t.Action.Kind != "none") Run(t.Action);
                else Fire(StrokeKey(t.Id));
                return;
            }

            if (kind == Patterns.Kind.None) return;
            Notify?.Invoke("双指" + KindName(kind));
            Fire(kind == Patterns.Kind.L ? "PAD.l" : kind == Patterns.Kind.X ? "PAD.x" : "PAD.circle");
        }

        /// <summary>模板 id → 配置槽位。内置形状沿用原来的 PAD.*，自录模板用 stroke.*。</summary>
        internal static string StrokeKey(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            return id.StartsWith("user.", StringComparison.Ordinal) ? "stroke." + id : "PAD." + id;
        }

        private static string KindName(Patterns.Kind k)
        {
            if (k == Patterns.Kind.L) return "画 L";
            if (k == Patterns.Kind.X) return "画 X";
            if (k == Patterns.Kind.Circle) return "画圈";
            return "未识别";
        }

        private void HandleFive(List<Contact> contacts, int maxX, int maxY)
        {
            long nowMs = Now();
            int n = contacts.Count;

            double cx = 0, cy = 0;
            foreach (var c in contacts) { cx += c.X / Math.Max(1, maxX); cy += c.Y / Math.Max(1, maxY); }
            cx /= n;
            cy /= n;

            double spread = 0;
            foreach (var c in contacts)
            {
                double dx = c.X / Math.Max(1, maxX) - cx;
                double dy = c.Y / Math.Max(1, maxY) - cy;
                spread += Math.Sqrt(dx * dx + dy * dy);
            }
            spread /= n;

            if (!_fiveActive)
            {
                _fiveActive = true;
                _fiveDragLocked = false;
                _fiveAtMs = nowMs;
                _spread0 = spread;
                _c0x = cx;
                _c0y = cy;
                _fiveMaxDrift = 0;
                _pinchFired = false;
                Trace?.Invoke("五指：起手 间距=" + spread.ToString("0.000"));
                return;
            }

            double ratio = _spread0 > MinSpread ? spread / _spread0 : 1.0;
            double spreadDelta = Math.Abs(spread - _spread0);
            double drift = Math.Max(Math.Abs(cx - _c0x), Math.Abs(cy - _c0y));
            if (drift > _fiveMaxDrift) _fiveMaxDrift = drift;

            // 一旦进入实际平移拖动（质心偏移超限或拖动后产生位移），全程锁定为拖动，禁止再触发捏合
            if (_fiveMaxDrift >= PinchMaxDrift
                || (_dragging && Math.Max(Math.Abs(cx - _dragCx), Math.Abs(cy - _dragCy)) >= DragLockDrift))
                _fiveDragLocked = true;

            // 捏合 = 未进入拖动锁定 + 间距绝对/相对变化都够大 + 捏合形变主导质心平移 + 冷却窗外
            if (!_pinchFired && !_fiveDragLocked && _spread0 > MinSpread
                && (nowMs - _lastPinchFireMs >= PinchCooldownMs)
                && _fiveMaxDrift < PinchMaxDrift
                && spreadDelta >= MinPinchDelta
                && drift <= spreadDelta * 0.9)
            {
                if (ratio <= PinchInRatio && HasAction("PAD.pinchin")) { FirePinch("PAD.pinchin", "向内", ratio); return; }
                if (ratio >= PinchOutRatio && HasAction("PAD.pinchout")) { FirePinch("PAD.pinchout", "向外", ratio); return; }
            }
            if (_pinchFired) return;

            var spec = S.Get("PAD.drag");
            if (!_dragging)
            {
                if ((spec.Kind != "windowdrag" && spec.Kind != "mousedrag" && spec.Kind != "middledrag") || !spec.Enabled) { _multi = true; Trace?.Invoke("五指：拖动动作未启用，忽略"); return; }

                // 若同时绑了五指捏合且当前明显处于捏合形变（间距变化主导平移），暂缓进入拖动抓取
                if ((HasAction("PAD.pinchin") || HasAction("PAD.pinchout"))
                    && spreadDelta >= MinPinchDelta * 0.5 && drift <= spreadDelta * 0.9)
                    return;

                // 稳定门槛：五指必须先落稳 DragArmMs，期间不跟手。
                // 这样"手指陆续落下"的时间窗里没有位移，系统不会把它解读成三指滑动手势。
                // 按住调整键（缩放意图明确）时跳过等待，直接把首帧质心当基准，起手立刻跟手。
                bool fiveResizeHeld = spec.Kind == "windowdrag" && ResizeKeyHeld();
                if (!fiveResizeHeld && nowMs - _fiveAtMs < DragArmMs) return;

                Reset();   // 结束可能正在进行的边缘手势

                if (spec.Kind == "mousedrag" || spec.Kind == "middledrag")
                {
                    int x, y;
                    if (!Target.TryGetCursor(out x, out y)) return;
                    bool isMid = spec.Kind == "middledrag";
                    _dragging = true;
                    _dragMouseButton = isMid ? 2 : 1;
                    _dragHwnd = IntPtr.Zero;
                    _dragX0 = x;
                    _dragY0 = y;
                    _dragCx = cx;
                    _dragCy = cy;
                    _dragResize = null;
                    BeginMouseDragMotion(x, y, cx, cy, nowMs);
                    if (isMid) Target.MiddleMouseDown();
                    else Target.MouseDown();
                    string label = isMid ? "五指中键拖拽" : "五指左键拖拽";
                    Notify?.Invoke(label);
                    Trace?.Invoke(label + "开始 起点=(" + x + "," + y + ")");
                    return;
                }

                IntPtr h;
                int wx, wy;
                if (!Target.TryCapture(out h, out wx, out wy))
                {
                    _multi = true;
                    Trace?.Invoke("五指拖动：光标下没有可拖动窗口");
                    return;
                }

                _dragging = true;
                _dragMouseButton = 0;
                _dragHwnd = h;
                _dragX0 = wx;
                _dragY0 = wy;
                double dragCx = fiveResizeHeld ? _c0x : cx;
                double dragCy = fiveResizeHeld ? _c0y : cy;
                _dragCx = dragCx;
                _dragCy = dragCy;
                _dragResize = TryBeginWindowResize(h, dragCx, dragCy);

                // 缩放模式不移动指针；拖动模式保持指针跟随窗口（边缘手势仍原地冻结，两边互不影响）
                if (_dragResize == null) BeginDragCursor(h);
                string title = SystemWindowTarget.TitleOf(h);
                if (_dragResize != null)
                {
                    Notify?.Invoke("五指调整窗口：" + title);
                    Trace?.Invoke("五指窗口缩放开始 窗口=" + title + " 区域=" + _dragResize.Edges + " 起点=(" + wx + "," + wy + ")");
                }
                else
                {
                    Notify?.Invoke("五指拖动：" + title);
                    Trace?.Invoke("五指拖动开始 窗口=" + title + " 起点=(" + wx + "," + wy + ")");
                }
                return;
            }

            if (_dragMouseButton != 0)
            {
                StepMouseDragMotion(cx, cy, nowMs);
                return;
            }

            if (_dragResize != null)
            {
                StepWindowResize(_dragResize, _dragHwnd, cx, cy);
                return;
            }

            int mdx = (int)Math.Round((cx - _dragCx) * Target.ScreenWidth * PointerGain);
            int mdy = (int)Math.Round((cy - _dragCy) * Target.ScreenHeight * PointerGain);
            int dragToX = _dragX0 + mdx, dragToY = _dragY0 + mdy;
            ResizeTelemetry.MarkMoveFrame();
            Target.Move(_dragHwnd, dragToX, dragToY);
            // 窗口挪到哪，指针就跟到哪（保持抓取时指针在窗口内的相对位置）
            // 用目标位置算指针，不等后台线程把窗口挪完，指针不会比窗口慢一拍
            FollowDragCursor(_dragHwnd, dragToX, dragToY);
        }

        /// <summary>
        /// 三指手势融合版：v1.1.0 原版的拖动/捏合（实时判定）+ 三指质心轨迹（抬手按 StrokeMatcher 匹配）。
        /// 共存规则：捏合（形变主导）与轨迹天然兼容，命中后本次轨迹作废；
        /// 拖动（质心平移实时接管窗口/鼠标）与画形状物理互斥，只在没绑任何三指轨迹时激活
        /// （绑定仲裁：绑了 PAD.*3 / stroke3.* 任一动作，三指移动就只走轨迹+捏合）。
        /// </summary>
        private void HandleThree(List<Contact> contacts, int maxX, int maxY, long nowMs)
        {
            int n = contacts.Count;
            if (n < 3) return;
            _lastThreeMs = nowMs;

            // 质心：设备坐标（轨迹用）+ 归一化（捏合/拖动判定用）
            double cx = 0, cy = 0, cxN = 0, cyN = 0;
            for (int i = 0; i < n; i++)
            {
                cx += contacts[i].X;
                cy += contacts[i].Y;
                cxN += contacts[i].X / Math.Max(1, maxX);
                cyN += contacts[i].Y / Math.Max(1, maxY);
            }
            cx /= n; cy /= n;
            cxN /= n; cyN /= n;

            // 三指抬指续拖期间换回三指：质心会跳变，先把拖动基准重定位到当前质心，避免窗口/指针跳动
            if (_threeDragging && _threeDragFingers != n)
            {
                _threeDragFingers = n;
                RebaseThreeDrag(cxN, cyN, nowMs);
            }

            double spread = 0;
            foreach (var c in contacts)
            {
                double sdx = c.X / Math.Max(1, maxX) - cxN;
                double sdy = c.Y / Math.Max(1, maxY) - cyN;
                spread += Math.Sqrt(sdx * sdx + sdy * sdy);
            }
            spread /= n;

            if (!_threeActive)
            {
                _threeActive = true;
                _threeStartMs = nowMs;
                _threeAtMs = nowMs;
                _threeMaxX = maxX;
                _threeMaxY = maxY;
                _threeX.Clear();
                _threeY.Clear();
                _threeDragLocked = false;
                _threeSpread0 = spread;
                _threeC0x = cxN;
                _threeC0y = cyN;
                _threeMaxDrift = 0;
                _threeCx = cxN;
                _threeCy = cyN;
                _threePinchFired = false;
                _threeFired = false;
                _threeStrokeInvalid = false;
                if (_armed) Reset();
                _multi = true;
                Trace?.Invoke("三指：起手 间距=" + spread.ToString("0.000"));
                return;
            }

            // 轨迹记录（设备坐标；捏合/拖动命中后作废，不再记录）
            if (!_threeStrokeInvalid && _threeX.Count < 400)
            {
                _threeX.Add(cx);
                _threeY.Add(cy);
            }

            double ratio = _threeSpread0 > MinSpread ? spread / _threeSpread0 : 1.0;
            double spreadDelta = Math.Abs(spread - _threeSpread0);
            double drift = Math.Max(Math.Abs(cxN - _threeC0x), Math.Abs(cyN - _threeC0y));
            if (drift > _threeMaxDrift) _threeMaxDrift = drift;

            // 一旦进入实际平移拖动（质心偏移超限或拖动后产生位移），全程锁定为拖动，禁止再触发捏合
            if (_threeMaxDrift >= PinchMaxDrift
                || (_threeDragging && Math.Max(Math.Abs(cxN - _threeCx), Math.Abs(cyN - _threeCy)) >= DragLockDrift))
                _threeDragLocked = true;

            // 三指捏合 = 未进入拖动锁定 + 间距绝对/相对变化都够大 + 捏合形变主导质心平移 + 冷却窗外
            if (!_threePinchFired && !_threeDragLocked && _threeSpread0 > MinSpread
                && (nowMs - _lastPinchFireMs >= PinchCooldownMs)
                && _threeMaxDrift < PinchMaxDrift
                && spreadDelta >= MinPinchDelta
                && drift <= spreadDelta * 0.9)
            {
                if (ratio <= PinchInRatio && HasAction("PAD.pinchin3"))
                {
                    FireThreePinch("PAD.pinchin3", "向内", ratio);
                    return;
                }
                if (ratio >= PinchOutRatio && HasAction("PAD.pinchout3"))
                {
                    FireThreePinch("PAD.pinchout3", "向外", ratio);
                    return;
                }
            }
            if (_threePinchFired) return;

            // 拖动：只在没绑任何三指轨迹时激活（绑定仲裁，避免与画形状物理冲突）
            var spec = S.Get("PAD.drag3");
            bool dragArmed = spec != null && spec.Enabled && spec.Kind != "none" && !HasAnyThreeStroke();
            if (!dragArmed) return;

            bool resizeHeld = !_threeDragging && ResizeKeyHeld();
            if (!_threeDragging && !_threeFired && nowMs - _threeAtMs < ThreeArmMs && !resizeHeld) return;

            // 若同时绑了三指捏合且当前明显处于捏合形变（间距变化主导平移），暂缓进入拖动抓取
            if (!_threeDragging && (HasAction("PAD.pinchin3") || HasAction("PAD.pinchout3"))
                && spreadDelta >= MinPinchDelta * 0.5 && drift <= spreadDelta * 0.9)
                return;

            if (spec.Kind == "windowdrag")
            {
                if (!_threeDragging)
                {
                    Reset();
                    IntPtr h;
                    int wx, wy;
                    if (!Target.TryCapture(out h, out wx, out wy))
                    {
                        _multi = true;
                        _threeFired = true;
                        _threeStrokeInvalid = true;
                        Trace?.Invoke("三指拖动：光标下没有可拖动窗口");
                        return;
                    }
                    _threeDragging = true;
                    _threeMouseButton = 0;
                    _threeHwnd = h;
                    _threeX0 = wx;
                    _threeY0 = wy;
                    // 按住调整键进入缩放时不等稳定门槛，直接把首帧质心当基准，起手第一段位移就生效
                    double ax = resizeHeld ? _threeC0x : cxN;
                    double ay = resizeHeld ? _threeC0y : cyN;
                    _threeCx = ax;
                    _threeCy = ay;
                    _threeDragFingers = 3;
                    _threeStillAtMs = 0;
                    _threeResize = TryBeginWindowResize(h, ax, ay);
                    // 缩放模式不移动指针；拖动模式保持指针跟随窗口（边缘手势仍原地冻结，两边互不影响）
                    if (_threeResize == null) BeginDragCursor(h);
                    string title = SystemWindowTarget.TitleOf(h);
                    if (_threeResize != null)
                    {
                        Notify?.Invoke("三指调整窗口：" + title);
                        Trace?.Invoke("三指窗口缩放开始 窗口=" + title + " 区域=" + _threeResize.Edges + " 起点=(" + wx + "," + wy + ")");
                    }
                    else
                    {
                        Notify?.Invoke("三指拖动：" + title);
                        Trace?.Invoke("三指拖动开始 窗口=" + title + " 起点=(" + wx + "," + wy + ")");
                    }
                    return;
                }

                if (_threeResize != null)
                {
                    _threeStillAtMs = 0;
                    StepWindowResize(_threeResize, _threeHwnd, cxN, cyN);
                    return;
                }

                // 三指保持不动触发调整大小：三指拖动中停住（质心基本不动）达到设定时间后进入缩放。
                // 一旦有移动立即重置计时，避免正常拖动途中停顿一下就误进入缩放。
                if (_threeMouseButton == 0 && _threeHwnd != IntPtr.Zero && S.WindowDragResizeHoldStill)
                {
                    int holdMs = FingerResizeDelayMs(3);
                    if (_threeStillAtMs == 0)
                    {
                        _threeStillAtMs = nowMs;
                        _threeStillX = cxN;
                        _threeStillY = cyN;
                    }
                    else if (Math.Max(Math.Abs(cxN - _threeStillX), Math.Abs(cyN - _threeStillY)) >= ThreeStillMoveTol)
                    {
                        _threeStillAtMs = nowMs;
                        _threeStillX = cxN;
                        _threeStillY = cyN;
                    }
                    else if (nowMs - _threeStillAtMs >= holdMs)
                    {
                        EnterThreeFingerResize(_threeHwnd, cxN, cyN, 3, holdMs, "静止保持");
                        return;
                    }
                }

                int mdx = (int)Math.Round((cxN - _threeCx) * Target.ScreenWidth * PointerGain);
                int mdy = (int)Math.Round((cyN - _threeCy) * Target.ScreenHeight * PointerGain);
                int dragToX = _threeX0 + mdx, dragToY = _threeY0 + mdy;
                ResizeTelemetry.MarkMoveFrame();
                Target.Move(_threeHwnd, dragToX, dragToY);
                // 窗口挪到哪，指针就跟到哪（保持抓取时指针在窗口内的相对位置）
                FollowDragCursor(_threeHwnd, dragToX, dragToY);
                return;
            }

            if (spec.Kind == "mousedrag" || spec.Kind == "middledrag")
            {
                if (!_threeDragging)
                {
                    Reset();
                    int mx, my;
                    if (!Target.TryGetCursor(out mx, out my)) return;
                    bool isMid = spec.Kind == "middledrag";
                    _threeDragging = true;
                    _threeMouseButton = isMid ? 2 : 1;
                    _threeHwnd = IntPtr.Zero;
                    _threeX0 = mx;
                    _threeY0 = my;
                    _threeCx = cxN;
                    _threeCy = cyN;
                    _threeDragFingers = 3;
                    _threeResize = null;
                    BeginMouseDragMotion(mx, my, cxN, cyN, nowMs);
                    if (isMid) Target.MiddleMouseDown();
                    else Target.MouseDown();
                    string label = isMid ? "三指中键拖拽" : "三指左键拖拽";
                    Notify?.Invoke(label);
                    Trace?.Invoke(label + "开始 起点=(" + mx + "," + my + ")");
                    return;
                }

                StepMouseDragMotion(cxN, cyN, nowMs);
                return;
            }

            // 其它动作（快捷键/命令/系统动作等）：三指拖动超过一定距离触发一次
            if (_threeFired) return;
            double dx = cxN - _threeCx;
            double dy = cyN - _threeCy;
            if (Math.Sqrt(dx * dx + dy * dy) < ThreeTriggerDist) return;
            _threeFired = true;
            _threeStrokeInvalid = true;
            Trace?.Invoke("三指拖动触发 " + spec.Display);
            Fire("PAD.drag3");
        }

        /// <summary>有没有绑任何三指轨迹动作（内置五形状槽位或自录模板槽位）。有的话三指移动优先走轨迹，不进拖动。</summary>
        private bool HasAnyThreeStroke()
        {
            string[] keys = { "PAD.l3", "PAD.x3", "PAD.circle3", "PAD.z3", "PAD.s3" };
            foreach (var k in keys)
            {
                var a = S.Get(k);
                if (a != null && a.Enabled && a.Kind != "none") return true;
            }
            if (S.StrokeTemplates != null)
            {
                foreach (var t in S.StrokeTemplates)
                {
                    var a = S.Get("stroke3." + t.Id);
                    if (a != null && a.Enabled && a.Kind != "none") return true;
                }
            }
            return false;
        }

        /// <summary>三指抬起：判定轨迹并触发对应动作（PAD.l3 / x3 / circle3 / z3 / s3，自录模板用 stroke3.*）。
        /// 拖动/捏合命中后轨迹已作废，直接收尾。</summary>
        private void FinishThree(long now)
        {
            if (!_threeActive) return;
            _threeActive = false;

            if (_threeDragging || _threeStrokeInvalid || _threePinchFired || _threeFired)
            {
                _threeX.Clear();
                _threeY.Clear();
                return;
            }

            int n = _threeX.Count;
            long dur = now - _threeStartMs;
            if (n < 10) { _threeX.Clear(); _threeY.Clear(); return; }

            StrokeMatch sm = null;
            if (S.StrokeEnabled)
            {
                var templates = new List<StrokeTemplate>(StrokeMatcher.BuiltIn());
                if (S.StrokeTemplates != null) templates.AddRange(S.StrokeTemplates);
                sm = StrokeMatcher.Match(_threeX, _threeY, _threeMaxX, _threeMaxY,
                                         templates, S.StrokeMinScore, S.StrokeMinGap);
            }

            string label = sm != null && sm.Template != null ? "画 " + sm.Template.Name : "未识别";
            bool log = label != "未识别" || now - _lastThreeTraceMs >= 2000;
            if (log && label == "未识别") _lastThreeTraceMs = now;
            if (log)
                Trace?.Invoke("三指轨迹：点 " + n + " 时长 " + dur + "ms → " + label
                              + (sm != null && sm.Template != null
                                 ? "（模板 " + sm.Score.ToString("0.0") + " 次优差 " + sm.Gap.ToString("0.0") + "）" : ""));
            _threeX.Clear();
            _threeY.Clear();

            if (sm == null || sm.Template == null) return;
            var t = sm.Template;
            Notify?.Invoke("三指" + label);
            if (t.Action != null && t.Action.Kind != "none") Run(t.Action);
            else Fire(StrokeKey3(t.Id));
        }

        /// <summary>三指模板 id → 配置槽位。内置形状用 PAD.*3，自录模板用 stroke3.user.*。</summary>
        internal static string StrokeKey3(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            return id.StartsWith("user.", StringComparison.Ordinal) ? "stroke3." + id : "PAD." + id + "3";
        }

        private long _lastThreeTraceMs;

        private void FireThreePinch(string key, string name, double ratio)
        {
            _threePinchFired = true;
            _threeStrokeInvalid = true;
            _lastPinchFireMs = Now();
            CancelThreeDrag();
            Trace?.Invoke("三指" + name + "捏合 间距比=" + ratio.ToString("0.00"));
            Notify?.Invoke("三指" + name + "捏合");
            Fire(key);
        }

        private void CancelThreeDrag()
        {
            if (!_threeDragging) return;
            _threeDragging = false;
            _threeResize = null;
            _threeFingerResizeAtMs = 0;
            _threeStillAtMs = 0;
            _threeDragFingers = 0;
            if (_threeMouseButton != 0)
            {
                int btn = _threeMouseButton;
                _threeMouseButton = 0;
                if (btn == 2) Target.MiddleMouseUp(); else Target.MouseUp();
            }
            _threeHwnd = IntPtr.Zero;
            EndDragCursor();
            Trace?.Invoke("三指拖动取消");
        }

        public void EndThreeDrag(bool allowRelay = false, long liftMs = 0)
        {
            if (!_threeDragging) return;
            bool wasResizing = _threeResize != null;
            _threeDragging = false;
            _threeResize = null;
            _threeFingerResizeAtMs = 0;
            _threeStillAtMs = 0;
            _threeDragFingers = 0;
            if (_threeMouseButton != 0)
            {
                int btn = _threeMouseButton;
                _threeMouseButton = 0;
                EndDragCursor();
                if (allowRelay)
                {
                    EnterMouseRelay(btn, 3, liftMs > 0 ? liftMs : Now());
                    return;
                }
                if (btn == 2) Target.MiddleMouseUp(); else Target.MouseUp();
                Trace?.Invoke(btn == 2 ? "三指中键拖拽结束" : "三指左键拖拽结束");
                return;
            }

            // 拖动最后一帧是在后台线程应用的：先等它落地，吸附判定和指针落点才准
            if (!wasResizing && _threeHwnd != IntPtr.Zero) Target.FlushPlacement(_threeHwnd);

            if (!wasResizing && S.SnapEdges && _threeHwnd != IntPtr.Zero)
            {
                SnapZone zone = Target.EvaluateSnap(_threeHwnd);
                if (zone != SnapZone.None)
                {
                    Target.ApplySnap(_threeHwnd, zone);
                    string name = SystemWindowTarget.ZoneName(zone);
                    Notify?.Invoke("吸附：" + name);
                    Trace?.Invoke("吸附 " + name);
                }
            }

            // 吸附会改窗口的位置/尺寸：把指针重新落到吸附后的窗口里，抬手后仍能一眼找到它
            FinishDragCursor(_threeHwnd);

            _threeHwnd = IntPtr.Zero;
            Trace?.Invoke("三指拖动结束");
        }

        private void FirePinch(string key, string name, double ratio)
        {
            _pinchFired = true;
            _lastPinchFireMs = Now();
            CancelDrag();
            Trace?.Invoke("五指" + name + "捏合 间距比=" + ratio.ToString("0.00"));
            Notify?.Invoke("五指" + name + "捏合");
            Fire(key);
        }

        private void CancelDrag()
        {
            if (!_dragging) return;
            _dragging = false;
            _dragResize = null;
            if (_dragMouseButton != 0)
            {
                int btn = _dragMouseButton;
                _dragMouseButton = 0;
                if (btn == 2) Target.MiddleMouseUp(); else Target.MouseUp();
            }
            _dragHwnd = IntPtr.Zero;
            EndDragCursor();
            Trace?.Invoke("五指拖动取消（判定为捏合）");
        }

        public void EndDrag(bool allowRelay = false, long liftMs = 0)
        {
            if (!_dragging) return;
            bool wasResizing = _dragResize != null;
            _dragging = false;
            _dragResize = null;
            if (_dragMouseButton != 0)
            {
                int btn = _dragMouseButton;
                _dragMouseButton = 0;
                EndDragCursor();
                if (allowRelay)
                {
                    EnterMouseRelay(btn, 5, liftMs > 0 ? liftMs : Now());
                    return;
                }
                if (btn == 2) Target.MiddleMouseUp(); else Target.MouseUp();
                Trace?.Invoke(btn == 2 ? "五指中键拖拽结束" : "五指左键拖拽结束");
                return;
            }

            // 拖动最后一帧是在后台线程应用的：先等它落地，吸附判定和指针落点才准
            if (!wasResizing && _dragHwnd != IntPtr.Zero) Target.FlushPlacement(_dragHwnd);

            if (!wasResizing && S.SnapEdges && _dragHwnd != IntPtr.Zero)
            {
                SnapZone zone = Target.EvaluateSnap(_dragHwnd);
                if (zone != SnapZone.None)
                {
                    Target.ApplySnap(_dragHwnd, zone);
                    string name = SystemWindowTarget.ZoneName(zone);
                    Notify?.Invoke("吸附：" + name);
                    Trace?.Invoke("吸附 " + name);
                }
            }

            // 吸附会改窗口的位置/尺寸：把指针重新落到吸附后的窗口里，抬手后仍能一眼找到它
            FinishDragCursor(_dragHwnd);

            _dragHwnd = IntPtr.Zero;
            Trace?.Invoke("五指拖动结束");
        }

        /// <summary>
        /// 模拟鼠标拖拽的指针加速度倍率曲线（仿 Windows 精确触控板 / macOS 指针加速度）：
        /// normSpeed 为触控板归一化移动速度（板宽比例 / 秒）。
        /// 慢速微调保持低倍率（~0.55x~0.80x），中速自然跟手（~1.15x），快速划动平滑加速至最高 ~3.4x。
        /// </summary>
        internal static double CalcMouseDragAccel(double normSpeed)
        {
            if (normSpeed <= 0) return 0.55;
            return 0.55 + 2.85 * (1.0 - Math.Exp(-Math.Pow(normSpeed / 1.15, 1.35)));
        }

        private void BeginMouseDragMotion(int startX, int startY, double cx, double cy, long nowMs)
        {
            _dragCurX = startX;
            _dragCurY = startY;
            _dragLastCx = cx;
            _dragLastCy = cy;
            _dragLastMs = nowMs;
            _dragVelEma = 0;
        }

        private void ResumeMouseDragMotion(double cx, double cy, long nowMs)
        {
            _dragLastCx = cx;
            _dragLastCy = cy;
            _dragLastMs = nowMs;
            _dragVelEma = 0;
        }

        private void StepMouseDragMotion(double cx, double cy, long nowMs)
        {
            double dcx = cx - _dragLastCx;
            double dcy = cy - _dragLastCy;
            _dragLastCx = cx;
            _dragLastCy = cy;
            long rawDt = nowMs - _dragLastMs;
            _dragLastMs = nowMs;
            if (dcx == 0 && dcy == 0) return;

            double dtSec = Math.Max(4.0, Math.Min(80.0, rawDt > 0 ? rawDt : 8.0)) / 1000.0;
            double vInst = Math.Sqrt(dcx * dcx + dcy * dcy) / dtSec;
            if (rawDt > 50) _dragVelEma *= 0.5;
            _dragVelEma = _dragVelEma <= 0 ? vInst : (_dragVelEma * 0.55 + vInst * 0.45);

            double accel = CalcMouseDragAccel(_dragVelEma);
            double dx = dcx * Target.ScreenWidth * PointerGain * accel;
            double dy = dcy * Target.ScreenHeight * PointerGain * accel;

            _dragCurX += dx;
            _dragCurY += dy;

            int vx, vy, vw, vh;
            if (Target.TryGetVirtualScreen(out vx, out vy, out vw, out vh) && vw > 0 && vh > 0)
            {
                if (_dragCurX < vx) _dragCurX = vx;
                else if (_dragCurX > vx + vw - 1) _dragCurX = vx + vw - 1;
                if (_dragCurY < vy) _dragCurY = vy;
                else if (_dragCurY > vy + vh - 1) _dragCurY = vy + vh - 1;
            }

            Target.MouseMoveTo((int)Math.Round(_dragCurX), (int)Math.Round(_dragCurY));
        }

        private void EnterMouseRelay(int btn, int fingers, long atMs)
        {
            _mouseRelayButton = btn;
            _mouseRelayFingers = fingers;
            _mouseRelayAtMs = atMs;
            _mouseRelayOtherAtMs = 0;
            string who = (fingers == 5 ? "五指" : "三指") + (btn == 2 ? "中键拖拽" : "左键拖拽");
            Trace?.Invoke(who + "：进入抬手接力窗口");
        }

        private void CheckMouseRelayTimeout(long now)
        {
            if (_mouseRelayButton != 0 && now - _mouseRelayAtMs >= MouseDragRelayMs)
                FlushMouseRelay("接力窗口结束");
        }

        public void FlushMouseRelay(string reason = null)
        {
            if (_mouseRelayButton == 0) return;
            int btn = _mouseRelayButton;
            int fingers = _mouseRelayFingers;
            _mouseRelayButton = 0;
            _mouseRelayFingers = 0;
            _mouseRelayAtMs = 0;
            _mouseRelayOtherAtMs = 0;
            if (btn == 2) Target.MiddleMouseUp(); else Target.MouseUp();
            string who = (fingers == 5 ? "五指" : "三指") + (btn == 2 ? "中键拖拽" : "左键拖拽");
            Trace?.Invoke(who + "结束" + (string.IsNullOrEmpty(reason) ? "" : "（" + reason + "）"));
        }

        private void ResumeThreeMouseRelay(List<Contact> contacts, int maxX, int maxY, long now)
        {
            int btn = _mouseRelayButton;
            _mouseRelayButton = 0;
            _mouseRelayFingers = 0;
            _mouseRelayAtMs = 0;
            _mouseRelayOtherAtMs = 0;

            double cx = 0, cy = 0;
            foreach (var c in contacts) { cx += c.X / Math.Max(1, maxX); cy += c.Y / Math.Max(1, maxY); }
            cx /= contacts.Count;
            cy /= contacts.Count;

            _threeActive = true;
            _threeDragging = true;
            _threeDragLocked = true;
            _threeMouseButton = btn;
            _threeHwnd = IntPtr.Zero;
            _threeResize = null;
            _threeDragFingers = 3;
            _threePinchFired = false;
            _threeFired = false;
            _threeAtMs = now - ThreeArmMs;
            _lastThreeMs = now;
            _threeCx = cx;
            _threeCy = cy;
            _threeC0x = cx;
            _threeC0y = cy;
            _threeMaxDrift = PinchMaxDrift;
            _multi = true;
            ResumeMouseDragMotion(cx, cy, now);
            Trace?.Invoke((btn == 2 ? "三指中键拖拽" : "三指左键拖拽") + "：抬手接力续拖");
        }

        private void ResumeFiveMouseRelay(List<Contact> contacts, int maxX, int maxY, long now)
        {
            int btn = _mouseRelayButton;
            _mouseRelayButton = 0;
            _mouseRelayFingers = 0;
            _mouseRelayAtMs = 0;
            _mouseRelayOtherAtMs = 0;

            double cx = 0, cy = 0;
            foreach (var c in contacts) { cx += c.X / Math.Max(1, maxX); cy += c.Y / Math.Max(1, maxY); }
            cx /= contacts.Count;
            cy /= contacts.Count;

            _fiveActive = true;
            _dragging = true;
            _fiveDragLocked = true;
            _dragMouseButton = btn;
            _dragHwnd = IntPtr.Zero;
            _dragResize = null;
            _pinchFired = false;
            _fiveAtMs = now - DragArmMs;
            _lastFiveMs = now;
            _dragCx = cx;
            _dragCy = cy;
            _c0x = cx;
            _c0y = cy;
            _fiveMaxDrift = PinchMaxDrift;
            _multi = true;
            ResumeMouseDragMotion(cx, cy, now);
            Trace?.Invoke((btn == 2 ? "五指中键拖拽" : "五指左键拖拽") + "：抬手接力续拖");
        }

        private void HandleAxis(string edge, double delta, bool vertical)
        {
            string negKey = vertical ? edge + ".up" : edge + ".left";      // 负方向：上 / 左
            string posKey = vertical ? edge + ".down" : edge + ".right";   // 正方向：下 / 右

            var negSpec = S.Get(negKey);
            var posSpec = S.Get(posKey);

            if (IsContinuous(negSpec) || IsContinuous(posSpec))
            {
                if (_noisy) return;

                // 手感抖动/手掌漂移的拦截：连续动作必须“真的在扫”
                // 1) 先要走够 Threshold 才出第一档（几十单位的原地抖动一档都不出）
                // 2) 来回反向太多次 = 不是手势，直接停
                // 3) 一次连续手势超过 3 秒也不合理
                bool isSlide = IsVolume(negSpec) || IsVolume(posSpec) || IsBrightness(negSpec) || IsBrightness(posSpec);
                if (isSlide && Now() - _downAtMs > 3000)
                {
                    _noisy = true;
                    Trace?.Invoke("连续滑动手势超过 3 秒，判定为手掌压着漂移，停止响应");
                    return;
                }

                int unit = (IsScroll(negSpec) || IsScroll(posSpec)) ? Math.Max(5, S.ScrollStep)
                         : (IsBrightness(negSpec) || IsBrightness(posSpec)) ? Math.Max(5, S.BrightnessStep)
                         : Math.Max(1, S.VolumeStep);
                double raw = delta / unit;
                int steps = (int)(raw < 0 ? Math.Ceiling(raw) : Math.Floor(raw));

                // 反向滞回：往回走要跨过半档才认。台阶边界上 ±几单位的抖动不会“前一档后一档”地响
                if (steps < _steps && raw > _steps - 0.5) steps = _steps;
                if (steps > _steps && raw < _steps + 0.5) steps = _steps;

                if (steps > 60) steps = 60;
                if (steps < -60) steps = -60;

                if (steps != _steps)
                {
                    int dir = Math.Sign(steps - _steps);
                    if (_lastDir != 0 && dir != _lastDir)
                    {
                        if (_reversals == 0) _firstRevMs = Now();
                        _reversals++;
                        // 反向太频繁才算抖动：人的来回是有间隔的，触点噪声是每帧都翻
                        long span = Now() - _firstRevMs;
                        if (_reversals > 6 && span < _reversals * 150L)
                        {
                            _noisy = true;
                            Trace?.Invoke("连续手势 " + span + "ms 内反向 " + _reversals + " 次，判定为抖动，停止响应");
                            return;
                        }
                    }
                    _lastDir = dir;
                }

                // 单帧最多补 6 档：触点跳变或卡帧后不要一口气倾泻
                if (steps > _steps + MaxStepsPerReport) _steps = steps - MaxStepsPerReport;
                if (steps < _steps - MaxStepsPerReport) _steps = steps + MaxStepsPerReport;

                while (_steps != steps)
                {
                    bool towardNeg = steps < _steps;
                    Fire(towardNeg ? negKey : posKey, true);   // 逐档不写日志，收尾统一记一行
                    _steps += towardNeg ? -1 : 1;
                }
                return;
            }

            if (_latched) return;
            if (Math.Abs(delta) < S.Threshold) return;
            _latched = true;
            Fire(delta < 0 ? negKey : posKey);
        }

        private static bool IsVolume(ActionSpec a)
        {
            return a != null && a.Kind == "keys" && a.Value != null && a.Value.StartsWith("Volume", StringComparison.Ordinal);
        }

        private static bool IsScroll(ActionSpec a)
        {
            return a != null && a.Kind == "scroll";
        }

        public static bool IsBrightness(ActionSpec a)
        {
            return a != null && a.Kind == "brightness";
        }

        private static bool IsContinuous(ActionSpec a)
        {
            return IsVolume(a) || IsScroll(a) || IsBrightness(a);
        }

        private void Fire(string key, bool quiet = false)
        {
            var spec = S.Get(key);
            if (!spec.Enabled) { if (!quiet) Trace?.Invoke("动作 " + key + " 已停用，忽略"); return; }
            _fires++;
            Fired?.Invoke(key, spec);
            if (DryRun) return;                 // 自检不回放声音

            // 手势执行音回执（「声音反馈」开关，替代物理震动）：动作真的执行了就轻响一声。
            // 未设置（none/空键值）、滚动（连续高频）、鼠标动作（由 ClickSound 独立开关管）、拖动类不响；
            // 连续步进类（音量/亮度）用轻快的 Tick（180ms 节流），离散手势用清晰的 Tap（60ms 去抖）。
            bool hasPayload = spec.Kind != "none"
                && ((spec.Kind != "keys" && spec.Kind != "brightness") || !string.IsNullOrEmpty(spec.Value));
            if (S.SoundFeedback && SoundFx.Enabled && hasPayload
                && spec.Kind != "scroll" && spec.Kind != "mouse"
                && spec.Kind != "windowdrag" && spec.Kind != "mousedrag" && spec.Kind != "middledrag")
            {
                bool continuous = IsContinuous(spec);
                long minGap = continuous ? 180 : 60;
                long nowFb = Environment.TickCount64;
                if (nowFb - _lastFeedbackMs >= minGap)
                {
                    _lastFeedbackMs = nowFb;
                    if (continuous) SoundFx.Tick();
                    else SoundFx.Tap();
                }
            }

            if (spec.Kind == "syslock")
            {
                bool locked = Run(spec);
                Trace?.Invoke("动作 " + key + " = " + spec.Display + " -> " + (locked ? "已锁屏" : "锁屏失败"));
                if (!locked) Notify?.Invoke("锁屏失败");
                return;
            }

            if (spec.Kind == "windowcycle" || spec.Kind == "windowmax")
            {
                IntPtr h;
                if (!Target.TryCurrent(out h))
                {
                    Notify?.Invoke("没有可操作的窗口");
                    Trace?.Invoke("动作 " + key + " 未找到窗口");
                    return;
                }
                bool wok = spec.Kind == "windowcycle" ? Target.CycleWindow(h) : Target.MaximizeWindow(h);
                Trace?.Invoke("动作 " + key + " = " + spec.Display + " -> " + (wok ? "已执行" : "失败"));
                if (!wok) Notify?.Invoke("动作未生效：" + spec.Display);
                return;
            }

            if (spec.Kind == "videomode")
            {
                VideoMode.Toggle();
                Trace?.Invoke("动作 " + key + " = " + spec.Display + " -> 视频模式" + (VideoMode.On ? "开" : "关"));
                Notify?.Invoke(VideoMode.On ? "视频模式：开（9 分区观影交互已激活）" : "视频模式：关（恢复日常手势）");
                return;
            }

            if (spec.Kind == "numpad")
            {
                NumpadMode.Toggle("手势切换");
                Trace?.Invoke("动作 " + key + " = " + spec.Display + " -> 数字小键盘" + (NumpadMode.On ? "开" : "关"));
                Notify?.Invoke(NumpadMode.On ? "数字小键盘：开（5×4 触控板小键盘已激活）" : "数字小键盘：关（恢复日常手势）");
                return;
            }

            if (spec.Kind == "abstouch")
            {
                if (spec.Value == "target")
                {
                    S.AbsTouchTarget = S.AbsTouchTarget == "window" ? "monitor" : "window";
                    S.Save();
                    string label = S.AbsTouchTarget == "window" ? "当前活动窗口" : "当前屏幕";
                    Trace?.Invoke("动作 " + key + " = " + spec.Display + " -> 映射目标=" + label);
                    Notify?.Invoke("全屏触控映射目标：" + label);
                }
                else
                {
                    AbsoluteTouchMode.Toggle("手势切换");
                    Trace?.Invoke("动作 " + key + " = " + spec.Display + " -> 全屏触控" + (AbsoluteTouchMode.On ? "开" : "关"));
                    Notify?.Invoke(AbsoluteTouchMode.On ? "全屏触控（实验）：开（Ctrl+Alt+T 随时退出）" : "全屏触控（实验）：关");
                }
                return;
            }

            if (spec.Kind == "middleclick")
            {
                bool mok = Run(spec);
                if (!quiet) Trace?.Invoke("动作 " + key + " = " + spec.Display + " -> " + (mok ? "已提交" : "注入失败"));
                if (!mok) Notify?.Invoke("动作未生效：" + spec.Display);
                return;
            }

            if (spec.Kind == "none" || string.IsNullOrEmpty(spec.Value))
            {
                if (!quiet) Trace?.Invoke("动作 " + key + " 未设置");
                return;
            }

            // 静音要把“实际状态”报出来，所以等注入完成后在注入线程上回读
            if (spec.Kind == "keys" && spec.Value == "VolumeMute")
            {
                var batch = KeySender.BuildChord(spec.Value);
                Injector.Post(batch, () =>
                {
                    bool m = false;
                    float v = 0f;
                    bool km = Audio.TryGetMute(out m);
                    bool kv = Audio.TryGetVolume(out v);
                    bool known = km && kv;
                    Trace?.Invoke("动作 " + key + " = " + spec.Display
                                  + (known ? " 静音=" + m + " 音量=" + v.ToString("0.00") : " 状态未知"));
                    if (known) Notify?.Invoke((m ? "已静音" : "已取消静音") + "（音量 " + (v * 100).ToString("0") + "%）");
                });
                return;
            }

            if (spec.Kind == "brightness")
            {
                int dir = spec.Value == "up" ? 1 : -1;
                Brightness.Adjust(dir, (level, bok) =>
                {
                    if (bok && level >= 0) Notify?.Invoke("屏幕亮度 " + level + "%");
                    else Notify?.Invoke("当前显示器不支持亮度调节");
                });
                return;
            }

            if (spec.Kind == "mouse" && MouseAction.IsHoldToggle(spec.Value))
            {
                bool hok = Run(spec);
                bool held = MouseAction.LeftHeld;
                Trace?.Invoke("动作 " + key + " = " + spec.Display + " -> " + (held ? "左键已按住" : "左键已松开"));
                if (!quiet) Notify?.Invoke(held ? "鼠标左键已按住（再次触发松开）" : "鼠标左键已松开");
                if (!hok) Notify?.Invoke("动作未生效：" + spec.Display);
                return;
            }

            bool ok = Run(spec);
            if (!quiet) Trace?.Invoke("动作 " + key + " = " + spec.Display + " -> " + (ok ? "已提交" : "注入失败"));
            if (!ok) Notify?.Invoke("动作未生效：" + spec.Display);
        }

        /// <summary>是不是“截屏类”动作：发 PrtSc 的，或者框选截图（Win+Shift+S）。</summary>
        public static bool IsScreenshot(ActionSpec spec)
        {
            if (spec == null || spec.Kind != "keys" || string.IsNullOrEmpty(spec.Value)) return false;
            string v = spec.Value;
            return v.IndexOf("PrintScreen", StringComparison.OrdinalIgnoreCase) >= 0
                || v.IndexOf("PrtSc", StringComparison.OrdinalIgnoreCase) >= 0
                || v.Equals("Win+Shift+S", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>媒体控制键：上一首 / 下一首 / 播放暂停，发完要读播放器信息做回执。</summary>
        public static bool IsMedia(ActionSpec spec)
        {
            if (spec == null || spec.Kind != "keys" || string.IsNullOrEmpty(spec.Value)) return false;
            return spec.Value == "MediaNext" || spec.Value == "MediaPrev" || spec.Value == "MediaPlayPause";
        }

        public static string MediaActionName(ActionSpec spec)
        {
            if (spec == null) return "媒体键";
            if (spec.Value == "MediaNext") return "下一首";
            if (spec.Value == "MediaPrev") return "上一首";
            if (spec.Value == "MediaPlayPause") return "播放 / 暂停";
            return spec.Display;
        }

        /// <summary>框选截图（Win+Shift+S）：截图工具会弹出来等用户拖选，不能立刻判定“已完成”。</summary>
        public static bool IsSnipping(ActionSpec spec)
        {
            return spec != null && spec.Kind == "keys" && !string.IsNullOrEmpty(spec.Value)
                   && spec.Value.Equals("Win+Shift+S", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 锁屏必须走 LockWorkStation：SendInput 合成的 Win+L 会被系统忽略（受保护的热键），
        /// 所以手填的 "Win+L" 也统一走系统调用。
        /// </summary>
        public static bool IsLockAction(ActionSpec spec)
        {
            if (spec == null) return false;
            if (spec.Kind == "syslock") return true;
            return spec.Kind == "keys" && !string.IsNullOrEmpty(spec.Value)
                   && spec.Value.Equals("Win+L", StringComparison.OrdinalIgnoreCase);
        }

        public static bool Run(ActionSpec spec)
        {
            if (spec == null) return false;
            if (IsLockAction(spec))
            {
                try { return Native.LockWorkStation(); }
                catch { return false; }
            }
            if (spec.Kind == "middleclick") return MiddleClick();
            if (spec.Kind == "none" || string.IsNullOrEmpty(spec.Value)) return false;
            if (spec.Kind == "mouse")
            {
                // 滚轮预设统一走带倍率的发送路径（与 scroll 类型共用分数累加器）
                switch ((spec.Value ?? "").Trim().ToLowerInvariant())
                {
                    case "wheelup": return WheelBySpeed(1);
                    case "wheeldown": return WheelBySpeed(-1);
                    case "wheelleft": return WheelHBySpeed(-1);
                    case "wheelright": return WheelHBySpeed(1);
                }
                return MouseAction.Click(spec.Value);
            }
            if (spec.Kind == "keys")
            {
                // 单独一个 PrtSc 不能走 SendInput：Windows 11 默认「使用 Print Screen 按钮打开屏幕截图」，
                // 会把注入的 PrtSc 劫持成拉起截图工具覆盖层，剪贴板拿不到图（表现为点了没反应）。
                // 改为 EdgePad 自捕整个虚拟桌面写剪贴板，系统开关与前台程序都无关。
                if (ScreenShot.IsPlainPrintScreen(spec))
                    return ScreenShot.CaptureToClipboardAsync();
                // 贴左/贴右半屏：恢复系统原生 Win+Left/Right（保留 DWM 过渡动画与“先还原再贴另一侧”的两步逻辑），
                // 仅拦截同侧重复请求避免跳反；异步注入不阻塞 UI 线程，避免 Edge 多标签连续贴边卡顿。
                if (string.Equals(spec.Value, "Win+Left", StringComparison.OrdinalIgnoreCase))
                    return ForegroundApp.RequestSnapHalf(left: true);
                if (string.Equals(spec.Value, "Win+Right", StringComparison.OrdinalIgnoreCase))
                    return ForegroundApp.RequestSnapHalf(left: false);
                return KeySender.SendChord(spec.Value);
            }
            if (spec.Kind == "scroll")
            {
                if (spec.Value == "up") return WheelBySpeed(1);
                if (spec.Value == "down") return WheelBySpeed(-1);
                if (spec.Value == "left") return WheelHBySpeed(-1);
                if (spec.Value == "right") return WheelHBySpeed(1);
                return false;
            }
            if (spec.Kind == "brightness")
            {
                Brightness.Adjust(spec.Value == "up" ? 1 : -1);
                return true;
            }
            if (spec.Kind == "open")
            {
                try
                {
                    Process.Start(new ProcessStartInfo("cmd.exe", "/c " + spec.Value) { CreateNoWindow = true, UseShellExecute = false });
                    return true;
                }
                catch { return false; }
            }
            return false;
        }

        /// <summary>模拟鼠标中键点击（按下并立即抬起，交给后台注入线程）。</summary>
        public static bool MiddleClick()
        {
            // 复用 MouseAction 的原子「按下+抬起」批次：自动带 ClickSound 标记，
            // 手势音已经响过，这两下不会再补一声点击音
            return MouseAction.Click("middle");
        }

        private static readonly object WheelScaleGate = new object();
        private static double _wheelCarryV, _wheelCarryH;      // 纵向/横向分数累加器（不足以发出整档的余量）
        private static double _wheelCarrySpeed = SpeedMath.DefaultSpeed;

        private static double CurrentWheelSpeed()
        {
            try
            {
                var src = WheelSpeedSource;
                return src != null ? SpeedMath.ClampWheelSpeed(src()) : SpeedMath.DefaultSpeed;
            }
            catch { return SpeedMath.DefaultSpeed; }
        }

        private static int ScaleWheelNotches(int notches, bool horizontal)
        {
            double speed = CurrentWheelSpeed();
            lock (WheelScaleGate)
            {
                if (Math.Abs(speed - _wheelCarrySpeed) > 1e-9)
                {
                    // 倍率变了，旧余量作废，避免换挡后突然补发
                    _wheelCarryV = 0;
                    _wheelCarryH = 0;
                    _wheelCarrySpeed = speed;
                }
                return horizontal
                    ? SpeedMath.ScaleWheelDelta(notches, speed, ref _wheelCarryH)
                    : SpeedMath.ScaleWheelDelta(notches, speed, ref _wheelCarryV);
            }
        }

        /// <summary>按「滚轮速度」倍率纵向滚动（不足一档时记入累加器，返回 true 表示手势已受理）。</summary>
        public static bool WheelBySpeed(int notches)
        {
            if (notches == 0) return false;
            int delta = ScaleWheelNotches(notches, false);
            if (delta != 0) Injector.Post(MakeWheelDelta(delta));
            return true;
        }

        /// <summary>按「滚轮速度」倍率横向滚动。</summary>
        public static bool WheelHBySpeed(int notches)
        {
            if (notches == 0) return false;
            int delta = ScaleWheelNotches(notches, true);
            if (delta != 0) Injector.Post(MakeWheelDeltaH(delta));
            return true;
        }

        /// <summary>纵向滚一格（原始值，不经过倍率；测量与基准用）。</summary>
        public static bool Wheel(int notches)
        {
            if (notches == 0) return false;
            Injector.Post(MakeWheelDelta(notches * SpeedMath.WheelNotchDelta));
            return true;
        }

        /// <summary>横向滚一格（MOUSEEVENTF_HWHEEL，原始值，不经过倍率）。很多程序把 Shift+滚轮 也映射成横向，但发原生 HWHEEL 更可靠。</summary>
        public static bool WheelH(int notches)
        {
            if (notches == 0) return false;
            Injector.Post(MakeWheelDeltaH(notches * SpeedMath.WheelNotchDelta));
            return true;
        }

        /// <summary>同步发一格：只给测量用，正常路径不要调用。</summary>
        public static bool WheelNow(int notches)
        {
            if (notches == 0) return false;
            var arr = MakeWheelDelta(notches * SpeedMath.WheelNotchDelta);
            return Native.SendInput(1, arr, System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.INPUT))) == 1;
        }

        private static Native.INPUT[] MakeWheelDelta(int delta)
        {
            var arr = new Native.INPUT[1];
            arr[0].type = 0;                                  // INPUT_MOUSE
            arr[0].u.mi.dwFlags = 0x0800;                     // MOUSEEVENTF_WHEEL
            arr[0].u.mi.mouseData = unchecked((uint)delta);
            return arr;
        }

        private static Native.INPUT[] MakeWheelDeltaH(int delta)
        {
            var arr = new Native.INPUT[1];
            arr[0].type = 0;
            arr[0].u.mi.dwFlags = 0x1000;                     // MOUSEEVENTF_HWHEEL
            arr[0].u.mi.mouseData = unchecked((uint)delta);
            return arr;
        }

        /// <summary>角落：同时落在一条竖边带和一条横边带里。四角共 10%×10% 的板面。</summary>
        private string HitCorner(double nx, double ny)
        {
            bool left = nx <= EffBand(BandL()), right = nx >= 1 - EffBand(BandR());
            bool top = ny <= EffBand(BandT()), bottom = ny >= 1 - EffBand(BandB());
            if (left && top) return "TL";
            if (right && top) return "TR";
            if (left && bottom) return "BL";
            if (right && bottom) return "BR";
            return null;
        }

        private string HitEdge(double nx, double ny)
        {
            if (nx <= EffBand(BandL())) return "L";
            if (nx >= 1 - EffBand(BandR())) return "R";
            if (ny <= EffBand(BandT())) return "T";
            if (ny >= 1 - EffBand(BandB())) return "B";
            return null;
        }

        public static bool IsCornerZone(string zone)
        {
            return zone == "TL" || zone == "TR" || zone == "BL" || zone == "BR";
        }

        public static string EdgeName(string e)
        {
            if (e == "L") return "左边缘";
            if (e == "R") return "右边缘";
            if (e == "T") return "顶边缘";
            if (e == "B") return "底边缘";
            if (e == "TL") return "左上角";
            if (e == "TR") return "右上角";
            if (e == "BL") return "左下角";
            if (e == "BR") return "右下角";
            return "中部";
        }

        private bool ResizeKeyHeld()
        {
            string key = DragResizeModifier.Normalize(S.WindowDragResizeKey);
            var probe = DragResizeKeyHeld;
            return probe != null ? probe(key) : DragResizeModifier.IsHeld(key);
        }

        /// <summary>拖动窗口起手：若用户按住设定的调整键则进入缩放模式（靠近边/角缩放对应边，中间起拖按方向缩放）。</summary>
        private ResizeDragState TryBeginWindowResize(IntPtr hwnd, double cxN, double cyN)
        {
            if (hwnd == IntPtr.Zero || !ResizeKeyHeld()) return null;
            int rx, ry, rw, rh;
            if (!Target.TryGetWindowRect(hwnd, out rx, out ry, out rw, out rh)) return null;
            int curX, curY;
            if (!Target.TryGetCursor(out curX, out curY)) { curX = rx + rw / 2; curY = ry + rh / 2; }
            int edges = WindowResizeMath.ClassifyEdges(curX, curY, rx, ry, rw, rh);
            var st = new ResizeDragState
            {
                X0 = rx, Y0 = ry, W0 = rw, H0 = rh,
                Cx0 = cxN, Cy0 = cyN,
                Edges = edges,
                // 靠近边/角时先按位置锁定主轴方向；后续垂直方向的明显拖动仍可追加另一轴，
                // 因此无论从哪里起拖，都能按移动方向做出 8 个方向的缩放
                Directional = true
            };
            return st;
        }

        private void StepWindowResize(ResizeDragState st, IntPtr hwnd, double cxN, double cyN)
        {
            if (st == null || hwnd == IntPtr.Zero) return;
            ResizeTelemetry.MarkFrame();
            double dxPx = (cxN - st.Cx0) * Target.ScreenWidth * PointerGain;
            double dyPx = (cyN - st.Cy0) * Target.ScreenHeight * PointerGain;

            if (!st.CheckedMax)
            {
                st.CheckedMax = true;
                if (Target.IsMaximized(hwnd))
                {
                    // 最大化窗口先还原，再以还原后的矩形为基准继续缩放（避免直接改最大化矩形被系统忽略）
                    Target.Restore(hwnd);
                    int rx, ry, rw, rh;
                    if (Target.TryGetWindowRect(hwnd, out rx, out ry, out rw, out rh))
                    {
                        st.X0 = rx; st.Y0 = ry; st.W0 = rw; st.H0 = rh;
                        int curX, curY;
                        if (Target.TryGetCursor(out curX, out curY))
                            st.Edges = WindowResizeMath.ClassifyEdges(curX, curY, rx, ry, rw, rh);
                    }
                    st.Cx0 = cxN; st.Cy0 = cyN;
                    return;
                }
            }

            if (st.Directional)
            {
                // 中部起拖：8 方向渐进判定，先横后斜也能补上纵轴，不会锁死在单向
                int edges = WindowResizeMath.UpdateDirectionalEdges(st.Edges, dxPx, dyPx);
                if (edges == 0) return;
                st.Edges = edges;
            }
            else if (st.Edges == 0) return;

            if (!st.HasWork)
            {
                int wl, wt, ww, wh;
                if (Target.TryGetWorkArea(hwnd, out wl, out wt, out ww, out wh))
                {
                    st.WorkL = wl; st.WorkT = wt;
                    st.WorkR = wl + ww; st.WorkB = wt + wh;
                    st.HasWork = true;
                }
            }

            int nx, ny, nw, nh;
            WindowResizeMath.ApplyResize(st.Edges, st.X0, st.Y0, st.W0, st.H0,
                (int)Math.Round(dxPx), (int)Math.Round(dyPx), out nx, out ny, out nw, out nh);
            if (st.HasWork)
                WindowResizeMath.ClampToWorkArea(ref nx, ref ny, ref nw, ref nh, st.Edges,
                    st.X0, st.Y0, st.W0, st.H0, st.WorkL, st.WorkT, st.WorkR, st.WorkB);
            Target.SetWindowRect(hwnd, nx, ny, nw, nh);
        }

        /// <summary>抬指触发调整大小：该手指数是否被用户启用（n=2 剩二指 / n=1 剩一指）。</summary>
        private bool FingerResizeArmed(int n)
        {
            if (n == 2) return S.WindowDragResizeFinger2;
            if (n == 1) return S.WindowDragResizeFinger1;
            return false;
        }

        /// <summary>各手指切换模式对应的保持延迟（50~3000ms）。</summary>
        private int FingerResizeDelayMs(int n)
        {
            int v = n == 2 ? S.WindowDragResizeFinger2Ms
                  : n == 1 ? S.WindowDragResizeFinger1Ms
                  : S.WindowDragResizeHoldStillMs;
            if (v <= 0) v = n == 3 ? 600 : 300;
            return Math.Max(50, Math.Min(3000, v));
        }

        /// <summary>
        /// 由手指切换（三指→二指/一指）或三指静止保持进入窗口缩放：以当前窗口矩形和触点质心为基准接管，
        /// 不跳变；边/角起拖锁主轴，中部起拖按 8 方向缩放。
        /// </summary>
        private void EnterThreeFingerResize(IntPtr hwnd, double cxN, double cyN, int fingers, int delayMs, string reason)
        {
            if (hwnd == IntPtr.Zero || _threeResize != null) return;
            Target.FlushPlacement(hwnd);   // 拖动中切入缩放：以最终窗口矩形作为缩放基准
            int rx, ry, rw, rh;
            if (!Target.TryGetWindowRect(hwnd, out rx, out ry, out rw, out rh)) return;
            int curX, curY;
            if (!Target.TryGetCursor(out curX, out curY))
            { curX = rx + rw / 2; curY = ry + rh / 2; }
            int edges = WindowResizeMath.ClassifyEdges(curX, curY, rx, ry, rw, rh);
            _threeResize = new ResizeDragState
            {
                X0 = rx, Y0 = ry, W0 = rw, H0 = rh,
                Cx0 = cxN, Cy0 = cyN,
                Edges = edges,
                Directional = true
            };
            _threeFingerResizeAtMs = 0;
            _threeStillAtMs = 0;
            EndDragCursor();   // 缩放模式不再让指针跟着窗口
            string title = SystemWindowTarget.TitleOf(hwnd);
            Notify?.Invoke("三指调整窗口：" + title);
            Trace?.Invoke("三指" + reason + "进入窗口缩放 窗口=" + title
                + " 剩余手指=" + fingers + " 延迟=" + delayMs + "ms 区域=" + edges);
        }

        /// <summary>三指拖动中参与手指数变化（抬指/换指）时，把基准质心与窗口矩形重定位到当前状态，避免跳变。</summary>
        private void RebaseThreeDrag(double cxN, double cyN, long nowMs)
        {
            _threeFingerResizeAtMs = 0;
            _threeStillAtMs = 0;
            if (_threeMouseButton != 0) { ResumeMouseDragMotion(cxN, cyN, nowMs); return; }
            if (_threeHwnd == IntPtr.Zero) { _threeCx = cxN; _threeCy = cyN; return; }
            // 换指/进入缩放要以“最终”窗口矩形为基准：先等后台线程把上一帧移动应用完
            Target.FlushPlacement(_threeHwnd);
            int rx, ry, rw, rh;
            if (Target.TryGetWindowRect(_threeHwnd, out rx, out ry, out rw, out rh))
            {
                if (_threeResize != null)
                {
                    _threeResize.X0 = rx; _threeResize.Y0 = ry; _threeResize.W0 = rw; _threeResize.H0 = rh;
                    _threeResize.Cx0 = cxN; _threeResize.Cy0 = cyN;
                }
                else
                {
                    _threeX0 = rx; _threeY0 = ry; _threeCx = cxN; _threeCy = cyN;
                }
            }
            else { _threeCx = cxN; _threeCy = cyN; }
        }

        /// <summary>
        /// 仿 ThreeFingerDrag：三指拖动触发后抬起一两根手指，用剩下的手指继续拖动/缩放（换指也不跳），
        /// 直到所有手指都抬离才结束。返回 true 表示已接管本帧。
        /// </summary>
        private bool ContinueThreeDragResidual(List<Contact> contacts, int maxX, int maxY, long now)
        {
            if (contacts == null || contacts.Count == 0) return false;
            int n = contacts.Count;
            double cx = 0, cy = 0;
            for (int i = 0; i < n; i++) { cx += contacts[i].X / Math.Max(1, maxX); cy += contacts[i].Y / Math.Max(1, maxY); }
            cx /= n; cy /= n;

            if (_threeDragFingers != n)
            {
                _threeDragFingers = n;
                RebaseThreeDrag(cx, cy, now);
            }
            _lastThreeMs = now;
            _threeActive = true;
            _multi = true;
            _threeStrokeInvalid = true;
            _threeDragLocked = true;

            // 手指切换触发调整大小：三指拖动窗口时抬起一指/两指，按各自设定的延迟保持后，
            // 把当前窗口矩形与触点质心作为缩放基准（边缘起拖锁对应边，中部起拖按方向支持 8 方向）。
            if (_threeResize == null && _threeMouseButton == 0 && _threeHwnd != IntPtr.Zero)
            {
                _threeStillAtMs = 0;   // 已不足三指，三指静止保持不再适用
                bool armed = FingerResizeArmed(n);
                if (armed)
                {
                    if (_threeFingerResizeAtMs == 0) _threeFingerResizeAtMs = now;
                    int delay = FingerResizeDelayMs(n);
                    if (now - _threeFingerResizeAtMs >= delay)
                        EnterThreeFingerResize(_threeHwnd, cx, cy, n, delay, "抬指切换");
                }
                else
                {
                    _threeFingerResizeAtMs = 0;
                }
            }
            else if (_threeResize != null) { _threeFingerResizeAtMs = 0; }

            if (_threeMouseButton != 0)
            {
                StepMouseDragMotion(cx, cy, now);
                return true;
            }
            if (_threeHwnd == IntPtr.Zero) return true;
            if (_threeResize != null)
            {
                StepWindowResize(_threeResize, _threeHwnd, cx, cy);
                return true;
            }
            int mdx = (int)Math.Round((cx - _threeCx) * Target.ScreenWidth * PointerGain);
            int mdy = (int)Math.Round((cy - _threeCy) * Target.ScreenHeight * PointerGain);
            int wx = _threeX0 + mdx, wy = _threeY0 + mdy;
            ResizeTelemetry.MarkMoveFrame();
            Target.Move(_threeHwnd, wx, wy);
            FollowDragCursor(_threeHwnd, wx, wy);
            return true;
        }

        // ---- 拖动窗口：指针跟着窗口走 ----
        // 以前拖动窗口时指针被 ClipCursor 原地钉死，窗口挪走后指针还留在原处：
        // 拖完得满屏找鼠标；下一时机再拖，抓到的往往是窗口挪开后露出来的另一个窗口。
        // 现在起手记下指针在窗口内的相对位置，之后每帧把指针钉到“窗口左上角 + 偏移”，
        // 窗口移动多少指针就移动多少；抬手（含吸附）后指针仍停在被拖的窗口里。
        // 边缘手势（滚动/音量/亮度/点击）走的还是下面的 Freeze()，指针原地不动，两边互不影响。
        private void BeginDragCursor(IntPtr hwnd)
        {
            _grabCursor = false;

            int cx, cy;
            if (!Target.TryGetCursor(out cx, out cy)) return;

            int rx, ry, w, h;
            if (!Target.TryGetWindowRect(hwnd, out rx, out ry, out w, out h)) return;

            // 夹进窗口的可见范围：GetWindowRect 含 Win10/11 的隐形拉伸手柄（约 8px），
            // 指针停在手柄上时，下一次抓窗口可能落到别的窗口；最大化窗口会先被还原，
            // 指针往往本来就落在还原后的窗口外，这里一并夹回来。
            int pad = CursorInset(hwnd);
            _grabOffX = (int)Math.Clamp(cx - rx, pad, Math.Max(pad, w - pad - 1));
            _grabOffY = (int)Math.Clamp(cy - ry, pad, Math.Max(pad, h - pad - 1));
            _grabCursor = true;

            AnchorCursor(rx + _grabOffX, ry + _grabOffY);
        }

        /// <summary>窗口边框的内缩量（按窗口 DPI 缩放）：指针要落在隐形拉伸手柄以内。</summary>
        private static int CursorInset(IntPtr hwnd)
        {
            int pad = (int)Math.Round(8.0 * Native.GetDpiForWindow(hwnd) / 96.0);
            return pad < 2 ? 2 : pad;
        }

        /// <summary>
        /// 窗口移动后把指针重新钉到“窗口左上角 + 抓取偏移”。
        /// wantX/wantY 给了本次请求的目标位置时按目标位置算（窗口实际位置由后台线程稍后追上，
        /// 指针不必跟着慢一拍）；没给就按窗口当前实际矩形算。
        /// </summary>
        private void FollowDragCursor(IntPtr hwnd, int wantX = int.MinValue, int wantY = int.MinValue)
        {
            int x, y;
            if (!DragCursorPointAt(hwnd, wantX, wantY, out x, out y)) return;
            AnchorCursor(x, y);
        }

        private bool DragCursorPointAt(IntPtr hwnd, int wantX, int wantY, out int x, out int y)
        {
            x = 0;
            y = 0;
            if (!_grabCursor || hwnd == IntPtr.Zero) return false;

            int rx, ry, w, h;
            if (!Target.TryGetWindowRect(hwnd, out rx, out ry, out w, out h)) return false;

            if (wantX != int.MinValue) rx = wantX;
            if (wantY != int.MinValue) ry = wantY;

            int pad = CursorInset(hwnd);
            x = (int)Math.Clamp(rx + _grabOffX, rx + pad, rx + Math.Max(pad, w - pad - 1));
            y = (int)Math.Clamp(ry + _grabOffY, ry + pad, ry + Math.Max(pad, h - pad - 1));
            return true;
        }

        /// <summary>拖动结束（可能刚吸附过）：把指针落到窗口里，再解除限制。</summary>
        private void FinishDragCursor(IntPtr hwnd)
        {
            if (_grabCursor && hwnd != IntPtr.Zero)
            {
                int x, y;
                if (DragCursorPoint(hwnd, out x, out y))
                {
                    ReleaseFreeze();          // 先解除 1×1 限制，否则 SetCursorPos 会被夹回原处
                    Target.SetCursor(x, y);
                }
            }
            ReleaseFreeze();
            _grabCursor = false;
        }

        /// <summary>取消拖动：指针留在当前位置，只清状态并解除限制。</summary>
        private void EndDragCursor()
        {
            ReleaseFreeze();
            _grabCursor = false;
        }

        /// <summary>算出指针此刻应该待的点；窗口被系统改了位置/尺寸时会夹回窗口内。</summary>
        private bool DragCursorPoint(IntPtr hwnd, out int x, out int y)
        {
            x = 0;
            y = 0;
            if (!_grabCursor || hwnd == IntPtr.Zero) return false;

            int rx, ry, w, h;
            if (!Target.TryGetWindowRect(hwnd, out rx, out ry, out w, out h)) return false;

            int pad = CursorInset(hwnd);
            x = (int)Math.Clamp(rx + _grabOffX, rx + pad, rx + Math.Max(pad, w - pad - 1));
            y = (int)Math.Clamp(ry + _grabOffY, ry + pad, ry + Math.Max(pad, h - pad - 1));
            return true;
        }

        /// <summary>
        /// 把指针移到 (x,y)；开启「冻结光标」时顺带钉在这一点，物理鼠标推不动它。
        /// ClipCursor 会通知系统所有顶层窗口重新评估鼠标裁剪区，拖动时每帧都调用是笔没必要的系统开销：
        /// 裁剪点没变就不重复调用。
        /// </summary>
        private void AnchorCursor(int x, int y)
        {
            if (S.FreezeCursor && (!_clipSet || _clipX != x || _clipY != y))
            {
                var r = new Native.RECT { Left = x, Top = y, Right = x + 1, Bottom = y + 1 };
                if (Native.ClipCursor(ref r))
                {
                    _frozen = true;
                    _clipSet = true;
                    _clipX = x;
                    _clipY = y;
                }
            }
            Target.SetCursor(x, y);
        }

        private void Freeze()
        {
            if (!DryRun) ClickSuppressor.FreezePointer(160);
            Native.POINT p;
            if (!Native.GetCursorPos(out p)) return;
            var r = new Native.RECT { Left = p.X, Top = p.Y, Right = p.X + 1, Bottom = p.Y + 1 };
            if (Native.ClipCursor(ref r))
            {
                _frozen = true;
                _clipSet = true;
                _clipX = p.X;
                _clipY = p.Y;
            }
            else if (!DryRun) _frozen = true;
        }

        private void ReleaseFreeze()
        {
            if (_frozen)
            {
                Native.ClipCursor(IntPtr.Zero);
                if (!DryRun) ClickSuppressor.DisarmPointerFreeze();
                _frozen = false;
            }
            _clipSet = false;
        }

        public void Shutdown()
        {
            if (AbsoluteTouchMode.On) AbsoluteTouchMode.Set(false, "退出", DryRun);
            if (NumpadMode.On) NumpadMode.Set(false);
            RadialMenuMode.ResetAll();
            EndDrag();
            if (_threeDragging) EndThreeDrag();
            if (_threeActive) FinishThree(Now());
            FlushMouseRelay("退出");
            ReleaseTouchLeftDown("退出", false);
            MouseAction.ReleaseHeld();   // 防止“按住左键”动作在退出后残留按下状态
            var sysTarget = Target as SystemWindowTarget;
            if (sysTarget != null) sysTarget.Shutdown();
            Reset();
        }
    }

    public static class KeySender
    {
        /// <summary>WPF 的 Key 枚举 → 规范键名。键名表在 <see cref="KeyNames"/>，录制与发送共用一份。</summary>
        public static string KeyName(Key k)
        {
            return KeyNames.Of(KeyInterop.VirtualKeyFromKey(k));
        }

        public static bool SendChord(string spec)
        {
            var batch = BuildChord(spec);
            if (batch == null) return false;
            Injector.Post(batch);
            return true;
        }

        /// <summary>直接注入 Unicode 字符（不受 NumLock 与中文输入法全角标点影响，如小数点 '.'）。</summary>
        public static bool SendUnicodeChar(char ch)
        {
            var down = new Native.INPUT();
            down.type = 1;
            down.u.ki.wVk = 0;
            down.u.ki.wScan = ch;
            down.u.ki.dwFlags = 0x0004u; // KEYEVENTF_UNICODE

            var up = new Native.INPUT();
            up.type = 1;
            up.u.ki.wVk = 0;
            up.u.ki.wScan = ch;
            up.u.ki.dwFlags = 0x0004u | 0x0002u; // KEYEVENTF_UNICODE | KEYEVENTF_KEYUP

            Injector.Post(new[] { down, up });
            return true;
        }

        /// <summary>
        /// 绕过中文输入法拦截发送快捷键（如 F 全屏、[ / ] 切集）：
        /// 若当前焦点窗口处于中文输入状态，临时切至英文发送后再自动恢复原输入法状态。
        /// 全部在后台线程执行，不阻塞 125Hz HID 报文线程。
        /// </summary>
        public static bool SendChordBypassIme(string spec)
        {
            var batch = BuildChord(spec);
            if (batch == null) return false;

            System.Threading.Tasks.Task.Run(() =>
            {
                const uint WM_IME_CONTROL = 0x0283;
                const int IMC_GETCONVERSIONMODE = 0x0001;
                const int IMC_SETCONVERSIONMODE = 0x0002;
                const int IMC_GETOPENSTATUS = 0x0005;
                const int IMC_SETOPENSTATUS = 0x0006;
                const uint SMTO_ABORTIFHUNG = 0x0002;

                IntPtr imeWnd = IntPtr.Zero;
                long prevOpen = 0, prevConv = 0;
                bool switched = false;

                try
                {
                    IntPtr fg = Native.GetForegroundWindow();
                    if (fg != IntPtr.Zero)
                    {
                        IntPtr target = fg;
                        uint pid;
                        uint tid = Native.GetWindowThreadProcessId(fg, out pid);
                        if (tid != 0)
                        {
                            var gti = new Native.GUITHREADINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.GUITHREADINFO)) };
                            if (Native.GetGUIThreadInfo(tid, ref gti) && gti.hwndFocus != IntPtr.Zero)
                                target = gti.hwndFocus;
                        }

                        imeWnd = Native.ImmGetDefaultIMEWnd(target);
                        if (imeWnd == IntPtr.Zero && target != fg)
                            imeWnd = Native.ImmGetDefaultIMEWnd(fg);

                        if (imeWnd != IntPtr.Zero)
                        {
                            IntPtr rOpen, rConv, rTmp;
                            bool okOpen = Native.SendMessageTimeout(imeWnd, WM_IME_CONTROL, (IntPtr)IMC_GETOPENSTATUS, IntPtr.Zero, SMTO_ABORTIFHUNG, 60, out rOpen) != IntPtr.Zero;
                            bool okConv = Native.SendMessageTimeout(imeWnd, WM_IME_CONTROL, (IntPtr)IMC_GETCONVERSIONMODE, IntPtr.Zero, SMTO_ABORTIFHUNG, 60, out rConv) != IntPtr.Zero;
                            prevOpen = okOpen ? rOpen.ToInt64() : 0;
                            prevConv = okConv ? rConv.ToInt64() : 0;

                            if ((okOpen && prevOpen != 0) || (okConv && (prevConv & 1) != 0))
                            {
                                Native.SendMessageTimeout(imeWnd, WM_IME_CONTROL, (IntPtr)IMC_SETCONVERSIONMODE, (IntPtr)(prevConv & ~1L), SMTO_ABORTIFHUNG, 60, out rTmp);
                                Native.SendMessageTimeout(imeWnd, WM_IME_CONTROL, (IntPtr)IMC_SETOPENSTATUS, IntPtr.Zero, SMTO_ABORTIFHUNG, 60, out rTmp);
                                switched = true;
                                System.Threading.Thread.Sleep(15);
                            }
                        }
                    }
                }
                catch { }

                Injector.Post(batch);
                Injector.Flush(100);

                if (switched && imeWnd != IntPtr.Zero)
                {
                    try
                    {
                        System.Threading.Thread.Sleep(30);
                        IntPtr rTmp;
                        Native.SendMessageTimeout(imeWnd, WM_IME_CONTROL, (IntPtr)IMC_SETOPENSTATUS, (IntPtr)prevOpen, SMTO_ABORTIFHUNG, 60, out rTmp);
                        Native.SendMessageTimeout(imeWnd, WM_IME_CONTROL, (IntPtr)IMC_SETCONVERSIONMODE, (IntPtr)prevConv, SMTO_ABORTIFHUNG, 60, out rTmp);
                    }
                    catch { }
                }
            });
            return true;
        }

        public static bool SendKeyDown(string keyName)
        {
            if (string.IsNullOrWhiteSpace(keyName)) return false;
            ushort vk = KeyNames.Vk(keyName.Trim());
            if (vk == 0) return false;
            Injector.Post(new[] { KeyInput(vk, true) });
            return true;
        }

        public static bool SendKeyUp(string keyName)
        {
            if (string.IsNullOrWhiteSpace(keyName)) return false;
            ushort vk = KeyNames.Vk(keyName.Trim());
            if (vk == 0) return false;
            Injector.Post(new[] { KeyInput(vk, false) });
            return true;
        }

        /// <summary>
        /// 分阶段注入组合键（修饰键按下 → 15ms → 主键按下 → 15ms → 主键抬起 → 12ms → 修饰键抬起）。
        /// 解决 Qt（如 WPS Office）/ Electron / Office 等应用异步读取 GetKeyState 时，
        /// 0ms 单批 SendInput 导致修饰键已被抬起、快捷键失效的问题。
        /// </summary>
        public static bool SendChordStaged(string spec)
        {
            List<ushort> mods;
            ushort key;
            if (!ParseChord(spec, out mods, out key)) return false;

            System.Threading.Tasks.Task.Run(() => SendChordStagedSync(mods, key));
            return true;
        }

        /// <summary>按分号依次分阶段发送多步快捷键序列（如 "Ctrl+L;Ctrl+C"）。</summary>
        public static bool SendChordSequenceStaged(string seq)
        {
            if (string.IsNullOrWhiteSpace(seq)) return false;
            string[] parts = seq.Split(';');
            var steps = new List<Tuple<List<ushort>, ushort>>();
            foreach (var raw in parts)
            {
                string step = raw.Trim();
                if (step.Length == 0) continue;
                List<ushort> mods;
                ushort key;
                if (!ParseChord(step, out mods, out key)) return false;
                steps.Add(Tuple.Create(mods, key));
            }
            if (steps.Count == 0) return false;

            System.Threading.Tasks.Task.Run(() =>
            {
                for (int i = 0; i < steps.Count; i++)
                {
                    if (i > 0) System.Threading.Thread.Sleep(65);
                    SendChordStagedSync(steps[i].Item1, steps[i].Item2);
                }
            });
            return true;
        }

        private static void SendChordStagedSync(List<ushort> mods, ushort key)
        {
            const uint WM_IME_CONTROL = 0x0283;
            const int IMC_GETCONVERSIONMODE = 0x0001;
            const int IMC_SETCONVERSIONMODE = 0x0002;
            const int IMC_GETOPENSTATUS = 0x0005;
            const int IMC_SETOPENSTATUS = 0x0006;
            const uint SMTO_ABORTIFHUNG = 0x0002;

            IntPtr imeWnd = IntPtr.Zero;
            long prevOpen = 0, prevConv = 0;
            bool switched = false;

            // 若当前焦点处于中文输入法开启态（如 WPS 文字 + 微信输入法/微软拼音），临时切英文发送再恢复，避免组合键被输入法吞掉
            try
            {
                IntPtr fg = Native.GetForegroundWindow();
                if (fg != IntPtr.Zero)
                {
                    IntPtr target = fg;
                    uint pid;
                    uint tid = Native.GetWindowThreadProcessId(fg, out pid);
                    if (tid != 0)
                    {
                        var gti = new Native.GUITHREADINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.GUITHREADINFO)) };
                        if (Native.GetGUIThreadInfo(tid, ref gti) && gti.hwndFocus != IntPtr.Zero)
                            target = gti.hwndFocus;
                    }

                    imeWnd = Native.ImmGetDefaultIMEWnd(target);
                    if (imeWnd == IntPtr.Zero && target != fg)
                        imeWnd = Native.ImmGetDefaultIMEWnd(fg);

                    if (imeWnd != IntPtr.Zero)
                    {
                        IntPtr rOpen, rConv, rTmp;
                        bool okOpen = Native.SendMessageTimeout(imeWnd, WM_IME_CONTROL, (IntPtr)IMC_GETOPENSTATUS, IntPtr.Zero, SMTO_ABORTIFHUNG, 60, out rOpen) != IntPtr.Zero;
                        bool okConv = Native.SendMessageTimeout(imeWnd, WM_IME_CONTROL, (IntPtr)IMC_GETCONVERSIONMODE, IntPtr.Zero, SMTO_ABORTIFHUNG, 60, out rConv) != IntPtr.Zero;
                        prevOpen = okOpen ? rOpen.ToInt64() : 0;
                        prevConv = okConv ? rConv.ToInt64() : 0;

                        if ((okOpen && prevOpen != 0) || (okConv && (prevConv & 1) != 0))
                        {
                            Native.SendMessageTimeout(imeWnd, WM_IME_CONTROL, (IntPtr)IMC_SETCONVERSIONMODE, (IntPtr)(prevConv & ~1L), SMTO_ABORTIFHUNG, 60, out rTmp);
                            Native.SendMessageTimeout(imeWnd, WM_IME_CONTROL, (IntPtr)IMC_SETOPENSTATUS, IntPtr.Zero, SMTO_ABORTIFHUNG, 60, out rTmp);
                            switched = true;
                            System.Threading.Thread.Sleep(15);
                        }
                    }
                }
            }
            catch { }

            // 逐个按下修饰键（使用标准 VK_CONTROL/VK_SHIFT/VK_MENU + 硬件扫描码，兼容 WPS 文字 / Qt / Office 3 键组合）
            if (mods != null && mods.Count > 0)
            {
                for (int i = 0; i < mods.Count; i++)
                {
                    ushort mvk = NormalizeStagedModifier(mods[i]);
                    Injector.Post(new[] { KeyInput(mvk, true) });
                    Injector.Flush(50);
                    System.Threading.Thread.Sleep(12);
                }
            }

            Injector.Post(new[] { KeyInput(key, true) });
            Injector.Flush(50);
            System.Threading.Thread.Sleep(18);

            Injector.Post(new[] { KeyInput(key, false) });
            Injector.Flush(50);

            if (mods != null && mods.Count > 0)
            {
                System.Threading.Thread.Sleep(12);
                for (int i = mods.Count - 1; i >= 0; i--)
                {
                    ushort mvk = NormalizeStagedModifier(mods[i]);
                    Injector.Post(new[] { KeyInput(mvk, false) });
                    Injector.Flush(50);
                    if (i > 0) System.Threading.Thread.Sleep(10);
                }
            }

            if (switched && imeWnd != IntPtr.Zero)
            {
                try
                {
                    System.Threading.Thread.Sleep(30);
                    IntPtr rTmp;
                    Native.SendMessageTimeout(imeWnd, WM_IME_CONTROL, (IntPtr)IMC_SETOPENSTATUS, (IntPtr)prevOpen, SMTO_ABORTIFHUNG, 60, out rTmp);
                    Native.SendMessageTimeout(imeWnd, WM_IME_CONTROL, (IntPtr)IMC_SETCONVERSIONMODE, (IntPtr)prevConv, SMTO_ABORTIFHUNG, 60, out rTmp);
                }
                catch { }
            }
        }

        private static ushort NormalizeStagedModifier(ushort vk)
        {
            if (vk == 0xA2 || vk == 0xA3) return 0x11; // VK_CONTROL
            if (vk == 0xA0 || vk == 0xA1) return 0x10; // VK_SHIFT
            if (vk == 0xA4 || vk == 0xA5) return 0x12; // VK_MENU (Alt)
            return vk;
        }

        private static bool ParseChord(string spec, out List<ushort> mods, out ushort key)
        {
            mods = null;
            key = 0;
            if (string.IsNullOrWhiteSpace(spec)) return false;
            string[] parts = spec.Split('+');
            mods = new List<ushort>();
            for (int i = 0; i < parts.Length; i++)
            {
                string t = parts[i].Trim();
                if (t.Length == 0) continue;
                ushort vk = KeyNames.Vk(t);
                if (i == parts.Length - 1) key = vk; else if (vk != 0) mods.Add(vk);
            }
            return key != 0;
        }

        /// <summary>把组合键展开成一次 SendInput 的按键序列（按下修饰键 → 主键 → 抬起），整批原子提交。</summary>
        public static Native.INPUT[] BuildChord(string spec)
        {
            List<ushort> mods;
            ushort key;
            // 任何一段解析不出来就整条作废：宁可什么都不发，也不要发半截键
            // （以前 Oem 键解析失败会被当成 0，可能发出一条「只按下 Ctrl」的脏输入）
            if (!KeyNames.TryParse(spec, out mods, out key)) return null;

            var batch = new List<Native.INPUT>(mods.Count * 2 + 2);
            foreach (var m in mods) batch.Add(KeyInput(m, true));
            batch.Add(KeyInput(key, true));
            batch.Add(KeyInput(key, false));
            for (int i = mods.Count - 1; i >= 0; i--) batch.Add(KeyInput(mods[i], false));
            return batch.ToArray();
        }

        private static bool IsExtendedKey(ushort vk)
        {
            return (vk >= 0x21 && vk <= 0x28)   // PgUp, PgDn, End, Home, Left, Up, Right, Down
                || vk == 0x2C                   // PrintScreen
                || vk == 0x2D || vk == 0x2E     // Insert, Delete
                || vk == 0x5B || vk == 0x5C || vk == 0x5D // LWin, RWin, Apps
                || vk == 0x6F                   // NumDivide
                || vk == 0xA3 || vk == 0xA5;    // RControl, RMenu
        }

        private static Native.INPUT KeyInput(ushort vk, bool down)
        {
            var arr = new Native.INPUT[1];
            arr[0].type = 1;
            arr[0].u.ki.wVk = vk;
            arr[0].u.ki.wScan = (ushort)Native.MapVirtualKey(vk, 0);
            uint flags = down ? 0u : 0x0002u;
            if (IsExtendedKey(vk)) flags |= 0x0001u; // KEYEVENTF_EXTENDEDKEY
            arr[0].u.ki.dwFlags = flags;
            return arr[0];
        }
    }
}
