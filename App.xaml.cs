using System;
using System.Windows;

namespace EdgePad
{
    public partial class App : Application
    {
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Explicit)]
        private struct INPUTUNION
        {
            [System.Runtime.InteropServices.FieldOffset(0)] public MOUSEINPUT mi;
            [System.Runtime.InteropServices.FieldOffset(0)] public KEYBDINPUT ki;
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct INPUT { public uint type; public INPUTUNION u; }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern uint SendInput(uint n, INPUT[] p, int cb);

        private static void SymClick()
        {
            var a = new INPUT[1];
            a[0].type = 0;
            a[0].u.mi.dwFlags = 0x0002;   // LEFTDOWN
            SendInput(1, a, System.Runtime.InteropServices.Marshal.SizeOf(typeof(INPUT)));
            var b = new INPUT[1];
            b[0].type = 0;
            b[0].u.mi.dwFlags = 0x0004;   // LEFTUP
            SendInput(1, b, System.Runtime.InteropServices.Marshal.SizeOf(typeof(INPUT)));
        }

        /// <summary>打了 ClickSound.Tag 的点击：模拟「手势自己发出来的点击」。</summary>
        private static void TaggedClick()
        {
            var a = new INPUT[1];
            a[0].type = 0;
            a[0].u.mi.dwFlags = 0x0002;
            a[0].u.mi.dwExtraInfo = ClickSound.Tag;
            SendInput(1, a, System.Runtime.InteropServices.Marshal.SizeOf(typeof(INPUT)));
            var b = new INPUT[1];
            b[0].type = 0;
            b[0].u.mi.dwFlags = 0x0004;
            b[0].u.mi.dwExtraInfo = ClickSound.Tag;
            SendInput(1, b, System.Runtime.InteropServices.Marshal.SizeOf(typeof(INPUT)));
        }

        /// <summary>模拟一次触摸板轻点（按下 + 很快抬手），让合成点击通过「触控板 vs 鼠标」判定。</summary>
        private static void SimTap()
        {
            long t = Environment.TickCount64;
            ClickSound.OnTouchFrame(t, 1);
            ClickSound.OnTouchFrame(t + 40, 0);
        }

        /// <summary>画手势打分诊断：看每种形状在各种输入下的实际分数和差距。</summary>
        private static void RunStrokeTest()
        {
            var sb = new System.Text.StringBuilder();
            var templates = StrokeMatcher.BuiltIn();

            Action<string, double[]> draw = (label, xy) =>
            {
                var xs = new System.Collections.Generic.List<double>();
                var ys = new System.Collections.Generic.List<double>();
                for (int seg = 0; seg < xy.Length / 2 - 1; seg++)
                    for (int k = 0; k < 24; k++)
                    {
                        double t = k / 24.0;
                        xs.Add((xy[seg * 2] * (1 - t) + xy[(seg + 1) * 2] * t) * 1000);
                        ys.Add((xy[seg * 2 + 1] * (1 - t) + xy[(seg + 1) * 2 + 1] * t) * 1000);
                    }
                xs.Add(xy[xy.Length - 2] * 1000); ys.Add(xy[xy.Length - 1] * 1000);

                sb.AppendLine("=== 输入：" + label + " ===");
                var pts = StrokeMatcher.Normalize(xs, ys, 1000, 1000);
                foreach (var t in templates)
                    sb.AppendLine("  " + t.Id.PadRight(8) + StrokeMatcher.Score(t, pts).ToString("0.0"));
                var m = StrokeMatcher.Match(xs, ys, 1000, 1000, templates);
                sb.AppendLine("  结果=" + (m.Template == null ? "无" : m.Template.Id)
                    + " 分数=" + m.Score.ToString("0.0") + " 差=" + m.Gap.ToString("0.0"));
            };

            draw("L", new double[] { 0, 0, 0, 1, 1, 1 });
            draw("Z", new double[] { 0, 0, 1, 0, 0, 1, 1, 1 });
            draw("V", new double[] { 0, 0, 0.5, 1, 1, 0 });
            draw("X", new double[] { 0, 0, 1, 1, 0, 1, 1, 0 });
            var circ = new double[130];
            for (int i = 0; i < 65; i++)
            {
                double a = i * 2 * Math.PI / 64;
                circ[i * 2] = 500 + 380 * Math.Cos(a);
                circ[i * 2 + 1] = 500 + 380 * Math.Sin(a);
            }
            draw("圈", circ);

            var circ2 = new double[130];
            for (int i = 0; i < 65; i++)
            {
                double a = Math.PI / 2 + i * 2 * Math.PI / 64;
                circ2[i * 2] = 500 + 380 * Math.Cos(a);
                circ2[i * 2 + 1] = 500 + 380 * Math.Sin(a);
            }
            draw("圈(12点起笔)", circ2);

            var rl = new double[] { 0, 0, 0, 1, 1, 1 };
            double ca = Math.Cos(Math.PI / 6), sa = Math.Sin(Math.PI / 6);
            for (int i = 0; i < rl.Length; i += 2)
            {
                double dx = rl[i] - 0.5, dy = rl[i + 1] - 0.5;
                rl[i] = (0.5 + dx * ca - dy * sa) * 1000;
                rl[i + 1] = (0.5 + dx * sa + dy * ca) * 1000;
            }
            draw("L旋转30°", rl);

            System.IO.File.WriteAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "stroketest.txt"), sb.ToString());
        }

        /// <summary>
        /// 点击音效链路自检：钩子有没有看到点击、该响的响没响、该跳过的是否跳过。
        /// 全程把音量压到 0，不打扰人，只看计数。
        /// </summary>
        private static void RunClickSoundTest()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("点击音效自检 " + DateTime.Now.ToString("HH:mm:ss"));

            bool hooked = ClickSuppressor.WaitInstalled(2500);
            sb.AppendLine("鼠标钩子已安装=" + hooked + "（线程 " + ClickSuppressor.HookThreadId + "）");
            if (!hooked)
            {
                sb.AppendLine("结论：钩子没装上，点击音效不可能工作");
                System.IO.File.WriteAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "clicksoundtest.txt"), sb.ToString());
                return;
            }

            int wasVolume = SoundFx.Volume;
            bool wasSound = SoundFx.Enabled;
            bool wasClick = ClickSound.Enabled;
            SoundFx.Volume = 0;             // 静音，但 PlaySound 仍然会被调用，计数照走
            SoundFx.Enabled = true;
            ClickSound.Enabled = true;
            SoundFx.Prewarm();

            System.Threading.Thread.Sleep(120);   // 让去抖窗口过去

            int p0 = ClickSound.Plays;
            SimTap();                       // 判定需要一次真实轻点，纯鼠标点击现在故意不响
            SymClick();
            System.Threading.Thread.Sleep(180);
            int p1 = ClickSound.Plays;
            sb.AppendLine("普通单击：播放次数 " + p0 + " → " + p1 + "（" + (p1 > p0 ? "响了 ✓" : "没响 ✗") + "）音色=" + ClickSound.LastSound);

            // 真·双击：两次点击间隔小于系统双击阈值，第二下应换成双击音
            System.Threading.Thread.Sleep(750);
            int pd0 = ClickSound.Plays;
            SimTap();
            SymClick();
            System.Threading.Thread.Sleep(90);
            SymClick();
            System.Threading.Thread.Sleep(180);
            int pd1 = ClickSound.Plays;
            bool dblOk = pd1 - pd0 == 2 && ClickSound.LastSound == "double";
            sb.AppendLine("双击：播放次数 " + pd0 + " → " + pd1 + "，判定=" + ClickSound.LastSound
                + "（" + (dblOk ? "双击音生效 ✓" : "未生效 ✗") + "）");

            System.Threading.Thread.Sleep(750);
            int p2 = ClickSound.Plays;
            TaggedClick();
            System.Threading.Thread.Sleep(180);
            int p3 = ClickSound.Plays;
            sb.AppendLine("带标记的点击（手势自己发的）：" + p2 + " → " + p3 + "（" + (p3 == p2 ? "已跳过 ✓" : "误响 ✗") + "）钩子读到的 extraInfo=" + ClickSound.LastExtra);

            // 纯鼠标点击（没有 preceding 轻点）必须不响——用户反馈的核心问题
            System.Threading.Thread.Sleep(750);
            int pm0 = ClickSound.Plays;
            SymClick();
            System.Threading.Thread.Sleep(180);
            int pm1 = ClickSound.Plays;
            sb.AppendLine("纯鼠标点击（无轻点）：" + pm0 + " → " + pm1 + "（" + (pm1 == pm0 ? "静音 ✓" : "误响 ✗") + "）判定=" + ClickSound.LastDecision);

            System.Threading.Thread.Sleep(750);
            int p4 = ClickSound.Plays;
            ClickSound.Enabled = false;
            SimTap();
            SymClick();
            System.Threading.Thread.Sleep(180);
            int p5 = ClickSound.Plays;
            sb.AppendLine("关掉开关后点击：" + p4 + " → " + p5 + "（" + (p5 == p4 ? "已静音 ✓" : "仍然响 ✗") + "）");

            bool ok = p1 > p0 && dblOk && p3 == p2 && pm1 == pm0 && p5 == p4;
            sb.AppendLine("PlaySound 成功/失败 = " + SoundFx.Plays + " / " + SoundFx.PlayFails);
            sb.AppendLine("结论：" + (ok ? "点击音效链路正常" : "有问题，见上面各项"));

            SoundFx.Volume = wasVolume;
            SoundFx.Enabled = wasSound;
            ClickSound.Enabled = wasClick;
            System.IO.File.WriteAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "clicksoundtest.txt"), sb.ToString());
        }

        private async void RunMediaTest(string mode)
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("媒体会话（SMTC）自检 " + DateTime.Now.ToString("HH:mm:ss"));
            try
            {
                var before = await MediaWatch.Read();
                sb.AppendLine("有会话=" + await MediaWatch.Available());
                sb.AppendLine("之前：" + (before == null ? "（读不到）" : before.Describe()));

                if (mode == "next" || mode == "prev")
                {
                    var spec = Actions.FromPreset(mode == "next" ? "media.next" : "media.prev");
                    sb.AppendLine("发送 " + spec.Display + " → " + Engine.Run(spec));
                    Injector.Flush(800);
                    for (int i = 0; i < 3; i++)
                    {
                        await System.Threading.Tasks.Task.Delay(600);
                        var after = await MediaWatch.Read();
                        sb.AppendLine("发之后 " + (i + 1) + "：" + (after == null ? "（读不到）" : after.Describe()));
                    }
                }
            }
            catch (Exception ex) { sb.AppendLine("异常：" + ex.Message); }

            System.IO.File.WriteAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "mediatest.txt"), sb.ToString());
            Shutdown();
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            if (e.Args.Length > 0 && e.Args[0] == "--soundtest")
            {
                var st = Settings.Load();
                SoundFx.Enabled = true;
                SoundFx.Volume = st.SoundVolume;
                string[] kinds = { "tap", "tick", "done", "deny", "on", "off" };
                int i = 0;
                var tm = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(620) };
                tm.Tick += (s2, e2) =>
                {
                    if (i >= kinds.Length)
                    {
                        tm.Stop();
                        System.IO.File.WriteAllText(
                            System.IO.Path.Combine(AppContext.BaseDirectory, "soundtest.txt"),
                            "音量=" + SoundFx.Volume + " 成功=" + SoundFx.Plays + " 失败=" + SoundFx.PlayFails);
                        Shutdown();
                        return;
                    }
                    switch (kinds[i])
                    {
                        case "tap": SoundFx.Tap(); break;
                        case "tick": SoundFx.Tick(); break;
                        case "done": SoundFx.Done(); break;
                        case "deny": SoundFx.Deny(); break;
                        case "on": SoundFx.On(); break;
                        case "off": SoundFx.Off(); break;
                    }
                    i++;
                };
                tm.Start();
                return;
            }

            if (e.Args.Length > 0 && e.Args[0] == "--hudtest")
            {
                var sb = new System.Text.StringBuilder();
                var s = Settings.Load();
                sb.AppendLine("HudVisible(配置)=" + s.HudVisible);
                try
                {
                    s.HudVisible = true;
                    GestureHud.Show(s);
                    sb.AppendLine("Show 返回，窗口数=" + Windows.Count + "，IsShown=" + GestureHud.IsShown);
                }
                catch (Exception ex)
                {
                    sb.AppendLine("异常：" + ex);
                }

                var tm = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
                tm.Tick += (s2, e2) =>
                {
                    tm.Stop();
                    sb.AppendLine("6 秒后窗口数=" + Windows.Count + "，IsShown=" + GestureHud.IsShown);
                    GestureHud.CloseHud();
                    System.IO.File.WriteAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "hudtest.txt"), sb.ToString());
                    Shutdown();
                };
                tm.Start();
                return;
            }

            if (e.Args.Length > 0 && e.Args[0] == "--selftest")
            {
                SelfTest.Run();
                Shutdown();
                return;
            }

            if (e.Args.Length > 0 && e.Args[0] == "--clicktest")
            {
                bool hooked = ClickSuppressor.WaitInstalled(2000);
                ClickSuppressor.Arm(3000);

                int before = ClickSuppressor.Swallowed;
                SymClick();
                System.Threading.Thread.Sleep(250);
                SymClick();
                int after = ClickSuppressor.Swallowed;

                var sb = new System.Text.StringBuilder();
                sb.AppendLine("钩子已安装=" + hooked + "（线程 " + ClickSuppressor.HookThreadId + "，装上耗时 " + ClickSuppressor.InstallMs + "ms），武装 3s");
                sb.AppendLine("两次合成点击后被吞数量 = " + (after - before));
                sb.AppendLine("结论：" + ((after - before) >= 2 ? "钩子生效" : "钩子未吞掉点击"));
                System.IO.File.WriteAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "clicktest.txt"), sb.ToString());
                ClickSuppressor.Uninstall();
                Shutdown();
                return;
            }

            if (e.Args.Length > 0 && e.Args[0] == "--stroketest")
            {
                RunStrokeTest();
                Shutdown();
                return;
            }

            if (e.Args.Length > 0 && e.Args[0] == "--clicksoundtest")
            {
                RunClickSoundTest();
                Shutdown();
                return;
            }

            if (e.Args.Length > 0 && e.Args[0] == "--perftest")
            {
                PerfTest.Run();
                Shutdown();
                return;
            }

            if (e.Args.Length > 0 && e.Args[0] == "--migratetest")
            {
                MigrateTest.Run();
                Shutdown();
                return;
            }

            if (e.Args.Length > 0 && e.Args[0] == "--startuptest")
            {
                string mode = e.Args.Length > 1 ? e.Args[1] : "on";
                bool want = mode == "on";
                bool ok = Autostart.Set(want);
                var sb = new System.Text.StringBuilder();
                sb.AppendLine("64位进程=" + Environment.Is64BitProcess);
                sb.AppendLine("目标命令=" + Autostart.Command);
                sb.AppendLine("写入(" + mode + ") 返回=" + ok);
                sb.AppendLine("IsEnabled()=" + Autostart.IsEnabled());
                System.IO.File.WriteAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "startuptest.txt"), sb.ToString());
                Shutdown();
                return;
            }

            if (e.Args.Length > 0 && e.Args[0] == "--mediatest")
            {
                RunMediaTest(e.Args.Length > 1 ? e.Args[1] : null);
                return;
            }

            if (e.Args.Length > 0 && e.Args[0] == "--patterntest")
            {
                PatternTest.Run();
                Shutdown();
                return;
            }

            if (e.Args.Length > 0 && e.Args[0] == "--toasttest-media")
            {
                Toast.Show("下一首", "南海姑娘 - 王菲  ▶");
                var tm = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2600) };
                tm.Tick += (s2, e2) => { tm.Stop(); Shutdown(); };
                tm.Start();
                return;
            }

            if (e.Args.Length > 0 && e.Args[0] == "--toasttest")
            {
                Toast.Show(e.Args.Length > 1 ? e.Args[1] : "截图已完成",
                           e.Args.Length > 2 ? e.Args[2] : "3840 × 2160，已复制到剪贴板");
                var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2600) };
                t.Tick += (s2, e2) => { t.Stop(); Shutdown(); };
                t.Start();
                return;
            }

            if (e.Args.Length > 0 && e.Args[0] == "--shottest")
            {
                var sb = new System.Text.StringBuilder();
                sb.AppendLine("截图动作链路自检 " + DateTime.Now.ToString("HH:mm:ss"));
                uint seq0 = Native.GetClipboardSequenceNumber();
                sb.AppendLine("发之前 剪贴板序号=" + seq0);

                var spec = Actions.FromPreset(e.Args.Length > 1 ? e.Args[1] : "shot.win");
                sb.AppendLine("动作 " + spec.Display + " = " + spec.Value + "  IsScreenshot=" + Engine.IsScreenshot(spec));
                bool ran = Engine.Run(spec);
                Injector.Flush(800);
                System.Threading.Thread.Sleep(700);

                uint seq1 = Native.GetClipboardSequenceNumber();
                sb.AppendLine("发之后 剪贴板序号=" + seq1 + " 变化=" + (seq1 != seq0));

                string size = "（无图片）";
                try
                {
                    if (System.Windows.Clipboard.ContainsImage())
                    {
                        var img = System.Windows.Clipboard.GetImage();
                        if (img != null) size = img.PixelWidth + "×" + img.PixelHeight;
                    }
                }
                catch (Exception ex) { size = "读取失败 " + ex.Message; }
                sb.AppendLine("剪贴板图片=" + size);
                sb.AppendLine("结论：" + (seq1 != seq0 && size != "（无图片）" ? "截图确实进了剪贴板" : "没拿到截图"));

                System.IO.File.WriteAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "shottest.txt"), sb.ToString());
                Shutdown();
                return;
            }

            if (e.Args.Length > 0 && e.Args[0] == "--scrollbench")
            {
                ScrollBench.Run();
                Shutdown();
                return;
            }

            if (e.Args.Length > 0 && e.Args[0] == "--batterytest")
            {
                var sb = new System.Text.StringBuilder();
                var src = new TouchpadSource();
                string msg;
                bool ok = src.Initialize(out msg);
                sb.AppendLine("触摸板检测=" + ok + " " + msg);
                BatteryInfo bi;
                bool bok = TouchpadBattery.TryQuery(src.DevicePaths, out bi);
                sb.AppendLine("触摸板电量=" + (bok ? (bi.Percent + "% 充电=" + bi.Charging + " 来源=" + bi.Source) : "无（有线或驱动未上报）"));
                if (e.Args.Length > 1)
                {
                    BatteryInfo bi2;
                    bool bok2 = TouchpadBattery.TryQueryByInstanceId(e.Args[1], out bi2);
                    sb.AppendLine("指定设备[" + e.Args[1] + "] 电量=" + (bok2 ? (bi2.Percent + "% 来源=" + bi2.Source) : "无"));
                }
                System.IO.File.WriteAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "batterytest.txt"), sb.ToString());
                Shutdown();
                return;
            }

            if (e.Args.Length > 0 && e.Args[0] == "--brightnesstest")
            {
                var sb = new System.Text.StringBuilder();
                int b0; string be0;
                bool ok0 = Brightness.TryGet(out b0, out be0);
                sb.AppendLine("初始亮度=" + b0 + "% 后端=" + be0 + " ok=" + ok0);
                if (ok0)
                {
                    int target = b0 <= 90 ? b0 + 5 : b0 - 5;
                    string be1;
                    bool ok1 = Brightness.TrySet(target, out be1);
                    System.Threading.Thread.Sleep(150);
                    int b1; string be2;
                    Brightness.TryGet(out b1, out be2);
                    sb.AppendLine("写入 " + target + "% ok=" + ok1 + " 读回=" + b1 + "%");
                    string be3;
                    Brightness.TrySet(b0, out be3);
                    sb.AppendLine("已还原回 " + b0 + "%");
                }
                System.IO.File.WriteAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "brightnesstest.txt"), sb.ToString());
                Shutdown();
                return;
            }

            if (e.Args.Length > 0 && e.Args[0] == "--audiotest")
            {
                var sb = new System.Text.StringBuilder();
                bool m0, m1, m2;
                float v0;
                bool k0 = Audio.TryGetMute(out m0);
                bool kv = Audio.TryGetVolume(out v0);
                sb.AppendLine("端点: " + Audio.EndpointName());
                sb.AppendLine("初始 静音=" + (k0 ? m0.ToString() : "?") + " 音量=" + (kv ? v0.ToString("0.00") : "?"));

                bool sent = Engine.Run(new ActionSpec { Kind = "keys", Value = "VolumeMute", Display = "静音" });
                System.Threading.Thread.Sleep(400);
                bool k1 = Audio.TryGetMute(out m1);
                sb.AppendLine("发静音键 返回=" + sent + " 之后 静音=" + (k1 ? m1.ToString() : "?"));

                Engine.Run(new ActionSpec { Kind = "keys", Value = "VolumeMute", Display = "静音" });
                System.Threading.Thread.Sleep(400);
                bool k2 = Audio.TryGetMute(out m2);
                sb.AppendLine("再发一次 之后 静音=" + (k2 ? m2.ToString() : "?"));

                if (k0) { Audio.TrySetMute(m0); }
                sb.AppendLine("已还原为 " + m0);

                System.IO.File.WriteAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "audiotest.txt"), sb.ToString());
                Shutdown();
                return;
            }

            var boot = Settings.Load();
            SoundFx.Enabled = boot.SoundFeedback;
            SoundFx.Volume = boot.SoundVolume;
            ClickSound.Enabled = boot.ClickSound;
            SoundFx.Prewarm();      // 把「哒」提前渲好，别等第一次点击时才在钩子线程里合成

            var mw = new MainWindow();
            mw.Show();
            mw.AttachHud();

            if (e.Args.Length > 0 && e.Args[0] == "--rectest")
            {
                mw.Dispatcher.BeginInvoke(new Action(() => mw.OpenRecorderForTest()),
                    System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            }
        }
    }
}
