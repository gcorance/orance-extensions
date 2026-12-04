// ============================================================================
//  BeamGripOverrule —— 钢梁"活对象"夹点 Overrule（真实口径版 v1.1）
//
//  梁体是一条普通多段线（变宽度段=刚接三角/铰接符号），参数在 XData(BDDEMO)：
//    mode(单/双线) + type(4种端部) + size(梁宽/比例) + 起终点 + 附属图元句柄。
//  GripOverrule 注入 4 个自定义夹点：
//    两端夹点   —— 拖拽改梁位置与长度（端部符号按真实口径实时重算）
//    宽度/比例  —— 梁外侧夹点，向外拖改梁宽（刚接/铰接符号尺寸按 RigidSym/PinSym 联动），
//                单线拖改比例 S（a=2S b=2S h1=0.8S h2=3S 全部联动）
//    类型夹点   —— 梁另一侧夹点，向上拖=下一种端部、向下拖=上一种（刚接/铰接/悬挑循环）
//  TransformOverrule：MOVE/旋转梁体时同步 XData 起终点（夹点跟随）。
//  移除 Overrule（BDDCLEAN / 卸载扩展 / 没装插件）→ 普通可编辑多段线，无 Proxy。
//
//  已知边界（demo 口径）：
//  * 拖拽时 AutoCAD 传入克隆实体，附属图元（辅助线/编号）在松开夹点后的
//    最终回调里重生成；若未刷新可跑 BDDREGEN。
//  * 删除梁体不会连带删辅助线（需手工删或重画）。
// ============================================================================

using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using Exception = System.Exception;

namespace BeamDemoExt
{
    /// <summary>跟踪日志：%TEMP%\BeamDemoExt_trace.log，每步即写即刷。</summary>
    internal static class Trace
    {
        private static readonly string Path =
            System.IO.Path.Combine(System.IO.Path.GetTempPath(), "BeamDemoExt_trace.log");

        public static void Log(string msg, Exception ex = null)
        {
            try
            {
                System.IO.File.AppendAllText(Path,
                    $"{DateTime.Now:HH:mm:ss.fff}  {msg}" +
                    (ex != null ? $"\n    {ex}" : "") + "\n",
                    System.Text.Encoding.UTF8);
            }
            catch { /* 日志失败不影响主流程 */ }
        }
    }

    /// <summary>自定义夹点：携带角色与产生时的梁参数快照。</summary>
    internal class BeamGrip : GripData
    {
        public const int RoleStart = 0;
        public const int RoleEnd = 1;
        public const int RoleWidth = 2;
        public const int RoleType = 3;        // 单线：中部类别夹点（循环 1..4）
        public const int RoleTypeStart = 4;   // 双线/单线：起端夹点（刚接↔铰接）
        public const int RoleTypeEnd = 5;     // 双线/单线：末端夹点（刚接→铰接→悬挑 循环）
        public const int RoleArcMid = 6;      // 弧梁：弧中点夹点（拖拽改变弯曲）

        public readonly int Role;
        public readonly Point3d BasePoint;
        public readonly BeamGeom Snap;   // 夹点产生时的梁参数快照

        public BeamGrip(Point3d pt, int role, BeamGeom snap)
        {
            GripPoint = pt;
            Role = role;
            BasePoint = pt;
            Snap = snap;
        }
    }

    public class BeamGripOverrule : GripOverrule
    {
        public override bool IsApplicable(RXObject overruledSubject)
        {
            try
            {
                var ent = overruledSubject as Entity;
                if (ent == null) return false;
                return ent.GetXDataForApplication(BeamGeom.AppName) != null;
            }
            catch { return false; }
        }

