// ============================================================================
//  YunXianExt v1.1 —— 图纸批注（修订云线），移植 04老版图纸批注（YX，YunXian_rename）.VLX
//  命令 YUNXIAN（别名默认 YX），"Duotab" 组，(CommandFlags)0
//  流程：连续画多个云线（回车/空格结束）→ 指定一点 → 每个云线一根引线汇到同一个批注
//  批注 = MText(XData 记录外框/引线句柄) + 外框 + 引线；编辑/移动文字后外框和引线自动跟随
//  配置 %LocalAppData%\YunXianExt\settings.json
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
using System.Windows.Media;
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
using AcColor = Autodesk.AutoCAD.Colors.Color;
using WinColor = System.Windows.Media.Color;

namespace YunXianExt
{
    internal static class Trace
    {
        private static readonly string P =
            System.IO.Path.Combine(System.IO.Path.GetTempPath(), "YunXianExt_trace.log");
        public static void Log(string msg, Exception ex = null)
        {
            try
            {
                File.AppendAllText(P, $"{DateTime.Now:HH:mm:ss.fff}  {msg}" +
                    (ex != null ? "\n    " + ex : "") + "\n", Encoding.UTF8);
            }
            catch { }
        }
    }

    public class YunXianClass : IDTExtension, INotifyPropertyChanged
    {
        private static int _live;
        private static YunXianClass _current;
        private static void MainCmd() => _current?.RunMain();

        public const string MainCommand = "YUNXIAN";
        private static bool _running;

        public string Guid => "8E41C7A2-5D3B-4F96-B0A1-6C2E9F47D3B8";
        public Version LimitedVersion => new Version("4.0.0.0");
        public Version Version => new Version("1.1.0.0");
        public string Name => "图纸批注";
        public string Description => "修订云线批注：矩形/菱形/椭圆/圆形/任意 → 云线，可连续画多个云线汇到同一个批注（时间/作者/批注），编辑文字后外框自动跟随。命令 YUNXIAN / YX，命令行 S 设置。";
        public string Author => "OranceTools 移植";
        public string Copyright => "Ⓒ2026";
        public string Url => "";
        public UserControl HeaderView => null;
        public UserControl SettingView
        {
            get
            {
                try { return new SettingsView(this, true); }
                catch (Exception ex) { Trace.Log("SettingView 异常", ex); return null; }
            }
        }

        internal string ApplyAlias(string alias)
        {
            var s = ExtensionSettings.Load();
            s.CommandAlias = ExtensionSettings.NormalizeAlias(alias);
            s.Save();
            QuickCommand.Register(s.CommandAlias, MainCmd, force: true);
            return s.CommandAlias;
        }

        public RelayCommand Command => new RelayCommand((Action)delegate
        {
            var w = DocumentTab.DocWindow;
            Action run = delegate
            {
                try { CommandClick.SendCommand(MainCommand, true); }
                catch (Exception ex) { Trace.Log("派发命令异常", ex); }
            };
            if (w != null) w.Dispatcher.BeginInvoke(run, System.Windows.Threading.DispatcherPriority.Background);
            else run();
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

        public YunXianClass()
        {
            _live++; _current = this;
            Trace.Log("================ 新实例 ctor ================");
            try
            {
                AppDomain.CurrentDomain.UnhandledException += (s, e) => Trace.Log("AppDomain.UnhandledException: " + e.ExceptionObject);
                if (DocumentTab.DocWindow != null) DocumentTab.DocWindow.Dispatcher.Invoke(Initial);
                else Initial();
            }
            catch (Exception ex) { Trace.Log("ctor 异常", ex); }
        }

        private void Initial()
        {
            try { Utils.RemoveCommand("Duotab", MainCommand); } catch { }
            try { Utils.AddCommand("Duotab", MainCommand, MainCommand, (CommandFlags)0, new CommandCallback(MainCmd)); }
            catch (Exception ex) { Trace.Log("注册 YUNXIAN 异常", ex); }
            try { QuickCommand.Register(ExtensionSettings.Load().CommandAlias, MainCmd, force: true); }
            catch (Exception ex) { Trace.Log("注册别名异常", ex); }
            if (_live == 1) NoteReactor.Start();
            Trace.Log("命令注册完成");
        }

        public void Dispose()
        {
            _live--;
            Trace.Log($"Dispose (_live={_live})");
            if (_live <= 0)
            {
                try { Utils.RemoveCommand("Duotab", MainCommand); } catch { }
                QuickCommand.Unregister();
                NoteReactor.Stop();
                _current = null;
            }
        }

        // ======================= 命令上下文 =======================
        private static readonly string[] ShapeNames = { "矩形", "菱形", "椭圆", "圆形", "任意" };

        private void RunMain()
        {
            if (_running) return;
            _running = true;
            try
            {
                var doc = Application.DocumentManager.MdiActiveDocument;
                if (doc == null) return;
                var ed = doc.Editor;
                var s = ExtensionSettings.Load();
                var clouds = new List<ObjectId>();
                while (true)
                {
                    int shape = Math.Max(0, Math.Min(4, s.Shape));
                    if (clouds.Count == 0) ed.WriteMessage($"\n************{ShapeNames[shape]}批注************");
                    string first = shape == 3 ? "\n指定圆的圆心" : shape == 4 ? "\n指定起点" : shape == 2 ? "\n指定轴的第一点" : "\n指定第一个角点";
                    string tail = clouds.Count > 0 ? $" [设置(S)] <回车结束，已画 {clouds.Count} 个>:" : " [设置(S)]:";
                    var po = new PromptPointOptions(first + tail, "S") { AllowNone = clouds.Count > 0 };
                    var pr = ed.GetPoint(po);
                    if (pr.Status == PromptStatus.Keyword)
                    {
                        SettingsWindow.ShowModal();
                        s = ExtensionSettings.Load();
                        continue;
                    }
                    if (pr.Status == PromptStatus.None) break;
                    if (pr.Status != PromptStatus.OK) return;   // Esc：已画云线保留，不出批注

                    Curve curve = BuildShape(ed, shape, pr.Value);
                    if (curve == null) continue;
                    var id = MakeCloud(doc, s, curve);
                    if (!id.IsNull) clouds.Add(id);
                }
                if (clouds.Count > 0) Annotate(doc, s, clouds);
            }
            catch (Exception ex)
            {
                Trace.Log("RunMain 异常", ex);
                try { Application.DocumentManager.MdiActiveDocument?.Editor.WriteMessage("\n图纸批注失败：" + ex.Message); } catch { }
            }
            finally { _running = false; }
        }

        private ObjectId MakeCloud(Document doc, ExtensionSettings s, Curve curve)
        {
            var ed = doc.Editor; var db = doc.Database;
            using (doc.LockDocument()) EnsureLayer(db, s);

            ObjectId baseId;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var btr = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                curve.Layer = s.Layer; curve.ColorIndex = s.CloudColor;
                baseId = btr.AppendEntity(curve);
                tr.AddNewlyCreatedDBObject(curve, true);
                tr.Commit();
            }

            ObjectId cloudId = baseId;
            if (CurveLength(db, baseId) >= 12.0 * s.Scale)
            {
                try
                {
                    object oldEcho = Application.GetSystemVariable("CMDECHO");
                    Application.SetSystemVariable("CMDECHO", 0);
                    try
                    {
                        double min = s.Arc * s.Scale, max = min * (1 + s.Jitter / 100.0);
                        ed.Command("_.REVCLOUD", "_A", min, max, "_S", "_C", "_O", "", baseId, "_N");
                    }
                    finally { Application.SetSystemVariable("CMDECHO", oldEcho); }
                    var last = Utils.EntLast();
                    if (!last.IsNull && !last.IsErased) cloudId = last;
                }
                catch (Exception ex) { Trace.Log("REVCLOUD 失败", ex); ed.WriteMessage("\n生成修订云线失败：" + ex.Message); }
            }
            else ed.WriteMessage("\n实体太小,无法生成修订云线!");

            using (doc.LockDocument())
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var ent = tr.GetObject(cloudId, OpenMode.ForWrite) as Entity;
                if (ent != null)
                {
                    ent.Layer = s.Layer; ent.ColorIndex = s.CloudColor;
                    if (ent is Polyline pl && s.LineWidth > 0) pl.ConstantWidth = s.LineWidth * s.Scale;
                }
                tr.Commit();
            }
            return cloudId;
        }

