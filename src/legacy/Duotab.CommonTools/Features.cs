// 功能实现：对应 orancetools2026.lsp 中"无 DCL 设置对话框"的菜单项，全部用 .NET API 原生实现。
// 实现细节尽量对照原 LISP 行为；复杂项（图片填充/标注避让/填充拉伸）提供实用化简化版。
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;

namespace Duotab.CommonTools
{
    public static class Features
    {
        static Editor Ed => FeatureUtil.Ed;
        static Database Db => FeatureUtil.Db;

        // ============ 钢结构绘图 ============

        /// <summary>绘制拉筋（两点 + 线宽，135° 弯钩，S-通用-钢筋 层）。对照 GC@AE#PullRe。</summary>
        public static void PullRe(double hookAngleDeg = 135.0)
        {
            var layName = "S-通用-钢筋";
            FeatureUtil.EnsureLayer(layName, 1);

            var ppo = new PromptPointOptions("\n拉筋第一点: ");
            var p1 = Ed.GetPoint(ppo).Value;
            ppo.Message = "\n拉筋第二点: ";
            var p2 = Ed.GetPoint(ppo).Value;

            var pdo = new PromptDoubleOptions("\n拉筋线宽(直径)<4>: ")
            {
                DefaultValue = 4.0,
                AllowNegative = false,
                AllowZero = false
            };
            var wid = Ed.GetDouble(pdo).Value;

            var dir = (p2 - p1).GetNormal();
            var dis = p1.DistanceTo(p2);
            var hookLen = wid * 5.0;                     // 弯钩长度（原版按图集，此处取 5d）
            var hookAng = hookAngleDeg * Math.PI / 180.0;

            // 主体 + 两端同向 135° 弯钩（一条多段线）
            var pl = new Polyline();
            pl.ConstantWidth = wid;
            pl.AddVertexAt(0, new Point2d(p1.X, p1.Y), 0, 0, 0);
            pl.AddVertexAt(1, new Point2d(p2.X, p2.Y), 0, 0, 0);
            AppendHook(pl, p2, dir, hookAng, hookLen, 2);
            var back = dir.Negate();
            AppendHook(pl, p1, back, hookAng, hookLen, 3);

            FeatureUtil.AppendEntity(pl, layName);
            Ed.WriteMessage($"\n已绘制拉筋: 长度 {dis:F1}, 线宽 {wid}, 弯钩 {hookAngleDeg}°");
        }

        // 在 pl 末尾加一段弯钩顶点
        static void AppendHook(Polyline pl, Point3d pt, Vector3d dir, double ang, double len, int idx)
        {
            var v = Vector3d.XAxis.RotateBy(ang, Vector3d.ZAxis);
            // 把 dir 旋转 ang 得到钩方向（同向弯折）
            var cosA = Math.Cos(ang); var sinA = Math.Sin(ang);
            var hx = dir.X * cosA - dir.Y * sinA;
            var hy = dir.X * sinA + dir.Y * cosA;
            var hook = pt + new Vector3d(hx * len, hy * len, 0);
            pl.AddVertexAt(idx, new Point2d(hook.X, hook.Y), 0, 0, 0);
        }

        /// <summary>绘制箍筋：多边形顶点 → 闭合多段线 + 起点处 135° 弯钩。对照 GC@Draw-stirrups。</summary>
        public static void Stirrup()
        {
            var layName = "S-通用-钢筋";
            FeatureUtil.EnsureLayer(layName, 1);

            var pdo = new PromptDoubleOptions("\n箍筋线宽(直径)<8>: ")
            { DefaultValue = 8.0, AllowNegative = false, AllowZero = false };
            var wid = Ed.GetDouble(pdo).Value;

            var pts = new List<Point3d>();
            var ppo = new PromptPointOptions("\n指定角点(回车结束): ");
            ppo.AllowNone = true;
            while (true)
            {
                var r = Ed.GetPoint(ppo);
                if (r.Status != PromptStatus.OK) break;
                pts.Add(r.Value);
                ppo.Message = pts.Count == 1 ? "\n指定下一角点(回车结束): " : ppo.Message;
                if (pts.Count == 1) ppo.Message = "\n指定下一角点(回车结束): ";
            }
            if (pts.Count < 3) { Ed.WriteMessage("\n至少需要 3 个角点。"); return; }

            var pl = new Polyline();
            pl.ConstantWidth = wid;
            pl.Closed = true;
            for (int i = 0; i < pts.Count; i++)
                pl.AddVertexAt(i, new Point2d(pts[i].X, pts[i].Y), 0, 0, 0);

            // 起点处 135° 弯钩：从首角点沿边方向伸出
            var dir = (pts[1] - pts[0]).GetNormal();
            var hookLen = wid * 5.0;
            var cosA = Math.Cos(135.0 * Math.PI / 180.0); var sinA = Math.Sin(135.0 * Math.PI / 180.0);
            var hx = dir.X * cosA - dir.Y * sinA;
            var hy = dir.X * sinA + dir.Y * cosA;
            var hookEnd = pts[0] + new Vector3d(hx * hookLen, hy * hookLen, 0);

            var hook = new Polyline();
            hook.ConstantWidth = wid;
            hook.AddVertexAt(0, new Point2d(pts[0].X, pts[0].Y), 0, 0, 0);
            hook.AddVertexAt(1, new Point2d(hookEnd.X, hookEnd.Y), 0, 0, 0);

            FeatureUtil.AppendEntity(pl, layName);
            FeatureUtil.AppendEntity(hook, layName);
            Ed.WriteMessage($"\n已绘制箍筋: {pts.Count} 个角点, 线宽 {wid}");
        }

        /// <summary>图案填充（图片填充简化版）：闭合边界 + 图像文件 → 插入图像并裁剪到边界。对照 GC@AC#PicFill。</summary>
        public static void PicFill()
        {
            var peo = new PromptEntityOptions("\n选择闭合边界(多段线): ");
            peo.SetRejectMessage("\n请选择多段线。");
            peo.AddAllowedClass(typeof(Polyline), true);
            var res = Ed.GetEntity(peo);
            if (res.Status != PromptStatus.OK) return;
            var boundId = res.ObjectId;

            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "选择填充图片",
                Filter = "图像文件|*.png;*.jpg;*.jpeg;*.bmp;*.gif|所有文件|*.*"
            };
            if (dlg.ShowDialog() != true) return;

            var db = Db;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                // 图像字典
                var dictId = RasterImage.DefinitionDictionary(db);
                var nod = (DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead);
                DBDictionary imgDict;
                if (nod.Contains("ACAD_IMAGE_DICT"))
                    imgDict = (DBDictionary)tr.GetObject(nod.GetAt("ACAD_IMAGE_DICT"), OpenMode.ForRead);
                else
                {
                    imgDict = new DBDictionary();
                    nod.UpgradeOpen();
                    nod.SetAt("ACAD_IMAGE_DICT", imgDict);
                    tr.AddNewlyCreatedDBObject(imgDict, true);
                }

                var defId = ImageDef.GetImageDictionaryId(db);
                var def = new ImageDef(dlg.FileName);
                imgDict.UpgradeOpen();
                var defObjId = imgDict.SetAt(System.IO.Path.GetFileNameWithoutExtension(dlg.FileName), def);
                tr.AddNewlyCreatedDBObject(def, true);

