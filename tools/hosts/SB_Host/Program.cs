using System;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SteelBeamExt;

namespace SBHost
{
    /// <summary>
    /// 脱离 AutoCAD 的调试宿主：把设置页 / 梁宽窗口渲染成 PNG，肉眼核对布局。
    /// 用法：SBHost.exe [settings|width] [输出png]
    /// </summary>
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
            {
                string name = new AssemblyName(e.Name).Name;
                string p = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, name + ".dll");
                return File.Exists(p) ? Assembly.LoadFrom(p) : null;
            };

            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.DispatcherUnhandledException += (s, e) =>
            {
                Console.WriteLine("[Dispatcher.Unhandled] " + e.Exception);
                e.Handled = true;
            };

            string mode = args.Length > 0 ? args[0] : "settings";
            string outPath = args.Length > 1 ? args[1] : Path.Combine(Environment.CurrentDirectory, "shot_" + mode + ".png");

            try
            {
                Window win;
                if (mode == "width")
                {
                    var s = new ExtensionSettings();
                    win = new BeamWidthWindow(s, s.Types[0].Name) { Topmost = false };
                }
                else
                {
                    var view = new SettingsView(null);   // 尺寸交给窗口，视图自身拉伸
                    win = new Window
                    {
                        Title = "钢梁绘制 - 设置",
                        Content = view,
                        Width = 300,          // 模拟 Duotab 扩展管理右侧窄栏
                        Height = 560,
                        WindowStartupLocation = WindowStartupLocation.CenterScreen,
                        Topmost = false,
                        Background = Brushes.White
                    };
                }

                win.Show();
                win.UpdateLayout();
                DoEvents();
                win.UpdateLayout();
                DoEvents();

                FrameworkElement target;
                if (mode == "width")
                {
                    // SizeToContent 窗口改为独立排版渲染：先按自然宽度测量，
                    // 再按该宽度测出换行后的真实高度，避免文字换行把底部挤出画布
                    var content = (FrameworkElement)win.Content;
                    win.Content = null;
                    win.Close();
                    content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    double w0 = content.DesiredSize.Width;
                    var wrap = new Border { Child = content };
                    wrap.Measure(new Size(w0, double.PositiveInfinity));
                    var sz = wrap.DesiredSize;
                    wrap.Arrange(new Rect(0, 0, sz.Width, sz.Height));
                    wrap.UpdateLayout();
                    target = wrap;
                }
                else
                {
                    target = (FrameworkElement)win.Content;
                }

                int w = (int)Math.Ceiling(target.ActualWidth);
                int h = (int)Math.Ceiling(target.ActualHeight);
                if (w <= 0 || h <= 0) { w = (int)win.Width; h = (int)win.Height; }

                var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(target);
                BitmapSource outBmp = rtb;
                if (mode == "width") outBmp = Trim(rtb, 10);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(outBmp));
                using (var fs = File.Create(outPath)) enc.Save(fs);
                Console.WriteLine("OK " + outPath + "  " + outBmp.PixelWidth + "x" + outBmp.PixelHeight);

                win.Close();
            }
            catch (Exception ex)
            {
                Console.WriteLine("[FATAL] " + ex);
            }

            app.Shutdown();
        }

        private static void DoEvents()
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,
                new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }

        /// <summary>裁掉四周与角落同色的空白（留 pad 边距）。</summary>
        private static BitmapSource Trim(BitmapSource src, int pad)
        {
            int stride = src.PixelWidth * 4;
            var px = new byte[stride * src.PixelHeight];
            src.CopyPixels(px, stride, 0);

            byte[] bg = new byte[4];
            int bgOfs = 2 * stride + 2 * 4;
            Array.Copy(px, bgOfs, bg, 0, 4);

            int minX = src.PixelWidth, minY = src.PixelHeight, maxX = -1, maxY = -1;
            for (int y = 0; y < src.PixelHeight; y++)
                for (int x = 0; x < src.PixelWidth; x++)
                {
                    int o = y * stride + x * 4;
                    bool diff =
                        Math.Abs(px[o] - bg[0]) > 3 || Math.Abs(px[o + 1] - bg[1]) > 3 ||
                        Math.Abs(px[o + 2] - bg[2]) > 3 || Math.Abs(px[o + 3] - bg[3]) > 3;
                    if (!diff) continue;
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            if (maxX < 0) return src;

            minX = Math.Max(0, minX - pad);
            minY = Math.Max(0, minY - pad);
            maxX = Math.Min(src.PixelWidth - 1, maxX + pad);
            maxY = Math.Min(src.PixelHeight - 1, maxY + pad);
            return new CroppedBitmap(src, new Int32Rect(minX, minY, maxX - minX + 1, maxY - minY + 1));
        }
    }
}
