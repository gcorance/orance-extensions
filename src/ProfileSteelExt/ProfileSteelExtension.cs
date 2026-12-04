// ============================================================================
//  ProfileSteelExt —— 插型钢（XG）Duotab 扩展 v1.1
//  移植自 06插型钢（XG）.lsp（刘智 v1.0）：等边角钢 / 不等边角钢 / 普通槽钢截面
//  v1.1：WPF 选型面板（预览 / 比例 / 转块 / 点选规格）+ 设置页（快捷命令别名）
//  规范：多实例防护 / (CommandFlags)0 / 回调 try-catch / UI 只收集、命令才执行 / Trace
// ============================================================================
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Internal;
using Autodesk.AutoCAD.Runtime;
using Duotab.Class;
using Duotab.DocumentTab;
using Duotab.FucPackage;
using Duotab.ViewModel;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;
using Document = Autodesk.AutoCAD.ApplicationServices.Document;
using Exception = System.Exception;
using Point = System.Windows.Point;

namespace ProfileSteelExt
{
    internal static class Trace
    {
        private static readonly string P = Path.Combine(Path.GetTempPath(), "ProfileSteelExt_trace.log");
        public static void Log(string msg, Exception ex = null)
        {
            try { File.AppendAllText(P, $"{DateTime.Now:HH:mm:ss.fff}  {msg}" + (ex != null ? "\n    " + ex : "") + "\n", Encoding.UTF8); }
            catch { }
        }
    }

    internal static class Fmt
    {
        public static string Num(double v) => Math.Abs(v - Math.Round(v)) < 1e-9
            ? ((long)Math.Round(v)).ToString(CultureInfo.InvariantCulture)
            : v.ToString("G12", CultureInfo.InvariantCulture);
        public static bool TryNum(string s, out double v) =>
            double.TryParse((s ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v);
    }

    // ======================= 设置 =======================
    internal class Settings
    {
        public string Alias = "XG";
        public double Scale = 1;
        public bool ToBlock = false;
        public string Kind = "C";          // L / N / C
        public int EqB = 100, EqT = 10;
        public int UnB = 100, UnB1 = 63, UnT = 8;
        public string ChannelH = "25a";
        public string HAlias = "HG";
        public string XgKind = "C";        // XG 命令打开时的种类（L/N/C）
        public double H = 500, B = 200, Tw = 10, Tf = 20;
        /// <summary>H 型钢用户预设，格式 "H×B×tw×t"，可在面板增删。</summary>
        public List<string> HPresets = new List<string> { "300×150×6×10", "450×150×8×10" };

        public static string FilePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ProfileSteelExt", "settings.txt");

        public static string NormalizeAlias(string a, string def = "XG")
        {
            var s = new string((a ?? "").Trim().ToUpperInvariant().Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray());
            return string.IsNullOrEmpty(s) || char.IsDigit(s[0]) ? def : s;
        }

        public static Settings Load()
        {
            var s = new Settings();
            try
            {
                if (!File.Exists(FilePath)) return s;
                foreach (var line in File.ReadAllLines(FilePath, Encoding.UTF8))
                {
                    int i = line.IndexOf('='); if (i <= 0) continue;
                    string k = line.Substring(0, i).Trim(), v = line.Substring(i + 1).Trim();
                    int.TryParse(v, out int n);
                    switch (k)
                    {
                        case "Alias": s.Alias = NormalizeAlias(v); break;
                        case "Scale": if (Fmt.TryNum(v, out var d) && d > 0) s.Scale = d; break;
                        case "ToBlock": s.ToBlock = v == "1"; break;
                        case "Kind": if (v == "L" || v == "N" || v == "C" || v == "H") s.Kind = v; break;
                        case "XgKind": if (v == "L" || v == "N" || v == "C") s.XgKind = v; break;
                        case "HAlias": s.HAlias = NormalizeAlias(v, "HG"); break;
                        case "H": if (Fmt.TryNum(v, out var h1) && h1 > 0) s.H = h1; break;
                        case "B": if (Fmt.TryNum(v, out var h2) && h2 > 0) s.B = h2; break;
                        case "Tw": if (Fmt.TryNum(v, out var h3) && h3 > 0) s.Tw = h3; break;
                        case "Tf": if (Fmt.TryNum(v, out var h4) && h4 > 0) s.Tf = h4; break;
                        case "HPresets":
                            s.HPresets = v.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
                                          .Where(p => Tables.ParseH(p, out _)).Distinct().ToList();
                            // 旧版误填的默认预设 → 换成正确默认值（用户自加的保留）
                            for (int j = 0; j < s.HPresets.Count; j++)
                            {
                                if (s.HPresets[j] == "300×150×6.5×9") s.HPresets[j] = "300×150×6×10";
                                else if (s.HPresets[j] == "450×150×9×14") s.HPresets[j] = "450×150×8×10";
                            }
                            s.HPresets = s.HPresets.Distinct().ToList();
                            break;
                        case "EqB": if (n > 0) s.EqB = n; break;
                        case "EqT": if (n > 0) s.EqT = n; break;
                        case "UnB": if (n > 0) s.UnB = n; break;
                        case "UnB1": if (n > 0) s.UnB1 = n; break;
                        case "UnT": if (n > 0) s.UnT = n; break;
                        case "ChannelH": s.ChannelH = v; break;
                    }
                }
            }
            catch (Exception ex) { Trace.Log("Settings.Load", ex); }
            return s;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllLines(FilePath, new[] {
                    "Alias=" + Alias, "Scale=" + Fmt.Num(Scale), "ToBlock=" + (ToBlock ? "1" : "0"), "Kind=" + Kind,
                    "EqB=" + EqB, "EqT=" + EqT, "UnB=" + UnB, "UnB1=" + UnB1, "UnT=" + UnT, "ChannelH=" + ChannelH,
                    "HAlias=" + HAlias, "XgKind=" + XgKind,
                    "H=" + Fmt.Num(H), "B=" + Fmt.Num(B), "Tw=" + Fmt.Num(Tw), "Tf=" + Fmt.Num(Tf),
                    "HPresets=" + string.Join(";", HPresets) }, Encoding.UTF8);
            }
            catch (Exception ex) { Trace.Log("Settings.Save", ex); }
        }
    }

