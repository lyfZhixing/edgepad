using System;
using System.Runtime.InteropServices;

namespace EdgePad
{
    /// <summary>
    /// 手势的听觉回执。触控板没有物理震动（除了 Mac 那种线性马达），
    /// 纯视觉提示容易漏看，所以补一层极短的声音：确认"这一下生效了"。
    /// <para>
    /// 不打包音频文件：所有音效在内存里合成（22.05kHz / 16bit / 单声道），
    /// 一个音只有 1~3KB。好处是单文件发布时不用带资源，也不受系统音效方案影响。
    /// </para>
    /// <para>
    /// 播放走 winmm 的 PlaySound(SND_MEMORY | SND_ASYNC)：异步、不阻塞调用线程
    /// （调用方是处理触控板报文的热路径，绝不能在这里等）。
    /// SND_MEMORY 要求缓冲区在播放期间一直有效，所以每段音频 pin 一次、永不释放。
    /// </para>
    /// </summary>
    public static class SoundFx
    {
        private const uint SND_ASYNC = 0x0001;
        private const uint SND_NODEFAULT = 0x0002;
        private const uint SND_MEMORY = 0x0004;

        private const int Rate = 22050;

        [DllImport("winmm.dll", SetLastError = true)]
        private static extern bool PlaySound(IntPtr pszSound, IntPtr hmod, uint fdwSound);

        private sealed class Clip
        {
            public byte[] Data;
            public GCHandle Pin;
            public int Volume;      // 这段音频是按多少音量渲染的
        }

        private static Clip _tap, _tick, _done, _deny, _on, _off, _clickL, _click2, _clickR;

        /// <summary>总开关（对应设置里的「声音反馈」）。</summary>
        public static bool Enabled = true;

        /// <summary>0~100。改这个值会在下次播放时重建音频。</summary>
        public static int Volume = 60;

        /// <summary>轻点：边缘/角落点按、鼠标键、离散动作。最像"哒"的一声。</summary>
        public static void Tap() { Play(ref _tap, BuildTap); }

        /// <summary>滚动一格：更短更轻，连续触发时不吵。</summary>
        public static void Tick() { Play(ref _tick, BuildTick); }

        /// <summary>动作完成（窗口操作、截图、媒体键）。</summary>
        public static void Done() { Play(ref _done, BuildDone); }

        /// <summary>失败 / 未识别。</summary>
        public static void Deny() { Play(ref _deny, BuildDeny); }

        public static void On() { Play(ref _on, BuildOn); }
        public static void Off() { Play(ref _off, BuildOff); }

        // ---------- 鼠标点击音：模仿实体微动开关的手感 ----------
        // 左键清脆偏高、双击第二下更实、右键偏低偏闷——三种能听出区别，
        // 这样不看屏幕也知道刚才那一下是单击、双击还是右键。

        /// <summary>左键单击：短、脆、高频。</summary>
        public static void ClickLeft() { Play(ref _clickL, BuildClickLeft); }

        /// <summary>双击的第二下：稍重、带一点点余韵，跟单击区分开。</summary>
        public static void ClickDouble() { Play(ref _click2, BuildClickDouble); }

        /// <summary>右键：低频、闷一点。</summary>
        public static void ClickRight() { Play(ref _clickR, BuildClickRight); }

        /// <summary>
        /// 预渲染「哒」这一声。点击音效是在鼠标钩子线程里触发的，
        /// 第一次播放如果要现合成 WAV（分配 + 几万个采样点），就等于让全系统的鼠标事件多等它一下。
        /// 启动时先渲好，钩子里就只剩一次 PlaySound 调用。
        /// </summary>
        public static void Prewarm()
        {
            if (!Enabled) return;
            lock (_clipLock)
            {
                if (_tap == null || _tap.Volume != Volume) _tap = Replace(_tap, BuildTap(), Volume);
                if (_clickL == null || _clickL.Volume != Volume) _clickL = Replace(_clickL, BuildClickLeft(), Volume);
                if (_click2 == null || _click2.Volume != Volume) _click2 = Replace(_click2, BuildClickDouble(), Volume);
                if (_clickR == null || _clickR.Volume != Volume) _clickR = Replace(_clickR, BuildClickRight(), Volume);
            }
        }

