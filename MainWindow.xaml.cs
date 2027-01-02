using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace EdgePad
{
    /// <summary>
    /// 手动拖边框调整大小时的根布局容器：Freeze=true 期间，Measure/Arrange 一律沿用最近一次真实排版的
    /// 约束与尺寸——鼠标逐报文触发的 WPF 重排全部命中子树缓存（接近零开销），窗口边框照常精确跟手；
    /// 界面线程按 ResizeFollowPolicy.LayoutPeriodMs 定时解冻做真实排版，内容分批追上目标大小。
    /// 空出的区域由窗口背景补齐（与内容同色），不影响移动窗口（移动不触发重排）。
    /// </summary>
    public class FreezeGrid : Grid
    {
        public bool Freeze { get; set; }
        private Size _lastMeasureConstraint;
        private Size _lastArrangeSize;
        private bool _hasMeasure, _hasArrange;

        protected override Size MeasureOverride(Size constraint)
        {
            if (Freeze && _hasMeasure) constraint = _lastMeasureConstraint;
            Size result = base.MeasureOverride(constraint);
            _lastMeasureConstraint = constraint;
            _hasMeasure = true;
            return result;
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            if (Freeze && _hasArrange) finalSize = _lastArrangeSize;
            Size result = base.ArrangeOverride(finalSize);
            _lastArrangeSize = finalSize;
            _hasArrange = true;
            return result;
        }
    }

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
        private string _editSceneId;             // null = 编辑通用方案，否则为正在编辑的 SceneProfile.Id
        private List<PalmZoneRect> _scenePadZones; // 编辑专属方案时画布使用的防误触区工作副本（避免拖动继承区污染全局列表）
        private DispatcherTimer _bandSaveTimer;
        private bool _syncingSceneUi;
        private long _lastScenePollMs;
        private ForegroundWindowState _lastFgState;
        private string _radialSelectedProfileId = "global";
        private int _radialSelectedSector = 2;
        private bool _radialAdvExpanded;
        private bool _syncingRadialUi;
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
        private const int WM_HOTKEY = 0x0312;
        private const int HOTKEY_NUMPAD = 0xE101;
        private const int HOTKEY_ABSTOUCH = 0xE102;
        private const uint MOD_ALT = 0x0001;
        private const uint MOD_CONTROL = 0x0002;
        private const uint MOD_NOREPEAT = 0x4000;
        private const uint VK_N = 0x4E;
        private const uint VK_T = 0x54;
        private bool _numpadHotkeyRegistered;
        private bool _absTouchHotkeyRegistered;
        private IntPtr _mainHwnd;
        // 主窗口挪动/缩放后的整窗重绘自愈（清掉快速移动/缩放可能残留的旧帧叠影）
        private DispatcherTimer _winHealTimer;
        private long _winHealLastTs;
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_NOSENDCHANGING = 0x0400;
        private const int WM_MOVE = 0x0003;
        private const int WM_SIZE = 0x0005;
        private const int WM_ERASEBKGND = 0x0014;
        private const int WM_WINDOWPOSCHANGED = 0x0047;
        private const int WM_ENTERSIZEMOVE = 0x0231;
        private const int WM_EXITSIZEMOVE = 0x0232;
        private const int WM_SIZING = 0x0214;
        private bool _inUserSizeMove;   // 用户手动拖边框/标题栏的模态循环中：跳过整窗重绘兜底
        private bool _resizeRenderHooked;
        private bool _hasPendingSizing;
        private Native.RECT _pendingSizingRect;
        private long _lastResizeLayoutMs;        // 拖动期间上次真实排版的时刻（TickCount64），节流用
        // 手势缩放自己的主窗口（三指拖动→抬指进入窗口缩放）：与手动拖边框同一套冻结/节流策略
        private bool _gestureResizing;
        private long _lastGestureLayoutMs;
        private DispatcherTimer _gestureSettleTimer;
        private bool _gestureRenderHooked;
        private bool _gestureHasTarget;
        private Native.RECT _gestureTargetRect;
        private IntPtr _bgHBrush;   // 应用背景色 GDI 刷：WM_ERASEBKGND 填充调整大小露出的新区域（替代窗口类白刷）
        // 拖动期间提交/排版耗时诊断（松手时汇总写日志，用于定位“不跟手”）
        private long _diagDragStartTs;
        private int _diagCommitCount, _diagLayoutCount;
        private double _diagSwPosSumMs, _diagSwPosMaxMs, _diagLayoutSumMs, _diagLayoutMaxMs;

        private readonly Action<List<Contact>, int, int, int> _onTouchpadFrame;
        private bool _exiting;
        private bool _adminBusy;      // 正在切换管理员模式（请求 UAC / 重启中），防止重复触发
        private bool _adminUiSync;    // UpdateAdminUi 同步开关状态时抑制事件
        private bool _resizeKeyRecording;   // 正在录制「窗口拖动调整键」（自定义按键/组合键）
        private DispatcherTimer _resizeKeyTimer;
        private int _maxContacts, _maxContactCount, _mismatchLogged;
        private UpdateInfo _pendingUpdate;
        private bool _checkingUpdate;
        private bool _downloadingUpdate;
        private bool _updateNotified;
        private CancellationTokenSource _updateCts;

        public MainWindow()
        {
            _onTouchpadFrame = OnTouchpadFrame;
            InitializeComponent();

            TxtVersion.Text = "v" + Updates.CurrentVersionText;
            BtnUpdate.Click += OnUpdateClick;

            foreach (var a in Environment.GetCommandLineArgs())
            {
                if (a == "--mini") _startMini = true;
                if (a == "--tray") _startHidden = true;
            }

            _engine.S = Settings.Load();
            Engine.WheelSpeedSource = () => _engine.S != null ? _engine.S.WheelSpeed : SpeedMath.DefaultSpeed;
            _engine.Fired += OnActionFired;
            InitAutostartOnLaunch();
            _engine.Notify += OnNotify;
            _engine.Trace += LogTrace;
            Brightness.Changed += OnBrightnessChanged;
            ClickSuppressor.Log += LogTrace;
            ClickSuppressor.EnsureInstalled();   // 钩子线程提前起好（不阻塞）：装到界面线程上会让全系统鼠标跟着界面重绘卡
            _magnifier = new CursorMagnifier(Dispatcher);
            VideoMode.WarmUp();
            VideoMode.Changed += OnVideoModeChanged;
            VideoMode.Feedback += OnVideoFeedback;
            NumpadMode.Changed += OnNumpadModeChanged;
            NumpadMode.StateUpdated += OnNumpadStateUpdated;
            NumpadMode.KeyCommitted += OnNumpadKeyCommitted;
            AbsoluteTouchMode.ConfirmEnable = OnConfirmAbsTouchEnable;
            AbsoluteTouchMode.Changed += OnAbsTouchModeChanged;
            AbsoluteTouchMode.VisualUpdated += OnAbsTouchVisualUpdated;
            AbsoluteTouchMode.ActionFeedback += OnAbsTouchFeedback;
            TouchInjector.Log += LogTrace;
            Microsoft.Win32.SystemEvents.SessionSwitch += OnSessionSwitch;
            RadialMenuMode.Changed += OnRadialModeChanged;
            RadialMenuMode.StateUpdated += OnRadialStateUpdated;
            RadialMenuMode.ActionExecuted += OnRadialActionExecuted;
            SceneManager.ActiveChanged += OnActiveSceneChanged;
            LogTrace("== EdgePad 启动 ==");

            ApplySettings();
            NavEdges.Click += (s, e) => SetTab(_tab == "tap" ? "tap" : "edge");
            NavGestures.Click += (s, e) => SetTab("pad");
            NavRadial.Click += (s, e) => SetTab("radial");
            NavVideo.Click += (s, e) => SetTab("video");
            NavNumpad.Click += (s, e) => SetTab("numpad");
            NavAbsTouch.Click += (s, e) => SetTab("abstouch");
            NavPrefs.Click += (s, e) => SetTab("prefs");
            NavSync.Click += (s, e) => SetTab("sync");

            BtnDotRadial.PreviewMouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                if (_engine.S.Radial == null) _engine.S.Radial = RadialSettings.CreateDefault();
                _engine.S.Radial.Enabled = !_engine.S.Radial.Enabled;
                if (!_engine.S.Radial.Enabled) RadialMenuMode.Close("停用");
                _engine.S.Save();
                SyncModeTabDots();
                if (_tab == "radial") BuildBindings();
                OnNotify(_engine.S.Radial.Enabled ? "已启用双指圆盘菜单" : "已停用圆盘菜单");
            };
            BtnDotVideo.PreviewMouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                ToggleVideoModeManual();
            };
            BtnDotNumpad.PreviewMouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                NumpadMode.Toggle("导航栏快捷切换");
            };
            BtnDotAbsTouch.PreviewMouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                AbsoluteTouchMode.Toggle("导航栏快捷切换");
            };

            CmbRadialProfile.SelectionChanged += (s, e) =>
            {
                if (_syncingRadialUi || _engine.S.Radial == null) return;
                int idx = CmbRadialProfile.SelectedIndex;
                var apps = _engine.S.Radial.Apps;
                _radialSelectedProfileId = (idx <= 0 || apps == null || idx - 1 >= apps.Count) ? "global" : apps[idx - 1].Id;
                BuildBindings();
            };
            BtnRadialAddApp.Click += (s, e) =>
            {
                if (_engine.S.Radial == null) _engine.S.Radial = RadialSettings.CreateDefault();
                var dlg = new RadialAppProfileDialog { Owner = this };
                if (dlg.ShowDialog() == true)
                {
                    var np = new RadialProfile
                    {
                        Id = "app_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                        Name = dlg.ProfileName,
                        Enabled = true,
                        Processes = dlg.Processes,
                        TitleKeywords = dlg.TitleKeywords
                    };
                    np.EnsureSectors();
                    _engine.S.Radial.Apps.Add(np);
                    _radialSelectedProfileId = np.Id;
                    _engine.S.Save();
                    BuildBindings();
                }
            };
            BtnRadialPreview.Click += (s, e) =>
            {
                if (_engine.S.Radial == null) _engine.S.Radial = RadialSettings.CreateDefault();
                var radial = _engine.S.Radial;
                var p = FindSelectedRadialProfile(radial);
                var menu = BuildResolvedPreview(radial, p);
                RadialMenuMode.OpenPreview(radial, menu);
            };
            SwRadialTop.Checked += (s, e) =>
            {
                if (_syncingRadialUi) return;
                if (_engine.S.Radial == null) _engine.S.Radial = RadialSettings.CreateDefault();
                _engine.S.Radial.Enabled = true;
                _engine.S.Save();
                SyncModeTabDots();
                OnNotify("已启用双指圆盘菜单");
            };
            SwRadialTop.Unchecked += (s, e) =>
            {
                if (_syncingRadialUi) return;
                if (_engine.S.Radial == null) _engine.S.Radial = RadialSettings.CreateDefault();
                _engine.S.Radial.Enabled = false;
                RadialMenuMode.Close("停用");
                _engine.S.Save();
                SyncModeTabDots();
                OnNotify("已停用圆盘菜单");
            };
            RadialWheel.SectorSelected += sec =>
            {
                _radialSelectedSector = sec;
                if (_engine.S.SoundFeedback && SoundFx.Enabled) SoundFx.RadialHover();
                BuildBindings();
            };
            RadialWheel.SubClicked += (sec, sub) =>
            {
                _radialSelectedSector = sec;
                OpenRadialSectorEditor(sec);
            };

            TabEdge.Click += (s, e) => SetTab("edge");
            TabTap.Click += (s, e) => SetTab("tap");
            CmbEditScene.SelectionChanged += OnEditSceneSelectionChanged;
            BtnNewScene.Click += OnNewSceneClick;
            SetTab(_engine.S.LastTab == "radial" ? "radial"
                 : _engine.S.LastTab == "numpad" ? "numpad"
                 : _engine.S.LastTab == "abstouch" ? "abstouch"
                 : _engine.S.LastTab == "video" ? "video"
                 : _engine.S.LastTab == "pad" ? "pad"
                 : _engine.S.LastTab == "prefs" ? "prefs"
                 : _engine.S.LastTab == "sync" ? "sync"
                 : _engine.S.LastTab == "tap" ? "tap" : "edge");

            // 定时器间隔自适应：有报文时 33ms（点阵图 30fps，跟手），空闲时 100ms。
            // 空闲时 3 倍的空转没有实测收益（CPU 差异被人手操作淹没），但少 2/3 的唤醒没坏处。
            _ui = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            _ui.Tick += OnTick;
            _ui.Start();
            _bandSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            _bandSaveTimer.Tick += (s, e) => { _bandSaveTimer.Stop(); _engine.S.Save(); };

            SourceInitialized += (s, e) => InitHid();

            ChkEnabled.Checked += OnEnabledChanged;
            ChkEnabled.Unchecked += OnEnabledChanged;
            ChkFreeze.Checked += OnFreezeChanged;
            ChkFreeze.Unchecked += OnFreezeChanged;
            ChkSnap.Checked += OnSnapChanged;
            ChkSnap.Unchecked += OnSnapChanged;
            ChkThreeLift.Checked += OnThreeLiftChanged;
            ChkThreeLift.Unchecked += OnThreeLiftChanged;
            ChkTouchLeftHold.Checked += OnTouchLeftHoldChanged;
            ChkTouchLeftHold.Unchecked += OnTouchLeftHoldChanged;
            TxtTouchLeftDelay.LostFocus += (s, e) => CommitTouchLeftDelay();
            TxtTouchLeftDelay.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter) { CommitTouchLeftDelay(); BtnDragResizeKey.Focus(); e.Handled = true; }
            };
            BtnDragResizeKey.Click += OnDragResizeKeyClick;
            BtnDragResizeClear.Click += OnDragResizeKeyClear;
            ChkResizeFinger2.Checked += OnResizeFingerChanged;
            ChkResizeFinger2.Unchecked += OnResizeFingerChanged;
            ChkResizeFinger1.Checked += OnResizeFingerChanged;
            ChkResizeFinger1.Unchecked += OnResizeFingerChanged;
            ChkResizeHoldStill.Checked += OnResizeFingerChanged;
            ChkResizeHoldStill.Unchecked += OnResizeFingerChanged;
            foreach (var tb in new[] { TxtResizeFinger2Ms, TxtResizeFinger1Ms, TxtResizeHoldStillMs })
            {
                tb.LostFocus += (s, e) => CommitResizeFingerDelays();
                tb.KeyDown += (s, e) =>
                {
                    if (e.Key == Key.Enter) { CommitResizeFingerDelays(); BtnDragResizeKey.Focus(); e.Handled = true; }
                };
            }
            TxtDragBlacklistProcs.LostFocus += OnDragBlacklistChanged;
            TxtDragBlacklistClasses.LostFocus += OnDragBlacklistChanged;
            BtnPickBlacklistProc.Click += OnPickBlacklistProc;
            BtnResetBlacklist.Click += OnResetBlacklist;
            HotkeyCapture.Captured += OnResizeKeyCaptured;
            HotkeyCapture.Cancelled += OnResizeKeyCancelled;
            HotkeyCapture.Modifiers += OnResizeKeyModifiers;
            // 注意：不再在窗口失焦时立即取消录制。按 Fn/多媒体键时部分笔记本会弹出 OSD 或切换焦点，
            // 导致主窗口短暂 Deactivated，之前会把正在进行的录制直接取消（表现为按任何键都"无反应"）。
            // 录制仍由 10 秒超时、Esc、点击按钮、切页/最小化托盘/关闭窗口负责收尾。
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
            SldVolume.ValueChanged += OnVolumeChanged;
            SldWheelSpeed.ValueChanged += OnWheelSpeedChanged;
            SldPointerSpeed.ValueChanged += OnPointerSpeedChanged;
            BtnWheelSpeedReset.Click += (s, e) => { SldWheelSpeed.Value = SpeedMath.DefaultSpeed; };
            BtnPointerSpeedReset.Click += (s, e) => { SldPointerSpeed.Value = SpeedMath.DefaultSpeed; };
            ChkClick.Checked += OnClickSoundChanged;
            ChkClick.Unchecked += OnClickSoundChanged;
            BtnSoundTest.Click += (s, e) =>
            {
                // 依次试听：手势反馈音 → 单击 → 双击 → 右键 → 圆盘确认
                SoundFx.Tap();
                var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(320) };
                int step = 0;
                t.Tick += (s2, e2) =>
                {
                    step++;
                    if (step == 1) SoundFx.ClickLeft();
                    else if (step == 2) SoundFx.ClickDouble();
                    else if (step == 3) SoundFx.ClickRight();
                    else if (step == 4) SoundFx.RadialConfirm();
                    else t.Stop();
                };
                t.Start();
            };
            BtnReset.Click += OnReset;
            BtnProfile.Click += (s, e) => OpenProfileDialog();
            BtnFloat.Click += (s, e) => ToggleMini();
            ChkAdmin.Checked += OnAdminToggleChanged;
            ChkAdmin.Unchecked += OnAdminToggleChanged;
            UpdateAdminUi();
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

            // 启动后静默查一次更新：不阻塞界面，失败也不打扰
            var autoCheck = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
            autoCheck.Tick += (s, e) => { autoCheck.Stop(); AutoCheckForUpdates(); };
            autoCheck.Start();
        }

        private void InitHid()
        {
            var helper = new WindowInteropHelper(this);
            _mainHwnd = helper.Handle;
            _hwnd = HwndSource.FromHwnd(helper.Handle);
            if (_hwnd != null) _hwnd.AddHook(WndProc);
            // 自己的窗口（主界面等）被三指/五指拖动或缩放时走界面线程直接移动，避免后台线程挪 WPF 窗口造成叠影
            SystemWindowTarget.OwnWindowPlace = PlaceOwnWindow;
            SyncNumpadHotkey();
            SyncAbsTouchHotkey();
            SyncCopilotGuard();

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

        private void OnBackgroundRescanDone()
        {
            int before = _source.DeviceCount;
            double ms = _source.ApplyPendingScan();
            if (ms >= 8) LogTrace("设备重扫（后台）耗时 " + ms.ToString("0.0") + "ms");
            if (_source.DeviceCount != before || _source.DeviceCount > 0)
                UpdateDeviceStatus(_source.DeviceCount > 0, _source.DeviceLabel + "，坐标范围 " + _source.MaxX + " × " + _source.MaxY);
            if (_source.DeviceCount != before)
            {
                if (_source.DeviceCount == 0) ApplyBattery(null);
                else PollBatteryAsync();
            }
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

        /// <summary>
        /// EdgePad 自己的窗口被手势拖动/缩放时的放置实现（由 SystemWindowTarget 在界面线程调用）。
        /// WPF 挪自己的窗口要在界面线程做：WM_WINDOWPOSCHANGING/CHANGED 里禁用-启用渲染目标的握手由界面线程串行处理，
        /// 后台线程跨线程 SetWindowPos 与它竞态会让窗口画面残留旧帧（整窗叠影）。返回 true 表示已接管。
        /// </summary>
        private bool PlaceOwnWindow(IntPtr hwnd, int x, int y, int w, int h, bool moveOnly, bool restoreZoomed)
        {
            if (hwnd == IntPtr.Zero || _mainHwnd == IntPtr.Zero) return false;
            if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return false;
            if (!Dispatcher.CheckAccess())
            {
                // 极少见的非界面线程调用（如“假最大化还原”的后台定时器）：投回界面线程异步落地
                try
                {
                    Dispatcher.BeginInvoke(DispatcherPriority.Send,
                        new Action(() => PlaceOwnWindow(hwnd, x, y, w, h, moveOnly, restoreZoomed)));
                    return true;
                }
                catch { return false; }
            }
            if (!Native.IsWindow(hwnd)) return false;
            if (restoreZoomed && Native.IsZoomed(hwnd)) Native.ShowWindow(hwnd, 9);   // SW_RESTORE
            // SWP_NOSENDCHANGING：跳过 WPF 在 WM_WINDOWPOSCHANGING 里“先停渲染目标、再在 CHANGED 里恢复”的握手，
            // 拖动时几百帧/秒连续移动不再反复停启渲染线程，也就不会出现旧帧残影（整窗叠影）
            uint flags = (moveOnly ? SWP_NOSIZE : 0) | SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOSENDCHANGING;
            if (hwnd == _mainHwnd && !moveOnly)
            {
                // 手势缩放主窗口（三指拖动→抬指进入窗口缩放）：触控帧每秒可达上百个且在界面线程同步处理，
                // 逐帧同步 SetWindowPos+排版实测把界面线程占满（[resize-diag]：6.9s 里 985 次排版）。
                // 这里只记录最新目标矩形（接近零开销，触控报文不被堵）；提交合并到渲染帧——每帧至多一次
                // SetWindowPos（树冻结，边框跟手）+ 真实排版按 ResizeFollowPolicy.LayoutPeriodMs 节流；
                // 停止放置 100ms 后收尾做最终排版。
                EnterGestureResize();
                _gestureTargetRect.Left = x;
                _gestureTargetRect.Top = y;
                _gestureTargetRect.Right = x + w;
                _gestureTargetRect.Bottom = y + h;
                _gestureHasTarget = true;
                ResetGestureResizeSettle();
                return true;
            }
            Native.SetWindowPos(hwnd, IntPtr.Zero, x, y, moveOnly ? 0 : w, moveOnly ? 0 : h, flags);
            // 界面线程刚挪完，补一次兜底重绘安排
            ScheduleMainWindowHeal();
            return true;
        }

        /// <summary>手势缩放主窗口开始：冻结根布局并挂渲染帧钩子；重复进入保留排版节拍状态（只更新目标）。</summary>
        private void EnterGestureResize()
        {
            if (_gestureResizing) return;
            _gestureResizing = true;
            if (_diagCommitCount == 0 && _diagLayoutCount == 0) _diagDragStartTs = Stopwatch.GetTimestamp();
            try { if (RootGrid != null) RootGrid.Freeze = true; } catch { }
            _lastGestureLayoutMs = 0;   // 首帧立即排版对齐一次
            if (!_gestureRenderHooked)
            {
                try { CompositionTarget.Rendering += OnGestureResizeRenderFrame; _gestureRenderHooked = true; } catch { }
            }
        }

        private void DetachGestureRenderHook()
        {
            if (!_gestureRenderHooked) return;
            _gestureRenderHooked = false;
            try { CompositionTarget.Rendering -= OnGestureResizeRenderFrame; } catch { }
        }

        /// <summary>每渲染帧：有挂起的目标矩形就提交一次（每帧至多一次），没有就零开销返回。</summary>
        private void OnGestureResizeRenderFrame(object sender, EventArgs e)
        {
            if (!_gestureResizing || !_gestureRenderHooked)
            {
                DetachGestureRenderHook();
                return;
            }
            if (!_gestureHasTarget) return;
            _gestureHasTarget = false;
            CommitGestureTarget();
        }

        /// <summary>把挂起的目标矩形落地：SetWindowPos（树冻结）+ 真实排版按节流节拍进行。</summary>
        private void CommitGestureTarget()
        {
            if (_mainHwnd == IntPtr.Zero || !Native.IsWindow(_mainHwnd)) return;   // 窗口已关闭：丢弃挂起目标
            try
            {
                var r = _gestureTargetRect;
                int w = r.Right - r.Left, h = r.Bottom - r.Top;
                Native.RECT cur;
                if (Native.GetWindowRect(_mainHwnd, out cur)
                    && cur.Left == r.Left && cur.Top == r.Top && cur.Right - cur.Left == w && cur.Bottom - cur.Top == h)
                    return;   // 目标与当前一致，无需提交
                long t0 = Stopwatch.GetTimestamp();
                Native.SetWindowPos(_mainHwnd, IntPtr.Zero, r.Left, r.Top, w, h,
                    SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOSENDCHANGING);
                double ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
                _diagCommitCount++; _diagSwPosSumMs += ms; if (ms > _diagSwPosMaxMs) _diagSwPosMaxMs = ms;
                GestureResizeLayout(false);
                ScheduleMainWindowHeal();
            }
            catch { }
        }

        /// <summary>手势缩放期间的真实排版：按 ResizeFollowPolicy.LayoutPeriodMs 节流（force 收尾必做）。</summary>
        private void GestureResizeLayout(bool force)
        {
            if (RootGrid == null || !_gestureResizing) return;
            long now = Environment.TickCount64;
            if (!force && !ResizeFollowPolicy.ShouldLayoutNow(now, _lastGestureLayoutMs)) return;
            long t1 = Stopwatch.GetTimestamp();
            try
            {
                RootGrid.Freeze = false;
                RootGrid.InvalidateMeasure();
                RootGrid.UpdateLayout();
                RootGrid.Freeze = true;
            }
            catch { }
            _lastGestureLayoutMs = now;
            double ms2 = (Stopwatch.GetTimestamp() - t1) * 1000.0 / Stopwatch.Frequency;
            _diagLayoutCount++; _diagLayoutSumMs += ms2; if (ms2 > _diagLayoutMaxMs) _diagLayoutMaxMs = ms2;
        }

        /// <summary>手势缩放停止放置 100ms 后收尾：解除冻结做最终排版 + 补整窗重绘 + 写诊断日志。</summary>
        private void ResetGestureResizeSettle()
        {
            if (_gestureSettleTimer == null)
            {
                _gestureSettleTimer = new DispatcherTimer(DispatcherPriority.Background)
                {
                    Interval = TimeSpan.FromMilliseconds(100)
                };
                _gestureSettleTimer.Tick += (s, e) => { _gestureSettleTimer.Stop(); ExitGestureResize(); };
            }
            _gestureSettleTimer.Stop();
            _gestureSettleTimer.Start();
        }

        private void ExitGestureResize()
        {
            if (!_gestureResizing) return;
            DetachGestureRenderHook();
            if (_mainHwnd == IntPtr.Zero || !Native.IsWindow(_mainHwnd))
            {
                // 窗口已关闭（收尾定时器仍挂着）：只解除冻结并清理状态，不触碰已销毁的句柄
                _gestureResizing = false;
                try { if (RootGrid != null) RootGrid.Freeze = false; } catch { }
                DumpResizeDiag("手势缩放");
                return;
            }
            try
            {
                // 收尾：把最后挂起的目标矩形提交掉并必做一次真实排版，再解除冻结恢复常态
                if (_gestureHasTarget)
                {
                    _gestureHasTarget = false;
                    CommitGestureTarget();
                }
                GestureResizeLayout(true);
                if (RootGrid != null)
                {
                    RootGrid.Freeze = false;
                    RootGrid.InvalidateMeasure();
                }
                ScheduleMainWindowHeal();
            }
            catch { }
            _gestureResizing = false;
            DumpResizeDiag("手势缩放");
        }

        /// <summary>
        /// 主窗口位置/尺寸变化后安排整窗重绘：连续移动时每 WindowSurfaceHealPolicy.HealEveryMs 至少补一次，
        /// 停下后再等 SettleMs 做最后一轮兜底，清掉旧帧残影（用户看到的“设置窗口叠影”）。
        /// </summary>
        private void ScheduleMainWindowHeal()
        {
            if (_mainHwnd == IntPtr.Zero || Dispatcher.HasShutdownStarted) return;
            if (!Dispatcher.CheckAccess())
            {
                try { Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(ScheduleMainWindowHeal)); }
                catch { }
                return;
            }
            long now = Environment.TickCount64;
            if (WindowSurfaceHealPolicy.HealNow(now, _winHealLastTs, _inUserSizeMove)) HealMainWindowSurface();
            if (_inUserSizeMove) return;   // 手动拖边框期间不启动兜底计时器，结束时（WM_EXITSIZEMOVE）再补
            if (_winHealTimer == null)
            {
                _winHealTimer = new DispatcherTimer(DispatcherPriority.Background)
                {
                    Interval = TimeSpan.FromMilliseconds(WindowSurfaceHealPolicy.SettleMs)
                };
                _winHealTimer.Tick += (s, e) => { _winHealTimer.Stop(); HealMainWindowSurface(); };
            }
            _winHealTimer.Stop();
            _winHealTimer.Start();
        }

        /// <summary>让 WPF 把整个客户区重画一遍（按当前视觉树重绘，覆盖可能残留的旧帧像素）。</summary>
        private void HealMainWindowSurface()
        {
            if (_mainHwnd == IntPtr.Zero || !Native.IsWindow(_mainHwnd) || !Native.IsWindowVisible(_mainHwnd)) return;
            _winHealLastTs = Environment.TickCount64;
            try
            {
                Native.RedrawWindow(_mainHwnd, IntPtr.Zero, IntPtr.Zero,
                    Native.RDW_INVALIDATE | Native.RDW_ALLCHILDREN);
            }
            catch { }
        }

        /// <summary>应用背景色对应的 GDI 实心刷（COLORREF 为 0x00BBGGRR），供 WM_ERASEBKGND 填充新露出区域。</summary>
        private IntPtr CreateBgBrush()
        {
            try
            {
                var c = System.Windows.Media.Color.FromRgb(0x0A, 0x0B, 0x0F);   // 兜底：与 App.xaml 的 Bg 一致
                var b = TryFindResource("Bg") as System.Windows.Media.SolidColorBrush;
                if (b != null) c = b.Color;
                return Native.CreateSolidBrush(ToColorRef(c.R, c.G, c.B));
            }
            catch { return IntPtr.Zero; }
        }

        /// <summary>RGB → COLORREF（0x00BBGGRR）纯函数，便于自检。</summary>
        public static uint ToColorRef(byte r, byte g, byte b) => (uint)(r | (g << 8) | (b << 16));

        /// <summary>
        /// 手动拖边框调整大小时的“内容跟手”：WM_SIZING 只记录最新目标矩形（handled 吞掉，窗口本步不变），
        /// 每渲染帧至多提交一次——渲染线程永远只有一个在途帧，积压不可能累积（200% DPI 下渲染慢也只是
        /// 内容放缓追赶，而不是拖动期间积压、松手后还要消化几秒）。
        /// 提交分两级：尺寸提交（SetWindowPos，树保持冻结，新区域由同色背景补齐）每帧都做，保证边框跟手；
        /// 真实排版（全树解冻重排再冻结）按 ResizeFollowPolicy.LayoutPeriodMs 节流——真实设置页树很大，
        /// 逐帧全量排版会占满界面线程、窗口只能低频挪动，这是此前“不跟手”的主因。松手收尾必做一次真实排版。
        /// </summary>
        private void EnterContentFollow()
        {
            if (_mainHwnd == IntPtr.Zero) return;
            try { if (RootGrid != null) RootGrid.Freeze = true; } catch { }
            _hasPendingSizing = false;
            _lastResizeLayoutMs = Environment.TickCount64;
            _diagDragStartTs = Stopwatch.GetTimestamp();
            if (!_resizeRenderHooked)
            {
                try { CompositionTarget.Rendering += OnResizeRenderFrame; _resizeRenderHooked = true; } catch { }
            }
        }

        /// <summary>每渲染帧：有挂起的目标矩形就提交一次，没有就零开销返回。</summary>
        private void OnResizeRenderFrame(object sender, EventArgs e)
        {
            if (!_inUserSizeMove || !_resizeRenderHooked)
            {
                DetachResizeRenderHook();
                return;
            }
            if (!_hasPendingSizing) return;
            _hasPendingSizing = false;
            FlushPendingSizing();
        }

        private void FlushPendingSizing() { FlushPendingSizing(false); }

        /// <summary>
        /// 提交挂起的目标矩形，分两级：轻量尺寸提交（SetWindowPos，树保持冻结，每帧都做，边框跟手）；
        /// 真实排版（解冻全树重排再冻结）按 ResizeFollowPolicy.LayoutPeriodMs 节流，或 force 收尾时必做。
        /// </summary>
        private void FlushPendingSizing(bool forceLayout)
        {
            try
            {
                var r = _pendingSizingRect;
                int w = r.Right - r.Left, h = r.Bottom - r.Top;
                Native.RECT cur;
                bool sizeDiff = !(Native.GetWindowRect(_mainHwnd, out cur)
                    && cur.Left == r.Left && cur.Top == r.Top && cur.Right - cur.Left == w && cur.Bottom - cur.Top == h);
                if (sizeDiff)
                {
                    long t0 = Stopwatch.GetTimestamp();
                    // SWP_NOSENDCHANGING：跳过 WPF「先停渲染目标、再在 CHANGED 里恢复」的握手，减少每步的渲染停启
                    Native.SetWindowPos(_mainHwnd, IntPtr.Zero, r.Left, r.Top, w, h,
                        SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOSENDCHANGING);
                    double ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
                    _diagCommitCount++; _diagSwPosSumMs += ms; if (ms > _diagSwPosMaxMs) _diagSwPosMaxMs = ms;
                }
                if (RootGrid == null) return;
                long now = Environment.TickCount64;
                if (!forceLayout && !ResizeFollowPolicy.ShouldLayoutNow(now, _lastResizeLayoutMs)) return;
                long t1 = Stopwatch.GetTimestamp();
                RootGrid.Freeze = false;
                RootGrid.InvalidateMeasure();
                RootGrid.UpdateLayout();   // 新尺寸的真实排版在本帧内完成，随本帧一起合成提交
                RootGrid.Freeze = true;
                _lastResizeLayoutMs = now;
                double ms2 = (Stopwatch.GetTimestamp() - t1) * 1000.0 / Stopwatch.Frequency;
                _diagLayoutCount++; _diagLayoutSumMs += ms2; if (ms2 > _diagLayoutMaxMs) _diagLayoutMaxMs = ms2;
            }
            catch { }
        }

        private void DetachResizeRenderHook()
        {
            if (!_resizeRenderHooked) return;
            _resizeRenderHooked = false;
            try { CompositionTarget.Rendering -= OnResizeRenderFrame; } catch { }
        }

        /// <summary>松手/手势结束时把提交/排版耗时汇总写进日志（用于判断残余延迟落在哪一环）。</summary>
        private void DumpResizeDiag(string label)
        {
            try
            {
                if (_diagCommitCount > 0 || _diagLayoutCount > 0)
                {
                    double dragMs = (Stopwatch.GetTimestamp() - _diagDragStartTs) * 1000.0 / Stopwatch.Frequency;
                    Log.Write(string.Format(
                        "[resize-diag] {0} {1:F0}ms：尺寸提交 {2} 次（SetWindowPos 平均 {3:F1}ms / 最大 {4:F1}ms）；真实排版 {5} 次（平均 {6:F1}ms / 最大 {7:F1}ms）",
                        label, dragMs, _diagCommitCount,
                        _diagCommitCount > 0 ? _diagSwPosSumMs / _diagCommitCount : 0, _diagSwPosMaxMs,
                        _diagLayoutCount,
                        _diagLayoutCount > 0 ? _diagLayoutSumMs / _diagLayoutCount : 0, _diagLayoutMaxMs));
                    Log.Flush();
                }
            }
            catch { }
            _diagCommitCount = 0; _diagSwPosSumMs = 0; _diagSwPosMaxMs = 0;
            _diagLayoutCount = 0; _diagLayoutSumMs = 0; _diagLayoutMaxMs = 0;
        }

        private void ExitContentFollow()
        {
            DetachResizeRenderHook();
            try
            {
                // 收尾：把最后一次挂起的目标矩形提交掉并做一次真实排版（用户松手时的最终位置），再解除冻结恢复常态排版
                if (_hasPendingSizing)
                {
                    _hasPendingSizing = false;
                    FlushPendingSizing(true);
                }
                if (RootGrid != null)
                {
                    RootGrid.Freeze = false;
                    RootGrid.InvalidateMeasure();
                }
            }
            catch { }
            DumpResizeDiag("拖动");
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg == WM_ERASEBKGND)
            {
                // 快速调整大小时新露出的区域由窗口类背景刷（白色）填充 → 用户看到白块。
                // 改用应用背景色（Bg 资源）填充并吞掉默认处理：WPF 用 D3D 渲染，不依赖 GDI 擦除背景。
                try
                {
                    if (w != IntPtr.Zero)
                    {
                        if (_bgHBrush == IntPtr.Zero) _bgHBrush = CreateBgBrush();
                        Native.RECT rc;
                        if (_bgHBrush != IntPtr.Zero && Native.GetClientRect(hwnd, out rc)
                            && Native.FillRect(w, ref rc, _bgHBrush))
                        {
                            handled = true;
                            return new IntPtr(1);
                        }
                    }
                }
                catch { }
            }
            if (msg == WM_ENTERSIZEMOVE)
            {
                // 用户手动拖动/拖边框开始：WPF 自己每帧全量重画，整窗重绘兜底只会拖慢响应，全部跳过
                _inUserSizeMove = true;
                EnterContentFollow();
            }
            else if (msg == WM_SIZING && _inUserSizeMove)
            {
                // 只记录最新目标矩形并吞掉本步（窗口不变），由渲染帧统一提交——每帧至多一次尺寸变更+排版
                try
                {
                    _pendingSizingRect = (Native.RECT)System.Runtime.InteropServices.Marshal.PtrToStructure(
                        l, typeof(Native.RECT));
                    _hasPendingSizing = true;
                }
                catch { }
                handled = true;
                return IntPtr.Zero;
            }
            else if (msg == WM_EXITSIZEMOVE)
            {
                // 结束：提交最后的挂起矩形、解除冻结做最终排版，补一次整窗重绘 + 恢复兜底节拍
                ExitContentFollow();
                _inUserSizeMove = false;
                ScheduleMainWindowHeal();
            }
            else if (msg == WM_MOVE || msg == WM_SIZE || msg == WM_WINDOWPOSCHANGED)
            {
                // 窗口被挪动/缩放（含手势拖动、最大化还原、手动拖边框）后，稍后整窗重绘一次做兜底
                ScheduleMainWindowHeal();
            }

            if (msg == UiPing.WM_PING)
            {
                UiPing.OnPingHandled();
                handled = true;
                return IntPtr.Zero;
            }

            if (msg == WM_HOTKEY && w.ToInt32() == HOTKEY_NUMPAD)
            {
                NumpadMode.Toggle("Alt+N 快捷键");
                handled = true;
                return IntPtr.Zero;
            }

            if (msg == WM_HOTKEY && w.ToInt32() == HOTKEY_ABSTOUCH)
            {
                AbsoluteTouchMode.Toggle("Ctrl+Alt+T 快捷键");
                handled = true;
                return IntPtr.Zero;
            }

            if (msg == 0x00FF)
            {
                // 打上忙标记：界面卡顿探针就能区分「卡在触控报文/手势处理」还是别的消息处理
                string prevBusy = UiPing.Busy;
                UiPing.Enter("触控报文处理");
                try
                {
                    long t0 = Stopwatch.GetTimestamp();
                    bool isKeyboard;
                    int frames = _source.ReadReports(l, _onTouchpadFrame, out isKeyboard);
                    if (frames > 0)
                    {
                        OnReportTiming(t0);      // 解析 + 手势处理的整段耗时（注入已挪到后台线程）
                    }
                    else if (isKeyboard)
                    {
                        _engine.NotifyKeystroke();
                    }
                }
                finally { UiPing.Busy = prevBusy; }
                handled = true;
            }
            return IntPtr.Zero;
        }

        private void OnTouchpadFrame(List<Contact> cs, int cc, int mx, int my)
        {
            _reports++;
            _dirty = true;
            if (_ui != null && _ui.Interval.TotalMilliseconds > 40) _ui.Interval = TimeSpan.FromMilliseconds(33);
            _lastReportMs = Environment.TickCount64;

            _contacts = cs ?? new List<Contact>();
            _curMaxX = mx;
            _curMaxY = my;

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

            // 录制画板打开期间：原始触点直送画板，手势引擎暂停
            // （否则画到一半可能触发双指/三指手势动作，比如画个圈直接锁屏）
            if (_recorder != null) _recorder.Feed(cs, mx, my);
            else _engine.OnSample(_contacts, cc, mx, my);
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
            if (_recorder != null) _recorder.Tick(nowMs);

            // 单指静止等待触发按住期间保持 30fps，否则手指静止无报文时定时器会降到 100ms，触发明显变慢
            bool tlPending = _engine.TouchLeftPending;
            if (tlPending && _ui.Interval.TotalMilliseconds > 33)
                _ui.Interval = TimeSpan.FromMilliseconds(33);
            // 手离开 300ms 后把定时器降频，空闲时不再 30fps 空转
            if (nowMs - _lastReportMs > 300 && !tlPending && _ui.Interval.TotalMilliseconds < 90)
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

            // 设备可能被重新枚举：长时间没有报文时后台重扫一次。
            // 枚举 HID + CreateFile 同步跑要 12~43ms，原先放在界面线程上每几秒就卡一下（还会拖慢鼠标钩子/重绘），
            // 现在整个扫描在后台线程完成，界面线程只做毫秒级的登记。没有设备时扫得勤一些（3s），已有设备 8s 一次。
            if (nowMs - _lastRescanMs > (_source.DeviceCount == 0 ? 3000 : 8000) && nowMs - _lastReportMs > 2000)
            {
                _lastRescanMs = nowMs;
                _source.StartBackgroundRescan(() =>
                {
                    try { Dispatcher.BeginInvoke(new Action(OnBackgroundRescanDone)); } catch { }
                });
            }

            // 每 250ms 检测一次前台窗口（程序/最大化/全屏），驱动多情景方案自动切换与视频模式自动联动
            if (nowMs - _lastScenePollMs >= 250)
            {
                _lastScenePollMs = nowMs;
                bool hasScenes = _engine.S.SceneProfiles != null && _engine.S.SceneProfiles.Count > 0;
                if (_engine.S.Enabled && (hasScenes || _engine.S.EffectiveScene != null || _engine.S.VideoAutoEnable || SceneManager.VideoAutoActivated))
                {
                    _lastFgState = ForegroundApp.GetForegroundWindowState();
                    SceneManager.Evaluate(_engine.S, _lastFgState);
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
                // 迷你窗展示当前“生效方案”的边缘宽度与防误触配置（而非正在编辑的方案）
                var effSc = _engine.S.EffectiveScene;
                _mini.Pad.PalmOn = effSc != null && effSc.PalmGuard.HasValue ? effSc.PalmGuard.Value : _engine.S.PalmGuard;
                _mini.Pad.ExtraPalmZones = effSc != null && effSc.PalmZones != null ? effSc.PalmZones : _engine.S.ExtraPalmZones;
                _mini.Pad.VideoPreview = VideoMode.On;
                _mini.Pad.VideoBand = _engine.S.VideoBand;
                _mini.Pad.VideoImmersive = _engine.S.VideoImmersive;
                _mini.UpdateState(_contacts, _curMaxX, _curMaxY, _lastRate, _gapP50, _procP50,
                                  _maxContacts, _source.DeviceCount, _contacts.Count,
                                  effSc != null && effSc.BandL.HasValue ? effSc.BandL.Value : _engine.S.BandL,
                                  effSc != null && effSc.BandR.HasValue ? effSc.BandR.Value : _engine.S.BandR,
                                  effSc != null && effSc.BandT.HasValue ? effSc.BandT.Value : _engine.S.BandT,
                                  effSc != null && effSc.BandB.HasValue ? effSc.BandB.Value : _engine.S.BandB);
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
            _tray = new Tray(_engine.S.Enabled, _mini != null, _engine.S.AutoCheckUpdates, _engine.S.HudVisible, _engine.S.SoundFeedback);
            _tray.OpenClicked += ShowMain;
            _tray.MiniClicked += ToggleMini;
            _tray.UpdateClicked += () => { ShowMain(); OnUpdateClick(null, null); };
            _tray.AutoUpdateToggled += OnAutoUpdateToggled;
            _tray.VideoModeClicked += ToggleVideoModeManual;
            _tray.SceneModeSelected += OnTraySceneModeSelected;
            _tray.NumpadModeClicked += () => NumpadMode.Toggle("托盘菜单");
            _tray.AbsTouchModeClicked += () => AbsoluteTouchMode.Toggle("托盘菜单");
            _tray.HudClicked += () => { ChkHud.IsChecked = !_engine.S.HudVisible; };
            _tray.SoundClicked += () => { ChkSound.IsChecked = !_engine.S.SoundFeedback; };
            _tray.EnabledToggled += () =>
            {
                bool on = !(_engine.S.Enabled);
                _engine.S.Enabled = on;
                ChkEnabled.IsChecked = on;      // 走 OnEnabledChanged 统一处理
                _engine.S.Save();
            };
            _tray.RestartAsAdminClicked += RestartAsAdministrator;
            _tray.ExitClicked += () => { _reallyExit = true; ExitApp(); };
            UpdateTrayState();
            _tray.SetVideoMode(VideoMode.On);
            _tray.SetNumpadMode(NumpadMode.On);
            _tray.SetAbsTouchMode(AbsoluteTouchMode.On);
        }

        private void SyncNumpadHotkey()
        {
            if (_mainHwnd == IntPtr.Zero) return;
            bool want = _engine.S.NumpadHotkey;
            if (want && !_numpadHotkeyRegistered)
            {
                _numpadHotkeyRegistered = Native.RegisterHotKey(_mainHwnd, HOTKEY_NUMPAD, MOD_ALT | MOD_NOREPEAT, VK_N);
                LogTrace(_numpadHotkeyRegistered ? "已注册数字小键盘全局热键 Alt+N" : "全局热键 Alt+N 注册失败（可能被其他程序占用）");
            }
            else if (!want && _numpadHotkeyRegistered)
            {
                Native.UnregisterHotKey(_mainHwnd, HOTKEY_NUMPAD);
                _numpadHotkeyRegistered = false;
                LogTrace("已注销数字小键盘全局热键 Alt+N");
            }
        }

        /// <summary>
        /// 调整键用到 Copilot 键时启用拦截守卫：吞掉固件发出的 F23 并补发未分配键，
        /// 防止按住 Copilot 做缩放手势时系统拉起 Copilot 或松开 Win 弹出开始菜单。其它配置下不装任何键盘钩子。
        /// </summary>
        private void SyncCopilotGuard()
        {
            bool want = _engine != null && _engine.S != null && _engine.S.Enabled
                        && DragResizeModifier.UsesCopilot(_engine.S.WindowDragResizeKey);
            try
            {
                if (want && !CopilotGuard.Active)
                {
                    bool ok = CopilotGuard.Start();
                    LogTrace(ok ? "Copilot 键拦截已启用（吞掉 F23，不拉系统 Copilot）"
                                : "Copilot 键拦截启动失败（按 Copilot 仍可作调整键，但系统 Copilot 可能同时响应）");
                }
                else if (!want && CopilotGuard.Active)
                {
                    CopilotGuard.Stop();
                    LogTrace("Copilot 键拦截已停用");
                }
            }
            catch (Exception ex)
            {
                LogTrace("Copilot 键拦截异常：" + ex.Message);
            }
        }

        private bool _confirmingAbsTouch;

        private bool OnConfirmAbsTouchEnable(string reason)
        {
            if (_engine != null && _engine.S != null && _engine.S.AbsTouchWarningDismissed)
                return true;
            if (_confirmingAbsTouch) return false;

            Func<bool> ask = () =>
            {
                if (_confirmingAbsTouch) return false;
                _confirmingAbsTouch = true;
                try
                {
                    bool dismiss;
                    bool ok = ActionDialog.ConfirmAbsoluteTouchEnable(this, _engine.S.AbsTouchHotkey, out dismiss);
                    if (ok && dismiss)
                    {
                        _engine.S.AbsTouchWarningDismissed = true;
                        _engine.S.Save();
                    }
                    if (!ok) LogTrace("已取消开启全屏触控（" + (reason ?? "用户取消") + "）");
                    return ok;
                }
                finally
                {
                    _confirmingAbsTouch = false;
                }
            };

            if (Dispatcher.CheckAccess()) return ask();
            return Dispatcher.Invoke(ask);
        }

        private void SyncAbsTouchHotkey()
        {
            if (_mainHwnd == IntPtr.Zero) return;
            bool want = _engine.S.AbsTouchHotkey;
            if (want && !_absTouchHotkeyRegistered)
            {
                _absTouchHotkeyRegistered = Native.RegisterHotKey(_mainHwnd, HOTKEY_ABSTOUCH, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, VK_T);
                LogTrace(_absTouchHotkeyRegistered ? "已注册全屏触控全局热键 Ctrl+Alt+T" : "全局热键 Ctrl+Alt+T 注册失败（可能被其他程序占用）");
            }
            else if (!want && _absTouchHotkeyRegistered)
            {
                Native.UnregisterHotKey(_mainHwnd, HOTKEY_ABSTOUCH);
                _absTouchHotkeyRegistered = false;
                LogTrace("已注销全屏触控全局热键 Ctrl+Alt+T");
            }
        }

        private void OnSessionSwitch(object sender, Microsoft.Win32.SessionSwitchEventArgs e)
        {
            if (e.Reason == Microsoft.Win32.SessionSwitchReason.SessionLock
                || e.Reason == Microsoft.Win32.SessionSwitchReason.ConsoleDisconnect
                || e.Reason == Microsoft.Win32.SessionSwitchReason.RemoteDisconnect)
            {
                if (AbsoluteTouchMode.On) AbsoluteTouchMode.Set(false, "系统锁屏自动退出");
            }
        }

        private void OnAbsTouchModeChanged(bool on, string reason)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => OnAbsTouchModeChanged(on, reason)));
                return;
            }

            if (_tray != null) _tray.SetAbsTouchMode(on);
            TxtAbsTouchMode.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            AbsoluteTouchOverlay.Sync(on && _engine.S.AbsTouchOverlay);
            SyncModeTabDots();

            string targetDesc = _engine.S.AbsTouchTarget == "window" ? "当前活动窗口"
                              : _engine.S.AbsTouchTarget == "primary" ? "主屏幕" : "当前屏幕";
            string detail = on
                ? "映射目标：" + targetDesc + " · 纯触屏语义（单指滑屏/长按右键/双指缩放）· Ctrl+Alt+T 随时退出"
                : (string.IsNullOrEmpty(reason) ? "触控板已恢复正常光标与日常手势" : reason + "，触控板已恢复正常");
            Toast.Show(on ? "全屏触控（实验）已开启" : "全屏触控（实验）已关闭", detail);
            OnNotify(on ? "全屏触控（实验）：开（Ctrl+Alt+T 随时退出）" : "全屏触控（实验）：关");
            if (_tab == "abstouch") BuildBindings();
        }

        private void OnAbsTouchVisualUpdated(AbsTouchVisualFrame frame)
        {
            if (frame == null || !_engine.S.AbsTouchOverlay) return;
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => OnAbsTouchVisualUpdated(frame)));
                return;
            }
            AbsoluteTouchOverlay.UpdateFrame(frame);
        }

        private void OnAbsTouchFeedback(string msg)
        {
            if (string.IsNullOrEmpty(msg)) return;
            LogTrace("全屏触控：" + msg);
        }

        private void OnNumpadModeChanged(bool on, string reason)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => OnNumpadModeChanged(on, reason)));
                return;
            }

            if (_tray != null) _tray.SetNumpadMode(on);
            TxtNumpadMode.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            NumpadOverlay.Sync(on, _engine.S);
            SyncPadVideoView();
            SyncModeTabDots();

            string detail = on
                ? "落指瞄准 · 抬指上屏 · 滑出外圈取消 · 双指滚动 · 三指轻拍或 Alt+N 退出"
                : (string.IsNullOrEmpty(reason) ? "触控板已恢复正常光标与日常手势" : reason + "，触控板已恢复正常");
            Toast.Show(on ? "数字小键盘已开启" : "数字小键盘已关闭", detail);
            OnNotify(on ? "数字小键盘：开（Alt+N / 三指轻拍可随时退出）" : "数字小键盘：关");
            if (_tab == "numpad") BuildBindings();
        }

        private void OnNumpadStateUpdated(NumpadVisualState st)
        {
            if (st == null) return;
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => OnNumpadStateUpdated(st)));
                return;
            }
            NumpadOverlay.UpdateState(st);
        }

        private void OnNumpadKeyCommitted(string keyId, string label)
        {
            LogTrace("数字小键盘输入：" + label + " (" + keyId + ")");
        }

        private void OnVideoModeChanged(bool on)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => OnVideoModeChanged(on)));
                return;
            }

            // 若由右上角双击/手势等非自动路径关闭了自动开启的视频模式，记录当前窗口抑制避免 250ms 后被自动重新拉起
            if (!on && SceneManager.VideoAutoActivated)
            {
                string autoKey = (_engine.S.EffectiveScene != null && _engine.S.EffectiveScene.AutoVideoMode)
                    ? ("scene:" + _engine.S.EffectiveScene.Id)
                    : (_engine.S.VideoAutoEnable ? "video:auto" : "");
                SceneManager.OnManualVideoModeChanged(false, _lastFgState.Hwnd, autoKey);
            }

            if (_tray != null) _tray.SetVideoMode(on);
            TxtVideoMode.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            VideoBadge.Sync(on && _engine.S.VideoStatusBadge, _engine.S.VideoImmersive);
            SyncPadVideoView();
            SyncModeTabDots();
            Toast.Show(on ? "视频模式已开启" : "视频模式已关闭",
                       on ? "底边进度/暂停 · 左右亮度/音量 · 顶边倍速 · 右上角双击退出"
                          : "所有边缘已恢复日常手势");
            OnNotify(on ? "视频模式：开" : "视频模式：关");
            if (_tab == "video") BuildBindings();
        }

        private void SyncPadVideoView()
        {
            Pad.NumpadPreview = _tab == "numpad" || NumpadMode.On;
            Pad.NumpadMargin = _engine.S.NumpadMargin;
            Pad.NumpadRightAlign = _engine.S.NumpadRightAlign;
            Pad.VideoPreview = !Pad.NumpadPreview && (_tab == "video" || VideoMode.On);
            Pad.VideoBand = _engine.S.VideoBand;
            Pad.VideoImmersive = _engine.S.VideoImmersive;
            Pad.InvalidateVisual();
            if (_mini != null)
            {
                _mini.Pad.NumpadPreview = NumpadMode.On;
                _mini.Pad.NumpadMargin = _engine.S.NumpadMargin;
                _mini.Pad.NumpadRightAlign = _engine.S.NumpadRightAlign;
                _mini.Pad.VideoPreview = !NumpadMode.On && VideoMode.On;
                _mini.Pad.VideoBand = _engine.S.VideoBand;
                _mini.Pad.VideoImmersive = _engine.S.VideoImmersive;
                _mini.Pad.InvalidateVisual();
            }
        }

        private void OnVideoFeedback(VideoFeedback f)
        {
            if (f == null) return;
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => OnVideoFeedback(f)));
                return;
            }

            if (f.Percent >= 0) Toast.ShowProgressText(f.Title, f.Detail, f.Percent);
            else Toast.Show(f.Title, f.Detail);
        }

        private void OpenProfileDialog()
        {
            var dlg = new ProfileDialog(_engine.S, OnProfileApplied) { Owner = this };
            dlg.ShowDialog();
        }

        private void OnProfileApplied()
        {
            ApplySettings();
            BuildBindings();
            UpdateTrayState();
            OnNotify("配置方案已更新");
            Toast.Show("配置方案已更新", "手势映射和阈值已刷新");
        }

        private void UpdateTrayState()
        {
            if (_tray != null) _tray.SetState(_engine.S.Enabled, _mini != null, _engine.S.AutoCheckUpdates);
            if (_tray != null)
            {
                _tray.SetHudShown(_engine.S.HudVisible);
                _tray.SetSoundOn(_engine.S.SoundFeedback);
                _tray.UpdateSceneMenu(_engine.S.SceneProfiles, _engine.S.ActiveSceneMode, _engine.S.EffectiveScene);
            }
            SyncSceneStatusUi();
        }

        private void ToggleVideoModeManual()
        {
            bool next = !VideoMode.On;
            string autoKey = (_engine.S.EffectiveScene != null && _engine.S.EffectiveScene.AutoVideoMode)
                ? ("scene:" + _engine.S.EffectiveScene.Id)
                : (_engine.S.VideoAutoEnable ? "video:auto" : "");
            SceneManager.OnManualVideoModeChanged(next, _lastFgState.Hwnd, autoKey);
            VideoMode.Set(next);
        }

        private void OnTraySceneModeSelected(string mode)
        {
            SetActiveSceneMode(mode);
        }

        private void SetActiveSceneMode(string mode)
        {
            _engine.S.ActiveSceneMode = string.IsNullOrWhiteSpace(mode) ? "auto" : mode.Trim();
            _engine.S.Save();
            _lastFgState = ForegroundApp.GetForegroundWindowState();
            SceneManager.Evaluate(_engine.S, _lastFgState, force: true);
            UpdateTrayState();
            SyncSceneEditBar();
            if (_tab == "sync") RebuildSyncScenesUi();
            if (_tab == "edge" || _tab == "tap" || _tab == "pad") BuildBindings();
            GestureHud.Refresh(_engine.S);

            string desc = string.Equals(_engine.S.ActiveSceneMode, "auto", StringComparison.OrdinalIgnoreCase)
                ? "触控板方案：自动匹配"
                : string.Equals(_engine.S.ActiveSceneMode, "global", StringComparison.OrdinalIgnoreCase)
                    ? "触控板方案：已锁定通用方案"
                    : ("触控板方案：已锁定「" + (_engine.S.EffectiveScene != null ? _engine.S.EffectiveScene.Name : "通用") + "」");
            OnNotify(desc);
            Toast.Show("触控板方案已切换", desc);
        }

        private void OnActiveSceneChanged(SceneProfile scene, string reason)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => OnActiveSceneChanged(scene, reason)));
                return;
            }
            SyncSceneStatusUi();
            if (_tray != null) _tray.UpdateSceneMenu(_engine.S.SceneProfiles, _engine.S.ActiveSceneMode, scene);
            GestureHud.Refresh(_engine.S);
            LogTrace("触控板方案切换 → " + (scene != null ? scene.Name : "通用方案") + "（" + reason + "）");
        }

        private void SyncSceneStatusUi()
        {
            if (TxtSceneMode == null) return;
            var eff = _engine.S.EffectiveScene;
            string mode = string.IsNullOrWhiteSpace(_engine.S.ActiveSceneMode) ? "auto" : _engine.S.ActiveSceneMode;
            bool lockedGlobal = string.Equals(mode, "global", StringComparison.OrdinalIgnoreCase);
            if (eff != null)
            {
                bool locked = !string.Equals(mode, "auto", StringComparison.OrdinalIgnoreCase);
                TxtSceneMode.Text = "● 方案：" + eff.Name + (locked ? "（锁定）" : "（自动）");
                TxtSceneMode.Visibility = Visibility.Visible;
            }
            else if (lockedGlobal && _engine.S.SceneProfiles != null && _engine.S.SceneProfiles.Count > 0)
            {
                TxtSceneMode.Text = "● 方案：通用（锁定）";
                TxtSceneMode.Visibility = Visibility.Visible;
            }
            else
            {
                TxtSceneMode.Visibility = Visibility.Collapsed;
            }
        }

        /// <summary>弹出全屏十字准星拾取遮罩，返回用户单击选中的程序进程名与友好名称。</summary>
        private bool TryPickApplication(out string proc, out string friendly)
        {
            proc = "";
            friendly = "";
            try
            {
                var picker = new AppPickerWindow();
                if (IsVisible) picker.Owner = this;
                bool? ok = picker.ShowDialog();
                if (ok == true && !string.IsNullOrEmpty(picker.PickedProcess))
                {
                    proc = picker.PickedProcess;
                    friendly = picker.PickedFriendly ?? "";
                    return true;
                }
            }
            catch (Exception ex)
            {
                LogTrace("程序拾取失败：" + ex.Message);
            }
            return false;
        }

        private static void RefreshSceneProcFriendly(SceneProfile sp, TextBlock hint)
        {
            if (hint == null) return;
            if (sp == null || sp.Processes == null || sp.Processes.Count == 0)
                hint.Text = "当前未选择程序（留空 = 匹配任意程序）；点击「+ 拾取程序」后鼠标变为十字准星，单击目标窗口即可";
            else
                hint.Text = "已选：" + string.Join("、", sp.Processes.ConvertAll(x => ForegroundApp.GetAppDisplayLabel(x)));
        }

        private void InitAutostartOnLaunch()
        {
            try
            {
                bool adminManaged = Tray.IsAdministrator() && _engine.S.RunAsAdministrator;
                if (!adminManaged)
                {
                    if (_engine.S.StartWithWindows) Autostart.Set(true);
                    else Autostart.SyncIfEnabled();
                }

                // 管理员实例：对齐登录提权计划任务（开启则创建/刷新，关闭则删除并恢复普通自启）
                if (Tray.IsAdministrator())
                {
                    bool runAsAdmin = _engine.S.RunAsAdministrator;
                    bool startWithWin = _engine.S.StartWithWindows;
                    System.Threading.Tasks.Task.Run(() => AdminAutostart.SyncAtStartup(runAsAdmin, startWithWin));
                }
            }
            catch (Exception ex)
            {
                LogTrace("初始化开机自启失败：" + ex.Message);
            }
        }

        private void UpdateAdminUi()
        {
            if (ChkAdmin == null) return;
            bool admin = Tray.IsAdministrator();
            bool pref = _engine != null && _engine.S != null && _engine.S.RunAsAdministrator;
            _adminUiSync = true;
            try { ChkAdmin.IsChecked = pref; }
            finally { _adminUiSync = false; }
            ChkAdmin.IsEnabled = !_adminBusy && !_exiting;
            ChkAdmin.ToolTip = _adminBusy
                ? "正在切换权限并重启 EdgePad…"
                : admin
                    ? (pref
                        ? "管理员模式已开启：登录 Windows 后自动以管理员权限静默启动（无需 UAC）。关闭开关将重启为普通权限"
                        : "当前以管理员身份运行（未记住）。打开开关后，以后登录 Windows 也会自动以管理员权限启动")
                    : (pref
                        ? "已记住管理员模式但当前是普通权限（可能取消了 UAC）。关闭开关可取消记忆"
                        : "管理员模式未开启：打开开关会请求管理员权限并重启 EdgePad，之后登录 Windows 仍自动以管理员启动");
        }

        private void OnAdminToggleChanged(object sender, RoutedEventArgs e)
        {
            if (_applying || _adminUiSync || _adminBusy || _exiting) return;
            bool want = ChkAdmin.IsChecked == true;
            bool admin = Tray.IsAdministrator();
            if (want == _engine.S.RunAsAdministrator) return;

            _adminBusy = true;
            UpdateAdminUi();

            if (want)
            {
                // 打开管理员开关：记住选择；当前不是管理员时隐藏旧窗口、请求 UAC 并立即退出旧进程
                _engine.S.RunAsAdministrator = true;
                _engine.S.Save();
                if (!admin)
                {
                    if (!LaunchElevatedRelaunch())
                    {
                        _engine.S.RunAsAdministrator = false;
                        _engine.S.Save();
                        _adminBusy = false;
                        UpdateAdminUi();
                    }
                    return;
                }

                // 已经是管理员（例如托盘里临时提权启动）→ 后台对齐计划任务，不阻塞界面线程
                bool startWithWin = _engine.S.StartWithWindows;
                System.Threading.Tasks.Task.Run(() =>
                {
                    string err = "";
                    bool ok = startWithWin ? AdminAutostart.Enable(out err) : AdminAutostart.Disable(out err);
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (_exiting) return;
                        if (startWithWin)
                        {
                            OnNotify(ok
                                ? "管理员模式已开启：重启电脑后仍会自动以管理员权限启动"
                                : ("管理员模式已开启，但登录自启任务创建失败：" + err));
                            LogTrace("管理员登录自启任务：" + (ok ? "已创建" : ("失败 " + err)));
                        }
                        else
                        {
                            OnNotify("管理员模式已开启（开机启动已关闭，手动启动时将请求管理员权限）");
                        }
                        _adminBusy = false;
                        UpdateAdminUi();
                    }));
                });
                return;
            }

            // 关闭管理员开关：取消记忆，后台删除提权任务并恢复普通开机自启；管理员会话中再降权重启
            _engine.S.RunAsAdministrator = false;
            _engine.S.Save();
            bool restoreStartup = _engine.S.StartWithWindows;
            System.Threading.Tasks.Task.Run(() =>
            {
                string derr;
                bool removed = AdminAutostart.Disable(out derr);
                if (restoreStartup) Autostart.Set(true);
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_exiting) return;
                    if (!removed) LogTrace("删除管理员登录自启任务失败：" + derr);
                    if (admin)
                    {
                        if (!LaunchAsNormalUserRelaunch())
                        {
                            _adminBusy = false;
                            UpdateAdminUi();
                            OnNotify("已关闭管理员模式，下次启动起以普通权限运行");
                        }
                        return;
                    }
                    _adminBusy = false;
                    UpdateAdminUi();
                    OnNotify("已关闭管理员模式");
                }));
            });
        }

        private void RestoreAfterFailedAdminLaunch(bool wasVisible, WindowState prevState)
        {
            _adminBusy = false;
            if (wasVisible)
            {
                try
                {
                    Show();
                    WindowState = prevState;
                    Activate();
                }
                catch { }
            }
            UpdateAdminUi();
        }

        /// <summary>
        /// 以管理员身份重启当前程序（UAC 提权）。返回 false 表示用户取消或启动失败。
        /// 请求 UAC 前立即隐藏并锁住旧窗口：旧进程退出前无法再次点击，避免拉起多个提权实例。
        /// </summary>
        private bool LaunchElevatedRelaunch()
        {
            if (Tray.IsAdministrator()) return false;
            try { _engine.S.Save(); } catch { }

            string exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe))
            {
                try { exe = Process.GetCurrentProcess().MainModule?.FileName; } catch { }
            }
            if (string.IsNullOrEmpty(exe)) return false;

            bool wasVisible = IsVisible;
            WindowState prevState = WindowState;
            _adminBusy = true;
            UpdateAdminUi();
            try { Hide(); } catch { }

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = wasVisible ? "--relaunch --admin-attempt" : "--relaunch --admin-attempt --tray",
                    UseShellExecute = true,
                    Verb = "runas"
                };
                Process.Start(psi);
                LogTrace("正在以管理员身份重启 EdgePad…");
                _reallyExit = true;
                ExitApp();
                return true;
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                // 用户在 UAC 弹窗点击了「否」，恢复当前普通进程窗口
                LogTrace("已取消以管理员身份重启");
                RestoreAfterFailedAdminLaunch(wasVisible, prevState);
                return false;
            }
            catch (Exception ex)
            {
                LogTrace("以管理员身份重启失败：" + ex.Message);
                RestoreAfterFailedAdminLaunch(wasVisible, prevState);
                return false;
            }
        }

        /// <summary>从管理员进程降权重启：复制桌面 Shell（explorer.exe）的中完整性令牌带参启动，避免子进程继承管理员令牌。</summary>
        private bool LaunchAsNormalUserRelaunch()
        {
            try { _engine.S.Save(); } catch { }
            string exe = Autostart.ExePath;
            if (string.IsNullOrEmpty(exe)) return false;
            bool wasVisible = IsVisible;
            WindowState prevState = WindowState;
            _adminBusy = true;
            UpdateAdminUi();
            try { Hide(); } catch { }
            try
            {
                string args = wasVisible ? "--relaunch" : "--relaunch --tray";
                string err;
                if (!AdminAutostart.LaunchAsDesktopUser(exe, args, out err))
                {
                    LogTrace("以普通权限重启失败：" + err);
                    RestoreAfterFailedAdminLaunch(wasVisible, prevState);
                    return false;
                }
                LogTrace("正在以普通权限重启 EdgePad…");
                _reallyExit = true;
                ExitApp();
                return true;
            }
            catch (Exception ex)
            {
                LogTrace("以普通权限重启失败：" + ex.Message);
                RestoreAfterFailedAdminLaunch(wasVisible, prevState);
                return false;
            }
        }

        private void RestartAsAdministrator()
        {
            if (_adminBusy) return;
            LaunchElevatedRelaunch();
        }

        private void OnAutoUpdateToggled()
        {
            _engine.S.AutoCheckUpdates = !_engine.S.AutoCheckUpdates;
            _engine.S.Save();
            UpdateTrayState();
            OnNotify(_engine.S.AutoCheckUpdates ? "已开启启动时自动检查更新" : "已关闭自动检查更新");
        }

        private void ShowMain()
        {
            if (_mini != null) CloseMini();
            ShowInTaskbar = true;
            Show();
            WindowState = WindowState.Normal;
            Activate();
            ScheduleMainWindowHeal();
        }

        internal void CaptureTabPng(string tab, string outPath)
        {
            SetTab(tab);
            if (tab == "video") VideoMode.Set(true);
            UpdateLayout();
            var root = Content as FrameworkElement;
            if (root == null) return;
            root.Measure(new Size(ActualWidth, ActualHeight));
            root.Arrange(new Rect(0, 0, root.ActualWidth > 0 ? root.ActualWidth : 1164, root.ActualHeight > 0 ? root.ActualHeight : 721));
            root.UpdateLayout();
            double scale = 1.5;
            int pw = (int)Math.Round(root.ActualWidth * scale);
            int ph = (int)Math.Round(root.ActualHeight * scale);
            var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(pw, ph, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            rtb.Render(root);
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
            using (var fs = File.Create(outPath)) enc.Save(fs);
            if (tab == "video") VideoMode.Set(false);
        }

        internal void ForceCloseForShot()
        {
            _reallyExit = true;
            ExitApp();
        }

        /// <summary>第二次双击 exe 时，已有实例（可能是托盘里的）把主界面亮到前台。</summary>
        internal void ShowFromSecondInstance()
        {
            // 正在切换管理员模式/退出中（窗口已隐藏并即将重启）：忽略再次启动的唤出请求，
            // 避免旧窗口重新冒出来或弹出多个窗口
            if (_exiting || _adminBusy) return;
            ShowMain();
            try { Topmost = true; Topmost = false; } catch { }
            Activate();
            LogTrace("第二实例唤出主界面");
        }

        /// <summary>隐藏到托盘（不退出）。tip=false 时不弹气泡，用于静默启动。</summary>
        private void HideToTray(bool showTip)
        {
            if (_resizeKeyRecording) CancelDragResizeKeyRecording();   // 防止钩子留在后台吞键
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
            if (_resizeKeyRecording) { try { StopDragResizeKeyRecording(); } catch { } }
            try { Hide(); } catch { }   // 立即从屏幕/任务栏消失，清理与退出期间用户无法再点到窗口

            try { if (_updateCts != null) _updateCts.Cancel(); } catch { }
            try { _engine.Shutdown(); } catch { }
            try { _engine.S.Save(); } catch { }
            try { VideoMode.Changed -= OnVideoModeChanged; } catch { }
            try { VideoMode.Feedback -= OnVideoFeedback; } catch { }
            try { VideoMode.EndScrub(); } catch { }
            try { VideoBadge.HideBadge(); } catch { }
            try { NumpadMode.Changed -= OnNumpadModeChanged; } catch { }
            try { NumpadMode.StateUpdated -= OnNumpadStateUpdated; } catch { }
            try { NumpadMode.KeyCommitted -= OnNumpadKeyCommitted; } catch { }
            try { NumpadMode.Set(false); } catch { }
            try { NumpadOverlay.HideOverlay(); } catch { }
            try { Microsoft.Win32.SystemEvents.SessionSwitch -= OnSessionSwitch; } catch { }
            try { AbsoluteTouchMode.ConfirmEnable = null; } catch { }
            try { AbsoluteTouchMode.Changed -= OnAbsTouchModeChanged; } catch { }
            try { AbsoluteTouchMode.VisualUpdated -= OnAbsTouchVisualUpdated; } catch { }
            try { AbsoluteTouchMode.ActionFeedback -= OnAbsTouchFeedback; } catch { }
            try { TouchInjector.Log -= LogTrace; } catch { }
            try { AbsoluteTouchMode.Set(false, "程序退出"); } catch { }
            try { AbsoluteTouchOverlay.CloseOverlay(); } catch { }
            try { TouchInjector.Shutdown(); } catch { }
            try
            {
                if (_absTouchHotkeyRegistered && _mainHwnd != IntPtr.Zero)
                {
                    Native.UnregisterHotKey(_mainHwnd, HOTKEY_ABSTOUCH);
                    _absTouchHotkeyRegistered = false;
                }
            }
            catch { }
            try { RadialMenuMode.Changed -= OnRadialModeChanged; } catch { }
            try { RadialMenuMode.StateUpdated -= OnRadialStateUpdated; } catch { }
            try { RadialMenuMode.ActionExecuted -= OnRadialActionExecuted; } catch { }
            try { RadialMenuMode.ResetAll(); } catch { }
            try { RadialOverlay.ShutdownOverlay(); } catch { }
            try
            {
                if (_numpadHotkeyRegistered && _mainHwnd != IntPtr.Zero)
                {
                    Native.UnregisterHotKey(_mainHwnd, HOTKEY_NUMPAD);
                    _numpadHotkeyRegistered = false;
                }
            }
            catch { }
            try { CopilotGuard.Stop(); } catch { }
            try { if (_source != null) _source.Dispose(); } catch { }
            try { if (_magnifier != null) { _magnifier.Dispose(); _magnifier = null; } } catch { }
            try { ClickSuppressor.Uninstall(); } catch { }
            try { MouseAction.ReleaseHeld(); } catch { }

            var mini = _mini;
            _mini = null;
            if (mini != null) { try { mini.Close(); } catch { } }

            Injector.Flush(300);
            Injector.Shutdown();
            Brightness.Changed -= OnBrightnessChanged;
            Brightness.Shutdown();

            if (_tray != null) { _tray.Dispose(); _tray = null; }
            GestureHud.CloseHud();
            SoundFx.Shutdown();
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
            bool admin = Tray.IsAdministrator();

            if (!on)
            {
                bool ok = Autostart.Set(false);
                if (!ok)
                {
                    _applying = true;
                    ChkStartup.IsChecked = !on;
                    _applying = false;
                    OnNotify("开机启动设置失败（注册表写入被拒绝）");
                    return;
                }
                _engine.S.StartWithWindows = false;
                _engine.S.Save();
                OnNotify("已取消开机启动");
                if (admin)
                {
                    System.Threading.Tasks.Task.Run(() =>
                    {
                        string derr;
                        if (!AdminAutostart.Disable(out derr))
                            LogTrace("删除管理员登录自启任务失败：" + derr);
                    });
                }
                return;
            }

            if (_engine.S.RunAsAdministrator && admin)
            {
                ChkStartup.IsEnabled = false;
                System.Threading.Tasks.Task.Run(() =>
                {
                    string err;
                    bool taskOk = AdminAutostart.Enable(out err);
                    bool fallbackOk = !taskOk && Autostart.Set(true);
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (_exiting) return;
                        ChkStartup.IsEnabled = true;
                        if (taskOk)
                        {
                            _engine.S.StartWithWindows = true;
                            _engine.S.Save();
                            OnNotify("已设为开机启动（管理员权限静默启动）");
                        }
                        else if (fallbackOk)
                        {
                            _engine.S.StartWithWindows = true;
                            _engine.S.Save();
                            OnNotify("已设为开机启动（普通权限；管理员计划任务创建失败）");
                            LogTrace("管理员计划任务创建失败：" + err);
                        }
                        else
                        {
                            _applying = true;
                            ChkStartup.IsChecked = false;
                            _applying = false;
                            OnNotify("开机启动设置失败");
                        }
                    }));
                });
                return;
            }

            if (!Autostart.Set(true))
            {
                _applying = true;
                ChkStartup.IsChecked = !on;
                _applying = false;
                OnNotify("开机启动设置失败（注册表写入被拒绝）");
                return;
            }
            _engine.S.StartWithWindows = true;
            _engine.S.Save();
            OnNotify("已设为开机启动（托盘静默启动）");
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

            _mini.Pad.NumpadPreview = NumpadMode.On;
            _mini.Pad.NumpadMargin = _engine.S.NumpadMargin;
            _mini.Pad.NumpadRightAlign = _engine.S.NumpadRightAlign;
            _mini.Pad.VideoPreview = !NumpadMode.On && VideoMode.On;
            _mini.Pad.VideoBand = _engine.S.VideoBand;
            _mini.Pad.VideoImmersive = _engine.S.VideoImmersive;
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

        // ---------------- 更新 ----------------

        private async void AutoCheckForUpdates()
        {
            if (!_engine.S.AutoCheckUpdates) return;
            await CheckForUpdatesAsync(true);
        }

        private async Task CheckForUpdatesAsync(bool silent)
        {
            if (_checkingUpdate || _downloadingUpdate || _exiting) return;
            _checkingUpdate = true;
            try
            {
                if (!silent)
                {
                    BtnUpdate.IsEnabled = false;
                    TxtStatus.Text = "正在检查更新…";
                }

                var info = await Updates.CheckAsync(CancellationToken.None);
                if (info == null)
                {
                    _pendingUpdate = null;
                    SetUpdateButton("检查更新", false);
                    if (!silent)
                    {
                        TxtStatus.Text = "已是最新版本 v" + Updates.CurrentVersionText;
                        Toast.Show("已是最新版本", "当前 v" + Updates.CurrentVersionText);
                    }
                    else LogTrace("更新检查：已是最新版本");
                    return;
                }

                _pendingUpdate = info;
                SetUpdateButton("更新到 v" + info.VersionText, true);

                if (!silent)
                {
                    TxtStatus.Text = "发现新版本 " + info.Tag + "（" + info.SizeText + "），点右下角按钮立即更新";
                }
                else if (!_updateNotified)
                {
                    _updateNotified = true;
                    TxtStatus.Text = DateTime.Now.ToString("HH:mm:ss") + "  发现新版本 " + info.Tag + "，点右下角「更新到 v" + info.VersionText + "」";
                    if (_tray != null)
                        _tray.Notify("EdgePad 有新版本", "v" + info.VersionText + " 已发布。打开主界面，点「更新到 v" + info.VersionText + "」即可一键升级。");
                }

                LogTrace("更新检查：发现 " + info.Tag + "（" + info.SizeText + "）");
            }
            catch (Exception ex)
            {
                LogTrace("更新检查失败：" + ex.Message);
                if (!silent)
                {
                    TxtStatus.Text = "检查更新失败：" + ex.Message;
                    Toast.Show("检查更新失败", ex.Message);
                }
            }
            finally
            {
                _checkingUpdate = false;
                if (!_exiting) BtnUpdate.IsEnabled = true;
            }
        }

        private async void OnUpdateClick(object sender, RoutedEventArgs e)
        {
            if (_checkingUpdate || _downloadingUpdate || _exiting) return;

            var info = _pendingUpdate;
            if (info == null)
            {
                await CheckForUpdatesAsync(false);
                if (_pendingUpdate == null) return;
                info = _pendingUpdate;
            }

            string notes = TrimNotes(info.Notes);
            string text = "发现新版本 " + info.Tag + "（" + info.SizeText + "）。\n\n"
                        + "更新会下载新的 EdgePad.exe，自动替换并重启；配置和手势映射都会保留。\n\n";
            if (notes.Length > 0) text += "更新内容：\n" + notes + "\n\n";
            text += "现在下载并更新吗？";

            if (MessageBox.Show(this, text, "EdgePad 更新", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;

            await DownloadAndApplyAsync(info);
        }

        private async Task DownloadAndApplyAsync(UpdateInfo info)
        {
            _downloadingUpdate = true;
            _updateCts = new CancellationTokenSource();
            BtnUpdate.IsEnabled = false;
            BtnUpdate.Content = "准备下载…";

            var progress = new Progress<double>(p =>
            {
                int pct = (int)Math.Round(p * 100);
                BtnUpdate.Content = "下载 " + pct + "%";
                TxtStatus.Text = "正在下载更新 " + info.Tag + " · " + pct + "%（" + info.SizeText + "）";
            });

            try
            {
                TxtStatus.Text = "正在下载更新 " + info.Tag + "（" + info.SizeText + "）…";
                LogTrace("开始下载更新 " + info.Tag + " ← " + info.DownloadUrl);

                string path = await Updates.DownloadAsync(info, progress, _updateCts.Token);
                LogTrace("更新包校验通过：" + path);

                TxtStatus.Text = "正在替换程序并重启…";
                _downloadingUpdate = false;
                Updates.ApplyAndRestart(path);

                Log.Write("== 已更新到 " + info.Tag + "，重启 ==");
                _reallyExit = true;
                ExitApp();
            }
            catch (OperationCanceledException)
            {
                bool canceled = _updateCts != null && _updateCts.IsCancellationRequested;
                TxtStatus.Text = canceled ? "已取消更新" : "下载更新超时，请检查网络后重试";
            }
            catch (Exception ex)
            {
                LogTrace("更新失败：" + ex);
                TxtStatus.Text = "更新失败：" + ex.Message;
                var open = MessageBox.Show(this,
                    "更新失败：\n" + ex.Message + "\n\n要打开 GitHub Releases 手动下载吗？",
                    "EdgePad 更新", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (open == MessageBoxResult.Yes) Updates.OpenReleasesPage();
            }
            finally
            {
                _downloadingUpdate = false;
                if (_updateCts != null) { _updateCts.Dispose(); _updateCts = null; }
                if (!_exiting)
                {
                    BtnUpdate.IsEnabled = true;
                    if (_pendingUpdate != null) SetUpdateButton("更新到 v" + _pendingUpdate.VersionText, true);
                    else SetUpdateButton("检查更新", false);
                }
            }
        }

        private void SetUpdateButton(string text, bool accent)
        {
            BtnUpdate.Content = text;
            BtnUpdate.Style = (Style)FindResource(accent ? "PrimaryButton" : "GhostButton");
            if (_tray != null) _tray.SetUpdateText(accent ? text + "…" : "检查更新…");
        }

        private static string TrimNotes(string notes)
        {
            if (string.IsNullOrWhiteSpace(notes)) return "";
            string s = notes.Replace("\r\n", "\n").Replace("\r", "\n").Trim();
            if (s.Length > 400) s = s.Substring(0, 400) + "…";
            return s;
        }

        private void ApplySettings()
        {
            _applying = true;
            ChkEnabled.IsChecked = _engine.S.Enabled;
            ChkFreeze.IsChecked = _engine.S.FreezeCursor;
            ChkSnap.IsChecked = _engine.S.SnapEdges;
            ChkThreeLift.IsChecked = _engine.S.ThreeFingerLiftContinue;
            ChkTouchLeftHold.IsChecked = _engine.S.TouchLeftHold;
            TxtTouchLeftDelay.Text = _engine.S.TouchLeftHoldDelayMs.ToString();
            ChkResizeFinger2.IsChecked = _engine.S.WindowDragResizeFinger2;
            ChkResizeFinger1.IsChecked = _engine.S.WindowDragResizeFinger1;
            ChkResizeHoldStill.IsChecked = _engine.S.WindowDragResizeHoldStill;
            TxtResizeFinger2Ms.Text = _engine.S.WindowDragResizeFinger2Ms.ToString();
            TxtResizeFinger1Ms.Text = _engine.S.WindowDragResizeFinger1Ms.ToString();
            TxtResizeHoldStillMs.Text = _engine.S.WindowDragResizeHoldStillMs.ToString();
            TxtDragBlacklistProcs.Text = string.Join(Environment.NewLine,
                _engine.S.WindowDragBlacklistProcesses ?? new List<string>());
            TxtDragBlacklistClasses.Text = string.Join(Environment.NewLine,
                _engine.S.WindowDragBlacklistClasses ?? new List<string>());
            WindowDragBlacklist.Configure(_engine.S);
            UpdateDragResizeKeyUi();
            ChkNoClick.IsChecked = _engine.S.SuppressEdgeTapClick;
            ChkShakeCursor.IsChecked = _engine.S.ShakeCursor;
            if (_magnifier != null) _magnifier.Enabled = _engine.S.ShakeCursor;
            ChkHud.IsChecked = _engine.S.HudVisible;
            ChkSound.IsChecked = _engine.S.SoundFeedback;
            ChkClick.IsChecked = _engine.S.ClickSound;
            SoundFx.Enabled = true;                 // 音频后端常开，开关在 Engine.Fire / ClickSound 各自判断
            SoundFx.Volume = _engine.S.SoundVolume;
            SoundFx.Prewarm();
            ClickSound.Enabled = _engine.S.ClickSound;
            SldVolume.Value = Math.Max(0, Math.Min(100, _engine.S.SoundVolume));
            TxtVolume.Text = _engine.S.SoundVolume.ToString();
            double wheelSpeed = SpeedMath.ClampWheelSpeed(_engine.S.WheelSpeed);
            SldWheelSpeed.Value = wheelSpeed;
            TxtWheelSpeed.Text = FormatSpeed(wheelSpeed);
            double pointerSpeed = SpeedMath.ClampPointerSpeed(_engine.S.PointerSpeed);
            SldPointerSpeed.Value = pointerSpeed;
            TxtPointerSpeed.Text = FormatSpeed(pointerSpeed);
            ChkTray.IsChecked = _engine.S.MinimizeToTray;
            // 管理员模式下开机自启由计划任务接管并会移除 HKCU Run，不能用 Autostart.IsEnabled() 反写配置
            bool startupOn = _engine.S.RunAsAdministrator
                ? _engine.S.StartWithWindows
                : Autostart.IsEnabled();
            ChkStartup.IsChecked = startupOn;
            _engine.S.StartWithWindows = startupOn;
            Pad.NumpadPreview = _tab == "numpad" || NumpadMode.On;
            Pad.NumpadMargin = _engine.S.NumpadMargin;
            Pad.NumpadRightAlign = _engine.S.NumpadRightAlign;
            Pad.VideoPreview = !Pad.NumpadPreview && (_tab == "video" || VideoMode.On);
            Pad.VideoBand = _engine.S.VideoBand;
            Pad.VideoImmersive = _engine.S.VideoImmersive;
            SyncNumpadHotkey();
            SyncAbsTouchHotkey();
            SyncCopilotGuard();
            SyncPadToEditingScope();
            ChkPalm.IsChecked = _engine.S.PalmGuard;
            RebuildPalmZonesUi();
            Pad.BandsChanged -= OnBandsChanged;
            Pad.BandsChanged += OnBandsChanged;
            Pad.VideoBandChanged -= OnVideoBandChanged;
            Pad.VideoBandChanged += OnVideoBandChanged;
            Pad.InvalidateVisual();
            UpdateAdminUi();
            _applying = false;
        }

        private static List<PalmZoneRect> ClonePalmZones(List<PalmZoneRect> src)
        {
            var list = new List<PalmZoneRect>();
            if (src == null) return list;
            for (int i = 0; i < src.Count && list.Count < 8; i++)
            {
                if (src[i] == null) continue;
                var c = src[i].Clone();
                c.Normalize();
                list.Add(c);
            }
            return list;
        }

        /// <summary>
        /// 让中间触控板画布显示当前“正在编辑”的作用域：
        /// 编辑专属方案时展示该方案的四边宽度/防误触（覆盖值，未覆盖则继承通用）；编辑通用方案时直接操作全局设置。
        /// </summary>
        private void SyncPadToEditingScope()
        {
            if (Pad == null || _engine.S == null) return;
            var sc = GetEditingScene();
            var s = _engine.S;
            if (s.ExtraPalmZones == null) s.ExtraPalmZones = new List<PalmZoneRect>();
            if (sc != null)
            {
                Pad.BandL = sc.BandL ?? s.BandL;
                Pad.BandR = sc.BandR ?? s.BandR;
                Pad.BandT = sc.BandT ?? s.BandT;
                Pad.BandB = sc.BandB ?? s.BandB;
                Pad.PalmOn = sc.PalmGuard ?? s.PalmGuard;
                _scenePadZones = ClonePalmZones(sc.PalmZones ?? s.ExtraPalmZones);
                Pad.ExtraPalmZones = _scenePadZones;
            }
            else
            {
                Pad.BandL = s.BandL;
                Pad.BandR = s.BandR;
                Pad.BandT = s.BandT;
                Pad.BandB = s.BandB;
                Pad.PalmOn = s.PalmGuard;
                _scenePadZones = null;
                Pad.ExtraPalmZones = s.ExtraPalmZones;
            }
            Pad.InvalidateVisual();
        }

        private void ScheduleSettingsSave()
        {
            if (_bandSaveTimer == null) { _engine.S.Save(); return; }
            _bandSaveTimer.Stop();
            _bandSaveTimer.Start();
        }

        /// <summary>为方案初始化边缘宽度/防误触覆盖（从通用方案复制当前值，之后可独立修改）。</summary>
        private void InitSceneEdgePalmOverrides(SceneProfile sp)
        {
            if (sp == null) return;
            var s = _engine.S;
            if (!sp.BandL.HasValue) sp.BandL = s.BandL;
            if (!sp.BandR.HasValue) sp.BandR = s.BandR;
            if (!sp.BandT.HasValue) sp.BandT = s.BandT;
            if (!sp.BandB.HasValue) sp.BandB = s.BandB;
            if (!sp.PalmGuard.HasValue) sp.PalmGuard = s.PalmGuard;
            if (!sp.PalmBlockPointer.HasValue) sp.PalmBlockPointer = s.PalmBlockPointer;
            if (sp.PalmZones == null) sp.PalmZones = ClonePalmZones(s.ExtraPalmZones);
            sp.Normalize();
        }

        private void OnBandsChanged()
        {
            var sc = GetEditingScene();
            if (sc != null)
            {
                // 编辑专属方案：直接写入该方案覆盖项（画布拖动同时调整四边宽度与防误触区，互不影响通用方案）
                sc.BandL = Pad.BandL;
                sc.BandR = Pad.BandR;
                sc.BandT = Pad.BandT;
                sc.BandB = Pad.BandB;
                if (_scenePadZones != null)
                {
                    for (int i = 0; i < _scenePadZones.Count; i++) if (_scenePadZones[i] != null) _scenePadZones[i].Normalize();
                    sc.PalmZones = _scenePadZones;
                }
            }
            else
            {
                _engine.S.BandL = Pad.BandL;
                _engine.S.BandR = Pad.BandR;
                _engine.S.BandT = Pad.BandT;
                _engine.S.BandB = Pad.BandB;
            }
            ScheduleSettingsSave();
            if (sc == null) RebuildPalmZonesUi();
        }

        private void OnVideoBandChanged()
        {
            _engine.S.VideoBand = Math.Round(Pad.VideoBand, 2);
            _engine.S.Save();
            if (_tab == "video") BuildBindings();
        }

        private void OnEnabledChanged(object sender, RoutedEventArgs e)
        {
            if (_applying) return;
            _engine.S.Enabled = ChkEnabled.IsChecked == true;
            if (!_engine.S.Enabled) _engine.Reset();
            UpdateTrayState();
            SyncCopilotGuard();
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

        private void OnThreeLiftChanged(object sender, RoutedEventArgs e)
        {
            if (_applying) return;
            _engine.S.ThreeFingerLiftContinue = ChkThreeLift.IsChecked == true;
            _engine.S.Save();
        }

        private void OnTouchLeftHoldChanged(object sender, RoutedEventArgs e)
        {
            if (_applying) return;
            _engine.S.TouchLeftHold = ChkTouchLeftHold.IsChecked == true;
            _engine.S.Save();
            LogTrace("触控板单指按住左键 = " + _engine.S.TouchLeftHold
                + " 延迟=" + _engine.S.TouchLeftHoldDelayMs + "ms");
        }

        private void CommitTouchLeftDelay()
        {
            if (_applying) return;
            int v = ParseDelayBox(TxtTouchLeftDelay, _engine.S.TouchLeftHoldDelayMs, 120, 1000);
            if (v != _engine.S.TouchLeftHoldDelayMs)
            {
                _engine.S.TouchLeftHoldDelayMs = v;
                _engine.S.Save();
                LogTrace("触控板单指按住左键延迟 = " + v + "ms");
            }
        }

        private void OnResizeFingerChanged(object sender, RoutedEventArgs e)
        {
            if (_applying) return;
            _engine.S.WindowDragResizeFinger2 = ChkResizeFinger2.IsChecked == true;
            _engine.S.WindowDragResizeFinger1 = ChkResizeFinger1.IsChecked == true;
            _engine.S.WindowDragResizeHoldStill = ChkResizeHoldStill.IsChecked == true;
            _engine.S.Save();
            LogTrace("手指切换/静止调整窗口：剩二指=" + _engine.S.WindowDragResizeFinger2
                + "(" + _engine.S.WindowDragResizeFinger2Ms + "ms)"
                + " 剩一指=" + _engine.S.WindowDragResizeFinger1
                + "(" + _engine.S.WindowDragResizeFinger1Ms + "ms)"
                + " 三指静止=" + _engine.S.WindowDragResizeHoldStill
                + "(" + _engine.S.WindowDragResizeHoldStillMs + "ms)");
        }

        private void CommitResizeFingerDelays()
        {
            if (_applying) return;
            bool changed = false;
            int v2 = ParseDelayBox(TxtResizeFinger2Ms, _engine.S.WindowDragResizeFinger2Ms);
            int v1 = ParseDelayBox(TxtResizeFinger1Ms, _engine.S.WindowDragResizeFinger1Ms);
            int vh = ParseDelayBox(TxtResizeHoldStillMs, _engine.S.WindowDragResizeHoldStillMs);
            if (v2 != _engine.S.WindowDragResizeFinger2Ms) { _engine.S.WindowDragResizeFinger2Ms = v2; changed = true; }
            if (v1 != _engine.S.WindowDragResizeFinger1Ms) { _engine.S.WindowDragResizeFinger1Ms = v1; changed = true; }
            if (vh != _engine.S.WindowDragResizeHoldStillMs) { _engine.S.WindowDragResizeHoldStillMs = vh; changed = true; }
            if (changed)
            {
                _engine.S.Save();
                LogTrace("手指切换/静止调整延迟：剩二指=" + v2 + "ms 剩一指=" + v1 + "ms 三指静止=" + vh + "ms");
            }
        }

        private int ParseDelayBox(TextBox box, int current, int min = 50, int max = 3000)
        {
            int v;
            if (!int.TryParse((box.Text ?? "").Trim(), out v))
                v = current;
            if (v <= 0) v = current;
            v = Math.Max(min, Math.Min(max, v));
            box.Text = v.ToString();
            return v;
        }

        private void OnDragBlacklistChanged(object sender, RoutedEventArgs e)
        {
            if (_applying) return;
            var procs = WindowDragBlacklist.ParseEntries(TxtDragBlacklistProcs.Text, true);
            var classes = WindowDragBlacklist.ParseEntries(TxtDragBlacklistClasses.Text, false);
            _engine.S.WindowDragBlacklistProcesses = procs;
            _engine.S.WindowDragBlacklistClasses = classes;
            WindowDragBlacklist.Configure(_engine.S);
            _engine.S.Save();
            LogTrace("窗口拖动黑名单已更新：进程 " + procs.Count + " 项，窗口类 " + classes.Count + " 项");
        }

        private void OnPickBlacklistProc(object sender, RoutedEventArgs e)
        {
            string pickedProc, pickedFriendly;
            if (!TryPickApplication(out pickedProc, out pickedFriendly)) return;
            var one = WindowDragBlacklist.ParseEntries(pickedProc, true);
            if (one.Count == 0) return;
            var procs = WindowDragBlacklist.ParseEntries(TxtDragBlacklistProcs.Text, true);
            if (procs.Exists(x => string.Equals(x, one[0], StringComparison.OrdinalIgnoreCase)))
            {
                OnNotify("黑名单中已有该程序：" + one[0]);
                return;
            }
            procs.Add(one[0]);
            TxtDragBlacklistProcs.Text = string.Join(Environment.NewLine, procs);
            OnDragBlacklistChanged(TxtDragBlacklistProcs, null);
            OnNotify("已加入窗口拖动黑名单：" + (string.IsNullOrEmpty(pickedFriendly) ? one[0] : pickedFriendly + "（" + one[0] + "）"));
        }

        private void OnResetBlacklist(object sender, RoutedEventArgs e)
        {
            TxtDragBlacklistProcs.Text = string.Join(Environment.NewLine, WindowDragBlacklist.DefaultProcesses());
            TxtDragBlacklistClasses.Text = string.Join(Environment.NewLine, WindowDragBlacklist.DefaultClasses());
            OnDragBlacklistChanged(TxtDragBlacklistClasses, null);
            OnNotify("已恢复默认的窗口拖动黑名单");
        }

        // ===== 窗口拖动调整键：自定义按键/组合键（用系统低级键盘钩子录制，支持纯修饰键组合） =====

        private void UpdateDragResizeKeyUi()
        {
            string key = DragResizeModifier.Normalize(_engine.S.WindowDragResizeKey);
            bool enabled = key != DragResizeModifier.None;
            if (!_resizeKeyRecording)
            {
                BtnDragResizeKey.Content = enabled
                    ? (DragResizeModifier.DisplayName(key) + " · 点击重新录制")
                    : "未启用 · 点击录制按键";
                BtnDragResizeKey.Foreground = enabled
                    ? (Brush)FindResource("AccentLight")
                    : (Brush)FindResource("SubText");
            }
            BtnDragResizeClear.IsEnabled = enabled && !_resizeKeyRecording;
        }

        private void OnDragResizeKeyClick(object sender, RoutedEventArgs e)
        {
            if (_resizeKeyRecording) { CancelDragResizeKeyRecording(); return; }
            StartDragResizeKeyRecording();
        }

        private void StartDragResizeKeyRecording()
        {
            _resizeKeyRecording = true;
            BtnDragResizeKey.Content = "请按下按键或组合键…（Esc 取消）";
            BtnDragResizeKey.Foreground = (Brush)FindResource("AccentLight");
            BtnDragResizeClear.IsEnabled = false;
            if (_resizeKeyTimer == null)
            {
                _resizeKeyTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
                _resizeKeyTimer.Tick += (s, e) => { if (_resizeKeyRecording) CancelDragResizeKeyRecording(); };
            }
            _resizeKeyTimer.Stop();
            // allowModifierOnly=true：只按修饰键（如 Alt、Ctrl+Alt）松开即可完成录制
            // sideSpecific=true：区分左/右 Ctrl、Alt、Shift，并把 Copilot 键记作 Copilot
            if (!HotkeyCapture.Start(true, true))
            {
                _resizeKeyRecording = false;
                UpdateDragResizeKeyUi();
                OnNotify("键盘录制钩子不可用，无法录制按键");
                return;
            }
            _resizeKeyTimer.Start();
            LogTrace("开始录制窗口拖动调整键");
        }

        private void StopDragResizeKeyRecording()
        {
            _resizeKeyRecording = false;
            if (_resizeKeyTimer != null) _resizeKeyTimer.Stop();
            try { HotkeyCapture.Stop(); } catch { }
        }

        private void CancelDragResizeKeyRecording()
        {
            if (!_resizeKeyRecording) return;
            StopDragResizeKeyRecording();
            UpdateDragResizeKeyUi();
        }

        // HotkeyCapture 的事件都在钩子线程触发，这里切回界面线程更新
        private void OnResizeKeyModifiers(string text)
        {
            if (!_resizeKeyRecording) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_resizeKeyRecording) return;
                string t = string.IsNullOrWhiteSpace(text) ? "" : text.Trim().Replace(" ", "+");
                BtnDragResizeKey.Content = t.Length > 0
                    ? ("已按 " + t + "…松开完成（Esc 取消）")
                    : "请按下按键或组合键…（Esc 取消）";
            }));
        }

        private void OnResizeKeyCaptured(string chord)
        {
            if (!_resizeKeyRecording) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_resizeKeyRecording) return;
                StopDragResizeKeyRecording();
                string norm = DragResizeModifier.Normalize(chord);
                if (norm == DragResizeModifier.None)
                {
                    UpdateDragResizeKeyUi();
                    OnNotify("无法识别的按键组合，未修改");
                    return;
                }
                _engine.S.WindowDragResizeKey = norm;
                _engine.S.Save();
                UpdateDragResizeKeyUi();
                SyncCopilotGuard();
                LogTrace("窗口拖动调整键 = " + norm);
                OnNotify("窗口拖动调整键已设为「" + DragResizeModifier.DisplayName(norm) + "」");
            }));
        }

        private void OnResizeKeyCancelled()
        {
            if (!_resizeKeyRecording) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_resizeKeyRecording) return;
                StopDragResizeKeyRecording();
                UpdateDragResizeKeyUi();
                OnNotify("已取消录制窗口拖动调整键");
            }));
        }

        private void OnDragResizeKeyClear(object sender, RoutedEventArgs e)
        {
            if (_resizeKeyRecording) return;
            _engine.S.WindowDragResizeKey = DragResizeModifier.None;
            _engine.S.Save();
            UpdateDragResizeKeyUi();
            SyncCopilotGuard();
            LogTrace("窗口拖动调整键已停用");
            OnNotify("已停用窗口拖动调整键");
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
            SoundFx.Volume = _engine.S.SoundVolume;
            if (_engine.S.SoundFeedback) { SoundFx.Prewarm(); SoundFx.Tap(); }   // 打开时用执行音确认
            UpdateTrayState();
            _engine.S.Save();
        }

        private void OnVolumeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_applying) return;
            _engine.S.SoundVolume = (int)Math.Round(SldVolume.Value);
            TxtVolume.Text = _engine.S.SoundVolume.ToString();
            SoundFx.Volume = _engine.S.SoundVolume;
            _engine.S.Save();
        }

        private static string FormatSpeed(double v)
        {
            return v.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "×";
        }

        private void OnWheelSpeedChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_applying) return;
            double v = SpeedMath.ClampWheelSpeed(Math.Round(SldWheelSpeed.Value, 1, MidpointRounding.AwayFromZero));
            _engine.S.WheelSpeed = v;
            TxtWheelSpeed.Text = FormatSpeed(v);
            _engine.S.Save();
        }

        private void OnPointerSpeedChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_applying) return;
            double v = SpeedMath.ClampPointerSpeed(Math.Round(SldPointerSpeed.Value, 1, MidpointRounding.AwayFromZero));
            _engine.S.PointerSpeed = v;
            TxtPointerSpeed.Text = FormatSpeed(v);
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
            SyncPadToEditingScope();
            RebuildPalmZonesUi();
            _engine.S.Save();
        }

        private void RebuildPalmZonesUi()
        {
            if (PalmZonesPanel == null) return;
            if (_engine.S.ExtraPalmZones == null) _engine.S.ExtraPalmZones = new List<PalmZoneRect>();
            BuildPalmZonesEditor(PalmZonesPanel, _engine.S.ExtraPalmZones, _engine.S.PalmGuard, _engine.S.PalmBlockPointer,
                v => { _engine.S.PalmBlockPointer = v; _engine.S.Save(); },
                () =>
                {
                    Pad.ExtraPalmZones = _engine.S.ExtraPalmZones;
                    Pad.InvalidateVisual();
                    _engine.S.Save();
                    RebuildPalmZonesUi();
                });
        }

        /// <summary>
        /// 通用防误触区列表编辑器（全局偏好页与方案级卡片共用）：
        /// 支持快捷添加角落/自定义区、开关单个区、删除；拖拽调整由中间触控板画布完成。
        /// </summary>
        private void BuildPalmZonesEditor(StackPanel panel, List<PalmZoneRect> zones, bool guardEnabled, bool blockPointer,
            Action<bool> setBlockPointer, Action onChanged)
        {
            if (panel == null || zones == null) return;
            panel.Children.Clear();
            panel.Opacity = guardEnabled ? 1.0 : 0.45;
            panel.IsEnabled = guardEnabled;

            // 细粒度取舍开关：默认全屏蔽（手势 + 系统指针/点击），关闭则仅屏蔽 EdgePad 手势
            // 使用 DockPanel 承载 CheckBox + TextBlock，避免 CheckBox 默认模板给 Content 无限宽度导致不换行截断
            var blockRow = new DockPanel { Margin = new Thickness(0, 2, 0, 8) };
            var chkBlockPtr = new CheckBox
            {
                IsChecked = blockPointer,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 1, 7, 0)
            };
            chkBlockPtr.Checked += (s, e) => setBlockPointer(true);
            chkBlockPtr.Unchecked += (s, e) => setBlockPointer(false);
            DockPanel.SetDock(chkBlockPtr, Dock.Left);
            blockRow.Children.Add(chkBlockPtr);

            var lblBlockPtr = new TextBlock
            {
                Text = "同时屏蔽触控板原生指针移动与点击（外接实体鼠标不受影响；关闭则仅屏蔽 EdgePad 手势）",
                Foreground = new SolidColorBrush(Color.FromRgb(0xC5, 0xCA, 0xDE)),
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                Cursor = System.Windows.Input.Cursors.Hand
            };
            lblBlockPtr.MouseLeftButtonUp += (s, e) => chkBlockPtr.IsChecked = !(chkBlockPtr.IsChecked == true);
            blockRow.Children.Add(lblBlockPtr);
            panel.Children.Add(blockRow);

            var addBar = new WrapPanel { Margin = new Thickness(0, 0, 0, zones.Count > 0 ? 6 : 2) };
            Action<string, string, double, double, double, double> addQuickBtn = (label, name, x0, y0, x1, y1) =>
            {
                var btn = new Button
                {
                    Content = label,
                    Style = (Style)FindResource("GhostButton"),
                    Padding = new Thickness(8, 3, 8, 3),
                    Margin = new Thickness(0, 0, 6, 4),
                    FontSize = 11,
                    IsEnabled = zones.Count < 8
                };
                btn.Click += (s, e) =>
                {
                    if (zones.Count >= 8) return;
                    var z = new PalmZoneRect { Name = name, X0 = x0, Y0 = y0, X1 = x1, Y1 = y1, Enabled = true };
                    z.Normalize();
                    zones.Add(z);
                    onChanged();
                };
                addBar.Children.Add(btn);
            };

            addQuickBtn("+ 左上角", "左上防误触", 0.0, 0.0, 0.24, 0.30);
            addQuickBtn("+ 右上角", "右上防误触", 0.76, 0.0, 1.0, 0.30);
            addQuickBtn("+ 左下角", "左下防误触", 0.0, 0.70, 0.24, 1.0);
            addQuickBtn("+ 右下角", "右下防误触", 0.72, 0.62, 1.0, 1.0);
            addQuickBtn("+ 自定义", "自定义防误触", 0.35, 0.0, 0.65, 0.22);
            panel.Children.Add(addBar);

            if (zones.Count == 0)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = "当前未添加防误触区，可点击上方按钮按需添加。",
                    Foreground = new SolidColorBrush(Color.FromRgb(0x7D, 0x82, 0x9C)),
                    FontSize = 11,
                    Margin = new Thickness(0, 2, 0, 2)
                });
            }

            for (int i = 0; i < zones.Count; i++)
            {
                int idx = i;
                var z = zones[idx];
                if (z == null) continue;

                var rowCard = new Border
                {
                    Background = new SolidColorBrush(Color.FromRgb(0x10, 0x12, 0x1C)),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(0x23, 0x27, 0x3A)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(7),
                    Padding = new Thickness(8, 5, 6, 5),
                    Margin = new Thickness(0, 0, 0, 4)
                };
                var dp = new DockPanel();

                var btnDel = new Button
                {
                    Content = "删除",
                    Style = (Style)FindResource("GhostButton"),
                    Padding = new Thickness(7, 2, 7, 2),
                    FontSize = 10.5,
                    Foreground = new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71)),
                    VerticalAlignment = VerticalAlignment.Center
                };
                btnDel.Click += (s, e) =>
                {
                    if (idx >= 0 && idx < zones.Count)
                    {
                        zones.RemoveAt(idx);
                        onChanged();
                    }
                };
                DockPanel.SetDock(btnDel, Dock.Right);
                dp.Children.Add(btnDel);

                var chk = new CheckBox
                {
                    IsChecked = z.Enabled,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 6, 0)
                };
                chk.Checked += (s, e) => { z.Enabled = true; onChanged(); };
                chk.Unchecked += (s, e) => { z.Enabled = false; onChanged(); };
                DockPanel.SetDock(chk, Dock.Left);
                dp.Children.Add(chk);

                var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                info.Children.Add(new TextBlock
                {
                    Text = string.IsNullOrWhiteSpace(z.Name) ? ("自定义区 " + (idx + 1)) : z.Name,
                    Foreground = new SolidColorBrush(Color.FromRgb(0xFB, 0xBF, 0x24)),
                    FontSize = 11.5,
                    FontWeight = FontWeights.Medium
                });
                info.Children.Add(new TextBlock
                {
                    Text = "X " + Math.Round(z.X0 * 100) + "%~" + Math.Round(z.X1 * 100) + "% · Y "
                         + Math.Round(z.Y0 * 100) + "%~" + Math.Round(z.Y1 * 100) + "%",
                    Foreground = new SolidColorBrush(Color.FromRgb(0x7D, 0x82, 0x9C)),
                    FontSize = 10.5
                });
                dp.Children.Add(info);

                rowCard.Child = dp;
                panel.Children.Add(rowCard);
            }
        }

        private void OnReset(object sender, RoutedEventArgs e)
        {
            if (!ResetConfirmDialog.Show(this, _engine.S)) return;

            // 先落盘，保证备份和恢复的是同一份当前配置
            try { _engine.S.Save(); } catch { }

            string backup = null;
            try
            {
                string dir = Path.GetDirectoryName(Settings.Path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                backup = Path.Combine(dir, "settings-backup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".json");
                File.Copy(Settings.Path, backup, true);
            }
            catch { backup = null; }

            var old = _engine.S;
            var def = Settings.CreateDefault();

            // 这些不是手势方案，恢复默认时保留，避免把 WebDAV 账号 / 机器偏好一起清掉
            def.WebDavPlatform = old.WebDavPlatform;
            def.WebDavServer = old.WebDavServer;
            def.WebDavUrl = old.WebDavUrl;
            def.WebDavUser = old.WebDavUser;
            def.WebDavPassword = old.WebDavPassword;
            def.StartWithWindows = old.StartWithWindows;
            def.RunAsAdministrator = old.RunAsAdministrator;
            def.MinimizeToTray = old.MinimizeToTray;
            def.AutoCheckUpdates = old.AutoCheckUpdates;
            def.LastTab = old.LastTab;

            _engine.Reset();
            _engine.S = def;
            ApplySettings();
            GestureHud.Apply(_engine.S);    // Apply 会按 HudVisible 决定显示/隐藏；Refresh 只刷新内容
            SetTab(_tab);
            _engine.S.Save();

            OnNotify("已恢复默认设置（WebDAV 配置已保留）"
                     + (backup != null ? "；原配置已备份到 " + Path.GetFileName(backup) : ""));
        }

        private void SetTab(string tab)
        {
            if (_resizeKeyRecording && tab != "prefs") CancelDragResizeKeyRecording();
            _tab = tab == "radial" ? "radial"
                 : tab == "numpad" ? "numpad"
                 : tab == "abstouch" ? "abstouch"
                 : tab == "video" ? "video"
                 : tab == "pad" ? "pad"
                 : tab == "prefs" ? "prefs"
                 : tab == "sync" ? "sync"
                 : tab == "tap" ? "tap" : "edge";
            if (_engine.S.LastTab != _tab) { _engine.S.LastTab = _tab; _engine.S.Save(); }

            // 左侧导航栏高亮
            NavEdges.Tag = (_tab == "edge" || _tab == "tap") ? "active" : null;
            NavGestures.Tag = _tab == "pad" ? "active" : null;
            NavRadial.Tag = _tab == "radial" ? "active" : null;
            NavVideo.Tag = _tab == "video" ? "active" : null;
            NavNumpad.Tag = _tab == "numpad" ? "active" : null;
            NavAbsTouch.Tag = _tab == "abstouch" ? "active" : null;
            NavPrefs.Tag = _tab == "prefs" ? "active" : null;
            NavSync.Tag = _tab == "sync" ? "active" : null;

            // 中间上下文舞台切换
            bool showPad = _tab == "edge" || _tab == "tap" || _tab == "pad" || _tab == "video" || _tab == "numpad" || _tab == "abstouch";
            StagePad.Visibility = showPad ? Visibility.Visible : Visibility.Collapsed;
            StageRadial.Visibility = _tab == "radial" ? Visibility.Visible : Visibility.Collapsed;
            StagePrefs.Visibility = _tab == "prefs" ? Visibility.Visible : Visibility.Collapsed;
            StageSync.Visibility = _tab == "sync" ? Visibility.Visible : Visibility.Collapsed;

            if (_tab == "video") TxtStageTitle.Text = "9 分区观影触控板视图";
            else if (_tab == "numpad") TxtStageTitle.Text = "5×4 触控板数字小键盘预览";
            else if (_tab == "abstouch") TxtStageTitle.Text = "全屏绝对映射触控（实验性）";
            else if (_tab == "pad") TxtStageTitle.Text = "全板多指与轨迹画布";
            else TxtStageTitle.Text = "触控板交互画布";
            PadLegend.Visibility = (_tab == "edge" || _tab == "tap" || _tab == "video") ? Visibility.Visible : Visibility.Collapsed;

            // 右侧方案切换条（边缘/角落/全板页显示）
            bool showSceneBar = _tab == "edge" || _tab == "tap" || _tab == "pad";
            SceneEditBar.Visibility = showSceneBar ? Visibility.Visible : Visibility.Collapsed;
            if (showSceneBar) SyncSceneEditBar();

            // 右侧二级分段条（仅边缘与角落页显示）
            EdgeSubBar.Visibility = (_tab == "edge" || _tab == "tap") ? Visibility.Visible : Visibility.Collapsed;
            var accentLight = (Brush)FindResource("AccentLight");
            var dim = (Brush)FindResource("Dim");
            var activeBg = new SolidColorBrush(Color.FromRgb(0x23, 0x1D, 0x40));
            var activeBd = new SolidColorBrush(Color.FromRgb(0x4A, 0x39, 0x8F));
            Button[] subTabs = { TabEdge, TabTap };
            string[] subIds = { "edge", "tap" };
            for (int i = 0; i < subTabs.Length; i++)
            {
                bool on = subIds[i] == _tab;
                subTabs[i].Background = on ? activeBg : Brushes.Transparent;
                subTabs[i].BorderBrush = on ? activeBd : Brushes.Transparent;
                subTabs[i].Foreground = on ? accentLight : dim;
            }

            SyncPadVideoView();
            SyncModeTabDots();

            if (_tab == "edge")
                TxtHint.Text = "拖动中间画布紫色边界线可调整边缘触发带宽度；手指须从带内起手并沿边滑动。\n"
                             + "顶边缘左右滑动默认调节屏幕亮度，左边缘上下滑动默认调节音量。";
            else if (_tab == "tap")
                TxtHint.Text = "角落为横纵边缘交界区（随边缘带宽度自适应）；角落内滑动仍走边缘滑动。\n"
                             + "同时绑定双击与三击时，双击会等待 0.5 秒三击窗口；右下角默认在防误触区内。";
            else if (_tab == "video")
                TxtHint.Text = "视频模式激活时自动放宽边缘带并放行右边缘/右下角，防止掌托误吞音量与下一集。\n"
                             + "可直接在中间触控板预览图中拖动四条边界线调整视频模式边缘宽度。";
            else if (_tab == "numpad")
                TxtHint.Text = "纯软件 5×4 触控板数字小键盘：落指在悬浮窗瞄准、抬指上屏、滑偏可修正、滑出外圈留白取消。\n"
                             + "单指期间自动冻结光标不干扰外接鼠标，双指滚动原生放行，三指轻拍 / 顶边横划 / Alt+N 随时退出。";
            else if (_tab == "abstouch")
                TxtHint.Text = "实验性纯电容触屏模式（PT_TOUCH）：将整个屏幕或当前活动窗口 1:1 绝对映射到触控板，落指即屏幕按下。\n"
                             + "支持单指惯性滚屏、长按右键、双指捏合缩放与多指并发触控；按 Ctrl+Alt+T 可随时一键开关/逃生。";
            else if (_tab == "radial")
                TxtHint.Text = "点击中间圆盘任意扇区即可在右侧查看与编辑；留空扇区自动继承「通用」配置对应方向。\n"
                             + "单指长按底边缘中段呼出圆盘（第二指落板零等待秒开），外推展开二级弧，松手执行。";
            else if (_tab == "prefs")
                TxtHint.Text = "所有全局防误触开关、音频反馈与视觉辅助均实时生效并自动保存。";
            else if (_tab == "sync")
                TxtHint.Text = "通过方案管理可导出/导入 JSON 备份，或使用 WebDAV 在多台电脑之间合并同步配置。";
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

            if (_tab == "video")
            {
                BuildVideoPanel(textBrush, subBrush, dimBrush, accentBrush);
                return;
            }

            if (_tab == "numpad")
            {
                BuildNumpadPanel(textBrush, subBrush, dimBrush, accentBrush);
                return;
            }

            if (_tab == "abstouch")
            {
                BuildAbsTouchPanel(textBrush, subBrush, dimBrush, accentBrush);
                return;
            }

            if (_tab == "radial")
            {
                BuildRadialPanel(textBrush, subBrush, dimBrush, accentBrush);
                return;
            }

            if (_tab == "prefs")
            {
                BuildPrefsInspector(textBrush, subBrush, dimBrush, accentBrush);
                return;
            }

            if (_tab == "sync")
            {
                RebuildSyncScenesUi();
                BuildSyncInspector(textBrush, subBrush, dimBrush, accentBrush);
                return;
            }

            // 在边缘/角落/全板手势列表顶部展示清晰的作用域横幅（明确区分通用方案与自定义方案）
            SyncPadToEditingScope();
            var editingScene = GetEditingScene();
            BindingsPanel.Children.Add(BuildSceneScopeBanner(editingScene, textBrush, subBrush, dimBrush, accentBrush));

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

        private SceneProfile GetEditingScene()
        {
            if (string.IsNullOrEmpty(_editSceneId)) return null;
            var found = SceneManager.FindById(_engine.S, _editSceneId);
            if (found == null) _editSceneId = null;
            return found;
        }

        private void SyncSceneEditBar()
        {
            if (CmbEditScene == null) return;
            _syncingSceneUi = true;
            try
            {
                if (_engine.S.SceneProfiles == null) _engine.S.SceneProfiles = new List<SceneProfile>();
                CmbEditScene.Items.Clear();
                string mode = string.IsNullOrWhiteSpace(_engine.S.ActiveSceneMode) ? "auto" : _engine.S.ActiveSceneMode;
                string globalLabel = string.Equals(mode, "global", StringComparison.OrdinalIgnoreCase)
                    ? "★ 通用方案（当前已锁定）"
                    : "★ 通用方案（默认兜底）";
                CmbEditScene.Items.Add(globalLabel);

                int selIdx = 0;
                for (int i = 0; i < _engine.S.SceneProfiles.Count; i++)
                {
                    var sp = _engine.S.SceneProfiles[i];
                    if (sp == null) continue;
                    string tag = SceneTriggerModes.ShortTag(sp.TriggerMode) + (sp.AutoVideoMode ? "·视频" : "");
                    string mark = !sp.Enabled ? " [停用]"
                        : (string.Equals(mode, sp.Id, StringComparison.Ordinal) ? " [锁定]"
                        : (_engine.S.EffectiveScene != null && string.Equals(_engine.S.EffectiveScene.Id, sp.Id, StringComparison.Ordinal) ? " ●" : ""));
                    CmbEditScene.Items.Add(sp.Name + "（" + tag + "）" + mark);
                    if (string.Equals(sp.Id, _editSceneId, StringComparison.Ordinal)) selIdx = CmbEditScene.Items.Count - 1;
                }
                CmbEditScene.SelectedIndex = selIdx;
                if (selIdx == 0) _editSceneId = null;
            }
            finally
            {
                _syncingSceneUi = false;
            }
        }

        private void OnEditSceneSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_syncingSceneUi || CmbEditScene == null) return;
            int idx = CmbEditScene.SelectedIndex;
            if (idx <= 0 || _engine.S.SceneProfiles == null || idx - 1 >= _engine.S.SceneProfiles.Count)
                _editSceneId = null;
            else
                _editSceneId = _engine.S.SceneProfiles[idx - 1].Id;
            SyncPadToEditingScope();
            BuildBindings();
        }

        private void OnNewSceneClick(object sender, RoutedEventArgs e)
        {
            // 「管理方案」按钮：跳转到「方案与云同步」集中管理所有触控板情景方案
            SetTab("sync");
        }

        private void CreateNewSceneProfile()
        {
            if (_engine.S.SceneProfiles == null) _engine.S.SceneProfiles = new List<SceneProfile>();
            if (_engine.S.SceneProfiles.Count >= 24)
            {
                OnNotify("最多支持创建 24 套触控板方案");
                return;
            }
            int num = _engine.S.SceneProfiles.Count + 1;
            var sp = new SceneProfile
            {
                Name = "自定义方案 " + num,
                Enabled = true,
                TriggerMode = SceneTriggerModes.Maximized
            };
            sp.Normalize();
            _engine.S.SceneProfiles.Add(sp);
            _editSceneId = sp.Id;
            _engine.S.Save();
            SyncSceneEditBar();
            UpdateTrayState();
            RebuildSyncScenesUi();
            OnNotify("已新建触控板方案「" + sp.Name + "」");
        }

        private UIElement BuildSceneScopeBanner(SceneProfile sp, Brush textBrush, Brush subBrush, Brush dimBrush, Brush accentBrush)
        {
            string mode = string.IsNullOrWhiteSpace(_engine.S.ActiveSceneMode) ? "auto" : _engine.S.ActiveSceneMode;
            bool isGlobal = sp == null;
            bool lockedThis = isGlobal
                ? string.Equals(mode, "global", StringComparison.OrdinalIgnoreCase)
                : string.Equals(mode, sp.Id, StringComparison.Ordinal);

            var card = new Border
            {
                Background = isGlobal
                    ? new SolidColorBrush(Color.FromRgb(0x13, 0x15, 0x20))
                    : new SolidColorBrush(Color.FromRgb(0x21, 0x1B, 0x3A)),
                BorderBrush = isGlobal
                    ? new SolidColorBrush(Color.FromRgb(0x26, 0x2A, 0x3D))
                    : new SolidColorBrush(Color.FromRgb(0x6D, 0x5A, 0xC7)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(10, 7, 10, 7),
                Margin = new Thickness(0, 0, 0, 8)
            };
            var dock = new DockPanel();
            var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            var btnLock = new Button
            {
                Content = lockedThis ? "取消锁定" : (isGlobal ? "锁定通用" : "立即锁定"),
                Style = (Style)FindResource("GhostButton"),
                Height = 24,
                Padding = new Thickness(8, 0, 8, 0),
                FontSize = 10.5,
                Foreground = lockedThis ? new SolidColorBrush(Color.FromRgb(0xFB, 0xBF, 0x24)) : accentBrush
            };
            btnLock.Click += (s, e) => SetActiveSceneMode(lockedThis ? "auto" : (isGlobal ? "global" : sp.Id));
            rightBtns.Children.Add(btnLock);

            if (!isGlobal)
            {
                var btnCfg = new Button
                {
                    Content = "规则设置",
                    Style = (Style)FindResource("GhostButton"),
                    Height = 24,
                    Padding = new Thickness(8, 0, 8, 0),
                    FontSize = 10.5,
                    Margin = new Thickness(5, 0, 0, 0)
                };
                btnCfg.Click += (s, e) => SetTab("sync");
                rightBtns.Children.Add(btnCfg);
            }

            DockPanel.SetDock(rightBtns, Dock.Right);
            dock.Children.Add(rightBtns);

            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            if (isGlobal)
            {
                info.Children.Add(new TextBlock
                {
                    Text = lockedThis ? "当前编辑：通用方案（已锁定生效）" : "当前编辑：通用方案（默认兜底）",
                    Foreground = textBrush,
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold
                });
                info.Children.Add(new TextBlock
                {
                    Text = "自定义方案未覆盖的手势都会继承这里；管理多方案请点上方「管理方案」。",
                    Foreground = dimBrush,
                    FontSize = 10.5,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 1, 0, 0)
                });
            }
            else
            {
                string tag = SceneTriggerModes.ShortTag(sp.TriggerMode);
                info.Children.Add(new TextBlock
                {
                    Text = "正在编辑专属方案：「" + sp.Name + "」（" + tag + "）" + (lockedThis ? " · 已锁定" : ""),
                    Foreground = new SolidColorBrush(Color.FromRgb(0xE9, 0xD5, 0xFF)),
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    TextWrapping = TextWrapping.Wrap
                });
                info.Children.Add(new TextBlock
                {
                    Text = "下方改动的动作仅作用于本方案，不会改通用方案；带「继承」的项自动沿用通用方案。",
                    Foreground = new SolidColorBrush(Color.FromRgb(0xB8, 0xB2, 0xD6)),
                    FontSize = 10.5,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 1, 0, 0)
                });
            }
            dock.Children.Add(info);
            card.Child = dock;
            return card;
        }

        private void RebuildSyncScenesUi()
        {
            if (SyncScenesPanel == null) return;
            SyncScenesPanel.Children.Clear();

            var textBrush = (Brush)FindResource("Text");
            var subBrush = (Brush)FindResource("SubText");
            var dimBrush = (Brush)FindResource("Dim");
            var accentBrush = (Brush)FindResource("AccentLight");

            if (_engine.S.SceneProfiles == null) _engine.S.SceneProfiles = new List<SceneProfile>();
            string mode = string.IsNullOrWhiteSpace(_engine.S.ActiveSceneMode) ? "auto" : _engine.S.ActiveSceneMode;
            bool isAuto = string.Equals(mode, "auto", StringComparison.OrdinalIgnoreCase);
            bool isGlobalLocked = string.Equals(mode, "global", StringComparison.OrdinalIgnoreCase);

            var wrapCard = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x14, 0x16, 0x22)),
                BorderBrush = (Brush)FindResource("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(16, 14, 16, 14)
            };
            var stack = new StackPanel();

            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var headBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            var btnGlobalLock = new Button
            {
                Content = isGlobalLocked ? "取消锁定通用（切回自动）" : "锁定通用方案",
                Style = (Style)FindResource("GhostButton"),
                Height = 28,
                Padding = new Thickness(10, 0, 10, 0),
                FontSize = 11.5,
                Foreground = isGlobalLocked ? new SolidColorBrush(Color.FromRgb(0xFB, 0xBF, 0x24)) : subBrush,
                Margin = new Thickness(0, 0, 8, 0)
            };
            btnGlobalLock.Click += (s, e) => SetActiveSceneMode(isGlobalLocked ? "auto" : "global");
            headBtns.Children.Add(btnGlobalLock);

            var btnAdd = new Button
            {
                Content = "+ 新建方案",
                Style = (Style)FindResource("PrimaryButton"),
                Height = 28,
                Padding = new Thickness(12, 0, 12, 0),
                FontSize = 11.5
            };
            btnAdd.Click += (s, e) => CreateNewSceneProfile();
            headBtns.Children.Add(btnAdd);

            DockPanel.SetDock(headBtns, Dock.Right);
            head.Children.Add(headBtns);

            var headInfo = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
            string statusText = isAuto
                ? ("当前模式：自动匹配" + (_engine.S.EffectiveScene != null ? ("（当前生效：" + _engine.S.EffectiveScene.Name + "）") : "（当前生效：通用方案）"))
                : isGlobalLocked
                    ? "当前模式：已锁定「通用方案」"
                    : ("当前模式：已锁定「" + (_engine.S.EffectiveScene != null ? _engine.S.EffectiveScene.Name : "自定义方案") + "」");
            headInfo.Children.Add(new TextBlock
            {
                Text = "多套触控板情景方案",
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = textBrush
            });
            headInfo.Children.Add(new TextBlock
            {
                Text = statusText + " · 全屏自动视频模式已独立移至「视频模式」页。",
                FontSize = 11,
                Foreground = subBrush,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 3, 0, 0)
            });
            head.Children.Add(headInfo);
            stack.Children.Add(head);

            if (_engine.S.SceneProfiles.Count == 0)
            {
                stack.Children.Add(new Border
                {
                    Background = new SolidColorBrush(Color.FromRgb(0x10, 0x12, 0x1C)),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(0x23, 0x27, 0x3A)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(12, 10, 12, 10),
                    Child = new TextBlock
                    {
                        Text = "尚未创建自定义方案。点击右上角「+ 新建方案」可为不同工作场景或特定程序（如最大化办公、剪辑、浏览器）配置独立手势。",
                        Foreground = dimBrush,
                        FontSize = 11.5,
                        TextWrapping = TextWrapping.Wrap
                    }
                });
            }
            else
            {
                for (int i = 0; i < _engine.S.SceneProfiles.Count; i++)
                {
                    var sp = _engine.S.SceneProfiles[i];
                    if (sp == null) continue;
                    stack.Children.Add(BuildSceneRuleCard(sp, textBrush, subBrush, dimBrush, accentBrush));
                }
            }

            wrapCard.Child = stack;
            SyncScenesPanel.Children.Add(wrapCard);
        }

        /// <summary>方案级「四边缘宽度与防误触区」配置卡片：勾选后从通用方案复制一份覆盖值，可独立修改或恢复继承。</summary>
        private UIElement BuildSceneEdgePalmCard(SceneProfile sp, Brush textBrush, Brush subBrush, Brush dimBrush, Brush accentBrush)
        {
            var s = _engine.S;
            if (s.ExtraPalmZones == null) s.ExtraPalmZones = new List<PalmZoneRect>();
            var card = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x12, 0x14, 0x20)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x27, 0x2B, 0x42)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 0, 0, 8)
            };
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = "边缘宽度与防误触（本方案）",
                Foreground = subBrush,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold
            });
            stack.Children.Add(new TextBlock
            {
                Text = "每个方案可单独设置四条边缘触发带宽度与防误触区域；不勾选则完全继承通用方案。",
                Foreground = dimBrush,
                FontSize = 10.5,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 0)
            });

            bool has = sp.HasEdgePalmOverride;
            var chkCustom = new CheckBox
            {
                Content = "本方案单独自定义（不勾选 = 继承通用方案）",
                IsChecked = has,
                Foreground = textBrush,
                FontSize = 11.5,
                Margin = new Thickness(0, 7, 0, 0)
            };
            chkCustom.Checked += (s2, e2) =>
            {
                InitSceneEdgePalmOverrides(sp);
                _engine.S.Save();
                if (string.Equals(_editSceneId, sp.Id, StringComparison.Ordinal)) SyncPadToEditingScope();
                RebuildSyncScenesUi();
                UpdateTrayState();
            };
            chkCustom.Unchecked += (s2, e2) =>
            {
                sp.ClearEdgePalmOverrides();
                _engine.S.Save();
                if (string.Equals(_editSceneId, sp.Id, StringComparison.Ordinal)) SyncPadToEditingScope();
                RebuildSyncScenesUi();
                UpdateTrayState();
            };
            stack.Children.Add(chkCustom);

            if (!has)
            {
                var zonesInherited = s.ExtraPalmZones;
                stack.Children.Add(new TextBlock
                {
                    Text = "当前继承通用：左 " + Math.Round(s.BandL * 100) + "% · 右 " + Math.Round(s.BandR * 100)
                         + "% · 顶 " + Math.Round(s.BandT * 100) + "% · 底 " + Math.Round(s.BandB * 100)
                         + "%　防误触：" + (s.PalmGuard ? ("开启（" + zonesInherited.Count + " 个区）") : "关闭"),
                    Foreground = accentBrush,
                    FontSize = 10.5,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 5, 0, 0)
                });
                card.Child = stack;
                return card;
            }

            // 四条边缘宽度滑块
            string[] bandNames = { "左边缘", "右边缘", "顶边缘", "底边缘" };
            double?[] bandVals = { sp.BandL, sp.BandR, sp.BandT, sp.BandB };
            double[] bandSel = { s.BandL, s.BandR, s.BandT, s.BandB };
            for (int i = 0; i < 4; i++)
            {
                int idx = i;
                var row = new Grid { Margin = new Thickness(0, 6, 0, 0) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(50) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });
                row.Children.Add(new TextBlock { Text = bandNames[idx], Foreground = subBrush, FontSize = 11, VerticalAlignment = VerticalAlignment.Center });
                var valTxt = new TextBlock
                {
                    Text = Math.Round((bandVals[idx] ?? bandSel[idx]) * 100) + "%",
                    Foreground = accentBrush,
                    FontSize = 11,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center
                };
                var slider = new Slider
                {
                    Minimum = 2,
                    Maximum = 45,
                    TickFrequency = 1,
                    IsSnapToTickEnabled = true,
                    Value = Math.Round((bandVals[idx] ?? bandSel[idx]) * 100),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(6, 0, 6, 0)
                };
                slider.ValueChanged += (s2, e2) =>
                {
                    double v = Math.Round(e2.NewValue) / 100.0;
                    switch (idx)
                    {
                        case 0: sp.BandL = v; break;
                        case 1: sp.BandR = v; break;
                        case 2: sp.BandT = v; break;
                        default: sp.BandB = v; break;
                    }
                    valTxt.Text = Math.Round(e2.NewValue) + "%";
                    ScheduleSettingsSave();
                    if (string.Equals(_editSceneId, sp.Id, StringComparison.Ordinal)) SyncPadToEditingScope();
                };
                Grid.SetColumn(slider, 1);
                row.Children.Add(slider);
                Grid.SetColumn(valTxt, 2);
                row.Children.Add(valTxt);
                stack.Children.Add(row);
            }

            // 本方案防误触开关
            var chkGuard = new CheckBox
            {
                Content = "启用本方案常驻防误触区",
                IsChecked = sp.PalmGuard ?? s.PalmGuard,
                Foreground = textBrush,
                FontSize = 11.5,
                Margin = new Thickness(0, 9, 0, 0)
            };
            chkGuard.Checked += (s2, e2) =>
            {
                sp.PalmGuard = true;
                _engine.S.Save();
                if (string.Equals(_editSceneId, sp.Id, StringComparison.Ordinal)) SyncPadToEditingScope();
                RebuildSyncScenesUi();
            };
            chkGuard.Unchecked += (s2, e2) =>
            {
                sp.PalmGuard = false;
                _engine.S.Save();
                if (string.Equals(_editSceneId, sp.Id, StringComparison.Ordinal)) SyncPadToEditingScope();
                RebuildSyncScenesUi();
            };
            stack.Children.Add(chkGuard);

            if (sp.PalmZones == null) sp.PalmZones = ClonePalmZones(s.ExtraPalmZones);
            var zones = sp.PalmZones;
            var palmPanel = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
            stack.Children.Add(palmPanel);
            BuildPalmZonesEditor(palmPanel, zones, sp.PalmGuard ?? s.PalmGuard, sp.PalmBlockPointer ?? s.PalmBlockPointer,
                v =>
                {
                    sp.PalmBlockPointer = v;
                    _engine.S.Save();
                },
                () =>
                {
                    sp.PalmZones = zones;
                    if (string.Equals(_editSceneId, sp.Id, StringComparison.Ordinal)) SyncPadToEditingScope();
                    _engine.S.Save();
                    RebuildSyncScenesUi();
                });

            var btnCanvas = new Button
            {
                Content = "在画布中拖拽调整边缘与防误触区 →",
                Style = (Style)FindResource("GhostButton"),
                FontSize = 11,
                Padding = new Thickness(10, 4, 10, 4),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 6, 0, 0),
                Foreground = accentBrush
            };
            btnCanvas.Click += (s2, e2) =>
            {
                _editSceneId = sp.Id;
                SetTab("edge");
            };
            stack.Children.Add(btnCanvas);

            card.Child = stack;
            return card;
        }

        private UIElement BuildSceneRuleCard(SceneProfile sp, Brush textBrush, Brush subBrush, Brush dimBrush, Brush accentBrush)
        {
            var card = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x16, 0x18, 0x26)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x3B, 0x33, 0x66)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 10)
            };
            var root = new StackPanel();

            // 顶行：方案名 + 启用开关
            var topDock = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var swEnable = new CheckBox
            {
                Style = (Style)FindResource("Switch"),
                IsChecked = sp.Enabled,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "启用/停用该方案的自动匹配"
            };
            swEnable.Checked += (s, e) => { sp.Enabled = true; _engine.S.Save(); SyncSceneEditBar(); UpdateTrayState(); };
            swEnable.Unchecked += (s, e) => { sp.Enabled = false; _engine.S.Save(); SyncSceneEditBar(); UpdateTrayState(); };
            DockPanel.SetDock(swEnable, Dock.Right);
            topDock.Children.Add(swEnable);

            var tbName = new TextBox
            {
                Text = sp.Name,
                Background = new SolidColorBrush(Color.FromRgb(0x10, 0x12, 0x1C)),
                Foreground = textBrush,
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x2B, 0x30, 0x48)),
                BorderThickness = new Thickness(1),
                Height = 28,
                Padding = new Thickness(8, 0, 8, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            tbName.LostFocus += (s, e) =>
            {
                string n = (tbName.Text ?? "").Trim();
                if (!string.IsNullOrEmpty(n) && n != sp.Name)
                {
                    sp.Name = n;
                    _engine.S.Save();
                    SyncSceneEditBar();
                    UpdateTrayState();
                }
            };
            topDock.Children.Add(tbName);
            root.Children.Add(topDock);

            // 触发条件选择
            var trigDock = new DockPanel { Margin = new Thickness(0, 0, 0, 7) };
            var lblTrig = new TextBlock
            {
                Text = "自动触发",
                Foreground = subBrush,
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            };
            DockPanel.SetDock(lblTrig, Dock.Left);
            trigDock.Children.Add(lblTrig);

            string[] modes =
            {
                SceneTriggerModes.Maximized,
                SceneTriggerModes.Fullscreen,
                SceneTriggerModes.MaximizedOrFullscreen,
                SceneTriggerModes.Any,
                SceneTriggerModes.Manual
            };
            var cmbTrig = new ComboBox { Height = 28, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
            int curTrigIdx = 0;
            string curMode = SceneTriggerModes.Normalize(sp.TriggerMode);
            for (int i = 0; i < modes.Length; i++)
            {
                cmbTrig.Items.Add(SceneTriggerModes.DisplayName(modes[i]));
                if (modes[i] == curMode) curTrigIdx = i;
            }
            cmbTrig.SelectedIndex = curTrigIdx;
            cmbTrig.SelectionChanged += (s, e) =>
            {
                int idx = cmbTrig.SelectedIndex;
                if (idx >= 0 && idx < modes.Length)
                {
                    sp.TriggerMode = modes[idx];
                    _engine.S.Save();
                    SyncSceneEditBar();
                    UpdateTrayState();
                }
            };
            trigDock.Children.Add(cmbTrig);
            root.Children.Add(trigDock);

            // 匹配程序列表 + 运行中程序拾取按钮
            var procDock = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            var btnPick = new Button
            {
                Content = "+ 拾取程序",
                Style = (Style)FindResource("GhostButton"),
                Height = 28,
                Padding = new Thickness(9, 0, 9, 0),
                FontSize = 11,
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(btnPick, Dock.Right);
            procDock.Children.Add(btnPick);

            var tbProc = new TextBox
            {
                Text = sp.Processes != null && sp.Processes.Count > 0 ? string.Join(", ", sp.Processes) : "",
                Background = new SolidColorBrush(Color.FromRgb(0x10, 0x12, 0x1C)),
                Foreground = textBrush,
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x2B, 0x30, 0x48)),
                BorderThickness = new Thickness(1),
                Height = 28,
                Padding = new Thickness(8, 0, 8, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "填进程名（如 code, chrome, msedge, excel），逗号分隔；留空表示匹配任意程序"
            };
            var tbProcHint = new TextBlock
            {
                Foreground = dimBrush,
                FontSize = 10.5,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 6)
            };

            Action saveProcs = () =>
            {
                var list = new List<string>();
                string raw = tbProc.Text ?? "";
                foreach (var part in raw.Split(new[] { ',', '，', ';', '；', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string np = ForegroundApp.NormalizeProc(part);
                    if (!string.IsNullOrEmpty(np)) list.Add(np);
                }
                sp.Processes = list;
                sp.Normalize();
                tbProc.Text = sp.Processes.Count > 0 ? string.Join(", ", sp.Processes) : "";
                _engine.S.Save();
                UpdateTrayState();
                RefreshSceneProcFriendly(sp, tbProcHint);
            };
            tbProc.LostFocus += (s, e) => saveProcs();
            procDock.Children.Add(tbProc);

            Action refreshProcFriendly = () => RefreshSceneProcFriendly(sp, tbProcHint);

            btnPick.Click += (s, e) =>
            {
                saveProcs();
                string pickedProc, pickedFriendly;
                if (!TryPickApplication(out pickedProc, out pickedFriendly)) return;
                if (sp.Processes == null) sp.Processes = new List<string>();
                if (!sp.Processes.Exists(x => string.Equals(x, pickedProc, StringComparison.OrdinalIgnoreCase)))
                {
                    sp.Processes.Add(pickedProc);
                    sp.Normalize();
                    tbProc.Text = string.Join(", ", sp.Processes);
                    _engine.S.Save();
                    UpdateTrayState();
                }
                refreshProcFriendly();
                OnNotify("已拾取程序：" + (string.IsNullOrEmpty(pickedFriendly) ? pickedProc : pickedFriendly + "（" + pickedProc + "）"));
            };
            root.Children.Add(procDock);
            refreshProcFriendly();
            root.Children.Add(tbProcHint);

            root.Children.Add(new TextBlock
            {
                Text = "进程名逗号分隔（留空 = 任意程序）；例如全屏观影可填 potplayer64, chrome, msedge",
                Foreground = dimBrush,
                FontSize = 10.5,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 7)
            });

            // 联动视频模式开关
            var vidRow = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var chkAutoVid = new CheckBox
            {
                IsChecked = sp.AutoVideoMode,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 1, 7, 0)
            };
            chkAutoVid.Checked += (s, e) => { sp.AutoVideoMode = true; _engine.S.Save(); SyncSceneEditBar(); UpdateTrayState(); };
            chkAutoVid.Unchecked += (s, e) => { sp.AutoVideoMode = false; _engine.S.Save(); SyncSceneEditBar(); UpdateTrayState(); };
            DockPanel.SetDock(chkAutoVid, Dock.Left);
            vidRow.Children.Add(chkAutoVid);
            var lblAutoVid = new TextBlock
            {
                Text = "匹配时自动开启视频模式（离开窗口或退出全屏自动退出）",
                Foreground = new SolidColorBrush(Color.FromRgb(0xC5, 0xCA, 0xDE)),
                FontSize = 11.2,
                TextWrapping = TextWrapping.Wrap,
                Cursor = System.Windows.Input.Cursors.Hand
            };
            lblAutoVid.MouseLeftButtonUp += (s, e) => chkAutoVid.IsChecked = !(chkAutoVid.IsChecked == true);
            vidRow.Children.Add(lblAutoVid);
            root.Children.Add(vidRow);

            // 本方案独立的四边缘宽度与防误触区配置（支持继承通用 / 自定义覆盖）
            root.Children.Add(BuildSceneEdgePalmCard(sp, textBrush, subBrush, dimBrush, accentBrush));

            // 底部操作按钮：编辑手势、锁定/自动、复制、删除
            var btnRow = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
            int ovCount = sp.Bindings != null ? sp.Bindings.Count : 0;
            var btnEditGestures = new Button
            {
                Content = ovCount > 0 ? ("编辑手势（已覆盖 " + ovCount + " 项）→") : "去编辑手势 →",
                Style = (Style)FindResource("PrimaryButton"),
                Height = 26,
                Padding = new Thickness(10, 0, 10, 0),
                FontSize = 11,
                Margin = new Thickness(0, 0, 6, 4)
            };
            btnEditGestures.Click += (s, e) =>
            {
                _editSceneId = sp.Id;
                SetTab("edge");
            };
            btnRow.Children.Add(btnEditGestures);

            bool isLockedHere = string.Equals(_engine.S.ActiveSceneMode, sp.Id, StringComparison.Ordinal);
            var btnUse = new Button
            {
                Content = isLockedHere ? "取消锁定（切回自动）" : "立即锁定此方案",
                Style = (Style)FindResource("GhostButton"),
                Height = 26,
                Padding = new Thickness(9, 0, 9, 0),
                FontSize = 11,
                Foreground = isLockedHere ? new SolidColorBrush(Color.FromRgb(0xFB, 0xBF, 0x24)) : accentBrush,
                Margin = new Thickness(0, 0, 6, 4)
            };
            btnUse.Click += (s, e) => SetActiveSceneMode(isLockedHere ? "auto" : sp.Id);
            btnRow.Children.Add(btnUse);

            var btnDup = new Button
            {
                Content = "复制",
                Style = (Style)FindResource("GhostButton"),
                Height = 26,
                Padding = new Thickness(9, 0, 9, 0),
                FontSize = 11,
                Margin = new Thickness(0, 0, 6, 4)
            };
            btnDup.Click += (s, e) =>
            {
                if (_engine.S.SceneProfiles.Count >= 24) return;
                var copy = sp.Clone();
                copy.Id = "";
                copy.Name = sp.Name + " 副本";
                copy.Normalize();
                _engine.S.SceneProfiles.Add(copy);
                _editSceneId = copy.Id;
                _engine.S.Save();
                SyncSceneEditBar();
                UpdateTrayState();
                RebuildSyncScenesUi();
                OnNotify("已复制方案「" + copy.Name + "」");
            };
            btnRow.Children.Add(btnDup);

            var btnDel = new Button
            {
                Content = "删除方案",
                Style = (Style)FindResource("GhostButton"),
                Height = 26,
                Padding = new Thickness(9, 0, 9, 0),
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71)),
                Margin = new Thickness(0, 0, 0, 4)
            };
            btnDel.Click += (s, e) =>
            {
                var r = MessageBox.Show(this, "确定删除方案「" + sp.Name + "」？", "删除方案",
                    MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (r != MessageBoxResult.Yes) return;
                _engine.S.SceneProfiles.Remove(sp);
                if (string.Equals(_engine.S.ActiveSceneMode, sp.Id, StringComparison.Ordinal))
                    _engine.S.ActiveSceneMode = "auto";
                if (string.Equals(_editSceneId, sp.Id, StringComparison.Ordinal))
                    _editSceneId = null;
                _engine.S.Save();
                SceneManager.Evaluate(_engine.S, ForegroundApp.GetForegroundWindowState(), force: true);
                SyncSceneEditBar();
                UpdateTrayState();
                RebuildSyncScenesUi();
                OnNotify("已删除方案「" + sp.Name + "」");
            };
            btnRow.Children.Add(btnDel);

            root.Children.Add(btnRow);
            card.Child = root;
            return card;
        }

        private UIElement BuildBindingRow(BindingDef def, Brush textBrush, Brush subBrush, Brush dimBrush, Brush accentBrush)
        {
            var editScene = GetEditingScene();
            bool inherited;
            var spec = _engine.S.GetForScene(editScene, def.Key, out inherited);
            bool isNone = spec.Kind == "none";
            bool isThree = BindingDefs.IsThreeFinger(def.Key);

            var bgNormal = new SolidColorBrush(Color.FromRgb(0x17, 0x19, 0x24));
            var bgHover = new SolidColorBrush(Color.FromRgb(0x1D, 0x20, 0x2F));
            var bdNormal = new SolidColorBrush(
                editScene != null && !inherited ? Color.FromRgb(0x4C, 0x3D, 0x8F)
                : isThree ? Color.FromRgb(0x40, 0x33, 0x1D) : Color.FromRgb(0x23, 0x26, 0x38));
            var bdHover = new SolidColorBrush(
                editScene != null && !inherited ? Color.FromRgb(0x6D, 0x5A, 0xC7)
                : isThree ? Color.FromRgb(0x69, 0x4B, 0x1A) : Color.FromRgb(0x36, 0x3B, 0x57));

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
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var left = new DockPanel
            {
                LastChildFill = true,
                VerticalAlignment = VerticalAlignment.Center,
                Opacity = spec.Enabled ? (editScene != null && inherited ? 0.72 : 1.0) : 0.42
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
            if (editScene != null)
            {
                tb.Inlines.Add(new Run(inherited ? "  · 继承" : "  · 已覆盖")
                {
                    Foreground = inherited ? dimBrush : new SolidColorBrush(Color.FromRgb(0xC4, 0xB5, 0xFD)),
                    FontSize = 10.5
                });
            }
            left.Children.Add(tb);

            Grid.SetColumn(left, 0);
            grid.Children.Add(left);

            string key = def.Key;
            if (editScene != null && !inherited)
            {
                var btnResetOv = new Button
                {
                    Content = "↺",
                    Style = (Style)FindResource("GhostButton"),
                    Padding = new Thickness(6, 3, 6, 3),
                    FontSize = 11,
                    Margin = new Thickness(4, 0, 2, 0),
                    ToolTip = "恢复继承通用方案"
                };
                btnResetOv.Click += (s, e) =>
                {
                    _engine.S.ClearOverrideForScene(editScene, key);
                    _engine.S.Save();
                    BuildBindings();
                    GestureHud.Refresh(_engine.S);
                };
                Grid.SetColumn(btnResetOv, 1);
                grid.Children.Add(btnResetOv);
            }

            var sw = new CheckBox
            {
                Style = (Style)FindResource("Switch"),
                IsChecked = spec.Enabled,
                Margin = new Thickness(6, 0, 8, 0)
            };
            sw.Checked += (s, e) => SetBindingEnabled(key, left, sw, true);
            sw.Unchecked += (s, e) => SetBindingEnabled(key, left, sw, false);
            Grid.SetColumn(sw, 2);
            grid.Children.Add(sw);

            var btn = new Button
            {
                Content = "更改",
                Style = (Style)FindResource("GhostButton"),
                Padding = new Thickness(11, 4, 11, 4),
                FontSize = 11.5
            };
            btn.Click += (s, e) => EditBinding(key);
            Grid.SetColumn(btn, 3);
            grid.Children.Add(btn);

            border.Child = grid;
            return border;
        }

        private void SetBindingEnabled(string key, UIElement contentRow, CheckBox sw, bool on)
        {
            if (_applying) return;
            var editScene = GetEditingScene();
            bool inherited;
            var spec = _engine.S.GetForScene(editScene, key, out inherited);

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

            _engine.S.SetEnabledForScene(editScene, key, on);
            contentRow.Opacity = on ? 1.0 : 0.42;
            _engine.S.Save();
            if (editScene != null && inherited) BuildBindings();
            GestureHud.Refresh(_engine.S);      // HUD 显示的是动作名/启停状态，绑定变了要同步
            LogTrace("绑定 " + key + (editScene != null ? (" [" + editScene.Name + "]") : "") + (on ? " 启用" : " 停用"));
        }

        private void EditBinding(string key)
        {
            var editScene = GetEditingScene();
            bool inherited;
            var current = _engine.S.GetForScene(editScene, key, out inherited);
            bool wasEnabled = current.Enabled;
            var dlg = new ActionDialog(current, key) { Owner = this };
            if (dlg.ShowDialog() == true)
            {
                dlg.Result.Enabled = wasEnabled;    // 改动作不改变开关状态
                _engine.S.SetForScene(editScene, key, dlg.Result);
                _engine.S.Save();
                BuildBindings();
                GestureHud.Refresh(_engine.S);
                var def = BindingDefs.Find(key);
                string label = def != null ? (def.EdgeName + " " + def.DirName) : key;
                string scope = editScene != null ? ("[" + editScene.Name + "] ") : "";
                OnNotify("已更新 " + scope + label + " → " + dlg.Result.Display);
            }
        }

        private void BuildVideoPanel(Brush textBrush, Brush subBrush, Brush dimBrush, Brush accentBrush)
        {
            var cardBg = new SolidColorBrush(Color.FromRgb(0x16, 0x18, 0x24));
            var cardBd = new SolidColorBrush(Color.FromRgb(0x26, 0x2A, 0x3F));

            // 1. 视频模式总开关卡片
            var toggleCard = new Border
            {
                Background = VideoMode.On ? new SolidColorBrush(Color.FromRgb(0x17, 0x20, 0x33)) : cardBg,
                BorderBrush = VideoMode.On ? new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8)) : cardBd,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 10)
            };
            var toggleDock = new DockPanel();
            var swMode = new CheckBox
            {
                Style = (Style)FindResource("Switch"),
                IsChecked = VideoMode.On,
                VerticalAlignment = VerticalAlignment.Center
            };
            swMode.Checked += (s, e) => VideoMode.Set(true);
            swMode.Unchecked += (s, e) => VideoMode.Set(false);
            DockPanel.SetDock(swMode, Dock.Right);
            toggleDock.Children.Add(swMode);

            var toggleInfo = new StackPanel();
            toggleInfo.Children.Add(new TextBlock
            {
                Text = VideoMode.On ? "观影交互模式 · 已开启" : "观影交互模式 · 未开启",
                Foreground = VideoMode.On ? new SolidColorBrush(Color.FromRgb(0x7D, 0xD3, 0xFC)) : textBrush,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold
            });
            toggleInfo.Children.Add(new TextBlock
            {
                Text = "也可在托盘菜单或任意手势中绑定「视频模式（开/关）」切换",
                Foreground = dimBrush,
                FontSize = 11,
                Margin = new Thickness(0, 2, 0, 0)
            });
            toggleDock.Children.Add(toggleInfo);
            toggleCard.Child = toggleDock;
            BindingsPanel.Children.Add(toggleCard);

            // 1.5 自动进入视频模式卡片（按程序 + 全屏/最大化自动联动）
            var autoVidCard = new Border
            {
                Background = cardBg,
                BorderBrush = _engine.S.VideoAutoEnable ? new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8)) : cardBd,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 10)
            };
            var autoVidStack = new StackPanel();
            var avHead = new DockPanel { Margin = new Thickness(0, 0, 0, _engine.S.VideoAutoEnable ? 8 : 0) };
            var swAutoVid = new CheckBox
            {
                Style = (Style)FindResource("Switch"),
                IsChecked = _engine.S.VideoAutoEnable,
                VerticalAlignment = VerticalAlignment.Center
            };
            swAutoVid.Checked += (s, e) =>
            {
                _engine.S.VideoAutoEnable = true;
                _engine.S.Save();
                BuildBindings();
            };
            swAutoVid.Unchecked += (s, e) =>
            {
                _engine.S.VideoAutoEnable = false;
                _engine.S.Save();
                SceneManager.Evaluate(_engine.S, _lastFgState, force: true);
                BuildBindings();
            };
            DockPanel.SetDock(swAutoVid, Dock.Right);
            avHead.Children.Add(swAutoVid);
            var avTitle = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
            avTitle.Children.Add(new TextBlock
            {
                Text = "按程序自动开启视频模式（全屏 / 最大化分开设置）",
                Foreground = textBrush,
                FontSize = 12.2,
                FontWeight = FontWeights.SemiBold
            });
            avTitle.Children.Add(new TextBlock
            {
                Text = "每个程序可单独选择「仅窗口全屏时」或「窗口最大化（或全屏）时」触发，退出状态或切走自动恢复",
                Foreground = dimBrush,
                FontSize = 10.8,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 0)
            });
            avHead.Children.Add(avTitle);
            autoVidStack.Children.Add(avHead);

            if (_engine.S.VideoAutoEnable)
            {
                if (_engine.S.VideoAutoRules == null) _engine.S.VideoAutoRules = new List<VideoAutoRule>();
                var rules = _engine.S.VideoAutoRules;

                autoVidStack.Children.Add(new TextBlock
                {
                    Text = "每个程序可单独选择触发条件；进程名留空 = 任意程序默认规则（未单独列出的程序按它判断）",
                    Foreground = dimBrush,
                    FontSize = 10.5,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 6)
                });

                if (rules.Count == 0)
                {
                    autoVidStack.Children.Add(new TextBlock
                    {
                        Text = "暂无规则：不会自动开启视频模式。点击下方「+ 拾取程序」可添加。",
                        Foreground = dimBrush,
                        FontSize = 10.8,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 0, 0, 6)
                    });
                }

                for (int ri = 0; ri < rules.Count; ri++)
                {
                    var rule = rules[ri];
                    if (rule == null) continue;

                    var ruleRow = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
                    var ruleTop = new DockPanel();

                    var btnDel = new Button
                    {
                        Content = "×",
                        Style = (Style)FindResource("GhostButton"),
                        Width = 30,
                        Height = 28,
                        Padding = new Thickness(0),
                        FontSize = 13,
                        Margin = new Thickness(6, 0, 0, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                        ToolTip = "移除这条规则"
                    };
                    DockPanel.SetDock(btnDel, Dock.Right);
                    ruleTop.Children.Add(btnDel);

                    var tbProc = new TextBox
                    {
                        Text = rule.Process ?? "",
                        Background = new SolidColorBrush(Color.FromRgb(0x10, 0x12, 0x1C)),
                        Foreground = textBrush,
                        BorderBrush = new SolidColorBrush(Color.FromRgb(0x2B, 0x30, 0x48)),
                        BorderThickness = new Thickness(1),
                        Height = 28,
                        Padding = new Thickness(8, 0, 8, 0),
                        VerticalContentAlignment = VerticalAlignment.Center,
                        FontSize = 11.5,
                        VerticalAlignment = VerticalAlignment.Center,
                        ToolTip = "进程名（如 msedge、potplayermini64、tvbox-desktop），留空 = 任意程序"
                    };
                    ruleTop.Children.Add(tbProc);
                    ruleRow.Children.Add(ruleTop);

                    var ruleTrigRow = new DockPanel { Margin = new Thickness(0, 5, 0, 0) };
                    var lblTrig = new TextBlock
                    {
                        Text = "触发条件",
                        Foreground = dimBrush,
                        FontSize = 11,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(2, 0, 8, 0)
                    };
                    DockPanel.SetDock(lblTrig, Dock.Left);
                    ruleTrigRow.Children.Add(lblTrig);

                    var cmbTrig = new ComboBox
                    {
                        Height = 28,
                        FontSize = 11,
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        VerticalAlignment = VerticalAlignment.Center,
                        VerticalContentAlignment = VerticalAlignment.Center,
                        ToolTip = "「仅窗口全屏时」适合浏览器等平时就会最大化的程序；「窗口最大化（或全屏）时」适合 PotPlayer / TVBox 等常以最大化窗口播放的程序"
                    };
                    cmbTrig.Items.Add(VideoAutoRule.TriggerDisplayName(SceneTriggerModes.Fullscreen));
                    cmbTrig.Items.Add(VideoAutoRule.TriggerDisplayName(SceneTriggerModes.MaximizedOrFullscreen));
                    cmbTrig.SelectedIndex = VideoAutoRule.NormalizeTrigger(rule.Trigger) == SceneTriggerModes.MaximizedOrFullscreen ? 1 : 0;
                    ruleTrigRow.Children.Add(cmbTrig);
                    ruleRow.Children.Add(ruleTrigRow);

                    cmbTrig.SelectionChanged += (s, e) =>
                    {
                        if (!rules.Contains(rule)) return;
                        rule.Trigger = cmbTrig.SelectedIndex == 1 ? SceneTriggerModes.MaximizedOrFullscreen : SceneTriggerModes.Fullscreen;
                        _engine.S.Save();
                        SceneManager.Evaluate(_engine.S, _lastFgState, force: true);
                        LogTrace("视频模式自动规则 " + (string.IsNullOrEmpty(rule.Process) ? "任意程序" : rule.Process) + " → " + VideoAutoRule.TriggerDisplayName(rule.Trigger));
                    };
                    tbProc.LostFocus += (s, e) =>
                    {
                        if (!rules.Contains(rule)) return;
                        string np = ForegroundApp.NormalizeProc(tbProc.Text);
                        if (!string.Equals(np, rule.Process, StringComparison.Ordinal))
                        {
                            rule.Process = np;
                            if (tbProc.Text != np) tbProc.Text = np;
                            _engine.S.Save();
                            SceneManager.Evaluate(_engine.S, _lastFgState, force: true);
                        }
                    };
                    btnDel.Click += (s, e) =>
                    {
                        rules.Remove(rule);
                        _engine.S.Save();
                        SceneManager.Evaluate(_engine.S, _lastFgState, force: true);
                        BuildBindings();
                    };

                    autoVidStack.Children.Add(ruleRow);
                }

                var avBtnRow = new DockPanel { Margin = new Thickness(0, 2, 0, 6) };
                var btnAvPick = new Button
                {
                    Content = "+ 拾取程序",
                    Style = (Style)FindResource("GhostButton"),
                    Height = 28,
                    Padding = new Thickness(9, 0, 9, 0),
                    FontSize = 11,
                    VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = "点击后鼠标变为十字准星，单击目标窗口即可添加该程序"
                };
                DockPanel.SetDock(btnAvPick, Dock.Right);
                avBtnRow.Children.Add(btnAvPick);

                var btnAvAny = new Button
                {
                    Content = "+ 添加任意程序规则",
                    Style = (Style)FindResource("GhostButton"),
                    Height = 28,
                    Padding = new Thickness(9, 0, 9, 0),
                    FontSize = 11,
                    VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = "添加一条进程名留空的默认规则：未单独列出的程序按它判断"
                };
                DockPanel.SetDock(btnAvAny, Dock.Right);
                avBtnRow.Children.Add(btnAvAny);
                autoVidStack.Children.Add(avBtnRow);

                btnAvAny.Click += (s, e) =>
                {
                    rules.Add(new VideoAutoRule { Process = "", Trigger = SceneTriggerModes.Fullscreen });
                    _engine.S.Save();
                    SceneManager.Evaluate(_engine.S, _lastFgState, force: true);
                    BuildBindings();
                };
                btnAvPick.Click += (s, e) =>
                {
                    string pickedProc, pickedFriendly;
                    if (!TryPickApplication(out pickedProc, out pickedFriendly)) return;
                    string np = ForegroundApp.NormalizeProc(pickedProc);
                    if (string.IsNullOrEmpty(np)) return;
                    if (!rules.Exists(x => x != null && string.Equals(ForegroundApp.NormalizeProc(x.Process), np, StringComparison.OrdinalIgnoreCase)))
                    {
                        rules.Add(new VideoAutoRule { Process = np, Trigger = SceneTriggerModes.Fullscreen });
                        _engine.S.Save();
                        SceneManager.Evaluate(_engine.S, _lastFgState, force: true);
                        BuildBindings();
                    }
                    OnNotify("已拾取程序：" + (string.IsNullOrEmpty(pickedFriendly) ? pickedProc : pickedFriendly + "（" + pickedProc + "）"));
                };

                autoVidStack.Children.Add(new TextBlock
                {
                    Text = "指定了程序的规则优先：某程序有专属规则后不再套用任意程序规则；例如浏览器选「仅窗口全屏时」，PotPlayer / TVBox 选「窗口最大化（或全屏）时」",
                    Foreground = dimBrush,
                    FontSize = 10.5,
                    TextWrapping = TextWrapping.Wrap
                });
            }
            autoVidCard.Child = autoVidStack;
            BindingsPanel.Children.Add(autoVidCard);

            // 1.8 已适配播放器与四角操作说明卡片
            var compatCard = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x13, 0x15, 0x20)),
                BorderBrush = cardBd,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 0, 10)
            };
            var compatStack = new StackPanel();
            compatStack.Children.Add(new TextBlock
            {
                Text = "已适配播放器与手势说明",
                Foreground = textBrush,
                FontSize = 11.8,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 4)
            });
            compatStack.Children.Add(new TextBlock
            {
                Text = "• 本地播放器：PotPlayer（PgUp/PgDn 切集）、VLC（P/N）、mpv（Shift+, / Shift+.）、MPC-HC/BE / KMPlayer / QQ影音 / 暴风影音 / 迅雷影音（PgUp/PgDn）、Windows Media Player（Ctrl+B / Ctrl+F）\n"
                     + "• TVBox Desktop：直接调用播放器「上一集 / 下一集」按钮（无需快捷键，也兼容 N/P 键版本）\n"
                     + "• 浏览器：B站（[ / ]）、YouTube（Shift+P/N）、爱奇艺（Shift+P/N）；腾讯视频等其他站点自动查找页面「上一集/下一集」按钮 → 媒体会话 → 媒体键兜底\n"
                     + "• 四角均为「双击」触发：左上全屏 · 右上退出视频模式 · 左下上一集 · 右下下一集（四角为独立触发区，不参与边缘滑动；亮度 / 音量请从左右边缘中段起手；三指左右滑也可切集；若播放器以管理员运行，请托盘右键以管理员重启 EdgePad）",
                Foreground = dimBrush,
                FontSize = 10.6,
                LineHeight = 16,
                TextWrapping = TextWrapping.Wrap
            });
            compatCard.Child = compatStack;
            BindingsPanel.Children.Add(compatCard);

            // 2. 参数设置卡片（边缘宽度、播放器策略、夜间亮度、沉浸锁、状态角标）
            var cfgCard = new Border
            {
                Background = cardBg,
                BorderBrush = cardBd,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 10)
            };
            var cfgStack = new StackPanel();

            // 边缘宽度滑条
            int bandPct = (int)Math.Round(_engine.S.VideoBand * 100);
            var bandHeader = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            var bandValTb = new TextBlock { Text = bandPct + "%", Foreground = accentBrush, FontSize = 11.5, FontWeight = FontWeights.SemiBold };
            DockPanel.SetDock(bandValTb, Dock.Right);
            bandHeader.Children.Add(bandValTb);
            bandHeader.Children.Add(new TextBlock { Text = "视频模式边缘带宽度（自动放宽提升盲操命中率）", Foreground = subBrush, FontSize = 11.5 });
            cfgStack.Children.Add(bandHeader);

            var bandSlider = new Slider
            {
                Minimum = 8,
                Maximum = 25,
                TickFrequency = 1,
                IsSnapToTickEnabled = true,
                Value = Math.Max(8, Math.Min(25, bandPct)),
                Margin = new Thickness(0, 0, 0, 10)
            };
            bandSlider.ValueChanged += (s, e) =>
            {
                int v = (int)Math.Round(bandSlider.Value);
                bandValTb.Text = v + "%";
                _engine.S.VideoBand = v / 100.0;
                Pad.VideoBand = _engine.S.VideoBand;
                Pad.InvalidateVisual();
                _engine.S.Save();
            };
            cfgStack.Children.Add(bandSlider);

            // 夜间预设亮度滑条
            int nightPct = Math.Max(5, Math.Min(80, _engine.S.VideoNightBrightness));
            var nightHeader = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            var nightValTb = new TextBlock { Text = nightPct + "%", Foreground = accentBrush, FontSize = 11.5, FontWeight = FontWeights.SemiBold };
            DockPanel.SetDock(nightValTb, Dock.Right);
            nightHeader.Children.Add(nightValTb);
            nightHeader.Children.Add(new TextBlock { Text = "左边缘双击 · 夜间预设亮度", Foreground = subBrush, FontSize = 11.5 });
            cfgStack.Children.Add(nightHeader);

            var nightSlider = new Slider
            {
                Minimum = 10,
                Maximum = 60,
                TickFrequency = 5,
                IsSnapToTickEnabled = true,
                Value = Math.Max(10, Math.Min(60, nightPct)),
                Margin = new Thickness(0, 0, 0, 10)
            };
            nightSlider.ValueChanged += (s, e) =>
            {
                int v = (int)Math.Round(nightSlider.Value);
                nightValTb.Text = v + "%";
                _engine.S.VideoNightBrightness = v;
                _engine.S.Save();
            };
            cfgStack.Children.Add(nightSlider);

            // 播放器快捷键策略
            var playerRow = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var presets = new (string Id, string Name)[]
            {
                ("auto", "自动识别前台播放器"),
                ("globalspeed", "浏览器 + Global Speed"),
                ("browser", "浏览器（B站 / YouTube）"),
                ("potplayer", "PotPlayer"),
                ("vlc", "VLC"),
                ("mpv", "mpv"),
                ("system", "系统媒体播放器"),
                ("generic", "通用媒体键")
            };
            var combo = new ComboBox
            {
                Width = 178,
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center
            };
            int selIdx = 0;
            for (int i = 0; i < presets.Length; i++)
            {
                combo.Items.Add(presets[i].Name);
                if (string.Equals(_engine.S.VideoPlayerPreset, presets[i].Id, StringComparison.OrdinalIgnoreCase))
                    selIdx = i;
            }
            combo.SelectedIndex = selIdx;
            combo.SelectionChanged += (s, e) =>
            {
                if (combo.SelectedIndex < 0 || combo.SelectedIndex >= presets.Length) return;
                _engine.S.VideoPlayerPreset = presets[combo.SelectedIndex].Id;
                _engine.S.Save();
            };
            DockPanel.SetDock(combo, Dock.Right);
            playerRow.Children.Add(combo);
            playerRow.Children.Add(new TextBlock
            {
                Text = "快捷键后端策略",
                Foreground = subBrush,
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center
            });
            cfgStack.Children.Add(playerRow);

            // 全板沉浸锁
            var chkImm = new CheckBox
            {
                Content = "全板沉浸锁（屏蔽中央区单指光标，整板映射观影手势）",
                IsChecked = _engine.S.VideoImmersive,
                Foreground = textBrush,
                FontSize = 11.5,
                Margin = new Thickness(0, 0, 0, 7)
            };
            chkImm.Checked += (s, e) =>
            {
                _engine.S.VideoImmersive = true;
                Pad.VideoImmersive = true;
                Pad.InvalidateVisual();
                VideoBadge.Sync(VideoMode.On && _engine.S.VideoStatusBadge, true);
                _engine.S.Save();
            };
            chkImm.Unchecked += (s, e) =>
            {
                _engine.S.VideoImmersive = false;
                Pad.VideoImmersive = false;
                Pad.InvalidateVisual();
                VideoBadge.Sync(VideoMode.On && _engine.S.VideoStatusBadge, false);
                _engine.S.Save();
            };
            cfgStack.Children.Add(chkImm);

            // 屏幕角落状态角标
            var chkBadge = new CheckBox
            {
                Content = "激活时在屏幕右上角显示低透明度状态角标（防迷路）",
                IsChecked = _engine.S.VideoStatusBadge,
                Foreground = textBrush,
                FontSize = 11.5
            };
            chkBadge.Checked += (s, e) =>
            {
                _engine.S.VideoStatusBadge = true;
                VideoBadge.Sync(VideoMode.On, _engine.S.VideoImmersive);
                _engine.S.Save();
            };
            chkBadge.Unchecked += (s, e) =>
            {
                _engine.S.VideoStatusBadge = false;
                VideoBadge.HideBadge();
                _engine.S.Save();
            };
            cfgStack.Children.Add(chkBadge);

            cfgCard.Child = cfgStack;
            BindingsPanel.Children.Add(cfgCard);

            // 3. 9 分区功能速查表
            BindingsPanel.Children.Add(new TextBlock
            {
                Text = "9 分区观影手势映射",
                Foreground = dimBrush,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(4, 2, 0, 6)
            });

            var rows = new (string Zone, string Desc)[]
            {
                ("底边缘 B", "左右拖动速度分级快进退（SMTC / 方向键自动回退）· 双击播放/暂停"),
                ("左边缘 L", "上下滑动调屏幕亮度 · 双击切换夜间预设亮度"),
                ("右边缘 R", "上下滑动调系统音量 · 双击静音切换"),
                ("顶边缘 T", "左右滑动棘轮分档倍速（0.75×–2.0×）· 双击重置 1.0×"),
                ("左上 / 右上角", "TL 双击全屏切换 · TR 双击退出视频模式"),
                ("左下 / 右下角", "BL 双击上一集 · BR 双击下一集（自动放行掌托区）"),
                ("中央全板 PAD", "默认保留光标 · 双指长按 350ms 临时 2× · 双指捏合全屏 · 三指左右滑切集")
            };

            foreach (var r in rows)
            {
                var item = new Border
                {
                    Background = new SolidColorBrush(Color.FromRgb(0x13, 0x15, 0x20)),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(0x22, 0x25, 0x36)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(10, 7, 10, 7),
                    Margin = new Thickness(0, 0, 0, 6)
                };
                var sp = new StackPanel();
                sp.Children.Add(new TextBlock { Text = r.Zone, Foreground = accentBrush, FontSize = 11.5, FontWeight = FontWeights.SemiBold });
                sp.Children.Add(new TextBlock { Text = r.Desc, Foreground = subBrush, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
                item.Child = sp;
                BindingsPanel.Children.Add(item);
            }
        }

        private void BuildNumpadPanel(Brush textBrush, Brush subBrush, Brush dimBrush, Brush accentBrush)
        {
            var cardBg = new SolidColorBrush(Color.FromRgb(0x16, 0x18, 0x24));
            var cardBd = new SolidColorBrush(Color.FromRgb(0x26, 0x2A, 0x3F));

            // 1. 数字小键盘总开关卡片
            var toggleCard = new Border
            {
                Background = NumpadMode.On ? new SolidColorBrush(Color.FromRgb(0x14, 0x24, 0x38)) : cardBg,
                BorderBrush = NumpadMode.On ? new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8)) : cardBd,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 10)
            };
            var toggleDock = new DockPanel();
            var swMode = new CheckBox
            {
                Style = (Style)FindResource("Switch"),
                IsChecked = NumpadMode.On,
                VerticalAlignment = VerticalAlignment.Center
            };
            swMode.Checked += (s, e) => NumpadMode.Set(true, "主界面开关");
            swMode.Unchecked += (s, e) => NumpadMode.Set(false, "主界面开关");
            DockPanel.SetDock(swMode, Dock.Right);
            toggleDock.Children.Add(swMode);

            var toggleInfo = new StackPanel();
            toggleInfo.Children.Add(new TextBlock
            {
                Text = NumpadMode.On ? "触控板数字小键盘 · 已开启" : "触控板数字小键盘 · 未开启",
                Foreground = NumpadMode.On ? new SolidColorBrush(Color.FromRgb(0x7D, 0xD3, 0xFC)) : textBrush,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold
            });
            toggleInfo.Children.Add(new TextBlock
            {
                Text = "可用 Alt+N、托盘菜单或任意手势绑定「数字小键盘（开/关）」随时切换",
                Foreground = dimBrush,
                FontSize = 11,
                Margin = new Thickness(0, 2, 0, 0)
            });
            toggleDock.Children.Add(toggleInfo);
            toggleCard.Child = toggleDock;
            BindingsPanel.Children.Add(toggleCard);

            // 2. 布局与防误触参数卡片
            var cfgCard = new Border
            {
                Background = cardBg,
                BorderBrush = cardBd,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 10)
            };
            var cfgStack = new StackPanel();

            int marginPct = (int)Math.Round(_engine.S.NumpadMargin * 100);
            var marginHeader = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            var marginValTb = new TextBlock { Text = marginPct + "%", Foreground = accentBrush, FontSize = 11.5, FontWeight = FontWeights.SemiBold };
            DockPanel.SetDock(marginValTb, Dock.Right);
            marginHeader.Children.Add(marginValTb);
            marginHeader.Children.Add(new TextBlock { Text = "外圈防误触留白（滑出该区松手可取消本次输入）", Foreground = subBrush, FontSize = 11.5 });
            cfgStack.Children.Add(marginHeader);

            var marginSlider = new Slider
            {
                Minimum = 5,
                Maximum = 15,
                TickFrequency = 1,
                IsSnapToTickEnabled = true,
                Value = Math.Max(5, Math.Min(15, marginPct)),
                Margin = new Thickness(0, 0, 0, 10)
            };
            marginSlider.ValueChanged += (s, e) =>
            {
                int v = (int)Math.Round(marginSlider.Value);
                marginValTb.Text = v + "%";
                _engine.S.NumpadMargin = v / 100.0;
                SyncPadVideoView();
            SyncModeTabDots();
                NumpadOverlay.RefreshLayout(_engine.S);
                _engine.S.Save();
            };
            cfgStack.Children.Add(marginSlider);

            Action<string, bool, Action<bool>> addChk = (label, initial, onToggle) =>
            {
                var chk = new CheckBox
                {
                    Content = label,
                    IsChecked = initial,
                    Foreground = textBrush,
                    FontSize = 11.5,
                    Margin = new Thickness(0, 0, 0, 7)
                };
                chk.Checked += (s, e) => { onToggle(true); _engine.S.Save(); };
                chk.Unchecked += (s, e) => { onToggle(false); _engine.S.Save(); };
                cfgStack.Children.Add(chk);
            };

            addChk("右利手靠右布局（有效键区靠右占 75% 宽度，减少左手掌误触）", _engine.S.NumpadRightAlign, v =>
            {
                _engine.S.NumpadRightAlign = v;
                SyncPadVideoView();
            SyncModeTabDots();
                NumpadOverlay.RefreshLayout(_engine.S);
            });
            addChk("按键轻触微音效（抬指上屏时播放极轻点击反馈音）", _engine.S.NumpadSound, v => _engine.S.NumpadSound = v);
            addChk("全局兜底快捷键 Alt+N（随时一键开启或退出）", _engine.S.NumpadHotkey, v =>
            {
                _engine.S.NumpadHotkey = v;
                SyncNumpadHotkey();
            SyncAbsTouchHotkey();
            });
            addChk("回归物理键盘连续打字时自动退出（防遗忘）", _engine.S.NumpadTypingExit, v => _engine.S.NumpadTypingExit = v);
            addChk("30 秒无操作自动降低悬浮窗透明度", _engine.S.NumpadAutoDim, v => _engine.S.NumpadAutoDim = v);
            addChk("30 秒无操作自动退出数字小键盘", _engine.S.NumpadAutoExit, v => _engine.S.NumpadAutoExit = v);

            cfgCard.Child = cfgStack;
            BindingsPanel.Children.Add(cfgCard);

            // 3. 盲操交互速查卡片
            BindingsPanel.Children.Add(new TextBlock
            {
                Text = "盲操交互与退出通道",
                Foreground = dimBrush,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(4, 2, 0, 6)
            });

            var rows = new (string Title, string Desc)[]
            {
                ("落指瞄准 + 抬指上屏", "手指落板只在右下角悬浮窗高亮光点与键位，确认无误后抬指注入（不受 NumLock 与中文输入法影响）"),
                ("滑偏修正 & 外圈取消", "落偏时无需抬手，直接滑到目标键再松手；想放弃本次输入，滑至外圈留白区松手即可"),
                ("长按退格连发", "按住右上角 ⌫（退格）超过 0.4 秒自动连续删除，适合快速改错"),
                ("光标隔离 & 双指滚动", "单指敲数字时冻结触控板光标与点击（不干扰外接鼠标）；双指滑动原生放行，填表无需退出即可滚页"),
                ("防困死退出通道", "三指轻拍、从顶边缘留白区横向划出、按 Alt+N 或右键托盘图标「123」均可瞬间退出")
            };

            foreach (var r in rows)
            {
                var item = new Border
                {
                    Background = new SolidColorBrush(Color.FromRgb(0x13, 0x15, 0x20)),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(0x22, 0x25, 0x36)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(10, 7, 10, 7),
                    Margin = new Thickness(0, 0, 0, 6)
                };
                var sp = new StackPanel();
                sp.Children.Add(new TextBlock { Text = r.Title, Foreground = accentBrush, FontSize = 11.5, FontWeight = FontWeights.SemiBold });
                sp.Children.Add(new TextBlock { Text = r.Desc, Foreground = subBrush, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
                item.Child = sp;
                BindingsPanel.Children.Add(item);
            }
        }

        private void BuildAbsTouchPanel(Brush textBrush, Brush subBrush, Brush dimBrush, Brush accentBrush)
        {
            var cardBg = new SolidColorBrush(Color.FromRgb(0x16, 0x18, 0x24));
            var cardBd = new SolidColorBrush(Color.FromRgb(0x26, 0x2A, 0x3F));

            // 1. 实验模式总开关卡片
            var toggleCard = new Border
            {
                Background = AbsoluteTouchMode.On ? new SolidColorBrush(Color.FromRgb(0x10, 0x28, 0x24)) : cardBg,
                BorderBrush = AbsoluteTouchMode.On ? new SolidColorBrush(Color.FromRgb(0x34, 0xD3, 0x99)) : cardBd,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 10)
            };
            var toggleDock = new DockPanel();
            var swMode = new CheckBox
            {
                Style = (Style)FindResource("Switch"),
                IsChecked = AbsoluteTouchMode.On,
                VerticalAlignment = VerticalAlignment.Center
            };
            swMode.Checked += (s, e) =>
            {
                AbsoluteTouchMode.Set(true, "主界面开关");
                if (!AbsoluteTouchMode.On) swMode.IsChecked = false;
            };
            swMode.Unchecked += (s, e) => AbsoluteTouchMode.Set(false, "主界面开关");
            DockPanel.SetDock(swMode, Dock.Right);
            toggleDock.Children.Add(swMode);

            var toggleInfo = new StackPanel();
            toggleInfo.Children.Add(new TextBlock
            {
                Text = AbsoluteTouchMode.On ? "全屏绝对映射触控（实验）· 已开启" : "全屏绝对映射触控（实验）· 未开启",
                Foreground = AbsoluteTouchMode.On ? new SolidColorBrush(Color.FromRgb(0x6E, 0xE7, 0xB7)) : textBrush,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold
            });
            toggleInfo.Children.Add(new TextBlock
            {
                Text = "基于 Win32 PT_TOUCH 虚拟触屏 · 按 Ctrl+Alt+T、托盘菜单或手势可随时开关",
                Foreground = dimBrush,
                FontSize = 11,
                Margin = new Thickness(0, 2, 0, 0)
            });
            toggleDock.Children.Add(toggleInfo);
            toggleCard.Child = toggleDock;
            BindingsPanel.Children.Add(toggleCard);

            // 2. 映射区域与精度补偿参数卡片
            var cfgCard = new Border
            {
                Background = cardBg,
                BorderBrush = cardBd,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 10)
            };
            var cfgStack = new StackPanel();

            cfgStack.Children.Add(new TextBlock
            {
                Text = "映射目标区域（多屏建议直接锁定指定显示器，避免跨屏跳动）",
                Foreground = subBrush,
                FontSize = 11.5,
                Margin = new Thickness(0, 0, 0, 6)
            });

            var monitors = AbsoluteTouchMode.GetMonitors();
            var targetList = new List<(string Id, string Label)>();
            if (monitors.Count > 1)
            {
                foreach (var m in monitors) targetList.Add((m.Id, m.Label));
                targetList.Add(("window", "活动窗口"));
                targetList.Add(("monitor", "跟随光标"));
            }
            else
            {
                targetList.Add(("primary", "主屏幕"));
                targetList.Add(("window", "活动窗口"));
                targetList.Add(("monitor", "当前屏幕"));
            }

            var targetBar = new System.Windows.Controls.Primitives.UniformGrid
            {
                Columns = monitors.Count > 1 ? 2 : 3,
                Margin = new Thickness(0, 0, 0, 10)
            };
            string curTarget = string.IsNullOrEmpty(_engine.S.AbsTouchTarget) ? "primary" : _engine.S.AbsTouchTarget;
            foreach (var t in targetList)
            {
                bool sel = string.Equals(curTarget, t.Id, StringComparison.OrdinalIgnoreCase)
                    || (monitors.Count > 1 && string.Equals(curTarget, "primary", StringComparison.OrdinalIgnoreCase) && t.Id == "screen:0");
                var btn = new Button
                {
                    Content = t.Label,
                    Padding = new Thickness(6, 5, 6, 5),
                    Margin = new Thickness(2, 2, 2, 2),
                    FontSize = 11.5,
                    Background = sel ? new SolidColorBrush(Color.FromRgb(0x16, 0x33, 0x2E)) : new SolidColorBrush(Color.FromRgb(0x12, 0x14, 0x1E)),
                    BorderBrush = sel ? new SolidColorBrush(Color.FromRgb(0x34, 0xD3, 0x99)) : cardBd,
                    BorderThickness = new Thickness(1),
                    Foreground = sel ? new SolidColorBrush(Color.FromRgb(0x6E, 0xE7, 0xB7)) : subBrush,
                    Cursor = System.Windows.Input.Cursors.Hand
                };
                string tid = t.Id;
                btn.Click += (s, e) =>
                {
                    _engine.S.AbsTouchTarget = tid;
                    _engine.S.Save();
                    BuildBindings();
                };
                targetBar.Children.Add(btn);
            }
            cfgStack.Children.Add(targetBar);

            int padPct = (int)Math.Round(_engine.S.AbsTouchPadding * 100);
            var padHeader = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            var padValTb = new TextBlock { Text = padPct + "%", Foreground = accentBrush, FontSize = 11.5, FontWeight = FontWeights.SemiBold };
            DockPanel.SetDock(padValTb, Dock.Right);
            padHeader.Children.Add(padValTb);
            padHeader.Children.Add(new TextBlock { Text = "边缘安全外延 Padding（更易触达任务栏与关闭按钮）", Foreground = subBrush, FontSize = 11.5 });
            cfgStack.Children.Add(padHeader);

            var padSlider = new Slider
            {
                Minimum = 0,
                Maximum = 10,
                TickFrequency = 1,
                IsSnapToTickEnabled = true,
                Value = Math.Max(0, Math.Min(10, padPct)),
                Margin = new Thickness(0, 0, 0, 10)
            };
            padSlider.ValueChanged += (s, e) =>
            {
                int v = (int)Math.Round(padSlider.Value);
                padValTb.Text = v + "%";
                _engine.S.AbsTouchPadding = v / 100.0;
                _engine.S.Save();
            };
            cfgStack.Children.Add(padSlider);

            Action<string, bool, Action<bool>> addChk = (label, initial, onToggle) =>
            {
                var chk = new CheckBox
                {
                    Content = label,
                    IsChecked = initial,
                    Foreground = textBrush,
                    FontSize = 11.5,
                    Margin = new Thickness(0, 0, 0, 7)
                };
                chk.Checked += (s, e) => { onToggle(true); _engine.S.Save(); };
                chk.Unchecked += (s, e) => { onToggle(false); _engine.S.Save(); };
                cfgStack.Children.Add(chk);
            };

            addChk("One Euro Filter 自适应防抖（低速稳、高速跟手）", _engine.S.AbsTouchFilter, v => _engine.S.AbsTouchFilter = v);
            addChk("透明光斑与 250ms 轨迹拖尾（关闭则改用系统自带触控圆点）", _engine.S.AbsTouchOverlay, v =>
            {
                _engine.S.AbsTouchOverlay = v;
                AbsoluteTouchOverlay.Sync(AbsoluteTouchMode.On && v);
            });
            addChk("双指轻点快捷右键（适合桌面高频右键场景）", _engine.S.AbsTouchTwoFingerRightClick, v => _engine.S.AbsTouchTwoFingerRightClick = v);
            addChk("单指双击按住框选拖拽（Tap-and-Drag，用于框选文字与图标）", _engine.S.AbsTouchTapAndDrag, v => _engine.S.AbsTouchTapAndDrag = v);
            addChk("全局一键开关 / 紧急逃生热键 Ctrl+Alt+T", _engine.S.AbsTouchHotkey, v =>
            {
                _engine.S.AbsTouchHotkey = v;
                SyncAbsTouchHotkey();
            });

            cfgCard.Child = cfgStack;
            BindingsPanel.Children.Add(cfgCard);

            // 3. 交互说明与已知限制卡片
            BindingsPanel.Children.Add(new TextBlock
            {
                Text = "纯触屏手势与注意事项",
                Foreground = dimBrush,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(4, 2, 0, 6)
            });

            var rows = new (string Title, string Desc)[]
            {
                ("纯电容触屏语义", "单指轻点=左键、单指滑动=惯性滚屏/拖拽、长按=原生右键、双指捏合=缩放旋转、多指并发=独立多点触控"),
                ("外接鼠标自动放行", "触控板操作期间自动屏蔽原生光标与系统滚轮；随时移动外接物理鼠标即可无缝接管，互不干扰"),
                ("已知硬件与系统边界", "无隔空悬停预瞄与 Hover 态；重度多指建议在 Windows 触控板设置中关闭冲突的三/四指手势；操作管理员窗口需以管理员运行 EdgePad")
            };

            foreach (var r in rows)
            {
                var item = new Border
                {
                    Background = new SolidColorBrush(Color.FromRgb(0x13, 0x15, 0x20)),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(0x22, 0x25, 0x36)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(10, 7, 10, 7),
                    Margin = new Thickness(0, 0, 0, 6)
                };
                var sp = new StackPanel();
                sp.Children.Add(new TextBlock { Text = r.Title, Foreground = new SolidColorBrush(Color.FromRgb(0x34, 0xD3, 0x99)), FontSize = 11.5, FontWeight = FontWeights.SemiBold });
                sp.Children.Add(new TextBlock { Text = r.Desc, Foreground = subBrush, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
                item.Child = sp;
                BindingsPanel.Children.Add(item);
            }
        }

        private void OnRadialModeChanged(bool on, string reason)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => OnRadialModeChanged(on, reason)));
                return;
            }
            TxtRadialMode.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            SyncModeTabDots();
            if (!on) RadialOverlay.HideOverlay();
            LogTrace("圆盘菜单：" + (on ? ("呼出 [" + (reason ?? "通用") + "]") : ("关闭 (" + (reason ?? "") + ")")));
        }

        private void OnRadialStateUpdated(RadialVisualState st)
        {
            RadialOverlay.Update(st, isPreview: st != null && st.StatusHint == "预览模式");
        }

        private void OnRadialActionExecuted(string profileName, string label, ActionSpec spec)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => OnRadialActionExecuted(profileName, label, spec)));
                return;
            }
            string detail = spec != null && !string.IsNullOrEmpty(spec.Value) ? (" (" + spec.Value + ")") : "";
            OnNotify("圆盘 [" + profileName + "] → " + label + detail);
            LogTrace("圆盘执行 [" + profileName + "] " + label + detail);
        }

        private void SyncRadialStage(RadialSettings radial, RadialProfile profile)
        {
            _syncingRadialUi = true;
            try
            {
                if (SwRadialTop != null) SwRadialTop.IsChecked = radial.Enabled;
                if (CmbRadialProfile != null)
                {
                    CmbRadialProfile.Items.Clear();
                    CmbRadialProfile.Items.Add("★ 通用配置（默认兜底）");
                    int selIdx = 0;
                    for (int i = 0; i < radial.Apps.Count; i++)
                    {
                        var a = radial.Apps[i];
                        CmbRadialProfile.Items.Add(a.Name + "（" + string.Join(", ", a.Processes) + "）");
                        if (a.Id == _radialSelectedProfileId) selIdx = i + 1;
                    }
                    CmbRadialProfile.SelectedIndex = selIdx;
                }
                if (RadialWheel != null)
                {
                    RadialWheel.SetData(profile, radial.Global, _radialSelectedSector);
                }
            }
            finally
            {
                _syncingRadialUi = false;
            }
        }

        private void OpenRadialSectorEditor(int sectorIdx)
        {
            if (_engine.S.Radial == null) _engine.S.Radial = RadialSettings.CreateDefault();
            var radial = _engine.S.Radial;
            radial.EnsureValid();
            var profile = FindSelectedRadialProfile(radial);
            bool isGlobal = ReferenceEquals(profile, radial.Global);
            profile.EnsureSectors();
            var ownItem = profile.Sectors[sectorIdx];
            var dlg = new RadialSectorDialog(profile.Name, sectorIdx, ownItem, !isGlobal) { Owner = this };
            if (dlg.ShowDialog() == true)
            {
                profile.Sectors[sectorIdx] = dlg.Result;
                _engine.S.Save();
                BuildBindings();
                OnNotify("已更新圆盘 [" + profile.Name + "] " + RadialSettings.DirectionShortNames[sectorIdx]);
            }
        }

        private void BuildRadialPanel(Brush textBrush, Brush subBrush, Brush dimBrush, Brush accentBrush)
        {
            if (_engine.S.Radial == null) _engine.S.Radial = RadialSettings.CreateDefault();
            var radial = _engine.S.Radial;
            radial.EnsureValid();

            var profile = FindSelectedRadialProfile(radial);
            bool isGlobal = ReferenceEquals(profile, radial.Global);
            profile.EnsureSectors();
            if (_radialSelectedSector < 0 || _radialSelectedSector >= RadialProfile.SectorCount) _radialSelectedSector = 0;

            SyncRadialStage(radial, profile);

            var cardBg = new SolidColorBrush(Color.FromRgb(0x16, 0x18, 0x24));
            var cardBd = new SolidColorBrush(Color.FromRgb(0x26, 0x2A, 0x3F));
            var skyBrush = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8));

            int secIdx = _radialSelectedSector;
            var ownItem = profile.Sectors[secIdx];
            bool inherited = !isGlobal && (ownItem == null || ownItem.IsEmpty);
            var effItem = inherited ? radial.Global.Sectors[secIdx] : ownItem;
            string dirName = RadialSettings.DirectionShortNames[secIdx];
            string titleLabel = (effItem != null && !string.IsNullOrWhiteSpace(effItem.Label)) ? effItem.Label : "未设置";

            // 1. 当前选中扇区标题栏 + 继承状态
            var headDock = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            if (!isGlobal)
            {
                if (inherited)
                {
                    var badge = new Border
                    {
                        Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x22, 0x33)),
                        BorderBrush = new SolidColorBrush(Color.FromRgb(0x2E, 0x33, 0x4D)),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(10),
                        Padding = new Thickness(8, 3, 8, 3),
                        VerticalAlignment = VerticalAlignment.Center,
                        Child = new TextBlock { Text = "继承自通用", Foreground = subBrush, FontSize = 10.5 }
                    };
                    DockPanel.SetDock(badge, Dock.Right);
                    headDock.Children.Add(badge);
                }
                else
                {
                    var btnRestore = new Button
                    {
                        Content = "恢复继承",
                        Style = (Style)FindResource("GhostButton"),
                        Padding = new Thickness(9, 4, 9, 4),
                        FontSize = 11,
                        Foreground = accentBrush,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    btnRestore.Click += (s, e) =>
                    {
                        profile.Sectors[secIdx] = new RadialItem();
                        _engine.S.Save();
                        BuildBindings();
                        OnNotify("已恢复 [" + dirName + "] 继承通用配置");
                    };
                    DockPanel.SetDock(btnRestore, Dock.Right);
                    headDock.Children.Add(btnRestore);
                }
            }
            else
            {
                var badge = new Border
                {
                    Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x1A, 0x33)),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(0x3E, 0x34, 0x6E)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(8, 3, 8, 3),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock { Text = "全局兜底", Foreground = accentBrush, FontSize = 10.5 }
                };
                DockPanel.SetDock(badge, Dock.Right);
                headDock.Children.Add(badge);
            }

            var headInfo = new StackPanel();
            headInfo.Children.Add(new TextBlock { Text = dirName + "扇区", Foreground = accentBrush, FontSize = 11.5, FontWeight = FontWeights.Medium });
            headInfo.Children.Add(new TextBlock { Text = titleLabel, Foreground = Brushes.White, FontSize = 15.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 1, 0, 0) });
            headDock.Children.Add(headInfo);
            BindingsPanel.Children.Add(headDock);

            // 2. 一级动作卡片
            var primaryCard = new Border
            {
                Background = cardBg,
                BorderBrush = cardBd,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(13, 11, 13, 11),
                Margin = new Thickness(0, 0, 0, 10)
            };
            var pStack = new StackPanel();
            pStack.Children.Add(new TextBlock { Text = "一级动作（内环）", Foreground = subBrush, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) });

            string actDisplay = (effItem != null && effItem.HasAction && effItem.Action != null)
                ? (string.IsNullOrWhiteSpace(effItem.Action.Display) ? effItem.Action.Value : effItem.Action.Display)
                : "未绑定动作";
            string actDetail = (effItem != null && effItem.HasAction && effItem.Action != null && !string.IsNullOrWhiteSpace(effItem.Action.Value))
                ? effItem.Action.Value : "";

            var actBox = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x0E, 0x10, 0x18)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x28, 0x2C, 0x42)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 0, 0, 10)
            };
            var actBoxStack = new StackPanel();
            actBoxStack.Children.Add(new TextBlock { Text = actDisplay, Foreground = Brushes.White, FontSize = 12.5, FontWeight = FontWeights.Medium });
            if (!string.IsNullOrEmpty(actDetail) && actDetail != actDisplay)
                actBoxStack.Children.Add(new TextBlock { Text = actDetail, Foreground = accentBrush, FontSize = 11, Margin = new Thickness(0, 2, 0, 0) });
            actBox.Child = actBoxStack;
            pStack.Children.Add(actBox);

            var btnEditSector = new Button
            {
                Content = "编辑此扇区动作与二级子项",
                Style = (Style)FindResource("PrimaryButton"),
                Padding = new Thickness(12, 7, 12, 7),
                FontSize = 12
            };
            btnEditSector.Click += (s, e) => OpenRadialSectorEditor(secIdx);
            pStack.Children.Add(btnEditSector);
            primaryCard.Child = pStack;
            BindingsPanel.Children.Add(primaryCard);

            // 3. 二级外环子项预览卡
            var subCard = new Border
            {
                Background = cardBg,
                BorderBrush = cardBd,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(13, 11, 13, 11),
                Margin = new Thickness(0, 0, 0, 10)
            };
            var subStack = new StackPanel();
            int childCount = (effItem != null && effItem.HasChildren) ? effItem.Children.Count : 0;
            var subHeader = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var subCnt = new TextBlock { Text = childCount + " / 4", Foreground = skyBrush, FontSize = 11, FontWeight = FontWeights.SemiBold };
            DockPanel.SetDock(subCnt, Dock.Right);
            subHeader.Children.Add(subCnt);
            subHeader.Children.Add(new TextBlock { Text = "二级外环（外推展开）", Foreground = subBrush, FontSize = 11.5, FontWeight = FontWeights.SemiBold });
            subStack.Children.Add(subHeader);

            if (childCount == 0)
            {
                subStack.Children.Add(new TextBlock
                {
                    Text = "暂无二级子项，当前为单层直达动作。点击上方「编辑」可添加最多 4 个外环子项。",
                    Foreground = dimBrush,
                    FontSize = 11,
                    TextWrapping = TextWrapping.Wrap,
                    LineHeight = 16
                });
            }
            else
            {
                for (int ci = 0; ci < effItem.Children.Count; ci++)
                {
                    var ch = effItem.Children[ci];
                    if (ch == null) continue;
                    var chRow = new Border
                    {
                        Background = new SolidColorBrush(Color.FromRgb(0x0E, 0x10, 0x18)),
                        BorderBrush = new SolidColorBrush(Color.FromRgb(0x23, 0x26, 0x38)),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(7),
                        Padding = new Thickness(9, 6, 9, 6),
                        Margin = new Thickness(0, 0, 0, 5)
                    };
                    var chDock = new DockPanel();
                    string chVal = (ch.Action != null && !string.IsNullOrWhiteSpace(ch.Action.Value)) ? ch.Action.Value : (ch.Action != null ? ch.Action.Display : "");
                    var chActTb = new TextBlock { Text = chVal, Foreground = skyBrush, FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
                    DockPanel.SetDock(chActTb, Dock.Right);
                    chDock.Children.Add(chActTb);
                    chDock.Children.Add(new TextBlock
                    {
                        Text = string.IsNullOrWhiteSpace(ch.Label) ? "子项 " + (ci + 1) : ch.Label,
                        Foreground = textBrush,
                        FontSize = 12,
                        VerticalAlignment = VerticalAlignment.Center
                    });
                    chRow.Child = chDock;
                    subStack.Children.Add(chRow);
                }
            }
            subCard.Child = subStack;
            BindingsPanel.Children.Add(subCard);

            // 4. 若当前选中应用级配置，展示进程规则快捷条
            if (!isGlobal)
            {
                var appCard = new Border
                {
                    Background = cardBg,
                    BorderBrush = cardBd,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(12),
                    Padding = new Thickness(12, 9, 12, 9),
                    Margin = new Thickness(0, 0, 0, 10)
                };
                var appStack = new StackPanel();
                var chkAppOn = new CheckBox
                {
                    Content = "启用「" + profile.Name + "」规则（" + string.Join(", ", profile.Processes) + "）",
                    IsChecked = profile.Enabled,
                    Foreground = textBrush,
                    FontSize = 11.5,
                    Margin = new Thickness(0, 0, 0, 8)
                };
                chkAppOn.Checked += (s, e) => { profile.Enabled = true; _engine.S.Save(); };
                chkAppOn.Unchecked += (s, e) => { profile.Enabled = false; _engine.S.Save(); };
                appStack.Children.Add(chkAppOn);

                var appBtns = new StackPanel { Orientation = Orientation.Horizontal };
                var btnEditApp = new Button { Content = "编辑进程规则", Style = (Style)FindResource("GhostButton"), Padding = new Thickness(10, 4, 10, 4), FontSize = 11, Margin = new Thickness(0, 0, 6, 0) };
                btnEditApp.Click += (s, e) =>
                {
                    var dlg = new RadialAppProfileDialog(profile) { Owner = this };
                    if (dlg.ShowDialog() == true)
                    {
                        profile.Name = dlg.ProfileName;
                        profile.Processes = dlg.Processes;
                        profile.TitleKeywords = dlg.TitleKeywords;
                        _engine.S.Save();
                        BuildBindings();
                    }
                };
                var btnDelApp = new Button { Content = "删除此应用配置", Style = (Style)FindResource("GhostButton"), Padding = new Thickness(10, 4, 10, 4), FontSize = 11 };
                btnDelApp.Click += (s, e) =>
                {
                    radial.Apps.Remove(profile);
                    _radialSelectedProfileId = "global";
                    _engine.S.Save();
                    BuildBindings();
                };
                appBtns.Children.Add(btnEditApp);
                appBtns.Children.Add(btnDelApp);
                appStack.Children.Add(appBtns);
                appCard.Child = appStack;
                BindingsPanel.Children.Add(appCard);
            }

            // 5. 可折叠的高级触发参数卡
            var advCard = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x14, 0x16, 0x22)),
                BorderBrush = cardBd,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(12, 9, 12, 9)
            };
            var advStack = new StackPanel();
            var advToggle = new Button
            {
                Style = (Style)FindResource("GhostButton"),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0, 2, 0, 2),
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            var advHeadDock = new DockPanel();
            var advArrow = new TextBlock { Text = _radialAdvExpanded ? "▾" : "▸", Foreground = dimBrush, FontSize = 12 };
            DockPanel.SetDock(advArrow, Dock.Right);
            advHeadDock.Children.Add(advArrow);
            advHeadDock.Children.Add(new TextBlock { Text = "高级触发参数与预设重置", Foreground = subBrush, FontSize = 11.5, FontWeight = FontWeights.Medium });
            advToggle.Content = advHeadDock;
            advToggle.Click += (s, e) => { _radialAdvExpanded = !_radialAdvExpanded; BuildBindings(); };
            advStack.Children.Add(advToggle);

            if (_radialAdvExpanded)
            {
                var body = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
                var holdHeader = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
                var holdValTb = new TextBlock { Text = radial.HoldMs + " ms", Foreground = accentBrush, FontSize = 11.5, FontWeight = FontWeights.SemiBold };
                DockPanel.SetDock(holdValTb, Dock.Right);
                holdHeader.Children.Add(holdValTb);
                holdHeader.Children.Add(new TextBlock { Text = "底边缘单指长按呼出时间", Foreground = subBrush, FontSize = 11 });
                body.Children.Add(holdHeader);

                var holdSlider = new Slider
                {
                    Minimum = 160,
                    Maximum = 700,
                    TickFrequency = 20,
                    IsSnapToTickEnabled = true,
                    Value = Math.Max(160, Math.Min(700, radial.HoldMs)),
                    IsEnabled = !radial.TwoFingerOnly,
                    Opacity = radial.TwoFingerOnly ? 0.45 : 1.0,
                    Margin = new Thickness(0, 0, 0, 10)
                };
                holdSlider.ValueChanged += (s, e) =>
                {
                    int v = (int)Math.Round(holdSlider.Value);
                    holdValTb.Text = v + " ms";
                    radial.HoldMs = v;
                    _engine.S.Save();
                };
                body.Children.Add(holdSlider);

                Action<string, bool, Action<bool>> addChk = (label, initial, onToggle) =>
                {
                    var chk = new CheckBox
                    {
                        Content = label,
                        IsChecked = initial,
                        Foreground = textBrush,
                        FontSize = 11,
                        Margin = new Thickness(0, 0, 0, 6)
                    };
                    chk.Checked += (s, e) => { onToggle(true); _engine.S.Save(); };
                    chk.Unchecked += (s, e) => { onToggle(false); _engine.S.Save(); };
                    body.Children.Add(chk);
                };

                addChk("仅双指落板时呼出（彻底防底边冲突）", radial.TwoFingerOnly, v =>
                {
                    radial.TwoFingerOnly = v;
                    holdSlider.IsEnabled = !v;
                    holdSlider.Opacity = v ? 0.45 : 1.0;
                });
                addChk("以鼠标光标为中心弹出", radial.PopupAtCursor, v => radial.PopupAtCursor = v);
                addChk("食指松手执行后自动收起", radial.AutoCloseOnRelease, v => radial.AutoCloseOnRelease = v);
                addChk("视频模式下临时禁用圆盘", radial.DisableInVideoMode, v => radial.DisableInVideoMode = v);

                var btnResetRadial = new Button
                {
                    Content = "恢复圆盘默认预设（通用 + 常用软件）",
                    Style = (Style)FindResource("GhostButton"),
                    Padding = new Thickness(10, 5, 10, 5),
                    FontSize = 11,
                    Margin = new Thickness(0, 4, 0, 0)
                };
                btnResetRadial.Click += (s, e) =>
                {
                    if (MessageBox.Show(this, "恢复全部圆盘菜单（通用 + 常用软件）为默认预设？", "恢复圆盘预设",
                        MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                    {
                        bool keepOn = radial.Enabled;
                        _engine.S.Radial = RadialSettings.CreateDefault();
                        _engine.S.Radial.Enabled = keepOn;
                        _radialSelectedProfileId = "global";
                        _engine.S.Save();
                        BuildBindings();
                        OnNotify("已恢复圆盘菜单默认预设");
                    }
                };
                body.Children.Add(btnResetRadial);
                advStack.Children.Add(body);
            }

            advCard.Child = advStack;
            BindingsPanel.Children.Add(advCard);
        }

        private void BuildPrefsInspector(Brush textBrush, Brush subBrush, Brush dimBrush, Brush accentBrush)
        {
            var cardBg = new SolidColorBrush(Color.FromRgb(0x16, 0x18, 0x24));
            var cardBd = new SolidColorBrush(Color.FromRgb(0x26, 0x2A, 0x3F));

            BindingsPanel.Children.Add(new TextBlock { Text = "设置概览", Foreground = accentBrush, FontSize = 11.5, FontWeight = FontWeights.Medium, Margin = new Thickness(0, 0, 0, 2) });
            BindingsPanel.Children.Add(new TextBlock { Text = "触控与音效说明", Foreground = Brushes.White, FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 12) });

            Action<string, string> addTip = (title, body) =>
            {
                var b = new Border
                {
                    Background = cardBg,
                    BorderBrush = cardBd,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(11),
                    Padding = new Thickness(12, 10, 12, 10),
                    Margin = new Thickness(0, 0, 0, 8)
                };
                var sp = new StackPanel();
                sp.Children.Add(new TextBlock { Text = title, Foreground = textBrush, FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
                sp.Children.Add(new TextBlock { Text = body, Foreground = subBrush, FontSize = 11, LineHeight = 16.5, TextWrapping = TextWrapping.Wrap });
                b.Child = sp;
                BindingsPanel.Children.Add(b);
            };

            addTip("持久软混音音频引擎", "采用后台 waveOut 持久流并在落指时提前唤醒声卡功放，消除首声被吞与频繁开关流导致的时响时不响；所有音效峰值统一归一化，多声重叠时软限幅避免突然变响/破音。走系统默认输出设备，因此会随系统音量与音量合成器里 EdgePad 的音量成比例变化。");
            addTip("圆盘专属 6 态音效", "开启「手势与圆盘提示音」后，圆盘呼出、划过一级扇区、进入外环二级子项、退回中心区、执行确认与取消收起均有独立音色反馈。");
            addTip("防误触与物理打字识别", "仅真实物理键盘会触发打字防误触，程序自身注入的音量/快捷键不再打断边缘滑动与光标冻结；手误触防误触区时既不触发手势，也不会让物理鼠标点击误响触摸板点击音。");
            addTip("窗口缩放跟手与不越界", "缩放由后台线程「单帧在途 + 确认 + 限频」投递，目标窗口应用上一帧后才发下一帧并只保留最新矩形：消息不堆积、白块黑块消失、延迟不随拖动时长累积；缩放结果按生效边锚定夹在当前显示器工作区内，不会拖出屏幕。");
            addTip("手指切换 / 静止触发调整窗口", "三指拖动时可分别设置：抬起一根剩二指、抬起两根剩一指、或三指保持不动，各自保持设定毫秒后进入调整窗口大小，可与调整键并用；与「三指拖动抬指续拖」联动，详情见左侧设置说明。");
            addTip("窗口拖动/调整黑名单", "默认内置 AltSnap 的进程与窗口类黑名单（开始菜单、搜索、远程桌面、屏幕键盘、虚拟机、LOL 客户端、任务栏、任务视图、Alt-Tab、音量条、右键菜单、托盘溢出等），可在左列文本框增删，或点「拾取程序」十字准星选取窗口直接加入进程黑名单。");
        }

        private void BuildSyncInspector(Brush textBrush, Brush subBrush, Brush dimBrush, Brush accentBrush)
        {
            var cardBg = new SolidColorBrush(Color.FromRgb(0x16, 0x18, 0x24));
            var cardBd = new SolidColorBrush(Color.FromRgb(0x26, 0x2A, 0x3F));

            BindingsPanel.Children.Add(new TextBlock { Text = "配置信息", Foreground = accentBrush, FontSize = 11.5, FontWeight = FontWeights.Medium, Margin = new Thickness(0, 0, 0, 2) });
            BindingsPanel.Children.Add(new TextBlock { Text = "当前本地与同步状态", Foreground = Brushes.White, FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 12) });

            bool hasDav = !string.IsNullOrWhiteSpace(_engine.S.WebDavUrl);
            var card = new Border
            {
                Background = cardBg,
                BorderBrush = cardBd,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 10)
            };
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = "WebDAV 状态", Foreground = dimBrush, FontSize = 11 });
            sp.Children.Add(new TextBlock
            {
                Text = hasDav ? ("已配置：" + _engine.S.WebDavUrl) : "尚未配置 WebDAV 云同步",
                Foreground = hasDav ? new SolidColorBrush(Color.FromRgb(0x34, 0xD3, 0x99)) : subBrush,
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 3, 0, 10)
            });
            sp.Children.Add(new TextBlock { Text = "配置文件路径", Foreground = dimBrush, FontSize = 11 });
            sp.Children.Add(new TextBlock
            {
                Text = Settings.Path,
                Foreground = subBrush,
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 3, 0, 0)
            });
            card.Child = sp;
            BindingsPanel.Children.Add(card);
        }

        private void SyncModeTabDots()
        {
            var offBrush = new SolidColorBrush(Color.FromRgb(0x34, 0x38, 0x50));
            if (DotTabVideo != null)
                DotTabVideo.Fill = VideoMode.On ? new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8)) : offBrush;
            if (DotTabNumpad != null)
                DotTabNumpad.Fill = NumpadMode.On ? new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8)) : offBrush;
            if (DotTabAbsTouch != null)
                DotTabAbsTouch.Fill = AbsoluteTouchMode.On ? new SolidColorBrush(Color.FromRgb(0x34, 0xD3, 0x99)) : offBrush;
            if (DotTabRadial != null)
            {
                bool radialEnabled = _engine.S != null && _engine.S.Radial != null && _engine.S.Radial.Enabled;
                DotTabRadial.Fill = RadialMenuMode.Active
                    ? new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8))
                    : (radialEnabled ? new SolidColorBrush(Color.FromRgb(0xA7, 0x8B, 0xFA)) : offBrush);
            }
        }

        private RadialProfile FindSelectedRadialProfile(RadialSettings radial)
        {
            if (_radialSelectedProfileId == "global" || radial.Apps == null)
                return radial.Global;
            foreach (var a in radial.Apps)
                if (a != null && a.Id == _radialSelectedProfileId) return a;
            return radial.Global;
        }

        private static ResolvedRadialMenu BuildResolvedPreview(RadialSettings radial, RadialProfile profile)
        {
            if (profile == null || ReferenceEquals(profile, radial.Global))
                return radial.ResolveFor("", "");
            string proc = (profile.Processes != null && profile.Processes.Count > 0) ? profile.Processes[0] : "";
            string title = (profile.TitleKeywords != null && profile.TitleKeywords.Count > 0) ? profile.TitleKeywords[0] : "";
            return radial.ResolveFor(proc, title);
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
                ClickSuppressor.DisarmPointerFreeze();
                Native.ClipCursor(IntPtr.Zero);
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