                var pl = (Polyline)tr.GetObject(boundId, OpenMode.ForRead);
                var ext = pl.GeometricExtents;
                var w = ext.MaxPoint.X - ext.MinPoint.X;
                var h = ext.MaxPoint.Y - ext.MinPoint.Y;

                var img = new RasterImage();
                img.ImageDefId = defObjId;
                var ms = (BlockTableRecord)tr.GetObject(
                    ((BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead))[BlockTableRecord.ModelSpace],
                    OpenMode.ForWrite);
                var imgId = ms.AppendEntity(img);
                tr.AddNewlyCreatedDBObject(img, true);

                // 尺寸与定位：以边界中心放置，宽 = 边界宽
                var sizePx = img.Size;
                var scale = w / Math.Max(sizePx.X, 1);
                var center = new Point3d((ext.MinPoint.X + ext.MaxPoint.X) / 2,
                                         (ext.MinPoint.Y + ext.MaxPoint.Y) / 2, 0);
                img.Position = new Point3d(center.X - w / 2, center.Y - h / 2, 0);
                img.ScaleFactors = new Scale2d(scale, scale);
                img.Width = w;
                img.Height = h;
                img.SaveOrientation(true);
                img.Orientation = new Vector2d(1, 0);

                // 裁剪到多段线边界
                try
                {
                    img.EnableClip(true);
                    img.ClipBoundaryType = ClipBoundaryType.Polyline;
                    var verts = new Point2dCollection();
                    for (int i = 0; i < pl.NumberOfVertices; i++) verts.Add(pl.GetPoint2dAt(i));
                    img.SetClipBoundary(verts, true);
                }
                catch (System.Exception ex)
                {
                    Ed.WriteMessage("\n图像裁剪未成功(不影响插入): " + ex.Message);
                }