        private void Annotate(Document doc, ExtensionSettings s, List<ObjectId> clouds)
        {
            var ed = doc.Editor; var db = doc.Database;
            if (!s.ShowDate && !s.ShowAuthor && !s.ShowNote) return;

            var mids = new List<Point3d>();
            using (var tr = db.TransactionManager.StartOpenCloseTransaction())
                foreach (var id in clouds)
                {
                    var e = tr.GetObject(id, OpenMode.ForRead) as Entity;
                    if (e == null) continue;
                    var x = e.GeometricExtents;
                    mids.Add(new Point3d((x.MinPoint.X + x.MaxPoint.X) / 2, (x.MinPoint.Y + x.MaxPoint.Y) / 2, 0));
                }
            if (mids.Count == 0) return;

            string note = s.Note ?? "";
            Point3d pt;
            string content; double h;
            while (true)
            {
            if (s.ShowNote)
            {
                double th = s.TextH;
                string t = NoteDialog.Show(s, note, ref th);
                if (t == null) return;
                note = t.Trim();
                s.Note = note; s.TextH = th;
                if (note != "") { s.History.Remove(note); s.History.Insert(0, note); s.History = s.History.Take(30).ToList(); }
                s.Save();
            }

            var lines = new List<string>();
            if (s.ShowDate) lines.Add("时间：" + DateTime.Now.ToString("yyyy-MM-dd"));
            if (s.ShowAuthor) lines.Add("作者：" + (s.Author ?? ""));
            if (s.ShowNote) lines.Add("批注：" + note);
            content = string.Join("\\P", lines);
            h = s.TextH;

            // 实时预览选位置；右键/回车返回批注内容，Esc 取消
            ObjectId sid;
            using (doc.LockDocument())
            using (var tr = db.TransactionManager.StartTransaction()) { sid = ResolveStyle(tr, db, s.TextStyle); tr.Commit(); }
            var jig = new NoteJig(mids, content, h, sid, s.TextColor, s.LeaderColor, mids[mids.Count - 1]);
            ed.WriteMessage("\n"); var jr = ed.Drag(jig);
            if (jr.Status == PromptStatus.OK) { pt = jig.Pos; break; }
            if (jr.Status == PromptStatus.None && s.ShowNote) continue;
            return;
            }

            using (doc.LockDocument())
            {
                EnsureLayer(db, s);
                NoteReactor.EnsureRegApp(db);
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var btr = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                    var mt = new MText
                    {
                        Location = pt, Contents = content, TextHeight = h, Width = 0,
                        Attachment = AttachmentPoint.TopLeft, Layer = s.Layer, ColorIndex = s.TextColor,
                        LineSpacingStyle = LineSpacingStyle.Exactly, LineSpaceDistance = 1.5 * h,
                    };
                    mt.TextStyleId = ResolveStyle(tr, db, s.TextStyle);
                    btr.AppendEntity(mt); tr.AddNewlyCreatedDBObject(mt, true);

                    var frame = new Polyline { Layer = s.Layer, ColorIndex = s.TextColor, Closed = true, Elevation = pt.Z };
                    for (int i = 0; i < 4; i++) frame.AddVertexAt(i, new Point2d(pt.X, pt.Y), 0, 0, 0);
                    btr.AppendEntity(frame); tr.AddNewlyCreatedDBObject(frame, true);

                    var tags = new List<string> { "F:" + frame.Handle };
                    for (int i = 0; i < clouds.Count && i < mids.Count; i++)
                    {
                        var cloud = tr.GetObject(clouds[i], OpenMode.ForRead) as Entity;
                        var line = new Line(mids[i], pt) { Layer = s.Layer, ColorIndex = s.LeaderColor };
                        var pts = new Point3dCollection();
                        try { cloud?.IntersectWith(line, Intersect.OnBothOperands, pts, IntPtr.Zero, IntPtr.Zero); } catch { }
                        if (pts.Count > 0) line.StartPoint = pts.Cast<Point3d>().OrderBy(q => q.DistanceTo(pt)).First();
                        btr.AppendEntity(line); tr.AddNewlyCreatedDBObject(line, true);
                        tags.Add("L:" + line.Handle);
                    }
                    NoteReactor.WriteTags(mt, tags);
                    NoteReactor.Rebuild(tr, mt);
                    tr.Commit();
                }
            }
        }

        private static Curve BuildShape(Editor ed, int shape, Point3d p0)
        {
            var ucs = ed.CurrentUserCoordinateSystem;
            Point3d w0 = p0.TransformBy(ucs);
            switch (shape)
            {
                case 0:
                case 1:
                {
                    var r = ed.GetCorner(new PromptCornerOptions("\n指定另一个角点:", p0));
                    if (r.Status != PromptStatus.OK) return null;
                    var a = p0; var b = r.Value;
                    Point2d[] q = shape == 0
                        ? new[] { new Point2d(a.X, a.Y), new Point2d(b.X, a.Y), new Point2d(b.X, b.Y), new Point2d(a.X, b.Y) }
                        : new[] { new Point2d((a.X + b.X) / 2, a.Y), new Point2d(b.X, (a.Y + b.Y) / 2), new Point2d((a.X + b.X) / 2, b.Y), new Point2d(a.X, (a.Y + b.Y) / 2) };
                    var pl = new Polyline { Closed = true };
                    for (int i = 0; i < 4; i++) pl.AddVertexAt(i, q[i], 0, 0, 0);
                    pl.Elevation = a.Z;
                    pl.TransformBy(ucs);
                    return pl;
                }
                case 2:
                {
                    var r1 = ed.GetPoint(new PromptPointOptions("\n指定轴的另一个端点:") { UseBasePoint = true, BasePoint = p0 });
                    if (r1.Status != PromptStatus.OK) return null;
                    Point3d w1 = r1.Value.TransformBy(ucs);
                    var c = new Point3d((w0.X + w1.X) / 2, (w0.Y + w1.Y) / 2, (w0.Z + w1.Z) / 2);
                    var cU = c.TransformBy(ucs.Inverse());
                    var r2 = ed.GetDistance(new PromptDistanceOptions("\n指定另一条半轴长度:") { UseBasePoint = true, BasePoint = cU, AllowZero = false, AllowNegative = false });
                    if (r2.Status != PromptStatus.OK) return null;
                    Vector3d major = (w1 - w0) / 2;
                    double ml = major.Length, minor = r2.Value;
                    if (ml < 1e-9) return null;
                    Vector3d normal = ucs.CoordinateSystem3d.Zaxis;
                    if (minor > ml)
                    {
                        major = normal.CrossProduct(major).GetNormal() * minor;
                        return new Ellipse(c, normal, major, ml / minor, 0, Math.PI * 2);
                    }
                    return new Ellipse(c, normal, major, minor / ml, 0, Math.PI * 2);
                }
                case 3:
                {
                    var r = ed.GetDistance(new PromptDistanceOptions("\n指定圆的半径:") { UseBasePoint = true, BasePoint = p0, AllowZero = false, AllowNegative = false });
                    if (r.Status != PromptStatus.OK) return null;
                    return new Circle(w0, ucs.CoordinateSystem3d.Zaxis, r.Value);
                }
                default:
                {
                    var list = new List<Point3d> { p0 };
                    bool closed = false;
                    while (true)
                    {
                        var opt = new PromptPointOptions(list.Count >= 3 ? "\n指定下一个点或[闭合(C)]:" : "\n指定下一个点:")
                        { UseBasePoint = true, BasePoint = list[list.Count - 1], AllowNone = true };
                        if (list.Count >= 3) opt.Keywords.Add("C", "C", "闭合(C)");
                        var r = ed.GetPoint(opt);
                        if (r.Status == PromptStatus.Keyword) { closed = true; break; }
                        if (r.Status == PromptStatus.None) break;
                        if (r.Status != PromptStatus.OK) { ClearVectors(ed); return null; }
                        ed.DrawVector(list[list.Count - 1], r.Value, 1, false);
                        list.Add(r.Value);
                    }
                    ClearVectors(ed);
                    if (list.Count < 2) return null;
                    var pl = new Polyline { Closed = closed };
                    for (int i = 0; i < list.Count; i++) pl.AddVertexAt(i, new Point2d(list[i].X, list[i].Y), 0, 0, 0);
                    pl.Elevation = p0.Z;
                    pl.TransformBy(ucs);
                    return pl;
                }
            }
        }

