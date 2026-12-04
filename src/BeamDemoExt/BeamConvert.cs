// ============================================================================
//  BeamConvert —— 转换旧梁（BDDCVT）：普通多段线/直线梁 → 可操作智能梁
//
//  纯几何反推（旧梁没有 XData，只能从图元形态识别），识别成功后写 BDDEMO
//  XData 并原地重生成（保留原图层与绘制顺序），随即获得夹点调整能力：
//    · 带 BDDEMO 数据的跳过（已是智能梁）
//    · 直线 / 2 顶点无凸度多段线 → 单线直梁（比例取全局设置）
//    · 2 顶点带凸度 → 单线弧梁（凸度反算圆心与弧中点）
//    · 多顶点直轮廓 → 双线直梁：最长边定轴向；与轴向平行的长边法向偏移
//      聚类定梁宽与中心线；端部样式按极值处顶点簇形状识别——
//      刚接（≥3 顶点含中心线尖点，端点外推 100）/ 铰接（单个中心线尖点）/
//      端帽（2 个全宽顶点 = 悬挑端或无符号普通框，双侧端帽按两端刚接）
//    · 多顶点带凸度 → 双线弧梁：两条最长凸度边反算同心圆，平均半径定中心线
//      弧；顶点投影到弧长坐标后端部签名与直梁一致，理论端点在中心线圆上重算
//    · 端部样式按图元识别（同口径轮廓可完整还原 刚接/铰接/悬挑 组合）；
//      单线梁无端部几何，按图层推断（含"次梁"→ 两端铰接，否则两端刚接）
// ============================================================================

using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;

namespace BeamDemoExt
{
    internal static class BeamConvert
    {
        /// <summary>刚接端轮廓尖端到理论端点的内缩量（对齐 BeamGeom 口径 a=100）。</summary>
        private const double RigidInset = 100;

