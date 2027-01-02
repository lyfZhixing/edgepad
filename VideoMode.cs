using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.Control;

namespace EdgePad
{
    public enum VideoPlayerKind
    {
        Browser,
        GlobalSpeed,
        PotPlayer,
        Vlc,
        Mpv,
        SystemPlayer,
        Generic,
        Mpc,
        KmPlayer,
        QqPlayer,
        Storm,
        Xmp,
        TvBoxDesktop
    }

    public enum VideoWebSite
    {
        Unknown,
        Bilibili,
        TencentVideo,
        YouTube,
        iQiyi
    }

    public sealed class VideoFeedback
    {
        public string Title;
        public string Detail;
        public int Percent;   // -1 表示不显示进度条
    }

    /// <summary>
    /// 观影交互模式（9 分区 + 混合控制后端 + 多指快捷）：
    /// - 底边缘 B：速度分级进度精调（SMTC 优先，无会话/不支持时自动节流回退方向键）/ 双击播放暂停
    /// - 左边缘 L：上下滑调亮度 / 双击切换夜间预设亮度
    /// - 右边缘 R：上下滑调音量 / 双击静音
    /// - 顶边缘 T：左右滑棘轮分档倍速 / 双击恢复 1.0×
    /// - 四角 TL/TR/BL/BR：独立触发区，仅双击分别触发 全屏 / 退出视频模式 / 上一集 / 下一集（不参与边缘滑动，避免点角误触亮度/音量）
    /// - 全板 PAD：双指原地长按 350ms 临时 2×（松手恢复）、双指捏合全屏/退出、三指左右滑切集
    /// - 可选“全板沉浸锁”：开启后屏蔽中央区单指光标，整板映射为手机观影手势
    /// </summary>
    public static class VideoMode
    {
        private static volatile bool _on;
        public static bool On { get { return _on; } }

        public static event Action<bool> Changed;
        public static event Action<VideoFeedback> Feedback;
        /// <summary>供日志与自检观测视频模式触发的逻辑动作（actionId, detail）。</summary>
        public static event Action<string, string> ActionExecuted;
        public static VideoFeedback LastFeedback;

        /// <summary>可注入的前台进程名获取器（测试用，默认读前台窗口进程名）。</summary>
        public static Func<string> ForegroundProcessResolver;
        /// <summary>可注入的前台窗口标题获取器（测试用，默认读 GetWindowTextW）。</summary>
        public static Func<string> ForegroundTitleResolver;
        /// <summary>可注入的前台窗口全屏状态判定器（测试用，默认读真实前台窗口几何状态）。</summary>
        public static Func<bool> ForegroundFullscreenResolver;

        private static volatile GlobalSystemMediaTransportControlsSessionManager _manager;
        private static volatile GlobalSystemMediaTransportControlsSession _scrubSession;

        private static readonly object Gate = new object();
        private static readonly object SeekGate = new object();

        private static bool _scrubActive;
        private static bool _seekUnsupported;
        private static TimeSpan _startPos, _basePos, _minPos, _maxPos, _duration;

        private static bool _seeking;
        private static TimeSpan? _pending;

        // ---- 边缘手势状态 ----
        private static string _activeEdge;
        private static double _edgeSx, _edgeSy;
        private static double _lastNx, _lastNy;
        private static long _lastMoveMs;
        private static int _edgeSteps;
        private static double _seekAccumSec;
        private static int _lastSeekSec;
        private static long _lastKeySeekMs;
        private static double _lastKeySeekNx;

        // 沉浸子模式（中央区单指）方向锁定：0=未定 1=横(进度) 2=左竖(亮度) 3=右竖(音量)
        private static int _immAxis;

        // ---- 倍速棘轮状态 ----
        private static readonly double[] SpeedLevels = { 0.75, 1.0, 1.25, 1.5, 2.0 };
        private static int _speedIndex = 1; // 1.0x
        private static bool _nightActive;
        private static int _savedDayBrightness = 75;

        // ---- 多指状态（双指长按 2× / 双指捏合 / 三指切集）----
        private static bool _twoTracking;
        private static long _twoStartMs;
        private static long _twoLastMs;
        private static double _twoCx0, _twoCy0, _twoSep0, _twoMaxDrift;
        private static bool _twoPinchFired;
        private static bool _temp2xActive;
        private static VideoPlayerKind _temp2xKind;

        private static bool _threeTracking;
        private static double _threeCx0, _threeCy0;
        private static bool _threeSwipeFired;

        private const double SeekDeadzone = 0.03;
        private const double SeekStepWidth = 0.035;
        private const int KeySeekThrottleMs = 120;
        private const double SpeedRatchetWidth = 0.12;
        private const int Temp2xHoldMs = 350;
        private const double Temp2xMaxDrift = 0.025;
        private const double TwoPinchMinRelDelta = 0.28;
        private const double ThreeSwipeThreshold = 0.12;

        /// <summary>提前在后台把 SMTC 管理器拿到手，避免手势发生时在界面线程上等 COM。</summary>
        public static void WarmUp()
        {
            if (_manager != null) return;
            Task.Run(() =>
            {
                try
                {
                    var op = GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask();
                    if (op.Wait(2000) && op.Result != null) _manager = op.Result;
                }
                catch { }
            });
        }

        public static void Set(bool on)
        {
            if (_on == on) return;
            _on = on;
            if (!on)
            {
                EndTempSpeed2x(false);
                EndEdge();
                ResetMultiState();
                _speedIndex = 1;
            }
            try { var h = Changed; if (h != null) h(on); } catch { }
        }

        public static void Toggle() { Set(!_on); }

        /// <summary>识别当前前台播放器类型，用于匹配专属快捷键策略。</summary>
        public static VideoPlayerKind DetectPlayer(string presetOverride = "auto")
        {
            if (!string.IsNullOrEmpty(presetOverride) && !presetOverride.Equals("auto", StringComparison.OrdinalIgnoreCase))
            {
                switch (presetOverride.ToLowerInvariant())
                {
                    case "browser": return VideoPlayerKind.Browser;
                    case "globalspeed": return VideoPlayerKind.GlobalSpeed;
                    case "potplayer": return VideoPlayerKind.PotPlayer;
                    case "vlc": return VideoPlayerKind.Vlc;
                    case "mpv": return VideoPlayerKind.Mpv;
                    case "system": return VideoPlayerKind.SystemPlayer;
                    default: return VideoPlayerKind.Generic;
                }
            }

            string proc = GetForegroundProcessName();
            if (string.IsNullOrEmpty(proc)) return VideoPlayerKind.Generic;
            string p = ForegroundApp.NormalizeProc(proc);
            if (string.IsNullOrEmpty(p)) return VideoPlayerKind.Generic;
            if (p == "chrome" || p == "msedge" || p == "firefox" || p == "brave" || p == "opera"
                || p == "vivaldi" || p == "arc" || p == "360chrome" || p == "qqbrowser" || p == "waterfox")
                return VideoPlayerKind.Browser;
            if (p.StartsWith("potplayer", StringComparison.Ordinal))
                return VideoPlayerKind.PotPlayer;
            if (p == "vlc")
                return VideoPlayerKind.Vlc;
            if (p == "mpv" || p == "mpvnet")
                return VideoPlayerKind.Mpv;
            // NormalizeProc 会去掉连字符：mpc-hc64 → mpchc64
            if (p == "mpchc" || p == "mpchc64" || p == "mpcbe" || p == "mpcbe64")
                return VideoPlayerKind.Mpc;
            if (p == "kmplayer" || p == "kmplayer64" || p == "kmp")
                return VideoPlayerKind.KmPlayer;
            if (p == "qqplayer")
                return VideoPlayerKind.QqPlayer;
            if (p == "storm" || p == "stormplayer")
                return VideoPlayerKind.Storm;
            if (p == "xmp")
                return VideoPlayerKind.Xmp;
            if (p == "tvboxdesktop" || p == "tvbox")
                return VideoPlayerKind.TvBoxDesktop;
            if (p == "microsoft.media.player" || p == "video.ui" || p == "mediaplayer" || p == "wmplayer")
                return VideoPlayerKind.SystemPlayer;
            if (p == "applicationframehost")
            {
                string title = GetForegroundWindowTitle();
                if (!string.IsNullOrEmpty(title)
                    && (title.IndexOf("媒体播放器", StringComparison.OrdinalIgnoreCase) >= 0
                        || title.IndexOf("Media Player", StringComparison.OrdinalIgnoreCase) >= 0
                        || title.IndexOf("电影和电视", StringComparison.OrdinalIgnoreCase) >= 0
                        || title.IndexOf("Movies & TV", StringComparison.OrdinalIgnoreCase) >= 0))
                    return VideoPlayerKind.SystemPlayer;
            }
            return VideoPlayerKind.Generic;
        }

