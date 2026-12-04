using System;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using LayerManagerExt;

namespace LMHost
{
    /// <summary>脱离 CAD 构造 LayerManagerExt 的窗口做布局验证：
    ///  无参数 = 主面板；settings = 独立设置窗口；picker = ACI 色盘。</summary>
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            AppDomain.CurrentDomain.AssemblyResolve += Resolve;
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
                Console.WriteLine("[AppDomain.Unhandled] " + e.ExceptionObject);

            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.DispatcherUnhandledException += (s, e) =>
            {
                Console.WriteLine("[Dispatcher.Unhandled] " + e.Exception);
                e.Handled = true;
            };

            try
            {
                Console.WriteLine("== 预加载 AutoCAD 托管程序集 ==");
                foreach (var n in new[] { "acdbmgd.dll", "accoremgd.dll", "acmgd.dll" })
                {
                    try
                    {
                        var a = Assembly.LoadFrom(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, n));
                        Console.WriteLine("  OK " + n + " -> " + a.GetName().Name);
                    }
                    catch (Exception ex2) { Console.WriteLine("  FAIL " + n + " : " + ex2.GetType().Name); }
                }

                var settings = ExtensionSettings.Load(ExtensionSettings.DefaultPath);
                Console.WriteLine("设置加载 OK, 图层数=" + settings.Layers.Count + ", 别名=" + settings.CommandAlias);

                Window win;
                string mode = args.Length > 0 ? args[0] : "panel";
                if (mode == "io") { RunIoTests(settings); return; }
                switch (mode)
                {
                    case "picker":
                        win = new LayerColorPicker(93);
                        break;
                    case "settings":
                        win = new LayerSettingsWindow(null, settings)
                        {
                            Title = "图层管理 - 设置",
                            Width = 780, Height = 600,
                            MinWidth = 640, MinHeight = 420
                        };
                        break;
                    default:
                        win = new LayerManagerWindow(settings)
                        {
                            Title = "TongMsk常用图层管理 by:GaoChen",
                            SizeToContent = SizeToContent.WidthAndHeight
                        };
                        break;
                }

                win.Topmost = true;   // 调试宿主：保证截图时窗口在最前
                Console.WriteLine("构造 OK, 标题=" + win.Title);

                win.Loaded += (s, e) => Console.WriteLine("[Loaded] 已装载");
                win.ContentRendered += (s, e) => Console.WriteLine("[ContentRendered] 渲染完成");

                var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(12) };
                timer.Tick += (s, e) => { timer.Stop(); Console.WriteLine("== 自动关闭 =="); win.Close(); };
                timer.Start();

                win.ShowDialog();
                Console.WriteLine("== 正常结束 ==");
            }
            catch (Exception ex)
            {
                Console.WriteLine("[异常] " + ex);
            }
            finally
            {
                app.Shutdown();
            }
        }

        /// <summary>验证 *.layers.json 的序列化 / 反序列化往返（不弹对话框）。</summary>
        private static void RunIoTests(ExtensionSettings settings)
        {
            string path = Path.Combine(Path.GetTempPath(), "lm_io_test.layers.json");
            var file = new LayerPresetFile { Layers = settings.Layers };
            using (var ms = new MemoryStream())
            {
                new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(LayerPresetFile)).WriteObject(ms, file);
                File.WriteAllText(path, System.Text.Encoding.UTF8.GetString(ms.ToArray()));
            }
            Console.WriteLine("写文件 OK: " + path + " (" + new FileInfo(path).Length + " B)");

            LayerPresetFile back;
            using (var ms = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(File.ReadAllText(path))))
                back = (LayerPresetFile)new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(LayerPresetFile)).ReadObject(ms);

            Console.WriteLine($"读回 OK: App={back.App}, Version={back.Version}, Layers={back.Layers.Count}");
            if (back.Layers.Count > 0)
            {
                var a = back.Layers[0];
                Console.WriteLine($"  首项: {a.Group} / {a.Name} / {a.Linetype} / ACI={a.ColorIndex} / 打印={a.Plottable} / {a.Description}");
            }
            Console.WriteLine("== io 校验完成 ==");

            // 验证新开关持久化：ExtensionSettings 往返
            string sp = Path.Combine(Path.GetTempPath(), "lm_settings_test.json");
            settings.MoveSelectedToLayer = true;
            settings.Save(sp);
            var back2 = ExtensionSettings.Load(sp);
            Console.WriteLine($"设置往返: MoveSelectedToLayer={back2.MoveSelectedToLayer} (期望 True), 图层数={back2.Layers.Count}");
        }

        private static Assembly Resolve(object sender, ResolveEventArgs e)
        {
            string name = new AssemblyName(e.Name).Name + ".dll";
            foreach (var dir in new[]
            {
                Environment.GetEnvironmentVariable("DUOTAB_DIR"),
                Environment.GetEnvironmentVariable("ACAD_DIR") ?? @"C:\Program Files\Autodesk\AutoCAD 2020",
                AppDomain.CurrentDomain.BaseDirectory
            })
            {
                if (string.IsNullOrEmpty(dir)) continue;
                string p = Path.Combine(dir, name);
                if (File.Exists(p)) return Assembly.LoadFrom(p);
            }
            return null;
        }
    }
}
