using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Application = Autodesk.AutoCAD.ApplicationServices.Application;

namespace DimAvoidExt
{
    /// <summary>v2.3：线性标注 / 对齐标注 / 标注断开 / 标注合并，完成后自动做文字避让。</summary>
    internal static class DimCommands
    {
        private static Document Doc => Application.DocumentManager.MdiActiveDocument;

        private static void Run(Func<Document, List<ObjectId>> body)
        {
            var doc = Doc; if (doc == null) return;
            try
            {
                List<ObjectId> ids;
                using (doc.LockDocument()) ids = body(doc);
                if (ids != null && ids.Count > 0)
                {
                    string msg;
                    using (doc.LockDocument()) msg = DimAvoidEngine.AvoidIds(doc, ids);
                    doc.Editor.WriteMessage("\n" + msg);
                }
            }
            catch (Exception ex) { try { doc.Editor.WriteMessage("\n执行失败：" + ex.Message); } catch { } }
        }

        private static Point3d ToWcs(Editor ed, Point3d p) => p.TransformBy(ed.CurrentUserCoordinateSystem);

        private static ObjectId AddEnt(Database db, Transaction tr, Entity e)
        {
            var btr = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
            e.SetDatabaseDefaults(db);
            var id = btr.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true);
            return id;
        }

        // ---------------- 线性 / 对齐标注（连续） ----------------
        // v2.4：带拖拽预览 + 标注样式（默认 TSSD_100_100，提示中输入 S 可改）
        public static void Linear() => Run(d => DimDraw.Continuous(d, false));
        public static void Aligned() => Run(d => DimDraw.Continuous(d, true));
        public static void Style() => Run(d => { DimStyleKit.Load(); if (DimStyleKit.Ask(d.Editor)) DimStyleKit.Apply(d.Database); return null; });

        private static List<ObjectId> Continuous(Document doc, bool aligned)
        {
            var ed = doc.Editor; var db = doc.Database; var ids = new List<ObjectId>();
            var r1 = ed.GetPoint("\n指定第一个尺寸界线原点: ");
            if (r1.Status != PromptStatus.OK) return ids;
            var o2 = new PromptPointOptions("\n指定第二个尺寸界线原点: ") { UseBasePoint = true, BasePoint = r1.Value };
            var r2 = ed.GetPoint(o2);
            if (r2.Status != PromptStatus.OK) return ids;
            var r3 = ed.GetPoint(new PromptPointOptions("\n指定尺寸线位置: ") { UseBasePoint = true, BasePoint = r2.Value });
            if (r3.Status != PromptStatus.OK) return ids;

            Point3d p1 = ToWcs(ed, r1.Value), p2 = ToWcs(ed, r2.Value), pl = ToWcs(ed, r3.Value);
            double rot;
            if (aligned) rot = Math.Atan2(p2.Y - p1.Y, p2.X - p1.X);
            else
            {
                // 线性：按尺寸线位置判断水平/竖直（与 DIMLINEAR 一致）
                double minX = Math.Min(p1.X, p2.X), maxX = Math.Max(p1.X, p2.X);
                double minY = Math.Min(p1.Y, p2.Y), maxY = Math.Max(p1.Y, p2.Y);
                bool inX = pl.X > minX && pl.X < maxX, inY = pl.Y > minY && pl.Y < maxY;
                rot = inX ? 0 : inY ? Math.PI / 2 : (Math.Abs(p2.X - p1.X) >= Math.Abs(p2.Y - p1.Y) ? 0 : Math.PI / 2);
            }
            var dir = new Vector3d(Math.Cos(rot), Math.Sin(rot), 0);
            var nor = new Vector3d(-dir.Y, dir.X, 0);
            double off = (pl - p1).DotProduct(nor);   // 尺寸线相对第一点的法向偏移

            Point3d DimPt(Point3d a) => a + nor * (off - (a - p1).DotProduct(nor));

            ids.Add(Make(db, aligned, rot, p1, p2, DimPt(p2)));
            var prev = p2;
            while (true)
            {
                var rn = ed.GetPoint(new PromptPointOptions("\n指定下一个尺寸界线原点 <结束>: ")
                { UseBasePoint = true, BasePoint = prev.TransformBy(ed.CurrentUserCoordinateSystem.Inverse()), AllowNone = true });
                if (rn.Status != PromptStatus.OK) break;
                var pn = ToWcs(ed, rn.Value);
                ids.Add(Make(db, aligned && false, rot, prev, pn, DimPt(pn)));   // 连续段沿同一方向，用转角标注保证同线
                prev = pn;
            }
            return ids;
        }