        private static string GetForegroundProcessName()
        {
            if (ForegroundProcessResolver != null)
            {
                try { return ForegroundProcessResolver() ?? ""; }
                catch { return ""; }
            }
            return ForegroundApp.GetProcessName();
        }

        private static string GetForegroundWindowTitle()
        {
            if (ForegroundTitleResolver != null)
            {
                try { return ForegroundTitleResolver() ?? ""; }
                catch { return ""; }
            }
            return ForegroundApp.GetWindowTitle();
        }

        /// <summary>根据浏览器窗口标题识别具体视频网站，以匹配站点原生快捷键。</summary>
        public static VideoWebSite DetectWebSite(VideoPlayerKind kind)
        {
            if (kind != VideoPlayerKind.Browser && kind != VideoPlayerKind.GlobalSpeed) return VideoWebSite.Unknown;
            string title = GetForegroundWindowTitle();
            if (string.IsNullOrEmpty(title)) return VideoWebSite.Unknown;
            if (title.IndexOf("哔哩哔哩", StringComparison.OrdinalIgnoreCase) >= 0
                || title.IndexOf("bilibili", StringComparison.OrdinalIgnoreCase) >= 0)
                return VideoWebSite.Bilibili;
            if (title.IndexOf("腾讯视频", StringComparison.OrdinalIgnoreCase) >= 0
                || title.IndexOf("v.qq.com", StringComparison.OrdinalIgnoreCase) >= 0)
                return VideoWebSite.TencentVideo;
            if (title.IndexOf("youtube", StringComparison.OrdinalIgnoreCase) >= 0)
                return VideoWebSite.YouTube;
            if (title.IndexOf("爱奇艺", StringComparison.OrdinalIgnoreCase) >= 0
                || title.IndexOf("iqiyi", StringComparison.OrdinalIgnoreCase) >= 0)
                return VideoWebSite.iQiyi;
            return VideoWebSite.Unknown;
        }

        /// <summary>命令行自检用：打印当前 SMTC 会话。</summary>
        public static string Probe()
        {
            try
            {
                var s = SessionBlocking();
                if (s == null) return "目前没有媒体会话";
                var info = s.GetPlaybackInfo();
                var t = s.GetTimelineProperties();
                string status = info != null ? info.PlaybackStatus.ToString() : "?";
                if (t == null) return "app=" + s.SourceAppUserModelId + " status=" + status + " timeline=null";
                bool playing = info != null && info.PlaybackStatus.ToString() == "Playing";
                double rate = info != null && info.PlaybackRate.HasValue && info.PlaybackRate.Value > 0
                    ? info.PlaybackRate.Value : 1.0;
                double age = t.LastUpdatedTime == default(DateTimeOffset)
                    ? double.NaN : (DateTimeOffset.UtcNow - t.LastUpdatedTime).TotalSeconds;
                bool trusted;
                var est = EstimatePosition(t.Position, t.StartTime, t.EndTime, playing,
                    t.LastUpdatedTime, DateTimeOffset.UtcNow, rate, out trusted);
                return "app=" + s.SourceAppUserModelId + " status=" + status
                       + " pos=" + t.Position + " est=" + est + " trusted=" + (trusted ? "1" : "0")
                       + " age=" + (double.IsNaN(age) ? "无" : age.ToString("0.0") + "s")
                       + " rate=" + rate.ToString("0.##")
                       + " start=" + t.StartTime + " end=" + t.EndTime
                       + " seek=" + t.MinSeekTime + ".." + t.MaxSeekTime;
            }
            catch (Exception ex) { return "异常：" + ex.Message; }
        }

        // ===================== 统一手势拦截入口 =====================

        /// <summary>桌面本地播放器优先走前台键盘快捷键，避免被后台浏览器的 SMTC 媒体会话劫持。</summary>
        internal static bool IsLocalDesktopPlayer(VideoPlayerKind kind)
        {
            return kind == VideoPlayerKind.PotPlayer
                || kind == VideoPlayerKind.Vlc
                || kind == VideoPlayerKind.Mpv
                || kind == VideoPlayerKind.Mpc
                || kind == VideoPlayerKind.KmPlayer
                || kind == VideoPlayerKind.QqPlayer
                || kind == VideoPlayerKind.Storm
                || kind == VideoPlayerKind.Xmp
                || kind == VideoPlayerKind.TvBoxDesktop;
        }

