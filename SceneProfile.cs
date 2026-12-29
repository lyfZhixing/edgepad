using System;
using System.Collections.Generic;

namespace EdgePad
{
    public static class SceneTriggerModes
    {
        public const string Manual = "manual";
        public const string Any = "any";
        public const string Maximized = "maximized";
        public const string Fullscreen = "fullscreen";
        public const string MaximizedOrFullscreen = "maximized_or_fullscreen";

        public static string Normalize(string mode)
        {
            if (string.IsNullOrWhiteSpace(mode)) return Maximized;
            switch (mode.Trim().ToLowerInvariant())
            {
                case Manual: return Manual;
                case Any: return Any;
                case Maximized: return Maximized;
                case Fullscreen: return Fullscreen;
                case MaximizedOrFullscreen: return MaximizedOrFullscreen;
                default: return Maximized;
            }
        }

        public static string DisplayName(string mode)
        {
            switch (Normalize(mode))
            {
                case Manual: return "仅手动切换";
                case Any: return "程序在前台即生效";
                case Maximized: return "仅窗口最大化时";
                case Fullscreen: return "仅窗口全屏时";
                case MaximizedOrFullscreen: return "最大化或全屏时";
                default: return "仅窗口最大化时";
            }
        }

        public static string ShortTag(string mode)
        {
            switch (Normalize(mode))
            {
                case Manual: return "手动";
                case Any: return "前台";
                case Maximized: return "最大化";
                case Fullscreen: return "全屏";
                case MaximizedOrFullscreen: return "最大化/全屏";
                default: return "最大化";
            }
        }
    }

    /// <summary>
    /// 触控板情景方案：支持多方案存储与按程序/最大化/全屏自动切换。
    /// Bindings 仅保存覆盖项，未覆盖的手势槽位自动继承「通用方案」。
    /// </summary>
    public sealed class SceneProfile
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "新方案";
        public bool Enabled { get; set; } = true;
        public string TriggerMode { get; set; } = SceneTriggerModes.Maximized;
        public List<string> Processes { get; set; } = new List<string>();
        public bool AutoVideoMode { get; set; }
        public Dictionary<string, ActionSpec> Bindings { get; set; } = new Dictionary<string, ActionSpec>(StringComparer.Ordinal);

        public void Normalize()
        {
            if (string.IsNullOrWhiteSpace(Id)) Id = "scene_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            if (string.IsNullOrWhiteSpace(Name)) Name = "未命名方案";
            TriggerMode = SceneTriggerModes.Normalize(TriggerMode);
            if (Processes == null) Processes = new List<string>();
            var dedup = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < Processes.Count; i++)
            {
                string p = ForegroundApp.NormalizeProc(Processes[i]);
                if (!string.IsNullOrEmpty(p) && seen.Add(p)) dedup.Add(p);
            }
            Processes = dedup;

