using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace EdgePad
{
    /// <summary>配置迁移自检：老配置读进来要落到新默认值上，用户自己改过的不能被覆盖。</summary>
    internal static class MigrateTest
    {
        public static void Run()
        {
            var sb = new StringBuilder();
            sb.AppendLine("EdgePad 配置迁移自检 " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine();
            int pass = 0, fail = 0;

            string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "edgepad-migrate");
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
            Directory.CreateDirectory(dir);

            // A 老配置（没有 Schema）：L.tap=静音 → 内容不变，只改名成 L.tap2
            string a = System.IO.Path.Combine(dir, "a.json");
            File.WriteAllText(a, Old("L.tap", "keys", "VolumeMute", 0));
            var sa = Settings.Load(a);
            Check(sb, "老 L.tap 改名成 L.tap2 且内容不变", sa.Get("L.tap2").Value == "VolumeMute", ref pass, ref fail);
            Check(sb, "老键 L.tap 已被移除", !sa.Bindings.ContainsKey("L.tap"), ref pass, ref fail);
            Check(sb, "Schema → 9", sa.Schema == 9, ref pass, ref fail);
            Check(sb, "圆盘默认长按时间迁移至 400ms", sa.Radial != null && sa.Radial.HoldMs == 400, ref pass, ref fail);
            Check(sb, "老配置右下角防误触已迁入统一防误触列表",
                sa.ExtraPalmZones != null && sa.ExtraPalmZones.Count == 1
                && sa.ExtraPalmZones[0].X1 >= 0.99 && sa.ExtraPalmZones[0].Y1 >= 0.99, ref pass, ref fail);

            // A2 老配置的 R.tap=静音 → 先按 v1 清空，再改名。v7 起「右边缘双击=中键」只对
            // 新装用户生效（CreateDefault），老配置一律不动——作者文档写过留空是刻意的防误触设计
            string a2 = System.IO.Path.Combine(dir, "a2.json");
            File.WriteAllText(a2, Old("R.tap", "keys", "VolumeMute", 0));
            var sa2 = Settings.Load(a2);
            Check(sb, "老 R.tap 的静音被清空，老配置保持留空（不悄悄塞中键）",
                sa2.Get("R.tap2").Kind == "none", ref pass, ref fail);

            // B 用户自己把边缘双击设成别的 → 搬过去但不改内容
            string b = System.IO.Path.Combine(dir, "b.json");
            File.WriteAllText(b, Old("T.tap", "keys", "Win+Shift+S", 3));
            var sb2 = Settings.Load(b);
            Check(sb, "用户设的 T.tap 搬到 T.tap2", sb2.Get("T.tap2").Value == "Win+Shift+S", ref pass, ref fail);

            // C 上一版绑在已删除的“画图模式”上 → 清成未设置并关掉开关
            string c = System.IO.Path.Combine(dir, "c.json");
            File.WriteAllText(c, Old("R.tap", "drawmode", "", 2));
            var sc = Settings.Load(c);
            Check(sb, "画图模式绑定被清理", sc.Get("R.tap2").Kind == "none", ref pass, ref fail);
            Check(sb, "清理后开关是关的", !sc.Get("R.tap2").Enabled, ref pass, ref fail);

            // C2 上一版把「双指画 L」绑成合成的 Win+L → 改成系统调用
            string c2 = System.IO.Path.Combine(dir, "c2.json");
            File.WriteAllText(c2, Old("PAD.l", "keys", "Win+L", 4));
            var sc2 = Settings.Load(c2);
            Check(sb, "PAD.l 的 Win+L 改成 syslock", sc2.Get("PAD.l").Kind == "syslock", ref pass, ref fail);

            // C3 v5 老默认上边缘（后退/前进）迁移成亮度调节；用户改过的上边缘保留原样
            string c3 = System.IO.Path.Combine(dir, "c3.json");
            File.WriteAllText(c3, "{\"Schema\":5,\"Bindings\":{\"T.left\":{\"Kind\":\"keys\",\"Value\":\"Alt+Left\",\"Display\":\"后退\",\"Enabled\":true},\"T.right\":{\"Kind\":\"keys\",\"Value\":\"Alt+Right\",\"Display\":\"前进\",\"Enabled\":true}}}");
            var sc3 = Settings.Load(c3);
            Check(sb, "v5 默认 T.left/T.right 迁移为亮度调节",
                sc3.Get("T.left").Kind == "brightness" && sc3.Get("T.left").Value == "down"
                && sc3.Get("T.right").Kind == "brightness" && sc3.Get("T.right").Value == "up",
                ref pass, ref fail);
            Check(sb, "新键 PAD.l3 / circle3 三指轨迹槽位补齐且默认未设置",
                sc3.Get("PAD.l3").Kind == "none"
                && sc3.Get("PAD.circle3").Kind == "none", ref pass, ref fail);

            string c4 = System.IO.Path.Combine(dir, "c4.json");
            File.WriteAllText(c4, "{\"Schema\":5,\"Bindings\":{\"T.left\":{\"Kind\":\"keys\",\"Value\":\"Ctrl+Z\",\"Display\":\"撤销\",\"Enabled\":true},\"T.right\":{\"Kind\":\"keys\",\"Value\":\"Ctrl+Y\",\"Display\":\"重做\",\"Enabled\":true}}}");
            var sc4 = Settings.Load(c4);
            Check(sb, "用户自定义 T.left/T.right 迁移时不覆盖",
                sc4.Get("T.left").Value == "Ctrl+Z" && sc4.Get("T.right").Value == "Ctrl+Y",
                ref pass, ref fail);

            // C5 回归：Schema 6 老配置的圆盘长按 240ms 必须迁移到 400ms。
            // v1.6.1 的 R.tap2 迁移曾把 Schema 提前升到 7，导致上游这条迁移变成死代码。
            string c5 = System.IO.Path.Combine(dir, "c5.json");
            File.WriteAllText(c5, "{\"Schema\":6,\"Radial\":{\"HoldMs\":240},\"Bindings\":{}}");
            var sc5 = Settings.Load(c5);
            Check(sb, "Schema 6 + Radial.HoldMs 240 → 升级后 400ms",
                sc5.Radial != null && sc5.Radial.HoldMs == 400, ref pass, ref fail);
            Check(sb, "Schema 6 迁移完成后版本号为 9", sc5.Schema == 9, ref pass, ref fail);
            Check(sb, "Schema 6 老配置 R.tap2 仍保持留空（不悄悄塞中键）",
                sc5.Get("R.tap2").Kind == "none", ref pass, ref fail);

            // C6 旧「鼠标中键」预设（Kind=mouse, Value=middle）收敛到 middleclick，且保留启用状态
            string c6 = System.IO.Path.Combine(dir, "c6.json");
            File.WriteAllText(c6, "{\"Schema\":6,\"Bindings\":{\"L.tap2\":{\"Kind\":\"mouse\",\"Value\":\"middle\",\"Display\":\"鼠标中键\",\"Enabled\":true},\"T.tap2\":{\"Kind\":\"mouse\",\"Value\":\"middle\",\"Display\":\"鼠标中键\",\"Enabled\":false},\"R.tap2\":{\"Kind\":\"mouse\",\"Value\":\"right\",\"Display\":\"鼠标右键\",\"Enabled\":true}}}");
            var sc6 = Settings.Load(c6);
            Check(sb, "旧 mouse/middle 收敛为 middleclick", sc6.Get("L.tap2").Kind == "middleclick", ref pass, ref fail);
            Check(sb, "收敛后保留原来的启用状态", sc6.Get("T.tap2").Kind == "middleclick" && !sc6.Get("T.tap2").Enabled, ref pass, ref fail);
            Check(sb, "其它鼠标键（右键）不被误改", sc6.Get("R.tap2").Kind == "mouse" && sc6.Get("R.tap2").Value == "right", ref pass, ref fail);

            // C7 Schema 8 迁移到 9：保留用户已有的自定义防误触区，同时迁入自定义大小的右下角区；
            // 而 Schema 9 主动清空防误触列表后重新加载不得被悄悄加回
            string c7 = System.IO.Path.Combine(dir, "c7.json");
            File.WriteAllText(c7, "{\"Schema\":8,\"PalmX0\":0.68,\"PalmY0\":0.58,\"ExtraPalmZones\":[{\"Name\":\"左上防误触\",\"X0\":0,\"Y0\":0,\"X1\":0.24,\"Y1\":0.30,\"Enabled\":true}],\"Bindings\":{}}");
            var sc7 = Settings.Load(c7);
            Check(sb, "Schema 8 升级后右下角迁入列表首项且保留原自定义区",
                sc7.Schema == 9 && sc7.ExtraPalmZones.Count == 2
                && Math.Abs(sc7.ExtraPalmZones[0].X0 - 0.68) < 0.01
                && Math.Abs(sc7.ExtraPalmZones[0].Y0 - 0.58) < 0.01
                && sc7.ExtraPalmZones[1].Name == "左上防误触", ref pass, ref fail);

            string c8 = System.IO.Path.Combine(dir, "c8.json");
            File.WriteAllText(c8, "{\"Schema\":9,\"ExtraPalmZones\":[],\"Bindings\":{}}");
            var sc8 = Settings.Load(c8);
            Check(sb, "Schema 9 主动清空防误触区后重新加载保持为空",
                sc8.Schema == 9 && sc8.ExtraPalmZones.Count == 0, ref pass, ref fail);

            // D v4 配置原样
            string d = System.IO.Path.Combine(dir, "d.json");
            File.WriteAllText(d, Old("L.tap2", "keys", "VolumeMute", 4));
            var sd = Settings.Load(d);
            Check(sb, "v4 配置不再改动", sd.Get("L.tap2").Value == "VolumeMute", ref pass, ref fail);

            // E 缺键补默认（角落默认值）
            string e = System.IO.Path.Combine(dir, "e.json");
            File.WriteAllText(e, "{\"Schema\":4,\"Bindings\":{}}");
            var se = Settings.Load(e);
            Check(sb, "缺键补默认 L.tap2=静音", se.Get("L.tap2").Value == "VolumeMute", ref pass, ref fail);
            Check(sb, "默认 左上角双击=Esc", se.Get("TL.tap2").Value == "Esc", ref pass, ref fail);
            Check(sb, "默认 右上角双击=窗口截图", se.Get("TR.tap2").Value == "Alt+PrintScreen", ref pass, ref fail);
            Check(sb, "默认 右上角三击=全屏截图", se.Get("TR.tap3").Value == "Ctrl+PrintScreen", ref pass, ref fail);
            Check(sb, "默认 右边缘上滑=向上滚动 / 下滑=向下滚动",
                se.Get("R.up").Kind == "scroll" && se.Get("R.up").Value == "up"
                && se.Get("R.down").Kind == "scroll" && se.Get("R.down").Value == "down", ref pass, ref fail);
            Check(sb, "默认 底边缘左滑=后退 / 右滑=前进",
                se.Get("B.left").Value == "Alt+Left" && se.Get("B.right").Value == "Alt+Right", ref pass, ref fail);
            Check(sb, "默认 顶边缘双击=截图 / 底边缘双击=播放暂停",
                se.Get("T.tap2").Value == "Win+Shift+S" && se.Get("B.tap2").Value == "MediaPlayPause", ref pass, ref fail);
            Check(sb, "默认 左下角双击=下一首 / 三击=上一首",
                se.Get("BL.tap2").Value == "MediaNext" && se.Get("BL.tap3").Value == "MediaPrev", ref pass, ref fail);
            Check(sb, "默认 右下角三击=未设置", se.Get("BR.tap3").Kind == "none", ref pass, ref fail);
            Check(sb, "老配置（缺键补默认）右边缘双击保持留空——中键默认只对新装用户生效",
                se.Get("R.tap2").Kind == "none", ref pass, ref fail);
            Check(sb, "默认 双指画 X 停用 / 三指手势与轨迹留空 / 五指启用",
                !se.Get("PAD.x").Enabled && se.Get("PAD.l3").Kind == "none"
                && se.Get("PAD.drag3").Kind == "none" && se.Get("PAD.pinchin3").Kind == "none"
                && se.Get("PAD.pinchout3").Kind == "none" && se.Get("PAD.drag").Enabled, ref pass, ref fail);

            // F 绑定表分组齐全
            int swipe = 0, tap = 0, pad = 0, corners = 0;
            foreach (var def in BindingDefs.All)
            {
                if (def.Group == "swipe") swipe++;
                else if (def.Group == "tap") tap++;
                else if (def.Group == "pad") pad++;
                if (def.Edge == "TL" || def.Edge == "TR" || def.Edge == "BL" || def.Edge == "BR") corners++;
            }
            // 全板 16 个槽位：五指 3 + 双指画手势 5 + 三指固定手势 3（拖动/捏合，v1.1.0 原版）
            // + 三指画手势 5（独立绑定）。三角 / 方框已删除。
            Check(sb, "滑动 8 项 / 点击 12 项 / 全板 16 项", swipe == 8 && tap == 12 && pad == 16,
                  ref pass, ref fail);
            Check(sb, "四个角落共 8 个动作", corners == 8, ref pass, ref fail);

            try { Directory.Delete(dir, true); } catch { }
            sb.AppendLine();
            sb.AppendLine("结果：通过 " + pass + " 项，失败 " + fail + " 项");
            File.WriteAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "migratetest.txt"), sb.ToString());
        }

        private static string Old(string key, string kind, string value, int schema)
        {
            var o = new JsonSerializerOptions { WriteIndented = true };
            var dict = new Dictionary<string, object>
            {
                ["L.up"] = new { Kind = "keys", Value = "VolumeUp", Display = "音量 +", Enabled = true },
                [key] = new { Kind = kind, Value = value, Display = "x", Enabled = true },
            };
            if (schema == 0)
                return JsonSerializer.Serialize(new { BandL = 0.1, PalmGuard = true, Bindings = dict }, o);

            var baseObj = new Dictionary<string, object>
            {
                ["BandL"] = 0.1,
                ["PalmGuard"] = true,
                ["Schema"] = schema,
                ["Bindings"] = dict,
            };
            return JsonSerializer.Serialize(baseObj, o);
        }

        private static void Check(StringBuilder sb, string name, bool ok, ref int pass, ref int fail)
        {
            if (ok) { pass++; sb.AppendLine("[PASS] " + name); }
            else { fail++; sb.AppendLine("[FAIL] " + name); }
        }
    }
}
