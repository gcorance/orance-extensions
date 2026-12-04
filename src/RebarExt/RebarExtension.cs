// ============================================================================
//  RebarExt —— 钢筋绘制 v1.0（合并扩展，移植自 orancetools2026.lsp）
//    LJ     绘制拉筋（180°）   GC@AE#PullRe
//    LJ135  拉筋135°           GC@AJ#PullRe135
//    GGJ    绘制箍筋_林霄云     GC@Draw-stirrups（ReinforceBar / ReinforceBar_G）
//  点筋 = 闭合、2 顶点 LWPOLYLINE（圆环）。实体统一画到 "S-通用-钢筋"（红、可打印、随层色）。
//  防御规范：多实例 _live/_current；回调整体 try/catch + %TEMP%\RebarExt_trace.log；
//  Dispatcher 兜底；所有 Editor 调用都在命令回调内（无 WPF 面板）。
// ============================================================================

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Autodesk.AutoCAD.ApplicationServices;
using AcColor = Autodesk.AutoCAD.Colors.Color;
using AcColorMethod = Autodesk.AutoCAD.Colors.ColorMethod;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using Image = System.Windows.Controls.Image;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Internal;
using Autodesk.AutoCAD.Runtime;
using Duotab.Class;
using Duotab.DocumentTab;
using Duotab.FucPackage;
using Duotab.ViewModel;
using Application = Autodesk.AutoCAD.ApplicationServices.Application;
using Exception = System.Exception;

namespace RebarExt
{
    internal static class Trace
    {
        private static readonly string P = Path.Combine(Path.GetTempPath(), "RebarExt_trace.log");
        public static void Log(string msg, Exception ex = null)
        {
            try
            {
                File.AppendAllText(P, $"{DateTime.Now:HH:mm:ss.fff}  {msg}" +
                    (ex != null ? $"\n    {ex}" : "") + "\n", System.Text.Encoding.UTF8);
            }
            catch { }
        }
    }

    /// <summary>折线顶点（2D）+ 该顶点起始段凸度。</summary>
    internal struct Vtx
    {
        public Point2d P; public double B;
        public Vtx(Point2d p, double b) { P = p; B = b; }
    }

    internal static class RebarGeom
    {
        public const string LayerName = "S-通用-钢筋";

        public static Point2d Polar(Point2d p, double ang, double d) =>
            new Point2d(p.X + d * Math.Cos(ang), p.Y + d * Math.Sin(ang));

        /// <summary>LISP angle：0..2π。</summary>
        public static double Ang(Point2d a, Point2d b)
        {
            double r = Math.Atan2(b.Y - a.Y, b.X - a.X);
            return r < 0 ? r + 2 * Math.PI : r;
        }

        /// <summary>lay:newLayer "S-通用-钢筋" "Continuous" 1 1 "钢筋层"</summary>
        public static void EnsureLayer(Transaction tr, Database db)
        {
            var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (lt.Has(LayerName)) return;
            lt.UpgradeOpen();
            var ltr = new LayerTableRecord
            {
                Name = LayerName,
                Color = AcColor.FromColorIndex(AcColorMethod.ByAci, 1),
                IsPlottable = true,
                Description = "钢筋层",
            };
            var ltt = (LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForRead);
            if (ltt.Has("Continuous")) ltr.LinetypeObjectId = ltt["Continuous"];
            lt.Add(ltr);
            tr.AddNewlyCreatedDBObject(ltr, true);
        }

        public static ObjectId AddPline(Document doc, IList<Vtx> vs, double width, bool closed)
        {
            var db = doc.Database;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                EnsureLayer(tr, db);
                var ms = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                var pl = new Polyline();
                pl.SetDatabaseDefaults();
                for (int i = 0; i < vs.Count; i++) pl.AddVertexAt(i, vs[i].P, vs[i].B, 0, 0);
                pl.Closed = closed;
                pl.ConstantWidth = width;
                pl.Layer = LayerName;
                pl.ColorIndex = 256;
                var id = ms.AppendEntity(pl);
                tr.AddNewlyCreatedDBObject(pl, true);
                tr.Commit();
                return id;
            }
        }

