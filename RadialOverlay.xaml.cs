using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace EdgePad
{
    /// <summary>
    /// 双指圆盘菜单透明穿透悬浮窗（HUD）：
    /// - 置顶、不抢焦点（WS_EX_NOACTIVATE）、鼠标穿透（WS_EX_TRANSPARENT）
    /// - 中心圆显示当前生效应用名与死区/悬停提示
    /// - 内环 8 扇区 + 局部动态展开二级弧（3–4 项）+ 径向引导线与指针光点
    /// </summary>
    public partial class RadialOverlay : Window
    {
        private static RadialOverlay _instance;

        private const double SizePx = 440.0;
        private const double Cx = 220.0;
        private const double Cy = 220.0;
        private const double HubR = 46.0;
        private const double InnerR0 = 50.0;
        private const double InnerR1 = 124.0;
        private const double SubR0 = 132.0;
        private const double SubR1 = 198.0;
        private const double SubArcTotalDeg = 110.0;
        // 内环/外环标签统一字号与高度，避免不同扇区、不同环的文本行高不一致
        private const double LabelWidth = 66.0;
        private const double LabelHeight = 18.0;
        private const double LabelFontSize = 11.5;

        private static readonly Brush SectorBg = Freeze(new SolidColorBrush(Color.FromArgb(0xE6, 0x17, 0x1A, 0x26)));
        private static readonly Brush SectorBd = Freeze(new SolidColorBrush(Color.FromArgb(0xD0, 0x2F, 0x35, 0x4E)));
        private static readonly Brush SectorHoverBg = Freeze(new SolidColorBrush(Color.FromArgb(0xF2, 0x1F, 0x35, 0x60)));
        private static readonly Brush SectorHoverBd = Freeze(new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8)));
        private static readonly Brush SectorFlashBg = Freeze(new SolidColorBrush(Color.FromArgb(0xF5, 0x38, 0xBD, 0xF8)));
        private static readonly Brush SectorFlashBd = Freeze(new SolidColorBrush(Color.FromRgb(0xE0, 0xF2, 0xFE)));

        private static readonly Brush SubBg = Freeze(new SolidColorBrush(Color.FromArgb(0xDF, 0x1D, 0x21, 0x31)));
        private static readonly Brush SubBd = Freeze(new SolidColorBrush(Color.FromArgb(0xC8, 0x3D, 0x44, 0x63)));
        private static readonly Brush SubHoverBg = Freeze(new SolidColorBrush(Color.FromArgb(0xF5, 0x28, 0x44, 0x7A)));
        private static readonly Brush SubHoverBd = Freeze(new SolidColorBrush(Color.FromRgb(0x7D, 0xD3, 0xFC)));

        private static readonly Brush HubNormalBg = Freeze(new SolidColorBrush(Color.FromArgb(0xEB, 0x14, 0x17, 0x22)));
        private static readonly Brush HubCancelBg = Freeze(new SolidColorBrush(Color.FromArgb(0xF0, 0x22, 0x27, 0x3B)));
        private static readonly Brush HubNormalBd = Freeze(new SolidColorBrush(Color.FromRgb(0x3A, 0x40, 0x5C)));
        private static readonly Brush HubActiveBd = Freeze(new SolidColorBrush(Color.FromRgb(0x8B, 0x6E, 0xFF)));

        private static readonly Brush TextPrimary = Freeze(new SolidColorBrush(Color.FromRgb(0xEF, 0xF1, 0xF7)));
        private static readonly Brush TextInherited = Freeze(new SolidColorBrush(Color.FromRgb(0xB8, 0xC0, 0xD6)));
        private static readonly Brush TextAccent = Freeze(new SolidColorBrush(Color.FromRgb(0x7D, 0xD3, 0xFC)));
        private static readonly Brush TextFlash = Freeze(new SolidColorBrush(Color.FromRgb(0x0B, 0x10, 0x1B)));
        private static readonly Brush TextMuted = Freeze(new SolidColorBrush(Color.FromRgb(0x88, 0x92, 0xAE)));

        private readonly Path[] _innerPaths = new Path[RadialProfile.SectorCount];
        private readonly TextBlock[] _innerLabels = new TextBlock[RadialProfile.SectorCount];
        private readonly DispatcherTimer _flashTimer;
        private readonly DispatcherTimer _previewTimer;

        private RadialVisualState _lastState;
        private int _flashSector = -1;
        private int _flashSub = -1;
        private bool _positioned;
        // 外环二级弧上次重建时的输入状态：状态没变就不重复 Clear + new Path/TextBlock
        private ResolvedRadialMenu _subMenu;
        private int _subExpandSector = -2, _subHoverSector = -2, _subHoverSub = -2, _subFlashSector = -2, _subFlashSub = -2;

        private static Brush Freeze(SolidColorBrush b) { b.Freeze(); return b; }

        private RadialOverlay()
        {
            InitializeComponent();
            Opacity = 0;

            SourceInitialized += (s, e) =>
            {
                var h = new WindowInteropHelper(this).Handle;
                int ex = Native.GetWindowLong(h, -20);
                ex |= 0x08000000;   // WS_EX_NOACTIVATE
                ex |= 0x00000020;   // WS_EX_TRANSPARENT
                ex |= 0x00000080;   // WS_EX_TOOLWINDOW
                Native.SetWindowLong(h, -20, ex);
            };

            BuildInnerRing();

            _flashTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
            _flashTimer.Tick += (s, e) =>
            {
                _flashTimer.Stop();
                _flashSector = -1;
                _flashSub = -1;
                if (_lastState != null) RenderState(_lastState);
            };

            _previewTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.5) };
            _previewTimer.Tick += (s, e) =>
            {
                _previewTimer.Stop();
                if (!RadialMenuMode.Active) HideOverlay();
            };
        }

        private void BuildInnerRing()
        {
            InnerLayer.Children.Clear();
            for (int i = 0; i < RadialProfile.SectorCount; i++)
            {
                double centerDeg = i * 45.0;
                double a0 = centerDeg - 21.8;
                double a1 = centerDeg + 21.8;

                var path = new Path
                {
                    Data = CreateAnnularSectorGeometry(Cx, Cy, InnerR0, InnerR1, a0, a1),
                    Fill = SectorBg,
                    Stroke = SectorBd,
                    StrokeThickness = 1.1
                };
                InnerLayer.Children.Add(path);
                _innerPaths[i] = path;

                double midR = (InnerR0 + InnerR1) * 0.5;
                Point lp = PolarToCartesian(Cx, Cy, midR, centerDeg);
                var tb = new TextBlock
                {
                    Width = LabelWidth,
                    Height = LabelHeight,
                    LineHeight = LabelHeight,
                    LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                    TextAlignment = TextAlignment.Center,
                    FontSize = LabelFontSize,
                    FontWeight = FontWeights.Medium,
                    Foreground = TextPrimary,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                Canvas.SetLeft(tb, lp.X - LabelWidth / 2);
                Canvas.SetTop(tb, lp.Y - LabelHeight / 2);
                InnerLayer.Children.Add(tb);
                _innerLabels[i] = tb;
            }
        }

        private void PositionWindow(RadialVisualState st)
        {
            if (st != null && st.PopupAtCursor && (st.CursorX != 0 || st.CursorY != 0))
            {
                double dpiX = 1.0, dpiY = 1.0;
                var src = PresentationSource.FromVisual(this);
                if (src != null && src.CompositionTarget != null)
                {
                    dpiX = src.CompositionTarget.TransformFromDevice.M11;
                    dpiY = src.CompositionTarget.TransformFromDevice.M22;
                }
                double dipX = st.CursorX * dpiX;
                double dipY = st.CursorY * dpiY;

                // 尽量使用光标所在显示器的工作区，防止多屏裁切
                Rect bounds = SystemParameters.WorkArea;
                try
                {
                    var scr = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(st.CursorX, st.CursorY));
                    if (scr != null)
                    {
                        var wa = scr.WorkingArea;
                        bounds = new Rect(wa.Left * dpiX, wa.Top * dpiY, wa.Width * dpiX, wa.Height * dpiY);
                    }
                }
                catch { }

                double left = dipX - SizePx * 0.5;
                double top = dipY - SizePx * 0.5;
                left = Math.Max(bounds.Left + 8, Math.Min(bounds.Right - SizePx - 8, left));
                top = Math.Max(bounds.Top + 8, Math.Min(bounds.Bottom - SizePx - 8, top));
                Left = left;
                Top = top;
            }
            else
            {
                var wa = SystemParameters.WorkArea;
                Left = wa.Left + (wa.Width - SizePx) * 0.5;
                Top = wa.Top + (wa.Height - SizePx) * 0.5;
            }
        }

        internal void ResetSubCache()
        {
            _subMenu = null;
            _subExpandSector = -2;
        }

        public void RenderState(RadialVisualState st)
        {
            if (st == null || st.Menu == null) return;
            _lastState = st;

            if (!_positioned)
            {
                PositionWindow(st);
                _positioned = true;
            }

            if (st.FlashSector >= 0)
            {
                _flashSector = st.FlashSector;
                _flashSub = st.FlashSub;
                _flashTimer.Stop();
                _flashTimer.Start();
            }

            // 1. 中心圆文字与样式
            TxtProfile.Text = string.IsNullOrEmpty(st.Menu.ProfileName) ? "通用" : st.Menu.ProfileName;

            string subHint = st.StatusHint;
            if (string.IsNullOrEmpty(subHint))
            {
                if (!st.SelectorDown)
                    subHint = "第二指滑动选择";
                else if (st.HoverSector < 0)
                    subHint = "死区取消";
                else
                {
                    var hs = st.Menu.Sectors[st.HoverSector];
                    var item = hs != null ? hs.Item : null;
                    if (item != null && st.HoverSub >= 0 && item.HasChildren && st.HoverSub < item.Children.Count)
                    {
                        var child = item.Children[st.HoverSub];
                        subHint = FormatShortAction(child);
                    }
                    else if (item != null)
                    {
                        subHint = item.HasAction ? FormatShortAction(item) : "继续外推展开";
                    }
                }
            }
            TxtSubHint.Text = subHint ?? "死区取消";

            bool inDeadzone = st.SelectorDown && st.HoverSector < 0;
            HubCircle.Fill = inDeadzone ? HubCancelBg : HubNormalBg;
            HubCircle.Stroke = st.SelectorDown ? HubActiveBd : HubNormalBd;

            // 2. 内环 8 扇区
            for (int i = 0; i < RadialProfile.SectorCount; i++)
            {
                var sec = st.Menu.Sectors[i];
                var item = sec != null ? sec.Item : null;
                string label = item != null && !string.IsNullOrWhiteSpace(item.Label)
                    ? item.Label
                    : (item != null && item.Action != null && item.HasAction ? item.Action.Display : "—");
                if (item != null && item.HasChildren)
                    label = label + " ▸";

                _innerLabels[i].Text = label;

                bool isFlash = (_flashSector == i && _flashSub < 0);
                bool isHover = (st.HoverSector == i);

                if (isFlash)
                {
                    _innerPaths[i].Fill = SectorFlashBg;
                    _innerPaths[i].Stroke = SectorFlashBd;
                    _innerPaths[i].StrokeThickness = 1.6;
                    _innerLabels[i].Foreground = TextFlash;
                }
                else if (isHover)
                {
                    _innerPaths[i].Fill = SectorHoverBg;
                    _innerPaths[i].Stroke = SectorHoverBd;
                    _innerPaths[i].StrokeThickness = 1.5;
                    _innerLabels[i].Foreground = TextAccent;
                }
                else
                {
                    _innerPaths[i].Fill = SectorBg;
                    _innerPaths[i].Stroke = SectorBd;
                    _innerPaths[i].StrokeThickness = 1.1;
                    _innerLabels[i].Foreground = (sec != null && sec.Inherited) ? TextInherited : TextPrimary;
                }
            }

            // 3. 外环二级弧（仅展开当前悬停扇区的子项）
            //    每帧重建 Path/PathGeometry/TextBlock 会在 125Hz 输入下产生大量 WPF 对象与布局开销，
            //    只有“展开扇区 / 悬停项 / 闪烁项 / 菜单”变化时才重建。
            int expandSector = st.HoverSector >= 0 ? st.HoverSector : (_flashSub >= 0 ? _flashSector : -1);
            bool sameSub = ReferenceEquals(_subMenu, st.Menu)
                && _subExpandSector == expandSector
                && _subHoverSector == st.HoverSector
                && _subHoverSub == st.HoverSub
                && _subFlashSector == _flashSector
                && _subFlashSub == _flashSub;
            if (sameSub) goto afterSub;
            _subMenu = st.Menu;
            _subExpandSector = expandSector;
            _subHoverSector = st.HoverSector;
            _subHoverSub = st.HoverSub;
            _subFlashSector = _flashSector;
            _subFlashSub = _flashSub;
            SubLayer.Children.Clear();
            if (expandSector >= 0 && expandSector < st.Menu.Sectors.Length)
            {
                var sec = st.Menu.Sectors[expandSector];
                var item = sec != null ? sec.Item : null;
                if (item != null && item.HasChildren)
                {
                    int count = item.Children.Count;
                    double centerDeg = expandSector * 45.0;
                    double startDeg = centerDeg - SubArcTotalDeg * 0.5;
                    double stepDeg = SubArcTotalDeg / count;
                    bool inOuter = st.HoverSub >= 0 || _flashSub >= 0;

                    for (int j = 0; j < count; j++)
                    {
                        var child = item.Children[j];
                        double a0 = startDeg + j * stepDeg + 0.9;
                        double a1 = startDeg + (j + 1) * stepDeg - 0.9;
                        double midDeg = (a0 + a1) * 0.5;

                        bool isSubFlash = (_flashSector == expandSector && _flashSub == j);
                        bool isSubHover = (st.HoverSector == expandSector && st.HoverSub == j);

                        var p = new Path
                        {
                            Data = CreateAnnularSectorGeometry(Cx, Cy, SubR0, SubR1, a0, a1),
                            Fill = isSubFlash ? SectorFlashBg : (isSubHover ? SubHoverBg : SubBg),
                            Stroke = isSubFlash ? SectorFlashBd : (isSubHover ? SubHoverBd : SubBd),
                            StrokeThickness = (isSubFlash || isSubHover) ? 1.5 : 1.0,
                            Opacity = inOuter ? 1.0 : 0.72
                        };
                        SubLayer.Children.Add(p);

                        Point lp = PolarToCartesian(Cx, Cy, (SubR0 + SubR1) * 0.5, midDeg);
                        var tb = new TextBlock
                        {
                            Text = child != null ? (child.Label ?? "") : "",
                            Width = LabelWidth,
                            Height = LabelHeight,
                            LineHeight = LabelHeight,
                            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                            TextAlignment = TextAlignment.Center,
                            FontSize = LabelFontSize,
                            FontWeight = isSubHover ? FontWeights.SemiBold : FontWeights.Normal,
                            Foreground = isSubFlash ? TextFlash : (isSubHover ? TextAccent : TextPrimary),
                            TextTrimming = TextTrimming.CharacterEllipsis,
                            Opacity = inOuter ? 1.0 : 0.80
                        };
                        Canvas.SetLeft(tb, lp.X - LabelWidth / 2);
                        Canvas.SetTop(tb, lp.Y - LabelHeight / 2);
                        SubLayer.Children.Add(tb);
                    }
                }
            }

            afterSub:

            // 4. 径向引导线与指针光点
            if (st.SelectorDown)
            {
                double outerRef = Math.Max(0.08, st.OuterRadius);
                double visualR = Math.Min(SubR1 - 10, (st.Radius / outerRef) * InnerR1);
                double ux = st.Radius > 1e-6 ? st.Dx / st.Radius : 0;
                double uy = st.Radius > 1e-6 ? st.Dy / st.Radius : 0;
                double px = Cx + ux * visualR;
                double py = Cy + uy * visualR;

                GuideLine.X1 = Cx;
                GuideLine.Y1 = Cy;
                GuideLine.X2 = px;
                GuideLine.Y2 = py;
                GuideLine.Visibility = st.Radius > 0.008 ? Visibility.Visible : Visibility.Collapsed;

                Canvas.SetLeft(PointerDot, px - PointerDot.Width * 0.5);
                Canvas.SetTop(PointerDot, py - PointerDot.Height * 0.5);
                PointerDot.Visibility = Visibility.Visible;
            }
            else
            {
                GuideLine.Visibility = Visibility.Collapsed;
                PointerDot.Visibility = Visibility.Collapsed;
            }
        }

        private static string FormatShortAction(RadialItem item)
        {
            if (item == null || item.Action == null) return "";
            if (item.Action.Kind == "keys" || item.Action.Kind == "keyseq")
                return item.Action.Value;
            return item.Label;
        }

        private static Point PolarToCartesian(double cx, double cy, double r, double degClockwiseFromTop)
        {
            double rad = (degClockwiseFromTop - 90.0) * (Math.PI / 180.0);
            return new Point(cx + r * Math.Cos(rad), cy + r * Math.Sin(rad));
        }

        private static Geometry CreateAnnularSectorGeometry(double cx, double cy, double rInner, double rOuter, double startDeg, double endDeg)
        {
            bool largeArc = (endDeg - startDeg) > 180.0;
            Point pOutStart = PolarToCartesian(cx, cy, rOuter, startDeg);
            Point pOutEnd = PolarToCartesian(cx, cy, rOuter, endDeg);
            Point pInEnd = PolarToCartesian(cx, cy, rInner, endDeg);
            Point pInStart = PolarToCartesian(cx, cy, rInner, startDeg);

            var fig = new PathFigure { StartPoint = pOutStart, IsClosed = true, IsFilled = true };
            fig.Segments.Add(new ArcSegment(pOutEnd, new Size(rOuter, rOuter), 0, largeArc, SweepDirection.Clockwise, true));
            fig.Segments.Add(new LineSegment(pInEnd, true));
            fig.Segments.Add(new ArcSegment(pInStart, new Size(rInner, rInner), 0, largeArc, SweepDirection.Counterclockwise, true));

            var geom = new PathGeometry();
            geom.Figures.Add(fig);
            geom.Freeze();
            return geom;
        }

        // 状态合并：触控板 125Hz 上报，每帧都投递一次界面更新会让界面线程持续排队重绘、越积越卡；
        // 这里只保留最新一份状态，界面线程处理后再渲染（中间帧自然合并）。
        private static RadialVisualState _pendingState;
        private static bool _pendingPreview;
        private static int _pendingQueued;

        public static void Update(RadialVisualState st, bool isPreview = false)
        {
            _pendingState = st;
            _pendingPreview = isPreview;
            if (System.Threading.Interlocked.Exchange(ref _pendingQueued, 1) != 0) return;
            var app = Application.Current;
            if (app == null) { System.Threading.Interlocked.Exchange(ref _pendingQueued, 0); return; }
            try
            {
                app.Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(FlushPendingState));
            }
            catch
            {
                System.Threading.Interlocked.Exchange(ref _pendingQueued, 0);
            }
        }

        private static void FlushPendingState()
        {
            System.Threading.Interlocked.Exchange(ref _pendingQueued, 0);
            var st = _pendingState;
            bool isPreview = _pendingPreview;

            if (st == null || !st.Active)
            {
                HideInternal();
                return;
            }

            if (_instance == null)
            {
                _instance = new RadialOverlay();
                _instance.Show();
                _instance.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 0.96, TimeSpan.FromMilliseconds(95)));
            }
            else if (!_instance.IsVisible)
            {
                _instance._positioned = false;
                _instance.Show();
                _instance.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 0.96, TimeSpan.FromMilliseconds(95)));
            }

            _instance.RenderState(st);

            if (isPreview)
            {
                _instance._previewTimer.Stop();
                _instance._previewTimer.Start();
            }
            else
            {
                _instance._previewTimer.Stop();
            }
        }

        public static void HideOverlay()
        {
            var app = Application.Current;
            if (app == null) return;
            _pendingState = null;
            // 与 Update() 保持同级 DispatcherPriority.Render，保证“显示后立即隐藏”严格按顺序执行
            app.Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(HideInternal));
        }

        private static void HideInternal()
        {
            if (_instance == null) return;
            try
            {
                _instance._flashTimer.Stop();
                _instance._previewTimer.Stop();
                _instance._positioned = false;
                _instance.ResetSubCache();
                _instance.Hide();
                _instance.Opacity = 0;
            }
            catch { }
        }

        public static void ShutdownOverlay()
        {
            var app = Application.Current;
            if (app == null) return;
            app.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_instance == null) return;
                try { _instance.Close(); } catch { }
                _instance = null;
            }));
        }
    }
}
