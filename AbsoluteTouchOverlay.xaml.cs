using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace EdgePad
{
    /// <summary>
    /// 全屏透明穿透视觉闭环浮窗（Overlay）：
    /// - 置顶、不抢焦点（WS_EX_NOACTIVATE）、鼠标穿透（WS_EX_TRANSPARENT）、不进 Alt+Tab（WS_EX_TOOLWINDOW）
    /// - 使用单一 DrawingVisual + 按需 CompositionTarget.Rendering 绘制多指触控光斑、250ms 淡出拖尾与活动窗口映射框
    /// - 静止且拖尾淡出后自动停止渲染循环（0% CPU）
    /// </summary>
    public partial class AbsoluteTouchOverlay : Window
    {
        private static AbsoluteTouchOverlay _instance;

        private const int TrailFadeMs = 250;
        private const int WindowBoxFadeMs = 650;
        private const int MaxTrailPoints = 18;

        private struct TrailSample
        {
            public Point DipPt;
            public long TimeMs;
        }

        private sealed class FingerTrack
        {
            public uint PointerId;
            public bool Active;
            public bool IsDragMode;
            public Point CurrentDip;
            public long LastUpdateMs;
            public readonly List<TrailSample> Trail = new List<TrailSample>(24);
        }

        private sealed class VisualHost : FrameworkElement
        {
            public readonly DrawingVisual Visual = new DrawingVisual();
            public VisualHost()
            {
                AddVisualChild(Visual);
                IsHitTestVisible = false;
            }
            protected override int VisualChildrenCount => 1;
            protected override Visual GetVisualChild(int index) => Visual;
        }

        private readonly VisualHost _host = new VisualHost();
        private readonly Dictionary<uint, FingerTrack> _tracks = new Dictionary<uint, FingerTrack>(10);
        private readonly List<uint> _pruneIds = new List<uint>(10);
        private bool _rendering;
        private bool _hasWindowBox;
        private Native.RECT _windowBoxPx;
        private long _windowBoxLastMs;

        private static readonly Color CyanColor = Color.FromRgb(0x38, 0xBD, 0xF8);
        private static readonly Color VioletColor = Color.FromRgb(0xA7, 0x8B, 0xFA);
        private static readonly Color DragColor = Color.FromRgb(0xF5, 0x9E, 0x0B);

        private AbsoluteTouchOverlay()
        {
            InitializeComponent();
            RootHost.Children.Add(_host);

            SourceInitialized += (s, e) =>
            {
                var h = new WindowInteropHelper(this).Handle;
                int ex = Native.GetWindowLong(h, -20);
                ex |= 0x08000000;   // WS_EX_NOACTIVATE
                ex |= 0x00000020;   // WS_EX_TRANSPARENT
                ex |= 0x00000080;   // WS_EX_TOOLWINDOW
                Native.SetWindowLong(h, -20, ex);
                FitVirtualScreen();
            };
        }

        private void FitVirtualScreen()
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int vx = Native.GetSystemMetrics(76); // SM_XVIRTUALSCREEN
            int vy = Native.GetSystemMetrics(77); // SM_YVIRTUALSCREEN
            int vw = Math.Max(1, Native.GetSystemMetrics(78)); // SM_CXVIRTUALSCREEN
            int vh = Math.Max(1, Native.GetSystemMetrics(79)); // SM_CYVIRTUALSCREEN

            if (hwnd != IntPtr.Zero)
            {
                // 直接以物理像素铺满整个虚拟桌面，避免多屏混合 DPI 下 WPF SystemParameters 缩放偏差
                const uint SWP_NOZORDER = 0x0004;
                const uint SWP_NOACTIVATE = 0x0010;
                Native.SetWindowPos(hwnd, IntPtr.Zero, vx, vy, vw, vh, SWP_NOZORDER | SWP_NOACTIVATE);
                return;
            }

            Left = SystemParameters.VirtualScreenLeft;
            Top = SystemParameters.VirtualScreenTop;
            Width = Math.Max(1, SystemParameters.VirtualScreenWidth);
            Height = Math.Max(1, SystemParameters.VirtualScreenHeight);
        }

        public static void Sync(bool show)
        {
            if (show)
            {
                if (_instance == null)
                {
                    _instance = new AbsoluteTouchOverlay();
                    _instance.Show();
                }
                else
                {
                    _instance.FitVirtualScreen();
                    if (!_instance.IsVisible) _instance.Show();
                }
            }
            else if (_instance != null)
            {
                _instance.ClearAndHide();
            }
        }

        public static void UpdateFrame(AbsTouchVisualFrame frame)
        {
            if (_instance == null || frame == null || !_instance.IsVisible) return;
            _instance.ApplyFrame(frame);
        }

        public static void CloseOverlay()
        {
            if (_instance == null) return;
            try
            {
                _instance.StopRendering();
                _instance.Close();
            }
            catch { }
            _instance = null;
        }

        private void ClearAndHide()
        {
            StopRendering();
            _tracks.Clear();
            _hasWindowBox = false;
            using (var dc = _host.Visual.RenderOpen()) { }
            Hide();
        }

        private void ApplyFrame(AbsTouchVisualFrame frame)
        {
            long now = Environment.TickCount64;
            FitVirtualScreen();

            foreach (var kv in _tracks) kv.Value.Active = false;

            if (frame.IsWindowTarget && frame.Count > 0)
            {
                _hasWindowBox = true;
                _windowBoxPx = frame.TargetRect;
                _windowBoxLastMs = now;
            }

            for (int i = 0; i < frame.Count; i++)
            {
                var p = frame.Points[i];
                Point dip = ScreenPixelToLocalDip(p.ScreenX, p.ScreenY);

                FingerTrack tr;
                if (!_tracks.TryGetValue(p.PointerId, out tr))
                {
                    tr = new FingerTrack { PointerId = p.PointerId };
                    _tracks[p.PointerId] = tr;
                }
                tr.Active = p.IsDown;
                tr.IsDragMode = p.IsDragMode;
                tr.CurrentDip = dip;
                tr.LastUpdateMs = now;

                if (tr.Trail.Count == 0
                    || (tr.Trail[tr.Trail.Count - 1].DipPt - dip).Length >= 2.0)
                {
                    tr.Trail.Add(new TrailSample { DipPt = dip, TimeMs = now });
                    if (tr.Trail.Count > MaxTrailPoints) tr.Trail.RemoveAt(0);
                }
            }

            StartRendering();
        }

        private Point ScreenPixelToLocalDip(int px, int py)
        {
            var src = PresentationSource.FromVisual(this);
            if (src != null && src.CompositionTarget != null)
            {
                try
                {
                    return PointFromScreen(new Point(px, py));
                }
                catch
                {
                    Point screenDip = src.CompositionTarget.TransformFromDevice.Transform(new Point(px, py));
                    return new Point(screenDip.X - Left, screenDip.Y - Top);
                }
            }
            return new Point(px - Left, py - Top);
        }

        private void StartRendering()
        {
            if (_rendering) return;
            _rendering = true;
            CompositionTarget.Rendering += OnRenderFrame;
        }

        private void StopRendering()
        {
            if (!_rendering) return;
            _rendering = false;
            CompositionTarget.Rendering -= OnRenderFrame;
        }

        private void OnRenderFrame(object sender, EventArgs e)
        {
            long now = Environment.TickCount64;
            bool needMoreFrames = false;

            using (var dc = _host.Visual.RenderOpen())
            {
                // 1. 活动窗口映射模式下的淡色边界框提示
                if (_hasWindowBox)
                {
                    long age = now - _windowBoxLastMs;
                    if (age < WindowBoxFadeMs)
                    {
                        double alpha = Math.Max(0.0, 1.0 - age / (double)WindowBoxFadeMs);
                        Point tl = ScreenPixelToLocalDip(_windowBoxPx.Left, _windowBoxPx.Top);
                        Point br = ScreenPixelToLocalDip(_windowBoxPx.Right, _windowBoxPx.Bottom);
                        double w = Math.Max(4, br.X - tl.X);
                        double h = Math.Max(4, br.Y - tl.Y);

                        var penBrush = new SolidColorBrush(Color.FromArgb((byte)(alpha * 165), CyanColor.R, CyanColor.G, CyanColor.B));
                        penBrush.Freeze();
                        var pen = new Pen(penBrush, 2.0) { DashStyle = DashStyles.Dash };
                        pen.Freeze();
                        dc.DrawRoundedRectangle(null, pen, new Rect(tl.X + 1, tl.Y + 1, Math.Max(2, w - 2), Math.Max(2, h - 2)), 8, 8);
                        needMoreFrames = true;
                    }
                    else
                    {
                        _hasWindowBox = false;
                    }
                }

                // 2. 绘制各手指轨迹拖尾与触控光斑
                _pruneIds.Clear();
                foreach (var kv in _tracks)
                {
                    var tr = kv.Value;

                    // 清理超过 250ms 的拖尾点
                    while (tr.Trail.Count > 0 && now - tr.Trail[0].TimeMs > TrailFadeMs)
                        tr.Trail.RemoveAt(0);

                    Color baseColor = tr.IsDragMode ? DragColor : (tr.PointerId == 0 ? CyanColor : VioletColor);

                    // 绘制短拖尾（分段渐隐）
                    for (int i = 1; i < tr.Trail.Count; i++)
                    {
                        var a = tr.Trail[i - 1];
                        var b = tr.Trail[i];
                        double ageRatio = 1.0 - Math.Min(1.0, (now - b.TimeMs) / (double)TrailFadeMs);
                        if (ageRatio <= 0.02) continue;
                        byte alpha = (byte)(ageRatio * 150);
                        double thickness = 2.0 + ageRatio * 5.0;
                        var bBrush = new SolidColorBrush(Color.FromArgb(alpha, baseColor.R, baseColor.G, baseColor.B));
                        bBrush.Freeze();
                        var pen = new Pen(bBrush, thickness)
                        {
                            StartLineCap = PenLineCap.Round,
                            EndLineCap = PenLineCap.Round
                        };
                        pen.Freeze();
                        dc.DrawLine(pen, a.DipPt, b.DipPt);
                        needMoreFrames = true;
                    }

                    // 活跃手指光斑，或抬手后 250ms 内淡出的残影光斑
                    double spotAlpha = tr.Active
                        ? 1.0
                        : Math.Max(0.0, 1.0 - (now - tr.LastUpdateMs) / (double)TrailFadeMs);

                    if (spotAlpha > 0.02)
                    {
                        double rOuter = tr.Active ? (tr.IsDragMode ? 20.0 : 17.0) : (17.0 + (1.0 - spotAlpha) * 8.0);
                        var haloBrush = new SolidColorBrush(Color.FromArgb((byte)(spotAlpha * 68), baseColor.R, baseColor.G, baseColor.B));
                        haloBrush.Freeze();
                        var ringBrush = new SolidColorBrush(Color.FromArgb((byte)(spotAlpha * 215), baseColor.R, baseColor.G, baseColor.B));
                        ringBrush.Freeze();
                        var ringPen = new Pen(ringBrush, tr.IsDragMode ? 2.2 : 1.7);
                        ringPen.Freeze();
                        var coreBrush = new SolidColorBrush(Color.FromArgb((byte)(spotAlpha * 240), 0xFF, 0xFF, 0xFF));
                        coreBrush.Freeze();

                        dc.DrawEllipse(haloBrush, ringPen, tr.CurrentDip, rOuter, rOuter);
                        dc.DrawEllipse(coreBrush, null, tr.CurrentDip, 3.8, 3.8);
                        needMoreFrames = true;
                    }

                    if (!tr.Active && tr.Trail.Count == 0 && spotAlpha <= 0.02)
                        _pruneIds.Add(kv.Key);
                }

                for (int i = 0; i < _pruneIds.Count; i++)
                    _tracks.Remove(_pruneIds[i]);
            }

            if (!needMoreFrames) StopRendering();
        }
    }
}