    // ======================= 规格表（与原 LSP 一致） =======================
    internal static class Tables
    {
        // 等边角钢：肢宽 → (可选肢厚, 默认肢厚, r)
        public static readonly SortedDictionary<int, (int[] t, int def, double r)> Equal = new SortedDictionary<int, (int[], int, double)>
        {
            {20,(new[]{3,4},3,3.5)}, {25,(new[]{3,4},3,3.5)}, {30,(new[]{3,4},3,4.5)}, {36,(new[]{3,4,5},3,4.5)},
            {40,(new[]{3,4,5},3,5)}, {45,(new[]{3,4,5,6},3,5)}, {50,(new[]{3,4,5,6},3,5.5)}, {56,(new[]{3,4,5,8},3,6)},
            {63,(new[]{4,5,6,8,10},4,7)}, {70,(new[]{4,5,6,7,8},4,8)}, {75,(new[]{5,6,7,8,10},5,9)}, {80,(new[]{5,6,7,8,10},5,9)},
            {90,(new[]{6,7,8,10,12},6,10)}, {100,(new[]{6,7,8,10,12,14,16},6,12)}, {110,(new[]{7,8,10,12,14},8,12)},
            {125,(new[]{8,10,12,14},8,14)}, {140,(new[]{10,12,14,16},10,14)}, {160,(new[]{10,12,14,16},10,16)},
            {180,(new[]{12,14,16,18},12,16)}, {200,(new[]{14,16,18,20,24},14,18)},
        };

        // 不等边角钢：长肢宽 → (短肢宽可选, 可选肢厚, 默认肢厚, r)
        public static readonly SortedDictionary<int, (int[] b1, int[] t, int def, double r)> Unequal = new SortedDictionary<int, (int[], int[], int, double)>
        {
            {25,(new[]{16},new[]{3,4},3,3.5)}, {32,(new[]{20},new[]{3,4},3,3.5)}, {40,(new[]{25},new[]{3,4},3,4)},
            {45,(new[]{28},new[]{3,4},3,5)}, {50,(new[]{32},new[]{3,4},3,5.5)}, {56,(new[]{36},new[]{3,4,5},3,6)},
            {63,(new[]{40},new[]{4,5,6,7},4,7)}, {70,(new[]{45},new[]{4,5,6,7},4,7.5)}, {75,(new[]{50},new[]{5,6,8,10},5,8)},
            {80,(new[]{50},new[]{5,6,7,8},5,8)}, {90,(new[]{56},new[]{5,6,7,8},5,9)}, {100,(new[]{63,80},new[]{6,7,8,10},6,10)},
            {110,(new[]{70},new[]{6,7,8,10},6,10)}, {125,(new[]{80},new[]{7,8,10,12},8,11)}, {140,(new[]{90},new[]{8,10,12,14},8,12)},
            {160,(new[]{100},new[]{10,12,14,16},10,13)}, {180,(new[]{110},new[]{10,12,14,16},10,14)}, {200,(new[]{125},new[]{12,14,16,18},12,14)},
        };

        // 普通槽钢：型号 → (h, b, tw, t)
        public static readonly List<(string id, double h, double b, double tw, double t)> Channel = new List<(string, double, double, double, double)>
        {
            ("5",50,37,4.5,7.0),("6.3",63,40,4.8,7.5),("8",80,43,5.0,8.0),("10",100,48,5.3,8.5),("12.6",126,53,5.5,9.0),
            ("14a",140,58,6.0,9.5),("14b",140,60,8.0,9.5),("16a",160,63,6.5,10.0),("16b",160,65,8.5,10.0),
            ("18a",180,68,7.0,10.5),("18b",180,70,9.0,10.5),("20a",200,73,7.0,11.0),("20b",200,75,9.0,11.0),
            ("22a",220,77,7.0,11.5),("22b",220,79,9.0,11.5),("25a",250,78,7.0,12.0),("25b",250,80,9.0,12.0),
            ("25c",250,82,11.0,12.0),("28a",280,82,7.5,12.5),("28b",280,84,9.5,12.5),("28c",280,86,11.5,12.5),
            ("32a",320,88,8.0,14.0),("32b",320,90,10.0,14.0),("32c",320,92,12.0,14.0),("36a",360,96,9.0,16.0),
            ("36b",360,98,11.0,16.0),("36c",360,100,13.0,16.0),("40a",400,100,10.5,18.0),("40b",400,102,12.5,18.0),
            ("40c",400,104,14.5,18.0),
        };

        public static string HKey(double h, double b, double tw, double tf) =>
            $"{Fmt.Num(h)}×{Fmt.Num(b)}×{Fmt.Num(tw)}×{Fmt.Num(tf)}";

        /// <summary>解析 "H×B×tw×t" 预设串。</summary>
        public static bool ParseH(string key, out double[] v)
        {
            v = null;
            var p = (key ?? "").Split('×');
            if (p.Length != 4) return false;
            var r = new double[4];
            for (int i = 0; i < 4; i++) if (!Fmt.TryNum(p[i], out r[i])) return false;
            if (!HValid(r[0], r[1], r[2], r[3])) return false;
            v = r; return true;
        }

        public static bool HValid(double h, double b, double tw, double tf) =>
            h > 0 && b > 0 && tw > 0 && tf > 0 && 2 * tf < h && tw < b;

        /// <summary>把设置里的“上次选择”校正为表内合法值（换了肢宽后肢厚不合法就回默认）。</summary>
        public static void Fix(Settings s)
        {
            if (!Equal.ContainsKey(s.EqB)) s.EqB = 100;
            var e = Equal[s.EqB]; if (!e.t.Contains(s.EqT)) s.EqT = e.def;
            if (!Unequal.ContainsKey(s.UnB)) s.UnB = 100;
            var u = Unequal[s.UnB];
            if (!u.b1.Contains(s.UnB1)) s.UnB1 = u.b1[0];
            if (!u.t.Contains(s.UnT)) s.UnT = u.def;
            if (!Channel.Any(c => c.id == s.ChannelH)) s.ChannelH = "25a";
            if (!HValid(s.H, s.B, s.Tw, s.Tf)) { s.H = 500; s.B = 200; s.Tw = 10; s.Tf = 20; }
        }
    }

    /// <summary>一个确定的截面：顶点（凸度）+ 块名 + 说明。</summary>
    internal sealed class Section
    {
        public List<(Point2d pt, double bulge)> Shape;
        public string Name;
        public string Info;
        public string Layer = "型钢";
        public short Color = 4;