        /// <summary>给自检用：按名字渲染一段 WAV 字节（不播放）。</summary>
        internal static byte[] RenderForTest(string kind)
        {
            switch (kind)
            {
                case "tap": return BuildTap();
                case "tick": return BuildTick();
                case "done": return BuildDone();
                case "deny": return BuildDeny();
                case "clickleft": return BuildClickLeft();
                case "clickdouble": return BuildClickDouble();
                case "clickright": return BuildClickRight();
                case "on": return BuildOn();
                case "off": return BuildOff();
                default: return null;
            }
        }

        /// <summary>诊断计数：PlaySound 成功/失败的次数（--soundtest / --clicksoundtest 会写出来）。</summary>
        public static int Plays, PlayFails;

        /// <summary>诊断：最近一次播放的音色（BuildTap / BuildClickLeft / …）。</summary>
        public static string LastPlayed = "";

        private static void Play(ref Clip slot, Func<byte[]> build)
        {
            if (!Enabled) return;
            LastPlayed = build.Method.Name;
            lock (_clipLock)
            {
                // 音量是按渲染时算进采样里的，所以每段音频各自记自己渲在多少音量上，
                // 不能用全局标记——否则调过音量后，之前渲过的那些音还是旧音量。
                if (slot == null || slot.Volume != Volume) slot = Replace(slot, build(), Volume);
                try
                {
                    if (PlaySound(slot.Pin.AddrOfPinnedObject(), IntPtr.Zero, SND_ASYNC | SND_MEMORY | SND_NODEFAULT))
                        Plays++;
                    else
                        PlayFails++;
                }
                catch { PlayFails++; }
            }
        }

        private static Clip Make(byte[] wav, int volume)
        {
            var c = new Clip { Data = wav, Volume = volume };
            c.Pin = GCHandle.Alloc(c.Data, GCHandleType.Pinned);   // 播放期间必须保持有效，替换时统一释放
            return c;
        }

        // 点击音在钩子线程触发、音量滑条在 UI 线程改 Volume，两边都会走到「重建 Clip」，
        // 用一把锁把「停播 → 释放旧 Pin → 建新 Clip」串起来，避免句柄累积或释放正在播的 buffer。
        private static readonly object _clipLock = new object();

        /// <summary>
        /// 替换一段预渲染音频：先停掉正在播的（SND_ASYNC 持有的就是旧 buffer），
        /// 再释放旧 GCHandle，最后按新音量重建。频繁拖音量滑条也不会累积 pinned 句柄。
        /// </summary>
        private static Clip Replace(Clip old, byte[] wav, int volume)
        {
            try { PlaySound(IntPtr.Zero, IntPtr.Zero, 0); } catch { }   // 停止当前异步播放
            if (old != null)
            {
                try { old.Pin.Free(); } catch { }
            }
            return Make(wav, volume);
        }

        // ---------- 音色 ----------

        /// <summary>左键：高频短促的一声「嗒」。</summary>
        private static byte[] BuildClickLeft()
        {
            return Encode(Tock(1850, 9, 0.52, 1.7, 0.04, 21));
        }

        /// <summary>双击第二下：比单击更实一点，尾巴长一点。</summary>
        private static byte[] BuildClickDouble()
        {
            return Encode(Tock(1520, 13, 0.66, 2.6, 0.09, 22));
        }

        /// <summary>右键：低频偏闷的「笃」。</summary>
        private static byte[] BuildClickRight()
        {
            return Encode(Tock(880, 14, 0.58, 2.9, 0.13, 23));
        }

        /// <summary>低频阻尼正弦 + 一点点低通噪声 = 触控板"哒"的手感。</summary>
        private static byte[] BuildTap()
        {
            return Encode(Tock(148, 26, 0.95, 7.0, 0.55, 1));
        }

