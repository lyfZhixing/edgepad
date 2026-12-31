using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace EdgePad
{
    /// <summary>
    /// 手势与点击的听觉回执。触控板没有物理震动（除了 Mac 线性马达），
    /// 纯视觉提示容易漏看，所以补一层极短的声音：确认"这一下生效了"。
    /// <para>
    /// 不打包音频文件：所有音效在内存里合成（22.05kHz / 16bit / 单声道），
    /// 不受系统音效方案影响。
    /// </para>
    /// <para>
    /// 播放走 winmm 的持久 <c>waveOut</c> 软混音流（独立后台线程）：
    /// 1. 解决 <c>PlaySound(SND_MEMORY)</c> 每次开/关音频流导致 Senary/Realtek/蓝牙声卡
    ///    唤醒淡入把前 50~150ms 整段吞成静音（"时响时不响"）的问题；
    /// 2. 手指刚落板即通过 <see cref="TouchWake"/> 提前唤醒音频流，等手势/轻点触发时声卡已就绪；
    /// 3. 连续触发多声自动软混音、互不截断；调用线程只入队不阻塞（&lt;1µs）；
    /// 4. 空闲 12 秒无触控/无发声后自动关闭 <c>waveOut</c>，不阻止系统休眠、不占 CPU。
    /// </para>
    /// </summary>
    public static class SoundFx
    {
        private const int Rate = 22050;
        private const uint WAVE_MAPPER = 0xFFFFFFFF;
        private const uint WHDR_DONE = 0x00000001;
        private const int BufCount = 4;
        private const int BufSamples = 256;          // ~11.6ms / 缓冲，4 块共 ~46ms
        private const int IdleCloseMs = 60000;       // 无触控无播放 60 秒后自动关流（减少频繁冷启且不阻碍系统休眠）
        private const int ColdWarmupBufs = 12;       // 冷启动先送 ~139ms 不可闻极微弱底噪（±1 LSB）唤醒功放 DAC，防止第一声被吞
        private const int StallTimeoutMs = 500;      // 缓冲全部滞留超过 500ms 判定设备异常，强制重置重开默认设备
        private const int MaxVoices = 8;

        // 供 RenderForTest 生成标准 WAV 时保留尾部静音缓冲
        private const int TailSilenceSamples = Rate * 35 / 1000;

        [StructLayout(LayoutKind.Sequential)]
        private struct WAVEFORMATEX
        {
            public ushort wFormatTag;
            public ushort nChannels;
            public uint nSamplesPerSec;
            public uint nAvgBytesPerSec;
            public ushort nBlockAlign;
            public ushort wBitsPerSample;
            public ushort cbSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WAVEHDR
        {
            public IntPtr lpData;
            public uint dwBufferLength;
            public uint dwBytesRecorded;
            public IntPtr dwUser;
            public uint dwFlags;
            public uint dwLoops;
            public IntPtr lpNext;
            public IntPtr reserved;
        }

        [DllImport("winmm.dll")]
        private static extern uint waveOutOpen(out IntPtr hWaveOut, uint uDeviceID, ref WAVEFORMATEX lpFormat,
            IntPtr dwCallback, IntPtr dwInstance, uint fdwOpen);
        [DllImport("winmm.dll")]
        private static extern uint waveOutPrepareHeader(IntPtr hWaveOut, IntPtr lpWaveOutHdr, uint uSize);
        [DllImport("winmm.dll")]
        private static extern uint waveOutUnprepareHeader(IntPtr hWaveOut, IntPtr lpWaveOutHdr, uint uSize);
        [DllImport("winmm.dll")]
        private static extern uint waveOutWrite(IntPtr hWaveOut, IntPtr lpWaveOutHdr, uint uSize);
        [DllImport("winmm.dll")]
        private static extern uint waveOutReset(IntPtr hWaveOut);
        [DllImport("winmm.dll")]
        private static extern uint waveOutClose(IntPtr hWaveOut);

        private sealed class Clip
        {
            public short[] Pcm;
            public int Volume;
        }

        private struct Voice
        {
            public short[] Pcm;
            public int Pos;
        }

        private static readonly object _clipLock = new object();
        private static readonly object _voiceLock = new object();
        private static readonly Voice[] _voices = new Voice[MaxVoices];
        private static readonly AutoResetEvent _wake = new AutoResetEvent(false);

        private static Clip _tap, _tick, _done, _deny, _on, _off, _clickL, _click2, _clickR;
        private static Clip _radOpen, _radClose, _radHover, _radSub, _radBack, _radConfirm;
        private static Thread _thread;
        private static volatile bool _stopping;
        private static volatile bool _streamOpen;
        private static long _lastActivityMs;

        /// <summary>总开关（音频后端开关；各功能开关在调用侧判定）。</summary>
        public static bool Enabled = true;

        /// <summary>0~100。改这个值会在下次播放时按新音量重建波形。</summary>
        public static int Volume = 60;

        /// <summary>诊断计数：提交播放成功/打开设备失败的次数。</summary>
        public static int Plays, PlayFails;

        /// <summary>诊断：最近一次播放的音色（BuildTap / BuildClickLeft / …）。</summary>
        public static string LastPlayed = "";

        /// <summary>轻点：边缘/角落点按、圆盘执行、离散动作。清晰木质感"哒"。</summary>
        public static void Tap() { Play(ref _tap, BuildTapSamples, "BuildTap"); }

        /// <summary>连续步进（音量/亮度）：轻脆短促的一声。</summary>
        public static void Tick() { Play(ref _tick, BuildTickSamples, "BuildTick"); }

        /// <summary>动作完成（窗口操作、截图、媒体键）。</summary>
        public static void Done() { Play(ref _done, BuildDoneSamples, "BuildDone"); }

        /// <summary>失败 / 未识别。</summary>
        public static void Deny() { Play(ref _deny, BuildDenySamples, "BuildDeny"); }

        public static void On() { Play(ref _on, BuildOnSamples, "BuildOn"); }
        public static void Off() { Play(ref _off, BuildOffSamples, "BuildOff"); }

        /// <summary>左键单击：短、脆、高频。</summary>
        public static void ClickLeft() { Play(ref _clickL, BuildClickLeftSamples, "BuildClickLeft"); }

        /// <summary>双击的第二下：稍重、带一点点余韵，跟单击区分开。</summary>
        public static void ClickDouble() { Play(ref _click2, BuildClickDoubleSamples, "BuildClickDouble"); }

        /// <summary>右键：低频、闷一点。</summary>
        public static void ClickRight() { Play(ref _clickR, BuildClickRightSamples, "BuildClickRight"); }

        // ---------- 圆盘交互专属音效（机械表冠 / 空间层级感） ----------

        /// <summary>圆盘呼出：轻盈上扬纯五度（C5 → G5），提示菜单展开。</summary>
        public static void RadialOpen() { Play(ref _radOpen, BuildRadialOpenSamples, "BuildRadialOpen"); }

        /// <summary>圆盘取消收起：轻柔下行收尾，仅在未执行动作关闭时播放。</summary>
        public static void RadialClose() { Play(ref _radClose, BuildRadialCloseSamples, "BuildRadialClose"); }

        /// <summary>圆盘划过一级扇区：细腻的机械棘轮刻度「咔嗒」。</summary>
        public static void RadialHover() { Play(ref _radHover, BuildRadialHoverSamples, "BuildRadialHover"); }

        /// <summary>圆盘进入/切换外环二级子项：比一级清亮半阶的高频刻度，盲操可辨层级。</summary>
        public static void RadialSub() { Play(ref _radSub, BuildRadialSubSamples, "BuildRadialSub"); }

        /// <summary>圆盘退回中心安全取消区：极轻低频沉降音。</summary>
        public static void RadialBack() { Play(ref _radBack, BuildRadialBackSamples, "BuildRadialBack"); }

        /// <summary>圆盘执行动作确认：清脆收束双音。</summary>
        public static void RadialConfirm() { Play(ref _radConfirm, BuildRadialConfirmSamples, "BuildRadialConfirm"); }

        /// <summary>
        /// 手指落板时调用（极轻量、无阻塞）：提前唤醒后台 waveOut 流，
        /// 让笔记本声卡/功放在手势触发或轻点抬手前完成淡入，避免第一声被吞。
        /// </summary>
        public static void TouchWake()
        {
            if (!Enabled || _stopping) return;
            Volatile.Write(ref _lastActivityMs, Environment.TickCount64);
            if (!_streamOpen)
            {
                EnsureThread();
                _wake.Set();
            }
        }

        /// <summary>预渲染常用音效并启动后台音频线程。</summary>
        public static void Prewarm()
        {
            if (!Enabled) return;
            lock (_clipLock)
            {
                EnsureClip(ref _tap, BuildTapSamples);
                EnsureClip(ref _tick, BuildTickSamples);
                EnsureClip(ref _done, BuildDoneSamples);
                EnsureClip(ref _clickL, BuildClickLeftSamples);
                EnsureClip(ref _click2, BuildClickDoubleSamples);
                EnsureClip(ref _clickR, BuildClickRightSamples);
                EnsureClip(ref _radOpen, BuildRadialOpenSamples);
                EnsureClip(ref _radClose, BuildRadialCloseSamples);
                EnsureClip(ref _radHover, BuildRadialHoverSamples);
                EnsureClip(ref _radSub, BuildRadialSubSamples);
                EnsureClip(ref _radBack, BuildRadialBackSamples);
                EnsureClip(ref _radConfirm, BuildRadialConfirmSamples);
            }
            EnsureThread();
        }

        /// <summary>程序退出时关闭后台音频流。</summary>
        public static void Shutdown()
        {
            _stopping = true;
            try { _wake.Set(); } catch { }
            var t = _thread;
            if (t != null && t.IsAlive)
            {
                try { t.Join(400); } catch { }
            }
        }

        /// <summary>给自检用：按名字渲染一段标准 WAV 字节（不播放）。</summary>
        internal static byte[] RenderForTest(string kind)
        {
            switch (kind)
            {
                case "tap": return EncodeWav(BuildNorm(BuildTapSamples));
                case "tick": return EncodeWav(BuildNorm(BuildTickSamples));
                case "done": return EncodeWav(BuildNorm(BuildDoneSamples));
                case "deny": return EncodeWav(BuildNorm(BuildDenySamples));
                case "clickleft": return EncodeWav(BuildNorm(BuildClickLeftSamples));
                case "clickdouble": return EncodeWav(BuildNorm(BuildClickDoubleSamples));
                case "clickright": return EncodeWav(BuildNorm(BuildClickRightSamples));
                case "on": return EncodeWav(BuildNorm(BuildOnSamples));
                case "off": return EncodeWav(BuildNorm(BuildOffSamples));
                case "radialopen": return EncodeWav(BuildNorm(BuildRadialOpenSamples));
                case "radialclose": return EncodeWav(BuildNorm(BuildRadialCloseSamples));
                case "radialhover": return EncodeWav(BuildNorm(BuildRadialHoverSamples));
                case "radialsub": return EncodeWav(BuildNorm(BuildRadialSubSamples));
                case "radialback": return EncodeWav(BuildNorm(BuildRadialBackSamples));
                case "radialconfirm": return EncodeWav(BuildNorm(BuildRadialConfirmSamples));
                default: return null;
            }
        }

        private static void EnsureClip(ref Clip slot, Func<double[]> build)
        {
            int vol = Volume;
            if (slot == null || slot.Volume != vol)
                slot = new Clip { Pcm = EncodePcm(BuildNorm(build), vol), Volume = vol };
        }

        // 统一各音效的峰值响度：原来各音色 amp 从 0.40 到 0.90 不等，切到不同提示音会明显时大时小。
        // 统一归一化到同一峰值后，软件音量滑块与系统音量成比例控制整体响度。
        private const double ClipPeak = 0.80;

        private static double[] BuildNorm(Func<double[]> build)
        {
            var s = build();
            double peak = 0;
            for (int i = 0; i < s.Length; i++)
            {
                double a = s[i] < 0 ? -s[i] : s[i];
                if (a > peak) peak = a;
            }
            if (peak > 1e-6)
            {
                double g = ClipPeak / peak;
                for (int i = 0; i < s.Length; i++) s[i] *= g;
            }
            return s;
        }

        // 多声叠加软限幅：避免两声重合时硬削波（±32767）造成的明显变响与爆音
        private const int SoftKnee = 24200;  // ≈0.74 FS
        private static readonly double TanhSoft = Math.Tanh(1.5);

        private static int SoftLimit(int s)
        {
            int room = 32767 - SoftKnee;
            if (s > SoftKnee)
                return SoftKnee + (int)(room * Math.Tanh((double)(s - SoftKnee) / room * 1.5) / TanhSoft);
            if (s < -SoftKnee)
                return -SoftKnee - (int)(room * Math.Tanh((double)(-s - SoftKnee) / room * 1.5) / TanhSoft);
            return s;
        }

        private static void EnsureThread()
        {
            if (_stopping) return;
            if (_thread != null && _thread.IsAlive) return;
            lock (_clipLock)
            {
                if (_stopping || (_thread != null && _thread.IsAlive)) return;
                _thread = new Thread(AudioLoop) { IsBackground = true, Name = "EdgePad.SoundFx", Priority = ThreadPriority.AboveNormal };
                _thread.Start();
            }
        }

        private static void Play(ref Clip slot, Func<double[]> build, string name)
        {
            if (!Enabled || _stopping) return;
            LastPlayed = name;

            short[] pcm;
            lock (_clipLock)
            {
                EnsureClip(ref slot, build);
                pcm = slot.Pcm;
            }

            // 推入混音槽（非阻塞，耗时 <1µs，绝不拖慢钩子或 UI 线程）
            lock (_voiceLock)
            {
                int pick = -1;
                int maxPos = -1;
                for (int i = 0; i < MaxVoices; i++)
                {
                    if (_voices[i].Pcm == null) { pick = i; break; }
                    if (_voices[i].Pos > maxPos) { maxPos = _voices[i].Pos; pick = i; }
                }
                if (pick >= 0)
                {
                    _voices[pick].Pcm = pcm;
                    _voices[pick].Pos = 0;
                }
            }

            Interlocked.Increment(ref Plays);
            Volatile.Write(ref _lastActivityMs, Environment.TickCount64);
            EnsureThread();
            _wake.Set();
        }

        private static bool HasActiveVoices()
        {
            lock (_voiceLock)
            {
                for (int i = 0; i < MaxVoices; i++)
                    if (_voices[i].Pcm != null) return true;
                return false;
            }
        }

        private static void MixInto(short[] dst)
        {
            Array.Clear(dst, 0, dst.Length);
            lock (_voiceLock)
            {
                for (int v = 0; v < MaxVoices; v++)
                {
                    var pcm = _voices[v].Pcm;
                    if (pcm == null) continue;
                    int pos = _voices[v].Pos;
                    int rem = pcm.Length - pos;
                    int take = rem < dst.Length ? rem : dst.Length;
                    for (int i = 0; i < take; i++)
                    {
                        int sum = dst[i] + pcm[pos + i];
                        if (sum > SoftKnee || sum < -SoftKnee) sum = SoftLimit(sum);
                        if (sum > 32767) sum = 32767;
                        else if (sum < -32768) sum = -32768;
                        dst[i] = (short)sum;
                    }
                    pos += take;
                    if (pos >= pcm.Length)
                    {
                        _voices[v].Pcm = null;
                        _voices[v].Pos = 0;
                    }
                    else
                    {
                        _voices[v].Pos = pos;
                    }
                }
            }
        }

        /// <summary>生成冷启动唤醒底噪（±1 LSB ≈ -90dB，人耳不可闻但可唤醒 Realtek/Senary/Intel SST 功放）。</summary>
        internal static void FillWarmupDither(short[] dst)
        {
            if (dst == null) return;
            for (int i = 0; i < dst.Length; i++)
                dst[i] = (short)((i & 1) == 0 ? 1 : -1);
        }

        private static void AudioLoop()
        {
            int hdrSize = Marshal.SizeOf(typeof(WAVEHDR));
            int flagsOffset = Marshal.OffsetOf(typeof(WAVEHDR), nameof(WAVEHDR.dwFlags)).ToInt32();
            var fmt = new WAVEFORMATEX
            {
                wFormatTag = 1,
                nChannels = 1,
                nSamplesPerSec = Rate,
                nAvgBytesPerSec = Rate * 2,
                nBlockAlign = 2,
                wBitsPerSample = 16,
                cbSize = 0
            };

            while (!_stopping)
            {
                // 等待触控唤醒或播放请求（空闲时 0% CPU）
                if (!HasActiveVoices() && Environment.TickCount64 - Volatile.Read(ref _lastActivityMs) >= IdleCloseMs)
                {
                    _wake.WaitOne(1000);
                    continue;
                }

                IntPtr hWave = IntPtr.Zero;
                uint openRes = waveOutOpen(out hWave, WAVE_MAPPER, ref fmt, IntPtr.Zero, IntPtr.Zero, 0);
                if (openRes != 0 || hWave == IntPtr.Zero)
                {
                    Interlocked.Increment(ref PlayFails);
                    // 清掉积压语音避免死循环报错，稍后重试
                    lock (_voiceLock)
                    {
                        for (int i = 0; i < MaxVoices; i++) { _voices[i].Pcm = null; _voices[i].Pos = 0; }
                    }
                    _wake.WaitOne(1000);
                    continue;
                }

                var bufs = new short[BufCount][];
                var bufPins = new GCHandle[BufCount];
                var hdrPtrs = new IntPtr[BufCount];
                var inFlight = new bool[BufCount];
                bool deviceError = false;

                try
                {
                    for (int i = 0; i < BufCount; i++)
                    {
                        bufs[i] = new short[BufSamples];
                        bufPins[i] = GCHandle.Alloc(bufs[i], GCHandleType.Pinned);
                        hdrPtrs[i] = Marshal.AllocHGlobal(hdrSize);
                        var hdr = new WAVEHDR
                        {
                            lpData = bufPins[i].AddrOfPinnedObject(),
                            dwBufferLength = (uint)(BufSamples * 2),
                            dwFlags = 0
                        };
                        Marshal.StructureToPtr(hdr, hdrPtrs[i], false);
                        if (waveOutPrepareHeader(hWave, hdrPtrs[i], (uint)hdrSize) != 0)
                        {
                            deviceError = true;
                            break;
                        }
                    }

                    if (!deviceError)
                    {
                        _streamOpen = true;
                        int warmupLeft = ColdWarmupBufs;
                        long lastProgressMs = Environment.TickCount64;

                        while (!_stopping && !deviceError)
                        {
                            bool submitted = false;
                            int busyCount = 0;
                            for (int i = 0; i < BufCount; i++)
                            {
                                if (inFlight[i])
                                {
                                    uint flags = (uint)Marshal.ReadInt32(hdrPtrs[i], flagsOffset);
                                    if ((flags & WHDR_DONE) == 0)
                                    {
                                        busyCount++;
                                        continue;
                                    }
                                    inFlight[i] = false;
                                    lastProgressMs = Environment.TickCount64;
                                }

                                if (warmupLeft > 0)
                                {
                                    FillWarmupDither(bufs[i]);
                                    warmupLeft--;
                                }
                                else
                                {
                                    MixInto(bufs[i]);
                                }

                                if (waveOutWrite(hWave, hdrPtrs[i], (uint)hdrSize) != 0)
                                {
                                    deviceError = true;
                                    break;
                                }
                                inFlight[i] = true;
                                submitted = true;
                                lastProgressMs = Environment.TickCount64;
                            }

                            if (deviceError) break;

                            // 驱动切换/休眠唤醒导致缓冲永久不归还 WHDR_DONE 时主动自愈重开设备
                            if (busyCount == BufCount && Environment.TickCount64 - lastProgressMs >= StallTimeoutMs)
                            {
                                deviceError = true;
                                break;
                            }

                            if (!HasActiveVoices()
                                && Environment.TickCount64 - Volatile.Read(ref _lastActivityMs) >= IdleCloseMs)
                            {
                                break;
                            }

                            Thread.Sleep(submitted ? 4 : 5);
                        }
                    }
                }
                finally
                {
                    _streamOpen = false;
                    try { waveOutReset(hWave); } catch { }
                    for (int i = 0; i < BufCount; i++)
                    {
                        if (hdrPtrs[i] != IntPtr.Zero)
                        {
                            try { waveOutUnprepareHeader(hWave, hdrPtrs[i], (uint)hdrSize); } catch { }
                            Marshal.FreeHGlobal(hdrPtrs[i]);
                        }
                        if (bufPins[i].IsAllocated) bufPins[i].Free();
                    }
                    try { waveOutClose(hWave); } catch { }
                }

                if (deviceError && !_stopping)
                {
                    // 默认音频设备切换（插拔耳机/蓝牙切换）时短暂等待后自动重开
                    Thread.Sleep(150);
                }
            }
        }

        // ---------- 音色 ----------

        /// <summary>左键：高频短促的一声「嗒」。</summary>
        private static double[] BuildClickLeftSamples()
        {
            return Tock(1550, 20, 0.78, 5.5, 0.06, 21);
        }

        /// <summary>双击第二下：比单击更实一点，尾巴长一点。</summary>
        private static double[] BuildClickDoubleSamples()
        {
            return Tock(1250, 26, 0.85, 7.5, 0.10, 22);
        }

        /// <summary>右键：低频偏闷的「笃」。</summary>
        private static double[] BuildClickRightSamples()
        {
            return Tock(720, 28, 0.80, 8.5, 0.14, 23);
        }

        /// <summary>离散手势确认音：中高频木质感「哒」，笔记本扬声器也能听清。</summary>
        private static double[] BuildTapSamples()
        {
            return Tock(580, 36, 0.90, 10.5, 0.25, 1);
        }

        /// <summary>连续调节步进音（音量/亮度）：轻脆短促。</summary>
        private static double[] BuildTickSamples()
        {
            return Tock(960, 24, 0.72, 7.5, 0.08, 2);
        }

        private static double[] BuildDoneSamples()
        {
            var a = Tock(660, 34, 0.55, 12.0, 0.08, 3);
            var b = Tock(990, 46, 0.55, 16.0, 0.08, 4);
            return Concat(a, b);
        }

        private static double[] BuildDenySamples()
        {
            var a = Tock(240, 30, 0.62, 9.0, 0.30, 5);
            var b = Tock(180, 40, 0.62, 11.0, 0.30, 6);
            return Concat(a, b);
        }

        private static double[] BuildOnSamples()
        {
            var a = Tock(784, 26, 0.5, 10.0, 0.05, 7);
            var b = Tock(1175, 34, 0.5, 13.0, 0.05, 8);
            return Concat(a, b);
        }

        private static double[] BuildOffSamples()
        {
            var a = Tock(1175, 26, 0.5, 10.0, 0.05, 9);
            var b = Tock(784, 34, 0.5, 13.0, 0.05, 10);
            return Concat(a, b);
        }

        // ---------- 圆盘交互音色 ----------

        private static double[] BuildRadialOpenSamples()
        {
            var a = Tock(523.25, 22, 0.52, 8.5, 0.04, 31);   // C5
            var b = Tock(783.99, 32, 0.58, 12.0, 0.03, 32);  // G5
            return Concat(a, b);
        }

        private static double[] BuildRadialCloseSamples()
        {
            var a = Tock(622.25, 18, 0.40, 7.0, 0.05, 33);   // Eb5
            var b = Tock(415.30, 26, 0.42, 9.5, 0.06, 34);   // Ab4
            return Concat(a, b);
        }

        private static double[] BuildRadialHoverSamples()
        {
            // 机械表冠刻度感：短促、干脆、不刺耳
            return Tock(920, 16, 0.56, 4.6, 0.14, 35);
        }

        private static double[] BuildRadialSubSamples()
        {
            // 外环二级子项：比一级扇区高半阶，清亮可辨
            return Tock(1320, 16, 0.58, 4.8, 0.08, 36);
        }

        private static double[] BuildRadialBackSamples()
        {
            // 退回中心死区：极轻低频沉降
            return Tock(420, 19, 0.46, 6.2, 0.12, 37);
        }

        private static double[] BuildRadialConfirmSamples()
        {
            // 动作确认：利落收束双音（E5 → C6）
            var a = Tock(659.25, 20, 0.62, 7.5, 0.06, 38);
            var b = Tock(1046.50, 38, 0.68, 14.0, 0.04, 39);
            return Concat(a, b);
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

        private static short[] EncodePcm(double[] samples, int volume)
        {
            double gain = Math.Max(0, Math.Min(100, volume)) / 100.0;
            var pcm = new short[samples.Length];
            for (int i = 0; i < samples.Length; i++)
            {
                double v = samples[i] * gain;
                if (v > 1) v = 1; else if (v < -1) v = -1;
                pcm[i] = (short)Math.Round(v * 32000);
            }
            return pcm;
        }

        /// <summary>float 采样 → 16bit PCM 的 WAV 字节流（供自检校验）。</summary>
        private static byte[] EncodeWav(double[] samples)
        {
            var pcm = EncodePcm(samples, Volume);
            int totalSamples = pcm.Length + TailSilenceSamples;
            int dataLen = totalSamples * 2;
            var b = new byte[44 + dataLen];

            int p = 0;
            void W(string s) { foreach (var ch in s) b[p++] = (byte)ch; }
            void D(int v) { b[p++] = (byte)v; b[p++] = (byte)(v >> 8); b[p++] = (byte)(v >> 16); b[p++] = (byte)(v >> 24); }
            void H(int v) { b[p++] = (byte)v; b[p++] = (byte)(v >> 8); }

            W("RIFF"); D(36 + dataLen); W("WAVE");
            W("fmt "); D(16); H(1); H(1); D(Rate); D(Rate * 2); H(2); H(16);
            W("data"); D(dataLen);

            for (int i = 0; i < pcm.Length; i++)
            {
                short s = pcm[i];
                b[p++] = (byte)s;
                b[p++] = (byte)(s >> 8);
            }
            return b;
        }
    }
}
