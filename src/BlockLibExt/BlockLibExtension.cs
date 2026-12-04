// ============================================================================
//  BlockLibExt —— 常用块（图库）v1.0
//  移植自 贱人工具箱5.8 的 y_cyk「常用块」对话框，并新增搜索。
//
//  库结构（与原工具完全兼容）：
//    <库根目录>\<分类>\<块名>.dwg   块文件
//    <库根目录>\<分类>\<块名>.sld   幻灯片预览（本插件自解析 SLD 矢量绘制缩略图）
//  默认库根目录：C:\贱人工具箱5.8\常用块（设置页/面板「库目录」可改）
//
//  命令（"Duotab" 组，CommandFlags 0）：
//    CYK      打开常用块面板
//    CYKEXEC  内部：命令上下文执行插入/添加块（面板只收集请求）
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
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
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
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;
using Exception = System.Exception;
using WpfWindow = System.Windows.Window;
using Image = System.Windows.Controls.Image;
using Vector = System.Windows.Vector;
using TextAlignment = System.Windows.TextAlignment;

namespace BlockLibExt
{
    // ------------------------------------------------------------------------
    internal static class Trace
    {
        private static readonly string P = Path.Combine(Path.GetTempPath(), "BlockLibExt_trace.log");
        public static void Log(string msg, Exception ex = null)
        {
            try
            {
                File.AppendAllText(P, $"{DateTime.Now:HH:mm:ss.fff}  {msg}" + (ex != null ? "\r\n    " + ex : "") + "\r\n", Encoding.UTF8);
            }
            catch { }
        }
    }

    // ------------------------------------------------------------------------
    [DataContract]
    public class LibSettings
    {
        [DataMember] public string Root { get; set; } = @"C:\贱人工具箱5.8\常用块";
        [DataMember] public string Cmd { get; set; } = "CYK";
        [DataMember] public string LastCategory { get; set; } = "";
        [DataMember] public bool SearchAll { get; set; } = true;
        [DataMember] public bool SearchText { get; set; } = false;

        public static string DefaultPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BlockLibExt", "settings.json");