        private static byte[] BuildTick()
        {
            return Encode(Tock(1250, 7, 0.34, 2.2, 0.0, 2));
        }

        private static byte[] BuildDone()
        {
            var a = Tock(660, 34, 0.55, 12.0, 0.08, 3);
            var b = Tock(990, 46, 0.55, 16.0, 0.08, 4);
            return Encode(Concat(a, b));
        }

        private static byte[] BuildDeny()
        {
            var a = Tock(240, 30, 0.62, 9.0, 0.30, 5);
            var b = Tock(180, 40, 0.62, 11.0, 0.30, 6);
            return Encode(Concat(a, b));
        }

        private static byte[] BuildOn()
        {
            var a = Tock(784, 26, 0.5, 10.0, 0.05, 7);
            var b = Tock(1175, 34, 0.5, 13.0, 0.05, 8);
            return Encode(Concat(a, b));
        }

        private static byte[] BuildOff()
        {
            var a = Tock(1175, 26, 0.5, 10.0, 0.05, 9);
            var b = Tock(784, 34, 0.5, 13.0, 0.05, 10);
            return Encode(Concat(a, b));
        }

        /// <summary>一段指数衰减的音。noise 是掺进去的低通噪声比例（做"实心"的手感）。</summary>
        private static double[] Tock(double freq, int ms, double amp, double tauMs, double noise, int seed)
        {
            int n = Math.Max(8, Rate * ms / 1000);
            var buf = new double[n];
            var rnd = new Random(seed);
            double lp = 0;

            for (int i = 0; i < n; i++)
            {
                double t = (double)i / Rate;
                double env = Math.Exp(-t * 1000.0 / tauMs);

                double s = Math.Sin(2 * Math.PI * freq * t) * 0.75;
                // 二次谐波：让声音有点"木头/塑料"的质感，纯正弦太像蜂鸣器
                s += Math.Sin(2 * Math.PI * freq * 2 * t) * 0.18;

                if (noise > 0)
                {
                    double w = rnd.NextDouble() * 2 - 1;
                    lp += (w - lp) * 0.22;      // 一阶低通，削掉刺耳的高频
                    s += lp * noise * 1.6;
                }

                buf[i] = s * env * amp;
            }

            Fade(buf, Rate / 2000);            // 起手 0.5ms 淡入，避免爆音
            return buf;
        }

        private static double[] Concat(double[] a, double[] b)
        {
            var r = new double[a.Length + b.Length];
            Array.Copy(a, 0, r, 0, a.Length);
            Array.Copy(b, 0, r, a.Length, b.Length);
            return r;
        }

        private static void Fade(double[] buf, int n)
        {
            if (n <= 0) return;
            for (int i = 0; i < n && i < buf.Length; i++) buf[i] *= (double)i / n;
        }

        /// <summary>float 采样 → 16bit PCM 的 WAV 字节流。</summary>
        private static byte[] Encode(double[] samples)
        {
            double gain = Math.Max(0, Math.Min(100, Volume)) / 100.0;
            int dataLen = samples.Length * 2;
            var b = new byte[44 + dataLen];

            int p = 0;
            void W(string s) { foreach (var ch in s) b[p++] = (byte)ch; }
            void D(int v) { b[p++] = (byte)v; b[p++] = (byte)(v >> 8); b[p++] = (byte)(v >> 16); b[p++] = (byte)(v >> 24); }
            void H(int v) { b[p++] = (byte)v; b[p++] = (byte)(v >> 8); }

            W("RIFF"); D(36 + dataLen); W("WAVE");
            W("fmt "); D(16); H(1); H(1); D(Rate); D(Rate * 2); H(2); H(16);
            W("data"); D(dataLen);

            for (int i = 0; i < samples.Length; i++)
            {
                double v = samples[i] * gain;
                if (v > 1) v = 1; else if (v < -1) v = -1;
                short s = (short)Math.Round(v * 32000);
                b[p++] = (byte)s;
                b[p++] = (byte)(s >> 8);
            }
            return b;
        }
    }
}
