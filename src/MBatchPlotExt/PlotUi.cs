// ============================================================================
//  MBatchPlotExt —— WPF 面板（纯代码构建，合并 Duotab 宿主样式）
//  · SettingsWindow：输出类型 / 打印样式 / 比例 / 留白 / 路径 / 识别 / 命名
//  · BatchWindow   ：批量列表（可编辑文件名/比例、多选删除、表头统一改比例、
//                     右键纸张统计、合并 PDF）
// ============================================================================

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace MBatchPlotExt
{
    internal static class Theme
    {
        static readonly string[] Dicts =
        {
            "FontDictonary", "VarDictionary", "TextBlockDictionary", "CheckBoxDictionary",
            "TextboxDictionary", "ButtonDictionary", "PathDictionary", "ComboBoxDictionary",
            "ComboBoxItemDictionary", "ScrollViewDictionary", "RadioButtonDictionary", "ContextMenu",
        };
        public static void Merge(FrameworkElement host)
        {
            global::DuotabUi.UiKit.MergeTheme(host); // 主题包（B）+ 宿主字典（A），单一真值在 shared/DuotabUi
        }
        public static void Btn(FrameworkElement host, Button b) => b.SetResourceReference(FrameworkElement.StyleProperty, "NormalButtonStyle");
        public static void Tb(TextBox t) => t.SetResourceReference(FrameworkElement.StyleProperty, "NormalTextBox");
        public static void Cb(ComboBox c) => c.SetResourceReference(FrameworkElement.StyleProperty, "ComboBoxStyle1");

        public static Window NewWindow(string title, double w, double h)
        {
            var win = new Window
            {
                Title = title, Width = w, Height = h, WindowStartupLocation = WindowStartupLocation.CenterScreen,
                ResizeMode = ResizeMode.CanResize, ShowInTaskbar = false, FontSize = 12,
                Background = new SolidColorBrush(Color.FromRgb(0xFA, 0xFA, 0xFA)),
            };
            Merge(win);
            win.Dispatcher.UnhandledException += (s, e) => { Trace.Log("UI 异常", e.Exception); e.Handled = true; };
            return win;
        }

        public static Button Button(Window host, string text, RoutedEventHandler click, double w = 80)
        {
            var b = new Button { Content = text, Width = w, Height = 28, Margin = new Thickness(4, 2, 4, 2), FocusVisualStyle = null };
            Btn(host, b); b.Click += click; return b;
        }

        public static StackPanel Row(params UIElement[] items)
        {
            var p = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 3) };
            foreach (var i in items) p.Children.Add(i);
            return p;
        }
        public static TextBlock Label(string s, double w = 90) =>
            new TextBlock { Text = s, Width = w, VerticalAlignment = VerticalAlignment.Center };
        public static TextBox Text(string v, double w = 120) { var t = new TextBox { Text = v, Width = w, Height = 24, VerticalContentAlignment = VerticalAlignment.Center }; Tb(t); return t; }
        public static CheckBox Check(string s, bool v) { var c = new CheckBox { Content = s, IsChecked = v, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center, FocusVisualStyle = null }; return c; }
        public static double Num(TextBox t, double def) => double.TryParse(t.Text.Trim(), out var v) ? v : def;

        public static string[] StyleSheets()
        {
            try
            {
                var psv = Autodesk.AutoCAD.DatabaseServices.PlotSettingsValidator.Current;
                return psv.GetPlotStyleSheetList().Cast<string>().ToArray();
            }
            catch { return new[] { "monochrome.ctb", "acad.ctb" }; }
        }
    }

    // ------------------------------------------------------------------------
    //  设置窗口
    // ------------------------------------------------------------------------
    public class SettingsWindow : Window
    {
        public SettingsWindow(PlotOptions o)
        {
            // 统一主题：自包含主题包（B 打底）+ 宿主字典（A 增强）
            global::DuotabUi.UiKit.MergeTheme(this);
            var w = Theme.NewWindow("打印设置", 460, 470);
            Title = w.Title; Width = w.Width; Height = w.Height; WindowStartupLocation = w.WindowStartupLocation;
            ShowInTaskbar = false; FontSize = 12; Background = w.Background; Theme.Merge(this);
            Dispatcher.UnhandledException += (s, e) => { Trace.Log("UI", e.Exception); e.Handled = true; };

            var type = new ComboBox { Width = 120, ItemsSource = Enum.GetNames(typeof(OutType)), SelectedItem = o.Type.ToString() }; Theme.Cb(type);
            var ctb = new ComboBox { Width = 200, ItemsSource = Theme.StyleSheets(), SelectedItem = o.StyleSheet, IsEditable = true, Text = o.StyleSheet }; Theme.Cb(ctb);
            var sc = Theme.Text(o.Scale.ToString(), 80);
            var mg = Theme.Text(o.Margin.ToString(), 80);
            var dir = Theme.Text(o.OutDir, 250);
            var pre = Theme.Text(o.Prefix); var suf = Theme.Text(o.Suffix);
            var rect = Theme.Check("矩形", o.DetectRect); var blk = Theme.Check("图块", o.DetectBlock); var xr = Theme.Check("外部参照", o.DetectXref);
            var merge = Theme.Check("合并为一个 PDF（带书签）", o.MergePdf);
            var open = Theme.Check("完成后打开", o.OpenAfter);
            var lw = Theme.Check("打印线宽", o.PlotLineweights);
            var sort = new ComboBox { Width = 200, ItemsSource = new[] { "先上下后左右(按行)", "先左右后上下(按列)", "按选择顺序" }, SelectedIndex = o.SortMode }; Theme.Cb(sort);

            var browse = Theme.Button(this, "…", (s, e) =>
            {
                using (var f = new System.Windows.Forms.FolderBrowserDialog { SelectedPath = dir.Text })
                    if (f.ShowDialog() == System.Windows.Forms.DialogResult.OK) dir.Text = f.SelectedPath;
            }, 30);

            var root = new StackPanel { Margin = new Thickness(14) };
            root.Children.Add(Theme.Row(Theme.Label("输出类型"), type));
            root.Children.Add(Theme.Row(Theme.Label("打印样式"), ctb));
            root.Children.Add(Theme.Row(Theme.Label("打印比例 1:"), sc, new TextBlock { Text = "  纸张=图面/比例", VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.Gray }));
            root.Children.Add(Theme.Row(Theme.Label("周边留白 mm"), mg, new TextBlock { Text = "  正=放大纸张 负=缩比例", VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.Gray }));
            root.Children.Add(Theme.Row(Theme.Label("存储路径"), dir, browse));
            root.Children.Add(Theme.Row(Theme.Label("图框识别"), rect, blk, xr));
            root.Children.Add(Theme.Row(Theme.Label("排序"), sort));
            root.Children.Add(Theme.Row(Theme.Label("文件名前缀"), pre));
            root.Children.Add(Theme.Row(Theme.Label("文件名后缀"), suf));
            root.Children.Add(new TextBlock { Text = "前后缀可填“纸张”或“纸张尺寸”自动替换", Foreground = Brushes.Gray, Margin = new Thickness(90, 0, 0, 6) });
            root.Children.Add(Theme.Row(Theme.Label(""), merge));
            root.Children.Add(Theme.Row(Theme.Label(""), open, lw));
            root.Children.Add(Theme.Row(
                Theme.Button(this, "确定", (s, e) =>
                {
                    o.Type = (OutType)Enum.Parse(typeof(OutType), (string)type.SelectedItem);
                    o.StyleSheet = ctb.Text; o.Scale = Math.Max(1e-9, Theme.Num(sc, o.Scale)); o.Margin = Theme.Num(mg, 0);
                    o.OutDir = dir.Text; o.Prefix = pre.Text; o.Suffix = suf.Text;
                    o.DetectRect = rect.IsChecked == true; o.DetectBlock = blk.IsChecked == true; o.DetectXref = xr.IsChecked == true;
                    o.MergePdf = merge.IsChecked == true; o.OpenAfter = open.IsChecked == true; o.PlotLineweights = lw.IsChecked == true;
                    o.SortMode = sort.SelectedIndex;
                    DialogResult = true;
                }),
                Theme.Button(this, "取消", (s, e) => DialogResult = false)));
            Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        }
    }

    // ------------------------------------------------------------------------
    //  批量打印窗口
    // ------------------------------------------------------------------------
    public class BatchWindow : Window
    {
        public List<Sheet> Result = new List<Sheet>();
        readonly ObservableCollection<Sheet> _items;
        readonly PlotOptions _o;
        readonly DataGrid _grid;
        readonly TextBlock _status;

        public BatchWindow(List<Sheet> sheets, PlotOptions o)
        {
            // 统一主题：自包含主题包（B 打底）+ 宿主字典（A 增强）
            global::DuotabUi.UiKit.MergeTheme(this);
            _o = o; _items = new ObservableCollection<Sheet>(sheets);
            Title = "批量打印到文件（通用型）"; Width = 860; Height = 560; WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = false; FontSize = 12; Theme.Merge(this);
            Dispatcher.UnhandledException += (s, e) => { Trace.Log("UI", e.Exception); e.Handled = true; };

            _grid = new DataGrid
            {
                ItemsSource = _items, AutoGenerateColumns = false, CanUserAddRows = false, SelectionMode = DataGridSelectionMode.Extended,
                HeadersVisibility = DataGridHeadersVisibility.Column, GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
                HorizontalGridLinesBrush = new SolidColorBrush(Color.FromRgb(0xE6, 0xE6, 0xE6)), RowHeight = 24,
                Background = Brushes.White, BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xE0, 0xE0, 0xE0)),
            };
            _grid.Columns.Add(new DataGridTextColumn { Header = "序号", Binding = new Binding("Index"), IsReadOnly = true, Width = 46 });
            _grid.Columns.Add(new DataGridTextColumn { Header = "文件名", Binding = new Binding("FileName"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
            _grid.Columns.Add(new DataGridTextColumn { Header = "纸张", Binding = new Binding("Paper") { Mode = BindingMode.OneWay }, IsReadOnly = true, Width = 70 });
            var scCol = new DataGridTextColumn { Header = "打印比例 ▾", Binding = new Binding("Scale"), Width = 80 };
            _grid.Columns.Add(scCol);
            _grid.Columns.Add(new DataGridTextColumn { Header = "纸张尺寸", Binding = new Binding("PaperSize") { Mode = BindingMode.OneWay }, IsReadOnly = true, Width = 90 });
            _grid.Columns.Add(new DataGridTextColumn { Header = "空间", Binding = new Binding("LayoutName") { Mode = BindingMode.OneWay }, IsReadOnly = true, Width = 70 });
            _grid.Columns.Add(new DataGridTextColumn { Header = "备注", Binding = new Binding("Source") { Mode = BindingMode.OneWay }, IsReadOnly = true, Width = 140 });
            _grid.CellEditEnding += (s, e) => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (e.Row.Item is Sheet sh) RefreshPaper(sh);
                UpdateStatus();
            }));
            // 点击表头「打印比例」统一修改
            _grid.Sorting += (s, e) =>
            {
                if (e.Column == scCol)
                {
                    e.Handled = true;
                    var v = Ask("统一修改打印比例 1:", _items.FirstOrDefault()?.Scale.ToString() ?? "1");
                    if (v != null && double.TryParse(v, out var d) && d > 0)
                    {
                        var target = _grid.SelectedItems.Count > 1 ? _grid.SelectedItems.Cast<Sheet>().ToList() : _items.ToList();
                        foreach (var x in target) { x.Scale = d; RefreshPaper(x); }
                        UpdateStatus();
                    }
                }
            };
            var cm = new ContextMenu();
            cm.SetResourceReference(FrameworkElement.StyleProperty, "ContextMenuStyle");
            cm.Items.Add(Mi("纸张统计", (s, e) => PaperStats()));
            cm.Items.Add(Mi("删除所选", (s, e) => DeleteSel()));
            cm.Items.Add(Mi("修改所选比例…", (s, e) =>
            {
                var v = Ask("所选图纸打印比例 1:", "1");
                if (v != null && double.TryParse(v, out var d) && d > 0)
                    foreach (Sheet x in _grid.SelectedItems) { x.Scale = d; RefreshPaper(x); }
                UpdateStatus();
            }));
            cm.Items.Add(Mi("上移", (s, e) => Move(-1)));
            cm.Items.Add(Mi("下移", (s, e) => Move(1)));
            _grid.ContextMenu = cm;

            _status = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0), Foreground = Brushes.DimGray };

            var bottom = new DockPanel { Margin = new Thickness(0, 8, 0, 0), LastChildFill = false };
            DockPanel.SetDock(_status, Dock.Left); bottom.Children.Add(_status);
            var btns = Theme.Row(
                Theme.Button(this, "设置…", (s, e) =>
                {
                    if (new SettingsWindow(_o) { Owner = this }.ShowDialog() == true)
                    { foreach (var x in _items) RefreshPaper(x); UpdateStatus(); }
                }),
                Theme.Button(this, "删除", (s, e) => DeleteSel()),
                Theme.Button(this, "打印所选", (s, e) => Finish(_grid.SelectedItems.Cast<Sheet>().OrderBy(x => _items.IndexOf(x)).ToList())),
                Theme.Button(this, "全部打印", (s, e) => Finish(_items.ToList()), 90),
                Theme.Button(this, "取消", (s, e) => DialogResult = false));
            DockPanel.SetDock(btns, Dock.Right); bottom.Children.Add(btns);

            var root = new DockPanel { Margin = new Thickness(10) };
            DockPanel.SetDock(bottom, Dock.Bottom);
            root.Children.Add(bottom);
            root.Children.Add(_grid);
            Content = root;
            UpdateStatus();
        }

        static MenuItem Mi(string h, RoutedEventHandler c)
        {
            var m = new MenuItem { Header = h }; m.SetResourceReference(FrameworkElement.StyleProperty, "MenuItemStyle"); m.Click += c; return m;
        }

        void RefreshPaper(Sheet s)
        {
            Plotter.MatchMedia(Plotter.Device(_o.Type), s.W, s.H, out var lbl);
            s.Paper = lbl;
        }

        void DeleteSel()
        {
            foreach (var x in _grid.SelectedItems.Cast<Sheet>().ToList()) _items.Remove(x);
            Renumber();
        }
        void Move(int d)
        {
            if (!(_grid.SelectedItem is Sheet s)) return;
            int i = _items.IndexOf(s), j = i + d;
            if (j < 0 || j >= _items.Count) return;
            _items.Move(i, j); Renumber(); _grid.SelectedItem = s;
        }
        void Renumber() { for (int i = 0; i < _items.Count; i++) _items[i].Index = i + 1; _grid.Items.Refresh(); UpdateStatus(); }

        void UpdateStatus() =>
            _status.Text = $"共 {_items.Count} 张  输出：{_o.Type}{(_o.MergePdf && _o.Type == OutType.PDF ? "（合并）" : "")}  → {_o.OutDir}";

        void PaperStats()
        {
            var g = _items.GroupBy(x => x.Paper).OrderBy(x => x.Key)
                .Select(x => $"{x.Key,-12}{x.Count()} 张");
            double area = _items.Sum(x => x.W * x.H) / 1e6;
            MessageBox.Show(this, string.Join("\n", g) + $"\n\n合计 {_items.Count} 张，折合面积 {area:F2} ㎡，约 {area / 0.5:F2} 张 A1",
                "纸张统计");
        }

        void Finish(List<Sheet> list)
        {
            if (list.Count == 0) { MessageBox.Show(this, "没有要打印的图纸。"); return; }
            Result = list; DialogResult = true;
        }

        string Ask(string prompt, string def)
        {
            var w = new Window { Title = "输入", Width = 300, Height = 140, Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false };
            Theme.Merge(w);
            var t = Theme.Text(def, 150);
            string res = null;
            var p = new StackPanel { Margin = new Thickness(12) };
            p.Children.Add(Theme.Row(Theme.Label(prompt, 120), t));
            p.Children.Add(Theme.Row(Theme.Button(w, "确定", (s, e) => { res = t.Text; w.DialogResult = true; }), Theme.Button(w, "取消", (s, e) => w.DialogResult = false)));
            w.Content = p;
            w.Loaded += (s, e) => { t.Focus(); t.SelectAll(); };
            return w.ShowDialog() == true ? res : null;
        }
    }
}
