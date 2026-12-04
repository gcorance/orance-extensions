// ============================================================================
//  栓钉 / 螺栓 点选面板（v1.4）：一个快捷命令（默认 SD）打开，5 种符号带预览，
//  点选后连续插入。UI 只收集，插入走内部命令 Duotab_PS_SymExec（规范 §4）。
// ============================================================================
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Autodesk.AutoCAD.Internal;
using Autodesk.AutoCAD.Runtime;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;
using Exception = System.Exception;
using Path = System.IO.Path;

namespace ProfileSteelExt
{
    public class SymbolPanel : Window
    {
        public const string ExecCommand = "Duotab_PS_SymExec";
        internal static string Pending;
        private static SymbolPanel _panel;

        static readonly (string key, string title, string desc)[] Kinds =
        {
            ("SD",  "栓钉 立面", "杆 16×93，帽 32×12"),
            ("SD2", "栓钉 平面", "内圆 r8 虚线 + 外圆 r16"),
            ("LS",  "螺栓",      "十字线 40×60 + 实心菱形"),
            ("LS2", "螺栓 侧视", "竖线 70 + 宽 20 粗线段"),
            ("LSK", "螺栓孔",    "十字线 50×50 + 圆 r12.5"),
        };

        static string LastPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ProfileSteelExt", "symbol.txt");

        private string _sel;
        private readonly List<Border> _cards = new List<Border>();

        // ---------- 命令注册（由 ExtraCommands.RegisterAll / UnregisterAll 调用） ----------
        internal static void Register()
        {
            try { Utils.RemoveCommand("Duotab", ExecCommand); } catch { }
            Utils.AddCommand("Duotab", ExecCommand, ExecCommand, (CommandFlags)0, new CommandCallback(Exec));
        }
        internal static void Unregister() { try { Utils.RemoveCommand("Duotab", ExecCommand); } catch { } }

        internal static void ShowPanel()
        {
            if (_panel != null) { _panel.Show(); _panel.Activate(); return; }
            _panel = new SymbolPanel();
            _panel.Closed += (o, e) => _panel = null;
            AcApp.ShowModelessWindow(_panel);
        }

        private static void Exec()
        {
            var k = Pending; Pending = null;
            try { if (k != null) Symbols.Run(k); }
            catch (Exception ex)
            {
                Trace.Log("SymExec", ex);
                try { AcApp.DocumentManager.MdiActiveDocument?.Editor.WriteMessage("\n插入符号出错：" + ex.Message); } catch { }
            }
            finally { try { if (_panel != null) { _panel.Show(); _panel.Activate(); } } catch { } }
        }

        // ---------- 面板 ----------
        private SymbolPanel()
        {
            Title = "栓钉 / 螺栓";
            Width = 640; Height = 400; MinWidth = 520; MinHeight = 340;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = false;
            FontFamily = new FontFamily("Microsoft YaHei UI"); FontSize = 12;
            PSTheme.Merge(this);
            Background = PSTheme.Brush(this, "AppBackground", Colors.White);
            Dispatcher.UnhandledException += (o, e) => { Trace.Log("SymPanel Dispatcher", e.Exception); e.Handled = true; };
            KeyDown += (o, e) => { if (e.Key == Key.Escape) Close(); else if (e.Key == Key.Enter) Insert(); };
            try { _sel = File.Exists(LastPath) ? File.ReadAllText(LastPath, Encoding.UTF8).Trim() : "SD"; } catch { _sel = "SD"; }
            if (Array.FindIndex(Kinds, k => k.key == _sel) < 0) _sel = "SD";
            Content = Build();
            Highlight();
        }

        private UIElement Build()
        {
            var root = new DockPanel { Margin = new Thickness(14, 12, 14, 12) };

            var bottom = new DockPanel { Margin = new Thickness(0, 10, 0, 0), LastChildFill = false };
            // ---- 左下：图层颜色（同 XG 的「比例」位置），改动即保存 ----
            var left = new StackPanel { Orientation = Orientation.Horizontal };
            ComboBox ColorBox(string label, short val, Action<short> set)
            {
                left.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(left.Children.Count == 0 ? 0 : 14, 0, 6, 0), Foreground = PSTheme.Brush(this, "Foregroud", Color.FromRgb(30, 30, 30)) });
                var cb = PSTheme.Combo(64, this); cb.IsEditable = true;
                foreach (var p in new[] { "1", "2", "3", "4", "5", "6", "7", "8", "9", "15", "30", "140", "250" }) cb.Items.Add(p);
                cb.Text = val.ToString();
                cb.ToolTip = "ACI 颜色号 1–255：1 红 2 黄 3 绿 4 青 5 蓝 6 洋红 7 白/黑";
                void commit()
                {
                    if (short.TryParse((cb.Text ?? "").Trim(), out var v) && v >= 1 && v <= 255) { set(v); ExtraCommands.SaveColors(); }
                }
                cb.LostFocus += (o, e) => commit();
                cb.SelectionChanged += (o, e) => { if (cb.SelectedItem is string s) { cb.Text = s; commit(); } };
                left.Children.Add(cb);
                return cb;
            }
            ColorBox("栓钉颜色", ExtraCommands.ColSD, v => ExtraCommands.ColSD = v);
            ColorBox("螺栓颜色", ExtraCommands.ColLS, v => ExtraCommands.ColLS = v);
            DockPanel.SetDock(left, Dock.Left); bottom.Children.Add(left);

