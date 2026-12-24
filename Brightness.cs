using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace EdgePad
{
    /// <summary>
    /// 屏幕亮度调节（后台线程合并写入，不阻塞 125Hz HID 报文线程）。
    /// 四级回退：
    /// 1. DDC/CI（dxva2.dll，外接显示器及部分内置屏）；
    /// 2. WMI（WmiMonitorBrightnessMethods，常规笔记本内置屏）；
    /// 3. \\.\LCD 内核 IOCTL（IOCTL_VIDEO_QUERY/SET_DISPLAY_BRIGHTNESS）；
    /// 4. Win32 Power API（powrprof.dll，适配 ThinkBook 16p 等独显直连模式下 WMI 缺失的笔记本内屏）。
    /// </summary>
    public static class Brightness
    {
        private const uint MONITOR_DEFAULTTONEAREST = 2;
        private const int StepPercent = 5;
        private const long CacheTtlMs = 2000;
        private const uint IOCTL_VIDEO_QUERY_DISPLAY_BRIGHTNESS = 0x00230498u;
        private const uint IOCTL_VIDEO_SET_DISPLAY_BRIGHTNESS = 0x0023049Cu;
        private static readonly Guid GUID_VIDEO_SUBGROUP = new Guid("7516b95f-f776-4464-8c53-06167f40cc99");
        private static readonly Guid GUID_VIDEO_BRIGHTNESS = new Guid("aded5e82-b909-4619-9949-f5d71dac0bcb");

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct DISPLAY_BRIGHTNESS
        {
            public byte ucDisplayPolicy;   // 1 = AC, 2 = DC, 3 = Both
            public byte ucACBrightness;
            public byte ucDCBrightness;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SYSTEM_POWER_STATUS
        {
            public byte ACLineStatus;      // 0 = 电池(DC), 1 = 电源(AC), 255 = 未知
            public byte BatteryFlag;       // 128 = 无内置电池（台式机）
            public byte BatteryLifePercent;
            public byte SystemStatusFlag;
            public int BatteryLifeTime;
            public int BatteryFullLifeTime;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PHYSICAL_MONITOR
        {
            public IntPtr hPhysicalMonitor;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string szPhysicalMonitorDescription;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(Native.POINT pt, uint dwFlags);

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, out uint pdwNumberOfPhysicalMonitors);

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, uint dwPhysicalMonitorArraySize, [Out] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool GetMonitorBrightness(IntPtr hMonitor, out uint pdwMinimumBrightness, out uint pdwCurrentBrightness, out uint pdwMaximumBrightness);

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool SetMonitorBrightness(IntPtr hMonitor, uint dwNewBrightness);

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool DestroyPhysicalMonitors(uint dwPhysicalMonitorArraySize, PHYSICAL_MONITOR[] pPhysicalMonitorArray);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(
            Microsoft.Win32.SafeHandles.SafeFileHandle hDevice,
            uint dwIoControlCode,
            IntPtr lpInBuffer,
            int nInBufferSize,
            IntPtr lpOutBuffer,
            int nOutBufferSize,
            out int lpBytesReturned,
            IntPtr lpOverlapped);

        [DllImport("kernel32.dll")]
        private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS lpSystemPowerStatus);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr hMem);

        [DllImport("powrprof.dll")]
        private static extern uint PowerGetActiveScheme(IntPtr UserRootPowerKey, out IntPtr ActivePolicyGuid);

        [DllImport("powrprof.dll")]
        private static extern uint PowerReadACValueIndex(IntPtr RootPowerKey, ref Guid SchemeGuid, ref Guid SubGroupOfPowerSettingsGuid, ref Guid PowerSettingGuid, out uint AcValueIndex);

        [DllImport("powrprof.dll")]
        private static extern uint PowerReadDCValueIndex(IntPtr RootPowerKey, ref Guid SchemeGuid, ref Guid SubGroupOfPowerSettingsGuid, ref Guid PowerSettingGuid, out uint DcValueIndex);

        [DllImport("powrprof.dll")]
        private static extern uint PowerWriteACValueIndex(IntPtr RootPowerKey, ref Guid SchemeGuid, ref Guid SubGroupOfPowerSettingsGuid, ref Guid PowerSettingGuid, uint AcValueIndex);

        [DllImport("powrprof.dll")]
        private static extern uint PowerWriteDCValueIndex(IntPtr RootPowerKey, ref Guid SchemeGuid, ref Guid SubGroupOfPowerSettingsGuid, ref Guid PowerSettingGuid, uint DcValueIndex);

        [DllImport("powrprof.dll")]
        private static extern uint PowerSetActiveScheme(IntPtr UserRootPowerKey, ref Guid SchemeGuid);

        private static readonly object Gate = new object();
        private static Thread _worker;
        private static bool _run;
        private static int _pendingSteps;
        private static Action<int, bool> _pendingCallback;
        private static volatile bool _inFlight;

        private static int _cachedPercent = -1;
        private static uint _cachedMin = 0, _cachedMax = 100;
        private static int _cachedBackend;   // 0=none, 1=DDC, 2=WMI
        private static long _cachedAtMs;
        private static IntPtr _cachedHMon;

        public static event Action<int, bool> Changed;

        /// <summary>异步调节亮度：steps 为正变亮、为负变暗（每档 StepPercent%）。多次连续触发自动合并。</summary>
        public static void Adjust(int steps, Action<int, bool> onDone = null)
        {
            if (steps == 0) return;
            lock (Gate)
            {
                EnsureWorker();
                _pendingSteps += steps;
                if (onDone != null) _pendingCallback = onDone;
                Monitor.Pulse(Gate);
            }
        }

        /// <summary>同步读取当前屏幕亮度（0~100），供测试或初始化使用。</summary>
        public static bool TryGet(out int percent, out string backend)
        {
            IntPtr hMon = GetTargetMonitor();
            uint min, cur, max;
            if (TryGetDdc(hMon, out min, out cur, out max))
            {
                percent = max > min ? (int)Math.Round((cur - min) * 100.0 / (max - min)) : (int)cur;
                percent = Clamp(percent);
                backend = "DDC/CI";
                return true;
            }
            if (TryGetWmi(out percent))
            {
                percent = Clamp(percent);
                backend = "WMI";
                return true;
            }
            if (TryGetLcdIoctl(out percent))
            {
                percent = Clamp(percent);
                backend = "LCD-IOCTL";
                return true;
            }
            if (TryGetPowerApi(out percent))
            {
                percent = Clamp(percent);
                backend = "PowerAPI";
                return true;
            }
            percent = -1;
            backend = "none";
            return false;
        }

        /// <summary>同步设置屏幕亮度（0~100），供自检使用。</summary>
        public static bool TrySet(int percent, out string backend)
        {
            percent = Clamp(percent);
            IntPtr hMon = GetTargetMonitor();
            uint min, cur, max;
            if (TryGetDdc(hMon, out min, out cur, out max))
            {
                uint raw = min + (uint)Math.Round((max - min) * (percent / 100.0));
                if (TrySetDdc(hMon, raw))
                {
                    backend = "DDC/CI";
                    return true;
                }
            }
            if (TrySetWmi(percent))
            {
                backend = "WMI";
                return true;
            }
            if (TrySetLcdIoctl(percent))
            {
                backend = "LCD-IOCTL";
                return true;
            }
            if (TrySetPowerApi(percent))
            {
                backend = "PowerAPI";
                return true;
            }
            backend = "none";
            return false;
        }

        public static bool Flush(int timeoutMs)
        {
            int waited = 0;
            while (waited < timeoutMs)
            {
                bool busy;
                lock (Gate) busy = _pendingSteps != 0 || _inFlight;
                if (!busy) return true;
                Thread.Sleep(5);
                waited += 5;
            }
            return false;
        }

        public static void Shutdown()
        {
            lock (Gate) { _run = false; Monitor.PulseAll(Gate); }
        }

        private static void EnsureWorker()
        {
            if (_worker != null) return;
            _run = true;
            _worker = new Thread(Loop)
            {
                IsBackground = true,
                Name = "EdgePad.Brightness"
            };
            _worker.SetApartmentState(ApartmentState.MTA);
            _worker.Start();
        }

        private static void Loop()
        {
            while (true)
            {
                int steps;
                Action<int, bool> cb;
                lock (Gate)
                {
                    while (_run && _pendingSteps == 0) Monitor.Wait(Gate, 300);
                    if (!_run) return;
                    steps = _pendingSteps;
                    _pendingSteps = 0;
                    cb = _pendingCallback;
                    _pendingCallback = null;
                    _inFlight = true;
                }

                int level = -1;
                bool ok = false;
                try
                {
                    ok = ApplyDelta(steps * StepPercent, out level);
                }
                catch { ok = false; }
                finally
                {
                    _inFlight = false;
                }

                try { cb?.Invoke(level, ok); } catch { }
                try { Changed?.Invoke(level, ok); } catch { }
            }
        }

        private static bool ApplyDelta(int deltaPercent, out int newPercent)
        {
            newPercent = -1;
            IntPtr hMon = GetTargetMonitor();
            long now = Environment.TickCount64;

            // 连续滑动期间使用本地缓存的目标值与范围，避免每次 DDC/CI 读回引入 30~50ms 延迟
            bool cacheValid = _cachedPercent >= 0 && _cachedBackend != 0 && _cachedHMon == hMon && (now - _cachedAtMs) < CacheTtlMs;

            if (cacheValid)
            {
                int target = Clamp(_cachedPercent + deltaPercent);
                bool ok = false;
                if (_cachedBackend == 1)
                {
                    uint raw = _cachedMin + (uint)Math.Round((_cachedMax - _cachedMin) * (target / 100.0));
                    ok = TrySetDdc(hMon, raw);
                }
                else if (_cachedBackend == 2)
                {
                    ok = TrySetWmi(target);
                }
                else if (_cachedBackend == 3)
                {
                    ok = TrySetLcdIoctl(target);
                }
                else if (_cachedBackend == 4)
                {
                    ok = TrySetPowerApi(target);
                }

                if (ok)
                {
                    _cachedPercent = target;
                    _cachedAtMs = Environment.TickCount64;
                    newPercent = target;
                    return true;
                }
                _cachedPercent = -1;
                _cachedBackend = 0;
            }

            uint min = 0, cur = 0, max = 100;
            if (TryGetDdc(hMon, out min, out cur, out max))
            {
                int curPct = max > min ? (int)Math.Round((cur - min) * 100.0 / (max - min)) : (int)cur;
                int target = Clamp(curPct + deltaPercent);
                uint raw = min + (uint)Math.Round((max - min) * (target / 100.0));
                if (TrySetDdc(hMon, raw))
                {
                    _cachedHMon = hMon;
                    _cachedMin = min;
                    _cachedMax = max;
                    _cachedBackend = 1;
                    _cachedPercent = target;
                    _cachedAtMs = Environment.TickCount64;
                    newPercent = target;
                    return true;
                }
            }

            int wmiCur;
            if (TryGetWmi(out wmiCur))
            {
                int target = Clamp(wmiCur + deltaPercent);
                if (TrySetWmi(target))
                {
                    _cachedHMon = hMon;
                    _cachedBackend = 2;
                    _cachedPercent = target;
                    _cachedAtMs = Environment.TickCount64;
                    newPercent = target;
                    return true;
                }
            }

            int ioctlCur;
            if (TryGetLcdIoctl(out ioctlCur))
            {
                int target = Clamp(ioctlCur + deltaPercent);
                if (TrySetLcdIoctl(target))
                {
                    _cachedHMon = hMon;
                    _cachedBackend = 3;
                    _cachedPercent = target;
                    _cachedAtMs = Environment.TickCount64;
                    newPercent = target;
                    return true;
                }
            }

            int pwrCur;
            if (TryGetPowerApi(out pwrCur))
            {
                int target = Clamp(pwrCur + deltaPercent);
                if (TrySetPowerApi(target))
                {
                    _cachedHMon = hMon;
                    _cachedBackend = 4;
                    _cachedPercent = target;
                    _cachedAtMs = Environment.TickCount64;
                    newPercent = target;
                    return true;
                }
            }

            return false;
        }

        private static IntPtr GetTargetMonitor()
        {
            Native.POINT pt;
            if (!Native.GetCursorPos(out pt)) pt = new Native.POINT { X = 0, Y = 0 };
            return MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
        }

        private static bool TryGetDdc(IntPtr hMon, out uint min, out uint cur, out uint max)
        {
            min = 0; cur = 0; max = 100;
            if (hMon == IntPtr.Zero) return false;
            uint count;
            if (!GetNumberOfPhysicalMonitorsFromHMONITOR(hMon, out count) || count == 0) return false;
            var arr = new PHYSICAL_MONITOR[count];
            if (!GetPhysicalMonitorsFromHMONITOR(hMon, count, arr)) return false;
            try
            {
                for (int i = 0; i < count; i++)
                {
                    if (GetMonitorBrightness(arr[i].hPhysicalMonitor, out min, out cur, out max))
                        return true;
                }
                return false;
            }
            finally
            {
                DestroyPhysicalMonitors(count, arr);
            }
        }

        private static bool TrySetDdc(IntPtr hMon, uint rawValue)
        {
            if (hMon == IntPtr.Zero) return false;
            uint count;
            if (!GetNumberOfPhysicalMonitorsFromHMONITOR(hMon, out count) || count == 0) return false;
            var arr = new PHYSICAL_MONITOR[count];
            if (!GetPhysicalMonitorsFromHMONITOR(hMon, count, arr)) return false;
            try
            {
                bool any = false;
                for (int i = 0; i < count; i++)
                {
                    if (SetMonitorBrightness(arr[i].hPhysicalMonitor, rawValue)) any = true;
                }
                return any;
            }
            finally
            {
                DestroyPhysicalMonitors(count, arr);
            }
        }

        private static bool TryGetWmi(out int percent)
        {
            percent = -1;
            try
            {
                var locatorType = Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
                if (locatorType == null) return false;
                dynamic locator = Activator.CreateInstance(locatorType);
                dynamic svc = locator.ConnectServer(".", @"root\wmi");
                dynamic items = svc.ExecQuery("SELECT CurrentBrightness FROM WmiMonitorBrightness");
                foreach (dynamic item in items)
                {
                    percent = Convert.ToInt32(item.CurrentBrightness);
                    return true;
                }
            }
            catch { }
            return false;
        }

        private static bool TrySetWmi(int percent)
        {
            try
            {
                var locatorType = Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
                if (locatorType == null) return false;
                dynamic locator = Activator.CreateInstance(locatorType);
                dynamic svc = locator.ConnectServer(".", @"root\wmi");
                dynamic items = svc.ExecQuery("SELECT * FROM WmiMonitorBrightnessMethods");
                bool any = false;
                foreach (dynamic item in items)
                {
                    item.WmiSetBrightness(1, (byte)Clamp(percent));
                    any = true;
                }
                return any;
            }
            catch { return false; }
        }

        private static bool IsLaptopWithBattery(out bool onAc)
        {
            onAc = true;
            SYSTEM_POWER_STATUS sps;
            if (!GetSystemPowerStatus(out sps)) return false;
            onAc = sps.ACLineStatus != 0;
            // BatteryFlag == 128 表示无内置电池（台式机），避免台式机外接屏无 DDC/CI 时误报调光成功
            return sps.BatteryFlag != 128 && sps.BatteryFlag != 255;
        }

        private static bool TryGetLcdIoctl(out int percent)
        {
            percent = -1;
            try
            {
                using (var h = Native.CreateFileW(@"\\.\LCD", 0x80000000u | 0x40000000u, 0x1 | 0x2, IntPtr.Zero, 3, 0, IntPtr.Zero))
                {
                    if (h.IsInvalid) return false;
                    int sz = Marshal.SizeOf(typeof(DISPLAY_BRIGHTNESS));
                    IntPtr buf = Marshal.AllocHGlobal(sz);
                    try
                    {
                        int ret;
                        if (!DeviceIoControl(h, IOCTL_VIDEO_QUERY_DISPLAY_BRIGHTNESS, IntPtr.Zero, 0, buf, sz, out ret, IntPtr.Zero))
                            return false;
                        var db = (DISPLAY_BRIGHTNESS)Marshal.PtrToStructure(buf, typeof(DISPLAY_BRIGHTNESS));
                        bool onAc;
                        IsLaptopWithBattery(out onAc);
                        percent = Clamp(onAc ? db.ucACBrightness : db.ucDCBrightness);
                        return true;
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                }
            }
            catch { return false; }
        }

        private static bool TrySetLcdIoctl(int percent)
        {
            try
            {
                using (var h = Native.CreateFileW(@"\\.\LCD", 0x80000000u | 0x40000000u, 0x1 | 0x2, IntPtr.Zero, 3, 0, IntPtr.Zero))
                {
                    if (h.IsInvalid) return false;
                    byte val = (byte)Clamp(percent);
                    var db = new DISPLAY_BRIGHTNESS { ucDisplayPolicy = 3, ucACBrightness = val, ucDCBrightness = val };
                    int sz = Marshal.SizeOf(typeof(DISPLAY_BRIGHTNESS));
                    IntPtr buf = Marshal.AllocHGlobal(sz);
                    try
                    {
                        Marshal.StructureToPtr(db, buf, false);
                        int ret;
                        return DeviceIoControl(h, IOCTL_VIDEO_SET_DISPLAY_BRIGHTNESS, buf, sz, IntPtr.Zero, 0, out ret, IntPtr.Zero);
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                }
            }
            catch { return false; }
        }

        private static bool TryGetPowerApi(out int percent)
        {
            percent = -1;
            bool onAc;
            if (!IsLaptopWithBattery(out onAc)) return false;

            IntPtr ptr = IntPtr.Zero;
            try
            {
                if (PowerGetActiveScheme(IntPtr.Zero, out ptr) != 0 || ptr == IntPtr.Zero) return false;
                Guid scheme = (Guid)Marshal.PtrToStructure(ptr, typeof(Guid));
                Guid sub = GUID_VIDEO_SUBGROUP;
                Guid set = GUID_VIDEO_BRIGHTNESS;
                uint val;
                uint r = onAc
                    ? PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref set, out val)
                    : PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref set, out val);
                if (r != 0) return false;
                percent = Clamp((int)val);
                return true;
            }
            catch { return false; }
            finally { if (ptr != IntPtr.Zero) LocalFree(ptr); }
        }

        private static bool TrySetPowerApi(int percent)
        {
            bool onAc;
            if (!IsLaptopWithBattery(out onAc)) return false;

            IntPtr ptr = IntPtr.Zero;
            try
            {
                if (PowerGetActiveScheme(IntPtr.Zero, out ptr) != 0 || ptr == IntPtr.Zero) return false;
                Guid scheme = (Guid)Marshal.PtrToStructure(ptr, typeof(Guid));
                Guid sub = GUID_VIDEO_SUBGROUP;
                Guid set = GUID_VIDEO_BRIGHTNESS;
                uint val = (uint)Clamp(percent);
                uint r = onAc
                    ? PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref set, val)
                    : PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref set, val);
                if (r != 0) return false;
                return PowerSetActiveScheme(IntPtr.Zero, ref scheme) == 0;
            }
            catch { return false; }
            finally { if (ptr != IntPtr.Zero) LocalFree(ptr); }
        }

        private static int Clamp(int v)
        {
            if (v < 0) return 0;
            if (v > 100) return 100;
            return v;
        }
    }
}
