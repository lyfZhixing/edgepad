using System;
using System.Collections.Generic;
using System.Text.Json;

namespace EdgePad
{
    public sealed class ProfileException : Exception
    {
        public ProfileException(string message) : base(message) { }
    }

    /// <summary>
    /// 可导出的“手势方案”：只包含手势映射和影响手势的参数，
    /// 不含托盘 / 开机自启 / WebDAV 账号等机器相关内容。
    /// </summary>
    public sealed class GestureProfile
    {
        public const int CurrentVersion = 1;

        public string App { get; set; } = "EdgePad";
        public string Kind { get; set; } = "gesture-profile";
        public int Version { get; set; } = CurrentVersion;
        public DateTime SavedAt { get; set; } = DateTime.UtcNow;

        public Dictionary<string, ActionSpec> Bindings { get; set; } = new Dictionary<string, ActionSpec>(StringComparer.Ordinal);
        public RadialSettings Radial { get; set; }
        public List<SceneProfile> SceneProfiles { get; set; } = new List<SceneProfile>();
        public string ActiveSceneMode { get; set; } = "auto";

        /// <summary>用户自录的三指/双指轨迹模板，跟着方案一起导出、导入、云同步。</summary>
        public List<StrokeTemplate> StrokeTemplates { get; set; } = new List<StrokeTemplate>();

        public bool Enabled { get; set; } = true;
        public bool FreezeCursor { get; set; } = true;
        public bool SnapEdges { get; set; } = true;
        public bool PalmGuard { get; set; } = true;
        public bool TypingGuard { get; set; } = true;
        public bool TypingPauseAll { get; set; } = true;
        public bool SuppressEdgeTapClick { get; set; } = true;
        public bool ShakeCursor { get; set; } = true;

        public double BandL { get; set; } = 0.10;
        public double BandR { get; set; } = 0.10;
        public double BandT { get; set; } = 0.10;
        public double BandB { get; set; } = 0.10;
        public double VideoBand { get; set; } = 0.15;
        public int VideoNightBrightness { get; set; } = 30;
        public bool VideoImmersive { get; set; }
        public bool VideoStatusBadge { get; set; } = true;
        public string VideoPlayerPreset { get; set; } = "auto";
        public bool VideoAutoEnable { get; set; }
        // 旧版字段仅用于兼容旧方案文件读取；新导入导出以 VideoAutoRules 为准
        public string VideoAutoTrigger { get; set; } = SceneTriggerModes.Fullscreen;
        public List<string> VideoAutoProcesses { get; set; } = new List<string>();
        public List<VideoAutoRule> VideoAutoRules { get; set; } = new List<VideoAutoRule>();
        public double PalmX0 { get; set; } = 0.72;
        public double PalmY0 { get; set; } = 0.62;
        public bool PalmBlockPointer { get; set; } = true;
        public bool PalmZonesUnified { get; set; }
        public List<PalmZoneRect> ExtraPalmZones { get; set; } = new List<PalmZoneRect>();

        public int Threshold { get; set; } = 90;
        public int VolumeStep { get; set; } = 25;
        public int BrightnessStep { get; set; } = 45;
        public int ScrollStep { get; set; } = 40;
        public int TypingQuietMs { get; set; } = 400;
        public double DragGain { get; set; } = 1.0;
        public double WheelSpeed { get; set; } = 1.0;
        public double PointerSpeed { get; set; } = 1.0;
        public string WindowDragResizeKey { get; set; } = "Alt";
        public bool WindowDragResizeFinger2 { get; set; }
        public bool WindowDragResizeFinger1 { get; set; }
        public bool WindowDragResizeHoldStill { get; set; }
        public int WindowDragResizeFinger2Ms { get; set; } = 300;
        public int WindowDragResizeFinger1Ms { get; set; } = 300;
        public int WindowDragResizeHoldStillMs { get; set; } = 600;
        public bool ThreeFingerLiftContinue { get; set; } = true;
        public bool TouchLeftHold { get; set; }
        public int TouchLeftHoldDelayMs { get; set; } = 280;

        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true
        };