        public override void GetGripPoints(Entity entity, GripDataCollection grips,
            double curViewUnitSize, int gripSize, Vector3d curViewVec,
            GetGripPointsFlags bitFlags)
        {
            try
            {
                var pl = entity as Polyline;
                if (pl == null || pl.NumberOfVertices < 2)
                {
                    base.GetGripPoints(entity, grips, curViewUnitSize, gripSize,
                        curViewVec, bitFlags);
                    return;
                }

                var g = BeamGeom.FromEntity(pl);
                if (g == null)
                {
                    base.GetGripPoints(entity, grips, curViewUnitSize, gripSize,
                        curViewVec, bitFlags);
                    return;
                }
                var dir = g.E - g.S;
                double len = dir.Length;
                if (len < 1e-9)
                {
                    base.GetGripPoints(entity, grips, curViewUnitSize, gripSize,
                        curViewVec, bitFlags);
                    return;
                }

                dir = dir / len;
                var n = BeamGeom.PerpCCW(dir);
                var mid = g.S + dir * (len / 2);

                // 宽度档位夹点外偏距离；类型夹点放在另一侧
                double goff = (g.IsDouble ? g.DoubleW / 2.0 : 0.4 * g.ScaleS) + 300;

                grips.Add(new BeamGrip(g.S, BeamGrip.RoleStart, g));
                grips.Add(new BeamGrip(g.E, BeamGrip.RoleEnd, g));

                if (g.IsArc)
                {
                    var arc = g.TryArc();
                    if (arc == null)
                    {
                        base.GetGripPoints(entity, grips, curViewUnitSize, gripSize,
                            curViewVec, bitFlags);
                        return;
                    }
                    var amid = arc.PointAt(arc.Length / 2, g.S.Z);
                    var outward = -arc.InwardAt(amid);          // 背离圆心 = 外侧
                    var inwS = arc.InwardAt(g.S);
                    var inwE = arc.InwardAt(g.E);

                    // 宽度档位夹点：弧中点外侧
                    grips.Add(new BeamGrip(amid + outward * goff, BeamGrip.RoleWidth, g));
                    // 弧中点夹点：拖拽改变弯曲
                    grips.Add(new BeamGrip(amid, BeamGrip.RoleArcMid, g));
                    // 类型夹点：两端内法线侧、沿切线方向内缩 250
                    grips.Add(new BeamGrip(arc.PointAtChord(0, +1, 250, g.S.Z) + inwS * goff,
                        BeamGrip.RoleTypeStart, g));
                    grips.Add(new BeamGrip(arc.PointAtChord(arc.Length, -1, 250, g.S.Z) + inwE * goff,
                        BeamGrip.RoleTypeEnd, g));
                    return;
                }

                // 直梁：宽度档位夹点（梁上侧）、类型夹点（两端下侧）
                grips.Add(new BeamGrip(mid + n * goff, BeamGrip.RoleWidth, g));
                grips.Add(new BeamGrip(g.S + dir * 250 - n * goff,
                    BeamGrip.RoleTypeStart, g));
                grips.Add(new BeamGrip(g.E - dir * 250 - n * goff,
                    BeamGrip.RoleTypeEnd, g));
            }
            catch (Exception ex)
            {
                Trace.Log("GetGripPoints 异常，退回基类", ex);
                try
                {
                    base.GetGripPoints(entity, grips, curViewUnitSize, gripSize,
                        curViewVec, bitFlags);
                }
                catch (Exception ex2) { Trace.Log("基类 GetGripPoints 也异常", ex2); }
            }
        }

