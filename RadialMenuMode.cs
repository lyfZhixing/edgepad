using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace EdgePad
{
    public sealed class RadialVisualState
    {
        public bool Active;
        public ResolvedRadialMenu Menu;
        public bool PopupAtCursor;
        public int CursorX;
        public int CursorY;

        public bool SelectorDown;
        public double Dx;          // 归一化相对向量（以第二指落点为圆心）
        public double Dy;
        public double Radius;
        public double InnerRadius;
        public double OuterRadius;

        public int HoverSector;    // -1 = 中心死区 / 未选中，0..7 = 内环扇区
        public int HoverSub;       // -1 = 未选中二级项，0..N-1 = 二级弧子项
        public int FlashSector;    // -1 = 无闪烁
        public int FlashSub;
        public string StatusHint;  // 中心圆副标题提示
    }

    /// <summary>
    /// 单指底边缘长按 + 第二指滑动选择圆盘菜单（Clutch + Marking Menu）：
    /// - 触发：单指落在底边缘中段（nx ∈ [0.15, 0.85]，避开左下/右下角）静止 ≥ HoldMs（默认 240ms）呼出；
    ///   或在 HoldMs 内第二根手指立刻落到触控板主区时零等待秒开。
    /// - 防冲突：未满 HoldMs 发生横向位移（≥ 0.025）或抬指，立即放弃候选，完整放行原有底边缘滑动/双击手势。
    /// - 选择：以第二指落点为相对圆心，极坐标三段半径控制：
    ///   中心死区（r &lt; InnerRadius）安全取消 / 内环 8 扇区（InnerRadius ≤ r &lt; OuterRadius）/ 外环局部二级弧（r ≥ OuterRadius）。
    /// - 松手执行：食指先松手执行当前项（默认拇指不抬可连发，可配单次自动收起）；拇指先松手时若食指停在有效项则执行并关闭。
    /// </summary>
    public static class RadialMenuMode
    {
        private static volatile bool _active;
        public static bool Active { get { return _active; } }

        /// <summary>打开/关闭事件 (active, reason)。</summary>
        public static event Action<bool, string> Changed;
        /// <summary>HUD 视觉状态更新。</summary>
        public static event Action<RadialVisualState> StateUpdated;
        /// <summary>动作执行回执（profileName, label, actionSpec），供日志与自检观测。</summary>
        public static event Action<string, string, ActionSpec> ActionExecuted;

        // 候选锚点状态（拇指落在底边缘中段，尚未呼出）
        private static bool _pendingAnchor;
        private static bool _sessionActive;         // 当前是否处于连续触控周期（全抬手 n==0 才重置）
        private static bool _gestureDisqualified;   // 本次按压周期已判定为非圆盘手势（滑动/非底边起手/双击保护），抬手前绝不再重新计时
        private static int _anchorId = -1;
        private static double _anchorX0, _anchorY0;
        private static long _anchorDownMs;
        private static long _lastAnchorSampleMs;
        private static long _lastBottomTapLiftMs;   // 上一次底边缘短按抬手时间（用于双击 B.tap2 保护）

        // 激活态状态
        private static ResolvedRadialMenu _activeMenu;
        private static bool _activePopupAtCursor = true;
        private static int _popupCursorX, _popupCursorY;
        private static double _activeInnerR = 0.04;
        private static double _activeOuterR = 0.14;
        private static long _lastActiveSampleMs;

        // 第二指（选择指）状态
        private static bool _selectorActive;
        private static int _selectorId = -1;
        private static double _selRawX0, _selRawY0;
        private static double _lastDx, _lastDy, _lastRadius;
        private static int _hoverSector = -1;
        private static int _hoverSub = -1;
        private static long _lastHoverSoundMs;
        private const int HoverSoundDebounceMs = 35;

        private const double BottomMidXMin = 0.15;
        private const double BottomMidXMax = 0.85;
        private const double HoldMaxDriftX = 0.015;  // 横向严格阈值（约 2mm）：一有左右滑动意图立刻放弃圆盘并拉黑本次周期
        private const double HoldMaxDriftY = 0.025;  // 纵向微抖动容差
        private const int BottomTapMaxMs = 280;
        private const int DoubleTapGuardMs = 300;
        private const int PointerFreezeWindowMs = 200;
        private const int LiftClickSuppressMs = 150;
        private const int LiftGapMs = 120;
        private const double SubArcHalfDeg = 55.0; // 外推进入二级弧时的角度容差半宽

        public static void ResetAll()
        {
            bool wasActive = _active;
            _pendingAnchor = false;
            _sessionActive = false;
            _gestureDisqualified = false;
            _anchorId = -1;
            _lastBottomTapLiftMs = 0;
            _active = false;
            _activeMenu = null;
            _selectorActive = false;
            _selectorId = -1;
            _hoverSector = -1;
            _hoverSub = -1;
            _lastDx = 0;
            _lastDy = 0;
            _lastRadius = 0;
            if (wasActive)
            {
                ClickSuppressor.DisarmPointerFreeze();
                ClickSuppressor.Arm(LiftClickSuppressMs);
                try { var h = Changed; if (h != null) h(false, "重置"); } catch { }
                EmitState(-1, -1, null);
            }
        }

        public static void Close(string reason = null, bool playCancelSound = false)
        {
            if (!_active)
            {
                _pendingAnchor = false;
                _anchorId = -1;
                return;
            }
            _active = false;
            _pendingAnchor = false;
            _anchorId = -1;
            _selectorActive = false;
            _selectorId = -1;
            _hoverSector = -1;
            _hoverSub = -1;
            _lastDx = 0;
            _lastDy = 0;
            _lastRadius = 0;
            _activeMenu = null;

            ClickSuppressor.DisarmPointerFreeze();
            ClickSuppressor.Arm(LiftClickSuppressMs);
            if (playCancelSound && SoundFx.Enabled) SoundFx.RadialClose();
            try { var h = Changed; if (h != null) h(false, reason); } catch { }
            EmitState(-1, -1, null);
        }

        /// <summary>手动预览圆盘（设置界面「预览圆盘」按钮用，不锁定光标）。</summary>
        public static void OpenPreview(RadialSettings radial, ResolvedRadialMenu menu = null)
        {
            if (radial == null) radial = RadialSettings.CreateDefault();
            radial.EnsureValid();
            _activeMenu = menu ?? radial.ResolveFor(ForegroundApp.GetProcessName(), ForegroundApp.GetWindowTitle());
            _activePopupAtCursor = false; // 预览时居中显示更清晰
            _activeInnerR = radial.InnerRadius;
            _activeOuterR = radial.OuterRadius;
            _hoverSector = -1;
            _hoverSub = -1;
            _selectorActive = false;
            _selectorId = -1;
            _lastDx = 0; _lastDy = 0; _lastRadius = 0;
            EmitState(-1, -1, "预览模式", forceActive: true);
        }

        /// <summary>
        /// 在 Engine.OnSample 中拦截触控报文（优先级：NumpadMode &gt; RadialMenuMode &gt; VideoMode &gt; 常规手势）。
        /// 返回 true 表示本帧已被圆盘菜单接管消费，Engine 不应再按常规手势处理。
        /// </summary>
        public static bool HandleSample(List<Contact> contacts, int cc, int maxX, int maxY, long now, Settings s, bool dryRun = false)
        {
            var radial = s != null ? s.Radial : null;
            if (radial == null || !radial.Enabled || (radial.DisableInVideoMode && VideoMode.On))
            {
                if (_active) Close("已关闭");
                _pendingAnchor = false;
                return false;
            }

            int n = contacts == null ? 0 : contacts.Count;
            double invX = 1.0 / Math.Max(1, maxX);
            double invY = 1.0 / Math.Max(1, maxY);

            // ---- A. 已激活状态：完整接管所有触控报文 ----
            if (_active)
            {
                _lastActiveSampleMs = now;
                if (!dryRun) ClickSuppressor.FreezePointer(PointerFreezeWindowMs);

                if (n == 0)
                {
                    // 全抬手：若选择指之前停在有效项上则执行并关闭
                    bool fired = _selectorActive && TryExecuteHovered(s.SoundFeedback, dryRun);
                    Close("松手", playCancelSound: !fired && !dryRun && s.SoundFeedback);
                    return true;
                }

                Contact anchor = FindContact(contacts, _anchorId);
                if (anchor == null)
                {
                    // 拇指（锚定指）先松手：若食指停在有效项则立即执行并关闭
                    bool fired = _selectorActive && TryExecuteHovered(s.SoundFeedback, dryRun);
                    Close("拇指松手", playCancelSound: !fired && !dryRun && s.SoundFeedback);
                    return true;
                }

                // 查找选择指（优先延续已有 _selectorId，否则取第一个非锚定指）
                Contact sel = _selectorActive ? FindContact(contacts, _selectorId) : null;
                if (sel == null && !_selectorActive)
                {
                    for (int i = 0; i < n; i++)
                    {
                        if (contacts[i].Id != _anchorId) { sel = contacts[i]; break; }
                    }
                }

                if (sel != null)
                {
                    if (!_selectorActive)
                    {
                        _selectorActive = true;
                        _selectorId = sel.Id;
                        _selRawX0 = sel.X;
                        _selRawY0 = sel.Y;
                        _lastDx = 0;
                        _lastDy = 0;
                        _lastRadius = 0;
                        _hoverSector = -1;
                        _hoverSub = -1;
                        EmitState(-1, -1, null);
                        return true;
                    }

                    int prevSec = _hoverSector;
                    int prevSub = _hoverSub;
                    UpdateSelection(sel.X, sel.Y, maxX, maxY);
                    if (!dryRun && s.SoundFeedback && SoundFx.Enabled
                        && (_hoverSector != prevSec || _hoverSub != prevSub))
                    {
                        long nowMs = Environment.TickCount64;
                        if (nowMs - _lastHoverSoundMs >= HoverSoundDebounceMs)
                        {
                            _lastHoverSoundMs = nowMs;
                            if (_hoverSector == -1 && prevSec >= 0) SoundFx.RadialBack();
                            else if (_hoverSub >= 0) SoundFx.RadialSub();
                            else if (_hoverSector >= 0) SoundFx.RadialHover();
                        }
                    }
                    EmitState(-1, -1, null);
                    return true;
                }
                else
                {
                    // 选择指刚松手（但拇指还按着）
                    if (_selectorActive)
                    {
                        int execSector = _hoverSector;
                        int execSub = _hoverSub;
                        _selectorActive = false;
                        _selectorId = -1;
                        _lastDx = 0;
                        _lastDy = 0;
                        _lastRadius = 0;

                        bool fired = TryExecuteHovered(s.SoundFeedback, dryRun);
                        _hoverSector = -1;
                        _hoverSub = -1;

                        if (fired && radial.AutoCloseOnRelease)
                        {
                            Close("执行后自动收起");
                        }
                        else
                        {
                            EmitState(fired ? execSector : -1, fired ? execSub : -1, fired ? "已执行（可继续滑动）" : null);
                        }
                    }
                    return true;
                }
            }

            // ---- B. 未激活状态：检测底边缘中段单指长按 / 第二指零等待快开 ----
            if (n == 0)
            {
                // 若刚才是一次底边缘短轻点（可能紧接着第二击触发 B.tap2），记录抬手时间用于双击保护
                if (_pendingAnchor && (now - _anchorDownMs <= BottomTapMaxMs))
                    _lastBottomTapLiftMs = now;
                _pendingAnchor = false;
                _sessionActive = false;
                _gestureDisqualified = false;
                _anchorId = -1;
                return false;
            }

            // 本次按压周期已拉黑（例如已发生横向滑动、从主区滑入底边、或双击保护中），全抬手前绝不再触发
            if (_gestureDisqualified)
            {
                return false;
            }

            double bandB = Math.Max(0.08, Math.Min(0.25, s.BandB));

            // 单指落点 / 保持静止检测
            if (n == 1 && cc <= 1)
            {
                var c = contacts[0];
                double nx = Math.Max(0, Math.Min(1, c.X * invX));
                double ny = Math.Max(0, Math.Min(1, c.Y * invY));

                if (!_sessionActive)
                {
                    _sessionActive = true;
                    // 仅当全抬手后的首发落点位于底边缘中段，且不处于底边缘双击保护窗口内，才进入候选
                    if (IsInBottomMidZone(nx, ny, bandB)
                        && (_lastBottomTapLiftMs == 0 || now - _lastBottomTapLiftMs >= DoubleTapGuardMs))
                    {
                        _pendingAnchor = true;
                        _anchorId = c.Id;
                        _anchorX0 = nx;
                        _anchorY0 = ny;
                        _anchorDownMs = now;
                        _lastAnchorSampleMs = now;
                    }
                    else
                    {
                        _gestureDisqualified = true;
                    }
                    return false;
                }

                if (!_pendingAnchor || c.Id != _anchorId)
                {
                    _pendingAnchor = false;
                    _gestureDisqualified = true;
                    _anchorId = -1;
                    return false;
                }

                _lastAnchorSampleMs = now;
                double dx = Math.Abs(nx - _anchorX0);
                double dy = Math.Abs(ny - _anchorY0);
                if (dx >= HoldMaxDriftX || dy >= HoldMaxDriftY)
                {
                    // 检测到滑动（尤其是横向左右滑）：立刻拉黑本次按压周期，彻底让位给底边缘滑动手势（B.left / B.right），半路绝不复燃
                    _pendingAnchor = false;
                    _gestureDisqualified = true;
                    _anchorId = -1;
                    return false;
                }

                if (!radial.TwoFingerOnly && now - _anchorDownMs >= ClampHoldMs(radial.HoldMs))
                {
                    OpenMenu(now, radial, s.SoundFeedback, dryRun);
                    return true;
                }
                return false;
            }

            // 高手极速通道（零等待）：拇指已在底边缘中段静止，第二根手指立刻落到触控板主区
            if (_pendingAnchor && n == 2)
            {
                Contact anchor = FindContact(contacts, _anchorId);
                if (anchor != null)
                {
                    double anx = Math.Max(0, Math.Min(1, anchor.X * invX));
                    double any = Math.Max(0, Math.Min(1, anchor.Y * invY));
                    double adx = Math.Abs(anx - _anchorX0);
                    double ady = Math.Abs(any - _anchorY0);

                    Contact other = contacts[0].Id == _anchorId ? contacts[1] : contacts[0];
                    double ony = Math.Max(0, Math.Min(1, other.Y * invY));

                    if (adx < HoldMaxDriftX && ady < HoldMaxDriftY && ony < 1.0 - bandB * 0.5)
                    {
                        OpenMenu(now, radial, s.SoundFeedback, dryRun);
                        // 立刻将第二根手指登记为选择指
                        _selectorActive = true;
                        _selectorId = other.Id;
                        _selRawX0 = other.X;
                        _selRawY0 = other.Y;
                        _lastDx = 0;
                        _lastDy = 0;
                        _lastRadius = 0;
                        _hoverSector = -1;
                        _hoverSub = -1;
                        EmitState(-1, -1, null);
                        return true;
                    }
                }
            }

            // 其余多指场景：拉黑本次周期并放行原有双指/三指/五指手势
            _pendingAnchor = false;
            _gestureDisqualified = true;
            _anchorId = -1;
            return false;
        }

        /// <summary>
        /// 界面定时器驱动：
        /// 1. 精准触控板在手指完全静止时会暂停上报 HID 帧，因此必须由 Tick 触发到点长按呼出。
        /// 2. 兜底抬手超时关闭。
        /// 返回 true 表示本帧刚呼出或处于激活态（Engine 应 Reset 常规边缘态）。
        /// </summary>
        public static bool Tick(long now, Settings s, bool dryRun = false)
        {
            var radial = s != null ? s.Radial : null;
            if (radial == null || !radial.Enabled || (radial.DisableInVideoMode && VideoMode.On))
            {
                if (_active) Close("已关闭");
                _pendingAnchor = false;
                return false;
            }

            if (_pendingAnchor && !_active && !_gestureDisqualified && !radial.TwoFingerOnly)
            {
                // 注意：Windows PTP 在单指静止时可能会停止发包直到抬手或移动，但抬手本身一定会发一帧 ContactCount=0 报文！
                // 所以只要没收到 n=0 报文且未被拉黑，手指就是静止按着的；到 HoldMs 即可呼出。
                if (now - _anchorDownMs >= ClampHoldMs(radial.HoldMs))
                {
                    OpenMenu(now, radial, s.SoundFeedback, dryRun);
                    return true;
                }
            }

            if (_active && _lastActiveSampleMs > 0 && now - _lastActiveSampleMs > 30000)
            {
                // 极罕见的 30s 无任何报文保护性退出（防设备休眠卡死）
                Close("超时自动关闭");
            }

            return _active;
        }

        private static bool IsInBottomMidZone(double nx, double ny, double bandB)
        {
            return ny >= 1.0 - bandB && nx >= BottomMidXMin && nx <= BottomMidXMax;
        }

        private static int ClampHoldMs(int ms)
        {
            if (ms < 150) return 150;
            if (ms > 800) return 800;
            return ms;
        }

        private static Contact FindContact(List<Contact> contacts, int id)
        {
            if (contacts == null || id < 0) return null;
            for (int i = 0; i < contacts.Count; i++)
                if (contacts[i].Id == id) return contacts[i];
            return null;
        }

        private static void OpenMenu(long now, RadialSettings radial, bool soundFeedback, bool dryRun)
        {
            radial.EnsureValid();
            string proc = ForegroundApp.GetProcessName();
            string title = ForegroundApp.GetWindowTitle();
            _activeMenu = radial.ResolveFor(proc, title);
            _activePopupAtCursor = radial.PopupAtCursor;
            _activeInnerR = radial.InnerRadius;
            _activeOuterR = radial.OuterRadius;

            Native.POINT pt;
            if (!dryRun && Native.GetCursorPos(out pt))
            {
                _popupCursorX = pt.X;
                _popupCursorY = pt.Y;
            }

            _pendingAnchor = false;
            _active = true;
            _lastActiveSampleMs = now;
            _selectorActive = false;
            _selectorId = -1;
            _hoverSector = -1;
            _hoverSub = -1;
            _lastDx = 0;
            _lastDy = 0;
            _lastRadius = 0;

            if (!dryRun)
            {
                ClickSuppressor.FreezePointer(PointerFreezeWindowMs);
                ClickSuppressor.Arm(LiftClickSuppressMs);
                if (soundFeedback && SoundFx.Enabled) SoundFx.RadialOpen();
            }

            string openDetail = _activeMenu.ProfileName
                + (string.IsNullOrEmpty(proc) ? "" : (" · proc=" + proc + "→" + _activeMenu.ProcessName));
            try { var h = Changed; if (h != null) h(true, openDetail); } catch { }
            EmitState(-1, -1, null);
        }

        private static void UpdateSelection(double rawX, double rawY, int maxX, int maxY)
        {
            double scale = Math.Max(1.0, Math.Max(maxX, maxY));
            double dx = (rawX - _selRawX0) / scale;
            double dy = (rawY - _selRawY0) / scale;
            double r = Math.Sqrt(dx * dx + dy * dy);

            _lastDx = dx;
            _lastDy = dy;
            _lastRadius = r;

            // 1. 中心死区：安全取消
            if (r < _activeInnerR)
            {
                _hoverSector = -1;
                _hoverSub = -1;
                return;
            }

            // 计算顺时针角度（0° = 正上 12 点，90° = 正右 3 点，180° = 正下 6 点，270° = 正左 9 点）
            double deg = Math.Atan2(dx, -dy) * (180.0 / Math.PI);
            if (deg < 0) deg += 360.0;
            int sectorFromAngle = ((int)Math.Floor((deg + 22.5) / 45.0)) % RadialProfile.SectorCount;

            // 2. 内环第一层
            if (r < _activeOuterR)
            {
                _hoverSector = sectorFromAngle;
                _hoverSub = -1;
                return;
            }

            // 3. 外环第二层：若当前扇区有二级子项，锁定该扇区并在局部二级弧内选择子项
            int targetSector = _hoverSector >= 0 ? _hoverSector : sectorFromAngle;
            var secObj = (_activeMenu != null && targetSector >= 0 && targetSector < _activeMenu.Sectors.Length)
                ? _activeMenu.Sectors[targetSector] : null;
            var item = secObj != null ? secObj.Item : null;

            if (item != null && item.HasChildren)
            {
                double centerDeg = targetSector * 45.0;
                double delta = NormalizeAngleDiff(deg - centerDeg);

                // 若手指偏离当前扇区二级弧太远（> 75°），切换到新方向扇区
                if (Math.Abs(delta) > 75.0)
                {
                    targetSector = sectorFromAngle;
                    secObj = _activeMenu.Sectors[targetSector];
                    item = secObj != null ? secObj.Item : null;
                    _hoverSector = targetSector;
                    if (item == null || !item.HasChildren)
                    {
                        _hoverSub = -1;
                        return;
                    }
                    centerDeg = targetSector * 45.0;
                    delta = NormalizeAngleDiff(deg - centerDeg);
                }

                _hoverSector = targetSector;
                int count = item.Children.Count;
                if (count == 1)
                {
                    _hoverSub = 0;
                }
                else
                {
                    double clamped = Math.Max(-SubArcHalfDeg, Math.Min(SubArcHalfDeg, delta));
                    double t = (clamped + SubArcHalfDeg) / (2.0 * SubArcHalfDeg); // [0, 1]
                    int idx = (int)Math.Floor(t * count);
                    if (idx < 0) idx = 0;
                    if (idx >= count) idx = count - 1;
                    _hoverSub = idx;
                }
            }
            else
            {
                // 没有二级子项：停留在外圈也视为选中对应的一级扇区
                _hoverSector = sectorFromAngle;
                _hoverSub = -1;
            }
        }

        private static double NormalizeAngleDiff(double d)
        {
            while (d > 180.0) d -= 360.0;
            while (d < -180.0) d += 360.0;
            return d;
        }

        private static bool TryExecuteHovered(bool soundFeedback, bool dryRun)
        {
            if (_activeMenu == null || _hoverSector < 0 || _hoverSector >= _activeMenu.Sectors.Length)
                return false;

            var sec = _activeMenu.Sectors[_hoverSector];
            if (sec == null || sec.Item == null) return false;

            RadialItem target = sec.Item;
            if (_hoverSub >= 0 && target.HasChildren && _hoverSub < target.Children.Count)
            {
                target = target.Children[_hoverSub];
            }

            if (target == null || !target.HasAction) return false;

            string profileName = _activeMenu.ProfileName ?? "通用";
            string label = string.IsNullOrEmpty(target.Label) ? target.Action.Display : target.Label;

            if (!dryRun)
            {
                bool ok = ExecuteAction(target.Action);
                if (ok && soundFeedback && SoundFx.Enabled) SoundFx.RadialConfirm();
            }

            try
            {
                var h = ActionExecuted;
                if (h != null) h(profileName, label, target.Action);
            }
            catch { }

            return true;
        }

        public static bool ExecuteAction(ActionSpec spec)
        {
            if (spec == null || !spec.Enabled) return false;
            if (string.IsNullOrEmpty(spec.Kind) || spec.Kind == "none") return false;

            if (spec.Kind == "topmost")
            {
                bool isTop;
                return ForegroundApp.ToggleForegroundTopmost(out isTop);
            }
            if (spec.Kind == "videomode")
            {
                VideoMode.Toggle();
                return true;
            }
            if (spec.Kind == "numpad")
            {
                NumpadMode.Toggle("圆盘菜单");
                return true;
            }
            if (spec.Kind == "keys")
            {
                if (Engine.IsLockAction(spec))
                {
                    try { return Native.LockWorkStation(); }
                    catch { return false; }
                }
                return KeySender.SendChordStaged(spec.Value);
            }
            if (spec.Kind == "keyseq")
            {
                return KeySender.SendChordSequenceStaged(spec.Value);
            }
            if (spec.Kind == "windowmax")
            {
                return ForegroundApp.MaximizeForegroundWindow();
            }
            if (spec.Kind == "windowcycle")
            {
                return ForegroundApp.ToggleForegroundMaximize();
            }

            return Engine.Run(spec);
        }

        /// <summary>按分号依次发送多步快捷键序列（如 "Ctrl+L;Ctrl+C" 或 "Alt+H;G;A;C"）。</summary>
        public static bool SendKeySequence(string seq)
        {
            if (string.IsNullOrWhiteSpace(seq)) return false;
            string[] steps = seq.Split(';');
            var batches = new List<Native.INPUT[]>();
            foreach (var raw in steps)
            {
                string step = raw.Trim();
                if (step.Length == 0) continue;
                var b = KeySender.BuildChord(step);
                if (b == null) return false;
                batches.Add(b);
            }
            if (batches.Count == 0) return false;

            Task.Run(() =>
            {
                for (int i = 0; i < batches.Count; i++)
                {
                    if (i > 0) Thread.Sleep(55);
                    Injector.Post(batches[i]);
                    Injector.Flush(80);
                }
            });
            return true;
        }

        private static void EmitState(int flashSector, int flashSub, string hint, bool forceActive = false)
        {
            var h = StateUpdated;
            if (h == null) return;
            try
            {
                h(new RadialVisualState
                {
                    Active = forceActive || _active,
                    Menu = _activeMenu,
                    PopupAtCursor = _activePopupAtCursor,
                    CursorX = _popupCursorX,
                    CursorY = _popupCursorY,
                    SelectorDown = _selectorActive,
                    Dx = _lastDx,
                    Dy = _lastDy,
                    Radius = _lastRadius,
                    InnerRadius = _activeInnerR,
                    OuterRadius = _activeOuterR,
                    HoverSector = _hoverSector,
                    HoverSub = _hoverSub,
                    FlashSector = flashSector,
                    FlashSub = flashSub,
                    StatusHint = hint
                });
            }
            catch { }
        }
    }
}
