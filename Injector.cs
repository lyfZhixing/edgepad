using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace EdgePad
{
    /// <summary>
    /// 输入注入队列。实测 SendInput 发一档滚轮会阻塞 0.8ms（中位）、P99 9ms、最坏 15ms，
    /// 同步调用会把处理触控板报文的线程堵住，导致报文成串到达、手势被误判成抬手。
    /// 所有注入统一交给后台线程，UI 线程只入队（约 1µs）。
    /// </summary>
    public static class Injector
    {
        private sealed class Item
        {
            public Native.INPUT[] Batch;
            public Action Done;
            public int DelayMs;
            public string Key;     // 可合并项的键（如连续鼠标移动）：队列里同键的旧项直接被最新一帧替换
        }

        private static readonly object Gate = new object();
        private static readonly Queue<Item> Queue = new Queue<Item>(128);
        private static Thread _worker;
        private static bool _run;
        private static volatile bool _inFlight;   // 已出队、SendInput 还没返回
        private static Item _tail;                // 队列里最后一项（仍在排队，未出队）

        public static long Posted, Sent, Dropped;
        public static double LastMs;

        public static int Pending { get { lock (Gate) return Queue.Count; } }

        public static void Post(Native.INPUT[] batch, Action done = null, int delayMs = 0, bool critical = false, string coalesceKey = null)
        {
            if (batch == null || batch.Length == 0) return;
            lock (Gate)
            {
                EnsureWorker();
                // 连续同类事件（鼠标拖拽的逐帧绝对移动）只保留最新一帧：目标程序忙、SendInput 变慢时
                // 旧位置没有发送价值，堆在队列里只会让指针越拖越滞后。
                if (coalesceKey != null && _tail != null && _tail.Key == coalesceKey)
                {
                    _tail.Batch = batch;
                    _tail.Done = done;
                    _tail.DelayMs = delayMs;
                    Posted++;
                    Monitor.Pulse(Gate);
                    return;
                }
                // critical 批次（如模拟按住左键的按下/抬起）即使队列接近上限也不能丢：
                // 丢了「抬起」会把左键永久卡在按下状态。
                if (Queue.Count >= 128 && !critical) { Dropped++; }
                else
                {
                    var item = new Item { Batch = batch, Done = done, DelayMs = delayMs, Key = coalesceKey };
                    Queue.Enqueue(item);
                    _tail = item;
                }
                Posted++;
                Monitor.Pulse(Gate);
            }
        }

        private static void EnsureWorker()
        {
            if (_worker != null) return;
            _run = true;
            _worker = new Thread(Loop)
            {
                IsBackground = true,
                Name = "EdgePad.Injector",
                Priority = ThreadPriority.AboveNormal
            };
            _worker.Start();
        }

        private static void Loop()
        {
            var sw = new Stopwatch();
            while (true)
            {
                Item item;
                lock (Gate)
                {
                    while (_run && Queue.Count == 0) Monitor.Wait(Gate, 250);
                    if (!_run) return;
                    item = Queue.Dequeue();
                    if (ReferenceEquals(item, _tail)) _tail = null;
                }

                sw.Restart();
                _inFlight = true;
                try
                {
                    // 双击等需要间隔的序列：在注入线程上等待，不阻塞触控板/UI 线程，也保证批次顺序不乱
                    if (item.DelayMs > 0) Thread.Sleep(item.DelayMs);
                    Native.SendInput((uint)item.Batch.Length, item.Batch,
                                     System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.INPUT)));
                }
                catch { }
                LastMs = sw.Elapsed.TotalMilliseconds;
                Sent++;
                _inFlight = false;

                if (item.Done != null) { try { item.Done(); } catch { } }
            }
        }

        /// <summary>等队列清空且最后一批真的发出去（自检、退出前用）。</summary>
        public static bool Flush(int timeoutMs)
        {
            int waited = 0;
            while ((Pending > 0 || _inFlight) && waited < timeoutMs) { Thread.Sleep(2); waited += 2; }
            return Pending == 0 && !_inFlight;
        }

        public static void Shutdown()
        {
            lock (Gate) { _run = false; Monitor.PulseAll(Gate); }
        }
    }
}