        public override void MoveGripPointsAt(Entity entity, GripDataCollection grips,
            Vector3d offset, MoveGripPointsFlags bitFlags)
        {
            try
            {
                var pl = entity as Polyline;
                if (pl == null || pl.NumberOfVertices < 2)
                {
                    base.MoveGripPointsAt(entity, grips, offset, bitFlags);
                    return;
                }

                var mine = new List<BeamGrip>();
                foreach (GripData gd in grips)
                {
                    var bg = gd as BeamGrip;
                    if (bg != null) mine.Add(bg);
                }
                if (mine.Count == 0)
                {
                    base.MoveGripPointsAt(entity, grips, offset, bitFlags);
                    return;
                }

                // 以夹点快照为基准（拖拽中间态不依赖实体当前状态）
                var snap = mine[0].Snap;
                var g = new BeamGeom
                {
                    Mode = snap.Mode,
                    Type = snap.Type,
                    Size = snap.Size,
                    S = snap.S,
                    E = snap.E,
                    IsArc = snap.IsArc,
                    M = snap.M,
                };

                // 附属图元句柄取实体当前 XData（快照可能过期）——否则旧辅助线/编号删不掉，
                // 每次拖拽都会残留一套在原处
                var cur = BeamGeom.FromEntity(pl);
                if (cur != null)
                {
                    g.AuxLineId = cur.AuxLineId;
                    g.NumTextId = cur.NumTextId;
                }

                foreach (var bg in mine)
                {
                    // 拖拽目标点：GripPoint 已更新则用之，否则快照 + 偏移
                    var np = Nearly(bg.GripPoint, bg.BasePoint)
                        ? new Point3d(bg.BasePoint.X + offset.X,
                                      bg.BasePoint.Y + offset.Y,
                                      bg.BasePoint.Z + offset.Z)
                        : bg.GripPoint;

                    switch (bg.Role)
                    {
                        case BeamGrip.RoleStart: g.S = np; break;
                        case BeamGrip.RoleEnd: g.E = np; break;
                        case BeamGrip.RoleArcMid:
                            // 弧中点拖到 S/E 连线上会退化 → 忽略本次，保持原弧
                            if (Math.Abs((np - g.S).CrossProduct(g.E - g.S).Z) > 1e-6)
                            { g.M = np; g.IsArc = true; }
                            break;
                        case BeamGrip.RoleWidth:
                        {
                            // 档位选择：拖拽位移映射到档位数（可一次跨多档），松手生效
                            //   双线：梁宽变化 = 2×位移 → 每档 50 对应位移 25
                            //   单线：S 变化 = 位移/0.4 → 每档 50 对应位移 20
                            double[] presets = g.IsDouble
                                ? new[] { 100d, 150, 200, 250, 300, 350, 400, 450, 500, 600 }
                                : new[] { 50d, 100, 150, 200, 250, 300 };

                            // 拖拽方向：直梁用弦法线；弧梁用弧中点处的径向（背离圆心）
                            Vector3d n;
                            var arcW = g.IsArc ? g.TryArc() : null;
                            if (arcW != null)
                            {
                                var amid = arcW.PointAt(arcW.Length / 2, g.S.Z);
                                n = -arcW.InwardAt(amid);
                            }
                            else
                            {
                                var dir = g.E - g.S;
                                double len = dir.Length;
                                if (len < 1e-9) break;
                                n = BeamGeom.PerpCCW(dir / len);
                            }
                            double delta = (np - bg.BasePoint).DotProduct(n);
                            double sizeDelta = g.IsDouble ? delta * 2.0 : delta / 0.4;
                            int steps = (int)Math.Round(sizeDelta / 50.0);

                            int idx = 0;
                            for (int i = 0; i < presets.Length; i++)
                                if (presets[i] <= snap.Size + 1e-6) idx = i;
                            int ni = Math.Max(0, Math.Min(presets.Length - 1, idx + steps));

                            if (steps == 0)
                                WriteCmd($"\r{(g.IsDouble ? "梁宽" : "比例S")}: {presets[idx]:0.#}（向外拖 = 加大档位，向内 = 减小）     ");
                            else if (ni == idx)
                                WriteCmd($"\r已到{(steps > 0 ? "最大" : "最小")}档：{presets[idx]:0.#}     ");
                            else
                                WriteCmd($"\r{(g.IsDouble ? "梁宽" : "比例S")}: {presets[idx]:0.#} → 松开切换为 {presets[ni]:0.#}     ");
                            g.Size = presets[ni];
                            break;
                        }
                        case BeamGrip.RoleTypeStart:
                        case BeamGrip.RoleTypeEnd:
                        {
                            var dir = g.E - g.S;
                            double len = dir.Length;
                            if (len < 1e-9) break;
                            var n = BeamGeom.PerpCCW(dir / len);
                            double delta = (np - bg.BasePoint).DotProduct(n);
                            int step = Math.Abs(delta) < 1 ? 0 : (delta > 0 ? 1 : -1);
                            if (step == 0)
                            {
                                WriteCmd(bg.Role == BeamGrip.RoleTypeStart
                                    ? "\r起端：拖一下在 刚接/铰接/悬挑 间循环     "
                                    : "\r末端：向上拖 = 下一种端部，向下拖 = 上一种     ");
                                break;
                            }
                            // 起端/末端各自独立循环（未实现组合自动跳过）
                            int nt = bg.Role == BeamGrip.RoleTypeStart
                                ? BeamGeom.ToggleStartStyle(g.Type, g.IsDouble)
                                : BeamGeom.CycleEndStyle(g.Type, step, g.IsDouble);
                            if (nt == g.Type)
                            {
                                WriteCmd($"\r该端已无可切换类别     ");
                                break;
                            }
                            if (pl.ObjectId == ObjectId.Null)
                            {
                                // 拖拽预览中：提示松手后会切到什么
                                var pv = new BeamGeom { Mode = g.Mode, Type = nt, Size = g.Size, S = g.S, E = g.E, IsArc = g.IsArc, M = g.M };
                                WriteCmd($"\r松开 → {pv.TypeName}     ");
                            }
                            else
                            {
                                g.Type = nt;
                                WriteCmd($"\r端部 → {g.TypeName}     ");
                            }
                            break;
                        }
                    }
                }

                if ((g.E - g.S).Length < 50) return;   // 防退化

                BeamGeom.Regenerate(pl, g);
            }
            catch (Exception ex)
            {
                Trace.Log("MoveGripPointsAt 异常", ex);
            }
        }