                tr.Commit();
                Ed.WriteMessage("\n图片填充完成。");
            }
        }

        /// <summary>选择上一个选择集（加亮 + 夹点）。对照 gc:Select-Previous-Selection-Set。</summary>
        public static void SelectPrevious()
        {
            var last = PrevSelectionStore.Last;
            if (last == null || last.Count == 0)
            {
                Ed.WriteMessage("\n没有可恢复的上一个选择集。");
                return;
            }
            Ed.SetImpliedSelection(last.ToArray());
            Ed.WriteMessage($"\n已恢复上一个选择集({last.Count} 个实体)。");
        }

        // ============ 图层管理 ============

        /// <summary>更改为当前图层（laycur 封装）。</summary>
        public static void ChangeToCurrentLayer() =>
            FeatureHost.Doc.SendStringToExecute("_.LAYCUR\n", true, false, true);

        /// <summary>画出当前文件所有图层：在指定基点为每个图层画一个标记，使图层实体化。对照 nm:Draw-all-layers。</summary>
        public static void DrawAllLayers()
        {
            var ppr = Ed.GetPoint("\n指定标记基点: ");
            if (ppr.Status != PromptStatus.OK) return;
            var basePt = ppr.Value;

            var names = new List<string>();
            using (var tr = Db.TransactionManager.StartTransaction())
            {
                var lt = (LayerTable)tr.GetObject(Db.LayerTableId, OpenMode.ForRead);
                foreach (var id in lt)
                {
                    var ltr = (LayerTableRecord)tr.GetObject(id, OpenMode.ForRead);
                    if (!ltr.IsOff && !ltr.IsFrozen) names.Add(ltr.Name);
                }
            }
            names.Sort(StringComparer.OrdinalIgnoreCase);
            int cols = (int)Math.Ceiling(Math.Sqrt(names.Count));
            double gap = 20.0;
            for (int i = 0; i < names.Count; i++)
            {
                var px = basePt.X + (i % cols) * gap;
                var py = basePt.Y - (i / cols) * gap;
                var c = new Circle(new Point3d(px, py, 0), Vector3d.ZAxis, gap * 0.35);
                FeatureUtil.AppendEntity(c, names[i]);
            }
            Ed.WriteMessage($"\n已为 {names.Count} 个图层绘制标记。");
        }

        const string NPSavedKey = "NP_Layer_Saved";

        /// <summary>关闭不打印图层。对照 GC@BA#OffNPLay。</summary>
        public static void OffNonPlotLayers()
        {
            var changed = new List<string>();
            using (var tr = Db.TransactionManager.StartTransaction())
            {
                var lt = (LayerTable)tr.GetObject(Db.LayerTableId, OpenMode.ForRead);
                foreach (var id in lt)
                {
                    var ltr = (LayerTableRecord)tr.GetObject(id, OpenMode.ForRead);
                    if (!ltr.Plottable && !ltr.IsOff && !ltr.Name.Contains("*"))
                        changed.Add(ltr.Name);
                }
            }
            SetLayersOff(changed, true);
            FeatureUtil.WriteNod(NPSavedKey, string.Join(",", changed));
            Ed.WriteMessage($"\n已关闭 {changed.Count} 个不打印图层(记录已保存,可恢复)。");
        }

        /// <summary>仅显不打印图层：关闭所有可打印图层。对照 BDYX 语义。</summary>
        public static void OnlyNonPlotLayers()
        {
            var changed = new List<string>();
            using (var tr = Db.TransactionManager.StartTransaction())
            {
                var lt = (LayerTable)tr.GetObject(Db.LayerTableId, OpenMode.ForRead);
                foreach (var id in lt)
                {
                    var ltr = (LayerTableRecord)tr.GetObject(id, OpenMode.ForRead);
                    if (ltr.Plottable && !ltr.IsOff && !ltr.IsFrozen && !ltr.Name.Contains("*"))
                        changed.Add(ltr.Name);
                }
            }
            SetLayersOff(changed, true);
            FeatureUtil.WriteNod(NPSavedKey, string.Join(",", changed));
            Ed.WriteMessage($"\n已关闭 {changed.Count} 个可打印图层(仅显不打印图层)。");
        }

        /// <summary>恢复不打印图层操作关闭的图层。对照 GC@BB#OnNPLay。</summary>
        public static void OnNonPlotLayers()
        {
            var saved = FeatureUtil.ReadNod(NPSavedKey);
            if (string.IsNullOrEmpty(saved)) { Ed.WriteMessage("\n没有可恢复的记录。"); return; }
            var names = saved.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).ToList();
            SetLayersOff(names, false);
            Ed.WriteMessage($"\n已恢复 {names.Count} 个图层。");
        }

        static void SetLayersOff(List<string> names, bool off)
        {
            using (var tr = Db.TransactionManager.StartTransaction())
            {
                var lt = (LayerTable)tr.GetObject(Db.LayerTableId, OpenMode.ForRead);
                foreach (var n in names)
                {
                    if (!lt.Has(n)) continue;
                    var ltr = (LayerTableRecord)tr.GetObject(lt[n], OpenMode.ForWrite);
                    ltr.IsOff = off;
                }
                tr.Commit();
            }
        }

        /// <summary>不打印图块检查：列出块定义中位于不打印图层上的实体。对照 GC@BC#NPLayTil。</summary>
        public static void CheckNonPlotInBlocks()
        {
            var report = new List<string>();
            using (var tr = Db.TransactionManager.StartTransaction())
            {
                var bt = (BlockTable)tr.GetObject(Db.BlockTableId, OpenMode.ForRead);
                foreach (var btrId in bt)
                {
                    var btr = (BlockTableRecord)tr.GetObject(btrId, OpenMode.ForRead);
                    if (btr.IsLayout || btr.IsAnonymous || btr.IsXref) continue;
                    var layers = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var entId in btr)
                    {
                        var ent = tr.GetObject(entId, OpenMode.ForRead) as Entity;
                        if (ent == null) continue;
                        var lt = (LayerTable)tr.GetObject(Db.LayerTableId, OpenMode.ForRead);
                        if (!lt.Has(ent.Layer)) continue;
                        var ltr = (LayerTableRecord)tr.GetObject(lt[ent.Layer], OpenMode.ForRead);
                        if (!ltr.Plottable) layers.Add(ent.Layer);
                    }
                    if (layers.Count > 0)
                        report.Add($"块 [{btr.Name}]: " + string.Join(", ", layers));
                }
            }
            if (report.Count == 0) Ed.WriteMessage("\n所有块内实体均不在不打印图层上。");
            else
            {
                Ed.WriteMessage($"\n共 {report.Count} 个块包含不打印图层实体:");
                foreach (var r in report) Ed.WriteMessage("\n  " + r);
            }
        }

        /// <summary>不打印图块置入【0】图层：把块定义中不打印图层实体移到 "0" 层。对照 GC@BD#NPLayTil0。</summary>
        public static void NonPlotToZero()
        {
            int count = 0;
            using (var tr = Db.TransactionManager.StartTransaction())
            {
                var bt = (BlockTable)tr.GetObject(Db.BlockTableId, OpenMode.ForRead);
                foreach (var btrId in bt)
                {
                    var btr = (BlockTableRecord)tr.GetObject(btrId, OpenMode.ForWrite);
                    if (btr.IsLayout || btr.IsXref) continue;
                    foreach (var entId in btr)
                    {
                        var ent = tr.GetObject(entId, OpenMode.ForWrite) as Entity;
                        if (ent == null) continue;
                        var lt = (LayerTable)tr.GetObject(Db.LayerTableId, OpenMode.ForRead);
                        if (!lt.Has(ent.Layer)) continue;
                        var ltr = (LayerTableRecord)tr.GetObject(lt[ent.Layer], OpenMode.ForRead);
                        if (!ltr.Plottable) { ent.Layer = "0"; count++; }
                    }
                }
                tr.Commit();
            }
            Ed.WriteMessage($"\n已将 {count} 个块内实体移至 0 层。");
        }

        // ---- 隐藏实体体系（专用关闭层 ORN_HIDDEN + NOD 记录原层） ----
        const string HiddenLayer = "ORN_HIDDEN";
        const string HiddenMapKey = "Hidden_Map";

        static string ReadHiddenMap() => FeatureUtil.ReadNod(HiddenMapKey) ?? "";
        static void WriteHiddenMap(string v) => FeatureUtil.WriteNod(HiddenMapKey, v);

        static Dictionary<string, string> ParseMap(string s)
        {
            var d = new Dictionary<string, string>();
            foreach (var item in (s ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = item.Split('|');
                if (kv.Length == 2) d[kv[0]] = kv[1];
            }
            return d;
        }

        static string MapToString(Dictionary<string, string> d) =>
            string.Join(";", d.Select(kv => kv.Key + "|" + kv.Value));

        /// <summary>隐藏实体：移动到 ORN_HIDDEN 关闭层并记录原层。对照 Hide-Selection-Objects。</summary>
        public static void HideSelection()
        {
            var pso = new PromptSelectionOptions { Message = "\n选择要隐藏的实体: " };
            var ss = Ed.GetSelection(pso);
            if (ss.Status != PromptStatus.OK) return;

            FeatureUtil.EnsureLayer(HiddenLayer, 7, off: true, noPlot: true);
            var map = ParseMap(ReadHiddenMap());
            int n = 0;
            using (var tr = Db.TransactionManager.StartTransaction())
            {
                foreach (var id in ss.Value.GetObjectIds())
                {
                    var h = id.Handle.ToString();
                    var ent = tr.GetObject(id, OpenMode.ForWrite) as Entity;
                    if (ent == null || map.ContainsKey(h)) continue;
                    map[h] = ent.Layer;
                    ent.Layer = HiddenLayer;
                    n++;
                }
                tr.Commit();
            }
            WriteHiddenMap(MapToString(map));
            Ed.WriteMessage($"\n已隐藏 {n} 个实体(可用\"显示隐藏实体\"恢复)。");
        }

        /// <summary>显示隐藏实体。对照 Show-all-objects。</summary>
        public static void ShowHidden()
        {
            var map = ParseMap(ReadHiddenMap());
            if (map.Count == 0) { Ed.WriteMessage("\n当前没有隐藏实体记录。"); return; }
            int n = 0;
            using (var tr = Db.TransactionManager.StartTransaction())
            {
                var bt = (BlockTable)tr.GetObject(Db.BlockTableId, OpenMode.ForRead);
                var ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                foreach (var id in ms)
                {
                    var ent = tr.GetObject(id, OpenMode.ForWrite) as Entity;
                    if (ent == null) continue;
                    var h = id.Handle.ToString();
                    if (map.TryGetValue(h, out var origLayer))
                    {
                        ent.Layer = origLayer;
                        map.Remove(h);
                        n++;
                    }
                }
                tr.Commit();
            }
            WriteHiddenMap(MapToString(map));
            Ed.WriteMessage($"\n已恢复 {n} 个实体。");
        }

        /// <summary>隐藏状态管理：按名称保存/恢复隐藏映射。对照 Hide#State#Management。</summary>
        public static void HideStateManagement()
        {
            var pko = new PromptKeywordOptions("\n隐藏状态管理 [保存(S)/恢复(R)/列表(L)]: ");
            pko.Keywords.Add("Save", "Save", "保存(S)");
            pko.Keywords.Add("Restore", "Restore", "恢复(R)");
            pko.Keywords.Add("List", "List", "列表(L)");
            var r = Ed.GetKeywords(pko);
            if (r.Status != PromptStatus.OK) return;

            if (r.StringResult == "List")
            {
                Ed.WriteMessage("\n已保存的隐藏状态: " + (FeatureUtil.ReadNod("HideStates_Index") ?? "(无)"));
                return;
            }

            var psi = new PromptStringOptions("\n输入状态名称: ") { AllowEmpty = false };
            var name = Ed.GetString(psi).Value.Trim();
            if (string.IsNullOrEmpty(name)) return;

            if (r.StringResult == "Save")
            {
                WriteHiddenMapState(name);
                var idx = (FeatureUtil.ReadNod("HideStates_Index") ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).ToList();
                if (!idx.Contains(name)) idx.Add(name);
                FeatureUtil.WriteNod("HideStates_Index", string.Join(",", idx));
                Ed.WriteMessage($"\n隐藏状态 [{name}] 已保存({ParseMap(ReadHiddenMap()).Count} 条)。");
            }
            else
            {
                var map = ParseMap(FeatureUtil.ReadNod("HideState_" + name));
                if (map.Count == 0) { Ed.WriteMessage("\n该状态不存在或为空。"); return; }
                FeatureUtil.EnsureLayer(HiddenLayer, 7, off: true, noPlot: true);
                int n = 0;
                using (var tr = Db.TransactionManager.StartTransaction())
                {
                    var bt = (BlockTable)tr.GetObject(Db.BlockTableId, OpenMode.ForRead);
                    var ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                    foreach (var id in ms)
                    {
                        var ent = tr.GetObject(id, OpenMode.ForWrite) as Entity;
                        if (ent == null) continue;
                        var h = id.Handle.ToString();
                        if (map.TryGetValue(h, out var layer)) { ent.Layer = layer; n++; }
                    }
                    tr.Commit();
                }
                Ed.WriteMessage($"\n已恢复隐藏状态 [{name}]: {n} 个实体还原图层。");
            }
        }

        static void WriteHiddenMapState(string name)
        {
            // 复用当前 Hidden_Map 值写到独立键
            var cur = ReadHiddenMap();
            FeatureUtil.WriteNod("HideState_" + name, cur);
        }

        /// <summary>图层管理（无 DCL 版）：批量建层 / 同名层匹配提示。对照 orance#Layer_Management。</summary>
        public static void LayerManagement()
        {
            var pko = new PromptKeywordOptions("\n图层管理 [批量建层(B)/列出图层并匹配同名(L)]: ");
            pko.Keywords.Add("Batch", "Batch", "批量建层(B)");
            pko.Keywords.Add("Match", "Match", "同名匹配(L)");
            var r = Ed.GetKeywords(pko);
            if (r.Status != PromptStatus.OK) return;

            if (r.StringResult == "Batch")
            {
                var psi = new PromptStringOptions("\n输入图层名(逗号分隔,可带 颜色号 如: 梁-1,柱-3,7): ");
                var names = Ed.GetString(psi).Value;
                int created = 0;
                foreach (var item in names.Split(new[] { ',', '，' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var parts = item.Trim().Split('-');
                    string lname = parts[0].Trim();
                    short color = 7;
                    if (parts.Length > 1 && short.TryParse(parts[1].Trim(), out var c)) color = c;
                    FeatureUtil.EnsureLayer(lname, color);
                    created++;
                }
                Ed.WriteMessage($"\n已确保 {created} 个图层存在。");
            }
            else
            {
                using (var tr = Db.TransactionManager.StartTransaction())
                {
                    var lt = (LayerTable)tr.GetObject(Db.LayerTableId, OpenMode.ForRead);
                    foreach (var id in lt)
                    {
                        var ltr = (LayerTableRecord)tr.GetObject(id, OpenMode.ForRead);
                        string desc = "";
                        try { desc = ltr.Description ?? ""; } catch { }
                        Ed.WriteMessage($"\n  {ltr.Name,-30} 状态:{(ltr.IsOff ? "关" : "开")} 冻结:{(ltr.IsFrozen ? "Y" : "N")} {(string.IsNullOrEmpty(desc) ? "" : "描述:" + desc)}");
                    }
                }
            }
        }

        /// <summary>图层状态管理：按名称保存/恢复图层全套状态。对照 Layer#State#Management。</summary>
        public static void LayerStateManagement()
        {
            var pko = new PromptKeywordOptions("\n图层状态管理 [保存(S)/恢复(R)/列表(L)]: ");
            pko.Keywords.Add("Save", "Save", "保存(S)");
            pko.Keywords.Add("Restore", "Restore", "恢复(R)");
            pko.Keywords.Add("List", "List", "列表(L)");
            var r = Ed.GetKeywords(pko);
            if (r.Status != PromptStatus.OK) return;

            if (r.StringResult == "List")
            {
                Ed.WriteMessage("\n已保存的图层状态: " + (FeatureUtil.ReadNod("LayerStates_Index") ?? "(无)"));
                return;
            }

            var name = Ed.GetString(new PromptStringOptions("\n输入状态名称: ")).Value.Trim();
            if (string.IsNullOrEmpty(name)) return;

            if (r.StringResult == "Save")
            {
                var sb = new System.Text.StringBuilder();
                using (var tr = Db.TransactionManager.StartTransaction())
                {
                    var lt = (LayerTable)tr.GetObject(Db.LayerTableId, OpenMode.ForRead);
                    foreach (var id in lt)
                    {
                        var ltr = (LayerTableRecord)tr.GetObject(id, OpenMode.ForRead);
                        // 层名|颜色|线型|开|冻结|锁定|打印
                        var ci = ltr.Color.ColorIndex;
                        string ltName;
                        try { ltName = ((LayerTableRecord)tr.GetObject(ltr.LinetypeObjectId, OpenMode.ForRead)).Name; }
                        catch { ltName = "Continuous"; }
                        sb.Append($"{ltr.Name}|{ci}|{ltName}|{(ltr.IsOff ? 1 : 0)}|{(ltr.IsFrozen ? 1 : 0)}|{(ltr.IsLocked ? 1 : 0)}|{(ltr.Plottable ? 1 : 0)};");
                    }
                }
                FeatureUtil.WriteNod("LayerState_" + name, sb.ToString());
                var idx = (FeatureUtil.ReadNod("LayerStates_Index") ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).ToList();
                if (!idx.Contains(name)) idx.Add(name);
                FeatureUtil.WriteNod("LayerStates_Index", string.Join(",", idx));
                Ed.WriteMessage($"\n图层状态 [{name}] 已保存。");
            }
            else
            {
                var data = FeatureUtil.ReadNod("LayerState_" + name);
                if (string.IsNullOrEmpty(data)) { Ed.WriteMessage("\n该图层状态不存在。"); return; }
                int n = 0;
                using (var tr = Db.TransactionManager.StartTransaction())
                {
                    var lt = (LayerTable)tr.GetObject(Db.LayerTableId, OpenMode.ForRead);
                    foreach (var item in data.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        var f = item.Split('|');
                        if (f.Length < 7 || !lt.Has(f[0])) continue;
                        var ltr = (LayerTableRecord)tr.GetObject(lt[f[0]], OpenMode.ForWrite);
                        ltr.Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci, short.Parse(f[1]));
                        try
                        {
                            var ltt = (LinetypeTable)tr.GetObject(Db.LinetypeTableId, OpenMode.ForRead);
                            if (ltt.Has(f[2])) ltr.LinetypeObjectId = ltt[f[2]];
                        }
                        catch { }
                        ltr.IsOff = f[3] == "1";
                        ltr.IsFrozen = f[4] == "1";
                        ltr.IsLocked = f[5] == "1";
                        ltr.Plottable = f[6] == "1";
                        n++;
                    }
                    tr.Commit();
                }
                Ed.WriteMessage($"\n已恢复图层状态 [{name}]: {n} 个图层。");
            }
        }

        // ============ 视口 / 视图 / 标注 ============

        /// <summary>左右双视口。</summary>
        public static void ViewportLR() =>
            FeatureHost.Doc.SendStringToExecute("_.-VPORTS\n_SI\n_.-VPORTS\n2\nL\n", true, false, true);

        /// <summary>上下双视口。</summary>
        public static void ViewportUD() =>
            FeatureHost.Doc.SendStringToExecute("_.-VPORTS\n_SI\n_.-VPORTS\n2\nH\n", true, false, true);

        /// <summary>视口合并。</summary>
        public static void ViewportMerge() =>
            FeatureHost.Doc.SendStringToExecute("_.-VPORTS\n_J\n", true, false, true);

        /// <summary>关闭其余视口。</summary>
        public static void ViewportCloseOthers() =>
            FeatureHost.Doc.SendStringToExecute("_.-VPORTS\n_SI\n", true, false, true);

        // 视口同步（COM dynamic，对照原 lisp 的 vla-ZoomCenter 方案）
        const string SyncKey = "VPSync";

        static dynamic Acad => Application.AcadApplication;

        static double[] GetViewCenter()
        {
            var v = FeatureHost.Doc.GetVariable("VIEWCTR");
            return new[] { Convert.ToDouble(((double[])v)[0]), Convert.ToDouble(((double[])v)[1]) };
        }

        static double GetViewSize() => Convert.ToDouble(FeatureHost.Doc.GetVariable("VIEWSIZE"));

        static int CurrentCvPort() => Convert.ToInt32(FeatureHost.Doc.GetVariable("CVPORT"));

        static void ZoomCenter(double x, double y, double height)
        {
            Acad.ZoomCenter(new double[] { x, y, 0 }, height);
        }

        /// <summary>左右视口同步-重设参照点：拾取左右两个参照点。</summary>
        public static void ViewportSyncSetBase()
        {
            var p1 = Ed.GetPoint("\n左视口参照点: ").Value;
            var p2 = Ed.GetPoint("\n右视口参照点: ").Value;
            FeatureUtil.WriteNod(SyncKey, $"{p1.X}|{p1.Y}|{p2.X}|{p2.Y}");
            Ed.WriteMessage("\n参照点已设置。");
        }

        /// <summary>左右视口同步：左视口记住视图，切到右视口再执行一次即按参照点换算同步。对照 Viewport-Syn。</summary>
        public static void ViewportSync()
        {
            var baseStr = FeatureUtil.ReadNod(SyncKey);
            double st0x, st0y, st1x, st1y;
            if (string.IsNullOrEmpty(baseStr))
            {
                // 未设参照点：直接应用记住的视图
                var saved = FeatureUtil.ReadNod(SyncKey + "_View");
                if (string.IsNullOrEmpty(saved)) { Ed.WriteMessage("\n请在左视口先执行一次本命令记录视图，或先设置参照点。"); return; }
                var f = saved.Split('|');
                ZoomCenter(double.Parse(f[0]), double.Parse(f[1]), double.Parse(f[2]));
                FeatureUtil.WriteNod(SyncKey + "_View", null);
                Ed.WriteMessage("\n视图已同步。");
                return;
            }
            var b = baseStr.Split('|');
            st0x = double.Parse(b[0]); st0y = double.Parse(b[1]);
            st1x = double.Parse(b[2]); st1y = double.Parse(b[3]);

            var c = GetViewCenter();
            var size = GetViewSize();
            var dLeft = Math.Sqrt((c[0] - st0x) * (c[0] - st0x) + (c[1] - st0y) * (c[1] - st0y));
            var dRight = Math.Sqrt((c[0] - st1x) * (c[0] - st1x) + (c[1] - st1y) * (c[1] - st1y));

            if (CurrentCvPort() == 1 || dLeft <= dRight)
            {
                // 当前在左：记录视图
                FeatureUtil.WriteNod(SyncKey + "_View", $"{c[0]}|{c[1]}|{size}");
                Ed.WriteMessage("\n左视口视图已记录，切换到右视口后再次执行即可同步。");
            }
            else
            {
                var saved = FeatureUtil.ReadNod(SyncKey + "_View");
                if (string.IsNullOrEmpty(saved)) { Ed.WriteMessage("\n没有已记录的左视口视图。"); return; }
                var f = saved.Split('|');
                var cx = double.Parse(f[0]); var cy = double.Parse(f[1]); var h = double.Parse(f[2]);
                ZoomCenter(st1x + (cx - st0x), st1y + (cy - st0y), h);
                Ed.WriteMessage("\n右视口已按参照点同步。");
            }
        }

        /// <summary>视图切换-重设参照点（同参照点逻辑，用于双视口联动缩放）。对照 gc:views-switching_Set-Base-Pt。</summary>
        public static void ViewSwitchingSetBase() => ViewportSyncSetBase();

        /// <summary>视图切换：双视口 + 联动缩放（对照 gc:views-switching）。</summary>
        public static void ViewSwitching()
        {
            var baseStr = FeatureUtil.ReadNod(SyncKey);
            if (string.IsNullOrEmpty(baseStr))
            {
                Ed.WriteMessage("\n请先设置参照点(视图切换-重设参照点)。");
                return;
            }
            var b = baseStr.Split('|');
            double st0x = double.Parse(b[0]), st0y = double.Parse(b[1]);
            double st1x = double.Parse(b[2]), st1y = double.Parse(b[3]);

            if (Convert.ToString(FeatureHost.Doc.GetVariable("CTAB")).ToUpper() != "MODEL") return;

            // 保证左右双视口
            FeatureHost.Doc.SendStringToExecute("_.-VPORTS\n_SI\n_.-VPORTS\n2\nL\n", true, false, true);

            var c = GetViewCenter();
            var size = GetViewSize();
            var dLeft = Math.Sqrt((c[0] - st0x) * (c[0] - st0x) + (c[1] - st0y) * (c[1] - st0y));
            var dRight = Math.Sqrt((c[0] - st1x) * (c[0] - st1x) + (c[1] - st1y) * (c[1] - st1y));

            if (CurrentCvPort() == 1 || dLeft <= dRight)
            {
                FeatureUtil.WriteNod(SyncKey + "_View", $"{c[0]}|{c[1]}|{size}");
                Ed.WriteMessage("\n当前视图已记录，切换到另一视口后执行可联动。");
            }
            else
            {
                var saved = FeatureUtil.ReadNod(SyncKey + "_View");
                if (string.IsNullOrEmpty(saved)) { Ed.WriteMessage("\n没有记录的视图。"); return; }
                var f = saved.Split('|');
                var cx = double.Parse(f[0]); var cy = double.Parse(f[1]); var h = double.Parse(f[2]);
                ZoomCenter(st1x + (cx - st0x), st1y + (cy - st0y), h);
            }
        }

        /// <summary>标注避让（简化版）：检测尺寸文字重叠并按步距错开。对照 nameless:Size-avoidance。</summary>
        public static void DimAvoidance()
        {
            var pso = new PromptSelectionOptions { Message = "\n选择要避让的尺寸标注: " };
            pso.AddAllowedClass(typeof(Dimension), true);
            var ss = Ed.GetSelection(pso);
            if (ss.Status != PromptStatus.OK) return;

            var pdo = new PromptDoubleOptions("\n避让步距<10>: ") { DefaultValue = 10.0, AllowNegative = false };
            var step = Ed.GetDouble(pdo).Value;

            var dims = new List<Dimension>();
            using (var tr = Db.TransactionManager.StartTransaction())
            {
                foreach (var id in ss.Value.GetObjectIds())
                {
                    var d = tr.GetObject(id, OpenMode.ForWrite) as Dimension;
                    if (d != null) dims.Add(d);
                }

                // 收集文字包围盒（近似：以文字位置为中心，按字高×字数估算）
                var boxes = new List<(Dimension d, Extents3d e)>();
                foreach (var d in dims)
                {
                    try
                    {
                        var tp = d.TextPosition;
                        var h = d.TextHeight > 0 ? d.TextHeight : 2.5;
                        var w = h * 2;   // 近似文字宽度
                        var e = new Extents3d(
                            new Point3d(tp.X - w / 2, tp.Y - h / 2, 0),
                            new Point3d(tp.X + w / 2, tp.Y + h / 2, 0));
                        boxes.Add((d, e));
                    }
                    catch { }
                }

                int moved = 0;
                for (int i = 0; i < boxes.Count; i++)
                {
                    for (int j = i + 1; j < boxes.Count; j++)
                    {
                        var (di, ei) = boxes[i];
                        var (dj, ej) = boxes[j];
                        if (Overlaps(ei, ej))
                        {
                            // 把后一个文字沿 Y 方向抬高一个步距
                            try
                            {
                                var tp = dj.TextPosition;
                                dj.TextPosition = new Point3d(tp.X, tp.Y + step, tp.Z);
                                boxes[j] = (dj, Shift(ej, 0, step));
                                moved++;
                            }
                            catch { }
                        }
                    }
                }
                tr.Commit();
                Ed.WriteMessage($"\n避让完成，调整了 {moved} 处重叠。");
            }
        }

        static bool Overlaps(Extents3d a, Extents3d b) =>
            !(a.MaxPoint.X < b.MinPoint.X || b.MaxPoint.X < a.MinPoint.X ||
              a.MaxPoint.Y < b.MinPoint.Y || b.MaxPoint.Y < a.MinPoint.Y);

        static Extents3d Shift(Extents3d e, double dx, double dy) =>
            new Extents3d(new Point3d(e.MinPoint.X + dx, e.MinPoint.Y + dy, 0),
                          new Point3d(e.MaxPoint.X + dx, e.MaxPoint.Y + dy, 0));

        /// <summary>重置尺寸位置：DXF 70→32、71→5、72→1、53→0。对照 GC@BF#ResetSizePosition。</summary>
        public static void ResetDimPosition()
        {
            var pso = new PromptSelectionOptions { Message = "\n选择要重置的尺寸标注: " };
            pso.AddAllowedClass(typeof(Dimension), true);
            var ss = Ed.GetSelection(pso);
            if (ss.Status != PromptStatus.OK) return;

            int n = 0;
            using (var tr = Db.TransactionManager.StartTransaction())
            {
                foreach (var id in ss.Value.GetObjectIds())
                {
                    var d = tr.GetObject(id, OpenMode.ForWrite) as Dimension;
                    if (d == null) continue;
                    try { d.TextRotation = 0; } catch { }                 // 53 → 0
                    try { SetProp(d, "TextAttachment", 5); } catch { }    // 71 → 5
                    try { SetProp(d, "TextLineSpacing", 1); } catch { }   // 72 → 1
                    try { d.DimensionType = 32; } catch { }               // 70 → 32
                    n++;
                }
                tr.Commit();
            }
            Ed.WriteMessage($"\n已重置 {n} 个尺寸标注。");
        }

        static void SetProp(object obj, string prop, object value)
        {
            var p = obj.GetType().GetProperty(prop,
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
            if (p != null && p.CanWrite) p.SetValue(obj, Convert.ChangeType(value, p.PropertyType));
        }

        // ============ 多段线 / 块 ============

        /// <summary>直线转多段线：选线 → PEDIT Join。对照 nameless:pe#Line-to-Polyline。</summary>
        public static void LineToPolyline()
        {
            var pso = new PromptSelectionOptions { Message = "\n选择要合并的直线/圆弧: " };
            var ss = Ed.GetSelection(pso);
            if (ss.Status != PromptStatus.OK) return;
            Ed.SetImpliedSelection(ss.Value.GetObjectIds());
            FeatureHost.Doc.SendStringToExecute("_.PEDIT\n_J\n\n", true, false, true);
        }

        /// <summary>批量闭合多段线。对照 nameless:Closed-Polylines。</summary>
        public static void ClosePolylines()
        {
            var pso = new PromptSelectionOptions { Message = "\n选择多段线: " };
            var ss = Ed.GetSelection(pso);
            if (ss.Status != PromptStatus.OK) return;
            int closed = 0, total = 0;
            using (var tr = Db.TransactionManager.StartTransaction())
            {
                foreach (var id in ss.Value.GetObjectIds())
                {
                    var pl = tr.GetObject(id, OpenMode.ForWrite) as Polyline;
                    if (pl == null) continue;
                    total++;
                    if (!pl.Closed) { pl.Closed = true; closed++; }
                }
                tr.Commit();
            }
            Ed.WriteMessage($"\n共 {total} 条多段线，闭合了 {closed} 条。");
        }

        /// <summary>增加多段线顶点：点选线上位置插入顶点。对照 PL:Add-Vertex。</summary>
        public static void AddVertex()
        {
            var peo = new PromptEntityOptions("\n在多段线上点选插入位置: ");
            peo.SetRejectMessage("\n请选择多段线。");
            peo.AddAllowedClass(typeof(Polyline), true);
            var r = Ed.GetEntity(peo);
            if (r.Status != PromptStatus.OK) return;
            var pt = Ed.GetPoint("\n指定插入点: ").Value;

            using (var tr = Db.TransactionManager.StartTransaction())
            {
                var pl = (Polyline)tr.GetObject(r.ObjectId, OpenMode.ForWrite);
                // 找最近参数 → 段号
                var closest = pl.GetClosestPointTo(pt, false);
                double param = pl.GetParameterAtPoint(closest);
                int idx = (int)Math.Ceiling(param);   // 插入到该段之后
                pl.AddVertexAt(idx, new Point2d(pt.X, pt.Y), 0, 0, 0);
                tr.Commit();
            }
            Ed.WriteMessage("\n顶点已插入。");
        }

        /// <summary>减少多段线顶点：点选靠近的顶点删除。对照 PL:Delete-Vertex。</summary>
        public static void DeleteVertex()
        {
            var peo = new PromptEntityOptions("\n选择多段线: ");
            peo.SetRejectMessage("\n请选择多段线。");
            peo.AddAllowedClass(typeof(Polyline), true);
            var r = Ed.GetEntity(peo);
            if (r.Status != PromptStatus.OK) return;
            var pt = Ed.GetPoint("\n点选要删除的顶点附近: ").Value;

            using (var tr = Db.TransactionManager.StartTransaction())
            {
                var pl = (Polyline)tr.GetObject(r.ObjectId, OpenMode.ForWrite);
                if (pl.NumberOfVertices <= 3) { Ed.WriteMessage("\n顶点太少，不再删除。"); tr.Commit(); return; }
                int best = -1; double bestDist = double.MaxValue;
                for (int i = 0; i < pl.NumberOfVertices; i++)
                {
                    var v = pl.GetPoint3dAt(i);
                    var d = v.DistanceTo(pt);
                    if (d < bestDist) { bestDist = d; best = i; }
                }
                pl.RemoveVertexAt(best);
                tr.Commit();
            }
            Ed.WriteMessage("\n顶点已删除。");
        }

        /// <summary>继续多段线：从端点续画直线。对照 wzg:Continue-Polyline。</summary>
        public static void ContinuePolyline()
        {
            var peo = new PromptEntityOptions("\n选择要继续的多段线(取靠近拾取点的端点): ");
            peo.SetRejectMessage("\n请选择多段线。");
            peo.AddAllowedClass(typeof(Polyline), true);
            var r = Ed.GetEntity(peo);
            if (r.Status != PromptStatus.OK) return;

            using (var tr = Db.TransactionManager.StartTransaction())
            {
                var pl = (Polyline)tr.GetObject(r.ObjectId, OpenMode.ForRead);
                var pick = r.PickedPoint;
                var pStart = pl.GetPoint3dAt(0);
                var pEnd = pl.GetPoint3dAt(pl.NumberOfVertices - 1);
                var from = (pick != null && pick.DistanceTo(pStart) < pick.DistanceTo(pEnd)) ? pStart : pEnd;
                FeatureHost.Doc.SendStringToExecute(
                    $"_.LINE\n{from.X.ToString("0.####")},{from.Y.ToString("0.####")}\n", true, false, true);
            }
        }

        /// <summary>智能中心线：两条线的公中线。对照 XB:Centerline。</summary>
        public static void Centerline()
        {
            var peo = new PromptEntityOptions("\n选择第一条线: ");
            peo.AddAllowedClass(typeof(Line), true);
            peo.AddAllowedClass(typeof(Polyline), true);
            var r1 = Ed.GetEntity(peo);
            if (r1.Status != PromptStatus.OK) return;
            peo.Message = "\n选择第二条线: ";
            var r2 = Ed.GetEntity(peo);
            if (r2.Status != PromptStatus.OK) return;

            using (var tr = Db.TransactionManager.StartTransaction())
            {
                var c1 = (Curve)tr.GetObject(r1.ObjectId, OpenMode.ForRead);
                var c2 = (Curve)tr.GetObject(r2.ObjectId, OpenMode.ForRead);
                var e1 = c1.GeometricExtents; var e2 = c2.GeometricExtents;
                // 沿主导方向采样求中点连线
                bool vertical = Math.Abs(e1.MaxPoint.X - e1.MinPoint.X) < Math.Abs(e1.MaxPoint.Y - e1.MinPoint.Y);
                var pl = new Polyline();
                int steps = 20;
                if (vertical)
                {
                    double y0 = Math.Max(e1.MinPoint.Y, e2.MinPoint.Y);
                    double y1 = Math.Min(e1.MaxPoint.Y, e2.MaxPoint.Y);
                    if (y1 <= y0) { Ed.WriteMessage("\n两条线在 Y 方向没有公共区间。"); tr.Commit(); return; }
                    for (int i = 0; i <= steps; i++)
                    {
                        double y = y0 + (y1 - y0) * i / steps;
                        var p1 = c1.GetClosestPointTo(new Point3d(e1.MinPoint.X, y, 0), false);
                        var p2 = c2.GetClosestPointTo(new Point3d(e2.MinPoint.X, y, 0), false);
                        var mid = new Point3d((p1.X + p2.X) / 2, (p1.Y + p2.Y) / 2, 0);
                        pl.AddVertexAt(i, new Point2d(mid.X, mid.Y), 0, 0, 0);
                    }
                }
                else
                {
                    double x0 = Math.Max(e1.MinPoint.X, e2.MinPoint.X);
                    double x1 = Math.Min(e1.MaxPoint.X, e2.MaxPoint.X);
                    if (x1 <= x0) { Ed.WriteMessage("\n两条线在 X 方向没有公共区间。"); tr.Commit(); return; }
                    for (int i = 0; i <= steps; i++)
                    {
                        double x = x0 + (x1 - x0) * i / steps;
                        var p1 = c1.GetClosestPointTo(new Point3d(x, e1.MinPoint.Y, 0), false);
                        var p2 = c2.GetClosestPointTo(new Point3d(x, e2.MinPoint.Y, 0), false);
                        var mid = new Point3d((p1.X + p2.X) / 2, (p1.Y + p2.Y) / 2, 0);
                        pl.AddVertexAt(i, new Point2d(mid.X, mid.Y), 0, 0, 0);
                    }
                }
                FeatureUtil.AppendEntity(pl);
                tr.Commit();
                Ed.WriteMessage("\n中心线已生成。");
            }
        }

        /// <summary>在位编辑块（REFEDIT 封装）。</summary>
        public static void InPlaceEdit() => FeatureHost.Doc.SendStringToExecute("_.REFEDIT\n", true, false, true);
        public static void InPlaceAdd() => FeatureHost.Doc.SendStringToExecute("_.REFSET\n_A\n", true, false, true);
        public static void InPlaceDel() => FeatureHost.Doc.SendStringToExecute("_.REFSET\n_R\n", true, false, true);
        public static void InPlaceClose() => FeatureHost.Doc.SendStringToExecute("_.REFCLOSE\n_D\n", true, false, true);

        /// <summary>外部参照面板。</summary>
        public static void ExternalReferences() =>
            FeatureHost.Doc.SendStringToExecute("_.EXTERNALREFERENCES\n", true, false, true);

        // ============ 其他 ============

        /// <summary>修改块内文字：选块 → 逐个改其中 TEXT/MTEXT。对照 nameless:Modifying-Text-within-Block。</summary>
        public static void ModifyBlockText()
        {
            var peo = new PromptEntityOptions("\n选择要修改文字的块参照: ");
            peo.SetRejectMessage("\n请选择块参照。");
            peo.AddAllowedClass(typeof(BlockReference), true);
            var r = Ed.GetEntity(peo);
            if (r.Status != PromptStatus.OK) return;

            using (var tr = Db.TransactionManager.StartTransaction())
            {
                var br = (BlockReference)tr.GetObject(r.ObjectId, OpenMode.ForRead);
                var btr = (BlockTableRecord)tr.GetObject(br.BlockTableRecord, OpenMode.ForWrite);
                int n = 0;
                foreach (var entId in btr)
                {
                    var t = tr.GetObject(entId, OpenMode.ForWrite) as DBText;
                    var m = tr.GetObject(entId, OpenMode.ForWrite) as MText;
                    if (t != null)
                    {
                        var psi = new PromptStringOptions($"\n块内文字 [{t.TextString}] 新内容(回车保持): ")
                        { DefaultValue = t.TextString, AllowEmpty = true };
                        var v = Ed.GetString(psi);
                        if (v.Status == PromptStatus.OK && !string.Equals(v.Value, t.TextString)) { t.TextString = v.Value; n++; }
                    }
                    else if (m != null)
                    {
                        var psi = new PromptStringOptions($"\n块内MTEXT [{m.Contents}] 新内容(回车保持): ")
                        { DefaultValue = m.Contents, AllowEmpty = true };
                        var v = Ed.GetString(psi);
                        if (v.Status == PromptStatus.OK && !string.Equals(v.Value, m.Contents)) { m.Contents = v.Value; n++; }
                    }
                }
                tr.Commit();
                Ed.WriteMessage($"\n已修改 {n} 处文字。");
            }
        }

        /// <summary>文字刷：源文字属性刷到目标。对照 Text-brush。</summary>
        public static void TextBrush()
        {
            var peo = new PromptEntityOptions("\n选择源文字: ");
            peo.AddAllowedClass(typeof(DBText), true);
            peo.AddAllowedClass(typeof(MText), true);
            var src = Ed.GetEntity(peo);
            if (src.Status != PromptStatus.OK) return;

            string style; double height; double width; short color; string layer;
            using (var tr = Db.TransactionManager.StartTransaction())
            {
                var ent = (Entity)tr.GetObject(src.ObjectId, OpenMode.ForRead);
                style = ent.Layer != null ? GetTextStyleOf(ent, tr) : "Standard";
                height = GetTextHeight(ent);
                width = GetTextWidth(ent);
                color = ent.ColorIndex;
                layer = ent.Layer;
            }

            var pko = new PromptKeywordOptions("\n刷取内容 [仅格式(F)/含内容(C)]: ");
            pko.Keywords.Add("Format", "Format", "仅格式(F)");
            pko.Keywords.Add("Content", "Content", "含内容(C)");
            var kw = Ed.GetKeywords(pko);
            bool withContent = kw.Status == PromptStatus.OK && kw.StringResult == "Content";

            while (true)
            {
                var tgt = Ed.GetEntity(peo.Message = "\n选择目标文字(ESC结束): ");
                if (tgt.Status != PromptStatus.OK) break;
                using (var tr = Db.TransactionManager.StartTransaction())
                {
                    var ent = (Entity)tr.GetObject(tgt.ObjectId, OpenMode.ForWrite);
                    var t = ent as DBText;
                    var m = ent as MText;
                    if (t != null)
                    {
                        t.TextStyleId = GetTextStyleId(style, tr);
                        t.Height = height;
                        t.WidthFactor = width;
                        t.ColorIndex = color;
                        t.Layer = layer;
                        if (withContent) t.TextString = GetSourceText(src.ObjectId, tr);
                    }
                    else if (m != null)
                    {
                        m.TextStyleId = GetTextStyleId(style, tr);
                        m.TextHeight = height;
                        m.ColorIndex = color;
                        m.Layer = layer;
                        if (withContent) m.Contents = GetSourceText(src.ObjectId, tr);
                    }
                    tr.Commit();
                }
            }
            Ed.WriteMessage("\n文字刷结束。");
        }

        static string GetTextStyleOf(Entity ent, Transaction tr)
        {
            var t = ent as DBText;
            if (t != null) return ((TextStyleTableRecord)tr.GetObject(t.TextStyleId, OpenMode.ForRead)).Name;
            var m = ent as MText;
            if (m != null) return ((TextStyleTableRecord)tr.GetObject(m.TextStyleId, OpenMode.ForRead)).Name;
            return "Standard";
        }

        static ObjectId GetTextStyleId(string name, Transaction tr)
        {
            var tt = (TextStyleTable)tr.GetObject(Db.TextStyleTableId, OpenMode.ForRead);
            return tt.Has(name) ? tt[name] : tt["Standard"];
        }

        static double GetTextHeight(Entity ent)
        {
            var t = ent as DBText; if (t != null) return t.Height;
            var m = ent as MText; if (m != null) return m.TextHeight;
            return 2.5;
        }

        static double GetTextWidth(Entity ent)
        {
            var t = ent as DBText;
            if (t != null) { try { return t.WidthFactor; } catch { return 1; } }
            return 1;
        }

        static string GetSourceText(ObjectId id, Transaction tr)
        {
            var t = tr.GetObject(id, OpenMode.ForRead) as DBText;
            if (t != null) return t.TextString;
            var m = tr.GetObject(id, OpenMode.ForRead) as MText;
            return m?.Contents;
        }

        /// <summary>批量偏移：多实体同距偏移。对照 nameless:Batch-offset。</summary>
        public static void BatchOffset()
        {
            var pso = new PromptSelectionOptions { Message = "\n选择要偏移的曲线: " };
            var ss = Ed.GetSelection(pso);
            if (ss.Status != PromptStatus.OK) return;
            var pdo = new PromptDoubleOptions("\n偏移距离: ") { AllowNegative = false, AllowZero = false };
            var dist = Ed.GetDouble(pdo).Value;
            var side = Ed.GetPoint("\n指定偏移侧: ").Value;

            int n = 0;
            using (var tr = Db.TransactionManager.StartTransaction())
            {
                foreach (var id in ss.Value.GetObjectIds())
                {
                    var curve = tr.GetObject(id, OpenMode.ForRead) as Curve;
                    if (curve == null) continue;
                    // 先正向再负向试偏移，取离"偏移侧"更近的一组
                    Entity best = null; double bestDist = double.MaxValue;
                    foreach (var d in new[] { dist, -dist })
                    {
                        try
                        {
                            var ids = new ObjectIdCollection();
                            var objs = curve.GetOffsetCurves(new DoubleCollection(new[] { d }));
                            foreach (Entity o in objs)
                            {
                                var closest = o is Curve c ? c.GetClosestPointTo(side, false) : default(Point3d);
                                var dd = closest.DistanceTo(side);
                                if (dd < bestDist) { bestDist = dd; best = o; }
                            }
                        }
                        catch { }
                    }
                    if (best != null)
                    {
                        var ms = (BlockTableRecord)tr.GetObject(
                            ((BlockTable)tr.GetObject(Db.BlockTableId, OpenMode.ForRead))[BlockTableRecord.ModelSpace],
                            OpenMode.ForWrite);
                        best.SetDatabaseDefaults();
                        ms.AppendEntity(best);
                        tr.AddNewlyCreatedDBObject(best, true);
                        n++;
                    }
                }
                tr.Commit();
            }
            Ed.WriteMessage($"\n已偏移 {n} 个实体。");
        }

        /// <summary>填充拉伸：同步移动填充与其边界（实用化简化版，替代 Overrule 方案）。对照 nameless:Fill-Stretch。</summary>
        public static void FillStretch()
        {
            var peo = new PromptEntityOptions("\n选择填充边界(多段线): ");
            peo.SetRejectMessage("\n请选择与填充关联的多段线边界。");
            peo.AddAllowedClass(typeof(Polyline), true);
            var rb = Ed.GetEntity(peo);
            if (rb.Status != PromptStatus.OK) return;

            // 找关联填充：同层且在其包围盒内的第一个 Hatch
            ObjectId hatchId = ObjectId.Null;
            var p1 = Ed.GetPoint("\n指定基点: ").Value;
            var p2 = Ed.GetPoint("\n指定位移第二点: ").Value;
            var disp = p2 - p1;

            using (var tr = Db.TransactionManager.StartTransaction())
            {
                var bound = (Polyline)tr.GetObject(rb.ObjectId, OpenMode.ForWrite);
                var ext = bound.GeometricExtents;

                var bt = (BlockTable)tr.GetObject(Db.BlockTableId, OpenMode.ForRead);
                var ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                foreach (var id in ms)
                {
                    var h = tr.GetObject(id, OpenMode.ForRead) as Hatch;
                    if (h == null) continue;
                    try
                    {
                        var he = h.GeometricExtents;
                        if (he.MinPoint.X >= ext.MinPoint.X - 1e-6 && he.MaxPoint.X <= ext.MaxPoint.X + 1e-6 &&
                            he.MinPoint.Y >= ext.MinPoint.Y - 1e-6 && he.MaxPoint.Y <= ext.MaxPoint.Y + 1e-6)
                        { hatchId = id; break; }
                    }
                    catch { }
                }

                bound.MoveEntities(disp);
                if (hatchId != ObjectId.Null)
                    ((Hatch)tr.GetObject(hatchId, OpenMode.ForWrite)).MoveEntities(disp);

                tr.Commit();
                Ed.WriteMessage(hatchId != ObjectId.Null ? "\n边界与填充已同步移动。" : "\n边界已移动(未找到同范围填充)。");
            }
        }
    }

    /// <summary>上一个选择集缓存（随命令结束更新）。</summary>
    public static class PrevSelectionStore
    {
        public static List<ObjectId> Last { get; private set; } = new List<ObjectId>();
        public static void Update(Editor ed)
        {
            try
            {
                var ss = ed.SelectImplied();
                if (ss.Status == PromptStatus.OK && ss.Value != null && ss.Value.Count > 0)
                    Last = ss.Value.GetObjectIds().ToList();
            }
            catch { }
        }
    }
}
