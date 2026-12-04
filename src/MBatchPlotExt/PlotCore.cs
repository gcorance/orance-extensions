// ============================================================================
//  MBatchPlotExt —— 打印核心（参照 M-BatchPlot BPHelp.pdf 功能重写，托管 API）
//  · 图框识别：矩形(闭合4点PLine)/图块/外部参照，去重去内含
//  · 纸张判定：范围尺寸/比例（图块考虑缩放），匹配 PC3 标准纸张
//  · PlotEngine 输出 PDF/DWF/PNG/JPG/PLT；PDF 可用 iTextSharp 合并并写书签
// ============================================================================

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.PlottingServices;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace MBatchPlotExt
{
    internal static class Trace
    {
        private static readonly string P = Path.Combine(Path.GetTempPath(), "MBatchPlotExt_trace.log");
        public static void Log(string m, Exception ex = null)
        {
            try { File.AppendAllText(P, $"{DateTime.Now:HH:mm:ss.fff}  {m}" + (ex != null ? "\n    " + ex : "") + "\n"); } catch { }
        }
    }

    public enum OutType { PDF, DWF, PNG, JPG, PLT }

    /// <summary>全局打印设置（持久化到 %APPDATA%\MBatchPlotExt\settings.ini）。</summary>
    public class PlotOptions
    {
        public OutType Type = OutType.PDF;
        public string StyleSheet = "monochrome.ctb";
        public double Scale = 1;          // 打印比例 1:Scale
        public double Margin = 0;          // 周边留白 mm（正=放大纸张，负=缩比例）
        public string OutDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "BatchPlot");
        public bool MergePdf = false;
        public bool OpenAfter = true;
        public bool DetectRect = true, DetectBlock = true, DetectXref = true;
        public double MinSize = 50;        // 过滤：小于该纸张尺寸(mm)的框忽略
        public string Prefix = "", Suffix = "";
        public int SortMode = 0;           // 0 从左到右从上到下 1 从上到下从左到右 2 选择顺序
        public bool PlotLineweights = true;

        static string F => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MBatchPlotExt", "settings.ini");
        public static PlotOptions Load()
        {
            var o = new PlotOptions();
            try
            {
                if (!File.Exists(F)) return o;
                foreach (var l in File.ReadAllLines(F))
                {
                    int i = l.IndexOf('='); if (i < 0) continue;
                    var k = l.Substring(0, i); var v = l.Substring(i + 1);
                    var fi = typeof(PlotOptions).GetField(k); if (fi == null) continue;
                    if (fi.FieldType == typeof(string)) fi.SetValue(o, v);
                    else if (fi.FieldType == typeof(double)) fi.SetValue(o, double.Parse(v, System.Globalization.CultureInfo.InvariantCulture));
                    else if (fi.FieldType == typeof(int)) fi.SetValue(o, int.Parse(v));
                    else if (fi.FieldType == typeof(bool)) fi.SetValue(o, v == "1");
                    else if (fi.FieldType == typeof(OutType)) fi.SetValue(o, Enum.Parse(typeof(OutType), v));
                }
            }
            catch (Exception ex) { Trace.Log("Load opts", ex); }
            return o;
        }
        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(F));
                File.WriteAllLines(F, typeof(PlotOptions).GetFields().Select(f =>
                {
                    var v = f.GetValue(this);
                    string s = v is bool b ? (b ? "1" : "0") : v is double d ? d.ToString(System.Globalization.CultureInfo.InvariantCulture) : v?.ToString();
                    return f.Name + "=" + s;
                }));
            }
            catch (Exception ex) { Trace.Log("Save opts", ex); }
        }
    }

    /// <summary>一张待打印图纸（批量列表的一行）。</summary>
    public partial class Sheet : System.ComponentModel.INotifyPropertyChanged
    {
        public int Index { get; set; }
        public string LayoutName { get; set; } = "Model";
        public Point3d Min, Max;           // WCS（模型）或布局纸空间坐标
        public double BlockScale = 1;      // 图块缩放（用于纸张判定）
        string _file, _paper, _note = "";
        double _scale;
        public string FileName { get => _file; set { _file = value; On(nameof(FileName)); } }
        public string Paper { get => _paper; set { _paper = value; On(nameof(Paper)); } }
        public double Scale { get => _scale; set { _scale = value; On(nameof(Scale)); On(nameof(PaperSize)); } }
        public string Note { get => _note; set { _note = value; On(nameof(Note)); } }
        public string Source { get; set; } = "";
        public bool Selected { get; set; } = true;
        public double W => (Max.X - Min.X) / Scale;
        public double H => (Max.Y - Min.Y) / Scale;
        public string PaperSize => $"{Math.Round(W)}x{Math.Round(H)}";
        public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
        void On(string n) => PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(n));
    }

    internal static class FrameFinder
    {
        /// <summary>从选择集中识别图框（矩形/图块/外部参照），去重、去内含后排序。</summary>
        public static List<Sheet> Find(Transaction tr, IEnumerable<ObjectId> ids, PlotOptions o, string layout)
        {
            var list = new List<Sheet>();
            foreach (var id in ids)
            {
                var ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                if (ent == null) continue;
                try
                {
                    if (ent is Polyline pl && o.DetectRect && IsRect(pl))
                    {
                        var e = pl.GeometricExtents;
                        list.Add(new Sheet { Min = e.MinPoint, Max = e.MaxPoint, Source = "矩形", LayoutName = layout });
                    }
                    else if (ent is BlockReference br)
                    {
                        var btr = (BlockTableRecord)tr.GetObject(br.BlockTableRecord, OpenMode.ForRead);
                        bool xr = btr.IsFromExternalReference;
                        if ((xr && !o.DetectXref) || (!xr && !o.DetectBlock)) continue;
                        var e = br.GeometricExtents;
                        var s = Math.Abs(br.ScaleFactors.X);
                        list.Add(new Sheet { Min = e.MinPoint, Max = e.MaxPoint, BlockScale = s <= 0 ? 1 : s,
                            Source = (xr ? "外参:" : "图块:") + (br.IsDynamicBlock ? ((BlockTableRecord)tr.GetObject(br.DynamicBlockTableRecord, OpenMode.ForRead)).Name : btr.Name), LayoutName = layout });
                    }
                }
                catch (Exception ex) { Trace.Log("Find entity", ex); }
            }
            // 去重 / 去内含（被其他框包含的框删除）
            var res = new List<Sheet>();
            foreach (var a in list.OrderByDescending(x => (x.Max.X - x.Min.X) * (x.Max.Y - x.Min.Y)))
            {
                if (res.Any(b => Inside(a, b))) continue;
                res.Add(a);
            }
            // 尺寸过滤
            res = res.Where(x => Math.Max((x.Max.X - x.Min.X), (x.Max.Y - x.Min.Y)) / (o.Scale * x.BlockScale / x.BlockScale) >= 0).ToList();
            return Sort(res, o.SortMode);
        }

        public static List<Sheet> Sort(List<Sheet> s, int mode)
        {
            if (mode == 2) return s;
            double tol = s.Count == 0 ? 1 : s.Average(x => x.Max.Y - x.Min.Y) * 0.5;
            if (mode == 0) // 先行（上到下）后列（左到右）
                return s.OrderByDescending(x => Math.Round(x.Max.Y / tol)).ThenBy(x => x.Min.X).ToList();
            double tx = s.Count == 0 ? 1 : s.Average(x => x.Max.X - x.Min.X) * 0.5;
            return s.OrderBy(x => Math.Round(x.Min.X / tx)).ThenByDescending(x => x.Max.Y).ToList();
        }

        static bool Inside(Sheet a, Sheet b)
        {
            double t = Math.Max(1e-6, (b.Max.X - b.Min.X) * 1e-4);
            return a.Min.X >= b.Min.X - t && a.Min.Y >= b.Min.Y - t && a.Max.X <= b.Max.X + t && a.Max.Y <= b.Max.Y + t;
        }

        static bool IsRect(Polyline pl)
        {
            int n = pl.NumberOfVertices;
            if (!(pl.Closed || (n == 5 && pl.GetPoint2dAt(0).GetDistanceTo(pl.GetPoint2dAt(4)) < 1e-6))) return false;
            if (n != 4 && n != 5) return false;
            for (int i = 0; i < 4; i++)
            {
                if (Math.Abs(pl.GetBulgeAt(i)) > 1e-9) return false;
                var p0 = pl.GetPoint2dAt(i); var p1 = pl.GetPoint2dAt((i + 1) % 4); var p2 = pl.GetPoint2dAt((i + 2) % 4);
                var v1 = p1 - p0; var v2 = p2 - p1;
                if (Math.Abs(v1.DotProduct(v2)) > 1e-6 * v1.Length * v2.Length) return false;
            }
            return true;
        }
    }

    internal static class Plotter
    {
        public static string Device(OutType t)
        {
            switch (t)
            {
                case OutType.DWF: return "DWF6 ePlot.pc3";
                case OutType.PNG: return "PublishToWeb PNG.pc3";
                case OutType.JPG: return "PublishToWeb JPG.pc3";
                case OutType.PLT: return "DWF6 ePlot.pc3";
                default: return "DWG To PDF.pc3";
            }
        }
        public static string Ext(OutType t) => t == OutType.PLT ? ".plt" : "." + t.ToString().ToLower();

        static readonly Dictionary<string, List<(string name, double w, double h)>> MediaCache = new Dictionary<string, List<(string, double, double)>>();

        /// <summary>列出设备全部纸张及其可打印尺寸（mm，按纵向 w≤h 规范化）。</summary>
        public static List<(string name, double w, double h)> Media(string device)
        {
            if (MediaCache.TryGetValue(device, out var c)) return c;
            var res = new List<(string, double, double)>();
            var psv = PlotSettingsValidator.Current;
            using (var ps = new PlotSettings(true))
            {
                psv.SetPlotConfigurationName(ps, device, null);
                psv.RefreshLists(ps);
                foreach (string m in psv.GetCanonicalMediaNameList(ps))
                {
                    try
                    {
                        psv.SetCanonicalMediaName(ps, m);
                        psv.SetPlotPaperUnits(ps, PlotPaperUnit.Millimeters);
                        var sz = ps.PlotPaperSize;
                        double a = Math.Min(sz.X, sz.Y), b = Math.Max(sz.X, sz.Y);
                        if (a > 0) res.Add((m, a, b));
                    }
                    catch { }
                }
            }
            MediaCache[device] = res;
            return res;
        }

        /// <summary>按纸张尺寸匹配最接近的标准纸张（容差 2%）；匹配不到取能装下的最小纸张。</summary>
        public static string MatchMedia(string device, double w, double h, out string display)
        {
            double a = Math.Min(w, h), b = Math.Max(w, h);
            var m = Media(device);
            var best = m.Where(x => Math.Abs(x.w - a) <= a * 0.02 + 1 && Math.Abs(x.h - b) <= b * 0.02 + 1)
                        .OrderBy(x => Math.Abs(x.w - a) + Math.Abs(x.h - b)).FirstOrDefault();
            if (best.name == null)
                best = m.Where(x => x.w >= a - 1 && x.h >= b - 1).OrderBy(x => x.w * x.h).FirstOrDefault();
            if (best.name == null) best = m.OrderByDescending(x => x.w * x.h).FirstOrDefault();
            display = best.name == null ? "" : PaperLabel(best.w, best.h);
            return best.name;
        }

        public static string PaperLabel(double w, double h)
        {
            double a = Math.Min(w, h), b = Math.Max(w, h);
            string[] n = { "A0", "A1", "A2", "A3", "A4" };
            double[,] s = { { 841, 1189 }, { 594, 841 }, { 420, 594 }, { 297, 420 }, { 210, 297 } };
            for (int i = 0; i < 5; i++)
            {
                if (Math.Abs(a - s[i, 0]) < 3)
                {
                    if (Math.Abs(b - s[i, 1]) < 3) return n[i];
                    double k = b / s[i, 1]; return n[i] + "+" + Math.Round((k - 1) * 4) / 4;
                }
            }
            return $"{Math.Round(a)}x{Math.Round(b)}";
        }

        /// <summary>批量打印。必须在命令上下文 + 文档锁内调用。返回生成的文件列表。</summary>
        public static List<string> Plot(Document doc, IList<Sheet> sheets, PlotOptions o)
        {
            var outFiles = new List<string>();
            if (sheets.Count == 0) return outFiles;
            Directory.CreateDirectory(o.OutDir);
            short bgp = (short)AcApp.GetSystemVariable("BACKGROUNDPLOT");
            AcApp.SetSystemVariable("BACKGROUNDPLOT", 0);
            var db = doc.Database; var ed = doc.Editor;
            string device = Device(o.Type);
            try
            {
                if (PlotFactory.ProcessPlotState != ProcessPlotState.NotPlotting)
                { ed.WriteMessage("\n另一个打印任务正在进行。"); return outFiles; }
                using (var tr = db.TransactionManager.StartTransaction())
                using (var pe = PlotFactory.CreatePublishEngine())
                using (var prog = new PlotProgressDialog(false, sheets.Count, true))
                {
                    prog.set_PlotMsgString(PlotMessageIndex.DialogTitle, "批量打印");
                    prog.set_PlotMsgString(PlotMessageIndex.CancelJobButtonMessage, "取消");
                    prog.LowerPlotProgressRange = 0; prog.UpperPlotProgressRange = 100;
                    prog.OnBeginPlot(); prog.IsVisible = true;
                    pe.BeginPlot(prog, null);
                    var lm = LayoutManager.Current;
                    for (int i = 0; i < sheets.Count; i++)
                    {
                        if (prog.IsPlotCancelled) break;
                        var s = sheets[i];
                        var file = Path.Combine(o.OutDir, Safe(s.FileName) + Ext(o.Type));
                        if (o.MergePdf && o.Type == OutType.PDF)
                            file = Path.Combine(Path.GetTempPath(), "MBP_" + Guid.NewGuid().ToString("N") + ".pdf");
                        ObjectId lid = lm.GetLayoutId(s.LayoutName);
                        if (lid.IsNull) lid = lm.GetLayoutId(lm.CurrentLayout);
                        var lo = (Layout)tr.GetObject(lid, OpenMode.ForRead);
                        var pi = new PlotInfo { Layout = lid };
                        var ps = new PlotSettings(lo.ModelType);
                        ps.CopyFrom(lo);
                        var psv = PlotSettingsValidator.Current;
                        double w = s.W, h = s.H;
                        if (o.Margin > 0) { w += 2 * o.Margin; h += 2 * o.Margin; }
                        string media = MatchMedia(device, w, h, out _);
                        psv.SetPlotConfigurationName(ps, device, media);
                        psv.SetPlotPaperUnits(ps, PlotPaperUnit.Millimeters);
                        // 窗口范围：模型空间需 DCS（俯视时与 WCS 一致），布局为纸空间坐标
                        var win = new Extents2d(s.Min.X, s.Min.Y, s.Max.X, s.Max.Y);
                        if (lo.ModelType) win = ToDcs(tr, db, s.Min, s.Max);
                        psv.SetPlotWindowArea(ps, win);
                        psv.SetPlotType(ps, Autodesk.AutoCAD.DatabaseServices.PlotType.Window);
                        var pap = ps.PlotPaperSize;
                        bool land = (s.Max.X - s.Min.X) > (s.Max.Y - s.Min.Y);
                        bool paperLand = pap.X > pap.Y;
                        psv.SetPlotRotation(ps, land == paperLand ? PlotRotation.Degrees000 : PlotRotation.Degrees090);
                        psv.SetUseStandardScale(ps, false);
                        double sc = s.Scale;
                        if (o.Margin < 0)
                        {   // 纸张不变，缩比例留白
                            double ww = (s.Max.X - s.Min.X), hh = (s.Max.Y - s.Min.Y);
                            sc = Math.Max(ww / (s.W + 2 * o.Margin), hh / (s.H + 2 * o.Margin));
                        }
                        psv.SetCustomPrintScale(ps, new CustomScale(1, sc));
                        psv.SetPlotCentered(ps, true);
                        Trace.Log($"plot #{i + 1} {s.FileName} layout={lo.LayoutName} win=({win.MinPoint.X:0.##},{win.MinPoint.Y:0.##})-({win.MaxPoint.X:0.##},{win.MaxPoint.Y:0.##}) WxH={w:0.#}x{h:0.#} scale=1:{sc:0.####} media={media} paper={ps.PlotPaperSize.X:0.#}x{ps.PlotPaperSize.Y:0.#}");
                        try { psv.SetCurrentStyleSheet(ps, o.StyleSheet); } catch { }
                        ps.PrintLineweights = o.PlotLineweights;
                        ps.ShowPlotStyles = true;
                        pi.OverrideSettings = ps;
                        var piv = new PlotInfoValidator { MediaMatchingPolicy = MatchingPolicy.MatchEnabled };
                        piv.Validate(pi);
                        if (i == 0) pe.BeginDocument(pi, doc.Name, null, 1, true, file);
                        else pe.BeginDocument(pi, doc.Name, null, 1, true, file);
                        prog.set_PlotMsgString(PlotMessageIndex.Status, $"正在打印 {i + 1}/{sheets.Count}：{s.FileName}");
                        prog.OnBeginSheet();
                        prog.LowerSheetProgressRange = 0; prog.UpperSheetProgressRange = 100; prog.SheetProgressPos = 0;
                        var ppi = new PlotPageInfo();
                        pe.BeginPage(ppi, pi, true, null);
                        pe.BeginGenerateGraphics(null); pe.EndGenerateGraphics(null);
                        pe.EndPage(null);
                        prog.SheetProgressPos = 100; prog.OnEndSheet();
                        pe.EndDocument(null);
                        prog.PlotProgressPos = (int)((i + 1) * 100.0 / sheets.Count);
                        outFiles.Add(file);
                    }
                    pe.EndPlot(null);
                    prog.OnEndPlot();
                    tr.Commit();
                }
            }
            finally { AcApp.SetSystemVariable("BACKGROUNDPLOT", bgp); }

            if (o.MergePdf && o.Type == OutType.PDF && outFiles.Count > 0)
            {
                var target = Path.Combine(o.OutDir, Safe(Path.GetFileNameWithoutExtension(doc.Name)) + ".pdf");
                target = PdfMerger.Merge(outFiles, sheets.Take(outFiles.Count).Select(x => x.FileName).ToList(), target);
                foreach (var f in outFiles) try { File.Delete(f); } catch { }
                outFiles = new List<string> { target };
            }
            return outFiles;
        }

        /// <summary>WCS → 模型空间当前视口 DCS（不依赖当前所在布局）。</summary>
        static Extents2d ToDcs(Transaction tr, Database db, Point3d a, Point3d b)
        {
            Vector3d dir = Vector3d.ZAxis; Point3d target = Point3d.Origin; double twist = 0;
            try
            {
                var vt = (ViewportTable)tr.GetObject(db.ViewportTableId, OpenMode.ForRead);
                if (vt.Has("*Active"))
                {
                    var v = (ViewportTableRecord)tr.GetObject(vt["*Active"], OpenMode.ForRead);
                    dir = v.ViewDirection; target = v.Target; twist = v.ViewTwist;
                }
            }
            catch (Exception ex) { Trace.Log("ToDcs", ex); }
            var w2d = Matrix3d.Rotation(-twist, dir, target) * Matrix3d.Displacement(target - Point3d.Origin) * Matrix3d.PlaneToWorld(dir);
            var inv = w2d.Inverse();
            var e = new Extents3d();
            foreach (var q in new[] { a, new Point3d(a.X, b.Y, a.Z), b, new Point3d(b.X, a.Y, a.Z) }) e.AddPoint(q.TransformBy(inv));
            return new Extents2d(e.MinPoint.X, e.MinPoint.Y, e.MaxPoint.X, e.MaxPoint.Y);
        }

        public static string Safe(string n)
        {
            if (string.IsNullOrWhiteSpace(n)) n = "未命名";
            foreach (var c in Path.GetInvalidFileNameChars()) n = n.Replace(c, '_');
            return n;
        }
    }

    /// <summary>PDF 合并（还原 Mpr2.exe：iTextSharp 合并 + 每页书签）。</summary>
    internal static class PdfMerger
    {
        public static string Merge(List<string> files, List<string> titles, string target)
        {
#if ITEXTSHARP
            if (File.Exists(target))
            {
                try { File.Delete(target); }
                catch { target = Path.Combine(Path.GetDirectoryName(target), Path.GetFileNameWithoutExtension(target) + DateTime.Now.ToString("_HHmmss") + ".pdf"); }
            }
            var doc = new iTextSharp.text.Document();
            using (var fs = new FileStream(target, FileMode.Create))
            {
                var copy = new iTextSharp.text.pdf.PdfCopy(doc, fs);
                doc.Open();
                var marks = new List<Dictionary<string, object>>();
                int page = 1;
                for (int i = 0; i < files.Count; i++)
                {
                    if (!File.Exists(files[i])) continue;
                    var r = new iTextSharp.text.pdf.PdfReader(files[i]);
                    marks.Add(new Dictionary<string, object> { ["Title"] = titles[i], ["Action"] = "GoTo", ["Page"] = page + " Fit" });
                    for (int p = 1; p <= r.NumberOfPages; p++) copy.AddPage(copy.GetImportedPage(r, p));
                    page += r.NumberOfPages;
                    copy.FreeReader(r); r.Close();
                }
                copy.Outlines = marks;
                doc.Close();
            }
            return target;
#else
            throw new NotSupportedException(
                "PDF 合并需要 iTextSharp.dll：请把原 M-BatchPlot 安装目录的 Data\\itextsharp.dll 放到 "
                + "extensions\\MBatchPlot\\；或用 -p:MBatchPlotDir=<安装目录> 重新编译并打包。");
#endif
        }
    }
}
