// ============================================================================
//  ProfileSteelExt —— 附加命令（v1.3）
//  移植自 05插栓钉螺栓标高（SD,LS,BG）.lsp：SD / SD2 / LS / LS2 / LSK / BG
//        13移动和复制标高块（BG1 BG2）.LSP：BG1 / BG2
//  每个命令独立快捷别名（存 %LocalAppData%\ProfileSteelExt\extras.txt），设置页可改。
//  规范：(CommandFlags)0 / 回调整体 try-catch / 命令上下文里直接操作数据库，不走 vl-cmdf
// ============================================================================
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Internal;
using Autodesk.AutoCAD.Runtime;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;
using Exception = System.Exception;

namespace ProfileSteelExt
{
    internal static class ExtraCommands
    {
        public sealed class Def
        {
            public string Key, Default, Title;
            public Action Run;
            public string Alias;
        }

        public static readonly List<Def> Defs = new List<Def>
        {
            new Def { Key = "SD",  Default = "SD",  Title = "栓钉/螺栓面板",  Run = SymbolPanel.ShowPanel },
            new Def { Key = "BG",  Default = "BG",  Title = "插标高块",       Run = Elevation.Insert },
            new Def { Key = "BG1", Default = "BG1", Title = "移动标高块",     Run = () => Elevation.MoveOrCopy(false) },
            new Def { Key = "BG2", Default = "BG2", Title = "复制标高块",     Run = () => Elevation.MoveOrCopy(true) },
        };

        private static readonly List<string> _registered = new List<string>();

        static string FilePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ProfileSteelExt", "extras.txt");

        // ---------- 图层颜色（ACI 1–255，可在设置页自定义） ----------
        public static short ColSD = 7, ColLS = 15, ColBG = 7;
        static TextBox _cSD, _cLS, _cBG;

        static short ParseColor(string s, short def)
        {
            return short.TryParse((s ?? "").Trim(), out var v) && v >= 1 && v <= 255 ? v : def;
        }

        public static void Load()
        {
            foreach (var d in Defs) d.Alias = d.Default;
            ColSD = 7; ColLS = 15; ColBG = 7;
            try
            {
                if (!File.Exists(FilePath)) return;
                foreach (var line in File.ReadAllLines(FilePath, Encoding.UTF8))
                {
                    int i = line.IndexOf('='); if (i <= 0) continue;
                    string k = line.Substring(0, i).Trim(), v = line.Substring(i + 1);
                    if (k == "COLOR_SD") { ColSD = ParseColor(v, 7); continue; }
                    if (k == "COLOR_LS") { ColLS = ParseColor(v, 15); continue; }
                    if (k == "COLOR_BG") { ColBG = ParseColor(v, 7); continue; }
                    var d = Defs.FirstOrDefault(x => x.Key == line.Substring(0, i).Trim());
                    if (d != null) d.Alias = Settings.NormalizeAlias(line.Substring(i + 1), d.Default);
                }
            }
            catch (Exception ex) { Trace.Log("Extras.Load", ex); }
        }

        public static void SaveColors() => Save();

