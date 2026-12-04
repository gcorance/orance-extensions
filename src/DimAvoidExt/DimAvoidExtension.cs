// ============================================================================
//  DimAvoidExt —— AutoCAD Duotab 扩展（v1.0）
//
//  行为复刻 探索者 TSSD『TS 工具 → 尺寸 → 重叠处理』命令（CHDCHL，即“尺寸避让”）：
//    · 选择一组尺寸 → 程序自动把同一尺寸线上区间重叠的尺寸错开排到第 2/3/… 排
//    · 原参考探索者 CHM（chdchl.htm）+ 示意图 image366.gif：
//      首排保留主尺寸链，与首排重叠的尺寸依次下移一排，排距默认 8mm×DIMSCALE
//
//  算法（探索者原 ARX 被 Virbox 加壳无法静态逆向，本插件按行为复刻）：
//    1. 收集选中尺寸（RotatedDimension，AlignedDimension 为其派生）：
//       标注方向 d（单位向量，规范成 X>0 或 X=0,Y>0）、法向 n=(-d.Y,d.X)、
//       尺寸线位置 s=DimLinePoint·n、区间 [a,b]=两界线点在 d 上的投影
//    2. 按方向聚类（角度差 < 1e-4 rad 归同组），组内再按 s 聚类成“同一尺寸线”
//    3. 每条尺寸线上：区间按起点排序 → 贪心分配到不重叠的排（首排不动）；
//       第 k 排的尺寸沿法向平移 k×排距×方向系数，TextPosition 同步平移
//       （手动偏移过的文字保持相对位置不变）
//    4. 链式相邻尺寸端点相接（区间交长 = 0）不算重叠，留在首排
//
//  与原版差异：
//    · 只处理水平/垂直/任意角度的线性尺寸（Radial/Diametric/弧长等跳过并计数）
//    · 不合并相邻标注（那是探索者 BZHHB 标注合并的活，后续可另做）
//
//  硬性约定（duotab-dtx-dev skill）：命令注册 (CommandFlags)0；UI 只收集 →
//  static Pending → CommandClick.SendCommand(EXEC)；回调 try/catch + Trace；
//  多实例防护 _live/_current。
//
//  命令：Duotab_DimAvoid（面板）/ Duotab_DimAvoidExec（命令上下文执行）
//  快捷命令默认 CC（设置页可改）
//
//  打包：python pack_dtx.py bin/Release/DimAvoidExt.dll DimAvoid.dtx
// ============================================================================

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Path = System.IO.Path;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Internal;
using Autodesk.AutoCAD.Runtime;
using Class;
using Duotab.Class;
using Duotab.DocumentTab;
using Duotab.FucPackage;
using Duotab.ViewModel;
using Application = Autodesk.AutoCAD.ApplicationServices.Application;
using Exception = System.Exception;

namespace DimAvoidExt
{
    // ========================================================================
    //  跟踪日志：%TEMP%\DimAvoidExt_trace.log，每步即写即刷
    // ========================================================================
    internal static class Trace
    {
        private static readonly string LogPath =
            Path.Combine(Path.GetTempPath(), "DimAvoidExt_trace.log");

        public static void Log(string msg, Exception ex = null)
        {
            try
            {
                File.AppendAllText(LogPath,
                    $"{DateTime.Now:HH:mm:ss.fff}  {msg}" +
                    (ex != null ? $"\n    {ex}" : "") + "\n",
                    Encoding.UTF8);
            }
            catch { /* 日志失败不影响主流程 */ }
        }
    }

    // ========================================================================
    //  设置：排距 / 错开方向 / 快捷命令别名
    //  (%LocalAppData%\DimAvoidExt\settings.json)
    // ========================================================================
    [DataContract]
    public class ExtensionSettings
    {
        /// <summary>相邻排间距（毫米图纸距离，乘 DIMSCALE 折算图元单位）。</summary>
        [DataMember] public double RowGapMm { get; set; } = 8.0;

        /// <summary>错开方向：-1 = 向下(水平尺寸)/向右(垂直尺寸)，+1 = 向上/向左。</summary>
        [DataMember] public int Side { get; set; } = -1;

        [DataMember] public string CommandAlias { get; set; } = "CC";
        // v2.6：标注命令快捷键（可在设置页修改）
        [DataMember] public string LinearAlias { get; set; } = "XX";
        [DataMember] public string AlignedAlias { get; set; } = "DQ";
        [DataMember] public string BreakAlias { get; set; } = "4D";
        [DataMember] public string MergeAlias { get; set; } = "4H";
        [DataMember] public string StyleAlias { get; set; } = "DSS";
        // v2.7：标注图层（空 = 当前图层）
        [DataMember] public string DimLayer { get; set; } = "";