        public static GestureProfile FromSettings(Settings s, DateTime? savedAt = null)
        {
            var p = new GestureProfile { SavedAt = savedAt ?? DateTime.UtcNow };
            if (s.Bindings != null)
            {
                foreach (var kv in s.Bindings)
                {
                    if (kv.Value == null) continue;
                    p.Bindings[kv.Key] = kv.Value.Clone();
                }
            }

            p.Enabled = s.Enabled;
            p.FreezeCursor = s.FreezeCursor;
            p.SnapEdges = s.SnapEdges;
            p.PalmGuard = s.PalmGuard;
            p.TypingGuard = s.TypingGuard;
            p.TypingPauseAll = s.TypingPauseAll;
            p.SuppressEdgeTapClick = s.SuppressEdgeTapClick;
            p.ShakeCursor = s.ShakeCursor;

            p.BandL = s.BandL;
            p.BandR = s.BandR;
            p.BandT = s.BandT;
            p.BandB = s.BandB;
            p.VideoBand = s.VideoBand;
            p.VideoNightBrightness = s.VideoNightBrightness;
            p.VideoImmersive = s.VideoImmersive;
            p.VideoStatusBadge = s.VideoStatusBadge;
            p.VideoPlayerPreset = s.VideoPlayerPreset ?? "auto";
            p.VideoAutoEnable = s.VideoAutoEnable;
            p.VideoAutoTrigger = SceneTriggerModes.Fullscreen;
            p.VideoAutoProcesses = new List<string>();
            p.VideoAutoRules = VideoAutoRule.CopyList(s.VideoAutoRules);
            p.PalmX0 = s.PalmX0;
            p.PalmY0 = s.PalmY0;
            p.PalmBlockPointer = s.PalmBlockPointer;
            p.PalmZonesUnified = true;
            p.ExtraPalmZones = CopyPalmZones(s.ExtraPalmZones);

            p.Threshold = s.Threshold;
            p.VolumeStep = s.VolumeStep;
            p.BrightnessStep = s.BrightnessStep;
            p.ScrollStep = s.ScrollStep;
            p.TypingQuietMs = s.TypingQuietMs;
            p.DragGain = s.DragGain;
            p.WheelSpeed = SpeedMath.ClampWheelSpeed(s.WheelSpeed);
            p.PointerSpeed = SpeedMath.ClampPointerSpeed(s.PointerSpeed);
            p.WindowDragResizeKey = DragResizeModifier.Normalize(s.WindowDragResizeKey);
            p.WindowDragResizeFinger2 = s.WindowDragResizeFinger2;
            p.WindowDragResizeFinger1 = s.WindowDragResizeFinger1;
            p.WindowDragResizeHoldStill = s.WindowDragResizeHoldStill;
            p.WindowDragResizeFinger2Ms = ClampInt(s.WindowDragResizeFinger2Ms > 0 ? s.WindowDragResizeFinger2Ms : 300, 50, 3000);
            p.WindowDragResizeFinger1Ms = ClampInt(s.WindowDragResizeFinger1Ms > 0 ? s.WindowDragResizeFinger1Ms : 300, 50, 3000);
            p.WindowDragResizeHoldStillMs = ClampInt(s.WindowDragResizeHoldStillMs > 0 ? s.WindowDragResizeHoldStillMs : 600, 50, 3000);
            p.ThreeFingerLiftContinue = s.ThreeFingerLiftContinue;
            p.TouchLeftHold = s.TouchLeftHold;
            p.TouchLeftHoldDelayMs = ClampInt(s.TouchLeftHoldDelayMs > 0 ? s.TouchLeftHoldDelayMs : 280, 120, 1000);
            p.Radial = s.Radial != null ? s.Radial.Clone() : RadialSettings.CreateDefault();
            p.SceneProfiles = CopySceneProfiles(s.SceneProfiles);
            p.ActiveSceneMode = string.IsNullOrWhiteSpace(s.ActiveSceneMode) ? "auto" : s.ActiveSceneMode;
            p.StrokeTemplates = CopyTemplates(s.StrokeTemplates);
            return p;
        }

        private static List<SceneProfile> CopySceneProfiles(List<SceneProfile> src)
        {
            var dst = new List<SceneProfile>();
            if (src == null) return dst;
            for (int i = 0; i < src.Count && dst.Count < 24; i++)
            {
                if (src[i] == null) continue;
                var c = src[i].Clone();
                c.Normalize();
                dst.Add(c);
            }
            return dst;
        }

        private static List<PalmZoneRect> CopyPalmZones(List<PalmZoneRect> src)
        {
            var dst = new List<PalmZoneRect>();
            if (src == null) return dst;
            for (int i = 0; i < src.Count && dst.Count < 8; i++)
            {
                if (src[i] == null) continue;
                var c = src[i].Clone();
                c.Normalize();
                dst.Add(c);
            }
            return dst;
        }