        public static Section From(Settings s)
        {
            Tables.Fix(s);
            if (s.Kind == "L")
            {
                var e = Tables.Equal[s.EqB];
                return new Section
                {
                    Shape = Geo.Angle(s.EqB, s.EqB, s.EqT, e.r),
                    Name = "L" + s.EqB + "X" + s.EqT,
                    Info = $"等边角钢 L{s.EqB}×{s.EqT}\nb = {s.EqB}   t = {s.EqT}   r = {Fmt.Num(e.r)}"
                };
            }
            if (s.Kind == "N")
            {
                var u = Tables.Unequal[s.UnB];
                return new Section
                {
                    Shape = Geo.Angle(s.UnB, s.UnB1, s.UnT, u.r),
                    Name = "L" + s.UnB + "X" + s.UnB1 + "X" + s.UnT,
                    Info = $"不等边角钢 L{s.UnB}×{s.UnB1}×{s.UnT}\nB = {s.UnB}   b = {s.UnB1}   t = {s.UnT}   r = {Fmt.Num(u.r)}"
                };
            }
            if (s.Kind == "H")
            {
                string dim = $"{Fmt.Num(s.H)}×{Fmt.Num(s.B)}×{Fmt.Num(s.Tw)}×{Fmt.Num(s.Tf)}";
                return new Section
                {
                    Shape = Geo.HSection(s.H, s.B, s.Tw, s.Tf),
                    Name = "H" + Fmt.Num(s.H) + "X" + Fmt.Num(s.B) + "X" + Fmt.Num(s.Tw) + "X" + Fmt.Num(s.Tf),
                    Info = $"H型钢 H{dim}\nH = {Fmt.Num(s.H)}   B = {Fmt.Num(s.B)}   tw = {Fmt.Num(s.Tw)}   t = {Fmt.Num(s.Tf)}",
                    Layer = "S-通用-钢主梁",
                    Color = 3
                };
            }
            var c = Tables.Channel.First(x => x.id == s.ChannelH);
            return new Section
            {
                Shape = Geo.Channel(c.h, c.b, c.tw, c.t),
                Name = "[" + c.id,
                Info = $"普通槽钢 [{c.id}\nh = {Fmt.Num(c.h)}   b = {Fmt.Num(c.b)}   tw = {Fmt.Num(c.tw)}   t = {Fmt.Num(c.t)}"
            };
        }
    }

    // ======================= 截面几何（原点 = 插入点） =======================
    internal static class Geo
    {
        static Point2d Polar(Point2d p, double a, double d) => new Point2d(p.X + d * Math.Cos(a), p.Y + d * Math.Sin(a));

        /// <summary>起点切向 + 终点 → 凸度（等价 PLINE 圆弧“方向 D”）。</summary>
        static double Bulge(Point2d s, Vector2d tan, Point2d e)
        {
            Vector2d chord = e - s;
            double a = Math.Atan2(tan.X * chord.Y - tan.Y * chord.X, tan.X * chord.X + tan.Y * chord.Y);
            return Math.Tan(a / 2);
        }

        /// <summary>角钢：水平肢 b1、竖直肢 b（等边时 b1 == b）。</summary>
        public static List<(Point2d, double)> Angle(double b, double b1, double t, double r)
        {
            double r1 = t / 3;
            var p1 = new Point2d(0, 0); var p2 = new Point2d(b1, 0);
            var p3 = new Point2d(b1, t - r1); var p5 = new Point2d(b1 - r1, t);
            var p6 = new Point2d(t + r, t); var p7 = new Point2d(t, t); var p8 = new Point2d(t, t + r);
            var p9 = new Point2d(t, b - r1); var p11 = new Point2d(t - r1, b); var p12 = new Point2d(0, b);
            return new List<(Point2d, double)>
            {
                (p1,0),(p2,0),
                (p3, Bulge(p3, new Vector2d(0,1), p5)), (p5,0),
                (p6, Bulge(p6, p7 - p6, p8)), (p8,0),
                (p9, Bulge(p9, new Vector2d(0,1), p11)), (p11,0),
                (p12,0),
            };
        }

        /// <summary>普通槽钢：腹板外侧中点为插入点，翼缘内侧 1:10 斜度。</summary>
        public static List<(Point2d, double)> Channel(double h, double b, double tw, double t)
        {
            double r = t, r1 = t / 2;
            double ang = Math.Atan2(1, 10), ang1 = (0.5 * Math.PI + ang) / 2;
            double b_1 = Math.Tan(ang) * (b - tw) / 2, r_1 = r / Math.Tan(ang1), r1_1 = r1 / Math.Tan(ang1);
            List<Point2d> Half(int s)
            {
                var pt2 = new Point2d(0, s * h / 2); var pt3 = new Point2d(b, s * h / 2);
                var po2 = new Point2d(b, s * (h / 2 - t + b_1));
                var po4 = new Point2d(tw, s * (h / 2 - t - b_1));
                var pt4 = new Point2d(b, po2.Y + s * r1_1);
                var pt5 = Polar(po2, s < 0 ? Math.PI - ang : Math.PI + ang, r1_1);
                var pt6 = Polar(po4, s < 0 ? -ang : ang, r_1);
                var pt7 = new Point2d(tw, po4.Y - s * r_1);
                return new List<Point2d> { pt2, pt3, pt4, pt5, pt6, pt7, po2, po4 };
            }
            var L = Half(-1); var U = Half(1);
            return new List<(Point2d, double)>
            {
                (new Point2d(0,0),0),(L[0],0),(L[1],0),
                (L[2], Bulge(L[2], L[6]-L[2], L[3])), (L[3],0),
                (L[4], Bulge(L[4], L[7]-L[4], L[5])), (L[5],0),
                (U[5], Bulge(U[5], U[7]-U[5], U[4])), (U[4],0),
                (U[3], Bulge(U[3], U[6]-U[3], U[2])), (U[2],0),
                (U[1],0),(U[0],0),
            };
        }

        /// <summary>H 型钢（原 HG.LSP）：插入点 = 上翼缘顶面中点，无圆角。</summary>
        public static List<(Point2d, double)> HSection(double h, double b, double tw, double tf)
        {
            double hb = b / 2, hw = tw / 2;
            return new List<(Point2d, double)>
            {
                (new Point2d(0, 0), 0), (new Point2d(hb, 0), 0), (new Point2d(hb, -tf), 0), (new Point2d(hw, -tf), 0),
                (new Point2d(hw, -(h - tf)), 0), (new Point2d(hb, -(h - tf)), 0), (new Point2d(hb, -h), 0), (new Point2d(-hb, -h), 0),
                (new Point2d(-hb, -(h - tf)), 0), (new Point2d(-hw, -(h - tf)), 0), (new Point2d(-hw, -tf), 0), (new Point2d(-hb, -tf), 0),
                (new Point2d(-hb, 0), 0),
            };
        }

