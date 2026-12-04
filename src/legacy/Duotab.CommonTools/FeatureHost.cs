using System;
using System.Windows.Controls;
using Autodesk.AutoCAD.ApplicationServices;

namespace Duotab.CommonTools
{
    /// <summary>执行环境：文档锁 + 异常捕获。</summary>
    public static class FeatureHost
    {
        public static Document Doc => Application.DocumentManager.MdiActiveDocument;

        public static void SafeRun(Action action)
        {
            var doc = Doc;
            if (doc == null) return;
            try
            {
                using (doc.LockDocument())
                {
                    action();
                }
            }
            catch (System.Exception ex)
            {
                TryWrite("\n[常用功能] 执行失败: " + ex.Message);
            }
        }

        public static void TryWrite(string msg)
        {
            try { Doc?.Editor.WriteMessage(msg); } catch { }
        }
    }

    /// <summary>常用交互/绘图辅助。</summary>
    public static class FeatureUtil
    {
        public static Autodesk.AutoCAD.EditorInput.Editor Ed => FeatureHost.Doc.Editor;
        public static Autodesk.AutoCAD.DatabaseServices.Database Db => FeatureHost.Doc.Database;

        public static string XRecKey(string key) => "OranceTools_" + key;

        /// <summary>读取 NOD 中 XRecord 的一段文本。</summary>
        public static string ReadNod(string key)
        {
            var db = Db;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var nod = (Autodesk.AutoCAD.DatabaseServices.DBDictionary)tr.GetObject(
                    db.NamedObjectsDictionaryId, Autodesk.AutoCAD.DatabaseServices.OpenMode.ForRead);
                if (!nod.Contains(XRecKey(key))) return null;
                var xrec = (Autodesk.AutoCAD.DatabaseServices.Xrecord)tr.GetObject(
                    (Autodesk.AutoCAD.DatabaseServices.ObjectId)nod.GetAt(XRecKey(key)),
                    Autodesk.AutoCAD.DatabaseServices.OpenMode.ForRead);
                var sb = new System.Text.StringBuilder();
                foreach (var v in xrec.Data.AsArray()) sb.Append(v.Value as string ?? "");
                return sb.ToString();
            }
        }

        public static void WriteNod(string key, string value)
        {
            var db = Db;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var nod = (Autodesk.AutoCAD.DatabaseServices.DBDictionary)tr.GetObject(
                    db.NamedObjectsDictionaryId, Autodesk.AutoCAD.DatabaseServices.OpenMode.ForWrite);
                Autodesk.AutoCAD.DatabaseServices.Xrecord xrec;
                if (nod.Contains(XRecKey(key)))
                    xrec = (Autodesk.AutoCAD.DatabaseServices.Xrecord)tr.GetObject(
                        (Autodesk.AutoCAD.DatabaseServices.ObjectId)nod.GetAt(XRecKey(key)),
                        Autodesk.AutoCAD.DatabaseServices.OpenMode.ForWrite);
                else
                {
                    xrec = new Autodesk.AutoCAD.DatabaseServices.Xrecord();
                    var id = nod.SetAt(XRecKey(key), xrec);
                    tr.AddNewlyCreatedDBObject(xrec, true);
                }
                xrec.Data = new Autodesk.AutoCAD.DatabaseServices.ResultBuffer(
                    new Autodesk.AutoCAD.DatabaseServices.TypedValue((int)Autodesk.AutoCAD.DatabaseServices.DxfCode.Text, value ?? ""));
                tr.Commit();
            }
        }

        /// <summary>确保图层存在。</summary>
        public static void EnsureLayer(string name, short colorIndex = 7, bool off = false, bool noPlot = false)
        {
            var db = Db;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var lt = (Autodesk.AutoCAD.DatabaseServices.LayerTable)tr.GetObject(
                    db.LayerTableId, Autodesk.AutoCAD.DatabaseServices.OpenMode.ForRead);
                Autodesk.AutoCAD.DatabaseServices.LayerTableRecord ltr;
                if (lt.Has(name))
                    ltr = (Autodesk.AutoCAD.DatabaseServices.LayerTableRecord)tr.GetObject(lt[name], Autodesk.AutoCAD.DatabaseServices.OpenMode.ForWrite);
                else
                {
                    ltr = new Autodesk.AutoCAD.DatabaseServices.LayerTableRecord { Name = name };
                    tr.GetObject(db.LayerTableId, Autodesk.AutoCAD.DatabaseServices.OpenMode.ForWrite);
                    lt.UpgradeOpen();
                    lt.Add(ltr);
                    tr.AddNewlyCreatedDBObject(ltr, true);
                }
                ltr.Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci, colorIndex);
                ltr.IsOff = off;
                ltr.Plottable = !noPlot;
                tr.Commit();
            }
        }

        public static void AppendEntity(Autodesk.AutoCAD.DatabaseServices.Entity ent, string layer = null)
        {
            var db = Db;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var bt = (Autodesk.AutoCAD.DatabaseServices.BlockTable)tr.GetObject(
                    db.BlockTableId, Autodesk.AutoCAD.DatabaseServices.OpenMode.ForRead);
                var ms = (Autodesk.AutoCAD.DatabaseServices.BlockTableRecord)tr.GetObject(
                    bt[Autodesk.AutoCAD.DatabaseServices.BlockTableRecord.ModelSpace],
                    Autodesk.AutoCAD.DatabaseServices.OpenMode.ForWrite);
                if (layer != null) ent.Layer = layer;
                ms.AppendEntity(ent);
                tr.AddNewlyCreatedDBObject(ent, true);
                tr.Commit();
            }
        }
    }
}