            if (Bindings == null) Bindings = new Dictionary<string, ActionSpec>(StringComparer.Ordinal);
            var badKeys = new List<string>();
            foreach (var kv in Bindings)
            {
                if (string.IsNullOrEmpty(kv.Key) || kv.Value == null) badKeys.Add(kv.Key);
            }
            for (int i = 0; i < badKeys.Count; i++) Bindings.Remove(badKeys[i]);
        }

        public SceneProfile Clone()
        {
            var c = new SceneProfile
            {
                Id = Id ?? "",
                Name = Name ?? "未命名方案",
                Enabled = Enabled,
                TriggerMode = SceneTriggerModes.Normalize(TriggerMode),
                Processes = Processes != null ? new List<string>(Processes) : new List<string>(),
                AutoVideoMode = AutoVideoMode,
                Bindings = new Dictionary<string, ActionSpec>(StringComparer.Ordinal)
            };
            if (Bindings != null)
            {
                foreach (var kv in Bindings)
                    if (!string.IsNullOrEmpty(kv.Key) && kv.Value != null)
                        c.Bindings[kv.Key] = kv.Value.Clone();
            }
            return c;
        }

        public bool MatchesProcess(string normalizedProc)
        {
            if (Processes == null || Processes.Count == 0) return true;
            if (string.IsNullOrEmpty(normalizedProc)) return false;
            for (int i = 0; i < Processes.Count; i++)
            {
                if (string.Equals(ForegroundApp.NormalizeProc(Processes[i]), normalizedProc, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        public bool MatchesWindowState(bool isMaximized, bool isFullscreen)
        {
            switch (SceneTriggerModes.Normalize(TriggerMode))
            {
                case SceneTriggerModes.Any: return true;
                case SceneTriggerModes.Maximized: return isMaximized;
                case SceneTriggerModes.Fullscreen: return isFullscreen;
                case SceneTriggerModes.MaximizedOrFullscreen: return isMaximized || isFullscreen;
                default: return false;
            }
        }
    }

    /// <summary>
    /// 触控板方案调度器：根据手动锁定或前台窗口状态（程序名 + 最大化/全屏）决定当前生效方案，
    /// 并联动自动进入/退出视频模式（不干扰用户手动开启的视频模式）。
    /// </summary>
    public static class SceneManager
    {
        private static bool _videoAutoActivated;
        private static IntPtr _suppressedAutoVideoHwnd;
        private static string _suppressedAutoVideoSceneId;
        private static string _lastActiveId = "";

        public static bool VideoAutoActivated { get { return _videoAutoActivated; } }

        public static event Action<SceneProfile, string> ActiveChanged;

        /// <summary>用户手动关闭视频模式时调用，防止在同一全屏窗口下立刻又被自动拉起。</summary>
        public static void OnManualVideoModeChanged(bool on, IntPtr currentHwnd, string activeSceneId)
        {
            if (on)
            {
                _videoAutoActivated = false;
                _suppressedAutoVideoHwnd = IntPtr.Zero;
                _suppressedAutoVideoSceneId = null;
            }
            else
            {
                if (_videoAutoActivated)
                {
                    _videoAutoActivated = false;
                    _suppressedAutoVideoHwnd = currentHwnd;
                    _suppressedAutoVideoSceneId = activeSceneId;
                }
            }
        }

        public static void ResetRuntime()
        {
            _videoAutoActivated = false;
            _suppressedAutoVideoHwnd = IntPtr.Zero;
            _suppressedAutoVideoSceneId = null;
            _lastActiveId = "";
        }

        /// <summary>纯函数匹配：返回当前应生效的 SceneProfile，null 表示使用「通用方案」。</summary>
        public static SceneProfile Match(Settings s, string processName, bool isMaximized, bool isFullscreen)
        {
            if (s == null) return null;
            string mode = string.IsNullOrWhiteSpace(s.ActiveSceneMode) ? "auto" : s.ActiveSceneMode.Trim();

            if (string.Equals(mode, "global", StringComparison.OrdinalIgnoreCase))
                return null;

            if (!string.Equals(mode, "auto", StringComparison.OrdinalIgnoreCase))
            {
                var pinned = FindById(s, mode);
                if (pinned != null) return pinned;
                // 找不到已锁定的方案（可能被删除）时回退自动匹配
            }

            if (s.SceneProfiles == null || s.SceneProfiles.Count == 0) return null;
            string proc = ForegroundApp.NormalizeProc(processName);

            SceneProfile best = null;
            int bestScore = -1;

            for (int i = 0; i < s.SceneProfiles.Count; i++)
            {
                var p = s.SceneProfiles[i];
                if (p == null || !p.Enabled) continue;
                string tm = SceneTriggerModes.Normalize(p.TriggerMode);
                if (tm == SceneTriggerModes.Manual) continue;

                bool hasProcFilter = p.Processes != null && p.Processes.Count > 0;
                // 未指定程序且触发条件为“前台即生效”会吞掉通用方案，忽略
                if (!hasProcFilter && tm == SceneTriggerModes.Any) continue;

                if (!p.MatchesProcess(proc)) continue;
                if (!p.MatchesWindowState(isMaximized, isFullscreen)) continue;

                int score = (hasProcFilter ? 100 : 0);
                if (tm == SceneTriggerModes.Fullscreen) score += 30;
                else if (tm == SceneTriggerModes.MaximizedOrFullscreen) score += isFullscreen ? 25 : 20;
                else if (tm == SceneTriggerModes.Maximized) score += 20;
                else score += 10;

                if (score > bestScore)
                {
                    bestScore = score;
                    best = p;
                }
            }

            return best;
        }

        public static SceneProfile FindById(Settings s, string id)
        {
            if (s == null || s.SceneProfiles == null || string.IsNullOrEmpty(id)) return null;
            for (int i = 0; i < s.SceneProfiles.Count; i++)
            {
                var p = s.SceneProfiles[i];
                if (p != null && string.Equals(p.Id, id, StringComparison.Ordinal)) return p;
            }
            return null;
        }

        /// <summary>
        /// 按最新前台窗口状态刷新当前生效方案与自动视频模式。
        /// 返回 true 表示生效方案发生了切换。
        /// </summary>
        public static bool Evaluate(Settings s, ForegroundWindowState state, bool dryRun = false)
        {
            if (s == null) return false;
            string mode = string.IsNullOrWhiteSpace(s.ActiveSceneMode) ? "auto" : s.ActiveSceneMode.Trim();

            // 自动模式下切回 EdgePad 自身窗口（如去改设置）时保持上一次生效的方案，不闪烁
            if (string.Equals(mode, "auto", StringComparison.OrdinalIgnoreCase) && state.IsSelf)
                return false;

            var matched = Match(s, state.ProcessName, state.IsMaximized, state.IsFullscreen);
            string newId = matched != null ? (matched.Id ?? "") : "";
            bool changed = !string.Equals(_lastActiveId, newId, StringComparison.Ordinal)
                        || !ReferenceEquals(s.EffectiveScene, matched);

            s.EffectiveScene = matched;
            _lastActiveId = newId;

            // 清除已离开窗口的手动抑制记录
            if (_suppressedAutoVideoHwnd != IntPtr.Zero
                && (state.Hwnd != _suppressedAutoVideoHwnd || !string.Equals(newId, _suppressedAutoVideoSceneId, StringComparison.Ordinal)))
            {
                _suppressedAutoVideoHwnd = IntPtr.Zero;
                _suppressedAutoVideoSceneId = null;
            }

            // 联动视频模式：匹配带 AutoVideoMode 的方案自动开启；离开时仅退出由方案自动开启的视频模式
            bool wantAutoVideo = matched != null && matched.AutoVideoMode
                && !(state.Hwnd == _suppressedAutoVideoHwnd && string.Equals(newId, _suppressedAutoVideoSceneId, StringComparison.Ordinal));

            if (wantAutoVideo)
            {
                if (!VideoMode.On && !NumpadMode.On && !AbsoluteTouchMode.On)
                {
                    _videoAutoActivated = true;
                    VideoMode.Set(true);
                }
            }
            else if (_videoAutoActivated)
            {
                _videoAutoActivated = false;
                if (VideoMode.On)
                    VideoMode.Set(false);
            }

            if (changed)
            {
                string reason = string.Equals(mode, "auto", StringComparison.OrdinalIgnoreCase)
                    ? (matched != null ? ("自动匹配：" + (string.IsNullOrEmpty(state.ProcessName) ? "窗口状态" : state.ProcessName)) : "恢复通用方案")
                    : (matched != null ? "手动切换" : "锁定通用方案");
                var h = ActiveChanged;
                if (h != null) h(matched, reason);
            }
            return changed;
        }
    }
}