        public static LibSettings Load()
        {
            try
            {
                if (File.Exists(DefaultPath))
                    using (var fs = File.OpenRead(DefaultPath))
                        return (LibSettings)new DataContractJsonSerializer(typeof(LibSettings)).ReadObject(fs) ?? new LibSettings();
            }
            catch (Exception ex) { Trace.Log("Load 设置失败", ex); }
            return new LibSettings();
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(DefaultPath));
                using (var fs = File.Create(DefaultPath))
                    new DataContractJsonSerializer(typeof(LibSettings)).WriteObject(fs, this);
            }
            catch (Exception ex) { Trace.Log("Save 设置失败", ex); }
        }
    }

    public class PendingRequest
    {
        public string Kind;      // "insert" / "add"
        public string DwgPath;   // insert: 源 dwg；add: 目标 dwg
        public string BlockName;
        public List<string> Paths;   // regen: 需重新生成预览的 dwg
    }

    // ========================================================================
    public class BlockLibClass : IDTExtension, INotifyPropertyChanged
    {
        private static int _live;
        private static BlockLibClass _current;
        private static void ShowCmd() => _current?.ShowPanel();
        private static void ExecCmd() => _current?.RunPending();

        public static PendingRequest Pending;
        public static string PickedText;
        internal const string DefaultCommand = "CYK";
        internal static string ShowCommand => Norm(Settings?.Cmd) ?? DefaultCommand;
        private static string _regCmd;

        internal static string Norm(string c)
        {
            c = (c ?? "").Trim().ToUpperInvariant();
            if (c.Length == 0 || c.Length > 32 || !c.All(ch => char.IsLetterOrDigit(ch) || ch == '_' || ch == '-')) return null;
            return c;
        }

        [System.Runtime.InteropServices.DllImport("accore.dll", CallingConvention = System.Runtime.InteropServices.CallingConvention.Cdecl,
            CharSet = System.Runtime.InteropServices.CharSet.Unicode, EntryPoint = "acedGetSym")]
        private static extern int acedGetSym(string sym, out IntPtr value);

        /// <summary>当前文档 LISP 环境中 C:name 是否已定义（acedGetSym，非 nil 即已定义）。</summary>
        internal static bool LispDefined(string name)
        {
            try
            {
                if (acedGetSym("C:" + name, out var p) != 5100 || p == IntPtr.Zero) return false;
                using (var rb = ResultBuffer.Create(p, true))
                {
                    var a = rb.AsArray();
                    return a.Length > 0 && a[0].TypeCode != 5019; // RTNIL
                }
            }
            catch (Exception ex) { Trace.Log("LispDefined", ex); return false; }
        }

        // LISP 常在文档打开后（acaddoc.lsp / 启动组）才加载，故每个文档首次空闲时再查一次
        private static readonly HashSet<IntPtr> _checkedDocs = new HashSet<IntPtr>();
        private static bool _lispHooked;
        private static void HookLispWatch()
        {
            if (_lispHooked) return; _lispHooked = true;
            AcApp.Idle += (s, e) =>
            {
                try
                {
                    var doc = AcApp.DocumentManager.MdiActiveDocument;
                    if (doc == null || _regCmd == null || !doc.Editor.IsQuiescent) return;
                    if (!_checkedDocs.Add(doc.UnmanagedObject)) return;
                    if (LispDefined(_regCmd))
                        doc.Editor.WriteMessage($"\n[常用块] 警告：快捷命令 {_regCmd} 与 LISP 命令 C:{_regCmd} 冲突（LISP 后加载可能已将其覆盖），请到 Duotab 插件设置页修改。");
                }
                catch (Exception ex) { Trace.Log("LispWatch", ex); }
            };
            AcApp.DocumentManager.DocumentToBeDestroyed += (s, e) => { try { _checkedDocs.Remove(e.Document.UnmanagedObject); } catch { } };
        }

        /// <summary>检查命令名冲突：返回冲突说明，无冲突返回 null。</summary>
        internal static string CheckConflict(string input)
        {
            var n = Norm(input);
            if (n == null) return "命令名无效（仅限字母、数字、_、-，最长 32）。";
            if (n == _regCmd) return null; // 本插件当前命令
            if (n == ExecCommand) return "与本插件内部命令 " + ExecCommand + " 冲突。";
            var hits = new List<string>();
            try { if (Utils.IsCommandDefined(n)) hits.Add("已存在同名命令（CAD 内置 / ARX / .NET 插件）"); }
            catch (Exception ex) { Trace.Log("IsCommandDefined", ex); }
            if (LispDefined(n)) hits.Add("已存在 LISP 命令 C:" + n);
            try
            {
                var pgp = HostApplicationServices.Current.FindFile("acad.pgp", AcApp.DocumentManager.MdiActiveDocument?.Database, FindFileHint.Default);
                if (!string.IsNullOrEmpty(pgp) && File.Exists(pgp))
                    foreach (var line in File.ReadAllLines(pgp, Encoding.Default))
                    {
                        var t = line.Trim();
                        if (t.Length == 0 || t[0] == ';') continue;
                        int c = t.IndexOf(',');
                        if (c > 0 && t.Substring(0, c).Trim().Equals(n, StringComparison.OrdinalIgnoreCase))
                        { hits.Add("acad.pgp 中已有别名 " + n + " →" + t.Substring(c + 1).Trim()); break; }
                    }
            }
            catch (Exception ex) { Trace.Log("PGP 检查", ex); }
            return hits.Count == 0 ? null : "与 " + n + " 冲突：" + string.Join("；", hits) + "。";
        }

        /// <summary>修改快捷命令：注销旧命令并注册新命令，返回错误信息或 null。</summary>
        internal static string ChangeCommand(string input)
        {
            var n = Norm(input);
            if (n == null) return "命令名无效（仅限字母、数字、_、-，最长 32）。";
            var conflict = CheckConflict(n);
            if (conflict != null) return conflict + "未修改。";
            try
            {
                if (_regCmd != null && _regCmd != n) { try { Utils.RemoveCommand("Duotab", _regCmd); } catch { } }
                if (_regCmd != n) Utils.AddCommand("Duotab", n, n, (CommandFlags)0, new CommandCallback(ShowCmd));
                _regCmd = n;
                Settings.Cmd = n; Settings.Save();
                _checkedDocs.Clear();
                Trace.Log("快捷命令改为 " + n);
                return null;
            }
            catch (Exception ex) { Trace.Log("ChangeCommand", ex); return "注册失败：" + ex.Message; }
        }
        internal const string ExecCommand = "CYKEXEC";

        internal static LibSettings Settings = LibSettings.Load();

        public BlockLibClass()
        {
            _live++; _current = this;
            Trace.Log("================ 新实例 ctor ================");
            try
            {
                if (DocumentTab.DocWindow != null) DocumentTab.DocWindow.Dispatcher.Invoke(Initial);
                else Initial();
            }
            catch (Exception ex) { Trace.Log("ctor 异常", ex); }
        }

        private void Initial()
        {
            try
            {
                _regCmd = ShowCommand;
                Utils.AddCommand("Duotab", _regCmd, _regCmd, (CommandFlags)0, new CommandCallback(ShowCmd));
                Utils.AddCommand("Duotab", ExecCommand, ExecCommand, (CommandFlags)0, new CommandCallback(ExecCmd));
                HookLispWatch();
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
                try { if (_regCmd != null) Utils.RemoveCommand("Duotab", _regCmd); } catch { }
                _regCmd = null;
                try { Utils.RemoveCommand("Duotab", ExecCommand); } catch { }
                _current = null;
            }
        }

        // ---- 面板（仅收集请求）----
        private static BlockLibWindow _win;

        internal void ShowPanel()
        {
            try
            {
                Trace.Log("ShowPanel root=" + Library.Root);
                if (_win != null && _win.IsLoaded) { _win.Activate(); return; }
                _win = new BlockLibWindow();
                AcApp.ShowModelessWindow(_win);
            }
            catch (Exception ex) { Trace.Log("ShowPanel 异常", ex); }
        }

        internal static void Submit(PendingRequest req)
        {
            Pending = req;
            Trace.Log($"Submit {req.Kind} {req.DwgPath}");
            try { Class.CommandClick.SendCommand(ExecCommand, true); }
            catch (Exception ex) { Trace.Log("SendCommand 异常", ex); }
        }

        // ---- 命令上下文 ----
        private void RunPending()
        {
            var req = Pending; Pending = null;
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            Trace.Log($"RunPending req={(req == null ? "null" : req.Kind)} doc={(doc != null)}");
            if (req == null || doc == null) return;
            try
            {
                if (req.Kind == "insert") DoInsert(doc, req);
                else if (req.Kind == "add") DoAdd(doc, req);
                else if (req.Kind == "regen") RegenSlides(doc, req.Paths);
                else if (req.Kind == "picktext") PickedText = DoPickText(doc);
            }
            catch (Exception ex)
            {
                Trace.Log("RunPending 异常", ex);
                try { doc.Editor.WriteMessage("\n常用块执行失败：" + ex.Message); } catch { }
            }
            finally
            {
                try { _win?.Dispatcher.BeginInvoke(new Action(() => _win?.AfterExec())); } catch { }
            }
        }

        private static string SafeBlockName(string n)
        {
            foreach (var c in "<>/\\\":;?*|,=`") n = n.Replace(c, '_');
            return n.Trim();
        }

        private static void DoInsert(Document doc, PendingRequest req)
        {
            var ed = doc.Editor;
            var db = doc.Database;
            if (!File.Exists(req.DwgPath)) { ed.WriteMessage("\n块文件不存在：" + req.DwgPath); return; }
            string name = SafeBlockName(req.BlockName);

            ObjectId btrId;
            using (doc.LockDocument())
            using (var src = new Database(false, true))
            {
                src.ReadDwgFile(req.DwgPath, FileOpenMode.OpenForReadAndAllShare, true, "");
                src.CloseInput(true);
                btrId = db.Insert(name, src, true);
            }

            Point3d pt;
            using (var ghost = new BlockReference(Point3d.Origin, btrId))
            {
                ghost.SetDatabaseDefaults(db);
                var jig = new InsertJig(ghost, $"\n指定【{name}】插入点：");
                var jr = ed.Drag(jig);
                if (jr.Status != PromptStatus.OK) return;
                pt = ghost.Position;
            }

            using (doc.LockDocument())
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                var br = new BlockReference(pt, btrId);
                br.TransformBy(Matrix3d.Rotation(0, Vector3d.ZAxis, pt)); // 占位：保持 WCS
                space.AppendEntity(br);
                tr.AddNewlyCreatedDBObject(br, true);

                var btr = (BlockTableRecord)tr.GetObject(btrId, OpenMode.ForRead);
                if (btr.HasAttributeDefinitions)
                {
                    foreach (ObjectId id in btr)
                    {
                        if (tr.GetObject(id, OpenMode.ForRead) is AttributeDefinition ad && !ad.Constant)
                        {
                            var ar = new AttributeReference();
                            ar.SetAttributeFromBlock(ad, br.BlockTransform);
                            br.AttributeCollection.AppendAttribute(ar);
                            tr.AddNewlyCreatedDBObject(ar, true);
                        }
                    }
                }
                tr.Commit();
            }
            ed.WriteMessage($"\n已插入常用块：{name}");
        }

        /// <summary>
        /// 按 dwg 重新生成 .sld：在远离图形处临时插入块 + 插入点 X（洋红），缩放到其范围 MSLIDE，
        /// 然后删除临时对象并恢复视图与 FILEDIA。必须在命令上下文中调用。
        /// </summary>
        internal static void RegenSlides(Document doc, List<string> paths)
        {
            var ed = doc.Editor; var db = doc.Database;
            if (paths == null || paths.Count == 0) return;
            ViewTableRecord view = null;
            object oldFd = null, oldGrid = null;
            int ok = 0, fail = 0, i = 0;
            try
            {
                view = ed.GetCurrentView();
                oldFd = AcApp.GetSystemVariable("FILEDIA");
                AcApp.SetSystemVariable("FILEDIA", (short)0);
                try { oldGrid = AcApp.GetSystemVariable("GRIDMODE"); AcApp.SetSystemVariable("GRIDMODE", (short)0); } catch { }
                var mn = db.Extmin; var mx = db.Extmax;
                bool valid = mx.X > mn.X && mx.Y > mn.Y;
                var basePt = valid
                    ? new Point3d(mx.X + Math.Max(mx.X - mn.X, mx.Y - mn.Y) * 3 + 1e5, mn.Y, 0)
                    : new Point3d(1e7, 1e7, 0);
                var toUcs = ed.CurrentUserCoordinateSystem.Inverse();
                foreach (var dwg in paths)
                {
                    i++;
                    var tmp = new ObjectIdCollection();
                    ObjectId btrId = ObjectId.Null;
                    var ext = new Extents3d();
                    try
                    {
                        if (!File.Exists(dwg)) { fail++; continue; }
                        using (doc.LockDocument())
                        {
                            using (var src = new Database(false, true))
                            {
                                src.ReadDwgFile(dwg, FileOpenMode.OpenForReadAndAllShare, true, "");
                                src.CloseInput(true);
                                btrId = db.Insert("__BLIBPV_" + System.Guid.NewGuid().ToString("N").Substring(0, 8), src, true);
                            }
                            using (var tr = db.TransactionManager.StartTransaction())
                            {
                                var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                                var br = new BlockReference(basePt, btrId);
                                br.SetDatabaseDefaults(db);
                                space.AppendEntity(br); tr.AddNewlyCreatedDBObject(br, true); tmp.Add(br.ObjectId);
                                try { ext = br.GeometricExtents; } catch { ext = new Extents3d(basePt, basePt); }
                                double sz = Math.Max(ext.MaxPoint.X - ext.MinPoint.X, ext.MaxPoint.Y - ext.MinPoint.Y);
                                if (sz <= 0) sz = 1;
                                double h = sz * 0.06;   // 插入点 X 半边长
                                var segs = new[]
                                {
                                    (new Point3d(basePt.X - h, basePt.Y - h, 0), new Point3d(basePt.X + h, basePt.Y + h, 0)),
                                    (new Point3d(basePt.X - h, basePt.Y + h, 0), new Point3d(basePt.X + h, basePt.Y - h, 0)),
                                };
                                foreach (var (p1, p2) in segs)
                                {
                                    var ln = new Autodesk.AutoCAD.DatabaseServices.Line(p1, p2);
                                    ln.SetDatabaseDefaults(db); ln.ColorIndex = 6;
                                    space.AppendEntity(ln); tr.AddNewlyCreatedDBObject(ln, true); tmp.Add(ln.ObjectId);
                                    ext.AddPoint(p1); ext.AddPoint(p2);
                                }
                                tr.Commit();
                            }
                        }
                        double pad = Math.Max(ext.MaxPoint.X - ext.MinPoint.X, ext.MaxPoint.Y - ext.MinPoint.Y) * 0.05;
                        var a = new Point3d(ext.MinPoint.X - pad, ext.MinPoint.Y - pad, 0).TransformBy(toUcs);
                        var b = new Point3d(ext.MaxPoint.X + pad, ext.MaxPoint.Y + pad, 0).TransformBy(toUcs);
                        string sld = Path.ChangeExtension(dwg, ".sld");
                        try { if (File.Exists(sld)) File.Delete(sld); } catch { }
                        ed.Command("._ZOOM", "_W", a, b);
                        ed.Command("._MSLIDE", sld);
                        if (File.Exists(sld)) ok++; else fail++;
                        if (paths.Count > 1) ed.WriteMessage($"\n生成预览 {i}/{paths.Count}：{Path.GetFileNameWithoutExtension(dwg)}");
                    }
                    catch (Exception ex) { fail++; Trace.Log("重新生成预览 " + dwg, ex); }
                    finally
                    {
                        try
                        {
                            using (doc.LockDocument())
                            using (var tr = db.TransactionManager.StartTransaction())
                            {
                                foreach (ObjectId id in tmp) tr.GetObject(id, OpenMode.ForWrite).Erase();
                                if (!btrId.IsNull) { try { tr.GetObject(btrId, OpenMode.ForWrite).Erase(); } catch { } }
                                tr.Commit();
                            }
                        }
                        catch (Exception ex) { Trace.Log("清理临时块", ex); }
                    }
                }
            }
            finally
            {
                try { if (view != null) ed.SetCurrentView(view); } catch { }
                try { if (oldFd != null) AcApp.SetSystemVariable("FILEDIA", oldFd); } catch { }
                try { if (oldGrid != null) AcApp.SetSystemVariable("GRIDMODE", oldGrid); } catch { }
                ed.WriteMessage($"\n预览生成完成：成功 {ok}，失败 {fail}。");
                Trace.Log($"重新生成预览 ok={ok} fail={fail}");
            }
        }

        private static string DoPickText(Document doc)
        {
            var ed = doc.Editor;
            var opt = new PromptNestedEntityOptions("\n拾取文字作为块名（块内文字也可）：");
            var r = ed.GetNestedEntity(opt);
            if (r.Status != PromptStatus.OK) return null;
            using (var tr = doc.Database.TransactionManager.StartOpenCloseTransaction())
            {
                var o = tr.GetObject(r.ObjectId, OpenMode.ForRead);
                string t = o is AttributeReference ar ? ar.TextString
                         : o is AttributeDefinition ad ? (string.IsNullOrEmpty(ad.TextString) ? ad.Tag : ad.TextString)
                         : o is DBText dt ? dt.TextString
                         : o is MText mt ? mt.Text
                         : null;
                if (t == null) { ed.WriteMessage("\n拾取的不是文字。"); return null; }
                t = t.Replace("\r", " ").Replace("\n", " ").Trim();
                foreach (var c in Path.GetInvalidFileNameChars()) t = t.Replace(c.ToString(), "");
                ed.WriteMessage($"\n拾取：{t}");
                return t;
            }
        }

        private static void DoAdd(Document doc, PendingRequest req)
        {
            var ed = doc.Editor;
            var db = doc.Database;
            var pso = new PromptSelectionOptions { MessageForAdding = $"\n选择要存为【{req.BlockName}】的对象：" };
            var sel = ed.GetSelection(pso);
            if (sel.Status != PromptStatus.OK) return;
            var ids = new ObjectIdCollection(sel.Value.GetObjectIds());

            // 只选了一个块参照：直接保存其块定义（基点 = 原块插入基点），不再重新做块
            ObjectId singleBtr = ObjectId.Null;
            if (ids.Count == 1)
            {
                using (var tr = db.TransactionManager.StartOpenCloseTransaction())
                {
                    if (tr.GetObject(ids[0], OpenMode.ForRead) is BlockReference br0)
                        singleBtr = br0.IsDynamicBlock ? br0.DynamicBlockTableRecord : br0.BlockTableRecord;
                }
            }
            var basePt = Point3d.Origin;
            if (singleBtr.IsNull)
            {
                var bp = ed.GetPoint(new PromptPointOptions("\n指定基点："));
                if (bp.Status != PromptStatus.OK) return;
                basePt = bp.Value.TransformBy(ed.CurrentUserCoordinateSystem);
            }
            else ed.WriteMessage("\n选中单个块：按原块定义与插入点保存。");
            Extents3d? ext = null;
            using (doc.LockDocument())
            {
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    foreach (ObjectId id in ids)
                    {
                        try
                        {
                            var e = (Entity)tr.GetObject(id, OpenMode.ForRead);
                            var ge = e.GeometricExtents;
                            if (ext == null) ext = ge; else { var x = ext.Value; x.AddExtents(ge); ext = x; }
                        }
                        catch { }
                    }
                    tr.Commit();
                }
                Directory.CreateDirectory(Path.GetDirectoryName(req.DwgPath));
                using (var outDb = singleBtr.IsNull ? db.Wblock(ids, basePt) : db.Wblock(singleBtr))
                    outDb.SaveAs(req.DwgPath, DwgVersion.Current);
                // 单块：当前图中的块定义同步改名为图库名称
                if (!singleBtr.IsNull)
                {
                    string newName = SafeBlockName(req.BlockName);
                    using (var tr = db.TransactionManager.StartTransaction())
                    {
                        var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                        var btr = (BlockTableRecord)tr.GetObject(singleBtr, OpenMode.ForRead);
                        if (!btr.IsLayout && !btr.IsFromExternalReference && !string.Equals(btr.Name, newName, StringComparison.OrdinalIgnoreCase))
                        {
                            if (bt.Has(newName)) ed.WriteMessage($"\n图中已有块【{newName}】，原块【{btr.Name}】未改名。");
                            else
                            {
                                var old = btr.Name;
                                btr.UpgradeOpen(); btr.Name = newName;
                                ed.WriteMessage($"\n块【{old}】已改名为【{newName}】。");
                                Trace.Log($"块改名 {old} -> {newName}");
                            }
                        }
                        tr.Commit();
                    }
                }
            }
            ed.WriteMessage($"\n已保存块文件：{req.DwgPath}");

            // 预览按保存的块文件重新生成（含插入点 X 标记），不依赖当前视图
            RegenSlides(doc, new List<string> { req.DwgPath });
        }

        // ---------------- IDTExtension 元数据 ----------------
        public string Guid => "3C9B6E21-5A7F-4D0B-9E28-B17F4A6C2D95";
        public Version LimitedVersion => new Version("4.0.0.0");
        public Version Version => new Version("1.0.0.0");
        public string Name => "常用块";
        public string Description => "图库：分类浏览/插入/添加常用块，支持搜索（兼容贱人工具箱常用块目录）";
        public string Author => "OranceTools";
        public string Copyright => "Ⓒ2026";
        public string Url => "";

        public System.Windows.Controls.UserControl HeaderView => LibHeaderView.Create(this);
        public System.Windows.Controls.UserControl SettingView => new LibSettingsView();

        public RelayCommand Command => new RelayCommand((Action)delegate
        {
            try { Class.CommandClick.SendCommand(ShowCommand, true); } catch { }
        });

        public ImageSource Icon => LibIcon.Create();
        public DrawingGroup IconDrawing => LibIcon.Drawing;
        public string IconText { get; set; } = "块";
        public string DxtFilePath { get; set; }
        public string Date { get; set; } = "2026/11/26";
        private bool _isEnabled = true;
        public bool IsEnabled { get => _isEnabled; set { _isEnabled = value; } }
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

    // ========================================================================
    //  插入拖动：鼠标移动时实时显示块
    // ========================================================================
    internal class InsertJig : EntityJig
    {
        private Point3d _pt;
        private readonly string _msg;
        public InsertJig(BlockReference br, string msg) : base(br) { _msg = msg; _pt = br.Position; }

        protected override SamplerStatus Sampler(JigPrompts prompts)
        {
            var o = new JigPromptPointOptions(_msg) { UserInputControls = UserInputControls.Accept3dCoordinates };
            var r = prompts.AcquirePoint(o);
            if (r.Status != PromptStatus.OK) return SamplerStatus.Cancel;
            if (r.Value.DistanceTo(_pt) < 1e-9) return SamplerStatus.NoChange;
            _pt = r.Value;
            return SamplerStatus.OK;
        }

        protected override bool Update()
        {
            ((BlockReference)Entity).Position = _pt;
            return true;
        }
    }

    // ========================================================================
    //  FILEDIA 守护：临时置 0，保证一定恢复
    // ========================================================================
    internal static class FiledaGuard
    {
        private static object _old;          // 原值；null = 无待恢复
        private static Document _doc;
        private static DateTime _since;

        public static void Begin(Document doc)
        {
            try
            {
                if (_old == null) _old = AcApp.GetSystemVariable("FILEDIA");
                AcApp.SetSystemVariable("FILEDIA", (short)0);
                _since = DateTime.Now;
                if (_doc != doc)
                {
                    Unhook();
                    _doc = doc;
                    doc.CommandEnded += OnEnded;
                    doc.CommandCancelled += OnAbort;
                    doc.CommandFailed += OnAbort;
                    AcApp.Idle += OnIdle;
                }
                Trace.Log("FILEDIA -> 0 (原值 " + _old + ")");
            }
            catch (Exception ex) { Trace.Log("FiledaGuard.Begin", ex); Restore(); }
        }

        private static void OnEnded(object s, CommandEventArgs e)
        {
            if (string.Equals(e.GlobalCommandName, "MSLIDE", StringComparison.OrdinalIgnoreCase)) Restore();
        }

        private static void OnAbort(object s, CommandEventArgs e) => Restore();  // Esc / 出错：队列已中断

        private static void OnIdle(object s, EventArgs e)
        {
            // 兜底：命令队列已空且超过 3 秒仍未恢复
            try
            {
                if (_old != null && (DateTime.Now - _since).TotalSeconds > 3
                    && _doc != null && _doc.Editor.IsQuiescent) Restore();
            }
            catch { }
        }

        public static void Restore()
        {
            try
            {
                if (_old != null)
                {
                    AcApp.SetSystemVariable("FILEDIA", _old);
                    Trace.Log("FILEDIA 恢复为 " + _old);
                }
            }
            catch (Exception ex) { Trace.Log("FiledaGuard.Restore", ex); }
            finally { _old = null; Unhook(); }
        }

        private static void Unhook()
        {
            try
            {
                if (_doc != null)
                {
                    _doc.CommandEnded -= OnEnded;
                    _doc.CommandCancelled -= OnAbort;
                    _doc.CommandFailed -= OnAbort;
                }
                AcApp.Idle -= OnIdle;
            }
            catch { }
            _doc = null;
        }
    }

    // ========================================================================
    //  SLD 放大预览控件：几何变换、线宽恒定
    // ========================================================================
    internal class SldView : FrameworkElement
    {
        private readonly List<(Geometry g, Pen pen, Brush fill)> _items = new List<(Geometry, Pen, Brush)>();
        private readonly Rect _bounds;
        private double _zoom = 1;
        private Vector _pan;

        public SldView(Drawing d)
        {
            ClipToBounds = true;
            Collect(d);
            _bounds = d.Bounds;
            Cursor = Cursors.Hand;
        }

        private void Collect(Drawing d)
        {
            if (d is DrawingGroup g) { foreach (var c in g.Children) Collect(c); }
            else if (d is GeometryDrawing gd && gd.Geometry != null)
            {
                if (gd.Geometry is RectangleGeometry) return;          // 背景框
                if (gd.Pen == null && gd.Brush != null) { _items.Add((gd.Geometry, null, gd.Brush)); return; }   // 实心填充
                var br = gd.Pen?.Brush ?? gd.Brush ?? Brushes.White;
                var pen = new Pen(br, 1) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
                pen.Freeze();
                _items.Add((gd.Geometry, pen, null));
            }
        }

        public void Reset() { _zoom = 1; _pan = new Vector(); InvalidateVisual(); }
        public void Pan(Vector v) { _pan += v; InvalidateVisual(); }

        public void ZoomAt(Point p, double k)
        {
            double nz = Math.Max(0.2, Math.Min(200, _zoom * k));
            k = nz / _zoom;
            // 保持鼠标下的点不动：p = c + (x - c) * ... 以屏幕坐标计算
            _pan = new Vector(p.X - (p.X - _pan.X) * k, p.Y - (p.Y - _pan.Y) * k);
            _zoom = nz;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, ActualWidth, ActualHeight));
            if (_bounds.IsEmpty || _bounds.Width <= 0 || _bounds.Height <= 0) return;
            const double margin = 12;
            double w = Math.Max(1, ActualWidth - margin * 2), h = Math.Max(1, ActualHeight - margin * 2);
            double fit = Math.Min(w / _bounds.Width, h / _bounds.Height);
            double ox = margin + (w - _bounds.Width * fit) / 2 - _bounds.X * fit;
            double oy = margin + (h - _bounds.Height * fit) / 2 - _bounds.Y * fit;
            var mtx = new Matrix(fit, 0, 0, fit, ox, oy);
            mtx.Scale(_zoom, _zoom);
            mtx.Translate(_pan.X, _pan.Y);
            var tf = new MatrixTransform(mtx); tf.Freeze();
            foreach (var (g, pen, fill) in _items)
            {
                var gg = new GeometryGroup { Transform = tf };
                gg.Children.Add(g);
                dc.DrawGeometry(fill, pen, gg);
            }
        }
    }

    // ========================================================================
    //  主题：合并宿主 12 个资源字典
    // ========================================================================
    internal static class LibTheme
    {
        private static readonly string[] HostDicts =
        {
            "FontDictonary", "VarDictionary", "TextBlockDictionary", "CheckBoxDictionary",
            "TextboxDictionary", "ButtonDictionary", "PathDictionary", "ComboBoxDictionary",
            "ComboBoxItemDictionary", "ScrollViewDictionary", "RadioButtonDictionary", "ContextMenu",
        };

        public static void Merge(FrameworkElement host)
        {
            global::DuotabUi.UiKit.MergeTheme(host); // 主题包（B）+ 宿主字典（A），单一真值在 shared/DuotabUi
        }

        public static void Style(FrameworkElement host, FrameworkElement el, string key)
        {
            try { if (host.TryFindResource(key) is System.Windows.Style s && s.TargetType.IsInstanceOfType(el)) el.Style = s; }
            catch { }
        }
    }

    // ========================================================================
    //  SLD 幻灯片解析 → WPF Drawing
    // ========================================================================
    internal static class SldReader
    {
        private static readonly Dictionary<string, Drawing> Cache = new Dictionary<string, Drawing>(StringComparer.OrdinalIgnoreCase);

        private static readonly Color[] Aci =
        {
            Colors.Black, Color.FromRgb(255,0,0), Color.FromRgb(255,255,0), Color.FromRgb(0,255,0),
            Color.FromRgb(0,255,255), Color.FromRgb(0,0,255), Color.FromRgb(255,0,255), Colors.White,
            Color.FromRgb(128,128,128), Color.FromRgb(192,192,192),
        };

        private static Color AciColor(int i)
        {
            if (i >= 0 && i < Aci.Length) return Aci[i];
            if (i >= 250) { byte g = (byte)(51 + (i - 250) * 40); return Color.FromRgb(g, g, g); }
            // 10..249 粗略色相映射
            double h = ((i - 10) / 10) * 15.0;
            int sub = (i - 10) % 10;
            double v = sub < 2 ? 1 : sub < 4 ? 0.8 : sub < 6 ? 0.6 : sub < 8 ? 0.5 : 0.3;
            double s = sub % 2 == 0 ? 1 : 0.5;
            return Hsv(h, s, v);
        }

        private static Color Hsv(double h, double s, double v)
        {
            double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c, r, g, b;
            if (h < 60) { r = c; g = x; b = 0; } else if (h < 120) { r = x; g = c; b = 0; }
            else if (h < 180) { r = 0; g = c; b = x; } else if (h < 240) { r = 0; g = x; b = c; }
            else if (h < 300) { r = x; g = 0; b = c; } else { r = c; g = 0; b = x; }
            return Color.FromRgb((byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
        }

        public static Drawing Load(string path)
        {
            lock (Cache)
            {
                if (Cache.TryGetValue(path, out var d)) return d;
            }
            Drawing res = null;
            try { res = Parse(File.ReadAllBytes(path)); }
            catch (Exception ex) { Trace.Log("SLD 解析失败 " + path, ex); }
            lock (Cache) Cache[path] = res;
            return res;
        }

        public static void Invalidate(string path) { lock (Cache) Cache.Remove(path); }
        public static void Clear() { lock (Cache) Cache.Clear(); }

        private static Drawing Parse(byte[] b)
        {
            if (b.Length < 31 || Encoding.ASCII.GetString(b, 0, 13) != "AutoCAD Slide") return null;
            int p = 17;          // 签名 17 字节
            p += 2;              // 类型 + 级别
            int maxX = BitConverter.ToUInt16(b, p); p += 2;
            int maxY = BitConverter.ToUInt16(b, p); p += 2;
            p += 4;              // 宽高比
            p += 2;              // 硬件填充
            bool little = !(b[p] == 0x12 && b[p + 1] == 0x34); p += 2;   // 0x1234 测试字

            int Short(ref int q)
            {
                int v = little ? (short)(b[q] | (b[q + 1] << 8)) : (short)((b[q] << 8) | b[q + 1]);
                q += 2; return v;
            }

            var groups = new Dictionary<int, StreamGeometry>();
            var ctxs = new Dictionary<int, StreamGeometryContext>();
            int color = 7;
            double lx = 0, ly = 0;
            StreamGeometryContext Ctx()
            {
                if (!ctxs.TryGetValue(color, out var c))
                {
                    var g = new StreamGeometry();
                    groups[color] = g;
                    c = g.Open();
                    ctxs[color] = c;
                }
                return c;
            }
            var fills = new Dictionary<int, StreamGeometry>();
            var fctxs = new Dictionary<int, StreamGeometryContext>();
            List<Point> poly = null;
            void EmitPoly()
            {
                if (poly == null || poly.Count < 3) { poly = null; return; }
                if (!fctxs.TryGetValue(color, out var c))
                {
                    var g = new StreamGeometry { FillRule = FillRule.Nonzero };
                    fills[color] = g; c = g.Open(); fctxs[color] = c;
                }
                c.BeginFigure(poly[0], true, true);
                for (int i = 1; i < poly.Count; i++) c.LineTo(poly[i], true, false);
                poly = null;
            }
            void Line(double x1, double y1, double x2, double y2)
            {
                var c = Ctx();
                c.BeginFigure(new Point(x1, maxY - y1), false, false);
                c.LineTo(new Point(x2, maxY - y2), true, false);
            }

            while (p + 1 < b.Length)
            {
                int q = p;
                int w = Short(ref q) & 0xFFFF;
                int hi = w >> 8;
                if (hi <= 0x7F)
                {
                    if (q + 6 > b.Length) break;
                    double x1 = w, y1 = Short(ref q), x2 = Short(ref q), y2 = Short(ref q);
                    Line(x1, y1, x2, y2); lx = x1; ly = y1;
                }
                else if (hi == 0xFB)
                {
                    sbyte dx1 = (sbyte)(w & 0xFF);
                    if (q + 3 > b.Length) break;
                    sbyte dy1 = (sbyte)b[q], dx2 = (sbyte)b[q + 1], dy2 = (sbyte)b[q + 2]; q += 3;
                    double x1 = lx + dx1, y1 = ly + dy1;
                    Line(x1, y1, lx + dx2, ly + dy2); lx = x1; ly = y1;
                }
                else if (hi == 0xFC) break;
                else if (hi == 0xFD)
                {
                    if (q + 4 > b.Length) break;
                    int fx = Short(ref q), fy = Short(ref q);
                    if (fy < 0) { if (poly != null) EmitPoly(); else poly = new List<Point>(); }   // 起止标记
                    else if (poly != null) poly.Add(new Point(fx, maxY - fy));
                }
                else if (hi == 0xFE)
                {
                    sbyte dx = (sbyte)(w & 0xFF);
                    if (q + 1 > b.Length) break;
                    sbyte dy = (sbyte)b[q]; q += 1;
                    double nx = lx + dx, ny = ly + dy;
                    Line(lx, ly, nx, ny); lx = nx; ly = ny;
                }
                else if (hi == 0xFF) { if (poly != null) EmitPoly(); color = w & 0xFF; }
                else break;
                p = q;
            }

            var dg = new DrawingGroup();
            // 背景框定尺寸（保证 Uniform 缩放比例一致）
            dg.Children.Add(new GeometryDrawing(Brushes.Black, null, new RectangleGeometry(new Rect(0, 0, Math.Max(1, maxX), Math.Max(1, maxY)))));
            if (poly != null) EmitPoly();
            foreach (var kv in fills)
            {
                fctxs[kv.Key].Close();
                kv.Value.Freeze();
                var c = AciColor(kv.Key);
                if (c == Colors.Black) c = Colors.White;
                var br = new SolidColorBrush(c); br.Freeze();
                dg.Children.Add(new GeometryDrawing(br, null, kv.Value));
            }
            foreach (var kv in groups)
            {
                ctxs[kv.Key].Close();
                kv.Value.Freeze();
                var c = AciColor(kv.Key);
                if (c == Colors.Black) c = Colors.White;
                var pen = new Pen(new SolidColorBrush(c), Math.Max(1, maxX / 160.0));
                pen.Freeze();
                dg.Children.Add(new GeometryDrawing(null, pen, kv.Value));
            }
            dg.Freeze();
            return dg;
        }
    }

    // ========================================================================
    //  数据
    // ========================================================================
    internal class BlockItem
    {
        public string Category { get; set; }
        public string Name { get; set; }
        public string DwgPath { get; set; }
        public string SldPath => Path.ChangeExtension(DwgPath, ".sld");
        public string Hit { get; set; }   // 块内文字命中片段
    }

    [DataContract]
    public class IdxEntry
    {
        [DataMember] public string P;   // dwg 路径
        [DataMember] public long T;     // 修改时间 ticks
        [DataMember] public string X;   // 块内文字，\n 分隔
    }

    /// <summary>块内文字索引：增量建立（按修改时间），缓存到 %LocalAppData%\BlockLibExt\textindex.json。</summary>
    internal static class TextIndex
    {
        private static readonly string FilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BlockLibExt", "textindex.json");
        private static Dictionary<string, IdxEntry> _map;
        private static Queue<string> _todo;
        private static DispatcherTimer _timer;
        private static int _total, _done, _dirty;
        public static string Status = "";
        public static event Action Progress;
        public static event Action Changed;

        private static long Ticks(string f) { try { return File.GetLastWriteTimeUtc(f).Ticks; } catch { return 0; } }

        private static void Ensure()
        {
            if (_map != null) return;
            _map = new Dictionary<string, IdxEntry>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (File.Exists(FilePath))
                    using (var fs = File.OpenRead(FilePath))
                        foreach (var e in (List<IdxEntry>)new DataContractJsonSerializer(typeof(List<IdxEntry>)).ReadObject(fs))
                            if (e?.P != null) _map[e.P] = e;
            }
            catch (Exception ex) { Trace.Log("索引读取", ex); }
        }

        public static string Get(string dwg)
        {
            Ensure();
            return _map.TryGetValue(dwg, out var e) && e.T == Ticks(dwg) ? e.X : null;
        }

        public static void Start()
        {
            try
            {
                Ensure();
                if (_timer != null) return;
                foreach (var k in _map.Keys.Where(k => !File.Exists(k)).ToList()) { _map.Remove(k); _dirty++; }
                var files = Library.Categories().SelectMany(Library.Blocks).Select(b => b.DwgPath)
                    .Where(f => !_map.TryGetValue(f, out var e) || e.T != Ticks(f)).ToList();
                if (files.Count == 0) { Status = ""; if (_dirty > 0) Save(); return; }
                _todo = new Queue<string>(files); _total = files.Count; _done = 0;
                Trace.Log($"开始建立块内文字索引：{_total} 个文件");
                _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(20) };
                _timer.Tick += Tick;
                _timer.Start();
            }
            catch (Exception ex) { Trace.Log("索引 Start", ex); }
        }

        private static void Tick(object sender, EventArgs args)
        {
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                while (_todo.Count > 0 && sw.ElapsedMilliseconds < 60)
                {
                    var f = _todo.Dequeue(); _done++;
                    string x = "";
                    try { x = Extract(f); } catch (Exception ex) { Trace.Log("索引失败 " + f, ex); }
                    _map[f] = new IdxEntry { P = f, T = Ticks(f), X = x }; _dirty++;
                }
                Status = _todo.Count > 0 ? $"正在建立块内文字索引 {_done}/{_total}…" : "";
                if (_dirty >= 50 || _todo.Count == 0) Save();
                Progress?.Invoke();
                if (_todo.Count == 0)
                {
                    _timer.Stop(); _timer = null;
                    Trace.Log("块内文字索引完成");
                    Changed?.Invoke();
                }
            }
            catch (Exception ex) { Trace.Log("索引 Tick", ex); try { _timer?.Stop(); } catch { } _timer = null; }
        }

        private static string Extract(string f)
        {
            var list = new List<string>();
            var seen = new HashSet<string>();
            void Add(string t)
            {
                if (string.IsNullOrWhiteSpace(t)) return;
                t = t.Replace("\r", " ").Replace("\n", " ").Trim();
                if (seen.Add(t)) list.Add(t);
            }
            using (var db = new Database(false, true))
            {
                db.ReadDwgFile(f, FileOpenMode.OpenForReadAndAllShare, true, "");
                db.CloseInput(true);
                using (var tr = db.TransactionManager.StartOpenCloseTransaction())
                {
                    var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                    foreach (ObjectId bid in bt)
                    {
                        var btr = (BlockTableRecord)tr.GetObject(bid, OpenMode.ForRead);
                        if (btr.IsFromExternalReference) continue;
                        foreach (ObjectId id in btr)
                        {
                            var o = tr.GetObject(id, OpenMode.ForRead);
                            if (o is DBText dt) Add(dt.TextString);
                            else if (o is MText mt) Add(mt.Text);
                            else if (o is BlockReference br)
                                foreach (ObjectId aid in br.AttributeCollection)
                                    if (tr.GetObject(aid, OpenMode.ForRead) is AttributeReference ar) Add(ar.TextString);
                        }
                    }
                    tr.Commit();
                }
            }
            var r = string.Join("\n", list);
            return r.Length > 20000 ? r.Substring(0, 20000) : r;
        }

        private static void Save()
        {
            _dirty = 0;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                using (var fs = File.Create(FilePath))
                    new DataContractJsonSerializer(typeof(List<IdxEntry>)).WriteObject(fs, _map.Values.ToList());
            }
            catch (Exception ex) { Trace.Log("索引保存", ex); }
        }
    }

    internal static class Library
    {
        public static string Root => BlockLibClass.Settings.Root;

        public static List<string> Categories()
        {
            try
            {
                if (!Directory.Exists(Root)) return new List<string>();
                return Directory.GetDirectories(Root).Select(Path.GetFileName)
                    .OrderBy(s => s, StringComparer.CurrentCulture).ToList();
            }
            catch (Exception ex) { Trace.Log("Categories", ex); return new List<string>(); }
        }

        public static List<BlockItem> Blocks(string cat)
        {
            try
            {
                var dir = Path.Combine(Root, cat);
                if (!Directory.Exists(dir)) return new List<BlockItem>();
                return Directory.GetFiles(dir, "*.dwg")
                    .Select(f => new BlockItem { Category = cat, Name = Path.GetFileNameWithoutExtension(f), DwgPath = f })
                    .OrderBy(x => x.Name, StringComparer.CurrentCulture).ToList();
            }
            catch (Exception ex) { Trace.Log("Blocks " + cat, ex); return new List<BlockItem>(); }
        }

        public static bool ValidName(string n) =>
            !string.IsNullOrWhiteSpace(n) && n.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
    }

    // ========================================================================
    //  主面板
    // ========================================================================
    internal class BlockLibWindow : WpfWindow
    {
        private readonly ListBox _cats = new ListBox();
        private readonly TextBox _search = new TextBox();
        private readonly CheckBox _all = new CheckBox { Content = "搜索全部分类", VerticalAlignment = VerticalAlignment.Center };
        private readonly CheckBox _txt = new CheckBox { Content = "搜索块内文字", VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _idx = new TextBlock { Foreground = Brushes.Gray };
        private readonly WrapPanel _wrap = new WrapPanel();
        private readonly TextBlock _status = new TextBlock { Foreground = Brushes.Gray, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _rootText = new TextBlock { Foreground = Brushes.Gray, TextTrimming = TextTrimming.CharacterEllipsis };
        private BlockItem _selected;
        private Border _selectedTile;
        private readonly DispatcherTimer _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };

        private const double TileW = 96, TileH = 72;

        public BlockLibWindow()
        {
            // 统一主题：自包含主题包（B 打底）+ 宿主字典（A 增强）
            global::DuotabUi.UiKit.MergeTheme(this);
            Title = "常用块";
            Width = 1080; Height = 640;
            MinWidth = 640; MinHeight = 400;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = false;
            Background = new SolidColorBrush(Color.FromRgb(0xF8, 0xF8, 0xF8));
            LibTheme.Merge(this);
            Dispatcher.UnhandledException += (s, e) => { Trace.Log("Dispatcher 异常", e.Exception); e.Handled = true; };

            var root = new DockPanel { Margin = new Thickness(10) };
            Content = root;

            // ---- 左：分类 ----
            var left = new DockPanel { Width = 190, Margin = new Thickness(0, 0, 10, 0) };
            DockPanel.SetDock(left, Dock.Left);
            var lt = new TextBlock { Text = "分类", Margin = new Thickness(0, 0, 0, 4) };
            DockPanel.SetDock(lt, Dock.Top); left.Children.Add(lt);
            var lb = new StackPanel();
            DockPanel.SetDock(lb, Dock.Bottom);
            lb.Children.Add(Btn("新增分类...", (s, e) => NewCategory()));
            lb.Children.Add(Btn("删除分类...", (s, e) => DeleteCategory()));
            lb.Children.Add(Btn("分类改名...", (s, e) => RenameCategory()));
            lb.Children.Add(Btn("库目录...", (s, e) => ChooseRoot()));
            left.Children.Add(lb);
            _cats.Margin = new Thickness(0, 0, 0, 6);
            _cats.SelectionChanged += (s, e) =>
            {
                if (_cats.SelectedItem is string c) { BlockLibClass.Settings.LastCategory = c; BlockLibClass.Settings.Save(); }
                Refresh();
            };
            left.Children.Add(_cats);
            root.Children.Add(left);

            // ---- 右：搜索（top）→ 按钮（bottom）→ 网格（fill）----
            var right = new DockPanel();
            var top = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            DockPanel.SetDock(top, Dock.Top);
            var st = new TextBlock { Text = "搜索：", VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(st, Dock.Left); top.Children.Add(st);
            _all.IsChecked = BlockLibClass.Settings.SearchAll;
            _all.Margin = new Thickness(10, 0, 0, 0);
            _all.Click += (s, e) => { BlockLibClass.Settings.SearchAll = _all.IsChecked == true; BlockLibClass.Settings.Save(); Refresh(); };
            DockPanel.SetDock(_all, Dock.Right); top.Children.Add(_all);
            _txt.IsChecked = BlockLibClass.Settings.SearchText;
            _txt.Margin = new Thickness(10, 0, 0, 0);
            _txt.ToolTip = "同时搜索块内的单行/多行文字和属性（首次需建立索引）";
            _txt.Click += (s, e) =>
            {
                BlockLibClass.Settings.SearchText = _txt.IsChecked == true; BlockLibClass.Settings.Save();
                if (_txt.IsChecked == true) TextIndex.Start();
                Refresh();
            };
            DockPanel.SetDock(_txt, Dock.Right); top.Children.Add(_txt);
            var clr = Btn("清除", (s, e) => { _search.Text = ""; _search.Focus(); });
            clr.Margin = new Thickness(6, 0, 0, 0); clr.MinWidth = 56;
            DockPanel.SetDock(clr, Dock.Right); top.Children.Add(clr);
            _search.Height = 28; _search.VerticalContentAlignment = VerticalAlignment.Center;
            _search.ToolTip = "按块名过滤，空格分隔多个关键字（同时包含）；支持拼音首字母以外的任意子串";
            LibTheme.Style(this, _search, "NormalTextBox");
            _search.TextChanged += (s, e) => { _debounce.Stop(); _debounce.Start(); };
            _search.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) _search.Text = "";
                else if (e.Key == Key.Enter && _wrap.Children.Count > 0 && _wrap.Children[0] is FrameworkElement fe && fe.Tag is BlockItem bi)
                { Select(bi, fe as Border); Insert(); }
            };
            top.Children.Add(_search);
            right.Children.Add(top);
            _debounce.Tick += (s, e) => { _debounce.Stop(); Refresh(); };

            var bottom = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
            DockPanel.SetDock(bottom, Dock.Bottom);
            var bp = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(bp, Dock.Right);
            bp.Children.Add(Btn("添加块...", (s, e) => AddBlock(), 84));
            bp.Children.Add(Btn("删除", (s, e) => DeleteBlock(), 64));
            bp.Children.Add(Btn("改名...", (s, e) => RenameBlock(), 64));
            bp.Children.Add(Btn("预览", (s, e) => Preview(), 64));
            bp.Children.Add(Btn("重新生成预览 ▾", (s, e) =>
            {
                var bt = (Button)s;
                var cm = new System.Windows.Controls.ContextMenu
                {
                    PlacementTarget = bt,
                    Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
                };
                void Item(string t, int k) { var mi = new MenuItem { Header = t }; mi.Click += (a, b) => Regen(k); cm.Items.Add(mi); }
                Item("选中的块", 0); Item("当前分类", 1); Item("全部分类", 2);
                cm.IsOpen = true;
            }, 110));
            var ins = Btn("插入", (s, e) => Insert(), 96); ins.Margin = new Thickness(16, 0, 4, 0);
            bp.Children.Add(ins);
            bp.Children.Add(Btn("退出", (s, e) => Close(), 72));
            bottom.Children.Add(bp);
            var info = new StackPanel();
            info.Children.Add(_status);
            info.Children.Add(_rootText);
            info.Children.Add(_idx);
            bottom.Children.Add(info);
            right.Children.Add(bottom);

            var sv = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xDD, 0xDD, 0xDD)),
                Content = _wrap,
            };
            var svBorder = new Border { BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(Color.FromRgb(0xDD, 0xDD, 0xDD)), Child = sv };
            right.Children.Add(svBorder);
            root.Children.Add(right);

            PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape && !_search.IsKeyboardFocused) Close(); };
            Loaded += (s, e) => { LoadCategories(BlockLibClass.Settings.LastCategory); _search.Focus(); };
            Action prog = () => _idx.Text = TextIndex.Status;
            Action done = () => { _idx.Text = TextIndex.Status; if (_txt.IsChecked == true && !string.IsNullOrWhiteSpace(_search.Text)) Refresh(); };
            TextIndex.Progress += prog; TextIndex.Changed += done;
            Closed += (s, e) => { TextIndex.Progress -= prog; TextIndex.Changed -= done; };
            Loaded += (s, e) => { if (_txt.IsChecked == true) TextIndex.Start(); };
        }

        private Button Btn(string text, RoutedEventHandler h, double minW = 0)
        {
            var b = new Button { Content = text, Height = 28, Margin = new Thickness(0, 0, 4, 4), Padding = new Thickness(10, 0, 10, 0) };
            if (minW > 0) b.MinWidth = minW;
            LibTheme.Style(this, b, "NormalButtonStyle");
            b.Click += h;
            return b;
        }

        // ---------------- 列表刷新 ----------------
        private void LoadCategories(string select)
        {
            _rootText.Text = "库目录：" + Library.Root + (Directory.Exists(Library.Root) ? "" : "（不存在）");
            var cats = Library.Categories();
            _cats.ItemsSource = cats;
            int i = string.IsNullOrEmpty(select) ? -1 : cats.IndexOf(select);
            _cats.SelectedIndex = i >= 0 ? i : (cats.Count > 0 ? 0 : -1);
            Refresh();
        }

        private void Refresh()
        {
            try
            {
                string q = _search.Text?.Trim() ?? "";
                var keys = q.Split(new[] { ' ', '　' }, StringSplitOptions.RemoveEmptyEntries);
                IEnumerable<BlockItem> items;
                bool global = keys.Length > 0 && _all.IsChecked == true;
                if (global)
                    items = Library.Categories().SelectMany(Library.Blocks);
                else
                    items = _cats.SelectedItem is string c ? Library.Blocks(c) : Enumerable.Empty<BlockItem>();
                if (keys.Length > 0)
                    items = items.Where(b => Match(b, keys, global));
                var list = items.ToList();

                _wrap.Children.Clear();
                _selected = null; _selectedTile = null;
                foreach (var b in list) _wrap.Children.Add(MakeTile(b, global));
                string scope = global ? "全部分类" : (_cats.SelectedItem as string ?? "");
                _status.Text = keys.Length > 0 ? $"搜索「{q}」于 {scope}：{list.Count} 个块" : $"{scope}：{list.Count} 个块";
            }
            catch (Exception ex) { Trace.Log("Refresh", ex); }
        }

        private bool Match(BlockItem b, string[] keys, bool global)
        {
            b.Hit = null;
            string x = _txt.IsChecked == true ? TextIndex.Get(b.DwgPath) : null;
            foreach (var k in keys)
            {
                if (b.Name.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0) continue;
                if (global && b.Category.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0) continue;
                if (x != null)
                {
                    int i = x.IndexOf(k, StringComparison.OrdinalIgnoreCase);
                    if (i >= 0) { if (b.Hit == null) b.Hit = HitLine(x, i); continue; }
                }
                return false;
            }
            return true;
        }

        private static string HitLine(string x, int i)
        {
            int a = i > 0 ? x.LastIndexOf('\n', i - 1) : -1;
            int e = x.IndexOf('\n', i);
            a = a < 0 ? 0 : a + 1; if (e < 0) e = x.Length;
            var l = x.Substring(a, e - a);
            return l.Length > 40 ? l.Substring(0, 40) + "…" : l;
        }

        private Border MakeTile(BlockItem b, bool showCat)
        {
            var sp = new StackPanel();
            var img = new Border { Width = TileW, Height = TileH, Background = Brushes.Black };
            Drawing d = File.Exists(b.SldPath) ? SldReader.Load(b.SldPath) : null;
            if (d == null) Trace.Log("无预览 " + b.SldPath + " exists=" + File.Exists(b.SldPath));
            if (d != null) img.Child = new Image { Source = new DrawingImage(d), Stretch = Stretch.Uniform };
            else img.Child = new TextBlock { Text = "无预览", Foreground = Brushes.Gray, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(img);
            sp.Children.Add(new TextBlock
            {
                Text = b.Name, Width = TileW, TextTrimming = TextTrimming.CharacterEllipsis,
                TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 2, 0, 0),
            });
            if (showCat)
                sp.Children.Add(new TextBlock { Text = b.Category, Width = TileW, Foreground = Brushes.Gray, FontSize = 10, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });

            if (!string.IsNullOrEmpty(b.Hit))
                sp.Children.Add(new TextBlock
                {
                    Text = "“" + b.Hit + "”", Width = TileW, FontSize = 10, ToolTip = "块内文字：" + b.Hit,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x02, 0x61, 0xBF)),
                    TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
                });
            var tile = new Border
            {
                Child = sp, Tag = b, Margin = new Thickness(4), Padding = new Thickness(2),
                BorderThickness = new Thickness(2), BorderBrush = Brushes.Transparent, CornerRadius = new CornerRadius(3),
                ToolTip = $"{b.Category} / {b.Name}\n双击插入，右键放大预览",
                Cursor = Cursors.Hand,
            };
            tile.MouseRightButtonUp += (s, e) => { Select(b, tile); Preview(); e.Handled = true; };
            tile.MouseLeftButtonDown += (s, e) =>
            {
                Select(b, tile);
                if (e.ClickCount == 2) Insert();
            };
            return tile;
        }

        private void Select(BlockItem b, Border tile)
        {
            if (_selectedTile != null) _selectedTile.BorderBrush = Brushes.Transparent;
            _selected = b; _selectedTile = tile;
            if (tile != null) tile.BorderBrush = new SolidColorBrush(Color.FromRgb(0x02, 0x61, 0xBF));
            _status.Text = $"选中：{b.Category} / {b.Name}";
        }

        // ---------------- 放大预览 ----------------
        private WpfWindow _pv;
        private void Preview()
        {
            if (_selected == null) { Msg("请先选择一个块。"); return; }
            var b = _selected;
            Drawing d = File.Exists(b.SldPath) ? SldReader.Load(b.SldPath) : null;
            if (d == null) { Msg("该块没有预览图（.sld）。"); return; }
            try { _pv?.Close(); } catch { }
            var w = new WpfWindow
            {
                Title = $"预览 - {b.Category} / {b.Name}", Width = 900, Height = 680,
                Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
                Background = Brushes.Black,
            };
            LibTheme.Merge(w);
            // 矢量重绘：缩放只变换几何，不缩放线宽（始终 1 像素），放大保持清晰
            var host = new SldView(d);
            host.MouseWheel += (s, e) => host.ZoomAt(e.GetPosition(host), e.Delta > 0 ? 1.25 : 1 / 1.25);
            Point? drag = null;
            host.MouseLeftButtonDown += (s, e) =>
            {
                if (e.ClickCount == 2) { host.Reset(); return; }
                drag = e.GetPosition(host); host.CaptureMouse();
            };
            host.MouseMove += (s, e) =>
            {
                if (drag == null) return;
                var q = e.GetPosition(host);
                host.Pan(q - drag.Value); drag = q;
            };
            host.MouseLeftButtonUp += (s, e) => { drag = null; host.ReleaseMouseCapture(); };

            var dock = new DockPanel();
            var bar = new DockPanel { Background = new SolidColorBrush(Color.FromRgb(0xF8, 0xF8, 0xF8)) };
            DockPanel.SetDock(bar, Dock.Bottom);
            var bins = new Button { Content = "插入", MinWidth = 80, Height = 28, Margin = new Thickness(6) };
            var bclose = new Button { Content = "关闭", MinWidth = 72, Height = 28, Margin = new Thickness(0, 6, 6, 6), IsCancel = true };
            LibTheme.Style(w, bins, "NormalButtonStyle"); LibTheme.Style(w, bclose, "NormalButtonStyle");
            bins.Click += (s, e) => { w.Close(); Insert(); };
            bclose.Click += (s, e) => w.Close();
            DockPanel.SetDock(bclose, Dock.Right); bar.Children.Add(bclose);
            DockPanel.SetDock(bins, Dock.Right); bar.Children.Add(bins);
            bar.Children.Add(new TextBlock { Text = "滚轮缩放 · 左键拖动 · 双击复位 · Esc 关闭", Foreground = Brushes.Gray, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) });
            dock.Children.Add(bar);
            dock.Children.Add(host);
            w.Content = dock;
            w.Closed += (s, e) => { if (_pv == w) _pv = null; };
            _pv = w;
            w.Show();
        }

        private void Regen(int scope)
        {
            List<string> list;
            if (scope == 0)
            {
                if (_selected == null) { Msg("请先选择一个块。"); return; }
                list = new List<string> { _selected.DwgPath };
            }
            else if (scope == 1)
            {
                if (!(_cats.SelectedItem is string c)) { Msg("请先选择分类。"); return; }
                list = Library.Blocks(c).Select(x => x.DwgPath).ToList();
            }
            else list = Library.Categories().SelectMany(Library.Blocks).Select(x => x.DwgPath).ToList();
            if (list.Count == 0) { Msg("没有可生成的块。"); return; }
            if (list.Count > 1 && !Confirm($"将重新生成 {list.Count} 个块的预览（覆盖原 .sld），期间会临时切换视图。继续吗？")) return;
            Hide();
            BlockLibClass.Submit(new PendingRequest { Kind = "regen", Paths = list });
        }

        // ---------------- 块操作 ----------------
        private void Insert()
        {
            if (_selected == null) { Msg("请先选择一个块。"); return; }
            var b = _selected;
            Hide();
            BlockLibClass.Submit(new PendingRequest { Kind = "insert", DwgPath = b.DwgPath, BlockName = b.Name });
        }

        private string _pendingAddPath;
        private bool _pickingName;
        private string _nameDraft = "";

        private void AddBlock()
        {
            if (!(_cats.SelectedItem is string c)) { Msg("请先选择或新增一个分类。"); return; }
            var n = AskName(_nameDraft, out bool pick);
            if (pick)
            {
                _pickingName = true;
                Hide();
                BlockLibClass.Submit(new PendingRequest { Kind = "picktext" });
                return;
            }
            _nameDraft = "";
            if (n == null) return;
            if (!Library.ValidName(n)) { Msg("名称含非法字符。"); return; }
            var path = Path.Combine(Library.Root, c, n + ".dwg");
            if (File.Exists(path) && !Confirm($"「{n}」已存在，覆盖吗？")) return;
            _pendingAddPath = path;
            SldReader.Invalidate(Path.ChangeExtension(path, ".sld"));
            Hide();
            BlockLibClass.Submit(new PendingRequest { Kind = "add", DwgPath = path, BlockName = n });
        }

        /// <summary>命令执行完毕后由扩展回调：重新显示并刷新。</summary>
        internal void AfterExec()
        {
            try
            {
                SldReader.Clear();
                if (_pickingName)
                {
                    _pickingName = false;
                    var t = BlockLibClass.PickedText; BlockLibClass.PickedText = null;
                    if (!string.IsNullOrEmpty(t)) _nameDraft = t;
                    Show(); Activate();
                    Dispatcher.BeginInvoke(new Action(AddBlock));
                    return;
                }
                if (_pendingAddPath != null)
                {
                    var p = Path.ChangeExtension(_pendingAddPath, ".sld");
                    _pendingAddPath = null;
                    // MSLIDE 在命令队列中异步完成，稍后再刷新一次缩略图
                    var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
                    t.Tick += (s, e) => { t.Stop(); SldReader.Invalidate(p); Refresh(); };
                    t.Start();
                }
                if (_txt.IsChecked == true) TextIndex.Start();
                Show(); Activate();
                Refresh();
            }
            catch (Exception ex) { Trace.Log("AfterExec", ex); }
        }

        private void DeleteBlock()
        {
            if (_selected == null) { Msg("请先选择一个块。"); return; }
            if (!Confirm($"确定删除块「{_selected.Name}」吗？（删除 dwg 与 sld 文件，无法恢复）")) return;
            try
            {
                File.Delete(_selected.DwgPath);
                if (File.Exists(_selected.SldPath)) File.Delete(_selected.SldPath);
            }
            catch (Exception ex) { Msg("删除失败：" + ex.Message); }
            Refresh();
        }

        private void RenameBlock()
        {
            if (_selected == null) { Msg("请先选择一个块。"); return; }
            var n = Ask("块改名", "新名称：", _selected.Name);
            if (n == null || n == _selected.Name) return;
            if (!Library.ValidName(n)) { Msg("名称含非法字符。"); return; }
            var dir = Path.GetDirectoryName(_selected.DwgPath);
            var nd = Path.Combine(dir, n + ".dwg");
            if (File.Exists(nd)) { Msg("同名块已存在。"); return; }
            try
            {
                File.Move(_selected.DwgPath, nd);
                if (File.Exists(_selected.SldPath)) File.Move(_selected.SldPath, Path.ChangeExtension(nd, ".sld"));
            }
            catch (Exception ex) { Msg("改名失败：" + ex.Message); }
            Refresh();
        }

        // ---------------- 分类操作 ----------------
        private void NewCategory()
        {
            var n = Ask("新增分类", "名称：", "");
            if (n == null) return;
            if (!Library.ValidName(n)) { Msg("名称含非法字符。"); return; }
            try { Directory.CreateDirectory(Path.Combine(Library.Root, n)); }
            catch (Exception ex) { Msg("新增失败：" + ex.Message); return; }
            LoadCategories(n);
        }

        private void DeleteCategory()
        {
            if (!(_cats.SelectedItem is string c)) return;
            if (!Confirm($"警告：删除分类「{c}」将连同分类下的所有块全部删除，无法恢复，确定要删除吗？")) return;
            try { Directory.Delete(Path.Combine(Library.Root, c), true); }
            catch (Exception ex) { Msg("删除失败：" + ex.Message); }
            LoadCategories(null);
        }

        private void RenameCategory()
        {
            if (!(_cats.SelectedItem is string c)) return;
            var n = Ask("分类改名", "新名称：", c);
            if (n == null || n == c) return;
            if (!Library.ValidName(n)) { Msg("名称含非法字符。"); return; }
            try { Directory.Move(Path.Combine(Library.Root, c), Path.Combine(Library.Root, n)); }
            catch (Exception ex) { Msg("改名失败：" + ex.Message); return; }
            LoadCategories(n);
        }

        private void ChooseRoot()
        {
            using (var dlg = new System.Windows.Forms.FolderBrowserDialog { Description = "选择常用块库根目录（子文件夹 = 分类）", SelectedPath = Library.Root })
            {
                if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
                BlockLibClass.Settings.Root = dlg.SelectedPath;
                BlockLibClass.Settings.Save();
            }
            LoadCategories(null);
        }

        // ---------------- 小对话框 ----------------
        private void Msg(string s) => MessageBox.Show(this, s, "常用块", MessageBoxButton.OK, MessageBoxImage.Information);
        private bool Confirm(string s) => MessageBox.Show(this, s, "常用块", MessageBoxButton.OKCancel, MessageBoxImage.Warning) == MessageBoxResult.OK;

        private string AskName(string init, out bool pick)
        {
            bool picked = false;
            var w = new WpfWindow
            {
                Title = "添加块", Width = 380, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
                Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
                Background = Background,
            };
            LibTheme.Merge(w);
            var sp = new StackPanel { Margin = new Thickness(14) };
            sp.Children.Add(new TextBlock { Text = "块名称：", Margin = new Thickness(0, 0, 0, 4) });
            var row0 = new DockPanel();
            var pb = new Button { Content = "拾取 <", MinWidth = 64, Height = 28, Margin = new Thickness(6, 0, 0, 0), ToolTip = "从图中拾取文字（块内文字也可）" };
            LibTheme.Style(w, pb, "NormalButtonStyle");
            pb.Click += (s, e) => { picked = true; w.DialogResult = false; };
            DockPanel.SetDock(pb, Dock.Right);
            row0.Children.Add(pb);
            var tb = new TextBox { Text = init ?? "", Height = 28, VerticalContentAlignment = VerticalAlignment.Center };
            LibTheme.Style(w, tb, "NormalTextBox");
            row0.Children.Add(tb);
            sp.Children.Add(row0);
            sp.Children.Add(new TextBlock { Text = "选单个块时按原块定义和插入点保存；否则需指定基点。", Foreground = Brushes.Gray, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap });
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            var ok = new Button { Content = "确定", MinWidth = 72, Height = 28, Margin = new Thickness(0, 0, 6, 0), IsDefault = true };
            var cancel = new Button { Content = "取消", MinWidth = 72, Height = 28, IsCancel = true };
            LibTheme.Style(w, ok, "NormalButtonStyle"); LibTheme.Style(w, cancel, "NormalButtonStyle");
            ok.Click += (s, e) => w.DialogResult = true;
            row.Children.Add(ok); row.Children.Add(cancel);
            sp.Children.Add(row);
            w.Content = sp;
            w.Loaded += (s, e) => { tb.Focus(); tb.SelectAll(); };
            bool res = w.ShowDialog() == true;
            pick = picked;
            if (picked) _nameDraft = tb.Text;
            return res ? tb.Text.Trim() : null;
        }

        private string Ask(string title, string label, string init)
        {
            var w = new WpfWindow
            {
                Title = title, Width = 340, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
                Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
                Background = Background,
            };
            LibTheme.Merge(w);
            var sp = new StackPanel { Margin = new Thickness(14) };
            sp.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 4) });
            var tb = new TextBox { Text = init, Height = 28, VerticalContentAlignment = VerticalAlignment.Center };
            LibTheme.Style(w, tb, "NormalTextBox");
            sp.Children.Add(tb);
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            var ok = new Button { Content = "确定", MinWidth = 72, Height = 28, Margin = new Thickness(0, 0, 6, 0), IsDefault = true };
            var cancel = new Button { Content = "取消", MinWidth = 72, Height = 28, IsCancel = true };
            LibTheme.Style(w, ok, "NormalButtonStyle"); LibTheme.Style(w, cancel, "NormalButtonStyle");
            ok.Click += (s, e) => w.DialogResult = true;
            row.Children.Add(ok); row.Children.Add(cancel);
            sp.Children.Add(row);
            w.Content = sp;
            w.Loaded += (s, e) => { tb.Focus(); tb.SelectAll(); };
            return w.ShowDialog() == true ? tb.Text.Trim() : null;
        }
    }

    // ========================================================================
    //  插件页行 + 设置页 + 图标
    // ========================================================================
    internal static class LibHeaderView
    {
        public static System.Windows.Controls.UserControl Create(BlockLibClass ext)
        {
            var root = new System.Windows.Controls.UserControl();
            LibTheme.Merge(root);
            var grid = new Grid();
            root.Content = grid;
            var mi = new MenuItem { HorizontalContentAlignment = HorizontalAlignment.Stretch };
            mi.Click += (s, e) => { try { Class.CommandClick.SendCommand(BlockLibClass.ShowCommand, true); } catch { } };
            mi.Icon = new Border { Width = 16, Height = 16, Background = new DrawingBrush(LibIcon.Drawing) { Stretch = Stretch.Uniform } };
            mi.Header = new TextBlock { Text = ext.Name, VerticalAlignment = VerticalAlignment.Center };
            grid.Children.Add(mi);
            return root;
        }
    }

    internal class LibSettingsView : System.Windows.Controls.UserControl
    {
        public LibSettingsView()
        {
            // 统一主题：自包含主题包（B 打底）+ 宿主字典（A 增强）
            global::DuotabUi.UiKit.MergeTheme(this);
            LibTheme.Merge(this);
            var sp = new StackPanel { Margin = new Thickness(12) };
            sp.Children.Add(new TextBlock { Text = "常用块库根目录（子文件夹 = 分类，*.dwg = 块，*.sld = 预览）：", Margin = new Thickness(0, 0, 0, 4) });
            var row = new DockPanel();
            var tb = new TextBox { Text = BlockLibClass.Settings.Root, Height = 28, VerticalContentAlignment = VerticalAlignment.Center };
            LibTheme.Style(this, tb, "NormalTextBox");
            var fb = new TextBlock { Foreground = Brushes.Gray, Margin = new Thickness(0, 6, 0, 0) };
            var apply = new Button { Content = "应用", MinWidth = 60, Height = 28, Margin = new Thickness(6, 0, 0, 0) };
            LibTheme.Style(this, apply, "NormalButtonStyle");
            apply.Click += (s, e) =>
            {
                BlockLibClass.Settings.Root = tb.Text.Trim();
                BlockLibClass.Settings.Save();
                fb.Text = Directory.Exists(BlockLibClass.Settings.Root) ? "已生效。" : "已保存，但目录不存在。";
            };
            DockPanel.SetDock(apply, Dock.Right);
            row.Children.Add(apply);
            row.Children.Add(tb);
            sp.Children.Add(row);
            sp.Children.Add(fb);
            sp.Children.Add(new TextBlock { Text = "快捷命令（打开常用块面板）：", Margin = new Thickness(0, 14, 0, 4) });
            var crow = new DockPanel();
            var ctb = new TextBox { Text = BlockLibClass.ShowCommand, Width = 140, Height = 28, VerticalContentAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
            LibTheme.Style(this, ctb, "NormalTextBox");
            var cfb = new TextBlock { Foreground = Brushes.Gray, Margin = new Thickness(0, 6, 0, 0) };
            var capply = new Button { Content = "应用", MinWidth = 60, Height = 28, Margin = new Thickness(6, 0, 0, 0) };
            var creset = new Button { Content = "恢复默认", MinWidth = 72, Height = 28, Margin = new Thickness(6, 0, 0, 0) };
            LibTheme.Style(this, capply, "NormalButtonStyle"); LibTheme.Style(this, creset, "NormalButtonStyle");
            void ApplyCmd(string v)
            {
                var err = BlockLibClass.ChangeCommand(v);
                ctb.Text = BlockLibClass.ShowCommand;
                cfb.Text = err ?? ("已生效：在命令行输入 " + BlockLibClass.ShowCommand + " 打开面板。");
            }
            capply.Click += (s, e) => ApplyCmd(ctb.Text);
            creset.Click += (s, e) => ApplyCmd(BlockLibClass.DefaultCommand);
            ctb.KeyDown += (s, e) => { if (e.Key == System.Windows.Input.Key.Enter) ApplyCmd(ctb.Text); };
            DockPanel.SetDock(ctb, Dock.Left); crow.Children.Add(ctb);
            DockPanel.SetDock(capply, Dock.Left); crow.Children.Add(capply);
            DockPanel.SetDock(creset, Dock.Left); crow.Children.Add(creset);
            crow.Children.Add(new Border());
            sp.Children.Add(crow);
            sp.Children.Add(cfb);
            Content = sp;
        }
    }

    internal static class LibIcon
    {
        private static DrawingGroup _g;
        private static ImageSource _img;
        public static DrawingGroup Drawing { get { Ensure(); return _g; } }
        public static ImageSource Create() { Ensure(); return _img; }

        private static void Ensure()
        {
            if (_g != null) return;
            var g = new DrawingGroup();
            void Add(string data, string fill)
            {
                var geo = Geometry.Parse(data); geo.Freeze();
                var br = new SolidColorBrush((Color)ColorConverter.ConvertFromString(fill)); br.Freeze();
                var gd = new GeometryDrawing(br, new Pen(Brushes.DimGray, 0.8), geo); gd.Freeze();
                g.Children.Add(gd);
            }
            Add("M2,2 L11,2 L11,11 L2,11 Z", "#4A90D9");
            Add("M13,2 L22,2 L22,11 L13,11 Z", "#9BB7D4");
            Add("M2,13 L11,13 L11,22 L2,22 Z", "#9BB7D4");
            Add("M16.5,13 A3.5,3.5 0 1 1 16.49,13 Z M19,19 L22.5,22.5", "#FFC53D");
            g.Freeze(); _g = g;
            var img = new DrawingImage(g); img.Freeze(); _img = img;
        }
    }
}
