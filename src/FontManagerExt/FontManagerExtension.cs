// ============================================================================
//  FontManagerExt —— AutoCAD Duotab 扩展：字体管理（移植 LISP EA:Font-Management）
//  命令：FONTMGR（显示面板） / FONTMGREXEC（命令上下文执行转换/STYLE/DDIM）
//  链路：面板只收集 → static Pending → CommandClick.SendCommand → 命令回调执行
// ============================================================================

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Internal;
using Autodesk.AutoCAD.Runtime;
using Class;
using Duotab.Class;
using Duotab.DocumentTab;
using Duotab.FucPackage;
using Duotab.ViewModel;
using Application = Autodesk.AutoCAD.ApplicationServices.Application;
using Exception = System.Exception;

namespace FontManagerExt
{
    internal static class Trace
    {
        private static readonly string P =
            System.IO.Path.Combine(System.IO.Path.GetTempPath(), "FontManagerExt_trace.log");
        public static void Log(string msg, Exception ex = null)
        {
            try
            {
                System.IO.File.AppendAllText(P, $"{DateTime.Now:HH:mm:ss.fff}  {msg}" +
                    (ex != null ? $"\n    {ex}" : "") + "\n", System.Text.Encoding.UTF8);
            }
            catch { }
        }
    }

    public enum PendingKind { Convert, StyleCmd, DimCmd }

    public class PendingRequest
    {
        public PendingKind Kind;
        public List<string> Styles = new List<string>();
        public List<string> DimStyles = new List<string>();
        public bool IgnoreDim = true;
        public string Target;
    }

    public class ListItem
    {
        public string Name { get; set; }
        public string Display { get; set; }
        public string Ref { get; set; }   // 标注样式引用的文字样式
    }

    public class PanelData
    {
        public List<ListItem> Styles = new List<ListItem>();
        public List<ListItem> Dims = new List<ListItem>();
        public string Current;
    }

    public class FontManagerClass : IDTExtension, INotifyPropertyChanged
    {
        private static int _live;
        private static FontManagerClass _current;
        private static FontManagerWindow _win;
        public static PendingRequest Pending;

        internal const string ShowCommand = "FONTMGR";
        internal const string ExecCommand = "FONTMGREXEC";

        private static void ShowCmd() { try { _current?.ShowPanel(); } catch (Exception ex) { Trace.Log("ShowCmd", ex); } }
        private static void ExecCmd() { try { _current?.RunPending(); } catch (Exception ex) { Trace.Log("ExecCmd", ex); } }

        public string Guid => "B3E7A1D4-6C2F-4E98-A015-7F3D9C4E2A61";
        public Version LimitedVersion => new Version("4.0.0.0");
        public Version Version => new Version("1.0.0.0");
        public string Name => "字体管理";
        public string Description => "合并/转换文字样式（移植 EA:Font-Management）";
        public string Author => "OranceTools 移植";
        public string Copyright => "Ⓒ2026";
        public string Url => "";
        public UserControl HeaderView => null;
        public UserControl SettingView => new FontSettingsView();

        /// <summary>设置页「应用」：即时重注册别名（空 = 注销）。</summary>
        internal static void ApplyAlias(string alias) => AliasCommand.Register(alias, ShowCmd);

        public RelayCommand Command => new RelayCommand((Action)delegate
        {
            try
            {
                var dw = DocumentTab.DocWindow;
                if (dw != null)
                    foreach (var p in XamlTreeHelper.GetChildren<System.Windows.Controls.Primitives.Popup>(dw, "")
                             .Where(p => p.Name == "ExtensionListPop"))
                        p.IsOpen = false;
                CommandClick.SendCommand(ShowCommand, true);
            }
            catch (Exception ex) { Trace.Log("Command", ex); }
        });

