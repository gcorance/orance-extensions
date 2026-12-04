// ============================================================================
//  BeamGeom —— 钢梁真实口径几何（逐字移植 SteelBeamExt / orancetools 口径）
//
//  支持直梁 4 种端部 × 单/双线，共 8 种：
//    双线：FF1 两端刚接 / FF2 一端刚接 / FF3 两端铰接 / FF4 刚接悬挑
//          （GC@FF#F1~F4：刚接三角=宽段渐变 s=RigidSym(w)、a=100、b=0.866s；
//            铰接符号 s=PinSym(w)、a=0.866s；翼缘常数宽 3；虚线层）
//    单线：FF1/FF2/FF3/FG2（弧梁单线ff1 口径：a=2S b=2S h1=0.8S h2=3S）
//  弧梁暂不支持（README 已注明）。
//
//  梁体 = 一条多段线；辅助线(S-通用-临时1)与编号文字(S-钢梁-文字)为附属图元，
//  ObjectId 以 XData(1005) 记在梁体上，重生成时先删后画。
// ============================================================================

using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace BeamDemoExt
{
    internal sealed class PolyVertex
    {
        public Point3d P;
        public double Bulge;
        public double StartW = -1;   // -1 = 用常数宽度
        public double EndW = -1;

        public PolyVertex(Point3d p) { P = p; }
        public PolyVertex(Point3d p, double sw, double ew) { P = p; StartW = sw; EndW = ew; }
        public PolyVertex(Point3d p, double sw, double ew, double bulge) { P = p; StartW = sw; EndW = ew; Bulge = bulge; }
    }

    /// <summary>三点定圆的圆弧（逐字移植 SteelBeamExt.ArcRef）：a → m → b 为走向。</summary>
    internal sealed class ArcRef
    {
        public Point3d Center;
        public double Radius;
        public double StartAngle;
        public int Sign;      // +1 = 逆时针（角度增大），-1 = 顺时针
        public double Sweep;  // 扫角绝对值（弧度）

        public double Length { get { return Radius * Sweep; } }

        public double AngleAt(double dist) { return StartAngle + Sign * (dist / Radius); }

        public Point3d PointAt(double dist, double z)
        {
            double ang = AngleAt(dist);
            return new Point3d(Center.X + Radius * Math.Cos(ang),
                               Center.Y + Radius * Math.Sin(ang), z);
        }

        /// <summary>弧上某点（弧距 d0）沿走向 ±dir 弦距 c 处的点（对齐 curve:3pt+chord2pt）。</summary>
        public Point3d PointAtChord(double d0, int dir, double chord, double z)
        {
            double c = Math.Min(chord, 2 * Radius * 0.999);
            double half = 2 * Math.Asin(Math.Max(0, c / (2 * Radius)));
            return PointAt(d0 + dir * Radius * half, z);
        }

        /// <summary>弧上一点的向心（内法线）单位向量。</summary>
        public Vector3d InwardAt(Point3d p)
        {
            Vector3d v = Center - p;
            return v.Length > 1e-12 ? v.GetNormal() : Vector3d.XAxis;
        }

        private static double Norm(double x, int sign)
        {
            double d = sign > 0 ? x : -x;
            d %= 2 * Math.PI;
            if (d < 0) d += 2 * Math.PI;
            return d;
        }

        /// <summary>三点定圆；a → m → b 为走向。三点共线返回 false。</summary>
        public static bool TryCreate(Point3d a, Point3d m, Point3d b, out ArcRef arc)
        {
            arc = null;
            double ax = a.X, ay = a.Y, mx = m.X, my = m.Y, bx = b.X, by = b.Y;
            double d = 2 * (ax * (my - by) + mx * (by - ay) + bx * (ay - my));
            if (Math.Abs(d) < 1e-9) return false;

            double ux = ((ax * ax + ay * ay) * (my - by)
                       + (mx * mx + my * my) * (by - ay)
                       + (bx * bx + by * by) * (ay - my)) / d;
            double uy = ((ax * ax + ay * ay) * (bx - mx)
                       + (mx * mx + my * my) * (ax - bx)
                       + (bx * bx + by * by) * (mx - ax)) / d;

            var c = new Point3d(ux, uy, a.Z);
            double r = a.DistanceTo(c);
            if (r < 1e-6) return false;

            double a0 = Math.Atan2(ay - c.Y, ax - c.X);
            double am = Math.Atan2(my - c.Y, mx - c.X);
            double ab = Math.Atan2(by - c.Y, bx - c.X);

            double cross = (ax - c.X) * (my - c.Y) - (ay - c.Y) * (mx - c.X);
            int sign = cross >= 0 ? 1 : -1;
            double sweep = Norm(ab - a0, sign);
            if (sweep <= 1e-9) return false;

            if (Norm(am - a0, sign) > sweep)
            {
                sign = -sign;
                sweep = Norm(ab - a0, sign);
            }

            arc = new ArcRef { Center = c, Radius = r, StartAngle = a0, Sign = sign, Sweep = sweep };
            return true;
        }
    }

    /// <summary>梁参数：单双线 / 端部类型 / 梁宽或比例 / 起终点。</summary>
    internal class BeamGeom
    {
        public const string AppName = "BDDEMO";

        public int Mode;        // 0=双线 1=单线
        public int Type;        // 双线 1..6 / 单线 1..5（弧梁双线无 5）
        public double Size;     // 双线=梁宽  单线=比例 S
        public Point3d S, E;
        public bool IsArc;      // true = 弧梁（S→M→E 三点定圆）
        public Point3d M;       // 弧中点（IsArc 时有效）

        public ObjectId AuxLineId = ObjectId.Null;   // 辅助线（XData 1005）
        public ObjectId NumTextId = ObjectId.Null;   // 编号文字（XData 1005）

        public bool IsDouble { get { return Mode == 0; } }
        public string ModeName { get { return IsDouble ? "双线" : "单线"; } }
        public string TypeName
        {
            get
            {
                if (IsDouble)
                {
                    string p = IsArc ? "弧·" : "";
                    return Type >= 1 && Type <= 8
                        ? new[] { "", p + "两端刚接", p + "一端刚接一端铰接", p + "两端铰接",
                                  p + "刚接悬挑", p + "铰接悬挑", p + "铰接刚接",
                                  p + "悬挑刚接", p + "悬挑铰接" }[Type]
                        : "?";
                }
                return Type >= 1 && Type <= 8
                    ? (IsArc
                        ? new[] { "", "主梁弧(两端刚)", "主梁弧(起刚末铰)", "次梁弧(两端铰)",
                                  "主梁弧C(悬挑)", "主梁弧B反(起铰末刚)", "主梁弧C反(起悬末刚)",
                                  "主梁弧D(起铰末悬)", "主梁弧D反(起悬末铰)" }[Type]
                        : new[] { "", "主梁直(两端刚)", "主梁直B(起刚末铰)", "次梁直(两端铰)",
                                  "主梁直C(悬挑)", "主梁直B反(起铰末刚)", "主梁直C反(起悬末刚)",
                                  "主梁直D(起铰末悬)", "主梁直D反(起悬末铰)" }[Type])
                    : "?";
            }
        }

        public double DoubleW { get { return Math.Max(20, Size); } }
        public double ScaleS { get { return Math.Max(10, Size); } }

        /// <summary>三点定圆（IsArc 时）；失败返回 null。</summary>
        public ArcRef TryArc() { ArcRef a; return ArcRef.TryCreate(S, M, E, out a) ? a : null; }

        /// <summary>过 a→m→c 三点的圆弧段凸度（PLINE A 等价）；共线返回 0。</summary>
        public static double Bulge3pt(Point3d a, Point3d m, Point3d c)
        {
            ArcRef arc;
            if (!ArcRef.TryCreate(a, m, c, out arc)) return 0;
            double sweep = arc.AngleAt(arc.Length) - arc.AngleAt(0);
            return Math.Tan(sweep / 4.0);
        }

        // ---------------- 口径常量（逐字对齐 SteelBeamExt） ----------------
        public static Vector3d PerpCCW(Vector3d dir) { return new Vector3d(-dir.Y, dir.X, 0); }
        /// <summary>刚接符号端头大小：≤200→250，≤300→350，否则 宽+100。</summary>
        public static double RigidSym(double w) { return w <= 200 ? 250 : w <= 300 ? 350 : w + 100; }
        /// <summary>铰接符号大小：≤130→180，≤180→230，≤250→330，否则 宽+80。</summary>
        public static double PinSym(double w) { return w <= 130 ? 180 : w <= 180 ? 230 : w <= 250 ? 330 : w + 80; }

        // ====================================================================
        //  延伸梁线（BDDX，批处理：延长 + 缩边）
        //  检测梁两端是否落在边界图层曲线上：没到 → 延长；越过 → 缩回到最近交点。
        //  目标：中心线端点正好落在边界曲线上（双线梁的边、钢柱边等均可作边界）
        // ====================================================================

        private const double ExtendDistEps = 0.5;      // 距离容差（图面单位）
        private const double ExtendAngEps = 0.002;     // 角度容差（弧度）
        /// <summary>判定"端点已在边界上"的贴合计差（图面单位）。</summary>
        public const double EndTouchTol = 1.0;

        /// <summary>某端是否已贴合到任一边界曲线（距离 ≤ EndTouchTol）。</summary>
        public static bool EndTouches(BeamGeom g, bool atEnd, IList<Curve> boundaries)
        {
            var p = atEnd ? g.E : g.S;
            foreach (var b in boundaries)
            {
                if (b == null) continue;
                try
                {
                    var cp = b.GetClosestPointTo(p, false);
                    if (cp != null && p.DistanceTo(cp) <= EndTouchTol) return true;
                }
                catch { }
            }
            return false;
        }

        /// <summary>
        /// 把指定端拟合到边界曲线：端点未到边界 → 沿轴线<b>延长</b>；
        /// 端点越过边界（边界与梁体相交）→ <b>缩回</b>到最近的边界交点。
        /// 成功后修改 g.S / g.E / g.M（弧梁弧中点按新扫掠中点重算），调用方 Regenerate。
        /// 变化量超过 maxLen 视为失败（调用方不改该梁）。trimmed=true 表示本次是缩短。
        /// </summary>
        public static bool ExtendEnd(BeamGeom g, bool atEnd, IList<Curve> boundaries,
                                     double maxLen, out double extLen, out bool trimmed, out string err)
        {
            extLen = 0; trimmed = false; err = null;
            return g.IsArc
                ? ExtendArc(g, boundaries, atEnd, maxLen, out extLen, out trimmed, out err)
                : ExtendLine(g, boundaries, atEnd, maxLen, out extLen, out trimmed, out err);
        }

        private static double Norm2Pi(double a)
        {
            const double twoPi = Math.PI * 2;
            a %= twoPi;
            if (a < 0) a += twoPi;
            return a;
        }

        /// <summary>直梁：沿轴线与边界求交。端外最近交点=延长；梁段内靠近该端的交点=缩回。</summary>
        private static bool ExtendLine(BeamGeom g, IList<Curve> boundaries, bool atEnd,
                                       double maxLen, out double extLen, out bool trimmed, out string err)
        {
            extLen = 0; trimmed = false; err = null;
            var dir = g.E - g.S;
            double L = dir.Length;
            if (L < 1e-9) { err = "梁长为 0，无法延长。"; return false; }
            dir /= L;
            var probeDir = atEnd ? dir : dir.Negate();

            double big = Math.Max(1e6, 1000 * L);
            using (var probe = new Line(atEnd ? g.S : g.E, (atEnd ? g.E : g.S) + probeDir * big))
            {
                double bestExt = double.MaxValue;    // 端外最近交点（延长）
                double bestTrim = double.MaxValue;   // 梁段内靠近该端的交点（缩回）
                Point3d extP = Point3d.Origin, trimP = Point3d.Origin;
                bool foundExt = false, foundTrim = false;
                foreach (var b in boundaries)
                {
                    if (b == null) continue;
                    var pts = new Point3dCollection();
                    try { probe.IntersectWith(b, Intersect.OnBothOperands, pts, IntPtr.Zero, IntPtr.Zero); } catch { continue; }
                    foreach (Point3d p in pts)
                    {
                        double t = (p - g.S).DotProduct(dir);          // 沿轴线参数
                        if (atEnd)
                        {
                            if (t > L + ExtendDistEps)
                            { if (t - L < bestExt) { bestExt = t - L; extP = p; foundExt = true; } }
                            else if (t > ExtendDistEps && t < L - ExtendDistEps)
                            { if (L - t < bestTrim) { bestTrim = L - t; trimP = p; foundTrim = true; } }
                            // t ∈ [L−eps, L+eps]：贴着端头 → 已到达；t ≤ eps：另一端/端头，忽略
                        }
                        else
                        {
                            if (t < -ExtendDistEps)
                            { if (-t < bestExt) { bestExt = -t; extP = p; foundExt = true; } }
                            else if (t > ExtendDistEps && t < L - ExtendDistEps)
                            { if (t < bestTrim) { bestTrim = t; trimP = p; foundTrim = true; } }
                        }
                    }
                }
                // 最小变化量拟合：延长量与缩回量都算出来，取更小且 ≤ maxLen 的方案
                bool doTrim = foundTrim && (!foundExt || bestTrim <= bestExt);
                double change = doTrim ? bestTrim : bestExt;
                if (!foundTrim && !foundExt)
                { err = "该端沿轴线方向未找到边界交点"; return false; }
                if (change > maxLen)
                {
                    err = string.Format("需{0} {1:0.#}，超过最大长度限制 {2:0.#}",
                        doTrim ? "缩短" : "延长", change, maxLen);
                    return false;
                }

                if (atEnd) g.E = doTrim ? trimP : extP;
                else g.S = doTrim ? trimP : extP;
                extLen = change; trimmed = doTrim;
                return true;
            }
        }

        /// <summary>弧梁：整圆探测。既有弧段内的交点（靠近该端）=缩回；弧外最近交点=延长。</summary>
        private static bool ExtendArc(BeamGeom g, IList<Curve> boundaries, bool atEnd,
                                      double maxLen, out double extLen, out bool trimmed, out string err)
        {
            extLen = 0; trimmed = false; err = null;
            ArcRef arc;
            if (!ArcRef.TryCreate(g.S, g.M, g.E, out arc)) { err = "弧参数无效（三点共线？）。"; return false; }

            double aS = Math.Atan2(g.S.Y - arc.Center.Y, g.S.X - arc.Center.X);
            double aM = Math.Atan2(g.M.Y - arc.Center.Y, g.M.X - arc.Center.X);
            double aE = Math.Atan2(g.E.Y - arc.Center.Y, g.E.X - arc.Center.X);

            // 走向：+1 逆时针（弧中点在 S→E 的 CCW 扫掠内），-1 顺时针；
            // 变换 ang' = Norm2Pi(d*ang) 后统一按 CCW 处理（d²=1，逆变换 a = d*ang'）
            double ccwS = Norm2Pi(aM - aS), ccwTotal = Norm2Pi(aE - aS);
            int d = ccwS < ccwTotal ? 1 : -1;
            double tS = Norm2Pi(d * aS), tE = Norm2Pi(d * aE);
            double total = Norm2Pi(tE - tS);               // S→E 的扫掠（弧度）

            double chord = (g.E - g.S).Length;
            using (var probe = new Circle(arc.Center, Vector3d.ZAxis, arc.Radius))
            {
                double bestExt = double.MaxValue;    // 弧外最近交点（延长）
                double bestTrim = double.MaxValue;   // 段内靠近该端的交点（缩回）
                Point3d extP = Point3d.Origin, trimP = Point3d.Origin;
                bool foundExt = false, foundTrim = false;
                foreach (var b in boundaries)
                {
                    if (b == null) continue;
                    var pts = new Point3dCollection();
                    try { probe.IntersectWith(b, Intersect.OnBothOperands, pts, IntPtr.Zero, IntPtr.Zero); } catch { continue; }
                    foreach (Point3d p in pts)
                    {
                        double aP = Math.Atan2(p.Y - arc.Center.Y, p.X - arc.Center.X);
                        double tP = Norm2Pi(d * aP);
                        double s = Norm2Pi(tP - tS);       // 交点相对 S 的 CCW 扫掠
                        if (s <= ExtendAngEps || s >= 2 * Math.PI - ExtendAngEps)
                            continue;                      // 贴着 S 端头，忽略
                        if (s <= total + ExtendAngEps)
                        {
                            // 交点在既有弧段上：
                            if (s >= total - ExtendAngEps) continue;   // 贴着 E 端头 → 已到达
                            // 段内 = 梁越过边界 → 缩回候选（取靠近该端的：距端扫掠最小）
                            double back = atEnd ? (total - s) : s;
                            if (back < bestTrim) { bestTrim = back; trimP = p; foundTrim = true; }
                        }
                        else
                        {
                            double extAng = atEnd ? (s - total) : (2 * Math.PI - s);
                            if (extAng <= ExtendAngEps) continue;
                            double ext = extAng * arc.Radius;
                            if (ext < bestExt) { bestExt = ext; extP = p; foundExt = true; }
                        }
                    }
                }
                // 最小变化量拟合：延长量与缩回量都算出来，取更小且 ≤ maxLen 的方案
                bool doTrim = foundTrim && (!foundExt || bestTrim <= bestExt);
                double change = doTrim ? bestTrim * arc.Radius : bestExt;
                if (!foundTrim && !foundExt)
                { err = "该端沿弧线方向未找到边界交点"; return false; }
                if (change > maxLen)
                {
                    err = string.Format("需{0} {1:0.#}，超过最大长度限制 {2:0.#}",
                        doTrim ? "缩短" : "延长", change, maxLen);
                    return false;
                }

                Point3d fitP = doTrim ? trimP : extP;
                double aP2 = Math.Atan2(fitP.Y - arc.Center.Y, fitP.X - arc.Center.X);
                double tP2 = Norm2Pi(d * aP2);
                double sNew = Norm2Pi(tP2 - tS);                     // S→新端点 的 CCW 扫掠
                double sweep = atEnd ? sNew : Norm2Pi(tE - tP2);     // 新弧总扫掠
                double aMnew = d * ((atEnd ? tS : tP2) + sweep / 2.0);   // 新弧中点角度（逆变换回真实角度）
                var mNew = new Point3d(arc.Center.X + arc.Radius * Math.Cos(aMnew),
                                       arc.Center.Y + arc.Radius * Math.Sin(aMnew),
                                       g.S.Z);

                if (atEnd) g.E = fitP; else g.S = fitP;
                g.M = mNew;
                extLen = change; trimmed = doTrim;
                return true;
            }
        }

        // ---------------- 图层（同 SteelBeamExt） ----------------
        public const string LayerMainDash = "S-通用-钢主梁-虚线";
        public const string LayerSubDash = "S-通用-钢次梁-虚线";
        public const string LayerMain = "S-通用-钢主梁-实线";
        public const string LayerSub = "S-通用-钢次梁-实线";
        public const string LayerTemp = "S-通用-临时1";
        public const string LayerText = "S-钢梁-文字";

        /// <summary>是否显示梁编号（全局：梁宽窗口复选框 / 设置页控制；Regenerate 时 false 会移除编号）。</summary>
        public static bool ShowNumbers = true;

        /// <summary>梁编号默认文字（全局设置；新画/恢复编号时使用，已有文本内容不动）。</summary>
        public static string NumberText = "GL1";

        public static void LayerStyleOf(string name, out short color, out bool plot)
        {
            plot = true; color = 7;
            name = name ?? "";
            if (name.IndexOf("临时", StringComparison.Ordinal) >= 0) { color = 191; plot = false; return; }
            if (name.IndexOf("主梁", StringComparison.Ordinal) >= 0) { color = 3; return; }
            if (name.IndexOf("次梁", StringComparison.Ordinal) >= 0) { color = 4; return; }
        }

        public string BeamLayer(out double constW, out double ltScale)
        {
            if (IsDouble)
            {
                constW = 3; ltScale = 1.5;
                return Type == 3 ? LayerSubDash : LayerMainDash;
            }
            constW = 0; ltScale = 1.0;
            return Type == 3 ? LayerSub : LayerMain;
        }

        // ---------------- 顶点表（直梁 + 弧梁） ----------------
        public List<PolyVertex> BuildVerts()
        {
            if (IsArc) return BuildArcVerts();
            var dir = (E - S).GetNormal();
            var a1 = PerpCCW(dir);
            var a2 = -a1;
            return IsDouble ? BuildDouble(dir, a1, a2) : BuildSingle(dir);
        }

        // ---------------- 顶点表（弧梁，逐字移植 SteelBeamExt DH/FG/FJ 口径） ----------------
        private List<PolyVertex> BuildArcVerts()
        {
            var arc = TryArc();
            if (arc == null) return new List<PolyVertex>();
            return IsDouble ? BuildArcDouble(arc) : BuildArcSingle(arc);
        }

        /// <summary>
        /// 双线弧梁。Type 1 两端刚接 / 2 刚+铰 / 3 两端铰接 / 4 刚+悬挑 / 6 铰+刚（镜像）。
        /// Type 5（铰+悬挑）弧梁未实现 → 空表（调用方兜底）。
        /// </summary>
        private List<PolyVertex> BuildArcDouble(ArcRef arc)
        {
            // Type 7 悬+刚 / Type 8 悬+铰 = Type 4/5 换个方向：E→M→S 反向遍历
            if (Type == 7 || Type == 8)
            {
                ArcRef rev;
                if (!ArcRef.TryCreate(E, M, S, out rev)) return new List<PolyVertex>();
                var m = new BeamGeom { Mode = 0, Type = Type - 3, Size = Size, S = E, E = S, IsArc = true, M = M };
                return m.BuildArcDouble(rev);   // 遍历方向反了，形状即镜像
            }
            // Type 6（起端铰接·末端刚接）= DH2 口径换个方向：E→M→S 反向遍历
            if (Type == 6)
            {
                ArcRef rev;
                if (!ArcRef.TryCreate(E, M, S, out rev)) return new List<PolyVertex>();
                var m = new BeamGeom { Mode = Mode, Type = 2, Size = Size, S = E, E = S, IsArc = true, M = M };
                return m.BuildArcDouble(rev);   // 遍历方向反了，形状即镜像
            }

            double w = DoubleW;
            double L = arc.Length;
            var pm = arc.PointAt(L / 2, S.Z);

            if (Type == 3)
            {
                // DH3 两端铰接（GC@FF#FFH3），12 顶点，常数宽 3
                double s = PinSym(w);
                double a = 0.866 * s, h1 = w / 2, s1 = s / 2;

                var p2 = arc.PointAtChord(0, +1, a, S.Z);
                var p5 = arc.PointAtChord(L, -1, a, S.Z);
                var inw2 = arc.InwardAt(p2);
                var inw5 = arc.InwardAt(p5);
                var c7 = p2 + inw2 * h1;
                var c9 = p2 - inw2 * h1;
                var c8 = p5 + inw5 * h1;
                var c10 = p5 - inw5 * h1;
                var c21 = p2 + inw2 * s1;
                var c22 = p2 - inw2 * s1;
                var c51 = p5 + inw5 * s1;
                var c52 = p5 - inw5 * s1;

                double bulgeA = Bulge3pt(p2, pm, p5);
                double bulgeB = Bulge3pt(p5, pm, p2);

                return new List<PolyVertex>
                {
                    new PolyVertex(c7),
                    new PolyVertex(c21), new PolyVertex(S), new PolyVertex(c22),
                    new PolyVertex(c7, -1, -1, bulgeA),
                    new PolyVertex(c8), new PolyVertex(c51), new PolyVertex(E),
                    new PolyVertex(c52), new PolyVertex(c8),
                    new PolyVertex(c10, -1, -1, bulgeB),
                    new PolyVertex(c9),
                };
            }

            // DH5 起端铰接 + 末端悬挑（翼缘通到 E）：DH3 起端符号 + DH4 末端，8 顶点
            if (Type == 5)
            {
                double s5 = PinSym(w);
                double a5 = 0.866 * s5, h15 = w / 2, s15 = s5 / 2;
                var p2 = arc.PointAtChord(0, +1, a5, S.Z);
                var inw2 = arc.InwardAt(p2);
                var iwe5 = arc.InwardAt(E);
                var c7 = p2 + inw2 * h15;
                var c9 = p2 - inw2 * h15;
                var c21 = p2 + inw2 * s15;
                var c22 = p2 - inw2 * s15;
                var e8 = E + iwe5 * h15;
                var e10 = E - iwe5 * h15;
                double blgA5 = Bulge3pt(p2, pm, E);
                double blgB5 = Bulge3pt(E, pm, p2);
                return new List<PolyVertex>
                {
                    new PolyVertex(c7),
                    new PolyVertex(c21), new PolyVertex(S), new PolyVertex(c22),
                    new PolyVertex(c7, -1, -1, blgA5),
                    new PolyVertex(e8),
                    new PolyVertex(e10, -1, -1, blgB5),
                    new PolyVertex(c9),
                };
            }

            // DH1/DH2/DH4：GC@FF#FFH1/H2/H4（刚接端公共部分）
            double s2 = RigidSym(w);
            double a2 = 100, b2 = 0.866 * s2, fh1 = w / 2;

            var q2 = arc.PointAtChord(0, +1, a2, S.Z);
            var q3 = arc.PointAtChord(0, +1, a2 + b2, S.Z);

            Point3d q5, q4;
            double j3 = 0, j2 = 0, j33 = 0;
            if (Type == 2)
            {
                // DH2 一端刚接（起端刚接·末端铰接）
                j3 = PinSym(w); j2 = 0.866 * j3; j33 = j3 / 2;
                double BL = w / s2 + 0.25;
                if (w > s2) { s2 = w; b2 = 200 * BL; j2 = 175 * BL; j3 = w; }
                q5 = arc.PointAtChord(L, -1, j2, S.Z);
                q4 = q5;
                q3 = arc.PointAtChord(0, +1, 100 + b2, S.Z);
                q2 = arc.PointAtChord(0, +1, 100, S.Z);
            }
            else
            {
                q5 = arc.PointAtChord(L, -1, a2, S.Z);
                q4 = arc.PointAtChord(L, -1, a2 + b2, S.Z);
            }

            var inwQ2 = arc.InwardAt(q2);
            var inwQ5 = arc.InwardAt(q5);
            var inwE = arc.InwardAt(E);
            var p7 = q2 + inwQ2 * fh1;
            var p9 = q2 - inwQ2 * fh1;
            double blgA = Bulge3pt(q2, pm, q5);
            double blgB = Bulge3pt(q5, pm, q2);

            var verts = new List<PolyVertex>();
            if (Type == 1)
            {
                var p8 = q5 + inwQ5 * fh1;
                var p10 = q5 - inwQ5 * fh1;
                verts.Add(new PolyVertex(q2, s2, 0));
                verts.Add(new PolyVertex(q3, 3, 3));
                verts.Add(new PolyVertex(q2, 3, 3));
                verts.Add(new PolyVertex(p7, 3, 3, blgA));
                verts.Add(new PolyVertex(p8, 3, 3));
                verts.Add(new PolyVertex(q5, s2, 0));
                verts.Add(new PolyVertex(q4, 3, 3));
                verts.Add(new PolyVertex(q5, 3, 3));
                verts.Add(new PolyVertex(p10, 3, 3, blgB));
                verts.Add(new PolyVertex(p9, 3, 3));
                verts.Add(new PolyVertex(q2, 3, 3));
            }
            else if (Type == 2)
            {
                var p8 = q5 + inwQ5 * fh1;
                var p10 = q5 - inwQ5 * fh1;
                var p51 = q5 + inwQ5 * j33;
                var p52 = q5 - inwQ5 * j33;
                verts.Add(new PolyVertex(q2, s2, 0));
                verts.Add(new PolyVertex(q3, 3, 3));
                verts.Add(new PolyVertex(q2, 3, 3));
                verts.Add(new PolyVertex(p7, 3, 3, blgA));
                verts.Add(new PolyVertex(p8, 3, 3));
                verts.Add(new PolyVertex(p52, 3, 3));
                verts.Add(new PolyVertex(E, 3, 3));
                verts.Add(new PolyVertex(p51, 3, 3));
                verts.Add(new PolyVertex(p10, 3, 3, blgB));
                verts.Add(new PolyVertex(p9, 3, 3));
                verts.Add(new PolyVertex(q2, 3, 3));
            }
            else
            {
                // DH4 悬挑弧（翼缘通到 E）
                var p8 = E + inwE * fh1;
                var p10 = E - inwE * fh1;
                double blgA2 = Bulge3pt(q2, pm, E);
                double blgB2 = Bulge3pt(E, pm, q2);
                verts.Add(new PolyVertex(q2, s2, 0));
                verts.Add(new PolyVertex(q3, 3, 3));
                verts.Add(new PolyVertex(q2, 3, 3));
                verts.Add(new PolyVertex(p7, 3, 3, blgA2));
                verts.Add(new PolyVertex(p8, 3, 3));
                verts.Add(new PolyVertex(p10, 3, 3, blgB2));
                verts.Add(new PolyVertex(p9, 3, 3));
                verts.Add(new PolyVertex(q2, 3, 3));
            }
            return verts;
        }

        /// <summary>
        /// 单线弧梁。Type 1 两端刚接=FG3 / 2 起刚末铰=FG1 / 3 两端铰接=FJ1 /
        /// 4 悬挑=DH4 单线（梁线到 E）/ 5 起铰末刚=FG1 镜像（E→M→S 反向遍历）。
        /// </summary>
        private List<PolyVertex> BuildArcSingle(ArcRef arc)
        {
            double sc = ScaleS;
            double a = 2 * sc, b = 2 * sc, h1 = 0.8 * sc, h2 = 3 * sc;
            double L = arc.Length;
            var pm = arc.PointAt(L / 2, S.Z);

            // Type 5 = FG1 换个方向 / Type 6 = DH4单线 换个方向 / Type 8 = 主梁弧D 换个方向
            if (Type == 5 || Type == 6 || Type == 8)
            {
                ArcRef rev;
                if (!ArcRef.TryCreate(E, M, S, out rev)) return new List<PolyVertex>();
                var m = new BeamGeom
                {
                    Mode = Mode,
                    Type = Type == 5 ? 2 : Type == 6 ? 4 : 7,
                    Size = Size, S = E, E = S, IsArc = true, M = M,
                };
                return m.BuildArcSingle(rev);
            }

            if (Type == 3)
            {
                // FJ1 次梁弧：等宽弧线
                var p2 = arc.PointAtChord(0, +1, a, S.Z);
                var p5 = arc.PointAtChord(L, -1, a, S.Z);
                return new List<PolyVertex>
                {
                    new PolyVertex(p2, h1, h1, Bulge3pt(p2, pm, p5)),
                    new PolyVertex(p5),
                };
            }

            var p2m = arc.PointAtChord(0, +1, a, S.Z);
            var p3m = arc.PointAtChord(ChordToArc(arc, a), +1, a, S.Z);

            if (Type == 4)
            {
                // DH4 刚接悬挑弧·单线：FG1 口径 + 梁线末端延长到 E（终点不回缩）
                return new List<PolyVertex>
                {
                    new PolyVertex(p2m, h2, h1),
                    new PolyVertex(p3m, h1, h1, Bulge3pt(p3m, pm, E)),
                    new PolyVertex(E),
                };
            }

            var p5m = arc.PointAtChord(L, -1, a, S.Z);
            if (Type == 2)
            {
                // FG1 主梁弧：起端厚渐变，弧线到 pt5
                return new List<PolyVertex>
                {
                    new PolyVertex(p2m, h2, h1),
                    new PolyVertex(p3m, h1, h1, Bulge3pt(p3m, pm, p5m)),
                    new PolyVertex(p5m),
                };
            }

            if (Type == 7)
            {
                // 主梁弧D（起铰末悬）：FJ1 铰接起点 + 弧线延长通到 E（悬挑）
                return new List<PolyVertex>
                {
                    new PolyVertex(p2m, h1, h1, Bulge3pt(p2m, pm, E)),
                    new PolyVertex(E),
                };
            }

            // Type 1 = FG3 主梁弧B：两端回扩
            var p4m = arc.PointAtChord(L - ChordToArc(arc, a), -1, a, S.Z);
            return new List<PolyVertex>
            {
                new PolyVertex(p2m, h2, h1),
                new PolyVertex(p3m, h1, h1, Bulge3pt(p3m, pm, p4m)),
                new PolyVertex(p4m, h1, h2),
                new PolyVertex(p5m),
            };
        }

        /// <summary>弦距 → 弧距换算（移植 SteelBeamExt.ChordToArc）。</summary>
        private static double ChordToArc(ArcRef arc, double chord)
        {
            double c = Math.Min(chord, 2 * arc.Radius * 0.999);
            return arc.Radius * 2 * Math.Asin(Math.Max(0, c / (2 * arc.Radius)));
        }

        private List<PolyVertex> BuildDouble(Vector3d dir, Vector3d a1, Vector3d a2)
        {
            // Type 7 悬+刚 / Type 8 悬+铰 = Type 4/5 换个方向（S/E 互换重建，形状对称）
            if (Type == 7 || Type == 8)
            {
                var m = new BeamGeom { Mode = 0, Type = Type - 3, Size = Size, S = E, E = S };
                return m.BuildVerts();
            }

            double w = DoubleW;
            double s = RigidSym(w), a = 100, b = 0.866 * s, h1 = w / 2;

            if (Type == 3)
            {
                // GC@FF#FF3：两端铰接，12 顶点，常数宽 3
                double ps = PinSym(w);
                double pa = 0.866 * ps, s1 = ps / 2;
                var p2 = S + dir * pa;
                var p5 = E - dir * pa;
                var p21 = p2 + a1 * s1; var p22 = p2 + a2 * s1;
                var p51 = p5 + a1 * s1; var p52 = p5 + a2 * s1;
                var r7 = p2 + a1 * h1; var r8 = p5 + a1 * h1;
                var r9 = p2 + a2 * h1; var r10 = p5 + a2 * h1;
                return new List<PolyVertex>
                {
                    new PolyVertex(r7), new PolyVertex(p21), new PolyVertex(S),
                    new PolyVertex(p22), new PolyVertex(r7), new PolyVertex(r8),
                    new PolyVertex(p51), new PolyVertex(E), new PolyVertex(p52),
                    new PolyVertex(r8), new PolyVertex(r10), new PolyVertex(r9),
                };
            }

            // 刚接端公共点
            var q2 = S + dir * a;
            var q3 = q2 + dir * b;
            var q5 = E - dir * a;
            var q4 = q5 - dir * b;
            var p7 = q2 + a1 * h1;
            var p9 = q2 + a2 * h1;

            if (Type == 1)
            {
                // GC@FF#FF1：两端刚接，11 顶点
                var p8 = q5 + a1 * h1;
                var p10 = q5 + a2 * h1;
                return new List<PolyVertex>
                {
                    new PolyVertex(q2, s, 0), new PolyVertex(q3, 3, 3),
                    new PolyVertex(q2, 3, 3), new PolyVertex(p7, 3, 3),
                    new PolyVertex(p8, 3, 3), new PolyVertex(q5, s, 0),
                    new PolyVertex(q4, 3, 3), new PolyVertex(q5, 3, 3),
                    new PolyVertex(p10, 3, 3), new PolyVertex(p9, 3, 3),
                    new PolyVertex(q2, 3, 3),
                };
            }

            if (Type == 2)
            {
                // GC@FF#FF2：一端刚接一端铰接，11 顶点
                double j3 = PinSym(w), j2 = 0.866 * j3, j33 = j3 / 2;
                double BL = w / s + 0.25;
                if (w > s) { s = w; b = 200 * BL; j2 = 175 * BL; j3 = w; }
                var p3 = q2 + dir * b;
                var p5 = E - dir * j2;
                var p8 = p5 + a1 * h1; var p10 = p5 + a2 * h1;
                var p51 = p5 + a1 * j33; var p52 = p5 + a2 * j33;
                return new List<PolyVertex>
                {
                    new PolyVertex(q2, s, 0), new PolyVertex(p3, 3, 3),
                    new PolyVertex(q2, 3, 3), new PolyVertex(p7, 3, 3),
                    new PolyVertex(p8, 3, 3), new PolyVertex(p52, 3, 3),
                    new PolyVertex(E, 3, 3), new PolyVertex(p51, 3, 3),
                    new PolyVertex(p10, 3, 3), new PolyVertex(p9, 3, 3),
                    new PolyVertex(q2, 3, 3),
                };
            }

            if (Type == 4)
            {
                // GC@FF#FF4：悬挑（翼缘通到梁端），8 顶点
                var e8 = E + a1 * h1;
                var e10 = E + a2 * h1;
                return new List<PolyVertex>
                {
                    new PolyVertex(q2, s, 0), new PolyVertex(q3, 3, 3),
                    new PolyVertex(q2, 3, 3), new PolyVertex(p7, 3, 3),
                    new PolyVertex(e8, 3, 3), new PolyVertex(e10, 3, 3),
                    new PolyVertex(p9, 3, 3), new PolyVertex(q2, 3, 3),
                };
            }

            // ---- 扩展组合（源标准只有 FF1~FF4；为"端部分别切换"补齐可实现组合） ----

            if (Type == 5)
        {
            // 起端铰接 + 末端悬挑（翼缘通到梁端），8 顶点，常数宽 3
            double ps = PinSym(w);
            double pa = 0.866 * ps, s1 = ps / 2;
            var p2 = S + dir * pa;
            var p21 = p2 + a1 * s1; var p22 = p2 + a2 * s1;
            var r7 = p2 + a1 * h1; var r9 = p2 + a2 * h1;
            var ce8 = E + a1 * h1; var ce10 = E + a2 * h1;
            return new List<PolyVertex>
            {
                new PolyVertex(r7), new PolyVertex(p21), new PolyVertex(S),
                new PolyVertex(p22), new PolyVertex(r7), new PolyVertex(ce8),
                new PolyVertex(ce10), new PolyVertex(r9),
            };
        }

        if (Type == 6)
        {
            // 起端铰接 + 末端刚接，11 顶点
            double ps = PinSym(w);
            double pa = 0.866 * ps, s1 = ps / 2;
            var p2 = S + dir * pa;
            var p21 = p2 + a1 * s1; var p22 = p2 + a2 * s1;
            var r7 = p2 + a1 * h1; var r9 = p2 + a2 * h1;
            var m5 = E - dir * a;
            var m4 = m5 - dir * b;
            var p8 = m5 + a1 * h1;
            var p10 = m5 + a2 * h1;
            return new List<PolyVertex>
            {
                new PolyVertex(r7), new PolyVertex(p21), new PolyVertex(S),
                new PolyVertex(p22), new PolyVertex(r7), new PolyVertex(p8),
                new PolyVertex(m5, s, 0), new PolyVertex(m4, 3, 3),
                new PolyVertex(m5, 3, 3), new PolyVertex(p10, 3, 3),
                new PolyVertex(r9),
            };
        }

        return new List<PolyVertex>();   // 不可达：上方各分支均已 return
    }

    private List<PolyVertex> BuildSingle(Vector3d dir)
        {
            // Type 6 起+悬 = Type 4 换个方向（S/E 互换重建）
            if (Type == 6)
            {
                var m = new BeamGeom { Mode = 1, Type = 4, Size = Size, S = E, E = S };
                return m.BuildVerts();
            }
            // Type 8 起+铰 = Type 7 换个方向（S/E 互换重建）
            if (Type == 8)
            {
                var m = new BeamGeom { Mode = 1, Type = 7, Size = Size, S = E, E = S };
                return m.BuildVerts();
            }

            // 弧梁单线ff1 口径：a=2S b=2S h1=0.8S h2=3S
            double sc = ScaleS;
            double a = 2 * sc, b = 2 * sc, h1 = 0.8 * sc, h2 = 3 * sc;

            if (Type == 1)
            {
                // FF1 主梁直：pt2 W(h2,h1) pt3 pt4 W(h1,h2) pt5
                var p2 = S + dir * a;
                var p3 = p2 + dir * b;
                var p5 = E - dir * a;
                var p4 = p5 - dir * b;
                return new List<PolyVertex>
                {
                    new PolyVertex(p2, h2, h1), new PolyVertex(p3, h1, h1),
                    new PolyVertex(p4, h1, h2), new PolyVertex(p5),
                };
            }
            if (Type == 2)
            {
                // FF2 主梁直B：pt2 W(h2,h1) pt3 pt5
                var p2 = S + dir * a;
                var p3 = p2 + dir * b;
                var p5 = E - dir * a;
                return new List<PolyVertex>
                {
                    new PolyVertex(p2, h2, h1), new PolyVertex(p3, h1, h1),
                    new PolyVertex(p5),
                };
            }
            if (Type == 3)
            {
                // FF3 次梁直：pt2 W(h,h) pt5
                var p2 = S + dir * a;
                var p5 = E - dir * a;
                return new List<PolyVertex>
                {
                    new PolyVertex(p2, h1, h1), new PolyVertex(p5),
                };
            }
            // FG2 主梁直C（悬挑）：pt2 W(h2,h1) pt3 pt6
            if (Type == 4)
            {
                var q2 = S + dir * a;
                var q3 = q2 + dir * b;
                return new List<PolyVertex>
                {
                    new PolyVertex(q2, h2, h1), new PolyVertex(q3, h1, h1),
                    new PolyVertex(E),
                };
            }

            // Type 5：主梁直B 反向（起端铰接·末端刚接）—— 即 FF2 换个方向：厚端渐变在 E 侧
            if (Type == 5)
            {
                var r2 = E - dir * a;
                var r3 = r2 - dir * b;
                return new List<PolyVertex>
                {
                    new PolyVertex(r2, h2, h1), new PolyVertex(r3, h1, h1),
                    new PolyVertex(S + dir * a),
                };
            }

            // Type 7：主梁直D（起铰末悬）——铰接起点直段 + 悬挑通到 E（次梁直起点 + 悬挑终点）
            var d7 = S + dir * a;
            return new List<PolyVertex>
            {
                new PolyVertex(d7, h1, h1),
                new PolyVertex(E),
            };
        }

        // ---------------- XData 读写 ----------------
        /// <summary>从梁体读参数；不是演示梁返回 null。</summary>
        public static BeamGeom FromEntity(Polyline pl)
        {
            var xd = pl.GetXDataForApplication(AppName);
            if (xd == null) return null;

            var g = new BeamGeom();
            int idx1070 = 0;
            var pts = new List<Point3d>();
            var handles = new List<Handle>();

            foreach (TypedValue tv in xd)
            {
                int code = tv.TypeCode;
                if (code == 1070)
                {
                    int v = Convert.ToInt32(tv.Value);
                    if (idx1070 == 0) g.Mode = v;
                    else if (idx1070 == 1) g.Type = v;
                    else if (v == 1) g.IsArc = true;
                    idx1070++;
                }
                else if (code == 1040) g.Size = Convert.ToDouble(tv.Value);
                else if (code == 1010)
                {
                    if (tv.Value is Point3d p) pts.Add(p);
                    else try { pts.Add((Point3d)tv.Value); } catch { }
                }
                else if (code == 1000)
                {
                    // 附属图元句柄用 1000 字符串存（"H"+hex）。1005 的 TypedValue.Value
                    // 托管端返回类型不可靠（Handle/IntPtr 未必是哪个），解析失败会导致
                    // 附属图元永远删不掉、拖一次残留一套。
                    var s = tv.Value as string;
                    if (s != null && s.Length > 1 && s[0] == 'H')
                    {
                        try { handles.Add(new Handle(Convert.ToInt64(s.Substring(1), 16))); }
                        catch (Exception ex) { Trace.Log("句柄字符串解析失败: " + s, ex); }
                    }
                }
                else if (code == 1005)
                {
                    try
                    {
                        if (tv.Value is Handle h) handles.Add(h);
                        else if (tv.Value is string hs) handles.Add(new Handle(Convert.ToInt64(hs, 16)));
                    }
                    catch { }
                }
            }

            if (pts.Count >= 2) { g.S = pts[0]; g.E = pts[1]; }
            if (g.IsArc && pts.Count >= 3) g.M = pts[2];
            if (g.Type < 1 || pts.Count < 2) return null;
            if (g.IsArc && pts.Count < 3) g.IsArc = false;   // 弧标志在而点缺失 → 降级直梁
            if (g.Type < 1 || g.Type > 8) g.Type = 1;                // 越界回退（单双线均 1..8）
            if (g.Size <= 0) g.Size = g.IsDouble ? 200 : 100;

            // 解析附属图元句柄（梁体可能已被普通 CAD 操作改动，尽力而为）
            if (handles.Count > 0)
            {
                try { g.AuxLineId = pl.Database.GetObjectId(false, handles[0], 0); } catch { }
                if (handles.Count > 1)
                    try { g.NumTextId = pl.Database.GetObjectId(false, handles[1], 0); } catch { }
            }
            return g;
        }

        public static void WriteXData(Polyline pl, BeamGeom g)
        {
            var rb = new ResultBuffer();
            Add(rb, 1001, AppName);
            Add(rb, 1000, "BDDEMO梁");
            Add(rb, 1070, (short)g.Mode);
            Add(rb, 1070, (short)g.Type);
            Add(rb, 1040, g.Size);
            Add(rb, 1070, (short)(g.IsArc ? 1 : 0));   // 弧标志（旧图无此项 = 直梁）
            // XData 点：托管 TypedValue 里 1010 必须装整个 Point3d
            //（裸 double 会在 TypedValueToResbuf 内部类型转换失败 → NRE）
            Add(rb, 1010, g.S);
            Add(rb, 1010, g.E);
            if (g.IsArc) Add(rb, 1010, g.M);
            AddAux(rb, g.AuxLineId);
            AddAux(rb, g.NumTextId);
            pl.XData = rb;
        }

        /// <summary>逐项写入并记录日志：失败时可从 trace 定位到具体组码。</summary>
        private static void Add(ResultBuffer rb, short code, object value)
        {
            try { rb.Add(new TypedValue(code, value)); }
            catch (Exception ex)
            {
                Trace.Log($"XData Add 失败 code={code} type={value?.GetType().FullName ?? "null"} val={value}", ex);
                throw;
            }
        }

        /// <summary>1005 句柄：优先直接传 ObjectId，失败则降级为句柄字符串。</summary>
        private static void AddAux(ResultBuffer rb, ObjectId id)
        {
            if (id == ObjectId.Null || id.IsErased) return;
            // 1000 字符串存句柄（"H"+hex），读取端 FromEntity 有对应解析；
            // 不再用 1005（托管端读回类型不可靠，会静默解析失败）
            try { rb.Add(new TypedValue(1000, "H" + id.Handle.ToString())); }
            catch (Exception ex) { Trace.Log("写入辅助句柄失败", ex); }
        }

        // ---------------- 重生成 ----------------
        /// <summary>按参数重画梁体顶点 + 附属图元 + 回写 XData。</summary>
        public static void Regenerate(Polyline pl, BeamGeom g)
        {
            double constW, ltScale;
            var layer = g.BeamLayer(out constW, out ltScale);
            var verts = g.BuildVerts();
            if (verts == null || verts.Count < 2) return;   // 几何不成立（如三点共线）→ 不动实体

            // 用 Reset(false,0) 清空顶点：RemoveVertexAt 在变宽度闭合多段线上会抛
            // eDegenerateGeometry（拖夹点消失的直接原因）；Reset 只清顶点数据，安全。
            pl.Reset(false, 0);
            pl.ConstantWidth = constW;
            pl.Elevation = verts[0].P.Z;
            for (int i = 0; i < verts.Count; i++)
            {
                var v = verts[i];
                pl.AddVertexAt(i, new Point2d(v.P.X, v.P.Y), v.Bulge,
                    Math.Max(0, v.StartW), Math.Max(0, v.EndW));
            }
            pl.Closed = false;   // 源口径 CommitPoly 不闭合：双线靠顶点表自身回环，
                                 // 强制闭合会在弧梁上产生跨弦杂线
            pl.RecordGraphicsModified(true);

            // 拖拽克隆没有 ObjectId：XData 等松开夹点后对真实实体的最终调用再写
            if (pl.ObjectId == ObjectId.Null) return;

            // 附属图元：需要事务；先取文档
            Document doc = null;
            try { doc = Application.DocumentManager.GetDocument(pl.Database); } catch { }
            if (doc == null) return;

            using (doc.LockDocument())
            using (var tr = pl.Database.TransactionManager.StartTransaction())
            {
                var db = pl.Database;
                EnsureRegApp(tr, db);

                // 先删旧附属图元；编号文本属性先快照，重建时沿用（内容、高度、颜色、样式、
                // 图层、对齐等全部继承，用户在 CAD 里改过的都跟着走）
                // hadText：文本确实存在才在下方重建；被用户删掉（句柄失效/已 Erase）则不再生成
                TextProps tprops = null;
                bool hadText = false;
                foreach (var id in new[] { g.AuxLineId, g.NumTextId })
                {
                    if (id == ObjectId.Null) continue;
                    try
                    {
                        var old = tr.GetObject(id, OpenMode.ForWrite) as Entity;
                        if (id == g.NumTextId)
                        {
                            var t = old as DBText;
                            if (t != null && !t.IsErased)
                            {
                                tprops = TextProps.Capture(t);
                                hadText = true;
                            }
                        }
                        if (old != null && !old.IsErased) old.Erase();
                    }
                    catch (Exception ex)
                    {
                        // 句柄指向已被删除/清空的文本 → 判定为"用户删掉了编号"
                        if (id == g.NumTextId) hadText = false;
                        Trace.Log("删旧附属图元失败（忽略）", ex);
                    }
                }

                // 辅助线 S→E（S-通用-临时1，不打印）
                short c; bool plot;
                BeamGeom.LayerStyleOf(LayerTemp, out c, out plot);
                var tempLid = EnsureLayer(tr, db, LayerTemp, c, plot);
                var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                var auxEnt = MakeAux(g, tempLid);
                space.AppendEntity(auxEnt);
                tr.AddNewlyCreatedDBObject(auxEnt, true);
                g.AuxLineId = auxEnt.ObjectId;

                // 编号文字（单双线都有；文本已被删除则不再重建；全局开关关闭时不重建=移除）
                g.NumTextId = ObjectId.Null;
                if (hadText && ShowNumbers)
                {
                    var txt = MakeNumberText(tr, db, g, tprops);
                    space.AppendEntity(txt);
                    tr.AddNewlyCreatedDBObject(txt, true);
                    g.NumTextId = txt.ObjectId;
                }

                tr.Commit();
            }

            WriteXData(pl, g);
        }

        /// <summary>
        /// 恢复/重置编号文字（单双线都可用）：沿用现有属性，没有则给默认 GL1。
        /// 用于用户删除文本后想找回的场景（BDDNUM 命令）。
        /// </summary>
        public static void EnsureNumberText(Polyline pl)
        {
            Document doc = null;
            try { doc = Application.DocumentManager.GetDocument(pl.Database); } catch { }
            if (doc == null) return;

            var g = FromEntity(pl);
            if (g == null) return;

            using (doc.LockDocument())
            using (var tr = pl.Database.TransactionManager.StartTransaction())
            {
                var db = pl.Database;
                EnsureRegApp(tr, db);

                // 删旧文本（若有），读出属性沿用
                TextProps tprops = null;
                if (g.NumTextId != ObjectId.Null)
                {
                    try
                    {
                        var old = tr.GetObject(g.NumTextId, OpenMode.ForWrite) as DBText;
                        if (old != null && !old.IsErased)
                        {
                            tprops = TextProps.Capture(old);
                            old.Erase();
                        }
                    }
                    catch (Exception ex) { Trace.Log("恢复编号：删旧文本失败（忽略）", ex); }
                }

                var space = (BlockTableRecord)tr.GetObject(
                    db.CurrentSpaceId, OpenMode.ForWrite);
                var txt = MakeNumberText(tr, db, g, tprops);
                space.AppendEntity(txt);
                tr.AddNewlyCreatedDBObject(txt, true);
                g.NumTextId = txt.ObjectId;
                tr.Commit();
            }

            WriteXData(pl, g);
        }

        // ---------------- 端部类别切换映射 ----------------
        // 双线 6 组合：1 两端刚接 / 2 刚+铰 / 3 两端铰接 / 4 刚+悬挑 / 5 铰+悬挑 / 6 铰+刚
        // ====================================================================
        //  两端独立状态机：每端独立 ∈ {刚接R / 铰接P / 悬挑C}，拖夹点按固定末端
        //  只动一端。悬挑在起端用"换方向重建"实现（Type 7/8、单线 6）。
        // ====================================================================
        internal const int EndR = 0, EndP = 1, EndC = 2;

        /// <summary>类型码 → (起端, 末端)。</summary>
        private static void SplitType(int type, bool isDouble, out int st, out int en)
        {
            // 双线：1(R,R) 2(R,P) 3(P,P) 4(R,C) 5(P,C) 6(P,R) 7(C,R) 8(C,P)
            if (isDouble)
            {
                switch (type)
                {
                    case 1: st = EndR; en = EndR; return;
                    case 2: st = EndR; en = EndP; return;
                    case 3: st = EndP; en = EndP; return;
                    case 4: st = EndR; en = EndC; return;
                    case 5: st = EndP; en = EndC; return;
                    case 6: st = EndP; en = EndR; return;
                    case 7: st = EndC; en = EndR; return;
                    case 8: st = EndC; en = EndP; return;
                }
            }
            else
            {
                // 单线：1(R,R) 2(R,P) 3(P,P) 4(R,C) 5(P,R) 6(C,R) 7(P,C) 8(C,P)
                switch (type)
                {
                    case 1: st = EndR; en = EndR; return;
                    case 2: st = EndR; en = EndP; return;
                    case 3: st = EndP; en = EndP; return;
                    case 4: st = EndR; en = EndC; return;
                    case 5: st = EndP; en = EndR; return;
                    case 6: st = EndC; en = EndR; return;
                    case 7: st = EndP; en = EndC; return;
                    case 8: st = EndC; en = EndP; return;
                }
            }
            st = EndR; en = EndR;
        }

        /// <summary>(起端, 末端) → 类型码（BDDCVT 转换旧梁按图元识别端部用）；组合未实现返回 0。</summary>
        public static int TypeFromEnds(int st, int en, bool isDouble)
        {
            return JoinType(st, en, isDouble);
        }

        /// <summary>(起端, 末端) → 类型码；组合未实现返回 0。</summary>
        private static int JoinType(int st, int en, bool isDouble)
        {
            if (isDouble)
            {
                if (st == EndR) return en == EndR ? 1 : en == EndP ? 2 : 4;
                if (st == EndP) return en == EndR ? 6 : en == EndP ? 3 : 5;
                return en == EndR ? 7 : en == EndP ? 8 : 0;   // (C,C) 未实现
            }
            if (st == EndR) return en == EndR ? 1 : en == EndP ? 2 : 4;
            if (st == EndP) return en == EndR ? 5 : en == EndP ? 3 : 7;
            return en == EndR ? 6 : en == EndP ? 8 : 0;                   // (C,C) 未实现
        }

        /// <summary>起端循环 刚接→铰接→悬挑（step 方向无关；跳过未实现组合，无路可走返回原值）。</summary>
        public static int ToggleStartStyle(int type, bool isDouble)
        {
            SplitType(type, isDouble, out int st, out int en);
            for (int k = 1; k <= 2; k++)
            {
                int ns = (st + k) % 3;
                int nt = JoinType(ns, en, isDouble);
                if (nt != 0) return nt;
            }
            return type;
        }

        /// <summary>末端在 刚接→铰接→悬挑 中循环（step=±1；跳过未实现组合）。</summary>
        public static int CycleEndStyle(int type, int step, bool isDouble)
        {
            SplitType(type, isDouble, out int st, out int en);
            for (int k = 1; k <= 2; k++)
            {
                int ne = ((en + step * k) % 3 + 3) % 3;
                int nt = JoinType(st, ne, isDouble);
                if (nt != 0) return nt;
            }
            return type;
        }

        /// <summary>整梁类别循环（双线 1..8，单线 1..8）。</summary>
        public static int CycleType(int type, int step, bool isDouble, bool isArc = false)
        {
            int n = 8;
            int t = (type - 1 + step) % n;
            if (t < 0) t += n;
            return t + 1;
        }
        /// <summary>双线组合 → 最接近的单线类别。</summary>
        public static int DoubleTypeToSingle(int type)
        {
            switch (type)
            {
                case 1: return 1;   // 两端刚接 → 主梁直（两端有端部渐变）
                case 2: return 2;   // 刚+铰 → 主梁直B（起端厚、末端直）
                case 3: return 3;   // 两端铰接 → 次梁直（通长等宽）
                case 4: return 4;   // 刚+悬挑 → 主梁直C(悬挑)
                case 5: return 7;   // 铰+悬挑 → 主梁直D(起铰末悬)
                case 6: return 5;   // 铰+刚 → 主梁直B反（同一几何换方向）
                case 7: return 6;   // 悬+刚 → 主梁直C反（同一几何换方向）
                case 8: return 8;   // 悬+铰 → 主梁直D反（同一几何换方向）
            }
            return 1;
        }

        /// <summary>单线类别 → 双线组合。</summary>
        public static int SingleTypeToDouble(int type)
        {
            switch (type)
            {
                case 2: return 2;   // 主梁直B → 刚+铰
                case 3: return 3;   // 次梁直 → 两端铰接
                case 4: return 4;   // 主梁直C(悬挑) → 刚+悬挑
                case 5: return 6;   // 主梁直B反 → 铰+刚
                case 6: return 7;   // 主梁直C反 → 悬+刚
                case 7: return 5;   // 主梁直D(起铰末悬) → 铰+悬挑
                case 8: return 8;   // 主梁直D反(起悬末铰) → 悬+铰
            }
            return 1;               // 主梁直 → 两端刚接
        }

        public static double FixAngle(double a)
        {
            const double twoPi = Math.PI * 2;
            a %= twoPi;
            if (a < 0) a += twoPi;
            if (a > Math.PI / 2 && a < Math.PI * 1.5) a -= Math.PI;
            return a;
        }

        // ---------------- 编号文字：属性快照与统一创建 ----------------

        /// <summary>编号文字视觉属性快照：重生成时从旧文本捕获，原样沿用（继承用户的修改）。</summary>
        public class TextProps
        {
            public string Text;
            public double Height = 300;
            public double WidthFactor = 0.7;
            public ObjectId TextStyleId = ObjectId.Null;
            public Autodesk.AutoCAD.Colors.Color Color;      // null → 按 ByLayer(256)
            public ObjectId LayerId = ObjectId.Null;
            public AttachmentPoint Justify = AttachmentPoint.MiddleCenter;
            public double Oblique;

            public static TextProps Capture(DBText t)
            {
                if (t == null) return null;
                return new TextProps
                {
                    Text = string.IsNullOrWhiteSpace(t.TextString) ? null : t.TextString,
                    Height = t.Height > 0.1 ? t.Height : 300,
                    WidthFactor = t.WidthFactor > 0.05 ? t.WidthFactor : 0.7,
                    TextStyleId = t.TextStyleId,
                    Color = t.Color,
                    LayerId = t.LayerId,
                    Justify = t.Justify,
                    Oblique = t.Oblique,
                };
            }
        }

        /// <summary>
        /// 确保「TSSD_Norm」文字样式（对齐 orancetools font:TSSD_Norm_Font：
        /// tssdeng.shx + tssdchn.shx，高度 0，宽度因子 0.7，无倾斜）。
        /// 字体文件缺失时由 CAD 自行替换显示，不影响创建。返回样式 ObjectId。
        /// </summary>
        public static ObjectId EnsureTextStyle(Transaction tr, Database db)
        {
            var st = (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForRead);
            if (st.Has("TSSD_Norm")) return st["TSSD_Norm"];
            st.UpgradeOpen();
            var rec = new TextStyleTableRecord { Name = "TSSD_Norm" };
            rec.FileName = "tssdeng.shx";          // 西文（对应 vla-put-fontfile）
            rec.BigFontFileName = "tssdchn.shx";   // 中文大字体
            rec.TextSize = 0;                      // 样式高度 0（可任意输入高度）
            rec.XScale = 0.7;                      // 样式宽度因子
            // 倾斜角默认即 0（managed API 未暴露该属性），与真实口径 qx 0 一致
            var id = st.Add(rec);
            tr.AddNewlyCreatedDBObject(rec, true);
            return id;
        }

        /// <summary>
        /// 按梁几何创建编号文字：位置（梁中点法向偏移 h/2+200）与旋转随梁走，
        /// 其余属性用 tprops（null → 真实口径默认：TSSD_Norm 样式/高300/宽0.7/ByLayer/S-钢梁-文字层）。
        /// </summary>
        private static DBText MakeNumberText(Transaction tr, Database db, BeamGeom g, TextProps p)
        {
            short c; bool plot;
            BeamGeom.LayerStyleOf(LayerText, out c, out plot);
            var textLid = EnsureLayer(tr, db, LayerText, c, plot);

            // 文字锚点：弧梁取弧中点（对齐 DrawBeamNumber curve:midpoint），直梁取弦中点；
            // 偏移/旋转都用弦方向（FixAngle 折角），与源口径一致
            Point3d mid;
            if (g.IsArc)
            {
                var arc = g.TryArc();
                mid = arc != null ? arc.PointAt(arc.Length / 2, g.S.Z) : g.S + (g.E - g.S) * 0.5;
            }
            else
            {
                mid = g.S + (g.E - g.S) * 0.5;
            }
            double angF = FixAngle(Math.Atan2(g.E.Y - g.S.Y, g.E.X - g.S.X));
            var perp = new Vector3d(Math.Cos(angF + Math.PI / 2), Math.Sin(angF + Math.PI / 2), 0);
            // 法向偏移：双线 = 梁宽/2 + 200（对齐 DrawBeamNumber）；单线 = 0.4S + 200
            double off = (g.IsDouble ? g.DoubleW / 2.0 : 0.4 * g.ScaleS) + 200;
            var pt0 = mid + perp * off;

            var txt = new DBText();
            txt.TextString = (p != null && !string.IsNullOrWhiteSpace(p.Text)) ? p.Text : NumberText;
            txt.Position = pt0;
            txt.Height = (p != null && p.Height > 0.1) ? p.Height : 300;
            txt.WidthFactor = (p != null && p.WidthFactor > 0.05) ? p.WidthFactor : 0.7;
            txt.Rotation = angF;
            txt.LayerId = (p != null && p.LayerId != ObjectId.Null) ? p.LayerId : textLid;
            if (p != null && p.Color != null) txt.Color = p.Color; else txt.ColorIndex = 256;
            if (p != null && p.TextStyleId != ObjectId.Null) txt.TextStyleId = p.TextStyleId;
            else txt.TextStyleId = EnsureTextStyle(tr, db);   // 新画无旧文可继承 → TSSD_Norm（真实口径）
            txt.Justify = p?.Justify ?? AttachmentPoint.MiddleCenter;
            txt.Oblique = p?.Oblique ?? 0;
            txt.AlignmentPoint = pt0;
            return txt;
        }

        /// <summary>附属辅助线（直梁=Line，弧梁=带凸度 2 顶点 Polyline），S-通用-临时1。</summary>
        private static Entity MakeAux(BeamGeom g, ObjectId tempLid)
        {
            if (g.IsArc)
            {
                var pl = new Polyline();
                pl.SetDatabaseDefaults();
                pl.AddVertexAt(0, new Point2d(g.S.X, g.S.Y), Bulge3pt(g.S, g.M, g.E), 0, 0);
                pl.AddVertexAt(1, new Point2d(g.E.X, g.E.Y), 0, 0, 0);
                pl.Elevation = g.S.Z;
                pl.LayerId = tempLid;
                pl.ColorIndex = 256;
                return pl;
            }
            return new Line(g.S, g.E) { LayerId = tempLid, ColorIndex = 256 };
        }

        public static ObjectId EnsureLayer(Transaction tr, Database db, string name,            short color, bool plot)
        {
            var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (lt.Has(name)) return lt[name];
            lt.UpgradeOpen();
            var ltr = new LayerTableRecord { Name = name };
            ltr.Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(
                Autodesk.AutoCAD.Colors.ColorMethod.ByAci, color);
            ltr.IsPlottable = plot;
            if (name.Contains("虚线"))
            {
                var ltTable = (LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForRead);
                ltr.LinetypeObjectId = ltTable.Has("DASHED") ? ltTable["DASHED"] : ltTable["Continuous"];
            }
            var lid = lt.Add(ltr);
            tr.AddNewlyCreatedDBObject(ltr, true);
            return lid;
        }

        /// <summary>确保 BDDEMO 已注册进图纸 RegAppTable（写 XData 的前提，缺了会 eRegappIdNotFound）。</summary>
        public static void EnsureRegApp(Transaction tr, Database db)
        {
            var rat = (RegAppTable)tr.GetObject(db.RegAppTableId, OpenMode.ForRead);
            if (rat.Has(AppName)) return;
            rat.UpgradeOpen();
            var rec = new RegAppTableRecord { Name = AppName };
            rat.Add(rec);
            tr.AddNewlyCreatedDBObject(rec, true);
        }

        /// <summary>新建完整梁（辅助线 + 梁体 + 编号 + XData，单事务）。须在命令上下文调用。</summary>
        public static void DrawFull(Document doc, BeamGeom g)
        {            using (doc.LockDocument())
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                var db = doc.Database;
                EnsureRegApp(tr, db);
                double constW, ltScale;
                var layer = g.BeamLayer(out constW, out ltScale);
                short c; bool plot;
                BeamGeom.LayerStyleOf(layer, out c, out plot);
                var lid = EnsureLayer(tr, db, layer, c, plot);

                var verts = g.BuildVerts();
                var pline = new Polyline();
                pline.SetDatabaseDefaults();
                pline.LayerId = lid;
                pline.ColorIndex = 256;
                pline.Linetype = "ByLayer";
                pline.LinetypeScale = ltScale;
                pline.Elevation = verts[0].P.Z;
                if (constW > 0) pline.ConstantWidth = constW;
                for (int i = 0; i < verts.Count; i++)
                {
                    var v = verts[i];
                    pline.AddVertexAt(i, new Point2d(v.P.X, v.P.Y), v.Bulge,
                        Math.Max(0, v.StartW), Math.Max(0, v.EndW));
                }

                var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                var ms = (BlockTableRecord)tr.GetObject(
                    bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                ms.AppendEntity(pline);
                tr.AddNewlyCreatedDBObject(pline, true);

                // 辅助线
                BeamGeom.LayerStyleOf(LayerTemp, out c, out plot);
                var tempLid = EnsureLayer(tr, db, LayerTemp, c, plot);
                var auxEnt = MakeAux(g, tempLid);
                ms.AppendEntity(auxEnt);
                tr.AddNewlyCreatedDBObject(auxEnt, true);
                g.AuxLineId = auxEnt.ObjectId;

                // 编号文字（单双线都有，默认口径：高300/宽0.7/ByLayer；全局开关控制）
                g.NumTextId = ObjectId.Null;
                if (ShowNumbers)
                {
                    var txt = MakeNumberText(tr, db, g, null);
                    ms.AppendEntity(txt);
                    tr.AddNewlyCreatedDBObject(txt, true);
                    g.NumTextId = txt.ObjectId;
                }

                WriteXData(pline, g);
                tr.Commit();
            }
        }
    }
}