        // ---------------- 命令入口 ----------------
        public static void Run(DemoSettings settings)
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null || settings == null) return;
            var ed = doc.Editor;
            try
            {
                ed.WriteMessage("\n选择要转换为智能梁的普通梁（多段线/直线，窗选/框选，回车结束）:");
                var psr = ed.GetSelection();
                if (psr.Status != PromptStatus.OK || psr.Value.Count == 0) return;

                int ok = 0, already = 0, fail = 0;
                using (doc.LockDocument())
                using (var tr = doc.TransactionManager.StartTransaction())
                {
                    foreach (ObjectId id in psr.Value.GetObjectIds())
                    {
                        var ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                        if (ent == null || ent.IsErased) continue;
                        var line = ent as Line;
                        var pl = ent as Polyline;
                        if (line == null && pl == null) continue;
                        try
                        {
                            if (pl != null && BeamGeom.FromEntity(pl) != null) { already++; continue; }

                            Polyline target = pl;
                            if (target == null)
                            {
                                // 直线 → 先包成两顶点多段线（保留图层），后续统一走识别/重生成
                                target = WrapLine(tr, line);
                                if (target == null)
                                {
                                    fail++;
                                    ed.WriteMessage("\n[" + ent.Handle + "] 直线所在空间不支持，跳过。");
                                    continue;
                                }
                                line.UpgradeOpen();
                                line.Erase();
                            }

                            target.UpgradeOpen();
                            BeamGeom g;
                            string err;
                            if (!TryConvert(target, settings, out g, out err))
                            {
                                fail++;
                                ed.WriteMessage("\n[" + target.Handle + "] 无法识别：" + err);
                                continue;
                            }

                            BeamGeom.Regenerate(target, g);   // 原地重生成：重建顶点 + 辅助线 + 写 XData
                            if (BeamGeom.ShowNumbers) BeamGeom.EnsureNumberText(target);
                            ok++;
                            ed.WriteMessage(string.Format("\n[{0}] → {1}·{2}，{3}={4:0.#}。",
                                target.Handle, g.ModeName, g.TypeName,
                                g.IsDouble ? "梁宽" : "比例S", g.Size));
                        }
                        catch (Exception exBeam)
                        {
                            fail++;
                            Trace.Log("BDDCVT [" + ent.Handle + "]", exBeam);
                            ed.WriteMessage("\n[" + ent.Handle + "] 转换出错已跳过：" + exBeam.Message);
                        }
                    }
                    tr.Commit();
                }
                ed.WriteMessage(string.Format(
                    "\n转换完成：成功 {0}，已是智能梁 {1}，失败 {2}。" +
                    "\n端部样式已按轮廓识别（刚接/铰接/悬挑；单线梁按图层推断），可用端部夹点继续切换。",
                    ok, already, fail));
            }
            catch (Exception ex)
            {
                Trace.Log("BDDCVT 异常", ex);
                try { ed.WriteMessage("\nBDDCVT 执行失败：" + ex.Message); } catch { }
            }
        }

        /// <summary>直线 → 两顶点多段线（保留图层），返回 null 表示失败。</summary>
        private static Polyline WrapLine(Transaction tr, Line line)
        {
            try
            {
                var np = new Polyline();
                np.SetDatabaseDefaults();
                np.AddVertexAt(0, new Point2d(line.StartPoint.X, line.StartPoint.Y), 0, 0, 0);
                np.AddVertexAt(1, new Point2d(line.EndPoint.X, line.EndPoint.Y), 0, 0, 0);
                np.Elevation = line.StartPoint.Z;
                np.LayerId = line.LayerId;
                np.ColorIndex = 256;
                var owner = (BlockTableRecord)tr.GetObject(line.BlockId, OpenMode.ForWrite);
                owner.AppendEntity(np);
                tr.AddNewlyCreatedDBObject(np, true);
                return np;
            }
            catch (Exception ex) { Trace.Log("WrapLine", ex); return null; }
        }

        // ---------------- 识别入口 ----------------
        private static bool TryConvert(Polyline pl, DemoSettings s, out BeamGeom g, out string err)
        {
            g = null; err = null;
            int n = pl.NumberOfVertices;
            if (n < 2) { err = "顶点不足"; return false; }

            double z = pl.Elevation;
            var pts = new Point3d[n];
            var blg = new double[n];
            for (int i = 0; i < n; i++)
            {
                var p2 = pl.GetPoint3dAt(i);
                pts[i] = new Point3d(p2.X, p2.Y, z);
                blg[i] = pl.GetBulgeAt(i);
            }
            bool closed = pl.Closed;
            int m = closed ? n : n - 1;
            bool hasBulge = false;
            for (int i = 0; i < m; i++)
                if (Math.Abs(blg[i]) > 1e-6) { hasBulge = true; break; }

            bool ok;
            if (n == 2 && !closed)
            {
                ok = hasBulge
                    ? BuildArcSingle(pts[0], pts[1], blg[0], s, pl.Layer, out g, out err)
                    : BuildLineSingle(pts[0], pts[1], s, pl.Layer, out g, out err);
            }
            else if (hasBulge)
            {
                ok = TryArcDouble(pts, blg, closed, s, out g, out err);
            }
            else
            {
                ok = TryStraightDouble(pts, closed, s, out g, out err);
            }
            if (!ok) return false;

            // 用识别参数试重建：几何不成立（如弧三点共线）就地报失败，不写坏实体
            var verts = g.BuildVerts();
            if (verts == null || verts.Count < 2) { err = "按识别参数重建失败（几何无效）"; return false; }
            return true;
        }

        // ---------------- 单线：直线 ----------------
        private static bool BuildLineSingle(Point3d a, Point3d b, DemoSettings s, string layer,
                                            out BeamGeom g, out string err)
        {
            g = null; err = null;
            if (a.DistanceTo(b) < 100) { err = "梁长太短（<100）"; return false; }
            g = new BeamGeom { Mode = 1, Type = TypeHint(layer), Size = s.Scale, S = a, E = b, IsArc = false };
            return true;
        }

        // ---------------- 单线：弧线（两顶点带凸度） ----------------
        private static bool BuildArcSingle(Point3d a, Point3d b, double bulge, DemoSettings s, string layer,
                                           out BeamGeom g, out string err)
        {
            g = null; err = null;
            Point3d c; double r; int sign;
            if (!CircleFromChord(a, b, bulge, out c, out r, out sign))
            { err = "凸度无效（近整圆或零弦长）"; return false; }

            double aA = Math.Atan2(a.Y - c.Y, a.X - c.X);
            double aB = Math.Atan2(b.Y - c.Y, b.X - c.X);
            double sweep = Norm2Pi(sign > 0 ? aB - aA : aA - aB);
            if (sweep < 0.02) { err = "弧扫掠过小"; return false; }

            var mv = PointOnCircle(c, r, aA + sign * sweep / 2, a.Z);
            g = new BeamGeom { Mode = 1, Type = TypeHint(layer), Size = s.Scale, S = a, E = b, IsArc = true, M = mv };
            return true;
        }

        // ---------------- 双线：直轮廓 ----------------
        private static bool TryStraightDouble(Point3d[] pts, bool closed, DemoSettings s,
                                              out BeamGeom g, out string err)
        {
            g = null; err = null;
            int n = pts.Length;
            var segs = new List<Point3d[]>();
            int m = closed ? n : n - 1;
            for (int i = 0; i < m; i++)
            {
                var a = pts[i]; var b = pts[(i + 1) % n];
                if (a.DistanceTo(b) > 1e-7) segs.Add(new[] { a, b });
            }
            if (segs.Count < 2) { err = "有效边不足"; return false; }

            // 轴向 = 最长边方向
            double best = 0;
            var dir = new Vector3d(1, 0, 0);
            foreach (var sg in segs)
            {
                double len = sg[0].DistanceTo(sg[1]);
                if (len > best)
                {
                    best = len;
                    var d = sg[1] - sg[0];
                    dir = new Vector3d(d.X, d.Y, 0);
                }
            }
            double dl = dir.Length;
            if (dl < 1e-9) { err = "轮廓退化"; return false; }
            dir /= dl;
            var perp = BeamGeom.PerpCCW(dir);
            var b0 = pts[0];

            double umin = double.MaxValue, umax = double.MinValue;
            double vmin = double.MaxValue, vmax = double.MinValue;
            foreach (var p in pts)
            {
                var d = p - b0;
                double u = d.DotProduct(dir), v = d.DotProduct(perp);
                umin = Math.Min(umin, u); umax = Math.Max(umax, u);
                vmin = Math.Min(vmin, v); vmax = Math.Max(vmax, v);
            }
            double Lu = umax - umin, Lv = vmax - vmin;
            if (Lu < 2 * Lv || Lu < 100)
            { err = "轮廓不像双线梁（长宽比不足，Lu=" + Lu.ToString("0.#") + " Lv=" + Lv.ToString("0.#") + "）"; return false; }

            // 梁宽：与轴向平行的长边的法向偏移聚类（排除端部符号的短边）
            var offs = new List<double>();
            foreach (var sg in segs)
            {
                var d = sg[1] - sg[0]; double len = d.Length;
                if (len < 0.3 * Lu) continue;
                var ud = new Vector3d(d.X, d.Y, 0) / len;
                if (Math.Abs(ud.DotProduct(dir)) < 0.9) continue;
                offs.Add((sg[0] - b0).DotProduct(perp));
            }
            double width, v0, lo, hi;
            if (GroupExtremes(offs, 2.0, out lo, out hi)) { width = hi - lo; v0 = (hi + lo) / 2; }
            else { width = Lv; v0 = (vmin + vmax) / 2; }
            if (width < 20 || width > 2000)
            { err = "识别梁宽 " + width.ToString("0.#") + " 超出合理范围（20~2000）"; return false; }
            width = Math.Round(width);

            // 端点与端部样式：按极值处顶点簇形状识别（刚接/铰接/端帽）
            // vs 减去中心线偏移 v0，使"尖点在中心线上"的判断与轮廓首顶点位置无关
            var us = new List<double>();
            var vs = new List<double>();
            foreach (var p in pts)
            {
                var d = p - b0;
                us.Add(d.DotProduct(dir));
                vs.Add(d.DotProduct(perp) - v0);
            }
            int stEnd = DetectEnd(us, vs, umin, true, width, out double su);
            int enEnd = DetectEnd(us, vs, umax, false, width, out double eu);
            if (stEnd == BeamGeom.EndC && enEnd == BeamGeom.EndC)
            {
                // 两端都是普通端帽 → 普通矩形框（无端部符号）：按两端刚接
                stEnd = BeamGeom.EndR;
                enEnd = BeamGeom.EndR;
            }
            int type = BeamGeom.TypeFromEnds(stEnd, enEnd, true);
            if (type == 0) { stEnd = BeamGeom.EndR; enEnd = BeamGeom.EndR; type = 1; }
            if (eu - su < 100) { err = "梁长太短"; return false; }

            var ps = b0 + dir * su + perp * v0; ps = new Point3d(ps.X, ps.Y, b0.Z);
            var pe = b0 + dir * eu + perp * v0; pe = new Point3d(pe.X, pe.Y, b0.Z);
            g = new BeamGeom { Mode = 0, Type = type, Size = width, S = ps, E = pe, IsArc = false };
            return true;
        }

        // ---------------- 双线：弧轮廓 ----------------
        private sealed class ArcSeg { public Point3d A, B; public double Bulge, Chord; }

        private static bool TryArcDouble(Point3d[] pts, double[] blg, bool closed, DemoSettings s,
                                         out BeamGeom g, out string err)
        {
            g = null; err = null;
            int n = pts.Length;
            int m = closed ? n : n - 1;
            var arcs = new List<ArcSeg>();
            for (int i = 0; i < m; i++)
            {
                if (Math.Abs(blg[i]) <= 1e-6) continue;
                var a = pts[i]; var b = pts[(i + 1) % n];
                double chord = a.DistanceTo(b);
                if (chord < 1e-7) continue;
                arcs.Add(new ArcSeg { A = a, B = b, Bulge = blg[i], Chord = chord });
            }
            if (arcs.Count < 2) { err = "凸度弧边不足（双线弧梁需两条平行弧边）"; return false; }

            var ordered = arcs.OrderByDescending(x => x.Chord).ToList();
            var s1 = ordered[0];
            var s2 = ordered[1];

            Point3d c1, c2; double r1, r2; int sign1, sign2;
            if (!CircleFromChord(s1.A, s1.B, s1.Bulge, out c1, out r1, out sign1))
            { err = "弧边 1 凸度无效"; return false; }
            if (!CircleFromChord(s2.A, s2.B, s2.Bulge, out c2, out r2, out sign2))
            { err = "弧边 2 凸度无效"; return false; }
            if (c1.DistanceTo(c2) > 10) { err = "两条弧边不同心（不像双线弧梁轮廓）"; return false; }

            double width = Math.Abs(r1 - r2);
            if (width < 10) { err = "两条弧边半径差过小（不像双线梁轮廓）"; return false; }
            width = Math.Max(20, Math.Min(2000, Math.Round(width)));
            double rm = (r1 + r2) / 2;

            // 端点配对：s1 的 A 端与 s2 上最近端配成 S，另一端配成 E；走向取 s1(A→B) 的凸度方向
            bool aa = s1.A.DistanceTo(s2.A) <= s1.A.DistanceTo(s2.B);
            var ps = aa ? Mid(s1.A, s2.A) : Mid(s1.A, s2.B);
            var pe = aa ? Mid(s1.B, s2.B) : Mid(s1.B, s2.A);

            double aS0 = Math.Atan2(ps.Y - c1.Y, ps.X - c1.X);
            double aE0 = Math.Atan2(pe.Y - c1.Y, pe.X - c1.X);
            double sweepAng = Norm2Pi(sign1 > 0 ? aE0 - aS0 : aS0 - aE0);
            if (sweepAng < 0.02) { err = "弧扫掠过小"; return false; }

            // 顶点投影到弧长坐标（u=沿弧长度、v=径向偏移），端部签名与直梁一致
            var us = new List<double>();
            var vs = new List<double>();
            foreach (var p in pts)
            {
                var rvx = p.X - c1.X; var rvy = p.Y - c1.Y;
                double rad = Math.Sqrt(rvx * rvx + rvy * rvy);
                double ang = Math.Atan2(rvy, rvx);
                double raw = sign1 > 0 ? ang - aS0 : aS0 - ang;
                us.Add(rm * Unwrap(raw, sweepAng, rm));
                vs.Add(rad - rm);
            }
            int stEnd = DetectEnd(us, vs, us.Min(), true, width, out double su);
            int enEnd = DetectEnd(us, vs, us.Max(), false, width, out double eu);
            if (stEnd == BeamGeom.EndC && enEnd == BeamGeom.EndC)
            {
                stEnd = BeamGeom.EndR;
                enEnd = BeamGeom.EndR;
            }
            int type = BeamGeom.TypeFromEnds(stEnd, enEnd, true);
            if (type == 0) { stEnd = BeamGeom.EndR; enEnd = BeamGeom.EndR; type = 1; }
            if (eu - su < 100) { err = "梁长太短"; return false; }

            // 端部样式决定理论端点：刚接端外推 100、铰接端取尖端、端帽取极值——都在中心线圆上重算
            var S2 = PointOnCircle(c1, rm, aS0 + sign1 * (su / rm), ps.Z);
            var E2 = PointOnCircle(c1, rm, aS0 + sign1 * (eu / rm), ps.Z);
            var M2 = PointOnCircle(c1, rm, aS0 + sign1 * ((su + eu) / 2 / rm), ps.Z);
            g = new BeamGeom { Mode = 0, Type = type, Size = width, S = S2, E = E2, IsArc = true, M = M2 };
            return true;
        }

        // ---------------- 工具 ----------------
        /// <summary>端部类型按图层推断（单线梁无端部几何可用）：含"次梁"→ 3 两端铰接，否则 1 两端刚接。</summary>
        private static int TypeHint(string layer)
        {
            return (layer ?? "").IndexOf("次梁", StringComparison.Ordinal) >= 0 ? 3 : 1;
        }

        // ---------------- 端部样式识别（双线轮廓，按极值处顶点簇形状） ----------------
        //
        //  本口径双线轮廓的端部签名（u=轴向/弧长坐标，v=法向/径向偏移）：
        //    刚接 R：极值处 ≥3 顶点——中心线尖点 + 两侧翼缘端（|v|≈w/2）；理论端点在尖端外侧 100
        //    铰接 P：极值处仅 1 个中心线尖点（八字撑翼展在里侧）；理论端点 = 尖点
        //    端帽 C：极值处 2 个全宽顶点（悬挑端或无符号普通框，由另一端消歧）
        //
        /// <summary>识别一端样式；uEnd 返回该端理论端点坐标（刚接端已外推 100）。</summary>
        private static int DetectEnd(List<double> us, List<double> vs, double uext, bool isMinSide,
                                     double w, out double uEnd)
        {
            uEnd = uext;
            double tol = 1.0;
            double vc = Math.Max(1.0, w * 0.05);
            double h1 = w / 2;
            var cl = new List<double>();
            for (int i = 0; i < us.Count; i++)
                if (Math.Abs(us[i] - uext) <= tol) cl.Add(vs[i]);

            // v 值聚类（变宽度顶点同位置会重复出现，须去重）
            var cs = ClusterCenters(cl, 2.0);
            if (cs.Count == 1)
                return Math.Abs(cs[0]) <= vc ? BeamGeom.EndP : BeamGeom.EndR;
            if (cs.Count == 2)
            {
                // 两个 v 簇都 ≈ ±h1 → 端帽（悬挑端或普通框）
                bool sym = cs.All(c => Math.Abs(Math.Abs(c) - h1) <= 0.35 * h1);
                return sym ? BeamGeom.EndC : BeamGeom.EndR;
            }

            // ≥3 个 v 簇：中间簇在中心线上、其余 ≈ ±h1 → 刚接
            int mid = 0;
            for (int i = 1; i < cs.Count; i++)
                if (Math.Abs(cs[i]) < Math.Abs(cs[mid])) mid = i;
            bool sidesOk = true;
            for (int i = 0; i < cs.Count; i++)
                if (i != mid && Math.Abs(Math.Abs(cs[i]) - h1) > 0.35 * h1) sidesOk = false;
            if (Math.Abs(cs[mid]) <= vc && sidesOk)
            {
                uEnd = isMinSide ? uext - RigidInset : uext + RigidInset;
                return BeamGeom.EndR;
            }
            return BeamGeom.EndR;   // 形状不像标准刚接但极值处多簇：按刚接、不外推
        }

        /// <summary>一维聚类返回各簇中心（升序输入即可，内部再排序）。</summary>
        private static List<double> ClusterCenters(List<double> vals, double tol)
        {
            var r = new List<double>();
            if (vals == null || vals.Count == 0) return r;
            var s = vals.OrderBy(x => x).ToList();
            var g = new List<double> { s[0] };
            for (int i = 1; i < s.Count; i++)
            {
                if (s[i] - g[g.Count - 1] <= tol) g.Add(s[i]);
                else { r.Add(g.Average()); g = new List<double> { s[i] }; }
            }
            r.Add(g.Average());
            return r;
        }

        /// <summary>角度解卷绕：把 raw 映到 [−pad, sweep+pad] 的等价角（弧长坐标用）。</summary>
        private static double Unwrap(double raw, double sweepAng, double rm)
        {
            double pad = 600.0 / rm;    // 端部符号最大弦内缩余量
            double lo = -pad, hi = sweepAng + pad;
            double best = raw;
            double bestD = DistToSeg(raw, lo, hi);
            foreach (double c in new[] { raw - 2 * Math.PI, raw + 2 * Math.PI })
            {
                double d = DistToSeg(c, lo, hi);
                if (d < bestD - 1e-12) { bestD = d; best = c; }
            }
            return best;
        }

        private static double DistToSeg(double x, double a, double b)
        {
            if (x < a) return a - x;
            if (x > b) return x - b;
            return 0;
        }

        /// <summary>偏移聚类取最外两组的中心；只有一组返回 false。</summary>
        private static bool GroupExtremes(List<double> vals, double tol, out double lo, out double hi)
        {
            lo = hi = 0;
            if (vals == null || vals.Count == 0) return false;
            var s = vals.OrderBy(x => x).ToList();
            var groups = new List<List<double>> { new List<double> { s[0] } };
            for (int i = 1; i < s.Count; i++)
            {
                var g = groups[groups.Count - 1];
                if (s[i] - g[g.Count - 1] <= tol) g.Add(s[i]);
                else groups.Add(new List<double> { s[i] });
            }
            if (groups.Count < 2) return false;
            lo = groups[0].Average();
            hi = groups[groups.Count - 1].Average();
            return true;
        }

        /// <summary>弦 + 凸度 → 圆（圆心/半径/走向）。近整圆或零弦长返回 false。</summary>
        private static bool CircleFromChord(Point3d a, Point3d b, double bulge,
                                            out Point3d center, out double radius, out int sign)
        {
            center = a; radius = 0; sign = 0;
            var abv = b - a;
            abv = new Vector3d(abv.X, abv.Y, 0);
            double chord = abv.Length;
            if (chord < 1e-7) return false;
            double th = 4 * Math.Atan(Math.Abs(bulge));       // 圆心角 (0, 2π)
            double sn = Math.Sin(th / 2);
            if (sn < 1e-6) return false;                      // 近整圆，弦无法定圆
            double r = chord / (2 * sn);
            double d = r * Math.Cos(th / 2);                  // 弦中点 → 圆心（带符号，θ>π 自动翻转）
            var nrm = BeamGeom.PerpCCW(abv / chord);
            var mid = Mid(a, b);
            var c = bulge > 0 ? mid + nrm * d : mid - nrm * d;
            center = new Point3d(c.X, c.Y, a.Z);
            radius = r;
            sign = bulge > 0 ? 1 : -1;
            return true;
        }

        private static double Norm2Pi(double a)
        {
            const double twoPi = Math.PI * 2;
            a %= twoPi;
            if (a < 0) a += twoPi;
            return a;
        }

        private static Point3d PointOnCircle(Point3d c, double r, double ang, double z)
        {
            return new Point3d(c.X + r * Math.Cos(ang), c.Y + r * Math.Sin(ang), z);
        }

        private static Point3d Mid(Point3d a, Point3d b)
        {
            return new Point3d((a.X + b.X) / 2, (a.Y + b.Y) / 2, a.Z);
        }
    }
}
