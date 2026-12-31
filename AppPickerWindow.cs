using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace EdgePad
{
    /// <summary>
    /// 全屏十字准星程序拾取遮罩：
    /// 点击「+ 拾取程序」后覆盖整个虚拟桌面，鼠标变为十字准星，实时显示光标下窗口的友好名称与进程名，
    /// 单击目标窗口即完成拾取；Esc 或右键取消。
    /// </summary>
    public sealed class AppPickerWindow : Window
    {
        public string PickedProcess { get; private set; }
        public string PickedFriendly { get; private set; }

        private readonly Border _hint;
        private readonly TextBlock _hintTitle;
        private readonly TextBlock _hintSub;
        private string _hoverProcess = "";
        private string _hoverFriendly = "";
        private string _hoverTitle = "";
        private bool _hasTarget;

        private static readonly Brush HintBg = Freeze(new SolidColorBrush(Color.FromArgb(0xF2, 0x14, 0x17, 0x22)));
        private static readonly Brush HintBd = Freeze(new SolidColorBrush(Color.FromRgb(0x8B, 0x6E, 0xFF)));
        private static readonly Brush BannerBg = Freeze(new SolidColorBrush(Color.FromArgb(0xE6, 0x11, 0x13, 0x1E)));
        private static readonly Brush BannerBd = Freeze(new SolidColorBrush(Color.FromRgb(0x3A, 0x40, 0x60)));
        private static readonly Brush TextPrimary = Freeze(new SolidColorBrush(Color.FromRgb(0xEF, 0xF1, 0xF7)));
        private static readonly Brush TextAccent = Freeze(new SolidColorBrush(Color.FromRgb(0xC4, 0xB5, 0xFD)));
        private static readonly Brush TextDim = Freeze(new SolidColorBrush(Color.FromRgb(0x9A, 0xA1, 0xBC)));

        private static Brush Freeze(Brush b) { b.Freeze(); return b; }

        public AppPickerWindow()
        {
            Title = "拾取程序";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = SystemParameters.VirtualScreenLeft;
            Top = SystemParameters.VirtualScreenTop;
            Width = SystemParameters.VirtualScreenWidth;
            Height = SystemParameters.VirtualScreenHeight;
            Focusable = true;
            Cursor = Cursors.Cross;

            // alpha=1 的近乎透明底色：WPF 分层窗口 alpha=0 的像素会鼠标穿透，必须保留 1/255 才能接收点击
            var root = new Grid
            {
                Background = new SolidColorBrush(Color.FromArgb(1, 0x0B, 0x0F, 0x1A)),
                Cursor = Cursors.Cross
            };

            var banner = new Border
            {
                Background = BannerBg,
                BorderBrush = BannerBd,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(18, 10, 18, 10),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 26, 0, 0),
                IsHitTestVisible = false,
                Child = new StackPanel
                {
                    Children =
                    {
                        new TextBlock
                        {
                            Text = "拾取程序",
                            Foreground = TextPrimary,
                            FontSize = 14,
                            FontWeight = FontWeights.SemiBold,
                            TextAlignment = TextAlignment.Center
                        },
                        new TextBlock
                        {
                            Text = "把鼠标移到目标程序窗口上单击即可拾取 · Esc 或右键取消",
                            Foreground = TextDim,
                            FontSize = 11.5,
                            Margin = new Thickness(0, 3, 0, 0),
                            TextAlignment = TextAlignment.Center
                        }
                    }
                }
            };
            root.Children.Add(banner);

            var hintStack = new StackPanel();
            _hintTitle = new TextBlock
            {
                Text = "将要拾取的程序",
                Foreground = TextPrimary,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            _hintSub = new TextBlock
            {
                Text = "移动鼠标指向目标窗口",
                Foreground = TextDim,
                FontSize = 11,
                Margin = new Thickness(0, 2, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            hintStack.Children.Add(_hintTitle);
            hintStack.Children.Add(_hintSub);

            _hint = new Border
            {
                Background = HintBg,
                BorderBrush = HintBd,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(11, 7, 11, 7),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                MaxWidth = 420,
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false,
                Child = hintStack
            };
            root.Children.Add(_hint);

            Content = root;
            MouseMove += OnOverlayMouseMove;
            MouseLeftButtonDown += OnOverlayLeftDown;
            MouseRightButtonDown += OnOverlayRightDown;
            PreviewKeyDown += OnOverlayKeyDown;
            Loaded += (s, e) =>
            {
                try { Activate(); Focus(); Keyboard.Focus(this); } catch { }
            };
        }

        private void OnOverlayKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                DialogResult = false;
            }
        }

        private void OnOverlayRightDown(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            DialogResult = false;
        }

        private void OnOverlayLeftDown(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            UpdateHover();
            if (!_hasTarget || string.IsNullOrEmpty(_hoverProcess)) return;
            PickedProcess = ForegroundApp.NormalizeProc(_hoverProcess);
            PickedFriendly = string.IsNullOrEmpty(_hoverFriendly) ? PickedProcess : _hoverFriendly;
            DialogResult = true;
        }

        private void OnOverlayMouseMove(object sender, MouseEventArgs e)
        {
            UpdateHover();
        }

        private void UpdateHover()
        {
            Native.POINT p;
            if (!Native.GetCursorPos(out p)) return;

            string proc, friendly, title;
            bool ok = ForegroundApp.TryDescribeWindowAtPoint(p.X, p.Y, out proc, out friendly, out title);
            _hasTarget = ok;
            if (ok)
            {
                _hoverProcess = proc;
                _hoverFriendly = friendly;
                _hoverTitle = title;
                string label = string.IsNullOrEmpty(friendly) || string.Equals(friendly, proc, StringComparison.OrdinalIgnoreCase)
                    ? proc
                    : friendly + "（" + proc + "）";
                _hintTitle.Text = "点击选择：" + label;
                _hintSub.Text = string.IsNullOrWhiteSpace(title) ? "单击拾取该程序" : ("窗口：" + title);
            }
            else
            {
                _hoverProcess = "";
                _hoverFriendly = "";
                _hoverTitle = "";
                _hintTitle.Text = "此处没有可拾取的程序窗口";
                _hintSub.Text = "把鼠标移到目标程序窗口上 · Esc 或右键取消";
            }

            // 提示框跟随光标，自动避开屏幕右/下边缘
            Point dip;
            try { dip = PointFromScreen(new Point(p.X, p.Y)); }
            catch { dip = new Point(0, 0); }
            _hint.Visibility = Visibility.Visible;
            _hint.Measure(new Size(420, 200));
            double w = _hint.DesiredSize.Width;
            double h = _hint.DesiredSize.Height;
            double x = dip.X + 18;
            double y = dip.Y + 20;
            if (x + w > ActualWidth - 8) x = Math.Max(8, dip.X - w - 14);
            if (y + h > ActualHeight - 8) y = Math.Max(8, dip.Y - h - 12);
            _hint.Margin = new Thickness(x, y, 0, 0);
        }
    }
}
