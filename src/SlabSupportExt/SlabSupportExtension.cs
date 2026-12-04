// ============================================================================
//  SlabSupportExt —— 板支座钢筋 v1.0（复刻探索者 AASBYHMB / AASDZZJ 行为）
//    SBYHMB  识别用户模板：比例/梁宽范围/各类图层 → 存入图纸 NOD（SLABSUP_TEMPLATE）
//    SDZZJ   绘制支座钢筋：参数面板 → 按模板识别支座（双线/单线、角部缺口容差）
//            → 点取支座 → 两侧板跨 1/n 外伸、模数取整、左右取齐、跨板拉通、悬挑
//  计算书：预留 ISlabCalcProvider 接口（v1 不实现）。
//  防御：多实例 _live/_current；回调 try/catch + %TEMP%\SlabSupportExt_trace.log；
//  对话框「拾取」只置标志关窗，拾取在命令回调里做（UI ≠ 命令上下文）。
// ============================================================================
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Internal;
using Autodesk.AutoCAD.Runtime;
using Duotab.Class;
using Duotab.DocumentTab;
using Duotab.FucPackage;
using Duotab.ViewModel;
using AcColor = Autodesk.AutoCAD.Colors.Color;
using AcColorMethod = Autodesk.AutoCAD.Colors.ColorMethod;
using Application = Autodesk.AutoCAD.ApplicationServices.Application;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using Exception = System.Exception;
using Image = System.Windows.Controls.Image;

namespace SlabSupportExt
{
    internal static class Trace
    {
        private static readonly string P = Path.Combine(Path.GetTempPath(), "SlabSupportExt_trace.log");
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

    // ========================================================================
    //  模板（随图存 NOD）
    // ========================================================================
    [DataContract]
    public class SlabTemplate
    {
        public const string DictKey = "SLABSUP_TEMPLATE";
        [DataMember] public double OutScale = 100;
        [DataMember] public double DrawScale = 100;
        [DataMember] public double MinBeamW = 125;
        [DataMember] public double MaxBeamW = 200;
        [DataMember] public string BeamLayers = "BEAM,BEAM_CON,BEAM_SE,BEAM_SE_CON";
        [DataMember] public string WallLayers = "WALL,WALL_BR,砼墙";
        [DataMember] public string ColLayers = "COLU,砼柱";
        [DataMember] public string HoleLayers = "HOLE_PM,HOLE,板洞边线";
        [DataMember] public string CantLayers = "悬挑板,EXTEND,S_CTSLAB";
        [DataMember] public string TextLayers = "";
        [DataMember] public bool AllowSingleLine = true;
        [DataMember] public double SingleLineWidth = 0;
        [DataMember] public double GapTol = 50;

        public static string[] Split(string s) =>
            (s ?? "").Split(new[] { ',', '，', ';', '；' }, StringSplitOptions.RemoveEmptyEntries)
                     .Select(x => x.Trim()).Where(x => x.Length > 0).ToArray();

