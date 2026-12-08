using System;
using System.Collections.Generic;

namespace EdgePad
{
    /// <summary>一条可匹配的手势模板。点用归一化坐标（0~1），换量程不用重录。</summary>
    /// <remarks>
    /// 全部用 <c>{ get; set; }</c> 属性而不是 public 字段：Settings.Save 走默认 System.Text.Json，
    /// 默认只序列化属性——用字段的话存出来是 <c>[{}]</c>，重启后模板全丢。
    /// Turns / Pts 是运行时预处理缓存（internal 字段），不参与序列化。
    /// </remarks>
    public sealed class StrokeTemplate
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public bool Closed { get; set; }
        public bool Enabled { get; set; } = true;
        public double[] Xs { get; set; }
        public double[] Ys { get; set; }
        public ActionSpec Action { get; set; }

        [NonSerialized]
        internal double[] Turns;     // 预处理后的转角序列，运行时不算
        [NonSerialized]
        internal double[] Pts;       // 预处理后的点（交错存放）

        public StrokeTemplate() { }

        public StrokeTemplate(string id, string name, bool closed, double[] xs, double[] ys)
        {
            Id = id; Name = name; Closed = closed; Xs = xs; Ys = ys;
        }

        /// <summary>深拷贝（方案导出/同步用：数组和动作都不能共享引用）。</summary>
        public StrokeTemplate Clone()
        {
            return new StrokeTemplate
            {
                Id = Id,
                Name = Name,
                Closed = Closed,
                Enabled = Enabled,
                Xs = Xs == null ? null : (double[])Xs.Clone(),
                Ys = Ys == null ? null : (double[])Ys.Clone(),
                Action = Action == null ? null : Action.Clone(),
            };
        }
    }

    public sealed class StrokeMatch
    {
        public StrokeTemplate Template;
        public double Score;
        public double Gap;
        public bool Ambiguous;       // 分数够但和次优太接近
    }

    /// <summary>
    /// 任意形状的轨迹匹配。
    /// <para>
    /// 两条特征一起比：逐段转角（天然抗旋转）+ 对齐后的逐点位置。
    /// 只比转角是不够的——大多数形状都是「几段直线，其余转角为 0」，
    /// 平均角差会把 L 和 Z 都判成 98 分，完全分不开（实测踩过）。
    /// </para>
    /// <para>
    /// 开口轨迹按首尾连线方向对齐；闭合轨迹（画圈）靠循环移位消掉起笔点差异。
    /// </para>
    /// </summary>
    public static class StrokeMatcher
    {
        public const int N = 100;              // 等弧长重采样点数
        public const double MinLength = 0.14;  // 轨迹太短当普通滑动
        public const double DefaultMinScore = 78;
        public const double DefaultMinGap = 8;

        private const int ClosedShiftStep = 1; // 闭合轨迹把所有起点都试一遍（只在抬手时算一次）

        /// <summary>归一化后的轨迹总弧长（与 Normalize 的长度口径一致，maxX/maxY 传 1 即已归一化坐标）。
        /// 录制器用来在保存前拦掉永远匹配不到的短轨迹。</summary>
        public static double PathLength(IList<double> xs, IList<double> ys, double maxX, double maxY)
        {
            int n = xs == null ? 0 : xs.Count;
            if (n < 2 || ys == null || ys.Count != n) return 0;
            double mx = Math.Max(1e-6, maxX), my = Math.Max(1e-6, maxY);
            double len = 0;
            for (int i = 1; i < n; i++)
            {
                double dx = xs[i] / mx - xs[i - 1] / mx;
                double dy = ys[i] / my - ys[i - 1] / my;
                len += Math.Sqrt(D2(dx, dy));
            }
            return len;
        }

        /// <summary>等弧长重采样 + 归一化到包围盒；首尾连线若够长就旋到 +x。</summary>
        public static double[] Normalize(IList<double> xs, IList<double> ys, int maxX, int maxY)
        {
            int n = xs == null ? 0 : xs.Count;
            if (n < 2 || ys == null || ys.Count != n) return null;

            double mx = Math.Max(1, maxX), my = Math.Max(1, maxY);
            var px = new double[n];
            var py = new double[n];
            double len = 0;
            for (int i = 0; i < n; i++)
            {
                px[i] = xs[i] / mx;
                py[i] = ys[i] / my;
                if (i > 0) len += Math.Sqrt(D2(px[i] - px[i - 1], py[i] - py[i - 1]));
            }
            if (len < MinLength) return null;

            var rx = new double[N];
            var ry = new double[N];
            Resample(px, py, len, rx, ry);

            double minx = double.MaxValue, maxx = double.MinValue;
            double miny = double.MaxValue, maxy = double.MinValue;
            for (int i = 0; i < N; i++)
            {
                if (rx[i] < minx) minx = rx[i];
                if (rx[i] > maxx) maxx = rx[i];
                if (ry[i] < miny) miny = ry[i];
                if (ry[i] > maxy) maxy = ry[i];
            }
            double scale = Math.Max(maxx - minx, maxy - miny);
            if (scale < 1e-6) return null;
            double cx = (minx + maxx) / 2, cy = (miny + maxy) / 2;

            var pts = new double[N * 2];
            for (int i = 0; i < N; i++)
            {
                pts[i * 2] = (rx[i] - cx) / scale;
                pts[i * 2 + 1] = (ry[i] - cy) / scale;
            }

            // 首尾连线够长 → 开口轨迹，把连线旋到 +x，消除整体旋转
            double chordX = pts[(N - 1) * 2] - pts[0];
            double chordY = pts[(N - 1) * 2 + 1] - pts[1];
            double chord = Math.Sqrt(D2(chordX, chordY));
            if (chord > 0.25)
            {
                double ca = chordX / chord, sa = chordY / chord;
                for (int i = 0; i < N; i++)
                {
                    double x = pts[i * 2], y = pts[i * 2 + 1];
                    pts[i * 2] = x * ca + y * sa;
                    pts[i * 2 + 1] = -x * sa + y * ca;
                }
            }
            return pts;
        }

        /// <summary>交错点 → 转角序列（N-2 个）。转角对旋转/缩放不变。</summary>
        public static double[] ToTurns(double[] pts)
        {
            if (pts == null || pts.Length < N * 2) return null;
            var turns = new double[N - 2];
            for (int i = 0; i < N - 2; i++)
            {
                double ax = pts[(i + 1) * 2] - pts[i * 2];
                double ay = pts[(i + 1) * 2 + 1] - pts[i * 2 + 1];
                double bx = pts[(i + 2) * 2] - pts[(i + 1) * 2];
                double by = pts[(i + 2) * 2 + 1] - pts[(i + 1) * 2 + 1];
                turns[i] = Math.Atan2(ax * by - ay * bx, ax * bx + ay * by);
            }
            return turns;
        }

        internal static StrokeTemplate Prepare(StrokeTemplate t)
        {
            if (t.Turns != null && t.Pts != null && t.Turns.Length == N - 2) return t;
            if (t.Xs == null || t.Ys == null || t.Xs.Length != t.Ys.Length) return null;
            double[] pts = Normalize(t.Xs, t.Ys, 1, 1);
            if (pts == null) return null;
            t.Pts = pts;
            t.Turns = ToTurns(pts);
            return t;
        }

        /// <summary>整条轨迹里最尖的那个弯。L 是 90°、V 约 53°、圆只有几度——
        /// 只看平均角差会把这个关键区别稀释掉（98 个点里只有 1 个有值），必须单列一项。</summary>
        private static double MaxTurn(double[] turns)
        {
            double m = 0;
            for (int i = 0; i < turns.Length; i++)
            {
                double a = Math.Abs(turns[i]);
                if (a > m) m = a;
            }
            return m;
        }

        /// <summary>两条轨迹的相似度，0~100。闭合模板允许循环移位。</summary>
        public static double Score(StrokeTemplate template, double[] inputPts)
        {
            StrokeTemplate t = Prepare(template);
            if (t == null || inputPts == null || inputPts.Length != t.Pts.Length) return 0;
            double[] inputTurns = ToTurns(inputPts);
            if (inputTurns == null || inputTurns.Length != t.Turns.Length) return 0;

            double peakTerm = Math.Min(1.0, Math.Abs(MaxTurn(t.Turns) - MaxTurn(inputTurns)) / (Math.PI / 2));
            double best = 0;
            int shifts = template.Closed ? (N - 2) : 1;
            for (int s = 0; s < shifts; s += template.Closed ? ClosedShiftStep : 1)
            {
                double turnSum = 0, posSum = 0;
                for (int i = 0; i < N; i++)
                {
                    int j = template.Closed ? (i + s) % N : i;
                    posSum += Math.Sqrt(D2(t.Pts[i * 2] - inputPts[j * 2],
                                           t.Pts[i * 2 + 1] - inputPts[j * 2 + 1]));
                }
                for (int i = 0; i < t.Turns.Length; i++)
                {
                    int j = template.Closed ? (i + s) % t.Turns.Length : i;
                    turnSum += Math.Abs(AngleDelta(t.Turns[i], inputTurns[j]));
                }
                double posTerm = Math.Min(1.0, posSum / N / 0.8);       // 平均偏离 0.8 个包围盒 = 0 分
                double turnTerm = (turnSum / t.Turns.Length) / Math.PI;
                double score = 100.0 * (1.0 - (0.45 * posTerm + 0.15 * turnTerm + 0.40 * peakTerm));
                if (score > best) best = score;
            }
            return best;
        }

        /// <summary>在一组模板里找最匹配的一个。分数不够、或与次优差距不够，都不触发。</summary>
        public static StrokeMatch Match(IList<double> xs, IList<double> ys, int maxX, int maxY,
            IEnumerable<StrokeTemplate> templates, double minScore = DefaultMinScore, double minGap = DefaultMinGap)
        {
            var result = new StrokeMatch();
            if (templates == null) return result;

            double[] pts = Normalize(xs, ys, maxX, maxY);
            if (pts == null) return result;

            StrokeTemplate first = null, second = null;
            double s1 = 0, s2 = 0;
            foreach (var t in templates)
            {
                if (t == null || !t.Enabled || string.IsNullOrEmpty(t.Id)) continue;
                double sc = Score(t, pts);
                if (sc > s1) { s2 = s1; second = first; s1 = sc; first = t; }
                else if (sc > s2) { s2 = sc; second = t; }
            }

            result.Template = first;
            result.Score = s1;
            result.Gap = s1 - s2;
            if (s1 < minScore || first == null) { result.Template = null; return result; }
            result.Ambiguous = result.Gap < minGap;
            if (result.Ambiguous) result.Template = null;
            return result;
        }

        // ---------- 内置形状 ----------

        public static List<StrokeTemplate> BuiltIn()
        {
            var list = new List<StrokeTemplate>();
            list.Add(Poly("l", "画 L", false, 0, 0, 0, 1, 1, 1));
            list.Add(Poly("x", "画 X", false, 0, 0, 1, 1, 0, 1, 1, 0));
            list.Add(Circle("circle", "画圈"));
            list.Add(Poly("z", "画 Z", false, 0, 0, 1, 0, 0, 1, 1, 1));
            list.Add(Sine("s", "画 S"));
            // 旋转不变的匹配里，V / ^ / → / ← 和 L 是同一类「两段折线」（只是夹角和朝向不同），
            // 实测旋转 30° 的 L 和 V 会打到 83.3 / 83.4 分，永远判成歧义，因此只保留 L。
            // 三角 / 方框已移除：闭合模板之间（圈 / 三角 / 方框）在旋转不变打分下互相混淆，
            // 实际用起来没有意义。需要其它形状请自己录制模板。
            return list;
        }

        private static StrokeTemplate Poly(string id, string name, bool closed, params double[] xy)
        {
            int n = xy.Length / 2;
            var xs = new double[n];
            var ys = new double[n];
            for (int i = 0; i < n; i++) { xs[i] = xy[i * 2]; ys[i] = xy[i * 2 + 1]; }
            return new StrokeTemplate(id, name, closed, xs, ys);
        }

        private static StrokeTemplate Circle(string id, string name)
        {
            var xs = new double[64];
            var ys = new double[64];
            for (int i = 0; i < 64; i++)
            {
                double a = i * 2 * Math.PI / 64;
                xs[i] = (Math.Cos(a) + 1) / 2;
                ys[i] = (Math.Sin(a) + 1) / 2;
            }
            return new StrokeTemplate(id, name, true, xs, ys);
        }

        private static StrokeTemplate Sine(string id, string name)
        {
            var xs = new double[64];
            var ys = new double[64];
            for (int i = 0; i < 64; i++)
            {
                double t = i / 63.0;
                xs[i] = t;
                ys[i] = 0.5 + 0.42 * Math.Sin(t * 2 * Math.PI);
            }
            return new StrokeTemplate(id, name, false, xs, ys);
        }

        // ---------- 小工具 ----------

        private static double D2(double x, double y) { return x * x + y * y; }

        private static double AngleDelta(double a, double b)
        {
            double d = a - b;
            while (d > Math.PI) d -= 2 * Math.PI;
            while (d < -Math.PI) d += 2 * Math.PI;
            return d;
        }

        private static void Resample(double[] px, double[] py, double total, double[] rx, double[] ry)
        {
            int n = px.Length;
            double step = total / (rx.Length - 1);
            rx[0] = px[0]; ry[0] = py[0];
            int outIdx = 1;
            double walked = 0;
            for (int i = 1; i < n && outIdx < rx.Length; i++)
            {
                double seg = Math.Sqrt(D2(px[i] - px[i - 1], py[i] - py[i - 1]));
                while (seg > 1e-9 && walked + seg >= step * outIdx && outIdx < rx.Length)
                {
                    double t = (step * outIdx - walked) / seg;
                    rx[outIdx] = px[i - 1] + (px[i] - px[i - 1]) * t;
                    ry[outIdx] = py[i - 1] + (py[i] - py[i - 1]) * t;
                    outIdx++;
                }
                walked += seg;
            }
            while (outIdx < rx.Length) { rx[outIdx] = px[n - 1]; ry[outIdx] = py[n - 1]; outIdx++; }
        }
    }
}
