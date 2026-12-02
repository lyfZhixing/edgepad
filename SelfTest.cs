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

            // CD 三指拖动：绑定模拟左键拖拽（按下 → 移动 → 抬起）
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
                }, null, () => t3m);
                return threeMouseTarget.MouseDowns == 1 && threeMouseTarget.MouseUps == 1
                    && threeMouseTarget.MouseMoves == 1 && threeMouseTarget.LastMouseX == 400 && threeMouseTarget.LastMouseY == 400;
            }, "down=" + threeMouseTarget.MouseDowns + " up=" + threeMouseTarget.MouseUps
               + " moves=" + threeMouseTarget.MouseMoves + " pos=(" + threeMouseTarget.LastMouseX + "," + threeMouseTarget.LastMouseY + ")");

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

            CheckBool(sb, "预设里有「鼠标中键」并能被默认绑定引用", () =>
            {
                var p = Actions.Find("mouse.middle");
                if (p == null || p.Kind != "mouse" || p.Value != "middle") return false;
                var d = Settings.CreateDefault();
                return d.Get("R.tap2").Kind == "mouse" && d.Get("R.tap2").Value == "middle";
            }, "中键预设或默认绑定缺失");

            // ===== 声音反馈 =====

            CheckBool(sb, "九种音效都是合法 WAV（RIFF/WAVE + 16bit 单声道 + 22.05kHz）", () =>
            {
                string[] kinds = { "tap", "tick", "done", "deny", "on", "off", "clickleft", "clickdouble", "clickright" };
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
            public int X0 = 100, Y0 = 100;

            public bool TryCapture(out IntPtr hwnd, out int x, out int y)
            {
                Captures++;
                hwnd = new IntPtr(123);
                x = X0;
                y = Y0;
                return true;
            }

            public void Move(IntPtr hwnd, int x, int y)
            {
                Moves++;
                LastX = x;
                LastY = y;
            }

            public SnapZone PendingZone = SnapZone.None;
            public SnapZone AppliedZone = SnapZone.None;
            public int SnapApplies;

            public int CycleCalls, MaxCalls;
            public IntPtr Current = new IntPtr(456);
            public int CursorX0 = 300, CursorY0 = 300;
            public int MouseDowns, MouseUps, MouseMoves;
            public int LastMouseX = -1, LastMouseY = -1;

            public bool TryCurrent(out IntPtr hwnd) { hwnd = Current; return true; }
            public bool CycleWindow(IntPtr hwnd) { CycleCalls++; return true; }
            public bool MaximizeWindow(IntPtr hwnd) { MaxCalls++; return true; }
            public bool TryGetCursor(out int x, out int y) { x = CursorX0; y = CursorY0; return true; }
            public void MouseDown() { MouseDowns++; }
            public void MouseMoveTo(int x, int y) { MouseMoves++; LastMouseX = x; LastMouseY = y; }
            public void MouseUp() { MouseUps++; }

            public SnapZone EvaluateSnap(IntPtr hwnd) { return PendingZone; }

            public void ApplySnap(IntPtr hwnd, SnapZone zone)
            {
                SnapApplies++;
                AppliedZone = zone;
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

        private static List<string> Play(Action<Engine> script, Action<Settings> setup = null, Func<long> clock = null, bool dry = true)
        {
            var e = new Engine { S = Settings.CreateDefault(), DryRun = dry };
            e.S.FreezeCursor = false;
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
