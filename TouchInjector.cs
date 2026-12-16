using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace EdgePad
{
    /// <summary>
    /// 单帧待注入的触点快照（值类型，供 TouchInjector 后台线程消费）。
    /// </summary>
    public struct TouchInjectPoint
    {
        public uint PointerId;
        public int X;
        public int Y;
        public uint Flags;
    }

    /// <summary>
    /// 基于 Win32 CreateSyntheticPointerDevice + InjectSyntheticPointerInput 的 PT_TOUCH 虚拟触屏注入器。
    /// <para>
    /// 关键工程保障：
    /// 1. 严格匹配 x64 POINTER_TYPE_INFO (152B) / POINTER_TOUCH_INFO (144B) / POINTER_INFO (96B) 布局；
    /// 2. 独立高优先级后台线程提交，绝不阻塞 WndProc / WM_INPUT 采集线程；
    /// 3. 强制 ≥0.2ms 节流，规避 InjectSyntheticPointerInput 的 0.1ms ERROR_NOT_READY 丢帧限制；
    /// 4. 提交前将 ptPixelLocation 与 rcContact 严格 Clamp 到虚拟桌面合法矩形，规避 ERROR_INVALID_PARAMETER；
    /// 5. 队列积压时只合并纯 UPDATE 帧，绝不丢弃含 DOWN / UP / CANCELED 的生命周期状态跳变。
    /// </para>
    /// </summary>
    public static class TouchInjector
    {
        public const uint PT_TOUCH = 2;

        public const uint POINTER_FEEDBACK_DEFAULT = 1;
        public const uint POINTER_FEEDBACK_INDIRECT = 2;
        public const uint POINTER_FEEDBACK_NONE = 3;

        public const uint POINTER_FLAG_NONE = 0x00000000;
        public const uint POINTER_FLAG_NEW = 0x00000001;
        public const uint POINTER_FLAG_INRANGE = 0x00000002;
        public const uint POINTER_FLAG_INCONTACT = 0x00000004;
        public const uint POINTER_FLAG_CANCELED = 0x00008000;
        public const uint POINTER_FLAG_DOWN = 0x00010000;
        public const uint POINTER_FLAG_UPDATE = 0x00020000;
        public const uint POINTER_FLAG_UP = 0x00040000;

        public const uint TOUCH_FLAG_NONE = 0x00000000;
        public const uint TOUCH_MASK_NONE = 0x00000000;
        public const uint TOUCH_MASK_CONTACTAREA = 0x00000001;
        public const uint TOUCH_MASK_ORIENTATION = 0x00000002;
        public const uint TOUCH_MASK_PRESSURE = 0x00000004;

        public const uint MaxContacts = 10;

        private const int SM_XVIRTUALSCREEN = 76;
        private const int SM_YVIRTUALSCREEN = 77;
        private const int SM_CXVIRTUALSCREEN = 78;
        private const int SM_CYVIRTUALSCREEN = 79;

        [StructLayout(LayoutKind.Sequential)]
        public struct POINTER_INFO
        {
            public uint pointerType;
            public uint pointerId;
            public uint frameId;
            public uint pointerFlags;
            public IntPtr sourceDevice;
            public IntPtr hwndTarget;
            public Native.POINT ptPixelLocation;
            public Native.POINT ptHimetricLocation;
            public Native.POINT ptPixelLocationRaw;
            public Native.POINT ptHimetricLocationRaw;
            public uint dwTime;
            public uint historyCount;
            public int InputData;
            public uint dwKeyStates;
            public ulong PerformanceCount;
            public int ButtonChangeType;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct POINTER_TOUCH_INFO
        {
            public POINTER_INFO pointerInfo;
            public uint touchFlags;
            public uint touchMask;
            public Native.RECT rcContact;
            public Native.RECT rcContactRaw;
            public uint orientation;
            public uint pressure;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct POINTER_TYPE_INFO
        {
            public uint type;
            public POINTER_TOUCH_INFO touchInfo;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr CreateSyntheticPointerDevice(uint pointerType, uint maxCount, uint mode);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool InjectSyntheticPointerInput(IntPtr device, POINTER_TYPE_INFO[] pointerInfo, uint count);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern void DestroySyntheticPointerDevice(IntPtr device);

        private sealed class FrameItem
        {
            public TouchInjectPoint[] Points;
            public int Count;
            public bool IsTransition;   // 含 DOWN / UP / CANCELED，不可被合并丢弃
        }

        private static readonly object Gate = new object();
        private static readonly Queue<FrameItem> Queue = new Queue<FrameItem>(64);
        private static Thread _worker;
        private static bool _run;
        private static IntPtr _device = IntPtr.Zero;
        private static uint _deviceFeedbackMode = POINTER_FEEDBACK_NONE;
        private static uint _desiredFeedbackMode = POINTER_FEEDBACK_NONE;
        private static long _lastInjectTicks;
        private static readonly long MinIntervalTicks = Math.Max(1L, Stopwatch.Frequency / 5000); // 0.2ms > 0.1ms 系统阈值

        public static long FramesSubmitted;
        public static long FramesSucceeded;
        public static long FramesFailed;
        public static int LastWin32Error;
        public static bool DeviceReady { get { return _device != IntPtr.Zero; } }

        public static event Action<string> Log;

        /// <summary>设置系统原生触控视觉反馈模式（POINTER_FEEDBACK_NONE 或 POINTER_FEEDBACK_INDIRECT）。</summary>
        public static void SetFeedbackMode(uint mode)
        {
            if (mode != POINTER_FEEDBACK_DEFAULT && mode != POINTER_FEEDBACK_INDIRECT && mode != POINTER_FEEDBACK_NONE)
                mode = POINTER_FEEDBACK_NONE;
            lock (Gate)
            {
                _desiredFeedbackMode = mode;
            }
        }

        /// <summary>预热并启动后台注入线程（幂等）。</summary>
        public static void EnsureStarted()
        {
            lock (Gate)
            {
                if (_worker != null && _worker.IsAlive) return;
                _run = true;
                _worker = new Thread(WorkerLoop)
                {
                    IsBackground = true,
                    Name = "EdgePad.TouchInjector",
                    Priority = ThreadPriority.AboveNormal
                };
                _worker.Start();
            }
        }

        /// <summary>将一帧完整触点数组入队供后台线程提交。</summary>
        public static void EnqueueFrame(TouchInjectPoint[] points, int count, bool isTransition)
        {
            if (points == null || count <= 0) return;
            if (count > (int)MaxContacts) count = (int)MaxContacts;

            var copy = new TouchInjectPoint[count];
            Array.Copy(points, copy, count);

            lock (Gate)
            {
                EnsureStartedLocked();
                // 队列积压时：若当前帧是纯 UPDATE 且队尾已有待发纯 UPDATE，不无限堆积
                if (!isTransition && Queue.Count >= 4)
                {
                    // 仅当队列里已有大量积压时跳过冗余中间 UPDATE
                    if (Queue.Count >= 16) return;
                }
                Queue.Enqueue(new FrameItem { Points = copy, Count = count, IsTransition = isTransition });
                Monitor.Pulse(Gate);
            }
        }

        /// <summary>
        /// 同步紧急提交一帧（仅用于模式关闭/锁屏/退出时的 UP|CANCELED 兜底，确保立即送达）。
        /// </summary>
        public static void SubmitCancelImmediate(TouchInjectPoint[] points, int count)
        {
            if (points == null || count <= 0) return;
            if (count > (int)MaxContacts) count = (int)MaxContacts;

            var copy = new TouchInjectPoint[count];
            Array.Copy(points, copy, count);

            lock (Gate)
            {
                // 清空尚未发出的旧 UPDATE，优先送达取消帧
                Queue.Clear();
                if (_worker != null && _worker.IsAlive)
                {
                    Queue.Enqueue(new FrameItem { Points = copy, Count = count, IsTransition = true });
                    Monitor.Pulse(Gate);
                }
            }
        }

        /// <summary>关闭模式时销毁虚拟触控设备（释放系统资源，下次开启自动重建）。</summary>
        public static void ReleaseDevice()
        {
            lock (Gate)
            {
                if (_worker == null || !_worker.IsAlive) return;
                Queue.Enqueue(new FrameItem { Points = null, Count = -1, IsTransition = true });
                Monitor.Pulse(Gate);
            }
        }

        /// <summary>应用退出时彻底停止注入线程并销毁设备。</summary>
        public static void Shutdown()
        {
            Thread t;
            lock (Gate)
            {
                _run = false;
                t = _worker;
                Monitor.PulseAll(Gate);
            }
            if (t != null && t.IsAlive) t.Join(500);
        }

        private static void EnsureStartedLocked()
        {
            if (_worker != null && _worker.IsAlive) return;
            _run = true;
            _worker = new Thread(WorkerLoop)
            {
                IsBackground = true,
                Name = "EdgePad.TouchInjector",
                Priority = ThreadPriority.AboveNormal
            };
            _worker.Start();
        }

        private static void WorkerLoop()
        {
            var nativeBuf = new POINTER_TYPE_INFO[MaxContacts];

            while (true)
            {
                FrameItem item = null;
                uint wantMode;
                lock (Gate)
                {
                    while (_run && Queue.Count == 0) Monitor.Wait(Gate, 250);
                    if (!_run && Queue.Count == 0) break;

                    item = Queue.Dequeue();
                    // 若刚出队的是纯 UPDATE，且后续紧邻的也是纯 UPDATE，则合并到最新的 UPDATE 减少积压延迟
                    while (!item.IsTransition && Queue.Count > 0 && !Queue.Peek().IsTransition)
                    {
                        item = Queue.Dequeue();
                    }
                    wantMode = _desiredFeedbackMode;
                }

                if (item.Count < 0)
                {
                    DestroyDeviceInternal();
                    continue;
                }

                EnsureDeviceInternal(wantMode);
                if (_device == IntPtr.Zero) continue;

                // 0.2ms 节流保护，避免 InjectSyntheticPointerInput 返回 ERROR_NOT_READY (21)
                long nowTicks = Stopwatch.GetTimestamp();
                long elapsed = nowTicks - _lastInjectTicks;
                if (_lastInjectTicks != 0 && elapsed < MinIntervalTicks)
                {
                    var spin = new SpinWait();
                    while (Stopwatch.GetTimestamp() - _lastInjectTicks < MinIntervalTicks)
                        spin.SpinOnce();
                }

                int vLeft = Native.GetSystemMetrics(SM_XVIRTUALSCREEN);
                int vTop = Native.GetSystemMetrics(SM_YVIRTUALSCREEN);
                int vWidth = Native.GetSystemMetrics(SM_CXVIRTUALSCREEN);
                int vHeight = Native.GetSystemMetrics(SM_CYVIRTUALSCREEN);
                int vRight = vLeft + Math.Max(1, vWidth) - 1;
                int vBottom = vTop + Math.Max(1, vHeight) - 1;

                int n = Math.Min(item.Count, (int)MaxContacts);
                for (int i = 0; i < n; i++)
                {
                    var p = item.Points[i];
                    int cx = Clamp(p.X, vLeft, vRight);
                    int cy = Clamp(p.Y, vTop, vBottom);

                    var info = new POINTER_TYPE_INFO();
                    info.type = PT_TOUCH;
                    info.touchInfo.pointerInfo.pointerType = PT_TOUCH;
                    info.touchInfo.pointerInfo.pointerId = p.PointerId;
                    info.touchInfo.pointerInfo.pointerFlags = p.Flags;
                    info.touchInfo.pointerInfo.ptPixelLocation.X = cx;
                    info.touchInfo.pointerInfo.ptPixelLocation.Y = cy;
                    info.touchInfo.touchFlags = TOUCH_FLAG_NONE;
                    info.touchInfo.touchMask = TOUCH_MASK_CONTACTAREA | TOUCH_MASK_ORIENTATION | TOUCH_MASK_PRESSURE;
                    info.touchInfo.rcContact.Left = Clamp(cx - 2, vLeft, vRight);
                    info.touchInfo.rcContact.Top = Clamp(cy - 2, vTop, vBottom);
                    info.touchInfo.rcContact.Right = Clamp(cx + 2, vLeft, vRight);
                    info.touchInfo.rcContact.Bottom = Clamp(cy + 2, vTop, vBottom);
                    info.touchInfo.orientation = 90;
                    info.touchInfo.pressure = (p.Flags & POINTER_FLAG_INCONTACT) != 0 ? 512u : 0u;
                    nativeBuf[i] = info;
                }

                FramesSubmitted++;
                bool ok = InjectSyntheticPointerInput(_device, nativeBuf, (uint)n);
                _lastInjectTicks = Stopwatch.GetTimestamp();

                if (ok)
                {
                    FramesSucceeded++;
                }
                else
                {
                    int err = Marshal.GetLastWin32Error();
                    LastWin32Error = err;
                    FramesFailed++;
                    if (FramesFailed <= 15 || FramesFailed % 100 == 0)
                        Raise("PT_TOUCH 注入失败 err=" + err + " count=" + n);
                }
            }

            DestroyDeviceInternal();
        }

        private static void EnsureDeviceInternal(uint mode)
        {
            if (_device != IntPtr.Zero && _deviceFeedbackMode == mode) return;
            DestroyDeviceInternal();

            _device = CreateSyntheticPointerDevice(PT_TOUCH, MaxContacts, mode);
            if (_device == IntPtr.Zero)
            {
                int err = Marshal.GetLastWin32Error();
                LastWin32Error = err;
                Raise("CreateSyntheticPointerDevice 失败 err=" + err + "（需要 Windows 10 1809 及以上）");
            }
            else
            {
                _deviceFeedbackMode = mode;
                Raise("已创建虚拟触屏设备 PT_TOUCH（反馈模式=" + mode + "）");
            }
        }

        private static void DestroyDeviceInternal()
        {
            if (_device != IntPtr.Zero)
            {
                try { DestroySyntheticPointerDevice(_device); } catch { }
                _device = IntPtr.Zero;
            }
        }

        public static int Clamp(int v, int min, int max)
        {
            if (v < min) return min;
            if (v > max) return max;
            return v;
        }

        private static void Raise(string msg)
        {
            var h = Log;
            if (h != null) { try { h(msg); } catch { } }
        }
    }
}