        /// <summary>判定 SMTC 会话来源是否与当前前台进程匹配，防止后台标签页/音乐软件抢走前景播放器的控制权。</summary>
        internal static bool SessionMatchesForeground(string sourceAppId, string foregroundProc)
        {
            if (string.IsNullOrWhiteSpace(sourceAppId)) return false;
            string fg = ForegroundApp.NormalizeProc(foregroundProc);
            if (string.IsNullOrEmpty(fg)) return true;
            string src = sourceAppId.ToLowerInvariant();
            string srcNorm = CompactId(src);
            string fgNorm = CompactId(fg);
            if (src.IndexOf(fg, StringComparison.OrdinalIgnoreCase) >= 0
                || (fgNorm.Length > 0 && srcNorm.IndexOf(fgNorm, StringComparison.OrdinalIgnoreCase) >= 0)) return true;
            if (fg == "msedge" && src.IndexOf("edge", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (fg == "chrome" && src.IndexOf("chrome", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (fg == "firefox" && src.IndexOf("firefox", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (fg == "microsoft.media.player" && src.IndexOf("zunemusic", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (fg == "video.ui" && src.IndexOf("zunevideo", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        /// <summary>只保留字母数字用于 AUMID 与进程名的宽松比对（com.tvbox.desktop ↔ tvboxdesktop）。</summary>
        private static string CompactId(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new System.Text.StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        private static bool IsSessionMatchingForeground(GlobalSystemMediaTransportControlsSession session)
        {
            if (session == null) return false;
            try { return SessionMatchesForeground(session.SourceAppUserModelId, GetForegroundProcessName()); }
            catch { return false; }
        }

        /// <summary>单指落入边缘或沉浸中央区时初始化状态。</summary>
        public static void BeginEdge(string edge, double nx, double ny, long now, bool dryRun = false, string preset = "auto")
        {
            _activeEdge = edge;
            _edgeSx = nx;
            _edgeSy = ny;
            _lastNx = nx;
            _lastNy = ny;
            _lastMoveMs = now;
            _edgeSteps = 0;
            _seekAccumSec = 0;
            _lastSeekSec = 0;
            _lastKeySeekMs = 0;
            _lastKeySeekNx = nx;
            _immAxis = 0;

            if (!dryRun && (edge == "B" || edge == "PAD"))
            {
                var kind = DetectPlayer(preset);
                if (!IsLocalDesktopPlayer(kind))
                    BeginScrubInternal(false);
            }
        }

        /// <summary>
        /// 处理视频模式下的边缘滑动或沉浸区单指滑动。
        /// 返回 true 表示已触发/锁定滑动（阻止抬手时误判为轻点）。
        /// </summary>
        public static bool HandleEdgeDrag(string edge, double nx, double ny, int maxX, int maxY, long now, Settings s, bool dryRun = false)
        {
            if (!_on || string.IsNullOrEmpty(edge)) return false;

            double dxNorm = nx - _edgeSx;
            double dyNorm = ny - _edgeSy;
            double dxDev = dxNorm * maxX;
            double dyDev = dyNorm * maxY;

            // 全板沉浸锁（中央区单指）：按起手方向自动锁定 横=进度 / 左半竖=亮度 / 右半竖=音量
            if (edge == "PAD")
            {
                if (_immAxis == 0)
                {
                    if (Math.Abs(dxNorm) < SeekDeadzone && Math.Abs(dyNorm) < SeekDeadzone)
                    {
                        _lastNx = nx; _lastNy = ny; _lastMoveMs = now;
                        return false;
                    }
                    if (Math.Abs(dxNorm) >= Math.Abs(dyNorm))
                        _immAxis = 1;
                    else
                        _immAxis = _edgeSx < 0.5 ? 2 : 3;
                }

                if (_immAxis == 1) return HandleSeekDrag(nx, now, dryRun);
                if (_immAxis == 2) return HandleBrightnessDrag(dyDev, s, dryRun);
                return HandleVolumeDrag(dyDev, s, dryRun);
            }

            if (edge == "B")
            {
                if (Math.Abs(dyDev) > Math.Abs(dxDev) && _lastSeekSec == 0 && _lastKeySeekMs == 0)
                {
                    _lastNx = nx; _lastNy = ny; _lastMoveMs = now;
                    return false;
                }
                return HandleSeekDrag(nx, now, dryRun);
            }

            if (edge == "L")
            {
                if (Math.Abs(dxDev) > Math.Abs(dyDev) && _edgeSteps == 0) return false;
                return HandleBrightnessDrag(dyDev, s, dryRun);
            }

            if (edge == "R")
            {
                if (Math.Abs(dxDev) > Math.Abs(dyDev) && _edgeSteps == 0) return false;
                return HandleVolumeDrag(dyDev, s, dryRun);
            }

            if (edge == "T")
            {
                if (Math.Abs(dyDev) > Math.Abs(dxDev) && _edgeSteps == 0) return false;
                return HandleSpeedRatchet(dxNorm, s != null ? s.VideoPlayerPreset : "auto", dryRun);
            }

            return false;
        }

        public static void EndEdge()
        {
            _activeEdge = null;
            _edgeSteps = 0;
            _immAxis = 0;
            EndScrub();
        }

        private static bool HandleSeekDrag(double nx, long now, bool dryRun)
        {
            double dxNorm = nx - _edgeSx;
            if (Math.Abs(dxNorm) < SeekDeadzone && _lastSeekSec == 0 && _lastKeySeekMs == 0)
            {
                _lastNx = nx;
                _lastMoveMs = now;
                return false;
            }

            double dtSec = Math.Max(0.008, (now - _lastMoveMs) / 1000.0);
            double stepDx = nx - _lastNx;
            double vel = Math.Abs(stepDx) / dtSec; // 归一化宽度/秒
            _lastNx = nx;
            _lastMoveMs = now;

            bool useSmtc;
            lock (Gate) useSmtc = _scrubActive && !_seekUnsupported;

            if (useSmtc && !dryRun)
            {
                // 速度分级：慢滑精调（约 60s/整板），快滑大跨度（约 220s/整板）
                double secPerUnit = vel < 0.55 ? 60.0 : 220.0;
                _seekAccumSec += stepDx * secPerUnit;
                int targetSec = (int)Math.Round(_seekAccumSec);
                if (targetSec > 180) targetSec = 180;
                if (targetSec < -180) targetSec = -180;
                if (targetSec != _lastSeekSec && Math.Abs(targetSec - _lastSeekSec) >= 2)
                {
                    _lastSeekSec = targetSec;
                    Scrub(targetSec);
                    EmitAction("video.seek.smtc", (targetSec >= 0 ? "+" : "") + targetSec + "s");
                }
                return true;
            }

            // 键盘回退模式（或 DryRun）：按固定位移步进 + 120ms 节流，防止网页播放器队列堆积
            double deltaFromLastKey = nx - _lastKeySeekNx;
            if (Math.Abs(deltaFromLastKey) >= SeekStepWidth && (now - _lastKeySeekMs >= KeySeekThrottleMs || _lastKeySeekMs == 0))
            {
                int dir = deltaFromLastKey > 0 ? 1 : -1;
                _lastKeySeekNx = nx;
                _lastKeySeekMs = now;
                string key = dir > 0 ? "Right" : "Left";
                EmitAction("video.seek.key", key);
                if (!dryRun) KeySender.SendChord(key);
                Post(dir > 0 ? "快进 →" : "← 快退", vel >= 0.55 ? "快速跳转" : "精准步进", -1);
            }
            return true;
        }

        private static bool HandleBrightnessDrag(double dyDev, Settings s, bool dryRun)
        {
            int unit = s != null ? Math.Max(15, s.BrightnessStep) : 45;
            // 上滑（dy < 0）变亮，下滑（dy > 0）变暗
            int steps = (int)Math.Truncate(-dyDev / unit);
            if (steps == _edgeSteps) return _edgeSteps != 0;
            int diff = steps - _edgeSteps;
            _edgeSteps = steps;

            EmitAction("video.brightness", diff > 0 ? "+" + diff : diff.ToString());
            if (!dryRun)
            {
                _nightActive = false;
                Brightness.Adjust(diff, (level, ok) =>
                {
                    if (ok && level >= 0) Post("屏幕亮度", level + "%", level);
                    else Post("屏幕亮度", "当前显示器不支持调光", -1);
                });
            }
            return true;
        }

        private static bool HandleVolumeDrag(double dyDev, Settings s, bool dryRun)
        {
            int unit = s != null ? Math.Max(10, s.VolumeStep) : 25;
            // 上滑（dy < 0）加大音量，下滑（dy > 0）减小音量
            int steps = (int)Math.Truncate(-dyDev / unit);
            if (steps == _edgeSteps) return _edgeSteps != 0;
            int diff = steps - _edgeSteps;
            _edgeSteps = steps;

            EmitAction("video.volume", diff > 0 ? "+" + diff : diff.ToString());
            if (!dryRun)
            {
                float newVol;
                if (Audio.TryAdjustVolume(diff * 0.02f, out newVol))
                {
                    int pct = (int)Math.Round(newVol * 100);
                    Post("音量", pct + "%", pct);
                }
                else
                {
                    string key = diff > 0 ? "VolumeUp" : "VolumeDown";
                    int count = Math.Min(6, Math.Abs(diff));
                    for (int i = 0; i < count; i++) KeySender.SendChord(key);
                    Post(diff > 0 ? "音量 +" : "音量 −", "系统音量键", -1);
                }
            }
            return true;
        }

        private static bool HandleSpeedRatchet(double dxNorm, string preset, bool dryRun)
        {
            int steps = (int)Math.Truncate(dxNorm / SpeedRatchetWidth);
            if (steps == _edgeSteps) return _edgeSteps != 0;
            int dir = Math.Sign(steps - _edgeSteps);
            _edgeSteps = steps;

            StepSpeed(dir, preset, dryRun);
            return true;
        }

        /// <summary>双击任意视频模式分区（B/L/R/T/TL/TR/BL/BR/PAD）。返回 true 表示已消费。</summary>
        public static bool TryHandleDoubleTap(string zone, Settings s, bool dryRun = false)
        {
            if (!_on || string.IsNullOrEmpty(zone)) return false;
            string preset = s != null ? s.VideoPlayerPreset : "auto";

            switch (zone)
            {
                case "B":
                case "PAD":
                    EmitAction("video.playpause", zone);
                    if (!dryRun) TogglePlayPause(preset);
                    return true;

                case "L":
                    ToggleNightBrightness(s != null ? s.VideoNightBrightness : 30, dryRun);
                    return true;

                case "R":
                    ToggleMute(dryRun);
                    return true;

                case "T":
                    ResetSpeed(preset, dryRun);
                    return true;

                case "TL":
                    ToggleFullscreen(preset, dryRun);
                    return true;

                case "TR":
                    EmitAction("video.exit", "TR.tap2");
                    // 退出视频模式时同步退出播放器/浏览器的全屏，避免只剩触控板退回通用模式而画面仍卡在全屏
                    bool exitedFullscreen = ExitFullscreenIfNeeded(preset, dryRun);
                    Post("视频模式", exitedFullscreen ? "已退出视频模式并退出全屏" : "已退出视频模式", -1);
                    Set(false);
                    return true;

                case "BL":
                    PrevEpisode(preset, dryRun);
                    return true;

                case "BR":
                    NextEpisode(preset, dryRun);
                    return true;

                default:
                    return false;
            }
        }

        /// <summary>
        /// 处理视频模式下的多指手势（双指原地长按 2×、双指捏合全屏/退出、三指左右切集）。
        /// 返回 true 表示本帧已被视频模式消费。
        /// </summary>
        public static bool TryHandleMulti(List<Contact> contacts, int ccEff, int maxX, int maxY, long now, Settings s, bool dryRun = false)
        {
            if (!_on) return false;
            int n = contacts == null ? 0 : contacts.Count;
            string preset = s != null ? s.VideoPlayerPreset : "auto";

            // 只要离开双指，立刻释放临时 2× 并清双指状态
            if (n != 2 || ccEff != 2)
            {
                if (_temp2xActive) EndTempSpeed2x(dryRun);
                _twoTracking = false;
                _twoPinchFired = false;
            }

            // 只要离开三指，清三指状态
            if (n != 3 || ccEff != 3)
            {
                _threeTracking = false;
                _threeSwipeFired = false;
            }

            // 三指左右滑：切集（上一集 / 下一集）
            if (n == 3 && ccEff == 3)
            {
                double cx = 0, cy = 0;
                for (int i = 0; i < 3; i++)
                {
                    cx += contacts[i].X / Math.Max(1, maxX);
                    cy += contacts[i].Y / Math.Max(1, maxY);
                }
                cx /= 3.0; cy /= 3.0;

                if (!_threeTracking)
                {
                    _threeTracking = true;
                    _threeCx0 = cx;
                    _threeCy0 = cy;
                    _threeSwipeFired = false;
                    return true;
                }

                if (!_threeSwipeFired)
                {
                    double dx = cx - _threeCx0;
                    double dy = cy - _threeCy0;
                    if (Math.Abs(dx) >= ThreeSwipeThreshold && Math.Abs(dx) > Math.Abs(dy) * 1.4)
                    {
                        _threeSwipeFired = true;
                        if (dx > 0) NextEpisode(preset, dryRun);
                        else PrevEpisode(preset, dryRun);
                    }
                }
                return true;
            }

            // 双指：原地长按 350ms 临时 2×，或双指捏合全屏/退出
            if (n == 2 && ccEff == 2)
            {
                double x0 = contacts[0].X / Math.Max(1, maxX), y0 = contacts[0].Y / Math.Max(1, maxY);
                double x1 = contacts[1].X / Math.Max(1, maxX), y1 = contacts[1].Y / Math.Max(1, maxY);
                double cx = (x0 + x1) * 0.5;
                double cy = (y0 + y1) * 0.5;
                double sep = Math.Sqrt((x0 - x1) * (x0 - x1) + (y0 - y1) * (y0 - y1));

                if (!_twoTracking)
                {
                    _twoTracking = true;
                    _twoStartMs = now;
                    _twoLastMs = now;
                    _twoCx0 = cx;
                    _twoCy0 = cy;
                    _twoSep0 = sep;
                    _twoMaxDrift = 0;
                    _twoPinchFired = false;
                    return false;
                }

                _twoLastMs = now;
                double drift = Math.Max(Math.Abs(cx - _twoCx0), Math.Abs(cy - _twoCy0));
                if (drift > _twoMaxDrift) _twoMaxDrift = drift;

                if (_temp2xActive) return true;
                if (_twoPinchFired) return true;

                // 双指捏合：间距相对变化显著且质心稳定
                if (_twoSep0 >= 0.04 && _twoMaxDrift < 0.05)
                {
                    double rel = (sep - _twoSep0) / _twoSep0;
                    if (Math.Abs(rel) >= TwoPinchMinRelDelta)
                    {
                        _twoPinchFired = true;
                        if (rel > 0)
                        {
                            EmitAction("video.pinch.out", "fullscreen");
                            ToggleFullscreen(preset, dryRun);
                        }
                        else
                        {
                            EmitAction("video.pinch.in", "exit-fullscreen");
                            if (!dryRun) KeySender.SendChord("Esc");
                            Post("退出全屏", "Esc", -1);
                        }
                        return true;
                    }
                }

                // 双指原地长按 >= 350ms：触发临时 2×
                if (now - _twoStartMs >= Temp2xHoldMs
                    && _twoMaxDrift < Temp2xMaxDrift
                    && (_twoSep0 < 0.01 || Math.Abs(sep - _twoSep0) / _twoSep0 < 0.22))
                {
                    BeginTempSpeed2x(preset, dryRun);
                    return true;
                }
            }

            return false;
        }

        /// <summary>界面定时器驱动：无报文超时时安全释放临时 2× 按键，防止卡键。</summary>
        public static void Tick(long now, bool dryRun = false)
        {
            if (_temp2xActive && now - _twoLastMs > 300)
            {
                EndTempSpeed2x(dryRun);
                _twoTracking = false;
            }
        }

        private static void ResetMultiState()
        {
            _twoTracking = false;
            _twoPinchFired = false;
            _threeTracking = false;
            _threeSwipeFired = false;
        }

        // ===================== 混合控制后端动作 =====================

        public static void StepSpeed(int dir, string preset = "auto", bool dryRun = false)
        {
            if (dir == 0) return;
            var kind = DetectPlayer(preset);
            var site = DetectWebSite(kind);
            if (kind == VideoPlayerKind.Browser && site == VideoWebSite.Bilibili)
            {
                EmitAction("video.speed.unsupported", "Bilibili");
                Post("B站网页版无倍速键", "请用双指原地长按触发临时 2×，或切换 Global Speed 策略", -1);
                return;
            }
            if (kind == VideoPlayerKind.Browser && site == VideoWebSite.TencentVideo)
            {
                EmitAction("video.speed.unsupported", "TencentVideo");
                Post("腾讯视频网页版无倍速键", "可切换「浏览器 + Global Speed」策略", -1);
                return;
            }

            int next = _speedIndex + (dir > 0 ? 1 : -1);
            if (next < 0) next = 0;
            if (next >= SpeedLevels.Length) next = SpeedLevels.Length - 1;
            if (next == _speedIndex)
            {
                Post("倍速 " + SpeedLevels[_speedIndex].ToString("0.##") + "×", dir > 0 ? "已到最高倍速" : "已到最低倍速", -1);
                return;
            }
            _speedIndex = next;
            double rate = SpeedLevels[_speedIndex];
            if (kind == VideoPlayerKind.SystemPlayer)
            {
                EmitAction("video.speed", rate.ToString("0.##") + "x:SMTC");
                int pctSmtc = (int)Math.Round(_speedIndex * 100.0 / (SpeedLevels.Length - 1));
                if (!dryRun) ApplySystemPlayerRateAsync(rate, dir > 0 ? "Ctrl+Shift+G" : "Ctrl+Shift+S", pctSmtc);
                return;
            }

            string chord = SpeedKeyFor(kind, dir > 0);

            EmitAction("video.speed", rate.ToString("0.##") + "x:" + chord);
            if (!dryRun && !string.IsNullOrEmpty(chord)) KeySender.SendChordBypassIme(chord);
            int pct = (int)Math.Round(_speedIndex * 100.0 / (SpeedLevels.Length - 1));
            Post("倍速 " + rate.ToString("0.##") + "×", PlayerLabel(kind, site), pct);
        }

        public static void ResetSpeed(string preset = "auto", bool dryRun = false)
        {
            int diff = 1 - _speedIndex;
            _speedIndex = 1;
            var kind = DetectPlayer(preset);
            var site = DetectWebSite(kind);

            if (kind == VideoPlayerKind.Browser && (site == VideoWebSite.Bilibili || site == VideoWebSite.TencentVideo))
            {
                EmitAction("video.speed.unsupported", site.ToString());
                Post(PlayerLabel(kind, site), "网页版原生未提供键盘重置倍速", -1);
                return;
            }

            if (kind == VideoPlayerKind.GlobalSpeed)
            {
                EmitAction("video.speed.reset", "GlobalSpeed:S");
                if (!dryRun) KeySender.SendChordBypassIme("S");
                Post("倍速 1.0×", "Global Speed · S", 25);
                return;
            }

            if (kind == VideoPlayerKind.SystemPlayer)
            {
                EmitAction("video.speed.reset", "SystemPlayer:SMTC");
                if (!dryRun) ApplySystemPlayerRateAsync(1.0, "Ctrl+Shift+N", 25);
                return;
            }

            EmitAction("video.speed.reset", kind.ToString());
            if (!dryRun)
            {
                if (kind == VideoPlayerKind.PotPlayer) KeySender.SendChordBypassIme("Z");
                else if (kind == VideoPlayerKind.Mpv) KeySender.SendChord("Backspace");
                else if (kind == VideoPlayerKind.Vlc) KeySender.SendChordBypassIme("=");
                else if (diff != 0)
                {
                    string chord = SpeedKeyFor(kind, diff > 0);
                    int steps = Math.Abs(diff);
                    for (int i = 0; i < steps; i++) KeySender.SendChordBypassIme(chord);
                }
            }
            Post("倍速 1.0×", "已重置", 25);
        }

        private static string SpeedKeyFor(VideoPlayerKind kind, bool faster)
        {
            switch (kind)
            {
                case VideoPlayerKind.GlobalSpeed: return faster ? "D" : "A";
                case VideoPlayerKind.PotPlayer: return faster ? "C" : "X";
                case VideoPlayerKind.Vlc:
                case VideoPlayerKind.Mpv: return faster ? "]" : "[";
                default: return faster ? "Shift+." : "Shift+,";
            }
        }

        private static VideoWebSite _temp2xSite;

        public static void BeginTempSpeed2x(string preset = "auto", bool dryRun = false)
        {
            if (_temp2xActive) return;
            var kind = DetectPlayer(preset);
            var site = DetectWebSite(kind);
            if (kind == VideoPlayerKind.Browser && site == VideoWebSite.TencentVideo)
            {
                EmitAction("video.temp2x.unsupported", "TencentVideo");
                Post("腾讯视频网页版不支持长按倍速", "可切换「浏览器 + Global Speed」策略", -1);
                return;
            }

            _temp2xActive = true;
            _temp2xKind = kind;
            _temp2xSite = site;

            EmitAction("video.temp2x.begin", _temp2xKind.ToString());
            if (!dryRun)
            {
                if (_temp2xKind == VideoPlayerKind.SystemPlayer)
                {
                    ApplySystemPlayerRateAsync(2.0, "Ctrl+Shift+G", 100, true);
                    return;
                }
                if (_temp2xKind == VideoPlayerKind.GlobalSpeed)
                {
                    // Global Speed 默认 D 为 +0.1x，连发 10 次从 1.0x 升至 2.0x，松手发 S 恢复 1.0x
                    Task.Run(() =>
                    {
                        for (int i = 0; i < 10; i++) { KeySender.SendChordBypassIme("D"); Thread.Sleep(12); }
                    });
                    Post("临时 2.0×", "Global Speed · 松手恢复", 100);
                    return;
                }
                if (_temp2xSite == VideoWebSite.YouTube)
                {
                    KeySender.SendChordBypassIme("Shift+.");
                    KeySender.SendChordBypassIme("Shift+.");
                }
                else if (_temp2xKind == VideoPlayerKind.Browser || _temp2xKind == VideoPlayerKind.Generic)
                {
                    KeySender.SendKeyDown("Right");
                }
                else
                {
                    string k = SpeedKeyFor(_temp2xKind, true);
                    KeySender.SendChordBypassIme(k);
                    KeySender.SendChordBypassIme(k);
                }
            }
            Post("临时 2.0×", "松手恢复原速", 100);
        }

        public static void EndTempSpeed2x(bool dryRun = false)
        {
            if (!_temp2xActive) return;
            _temp2xActive = false;
            var kind = _temp2xKind;
            var site = _temp2xSite;

            EmitAction("video.temp2x.end", kind.ToString());
            if (!dryRun)
            {
                if (kind == VideoPlayerKind.SystemPlayer)
                {
                    ApplySystemPlayerRateAsync(SpeedLevels[_speedIndex], "Ctrl+Shift+N", -1, false);
                    return;
                }
                if (kind == VideoPlayerKind.GlobalSpeed)
                {
                    KeySender.SendChordBypassIme("S");
                    Post("恢复原速", "Global Speed · S", -1);
                    return;
                }
                if (site == VideoWebSite.YouTube)
                {
                    KeySender.SendChordBypassIme("Shift+,");
                    KeySender.SendChordBypassIme("Shift+,");
                }
                else if (kind == VideoPlayerKind.Browser || kind == VideoPlayerKind.Generic)
                {
                    KeySender.SendKeyUp("Right");
                }
                else
                {
                    string k = SpeedKeyFor(kind, false);
                    KeySender.SendChordBypassIme(k);
                    KeySender.SendChordBypassIme(k);
                }
            }
            Post("恢复原速", SpeedLevels[_speedIndex].ToString("0.##") + "×", -1);
        }

        private static void ApplySystemPlayerRateAsync(double rate, string legacyWmpChord, int percent, bool isTempBegin = false)
        {
            bool isLegacyWmp = GetForegroundProcessName().Equals("wmplayer", StringComparison.OrdinalIgnoreCase);
            Task.Run(() =>
            {
                bool ok = false;
                var s = SessionBlocking();
                if (s != null)
                {
                    try
                    {
                        var op = s.TryChangePlaybackRateAsync(rate).AsTask();
                        ok = op.Wait(900) && op.Result;
                    }
                    catch { }
                }

                if (ok)
                {
                    if (isTempBegin) Post("临时 2.0×", "系统播放器 · SMTC", 100);
                    else if (percent >= 0) Post("倍速 " + rate.ToString("0.##") + "×", "系统播放器 · SMTC", percent);
                    else Post("恢复原速", rate.ToString("0.##") + "×", -1);
                    return;
                }

                if (isLegacyWmp && !string.IsNullOrEmpty(legacyWmpChord))
                {
                    KeySender.SendChord(legacyWmpChord);
                    Post(isTempBegin ? "临时加速" : "倍速 " + rate.ToString("0.##") + "×", "WMP · " + legacyWmpChord, percent);
                    return;
                }

                if (isTempBegin) _temp2xActive = false;
                Post("系统播放器未开放倍速接口", "Win11 媒体播放器不支持外部调速，建议使用 PotPlayer / VLC / mpv", -1);
            });
        }

        public static void ToggleFullscreen(string preset = "auto", bool dryRun = false)
        {
            var kind = DetectPlayer(preset);
            var site = DetectWebSite(kind);
            string chord = kind == VideoPlayerKind.PotPlayer ? "Enter"
                         : kind == VideoPlayerKind.SystemPlayer ? "F11"
                         : "F";
            EmitAction("video.fullscreen", chord);
            if (!dryRun)
            {
                if (chord == "F") KeySender.SendChordBypassIme(chord);
                else KeySender.SendChord(chord);
            }
            if (site == VideoWebSite.TencentVideo)
                Post("全屏切换", "腾讯视频 · F（需先点击视频区聚焦）", -1);
            else
                Post("全屏切换", PlayerLabel(kind, site) + " · " + chord, -1);
        }

        /// <summary>当前前台窗口是否处于全屏（最大化不算），供视频模式退出时判断是否需要退出播放器全屏。</summary>
        public static bool IsForegroundFullscreen()
        {
            if (ForegroundFullscreenResolver != null)
            {
                try { return ForegroundFullscreenResolver(); }
                catch { return false; }
            }
            try { return ForegroundApp.GetForegroundWindowState().IsFullscreen; }
            catch { return false; }
        }

        /// <summary>
        /// 退出视频模式时同步退出播放器/浏览器全屏：
        /// 浏览器与通用播放器优先发送 Esc（HTML5 全屏/多数播放器通用），PotPlayer 用 Enter、系统播放器用 F11、VLC/mpv 用 F。
        /// 返回 true 表示前台窗口确实处于全屏并已提交退出全屏按键。
        /// </summary>
        public static bool ExitFullscreenIfNeeded(string preset = "auto", bool dryRun = false)
        {
            if (!IsForegroundFullscreen()) return false;
            var kind = DetectPlayer(preset);
            var site = DetectWebSite(kind);
            string chord;
            if (kind == VideoPlayerKind.Browser || kind == VideoPlayerKind.GlobalSpeed || kind == VideoPlayerKind.Generic
                || kind == VideoPlayerKind.TvBoxDesktop || kind == VideoPlayerKind.QqPlayer
                || kind == VideoPlayerKind.Storm || kind == VideoPlayerKind.Xmp)
                chord = "Esc";
            else if (kind == VideoPlayerKind.PotPlayer || kind == VideoPlayerKind.KmPlayer)
                chord = "Enter";
            else if (kind == VideoPlayerKind.Mpc)
                chord = "Alt+Enter";
            else if (kind == VideoPlayerKind.SystemPlayer)
                chord = "F11";
            else
                chord = "F";

            EmitAction("video.exitfullscreen", chord);
            if (!dryRun)
            {
                if (chord == "F") KeySender.SendChordBypassIme(chord);
                else KeySender.SendChord(chord);
            }
            Post("退出全屏", PlayerLabel(kind, site) + " · " + chord, -1);
            return true;
        }

        public static void ToggleNightBrightness(int nightPercent, bool dryRun = false)
        {
            nightPercent = Math.Max(5, Math.Min(80, nightPercent));
            EmitAction("video.nightbrightness", _nightActive ? "restore" : "night:" + nightPercent);
            if (dryRun) { _nightActive = !_nightActive; return; }

            Task.Run(() =>
            {
                int cur;
                string backend;
                if (!_nightActive)
                {
                    if (Brightness.TryGet(out cur, out backend) && cur > nightPercent + 5)
                        _savedDayBrightness = cur;
                    if (Brightness.TrySet(nightPercent, out backend))
                    {
                        _nightActive = true;
                        Post("夜间亮度", nightPercent + "%", nightPercent);
                    }
                    else Post("夜间亮度", "当前显示器不支持调光", -1);
                }
                else
                {
                    int target = Math.Max(nightPercent + 10, Math.Min(100, _savedDayBrightness));
                    if (Brightness.TrySet(target, out backend))
                    {
                        _nightActive = false;
                        Post("恢复亮度", target + "%", target);
                    }
                    else Post("恢复亮度", "当前显示器不支持调光", -1);
                }
            });
        }

        public static void ToggleMute(bool dryRun = false)
        {
            EmitAction("video.mute", "toggle");
            if (dryRun) return;

            bool muted;
            if (Audio.TryGetMute(out muted) && Audio.TrySetMute(!muted))
            {
                bool nowMuted = !muted;
                float vol;
                int pct = Audio.TryGetVolume(out vol) ? (int)Math.Round(vol * 100) : -1;
                Post(nowMuted ? "已静音" : "已取消静音", pct >= 0 ? "音量 " + pct + "%" : "", nowMuted ? 0 : pct);
            }
            else
            {
                KeySender.SendChord("VolumeMute");
                Post("静音切换", "系统静音键", -1);
            }
        }

        // ===================== 上一集 / 下一集（按播放器分层适配） =====================

        /// <summary>
        /// 各播放器/网站的原生切集快捷键（纯函数，便于自检）。
        /// 只对确认过默认键位的播放器返回按键，未确认的一律走无障碍按钮 / 媒体会话 / 媒体键，
        /// 避免把 PgUp/PgDn 之类按键发到不该收它的程序里造成误操作。
        /// </summary>
        internal static bool TryEpisodeHotkey(VideoPlayerKind kind, VideoWebSite site, bool next,
            out string chord, out bool bypassIme, out string label)
        {
            chord = null; bypassIme = false; label = null;

            if (site == VideoWebSite.Bilibili)
            {
                chord = next ? "]" : "[";
                bypassIme = true;
                label = "B站 · " + chord;
                return true;
            }
            if (site == VideoWebSite.YouTube)
            {
                chord = next ? "Shift+N" : "Shift+P";
                bypassIme = true;
                label = "YouTube · " + chord;
                return true;
            }
            if (site == VideoWebSite.iQiyi)
            {
                chord = next ? "Shift+N" : "Shift+P";
                bypassIme = true;
                label = "爱奇艺 · " + chord;
                return true;
            }
            if (site == VideoWebSite.TencentVideo)
                return false; // 腾讯视频网页版无原生切集键，改走页面按钮 / 媒体会话

            switch (kind)
            {
                case VideoPlayerKind.PotPlayer:
                    chord = next ? "PgDn" : "PgUp";
                    label = "PotPlayer · " + chord;
                    return true;
                case VideoPlayerKind.Vlc:
                    chord = next ? "N" : "P";
                    bypassIme = true;
                    label = "VLC · " + chord;
                    return true;
                case VideoPlayerKind.Mpv:
                    chord = next ? "Shift+." : "Shift+,";
                    bypassIme = true;
                    label = "mpv · " + chord;
                    return true;
                case VideoPlayerKind.Mpc:
                    chord = next ? "PgDn" : "PgUp";
                    label = "MPC · " + chord;
                    return true;
                case VideoPlayerKind.KmPlayer:
                    chord = next ? "PgDn" : "PgUp";
                    label = "KMPlayer · " + chord;
                    return true;
                case VideoPlayerKind.QqPlayer:
                    chord = next ? "PgDn" : "PgUp";
                    label = "QQ影音 · " + chord;
                    return true;
                case VideoPlayerKind.Storm:
                    chord = next ? "PgDn" : "PgUp";
                    label = "暴风影音 · " + chord;
                    return true;
                case VideoPlayerKind.Xmp:
                    chord = next ? "PgDn" : "PgUp";
                    label = "迅雷影音 · " + chord;
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>Windows Media Player 旧版（wmplayer）：Ctrl+B 上一项 / Ctrl+F 下一项。</summary>
        private static bool IsLegacyWmp()
        {
            return string.Equals(ForegroundApp.NormalizeProc(GetForegroundProcessName()), "wmplayer", StringComparison.OrdinalIgnoreCase);
        }

        private static IntPtr GetForegroundRootHwnd()
        {
            try
            {
                IntPtr h = Native.GetForegroundWindow();
                if (h == IntPtr.Zero) return IntPtr.Zero;
                IntPtr root = Native.GetAncestor(h, 2); // GA_ROOT
                return root != IntPtr.Zero ? root : h;
            }
            catch { return IntPtr.Zero; }
        }

        public static void PrevEpisode(string preset = "auto", bool dryRun = false)
        {
            SwitchEpisode(false, preset, dryRun);
        }

        public static void NextEpisode(string preset = "auto", bool dryRun = false)
        {
            SwitchEpisode(true, preset, dryRun);
        }

        private static void SwitchEpisode(bool next, string preset, bool dryRun)
        {
            var kind = DetectPlayer(preset);
            var site = DetectWebSite(kind);
            string verb = next ? "video.next" : "video.prev";
            string title = next ? "下一集" : "上一集";
            string mediaKey = next ? "MediaNext" : "MediaPrev";

            // 0) 旧版 Windows Media Player：独立键位（仍归 SystemPlayer 以便其它功能保持原样）
            if (kind == VideoPlayerKind.SystemPlayer && IsLegacyWmp())
            {
                string wmpKey = next ? "Ctrl+F" : "Ctrl+B";
                EmitAction(verb, "Wmp:" + wmpKey);
                if (!dryRun) KeySender.SendChordBypassIme(wmpKey);
                Post(title, "WMP · " + wmpKey, -1);
                return;
            }

            // 1) 播放器/网站自带快捷键
            string chord, label;
            bool bypassIme;
            if (TryEpisodeHotkey(kind, site, next, out chord, out bypassIme, out label))
            {
                string detail = (site != VideoWebSite.Unknown ? site.ToString() : kind.ToString()) + ":" + chord;
                EmitAction(verb, detail);
                if (!dryRun)
                {
                    if (bypassIme) KeySender.SendChordBypassIme(chord);
                    else KeySender.SendChord(chord);
                }
                Post(title, label, -1);
                return;
            }

            // 2) 系统播放器：媒体会话优先，失败回落媒体键
            if (kind == VideoPlayerKind.SystemPlayer)
            {
                EmitAction(verb, "SystemPlayer:SMTC");
                if (dryRun) return;
                Task.Run(() =>
                {
                    if (TrySmtcSkip(next))
                    {
                        Post(title, "媒体会话已切换", -1);
                        return;
                    }
                    KeySender.SendChord(mediaKey);
                    EmitAction(verb, mediaKey);
                    Post(title, PlayerLabel(kind, site) + " · " + mediaKey, -1);
                });
                return;
            }

            // 3) 无快捷键的播放器（TVBox Desktop）/ 未知网页 / 通用应用：
            //    无障碍按钮 →（TVBox 的 N/P 键）→ 媒体会话 → 媒体键
            if (dryRun)
            {
                string btn = EpisodeUi.PrimaryName(next);
                EmitAction(verb, (kind == VideoPlayerKind.TvBoxDesktop ? "TvBoxDesktop:UIA:" : "UI:") + btn);
                return;
            }
            RunUiEpisode(next, kind, site, title, verb, mediaKey);
        }

        private static void RunUiEpisode(bool next, VideoPlayerKind kind, VideoWebSite site,
            string title, string verb, string mediaKey)
        {
            if (System.Threading.Interlocked.CompareExchange(ref _uiEpisodeBusy, 1, 0) != 0) return;
            Task.Run(() =>
            {
                try
                {
                    bool ok = false;
                    try
                    {
                        IntPtr hwnd = GetForegroundRootHwnd();
                        ok = EpisodeUi.TryInvoke(hwnd, next);
                    }
                    catch { ok = false; }

                    if (ok)
                    {
                        string btn = EpisodeUi.PrimaryName(next);
                        EmitAction(verb, (kind == VideoPlayerKind.TvBoxDesktop ? "TvBoxDesktop" : "UI") + ":" + btn);
                        string label = kind == VideoPlayerKind.TvBoxDesktop
                            ? "TVBox Desktop · 播放列表按钮"
                            : (kind == VideoPlayerKind.Browser || kind == VideoPlayerKind.GlobalSpeed
                                ? PlayerLabel(kind, site) + " · 播放器按钮"
                                : "播放器按钮");
                        Post(title, label, -1);
                        return;
                    }

                    if (kind == VideoPlayerKind.TvBoxDesktop)
                    {
                        // 另一支 TVBox Desktop（非 Tauri 2 / 旧版）支持 N 下一集、P 上一集
                        string key = next ? "N" : "P";
                        KeySender.SendChordBypassIme(key);
                        EmitAction(verb, "TvBoxDesktop:" + key);
                        Post(title, "TVBox Desktop · " + key, -1);
                        return;
                    }

                    if (TrySmtcSkip(next))
                    {
                        EmitAction(verb, "SMTC");
                        Post(title, "媒体会话已切换", -1);
                        return;
                    }

                    KeySender.SendChord(mediaKey);
                    EmitAction(verb, mediaKey);
                    Post(title, PlayerLabel(kind, site) + " · " + mediaKey, -1);
                }
                catch { }
                finally { System.Threading.Interlocked.Exchange(ref _uiEpisodeBusy, 0); }
            });
        }

        private static bool TrySmtcSkip(bool next)
        {
            try
            {
                var s = SessionBlocking();
                if (s == null || !IsSessionMatchingForeground(s)) return false;
                var op = (next ? s.TrySkipNextAsync() : s.TrySkipPreviousAsync()).AsTask();
                return op.Wait(1200) && op.Result;
            }
            catch { return false; }
        }

        private static int _uiEpisodeBusy;

        private static string PlayerLabel(VideoPlayerKind kind, VideoWebSite site = VideoWebSite.Unknown)
        {
            if (kind == VideoPlayerKind.Browser)
            {
                if (site == VideoWebSite.Bilibili) return "B站";
                if (site == VideoWebSite.TencentVideo) return "腾讯视频";
                if (site == VideoWebSite.YouTube) return "YouTube";
                if (site == VideoWebSite.iQiyi) return "爱奇艺";
                return "浏览器";
            }
            switch (kind)
            {
                case VideoPlayerKind.GlobalSpeed: return "Global Speed";
                case VideoPlayerKind.PotPlayer: return "PotPlayer";
                case VideoPlayerKind.Vlc: return "VLC";
                case VideoPlayerKind.Mpv: return "mpv";
                case VideoPlayerKind.SystemPlayer: return "系统播放器";
                case VideoPlayerKind.Mpc: return "MPC";
                case VideoPlayerKind.KmPlayer: return "KMPlayer";
                case VideoPlayerKind.QqPlayer: return "QQ影音";
                case VideoPlayerKind.Storm: return "暴风影音";
                case VideoPlayerKind.Xmp: return "迅雷影音";
                case VideoPlayerKind.TvBoxDesktop: return "TVBox Desktop";
                default: return "通用";
            }
        }

        private static void EmitAction(string actionId, string detail)
        {
            try { var h = ActionExecuted; if (h != null) h(actionId, detail); } catch { }
        }

        // ===================== SMTC 媒体会话核心（兼容旧接口） =====================

        /// <summary>底部边缘按下的那一刻调用：抓住当前播放位置，后面按相对秒数算目标。</summary>
        public static bool BeginScrub()
        {
            return BeginScrubInternal(true);
        }

        private static bool BeginScrubInternal(bool notifyFailure)
        {
            if (!_on) return false;

            var s = SessionFast();
            if (s == null || !IsSessionMatchingForeground(s))
            {
                if (notifyFailure) Post("视频模式", "没有检测到前台播放器的媒体会话", -1);
                return false;
            }

            try
            {
                var t = s.GetTimelineProperties();
                if (t == null) { if (notifyFailure) Post("视频模式", "读不到播放进度", -1); return false; }

                TimeSpan start = t.StartTime, end = t.EndTime;
                if (end <= start)
                {
                    if (notifyFailure) Post("视频模式", "直播或未知时长，无法拖动进度", -1);
                    return false;
                }

                TimeSpan pos;
                bool playing = false;
                double rate = 1.0;
                try
                {
                    var info = s.GetPlaybackInfo();
                    playing = info != null && info.PlaybackStatus.ToString() == "Playing";
                    if (info != null && info.PlaybackRate.HasValue && info.PlaybackRate.Value > 0)
                        rate = info.PlaybackRate.Value;
                }
                catch { }

                bool trusted;
                TimeSpan rawPos = t.Position;
                pos = EstimatePosition(rawPos, start, end, playing, t.LastUpdatedTime,
                    DateTimeOffset.UtcNow, rate, out trusted);

                if (!trusted)
                {
                    // 播放中却只能拿到“停在开头”的位置（播放器没上报时间轴，或时间轴长时间没更新）：
                    // 若拿它当基准 seek，第一下就会把视频拉回片头，改为方向键相对步进（从当前进度加减）。
                    Log.Write("视频模式：播放器未上报可信进度（pos=" + Format(rawPos) + " 距上次更新="
                        + (t.LastUpdatedTime == default(DateTimeOffset) ? "无"
                            : (DateTimeOffset.UtcNow - t.LastUpdatedTime).TotalSeconds.ToString("0.0") + "s")
                        + "），本次改用方向键相对调整");
                    lock (Gate)
                    {
                        _scrubActive = false;
                        _scrubSession = null;
                    }
                    return false;
                }

                Log.Write("视频模式：进度基准=" + Format(pos) + "（原始=" + Format(rawPos) + " 距上次更新="
                    + (t.LastUpdatedTime == default(DateTimeOffset) ? "无"
                        : (DateTimeOffset.UtcNow - t.LastUpdatedTime).TotalSeconds.ToString("0.0") + "s")
                    + " 播放=" + (playing ? "是" : "否") + " 倍率=" + rate.ToString("0.##") + "）");

                TimeSpan min = t.MinSeekTime > start ? t.MinSeekTime : start;
                TimeSpan max = t.MaxSeekTime >= min ? t.MaxSeekTime : end;
                if (max <= min) { min = start; max = end; }

                lock (Gate)
                {
                    _scrubSession = s;
                    _scrubActive = true;
                    _seekUnsupported = false;
                    _startPos = start;
                    _basePos = pos;
                    _minPos = min;
                    _maxPos = max;
                    _duration = end - start;
                }
                return true;
            }
            catch (Exception ex)
            {
                Log.Write("视频模式：读取进度失败 " + ex.Message);
                if (notifyFailure) Post("视频模式", "读不到播放进度", -1);
                return false;
            }
        }

        /// <summary>
        /// 估算“此刻”的真实播放位置。SMTC 的 Position 只是 LastUpdatedTime 那一刻的快照
        /// （Windows 媒体浮层同样按 位置 + 经过时间 × 倍速 外推；浏览器的时间轴可能十几秒到几十秒才更新一次），
        /// 所以不能只看 Position，也不能把外推限制在几秒内——否则第一下拖动会从旧位置甚至片头开始算。
        /// trustworthy=false 表示播放中却停在起点、且时间轴没有可用的更新时间（播放器没上报），应改用方向键相对调整。
        /// </summary>
        internal static TimeSpan EstimatePosition(TimeSpan position, TimeSpan start, TimeSpan end,
            bool playing, DateTimeOffset lastUpdated, DateTimeOffset now, double rate, out bool trustworthy)
        {
            if (end <= start)
            {
                trustworthy = false;
                return position < start ? start : (position > end ? end : position);
            }

            TimeSpan dur = end - start;
            TimeSpan pos = position;
            if (pos < start) pos = start;
            if (pos > end) pos = end;
            if (double.IsNaN(rate) || double.IsInfinity(rate) || rate <= 0) rate = 1.0;

            bool extrapolated = false;
            if (playing && lastUpdated != default(DateTimeOffset))
            {
                double age = (now - lastUpdated).TotalSeconds;
                // 上限取视频时长 + 5 秒：超过这个跨度说明时间轴太旧（暂停/切换后未刷新），外推会直接冲到片尾
                if (age > 0 && age <= dur.TotalSeconds + 5.0)
                {
                    double maxAdv = dur.TotalSeconds - (pos - start).TotalSeconds;
                    double adv = age * rate;
                    if (adv > maxAdv) adv = maxAdv;
                    if (adv > 0) pos = pos + TimeSpan.FromSeconds(adv);
                    extrapolated = true;
                }
            }

            if (pos < start) pos = start;
            if (pos > end) pos = end;

            // 播放中却仍在起点，又没能靠更新时间外推出来 → 位置基本不可信（不要拿它当 seek 基准）
            trustworthy = !(playing && dur.TotalSeconds > 5.0 && pos <= start && !extrapolated);
            return pos;
        }

        /// <summary>相对底部边缘起点的秒数（右正左负）。从起点位置重算，不会越跳越偏。</summary>
        public static void Scrub(int seconds)
        {
            TimeSpan target, duration, start;
            lock (Gate)
            {
                if (!_scrubActive || _seekUnsupported) return;
                target = _basePos + TimeSpan.FromSeconds(seconds);
                if (target < _minPos) target = _minPos;
                if (target > _maxPos) target = _maxPos;
                duration = _duration;
                start = _startPos;
            }

            TimeSpan rel = target - start;
            int percent = duration.TotalSeconds > 0
                ? (int)Math.Round(rel.TotalSeconds / duration.TotalSeconds * 100)
                : -1;
            if (percent < 0) percent = 0;
            if (percent > 100) percent = 100;

            Post((seconds > 0 ? "快进 " : "快退 ") + Math.Abs(seconds) + " 秒",
                 Format(rel) + " / " + Format(duration), percent);

            RequestSeek(target);
        }

        public static void EndScrub()
        {
            lock (Gate)
            {
                _scrubActive = false;
                _scrubSession = null;
            }
        }

        /// <summary>双击底部边缘：本地桌面播放器直接发 Space；浏览器/系统播放器优先匹配前台 SMTC，失败回退 Space/媒体键。</summary>
        public static void TogglePlayPause(string preset = "auto")
        {
            var kind = DetectPlayer(preset);
            if (IsLocalDesktopPlayer(kind))
            {
                KeySender.SendChord("Space");
                Post("播放 / 暂停", PlayerLabel(kind) + " · Space", -1);
                return;
            }

            Task.Run(() =>
            {
                var s = SessionBlocking();
                if (s == null || !IsSessionMatchingForeground(s))
                {
                    if (kind == VideoPlayerKind.Browser || kind == VideoPlayerKind.GlobalSpeed)
                    {
                        KeySender.SendChord("Space");
                        Post("播放 / 暂停", PlayerLabel(kind) + " · Space", -1);
                    }
                    else
                    {
                        FallbackMediaKey("前台无匹配媒体会话");
                    }
                    return;
                }

                try
                {
                    var op = s.TryTogglePlayPauseAsync().AsTask();
                    bool ok = op.Wait(1500) && op.Result;
                    if (!ok) { FallbackMediaKey("播放器没有响应"); return; }

                    Thread.Sleep(120);
                    var info = s.GetPlaybackInfo();
                    string status = info != null ? info.PlaybackStatus.ToString() : "";
                    Post("播放 / 暂停",
                         status == "Playing" ? "正在播放" : status == "Paused" ? "已暂停" : "已切换",
                         -1);
                }
                catch (Exception ex)
                {
                    Log.Write("视频模式：切换播放暂停失败 " + ex.Message);
                    FallbackMediaKey("控制失败");
                }
            });
        }

        private static void FallbackMediaKey(string why)
        {
            try
            {
                Engine.Run(new ActionSpec { Kind = "keys", Value = "MediaPlayPause", Display = "播放 / 暂停" });
                Post("播放 / 暂停", "已发送媒体键（" + why + "）", -1);
            }
            catch { Post("播放 / 暂停", "控制失败", -1); }
        }

        private static GlobalSystemMediaTransportControlsSession SessionFast()
        {
            try
            {
                var mgr = _manager;
                return mgr == null ? null : mgr.GetCurrentSession();
            }
            catch
            {
                _manager = null;
                return null;
            }
        }

        private static GlobalSystemMediaTransportControlsSession SessionBlocking()
        {
            try
            {
                if (_manager == null)
                {
                    var op = GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask();
                    if (!op.Wait(2000)) return null;
                    _manager = op.Result;
                }
                return _manager == null ? null : _manager.GetCurrentSession();
            }
            catch
            {
                _manager = null;
                return null;
            }
        }

        private static void RequestSeek(TimeSpan target)
        {
            lock (SeekGate)
            {
                _pending = target;
                if (_seeking) return;
                _seeking = true;
            }
            Task.Run(SeekLoop);
        }

        /// <summary>单线程消费：只保留最新目标，快速连滑时不会把 SMTC 调用堆成一串。</summary>
        private static void SeekLoop()
        {
            while (true)
            {
                TimeSpan target;
                GlobalSystemMediaTransportControlsSession session;
                lock (SeekGate)
                {
                    session = _scrubSession;
                    if (!_pending.HasValue || session == null)
                    {
                        _seeking = false;
                        return;
                    }
                    target = _pending.Value;
                    _pending = null;
                }

                bool ok = false;
                try
                {
                    var op = session.TryChangePlaybackPositionAsync(target.Ticks).AsTask();
                    ok = op.Wait(1200) && op.Result;
                }
                catch (Exception ex)
                {
                    Log.Write("视频模式：跳转异常 " + ex.Message);
                }

                if (!ok)
                {
                    bool first;
                    lock (Gate)
                    {
                        first = !_seekUnsupported;
                        _seekUnsupported = true;
                    }
                    if (first)
                    {
                        Log.Write("视频模式：播放器不支持 SMTC 精确跳转，已自动切换方向键回退");
                        Post("视频模式", "已切换为方向键控制进度", -1);
                    }
                }
            }
        }

        private static void Post(string title, string detail, int percent)
        {
            var f = new VideoFeedback { Title = title, Detail = detail, Percent = percent < 0 ? -1 : percent };
            LastFeedback = f;
            try { var h = Feedback; if (h != null) h(f); } catch { }
        }

        private static string Format(TimeSpan t)
        {
            if (t < TimeSpan.Zero) t = TimeSpan.Zero;
            int total = (int)t.TotalSeconds;
            int h = total / 3600;
            int m = (total % 3600) / 60;
            int s = total % 60;
            return h > 0 ? h + ":" + m.ToString("00") + ":" + s.ToString("00") : m + ":" + s.ToString("00");
        }
    }
}
