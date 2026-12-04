// ============================================================================
//  MBatchPlotExt —— 图框型（图框信息录入 + 批量打印到文件（图框型））
//  · 图框定义：块名（动态块取有效名）、排序优先等级、命名规则（ABCDEFT）、
//    各信息框（A图号 B版次 C图名 D日期 E信息1 F信息2）在块定义坐标下的范围、
//    可选打印范围调整。存于 %APPDATA%\MBatchPlotExt\frames.xml，可导入导出。
//  · 图框型批打：按定义识别图框→读取信息框内 Text/MText/属性→按规则命名→
//    按等级+图号排序→重复图号/文件名标红→可批量改版次/日期/图号重排（写回图纸）
//    →导出目录（CSV，Excel 可直接打开）→打印/合并 PDF。
// ============================================================================

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Xml.Serialization;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace MBatchPlotExt
{
    public class FieldBox
    {
        public string Key;              // A B C D E F
        public double X1, Y1, X2, Y2;   // 块定义坐标
    }

    public class FrameDef
    {
        public string BlockName = "";
        public int SortLevel = 1;
        public string NameRule = "A-C";
        public List<FieldBox> Boxes = new List<FieldBox>();
        public bool HasRange;           // 调整的打印范围（块定义坐标）
        public double RX1, RY1, RX2, RY2;
    }

    public class FrameLib
    {
        public List<FrameDef> Frames = new List<FrameDef>();
        static string F => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MBatchPlotExt", "frames.xml");
        static FrameLib _inst;
        public static FrameLib Inst => _inst ?? (_inst = Load(F) ?? new FrameLib());
        public static void Reset() => _inst = null;
        public static FrameLib Load(string f)
        {
            try { if (!File.Exists(f)) return null; using (var s = File.OpenRead(f)) return (FrameLib)new XmlSerializer(typeof(FrameLib)).Deserialize(s); }
            catch (Exception ex) { Trace.Log("FrameLib.Load", ex); return null; }
        }
        public void Save(string f = null)
        {
            f = f ?? F;
            Directory.CreateDirectory(Path.GetDirectoryName(f));
            using (var s = File.Create(f)) new XmlSerializer(typeof(FrameLib)).Serialize(s, this);
        }
        public FrameDef Find(string name) => Frames.FirstOrDefault(x => string.Equals(x.BlockName, name, StringComparison.OrdinalIgnoreCase));
    }

    public partial class Sheet
    {
        public Dictionary<string, string> Fields = new Dictionary<string, string>();
        public Dictionary<string, ObjectId> FieldIds = new Dictionary<string, ObjectId>();
        public FrameDef Def;
        bool _dup;
        public bool Dup { get => _dup; set { _dup = value; On(nameof(Dup)); } }
        string Get(string k) => Fields.TryGetValue(k, out var v) ? v : "";
        void Set(string k, string v) { Fields[k] = v ?? ""; On(FieldProp(k)); }
        static string FieldProp(string k) => k == "A" ? nameof(DrawNo) : k == "B" ? nameof(Rev) : k == "C" ? nameof(Title) : k == "D" ? nameof(DateText) : k == "E" ? nameof(Info1) : nameof(Info2);
        public string DrawNo { get => Get("A"); set => Set("A", value); }
        public string Rev { get => Get("B"); set => Set("B", value); }
        public string Title { get => Get("C"); set => Set("C", value); }
        public string DateText { get => Get("D"); set => Set("D", value); }
        public string Info1 { get => Get("E"); set => Set("E", value); }
        public string Info2 { get => Get("F"); set => Set("F", value); }
        public int SortLevel => Def?.SortLevel ?? 99;
    }

    internal static class FrameTool
    {
        public static readonly string[] Keys = { "A", "B", "C", "D", "E", "F" };
        public static readonly string[] KeyNames = { "图号", "版次", "图名", "日期", "信息1", "信息2" };

        public static string EffName(Transaction tr, BlockReference br)
        {
            var id = br.IsDynamicBlock ? br.DynamicBlockTableRecord : br.BlockTableRecord;
            return ((BlockTableRecord)tr.GetObject(id, OpenMode.ForRead)).Name;
        }

        // ---------------------------------------------------------------
        //  图框信息录入（命令行）
        // ---------------------------------------------------------------
        public static void Entry(Editor ed)
        {
            var lib = FrameLib.Inst;
            while (true)
            {
                ed.WriteMessage($"\n已录入图框 {lib.Frames.Count} 个：" + string.Join("，", lib.Frames.Select(f => $"{f.BlockName}(等级{f.SortLevel},规则{f.NameRule})")));
                var ko = new PromptKeywordOptions("\n图框信息 [新建(N)/删除(D)/导入(I)/导出(E)/说明(H)]", "N D I E H") { AllowNone = true };
                var kr = ed.GetKeywords(ko);
                if (kr.Status != PromptStatus.OK) return;
                try
                {
                    switch (kr.StringResult)
                    {
                        case "N": New(ed, lib); break;
                        case "D":
                            var so = new PromptStringOptions("\n要删除的图框块名:") { AllowSpaces = true };
                            var sr = ed.GetString(so);
                            if (sr.Status == PromptStatus.OK && lib.Find(sr.StringResult) is FrameDef d) { lib.Frames.Remove(d); lib.Save(); ed.WriteMessage("\n已删除。"); }
                            break;
                        case "I":
                            {
                                var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "图框信息|*.xml" };
                                if (dlg.ShowDialog() == true && FrameLib.Load(dlg.FileName) is FrameLib im)
                                {
                                    foreach (var f in im.Frames) { var old = lib.Find(f.BlockName); if (old != null) lib.Frames.Remove(old); lib.Frames.Add(f); }
                                    lib.Save(); ed.WriteMessage($"\n导入 {im.Frames.Count} 个图框。");
                                }
                                break;
                            }
                        case "E":
                            {
                                var dlg = new Microsoft.Win32.SaveFileDialog { Filter = "图框信息|*.xml", FileName = "图框信息.xml" };
                                if (dlg.ShowDialog() == true) { lib.Save(dlg.FileName); ed.WriteMessage("\n已导出。"); }
                                break;
                            }
                        case "H":
                            ed.WriteMessage("\n命名规则：A图号 B版次 C图名 D日期 E信息1 F信息2 T图幅；字母本身连写两次，如 AA 表示 A。" +
                                            "\n图框为固定图块（支持动态块，录入任意一个即可），信息可为 Text、MText 或块属性。");
                            break;
                    }
                }
                catch (Exception ex) { Trace.Log("Entry", ex); ed.WriteMessage("\n出错：" + ex.Message); }
            }
        }

        static void New(Editor ed, FrameLib lib)
        {
            var eo = new PromptEntityOptions("\n选择图框图块:");
            eo.SetRejectMessage("\n必须是图块。"); eo.AddAllowedClass(typeof(BlockReference), false);
            var er = ed.GetEntity(eo);
            if (er.Status != PromptStatus.OK) return;
            var db = ed.Document.Database;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var br = (BlockReference)tr.GetObject(er.ObjectId, OpenMode.ForRead);
                string name = EffName(tr, br);
                var inv = br.BlockTransform.Inverse();
                var old = lib.Find(name);
                var def = new FrameDef { BlockName = name };
                if (old != null)
                {
                    var k = ed.GetKeywords(new PromptKeywordOptions($"\n图框 {name} 已录入 [覆盖(O)/取消(C)]", "O C"));
                    if (k.Status != PromptStatus.OK || k.StringResult != "O") return;
                }
                // 从已录图框复制信息（以右下角为基准）
                if (lib.Frames.Count > 0)
                {
                    var cs = ed.GetString(new PromptStringOptions("\n从已录图框复制信息，输入其块名（回车跳过）:") { AllowSpaces = true });
                    if (cs.Status == PromptStatus.OK && lib.Find(cs.StringResult) is FrameDef src && src != old)
                    {
                        var e2 = GetLocalExt(tr, br);
                        var srcBtr = FindBtr(tr, db, src.BlockName);
                        if (srcBtr != null)
                        {
                            var se = LocalExt(tr, srcBtr);
                            double dx = e2.MaxPoint.X - se.MaxPoint.X, dy = e2.MinPoint.Y - se.MinPoint.Y;
                            def.NameRule = src.NameRule; def.SortLevel = src.SortLevel;
                            def.Boxes = src.Boxes.Select(b => new FieldBox { Key = b.Key, X1 = b.X1 + dx, X2 = b.X2 + dx, Y1 = b.Y1 + dy, Y2 = b.Y2 + dy }).ToList();
                            ed.WriteMessage("\n已复制命名规则、等级与信息框。");
                        }
                    }
                }
                if (def.Boxes.Count == 0)
                {
                    for (int i = 0; i < Keys.Length; i++)
                    {
                        var p1 = ed.GetPoint(new PromptPointOptions($"\n点取{KeyNames[i]}({Keys[i]})范围第一点（回车跳过）:") { AllowNone = true });
                        if (p1.Status == PromptStatus.None) continue;
                        if (p1.Status != PromptStatus.OK) return;
                        var p2 = ed.GetCorner("\n对角点:", p1.Value);
                        if (p2.Status != PromptStatus.OK) return;
                        var a = p1.Value.TransformBy(inv); var b = p2.Value.TransformBy(inv);
                        def.Boxes.Add(new FieldBox { Key = Keys[i], X1 = Math.Min(a.X, b.X), Y1 = Math.Min(a.Y, b.Y), X2 = Math.Max(a.X, b.X), Y2 = Math.Max(a.Y, b.Y) });
                    }
                }
                var lv = ed.GetInteger(new PromptIntegerOptions($"\n排序优先等级 <{def.SortLevel}>:") { AllowNone = true, LowerLimit = 0, DefaultValue = def.SortLevel, UseDefaultValue = true });
                if (lv.Status == PromptStatus.OK) def.SortLevel = lv.Value;
                var nr = ed.GetString(new PromptStringOptions($"\n文件命名规则（A图号 B版次 C图名 D日期 E信息1 F信息2 T图幅）<{def.NameRule}>:") { AllowSpaces = true, DefaultValue = def.NameRule, UseDefaultValue = true });
                if (nr.Status == PromptStatus.OK && nr.StringResult.Length > 0) def.NameRule = nr.StringResult;
                foreach (var ch in RuleKeys(def.NameRule))
                    if (ch != "T" && !def.Boxes.Any(b => b.Key == ch))
                        ed.WriteMessage($"\n注意：文件命名中包含 {ch}，但未点取其范围。");
                var ar = ed.GetKeywords(new PromptKeywordOptions("\n调整图框的打印范围？[是(Y)/否(N)]", "Y N") { AllowNone = true });
                if (ar.Status == PromptStatus.OK && ar.StringResult == "Y")
                {
                    var p1 = ed.GetPoint("\n打印范围第一点:");
                    if (p1.Status == PromptStatus.OK)
                    {
                        var p2 = ed.GetCorner("\n对角点:", p1.Value);
                        if (p2.Status == PromptStatus.OK)
                        {
                            var a = p1.Value.TransformBy(inv); var b = p2.Value.TransformBy(inv);
                            def.HasRange = true; def.RX1 = Math.Min(a.X, b.X); def.RY1 = Math.Min(a.Y, b.Y); def.RX2 = Math.Max(a.X, b.X); def.RY2 = Math.Max(a.Y, b.Y);
                        }
                    }
                }
                if (old != null) lib.Frames.Remove(old);
                lib.Frames.Add(def); lib.Save();
                ed.WriteMessage($"\n图框 {name} 录入完成（信息框 {def.Boxes.Count} 个）。");
                tr.Commit();
            }
        }

        internal static BlockTableRecord FindBtr(Transaction tr, Database db, string name)
        {
            var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            return bt.Has(name) ? (BlockTableRecord)tr.GetObject(bt[name], OpenMode.ForRead) : null;
        }
        internal static Extents3d LocalExt(Transaction tr, BlockTableRecord btr)
        {
            var x = new Extents3d(); bool any = false;
            foreach (ObjectId id in btr)
                if (tr.GetObject(id, OpenMode.ForRead) is Entity e && !(e is AttributeDefinition))
                    try { x.AddExtents(e.GeometricExtents); any = true; } catch { }
            return any ? x : new Extents3d(Point3d.Origin, Point3d.Origin);
        }
        internal static Extents3d GetLocalExt(Transaction tr, BlockReference br) =>
            LocalExt(tr, (BlockTableRecord)tr.GetObject(br.BlockTableRecord, OpenMode.ForRead));

        public static IEnumerable<string> RuleKeys(string rule)
        {
            for (int i = 0; i < rule.Length; i++)
            {
                var c = rule[i].ToString();
                if ("ABCDEFT".Contains(c))
                {
                    if (i + 1 < rule.Length && rule[i + 1] == rule[i]) { i++; continue; }
                    yield return c;
                }
            }
        }

        public static string ApplyRule(Sheet s)
        {
            string rule = s.Def?.NameRule ?? "A-C";
            var sb = new StringBuilder();
            for (int i = 0; i < rule.Length; i++)
            {
                char c = rule[i];
                if ("ABCDEFT".IndexOf(c) >= 0)
                {
                    if (i + 1 < rule.Length && rule[i + 1] == c) { sb.Append(c); i++; continue; }
                    if (c == 'T') sb.Append(s.Paper);
                    else sb.Append(s.Fields.TryGetValue(c.ToString(), out var v) ? v : "");
                }
                else sb.Append(c);
            }
            return MBatchPlotClass.Opts.Prefix + sb.ToString().Trim() + MBatchPlotClass.Opts.Suffix;
        }

        // ---------------------------------------------------------------
        //  识别图框 + 读取信息
        // ---------------------------------------------------------------
        public static List<Sheet> Collect(Transaction tr, IEnumerable<ObjectId> ids, string layout)
        {
            var lib = FrameLib.Inst;
            var res = new List<Sheet>();
            var owners = new Dictionary<ObjectId, List<Entity>>();
            foreach (var id in ids)
            {
                if (!(tr.GetObject(id, OpenMode.ForRead) is BlockReference br)) continue;
                var def = lib.Find(EffName(tr, br));
                if (def == null) continue;
                var m = br.BlockTransform;
                Extents3d ext;
                if (def.HasRange) ext = Box(m, def.RX1, def.RY1, def.RX2, def.RY2);
                else if (!FrameOutline(tr, br, out ext)) continue;
                var s = new Sheet { Min = ext.MinPoint, Max = ext.MaxPoint, Def = def, LayoutName = layout,
                    BlockScale = Math.Abs(br.ScaleFactors.X) > 0 ? Math.Abs(br.ScaleFactors.X) : 1, Source = "图框:" + def.BlockName };
                s.Scale = AutoScale(ext.MaxPoint.X - ext.MinPoint.X, ext.MaxPoint.Y - ext.MinPoint.Y, s.BlockScale);
                if (!owners.TryGetValue(br.OwnerId, out var ents))
                {
                    var btr = (BlockTableRecord)tr.GetObject(br.OwnerId, OpenMode.ForRead);
                    ents = btr.Cast<ObjectId>().Select(x => tr.GetObject(x, OpenMode.ForRead) as Entity)
                              .Where(e => e is DBText || e is MText).ToList();
                    owners[br.OwnerId] = ents;
                }
                var atts = br.AttributeCollection.Cast<ObjectId>().Select(x => (Entity)tr.GetObject(x, OpenMode.ForRead)).ToList();
                foreach (var b in def.Boxes)
                {
                    var r = Box(m, b.X1, b.Y1, b.X2, b.Y2);
                    var hits = atts.Concat(ents).Where(e => In(r, Center(e)))
                                   .Select(e => (e, c: Center(e))).OrderByDescending(x => Math.Round(x.c.Y, 3)).ThenBy(x => x.c.X).ToList();
                    if (hits.Count == 0) continue;
                    s.Fields[b.Key] = string.Join(" ", hits.Select(h => TextOf(h.e)).Where(t => t.Length > 0));
                    if (hits.Count == 1) s.FieldIds[b.Key] = hits[0].e.ObjectId;
                }
                Trace.Log($"frame {def.BlockName} ext=({ext.MinPoint.X:0.##},{ext.MinPoint.Y:0.##})-({ext.MaxPoint.X:0.##},{ext.MaxPoint.Y:0.##}) blockScale={s.BlockScale} scale=1:{s.Scale}");
                res.Add(s);
            }
            return res;
        }

        /// <summary>
        /// 图框外轮廓：块定义中面积最大的矩形多段线（或可见实体范围，排除属性定义/不可见对象），
        /// 再变换到图块位置。避免 GeometricExtents 把动态块隐藏对象、远处杂物算进去导致范围过大。
        /// </summary>
        internal static bool FrameOutline(Transaction tr, BlockReference br, out Extents3d ext)
        {
            ext = new Extents3d();
            try
            {
                var btr = (BlockTableRecord)tr.GetObject(br.BlockTableRecord, OpenMode.ForRead);
                double best = 0; Extents3d bx = new Extents3d(); var all = new Extents3d(); bool any = false;
                foreach (ObjectId id in btr)
                {
                    if (!(tr.GetObject(id, OpenMode.ForRead) is Entity e) || e is AttributeDefinition || !e.Visible) continue;
                    Extents3d x; try { x = e.GeometricExtents; } catch { continue; }
                    all.AddExtents(x); any = true;
                    if (e is Polyline pl && pl.NumberOfVertices >= 4 && (pl.Closed || pl.NumberOfVertices == 5))
                    {
                        double ar = (x.MaxPoint.X - x.MinPoint.X) * (x.MaxPoint.Y - x.MinPoint.Y);
                        if (ar > best) { best = ar; bx = x; }
                    }
                }
                if (!any) { ext = br.GeometricExtents; return true; }
                double allA = (all.MaxPoint.X - all.MinPoint.X) * (all.MaxPoint.Y - all.MinPoint.Y);
                var use = best > allA * 0.5 ? bx : all;   // 矩形外框占绝大部分时用外框
                ext = Box(br.BlockTransform, use.MinPoint.X, use.MinPoint.Y, use.MaxPoint.X, use.MaxPoint.Y);
                return true;
            }
            catch (Exception ex)
            {
                Trace.Log("FrameOutline", ex);
                try { ext = br.GeometricExtents; return true; } catch { return false; }
            }
        }

        static readonly double[] Scales = { 1, 2, 2.5, 5, 10, 15, 20, 25, 30, 40, 50, 60, 75, 80, 100, 120, 125, 150, 200, 250, 300, 400, 500, 600, 750, 800, 1000, 1200, 1500, 2000, 2500, 3000, 5000, 10000 };
        static readonly double[,] Iso = { { 841, 1189 }, { 594, 841 }, { 420, 594 }, { 297, 420 }, { 210, 297 } };

        /// <summary>
        /// 自动判定打印比例：在常用比例中找使图框尺寸落到标准图幅（A0~A4，长边可按 1/4 加长）的那个；
        /// 优先图块缩放系数本身，找不到时用短边最接近的图幅。
        /// </summary>
        internal static double AutoScale(double w, double h, double blockScale)
        {
            double a = Math.Min(w, h), b = Math.Max(w, h);
            bool Fit(double sc)
            {
                double x = a / sc, y = b / sc;
                for (int i = 0; i < 5; i++)
                {
                    if (Math.Abs(x - Iso[i, 0]) > Iso[i, 0] * 0.01 + 1) continue;
                    double k = y / Iso[i, 1];
                    if (Math.Abs(k - 1) < 0.01) return true;
                    if (k > 1 && Math.Abs(k * 4 - Math.Round(k * 4)) < 0.04) return true;   // 加长 1/4 倍数
                }
                // 竖放 A 系列短边作长边的特殊情况（如 A4 竖向）已含在 a/b 规范化里
                return false;
            }
            if (blockScale > 0 && Fit(blockScale)) return blockScale;
            foreach (var sc in Scales) if (Fit(sc)) return sc;
            // 兜底：短边按 A 系列最接近的比例
            double best = blockScale > 0 ? blockScale : 1, err = double.MaxValue;
            foreach (var sc in Scales)
                for (int i = 0; i < 5; i++)
                {
                    double e = Math.Abs(a / sc - Iso[i, 0]) / Iso[i, 0];
                    if (e < err) { err = e; best = sc; }
                }
            return err < 0.05 ? best : (blockScale > 0 ? blockScale : 1);
        }

        static Extents3d Box(Matrix3d m, double x1, double y1, double x2, double y2)
        {
            var e = new Extents3d();
            foreach (var p in new[] { new Point3d(x1, y1, 0), new Point3d(x2, y1, 0), new Point3d(x1, y2, 0), new Point3d(x2, y2, 0) })
                e.AddPoint(p.TransformBy(m));
            return e;
        }
        static bool In(Extents3d r, Point3d p) => p.X >= r.MinPoint.X && p.X <= r.MaxPoint.X && p.Y >= r.MinPoint.Y && p.Y <= r.MaxPoint.Y;
        static Point3d Center(Entity e)
        {
            try { var x = e.GeometricExtents; return x.MinPoint + (x.MaxPoint - x.MinPoint) / 2; }
            catch { return e is DBText t ? t.Position : e is MText mt ? mt.Location : Point3d.Origin; }
        }
        public static string TextOf(Entity e)
        {
            switch (e)
            {
                case AttributeReference a: return (a.IsMTextAttribute ? a.MTextAttribute.Text : a.TextString).Trim();
                case DBText t: return t.TextString.Trim();
                case MText m: return m.Text.Replace("\r", "").Replace("\n", " ").Trim();
            }
            return "";
        }

        /// <summary>写回图纸（命令上下文内调用）。</summary>
        public static int WriteBack(Database db, List<(ObjectId id, string text)> edits)
        {
            int n = 0;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                foreach (var (id, text) in edits)
                {
                    try
                    {
                        var e = tr.GetObject(id, OpenMode.ForWrite);
                        if (e is AttributeReference a) { if (a.IsMTextAttribute) { var mt = a.MTextAttribute; mt.Contents = text; a.MTextAttribute = mt; } else a.TextString = text; a.AdjustAlignment(db); }
                        else if (e is DBText t) { t.TextString = text; t.AdjustAlignment(db); }
                        else if (e is MText m) m.Contents = text;
                        n++;
                    }
                    catch (Exception ex) { Trace.Log("WriteBack", ex); }
                }
                tr.Commit();
            }
            return n;
        }

        // 自然排序键：数字段补零
        public static string NatKey(string s) => Regex.Replace(s ?? "", @"\d+", m => m.Value.PadLeft(10, '0'));

        public static void MarkDup(IList<Sheet> items)
        {
            var dn = items.Where(x => x.DrawNo.Length > 0).GroupBy(x => x.DrawNo).Where(g => g.Count() > 1).SelectMany(g => g).ToHashSet();
            var fn = items.GroupBy(x => x.FileName ?? "", StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).SelectMany(g => g).ToHashSet();
            foreach (var x in items) x.Dup = dn.Contains(x) || fn.Contains(x);
        }
    }

    // ------------------------------------------------------------------------
    //  图框型批量打印窗口
    // ------------------------------------------------------------------------
    public class FrameBatchWindow : Window
    {
        public List<Sheet> Result = new List<Sheet>();
        /// <summary>需要写回图纸的修改（版次/日期/图号等）。</summary>
        public List<(ObjectId, string)> Edits = new List<(ObjectId, string)>();
        public bool WriteOnly;
        readonly ObservableCollection<Sheet> _items;
        readonly PlotOptions _o;
        readonly DataGrid _grid;
        readonly TextBlock _status;
        readonly Dictionary<Sheet, Dictionary<string, string>> _orig;

        public FrameBatchWindow(List<Sheet> sheets, PlotOptions o)
        {
            // 统一主题：自包含主题包（B 打底）+ 宿主字典（A 增强）
            global::DuotabUi.UiKit.MergeTheme(this);
            _o = o; _items = new ObservableCollection<Sheet>(sheets);
            _orig = sheets.ToDictionary(s => s, s => new Dictionary<string, string>(s.Fields));
            Title = "批量打印到文件（图框型）"; Width = 1000; Height = 600; WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = false; FontSize = 12; Theme.Merge(this);
            Dispatcher.UnhandledException += (s, e) => { Trace.Log("UI", e.Exception); e.Handled = true; };

            _grid = new DataGrid
            {
                ItemsSource = _items, AutoGenerateColumns = false, CanUserAddRows = false, CanUserSortColumns = true,
                SelectionMode = DataGridSelectionMode.Extended, HeadersVisibility = DataGridHeadersVisibility.Column,
                GridLinesVisibility = DataGridGridLinesVisibility.Horizontal, RowHeight = 24, Background = Brushes.White,
                HorizontalGridLinesBrush = new SolidColorBrush(Color.FromRgb(0xE6, 0xE6, 0xE6)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xE0, 0xE0, 0xE0)),
            };
            var rs = new Style(typeof(DataGridRow));
            var tg = new DataTrigger { Binding = new Binding("Dup"), Value = true };
            tg.Setters.Add(new Setter(Control.ForegroundProperty, Brushes.Red));
            rs.Triggers.Add(tg); _grid.RowStyle = rs;

            DataGridTextColumn Col(string h, string p, double w, bool ro = false) =>
                new DataGridTextColumn { Header = h, Binding = new Binding(p) { Mode = ro ? BindingMode.OneWay : BindingMode.TwoWay }, IsReadOnly = ro, Width = w };
            _grid.Columns.Add(Col("序号", "Index", 44, true));
            var colNo = Col("图号 ▾", "DrawNo", 110); _grid.Columns.Add(colNo);
            _grid.Columns.Add(Col("图名", "Title", 180));
            var colRev = Col("版次 ▾", "Rev", 60); _grid.Columns.Add(colRev);
            var colDate = Col("日期 ▾", "DateText", 90); _grid.Columns.Add(colDate);
            _grid.Columns.Add(Col("纸张", "Paper", 64, true));
            var colSc = Col("比例 ▾", "Scale", 60); _grid.Columns.Add(colSc);
            _grid.Columns.Add(new DataGridTextColumn { Header = "文件名", Binding = new Binding("FileName"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
            _grid.Columns.Add(Col("备注", "Source", 110, true));

            _grid.CellEditEnding += (s, e) => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (e.Row.Item is Sheet sh)
                {
                    if (e.Column != _grid.Columns[7]) { Paper(sh); sh.FileName = FrameTool.ApplyRule(sh); }
                }
                FrameTool.MarkDup(_items); UpdateStatus();
            }));
            // 表头点击：图号重排 / 统一改版次、日期、比例
            _grid.Sorting += (s, e) =>
            {
                var sel = _grid.SelectedItems.Count > 1 ? _grid.SelectedItems.Cast<Sheet>().OrderBy(x => _items.IndexOf(x)).ToList() : _items.ToList();
                if (e.Column == colNo) { e.Handled = true; Renumber(sel); }
                else if (e.Column == colRev) { e.Handled = true; SetAll(sel, "B", "统一修改版次"); }
                else if (e.Column == colDate) { e.Handled = true; SetAll(sel, "D", "统一修改日期", DateTime.Now.ToString("yyyy.MM.dd")); }
                else if (e.Column == colSc)
                {
                    e.Handled = true;
                    var v = Ask("统一修改打印比例 1:", "1");
                    if (v != null && double.TryParse(v, out var d) && d > 0) foreach (var x in sel) { x.Scale = d; Paper(x); x.FileName = FrameTool.ApplyRule(x); }
                }
                FrameTool.MarkDup(_items); UpdateStatus();
            };

            var cm = new ContextMenu();
            cm.SetResourceReference(FrameworkElement.StyleProperty, "ContextMenuStyle");
            cm.Items.Add(Mi("纸张统计", (s, e) => PaperStats()));
            cm.Items.Add(Mi("导出目录至 Excel", (s, e) => Export(true)));
            cm.Items.Add(Mi("导出文件清单至 Excel", (s, e) => Export(false)));
            cm.Items.Add(new Separator());
            cm.Items.Add(Mi("图号重排（所选）…", (s, e) => { Renumber(SelOrAll()); FrameTool.MarkDup(_items); }));
            cm.Items.Add(Mi("修改版次（所选）…", (s, e) => SetAll(SelOrAll(), "B", "修改版次")));
            cm.Items.Add(Mi("修改日期（所选）…", (s, e) => SetAll(SelOrAll(), "D", "修改日期", DateTime.Now.ToString("yyyy.MM.dd"))));
            cm.Items.Add(Mi("按规则重新命名", (s, e) => { foreach (var x in _items) x.FileName = FrameTool.ApplyRule(x); FrameTool.MarkDup(_items); }));
            cm.Items.Add(new Separator());
            cm.Items.Add(Mi("删除所选", (s, e) => { foreach (var x in _grid.SelectedItems.Cast<Sheet>().ToList()) _items.Remove(x); Reindex(); }));
            cm.Items.Add(Mi("上移", (s, e) => Move(-1)));
            cm.Items.Add(Mi("下移", (s, e) => Move(1)));
            _grid.ContextMenu = cm;

            _status = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0), Foreground = Brushes.DimGray };
            var bottom = new DockPanel { Margin = new Thickness(0, 8, 0, 0), LastChildFill = false };
            DockPanel.SetDock(_status, Dock.Left); bottom.Children.Add(_status);
            var sortBox = new ComboBox { Width = 150, Height = 24, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            Theme.Cb(sortBox);
            foreach (var t in new[] { "按图号", "按等级+图号", "按图名", "按位置（先行后列）", "按位置（先列后行）" }) sortBox.Items.Add(t);
            sortBox.SelectedIndex = 1;
            sortBox.SelectionChanged += (s, e) => { Resort(sortBox.SelectedIndex); };
            var sortRow = Theme.Row(new TextBlock { Text = "打印顺序", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 4, 0) }, sortBox);
            DockPanel.SetDock(sortRow, Dock.Left); bottom.Children.Add(sortRow);
            var btns = Theme.Row(
                Theme.Button(this, "设置…", (s, e) =>
                {
                    if (new SettingsWindow(_o) { Owner = this }.ShowDialog() == true)
                    { foreach (var x in _items) { Paper(x); x.FileName = FrameTool.ApplyRule(x); } FrameTool.MarkDup(_items); UpdateStatus(); }
                }),
                Theme.Button(this, "仅写回图纸", (s, e) => { CollectEdits(); WriteOnly = true; DialogResult = true; }, 90),
                Theme.Button(this, "打印所选", (s, e) => Finish(ViewOrder(_grid.SelectedItems.Cast<Sheet>()))),
                Theme.Button(this, "全部打印", (s, e) => Finish(ViewOrder(_items)), 90),
                Theme.Button(this, "取消", (s, e) => DialogResult = false));
            DockPanel.SetDock(btns, Dock.Right); bottom.Children.Add(btns);
            var root = new DockPanel { Margin = new Thickness(10) };
            DockPanel.SetDock(bottom, Dock.Bottom); root.Children.Add(bottom); root.Children.Add(_grid);
            Content = root;
            FrameTool.MarkDup(_items); UpdateStatus();
        }

        /// <summary>按指定方式重排列表（打印顺序 = 列表顺序）。</summary>
        void Resort(int mode)
        {
            IEnumerable<Sheet> q;
            switch (mode)
            {
                case 0: q = _items.OrderBy(x => FrameTool.NatKey(x.DrawNo)); break;
                case 2: q = _items.OrderBy(x => FrameTool.NatKey(x.Title)); break;
                case 3: q = FrameFinder.Sort(_items.ToList(), 0); break;
                case 4: q = FrameFinder.Sort(_items.ToList(), 1); break;
                default: q = _items.OrderBy(x => x.SortLevel).ThenBy(x => FrameTool.NatKey(x.DrawNo)); break;
            }
            var list = q.ToList();
            _grid.Items.SortDescriptions.Clear();
            _items.Clear(); foreach (var x in list) _items.Add(x);
            Reindex();
        }

        /// <summary>列表当前显示顺序（含用户点表头排序后的顺序）。</summary>
        List<Sheet> ViewOrder(IEnumerable<Sheet> pick)
        {
            var set = new HashSet<Sheet>(pick);
            return _grid.Items.Cast<object>().OfType<Sheet>().Where(set.Contains).ToList();
        }

        List<Sheet> SelOrAll() => _grid.SelectedItems.Count > 0 ? _grid.SelectedItems.Cast<Sheet>().OrderBy(x => _items.IndexOf(x)).ToList() : _items.ToList();
        static MenuItem Mi(string h, RoutedEventHandler c) { var m = new MenuItem { Header = h }; m.SetResourceReference(FrameworkElement.StyleProperty, "MenuItemStyle"); m.Click += c; return m; }
        void Paper(Sheet s) { Plotter.MatchMedia(Plotter.Device(_o.Type), s.W, s.H, out var l); s.Paper = l; }

        void SetAll(List<Sheet> list, string key, string prompt, string def = "")
        {
            var v = Ask(prompt + "：", def.Length > 0 ? def : (list.Count > 0 && list[0].Fields.TryGetValue(key, out var cur) ? cur : ""));
            if (v == null) return;
            foreach (var x in list) { if (key == "B") x.Rev = v; else x.DateText = v; x.FileName = FrameTool.ApplyRule(x); }
            FrameTool.MarkDup(_items);
        }

        /// <summary>图号重排：保留图号中最后一段数字之前的前缀，从起始号连续编号，位数不变。</summary>
        void Renumber(List<Sheet> list)
        {
            if (list.Count == 0) return;
            var first = list[0].DrawNo;
            var m = Regex.Match(first, @"^(.*?)(\d+)(\D*)$");
            string pre = m.Success ? m.Groups[1].Value : first + "-", suf = m.Success ? m.Groups[3].Value : "";
            int width = m.Success ? m.Groups[2].Value.Length : 2;
            var v = Ask($"图号重排（{list.Count} 张）前缀|起始号|后缀：", $"{pre}|{(m.Success ? m.Groups[2].Value : "01")}|{suf}");
            if (v == null) return;
            var p = v.Split('|');
            if (p.Length < 2 || !int.TryParse(p[1], out var start)) return;
            width = Math.Max(width, p[1].Length);
            for (int i = 0; i < list.Count; i++)
            {
                list[i].DrawNo = p[0] + (start + i).ToString().PadLeft(width, '0') + (p.Length > 2 ? p[2] : "");
                list[i].FileName = FrameTool.ApplyRule(list[i]);
            }
        }

        void Move(int d)
        {
            if (!(_grid.SelectedItem is Sheet s)) return;
            int i = _items.IndexOf(s), j = i + d;
            if (j < 0 || j >= _items.Count) return;
            _items.Move(i, j); Reindex(); _grid.SelectedItem = s;
        }
        void Reindex() { for (int i = 0; i < _items.Count; i++) _items[i].Index = i + 1; _grid.Items.Refresh(); FrameTool.MarkDup(_items); UpdateStatus(); }

        void UpdateStatus()
        {
            int dup = _items.Count(x => x.Dup);
            _status.Text = $"共 {_items.Count} 张{(dup > 0 ? $"，{dup} 张图号/文件名重复（红色）" : "")}  输出：{_o.Type}{(_o.MergePdf && _o.Type == OutType.PDF ? "（合并）" : "")}  → {_o.OutDir}";
        }

        void PaperStats()
        {
            var g = _items.GroupBy(x => x.Paper).OrderBy(x => x.Key).Select(x => $"{x.Key,-12}{x.Count()} 张");
            double area = _items.Sum(x => x.W * x.H) / 1e6;
            MessageBox.Show(this, string.Join("\n", g) + $"\n\n合计 {_items.Count} 张，折合面积 {area:F2} ㎡，约 {area / 0.5:F2} 张 A1", "纸张统计");
        }

        void Export(bool catalog)
        {
            var dlg = new Microsoft.Win32.SaveFileDialog { Filter = "Excel 可打开的 CSV|*.csv", FileName = catalog ? "图纸目录.csv" : "文件清单.csv", InitialDirectory = Directory.Exists(_o.OutDir) ? _o.OutDir : null };
            if (dlg.ShowDialog(this) != true) return;
            string Q(string s) => "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";
            var sb = new StringBuilder();
            if (catalog)
            {
                sb.AppendLine("序号,图号,图名,版次,日期,图幅,信息1,信息2,备注");
                foreach (var x in _items) sb.AppendLine(string.Join(",", x.Index, Q(x.DrawNo), Q(x.Title), Q(x.Rev), Q(x.DateText), Q(x.Paper), Q(x.Info1), Q(x.Info2), ""));
                sb.AppendLine();
                foreach (var g in _items.GroupBy(x => x.Paper).OrderBy(x => x.Key)) sb.AppendLine($",{Q(g.Key)},{g.Count()} 张");
            }
            else
            {
                sb.AppendLine("序号,文件名,纸张,纸张尺寸,打印比例,空间");
                foreach (var x in _items) sb.AppendLine(string.Join(",", x.Index, Q(x.FileName + Plotter.Ext(_o.Type)), Q(x.Paper), Q(x.PaperSize), x.Scale, Q(x.LayoutName)));
            }
            File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(true));
            try { System.Diagnostics.Process.Start(dlg.FileName); } catch { }
        }

        void CollectEdits()
        {
            Edits.Clear();
            foreach (var x in _items)
                foreach (var k in x.Fields.Keys)
                {
                    _orig[x].TryGetValue(k, out var old);
                    if ((old ?? "") != x.Fields[k] && x.FieldIds.TryGetValue(k, out var id)) Edits.Add((id, x.Fields[k]));
                }
        }

        void Finish(List<Sheet> list)
        {
            if (list.Count == 0) { MessageBox.Show(this, "没有要打印的图纸。"); return; }
            if (_items.Any(x => x.Dup) && MessageBox.Show(this, "存在重复的图号或文件名（红色），重复文件名会互相覆盖。继续？", "提示", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            CollectEdits();
            Result = list; DialogResult = true;
        }

        string Ask(string prompt, string def)
        {
            var w = new Window { Title = "输入", Width = 420, Height = 140, Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false };
            Theme.Merge(w);
            var t = Theme.Text(def, 200); string res = null;
            var p = new StackPanel { Margin = new Thickness(12) };
            p.Children.Add(Theme.Row(Theme.Label(prompt, 180), t));
            p.Children.Add(Theme.Row(Theme.Button(w, "确定", (s, e) => { res = t.Text; w.DialogResult = true; }), Theme.Button(w, "取消", (s, e) => w.DialogResult = false)));
            w.Content = p; w.Loaded += (s, e) => { t.Focus(); t.SelectAll(); };
            return w.ShowDialog() == true ? res : null;
        }
    }
}