        private static List<StrokeTemplate> CopyTemplates(List<StrokeTemplate> src)
        {
            var list = new List<StrokeTemplate>();
            if (src == null) return list;
            foreach (var t in src)
                if (t != null) list.Add(t.Clone());
            return list;
        }

        /// <summary>模板白名单校验：坐标必须是有效数值、动作走同一个动作白名单、Id 不能为空。</summary>
        private static List<StrokeTemplate> SanitizeTemplates(List<StrokeTemplate> src)
        {
            var list = new List<StrokeTemplate>();
            if (src == null) return list;
            foreach (var t in src)
            {
                if (t == null) continue;
                if (t.Xs == null || t.Ys == null || t.Xs.Length < 2 || t.Xs.Length != t.Ys.Length) continue;
                bool ok = true;
                for (int i = 0; i < t.Xs.Length && ok; i++)
                {
                    if (double.IsNaN(t.Xs[i]) || double.IsInfinity(t.Xs[i])
                        || double.IsNaN(t.Ys[i]) || double.IsInfinity(t.Ys[i])) ok = false;
                }
                if (!ok) continue;
                var c = t.Clone();
                if (string.IsNullOrEmpty(c.Id)) c.Id = Guid.NewGuid().ToString("N");
                if (string.IsNullOrEmpty(c.Name)) c.Name = "自录手势";
                c.Action = c.Action == null ? Actions.None() : Sanitize(c.Action);
                list.Add(c);
            }
            return list;
        }

        /// <summary>把方案应用到设置：只认已知绑定键，缺的键补默认，数值做合理范围夹取。</summary>
        public void ApplyTo(Settings s)
        {
            var merged = new Dictionary<string, ActionSpec>(StringComparer.Ordinal);
            var defaults = Settings.CreateDefault();
            foreach (var kv in defaults.Bindings) merged[kv.Key] = kv.Value.Clone();

            if (Bindings != null)
            {
                foreach (var kv in Bindings)
                {
                    if (string.IsNullOrEmpty(kv.Key) || BindingDefs.Find(kv.Key) == null) continue;
                    if (kv.Value == null) continue;
                    merged[kv.Key] = Sanitize(kv.Value);
                }
            }

            s.Bindings = merged;
            if (Radial != null)
            {
                s.Radial = Radial.Clone();
                s.Radial.EnsureValid();
            }
            s.SceneProfiles = SanitizeSceneProfiles(SceneProfiles);
            s.ActiveSceneMode = string.IsNullOrWhiteSpace(ActiveSceneMode) ? "auto" : ActiveSceneMode;
            s.EffectiveScene = null;
            s.StrokeTemplates = SanitizeTemplates(StrokeTemplates);
            s.Enabled = Enabled;
            s.FreezeCursor = FreezeCursor;
            s.SnapEdges = SnapEdges;
            s.PalmGuard = PalmGuard;
            s.TypingGuard = TypingGuard;
            s.TypingPauseAll = TypingPauseAll;
            s.SuppressEdgeTapClick = SuppressEdgeTapClick;
            s.ShakeCursor = ShakeCursor;

            s.BandL = Clamp(BandL, 0.02, 0.45);
            s.BandR = Clamp(BandR, 0.02, 0.45);
            s.BandT = Clamp(BandT, 0.02, 0.45);
            s.BandB = Clamp(BandB, 0.02, 0.45);
            s.VideoBand = Clamp(VideoBand > 0 ? VideoBand : 0.15, 0.08, 0.25);
            s.VideoNightBrightness = ClampInt(VideoNightBrightness > 0 ? VideoNightBrightness : 30, 5, 80);
            s.VideoImmersive = VideoImmersive;
            s.VideoStatusBadge = VideoStatusBadge;
            s.VideoPlayerPreset = string.IsNullOrEmpty(VideoPlayerPreset) ? "auto" : VideoPlayerPreset;
            s.VideoAutoEnable = VideoAutoEnable;
            s.VideoAutoRules = ResolveVideoAutoRules();
            s.VideoAutoTrigger = SceneTriggerModes.Fullscreen;
            s.VideoAutoProcesses = new List<string>();
            s.PalmX0 = Clamp(PalmX0, 0.2, 0.95);
            s.PalmY0 = Clamp(PalmY0, 0.2, 0.95);
            s.PalmBlockPointer = PalmBlockPointer;
            s.ExtraPalmZones = CopyPalmZones(ExtraPalmZones);
            if (!PalmZonesUnified)
            {
                bool hasBr = false;
                for (int i = 0; i < s.ExtraPalmZones.Count; i++)
                {
                    var ez = s.ExtraPalmZones[i];
                    if (ez != null && ez.X1 >= 0.98 && ez.Y1 >= 0.98 && ez.X0 >= 0.45 && ez.Y0 >= 0.45)
                    {
                        hasBr = true;
                        break;
                    }
                }
                if (!hasBr)
                    s.ExtraPalmZones.Insert(0, Settings.CreateDefaultBottomRightPalmZone(s.PalmX0, s.PalmY0));
            }

            s.Threshold = ClampInt(Threshold, 20, 300);
            s.VolumeStep = ClampInt(VolumeStep, 5, 200);
            s.BrightnessStep = ClampInt(BrightnessStep, 5, 200);
            s.ScrollStep = ClampInt(ScrollStep, 5, 300);
            s.TypingQuietMs = ClampInt(TypingQuietMs, 0, 5000);
            s.DragGain = Clamp(DragGain, 0.2, 3.0);
            s.WheelSpeed = SpeedMath.ClampWheelSpeed(WheelSpeed);
            s.PointerSpeed = SpeedMath.ClampPointerSpeed(PointerSpeed);
            s.WindowDragResizeKey = DragResizeModifier.Normalize(WindowDragResizeKey);
            s.WindowDragResizeFinger2 = WindowDragResizeFinger2;
            s.WindowDragResizeFinger1 = WindowDragResizeFinger1;
            s.WindowDragResizeHoldStill = WindowDragResizeHoldStill;
            s.WindowDragResizeFinger2Ms = ClampInt(WindowDragResizeFinger2Ms > 0 ? WindowDragResizeFinger2Ms : 300, 50, 3000);
            s.WindowDragResizeFinger1Ms = ClampInt(WindowDragResizeFinger1Ms > 0 ? WindowDragResizeFinger1Ms : 300, 50, 3000);
            s.WindowDragResizeHoldStillMs = ClampInt(WindowDragResizeHoldStillMs > 0 ? WindowDragResizeHoldStillMs : 600, 50, 3000);
            s.ThreeFingerLiftContinue = ThreeFingerLiftContinue;
            s.TouchLeftHold = TouchLeftHold;
            s.TouchLeftHoldDelayMs = ClampInt(TouchLeftHoldDelayMs > 0 ? TouchLeftHoldDelayMs : 280, 120, 1000);
        }