        /// <summary>顶点+凸度 → WPF 几何（Y 轴翻转为屏幕向下）。</summary>
        public static Geometry ToWpf(List<(Point2d pt, double bulge)> shape)
        {
            var fig = new PathFigure { StartPoint = new Point(shape[0].pt.X, -shape[0].pt.Y), IsClosed = true, IsFilled = true };
            for (int i = 0; i < shape.Count; i++)
            {
                var a = shape[i]; var b = shape[(i + 1) % shape.Count];
                var end = new Point(b.pt.X, -b.pt.Y);
                if (Math.Abs(a.bulge) < 1e-12) { fig.Segments.Add(new LineSegment(end, true)); continue; }
                double c = a.pt.GetDistanceTo(b.pt);
                double rad = c * (1 + a.bulge * a.bulge) / (4 * Math.Abs(a.bulge));
                // CAD 逆时针(bulge>0) 在 Y 翻转后变为屏幕顺时针
                fig.Segments.Add(new ArcSegment(end, new Size(rad, rad), 0, Math.Abs(a.bulge) > 1,
                    a.bulge > 0 ? SweepDirection.Counterclockwise : SweepDirection.Clockwise, true));
            }
            var g = new PathGeometry(); g.Figures.Add(fig); g.Freeze();
            return g;
        }
    }

    // ======================= 命令上下文：插入 =======================
    internal static class Drawer
    {
        static string Layer = "型钢";       // 每次 Place 按截面类型设定
        static short LayerColor = 4;

        static Polyline Build(List<(Point2d, double)> shape)
        {
            var pl = new Polyline();
            for (int i = 0; i < shape.Count; i++) pl.AddVertexAt(i, shape[i].Item1, shape[i].Item2, 0, 0);
            pl.Closed = true;
            pl.Layer = Layer;
            return pl;
        }

        static void EnsureLayer(Transaction tr, Database db)
        {
            var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (lt.Has(Layer)) return;
            lt.UpgradeOpen();
            var ltr = new LayerTableRecord { Name = Layer, Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci, LayerColor) };
            lt.Add(ltr); tr.AddNewlyCreatedDBObject(ltr, true);
        }

        /// <summary>连续插入：每次取点放一个，回车/Esc 结束。</summary>
        public static void Place(Document doc, Section sec, Settings s)
        {
            var ed = doc.Editor; var db = doc.Database;
            Layer = sec.Layer; LayerColor = sec.Color;
            bool overwrite = true;
            if (s.ToBlock)
            {
                bool exists;
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    exists = ((BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead)).Has(sec.Name);
                    tr.Commit();
                }
                if (exists)
                {
                    var oo = new PromptKeywordOptions("\n发现同名的块 " + sec.Name + "，是否覆盖它？是(Y)/否(N)");
                    oo.Keywords.Add("Y"); oo.Keywords.Add("N"); oo.Keywords.Default = "N"; oo.AllowNone = true;
                    var or = ed.GetKeywords(oo);
                    if (or.Status != PromptStatus.OK && or.Status != PromptStatus.None) return;
                    overwrite = or.StringResult == "Y";
                }
            }

