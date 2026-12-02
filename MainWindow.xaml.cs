using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace EdgePad
{
    public partial class MainWindow : Window
    {
        private readonly TouchpadSource _source = new TouchpadSource();
        private readonly Engine _engine = new Engine();
        private HwndSource _hwnd;
        private readonly Stopwatch _sw = Stopwatch.StartNew();
        private readonly DispatcherTimer _ui;
        private int _reports;
        private int _reportsAtTick;
        private long _tickAt;
        private List<Contact> _contacts = new List<Contact>();
        private MiniWindow _mini;
        private bool _startMini;
        private double _lastRate;
        private readonly double[] _gapRing = new double[256];
        private readonly double[] _procRing = new double[256];
        private int _gapIdx, _gapCount, _procIdx, _procCount;
        private long _lastReportTicks;
        private double _gapP50, _procP50, _procP99;
        private string _tab = "edge";
        private bool _applying;
        private bool _dirty;
        private StrokeRecorder _recorder;   // 非空 = 正在录手势，原始触点直送画板
        private int _curMaxX = 1800;
        private int _curMaxY = 1275;
        private long _lastReportMs;
        private long _lastRescanMs;
        private long _lastBatteryPollMs;
        private bool _batteryPolling;
        private BatteryInfo _battery;
        private CursorMagnifier _magnifier;
        private Tray _tray;
        private bool _startHidden;
        private bool _reallyExit;
        private bool _trayTipShown;
        private bool _exiting;
        private int _maxContacts, _maxContactCount, _mismatchLogged;

        public MainWindow()
        {
            InitializeComponent();

            foreach (var a in Environment.GetCommandLineArgs())
            {
                if (a == "--mini") _startMini = true;
                if (a == "--tray") _startHidden = true;
            }

            _engine.S = Settings.Load();
            _engine.Fired += OnActionFired;
            Autostart.SyncIfEnabled();
            _engine.Notify += OnNotify;
            _engine.Trace += LogTrace;
            Brightness.Changed += OnBrightnessChanged;
            ClickSuppressor.Log += LogTrace;
            ClickSuppressor.EnsureInstalled();   // 钩子线程提前起好（不阻塞）：装到界面线程上会让全系统鼠标跟着界面重绘卡
            _magnifier = new CursorMagnifier(Dispatcher);
            LogTrace("== EdgePad 启动 ==");

            ApplySettings();
            TabEdge.Click += (s, e) => SetTab("edge");
            TabTap.Click += (s, e) => SetTab("tap");
            TabPad.Click += (s, e) => SetTab("pad");
            SetTab(_engine.S.LastTab == "pad" ? "pad" : _engine.S.LastTab == "tap" ? "tap" : "edge");

            // 定时器间隔自适应：有报文时 33ms（点阵图 30fps，跟手），空闲时 100ms。
            // 空闲时 3 倍的空转没有实测收益（CPU 差异被人手操作淹没），但少 2/3 的唤醒没坏处。
            _ui = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            _ui.Tick += OnTick;
            _ui.Start();

            SourceInitialized += (s, e) => InitHid();

            ChkEnabled.Checked += OnEnabledChanged;
            ChkEnabled.Unchecked += OnEnabledChanged;
            ChkFreeze.Checked += OnFreezeChanged;
            ChkFreeze.Unchecked += OnFreezeChanged;
            ChkSnap.Checked += OnSnapChanged;
            ChkSnap.Unchecked += OnSnapChanged;
            ChkPalm.Checked += OnPalmChanged;
            ChkPalm.Unchecked += OnPalmChanged;
            ChkNoClick.Checked += OnNoClickChanged;
            ChkNoClick.Unchecked += OnNoClickChanged;
            ChkShakeCursor.Checked += OnShakeCursorChanged;
            ChkShakeCursor.Unchecked += OnShakeCursorChanged;
            ChkHud.Checked += OnHudChanged;
            ChkHud.Unchecked += OnHudChanged;
            ChkSound.Checked += OnSoundChanged;
            ChkSound.Unchecked += OnSoundChanged;
            ChkClick.Checked += OnClickSoundChanged;
            ChkClick.Unchecked += OnClickSoundChanged;
            ChkSoundTest.Click += (s, e) =>
            {
                ChkSoundTest.IsChecked = false;
                // 依次试听三种点击音：单击 → 双击 → 右键
                SoundFx.ClickLeft();
                var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
                int step = 0;
                t.Tick += (s2, e2) =>
                {
                    step++;
                    if (step == 1) SoundFx.ClickDouble();
                    else if (step == 2) SoundFx.ClickRight();
                    else t.Stop();
                };
                t.Start();
            };
            BtnReset.Click += OnReset;
            BtnFloat.Click += (s, e) => ToggleMini();
            ContentRendered += (s, e) =>
            {
                if (_startMini) ToggleMini();
                if (_startHidden) { HideToTray(false); _startHidden = false; }
            };
            BtnClear.Click += (s, e) => Pad.ClearTrails();

            ChkTray.Checked += OnTraySettingChanged;
            ChkTray.Unchecked += OnTraySettingChanged;
            ChkStartup.Checked += OnStartupChanged;
            ChkStartup.Unchecked += OnStartupChanged;

            StateChanged += OnStateChanged;
            Closing += OnClosing;

            if (_startHidden) { ShowInTaskbar = false; WindowState = WindowState.Minimized; }
            BuildTray();
        }

        private void InitHid()
        {
            var helper = new WindowInteropHelper(this);
            _hwnd = HwndSource.FromHwnd(helper.Handle);
            if (_hwnd != null) _hwnd.AddHook(WndProc);

            int dark = 1;
            Native.DwmSetWindowAttribute(helper.Handle, 20, ref dark, 4);
            Native.DwmSetWindowAttribute(helper.Handle, 19, ref dark, 4);

            _source.DeviceLog += LogTrace;
            UiPing.Log += LogTrace;
            UiPing.Start(helper.Handle);   // 界面线程卡顿探针（量界面对后台消息的响应延迟）

            string msg;
            bool ok = _source.Initialize(out msg);

            // 无论当前有没有设备都注册：设备随时可能插上/唤醒/重新枚举
            _source.Register(helper.Handle);

            UpdateDeviceStatus(ok, msg);
            TxtStatus.Text = ok
                ? "就绪 —— 在触控板边缘滑动试试（上边缘左右滑可调屏幕亮度）"
                : msg + "。普通鼠标、老式 Synaptics/Elan（PS/2）触控板都不支持。";
            Pad.PadAspect = (double)_source.MaxX / Math.Max(1, _source.MaxY);
            _curMaxX = _source.MaxX;
            _curMaxY = _source.MaxY;
            if (ok) PollBatteryAsync();
        }

        private void PollBatteryAsync()
        {
            if (_batteryPolling || _source.DeviceCount == 0) return;
            _batteryPolling = true;
            _lastBatteryPollMs = Environment.TickCount64;
            string[] paths = _source.DevicePaths;
            Task.Run(() =>
            {
                BatteryInfo info = null;
                try { TouchpadBattery.TryQuery(paths, out info); }
                catch { info = null; }
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _batteryPolling = false;
                    ApplyBattery(info);
                }));
            });
        }

        private void ApplyBattery(BatteryInfo info)
        {
            _battery = info;
            if (_tray != null) _tray.SetBattery(info);
            if (info == null)
            {
                BatteryPill.Visibility = Visibility.Collapsed;
                return;
            }
            int pct = Math.Max(0, Math.Min(100, info.Percent));
            BatteryFill.Width = Math.Max(1.5, 12.6 * pct / 100.0);
            BatteryFill.Background = pct <= 15
                ? new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71))
                : pct <= 30
                    ? new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B))
                    : (Brush)FindResource("Ok");
            TxtBattery.Text = (info.Charging ? "⚡ " : "") + pct + "%";
            BatteryPill.ToolTip = "无线触摸板电量：" + pct + "%"
                                + (info.Charging ? "（充电中）" : "")
                                + " · 来源 " + info.Source;
            BatteryPill.Visibility = Visibility.Visible;
        }

        private void UpdateDeviceStatus(bool connected, string detail)
        {
            TxtDev.Text = connected ? detail : "未找到精准触摸板";
            if (connected)
            {
                DotDevice.Fill = (Brush)FindResource("Ok");
                TxtDevPill.Text = "已连接 · " + _source.MaxX + " × " + _source.MaxY;
                TxtDevPill.Foreground = (Brush)FindResource("Text");
            }
            else
            {
                DotDevice.Fill = (Brush)FindResource("Dim");
                TxtDevPill.Text = "未检测到精准触摸板";
                TxtDevPill.Foreground = (Brush)FindResource("Dim");
            }
        }

        private void OnBrightnessChanged(int level, bool ok)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => OnBrightnessChanged(level, ok)));
                return;
            }
            if (ok && level >= 0) Toast.ShowProgress("屏幕亮度", level);
            else Toast.Show("亮度调节不可用", "当前显示器未开启 DDC/CI 或不支持软件调光");
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg == UiPing.WM_PING)
            {
                UiPing.OnPingHandled();
                handled = true;
                return IntPtr.Zero;
            }

            if (msg == 0x00FF)
            {
                long t0 = Stopwatch.GetTimestamp();
                List<Contact> cs;
                int cc, mx, my;
                bool hid;
                if (_source.TryRead(l, out cs, out cc, out mx, out my, out hid))
                {
                    _reports++;
                    _dirty = true;
                    if (_ui != null && _ui.Interval.TotalMilliseconds > 40) _ui.Interval = TimeSpan.FromMilliseconds(33);
                    _lastReportMs = Environment.TickCount64;

                    // 诊断：记录触点峰值，用来判断设备到底能不能上报 5 指
                    if (_contacts.Count > _maxContacts || cc > _maxContactCount)
                    {
                        if (_contacts.Count > _maxContacts) _maxContacts = _contacts.Count;
                        if (cc > _maxContactCount) _maxContactCount = cc;
                        LogTrace("触点峰值 触点数=" + _maxContacts + " ContactCount=" + _maxContactCount);
                    }

                    // 诊断：ContactCount 与解出的触点数不一致，说明某个指槽没解出来
                    if (_contacts.Count >= 2 && cc != _contacts.Count && _mismatchLogged < 30)
                    {
                        _mismatchLogged++;
                        LogTrace("触点不一致 解出=" + _contacts.Count + " ContactCount=" + cc);
                    }
                    _contacts = cs ?? new List<Contact>();
                    _curMaxX = mx;
                    _curMaxY = my;
                    // 录制画板打开期间：原始触点直送画板，手势引擎暂停
                    // （否则画到一半可能触发双指/三指手势动作，比如画个圈直接锁屏）
                    if (_recorder != null) _recorder.Feed(cs, mx, my);
                    else _engine.OnSample(_contacts, cc, mx, my);
                    OnReportTiming(t0);      // 解析 + 手势处理的整段耗时（注入已挪到后台线程）
                }
                else if (hid)
                {
                    // 这里剩下的 HID 报文只可能来自键盘（我们只注册了触控板与键盘两种 usage）
                    _engine.NotifyKeystroke();
                }
                handled = true;
            }
            return IntPtr.Zero;
        }

        private void OnTick(object sender, EventArgs e)
        {
            UiPing.Enter("界面定时器（指标/重扫）");
            try { OnTickCore(); }
            finally { UiPing.Exit(); }
        }

        private void OnTickCore()
        {
            _engine.Tick();

            long nowMs = Environment.TickCount64;

            // 手离开 300ms 后把定时器降频，空闲时不再 30fps 空转
            if (nowMs - _lastReportMs > 300 && _ui.Interval.TotalMilliseconds < 90)
                _ui.Interval = TimeSpan.FromMilliseconds(100);

            // 只有真的来了新报文、或轨迹还在淡出时才重绘。
            // 原来每个 tick 都 InvalidateVisual：没碰触控板也 30fps 重绘整块点阵图，纯烧 CPU。
            bool changed = _dirty || _source.DeviceCount == 0;
            if (changed)
            {
                Pad.SetContacts(_contacts, _curMaxX, _curMaxY);
                _dirty = false;
                Pad.InvalidateVisual();
            }
            else if (Pad.HasTrail)
            {
                Pad.PruneTrails(nowMs);
                Pad.InvalidateVisual();
            }

            // 设备可能被重新枚举：长时间没有报文时重新扫描一次
            if (nowMs - _lastRescanMs > 3000 && nowMs - _lastReportMs > 2000)
            {
                _lastRescanMs = nowMs;
                int before = _source.DeviceCount;
                long r0 = System.Diagnostics.Stopwatch.GetTimestamp();
                string prevBusy = UiPing.Busy;
                UiPing.Enter("设备重扫（枚举 HID）");
                try { _source.Rescan(); }
                finally { UiPing.Busy = prevBusy; }
                double rms = (System.Diagnostics.Stopwatch.GetTimestamp() - r0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                if (rms >= 4) LogTrace("设备重扫耗时 " + rms.ToString("0.0") + "ms");
                if (_source.DeviceCount != before || _source.DeviceCount > 0)
                    UpdateDeviceStatus(_source.DeviceCount > 0, _source.DeviceLabel + "，坐标范围 " + _source.MaxX + " × " + _source.MaxY);
                if (_source.DeviceCount != before)
                {
                    if (_source.DeviceCount == 0) ApplyBattery(null);
                    else PollBatteryAsync();
                }
            }

            // 每 30 秒后台刷新一次无线触摸板电量
            if (_source.DeviceCount > 0 && nowMs - _lastBatteryPollMs >= 30000)
                PollBatteryAsync();

            long now = _sw.ElapsedMilliseconds;
            bool rateTick = false;
            if (_tickAt == 0) { _tickAt = now; _reportsAtTick = _reports; }
            else if (now - _tickAt >= 500)
            {
                rateTick = true;
                _lastRate = (_reports - _reportsAtTick) * 1000.0 / (now - _tickAt);
                _reportsAtTick = _reports;
                _tickAt = now;

                _gapP50 = Percentile(_gapRing, _gapCount, 0.5);
                _procP50 = Percentile(_procRing, _procCount, 0.5);
                _procP99 = Percentile(_procRing, _procCount, 0.99);

                TxtRate.Text = "报文 " + _lastRate.ToString("0") + "/s"
                             + " · 帧 " + _gapP50.ToString("0.0") + "ms"
                             + " · 处理 " + _procP50.ToString("0.00") + "ms (P99 " + _procP99.ToString("0.00") + ")"
                             + " · 触点峰值 " + _maxContacts;
            }

            if (_mini != null && (changed || rateTick))
            {
                _mini.Pad.PalmOn = Pad.PalmOn;
                _mini.Pad.PalmX0 = Pad.PalmX0;
                _mini.Pad.PalmY0 = Pad.PalmY0;
                _mini.UpdateState(_contacts, _curMaxX, _curMaxY, _lastRate, _gapP50, _procP50,
                                  _maxContacts, _source.DeviceCount, _contacts.Count,
                                  Pad.BandL, Pad.BandR, Pad.BandT, Pad.BandB);
            }
        }

        private static void LogTrace(string text)
        {
            Log.Write(text);   // 只入队，落盘在后台线程（原来同步写盘实测 320µs/行）
        }

        /// <summary>主窗口 Show() 之后再挂 HUD。等布局完再创建，否则 HUD 拿到的是空内容的高度。</summary>
        public void AttachHud()
        {
            Dispatcher.BeginInvoke(new Action(() => GestureHud.Apply(_engine.S)),
                System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }

        private void BuildTray()
        {
            if (_tray != null) return;
            _tray = new Tray(_engine.S.Enabled, _mini != null, _engine.S.HudVisible, _engine.S.SoundFeedback);
            _tray.OpenClicked += ShowMain;
            _tray.MiniClicked += ToggleMini;
            _tray.HudClicked += () => { ChkHud.IsChecked = !_engine.S.HudVisible; };
            _tray.SoundClicked += () => { ChkSound.IsChecked = !_engine.S.SoundFeedback; };
            _tray.EnabledToggled += () =>
            {
                bool on = !(_engine.S.Enabled);
                _engine.S.Enabled = on;
                ChkEnabled.IsChecked = on;      // 走 OnEnabledChanged 统一处理
                _engine.S.Save();
            };
            _tray.ExitClicked += () => { _reallyExit = true; ExitApp(); };
            UpdateTrayState();
        }

        private void UpdateTrayState()
        {
            if (_tray != null) _tray.SetState(_engine.S.Enabled, _mini != null, _engine.S.HudVisible, _engine.S.SoundFeedback);
        }

        private void ShowMain()
        {
            if (_mini != null) CloseMini();
            ShowInTaskbar = true;
            Show();
            WindowState = WindowState.Normal;
            Activate();
        }

        /// <summary>隐藏到托盘（不退出）。tip=false 时不弹气泡，用于静默启动。</summary>
        private void HideToTray(bool showTip)
        {
            Hide();
            if (showTip && _tray != null && !_trayTipShown)
            {
                _trayTipShown = true;
                _tray.Notify("EdgePad 仍在运行", "边缘手势继续生效；双击托盘图标可以打开主界面，右键可以退出。");
            }
        }

        private void OnStateChanged(object sender, EventArgs e)
        {
            if (WindowState != WindowState.Minimized) return;
            if (!_engine.S.MinimizeToTray && !_startHidden) return;
            HideToTray(true);
        }

        private void OnClosing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (_exiting) return;
            if (!_reallyExit && _engine.S.MinimizeToTray)
            {
                e.Cancel = true;
                HideToTray(true);
                return;
            }
            ExitApp();
        }

        private void ExitApp()
        {
            if (_exiting) return;
            _exiting = true;
            _reallyExit = true;

            try { _engine.Shutdown(); } catch { }
            try { _engine.S.Save(); } catch { }
            try { if (_magnifier != null) { _magnifier.Dispose(); _magnifier = null; } } catch { }
            try { ClickSuppressor.Uninstall(); } catch { }

            var mini = _mini;
            _mini = null;
            if (mini != null) { try { mini.Close(); } catch { } }

            Injector.Flush(300);
            Injector.Shutdown();
            Brightness.Changed -= OnBrightnessChanged;
            Brightness.Shutdown();

            if (_tray != null) { _tray.Dispose(); _tray = null; }
            GestureHud.CloseHud();
            Toast.CloseCurrent();

            Log.Write("== EdgePad 退出 ==");
            Log.Shutdown();

            Application.Current.Shutdown();
        }

        private void OnTraySettingChanged(object sender, RoutedEventArgs e)
        {
            if (_applying) return;
            _engine.S.MinimizeToTray = ChkTray.IsChecked == true;
            _engine.S.Save();
        }

        private void OnStartupChanged(object sender, RoutedEventArgs e)
        {
            if (_applying) return;
            bool on = ChkStartup.IsChecked == true;
            if (!Autostart.Set(on))
            {
                _applying = true;
                ChkStartup.IsChecked = !on;
                _applying = false;
                OnNotify("开机启动设置失败（注册表写入被拒绝）");
                return;
            }
            _engine.S.StartWithWindows = on;
            _engine.S.Save();
            OnNotify(on ? "已设为开机启动（托盘静默启动）" : "已取消开机启动");
        }

        private void ToggleMini()
        {
            if (_mini != null) { CloseMini(); return; }

            _mini = new MiniWindow();
            _mini.ExpandRequested += () =>
            {
                CloseMini();
                Show();
                WindowState = WindowState.Normal;
                Activate();
            };
            _mini.Closed += (s, e) =>
            {
                _mini = null;
                UpdateTrayState();
                if (!IsVisible && !_exiting) Show();
            };

            _mini.Show();
            Hide();
            UpdateTrayState();
            LogTrace("切换到悬浮窗");
        }

        private void CloseMini()
        {
            if (_mini == null) return;
            var m = _mini;
            _mini = null;
            m.Close();
            UpdateTrayState();
        }

        private void OnReportTiming(long startTicks)
        {
            long end = Stopwatch.GetTimestamp();
            double proc = (end - startTicks) * 1000.0 / Stopwatch.Frequency;

            if (_lastReportTicks != 0)
            {
                double gap = (startTicks - _lastReportTicks) * 1000.0 / Stopwatch.Frequency;
                if (gap > 0 && gap < 300)
                {
                    _gapRing[_gapIdx] = gap;
                    _gapIdx = (_gapIdx + 1) % _gapRing.Length;
                    if (_gapCount < _gapRing.Length) _gapCount++;
                }
            }
            _lastReportTicks = startTicks;

            _procRing[_procIdx] = proc;
            _procIdx = (_procIdx + 1) % _procRing.Length;
            if (_procCount < _procRing.Length) _procCount++;
        }

        private static double Percentile(double[] ring, int count, double p)
        {
            if (count <= 0) return 0;
            var arr = new double[count];
            Array.Copy(ring, arr, count);
            Array.Sort(arr);
            int i = (int)Math.Round((count - 1) * p);
            if (i < 0) i = 0;
            if (i >= count) i = count - 1;
            return arr[i];
        }

        // ---- 截图回执：发完快捷键后用剪贴板序号判断到底有没有截到 ----
        private DispatcherTimer _shotTimer;
        private uint _shotSeq;
        private int _shotTry;
        private ActionSpec _shotSpec;

        private void OnActionFired(string key, ActionSpec spec)
        {
            if (Engine.IsMedia(spec)) { StartMediaWatch(spec); return; }
            if (!Engine.IsScreenshot(spec)) return;

            if (Engine.IsSnipping(spec))
            {
                Toast.Show("截图工具已打开", "拖选区域后会自动复制到剪贴板");
                OnNotify("截图：框选区域中…");
                return;
            }

            _shotSpec = spec;
            _shotSeq = Native.GetClipboardSequenceNumber();   // 记下当前剪贴板序号，等它变化
            _shotTry = 0;
            StartShotTimer(260);
        }

        // ---- 媒体键回执：发完等播放器更新，读 SMTC 的曲目信息 ----
        private bool _mediaWatching;

        private async void StartMediaWatch(ActionSpec spec)
        {
            if (_mediaWatching) return;      // 连按上一首/下一首时只跟一个
            _mediaWatching = true;
            try
            {
                string action = Engine.MediaActionName(spec);

                MediaWatch.Info before = null;
                try { before = await MediaWatch.Read(); } catch { }
                string baseKey = before == null ? null : before.Key;

                for (int attempt = 0; attempt < 4; attempt++)
                {
                    await Task.Delay(attempt == 0 ? 350 : 480);
                    MediaWatch.Info now = null;
                    try { now = await MediaWatch.Read(); } catch { }

                    if (now != null && (baseKey == null || now.Key != baseKey))
                    {
                        Toast.Show(action, now.Describe());
                        OnNotify(action + "：" + now.Describe());
                        return;
                    }
                }

                // 没有变化（或播放器不支持 SMTC）：给个诚实的回执
                MediaWatch.Info last = null;
                try { last = await MediaWatch.Read(); } catch { }
                if (last != null)
                {
                    Toast.Show(action, "已发送媒体键 · " + last.Describe());
                    OnNotify(action + "：已发送媒体键（曲目没变化）");
                }
                else
                {
                    Toast.Show(action, "已发送媒体键（没读到播放器信息）");
                    OnNotify(action + "：已发送媒体键");
                }
            }
            finally { _mediaWatching = false; }
        }

        private void StartShotTimer(int ms)
        {
            if (_shotTimer == null)
            {
                _shotTimer = new DispatcherTimer();
                _shotTimer.Tick += OnShotTimer;
            }
            _shotTimer.Stop();
            _shotTimer.Interval = TimeSpan.FromMilliseconds(ms);
            _shotTimer.Start();
        }

        private void OnShotTimer(object sender, EventArgs e)
        {
            _shotTimer.Stop();
            _shotTry++;

            uint seq = Native.GetClipboardSequenceNumber();
            if (seq == _shotSeq)
            {
                // 目标程序可能还在处理，再等两轮
                if (_shotTry < 3) { StartShotTimer(320); return; }
                Toast.Show("没检测到截图", "快捷键发了，但剪贴板没变化——这个组合键可能没生效");
                OnNotify("截图：没检测到剪贴板变化");
                return;
            }

            string size = "";
            try
            {
                if (System.Windows.Clipboard.ContainsImage())
                {
                    var img = System.Windows.Clipboard.GetImage();
                    if (img != null) size = img.PixelWidth + "×" + img.PixelHeight;
                }
            }
            catch { }

            if (size.Length > 0)
            {
                Toast.Show("截图已完成", size + "，已复制到剪贴板");
                OnNotify("截图已完成 " + size);
            }
            else
            {
                Toast.Show("剪贴板已更新", "但不是图片——截图可能没落在剪贴板里");
                OnNotify("截图：剪贴板里不是图片");
            }
        }

        private void OnNotify(string text)
        {
            // 静音状态回读是在注入线程上触发的
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => OnNotify(text)));
                return;
            }
            TxtStatus.Text = DateTime.Now.ToString("HH:mm:ss") + "  " + text;
        }

        private void ApplySettings()
        {
            _applying = true;
            ChkEnabled.IsChecked = _engine.S.Enabled;
            ChkFreeze.IsChecked = _engine.S.FreezeCursor;
            ChkSnap.IsChecked = _engine.S.SnapEdges;
            ChkNoClick.IsChecked = _engine.S.SuppressEdgeTapClick;
            ChkShakeCursor.IsChecked = _engine.S.ShakeCursor;
            if (_magnifier != null) _magnifier.Enabled = _engine.S.ShakeCursor;
            ChkHud.IsChecked = _engine.S.HudVisible;
            ChkSound.IsChecked = _engine.S.SoundFeedback;
            ChkClick.IsChecked = _engine.S.ClickSound;
            SoundFx.Enabled = _engine.S.SoundFeedback;
            SoundFx.Volume = _engine.S.SoundVolume;
            SoundFx.Prewarm();
            ClickSound.Enabled = _engine.S.ClickSound;
            ChkTray.IsChecked = _engine.S.MinimizeToTray;
            ChkStartup.IsChecked = Autostart.IsEnabled();
            _engine.S.StartWithWindows = ChkStartup.IsChecked == true;
            Pad.BandL = _engine.S.BandL;
            Pad.BandR = _engine.S.BandR;
            Pad.BandT = _engine.S.BandT;
            Pad.BandB = _engine.S.BandB;
            Pad.PalmOn = _engine.S.PalmGuard;
            Pad.PalmX0 = _engine.S.PalmX0;
            Pad.PalmY0 = _engine.S.PalmY0;
            ChkPalm.IsChecked = _engine.S.PalmGuard;
            Pad.BandsChanged -= OnBandsChanged;
            Pad.BandsChanged += OnBandsChanged;
            Pad.InvalidateVisual();
            _applying = false;
        }

        private void OnBandsChanged()
        {
            _engine.S.BandL = Pad.BandL;
            _engine.S.BandR = Pad.BandR;
            _engine.S.BandT = Pad.BandT;
            _engine.S.BandB = Pad.BandB;
            _engine.S.PalmX0 = Pad.PalmX0;
            _engine.S.PalmY0 = Pad.PalmY0;
        }

        private void OnEnabledChanged(object sender, RoutedEventArgs e)
        {
            if (_applying) return;
            _engine.S.Enabled = ChkEnabled.IsChecked == true;
            if (!_engine.S.Enabled) _engine.Reset();
            UpdateTrayState();
        }

        private void OnFreezeChanged(object sender, RoutedEventArgs e)
        {
            if (_applying) return;
            _engine.S.FreezeCursor = ChkFreeze.IsChecked == true;
        }

        private void OnSnapChanged(object sender, RoutedEventArgs e)
        {
            if (_applying) return;
            _engine.S.SnapEdges = ChkSnap.IsChecked == true;
        }

        private void OnNoClickChanged(object sender, RoutedEventArgs e)
        {
            if (_applying) return;
            _engine.S.SuppressEdgeTapClick = ChkNoClick.IsChecked == true;
            if (!_engine.S.SuppressEdgeTapClick) ClickSuppressor.Disarm();
            _engine.S.Save();
        }

        private void OnShakeCursorChanged(object sender, RoutedEventArgs e)
        {
            if (_applying) return;
            _engine.S.ShakeCursor = ChkShakeCursor.IsChecked == true;
            if (_magnifier != null) _magnifier.Enabled = _engine.S.ShakeCursor;
            _engine.S.Save();
        }

        private void OnHudChanged(object sender, RoutedEventArgs e)
        {
            if (_applying) return;
            _engine.S.HudVisible = ChkHud.IsChecked == true;
            GestureHud.Apply(_engine.S);
            UpdateTrayState();
            _engine.S.Save();
        }

        private void OnSoundChanged(object sender, RoutedEventArgs e)
        {
            if (_applying) return;
            _engine.S.SoundFeedback = ChkSound.IsChecked == true;
            SoundFx.Enabled = _engine.S.SoundFeedback;
            SoundFx.Volume = _engine.S.SoundVolume;
            if (SoundFx.Enabled) { SoundFx.Prewarm(); SoundFx.ClickLeft(); }   // 打开时用单击音确认
            UpdateTrayState();
            _engine.S.Save();
        }

        private void OnClickSoundChanged(object sender, RoutedEventArgs e)
        {
            if (_applying) return;
            _engine.S.ClickSound = ChkClick.IsChecked == true;
            ClickSound.Enabled = _engine.S.ClickSound;
            if (ClickSound.Enabled) SoundFx.ClickLeft();   // 打开时先给一声，让人知道是什么效果
            _engine.S.Save();
        }

        private void OnPalmChanged(object sender, RoutedEventArgs e)
        {
            if (_applying) return;
            _engine.S.PalmGuard = ChkPalm.IsChecked == true;
            Pad.PalmOn = _engine.S.PalmGuard;
            Pad.InvalidateVisual();
        }

        private void OnReset(object sender, RoutedEventArgs e)
        {
            _engine.Reset();
            _engine.S = Settings.CreateDefault();
            ApplySettings();
            GestureHud.Refresh(_engine.S);
            SetTab(_tab);
            _engine.S.Save();
            OnNotify("已恢复默认设置");
        }

        private void SetTab(string tab)
        {
            _tab = tab == "pad" ? "pad" : tab == "tap" ? "tap" : "edge";
            if (_engine.S.LastTab != _tab) { _engine.S.LastTab = _tab; _engine.S.Save(); }

            var accentLight = (Brush)FindResource("AccentLight");
            var dim = (Brush)FindResource("Dim");
            var activeBg = new SolidColorBrush(Color.FromRgb(0x23, 0x1D, 0x40));
            var activeBd = new SolidColorBrush(Color.FromRgb(0x4A, 0x39, 0x8F));

            Button[] tabs = { TabEdge, TabTap, TabPad };
            string[] ids = { "edge", "tap", "pad" };
            for (int i = 0; i < tabs.Length; i++)
            {
                bool on = ids[i] == _tab;
                tabs[i].Background = on ? activeBg : Brushes.Transparent;
                tabs[i].BorderBrush = on ? activeBd : Brushes.Transparent;
                tabs[i].Foreground = on ? accentLight : dim;
            }

            if (_tab == "edge")
                TxtHint.Text = "拖动左侧紫色边界线可调整边缘触发带宽度；手指须从带内起手并沿边滑动。\n"
                             + "顶边缘左右滑动默认调节屏幕亮度，左边缘上下滑动默认调节音量。";
            else if (_tab == "tap")
                TxtHint.Text = "角落为横纵边缘交界区（随边缘带宽度自适应）；角落内滑动仍走边缘滑动。\n"
                             + "同时绑定双击与三击时，双击会等待 0.5 秒三击窗口；右下角默认在防误触区内。";
            else
                TxtHint.Text = "三指手势 / 双指轨迹 / 三指轨迹：使用前建议在系统设置中把「三指手势」设为「无」、\n"
                             + "关闭「双指滚动」，避免系统抢走事件导致两边同时触发。三指拖动与三指轨迹\n"
                             + "物理上互斥，两个门类都绑了动作时，三指移动自动按轨迹识别（拖动让位）。";

            BuildBindings();
        }

        private void BuildBindings()
        {
            BindingsPanel.Children.Clear();
            var textBrush = (Brush)FindResource("Text");
            var subBrush = (Brush)FindResource("SubText");
            var dimBrush = (Brush)FindResource("Dim");
            var accentBrush = (Brush)FindResource("AccentLight");

            if (_tab == "pad")
            {
                var callout = new Border
                {
                    Background = new SolidColorBrush(Color.FromRgb(0x16, 0x18, 0x24)),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(0x26, 0x2A, 0x3F)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(12, 9, 12, 9),
                    Margin = new Thickness(0, 0, 0, 10)
                };
                var dock = new DockPanel();
                var settingsBtn = new Button
                {
                    Content = "系统触摸板设置",
                    Style = (Style)FindResource("GhostButton"),
                    Padding = new Thickness(10, 4, 10, 4),
                    FontSize = 11.5,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(10, 0, 0, 0)
                };
                settingsBtn.Click += (s, e) => ActionDialog.OpenTouchpadSettings();
                DockPanel.SetDock(settingsBtn, Dock.Right);
                dock.Children.Add(settingsBtn);

                dock.Children.Add(new TextBlock
                {
                    Text = TouchpadSettings.ThreeFingerConflict() || TouchpadSettings.TwoFingerScrollOn()
                        ? "全板手势可在触控板任意位置起手。系统触摸板手势与三指手势、双指 / 三指轨迹冲突，见下方分组旁的黄色提醒。"
                        : "全板手势可在触控板任意位置起手。系统触摸板手势已关闭，三指手势、双指 / 三指轨迹与系统不会冲突。",
                    Foreground = subBrush,
                    FontSize = 11.5,
                    LineHeight = 16.5,
                    TextWrapping = TextWrapping.Wrap,
                    VerticalAlignment = VerticalAlignment.Center
                });
                callout.Child = dock;
                BindingsPanel.Children.Add(callout);

                // ===== 自录手势（GestureSign 式：自己画，画完绑动作） =====
                var recHeader = new DockPanel { Margin = new Thickness(4, 4, 0, 6) };
                var recBtn = new Button
                {
                    Content = "＋ 画一个新手势",
                    Style = (Style)FindResource("GhostButton"),
                    Padding = new Thickness(10, 4, 10, 4),
                    FontSize = 11.5,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(10, 0, 0, 0)
                };
                DockPanel.SetDock(recBtn, Dock.Right);
                recBtn.Click += (s, e) => OpenRecorder(null);
                recHeader.Children.Add(recBtn);
                recHeader.Children.Add(new TextBlock
                {
                    Text = "自录手势",
                    Foreground = dimBrush,
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center
                });
                BindingsPanel.Children.Add(recHeader);

                var list = _engine.S.StrokeTemplates;
                if (list == null || list.Count == 0)
                {
                    BindingsPanel.Children.Add(new TextBlock
                    {
                        Text = "还没有自录手势。点右上角「画一个新手势」，在触摸板上画一笔，\n"
                             + "保存后即可给「双指轨迹」和「三指轨迹」分别绑定动作。",
                        Foreground = dimBrush,
                        FontSize = 11,
                        LineHeight = 16,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(10, 0, 0, 8)
                    });
                }
                else
                {
                    foreach (var t in list)
                    {
                        if (t == null || string.IsNullOrEmpty(t.Id)) continue;
                        BindingsPanel.Children.Add(BuildTemplateRow(t, textBrush, subBrush, dimBrush, accentBrush));
                    }
                }
            }

            string group = _tab == "edge" ? "swipe" : _tab;
            string lastSection = null;

            foreach (var def in BindingDefs.All)
            {
                if (def.Group != group) continue;

                string section = SectionTitleFor(def);
                if (section != lastSection)
                {
                    lastSection = section;
                    var secHeader = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Margin = new Thickness(4, BindingsPanel.Children.Count == 0 ? 0 : 9, 0, 6)
                    };
                    secHeader.Children.Add(new TextBlock
                    {
                        Text = section,
                        Foreground = dimBrush,
                        FontSize = 11,
                        FontWeight = FontWeights.SemiBold,
                        VerticalAlignment = VerticalAlignment.Center
                    });
                    // ⚠ 只在系统手势确实开着时才显示：用户已按提示关闭的，不再纠缠
                    if ((section == "三指手势" || section == "三指轨迹") && TouchpadSettings.ThreeFingerConflict())
                    {
                        secHeader.Children.Add(new Border
                        {
                            Background = new SolidColorBrush(Color.FromRgb(0x2A, 0x20, 0x10)),
                            BorderBrush = new SolidColorBrush(Color.FromRgb(0x5E, 0x43, 0x18)),
                            BorderThickness = new Thickness(1),
                            CornerRadius = new CornerRadius(4),
                            Padding = new Thickness(6, 1, 6, 1),
                            Margin = new Thickness(8, 0, 0, 0),
                            VerticalAlignment = VerticalAlignment.Center,
                            Child = new TextBlock
                            {
                                Text = "⚠ 请先关闭系统三指手势",
                                Foreground = new SolidColorBrush(Color.FromRgb(0xFC, 0xD3, 0x4D)),
                                FontSize = 10
                            }
                        });
                    }
                    else if (section == "双指轨迹" && TouchpadSettings.TwoFingerScrollOn())
                    {
                        secHeader.Children.Add(new Border
                        {
                            Background = new SolidColorBrush(Color.FromRgb(0x2A, 0x20, 0x10)),
                            BorderBrush = new SolidColorBrush(Color.FromRgb(0x5E, 0x43, 0x18)),
                            BorderThickness = new Thickness(1),
                            CornerRadius = new CornerRadius(4),
                            Padding = new Thickness(6, 1, 6, 1),
                            Margin = new Thickness(8, 0, 0, 0),
                            VerticalAlignment = VerticalAlignment.Center,
                            Child = new TextBlock
                            {
                                Text = "⚠ 建议关闭系统双指滚动",
                                Foreground = new SolidColorBrush(Color.FromRgb(0xFC, 0xD3, 0x4D)),
                                FontSize = 10
                            }
                        });
                    }
                    BindingsPanel.Children.Add(secHeader);
                }

                BindingsPanel.Children.Add(BuildBindingRow(def, textBrush, subBrush, dimBrush, accentBrush));
            }
        }

        private static string SectionTitleFor(BindingDef def)
        {
            if (def.Group == "swipe") return "四条边缘滑动";
            if (def.Group == "tap")
                return (def.Edge.Length == 2) ? "四个角落连击" : "四条边缘双击";
            // 三指固定手势（v1.1.0 原版）与三指轨迹（新增）分成两个门类
            if (def.Key == "PAD.drag3" || def.Key == "PAD.pinchin3" || def.Key == "PAD.pinchout3") return "三指手势";
            if (BindingDefs.IsThreeFinger(def.Key)) return "三指轨迹";
            if (def.Edge == "PAD" && (def.Dir == "drag" || def.Dir == "pinchin" || def.Dir == "pinchout")) return "五指手势";
            return "双指轨迹";
        }

        private UIElement BuildBindingRow(BindingDef def, Brush textBrush, Brush subBrush, Brush dimBrush, Brush accentBrush)
        {
            var spec = _engine.S.Get(def.Key);
            bool isNone = spec.Kind == "none";
            bool isThree = BindingDefs.IsThreeFinger(def.Key);

            var bgNormal = new SolidColorBrush(Color.FromRgb(0x17, 0x19, 0x24));
            var bgHover = new SolidColorBrush(Color.FromRgb(0x1D, 0x20, 0x2F));
            var bdNormal = new SolidColorBrush(isThree ? Color.FromRgb(0x40, 0x33, 0x1D) : Color.FromRgb(0x23, 0x26, 0x38));
            var bdHover = new SolidColorBrush(isThree ? Color.FromRgb(0x69, 0x4B, 0x1A) : Color.FromRgb(0x36, 0x3B, 0x57));

            var border = new Border
            {
                Background = bgNormal,
                BorderBrush = bdNormal,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10, 7, 10, 7),
                Margin = new Thickness(0, 0, 0, 6)
            };
            border.MouseEnter += (s, e) => { border.Background = bgHover; border.BorderBrush = bdHover; };
            border.MouseLeave += (s, e) => { border.Background = bgNormal; border.BorderBrush = bdNormal; };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var left = new DockPanel
            {
                LastChildFill = true,
                VerticalAlignment = VerticalAlignment.Center,
                Opacity = spec.Enabled ? 1.0 : 0.42
            };

            // 区域微标胶囊（统一对齐视觉）
            var pill = new Border
            {
                Background = new SolidColorBrush(isThree ? Color.FromRgb(0x2B, 0x21, 0x11) : Color.FromRgb(0x20, 0x22, 0x33)),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(6, 2, 6, 2),
                Margin = new Thickness(0, 0, 8, 0),
                MinWidth = 48,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = def.EdgeName,
                    Foreground = isThree ? new SolidColorBrush(Color.FromRgb(0xFB, 0xBF, 0x24)) : subBrush,
                    FontSize = 11,
                    HorizontalAlignment = HorizontalAlignment.Center
                }
            };
            DockPanel.SetDock(pill, Dock.Left);
            left.Children.Add(pill);

            var tb = new TextBlock { FontSize = 12.2, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            tb.Inlines.Add(new Run(def.DirName) { Foreground = textBrush, FontWeight = FontWeights.Medium });
            tb.Inlines.Add(new Run("  →  ") { Foreground = dimBrush });
            tb.Inlines.Add(new Run(spec.Display) { Foreground = isNone ? dimBrush : accentBrush, FontWeight = isNone ? FontWeights.Normal : FontWeights.Medium });
            left.Children.Add(tb);

            Grid.SetColumn(left, 0);
            grid.Children.Add(left);

            string key = def.Key;
            var sw = new CheckBox
            {
                Style = (Style)FindResource("Switch"),
                IsChecked = spec.Enabled,
                Margin = new Thickness(8, 0, 8, 0)
            };
            sw.Checked += (s, e) => SetBindingEnabled(key, left, sw, true);
            sw.Unchecked += (s, e) => SetBindingEnabled(key, left, sw, false);
            Grid.SetColumn(sw, 1);
            grid.Children.Add(sw);

            var btn = new Button
            {
                Content = "更改",
                Style = (Style)FindResource("GhostButton"),
                Padding = new Thickness(11, 4, 11, 4),
                FontSize = 11.5
            };
            btn.Click += (s, e) => EditBinding(key);
            Grid.SetColumn(btn, 2);
            grid.Children.Add(btn);

            border.Child = grid;
            return border;
        }

        private void SetBindingEnabled(string key, UIElement contentRow, CheckBox sw, bool on)
        {
            if (_applying) return;
            var spec = _engine.S.Get(key);

            // 启用已配置动作的三指手势时，同样提醒用户确认系统三指手势已关闭
            if (on && BindingDefs.IsThreeFinger(key) && spec.Kind != "none")
            {
                var def = BindingDefs.Find(key);
                string gName = def != null ? def.DirName : "三指轨迹";
                if (!ActionDialog.ConfirmThreeFingerConflict(this, gName, spec.Display))
                {
                    _applying = true;
                    sw.IsChecked = false;
                    _applying = false;
                    return;
                }
            }

            spec.Enabled = on;
            contentRow.Opacity = on ? 1.0 : 0.42;
            _engine.S.Save();
            LogTrace("绑定 " + key + (on ? " 启用" : " 停用"));
        }

        private void EditBinding(string key)
        {
            var current = _engine.S.Get(key);
            bool wasEnabled = current.Enabled;
            var dlg = new ActionDialog(current, key) { Owner = this };
            if (dlg.ShowDialog() == true)
            {
                dlg.Result.Enabled = wasEnabled;    // 改动作不改变开关状态
                _engine.S.Set(key, dlg.Result);
                _engine.S.Save();
                BuildBindings();
                GestureHud.Refresh(_engine.S);
                var def = BindingDefs.Find(key);
                string label = def != null ? (def.EdgeName + " " + def.DirName) : key;
                OnNotify("已更新 " + label + " → " + dlg.Result.Display);
            }
        }

        // ===== 自录手势 =====

        /// <summary>一条自录模板 = 两行绑定（双指画 / 三指画）+ 重画 / 删除。</summary>
        private UIElement BuildTemplateRow(StrokeTemplate t, Brush textBrush, Brush subBrush, Brush dimBrush, Brush accentBrush)
        {
            var wrap = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };

            // 标题行：名字 + 重画 / 删除
            var head = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x14, 0x16, 0x22)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x23, 0x26, 0x38)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10, 10, 0, 0),
                Padding = new Thickness(10, 6, 10, 6)
            };
            var hGrid = new Grid();
            hGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            hGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            hGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var hLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            hLeft.Children.Add(new TextBlock
            {
                Text = "「" + t.Name + "」",
                Foreground = textBrush, FontSize = 12.2, FontWeight = FontWeights.Medium,
                VerticalAlignment = VerticalAlignment.Center
            });
            hLeft.Children.Add(new TextBlock
            {
                Text = t.Closed ? "闭合形状" : "开口形状",
                Foreground = dimBrush, FontSize = 10.5, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0)
            });
            Grid.SetColumn(hLeft, 0);
            hGrid.Children.Add(hLeft);

            var btnRedraw = new Button { Content = "重画", Style = (Style)FindResource("GhostButton"), Padding = new Thickness(9, 3, 9, 3), FontSize = 11, Margin = new Thickness(4, 0, 4, 0) };
            btnRedraw.Click += (s, e) => OpenRecorder(t);
            Grid.SetColumn(btnRedraw, 1);
            hGrid.Children.Add(btnRedraw);

            var btnDel = new Button { Content = "删除", Style = (Style)FindResource("GhostButton"), Padding = new Thickness(9, 3, 9, 3), FontSize = 11 };
            btnDel.Click += (s, e) => DeleteTemplate(t);
            Grid.SetColumn(btnDel, 2);
            hGrid.Children.Add(btnDel);

            head.Child = hGrid;
            wrap.Children.Add(head);

            // 绑定行：双指画 / 三指画 各占一行，复用标准绑定行
            var defs = new[]
            {
                new BindingDef { Key = "stroke." + t.Id, Edge = "PAD", Dir = t.Id,
                                 EdgeName = "双指", DirName = "画「" + t.Name + "」", Group = "pad" },
                new BindingDef { Key = "stroke3." + t.Id, Edge = "PAD", Dir = t.Id,
                                 EdgeName = "三指", DirName = "画「" + t.Name + "」", Group = "pad" }
            };
            foreach (var def in defs)
            {
                var row = BuildBindingRow(def, textBrush, subBrush, dimBrush, accentBrush);
                var b = (Border)row;
                b.CornerRadius = new CornerRadius(0);
                b.Margin = new Thickness(0);
                wrap.Children.Add(row);
            }
            return wrap;
        }

        /// <summary>诊断入口（--rectest）：直接打开录制画板看视觉效果。</summary>
        internal void OpenRecorderForTest() { OpenRecorder(null); }

        private void OpenRecorder(StrokeTemplate edit)
        {
            if (_recorder != null) return;
            _engine.Reset();
            var rec = new StrokeRecorder(() => _engine.S.StrokeTemplates, edit) { Owner = this };
            _recorder = rec;
            try
            {
                rec.ShowDialog();
            }
            finally
            {
                _recorder = null;
                ClickSuppressor.Disarm();
            }

            if (rec.DialogResult == true && rec.Saved != null)
            {
                var t = rec.Saved;
                var list = _engine.S.StrokeTemplates;
                if (list == null) list = _engine.S.StrokeTemplates = new List<StrokeTemplate>();
                int idx = -1;
                for (int i = 0; i < list.Count; i++) if (list[i] != null && list[i].Id == t.Id) { idx = i; break; }
                if (idx >= 0) list[idx] = t; else list.Add(t);
                _engine.S.Save();
                BuildBindings();
                GestureHud.Refresh(_engine.S);
                OnNotify("已保存手势「" + t.Name + "」，可以绑定动作了");
            }
            _engine.Reset();    // 录制期间引擎没吃报文，清掉旧状态再恢复
        }

        private void DeleteTemplate(StrokeTemplate t)
        {
            var r = MessageBox.Show(this, "删除手势「" + t.Name + "」？它的动作绑定也会一并清掉。",
                "删除手势", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (r != MessageBoxResult.Yes) return;
            var list = _engine.S.StrokeTemplates;
            if (list != null)
            {
                for (int i = list.Count - 1; i >= 0; i--)
                    if (list[i] != null && list[i].Id == t.Id) list.RemoveAt(i);
            }
            _engine.S.Bindings.Remove("stroke." + t.Id);
            _engine.S.Bindings.Remove("stroke3." + t.Id);
            _engine.S.Save();
            BuildBindings();
            GestureHud.Refresh(_engine.S);
            OnNotify("已删除手势「" + t.Name + "」");
        }
    }
}
