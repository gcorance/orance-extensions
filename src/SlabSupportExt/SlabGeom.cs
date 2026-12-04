// ============================================================================
//  SlabGeom —— 纯几何核心（不依赖 AutoCAD，可脱离 CAD 单测）
//    1) 线段预处理：去零长、共线重叠/小间隙合并（容差）
//    2) 支座识别：双线配对（间距 ∈ [最小梁宽, 最大梁宽]，投影重叠）→ 中线+宽度；
//       未配对的梁线 → 单线支座（宽度=0 或默认单线宽）
//    3) 支座端点按间隙容差外延，解决“矩形四角未相交”之类的缺口
//    4) 跨度：从支座拾取点沿法向两侧射线，命中最近的近似平行支座 → 中心距/净距；
//       未命中 → 查悬挑板边线 → 悬挑；都没有 → 无效侧
// ============================================================================
using System;
using System.Collections.Generic;
using System.Linq;

namespace SlabSupportExt
{
    public struct V2
    {
        public double X, Y;
        public V2(double x, double y) { X = x; Y = y; }
        public static V2 operator +(V2 a, V2 b) => new V2(a.X + b.X, a.Y + b.Y);
        public static V2 operator -(V2 a, V2 b) => new V2(a.X - b.X, a.Y - b.Y);
        public static V2 operator *(V2 a, double k) => new V2(a.X * k, a.Y * k);
        public double Dot(V2 b) => X * b.X + Y * b.Y;
        public double Cross(V2 b) => X * b.Y - Y * b.X;
        public double Len => Math.Sqrt(X * X + Y * Y);
        public V2 Unit { get { double l = Len; return l < 1e-12 ? new V2(1, 0) : new V2(X / l, Y / l); } }
        public V2 Perp => new V2(-Y, X);
        public override string ToString() => $"({X:G6},{Y:G6})";
    }

    public sealed class Seg
    {
        public V2 A, B;
        public int Kind;          // 0=梁 1=墙 2=柱 3=洞 4=悬挑
        public Seg(V2 a, V2 b, int kind) { A = a; B = b; Kind = kind; }
        public V2 Dir => (B - A).Unit;
        public double Len => (B - A).Len;
    }

    /// <summary>支座：中线 A→B，宽度 Width（单线为 0），Single 表示单线识别。</summary>
    public sealed class Support
    {
        public V2 A, B;
        public double Width;
        public bool Single;
        public int Kind;
        public V2 Dir => (B - A).Unit;
        public V2 N => Dir.Perp;
        public double Len => (B - A).Len;
        public override string ToString() => $"Support {A}->{B} w={Width:G4}{(Single ? " 单线" : "")}";
    }

    public sealed class SideSpan
    {
        public bool Found;          // 命中对侧支座
        public bool Cantilever;     // 悬挑
        public double Center;       // 中心距
        public double Net;          // 净距
        public Support Other;
    }

    public static class SlabGeom
    {
        public const double AngTol = 0.02;   // ≈1.15°，平行判定

        public static double DistPointLine(V2 p, V2 a, V2 dir) => Math.Abs((p - a).Cross(dir));

        public static bool Parallel(V2 d1, V2 d2) => Math.Abs(d1.Cross(d2)) < AngTol;

        /// <summary>共线（平行且线距 ≤ tol）且投影间隙 ≤ gap 的线段合并。</summary>
        public static List<Seg> Merge(IEnumerable<Seg> input, double tol, double gap)
        {
            var list = input.Where(s => s.Len > tol).ToList();
            bool changed = true;
            while (changed)
            {
                changed = false;
                for (int i = 0; i < list.Count && !changed; i++)
                    for (int j = i + 1; j < list.Count; j++)
                    {
                        var s1 = list[i]; var s2 = list[j];
                        if (s1.Kind != s2.Kind) continue;
                        var d = s1.Dir;
                        if (!Parallel(d, s2.Dir)) continue;
                        if (DistPointLine(s2.A, s1.A, d) > tol || DistPointLine(s2.B, s1.A, d) > tol) continue;
                        double a0 = 0, a1 = (s1.B - s1.A).Dot(d);
                        double b0 = (s2.A - s1.A).Dot(d), b1 = (s2.B - s1.A).Dot(d);
                        if (b0 > b1) { var t = b0; b0 = b1; b1 = t; }
                        if (b0 > a1 + gap || b1 < a0 - gap) continue;
                        double lo = Math.Min(a0, b0), hi = Math.Max(a1, b1);
                        list[i] = new Seg(s1.A + d * lo, s1.A + d * hi, s1.Kind);
                        list.RemoveAt(j);
                        changed = true; break;
                    }
            }
            return list;
        }