        private static bool Nearly(Point3d a, Point3d b)
        {
            var d = a - b;
            return d.Length < 1e-9;
        }

        /// <summary>拖拽过程中向命令行写实时提示（\r 覆写同一行）。</summary>
        private static void WriteCmd(string msg)
        {
            try { Application.DocumentManager.MdiActiveDocument?.Editor.WriteMessage(msg); }
            catch { }
        }
    }

    /// <summary>MOVE/旋转/缩放梁体时同步 XData 起终点，并按新参数重建辅助线与编号（中心线跟随）。</summary>
    public class BeamTransformOverrule : TransformOverrule
    {
        public override bool IsApplicable(RXObject overruledSubject)
        {
            try
            {
                var ent = overruledSubject as Entity;
                if (ent == null) return false;
                return ent.GetXDataForApplication(BeamGeom.AppName) != null;
            }
            catch { return false; }
        }

        public override void TransformBy(Entity entity, Matrix3d mat)
        {
            base.TransformBy(entity, mat);
            try
            {
                var pl = entity as Polyline;
                if (pl == null || pl.ObjectId == ObjectId.Null) return;   // 拖拽克隆跳过
                var g = BeamGeom.FromEntity(pl);
                if (g == null) return;
                g.S = g.S.TransformBy(mat);
                g.E = g.E.TransformBy(mat);
                if (g.IsArc) g.M = g.M.TransformBy(mat);
                // 按新参数重建辅助线（弧梁带凸度）与编号文字：
                // 无论辅助线是否被一起选中，都以 XData 参数为准重建——
                // 既解决"梁动了中心线没动"，也避免窗口选择时辅助线被移动两次。
                BeamGeom.Regenerate(pl, g);
            }
            catch (Exception ex) { Trace.Log("TransformBy 同步失败（忽略）", ex); }
        }
    }
}
