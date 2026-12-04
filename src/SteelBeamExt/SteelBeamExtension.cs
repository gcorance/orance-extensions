// ============================================================================
//  SteelBeamExt —— 钢梁绘制（AutoCAD Duotab .dtx 扩展）v1.1
//
//  移植来源（几何逐字对齐）：
//    · orancetools2026.lsp GC@FF#F1~F4 / FH1~FH4 —— 8 种双线钢梁
//        F1 两端刚接(直)  F2 一端刚接(直)  F3 两端铰接(直)  F4 悬挑(直)
//        FH1 两端刚接(弧) FH2 一端刚接(弧) FH3 两端铰接(弧) FH4 悬挑(弧)
//        双线才有"梁宽"：刚接端画实心三角(s=250/350/宽+100)，铰接端画铰符号，
//        翼缘线宽 3，主梁 → S-通用-钢主梁-虚线，次梁 → S-通用-钢次梁-虚线，
//        辅助线 → S-通用-临时1；可选梁编号文字 → S-钢梁-文字。
//    · 弧梁单线ff1(FF FG FJ)241030.lsp —— 8 种单线钢梁
//        FF1 主梁直  FF2 主梁直B  FF3 次梁直  FF4 主梁弧(弦向近似)
//        FG1 主梁弧  FG2 主梁直C  FG3 主梁弧B  FJ1 次梁弧
//        单线无梁宽，尺寸 = 比例系数（a=2S、h1=0.8S、h2=3S，S 默认 100），
//        主梁 → S-通用-钢主梁-实线，次梁 → S-通用-钢次梁-实线。
//
//  交互：
//    · Duotab「扩展管理 → 钢梁绘制 → 设置页」：16 种梁各设快捷命令
//      （出厂 DD1~DD16，避开原 FF* 命令）、双线梁宽、梁编号及显示开关。
//    · 画梁过程按 S：双线弹「梁宽选项」（预设 125~400 + 手填），
//      单线弹「出图比例」（对应原 LSP 的 [改比例(S)]）。确定即生效并记住。
//    · 连续绘制：起点 →（弧梁加弧中点）→ 终点 → 自动问下一条；回车/Esc 结束。
//
//  打包：python pack_dtx.py  →  SteelBeam.dtx  →  Duotab/extensions/
// ============================================================================

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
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
using Application = Autodesk.AutoCAD.ApplicationServices.Application;
using Exception = System.Exception;
using MessageBox = System.Windows.MessageBox;
using Path = System.IO.Path;
using Point2d = Autodesk.AutoCAD.Geometry.Point2d;
using Point3d = Autodesk.AutoCAD.Geometry.Point3d;

namespace SteelBeamExt
{
    // ========================================================================
    //  日志：%TEMP%\SteelBeamExt_trace.log（即写即刷）
    // ========================================================================
    internal static class Trace
    {
        private static readonly string LogPath =
            Path.Combine(Path.GetTempPath(), "SteelBeamExt_trace.log");

        public static void Log(string msg)
        {
            try
            {
                File.AppendAllText(LogPath,
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "  " + msg + Environment.NewLine,
                    Encoding.UTF8);
            }
            catch { }
        }
    }

    // ========================================================================
    //  数据模型
    // ========================================================================
    [DataContract]
    public class BeamType
    {
        /// <summary>稳定标识：DL_F1..DL_F4（直梁）/ DL_H1..DL_H4（弧梁），改快捷键不影响。</summary>
        [DataMember] public string Key { get; set; } = "";
        /// <summary>设置页显示名：两端刚接 / 一端刚接 / 两端铰接 / 刚接悬挑 / 弧梁@两端刚接 ...</summary>
        [DataMember] public string Name { get; set; } = "";
        /// <summary>CAD 快捷命令（命令名即该字符串），出厂 DD1~DD4 / DH1~DH4。</summary>
        [DataMember] public string Alias { get; set; } = "";
        /// <summary>true = 弧梁（3 点：起点、弧中点、终点）。</summary>
        [DataMember] public bool IsArc { get; set; }
        /// <summary>true = 双线（有梁宽、端部刚接/铰接符号），false = 单线（按比例系数出线）。</summary>
        [DataMember] public bool DoubleLine { get; set; } = true;
    }

    [DataContract]
    public class ExtensionSettings
    {
        /// <summary>出图比例系数（单线专用，对应原 LSP 的 scalFactor，默认 100）。</summary>
        [DataMember] public double Scale { get; set; } = 100;
        /// <summary>梁宽（图面单位，双线统一设置；对应 GC@FF#F* 的 ff1_kd）。</summary>
        [DataMember] public double BeamWidth { get; set; } = 150;
        /// <summary>是否显示梁编号（统一设置，对应 ff1_bhxs）。</summary>
        [DataMember] public bool ShowNumber { get; set; }
        /// <summary>梁编号文字（统一设置，对应 ff1_lbh）。</summary>
        [DataMember] public string NumberText { get; set; } = "GL1";
        /// <summary>是否画辅助线（S-通用-临时1，不打印；原 LSP 行为）。</summary>
        [DataMember] public bool DrawAxisLine { get; set; } = true;
        [DataMember] public List<BeamType> Types { get; set; } = DefaultTypes();