        private static List<SceneProfile> SanitizeSceneProfiles(List<SceneProfile> src)
        {
            var dst = new List<SceneProfile>();
            if (src == null) return dst;
            for (int i = 0; i < src.Count && dst.Count < 24; i++)
            {
                if (src[i] == null) continue;
                var c = src[i].Clone();
                c.Normalize();
                var cleanBindings = new Dictionary<string, ActionSpec>(StringComparer.Ordinal);
                foreach (var kv in c.Bindings)
                {
                    if (string.IsNullOrEmpty(kv.Key) || kv.Value == null) continue;
                    bool known = BindingDefs.Find(kv.Key) != null
                        || kv.Key.StartsWith("stroke.", StringComparison.Ordinal)
                        || kv.Key.StartsWith("stroke3.", StringComparison.Ordinal);
                    if (!known) continue;
                    cleanBindings[kv.Key] = Sanitize(kv.Value);
                }
                c.Bindings = cleanBindings;
                dst.Add(c);
            }
            return dst;
        }

        public GestureProfile Clone()
        {
            var p = (GestureProfile)MemberwiseClone();
            p.Bindings = new Dictionary<string, ActionSpec>(StringComparer.Ordinal);
            if (Bindings != null)
            {
                foreach (var kv in Bindings)
                    if (kv.Value != null) p.Bindings[kv.Key] = kv.Value.Clone();
            }
            p.StrokeTemplates = CopyTemplates(StrokeTemplates);
            p.ExtraPalmZones = CopyPalmZones(ExtraPalmZones);
            p.SceneProfiles = CopySceneProfiles(SceneProfiles);
            p.VideoAutoProcesses = VideoAutoProcesses != null ? new List<string>(VideoAutoProcesses) : new List<string>();
            p.VideoAutoRules = VideoAutoRule.CopyList(VideoAutoRules);
            return p;
        }

