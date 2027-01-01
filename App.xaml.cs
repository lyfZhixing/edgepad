using System;
using System.Threading;
using System.Windows;

namespace EdgePad
{
    public partial class App : Application
    {
        // 单实例：互斥量只用来回答“是不是已经有实例”；第二次启动通过命名事件叫已有实例把窗口亮出来。
        private const string InstanceMutexName = @"Local\EdgePad.SingleInstance";
        private const string ShowEventName = @"Local\EdgePad.ShowWindow";

        private Mutex _instanceMutex;
        private EventWaitHandle _showEvent;
        private bool _ownsMutex;
        private volatile bool _listening;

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

        private async void RunUpdateCheck()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("更新检查 " + DateTime.Now.ToString("HH:mm:ss"));
            sb.AppendLine("当前版本=" + Updates.CurrentVersionText);
            sb.AppendLine("进程=" + Environment.ProcessPath);
            bool applied = false;
            try
            {
                var info = await Updates.CheckAsync(CancellationToken.None);
                if (info == null)
                {
                    sb.AppendLine("结果=已是最新版本");
                }
                else
                {
                    sb.AppendLine("新版本=" + info.Tag + "（" + info.SizeText + "）");
                    sb.AppendLine("资产=" + info.AssetName);
                    sb.AppendLine("下载地址=" + info.DownloadUrl);
                    sb.AppendLine("SHA256=" + (string.IsNullOrEmpty(info.Sha256) ? "（接口未提供）" : info.Sha256));

                    if (Environment.GetEnvironmentVariable("EDGEPAD_UPDATE_TEST_DOWNLOAD") == "1")
                    {
                        var progress = new Progress<double>(p => { });
                        string path = await Updates.DownloadAsync(info, progress, CancellationToken.None);
                        sb.AppendLine("下载并校验=" + path);
                        if (Environment.GetEnvironmentVariable("EDGEPAD_UPDATE_TEST_APPLY") == "1")
                        {
                            sb.AppendLine("替换并重启");
                            applied = true;
                            Updates.ApplyAndRestart(path);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine("异常：" + ex.GetType().Name + " " + ex.Message);
            }

            try
            {
                System.IO.File.WriteAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "updatetest.txt"), sb.ToString());
            }
            catch { }

            if (applied) Log.Write("== 测试更新：已替换，旧进程退出 ==");
            Shutdown();
        }

        private async void RunVideoTest()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("视频模式自检 " + DateTime.Now.ToString("HH:mm:ss"));
            sb.AppendLine("会话前：" + VideoMode.Probe());
            try
            {
                VideoMode.Set(true);
                sb.AppendLine("视频模式=" + (VideoMode.On ? "开" : "关"));

                bool began = VideoMode.BeginScrub();
                sb.AppendLine("BeginScrub=" + began);
                if (began)
                {
                    VideoMode.Scrub(10);
                    await System.Threading.Tasks.Task.Delay(1800);
                    sb.AppendLine("快进 10s 后：" + VideoMode.Probe());

                    VideoMode.Scrub(-5);
                    await System.Threading.Tasks.Task.Delay(1800);
                    sb.AppendLine("快退 5s 后：" + VideoMode.Probe());
                    VideoMode.EndScrub();
                }

                VideoMode.TogglePlayPause();
                await System.Threading.Tasks.Task.Delay(1500);
                sb.AppendLine("播放暂停后：" + VideoMode.Probe());

                var f = VideoMode.LastFeedback;
                sb.AppendLine("最后反馈：" + (f == null ? "无" : f.Title + " / " + f.Detail));
            }
            catch (Exception ex)
            {
                sb.AppendLine("异常：" + ex.GetType().Name + " " + ex.Message);
            }
            finally
            {
                VideoMode.Set(false);
            }