        static void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                var lines = Defs.Select(d => d.Key + "=" + d.Alias).ToList();
                lines.Add("COLOR_SD=" + ColSD); lines.Add("COLOR_LS=" + ColLS); lines.Add("COLOR_BG=" + ColBG);
                File.WriteAllLines(FilePath, lines, Encoding.UTF8);
            }
            catch (Exception ex) { Trace.Log("Extras.Save", ex); }
        }

        public static void RegisterAll()
        {
            Load();
            UnregisterAll();
            foreach (var d in Defs) Register(d);
            try { SymbolPanel.Register(); } catch (Exception ex) { Trace.Log("SymbolPanel.Register", ex); }
        }

        static void Register(Def d)
        {
            try
            {
                try { Utils.RemoveCommand("Duotab", d.Alias); } catch { }
                var def = d;
                Utils.AddCommand("Duotab", d.Alias, d.Alias, (CommandFlags)0, new CommandCallback(() => Safe(def)));
                _registered.Add(d.Alias);
            }
            catch (Exception ex) { Trace.Log("Extras.Register " + d.Alias, ex); }
        }

        public static void UnregisterAll()
        {
            foreach (var a in _registered) try { Utils.RemoveCommand("Duotab", a); } catch { }
            _registered.Clear();
            SymbolPanel.Unregister();
        }

        static void Safe(Def d)
        {
            try { Trace.Log("cmd " + d.Key); d.Run(); }
            catch (Exception ex)
            {
                Trace.Log("cmd " + d.Key + " 异常", ex);
                try { AcApp.DocumentManager.MdiActiveDocument?.Editor.WriteMessage("\n" + d.Title + " 出错：" + ex.Message); } catch { }
            }
        }

        public static string Text => string.Join(" / ", Defs.Select(d => d.Alias));

        // ---------- 设置页 ----------
        public static Dictionary<Def, TextBox> AddAliasRows(StackPanel root, FrameworkElement host, Action apply)
        {
            Load();
            var map = new Dictionary<Def, TextBox>();
            var t = PSTheme.Label("栓钉 / 螺栓 / 标高", host, true); t.Margin = new Thickness(0, 8, 0, 8);
            root.Children.Add(t);
            foreach (var d in Defs)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
                var lb = PSTheme.Label(d.Title, host); lb.Width = 120; row.Children.Add(lb);
                var tb = PSTheme.TextBox(120, host); tb.Text = d.Alias; row.Children.Add(tb);
                tb.KeyDown += (o, e) => { if (e.Key == System.Windows.Input.Key.Enter) apply(); };
                root.Children.Add(row);
                map[d] = tb;
            }

            var ct = PSTheme.Label("标高图层颜色（ACI 1–255；栓钉/螺栓颜色在 SD 面板里设）", host, true);
            ct.Margin = new Thickness(0, 8, 0, 8);
            root.Children.Add(ct);
            TextBox ColorRow(string title, short val)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
                var lb = PSTheme.Label(title, host); lb.Width = 120; row.Children.Add(lb);
                var tb = PSTheme.TextBox(120, host); tb.Text = val.ToString(); row.Children.Add(tb);
                tb.KeyDown += (o, e) => { if (e.Key == System.Windows.Input.Key.Enter) apply(); };
                root.Children.Add(row);
                return tb;
            }
            _cBG = ColorRow("S-通用-标高", ColBG);
            return map;
        }

        /// <summary>规范化输入框里的别名（不注册）。</summary>
        public static List<string> Pending(Dictionary<Def, TextBox> map) =>
            Defs.Select(d => Settings.NormalizeAlias(map[d].Text, d.Default)).ToList();

        /// <summary>重名检查已由调用方做完：保存并重注册。</summary>
        public static void Apply(Dictionary<Def, TextBox> map)
        {
            var list = Pending(map);
            UnregisterAll();
            for (int i = 0; i < Defs.Count; i++) { Defs[i].Alias = list[i]; map[Defs[i]].Text = list[i]; }
            if (_cSD != null) { ColSD = ParseColor(_cSD.Text, ColSD); _cSD.Text = ColSD.ToString(); }
            if (_cLS != null) { ColLS = ParseColor(_cLS.Text, ColLS); _cLS.Text = ColLS.ToString(); }
            if (_cBG != null) { ColBG = ParseColor(_cBG.Text, ColBG); _cBG.Text = ColBG.ToString(); }
            Save();
            foreach (var d in Defs) Register(d);
        }
    }

    // ======================= 公用：图层 / UCS =======================
    internal static class Cad
    {
        public static void EnsureLayer(Transaction tr, Database db, string name, short color, bool force = false)
        {
            var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (lt.Has(name))
            {
                if (force)
                {
                    var rec = (LayerTableRecord)tr.GetObject(lt[name], OpenMode.ForRead);
                    if (!rec.Color.IsByAci || rec.Color.ColorIndex != color)
                    {
                        rec.UpgradeOpen();
                        rec.Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci, color);
                    }
                }
                return;
            }
            lt.UpgradeOpen();
            var ltr = new LayerTableRecord { Name = name, Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci, color) };
            lt.Add(ltr); tr.AddNewlyCreatedDBObject(ltr, true);
        }

        public static ObjectId Add(Transaction tr, BlockTableRecord space, Entity e, string layer, Matrix3d ucs)
        {
            e.TransformBy(ucs);
            e.Layer = layer;
            var id = space.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true);
            return id;
        }

        /// <summary>虚线线型：先找已有 DASH/DASHED，再尝试从 acadiso.lin / acad.lin 载入。</summary>
        public static ObjectId DashLinetype(Transaction tr, Database db)
        {
            foreach (var n in new[] { "DASH", "DASHED" })
            {
                var t = (LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForRead);
                if (t.Has(n)) return t[n];
                foreach (var f in new[] { "acadiso.lin", "acad.lin" })
                {
                    try
                    {
                        db.LoadLineTypeFile(n, f);
                        t = (LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForRead);
                        if (t.Has(n)) return t[n];
                    }
                    catch { }
                }
            }
            return ObjectId.Null;
        }
    }

    // ======================= 栓钉 / 螺栓符号（05 LSP） =======================
    internal static class Symbols
    {
        static Polyline PL(Point3d o, bool closed, params (double x, double y)[] pts)
        {
            var pl = new Polyline();
            for (int i = 0; i < pts.Length; i++) pl.AddVertexAt(i, new Point2d(o.X + pts[i].x, o.Y + pts[i].y), 0, 0, 0);
            pl.Elevation = o.Z;
            pl.Closed = closed;
            return pl;
        }

        static Line L(Point3d o, double x1, double y1, double x2, double y2) =>
            new Line(new Point3d(o.X + x1, o.Y + y1, o.Z), new Point3d(o.X + x2, o.Y + y2, o.Z));

        public static void Run(string kind)
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            var ed = doc.Editor; var db = doc.Database;
            string what = kind.StartsWith("SD") ? "栓钉" : kind == "LSK" ? "螺栓孔" : "螺栓";
            string layer = kind.StartsWith("SD") ? "S-通用-栓钉" : "S-通用-螺栓";
            short color = kind.StartsWith("SD") ? ExtraCommands.ColSD : ExtraCommands.ColLS;
            int count = 0;

            while (true)
            {
                var ppr = ed.GetPoint(new PromptPointOptions($"\n{what}插入位置 <回车结束>: ") { AllowNone = true });
                if (ppr.Status != PromptStatus.OK) break;
                Point3d p = ppr.Value;                       // UCS 坐标：先按 UCS 建，再整体变换
                Matrix3d ucs = ed.CurrentUserCoordinateSystem;

                using (doc.LockDocument())
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    Cad.EnsureLayer(tr, db, layer, color, true);
                    var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                    switch (kind)
                    {
                        case "SD":   // 立面：杆 16 宽 93 高 + 帽 32 宽 12 高，原 LSP 开口多段线
                            Cad.Add(tr, space, PL(p, false, (-8, 93), (-8, 0), (8, 0), (8, 93), (16, 93), (16, 105), (-16, 105), (-16, 93), (8, 93)), layer, ucs);
                            break;
                        case "SD2":  // 平面：内圆 r8 虚线（线型比例 0.01）+ 外圆 r16
                            {
                                var c1 = new Circle(p, Vector3d.ZAxis, 8);
                                var lt = Cad.DashLinetype(tr, db);
                                if (!lt.IsNull) { c1.LinetypeId = lt; c1.LinetypeScale = 0.01; }
                                Cad.Add(tr, space, c1, layer, ucs);
                                Cad.Add(tr, space, new Circle(p, Vector3d.ZAxis, 16), layer, ucs);
                            }
                            break;
                        case "LS":   // 十字线 40×60 + 实心菱形
                            {
                                Cad.Add(tr, space, L(p, -20, 0, 20, 0), layer, ucs);
                                Cad.Add(tr, space, L(p, 0, -30, 0, 30), layer, ucs);
                                var dia = PL(p, true, (-10, 0), (0, -20), (10, 0), (0, 20));
                                var bid = Cad.Add(tr, space, dia, layer, ucs);
                                var h = new Hatch();
                                space.AppendEntity(h); tr.AddNewlyCreatedDBObject(h, true);
                                h.SetDatabaseDefaults();
                                h.Layer = layer;
                                h.Normal = dia.Normal; h.Elevation = dia.Elevation;
                                h.SetHatchPattern(HatchPatternType.PreDefined, "SOLID");
                                h.Associative = false;
                                h.AppendLoop(HatchLoopTypes.Outermost, new ObjectIdCollection { bid });
                                h.EvaluateHatch(true);
                                dia.Erase();                         // 原 LSP：填充后删除边界
                            }
                            break;
                        case "LS2":  // 侧视：竖线 70 + 宽 20 的多段线段 50
                            {
                                Cad.Add(tr, space, L(p, 0, -35, 0, 35), layer, ucs);
                                var pl = new Polyline();
                                pl.AddVertexAt(0, new Point2d(p.X, p.Y - 25), 0, 20, 20);
                                pl.AddVertexAt(1, new Point2d(p.X, p.Y + 25), 0, 0, 0);
                                pl.Elevation = p.Z;
                                Cad.Add(tr, space, pl, layer, ucs);
                            }
                            break;
                        case "LSK":  // 孔：十字线 50×50 + 圆 r12.5
                            Cad.Add(tr, space, L(p, 0, -25, 0, 25), layer, ucs);
                            Cad.Add(tr, space, L(p, -25, 0, 25, 0), layer, ucs);
                            Cad.Add(tr, space, new Circle(p, Vector3d.ZAxis, 12.5), layer, ucs);
                            break;
                    }
                    tr.Commit();
                }
                count++;
            }
            if (count > 0)
            {
                try { AcApp.SetSystemVariable("PICKSTYLE", 1); } catch { }   // 原 LSP 行为
                ed.WriteMessage($"\n已插入{what} × {count}");
            }
        }
    }

    // ======================= 标高块（05 BG + 13 BG1/BG2） =======================
    internal static class Elevation
    {
        const string BlockName = "structural_elevation";
        const string InsLayer = "S-通用-标高";
        static string _lastValue;

        /// <summary>
        /// 图中已有 structural_elevation 就沿用（兼容旧图）；没有就用代码现建内置定义，不依赖外部 dwg。
        /// 内置样式：倒三角（高 300、宽 600，尖点 = 插入点）+ 右延引线 1500 + 属性 BG（字高 300，三角上方）。
        /// </summary>
        static bool EnsureBlock(Database db, Editor ed)
        {
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                if (bt.Has(BlockName)) { tr.Commit(); return true; }

                // 以下几何/属性逐项照抄 structural_elevation.dwg（accoreconsole 导出的 DXF 数据）
                // 块内对象统一放 0 层、颜色/线型 ByBlock，随插入图层 S-通用-标高 走
                const string LineLayer = "0", TextLayer = "0";
                ObjectId style = EnsureStyle(tr, db);

                bt.UpgradeOpen();
                var btr = new BlockTableRecord { Name = BlockName, Origin = Point3d.Origin };
                bt.Add(btr); tr.AddNewlyCreatedDBObject(btr, true);

                var ents = new List<Entity>
                {
                    new Line(new Point3d(1000, 300, 0), new Point3d(-300, 300, 0)),   // 顶线（右延到 1000）
                    new Line(new Point3d(-300, 300, 0), new Point3d(0, 0, 0)),        // 三角左边
                    new Line(new Point3d(0, 0, 0), new Point3d(300, 300, 0)),         // 三角右边，尖点 = 插入点
                };
                foreach (var e in ents) { e.Layer = LineLayer; e.Linetype = "ByBlock"; e.ColorIndex = 0; }

                var att = new AttributeDefinition
                {
                    Tag = "%%P0.000", Prompt = "标高", TextString = "-0.050",
                    Height = 300, WidthFactor = 0.7, TextStyleId = style,
                    HorizontalMode = TextHorizontalMode.TextRight,            // 72=2 右对齐
                    VerticalMode = TextVerticalMode.TextBase,
                    Position = new Point3d(111.538, 325, 0),
                    AlignmentPoint = new Point3d(1000, 325, 0),
                    Layer = TextLayer, Linetype = "ByBlock", ColorIndex = 0
                };
                ents.Add(att);
                foreach (var e in ents) { btr.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true); }
                tr.Commit();
            }
            ed.WriteMessage($"\n已创建内置标高块 {BlockName}");
            return true;
        }

        /// <summary>文字样式 TSSD_Dimension（tssdeng.shx + Tssdchn.shx，宽 0.7），同原 dwg；已有则沿用。</summary>
        static ObjectId EnsureStyle(Transaction tr, Database db)
        {
            var st = (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForRead);
            if (st.Has("TSSD_Dimension")) return st["TSSD_Dimension"];
            try
            {
                st.UpgradeOpen();
                var r = new TextStyleTableRecord
                {
                    Name = "TSSD_Dimension", FileName = "tssdeng.shx", BigFontFileName = "Tssdchn.shx",
                    XScale = 0.7, TextSize = 0
                };
                var id = st.Add(r); tr.AddNewlyCreatedDBObject(r, true);
                return id;
            }
            catch (Exception ex) { Trace.Log("EnsureStyle", ex); return db.Textstyle; }
        }

        /// <summary>BG：插入标高块，连续指定插入点；首个属性值逐个输入（回车沿用上次）。</summary>
        public static void Insert()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            var ed = doc.Editor; var db = doc.Database;
            using (doc.LockDocument()) if (!EnsureBlock(db, ed)) return;

            int count = 0;
            while (true)
            {
                var ppr = ed.GetPoint(new PromptPointOptions("\n标高块插入点 <回车结束>: ") { AllowNone = true });
                if (ppr.Status != PromptStatus.OK) break;
                Matrix3d ucs = ed.CurrentUserCoordinateSystem;

                using (doc.LockDocument())
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                    var btr = (BlockTableRecord)tr.GetObject(bt[BlockName], OpenMode.ForRead);
                    var defs = new List<AttributeDefinition>();
                    foreach (ObjectId id in btr)
                        if (tr.GetObject(id, OpenMode.ForRead) is AttributeDefinition ad && !ad.Constant) defs.Add(ad);

                    string value = null;
                    if (defs.Count > 0)
                    {
                        string def = _lastValue ?? defs[0].TextString;
                        var sr = ed.GetString(new PromptStringOptions($"\n输入标高值 <{def}>: ") { AllowSpaces = false });
                        if (sr.Status != PromptStatus.OK) { tr.Abort(); break; }
                        value = string.IsNullOrWhiteSpace(sr.StringResult) ? def : sr.StringResult.Trim();
                        _lastValue = value;
                    }

                    var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                    Cad.EnsureLayer(tr, db, InsLayer, ExtraCommands.ColBG, true);
                    var br = new BlockReference(ppr.Value, btr.ObjectId) { Layer = InsLayer };
                    br.TransformBy(ucs);
                    space.AppendEntity(br); tr.AddNewlyCreatedDBObject(br, true);
                    for (int i = 0; i < defs.Count; i++)
                    {
                        var ar = new AttributeReference();
                        ar.SetAttributeFromBlock(defs[i], br.BlockTransform);
                        if (i == 0 && value != null) ar.TextString = value;
                        br.AttributeCollection.AppendAttribute(ar);
                        tr.AddNewlyCreatedDBObject(ar, true);
                    }
                    tr.Commit();
                }
                count++;
            }
            if (count > 0) ed.WriteMessage($"\n已插入标高块 × {count}");
        }

        /// <summary>atof 口径：取字符串开头的数字，取不到为 0。</summary>
        static double Atof(string s)
        {
            var m = Regex.Match(s ?? "", @"^\s*[-+]?(\d+\.?\d*|\.\d+)([eE][-+]?\d+)?");
            return m.Success && double.TryParse(m.Value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
        }

        static string Bump(string oldText, double dy) =>
            (Atof(oldText) + dy / 1000.0).ToString("0.000", CultureInfo.InvariantCulture);

        /// <summary>BG1 移动 / BG2 复制（连续）：首个属性值 += 竖向位移/1000，保留 3 位小数。</summary>
        public static void MoveOrCopy(bool copy)
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            var ed = doc.Editor; var db = doc.Database;

            var peo = new PromptEntityOptions("\n选择一个带属性的标高块: ");
            peo.SetRejectMessage("\n请选择块参照。");
            peo.AddAllowedClass(typeof(BlockReference), true);
            var per = ed.GetEntity(peo);
            if (per.Status != PromptStatus.OK) return;

            Point3d basePt; string oldText;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var br = (BlockReference)tr.GetObject(per.ObjectId, OpenMode.ForRead);
                if (br.AttributeCollection.Count == 0) { ed.WriteMessage("\n该块没有属性。"); return; }
                basePt = br.Position;
                oldText = ((AttributeReference)tr.GetObject(br.AttributeCollection[0], OpenMode.ForRead)).TextString;
                tr.Commit();
            }

            int count = 0;
            while (true)
            {
                Matrix3d ucs = ed.CurrentUserCoordinateSystem;
                var ppo = new PromptPointOptions(copy ? "\n选取复制的目标点 <回车结束>: " : "\n选取移动的目标点: ")
                {
                    BasePoint = basePt.TransformBy(ucs.Inverse()), UseBasePoint = true, AllowNone = copy
                };
                var ppr = ed.GetPoint(ppo);
                if (ppr.Status != PromptStatus.OK) break;
                Point3d target = ppr.Value.TransformBy(ucs);
                Vector3d disp = target - basePt;
                string newText = Bump(oldText, target.Y - basePt.Y);

                using (doc.LockDocument())
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    ObjectId id = per.ObjectId;
                    if (copy)
                    {
                        var src = (BlockReference)tr.GetObject(per.ObjectId, OpenMode.ForRead);
                        var map = new IdMapping();
                        db.DeepCloneObjects(new ObjectIdCollection { per.ObjectId }, src.OwnerId, map, false);
                        id = map[per.ObjectId].Value;
                    }
                    var br = (BlockReference)tr.GetObject(id, OpenMode.ForWrite);
                    br.TransformBy(Matrix3d.Displacement(disp));
                    var ar = (AttributeReference)tr.GetObject(br.AttributeCollection[0], OpenMode.ForWrite);
                    ar.TextString = newText;
                    tr.Commit();
                }
                count++;
                if (!copy) { ed.WriteMessage($"\n标高 {oldText} → {newText}"); break; }
            }
            if (copy && count > 0) ed.WriteMessage($"\n已复制标高块 × {count}");
        }
    }
}