        /// <summary>
        /// 读取本方案中的自动视频模式规则：优先新格式 VideoAutoRules；
        /// 旧方案文件没有该字段时，把旧的「全局触发条件 + 进程列表」转换成按程序规则。
        /// </summary>
        private List<VideoAutoRule> ResolveVideoAutoRules()
        {
            var rules = VideoAutoRule.NormalizeList(VideoAutoRules);
            if (rules.Count == 0
                && (VideoAutoRule.IsLegacyCustom(VideoAutoTrigger, VideoAutoProcesses) || VideoAutoEnable))
                rules = VideoAutoRule.FromLegacy(VideoAutoTrigger, VideoAutoProcesses);
            return rules;
        }

        /// <summary>
        /// 合并两份方案：同一个动作两边都改过且不一样时保留本地（计入 kept）；
        /// 一边还是默认值、另一边改过时采用改过的那边（采用云端时计入 adopted）。
        /// 阈值等参数也按“本地改过就保留本地，否则跟云端”处理。
        /// </summary>
        public static GestureProfile Merge(GestureProfile local, GestureProfile remote, out int adopted, out int kept)
        {
            adopted = 0;
            kept = 0;
            if (local == null && remote == null) return null;
            if (local == null) { adopted = remote.Bindings != null ? remote.Bindings.Count : 0; return remote.Clone(); }
            if (remote == null) return local.Clone();

            var defaults = FromSettings(Settings.CreateDefault(), DateTime.MinValue);
            var merged = local.Clone();
            merged.Bindings = new Dictionary<string, ActionSpec>(StringComparer.Ordinal);

            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var kv in defaults.Bindings) keys.Add(kv.Key);
            if (local.Bindings != null) foreach (var kv in local.Bindings) keys.Add(kv.Key);
            if (remote.Bindings != null) foreach (var kv in remote.Bindings) keys.Add(kv.Key);

            foreach (var key in keys)
            {
                ActionSpec l = null, r = null, d = null;
                if (local.Bindings != null) local.Bindings.TryGetValue(key, out l);
                if (remote.Bindings != null) remote.Bindings.TryGetValue(key, out r);
                defaults.Bindings.TryGetValue(key, out d);

                ActionSpec chosen;
                if (l == null && r == null) chosen = d;
                else if (l == null) { chosen = r; adopted++; }
                else if (r == null) chosen = l;
                else if (SameAction(l, r)) chosen = l;
                else if (SameAction(l, d) && !SameAction(r, d)) { chosen = r; adopted++; }
                else if (SameAction(r, d) && !SameAction(l, d)) chosen = l;
                else { chosen = l; kept++; }

                merged.Bindings[key] = chosen != null ? chosen.Clone() : Actions.None();
            }

            // 触控板情景方案按 Id 合并：同 Id 本地优先，云端独有的补进来
            var seenScenes = new HashSet<string>(StringComparer.Ordinal);
            merged.SceneProfiles = new List<SceneProfile>();
            if (local.SceneProfiles != null)
                foreach (var sp in local.SceneProfiles)
                    if (sp != null && seenScenes.Add(sp.Id ?? "")) merged.SceneProfiles.Add(sp.Clone());
            if (remote.SceneProfiles != null)
                foreach (var sp in remote.SceneProfiles)
                    if (sp != null && seenScenes.Add(sp.Id ?? "")) { merged.SceneProfiles.Add(sp.Clone()); adopted++; }

            // 自录手势模板按 Id 合并：同 Id 本地优先（与绑定策略一致），云端独有的补进来
            var seenTemplates = new HashSet<string>(StringComparer.Ordinal);
            merged.StrokeTemplates = new List<StrokeTemplate>();
            if (local.StrokeTemplates != null)
                foreach (var t in local.StrokeTemplates)
                    if (t != null && seenTemplates.Add(t.Id ?? "")) merged.StrokeTemplates.Add(t.Clone());
            if (remote.StrokeTemplates != null)
                foreach (var t in remote.StrokeTemplates)
                    if (t != null && seenTemplates.Add(t.Id ?? "")) { merged.StrokeTemplates.Add(t.Clone()); adopted++; }