        public static void Erase(Document doc, ObjectId id)
        {
            if (id.IsNull || id.IsErased) return;
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                tr.GetObject(id, OpenMode.ForWrite).Erase();
                tr.Commit();
            }
        }

        // ---------------- 拉筋 GC@AE#PullRe / GC@AJ#PullRe135 ----------------
        /// <param name="p">弯钩偏角：180° 取 0，135° 取 π/4</param>
        /// <param name="hookBulge">端钩凸度：180° 取 -1，135° 取 -0.668179</param>
        /// <param name="w">点筋宽度（已与点距取小）</param>
        public static List<Vtx> PullRebar(IList<Point2d> pts, double w, double p, double hookBulge)
        {
            const double cw = Math.PI;      // 原 LSP：逆时针取 π
            int n = pts.Count;
            var v = new List<Vtx>();

            var a1 = pts[0]; var a2 = pts[1];
            double angax = Ang(a1, a2) - p;
            double angay = angax + Math.PI / 2 + cw;
            double angayM = Ang(a1, a2) + Math.PI * 1.5 + cw;
            var b2 = Polar(a1, angay, 1.25 * w);
            var b1 = Polar(b2, angax, 2.5 * w);
            var b3 = Polar(a1, angayM, 1.25 * w);
            v.Add(new Vtx(b1, 0)); v.Add(new Vtx(b2, hookBulge)); v.Add(new Vtx(b3, 0));

            for (int i = 1; i < n - 1; i++)
            {
                var c1 = pts[i - 1]; var c2 = pts[i]; var c3 = pts[i + 1];
                double y1 = Ang(c2, c1) + Math.PI / 2 + cw;
                double y2 = Ang(c3, c2) + Math.PI / 2 + cw;
                var c4 = Polar(c2, y1, 1.25 * w);
                var c5 = Polar(c2, y2, 1.25 * w);
                double q = (y1 - y2) / 4;
                if (q < 0) q += Math.PI * 0.5;
                v.Add(new Vtx(c4, -Math.Tan(q))); v.Add(new Vtx(c5, 0));
            }

            var d1 = pts[n - 1]; var d2 = pts[n - 2];
            double angdx = Ang(d2, d1) + p;
            double angdy = angdx + Math.PI / 2 + cw;
            double angdxM = angdx + Math.PI;
            double angdyM = Ang(d2, d1) + Math.PI * 1.5 + cw;
            var e2 = Polar(d1, angdy, 1.25 * w);
            var e1 = Polar(e2, angdxM, 2.5 * w);
            var e3 = Polar(d1, angdyM, 1.25 * w);
            v.Add(new Vtx(e3, hookBulge)); v.Add(new Vtx(e2, 0)); v.Add(new Vtx(e1, 0));
            return v;
        }

        // ---------------- 两点拉筋 ReinforceBar（林霄云） ----------------
        public static List<Vtx> ReinforceBar(Point2d pt1, Point2d pt10, bool sFlag)
        {
            double a = Math.PI * 0.5, d = 100, h = 75;
            double self = Ang(pt1, pt10);
            double dis = pt1.GetDistanceTo(pt10);
            if (dis < 350) { d = 25; h = 20; }
            if (sFlag) self -= Math.Atan2(2 * h, Math.Sqrt(dis * dis + 4 * h * h));

            var p1 = Polar(pt1, self - a, h);
            var p2 = Polar(p1, self, d);
            var p3 = Polar(p1, self + a, 2 * h);
            Point2d p1a, p2a, p3a;
            if (sFlag)
            {
                p3a = Polar(pt10, self - a, h);
                p1a = Polar(p3a, self + a, 2 * h);
                p2a = Polar(p1a, self + Math.PI, d);
            }
            else
            {
                p1a = Polar(pt10, self - a, h);
                p2a = Polar(p1a, self + Math.PI, d);
                p3a = Polar(p1a, self + a, 2 * h);
            }
            return new List<Vtx>
            {
                new Vtx(p2, 0), new Vtx(p1, -1), new Vtx(p3, 0),
                new Vtx(p3a, sFlag ? 1 : -1), new Vtx(p1a, 0), new Vtx(p2a, 0),
            };
        }

        // ---------------- 多点箍筋 ReinforceBar_G（林霄云） ----------------
        /// <summary>con_ptlist：最右（同 x 取最上）为起点，按极角逆时针排序。</summary>
        public static List<Point2d> ConPtList(IList<Point2d> src)
        {
            var first = src.OrderBy(p => p.X).ThenBy(p => p.Y).Last();
            var rest = src.ToList(); rest.Remove(first);
            var sorted = rest.OrderBy(p => Math.Round(Ang(first, p), 9))
                             .ThenBy(p => first.GetDistanceTo(p)).ToList();
            // 结束边（极角最大的一组）共线点要远→近
            if (sorted.Count > 1)
            {
                double last = Math.Round(Ang(first, sorted[sorted.Count - 1]), 9);
                int k = sorted.FindIndex(p => Math.Round(Ang(first, p), 9) == last);
                if (k > 0 || sorted.Count - k < sorted.Count)
                {
                    var tail = sorted.Skip(k).Reverse().ToList();
                    sorted = sorted.Take(k).Concat(tail).ToList();
                }
            }
            var res = new List<Point2d> { first };
            res.AddRange(sorted);
            return res;
        }

        public static List<Vtx> Stirrup(IList<Point2d> raw, int numPt, double w,
                                        out List<Vtx> hook)
        {
            var pts = ConPtList(raw);
            int n = pts.Count;
            const double a = Math.PI * 0.5, d = 21, h = 16;

            // 外箍：多边形外偏 h + 半径 h 倒角（= 原 vla-offset + FILLET P）
            var outer = new List<Vtx>();
            for (int i = 0; i < n; i++)
            {
                var prev = pts[(i - 1 + n) % n]; var cur = pts[i]; var next = pts[(i + 1) % n];
                double aIn = Math.Atan2(cur.Y - prev.Y, cur.X - prev.X);
                double aOut = Math.Atan2(next.Y - cur.Y, next.X - cur.X);
                var sIn = Polar(cur, aIn - a, h);    // CCW 多边形：右侧为外
                var sOut = Polar(cur, aOut - a, h);
                double turn = aOut - aIn;
                while (turn > Math.PI) turn -= 2 * Math.PI;
                while (turn <= -Math.PI) turn += 2 * Math.PI;
                outer.Add(new Vtx(sIn, Math.Tan(turn / 4)));
                outer.Add(new Vtx(sOut, 0));
            }

            // U 箍：位于第 numPt 个角点，沿内角平分线
            int k = ((numPt % n) + n) % n;
            var p0 = pts[k];
            var pPrev = pts[(k - 1 + n) % n]; var pNext = pts[(k + 1) % n];
            double inAng = ((Ang(p0, pPrev) - Ang(p0, pNext) + 2 * Math.PI) % (2 * Math.PI));
            double self = Ang(p0, pNext) + 0.5 * inAng;
            var pt1 = Polar(p0, self - a, h);
            var pt2 = Polar(pt1, self, d);
            var pt1a = Polar(p0, self + a, h);
            var pt2a = Polar(pt1a, self, d);
            hook = new List<Vtx> { new Vtx(pt2, 0), new Vtx(pt1, -1), new Vtx(pt1a, 0), new Vtx(pt2a, 0) };
            return outer;
        }
    }

    // ========================================================================
    //  设置持久化：%LocalAppData%\RebarExt\settings.json（单一快捷命令 + 上次功能）
    // ========================================================================
    [System.Runtime.Serialization.DataContract]
    public class RebarSettings
    {
        public const string DefaultAlias = "GJ";
        [System.Runtime.Serialization.DataMember] public string CommandAlias { get; set; } = DefaultAlias;
        [System.Runtime.Serialization.DataMember] public int LastMode { get; set; } = 1;   // 0=180 1=135 2=箍筋

        public static string DefaultPath
        {
            get
            {
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RebarExt");
                Directory.CreateDirectory(dir);
                return Path.Combine(dir, "settings.json");
            }
        }

        /// <summary>规范化：去空格、去前导 C:、仅保留字母数字下划线、大写；空则回退默认。</summary>
        public static string NormalizeAlias(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return DefaultAlias;
            s = s.Trim();
            if (s.StartsWith("C:", StringComparison.OrdinalIgnoreCase)) s = s.Substring(2);
            s = new string(s.Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray());
            return string.IsNullOrEmpty(s) ? DefaultAlias : s.ToUpperInvariant();
        }

        public static RebarSettings Load(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    var ser = new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(RebarSettings));
                    using (var fs = File.OpenRead(path))
                    {
                        var s = (RebarSettings)ser.ReadObject(fs) ?? new RebarSettings();
                        s.CommandAlias = NormalizeAlias(s.CommandAlias);
                        if (s.LastMode < 0 || s.LastMode > 2) s.LastMode = 1;
                        return s;
                    }
                }
            }
            catch (Exception ex) { Trace.Log("RebarSettings.Load 失败，用默认值", ex); }
            return new RebarSettings();
        }

        public void Save(string path)
        {
            try
            {
                var ser = new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(RebarSettings));
                using (var fs = File.Create(path)) ser.WriteObject(fs, this);
            }
            catch (Exception ex) { Trace.Log("RebarSettings.Save 失败", ex); }
        }
    }

    // ========================================================================
    //  UI 公共：宿主资源字典合并 + 基准样式取用（取不到回退基准色）
    // ========================================================================
    internal static class RebarUi
    {
        private static readonly string[] HostDicts =
        {
            "FontDictonary", "VarDictionary", "TextBlockDictionary", "CheckBoxDictionary",
            "TextboxDictionary", "ButtonDictionary", "PathDictionary", "ComboBoxDictionary",
            "ComboBoxItemDictionary", "ScrollViewDictionary", "RadioButtonDictionary", "ContextMenu",
        };

        public static readonly Color Red = Color.FromRgb(0xD1, 0x34, 0x38);

        public static void MergeHost(FrameworkElement host)
        {
            global::DuotabUi.UiKit.MergeTheme(host); // 主题包（B）+ 宿主字典（A），单一真值在 shared/DuotabUi
        }

        public static Brush BrushOf(FrameworkElement host, string key, Color fallback)
        {
            try { if (host.TryFindResource(key) is Brush b) return b; } catch { }
            var sb = new SolidColorBrush(fallback); sb.Freeze(); return sb;
        }

        public static Button Button(FrameworkElement host, string text, double minWidth, Action onClick)
        {
            var b = new Button
            {
                Content = text, MinWidth = minWidth, Height = 28,
                Margin = new Thickness(0, 0, 8, 0), FocusVisualStyle = null,
            };
            if (host.TryFindResource("NormalButtonStyle") is Style st) b.Style = st;
            b.Click += (s, e) =>
            {
                try { onClick(); } catch (Exception ex) { Trace.Log("按钮 " + text, ex); }
            };
            return b;
        }

        public static TextBox TextBox(FrameworkElement host, string value, double width)
        {
            var tb = new TextBox
            {
                Width = width, Height = 28, Text = value,
                VerticalContentAlignment = VerticalAlignment.Center, FocusVisualStyle = null,
            };
            if (host.TryFindResource("NormalTextBox") is Style st) tb.Style = st;
            else
            {
                tb.Background = Brushes.White;
                tb.BorderBrush = new SolidColorBrush(Color.FromRgb(0xCA, 0xCA, 0xCA));
            }
            return tb;
        }
    }

    // ========================================================================
    //  设置 WPF（独立）：快捷命令 + 「应用」，行内反馈不弹框
    //  既作 Duotab 插件设置页（SettingView），也可从功能面板「设置」按钮单独弹窗
    // ========================================================================
    public class RebarSettingsView : UserControl
    {
        private readonly RebarClass _ext;
        private readonly TextBox _alias;
        private readonly TextBlock _feedback;

        public RebarSettingsView(RebarClass ext)
        {
            _ext = ext;
            global::DuotabUi.UiKit.MergeTheme(this); // 主题包 + 宿主字典
            var s = ext.GetSettings();

            var root = new StackPanel { Margin = new Thickness(8) };
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new TextBlock { Text = "快捷命令：", VerticalAlignment = VerticalAlignment.Center });
            _alias = RebarUi.TextBox(this, s.CommandAlias, 120);
            _alias.Margin = new Thickness(0, 0, 8, 0);
            _alias.KeyDown += (o, e) => { if (e.Key == Key.Enter) Apply(); };
            row.Children.Add(_alias);
            row.Children.Add(RebarUi.Button(this, "应用", 64, Apply));
            row.Children.Add(RebarUi.Button(this, "恢复默认", 72, () => { _alias.Text = RebarSettings.DefaultAlias; Apply(); }));
            root.Children.Add(row);

            root.Children.Add(new TextBlock
            {
                Text = "输入该命令打开「钢筋绘制」面板（拉筋180° / 拉筋135° / 箍筋），模型/布局空间均可用。",
                Foreground = RebarUi.BrushOf(this, "SubForegroud", Color.FromRgb(0x80, 0x80, 0x80)),
                Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap,
            });
            _feedback = new TextBlock { Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
            root.Children.Add(_feedback);
            Content = root;
        }

        private void Apply()
        {
            try
            {
                string alias = _ext.ApplyAlias(_alias.Text);
                _alias.Text = alias;
                _feedback.Foreground = RebarUi.BrushOf(this, "Blue", Color.FromRgb(0x00, 0x63, 0xB1));
                _feedback.Text = $"已生效：在 CAD 命令行输入 {alias} 回车即可打开面板。";
            }
            catch (Exception ex)
            {
                Trace.Log("设置页 Apply 异常", ex);
                _feedback.Foreground = new SolidColorBrush(RebarUi.Red);
                _feedback.Text = "应用失败：" + ex.Message;
            }
        }
    }

    /// <summary>设置独立窗口（承载 RebarSettingsView）。</summary>
    public class RebarSettingsWindow : Window
    {
        public RebarSettingsWindow(RebarClass ext)
        {
            Title = "钢筋绘制 - 设置";
            Content = new RebarSettingsView(ext);
            Width = 420; SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStyle = WindowStyle.ToolWindow;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = false;
            Topmost = true;
        }
    }

    // ========================================================================
    //  功能面板（模态）：只收集选择，不碰 Editor——关窗后回到命令上下文执行
    // ========================================================================
    public class RebarPanelWindow : Window
    {
        public int? Mode;   // 0=拉筋180 1=拉筋135 2=箍筋

        public RebarPanelWindow(RebarClass ext, int lastMode)
        {
            Title = "钢筋绘制";
            global::DuotabUi.UiKit.MergeTheme(this); // 主题包 + 宿主字典
            WindowStyle = WindowStyle.ToolWindow;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = false;

            var root = new StackPanel { Margin = new Thickness(10) };
            var items = new[]
            {
                ("拉筋 180°", "按顺序选点筋，180° 弯钩（原 GC@AE#PullRe）"),
                ("拉筋 135°", "按顺序选点筋，135° 弯钩（原 GC@AJ#PullRe135）"),
                ("箍筋",      "2 个点筋=拉筋，≥3 个=外箍+U 箍；左击切换（原 GC@Draw-stirrups）"),
            };
            Button focus = null;
            for (int i = 0; i < items.Length; i++)
            {
                int m = i;
                var b = RebarUi.Button(this, items[i].Item1, 220, () => { Mode = m; DialogResult = true; });
                b.Margin = new Thickness(0, 0, 0, 6);
                b.ToolTip = items[i].Item2;
                b.Height = 30;
                if (i == lastMode) { b.FontWeight = FontWeights.Bold; focus = b; }
                root.Children.Add(b);
            }

            var bottom = new DockPanel { Margin = new Thickness(0, 4, 0, 0), LastChildFill = false };
            var tip = new TextBlock
            {
                Text = $"快捷命令：{ext.GetSettings().CommandAlias}",
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = RebarUi.BrushOf(this, "SubForegroud", Color.FromRgb(0x80, 0x80, 0x80)),
            };
            DockPanel.SetDock(tip, Dock.Left);
            bottom.Children.Add(tip);
            var set = RebarUi.Button(this, "设置", 56, () =>
            {
                var w = new RebarSettingsWindow(ext) { Owner = this };
                w.ShowDialog();
                tip.Text = $"快捷命令：{ext.GetSettings().CommandAlias}";
            });
            set.Margin = new Thickness(0);
            DockPanel.SetDock(set, Dock.Right);
            bottom.Children.Add(set);
            root.Children.Add(bottom);

            Content = root;
            KeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) { DialogResult = false; }
                else if (e.Key == Key.D1 || e.Key == Key.NumPad1) { Mode = 0; DialogResult = true; }
                else if (e.Key == Key.D2 || e.Key == Key.NumPad2) { Mode = 1; DialogResult = true; }
                else if (e.Key == Key.D3 || e.Key == Key.NumPad3) { Mode = 2; DialogResult = true; }
            };
            if (focus != null) Loaded += (s, e) => focus.Focus();
        }
    }

    // ========================================================================
    //  扩展入口（IDTExtension）
    // ========================================================================
    public class RebarClass : IDTExtension, INotifyPropertyChanged
    {
        private static int _live;
        private static RebarClass _current;
        private static bool _dispatcherHooked;

        private static readonly string _settingsPath = RebarSettings.DefaultPath;
        private static RebarSettings _settings = RebarSettings.Load(_settingsPath);
        private static string _registered;   // 当前已注册的快捷命令名

        internal RebarSettings GetSettings() => _settings;

        private static void MainCmd() => _current?.Guard("钢筋绘制", () => _current.RunMain());

        public RebarClass()
        {
            _live++; _current = this;
            Trace.Log("================ 新实例 ctor ================");
            HookDispatcher();
            try
            {
                if (DocumentTab.DocWindow != null) DocumentTab.DocWindow.Dispatcher.Invoke(Initial);
                else Initial();
            }
            catch (Exception ex) { Trace.Log("ctor 异常", ex); }
        }

        private void HookDispatcher()
        {
            if (_dispatcherHooked) return;
            try
            {
                if (DocumentTab.DocWindow != null)
                {
                    DocumentTab.DocWindow.Dispatcher.UnhandledException += (s, e) =>
                    {
                        Trace.Log("Dispatcher.UnhandledException", e.Exception);
                        try { e.Handled = true; } catch { }
                    };
                    _dispatcherHooked = true;
                }
            }
            catch (Exception ex) { Trace.Log("HookDispatcher 失败", ex); }
        }

        private void Initial()
        {
            try
            {
                _settings = RebarSettings.Load(_settingsPath);
                Register(_settings.CommandAlias);
            }
            catch (Exception ex) { Trace.Log("Initial 异常", ex); }
        }

        /// <summary>Remove 旧名 → Add 新名。(CommandFlags)0 —— 绝不用 64（NoPaperSpace）。</summary>
        private static void Register(string name)
        {
            if (_registered != null && _registered != name)
                try { Utils.RemoveCommand("Duotab", _registered); } catch { }
            if (_registered == name)
                try { Utils.RemoveCommand("Duotab", name); } catch { }
            Utils.AddCommand("Duotab", name, name, (CommandFlags)0, new CommandCallback(MainCmd));
            _registered = name;
            Trace.Log("命令注册完成: " + name);
        }

        /// <summary>设置页「应用」：规范化 → 存盘 → 立即重注册。返回规范化后的别名。</summary>
        internal string ApplyAlias(string raw)
        {
            var alias = RebarSettings.NormalizeAlias(raw);
            _settings.CommandAlias = alias;
            _settings.Save(_settingsPath);
            Action reg = () => Register(alias);
            if (DocumentTab.DocWindow != null) DocumentTab.DocWindow.Dispatcher.Invoke(reg); else reg();
            try { Application.DocumentManager.MdiActiveDocument?.Editor.WriteMessage($"\n钢筋绘制快捷命令已生效：{alias}"); } catch { }
            return alias;
        }

        public void Dispose()
        {
            _live--;
            Trace.Log($"Dispose (_live={_live})");
            if (_live <= 0)
            {
                if (_registered != null) try { Utils.RemoveCommand("Duotab", _registered); } catch { }
                _registered = null;
                _current = null;
            }
        }

        private void Guard(string name, Action act)
        {
            try { Trace.Log(name + " 开始"); act(); Trace.Log(name + " 结束"); }
            catch (Exception ex)
            {
                Trace.Log(name + " 异常", ex);
                try { Application.DocumentManager.MdiActiveDocument?.Editor.WriteMessage($"\n{name} 执行失败：{ex.Message}"); } catch { }
            }
        }

        // ---------------- 主命令：面板选功能 → 命令上下文执行 ----------------
        private void RunMain()
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            var win = new RebarPanelWindow(this, _settings.LastMode);
            bool? ok;
            try { ok = Application.ShowModalWindow(win); } catch { ok = win.ShowDialog(); }
            if (ok != true || win.Mode == null) return;
            int mode = win.Mode.Value;
            _settings.LastMode = mode;
            _settings.Save(_settingsPath);
            switch (mode)
            {
                case 0: RunPull(0, -1); break;
                case 1: RunPull(Math.PI * 0.25, -0.668179); break;
                case 2: RunStirrup(); break;
            }
        }

        // ---------------- 选点筋：闭合 2 顶点 LWPOLYLINE ----------------
        private sealed class DotSel { public List<Point2d> Pts = new List<Point2d>(); public double Width; }

        private static DotSel SelectDots(Editor ed, Database db, string msg)
        {
            var filter = new SelectionFilter(new[]
            {
                new TypedValue((int)DxfCode.Start, "LWPOLYLINE"),
                new TypedValue(90, 2),
                new TypedValue(70, 1),
            });
            var res = ed.GetSelection(new PromptSelectionOptions { MessageForAdding = msg }, filter);
            if (res.Status != PromptStatus.OK || res.Value.Count == 0) return null;
            var sel = new DotSel();
            using (var tr = db.TransactionManager.StartTransaction())
            {
                bool firstDone = false;
                foreach (var id in res.Value.GetObjectIds())
                {
                    if (!(tr.GetObject(id, OpenMode.ForRead) is Polyline pl) || pl.NumberOfVertices < 2) continue;
                    var a = pl.GetPoint2dAt(0); var b = pl.GetPoint2dAt(1);
                    sel.Pts.Add(new Point2d((a.X + b.X) / 2, (a.Y + b.Y) / 2));
                    if (!firstDone)
                    {
                        sel.Width = pl.GetStartWidthAt(0);
                        if (sel.Width <= 0) sel.Width = pl.ConstantWidth;
                        double dist = a.GetDistanceTo(b);
                        if (sel.Width > dist) sel.Width = dist;
                        firstDone = true;
                    }
                }
                tr.Commit();
            }
            return sel;
        }

        private void RunPull(double p, double hookBulge)
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            var ed = doc.Editor;
            var sel = SelectDots(ed, doc.Database, "\n请按顺序选择点筋（≥2 个）");
            if (sel == null) return;
            if (sel.Pts.Count < 2) { ed.WriteMessage("\n至少需要 2 个点筋。"); return; }
            var pts = Enumerable.Reverse(sel.Pts).ToList();   // 原 LSP cons 累积 → 逆序
            var v = RebarGeom.PullRebar(pts, sel.Width, p, hookBulge);
            using (doc.LockDocument())
                RebarGeom.AddPline(doc, v, sel.Width / 2, false);
            ed.WriteMessage($"\n拉筋已绘制（{(p == 0 ? "180°" : "135°")}，{pts.Count} 个点筋）。");
        }

        private void RunStirrup()
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            var ed = doc.Editor;
            var sel = SelectDots(ed, doc.Database, "\n选择点筋（2 个=拉筋，≥3 个=箍筋）");
            if (sel == null) return;
            var pts = sel.Pts;
            double w = sel.Width / 2;
            if (pts.Count < 2) { ed.WriteMessage("\n至少需要 2 个点筋。"); return; }

            var ids = new List<ObjectId>();
            int state = 0;
            Action build = () =>
            {
                using (doc.LockDocument())
                {
                    foreach (var id in ids) RebarGeom.Erase(doc, id);
                    ids.Clear();
                    if (pts.Count == 2)
                        ids.Add(RebarGeom.AddPline(doc, RebarGeom.ReinforceBar(pts[0], pts[1], state % 2 == 0), w, false));
                    else
                    {
                        var outer = RebarGeom.Stirrup(pts, state, w, out var hook);
                        ids.Add(RebarGeom.AddPline(doc, outer, w, true));
                        ids.Add(RebarGeom.AddPline(doc, hook, w, false));
                    }
                }
                ed.UpdateScreen();
            };
            build();

            string tip = pts.Count == 2 ? "\n左击切换拉筋形式，回车结束" : "\n左击切换箍筋弯钩位置，回车结束";
            while (true)
            {
                var r = ed.GetPoint(new PromptPointOptions(tip) { AllowNone = true });
                if (r.Status != PromptStatus.OK) break;
                state++;
                build();
            }
        }

        // ---- IDTExtension 其余成员 ----
        public Version LimitedVersion => new Version("4.0.0.0");
        public Version Version => new Version("1.1.0.0");
        public string Name => "钢筋绘制";
        public string Description => "拉筋180° / 拉筋135° / 箍筋，单一快捷命令弹面板选择（移植自 OranceTools）";
        public string Author => "OranceTools";
        public string Copyright => "Ⓒ2026";
        public string Url => "";

        public UserControl HeaderView => BuildHeaderView();
        public UserControl SettingView => new RebarSettingsView(this);

        public RelayCommand Command => new RelayCommand((Action)delegate
        {
            try { global::Class.CommandClick.SendCommand(_settings.CommandAlias, true); } catch { }
        });

        private UserControl BuildHeaderView()
        {
            var sp = new StackPanel
            {
                Orientation = Orientation.Horizontal, Margin = new Thickness(6, 2, 6, 2),
                Background = Brushes.Transparent, Cursor = Cursors.Hand,
            };
            sp.Children.Add(new Image { Source = Icon, Width = 18, Height = 18, Margin = new Thickness(0, 0, 6, 0) });
            sp.Children.Add(new TextBlock { Text = Name, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
            sp.MouseLeftButtonDown += (s, e) =>
            {
                try { global::Class.CommandClick.SendCommand(_settings.CommandAlias, true); }
                catch (Exception ex) { Trace.Log("Header 点击", ex); }
            };
            return new UserControl { Content = sp };
        }

        private static DrawingGroup _icon; private static ImageSource _img;
        private static void EnsureIcon()
        {
            if (_icon != null) return;
            var g = new DrawingGroup();
            void Add(string data, string fill, string stroke, double t)
            {
                var geo = Geometry.Parse(data); geo.Freeze();
                Brush f = fill == null ? null : new SolidColorBrush((Color)ColorConverter.ConvertFromString(fill));
                f?.Freeze();
                var pen = new Pen(new SolidColorBrush((Color)ColorConverter.ConvertFromString(stroke)), t);
                pen.Freeze();
                var dg = new GeometryDrawing(f, pen, geo); dg.Freeze(); g.Children.Add(dg);
            }
            Add("M5,5 H19 A2,2 0 0 1 21,7 V17 A2,2 0 0 1 19,19 H5 A2,2 0 0 1 3,17 V7 A2,2 0 0 1 5,5 Z", null, "#D9363E", 1.6);
            Add("M7,9 m-1.5,0 a1.5,1.5 0 1,0 3,0 a1.5,1.5 0 1,0 -3,0", "#2C6CB0", "#2C6CB0", 0.5);
            Add("M17,15 m-1.5,0 a1.5,1.5 0 1,0 3,0 a1.5,1.5 0 1,0 -3,0", "#2C6CB0", "#2C6CB0", 0.5);
            Add("M7,9 L17,15", null, "#D9363E", 1.2);
            g.Freeze(); _icon = g;
            var img = new DrawingImage(g); img.Freeze(); _img = img;
        }
        public ImageSource Icon { get { EnsureIcon(); return _img; } }
        public DrawingGroup IconDrawing { get { EnsureIcon(); return _icon; } }
        public string IconText { get; set; } = "GJ";
        public string Guid { get; } = "3B8E5C21-7A4D-4F19-9C62-5E0A1D7B8F43";
        public string DxtFilePath { get; set; }
        public string Date { get; set; } = "2026/11/25";
        private bool _isEnabled = true;
        public bool IsEnabled { get => _isEnabled; set { _isEnabled = value; } }
        public bool NewVersionAvailabled { get; set; }
        public Version NewVersionVersion { get; set; }
        public string NewVersionUrl { get; set; }
        public string NewVersionDescription { get; set; }
        public bool NewVersionDownloading { get; set; }
        public double NewVersionDownloadPersent { get; set; }
        public bool NewVersionDownloaded { get; set; }
        public string NewVersionMd5 { get; set; }
        public DocumentViewModel DocumentViewModel { get; set; }
        public DTExtensionAddition DTExtensionAddition { get; set; }
#pragma warning disable 67
        public event PropertyChangedEventHandler PropertyChanged;
#pragma warning restore 67
    }
}
