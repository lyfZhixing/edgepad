using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace EdgePad
{
    /// <summary>
    /// 手势速查表：吸附在屏幕边缘，收起时是一条小贴边条，鼠标一碰就展开，移开自动缩回；
    /// 直接拖动即可换边，松手吸附到最近的边。
    /// <para>
    /// 不抢焦点（WS_EX_NOACTIVATE）、不进任务栏 / Alt+Tab（WS_EX_TOOLWINDOW）。
    /// 不能用 WS_EX_TRANSPARENT：那会让窗口收不到鼠标，就没法悬停展开和直接拖动了。
    /// 收起后只占边缘一小条，实际挡住的面积可以忽略。
    /// </para>
    /// </summary>
    public sealed class GestureHud : Window
    {
        private const double PanelWidth = 286;
        private const double BarW = 92;
        private const double BarH = 26;
        private const double EdgeGap = 12;
        private const double SnapDistance = 90;   // 离屏幕边缘多近才吸附；超过这个距离就停在原地

        private static GestureHud _current;

        private readonly StackPanel _body = new StackPanel();
        private readonly Border _full;
        private readonly Border _bar;
        private Settings _settings;
        private IntPtr _handle;
        private bool _collapsed = true;
        private bool _dragging;
        private double _anchorX, _anchorY;   // 展开前小条的位置，展开后要贴着它往下长
        private double _pressLeft, _pressTop;

        public static bool IsShown { get { return _current != null && _current.IsVisible; } }

        private GestureHud()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.Manual;
            WindowStartupLocation = WindowStartupLocation.Manual;

            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var title = new TextBlock
            {
                Text = "手势速查表",
                Foreground = new SolidColorBrush(Color.FromRgb(0xEF, 0xF1, 0xF7)),
                FontSize = 13,
                FontWeight = FontWeights.SemiBold
            };
            DockPanel.SetDock(title, Dock.Left);
            head.Children.Add(title);

            var hint = new TextBlock
            {
                Text = "点击展开 · 拖动贴边",
                Foreground = new SolidColorBrush(Color.FromRgb(0x72, 0x77, 0x8F)),
                FontSize = 10,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(hint, Dock.Right);
            head.Children.Add(hint);

            var root = new StackPanel();
            root.Children.Add(head);
            root.Children.Add(_body);

            _full = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xF2, 0x13, 0x15, 0x1F)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0x8B, 0x6E, 0xFF)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14, 12, 14, 12),
                Child = root
            };

            _bar = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xE8, 0x18, 0x1A, 0x26)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x88, 0x6E, 0x6E, 0xFF)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(10, 3, 10, 3),
                Child = new TextBlock
                {
                    Text = "手势速查",
                    Foreground = new SolidColorBrush(Color.FromRgb(0xC8, 0xBC, 0xFF)),
                    FontSize = 11,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center
                }
            };

            var host = new Grid();
            host.Children.Add(_full);
            host.Children.Add(_bar);
            Content = host;

            SourceInitialized += (s, e) =>
            {
                _handle = new WindowInteropHelper(this).Handle;
                int ex = Native.GetWindowLong(_handle, -20);
                ex |= 0x08000000;   // WS_EX_NOACTIVATE
                ex |= 0x00000080;   // WS_EX_TOOLWINDOW
                Native.SetWindowLong(_handle, -20, ex);
            };

            Loaded += (s, e) => { ApplyCollapsed(); PositionCollapsed(); };
            // 只在收起态跟着尺寸重排；展开态的位置由 Expand() 一次性算好，
            // 否则 SizeToContent 的多次回调会让面板反复挪位置，看起来就是闪屏。
            SizeChanged += (s, e) => { if (_collapsed && !_dragging) PositionCollapsed(); };

            // 只认点击，不认悬停。
            // 悬停展开会陷入死循环：展开 → 面板长大了 → 光标落到窗口外 → 收起 →
            // 光标又落回小条上 → 再展开……表现就是疯狂闪屏。
            MouseLeftButtonDown += (s, e) =>
            {
                _pressLeft = Left;
                _pressTop = Top;
                _dragging = true;
                try { DragMove(); } catch { }        // 阻塞到松开左键
            };
            MouseLeftButtonUp += (s, e) =>
            {
                if (!_dragging) return;
                _dragging = false;
                bool moved = Math.Abs(Left - _pressLeft) > 3 || Math.Abs(Top - _pressTop) > 3;
                if (moved)
                {
                    bool snapped = Snap();
                    if (snapped)
                    {
                        // 只有靠边时才吸附成小胶囊；放中间就保持原样，不收起也不跳位
                        if (_collapsed) { Left = _anchorX; Top = _anchorY; }
                        else Collapse();
                    }
                }
                else if (_collapsed) Expand();       // 只是点了一下：展开 / 收起（不吸附）
                else Collapse();
            };
        }

        private void Expand()
        {
            if (!_collapsed) return;
            _anchorX = Left;
            _anchorY = Top;
            _collapsed = false;
            _full.Visibility = Visibility.Visible;
            _bar.Visibility = Visibility.Collapsed;
            Width = PanelWidth;
            Height = double.NaN;
            SizeToContent = SizeToContent.Height;

            // 等内容真正排版完再摆位置：SizeToContent 的高度在赋值那一刻还是旧值。
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_collapsed) return;
                var wa = SystemParameters.WorkArea;
                string edge = _settings == null ? "right" : _settings.HudEdge;

                // 横向贴着小条：左/右边缘对齐同一侧，上/下边缘以小条中心对齐
                double left;
                if (edge == "left") left = _anchorX;
                else if (edge == "right") left = _anchorX + BarW - PanelWidth;
                else if (edge == "free") left = _anchorX;
                else left = _anchorX + BarW / 2 - PanelWidth / 2;

                double h = ActualHeight > 0 ? ActualHeight : 200;
                // 顶部坐标和胶囊完全一致，绝不往下挪。面板只会向下覆盖原来的胶囊位置。
                // 只有屏幕放不下时才向上挪，这是唯一必要的例外。
                double top = _anchorY;
                if (edge == "bottom") top = _anchorY + BarH - h;
                if (edge != "free")
                {
                    if (top + h > wa.Bottom - 8) top = Math.Max(wa.Top + 8, wa.Bottom - h - 8);
                    if (top < wa.Top + 8) top = wa.Top + 8;
                }

                left = Math.Max(wa.Left + 4, Math.Min(left, wa.Right - PanelWidth - 4));
                Left = left;
                Top = top;
            }), DispatcherPriority.Loaded);
        }

        private void Collapse()
        {
            if (_collapsed) return;
            _collapsed = true;
            SizeToContent = SizeToContent.Manual;
            Width = BarW;
            Height = BarH;
            _full.Visibility = Visibility.Collapsed;
            _bar.Visibility = Visibility.Visible;
            // 回到展开前记录的精确位置，保证收起后和原胶囊完全重合
            Left = _anchorX;
            Top = _anchorY;
        }

        private void ApplyCollapsed()
        {
            _full.Visibility = _collapsed ? Visibility.Collapsed : Visibility.Visible;
            _bar.Visibility = _collapsed ? Visibility.Visible : Visibility.Collapsed;
            if (_collapsed) { Width = BarW; Height = BarH; SizeToContent = SizeToContent.Manual; }
            else { Width = PanelWidth; SizeToContent = SizeToContent.Height; }
        }

        /// <summary>收起态：小条贴死屏幕边缘，位置由吸附边 + 沿边比例决定。</summary>
        private void PositionCollapsed()
        {
            if (_settings == null) return;
            var wa = SystemParameters.WorkArea;
            double x, y;
            CollapsedRect(_settings.HudEdge, Math.Max(0, Math.Min(1, _settings.HudOffset)), wa,
                          _settings.HudFreeX, _settings.HudFreeY, out x, out y);
            Left = _anchorX = x;
            Top = _anchorY = y;
        }

        /// <summary>纯计算：给定吸附边和比例，算出胶囊左上角。free 时用保存的绝对坐标。</summary>
        private static void CollapsedRect(string edge, double off, Rect wa,
            double freeX, double freeY, out double x, out double y)
        {
            if (edge == "free")
            {
                x = freeX;
                y = freeY;
            }
            else if (edge == "left")
            {
                x = wa.Left;
                y = wa.Top + off * Math.Max(0, wa.Height - BarH);
            }
            else if (edge == "top")
            {
                x = wa.Left + off * Math.Max(0, wa.Width - BarW);
                y = wa.Top;
            }
            else if (edge == "bottom")
            {
                x = wa.Left + off * Math.Max(0, wa.Width - BarW);
                y = wa.Bottom - BarH;
            }
            else
            {
                x = wa.Right - BarW;
                y = wa.Top + off * Math.Max(0, wa.Height - BarH);
            }
        }

        /// <summary>纯计算：窗口中心离哪条边最近就吸哪条，并记住沿边的位置比例。自检直接调。</summary>
        public static void ComputeSnap(double left, double top, double w, double h,
            double waLeft, double waTop, double waRight, double waBottom,
            out string edge, out double offset)
        {
            double waW = Math.Max(1, waRight - waLeft);
            double waH = Math.Max(1, waBottom - waTop);
            double cx = left + w / 2;
            double cy = top + h / 2;

            double dl = Math.Abs(cx - waLeft);
            double dr = Math.Abs(waRight - cx);
            double dt = Math.Abs(cy - waTop);
            double db = Math.Abs(waBottom - cy);
            double best = Math.Min(Math.Min(dl, dr), Math.Min(dt, db));

            if (best == dl || best == dr)
            {
                edge = best == dl ? "left" : "right";
                double travel = Math.Max(1, waH - h);
                offset = Math.Max(0, Math.Min(1, (top - waTop) / travel));
            }
            else
            {
                edge = best == dt ? "top" : "bottom";
                double travel = Math.Max(1, waW - w);
                offset = Math.Max(0, Math.Min(1, (left - waLeft) / travel));
            }
        }

        /// <summary>拖动松手时调：只有离屏幕边缘足够近才吸附；否则记成自由位置。返回是否吸附了。</summary>
        private bool Snap()
        {
            if (_settings == null) return false;
            var wa = SystemParameters.WorkArea;
            double w = ActualWidth > 0 ? ActualWidth : PanelWidth;
            double h = ActualHeight > 0 ? ActualHeight : 200;

            double dl = Left - wa.Left;
            double dr = wa.Right - (Left + w);
            double dt = Top - wa.Top;
            double db = wa.Bottom - (Top + h);
            double nearest = Math.Min(Math.Min(dl, dr), Math.Min(dt, db));

            if (nearest > SnapDistance)
            {
                // 在屏幕中间：原地不动，也不收起，只记住自由位置
                _settings.HudEdge = "free";
                _settings.HudFreeX = _anchorX = Left;
                _settings.HudFreeY = _anchorY = Top;
                _settings.Save();
                Log.Write("速查表停在自由位置 (" + (int)Left + "," + (int)Top + ")");
                return false;
            }

            string edge;
            double offset;
            ComputeSnap(Left, Top, w, h, wa.Left, wa.Top, wa.Right, wa.Bottom, out edge, out offset);
            _settings.HudEdge = edge;
            _settings.HudOffset = offset;
            _settings.Save();

            CollapsedRect(edge, offset, wa, _settings.HudFreeX, _settings.HudFreeY, out _anchorX, out _anchorY);
            Log.Write("速查表吸附到 " + edge + "，比例 " + offset.ToString("0.00"));
            return true;
        }

        public void Rebuild(Settings s)
        {
            if (s != null) _settings = s;
            _body.Children.Clear();

            int shown = 0;
            shown += AddGroup(s, "swipe", "边缘滑动");
            shown += AddGroup(s, "tap", "边缘与角落点按");
            shown += AddGroup(s, "pad", "全板手势");

            if (shown == 0)
            {
                _body.Children.Add(new TextBlock
                {
                    Text = "还没有设置任何动作。\n在主界面右侧点手势即可绑定。",
                    Foreground = new SolidColorBrush(Color.FromRgb(0x72, 0x77, 0x8F)),
                    FontSize = 11.5,
                    LineHeight = 18,
                    TextWrapping = TextWrapping.Wrap
                });
            }
            if (_collapsed)
                Dispatcher.BeginInvoke(new Action(PositionCollapsed), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        private int AddGroup(Settings s, string group, string title)
        {
            var rows = new StackPanel();
            int count = 0;

            foreach (var def in BindingDefs.All)
            {
                if (def.Group != group) continue;
                var spec = s.Get(def.Key);
                // 只看 Kind：拖动窗口 / 最大化⇄最小化 / 模拟左键拖拽 / 锁屏 这些动作的
                // Value 本来就是空的，按 Value 判会把它们误当成「未设置」漏掉。
                if (spec == null || spec.Kind == "none") continue;
                if (!spec.Enabled) continue;

                rows.Children.Add(MakeRow(def.EdgeName + " " + def.DirName, spec.Display));
                count++;
            }

            if (count == 0) return 0;
            _body.Children.Add(new TextBlock
            {
                Text = title,
                Foreground = new SolidColorBrush(Color.FromRgb(0x8B, 0x6E, 0xFF)),
                FontSize = 10.5,
                FontWeight = FontWeights.Medium,
                Margin = new Thickness(0, _body.Children.Count == 0 ? 0 : 8, 0, 4)
            });
            _body.Children.Add(rows);
            return count;
        }

        private static FrameworkElement MakeRow(string gesture, string action)
        {
            var row = new DockPanel { Margin = new Thickness(0, 2.5, 0, 2.5), LastChildFill = true };
            var act = new TextBlock
            {
                Text = action,
                Foreground = new SolidColorBrush(Color.FromRgb(0xB4, 0xB8, 0xCC)),
                FontSize = 11.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 150,
                TextAlignment = TextAlignment.Right
            };
            DockPanel.SetDock(act, Dock.Right);
            row.Children.Add(act);
            row.Children.Add(new TextBlock
            {
                Text = gesture,
                Foreground = new SolidColorBrush(Color.FromRgb(0xE6, 0xE8, 0xF2)),
                FontSize = 11.5,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            return row;
        }

        // ---------- 生命周期 ----------

        public static void Apply(Settings s)
        {
            if (s != null && s.HudVisible) Show(s);
            else CloseHud();
        }

        public static void Show(Settings s)
        {
            if (_current != null && _current.IsVisible)
            {
                _current.Rebuild(s);
                return;
            }
            CloseHud();
            var w = new GestureHud();
            _current = w;
            w.Closed += (a, b) => { if (ReferenceEquals(_current, w)) _current = null; };
            try
            {
                w.Show();
                w.Rebuild(s);
                Log.Write("HUD 已显示，行数=" + w._body.Children.Count + " 高=" + (int)w.ActualHeight);
            }
            catch (Exception ex)
            {
                Log.Write("手势速查表显示失败：" + ex.GetType().Name + " " + ex.Message);
                _current = null;
                try { w.Close(); } catch { }
            }
        }

        public static void Refresh(Settings s)
        {
            if (_current != null && _current.IsVisible) _current.Rebuild(s);
        }

        public static void CloseHud()
        {
            if (_current == null) return;
            var w = _current;
            _current = null;
            try { w.Close(); } catch { }
        }

        public static void Toggle(Settings s)
        {
            if (s == null) return;
            s.HudVisible = !s.HudVisible;
            Apply(s);
        }
    }
}