        public ImageSource Icon => IconFactory.Create();
        public DrawingGroup IconDrawing => IconFactory.Drawing;
        private bool _isEnabled = true;
        public bool IsEnabled { get => _isEnabled; set { _isEnabled = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsEnabled))); } }
        // 宿主模板把 IconText 叠画在 16×16 图标上（IconText 图标字体样式），非空会盖住矢量图标 → 必须为空
        public string IconText { get; set; } = "";
        public string DxtFilePath { get; set; }
        public string Date { get; set; } = "2026/11/25";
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
        public event PropertyChangedEventHandler PropertyChanged;

        public FontManagerClass()
        {
            _live++; _current = this;
            Trace.Log("ctor");
            try
            {
                if (DocumentTab.DocWindow != null) DocumentTab.DocWindow.Dispatcher.Invoke(Initial);
                else Initial();
            }
            catch (Exception ex) { Trace.Log("ctor", ex); }
        }

        private void Initial()
        {
            try
            {
                try { Utils.RemoveCommand("Duotab", ShowCommand); } catch { }
                try { Utils.RemoveCommand("Duotab", ExecCommand); } catch { }
                Utils.AddCommand("Duotab", ShowCommand, ShowCommand, (CommandFlags)0, new CommandCallback(ShowCmd));
                Utils.AddCommand("Duotab", ExecCommand, ExecCommand, (CommandFlags)0, new CommandCallback(ExecCmd));
                AliasCommand.Register(AliasCommand.Load(), ShowCmd);
                Trace.Log("命令注册完成");
            }
            catch (Exception ex) { Trace.Log("Initial", ex); }
        }

        public void Dispose()
        {
            _live--;
            Trace.Log($"Dispose _live={_live}");
            if (_live <= 0)
            {
                AliasCommand.Unregister();
                try { Utils.RemoveCommand("Duotab", ShowCommand); } catch { }
                try { Utils.RemoveCommand("Duotab", ExecCommand); } catch { }
                _current = null;
                var w = _win; _win = null;
                try { w?.Dispatcher.Invoke(() => w.Close()); } catch { }
            }
        }

        // ---------------- 面板（命令上下文中读表，再显示 WPF） ----------------
        private void ShowPanel()
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            PanelData data;
            using (doc.LockDocument()) data = FontEngine.Collect(doc.Database);
            void Show()
            {
                try
                {
                    var old = _win; _win = null;
                    try { old?.Close(); } catch { }
                    _win = new FontManagerWindow(data);
                    _win.Closed += (s, e) => { if (_win == s) _win = null; };
                    _win.Show();
                    _win.Activate();
                }
                catch (Exception ex) { Trace.Log("Show", ex); }
            }
            if (DocumentTab.DocWindow != null)
                DocumentTab.DocWindow.Dispatcher.BeginInvoke((Action)Show, System.Windows.Threading.DispatcherPriority.Background);
            else Show();
        }

        internal static void Submit(PendingRequest req)
        {
            Pending = req;
            try { CommandClick.SendCommand(ExecCommand, true); }
            catch (Exception ex) { Trace.Log("SendCommand", ex); }
        }

        // ---------------- 命令上下文执行 ----------------
        private void RunPending()
        {
            var req = Pending; Pending = null;
            if (req == null) return;
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            try
            {
                if (req.Kind == PendingKind.StyleCmd || req.Kind == PendingKind.DimCmd)
                {
                    // 打开对话框命令，结束后自动重开面板（刷新列表）
                    string c = req.Kind == PendingKind.StyleCmd ? "_.STYLE" : "_.DDIM";
                    doc.SendStringToExecute(c + "\n" + ShowCommand + "\n", true, false, false);
                    return;
                }
                doc.Editor.WriteMessage("\n请稍候, 处理进行中....");
                var sw = Stopwatch.StartNew();
                string msg;
                using (doc.LockDocument()) msg = FontEngine.Convert(doc, req);
                sw.Stop();
                doc.Editor.WriteMessage(msg + $"  耗时(secs): {sw.Elapsed.TotalSeconds:0.###}\n");
                try { doc.Editor.Regen(); } catch { }
            }
            catch (Exception ex)
            {
                Trace.Log("RunPending", ex);
                try { doc.Editor.WriteMessage("\n字体管理执行失败：" + ex.Message); } catch { }
            }
        }
    }

    // ========================================================================
    //  引擎
    // ========================================================================
    internal static class FontEngine
    {
        private static string StripShx(string f)
        {
            f = f ?? "";
            return f.EndsWith(".shx", StringComparison.OrdinalIgnoreCase) ? f.Substring(0, f.Length - 4) : f;
        }

        public static PanelData Collect(Database db)
        {
            var d = new PanelData();
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var st = (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForRead);
                foreach (ObjectId id in st)
                {
                    var r = (TextStyleTableRecord)tr.GetObject(id, OpenMode.ForRead);
                    if (string.IsNullOrEmpty(r.Name) || r.IsShapeFile) continue;
                    string e = StripShx(r.FileName), b = StripShx(r.BigFontFileName);
                    d.Styles.Add(new ListItem { Name = r.Name, Display = b != "" ? $"{r.Name}[{e},{b}]" : $"{r.Name}[{e}]" });
                }
                var ds = (DimStyleTable)tr.GetObject(db.DimStyleTableId, OpenMode.ForRead);
                foreach (ObjectId id in ds)
                {
                    var r = (DimStyleTableRecord)tr.GetObject(id, OpenMode.ForRead);
                    string tn = "";
                    try { if (!r.Dimtxsty.IsNull) tn = ((TextStyleTableRecord)tr.GetObject(r.Dimtxsty, OpenMode.ForRead)).Name; } catch { }
                    d.Dims.Add(new ListItem { Name = r.Name, Ref = tn, Display = $"{r.Name}[{tn}]" });
                }
                try { d.Current = ((TextStyleTableRecord)tr.GetObject(db.Textstyle, OpenMode.ForRead)).Name; } catch { }
                tr.Commit();
            }
            var cmp = StringComparer.CurrentCultureIgnoreCase;
            d.Styles.Sort((a, b) => cmp.Compare(a.Name, b.Name));
            d.Dims.Sort((a, b) => cmp.Compare(a.Name, b.Name));
            return d;
        }

        public static string Convert(Document doc, PendingRequest req)
        {
            var db = doc.Database;
            var srcSet = new HashSet<string>(req.Styles.Where(s => !s.Equals(req.Target, StringComparison.OrdinalIgnoreCase)),
                                             StringComparer.OrdinalIgnoreCase);
            bool hasStyles = req.Styles.Count > 0;
            if (!hasStyles && req.DimStyles.Count == 0) return "\n未选择任何样式。";
            int nText = 0, nDimSt = 0, nDel = 0;
            ObjectId target;

            using (var tr = db.TransactionManager.StartTransaction())
            {
                var stt = (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForRead);
                if (string.IsNullOrEmpty(req.Target) || !stt.Has(req.Target)) return "\n目标样式不存在。";
                target = stt[req.Target];
                var srcIds = new HashSet<ObjectId>();
                foreach (var n in srcSet) if (stt.Has(n)) srcIds.Add(stt[n]);

                var changedDimStyles = new HashSet<ObjectId>();
                var dst = (DimStyleTable)tr.GetObject(db.DimStyleTableId, OpenMode.ForRead);

                if (hasStyles)
                {
                    // 1. 解锁全部图层
                    var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                    foreach (ObjectId id in lt)
                    {
                        var l = (LayerTableRecord)tr.GetObject(id, OpenMode.ForRead);
                        if (l.IsLocked) { l.UpgradeOpen(); l.IsLocked = false; }
                    }
                    // 2. 遍历所有块表记录（模型/图纸/块定义）
                    var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                    foreach (ObjectId bid in bt)
                    {
                        var btr = (BlockTableRecord)tr.GetObject(bid, OpenMode.ForRead);
                        if (btr.IsFromExternalReference || btr.IsDependent) continue;
                        foreach (ObjectId eid in btr)
                        {
                            Entity ent;
                            try { ent = tr.GetObject(eid, OpenMode.ForRead) as Entity; } catch { continue; }
                            if (ent == null || ent.IsErased) continue;
                            try { nText += Fix(tr, ent, srcIds, srcSet, target, req.Target, btr.IsLayout); }
                            catch (Exception ex) { Trace.Log("Fix " + ent.GetType().Name, ex); }
                        }
                    }
                }

                // 3. 标注样式
                var dimTargets = new List<ObjectId>();
                if (hasStyles)
                {
                    if (!req.IgnoreDim)
                    {
                        if (req.DimStyles.Count > 0) { foreach (var n in req.DimStyles) if (dst.Has(n)) dimTargets.Add(dst[n]); }
                        else foreach (ObjectId id in dst)
                            {
                                var r = (DimStyleTableRecord)tr.GetObject(id, OpenMode.ForRead);
                                if (srcIds.Contains(r.Dimtxsty)) dimTargets.Add(id);
                            }
                    }
                }
                else foreach (var n in req.DimStyles) if (dst.Has(n)) dimTargets.Add(dst[n]);

                foreach (var id in dimTargets)
                {
                    var r = (DimStyleTableRecord)tr.GetObject(id, OpenMode.ForWrite);
                    if (r.Dimtxsty != target) { r.Dimtxsty = target; nDimSt++; }
                    changedDimStyles.Add(id);
                }
                if (changedDimStyles.Contains(db.Dimstyle))
                {
                    try { db.Dimtxsty = target; } catch { }
                }
                // 更新引用这些标注样式的标注
                if (changedDimStyles.Count > 0)
                {
                    var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                    foreach (ObjectId bid in bt)
                    {
                        var btr = (BlockTableRecord)tr.GetObject(bid, OpenMode.ForRead);
                        foreach (ObjectId eid in btr)
                        {
                            if (!eid.ObjectClass.IsDerivedFrom(RXObject.GetClass(typeof(Dimension)))) continue;
                            try
                            {
                                var dm = (Dimension)tr.GetObject(eid, OpenMode.ForRead);
                                if (!changedDimStyles.Contains(dm.DimensionStyle)) continue;
                                var layer = (LayerTableRecord)tr.GetObject(dm.LayerId, OpenMode.ForRead);
                                if (layer.IsLocked) { layer.UpgradeOpen(); layer.IsLocked = false; }
                                dm.UpgradeOpen();
                                dm.DimensionStyle = dm.DimensionStyle;
                                dm.RecomputeDimensionBlock(true);
                            }
                            catch (Exception ex) { Trace.Log("UpdateDim", ex); }
                        }
                    }
                }
                tr.Commit();
            }

            // 4. 删除源文字样式（失败忽略），TEXTSTYLE 设目标
            if (hasStyles)
            {
                try { db.Textstyle = target; } catch { }
                foreach (var n in srcSet)
                {
                    try
                    {
                        using (var tr = db.TransactionManager.StartTransaction())
                        {
                            var stt = (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForRead);
                            if (!stt.Has(n)) continue;
                            var id = stt[n];
                            var col = new ObjectIdCollection { id };
                            db.Purge(col);
                            if (col.Count == 0) continue;
                            tr.GetObject(id, OpenMode.ForWrite).Erase();
                            tr.Commit();
                            nDel++;
                        }
                    }
                    catch (Exception ex) { Trace.Log("Delete style " + n, ex); }
                }
            }
            return $"\n成功转换至 {req.Target} 字体：对象 {nText} 个，标注样式 {nDimSt} 个，删除样式 {nDel} 个。";
        }

        /// <summary>改单个实体（含删空文字），返回修改数。</summary>
        private static int Fix(Transaction tr, Entity ent, HashSet<ObjectId> src, HashSet<string> srcNames,
                               ObjectId target, string targetName, bool inLayout)
        {
            switch (ent)
            {
                case AttributeDefinition ad:
                    if (src.Contains(ad.TextStyleId)) { ad.UpgradeOpen(); ad.TextStyleId = target; return 1; }
                    return 0;
                case DBText t:
                    if (inLayout && string.IsNullOrEmpty(t.TextString)) { t.UpgradeOpen(); t.Erase(); return 0; }
                    if (src.Contains(t.TextStyleId)) { t.UpgradeOpen(); t.TextStyleId = target; return 1; }
                    return 0;
                case MText m:
                    if (inLayout && string.IsNullOrEmpty(m.Contents)) { m.UpgradeOpen(); m.Erase(); return 0; }
                    if (src.Contains(m.TextStyleId)) { m.UpgradeOpen(); m.TextStyleId = target; return 1; }
                    return 0;
                case BlockReference br:
                    {
                        int n = 0;
                        foreach (ObjectId aid in br.AttributeCollection)
                        {
                            var ar = tr.GetObject(aid, OpenMode.ForRead) as AttributeReference;
                            if (ar != null && src.Contains(ar.TextStyleId)) { ar.UpgradeOpen(); ar.TextStyleId = target; n++; }
                        }
                        return n;
                    }
                case Dimension d:
                    if (src.Contains(d.TextStyleId)) { d.UpgradeOpen(); d.TextStyleId = target; return 1; }
                    return 0;
                case MLeader ml:
                    if (src.Contains(ml.TextStyleId)) { ml.UpgradeOpen(); ml.TextStyleId = target; return 1; }
                    return 0;
                default:
                    return FixCustom(ent, srcNames, targetName);
            }
        }

        /// <summary>天正等自定义对象：COM TextStyle / FontStyle 动态属性 try。</summary>
        private static int FixCustom(Entity ent, HashSet<string> srcNames, string targetName)
        {
            string dxf;
            try { dxf = ent.GetRXClass().DxfName ?? ""; } catch { return 0; }
            if (!dxf.StartsWith("TCH", StringComparison.OrdinalIgnoreCase) &&
                !dxf.StartsWith("TDB", StringComparison.OrdinalIgnoreCase)) return 0;
            object com;
            try { com = ent.AcadObject; } catch { return 0; }
            if (com == null) return 0;
            foreach (var prop in new[] { "TextStyle", "FontStyle" })
            {
                try
                {
                    var v = com.GetType().InvokeMember(prop, BindingFlags.GetProperty, null, com, null) as string;
                    if (v != null && srcNames.Contains(v))
                    {
                        ent.UpgradeOpen();
                        com.GetType().InvokeMember(prop, BindingFlags.SetProperty, null, com, new object[] { targetName });
                        return 1;
                    }
                }
                catch { }
            }
            return 0;
        }
    }

    // ========================================================================
    //  面板
    // ========================================================================
    public class FontManagerWindow : Window
    {
        private readonly PanelData _data;
        private ListBox _sty, _dim;
        private CheckBox _ignore;
        private ComboBox _target;

        public FontManagerWindow(PanelData data)
        {
            _data = data;
            Title = "字体管理";
            Width = 560; Height = 440; MinWidth = 460; MinHeight = 320;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            WindowStyle = WindowStyle.ToolWindow;
            ShowInTaskbar = false;
            Topmost = true;
            global::DuotabUi.UiKit.MergeTheme(this); // 主题包 + 宿主字典
            Background = Theme.TryBrush(this, "NormalBackground", Color.FromRgb(0xF8, 0xF8, 0xF8));
            FontSize = 12;
            Dispatcher.UnhandledException += (s, e) => { Trace.Log("Dispatcher", e.Exception); e.Handled = true; };
            Content = Build();
        }

        private FrameworkElement Group(string title, ListBox lb)
        {
            var dp = new DockPanel { Margin = new Thickness(4) };
            var tb = new TextBlock { Text = title, Margin = new Thickness(2, 0, 0, 4),
                Foreground = Theme.TryBrush(this, "TitleForeground", Color.FromRgb(0x77, 0x77, 0x77)) };
            DockPanel.SetDock(tb, Dock.Top);
            dp.Children.Add(tb);
            dp.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1),
                BorderBrush = Theme.TryBrush(this, "NormalBorder", Color.FromRgb(0xE5, 0xE5, 0xE5)),
                Background = Brushes.White, Padding = new Thickness(2), Child = lb,
            });
            return dp;
        }

        private ListBox NewList(List<ListItem> items)
        {
            var lb = new ListBox
            {
                SelectionMode = SelectionMode.Extended, BorderThickness = new Thickness(0),
                DisplayMemberPath = nameof(ListItem.Display), ItemsSource = items,
                FocusVisualStyle = null, Background = Brushes.Transparent,
            };
            ScrollViewer.SetHorizontalScrollBarVisibility(lb, ScrollBarVisibility.Disabled);
            return lb;
        }

        private UIElement Build()
        {
            var root = new DockPanel { Margin = new Thickness(8), LastChildFill = true };

            // bottom
            var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };
            _ignore = Theme.CreateToggle(this, true);
            _ignore.IsEnabled = false;
            var ignLbl = new TextBlock { Text = "忽略标注", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 14, 0) };
            var conv = Btn("转换", (s, e) => DoConvert());
            _target = new ComboBox { Width = 150, Height = 28, Margin = new Thickness(8, 0, 8, 0), VerticalContentAlignment = VerticalAlignment.Center,
                ItemsSource = _data.Styles.Select(x => x.Name).ToList(), FocusVisualStyle = null };
            var cst = Theme.TryStyle(this, "ComboBoxStyle1"); if (cst != null) _target.Style = cst;
            _target.SelectedItem = _data.Styles.Select(x => x.Name).FirstOrDefault(n => n.Equals(_data.Current, StringComparison.OrdinalIgnoreCase));
            if (_target.SelectedIndex < 0 && _target.Items.Count > 0) _target.SelectedIndex = 0;
            var exit = Btn("退出", (s, e) => Close());
            exit.IsDefault = true;
            bar.Children.Add(_ignore); bar.Children.Add(ignLbl); bar.Children.Add(conv);
            bar.Children.Add(_target); bar.Children.Add(exit);
            DockPanel.SetDock(bar, Dock.Bottom);
            root.Children.Add(bar);

            // lists (fill)
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition());
            _sty = NewList(_data.Styles);
            _dim = NewList(_data.Dims);
            _sty.SelectionChanged += (s, e) => UpdateIgnore();
            _sty.MouseDoubleClick += (s, e) => { if (IsOnItem(e)) Go(new PendingRequest { Kind = PendingKind.StyleCmd }); };
            _dim.MouseDoubleClick += (s, e) => { if (IsOnItem(e)) Go(new PendingRequest { Kind = PendingKind.DimCmd }); };
            var a = Group("字体样式", _sty); var b = Group("标注样式", _dim);
            Grid.SetColumn(b, 1);
            g.Children.Add(a); g.Children.Add(b);
            root.Children.Add(g);
            return root;
        }

        private static bool IsOnItem(MouseButtonEventArgs e)
        {
            var d = e.OriginalSource as DependencyObject;
            while (d != null) { if (d is ListBoxItem) return true; d = d is Visual ? VisualTreeHelper.GetParent(d) : null; }
            return false;
        }

        private Button Btn(string text, RoutedEventHandler h)
        {
            var b = new Button { Content = text, MinWidth = 64, Height = 28, Padding = new Thickness(10, 0, 10, 0), FocusVisualStyle = null };
            var st = Theme.TryStyle(this, "NormalButtonStyle"); if (st != null) b.Style = st;
            b.Click += (s, e) => { try { h(s, e); } catch (Exception ex) { Trace.Log("Btn " + text, ex); } };
            return b;
        }

        /// <summary>选中的样式被某标注样式引用时才可取消"忽略标注"（对齐 EA:CHKSEL）。</summary>
        private void UpdateIgnore()
        {
            string tgt = _target.SelectedItem as string;
            var sel = _sty.SelectedItems.Cast<ListItem>().Select(x => x.Name)
                .Where(n => !n.Equals(tgt, StringComparison.OrdinalIgnoreCase));
            bool used = sel.Any(n => _data.Dims.Any(d => d.Ref.Equals(n, StringComparison.OrdinalIgnoreCase)));
            _ignore.IsEnabled = used;
            if (!used) _ignore.IsChecked = true;
        }

        private void DoConvert()
        {
            var req = new PendingRequest
            {
                Kind = PendingKind.Convert,
                Styles = _sty.SelectedItems.Cast<ListItem>().Select(x => x.Name).ToList(),
                DimStyles = _dim.SelectedItems.Cast<ListItem>().Select(x => x.Name).ToList(),
                IgnoreDim = _ignore.IsChecked != false,
                Target = _target.SelectedItem as string,
            };
            if (req.Styles.Count == 0 && req.DimStyles.Count == 0) return;
            if (string.IsNullOrEmpty(req.Target)) return;
            Go(req);
        }

        private void Go(PendingRequest req)
        {
            Close();
            FontManagerClass.Submit(req);
        }
    }

    // ========================================================================
    //  宿主主题（DuotabTheme.Merge 套路）
    // ========================================================================
    internal static class Theme
    {
        private static readonly string[] HostDicts =
        {
            "FontDictonary", "VarDictionary", "TextBlockDictionary", "CheckBoxDictionary",
            "TextboxDictionary", "ButtonDictionary", "PathDictionary", "ComboBoxDictionary",
            "ComboBoxItemDictionary", "ScrollViewDictionary", "RadioButtonDictionary", "ContextMenu",
        };

        public static void MergeHost(FrameworkElement host)
        {
            global::DuotabUi.UiKit.MergeTheme(host); // 主题包（B）+ 宿主字典（A），单一真值在 shared/DuotabUi
        }

        public static Style TryStyle(FrameworkElement h, string key)
        { try { return h.TryFindResource(key) as Style; } catch { return null; } }

        public static Brush TryBrush(FrameworkElement h, string key, Color fb)
        {
            try { if (h.TryFindResource(key) is Brush b) return b; } catch { }
            var s = new SolidColorBrush(fb); s.Freeze(); return s;
        }

        private static Brush Accent()
        {
            Color c = Color.FromRgb(0x00, 0x78, 0xD4);
            try { var vm = DocumentViewModel.Instance; if (vm?.ActiveColor != null) c = vm.ActiveColor.Color; } catch { }
            var b = new SolidColorBrush(c); b.Freeze(); return b;
        }

        /// <summary>菜单同款开关：SlideToggle + 0.875 缩放 + 强调色绑定；取不到样式回退普通 CheckBox。</summary>
        public static CheckBox CreateToggle(FrameworkElement host, bool on)
        {
            var cb = new CheckBox { IsChecked = on, VerticalAlignment = VerticalAlignment.Center, FocusVisualStyle = null, Cursor = Cursors.Hand };
            var st = TryStyle(host, "SlideToggle");
            if (st != null)
            {
                cb.Style = st;
                cb.LayoutTransform = new ScaleTransform(0.875, 0.875);
                try
                {
                    var vm = DocumentViewModel.Instance;
                    if (vm != null)
                        System.Windows.Data.BindingOperations.SetBinding(cb, Control.BorderBrushProperty,
                            new System.Windows.Data.Binding("ActiveColor") { Source = vm, Mode = System.Windows.Data.BindingMode.OneWay, FallbackValue = Accent() });
                    else cb.BorderBrush = Accent();
                }
                catch { cb.BorderBrush = Accent(); }
            }
            // 禁用用 Opacity
            cb.IsEnabledChanged += (s, e) => cb.Opacity = cb.IsEnabled ? 1.0 : 0.5;
            return cb;
        }
    }

    // ========================================================================
    //  快捷命令别名（默认空 = 不注册；设置页「应用」即时生效）
    //  持久化 %LocalAppData%\FontManagerExt\alias.txt
    // ========================================================================
    internal static class AliasCommand
    {
        private static string _current;

        private static string FilePath
        {
            get
            {
                string dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FontManagerExt");
                System.IO.Directory.CreateDirectory(dir);
                return System.IO.Path.Combine(dir, "alias.txt");
            }
        }

        public static string Normalize(string s)
        {
            s = (s ?? "").Trim();
            if (s.StartsWith("C:", StringComparison.OrdinalIgnoreCase)) s = s.Substring(2);
            return new string(s.Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray()).ToUpperInvariant();
        }

        public static string Load()
        {
            try { var p = FilePath; if (System.IO.File.Exists(p)) return Normalize(System.IO.File.ReadAllText(p)); }
            catch (Exception ex) { Trace.Log("Alias Load", ex); }
            return "";
        }

        public static void Save(string a)
        {
            try { System.IO.File.WriteAllText(FilePath, a ?? ""); } catch (Exception ex) { Trace.Log("Alias Save", ex); }
        }

        public static void Register(string alias, Action cb)
        {
            alias = Normalize(alias);
            Unregister();
            if (alias.Length == 0 || alias == FontManagerClass.ShowCommand || alias == FontManagerClass.ExecCommand) return;
            try { Utils.RemoveCommand("Duotab", alias); } catch { }
            try
            {
                Utils.AddCommand("Duotab", alias, alias, (CommandFlags)0, new CommandCallback(() => cb?.Invoke()));
                _current = alias;
                Trace.Log("别名注册 " + alias);
            }
            catch (Exception ex) { Trace.Log("别名注册失败 " + alias, ex); }
        }

        public static void Unregister()
        {
            if (_current == null) return;
            try { Utils.RemoveCommand("Duotab", _current); } catch { }
            _current = null;
        }
    }

    public class FontSettingsView : UserControl
    {
        private readonly TextBox _alias;
        private readonly TextBlock _fb = new TextBlock { Margin = new Thickness(0, 4, 0, 0) };

        public FontSettingsView()
        {
            var root = new StackPanel { Margin = new Thickness(4) };
            try
            {
                global::DuotabUi.UiKit.MergeTheme(this); // 主题包 + 宿主字典
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
                row.Children.Add(new TextBlock { Text = "快捷命令：", Width = 72, VerticalAlignment = VerticalAlignment.Center });
                _alias = new TextBox { Width = 120, Height = 28, Text = AliasCommand.Load(), VerticalContentAlignment = VerticalAlignment.Center };
                var ts = Theme.TryStyle(this, "NormalTextBox"); if (ts != null) _alias.Style = ts;
                row.Children.Add(_alias);
                root.Children.Add(row);
                root.Children.Add(new TextBlock { Text = $"主命令 {FontManagerClass.ShowCommand}；留空 = 不注册别名。", Opacity = 0.6, Margin = new Thickness(72, 0, 0, 6) });
                var apply = new Button { Content = "应用", Width = 64, Height = 28, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(72, 4, 0, 0), FocusVisualStyle = null };
                var bs = Theme.TryStyle(this, "NormalButtonStyle"); if (bs != null) apply.Style = bs;
                apply.Click += (o, e) => Apply();
                root.Children.Add(apply);
                root.Children.Add(_fb);
            }
            catch (Exception ex) { Trace.Log("FontSettingsView", ex); }
            Content = root;
        }

        private void Apply()
        {
            try
            {
                string a = AliasCommand.Normalize(_alias.Text);
                AliasCommand.Save(a);
                FontManagerClass.ApplyAlias(a);
                _alias.Text = a;
                _fb.Foreground = new SolidColorBrush(Color.FromRgb(0x00, 0x63, 0xB1));
                _fb.Text = a.Length == 0 ? $"已生效：仅命令 {FontManagerClass.ShowCommand}（未注册别名）。"
                                         : $"已生效：命令 {FontManagerClass.ShowCommand} / {a}。";
            }
            catch (Exception ex) { _fb.Foreground = Brushes.Firebrick; _fb.Text = "应用失败：" + ex.Message; }
        }
    }

    // ========================================================================
    //  图标：字母 A + 切换箭头（24×24 画布，透明外框锁定比例）
    // ========================================================================
    internal static class IconFactory
    {
        private static DrawingGroup _group;
        private static ImageSource _image;
        public static DrawingGroup Drawing { get { Ensure(); return _group; } }
        public static ImageSource Create() { Ensure(); return _image; }

        private static void Ensure()
        {
            if (_group != null) return;
            var g = new DrawingGroup();
            var bounds = new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 24, 24)));
            bounds.Freeze(); g.Children.Add(bounds);
            // 字母 A（实心，含横杠镂空）
            Add(g, "M1,20 L6.5,3 L9.5,3 L15,20 L12,20 L10.7,16 L5.3,16 L4,20 Z M6.1,13.4 L9.9,13.4 L8,7.3 Z", "#2C6CB0", null);
            // 切换箭头：上 → 右，下 ← 左
            Add(g, "M15,8 L21,8 L21,5.5 L24,9.5 L21,13.5 L21,11 L15,11 Z", "#FFC53D", "#B07D00");
            Add(g, "M24,16 L18,16 L18,13.5 L15,17.5 L18,21.5 L18,19 L24,19 Z", "#4A90D9", "#1F5A99");
            g.Freeze(); _group = g;
            var img = new DrawingImage(g); img.Freeze(); _image = img;
        }

        private static void Add(DrawingGroup g, string data, string fill, string stroke)
        {
            var geo = Geometry.Parse(data); geo.Freeze();
            var br = new SolidColorBrush((Color)ColorConverter.ConvertFromString(fill)); br.Freeze();
            Pen pen = null;
            if (stroke != null) { pen = new Pen(new SolidColorBrush((Color)ColorConverter.ConvertFromString(stroke)), 0.6); pen.Freeze(); }
            var d = new GeometryDrawing(br, pen, geo); d.Freeze(); g.Children.Add(d);
        }
    }
}
