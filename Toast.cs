using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace EdgePad
{
    /// <summary>
    /// 右下角的小提示条（截图完成、媒体键、屏幕亮度进度等）。要求：不抢焦点、不挡点击、自动淡出。
    /// </summary>
    public sealed class Toast : Window
    {
        private readonly DispatcherTimer _hold;
        private readonly TextBlock _titleTb;
        private readonly TextBlock _detailTb;
        private readonly Border _barTrack;
        private readonly Border _barFill;
        private readonly bool _isProgress;
        private const double BarWidth = 196;

        public Toast(string title, string detail, int? progressPercent = null, string progressText = null)
        {
            _isProgress = progressPercent.HasValue;

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;          // 不抢前台焦点
            Topmost = true;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Opacity = 0;

            var stack = new StackPanel();
            var header = new DockPanel();
            _titleTb = new TextBlock
            {
                Text = title,
                Foreground = new SolidColorBrush(_isProgress ? Color.FromRgb(0xC4, 0xB5, 0xFD) : Color.FromRgb(0x5E, 0xEA, 0xA8)),
                FontSize = 13,
                FontWeight = FontWeights.SemiBold
            };
            DockPanel.SetDock(_titleTb, Dock.Left);
            header.Children.Add(_titleTb);

            if (_isProgress)
            {
                _detailTb = new TextBlock
                {
                    Text = string.IsNullOrEmpty(progressText) ? progressPercent.Value + "%" : progressText,
                    Foreground = new SolidColorBrush(Color.FromRgb(0xEF, 0xF1, 0xF7)),
                    FontSize = 12.5,
                    FontWeight = FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Right
                };
                DockPanel.SetDock(_detailTb, Dock.Right);
                header.Children.Add(_detailTb);
                stack.Children.Add(header);

                _barFill = new Border
                {
                    Background = new SolidColorBrush(Color.FromRgb(0x8B, 0x6E, 0xFF)),
                    CornerRadius = new CornerRadius(3),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Height = 6,
                    Width = BarWidth * Math.Max(0, Math.Min(100, progressPercent.Value)) / 100.0
                };
                _barTrack = new Border
                {
                    Background = new SolidColorBrush(Color.FromRgb(0x23, 0x26, 0x38)),
                    CornerRadius = new CornerRadius(3),
                    Width = BarWidth,
                    Height = 6,
                    Margin = new Thickness(0, 9, 0, 2),
                    Child = _barFill
                };
                stack.Children.Add(_barTrack);
            }
            else
            {
                stack.Children.Add(header);
                if (!string.IsNullOrEmpty(detail))
                {
                    _detailTb = new TextBlock
                    {
                        Text = detail,
                        Foreground = new SolidColorBrush(Color.FromRgb(0xB4, 0xB8, 0xCC)),
                        FontSize = 11.5,
                        Margin = new Thickness(0, 4, 0, 0),
                        TextWrapping = TextWrapping.Wrap,
                        MaxWidth = 300
                    };
                    stack.Children.Add(_detailTb);
                }
            }

            Content = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xF5, 0x13, 0x15, 0x1F)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x70, 0x8B, 0x6E, 0xFF)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(16, 11, 16, 11),
                Child = stack
            };

            SourceInitialized += (s, e) =>
            {
                var h = new WindowInteropHelper(this).Handle;
                int ex = Native.GetWindowLong(h, -20);                       // GWL_EXSTYLE
                ex |= 0x08000000;   // WS_EX_NOACTIVATE
                ex |= 0x00000020;   // WS_EX_TRANSPARENT（鼠标穿透）
                ex |= 0x00000080;   // WS_EX_TOOLWINDOW
                Native.SetWindowLong(h, -20, ex);
            };

            Loaded += (s, e) =>
            {
                var wa = SystemParameters.WorkArea;
                Left = wa.Right - ActualWidth - 24;
                Top = wa.Bottom - ActualHeight - 24;
                var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120));
                BeginAnimation(OpacityProperty, fade);
            };

            _hold = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(_isProgress ? 1200 : 1400) };
            _hold.Tick += (s, e) =>
            {
                _hold.Stop();
                var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(240));
                fade.Completed += (a, b) => { try { Close(); } catch { } };
                BeginAnimation(OpacityProperty, fade);
            };
            _hold.Start();
        }

        private void UpdateProgress(string title, int percent, string text)
        {
            int pct = Math.Max(0, Math.Min(100, percent));
            _titleTb.Text = title;
            if (_detailTb != null) _detailTb.Text = string.IsNullOrEmpty(text) ? pct + "%" : text;
            if (_barFill != null) _barFill.Width = BarWidth * pct / 100.0;
            BeginAnimation(OpacityProperty, null);
            Opacity = 1;
            _hold.Stop();
            _hold.Start();
        }

        private static Toast _current;

        /// <summary>只留一个提示条：新的直接顶掉旧的。</summary>
        public static void Show(string title, string detail)
        {
            if (_current != null) { try { _current.Close(); } catch { } _current = null; }
            var t = new Toast(title, detail);
            _current = t;
            t.Closed += (s, e) => { if (ReferenceEquals(_current, t)) _current = null; };
            try { t.Show(); } catch { _current = null; }
        }

        /// <summary>进度类 HUD（如屏幕亮度）：连续更新时原地刷新，不闪烁。</summary>
        public static void ShowProgress(string title, int percent)
        {
            ShowProgressText(title, null, percent);
        }

        /// <summary>进度类 HUD，右侧显示自定义文本（如视频的 "01:23 / 45:00"）。</summary>
        public static void ShowProgressText(string title, string text, int percent)
        {
            if (_current != null && _current._isProgress && _current.IsVisible)
            {
                _current.UpdateProgress(title, percent, text);
                return;
            }
            if (_current != null) { try { _current.Close(); } catch { } _current = null; }
            var t = new Toast(title, null, percent, text);
            _current = t;
            t.Closed += (s, e) => { if (ReferenceEquals(_current, t)) _current = null; };
            try { t.Show(); } catch { _current = null; }
        }

        public static void CloseCurrent()
        {
            if (_current == null) return;
            var t = _current;
            _current = null;
            try { t.Close(); } catch { }
        }
    }

    /// <summary>
    /// 视频模式激活时的屏幕右上角极简状态角标：低透明度、置顶、不抢焦点、鼠标穿透，防切回 IDE 后忘关模式。
    /// </summary>
    public sealed class VideoBadge : Window
    {
        private readonly TextBlock _label;
        private readonly FrameworkElement _muteIcon;
        private static volatile VideoBadge _instance;
        private static volatile bool _muted;
        private static System.Threading.Timer _muteWatch;
        private static int _muteBusy;
        private const int MutePollMs = 500;

        // 静音图标矢量路径（16×16 视口）：喇叭 + 斜叉
        internal const string MuteSpeakerData = "M2,6 L5,6 L9,2.6 L9,13.4 L5,10 L2,10 Z";
        internal const string MuteCrossData = "M10.8,5.9 L14.4,9.5 M14.4,5.9 L10.8,9.5";

        private VideoBadge(bool immersive)
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Opacity = 0.62;

            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(new System.Windows.Shapes.Ellipse
            {
                Width = 6,
                Height = 6,
                Fill = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8)),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            _label = new TextBlock
            {
                Text = immersive ? "视频 · 沉浸" : "视频模式",
                Foreground = new SolidColorBrush(Color.FromRgb(0xE2, 0xE8, 0xF0)),
                FontSize = 11,
                FontWeight = FontWeights.Medium,
                VerticalAlignment = VerticalAlignment.Center
            };
            row.Children.Add(_label);

            // 系统静音时在文字右侧显示静音图标（喇叭 + 斜叉，矢量绘制，不依赖图标字体）
            _muteIcon = BuildMuteIcon(_muted);
            row.Children.Add(_muteIcon);

            Content = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xC8, 0x10, 0x13, 0x1E)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0x38, 0xBD, 0xF8)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(9, 4, 10, 4),
                Child = row
            };

            SourceInitialized += (s, e) =>
            {
                var h = new WindowInteropHelper(this).Handle;
                int ex = Native.GetWindowLong(h, -20);
                ex |= 0x08000000;   // WS_EX_NOACTIVATE
                ex |= 0x00000020;   // WS_EX_TRANSPARENT
                ex |= 0x00000080;   // WS_EX_TOOLWINDOW
                Native.SetWindowLong(h, -20, ex);
            };

            Loaded += (s, e) => PositionTopRight();
        }

        private void PositionTopRight()
        {
            var wa = SystemParameters.WorkArea;
            Left = wa.Right - ActualWidth - 16;
            Top = wa.Top + 14;
        }

        private void UpdateText(bool immersive)
        {
            _label.Text = immersive ? "视频 · 沉浸" : "视频模式";
            UpdateLayout();
            PositionTopRight();
        }

        private static FrameworkElement BuildMuteIcon(bool muted)
        {
            var fg = new SolidColorBrush(Color.FromRgb(0xE2, 0xE8, 0xF0));
            var canvas = new Canvas { Width = 16, Height = 16 };
            canvas.Children.Add(new System.Windows.Shapes.Path
            {
                Fill = fg,
                Data = Geometry.Parse(MuteSpeakerData)
            });
            canvas.Children.Add(new System.Windows.Shapes.Path
            {
                Stroke = fg,
                StrokeThickness = 1.5,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                Data = Geometry.Parse(MuteCrossData)
            });
            return new Viewbox
            {
                Width = 12,
                Height = 12,
                Child = canvas,
                Stretch = Stretch.Uniform,
                Visibility = muted ? Visibility.Visible : Visibility.Collapsed,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(5, 0, 0, 0)
            };
        }

        private void UpdateMute(bool muted)
        {
            if (_muteIcon == null) return;
            var vis = muted ? Visibility.Visible : Visibility.Collapsed;
            if (_muteIcon.Visibility == vis) return;
            _muteIcon.Visibility = vis;
            UpdateLayout();
            PositionTopRight();
        }

        private static bool ReadMute()
        {
            try { bool m; return Audio.TryGetMute(out m) && m; }
            catch { return false; }
        }

        // 系统静音可能由静音键、托盘音量、其它程序或视频模式双击右边缘改变，角标显示期间后台每 500ms 核对一次
        private static void StartMuteWatch()
        {
            try
            {
                if (_muteWatch == null)
                    _muteWatch = new System.Threading.Timer(_ => PollMute(), null, 0, MutePollMs);
                else
                    _muteWatch.Change(0, MutePollMs);
            }
            catch { }
        }

        private static void StopMuteWatch()
        {
            try
            {
                if (_muteWatch != null)
                    _muteWatch.Change(System.Threading.Timeout.Infinite, System.Threading.Timeout.Infinite);
            }
            catch { }
        }

        private static void PollMute()
        {
            if (System.Threading.Interlocked.CompareExchange(ref _muteBusy, 1, 0) != 0) return;
            try
            {
                bool muted = ReadMute();
                if (muted == _muted) return;
                _muted = muted;
                var b = _instance;
                if (b == null) return;
                try
                {
                    b.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (ReferenceEquals(_instance, b)) b.UpdateMute(_muted);
                    }));
                }
                catch { }
            }
            finally { System.Threading.Interlocked.Exchange(ref _muteBusy, 0); }
        }

        public static void Sync(bool show, bool immersive)
        {
            if (!show)
            {
                HideBadge();
                return;
            }
            if (_instance != null && _instance.IsVisible)
            {
                _instance.UpdateText(immersive);
                _instance.UpdateMute(_muted);
                StartMuteWatch();
                return;
            }
            HideBadge();
            var b = new VideoBadge(immersive);
            _instance = b;
            b.Closed += (s, e) =>
            {
                if (ReferenceEquals(_instance, b)) { _instance = null; StopMuteWatch(); }
            };
            try { b.Show(); } catch { _instance = null; }
            if (_instance != null) StartMuteWatch();
        }

        public static void HideBadge()
        {
            StopMuteWatch();
            if (_instance == null) return;
            var b = _instance;
            _instance = null;
            try { b.Close(); } catch { }
        }
    }
}