            int count = 0; bool blockReady = false;
            while (true)
            {
                var po = new PromptPointOptions($"\n指定 {sec.Name} 插入点（比例 {Fmt.Num(s.Scale)}{(s.ToBlock ? "，块" : "")}）<回车结束>: ") { AllowNone = true };
                var ppr = ed.GetPoint(po);
                if (ppr.Status != PromptStatus.OK) break;
                Matrix3d ucs = ed.CurrentUserCoordinateSystem;

                using (doc.LockDocument())
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    EnsureLayer(tr, db);
                    var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                    if (s.ToBlock)
                    {
                        var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                        ObjectId btrId;
                        if (bt.Has(sec.Name))
                        {
                            btrId = bt[sec.Name];
                            if (overwrite && !blockReady)
                            {
                                var btr = (BlockTableRecord)tr.GetObject(btrId, OpenMode.ForWrite);
                                foreach (ObjectId id in btr) tr.GetObject(id, OpenMode.ForWrite).Erase();
                                var pl = Build(sec.Shape); btr.AppendEntity(pl); tr.AddNewlyCreatedDBObject(pl, true);
                            }
                        }
                        else
                        {
                            bt.UpgradeOpen();
                            var btr = new BlockTableRecord { Name = sec.Name, Origin = Point3d.Origin };
                            btrId = bt.Add(btr); tr.AddNewlyCreatedDBObject(btr, true);
                            var pl = Build(sec.Shape); btr.AppendEntity(pl); tr.AddNewlyCreatedDBObject(pl, true);
                        }
                        blockReady = true;
                        var br = new BlockReference(ppr.Value, btrId) { ScaleFactors = new Scale3d(s.Scale), Layer = Layer };
                        br.TransformBy(ucs);
                        space.AppendEntity(br); tr.AddNewlyCreatedDBObject(br, true);
                    }
                    else
                    {
                        var pl = Build(sec.Shape);
                        pl.TransformBy(Matrix3d.Scaling(s.Scale, Point3d.Origin));
                        pl.TransformBy(Matrix3d.Displacement(ppr.Value.GetAsVector()));
                        pl.TransformBy(ucs);
                        space.AppendEntity(pl); tr.AddNewlyCreatedDBObject(pl, true);
                    }
                    tr.Commit();
                }
                count++;
            }
            if (s.ToBlock && overwrite && count > 0) ed.Regen();
            if (count > 0) ed.WriteMessage($"\n已插入 {sec.Name} × {count}");
        }
    }

    // ======================= 主题（对齐 Duotab 宿主样式基准） =======================
    internal static class PSTheme
    {
        private static readonly string[] Dicts =
        {
            "FontDictonary", "VarDictionary", "TextBlockDictionary", "CheckBoxDictionary", "TextboxDictionary",
            "ButtonDictionary", "PathDictionary", "ComboBoxDictionary", "ComboBoxItemDictionary",
            "ScrollViewDictionary", "RadioButtonDictionary"
        };

        public static void Merge(FrameworkElement host)
        {
            global::DuotabUi.UiKit.MergeTheme(host); // 主题包（B）+ 宿主字典（A），单一真值在 shared/DuotabUi
        }

        public static Brush Brush(FrameworkElement host, string key, Color fb)
        {
            try { if (host?.TryFindResource(key) is Brush b) return b; } catch { }
            var s = new SolidColorBrush(fb); s.Freeze(); return s;
        }

        public static Color Accent()
        {
            try { var c = DocumentViewModel.Instance?.ActiveColor?.Color; if (c.HasValue) return c.Value; } catch { }
            return Color.FromRgb(0x00, 0x63, 0xB1);
        }

        public static void BindAccent(DependencyObject t, DependencyProperty p)
        {
            try
            {
                var vm = DocumentViewModel.Instance;
                if (vm != null) { BindingOperations.SetBinding(t, p, new Binding("ActiveColor") { Source = vm, Mode = BindingMode.OneWay, FallbackValue = new SolidColorBrush(Accent()) }); return; }
            }
            catch { }
            try { t.SetValue(p, new SolidColorBrush(Accent())); } catch { }
        }

        static void Style(FrameworkElement e, FrameworkElement host, string key)
        {
            try { if (host?.TryFindResource(key) is Style st) e.Style = st; } catch { }
        }

        public static TextBlock Label(string text, FrameworkElement host, bool sub = false) => new TextBlock
        {
            Text = text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap,
            Foreground = sub ? Brush(host, "SubForegroud", Color.FromRgb(128, 128, 128)) : Brush(host, "Foregroud", Color.FromRgb(30, 30, 30))
        };

        public static TextBox TextBox(double w, FrameworkElement host)
        {
            var tb = new TextBox { Width = w, Height = 28, FontSize = 12, Padding = new Thickness(4, 0, 4, 0), VerticalContentAlignment = VerticalAlignment.Center };
            Style(tb, host, "NormalTextBox"); return tb;
        }

        public static ComboBox Combo(double w, FrameworkElement host)
        {
            var cb = new ComboBox { Width = w, Height = 28, FontSize = 12, VerticalContentAlignment = VerticalAlignment.Center };
            Style(cb, host, "NormalComboBox"); return cb;
        }

        public static CheckBox Check(string text, FrameworkElement host)
        {
            var cb = new CheckBox { Content = new TextBlock { Text = text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center }, Height = 22, VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, FocusVisualStyle = null };
            Style(cb, host, "NormalCheckBox"); return cb;
        }

        public static Button Button(string text, FrameworkElement host, bool accent)
        {
            var b = new Button { Content = text, Height = 28, MinWidth = 64, Padding = new Thickness(12, 0, 12, 0), FontSize = 12, FocusVisualStyle = null };
            if (accent) { b.Foreground = Brushes.White; Style(b, host, "SolidFillButton"); BindAccent(b, Control.BackgroundProperty); }
            else Style(b, host, "NormalButtonStyle");
            return b;
        }

        /// <summary>规格“芯片”按钮：选中 = 强调色底白字，未选 = 宿主普通按钮。</summary>
        public static Button Chip(string text, bool selected, FrameworkElement host)
        {
            var b = new Button { Content = text, Height = 28, MinWidth = 46, Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(0, 0, 6, 6), FontSize = 12, FocusVisualStyle = null, Cursor = Cursors.Hand };
            if (selected) { Style(b, host, "SolidFillButton"); b.Foreground = Brushes.White; BindAccent(b, Control.BackgroundProperty); }
            else Style(b, host, "NormalButtonStyle");
            return b;
        }
    }

    // ======================= 选型面板 =======================
    public class SteelPanel : Window
    {
        private readonly Settings _s;
        private StackPanel _pick;
        private System.Windows.Shapes.Path _preview;
        private TextBlock _info;
        private ComboBox _scale;
        private CheckBox _block;
        private readonly List<Button> _kindBtns = new List<Button>();
        private static readonly string[] ScalePresets = { "1", "2", "5", "10", "20", "25", "50", "100" };

        internal SteelPanel(Settings s)
        {
            // 统一主题：自包含主题包（B 打底）+ 宿主字典（A 增强）
            global::DuotabUi.UiKit.MergeTheme(this);
            _s = s; Tables.Fix(_s);
            Title = "插型钢";
            Width = 620; Height = 470; MinWidth = 520; MinHeight = 400;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = false;
            FontFamily = new FontFamily("Microsoft YaHei UI"); FontSize = 12;
            PSTheme.Merge(this);
            Background = PSTheme.Brush(this, "AppBackground", Colors.White);
            Dispatcher.UnhandledException += (o, e) => { Trace.Log("Panel Dispatcher", e.Exception); e.Handled = true; };
            KeyDown += (o, e) => { if (e.Key == Key.Escape) Close(); else if (e.Key == Key.Enter) Insert(); };
            Content = BuildUi();
            Refresh();
        }

        private UIElement BuildUi()
        {
            var root = new DockPanel { Margin = new Thickness(14, 12, 14, 12) };

            // ---- top：种类 ----
            var top = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
            foreach (var (k, t) in new[] { ("L", "等边角钢"), ("N", "不等边角钢"), ("C", "普通槽钢"), ("H", "H型钢") })
            {
                var b = new Button { Tag = k, Content = t };
                b.Click += (o, e) => { _s.Kind = k; if (k != "H") _s.XgKind = k; Refresh(); };
                _kindBtns.Add(b); top.Children.Add(b);
            }
            DockPanel.SetDock(top, Dock.Top); root.Children.Add(top);

            // ---- bottom：比例 / 转块 / 按钮 ----
            var bottom = new DockPanel { Margin = new Thickness(0, 10, 0, 0), LastChildFill = false };
            var left = new StackPanel { Orientation = Orientation.Horizontal };
            left.Children.Add(new TextBlock { Text = "比例", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0), Foreground = PSTheme.Brush(this, "Foregroud", Color.FromRgb(30, 30, 30)) });
            _scale = PSTheme.Combo(80, this); _scale.IsEditable = true;
            foreach (var p in ScalePresets) _scale.Items.Add(p);
            _scale.Text = Fmt.Num(_s.Scale);
            left.Children.Add(_scale);
            _block = PSTheme.Check("转换为块", this); _block.Margin = new Thickness(16, 0, 0, 0);
            _block.IsChecked = _s.ToBlock;
            left.Children.Add(_block);
            DockPanel.SetDock(left, Dock.Left); bottom.Children.Add(left);
            var close = PSTheme.Button("关闭", this, false); close.Click += (o, e) => Close();
            DockPanel.SetDock(close, Dock.Right); bottom.Children.Add(close);
            var ins = PSTheme.Button("插入", this, true); ins.Margin = new Thickness(0, 0, 8, 0); ins.Click += (o, e) => Insert();
            DockPanel.SetDock(ins, Dock.Right); bottom.Children.Add(ins);
            DockPanel.SetDock(bottom, Dock.Bottom); root.Children.Add(bottom);

            // ---- fill：左规格 / 右预览 ----
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
            _pick = new StackPanel();
            var sv = new ScrollViewer { Content = _pick, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            grid.Children.Add(sv);

            var border = new Border
            {
                CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1),
                BorderBrush = PSTheme.Brush(this, "NormalBorder", Color.FromRgb(0xDD, 0xDD, 0xDD)),
                Background = PSTheme.Brush(this, "AppBackground", Colors.White)
            };
            var pv = new DockPanel { Margin = new Thickness(10) };
            _info = PSTheme.Label("", this); _info.Margin = new Thickness(0, 8, 0, 0);
            _info.HorizontalAlignment = HorizontalAlignment.Center; _info.TextAlignment = System.Windows.TextAlignment.Center;
            DockPanel.SetDock(_info, Dock.Bottom); pv.Children.Add(_info);
            _preview = new System.Windows.Shapes.Path { Stretch = Stretch.Uniform, StrokeThickness = 1.5, Margin = new Thickness(16), SnapsToDevicePixels = true };
            PSTheme.BindAccent(_preview, System.Windows.Shapes.Shape.StrokeProperty);
            var fill = new SolidColorBrush(Color.FromArgb(0x22, 0x00, 0x63, 0xB1)); fill.Freeze();
            _preview.Fill = fill;
            pv.Children.Add(_preview);
            border.Child = pv;
            Grid.SetColumn(border, 2); grid.Children.Add(border);
            root.Children.Add(grid);
            return root;
        }

        private void Group(string title, IEnumerable<string> items, string selected, Action<string> onPick)
        {
            var t = PSTheme.Label(title, this, true); t.Margin = new Thickness(0, 4, 0, 6);
            _pick.Children.Add(t);
            var wrap = new WrapPanel();
            foreach (var it in items)
            {
                var b = PSTheme.Chip(it, it == selected, this);
                string v = it;
                b.Click += (o, e) => { onPick(v); Refresh(); };
                b.MouseDoubleClick += (o, e) => { onPick(v); Refresh(); Insert(); };
                wrap.Children.Add(b);
            }
            _pick.Children.Add(wrap);
        }

        private void Refresh()
        {
            try
            {
                Tables.Fix(_s);
                foreach (var b in _kindBtns)
                {
                    bool sel = (string)b.Tag == _s.Kind;
                    b.ClearValue(Control.BackgroundProperty); b.ClearValue(Control.ForegroundProperty);
                    var c = PSTheme.Chip((string)b.Content, sel, this);
                    b.Style = c.Style; b.Height = 28; b.MinWidth = 96; b.Margin = new Thickness(0, 0, 8, 0);
                    b.FocusVisualStyle = null; b.Padding = new Thickness(12, 0, 12, 0);
                    if (sel) { b.Foreground = Brushes.White; PSTheme.BindAccent(b, Control.BackgroundProperty); }
                    else BindingOperations.ClearBinding(b, Control.BackgroundProperty);
                }

                _pick.Children.Clear();
                if (_s.Kind == "L")
                {
                    Group("肢宽 b（mm）", Tables.Equal.Keys.Select(k => k.ToString()), _s.EqB.ToString(),
                        v => { _s.EqB = int.Parse(v); _s.EqT = Tables.Equal[_s.EqB].def; });
                    Group("肢厚 t（mm）", Tables.Equal[_s.EqB].t.Select(x => x.ToString()), _s.EqT.ToString(), v => _s.EqT = int.Parse(v));
                }
                else if (_s.Kind == "N")
                {
                    Group("长肢宽 B（mm）", Tables.Unequal.Keys.Select(k => k.ToString()), _s.UnB.ToString(),
                        v => { _s.UnB = int.Parse(v); var u = Tables.Unequal[_s.UnB]; _s.UnB1 = u.b1[0]; _s.UnT = u.def; });
                    var uu = Tables.Unequal[_s.UnB];
                    Group("短肢宽 b（mm）", uu.b1.Select(x => x.ToString()), _s.UnB1.ToString(), v => _s.UnB1 = int.Parse(v));
                    Group("肢厚 t（mm）", uu.t.Select(x => x.ToString()), _s.UnT.ToString(), v => _s.UnT = int.Parse(v));
                }
                else if (_s.Kind == "H") HForm();
                else
                {
                    Group("型号", Tables.Channel.Select(c => c.id), _s.ChannelH, v => _s.ChannelH = v);
                }
                _pick.Children.Add(PSTheme.Label("提示：双击规格直接插入；回车 = 插入，Esc = 关闭。", this, true));

                var sec = Section.From(_s);
                _preview.Data = Geo.ToWpf(sec.Shape);
                _info.Text = sec.Info;
            }
            catch (Exception ex) { Trace.Log("Panel.Refresh", ex); }
        }

        internal void SwitchKind(bool h)
        {
            _s.Kind = h ? "H" : _s.XgKind;
            Refresh();
        }

        /// <summary>H 型钢：常用规格点选填入 + 四个尺寸自由输入（输入即预览）。</summary>
        private void HForm()
        {
            string cur = Tables.HKey(_s.H, _s.B, _s.Tw, _s.Tf);
            if (_s.HPresets.Count > 0)
                Group("预设 H×B×tw×t（点选填入）", _s.HPresets, cur, v =>
                {
                    if (Tables.ParseH(v, out var p)) { _s.H = p[0]; _s.B = p[1]; _s.Tw = p[2]; _s.Tf = p[3]; }
                });
            else
            {
                var none = PSTheme.Label("预设（暂无，输入尺寸后点「添加预设」）", this, true); none.Margin = new Thickness(0, 4, 0, 6);
                _pick.Children.Add(none);
            }

            // 预设增删：添加 = 当前四个尺寸；删除 = 当前选中（与当前尺寸一致）的预设
            var ops = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            var add = PSTheme.Button("添加预设", this, false); add.Margin = new Thickness(0, 0, 8, 0);
            var del = PSTheme.Button("删除预设", this, false);
            del.IsEnabled = _s.HPresets.Contains(cur);
            del.Opacity = del.IsEnabled ? 1 : 0.4;
            add.Click += (o, e) =>
            {
                string k = Tables.HKey(_s.H, _s.B, _s.Tw, _s.Tf);
                if (!Tables.ParseH(k, out _)) { _info.Text = "尺寸无效，不能添加"; return; }
                if (!_s.HPresets.Contains(k)) { _s.HPresets.Add(k); _s.Save(); }
                Refresh();
            };
            del.Click += (o, e) =>
            {
                string k = Tables.HKey(_s.H, _s.B, _s.Tw, _s.Tf);
                if (_s.HPresets.Remove(k)) { _s.Save(); Refresh(); }
            };
            ops.Children.Add(add); ops.Children.Add(del);
            _pick.Children.Add(ops);

            var t = PSTheme.Label("自定义尺寸（mm）", this, true); t.Margin = new Thickness(0, 4, 0, 6);
            _pick.Children.Add(t);
            string[] names = { "高度 H", "宽度 B", "腹板厚 tw", "翼缘厚 t" };
            double[] vals = { _s.H, _s.B, _s.Tw, _s.Tf };
            var boxes = new TextBox[4];
            for (int i = 0; i < 4; i++)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
                var lb = PSTheme.Label(names[i], this); lb.Width = 72; row.Children.Add(lb);
                var tb = PSTheme.TextBox(90, this); tb.Text = Fmt.Num(vals[i]);
                boxes[i] = tb; row.Children.Add(tb);
                _pick.Children.Add(row);
            }
            foreach (var tb in boxes)
                tb.TextChanged += (o, e) =>
                {
                    if (Fmt.TryNum(boxes[0].Text, out var h) && Fmt.TryNum(boxes[1].Text, out var b) &&
                        Fmt.TryNum(boxes[2].Text, out var tw) && Fmt.TryNum(boxes[3].Text, out var tf) &&
                        Tables.HValid(h, b, tw, tf))
                    {
                        _s.H = h; _s.B = b; _s.Tw = tw; _s.Tf = tf;
                        UpdatePreview();
                    }
                    else _info.Text = "尺寸无效（需 2t < H，tw < B）";
                };
        }

        private void UpdatePreview()
        {
            try
            {
                var sec = Section.From(_s);
                _preview.Data = Geo.ToWpf(sec.Shape);
                _info.Text = sec.Info;
            }
            catch (Exception ex) { Trace.Log("Panel.UpdatePreview", ex); }
        }

        private void Insert()
        {
            try
            {
                if (Fmt.TryNum(_scale.Text, out var sc) && sc > 0) _s.Scale = sc;
                _s.ToBlock = _block.IsChecked == true;
                _s.Save();
                ProfileSteelClass.Pending = new PendingRequest { Settings = _s, Section = Section.From(_s) };
                Hide();
                Class.CommandClick.SendCommand(ProfileSteelClass.ExecCommand, true);
            }
            catch (Exception ex) { Trace.Log("Panel.Insert", ex); Show(); }
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            try
            {
                if (Fmt.TryNum(_scale.Text, out var sc) && sc > 0) _s.Scale = sc;
                _s.ToBlock = _block.IsChecked == true;
                _s.Save();
            }
            catch { }
            base.OnClosing(e);
        }
    }

    public class PendingRequest
    {
        internal Settings Settings;
        internal Section Section;
    }

    // ======================= 设置页（快捷命令别名） =======================
    public class SettingsView : UserControl
    {
        private readonly TextBox _alias;
        private readonly TextBox _hAlias;
        private readonly Dictionary<ExtraCommands.Def, TextBox> _extra;
        private readonly TextBlock _fb;

        public SettingsView()
        {
            // 统一主题：自包含主题包（B 打底）+ 宿主字典（A 增强）
            global::DuotabUi.UiKit.MergeTheme(this);
            FontFamily = new FontFamily("Microsoft YaHei UI"); FontSize = 12; FocusVisualStyle = null;
            PSTheme.Merge(this);
            Background = PSTheme.Brush(this, "AppBackground", Colors.White);
            var s = Settings.Load();

            var root = new StackPanel { Margin = new Thickness(14, 12, 14, 12) };
            var title = PSTheme.Label("插型钢 设置", this); title.FontSize = 14; title.FontWeight = FontWeights.Bold; title.Margin = new Thickness(0, 0, 0, 12);
            root.Children.Add(title);

            TextBox AliasRow(string label, string val, bool withApply)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
                var lb = PSTheme.Label(label, this); lb.Width = 120; row.Children.Add(lb);
                var tb = PSTheme.TextBox(120, this); tb.Text = val; row.Children.Add(tb);
                tb.KeyDown += (o, e) => { if (e.Key == Key.Enter) Apply(); };
                if (withApply)
                {
                    var apply = PSTheme.Button("应用", this, true); apply.Margin = new Thickness(8, 0, 0, 0);
                    apply.Click += (o, e) => Apply();
                    row.Children.Add(apply);
                }
                root.Children.Add(row);
                return tb;
            }
            _alias = AliasRow("角钢/槽钢 快捷命令", s.Alias, true);
            _hAlias = AliasRow("H型钢 快捷命令", s.HAlias, false);
            _extra = ExtraCommands.AddAliasRows(root, this, Apply);

            _fb = PSTheme.Label("当前命令：" + ProfileSteelClass.CurrentAlias + " / " + ProfileSteelClass.CurrentHAlias, this, true);
            _fb.Margin = new Thickness(120, 0, 0, 0);
            root.Children.Add(_fb);

            var hint = PSTheme.Label("输入快捷命令打开选型面板：选择种类与规格，预览截面，设置比例与是否转块，点「插入」后在图中连续指定插入点（回车结束）。\n参数与上次选择自动记忆。", this, true);
            hint.Margin = new Thickness(0, 16, 0, 0);
            root.Children.Add(hint);
            Content = root;
        }

        private void Apply()
        {
            try
            {
                var s = Settings.Load();
                string xg = Settings.NormalizeAlias(_alias.Text, "XG");
                string hg = Settings.NormalizeAlias(_hAlias.Text, "HG");
                var all = new List<string> { xg, hg };
                all.AddRange(ExtraCommands.Pending(_extra));
                var dup = all.GroupBy(a => a, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
                if (dup != null) throw new InvalidOperationException("快捷命令重名：" + dup.Key);
                ProfileSteelClass.RegisterAliases(xg, hg);
                ExtraCommands.Apply(_extra);
                s.Alias = xg; s.HAlias = hg; s.Save();
                _alias.Text = xg; _hAlias.Text = hg;
                _fb.Foreground = new SolidColorBrush(Color.FromRgb(46, 125, 50));
                _fb.Text = "✔ 已生效：" + ProfileSteelClass.CurrentAlias + " / " + ProfileSteelClass.CurrentHAlias + " / " + ExtraCommands.Text;
            }
            catch (Exception ex)
            {
                Trace.Log("Settings.Apply", ex);
                _fb.Foreground = new SolidColorBrush(Color.FromRgb(205, 92, 92));
                _fb.Text = "✘ 失败：" + ex.Message;
            }
        }
    }

    // ======================= 扩展入口 =======================
    public class ProfileSteelClass : IDTExtension, INotifyPropertyChanged
    {
        public const string ExecCommand = "Duotab_ProfileSteel_Exec";
        public static PendingRequest Pending;
        private static string _alias;
        public static string CurrentAlias => _alias ?? "（未注册）";
        private static string _hAlias;
        public static string CurrentHAlias => _hAlias ?? "（未注册）";

        private static int _live;
        private static ProfileSteelClass _current;
        private static SteelPanel _panel;

        public ProfileSteelClass()
        {
            _live++; _current = this;
            Trace.Log("ctor live=" + _live);
            try
            {
                if (DocumentTab.DocWindow != null) DocumentTab.DocWindow.Dispatcher.Invoke(Initial);
                else Initial();
            }
            catch (Exception ex) { Trace.Log("ctor", ex); }
        }

        private void Initial()
        {
            try
            {
                try { Utils.RemoveCommand("Duotab", ExecCommand); } catch { }
                Utils.AddCommand("Duotab", ExecCommand, ExecCommand, (CommandFlags)0, new CommandCallback(ExecCmd));
                var st = Settings.Load();
                RegisterAliases(st.Alias, st.HAlias);
                ExtraCommands.RegisterAll();
                Trace.Log("命令注册完成 alias=" + _alias + " / " + _hAlias);
            }
            catch (Exception ex) { Trace.Log("Initial", ex); }
        }

        /// <summary>两个快捷命令分开注册：XG → 角钢/槽钢，HG → H型钢。</summary>
        internal static void RegisterAliases(string xg, string hg)
        {
            xg = Settings.NormalizeAlias(xg, "XG");
            hg = Settings.NormalizeAlias(hg, "HG");
            if (string.Equals(xg, hg, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("两个快捷命令不能相同");
            foreach (var a in new[] { _alias, _hAlias, xg, hg })
                if (a != null) try { Utils.RemoveCommand("Duotab", a); } catch { }
            Utils.AddCommand("Duotab", xg, xg, (CommandFlags)0, new CommandCallback(ShowXG));
            Utils.AddCommand("Duotab", hg, hg, (CommandFlags)0, new CommandCallback(ShowHG));
            _alias = xg; _hAlias = hg;
        }

        public void Dispose()
        {
            _live--;
            Trace.Log("Dispose live=" + _live);
            if (_live <= 0)
            {
                try { Utils.RemoveCommand("Duotab", ExecCommand); } catch { }
                if (_alias != null) try { Utils.RemoveCommand("Duotab", _alias); } catch { }
                if (_hAlias != null) try { Utils.RemoveCommand("Duotab", _hAlias); } catch { }
                ExtraCommands.UnregisterAll();
                _alias = null; _hAlias = null; _current = null;
            }
        }

        // ---- 命令：打开面板 ----
        private static void ShowXG() => ShowPanel(false);
        private static void ShowHG() => ShowPanel(true);

        private static void ShowPanel(bool h)
        {
            try
            {
                if (_panel != null) { _panel.SwitchKind(h); _panel.Show(); _panel.Activate(); return; }
                var s = Settings.Load();
                s.Kind = h ? "H" : s.XgKind;
                _panel = new SteelPanel(s);
                _panel.Closed += (o, e) => _panel = null;
                AcApp.ShowModelessWindow(_panel);
            }
            catch (Exception ex) { Trace.Log("ShowCmd", ex); }
        }

        // ---- 命令上下文：执行面板的插入请求 ----
        private static void ExecCmd()
        {
            var req = Pending; Pending = null;
            try
            {
                var doc = AcApp.DocumentManager.MdiActiveDocument;
                if (req != null && doc != null) Drawer.Place(doc, req.Section, req.Settings);
            }
            catch (Exception ex)
            {
                Trace.Log("ExecCmd", ex);
                try { AcApp.DocumentManager.MdiActiveDocument?.Editor.WriteMessage("\n插型钢出错：" + ex.Message); } catch { }
            }
            finally
            {
                try { if (_panel != null) { _panel.Show(); _panel.Activate(); } } catch { }
            }
        }

        // ---------------- IDTExtension 元数据 ----------------
        public string Guid => "8B2E4F17-3C9A-4D61-A7E5-5F0B1C2D9E43";
        public Version LimitedVersion => new Version("4.0.0.0");
        public Version Version => new Version("1.6.1.0");
        public string Name => "插型钢";
        public string Description => "插型钢：等边角钢 / 不等边角钢 / 普通槽钢截面。选型面板带截面预览、比例、转块开关与规格点选，"
                                   + "另含 H型钢（尺寸自定义 + 常用规格点选）；插入时连续指定插入点。快捷命令分开：XG（角钢/槽钢）、HG（H型钢），设置页可改。移植自 06插型钢（XG）.lsp、07H型钢（HG）.LSP。";
        public string Author => "OranceTools 移植";
        public string Copyright => "Ⓒ2026";
        public string Url => "";
        public UserControl HeaderView => null;
        public UserControl SettingView => new SettingsView();

        public RelayCommand Command => new RelayCommand((Action)delegate
        {
            try
            {
                var docWindow = DocumentTab.DocWindow;
                if (docWindow != null)
                    foreach (var popup in XamlTreeHelper.GetChildren<System.Windows.Controls.Primitives.Popup>(docWindow, "")
                                 .Where(p => p.Name == "ExtensionListPop"))
                        popup.IsOpen = false;
                Class.CommandClick.SendCommand(_alias ?? "XG", true);
            }
            catch (Exception ex) { Trace.Log("Command", ex); }
        });

        public ImageSource Icon => IconFactory.Create();
        public DrawingGroup IconDrawing => IconFactory.Drawing;
        private bool _isEnabled = true;
        public bool IsEnabled { get => _isEnabled; set { _isEnabled = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsEnabled))); } }
        public string IconText { get; set; } = "";
        public string DxtFilePath { get; set; }
        public string Date { get; set; } = "2026/11/25";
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
    }

    // ======================= 图标：槽钢截面 [ =======================
    internal static class IconFactory
    {
        private static DrawingGroup _g;
        private static ImageSource _img;
        public static DrawingGroup Drawing { get { Ensure(); return _g; } }
        public static ImageSource Create() { Ensure(); return _img; }
        private static void Ensure()
        {
            if (_g != null) return;
            var g = new DrawingGroup();
            g.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 24, 24))));
            var brush = new SolidColorBrush(Color.FromRgb(0x00, 0x63, 0xB1)); brush.Freeze();
            g.Children.Add(new GeometryDrawing(brush, null, Geometry.Parse("M4,3 H20 V7 H9 V17 H20 V21 H4 Z")));
            g.Freeze(); _g = g;
            var img = new DrawingImage(g); img.Freeze(); _img = img;
        }
    }
}