        private static ObjectId Make(Database db, bool aligned, double rot, Point3d a, Point3d b, Point3d dl)
        {
            using (var tr = db.TransactionManager.StartTransaction())
            {
                Dimension dim = aligned
                    ? (Dimension)new AlignedDimension(a, b, dl, "", db.Dimstyle)
                    : new RotatedDimension(rot, a, b, dl, "", db.Dimstyle);
                var id = AddEnt(db, tr, dim);
                tr.Commit(); return id;
            }
        }

        // ---------------- 标注断开 ----------------
        public static void Break() => Run(doc =>
        {
            var ed = doc.Editor; var db = doc.Database; var ids = new List<ObjectId>();
            var pe = new PromptEntityOptions("\n选择要断开的尺寸: ");
            pe.SetRejectMessage("\n必须是线性/对齐尺寸。");
            pe.AddAllowedClass(typeof(RotatedDimension), false);
            pe.AddAllowedClass(typeof(AlignedDimension), false);
            var re = ed.GetEntity(pe);
            if (re.Status != PromptStatus.OK) return ids;
            var segs = new List<ObjectId> { re.ObjectId };
            while (true)
            {
                var rp = ed.GetPoint(new PromptPointOptions("\n指定断开点 <结束>: ") { AllowNone = true });
                if (rp.Status != PromptStatus.OK) break;
                var bp = ToWcs(ed, rp.Value);
                ObjectId cur = ObjectId.Null;
                using (var t0 = db.TransactionManager.StartTransaction())
                {
                    foreach (var s in segs)
                    {
                        var sd = (Dimension)t0.GetObject(s, OpenMode.ForRead);
                        if (!Geo(sd, out var a, out var b, out _, out var dd)) continue;
                        double ua = (a - Point3d.Origin).DotProduct(dd), ub2 = (b - Point3d.Origin).DotProduct(dd), uu = (bp - Point3d.Origin).DotProduct(dd);
                        if (uu > Math.Min(ua, ub2) + 1e-6 && uu < Math.Max(ua, ub2) - 1e-6) { cur = s; break; }
                    }
                    t0.Commit();
                }
                if (cur.IsNull) { ed.WriteMessage("\n断开点不在尺寸范围内。"); continue; }
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var dim = (Dimension)tr.GetObject(cur, OpenMode.ForWrite);
                    if (!Geo(dim, out var p1, out var p2, out var dl, out var dir)) break;
                    double u1 = (p1 - Point3d.Origin).DotProduct(dir), u2 = (p2 - Point3d.Origin).DotProduct(dir);
                    double ub = (bp - Point3d.Origin).DotProduct(dir);
                    if (ub <= Math.Min(u1, u2) + 1e-6 || ub >= Math.Max(u1, u2) - 1e-6)
                    { ed.WriteMessage("\n断开点不在尺寸范围内。"); continue; }
                    // 断开点投到第一条界线原点所在的法向位置
                    var nor = new Vector3d(-dir.Y, dir.X, 0);
                    var mid = bp + nor * ((p1 - bp).DotProduct(nor));
                    var clone = (Dimension)dim.Clone();
                    SetGeo(dim, p1, mid, dl);
                    SetGeo(clone, mid, p2, dl);
                    dim.TextPosition = Point3d.Origin; dim.UsingDefaultTextPosition = true;
                    clone.UsingDefaultTextPosition = true;
                    var nid = AddEnt(db, tr, clone);
                    tr.Commit();
                    if (!ids.Contains(cur)) ids.Add(cur);
                    ids.Add(nid); segs.Add(nid);
                }
            }
            return Neighbors(doc, ids);
        });

        // ---------------- 标注合并 ----------------
        public static void Merge() => Run(doc =>
        {
            var ed = doc.Editor; var db = doc.Database; var ids = new List<ObjectId>();
            var res = ed.GetSelection(new PromptSelectionOptions { MessageForAdding = "\n选择要合并的尺寸（同一尺寸线）: " },
                new SelectionFilter(new[] { new TypedValue((int)DxfCode.Start, "DIMENSION") }));
            if (res.Status != PromptStatus.OK) return ids;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                // 按方向 + 尺寸线位置分组，每组合并为一个
                var groups = new List<List<(Dimension d, Point3d a, Point3d b, Point3d dl, Vector3d dir)>>();
                foreach (var oid in res.Value.GetObjectIds())
                {
                    var dim = tr.GetObject(oid, OpenMode.ForWrite) as Dimension;
                    if (dim == null || !Geo(dim, out var a, out var b, out var dl, out var dir)) continue;
                    var nor = new Vector3d(-dir.Y, dir.X, 0);
                    var g = groups.FirstOrDefault(x => x[0].dir.IsParallelTo(dir, new Tolerance(1e-6, 1e-6)) &&
                        Math.Abs((x[0].dl - dl).DotProduct(nor)) < 1e-3 * Math.Max(1, dim.Dimscale) + 1);
                    if (g == null) groups.Add(g = new List<(Dimension, Point3d, Point3d, Point3d, Vector3d)>());
                    g.Add((dim, a, b, dl, dir));
                }
                int merged = 0;
                foreach (var g in groups.Where(x => x.Count > 1))
                {
                    var dir = g[0].dir;
                    var pts = g.SelectMany(x => new[] { x.a, x.b }).OrderBy(p => (p - Point3d.Origin).DotProduct(dir)).ToList();
                    var keep = g[0].d;
                    SetGeo(keep, pts.First(), pts.Last(), g[0].dl);
                    keep.UsingDefaultTextPosition = true;
                    foreach (var x in g.Skip(1)) x.d.Erase();
                    ids.Add(keep.ObjectId); merged += g.Count - 1;
                }
                tr.Commit();
                ed.WriteMessage($"\n已合并 {merged} 个尺寸。");
            }
            return Neighbors(doc, ids);
        });

        // ---------------- 工具 ----------------
        private static bool Geo(Dimension dim, out Point3d p1, out Point3d p2, out Point3d dl, out Vector3d dir)
        {
            p1 = p2 = dl = Point3d.Origin; dir = Vector3d.XAxis;
            if (dim is AlignedDimension ad) { p1 = ad.XLine1Point; p2 = ad.XLine2Point; dl = ad.DimLinePoint; dir = (p2 - p1); }
            else if (dim is RotatedDimension rd) { p1 = rd.XLine1Point; p2 = rd.XLine2Point; dl = rd.DimLinePoint; dir = new Vector3d(Math.Cos(rd.Rotation), Math.Sin(rd.Rotation), 0); }
            else return false;
            if (dir.Length < 1e-9) return false;
            dir = dir.GetNormal(); return true;
        }

        private static void SetGeo(Dimension dim, Point3d a, Point3d b, Point3d dl)
        {
            if (dim is AlignedDimension ad) { ad.XLine1Point = a; ad.XLine2Point = b; ad.DimLinePoint = dl; }
            else if (dim is RotatedDimension rd) { rd.XLine1Point = a; rd.XLine2Point = b; rd.DimLinePoint = dl; }
        }

        /// <summary>把同一尺寸线上的其余尺寸也纳入避让（断开/合并后邻居也可能压字）。</summary>
        private static List<ObjectId> Neighbors(Document doc, List<ObjectId> ids)
        {
            if (ids.Count == 0) return ids;
            var db = doc.Database; var all = new HashSet<ObjectId>(ids);
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var keys = new List<(Vector3d dir, Point3d dl)>();
                foreach (var id in ids)
                    if (!id.IsErased && tr.GetObject(id, OpenMode.ForRead) is Dimension d && Geo(d, out _, out _, out var dl, out var dir)) keys.Add((dir, dl));
                var btr = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                foreach (ObjectId id in btr)
                {
                    if (all.Contains(id) || !(tr.GetObject(id, OpenMode.ForRead) is Dimension d) || !Geo(d, out _, out _, out var dl, out var dir)) continue;
                    var nor = new Vector3d(-dir.Y, dir.X, 0);
                    if (keys.Any(k => k.dir.IsParallelTo(dir, new Tolerance(1e-6, 1e-6)) && Math.Abs((k.dl - dl).DotProduct(nor)) < 1)) all.Add(id);
                }
                tr.Commit();
            }
            return all.ToList();
        }
    }
}