        /// <summary>
        /// 支座识别。kind 为 0(梁)/1(墙)的线参与；双线配对优先，剩余梁线按单线处理。
        /// singleWidth：单线支座的假定宽度（算净跨用），0 = 净跨等于中心距。
        /// </summary>
        public static List<Support> Recognize(List<Seg> segs, double minW, double maxW,
            double gap, bool allowSingle, double singleWidth)
        {
            var cand = segs.Where(s => s.Kind == 0 || s.Kind == 1).ToList();
            var used = new bool[cand.Count];
            var pairs = new List<(int i, int j, double w, double ov)>();
            double wTol = Math.Max(1.0, maxW * 0.02);
            for (int i = 0; i < cand.Count; i++)
                for (int j = i + 1; j < cand.Count; j++)
                {
                    var s1 = cand[i]; var s2 = cand[j];
                    var d = s1.Dir;
                    if (!Parallel(d, s2.Dir)) continue;
                    double w = DistPointLine((s2.A + s2.B) * 0.5, s1.A, d);
                    if (w < minW - wTol || w > maxW + wTol) continue;
                    double a1 = (s1.B - s1.A).Dot(d);
                    double b0 = (s2.A - s1.A).Dot(d), b1 = (s2.B - s1.A).Dot(d);
                    if (b0 > b1) { var t = b0; b0 = b1; b1 = t; }
                    double ov = Math.Min(a1, b1) - Math.Max(0, b0);
                    if (ov < Math.Min(s1.Len, s2.Len) * 0.5 - gap) continue;
                    pairs.Add((i, j, w, ov));
                }
            // 窄间距、长重叠优先：避免一根边线同时配给两侧
            var res = new List<Support>();
            foreach (var p in pairs.OrderBy(p => p.w).ThenByDescending(p => p.ov))
            {
                if (used[p.i] || used[p.j]) continue;
                // 两线之间不能夹着其他同向线（防止跨板误配）
                var s1 = cand[p.i]; var s2 = cand[p.j]; var d = s1.Dir; var n = d.Perp;
                double o2 = (s2.A - s1.A).Dot(n);
                bool blocked = false;
                for (int k = 0; k < cand.Count && !blocked; k++)
                {
                    if (k == p.i || k == p.j || !Parallel(d, cand[k].Dir)) continue;
                    double ok = ((cand[k].A + cand[k].B) * 0.5 - s1.A).Dot(n);
                    if (ok * o2 > 0 && Math.Abs(ok) < Math.Abs(o2) - 1 && Overlap(s1, cand[k]) > 0) blocked = true;
                }
                if (blocked) continue;
                used[p.i] = used[p.j] = true;
                double a1 = (s1.B - s1.A).Dot(d);
                double b0 = (s2.A - s1.A).Dot(d), b1 = (s2.B - s1.A).Dot(d);
                double lo = Math.Min(0, Math.Min(b0, b1)), hi = Math.Max(a1, Math.Max(b0, b1));
                var c = s1.A + n * (o2 * 0.5);
                res.Add(new Support { A = c + d * lo, B = c + d * hi, Width = p.w, Kind = s1.Kind });
            }
            if (allowSingle)
                for (int i = 0; i < cand.Count; i++)
                    if (!used[i])
                        res.Add(new Support { A = cand[i].A, B = cand[i].B, Width = singleWidth, Single = true, Kind = cand[i].Kind });
            // 共线支座合并（同一根梁被柱打断等）
            return MergeSupports(res, Math.Max(gap, maxW));
        }

        static double Overlap(Seg s1, Seg s2)
        {
            var d = s1.Dir;
            double a1 = (s1.B - s1.A).Dot(d);
            double b0 = (s2.A - s1.A).Dot(d), b1 = (s2.B - s1.A).Dot(d);
            if (b0 > b1) { var t = b0; b0 = b1; b1 = t; }
            return Math.Min(a1, b1) - Math.Max(0, b0);
        }

