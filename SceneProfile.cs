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
    /// 视频模式页“按程序自动开启”的单条规则：进程名（留空 = 任意程序默认规则） + 触发窗口状态。
    /// 触发状态只分两种：仅窗口全屏时（fullscreen）/ 窗口最大化或全屏时（maximized_or_fullscreen）。
    /// </summary>
    public sealed class VideoAutoRule
    {
        public string Process { get; set; } = "";
        public string Trigger { get; set; } = SceneTriggerModes.Fullscreen;

        public VideoAutoRule Clone()
        {
            return new VideoAutoRule { Process = Process ?? "", Trigger = NormalizeTrigger(Trigger) };
        }

        public void Normalize()
        {
            Process = ForegroundApp.NormalizeProc(Process);
            Trigger = NormalizeTrigger(Trigger);
        }

        public static string NormalizeTrigger(string trigger)
        {
            if (string.Equals(trigger, SceneTriggerModes.MaximizedOrFullscreen, StringComparison.OrdinalIgnoreCase)
                || string.Equals(trigger, SceneTriggerModes.Maximized, StringComparison.OrdinalIgnoreCase))
                return SceneTriggerModes.MaximizedOrFullscreen;
            return SceneTriggerModes.Fullscreen;
        }

        public static string TriggerDisplayName(string trigger)
        {
            return NormalizeTrigger(trigger) == SceneTriggerModes.MaximizedOrFullscreen
                ? "窗口最大化（或全屏）时"
                : "仅窗口全屏时";
        }

        public static bool IsLegacyCustom(string trigger, List<string> processes)
        {
            if (processes != null && processes.Count > 0) return true;
            return string.Equals(trigger, SceneTriggerModes.MaximizedOrFullscreen, StringComparison.OrdinalIgnoreCase)
                || string.Equals(trigger, SceneTriggerModes.Maximized, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>窗口状态是否满足该规则的触发条件。</summary>
        public bool MatchesState(ForegroundWindowState state)
        {
            return NormalizeTrigger(Trigger) == SceneTriggerModes.MaximizedOrFullscreen
                ? (state.IsMaximized || state.IsFullscreen)
                : state.IsFullscreen;
        }

        /// <summary>旧版「全局触发条件 + 进程列表」迁移为按程序规则：列表为空时生成一条任意程序规则。</summary>
        public static List<VideoAutoRule> FromLegacy(string trigger, List<string> processes)
        {
            string t = NormalizeTrigger(trigger);
            var list = new List<VideoAutoRule>();
            if (processes != null)
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < processes.Count; i++)
                {
                    string p = ForegroundApp.NormalizeProc(processes[i]);
                    if (p.Length == 0 || !seen.Add(p)) continue;
                    list.Add(new VideoAutoRule { Process = p, Trigger = t });
                }
            }
            if (list.Count == 0) list.Add(new VideoAutoRule { Process = "", Trigger = t });
            return list;
        }

        public static List<VideoAutoRule> NormalizeList(List<VideoAutoRule> src)
        {
            var dst = new List<VideoAutoRule>();
            if (src == null) return dst;
            for (int i = 0; i < src.Count && dst.Count < 32; i++)
            {
                if (src[i] == null) continue;
                var r = src[i].Clone();
                r.Normalize();
                dst.Add(r);
            }
            return dst;
        }

        public static List<VideoAutoRule> CopyList(List<VideoAutoRule> src)
        {
            var dst = new List<VideoAutoRule>();
            if (src == null) return dst;
            for (int i = 0; i < src.Count && dst.Count < 32; i++)
                if (src[i] != null) dst.Add(src[i].Clone());
            return dst;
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

        // 方案级覆盖：四边缘触发带宽度、防误触总开关 / 指针屏蔽与防误触区列表。
        // 为 null 时表示继承「通用方案」的全局设置；旧配置没有这些字段，读取后保持 null 即自动继承。
        public double? BandL { get; set; }
        public double? BandR { get; set; }
        public double? BandT { get; set; }
        public double? BandB { get; set; }
        public bool? PalmGuard { get; set; }
        public bool? PalmBlockPointer { get; set; }
        public List<PalmZoneRect> PalmZones { get; set; }

        /// <summary>本方案是否覆盖了边缘宽度或防误触配置。</summary>
        public bool HasEdgePalmOverride
        {
            get
            {
                return BandL.HasValue || BandR.HasValue || BandT.HasValue || BandB.HasValue
                    || PalmGuard.HasValue || PalmBlockPointer.HasValue || PalmZones != null;
            }
        }

        /// <summary>清除本方案的边缘宽度与防误触覆盖，恢复继承通用方案。</summary>
        public void ClearEdgePalmOverrides()
        {
            BandL = null; BandR = null; BandT = null; BandB = null;
            PalmGuard = null; PalmBlockPointer = null;
            PalmZones = null;
        }

        private static double? NormalizeBand(double? v)
        {
            if (!v.HasValue) return null;
            double d = v.Value;
            if (double.IsNaN(d) || double.IsInfinity(d)) return null;
            return Math.Min(0.45, Math.Max(0.02, d));
        }

        public void Normalize()
        {
            if (string.IsNullOrWhiteSpace(Id)) Id = "scene_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            if (string.IsNullOrWhiteSpace(Name)) Name = "未命名方案";
            TriggerMode = SceneTriggerModes.Normalize(TriggerMode);
            BandL = NormalizeBand(BandL);
            BandR = NormalizeBand(BandR);
            BandT = NormalizeBand(BandT);
            BandB = NormalizeBand(BandB);
            if (PalmZones != null)
            {
                for (int i = PalmZones.Count - 1; i >= 0; i--)
                {
                    if (PalmZones[i] == null) PalmZones.RemoveAt(i);
                    else PalmZones[i].Normalize();
                }
                while (PalmZones.Count > 8) PalmZones.RemoveAt(PalmZones.Count - 1);
            }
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
                BandL = BandL,
                BandR = BandR,
                BandT = BandT,
                BandB = BandB,
                PalmGuard = PalmGuard,
                PalmBlockPointer = PalmBlockPointer,
                PalmZones = null,
                Bindings = new Dictionary<string, ActionSpec>(StringComparer.Ordinal)
            };
            if (PalmZones != null)
            {
                c.PalmZones = new List<PalmZoneRect>();
                for (int i = 0; i < PalmZones.Count && c.PalmZones.Count < 8; i++)
                {
                    if (PalmZones[i] == null) continue;
                    var z = PalmZones[i].Clone();
                    z.Normalize();
                    c.PalmZones.Add(z);
                }
            }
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
        /// 判定前台窗口是否命中「视频模式页」按程序自动开启规则：
        /// 指定了该程序的规则时只看这些规则（任一满足即命中，不再套用任意程序默认规则）；
        /// 没有该程序的专属规则时，才使用进程名留空的任意程序默认规则。
        /// </summary>
        public static bool MatchAutoVideoRule(Settings s, ForegroundWindowState state)
        {
            if (s == null || !s.VideoAutoEnable || state.IsSelf) return false;
            return MatchVideoAutoRules(s.VideoAutoRules, state);
        }

        internal static bool MatchVideoAutoRules(List<VideoAutoRule> rules, ForegroundWindowState state)
        {
            if (rules == null || rules.Count == 0) return false;
            string proc = ForegroundApp.NormalizeProc(state.ProcessName);
            bool hasDefault = false, defaultOk = false, hasSpecific = false, specificOk = false;
            for (int i = 0; i < rules.Count; i++)
            {
                var r = rules[i];
                if (r == null) continue;
                string rp = ForegroundApp.NormalizeProc(r.Process);
                if (rp.Length == 0)
                {
                    hasDefault = true;
                    if (!defaultOk && r.MatchesState(state)) defaultOk = true;
                }
                else if (proc.Length > 0 && string.Equals(rp, proc, StringComparison.OrdinalIgnoreCase))
                {
                    hasSpecific = true;
                    if (!specificOk && r.MatchesState(state)) specificOk = true;
                }
            }
            return hasSpecific ? specificOk : (hasDefault && defaultOk);
        }

        /// <summary>
        /// 按最新前台窗口状态刷新当前生效方案与自动视频模式。
        /// force=true 用于用户主动切换/取消锁定，即使当前窗口是 EdgePad 自身也立即生效。
        /// 返回 true 表示生效方案发生了切换。
        /// </summary>
        public static bool Evaluate(Settings s, ForegroundWindowState state, bool dryRun = false, bool force = false)
        {
            if (s == null) return false;
            string mode = string.IsNullOrWhiteSpace(s.ActiveSceneMode) ? "auto" : s.ActiveSceneMode.Trim();
            bool isAuto = string.Equals(mode, "auto", StringComparison.OrdinalIgnoreCase);

            // 自动模式下切回 EdgePad 自身窗口（如去改设置）时保持上一次生效的方案，不闪烁；
            // 但 force=true（用户主动点取消锁定/切回自动）必须立即解除锁定并重算。
            if (!force && isAuto && state.IsSelf)
                return false;

            var evalState = (force && isAuto && state.IsSelf)
                ? new ForegroundWindowState { ProcessName = "", Title = "" }
                : state;

            var matched = Match(s, evalState.ProcessName, evalState.IsMaximized, evalState.IsFullscreen);
            string newId = matched != null ? (matched.Id ?? "") : "";
            bool changed = !string.Equals(_lastActiveId, newId, StringComparison.Ordinal)
                        || !ReferenceEquals(s.EffectiveScene, matched);

            s.EffectiveScene = matched;
            _lastActiveId = newId;

            bool byVideoRule = MatchAutoVideoRule(s, evalState);
            bool bySceneRule = matched != null && matched.AutoVideoMode;
            string autoVideoKey = bySceneRule ? ("scene:" + newId) : (byVideoRule ? "video:auto" : "");

            // 清除已离开窗口或已变更规则的手动抑制记录
            if (_suppressedAutoVideoHwnd != IntPtr.Zero
                && (evalState.Hwnd != _suppressedAutoVideoHwnd || !string.Equals(autoVideoKey, _suppressedAutoVideoSceneId, StringComparison.Ordinal)))
            {
                _suppressedAutoVideoHwnd = IntPtr.Zero;
                _suppressedAutoVideoSceneId = null;
            }

            // 联动视频模式：命中视频模式自动规则或带 AutoVideoMode 的方案自动开启；离开时仅退出由自动规则开启的视频模式
            bool suppressed = !string.IsNullOrEmpty(autoVideoKey)
                && evalState.Hwnd == _suppressedAutoVideoHwnd
                && string.Equals(autoVideoKey, _suppressedAutoVideoSceneId, StringComparison.Ordinal);
            bool wantAutoVideo = (bySceneRule || byVideoRule) && !suppressed;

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
                string reason = isAuto
                    ? (matched != null ? ("自动匹配：" + (string.IsNullOrEmpty(evalState.ProcessName) ? "窗口状态" : evalState.ProcessName)) : "恢复通用方案")
                    : (matched != null ? "手动切换" : "锁定通用方案");
                var h = ActiveChanged;
                if (h != null) h(matched, reason);
            }
            return changed;
        }
    }
}