            try
            {
                System.IO.File.WriteAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "videotest.txt"), sb.ToString());
            }
            catch { }
            Shutdown();
        }

        private void RunProfileTest()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("配置方案自检 " + DateTime.Now.ToString("HH:mm:ss"));
            int pass = 0, fail = 0;
            Action<string, bool, string> check = (name, ok, detail) =>
            {
                if (ok) { pass++; sb.AppendLine("[PASS] " + name); }
                else { fail++; sb.AppendLine("[FAIL] " + name + "  " + detail); }
            };

            try
            {
                var s = Settings.CreateDefault();
                s.Set("L.up", Actions.FromPreset("media.next"));
                s.BandL = 0.18;
                s.Threshold = 120;
                s.Enabled = false;

                var profile = GestureProfile.FromSettings(s, DateTime.UtcNow);
                string json = profile.ToJson();
                var parsed = GestureProfile.Parse(json);
                var target = Settings.CreateDefault();
                parsed.ApplyTo(target);

                check("绑定往返", target.Get("L.up").Value == "MediaNext", target.Get("L.up").Value);
                check("阈值 / 边带往返", target.Threshold == 120 && Math.Abs(target.BandL - 0.18) < 0.0001,
                      target.Threshold + " / " + target.BandL);
                check("总开关往返", target.Enabled == false, target.Enabled.ToString());

                parsed.Threshold = 9999;
                parsed.BandL = -1;
                parsed.ApplyTo(target);
                check("数值越界夹取", target.Threshold == 300 && target.BandL > 0.019 && target.BandL < 0.021,
                      target.Threshold + " / " + target.BandL);

                var extra = GestureProfile.FromSettings(Settings.CreateDefault());
                extra.Bindings["L.up"] = new ActionSpec { Kind = "evil", Value = "x", Display = "坏动作" };
                extra.Bindings["bogus.key"] = Actions.FromPreset("vol.mute");
                var t2 = Settings.CreateDefault();
                extra.ApplyTo(t2);
                check("未知动作被降级", t2.Get("L.up").Kind == "none", t2.Get("L.up").Kind);
                check("未知绑定键被忽略", !t2.Bindings.ContainsKey("bogus.key"), "仍存在");

                bool badJson = false, badApp = false, badKind = false;
                try { GestureProfile.Parse("{"); } catch (ProfileException) { badJson = true; }
                try { GestureProfile.Parse("{\"App\":\"X\",\"Kind\":\"gesture-profile\"}"); } catch (ProfileException) { badApp = true; }
                try { GestureProfile.Parse("{\"App\":\"EdgePad\",\"Kind\":\"other\"}"); } catch (ProfileException) { badKind = true; }
                check("坏文件拒绝", badJson && badApp && badKind,
                      "json=" + badJson + " app=" + badApp + " kind=" + badKind);

                string enc = Secret.Protect("p@ssw0rd");
                check("DPAPI 密码往返", enc.Length > 0 && Secret.Unprotect(enc) == "p@ssw0rd" && enc.IndexOf("p@ssw0rd", StringComparison.Ordinal) < 0,
                      enc);

                var f1 = Settings.CreateDefault().ProfileFingerprint();
                var fs = Settings.CreateDefault();
                fs.Set("L.up", Actions.FromPreset("media.next"));
                var f2 = fs.ProfileFingerprint();
                check("方案指纹随配置变化", f1 != f2, "指纹相同");

                string tmp = System.IO.Path.Combine(AppContext.BaseDirectory,
                    "profiletest-settings-" + Guid.NewGuid().ToString("N") + ".json");
                try
                {
                    var stamp = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
                    var ts = Settings.CreateDefault();
                    ts.SaveWithTimestamp(stamp, tmp);

                    var reloaded = Settings.Load(tmp);
                    check("时间戳随方案保存", Math.Abs((reloaded.ProfileSavedAt - stamp).TotalSeconds) < 2,
                          reloaded.ProfileSavedAt.ToString("o"));

                    reloaded.Save(tmp);
                    check("无改动不改时间戳", Math.Abs((reloaded.ProfileSavedAt - stamp).TotalSeconds) < 2,
                          reloaded.ProfileSavedAt.ToString("o"));

                    reloaded.Set("L.up", Actions.FromPreset("media.next"));
                    reloaded.Save(tmp);
                    check("改配置更新时间戳", reloaded.ProfileSavedAt > stamp,
                          reloaded.ProfileSavedAt.ToString("o"));
                }

                finally
                {
                    try { System.IO.File.Delete(tmp); } catch { }
                }

                var localP = GestureProfile.FromSettings(Settings.CreateDefault());
                localP.Bindings["L.up"] = Actions.FromPreset("media.next");
                var remoteP = GestureProfile.FromSettings(Settings.CreateDefault());
                remoteP.Bindings["R.down"] = Actions.FromPreset("media.prev");
                remoteP.BandL = 0.20;

                int adopted, kept;
                var merged = GestureProfile.Merge(localP, remoteP, out adopted, out kept);
                check("合并采用云端改动",
                      merged.Bindings["R.down"].Value == "MediaPrev" && adopted >= 1,
                      merged.Bindings["R.down"].Value + " adopted=" + adopted);
                check("合并保留本地改动", merged.Bindings["L.up"].Value == "MediaNext",
                      merged.Bindings["L.up"].Value);
                check("合并采用云端参数", Math.Abs(merged.BandL - 0.20) < 1e-6,
                      merged.BandL.ToString());

                var conflict = remoteP.Clone();
                conflict.Bindings["L.up"] = Actions.FromPreset("media.prev");
                int adopted2, kept2;
                var merged2 = GestureProfile.Merge(localP, conflict, out adopted2, out kept2);
                check("合并冲突保留本地",
                      merged2.Bindings["L.up"].Value == "MediaNext" && kept2 == 1,
                      merged2.Bindings["L.up"].Value + " kept=" + kept2);

                check("方案内容比较",
                      GestureProfile.SameContent(localP, localP.Clone())
                      && !GestureProfile.SameContent(localP, remoteP),
                      "SameContent 不正确");
            }
            catch (Exception ex)
            {
                fail++;
                sb.AppendLine("[FAIL] 异常：" + ex);
            }

            sb.AppendLine();
            sb.AppendLine("结果：通过 " + pass + " 项，失败 " + fail + " 项");
            try
            {
                System.IO.File.WriteAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "profiletest.txt"), sb.ToString());
            }
            catch { }
            Shutdown();
        }

        private async void RunWebDavTest(string url, string user, string password)
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("WebDAV 自检 " + DateTime.Now.ToString("HH:mm:ss"));
            sb.AppendLine("URL=" + url);
            try
            {
                string baseUrl = url.TrimEnd('/') + "/";
                string folder = baseUrl + "EdgePad/";
                string file = folder + "profile.json";

                bool created = await WebDav.EnsureCollectionAsync(folder, user, password);
                sb.AppendLine("创建目录=" + (created ? "新建" : "已存在"));

                string content = "{\"hello\":\"edgepad\",\"n\":" + DateTime.Now.Ticks + "}";
                await WebDav.UploadAsync(file, user, password, content);
                sb.AppendLine("上传=OK");

                string back = await WebDav.DownloadAsync(file, user, password);
                sb.AppendLine("下载=" + (back == content ? "一致" : "不一致：" + back));

                bool exists = await WebDav.TestAsync(file, user, password);
                sb.AppendLine("测试连接=OK 文件存在=" + exists);
            }
            catch (Exception ex)
            {
                sb.AppendLine("异常：" + ex.GetType().Name + " " + ex.Message);
            }

            try
            {
                System.IO.File.WriteAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "webdavtest.txt"), sb.ToString());
            }
            catch { }
            Shutdown();
        }

        /// <summary>
        /// 单实例。返回 false 表示已有实例在跑，并且已经把它的窗口叫出来了，当前进程应立即退出。
        /// --relaunch 是自更新后的重启：旧进程还在退出，这里等它把互斥量让出来。
        /// </summary>
        private bool TryEnterSingleInstance()
        {
            bool relaunch = false;
            foreach (var a in Environment.GetCommandLineArgs())
                if (a == "--relaunch") relaunch = true;

            try
            {
                bool created;
                _instanceMutex = new Mutex(true, InstanceMutexName, out created);

                if (!created)
                {
                    if (!relaunch)
                    {
                        SignalExistingInstance();
                        return false;
                    }

                    bool acquired = false;
                    try { acquired = _instanceMutex.WaitOne(TimeSpan.FromSeconds(30)); }
                    catch (AbandonedMutexException) { acquired = true; }

                    if (!acquired)
                    {
                        // 旧进程没在预期时间内退出：可能是卡住了。更新文件已经换好，继续把新版本跑起来。
                        Log.Write("单实例：等待旧进程退出超时，继续启动新版本");
                        return true;
                    }
                }

                _ownsMutex = true;
                _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
                return true;
            }
            catch (Exception ex)
            {
                // 互斥量本身出问题不应该挡住程序启动
                Log.Write("单实例初始化失败，按普通启动继续：" + ex.Message);
                return true;
            }
        }

        private static void SignalExistingInstance()
        {
            try
            {
                using (var ev = EventWaitHandle.OpenExisting(ShowEventName)) ev.Set();
            }
            catch (WaitHandleCannotBeOpenedException) { }
            catch (Exception) { }
        }

        private void StartShowListener()
        {
            _listening = true;
            var thread = new Thread(() =>
            {
                while (_listening)
                {
                    bool signaled;
                    try { signaled = _showEvent.WaitOne(500); }
                    catch (ObjectDisposedException) { break; }
                    catch (Exception) { break; }
                    if (!signaled) continue;

                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        var win = MainWindow as MainWindow;
                        if (win != null) win.ShowFromSecondInstance();
                    }));
                }
            });
            thread.IsBackground = true;
            thread.Name = "EdgePad.SingleInstance";
            thread.Start();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try { CopilotGuard.Stop(); } catch { }
            _listening = false;
            try { if (_showEvent != null) _showEvent.Set(); } catch { }
            if (_ownsMutex && _instanceMutex != null)
            {
                try { _instanceMutex.ReleaseMutex(); } catch { }
            }
            try { if (_showEvent != null) _showEvent.Dispose(); } catch { }
            try { if (_instanceMutex != null) _instanceMutex.Dispose(); } catch { }
            base.OnExit(e);
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            if (e.Args.Length > 0 && e.Args[0] == "--updatecheck")
            {
                RunUpdateCheck();
                return;
            }

            if (e.Args.Length > 0 && e.Args[0] == "--videotest")
            {
                RunVideoTest();
                return;
            }

            if (e.Args.Length > 0 && e.Args[0] == "--profiletest")
            {
                RunProfileTest();
                return;
            }

            if (e.Args.Length > 0 && e.Args[0] == "--webdavtest" && e.Args.Length > 1)
            {
                RunWebDavTest(e.Args[1], e.Args.Length > 2 ? e.Args[2] : "", e.Args.Length > 3 ? e.Args[3] : "");
                return;
            }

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

            if (e.Args.Length >= 3 && e.Args[0] == "--shot")
            {
                string tab = e.Args[1];
                string outPath = e.Args[2];
                var w = new MainWindow();
                w.WindowStartupLocation = WindowStartupLocation.Manual;
                w.Left = -3000; w.Top = -3000;
                w.ShowActivated = false;
                w.ContentRendered += (s, ev) =>
                {
                    w.CaptureTabPng(tab, outPath);
                    w.ForceCloseForShot();
                    Shutdown();
                };
                w.Show();
                return;
            }

            if (e.Args.Length > 0 && e.Args[0] == "--resizebench")
            {
                // 诊断：量化主窗口调整大小每步的界面线程开销（冻结开/关）、单次真实排版耗时与渲染排空耗时
                var w = new MainWindow();
                w.WindowStartupLocation = WindowStartupLocation.Manual;
                w.Left = -3000; w.Top = -3000;
                w.ShowActivated = false;
                w.ContentRendered += (s, ev) =>
                {
                    var sb = new System.Text.StringBuilder();
                    var grid = w.RootGrid;
                    IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle;
                    sb.AppendLine("RenderTier=" + (System.Windows.Media.RenderCapability.Tier >> 16) + " (2=硬件加速)");
                    sb.AppendLine("DpiScale=" + (w.Dispatcher.Invoke(() =>
                        System.Windows.Media.VisualTreeHelper.GetDpi(w).PixelsPerDip)).ToString("0.##"));
                    var sw = System.Diagnostics.Stopwatch.StartNew();

                    // 1) 冻结关：每步 = SetWindowPos 改尺寸 + UpdateLayout 强制排版完成（模拟未优化的逐报文全量排版）
                    grid.Freeze = false;
                    long sum1 = 0, max1 = 0;
                    for (int i = 0; i < 20; i++)
                    {
                        int d = i % 2 == 0 ? -30 : 30;
                        sw.Restart();
                        Native.SetWindowPos(hwnd, IntPtr.Zero, -3000, -3000, 1240 + d, 780 + d, 0x0004 | 0x0010);
                        grid.UpdateLayout();
                        sw.Stop();
                        sum1 += sw.ElapsedMilliseconds;
                        if (sw.ElapsedMilliseconds > max1) max1 = sw.ElapsedMilliseconds;
                    }
                    sb.AppendLine("冻结关 每步均=" + (sum1 / 20.0).ToString("0.0") + "ms 最大=" + max1 + "ms");

                    // 2) 冻结开：先缓存一次排版，再逐步改尺寸（模拟拖动期间的逐报文开销）
                    grid.Freeze = true;
                    grid.InvalidateMeasure(); grid.UpdateLayout();
                    long sum2 = 0, max2 = 0;
                    for (int i = 0; i < 20; i++)
                    {
                        int d = i % 2 == 0 ? -30 : 30;
                        sw.Restart();
                        Native.SetWindowPos(hwnd, IntPtr.Zero, -3000, -3000, 1240 + d, 780 + d, 0x0004 | 0x0010);
                        grid.UpdateLayout();
                        sw.Stop();
                        sum2 += sw.ElapsedMilliseconds;
                        if (sw.ElapsedMilliseconds > max2) max2 = sw.ElapsedMilliseconds;
                    }
                    sb.AppendLine("冻结开 每步均=" + (sum2 / 20.0).ToString("0.0") + "ms 最大=" + max2 + "ms");

                    // 3) 单次真实排版（解冻一次：30fps 内容追赶每步的成本）
                    grid.Freeze = false;
                    long sum3 = 0, max3 = 0;
                    for (int i = 0; i < 6; i++)
                    {
                        Native.SetWindowPos(hwnd, IntPtr.Zero, -3000, -3000, 1240 + i * 4, 780 + i * 4, 0x0004 | 0x0010);
                        sw.Restart();
                        grid.InvalidateMeasure();
                        grid.UpdateLayout();
                        sw.Stop();
                        sum3 += sw.ElapsedMilliseconds;
                        if (sw.ElapsedMilliseconds > max3) max3 = sw.ElapsedMilliseconds;
                    }
                    sb.AppendLine("真实排版 均值=" + (sum3 / 6.0).ToString("0.0") + "ms 最大=" + max3 + "ms");

                    // 4) 渲染排空：排版完投递一次 ApplicationIdle（排空 Render 优先级工作项）
                    sw.Restart();
                    w.Dispatcher.Invoke(new Action(() => { }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    sw.Stop();
                    sb.AppendLine("渲染排空(ApplicationIdle)≈" + sw.ElapsedMilliseconds + "ms");

                    System.IO.File.WriteAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "resizebench.txt"), sb.ToString());
                    w.ForceCloseForShot();
                    Shutdown();
                };
                w.Show();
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

            if (!TryEnterSingleInstance())
            {
                Shutdown();
                return;
            }

            // 已记住管理员模式：普通权限手动启动时自动尝试提权一次（带 --admin-attempt 防止 UAC 被拒后循环拉起）
            try
            {
                bool trayArg = false, adminAttempt = false;
                foreach (var a in e.Args)
                {
                    if (a == "--tray") trayArg = true;
                    if (a == "--admin-attempt") adminAttempt = true;
                }
                var bootPrefs = Settings.Load();
                if (bootPrefs.RunAsAdministrator && !Tray.IsAdministrator() && !trayArg && !adminAttempt)
                {
                    string exe = Autostart.ExePath;
                    if (!string.IsNullOrEmpty(exe))
                    {
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                        {
                            FileName = exe,
                            Arguments = "--relaunch --admin-attempt",
                            UseShellExecute = true,
                            Verb = "runas"
                        });
                        Shutdown();
                        return;
                    }
                }
            }
            catch
            {
                // 用户取消 UAC 或提权失败：按普通权限继续启动
            }

            StartShowListener();
            var cleanup = new Thread(Updates.CleanUp) { IsBackground = true, Name = "EdgePad.UpdateCleanup" };
            cleanup.Start();

            var boot = Settings.Load();
            SoundFx.Enabled = true;                 // 音频后端常开；「声音反馈」开关在 Engine.Fire 里逐动作判断
            SoundFx.Volume = boot.SoundVolume;
            ClickSound.Enabled = boot.ClickSound;   // 触摸板点击「哒」声有自己独立的开关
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