            var close = PSTheme.Button("关闭", this, false); close.Click += (o, e) => Close();
            DockPanel.SetDock(close, Dock.Right); bottom.Children.Add(close);
            var ins = PSTheme.Button("插入", this, true); ins.Margin = new Thickness(0, 0, 8, 0); ins.Click += (o, e) => Insert();
            DockPanel.SetDock(ins, Dock.Right); bottom.Children.Add(ins);
            DockPanel.SetDock(bottom, Dock.Bottom); root.Children.Add(bottom);

            // ---- fill：左种类列表（芯片，同 XG 规格组）/ 右预览（同 XG 预览框） ----
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
            _pick = new StackPanel();
            grid.Children.Add(new ScrollViewer { Content = _pick, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });

            var border = new Border
            {
                CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1),
                BorderBrush = PSTheme.Brush(this, "NormalBorder", Color.FromRgb(0xDD, 0xDD, 0xDD)),
                Background = PSTheme.Brush(this, "AppBackground", Colors.White)
            };
            var pv = new DockPanel { Margin = new Thickness(10) };
            _info = PSTheme.Label("", this); _info.Margin = new Thickness(0, 8, 0, 0);
            _info.HorizontalAlignment = HorizontalAlignment.Center; _info.TextAlignment = System.Windows.TextAlignment.Center;
            DockPanel.SetDock(_info, Dock.Bottom); pv.Children.Add(_info);
            _preview = new System.Windows.Shapes.Path { Stretch = Stretch.Uniform, StrokeThickness = 1.5, Margin = new Thickness(24), SnapsToDevicePixels = true };
            PSTheme.BindAccent(_preview, System.Windows.Shapes.Shape.StrokeProperty);
            pv.Children.Add(_preview);
            border.Child = pv;
            Grid.SetColumn(border, 2); grid.Children.Add(border);
            root.Children.Add(grid);
            return root;
        }

        private StackPanel _pick;
        private System.Windows.Shapes.Path _preview;
        private TextBlock _info;

        private void Group(string title, IEnumerable<(string key, string title, string desc)> items)
        {
            var t = PSTheme.Label(title, this, true); t.Margin = new Thickness(0, 4, 0, 6);
            _pick.Children.Add(t);
            var wrap = new WrapPanel();
            foreach (var k in items)
            {
                var b = PSTheme.Chip(k.title, k.key == _sel, this);
                b.MinWidth = 96; b.Height = 28;
                string key = k.key;
                b.Click += (o, e) => { _sel = key; Highlight(); };
                b.MouseDoubleClick += (o, e) => { _sel = key; Highlight(); Insert(); };
                wrap.Children.Add(b);
            }
            _pick.Children.Add(wrap);
        }

        private void Highlight()
        {
            try
            {
                _pick.Children.Clear();
                Group("栓钉（图层 S-通用-栓钉）", Array.FindAll(Kinds, k => k.key.StartsWith("SD")));
                Group("螺栓（图层 S-通用-螺栓）", Array.FindAll(Kinds, k => !k.key.StartsWith("SD")));
                var tip = PSTheme.Label("提示：双击直接插入；回车 = 插入，Esc = 关闭。插入时回车结束。", this, true);
                tip.Margin = new Thickness(0, 10, 0, 0); tip.TextWrapping = TextWrapping.Wrap;
                _pick.Children.Add(tip);

                var cur = Kinds[Array.FindIndex(Kinds, k => k.key == _sel)];
                _preview.Data = Preview(cur.key);
                if (cur.key == "LS") PSTheme.BindAccent(_preview, System.Windows.Shapes.Shape.FillProperty);
                else { System.Windows.Data.BindingOperations.ClearBinding(_preview, System.Windows.Shapes.Shape.FillProperty); _preview.Fill = null; }
                _info.Text = cur.title + "\n" + cur.desc;
            }
            catch (Exception ex) { Trace.Log("SymPanel.Highlight", ex); }
        }

        private void Insert()
        {
            try
            {
                try { Directory.CreateDirectory(Path.GetDirectoryName(LastPath)); File.WriteAllText(LastPath, _sel, Encoding.UTF8); } catch { }
                Pending = _sel;
                Hide();
                Class.CommandClick.SendCommand(ExecCommand, true);
            }
            catch (Exception ex) { Trace.Log("SymPanel.Insert", ex); Show(); }
        }

        /// <summary>预览几何（Y 向下，与 Symbols 的实际尺寸一致）。</summary>
        static Geometry Preview(string k)
        {
            string d;
            switch (k)
            {
                case "SD":  d = "M-8,-93 L-8,0 L8,0 L8,-93 L16,-93 L16,-105 L-16,-105 L-16,-93 L8,-93"; break;
                case "SD2": d = "M-16,0 A16,16 0 1 1 16,0 A16,16 0 1 1 -16,0 M-8,0 A8,8 0 1 1 8,0 A8,8 0 1 1 -8,0"; break;
                case "LS":  d = "M-20,0 L20,0 M0,-30 L0,30 M-10,0 L0,20 L10,0 L0,-20 Z"; break;
                case "LS2": d = "M0,-35 L0,35 M-10,-25 L10,-25 L10,25 L-10,25 Z"; break;
                default:    d = "M0,-25 L0,25 M-25,0 L25,0 M-12.5,0 A12.5,12.5 0 1 1 12.5,0 A12.5,12.5 0 1 1 -12.5,0"; break;
            }
            var g = Geometry.Parse(d); g.Freeze(); return g;
        }
    }
}