        static List<Support> MergeSupports(List<Support> list, double gap)
        {
            bool changed = true;
            while (changed)
            {
                changed = false;
                for (int i = 0; i < list.Count && !changed; i++)
                    for (int j = i + 1; j < list.Count; j++)
                    {
                        var s1 = list[i]; var s2 = list[j]; var d = s1.Dir;
                        if (s1.Single != s2.Single || !Parallel(d, s2.Dir)) continue;
                        if (Math.Abs(s1.Width - s2.Width) > Math.Max(1, s1.Width * 0.05)) continue;
                        double lt = Math.Max(1, s1.Width * 0.25);
                        if (DistPointLine(s2.A, s1.A, d) > lt || DistPointLine(s2.B, s1.A, d) > lt) continue;
                        double a1 = (s1.B - s1.A).Dot(d);
                        double b0 = (s2.A - s1.A).Dot(d), b1 = (s2.B - s1.A).Dot(d);
                        if (b0 > b1) { var t = b0; b0 = b1; b1 = t; }
                        if (b0 > a1 + gap || b1 < -gap) continue;
                        double lo = Math.Min(0, b0), hi = Math.Max(a1, b1);
                        list[i] = new Support { A = s1.A + d * lo, B = s1.A + d * hi, Width = s1.Width, Single = s1.Single, Kind = s1.Kind };
                        list.RemoveAt(j); changed = true; break;
                    }
            }
            return list;
        }

        /// <summary>射线 p + t·dir 与线段 a-b（两端各外延 ext）的交点参数 t，无交点返回 +∞。</summary>
        public static double RayHit(V2 p, V2 dir, V2 a, V2 b, double ext)
        {
            var e = (b - a).Unit;
            a = a - e * ext; b = b + e * ext;
            var s = b - a;
            double den = dir.Cross(s);
            if (Math.Abs(den) < 1e-12) return double.PositiveInfinity;
            var ap = a - p;
            double t = ap.Cross(s) / den;
            double u = ap.Cross(dir) / den;
            return (t > 1e-6 && u >= 0 && u <= 1) ? t : double.PositiveInfinity;
        }

        /// <summary>离点最近的支座（距离 ≤ pickTol + 半宽）。</summary>
        public static Support Nearest(List<Support> sups, V2 p, double pickTol)
        {
            Support best = null; double bd = double.MaxValue;
            foreach (var s in sups)
            {
                double t = (p - s.A).Dot(s.Dir);
                if (t < -pickTol || t > s.Len + pickTol) continue;
                double d = DistPointLine(p, s.A, s.Dir) - s.Width / 2;
                if (d < 0) d = 0;
                if (d < bd && d <= pickTol) { bd = d; best = s; }
            }
            return best;
        }

        /// <summary>
        /// 求支座 sup 在点 p（中线上的投影）处，side=+1/-1 法向一侧的板跨。
        /// gap：端点外延容差（角部缺口）；maxSpan：搜索上限；
        /// edges：悬挑板/板边线，未命中支座时用于判悬挑。
        /// </summary>
        public static SideSpan Span(List<Support> sups, Support sup, V2 p, int side,
            double gap, double maxSpan, List<Seg> edges)
        {
            var r = new SideSpan();
            var o = sup.A + sup.Dir * (p - sup.A).Dot(sup.Dir);
            var dir = sup.N * side;
            double best = double.PositiveInfinity; Support hit = null;
            foreach (var s in sups)
            {
                if (ReferenceEquals(s, sup)) continue;
                if (!Parallel(s.Dir, sup.Dir)) continue;   // 只认近似平行的对边支座
                double t = RayHit(o, dir, s.A, s.B, gap + s.Width);
                if (t < best && t > sup.Width / 2 + 1e-6) { best = t; hit = s; }
            }
            // 射线若先穿过一根垂直支座（板被正交支座截断），说明拾取点在区格外，不做处理
            if (hit != null && best <= maxSpan)
            {
                r.Found = true; r.Other = hit;
                r.Center = best;
                r.Net = best - sup.Width / 2 - hit.Width / 2;
                return r;
            }
            if (edges != null)
            {
                double be = double.PositiveInfinity;
                foreach (var e in edges)
                {
                    double t = RayHit(o, dir, e.A, e.B, gap);
                    if (t < be) be = t;
                }
                if (be <= maxSpan)
                {
                    r.Cantilever = true;
                    r.Center = be; r.Net = be - sup.Width / 2;
                }
            }
            return r;
        }

        /// <summary>向上取整到模数。</summary>
        public static double RoundUp(double v, double mod)
        {
            if (mod <= 0) return Math.Ceiling(v);
            return Math.Ceiling(v / mod - 1e-9) * mod;
        }
    }
}