        private static void ClearVectors(Editor ed) { try { ed.Regen(); } catch { } }

        private static double CurveLength(Database db, ObjectId id)
        {
            using (var tr = db.TransactionManager.StartOpenCloseTransaction())
            {
                var c = tr.GetObject(id, OpenMode.ForRead) as Curve;
                if (c == null) return 0;
                try { return c.GetDistanceAtParameter(c.EndParam); } catch { return 0; }
            }
        }

        internal const string DefaultStyle = "TSSD";

        private static void EnsureLayer(Database db, ExtensionSettings s)
        {
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                if (!lt.Has(s.Layer))
                {
                    lt.UpgradeOpen();
                    var rec = new LayerTableRecord { Name = s.Layer, Color = AcColor.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci, (short)s.CloudColor), IsPlottable = s.Plot };
                    lt.Add(rec); tr.AddNewlyCreatedDBObject(rec, true);
                }
                else
                {
                    var rec = (LayerTableRecord)tr.GetObject(lt[s.Layer], OpenMode.ForRead);
                    if (rec.IsPlottable != s.Plot) { rec.UpgradeOpen(); rec.IsPlottable = s.Plot; }
                }
                tr.Commit();
            }
        }

        private static ObjectId ResolveStyle(Transaction tr, Database db, string name)
        {
            var st = (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForRead);
            if (!string.IsNullOrWhiteSpace(name) && st.Has(name)) return st[name];
            if (st.Has(DefaultStyle)) return st[DefaultStyle];
            st.UpgradeOpen();
            var rec = new TextStyleTableRecord { Name = DefaultStyle, FileName = "tssdeng.shx", BigFontFileName = "hztxt.shx", TextSize = 0, XScale = 1 };
            var id = st.Add(rec); tr.AddNewlyCreatedDBObject(rec, true);
            return id;
        }
    }

    // ======================= 批注联动：编辑/移动文字后，外框和引线跟随 =======================
    internal static class NoteReactor
    {
        public const string App = "YUNXIAN_NOTE";
        private static readonly HashSet<ObjectId> _pending = new HashSet<ObjectId>();
        private static bool _idleHooked, _busy, _started;

        public static void Start()
        {
            if (_started) return;
            _started = true;
            try
            {
                foreach (Document d in Application.DocumentManager) Hook(d);
                Application.DocumentManager.DocumentCreated += OnDocCreated;
            }
            catch (Exception ex) { Trace.Log("NoteReactor.Start", ex); }
        }

        public static void Stop()
        {
            if (!_started) return;
            _started = false;
            try
            {
                Application.DocumentManager.DocumentCreated -= OnDocCreated;
                foreach (Document d in Application.DocumentManager) { try { d.Database.ObjectModified -= OnModified; } catch { } }
                if (_idleHooked) { Application.Idle -= OnIdle; _idleHooked = false; }
            }
            catch (Exception ex) { Trace.Log("NoteReactor.Stop", ex); }
        }

        private static void OnDocCreated(object s, DocumentCollectionEventArgs e) { if (e.Document != null) Hook(e.Document); }
        private static void Hook(Document d) { try { d.Database.ObjectModified -= OnModified; d.Database.ObjectModified += OnModified; } catch { } }

        private static void OnModified(object sender, ObjectEventArgs e)
        {
            try
            {
                if (_busy) return;
                if (!(e.DBObject is MText mt) || mt.IsErased) return;
                if (mt.GetXDataForApplication(App) == null) return;
                _pending.Add(mt.ObjectId);
                if (!_idleHooked) { Application.Idle += OnIdle; _idleHooked = true; }
            }
            catch { }
        }

        private static void OnIdle(object sender, EventArgs e)
        {
            if (_pending.Count == 0) { Application.Idle -= OnIdle; _idleHooked = false; return; }
            // 文字编辑器（MTEDIT/在位编辑）还开着时不能动它，等命令结束再重算
            try
            {
                var ad = Application.DocumentManager.MdiActiveDocument;
                if (ad != null && !string.IsNullOrEmpty(ad.CommandInProgress)) return;
            }
            catch { }
            Application.Idle -= OnIdle; _idleHooked = false;
            var ids = _pending.ToList(); _pending.Clear();
            _busy = true;
            try
            {
                foreach (var g in ids.Where(i => i.IsValid && !i.IsErased).GroupBy(i => i.Database))
                {
                    var doc = Application.DocumentManager.GetDocument(g.Key);
                    if (doc == null) continue;
                    using (doc.LockDocument())
                    using (var tr = g.Key.TransactionManager.StartTransaction())
                    {
                        foreach (var id in g)
                            if (tr.GetObject(id, OpenMode.ForRead) is MText mt) Rebuild(tr, mt);
                        tr.Commit();
                    }
                }
            }
            catch (Exception ex) { Trace.Log("NoteReactor.Idle", ex); }
            finally { _busy = false; }
        }

        public static void EnsureRegApp(Database db)
        {
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var rat = (RegAppTable)tr.GetObject(db.RegAppTableId, OpenMode.ForRead);
                if (!rat.Has(App))
                {
                    rat.UpgradeOpen();
                    var r = new RegAppTableRecord { Name = App };
                    rat.Add(r); tr.AddNewlyCreatedDBObject(r, true);
                }
                tr.Commit();
            }
        }

        public static void WriteTags(MText mt, List<string> tags)
        {
            var rb = new ResultBuffer(new TypedValue((int)DxfCode.ExtendedDataRegAppName, App));
            foreach (var t in tags) rb.Add(new TypedValue((int)DxfCode.ExtendedDataAsciiString, t));
            mt.XData = rb;
        }

        private static ObjectId FromHandle(Database db, string h)
        {
            try { return db.GetObjectId(false, new Handle(Convert.ToInt64(h, 16)), 0); } catch { return ObjectId.Null; }
        }

        /// <summary>按 MText 当前范围重算外框四角，每根引线终点接最近的框角。</summary>
        public static void Rebuild(Transaction tr, MText mt)
        {
            var rb = mt.GetXDataForApplication(App);
            if (rb == null) return;
            var db = mt.Database;
            double minX, minY, maxX, maxY;
            try { var e = mt.GeometricExtents; minX = e.MinPoint.X; minY = e.MinPoint.Y; maxX = e.MaxPoint.X; maxY = e.MaxPoint.Y; }
            catch { minX = mt.Location.X; maxY = mt.Location.Y; maxX = minX + mt.ActualWidth; minY = maxY - mt.ActualHeight; }
            double o = 0.2 * mt.TextHeight;
            var corners = new[]
            {
                new Point2d(minX - o, minY - o), new Point2d(maxX + o, minY - o),
                new Point2d(maxX + o, maxY + o), new Point2d(minX - o, maxY + o),
            };
            foreach (var tv in rb.AsArray())
            {
                if (tv.TypeCode != (int)DxfCode.ExtendedDataAsciiString) continue;
                string v = tv.Value as string;
                if (v == null || v.Length < 3) continue;
                var id = FromHandle(db, v.Substring(2));
                if (id.IsNull || id.IsErased) continue;
                var obj = tr.GetObject(id, OpenMode.ForRead);
                if (v.StartsWith("F:") && obj is Polyline pl && pl.NumberOfVertices == 4)
                {
                    pl.UpgradeOpen();
                    pl.Elevation = mt.Location.Z;
                    for (int i = 0; i < 4; i++) pl.SetPointAt(i, corners[i]);
                }
                else if (v.StartsWith("L:") && obj is Line ln)
                {
                    var sp = new Point2d(ln.StartPoint.X, ln.StartPoint.Y);
                    var near = corners.OrderBy(c => c.GetDistanceTo(sp)).First();
                    ln.UpgradeOpen();
                    ln.EndPoint = new Point3d(near.X, near.Y, mt.Location.Z);
                }
            }
        }
    }

    // ======================= 设置 =======================
    [DataContract]
    public class ExtensionSettings
    {
        public const string DefaultAlias = "YX";
        [DataMember] public string CommandAlias { get; set; }
        [DataMember] public int Shape { get; set; }          // 0 矩形 1 菱形 2 椭圆 3 圆形 4 任意
        [DataMember] public int CloudColor { get; set; }
        [DataMember] public int LeaderColor { get; set; }
        [DataMember] public int TextColor { get; set; }
        [DataMember] public double Scale { get; set; }       // 绘图比例
        [DataMember] public double Arc { get; set; }         // 云线弧长（×比例）
        [DataMember] public double Jitter { get; set; }      // 抖动 %：最大弧长 = 弧长×(1+抖动%)
        [DataMember] public double LineWidth { get; set; }   // 线宽（×比例）
        [DataMember] public double TextH { get; set; }       // 字高（图纸单位）
        [DataMember] public string TextStyle { get; set; }
        [DataMember] public string Author { get; set; }
        [DataMember] public string Layer { get; set; }
        [DataMember] public bool Plot { get; set; }
        [DataMember] public bool ShowDate { get; set; }
        [DataMember] public bool ShowAuthor { get; set; }
        [DataMember] public bool ShowNote { get; set; }
        [DataMember] public string Note { get; set; }
        [DataMember] public List<string> Words { get; set; }
        [DataMember] public List<string> History { get; set; }

        public ExtensionSettings() { Defaults(); }
        [OnDeserializing] private void OnDes(StreamingContext c) { Defaults(); }

        private void Defaults()
        {
            CommandAlias = DefaultAlias; Shape = 0;
            CloudColor = 6; LeaderColor = 6; TextColor = 6;
            Scale = 100; Arc = 6; Jitter = 0; LineWidth = 0; TextH = 300;
            TextStyle = YunXianClass.DefaultStyle; Author = Environment.UserName;
            Layer = "审图云线"; Plot = false;
            ShowDate = true; ShowAuthor = false; ShowNote = true;
            Note = ""; History = new List<string>(); Words = new List<string> { "尺寸标注有误", "缺少标注", "图层错误", "与说明不符", "请核对" };
        }

        public static string DefaultPath
        {
            get
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "YunXianExt");
                try { Directory.CreateDirectory(dir); } catch { }
                return Path.Combine(dir, "settings.json");
            }
        }

        public static string NormalizeAlias(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return DefaultAlias;
            s = s.Trim();
            if (s.StartsWith("C:", StringComparison.OrdinalIgnoreCase)) s = s.Substring(2);
            s = new string(s.Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray());
            return string.IsNullOrEmpty(s) ? DefaultAlias : s.ToUpperInvariant();
        }

        public void Save()
        {
            try
            {
                using (var ms = new MemoryStream())
                {
                    new DataContractJsonSerializer(typeof(ExtensionSettings)).WriteObject(ms, this);
                    File.WriteAllText(DefaultPath, Encoding.UTF8.GetString(ms.ToArray()));
                }
            }
            catch (Exception ex) { Trace.Log("Save 异常", ex); }
        }

        public static ExtensionSettings Load()
        {
            ExtensionSettings s = null;
            try
            {
                string p = DefaultPath;
                if (File.Exists(p))
                    using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(File.ReadAllText(p))))
                        s = (ExtensionSettings)new DataContractJsonSerializer(typeof(ExtensionSettings)).ReadObject(ms);
            }
            catch (Exception ex) { Trace.Log("Load 异常", ex); s = null; }
            if (s == null) s = new ExtensionSettings();
            s.CommandAlias = NormalizeAlias(s.CommandAlias);
            if (s.Words == null) s.Words = new List<string>();
            if (s.History == null) s.History = new List<string>();
            if (string.IsNullOrWhiteSpace(s.Layer)) s.Layer = "审图云线";
            if (string.IsNullOrWhiteSpace(s.TextStyle)) s.TextStyle = YunXianClass.DefaultStyle;
            if (s.Author == null) s.Author = Environment.UserName;
            if (s.Note == null) s.Note = "";
            s.CloudColor = Fix(s.CloudColor); s.LeaderColor = Fix(s.LeaderColor); s.TextColor = Fix(s.TextColor);
            if (s.Shape < 0 || s.Shape > 4) s.Shape = 0;
            if (s.Scale <= 0) s.Scale = 100;
            if (s.Arc <= 0) s.Arc = 6;
            if (s.Jitter < 0) s.Jitter = 0;
            if (s.LineWidth < 0) s.LineWidth = 0;
            if (s.TextH <= 0) s.TextH = 300;
            return s;
        }
        private static int Fix(int c) => c < 1 || c > 255 ? 6 : c;
    }

    public static class QuickCommand
    {
        private static string _currentAlias;
        private static Action _onInvoke;

        public static void Register(string alias, Action onInvoke, bool force = false)
        {
            _onInvoke = onInvoke;
            alias = ExtensionSettings.NormalizeAlias(alias);
            if (!force && alias == _currentAlias) return;
            if (_currentAlias != null) { try { Utils.RemoveCommand("Duotab", _currentAlias); } catch { } }
            _currentAlias = null;
            if (alias == YunXianClass.MainCommand) return;
            try { Utils.RemoveCommand("Duotab", alias); } catch { }
            try
            {
                Utils.AddCommand("Duotab", alias, alias, (CommandFlags)0, new CommandCallback(() => _onInvoke?.Invoke()));
                _currentAlias = alias;
                Trace.Log("别名注册 " + alias);
            }
            catch (Exception ex) { Trace.Log("别名注册失败 " + alias, ex); }
        }

        public static void Unregister()
        {
            if (_currentAlias == null) return;
            try { Utils.RemoveCommand("Duotab", _currentAlias); } catch { }
            _currentAlias = null;
        }
    }

    // ======================= 宿主主题 =======================
    internal static class DuotabTheme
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

        public static void ApplyStyle(FrameworkElement host, FrameworkElement c, string key)
        {
            try { if (host.TryFindResource(key) is Style s && s.TargetType.IsInstanceOfType(c)) c.Style = s; } catch { }
        }

        public static readonly SolidColorBrush Blue = Fz(0x00, 0x63, 0xB1);
        public static readonly SolidColorBrush Sub = Fz(0x60, 0x60, 0x60);
        public static readonly SolidColorBrush Red = Fz(0xD1, 0x34, 0x38);
        public static readonly SolidColorBrush Bg = Fz(0xFB, 0xFB, 0xFB);
        public static readonly SolidColorBrush Border = Fz(0xD5, 0xD5, 0xD5);
        private static SolidColorBrush Fz(byte r, byte g, byte b) { var x = new SolidColorBrush(WinColor.FromRgb(r, g, b)); x.Freeze(); return x; }

        public static TextBlock Label(string t, double w = double.NaN)
        {
            var tb = new TextBlock { Text = t, Foreground = Sub, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            if (!double.IsNaN(w)) tb.Width = w;
            return tb;
        }

        public static Button MakeButton(FrameworkElement host, string text, double width)
        {
            var b = new Button { Content = text, Width = width, Height = 28, FocusVisualStyle = null, Margin = new Thickness(6, 0, 0, 0) };
            ApplyStyle(host, b, "NormalButtonStyle");
            if (b.Style == null) { b.Background = Bg; b.Foreground = Brushes.Black; b.BorderBrush = Border; }
            return b;
        }

        public static TextBox MakeBox(FrameworkElement host, string text, double width)
        {
            var t = new TextBox { Width = width, Height = 28, Text = text, VerticalContentAlignment = VerticalAlignment.Center };
            ApplyStyle(host, t, "NormalTextBox");
            return t;
        }

        public static ComboBox MakeCombo(FrameworkElement host, IEnumerable<string> items, string text, double width)
        {
            var c = new ComboBox { IsEditable = true, Width = width, Height = 28, VerticalContentAlignment = VerticalAlignment.Center };
            ApplyStyle(host, c, "NormalComboBox");
            foreach (var i in items) c.Items.Add(i);
            c.Text = text ?? "";
            return c;
        }

        /// <summary>带标题的分组框。</summary>
        public static StackPanel Group(Panel parent, string title)
        {
            var inner = new StackPanel { Margin = new Thickness(8, 4, 8, 2) };
            var gb = new GroupBox { Header = title, Content = inner, Margin = new Thickness(0, 0, 8, 8), BorderBrush = Border, Padding = new Thickness(2) };
            parent.Children.Add(gb);
            return inner;
        }
    }

    /// <summary>ACI 颜色槽：色块 + 色号，点击弹 AutoCAD 选色框。</summary>
    internal class ColorSlot
    {
        public int Value;
        private readonly Border _sw = new Border { Width = 40, Height = 18, CornerRadius = new CornerRadius(2), BorderBrush = DuotabTheme.Border, BorderThickness = new Thickness(1), Cursor = System.Windows.Input.Cursors.Hand, ToolTip = "点击选择颜色" };
        private readonly TextBlock _no = new TextBlock { Margin = new Thickness(6, 0, 0, 0), Width = 26, VerticalAlignment = VerticalAlignment.Center };
        public ColorSlot(Panel row, int v)
        {
            Value = v;
            row.Children.Add(_sw); row.Children.Add(_no);
            _sw.MouseLeftButtonUp += (o, e) => Pick();
            Update();
        }
        private void Update()
        {
            try
            {
                var c = AcColor.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci, (short)Value).ColorValue;
                _sw.Background = new SolidColorBrush(WinColor.FromRgb(c.R, c.G, c.B));
            }
            catch { _sw.Background = Brushes.Magenta; }
            _no.Text = Value.ToString();
        }
        private void Pick()
        {
            try
            {
                var dlg = new Autodesk.AutoCAD.Windows.ColorDialog { Color = AcColor.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci, (short)Value), IncludeByBlockByLayer = false };
                dlg.SetDialogTabs(Autodesk.AutoCAD.Windows.ColorDialog.ColorTabs.ACITab);
                if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK && dlg.Color.IsByAci)
                {
                    int ci = dlg.Color.ColorIndex;
                    if (ci >= 1 && ci <= 255) { Value = ci; Update(); }
                }
            }
            catch (Exception ex) { Trace.Log("PickColor 异常", ex); }
        }
    }

    // ======================= 设置表单（设置页与命令行 S 共用） =======================
    public class SettingsView : UserControl
    {
        private readonly YunXianClass _ext;
        private readonly RadioButton[] _shapes = new RadioButton[5];
        private TextBox _scale, _arc, _jit, _lw, _txth, _author, _alias, _note, _wordBox;
        private ComboBox _style, _layer;
        private RadioButton _plotYes, _plotNo;
        private CheckBox _date, _showAuthor, _showNote;
        private ColorSlot _cCloud, _cLeader, _cText;
        private ListBox _words;
        private readonly TextBlock _fb = new TextBlock { Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
        internal Action<bool> Closed;

        public SettingsView(YunXianClass ext, bool pageMode)
        {
            // 统一主题：自包含主题包（B 打底）+ 宿主字典（A 增强）
            global::DuotabUi.UiKit.MergeTheme(this);
            _ext = ext;
            try
            {
                DuotabTheme.Merge(this);
                var s = ExtensionSettings.Load();
                ReadDocTables(out var layers, out var styles);
                var root = new StackPanel { Margin = new Thickness(6) };

                var top = new WrapPanel { Orientation = Orientation.Horizontal };
                root.Children.Add(top);

                // 批注外形
                var gShape = DuotabTheme.Group(top, "批注外形");
                string[] names = { "矩形", "菱形", "椭圆", "圆形", "任意" };
                for (int i = 0; i < 5; i++)
                {
                    _shapes[i] = new RadioButton { Content = names[i], GroupName = "YXShape" + GetHashCode(), Margin = new Thickness(0, 2, 0, 4), FocusVisualStyle = null, IsChecked = s.Shape == i };
                    gShape.Children.Add(_shapes[i]);
                }

                // 云线尺寸
                var gCloud = DuotabTheme.Group(top, "云线尺寸");
                _arc = Field(gCloud, "弧长", NumStr(s.Arc), "×比例；修订云线最小弧长");
                _jit = Field(gCloud, "抖动%", NumStr(s.Jitter), "最大弧长 = 弧长×(1+抖动%)，0 为等弧");
                _lw = Field(gCloud, "线宽", NumStr(s.LineWidth), "×比例；0 为细线");
                _scale = Field(gCloud, "比例", NumStr(s.Scale), "绘图比例");

                // 批注文字
                var gText = DuotabTheme.Group(top, "批注文字");
                var rs = Row(gText); rs.Children.Add(DuotabTheme.Label("样式", 44));
                rs.Children.Add(_style = DuotabTheme.MakeCombo(this, styles, s.TextStyle, 110));
                _txth = Field(gText, "字高", NumStr(s.TextH), "图纸单位（实际字高）");
                var ra = Row(gText); ra.Children.Add(DuotabTheme.Label("作者", 44));
                ra.Children.Add(_author = DuotabTheme.MakeBox(this, s.Author, 110));

                // 批注图层
                var gLayer = DuotabTheme.Group(top, "批注图层");
                var rl = Row(gLayer); rl.Children.Add(DuotabTheme.Label("图层名", 44));
                rl.Children.Add(_layer = DuotabTheme.MakeCombo(this, layers, s.Layer, 140));
                var c1 = Row(gLayer); c1.Children.Add(DuotabTheme.Label("云线", 44)); _cCloud = new ColorSlot(c1, s.CloudColor);
                var c2 = Row(gLayer); c2.Children.Add(DuotabTheme.Label("引线", 44)); _cLeader = new ColorSlot(c2, s.LeaderColor);
                var c3 = Row(gLayer); c3.Children.Add(DuotabTheme.Label("文字", 44)); _cText = new ColorSlot(c3, s.TextColor);

                // 选项行
                var opt = Row(root);
                opt.Children.Add(DuotabTheme.Label("打印 ", double.NaN));
                string grp = "YXPlot" + GetHashCode();
                _plotYes = new RadioButton { Content = "是", GroupName = grp, IsChecked = s.Plot, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, FocusVisualStyle = null };
                _plotNo = new RadioButton { Content = "否", GroupName = grp, IsChecked = !s.Plot, Margin = new Thickness(0, 0, 24, 0), VerticalAlignment = VerticalAlignment.Center, FocusVisualStyle = null };
                _showNote = Chk("批注文字", s.ShowNote); _date = Chk("时间", s.ShowDate); _showAuthor = Chk("作者", s.ShowAuthor);
                foreach (UIElement e in new UIElement[] { _plotYes, _plotNo, _showNote, _date, _showAuthor }) opt.Children.Add(e);

                // 批注词库
                var gWord = DuotabTheme.Group(root, "批注词库（命令中输入 W 可从词库选取；新输入的内容自动记入）");
                var rn = Row(gWord); rn.Children.Add(DuotabTheme.Label("默认批注", 60));
                rn.Children.Add(_note = DuotabTheme.MakeBox(this, s.Note, 320));
                var wl = new StackPanel { Orientation = Orientation.Horizontal };
                gWord.Children.Add(wl);
                _words = new ListBox { Width = 260, Height = 130, BorderBrush = DuotabTheme.Border };
                foreach (var w in s.Words) _words.Items.Add(w);
                _words.SelectionChanged += (o, e) => { if (_words.SelectedItem != null) _wordBox.Text = _words.SelectedItem.ToString(); };
                _words.MouseDoubleClick += (o, e) => { if (_words.SelectedItem != null) _note.Text = _words.SelectedItem.ToString(); };
                wl.Children.Add(_words);
                var wb = new StackPanel { Margin = new Thickness(4, 0, 0, 0) };
                wl.Children.Add(wb);
                _wordBox = DuotabTheme.MakeBox(this, "", 200); _wordBox.Margin = new Thickness(6, 0, 0, 6);
                wb.Children.Add(_wordBox);
                var b1 = new WrapPanel { Width = 220 };
                wb.Children.Add(b1);
                AddBtn(b1, "添加", () => { var t = _wordBox.Text.Trim(); if (t != "" && !_words.Items.Contains(t)) _words.Items.Add(t); });
                AddBtn(b1, "修改", () => { var t = _wordBox.Text.Trim(); int i = _words.SelectedIndex; if (i >= 0 && t != "") { _words.Items[i] = t; _words.SelectedIndex = i; } });
                AddBtn(b1, "删除", () => { int i = _words.SelectedIndex; if (i >= 0) _words.Items.RemoveAt(i); });
                AddBtn(b1, "上移", () => Move(-1));
                AddBtn(b1, "下移", () => Move(1));
                AddBtn(b1, "设为默认", () => { if (_words.SelectedItem != null) _note.Text = _words.SelectedItem.ToString(); });
                AddBtn(b1, "导入", Import);
                AddBtn(b1, "导出", Export);

                if (pageMode)
                {
                    var r6 = Row(root);
                    r6.Margin = new Thickness(0, 10, 0, 6);
                    r6.Children.Add(DuotabTheme.Label("快捷命令：", 72));
                    r6.Children.Add(_alias = DuotabTheme.MakeBox(this, s.CommandAlias, 120));
                    var apply = DuotabTheme.MakeButton(this, "应用", 64);
                    apply.Click += (o, e) => Apply();
                    r6.Children.Add(apply);
                    root.Children.Add(new TextBlock { Text = "主命令 " + YunXianClass.MainCommand + " 始终可用；别名默认 YX。命令行输入 S 也可打开本设置。", Foreground = DuotabTheme.Sub, FontSize = 11, TextWrapping = TextWrapping.Wrap });
                }
                else
                {
                    var r6 = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
                    var ok = DuotabTheme.MakeButton(this, "确定", 80);
                    ok.Click += (o, e) => { if (SaveForm()) Closed?.Invoke(true); };
                    var cancel = DuotabTheme.MakeButton(this, "取消", 80);
                    cancel.IsCancel = true;
                    cancel.Click += (o, e) => Closed?.Invoke(false);
                    r6.Children.Add(ok); r6.Children.Add(cancel);
                    root.Children.Add(r6);
                }
                root.Children.Add(_fb);
                Content = root;
            }
            catch (Exception ex) { Trace.Log("SettingsView 异常", ex); }
        }

        private static void ReadDocTables(out List<string> layers, out List<string> styles)
        {
            layers = new List<string>(); styles = new List<string>();
            try
            {
                var db = Application.DocumentManager.MdiActiveDocument?.Database;
                if (db == null) return;
                using (var tr = db.TransactionManager.StartOpenCloseTransaction())
                {
                    foreach (ObjectId id in (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead))
                        layers.Add(((LayerTableRecord)tr.GetObject(id, OpenMode.ForRead)).Name);
                    foreach (ObjectId id in (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForRead))
                    {
                        var r = (TextStyleTableRecord)tr.GetObject(id, OpenMode.ForRead);
                        if (!r.IsShapeFile && r.Name != "") styles.Add(r.Name);
                    }
                }
            }
            catch (Exception ex) { Trace.Log("ReadDocTables", ex); }
            if (!styles.Contains(YunXianClass.DefaultStyle)) styles.Insert(0, YunXianClass.DefaultStyle);
            layers.Sort(StringComparer.CurrentCulture);
        }

        private TextBox Field(Panel g, string label, string val, string tip)
        {
            var r = Row(g);
            r.Children.Add(DuotabTheme.Label(label, 44));
            var t = DuotabTheme.MakeBox(this, val, 70); t.ToolTip = tip;
            r.Children.Add(t);
            return t;
        }

        private static CheckBox Chk(string t, bool v) =>
            new CheckBox { Content = t, IsChecked = v, Margin = new Thickness(0, 0, 18, 0), VerticalAlignment = VerticalAlignment.Center, FocusVisualStyle = null };

        private void AddBtn(Panel p, string t, Action a)
        {
            var b = DuotabTheme.MakeButton(this, t, 66); b.Margin = new Thickness(6, 0, 0, 6);
            b.Click += (o, e) => { try { a(); } catch (Exception ex) { Trace.Log("词库 " + t, ex); } };
            p.Children.Add(b);
        }

        private void Move(int d)
        {
            int i = _words.SelectedIndex, j = i + d;
            if (i < 0 || j < 0 || j >= _words.Items.Count) return;
            var x = _words.Items[i]; _words.Items.RemoveAt(i); _words.Items.Insert(j, x); _words.SelectedIndex = j;
        }

        private void Import()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "文本文件 (*.txt)|*.txt|所有文件|*.*" };
            if (dlg.ShowDialog() != true) return;
            int n = 0;
            foreach (var l in File.ReadAllLines(dlg.FileName, Encoding.UTF8).Select(x => x.Trim()))
                if (l != "" && !_words.Items.Contains(l)) { _words.Items.Add(l); n++; }
            _fb.Foreground = DuotabTheme.Blue; _fb.Text = $"导入 {n} 条（点确定/应用后保存）。";
        }

        private void Export()
        {
            var dlg = new Microsoft.Win32.SaveFileDialog { Filter = "文本文件 (*.txt)|*.txt", FileName = "批注词库.txt" };
            if (dlg.ShowDialog() != true) return;
            File.WriteAllLines(dlg.FileName, _words.Items.Cast<object>().Select(x => x.ToString()), Encoding.UTF8);
            _fb.Foreground = DuotabTheme.Blue; _fb.Text = "已导出：" + dlg.FileName;
        }

        private static StackPanel Row(Panel root)
        {
            var r = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            root.Children.Add(r);
            return r;
        }

        private static string NumStr(double v) =>
            Math.Abs(v - Math.Round(v)) < 1e-12 ? ((long)Math.Round(v)).ToString() : v.ToString("G12");

        private bool TryNum(TextBox t, string label, bool allowZero, out double v)
        {
            if (double.TryParse(t.Text.Trim(), out v) && (v > 0 || (allowZero && v == 0))) return true;
            _fb.Foreground = DuotabTheme.Red; _fb.Text = label + (allowZero ? "须为非负数。" : "须为正数。");
            return false;
        }

        internal bool SaveForm()
        {
            try
            {
                if (!TryNum(_scale, "比例", false, out var sc) || !TryNum(_arc, "弧长", false, out var arc) ||
                    !TryNum(_jit, "抖动", true, out var jit) || !TryNum(_lw, "线宽", true, out var lw) ||
                    !TryNum(_txth, "字高", false, out var th)) return false;
                string layer = (_layer.Text ?? "").Trim();
                if (layer == "" || layer.IndexOfAny("<>/\\\":;?*|,=`".ToCharArray()) >= 0)
                { _fb.Foreground = DuotabTheme.Red; _fb.Text = "图层名无效。"; return false; }

                var s = ExtensionSettings.Load();
                for (int i = 0; i < 5; i++) if (_shapes[i].IsChecked == true) s.Shape = i;
                s.Scale = sc; s.Arc = arc; s.Jitter = jit; s.LineWidth = lw; s.TextH = th;
                s.TextStyle = (_style.Text ?? "").Trim(); s.Author = _author.Text ?? "";
                s.Layer = layer; s.CloudColor = _cCloud.Value; s.LeaderColor = _cLeader.Value; s.TextColor = _cText.Value;
                s.Plot = _plotYes.IsChecked == true;
                s.ShowNote = _showNote.IsChecked == true; s.ShowDate = _date.IsChecked == true; s.ShowAuthor = _showAuthor.IsChecked == true;
                s.Note = (_note.Text ?? "").Trim();
                s.Words = _words.Items.Cast<object>().Select(x => x.ToString()).Where(w => !string.IsNullOrWhiteSpace(w)).Distinct().Take(200).ToList();
                s.Save();
                _fb.Foreground = DuotabTheme.Blue; _fb.Text = "已保存。";
                return true;
            }
            catch (Exception ex) { Trace.Log("SaveForm 异常", ex); _fb.Foreground = DuotabTheme.Red; _fb.Text = "保存失败：" + ex.Message; return false; }
        }

        private void Apply()
        {
            try
            {
                if (!SaveForm()) return;
                string a = _ext.ApplyAlias(_alias.Text);
                _alias.Text = a;
                _fb.Foreground = DuotabTheme.Blue;
                _fb.Text = $"已保存并生效：命令 {YunXianClass.MainCommand}" + (a != YunXianClass.MainCommand ? $" / {a}" : "") + "。";
            }
            catch (Exception ex) { Trace.Log("Apply 异常", ex); _fb.Foreground = DuotabTheme.Red; _fb.Text = "应用失败：" + ex.Message; }
        }
    }

    internal static class SettingsWindow
    {
        public static bool ShowModal()
        {
            bool ok = false;
            try
            {
                var w = new Window
                {
                    Title = "批注设置",
                    SizeToContent = SizeToContent.WidthAndHeight,
                    ResizeMode = ResizeMode.NoResize,
                    WindowStartupLocation = WindowStartupLocation.CenterScreen,
                    ShowInTaskbar = false,
                    Background = Brushes.White,
                };
                var view = new SettingsView(null, false) { Margin = new Thickness(8) };
                view.Closed = r => { ok = r; try { w.Close(); } catch { } };
                w.Content = view;
                w.Dispatcher.UnhandledException += (o, e) => { Trace.Log("面板异常", e.Exception); e.Handled = true; };
                Application.ShowModalWindow(w);
            }
            catch (Exception ex) { Trace.Log("SettingsWindow 异常", ex); }
            return ok;
        }
    }

    /// <summary>选批注位置时实时预览文字、外框和引线。</summary>
    internal class NoteJig : DrawJig
    {
        private readonly List<Point3d> _mids; private readonly MText _mt; private readonly double _h; private readonly int _lc;
        public Point3d Pos;
        public NoteJig(List<Point3d> mids, string content, double h, ObjectId style, int textColor, int leaderColor, Point3d start)
        {
            _mids = mids; _h = h; _lc = leaderColor; Pos = start;
            _mt = new MText { Contents = content, TextHeight = h, Width = 0, Attachment = AttachmentPoint.TopLeft, ColorIndex = textColor, LineSpacingStyle = LineSpacingStyle.Exactly, LineSpaceDistance = 1.5 * h };
            if (!style.IsNull) _mt.TextStyleId = style;
            _mt.Location = start;
        }
        protected override SamplerStatus Sampler(JigPrompts prompts)
        {
            var o = new JigPromptPointOptions("指定批注位置 <空格返回批注内容>:")
            { UserInputControls = UserInputControls.Accept3dCoordinates | UserInputControls.NullResponseAccepted };
            var r = prompts.AcquirePoint(o);
            if (r.Status != PromptStatus.OK) return SamplerStatus.Cancel;
            if (r.Value.DistanceTo(Pos) < 1e-9) return SamplerStatus.NoChange;
            Pos = r.Value; _mt.Location = Pos;
            return SamplerStatus.OK;
        }
        protected override bool WorldDraw(Autodesk.AutoCAD.GraphicsInterface.WorldDraw draw)
        {
            draw.Geometry.Draw(_mt);
            double minX, minY, maxX, maxY;
            try { var e = _mt.GeometricExtents; minX = e.MinPoint.X; minY = e.MinPoint.Y; maxX = e.MaxPoint.X; maxY = e.MaxPoint.Y; }
            catch { minX = Pos.X; maxY = Pos.Y; maxX = minX + _mt.ActualWidth; minY = maxY - _mt.ActualHeight; }
            double o = 0.2 * _h; double z = Pos.Z;
            var c = new[] { new Point3d(minX - o, minY - o, z), new Point3d(maxX + o, minY - o, z), new Point3d(maxX + o, maxY + o, z), new Point3d(minX - o, maxY + o, z) };
            draw.SubEntityTraits.Color = (short)_mt.ColorIndex;
            for (int i = 0; i < 4; i++) draw.Geometry.WorldLine(c[i], c[(i + 1) % 4]);
            draw.SubEntityTraits.Color = (short)_lc;
            foreach (var m in _mids) draw.Geometry.WorldLine(m, c.OrderBy(q => q.DistanceTo(m)).First());
            return true;
        }
    }

    /// <summary>输入批注：内容 + 历史记录 + 词库（增删改）+ 字高。</summary>
    internal static class NoteDialog
    {
        public static string Show(ExtensionSettings s, string initial, ref double textH)
        {
            string result = null; double th = textH;
            try
            {
                var w = new Window { Title = "输入批注", Width = 460, SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterScreen, ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize, Background = Brushes.White };
                DuotabTheme.Merge(w);
                var root = new StackPanel { Margin = new Thickness(10) };
                var box = new TextBox { Text = initial ?? "", Height = 90, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, BorderBrush = DuotabTheme.Border };
                root.Children.Add(box);

                var rh = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
                rh.Children.Add(DuotabTheme.Label("历史记录：", 70));
                var hist = new ComboBox { Width = 360, Height = 28, IsEditable = false };
                DuotabTheme.ApplyStyle(w, hist, "NormalComboBox");
                foreach (var x in s.History) hist.Items.Add(x);
                hist.SelectionChanged += (o, e) => { if (hist.SelectedItem != null) box.Text = hist.SelectedItem.ToString(); };
                rh.Children.Add(hist); root.Children.Add(rh);

                var rw = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
                var words = new ListBox { Width = 300, Height = 140, BorderBrush = DuotabTheme.Border };
                foreach (var x in s.Words) words.Items.Add(x);
                words.SelectionChanged += (o, e) => { if (words.SelectedItem != null) box.Text = words.SelectedItem.ToString(); };
                rw.Children.Add(words);
                var bp = new StackPanel { Margin = new Thickness(4, 0, 0, 0) };
                Action<string, Action> btn = (t, a) => { var b = DuotabTheme.MakeButton(w, t, 80); b.Margin = new Thickness(6, 0, 0, 6); b.Click += (o, e) => { try { a(); } catch { } }; bp.Children.Add(b); };
                btn("加入词库", () => { var t = box.Text.Trim(); if (t != "" && !words.Items.Contains(t)) words.Items.Add(t); });
                btn("修改", () => { var t = box.Text.Trim(); int i = words.SelectedIndex; if (i >= 0 && t != "") { words.Items[i] = t; words.SelectedIndex = i; } });
                btn("删除", () => { int i = words.SelectedIndex; if (i >= 0) words.Items.RemoveAt(i); });
                btn("上移", () => { int i = words.SelectedIndex; if (i > 0) { var v = words.Items[i]; words.Items.RemoveAt(i); words.Items.Insert(i - 1, v); words.SelectedIndex = i - 1; } });
                btn("下移", () => { int i = words.SelectedIndex; if (i >= 0 && i < words.Items.Count - 1) { var v = words.Items[i]; words.Items.RemoveAt(i); words.Items.Insert(i + 1, v); words.SelectedIndex = i + 1; } });
                rw.Children.Add(bp); root.Children.Add(rw);

                var bar = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
                var left = new StackPanel { Orientation = Orientation.Horizontal };
                left.Children.Add(DuotabTheme.Label("字高：", 44));
                var hbox = DuotabTheme.MakeBox(w, th.ToString("0.###"), 80);
                left.Children.Add(hbox); bar.Children.Add(left);
                var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
                var ok = DuotabTheme.MakeButton(w, "确定", 72);
                var cancel = DuotabTheme.MakeButton(w, "取消", 72); cancel.IsCancel = true;
                ok.Click += (o, e) =>
                {
                    if (!double.TryParse(hbox.Text, out var v) || v <= 0) { hbox.Focus(); hbox.SelectAll(); return; }
                    th = v; result = box.Text;
                    s.Words = words.Items.Cast<object>().Select(x => x.ToString()).ToList();
                    w.Close();
                };
                right.Children.Add(ok); right.Children.Add(cancel); bar.Children.Add(right);
                root.Children.Add(bar);
                w.Content = root;
                w.Loaded += (o, e) => { box.Focus(); box.SelectAll(); };
                Application.ShowModalWindow(w);
            }
            catch (Exception ex) { Trace.Log("NoteDialog 异常", ex); }
            textH = th;
            return result;
        }
    }

    /// <summary>命令中输入 W：从词库选一条批注。</summary>
    internal static class WordPicker
    {
        public static string Pick(List<string> words, string current)
        {
            string result = null;
            try
            {
                var w = new Window { Title = "选择批注", Width = 360, Height = 380, WindowStartupLocation = WindowStartupLocation.CenterScreen, ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize, Background = Brushes.White };
                var root = new DockPanel { Margin = new Thickness(10) };
                var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
                DockPanel.SetDock(bar, Dock.Bottom);
                root.Children.Add(bar);
                var list = new ListBox();
                foreach (var x in words) list.Items.Add(x);
                list.SelectedItem = words.Contains(current) ? current : null;
                root.Children.Add(list);
                Action accept = () => { if (list.SelectedItem != null) { result = list.SelectedItem.ToString(); w.Close(); } };
                list.MouseDoubleClick += (o, e) => accept();
                var ok = DuotabTheme.MakeButton(w, "确定", 72); ok.IsDefault = true; ok.Click += (o, e) => accept();
                var cancel = DuotabTheme.MakeButton(w, "取消", 72); cancel.IsCancel = true;
                bar.Children.Add(ok); bar.Children.Add(cancel);
                w.Content = root;
                Application.ShowModalWindow(w);
            }
            catch (Exception ex) { Trace.Log("WordPicker 异常", ex); }
            return result;
        }
    }

    // ======================= 图标：红色云线 + 笔 =======================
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
            var bg = new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 24, 24)));
            bg.Freeze(); g.Children.Add(bg);
            Add(g, "M3,10 A2.5,2.5 0 0 1 7,7 A2.5,2.5 0 0 1 12,6 A2.5,2.5 0 0 1 16,8 A2.5,2.5 0 0 1 18,13 A2.5,2.5 0 0 1 15,17 A2.5,2.5 0 0 1 10,17 A2.5,2.5 0 0 1 5,16 A2.5,2.5 0 0 1 3,10 Z", null, "#D13438", 1.4);
            Add(g, "M15,21 L22,14 L23.5,15.5 L16.5,22.5 L14.5,23 Z", "#2C6CB0", "#1F4E80", 0.6);
            g.Freeze(); _g = g;
            var img = new DrawingImage(g); img.Freeze(); _img = img;
        }

        private static void Add(DrawingGroup g, string data, string fill, string stroke, double thick)
        {
            var geo = Geometry.Parse(data); geo.Freeze();
            Brush br = null;
            if (fill != null) { var b = new SolidColorBrush((WinColor)ColorConverter.ConvertFromString(fill)); b.Freeze(); br = b; }
            Pen pen = null;
            if (stroke != null)
            {
                var sb = new SolidColorBrush((WinColor)ColorConverter.ConvertFromString(stroke)); sb.Freeze();
                pen = new Pen(sb, thick); pen.Freeze();
            }
            var d = new GeometryDrawing(br, pen, geo); d.Freeze(); g.Children.Add(d);
        }
    }
}
