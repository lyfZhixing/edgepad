using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace EdgePad
{
    public struct AbsTouchVisualPoint
    {
        public uint PointerId;
        public int ScreenX;
        public int ScreenY;
        public bool IsDown;
        public bool IsDragMode;
    }

    public sealed class AbsTouchVisualFrame
    {
        public AbsTouchVisualPoint[] Points;
        public int Count;
        public Native.RECT TargetRect;
        public bool IsWindowTarget;
        public long TimestampMs;
    }

    /// <summary>
    /// 实验性新模式：Windows 精密触控板全屏/窗口绝对映射（类灵犀悬浮触控 · 纯电容触屏语义）。
    /// <para>
    /// 核心能力：
    /// 1. 将触控板绝对坐标经 Padding 外延、多屏负坐标映射与 One Euro Filter 防抖后，通过 PT_TOUCH 虚拟触屏注入；
    /// 2. 支持「当前屏幕 / 主屏幕 / 当前活动窗口（DWM 可视边界）」三种映射目标；
    /// 3. 活跃期通过 ClickSuppressor 抑制触控板原生光标与滚轮，同时放行 PT_TOUCH 提升事件与外接实体鼠标；
    /// 4. 补齐桌面高频手势：双指轻点快捷右键、单指双击按住框选拖拽（Tap-and-Drag）；
    /// 5. 多重防幽灵触点兜底：模式关闭、热键退出、锁屏、400ms 断流均强制补发 POINTER_FLAG_UP | POINTER_FLAG_CANCELED。
    /// </para>
    /// </summary>
    public static class AbsoluteTouchMode
    {
        private const uint MONITOR_DEFAULTTOPRIMARY = 0x00000001;
        private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;
        private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;

        private const int ActiveFreezeWindowMs = 120;
        private const int LiftFreezeWindowMs = 75;
        private const int WatchdogTimeoutMs = 400;

        // 双指快捷右键参数
        private const int TwoFingerTapMaxMs = 260;
        private const double TwoFingerTapMaxMovePx = 24.0;

        // 单指双击按住拖拽（Tap-and-Drag）参数
        private const int TapMaxMs = 200;
        private const double TapMaxMovePx = 18.0;
        private const int DoubleTapGapMs = 280;
        private const double DoubleTapMaxDistPx = 42.0;
        private const double DragEngageDistPx = 10.0;

        private sealed class ContactState
        {
            public int HidId;
            public uint PointerId;
            public double StartX;
            public double StartY;
            public double X;
            public double Y;
            public long DownMs;
            public long LastMs;
            public bool SeenThisFrame;
            public readonly OneEuroFilter2D Filter = new OneEuroFilter2D(1.4, 0.008, 1.0);
        }

        private static readonly object Gate = new object();
        private static readonly Dictionary<int, ContactState> Active = new Dictionary<int, ContactState>(10);
        private static readonly List<int> RemoveIds = new List<int>(10);
        private static readonly TouchInjectPoint[] FrameBuf = new TouchInjectPoint[TouchInjector.MaxContacts];
        private static readonly AbsTouchVisualPoint[] VisualBuf = new AbsTouchVisualPoint[TouchInjector.MaxContacts];

        private static volatile bool _on;
        private static int _usedSlotMask;
        private static long _lastFrameMs;
        private static bool _hasLockedRect;
        private static Native.RECT _lockedRect;
        private static bool _lockedIsWindow;

        // 每次从 0 指开始到全部抬手的整段手势统计（用于双指快捷右键与单击记录）
        private static int _gesturePeakFingers;
        private static long _gestureStartMs;
        private static double _twoFingerMaxMove;
        private static double _twoFingerMidX, _twoFingerMidY;

        // Tap-and-Drag 状态
        private static bool _hasRecentSingleTap;
        private static long _lastSingleTapUpMs;
        private static double _lastSingleTapX, _lastSingleTapY;
        private static bool _tapDragCandidate;
        private static bool _tapDragActive;
        private static int _tapDragHidId = -1;

        public static bool On { get { return _on; } }
        public static int ActiveContactCount { get { lock (Gate) return Active.Count; } }

        public static event Action<bool, string> Changed;
        public static event Action<AbsTouchVisualFrame> VisualUpdated;
        public static event Action<string> ActionFeedback;

        /// <summary>开启前确认回调（用于弹窗告知实验性风险与退出方式）。返回 false 则中止开启；dryRun 与关闭不触发。</summary>
        public static Func<string, bool> ConfirmEnable;

        /// <summary>仅给 DryRun 自检观测每一帧生成的 PT_TOUCH 注入数组。</summary>
        public static event Action<TouchInjectPoint[], int> DryRunInjected;

        public static void Set(bool on, string reason = null, bool dryRun = false)
        {
            if (_on == on) return;

            if (on)
            {
                if (!dryRun)
                {
                    var confirm = ConfirmEnable;
                    if (confirm != null && !confirm(reason)) return;
                }

                // 与小键盘、圆盘互斥，避免两个全板独占模式互相抢占
                if (NumpadMode.On) NumpadMode.Set(false, "切换至全屏触控");
                if (RadialMenuMode.Active) RadialMenuMode.Close("切换至全屏触控");

                lock (Gate)
                {
                    ResetTransientLocked();
                }
                _on = true;
                if (!dryRun)
                {
                    TouchInjector.EnsureStarted();
                }
            }
            else
            {
                _on = false;
                CancelAllActive(reason ?? "关闭模式", dryRun);
                if (!dryRun)
                {
                    ClickSuppressor.DisarmAbsoluteTouch();
                    TouchInjector.ReleaseDevice();
                }
            }

            try { var h = Changed; if (h != null) h(on, reason); } catch { }
        }

        public static void Toggle(string reason = null)
        {
            Set(!_on, reason);
        }

        /// <summary>强制取消所有活跃触点（补发 UP | CANCELED），避免残留幽灵手指导致桌面假死。</summary>
        public static void CancelAllActive(string reason, bool dryRun = false)
        {
            int count = 0;
            bool releaseDrag = false;
            Native.RECT rect;
            bool isWin;

            lock (Gate)
            {
                if (_tapDragActive)
                {
                    releaseDrag = true;
                    _tapDragActive = false;
                }
                foreach (var kv in Active)
                {
                    if (count >= FrameBuf.Length) break;
                    var st = kv.Value;
                    FrameBuf[count++] = new TouchInjectPoint
                    {
                        PointerId = st.PointerId,
                        X = (int)Math.Round(st.X),
                        Y = (int)Math.Round(st.Y),
                        Flags = TouchInjector.POINTER_FLAG_UP | TouchInjector.POINTER_FLAG_CANCELED
                    };
                }
                rect = _lockedRect;
                isWin = _lockedIsWindow;
                ResetTransientLocked();
            }

            if (releaseDrag && !dryRun) SendLeftButton(false);

            if (count > 0)
            {
                if (dryRun) EmitDryRun(FrameBuf, count);
                else TouchInjector.SubmitCancelImmediate(FrameBuf, count);
            }

            EmitVisual(null, 0, rect, isWin, Environment.TickCount64);
        }

        private static void ResetTransientLocked()
        {
            Active.Clear();
            RemoveIds.Clear();
            _usedSlotMask = 0;
            _lastFrameMs = 0;
            _hasLockedRect = false;
            _gesturePeakFingers = 0;
            _gestureStartMs = 0;
            _twoFingerMaxMove = 0;
            _hasRecentSingleTap = false;
            _tapDragCandidate = false;
            _tapDragActive = false;
            _tapDragHidId = -1;
        }

        /// <summary>
        /// 将触控板归一化坐标 (nx, ny) ∈ [0,1]² 经过四周安全内缩 Padding 外延映射至目标屏幕矩形（支持多屏负坐标）。
        /// </summary>
        public static void MapNormalizedToScreen(
            double nx, double ny, double padding,
            Native.RECT target,
            out double sx, out double sy)
        {
            if (double.IsNaN(padding) || padding < 0.0) padding = 0.0;
            if (padding > 0.15) padding = 0.15;

            double span = Math.Max(0.1, 1.0 - 2.0 * padding);
            double u = (nx - padding) / span;
            double v = (ny - padding) / span;
            if (u < 0.0) u = 0.0; else if (u > 1.0) u = 1.0;
            if (v < 0.0) v = 0.0; else if (v > 1.0) v = 1.0;

            int width = Math.Max(1, target.Right - target.Left - 1);
            int height = Math.Max(1, target.Bottom - target.Top - 1);
            sx = target.Left + u * width;
            sy = target.Top + v * height;
        }

        public sealed class MonitorTargetInfo
        {
            public string Id;
            public string Label;
            public Native.RECT Bounds;
            public bool IsPrimary;
        }

        private const uint MONITORINFOF_PRIMARY = 0x00000001;

        /// <summary>枚举当前所有已连接显示器（物理像素边界，主屏排在首位），供多屏锁定使用。</summary>
        public static List<MonitorTargetInfo> GetMonitors()
        {
            var raw = new List<(Native.RECT Bounds, bool Primary)>();
            Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr hdc, ref Native.RECT rc, IntPtr data) =>
            {
                var mi = new Native.MONITORINFO { cbSize = Marshal.SizeOf(typeof(Native.MONITORINFO)) };
                if (Native.GetMonitorInfoW(hMon, ref mi))
                {
                    raw.Add((mi.rcMonitor, (mi.dwFlags & MONITORINFOF_PRIMARY) != 0));
                }
                return true;
            }, IntPtr.Zero);

            if (raw.Count == 0)
            {
                raw.Add((new Native.RECT
                {
                    Left = 0,
                    Top = 0,
                    Right = Math.Max(1, Native.GetSystemMetrics(0)),
                    Bottom = Math.Max(1, Native.GetSystemMetrics(1))
                }, true));
            }

            // 稳定排序：主屏优先，其余按左上角坐标从左到右、从上到下排列
            raw.Sort((a, b) =>
            {
                if (a.Primary != b.Primary) return a.Primary ? -1 : 1;
                int cx = a.Bounds.Left.CompareTo(b.Bounds.Left);
                return cx != 0 ? cx : a.Bounds.Top.CompareTo(b.Bounds.Top);
            });

            var result = new List<MonitorTargetInfo>(raw.Count);
            for (int i = 0; i < raw.Count; i++)
            {
                var item = raw[i];
                int w = Math.Max(1, item.Bounds.Right - item.Bounds.Left);
                int h = Math.Max(1, item.Bounds.Bottom - item.Bounds.Top);
                result.Add(new MonitorTargetInfo
                {
                    Id = "screen:" + i,
                    Label = "显示器 " + (i + 1) + (item.Primary ? "（主）" : "") + " " + w + "×" + h,
                    Bounds = item.Bounds,
                    IsPrimary = item.Primary
                });
            }
            return result;
        }

        /// <summary>解析当前目标映射区域（主显示器 / 指定编号显示器 / 当前光标所在显示器 / 前台活动窗口）。</summary>
        public static Native.RECT ResolveTargetRect(Settings s, out bool isWindow)
        {
            isWindow = false;
            string mode = s != null && !string.IsNullOrEmpty(s.AbsTouchTarget) ? s.AbsTouchTarget : "primary";

            if (string.Equals(mode, "window", StringComparison.OrdinalIgnoreCase))
            {
                IntPtr hwnd = Native.GetForegroundWindow();
                if (hwnd != IntPtr.Zero)
                {
                    Native.RECT wr;
                    bool got = Native.DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out wr, Marshal.SizeOf(typeof(Native.RECT))) == 0;
                    if (!got) got = Native.GetWindowRect(hwnd, out wr);
                    if (got && (wr.Right - wr.Left) >= 80 && (wr.Bottom - wr.Top) >= 80)
                    {
                        isWindow = true;
                        return wr;
                    }
                }
            }

            if (mode.StartsWith("screen:", StringComparison.OrdinalIgnoreCase))
            {
                int idx;
                if (int.TryParse(mode.Substring("screen:".Length), out idx) && idx >= 0)
                {
                    var mons = GetMonitors();
                    if (idx < mons.Count) return mons[idx].Bounds;
                }
                return GetMonitorRect(new Native.POINT { X = 0, Y = 0 }, MONITOR_DEFAULTTOPRIMARY);
            }

            if (string.Equals(mode, "primary", StringComparison.OrdinalIgnoreCase))
            {
                return GetMonitorRect(new Native.POINT { X = 0, Y = 0 }, MONITOR_DEFAULTTOPRIMARY);
            }

            Native.POINT cursor;
            if (!Native.GetCursorPos(out cursor)) cursor = new Native.POINT { X = 0, Y = 0 };
            return GetMonitorRect(cursor, MONITOR_DEFAULTTONEAREST);
        }

        private static Native.RECT GetMonitorRect(Native.POINT pt, uint flags)
        {
            IntPtr hMon = Native.MonitorFromPoint(pt, flags);
            if (hMon != IntPtr.Zero)
            {
                var mi = new Native.MONITORINFO { cbSize = Marshal.SizeOf(typeof(Native.MONITORINFO)) };
                if (Native.GetMonitorInfoW(hMon, ref mi))
                    return mi.rcMonitor;
            }
            return new Native.RECT
            {
                Left = 0,
                Top = 0,
                Right = Math.Max(1, Native.GetSystemMetrics(0)),
                Bottom = Math.Max(1, Native.GetSystemMetrics(1))
            };
        }

        /// <summary>
        /// 处理一帧完整的精密触控板报文。
        /// </summary>
        public static void HandleSample(
            List<Contact> contacts, int cc, int maxX, int maxY,
            long now, Settings s, bool dryRun,
            Native.RECT? overrideRect = null)
        {
            if (!_on) return;

            double mx = maxX > 0 ? maxX : 1800.0;
            double my = maxY > 0 ? maxY : 1275.0;
            double padding = s != null ? s.AbsTouchPadding : 0.04;
            bool useFilter = s == null || s.AbsTouchFilter;
            bool twoFingerRight = s == null || s.AbsTouchTwoFingerRightClick;
            bool tapAndDrag = s == null || s.AbsTouchTapAndDrag;
            bool showOverlay = s == null || s.AbsTouchOverlay;

            if (!dryRun)
            {
                TouchInjector.SetFeedbackMode(showOverlay
                    ? TouchInjector.POINTER_FEEDBACK_NONE
                    : TouchInjector.POINTER_FEEDBACK_INDIRECT);
            }

            int injectCount = 0;
            bool isTransition = false;
            int visualCount = 0;
            bool triggerRightClick = false;
            int rightClickX = 0, rightClickY = 0;
            bool sendDragDown = false, sendDragUp = false;
            bool moveDragCursor = false;
            int dragCursorX = 0, dragCursorY = 0;
            Native.RECT targetRect;
            bool isWindowTarget;

            lock (Gate)
            {
                // 筛选有效触点（过滤硬件 Confidence=false 的手掌误触）
                int rawCount = contacts == null ? 0 : contacts.Count;
                int validCount = 0;
                for (int i = 0; i < rawCount; i++)
                {
                    var c = contacts[i];
                    if (c.Confidence) validCount++;
                }

                // 锁定目标映射矩形：从 0 指落指时重新采样，触摸期间保持稳定不跳变
                if (Active.Count == 0 && !_tapDragActive)
                {
                    if (overrideRect.HasValue)
                    {
                        _lockedRect = overrideRect.Value;
                        _lockedIsWindow = false;
                    }
                    else
                    {
                        _lockedRect = ResolveTargetRect(s, out _lockedIsWindow);
                    }
                    _hasLockedRect = true;
                }
                else if (!_hasLockedRect)
                {
                    _lockedRect = overrideRect ?? ResolveTargetRect(s, out _lockedIsWindow);
                    _hasLockedRect = true;
                }

                targetRect = _lockedRect;
                isWindowTarget = _lockedIsWindow;

                // 若当前已进入 Tap-and-Drag（鼠标左键拖拽）模式，直接接管单指移动，不发 PT_TOUCH
                if (_tapDragActive)
                {
                    Contact dragC = null;
                    if (contacts != null)
                    {
                        for (int i = 0; i < contacts.Count; i++)
                        {
                            if (contacts[i].Confidence && (contacts[i].Id == _tapDragHidId || validCount == 1))
                            {
                                dragC = contacts[i];
                                _tapDragHidId = dragC.Id;
                                break;
                            }
                        }
                    }

                    if (dragC == null || validCount > 1)
                    {
                        _tapDragActive = false;
                        _tapDragHidId = -1;
                        sendDragUp = true;
                    }
                    else
                    {
                        double sx, sy;
                        MapNormalizedToScreen(dragC.X / mx, dragC.Y / my, padding, targetRect, out sx, out sy);
                        dragCursorX = (int)Math.Round(sx);
                        dragCursorY = (int)Math.Round(sy);
                        moveDragCursor = true;
                        _lastFrameMs = now;
                        VisualBuf[0] = new AbsTouchVisualPoint
                        {
                            PointerId = 0,
                            ScreenX = dragCursorX,
                            ScreenY = dragCursorY,
                            IsDown = true,
                            IsDragMode = true
                        };
                        visualCount = 1;
                    }
                }
                else
                {
                    // 正常 PT_TOUCH 状态机处理
                    foreach (var kv in Active) kv.Value.SeenThisFrame = false;

                    if (Active.Count == 0 && validCount > 0)
                    {
                        _gesturePeakFingers = validCount;
                        _gestureStartMs = now;
                        _twoFingerMaxMove = 0;
                        _tapDragCandidate = false;
                    }
                    else if (validCount > _gesturePeakFingers)
                    {
                        _gesturePeakFingers = validCount;
                    }

                    if (contacts != null)
                    {
                        for (int i = 0; i < contacts.Count; i++)
                        {
                            var c = contacts[i];
                            if (!c.Confidence) continue;

                            double sx, sy;
                            MapNormalizedToScreen(c.X / mx, c.Y / my, padding, targetRect, out sx, out sy);

                            ContactState st;
                            if (Active.TryGetValue(c.Id, out st))
                            {
                                st.SeenThisFrame = true;
                                double dtSec = Math.Max(0.001, (now - st.LastMs) / 1000.0);
                                if (useFilter)
                                {
                                    double fx, fy;
                                    st.Filter.Filter(sx, sy, dtSec, out fx, out fy);
                                    st.X = fx;
                                    st.Y = fy;
                                }
                                else
                                {
                                    st.X = sx;
                                    st.Y = sy;
                                }
                                st.LastMs = now;

                                double moveDist = Hypot(st.X - st.StartX, st.Y - st.StartY);
                                if (_gesturePeakFingers == 2 && moveDist > _twoFingerMaxMove)
                                    _twoFingerMaxMove = moveDist;

                                // 检查是否从双击候选进入 Tap-and-Drag
                                if (_tapDragCandidate && Active.Count == 1 && validCount == 1 && moveDist >= DragEngageDistPx)
                                {
                                    _tapDragCandidate = false;
                                    _tapDragActive = true;
                                    _tapDragHidId = c.Id;
                                    sendDragDown = true;
                                    dragCursorX = (int)Math.Round(st.X);
                                    dragCursorY = (int)Math.Round(st.Y);

                                    // 取消该 PT_TOUCH 触点，避免与鼠标左键框选打架
                                    FrameBuf[injectCount++] = new TouchInjectPoint
                                    {
                                        PointerId = st.PointerId,
                                        X = dragCursorX,
                                        Y = dragCursorY,
                                        Flags = TouchInjector.POINTER_FLAG_UP | TouchInjector.POINTER_FLAG_CANCELED
                                    };
                                    isTransition = true;
                                    FreeSlot(st.PointerId);
                                    Active.Remove(c.Id);
                                    VisualBuf[0] = new AbsTouchVisualPoint
                                    {
                                        PointerId = 0,
                                        ScreenX = dragCursorX,
                                        ScreenY = dragCursorY,
                                        IsDown = true,
                                        IsDragMode = true
                                    };
                                    visualCount = 1;
                                    break;
                                }

                                if (injectCount < FrameBuf.Length)
                                {
                                    FrameBuf[injectCount++] = new TouchInjectPoint
                                    {
                                        PointerId = st.PointerId,
                                        X = (int)Math.Round(st.X),
                                        Y = (int)Math.Round(st.Y),
                                        Flags = TouchInjector.POINTER_FLAG_UPDATE
                                              | TouchInjector.POINTER_FLAG_INRANGE
                                              | TouchInjector.POINTER_FLAG_INCONTACT
                                    };
                                }
                            }
                            else
                            {
                                uint pid;
                                if (!TryAllocSlot(out pid)) continue;
                                st = new ContactState
                                {
                                    HidId = c.Id,
                                    PointerId = pid,
                                    StartX = sx,
                                    StartY = sy,
                                    X = sx,
                                    Y = sy,
                                    DownMs = now,
                                    LastMs = now,
                                    SeenThisFrame = true
                                };
                                st.Filter.Filter(sx, sy, 0.008, out _, out _);
                                Active[c.Id] = st;

                                // 检测双击按住拖拽候选（前一次刚完成快速单指轻点，且落点接近）
                                if (tapAndDrag && Active.Count == 1 && validCount == 1 && _hasRecentSingleTap
                                    && (now - _lastSingleTapUpMs) <= DoubleTapGapMs
                                    && Hypot(sx - _lastSingleTapX, sy - _lastSingleTapY) <= DoubleTapMaxDistPx)
                                {
                                    _tapDragCandidate = true;
                                    _hasRecentSingleTap = false;
                                }

                                if (injectCount < FrameBuf.Length)
                                {
                                    FrameBuf[injectCount++] = new TouchInjectPoint
                                    {
                                        PointerId = pid,
                                        X = (int)Math.Round(sx),
                                        Y = (int)Math.Round(sy),
                                        Flags = TouchInjector.POINTER_FLAG_DOWN
                                              | TouchInjector.POINTER_FLAG_INRANGE
                                              | TouchInjector.POINTER_FLAG_INCONTACT
                                    };
                                    isTransition = true;
                                }
                            }
                        }
                    }

                    // 记录双指中点（供双指快捷右键使用）
                    if (Active.Count == 2)
                    {
                        double sumX = 0, sumY = 0;
                        foreach (var kv in Active) { sumX += kv.Value.X; sumY += kv.Value.Y; }
                        _twoFingerMidX = sumX * 0.5;
                        _twoFingerMidY = sumY * 0.5;
                    }

                    // 收集本帧已抬起的触点
                    if (!_tapDragActive)
                    {
                        RemoveIds.Clear();
                        foreach (var kv in Active)
                        {
                            if (!kv.Value.SeenThisFrame) RemoveIds.Add(kv.Key);
                        }

                        for (int i = 0; i < RemoveIds.Count; i++)
                        {
                            int hidId = RemoveIds[i];
                            var st = Active[hidId];

                            // 若为单指快速轻点抬手，记为 Tap-and-Drag 的第一次轻点
                            if (tapAndDrag && _gesturePeakFingers == 1 && Active.Count == 1
                                && (now - st.DownMs) <= TapMaxMs
                                && Hypot(st.X - st.StartX, st.Y - st.StartY) <= TapMaxMovePx)
                            {
                                _hasRecentSingleTap = true;
                                _lastSingleTapUpMs = now;
                                _lastSingleTapX = st.X;
                                _lastSingleTapY = st.Y;
                            }

                            if (injectCount < FrameBuf.Length)
                            {
                                FrameBuf[injectCount++] = new TouchInjectPoint
                                {
                                    PointerId = st.PointerId,
                                    X = (int)Math.Round(st.X),
                                    Y = (int)Math.Round(st.Y),
                                    Flags = TouchInjector.POINTER_FLAG_UP
                                };
                                isTransition = true;
                            }

                            FreeSlot(st.PointerId);
                            Active.Remove(hidId);
                        }

                        // 所有手指全部抬起时，判定双指快捷右键
                        if (Active.Count == 0 && RemoveIds.Count > 0)
                        {
                            _tapDragCandidate = false;
                            if (twoFingerRight && _gesturePeakFingers == 2
                                && (now - _gestureStartMs) <= TwoFingerTapMaxMs
                                && _twoFingerMaxMove <= TwoFingerTapMaxMovePx)
                            {
                                triggerRightClick = true;
                                rightClickX = (int)Math.Round(_twoFingerMidX);
                                rightClickY = (int)Math.Round(_twoFingerMidY);
                            }
                            _gesturePeakFingers = 0;
                        }

                        // 构建视觉层触点快照
                        visualCount = 0;
                        foreach (var kv in Active)
                        {
                            if (visualCount >= VisualBuf.Length) break;
                            var st = kv.Value;
                            VisualBuf[visualCount++] = new AbsTouchVisualPoint
                            {
                                PointerId = st.PointerId,
                                ScreenX = (int)Math.Round(st.X),
                                ScreenY = (int)Math.Round(st.Y),
                                IsDown = true,
                                IsDragMode = false
                            };
                        }
                    }

                    if (Active.Count > 0 || injectCount > 0) _lastFrameMs = now;
                }
            }

            // 抑制原生触控板光标与滚轮（放行 PT_TOUCH 提升与外接鼠标）
            if (!dryRun)
            {
                if (visualCount > 0 || _tapDragActive)
                    ClickSuppressor.FreezeForAbsoluteTouch(ActiveFreezeWindowMs);
                else if (injectCount > 0 || sendDragUp)
                    ClickSuppressor.FreezeForAbsoluteTouch(LiftFreezeWindowMs);
            }

            // 提交 PT_TOUCH 原子帧
            if (injectCount > 0)
            {
                if (dryRun) EmitDryRun(FrameBuf, injectCount);
                else TouchInjector.EnqueueFrame(FrameBuf, injectCount, isTransition);
            }

            // 执行 Tap-and-Drag 鼠标左键拖拽
            if (!dryRun)
            {
                if (sendDragDown)
                {
                    Native.SetCursorPos(dragCursorX, dragCursorY);
                    SendLeftButton(true);
                }
                else if (moveDragCursor)
                {
                    Native.SetCursorPos(dragCursorX, dragCursorY);
                }
                else if (sendDragUp)
                {
                    SendLeftButton(false);
                }
            }

            // 执行双指快捷右键
            if (triggerRightClick)
            {
                if (!dryRun)
                {
                    Native.SetCursorPos(rightClickX, rightClickY);
                    SendRightClick();
                }
                try { var fb = ActionFeedback; if (fb != null) fb("双指快捷右键"); } catch { }
            }

            EmitVisual(VisualBuf, visualCount, targetRect, isWindowTarget, now);
        }

        /// <summary>周期性看门狗：触点断流超 400ms 自动补发 UP | CANCELED，防止幽灵手指。</summary>
        public static void Tick(long now, Settings s, bool dryRun)
        {
            if (!_on) return;
            bool timedOut = false;
            lock (Gate)
            {
                if ((Active.Count > 0 || _tapDragActive) && _lastFrameMs > 0 && now - _lastFrameMs > WatchdogTimeoutMs)
                    timedOut = true;
            }
            if (timedOut) CancelAllActive("触点超时兜底", dryRun);
        }

        private static double Hypot(double dx, double dy)
        {
            return Math.Sqrt(dx * dx + dy * dy);
        }

        private static bool TryAllocSlot(out uint slot)
        {
            for (int i = 0; i < (int)TouchInjector.MaxContacts; i++)
            {
                int bit = 1 << i;
                if ((_usedSlotMask & bit) == 0)
                {
                    _usedSlotMask |= bit;
                    slot = (uint)i;
                    return true;
                }
            }
            slot = 0;
            return false;
        }

        private static void FreeSlot(uint slot)
        {
            if (slot < TouchInjector.MaxContacts)
                _usedSlotMask &= ~(1 << (int)slot);
        }

        private static void SendLeftButton(bool down)
        {
            var batch = new Native.INPUT[1];
            batch[0].type = 0;
            batch[0].u.mi.dwFlags = down ? 0x0002u : 0x0004u;
            batch[0].u.mi.dwExtraInfo = ClickSound.Tag;
            Injector.Post(batch);
        }

        private static void SendRightClick()
        {
            var batch = new Native.INPUT[2];
            batch[0].type = 0;
            batch[0].u.mi.dwFlags = 0x0008u; // RIGHTDOWN
            batch[0].u.mi.dwExtraInfo = ClickSound.Tag;
            batch[1].type = 0;
            batch[1].u.mi.dwFlags = 0x0010u; // RIGHTUP
            batch[1].u.mi.dwExtraInfo = ClickSound.Tag;
            Injector.Post(batch);
        }

        private static void EmitDryRun(TouchInjectPoint[] buf, int count)
        {
            var h = DryRunInjected;
            if (h == null) return;
            var copy = new TouchInjectPoint[count];
            Array.Copy(buf, copy, count);
            h(copy, count);
        }

        private static void EmitVisual(AbsTouchVisualPoint[] pts, int count, Native.RECT rect, bool isWin, long now)
        {
            var h = VisualUpdated;
            if (h == null) return;
            var copy = count > 0 ? new AbsTouchVisualPoint[count] : Array.Empty<AbsTouchVisualPoint>();
            if (count > 0 && pts != null) Array.Copy(pts, copy, count);
            try
            {
                h(new AbsTouchVisualFrame
                {
                    Points = copy,
                    Count = count,
                    TargetRect = rect,
                    IsWindowTarget = isWin,
                    TimestampMs = now
                });
            }
            catch { }
        }
    }
}
