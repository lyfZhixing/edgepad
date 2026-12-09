using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace EdgePad
{
    /// <summary>
    /// 自录手势画板：
    /// 主窗口把触摸板 125Hz 的原始触点直接喂进来（<see cref="Feed"/>），
    /// 在按触控板比例的画布上实时描轨迹；抬手即一笔结束，可重画，保存后进入模板列表。
    /// <para>
    /// 交互设计核心原则——绝不劫持正常鼠标操作：
    /// 1. 平时触摸板单指移动/点击 100% 正常，随时可点「保存 / 重画 / 取消 / ×」或编辑名字；
    /// 2. 直接用「双指或三指」在触摸板上画（与实际使用时一致），自动开始录制，抬手锁定；
    /// 3. 也可以点「单指录制」（或按空格）用单指画一笔，仅在画的过程中冻结光标，抬手立刻恢复；
    /// 4. 也可以直接用鼠标在画布内按住左键拖拽画一笔。
    /// </para>
    /// </summary>
    public sealed class StrokeRecorder : Window
    {
        /// <summary>抽稀阈值：比这更近的点不记（相对触控板长边）。</summary>
        private const double ThinRatio = 0.012;
        /// <summary>少于这个点数视为没画东西。</summary>
        private const int MinPoints = 8;

        private readonly Canvas _pad = new Canvas();
        private readonly Border _padHost = new Border();
        private readonly TextBlock _status = new TextBlock();
        private readonly TextBox _name = new TextBox();
        private readonly Button _singleBtn = new Button { Content = "单指录制 (空格)" };
        private readonly Button _save = new Button { Content = "保存", IsEnabled = false };
        private readonly Button _redraw = new Button { Content = "重画" };
        private readonly Button _cancel = new Button { Content = "取消" };

        private readonly List<double> _xs = new List<double>();
        private readonly List<double> _ys = new List<double>();
        private Polyline _live;
        private bool _drawing;           // 当前正在通过触摸板 HID 录制一笔
        private bool _mouseDrawing;      // 当前正在通过画布内鼠标左键拖拽录制一笔
        private bool _armedSingle;       // 是否已开启「单指触摸板录制」模式（画完一笔自动关闭）
        private bool _touchMultiStroke;  // 本笔由双指/三指触发（抬手过程中短暂残留单指时不中断）
        private bool _cursorFrozen;      // 单指录制期间冻结光标，避免指针乱跑
        private long _lastTouchMs;
        private int _maxX = 1800, _maxY = 1275;
        private double _padW = 420, _padH = 298;

        /// <summary>编辑已有模板时非 null：保存时替换这个 Id 的模板而不是新增。</summary>
        private readonly string _editId;

        /// <summary>保存成功后由窗口返回：新模板（或被替换的模板）。</summary>
        public StrokeTemplate Saved { get; private set; }

        private readonly Func<List<StrokeTemplate>> _existing;

        public StrokeRecorder(Func<List<StrokeTemplate>> existing, StrokeTemplate edit = null)
        {
            _existing = existing;
            _editId = edit != null ? edit.Id : null;

            Title = edit != null ? "重画手势 · " + edit.Name : "画一个新手势";
            Width = 540;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = new SolidColorBrush(Color.FromRgb(0x10, 0x11, 0x18));
            Foreground = new SolidColorBrush(Color.FromRgb(0xEF, 0xF1, 0xF7));

            SourceInitialized += (s, e) => ActionDialog.ApplyDarkTitleBar(this);

            var root = new StackPanel { Margin = new Thickness(18) };
            Content = root;

            var tip = new TextBlock
            {
                Text = "方式一：直接用双指或三指在触摸板上画一笔（与平时触发方式一致），抬手完成。\n"
                     + "方式二：按住鼠标左键在下方画布内直接画；或点「单指录制」后用单指在触摸板上画。\n"
                     + "注意：录入的是形状，与起笔位置、大小无关。",
                Foreground = new SolidColorBrush(Color.FromRgb(0x8D, 0x93, 0xAA)),
                FontSize = 11.5, LineHeight = 17, TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10)
            };
            root.Children.Add(tip);

            // 触控板画布：按真实比例，打开即渲染完整尺寸
            _padHost.Background = new SolidColorBrush(Color.FromRgb(0x0C, 0x0D, 0x13));
            _padHost.BorderBrush = new SolidColorBrush(Color.FromRgb(0x23, 0x26, 0x38));
            _padHost.BorderThickness = new Thickness(1);
            _padHost.CornerRadius = new CornerRadius(12);
            _padHost.Padding = new Thickness(14);
            _padHost.HorizontalAlignment = HorizontalAlignment.Center;

            _pad.ClipToBounds = true;
            _pad.Background = Brushes.Transparent;   // 必须非 null 才能接收画布内鼠标拖拽命中
            _pad.Cursor = Cursors.Cross;
            LayoutPad();
            _padHost.Child = _pad;
            root.Children.Add(_padHost);

            // 支持直接在画布内按住鼠标左键拖拽画轨迹
            _pad.MouseLeftButtonDown += OnPadMouseDown;
            _pad.MouseMove += OnPadMouseMove;
            _pad.MouseLeftButtonUp += OnPadMouseUp;
            _pad.LostMouseCapture += (s, e) => { if (_mouseDrawing) EndMouseStroke(); };

            _status.Text = "用双指/三指在触摸板上画一笔，或在画布内拖拽鼠标…";
            _status.Foreground = new SolidColorBrush(Color.FromRgb(0x8D, 0x93, 0xAA));
            _status.FontSize = 11.5;
            _status.Margin = new Thickness(0, 8, 0, 0);
            _status.HorizontalAlignment = HorizontalAlignment.Center;
            root.Children.Add(_status);

            var nameRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 10, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center
            };
            nameRow.Children.Add(new TextBlock
            {
                Text = "名字",
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0),
                FontSize = 12.5
            });
            _name.Width = 220;
            _name.Height = 30;
            _name.Text = edit != null ? edit.Name : SuggestName(existing != null ? existing() : null);
            nameRow.Children.Add(_name);
            root.Children.Add(nameRow);

            var btnRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 12, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center
            };
            StyleBtn(_singleBtn, false);
            StyleBtn(_save, true);
            StyleBtn(_redraw, false);
            StyleBtn(_cancel, false);
            btnRow.Children.Add(_singleBtn);
            btnRow.Children.Add(_save);
            btnRow.Children.Add(_redraw);
            btnRow.Children.Add(_cancel);
            root.Children.Add(btnRow);

            _singleBtn.Click += (s, e) => ToggleSingleArmed();
            _save.Click += (s, e) => { if (TrySave()) DialogResult = true; };
            _redraw.Click += (s, e) => ClearStroke();
            _cancel.Click += (s, e) => { SetSingleArmed(false); DialogResult = false; };

            PreviewKeyDown += OnKeyDown;
            Deactivated += (s, e) => { if (_drawing) EndTouchStroke(); ReleaseCursorFreeze(); };
            Closed += (s, e) =>
            {
                _drawing = false;
                _mouseDrawing = false;
                _armedSingle = false;
                ReleaseCursorFreeze();
                ClickSuppressor.Disarm();
            };

            if (edit != null && edit.Xs != null && edit.Ys != null && edit.Xs.Length >= 2)
            {
                DrawReferenceStroke(edit);
            }
        }

        private void StyleBtn(Button b, bool primary)
        {
            var res = TryFindResource(primary ? "PrimaryButton" : "GhostButton") as Style;
            if (res != null) b.Style = res;
            b.Height = 30;
            b.MinWidth = primary ? 84 : 78;
            b.Padding = new Thickness(12, 4, 12, 4);
            b.Margin = new Thickness(4, 0, 4, 0);
        }

        private void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                if (_drawing) EndTouchStroke();
                if (_mouseDrawing) EndMouseStroke();
                if (_armedSingle)
                {
                    SetSingleArmed(false);
                    _status.Text = "已退出单指录制。可直接用双指/三指画，或在画布内拖拽鼠标。";
                    e.Handled = true;
                    return;
                }
                DialogResult = false;
                e.Handled = true;
            }
            else if (e.Key == Key.Space && !_name.IsKeyboardFocused)
            {
                ToggleSingleArmed();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && _save.IsEnabled)
            {
                if (TrySave()) DialogResult = true;
                e.Handled = true;
            }
        }

        private void ToggleSingleArmed()
        {
            SetSingleArmed(!_armedSingle);
            if (_armedSingle)
            {
                _status.Text = "单指录制已开启：请在触摸板上用单指画一笔，抬手自动结束（按 Esc 取消）";
            }
            else
            {
                _status.Text = HasValidStroke()
                    ? "已记录 " + _xs.Count + " 个点。满意就填名字保存，不满意点「重画」。"
                    : "用双指/三指在触摸板上画一笔，或在画布内拖拽鼠标…";
            }
        }

        private void SetSingleArmed(bool on)
        {
            _armedSingle = on;
            _singleBtn.Content = on ? "退出单指录制" : "单指录制 (空格)";
            _padHost.BorderBrush = new SolidColorBrush(on
                ? Color.FromRgb(0x8B, 0x6E, 0xFF)
                : Color.FromRgb(0x23, 0x26, 0x38));
            if (!on) ReleaseCursorFreeze();
        }

        private static string SuggestName(List<StrokeTemplate> existing)
        {
            int i = 1;
            string name = "手势 1";
            while (existing != null)
            {
                bool clash = false;
                foreach (var t in existing) if (t != null && t.Name == name) { clash = true; break; }
                if (!clash) return name;
                i++;
                name = "手势 " + i;
            }
            return name;
        }

        /// <summary>供主窗口定时器调用：若触控板漏发抬手空帧，超时后自动结束当前一笔并解除冻结。</summary>
        public void Tick(long nowMs)
        {
            if (_drawing && nowMs - _lastTouchMs > 150)
            {
                EndTouchStroke();
            }
        }

        /// <summary>主窗口每帧调一次（UI 线程）。contacts 空 = 手已抬。</summary>
        public void Feed(List<Contact> contacts, int maxX, int maxY)
        {
            if (maxX > 0 && (maxX != _maxX || Math.Max(1, maxY) != _maxY))
            {
                _maxX = maxX;
                _maxY = Math.Max(1, maxY);
                LayoutPad();
            }

            // 鼠标正在画布内拖拽时，忽略触摸板 HID 报文避免互相干扰
            if (_mouseDrawing) return;

            int n = contacts == null ? 0 : contacts.Count;
            long now = Environment.TickCount64;

            if (n == 0)
            {
                if (_drawing) EndTouchStroke();
                return;
            }

            // 未开启「单指录制」且当前不在画：单指移动/点击必须 100% 放行给系统鼠标，
            // 绝不能抢占轨迹或吞掉点击；只有双指/三指落板才自动开始录制。
            if (!_drawing)
            {
                if (n >= 2)
                {
                    _touchMultiStroke = true;
                    StartStroke(freezeCursor: false);
                }
                else if (_armedSingle)
                {
                    _touchMultiStroke = false;
                    StartStroke(freezeCursor: true);
                }
                else
                {
                    return;
                }
            }
            else if (_touchMultiStroke && n == 1)
            {
                // 双指/三指抬手过程中，手指常有 10~30ms 不同步短暂剩 1 指：
                // 保持当前笔但不把残指偏移记入轨迹，等完全抬手（n==0）或超时收尾。
                _lastTouchMs = now;
                return;
            }

            _lastTouchMs = now;
            if (_cursorFrozen) ClickSuppressor.FreezePointer(160);

            double cx, cy;
            Centroid(contacts, out cx, out cy);
            AppendPoint(cx, cy);
        }

        private void OnPadMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (_drawing) return;
            SetSingleArmed(false);
            _mouseDrawing = true;
            _pad.CaptureMouse();
            StartStroke(freezeCursor: false);
            var pt = e.GetPosition(_pad);
            AppendPadPoint(pt);
            e.Handled = true;
        }

        private void OnPadMouseMove(object sender, MouseEventArgs e)
        {
            if (!_mouseDrawing) return;
            if (e.LeftButton != MouseButtonState.Pressed) { EndMouseStroke(); return; }
            AppendPadPoint(e.GetPosition(_pad));
        }

        private void OnPadMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (!_mouseDrawing) return;
            EndMouseStroke();
            e.Handled = true;
        }

        private void AppendPadPoint(Point pt)
        {
            double x = Math.Max(0, Math.Min(_padW, pt.X)) / Math.Max(1, _padW) * _maxX;
            double y = Math.Max(0, Math.Min(_padH, pt.Y)) / Math.Max(1, _padH) * _maxY;
            AppendPoint(x, y);
        }

        private void AppendPoint(double cx, double cy)
        {
            if (_xs.Count > 0)
            {
                double dx = cx - _xs[_xs.Count - 1];
                double dy = cy - _ys[_ys.Count - 1];
                if (Math.Sqrt(dx * dx + dy * dy) < Thin()) return;
            }
            _xs.Add(cx);
            _ys.Add(cy);
            DrawLive();
        }

        private double Thin() { return ThinRatio * Math.Max(_maxX, _maxY); }

        private void StartStroke(bool freezeCursor)
        {
            _drawing = !_mouseDrawing;
            _lastTouchMs = Environment.TickCount64;
            _xs.Clear();
            _ys.Clear();
            _pad.Children.Clear();    // 每次起新笔必须清空旧轨迹，避免叠加清不掉
            _save.IsEnabled = false;

            if (freezeCursor) FreezeCursorNow();

            _live = new Polyline
            {
                Stroke = new SolidColorBrush(Color.FromRgb(0x8B, 0x6E, 0xFF)),
                StrokeThickness = 3,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round
            };
            _pad.Children.Add(_live);
            _status.Text = "正在记录…抬手结束";
        }

        private void EndTouchStroke()
        {
            _drawing = false;
            _touchMultiStroke = false;
            ReleaseCursorFreeze();
            if (_armedSingle) SetSingleArmed(false);
            UpdateAfterStroke();
        }

        private void EndMouseStroke()
        {
            _mouseDrawing = false;
            if (_pad.IsMouseCaptured) _pad.ReleaseMouseCapture();
            UpdateAfterStroke();
        }

        private bool HasValidStroke()
        {
            if (_xs.Count < MinPoints) return false;
            return StrokeMatcher.PathLength(_xs, _ys, Math.Max(1, _maxX), Math.Max(1, _maxY)) >= StrokeMatcher.MinLength;
        }

        private void UpdateAfterStroke()
        {
            bool valid = HasValidStroke();
            _save.IsEnabled = valid;
            if (valid)
            {
                _status.Text = "已记录 " + _xs.Count + " 个点。满意就填名字点「保存」，不满意点「重画」。";
            }
            else if (_xs.Count > 0)
            {
                _status.Text = "轨迹太短，请画大一点（或点「重画」清除）。";
            }
            else
            {
                _status.Text = "用双指/三指在触摸板上画一笔，或在画布内拖拽鼠标…";
            }
        }

        /// <summary>清空当前画布与已录轨迹，并退出单指录制态（供「重画」按钮与自检调用）。</summary>
        internal void ClearStroke()
        {
            _drawing = false;
            _touchMultiStroke = false;
            if (_mouseDrawing)
            {
                _mouseDrawing = false;
                if (_pad.IsMouseCaptured) _pad.ReleaseMouseCapture();
            }
            SetSingleArmed(false);
            ReleaseCursorFreeze();
            ClickSuppressor.Disarm();

            _xs.Clear();
            _ys.Clear();
            _pad.Children.Clear();
            _live = null;
            _save.IsEnabled = false;
            _status.Text = "已清除。用双指/三指在触摸板上画一笔，或在画布内拖拽鼠标…";
        }

        private void FreezeCursorNow()
        {
            ClickSuppressor.FreezePointer(160);
            Native.POINT p;
            if (Native.GetCursorPos(out p))
            {
                var r = new Native.RECT { Left = p.X, Top = p.Y, Right = p.X + 1, Bottom = p.Y + 1 };
                Native.ClipCursor(ref r);
            }
            _cursorFrozen = true;
        }

        private void ReleaseCursorFreeze()
        {
            if (!_cursorFrozen) return;
            _cursorFrozen = false;
            Native.ClipCursor(IntPtr.Zero);
            ClickSuppressor.DisarmPointerFreeze();
        }

        private void LayoutPad()
        {
            // 触控板通常横向更宽；画布按真实长宽比，最长边 420
            double ratio = (double)_maxY / Math.Max(1, _maxX);
            _padW = 420;
            _padH = Math.Max(160, Math.Min(340, 420 * ratio));
            _pad.Width = _padW;
            _pad.Height = _padH;
        }

        private void DrawReferenceStroke(StrokeTemplate edit)
        {
            var refLine = new Polyline
            {
                Stroke = new SolidColorBrush(Color.FromArgb(0x55, 0x8B, 0x6E, 0xFF)),
                StrokeThickness = 2,
                StrokeDashArray = new DoubleCollection { 4, 3 },
                StrokeLineJoin = PenLineJoin.Round
            };
            var pc = new PointCollection(edit.Xs.Length);
            for (int i = 0; i < edit.Xs.Length; i++)
                pc.Add(new Point(edit.Xs[i] * _padW, edit.Ys[i] * _padH));
            refLine.Points = pc;
            _pad.Children.Add(refLine);
        }

        private void DrawLive()
        {
            if (_live == null) return;
            double kx = _padW / Math.Max(1, _maxX);
            double ky = _padH / Math.Max(1, _maxY);
            var pc = new PointCollection(_xs.Count);
            for (int i = 0; i < _xs.Count; i++) pc.Add(new Point(_xs[i] * kx, _ys[i] * ky));
            _live.Points = pc;
        }

        private bool TrySave()
        {
            if (_xs.Count < MinPoints) { _status.Text = "轨迹太短，先画一笔再说。"; return false; }

            string name = (_name.Text ?? "").Trim();
            if (name.Length == 0) { _status.Text = "先给手势起个名字。"; _name.Focus(); return false; }

            // 归一化到 0~1（与模板匹配器的约定一致）
            var xs = new double[_xs.Count];
            var ys = new double[_ys.Count];
            for (int i = 0; i < xs.Length; i++) { xs[i] = _xs[i] / _maxX; ys[i] = _ys[i] / _maxY; }

            // 归一化长度低于匹配器最小长度（MinLength）的轨迹永远匹配不到——存了也是死模板，直接拦
            if (StrokeMatcher.PathLength(xs, ys, 1, 1) < StrokeMatcher.MinLength)
            {
                _status.Text = "这笔画得太短，识别不到。请画大一点、轨迹长一些。";
                return false;
            }

            var t = new StrokeTemplate
            {
                Id = _editId ?? ("user." + DateTime.Now.Ticks.ToString("x")),
                Name = name,
                Closed = LooksClosed(xs, ys),
                Xs = xs,
                Ys = ys
            };

            // 与内置 + 已有自录模板撞形状提醒（不阻止保存）
            var existing = _existing != null ? _existing() : null;
            var allTemplates = new List<StrokeTemplate>(StrokeMatcher.BuiltIn());
            if (existing != null) allTemplates.AddRange(existing);

            StrokeTemplate best = null; double bestScore = 0;
            double[] pts = StrokeMatcher.Normalize(new List<double>(xs), new List<double>(ys), 1, 1);
            foreach (var e in allTemplates)
            {
                if (e == null || e.Id == t.Id) continue;
                double sc = StrokeMatcher.Score(e, pts);
                if (sc > bestScore) { bestScore = sc; best = e; }
            }
            if (best != null && bestScore >= 85)
            {
                var r = MessageBox.Show(this,
                    "画的手势和已有手势「" + best.Name + "」非常相似（" + bestScore.ToString("0") + "%）。\n"
                    + "识别时两个手势可能分不清。仍要保存吗？",
                    "形状相似提醒", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (r != MessageBoxResult.Yes) return false;
            }

            // 名字查重（仅与已有自录模板比，不与编辑对象自身比）
            if (existing != null)
            {
                int k = 2;
                string baseName = name;
                bool clash;
                do
                {
                    clash = false;
                    foreach (var e in existing)
                        if (e != null && e.Id != t.Id && e.Name == name) { clash = true; break; }
                    if (clash) name = baseName + " (" + (k++) + ")";
                } while (clash);
                t.Name = name;
            }

            Saved = t;
            return true;
        }

        /// <summary>起终点离得足够近就算闭合形状（画圈这类），匹配时允许循环移位。</summary>
        internal static bool LooksClosed(IList<double> xs, IList<double> ys)
        {
            int n = xs == null ? 0 : xs.Count;
            if (n < 3 || ys == null || ys.Count != n) return false;
            double minx = double.MaxValue, maxx = double.MinValue;
            double miny = double.MaxValue, maxy = double.MinValue;
            for (int i = 0; i < n; i++)
            {
                if (xs[i] < minx) minx = xs[i];
                if (xs[i] > maxx) maxx = xs[i];
                if (ys[i] < miny) miny = ys[i];
                if (ys[i] > maxy) maxy = ys[i];
            }
            double diag = Math.Sqrt((maxx - minx) * (maxx - minx) + (maxy - miny) * (maxy - miny));
            if (diag < 1e-6) return false;
            double gap = Math.Sqrt((xs[0] - xs[n - 1]) * (xs[0] - xs[n - 1])
                                 + (ys[0] - ys[n - 1]) * (ys[0] - ys[n - 1]));
            return gap < diag * 0.2;
        }

        /// <summary>多点质心（设备坐标）。给自检复用。</summary>
        internal static void Centroid(List<Contact> contacts, out double cx, out double cy)
        {
            double sx = 0, sy = 0;
            int n = contacts == null ? 0 : contacts.Count;
            for (int i = 0; i < n; i++) { sx += contacts[i].X; sy += contacts[i].Y; }
            cx = n > 0 ? sx / n : 0;
            cy = n > 0 ? sy / n : 0;
        }
    }
}
