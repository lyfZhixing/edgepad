using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace EdgePad
{
    public sealed class Contact
    {
        public int Id;
        public double X;
        public double Y;
        public bool Confidence = true;
    }

    internal struct FingerSlot
    {
        public ushort LinkCollection;
        public byte ReportId;
    }

    /// <summary>
    /// Windows Precision Touchpad 帧组装器：
    /// 同时兼容 Parallel（单报告全触点）与 Hybrid/Serial（多份报告分片上报：首包 ContactCount=N，后续包 ContactCount=0）。
    /// </summary>
    internal sealed class ContactFrameAssembler
    {
        private const int HybridTimeoutMs = 30;
        private readonly Contact[] _pendingPool = new Contact[16];
        private readonly List<Contact> _pending = new List<Contact>(16);
        private readonly Contact[] _outPool = new Contact[16];
        private readonly List<Contact> _out = new List<Contact>(16);

        private int _pendingExpected;
        private int _pendingReceivedSlots;
        private bool _pendingHasScanTime;
        private uint _pendingScanTime;
        private long _pendingStartMs;

        public bool SawHybrid { get; private set; }

        public ContactFrameAssembler()
        {
            for (int i = 0; i < _pendingPool.Length; i++) _pendingPool[i] = new Contact();
            for (int i = 0; i < _outPool.Length; i++) _outPool[i] = new Contact();
        }

        public void Reset()
        {
            _pendingExpected = 0;
            _pendingReceivedSlots = 0;
            _pendingHasScanTime = false;
            _pendingScanTime = 0;
            _pendingStartMs = 0;
            _pending.Clear();
        }

        /// <summary>
        /// 喂入单份 HID Input Report 解析出的触点。
        /// 返回 true 表示已拼出完整逻辑帧，结果在 outContacts / outContactCount。
        /// </summary>
        public bool Push(
            List<Contact> parsed,
            int reportContactCount,
            int slotsInReport,
            bool hasScanTime,
            uint scanTime,
            long nowMs,
            out List<Contact> outContacts,
            out int outContactCount)
        {
            outContacts = null;
            outContactCount = 0;
            int n = parsed == null ? 0 : parsed.Count;
            if (slotsInReport < 1) slotsInReport = 1;

            // 设备没有 ContactCount Usage：每份报告直接视为完整帧
            if (reportContactCount < 0)
            {
                Reset();
                CopyToOut(parsed);
                outContacts = _out;
                outContactCount = _out.Count;
                return true;
            }

            // 首包（ContactCount > 0）：开启新逻辑帧
            if (reportContactCount > 0)
            {
                Reset();
                if (reportContactCount <= slotsInReport)
                {
                    // Parallel 模式，或 Hybrid 模式下的少指单包帧：立即输出，零延迟
                    CopyToOut(parsed);
                    outContacts = _out;
                    outContactCount = Math.Max(reportContactCount, _out.Count);
                    return true;
                }

                // Hybrid / Serial 模式：首包只含前 slotsInReport 个槽位，等待后续 cc==0 分片
                SawHybrid = true;
                _pendingExpected = reportContactCount;
                _pendingReceivedSlots = slotsInReport;
                _pendingHasScanTime = hasScanTime;
                _pendingScanTime = scanTime;
                _pendingStartMs = nowMs;
                MergeIntoPending(parsed);
                return false;
            }

            // 续包或抬手包（ContactCount == 0）
            if (_pendingExpected > 0)
            {
                bool stale = (nowMs - _pendingStartMs > HybridTimeoutMs)
                             || (hasScanTime && _pendingHasScanTime && scanTime != _pendingScanTime);
                if (!stale)
                {
                    MergeIntoPending(parsed);
                    _pendingReceivedSlots += slotsInReport;
                    if (_pendingReceivedSlots < _pendingExpected) return false;

                    int expected = _pendingExpected;
                    CopyToOut(_pending);
                    Reset();
                    outContacts = _out;
                    outContactCount = Math.Max(expected, _out.Count);
                    return true;
                }

                // 上一残帧已超时或 ScanTime 跳变：丢弃残帧，按普通 cc==0 处理当前包
                Reset();
            }

            // 普通 cc == 0：全抬手，或极少数不上报 ContactCount 的非标设备
            CopyToOut(parsed);
            outContacts = _out;
            outContactCount = _out.Count;
            return true;
        }

        private void MergeIntoPending(List<Contact> src)
        {
            if (src == null) return;
            for (int i = 0; i < src.Count; i++)
            {
                var s = src[i];
                bool updated = false;
                for (int j = 0; j < _pending.Count; j++)
                {
                    if (_pending[j].Id == s.Id)
                    {
                        _pending[j].X = s.X;
                        _pending[j].Y = s.Y;
                        _pending[j].Confidence = s.Confidence;
                        updated = true;
                        break;
                    }
                }
                if (!updated && _pending.Count < _pendingPool.Length)
                {
                    var dst = _pendingPool[_pending.Count];
                    dst.Id = s.Id;
                    dst.X = s.X;
                    dst.Y = s.Y;
                    dst.Confidence = s.Confidence;
                    _pending.Add(dst);
                }
            }
        }

        private void CopyToOut(List<Contact> src)
        {
            _out.Clear();
            if (src == null) return;
            int count = Math.Min(src.Count, _outPool.Length);
            for (int i = 0; i < count; i++)
            {
                var dst = _outPool[i];
                dst.Id = src[i].Id;
                dst.X = src[i].X;
                dst.Y = src[i].Y;
                dst.Confidence = src[i].Confidence;
                _out.Add(dst);
            }
        }
    }

    public sealed class TouchpadSource
    {
        private sealed class Dev
        {
            public string Path;
            public IntPtr Pp;
            public int MaxX = 1800;
            public int MaxY = 1275;
            public int Fingers = 5;
            public FingerSlot[] Slots = new FingerSlot[0];
            public bool HasReportIds;
            public bool HasContactCount;
            public ushort ContactCountLc;
            public bool HasScanTime;
            public ushort ScanTimeLc;
            public bool SawConfidence;
            public bool HybridLogged;
            public int ReportLen;
            public readonly ContactFrameAssembler Assembler = new ContactFrameAssembler();
        }

        private readonly Dictionary<string, Dev> _devs = new Dictionary<string, Dev>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _touchpadVidPids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<IntPtr, bool> _externalMouseCache = new Dictionary<IntPtr, bool>();
        private int _badFrames;

        // 热路径复用缓冲：这些以前每帧新建一次
        private readonly List<Contact> _buf = new List<Contact>(16);
        private readonly Contact[] _pool = new Contact[16];
        private readonly ushort[] _usages = new ushort[16];
        private readonly Dictionary<IntPtr, string> _pathCache = new Dictionary<IntPtr, string>();
        private IntPtr _rawBuf;
        private int _rawCap;
        private byte[] _report;

        public TouchpadSource()
        {
            for (int i = 0; i < _pool.Length; i++) _pool[i] = new Contact();
        }

        public int MaxX { get; private set; } = 1800;
        public int MaxY { get; private set; } = 1275;
        public int DeviceCount => _devs.Count;
        public string DeviceLabel { get; private set; } = "未找到精准触摸板";
        public string[] DevicePaths
        {
            get
            {
                var arr = new string[_devs.Count];
                int i = 0;
                foreach (var k in _devs.Keys) arr[i++] = k;
                return arr;
            }
        }

        public event Action<string> DeviceLog;

        private long _lastScanMs;

        public bool Initialize(out string message)
        {
            Rescan();
            if (_devs.Count == 0)
            {
                message = "没有找到精准触摸板（设备管理器里应出现 “HID-compliant touch pad”）";
                return false;
            }
            message = DeviceLabel + "，坐标范围 " + MaxX + " × " + MaxY;
            return true;
        }

        /// <summary>重新枚举 HID 设备，补上新出现/重连的精准触摸板。可反复调用（同步版，仅用于启动初始化/未知设备兜底）。</summary>
        public void Rescan()
        {
            _pathCache.Clear();
            _externalMouseCache.Clear();
            foreach (var path in Native.EnumHidPaths())
            {
                if (_devs.ContainsKey(path)) continue;
                var dev = TryOpenTouchpad(path);
                if (dev != null) ApplyNewDevice(dev);
            }
            RecomputeSummary();
        }

        // 后台重扫状态：0=空闲 1=扫描中（含等待界面线程应用结果）
        private int _scanBusy;
        private readonly object _scanGate = new object();
        private List<Dev> _pendingScanDevs;
        private double _pendingScanMs;

        /// <summary>
        /// 打开一条 HID 路径并判定是否为精准触摸板；是则返回带预解析数据的 Dev，否则释放资源返回 null。
        /// 纯静态：不读写实例状态，可安全在后台线程执行（枚举 HID + CreateFile 是重扫的主要耗时）。
        /// </summary>
        private static Dev TryOpenTouchpad(string path)
        {
            var h = Native.CreateFileW(path, 0, 0x1 | 0x2, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (h.IsInvalid) return null;

            IntPtr pp = IntPtr.Zero;
            if (!Native.HidD_GetPreparsedData(h, out pp)) { h.Dispose(); return null; }

            Native.HIDP_CAPS caps;
            if (Native.HidP_GetCaps(pp, out caps) != Native.HIDP_STATUS_SUCCESS)
            {
                Native.HidD_FreePreparsedData(pp);
                h.Dispose();
                return null;
            }
            h.Dispose();

            // 只要求是“精准触摸板”集合，不再假设 5 指/30 字节
            bool full = caps.UsagePage == 0x0D && caps.Usage == 0x05
                        && caps.InputReportByteLength >= 8
                        && caps.NumberInputValueCaps >= 3;
            if (!full)
            {
                Native.HidD_FreePreparsedData(pp);
                return null;
            }

            var dev = new Dev { Path = path, Pp = pp, ReportLen = caps.InputReportByteLength };
            try
            {
                ReadRanges(pp, caps, dev);
                return dev;
            }
            catch
            {
                Native.HidD_FreePreparsedData(pp);
                return null;
            }
        }

        /// <summary>把新发现的设备登记进实例字典并发出日志（必须在界面线程调用）。</summary>
        private void ApplyNewDevice(Dev dev)
        {
            _devs[dev.Path] = dev;
            string vp = ExtractVidPid(dev.Path);
            if (!string.IsNullOrEmpty(vp)) _touchpadVidPids.Add(vp);

            var log = DeviceLog;
            if (log != null)
                log("新增触摸板 " + ShortPath(dev.Path) + " 量程 " + dev.MaxX + "×" + dev.MaxY
                    + " 槽位=" + FormatSlots(dev.Slots)
                    + " 报长=" + dev.ReportLen);
        }

        private void RecomputeSummary()
        {
            int maxX = 0, maxY = 0;
            foreach (var kv in _devs)
            {
                if (kv.Value.MaxX > maxX) maxX = kv.Value.MaxX;
                if (kv.Value.MaxY > maxY) maxY = kv.Value.MaxY;
            }
            if (_devs.Count > 0)
            {
                MaxX = maxX > 0 ? maxX : 1800;
                MaxY = maxY > 0 ? maxY : 1275;
            }
            DeviceLabel = _devs.Count + " 个精准触摸板集合";
        }

        /// <summary>
        /// 后台重扫 HID（不阻塞界面线程）：枚举 HID 路径、CreateFile 与预解析全部在线程池完成
        /// （同步重扫实测 12~43ms，放在界面线程上每 3 秒就会卡一下界面）。
        /// 完成后回调 onCompleted（在线程池线程上触发），调用方负责切回界面线程调用 <see cref="ApplyPendingScan"/>。
        /// 上一次后台扫描尚未结束时返回 false。
        /// </summary>
        public bool StartBackgroundRescan(Action onCompleted)
        {
            if (Interlocked.CompareExchange(ref _scanBusy, 1, 0) != 0) return false;

            // 快照已有路径（调用方在界面线程），后台只读这份副本，不碰实例字典
            var existing = new HashSet<string>(_devs.Keys, StringComparer.OrdinalIgnoreCase);
            Task.Run(() =>
            {
                var found = new List<Dev>();
                long t0 = Stopwatch.GetTimestamp();
                try
                {
                    foreach (var path in Native.EnumHidPaths())
                    {
                        if (!existing.Add(path)) continue;
                        var dev = TryOpenTouchpad(path);
                        if (dev != null) found.Add(dev);
                    }
                }
                catch { }
                double ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
                if (onCompleted == null)
                {
                    foreach (var dev in found)
                        try { Native.HidD_FreePreparsedData(dev.Pp); } catch { }
                    Interlocked.Exchange(ref _scanBusy, 0);
                    return;
                }
                lock (_scanGate)
                {
                    if (_pendingScanDevs != null)
                    {
                        foreach (var old in _pendingScanDevs)
                            try { Native.HidD_FreePreparsedData(old.Pp); } catch { }
                    }
                    _pendingScanDevs = found;
                    _pendingScanMs = ms;
                }
                try
                {
                    onCompleted();
                }
                catch
                {
                    // 回调异常（如窗口已关闭）：释放未消费句柄并复位 _scanBusy，防止永久锁死
                    List<Dev> orphan;
                    lock (_scanGate)
                    {
                        orphan = _pendingScanDevs;
                        _pendingScanDevs = null;
                    }
                    if (orphan != null)
                        foreach (var dev in orphan)
                            try { Native.HidD_FreePreparsedData(dev.Pp); } catch { }
                    Interlocked.Exchange(ref _scanBusy, 0);
                }
            });
            return true;
        }

        /// <summary>释放所有 HID 预解析数据与非托管缓冲区。</summary>
        public void Dispose()
        {
            List<Dev> pending;
            lock (_scanGate)
            {
                pending = _pendingScanDevs;
                _pendingScanDevs = null;
            }
            if (pending != null)
            {
                foreach (var dev in pending)
                    try { Native.HidD_FreePreparsedData(dev.Pp); } catch { }
            }
            foreach (var kv in _devs)
                try { Native.HidD_FreePreparsedData(kv.Value.Pp); } catch { }
            _devs.Clear();
            if (_rawBuf != IntPtr.Zero)
            {
                try { Marshal.FreeHGlobal(_rawBuf); } catch { }
                _rawBuf = IntPtr.Zero;
                _rawCap = 0;
            }
            Interlocked.Exchange(ref _scanBusy, 0);
        }

        /// <summary>在界面线程应用后台重扫结果，返回本次后台扫描耗时（毫秒）。</summary>
        public double ApplyPendingScan()
        {
            List<Dev> found;
            double ms;
            lock (_scanGate)
            {
                found = _pendingScanDevs;
                ms = _pendingScanMs;
                _pendingScanDevs = null;
            }
            _pathCache.Clear();
            _externalMouseCache.Clear();
            if (found != null)
            {
                foreach (var dev in found)
                {
                    if (_devs.ContainsKey(dev.Path))
                    {
                        Native.HidD_FreePreparsedData(dev.Pp);   // 期间已被同步重扫登记过，释放重复打开的预解析数据
                        continue;
                    }
                    ApplyNewDevice(dev);
                }
            }
            RecomputeSummary();
            Interlocked.Exchange(ref _scanBusy, 0);
            return ms;
        }

        private static string FormatSlots(FingerSlot[] slots)
        {
            if (slots == null || slots.Length == 0) return "[]";
            var sb = new StringBuilder("[");
            for (int i = 0; i < slots.Length; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(slots[i].LinkCollection);
                if (slots[i].ReportId != 0) sb.Append("(r").Append(slots[i].ReportId).Append(')');
            }
            sb.Append(']');
            return sb.ToString();
        }

        private static string ShortPath(string path)
        {
            int i = path.IndexOf("hid#", StringComparison.OrdinalIgnoreCase);
            if (i < 0) return path;
            string s = path.Substring(i + 4);
            int j = s.IndexOf("#{", StringComparison.Ordinal);
            if (j > 0) s = s.Substring(0, j);
            return s;
        }

        private static string TryVid(string path)
        {
            int i = path.IndexOf("vid_", StringComparison.OrdinalIgnoreCase);
            if (i < 0 || i + 8 > path.Length) return "????";
            return path.Substring(i + 4, 4).ToUpperInvariant();
        }

        private static void ReadRanges(IntPtr pp, Native.HIDP_CAPS caps, Dev dev)
        {
            ushort nv = caps.NumberInputValueCaps;
            if (nv == 0)
            {
                dev.Slots = DefaultSlots(5);
                dev.Fingers = dev.Slots.Length;
                return;
            }
            byte[] buf = new byte[72 * nv];
            ushort got = nv;
            if (Native.HidP_GetValueCaps(0, buf, ref got, pp) != Native.HIDP_STATUS_SUCCESS)
            {
                dev.Slots = DefaultSlots(5);
                dev.Fingers = dev.Slots.Length;
                return;
            }

            int maxX, maxY;
            bool hasReportIds, hasCc, hasScanTime;
            ushort ccLc, scanTimeLc;
            var slots = ParseValueCaps(buf, got, out maxX, out maxY, out hasReportIds, out hasCc, out ccLc, out hasScanTime, out scanTimeLc);
            if (maxX > 0) dev.MaxX = maxX;
            if (maxY > 0) dev.MaxY = maxY;
            dev.Slots = slots.Length > 0 ? slots : DefaultSlots(5);
            dev.Fingers = dev.Slots.Length;
            dev.HasReportIds = hasReportIds;
            dev.HasContactCount = hasCc;
            dev.ContactCountLc = ccLc;
            dev.HasScanTime = hasScanTime;
            dev.ScanTimeLc = scanTimeLc;
        }

        private static FingerSlot[] DefaultSlots(int n)
        {
            var arr = new FingerSlot[n];
            for (int i = 0; i < n; i++) arr[i] = new FingerSlot { LinkCollection = (ushort)(i + 1), ReportId = 0 };
            return arr;
        }

        /// <summary>
        /// 解析 HIDP_VALUE_CAPS 数组（每项 72 字节）：提取真实 Finger LinkCollection 与 ReportID，
        /// 不再假设触点槽位一定是连续的 1..N（ELAN 等触控板的 Finger Collection 编号常有偏移或含多 ReportID）。
        /// </summary>
        internal static FingerSlot[] ParseValueCaps(
            byte[] buf, int count,
            out int maxX, out int maxY,
            out bool hasReportIds,
            out bool hasContactCount, out ushort contactCountLc,
            out bool hasScanTime, out ushort scanTimeLc)
        {
            maxX = 0;
            maxY = 0;
            hasReportIds = false;
            hasContactCount = false;
            contactCountLc = 0;
            hasScanTime = false;
            scanTimeLc = 0;

            var byCid = new List<FingerSlot>();
            var byX = new List<FingerSlot>();

            for (int k = 0; k < count; k++)
            {
                int o = k * 72;
                if (o + 72 > buf.Length) break;
                if (buf[o + 12] != 0) continue;              // isRange
                ushort up = BitConverter.ToUInt16(buf, o);
                byte rid = buf[o + 2];
                ushort lc = BitConverter.ToUInt16(buf, o + 6);
                ushort usage = BitConverter.ToUInt16(buf, o + 56);
                int lmax = BitConverter.ToInt32(buf, o + 44);

                if (up == 0x0001 && usage == 0x0030)
                {
                    if (lmax > maxX) maxX = lmax;
                    AddSlotUnique(byX, lc, rid);
                }
                if (up == 0x0001 && usage == 0x0031 && lmax > maxY) maxY = lmax;
                if (up == 0x000D && usage == 0x0051) AddSlotUnique(byCid, lc, rid);   // Contact Identifier
                if (up == 0x000D && usage == 0x0054) { hasContactCount = true; contactCountLc = lc; }
                if (up == 0x000D && usage == 0x0056) { hasScanTime = true; scanTimeLc = lc; }
            }

            var chosen = byCid.Count > 0 ? byCid : byX;
            chosen.Sort((a, b) =>
            {
                int c = a.ReportId.CompareTo(b.ReportId);
                return c != 0 ? c : a.LinkCollection.CompareTo(b.LinkCollection);
            });
            if (chosen.Count > 10) chosen.RemoveRange(10, chosen.Count - 10);

            for (int i = 0; i < chosen.Count; i++)
                if (chosen[i].ReportId != 0) { hasReportIds = true; break; }

            return chosen.ToArray();
        }

        private static void AddSlotUnique(List<FingerSlot> list, ushort lc, byte rid)
        {
            for (int i = 0; i < list.Count; i++)
                if (list[i].LinkCollection == lc && list[i].ReportId == rid) return;
            list.Add(new FingerSlot { LinkCollection = lc, ReportId = rid });
        }

        public bool Register(IntPtr hwnd)
        {
            // 0x0D/0x05 触控板；0x01/0x06 键盘（打字防误触）；0x01/0x02 鼠标（用于在全屏触控模式下识别并放行外接物理鼠标）
            var rid = new Native.RAWINPUTDEVICE[3];
            rid[0].usUsagePage = 0x0D;
            rid[0].usUsage = 0x05;
            rid[0].dwFlags = 0x00000100;   // RIDEV_INPUTSINK
            rid[0].hwndTarget = hwnd;

            rid[1].usUsagePage = 0x01;
            rid[1].usUsage = 0x06;
            rid[1].dwFlags = 0x00000100;
            rid[1].hwndTarget = hwnd;

            rid[2].usUsagePage = 0x01;
            rid[2].usUsage = 0x02;
            rid[2].dwFlags = 0x00000100;
            rid[2].hwndTarget = hwnd;

            return Native.RegisterRawInputDevices(rid, 3, (uint)Marshal.SizeOf(typeof(Native.RAWINPUTDEVICE)));
        }

        /// <summary>
        /// 伪触点判定：坐标位全 0 或全 1 时，解出来的值正好是板的两个角
        /// （0 或量程上限），真手指不会同时贴着两条边。这种帧会凭空触发边缘手势。
        /// </summary>
        public static bool IsPhantom(uint x, uint y, int maxX, int maxY)
        {
            return (x == 0 || x >= maxX) && (y == 0 || y >= maxY);
        }

        /// <summary>提取设备路径中的 VID_xxxx&amp;PID_yyyy 片段（大写，提取不到返回 null）。</summary>
        internal static string ExtractVidPid(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            int v = path.IndexOf("vid_", StringComparison.OrdinalIgnoreCase);
            if (v < 0 || v + 8 > path.Length) return null;
            int p = path.IndexOf("pid_", v, StringComparison.OrdinalIgnoreCase);
            if (p < 0 || p + 8 > path.Length) return null;
            return (path.Substring(v, 8) + "&" + path.Substring(p, 8)).ToUpperInvariant();
        }

        /// <summary>
        /// 判定一条 RIM_TYPEMOUSE 报文是否来自真正的外接物理鼠标（而非触控板驱动合成/虚拟/触摸提升鼠标）。
        /// 精密触控板驱动合成的鼠标报文往往也带非零 hDevice，若误放行会导致全屏触控模式下原生光标与 PT_TOUCH 互相拉扯抖动。
        /// </summary>
        internal static bool IsExternalPhysicalMouse(
            IntPtr hDevice,
            string mousePath,
            ushort rawMouseFlags,
            uint rawMouseExtraInfo,
            IEnumerable<string> touchpadVidPids)
        {
            if (hDevice == IntPtr.Zero) return false;
            // MOUSE_MOVE_ABSOLUTE (0x01)：绝对定位设备/虚拟注入，不是普通物理鼠标
            if ((rawMouseFlags & 0x0001) != 0) return false;
            // MI_WP_SIGNATURE (0xFF515700)：由触屏/笔/精密触控板提升而来的合成鼠标事件
            if ((rawMouseExtraInfo & 0xFFFFFF00u) == 0xFF515700u) return false;
            if (string.IsNullOrEmpty(mousePath)) return false;

            // 虚拟根设备、远程桌面鼠标、内置 ACPI/PS2 触控板接口（如 PNP0F13）均非外接物理鼠标
            if (mousePath.IndexOf("ROOT#", StringComparison.OrdinalIgnoreCase) >= 0
                || mousePath.IndexOf("RDP_MOU", StringComparison.OrdinalIgnoreCase) >= 0
                || mousePath.IndexOf("ACPI#", StringComparison.OrdinalIgnoreCase) >= 0
                || mousePath.IndexOf("PNP0F13", StringComparison.OrdinalIgnoreCase) >= 0)
                return false;

            // 与已登记的精密触控板共享同一 VID&PID（触控板自身暴露的 HID 鼠标集合）
            string vp = ExtractVidPid(mousePath);
            if (!string.IsNullOrEmpty(vp) && touchpadVidPids != null)
            {
                foreach (var tvp in touchpadVidPids)
                {
                    if (string.Equals(vp, tvp, StringComparison.OrdinalIgnoreCase))
                        return false;
                }
            }
            return true;
        }

        private bool IsExternalMouseDevice(IntPtr hDevice, ushort rawMouseFlags, uint rawMouseExtraInfo)
        {
            if (hDevice == IntPtr.Zero) return false;
            if ((rawMouseFlags & 0x0001) != 0) return false;
            if ((rawMouseExtraInfo & 0xFFFFFF00u) == 0xFF515700u) return false;

            bool cached;
            if (_externalMouseCache.TryGetValue(hDevice, out cached)) return cached;

            string path = PathOfDevice(hDevice);
            bool ok = IsExternalPhysicalMouse(hDevice, path, 0, 0, _touchpadVidPids);
            if (_externalMouseCache.Count > 32) _externalMouseCache.Clear();
            _externalMouseCache[hDevice] = ok;
            return ok;
        }

        /// <summary>
        /// 判定一条 RIM_TYPEKEYBOARD 报文是否来自物理硬件键盘。
        /// SendInput / keybd_event 注入的合成按键其 hDevice 恒为 IntPtr.Zero，
        /// 必须排除，否则左边缘调音量（VolumeUp/VolumeDown）等按键类手势会触发自身的 TypingGuard，
        /// 立刻 Reset() 解除光标冻结并暂停手势 400ms。
        /// </summary>
        internal static bool IsPhysicalKeyboardInput(IntPtr hDevice)
        {
            return hDevice != IntPtr.Zero;
        }

        /// <summary>
        /// 读取一条 WM_INPUT 消息中携带的全部 HID 报告（支持 RAWHID.dwCount &gt; 1 批处理及 Hybrid 分帧拼包）。
        /// 每拼出一条完整触控板帧就回调 onFrame；返回本次产出的完整帧数。
        /// 若该 WM_INPUT 来自物理键盘（RIM_TYPEKEYBOARD 且 hDevice != 0），isKeyboard 为 true。
        /// </summary>
        public int ReadReports(IntPtr lParam, Action<List<Contact>, int, int, int> onFrame, out bool isKeyboard)
        {
            isKeyboard = false;

            uint hdrSz = (uint)Marshal.SizeOf(typeof(Native.RAWINPUTHEADER));
            uint size = 0;
            Native.GetRawInputData(lParam, 0x10000003, IntPtr.Zero, ref size, hdrSz);
            if (size == 0) return 0;

            // 原生缓冲复用：每帧 AllocHGlobal/FreeHGlobal 都是 125 次/秒的堆分配
            if (_rawCap < (int)size)
            {
                if (_rawBuf != IntPtr.Zero) Marshal.FreeHGlobal(_rawBuf);
                _rawCap = (int)size + 64;
                _rawBuf = Marshal.AllocHGlobal(_rawCap);
            }
            IntPtr buf = _rawBuf;

            if (Native.GetRawInputData(lParam, 0x10000003, buf, ref size, hdrSz) != size) return 0;
            var hdr = (Native.RAWINPUTHEADER)Marshal.PtrToStructure(buf, typeof(Native.RAWINPUTHEADER));
            if (hdr.dwType == 0)
            {
                // RIM_TYPEMOUSE：常驻识别真正的外接物理鼠标并放行（排除触控板自身合成鼠标与触摸提升事件），
                // 确保实体鼠标优先级始终高于防误触区指针冻结、全屏触控与其他光标拦截窗口
                if (hdr.hDevice != IntPtr.Zero && size >= hdrSz + (uint)Marshal.SizeOf(typeof(Native.RAWMOUSE)))
                {
                    IntPtr rmPtr = new IntPtr(buf.ToInt64() + hdrSz);
                    ushort usFlags = (ushort)Marshal.ReadInt16(rmPtr, 0);
                    uint ulExtraInfo = (uint)Marshal.ReadInt32(rmPtr, 20);
                    if (IsExternalMouseDevice(hdr.hDevice, usFlags, ulExtraInfo))
                        ClickSuppressor.NotifyExternalMouse(Environment.TickCount64);
                }
                return 0;
            }
            if (hdr.dwType == 1)
            {
                if (IsPhysicalKeyboardInput(hdr.hDevice)) isKeyboard = true;
                return 0;
            }    // RIM_TYPEKEYBOARD（仅物理键盘触发打字防误触，忽略 SendInput 合成按键）
            if (hdr.dwType != 2) return 0;                           // RIM_TYPEHID

            var hid = (Native.RAWHID)Marshal.PtrToStructure(new IntPtr(buf.ToInt64() + hdrSz), typeof(Native.RAWHID));
            int off = (int)hdrSz + Marshal.SizeOf(typeof(Native.RAWHID));
            int len = (int)hid.dwSizeHid;
            int count = (int)hid.dwCount;
            if (len <= 0 || count <= 0) return 0;

            string path = PathOfDevice(hdr.hDevice);
            if (path == null) return 0;

            Dev dev;
            if (!_devs.TryGetValue(path, out dev))
            {
                // 报文来自一台没登记的设备：说明设备被重新枚举过，现场补扫描（限流 300ms）
                long scanNow = Environment.TickCount64;
                if (scanNow - _lastScanMs < 300) return 0;
                _lastScanMs = scanNow;
                Rescan();
                if (!_devs.TryGetValue(path, out dev)) return 0;
            }

            if (_report == null || _report.Length < len) _report = new byte[len];
            byte[] data = _report;
            long nowMs = Environment.TickCount64;
            int emitted = 0;

            for (int r = 0; r < count; r++)
            {
                int reportOff = off + r * len;
                if (reportOff + len > (int)size) break;
                Marshal.Copy(new IntPtr(buf.ToInt64() + reportOff), data, 0, len);

                byte rid = data[0];
                int slotsInReport = 0;
                var list = _buf;
                list.Clear();
                int poolIdx = 0;

                for (int s = 0; s < dev.Slots.Length; s++)
                {
                    var slot = dev.Slots[s];
                    if (dev.HasReportIds && slot.ReportId != 0 && slot.ReportId != rid) continue;
                    slotsInReport++;

                    ushort lc = slot.LinkCollection;
                    uint ulen = 16;
                    bool tip = false;
                    bool conf = false;
                    if (Native.HidP_GetUsages(0, 0x0D, lc, _usages, ref ulen, dev.Pp, data, (uint)len) == Native.HIDP_STATUS_SUCCESS)
                    {
                        for (uint i = 0; i < ulen; i++)
                        {
                            if (_usages[i] == 0x42) tip = true;
                            else if (_usages[i] == 0x47) { conf = true; dev.SawConfidence = true; }
                        }
                    }
                    if (!tip) continue;

                    uint cid = lc, x = 0, y = 0;
                    Native.HidP_GetUsageValue(0, 0x0D, lc, 0x51, out cid, dev.Pp, data, (uint)len);
                    Native.HidP_GetUsageValue(0, 0x01, lc, 0x30, out x, dev.Pp, data, (uint)len);
                    Native.HidP_GetUsageValue(0, 0x01, lc, 0x31, out y, dev.Pp, data, (uint)len);

                    // 伪帧：坐标位全 0 或全 1 时会解成“正好贴着板的两个角”，
                    // 真手指几乎不可能同时撞在两条边上。这种触点会凭空触发边缘手势（实测会误触音量/静音）。
                    if (IsPhantom(x, y, dev.MaxX, dev.MaxY))
                    {
                        if (_badFrames < 20)
                        {
                            _badFrames++;
                            if (DeviceLog != null)
                                DeviceLog("丢弃伪触点 (" + x + "," + y + ") 槽位 " + lc + " 共 " + _badFrames + " 次");
                        }
                        continue;
                    }

                    if (poolIdx < _pool.Length)
                    {
                        var c = _pool[poolIdx++];
                        c.Id = (int)cid;
                        c.X = x;
                        c.Y = y;
                        c.Confidence = !dev.SawConfidence || conf;
                        list.Add(c);
                    }
                }

                // 该 ReportID 下没有任何触点槽位（同集合内的非触点辅助报告），直接跳过
                if (slotsInReport == 0) continue;

                int reportCc = -1;
                if (dev.HasContactCount)
                {
                    uint ccVal = 0;
                    if (Native.HidP_GetUsageValue(0, 0x0D, dev.ContactCountLc, 0x54, out ccVal, dev.Pp, data, (uint)len) == Native.HIDP_STATUS_SUCCESS)
                        reportCc = (int)ccVal;
                }

                bool hasScan = false;
                uint scanTime = 0;
                if (dev.HasScanTime)
                    hasScan = Native.HidP_GetUsageValue(0, 0x0D, dev.ScanTimeLc, 0x56, out scanTime, dev.Pp, data, (uint)len) == Native.HIDP_STATUS_SUCCESS;

                List<Contact> frame;
                int frameCc;
                if (dev.Assembler.Push(list, reportCc, slotsInReport, hasScan, scanTime, nowMs, out frame, out frameCc))
                {
                    if (dev.Assembler.SawHybrid && !dev.HybridLogged)
                    {
                        dev.HybridLogged = true;
                        if (DeviceLog != null)
                            DeviceLog("检测到混合分帧模式（Hybrid Mode）：单包槽位=" + slotsInReport + "，已启用多指拼包");
                    }
                    emitted++;
                    if (onFrame != null) onFrame(frame, frameCc, dev.MaxX, dev.MaxY);
                }
            }

            return emitted;
        }

        /// <summary>设备路径查一次就缓存：GetRawInputDeviceInfoW 每次都要走注册表，125Hz 上不便宜。</summary>
        private string PathOfDevice(IntPtr h)
        {
            string p;
            if (_pathCache.TryGetValue(h, out p)) return p;
            p = PathOf(h);
            if (p == null) return null;
            if (_pathCache.Count > 16) _pathCache.Clear();
            _pathCache[h] = p;
            return p;
        }

        private static string PathOf(IntPtr h)
        {
            uint sz = 0;
            Native.GetRawInputDeviceInfoW(h, 0x20000007, null, ref sz);
            if (sz == 0) return null;
            var sb = new StringBuilder((int)sz + 2);
            uint s2 = sz;
            if (Native.GetRawInputDeviceInfoW(h, 0x20000007, sb, ref s2) <= 0) return null;
            return sb.ToString();
        }
    }
}
