using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using QuickSelectExt;

namespace QSHost
{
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
                    catch (Exception ex2) { Console.WriteLine("  FAIL " + n + " : " + ex2.GetType().Name + " " + ex2.Message); }
                }

                Console.WriteLine("== 开始构造面板 ==");
                var settings = QsSettings.Load(QsSettings.DefaultPath);
                Console.WriteLine("设置加载 OK, 别名=" + settings.CommandAlias);

                SampleEntity sample = null;
                if (args.Length > 0 && args[0] == "block")
                {
                    sample = new SampleEntity
                    {
                        TypeName = "INSERT", TypeLabel = "图块", Handle = "3B2C", Layer = "0"
                    };
                    foreach (var kv in new[]
                    {
                        new[] { "8", "0" }, new[] { "6", "ByLayer" }, new[] { "62", "256" },
                        new[] { "370", "-1" }, new[] { "48", "1" },
                        new[] { "2", "螺栓M20" }, new[] { "41", "1" }, new[] { "42", "1" },
                        new[] { "43", "1" }, new[] { "50", "0" }, new[] { "66", "1" },
                        new[] { "BLKNAME", "螺栓M20" }, new[] { "ISDYN", "1" },
                        new[] { "XREF", "0" }, new[] { "POS", "317591.02,13225.4,0" }
                    }) sample.Values[kv[0]] = kv[1];
                    sample.Attributes.Add(new KeyValuePair<string, string>("编号", "M20"));
                    sample.Attributes.Add(new KeyValuePair<string, string>("长度", "80"));
                    sample.DynamicProps.Add(new KeyValuePair<string, string>("距离1", "120"));
                    Console.WriteLine("已构造 INSERT 样板（含块属性 + 动态块特性）");
                }
                else if (args.Length > 0 && args[0] == "sample")
                {
                    sample = new SampleEntity
                    {
                        TypeName = "LWPOLYLINE",
                        TypeLabel = "多段线",
                        Handle = "2A1F",
                        Layer = "梁-实线"
                    };
                    foreach (var kv in new[]
                    {
                        new[] { "8", "梁-实线" }, new[] { "6", "ByLayer" }, new[] { "62", "256" },
                        new[] { "370", "-1" }, new[] { "48", "1" },
                        new[] { "LEN", "1234.5678" }, new[] { "AREA", "0" }, new[] { "ANGLE", "45" }
                    }) sample.Values[kv[0]] = kv[1];
                    Console.WriteLine("已构造 LWPOLYLINE 样板（模拟选到图元后弹出的路径）");
                }

                var win = new QuickSelectWindow(settings, null, sample, null);
                Console.WriteLine("构造 OK, 标题=" + win.Title);

                // tall：加高窗口，便于一次截图看清全部分组（仅调试用）
                win.Topmost = true;   // 调试宿主：保证截图时窗口在 CAD 之上
                foreach (var a in args)
                    if (string.Equals(a, "tall", StringComparison.OrdinalIgnoreCase)) win.Height = 980;

                win.Loaded += (s, e) => Console.WriteLine("[Loaded] 面板已装载");
                win.ContentRendered += (s, e) => Console.WriteLine("[ContentRendered] 渲染完成");

                // 3 秒后自动关闭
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