        public static string DefaultPath
        {
            get
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "SteelBeamExt");
                Directory.CreateDirectory(dir);
                return Path.Combine(dir, "settings.json");
            }
        }

        public const string LayerMainDash = "S-通用-钢主梁-虚线";   // 双线主梁
        public const string LayerSubDash = "S-通用-钢次梁-虚线";    // 双线次梁
        public const string LayerMain = "S-通用-钢主梁-实线";       // 单线主梁
        public const string LayerSub = "S-通用-钢次梁-实线";        // 单线次梁
        public const string LayerTemp = "S-通用-临时1";
        public const string LayerText = "S-钢梁-文字";

        /// <summary>8 种梁：直梁 4 + 弧梁 4，每种可切换单线/双线。</summary>
        public static List<BeamType> DefaultTypes()
        {
            var L = new List<BeamType>();
            // ---- 直梁（快捷键 DD1~DD4）----
            L.Add(new BeamType { Key = "DL_F1", Name = "两端刚接", Alias = "DD1", IsArc = false });
            L.Add(new BeamType { Key = "DL_F2", Name = "一端刚接", Alias = "DD2", IsArc = false });
            L.Add(new BeamType { Key = "DL_F3", Name = "两端铰接", Alias = "DD3", IsArc = false });
            L.Add(new BeamType { Key = "DL_F4", Name = "刚接悬挑", Alias = "DD4", IsArc = false });
            // ---- 弧梁（快捷键 DH1~DH4）----
            L.Add(new BeamType { Key = "DL_H1", Name = "弧梁@两端刚接", Alias = "DH1", IsArc = true });
            L.Add(new BeamType { Key = "DL_H2", Name = "弧梁@一端刚接", Alias = "DH2", IsArc = true });
            L.Add(new BeamType { Key = "DL_H3", Name = "弧梁@两端铰接", Alias = "DH3", IsArc = true });
            L.Add(new BeamType { Key = "DL_H4", Name = "弧梁@刚接悬挑", Alias = "DH4", IsArc = true });
            return L;
        }

        /// <summary>命令名规范化：去空格 / 去前导 C: / 只留字母数字下划线 / 大写 / 不能以数字开头。</summary>
        public static string NormalizeAlias(string s, string fallback)
        {
            if (string.IsNullOrWhiteSpace(s)) return fallback;
            s = s.Trim();
            if (s.StartsWith("C:", StringComparison.OrdinalIgnoreCase)) s = s.Substring(2);
            var sb = new StringBuilder();
            foreach (char c in s)
                if (char.IsLetterOrDigit(c) || c == '_') sb.Append(c);
            string r = sb.ToString().ToUpperInvariant();
            if (r.Length == 0) return fallback;
            if (char.IsDigit(r[0])) r = "B" + r;
            return r.Length > 30 ? r.Substring(0, 30) : r;
        }

        /// <summary>表内别名去重（同名的自动加序号），保证每个梁类型都有自己的命令。</summary>
        public static void NormalizeAliases(List<BeamType> types)
        {
            if (types == null) return;
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < types.Count; i++)
            {
                var t = types[i];
                if (t == null) continue;
                string baseAlias = NormalizeAlias(t.Alias, "BEAM" + (i + 1));
                string a = baseAlias;
                int n = 2;
                while (!used.Add(a)) a = baseAlias + (n++);
                t.Alias = a;
            }
        }

        public static ExtensionSettings Load(string path)
        {
            ExtensionSettings s = null;
            if (File.Exists(path))
            {
                try
                {
                    using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(File.ReadAllText(path))))
                        s = (ExtensionSettings)new DataContractJsonSerializer(typeof(ExtensionSettings)).ReadObject(ms);
                }
                catch { s = null; }   // 坏配置绝不崩扩展
            }
            if (s == null) s = new ExtensionSettings();
            if (s.Scale <= 0) s.Scale = 100;
            if (s.BeamWidth <= 0) s.BeamWidth = 150;
            if (string.IsNullOrWhiteSpace(s.NumberText)) s.NumberText = "GL1";
            // 旧版配置（v1.0 的 4 类型 / v1.1 的 16 类型）整体替换为 v1.2 的 8 类型默认表
            if (s.Types == null || s.Types.Count != 8 || s.Types.Any(t => t == null || string.IsNullOrEmpty(t.Key)))
            {
                var def = new ExtensionSettings();
                s.Types = def.Types;
                s.BeamWidth = def.BeamWidth;
            }
            foreach (var t in s.Types)
                if (string.IsNullOrWhiteSpace(t.Name)) t.Name = t.Key;
            NormalizeAliases(s.Types);
            return s;
        }

        public void Save(string path)
        {
            if (Types == null || Types.Count == 0) Types = DefaultTypes();
            NormalizeAliases(Types);
            using (var ms = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(ExtensionSettings)).WriteObject(ms, this);
                File.WriteAllText(path, Encoding.UTF8.GetString(ms.ToArray()));
            }
        }
    }

    // ========================================================================
    //  几何：真实圆弧（三点定圆）+ 弦距取点（对齐 curve:3pt+chord2pt）+ bulge
    // ========================================================================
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

        /// <summary>弧上某点（弧距 d0）沿走向 ±dir 弦距 c 处的点（半中心角 = 2·asin(c/2r)，同原 LSP acos 恒等式）。</summary>
        public Point3d PointAtChord(double d0, int dir, double chord, double z)
        {
            double c = Math.Min(chord, 2 * Radius * 0.999);
            double half = 2 * Math.Asin(Math.Max(0, c / (2 * Radius)));   // 中心角
            return PointAt(d0 + dir * Radius * half, z);
        }

        /// <summary>弧上一点的向心（内法线）单位向量 —— 对齐 curve:point-secondangle。</summary>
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
            if (Math.Abs(d) < 1e-9) return false;                       // 共线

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

            // 若该走向不经过中点，则反向（大弧/小弧纠偏）
            if (Norm(am - a0, sign) > sweep)
            {
                sign = -sign;
                sweep = Norm(ab - a0, sign);
            }

            arc = new ArcRef { Center = c, Radius = r, StartAngle = a0, Sign = sign, Sweep = sweep };
            return true;
        }
    }

    /// <summary>多段线的顶点：位置 + 该点起的凸度 + 该点起的起/终点宽度。</summary>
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

    internal static class GeomUtil
    {
        /// <summary>过 a→m→c 三点的圆弧段凸度（PLINE A S m 等价）；共线返回 0。</summary>
        public static double Bulge3pt(Point3d a, Point3d m, Point3d c)
        {
            ArcRef arc;
            if (!ArcRef.TryCreate(a, m, c, out arc)) return 0;
            double sweep = arc.AngleAt(arc.Length) - arc.AngleAt(0);
            return Math.Tan(sweep / 4.0);
        }

        /// <summary>m:fix-angle-05pi：把角度折进 (-0.75π, 0.5π]。</summary>
        public static double FixAngle(double a)
        {
            while (a > Math.PI / 2) a -= Math.PI;
            while (a < -0.75 * Math.PI) a += Math.PI;
            return a;
        }
    }

    // ========================================================================
    //  绘制引擎
    // ========================================================================
    internal static class BeamDrawer
    {
        /// <summary>当前这次命令的上下文（S 关键字改的就是它）。</summary>
        internal sealed class Ctx
        {
            public BeamType T;
            public ExtensionSettings S;
            public string SettingsPath;
            public Editor Ed;
            public int Count;
            public bool SettingsDirty;

            public void HandleKeyword(string kw)
            {
                if (string.Equals(kw, "S", StringComparison.OrdinalIgnoreCase))
                {
                    if (T.DoubleLine) EditWidth(); else EditScale();
                }
            }

            /// <summary>S（双线）：弹出「梁宽选项」窗口，确定即生效并记住（梁宽是全局统一设置）。</summary>
            private void EditWidth()
            {
                try
                {
                    var win = new BeamWidthWindow(S, T.Name);
                    bool? ok = null;
                    try { ok = Application.ShowModalWindow(win); }
                    catch { ok = win.ShowDialog(); }
                    if (ok != true) return;

                    if (win.BeamWidth > 0) S.BeamWidth = win.BeamWidth;
                    SettingsDirty = true;
                    Persist();
                    Ed.WriteMessage(string.Format("\n梁宽（全局）：{0:0.##}。", S.BeamWidth));
                }
                catch (Exception ex) { Trace.Log("EditWidth: " + ex); }
            }

            /// <summary>S（单线）：改出图比例（对应原 LSP 的 [改比例(S)]）。</summary>
            private void EditScale()
            {
                try
                {
                    var win = new ScaleWindow(S.Scale);
                    bool? ok = null;
                    try { ok = Application.ShowModalWindow(win); }
                    catch { ok = win.ShowDialog(); }
                    if (ok != true || win.Scale <= 0) return;

                    S.Scale = win.Scale;
                    SettingsDirty = true;
                    Persist();
                    Ed.WriteMessage(string.Format("\n出图比例系数 S = {0:0.##}（a=2S，h1=0.8S，h2=3S）。", S.Scale));
                }
                catch (Exception ex) { Trace.Log("EditScale: " + ex); }
            }

            private void Persist()
            {
                try { S.Save(SettingsPath); }
                catch (Exception ex) { Trace.Log("Persist: " + ex.Message); }
            }
        }

        public static void Run(BeamType t, ExtensionSettings s, string settingsPath)
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) { MessageBox.Show("没有活动文档。", "钢梁绘制"); return; }

            var ctx = new Ctx { T = t, S = s, SettingsPath = settingsPath, Ed = doc.Editor };
            Editor ed = doc.Editor;

            string kw = t.DoubleLine ? "梁宽(S)" : "改比例(S)";
            ed.WriteMessage(t.DoubleLine
                ? string.Format("\n【{0}】双线，梁宽 {1:0.##}。", t.Name, s.BeamWidth)
                : string.Format("\n【{0}】单线，比例系数 S = {1:0.##}。", t.Name, s.Scale));

            while (true)
            {
                Point3d p1;
                string head = ctx.Count == 0 ? "指定" + t.Name + "起点" : "指定下一条梁起点";
                string tail = ctx.Count == 0 ? "" : "（回车结束）";
                string msg = string.Format("\n{0}[{1}]{2}: ", head, kw, tail);

                if (AskPoint(ed, ctx, msg, ctx.Count > 0, null, out p1) != AskResult.Ok) break;

                Point3d pm = Point3d.Origin;
                bool hasMid = false;
                if (t.IsArc)
                {
                    string mmsg = string.Format("\n指定弧中点[{0}] <{1:0.##}, {2:0.##}>: ", kw, p1.X, p1.Y);
                    if (AskPoint(ed, ctx, mmsg, false, p1, out pm) != AskResult.Ok) break;
                    hasMid = true;
                }

                Point3d p6;
                string emsg = string.Format("\n指定梁终点[{0}]: ", kw);
                if (AskPoint(ed, ctx, emsg, false, hasMid ? (Point3d?)pm : p1, out p6) != AskResult.Ok) break;

                try
                {
                    if (DrawOne(doc, ctx, p1, hasMid ? (Point3d?)pm : (Point3d?)null, p6))
                        ctx.Count++;
                }
                catch (Exception ex)
                {
                    Trace.Log("DrawOne: " + ex);
                    ed.WriteMessage("\n绘制失败：" + ex.Message);
                }
            }

            if (ctx.Count > 0) ed.WriteMessage(string.Format("\n共绘制 {0} 条梁。", ctx.Count));
        }

        private enum AskResult { Ok, End }

        private static AskResult AskPoint(Editor ed, Ctx ctx, string msg, bool allowNone, Point3d? basePt, out Point3d pt)
        {
            pt = Point3d.Origin;
            while (true)
            {
                var o = new PromptPointOptions(msg) { AllowNone = allowNone };
                if (basePt.HasValue) { o.UseBasePoint = true; o.BasePoint = basePt.Value; }
                o.Keywords.Add("S", "S", ctx.T.DoubleLine ? "梁宽(S)" : "改比例(S)");

                PromptPointResult r;
                try { r = ed.GetPoint(o); }
                catch (Exception ex) { Trace.Log("GetPoint: " + ex + "\nmsg=" + msg); return AskResult.End; }

                switch (r.Status)
                {
                    case PromptStatus.OK:
                        pt = r.Value;
                        return AskResult.Ok;
                    case PromptStatus.Keyword:
                        ctx.HandleKeyword(r.StringResult);
                        continue;                     // 改完继续原来的提示
                    default:
                        return AskResult.End;         // 回车 / 右键 / Esc
                }
            }
        }

        // ---------------- 主入口：按 单/双线 × 类型 分发 ----------------
        private static bool DrawOne(Document doc, Ctx ctx, Point3d p1, Point3d? pm, Point3d p6)
        {
            BeamType t = ctx.T;
            ExtensionSettings s = ctx.S;
            double w = Math.Max(1e-6, s.BeamWidth);

            DrawResult r;
            if (t.DoubleLine)
            {
                switch (t.Key ?? "")
                {
                    case "DL_F1": r = DoubleRigid(doc, ctx, p1, p6, p1, null, w, w, RigidEnd.Both); break;
                    case "DL_F2": r = DoubleRigid(doc, ctx, p1, p6, p1, null, w, w, RigidEnd.StartOnly); break;
                    case "DL_F3": r = DoublePinned(doc, ctx, p1, p6, p1, null, w); break;
                    case "DL_F4": r = DoubleRigid(doc, ctx, p1, p6, p1, null, w, w, RigidEnd.Cantilever); break;
                    case "DL_H1": r = DoubleRigidArc(doc, ctx, p1, pm, p6, w, RigidEnd.Both); break;
                    case "DL_H2": r = DoubleRigidArc(doc, ctx, p1, pm, p6, w, RigidEnd.StartOnly); break;
                    case "DL_H3": r = DoublePinnedArc(doc, ctx, p1, pm, p6, w); break;
                    case "DL_H4": r = DoubleRigidArc(doc, ctx, p1, pm, p6, w, RigidEnd.Cantilever); break;
                    default:
                        ctx.Ed.WriteMessage("\n未知双线类型：" + t.Key);
                        return false;
                }
            }
            else
            {
                // 单线口径（弧梁单线ff1 LSP，用户映射）：
                // 0 两端刚接直=FF1、1 一端刚接直=FF2、2 两端铰接直=FF3、3 刚接悬挑直=FG2（画到梁端）
                // 4 两端刚接弧=FG3（两端回扩）、5 一端刚接弧=FG1、6 两端铰接弧=FJ1、
                // 7 刚接悬挑弧=FG1 变体：梁线末端延长到辅助线位置（画到 p6）
                int idx = s.Types.IndexOf(t);
                switch (idx)
                {
                    case 0: r = SingleFF1(doc, ctx, p1, p6); break;
                    case 1: r = SingleFF2(doc, ctx, p1, p6); break;
                    case 2: r = SingleFF3(doc, ctx, p1, p6); break;
                    case 3: r = SingleFG2(doc, ctx, p1, p6); break;
                    case 4: r = SingleFG3(doc, ctx, p1, pm, p6); break;
                    case 5: r = SingleFG1(doc, ctx, p1, pm, p6); break;
                    case 6: r = SingleFJ1(doc, ctx, p1, pm, p6); break;
                    case 7: r = SingleDH4(doc, ctx, p1, pm, p6); break;
                    default:
                        ctx.Ed.WriteMessage("\n未知单线类型索引：" + idx);
                        return false;
                }
            }

            if (r == null) return false;

            if (t.DoubleLine && s.ShowNumber && !string.IsNullOrWhiteSpace(s.NumberText))
                DrawBeamNumber(doc, ctx, p1, pm, p6, r.IsArc, w / 2.0, s.NumberText);

            ctx.Ed.WriteMessage(t.DoubleLine
                ? string.Format("\n{0} 已绘制，梁宽 {1:0.##}。", t.Name, w)
                : string.Format("\n{0} 已绘制（单线，S={1:0.##}）。", t.Name, s.Scale));
            return true;
        }

        private enum RigidEnd { Both, StartOnly, Cantilever }

        private sealed class DrawResult { public bool IsArc; }

        // ---------------- 双线公共参数（GC@FF#F* 口径） ----------------
        /// <summary>刚接符号端头大小：≤200→250，≤300→350，否则 宽+100。</summary>
        private static double RigidSym(double w) { return w <= 200 ? 250 : w <= 300 ? 350 : w + 100; }
        /// <summary>铰接符号大小：≤130→180，≤180→230，≤250→330，否则 宽+80。</summary>
        private static double PinSym(double w) { return w <= 130 ? 180 : w <= 180 ? 230 : w <= 250 ? 330 : w + 80; }

        // ---------------- 双线直梁 ----------------
        private static DrawResult DoubleRigid(Document doc, Ctx ctx, Point3d p1, Point3d p6,
                                              Point3d pmIgnore, Point3d? pm, double w, double wUsed, RigidEnd ends)
        {
            double s = RigidSym(wUsed);
            double a = 100, b = 0.866 * s, h1 = w / 2;

            Vector3d dir = (p6 - p1).GetNormal();
            double ang = Math.Atan2(dir.Y, dir.X);
            Vector3d a1 = PerpCCW(dir), a2 = -a1;

            Point3d p2 = p1 + dir * a;
            Point3d p3 = p2 + dir * b;
            Point3d p5 = p6 - dir * a;
            Point3d p4 = p5 - dir * b;
            Point3d p7 = p2 + a1 * h1, p8 = p5 + a1 * h1;
            Point3d p9 = p2 + a2 * h1, p10 = p5 + a2 * h1;

            var verts = new List<PolyVertex>();
            if (ends == RigidEnd.Both)
            {
                // GC@FF#FF1：两端刚接，11 顶点
                verts.Add(new PolyVertex(p2, s, 0));
                verts.Add(new PolyVertex(p3, 3, 3));
                verts.Add(new PolyVertex(p2, 3, 3));
                verts.Add(new PolyVertex(p7, 3, 3));
                verts.Add(new PolyVertex(p8, 3, 3));
                verts.Add(new PolyVertex(p5, s, 0));
                verts.Add(new PolyVertex(p4, 3, 3));
                verts.Add(new PolyVertex(p5, 3, 3));
                verts.Add(new PolyVertex(p10, 3, 3));
                verts.Add(new PolyVertex(p9, 3, 3));
                verts.Add(new PolyVertex(p2, 3, 3));
            }
            else if (ends == RigidEnd.StartOnly)
            {
                // GC@FF#FF2：一端刚接一端铰接，11 顶点
                double j3 = PinSym(wUsed), j2 = 0.866 * j3, j33 = j3 / 2;
                double BL = w / s + 0.25;
                if (w > s) { s = w; b = 200 * BL; j2 = 175 * BL; j3 = w; }
                p3 = p2 + dir * b;
                p5 = p6 - dir * j2;
                p8 = p5 + a1 * h1; p10 = p5 + a2 * h1;
                Point3d p51 = p5 + a1 * j33, p52 = p5 + a2 * j33;

                verts.Add(new PolyVertex(p2, s, 0));
                verts.Add(new PolyVertex(p3, 3, 3));
                verts.Add(new PolyVertex(p2, 3, 3));
                verts.Add(new PolyVertex(p7, 3, 3));
                verts.Add(new PolyVertex(p8, 3, 3));
                verts.Add(new PolyVertex(p52, 3, 3));
                verts.Add(new PolyVertex(p6, 3, 3));
                verts.Add(new PolyVertex(p51, 3, 3));
                verts.Add(new PolyVertex(p10, 3, 3));
                verts.Add(new PolyVertex(p9, 3, 3));
                verts.Add(new PolyVertex(p2, 3, 3));
            }
            else
            {
                // GC@FF#FF4：悬挑（翼缘通到梁端），8 顶点
                p8 = p6 + a1 * h1; p10 = p6 + a2 * h1;
                verts.Add(new PolyVertex(p2, s, 0));
                verts.Add(new PolyVertex(p3, 3, 3));
                verts.Add(new PolyVertex(p2, 3, 3));
                verts.Add(new PolyVertex(p7, 3, 3));
                verts.Add(new PolyVertex(p8, 3, 3));
                verts.Add(new PolyVertex(p10, 3, 3));
                verts.Add(new PolyVertex(p9, 3, 3));
                verts.Add(new PolyVertex(p2, 3, 3));
            }

            // 辅助线 + 主线
            CommitTemp(doc, ctx, p1, p6, null);
            CommitPoly(doc, ctx, verts, MainLayerOf(ctx.T), 3, 1.5);
            return new DrawResult { IsArc = false };
        }

        // ---------------- 双线直梁·两端铰接（GC@FF#FF3） ----------------
        private static DrawResult DoublePinned(Document doc, Ctx ctx, Point3d p1, Point3d p6,
                                               Point3d pmIgnore, Point3d? pm, double w)
        {
            double s = PinSym(w);
            double a = 0.866 * s, h1 = w / 2, s1 = s / 2;

            Vector3d dir = (p6 - p1).GetNormal();
            Vector3d a1 = PerpCCW(dir), a2 = -a1;

            Point3d p2 = p1 + dir * a;
            Point3d p5 = p6 - dir * a;
            Point3d p21 = p2 + a1 * s1, p22 = p2 + a2 * s1;
            Point3d p51 = p5 + a1 * s1, p52 = p5 + a2 * s1;
            Point3d p7 = p2 + a1 * h1, p8 = p5 + a1 * h1;
            Point3d p9 = p2 + a2 * h1, p10 = p5 + a2 * h1;

            // 12 顶点，常数宽度 3
            var verts = new List<PolyVertex>
            {
                new PolyVertex(p7), new PolyVertex(p21), new PolyVertex(p1), new PolyVertex(p22),
                new PolyVertex(p7), new PolyVertex(p8), new PolyVertex(p51), new PolyVertex(p6),
                new PolyVertex(p52), new PolyVertex(p8), new PolyVertex(p10), new PolyVertex(p9),
            };

            CommitTemp(doc, ctx, p1, p6, null);
            CommitPoly(doc, ctx, verts, ExtensionSettings.LayerSubDash, 3, 1.5);
            return new DrawResult { IsArc = false };
        }

        // ---------------- 双线弧梁（刚接/悬挑端组合） ----------------
        private static DrawResult DoubleRigidArc(Document doc, Ctx ctx, Point3d p1, Point3d? pm, Point3d p6,
                                                 double w, RigidEnd ends)
        {
            if (!pm.HasValue) return null;
            ArcRef arc;
            if (!ArcRef.TryCreate(p1, pm.Value, p6, out arc)) return null;
            double L = arc.Length;

            double s = RigidSym(w);
            double a = 100, b = 0.866 * s, h1 = w / 2;

            // 弦距取点（对齐 curve:3pt+chord2pt）
            Point3d p2 = arc.PointAtChord(0, +1, a, p1.Z);
            Point3d p3 = arc.PointAtChord(0, +1, a + b, p1.Z);
            double d2 = ChordToArc(arc, a), d3 = ChordToArc(arc, a + b);

            Point3d p5, p4; double d5;
            double j3 = 0, j2 = 0, j33 = 0;
            if (ends == RigidEnd.StartOnly)
            {
                j3 = PinSym(w); j2 = 0.866 * j3; j33 = j3 / 2;
                double BL = w / s + 0.25;
                if (w > s) { s = w; b = 200 * BL; j2 = 175 * BL; j3 = w; }
                p5 = arc.PointAtChord(L, -1, j2, p1.Z);
                p4 = p5; d5 = ChordToArcBack(arc, j2);
                p3 = arc.PointAtChord(0, +1, 100 + b, p1.Z);
                d3 = ChordToArc(arc, 100 + b);
                p2 = arc.PointAtChord(0, +1, 100, p1.Z);
                d2 = ChordToArc(arc, 100);
            }
            else
            {
                p5 = arc.PointAtChord(L, -1, a, p1.Z);
                p4 = arc.PointAtChord(L, -1, a + b, p1.Z);
                d5 = ChordToArcBack(arc, a);
            }

            Vector3d inw2 = arc.InwardAt(p2);          // curve:point-secondangle：向心方向
            Vector3d inw5 = arc.InwardAt(p5);
            Vector3d inw6 = arc.InwardAt(p6);

            Point3d p7 = p2 + inw2 * h1;
            Point3d p9 = p2 - inw2 * h1;
            double bulgeA = GeomUtil.Bulge3pt(p2, pm.Value, p5);     // pt7→pt8 段
            double bulgeB = GeomUtil.Bulge3pt(p5, pm.Value, p2);     // pt10→pt9 段

            var verts = new List<PolyVertex>();
            if (ends == RigidEnd.Both)
            {
                Point3d p8 = p5 + inw5 * h1, p10 = p5 - inw5 * h1;
                verts.Add(new PolyVertex(p2, s, 0));
                verts.Add(new PolyVertex(p3, 3, 3));
                verts.Add(new PolyVertex(p2, 3, 3));
                verts.Add(new PolyVertex(p7, 3, 3, bulgeA));
                verts.Add(new PolyVertex(p8, 3, 3));
                verts.Add(new PolyVertex(p5, s, 0));
                verts.Add(new PolyVertex(p4, 3, 3));
                verts.Add(new PolyVertex(p5, 3, 3));
                verts.Add(new PolyVertex(p10, 3, 3, bulgeB));
                verts.Add(new PolyVertex(p9, 3, 3));
                verts.Add(new PolyVertex(p2, 3, 3));
            }
            else if (ends == RigidEnd.StartOnly)
            {
                // GC@FF#FFH2：一端刚接一端铰接（铰接在 p6 端）
                Point3d p8 = p5 + inw5 * h1, p10 = p5 - inw5 * h1;
                Point3d p51 = p5 + inw5 * j33, p52 = p5 - inw5 * j33;
                verts.Add(new PolyVertex(p2, s, 0));
                verts.Add(new PolyVertex(p3, 3, 3));
                verts.Add(new PolyVertex(p2, 3, 3));
                verts.Add(new PolyVertex(p7, 3, 3, bulgeA));
                verts.Add(new PolyVertex(p8, 3, 3));
                verts.Add(new PolyVertex(p52, 3, 3));
                verts.Add(new PolyVertex(p6, 3, 3));
                verts.Add(new PolyVertex(p51, 3, 3));
                verts.Add(new PolyVertex(p10, 3, 3, bulgeB));
                verts.Add(new PolyVertex(p9, 3, 3));
                verts.Add(new PolyVertex(p2, 3, 3));
            }
            else
            {
                // GC@FF#FFH4：悬挑弧梁（翼缘通到 p6）
                Point3d p8 = p6 + inw6 * h1, p10 = p6 - inw6 * h1;
                double bulgeA2 = GeomUtil.Bulge3pt(p2, pm.Value, p6);
                double bulgeB2 = GeomUtil.Bulge3pt(p6, pm.Value, p2);
                verts.Add(new PolyVertex(p2, s, 0));
                verts.Add(new PolyVertex(p3, 3, 3));
                verts.Add(new PolyVertex(p2, 3, 3));
                verts.Add(new PolyVertex(p7, 3, 3, bulgeA2));
                verts.Add(new PolyVertex(p8, 3, 3));
                verts.Add(new PolyVertex(p10, 3, 3, bulgeB2));
                verts.Add(new PolyVertex(p9, 3, 3));
                verts.Add(new PolyVertex(p2, 3, 3));
            }

            CommitTemp(doc, ctx, p1, p6, pm);
            CommitPoly(doc, ctx, verts, ExtensionSettings.LayerMainDash, 3, 1.5);
            return new DrawResult { IsArc = true };
        }

        // ---------------- 双线弧梁·两端铰接（GC@FF#FFH3） ----------------
        private static DrawResult DoublePinnedArc(Document doc, Ctx ctx, Point3d p1, Point3d? pm, Point3d p6, double w)
        {
            if (!pm.HasValue) return null;
            ArcRef arc;
            if (!ArcRef.TryCreate(p1, pm.Value, p6, out arc)) return null;
            double L = arc.Length;

            double s = PinSym(w);
            double a = 0.866 * s, h1 = w / 2, s1 = s / 2;

            Point3d p2 = arc.PointAtChord(0, +1, a, p1.Z);
            Point3d p5 = arc.PointAtChord(L, -1, a, p1.Z);
            double d2 = ChordToArc(arc, a), d5 = L - ChordToArcBack(arc, a);

            Vector3d inw2 = arc.InwardAt(p2), inw5 = arc.InwardAt(p5);
            Point3d p7 = p2 + inw2 * h1, p9 = p2 - inw2 * h1;
            Point3d p8 = p5 + inw5 * h1, p10 = p5 - inw5 * h1;
            Point3d p21 = p2 + inw2 * s1, p22 = p2 - inw2 * s1;
            Point3d p51 = p5 + inw5 * s1, p52 = p5 - inw5 * s1;

            double bulgeA = GeomUtil.Bulge3pt(p2, pm.Value, p5);
            double bulgeB = GeomUtil.Bulge3pt(p5, pm.Value, p2);

            var verts = new List<PolyVertex>
            {
                new PolyVertex(p7),                                        // 宽度 0 = 用常数宽（43=3）
                new PolyVertex(p21), new PolyVertex(p1), new PolyVertex(p22),
                new PolyVertex(p7, -1, -1, bulgeA),
                new PolyVertex(p8), new PolyVertex(p51), new PolyVertex(p6),
                new PolyVertex(p52), new PolyVertex(p8),
                new PolyVertex(p10, -1, -1, bulgeB),
                new PolyVertex(p9),
            };

            CommitTemp(doc, ctx, p1, p6, pm);
            CommitPoly(doc, ctx, verts, ExtensionSettings.LayerSubDash, 3, 1.5);
            return new DrawResult { IsArc = true };
        }

        // 弦距 → 弧距换算
        private static double ChordToArc(ArcRef arc, double chord)
        {
            double c = Math.Min(chord, 2 * arc.Radius * 0.999);
            return arc.Radius * 2 * Math.Asin(Math.Max(0, c / (2 * arc.Radius)));
        }

        private static double ChordToArcBack(ArcRef arc, double chord) { return ChordToArc(arc, chord); }

        private static Vector3d PerpCCW(Vector3d dir) { return new Vector3d(-dir.Y, dir.X, 0); }

        private static string MainLayerOf(BeamType t)
        {
            return t.Key == "DL_F3" ? ExtensionSettings.LayerSubDash : ExtensionSettings.LayerMainDash;
        }

        // ---------------- 梁编号文字（双线，对应 entity:make-text+lslayer） ----------------
        private static void DrawBeamNumber(Document doc, Ctx ctx, Point3d p1, Point3d? pm, Point3d p6,
                                           bool isArc, double h1, string text)
        {
            try
            {
                double ang1 = Math.Atan2(p6.Y - p1.Y, p6.X - p1.X);
                Point3d pt0;
                if (isArc && pm.HasValue)
                {
                    ArcRef arc;
                    if (!ArcRef.TryCreate(p1, pm.Value, p6, out arc)) return;
                    pt0 = arc.PointAt(arc.Length / 2, p1.Z);           // curve:midpoint
                }
                else
                {
                    pt0 = p1 + (p6 - p1) * 0.5;
                }
                double angF = GeomUtil.FixAngle(ang1);
                Vector3d perp = new Vector3d(Math.Cos(angF + Math.PI / 2), Math.Sin(angF + Math.PI / 2), 0);
                pt0 = pt0 + perp * (h1 + 200);

                using (doc.LockDocument())
                using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
                {
                    Database db = doc.Database;
                    short c; bool pl;
                    LayerStyleOf(ExtensionSettings.LayerText, out c, out pl);
                    ObjectId lid = EnsureLayer(tr, db, ExtensionSettings.LayerText, c, pl);

                    var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                    var txt = new DBText
                    {
                        TextString = text,
                        Position = pt0,
                        Height = 300,
                        WidthFactor = 0.7,
                        Rotation = angF,
                        LayerId = lid,
                        ColorIndex = 256,
                        Justify = AttachmentPoint.MiddleCenter,
                        AlignmentPoint = pt0
                    };
                    space.AppendEntity(txt);
                    tr.AddNewlyCreatedDBObject(txt, true);
                    tr.Commit();
                }
            }
            catch (Exception ex) { Trace.Log("DrawBeamNumber: " + ex); }
        }

        // ====================================================================
        //  单线（弧梁单线ff1 LSP 口径：a=2S b=2S h1=0.8S h2=3S）
        // ====================================================================
        private static void SingleParams(ExtensionSettings s, out double a, out double b, out double h1, out double h2)
        {
            double sc = Math.Max(1, s.Scale);
            a = 2 * sc; b = 2 * sc; h1 = 0.8 * sc; h2 = 3 * sc;
        }

        /// <summary>单线直梁公共：临时直线 + 主 PLINE。</summary>
        private static DrawResult SingleStraight(Document doc, Ctx ctx, Point3d p1, Point3d p6, List<PolyVertex> verts, string layer)
        {
            CommitTemp(doc, ctx, p1, p6, null);
            CommitPoly(doc, ctx, verts, layer, 0, 1.0);
            return new DrawResult { IsArc = false };
        }

        // FF1 主梁直：pt2 W(h2,h1) pt3 pt4 W(h1,h2) pt5
        private static DrawResult SingleFF1(Document doc, Ctx ctx, Point3d p1, Point3d p6)
        {
            double a, b, h1, h2; SingleParams(ctx.S, out a, out b, out h1, out h2);
            Vector3d dir = (p6 - p1).GetNormal();
            Point3d p2 = p1 + dir * a;
            Point3d p3 = p2 + dir * b;
            Point3d p5 = p6 - dir * a;
            Point3d p4 = p5 - dir * b;
            var verts = new List<PolyVertex>
            {
                new PolyVertex(p2, h2, h1),
                new PolyVertex(p3, h1, h1),
                new PolyVertex(p4, h1, h2),
                new PolyVertex(p5),
            };
            return SingleStraight(doc, ctx, p1, p6, verts, ExtensionSettings.LayerMain);
        }

        // FF2 主梁直B：pt2 W(h2,h1) pt3 pt5
        private static DrawResult SingleFF2(Document doc, Ctx ctx, Point3d p1, Point3d p6)
        {
            double a, b, h1, h2; SingleParams(ctx.S, out a, out b, out h1, out h2);
            Vector3d dir = (p6 - p1).GetNormal();
            Point3d p2 = p1 + dir * a;
            Point3d p3 = p2 + dir * b;
            Point3d p5 = p6 - dir * a;
            var verts = new List<PolyVertex>
            {
                new PolyVertex(p2, h2, h1),
                new PolyVertex(p3, h1, h1),
                new PolyVertex(p5),
            };
            return SingleStraight(doc, ctx, p1, p6, verts, ExtensionSettings.LayerMain);
        }

        // FF3 次梁直：pt2 W(h,h) pt5
        private static DrawResult SingleFF3(Document doc, Ctx ctx, Point3d p1, Point3d p6)
        {
            double a, b, h1, h2; SingleParams(ctx.S, out a, out b, out h1, out h2);
            Vector3d dir = (p6 - p1).GetNormal();
            Point3d p2 = p1 + dir * a;
            Point3d p5 = p6 - dir * a;
            var verts = new List<PolyVertex>
            {
                new PolyVertex(p2, h1, h1),
                new PolyVertex(p5),
            };
            return SingleStraight(doc, ctx, p1, p6, verts, ExtensionSettings.LayerSub);
        }

        // FG2 主梁直C：pt2 W(h2,h1) pt3 pt6
        private static DrawResult SingleFG2(Document doc, Ctx ctx, Point3d p1, Point3d p6)
        {
            double a, b, h1, h2; SingleParams(ctx.S, out a, out b, out h1, out h2);
            Vector3d dir = (p6 - p1).GetNormal();
            Point3d p2 = p1 + dir * a;
            Point3d p3 = p2 + dir * b;
            var verts = new List<PolyVertex>
            {
                new PolyVertex(p2, h2, h1),
                new PolyVertex(p3, h1, h1),
                new PolyVertex(p6),
            };
            return SingleStraight(doc, ctx, p1, p6, verts, ExtensionSettings.LayerMain);
        }

        // FG1 主梁弧：chord 取点 pt2/pt3/pt5，弧 A S pm pt5
        private static DrawResult SingleFG1(Document doc, Ctx ctx, Point3d p1, Point3d? pm, Point3d p6)
        {
            if (!pm.HasValue) return null;
            ArcRef arc;
            if (!ArcRef.TryCreate(p1, pm.Value, p6, out arc)) return null;
            double a, b, h1, h2; SingleParams(ctx.S, out a, out b, out h1, out h2);
            double L = arc.Length;

            Point3d p2 = arc.PointAtChord(0, +1, a, p1.Z);
            Point3d p3 = arc.PointAtChord(ChordToArc(arc, a), +1, a, p1.Z);
            Point3d p5 = arc.PointAtChord(L, -1, a, p1.Z);
            var verts = new List<PolyVertex>
            {
                new PolyVertex(p2, h2, h1),
                new PolyVertex(p3, h1, h1, GeomUtil.Bulge3pt(p3, pm.Value, p5)),
                new PolyVertex(p5),
            };
            CommitTemp(doc, ctx, p1, p6, pm);
            CommitPoly(doc, ctx, verts, ExtensionSettings.LayerMain, 0, 1.0);
            return new DrawResult { IsArc = true };
        }

        // FG3 主梁弧B：弧 A S pm pt4 再 W(h1,h2) pt5
        private static DrawResult SingleFG3(Document doc, Ctx ctx, Point3d p1, Point3d? pm, Point3d p6)
        {
            if (!pm.HasValue) return null;
            ArcRef arc;
            if (!ArcRef.TryCreate(p1, pm.Value, p6, out arc)) return null;
            double a, b, h1, h2; SingleParams(ctx.S, out a, out b, out h1, out h2);
            double L = arc.Length;

            Point3d p2 = arc.PointAtChord(0, +1, a, p1.Z);
            Point3d p3 = arc.PointAtChord(ChordToArc(arc, a), +1, a, p1.Z);
            Point3d p5 = arc.PointAtChord(L, -1, a, p1.Z);
            Point3d p4 = arc.PointAtChord(L - ChordToArcBack(arc, a), -1, a, p1.Z);
            var verts = new List<PolyVertex>
            {
                new PolyVertex(p2, h2, h1),
                new PolyVertex(p3, h1, h1, GeomUtil.Bulge3pt(p3, pm.Value, p4)),
                new PolyVertex(p4, h1, h2),
                new PolyVertex(p5),
            };
            CommitTemp(doc, ctx, p1, p6, pm);
            CommitPoly(doc, ctx, verts, ExtensionSettings.LayerMain, 0, 1.0);
            return new DrawResult { IsArc = true };
        }

        // FJ1 次梁弧：pt2 W(h,h) 弧 A S pm pt5（两端铰接弧·单线）
        private static DrawResult SingleFJ1(Document doc, Ctx ctx, Point3d p1, Point3d? pm, Point3d p6)
        {
            if (!pm.HasValue) return null;
            ArcRef arc;
            if (!ArcRef.TryCreate(p1, pm.Value, p6, out arc)) return null;
            double a, b, h1, h2; SingleParams(ctx.S, out a, out b, out h1, out h2);

            Point3d p2 = arc.PointAtChord(0, +1, a, p1.Z);
            Point3d p5 = arc.PointAtChord(arc.Length, -1, a, p1.Z);
            var verts = new List<PolyVertex>
            {
                new PolyVertex(p2, h1, h1, GeomUtil.Bulge3pt(p2, pm.Value, p5)),
                new PolyVertex(p5),
            };
            CommitTemp(doc, ctx, p1, p6, pm);
            CommitPoly(doc, ctx, verts, ExtensionSettings.LayerSub, 0, 1.0);
            return new DrawResult { IsArc = true };
        }

        // DH4 刚接悬挑弧·单线：FG1 口径 + 梁线末端延长到辅助线位置（画到 p6，终点不回缩）
        private static DrawResult SingleDH4(Document doc, Ctx ctx, Point3d p1, Point3d? pm, Point3d p6)
        {
            if (!pm.HasValue) return null;
            ArcRef arc;
            if (!ArcRef.TryCreate(p1, pm.Value, p6, out arc)) return null;
            double a, b, h1, h2; SingleParams(ctx.S, out a, out b, out h1, out h2);

            Point3d p2 = arc.PointAtChord(0, +1, a, p1.Z);
            Point3d p3 = arc.PointAtChord(ChordToArc(arc, a), +1, a, p1.Z);
            var verts = new List<PolyVertex>
            {
                new PolyVertex(p2, h2, h1),
                new PolyVertex(p3, h1, h1, GeomUtil.Bulge3pt(p3, pm.Value, p6)),
                new PolyVertex(p6),
            };
            CommitTemp(doc, ctx, p1, p6, pm);
            CommitPoly(doc, ctx, verts, ExtensionSettings.LayerMain, 0, 1.0);
            return new DrawResult { IsArc = true };
        }

        // ====================================================================
        //  落图
        // ====================================================================

        /// <summary>辅助线（S-通用-临时1，不打印）：直线或三点弧。</summary>
        private static void CommitTemp(Document doc, Ctx ctx, Point3d p1, Point3d p6, Point3d? pm)
        {
            if (!ctx.S.DrawAxisLine) return;
            using (doc.LockDocument())
            using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
            {
                Database db = doc.Database;
                short c; bool pl;
                LayerStyleOf(ExtensionSettings.LayerTemp, out c, out pl);
                ObjectId lid = EnsureLayer(tr, db, ExtensionSettings.LayerTemp, c, pl);
                var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                Entity e;
                if (pm.HasValue)
                {
                    ArcRef arc;
                    if (ArcRef.TryCreate(p1, pm.Value, p6, out arc))
                    {
                        double sa = arc.Sign > 0 ? arc.StartAngle : arc.StartAngle - arc.Sweep;
                        double ea = arc.Sign > 0 ? arc.StartAngle + arc.Sweep : arc.StartAngle;
                        e = new Arc(arc.Center, arc.Radius, sa, ea);
                    }
                    else e = new Line(p1, p6);
                }
                else e = new Line(p1, p6);
                e.LayerId = lid; e.ColorIndex = 256;
                space.AppendEntity(e);
                tr.AddNewlyCreatedDBObject(e, true);
                tr.Commit();
            }
        }

        /// <summary>
        /// 主 PLINE。顶点宽度语义对齐 DXF：0 = 用常数宽度(43)；非 0 = 显式宽度。
        /// constW>0 时设置 43 常数宽度（FF3/FFH3 的翼缘线宽 3）。
        /// </summary>
        private static void CommitPoly(Document doc, Ctx ctx, List<PolyVertex> verts, string layerName,
                                       double constW, double ltScale)
        {
            if (verts == null || verts.Count < 2) return;
            using (doc.LockDocument())
            using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
            {
                Database db = doc.Database;
                short c; bool pl;
                LayerStyleOf(layerName, out c, out pl);
                ObjectId lid = EnsureLayer(tr, db, layerName, c, pl, layerName.Contains("虚线") ? "DASHED" : null);

                var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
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
                    double sw = Math.Max(0, v.StartW);   // -1 → 0 → 用常数宽度
                    double ew = Math.Max(0, v.EndW);
                    pline.AddVertexAt(i, new Point2d(v.P.X, v.P.Y), v.Bulge, sw, ew);
                }
                space.AppendEntity(pline);
                tr.AddNewlyCreatedDBObject(pline, true);
                tr.Commit();
            }
        }

        // ---------------- 图层 ----------------
        /// <summary>图层配色/打印属性：钢主梁=3号色，钢次梁=4号色，临时层=191且不打印。</summary>
        internal static void LayerStyleOf(string name, out short color, out bool plot)
        {
            plot = true;
            color = 7;
            name = name ?? "";
            if (name.IndexOf("临时", StringComparison.Ordinal) >= 0) { color = 191; plot = false; return; }
            if (name.IndexOf("主梁", StringComparison.Ordinal) >= 0) { color = 3; return; }
            if (name.IndexOf("次梁", StringComparison.Ordinal) >= 0) { color = 4; return; }
        }

        private static ObjectId EnsureLayer(Transaction tr, Database db, string name, short color, bool plot, string linetype = null)
        {
            var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (!lt.Has(name))
            {
                lt.UpgradeOpen();
                using (var ltr = new LayerTableRecord())
                {
                    ltr.Name = name;
                    ltr.Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(
                        Autodesk.AutoCAD.Colors.ColorMethod.ByAci, color);
                    ltr.IsPlottable = plot;
                    ltr.LinetypeObjectId = GetLinetypeId(tr, db, linetype ?? "Continuous");
                    lt.Add(ltr);
                    tr.AddNewlyCreatedDBObject(ltr, true);
                }
            }
            return lt[name];
        }

        private static ObjectId GetLinetypeId(Transaction tr, Database db, string name)
        {
            var lt = (LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForRead);
            return lt.Has(name) ? lt[name] : lt["Continuous"];
        }
    }

    // ========================================================================
    //  画梁过程中按 S 弹出的「梁宽选项」窗口（双线）
    // ========================================================================
    public class BeamWidthWindow : Window
    {
        private readonly ExtensionSettings _settings;
        private readonly string _typeName;
        private TextBox _bwBox;
        private TextBlock _tip;

        public double BeamWidth { get; private set; }

        private static readonly double[] Presets = { 125, 150, 200, 250, 300, 350, 400 };

        public BeamWidthWindow(ExtensionSettings settings, string typeName)
        {
            // 统一主题：自包含主题包（B 打底）+ 宿主字典（A 增强）
            global::DuotabUi.UiKit.MergeTheme(this);
            _settings = settings;
            _typeName = typeName;
            Title = "梁宽选项 - " + typeName;
            Width = 440;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = false;
            Topmost = true;
            Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xF7, 0xF7, 0xF7));
            Content = BuildUi();
            Loaded += (s, e) => { _bwBox.Focus(); _bwBox.SelectAll(); };
        }

        private UIElement BuildUi()
        {
            var root = new StackPanel
            {
                Margin = new Thickness(14),
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xF7, 0xF7, 0xF7))
            };

            root.Children.Add(new TextBlock
            {
                Text = _typeName + "  ·  双线（只有双线有梁宽，梁宽为全局统一设置）",
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 10)
            });

            root.Children.Add(Label("梁宽 (图面单位)"));
            var row1 = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
            _bwBox = new TextBox
            {
                Width = 90,
                Height = 28,
                Text = _settings.BeamWidth.ToString("0.##"),
                VerticalContentAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            };
            row1.Children.Add(_bwBox);
            root.Children.Add(row1);

            var wrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
            foreach (double p in Presets)
            {
                double v = p;
                var b = new Button
                {
                    Content = p.ToString("0"),
                    Width = 52,
                    Height = 28,
                    Margin = new Thickness(0, 0, 6, 6)
                };
                b.Click += (s, e) => { _bwBox.Text = v.ToString("0.##"); _bwBox.SelectAll(); };
                wrap.Children.Add(b);
            }
            root.Children.Add(wrap);

            _tip = new TextBlock
            {
                Foreground = Brushes.Gray,
                Margin = new Thickness(0, 8, 0, 12),
                TextWrapping = TextWrapping.Wrap,
                Text = "刚接符号 s：宽≤200→250，≤300→350，否则宽+100；铰接符号：宽≤130→180，≤180→230，≤250→330，否则宽+80。"
            };
            root.Children.Add(_tip);

            var bar = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            var ok = new Button { Content = "确定", Width = 84, Height = 28, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
            ok.Click += (s, e) => Accept();
            var cancel = new Button { Content = "取消", Width = 84, Height = 28, IsCancel = true };
            cancel.Click += (s, e) => { DialogResult = false; };
            bar.Children.Add(ok);
            bar.Children.Add(cancel);
            root.Children.Add(bar);

            return root;
        }

        private static TextBlock Label(string text)
        {
            return new TextBlock
            {
                Text = text,
                Margin = new Thickness(0, 6, 0, 4),
                Opacity = 0.85,
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x33, 0x33, 0x33))
            };
        }

        private void Accept()
        {
            double bw;
            if (!double.TryParse((_bwBox.Text ?? "").Trim(), out bw) || bw <= 0)
            {
                MessageBox.Show("梁宽必须是大于 0 的数字。", "梁宽选项", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            BeamWidth = bw;
            DialogResult = true;
        }
    }

    // ========================================================================
    //  画梁过程中按 S 弹出的「出图比例」窗口（单线，对应原 LSP 的 改比例）
    // ========================================================================
    public class ScaleWindow : Window
    {
        private readonly double _cur;
        private TextBox _box;

        public double Scale { get; private set; }

        private static readonly double[] Presets = { 50, 100, 150, 200, 250, 300, 500 };

        public ScaleWindow(double current)
        {
            // 统一主题：自包含主题包（B 打底）+ 宿主字典（A 增强）
            global::DuotabUi.UiKit.MergeTheme(this);
            _cur = current;
            Title = "出图比例（单线）";
            Width = 380;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = false;
            Topmost = true;
            Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xF7, 0xF7, 0xF7));

            var root = new StackPanel
            {
                Margin = new Thickness(14),
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xF7, 0xF7, 0xF7))
            };
            root.Children.Add(new TextBlock
            {
                Text = "比例系数 S（a=2S，h1=0.8S，h2=3S）",
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 10)
            });
            _box = new TextBox
            {
                Width = 90, Height = 28,
                Text = _cur.ToString("0.##"),
                VerticalContentAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 8)
            };
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(_box);
            root.Children.Add(row);

            var wrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
            foreach (double p in Presets)
            {
                double v = p;
                var b = new Button { Content = v.ToString("0"), Width = 52, Height = 28, Margin = new Thickness(0, 0, 6, 6) };
                b.Click += (s, e) => { _box.Text = v.ToString("0.##"); _box.SelectAll(); };
                wrap.Children.Add(b);
            }
            root.Children.Add(wrap);

            var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var ok = new Button { Content = "确定", Width = 84, Height = 28, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
            var cancel = new Button { Content = "取消", Width = 84, Height = 28, IsCancel = true };
            ok.Click += (s, e) =>
            {
                double v;
                if (!double.TryParse((_box.Text ?? "").Trim(), out v) || v <= 0)
                {
                    MessageBox.Show("比例必须是大于 0 的数字。", "出图比例", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                Scale = v;
                DialogResult = true;
            };
            cancel.Click += (s, e) => { DialogResult = false; };
            bar.Children.Add(ok); bar.Children.Add(cancel);
            root.Children.Add(bar);

            Content = root;
            Loaded += (s, e) => { _box.Focus(); _box.SelectAll(); };
        }
    }

    // ========================================================================
    //  快捷命令注册：每个梁类型一个别名，改完设置立即重注册
    // ========================================================================
    internal static class BeamCommandRegistry
    {
        private static readonly List<string> _aliases = new List<string>();

        public static void RegisterAll(ExtensionSettings s)
        {
            UnregisterAll();
            if (s == null || s.Types == null) return;
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < s.Types.Count; i++)
            {
                var t = s.Types[i];
                if (t == null) continue;
                string alias = ExtensionSettings.NormalizeAlias(t.Alias, "BEAM" + (i + 1));
                if (!used.Add(alias)) continue;
                int idx = i;
                try
                {
                    try { Utils.RemoveCommand("Duotab", alias); } catch { }
                    // (CommandFlags)0 = Modal：模型空间/布局空间都能用
                    Utils.AddCommand("Duotab", alias, alias, (CommandFlags)0,
                        new CommandCallback(() => SteelBeamClass.RunByIndex(idx)));
                    _aliases.Add(alias);
                }
                catch (Exception ex) { Trace.Log("AddCommand " + alias + " : " + ex); }
            }
        }

        public static void UnregisterAll()
        {
            foreach (string a in _aliases)
            {
                try { Utils.RemoveCommand("Duotab", a); } catch { }
            }
            _aliases.Clear();
        }

        public static string AliasesText()
        {
            return _aliases.Count == 0 ? "（无）" : string.Join(" / ", _aliases);
        }
    }

    // ========================================================================
    //  扩展入口
    // ========================================================================
    public class SteelBeamClass : IDTExtension, INotifyPropertyChanged
    {
        private ExtensionSettings _settings;
        private readonly string _settingsPath = ExtensionSettings.DefaultPath;

        public const string InternalCommand = "Duotab_SteelBeam";

        // ---------------- IDTExtension 元数据 ----------------
        public string Guid => "3F7C2B91-6A4D-4E28-9B57-C1A0D3E8F624";
        public Version LimitedVersion => new Version("4.0.0.0");
        public Version Version => new Version("1.2.2.0");
        public string Name => "钢梁绘制";
        public string Description =>
            "钢梁快速绘制：8 种梁型（两端刚接 / 一端刚接 / 两端铰接 / 刚接悬挑 × 直梁 DD1~DD4 / 弧梁 DH1~DH4），"
          + "每种可切换单线/双线（双线按 orancetools GC@FF#F1~F4/FH1~FH4，单线按弧梁单线ff1 LSP 的 FF/FG/FJ 口径）。"
          + "比例系数、梁宽、编号为全局统一设置；点击扩展图标直接打开设置页；画梁中按 S 弹出梁宽/比例选项；连续绘制，弧梁三点。";
        public string Author => "OranceTools 移植";
        public string Copyright => "Ⓒ2026";
        public string Url => "";

        public UserControl HeaderView => null;
        public UserControl SettingView => new SettingsView(this);

        public RelayCommand Command => new RelayCommand((Action)delegate
        {
            // 菜单里点击「钢梁绘制」→ 打开本扩展的设置页（对齐 DtxContextMenu 的 ShowEditor）
            try
            {
                var d = System.Windows.Application.Current?.Dispatcher;
                if (d != null && !d.CheckAccess()) { d.BeginInvoke(new Action(OpenSettingsUi)); return; }
            }
            catch { }
            OpenSettingsUi();
        });

        private static void OpenSettingsUi()
        {
            try
            {
                var docWindow = DocumentTab.DocWindow;
                if (docWindow != null)
                {
                    foreach (var popup in XamlTreeHelper.GetChildren<System.Windows.Controls.Primitives.Popup>(docWindow, "")
                             .Where(p => p.Name == "ExtensionListPop"))
                        popup.IsOpen = false;
                }
            }
            catch { }

            try
            {
                var cmd = Duotab.FucPackage.DTExtensions.SwitchToDetailCommand;
                var cur = _current;
                if (cmd != null && cur != null) { cmd.Execute(cur); return; }
            }
            catch (Exception ex) { Trace.Log("SwitchToDetail: " + ex); }

            CommandClick_SendSafe();   // 兜底：跑第一条梁命令
        }

        private static void CommandClick_SendSafe()
        {
            try
            {
                var docWindow = DocumentTab.DocWindow;
                if (docWindow != null)
                {
                    foreach (var popup in XamlTreeHelper.GetChildren<System.Windows.Controls.Primitives.Popup>(docWindow, "")
                             .Where(p => p.Name == "ExtensionListPop"))
                        popup.IsOpen = false;
                }
                Class.CommandClick.SendCommand(InternalCommand, true);
            }
            catch (Exception ex) { Trace.Log("CommandClick: " + ex.Message); }
        }

        public ImageSource Icon => IconFactory.Create();
        public DrawingGroup IconDrawing => IconFactory.Drawing;

        private bool _isEnabled = true;
        public bool IsEnabled { get => _isEnabled; set { _isEnabled = value; RaisePropertyChanged(nameof(IsEnabled)); } }
        public string IconText { get; set; } = "";
        public string DxtFilePath { get; set; }
        public string Date { get; set; } = "2026/11/18";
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

        public event PropertyChangedEventHandler PropertyChanged;
        protected void RaisePropertyChanged(string name)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        // ---------------- 生命周期 ----------------
        private static int _live;
        private static SteelBeamClass _current;

        public SteelBeamClass()
        {
            _live++;
            _current = this;
            try { _settings = ExtensionSettings.Load(_settingsPath); }
            catch (Exception ex) { Trace.Log("ctor Load: " + ex); _settings = new ExtensionSettings(); }

            Trace.Log("ctor live=" + _live);
            if (DocumentTab.DocWindow != null)
                DocumentTab.DocWindow.Dispatcher.Invoke(Initial);
            else
                Initial();
        }

        private void Initial()
        {
            try
            {
                Utils.AddCommand("Duotab", InternalCommand, InternalCommand, (CommandFlags)0,
                    new CommandCallback(() => _current?.RunFirst()));
                BeamCommandRegistry.RegisterAll(_settings);
                Trace.Log("Initial ok, aliases=" + BeamCommandRegistry.AliasesText());
            }
            catch (Exception ex) { Trace.Log("Initial: " + ex); }
        }

        public void Dispose()
        {
            _live--;
            Trace.Log("Dispose live=" + _live);
            if (_live <= 0)
            {
                BeamCommandRegistry.UnregisterAll();
                try { Utils.RemoveCommand("Duotab", InternalCommand); } catch { }
                _current = null;
            }
        }

        internal ExtensionSettings GetSettings()
        {
            _settings = ExtensionSettings.Load(_settingsPath);   // 每次进设置都读盘
            return _settings;
        }

        /// <summary>保存设置并立即重注册全部快捷命令。</summary>
        internal void ApplySettings(ExtensionSettings s)
        {
            _settings = s ?? new ExtensionSettings();
            _settings.Save(_settingsPath);
            BeamCommandRegistry.RegisterAll(_settings);
        }

        // ---------------- 命令入口 ----------------
        private static readonly object _sync = new object();

        /// <summary>命令回调：按索引跑第 i 种梁（每次都重新读盘，设置页改完立刻生效）。</summary>
        internal static void RunByIndex(int index)
        {
            var ext = _current;
            if (ext == null) return;
            lock (_sync)
            {
                try
                {
                    ext._settings = ExtensionSettings.Load(ext._settingsPath);
                    if (index < 0 || index >= ext._settings.Types.Count)
                    {
                        ext._settings = new ExtensionSettings();
                        return;
                    }
                    BeamDrawer.Run(ext._settings.Types[index], ext._settings, ext._settingsPath);
                }
                catch (Exception ex)
                {
                    Trace.Log("RunByIndex(" + index + "): " + ex);
                    try
                    {
                        Application.DocumentManager.MdiActiveDocument?.Editor
                            .WriteMessage("\n钢梁绘制出错：" + ex.Message);
                    }
                    catch { }
                }
            }
        }

        private void RunFirst()
        {
            try
            {
                _settings = ExtensionSettings.Load(_settingsPath);
                BeamDrawer.Run(_settings.Types[0], _settings, _settingsPath);
            }
            catch (Exception ex)
            {
                Trace.Log("RunFirst: " + ex);
                try
                {
                    Application.DocumentManager.MdiActiveDocument?.Editor
                        .WriteMessage("\n钢梁绘制出错：" + ex.Message);
                }
                catch { }
            }
        }
    }

    // ========================================================================
    //  Duotab 主题工具（对齐 DtxContextMenu.dtx 的 DuotabTheme：合并宿主资源字典
    //  + Foregroud/SubForegroud/NormalBorder 取色 + 28px 控件 + 主题强调色）
    // ========================================================================
    internal static class SBTheme
    {
        private static readonly string[] Dictionaries =
        {
            "ResourceDictionary/FontDictonary.xaml", "ResourceDictionary/VarDictionary.xaml",
            "ResourceDictionary/TextBlockDictionary.xaml", "ResourceDictionary/CheckBoxDictionary.xaml",
            "ResourceDictionary/TextboxDictionary.xaml", "ResourceDictionary/ButtonDictionary.xaml",
            "ResourceDictionary/PathDictionary.xaml", "ResourceDictionary/ComboBoxDictionary.xaml",
            "ResourceDictionary/ComboBoxItemDictionary.xaml", "ResourceDictionary/ScrollViewDictionary.xaml",
            "ResourceDictionary/RadioButtonDictionary.xaml"
        };

        public static void Merge(FrameworkElement host)
        {
            global::DuotabUi.UiKit.MergeTheme(host); // 主题包（B）+ 宿主字典（A），单一真值在 shared/DuotabUi
        }

        public static Brush Brush(FrameworkElement host, string key, Color fallback)
        {
            try
            {
                var b = host == null ? null : host.TryFindResource(key) as Brush;
                if (b != null) return b;
            }
            catch { }
            var s = new SolidColorBrush(fallback); s.Freeze(); return s;
        }

        public static Color AccentColor()
        {
            try
            {
                var vm = DocumentViewModel.Instance;
                var c = vm?.ActiveColor?.Color;
                if (c.HasValue) return c.Value;
            }
            catch { }
            return Color.FromRgb(0, 120, 212);
        }

        public static Brush AccentBrush()
        {
            var s = new SolidColorBrush(AccentColor()); s.Freeze(); return s;
        }

        public static void BindAccent(DependencyObject target, DependencyProperty property)
        {
            if (target == null || property == null) return;
            try
            {
                var vm = DocumentViewModel.Instance;
                if (vm != null)
                {
                    BindingOperations.SetBinding(target, property, new Binding("ActiveColor")
                    {
                        Source = vm, Mode = BindingMode.OneWay, FallbackValue = AccentBrush()
                    });
                    return;
                }
            }
            catch { }
            try { target.SetValue(property, AccentBrush()); } catch { }
        }

        public static TextBlock Label(string text, FrameworkElement host)
        {
            return new TextBlock
            {
                Text = text,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0),
                FontSize = 12,
                Foreground = Brush(host, "Foregroud", Color.FromRgb(30, 30, 30))
            };
        }

        public static TextBlock Hint(string text, FrameworkElement host)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = Brush(host, "SubForegroud", Color.FromRgb(128, 128, 128))
            };
        }

        public static TextBox TextBox(double width, FrameworkElement host)
        {
            var tb = new TextBox
            {
                Width = width,
                Height = 28,
                FontSize = 12,
                Padding = new Thickness(4, 0, 4, 0),
                VerticalContentAlignment = VerticalAlignment.Center
            };
            try
            {
                var st = host?.TryFindResource("NormalTextBox") as Style;
                if (st != null) tb.Style = st;
            }
            catch { }
            return tb;
        }

        public static ComboBox ComboBox(double width, FrameworkElement host)
        {
            var cb = new ComboBox
            {
                Width = width,
                Height = 28,
                FontSize = 12,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            try
            {
                var st = host?.TryFindResource("NormalComboBox") as Style;
                if (st != null) cb.Style = st;
            }
            catch { }
            return cb;
        }

        public static CheckBox CheckBox(string text, FrameworkElement host)
        {
            var cb = new System.Windows.Controls.CheckBox
            {
                Content = new TextBlock { Text = text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center },
                Height = 22,                          // 宿主 NormalCheckBox 样式带固定小高度，显式覆盖防裁切
                VerticalContentAlignment = VerticalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 14, 0)
            };
            try
            {
                var st = host?.TryFindResource("NormalCheckBox") as Style;
                if (st != null) cb.Style = st;
            }
            catch { }
            return cb;
        }

        public static Button Button(string text, FrameworkElement host, bool accent)
        {
            var btn = new Button
            {
                Content = text,
                Height = 28,
                MinWidth = 64,
                Padding = new Thickness(12, 0, 12, 0),
                Margin = new Thickness(0, 0, 8, 0),
                FontSize = 12,
                FocusVisualStyle = null,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            try
            {
                if (accent)
                {
                    btn.Foreground = Brushes.White;
                    var st = host?.TryFindResource("SolidFillButton") as Style;
                    if (st != null) btn.Style = st;
                    BindAccent(btn, Control.BackgroundProperty);
                }
                else
                {
                    var st = host?.TryFindResource("NormalButtonStyle") as Style;
                    if (st != null) btn.Style = st;
                }
            }
            catch { }
            return btn;
        }
    }

    // ========================================================================
    //  设置页（Duotab「扩展管理 → 钢梁绘制 → 设置」）
    //  UI 风格对齐 DtxContextMenu.dtx：合并宿主主题字典、微软雅黑 12、
    //  窄栏竖排表单（标签在左控件在右、复选框开关、可输可选的梁宽下拉）。
    // ========================================================================
    public class SettingsView : UserControl
    {
        private readonly SteelBeamClass _ext;
        private ExtensionSettings _settings;

        private TextBox _scaleBox;
        private ComboBox _widthBox;                 // IsEditable：可输入也可下拉
        private TextBox _numberBox;
        private System.Windows.Controls.CheckBox _showNumberBox;
        private System.Windows.Controls.CheckBox _axisBox;
        private System.Windows.Controls.CheckBox _singleModeBox;   // 单双线：全局统一设置
        private readonly List<TextBox> _aliasBoxes = new List<TextBox>();
        private TextBlock _feedback;

        private static readonly double[] WidthPresets = { 125, 150, 200, 250, 300, 350, 400 };

        public SettingsView(SteelBeamClass ext)
        {
            // 统一主题：自包含主题包（B 打底）+ 宿主字典（A 增强）
            global::DuotabUi.UiKit.MergeTheme(this);
            _ext = ext;
            FontFamily = new FontFamily("Microsoft YaHei UI");
            FontSize = 12;
            FocusVisualStyle = null;
            Background = SBTheme.Brush(this, "AppBackground", Color.FromRgb(255, 255, 255));
            SBTheme.Merge(this);
            try { _settings = ext.GetSettings(); }
            catch { _settings = new ExtensionSettings(); }
            Content = BuildUi();
            RefreshFromSettings();
        }

        private UIElement BuildUi()
        {
            var root = new DockPanel { Margin = new Thickness(14, 12, 14, 10) };

            // ---------- 顶部：标题 + 保存按钮（固定在最上面，宿主窗口无论多大都可见） ----------
            var header = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var title = new TextBlock
            {
                Text = "钢梁绘制",
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = SBTheme.Brush(this, "Foregroud", Color.FromRgb(30, 30, 30))
            };
            Grid.SetColumn(title, 0);
            header.Children.Add(title);
            var save = SBTheme.Button("保存并应用", this, accent: true);
            save.Padding = new Thickness(14, 0, 14, 0);
            save.Click += (s, e) => Save();
            Grid.SetColumn(save, 1);
            header.Children.Add(save);
            DockPanel.SetDock(header, Dock.Top);
            root.Children.Add(header);

            // ---------- 滚动内容 ----------
            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            var panel = new StackPanel();

            panel.Children.Add(SectionTitle("全局参数", "单双线为全局设置，对全部命令生效。"));
            panel.Children.Add(GlobalBlock());

            panel.Children.Add(SectionTitle("快捷命令", "命令名即快捷键；画梁中按 S 弹梁宽 / 比例。"));
            panel.Children.Add(TypeBlock());

            _feedback = new TextBlock
            {
                Margin = new Thickness(0, 10, 0, 0),
                TextWrapping = TextWrapping.Wrap,
                Foreground = SBTheme.Brush(this, "SubForegroud", Color.FromRgb(128, 128, 128))
            };
            panel.Children.Add(_feedback);

            scroll.Content = panel;
            root.Children.Add(scroll);
            return root;
        }

        private UIElement SectionTitle(string title, string hint)
        {
            var g = new StackPanel { Margin = new Thickness(0, 2, 0, 8) };
            g.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = SBTheme.Brush(this, "Foregroud", Color.FromRgb(30, 30, 30))
            });
            g.Children.Add(new TextBlock
            {
                Text = hint,
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 0),
                Foreground = SBTheme.Brush(this, "WeakForegroud", Color.FromRgb(154, 154, 154))
            });
            return g;
        }

        /// <summary>一行：灰色标签（定宽）+ 定宽控件，输入框不再拉满整行。</summary>
        private Grid FormRow(string label, FrameworkElement control, double topMargin)
        {
            var g = new Grid { Margin = new Thickness(0, topMargin, 0, 0) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });

            var lbl = new TextBlock
            {
                Text = label,
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 12,
                Foreground = SBTheme.Brush(this, "SubForegroud", Color.FromRgb(128, 128, 128))
            };
            Grid.SetColumn(lbl, 0);
            g.Children.Add(lbl);
            control.Width = double.NaN;             // 由列定宽
            control.HorizontalAlignment = HorizontalAlignment.Left;
            Grid.SetColumn(control, 1);
            g.Children.Add(control);
            return g;
        }

        private UIElement GlobalBlock()
        {
            var g = new StackPanel();

            // 比例系数
            _scaleBox = SBTheme.TextBox(double.NaN, this);
            g.Children.Add(FormRow("比例系数 S", _scaleBox, 0));

            // 梁宽：可输入也可下拉选择
            _widthBox = SBTheme.ComboBox(double.NaN, this);
            _widthBox.IsEditable = true;
            foreach (double p in WidthPresets) _widthBox.Items.Add(p.ToString("0.##"));
            g.Children.Add(FormRow("梁宽", _widthBox, 8));

            // 编号内容
            _numberBox = SBTheme.TextBox(double.NaN, this);
            g.Children.Add(FormRow("编号内容", _numberBox, 8));

            // 三个全局开关
            _showNumberBox = SBTheme.CheckBox("显示梁编号", this);
            _showNumberBox.Margin = new Thickness(0, 10, 0, 0);
            g.Children.Add(_showNumberBox);

            _axisBox = SBTheme.CheckBox("画辅助线（不打印）", this);
            _axisBox.Margin = new Thickness(0, 4, 0, 0);
            g.Children.Add(_axisBox);

            _singleModeBox = SBTheme.CheckBox("单线模式（不勾 = 双线）", this);
            _singleModeBox.Margin = new Thickness(0, 4, 0, 0);
            g.Children.Add(_singleModeBox);

            return g;
        }

        private UIElement TypeBlock()
        {
            var rows = new StackPanel();
            _aliasBoxes.Clear();

            for (int i = 0; i < _settings.Types.Count; i++)
            {
                var t = _settings.Types[i];
                if (t == null) continue;

                var row = new Grid { Margin = new Thickness(0, i == 0 ? 2 : 8, 0, 0) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var name = new TextBlock
                {
                    Text = t.Name,
                    VerticalAlignment = VerticalAlignment.Center,
                    FontSize = 12,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Foreground = SBTheme.Brush(this, "SubForegroud", Color.FromRgb(128, 128, 128))
                };
                Grid.SetColumn(name, 0);
                row.Children.Add(name);

                var alias = SBTheme.TextBox(double.NaN, this);
                alias.Text = t.Alias;
                alias.Margin = new Thickness(0);
                alias.LostFocus += (s, e) => { t.Alias = alias.Text; };
                _aliasBoxes.Add(alias);
                Grid.SetColumn(alias, 1);
                row.Children.Add(alias);

                rows.Children.Add(row);
            }
            return rows;
        }

        private void RefreshFromSettings()
        {
            _scaleBox.Text = _settings.Scale.ToString("0.##");
            _widthBox.Text = _settings.BeamWidth.ToString("0.##");
            _numberBox.Text = _settings.NumberText ?? "GL1";
            _showNumberBox.IsChecked = _settings.ShowNumber;
            _axisBox.IsChecked = _settings.DrawAxisLine;
            bool single = _settings.Types != null && _settings.Types.Count > 0
                          && _settings.Types.All(t => t.DoubleLine == false);
            _singleModeBox.IsChecked = single;

            for (int i = 0; i < _settings.Types.Count; i++)
            {
                if (i >= _aliasBoxes.Count) break;
                _aliasBoxes[i].Text = _settings.Types[i].Alias;
            }
        }

        private void Save()
        {
            try
            {
                double scale, width;
                if (!double.TryParse((_scaleBox.Text ?? "").Trim(), out scale) || scale <= 0) scale = 100;
                if (!double.TryParse((_widthBox.Text ?? "").Trim(), out width) || width <= 0) width = 150;

                _settings.Scale = scale;
                _settings.BeamWidth = width;
                _settings.NumberText = string.IsNullOrWhiteSpace(_numberBox.Text) ? "GL1" : _numberBox.Text.Trim();
                _settings.ShowNumber = _showNumberBox.IsChecked == true;
                _settings.DrawAxisLine = _axisBox.IsChecked == true;

                // 单双线为全局设置：统一应用到全部 8 个命令
                bool single = _singleModeBox.IsChecked == true;
                foreach (var t in _settings.Types) t.DoubleLine = !single;

                _ext?.ApplySettings(_settings);
                RefreshFromSettings();

                _feedback.Foreground = new SolidColorBrush(Color.FromRgb(46, 125, 50));
                _feedback.Text = "✔ 已保存并生效。当前快捷命令：" + BeamCommandRegistry.AliasesText();
            }
            catch (Exception ex)
            {
                _feedback.Foreground = new SolidColorBrush(Color.FromRgb(205, 92, 92));
                _feedback.Text = "✘ 保存失败：" + ex.Message;
                Trace.Log("SettingsView.Save: " + ex);
            }
        }
    }

    // ========================================================================
    //  图标：钢梁双线 + 端部收口（内置矢量，无需图片资源）
    // ========================================================================
    internal static class IconFactory
    {
        private static DrawingGroup _group;
        private static ImageSource _image;

        public static DrawingGroup Drawing { get { Ensure(); return _group; } }
        public static ImageSource Create() { Ensure(); return _image; }

        private static void Ensure()
        {
            if (_group != null) return;

            var g = new DrawingGroup();
            Add(g, "M2,4 L6,7 L18,7 L22,4 L22,8 L18,10 L6,10 L2,8 Z", "#4A90D9");   // 双线梁体
            Add(g, "M2,4 L6,7 L18,7 L22,4", "#2C6CB0");
            Add(g, "M6,12 L18,12 L18,16 L6,16 Z", "#9BB7D4");                       // 单线示意
            Add(g, "M4,20 L20,20", "#FFC53D");
            g.Freeze();
            _group = g;

            var img = new DrawingImage(g);
            img.Freeze();
            _image = img;
        }

        private static void Add(DrawingGroup g, string data, string color)
        {
            var geo = Geometry.Parse(data);
            geo.Freeze();
            var brush = new SolidColorBrush((System.Windows.Media.Color)
                System.Windows.Media.ColorConverter.ConvertFromString(color));
            brush.Freeze();
            var dg = new GeometryDrawing
            {
                Geometry = geo,
                Brush = brush,
                Pen = new Pen(Brushes.DimGray, 0.8)
            };
            dg.Freeze();
            g.Children.Add(dg);
        }
    }
}
