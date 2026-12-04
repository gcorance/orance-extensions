// ============================================================================
//  MBatchPlotExt —— Duotab 扩展入口（第一阶段：单张打印 + 批量打印通用型 + 合并 PDF）
//  命令：MBPONE  单张打印到文件（Tab 切换 两点/选图形，S 设置）
//        MBPBATCH 批量打印到文件（通用型）：选范围→识别图框→列表面板
//        MBPEXEC  内部命令：面板「打印」后在命令上下文执行
// ============================================================================

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows.Media;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Internal;
using Duotab.Class;
using Duotab.DocumentTab;
using Duotab.FucPackage;
using Autodesk.AutoCAD.Runtime;
using Exception = System.Exception;
using Duotab.ViewModel;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace MBatchPlotExt
{
    public class MBatchPlotClass : IDTExtension, INotifyPropertyChanged
    {
        private static int _live;
        private static MBatchPlotClass _current;
        private static void OneCmd() => _current?.RunOne();
        private static void BatchCmd() => _current?.RunBatch();
        private static void ExecCmd() => _current?.RunPending();
        private static void FrameEntryCmd() => _current?.RunFrameEntry();
        private static void FrameBatchCmd() => _current?.RunFrameBatch();
        private const string CmdFrame = "MBPFRAME", CmdFBatch = "MBPFBATCH";

        private void RunFrameEntry()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument; if (doc == null) return;
            try { using (doc.LockDocument()) FrameEntry.Run(doc.Editor); }
            catch (Exception ex) { Trace.Log("FrameEntry", ex); try { doc.Editor.WriteMessage("\n出错：" + ex.Message); } catch { } }
        }

        /// <summary>批量打印到文件（图框型）。</summary>
        private void RunFrameBatch()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument; if (doc == null) return;
            var ed = doc.Editor;
            try
            {
                if (FrameLib.Inst.Frames.Count == 0) { ed.WriteMessage("\n尚未录入图框信息，请先执行 MBPFRAME。"); return; }
                var r = ed.GetSelection(new PromptSelectionOptions { MessageForAdding = "\n选择要打印的图框（回车=遍历模型/布局）:" });
                var sheets = new List<Sheet>();
                using (var tr = doc.TransactionManager.StartTransaction())
                {
                    if (r.Status == PromptStatus.OK)
                        sheets = FrameTool.Collect(tr, r.Value.GetObjectIds(), LayoutManager.Current.CurrentLayout);
                    else if (r.Status == PromptStatus.Error || r.Status == PromptStatus.None)
                    {
                        var ko = new PromptKeywordOptions("\n遍历范围 [模型(M)/布局(L)/全部(A)]", "M L A") { AllowNone = true };
                        ko.Keywords.Default = "A";
                        var kr = ed.GetKeywords(ko);
                        if (kr.Status != PromptStatus.OK && kr.Status != PromptStatus.None) return;
                        string k = kr.StringResult ?? "A";
                        var dict = (DBDictionary)tr.GetObject(doc.Database.LayoutDictionaryId, OpenMode.ForRead);
                        foreach (var lo in dict.Cast<DBDictionaryEntry>().Select(e => (Layout)tr.GetObject(e.Value, OpenMode.ForRead)).OrderBy(l => l.TabOrder))
                        {
                            if ((lo.ModelType && k == "L") || (!lo.ModelType && k == "M")) continue;
                            var btr = (BlockTableRecord)tr.GetObject(lo.BlockTableRecordId, OpenMode.ForRead);
                            sheets.AddRange(FrameTool.Collect(tr, btr.Cast<ObjectId>().ToList(), lo.LayoutName));
                        }
                    }
                    else return;
                    tr.Commit();
                }
                if (sheets.Count == 0) { ed.WriteMessage("\n未找到已录入的图框。"); return; }
                // 排序：等级 → 图号（自然序）
                sheets = sheets.OrderBy(s => s.SortLevel).ThenBy(s => FrameTool.NatKey(s.DrawNo)).ToList();
                for (int i = 0; i < sheets.Count; i++)
                {
                    var s = sheets[i]; s.Index = i + 1;
                    if (s.LayoutName != "Model" && s.LayoutName != "模型") s.Scale = 1;
                    Plotter.MatchMedia(Plotter.Device(Opts.Type), s.W, s.H, out var lbl); s.Paper = lbl;
                    s.FileName = FrameTool.ApplyRule(s);
                }
                var win = new FrameBatchWindow(sheets, Opts);
                if (AcApp.ShowModalWindow(win) != true) return;
                Opts.Save();
                using (doc.LockDocument())
                {
                    if (win.Edits.Count > 0)
                        ed.WriteMessage($"\n已写回图纸 {FrameTool.WriteBack(doc.Database, win.Edits)} 处信息。");
                    if (win.WriteOnly) return;
                    var files = Plotter.Plot(doc, win.Result, Opts);
                    Done(ed, files, Opts);
                }
            }
            catch (Exception ex) { Trace.Log("FrameBatch", ex); try { ed.WriteMessage("\n图框型批打失败：" + ex.Message); } catch { } }
        }

        /// <summary>面板确认后待打印的图纸。</summary>
        public static List<Sheet> Pending;
        public static PlotOptions Opts = PlotOptions.Load();

        private const string CmdOne = "MBPONE", CmdBatch = "MBPBATCH", CmdExec = "MBPEXEC";

        public MBatchPlotClass()
        {
            _live++; _current = this;
            Trace.Log("==== ctor ====");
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
                Utils.AddCommand("Duotab", CmdOne, CmdOne, (CommandFlags)0, new CommandCallback(OneCmd));
                Utils.AddCommand("Duotab", CmdBatch, CmdBatch, (CommandFlags)0, new CommandCallback(BatchCmd));
                Utils.AddCommand("Duotab", CmdExec, CmdExec, (CommandFlags)0, new CommandCallback(ExecCmd));
                Utils.AddCommand("Duotab", CmdFrame, CmdFrame, (CommandFlags)0, new CommandCallback(FrameEntryCmd));
                Utils.AddCommand("Duotab", CmdFBatch, CmdFBatch, (CommandFlags)0, new CommandCallback(FrameBatchCmd));
                Trace.Log("命令注册完成");
            }
            catch (Exception ex) { Trace.Log("Initial", ex); }
        }

        public void Dispose()
        {
            _live--;
            if (_live <= 0)
            {
                foreach (var c in new[] { CmdOne, CmdBatch, CmdExec, CmdFrame, CmdFBatch })
                    try { Utils.RemoveCommand("Duotab", c); } catch { }
                _current = null;
            }
        }

        // ------------------------------------------------------------------
        //  单张打印到文件
        // ------------------------------------------------------------------
        private void RunOne()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument; if (doc == null) return;
            var ed = doc.Editor;
            try
            {
                bool byPick = false;
                Point3d a, b;
                while (true)
                {
                    if (!byPick)
                    {
                        var po = new PromptPointOptions("\n指定打印范围第一点 [选择图形(Tab)/设置(S)]:") { AllowNone = true };
                        po.Keywords.Add("S"); po.Keywords.Add("Tab");
                        var r = ed.GetPoint(po);
                        if (r.Status == PromptStatus.Keyword)
                        {
                            if (r.StringResult == "S") { ShowSettings(); continue; }
                            byPick = true; continue;
                        }
                        if (r.Status != PromptStatus.OK) return;
                        var r2 = ed.GetCorner("\n指定对角点:", r.Value);
                        if (r2.Status != PromptStatus.OK) return;
                        a = r.Value; b = r2.Value; break;
                    }
                    else
                    {
                        var so = new PromptSelectionOptions { MessageForAdding = "\n选择打印图形 [两点(Tab)/设置(S)]:" };
                        so.Keywords.Add("S"); so.Keywords.Add("Tab");
                        string kw = null;
                        so.KeywordInput += (s, e) => kw = e.Input;
                        var r = ed.GetSelection(so);
                        if (kw == "S") { ShowSettings(); continue; }
                        if (kw == "Tab") { byPick = false; continue; }
                        if (r.Status != PromptStatus.OK) return;
                        var ext = new Extents3d(); bool any = false;
                        using (var tr = doc.TransactionManager.StartTransaction())
                        {
                            foreach (var id in r.Value.GetObjectIds())
                                try { var e = (Entity)tr.GetObject(id, OpenMode.ForRead); ext.AddExtents(e.GeometricExtents); any = true; } catch { }
                            tr.Commit();
                        }
                        if (!any) return;
                        a = ext.MinPoint; b = ext.MaxPoint; break;
                    }
                }
                var s = new Sheet
                {
                    Min = new Point3d(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), 0),
                    Max = new Point3d(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y), 0),
                    Scale = Opts.Scale, LayoutName = LayoutManager.Current.CurrentLayout,
                    FileName = Opts.Prefix + System.IO.Path.GetFileNameWithoutExtension(doc.Name) + "_" + DateTime.Now.ToString("HHmmss") + Opts.Suffix,
                };
                var single = Clone(Opts); single.MergePdf = false;
                using (doc.LockDocument())
                {
                    var files = Plotter.Plot(doc, new List<Sheet> { s }, single);
                    Done(ed, files, single);
                }
            }
            catch (Exception ex) { Trace.Log("RunOne", ex); try { ed.WriteMessage("\n打印失败：" + ex.Message); } catch { } }
        }

        // ------------------------------------------------------------------
        //  批量打印到文件（通用型）
        // ------------------------------------------------------------------
        private void RunBatch()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument; if (doc == null) return;
            var ed = doc.Editor;
            try
            {
                var so = new PromptSelectionOptions { MessageForAdding = "\n选择打印范围（回车=遍历模型/布局）:" };
                var r = ed.GetSelection(so);
                var sheets = new List<Sheet>();
                using (var tr = doc.TransactionManager.StartTransaction())
                {
                    if (r.Status == PromptStatus.OK)
                        sheets = FrameFinder.Find(tr, r.Value.GetObjectIds(), Opts, LayoutManager.Current.CurrentLayout);
                    else if (r.Status == PromptStatus.Error || r.Status == PromptStatus.None)
                        sheets = TraverseAll(doc, tr, ed);
                    else return;
                    tr.Commit();
                }
                if (sheets.Count == 0) { ed.WriteMessage("\n未识别到图框。"); return; }
                Prepare(sheets, doc);
                var win = new BatchWindow(sheets, Opts);
                var ok = AcApp.ShowModalWindow(win);
                if (ok == true && win.Result.Count > 0)
                {
                    Opts.Save();
                    Pending = win.Result;
                    RunPending();
                }
            }
            catch (Exception ex) { Trace.Log("RunBatch", ex); try { ed.WriteMessage("\n批量打印失败：" + ex.Message); } catch { } }
        }

        /// <summary>遍历模型 + 全部布局，识别图框。</summary>
        private List<Sheet> TraverseAll(Document doc, Transaction tr, Editor ed)
        {
            var ko = new PromptKeywordOptions("\n遍历范围 [模型(M)/布局(L)/全部(A)]", "M L A") { AllowNone = true };
            ko.Keywords.Default = "A";
            var kr = ed.GetKeywords(ko);
            if (kr.Status != PromptStatus.OK && kr.Status != PromptStatus.None) return new List<Sheet>();
            string k = kr.StringResult ?? "A";
            var res = new List<Sheet>();
            var dict = (DBDictionary)tr.GetObject(doc.Database.LayoutDictionaryId, OpenMode.ForRead);
            foreach (var en in dict.Cast<DBDictionaryEntry>()
                         .Select(e => (Layout)tr.GetObject(e.Value, OpenMode.ForRead)).OrderBy(l => l.TabOrder))
            {
                if (en.ModelType && k == "L") continue;
                if (!en.ModelType && k == "M") continue;
                var btr = (BlockTableRecord)tr.GetObject(en.BlockTableRecordId, OpenMode.ForRead);
                var ids = btr.Cast<ObjectId>().ToList();
                var found = FrameFinder.Find(tr, ids, Opts, en.LayoutName);
                if (!en.ModelType)
                {
                    // 布局没识别到图框时按图纸边界整页打印
                    found = found.Where(f => true).ToList();
                    if (found.Count == 0)
                    {
                        var ext = btr.Cast<ObjectId>().Select(id => tr.GetObject(id, OpenMode.ForRead) as Entity)
                            .Where(e => e != null && !(e is Viewport v && v.Number == 1));
                        var x = new Extents3d(); bool any = false;
                        foreach (var e in ext) try { x.AddExtents(e.GeometricExtents); any = true; } catch { }
                        if (any) found.Add(new Sheet { Min = x.MinPoint, Max = x.MaxPoint, LayoutName = en.LayoutName, Source = "布局" });
                    }
                    foreach (var f in found) f.Scale = 1; // 布局纸空间 1:1
                }
                res.AddRange(found);
            }
            return res;
        }

        /// <summary>给每张图赋比例、纸张、文件名、序号。</summary>
        internal static void Prepare(List<Sheet> sheets, Document doc)
        {
            string dn = System.IO.Path.GetFileNameWithoutExtension(doc.Name);
            for (int i = 0; i < sheets.Count; i++)
            {
                var s = sheets[i];
                s.Index = i + 1;
                if (s.Scale <= 0) s.Scale = s.LayoutName == "Model" || s.LayoutName == "模型" ? Opts.Scale * s.BlockScale : 1;
                Rename(s, dn);
            }
        }

        internal static void Rename(Sheet s, string dn)
        {
            Plotter.MatchMedia(Plotter.Device(Opts.Type), s.W, s.H, out var lbl);
            s.Paper = lbl;
            string pre = Opts.Prefix.Replace("纸张尺寸", s.PaperSize).Replace("纸张", lbl);
            string suf = Opts.Suffix.Replace("纸张尺寸", s.PaperSize).Replace("纸张", lbl);
            s.FileName = $"{pre}{dn}-{s.Index:D2}{suf}";
        }

        private void RunPending()
        {
            var list = Pending; Pending = null;
            if (list == null || list.Count == 0) return;
            var doc = AcApp.DocumentManager.MdiActiveDocument; if (doc == null) return;
            try
            {
                using (doc.LockDocument())
                {
                    var files = Plotter.Plot(doc, list, Opts);
                    Done(doc.Editor, files, Opts);
                }
            }
            catch (Exception ex) { Trace.Log("RunPending", ex); try { doc.Editor.WriteMessage("\n打印失败：" + ex.Message); } catch { } }
        }

        private static void Done(Editor ed, List<string> files, PlotOptions o)
        {
            ed.WriteMessage($"\n完成，共输出 {files.Count} 个文件 → {o.OutDir}");
            if (o.OpenAfter && files.Count > 0)
                try { System.Diagnostics.Process.Start(files.Count == 1 ? files[0] : o.OutDir); } catch { }
        }

        internal static void OpenSettings() => ShowSettings();
        private static void ShowSettings()
        {
            var w = new SettingsWindow(Opts);
            if (AcApp.ShowModalWindow(w) == true) Opts.Save();
        }

        internal static PlotOptions Clone(PlotOptions o) => (PlotOptions)typeof(PlotOptions)
            .GetMethod("MemberwiseClone", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(o, null);

        // ---- IDTExtension 元数据 ----
        public string Guid => "3B9F6E21-7C4D-4A8B-9E15-D2C7A0F84B63";
        public Version LimitedVersion => new Version("4.0.0.0");
        public Version Version => new Version("1.1.0.0");
        public string Name => "批量打印";
        public string Description => "单张/批量打印到 PDF、DWF、PNG、JPG，自动识别图框与纸张，合并 PDF 带书签";
        public string Author => "OranceTools";
        public string Copyright => "Ⓒ2026";
        public string Url => "";
        public System.Windows.Controls.UserControl HeaderView { get { try { return EntryMenu.Header(this); } catch (Exception ex) { Trace.Log("HeaderView", ex); return null; } } }
        public System.Windows.Controls.UserControl SettingView => null;
        public RelayCommand Command => new RelayCommand((Action)delegate
        {
            EntryMenu.Popup();
        });
        public string DxtFilePath { get; set; }
        public string Date { get; set; } = "2026/11/26";
        public bool IsEnabled { get; set; } = true;
        public ImageSource Icon => null;
        public DrawingGroup IconDrawing => null;
        public string IconText { get; set; } = "批打";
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
#pragma warning disable 67
        public event PropertyChangedEventHandler PropertyChanged;
#pragma warning restore 67
    }
}