            merged.Enabled = Pick(local.Enabled, remote.Enabled, defaults.Enabled);
            merged.FreezeCursor = Pick(local.FreezeCursor, remote.FreezeCursor, defaults.FreezeCursor);
            merged.SnapEdges = Pick(local.SnapEdges, remote.SnapEdges, defaults.SnapEdges);
            merged.PalmGuard = Pick(local.PalmGuard, remote.PalmGuard, defaults.PalmGuard);
            merged.TypingGuard = Pick(local.TypingGuard, remote.TypingGuard, defaults.TypingGuard);
            merged.TypingPauseAll = Pick(local.TypingPauseAll, remote.TypingPauseAll, defaults.TypingPauseAll);
            merged.SuppressEdgeTapClick = Pick(local.SuppressEdgeTapClick, remote.SuppressEdgeTapClick, defaults.SuppressEdgeTapClick);
            merged.ShakeCursor = Pick(local.ShakeCursor, remote.ShakeCursor, defaults.ShakeCursor);

            merged.BandL = Pick(local.BandL, remote.BandL, defaults.BandL);
            merged.BandR = Pick(local.BandR, remote.BandR, defaults.BandR);
            merged.BandT = Pick(local.BandT, remote.BandT, defaults.BandT);
            merged.BandB = Pick(local.BandB, remote.BandB, defaults.BandB);
            merged.PalmX0 = Pick(local.PalmX0, remote.PalmX0, defaults.PalmX0);
            merged.PalmY0 = Pick(local.PalmY0, remote.PalmY0, defaults.PalmY0);
            merged.PalmBlockPointer = Pick(local.PalmBlockPointer, remote.PalmBlockPointer, defaults.PalmBlockPointer);
            merged.PalmZonesUnified = true;

            merged.Threshold = Pick(local.Threshold, remote.Threshold, defaults.Threshold);
            merged.VolumeStep = Pick(local.VolumeStep, remote.VolumeStep, defaults.VolumeStep);
            merged.BrightnessStep = Pick(local.BrightnessStep, remote.BrightnessStep, defaults.BrightnessStep);
            merged.ScrollStep = Pick(local.ScrollStep, remote.ScrollStep, defaults.ScrollStep);
            merged.TypingQuietMs = Pick(local.TypingQuietMs, remote.TypingQuietMs, defaults.TypingQuietMs);
            merged.DragGain = Pick(local.DragGain, remote.DragGain, defaults.DragGain);
            merged.WheelSpeed = Pick(local.WheelSpeed, remote.WheelSpeed, defaults.WheelSpeed);
            merged.PointerSpeed = Pick(local.PointerSpeed, remote.PointerSpeed, defaults.PointerSpeed);
            merged.WindowDragResizeKey = Pick(local.WindowDragResizeKey, remote.WindowDragResizeKey, defaults.WindowDragResizeKey);
            merged.WindowDragResizeFinger2 = Pick(local.WindowDragResizeFinger2, remote.WindowDragResizeFinger2, defaults.WindowDragResizeFinger2);
            merged.WindowDragResizeFinger1 = Pick(local.WindowDragResizeFinger1, remote.WindowDragResizeFinger1, defaults.WindowDragResizeFinger1);
            merged.WindowDragResizeHoldStill = Pick(local.WindowDragResizeHoldStill, remote.WindowDragResizeHoldStill, defaults.WindowDragResizeHoldStill);
            merged.WindowDragResizeFinger2Ms = Pick(local.WindowDragResizeFinger2Ms, remote.WindowDragResizeFinger2Ms, defaults.WindowDragResizeFinger2Ms);
            merged.WindowDragResizeFinger1Ms = Pick(local.WindowDragResizeFinger1Ms, remote.WindowDragResizeFinger1Ms, defaults.WindowDragResizeFinger1Ms);
            merged.WindowDragResizeHoldStillMs = Pick(local.WindowDragResizeHoldStillMs, remote.WindowDragResizeHoldStillMs, defaults.WindowDragResizeHoldStillMs);
            merged.ThreeFingerLiftContinue = Pick(local.ThreeFingerLiftContinue, remote.ThreeFingerLiftContinue, defaults.ThreeFingerLiftContinue);
            merged.TouchLeftHold = Pick(local.TouchLeftHold, remote.TouchLeftHold, defaults.TouchLeftHold);
            merged.TouchLeftHoldDelayMs = Pick(local.TouchLeftHoldDelayMs, remote.TouchLeftHoldDelayMs, defaults.TouchLeftHoldDelayMs);
            merged.VideoAutoEnable = Pick(local.VideoAutoEnable, remote.VideoAutoEnable, defaults.VideoAutoEnable);