        public static string DefaultPath
        {
            get
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "DimAvoidExt");
                Directory.CreateDirectory(dir);
                return Path.Combine(dir, "settings.json");
            }
        }

        public static string NormalizeAlias(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "CC";
            s = s.Trim();
            if (s.StartsWith("C:", StringComparison.OrdinalIgnoreCase)) s = s.Substring(2);
            s = new string(s.Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray());
            return string.IsNullOrEmpty(s) ? "CC" : s.ToUpperInvariant();
        }

        public void Save(string path)
        {
            using (var ms = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(ExtensionSettings)).WriteObject(ms, this);
                File.WriteAllText(path, Encoding.UTF8.GetString(ms.ToArray()));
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
                catch { s = null; }
            }
            if (s == null) s = new ExtensionSettings();
            if (s.RowGapMm <= 0) s.RowGapMm = 8.0;
            if (s.Side != 1 && s.Side != -1) s.Side = -1;
            if (string.IsNullOrWhiteSpace(s.CommandAlias)) s.CommandAlias = "CC";
            if (string.IsNullOrWhiteSpace(s.LinearAlias)) s.LinearAlias = "XX";
            if (string.IsNullOrWhiteSpace(s.AlignedAlias)) s.AlignedAlias = "DQ";
            if (string.IsNullOrWhiteSpace(s.BreakAlias)) s.BreakAlias = "4D";
            if (string.IsNullOrWhiteSpace(s.MergeAlias)) s.MergeAlias = "4H";
            if (string.IsNullOrWhiteSpace(s.StyleAlias)) s.StyleAlias = "DSS";
            return s;
        }
    }

    // ========================================================================
    //  快捷命令（别名注册）
    // ========================================================================
    public static class QuickCommand
    {
        public static string CurrentAlias;
        private static Action _onInvoke;

        public static void Register(string alias, Action onInvoke, bool force = false)
        {
            _onInvoke = onInvoke;
            alias = ExtensionSettings.NormalizeAlias(alias);
            if (!force && alias == CurrentAlias) return;

            if (CurrentAlias != null)
            {
                try { Utils.RemoveCommand("Duotab", CurrentAlias); } catch { }
            }
            try { Utils.RemoveCommand("Duotab", alias); } catch { }
            CurrentAlias = null;

            try
            {
                Utils.AddCommand("Duotab", alias, alias, (CommandFlags)0,
                    new CommandCallback(() => _onInvoke?.Invoke()));
                CurrentAlias = alias;
                try
                {
                    Application.DocumentManager.MdiActiveDocument?.Editor
                        .WriteMessage($"\n尺寸避让：快捷命令 {alias} 已生效。");
                }
                catch { }
            }
            catch (Exception ex)
            {
                try
                {
                    Application.DocumentManager.MdiActiveDocument?.Editor
                        .WriteMessage($"\n尺寸避让：快捷命令 {alias} 注册失败 - {ex.Message}");
                }
                catch { }
            }
        }

        public static void Unregister()
        {
            if (CurrentAlias == null) return;
            try { Utils.RemoveCommand("Duotab", CurrentAlias); } catch { }
            CurrentAlias = null;
        }
    }

    // ========================================================================
    //  尺寸避让引擎（只在命令上下文/事务内调用）
    // ========================================================================
    internal static class DimAvoidEngine
    {
        /// <summary>同一尺寸线判定容差（图元单位）。</summary>
        private const double LineTol = 1e-3;
        /// <summary>区间重叠判定容差（图元单位）。链式相邻尺寸端点相接(交长=0)不算重叠。</summary>
        private const double OvTol = 1e-4;
        /// <summary>方向聚类角度容差（弧度）。</summary>
        private const double AngTol = 1e-4;

        private class DimInfo
        {
            public Dimension Dim;   // RotatedDimension 或 AlignedDimension（2020 中两者互不派生）
            public ObjectId Id;
            public Vector3d Dir;    // 标注方向（单位，已规范化）
            public Vector3d Nor;    // 法向（单位）
            public double S;        // 尺寸线位置 = DimLinePoint · Nor
            public double A, B;     // 尺寸线区间 [A,B]（两界线点在 Dir 上的投影）
            public double OA, OB;   // 占位区间 [OA,OB] = 尺寸线区间 ∪ 文字区间（压字判定用）
            public double Dimscale;
            public int Row;         // 分配到的排（0 = 原位不动）
            public double Shift;    // 需要的法向位移量（含方向系数）
        }

        /// <summary>
        /// 尺寸的有效文字高度 DIMTXT（原始值，未乘 DIMSCALE）：
        /// 优先实体级样式覆盖（XData ACAD/DSTYLE 组码 140），其次当前库 DIMTXT，回退 2.5。
        /// </summary>
        private static double EffectiveTextHeight(Dimension dim, Database db)
        {
            try
            {
                var rb = dim.GetXDataForApplication("ACAD");
                if (rb != null)
                {
                    var arr = rb.AsArray();
                    int i = 0;
                    while (i < arr.Length &&
                           !(arr[i].TypeCode == 1000 && string.Equals(arr[i].Value as string, "DSTYLE", StringComparison.Ordinal)))
                        i++;
                    i++;
                    while (i + 1 < arr.Length)
                    {
                        if (arr[i].TypeCode == 1070 && arr[i].Value is short code && code == 140
                            && arr[i + 1].TypeCode == 1040 && arr[i + 1].Value is double v && v > 0)
                            return v;
                        i += 2;
                    }
                }
            }
            catch { }
            // v2.5：取该尺寸自身样式（含替代）的字高，不再用图纸当前样式
            try { if (dim.Dimtxt > 0) return dim.Dimtxt; } catch { }
            try
            {
                using (var st = (DimStyleTableRecord)dim.DimensionStyle.Open(OpenMode.ForRead))
                    if (st.Dimtxt > 0) return st.Dimtxt;
            }
            catch { }
            try { if (db.Dimtxt > 0) return db.Dimtxt; } catch { }
            return 2.5;
        }

        /// <summary>
        /// 估算尺寸文字沿标注方向的宽度（图元单位，已含 DIMSCALE）。
        /// 字宽系数：ASCII ≈0.75×字高（txt.shx 量级）、CJK/全角 =1.0×字高、空格 0.4。
        /// </summary>
        private static double EstimateTextWidth(Dimension dim, Database db, double dsc)
        {
            string txt = dim.DimensionText;
            if (string.IsNullOrEmpty(txt) || txt.Contains("<>"))
            {
                // 无文字替代或含 <>：用实测值补齐估算
                string prefix = txt == null ? "" : txt.Replace("<>", "");
                string meas = Math.Round(Math.Abs(dim.Measurement), 3)
                    .ToString("0.###", CultureInfo.InvariantCulture);
                txt = prefix + meas;
            }
            if (txt.Length == 0) return 0;

            double h = EffectiveTextHeight(dim, db);

            double em = 0;
            foreach (char c in txt)
            {
                if (c > 255) em += 1.0;                                 // 中文/全角
                else if (char.IsWhiteSpace(c)) em += 0.4;
                else em += 0.75;                                        // 数字/字母/符号
            }
            return em * h * dsc;
        }

        private class AngleGroup
        {
            public Vector3d Dir;
            public Vector3d Nor;
            public List<DimInfo> Dims = new List<DimInfo>();
        }

        /// <summary>
        /// 执行避让。返回报告文本。side: -1 向下/向右，+1 向上/向左。
        /// rowGapMm：排间距(毫米)，乘尺寸的 DIMSCALE 折算图元单位。
        /// </summary>
        public static string Run(Document doc, double rowGapMm, int side)
        {
            var ed = doc.Editor;
            var db = doc.Database;

            // ---- 选择尺寸（过滤 DIMENSION）----
            var psOpts = new PromptSelectionOptions
            {
                MessageForAdding = "\n选择要进行重叠处理的尺寸 <退出>: ",
                AllowDuplicates = false
            };
            var filter = new SelectionFilter(new[]
            {
                new TypedValue((int)DxfCode.Start, "DIMENSION")
            });
            var res = ed.GetSelection(psOpts, filter);
            if (res.Status != PromptStatus.OK || res.Value == null || res.Value.Count == 0)
                return "未选择尺寸，退出。";

            using (var tr = db.TransactionManager.StartTransaction())
            {
                // ---- 1. 收集线性尺寸（RotatedDimension / AlignedDimension）----
                var dims = new List<DimInfo>();
                int skipped = 0;
                foreach (SelectedObject so in res.Value)
                {
                    if (so == null) continue;
                    if (!(tr.GetObject(so.ObjectId, OpenMode.ForRead) is Dimension dim)
                        || !(dim is RotatedDimension || dim is AlignedDimension))
                    { skipped++; continue; }
                    if (dim.IsErased) { skipped++; continue; }

                    // v1 假定 UCS=WCS：法向不为 +Z 的尺寸跳过
                    var nrm = dim.Normal;
                    if (Math.Abs(nrm.Z - 1.0) > 1e-6 || Math.Abs(nrm.X) > 1e-9 || Math.Abs(nrm.Y) > 1e-9)
                    { skipped++; continue; }

                    Point3d p1, p2, dl;
                    bool aligned;
                    if (dim is AlignedDimension ad)
                    {
                        p1 = ad.XLine1Point; p2 = ad.XLine2Point; dl = ad.DimLinePoint;
                        aligned = true;
                    }
                    else
                    {
                        var rd = (RotatedDimension)dim;
                        p1 = rd.XLine1Point; p2 = rd.XLine2Point; dl = rd.DimLinePoint;
                        aligned = false;
                    }

                    Vector3d d = aligned
                        ? p2 - p1
                        : new Vector3d(Math.Cos(((RotatedDimension)dim).Rotation),
                                       Math.Sin(((RotatedDimension)dim).Rotation), 0);
                    if (!Normalize(d, out d)) { skipped++; continue; }

                    // 规范方向：X>0，或 X=0 且 Y>0 —— 保证角度聚类与法向一致
                    if (d.X < -1e-9 || (Math.Abs(d.X) <= 1e-9 && d.Y < 0))
                        d = d.Negate();

                    double dsc = dim.Dimscale;
                    if (dsc <= 0) dsc = db.Dimscale;
                    if (dsc <= 0) dsc = 1.0;

                    var n = new Vector3d(-d.Y, d.X, 0);
                    double a = Math.Min(p1.X * d.X + p1.Y * d.Y, p2.X * d.X + p2.Y * d.Y);
                    double b = Math.Max(p1.X * d.X + p1.Y * d.Y, p2.X * d.X + p2.Y * d.Y);

                    // 占位区间 = 尺寸线区间 ∪ 文字区间（文字中心取 TextPosition 投影，
                    // 手动挪过文字的按实际位置判压字）
                    double tw = EstimateTextWidth(dim, db, dsc);
                    double tmid = dim.TextPosition.X * d.X + dim.TextPosition.Y * d.Y;
                    double oa = Math.Min(a, tmid - tw / 2);
                    double ob = Math.Max(b, tmid + tw / 2);

                    dims.Add(new DimInfo
                    {
                        Dim = dim,
                        Id = dim.ObjectId,
                        Dir = d,
                        Nor = n,
                        S = dl.X * n.X + dl.Y * n.Y,
                        A = a,
                        B = b,
                        OA = oa,
                        OB = ob,
                        Dimscale = dsc,
                        Row = 0,
                        Shift = 0
                    });
                }

                if (dims.Count == 0)
                {
                    tr.Commit();
                    return skipped > 0
                        ? $"所选 {skipped} 个对象不是线性尺寸（半径/直径/弧长等），未处理。"
                        : "未选择尺寸，退出。";
                }

                // ---- 2. 按方向聚类 ----
                var groups = new List<AngleGroup>();
                foreach (var di in dims)
                {
                    var g = groups.FirstOrDefault(gg =>
                        Math.Abs(gg.Dir.X - di.Dir.X) < AngTol &&
                        Math.Abs(gg.Dir.Y - di.Dir.Y) < AngTol);
                    if (g == null)
                    {
                        g = new AngleGroup { Dir = di.Dir, Nor = di.Nor };
                        groups.Add(g);
                    }
                    g.Dims.Add(di);
                }

                // ---- 3. 组内按“同一尺寸线”聚类 → 区间贪心分排 ----
                int moved = 0, maxRow = 0;
                foreach (var g in groups)
                {
                    // 按 s 排序后线性聚类成若干“同一尺寸线”簇
                    var lines = new List<List<DimInfo>>();
                    foreach (var di in g.Dims.OrderBy(x => x.S))
                    {
                        if (lines.Count > 0 &&
                            Math.Abs(di.S - lines.Last().Last().S) < LineTol)
                            lines.Last().Add(di);
                        else
                            lines.Add(new List<DimInfo> { di });
                    }

                    foreach (var line in lines)
                    {
                        // 占位区间（含文字宽度）按起点(次按终点)排序后贪心分排；
                        // 端点相接(交长=0)不算重叠，链式尺寸留在首排
                        var rows = new List<double>();   // 每排的当前最大占位区间终点
                        foreach (var di in line.OrderBy(x => x.OA).ThenBy(x => x.OB))
                        {
                            int row = -1;
                            for (int r = 0; r < rows.Count; r++)
                            {
                                if (di.OA - rows[r] >= -OvTol) // 与该排不重叠（允许端点相接）
                                {
                                    row = r;
                                    break;
                                }
                            }
                            if (row < 0) { rows.Add(di.OB); row = rows.Count - 1; }
                            else rows[row] = Math.Max(rows[row], di.OB);

                            di.Row = row;
                            if (row > 0)
                            {
                                di.Shift = row * rowGapMm * di.Dimscale * side;
                                moved++;
                                if (row > maxRow) maxRow = row;
                            }
                        }
                    }
                }

                // ---- 4. 写回：DimLinePoint / TextPosition 沿法向平移 ----
                int written = 0;
                foreach (var di in dims)
                {
                    if (di.Row == 0) continue;
                    try
                    {
                        var dim = (Dimension)tr.GetObject(di.Id, OpenMode.ForWrite);
                        var delta = di.Nor * di.Shift;
                        if (dim is AlignedDimension ad)
                            ad.DimLinePoint = ad.DimLinePoint + delta;
                        else if (dim is RotatedDimension rd)
                            rd.DimLinePoint = rd.DimLinePoint + delta;
                        dim.TextPosition = dim.TextPosition + delta;
                        written++;
                    }
                    catch (Exception ex)
                    {
                        Trace.Log($"写回失败 {di.Id}", ex);
                    }
                }

                tr.Commit();

                var sb = new StringBuilder();
                sb.Append($"共 {dims.Count} 个线性尺寸");
                if (moved == 0) sb.Append("，无重叠/压字，无需避让。");
                else sb.Append($"，已把 {moved} 个重叠或压字的尺寸错开至第 2~{maxRow + 1} 排（排距 {rowGapMm}mm×DIMSCALE）");
                if (skipped > 0) sb.Append($"；跳过 {skipped} 个非线性/异面尺寸");
                sb.Append("。");
                return sb.ToString();
            }
        }

        // ====================================================================
        //  v2.0 文字避让（与探索者 CHDCHL 实测一致：尺寸线不动，只挪文字）
        //  由 尺寸避让\2.dwg → 1.dwg 反推：
        //    · 挤在一起的一串小尺寸：串首文字移到左界线外（右缘贴界线），
        //      串尾移到右界线外（左缘贴界线），两端没地方则下移；
        //    · 串中间的文字交替：尺寸线下方 → 上抬一行 → 原位 …，直到不压字；
        //    · 能放下的（文字宽 ≤ 段长且不与已放文字相交）保持原位。
        // ====================================================================
        private class TItem
        {
            public ObjectId Id; public Vector3d Dir, Nor;
            public double S, A, B, W, H, TU, TV, Dsc, Gap;  // TU/TV = 文字中心在 Dir/Nor 上的坐标
            public double NU, NV; public bool Moved;
        }

        private static double TextWidth2(Dimension dim, Database db, double dsc)
        {
            string txt = dim.DimensionText;
            if (string.IsNullOrEmpty(txt) || txt.Contains("<>"))
            {
                string meas = Math.Round(Math.Abs(dim.Measurement), Math.Max(0, (int)dim.Dimdec))
                    .ToString("0.######", CultureInfo.InvariantCulture);
                txt = (txt ?? "").Replace("<>", meas);
                if (string.IsNullOrEmpty(dim.DimensionText)) txt = meas;
            }
            double h = EffectiveTextHeight(dim, db), em = 0;
            // 按 tssdeng.shx 宽度因子0.7 实测校准：'1'≈0.452H，其他数字≈0.588H
            foreach (char c in txt) em += c > 255 ? 1.0 : char.IsWhiteSpace(c) ? 0.4 : c == '1' ? 0.452 : 0.588;
            return em * h * dsc;
        }

        public static string RunTextAvoid(Document doc)
        {
            var ed = doc.Editor; var db = doc.Database;
            var res = ed.GetSelection(new PromptSelectionOptions
            { MessageForAdding = "\n选择要进行重叠处理的尺寸 <退出>: " },
                new SelectionFilter(new[] { new TypedValue((int)DxfCode.Start, "DIMENSION") }));
            if (res.Status != PromptStatus.OK || res.Value == null) return "未选择尺寸，退出。";
            return AvoidIds(doc, res.Value.GetObjectIds());
        }

        /// <summary>对给定尺寸做 CHDCHL 文字避让（供标注/断开/合并命令复用）。</summary>
        public static string AvoidIds(Document doc, IEnumerable<ObjectId> ids)
        {
            var ed = doc.Editor; var db = doc.Database;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var items = new List<TItem>(); int skipped = 0;
                foreach (ObjectId oid in ids)
                {
                    if (oid.IsErased || !(tr.GetObject(oid, OpenMode.ForRead) is Dimension dim)) { skipped++; continue; }
                    Point3d p1, p2, dl; Vector3d d;
                    if (dim is AlignedDimension ad) { p1 = ad.XLine1Point; p2 = ad.XLine2Point; dl = ad.DimLinePoint; d = p2 - p1; }
                    else if (dim is RotatedDimension rd)
                    { p1 = rd.XLine1Point; p2 = rd.XLine2Point; dl = rd.DimLinePoint; d = new Vector3d(Math.Cos(rd.Rotation), Math.Sin(rd.Rotation), 0); }
                    else { skipped++; continue; }
                    if (!Normalize(d, out d)) { skipped++; continue; }
                    if (d.X < -1e-9 || (Math.Abs(d.X) <= 1e-9 && d.Y < 0)) d = d.Negate();
                    var n = new Vector3d(-d.Y, d.X, 0);
                    double dsc = dim.Dimscale > 0 ? dim.Dimscale : (db.Dimscale > 0 ? db.Dimscale : 1);
                    double u1 = p1.X * d.X + p1.Y * d.Y, u2 = p2.X * d.X + p2.Y * d.Y;
                    var tp = dim.TextPosition;
                    double gap = Math.Abs(dim.Dimgap) * dsc;
                    items.Add(new TItem
                    {
                        Id = dim.ObjectId, Dir = d, Nor = n, Dsc = dsc, Gap = gap,
                        S = dl.X * n.X + dl.Y * n.Y, A = Math.Min(u1, u2), B = Math.Max(u1, u2),
                        W = TextWidth2(dim, db, dsc), H = EffectiveTextHeight(dim, db) * dsc,
                        TU = tp.X * d.X + tp.Y * d.Y, TV = tp.X * n.X + tp.Y * n.Y
                    });
                }

                // 同方向 + 同尺寸线 分组
                var lines = new List<List<TItem>>();
                foreach (var it in items.OrderBy(x => Math.Round(Math.Atan2(x.Dir.Y, x.Dir.X), 4)).ThenBy(x => x.S))
                {
                    var last = lines.LastOrDefault()?.Last();
                    if (last != null && (last.Dir - it.Dir).Length < AngTol && Math.Abs(last.S - it.S) < LineTol)
                        lines.Last().Add(it);
                    else lines.Add(new List<TItem> { it });
                }

                int moved = 0;
                foreach (var line in lines)
                {
                    var L = line.OrderBy(x => x.A).ToList();
                    foreach (var it in L) { it.NU = it.TU; it.NV = it.TV; }
                    int n = L.Count;
                    double[] PU = L.Select(x => x.TU).ToArray(), PV = L.Select(x => x.TV).ToArray();
                    bool HitAt(int i, double u, double v, int j) =>
                        Math.Abs(u - PU[j]) < 0.9 * (L[i].W + L[j].W) / 2 && Math.Abs(v - PV[j]) < 0.9 * L[i].H;
                    bool Fits(int i) => L[i].W <= L[i].B - L[i].A;
                    bool Ov(int i, int j) =>
                        (Math.Abs(L[i].TU - L[j].TU) < 0.9 * (L[i].W + L[j].W) / 2 && Math.Abs(L[i].TV - L[j].TV) < 0.9 * L[i].H) ||
                        ((!Fits(i) || !Fits(j)) && Math.Abs(L[i].TU - L[j].TU) < (L[i].W + L[j].W) / 2);
                    bool Free(int i, double u, double v, bool all)
                    {
                        for (int j = 0; j < n; j++)
                        {
                            if (j == i || (!all && Math.Abs(j - i) != 1)) continue;
                            if (HitAt(i, u, v, j)) return false;
                        }
                        return true;
                    }
                    bool Moved(int i) => PU[i] != L[i].TU || PV[i] != L[i].TV;
                    double Sg(int i) => L[i].TV >= L[i].S ? 1 : -1;

                    for (int k0 = 0; k0 < n; k0++)
                    {
                        int s0 = k0;
                        while (k0 + 1 < n && Ov(k0, k0 + 1)) k0++;
                        if (k0 == s0) continue;
                        var R = Enumerable.Range(s0, k0 - s0 + 1).ToList();
                        int f = R[0], l = R[R.Count - 1];
                        // 1) 串首移到左界线外、串尾移到右界线外（位置空才移）
                        if (!Fits(f) && Free(f, L[f].A - L[f].W / 2, L[f].TV, true)) PU[f] = L[f].A - L[f].W / 2;
                        if (!Fits(l) && Free(l, L[l].B + L[l].W / 2, L[l].TV, true)) PU[l] = L[l].B + L[l].W / 2;
                        // 2) 串中间：仍压字的交替 下移到尺寸线另一侧 / 上抬一行
                        int cnt = 0;
                        foreach (int i in R)
                        {
                            if (Fits(i) || i == f || i == l || Moved(i) || Free(i, PU[i], PV[i], false)) continue;
                            cnt++;
                            if (cnt % 2 == 1)
                            {
                                double v = L[i].TV - 1.732 * L[i].H * Sg(i);
                                if (Free(i, PU[i], v, true)) PV[i] = v;
                            }
                            else PV[i] = L[i].TV + 1.1 * L[i].H * Sg(i);
                        }
                        // 3) 串尾/串首挪不出去且仍压字：下移
                        foreach (int i in new[] { l, f })
                        {
                            if (Moved(i) || Free(i, PU[i], PV[i], false)) continue;
                            double v = L[i].TV - 1.732 * L[i].H * Sg(i);
                            if (Free(i, PU[i], v, true)) PV[i] = v;
                        }
                    }
                    for (int i = 0; i < n; i++) { L[i].NU = PU[i]; L[i].NV = PV[i]; }

                    bool Hit(TItem a, TItem b) =>
                        Math.Abs(a.NU - b.NU) < (a.W + b.W) / 2 - 1e-6 && Math.Abs(a.NV - b.NV) < (a.H + b.H) / 2 - 1e-6;
                    bool Crowd(int i) =>
                        (i > 0 && Math.Abs(L[i].TU - L[i - 1].TU) < (L[i].W + L[i - 1].W) / 2) ||
                        (i < L.Count - 1 && Math.Abs(L[i].TU - L[i + 1].TU) < (L[i].W + L[i + 1].W) / 2);

                    // 找出连续的“压字串”
                    int k = L.Count;   // v2.1：旧的串处理逻辑停用，已由上面的校准规则替代
                    while (k < L.Count)
                    {
                        if (!Crowd(k)) { k++; continue; }
                        int s = k; while (k + 1 < L.Count && Crowd(k + 1) &&
                            Math.Abs(L[k + 1].TU - L[k].TU) < (L[k + 1].W + L[k].W) / 2) k++;
                        int e = k; k++;
                        // 串内：文字放得下自己段的大尺寸不挪，其余参与避让
                        var run = Enumerable.Range(s, e - s + 1).Where(i => L[i].W > L[i].B - L[i].A).ToList();
                        if (run.Count == 0) run = new List<int> { e };
                        int alt = 0;
                        for (int j = 0; j < run.Count; j++)
                        {
                            var it = L[run[j]];
                            double above = it.TV - it.S;                       // 原文字中心距尺寸线（带符号）
                            double sg = above >= 0 ? 1 : -1;
                            var cands = new List<(double u, double v)>();
                            if (j == 0 && run.Count > 1) cands.Add((it.A - it.W / 2, it.TV));
                            if (j == run.Count - 1) cands.Add((it.B + it.W / 2, it.TV));
                            var mid = new[]
                            {
                                (it.TU, it.S - sg * (it.H / 2 + it.Gap * 0.83)),    // 尺寸线另一侧
                                (it.TU, it.TV + sg * (it.H + it.Gap * 0.25)),       // 上抬一行
                                (it.TU, it.TV),                                     // 原位
                            };
                            for (int q = 0; q < 3; q++) cands.Add(mid[(alt + q) % 3]);
                            var others = L.Where(o => o != it).ToList();
                            (double u, double v) pick = (it.TU, it.TV);
                            foreach (var c in cands)
                            {
                                it.NU = c.u; it.NV = c.v;
                                if (!others.Any(o => Hit(it, o))) { pick = c; break; }
                            }
                            it.NU = pick.u; it.NV = pick.v;
                            if (j > 0 || run.Count == 1) alt = (alt + 1) % 3;
                        }
                    }

                    foreach (var it in L)
                    {
                        if (Math.Abs(it.NU - it.TU) < 1e-6 && Math.Abs(it.NV - it.TV) < 1e-6) continue;
                        try
                        {
                            var dim = (Dimension)tr.GetObject(it.Id, OpenMode.ForWrite);
                            dim.Dimtmove = 2;   // 文字移动不加引线、不动尺寸线
                            dim.TextPosition = dim.TextPosition + it.Dir * (it.NU - it.TU) + it.Nor * (it.NV - it.TV);
                            moved++;
                        }
                        catch (Exception ex) { Trace.Log($"写回失败 {it.Id}", ex); }
                    }
                }
                tr.Commit();
                return $"共 {items.Count} 个线性尺寸，调整 {moved} 个压字文字" +
                       (skipped > 0 ? $"；跳过 {skipped} 个非线性尺寸" : "") + "。";
            }
        }

        private static bool Normalize(Vector3d v, out Vector3d unit)
        {
            double len = v.Length;
            if (len < 1e-12) { unit = Vector3d.XAxis; return false; }
            unit = v.DivideBy(len);
            return true;
        }
    }

    // ========================================================================
    //  UI → 命令上下文的待执行请求
    // ========================================================================
    public class PendingRequest
    {
        public double RowGapMm;
        public int Side;
    }

    // ========================================================================
    //  扩展入口
    // ========================================================================
    public class DimAvoidClass : IDTExtension, INotifyPropertyChanged
    {
        private static DimAvoidWindow _panelWindow;
        private ExtensionSettings _settings;
        private readonly string _settingsPath = ExtensionSettings.DefaultPath;

        // ---------------- IDTExtension 元数据 ----------------
        public string Guid => "3A8F5C21-9D47-4B62-B8A5-1E60C2D4F7A9";
        public Version LimitedVersion => new Version("4.0.0.0");
        public Version Version => new Version("1.1.0.0");
        public string Name => "尺寸避让";
        public string Description => "复刻探索者重叠处理：同线重叠尺寸自动错开排布";
        public string Author => "OranceTools";
        public string Copyright => "Ⓒ2026";
        public string Url => "";

        public UserControl HeaderView => null;
        public UserControl SettingView => new SettingsView(this);

        public RelayCommand Command => new RelayCommand((Action)delegate
        {
            var docWindow = DocumentTab.DocWindow;
            if (docWindow != null)
            {
                foreach (var popup in XamlTreeHelper.GetChildren<System.Windows.Controls.Primitives.Popup>(docWindow, "")
                         .Where(p => p.Name == "ExtensionListPop"))
                    popup.IsOpen = false;
            }
            ShowPanelCmd();
        });

        public ImageSource Icon => IconFactory.Create();
        public DrawingGroup IconDrawing => IconFactory.Drawing;

        private bool _isEnabled = true;
        public bool IsEnabled { get => _isEnabled; set { _isEnabled = value; RaisePropertyChanged(nameof(IsEnabled)); } }
        public string IconText { get; set; } = "";
        public string DxtFilePath { get; set; }
        public string Date { get; set; } = "2026/11/23";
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
        public DimAvoidClass()
        {
            _live++;
            _current = this;
            _settings = ExtensionSettings.Load(_settingsPath);
            Trace.Log($"================ 新实例 ctor (_live={_live}) ================");
            try
            {
                if (DocumentTab.DocWindow != null)
                    DocumentTab.DocWindow.Dispatcher.Invoke(Initial);
                else
                    Initial();
            }
            catch (Exception ex) { Trace.Log("ctor 异常", ex); }
        }

        // 多实例防护：Dispose 只在最后一个实例时注销命令
        private static int _live;
        private static DimAvoidClass _current;
        // v2.2：不再弹面板，参数定死，直接进入选择尺寸 → 文字避让
        private static void ShowPanelCmd() => _current?.RunPending();
        private static void ExecCmd() => _current?.RunPending();

        // v2.6：标注命令（快捷键来自设置）
        private static readonly List<string> _extraReg = new List<string>();
        internal static readonly (string Name, Action Act)[] ExtraDefs =
        {
            ("线性标注", DimCommands.Linear), ("对齐标注", DimCommands.Aligned),
            ("标注断开", DimCommands.Break), ("标注合并", DimCommands.Merge), ("标注样式", DimCommands.Style),
        };
        internal static string[] ExtraAliases(ExtensionSettings s) =>
            new[] { s.LinearAlias, s.AlignedAlias, s.BreakAlias, s.MergeAlias, s.StyleAlias };

        private static void UnregExtra()
        {
            foreach (var n in _extraReg) try { Utils.RemoveCommand("Duotab", n); } catch { }
            _extraReg.Clear();
        }

        private static void RegExtra(ExtensionSettings s)
        {
            UnregExtra();
            var al = ExtraAliases(s);
            for (int i = 0; i < ExtraDefs.Length; i++)
            {
                string n = ExtensionSettings.NormalizeAlias(al[i]); var act = ExtraDefs[i].Act;
                if (_extraReg.Contains(n) || n == QuickCommand.CurrentAlias) continue;
                try { Utils.RemoveCommand("Duotab", n); } catch { }
                try { Utils.AddCommand("Duotab", n, n, (CommandFlags)0, new CommandCallback(() => act())); _extraReg.Add(n); }
                catch (Exception ex) { Trace.Log("注册 " + n + " 失败", ex); }
            }
        }

        internal void SaveSettingsPublic(ExtensionSettings st) { _settings = st; _settings.Save(_settingsPath); }
        internal static void SaveDimLayer(string v)
        {
            var st = ExtensionSettings.Load(ExtensionSettings.DefaultPath); st.DimLayer = v ?? "";
            st.Save(ExtensionSettings.DefaultPath);
            if (_current != null) _current._settings = st;
        }
        internal static string CurrentDimLayer() => ExtensionSettings.Load(ExtensionSettings.DefaultPath).DimLayer ?? "";

        internal string[] ApplyExtraAliases(string[] raw)
        {
            _settings = GetSettings();
            var n = raw.Select(ExtensionSettings.NormalizeAlias).ToArray();
            _settings.LinearAlias = n[0]; _settings.AlignedAlias = n[1]; _settings.BreakAlias = n[2];
            _settings.MergeAlias = n[3]; _settings.StyleAlias = n[4];
            _settings.Save(_settingsPath);
            RegExtra(_settings);
            return n;
        }

        private const string InternalCommand = "Duotab_DimAvoid";      // 打开面板
        private const string ExecCommand = "Duotab_DimAvoidExec";      // 命令上下文执行

        private void Initial()
        {
            try
            {
                // (CommandFlags)0 = Modal；绝不用 64（NoPaperSpace，布局空间"未知命令"）
                Utils.AddCommand("Duotab", InternalCommand, InternalCommand, (CommandFlags)0,
                    new CommandCallback(ShowPanelCmd));
                Utils.AddCommand("Duotab", ExecCommand, ExecCommand, (CommandFlags)0,
                    new CommandCallback(ExecCmd));
                QuickCommand.Register(_settings.CommandAlias, ShowPanelCmd);
                // v2.3：线性/对齐/断开/合并（完成后自动文字避让）
                RegExtra(_settings);
                Trace.Log("命令注册完成");
            }
            catch (Exception ex) { Trace.Log("Initial 异常", ex); }
        }

        public void Dispose()
        {
            _live--;
            Trace.Log($"Dispose (_live={_live})");
            if (_live <= 0)
            {
                QuickCommand.Unregister();
                try { Utils.RemoveCommand("Duotab", InternalCommand); } catch { }
                try { Utils.RemoveCommand("Duotab", ExecCommand); } catch { }
                UnregExtra();
                _current = null;
            }
            if (_live <= 0) ClosePanel();
        }

        // ---------------- 面板 ----------------
        private void ShowPanel()
        {
            void Show()
            {
                if (_panelWindow == null)
                {
                    _panelWindow = new DimAvoidWindow
                    {
                        Title = "尺寸避让",
                        WindowStartupLocation = WindowStartupLocation.CenterScreen,
                        SizeToContent = SizeToContent.WidthAndHeight,
                        ResizeMode = ResizeMode.NoResize,
                        WindowStyle = WindowStyle.ToolWindow,
                        ShowInTaskbar = false
                    };
                    _panelWindow.Closed += (s, e) => _panelWindow = null;
                }
                _panelWindow.Show();
                _panelWindow.Activate();
            }

            if (DocumentTab.DocWindow != null) DocumentTab.DocWindow.Dispatcher.Invoke(Show);
            else Show();
        }

        private void ClosePanel()
        {
            var w = _panelWindow; _panelWindow = null;
            if (w != null) w.Dispatcher.Invoke(() => w.Close());
        }

        // ---------------- UI 只收集，命令上下文才执行 ----------------
        internal static void RequestRun(double rowGapMm, int side)
        {
            Pending = new PendingRequest { RowGapMm = rowGapMm, Side = side };
            Trace.Log($"RequestRun gap={rowGapMm} side={side}");
            CommandClick.SendCommand(ExecCommand, true);
        }

        public static PendingRequest Pending;

        private void RunPending()
        {
            var req = Pending; Pending = null;
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            double gap = req?.RowGapMm ?? _settings.RowGapMm;
            int side = req?.Side ?? _settings.Side;
            string msg = null;
            bool ok = true;
            try
            {
                using (doc.LockDocument())
                {
                    msg = DimAvoidEngine.RunTextAvoid(doc);   // v2.0：CHDCHL 文字避让
                }
                doc.Editor.WriteMessage("\n" + msg);
            }
            catch (Exception ex)
            {
                ok = false;
                msg = "执行失败：" + ex.Message;
                Trace.Log("RunPending 异常", ex);
                try { doc.Editor.WriteMessage("\n" + msg); } catch { }
            }
            if (_panelWindow != null && msg != null)
                _panelWindow.Report(msg, ok);
        }

        // ---------------- 设置 ----------------
        internal ExtensionSettings GetSettings()
        {
            _settings = ExtensionSettings.Load(_settingsPath);
            return _settings;
        }

        internal string ApplyAlias(string rawAlias)
        {
            _settings.CommandAlias = ExtensionSettings.NormalizeAlias(rawAlias);
            _settings.Save(_settingsPath);
            QuickCommand.Register(_settings.CommandAlias, ShowPanelCmd, force: true);
            return _settings.CommandAlias;
        }

        /// <summary>面板读当前设置（重新加载，含最近一次面板提交的参数）。</summary>
        internal static ExtensionSettings CurrentSettings()
        {
            return _current?._settings ?? ExtensionSettings.Load(ExtensionSettings.DefaultPath);
        }
    }

    // ========================================================================
    //  面板：排距 + 错开方向 + 执行按钮
    //  ========================================================================
    public class DimAvoidWindow : Window
    {
        private readonly TextBox _gapBox;
        private readonly RadioButton _down;
        private readonly RadioButton _up;
        private readonly TextBlock _feedback = new TextBlock { Margin = new Thickness(0, 4, 0, 0), Text = "", TextWrapping = TextWrapping.Wrap, MaxWidth = 300 };

        public DimAvoidWindow()
        {
            // 统一主题：自包含主题包（B 打底）+ 宿主字典（A 增强）
            global::DuotabUi.UiKit.MergeTheme(this);
            Background = DuotabUi.AppBackground;
            Content = BuildUi(out _gapBox, out _down, out _up);
            LoadSettings();
        }

        private UIElement BuildUi(out TextBox gapBox, out RadioButton down, out RadioButton up)
        {
            var root = new StackPanel { Margin = new Thickness(12) };

            // ---- 排距行 ----
            var rowGap = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            rowGap.Children.Add(DuotabUi.MakeLabel("排间距(毫米)："));
            gapBox = new TextBox
            {
                Width = 70,
                Height = 28,
                Text = "8",
                Margin = new Thickness(0, 0, 8, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
                ToolTip = "相邻两排尺寸线的间距（图纸毫米），实际位移 = 排间距 × DIMSCALE"
            };
            rowGap.Children.Add(gapBox);
            root.Children.Add(rowGap);

            // ---- 错开方向行 ----
            var rowSide = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            rowSide.Children.Add(DuotabUi.MakeLabel("错开方向："));
            var sidePanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            down = new RadioButton
            {
                Content = "向下/向右",
                GroupName = "side",
                IsChecked = true,
                Foreground = DuotabUi.ForegroundBrush,
                FocusVisualStyle = null,
                Margin = new Thickness(0, 0, 10, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
                ToolTip = "水平尺寸向下错开，垂直尺寸向右错开（同探索者默认）"
            };
            up = new RadioButton
            {
                Content = "向上/向左",
                GroupName = "side",
                Foreground = DuotabUi.ForegroundBrush,
                FocusVisualStyle = null,
                Margin = new Thickness(0, 0, 0, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
                ToolTip = "水平尺寸向上错开，垂直尺寸向左错开"
            };
            sidePanel.Children.Add(down);
            sidePanel.Children.Add(up);
            rowSide.Children.Add(sidePanel);
            root.Children.Add(rowSide);

            // ---- 执行按钮行 ----
            var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) };
            var run = DuotabUi.MakeButton("选择尺寸并避让", 120, "框选/点选尺寸，回车结束，重叠的尺寸自动错开排布");
            run.Click += (s, e) => Run();
            bar.Children.Add(run);
            var close = DuotabUi.MakeButton("关闭", 70, null, new Thickness(8, 0, 0, 0));
            close.Click += (s, e) => Close();
            bar.Children.Add(close);
            root.Children.Add(bar);

            root.Children.Add(_feedback);
            return root;
        }

        private void LoadSettings()
        {
            var s = DimAvoidClass.CurrentSettings();
            _gapBox.Text = s.RowGapMm.ToString("0.##", CultureInfo.InvariantCulture);
            if (s.Side > 0) _up.IsChecked = true; else _down.IsChecked = true;
        }

        private bool TryCollect(out double gap, out int side)
        {
            gap = 8; side = -1;
            if (!double.TryParse(_gapBox.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out gap)
                || gap <= 0 || gap > 10000)
            {
                _feedback.Foreground = DuotabUi.StatusRed;
                _feedback.Text = "排间距需为 0~10000 的数字（毫米）。";
                return false;
            }
            side = _up.IsChecked == true ? 1 : -1;

            // 参数写回持久化设置
            try
            {
                var s = DimAvoidClass.CurrentSettings();
                s.RowGapMm = gap;
                s.Side = side;
                s.Save(ExtensionSettings.DefaultPath);
            }
            catch { }
            return true;
        }

        private void Run()
        {
            if (!TryCollect(out var gap, out var side)) return;
            _feedback.Foreground = DuotabUi.SubForeground;
            _feedback.Text = "请在 CAD 图形区框选尺寸，回车结束…";
            DimAvoidClass.RequestRun(gap, side);
        }

        /// <summary>命令上下文执行完回写提示（窗口开着时）。</summary>
        public void Report(string msg, bool ok)
        {
            try { Dispatcher.Invoke(() => { _feedback.Foreground = ok ? DuotabUi.StatusGreen : DuotabUi.StatusRed; _feedback.Text = msg; }); }
            catch { }
        }
    }

    // ========================================================================
    //  Duotab UI 样式基准（duotab-dtx-dev skill / ui-style-baseline.md）
    //  ========================================================================
    internal static class DuotabUi
    {
        public static readonly SolidColorBrush AppBackground = Freeze(0xF0, 0xF0, 0xF0);
        public static readonly SolidColorBrush NormalBackground = Freeze(0xFB, 0xFB, 0xFB);
        public static readonly SolidColorBrush NormalBorder = Freeze(0xE5, 0xE5, 0xE5);
        public static readonly SolidColorBrush HoverBackground = Freeze(0xF6, 0xF6, 0xF6);
        public static readonly SolidColorBrush PressedBackground = Freeze(0xF0, 0xF0, 0xF0);
        public static readonly SolidColorBrush SubForeground = Freeze(0x80, 0x80, 0x80);
        public static readonly SolidColorBrush WeakForeground = Freeze(0xC1, 0xC1, 0xC1);
        public static readonly SolidColorBrush ForegroundBrush = Freeze(0x00, 0x00, 0x00);
        public static readonly SolidColorBrush StatusRed = Freeze(0xD1, 0x34, 0x38);
        public static readonly SolidColorBrush StatusGreen = Freeze(0x16, 0x5A, 0x35);

        private static SolidColorBrush Freeze(byte r, byte g, byte b)
        {
            var b2 = new SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
            b2.Freeze();
            return b2;
        }

        private static ControlTemplate _buttonTemplate;

        /// <summary>基准按钮模板（圆角 5，悬停/按压/禁用三态，FocusVisualStyle=null）。</summary>
        public static ControlTemplate ButtonTemplate()
        {
            if (_buttonTemplate != null) return _buttonTemplate;

            var fBorder = new FrameworkElementFactory(typeof(Border), "Bd");
            fBorder.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            fBorder.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
            fBorder.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            fBorder.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
            fBorder.SetValue(Border.SnapsToDevicePixelsProperty, true);

            var fPresenter = new FrameworkElementFactory(typeof(ContentPresenter));
            fPresenter.SetValue(FrameworkElement.HorizontalAlignmentProperty,
                new TemplateBindingExtension(Control.HorizontalContentAlignmentProperty));
            fPresenter.SetValue(FrameworkElement.VerticalAlignmentProperty,
                new TemplateBindingExtension(Control.VerticalContentAlignmentProperty));
            fPresenter.SetValue(ContentPresenter.RecognizesAccessKeyProperty, true);
            fBorder.AppendChild(fPresenter);

            var t = new ControlTemplate(typeof(Button)) { VisualTree = fBorder };

            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BackgroundProperty, HoverBackground, "Bd"));
            t.Triggers.Add(hover);

            var pressed = new Trigger { Property = Button.IsPressedProperty, Value = true };
            pressed.Setters.Add(new Setter(Border.BackgroundProperty, PressedBackground, "Bd"));
            t.Triggers.Add(pressed);

            var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            disabled.Setters.Add(new Setter(Control.ForegroundProperty, global::DuotabUi.UiKit.WeakForeground));
            t.Triggers.Add(disabled);

            t.Seal();
            _buttonTemplate = t;
            return t;
        }

        public static Button MakeButton(string content, double width = double.NaN,
            string toolTip = null, Thickness? margin = null)
        {
            var b = new Button
            {
                Content = content,
                Height = 28,
                FocusVisualStyle = null,
                Template = ButtonTemplate(),
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Foreground = ForegroundBrush,
                Background = NormalBackground,
                BorderBrush = NormalBorder,
                ToolTip = toolTip
            };
            if (!double.IsNaN(width)) b.Width = width;
            if (margin.HasValue) b.Margin = margin.Value;
            return b;
        }

        public static TextBlock MakeLabel(string text)
            => new TextBlock
            {
                Text = text,
                FontSize = 12,
                Foreground = SubForeground,
                VerticalAlignment = VerticalAlignment.Center
            };
    }

    // ========================================================================
    //  设置页：快捷命令别名 + 「应用」
    //  ========================================================================
    public class SettingsView : UserControl
    {
        private readonly DimAvoidClass _ext;
        private TextBox _aliasBox;
        private readonly TextBlock _aliasFeedback = new TextBlock { Margin = new Thickness(0, 4, 0, 0), Text = "" };
        private TextBox[] _extraBoxes;
        private ComboBox _layerBox;
        private List<string> _allLayers;
        private bool _filtering;
        private readonly TextBlock _layerFeedback = new TextBlock { Margin = new Thickness(0, 4, 0, 0), Text = "" };

        private void ReloadLayers()
        {
            _allLayers = LayerSource.Load();
            FilterLayers();
        }

        private void FilterLayers()
        {
            if (_filtering || _layerBox == null) return;
            if (_allLayers == null) _allLayers = LayerSource.Load();
            _filtering = true;
            try
            {
                string t = (_layerBox.Text ?? "").Trim();
                if (t.StartsWith("★ ")) t = t.Substring(2);
                var items = _allLayers.Where(n => t == "" || n.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0
                                                 || (n.StartsWith("★ ") && n.Substring(2).Equals(t, StringComparison.OrdinalIgnoreCase))).ToList();
                string keep = _layerBox.Text;
                _layerBox.ItemsSource = items;
                _layerBox.Text = keep;
                if (_layerBox.Template?.FindName("PART_EditableTextBox", _layerBox) is TextBox tb) tb.CaretIndex = keep?.Length ?? 0;
                if (_layerBox.IsKeyboardFocusWithin && items.Count > 0) _layerBox.IsDropDownOpen = true;
            }
            finally { _filtering = false; }
        }
        private readonly TextBlock _extraFeedback = new TextBlock { Margin = new Thickness(0, 4, 0, 0), Text = "" };

        public SettingsView(DimAvoidClass ext)
        {
            // 统一主题：自包含主题包（B 打底）+ 宿主字典（A 增强）
            global::DuotabUi.UiKit.MergeTheme(this);
            _ext = ext;
            Content = BuildUi();
        }

        private UIElement BuildUi()
        {
            var root = new StackPanel { Margin = new Thickness(4) };

            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(DuotabUi.MakeLabel("快捷命令："));
            _aliasBox = new TextBox
            {
                Width = 120,
                Height = 28,
                Text = _ext.GetSettings().CommandAlias ?? "CC",
                Margin = new Thickness(0, 0, 8, 0),
                VerticalContentAlignment = VerticalAlignment.Center
            };
            row.Children.Add(_aliasBox);
            var apply = DuotabUi.MakeButton("应用", 64, "立即生效：规范化并注册该快捷命令（模型/布局空间均可）");
            apply.Click += (s, e) => ApplyAlias();
            row.Children.Add(apply);
            root.Children.Add(row);
            root.Children.Add(_aliasFeedback);

            // v2.6：标注命令快捷键
            var cur = DimAvoidClass.ExtraAliases(_ext.GetSettings());
            _extraBoxes = new TextBox[DimAvoidClass.ExtraDefs.Length];
            root.Children.Add(new TextBlock { Text = "标注命令快捷键：", Margin = new Thickness(0, 10, 0, 4), Foreground = DuotabUi.ForegroundBrush });
            for (int i = 0; i < _extraBoxes.Length; i++)
            {
                var r = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
                r.Children.Add(new TextBlock { Text = DimAvoidClass.ExtraDefs[i].Name + "：", Width = 80, VerticalAlignment = VerticalAlignment.Center, Foreground = DuotabUi.ForegroundBrush });
                _extraBoxes[i] = new TextBox { Width = 120, Height = 28, Text = cur[i], VerticalContentAlignment = VerticalAlignment.Center };
                r.Children.Add(_extraBoxes[i]);
                root.Children.Add(r);
            }
            var apply2 = DuotabUi.MakeButton("应用", 64, "立即生效（模型/布局空间均可）");
            apply2.Margin = new Thickness(80, 6, 0, 0); apply2.HorizontalAlignment = HorizontalAlignment.Left;
            apply2.Click += (s2, e2) =>
            {
                try
                {
                    var n = _ext.ApplyExtraAliases(_extraBoxes.Select(b => b.Text).ToArray());
                    for (int i = 0; i < n.Length; i++) _extraBoxes[i].Text = n[i];
                    _extraFeedback.Foreground = DuotabUi.StatusGreen;
                    _extraFeedback.Text = "已生效：" + string.Join("、", n.Select((a, i) => DimAvoidClass.ExtraDefs[i].Name + " " + a));
                }
                catch (Exception ex) { _extraFeedback.Foreground = DuotabUi.StatusRed; _extraFeedback.Text = "应用失败：" + ex.Message; }
            };
            root.Children.Add(apply2);
            root.Children.Add(_extraFeedback);

            // v2.7：标注图层（可搜索；联动 LayerState.dtx 的图层状态记录）
            root.Children.Add(new TextBlock { Text = "标注图层：", Margin = new Thickness(0, 10, 0, 4), Foreground = DuotabUi.ForegroundBrush });
            var lr = new StackPanel { Orientation = Orientation.Horizontal };
            _layerBox = new ComboBox { Width = 200, Height = 28, IsEditable = true, IsTextSearchEnabled = false, StaysOpenOnEdit = true, Text = _ext.GetSettings().DimLayer ?? "" };
            _layerBox.ToolTip = "留空 = 使用当前图层；输入文字可筛选；不存在的图层标注时自动新建";
            _layerBox.DropDownOpened += (s3, e3) => { if (_allLayers == null) ReloadLayers(); };
            _layerBox.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent,
                new TextChangedEventHandler((s3, e3) => FilterLayers()));
            lr.Children.Add(_layerBox);
            var refresh = DuotabUi.MakeButton("刷新", 50, "重新读取当前图纸图层与 LayerState 记录");
            refresh.Margin = new Thickness(6, 0, 0, 0);
            refresh.Click += (s3, e3) => { ReloadLayers(); _layerBox.IsDropDownOpen = true; };
            lr.Children.Add(refresh);
            var apply3 = DuotabUi.MakeButton("应用", 64, "保存标注图层");
            apply3.Margin = new Thickness(6, 0, 0, 0);
            apply3.Click += (s3, e3) =>
            {
                string v = (_layerBox.Text ?? "").Trim();
                if (v.StartsWith("★ ")) v = v.Substring(2);
                var st = _ext.GetSettings(); st.DimLayer = v; _ext.SaveSettingsPublic(st);
                _layerBox.Text = v;
                _layerFeedback.Foreground = DuotabUi.StatusGreen;
                _layerFeedback.Text = v == "" ? "已生效：标注放在当前图层。" : $"已生效：标注放到图层 {v}。";
            };
            lr.Children.Add(apply3);
            root.Children.Add(lr);
            root.Children.Add(_layerFeedback);
            return root;
        }

        private void ApplyAlias()
        {
            try
            {
                string alias = _ext.ApplyAlias(_aliasBox.Text);
                _aliasBox.Text = alias;
                _aliasFeedback.Foreground = DuotabUi.StatusGreen;
                _aliasFeedback.Text = $"已生效：在 CAD 命令行输入 {alias} 回车即可打开面板。";
            }
            catch (Exception ex)
            {
                _aliasFeedback.Foreground = DuotabUi.StatusRed;
                _aliasFeedback.Text = "应用失败：" + ex.Message;
            }
        }
    }

    // ========================================================================
    //  图标：两排错开的尺寸线（复刻功能意象）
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
            void Tick(double x, double y1, double y2, Pen pen)
                => g.Children.Add(new GeometryDrawing
                {
                    Geometry = Geometry.Parse($"M{x},{y1} L{x},{y2}"),
                    Pen = pen
                });
            void HLine(double x1, double x2, double y, Pen pen)
                => g.Children.Add(new GeometryDrawing
                {
                    Geometry = Geometry.Parse($"M{x1},{y} L{x2},{y}"),
                    Pen = pen
                });

            var penDim = new Pen(BrushOf("#FF2C6CB0"), 1.4); penDim.Freeze();
            var penTick = new Pen(BrushOf("#FF2C6CB0"), 1.1); penTick.Freeze();
            var penDim2 = new Pen(BrushOf("#FFE58A2C"), 1.4); penDim2.Freeze();

            // 首排
            HLine(5, 23, 10, penDim);
            Tick(5, 7, 13, penTick); Tick(14, 7, 13, penTick); Tick(23, 7, 13, penTick);
            // 第二排（错开）
            HLine(14, 23, 17, penDim2);
            Tick(14, 14, 20, penTick); Tick(23, 14, 20, penTick);

            g.Freeze();
            _group = g;

            var img = new DrawingImage(g);
            img.Freeze();
            _image = img;
        }

        private static SolidColorBrush BrushOf(string hex)
        {
            var b = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }
    }
}

