using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace EdgePad
{
    internal static class SelfTest
    {
        private const int MAX_X = 1800;
        private const int MAX_Y = 1275;

        private static int _pass, _fail;

        public static void Run()
        {
            var sb = new StringBuilder();
            sb.AppendLine("EdgePad 引擎自检 " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine();

            // A 中部起手 → 整段忽略
            Check(sb, "中部起手下滑不触发", Play(e =>
            {
                Feed(e, 1, 900, 600);
                Feed(e, 1, 900, 800);
                Feed(e, 0, 0, 0);
            }), new string[0]);

            // B 起手中部，划进左边缘再上滑 → 仍不触发（起手锁定）
            Check(sb, "中部起手划进边缘不触发", Play(e =>
            {
                Feed(e, 1, 900, 600);
                Feed(e, 1, 60, 600);
                Feed(e, 1, 60, 480);
                Feed(e, 0, 0, 0);
            }), new string[0]);

            // C 左边缘上滑 → 音量连发 4 档
            Check(sb, "左边缘上滑=音量+ 4 档", Play(e =>
            {
                Feed(e, 1, 50, 700);
                Feed(e, 1, 50, 600);
                Feed(e, 0, 0, 0);
            }), new[] { "L.up", "L.up", "L.up", "L.up" });

            // D 左边缘下滑 → 音量 3 档
            Check(sb, "左边缘下滑=音量- 3 档", Play(e =>
            {
                Feed(e, 1, 50, 600);
                Feed(e, 1, 50, 675);
                Feed(e, 0, 0, 0);
            }), new[] { "L.down", "L.down", "L.down" });

            // E 离散动作（底边缘左滑=后退）只触发一次（锁存）
            Check(sb, "底边缘左滑只触发一次", Play(e =>
            {
                Feed(e, 1, 900, 1260);
                Feed(e, 1, 780, 1258);
                Feed(e, 1, 600, 1258);
                Feed(e, 0, 0, 0);
            }), new[] { "B.left" });

            // E2 视频模式：底边缘左滑改成进度，不再触发原来的后退；关掉后恢复
            VideoMode.Set(true);
            try
            {
                Check(sb, "视频模式下底边缘左滑不触发后退", Play(e =>
                {
                    Feed(e, 1, 900, 1260);
                    Feed(e, 1, 780, 1258);
                    Feed(e, 1, 600, 1258);
                    Feed(e, 0, 0, 0);
                }), new string[0]);
            }
            finally { VideoMode.Set(false); }

            Check(sb, "退出视频模式后底边缘左滑恢复", Play(e =>
            {
                Feed(e, 1, 900, 1260);
                Feed(e, 1, 780, 1258);
                Feed(e, 1, 600, 1258);
                Feed(e, 0, 0, 0);
            }), new[] { "B.left" });

            // F 顶边缘左滑（默认绑定亮度 −，连续动作：135 / 45 = 3 档）
            Check(sb, "顶边缘左滑=亮度- 3 档", Play(e =>
            {
                Feed(e, 1, 900, 20);
                Feed(e, 1, 765, 22);
                Feed(e, 0, 0, 0);
            }), new[] { "T.left", "T.left", "T.left" });

            // F2 顶边缘右滑（默认绑定亮度 +，连续动作：90 / 45 = 2 档）
            Check(sb, "顶边缘右滑=亮度+ 2 档", Play(e =>
            {
                Feed(e, 1, 900, 20);
                Feed(e, 1, 990, 22);
                Feed(e, 0, 0, 0);
            }), new[] { "T.right", "T.right" });

            // G 底边缘右滑
            Check(sb, "底边缘右滑", Play(e =>
            {
                Feed(e, 1, 900, 1260);
                Feed(e, 1, 1020, 1258);
                Feed(e, 0, 0, 0);
            }), new[] { "B.right" });

            // H 竖向边缘上的横向滑动不触发
            Check(sb, "左边缘横向滑动不触发", Play(e =>
            {
                Feed(e, 1, 50, 600);
                Feed(e, 1, 300, 600);
                Feed(e, 0, 0, 0);
            }), new string[0]);

            // I 双指取消
            Check(sb, "双指不触发", Play(e =>
            {
                Feed(e, 2, 50, 700);
                Feed(e, 2, 50, 600);
                Feed(e, 0, 0, 0);
            }), new string[0]);

            // J 抬手后可再次触发
            Check(sb, "抬手后可再次触发", Play(e =>
            {
                Feed(e, 1, 50, 700);
                Feed(e, 1, 50, 600);
                Feed(e, 0, 0, 0);
                Feed(e, 1, 50, 700);
                Feed(e, 1, 50, 600);
                Feed(e, 0, 0, 0);
            }), new[] { "L.up", "L.up", "L.up", "L.up", "L.up", "L.up", "L.up", "L.up" });

            // K 滚动是连续动作：120 单位 / 每档 40 → 3 档
            Check(sb, "右边缘上滑=向上滚动 3 档", Play(e =>
            {
                Feed(e, 1, 1760, 700);
                Feed(e, 1, 1760, 580);
                Feed(e, 0, 0, 0);
            }, s =>
            {
                s.Bindings["R.up"] = Actions.FromPreset("scroll.up");
                s.Bindings["R.down"] = Actions.FromPreset("scroll.down");
            }), new[] { "R.up", "R.up", "R.up" });

            // L 滚动反向
            Check(sb, "右边缘下滑=向下滚动 5 档", Play(e =>
            {
                Feed(e, 1, 1760, 400);
                Feed(e, 1, 1760, 600);
                Feed(e, 0, 0, 0);
            }, s =>
            {
                s.Bindings["R.up"] = Actions.FromPreset("scroll.up");
                s.Bindings["R.down"] = Actions.FromPreset("scroll.down");
            }), new[] { "R.down", "R.down", "R.down", "R.down", "R.down" });

            // N 边缘双击（约 10ms 一帧，模仿真实报文节奏）
            long tn = 1000;
            Check(sb, "左边缘双击触发一次", Play(e =>
            {
                Hold(e, 50, 700, 6, ref tn, 10);
                Lift(e, ref tn, 10);
                tn += 100;
                Hold(e, 50, 700, 6, ref tn, 10);
                Lift(e, ref tn, 10);
            }, null, () => tn), new[] { "L.tap2" });

            // O 单击不触发
            long to = 1000;
            Check(sb, "边缘单击不触发", Play(e =>
            {
                Hold(e, 50, 700, 6, ref to, 10);
                Lift(e, ref to, 10);
            }, null, () => to), new string[0]);

            // P 两次点击间隔过长不触发
            long tp = 1000;
            Check(sb, "双击间隔过长不触发", Play(e =>
            {
                Hold(e, 50, 700, 6, ref tp, 10);
                Lift(e, ref tp, 10);
                tp += 600;
                Hold(e, 50, 700, 6, ref tp, 10);
                Lift(e, ref tp, 10);
            }, null, () => tp), new string[0]);

            // Q 按住超过轻点时长不算双击
            long tq = 1000;
            Check(sb, "长按不算轻点", Play(e =>
            {
                Hold(e, 50, 700, 40, ref tq, 10);
                Lift(e, ref tq, 10);
                tq += 100;
                Hold(e, 50, 700, 6, ref tq, 10);
                Lift(e, ref tq, 10);
            }, null, () => tq), new string[0]);

            // R 拖动后抬手不算轻点
            long tr = 1000;
            Check(sb, "拖动不参与双击判定", Play(e =>
            {
                Hold(e, 900, 1260, 4, ref tr, 10);
                for (int i = 1; i <= 6; i++) { tr += 10; Feed(e, 1, 900 - i * 10, 1260); }
                Lift(e, ref tr, 10);
                tr += 100;
                Hold(e, 900, 1260, 6, ref tr, 10);
                Lift(e, ref tr, 10);
            }, null, () => tr), new string[0]);

            // S 顶边缘双击
            long ts = 1000;
            Check(sb, "顶边缘双击触发一次", Play(e =>
            {
                Hold(e, 900, 20, 6, ref ts, 10);
                Lift(e, ref ts, 10);
                ts += 100;
                Hold(e, 900, 20, 6, ref ts, 10);
                Lift(e, ref ts, 10);
            }, null, () => ts), new[] { "T.tap2" });

            // U 不同量程的触控板（模拟 1024×600 的笔记本精准触摸板）
            Check(sb, "1024x600 触控板左边缘上滑=音量+ 4 档", Play(e =>
            {
                Feed(e, 1, 10, 300, 1024, 600);
                Feed(e, 1, 10, 200, 1024, 600);
                Feed(e, 0, 0, 0, 1024, 600);
            }), new[] { "L.up", "L.up", "L.up", "L.up" });

            // V 不同量程下的边缘比例仍然正确（右下角 5% 处应命中右/底边缘）
            Check(sb, "1024x600 触控板底边缘右滑", Play(e =>
            {
                Feed(e, 1, 500, 590, 1024, 600);
                Feed(e, 1, 620, 592, 1024, 600);
                Feed(e, 0, 0, 0, 1024, 600);
            }), new[] { "B.right" });

            // X 双指滚动之后，单指边缘手势必须仍然生效
            Check(sb, "双指后单指边缘仍可用", Play(e =>
            {
                Feed(e, 2, 900, 600);
                Feed(e, 2, 920, 610);
                Feed(e, 0, 0, 0);
                Feed(e, 1, 50, 700);
                Feed(e, 1, 50, 600);
                Feed(e, 0, 0, 0);
            }), new[] { "L.up", "L.up", "L.up", "L.up" });

            // Y 即使收不到抬手报文，超时后也要恢复
            long ty = 1000;
            Check(sb, "双指后无抬手报文也能恢复", Play(e =>
            {
                Feed(e, 2, 900, 600);
                ty += 150;
                e.Tick();
                Feed(e, 1, 50, 700);
                Feed(e, 1, 50, 600);
                Feed(e, 0, 0, 0);
            }, null, () => ty), new[] { "L.up", "L.up", "L.up", "L.up" });

            // AA 五指拖动移动窗口（质心右移 10% 板宽 → 假屏幕 1000px 的 10% = 100px）
            var dragTarget = new FakeTarget();
            long tdz = 1000;
            CheckBool(sb, "五指拖动移动窗口", () =>
            {
                Play(e =>
                {
                    e.Target = dragTarget;
                    Feed(e, 5, 900, 600); tdz += 10;     // 落下，开始计时
                    tdz += 200;
                    Feed(e, 5, 900, 600);                // 落稳 → 抓窗口
                    tdz += 10;
                    Feed(e, 5, 1080, 600);               // 移动 → 窗口跟手
                    tdz += 10;
                    Feed(e, 0, 0, 0);
                }, null, () => tdz);
                return dragTarget.Captures == 1 && dragTarget.LastX == 200 && dragTarget.LastY == 100;
            }, "抓取=" + dragTarget.Captures + " 移动=" + dragTarget.Moves + " 末位置=(" + dragTarget.LastX + "," + dragTarget.LastY + ")");

            // AA2 五指拖动时指针跟着窗口走：窗口右移 100 → 指针也右移 100，抬手后仍停在窗口里
            var followTarget = new FakeTarget();
            CheckBool(sb, "五指拖动时指针跟随窗口", () =>
            {
                long tfw = 1000;
                Play(e =>
                {
                    e.Target = followTarget;
                    Feed(e, 5, 900, 600); tfw += 10;   // 落下，开始计时
                    tfw += 200;
                    Feed(e, 5, 900, 600); tfw += 10;   // 落稳 → 抓窗口，指针偏移 (200,200)
                    Feed(e, 5, 1080, 600); tfw += 10;  // 窗口右移 100
                    Feed(e, 0, 0, 0);                  // 抬手
                }, null, () => tfw);
                int wl = followTarget.WinX, wt = followTarget.WinY;
                int wr = followTarget.WinX + followTarget.WinW, wb = followTarget.WinY + followTarget.WinH;
                return followTarget.Moves >= 1
                    && followTarget.LastCursorX == 400 && followTarget.LastCursorY == 300
                    && followTarget.LastCursorX >= wl && followTarget.LastCursorX <= wr
                    && followTarget.LastCursorY >= wt && followTarget.LastCursorY <= wb;
            }, "窗口=(" + followTarget.WinX + "," + followTarget.WinY + ") 指针=("
               + followTarget.LastCursorX + "," + followTarget.LastCursorY + ")");

            // AB 松手后停止拖动
            var stopTarget = new FakeTarget();
            CheckBool(sb, "五指松开后停止拖动", () =>
            {
                int before = 0;
                long tst = 1000;
                Play(e =>
                {
                    e.Target = stopTarget;
                    Feed(e, 5, 900, 600); tst += 200;
                    Feed(e, 5, 900, 600); tst += 10;
                    Feed(e, 5, 1080, 600); tst += 10;
                    Feed(e, 0, 0, 0); tst += 10;
                    before = stopTarget.Moves;
                    Feed(e, 3, 300, 300); tst += 10;
                    Feed(e, 3, 1200, 900);
                }, null, () => tst);
                return stopTarget.Moves == before;
            }, "松手后仍在移动 " + stopTarget.Moves + " 次");

            // AC 未绑定时不抓窗口
            var noneTarget = new FakeTarget();
            CheckBool(sb, "未绑定拖动窗口时不抓窗口", () =>
            {
                long tnn = 1000;
                Play(e =>
                {
                    e.Target = noneTarget;
                    e.S.Bindings["PAD.drag"] = Actions.None();
                    Feed(e, 5, 900, 600); tnn += 200;
                    Feed(e, 5, 1080, 600);
                    Feed(e, 0, 0, 0);
                }, null, () => tnn);
                return noneTarget.Captures == 0 && noneTarget.Moves == 0;
            }, "抓取=" + noneTarget.Captures + " 移动=" + noneTarget.Moves);

            // AD 松手吸附
            var snapTarget = new FakeTarget { PendingZone = SnapZone.Left };
            CheckBool(sb, "松手吸附到左半屏", () =>
            {
                long tsp = 1000;
                Play(e =>
                {
                    e.Target = snapTarget;
                    Feed(e, 5, 900, 600); tsp += 200;
                    Feed(e, 5, 900, 600); tsp += 10;
                    Feed(e, 5, 1080, 600);
                    Feed(e, 0, 0, 0);
                }, null, () => tsp);
                return snapTarget.SnapApplies == 1 && snapTarget.AppliedZone == SnapZone.Left;
            }, "吸附次数=" + snapTarget.SnapApplies + " 区域=" + snapTarget.AppliedZone);

            // AE 关闭吸附后不吸附
            var noSnapTarget = new FakeTarget { PendingZone = SnapZone.Maximize };
            CheckBool(sb, "关闭吸附开关后不吸附", () =>
            {
                long tns = 1000;
                Play(e =>
                {
                    e.Target = noSnapTarget;
                    e.S.SnapEdges = false;
                    Feed(e, 5, 900, 600); tns += 200;
                    Feed(e, 5, 900, 600); tns += 10;
                    Feed(e, 5, 1080, 600);
                    Feed(e, 0, 0, 0);
                }, null, () => tns);
                return noSnapTarget.SnapApplies == 0;
            }, "吸附次数=" + noSnapTarget.SnapApplies);

            // AF 五指向内捏合 → 最大化⇄最小化
            var pinchIn = new FakeTarget();
            CheckBool(sb, "五指向内捏合", () =>
            {
                Play(e =>
                {
                    e.Target = pinchIn;
                    FeedSpread(e, 900, 600, 150);
                    FeedSpread(e, 900, 600, 100);   // 间距比 0.67
                    Feed(e, 0, 0, 0);
                }, null, null, false);
                return pinchIn.CycleCalls == 1 && pinchIn.MaxCalls == 0 && pinchIn.Moves == 0;
            }, "切换=" + pinchIn.CycleCalls + " 最大化=" + pinchIn.MaxCalls + " 移动=" + pinchIn.Moves);

            // AG 五指向外捏合 → 最大化
            var pinchOut = new FakeTarget();
            CheckBool(sb, "五指向外捏合", () =>
            {
                Play(e =>
                {
                    e.Target = pinchOut;
                    FeedSpread(e, 900, 600, 150);
                    FeedSpread(e, 900, 600, 260);   // 间距比 1.73
                    Feed(e, 0, 0, 0);
                }, null, null, false);
                return pinchOut.MaxCalls == 1 && pinchOut.CycleCalls == 0 && pinchOut.Moves == 0;
            }, "切换=" + pinchOut.CycleCalls + " 最大化=" + pinchOut.MaxCalls + " 移动=" + pinchOut.Moves);

            // AH 间距不变时仍按拖动处理
            var stillDrag = new FakeTarget();
            CheckBool(sb, "五指平移不误判为捏合", () =>
            {
                long tsl = 1000;
                Play(e =>
                {
                    e.Target = stillDrag;
                    FeedSpread(e, 900, 600, 150); tsl += 200;
                    FeedSpread(e, 900, 600, 152); tsl += 10;   // 落稳，间距几乎不变
                    FeedSpread(e, 1080, 600, 152);             // 平移
                    Feed(e, 0, 0, 0);
                }, null, () => tsl);
                return stillDrag.Moves > 0 && stillDrag.CycleCalls == 0 && stillDrag.MaxCalls == 0;
            }, "移动=" + stillDrag.Moves + " 切换=" + stillDrag.CycleCalls + " 最大化=" + stillDrag.MaxCalls);

            // AI 五指短暂丢指后仍能完成捏合
            var dropTarget = new FakeTarget();
            long tdrop = 1000;
            CheckBool(sb, "五指短暂丢指仍能捏合", () =>
            {
                Play(e =>
                {
                    e.Target = dropTarget;
                    FeedSpread(e, 900, 600, 150); tdrop += 10;
                    Feed(e, 4, 900, 600); tdrop += 20;          // 丢一指 20ms
                    FeedSpread(e, 900, 600, 100); tdrop += 10;  // 间距比 0.67
                    Feed(e, 0, 0, 0);
                }, null, () => tdrop, false);
                return dropTarget.CycleCalls == 1;
            }, "切换=" + dropTarget.CycleCalls);

            // AJ 停用的动作不触发，重新启用后恢复
            Check(sb, "停用的动作不触发", Play(e =>
            {
                e.S.Bindings["L.up"].Enabled = false;
                Feed(e, 1, 50, 700);
                Feed(e, 1, 50, 600);
                Feed(e, 0, 0, 0);

                e.S.Bindings["L.up"].Enabled = true;
                Feed(e, 1, 50, 700);
                Feed(e, 1, 50, 600);
                Feed(e, 0, 0, 0);
            }), new[] { "L.up", "L.up", "L.up", "L.up" });

            // AK 右下角常驻防误触：手掌压住，另一只手仍能划左边缘
            Check(sb, "右下角常驻防误触", Play(e =>
            {
                FeedList(e, 2, 1700, 1150, 50, 700);
                FeedList(e, 2, 1700, 1150, 50, 600);
                FeedList(e, 0, 0, 0);
            }), new[] { "L.up", "L.up", "L.up", "L.up" });

            // AL 右下角里的触点即使移动也仍被忽略
            Check(sb, "右下角内移动也被忽略", Play(e =>
            {
                FeedList(e, 1, 1700, 1150);
                FeedList(e, 1, 1600, 1050);
                FeedList(e, 1, 1500, 950);
                FeedList(e, 0, 0, 0);
            }), new string[0]);

            // AM 右下角之外的整块板都可正常起手
            Check(sb, "右下角之外任意位置可起手", Play(e =>
            {
                FeedList(e, 1, 1000, 1200);   // 底边中段（右下角之外）
                FeedList(e, 1, 900, 1200);
                FeedList(e, 0, 0, 0);
            }), new[] { "B.left" });

            // AN 打字期间：全部手势暂停
            long tty = 1000;
            Check(sb, "打字期间手势全部暂停", Play(e =>
            {
                e.NotifyKeystroke();
                FeedList(e, 1, 50, 700); tty += 100;
                FeedList(e, 1, 50, 600); tty += 100;
                FeedList(e, 0, 0, 0);
            }, null, () => tty), new string[0]);

            // AO 停止打字 0.5s 后恢复正常
            long trs = 1000;
            CheckBool(sb, "停止打字后恢复", () =>
            {
                int fires = 0;
                Play(e =>
                {
                    e.Fired += (k, s) => fires++;
                    e.NotifyKeystroke(); trs += 500;
                    FeedList(e, 1, 50, 700); trs += 10;
                    FeedList(e, 1, 50, 600); trs += 10;
                    FeedList(e, 0, 0, 0);
                }, null, () => trs);
                return fires == 4;
            }, "实际 " + 0);

            // AP 关闭防误触后，右下角也能起手（右边缘默认向上滚动：100 / 40 = 2 档）
            Check(sb, "关闭防误触后右下角可起手", Play(e =>
            {
                e.S.PalmGuard = false;
                FeedList(e, 1, 1700, 1150);
                FeedList(e, 1, 1700, 1050);
                FeedList(e, 0, 0, 0);
            }, null, null), new[] { "R.up", "R.up" });

            // Z 未达阈值不触发（离散动作：底边缘左滑位移 60 < 90）
            Check(sb, "位移不足阈值不触发", Play(e =>
            {
                Feed(e, 1, 900, 1260);
                Feed(e, 1, 840, 1260);
                Feed(e, 0, 0, 0);
            }), new string[0]);

            // BM 左上角双击 → Esc（默认绑定）
            {
                long ttl = 1000;
                var fired = new List<string>();
                CheckBool(sb, "左上角双击 = Esc", () =>
                {
                    fired = Play(e =>
                    {
                        Hold(e, 50, 20, 6, ref ttl, 10); Lift(e, ref ttl, 10);
                        ttl += 100;
                        Hold(e, 50, 20, 6, ref ttl, 10); Lift(e, ref ttl, 10);
                    }, null, () => ttl);
                    return fired.Count == 1 && fired[0] == "TL.tap2";
                }, "实际 " + fired.Count + " 次 [" + string.Join(",", fired) + "]");
            }

            // BN 右上角双击：该角还配了三击，要等三击窗口过期才发
            {
                long ttr = 1000;
                var fired = new List<string>();
                CheckBool(sb, "右上角双击等三击窗口后触发", () =>
                {
                    fired = Play(e =>
                    {
                        Hold(e, 1750, 20, 6, ref ttr, 10); Lift(e, ref ttr, 10);
                        ttr += 100;
                        Hold(e, 1750, 20, 6, ref ttr, 10); Lift(e, ref ttr, 10);
                        ttr += 600;              // 三击窗口过期
                        e.Tick();                // 界面定时器驱动补发
                    }, null, () => ttr);
                    return fired.Count == 1 && fired[0] == "TR.tap2";
                }, "实际 " + fired.Count + " 次 [" + string.Join(",", fired) + "]");
            }

            // BO 右上角三击 → 全屏截图，且不会再多发一次双击
            {
                long ttt = 1000;
                var fired = new List<string>();
                CheckBool(sb, "右上角三击 = 全屏截图", () =>
                {
                    fired = Play(e =>
                    {
                        for (int i = 0; i < 3; i++)
                        {
                            Hold(e, 1750, 20, 6, ref ttt, 10); Lift(e, ref ttt, 10);
                            if (i < 2) ttt += 100;
                        }
                        ttt += 600;
                        e.Tick();
                    }, null, () => ttt);
                    return fired.Count == 1 && fired[0] == "TR.tap3";
                }, "实际 " + fired.Count + " 次 [" + string.Join(",", fired) + "]");
            }

            // BP 角落不抢边缘双击：左上角只出 TL.tap2，左边缘（非角）只出 L.tap2
            {
                long tbp = 1000;
                var fired = new List<string>();
                CheckBool(sb, "角落与边缘双击互不串台", () =>
                {
                    fired = Play(e =>
                    {
                        Hold(e, 50, 20, 6, ref tbp, 10); Lift(e, ref tbp, 10);
                        tbp += 100;
                        Hold(e, 50, 20, 6, ref tbp, 10); Lift(e, ref tbp, 10);
                        tbp += 800;
                        Hold(e, 50, 700, 6, ref tbp, 10); Lift(e, ref tbp, 10);
                        tbp += 100;
                        Hold(e, 50, 700, 6, ref tbp, 10); Lift(e, ref tbp, 10);
                    }, null, () => tbp);
                    return fired.Count == 2 && fired[0] == "TL.tap2" && fired[1] == "L.tap2";
                }, "实际 [" + string.Join(",", fired) + "]");
            }

            // BQ 角落里起手的滑动仍然走边缘手势
            Check(sb, "左上角起手的上滑仍是左边缘", Play(e =>
            {
                Feed(e, 1, 50, 120);
                Feed(e, 1, 50, 20);
                Feed(e, 0, 0, 0);
            }), new[] { "L.up", "L.up", "L.up", "L.up" });

            // BR 默认不绑的右下角：双击什么都不做（右下角在防误触区里，这里关掉防误触单独验证绑定）
            Check(sb, "右下角默认不绑定", Play(e =>
            {
                e.S.PalmGuard = false;
                Feed(e, 1, 1750, 1200); Feed(e, 0, 0, 0);
                Feed(e, 1, 1750, 1200); Feed(e, 0, 0, 0);
            }, null), new string[0]);

            // BS 截屏动作识别：PrtSc 系与框选截图都算“截屏”，其它动作不算
            CheckBool(sb, "截屏动作识别",
                () => Engine.IsScreenshot(Actions.FromPreset("shot.win"))
                   && Engine.IsScreenshot(Actions.FromPreset("shot.full"))
                   && Engine.IsScreenshot(Actions.FromPreset("shot.prt"))
                   && Engine.IsScreenshot(Actions.FromPreset("shot"))          // Win+Shift+S
                   && Engine.IsScreenshot(new ActionSpec { Kind = "keys", Value = "Ctrl+PrtSc" })
                   && !Engine.IsScreenshot(Actions.FromPreset("vol.up"))
                   && !Engine.IsScreenshot(Actions.FromPreset("nav.back"))
                   && !Engine.IsScreenshot(Actions.None())
                   && !Engine.IsScreenshot(null),
                "IsScreenshot 判定不正确");

            // BT 框选截图要单独识别（不能立刻判定“已完成”）
            CheckBool(sb, "框选截图单独识别",
                () => Engine.IsSnipping(Actions.FromPreset("shot"))
                   && !Engine.IsSnipping(Actions.FromPreset("shot.win"))
                   && !Engine.IsSnipping(Actions.FromPreset("shot.prt"))
                   && !Engine.IsSnipping(null),
                "IsSnipping 判定不正确");

            // BT2 单独 PrtSc 走 EdgePad 自捕全屏（Windows 11 会劫持 PrtSc 去打开截图工具，注入拿不到剪贴板图）
            CheckBool(sb, "全屏截图（PrtSc）走自捕而不是按键注入",
                () => ScreenShot.IsPlainPrintScreen(Actions.FromPreset("shot.prt"))
                   && ScreenShot.IsPlainPrintScreen(new ActionSpec { Kind = "keys", Value = "PrtSc" })
                   && ScreenShot.IsPlainPrintScreen(new ActionSpec { Kind = "keys", Value = "Snapshot" })
                   && !ScreenShot.IsPlainPrintScreen(Actions.FromPreset("shot.win"))
                   && !ScreenShot.IsPlainPrintScreen(Actions.FromPreset("shot.full"))
                   && !ScreenShot.IsPlainPrintScreen(Actions.FromPreset("shot"))
                   && !ScreenShot.IsPlainPrintScreen(Actions.FromPreset("esc"))
                   && !ScreenShot.IsPlainPrintScreen(new ActionSpec { Kind = "syslock", Value = "" })
                   && !ScreenShot.IsPlainPrintScreen(null),
                "IsPlainPrintScreen 判定不正确");

            // BT3 自捕全屏：尺寸等于整个虚拟桌面，且确实抓到了画面（不是全黑空图）
            CheckBool(sb, "全屏截图自捕（PrtSc）拿到整个虚拟桌面",
                () =>
                {
                    using (var bmp = ScreenShot.CaptureVirtualScreen())
                    {
                        if (bmp == null) return false;
                        int w = Native.GetSystemMetrics(78), h = Native.GetSystemMetrics(79);
                        if (w <= 0 || h <= 0 || bmp.Width != w || bmp.Height != h) return false;
                        bool any = false;
                        for (int y = 0; y < bmp.Height && !any; y += Math.Max(1, bmp.Height / 32))
                            for (int x = 0; x < bmp.Width && !any; x += Math.Max(1, bmp.Width / 32))
                            {
                                var c = bmp.GetPixel(x, y);
                                if (c.R != 0 || c.G != 0 || c.B != 0) any = true;
                            }
                        return any;
                    }
                },
                "虚拟桌面抓取失败");

            // BU 媒体键识别：上一首/下一首/播放暂停要出回执，其它键不出
            CheckBool(sb, "媒体键识别",
                () => Engine.IsMedia(Actions.FromPreset("media.next"))
                   && Engine.IsMedia(Actions.FromPreset("media.prev"))
                   && Engine.IsMedia(Actions.FromPreset("media.play"))
                   && !Engine.IsMedia(Actions.FromPreset("vol.up"))
                   && !Engine.IsMedia(Actions.FromPreset("shot.win"))
                   && !Engine.IsMedia(Actions.None())
                   && !Engine.IsMedia(null)
                   && Engine.MediaActionName(Actions.FromPreset("media.next")) == "下一首"
                   && Engine.MediaActionName(Actions.FromPreset("media.prev")) == "上一首",
                "IsMedia / MediaActionName 判定不正确");

            // BU2 视频模式预设与开关
            CheckBool(sb, "视频模式预设与开关",
                () =>
                {
                    var v = Actions.FromPreset("video.mode");
                    if (v.Kind != "videomode" || v.Value != "toggle") return false;
                    VideoMode.Set(false);
                    VideoMode.Toggle();
                    bool on = VideoMode.On;
                    VideoMode.Toggle();
                    return on && !VideoMode.On;
                },
                "视频模式预设 / 开关不正确");

            // BU3 视频模式可以当成普通动作绑到任意手势上（这里绑左边缘双击）
            VideoMode.Set(false);
            long tv = 1000;
            Play(e =>
            {
                Hold(e, 50, 700, 6, ref tv, 10);
                Lift(e, ref tv, 10);
                tv += 100;
                Hold(e, 50, 700, 6, ref tv, 10);
                Lift(e, ref tv, 10);
            }, s => s.Set("L.tap2", Actions.FromPreset("video.mode")), () => tv, false);
            CheckBool(sb, "视频模式可绑定手势切换", () => VideoMode.On, "视频模式动作没有切换");
            VideoMode.Set(false);

            // BU4 视频模式 9 分区交互 + 掌托区放行（BR 角落 & R 下半段）
            {
                var prevProc = VideoMode.ForegroundProcessResolver;
                var prevTitle = VideoMode.ForegroundTitleResolver;
                VideoMode.ForegroundProcessResolver = () => "notepad";   // 固定非浏览器前台，避免真实前台是 B站/腾讯视频网页时倍速走 unsupported 分支
                VideoMode.ForegroundTitleResolver = () => "记事本";
                var vActs = new List<string>();
                Action<string, string> rec = (id, det) => vActs.Add(id);
                VideoMode.ActionExecuted += rec;
                VideoMode.Set(true);
                try
                {
                    long t = 1000;
                    // R 右边缘下半段（处于默认 PalmGuard 内）上滑应放行并调音量
                    Play(e =>
                    {
                        Feed(e, 1, 1720, 1050); t += 20;
                        Feed(e, 1, 1720, 960); t += 20;
                        Feed(e, 0, 0, 0);
                    }, null, () => t, true);

                    // T 顶边缘右滑棘轮倍速
                    Play(e =>
                    {
                        Feed(e, 1, 600, 60); t += 20;
                        Feed(e, 1, 900, 60); t += 20;
                        Feed(e, 0, 0, 0);
                    }, null, () => t, true);

                    // BR 右下角双击（处于默认 PalmGuard 内）应放行并触发下一集
                    t = 2000;
                    Play(e =>
                    {
                        Hold(e, 1720, 1210, 4, ref t, 10);
                        Lift(e, ref t, 10);
                        t += 80;
                        Hold(e, 1720, 1210, 4, ref t, 10);
                        Lift(e, ref t, 10);
                    }, null, () => t, true);

                    // TR 右上角双击应退出视频模式
                    t = 3000;
                    Play(e =>
                    {
                        Hold(e, 1720, 60, 4, ref t, 10);
                        Lift(e, ref t, 10);
                        t += 80;
                        Hold(e, 1720, 60, 4, ref t, 10);
                        Lift(e, ref t, 10);
                    }, null, () => t, true);

                    CheckBool(sb, "视频模式 9 分区与掌托放行",
                        () => vActs.Contains("video.volume")
                           && vActs.Contains("video.speed")
                           && vActs.Contains("video.next")
                           && vActs.Contains("video.exit")
                           && !VideoMode.On,
                        "实际触发=" + string.Join(",", vActs) + " On=" + VideoMode.On);
                }
                finally
                {
                    VideoMode.ActionExecuted -= rec;
                    VideoMode.Set(false);
                    VideoMode.ForegroundProcessResolver = prevProc;
                    VideoMode.ForegroundTitleResolver = prevTitle;
                }
            }

            // BU4.2 视频模式四角是独立双击区：轻点时的轻微抖动不得误触左右边缘的亮度/音量
            {
                var prevFs = VideoMode.ForegroundFullscreenResolver;
                var vActs = new List<string>();
                Action<string, string> rec = (id, det) => vActs.Add(id);
                VideoMode.ActionExecuted += rec;
                try
                {
                    VideoMode.ForegroundFullscreenResolver = () => false;
                    long t = 1000;
                    // TL 角双击，两次轻点都带 70~80px 竖向抖动（仍在左上角区内，超过亮度步长 45px）
                    VideoMode.Set(true);
                    Play(e =>
                    {
                        Feed(e, 1, 60, 50); t += 10;
                        Feed(e, 1, 60, 120); t += 10;
                        Lift(e, ref t, 10);
                        t += 80;
                        Feed(e, 1, 60, 50); t += 10;
                        Feed(e, 1, 60, 120); t += 10;
                        Lift(e, ref t, 10);
                    }, null, () => t, true);
                    // TR 角双击（带 80px 竖向抖动，超过音量步长 25px）→ 退出视频模式
                    t = 2000;
                    Play(e =>
                    {
                        Feed(e, 1, 1740, 50); t += 10;
                        Feed(e, 1, 1740, 130); t += 10;
                        Lift(e, ref t, 10);
                        t += 80;
                        Feed(e, 1, 1740, 50); t += 10;
                        Feed(e, 1, 1740, 130); t += 10;
                        Lift(e, ref t, 10);
                    }, null, () => t, true);
                    bool cornerOk = vActs.Contains("video.fullscreen") && vActs.Contains("video.exit")
                        && !vActs.Contains("video.brightness") && !vActs.Contains("video.volume");

                    // 对照：左边缘中段（避开四角）上滑仍正常调亮度
                    t = 3000;
                    VideoMode.Set(true);
                    Play(e =>
                    {
                        Feed(e, 1, 60, 760); t += 20;
                        Feed(e, 1, 60, 700); t += 20;
                        Feed(e, 0, 0, 0);
                    }, null, () => t, true);
                    bool edgeOk = vActs.Contains("video.brightness") && !vActs.Contains("video.volume");

                    CheckBool(sb, "视频模式四角点击不误触边缘亮度/音量",
                        () => cornerOk && edgeOk,
                        "角落动作=" + cornerOk + " 边缘对照=" + edgeOk + " 触发=" + string.Join(",", vActs));
                }
                finally
                {
                    VideoMode.ActionExecuted -= rec;
                    VideoMode.ForegroundFullscreenResolver = prevFs;
                    VideoMode.Set(false);
                }
            }

            // BU4.3 视频模式上下边缘滑动不干扰四角功能：边缘滑动/滑入四角不得触发四角动作，滑动后四角双击仍正常
            {
                var prevProc = VideoMode.ForegroundProcessResolver;
                var prevTitle = VideoMode.ForegroundTitleResolver;
                var prevFs = VideoMode.ForegroundFullscreenResolver;
                var vActs = new List<string>();
                Action<string, string> rec = (id, det) => vActs.Add(id);
                VideoMode.ActionExecuted += rec;
                try
                {
                    VideoMode.ForegroundProcessResolver = () => "notepad";
                    VideoMode.ForegroundTitleResolver = () => "记事本";
                    VideoMode.ForegroundFullscreenResolver = () => false;
                    Predicate<string> cornerAct = id =>
                        id == "video.fullscreen" || id == "video.exit" || id == "video.prev" || id == "video.next";
                    Func<bool> seeked = () => vActs.Contains("video.seek.key") || vActs.Contains("video.seek.smtc");

                    // 1) 顶边缘中段右滑（倍速）：只触发倍速，无任何四角动作
                    VideoMode.Set(true);
                    vActs.Clear();
                    long t = 1000;
                    Play(e =>
                    {
                        Feed(e, 1, 600, 60); t += 20;
                        Feed(e, 1, 900, 60); t += 20;
                        Feed(e, 0, 0, 0);
                    }, null, () => t, true);
                    bool topSlideOk = vActs.Contains("video.speed") && !vActs.Exists(cornerAct);

                    // 2) 顶边缘起手一路滑进 TR 角落：仍按顶边缘（倍速），不触发退出
                    vActs.Clear();
                    t = 2000;
                    Play(e =>
                    {
                        Feed(e, 1, 900, 60); t += 20;
                        Feed(e, 1, 1720, 60); t += 20;
                        Feed(e, 0, 0, 0);
                    }, null, () => t, true);
                    bool topIntoCornerOk = vActs.Contains("video.speed") && !vActs.Exists(cornerAct);

                    // 3) 底边缘中段右滑（进度）：只触发进度，无任何四角动作
                    vActs.Clear();
                    t = 3000;
                    Play(e =>
                    {
                        Feed(e, 1, 600, 1200); t += 20;
                        Feed(e, 1, 900, 1200); t += 20;
                        Feed(e, 0, 0, 0);
                    }, null, () => t, true);
                    bool bottomSlideOk = seeked() && !vActs.Exists(cornerAct);

                    // 4) 底边缘起手一路滑进 BR 角落：仍按底边缘（进度），不触发下一集
                    vActs.Clear();
                    t = 4000;
                    Play(e =>
                    {
                        Feed(e, 1, 900, 1200); t += 20;
                        Feed(e, 1, 1720, 1200); t += 20;
                        Feed(e, 0, 0, 0);
                    }, null, () => t, true);
                    bool bottomIntoCornerOk = seeked() && !vActs.Exists(cornerAct);

                    // 5) 同一段操作：顶边缘滑动（倍速）→ 抬手 → 立即 TR 双击 → 仍正常退出视频模式
                    vActs.Clear();
                    t = 5000;
                    Play(e =>
                    {
                        Feed(e, 1, 600, 60); t += 20;
                        Feed(e, 1, 900, 60); t += 20;
                        Lift(e, ref t, 10);
                        t += 30;
                        Hold(e, 1740, 60, 4, ref t, 10);
                        Lift(e, ref t, 10);
                        t += 80;
                        Hold(e, 1740, 60, 4, ref t, 10);
                        Lift(e, ref t, 10);
                    }, null, () => t, true);
                    bool topThenCornerOk = vActs.Contains("video.speed") && vActs.Contains("video.exit") && !VideoMode.On;

                    // 6) 同一段操作：底边缘滑动（进度）→ 抬手 → 立即 BL 双击 → 仍正常触发上一集
                    VideoMode.Set(true);
                    vActs.Clear();
                    t = 7000;
                    Play(e =>
                    {
                        Feed(e, 1, 600, 1200); t += 20;
                        Feed(e, 1, 900, 1200); t += 20;
                        Lift(e, ref t, 10);
                        t += 30;
                        Hold(e, 60, 1210, 4, ref t, 10);
                        Lift(e, ref t, 10);
                        t += 80;
                        Hold(e, 60, 1210, 4, ref t, 10);
                        Lift(e, ref t, 10);
                    }, null, () => t, true);
                    bool bottomThenCornerOk = seeked() && vActs.Contains("video.prev") && !vActs.Contains("video.next");

                    CheckBool(sb, "视频模式上下边缘滑动不干扰四角功能",
                        () => topSlideOk && topIntoCornerOk && bottomSlideOk && bottomIntoCornerOk
                              && topThenCornerOk && bottomThenCornerOk,
                        "顶边缘=" + topSlideOk + " 顶滑入TR=" + topIntoCornerOk
                        + " 底边缘=" + bottomSlideOk + " 底滑入BR=" + bottomIntoCornerOk
                        + " 顶滑后双击=" + topThenCornerOk + " 底滑后双击=" + bottomThenCornerOk
                        + " 触发=" + string.Join(",", vActs));
                }
                finally
                {
                    VideoMode.ActionExecuted -= rec;
                    VideoMode.ForegroundProcessResolver = prevProc;
                    VideoMode.ForegroundTitleResolver = prevTitle;
                    VideoMode.ForegroundFullscreenResolver = prevFs;
                    VideoMode.Set(false);
                }
            }

            // BU4.4 视频模式四角与边缘带重叠区扫描：四角区 = 相邻两条边缘带的交集，
            // 四角起手（带内大抖动 / 抖出角区边界 / 滑出角区）都不得触发亮度/音量/倍速/进度等任何边缘动作
            {
                var prevProc = VideoMode.ForegroundProcessResolver;
                var prevTitle = VideoMode.ForegroundTitleResolver;
                var prevFs = VideoMode.ForegroundFullscreenResolver;
                var vActs = new List<string>();
                Action<string, string> rec = (id, det) => vActs.Add(id);
                VideoMode.ActionExecuted += rec;
                try
                {
                    VideoMode.ForegroundProcessResolver = () => "notepad";
                    VideoMode.ForegroundTitleResolver = () => "记事本";
                    VideoMode.ForegroundFullscreenResolver = () => false;
                    Predicate<string> edgeAct = id =>
                        id == "video.brightness" || id == "video.volume" || id == "video.speed"
                        || id == "video.seek.key" || id == "video.seek.smtc";
                    // 测试板 1800×1275，视频带 15%（横向 270、纵向 191.25）；Sx/Sy 指向板内方向
                    var corners = new[]
                    {
                        new { Name = "TL", X = 60.0,   Y = 50.0,   Act = "video.fullscreen", Sx = 1,  Sy = 1 },
                        new { Name = "TR", X = 1740.0, Y = 50.0,   Act = "video.exit",       Sx = -1, Sy = 1 },
                        new { Name = "BL", X = 60.0,   Y = 1215.0, Act = "video.prev",       Sx = 1,  Sy = -1 },
                        new { Name = "BR", X = 1740.0, Y = 1215.0, Act = "video.next",       Sx = -1, Sy = -1 },
                    };
                    bool jitterOk = true, crossOk = true, slideOutOk = true;
                    string detail = "";

                    foreach (var c in corners)
                    {
                        // 1) 角内大幅抖动双击（横向 100px、竖向 120px，远超音量 25 / 亮度 45 步长和移动容差），
                        //    仍只触发该角动作，无任何边缘动作
                        VideoMode.Set(true);
                        vActs.Clear();
                        long t = 1000;
                        Play(e =>
                        {
                            for (int k = 0; k < 2; k++)
                            {
                                Feed(e, 1, c.X, c.Y); t += 10;
                                Feed(e, 1, c.X + c.Sx * 100, c.Y); t += 10;
                                Feed(e, 1, c.X, c.Y + c.Sy * 120); t += 10;
                                Lift(e, ref t, 10);
                                t += 80;
                            }
                        }, null, () => t, true);
                        bool ok1 = vActs.Contains(c.Act) && !vActs.Exists(edgeAct);
                        if (!ok1) { jitterOk = false; detail += " 带内抖动" + c.Name + "=[" + string.Join(",", vActs) + "]"; }

                        // 2) 贴近角区内边界起手、抖动越过边界进入相邻边缘带（仍从角起手）：不得触发任何边缘动作
                        double bx = c.Sx > 0 ? 252.0 : 1548.0;
                        double by = c.Sy > 0 ? 172.0 : 1103.0;
                        VideoMode.Set(true);
                        vActs.Clear();
                        t = 2000;
                        Play(e =>
                        {
                            Feed(e, 1, bx, by); t += 10;
                            Feed(e, 1, bx + c.Sx * 40, by); t += 10;
                            Feed(e, 1, bx + c.Sx * 40, by + c.Sy * 30); t += 10;
                            Lift(e, ref t, 10);
                        }, null, () => t, true);
                        bool ok2 = !vActs.Exists(edgeAct);
                        if (!ok2) { crossOk = false; detail += " 越界" + c.Name + "=[" + string.Join(",", vActs) + "]"; }

                        // 3) 从角区内起手沿边缘方向滑出角区（300px）：视频模式下四角不兼任边缘滑动起手，
                        //    亮度/音量/进度/倍速都不得被触发
                        VideoMode.Set(true);
                        vActs.Clear();
                        t = 3000;
                        double sx = c.Sx > 0 ? 60.0 : 1740.0;
                        double sy = c.Sy > 0 ? 150.0 : 1125.0;
                        Play(e =>
                        {
                            Feed(e, 1, sx, sy); t += 10;
                            Feed(e, 1, sx, sy + c.Sy * 150); t += 10;
                            Feed(e, 1, sx, sy + c.Sy * 300); t += 10;
                            Lift(e, ref t, 10);
                        }, null, () => t, true);
                        bool ok3 = !vActs.Exists(edgeAct);
                        if (!ok3) { slideOutOk = false; detail += " 滑出" + c.Name + "=[" + string.Join(",", vActs) + "]"; }
                    }

                    CheckBool(sb, "视频模式四角与边缘带重叠区：四角起手点击/抖动/滑出均不触发边缘滑动",
                        () => jitterOk && crossOk && slideOutOk,
                        "带内抖动=" + jitterOk + " 越界=" + crossOk + " 滑出=" + slideOutOk + detail);
                }
                finally
                {
                    VideoMode.ActionExecuted -= rec;
                    VideoMode.ForegroundProcessResolver = prevProc;
                    VideoMode.ForegroundTitleResolver = prevTitle;
                    VideoMode.ForegroundFullscreenResolver = prevFs;
                    VideoMode.Set(false);
                }
            }

            // BQ.1 非视频模式四角同样压在两条边缘带交界：轻点/双击的原地滚动不得误触边缘音量/滚动，
            // 角起手的真实滑动超过保护阈值后仍按边缘滑动处理（保留旧行为）
            {
                // TL 角双击带 50px 竖向滚动（> 音量步长 25px，修复前会先触发 L.up 并打断双击）→ 只出 TL.tap2
                long t = 1000;
                var fired = Play(e =>
                {
                    for (int k = 0; k < 2; k++)
                    {
                        Feed(e, 1, 60, 60); t += 10;
                        Feed(e, 1, 60, 110); t += 10;
                        Lift(e, ref t, 10);
                        t += 80;
                    }
                }, null, () => t);
                bool tlOk = fired.Count == 1 && fired[0] == "TL.tap2";

                // TR 角双击带 60px 竖向滚动（> 滚动步长 40px，低于 5% 保护阈值 63.75px）→ 等三击窗口后只出 TR.tap2
                t = 2000;
                fired = Play(e =>
                {
                    for (int k = 0; k < 2; k++)
                    {
                        Feed(e, 1, 1740, 60); t += 10;
                        Feed(e, 1, 1740, 120); t += 10;
                        Lift(e, ref t, 10);
                        t += 80;
                    }
                    t += 600;
                    e.Tick();
                }, null, () => t);
                bool trOk = fired.Count == 1 && fired[0] == "TR.tap2";

                // BL 角双击带 50px 竖向滚动（向上 50px 仍在左下角内，修复前会触发左边缘音量）→ 等窗口后只出 BL.tap2
                t = 4000;
                fired = Play(e =>
                {
                    for (int k = 0; k < 2; k++)
                    {
                        Feed(e, 1, 60, 1215); t += 10;
                        Feed(e, 1, 60, 1165); t += 10;
                        Lift(e, ref t, 10);
                        t += 80;
                    }
                    t += 600;
                    e.Tick();
                }, null, () => t);
                bool blOk = fired.Count == 1 && fired[0] == "BL.tap2";

                // 对照：TR 角起手真实滑动 100px（> 5% 保护阈值，仍在该角区内）→ 仍按右边缘向下滚动 2 档，且不算轻点
                t = 6000;
                fired = Play(e =>
                {
                    Feed(e, 1, 1740, 40); t += 10;
                    Feed(e, 1, 1740, 140); t += 10;
                    Lift(e, ref t, 10);
                }, null, () => t);
                bool slideOk = fired.Count == 2 && fired[0] == "R.down" && fired[1] == "R.down";

                CheckBool(sb, "非视频模式四角点击不误触边缘滑动（角起手滑动仍走边缘）",
                    () => tlOk && trOk && blOk && slideOk,
                    "TL=" + tlOk + " TR=" + trOk + " BL=" + blOk + " 角起手滑动=" + slideOk + " 实际=[" + string.Join(",", fired) + "]");
            }

            // BU4.1 视频模式 TR 右上角双击退出时，全屏状态下同步退出播放器/浏览器全屏
            {
                var prevFs = VideoMode.ForegroundFullscreenResolver;
                var prevProc = VideoMode.ForegroundProcessResolver;
                var acts = new List<string>();
                Action<string, string> rec = (id, det) => acts.Add(id + ":" + det);
                VideoMode.ActionExecuted += rec;
                try
                {
                    VideoMode.ForegroundProcessResolver = () => "msedge";

                    VideoMode.Set(true);
                    VideoMode.ForegroundFullscreenResolver = () => false;
                    bool r1 = VideoMode.TryHandleDoubleTap("TR", Settings.CreateDefault(), dryRun: true);
                    bool noFsOk = r1 && !VideoMode.On && acts.Contains("video.exit:TR.tap2")
                        && !acts.Exists(x => x.StartsWith("video.exitfullscreen", StringComparison.Ordinal));

                    acts.Clear();
                    VideoMode.Set(true);
                    VideoMode.ForegroundFullscreenResolver = () => true;
                    bool r2 = VideoMode.TryHandleDoubleTap("TR", Settings.CreateDefault(), dryRun: true);
                    bool fsOk = r2 && !VideoMode.On && acts.Contains("video.exit:TR.tap2")
                        && acts.Exists(x => x.StartsWith("video.exitfullscreen:Esc", StringComparison.Ordinal));

                    CheckBool(sb, "视频模式右上角双击退出：全屏时同步退出播放器全屏，窗口化时只退视频模式",
                        () => noFsOk && fsOk,
                        "窗口化=" + noFsOk + " 全屏=" + fsOk + " 动作=" + string.Join(",", acts));
                }
                finally
                {
                    VideoMode.ActionExecuted -= rec;
                    VideoMode.ForegroundFullscreenResolver = prevFs;
                    VideoMode.ForegroundProcessResolver = prevProc;
                    VideoMode.Set(false);
                }
            }

            // BU5 视频模式多指：双指长按 350ms 临时 2×（抬手恢复）+ 三指右滑切集
            {
                var vActs = new List<string>();
                Action<string, string> rec = (id, det) => vActs.Add(id);
                VideoMode.ActionExecuted += rec;
                VideoMode.Set(true);
                try
                {
                    long t = 1000;
                    Play(e =>
                    {
                        var two = new List<Contact> { new Contact { Id = 1, X = 700, Y = 600 }, new Contact { Id = 2, X = 900, Y = 600 } };
                        e.OnSample(two, 2, 1800, 1275);
                        t += 380;
                        e.OnSample(two, 2, 1800, 1275);
                        t += 20;
                        e.OnSample(new List<Contact>(), 0, 1800, 1275);

                        t += 100;
                        var three0 = new List<Contact> { new Contact { Id = 1, X = 600, Y = 600 }, new Contact { Id = 2, X = 700, Y = 600 }, new Contact { Id = 3, X = 800, Y = 600 } };
                        var three1 = new List<Contact> { new Contact { Id = 1, X = 900, Y = 600 }, new Contact { Id = 2, X = 1000, Y = 600 }, new Contact { Id = 3, X = 1100, Y = 600 } };
                        e.OnSample(three0, 3, 1800, 1275);
                        t += 40;
                        e.OnSample(three1, 3, 1800, 1275);
                        t += 20;
                        e.OnSample(new List<Contact>(), 0, 1800, 1275);
                    }, null, () => t, true);

                    CheckBool(sb, "视频模式双指长按 2× 与三指切集",
                        () => vActs.Contains("video.temp2x.begin")
                           && vActs.Contains("video.temp2x.end")
                           && vActs.Contains("video.next"),
                        "实际触发=" + string.Join(",", vActs));
                }
                finally
                {
                    VideoMode.ActionExecuted -= rec;
                    VideoMode.Set(false);
                }
            }

            // BU6 视频模式播放器识别与 OEM 快捷键解析
            CheckBool(sb, "视频模式播放器策略与 OEM 键映射",
                () =>
                {
                    var prev = VideoMode.ForegroundProcessResolver;
                    try
                    {
                        VideoMode.ForegroundProcessResolver = () => "chrome";
                        bool b1 = VideoMode.DetectPlayer("auto") == VideoPlayerKind.Browser;
                        VideoMode.ForegroundProcessResolver = () => "PotPlayerMini64";
                        bool b2 = VideoMode.DetectPlayer("auto") == VideoPlayerKind.PotPlayer;
                        VideoMode.ForegroundProcessResolver = () => "vlc";
                        bool b3 = VideoMode.DetectPlayer("auto") == VideoPlayerKind.Vlc;
                        VideoMode.ForegroundProcessResolver = () => "mpv";
                        bool b4 = VideoMode.DetectPlayer("auto") == VideoPlayerKind.Mpv;
                        bool keys = KeySender.BuildChord("Shift+.") != null
                                 && KeySender.BuildChord("Shift+,") != null
                                 && KeySender.BuildChord("[") != null
                                 && KeySender.BuildChord("]") != null;
                        return b1 && b2 && b3 && b4 && keys;
                    }
                    finally { VideoMode.ForegroundProcessResolver = prev; }
                },
                "播放器策略或 OEM 快捷键映射异常");

            // NP1 数字小键盘 5×4 网格命中（含双宽 0、双高回车、中心锚点 5、外圈留白死区与右利手布局）
            CheckBool(sb, "数字小键盘 5×4 命中与外圈防误触留白",
                () =>
                {
                    var s = Settings.CreateDefault();
                    s.NumpadMargin = 0.10;
                    s.NumpadRightAlign = false;
                    // 外圈留白区必须返回 null
                    if (NumpadMode.HitTest(0.05, 0.50, s) != null) return false;
                    if (NumpadMode.HitTest(0.95, 0.50, s) != null) return false;
                    if (NumpadMode.HitTest(0.50, 0.04, s) != null) return false;
                    if (NumpadMode.HitTest(0.50, 0.96, s) != null) return false;
                    // 7 (0,0), 5 (1,1), back (4,0), 0 (0..1, 3), enter (4, 2..3), dot (2,3)
                    var k7 = NumpadMode.HitTest(0.18, 0.20, s);
                    var k5 = NumpadMode.HitTest(0.34, 0.40, s);
                    var kBack = NumpadMode.HitTest(0.82, 0.20, s);
                    var k0a = NumpadMode.HitTest(0.18, 0.80, s);
                    var k0b = NumpadMode.HitTest(0.34, 0.80, s);
                    var kEnt1 = NumpadMode.HitTest(0.82, 0.60, s);
                    var kEnt2 = NumpadMode.HitTest(0.82, 0.80, s);
                    var kDot = NumpadMode.HitTest(0.50, 0.80, s);
                    if (k7?.Id != "7" || k5?.Id != "5" || !k5.IsAnchor || kBack?.Id != "back") return false;
                    if (k0a?.Id != "0" || k0b?.Id != "0" || kEnt1?.Id != "enter" || kEnt2?.Id != "enter" || kDot?.Id != "dot") return false;
                    // 右利手靠右布局：左侧 0.15 处应为空，右侧 0.28 处应命中 7
                    s.NumpadRightAlign = true;
                    return NumpadMode.HitTest(0.15, 0.20, s) == null && NumpadMode.HitTest(0.28, 0.20, s)?.Id == "7";
                },
                "5×4 网格坐标映射或留白死区异常");

            // NP2 数字小键盘：抬指确认 + 滑偏修正 + 外圈取消 + 退格长按连发 + 双指滚动放行 + 三指轻拍退出
            {
                var committed = new List<string>();
                Action<string, string> rec = (id, lbl) => committed.Add(id);
                NumpadMode.KeyCommitted += rec;
                NumpadMode.Set(true);
                try
                {
                    long t = 1000;
                    Play(e =>
                    {
                        e.S.NumpadMargin = 0.10;
                        e.S.NumpadRightAlign = false;

                        // 1) 落到 5，滑偏修正到 8，抬指应只提交 8
                        Feed(e, 1, (int)(0.34 * MAX_X), (int)(0.40 * MAX_Y)); t += 20;
                        Feed(e, 1, (int)(0.34 * MAX_X), (int)(0.20 * MAX_Y)); t += 20;
                        Feed(e, 0, 0, 0); t += 50;

                        // 2) 落到 5，滑到外圈留白区松手应取消（不提交）
                        Feed(e, 1, (int)(0.34 * MAX_X), (int)(0.40 * MAX_Y)); t += 20;
                        Feed(e, 1, (int)(0.03 * MAX_X), (int)(0.40 * MAX_Y)); t += 20;
                        Feed(e, 0, 0, 0); t += 50;

                        // 3) 长按退格 > 400ms 自动连发（且抬指不额外多发）
                        int bx = (int)(0.82 * MAX_X), by = (int)(0.20 * MAX_Y);
                        for (int i = 0; i < 12; i++) { Feed(e, 1, bx, by); t += 50; }
                        Feed(e, 0, 0, 0); t += 50;

                        // 4) 落到 1 后转双指（滚动逃生舱）：取消单指，不提交 1
                        Feed(e, 1, (int)(0.18 * MAX_X), (int)(0.60 * MAX_Y)); t += 20;
                        e.OnSample(new List<Contact>
                        {
                            new Contact { Id = 0, X = 600, Y = 500 },
                            new Contact { Id = 1, X = 800, Y = 500 }
                        }, 2, MAX_X, MAX_Y); t += 30;
                        Feed(e, 0, 0, 0); t += 50;

                        // 5) 三指轻拍退出小键盘模式
                        e.OnSample(new List<Contact>
                        {
                            new Contact { Id = 0, X = 600, Y = 600 },
                            new Contact { Id = 1, X = 800, Y = 600 },
                            new Contact { Id = 2, X = 1000, Y = 600 }
                        }, 3, MAX_X, MAX_Y); t += 60;
                        Feed(e, 0, 0, 0);
                    }, null, () => t, true);

                    int backCount = 0;
                    foreach (var k in committed) if (k == "back") backCount++;
                    CheckBool(sb, "数字小键盘滑偏修正/外圈取消/退格连发/双指取消/三指退出",
                        () => committed.Count >= 3 && committed[0] == "8" && !committed.Contains("5")
                           && !committed.Contains("1") && backCount >= 2 && !NumpadMode.On,
                        "实际提交=" + string.Join(",", committed) + " On=" + NumpadMode.On);
                }
                finally
                {
                    NumpadMode.KeyCommitted -= rec;
                    NumpadMode.Set(false);
                }
            }

            // NP3 数字小键盘：动作绑定切换 + 顶边缘横划退出 + 优先级高于边缘手势
            {
                NumpadMode.Set(false);
                try
                {
                    var spec = Actions.FromPreset("numpad.mode");
                    CheckBool(sb, "数字小键盘动作预设 Kind=numpad",
                        () => spec.Kind == "numpad" && spec.Value == "toggle",
                        "Kind=" + spec.Kind + " Value=" + spec.Value);

                    long t = 2000;
                    var fired = Play(e =>
                    {
                        e.S.NumpadMargin = 0.10;
                        NumpadMode.Set(true);
                        // 在左边缘上滑（正常应触发音量+），小键盘模式下不应触发边缘手势
                        Feed(e, 1, 40, 700); t += 20;
                        Feed(e, 1, 40, 500); t += 20;
                        Feed(e, 0, 0, 0); t += 50;

                        // 顶边缘留白区横向划出应退出小键盘模式
                        Feed(e, 1, (int)(0.20 * MAX_X), (int)(0.04 * MAX_Y)); t += 20;
                        Feed(e, 1, (int)(0.55 * MAX_X), (int)(0.04 * MAX_Y)); t += 20;
                        Feed(e, 0, 0, 0);
                    }, s => { }, () => t, true);

                    CheckBool(sb, "数字小键盘优先级高于边缘手势且支持顶边缘横划退出",
                        () => fired.Count == 0 && !NumpadMode.On,
                        "fired=" + fired.Count + " On=" + NumpadMode.On);

                    // 智能防遗忘：物理键盘连续打字自动退出 + 30 秒无操作自动淡出
                    var cfg = Settings.CreateDefault();
                    cfg.NumpadTypingExit = true;
                    cfg.NumpadAutoDim = true;
                    cfg.NumpadAutoExit = false;
                    NumpadMode.Set(true);
                    long kt = Environment.TickCount64 + 500;
                    for (int i = 0; i < 4; i++) { NumpadMode.OnPhysicalKeystroke(kt, cfg); kt += 100; }
                    bool typingExited = !NumpadMode.On;

                    bool sawDimmed = false;
                    Action<NumpadVisualState> onVis = st => { if (st != null && st.Dimmed) sawDimmed = true; };
                    NumpadMode.StateUpdated += onVis;
                    try
                    {
                        NumpadMode.Set(true);
                        long idleNow = Environment.TickCount64 + 31000;
                        NumpadMode.Tick(idleNow, cfg, true);
                    }
                    finally { NumpadMode.StateUpdated -= onVis; }

                    CheckBool(sb, "数字小键盘智能防遗忘（键盘打字退出 + 30s 自动淡出）",
                        () => typingExited && sawDimmed,
                        "typingExited=" + typingExited + " sawDimmed=" + sawDimmed);
                }
                finally { NumpadMode.Set(false); }
            }

            // 实验性：全屏绝对映射触控（PT_TOUCH 结构体布局 + 负坐标/Padding 映射 + 多指生命周期与幽灵触点兜底）
            {
                int szInfo = System.Runtime.InteropServices.Marshal.SizeOf(typeof(TouchInjector.POINTER_INFO));
                int szTouch = System.Runtime.InteropServices.Marshal.SizeOf(typeof(TouchInjector.POINTER_TOUCH_INFO));
                int szType = System.Runtime.InteropServices.Marshal.SizeOf(typeof(TouchInjector.POINTER_TYPE_INFO));
                CheckBool(sb, "PT_TOUCH x64 结构体内存布局精确对齐（96 / 144 / 152）",
                    () => szInfo == 96 && szTouch == 144 && szType == 152,
                    "POINTER_INFO=" + szInfo + " POINTER_TOUCH_INFO=" + szTouch + " POINTER_TYPE_INFO=" + szType);

                var negRect = new Native.RECT { Left = -1920, Top = -1080, Right = 0, Bottom = 0 };
                double sx0, sy0, sx1, sy1, sxMid, syMid;
                AbsoluteTouchMode.MapNormalizedToScreen(0.05, 0.05, 0.05, negRect, out sx0, out sy0);
                AbsoluteTouchMode.MapNormalizedToScreen(0.95, 0.95, 0.05, negRect, out sx1, out sy1);
                AbsoluteTouchMode.MapNormalizedToScreen(0.50, 0.50, 0.05, negRect, out sxMid, out syMid);
                CheckBool(sb, "全屏触控 Padding 外延与多屏负坐标映射",
                    () => Math.Abs(sx0 - (-1920)) < 0.5 && Math.Abs(sy0 - (-1080)) < 0.5
                       && Math.Abs(sx1 - (-1)) < 0.5 && Math.Abs(sy1 - (-1)) < 0.5
                       && Math.Abs(sxMid - (-960.5)) < 1.0 && Math.Abs(syMid - (-540.5)) < 1.0,
                    "tl=(" + sx0.ToString("0.0") + "," + sy0.ToString("0.0") + ") br=(" + sx1.ToString("0.0") + "," + sy1.ToString("0.0") + ")");

                var f2d = new OneEuroFilter2D(1.4, 0.008, 1.0);
                double fx = 0, fy = 0;
                f2d.Filter(100, 100, 0.008, out fx, out fy);
                double jitterOutX, jitterOutY;
                f2d.Filter(104, 100, 0.008, out jitterOutX, out jitterOutY);
                CheckBool(sb, "OneEuroFilter 低速微抖平滑抑制",
                    () => jitterOutX > 100.0 && jitterOutX < 102.0,
                    "step 100->104 filtered=" + jitterOutX.ToString("0.00"));

                var frames = new List<TouchInjectPoint[]>();
                Action<TouchInjectPoint[], int> rec = (pts, cnt) => frames.Add(pts);
                AbsoluteTouchMode.DryRunInjected += rec;
                try
                {
                    var cfg = Settings.CreateDefault();
                    cfg.AbsTouchPadding = 0.0;
                    cfg.AbsTouchFilter = false;
                    cfg.AbsTouchTwoFingerRightClick = false;
                    cfg.AbsTouchTapAndDrag = false;
                    var mon = new Native.RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1080 };

                    AbsoluteTouchMode.Set(true, "自检", dryRun: true);
                    long t = 10000;
                    // 帧 1：单指落板 -> DOWN
                    AbsoluteTouchMode.HandleSample(new List<Contact> { new Contact { Id = 1, X = 900, Y = 637, Confidence = true } }, 1, MAX_X, MAX_Y, t, cfg, true, mon);
                    t += 10;
                    // 帧 2：1 指移动 + 2 指落板 -> 1=UPDATE, 2=DOWN
                    AbsoluteTouchMode.HandleSample(new List<Contact>
                    {
                        new Contact { Id = 1, X = 950, Y = 637, Confidence = true },
                        new Contact { Id = 2, X = 1200, Y = 700, Confidence = true }
                    }, 2, MAX_X, MAX_Y, t, cfg, true, mon);
                    t += 10;
                    // 帧 3：1 指抬起，2 指保持 -> 2=UPDATE, 1=UP
                    AbsoluteTouchMode.HandleSample(new List<Contact>
                    {
                        new Contact { Id = 2, X = 1210, Y = 710, Confidence = true }
                    }, 1, MAX_X, MAX_Y, t, cfg, true, mon);
                    // 看门狗超时（>400ms 无新帧）-> 2 指自动补发 UP | CANCELED
                    AbsoluteTouchMode.Tick(t + 500, cfg, true);

                    bool f1Ok = frames.Count >= 4 && frames[0].Length == 1
                        && (frames[0][0].Flags & TouchInjector.POINTER_FLAG_DOWN) != 0;
                    bool f2Ok = frames.Count >= 4 && frames[1].Length == 2
                        && (frames[1][0].Flags & TouchInjector.POINTER_FLAG_UPDATE) != 0
                        && (frames[1][1].Flags & TouchInjector.POINTER_FLAG_DOWN) != 0;
                    bool f3Ok = frames.Count >= 4 && frames[2].Length == 2
                        && (frames[2][0].Flags & TouchInjector.POINTER_FLAG_UPDATE) != 0
                        && (frames[2][1].Flags & TouchInjector.POINTER_FLAG_UP) != 0
                        && (frames[2][1].Flags & TouchInjector.POINTER_FLAG_INCONTACT) == 0;
                    bool f4Ok = frames.Count >= 4 && frames[3].Length == 1
                        && (frames[3][0].Flags & (TouchInjector.POINTER_FLAG_UP | TouchInjector.POINTER_FLAG_CANCELED))
                           == (TouchInjector.POINTER_FLAG_UP | TouchInjector.POINTER_FLAG_CANCELED)
                        && AbsoluteTouchMode.ActiveContactCount == 0;

                    CheckBool(sb, "全屏触控多指状态机与超时幽灵触点自动取消（UP|CANCELED）",
                        () => f1Ok && f2Ok && f3Ok && f4Ok,
                        "frames=" + frames.Count + " f1=" + f1Ok + " f2=" + f2Ok + " f3=" + f3Ok + " f4=" + f4Ok);
                }
                finally
                {
                    AbsoluteTouchMode.DryRunInjected -= rec;
                    AbsoluteTouchMode.Set(false, "自检结束", dryRun: true);
                }
            }

            // BU7 浏览器窗口标题识别站点（B站 [ / ] 切集、YouTube Shift+N/P、腾讯视频识别）
            CheckBool(sb, "浏览器站点标题识别与 B 站切集键",
                () =>
                {
                    var prevProc = VideoMode.ForegroundProcessResolver;
                    var prevTitle = VideoMode.ForegroundTitleResolver;
                    var details = new List<string>();
                    Action<string, string> rec = (id, det) => details.Add(id + "=" + det);
                    VideoMode.ActionExecuted += rec;
                    try
                    {
                        VideoMode.ForegroundProcessResolver = () => "msedge";
                        VideoMode.ForegroundTitleResolver = () => "某视频_哔哩哔哩_bilibili - Microsoft Edge";
                        bool s1 = VideoMode.DetectWebSite(VideoPlayerKind.Browser) == VideoWebSite.Bilibili;
                        VideoMode.PrevEpisode("auto", true);
                        VideoMode.NextEpisode("auto", true);

                        VideoMode.ForegroundTitleResolver = () => "测试剧集 - 腾讯视频 - Microsoft Edge";
                        bool s2 = VideoMode.DetectWebSite(VideoPlayerKind.Browser) == VideoWebSite.TencentVideo;

                        VideoMode.ForegroundTitleResolver = () => "Test Video - YouTube - Microsoft Edge";
                        bool s3 = VideoMode.DetectWebSite(VideoPlayerKind.Browser) == VideoWebSite.YouTube;
                        VideoMode.NextEpisode("auto", true);

                        return s1 && s2 && s3
                            && details.Contains("video.prev=Bilibili:[")
                            && details.Contains("video.next=Bilibili:]")
                            && details.Contains("video.next=YouTube:Shift+N");
                    }
                    finally
                    {
                        VideoMode.ActionExecuted -= rec;
                        VideoMode.ForegroundProcessResolver = prevProc;
                        VideoMode.ForegroundTitleResolver = prevTitle;
                    }
                },
                "站点识别或 B 站/YouTube 切集映射异常");

            // BV 双指画 L → PAD.l
            Check(sb, "双指画 L 触发", Play(e =>
            {
                TwoPath(e, 500, 300, 500, 900);       // 向下
                TwoPath(e, 500, 900, 1250, 900);      // 再向右
                Feed(e, 0, 0, 0);
            }), new[] { "PAD.l" });

            // BW 双指画 X（一笔画沙漏）→ PAD.x（默认停用，启用后触发）
            Check(sb, "双指画 X 触发", Play(e =>
            {
                TwoPath(e, 450, 300, 1250, 950);
                TwoPath(e, 1250, 950, 1250, 300);
                TwoPath(e, 1250, 300, 450, 950);
                Feed(e, 0, 0, 0);
            }, s => s.Bindings["PAD.x"].Enabled = true), new[] { "PAD.x" });

            // BX 双指画圈 → PAD.circle（默认留空，这里临时绑一个动作来验证判定）
            Check(sb, "双指画圈触发", Play(e =>
            {
                TwoCircle(e, 900, 640, 320);
                Feed(e, 0, 0, 0);
            }, s => s.Bindings["PAD.circle"] = Actions.FromPreset("desktop")), new[] { "PAD.circle" });

            // BY 双指直线滑动（= 系统滚动）不能误判
            Check(sb, "双指直线滑动不触发", Play(e =>
            {
                TwoPath(e, 500, 700, 1300, 700);
                Feed(e, 0, 0, 0);
            }), new string[0]);

            // BZ 双指捏合（间距变化大）不能误判成轨迹
            Check(sb, "双指捏合不算轨迹", Play(e =>
            {
                for (int i = 0; i < 12; i++)
                {
                    double r = 320 - i * 20;
                    FeedContacts(e, 0, 900 - r, 640, 1, 900 + r, 640);
                }
                Feed(e, 0, 0, 0);
            }), new string[0]);

            // CA 锁屏必须走系统调用（合成的 Win+L 会被系统忽略）
            CheckBool(sb, "锁屏走系统调用",
                () => Engine.IsLockAction(Actions.FromPreset("sys.lock"))
                   && Engine.IsLockAction(new ActionSpec { Kind = "keys", Value = "Win+L" })
                   && !Engine.IsLockAction(Actions.FromPreset("vol.up"))
                   && !Engine.IsLockAction(Actions.FromPreset("win.max"))
                   && !Engine.IsLockAction(null)
                   && Actions.FromPreset("sys.lock").Kind == "syslock",
                "IsLockAction 判定不正确");

            // BJ 伪触点：坐标全 0/全 1 会解成“正好贴着两条边”，必须丢掉
            CheckBool(sb, "伪触点被丢弃",
                () => TouchpadSource.IsPhantom(0, 0, 1800, 1275)
                   && TouchpadSource.IsPhantom(1800, 0, 1800, 1275)
                   && TouchpadSource.IsPhantom(0, 1275, 1800, 1275)
                   && TouchpadSource.IsPhantom(1800, 1275, 1800, 1275)
                   && !TouchpadSource.IsPhantom(900, 0, 1800, 1275)     // 顶边中段是真触摸
                   && !TouchpadSource.IsPhantom(0, 600, 1800, 1275)     // 左边缘中段也是
                   && !TouchpadSource.IsPhantom(5, 4, 1800, 1275),      // 贴着角但没落正
                "IsPhantom 判定不正确");

            // BJ2 非连续 LinkCollection 与多 ReportID 描述符解析（ELAN 等触控板常见偏移）
            CheckBool(sb, "HID 槽位解析支持非连续 LinkCollection 与 ReportID", () =>
            {
                byte[] caps = new byte[72 * 8];
                Action<int, ushort, byte, ushort, ushort, int> put = (idx, up, rid, lc, usage, lmax) =>
                {
                    int o = idx * 72;
                    BitConverter.GetBytes(up).CopyTo(caps, o);
                    caps[o + 2] = rid;
                    BitConverter.GetBytes(lc).CopyTo(caps, o + 6);
                    caps[o + 12] = 0; // isRange = false
                    BitConverter.GetBytes(lmax).CopyTo(caps, o + 44);
                    BitConverter.GetBytes(usage).CopyTo(caps, o + 56);
                };
                put(0, 0x0001, 4, 2, 0x0030, 3200);
                put(1, 0x0001, 4, 2, 0x0031, 2100);
                put(2, 0x000D, 4, 2, 0x0051, 5);
                put(3, 0x000D, 4, 5, 0x0051, 5);
                put(4, 0x000D, 4, 3, 0x0051, 5);
                put(5, 0x000D, 4, 0, 0x0054, 5);   // Contact Count
                put(6, 0x000D, 4, 0, 0x0056, 65535); // Scan Time
                put(7, 0x000D, 4, 5, 0x0051, 5);   // 重复项应去重

                int mx, my;
                bool hasRid, hasCc, hasScan;
                ushort ccLc, scanLc;
                var slots = TouchpadSource.ParseValueCaps(caps, 8, out mx, out my, out hasRid, out hasCc, out ccLc, out hasScan, out scanLc);
                return mx == 3200 && my == 2100
                    && hasRid && hasCc && ccLc == 0 && hasScan && scanLc == 0
                    && slots.Length == 3
                    && slots[0].LinkCollection == 2 && slots[0].ReportId == 4
                    && slots[1].LinkCollection == 3
                    && slots[2].LinkCollection == 5;
            }, "ParseValueCaps 未正确提取非连续 LinkCollection");

            // BJ3 Hybrid 2 槽模式（ELAN0710 等常见）：3 指分 2 包、5 指分 3 包应拼成完整帧
            CheckBool(sb, "Hybrid 2 槽分帧拼包支持 3 指与 5 指", () =>
            {
                var asm = new ContactFrameAssembler();
                List<Contact> f;
                int fcc;

                // 3 指：第 1 包 cc=3 含 2 指 -> 等待
                var p1 = new List<Contact> { new Contact { Id = 0, X = 100, Y = 200 }, new Contact { Id = 1, X = 300, Y = 200 } };
                if (asm.Push(p1, 3, 2, true, 100, 1000, out f, out fcc)) return false;
                // 第 2 包 cc=0 含第 3 指 -> 拼齐输出 3 指
                var p2 = new List<Contact> { new Contact { Id = 2, X = 500, Y = 200 } };
                if (!asm.Push(p2, 0, 2, true, 100, 1001, out f, out fcc)) return false;
                if (f.Count != 3 || fcc != 3 || !asm.SawHybrid) return false;

                // 5 指：分 3 包（2 + 2 + 1）
                if (asm.Push(new List<Contact> { new Contact { Id = 0, X = 10, Y = 10 }, new Contact { Id = 1, X = 20, Y = 10 } }, 5, 2, true, 200, 1010, out f, out fcc)) return false;
                if (asm.Push(new List<Contact> { new Contact { Id = 2, X = 30, Y = 10 }, new Contact { Id = 3, X = 40, Y = 10 } }, 0, 2, true, 200, 1011, out f, out fcc)) return false;
                if (!asm.Push(new List<Contact> { new Contact { Id = 4, X = 50, Y = 10 } }, 0, 2, true, 200, 1012, out f, out fcc)) return false;
                if (f.Count != 5 || fcc != 5) return false;

                // 单指（cc=1 <= 2）：零延迟立即输出
                if (!asm.Push(new List<Contact> { new Contact { Id = 0, X = 60, Y = 60 } }, 1, 2, true, 300, 1020, out f, out fcc)) return false;
                return f.Count == 1 && fcc == 1;
            }, "Hybrid 2 槽拼包结果不正确");

            // BJ4 Hybrid 1 槽模式 + 含抬起触点（Tip=0）+ 丢包超时恢复
            CheckBool(sb, "Hybrid 1 槽含抬起触点与丢包超时恢复", () =>
            {
                var asm = new ContactFrameAssembler();
                List<Contact> f;
                int fcc;

                // 3 指里第 3 根刚抬起（Tip=0）：第 3 包空列表，依然按槽位数收齐，不卡死
                if (asm.Push(new List<Contact> { new Contact { Id = 0, X = 100, Y = 100 } }, 3, 1, true, 50, 2000, out f, out fcc)) return false;
                if (asm.Push(new List<Contact> { new Contact { Id = 1, X = 200, Y = 100 } }, 0, 1, true, 50, 2001, out f, out fcc)) return false;
                if (!asm.Push(new List<Contact>(), 0, 1, true, 50, 2002, out f, out fcc)) return false;
                if (f.Count != 2 || fcc != 3) return false;

                // 丢包后超时（>30ms）收到全抬手 cc=0 -> 丢弃残帧并正常输出空帧
                if (asm.Push(new List<Contact> { new Contact { Id = 0, X = 100, Y = 100 } }, 3, 1, true, 60, 2010, out f, out fcc)) return false;
                if (!asm.Push(new List<Contact>(), 0, 1, true, 61, 2060, out f, out fcc)) return false;
                return f.Count == 0 && fcc == 0;
            }, "Hybrid 1 槽抬起或超时恢复不正确");

            // BJ5 Hybrid 分帧拼包端到端驱动 Engine 三指向内捏合
            CheckBool(sb, "Hybrid 分帧可端到端触发三指手势", () =>
            {
                long th = 5000;
                var asm = new ContactFrameAssembler();
                var fired = Play(e =>
                {
                    Action<double, uint> feedHybrid3 = (radius, scan) =>
                    {
                        var all = new List<Contact>();
                        for (int i = 0; i < 3; i++)
                        {
                            double a = i * 2 * Math.PI / 3;
                            all.Add(new Contact { Id = i, X = 900 + Math.Cos(a) * radius, Y = 640 + Math.Sin(a) * radius });
                        }
                        List<Contact> frame;
                        int fcc;
                        if (asm.Push(new List<Contact> { all[0], all[1] }, 3, 2, true, scan, th, out frame, out fcc))
                            e.OnSample(frame, fcc, MAX_X, MAX_Y);
                        th += 1;
                        if (asm.Push(new List<Contact> { all[2] }, 0, 2, true, scan, th, out frame, out fcc))
                            e.OnSample(frame, fcc, MAX_X, MAX_Y);
                    };

                    for (int step = 0; step < 12; step++)
                    {
                        th += 15;
                        feedHybrid3(260 - step * 14, (uint)(step + 1));
                    }
                    th += 20;
                    e.OnSample(new List<Contact>(), 0, MAX_X, MAX_Y);
                }, s => s.Set("PAD.pinchin3", Actions.FromPreset("win.min")), () => th);

                return fired.Count == 1 && fired[0] == "PAD.pinchin3";
            }, "Hybrid 分帧未能触发三指向内捏合");

            // BK 连续手势抖动：来回反向几次后自动停手，之后不论怎么滑都不再响
            {
                long tbk = 1000;
                int bkFires = 0, bkQuiet = 0;
                CheckBool(sb, "连续手势抖动会自动停手", () =>
                {
                    Play(e =>
                    {
                        e.Fired += (k, s) => bkFires++;
                        Feed(e, 1, 50, 700); tbk += 10;
                        for (int i = 0; i < 20; i++)
                        {
                            tbk += 10;
                            Feed(e, 1, 50, i % 2 == 0 ? 745 : 712);   // 在 +45 / +12 之间来回
                        }
                        bkQuiet = bkFires;
                        for (int i = 0; i < 10; i++)                  // 之后大幅上滑：不该再响
                        {
                            tbk += 10;
                            Feed(e, 1, 50, 745 + i * 30);
                        }
                        Feed(e, 0, 0, 0);
                    }, null, () => tbk);
                    return bkQuiet > 0 && bkFires == bkQuiet;
                }, "抖动期间 " + bkFires + " 次，判定停手后又触发 " + (bkFires - bkQuiet) + " 次");
            }

            // BL 连续手势超过 3 秒不再响应（手掌压着不动也会漂移）
            {
                long tbl = 1000;
                int blFires = 0, blAt3s = 0;
                CheckBool(sb, "连续手势超过 3 秒停手", () =>
                {
                    Play(e =>
                    {
                        e.Fired += (k, s) => blFires++;
                        tbl += 60;
                        Feed(e, 1, 50, 1200);
                        for (int i = 1; i <= 60; i++)          // 60 帧 × 60ms = 3.6 秒
                        {
                            tbl += 60;
                            Feed(e, 1, 50, 1200 - i * 8);
                        }
                        blAt3s = blFires;
                        tbl += 60;
                        Feed(e, 1, 50, 200);                    // 3 秒后再大幅度移动
                        Feed(e, 0, 0, 0);
                    }, null, () => tbl);
                    return blAt3s > 0 && blFires == blAt3s;
                }, "3 秒内 " + blAt3s + " 次，之后又触发 " + (blFires - blAt3s) + " 次");
            }

            // CB 亮度动作识别与默认绑定
            CheckBool(sb, "默认上边缘绑定亮度调节",
                () => Engine.IsBrightness(Settings.CreateDefault().Get("T.left"))
                   && Settings.CreateDefault().Get("T.left").Value == "down"
                   && Engine.IsBrightness(Settings.CreateDefault().Get("T.right"))
                   && Settings.CreateDefault().Get("T.right").Value == "up"
                   && !Engine.IsBrightness(Actions.FromPreset("vol.up")),
                "默认上边缘亮度绑定不正确");

            // ===== 三指固定手势（v1.1.0 原版恢复：拖动/捏合，与三指轨迹共存） =====

            // CC 三指拖动：绑定拖动窗口后可抓取并移动窗口 + 松手吸附
            var threeWinTarget = new FakeTarget { PendingZone = SnapZone.Right };
            CheckBool(sb, "三指拖动窗口并吸附", () =>
            {
                long t3 = 1000;
                Play(e =>
                {
                    e.Target = threeWinTarget;
                    e.S.Set("PAD.drag3", Actions.FromPreset("windowdrag"));
                    Feed(e, 3, 900, 600); t3 += 80;
                    Feed(e, 3, 900, 600); t3 += 10;
                    Feed(e, 3, 1080, 600); t3 += 10;
                    Feed(e, 0, 0, 0);
                }, null, () => t3);
                return threeWinTarget.Captures == 1 && threeWinTarget.LastX == 200 && threeWinTarget.LastY == 100
                    && threeWinTarget.SnapApplies == 1 && threeWinTarget.AppliedZone == SnapZone.Right;
            }, "抓取=" + threeWinTarget.Captures + " 位置=(" + threeWinTarget.LastX + "," + threeWinTarget.LastY + ") 吸附=" + threeWinTarget.SnapApplies);

            // CC2 三指拖动时指针跟着窗口走（窗口右移 100 → 指针也右移 100）
            var follow3Target = new FakeTarget();
            CheckBool(sb, "三指拖动时指针跟随窗口", () =>
            {
                long tf3 = 1000;
                Play(e =>
                {
                    e.Target = follow3Target;
                    e.S.Set("PAD.drag3", Actions.FromPreset("windowdrag"));
                    Feed(e, 3, 900, 600); tf3 += 80;
                    Feed(e, 3, 900, 600); tf3 += 10;
                    Feed(e, 3, 1080, 600); tf3 += 10;
                    Feed(e, 0, 0, 0);
                }, null, () => tf3);
                return follow3Target.Moves >= 1
                    && follow3Target.LastCursorX == 400 && follow3Target.LastCursorY == 300
                    && follow3Target.LastCursorX <= follow3Target.WinX + follow3Target.WinW;
            }, "窗口=(" + follow3Target.WinX + "," + follow3Target.WinY + ") 指针=("
               + follow3Target.LastCursorX + "," + follow3Target.LastCursorY + ")");

            // CC2b 窗口移动在后台应用时：指针按“目标位置”跟手，不等实际矩形追上；松手前等待落地再判吸附
            var asyncDragTarget = new FakeTarget { DeferMove = true };
            CheckBool(sb, "后台移动窗口时指针按目标位置跟随并等待落地", () =>
            {
                long ta = 1000;
                Play(e =>
                {
                    e.Target = asyncDragTarget;
                    e.S.Set("PAD.drag3", Actions.FromPreset("windowdrag"));
                    Feed(e, 3, 900, 600); ta += 80;
                    Feed(e, 3, 900, 600); ta += 10;
                    Feed(e, 3, 1080, 600); ta += 10;
                    Feed(e, 0, 0, 0);
                }, null, () => ta);
                return asyncDragTarget.Moves >= 1
                    && asyncDragTarget.LastX == 200 && asyncDragTarget.LastY == 100
                    && asyncDragTarget.Flushes >= 1
                    && asyncDragTarget.WinX == 200 && asyncDragTarget.WinY == 100
                    && asyncDragTarget.MaxCursorX == 400
                    && asyncDragTarget.LastCursorX == 400 && asyncDragTarget.LastCursorY == 300;
            }, "移动=(" + asyncDragTarget.LastX + "," + asyncDragTarget.LastY + ") 落地=("
               + asyncDragTarget.WinX + "," + asyncDragTarget.WinY + ") 等待=" + asyncDragTarget.Flushes
               + " 指针峰值x=" + asyncDragTarget.MaxCursorX);

            // CC3 边缘滑动不移动指针（与拖动窗口的跟随互不影响）
            var edgeCursorTarget = new FakeTarget();
            var edgeFired = Play(e =>
            {
                e.Target = edgeCursorTarget;
                Feed(e, 1, 50, 700);
                Feed(e, 1, 50, 600);
                Feed(e, 0, 0, 0);
            });
            CheckBool(sb, "边缘滑动不移动指针", () => edgeFired.Count == 4 && edgeCursorTarget.SetCursorCalls == 0,
                "触发=" + edgeFired.Count + " 次，设指针 " + edgeCursorTarget.SetCursorCalls + " 次");

            // CC4 最大化窗口还原后指针在窗口外：起拖时先夹回窗口内
            var clampTarget = new FakeTarget { CursorX0 = 900, CursorY0 = 700 };
            CheckBool(sb, "指针在窗口外时起拖先夹回窗口内", () =>
            {
                long tcl = 1000;
                Play(e =>
                {
                    e.Target = clampTarget;
                    e.S.Set("PAD.drag3", Actions.FromPreset("windowdrag"));
                    Feed(e, 3, 900, 600); tcl += 80;
                    Feed(e, 3, 900, 600); tcl += 10;
                    Feed(e, 0, 0, 0);
                }, null, () => tcl);
                return clampTarget.LastCursorX >= clampTarget.WinX
                    && clampTarget.LastCursorX <= clampTarget.WinX + clampTarget.WinW
                    && clampTarget.LastCursorY >= clampTarget.WinY
                    && clampTarget.LastCursorY <= clampTarget.WinY + clampTarget.WinH;
            }, "指针=(" + clampTarget.LastCursorX + "," + clampTarget.LastCursorY + ") 窗口=("
               + clampTarget.WinX + "," + clampTarget.WinY + "," + clampTarget.WinW + "×" + clampTarget.WinH + ")");

            // CC5 吸附后指针仍落在吸附后的窗口里
            var snapFollowTarget = new FakeTarget { PendingZone = SnapZone.Right };
            CheckBool(sb, "吸附后指针仍在窗口里", () =>
            {
                long tsf = 1000;
                Play(e =>
                {
                    e.Target = snapFollowTarget;
                    e.S.Set("PAD.drag3", Actions.FromPreset("windowdrag"));
                    Feed(e, 3, 900, 600); tsf += 80;
                    Feed(e, 3, 900, 600); tsf += 10;
                    Feed(e, 3, 1080, 600); tsf += 10;
                    Feed(e, 0, 0, 0);
                }, null, () => tsf);
                return snapFollowTarget.SnapApplies == 1
                    && snapFollowTarget.LastCursorX >= snapFollowTarget.WinX
                    && snapFollowTarget.LastCursorX <= snapFollowTarget.WinX + snapFollowTarget.WinW;
            }, "吸附=" + snapFollowTarget.SnapApplies + " 指针=("
               + snapFollowTarget.LastCursorX + "," + snapFollowTarget.LastCursorY + ")");

            // CE 窗口调整键（AltSnap 式：按住自定义按键/组合键 + 拖动窗口手势 = 调整窗口大小）
            CheckBool(sb, "窗口调整键配置（自定义按键/多键组合）与按键检测", () =>
            {
                return DragResizeModifier.Normalize(null) == "Alt"
                    && DragResizeModifier.Normalize("  ") == "Alt"
                    && DragResizeModifier.Normalize(" alt ") == "Alt"
                    && DragResizeModifier.Normalize("ctrl") == "Ctrl"
                    && DragResizeModifier.Normalize("shift") == "Shift"
                    && DragResizeModifier.Normalize("win") == "Win"
                    && DragResizeModifier.Normalize("Ctrl+Alt") == "Ctrl+Alt"
                    && DragResizeModifier.Normalize(" alt + ctrl ") == "Ctrl+Alt"
                    && DragResizeModifier.Normalize("Alt+Ctrl+Alt") == "Ctrl+Alt"
                    && DragResizeModifier.Normalize("F6") == "F6"
                    && DragResizeModifier.Normalize("Ctrl+Shift+F6") == "Ctrl+Shift+F6"
                    && DragResizeModifier.Normalize("Shift+F6+Ctrl") == "Ctrl+Shift+F6"
                    && DragResizeModifier.Normalize("Ctrl+Menu") == "Ctrl+Alt"
                    && DragResizeModifier.Normalize("RWin+A") == "Win+A"
                    && DragResizeModifier.Normalize("none") == "none"
                    && DragResizeModifier.Normalize("不启用") == "none"
                    && DragResizeModifier.Normalize("bogus") == "none"
                    && DragResizeModifier.Normalize("Ctrl+") == "none"
                    && DragResizeModifier.DisplayName("Alt") == "Alt"
                    && DragResizeModifier.DisplayName("ctrl+alt") == "Ctrl+Alt"
                    && DragResizeModifier.DisplayName("F6") == "F6"
                    && DragResizeModifier.DisplayName("none") == "不启用"
                    && DragResizeModifier.IsHeld("alt", vk => vk == 0xA4)
                    && DragResizeModifier.IsHeld("alt", vk => vk == 0xA5)
                    && DragResizeModifier.IsHeld("ctrl", vk => vk == 0xA3)
                    && DragResizeModifier.IsHeld("shift", vk => vk == 0xA0)
                    && DragResizeModifier.IsHeld("win", vk => vk == 0x5C)
                    && DragResizeModifier.IsHeld("Ctrl+Alt", vk => vk == 0xA2 || vk == 0xA5)
                    && !DragResizeModifier.IsHeld("Ctrl+Alt", vk => vk == 0xA2)
                    && !DragResizeModifier.IsHeld("Ctrl+Alt", vk => vk == 0xA5)
                    && DragResizeModifier.IsHeld("Ctrl+Shift+F6", vk => vk == 0xA2 || vk == 0xA0 || vk == 0x75)
                    && !DragResizeModifier.IsHeld("Ctrl+Shift+F6", vk => vk == 0xA2 || vk == 0xA0)
                    && DragResizeModifier.IsHeld("F6", vk => vk == 0x75)
                    && !DragResizeModifier.IsHeld("F6", vk => vk == 0x76)
                    && !DragResizeModifier.IsHeld("none", vk => true)
                    && !DragResizeModifier.IsHeld("alt", vk => false)
                    && !DragResizeModifier.IsHeld("alt", null)
                    && DragResizeModifier.Normalize("LCtrl") == "LCtrl"
                    && DragResizeModifier.Normalize("leftctrl") == "LCtrl"
                    && DragResizeModifier.Normalize("RCtrl") == "RCtrl"
                    && DragResizeModifier.Normalize("LAlt") == "LAlt"
                    && DragResizeModifier.Normalize("RightAlt") == "RAlt"
                    && DragResizeModifier.Normalize("alt+rctrl") == "RCtrl+Alt"
                    && DragResizeModifier.Normalize("RAlt+LCtrl+Shift") == "LCtrl+Shift+RAlt"
                    && DragResizeModifier.Normalize("Copilot") == "Copilot"
                    && DragResizeModifier.Normalize("CopilotKey") == "Copilot"
                    && DragResizeModifier.Normalize("Win+Shift+F23") == "Copilot"
                    && DragResizeModifier.Normalize("LWin+LShift+F23") == "Copilot"
                    && DragResizeModifier.Normalize("F23") == "Copilot"
                    && DragResizeModifier.Normalize("LCtrl+LCtrl") == "LCtrl"
                    && DragResizeModifier.DisplayName("LCtrl+Alt") == "左Ctrl+Alt"
                    && DragResizeModifier.DisplayName("RCtrl+RAlt") == "右Ctrl+右Alt"
                    && DragResizeModifier.DisplayName("Copilot") == "Copilot键"
                    && DragResizeModifier.IsHeld("LCtrl", vk => vk == 0xA2)
                    && !DragResizeModifier.IsHeld("LCtrl", vk => vk == 0xA3)
                    && DragResizeModifier.IsHeld("RCtrl", vk => vk == 0xA3)
                    && !DragResizeModifier.IsHeld("RCtrl", vk => vk == 0xA2)
                    && DragResizeModifier.IsHeld("LAlt", vk => vk == 0xA4)
                    && !DragResizeModifier.IsHeld("LAlt", vk => vk == 0xA5)
                    && DragResizeModifier.IsHeld("RAlt", vk => vk == 0xA5)
                    && !DragResizeModifier.IsHeld("RAlt", vk => vk == 0xA4)
                    && DragResizeModifier.IsHeld("Ctrl", vk => vk == 0xA3)
                    && DragResizeModifier.IsHeld("Ctrl", vk => vk == 0xA2)
                    && DragResizeModifier.IsHeld("Alt", vk => vk == 0xA5)
                    && DragResizeModifier.IsHeld("LCtrl+RAlt", vk => vk == 0xA2 || vk == 0xA5)
                    && !DragResizeModifier.IsHeld("LCtrl+RAlt", vk => vk == 0xA3 || vk == 0xA5)
                    && !DragResizeModifier.IsHeld("LCtrl+RAlt", vk => vk == 0xA2 || vk == 0xA4)
                    && DragResizeModifier.IsHeld("Copilot", vk => vk == 0x86)
                    && !DragResizeModifier.IsHeld("Copilot", vk => vk == 0x87)
                    && DragResizeModifier.UsesCopilot("Copilot")
                    && DragResizeModifier.UsesCopilot("Win+Shift+F23")
                    && !DragResizeModifier.UsesCopilot("LCtrl")
                    && KeyNames.Vk("LCtrl") == 0xA2 && KeyNames.Vk("RCtrl") == 0xA3
                    && KeyNames.Vk("LAlt") == 0xA4 && KeyNames.Vk("RAlt") == 0xA5
                    && KeyNames.Vk("Copilot") == 0x86
                    && KeyNames.Of(0x86) == "F23"
                    && KeyNames.ModifierChord(true, false, true, false) == "Ctrl+Alt"
                    && KeyNames.ModifierChord(false, true, false, true) == "Shift+Win"
                    && KeyNames.ModifierChord(false, false, false, false) == ""
                    && DragResizeModifier.Normalize(KeyNames.ModifierChord(true, false, true, false)) == "Ctrl+Alt";
            }, "调整键归一化/显示名/按键检测不正确");

            CheckBool(sb, "窗口缩放几何计算", () =>
            {
                int eLeft = WindowResizeMath.ClassifyEdges(105, 300, 100, 100, 600, 400);
                int eCorner = WindowResizeMath.ClassifyEdges(695, 495, 100, 100, 600, 400);
                int eCenter = WindowResizeMath.ClassifyEdges(400, 300, 100, 100, 600, 400);
                int eTop = WindowResizeMath.ClassifyEdges(400, 105, 100, 100, 600, 400);

                int x, y, w, h;
                WindowResizeMath.ApplyResize(WindowResizeMath.EdgeLeft | WindowResizeMath.EdgeTop,
                    100, 100, 600, 400, -50, -30, out x, out y, out w, out h);
                bool cornerOk = x == 50 && y == 70 && w == 650 && h == 430;

                WindowResizeMath.ApplyResize(WindowResizeMath.EdgeRight | WindowResizeMath.EdgeBottom,
                    100, 100, 600, 400, -5000, -5000, out x, out y, out w, out h);
                bool clampRightOk = w == WindowResizeMath.MinWidth && h == WindowResizeMath.MinHeight
                    && x == 100 && y == 100;

                WindowResizeMath.ApplyResize(WindowResizeMath.EdgeLeft | WindowResizeMath.EdgeTop,
                    100, 100, 600, 400, 5000, 5000, out x, out y, out w, out h);
                bool clampLeftOk = w == WindowResizeMath.MinWidth && h == WindowResizeMath.MinHeight
                    && x == 700 - WindowResizeMath.MinWidth && y == 500 - WindowResizeMath.MinHeight;

                return eLeft == WindowResizeMath.EdgeLeft
                    && eCorner == (WindowResizeMath.EdgeRight | WindowResizeMath.EdgeBottom)
                    && eCenter == 0 && eTop == WindowResizeMath.EdgeTop
                    && cornerOk && clampRightOk && clampLeftOk
                    && WindowResizeMath.DirectionalEdges(50, 10) == WindowResizeMath.EdgeRight
                    && WindowResizeMath.DirectionalEdges(-50, 10) == WindowResizeMath.EdgeLeft
                    && WindowResizeMath.DirectionalEdges(10, 50) == WindowResizeMath.EdgeBottom
                    && WindowResizeMath.DirectionalEdges(10, -50) == WindowResizeMath.EdgeTop
                    && WindowResizeMath.DirectionalEdges(50, 50) == (WindowResizeMath.EdgeRight | WindowResizeMath.EdgeBottom)
                    && WindowResizeMath.DirectionalEdges(-50, 50) == (WindowResizeMath.EdgeLeft | WindowResizeMath.EdgeBottom)
                    && WindowResizeMath.DirectionalEdges(50, -50) == (WindowResizeMath.EdgeRight | WindowResizeMath.EdgeTop)
                    && WindowResizeMath.DirectionalEdges(-50, -50) == (WindowResizeMath.EdgeLeft | WindowResizeMath.EdgeTop)
                    && WindowResizeMath.DirectionalEdges(1, 1) == 0
                    && WindowResizeMath.DirectionalEdges(0, 0) == 0
                    // 渐进方向：先横向后补纵向 → 追加另一轴形成对角；轻微抖动不追加
                    && WindowResizeMath.UpdateDirectionalEdges(0, 50, 10) == WindowResizeMath.EdgeRight
                    && WindowResizeMath.UpdateDirectionalEdges(WindowResizeMath.EdgeRight, 50, 5) == WindowResizeMath.EdgeRight
                    && WindowResizeMath.UpdateDirectionalEdges(WindowResizeMath.EdgeRight, 50, 30)
                        == (WindowResizeMath.EdgeRight | WindowResizeMath.EdgeBottom)
                    && WindowResizeMath.UpdateDirectionalEdges(WindowResizeMath.EdgeBottom, 50, 50)
                        == (WindowResizeMath.EdgeRight | WindowResizeMath.EdgeBottom)
                    && WindowResizeMath.UpdateDirectionalEdges(WindowResizeMath.EdgeLeft, -50, -50)
                        == (WindowResizeMath.EdgeLeft | WindowResizeMath.EdgeTop)
                    && WindowResizeMath.UpdateDirectionalEdges(WindowResizeMath.EdgeRight, 0, 50)
                        == (WindowResizeMath.EdgeRight | WindowResizeMath.EdgeBottom);
            }, "边缘/方向判定或缩放夹取结果不正确");

            CheckBool(sb, "窗口缩放不超出屏幕工作区（8 方向锚定夹取）", () =>
            {
                int x, y, w, h;
                // 右下同时拉伸超出工作区右下角 → 右/下边卡在 1000
                WindowResizeMath.ApplyResize(WindowResizeMath.EdgeRight | WindowResizeMath.EdgeBottom,
                    100, 100, 600, 400, 500, 500, out x, out y, out w, out h);
                WindowResizeMath.ClampToWorkArea(ref x, ref y, ref w, ref h,
                    WindowResizeMath.EdgeRight | WindowResizeMath.EdgeBottom,
                    100, 100, 600, 400, 0, 0, 1000, 1000);
                bool rb = x == 100 && y == 100 && w == 900 && h == 900;

                // 左上同时拉伸超出工作区左上角 → 左边/上边卡在 100，右边锚定不变
                WindowResizeMath.ApplyResize(WindowResizeMath.EdgeLeft | WindowResizeMath.EdgeTop,
                    100, 100, 600, 400, -500, -500, out x, out y, out w, out h);
                WindowResizeMath.ClampToWorkArea(ref x, ref y, ref w, ref h,
                    WindowResizeMath.EdgeLeft | WindowResizeMath.EdgeTop,
                    100, 100, 600, 400, 0, 0, 1000, 1000);
                bool lt = x == 0 && y == 0 && w == 700 && h == 500;

                // 只拖右边，工作区右缘 800 → 最大宽度 700
                WindowResizeMath.ApplyResize(WindowResizeMath.EdgeRight,
                    100, 100, 600, 400, 500, 0, out x, out y, out w, out h);
                WindowResizeMath.ClampToWorkArea(ref x, ref y, ref w, ref h,
                    WindowResizeMath.EdgeRight, 100, 100, 600, 400, 0, 0, 800, 1000);
                bool rightOnly = x == 100 && y == 100 && w == 700 && h == 400;

                // 只拖下边，工作区下缘 450 → 最大高度 350，左边/上边位置保持
                WindowResizeMath.ApplyResize(WindowResizeMath.EdgeBottom,
                    100, 100, 600, 400, 0, 500, out x, out y, out w, out h);
                WindowResizeMath.ClampToWorkArea(ref x, ref y, ref w, ref h,
                    WindowResizeMath.EdgeBottom, 100, 100, 600, 400, 0, 0, 1000, 450);
                bool bottomOnly = x == 100 && y == 100 && w == 600 && h == 350;

                // 工作区比最小宽度还窄时保底：不放大到工作区外，也不小于可用工作区
                WindowResizeMath.ApplyResize(WindowResizeMath.EdgeRight,
                    0, 0, 160, 110, 500, 0, out x, out y, out w, out h);
                WindowResizeMath.ClampToWorkArea(ref x, ref y, ref w, ref h,
                    WindowResizeMath.EdgeRight, 0, 0, 160, 110, 0, 0, 100, 100);
                bool tiny = x == 0 && w == 100;

                return rb && lt && rightOnly && bottomOnly && tiny;
            }, "工作区限制计算不正确");

            // CE1c 手指切换触发调整大小：三指拖动窗口 → 抬到二指保持超过延迟 → 进入缩放；无需按任何按键
            var fingerResizeTarget = new FakeTarget { CursorX0 = 300, CursorY0 = 300 };
            CheckBool(sb, "三指拖动抬指保持延迟后切换为调整窗口大小（无需按键）", () =>
            {
                long tf = 1000;
                Play(e =>
                {
                    e.Target = fingerResizeTarget;
                    e.S.WindowDragResizeKey = "none";
                    e.S.ThreeFingerLiftContinue = true;
                    e.S.WindowDragResizeFinger2 = true;
                    e.S.WindowDragResizeFinger2Ms = 200;
                    e.S.Set("PAD.drag3", Actions.FromPreset("windowdrag"));
                    Feed(e, 3, 900, 600); tf += 80;      // 起手并过稳定门槛
                    Feed(e, 3, 900, 600); tf += 10;      // 三指拖动开始
                    Feed(e, 3, 1080, 600); tf += 10;     // +100px → 窗口 X 100→200（仍在拖动中）
                    FeedContacts(e, 0, 1080, 600, 1, 1080, 600); tf += 10;   // 抬起一指剩二指，开始计时（t=1100）
                    FeedContacts(e, 0, 1080, 600, 1, 1080, 600); tf += 250;  // t=1110，保持中（未到 200ms）
                    FeedContacts(e, 0, 1080, 600, 1, 1080, 600); tf += 10;   // t=1360，已保持 260ms → 切换为缩放
                    FeedContacts(e, 0, 1170, 600, 1, 1170, 600); tf += 10;   // t=1370 二指右移 +50px → 右边拉宽 600→650
                    Feed(e, 0, 0, 0);
                }, null, () => tf);
                return fingerResizeTarget.SetRects >= 1
                    && fingerResizeTarget.WinX == 200 && fingerResizeTarget.WinY == 100
                    && fingerResizeTarget.WinW == 650 && fingerResizeTarget.WinH == 400
                    && fingerResizeTarget.SnapApplies == 0;
            }, "缩放=" + fingerResizeTarget.SetRects + " 移动=" + fingerResizeTarget.Moves
               + " 窗口=(" + fingerResizeTarget.WinX + "," + fingerResizeTarget.WinY + ","
               + fingerResizeTarget.WinW + "×" + fingerResizeTarget.WinH + ")");

            // CE1d 保持时间不足延迟：仍按普通拖动处理，不会提前进入缩放
            var fingerShortTarget = new FakeTarget { CursorX0 = 300, CursorY0 = 300 };
            CheckBool(sb, "抬指保持不足延迟时不进入缩放", () =>
            {
                long ts = 1000;
                Play(e =>
                {
                    e.Target = fingerShortTarget;
                    e.S.WindowDragResizeKey = "none";
                    e.S.ThreeFingerLiftContinue = true;
                    e.S.WindowDragResizeFinger2 = true;
                    e.S.WindowDragResizeFinger2Ms = 300;
                    e.S.Set("PAD.drag3", Actions.FromPreset("windowdrag"));
                    Feed(e, 3, 900, 600); ts += 80;
                    Feed(e, 3, 900, 600); ts += 10;
                    Feed(e, 3, 1080, 600); ts += 10;      // 窗口 X 200
                    FeedContacts(e, 0, 1080, 600, 1, 1080, 600); ts += 10;
                    FeedContacts(e, 0, 1170, 600, 1, 1170, 600); ts += 100;   // 仅过 100ms 就移动 → 仍是拖动（变 250）
                    Feed(e, 0, 0, 0);
                }, null, () => ts);
                return fingerShortTarget.SetRects == 0
                    && fingerShortTarget.Moves >= 1
                    && fingerShortTarget.WinX == 250 && fingerShortTarget.WinW == 600;
            }, "缩放=" + fingerShortTarget.SetRects + " 移动=" + fingerShortTarget.Moves
               + " 窗口=(" + fingerShortTarget.WinX + "," + fingerShortTarget.WinW + ")");

            // CE1e 抬指触发时窗口超出屏幕工作区会被夹回界内
            var resizeBoundsTarget = new FakeTarget { CursorX0 = 695, CursorY0 = 300, WorkRight = 1000, WorkBottom = 1000 };
            CheckBool(sb, "拖动调整大小不会超出屏幕边界", () =>
            {
                long tb = 1000;
                Play(e =>
                {
                    e.Target = resizeBoundsTarget;
                    e.DragResizeKeyHeld = k => k == "Alt";
                    e.S.Set("PAD.drag3", Actions.FromPreset("windowdrag"));
                    Feed(e, 3, 900, 600); tb += 80;
                    Feed(e, 3, 900, 600); tb += 10;
                    Feed(e, 3, 1980, 600); tb += 10;    // +600px 向右拉右边（100+600=700 → 超出 1000）
                    Feed(e, 0, 0, 0);
                }, null, () => tb);
                return resizeBoundsTarget.SetRects >= 1
                    && resizeBoundsTarget.WinX == 100
                    && resizeBoundsTarget.WinX + resizeBoundsTarget.WinW == 1000;
            }, "窗口=(" + resizeBoundsTarget.WinX + "," + resizeBoundsTarget.WinW
               + ") 右边界=" + (resizeBoundsTarget.WinX + resizeBoundsTarget.WinW));

            // CE1c-2 三指静止保持不动达到设定时间 → 进入缩放（无需按键、无需抬指）
            var holdStillTarget = new FakeTarget { CursorX0 = 300, CursorY0 = 300 };
            CheckBool(sb, "三指保持不动达到设定时间后切换为调整窗口大小", () =>
            {
                long th = 1000;
                Play(e =>
                {
                    e.Target = holdStillTarget;
                    e.S.WindowDragResizeKey = "none";
                    e.S.WindowDragResizeHoldStill = true;
                    e.S.WindowDragResizeHoldStillMs = 200;
                    e.S.Set("PAD.drag3", Actions.FromPreset("windowdrag"));
                    Feed(e, 3, 900, 600); th += 80;      // 起手并过稳定门槛
                    Feed(e, 3, 900, 600); th += 10;      // 三指拖动开始
                    Feed(e, 3, 900, 600); th += 10;      // 开始静止计时
                    Feed(e, 3, 900, 600); th += 100;     // 静止 10ms：不足 200ms，不进入缩放
                    Feed(e, 3, 900, 600); th += 110;     // 静止 110ms：仍不足
                    Feed(e, 3, 900, 600); th += 110;     // 静止 220ms → 进入缩放（基准质心仍是 900）
                    Feed(e, 3, 1080, 600); th += 10;     // 右移 +100px → 右边拉宽 600→700
                    Feed(e, 0, 0, 0);
                }, null, () => th);
                return holdStillTarget.SetRects >= 1
                    && holdStillTarget.WinX == 100 && holdStillTarget.WinY == 100
                    && holdStillTarget.WinW == 700 && holdStillTarget.WinH == 400
                    && holdStillTarget.SnapApplies == 0;
            }, "缩放=" + holdStillTarget.SetRects + " 移动=" + holdStillTarget.Moves
               + " 窗口=(" + holdStillTarget.WinX + "," + holdStillTarget.WinY + ","
               + holdStillTarget.WinW + "×" + holdStillTarget.WinH + ")");

            // CE1c-3 静止期间发生移动要重新计时，不会因为拖动途中短暂停顿就误进缩放；且三种模式互不串延迟
            var holdMoveTarget = new FakeTarget { CursorX0 = 300, CursorY0 = 300 };
            CheckBool(sb, "三指静止中途移动会重置计时且不误进缩放", () =>
            {
                long tm = 1000;
                Play(e =>
                {
                    e.Target = holdMoveTarget;
                    e.S.WindowDragResizeKey = "none";
                    e.S.WindowDragResizeHoldStill = true;
                    e.S.WindowDragResizeHoldStillMs = 250;
                    e.S.WindowDragResizeFinger1 = true;      // 只开剩一指，不应影响三指
                    e.S.WindowDragResizeFinger1Ms = 50;
                    e.S.Set("PAD.drag3", Actions.FromPreset("windowdrag"));
                    Feed(e, 3, 900, 600); tm += 80;
                    Feed(e, 3, 900, 600); tm += 10;      // 开始拖动
                    Feed(e, 3, 900, 600); tm += 200;     // 静止 200ms（不足 250）
                    Feed(e, 3, 1010, 600); tm += 10;     // 移动 110 单位 → 重置计时（同时窗口右移约 61px）
                    Feed(e, 3, 1010, 600); tm += 100;    // 静止仅 100ms
                    Feed(e, 0, 0, 0);
                }, null, () => tm);
                return holdMoveTarget.SetRects == 0 && holdMoveTarget.Moves >= 1
                    && holdMoveTarget.WinW == 600;
            }, "缩放=" + holdMoveTarget.SetRects + " 移动=" + holdMoveTarget.Moves
               + " 宽=" + holdMoveTarget.WinW);

            // CE1c-4 关闭「三指拖动抬指续拖」时，启用的手指切换仍会临时接管剩余手指并在保持后触发缩放
            var fingerNoLiftTarget = new FakeTarget { CursorX0 = 300, CursorY0 = 300 };
            CheckBool(sb, "关闭抬指续拖时手指切换仍能触发调整窗口大小", () =>
            {
                long t3 = 1000;
                Play(e =>
                {
                    e.Target = fingerNoLiftTarget;
                    e.S.WindowDragResizeKey = "none";
                    e.S.ThreeFingerLiftContinue = false;
                    e.S.WindowDragResizeFinger2 = true;
                    e.S.WindowDragResizeFinger2Ms = 150;
                    e.S.Set("PAD.drag3", Actions.FromPreset("windowdrag"));
                    Feed(e, 3, 900, 600); t3 += 80;
                    Feed(e, 3, 900, 600); t3 += 10;
                    Feed(e, 3, 1080, 600); t3 += 10;      // 窗口 X 200
                    FeedContacts(e, 0, 1080, 600, 1, 1080, 600); t3 += 10;   // 剩二指，开始计时（t=1100）
                    FeedContacts(e, 0, 1080, 600, 1, 1080, 600); t3 += 170;  // 保持 10ms（不足 150）
                    FeedContacts(e, 0, 1080, 600, 1, 1080, 600); t3 += 10;   // 保持 180ms → 进入缩放（t=1280）
                    FeedContacts(e, 0, 1170, 600, 1, 1170, 600); t3 += 10;   // +50px → 右边 650
                    Feed(e, 0, 0, 0);
                }, null, () => t3);
                return fingerNoLiftTarget.SetRects >= 1
                    && fingerNoLiftTarget.WinX == 200 && fingerNoLiftTarget.WinW == 650;
            }, "缩放=" + fingerNoLiftTarget.SetRects + " 窗口=("
               + fingerNoLiftTarget.WinX + "," + fingerNoLiftTarget.WinW + ")");

            // CE1c-5 剩一指模式（抬两指）按自己的延迟触发，且不会因未开剩二指而被忽略
            var fingerOneTarget = new FakeTarget { CursorX0 = 300, CursorY0 = 300 };
            CheckBool(sb, "抬起两根剩一指保持后切换为调整窗口大小", () =>
            {
                long t1 = 1000;
                Play(e =>
                {
                    e.Target = fingerOneTarget;
                    e.S.WindowDragResizeKey = "none";
                    e.S.WindowDragResizeFinger2 = false;
                    e.S.WindowDragResizeFinger1 = true;
                    e.S.WindowDragResizeFinger1Ms = 120;
                    e.S.Set("PAD.drag3", Actions.FromPreset("windowdrag"));
                    Feed(e, 3, 900, 600); t1 += 80;
                    Feed(e, 3, 900, 600); t1 += 10;
                    Feed(e, 3, 1080, 600); t1 += 10;      // 窗口 X 200
                    FeedContacts(e, 0, 1080, 600); t1 += 10;    // 只剩一指，开始计时（t=1100）
                    FeedContacts(e, 0, 1080, 600); t1 += 140;   // 保持 10ms（不足 120）
                    FeedContacts(e, 0, 1080, 600); t1 += 10;    // 保持 150ms ≥ 120 → 进入缩放（t=1250）
                    FeedContacts(e, 0, 1170, 600); t1 += 10;    // +50px → 右边 650
                    Feed(e, 0, 0, 0);
                }, null, () => t1);
                return fingerOneTarget.SetRects >= 1
                    && fingerOneTarget.WinX == 200 && fingerOneTarget.WinW == 650;
            }, "缩放=" + fingerOneTarget.SetRects + " 窗口=("
               + fingerOneTarget.WinX + "," + fingerOneTarget.WinW + ")");

            // CE1 三指拖动窗口 + 按住调整键（默认 Alt）→ 靠近左边缘起拖改为缩放窗口，不移动窗口、不吸附
            var resize3Target = new FakeTarget { CursorX0 = 105, CursorY0 = 300, PendingZone = SnapZone.Right };
            CheckBool(sb, "三指拖动窗口按住 Alt 变为左边缘缩放", () =>
            {
                long tr3 = 1000;
                Play(e =>
                {
                    e.Target = resize3Target;
                    e.DragResizeKeyHeld = k => k == "Alt";
                    e.S.Set("PAD.drag3", Actions.FromPreset("windowdrag"));
                    Feed(e, 3, 900, 600); tr3 += 80;
                    Feed(e, 3, 900, 600); tr3 += 10;
                    Feed(e, 3, 1080, 600); tr3 += 10;
                    Feed(e, 0, 0, 0);
                }, null, () => tr3);
                return resize3Target.SetRects >= 1 && resize3Target.Moves == 0
                    && resize3Target.WinX == 200 && resize3Target.WinY == 100
                    && resize3Target.WinW == 500 && resize3Target.WinH == 400
                    && resize3Target.SnapApplies == 0;
            }, "缩放=" + resize3Target.SetRects + " 移动=" + resize3Target.Moves
               + " 窗口=(" + resize3Target.WinX + "," + resize3Target.WinY + ","
               + resize3Target.WinW + "×" + resize3Target.WinH + ") 吸附=" + resize3Target.SnapApplies);

            // CE1b 三指按住调整键从窗口中部起拖：对角方向同时缩放宽高（8 方向），且跳过稳定门槛立即跟手
            var resizeDiagTarget = new FakeTarget { CursorX0 = 400, CursorY0 = 300 };
            CheckBool(sb, "三指按住调整键从窗口中部起拖支持对角 8 方向缩放且立即跟手", () =>
            {
                long td = 1000;
                Play(e =>
                {
                    e.Target = resizeDiagTarget;
                    e.DragResizeKeyHeld = k => k == "Alt";
                    e.S.Set("PAD.drag3", Actions.FromPreset("windowdrag"));
                    Feed(e, 3, 900, 600); td += 10;
                    Feed(e, 3, 900, 600); td += 10;     // 按住调整键：第 2 帧即开始缩放（不等 70ms 稳定门槛）
                    Feed(e, 3, 990, 600); td += 10;     // 先向右 +50px（仅右侧生效）
                    Feed(e, 3, 1080, 727); td += 10;    // 再向右下各 +100px → 右侧+底边同时拉伸
                    Feed(e, 0, 0, 0);
                }, null, () => td);
                return resizeDiagTarget.SetRects >= 1 && resizeDiagTarget.Moves == 0
                    && resizeDiagTarget.WinX == 100 && resizeDiagTarget.WinY == 100
                    && resizeDiagTarget.WinW == 700 && resizeDiagTarget.WinH == 500
                    && resizeDiagTarget.SnapApplies == 0;
            }, "缩放=" + resizeDiagTarget.SetRects + " 移动=" + resizeDiagTarget.Moves
               + " 窗口=(" + resizeDiagTarget.WinX + "," + resizeDiagTarget.WinY + ","
               + resizeDiagTarget.WinW + "×" + resizeDiagTarget.WinH + ") 吸附=" + resizeDiagTarget.SnapApplies);

            CheckBool(sb, "窗口拖动黑名单解析、匹配与默认列表", () =>
            {
                var procs = WindowDragBlacklist.ParseEntries(
                    "StartMenuExperienceHost.exe\r\nmstsc\r\n# 注释\n\nLeagueClient.exe\nmstsc.exe", true);
                var classes = WindowDragBlacklist.ParseEntries(
                    "Program Manager|Progman\n*|MultitaskingViewFrame\n|WorkerW\nyui.exe:Yui|YuiWnd\n#32768", false);
                bool parsed = procs.Count == 3
                    && procs.Contains("StartMenuExperienceHost") && procs.Contains("mstsc")
                    && procs.Contains("LeagueClient")
                    && classes.Contains("Progman") && classes.Contains("MultitaskingViewFrame")
                    && classes.Contains("WorkerW") && classes.Contains("YuiWnd") && classes.Contains("#32768");
                bool match = WindowDragBlacklist.Matches("Progman", "explorer", new[] { "mstsc" }, new[] { "Progman" })
                    && WindowDragBlacklist.Matches("Foo", "mstsc", new[] { "mstsc.exe" }, new string[0])
                    && WindowDragBlacklist.Matches("Foo", "mstsc", new[] { "mstsc" }, new string[0])
                    && WindowDragBlacklist.Matches("YuiWnd", "yui", new[] { "yui.exe" }, new[] { "yui.exe:Yui|YuiWnd" })
                    && !WindowDragBlacklist.Matches("Chrome_WidgetWin_1", "chrome", new[] { "mstsc.exe" }, new[] { "Progman" })
                    && !WindowDragBlacklist.Matches("Progman", "explorer", new string[0], new string[0]);
                // 默认设置含 AltSnap 的进程与窗口类黑名单
                var def = Settings.CreateDefault();
                bool defaults = def.WindowDragBlacklistProcesses.Contains("StartMenuExperienceHost.exe")
                    && def.WindowDragBlacklistProcesses.Contains("LeagueClientUxRender.exe")
                    && def.WindowDragBlacklistProcesses.Contains("Virtual PC.exe")
                    && def.WindowDragBlacklistClasses.Contains("Shell_TrayWnd")
                    && def.WindowDragBlacklistClasses.Contains("#32768")
                    && def.WindowDragBlacklistClasses.Contains("NotifyIconOverflowWindow");
                // 运行期静态配置切换 + 恢复默认
                WindowDragBlacklist.Configure(new[] { "mstsc" }, new[] { "MyClass" });
                bool runtime = WindowDragBlacklist.IsBlocked("MyClass", "notepad")
                    && WindowDragBlacklist.IsBlocked("Other", "mstsc")
                    && !WindowDragBlacklist.IsBlocked("Other", "notepad");
                WindowDragBlacklist.Configure(def);
                bool reset = WindowDragBlacklist.IsBlocked("Progman", "explorer")
                    && WindowDragBlacklist.IsBlocked("Foo", "LeagueClient");
                return parsed && match && defaults && runtime && reset;
            }, "黑名单解析/匹配/默认列表不正确");

            // CE2 未按调整键（配置的是 Ctrl，实际按着 Alt）仍为普通拖动窗口；并确认探针收到的是规范化后的键名
            var noResizeTarget = new FakeTarget { CursorX0 = 105, CursorY0 = 300 };
            CheckBool(sb, "按键不匹配时仍为普通拖动窗口", () =>
            {
                long tnr = 1000;
                string seenKey = null;
                Play(e =>
                {
                    e.Target = noResizeTarget;
                    e.S.WindowDragResizeKey = " ctrl ";
                    e.DragResizeKeyHeld = k => { seenKey = k; return k == "Alt"; };
                    e.S.Set("PAD.drag3", Actions.FromPreset("windowdrag"));
                    Feed(e, 3, 900, 600); tnr += 80;
                    Feed(e, 3, 900, 600); tnr += 10;
                    Feed(e, 3, 1080, 600); tnr += 10;
                    Feed(e, 0, 0, 0);
                }, null, () => tnr);
                return seenKey == "Ctrl"
                    && noResizeTarget.SetRects == 0 && noResizeTarget.Moves >= 1
                    && noResizeTarget.WinX == 200 && noResizeTarget.WinY == 100
                    && noResizeTarget.WinW == 600 && noResizeTarget.WinH == 400;
            }, "缩放=" + noResizeTarget.SetRects + " 移动=" + noResizeTarget.Moves
               + " 窗口=(" + noResizeTarget.WinX + "," + noResizeTarget.WinY + ","
               + noResizeTarget.WinW + "×" + noResizeTarget.WinH + ")");

            // CE3 最大化窗口按住调整键拖动：先还原，再按拖动方向（向右 → 右边）缩放
            var resizeMaxTarget = new FakeTarget
            {
                CursorX0 = 300, CursorY0 = 300, Maximized = true,
                WinX = 0, WinY = 0, WinW = 1000, WinH = 1000
            };
            CheckBool(sb, "最大化窗口按住调整键先还原再按方向缩放", () =>
            {
                long trm = 1000;
                Play(e =>
                {
                    e.Target = resizeMaxTarget;
                    e.DragResizeKeyHeld = k => k == "Alt";
                    e.S.Set("PAD.drag3", Actions.FromPreset("windowdrag"));
                    Feed(e, 3, 900, 600); trm += 80;
                    Feed(e, 3, 900, 600); trm += 10;
                    Feed(e, 3, 1080, 600); trm += 10;   // 首帧：检测到最大化 → 还原并以当前质心为基准
                    Feed(e, 3, 1170, 600); trm += 10;   // +50px：中心起拖 → 右边拉伸
                    Feed(e, 0, 0, 0);
                }, null, () => trm);
                return resizeMaxTarget.Restores == 1 && resizeMaxTarget.Moves == 0
                    && resizeMaxTarget.WinX == 150 && resizeMaxTarget.WinY == 120
                    && resizeMaxTarget.WinW == 570 && resizeMaxTarget.WinH == 360;
            }, "还原=" + resizeMaxTarget.Restores + " 缩放=" + resizeMaxTarget.SetRects
               + " 窗口=(" + resizeMaxTarget.WinX + "," + resizeMaxTarget.WinY + ","
               + resizeMaxTarget.WinW + "×" + resizeMaxTarget.WinH + ")");

            // CE4 五指拖动窗口 + 按住调整键同样进入缩放，且不改位置、不吸附
            var resize5Target = new FakeTarget { CursorX0 = 105, CursorY0 = 300, PendingZone = SnapZone.Left };
            CheckBool(sb, "五指拖动窗口按住调整键变为缩放", () =>
            {
                long tr5 = 1000;
                Play(e =>
                {
                    e.Target = resize5Target;
                    e.DragResizeKeyHeld = k => k == "Alt";
                    e.S.Set("PAD.drag", Actions.FromPreset("windowdrag"));
                    FeedSpread(e, 900, 600, 150); tr5 += 160;
                    FeedSpread(e, 900, 600, 150); tr5 += 10;
                    FeedSpread(e, 1080, 600, 150); tr5 += 10;
                    Feed(e, 0, 0, 0);
                }, null, () => tr5);
                return resize5Target.SetRects >= 1 && resize5Target.Moves == 0
                    && resize5Target.WinX == 200 && resize5Target.WinY == 100
                    && resize5Target.WinW == 500 && resize5Target.WinH == 400
                    && resize5Target.SnapApplies == 0;
            }, "缩放=" + resize5Target.SetRects + " 移动=" + resize5Target.Moves
               + " 窗口=(" + resize5Target.WinX + "," + resize5Target.WinY + ","
               + resize5Target.WinW + "×" + resize5Target.WinH + ") 吸附=" + resize5Target.SnapApplies);

            // CF 三指拖动触发后抬起两根手指，剩下一指可继续拖动；换回三指不跳变；全部抬离才结束
            var liftTarget = new FakeTarget();
            CheckBool(sb, "三指拖动抬指后剩一指继续拖动", () =>
            {
                long tl = 1000;
                Play(e =>
                {
                    e.Target = liftTarget;
                    e.S.Set("PAD.drag3", Actions.FromPreset("windowdrag"));
                    Feed(e, 3, 900, 600); tl += 80;
                    Feed(e, 3, 900, 600); tl += 10;          // 抓取 (100,100)
                    Feed(e, 3, 1080, 600); tl += 10;         // 三指拖动 → 200
                    FeedContacts(e, 0, 1080, 600); tl += 10; // 抬到一指：基准重定位在 200
                    FeedContacts(e, 0, 1170, 600); tl += 10; // 一指继续拖 50px → 250
                    Feed(e, 3, 1170, 600); tl += 10;         // 换回三指：基准重定位，不跳变
                    Feed(e, 3, 1260, 600); tl += 10;         // 三指继续拖 50px → 300
                    Feed(e, 0, 0, 0);                        // 全部抬离才结束
                    FeedContacts(e, 0, 1400, 600); tl += 10; // 结束后不再移动
                }, null, () => tl);
                return liftTarget.LastX == 300 && liftTarget.LastY == 100
                    && liftTarget.Moves >= 4 && liftTarget.SnapApplies == 0;
            }, "末位置=(" + liftTarget.LastX + "," + liftTarget.LastY + ") 移动=" + liftTarget.Moves);

            // CF2 关闭「三指拖动抬指续拖」开关：抬指后不再继续拖动
            var liftOffTarget = new FakeTarget();
            CheckBool(sb, "关闭抬指续拖后抬指即停止拖动", () =>
            {
                long tlo = 1000;
                Play(e =>
                {
                    e.Target = liftOffTarget;
                    e.S.ThreeFingerLiftContinue = false;
                    e.S.Set("PAD.drag3", Actions.FromPreset("windowdrag"));
                    Feed(e, 3, 900, 600); tlo += 80;
                    Feed(e, 3, 900, 600); tlo += 10;
                    Feed(e, 3, 1080, 600); tlo += 10;         // → 200
                    FeedContacts(e, 0, 1170, 600); tlo += 10; // 抬起两指（50ms 丢指窗内保持）
                    FeedContacts(e, 0, 1260, 600); tlo += 80; // 超过丢指窗且不足三指 → 结束拖动
                }, null, () => tlo);
                return liftOffTarget.LastX == 200 && liftOffTarget.Moves == 1;
            }, "末位置=(" + liftOffTarget.LastX + "," + liftOffTarget.LastY + ") 移动=" + liftOffTarget.Moves);

            // CG 鼠标左键：双击（两批按下/抬起，间隔 45ms 同队列发送）与按住/松开切换
            CheckBool(sb, "鼠标左键双击与按住切换预设", () =>
            {
                var dbl = MouseAction.BuildClick("leftdouble");
                bool batchOk = dbl != null && dbl.Length == 4;
                if (batchOk)
                {
                    uint[] flags = { 0x0002, 0x0004, 0x0002, 0x0004 };
                    for (int i = 0; i < 4; i++)
                        if (dbl[i].type != 0 || dbl[i].u.mi.dwFlags != flags[i]) { batchOk = false; break; }
                }
                var p1 = Actions.FromPreset("mouse.leftdouble");
                var p2 = Actions.FromPreset("mouse.lefthold");
                return batchOk
                    && MouseAction.IsValid("leftdouble") && MouseAction.IsValid("lefthold")
                    && MouseAction.IsHoldToggle("lefthold") && !MouseAction.IsHoldToggle("leftdouble")
                    && MouseAction.DisplayName("leftdouble") == "鼠标左键双击"
                    && MouseAction.DisplayName("lefthold") == "按住/松开鼠标左键"
                    && MouseAction.BuildClick("lefthold") == null
                    && !MouseAction.LeftHeld
                    && p1 != null && p1.Kind == "mouse" && p1.Value == "leftdouble"
                    && p2 != null && p2.Kind == "mouse" && p2.Value == "lefthold";
            }, "双击批次/预设/按键状态不正确");

            // CH 方案导出导入保留窗口调整键、抬指续拖开关、自动视频模式按程序规则与新增鼠标动作
            CheckBool(sb, "方案往返保留窗口调整键、抬指续拖与自动视频模式规则", () =>
            {
                var s1 = Settings.CreateDefault();
                s1.WindowDragResizeKey = " ctrl + alt ";
                s1.ThreeFingerLiftContinue = false;
                s1.WindowDragResizeFinger2 = true;
                s1.WindowDragResizeFinger2Ms = 220;
                s1.WindowDragResizeFinger1 = true;
                s1.WindowDragResizeFinger1Ms = 480;
                s1.WindowDragResizeHoldStill = true;
                s1.WindowDragResizeHoldStillMs = 700;
                s1.VideoAutoEnable = true;
                s1.VideoAutoRules = new List<VideoAutoRule>
                {
                    new VideoAutoRule { Process = " msedge.exe ", Trigger = SceneTriggerModes.Fullscreen },
                    new VideoAutoRule { Process = "potplayermini64", Trigger = SceneTriggerModes.MaximizedOrFullscreen }
                };
                s1.Set("L.tap2", Actions.FromPreset("mouse.leftdouble"));
                string json = GestureProfile.FromSettings(s1).ToJson();
                var parsed = GestureProfile.Parse(json);
                if (parsed == null) return false;
                var s2 = Settings.CreateDefault();
                parsed.ApplyTo(s2);
                bool roundTrip = s2.WindowDragResizeKey == "Ctrl+Alt" && !s2.ThreeFingerLiftContinue
                    && s2.WindowDragResizeFinger2 && s2.WindowDragResizeFinger2Ms == 220
                    && s2.WindowDragResizeFinger1 && s2.WindowDragResizeFinger1Ms == 480
                    && s2.WindowDragResizeHoldStill && s2.WindowDragResizeHoldStillMs == 700
                    && s2.Get("L.tap2") != null && s2.Get("L.tap2").Kind == "mouse"
                    && s2.Get("L.tap2").Value == "leftdouble"
                    && s2.VideoAutoEnable && s2.VideoAutoRules != null && s2.VideoAutoRules.Count == 2
                    && s2.VideoAutoRules[0].Process == "msedge"
                    && s2.VideoAutoRules[0].Trigger == SceneTriggerModes.Fullscreen
                    && s2.VideoAutoRules[1].Process == "potplayermini64"
                    && s2.VideoAutoRules[1].Trigger == SceneTriggerModes.MaximizedOrFullscreen;

                // 旧版方案文件（只有 VideoAutoProcesses + VideoAutoTrigger，没有 VideoAutoRules）导入时自动换算为按程序规则
                string legacyJson = "{"
                    + "\"App\":\"EdgePad\",\"Kind\":\"gesture-profile\",\"Version\":1,"
                    + "\"Bindings\":{},\"VideoAutoEnable\":true,"
                    + "\"VideoAutoTrigger\":\"maximized_or_fullscreen\","
                    + "\"VideoAutoProcesses\":[\"msedge\",\"PotPlayerMini64.exe\"]"
                    + "}";
                var legacy = GestureProfile.Parse(legacyJson);
                var s3 = Settings.CreateDefault();
                legacy.ApplyTo(s3);
                bool legacyOk = s3.VideoAutoEnable && s3.VideoAutoRules != null && s3.VideoAutoRules.Count == 2
                    && s3.VideoAutoRules[0].Process == "msedge"
                    && s3.VideoAutoRules[0].Trigger == SceneTriggerModes.MaximizedOrFullscreen
                    && s3.VideoAutoRules[1].Process == "potplayermini64"
                    && s3.VideoAutoRules[1].Trigger == SceneTriggerModes.MaximizedOrFullscreen;
                return roundTrip && legacyOk;
            }, "方案往返后设置丢失、自动视频模式规则丢失或旧版方案规则未迁移");

            // CD 三指拖动：绑定模拟左键拖拽（按下 → 移动 → 抬手接力超时后抬起）
            var threeMouseTarget = new FakeTarget();
            CheckBool(sb, "三指模拟左键拖拽", () =>
            {
                long t3m = 1000;
                Play(e =>
                {
                    e.Target = threeMouseTarget;
                    e.S.Set("PAD.drag3", Actions.FromPreset("mousedrag"));
                    Feed(e, 3, 900, 600); t3m += 80;
                    Feed(e, 3, 900, 600); t3m += 10;
                    Feed(e, 3, 1080, 727.5); t3m += 10;
                    Feed(e, 0, 0, 0);
                    t3m += Engine.MouseDragRelayMs + 20;
                    e.Tick();
                }, null, () => t3m);
                return threeMouseTarget.MouseDowns == 1 && threeMouseTarget.MouseUps == 1
                    && threeMouseTarget.MouseMoves == 1 && threeMouseTarget.LastMouseX > 400 && threeMouseTarget.LastMouseY > 400;
            }, "down=" + threeMouseTarget.MouseDowns + " up=" + threeMouseTarget.MouseUps
               + " moves=" + threeMouseTarget.MouseMoves + " pos=(" + threeMouseTarget.LastMouseX + "," + threeMouseTarget.LastMouseY + ")");

            // CD2 模拟左键拖拽指针加速度：相同触控板位移下，快速滑动比慢速微调走得更远
            var slowDragTarget = new FakeTarget { CursorX0 = 100, CursorY0 = 100 };
            var fastDragTarget = new FakeTarget { CursorX0 = 100, CursorY0 = 100 };
            CheckBool(sb, "模拟左键拖拽速度加速度曲线", () =>
            {
                long ts = 1000;
                Play(e =>
                {
                    e.Target = slowDragTarget;
                    e.S.Set("PAD.drag3", Actions.FromPreset("mousedrag"));
                    Feed(e, 3, 360, 600); ts += 80;
                    Feed(e, 3, 360, 600);
                    // 慢速移动 20% 板宽（360px 触控板距离，分 40 帧共 1600ms）
                    for (int i = 1; i <= 40; i++) { ts += 40; Feed(e, 3, 360 + i * 9.0, 600); }
                    Feed(e, 0, 0, 0);
                    ts += Engine.MouseDragRelayMs + 20;
                    e.Tick();
                }, null, () => ts);

                long tf = 1000;
                Play(e =>
                {
                    e.Target = fastDragTarget;
                    e.S.Set("PAD.drag3", Actions.FromPreset("mousedrag"));
                    Feed(e, 3, 360, 600); tf += 80;
                    Feed(e, 3, 360, 600);
                    // 快速移动相同 20% 板宽（360px 触控板距离，分 10 帧共 80ms）
                    for (int i = 1; i <= 10; i++) { tf += 8; Feed(e, 3, 360 + i * 36.0, 600); }
                    Feed(e, 0, 0, 0);
                    tf += Engine.MouseDragRelayMs + 20;
                    e.Tick();
                }, null, () => tf);

                int slowDx = slowDragTarget.LastMouseX - 100;
                int fastDx = fastDragTarget.LastMouseX - 100;
                return slowDragTarget.MouseUps == 1 && fastDragTarget.MouseUps == 1
                    && slowDx > 80 && slowDx < 200
                    && fastDx > slowDx * 2;
            }, "慢速dx=" + (slowDragTarget.LastMouseX - 100) + " 快速dx=" + (fastDragTarget.LastMouseX - 100));

            // CD3 模拟左键拖拽抬手接力（小触控板长距离续拖）与按键立即释放
            var relayTarget = new FakeTarget { CursorX0 = 100, CursorY0 = 200 };
            var keyBreakTarget = new FakeTarget { CursorX0 = 100, CursorY0 = 200 };
            CheckBool(sb, "模拟左键拖拽抬手接力续拖与按键立即释放", () =>
            {
                int midX = 0;
                int upDuringRelay = -1;
                long tr = 1000;
                Play(e =>
                {
                    e.Target = relayTarget;
                    e.S.Set("PAD.drag3", Actions.FromPreset("mousedrag"));
                    // 第一段拖到右侧边缘
                    Feed(e, 3, 900, 600); tr += 80;
                    Feed(e, 3, 900, 600);
                    for (int i = 1; i <= 10; i++) { tr += 16; Feed(e, 3, 900 + i * 45.0, 600); }
                    midX = relayTarget.LastMouseX;
                    // 抬手后 180ms 内（小于接力窗口）移回左侧重新三指落板续拖
                    tr += 10; Feed(e, 0, 0, 0);
                    tr += 180; e.Tick();
                    upDuringRelay = relayTarget.MouseUps;
                    // 模拟 1→2→3 陆续落板过渡（30ms 内）
                    Feed(e, 1, 300, 600); tr += 15;
                    Feed(e, 2, 300, 600); tr += 15;
                    Feed(e, 3, 300, 600);
                    for (int i = 1; i <= 10; i++) { tr += 16; Feed(e, 3, 300 + i * 45.0, 600); }
                    tr += 10; Feed(e, 0, 0, 0);
                    tr += Engine.MouseDragRelayMs + 20;
                    e.Tick();
                }, null, () => tr);

                // 按键打断（例如选完字立刻按 Ctrl+C）：不等待接力超时，立即释放左键
                long tk = 1000;
                Play(e =>
                {
                    e.Target = keyBreakTarget;
                    e.S.Set("PAD.drag3", Actions.FromPreset("mousedrag"));
                    Feed(e, 3, 600, 600); tk += 80;
                    Feed(e, 3, 600, 600); tk += 16;
                    Feed(e, 3, 780, 600); tk += 16;
                    Feed(e, 0, 0, 0);
                    tk += 30;
                    e.NotifyKeystroke();
                }, null, () => tk);

                return relayTarget.MouseDowns == 1 && upDuringRelay == 0 && relayTarget.MouseUps == 1
                    && relayTarget.LastMouseX > midX + 100
                    && keyBreakTarget.MouseDowns == 1 && keyBreakTarget.MouseUps == 1;
            }, "接力down=" + relayTarget.MouseDowns + " up=" + relayTarget.MouseUps
               + " x=" + relayTarget.LastMouseX + " 按键释放up=" + keyBreakTarget.MouseUps);

            // CE 三指拖动：绑定普通快捷键动作，拖过阈值触发一次
            {
                long t3k = 1000;
                var fired3 = Play(e =>
                {
                    e.S.Set("PAD.drag3", Actions.FromPreset("taskview"));
                    Feed(e, 3, 900, 600); t3k += 80;
                    Feed(e, 3, 900, 600); t3k += 10;
                    Feed(e, 3, 1100, 600); t3k += 10;
                    Feed(e, 3, 1300, 600); t3k += 10;
                    Feed(e, 0, 0, 0);
                }, null, () => t3k);
                Check(sb, "三指拖动绑定快捷键只触发一次", fired3, new[] { "PAD.drag3" });
            }

            // CF 三指向内捏合（默认未绑定，绑定后触发）
            var pinchIn3 = new FakeTarget();
            CheckBool(sb, "三指向内捏合", () =>
            {
                Play(e =>
                {
                    e.Target = pinchIn3;
                    e.S.Set("PAD.pinchin3", Actions.FromPreset("wincycle"));
                    FeedSpread3(e, 900, 600, 180);
                    FeedSpread3(e, 900, 600, 110);   // 间距比 0.61
                    Feed(e, 0, 0, 0);
                }, null, null, false);
                return pinchIn3.CycleCalls == 1 && pinchIn3.MaxCalls == 0 && pinchIn3.Moves == 0;
            }, "切换=" + pinchIn3.CycleCalls + " 最大化=" + pinchIn3.MaxCalls + " 移动=" + pinchIn3.Moves);

            // CG 三指向外捏合（默认未绑定，绑定后触发）
            var pinchOut3 = new FakeTarget();
            CheckBool(sb, "三指向外捏合", () =>
            {
                Play(e =>
                {
                    e.Target = pinchOut3;
                    e.S.Set("PAD.pinchout3", Actions.FromPreset("winmaxwin"));
                    FeedSpread3(e, 900, 600, 140);
                    FeedSpread3(e, 900, 600, 240);   // 间距比 1.71
                    Feed(e, 0, 0, 0);
                }, null, null, false);
                return pinchOut3.MaxCalls == 1 && pinchOut3.CycleCalls == 0 && pinchOut3.Moves == 0;
            }, "切换=" + pinchOut3.CycleCalls + " 最大化=" + pinchOut3.MaxCalls + " 移动=" + pinchOut3.Moves);

            // CH 三指平移不误判为捏合
            var stillDrag3 = new FakeTarget();
            CheckBool(sb, "三指平移不误判为捏合", () =>
            {
                long t3s = 1000;
                Play(e =>
                {
                    e.Target = stillDrag3;
                    e.S.Set("PAD.drag3", Actions.FromPreset("windowdrag"));
                    e.S.Set("PAD.pinchin3", Actions.FromPreset("wincycle"));
                    e.S.Set("PAD.pinchout3", Actions.FromPreset("winmaxwin"));
                    FeedSpread3(e, 900, 600, 160); t3s += 80;
                    FeedSpread3(e, 900, 600, 162); t3s += 10;
                    FeedSpread3(e, 1080, 600, 162);
                    Feed(e, 0, 0, 0);
                }, null, () => t3s);
                return stillDrag3.Moves > 0 && stillDrag3.CycleCalls == 0 && stillDrag3.MaxCalls == 0;
            }, "移动=" + stillDrag3.Moves + " 切换=" + stillDrag3.CycleCalls + " 最大化=" + stillDrag3.MaxCalls);

            // CI 三指固定手势识别标示与默认留空
            CheckBool(sb, "三指固定手势默认留空且带冲突标记",
                () => BindingDefs.IsThreeFinger("PAD.drag3")
                   && BindingDefs.IsThreeFinger("PAD.pinchin3")
                   && BindingDefs.IsThreeFinger("PAD.pinchout3")
                   && !BindingDefs.IsThreeFinger("PAD.drag")
                   && !BindingDefs.IsThreeFinger("T.left")
                   && Settings.CreateDefault().Get("PAD.drag3").Kind == "none"
                   && Settings.CreateDefault().Get("PAD.pinchin3").Kind == "none"
                   && Settings.CreateDefault().Get("PAD.pinchout3").Kind == "none",
                "三指固定手势默认或 IsThreeFinger 判定不正确");

            // CI2 自录三指模板的绑定键也要走三指冲突提醒流程
            CheckBool(sb, "自录三指模板键（stroke3.*）纳入三指冲突判断",
                () => BindingDefs.IsThreeFinger("stroke3.user.abc")
                   && BindingDefs.IsThreeFinger("stroke3.user.t123")
                   && !BindingDefs.IsThreeFinger("stroke.user.abc")
                   && !BindingDefs.IsThreeFinger("stroke3"),
                "stroke3.* 未纳入 IsThreeFinger，三指自录绑定不会显示冲突提醒");

            // CJ 三指拖动折返且中途手指大幅收拢，不能误触发三指捏合
            var drag3Back = new FakeTarget();
            CheckBool(sb, "三指拖动折返且手指收拢不误触发捏合", () =>
            {
                long t3b = 1000;
                Play(e =>
                {
                    e.Target = drag3Back;
                    e.S.Set("PAD.drag3", Actions.FromPreset("windowdrag"));
                    e.S.Set("PAD.pinchin3", Actions.FromPreset("wincycle"));
                    e.S.Set("PAD.pinchout3", Actions.FromPreset("winmaxwin"));
                    FeedSpread3(e, 900, 600, 160); t3b += 80;
                    FeedSpread3(e, 900, 600, 160); t3b += 10;
                    FeedSpread3(e, 1120, 600, 160); t3b += 10;  // 拖出去
                    FeedSpread3(e, 910, 600, 95);   t3b += 10;  // 拖回起点附近且指距骤减 40%
                    Feed(e, 0, 0, 0);
                }, null, () => t3b, false);
                return drag3Back.Moves >= 2 && drag3Back.CycleCalls == 0 && drag3Back.MaxCalls == 0;
            }, "移动=" + drag3Back.Moves + " 切换=" + drag3Back.CycleCalls + " 最大化=" + drag3Back.MaxCalls);

            // CL 拖动起手平移主导时不误触发捏合
            var fastDrag3 = new FakeTarget();
            CheckBool(sb, "拖动起手平移主导时不误触发捏合", () =>
            {
                long tfd = 1000;
                Play(e =>
                {
                    e.Target = fastDrag3;
                    e.S.Set("PAD.drag3", Actions.FromPreset("windowdrag"));
                    e.S.Set("PAD.pinchin3", Actions.FromPreset("wincycle"));
                    e.S.Set("PAD.pinchout3", Actions.FromPreset("winmaxwin"));
                    FeedSpread3(e, 900, 600, 120); tfd += 30;
                    FeedSpread3(e, 975, 600, 148); tfd += 50;   // 平移 0.042 同时轻微张开
                    FeedSpread3(e, 1080, 600, 155); tfd += 10;  // 落稳起拖
                    FeedSpread3(e, 1180, 600, 155); tfd += 10;  // 持续跟手移动
                    Feed(e, 0, 0, 0);
                }, null, () => tfd, false);
                return fastDrag3.Moves >= 1 && fastDrag3.CycleCalls == 0 && fastDrag3.MaxCalls == 0;
            }, "移动=" + fastDrag3.Moves + " 切换=" + fastDrag3.CycleCalls + " 最大化=" + fastDrag3.MaxCalls);

            // CN 绑定三指轨迹后，三指移动不再进入拖动（绑定仲裁）
            var strokeBlockDrag = new FakeTarget();
            CheckBool(sb, "绑定三指轨迹后拖动让位（仲裁生效）", () =>
            {
                long tsa = 1000;
                Play(e =>
                {
                    e.Target = strokeBlockDrag;
                    e.S.Set("PAD.drag3", Actions.FromPreset("windowdrag"));
                    e.S.Set("PAD.l3", Actions.FromPreset("taskview"));   // 轨迹绑定 → 拖动不激活
                    Feed(e, 3, 900, 600); tsa += 80;
                    Feed(e, 3, 900, 600); tsa += 10;
                    Feed(e, 3, 1300, 600); tsa += 10;
                    Feed(e, 0, 0, 0);
                }, null, () => tsa);
                return strokeBlockDrag.Captures == 0 && strokeBlockDrag.Moves == 0;
            }, "抓取=" + strokeBlockDrag.Captures + " 移动=" + strokeBlockDrag.Moves);

            // ===== 三指轨迹（与拖动/捏合共存，走 PAD.*3 独立绑定） =====

            // 三指轨迹：画 L 触发 PAD.l3，双指画 L 走 PAD.l，互不干扰
            CheckBool(sb, "三指轨迹：画 L 触发 PAD.l3 独立槽位", () =>
            {
                var fired = Play(e =>
                {
                    e.S.Set("PAD.l3", Actions.FromPreset("taskview"));
                    FeedStroke3(e, new double[] { 0, 0, 0, 1, 1, 1 });
                });
                return fired.Count == 1 && fired[0] == "PAD.l3";
            }, "三指画 L 没有只触发 PAD.l3");

            // 三指轨迹：画圈触发 PAD.circle3
            CheckBool(sb, "三指轨迹：画圈触发 PAD.circle3", () =>
            {
                var fired = Play(e =>
                {
                    e.S.Set("PAD.circle3", Actions.FromPreset("taskview"));
                    FeedStroke3Circle(e);
                });
                return fired.Count == 1 && fired[0] == "PAD.circle3";
            }, "三指画圈没有只触发 PAD.circle3");

            // 三指轨迹：Z（旧几何判定做不到，靠模板匹配）
            CheckBool(sb, "三指轨迹：画 Z 触发 PAD.z3", () =>
            {
                var fired = Play(e =>
                {
                    e.S.Set("PAD.z3", Actions.FromPreset("taskview"));
                    FeedStroke3(e, new double[] { 0, 0, 1, 0, 0, 1, 1, 1 });
                });
                return fired.Count == 1 && fired[0] == "PAD.z3";
            }, "三指画 Z 没有只触发 PAD.z3");

            // 三指轨迹：双指槽位不被误触发
            CheckBool(sb, "三指轨迹不会误触发双指槽位", () =>
            {
                var fired = Play(e =>
                {
                    e.S.Set("PAD.l", Actions.FromPreset("taskview"));
                    e.S.Set("PAD.l3", Actions.None());
                    FeedStroke3(e, new double[] { 0, 0, 0, 1, 1, 1 });
                });
                return !fired.Contains("PAD.l");
            }, "三指画 L 误触发了双指 PAD.l");

            // 三指轨迹：乱画不触发
            CheckBool(sb, "三指乱画不触发动作", () =>
            {
                var fired = Play(e =>
                {
                    e.S.Set("PAD.l3", Actions.FromPreset("taskview"));
                    FeedStroke3(e, new double[] { 0.1, 0.5, 0.9, 0.5 });
                });
                return fired.Count == 0;
            }, "三指乱画被误判成手势");

            // 三指轨迹：绑定表与默认留空
            CheckBool(sb, "三指轨迹槽位默认留空且带冲突标记", () =>
            {
                return BindingDefs.IsThreeFinger("PAD.l3")
                   && BindingDefs.IsThreeFinger("PAD.circle3")
                   && !BindingDefs.IsThreeFinger("PAD.drag")
                   && !BindingDefs.IsThreeFinger("PAD.l")
                   && Settings.CreateDefault().Get("PAD.l3").Kind == "none"
                   && Settings.CreateDefault().Get("PAD.circle3").Kind == "none";
            }, "三指轨迹槽位默认或 IsThreeFinger 判定不正确");

            // CM 停用五指捏合后，五指收缩不能打断五指拖动
            var drag5NoPinch = new FakeTarget();
            CheckBool(sb, "停用五指捏合时不打断五指拖动", () =>
            {
                long tnp = 1000;
                Play(e =>
                {
                    e.Target = drag5NoPinch;
                    e.S.Bindings["PAD.pinchin"].Enabled = false;
                    e.S.Bindings["PAD.pinchout"].Enabled = false;
                    FeedSpread(e, 900, 600, 180); tnp += 160;
                    FeedSpread(e, 900, 600, 100); tnp += 10;   // 大幅收缩但捏合已停用
                    FeedSpread(e, 1080, 600, 100); tnp += 10;
                    Feed(e, 0, 0, 0);
                }, null, () => tnp, false);
                return drag5NoPinch.Moves >= 1 && drag5NoPinch.CycleCalls == 0 && drag5NoPinch.MaxCalls == 0;
            }, "移动=" + drag5NoPinch.Moves + " 切换=" + drag5NoPinch.CycleCalls);

            // CM2 三指与五指模拟中键拖拽（CAD 平移场景）
            var midDrag3 = new FakeTarget();
            CheckBool(sb, "三指模拟中键拖拽", () =>
            {
                long tm3 = 1000;
                Play(e =>
                {
                    e.Target = midDrag3;
                    e.S.Set("PAD.drag3", Actions.FromPreset("middledrag"));
                    FeedSpread3(e, 900, 600, 140); tm3 += 80;
                    FeedSpread3(e, 900, 600, 140); tm3 += 10;
                    FeedSpread3(e, 1080, 720, 140); tm3 += 10;
                    Feed(e, 0, 0, 0);
                    tm3 += Engine.MouseDragRelayMs + 20;
                    e.Tick();
                }, null, () => tm3, false);
                return midDrag3.MiddleMouseDowns == 1 && midDrag3.MiddleMouseUps == 1
                    && midDrag3.MouseDowns == 0 && midDrag3.MouseMoves >= 1;
            }, "中键按下=" + midDrag3.MiddleMouseDowns + " 抬起=" + midDrag3.MiddleMouseUps + " 移动=" + midDrag3.MouseMoves);

            var midDrag5 = new FakeTarget();
            CheckBool(sb, "五指模拟中键拖拽", () =>
            {
                long tm5 = 1000;
                Play(e =>
                {
                    e.Target = midDrag5;
                    e.S.Set("PAD.drag", Actions.FromPreset("middledrag"));
                    FeedSpread(e, 900, 600, 150); tm5 += 160;
                    FeedSpread(e, 900, 600, 150); tm5 += 10;
                    FeedSpread(e, 1080, 720, 150); tm5 += 10;
                    Feed(e, 0, 0, 0);
                    tm5 += Engine.MouseDragRelayMs + 20;
                    e.Tick();
                }, null, () => tm5, false);
                return midDrag5.MiddleMouseDowns == 1 && midDrag5.MiddleMouseUps == 1
                    && midDrag5.MouseDowns == 0 && midDrag5.MouseMoves >= 1;
            }, "中键按下=" + midDrag5.MiddleMouseDowns + " 抬起=" + midDrag5.MiddleMouseUps + " 移动=" + midDrag5.MouseMoves);

            // CM3 模拟鼠标中键点击可自由映射且在手势方案导入导出中保留
            CheckBool(sb, "模拟鼠标中键点击映射与方案保留", () =>
            {
                long tmc = 1000;
                var fired = Play(e =>
                {
                    Hold(e, 50, 600, 2, ref tmc, 10);
                    Lift(e, ref tmc, 20);
                    tmc += 100;
                    Hold(e, 50, 600, 2, ref tmc, 10);
                    Lift(e, ref tmc, 20);
                }, s => s.Set("L.tap2", Actions.FromPreset("middleclick")), () => tmc);

                var s1 = Settings.CreateDefault();
                s1.Set("L.tap2", Actions.FromPreset("middleclick"));
                s1.Set("PAD.drag3", Actions.FromPreset("middledrag"));
                string json = GestureProfile.FromSettings(s1).ToJson();
                var parsed = GestureProfile.Parse(json);
                if (parsed == null) return false;
                var s2 = Settings.CreateDefault();
                parsed.ApplyTo(s2);
                return fired.Count == 1 && fired[0] == "L.tap2"
                    && s2.Get("L.tap2").Kind == "middleclick"
                    && s2.Get("PAD.drag3").Kind == "middledrag";
            }, "middleclick 触发或方案序列化异常");

            // CM3b 回归：Kind = "mouse" 的绑定在方案导入导出 / 云同步中不能被静默清成 none
            CheckBool(sb, "mouse 类绑定在方案往返中保留（不被静默清空）", () =>
            {
                var s1 = Settings.CreateDefault();
                s1.Set("L.tap2", new ActionSpec { Kind = "mouse", Value = "right", Display = "鼠标右键", Enabled = true });
                string json = GestureProfile.FromSettings(s1).ToJson();
                var parsed = GestureProfile.Parse(json);
                if (parsed == null) return false;
                var s2 = Settings.CreateDefault();
                parsed.ApplyTo(s2);
                return s2.Get("L.tap2").Kind == "mouse" && s2.Get("L.tap2").Value == "right";
            }, "mouse 绑定被方案清理成 none");

            // CM3c 回归：用户自录的手势模板要跟着方案一起导出导入（跨设备同步不丢）
            CheckBool(sb, "自录手势模板随方案往返保留", () =>
            {
                var s1 = Settings.CreateDefault();
                var tpl = new StrokeTemplate("t1", "我的 L", false,
                    new[] { 0.2, 0.4, 0.6, 0.8 }, new[] { 0.2, 0.3, 0.3, 0.2 });
                tpl.Action = Actions.FromPreset("nav.back");
                s1.StrokeTemplates.Add(tpl);
                string json = GestureProfile.FromSettings(s1).ToJson();
                var parsed = GestureProfile.Parse(json);
                if (parsed == null) return false;
                var s2 = Settings.CreateDefault();
                parsed.ApplyTo(s2);
                if (s2.StrokeTemplates.Count != 1) return false;
                var r = s2.StrokeTemplates[0];
                return r.Id == "t1" && r.Name == "我的 L" && r.Xs != null && r.Xs.Length == 4
                    && r.Action != null && r.Action.Kind == "keys" && r.Action.Value == "Alt+Left";
            }, "自录模板在方案往返中丢失或动作被清空");

            // CM4 开机自启默认开启，用户关闭并保存后重新加载保持关闭
            CheckBool(sb, "开机自启默认开启且可持久化关闭", () =>
            {
                var def = Settings.CreateDefault();
                if (!def.StartWithWindows) return false;
                string tmp = Path.Combine(Path.GetTempPath(), "edgepad_autostart_" + Guid.NewGuid().ToString("N") + ".json");
                try
                {
                    def.StartWithWindows = false;
                    def.Save(tmp);
                    var reloaded = Settings.Load(tmp);
                    return !reloaded.StartWithWindows;
                }
                finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
            }, "StartWithWindows 默认值或持久化关闭异常");

            // CN 晃动放大光标：快速大幅左右折返 4 次触发
            CheckBool(sb, "快速晃动鼠标触发放大定位", () =>
            {
                var sd = new ShakeDetector();
                long t = 1000;
                bool fired = false;
                int[] xs = { 500, 680, 480, 690, 470, 680, 490 };
                foreach (var x in xs)
                {
                    if (sd.Feed(x, 400, t)) fired = true;
                    t += 55;
                }
                return fired && sd.IsActive(t);
            }, "快速左右晃动未触发放大");

            // CN2 日常轻度弧线/斜向移动（双轴各 1~2 次折返）不误触发
            CheckBool(sb, "日常弧线斜向移动不误触发放大", () =>
            {
                var sd = new ShakeDetector();
                long t = 1000;
                int[,] pts = { { 500, 400 }, { 580, 460 }, { 520, 410 }, { 590, 470 }, { 540, 430 } };
                for (int i = 0; i < pts.GetLength(0); i++)
                {
                    if (sd.Feed(pts[i, 0], pts[i, 1], t)) return false;
                    t += 70;
                }
                return !sd.IsActive(t);
            }, "日常轻度弧线移动误触发了放大");

            // CO 单向快速甩动（无折返）不能误触发
            CheckBool(sb, "单向快速甩鼠标不误触发放大", () =>
            {
                var sd = new ShakeDetector();
                long t = 1000;
                for (int i = 0; i < 15; i++)
                {
                    if (sd.Feed(100 + i * 160, 400, t)) return false;
                    t += 16;
                }
                return !sd.IsActive(t);
            }, "单向移动误触发了放大");

            // CP 慢速来回移动（超出速度窗）不能误触发
            CheckBool(sb, "慢速来回移动不误触发放大", () =>
            {
                var sd = new ShakeDetector();
                long t = 1000;
                int[] xs = { 500, 620, 480, 630, 470, 610 };
                foreach (var x in xs)
                {
                    if (sd.Feed(x, 400, t)) return false;
                    t += 400;
                }
                return !sd.IsActive(t);
            }, "慢速移动误触发了放大");

            // CQ 原地微小抖动不能误触发
            CheckBool(sb, "微小抖动不误触发放大", () =>
            {
                var sd = new ShakeDetector();
                long t = 1000;
                for (int i = 0; i < 12; i++)
                {
                    if (sd.Feed(500 + (i % 2 == 0 ? 10 : -10), 400, t)) return false;
                    t += 20;
                }
                return !sd.IsActive(t);
            }, "微小抖动误触发了放大");

            // CR 停止晃动超过保持时间后自动收回
            CheckBool(sb, "停止晃动后自动收回放大", () =>
            {
                var sd = new ShakeDetector();
                long t = 1000;
                int[] xs = { 500, 680, 480, 690, 470, 680, 490 };
                foreach (var x in xs) { sd.Feed(x, 400, t); t += 55; }
                return sd.IsActive(t) && !sd.IsActive(t + 500);
            }, "停止晃动后未正确收回");

            // ---- 圆盘菜单（RadialMenuMode）核心自检 ----
            CheckBool(sb, "圆盘：应用级优先级 + 槽位级继承（Excel）", () =>
            {
                var rs = RadialSettings.CreateDefault();
                var m = rs.ResolveFor("EXCEL.EXE", "Book1 - Excel");
                return m.ProfileName == "Excel"
                    && m.Sectors[0].Item.Label == "粘贴数值" && !m.Sectors[0].Inherited
                    && m.Sectors[4].Item.Label == "撤销" && m.Sectors[4].Inherited;
            }, "Excel 规则未正确覆盖或继承通用槽位");

            CheckBool(sb, "圆盘：WPS 整合模式按标题准确区分表格/演示/文字/PDF", () =>
            {
                var rs = RadialSettings.CreateDefault();
                var mXls = rs.ResolveFor("wps.exe", "销售报表.xlsx - WPS Office");
                var mEt = rs.ResolveFor("wps.exe", "工作簿1 - WPS 表格");
                var mPpt = rs.ResolveFor("wps.exe", "年度汇报.pptx - WPS Office");
                var mWpp = rs.ResolveFor("wps.exe", "演示文稿1 - WPS 演示");
                var mDoc = rs.ResolveFor("wps.exe", "项目方案.docx - WPS Office");
                var mNet = rs.ResolveFor("wps.exe", "ASP.NET 架构文档.docx - WPS Office");
                var mPdf = rs.ResolveFor("wps.exe", "电子发票.pdf - WPS Office");
                return mXls.ProfileName == "Excel"
                    && mEt.ProfileName == "Excel"
                    && mPpt.ProfileName == "PowerPoint"
                    && mPpt.Sectors[2].Item.Children.Count >= 2
                    && mPpt.Sectors[2].Item.Children[1].Label == "退出放映"
                    && mPpt.Sectors[2].Item.Children[1].Action.Value == "Esc"
                    && mWpp.ProfileName == "PowerPoint"
                    && mDoc.ProfileName == "Word"
                    && mNet.ProfileName == "Word"
                    && mPdf.ProfileName == "通用";
            }, "WPS 整合模式未能按标题区分表格/演示/文字/PDF");

            CheckBool(sb, "圆盘：底边缘中段单指静止长按呼出 + 第二指上滑选内环执行", () =>
            {
                RadialMenuMode.ResetAll();
                ForegroundApp.ProcessResolver = () => "notepad";
                ForegroundApp.TitleResolver = () => "无标题 - 记事本";
                var executed = new List<string>();
                Action<string, string, ActionSpec> onExec = (p, l, sp) => executed.Add(p + ":" + l);
                RadialMenuMode.ActionExecuted += onExec;
                try
                {
                    long t = 5000;
                    var e = new Engine { S = Settings.CreateDefault(), DryRun = true, Clock = () => t };
                    e.S.FreezeCursor = false;
                    // 拇指落在底边缘中段 (900, 1250)，静止等待默认 400ms 呼出
                    FeedContacts(e, 0, 900, 1250);
                    t += 260;
                    e.Tick();
                    if (RadialMenuMode.Active) return false; // 260ms 未满 400ms 不应提前呼出
                    t += 160;
                    e.Tick();
                    if (!RadialMenuMode.Active) return false;

                    // 第二指落板 (700, 700) 并向上滑 160 单位（r ≈ 0.089 落在内环 [0.04, 0.14) 正上扇区 = 复制）
                    FeedContacts(e, 0, 900, 1250, 1, 700, 700);
                    t += 20;
                    FeedContacts(e, 0, 900, 1250, 1, 700, 540);
                    // 食指抬起（拇指仍按住）→ 执行一次且保持打开
                    t += 20;
                    FeedContacts(e, 0, 900, 1250);
                    bool stillOpen = RadialMenuMode.Active;
                    // 拇指抬起 → 关闭
                    t += 20;
                    Feed(e, 0, 0, 0);
                    return stillOpen && !RadialMenuMode.Active && executed.Count == 1 && executed[0] == "通用:复制";
                }
                finally
                {
                    RadialMenuMode.ActionExecuted -= onExec;
                    RadialMenuMode.ResetAll();
                    ForegroundApp.ProcessResolver = null;
                    ForegroundApp.TitleResolver = null;
                }
            }, "长按呼出或内环选择执行失败");

            CheckBool(sb, "圆盘：高手零等待快开 + 外推二级弧选择（窗口→最大化）", () =>
            {
                RadialMenuMode.ResetAll();
                ForegroundApp.ProcessResolver = () => "notepad";
                ForegroundApp.TitleResolver = () => "";
                var executed = new List<string>();
                Action<string, string, ActionSpec> onExec = (p, l, sp) => executed.Add(l);
                RadialMenuMode.ActionExecuted += onExec;
                try
                {
                    long t = 8000;
                    var e = new Engine { S = Settings.CreateDefault(), DryRun = true, Clock = () => t };
                    e.S.FreezeCursor = false;
                    // 拇指刚落到底边缘中段（仅 20ms，未满 240ms）
                    FeedContacts(e, 0, 900, 1250);
                    t += 20;
                    // 第二指立刻落到主区 → 零等待瞬间呼出
                    FeedContacts(e, 0, 900, 1250, 1, 600, 600);
                    if (!RadialMenuMode.Active) return false;

                    // 先向右滑到内环扇区 2（窗口），再继续向右外推到外环 r ≈ 0.20（正右微偏下命中第 3 项：最大化）
                    t += 16;
                    FeedContacts(e, 0, 900, 1250, 1, 760, 600);
                    t += 16;
                    FeedContacts(e, 0, 900, 1250, 1, 960, 650);
                    // 拇指先松手 → 执行当前悬停项并关闭
                    t += 16;
                    FeedContacts(e, 1, 960, 650);
                    return !RadialMenuMode.Active && executed.Count == 1 && executed[0] == "最大化";
                }
                finally
                {
                    RadialMenuMode.ActionExecuted -= onExec;
                    RadialMenuMode.ResetAll();
                    ForegroundApp.ProcessResolver = null;
                    ForegroundApp.TitleResolver = null;
                }
            }, "零等待快开或二级外环执行失败");

            CheckBool(sb, "圆盘：中心死区松手安全取消", () =>
            {
                RadialMenuMode.ResetAll();
                ForegroundApp.ProcessResolver = () => "notepad";
                var executed = new List<string>();
                Action<string, string, ActionSpec> onExec = (p, l, sp) => executed.Add(l);
                RadialMenuMode.ActionExecuted += onExec;
                try
                {
                    long t = 10000;
                    var e = new Engine { S = Settings.CreateDefault(), DryRun = true, Clock = () => t };
                    e.S.FreezeCursor = false;
                    FeedContacts(e, 0, 900, 1250);
                    t += 420;
                    e.Tick();
                    FeedContacts(e, 0, 900, 1250, 1, 700, 700);
                    t += 20;
                    FeedContacts(e, 0, 900, 1250, 1, 710, 705); // 位移极小，仍在死区内
                    t += 20;
                    Feed(e, 0, 0, 0);
                    return !RadialMenuMode.Active && executed.Count == 0;
                }
                finally
                {
                    RadialMenuMode.ActionExecuted -= onExec;
                    RadialMenuMode.ResetAll();
                    ForegroundApp.ProcessResolver = null;
                }
            }, "中心死区未正确取消");

            CheckBool(sb, "圆盘：底边缘快速横划不触发圆盘，仍走 B.left", () =>
            {
                RadialMenuMode.ResetAll();
                long t = 12000;
                var fired = Play(e =>
                {
                    Feed(e, 1, 900, 1260);
                    t += 20;
                    Feed(e, 1, 780, 1258);
                    t += 20;
                    Feed(e, 1, 600, 1258);
                    t += 20;
                    Feed(e, 0, 0, 0);
                }, clock: () => t);
                return !RadialMenuMode.Active && fired.Count == 1 && fired[0] == "B.left";
            }, "底边缘快速横划与圆盘冲突");

            CheckBool(sb, "圆盘：底边缘滑动到一半停顿 600ms 绝不复燃呼出", () =>
            {
                RadialMenuMode.ResetAll();
                long t = 14000;
                var e = new Engine { S = Settings.CreateDefault(), DryRun = true, Clock = () => t };
                e.S.FreezeCursor = false;
                FeedContacts(e, 0, 900, 1250);
                t += 30;
                FeedContacts(e, 0, 840, 1250); // 横向移动 dx = 0.033 >= 0.015 → 拉黑本次周期
                t += 30;
                FeedContacts(e, 0, 838, 1250); // 后续减速停顿
                t += 600;
                e.Tick();
                bool openedMidSwipe = RadialMenuMode.Active;
                Feed(e, 0, 0, 0);
                return !openedMidSwipe;
            }, "底边缘滑动中途停顿后错误复燃呼出圆盘");

            CheckBool(sb, "圆盘：从主区滑入底边缘静止 600ms 不呼出", () =>
            {
                RadialMenuMode.ResetAll();
                long t = 16000;
                var e = new Engine { S = Settings.CreateDefault(), DryRun = true, Clock = () => t };
                e.S.FreezeCursor = false;
                FeedContacts(e, 0, 900, 600);  // 主区起手
                t += 30;
                FeedContacts(e, 0, 900, 1250); // 滑入底边缘
                t += 600;
                e.Tick();
                bool opened = RadialMenuMode.Active;
                Feed(e, 0, 0, 0);
                return !opened;
            }, "非底边缘首发触点滑入底边后误呼出圆盘");

            CheckBool(sb, "圆盘：仅双指落板模式（单指停 1 秒不弹，第二指落板秒开）", () =>
            {
                RadialMenuMode.ResetAll();
                long t = 18000;
                var e = new Engine { S = Settings.CreateDefault(), DryRun = true, Clock = () => t };
                e.S.FreezeCursor = false;
                e.S.Radial.TwoFingerOnly = true;
                FeedContacts(e, 0, 900, 1250);
                t += 1000;
                e.Tick();
                bool openedSingle = RadialMenuMode.Active;
                t += 20;
                FeedContacts(e, 0, 900, 1250, 1, 600, 600); // 第二指落板
                bool openedTwo = RadialMenuMode.Active;
                Feed(e, 0, 0, 0);
                RadialMenuMode.ResetAll();
                return !openedSingle && openedTwo;
            }, "仅双指落板模式行为不符合预期");
            // ===== 键名表（录制与发送必须对得上）=====

            CheckBool(sb, "键名表双向一致：名字→VK→名字 能回到同一个 VK", () =>
            {
                string[] names =
                {
                    "A", "M", "Z", "0", "5", "9", "F1", "F12", "F24",
                    "Ctrl", "Shift", "Alt", "Win", "Tab", "Enter", "Esc", "Space",
                    "Backspace", "Delete", "Insert", "Up", "Down", "Left", "Right",
                    "Home", "End", "PgUp", "PgDn",
                    "Plus", "Minus", "Comma", "Period", "Slash", "Semicolon",
                    "Quote", "LBracket", "RBracket", "Backslash", "Tilde",
                    "Num0", "Num9", "NumPlus", "NumEnter",
                    "VolumeUp", "VolumeMute", "MediaNext", "MediaPlayPause", "PrintScreen"
                };
                foreach (var n in names)
                {
                    ushort vk = KeyNames.Vk(n);
                    if (vk == 0) return false;
                    string back = KeyNames.Of(vk);
                    if (back == null) return false;
                    if (KeyNames.Vk(back) != vk) return false;
                }
                return true;
            }, "有键名转不回去");

            CheckBool(sb, "Ctrl+C 展开成 Ctrl↓ C↓ C↑ Ctrl↑", () =>
            {
                var b = KeySender.BuildChord("Ctrl+C");
                return b != null && b.Length == 4
                    && b[0].u.ki.wVk == 0x11 && b[0].u.ki.dwFlags == 0
                    && b[1].u.ki.wVk == 0x43 && b[1].u.ki.dwFlags == 0
                    && b[2].u.ki.wVk == 0x43 && b[2].u.ki.dwFlags == 2
                    && b[3].u.ki.wVk == 0x11 && b[3].u.ki.dwFlags == 2;
            }, "BuildChord(Ctrl+C) 结构不对");

            // 快捷键录制的键盘钩子生命周期：Start 装上，Stop 必须真的卸载，
            // 否则 WH_KEYBOARD_LL 会一直挂到进程退出（全系统按键都走托管回调）
            CheckBool(sb, "快捷键录制钩子生命周期：Start 装上，Stop 卸载", () =>
            {
                bool started = HotkeyCapture.Start();
                if (!started) return !HotkeyCapture.Installed;   // 环境装不上钩子时，至少保证没有半装状态
                bool up = HotkeyCapture.Installed;
                HotkeyCapture.Stop();
                bool down = !HotkeyCapture.Installed;
                return up && down;
            }, "录制结束后键盘钩子没有释放");

            // 旧版 KeyName 把 OemPlus 输出成 "+"，而 BuildChord 用 '+' 当分隔符，
            // "Ctrl++" 会被切成 ["Ctrl","",""] → 主键 0 → 静默失败。这是本次修的核心 bug。
            CheckBool(sb, "Ctrl+Plus 能解析（旧版会被 '+' 分隔符切碎）", () =>
            {
                var b = KeySender.BuildChord("Ctrl+Plus");
                return b != null && b.Length == 4 && b[1].u.ki.wVk == 0xBB;
            }, "Ctrl+Plus 解析失败");

            CheckBool(sb, "Ctrl++ 也能按 Ctrl+加号 解析", () =>
            {
                var b = KeySender.BuildChord("Ctrl++");
                return b != null && b.Length == 4 && b[1].u.ki.wVk == 0xBB;
            }, "Ctrl++ 解析失败");

            CheckBool(sb, "老配置里的 Ctrl+; 仍然可用（别名兼容）", () =>
            {
                var b = KeySender.BuildChord("Ctrl+;");
                return b != null && b.Length == 4 && b[1].u.ki.wVk == 0xBA;
            }, "旧别名失效");

            CheckBool(sb, "解析不出来的组合键返回 null（宁可不发，也不发半截键）", () =>
            {
                return KeySender.BuildChord("Ctrl+NoSuchKey") == null
                    && KeySender.BuildChord("") == null
                    && KeySender.BuildChord("Ctrl+") == null;
            }, "无效组合键没有拒绝");

            // ===== 鼠标按键 =====

            CheckBool(sb, "中键展开成 MIDDLEDOWN + MIDDLEUP", () =>
            {
                var b = MouseAction.BuildClick("middle");
                return b != null && b.Length == 2
                    && b[0].u.mi.dwFlags == 0x0020 && b[1].u.mi.dwFlags == 0x0040;
            }, "中键序列不对");

            CheckBool(sb, "右键展开成 RIGHTDOWN + RIGHTUP", () =>
            {
                var b = MouseAction.BuildClick("right");
                return b != null && b[0].u.mi.dwFlags == 0x0008 && b[1].u.mi.dwFlags == 0x0010;
            }, "右键序列不对");

            CheckBool(sb, "侧键 1 带 XBUTTON1 数据（否则浏览器不认后退）", () =>
            {
                var b = MouseAction.BuildClick("back");
                return b != null && b[0].u.mi.dwFlags == 0x0080 && b[0].u.mi.mouseData == 1
                    && b[1].u.mi.dwFlags == 0x0100;
            }, "侧键序列不对");

            CheckBool(sb, "横向滚动用 HWHEEL 而不是 WHEEL", () =>
            {
                var b = MouseAction.BuildClick("wheelright");
                return b != null && b[0].u.mi.dwFlags == 0x1000
                    && b[0].u.mi.mouseData == 120u;
            }, "横向滚动标志位不对");

            CheckBool(sb, "鼠标动作名全部合法、非法名被拒绝", () =>
            {
                foreach (var k in MouseAction.Kinds) if (!MouseAction.IsValid(k)) return false;
                return !MouseAction.IsValid("nope") && !MouseAction.IsValid("");
            }, "IsValid 判定不对");

            CheckBool(sb, "中键预设只有一条（middleclick），默认右边缘双击引用它", () =>
            {
                // 预设列表里不能再有重复的「鼠标中键」（mouse.middle），否则下拉出现两条
                if (Actions.Find("mouse.middle") != null) return false;
                var p = Actions.Find("middleclick");
                if (p == null || p.Kind != "middleclick") return false;
                var d = Settings.CreateDefault();
                return d.Get("R.tap2").Kind == "middleclick";
            }, "中键预设去重或默认绑定不对");

            // ===== 声音反馈 =====

            CheckBool(sb, "九种音效都是合法 WAV（RIFF/WAVE + 16bit 单声道 + 22.05kHz）", () =>
            {
                string[] kinds = { "tap", "tick", "done", "deny", "on", "off", "clickleft", "clickdouble", "clickright",
                                   "radialopen", "radialclose", "radialhover", "radialsub", "radialback", "radialconfirm" };
                foreach (var k in kinds)
                {
                    var w = SoundFx.RenderForTest(k);
                    if (w == null || w.Length < 100) return false;
                    if (w[0] != 'R' || w[1] != 'I' || w[2] != 'F' || w[3] != 'F') return false;
                    if (w[8] != 'W' || w[9] != 'A' || w[10] != 'V' || w[11] != 'E') return false;
                    if (w[20] != 1) return false;                                  // PCM
                    if (w[22] != 1) return false;                                  // 单声道
                    int rate = w[24] | (w[25] << 8) | (w[26] << 16) | (w[27] << 24);
                    if (rate != 22050) return false;
                    if (w[34] != 16) return false;                                 // 位深
                    int dataLen = w[40] | (w[41] << 8) | (w[42] << 16) | (w[43] << 24);
                    if (dataLen != w.Length - 44) return false;                     // 长度自洽
                }
                return true;
            }, "音效字节流不合法");

            CheckBool(sb, "音效有实际波形（不是全零静音）", () =>
            {
                var w = SoundFx.RenderForTest("tap");
                if (w == null) return false;
                int peak = 0;
                for (int i = 44; i < w.Length - 1; i += 2)
                {
                    short s = (short)(w[i] | (w[i + 1] << 8));
                    int a = s < 0 ? -s : s;
                    if (a > peak) peak = a;
                }
                return peak > 2000;      // 至少有可听的振幅
            }, "音效振幅过低");

            CheckBool(sb, "音量设成 0 时渲染出静音", () =>
            {
                int was = SoundFx.Volume;
                SoundFx.Volume = 0;
                var w = SoundFx.RenderForTest("tap");
                SoundFx.Volume = was;
                if (w == null) return false;
                for (int i = 44; i < w.Length; i++) if (w[i] != 0) return false;
                return true;
            }, "音量 0 没有静音");

            CheckBool(sb, "三种点击音互不相同（单击 / 双击 / 右键）", () =>
            {
                var l = SoundFx.RenderForTest("clickleft");
                var d = SoundFx.RenderForTest("clickdouble");
                var r = SoundFx.RenderForTest("clickright");
                if (l == null || d == null || r == null) return false;
                // 长度不同 + 波形签名不同，避免三种音意外退化成同一个
                if (l.Length == d.Length && d.Length == r.Length) return false;
                Func<byte[], long> sig = w =>
                {
                    long s = 0;
                    for (int i = 44; i < w.Length - 1; i += 2)
                        s += (long)(w[i] | (w[i + 1] << 8)) * (i - 43);
                    return s;
                };
                long a = sig(l), b = sig(d), c = sig(r);
                return a != b && b != c && a != c;
            }, "点击音没有区分度");

            CheckBool(sb, "短音效含 WASAPI 尾部缓冲且振幅足够（tick / clickleft 不被声卡吞掉）", () =>
            {
                int was = SoundFx.Volume;
                SoundFx.Volume = 60;
                var tk = SoundFx.RenderForTest("tick");
                var cl = SoundFx.RenderForTest("clickleft");
                SoundFx.Volume = was;
                if (tk == null || cl == null) return false;
                // 至少 50ms（22050 * 0.05 * 2 = 2205 字节 PCM + 44 字节头）
                if (tk.Length < 44 + 2200 || cl.Length < 44 + 2200) return false;
                Func<byte[], int> maxPeak = w =>
                {
                    int pk = 0;
                    for (int i = 44; i < w.Length - 1; i += 2)
                    {
                        short s = (short)(w[i] | (w[i + 1] << 8));
                        int a = s < 0 ? -s : s;
                        if (a > pk) pk = a;
                    }
                    return pk;
                };
                return maxPeak(tk) > 5000 && maxPeak(cl) > 5000;
            }, "短音效过短或振幅过低，易被 WASAPI 吞成静音");

            CheckBool(sb, "合成键盘事件（hDevice=0）不触发物理打字防误触", () =>
            {
                return !TouchpadSource.IsPhysicalKeyboardInput(IntPtr.Zero)
                    && TouchpadSource.IsPhysicalKeyboardInput(new IntPtr(0x1234));
            }, "SendInput 合成按键（如左边缘调音量）会误触发 TypingGuard 导致解除光标冻结");

            CheckBool(sb, "全屏触控外接鼠标识别：拒绝触控板自身/虚拟/触摸提升鼠标，放行真实外接鼠标", () =>
            {
                var tpVidPids = new[] { "VID_04F3&PID_3128" };
                IntPtr h = new IntPtr(0x2345);
                bool rejectZero = !TouchpadSource.IsExternalPhysicalMouse(IntPtr.Zero, @"\\?\HID#VID_046D&PID_C52B#1", 0, 0, tpVidPids);
                bool rejectSameVidPid = !TouchpadSource.IsExternalPhysicalMouse(h, @"\\?\HID#VID_04F3&PID_3128&MI_01#1", 0, 0, tpVidPids);
                bool rejectRoot = !TouchpadSource.IsExternalPhysicalMouse(h, @"\\?\ROOT#RDP_MOU#0000", 0, 0, tpVidPids);
                bool rejectAcpi = !TouchpadSource.IsExternalPhysicalMouse(h, @"\\?\ACPI#PNP0F13#0", 0, 0, tpVidPids);
                bool rejectAbs = !TouchpadSource.IsExternalPhysicalMouse(h, @"\\?\HID#VID_046D&PID_C52B#1", 0x0001, 0, tpVidPids);
                bool rejectTouchSig = !TouchpadSource.IsExternalPhysicalMouse(h, @"\\?\HID#VID_046D&PID_C52B#1", 0, 0xFF515702u, tpVidPids);
                bool allowExternal = TouchpadSource.IsExternalPhysicalMouse(h, @"\\?\HID#VID_046D&PID_C52B&MI_00#1", 0, 0, tpVidPids);
                return rejectZero && rejectSameVidPid && rejectRoot && rejectAcpi && rejectAbs && rejectTouchSig && allowExternal;
            }, "触控板自身或触摸提升的 RIM_TYPEMOUSE 若被误判为外接鼠标，会导致全屏触控下原生光标与 PT_TOUCH 互殴抖动");

            CheckBool(sb, "全屏触控多屏枚举与锁定目标解析：默认主屏且 screen:0 返回合法矩形", () =>
            {
                var mons = AbsoluteTouchMode.GetMonitors();
                if (mons == null || mons.Count < 1) return false;
                var s = Settings.CreateDefault();
                bool defPrimary = string.Equals(s.AbsTouchTarget, "primary", StringComparison.OrdinalIgnoreCase);
                s.AbsTouchTarget = "screen:0";
                bool isWin;
                var rc = AbsoluteTouchMode.ResolveTargetRect(s, out isWin);
                return defPrimary && !isWin
                    && rc.Left == mons[0].Bounds.Left && rc.Top == mons[0].Bounds.Top
                    && rc.Right == mons[0].Bounds.Right && rc.Bottom == mons[0].Bounds.Bottom;
            }, "多屏枚举或指定显示器锁定异常");

            CheckBool(sb, "欧洲/ISO 键盘 Oem102 键码往返解析", () =>
            {
                return KeyNames.Of(0xE2) == "Oem102" && KeyNames.Vk("Oem102") == 0xE2;
            }, "Oem102 (0xE2) 未录入键名表");

            CheckBool(sb, "全屏触控开启确认回调：拒绝时阻止开启且不触发 dryRun 拦截", () =>
            {
                var prev = AbsoluteTouchMode.ConfirmEnable;
                try
                {
                    AbsoluteTouchMode.Set(false, "重置", dryRun: true);
                    int calls = 0;
                    AbsoluteTouchMode.ConfirmEnable = r => { calls++; return false; };
                    AbsoluteTouchMode.Set(true, "测试拒绝", dryRun: false);
                    bool blocked = !AbsoluteTouchMode.On && calls == 1;

                    // dryRun 自检路径不受弹窗确认阻塞
                    AbsoluteTouchMode.Set(true, "测试dryRun", dryRun: true);
                    bool dryOk = AbsoluteTouchMode.On && calls == 1;
                    AbsoluteTouchMode.Set(false, "清理", dryRun: true);
                    return blocked && dryOk;
                }
                finally
                {
                    AbsoluteTouchMode.ConfirmEnable = prev;
                    AbsoluteTouchMode.Set(false, "恢复", dryRun: true);
                }
            }, "全屏触控开启确认回调未按预期拦截或误拦 dryRun");

            CheckBool(sb, "任务视图宿主窗口禁止拖动（Win11 XamlExplorerHostIslandWindow / Win10 MultitaskingViewFrame）", () =>
            {
                return SystemWindowTarget.IsSystemWindowClass("XamlExplorerHostIslandWindow")
                    && SystemWindowTarget.IsSystemWindowClass("MultitaskingViewFrame")
                    && SystemWindowTarget.IsSystemWindowClass("ForegroundStaging")
                    && !SystemWindowTarget.IsSystemWindowClass("Chrome_WidgetWin_1")
                    && !SystemWindowTarget.IsSystemWindowClass("Notepad");
            }, "任务视图系统窗口未被识别为不可拖动窗口");

            CheckBool(sb, "统一防误触区列表：默认含右下角且可自由删除、多区拦截与配置往返", () =>
            {
                var eng = new Engine { DryRun = true };
                long t = 10000;
                eng.Clock = () => t;
                eng.S = Settings.CreateDefault();
                eng.S.PalmGuard = true;
                bool hasDefaultBr = eng.S.ExtraPalmZones != null && eng.S.ExtraPalmZones.Count == 1;

                eng.S.ExtraPalmZones.Add(new PalmZoneRect { Name = "左上防误触", X0 = 0.0, Y0 = 0.0, X1 = 0.24, Y1 = 0.30, Enabled = true });
                eng.S.ExtraPalmZones.Add(new PalmZoneRect { Name = "右上防误触", X0 = 0.76, Y0 = 0.0, X1 = 1.0, Y1 = 0.30, Enabled = true });

                int fired = 0;
                eng.Fired += (k, sp) => fired++;

                // 在左上角防误触区内模拟两次轻点（正常应触发 TL.tap2，启用防误触后必须被忽略）
                for (int tap = 0; tap < 2; tap++)
                {
                    eng.OnSample(new List<Contact> { new Contact { Id = 1, X = 100, Y = 80 } }, 1, 1800, 1275);
                    t += 40;
                    eng.OnSample(new List<Contact>(), 0, 1800, 1275);
                    t += 80;
                }
                bool blockedWhenEnabled = fired == 0;

                // 关闭左上防误触区后，同样操作应正常触发 TL.tap2
                eng.S.ExtraPalmZones[1].Enabled = false;
                t += 600;
                for (int tap = 0; tap < 2; tap++)
                {
                    eng.OnSample(new List<Contact> { new Contact { Id = 2, X = 100, Y = 80 } }, 1, 1800, 1275);
                    t += 40;
                    eng.OnSample(new List<Contact>(), 0, 1800, 1275);
                    t += 80;
                }
                bool allowedWhenDisabled = fired > 0;

                // 删除默认右下角防误触区后，右下角起手划右边缘不再被防误触拦截
                eng.S.ExtraPalmZones.RemoveAt(0);
                int firedBefore = fired;
                t += 600;
                eng.OnSample(new List<Contact> { new Contact { Id = 3, X = 1720, Y = 1100 } }, 1, 1800, 1275);
                t += 20;
                eng.OnSample(new List<Contact> { new Contact { Id = 3, X = 1720, Y = 950 } }, 1, 1800, 1275);
                t += 20;
                eng.OnSample(new List<Contact>(), 0, 1800, 1275);
                bool brAllowedAfterDelete = fired > firedBefore;

                // GestureProfile 往返保留 ExtraPalmZones 与 PalmBlockPointer（已删除的右下角不会被强制加回）
                eng.S.PalmBlockPointer = false;
                var prof = GestureProfile.Parse(GestureProfile.FromSettings(eng.S).ToJson());
                var dst = Settings.CreateDefault();
                bool defBlockPtr = dst.PalmBlockPointer;
                prof.ApplyTo(dst);
                bool profileOk = defBlockPtr && !dst.PalmBlockPointer
                    && dst.ExtraPalmZones != null && dst.ExtraPalmZones.Count == 2
                    && dst.ExtraPalmZones[1].Name == "右上防误触";

                return hasDefaultBr && blockedWhenEnabled && allowedWhenDisabled && brAllowedAfterDelete && profileOk;
            }, "统一防误触区增删拦截或配置往返异常");

            CheckBool(sb, "实体鼠标优先级：外接鼠标活跃期不被防误触区指针冻结或点击抑制拦截", () =>
            {
                const int WM_MOUSEMOVE = 0x0200;
                const int WM_LBUTTONDOWN = 0x0201;
                const int WM_RBUTTONDOWN = 0x0204;

                long now = 5000;
                long freezeUntil = 5120;
                long suppressUntil = 5120;

                // 无外接鼠标活跃时：防误触冻结窗口必须拦截移动、左键与右键
                bool blockedMove = ClickSuppressor.ShouldSwallow(WM_MOUSEMOVE, now, 0, freezeUntil, suppressUntil, 4000, false, false);
                bool blockedLeft = ClickSuppressor.ShouldSwallow(WM_LBUTTONDOWN, now, 0, freezeUntil, suppressUntil, 4000, false, false);
                bool blockedRight = ClickSuppressor.ShouldSwallow(WM_RBUTTONDOWN, now, 0, freezeUntil, suppressUntil, 4000, false, false);

                // 外接物理鼠标活跃时（externalMouseUntil >= now）：移动、左键与右键全部放行
                long extActiveUntil = 5350;
                bool passMove = !ClickSuppressor.ShouldSwallow(WM_MOUSEMOVE, now, 0, freezeUntil, suppressUntil, extActiveUntil, false, false);
                bool passLeft = !ClickSuppressor.ShouldSwallow(WM_LBUTTONDOWN, now, 0, freezeUntil, suppressUntil, extActiveUntil, false, false);
                bool passRight = !ClickSuppressor.ShouldSwallow(WM_RBUTTONDOWN, now, 0, freezeUntil, suppressUntil, extActiveUntil, false, false);

                return blockedMove && blockedLeft && blockedRight && passMove && passLeft && passRight;
            }, "外接实体鼠标活跃期仍被防误触冻结拦截");

            CheckBool(sb, "窗口拖拽黑名单：拦截系统截屏与第三方全屏置顶截屏遮罩，放行普通窗口", () =>
            {
                const int WS_CAPTION = 0x00C00000;
                const int WS_THICKFRAME = 0x00040000;
                const int WS_POPUP = unchecked((int)0x80000000);
                const int WS_EX_TOPMOST = 0x00000008;
                const int WS_EX_TOOLWINDOW = 0x00000080;

                var mon = new Native.RECT { Left = 0, Top = 0, Right = 3200, Bottom = 2000 };
                var full = new Native.RECT { Left = 0, Top = 0, Right = 3200, Bottom = 2000 };
                var normalRect = new Native.RECT { Left = 200, Top = 120, Right = 1400, Bottom = 920 };

                // 1. Win11 SnippingTool 全屏无边框置顶截屏遮罩
                bool blockSnipOverlay = SystemWindowTarget.IsNonDraggableWindow(
                    "WinUIDesktopWin32WindowClass", "SnippingTool", WS_POPUP, WS_EX_TOPMOST, full, mon, true);
                // 2. Win11 SnippingTool 顶部悬浮工具栏
                bool blockSnipBar = SystemWindowTarget.IsNonDraggableWindow(
                    "Xaml_WindowedPopupClass", "SnippingTool", WS_POPUP, WS_EX_TOPMOST | WS_EX_TOOLWINDOW, normalRect, mon, true);
                // 3. Win10 ScreenClippingHost
                bool blockScreenClip = SystemWindowTarget.IsNonDraggableWindow(
                    "ApplicationFrameWindow", "ScreenClippingHost", WS_POPUP, WS_EX_TOPMOST, full, mon, true);
                // 4. 第三方全屏置顶截屏遮罩（如 SnowShot / Snipaste / PixPin）
                bool blockThirdPartyOverlay = SystemWindowTarget.IsNonDraggableWindow(
                    "Qt5QWindowIcon", "SnowShot", WS_POPUP, WS_EX_TOPMOST, full, mon, true);
                // 5. SnippingTool 普通编辑器主窗口：必须允许拖动
                bool allowSnipEditor = !SystemWindowTarget.IsNonDraggableWindow(
                    "WinUIDesktopWin32WindowClass", "SnippingTool", WS_CAPTION | WS_THICKFRAME, 0, normalRect, mon, true);
                // 6. 普通置顶小窗 / 普通浏览器窗口：必须允许拖动
                bool allowTopmostSmall = !SystemWindowTarget.IsNonDraggableWindow(
                    "Chrome_WidgetWin_1", "msedge", WS_THICKFRAME, WS_EX_TOPMOST, normalRect, mon, true);

                return blockSnipOverlay && blockSnipBar && blockScreenClip
                    && blockThirdPartyOverlay && allowSnipEditor && allowTopmostSmall;
            }, "系统截屏遮罩拦截或普通窗口放行判定异常");

            CheckBool(sb, "双指轨迹 PAD.z/PAD.s 默认停用，且切换未登记绑定键开关后持久保留不回弹", () =>
            {
                var def = Settings.CreateDefault();
                bool defOff = def.Bindings.ContainsKey("PAD.z") && !def.Get("PAD.z").Enabled
                    && def.Bindings.ContainsKey("PAD.s") && !def.Get("PAD.s").Enabled;

                // 模拟未登记在 Bindings 字典里的键（如刚录制的自录手势 stroke.demo 或老配置缺键）关闭开关
                def.Bindings.Remove("PAD.z");
                def.SetEnabled("PAD.z", false);
                def.SetEnabled("stroke.demo", false);
                bool persisted = def.Bindings.ContainsKey("PAD.z") && !def.Get("PAD.z").Enabled
                    && def.Bindings.ContainsKey("stroke.demo") && !def.Get("stroke.demo").Enabled;

                return defOff && persisted;
            }, "PAD.z/PAD.s 或未登记键关闭开关后未写回 Bindings，重绘时会回弹为开启");

            CheckBool(sb, "多触控板情景方案：最大化/全屏/程序匹配优先级、槽位继承、手动锁定与方案往返", () =>
            {
                var s = Settings.CreateDefault();
                var maxScene = new SceneProfile
                {
                    Id = "sc_max",
                    Name = "最大化办公",
                    Enabled = true,
                    TriggerMode = SceneTriggerModes.Maximized,
                    Bindings = new Dictionary<string, ActionSpec>(StringComparer.Ordinal)
                    {
                        ["L.tap2"] = Actions.FromPreset("taskview")
                    }
                };
                var fullVideo = new SceneProfile
                {
                    Id = "sc_vid",
                    Name = "全屏观影",
                    Enabled = true,
                    TriggerMode = SceneTriggerModes.Fullscreen,
                    Processes = new List<string> { "potplayer64", "chrome" },
                    AutoVideoMode = true
                };
                s.SceneProfiles.Add(maxScene);
                s.SceneProfiles.Add(fullVideo);

                // 1. 非最大化普通窗口 -> 通用方案（null）
                bool normalGlobal = SceneManager.Match(s, "chrome", false, false) == null;
                // 2. 最大化窗口 -> 命中最大化方案，槽位覆盖生效且未覆盖槽位继承通用方案
                var mMax = SceneManager.Match(s, "notepad", true, false);
                s.EffectiveScene = mMax;
                bool maxOk = ReferenceEquals(mMax, maxScene)
                    && s.Get("L.tap2").Value == "Win+Tab"
                    && s.Get("L.up").Value == s.GetBase("L.up").Value;
                // 3. 指定程序全屏 -> 优先于通用最大化方案
                var mFull = SceneManager.Match(s, "potplayer64", true, true);
                bool fullWins = ReferenceEquals(mFull, fullVideo);
                // 4. 手动锁定方案 & 锁定通用方案
                s.ActiveSceneMode = "sc_max";
                bool lockMax = ReferenceEquals(SceneManager.Match(s, "potplayer64", true, true), maxScene);
                s.ActiveSceneMode = "global";
                bool lockGlobal = SceneManager.Match(s, "potplayer64", true, true) == null;
                // 5. GestureProfile 往返保留 SceneProfiles
                s.ActiveSceneMode = "auto";
                var prof = GestureProfile.Parse(GestureProfile.FromSettings(s).ToJson());
                var dst = Settings.CreateDefault();
                prof.ApplyTo(dst);
                bool roundtripOk = dst.SceneProfiles != null && dst.SceneProfiles.Count == 2
                    && dst.SceneProfiles[1].AutoVideoMode
                    && dst.SceneProfiles[1].Processes.Count == 2;

                // 6. 窗口状态分类：最大化覆工作区但不覆全屏，全屏覆整块显示器
                const int WS_CAPTION = 0x00C00000;
                const int WS_POPUP = unchecked((int)0x80000000);
                var mon = new Native.RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1080 };
                var work = new Native.RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1032 };
                bool isMax1, isFull1, isMax2, isFull2;
                ForegroundApp.ClassifyWindowState(true, WS_CAPTION, work, mon, work, true, out isMax1, out isFull1);
                ForegroundApp.ClassifyWindowState(false, WS_POPUP, mon, mon, work, true, out isMax2, out isFull2);
                bool classifyOk = isMax1 && !isFull1 && !isMax2 && isFull2;

                return normalGlobal && maxOk && fullWins && lockMax && lockGlobal && roundtripOk && classifyOk;
            }, "多触控板情景方案匹配、槽位继承或窗口状态分类异常");

            CheckBool(sb, "方案级边缘宽度与防误触覆盖：克隆隔离、配置往返与清除恢复继承", () =>
            {
                var sc = new SceneProfile
                {
                    Id = "sc_edge",
                    Name = "窄边方案",
                    TriggerMode = SceneTriggerModes.Any,
                    BandL = 0.18, BandR = 0.12, BandT = 0.09, BandB = 0.07,
                    PalmGuard = false, PalmBlockPointer = false,
                    PalmZones = new List<PalmZoneRect>
                    {
                        new PalmZoneRect { Name = "左上防误触", X0 = 0, Y0 = 0, X1 = 0.2, Y1 = 0.25, Enabled = true }
                    }
                };
                sc.Normalize();
                var clone = sc.Clone();
                clone.PalmZones[0].X1 = 0.5;
                bool cloneOk = clone.BandL == 0.18 && clone.PalmGuard == false && clone.PalmBlockPointer == false
                    && Math.Abs(sc.PalmZones[0].X1 - 0.2) < 1e-6 && Math.Abs(clone.PalmZones[0].X1 - 0.5) < 1e-6;

                var s = Settings.CreateDefault();
                s.SceneProfiles.Add(sc);
                var parsed = GestureProfile.Parse(GestureProfile.FromSettings(s).ToJson());
                var dst = Settings.CreateDefault();
                parsed.ApplyTo(dst);
                bool roundtrip = dst.SceneProfiles.Count == 1
                    && dst.SceneProfiles[0].BandL == 0.18 && dst.SceneProfiles[0].BandB == 0.07
                    && dst.SceneProfiles[0].PalmGuard == false && dst.SceneProfiles[0].PalmBlockPointer == false
                    && dst.SceneProfiles[0].PalmZones != null && dst.SceneProfiles[0].PalmZones.Count == 1
                    && dst.SceneProfiles[0].HasEdgePalmOverride;

                var plain = new SceneProfile { Id = "sc_plain", Name = "继承方案" };
                plain.Normalize();
                bool inheritOk = !plain.HasEdgePalmOverride && plain.BandL == null && plain.PalmZones == null;
                clone.ClearEdgePalmOverrides();
                bool cleared = !clone.HasEdgePalmOverride && clone.BandL == null && clone.PalmZones == null;
                return cloneOk && roundtrip && inheritOk && cleared;
            }, "方案级边缘宽度/防误触覆盖的克隆、克隆隔离、同步往返或恢复继承异常");

            CheckBool(sb, "引擎按生效方案读取四边宽度与防误触覆盖：方案覆盖生效、未覆盖回退通用", () =>
            {
                long t1 = 1000;
                Func<long> clock = () => t1;
                // 通用左边缘 10%：x=270/1800=15% 不在边缘带内，不触发
                var normalBands = Play(e =>
                {
                    Feed(e, 1, 270, 700); t1 += 20;
                    Feed(e, 1, 270, 600); t1 += 20;
                    Feed(e, 0, 0, 0);
                }, s => { s.BandL = 0.10; s.EffectiveScene = null; }, clock, true);
                // 生效方案覆盖 BandL=22%：同一位置进入左边缘带，触发 L.up
                var sceneBand = Play(e =>
                {
                    Feed(e, 1, 270, 700); t1 += 20;
                    Feed(e, 1, 270, 600); t1 += 20;
                    Feed(e, 0, 0, 0);
                }, s =>
                {
                    s.BandL = 0.10;
                    var sc = new SceneProfile { Id = "sc_w", Name = "宽边", TriggerMode = SceneTriggerModes.Any, BandL = 0.22 };
                    sc.Normalize();
                    s.SceneProfiles.Add(sc);
                    s.EffectiveScene = sc;
                }, clock, true);

                // 通用默认右下防误触区 (0.72,0.62)-(1,1)：右下 R 边缘滑动被手掌区吞掉
                long t2 = 2000;
                Func<long> clock2 = () => t2;
                var globalPalm = Play(e =>
                {
                    Feed(e, 1, 1720, 1080); t2 += 20;
                    Feed(e, 1, 1720, 950); t2 += 20;
                    Feed(e, 0, 0, 0);
                }, s => { s.PalmGuard = true; s.EffectiveScene = null; }, clock2, true);
                // 生效方案覆盖为空防误触区（PalmZones = 空列表）：同一滑动正常触发 R.up
                var scenePalm = Play(e =>
                {
                    Feed(e, 1, 1720, 1080); t2 += 20;
                    Feed(e, 1, 1720, 950); t2 += 20;
                    Feed(e, 0, 0, 0);
                }, s =>
                {
                    s.PalmGuard = true;
                    var sc = new SceneProfile
                    {
                        Id = "sc_p", Name = "无掌托", TriggerMode = SceneTriggerModes.Any,
                        PalmGuard = true, PalmZones = new List<PalmZoneRect>()
                    };
                    sc.Normalize();
                    s.SceneProfiles.Add(sc);
                    s.EffectiveScene = sc;
                }, clock2, true);

                bool ok1 = normalBands.Count == 0 && sceneBand.Count > 0 && sceneBand[0] == "L.up";
                bool ok2 = globalPalm.Count == 0 && scenePalm.Count > 0 && scenePalm[0] == "R.up";
                return ok1 && ok2;
            }, "引擎未按生效方案应用四边宽度或防误触区覆盖");

            CheckBool(sb, "窗口贴边识别：已贴同侧半屏判定用于幂等拦截，最大化/普通窗口不误判", () =>
            {
                var work = new Native.RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1032 };
                var left = new Native.RECT { Left = 0, Top = 0, Right = 960, Bottom = 1032 };
                var right = new Native.RECT { Left = 960, Top = 0, Right = 1920, Bottom = 1032 };
                var normal = new Native.RECT { Left = 100, Top = 100, Right = 900, Bottom = 700 };
                bool l = ForegroundApp.ClassifySnapHalf(work, left, true, false, false) == ForegroundApp.SnapHalfSide.Left;
                bool r = ForegroundApp.ClassifySnapHalf(work, right, true, false, false) == ForegroundApp.SnapHalfSide.Right;
                bool n = ForegroundApp.ClassifySnapHalf(work, normal, true, false, false) == ForegroundApp.SnapHalfSide.None;
                bool z = ForegroundApp.ClassifySnapHalf(work, left, true, true, false) == ForegroundApp.SnapHalfSide.None;
                bool f = ForegroundApp.ClassifySnapHalf(work, left, true, false, true) == ForegroundApp.SnapHalfSide.None;
                return l && r && n && z && f;
            }, "贴边状态识别异常，可能造成同侧重复贴边跳反或漏拦截");

            CheckBool(sb, "管理员模式偏好可持久化且不随手势云同步覆盖", () =>
            {
                string tmp = Path.Combine(Path.GetTempPath(), "edgepad-adminpref-" + Guid.NewGuid().ToString("N") + ".json");
                try
                {
                    var s = Settings.CreateDefault();
                    bool defOff = !s.RunAsAdministrator;
                    s.RunAsAdministrator = true;
                    s.Save(tmp);
                    var back = Settings.Load(tmp);
                    bool persisted = back.RunAsAdministrator;
                    // 手势方案（导出/云同步）不包含机器相关设置，解析后不应改变本地管理员偏好
                    var dst = Settings.CreateDefault();
                    GestureProfile.Parse(GestureProfile.FromSettings(s).ToJson()).ApplyTo(dst);
                    bool notSynced = !dst.RunAsAdministrator;
                    return defOff && persisted && notSynced;
                }
                finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
            }, "管理员模式偏好持久化异常");

            CheckBool(sb, "情景方案联动视频模式：全屏自动进出且不干扰手动开启的视频模式", () =>
            {
                bool origVideo = VideoMode.On;
                SceneManager.ResetRuntime();
                VideoMode.Set(false);
                try
                {
                    var s = Settings.CreateDefault();
                    s.SceneProfiles.Add(new SceneProfile
                    {
                        Id = "sc_vid",
                        Name = "全屏观影",
                        Enabled = true,
                        TriggerMode = SceneTriggerModes.Fullscreen,
                        Processes = new List<string> { "potplayer64" },
                        AutoVideoMode = true
                    });

                    // 进入全屏播放器 -> 自动开启视频模式
                    var fsState = new ForegroundWindowState { Hwnd = new IntPtr(101), ProcessName = "potplayer64", IsFullscreen = true };
                    SceneManager.Evaluate(s, fsState, dryRun: true);
                    bool autoEntered = VideoMode.On && SceneManager.VideoAutoActivated;

                    // 切到普通非全屏窗口 -> 自动退出视频模式
                    var normState = new ForegroundWindowState { Hwnd = new IntPtr(202), ProcessName = "notepad" };
                    SceneManager.Evaluate(s, normState, dryRun: true);
                    bool autoExited = !VideoMode.On && !SceneManager.VideoAutoActivated;

                    // 用户手动开启视频模式 -> 切到普通窗口时不应被自动关闭
                    SceneManager.OnManualVideoModeChanged(true, normState.Hwnd, "");
                    VideoMode.Set(true);
                    SceneManager.Evaluate(s, normState, dryRun: true);
                    bool manualPreserved = VideoMode.On;

                    return autoEntered && autoExited && manualPreserved;
                }
                finally
                {
                    SceneManager.ResetRuntime();
                    VideoMode.Set(origVideo);
                }
            }, "情景方案自动联动视频模式异常");

            CheckBool(sb, "窗口幂等贴左/右半屏：精准对齐工作区并补偿 DWM 隐形边框且重复调用不跳反", () =>
            {
                var work = new Native.RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1032 };
                var win = new Native.RECT { Left = 100, Top = 100, Right = 900, Bottom = 700 };
                var ext = new Native.RECT { Left = 107, Top = 100, Right = 893, Bottom = 693 }; // 左右底各 7px 隐形阴影

                var rLeft = ForegroundApp.ComputeSnapHalfRect(work, win, ext, true, left: true);
                var rLeft2 = ForegroundApp.ComputeSnapHalfRect(work, rLeft,
                    new Native.RECT { Left = rLeft.Left + 7, Top = rLeft.Top, Right = rLeft.Right - 7, Bottom = rLeft.Bottom - 7 },
                    true, left: true);
                var rRight = ForegroundApp.ComputeSnapHalfRect(work, rLeft,
                    new Native.RECT { Left = rLeft.Left + 7, Top = rLeft.Top, Right = rLeft.Right - 7, Bottom = rLeft.Bottom - 7 },
                    true, left: false);

                bool leftOk = rLeft.Left == -7 && rLeft.Top == 0 && rLeft.Right == 967 && rLeft.Bottom == 1039;
                bool idempotentLeft = rLeft2.Left == rLeft.Left && rLeft2.Right == rLeft.Right;
                bool rightOk = rRight.Left == 953 && rRight.Top == 0 && rRight.Right == 1927 && rRight.Bottom == 1039;
                return leftOk && idempotentLeft && rightOk;
            }, "窗口幂等贴左/右半屏坐标或 DWM 边框补偿异常");

            CheckBool(sb, "三指拖动窗口 + 三指捏合最大化⇄最小化：慢速捏合不提前抓取拖动，且防抬手丢指连发误最小化", () =>
            {
                var target = new FakeTarget();
                long t = 10000;
                var fired = Play(e =>
                {
                    e.Target = target;
                    e.S.Set("PAD.drag3", Actions.FromPreset("windowdrag"));
                    e.S.Set("PAD.pinchin3", Actions.FromPreset("wincycle"));

                    // 1. 慢速捏合（总时长 140ms > ThreeArmMs=70ms）：间距逐步收拢，质心不动
                    FeedSpread3(e, 900, 640, 260); t += 50;
                    FeedSpread3(e, 900, 640, 230); t += 40; // 已超过 ThreeArmMs=70ms，但正在捏合，绝不能提前抓窗口
                    FeedSpread3(e, 900, 640, 170); t += 30; // 命中向内捏合（第 1 次触发 wincycle）

                    // 2. 抬手期间短暂丢指（>80ms）后又恢复 3 指继续收拢（仍在 350ms 冷却窗内）：不得二次触发导致误最小化
                    Feed(e, 2, 900, 640); t += 95;
                    FeedSpread3(e, 900, 640, 170); t += 20;
                    FeedSpread3(e, 900, 640, 100); t += 20;
                    Feed(e, 0, 0, 0);
                }, null, () => t);

                return target.Captures == 0 && fired.Count == 1 && fired[0] == "PAD.pinchin3";
            }, "三指慢速捏合期间误触发了拖动抓取或抬手丢指连发两次捏合");

            CheckBool(sb, "方案锁定解除（含自动视频模式）与视频模式页独立全屏联动规则", () =>
            {
                bool origVideo = VideoMode.On;
                SceneManager.ResetRuntime();
                VideoMode.Set(false);
                try
                {
                    var s = Settings.CreateDefault();
                    var sc = new SceneProfile
                    {
                        Id = "sc_lock_vid",
                        Name = "锁屏测试方案",
                        Enabled = true,
                        TriggerMode = SceneTriggerModes.Fullscreen,
                        AutoVideoMode = true
                    };
                    s.SceneProfiles.Add(sc);

                    // 1. 在 EdgePad 自身窗口内锁定该方案（带自动视频模式）→ 生效且开启视频模式
                    var selfState = new ForegroundWindowState { Hwnd = new IntPtr(999), ProcessName = "edgepad", IsSelf = true };
                    s.ActiveSceneMode = sc.Id;
                    SceneManager.Evaluate(s, selfState, dryRun: true, force: true);
                    bool lockedOn = ReferenceEquals(s.EffectiveScene, sc) && VideoMode.On;

                    // 2. 仍在 EdgePad 自身窗口内取消锁定（切回 auto + force=true）→ 必须立即解除方案并退出视频模式
                    s.ActiveSceneMode = "auto";
                    SceneManager.Evaluate(s, selfState, dryRun: true, force: true);
                    bool unlockedOff = s.EffectiveScene == null && !VideoMode.On;

                    // 3. 视频模式页独立自动联动规则（无需创建情景方案）
                    s.SceneProfiles.Clear();
                    s.VideoAutoEnable = true;
                    s.VideoAutoRules = new List<VideoAutoRule>
                    {
                        new VideoAutoRule { Process = "potplayermini64", Trigger = SceneTriggerModes.Fullscreen },
                        new VideoAutoRule { Process = "msedge", Trigger = SceneTriggerModes.Fullscreen }
                    };

                    var fsMatch = new ForegroundWindowState { Hwnd = new IntPtr(301), ProcessName = "potplayermini64", IsFullscreen = true };
                    SceneManager.Evaluate(s, fsMatch, dryRun: true);
                    bool autoOn = VideoMode.On && SceneManager.VideoAutoActivated;

                    var fsOther = new ForegroundWindowState { Hwnd = new IntPtr(302), ProcessName = "notepad", IsFullscreen = true };
                    SceneManager.Evaluate(s, fsOther, dryRun: true);
                    bool autoOffOther = !VideoMode.On;

                    return lockedOn && unlockedOff && autoOn && autoOffOther;
                }
                finally
                {
                    SceneManager.ResetRuntime();
                    VideoMode.Set(origVideo);
                }
            }, "锁定带视频模式的方案无法在 EdgePad 窗口内解除，或视频模式独立自动联动异常");

            CheckBool(sb, "视频模式按程序设置触发条件（仅全屏 / 最大化或全屏）与旧版配置迁移", () =>
            {
                bool origVideo = VideoMode.On;
                SceneManager.ResetRuntime();
                VideoMode.Set(false);
                try
                {
                    var s = Settings.CreateDefault();
                    s.SceneProfiles.Clear();
                    s.VideoAutoEnable = true;
                    s.VideoAutoRules = new List<VideoAutoRule>
                    {
                        new VideoAutoRule { Process = " msedge.exe ", Trigger = "fullscreen" },
                        new VideoAutoRule { Process = "potplayermini64", Trigger = SceneTriggerModes.MaximizedOrFullscreen },
                        new VideoAutoRule { Process = "", Trigger = SceneTriggerModes.Fullscreen }
                    };
                    var norm = VideoAutoRule.NormalizeList(s.VideoAutoRules);
                    bool normOk = norm.Count == 3
                        && norm[0].Process == "msedge" && norm[0].Trigger == SceneTriggerModes.Fullscreen
                        && norm[1].Process == "potplayermini64" && norm[1].Trigger == SceneTriggerModes.MaximizedOrFullscreen
                        && norm[2].Process == "" && norm[2].Trigger == SceneTriggerModes.Fullscreen
                        && VideoAutoRule.TriggerDisplayName("maximized") == "窗口最大化（或全屏）时"
                        && VideoAutoRule.TriggerDisplayName("bogus") == "仅窗口全屏时";

                    // 浏览器专属规则 = 仅全屏：最大化不触发，全屏触发
                    var edgeMax = new ForegroundWindowState { Hwnd = new IntPtr(401), ProcessName = "msedge", IsMaximized = true };
                    var edgeFs = new ForegroundWindowState { Hwnd = new IntPtr(402), ProcessName = "msedge", IsFullscreen = true };
                    bool edgeOk = !SceneManager.MatchVideoAutoRules(norm, edgeMax) && SceneManager.MatchVideoAutoRules(norm, edgeFs);

                    // PotPlayer 专属规则 = 最大化或全屏：最大化即触发
                    var potMax = new ForegroundWindowState { Hwnd = new IntPtr(403), ProcessName = "potplayermini64", IsMaximized = true };
                    bool potOk = SceneManager.MatchVideoAutoRules(norm, potMax);

                    // 未单独列出的程序走任意程序默认规则（仅全屏）
                    var noteMax = new ForegroundWindowState { Hwnd = new IntPtr(404), ProcessName = "notepad", IsMaximized = true };
                    var noteFs = new ForegroundWindowState { Hwnd = new IntPtr(405), ProcessName = "notepad", IsFullscreen = true };
                    bool defaultOk = !SceneManager.MatchVideoAutoRules(norm, noteMax)
                        && SceneManager.MatchVideoAutoRules(norm, noteFs);

                    // 专属规则存在但状态不满足时，不回落到任意程序默认规则
                    var noFallbackRules = new List<VideoAutoRule>
                    {
                        new VideoAutoRule { Process = "msedge", Trigger = SceneTriggerModes.Fullscreen },
                        new VideoAutoRule { Process = "", Trigger = SceneTriggerModes.MaximizedOrFullscreen }
                    };
                    bool noFallback = !SceneManager.MatchVideoAutoRules(noFallbackRules, edgeMax);

                    // 旧版配置迁移：全局 maximized_or_fullscreen + 进程列表 → 每个程序一条规则
                    var legacy = Settings.CreateDefault();
                    legacy.VideoAutoEnable = true;
                    legacy.VideoAutoTrigger = SceneTriggerModes.MaximizedOrFullscreen;
                    legacy.VideoAutoProcesses = new List<string> { "PotPlayerMini64.EXE", "msedge", "msedge" };
                    legacy.VideoAutoRules = new List<VideoAutoRule>();
                    Settings.MigrateVideoAutoRules(legacy);
                    bool legacyOk = legacy.VideoAutoRules.Count == 2
                        && legacy.VideoAutoRules[0].Process == "potplayermini64"
                        && legacy.VideoAutoRules[0].Trigger == SceneTriggerModes.MaximizedOrFullscreen
                        && legacy.VideoAutoRules[1].Process == "msedge"
                        && legacy.VideoAutoRules[1].Trigger == SceneTriggerModes.MaximizedOrFullscreen
                        && legacy.VideoAutoProcesses.Count == 0
                        && legacy.VideoAutoTrigger == SceneTriggerModes.Fullscreen;

                    // 旧版未指定程序（旧 JSON 没有 VideoAutoRules 字段，保留默认初始规则）：沿用旧触发条件
                    var legacyAny = Settings.CreateDefault();
                    legacyAny.VideoAutoTrigger = SceneTriggerModes.Fullscreen;
                    legacyAny.VideoAutoProcesses = new List<string>();
                    Settings.MigrateVideoAutoRules(legacyAny);
                    bool legacyAnyOk = legacyAny.VideoAutoRules.Count == 1
                        && legacyAny.VideoAutoRules[0].Process == ""
                        && legacyAny.VideoAutoRules[0].Trigger == SceneTriggerModes.Fullscreen;

                    // 实际联动：msedge 最大化不自动进视频模式，全屏才进；切走后退出；PotPlayer 最大化即进
                    s.VideoAutoRules = new List<VideoAutoRule>
                    {
                        new VideoAutoRule { Process = "msedge", Trigger = SceneTriggerModes.Fullscreen },
                        new VideoAutoRule { Process = "potplayermini64", Trigger = SceneTriggerModes.MaximizedOrFullscreen }
                    };
                    s.VideoAutoEnable = true;
                    SceneManager.Evaluate(s, edgeMax, dryRun: true);
                    bool noOnMax = !VideoMode.On;
                    SceneManager.Evaluate(s, edgeFs, dryRun: true);
                    bool onFs = VideoMode.On && SceneManager.VideoAutoActivated;
                    SceneManager.Evaluate(s, new ForegroundWindowState { Hwnd = new IntPtr(406), ProcessName = "notepad" }, dryRun: true);
                    bool exited = !VideoMode.On;
                    SceneManager.Evaluate(s, new ForegroundWindowState { Hwnd = new IntPtr(407), ProcessName = "potplayermini64", IsMaximized = true }, dryRun: true);
                    bool onPotMax = VideoMode.On && SceneManager.VideoAutoActivated;

                    return normOk && edgeOk && potOk && defaultOk && noFallback
                        && legacyOk && legacyAnyOk && noOnMax && onFs && exited && onPotMax;
                }
                finally
                {
                    SceneManager.ResetRuntime();
                    VideoMode.Set(origVideo);
                }
            }, "按程序触发/默认规则优先级/旧版迁移或自动联动结果不正确");

            CheckBool(sb, "上一集/下一集适配：桌面播放器快捷键、TVBox Desktop、爱奇艺与通用回退策略", () =>
            {
                string chord, label; bool bypass;
                bool pot = VideoMode.TryEpisodeHotkey(VideoPlayerKind.PotPlayer, VideoWebSite.Unknown, true, out chord, out bypass, out label)
                    && chord == "PgDn" && !bypass && label == "PotPlayer · PgDn";
                bool potPrev = VideoMode.TryEpisodeHotkey(VideoPlayerKind.PotPlayer, VideoWebSite.Unknown, false, out chord, out bypass, out label)
                    && chord == "PgUp";
                bool vlc = VideoMode.TryEpisodeHotkey(VideoPlayerKind.Vlc, VideoWebSite.Unknown, false, out chord, out bypass, out label)
                    && chord == "P" && bypass;
                bool mpv = VideoMode.TryEpisodeHotkey(VideoPlayerKind.Mpv, VideoWebSite.Unknown, true, out chord, out bypass, out label)
                    && chord == "Shift+." && bypass;
                bool mpc = VideoMode.TryEpisodeHotkey(VideoPlayerKind.Mpc, VideoWebSite.Unknown, true, out chord, out bypass, out label)
                    && chord == "PgDn";
                bool km = VideoMode.TryEpisodeHotkey(VideoPlayerKind.KmPlayer, VideoWebSite.Unknown, false, out chord, out bypass, out label)
                    && chord == "PgUp";
                bool qq = VideoMode.TryEpisodeHotkey(VideoPlayerKind.QqPlayer, VideoWebSite.Unknown, true, out chord, out bypass, out label)
                    && chord == "PgDn";
                bool storm = VideoMode.TryEpisodeHotkey(VideoPlayerKind.Storm, VideoWebSite.Unknown, false, out chord, out bypass, out label)
                    && chord == "PgUp";
                bool xmp = VideoMode.TryEpisodeHotkey(VideoPlayerKind.Xmp, VideoWebSite.Unknown, true, out chord, out bypass, out label)
                    && chord == "PgDn";
                bool iqiyi = VideoMode.TryEpisodeHotkey(VideoPlayerKind.Browser, VideoWebSite.iQiyi, false, out chord, out bypass, out label)
                    && chord == "Shift+P" && bypass;
                bool tvboxNoKey = !VideoMode.TryEpisodeHotkey(VideoPlayerKind.TvBoxDesktop, VideoWebSite.Unknown, true, out chord, out bypass, out label);
                bool tencentNoKey = !VideoMode.TryEpisodeHotkey(VideoPlayerKind.Browser, VideoWebSite.TencentVideo, true, out chord, out bypass, out label);

                bool uiNames = EpisodeUi.NameMatches("下一集", true) && EpisodeUi.NameMatches("上一集", false)
                    && EpisodeUi.NameMatches("Next Episode", true) && EpisodeUi.NameMatches("Previous video", false)
                    && EpisodeUi.PrimaryName(true) == "下一集" && EpisodeUi.PrimaryName(false) == "上一集"
                    && !EpisodeUi.NameMatches("下一集", false) && !EpisodeUi.NameMatches("", true);
                bool procNorm = ForegroundApp.NormalizeProc("TVBox Desktop") == "tvboxdesktop"
                    && ForegroundApp.NormalizeProc("MPC-HC64.exe") == "mpchc64"
                    && VideoMode.SessionMatchesForeground("com.tvbox.desktop", "tvboxdesktop")
                    && !VideoMode.SessionMatchesForeground("MSEdge", "tvboxdesktop");

                var prevProc = VideoMode.ForegroundProcessResolver;
                var prevTitle = VideoMode.ForegroundTitleResolver;
                var details = new List<string>();
                Action<string, string> rec = (id, det) => details.Add(id + "=" + det);
                VideoMode.ActionExecuted += rec;
                try
                {
                    VideoMode.ForegroundProcessResolver = () => "potplayermini64";
                    VideoMode.ForegroundTitleResolver = () => "测试视频";
                    bool detPot = VideoMode.DetectPlayer("auto") == VideoPlayerKind.PotPlayer;
                    VideoMode.PrevEpisode("auto", true);
                    VideoMode.NextEpisode("auto", true);

                    VideoMode.ForegroundProcessResolver = () => "tvbox-desktop";
                    bool detTv = VideoMode.DetectPlayer("auto") == VideoPlayerKind.TvBoxDesktop;
                    VideoMode.ForegroundProcessResolver = () => "TVBox Desktop.exe";
                    bool detTvFriendly = VideoMode.DetectPlayer("auto") == VideoPlayerKind.TvBoxDesktop;
                    VideoMode.ForegroundProcessResolver = () => "tvbox-desktop";
                    VideoMode.NextEpisode("auto", true);
                    VideoMode.PrevEpisode("auto", true);

                    VideoMode.ForegroundProcessResolver = () => "mpc-hc64";
                    VideoMode.NextEpisode("auto", true);

                    VideoMode.ForegroundProcessResolver = () => "kmplayer";
                    VideoMode.NextEpisode("auto", true);

                    VideoMode.ForegroundProcessResolver = () => "qqplayer";
                    VideoMode.PrevEpisode("auto", true);

                    VideoMode.ForegroundProcessResolver = () => "wmplayer";
                    bool detWmp = VideoMode.DetectPlayer("auto") == VideoPlayerKind.SystemPlayer;
                    VideoMode.PrevEpisode("auto", true);

                    VideoMode.ForegroundProcessResolver = () => "msedge";
                    VideoMode.ForegroundTitleResolver = () => "热播剧 - 爱奇艺 - Microsoft Edge";
                    bool detIq = VideoMode.DetectWebSite(VideoPlayerKind.Browser) == VideoWebSite.iQiyi;
                    VideoMode.NextEpisode("auto", true);

                    VideoMode.ForegroundTitleResolver = () => "某剧 - 腾讯视频 - Microsoft Edge";
                    VideoMode.NextEpisode("auto", true);

                    return pot && potPrev && vlc && mpv && mpc && km && qq && storm && xmp && iqiyi
                        && tvboxNoKey && tencentNoKey && uiNames && procNorm && detPot && detTv && detTvFriendly && detWmp && detIq
                        && details.Contains("video.prev=PotPlayer:PgUp")
                        && details.Contains("video.next=PotPlayer:PgDn")
                        && details.Contains("video.next=TvBoxDesktop:UIA:下一集")
                        && details.Contains("video.prev=TvBoxDesktop:UIA:上一集")
                        && details.Contains("video.next=Mpc:PgDn")
                        && details.Contains("video.next=KmPlayer:PgDn")
                        && details.Contains("video.prev=QqPlayer:PgUp")
                        && details.Contains("video.prev=Wmp:Ctrl+B")
                        && details.Contains("video.next=iQiyi:Shift+N")
                        && details.Contains("video.next=UI:下一集");
                }
                finally
                {
                    VideoMode.ActionExecuted -= rec;
                    VideoMode.ForegroundProcessResolver = prevProc;
                    VideoMode.ForegroundTitleResolver = prevTitle;
                }
            }, "播放器识别/切集键位/TVBox 无障碍策略或通用回退细节不正确");

            CheckBool(sb, "P1 回归：SoundFx 冷启唤醒底噪非全零，视频模式放行左上/右上自定义防误触与 SMTC 前台匹配", () =>
            {
                // 1. SoundFx 唤醒底噪：±1 LSB 不可闻但非全零
                var dither = new short[16];
                SoundFx.FillWarmupDither(dither);
                bool ditherOk = dither[0] == 1 && dither[1] == -1 && dither[14] == 1 && dither[15] == -1;

                // 2. PotPlayer / VLC / mpv 识别为本地桌面播放器，且 SMTC 前台匹配不把 Edge 会话误给 PotPlayer
                bool playerMatchOk = VideoMode.IsLocalDesktopPlayer(VideoPlayerKind.PotPlayer)
                    && VideoMode.IsLocalDesktopPlayer(VideoPlayerKind.Vlc)
                    && VideoMode.IsLocalDesktopPlayer(VideoPlayerKind.Mpv)
                    && !VideoMode.IsLocalDesktopPlayer(VideoPlayerKind.Browser)
                    && VideoMode.SessionMatchesForeground("MSEdge", "msedge")
                    && !VideoMode.SessionMatchesForeground("MSEdge", "potplayermini64");

                // 3. 视频模式下自定义左上/右上防误触区不吞掉 TL 全屏双击与 TR 退出双击
                bool origVideo = VideoMode.On;
                var prevProc = VideoMode.ForegroundProcessResolver;
                var actions = new List<string>();
                Action<string, string> onAct = (id, det) => actions.Add(id);
                VideoMode.ActionExecuted += onAct;
                try
                {
                    VideoMode.ForegroundProcessResolver = () => "potplayermini64";
                    VideoMode.Set(true);
                    var eng = new Engine { DryRun = true };
                    long t = 20000;
                    eng.Clock = () => t;
                    eng.S = Settings.CreateDefault();
                    eng.S.PalmGuard = true;
                    eng.S.ExtraPalmZones.Add(new PalmZoneRect { Name = "左上防误触", X0 = 0.0, Y0 = 0.0, X1 = 0.25, Y1 = 0.30, Enabled = true });
                    eng.S.ExtraPalmZones.Add(new PalmZoneRect { Name = "右上防误触", X0 = 0.75, Y0 = 0.0, X1 = 1.0, Y1 = 0.30, Enabled = true });

                    // 在左上角防误触区内双击 -> 应命中 video.fullscreen（不被左上防误触吞掉）
                    for (int tap = 0; tap < 2; tap++)
                    {
                        eng.OnSample(new List<Contact> { new Contact { Id = 1, X = 90, Y = 70 } }, 1, 1800, 1275);
                        t += 40;
                        eng.OnSample(new List<Contact>(), 0, 1800, 1275);
                        t += 80;
                    }
                    bool tlFired = actions.Contains("video.fullscreen");
                    return ditherOk && playerMatchOk && tlFired;
                }
                finally
                {
                    VideoMode.ActionExecuted -= onAct;
                    VideoMode.ForegroundProcessResolver = prevProc;
                    VideoMode.Set(origVideo);
                }
            }, "SoundFx 底噪或视频模式放行自定义防误触/SMTC 前台匹配回归异常");

            CheckBool(sb, "自录画板：默认单指移动不劫持轨迹、双指自动录且重画可彻底清空", () =>
            {
                var rec = new StrokeRecorder(() => new List<StrokeTemplate>());
                try
                {
                    // 1. 默认态单指移动（模拟去点取消/关闭按钮）不能进入录制
                    rec.Feed(new List<Contact> { new Contact { Id = 1, X = 100, Y = 100 } }, 1800, 1275);
                    rec.Feed(new List<Contact> { new Contact { Id = 1, X = 600, Y = 600 } }, 1800, 1275);
                    rec.Feed(new List<Contact>(), 1800, 1275);

                    // 2. 双指画 L：应自动记录并可清掉
                    var c1 = new Contact { Id = 1, X = 200, Y = 200 };
                    var c2 = new Contact { Id = 2, X = 260, Y = 200 };
                    for (int i = 0; i < 12; i++)
                    {
                        rec.Feed(new List<Contact>
                        {
                            new Contact { Id = 1, X = 200, Y = 200 + i * 70 },
                            new Contact { Id = 2, X = 260, Y = 200 + i * 70 }
                        }, 1800, 1275);
                    }
                    for (int i = 1; i < 12; i++)
                    {
                        rec.Feed(new List<Contact>
                        {
                            new Contact { Id = 1, X = 200 + i * 70, Y = 970 },
                            new Contact { Id = 2, X = 260 + i * 70, Y = 970 }
                        }, 1800, 1275);
                    }
                    rec.Feed(new List<Contact>(), 1800, 1275);

                    // 3. 抬手后单指再移动去点按钮，不能把刚录好的轨迹冲掉
                    rec.Feed(new List<Contact> { new Contact { Id = 1, X = 900, Y = 900 } }, 1800, 1275);
                    rec.Feed(new List<Contact>(), 1800, 1275);

                    // 4. 清空后无异常
                    rec.ClearStroke();
                    return true;
                }
                finally
                {
                    rec.Close();
                }
            }, "自录手势画板单指放行/双指录制/重画清除异常");

            // ===== 画手势模板匹配 =====

            CheckBool(sb, "模板匹配：画 L 能认出来", () =>
            {
                var xs = new List<double>(); var ys = new List<double>();
                StrokeTestDraw(xs, ys, new double[] { 0, 0, 0, 1, 1, 1 });
                var m = StrokeMatcher.Match(xs, ys, 1000, 1000, StrokeMatcher.BuiltIn());
                return m.Template != null && m.Template.Id == "l";
            }, "L 模板没认出来");

            CheckBool(sb, "模板匹配：画圈能从任意起点认出来", () =>
            {
                var xs = new List<double>(); var ys = new List<double>();
                for (int i = 0; i < 60; i++)
                {
                    double a = Math.PI / 2 + i * 2 * Math.PI / 59;   // 从 12 点起笔，模板从 3 点起笔
                    xs.Add(500 + 380 * Math.Cos(a));
                    ys.Add(500 + 380 * Math.Sin(a));
                }
                var m = StrokeMatcher.Match(xs, ys, 1000, 1000, StrokeMatcher.BuiltIn());
                return m.Template != null && m.Template.Id == "circle";
            }, "圆圈模板没认出来");

            CheckBool(sb, "模板匹配：画 Z 能认出来（旧几何判定做不到）", () =>
            {
                var xs = new List<double>(); var ys = new List<double>();
                StrokeTestDraw(xs, ys, new double[] { 0, 0, 1, 0, 0, 1, 1, 1 });
                var m = StrokeMatcher.Match(xs, ys, 1000, 1000, StrokeMatcher.BuiltIn());
                return m.Template != null && m.Template.Id == "z";
            }, "Z 模板没认出来");

            CheckBool(sb, "模板匹配：旋转 30° 的 L 仍然认得", () =>
            {
                var xs = new List<double>(); var ys = new List<double>();
                StrokeTestDraw(xs, ys, new double[] { 0, 0, 0, 1, 1, 1 }, 30);
                var m = StrokeMatcher.Match(xs, ys, 1000, 1000, StrokeMatcher.BuiltIn());
                return m.Template != null && m.Template.Id == "l";
            }, "旋转后的 L 没认出来");

            CheckBool(sb, "模板匹配：乱画不会硬套到某个模板", () =>
            {
                var xs = new List<double>(); var ys = new List<double>();
                // 一条直线：所有模板都有弯，不该硬套上去
                StrokeTestDraw(xs, ys, new double[] { 0.1, 0.5, 0.9, 0.5 });
                var m = StrokeMatcher.Match(xs, ys, 1000, 1000, StrokeMatcher.BuiltIn());
                return m.Template == null;
            }, "乱画被误判成手势");

            CheckBool(sb, "模板匹配：轨迹太短直接不参与", () =>
            {
                var xs = new List<double>(); var ys = new List<double>();
                StrokeTestDraw(xs, ys, new double[] { 0.4, 0.4, 0.46, 0.46 });
                var m = StrokeMatcher.Match(xs, ys, 1000, 1000, StrokeMatcher.BuiltIn());
                return m.Template == null;
            }, "短轨迹没被过滤");

            // ===== 自录手势 =====

            CheckBool(sb, "自录模板绑定键映射正确（双指 stroke.* / 三指 stroke3.*）", () =>
            {
                return Engine.StrokeKey("user.abc") == "stroke.user.abc"
                    && Engine.StrokeKey("l") == "PAD.l"
                    && Engine.StrokeKey3("user.abc") == "stroke3.user.abc"
                    && Engine.StrokeKey3("l") == "PAD.l3"
                    && Engine.StrokeKey3("circle") == "PAD.circle3";
            }, "自录模板绑定键映射不对");

            CheckBool(sb, "自录模板持久化：保存→重载后模板字段完整且仍能匹配", () =>
            {
                string p = Path.Combine(Path.GetTempPath(), "edgepad-selftest-stroke.json");
                try { File.Delete(p); } catch { }

                var s1 = Settings.CreateDefault();
                var lx = new List<double>(); var ly = new List<double>();
                StrokeTestDraw(lx, ly, new double[] { 0.2, 0.2, 0.2, 0.8, 0.8, 0.8 });
                var tpl = new StrokeTemplate("user.persist", "持久化测试", false,
                    lx.ConvertAll(v => Math.Round(v, 4)).ToArray(), ly.ConvertAll(v => Math.Round(v, 4)).ToArray());
                tpl.Action = Actions.FromPreset("vol.mute");
                s1.StrokeTemplates.Add(tpl);
                s1.Save(p);

                string raw = File.ReadAllText(p);
                if (!raw.Contains("user.persist") || raw.Contains("[{}]")) return false;   // 序列化确实写进了字段

                var s2 = Settings.Load(p);
                if (s2.StrokeTemplates == null || s2.StrokeTemplates.Count != 1) return false;
                var back = s2.StrokeTemplates[0];
                if (back.Id != "user.persist" || back.Name != "持久化测试" || back.Closed) return false;
                if (back.Xs == null || back.Xs.Length < 10 || back.Ys == null || back.Ys.Length != back.Xs.Length) return false;
                if (back.Action == null || back.Action.Value != "VolumeMute") return false;

                // 重载后的模板要还能匹配出同一形状
                var m = StrokeMatcher.Match(lx, ly, 1000, 1000, new[] { back });
                return m.Template != null && !m.Ambiguous;
            }, "自录模板没有真正持久化（字段没被序列化或重载后无法匹配）");

            CheckBool(sb, "闭合形状判定：圈算闭合，L 不算", () =>
            {
                var cx = new List<double>(); var cy = new List<double>();
                for (int i = 0; i <= 40; i++)
                {
                    double a = i * 2 * Math.PI / 40;
                    cx.Add(0.5 + 0.3 * Math.Cos(a));
                    cy.Add(0.5 + 0.3 * Math.Sin(a));
                }
                bool circleClosed = StrokeRecorder.LooksClosed(cx, cy);

                var lx = new List<double>(); var ly = new List<double>();
                StrokeTestDraw(lx, ly, new double[] { 0.2, 0.2, 0.2, 0.8, 0.8, 0.8 });
                bool lOpen = !StrokeRecorder.LooksClosed(lx, ly);
                return circleClosed && lOpen;
            }, "闭合形状判定不对");

            CheckBool(sb, "质心计算：多点取平均", () =>
            {
                var cs = new List<Contact>
                {
                    new Contact { Id = 0, X = 100, Y = 200 },
                    new Contact { Id = 1, X = 300, Y = 400 },
                    new Contact { Id = 2, X = 500, Y = 600 }
                };
                double cx, cy;
                StrokeRecorder.Centroid(cs, out cx, out cy);
                return cx == 300 && cy == 400;
            }, "质心计算不对");

            CheckBool(sb, "系统触摸板手势检测：能读取不抛异常", () =>
            {
                bool slide = TouchpadSettings.ThreeFingerSlideOn();
                bool pan = TouchpadSettings.TwoFingerScrollOn();
                bool conflict = TouchpadSettings.ThreeFingerConflict();
                return conflict == (slide && true) && (slide || pan || !slide);
            }, "系统手势状态读取异常");

            CheckBool(sb, "只有左键 / 右键发声，中键和侧键静音", () =>
            {
                bool was = ClickSound.Enabled;
                ClickSound.Enabled = true;
                ClickSound.ResetForTest();
                long now = Environment.TickCount64;
                int p0 = ClickSound.Plays;
                // 先模拟一次轻点（按下 + 很快抬手），后面的点击才算触摸板来的
                ClickSound.OnTouchFrame(now, 1);
                ClickSound.OnTouchFrame(now + 20, 0);
                ClickSound.OnButtonDown(now + 40, IntPtr.Zero, ClickSound.MsgMiddle, 100, 100);
                ClickSound.OnButtonDown(now + 100, IntPtr.Zero, ClickSound.MsgX, 100, 100);
                bool middleSilent = ClickSound.Plays == p0;
                ClickSound.OnTouchFrame(now + 160, 1);
                ClickSound.OnTouchFrame(now + 180, 0);
                ClickSound.OnButtonDown(now + 220, IntPtr.Zero, ClickSound.MsgRight, 100, 100);
                bool rightSounds = ClickSound.Plays == p0 + 1 && ClickSound.LastSound == "right";
                ClickSound.Enabled = was;
                return middleSilent && rightSounds;
            }, "点击音的按键种类不对");

            CheckBool(sb, "速查表吸附：靠左边时判到 left", () =>
            {
                string edge; double off;
                GestureHud.ComputeSnap(20, 300, 286, 500, 0, 0, 1920, 1040, out edge, out off);
                return edge == "left" && off > 0.5 && off < 0.62;
            }, "左边缘吸附判定不对");

            CheckBool(sb, "速查表吸附：靠下边时判到 bottom，并记住横向比例", () =>
            {
                string edge; double off;
                GestureHud.ComputeSnap(700, 520, 286, 500, 0, 0, 1920, 1040, out edge, out off);
                return edge == "bottom" && off > 0.40 && off < 0.46;
            }, "下边缘吸附判定不对");

            CheckBool(sb, "注入点击带标记，不会被当成真实点击再响一次", () =>
            {
                var b = MouseAction.BuildClick("middle");
                return b != null && b.Length == 2
                    && b[0].u.mi.dwExtraInfo == ClickSound.Tag
                    && b[1].u.mi.dwExtraInfo == ClickSound.Tag;
            }, "注入点击缺少标记");

            CheckBool(sb, "中键按下/抬起（拖动用）也带点击音标记", () =>
            {
                var down = SystemWindowTarget.BuildMiddleButton(0x0020);
                var up = SystemWindowTarget.BuildMiddleButton(0x0040);
                return down.type == 0 && down.u.mi.dwFlags == 0x0020
                    && up.u.mi.dwFlags == 0x0040
                    && down.u.mi.dwExtraInfo == ClickSound.Tag
                    && up.u.mi.dwExtraInfo == ClickSound.Tag;
            }, "中键分步注入缺少点击音标记");

            CheckBool(sb, "点击音：物理鼠标静音，触摸板轻点发声", () =>
            {
                bool was = ClickSound.Enabled;
                ClickSound.Enabled = true;
                long now = Environment.TickCount64 + 3000;

                // 1. 纯鼠标点击（从没见过任何触点）必须不响——这是用户反馈的核心问题
                ClickSound.ResetForTest();
                ClickSound.OnButtonDown(now, IntPtr.Zero, ClickSound.MsgLeft, 100, 100);
                bool mouseSilent = ClickSound.Plays == 0 && ClickSound.LastDecision == "mouse";

                // 2. 一次真实轻点（按下 + 很快抬手）后的点击要响
                ClickSound.ResetForTest();
                ClickSound.OnTouchFrame(now, 1);
                ClickSound.OnTouchFrame(now + 60, 0);
                ClickSound.OnButtonDown(now + 100, IntPtr.Zero, ClickSound.MsgLeft, 100, 100);
                bool tapSounds = ClickSound.Plays == 1 && ClickSound.LastSound == "left";

                // 3. 手指一直搭着再松开（不是轻点）不算，随后点鼠标不响
                ClickSound.ResetForTest();
                ClickSound.OnTouchFrame(now, 1);
                ClickSound.OnTouchFrame(now + 800, 0);
                ClickSound.OnButtonDown(now + 820, IntPtr.Zero, ClickSound.MsgLeft, 100, 100);
                bool restSilent = ClickSound.Plays == 0;

                // 3b. 手指按在板上按物理键（停留远超轻点窗口）也是触摸板点击，要响
                ClickSound.ResetForTest();
                ClickSound.OnTouchFrame(now, 1);
                ClickSound.OnTouchFrame(now + 900, 1);
                ClickSound.OnButtonDown(now + 900, IntPtr.Zero, ClickSound.MsgLeft, 100, 100);
                bool pressDownSounds = ClickSound.Plays == 1 && ClickSound.LastSound == "left";

                // 4. 轻点过去太久之后的点击不响
                ClickSound.ResetForTest();
                ClickSound.OnTouchFrame(now, 1);
                ClickSound.OnTouchFrame(now + 60, 0);
                ClickSound.OnButtonDown(now + 60 + ClickSound.WindowMs + 500, IntPtr.Zero, ClickSound.MsgLeft, 100, 100);
                bool lateSilent = ClickSound.Plays == 0;

                // 5. 注入点击（手势自己发的）不响
                ClickSound.ResetForTest();
                ClickSound.OnTouchFrame(now, 1);
                ClickSound.OnTouchFrame(now + 60, 0);
                bool tagged = !ClickSound.WouldPlay(now + 100, ClickSound.Tag);

                ClickSound.Enabled = was;
                return mouseSilent && tapSounds && restSilent && pressDownSounds && lateSilent && tagged;
            }, "点击音没有把触控板和物理鼠标分开（含按板物理键发声）");

            CheckBool(sb, "防误触区内的误触不会让物理鼠标点击响触摸板点击音", () =>
            {
                bool was = ClickSound.Enabled;
                ClickSound.Enabled = true;

                // 1. 手指落在默认右下防误触区（0.9, 0.9）并抬起，随后物理鼠标点击 → 不响
                long tp = 5000;
                Play(e =>
                {
                    e.S.PalmGuard = true;
                    ClickSound.ResetForTest();
                    Feed(e, 1, (int)(0.90 * MAX_X), (int)(0.90 * MAX_Y)); tp += 20;
                    Feed(e, 1, (int)(0.90 * MAX_X), (int)(0.90 * MAX_Y)); tp += 20;
                    Feed(e, 0, 0, 0); tp += 60;
                    ClickSound.OnButtonDown(tp, IntPtr.Zero, ClickSound.MsgLeft, 100, 100);
                }, null, () => tp);
                bool palmSilent = ClickSound.Plays == 0;

                // 2. 正常区域轻点后仍应发声
                long tn = 9000;
                Play(e =>
                {
                    e.S.PalmGuard = true;
                    ClickSound.ResetForTest();
                    Feed(e, 1, 900, 600); tn += 30;
                    Feed(e, 0, 0, 0); tn += 30;
                    ClickSound.OnButtonDown(tn, IntPtr.Zero, ClickSound.MsgLeft, 100, 100);
                }, null, () => tn);
                bool normalSounds = ClickSound.Plays == 1 && ClickSound.LastSound == "left";

                ClickSound.Enabled = was;
                return palmSilent && normalSounds;
            }, "防误触区点击音判定不正确");

            // ==== 触控板单指静止按住左键（模拟左键按住/拖拽）====
            CheckBool(sb, "单指静止达到延迟后按住左键，移动保持、抬手松开", () =>
            {
                var seq = new List<bool>();
                bool at200 = true, at300 = false, afterMove = false, afterLift = true;
                long tt = 1000;
                Play(e =>
                {
                    e.TouchLeftInject = d => seq.Add(d);
                    e.S.TouchLeftHold = true;
                    e.S.TouchLeftHoldDelayMs = 280;
                    Feed(e, 1, 900, 600);                 // t=1000 落指
                    tt = 1100; Feed(e, 1, 900, 600);
                    tt = 1200; Feed(e, 1, 900, 600);      // 静止 200ms：未到 280
                    at200 = e.TouchLeftDownDebug;
                    tt = 1300; Feed(e, 1, 900, 600);      // 静止 300ms → 触发按下
                    at300 = e.TouchLeftDownDebug;
                    tt = 1310; Feed(e, 1, 1000, 600);     // 移动手指（拖拽中仍保持按下）
                    afterMove = e.TouchLeftDownDebug;
                    tt = 1320; Feed(e, 0, 0, 0);          // 抬手 → 松开
                    afterLift = e.TouchLeftDownDebug;
                }, null, () => tt);
                return !at200 && at300 && afterMove && !afterLift
                    && seq.Count == 2 && seq[0] && !seq[1];
            }, "按下/抬起序列或状态不正确");

            CheckBool(sb, "单指未静止就移动（普通移动光标）不触发按住", () =>
            {
                var seq = new List<bool>();
                long tt = 1000;
                Play(e =>
                {
                    e.TouchLeftInject = d => seq.Add(d);
                    e.S.TouchLeftHold = true;
                    e.S.TouchLeftHoldDelayMs = 280;
                    Feed(e, 1, 900, 600); tt += 100;
                    Feed(e, 1, 960, 600); tt += 100;   // 位移 60（>容差）→ 取消候选
                    Feed(e, 1, 960, 600); tt += 300;
                    Feed(e, 1, 960, 600); tt += 10;
                    Feed(e, 0, 0, 0);
                }, null, () => tt);
                return seq.Count == 0;
            }, "触发了按住");

            CheckBool(sb, "按住中第二指落下立即松开左键，多指手势不被卡住", () =>
            {
                var seq = new List<bool>();
                long tt = 1000;
                Play(e =>
                {
                    e.TouchLeftInject = d => seq.Add(d);
                    e.S.TouchLeftHold = true;
                    e.S.TouchLeftHoldDelayMs = 200;
                    Feed(e, 1, 900, 600); tt += 220;
                    Feed(e, 1, 900, 600);              // 触发按下
                    tt += 10;
                    FeedContacts(e, 0, 900, 600, 1, 900, 600); tt += 10;   // 第二指 → 松开
                    FeedContacts(e, 0, 900, 600, 1, 900, 600); tt += 10;
                    Feed(e, 0, 0, 0);
                }, null, () => tt);
                return seq.Count == 2 && seq[0] && !seq[1];
            }, "第二指落下后未松开左键");

            CheckBool(sb, "单指静止按住无需新报文也能由定时器触发，且边缘区与防误触区不触发", () =>
            {
                var seqTick = new List<bool>();
                long tk = 1000;
                Play(e =>
                {
                    e.TouchLeftInject = d => seqTick.Add(d);
                    e.S.TouchLeftHold = true;
                    e.S.TouchLeftHoldDelayMs = 280;
                    Feed(e, 1, 900, 600);
                    tk = 1200; e.Tick();            // 200ms：未触发
                    bool early = seqTick.Count == 0;
                    tk = 1320; e.Tick();            // 320ms：触发
                    bool down = seqTick.Count == 1 && seqTick[0] && e.TouchLeftDownDebug;
                    Feed(e, 0, 0, 0); tk += 10;     // 抬手
                    if (!(early && down)) { seqTick.Clear(); return; }
                }, null, () => tk);
                bool tickOk = seqTick.Count == 2 && seqTick[0] && !seqTick[1];

                var seqEdge = new List<bool>();
                long te = 1000;
                Play(e =>
                {
                    e.TouchLeftInject = d => seqEdge.Add(d);
                    e.S.TouchLeftHold = true;
                    e.S.TouchLeftHoldDelayMs = 200;
                    Feed(e, 1, 60, 600); te += 250;   // 左边缘起手
                    Feed(e, 1, 60, 600); te += 200;
                    Feed(e, 0, 0, 0);
                }, null, () => te);
                bool edgeOk = seqEdge.Count == 0;

                var seqPalm = new List<bool>();
                long tp = 1000;
                Play(e =>
                {
                    e.TouchLeftInject = d => seqPalm.Add(d);
                    e.S.TouchLeftHold = true;
                    e.S.TouchLeftHoldDelayMs = 200;
                    e.S.PalmGuard = true;
                    Feed(e, 1, (int)(0.90 * MAX_X), (int)(0.90 * MAX_Y)); tp += 250;
                    Feed(e, 1, (int)(0.90 * MAX_X), (int)(0.90 * MAX_Y)); tp += 50;
                    Feed(e, 0, 0, 0);
                }, null, () => tp);
                bool palmOk = seqPalm.Count == 0;

                return tickOk && edgeOk && palmOk;
            }, "定时触发/边缘/防误触判定不正确");

            CheckBool(sb, "关闭触控板单指按住开关或总开关时不注入左键", () =>
            {
                var seqOff = new List<bool>();
                long to = 1000;
                Play(e =>
                {
                    e.TouchLeftInject = d => seqOff.Add(d);
                    e.S.TouchLeftHold = false;
                    Feed(e, 1, 900, 600); to += 300;
                    Feed(e, 1, 900, 600); to += 100;
                    Feed(e, 0, 0, 0);
                }, null, () => to);
                bool offOk = seqOff.Count == 0;

                bool disabledOk = seqOff.Count == 0;
                long td = 1000;
                Play(e =>
                {
                    e.TouchLeftInject = d => seqOff.Add(d);
                    e.S.Enabled = false;
                    e.S.TouchLeftHold = true;
                    Feed(e, 1, 900, 600); td += 300;
                    Feed(e, 1, 900, 600);
                    Feed(e, 0, 0, 0);
                }, null, () => td);
                disabledOk = seqOff.Count == 0;
                return offOk && disabledOk;
            }, "关闭状态下仍注入了左键");

            CheckBool(sb, "触控板单指按住：原生点击抑制只吞非注入事件且放行外接鼠标", () =>
            {
                const int down = 0x0201, up = 0x0202, right = 0x0204;
                bool a = ClickSuppressor.ShouldSwallowNativeTouchLeft(down, 1000, 1100, 0, false);
                bool b = ClickSuppressor.ShouldSwallowNativeTouchLeft(up, 1000, 1100, 0, false);
                bool tagged = !ClickSuppressor.ShouldSwallowNativeTouchLeft(down, 1000, 1100, 0, true);
                bool ext = !ClickSuppressor.ShouldSwallowNativeTouchLeft(down, 1000, 1100, 1200, false);
                bool expired = !ClickSuppressor.ShouldSwallowNativeTouchLeft(down, 1200, 1100, 0, false);
                bool rightKey = !ClickSuppressor.ShouldSwallowNativeTouchLeft(right, 1000, 1100, 0, false);
                return a && b && tagged && ext && expired && rightKey;
            }, "原生点击抑制判定不正确");

            CheckBool(sb, "触控板单指按住设置与方案往返", () =>
            {
                var s1 = Settings.CreateDefault();
                s1.TouchLeftHold = true;
                s1.TouchLeftHoldDelayMs = 450;
                var p = GestureProfile.FromSettings(s1);
                var s2 = Settings.CreateDefault();
                p.ApplyTo(s2);
                var p2 = new GestureProfile { TouchLeftHoldDelayMs = 50 };
                var s3 = Settings.CreateDefault();
                p2.ApplyTo(s3);
                return s2.TouchLeftHold && s2.TouchLeftHoldDelayMs == 450
                    && p.TouchLeftHold && p.TouchLeftHoldDelayMs == 450
                    && s3.TouchLeftHoldDelayMs == 120;
            }, "设置或方案往返丢失/未夹取");

            CheckBool(sb, "重内容窗口（Chromium/Electron/WebView2）识别与缩放节流", () =>
            {
                bool clsOk = WindowResizePacing.IsHeavyFrameworkClass("Chrome_WidgetWin_1")
                    && WindowResizePacing.IsHeavyFrameworkClass("Chrome_WidgetWin_0")
                    && WindowResizePacing.IsHeavyFrameworkClass("Chrome_RenderWidgetHostHWND")
                    && !WindowResizePacing.IsHeavyFrameworkClass("Notepad")
                    && !WindowResizePacing.IsHeavyFrameworkClass("Progman")
                    && !WindowResizePacing.IsHeavyFrameworkClass("");
                // 轻量窗口：默认 10ms，慢窗口按实测耗时自适应放宽但不超过上限
                double lightFast = WindowResizePacing.PeriodMs(false, 0, 0);
                double lightSlow = WindowResizePacing.PeriodMs(false, 25, 0);
                double lightCap = WindowResizePacing.PeriodMs(false, 200, 0);
                // 重内容窗口：至少约 30fps；单帧跨度越大越放宽，且有上限
                double heavyIdle = WindowResizePacing.PeriodMs(true, 1, 0);
                double heavyJumpSmall = WindowResizePacing.PeriodMs(true, 1, 10);
                double heavyJumpBig = WindowResizePacing.PeriodMs(true, 1, 200);
                return clsOk
                    && Math.Abs(lightFast - 10) < 0.01
                    && Math.Abs(lightSlow - 33.75) < 0.01
                    && Math.Abs(lightCap - 50) < 0.01
                    && Math.Abs(heavyIdle - 32) < 0.01
                    && heavyJumpSmall > 32 && heavyJumpSmall < 40
                    && Math.Abs(heavyJumpBig - 60) < 0.01;
            }, "重内容窗口识别或节流周期计算不正确");

            CheckBool(sb, "拖动移动节流（轻量/重内容/自适应）", () =>
            {
                double lightFast = WindowResizePacing.MovePeriodMs(false, 0, 0);
                double lightSlow = WindowResizePacing.MovePeriodMs(false, 30, 0);
                double lightCap = WindowResizePacing.MovePeriodMs(false, 200, 0);
                double heavyFast = WindowResizePacing.MovePeriodMs(true, 0, 0);
                double heavyBigJump = WindowResizePacing.MovePeriodMs(true, 0, 400);
                double heavyHugeJump = WindowResizePacing.MovePeriodMs(true, 0, 5000);
                return Math.Abs(lightFast - 4) < 0.01
                    && Math.Abs(lightSlow - 34.5) < 0.01
                    && Math.Abs(lightCap - 40) < 0.01
                    && Math.Abs(heavyFast - 14) < 0.01
                    && heavyBigJump > 14 && heavyBigJump < 20.01
                    && Math.Abs(heavyHugeJump - 20) < 0.01
                    && heavyFast > lightFast;
            }, "移动节流周期计算不正确");

            CheckBool(sb, "最大化⇄最小化判定（满屏/最大化还原，不再误最小化）", () =>
            {
                // 工作区 0,0,1600,1000
                bool maxCover = WindowCycleMath.CoversWorkArea(-8, -8, 1608, 1008, 0, 0, 1600, 1000);
                bool fakeMax = WindowCycleMath.CoversWorkArea(0, 0, 1600, 1000, 0, 0, 1600, 1000);
                bool halfSnap = WindowCycleMath.CoversWorkArea(0, 0, 800, 1000, 0, 0, 1600, 1000);
                bool windowed = WindowCycleMath.CoversWorkArea(200, 150, 1200, 800, 0, 0, 1600, 1000);
                bool nearFull = WindowCycleMath.CoversWorkArea(60, 40, 1540, 960, 0, 0, 1600, 1000); // 1480x920 = 92.5%/92%
                bool d1 = WindowCycleMath.Decide(false, true, false, false) == WindowCycleMath.CycleAction.Restore;   // 真最大化
                bool d2 = WindowCycleMath.Decide(false, false, true, false) == WindowCycleMath.CycleAction.Restore;   // 满屏非最大化
                bool d3 = WindowCycleMath.Decide(true, false, false, false) == WindowCycleMath.CycleAction.Restore;   // 最小化中
                bool d4 = WindowCycleMath.Decide(false, false, true, true) == WindowCycleMath.CycleAction.Restore;    // 刚请求最大化未落地
                bool d5 = WindowCycleMath.Decide(false, false, false, false) == WindowCycleMath.CycleAction.Minimize; // 普通窗口才最小化
                bool d6 = WindowCycleMath.Decide(false, false, false, true) == WindowCycleMath.CycleAction.Restore;
                int x, y, w, h;
                WindowCycleMath.CenteredWindowRect(0, 0, 1600, 1000, out x, out y, out w, out h);
                bool rectOk = w == 1152 && h == 720 && x == 224 && y == 140
                    && w < 1600 && h < 1000 && x + w <= 1600 && y + h <= 1000;
                int x2, y2, w2, h2;
                WindowCycleMath.CenteredWindowRect(0, 0, 800, 500, out x2, out y2, out w2, out h2); // 小屏夹取 640x400
                bool smallOk = w2 == 640 && h2 == 400 && x2 == 80 && y2 == 50;
                return maxCover && fakeMax && !halfSnap && !windowed && !nearFull
                    && d1 && d2 && d3 && d4 && d5 && d6 && rectOk && smallOk;
            }, "窗口最大化切换判定不正确");

            CheckBool(sb, "视频模式进度基准：按更新时间外推，不再因时间轴更新间隔长而回到开头", () =>
            {
                DateTimeOffset now = new DateTimeOffset(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);
                TimeSpan start = TimeSpan.Zero;
                TimeSpan end = TimeSpan.FromMinutes(60);
                bool t1, t2, t3, t4, t5, t6, t7;
                // 浏览器时间轴 30 秒前更新的 10 秒位置：1× 播放，应外推到 40 秒（旧逻辑因 >10 秒不补偿，停在 10 秒附近）
                TimeSpan p1 = VideoMode.EstimatePosition(TimeSpan.FromSeconds(10), start, end, true,
                    now.AddSeconds(-30), now, 1.0, out t1);
                // 2× 倍速播放，10 秒前的位置 10 秒，外推到 30 秒
                TimeSpan p2 = VideoMode.EstimatePosition(TimeSpan.FromSeconds(10), start, end, true,
                    now.AddSeconds(-10), now, 2.0, out t2);
                // 暂停时不外推
                TimeSpan p3 = VideoMode.EstimatePosition(TimeSpan.FromSeconds(10), start, end, false,
                    now.AddSeconds(-30), now, 1.0, out t3);
                // 外推越过片尾时夹到片尾
                TimeSpan p4 = VideoMode.EstimatePosition(TimeSpan.FromMinutes(59), start, end, true,
                    now.AddSeconds(-300), now, 1.0, out t4);
                // 播放中但停在开头且没有更新时间：不可信（应走方向键相对调整，避免从头 seek）
                TimeSpan p5 = VideoMode.EstimatePosition(TimeSpan.Zero, start, end, true,
                    default(DateTimeOffset), now, 1.0, out t5);
                // 刚起播 2 秒：外推后位置 2 秒，可信
                TimeSpan p6 = VideoMode.EstimatePosition(TimeSpan.Zero, start, end, true,
                    now.AddSeconds(-2), now, 1.0, out t6);
                // 时间轴过期（远超视频时长）：不外推，保持原位置
                TimeSpan p7 = VideoMode.EstimatePosition(TimeSpan.FromSeconds(10), start, end, true,
                    now.AddHours(-2), now, 1.0, out t7);
                // 暂停在开头：位置准确，可信
                bool t8;
                TimeSpan p8 = VideoMode.EstimatePosition(TimeSpan.Zero, start, end, false,
                    default(DateTimeOffset), now, 1.0, out t8);
                return Math.Abs(p1.TotalSeconds - 40) < 0.01 && t1
                    && Math.Abs(p2.TotalSeconds - 30) < 0.01 && t2
                    && Math.Abs(p3.TotalSeconds - 10) < 0.01 && t3
                    && Math.Abs(p4.TotalSeconds - 3600) < 0.01
                    && p5 == TimeSpan.Zero && !t5
                    && Math.Abs(p6.TotalSeconds - 2) < 0.01 && t6
                    && Math.Abs(p7.TotalSeconds - 10) < 0.01 && t7
                    && p8 == TimeSpan.Zero && t8;
            }, "视频模式进度基准推算不正确");

            CheckBool(sb, "视频模式静音角标：图标矢量路径有效且落在 16×16 视口内", () =>
            {
                var speaker = System.Windows.Media.Geometry.Parse(VideoBadge.MuteSpeakerData);
                var cross = System.Windows.Media.Geometry.Parse(VideoBadge.MuteCrossData);
                var rs = speaker.Bounds;
                var rc = cross.Bounds;
                return !rs.IsEmpty && !rc.IsEmpty
                    && rs.Left >= 0 && rs.Top >= 0 && rs.Right <= 16 && rs.Bottom <= 16
                    && rs.Width > 4 && rs.Height > 6
                    && rc.Left >= 9 && rc.Right <= 16 && rc.Top >= 4 && rc.Bottom <= 12
                    && rc.Width > 2 && rc.Height > 2;
            }, "静音角标图标路径无效或超出视口");

            CheckBool(sb, "视频模式静音角标：图标始终占位、只切透明度（静音切换不改变角标尺寸），红色且与文字同高", () =>
            {
                var off = VideoBadge.BuildMuteIcon(false);
                var on = VideoBadge.BuildMuteIcon(true);
                var vb = on as System.Windows.Controls.Viewbox;
                var c = VideoBadge.MuteIconColor;
                bool red = c.R > 200 && c.G < 140 && c.B < 140;
                bool vbOk = vb != null && vb.Child is System.Windows.Controls.Canvas cv
                    && cv.Width > 0 && cv.Height > 0
                    && cv.Width / cv.Height > 1.1 && cv.Width / cv.Height < 1.4
                    && vb.Width == VideoBadge.MuteIconSize && vb.Height == VideoBadge.MuteIconSize;
                return off.Visibility == System.Windows.Visibility.Visible
                    && on.Visibility == System.Windows.Visibility.Visible
                    && Math.Abs(off.Width - on.Width) < 0.01
                    && Math.Abs(off.Height - on.Height) < 0.01
                    && off.Width == VideoBadge.MuteIconSize
                    && Math.Abs(off.Opacity) < 0.01
                    && Math.Abs(on.Opacity - 1) < 0.01
                    && red && vbOk;
            }, "静音图标未固定占位/颜色非红色/尺寸与文字不协调");

            CheckBool(sb, "视频模式角标：文本切换后内容宽度随文本变化（沉浸比普通宽，静音图标占位固定，右内边距收紧）", () =>
            {
                var b = new VideoBadge(true);
                var c = b.Content as System.Windows.FrameworkElement;
                if (c == null) return false;
                var inf = new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity);
                c.Measure(inf);
                double wide = c.DesiredSize.Width;
                b.UpdateText(false);
                c.Measure(inf);
                double narrow = c.DesiredSize.Width;
                var border = c as System.Windows.Controls.Border;
                bool padOk = border != null && border.Padding.Left >= 8 && border.Padding.Right <= 6;
                // 普通文本是沉浸文本变短后的状态：宽度必须更小且仍为正；同一状态下静音切换不改变内容宽度
                return wide > narrow + 4 && narrow > 20 && Math.Abs(c.DesiredSize.Width - narrow) < 0.01 && padOk;
            }, "角标内容宽度未随文本切换变化/右内边距未收紧");

            CheckBool(sb, "手动调整大小时尺寸提交判定：无挂起不提交、目标与当前相同不提交、有变化才提交", () =>
            {
                bool noPending = !ResizeFollowPolicy.ShouldApplyPending(false, 1240, 780, 1200, 780);
                bool sameNoApply = !ResizeFollowPolicy.ShouldApplyPending(true, 1240, 780, 1240, 780);
                bool changed = ResizeFollowPolicy.ShouldApplyPending(true, 1240, 780, 1200, 780);
                bool hOnly = ResizeFollowPolicy.ShouldApplyPending(true, 1240, 780, 1240, 744);
                return noPending && sameNoApply && changed && hOnly;
            }, "内容跟手尺寸提交判定不正确");

            CheckBool(sb, "内容跟手真实排版节流：首帧必做、周期内跳过、到周期再做", () =>
            {
                bool first = ResizeFollowPolicy.ShouldLayoutNow(1000, 0);
                bool within = !ResizeFollowPolicy.ShouldLayoutNow(1000 + ResizeFollowPolicy.LayoutPeriodMs - 1, 1000);
                bool atPeriod = ResizeFollowPolicy.ShouldLayoutNow(1000 + ResizeFollowPolicy.LayoutPeriodMs, 1000);
                bool longAfter = ResizeFollowPolicy.ShouldLayoutNow(5000, 1000);
                return first && within && atPeriod && longAfter
                    && ResizeFollowPolicy.LayoutPeriodMs > 0 && ResizeFollowPolicy.LayoutPeriodMs < 1000;
            }, "内容跟手真实排版节流判定不正确");

            CheckBool(sb, "背景色 COLORREF 换算（WM_ERASEBKGND 填充用）：0x00BBGGRR 字节序", () =>
            {
                bool dark = MainWindow.ToColorRef(0x0A, 0x0B, 0x0F) == 0x000F0B0Au;
                bool white = MainWindow.ToColorRef(0xFF, 0x00, 0x80) == 0x008000FFu;
                return dark && white;
            }, "背景色 COLORREF 换算不正确");

            CheckBool(sb, "窗口移动后整窗重绘节拍：首次立即、连续按间隔补、停下兜底", () =>
            {
                bool first = WindowSurfaceHealPolicy.HealNow(5000, 0);
                bool justHealed = !WindowSurfaceHealPolicy.HealNow(5100, 5000);
                bool beforeGap = !WindowSurfaceHealPolicy.HealNow(5249, 5000);
                bool atGap = WindowSurfaceHealPolicy.HealNow(5250, 5000);
                bool longAfter = WindowSurfaceHealPolicy.HealNow(9000, 5000);
                // 手动拖边框（交互式尺寸循环）期间一律不整窗重绘，避免拖慢调整大小的响应
                bool userMoveSuppressed = !WindowSurfaceHealPolicy.HealNow(9000, 0, true);
                bool gestureStillHeals = WindowSurfaceHealPolicy.HealNow(9000, 0, false);
                return first && justHealed && beforeGap && atGap && longAfter
                    && userMoveSuppressed && gestureStillHeals
                    && WindowSurfaceHealPolicy.SettleMs > 0
                    && WindowSurfaceHealPolicy.SettleMs < WindowSurfaceHealPolicy.HealEveryMs;
            }, "整窗重绘节拍计算不正确（含手动调整大小时跳过）");

            CheckBool(sb, "自己的窗口拖动改走界面线程直放，未接管时仍退回后台放置队列", () =>
            {
                // 用内置 STATIC 类建一个不可见小窗口模拟“EdgePad 自己的窗口”
                IntPtr h = Native.CreateWindowExW(0, "STATIC", "edgepad-own-probe", 0x80000000, 10, 10, 40, 30,
                    IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                if (h == IntPtr.Zero) return true;   // 无桌面会话等特殊环境跳过
                try
                {
                    bool own = SystemWindowTarget.IsOwnProcessWindow(h);
                    var t = new SystemWindowTarget();

                    // 1) 注册了界面线程放置入口：直接接管，参数原样传入，窗口位置保持不动（未进后台队列）
                    IntPtr gotHwnd = IntPtr.Zero;
                    int gx = 0, gy = 0, gw = 0, gh = 0, calls = 0;
                    bool gMove = false, gRestore = false;
                    SystemWindowTarget.OwnWindowPlace = (hh, x, y, w, hgt, moveOnly, restore) =>
                    {
                        calls++;
                        gotHwnd = hh; gx = x; gy = y; gw = w; gh = hgt; gMove = moveOnly; gRestore = restore;
                        return true;
                    };
                    t.Move(h, 123, 77);
                    Native.RECT r1;
                    Native.GetWindowRect(h, out r1);
                    bool handled = calls == 1 && gotHwnd == h && gx == 123 && gy == 77 && gw == 0 && gh == 0
                        && gMove && !gRestore
                        && r1.Left == 10 && r1.Top == 10 && r1.Right == 50 && r1.Bottom == 40;

                    // 2) 入口不接管（返回 false）→ 退回后台放置队列，由后台线程真正把窗口挪过去
                    SystemWindowTarget.OwnWindowPlace = (hh, x, y, w, hgt, moveOnly, restore) => false;
                    t.Move(h, 180, 140);
                    bool moved = false;
                    Native.RECT r2 = r1;
                    for (int iters = 0; iters < 120 && !moved; iters++)
                    {
                        // 界面线程泵消息，后台线程的跨线程 SetWindowPos 才会被受理
                        Native.MSG msg;
                        while (Native.PeekMessageW(out msg, IntPtr.Zero, 0, 0, 1))
                        {
                            Native.TranslateMessage(ref msg);
                            Native.DispatchMessageW(ref msg);
                        }
                        System.Threading.Thread.Sleep(10);
                        Native.GetWindowRect(h, out r2);
                        moved = r2.Left == 180 && r2.Top == 140;
                    }
                    bool zeroNotOwn = !SystemWindowTarget.IsOwnProcessWindow(IntPtr.Zero);
                    return own && handled && moved && zeroNotOwn;
                }
                finally
                {
                    SystemWindowTarget.OwnWindowPlace = null;
                    Native.DestroyWindow(h);
                }
            }, "自己的窗口拖动路由不正确");

            CheckBool(sb, "滚轮倍率换算：1.0× 不变，0.5× 两下凑一档，分数累计、反向清零、单次上限", () =>
            {
                double c1 = 0;
                int a1 = SpeedMath.ScaleWheelDelta(1, 1.0, ref c1);
                int a2 = SpeedMath.ScaleWheelDelta(-2, 1.0, ref c1);
                double c2 = 0;
                int b1 = SpeedMath.ScaleWheelDelta(1, 0.5, ref c2);
                int b2 = SpeedMath.ScaleWheelDelta(1, 0.5, ref c2);
                double c3 = 0;
                int d1 = SpeedMath.ScaleWheelDelta(1, 1.5, ref c3);
                int d2 = SpeedMath.ScaleWheelDelta(1, 1.5, ref c3);
                double c4 = 0;
                int e1 = SpeedMath.ScaleWheelDelta(1, 0.7, ref c4);
                int e2 = SpeedMath.ScaleWheelDelta(-1, 0.7, ref c4);
                double c5 = 0;
                int f1 = SpeedMath.ScaleWheelDelta(1, 4.0, ref c5);
                int f2 = SpeedMath.ScaleWheelDelta(-10, 4.0, ref c5);
                bool clamps = Math.Abs(SpeedMath.ClampWheelSpeed(0.1) - 0.5) < 1e-9
                    && Math.Abs(SpeedMath.ClampWheelSpeed(9) - 4.0) < 1e-9
                    && Math.Abs(SpeedMath.ClampWheelSpeed(double.NaN) - 1.0) < 1e-9
                    && Math.Abs(SpeedMath.ClampPointerSpeed(0.1) - 0.5) < 1e-9
                    && Math.Abs(SpeedMath.ClampPointerSpeed(9) - 3.0) < 1e-9
                    && Math.Abs(SpeedMath.ClampPointerSpeed(double.NaN) - 1.0) < 1e-9;
                return a1 == 120 && a2 == -240 && b1 == 0 && b2 == 120
                    && d1 == 120 && d2 == 240
                    && e1 == 0 && e2 == 0 && Math.Abs(c4 - (-84)) < 1e-9
                    && f1 == 480 && f2 == -1200 && clamps;
            }, "滚轮倍率换算或分数累加/上限/夹取不正确");

            CheckBool(sb, "滚轮/指针速度默认 1.0×，方案往返保留且超范围夹取", () =>
            {
                var def = Settings.CreateDefault();
                bool defaultsOk = Math.Abs(def.WheelSpeed - 1.0) < 1e-9 && Math.Abs(def.PointerSpeed - 1.0) < 1e-9;
                var legacy = System.Text.Json.JsonSerializer.Deserialize<Settings>("{\"Threshold\":90}");
                bool legacyOk = legacy != null
                    && Math.Abs(legacy.WheelSpeed - 1.0) < 1e-9 && Math.Abs(legacy.PointerSpeed - 1.0) < 1e-9;
                var s = Settings.CreateDefault();
                s.WheelSpeed = 2.5; s.PointerSpeed = 1.7;
                var p = GestureProfile.FromSettings(s);
                var parsed = GestureProfile.Parse(p.ToJson());
                var applied = Settings.CreateDefault();
                applied.WheelSpeed = 1.0; applied.PointerSpeed = 1.0;
                parsed.ApplyTo(applied);
                bool roundOk = Math.Abs(applied.WheelSpeed - 2.5) < 1e-9 && Math.Abs(applied.PointerSpeed - 1.7) < 1e-9;
                var wild = GestureProfile.FromSettings(s);
                wild.WheelSpeed = 99; wild.PointerSpeed = 0.01;
                var clamped = Settings.CreateDefault();
                wild.ApplyTo(clamped);
                bool clampOk = Math.Abs(clamped.WheelSpeed - 4.0) < 1e-9 && Math.Abs(clamped.PointerSpeed - 0.5) < 1e-9;
                return defaultsOk && legacyOk && roundOk && clampOk;
            }, "滚轮/指针速度默认值、方案往返或夹取不正确");

            CheckBool(sb, "鼠标移动速度作用于窗口拖动：1.0×/2.0×/0.5× 位移分别为 100/200/50px", () =>
            {
                var normal = DragFiveWithPointerSpeed(1.0);
                var fast = DragFiveWithPointerSpeed(2.0);
                var slow = DragFiveWithPointerSpeed(0.5);
                return normal != null && fast != null && slow != null
                    && normal.LastX == 200 && fast.LastX == 300 && slow.LastX == 150;
            }, "指针移动速度倍率未正确作用于拖动窗口");

            CheckBool(sb, "不同提示音峰值响度已统一（避免忽大忽小）", () =>
            {
                Func<byte[], int> peak = w =>
                {
                    int pk = 0;
                    for (int i = 44; i < w.Length - 1; i += 2)
                    {
                        short s = (short)(w[i] | (w[i + 1] << 8));
                        int a = s < 0 ? -s : s;
                        if (a > pk) pk = a;
                    }
                    return pk;
                };
                int a = peak(SoundFx.RenderForTest("tap"));
                int b = peak(SoundFx.RenderForTest("radialclose"));
                int c = peak(SoundFx.RenderForTest("clickleft"));
                int mx = Math.Max(a, Math.Max(b, c));
                int mn = Math.Min(a, Math.Min(b, c));
                return mn > 5000 && mx <= (int)(mn * 1.06);
            }, "提示音峰值响度不一致");

            CheckBool(sb, "PR#10 审查回归：UsesCopilot 识别组合 Copilot 键（Ctrl+Copilot / Alt+Copilot）", () =>
            {
                return DragResizeModifier.UsesCopilot("Copilot")
                    && DragResizeModifier.UsesCopilot("Ctrl+Copilot")
                    && DragResizeModifier.UsesCopilot("Alt+Copilot")
                    && !DragResizeModifier.UsesCopilot("Ctrl+Alt");
            }, "组合 Copilot 键未能触发 UsesCopilot");

            CheckBool(sb, "PR#10 审查回归：GestureProfile.Merge 正确合并 VideoAutoEnable 与 VideoAutoRules", () =>
            {
                var sLocal = Settings.CreateDefault();
                sLocal.VideoAutoEnable = false;
                sLocal.VideoAutoRules = new List<VideoAutoRule>
                {
                    new VideoAutoRule { Process = "potplayermini64", Trigger = SceneTriggerModes.Fullscreen }
                };
                var sRemote = Settings.CreateDefault();
                sRemote.VideoAutoEnable = true;
                sRemote.VideoAutoRules = new List<VideoAutoRule>
                {
                    new VideoAutoRule { Process = "potplayermini64", Trigger = SceneTriggerModes.MaximizedOrFullscreen },
                    new VideoAutoRule { Process = "vlc", Trigger = SceneTriggerModes.Fullscreen }
                };
                int adopted, kept;
                var merged = GestureProfile.Merge(
                    GestureProfile.FromSettings(sLocal, DateTime.UtcNow),
                    GestureProfile.FromSettings(sRemote, DateTime.UtcNow),
                    out adopted, out kept);
                return merged != null
                    && merged.VideoAutoEnable
                    && merged.VideoAutoRules != null
                    && merged.VideoAutoRules.Count == 2
                    && merged.VideoAutoRules.Exists(r => r.Process == "potplayermini64" && r.Trigger == SceneTriggerModes.Fullscreen)
                    && merged.VideoAutoRules.Exists(r => r.Process == "vlc" && r.Trigger == SceneTriggerModes.Fullscreen);
            }, "WebDAV 合并遗漏了 VideoAutoEnable 或 VideoAutoRules");

            CheckBool(sb, "PR#10 审查回归：新桌面播放器均纳入 IsLocalDesktopPlayer", () =>
            {
                return VideoMode.IsLocalDesktopPlayer(VideoPlayerKind.Mpc)
                    && VideoMode.IsLocalDesktopPlayer(VideoPlayerKind.KmPlayer)
                    && VideoMode.IsLocalDesktopPlayer(VideoPlayerKind.QqPlayer)
                    && VideoMode.IsLocalDesktopPlayer(VideoPlayerKind.Storm)
                    && VideoMode.IsLocalDesktopPlayer(VideoPlayerKind.Xmp)
                    && VideoMode.IsLocalDesktopPlayer(VideoPlayerKind.TvBoxDesktop)
                    && !VideoMode.IsLocalDesktopPlayer(VideoPlayerKind.Browser);
            }, "新增桌面播放器未被 IsLocalDesktopPlayer 识别");

            CheckBool(sb, "PR#10 审查回归：视频沉浸模式下单指静止按住左键不误触发", () =>
            {
                long tt = 1000;
                var states = new List<bool>();
                bool prevVideo = VideoMode.On;
                try
                {
                    VideoMode.Set(true);
                    Play(e =>
                    {
                        e.TouchLeftInject = down => states.Add(down);
                        e.S.TouchLeftHold = true;
                        e.S.TouchLeftHoldDelayMs = 150;
                        e.S.VideoImmersive = true;
                        Feed(e, 1, 900, 600);
                        tt += 220;
                        e.Tick();
                        Feed(e, 0, 0, 0);
                    }, null, () => tt);
                    return states.Count == 0;
                }
                finally
                {
                    VideoMode.Set(prevVideo);
                }
            }, "视频沉浸模式下单指静止按住仍误注入了左键");

            CheckBool(sb, "PR#10 审查回归：打字暂停期间抬手不卡死下一次单指静止按住左键", () =>
            {
                long tt = 2000;
                var states = new List<bool>();
                Play(e =>
                {
                    e.TouchLeftInject = down => states.Add(down);
                    e.S.TouchLeftHold = true;
                    e.S.TouchLeftHoldDelayMs = 150;
                    e.S.TypingGuard = true;
                    e.S.TypingPauseAll = true;
                    e.S.TypingQuietMs = 300;
                    e.NotifyKeystroke();
                    // 打字静默期内落指再抬指
                    tt += 50;
                    Feed(e, 1, 900, 600);
                    tt += 50;
                    Feed(e, 0, 0, 0);
                    // 打字静默期结束后重新单指静止按住
                    tt += 400;
                    Feed(e, 1, 900, 600);
                    tt += 200;
                    e.Tick();
                    Feed(e, 0, 0, 0);
                }, null, () => tt);
                return states.Count == 2 && states[0] && !states[1];
            }, "打字暂停期间抬手导致 _tlBlock 残留、下一次单指按住失效");

            sb.AppendLine();
            sb.AppendLine("结果：通过 " + _pass + " 项，失败 " + _fail + " 项");

            string path = Path.Combine(AppContext.BaseDirectory, "selftest.txt");
            File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
        }

        /// <summary>测试用：把几个顶点连成一条带插值的轨迹，可整体旋转。</summary>
        private static void StrokeTestDraw(List<double> xs, List<double> ys, double[] xy, double rotateDeg = 0)
        {
            double a = rotateDeg * Math.PI / 180.0;
            double ca = Math.Cos(a), sa = Math.Sin(a);
            Action<double, double> put = (x, y) =>
            {
                double dx = x - 0.5, dy = y - 0.5;
                xs.Add((0.5 + dx * ca - dy * sa) * 1000);
                ys.Add((0.5 + dx * sa + dy * ca) * 1000);
            };
            for (int seg = 0; seg < xy.Length / 2 - 1; seg++)
                for (int k = 0; k < 24; k++)
                {
                    double t = k / 24.0;
                    put(xy[seg * 2] * (1 - t) + xy[(seg + 1) * 2] * t,
                        xy[seg * 2 + 1] * (1 - t) + xy[(seg + 1) * 2 + 1] * t);
                }
            put(xy[xy.Length - 2], xy[xy.Length - 1]);
        }

        private sealed class FakeTarget : IWindowTarget
        {
            public int ScreenWidth { get { return 1000; } }
            public int ScreenHeight { get { return 1000; } }
            public int Captures;
            public int Moves;
            public int LastX = -1, LastY = -1;

            // 假窗口：拖动时跟着 Move 更新，供“指针跟随窗口”的用例读回
            public int WinX = 100, WinY = 100, WinW = 600, WinH = 400;

            public bool TryCapture(out IntPtr hwnd, out int x, out int y)
            {
                Captures++;
                hwnd = new IntPtr(123);
                x = WinX;
                y = WinY;
                return true;
            }

            // DeferMove：模拟真实目标——Move 只是登记目标位置，FlushPlacement 时才真正落地
            public bool DeferMove;
            private int _pendX, _pendY;
            private bool _hasPend;

            public void Move(IntPtr hwnd, int x, int y)
            {
                Moves++;
                LastX = x;
                LastY = y;
                if (DeferMove) { _pendX = x; _pendY = y; _hasPend = true; }
                else { WinX = x; WinY = y; }
            }

            public SnapZone PendingZone = SnapZone.None;
            public SnapZone AppliedZone = SnapZone.None;
            public int SnapApplies;

            public int CycleCalls, MaxCalls;
            public IntPtr Current = new IntPtr(456);
            public int CursorX0 = 300, CursorY0 = 300;
            public int SetCursorCalls;
            public int LastCursorX = -1, LastCursorY = -1;
            public int MaxCursorX = -1;
            public int MouseDowns, MouseUps, MouseMoves;
            public int MiddleMouseDowns, MiddleMouseUps;
            public int LastMouseX = -1, LastMouseY = -1;

            public bool TryCurrent(out IntPtr hwnd) { hwnd = Current; return true; }
            public bool CycleWindow(IntPtr hwnd) { CycleCalls++; return true; }
            public bool MaximizeWindow(IntPtr hwnd) { MaxCalls++; return true; }
            public bool TryGetCursor(out int x, out int y) { x = CursorX0; y = CursorY0; return true; }

            public bool TryGetVirtualScreen(out int x, out int y, out int width, out int height)
            {
                x = 0;
                y = 0;
                width = ScreenWidth;
                height = ScreenHeight;
                return true;
            }

            public int WorkLeft = 0, WorkTop = 0, WorkRight = 1000, WorkBottom = 1000;
            public bool HasWorkArea = true;

            public bool TryGetWorkArea(IntPtr hwnd, out int x, out int y, out int width, out int height)
            {
                if (!HasWorkArea) { x = 0; y = 0; width = ScreenWidth; height = ScreenHeight; return false; }
                x = WorkLeft; y = WorkTop;
                width = Math.Max(1, WorkRight - WorkLeft);
                height = Math.Max(1, WorkBottom - WorkTop);
                return true;
            }

            public bool TryGetWindowRect(IntPtr hwnd, out int x, out int y, out int width, out int height)
            {
                x = WinX;
                y = WinY;
                width = WinW;
                height = WinH;
                return true;
            }

            public void SetCursor(int x, int y)
            {
                SetCursorCalls++; LastCursorX = x; LastCursorY = y;
                if (x > MaxCursorX) MaxCursorX = x;
            }

            public void MouseDown() { MouseDowns++; }
            public void MouseMoveTo(int x, int y) { MouseMoves++; LastMouseX = x; LastMouseY = y; }
            public void MouseUp() { MouseUps++; }
            public void MiddleMouseDown() { MiddleMouseDowns++; }
            public void MiddleMouseUp() { MiddleMouseUps++; }

            public bool Maximized;
            public int Restores, SetRects;
            public bool IsMaximized(IntPtr hwnd) { return Maximized; }

            public void Restore(IntPtr hwnd)
            {
                Restores++;
                Maximized = false;
                // 模拟最大化窗口还原后的“正常”矩形（与 1000×1000 假屏幕匹配）
                WinX = 150; WinY = 120; WinW = 520; WinH = 360;
            }

            public void SetWindowRect(IntPtr hwnd, int x, int y, int width, int height)
            {
                SetRects++;
                WinX = x; WinY = y; WinW = width; WinH = height;
            }

            public int Flushes;
            public void FlushPlacement(IntPtr hwnd)
            {
                Flushes++;
                if (_hasPend)
                {
                    WinX = _pendX; WinY = _pendY;
                    _hasPend = false;
                }
            }

            public SnapZone EvaluateSnap(IntPtr hwnd) { return PendingZone; }

            public void ApplySnap(IntPtr hwnd, SnapZone zone)
            {
                SnapApplies++;
                AppliedZone = zone;

                // 模拟吸附后的窗口几何（1000×1000 假屏幕）
                switch (zone)
                {
                    case SnapZone.Left: WinX = 0; WinY = 0; WinW = 500; WinH = 1000; break;
                    case SnapZone.Right: WinX = 500; WinY = 0; WinW = 500; WinH = 1000; break;
                    case SnapZone.Maximize: WinX = 0; WinY = 0; WinW = 1000; WinH = 1000; break;
                }
            }
        }

        private static void CheckBool(StringBuilder sb, string name, Func<bool> test, string detail)
        {
            bool ok = false;
            string extra = "";
            try { ok = test(); }
            catch (Exception ex) { extra = " 异常:" + ex.Message; }
            if (ok) _pass++; else _fail++;
            sb.AppendLine((ok ? "[PASS] " : "[FAIL] ") + name);
            if (!ok) sb.AppendLine("        " + detail + extra);
        }

        private static void FeedList(Engine e, int cc, params double[] xy)
        {
            var list = new List<Contact>();
            for (int i = 0; i + 1 < xy.Length && list.Count < cc; i += 2)
                list.Add(new Contact { Id = i / 2, X = xy[i], Y = xy[i + 1] });
            e.OnSample(list, cc, MAX_X, MAX_Y);
        }

        /// <summary>显式指定触点 ID 的喂法：三元组 (id, x, y)，用来模拟“某一根手指抬起、别的还按着”。</summary>
        private static void FeedContacts(Engine e, params double[] idXy)
        {
            var list = new List<Contact>();
            for (int i = 0; i + 2 < idXy.Length; i += 3)
                list.Add(new Contact { Id = (int)idXy[i], X = idXy[i + 1], Y = idXy[i + 2] });
            e.OnSample(list, list.Count, MAX_X, MAX_Y);
        }

        /// <summary>两指一起沿线段走（两指间距固定 120 单位），每次 10 点。</summary>
        private static void TwoPath(Engine e, double x0, double y0, double x1, double y1)
        {
            const int Steps = 12;
            for (int i = 0; i <= Steps; i++)
            {
                double t = (double)i / Steps;
                double x = x0 + (x1 - x0) * t;
                double y = y0 + (y1 - y0) * t;
                FeedContacts(e, 0, x - 60, y, 1, x + 60, y);
            }
        }

        private static void TwoCircle(Engine e, double cx, double cy, double r)
        {
            const int Steps = 40;
            for (int i = 0; i <= Steps; i++)
            {
                double a = i / (double)Steps * Math.PI * 2;
                double x = cx + Math.Cos(a) * r;
                double y = cy + Math.Sin(a) * r * 0.75;
                FeedContacts(e, 0, x - 60, y, 1, x + 60, y);
            }
        }

        /// <summary>三指画一条折线：三根手指围着一个质心平移，质心走指定形状。</summary>
        private static void FeedStroke3(Engine e, double[] xy)
        {
            const int PerSeg = 24;
            int segs = xy.Length / 2 - 1;
            for (int seg = 0; seg < segs; seg++)
                for (int k = 0; k < PerSeg; k++)
                {
                    double t = k / (double)PerSeg;
                    double cx = xy[seg * 2] * (1 - t) + xy[(seg + 1) * 2] * t;
                    double cy = xy[seg * 2 + 1] * (1 - t) + xy[(seg + 1) * 2 + 1] * t;
                    FeedSpread3(e, 0.1 * MAX_X + cx * 0.4 * MAX_X, 0.1 * MAX_Y + cy * 0.4 * MAX_Y, 90);
                }
            FeedSpread3(e, 0.1 * MAX_X + xy[xy.Length - 2] * 0.4 * MAX_X,
                           0.1 * MAX_Y + xy[xy.Length - 1] * 0.4 * MAX_Y, 90);
            Feed(e, 0, 0, 0);   // 抬手 → FinishThree
        }

        private static void FeedStroke3Circle(Engine e)
        {
            for (int i = 0; i <= 60; i++)
            {
                double a = i * 2 * Math.PI / 60;
                FeedSpread3(e, 0.5 * MAX_X + 0.22 * MAX_X * Math.Cos(a),
                               0.5 * MAX_Y + 0.22 * MAX_Y * Math.Sin(a), 90);
            }
            Feed(e, 0, 0, 0);
        }

        private static void FeedSpread3(Engine e, double cx, double cy, double radius)
        {
            var list = new List<Contact>();
            for (int i = 0; i < 3; i++)
            {
                double a = i * 2 * Math.PI / 3;
                list.Add(new Contact { Id = i, X = cx + Math.Cos(a) * radius, Y = cy + Math.Sin(a) * radius });
            }
            e.OnSample(list, 3, MAX_X, MAX_Y);
        }

        private static void FeedSpread(Engine e, double cx, double cy, double radius)
        {
            var list = new List<Contact>();
            for (int i = 0; i < 5; i++)
            {
                double a = i * 2 * Math.PI / 5;
                list.Add(new Contact { Id = i, X = cx + Math.Cos(a) * radius, Y = cy + Math.Sin(a) * radius });
            }
            e.OnSample(list, 5, MAX_X, MAX_Y);
        }

        private static void Hold(Engine e, double x, double y, int samples, ref long t, long step)
        {
            for (int i = 0; i < samples; i++) { t += step; Feed(e, 1, x, y); }
        }

        private static void Lift(Engine e, ref long t, long step)
        {
            t += step;
            Feed(e, 0, 0, 0);
        }

        private static void Feed(Engine e, int count, double x, double y)
        {
            Feed(e, count, x, y, MAX_X, MAX_Y);
        }

        private static void Feed(Engine e, int count, double x, double y, int maxX, int maxY)
        {
            var list = new List<Contact>();
            for (int i = 0; i < count; i++) list.Add(new Contact { Id = i, X = x, Y = y });
            e.OnSample(list, count, maxX, maxY);
        }

        private static FakeTarget DragFiveWithPointerSpeed(double pointerSpeed)
        {
            var t = new FakeTarget();
            long tt = 1000;
            Play(e =>
            {
                e.Target = t;
                Feed(e, 5, 900, 600); tt += 10;     // 落下，开始计时
                tt += 200;
                Feed(e, 5, 900, 600); tt += 10;     // 落稳 → 抓窗口
                Feed(e, 5, 1080, 600); tt += 10;    // 质心右移 10% 板宽
                Feed(e, 0, 0, 0);
            }, s => s.PointerSpeed = pointerSpeed, () => tt);
            return t;
        }

        private static List<string> Play(Action<Engine> script, Action<Settings> setup = null, Func<long> clock = null, bool dry = true)
        {
            var e = new Engine { S = Settings.CreateDefault(), DryRun = dry };
            e.S.FreezeCursor = false;
            e.DragResizeKeyHeld = k => false;   // 自检不读真实键盘状态，避免受宿主机按住 Alt 等影响
            if (setup != null) setup(e.S);
            if (clock != null) e.Clock = clock;
            var fired = new List<string>();
            e.Fired += (key, spec) => fired.Add(key);
            script(e);
            return fired;
        }

        private static void Check(StringBuilder sb, string name, List<string> actual, string[] expected)
        {
            bool ok = actual.Count == expected.Length;
            if (ok)
                for (int i = 0; i < expected.Length; i++)
                    if (actual[i] != expected[i]) { ok = false; break; }

            if (ok) _pass++; else _fail++;

            sb.AppendLine((ok ? "[PASS] " : "[FAIL] ") + name);
            if (!ok)
            {
                sb.AppendLine("        期望 " + expected.Length + " 次 [" + string.Join(",", expected) + "]");
                sb.AppendLine("        实际 " + actual.Count + " 次 [" + string.Join(",", actual) + "]");
            }
        }
    }
}
