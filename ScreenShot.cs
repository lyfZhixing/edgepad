using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace EdgePad
{
    /// <summary>
    /// 全屏截图（PrtSc）。
    /// <para>
    /// 为什么不直接注入 PrintScreen 键：Windows 11 默认打开「使用 Print Screen 按钮打开屏幕截图」，
    /// 单独按 PrtSc 会被系统截走，拉起截图工具的框选覆盖层（截图工具覆盖），剪贴板不会进图——
    /// 用户看到的就是「全屏截图（PrtSc）不生效」。带修饰键的 Alt+PrtSc / Ctrl+PrtSc 不命中这个劫持，
    /// 所以仍然走 <see cref="KeySender.SendChord"/> 注入。
    /// </para>
    /// <para>
    /// 这里对「单独 PrtSc」改为 EdgePad 自己用 GDI 抓整个虚拟桌面（所有显示器）写进剪贴板，
    /// 与系统 PrtSc 截图开关、前台程序都无关；抓图放在独立 STA 线程，不阻塞触控板报文线程，
    /// 写完后仍由 MainWindow 既有的剪贴板序号回执流程提示「截图已完成 · 宽×高」。
    /// </para>
    /// </summary>
    public static class ScreenShot
    {
        private const int VkSnapshot = 0x2C;
        private const int SM_XVIRTUALSCREEN = 76;
        private const int SM_YVIRTUALSCREEN = 77;
        private const int SM_CXVIRTUALSCREEN = 78;
        private const int SM_CYVIRTUALSCREEN = 79;

        /// <summary>是不是“单独一个 PrtSc”（不带任何修饰键，任何别名写法都认）。</summary>
        public static bool IsPlainPrintScreen(ActionSpec spec)
        {
            if (spec == null || spec.Kind != "keys" || string.IsNullOrEmpty(spec.Value)) return false;
            List<ushort> mods;
            ushort key;
            return KeyNames.TryParse(spec.Value, out mods, out key)
                && mods.Count == 0 && key == VkSnapshot;
        }

        /// <summary>把整个虚拟桌面（所有显示器）抓到 32 位位图；失败返回 null。</summary>
        public static Bitmap CaptureVirtualScreen()
        {
            int x = Native.GetSystemMetrics(SM_XVIRTUALSCREEN);
            int y = Native.GetSystemMetrics(SM_YVIRTUALSCREEN);
            int w = Native.GetSystemMetrics(SM_CXVIRTUALSCREEN);
            int h = Native.GetSystemMetrics(SM_CYVIRTUALSCREEN);
            if (w <= 0 || h <= 0)
            {
                Log.Write("全屏截图失败：虚拟桌面尺寸异常 " + w + "×" + h);
                return null;
            }

            Bitmap bmp;
            try { bmp = new Bitmap(w, h, PixelFormat.Format32bppRgb); }
            catch (Exception ex)
            {
                Log.Write("全屏截图失败：建位图异常（" + w + "×" + h + "）" + ex.GetType().Name + " " + ex.Message);
                return null;
            }

            try
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    // .NET 7+ 的 CopyFromScreen 会校验枚举是否已定义，不能把 SourceCopy|CaptureBlt 直接拼进去；
                    // 桌面由 DWM 合成，SourceCopy 已能抓到所有可见窗口
                    g.CopyFromScreen(x, y, 0, 0, new System.Drawing.Size(w, h), CopyPixelOperation.SourceCopy);
                }
                return bmp;
            }
            catch (Exception ex)
            {
                Log.Write("全屏截图失败：CopyFromScreen 异常（" + x + "," + y + " " + w + "×" + h + "）"
                          + ex.GetType().Name + " " + ex.Message
                          + (ex.InnerException != null ? " / " + ex.InnerException.Message : ""));
                bmp.Dispose();
                return null;
            }
        }

        /// <summary>后台抓全屏并写入剪贴板（图像）。调用方立即返回，不阻塞；上一次还没写完时忽略重复触发（避免连点建多个线程/大位图）。</summary>
        public static bool CaptureToClipboardAsync()
        {
            if (Interlocked.CompareExchange(ref _capturing, 1, 0) != 0) return false;
            try
            {
                var t = new Thread(CaptureWorker)
                {
                    IsBackground = true,
                    Name = "EdgePad.ScreenShot"
                };
                t.SetApartmentState(ApartmentState.STA);   // 剪贴板 OLE 调用要求 STA
                t.Start();
                return true;
            }
            catch
            {
                Interlocked.Exchange(ref _capturing, 0);
                return false;
            }
        }

        private static int _capturing;

        private static void CaptureWorker()
        {
            try
            {
                using (var bmp = CaptureVirtualScreen())
                {
                    if (bmp == null) return;   // 原因已由 CaptureVirtualScreen 写日志

                    IntPtr hbm = bmp.GetHbitmap();
                    BitmapSource src;
                    try
                    {
                        src = Imaging.CreateBitmapSourceFromHBitmap(hbm, IntPtr.Zero, Int32Rect.Empty,
                            BitmapSizeOptions.FromEmptyOptions());
                    }
                    finally { Native.DeleteObject(hbm); }
                    src.Freeze();

                    // 剪贴板可能正被其它程序占着：重试几次再放弃（失败时回执会报「没检测到截图」）
                    var sw = Stopwatch.StartNew();
                    for (int i = 0; i < 8; i++)
                    {
                        try
                        {
                            Clipboard.SetImage(src);
                            Log.Write("全屏截图完成 " + bmp.Width + "×" + bmp.Height + " 耗时=" + sw.ElapsedMilliseconds + "ms");
                            return;
                        }
                        catch (ExternalException) { Thread.Sleep(40); }
                    }
                    Log.Write("全屏截图失败：剪贴板一直被占用（" + bmp.Width + "×" + bmp.Height + "）");
                }
            }
            catch (Exception ex)
            {
                Log.Write("全屏截图失败：" + ex.Message);
            }
            finally
            {
                Interlocked.Exchange(ref _capturing, 0);
            }
        }
    }
}
