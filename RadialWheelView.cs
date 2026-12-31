using System;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace EdgePad
{
    /// <summary>
    /// 主界面圆盘菜单页中间舞台的交互式圆盘画布（v2.0）。
    /// 所见即所得展示内环 8 扇区 + 选中扇区的外推二级弧，支持鼠标悬停高亮与点击直选。
    /// </summary>
    public sealed class RadialWheelView : FrameworkElement
    {
        private RadialProfile _profile;
        private RadialProfile _global;
        private int _selectedSector = 2;
        private int _hoverSector = -1;
        private int _hoverSub = -1;

        public event Action<int> SectorSelected;
        public event Action<int, int> SubClicked;

        private static readonly Brush GridBg = Freeze(new SolidColorBrush(Color.FromRgb(0x11, 0x13, 0x1E)));
        private static readonly Pen GridPen = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(0x0D, 0xFF, 0xFF, 0xFF)), 1));

        private static readonly Brush SectorFill = Freeze(new SolidColorBrush(Color.FromRgb(0x18, 0x1A, 0x25)));
        private static readonly Brush SectorHoverFill = Freeze(new SolidColorBrush(Color.FromArgb(0x38, 0x8B, 0x6E, 0xFF)));
        private static readonly Brush SectorActiveFill = Freeze(new SolidColorBrush(Color.FromArgb(0x4C, 0x8B, 0x6E, 0xFF)));
        private static readonly Pen SectorPen = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0x28, 0x2C, 0x42)), 1.2));
        private static readonly Pen SectorActivePen = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0x9E, 0x85, 0xFF)), 1.8));

        private static readonly Brush SubFill = Freeze(new SolidColorBrush(Color.FromArgb(0x22, 0x38, 0xBD, 0xF8)));
        private static readonly Brush SubHoverFill = Freeze(new SolidColorBrush(Color.FromArgb(0x42, 0x38, 0xBD, 0xF8)));
        private static readonly Pen SubPen = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(0x6E, 0x38, 0xBD, 0xF8)), 1.2));
        private static readonly Pen SubHoverPen = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8)), 1.6));

        private static readonly Brush HubFill = Freeze(new SolidColorBrush(Color.FromRgb(0x12, 0x13, 0x1B)));
        private static readonly Pen HubPen = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0x35, 0x3A, 0x54)), 1.5));

        private static readonly Brush TextWhite = Freeze(new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF)));
        private static readonly Brush TextNormal = Freeze(new SolidColorBrush(Color.FromRgb(0xD5, 0xD8, 0xEA)));
        private static readonly Brush TextInherited = Freeze(new SolidColorBrush(Color.FromRgb(0x88, 0x8E, 0xA8)));
        private static readonly Brush TextDim = Freeze(new SolidColorBrush(Color.FromRgb(0x6C, 0x72, 0x8E)));
        private static readonly Brush TextSub = Freeze(new SolidColorBrush(Color.FromRgb(0xBA, 0xE6, 0xFD)));

        private static readonly Typeface FontSemi = new Typeface(new FontFamily("Segoe UI, Microsoft YaHei UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        private static readonly Typeface FontNorm = new Typeface(new FontFamily("Segoe UI, Microsoft YaHei UI"), FontStyles.Normal, FontWeights.Medium, FontStretches.Normal);

        public RadialWheelView()
        {
            Cursor = Cursors.Hand;
            ClipToBounds = true;
        }

        public void SetData(RadialProfile profile, RadialProfile global, int selectedSector)
        {
            _profile = profile;
            _global = global;
            _selectedSector = Math.Max(0, Math.Min(RadialProfile.SectorCount - 1, selectedSector));
            InvalidateVisual();
        }

        private static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }

        private void GetGeometryMetrics(out double cx, out double cy, out double rHub, out double rInner, out double rSubIn, out double rSubOut)
        {
            double w = ActualWidth;
            double h = ActualHeight;
            cx = w * 0.5;
            cy = h * 0.5;
            double rMax = Math.Max(120, Math.Min(w, h) * 0.45);
            rSubOut = rMax;
            rSubIn = rMax * 0.69;
            rInner = rMax * 0.65;
            rHub = rMax * 0.25;
        }

        private RadialItem ResolveSector(int idx, out bool inherited)
        {
            inherited = false;
            if (_profile == null) return null;
            _profile.EnsureSectors();
            var own = _profile.Sectors[idx];
            bool isGlobal = ReferenceEquals(_profile, _global);
            if (!isGlobal && (own == null || own.IsEmpty) && _global != null)
            {
                _global.EnsureSectors();
                inherited = true;
                return _global.Sectors[idx];
            }
            return own;
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth;
            double h = ActualHeight;
            if (w < 20 || h < 20) return;

            // 细腻点阵网格底纹
            dc.DrawRectangle(GridBg, null, new Rect(0, 0, w, h));
            for (double x = 36; x < w; x += 36) dc.DrawLine(GridPen, new Point(x, 0), new Point(x, h));
            for (double y = 36; y < h; y += 36) dc.DrawLine(GridPen, new Point(0, y), new Point(w, y));

            double cx, cy, rHub, rInner, rSubIn, rSubOut;
            GetGeometryMetrics(out cx, out cy, out rHub, out rInner, out rSubIn, out rSubOut);
            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

            // 1. 先画当前选中扇区的外推二级弧
            bool selInh;
            var selItem = ResolveSector(_selectedSector, out selInh);
            if (selItem != null && selItem.HasChildren)
            {
                int count = Math.Min(4, selItem.Children.Count);
                double centerDeg = -90.0 + _selectedSector * 45.0;
                double span = Math.Min(112.0, Math.Max(66.0, count * 28.0));
                double step = span / count;
                double startBase = centerDeg - span * 0.5;

                for (int ci = 0; ci < count; ci++)
                {
                    double sDeg = startBase + ci * step + 1.4;
                    double eDeg = startBase + (ci + 1) * step - 1.4;
                    double mDeg = (sDeg + eDeg) * 0.5;
                    var geo = BuildAnnularSector(cx, cy, rSubIn, rSubOut, sDeg, eDeg);
                    bool isHov = _hoverSub == ci;
                    dc.DrawGeometry(isHov ? SubHoverFill : SubFill, isHov ? SubHoverPen : SubPen, geo);

                    var child = selItem.Children[ci];
                    string cLabel = (child != null && !string.IsNullOrWhiteSpace(child.Label))
                        ? child.Label
                        : (child != null && child.Action != null ? child.Action.Display : "子项");
                    if (cLabel.Length > 6) cLabel = cLabel.Substring(0, 6);
                    var pt = Polar(cx, cy, (rSubIn + rSubOut) * 0.5, mDeg);
                    DrawCenteredText(dc, cLabel, pt.X, pt.Y, 11, FontNorm, TextSub, dpi);
                }
            }

            // 2. 画内环 8 扇区
            for (int i = 0; i < RadialProfile.SectorCount; i++)
            {
                double centerDeg = -90.0 + i * 45.0;
                double sDeg = centerDeg - 22.5;
                double eDeg = centerDeg + 22.5;
                bool isSel = i == _selectedSector;
                bool isHov = i == _hoverSector && !isSel;

                var geo = BuildAnnularSector(cx, cy, rHub + 3, rInner, sDeg, eDeg);
                Brush fill = isSel ? SectorActiveFill : (isHov ? SectorHoverFill : SectorFill);
                Pen pen = isSel ? SectorActivePen : SectorPen;
                dc.DrawGeometry(fill, pen, geo);

                bool inh;
                var item = ResolveSector(i, out inh);
                string label = (item != null && !string.IsNullOrWhiteSpace(item.Label))
                    ? item.Label
                    : (item != null && item.HasAction ? item.Action.Display : "未绑定");
                if (label.Length > 5) label = label.Substring(0, 5);
                bool hasSub = item != null && item.HasChildren;
                if (hasSub) label += " ▸";

                var lp = Polar(cx, cy, (rHub + rInner) * 0.52, centerDeg);
                Brush tb = isSel ? TextWhite : (inh ? TextInherited : TextNormal);
                // 所有扇区主标签统一在同一水平中线；继承态仅在下方追加小字，不再把主标签上移造成高低不一
                DrawCenteredText(dc, label, lp.X, lp.Y - (inh ? 5 : 0), 12.5, isSel ? FontSemi : FontNorm, tb, dpi);
                if (inh)
                    DrawCenteredText(dc, "继承", lp.X, lp.Y + 9, 9.5, FontNorm, TextDim, dpi);
            }

            // 3. 中心取消区圆盘
            dc.DrawEllipse(HubFill, HubPen, new Point(cx, cy), rHub, rHub);
            string hubTitle = _profile == null ? "通用" : (ReferenceEquals(_profile, _global) ? "通用" : _profile.Name);
            if (hubTitle.Length > 6) hubTitle = hubTitle.Substring(0, 6);
            DrawCenteredText(dc, hubTitle, cx, cy - 8, 12.5, FontSemi, TextWhite, dpi);
            DrawCenteredText(dc, "中心取消区", cx, cy + 9, 9.5, FontNorm, TextDim, dpi);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int sec, sub;
            HitTestPoint(e.GetPosition(this), out sec, out sub);
            if (sec != _hoverSector || sub != _hoverSub)
            {
                _hoverSector = sec;
                _hoverSub = sub;
                InvalidateVisual();
            }
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoverSector != -1 || _hoverSub != -1)
            {
                _hoverSector = -1;
                _hoverSub = -1;
                InvalidateVisual();
            }
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            int sec, sub;
            HitTestPoint(e.GetPosition(this), out sec, out sub);
            if (sub >= 0)
            {
                SubClicked?.Invoke(_selectedSector, sub);
                e.Handled = true;
            }
            else if (sec >= 0)
            {
                _selectedSector = sec;
                InvalidateVisual();
                SectorSelected?.Invoke(sec);
                e.Handled = true;
            }
        }

        private void HitTestPoint(Point p, out int sector, out int sub)
        {
            sector = -1;
            sub = -1;
            double cx, cy, rHub, rInner, rSubIn, rSubOut;
            GetGeometryMetrics(out cx, out cy, out rHub, out rInner, out rSubIn, out rSubOut);

            double dx = p.X - cx;
            double dy = p.Y - cy;
            double r = Math.Sqrt(dx * dx + dy * dy);
            if (r <= rHub + 2 || r > rSubOut + 4) return;

            // 顺时针角度：0°=12点(正上)
            double degFromTop = Math.Atan2(dx, -dy) * (180.0 / Math.PI);
            if (degFromTop < 0) degFromTop += 360.0;

            if (r <= rInner + 2)
            {
                sector = ((int)Math.Floor((degFromTop + 22.5) / 45.0)) % RadialProfile.SectorCount;
                return;
            }

            if (r >= rSubIn - 2 && r <= rSubOut + 2)
            {
                bool inh;
                var selItem = ResolveSector(_selectedSector, out inh);
                if (selItem == null || !selItem.HasChildren) return;
                int count = Math.Min(4, selItem.Children.Count);
                double centerDeg = _selectedSector * 45.0;
                double delta = degFromTop - centerDeg;
                while (delta > 180.0) delta -= 360.0;
                while (delta < -180.0) delta += 360.0;
                double span = Math.Min(112.0, Math.Max(66.0, count * 28.0));
                if (Math.Abs(delta) <= span * 0.5)
                {
                    double pos = (delta + span * 0.5) / span;
                    int idx = (int)Math.Floor(pos * count);
                    if (idx < 0) idx = 0;
                    if (idx >= count) idx = count - 1;
                    sub = idx;
                }
            }
        }

        private static Point Polar(double cx, double cy, double r, double deg)
        {
            double rad = deg * Math.PI / 180.0;
            return new Point(cx + r * Math.Cos(rad), cy + r * Math.Sin(rad));
        }

        private static StreamGeometry BuildAnnularSector(double cx, double cy, double rIn, double rOut, double startDeg, double endDeg)
        {
            var p1 = Polar(cx, cy, rIn, startDeg);
            var p2 = Polar(cx, cy, rOut, startDeg);
            var p3 = Polar(cx, cy, rOut, endDeg);
            var p4 = Polar(cx, cy, rIn, endDeg);
            bool large = (endDeg - startDeg) > 180.0;

            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(p1, true, true);
                ctx.LineTo(p2, true, false);
                ctx.ArcTo(p3, new Size(rOut, rOut), 0, large, SweepDirection.Clockwise, true, false);
                ctx.LineTo(p4, true, false);
                ctx.ArcTo(p1, new Size(rIn, rIn), 0, large, SweepDirection.Counterclockwise, true, false);
            }
            geo.Freeze();
            return geo;
        }

        private static void DrawCenteredText(DrawingContext dc, string text, double x, double y, double size, Typeface tf, Brush brush, double dpi)
        {
            var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, tf, size, brush, dpi);
            dc.DrawText(ft, new Point(x - ft.Width * 0.5, y - ft.Height * 0.5));
        }
    }
}
