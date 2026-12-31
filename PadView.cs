using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace EdgePad
{
    public sealed class PadView : FrameworkElement
    {
        // 四条边缘带宽度（占整板的比例）
        public double BandL = 0.10, BandR = 0.10, BandT = 0.10, BandB = 0.10;

        // 视频模式预览与边缘宽度
        public bool VideoPreview;
        public double VideoBand = 0.15;
        public bool VideoImmersive;

        // 数字小键盘预览
        public bool NumpadPreview;
        public double NumpadMargin = 0.09;
        public bool NumpadRightAlign;

        // 常驻防误触区（统一列表，归一化矩形）
        public bool PalmOn = true;
        public List<PalmZoneRect> ExtraPalmZones;

        public double PadAspect = 1800.0 / 1275.0;
        public bool ShowTrails = true;

        public event Action BandsChanged;
        public event Action VideoBandChanged;

        private sealed class TrailPoint { public Point P; public long T; }
        private readonly Dictionary<int, List<TrailPoint>> _trail = new Dictionary<int, List<TrailPoint>>();
        private List<Contact> _contacts = new List<Contact>();
        private int _maxX = 1800, _maxY = 1275;
        private Rect _pad;
        private int _drag = -1;
        private int _hover = -1;
        private double _moveGrabOffX, _moveGrabOffY, _moveZoneW, _moveZoneH;

        private static readonly Brush PadStroke = NewBrush(0xFF, 0x2F, 0x33, 0x4A);
        private static readonly Brush GridBrush = NewBrush(0x13, 0xFF, 0xFF, 0xFF);
        private static readonly Brush BandFill = NewBrush(0x1E, 0x8B, 0x6E, 0xFF);
        private static readonly Brush BandEdge = NewBrush(0xCC, 0x8B, 0x6E, 0xFF);
        private static readonly Brush BandEdgeHot = NewBrush(0xFF, 0xC4, 0xB5, 0xFD);
        private static readonly Brush DotHalo = NewBrush(0x38, 0x34, 0xD3, 0x99);
        private static readonly Brush DotBrush = NewBrush(0xFF, 0x34, 0xD3, 0x99);
        private static readonly Brush DotCore = NewBrush(0xFF, 0xD1, 0xFA, 0xE5);
        private static readonly Brush LabelBrush = NewBrush(0x90, 0xA3, 0xA8, 0xBD);
        private static readonly Brush CornerFill = NewBrush(0x14, 0x38, 0xBD, 0xF8);
        private static readonly Brush CornerEdge = NewBrush(0x95, 0x38, 0xBD, 0xF8);
        private static readonly Brush PalmFill = NewBrush(0x1E, 0xF5, 0x9E, 0x0B);
        private static readonly Brush PalmEdge = NewBrush(0xBB, 0xF5, 0x9E, 0x0B);
        private static readonly Brush PalmEdgeHot = NewBrush(0xFF, 0xFC, 0xD3, 0x4D);
        private static readonly Brush PalmLabel = NewBrush(0xD8, 0xFB, 0xBF, 0x24);
        private static readonly Brush BadgeBg = NewBrush(0xEE, 0x1A, 0x1D, 0x2C);
        private static readonly Brush BadgeBorder = NewBrush(0xCC, 0x8B, 0x6E, 0xFF);
        private static readonly Brush BadgeText = NewBrush(0xFF, 0xEF, 0xF1, 0xF7);
        private static readonly Brush VideoFocalFill = NewBrush(0x30, 0x38, 0xBD, 0xF8);
        private static readonly Brush VideoText = NewBrush(0xE8, 0xE2, 0xE8, 0xF0);
        private static readonly Brush VideoSubText = NewBrush(0xA8, 0x94, 0xA3, 0xB8);
        private static readonly Brush VideoAccentText = NewBrush(0xFF, 0x7D, 0xD3, 0xFC);

        private static readonly LinearGradientBrush PadFill = CreatePadFill();

        // 轨迹渐变笔按档位缓存：原来每段轨迹每帧 new SolidColorBrush + Pen（活动时 30fps × 几十段），
        // 白烧 GC 也拖慢界面线程。
        private static readonly Pen[] TrailPens = CreateTrailPens();

        private static Pen[] CreateTrailPens()
        {
            const int n = 32;
            var arr = new Pen[n];
            for (int i = 0; i < n; i++)
            {
                double t = (double)i / (n - 1);
                byte a = (byte)(20 + t * 170);
                var br = new SolidColorBrush(Color.FromArgb(a, 0x34, 0xD3, 0x99));
                br.Freeze();
                var pen = new Pen(br, 1.4 + t * 1.4) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                pen.Freeze();
                arr[i] = pen;
            }
            return arr;
        }

        // 文本布局缓存：顶/底边缘、触点等固定标签每帧都会重建 FormattedText（每次都要做字形排版）。
        private struct TextKey : IEquatable<TextKey>
        {
            public string Text;
            public double Size;
            public Brush Brush;
            public double Dpi;

            public bool Equals(TextKey o)
            {
                return Size == o.Size && Dpi == o.Dpi && ReferenceEquals(Brush, o.Brush)
                    && string.Equals(Text, o.Text, StringComparison.Ordinal);
            }

            public override bool Equals(object obj) { return obj is TextKey && Equals((TextKey)obj); }

            public override int GetHashCode()
            {
                unchecked
                {
                    int h = Text != null ? Text.GetHashCode() : 0;
                    h = h * 397 ^ Size.GetHashCode();
                    h = h * 397 ^ (Brush != null ? Brush.GetHashCode() : 0);
                    h = h * 397 ^ Dpi.GetHashCode();
                    return h;
                }
            }
        }

        private static readonly Typeface UiTypeface = new Typeface("Segoe UI");
        private static readonly Dictionary<TextKey, FormattedText> TextCache = new Dictionary<TextKey, FormattedText>();

        private FormattedText GetText(string text, double size, Brush brush)
        {
            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var key = new TextKey { Text = text ?? "", Size = size, Brush = brush, Dpi = dpi };
            FormattedText ft;
            if (TextCache.TryGetValue(key, out ft)) return ft;
            if (TextCache.Count > 256) TextCache.Clear();
            ft = new FormattedText(key.Text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                UiTypeface, size, brush, dpi);
            TextCache[key] = ft;
            return ft;
        }

        private static LinearGradientBrush CreatePadFill()
        {
            var g = new LinearGradientBrush(
                Color.FromRgb(0x16, 0x18, 0x23),
                Color.FromRgb(0x10, 0x12, 0x1A),
                new Point(0, 0), new Point(1, 1));
            g.Freeze();
            return g;
        }

        private static Brush NewBrush(byte a, byte r, byte g, byte b)
        {
            var br = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            br.Freeze();
            return br;
        }

        public PadView() { ClipToBounds = true; }

        protected override HitTestResult HitTestCore(PointHitTestParameters p)
        {
            return new PointHitTestResult(this, p.HitPoint);
        }

        public void SetContacts(List<Contact> contacts, int maxX, int maxY)
        {
            _contacts = contacts ?? new List<Contact>();
            _maxX = Math.Max(1, maxX);
            _maxY = Math.Max(1, maxY);

            if (ShowTrails && _pad.Width > 1)
            {
                long now = Environment.TickCount64;
                foreach (var c in _contacts)
                {
                    List<TrailPoint> list;
                    if (!_trail.TryGetValue(c.Id, out list)) { list = new List<TrailPoint>(40); _trail[c.Id] = list; }
                    if (list.Count > 0 && now - list[list.Count - 1].T > 220) list.Clear();
                    list.Add(new TrailPoint
                    {
                        P = new Point(
                            _pad.X + Math.Min(1.0, Math.Max(0.0, c.X / _maxX)) * _pad.Width,
                            _pad.Y + Math.Min(1.0, Math.Max(0.0, c.Y / _maxY)) * _pad.Height),
                        T = now
                    });
                    while (list.Count > 40) list.RemoveAt(0);
                }

                var stale = new List<int>();
                foreach (var kv in _trail)
                {
                    var lp = kv.Value;
                    while (lp.Count > 0 && now - lp[0].T > 700) lp.RemoveAt(0);
                    if (lp.Count == 0) stale.Add(kv.Key);
                }
                foreach (var k in stale) _trail.Remove(k);
            }
        }

        public void ClearTrails() { _trail.Clear(); InvalidateVisual(); }

        /// <summary>还有没有轨迹点要画（没有就不必按帧重绘了）。</summary>
        public bool HasTrail { get { return _trail.Count > 0; } }

        /// <summary>按时间淘汰旧轨迹点：没有新报文时也要能让轨迹消失，否则界面会一直重绘。</summary>
        public void PruneTrails(long now)
        {
            var stale = new List<int>();
            foreach (var kv in _trail)
            {
                var lp = kv.Value;
                while (lp.Count > 0 && now - lp[0].T > 700) lp.RemoveAt(0);
                if (lp.Count == 0) stale.Add(kv.Key);
            }
            foreach (var k in stale) _trail.Remove(k);
        }

        protected override void OnRender(DrawingContext dc)
        {
            UiPing.Enter("点阵图重绘");
            try { Render(dc); }
            finally { UiPing.Exit(); }
        }

        private void Render(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w < 60 || h < 40) return;

            double padMargin = 8;
            double pw = w - padMargin * 2, ph = pw / PadAspect;
            if (ph > h - padMargin * 2) { ph = h - padMargin * 2; pw = ph * PadAspect; }
            _pad = new Rect((w - pw) / 2, (h - ph) / 2, pw, ph);

            // 裁剪到圆角触控板内部，让边缘带、网格与四角贴合圆角不溢出
            var clip = new RectangleGeometry(_pad, 13, 13);
            dc.DrawRoundedRectangle(PadFill, null, _pad, 13, 13);

            dc.PushClip(clip);

            var gridPen = new Pen(GridBrush, 1);
            for (int i = 1; i < 10; i++)
            {
                double x = _pad.X + _pad.Width * i / 10.0;
                double y = _pad.Y + _pad.Height * i / 10.0;
                dc.DrawLine(gridPen, new Point(x, _pad.Y), new Point(x, _pad.Bottom));
                dc.DrawLine(gridPen, new Point(_pad.X, y), new Point(_pad.Right, y));
            }

            if (NumpadPreview)
            {
                DrawNumpadPreview(dc);
            }
            else
            {
            // 四条边缘带（整板）
            double curL = VideoPreview ? ClampVideoBand(VideoBand) : BandL;
            double curR = VideoPreview ? ClampVideoBand(VideoBand) : BandR;
            double curT = VideoPreview ? ClampVideoBand(VideoBand) : BandT;
            double curB = VideoPreview ? ClampVideoBand(VideoBand) : BandB;

            double bl = _pad.Width * curL, br = _pad.Width * curR;
            double bt = _pad.Height * curT, bb = _pad.Height * curB;

            dc.DrawRectangle(BandFill, null, new Rect(_pad.Left, _pad.Top, bl, _pad.Height));
            dc.DrawRectangle(BandFill, null, new Rect(_pad.Right - br, _pad.Top, br, _pad.Height));
            dc.DrawRectangle(BandFill, null, new Rect(_pad.Left, _pad.Top, _pad.Width, bt));
            dc.DrawRectangle(VideoPreview ? VideoFocalFill : BandFill, null, new Rect(_pad.Left, _pad.Bottom - bb, _pad.Width, bb));

            int hot = _drag >= 0 ? _drag : _hover;

            DrawBandLine(dc, new Point(_pad.Left + bl, _pad.Top), new Point(_pad.Left + bl, _pad.Bottom), hot == 0);
            DrawBandLine(dc, new Point(_pad.Right - br, _pad.Top), new Point(_pad.Right - br, _pad.Bottom), hot == 2);
            DrawBandLine(dc, new Point(_pad.Left, _pad.Top + bt), new Point(_pad.Right, _pad.Top + bt), hot == 1);
            DrawBandLine(dc, new Point(_pad.Left, _pad.Bottom - bb), new Point(_pad.Right, _pad.Bottom - bb), hot == 3);

            // 四个角落：独立触发区（双击 / 三击）
            if (bl > 0 && bt > 0 && br > 0 && bb > 0)
            {
                var cornerPen = new Pen(CornerEdge, 1.15) { DashStyle = new DashStyle(new double[] { 4, 3.5 }, 0) };
                dc.DrawRectangle(CornerFill, cornerPen, new Rect(_pad.Left, _pad.Top, bl, bt));
                dc.DrawRectangle(CornerFill, cornerPen, new Rect(_pad.Right - br, _pad.Top, br, bt));
                dc.DrawRectangle(CornerFill, cornerPen, new Rect(_pad.Left, _pad.Bottom - bb, bl, bb));
                dc.DrawRectangle(CornerFill, cornerPen, new Rect(_pad.Right - br, _pad.Bottom - bb, br, bb));
            }

            // 边缘区简洁标注（大窗时显示，悬浮小窗面积小自动省略）
            if (_pad.Width >= 320 && _pad.Height >= 200)
            {
                if (VideoPreview)
                {
                    DrawCenteredLabel(dc, "全屏", new Point(_pad.Left + bl * 0.5, _pad.Top + bt * 0.5), 10.5, VideoAccentText);
                    DrawCenteredLabel(dc, "退出", new Point(_pad.Right - br * 0.5, _pad.Top + bt * 0.5), 10.5, VideoAccentText);
                    DrawCenteredLabel(dc, "上一集", new Point(_pad.Left + bl * 0.5, _pad.Bottom - bb * 0.5), 10.5, VideoAccentText);
                    DrawCenteredLabel(dc, "下一集", new Point(_pad.Right - br * 0.5, _pad.Bottom - bb * 0.5), 10.5, VideoAccentText);

                    DrawCenteredLabel(dc, "顶边缘 · 倍速 / 双击 1×", new Point(_pad.X + _pad.Width * 0.5, _pad.Top + bt * 0.5), 11, VideoText);
                    DrawCenteredLabel(dc, "底边缘 · 进度精调 / 双击暂停", new Point(_pad.X + _pad.Width * 0.5, _pad.Bottom - bb * 0.5), 11, VideoAccentText);
                    if (bl >= 36) DrawCenteredLabel(dc, "亮度", new Point(_pad.Left + bl * 0.5, _pad.Y + _pad.Height * 0.5), 11, VideoText);
                    if (br >= 36) DrawCenteredLabel(dc, "音量", new Point(_pad.Right - br * 0.5, _pad.Y + _pad.Height * 0.5), 11, VideoText);

                    double cx = _pad.X + _pad.Width * 0.5;
                    double cy = _pad.Y + _pad.Height * 0.5;
                    DrawCenteredLabel(dc, VideoImmersive ? "全板沉浸锁（屏蔽光标）" : "中央核心区（PAD）", new Point(cx, cy - 10), 12.5, VideoText);
                    DrawCenteredLabel(dc, VideoImmersive ? "左竖亮度 · 右竖音量 · 横滑进度 · 双击暂停" : "保留光标 · 双指长按 2× · 三指切集", new Point(cx, cy + 10), 10.5, VideoSubText);
                }
                else
                {
                    DrawCenteredLabel(dc, "顶边缘", new Point(_pad.X + _pad.Width * 0.5, _pad.Top + bt * 0.5), 10.5, LabelBrush);
                    DrawCenteredLabel(dc, "底边缘", new Point(_pad.X + _pad.Width * 0.5, _pad.Bottom - bb * 0.5), 10.5, LabelBrush);
                    if (bl >= 28) DrawCenteredLabel(dc, "左", new Point(_pad.Left + bl * 0.5, _pad.Y + _pad.Height * 0.5), 10.5, LabelBrush);
                    if (br >= 28) DrawCenteredLabel(dc, "右", new Point(_pad.Right - br * 0.5, _pad.Y + _pad.Height * 0.45), 10.5, LabelBrush);
                }
            }
            else if (VideoPreview && _pad.Width >= 140 && _pad.Height >= 90)
            {
                // 悬浮小窗模式：精简展示视频模式标识
                double cx = _pad.X + _pad.Width * 0.5;
                double cy = _pad.Y + _pad.Height * 0.5;
                DrawCenteredLabel(dc, VideoImmersive ? "视频 · 沉浸" : "视频模式", new Point(cx, cy), 10.5, VideoAccentText);
                DrawCenteredLabel(dc, "进度 / 暂停", new Point(cx, _pad.Bottom - bb * 0.5), 9.5, VideoAccentText);
            }

            // 常驻防误触区（视频模式预览时自动放行右边缘/BR，不叠加遮挡）
            if (PalmOn && !VideoPreview && ExtraPalmZones != null)
            {
                for (int i = 0; i < ExtraPalmZones.Count; i++)
                {
                    var ez = ExtraPalmZones[i];
                    if (ez == null || !ez.Enabled) continue;
                    var r = new Rect(
                        _pad.X + _pad.Width * ez.X0,
                        _pad.Y + _pad.Height * ez.Y0,
                        Math.Max(1, _pad.Width * (ez.X1 - ez.X0)),
                        Math.Max(1, _pad.Height * (ez.Y1 - ez.Y0)));
                    int baseId = 100 + i * 5;
                    bool ezHot = hot >= baseId && hot < baseId + 5;
                    var ezPen = new Pen(ezHot ? PalmEdgeHot : PalmEdge, ezHot ? 2.0 : 1.35)
                    {
                        DashStyle = new DashStyle(new double[] { 4, 3 }, 0)
                    };
                    dc.DrawRectangle(PalmFill, ezPen, r);
                    if (r.Width >= 44 && r.Height >= 20)
                        DrawLabel(dc, string.IsNullOrWhiteSpace(ez.Name) ? "防误触" : ez.Name, new Point(r.X + 6, r.Y + 4), 10.0, PalmLabel);
                }
            }
            }

            // 渐变淡出轨迹
            if (ShowTrails)
            {
                foreach (var kv in _trail)
                {
                    var pts = kv.Value;
                    int cnt = pts.Count;
                    for (int i = 1; i < cnt; i++)
                    {
                        double t = (double)i / cnt;
                        int slot = (int)(t * (TrailPens.Length - 1) + 0.5);
                        if (slot < 0) slot = 0;
                        else if (slot >= TrailPens.Length) slot = TrailPens.Length - 1;
                        dc.DrawLine(TrailPens[slot], pts[i - 1].P, pts[i].P);
                    }
                }
            }

            // 触点（外圈柔光 + 翡翠绿实心 + 亮芯）
            foreach (var c in _contacts)
            {
                double x = _pad.X + Math.Min(1.0, Math.Max(0.0, c.X / _maxX)) * _pad.Width;
                double y = _pad.Y + Math.Min(1.0, Math.Max(0.0, c.Y / _maxY)) * _pad.Height;
                var pt = new Point(x, y);
                dc.DrawEllipse(DotHalo, null, pt, 13, 13);
                dc.DrawEllipse(DotBrush, null, pt, 6.5, 6.5);
                dc.DrawEllipse(DotCore, null, pt, 2.2, 2.2);
            }

            // 悬停或拖动边界线时，弹出宽度百分比小气泡
            int hotBadge = _drag >= 0 ? _drag : _hover;
            if (!NumpadPreview && hotBadge >= 0 && hotBadge <= 3)
            {
                double curL = VideoPreview ? ClampVideoBand(VideoBand) : BandL;
                double curR = VideoPreview ? ClampVideoBand(VideoBand) : BandR;
                double curT = VideoPreview ? ClampVideoBand(VideoBand) : BandT;
                double curB = VideoPreview ? ClampVideoBand(VideoBand) : BandB;
                double bl = _pad.Width * curL, br = _pad.Width * curR;
                double bt = _pad.Height * curT, bb = _pad.Height * curB;
                double val = VideoPreview ? ClampVideoBand(VideoBand)
                           : (hotBadge == 0 ? BandL : hotBadge == 1 ? BandT : hotBadge == 2 ? BandR : BandB);
                Point anchor = hotBadge == 0 ? new Point(_pad.Left + bl + 26, _pad.Y + _pad.Height * 0.5)
                             : hotBadge == 2 ? new Point(_pad.Right - br - 26, _pad.Y + _pad.Height * 0.5)
                             : hotBadge == 1 ? new Point(_pad.X + _pad.Width * 0.5, _pad.Top + bt + 18)
                             : new Point(_pad.X + _pad.Width * 0.5, _pad.Bottom - bb - 18);
                DrawBadge(dc, Pct(val), anchor);
            }

            dc.Pop();

            // 外框描边在最顶层，干净利落
            dc.DrawRoundedRectangle(null, new Pen(PadStroke, 1.2), _pad, 13, 13);
        }

        private void DrawNumpadPreview(DrawingContext dc)
        {
            var tmp = new Settings { NumpadMargin = NumpadMargin, NumpadRightAlign = NumpadRightAlign };
            double x0, y0, x1, y1;
            NumpadMode.GetActiveRect(tmp, out x0, out y0, out x1, out y1);

            double ax = _pad.X + x0 * _pad.Width;
            double ay = _pad.Y + y0 * _pad.Height;
            double aw = (x1 - x0) * _pad.Width;
            double ah = (y1 - y0) * _pad.Height;

            var zonePen = new Pen(CornerEdge, 1.1) { DashStyle = new DashStyle(new double[] { 4, 3 }, 0) };
            dc.DrawRoundedRectangle(null, zonePen, new Rect(ax - 3, ay - 3, aw + 6, ah + 6), 8, 8);

            if (_pad.Width >= 260 && ay - _pad.Top >= 18)
                DrawCenteredLabel(dc, "外圈留白防误触 · 5×4 数字小键盘（抬指上屏 / 滑出取消）",
                                  new Point(_pad.X + _pad.Width * 0.5, _pad.Top + (ay - _pad.Top) * 0.5), 10, VideoSubText);

            double cellW = aw / NumpadMode.Columns;
            double cellH = ah / NumpadMode.Rows;
            double gap = Math.Max(3, Math.Min(6, _pad.Width * 0.01));

            var keyBg = NewBrush(0xCC, 0x1A, 0x1D, 0x2B);
            var opBg = NewBrush(0xCC, 0x16, 0x18, 0x25);
            var keyPen = new Pen(NewBrush(0xFF, 0x2E, 0x33, 0x4B), 1.0);
            var anchorPen = new Pen(CornerEdge, 1.4);

            for (int i = 0; i < NumpadMode.Keys.Length; i++)
            {
                var k = NumpadMode.Keys[i];
                var r = new Rect(ax + k.Col * cellW + gap * 0.5,
                                 ay + k.Row * cellH + gap * 0.5,
                                 Math.Max(6, k.ColSpan * cellW - gap),
                                 Math.Max(6, k.RowSpan * cellH - gap));
                dc.DrawRoundedRectangle(k.IsAnchor ? VideoFocalFill : (k.IsOperator ? opBg : keyBg),
                                        k.IsAnchor ? anchorPen : keyPen, r, 7, 7);

                if (_pad.Width >= 180)
                {
                    double fontSize = _pad.Width >= 320 ? (k.Label.Length > 2 ? 11.5 : 14) : 10;
                    double cy = r.Y + r.Height * 0.5 - (!string.IsNullOrEmpty(k.SubLabel) && _pad.Width >= 320 ? 6 : 0);
                    DrawCenteredLabel(dc, k.Label, new Point(r.X + r.Width * 0.5, cy), fontSize,
                                      k.IsAnchor ? VideoAccentText : (k.IsOperator ? BandEdgeHot : VideoText));
                    if (!string.IsNullOrEmpty(k.SubLabel) && _pad.Width >= 320)
                        DrawCenteredLabel(dc, k.SubLabel, new Point(r.X + r.Width * 0.5, r.Y + r.Height * 0.5 + 9), 9.5, VideoSubText);
                }
            }
        }

        private static void DrawBandLine(DrawingContext dc, Point a, Point b, bool hot)
        {
            var pen = new Pen(hot ? BandEdgeHot : BandEdge, hot ? 2.2 : 1.35);
            dc.DrawLine(pen, a, b);
        }

        private void DrawBadge(DrawingContext dc, string text, Point center)
        {
            var ft = GetText(text, 11, BadgeText);
            double bw = ft.Width + 14;
            double bh = ft.Height + 6;
            var rect = new Rect(center.X - bw / 2, center.Y - bh / 2, bw, bh);
            dc.DrawRoundedRectangle(BadgeBg, new Pen(BadgeBorder, 1), rect, 6, 6);
            dc.DrawText(ft, new Point(rect.X + 7, rect.Y + 3));
        }

        private void DrawLabel(DrawingContext dc, string text, Point p, double size = 11, Brush brush = null)
        {
            var ft = GetText(text, size, brush ?? LabelBrush);
            dc.DrawText(ft, p);
        }

        private void DrawCenteredLabel(DrawingContext dc, string text, Point center, double size, Brush brush)
        {
            var ft = GetText(text, size, brush);
            dc.DrawText(ft, new Point(center.X - ft.Width / 2, center.Y - ft.Height / 2));
        }

        private static string Pct(double v) { return (v * 100).ToString("0", CultureInfo.InvariantCulture) + "%"; }

        // 0=左带 1=上带 2=右带 3=下带 4=防误触区上横线 5=防误触区左竖线
        private int HitLine(Point p)
        {
            if (_pad.Width < 1) return -1;
            double tol = 9;

            double curL = VideoPreview ? ClampVideoBand(VideoBand) : BandL;
            double curR = VideoPreview ? ClampVideoBand(VideoBand) : BandR;
            double curT = VideoPreview ? ClampVideoBand(VideoBand) : BandT;
            double curB = VideoPreview ? ClampVideoBand(VideoBand) : BandB;

            double lx = _pad.X + _pad.Width * curL;
            double rx = _pad.Right - _pad.Width * curR;
            double ty = _pad.Y + _pad.Height * curT;
            double by = _pad.Bottom - _pad.Height * curB;

            if (!VideoPreview && PalmOn && ExtraPalmZones != null)
            {
                for (int i = ExtraPalmZones.Count - 1; i >= 0; i--)
                {
                    var ez = ExtraPalmZones[i];
                    if (ez == null || !ez.Enabled) continue;
                    double x0 = _pad.X + _pad.Width * ez.X0;
                    double y0 = _pad.Y + _pad.Height * ez.Y0;
                    double x1 = _pad.X + _pad.Width * ez.X1;
                    double y1 = _pad.Y + _pad.Height * ez.Y1;
                    int baseId = 100 + i * 5;
                    // 四条边随时可调（贴边时也能直接往内拖回）
                    if (Math.Abs(p.X - x0) <= tol && p.Y >= y0 - tol && p.Y <= y1 + tol) return baseId + 0;
                    if (Math.Abs(p.X - x1) <= tol && p.Y >= y0 - tol && p.Y <= y1 + tol) return baseId + 2;
                    if (Math.Abs(p.Y - y0) <= tol && p.X >= x0 - tol && p.X <= x1 + tol) return baseId + 1;
                    if (Math.Abs(p.Y - y1) <= tol && p.X >= x0 - tol && p.X <= x1 + tol) return baseId + 3;
                }
            }

            if (Math.Abs(p.X - lx) <= tol && p.Y >= _pad.Top && p.Y <= _pad.Bottom) return 0;
            if (Math.Abs(p.X - rx) <= tol && p.Y >= _pad.Top && p.Y <= _pad.Bottom) return 2;
            if (Math.Abs(p.Y - ty) <= tol && p.X >= _pad.Left && p.X <= _pad.Right) return 1;
            if (Math.Abs(p.Y - by) <= tol && p.X >= _pad.Left && p.X <= _pad.Right) return 3;

            // 命中自定义防误触区内部：支持整体拖动位置
            if (!VideoPreview && PalmOn && ExtraPalmZones != null)
            {
                for (int i = ExtraPalmZones.Count - 1; i >= 0; i--)
                {
                    var ez = ExtraPalmZones[i];
                    if (ez == null || !ez.Enabled) continue;
                    double x0 = _pad.X + _pad.Width * ez.X0;
                    double y0 = _pad.Y + _pad.Height * ez.Y0;
                    double x1 = _pad.X + _pad.Width * ez.X1;
                    double y1 = _pad.Y + _pad.Height * ez.Y1;
                    if (p.X >= x0 && p.X <= x1 && p.Y >= y0 && p.Y <= y1)
                        return 100 + i * 5 + 4;
                }
            }
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            var p = e.GetPosition(this);
            if (_drag >= 0)
            {
                if (_pad.Width < 1) return;

                if (VideoPreview && _drag >= 0 && _drag <= 3)
                {
                    double raw = _drag == 0 ? (p.X - _pad.X) / Math.Max(1, _pad.Width)
                               : _drag == 2 ? (_pad.Right - p.X) / Math.Max(1, _pad.Width)
                               : _drag == 1 ? (p.Y - _pad.Y) / Math.Max(1, _pad.Height)
                               : (_pad.Bottom - p.Y) / Math.Max(1, _pad.Height);
                    VideoBand = ClampVideoBand(raw);
                    InvalidateVisual();
                    if (VideoBandChanged != null) VideoBandChanged();
                    return;
                }

                if (_drag >= 100 && ExtraPalmZones != null)
                {
                    int idx = (_drag - 100) / 5;
                    int part = (_drag - 100) % 5;
                    if (idx >= 0 && idx < ExtraPalmZones.Count && ExtraPalmZones[idx] != null)
                    {
                        var ez = ExtraPalmZones[idx];
                        double nx = Math.Min(1.0, Math.Max(0.0, (p.X - _pad.X) / Math.Max(1, _pad.Width)));
                        double ny = Math.Min(1.0, Math.Max(0.0, (p.Y - _pad.Y) / Math.Max(1, _pad.Height)));
                        switch (part)
                        {
                            case 0: ez.X0 = Math.Min(ez.X1 - 0.06, Math.Max(0.0, nx)); break;
                            case 1: ez.Y0 = Math.Min(ez.Y1 - 0.06, Math.Max(0.0, ny)); break;
                            case 2: ez.X1 = Math.Max(ez.X0 + 0.06, Math.Min(1.0, nx)); break;
                            case 3: ez.Y1 = Math.Max(ez.Y0 + 0.06, Math.Min(1.0, ny)); break;
                            case 4:
                                double newX0 = Math.Max(0.0, Math.Min(1.0 - _moveZoneW, nx - _moveGrabOffX));
                                double newY0 = Math.Max(0.0, Math.Min(1.0 - _moveZoneH, ny - _moveGrabOffY));
                                ez.X0 = newX0;
                                ez.Y0 = newY0;
                                ez.X1 = newX0 + _moveZoneW;
                                ez.Y1 = newY0 + _moveZoneH;
                                break;
                        }
                        ez.Normalize();
                    }
                }
                else
                {
                    switch (_drag)
                    {
                        case 0: BandL = ClampBand((p.X - _pad.X) / Math.Max(1, _pad.Width)); break;
                        case 2: BandR = ClampBand((_pad.Right - p.X) / Math.Max(1, _pad.Width)); break;
                        case 1: BandT = ClampBand((p.Y - _pad.Y) / Math.Max(1, _pad.Height)); break;
                        case 3: BandB = ClampBand((_pad.Bottom - p.Y) / Math.Max(1, _pad.Height)); break;
                    }
                }

                InvalidateVisual();
                if (BandsChanged != null) BandsChanged();
                return;
            }

            int hit = HitLine(p);
            if (hit != _hover)
            {
                _hover = hit;
                InvalidateVisual();
            }
            bool isMove = hit >= 100 && ((hit - 100) % 5 == 4);
            bool isWe = hit == 0 || hit == 2 || (hit >= 100 && ((hit - 100) % 5 == 0 || (hit - 100) % 5 == 2));
            bool isNs = hit == 1 || hit == 3 || (hit >= 100 && ((hit - 100) % 5 == 1 || (hit - 100) % 5 == 3));
            Cursor = isMove ? Cursors.SizeAll : isWe ? Cursors.SizeWE : isNs ? Cursors.SizeNS : Cursors.Arrow;
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            if (_hover != -1) { _hover = -1; InvalidateVisual(); }
        }

        private static double ClampBand(double v) { return Math.Min(0.45, Math.Max(0.02, v)); }
        private static double ClampVideoBand(double v) { return Math.Min(0.25, Math.Max(0.08, v)); }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            var p = e.GetPosition(this);
            _drag = HitLine(p);
            if (_drag >= 100 && (_drag - 100) % 5 == 4 && ExtraPalmZones != null && _pad.Width >= 1 && _pad.Height >= 1)
            {
                int idx = (_drag - 100) / 5;
                if (idx >= 0 && idx < ExtraPalmZones.Count && ExtraPalmZones[idx] != null)
                {
                    var ez = ExtraPalmZones[idx];
                    double nx = Math.Min(1.0, Math.Max(0.0, (p.X - _pad.X) / _pad.Width));
                    double ny = Math.Min(1.0, Math.Max(0.0, (p.Y - _pad.Y) / _pad.Height));
                    _moveGrabOffX = nx - ez.X0;
                    _moveGrabOffY = ny - ez.Y0;
                    _moveZoneW = Math.Max(0.06, ez.X1 - ez.X0);
                    _moveZoneH = Math.Max(0.06, ez.Y1 - ez.Y0);
                }
            }
            if (_drag >= 0) { CaptureMouse(); InvalidateVisual(); }
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (_drag >= 0) { ReleaseMouseCapture(); _drag = -1; InvalidateVisual(); }
        }
    }
}