namespace DimAvoidExt
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.AutoCAD.DatabaseServices;

    /// <summary>
    /// 图层来源：当前图纸图层表 + LayerState.dtx 保存在图里的图层状态记录
    /// （命名字典 ORANCE_LAYER_STATE，XRecord LSLOT1..10，code 3 = 图层名）。
    /// LayerState 记录里有、当前图纸已删的图层，以 "★ " 前缀列出。
    /// </summary>
    [System.Runtime.Serialization.DataContract]
    internal class LmLayer
    {
        [System.Runtime.Serialization.DataMember] public string Group { get; set; }
        [System.Runtime.Serialization.DataMember] public string Name { get; set; }
        [System.Runtime.Serialization.DataMember] public string Linetype { get; set; }
        [System.Runtime.Serialization.DataMember] public short ColorIndex { get; set; } = 7;
        [System.Runtime.Serialization.DataMember] public bool Plottable { get; set; } = true;
        [System.Runtime.Serialization.DataMember] public string Description { get; set; }
    }
    [System.Runtime.Serialization.DataContract]
    internal class LmSettings
    {
        [System.Runtime.Serialization.DataMember] public List<LmLayer> Layers { get; set; }
    }

    internal static class LayerSource
    {
        /// <summary>LayerManager.dtx 图层预设：%LocalAppData%\\LayerManagerExt\\settings.json 的 Layers。</summary>
        public static List<LmLayer> Presets()
        {
            try
            {
                string f = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LayerManagerExt", "settings.json");
                if (!System.IO.File.Exists(f)) return new List<LmLayer>();
                using (var ms = new System.IO.MemoryStream(System.Text.Encoding.UTF8.GetBytes(System.IO.File.ReadAllText(f))))
                {
                    var o = (LmSettings)new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(LmSettings)).ReadObject(ms);
                    return (o?.Layers ?? new List<LmLayer>()).Where(x => !string.IsNullOrWhiteSpace(x.Name)).ToList();
                }
            }
            catch { return new List<LmLayer>(); }
        }

        public static List<string> Load()
        {
            var cur = new List<string>(); var ls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
                if (doc == null) return cur;
                var db = doc.Database;
                using (doc.LockDocument())
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                    foreach (ObjectId id in lt)
                    {
                        var r = (LayerTableRecord)tr.GetObject(id, OpenMode.ForRead);
                        if (!r.IsDependent) cur.Add(r.Name);
                    }
                    var nod = (DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead);
                    if (nod.Contains("ORANCE_LAYER_STATE"))
                    {
                        var d = (DBDictionary)tr.GetObject(nod.GetAt("ORANCE_LAYER_STATE"), OpenMode.ForRead);
                        foreach (DBDictionaryEntry e in d)
                        {
                            if (!(tr.GetObject(e.Value, OpenMode.ForRead) is Xrecord xr) || xr.Data == null) continue;
                            foreach (TypedValue tv in xr.Data.AsArray())
                                if (tv.TypeCode == 3 && tv.Value is string n && n != "") ls.Add(n);
                        }
                    }
                    tr.Commit();
                }
            }
            catch { }
            cur.Sort(StringComparer.OrdinalIgnoreCase);
            var set = new HashSet<string>(cur, StringComparer.OrdinalIgnoreCase);
            foreach (var pz in Presets()) ls.Add(pz.Name.Trim());
            var extra = ls.Where(n => !set.Contains(n)).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).Select(n => "★ " + n);
            return cur.Concat(extra).ToList();
        }

        /// <summary>确保图层存在（不存在则新建，颜色取 LayerState 记录或默认 7）。</summary>
        public static ObjectId Ensure(Transaction tr, Database db, string name)
        {
            var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (lt.Has(name)) return lt[name];
            short aci = 7; string ltName = null; bool plot = true; string desc = null;
            var pre = Presets().FirstOrDefault(x => string.Equals(x.Name.Trim(), name, StringComparison.OrdinalIgnoreCase));
            if (pre != null) { aci = pre.ColorIndex; ltName = pre.Linetype; plot = pre.Plottable; desc = pre.Description; goto done; }
            try
            {
                var nod = (DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead);
                if (nod.Contains("ORANCE_LAYER_STATE"))
                {
                    var d = (DBDictionary)tr.GetObject(nod.GetAt("ORANCE_LAYER_STATE"), OpenMode.ForRead);
                    foreach (DBDictionaryEntry e in d)
                    {
                        if (!(tr.GetObject(e.Value, OpenMode.ForRead) is Xrecord xr) || xr.Data == null) continue;
                        bool hit = false;
                        foreach (TypedValue tv in xr.Data.AsArray())
                        {
                            if (tv.TypeCode == 3) hit = string.Equals(tv.Value as string, name, StringComparison.OrdinalIgnoreCase);
                            else if (hit && tv.TypeCode == 62) { aci = Math.Abs(Convert.ToInt16(tv.Value)); goto done; }
                        }
                    }
                }
            }
            catch { }
            done:
            var rec = new LayerTableRecord { Name = name, Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci, aci == 0 ? (short)7 : aci) };
            rec.IsPlottable = plot;
            if (!string.IsNullOrEmpty(desc)) rec.Description = desc;
            if (!string.IsNullOrEmpty(ltName))
            {
                var ltt = (LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForRead);
                if (!ltt.Has(ltName)) { try { db.LoadLineTypeFile(ltName, "acadiso.lin"); } catch { } }
                if (ltt.Has(ltName)) rec.LinetypeObjectId = ltt[ltName];
            }
            lt.UpgradeOpen();
            var id = lt.Add(rec); tr.AddNewlyCreatedDBObject(rec, true);
            return id;
        }
    }
}
