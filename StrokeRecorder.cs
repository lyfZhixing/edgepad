using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;

namespace EdgePad
{
    /// <summary>
    /// 自录手势画板（参考 GestureSign 的录入体验）：
    /// 主窗口把触摸板 125Hz 的原始触点直接喂进来（<see cref="Feed"/>），
    /// 在按触控板比例的画布上实时描轨迹；抬手即一笔结束，可重画，保存后进入模板列表。
    /// <para>
    /// 不走 GestureSign 的 WM_TOUCH 全屏透明层——EdgePad 本来就直读触摸板 HID，
    /// 录制用的数据通路和运行时识别完全一致，画出来的轨迹就是将来被匹配的轨迹。
    /// </para>
    /// <para>
    /// 录制期间主窗口暂停手势引擎（避免画到一半触发锁屏之类的动作），
    /// 并吞掉点按合成的鼠标点击（避免手指一抬把「保存」按下去）。
    /// </para>
    /// </summary>
    public sealed class StrokeRecorder : Window
    {
        /// <summary>抽稀阈值：比这更近的点不记（相对触控板长边）。</summary>
        private const double ThinRatio = 0.012;
        /// <summary>少于这个点数视为没画东西。</summary>
        private const int MinPoints = 8;

        private readonly Canvas _pad = new Canvas();
        private readonly TextBlock _status = new TextBlock();
        private readonly TextBox _name = new TextBox();
        private readonly Button _save = new Button { Content = "保存", IsEnabled = false };
        private readonly Button _redraw = new Button { Content = "重画" };
        private readonly Button _cancel = new Button { Content = "取消" };

        private readonly List<double> _xs = new List<double>();
        private readonly List<double> _ys = new List<double>();
        private Polyline _live;
        private bool _drawing;
        private int _maxX = 1800, _maxY = 1275;
        private double _padW = 420, _padH = 300;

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
            Width = 620;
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
                Text = "在触摸板上画一笔（单指或几指并拢都行），抬手结束。画错点「重画」再来。\n"
                     + "注意：录入的是形状，与起笔位置、大小无关。",
                Foreground = new SolidColorBrush(Color.FromRgb(0x72, 0x77, 0x8F)),
                FontSize = 11.5, LineHeight = 17, TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10)
            };
            root.Children.Add(tip);

            // 触控板画布：按真实比例
            var padHost = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x0C, 0x0D, 0x13)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x23, 0x26, 0x38)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14),
                HorizontalAlignment = HorizontalAlignment.Center
            };
            _pad.ClipToBounds = true;
            _pad.Height = _padH;
            padHost.Child = _pad;
            root.Children.Add(padHost);

            _status.Text = "在触摸板上画一笔…";
            _status.Foreground = new SolidColorBrush(Color.FromRgb(0x72, 0x77, 0x8F));
            _status.FontSize = 11.5;
            _status.Margin = new Thickness(0, 8, 0, 0);
            _status.HorizontalAlignment = HorizontalAlignment.Center;
            root.Children.Add(_status);

            var nameRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
            nameRow.Children.Add(new TextBlock { Text = "名字", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), FontSize = 12.5 });
            _name.Width = 220;
            _name.Height = 30;
            _name.Text = edit != null ? edit.Name : SuggestName(existing != null ? existing() : null);
            nameRow.Children.Add(_name);
            root.Children.Add(nameRow);

            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
            StyleBtn(_save, true); StyleBtn(_redraw, false); StyleBtn(_cancel, false);
            btnRow.Children.Add(_save);
            btnRow.Children.Add(_redraw);
            btnRow.Children.Add(_cancel);
            root.Children.Add(btnRow);

            _save.Click += (s, e) => { if (TrySave()) DialogResult = true; };
            _redraw.Click += (s, e) => ClearStroke();
            _cancel.Click += (s, e) => DialogResult = false;

            Closed += (s, e) => ClickSuppressor.Disarm();
        }

        private void StyleBtn(Button b, bool accent)
        {
            b.Height = 30;
            b.MinWidth = 86;
            b.Margin = new Thickness(4, 0, 4, 0);
            if (accent) b.Background = new SolidColorBrush(Color.FromRgb(0x2E, 0x2A, 0x55));
        }

        private static string SuggestName(List<StrokeTemplate> existing)
        {
            int i = 1;
            string name = "手势 1";
            while (existing != null)
            {
                bool clash = false;
                foreach (var t in existing) if (t.Name == name) { clash = true; break; }
                if (!clash) return name;
                i++;
                name = "手势 " + i;
            }
            return name;
        }

        /// <summary>主窗口每帧调一次（触摸板报文线程）。contacts 空 = 手已抬。</summary>
        public void Feed(List<Contact> contacts, int maxX, int maxY)
        {
            if (maxX > 0) { _maxX = maxX; _maxY = Math.Max(1, maxY); }
            int n = contacts == null ? 0 : contacts.Count;

            if (n == 0)
            {
                if (_drawing) EndStroke();
                return;
            }

            // 手指压着板子期间吞掉点按合成的点击，防止抬手那一瞬间把按钮按下去
            ClickSuppressor.Arm(400);

            double cx, cy;
            Centroid(contacts, out cx, out cy);
            if (!_drawing) StartStroke();
            if (_xs.Count > 0)
            {
                double dx = cx - _xs[_xs.Count - 1];
                double dy = cy - _ys[_ys.Count - 1];
                if (Math.Sqrt(dx * dx + dy * dy) < Thin() ) return;
            }
            _xs.Add(cx);
            _ys.Add(cy);
            DrawLive();
        }

        private double Thin() { return ThinRatio * Math.Max(_maxX, _maxY); }

        private void StartStroke()
        {
            _drawing = true;
            _xs.Clear();
            _ys.Clear();
            _save.IsEnabled = false;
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
            LayoutPad();
        }

        private void EndStroke()
        {
            _drawing = false;
            _save.IsEnabled = _xs.Count >= MinPoints;
            _status.Text = _xs.Count >= MinPoints
                ? "已记录 " + _xs.Count + " 个点。满意就填名字保存，不满意点「重画」。"
                : "轨迹太短，画大一点，或点「重画」。";
        }

        private void ClearStroke()
        {
            _drawing = false;
            _xs.Clear();
            _ys.Clear();
            _pad.Children.Clear();
            _live = null;
            _save.IsEnabled = false;
            _status.Text = "在触摸板上画一笔…";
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
            if (name.Length == 0) { _status.Text = "先给手势起个名字。"; return false; }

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

            // 与已有模板撞形状提醒（不阻止保存）
            var existing = _existing != null ? _existing() : null;
            if (existing != null)
            {
                StrokeTemplate best = null; double bestScore = 0;
                double[] pts = StrokeMatcher.Normalize(new List<double>(xs), new List<double>(ys), 1, 1);
                foreach (var e in existing)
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

                // 名字查重（不与编辑对象自身比）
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