        public string ToJson()
        {
            var ser = new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(SlabTemplate));
            using (var ms = new MemoryStream()) { ser.WriteObject(ms, this); return System.Text.Encoding.UTF8.GetString(ms.ToArray()); }
        }
        public static SlabTemplate FromJson(string s)
        {
            var ser = new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(SlabTemplate));
            using (var ms = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(s))) return (SlabTemplate)ser.ReadObject(ms);
        }

        public static SlabTemplate Load(Database db)
        {
            try
            {
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var nod = (DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead);
                    if (!nod.Contains(DictKey)) return null;
                    var xr = (Xrecord)tr.GetObject(nod.GetAt(DictKey), OpenMode.ForRead);
                    var sb = new System.Text.StringBuilder();
                    if (xr.Data != null) foreach (TypedValue tv in xr.Data) if (tv.TypeCode == 1) sb.Append((string)tv.Value);
                    tr.Commit();
                    return FromJson(sb.ToString());
                }
            }
            catch (Exception ex) { Trace.Log("SlabTemplate.Load", ex); return null; }
        }

        public void Save(Database db)
        {
            var json = ToJson();
            var rb = new ResultBuffer();
            for (int i = 0; i < json.Length; i += 200) rb.Add(new TypedValue(1, json.Substring(i, Math.Min(200, json.Length - i))));
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var nod = (DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForWrite);
                if (nod.Contains(DictKey))
                {
                    var xr = (Xrecord)tr.GetObject(nod.GetAt(DictKey), OpenMode.ForWrite);
                    xr.Data = rb;
                }
                else
                {
                    var xr = new Xrecord { Data = rb };
                    nod.SetAt(DictKey, xr);
                    tr.AddNewlyCreatedDBObject(xr, true);
                }
                tr.Commit();
            }
        }
    }

    // ========================================================================
    //  用户参数（settings.json）——探索者默认值，可自定义
    // ========================================================================
    [DataContract]
    public class SlabSettings
    {
        public const string DefaultTplAlias = "SBYHMB";
        public const string DefaultDrawAlias = "SDZZJ";
        public static string DefaultPath
        {
            get
            {
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SlabSupportExt");
                try { Directory.CreateDirectory(dir); } catch { }
                return Path.Combine(dir, "settings.json");
            }
        }

        [DataMember] public string TplAlias = DefaultTplAlias;
        [DataMember] public string DrawAlias = DefaultDrawAlias;

        [DataMember] public string Grade = "HRB400";
        [DataMember] public bool UseNumber = false;
        [DataMember] public int Number = 1;
        [DataMember] public string Spec = "8@200";
        [DataMember] public int OutFrac = 4;
        [DataMember] public double LenMod = 50;
        [DataMember] public bool NetSpan = false;
        [DataMember] public int LabelMode = 0;         // 0=文字到梁边 1=文字到梁中 2=不标长度
        [DataMember] public bool AlignMax = true;
        [DataMember] public bool AutoThrough = true;
        [DataMember] public bool UsePrefix = false;
        [DataMember] public string Prefix = "附加";
        [DataMember] public bool ReadCalc = true;
        [DataMember] public bool DrawExtra = false;
        [DataMember] public bool SpecWhenLess = false;
        [DataMember] public bool OtherColorNoCalc = true;

        [DataMember] public string RebarLayer = "钢筋";
        [DataMember] public int RebarColor = 1;
        [DataMember] public int NoCalcColor = 6;
        [DataMember] public string TextLayer = "钢筋标注";
        [DataMember] public int TextColor = 3;
        [DataMember] public double PlineWidth = 0.3;
        [DataMember] public double TextHeight = 3.0;
        [DataMember] public double HookLen = 1.5;
        [DataMember] public double CantCover = 15;
        [DataMember] public double MaxSpan = 12000;

        public static string NormalizeAlias(string a, string def)
        {
            a = (a ?? "").Trim().ToUpperInvariant();
            return a.Length == 0 || a.Any(char.IsWhiteSpace) ? def : a;
        }

        public static SlabSettings Load(string path)
        {
            try
            {
                if (File.Exists(path))
                    using (var fs = File.OpenRead(path))
                    {
                        var ser = new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(SlabSettings));
                        var s = (SlabSettings)ser.ReadObject(fs) ?? new SlabSettings();
                        s.TplAlias = NormalizeAlias(s.TplAlias, DefaultTplAlias);
                        s.DrawAlias = NormalizeAlias(s.DrawAlias, DefaultDrawAlias);
                        if (s.OutFrac < 1) s.OutFrac = 4;
                        if (string.IsNullOrWhiteSpace(s.RebarLayer)) s.RebarLayer = "钢筋";
                        if (string.IsNullOrWhiteSpace(s.TextLayer)) s.TextLayer = "钢筋标注";
                        if (string.IsNullOrWhiteSpace(s.Spec)) s.Spec = "8@200";
                        if (string.IsNullOrWhiteSpace(s.Grade)) s.Grade = "HRB400";
                        if (s.MaxSpan < 1000) s.MaxSpan = 12000;
                        return s;
                    }
            }
            catch (Exception ex) { Trace.Log("SlabSettings.Load 失败，用默认值", ex); }
            return new SlabSettings();
        }

        public void Save(string path)
        {
            try
            {
                var ser = new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(SlabSettings));
                using (var fs = File.Create(path)) ser.WriteObject(fs, this);
            }
            catch (Exception ex) { Trace.Log("SlabSettings.Save 失败", ex); }
        }
    }

    // ========================================================================
    //  计算书接口（预留）
    // ========================================================================
    public sealed class CalcRebar
    {
        public double AreaPerM;
        public string Spec;
    }

    public interface ISlabCalcProvider
    {
        /// <summary>按支座处点（图纸坐标）与支座方向取负筋计算结果；无数据返回 null。</summary>
        CalcRebar Query(Point3d supportPoint, Vector3d supportDir);
    }

    public static class SlabCalc
    {
        /// <summary>后续 YJK/PKPM 读取模块注册入口；v1 为 null。</summary>
        public static ISlabCalcProvider Provider;
    }

    // ========================================================================
    //  规格
    // ========================================================================
    public static class RebarSpec
    {
        public static readonly string[] Grades = { "HPB300", "HRB335", "HRB400", "HRB500", "CRB550", "CRB600H" };
        public static readonly string[] Specs =
        {
            "6@200","6@150","8@250","8@200","8@180","8@150","8@125","8@100",
            "10@200","10@180","10@150","10@125","10@100","12@200","12@150","12@125","12@100",
            "14@200","14@150","14@100","16@150","16@100",
        };

        public static bool TryParse(string s, out double d, out double sp)
        {
            d = sp = 0;
            var p = (s ?? "").Replace("＠", "@").Split('@');
            if (p.Length != 2) return false;
            var ds = new string(p[0].Where(c => char.IsDigit(c) || c == '.').ToArray());
            return double.TryParse(ds, out d) && double.TryParse(p[1].Trim(), out sp) && d > 0 && sp > 0;
        }

        public static double Area(string s) =>
            TryParse(s, out var d, out var sp) ? Math.PI * d * d / 4 * 1000 / sp : 0;

        public static string Symbol(string grade)
        {
            switch ((grade ?? "").ToUpperInvariant())
            {
                case "HPB300": return "%%130";
                case "HRB335": return "%%131";
                case "HRB400": return "%%132";
                case "HRB500": return "%%133";
                default: return grade + " ";
            }
        }

        public static string Pick(double area, string baseSpec)
        {
            TryParse(baseSpec, out var d0, out _);
            var ok = Specs.Select(s => new { s, a = Area(s) }).Where(x => x.a >= area - 1e-6).OrderBy(x => x.a).ToList();
            var same = ok.FirstOrDefault(x => TryParse(x.s, out var d, out _) && Math.Abs(d - d0) < 1e-6);
            return same?.s ?? ok.FirstOrDefault()?.s ?? baseSpec;
        }
    }

    // ========================================================================
    //  CAD 侧：按模板收集线段
    // ========================================================================
    internal static class SlabCad
    {
        static string Bare(string lay) { int bar = lay.LastIndexOf('|'); return bar >= 0 ? lay.Substring(bar + 1) : lay; }

        public static List<Seg> Collect(Database db, SlabTemplate t)
        {
            var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            void Put(string list, int k) { foreach (var n in SlabTemplate.Split(list)) if (!map.ContainsKey(n)) map[n] = k; }
            Put(t.BeamLayers, 0); Put(t.WallLayers, 1); Put(t.ColLayers, 2); Put(t.HoleLayers, 3); Put(t.CantLayers, 4);

            var segs = new List<Seg>();
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var ms = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                foreach (ObjectId id in ms)
                {
                    if (!(tr.GetObject(id, OpenMode.ForRead) is Entity e)) continue;
                    if (e is BlockReference br) { CollectBlock(tr, br, br.BlockTransform, map, segs, Bare(e.Layer), 0); continue; }
                    if (!map.TryGetValue(Bare(e.Layer), out int k)) continue;
                    AddCurve(tr, e, Matrix3d.Identity, k, segs);
                }
                tr.Commit();
            }
            return segs;
        }

        static void CollectBlock(Transaction tr, BlockReference br, Matrix3d xf, Dictionary<string, int> map, List<Seg> segs, string parentLayer, int depth)
        {
            if (depth > 4) return;
            var btr = (BlockTableRecord)tr.GetObject(br.BlockTableRecord, OpenMode.ForRead);
            if (btr.IsLayout) return;
            foreach (ObjectId id in btr)
            {
                if (!(tr.GetObject(id, OpenMode.ForRead) is Entity e)) continue;
                string lay = e.Layer == "0" ? parentLayer : Bare(e.Layer);
                if (e is BlockReference sub) { CollectBlock(tr, sub, sub.BlockTransform.PreMultiplyBy(xf), map, segs, lay, depth + 1); continue; }
                if (!map.TryGetValue(lay, out int k)) continue;
                AddCurve(tr, e, xf, k, segs);
            }
        }

        static void AddCurve(Transaction tr, Entity e, Matrix3d xf, int k, List<Seg> segs)
        {
            V2 P(Point3d p) { p = p.TransformBy(xf); return new V2(p.X, p.Y); }
            switch (e)
            {
                case Line ln: segs.Add(new Seg(P(ln.StartPoint), P(ln.EndPoint), k)); break;
                case Polyline pl:
                    {
                        int n = pl.NumberOfVertices;
                        int m = pl.Closed ? n : n - 1;
                        for (int i = 0; i < m; i++)
                            segs.Add(new Seg(P(pl.GetPoint3dAt(i)), P(pl.GetPoint3dAt((i + 1) % n)), k));
                        break;
                    }
                case Polyline2d p2:
                    {
                        var pts = new List<Point3d>();
                        foreach (ObjectId vid in p2) { var v = (Vertex2d)tr.GetObject(vid, OpenMode.ForRead); pts.Add(v.Position); }
                        for (int i = 0; i + 1 < pts.Count; i++) segs.Add(new Seg(P(pts[i]), P(pts[i + 1]), k));
                        if (p2.Closed && pts.Count > 2) segs.Add(new Seg(P(pts[pts.Count - 1]), P(pts[0]), k));
                        break;
                    }
            }
        }

        public static void EnsureLayer(Transaction tr, Database db, string name, int color)
        {
            var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (lt.Has(name)) return;
            lt.UpgradeOpen();
            var ltr = new LayerTableRecord { Name = name, Color = AcColor.FromColorIndex(AcColorMethod.ByAci, (short)color), IsPlottable = true };
            lt.Add(ltr); tr.AddNewlyCreatedDBObject(ltr, true);
        }

        /// <summary>智能图层识别：按关键字归类图中图层。</summary>
        public static void SmartLayers(Database db, SlabTemplate t)
        {
            var names = new List<string>();
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                foreach (ObjectId id in lt) names.Add(Bare(((LayerTableRecord)tr.GetObject(id, OpenMode.ForRead)).Name));
                tr.Commit();
            }
            string Pick(params string[] keys) => string.Join(",", names.Where(n =>
            {
                var u = n.ToUpperInvariant();
                return keys.Any(k => u.Contains(k));
            }).Distinct(StringComparer.OrdinalIgnoreCase));
            t.BeamLayers = Pick("BEAM", "梁");
            t.WallLayers = Pick("WALL", "墙");
            t.ColLayers = Pick("COLU", "柱");
            t.HoleLayers = Pick("HOLE", "洞");
            t.CantLayers = Pick("EXTEND", "CTSLAB", "悬挑");
            t.TextLayers = Pick("DIM_LEAD", "斜线");
        }
    }

    // ========================================================================
    //  UI 公共
    // ========================================================================
    internal static class SlabUi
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

        public static Brush BrushOf(FrameworkElement host, string key, Color fallback)
        {
            try { if (host.TryFindResource(key) is Brush b) return b; } catch { }
            var sb = new SolidColorBrush(fallback); sb.Freeze(); return sb;
        }

        public static Button Btn(FrameworkElement host, string text, double w, Action onClick)
        {
            var b = new Button { Content = text, MinWidth = w, Height = 24, Margin = new Thickness(2), FocusVisualStyle = null };
            if (host.TryFindResource("NormalButtonStyle") is Style st) b.Style = st;
            b.Click += (s, e) => { try { onClick(); } catch (Exception ex) { Trace.Log("按钮 " + text, ex); } };
            return b;
        }

        public static TextBox Tb(FrameworkElement host, string v, double w)
        {
            var tb = new TextBox { Text = v, Width = w, Height = 24, VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(2), FocusVisualStyle = null };
            if (host.TryFindResource("NormalTextBox") is Style st) tb.Style = st;
            return tb;
        }

        public static CheckBox Cb(string text, bool v) =>
            new CheckBox { Content = text, IsChecked = v, Margin = new Thickness(2, 4, 2, 4), VerticalAlignment = VerticalAlignment.Center, FocusVisualStyle = null };

        public static ComboBox Combo(IEnumerable<string> items, string v, double w, bool editable)
        {
            var c = new ComboBox { Width = w, Height = 24, IsEditable = editable, Margin = new Thickness(2), FocusVisualStyle = null };
            foreach (var i in items) c.Items.Add(i);
            if (editable) c.Text = v; else c.SelectedItem = v;
            return c;
        }

        public static TextBlock Lbl(string t, double w = double.NaN) =>
            new TextBlock { Text = t, Width = w, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 4, 0) };

        public static double Num(TextBox tb, double def) => double.TryParse(tb.Text.Trim(), out var v) ? v : def;

        public static string NumStr(double v) => Math.Abs(v - Math.Round(v)) < 1e-9 ? ((long)Math.Round(v)).ToString() : v.ToString("G12");
    }

    // ========================================================================
    //  识别用户模板 对话框
    // ========================================================================
    public class TemplateWindow : Window
    {
        public SlabTemplate T;
        /// <summary>-1 确定；0..5 拾取对应图层；99 智能识别。</summary>
        public int PickKind = -1;
        private readonly TextBox[] _lay = new TextBox[6];
        private readonly TextBox _out, _draw, _minW, _maxW, _gap, _sw;
        private readonly CheckBox _single;

        public TemplateWindow(SlabTemplate t)
        {
            T = t;
            Title = "识别用户模板";
            global::DuotabUi.UiKit.MergeTheme(this); // 主题包 + 宿主字典
            WindowStyle = WindowStyle.ToolWindow; ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight; WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = false;

            var root = new StackPanel { Margin = new Thickness(10) };
            root.Children.Add(new TextBlock { Text = "说明：在用户模板识别之前，请务必设置当前板图相关参数", Margin = new Thickness(2, 0, 0, 6) });

            var g = new Grid();
            for (int i = 0; i < 4; i++) g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            void Cell(UIElement e, int r, int c) { while (g.RowDefinitions.Count <= r) g.RowDefinitions.Add(new RowDefinition()); Grid.SetRow(e, r); Grid.SetColumn(e, c); g.Children.Add(e); }
            _out = SlabUi.Tb(this, SlabUi.NumStr(t.OutScale), 90); _draw = SlabUi.Tb(this, SlabUi.NumStr(t.DrawScale), 90);
            _minW = SlabUi.Tb(this, SlabUi.NumStr(t.MinBeamW), 90); _maxW = SlabUi.Tb(this, SlabUi.NumStr(t.MaxBeamW), 90);
            _gap = SlabUi.Tb(this, SlabUi.NumStr(t.GapTol), 90); _sw = SlabUi.Tb(this, SlabUi.NumStr(t.SingleLineWidth), 90);
            Cell(SlabUi.Lbl("出图比例 1:", 100), 0, 0); Cell(_out, 0, 1); Cell(SlabUi.Lbl("   绘图比例 1:", 110), 0, 2); Cell(_draw, 0, 3);
            Cell(SlabUi.Lbl("最小梁宽(mm)", 100), 1, 0); Cell(_minW, 1, 1); Cell(SlabUi.Lbl("   最大梁宽(mm)", 110), 1, 2); Cell(_maxW, 1, 3);
            Cell(SlabUi.Lbl("缺口容差(mm)", 100), 2, 0); Cell(_gap, 2, 1); Cell(SlabUi.Lbl("   单线梁宽(mm)", 110), 2, 2); Cell(_sw, 2, 3);
            root.Children.Add(g);
            _single = SlabUi.Cb("梁单线模式（未配成双线的梁/墙线按单线支座）", t.AllowSingleLine);
            root.Children.Add(_single);

            var box = new GroupBox { Header = "图层指定", Margin = new Thickness(0, 6, 0, 6) };
            var lg = new StackPanel { Margin = new Thickness(4) };
            string[] names = { "梁/连梁图层:", "墙/墙柱图层:", "柱 图 层:", "板洞图层:", "悬挑板层:", "斜线及说明文字:" };
            string[] vals = { t.BeamLayers, t.WallLayers, t.ColLayers, t.HoleLayers, t.CantLayers, t.TextLayers };
            for (int i = 0; i < 6; i++)
            {
                int k = i;
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(SlabUi.Lbl(names[i], 100));
                _lay[i] = SlabUi.Tb(this, vals[i], 230);
                row.Children.Add(_lay[i]);
                row.Children.Add(SlabUi.Btn(this, "清空", 40, () => _lay[k].Text = ""));
                row.Children.Add(SlabUi.Btn(this, "拾取", 40, () => { Collect(); PickKind = k; DialogResult = true; }));
                lg.Children.Add(row);
            }
            box.Content = lg; root.Children.Add(box);

            var bottom = new DockPanel { LastChildFill = false };
            var smart = SlabUi.Btn(this, "智能图层识别", 90, () => { Collect(); PickKind = 99; DialogResult = true; });
            var clr = SlabUi.Btn(this, "全部清空", 64, () => { foreach (var tb in _lay) tb.Text = ""; });
            var ok = SlabUi.Btn(this, "确定", 64, () => { Collect(); PickKind = -1; DialogResult = true; });
            var cancel = SlabUi.Btn(this, "取消", 64, () => DialogResult = false);
            DockPanel.SetDock(smart, Dock.Left); DockPanel.SetDock(clr, Dock.Left);
            DockPanel.SetDock(cancel, Dock.Right); DockPanel.SetDock(ok, Dock.Right);
            bottom.Children.Add(smart); bottom.Children.Add(clr); bottom.Children.Add(cancel); bottom.Children.Add(ok);
            root.Children.Add(bottom);
            Content = root;
            KeyDown += (s, e) => { if (e.Key == Key.Escape) DialogResult = false; };
        }

        private void Collect()
        {
            T.OutScale = SlabUi.Num(_out, 100); T.DrawScale = SlabUi.Num(_draw, 100);
            T.MinBeamW = SlabUi.Num(_minW, 125); T.MaxBeamW = SlabUi.Num(_maxW, 200);
            if (T.MinBeamW > T.MaxBeamW) { var x = T.MinBeamW; T.MinBeamW = T.MaxBeamW; T.MaxBeamW = x; }
            T.GapTol = Math.Max(0, SlabUi.Num(_gap, 50)); T.SingleLineWidth = Math.Max(0, SlabUi.Num(_sw, 0));
            T.AllowSingleLine = _single.IsChecked == true;
            T.BeamLayers = _lay[0].Text; T.WallLayers = _lay[1].Text; T.ColLayers = _lay[2].Text;
            T.HoleLayers = _lay[3].Text; T.CantLayers = _lay[4].Text; T.TextLayers = _lay[5].Text;
        }
    }

    // ========================================================================
    //  绘制支座钢筋 面板
    // ========================================================================
    public class DrawWindow : Window
    {
        private static readonly string[] LabelModes = { "文字到梁边", "文字到梁中", "不标注长度" };
        private readonly SlabSettings S;
        private readonly ComboBox _grade, _spec, _frac, _mod, _label, _num;
        private readonly TextBlock _area;
        private readonly CheckBox _useNum, _align, _through, _prefixOn, _readCalc, _extra, _specLess, _otherColor;
        private readonly RadioButton _net;
        private readonly TextBox _prefix;
        public bool OpenStyle;

        public DrawWindow(SlabSettings s)
        {
            S = s;
            Title = "绘制支座钢筋";
            global::DuotabUi.UiKit.MergeTheme(this); // 主题包 + 宿主字典
            WindowStyle = WindowStyle.ToolWindow; ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight; WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = false;
            var root = new StackPanel { Margin = new Thickness(10), Width = 270 };
            StackPanel Row() { var r = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1, 0, 1) }; root.Children.Add(r); return r; }

            var r1 = Row();
            r1.Children.Add(SlabUi.Lbl("等级:", 40));
            _grade = SlabUi.Combo(RebarSpec.Grades, s.Grade, 90, false); r1.Children.Add(_grade);
            _useNum = SlabUi.Cb("编号:", s.UseNumber); r1.Children.Add(_useNum);
            _num = SlabUi.Combo(Enumerable.Range(1, 99).Select(i => i.ToString()), s.Number.ToString(), 56, true); r1.Children.Add(_num);

            var r2 = Row();
            r2.Children.Add(SlabUi.Lbl("规格:", 40));
            _spec = SlabUi.Combo(RebarSpec.Specs, s.Spec, 90, true); r2.Children.Add(_spec);
            _area = SlabUi.Lbl(""); r2.Children.Add(_area);
            _spec.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent, new TextChangedEventHandler((o, e) => UpdArea()));
            _spec.SelectionChanged += (o, e) => Dispatcher.BeginInvoke((Action)UpdArea);
            UpdArea();

            var r3 = Row(); r3.Children.Add(SlabUi.Lbl("外伸长度取板跨:  1/", 120));
            _frac = SlabUi.Combo(new[] { "3", "4", "5", "6" }, s.OutFrac.ToString(), 110, true); r3.Children.Add(_frac);
            var r4 = Row(); r4.Children.Add(SlabUi.Lbl("支座筋长度取整:", 120));
            _mod = SlabUi.Combo(new[] { "10", "50", "100" }, SlabUi.NumStr(s.LenMod), 110, true); r4.Children.Add(_mod);
            var r5 = Row(); r5.Children.Add(SlabUi.Lbl("板跨度计算按照:", 120));
            var center = new RadioButton { Content = "中心距", IsChecked = !s.NetSpan, Margin = new Thickness(2, 4, 6, 4), GroupName = "span" };
            _net = new RadioButton { Content = "净距", IsChecked = s.NetSpan, Margin = new Thickness(2, 4, 2, 4), GroupName = "span" };
            r5.Children.Add(center); r5.Children.Add(_net);
            var r6 = Row(); r6.Children.Add(SlabUi.Lbl("支座筋标注形式:", 120));
            _label = SlabUi.Combo(LabelModes, LabelModes[Math.Max(0, Math.Min(2, s.LabelMode))], 110, false);
            r6.Children.Add(_label);

            var r7 = Row(); _align = SlabUi.Cb("左右按大取齐", s.AlignMax); _align.Width = 120; r7.Children.Add(_align);
            _through = SlabUi.Cb("跨板时自动拉通", s.AutoThrough); r7.Children.Add(_through);
            var r8 = Row(); _prefixOn = SlabUi.Cb("钢筋加前缀:", s.UsePrefix); _prefixOn.Width = 120; r8.Children.Add(_prefixOn);
            _prefix = SlabUi.Tb(this, s.Prefix, 110); r8.Children.Add(_prefix);
            var r9 = Row(); _readCalc = SlabUi.Cb("读取计算书", s.ReadCalc); _readCalc.Width = 120; r9.Children.Add(_readCalc);
            _extra = SlabUi.Cb("绘制附加钢筋", s.DrawExtra); r9.Children.Add(_extra);
            _specLess = SlabUi.Cb("计算面积小于[规格]时按规格绘制", s.SpecWhenLess); root.Children.Add(_specLess);
            _otherColor = SlabUi.Cb("未识别到计算书的钢筋用其他颜色绘制", s.OtherColorNoCalc); root.Children.Add(_otherColor);
            root.Children.Add(new TextBlock
            {
                Text = "注：绘制附加钢筋时，基准钢筋按照[等级]、[规格]取值。计算书读取为预留接口。",
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 4, 2, 6),
                Foreground = SlabUi.BrushOf(this, "SubForegroud", Color.FromRgb(0x80, 0x80, 0x80)),
            });

            var bottom = new DockPanel { LastChildFill = false };
            var style = SlabUi.Btn(this, "样式…", 56, () => { Collect(); OpenStyle = true; DialogResult = true; });
            var ok = SlabUi.Btn(this, "绘制", 64, () => { Collect(); DialogResult = true; });
            var cancel = SlabUi.Btn(this, "取消", 56, () => DialogResult = false);
            DockPanel.SetDock(style, Dock.Left); DockPanel.SetDock(cancel, Dock.Right); DockPanel.SetDock(ok, Dock.Right);
            bottom.Children.Add(style); bottom.Children.Add(cancel); bottom.Children.Add(ok);
            root.Children.Add(bottom);
            Content = root;
            KeyDown += (o, e) => { if (e.Key == Key.Escape) DialogResult = false; };
        }

        private void UpdArea()
        {
            var a = RebarSpec.Area(_spec.Text);
            _area.Text = a > 0 ? $"面积: {Math.Round(a)} (mm²)" : "面积: -";
        }

        private void Collect()
        {
            S.Grade = _grade.SelectedItem as string ?? "HRB400";
            S.UseNumber = _useNum.IsChecked == true;
            if (int.TryParse(_num.Text, out var n) && n > 0) S.Number = n;
            if (RebarSpec.TryParse(_spec.Text, out _, out _)) S.Spec = _spec.Text.Trim();
            if (int.TryParse(_frac.Text, out var f) && f > 0) S.OutFrac = f;
            if (double.TryParse(_mod.Text, out var m) && m >= 0) S.LenMod = m;
            S.NetSpan = _net.IsChecked == true;
            S.LabelMode = Math.Max(0, _label.SelectedIndex);
            S.AlignMax = _align.IsChecked == true; S.AutoThrough = _through.IsChecked == true;
            S.UsePrefix = _prefixOn.IsChecked == true; S.Prefix = _prefix.Text;
            S.ReadCalc = _readCalc.IsChecked == true; S.DrawExtra = _extra.IsChecked == true;
            S.SpecWhenLess = _specLess.IsChecked == true; S.OtherColorNoCalc = _otherColor.IsChecked == true;
        }
    }

    /// <summary>出图样式（可自定义）；带别名时兼作插件设置页。</summary>
    public class StyleView : UserControl
    {
        private readonly SlabSettings S;
        private readonly TextBox _rl, _rc, _nc, _tl, _tc, _pw, _th, _hk, _cv, _ms, _a1, _a2;
        public StyleView(SlabSettings s, bool withAlias)
        {
            S = s;
            global::DuotabUi.UiKit.MergeTheme(this); // 主题包 + 宿主字典
            var root = new StackPanel { Margin = new Thickness(8) };
            TextBox Row(string label, string v)
            {
                var r = new StackPanel { Orientation = Orientation.Horizontal };
                r.Children.Add(SlabUi.Lbl(label, 150));
                var tb = SlabUi.Tb(this, v, 120); r.Children.Add(tb);
                root.Children.Add(r); return tb;
            }
            if (withAlias)
            {
                _a1 = Row("识别模板命令:", s.TplAlias);
                _a2 = Row("绘支座筋命令:", s.DrawAlias);
            }
            _rl = Row("钢筋图层:", s.RebarLayer);
            _rc = Row("钢筋颜色(ACI):", s.RebarColor.ToString());
            _nc = Row("无计算书钢筋颜色:", s.NoCalcColor.ToString());
            _tl = Row("标注图层:", s.TextLayer);
            _tc = Row("标注颜色(ACI):", s.TextColor.ToString());
            _pw = Row("钢筋线宽(纸面mm):", SlabUi.NumStr(s.PlineWidth));
            _th = Row("字高(纸面mm):", SlabUi.NumStr(s.TextHeight));
            _hk = Row("端部直钩(纸面mm):", SlabUi.NumStr(s.HookLen));
            _cv = Row("悬挑端保护层(mm):", SlabUi.NumStr(s.CantCover));
            _ms = Row("板跨搜索上限(mm):", SlabUi.NumStr(s.MaxSpan));
            Content = root;
        }

        public void Apply()
        {
            if (_a1 != null)
            {
                S.TplAlias = SlabSettings.NormalizeAlias(_a1.Text, SlabSettings.DefaultTplAlias);
                S.DrawAlias = SlabSettings.NormalizeAlias(_a2.Text, SlabSettings.DefaultDrawAlias);
                _a1.Text = S.TplAlias; _a2.Text = S.DrawAlias;
            }
            if (!string.IsNullOrWhiteSpace(_rl.Text)) S.RebarLayer = _rl.Text.Trim();
            if (!string.IsNullOrWhiteSpace(_tl.Text)) S.TextLayer = _tl.Text.Trim();
            if (int.TryParse(_rc.Text, out var a) && a >= 1 && a <= 255) S.RebarColor = a;
            if (int.TryParse(_nc.Text, out a) && a >= 1 && a <= 255) S.NoCalcColor = a;
            if (int.TryParse(_tc.Text, out a) && a >= 1 && a <= 255) S.TextColor = a;
            S.PlineWidth = Math.Max(0, SlabUi.Num(_pw, S.PlineWidth));
            S.TextHeight = Math.Max(0.5, SlabUi.Num(_th, S.TextHeight));
            S.HookLen = Math.Max(0, SlabUi.Num(_hk, S.HookLen));
            S.CantCover = Math.Max(0, SlabUi.Num(_cv, S.CantCover));
            S.MaxSpan = Math.Max(1000, SlabUi.Num(_ms, S.MaxSpan));
        }
    }

    public class StyleWindow : Window
    {
        public StyleWindow(SlabSettings s)
        {
            // 统一主题：自包含主题包（B 打底）+ 宿主字典（A 增强）
            global::DuotabUi.UiKit.MergeTheme(this);
            Title = "支座钢筋 - 出图样式";
            var v = new StyleView(s, false);
            var sp = new StackPanel();
            sp.Children.Add(v);
            var ok = SlabUi.Btn(v, "确定", 64, () => { v.Apply(); DialogResult = true; });
            ok.HorizontalAlignment = HorizontalAlignment.Right; ok.Margin = new Thickness(8);
            sp.Children.Add(ok);
            Content = sp;
            SizeToContent = SizeToContent.WidthAndHeight; ResizeMode = ResizeMode.NoResize;
            WindowStyle = WindowStyle.ToolWindow; WindowStartupLocation = WindowStartupLocation.CenterScreen; ShowInTaskbar = false;
        }
    }

    public class SlabSettingsView : UserControl
    {
        public SlabSettingsView(SlabClass ext)
        {
            // 统一主题：自包含主题包（B 打底）+ 宿主字典（A 增强）
            global::DuotabUi.UiKit.MergeTheme(this);
            var v = new StyleView(ext.GetSettings(), true);
            var fb = new TextBlock { Margin = new Thickness(8, 0, 8, 8), TextWrapping = TextWrapping.Wrap };
            var sp = new StackPanel();
            sp.Children.Add(v);
            var btn = SlabUi.Btn(v, "应用", 64, () =>
            {
                try
                {
                    v.Apply(); ext.ApplySettings();
                    fb.Text = $"已生效：{ext.GetSettings().TplAlias} 识别模板 / {ext.GetSettings().DrawAlias} 绘支座筋";
                }
                catch (Exception ex) { fb.Text = "应用失败：" + ex.Message; Trace.Log("设置 Apply", ex); }
            });
            btn.HorizontalAlignment = HorizontalAlignment.Left; btn.Margin = new Thickness(8, 0, 8, 4);
            sp.Children.Add(btn);
            sp.Children.Add(fb);
            Content = sp;
        }
    }

    // ========================================================================
    //  扩展入口
    // ========================================================================
    public class SlabClass : IDTExtension, INotifyPropertyChanged
    {
        private static int _live;
        private static SlabClass _current;
        private static bool _dispatcherHooked;
        private static readonly string _settingsPath = SlabSettings.DefaultPath;
        private static SlabSettings _settings = SlabSettings.Load(_settingsPath);
        private static string _regTpl, _regDraw;

        internal SlabSettings GetSettings() => _settings;

        private static void TplCmd() => _current?.Guard("识别用户模板", () => _current.RunTemplate());
        private static void DrawCmd() => _current?.Guard("绘制支座钢筋", () => _current.RunDraw());

        public SlabClass()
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
                    { Trace.Log("Dispatcher.UnhandledException", e.Exception); try { e.Handled = true; } catch { } };
                    _dispatcherHooked = true;
                }
            }
            catch (Exception ex) { Trace.Log("HookDispatcher 失败", ex); }
        }

        private void Initial()
        {
            try { _settings = SlabSettings.Load(_settingsPath); RegisterAll(); }
            catch (Exception ex) { Trace.Log("Initial 异常", ex); }
        }

        private static void Reg(ref string slot, string name, CommandCallback cb)
        {
            if (slot != null) try { Utils.RemoveCommand("Duotab", slot); } catch { }
            Utils.AddCommand("Duotab", name, name, (CommandFlags)0, cb);   // 绝不用 64
            slot = name;
            Trace.Log("命令注册: " + name);
        }

        private static void RegisterAll()
        {
            Reg(ref _regTpl, _settings.TplAlias, new CommandCallback(TplCmd));
            Reg(ref _regDraw, _settings.DrawAlias, new CommandCallback(DrawCmd));
        }

        internal void ApplySettings()
        {
            _settings.Save(_settingsPath);
            Action a = RegisterAll;
            if (DocumentTab.DocWindow != null) DocumentTab.DocWindow.Dispatcher.Invoke(a); else a();
            try { Application.DocumentManager.MdiActiveDocument?.Editor.WriteMessage($"\n板支座钢筋命令已生效：{_settings.TplAlias} / {_settings.DrawAlias}"); } catch { }
        }

        public void Dispose()
        {
            _live--;
            Trace.Log($"Dispose (_live={_live})");
            if (_live <= 0)
            {
                if (_regTpl != null) try { Utils.RemoveCommand("Duotab", _regTpl); } catch { }
                if (_regDraw != null) try { Utils.RemoveCommand("Duotab", _regDraw); } catch { }
                _regTpl = _regDraw = null; _current = null;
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

        private static bool? ShowModal(Window w)
        {
            try { return Application.ShowModalWindow(w); } catch { return w.ShowDialog(); }
        }

        // ---------------- SBYHMB 识别用户模板 ----------------
        private void RunTemplate()
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            var ed = doc.Editor; var db = doc.Database;
            var t = SlabTemplate.Load(db) ?? new SlabTemplate();
            while (true)
            {
                var w = new TemplateWindow(t);
                if (ShowModal(w) != true) return;
                t = w.T;
                if (w.PickKind == 99) { SlabCad.SmartLayers(db, t); continue; }
                if (w.PickKind >= 0)
                {
                    var res = ed.GetSelection(new PromptSelectionOptions { MessageForAdding = "\n选择该类图元以提取图层（回车返回）" });
                    if (res.Status == PromptStatus.OK)
                    {
                        var lays = new List<string>();
                        using (var tr = db.TransactionManager.StartTransaction())
                        {
                            foreach (var id in res.Value.GetObjectIds())
                                if (tr.GetObject(id, OpenMode.ForRead) is Entity e)
                                {
                                    var l = e.Layer; int bar = l.LastIndexOf('|'); lays.Add(bar >= 0 ? l.Substring(bar + 1) : l);
                                }
                            tr.Commit();
                        }
                        string cur = new[] { t.BeamLayers, t.WallLayers, t.ColLayers, t.HoleLayers, t.CantLayers, t.TextLayers }[w.PickKind];
                        var merged = string.Join(",", SlabTemplate.Split(cur).Concat(lays).Distinct(StringComparer.OrdinalIgnoreCase));
                        switch (w.PickKind)
                        {
                            case 0: t.BeamLayers = merged; break;
                            case 1: t.WallLayers = merged; break;
                            case 2: t.ColLayers = merged; break;
                            case 3: t.HoleLayers = merged; break;
                            case 4: t.CantLayers = merged; break;
                            case 5: t.TextLayers = merged; break;
                        }
                    }
                    continue;
                }
                break;
            }
            using (doc.LockDocument()) t.Save(db);
            var sups = BuildSupports(db, t, out var edges);
            ed.WriteMessage($"\n用户模板已保存：识别到支座 {sups.Count} 根（双线 {sups.Count(s => !s.Single)} / 单线 {sups.Count(s => s.Single)}），悬挑/洞边线 {edges.Count} 段。");
        }

        private static List<Support> BuildSupports(Database db, SlabTemplate t, out List<Seg> edges)
        {
            var raw = SlabCad.Collect(db, t);
            var segs = SlabGeom.Merge(raw, 1.0, t.GapTol);
            var sups = SlabGeom.Recognize(segs, t.MinBeamW, t.MaxBeamW, t.GapTol, t.AllowSingleLine, t.SingleLineWidth);
            edges = segs.Where(s => s.Kind == 3 || s.Kind == 4).ToList();
            Trace.Log($"BuildSupports raw={raw.Count} merged={segs.Count} sups={sups.Count}");
            return sups;
        }

        // ---------------- SDZZJ 绘制支座钢筋 ----------------
        private void RunDraw()
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            var ed = doc.Editor; var db = doc.Database;
            var t = SlabTemplate.Load(db);
            if (t == null) { ed.WriteMessage($"\n当前图未识别用户模板，请先执行 {_settings.TplAlias}。"); return; }

            while (true)
            {
                var w = new DrawWindow(_settings);
                if (ShowModal(w) != true) return;
                _settings.Save(_settingsPath);
                if (w.OpenStyle) { if (ShowModal(new StyleWindow(_settings)) == true) _settings.Save(_settingsPath); continue; }
                break;
            }

            var sups = BuildSupports(db, t, out var edges);
            if (sups.Count == 0) { ed.WriteMessage("\n未识别到任何支座，请检查模板图层与梁宽范围。"); return; }

            var S = _settings;
            // 纸面 1mm 对应的图纸单位：按 1:1(mm) 绘图、出图比例 1:OutScale；绘图比例≠100 时按比值缩放
            double k = t.OutScale * (t.DrawScale > 0 ? 100.0 / t.DrawScale : 1) / 100.0 * 100.0 / 100.0;
            k = t.OutScale * (t.DrawScale > 0 ? 100.0 / t.DrawScale : 1.0) / 1.0;
            k = k / 1.0;
            double pick = Math.Max(t.MaxBeamW, 3 * S.TextHeight * k);
            while (true)
            {
                var pr = ed.GetPoint(new PromptPointOptions("\n点取支座（梁/墙）位置，回车结束") { AllowNone = true });
                if (pr.Status != PromptStatus.OK) break;
                var p = new V2(pr.Value.X, pr.Value.Y);
                var sup = SlabGeom.Nearest(sups, p, pick);
                if (sup == null) { ed.WriteMessage("\n该处未找到支座。"); continue; }
                try
                {
                    using (doc.LockDocument()) DrawOne(db, sups, sup, p, t, S, edges, k, S.Number);
                    if (S.UseNumber) S.Number++;
                    ed.UpdateScreen();
                }
                catch (Exception ex) { Trace.Log("DrawOne", ex); ed.WriteMessage("\n绘制失败：" + ex.Message); }
            }
            _settings.Save(_settingsPath);
        }

        /// <summary>单侧外伸（自支座中线起），flag: 0=无 1=板 2=悬挑 3=拉通。</summary>
        private static double SideLen(List<Support> sups, Support sup, V2 p, int side, SlabTemplate t, SlabSettings S,
            List<Seg> edges, out int flag, out double labelLen)
        {
            flag = 0; labelLen = 0;
            var sp = SlabGeom.Span(sups, sup, p, side, t.GapTol, S.MaxSpan, edges);
            if (sp.Found)
            {
                double span = S.NetSpan ? sp.Net : sp.Center;
                double ext = SlabGeom.RoundUp(span / S.OutFrac, S.LenMod);
                double fromCenter = S.NetSpan ? ext + sup.Width / 2 : ext;
                flag = 1;
                if (S.AutoThrough && 2 * ext >= sp.Net - 1e-6)
                {
                    flag = 3;
                    fromCenter = sp.Center;
                }
                labelLen = S.LabelMode == 1 ? fromCenter : fromCenter - sup.Width / 2;
                return fromCenter;
            }
            if (sp.Cantilever)
            {
                flag = 2;
                double L = sp.Center - S.CantCover;
                labelLen = S.LabelMode == 1 ? L : L - sup.Width / 2;
                return L;
            }
            return 0;
        }

        private static void DrawOne(Database db, List<Support> sups, Support sup, V2 p, SlabTemplate t, SlabSettings S,
            List<Seg> edges, double k, int num)
        {
            double L1 = SideLen(sups, sup, p, +1, t, S, edges, out int f1, out double lab1);
            double L2 = SideLen(sups, sup, p, -1, t, S, edges, out int f2, out double lab2);
            if (f1 == 0 && f2 == 0) throw new InvalidOperationException("支座两侧均未找到板（检查缺口容差/搜索上限）");
            if (S.AlignMax && f1 == 1 && f2 == 1)
            {
                double m = Math.Max(L1, L2); L1 = L2 = m;
                double lm = Math.Max(lab1, lab2); lab1 = lab2 = lm;
            }
            if (f1 == 0) { L1 = sup.Width / 2; lab1 = 0; }
            if (f2 == 0) { L2 = sup.Width / 2; lab2 = 0; }

            var o = sup.A + sup.Dir * (p - sup.A).Dot(sup.Dir);
            string spec = S.Spec; bool fromCalc = false;
            if (S.ReadCalc && SlabCalc.Provider != null)
            {
                var c = SlabCalc.Provider.Query(new Point3d(o.X, o.Y, 0), new Vector3d(sup.Dir.X, sup.Dir.Y, 0));
                if (c != null)
                {
                    fromCalc = true;
                    var cs = !string.IsNullOrEmpty(c.Spec) ? c.Spec : RebarSpec.Pick(c.AreaPerM, S.Spec);
                    spec = (S.SpecWhenLess && c.AreaPerM < RebarSpec.Area(S.Spec)) ? S.Spec : cs;
                }
            }
            int color = (S.ReadCalc && !fromCalc && S.OtherColorNoCalc && SlabCalc.Provider != null) ? S.NoCalcColor : 256;

            var n = sup.N; var d = sup.Dir;
            var e1 = o + n * L1; var e2 = o - n * L2;
            var h = d * (-S.HookLen * k);
            using (var tr = db.TransactionManager.StartTransaction())
            {
                SlabCad.EnsureLayer(tr, db, S.RebarLayer, S.RebarColor);
                SlabCad.EnsureLayer(tr, db, S.TextLayer, S.TextColor);
                var ms = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                var pl = new Polyline();
                pl.SetDatabaseDefaults();
                int i = 0;
                if (f2 != 0 && S.HookLen > 0) pl.AddVertexAt(i++, P2(e2 + h), 0, 0, 0);
                pl.AddVertexAt(i++, P2(e2), 0, 0, 0);
                pl.AddVertexAt(i++, P2(e1), 0, 0, 0);
                if (f1 != 0 && S.HookLen > 0) pl.AddVertexAt(i++, P2(e1 + h), 0, 0, 0);
                pl.ConstantWidth = S.PlineWidth * k;
                pl.Layer = S.RebarLayer; pl.ColorIndex = color;
                ms.AppendEntity(pl); tr.AddNewlyCreatedDBObject(pl, true);

                double th = S.TextHeight * k;
                double ang = Math.Atan2(n.Y, n.X);
                bool flip = ang > Math.PI / 2 + 1e-6 || ang <= -Math.PI / 2 + 1e-6;
                double ta = flip ? ang + Math.PI : ang;
                var up = flip ? d * -1 : d;
                // 钩在 -d 侧，文字放 +d/-d 中与钩相反一侧作为“上方”
                string label = (S.UsePrefix && !string.IsNullOrEmpty(S.Prefix) ? S.Prefix : "")
                               + RebarSpec.Symbol(S.Grade) + spec;
                if (S.UseNumber) label = "(" + num + ")" + label;
                var mid = o + n * ((L1 - L2) * 0.5);
                // 规格放钢筋“上方”（远离直钩一侧：+d），长度放直钩一侧
                var specSide = d;
                AddText(tr, ms, label, mid + specSide * (th * 0.5), th, ta,
                    S.TextLayer, Vector(up, specSide) ? TextVerticalMode.TextBottom : TextVerticalMode.TextTop);
                if (S.LabelMode != 2)
                {
                    var lenSide = d * -1;
                    var vm = Vector(up, lenSide) ? TextVerticalMode.TextBottom : TextVerticalMode.TextTop;
                    double off = S.LabelMode == 1 ? 0 : sup.Width / 2;
                    if (f1 != 0 && lab1 > 0) AddText(tr, ms, Fmt(lab1), o + n * (off + (L1 - off) * 0.5) + lenSide * (th * 0.5), th, ta, S.TextLayer, vm);
                    if (f2 != 0 && lab2 > 0) AddText(tr, ms, Fmt(lab2), o - n * (off + (L2 - off) * 0.5) + lenSide * (th * 0.5), th, ta, S.TextLayer, vm);
                }
                tr.Commit();
            }
        }

        static bool Vector(V2 up, V2 side) => up.Dot(side) > 0;
        static string Fmt(double v) => Math.Round(v).ToString("0");
        static Point2d P2(V2 v) => new Point2d(v.X, v.Y);

        static void AddText(Transaction tr, BlockTableRecord ms, string s, V2 pos, double h, double ang, string layer, TextVerticalMode vm)
        {
            var t = new DBText();
            t.SetDatabaseDefaults();
            t.TextString = s; t.Height = h; t.Rotation = ang; t.Layer = layer; t.ColorIndex = 256;
            t.HorizontalMode = TextHorizontalMode.TextCenter; t.VerticalMode = vm;
            t.Position = new Point3d(pos.X, pos.Y, 0);
            t.AlignmentPoint = new Point3d(pos.X, pos.Y, 0);
            ms.AppendEntity(t); tr.AddNewlyCreatedDBObject(t, true);
            t.AdjustAlignment(ms.Database);
        }

        // ---- IDTExtension 其余成员 ----
        public Version LimitedVersion => new Version("4.0.0.0");
        public Version Version => new Version("1.0.0.0");
        public string Name => "板支座钢筋";
        public string Description => "识别用户模板(SBYHMB) + 绘制支座钢筋(SDZZJ)，复刻探索者行为；支持梁单线、角部缺口容差";
        public string Author => "OranceTools";
        public string Copyright => "Ⓒ2026";
        public string Url => "";

        public UserControl HeaderView => BuildHeaderView();
        public UserControl SettingView => new SlabSettingsView(this);

        public RelayCommand Command => new RelayCommand((Action)delegate
        { try { global::Class.CommandClick.SendCommand(_settings.DrawAlias, true); } catch { } });

        private UserControl BuildHeaderView()
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 2, 6, 2), Background = Brushes.Transparent, Cursor = Cursors.Hand };
            sp.Children.Add(new Image { Source = Icon, Width = 18, Height = 18, Margin = new Thickness(0, 0, 6, 0) });
            sp.Children.Add(new TextBlock { Text = Name, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
            sp.MouseLeftButtonDown += (s, e) =>
            {
                try { global::Class.CommandClick.SendCommand(_settings.DrawAlias, true); }
                catch (Exception ex) { Trace.Log("Header 点击", ex); }
            };
            return new UserControl { Content = sp };
        }

        private static DrawingGroup _icon; private static ImageSource _img;
        private static void EnsureIcon()
        {
            if (_icon != null) return;
            var g = new DrawingGroup();
            void Add(string data, string fill, string stroke, double th)
            {
                var geo = Geometry.Parse(data); geo.Freeze();
                Brush f = fill == null ? null : new SolidColorBrush((Color)ColorConverter.ConvertFromString(fill)); f?.Freeze();
                var pen = new Pen(new SolidColorBrush((Color)ColorConverter.ConvertFromString(stroke)), th); pen.Freeze();
                var dg = new GeometryDrawing(f, pen, geo); dg.Freeze(); g.Children.Add(dg);
            }
            Add("M10,3 H14 V21 H10 Z", "#9AA5B1", "#6B7785", 0.8);
            Add("M3,11 V8 H21 V11", null, "#D9363E", 1.8);
            g.Freeze(); _icon = g;
            var img = new DrawingImage(g); img.Freeze(); _img = img;
        }
        public ImageSource Icon { get { EnsureIcon(); return _img; } }
        public DrawingGroup IconDrawing { get { EnsureIcon(); return _icon; } }
        public string IconText { get; set; } = "ZZ";
        public string Guid { get; } = "7D41A2E9-5C3B-4E8F-A1D6-2B9C0E4F7A15";
        public string DxtFilePath { get; set; }
        public string Date { get; set; } = "2026/11/26";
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
