using System;

namespace EdgePad
{
    /// <summary>
    /// 1€ Filter（One Euro Filter，Casiez et al.）：
    /// 低速移动/静止时强平滑以抑制触控板映射到高分屏时的微抖；
    /// 高速滑动时动态提高截止频率以保持跟手、低延迟。
    /// </summary>
    public sealed class OneEuroFilter
    {
        private readonly double _minCutoff;
        private readonly double _beta;
        private readonly double _dCutoff;

        private bool _initialized;
        private double _xPrev;
        private double _dxPrev;

        public OneEuroFilter(double minCutoff = 1.2, double beta = 0.007, double dCutoff = 1.0)
        {
            _minCutoff = minCutoff;
            _beta = beta;
            _dCutoff = dCutoff;
        }

        public void Reset()
        {
            _initialized = false;
            _xPrev = 0;
            _dxPrev = 0;
        }

        public double Filter(double x, double dtSec)
        {
            if (!_initialized)
            {
                _initialized = true;
                _xPrev = x;
                _dxPrev = 0;
                return x;
            }

            if (dtSec < 0.001) dtSec = 0.001;
            else if (dtSec > 0.1) dtSec = 0.1;

            double dx = (x - _xPrev) / dtSec;
            double aD = Alpha(_dCutoff, dtSec);
            double dxHat = aD * dx + (1.0 - aD) * _dxPrev;

            double cutoff = _minCutoff + _beta * Math.Abs(dxHat);
            double aX = Alpha(cutoff, dtSec);
            double xHat = aX * x + (1.0 - aX) * _xPrev;

            _xPrev = xHat;
            _dxPrev = dxHat;
            return xHat;
        }

        private static double Alpha(double cutoff, double dtSec)
        {
            double tau = 1.0 / (2.0 * Math.PI * cutoff);
            return 1.0 / (1.0 + tau / dtSec);
        }
    }

    public sealed class OneEuroFilter2D
    {
        private readonly OneEuroFilter _fx;
        private readonly OneEuroFilter _fy;

        public OneEuroFilter2D(double minCutoff = 1.2, double beta = 0.007, double dCutoff = 1.0)
        {
            _fx = new OneEuroFilter(minCutoff, beta, dCutoff);
            _fy = new OneEuroFilter(minCutoff, beta, dCutoff);
        }

        public void Reset()
        {
            _fx.Reset();
            _fy.Reset();
        }

        public void Filter(double x, double y, double dtSec, out double ox, out double oy)
        {
            ox = _fx.Filter(x, dtSec);
            oy = _fy.Filter(y, dtSec);
        }
    }
}
