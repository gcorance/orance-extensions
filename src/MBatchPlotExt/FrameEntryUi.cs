// ============================================================================
//  MBatchPlotExt —— 图框信息录入（WPF）+ 插件入口菜单
//  · FrameEntryWindow：左侧已录图框列表，右侧编辑块名/等级/命名规则/信息框/
//    打印范围；新建/删除/导入/导出/复制信息。需要在图上点取时窗口关闭并返回
//    请求（Req），由命令回调执行点取后重新打开窗口（规范 4：UI 不直接取点）。
//  · EntryMenu：插件页头部菜单与图标点击弹出的功能菜单（各命令入口）。
// ============================================================================

using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace MBatchPlotExt
{
    public enum PickKind { None, NewFrame, Box, Range, Copy }

    public class FrameEntryWindow : Window
    {
        public PickKind Req = PickKind.None;
        public string ReqKey;          // Box：A..F；Copy：源块名
        public FrameDef Selected;
        readonly FrameLib _lib;
        readonly ListBox _list = new ListBox { Width = 190 };
        readonly TextBox _name, _level, _rule;
        readonly TextBlock[] _boxTxt = new TextBlock[6];
        readonly CheckBox _hasRange;
        readonly TextBlock _rangeTxt = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Width = 250 };
        readonly ComboBox _copySrc = new ComboBox { Width = 150, Height = 24 };
        readonly StackPanel _edit;
        bool _loading;

        public FrameEntryWindow(FrameLib lib, FrameDef sel)
        {
            // 统一主题：自包含主题包（B 打底）+ 宿主字典（A 增强）
            global::DuotabUi.UiKit.MergeTheme(this);
            _lib = lib;
            Title = "图框信息录入"; Width = 720; Height = 520;
            WindowStartupLocation = WindowStartupLocation.CenterScreen; ShowInTaskbar = false; FontSize = 12;
            ResizeMode = ResizeMode.CanResize; Background = new SolidColorBrush(Color.FromRgb(0xFA, 0xFA, 0xFA));
            Theme.Merge(this);
            Dispatcher.UnhandledException += (s, e) => { Trace.Log("UI 异常", e.Exception); e.Handled = true; };

            var root = new DockPanel { Margin = new Thickness(10) };
            // 底部按钮
            var bottom = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
            DockPanel.SetDock(bottom, Dock.Bottom);
            var left = Theme.Row(
                Theme.Button(this, "导入…", (s, e) => Import()),
                Theme.Button(this, "导出…", (s, e) => Export()));
            var right = Theme.Row(
                Theme.Button(this, "确定", (s, e) => { Apply(); DialogResult = true; }),
                Theme.Button(this, "取消", (s, e) => { DialogResult = false; }));
            DockPanel.SetDock(right, Dock.Right);
            bottom.Children.Add(right); bottom.Children.Add(left);
            root.Children.Add(bottom);

            // 左：列表 + 新建/删除
            var lp = new DockPanel { Margin = new Thickness(0, 0, 10, 0) };
            DockPanel.SetDock(lp, Dock.Left);
            var lb = Theme.Row(
                Theme.Button(this, "新建(选图块)", (s, e) => Request(PickKind.NewFrame, null), 100),
                Theme.Button(this, "删除", (s, e) => Delete(), 60));
            DockPanel.SetDock(lb, Dock.Bottom);
            lp.Children.Add(lb);
            var lt = new TextBlock { Text = "已录入图框", Margin = new Thickness(0, 0, 0, 4) };
            DockPanel.SetDock(lt, Dock.Top); lp.Children.Add(lt);
            _list.SelectionChanged += (s, e) => { if (_loading) return; Apply(); Selected = _list.SelectedIndex >= 0 ? _lib.Frames[_list.SelectedIndex] : null; Load(); };
            lp.Children.Add(_list);
            root.Children.Add(lp);

            // 右：编辑区
            _edit = new StackPanel();
            _name = Theme.Text("", 250); _name.IsReadOnly = true;
            _level = Theme.Text("1", 60);
            _rule = Theme.Text("", 250);
            _edit.Children.Add(Theme.Row(Theme.Label("图框块名"), _name));
            _edit.Children.Add(Theme.Row(Theme.Label("排序优先等级"), _level, new TextBlock { Text = "  数字小的排在前面", Foreground = Brushes.Gray, VerticalAlignment = VerticalAlignment.Center }));
            _edit.Children.Add(Theme.Row(Theme.Label("文件命名规则"), _rule));
            _edit.Children.Add(new TextBlock
            {
                Text = "A图号 B版次 C图名 D日期 E信息1 F信息2 T图幅；字母本身连写两次，如 AA 表示 A。",
                Foreground = Brushes.Gray, Margin = new Thickness(90, 0, 0, 6), TextWrapping = TextWrapping.Wrap,
            });
            var gb = new GroupBox { Header = "信息范围（块定义坐标）", Margin = new Thickness(0, 4, 0, 4) };
            var gp = new StackPanel { Margin = new Thickness(4) };
            for (int i = 0; i < 6; i++)
            {
                string k = FrameTool.Keys[i];
                _boxTxt[i] = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Width = 250 };
                gp.Children.Add(Theme.Row(Theme.Label($"{FrameTool.KeyNames[i]}({k})", 70), _boxTxt[i],
                    Theme.Button(this, "点取", (s, e) => Request(PickKind.Box, k), 56),
                    Theme.Button(this, "清除", (s, e) => { Selected?.Boxes.RemoveAll(b => b.Key == k); Load(); }, 56)));
            }
            gb.Content = gp; _edit.Children.Add(gb);
            _hasRange = Theme.Check("调整打印范围", false);
            _hasRange.Click += (s, e) => { if (Selected != null) Selected.HasRange = _hasRange.IsChecked == true && Selected.RX2 > Selected.RX1; Load(); };
            _edit.Children.Add(Theme.Row(_hasRange, _rangeTxt, Theme.Button(this, "点取", (s, e) => Request(PickKind.Range, null), 56)));
            Theme.Cb(_copySrc);
            _edit.Children.Add(Theme.Row(Theme.Label("从已录图框复制"), _copySrc,
                Theme.Button(this, "复制信息", (s, e) =>
                {
                    if (_copySrc.SelectedItem is string src) Request(PickKind.Copy, src);
                }, 80),
                new TextBlock { Text = " 以右下角为基准", Foreground = Brushes.Gray, VerticalAlignment = VerticalAlignment.Center }));
            root.Children.Add(new ScrollViewer { Content = _edit, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

            Content = root;
            Selected = sel ?? _lib.Frames.FirstOrDefault();
            RefreshList();
        }

        void RefreshList()
        {
            _loading = true;
            _list.Items.Clear();
            foreach (var f in _lib.Frames) _list.Items.Add($"{f.BlockName}  (等级{f.SortLevel})");
            _list.SelectedIndex = Selected == null ? -1 : _lib.Frames.IndexOf(Selected);
            _loading = false;
            Load();
        }

        static string Fmt(double a, double b, double c, double d) => $"({a:0.##}, {b:0.##}) - ({c:0.##}, {d:0.##})";

        void Load()
        {
            _loading = true;
            var f = Selected;
            _edit.IsEnabled = f != null;
            _edit.Opacity = f != null ? 1 : 0.5;
            _name.Text = f?.BlockName ?? "";
            _level.Text = (f?.SortLevel ?? 1).ToString();
            _rule.Text = f?.NameRule ?? "";
            for (int i = 0; i < 6; i++)
            {
                var b = f?.Boxes.FirstOrDefault(x => x.Key == FrameTool.Keys[i]);
                _boxTxt[i].Text = b == null ? "未设置" : Fmt(b.X1, b.Y1, b.X2, b.Y2);
                _boxTxt[i].Foreground = b == null ? Brushes.Gray : Brushes.Black;
            }
            _hasRange.IsChecked = f?.HasRange == true;
            _rangeTxt.Text = f != null && f.RX2 > f.RX1 ? Fmt(f.RX1, f.RY1, f.RX2, f.RY2) : "未设置（按图框外轮廓）";
            _copySrc.Items.Clear();
            foreach (var x in _lib.Frames.Where(x => x != f)) _copySrc.Items.Add(x.BlockName);
            if (_copySrc.Items.Count > 0) _copySrc.SelectedIndex = 0;
            _loading = false;
        }

        /// <summary>把编辑区的值写回当前图框。</summary>
        void Apply()
        {
            var f = Selected; if (f == null) return;
            if (int.TryParse(_level.Text.Trim(), out var lv) && lv >= 0) f.SortLevel = lv;
            if (_rule.Text.Trim().Length > 0) f.NameRule = _rule.Text.Trim();
        }

        void Request(PickKind k, string key)
        {
            if (k != PickKind.NewFrame && Selected == null) return;
            Apply(); Req = k; ReqKey = key; DialogResult = true;
        }

        void Delete()
        {
            if (Selected == null) return;
            if (MessageBox.Show(this, $"删除图框 {Selected.BlockName}？", "图框信息录入", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
            int i = _lib.Frames.IndexOf(Selected);
            _lib.Frames.Remove(Selected);
            Selected = _lib.Frames.Count == 0 ? null : _lib.Frames[Math.Min(i, _lib.Frames.Count - 1)];
            RefreshList();
        }

        void Import()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "图框信息|*.xml" };
            if (dlg.ShowDialog(this) != true) return;
            var im = FrameLib.Load(dlg.FileName);
            if (im == null) { MessageBox.Show(this, "文件格式不正确。"); return; }
            Apply();
            foreach (var f in im.Frames) { var old = _lib.Find(f.BlockName); if (old != null) _lib.Frames.Remove(old); _lib.Frames.Add(f); }
            Selected = im.Frames.LastOrDefault() ?? Selected;
            RefreshList();
            MessageBox.Show(this, $"导入 {im.Frames.Count} 个图框。");
        }

        void Export()
        {
            Apply();
            var dlg = new Microsoft.Win32.SaveFileDialog { Filter = "图框信息|*.xml", FileName = "图框信息.xml" };
            if (dlg.ShowDialog(this) == true) { _lib.Save(dlg.FileName); MessageBox.Show(this, "已导出。"); }
        }
    }

    internal static class FrameEntry
    {
        static ObjectId _refId = ObjectId.Null;   // 最近一次选中的图框实例（取点坐标变换用）

        /// <summary>命令上下文：循环显示录入窗口，按请求在图上点取。</summary>
        public static void Run(Editor ed)
        {
            var lib = FrameLib.Inst;
            FrameDef sel = null;
            while (true)
            {
                var w = new FrameEntryWindow(lib, sel);
                bool ok = AcApp.ShowModalWindow(w) == true;
                sel = w.Selected;
                if (!ok) { FrameLib.Reset(); return; }          // 取消：放弃未保存修改
                if (w.Req == PickKind.None)
                {
                    lib.Save();
                    foreach (var f in lib.Frames)
                        foreach (var ch in FrameTool.RuleKeys(f.NameRule))
                            if (ch != "T" && !f.Boxes.Any(b => b.Key == ch))
                                ed.WriteMessage($"\n注意：图框 {f.BlockName} 的命名规则包含 {ch}，但未点取其范围。");
                    ed.WriteMessage($"\n图框信息已保存（{lib.Frames.Count} 个）。");
                    return;
                }
                try { sel = Pick(ed, lib, sel, w.Req, w.ReqKey) ?? sel; }
                catch (Exception ex) { Trace.Log("FrameEntry.Pick", ex); ed.WriteMessage("\n出错：" + ex.Message); }
            }
        }

        static FrameDef Pick(Editor ed, FrameLib lib, FrameDef sel, PickKind k, string key)
        {
            var db = ed.Document.Database;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                if (k == PickKind.NewFrame)
                {
                    var br = SelectBlock(ed, tr, "\n选择图框图块:");
                    if (br == null) return null;
                    string name = FrameTool.EffName(tr, br);
                    var def = lib.Find(name);
                    if (def == null) { def = new FrameDef { BlockName = name }; lib.Frames.Add(def); }
                    else ed.WriteMessage($"\n图框 {name} 已录入，已定位到该图框。");
                    tr.Commit(); return def;
                }
                if (sel == null) return null;
                if (k == PickKind.Copy)
                {
                    var src = lib.Find(key); if (src == null) return null;
                    var dst = FrameTool.FindBtr(tr, db, sel.BlockName);
                    var sb = FrameTool.FindBtr(tr, db, src.BlockName);
                    if (dst == null || sb == null) { ed.WriteMessage("\n当前图纸中找不到两个图框的块定义，无法复制。"); return null; }
                    var e2 = FrameTool.LocalExt(tr, dst); var se = FrameTool.LocalExt(tr, sb);
                    double dx = e2.MaxPoint.X - se.MaxPoint.X, dy = e2.MinPoint.Y - se.MinPoint.Y;
                    sel.NameRule = src.NameRule; sel.SortLevel = src.SortLevel;
                    sel.Boxes = src.Boxes.Select(b => new FieldBox { Key = b.Key, X1 = b.X1 + dx, X2 = b.X2 + dx, Y1 = b.Y1 + dy, Y2 = b.Y2 + dy }).ToList();
                    ed.WriteMessage("\n已复制命名规则、等级与信息框。");
                    tr.Commit(); return sel;
                }
                // 取得该图框的一个实例做坐标变换
                BlockReference r = null;
                if (!_refId.IsNull && _refId.IsValid && !_refId.IsErased && _refId.Database == db
                    && tr.GetObject(_refId, OpenMode.ForRead) is BlockReference rb && FrameTool.EffName(tr, rb) == sel.BlockName)
                    r = rb;
                while (r == null)
                {
                    var b = SelectBlock(ed, tr, $"\n选择图框 {sel.BlockName} 的一个实例:");
                    if (b == null) return null;
                    if (FrameTool.EffName(tr, b) == sel.BlockName) r = b;
                    else ed.WriteMessage("\n不是该图框。");
                }
                var inv = r.BlockTransform.Inverse();
                string what = k == PickKind.Range ? "打印范围" : FrameTool.KeyNames[Array.IndexOf(FrameTool.Keys, key)] + "范围";
                var p1 = ed.GetPoint($"\n点取{what}第一点:");
                if (p1.Status != PromptStatus.OK) return null;
                var p2 = ed.GetCorner("\n对角点:", p1.Value);
                if (p2.Status != PromptStatus.OK) return null;
                Point3d a = p1.Value.TransformBy(ed.CurrentUserCoordinateSystem).TransformBy(inv);
                Point3d c = p2.Value.TransformBy(ed.CurrentUserCoordinateSystem).TransformBy(inv);
                double x1 = Math.Min(a.X, c.X), y1 = Math.Min(a.Y, c.Y), x2 = Math.Max(a.X, c.X), y2 = Math.Max(a.Y, c.Y);
                if (k == PickKind.Range) { sel.HasRange = true; sel.RX1 = x1; sel.RY1 = y1; sel.RX2 = x2; sel.RY2 = y2; }
                else
                {
                    sel.Boxes.RemoveAll(x => x.Key == key);
                    sel.Boxes.Add(new FieldBox { Key = key, X1 = x1, Y1 = y1, X2 = x2, Y2 = y2 });
                    sel.Boxes = sel.Boxes.OrderBy(x => x.Key).ToList();
                }
                tr.Commit(); return sel;
            }
        }

        static BlockReference SelectBlock(Editor ed, Transaction tr, string msg)
        {
            var eo = new PromptEntityOptions(msg);
            eo.SetRejectMessage("\n必须是图块。"); eo.AddAllowedClass(typeof(BlockReference), false);
            var er = ed.GetEntity(eo);
            if (er.Status != PromptStatus.OK) return null;
            _refId = er.ObjectId;
            return (BlockReference)tr.GetObject(er.ObjectId, OpenMode.ForRead);
        }
    }

    /// <summary>插件入口：功能菜单（插件页头部、图标点击共用）。</summary>
    internal static class EntryMenu
    {
        public static readonly (string text, string cmd)[] Items =
        {
            ("单张打印到文件", "MBPONE"),
            ("批量打印到文件（自动识别）", "MBPBATCH"),
            ("批量打印到文件（图框型）", "MBPFBATCH"),
            ("图框信息录入", "MBPFRAME"),
            (null, null),
            ("打印设置…", "#SET"),
        };

        public static ContextMenu Build(FrameworkElement host)
        {
            var cm = new ContextMenu();
            try { cm.SetResourceReference(FrameworkElement.StyleProperty, "ContextMenuStyle"); } catch { }
            foreach (var (text, cmd) in Items)
            {
                if (text == null) { var sp = new Separator(); sp.SetResourceReference(FrameworkElement.StyleProperty, "SeparatorStyle"); cm.Items.Add(sp); continue; }
                var mi = new MenuItem { Header = text };
                if (cmd != "#SET") mi.InputGestureText = cmd;
                mi.SetResourceReference(FrameworkElement.StyleProperty, "MenuItemStyle");
                string c = cmd;
                mi.Click += (s, e) =>
                {
                    try
                    {
                        if (c == "#SET") MBatchPlotClass.OpenSettings();
                        else Class.CommandClick.SendCommand(c, true);
                    }
                    catch (Exception ex) { Trace.Log("菜单 " + c, ex); }
                };
                cm.Items.Add(mi);
            }
            if (host != null) Theme.Merge(cm);
            return cm;
        }

        /// <summary>在鼠标处弹出功能菜单。</summary>
        public static void Popup()
        {
            try
            {
                var cm = Build(null);
                Theme.Merge(cm);
                cm.Placement = PlacementMode.MousePoint;
                cm.IsOpen = true;
            }
            catch (Exception ex) { Trace.Log("弹出菜单", ex); }
        }

        /// <summary>插件页头部：名称 + 点击展开功能菜单。</summary>
        public static UserControl Header(MBatchPlotClass ext)
        {
            var uc = new UserControl();
            Theme.Merge(uc);
            var mi = new MenuItem { Header = ext.Name + "  ▸", HorizontalContentAlignment = HorizontalAlignment.Stretch };
            try { mi.SetResourceReference(FrameworkElement.StyleProperty, "MenuItemStyle"); } catch { }
            mi.Icon = new TextBlock { Text = ext.IconText, FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
            mi.Click += (s, e) =>
            {
                var cm = Build(uc);
                cm.PlacementTarget = mi; cm.Placement = PlacementMode.Right; cm.IsOpen = true;
            };
            uc.Content = new Grid { Children = { mi } };
            return uc;
        }
    }
}