            // 视频模式按程序规则按进程名合并：同进程本地优先，云端独有的补进来
            var seenVideoRules = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            merged.VideoAutoRules = new List<VideoAutoRule>();
            var localRules = local.ResolveVideoAutoRules();
            var remoteRules = remote.ResolveVideoAutoRules();
            foreach (var r in localRules)
            {
                string rk = ForegroundApp.NormalizeProc(r.Process);
                if (seenVideoRules.Add(rk)) merged.VideoAutoRules.Add(r.Clone());
            }
            foreach (var r in remoteRules)
            {
                string rk = ForegroundApp.NormalizeProc(r.Process);
                if (seenVideoRules.Add(rk)) { merged.VideoAutoRules.Add(r.Clone()); adopted++; }
            }

            merged.SavedAt = DateTime.UtcNow;
            return merged;
        }

        public static bool SameContent(GestureProfile a, GestureProfile b)
        {
            if (a == null || b == null) return false;
            return FingerprintOf(a) == FingerprintOf(b);
        }

        private static string FingerprintOf(GestureProfile p)
        {
            var c = p.Clone();
            c.SavedAt = DateTime.MinValue;
            return c.ToJson();
        }

        private static bool SameAction(ActionSpec a, ActionSpec b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            return string.Equals(a.Kind, b.Kind, StringComparison.Ordinal)
                   && string.Equals(a.Value, b.Value, StringComparison.Ordinal)
                   && a.Enabled == b.Enabled;
        }

        private static T Pick<T>(T local, T remote, T def) where T : IEquatable<T>
        {
            if (EqualityComparer<T>.Default.Equals(local, def)
                && !EqualityComparer<T>.Default.Equals(remote, def)) return remote;
            return local;
        }

        public static GestureProfile Parse(string json)
        {
            GestureProfile p;
            try
            {
                p = JsonSerializer.Deserialize<GestureProfile>(json, JsonOptions);
            }
            catch (Exception ex)
            {
                throw new ProfileException("不是合法的 JSON：" + ex.Message);
            }

            if (p == null) throw new ProfileException("文件是空的");
            if (!string.Equals(p.App, "EdgePad", StringComparison.Ordinal))
                throw new ProfileException("不是 EdgePad 的方案文件");
            if (!string.Equals(p.Kind, "gesture-profile", StringComparison.Ordinal))
                throw new ProfileException("文件类型不对（Kind 不是 gesture-profile）");
            if (p.Version < 1 || p.Version > CurrentVersion)
                throw new ProfileException("方案版本 " + p.Version + " 不受支持");
            if (p.Bindings == null) p.Bindings = new Dictionary<string, ActionSpec>(StringComparer.Ordinal);
            p.VideoAutoRules = p.ResolveVideoAutoRules();
            if (p.SavedAt == default(DateTime)) p.SavedAt = DateTime.UtcNow;
            return p;
        }

        public string ToJson()
        {
            return JsonSerializer.Serialize(this, JsonOptions);
        }

        /// <summary>只用于比较“手势配置有没有变”，时间固定，避免每次序列化都不同。</summary>
        public static string Fingerprint(Settings s)
        {
            return FromSettings(s, DateTime.MinValue).ToJson();
        }

        private static ActionSpec Sanitize(ActionSpec a)
        {
            var c = a.Clone();
            if (string.IsNullOrEmpty(c.Kind)) c.Kind = "none";

            switch (c.Kind)
            {
                case "none":
                case "keys":
                case "open":
                case "brightness":
                case "scroll":
                case "windowdrag":
                case "mousedrag":
                case "middledrag":
                case "middleclick":
                case "mouse":
                case "windowcycle":
                case "windowmax":
                case "syslock":
                case "videomode":
                case "numpad":
                    break;
                default:
                    c.Kind = "none";
                    c.Value = "";
                    break;
            }

            if (string.IsNullOrEmpty(c.Display))
                c.Display = c.Kind == "none" ? "未设置" : (string.IsNullOrEmpty(c.Value) ? c.Kind : c.Value);
            return c;
        }

        private static double Clamp(double v, double min, double max)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) return min;
            if (v < min) return min;
            if (v > max) return max;
            return v;
        }

        private static int ClampInt(int v, int min, int max)
        {
            if (v < min) return min;
            if (v > max) return max;
            return v;
        }
    }
}
