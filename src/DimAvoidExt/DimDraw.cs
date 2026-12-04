using System;
using System.Collections.Generic;
using System.IO;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;

namespace DimAvoidExt
{
    // ========================================================================
    //  v2.4 集成 DimStyle.dtx 的标注样式（逐项照搬 DimEngine，默认 TSSD_100_100）
    // ========================================================================
    internal static class DimStyleKit
    {
        public static int Family = 0, DrawingRatio = 100, FrmRatio = 100;
        public static string StyleName => (Family == 1 ? "Dimensi_" : "TSSD_") + DrawingRatio + "_" + FrmRatio;
        const string TextStyleName = "TSSD_Dimension", TickBlockName = "_ARCHTICK";

        static string CfgPath
        {
            get
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DimAvoidExt");
                Directory.CreateDirectory(dir);
                return Path.Combine(dir, "dimstyle.txt");
            }
        }

        public static void Load()
        {
            try
            {
                var a = File.ReadAllText(CfgPath).Split(',');
                int f = int.Parse(a[0]), d = int.Parse(a[1]), r = int.Parse(a[2]);
                if (d > 0 && r > 0) { Family = f == 1 ? 1 : 0; DrawingRatio = d; FrmRatio = r; }
            }
            catch { }
        }

        public static void Save() { try { File.WriteAllText(CfgPath, $"{Family},{DrawingRatio},{FrmRatio}"); } catch { } }

        /// <summary>弹出与 DimStyle.dtx 一致的面板：样式族 + 出图比例 + 图框比例。</summary>
        public static bool Ask(Editor ed)
        {
            var dlg = new DimStyleDialog(Family, DrawingRatio, FrmRatio);
            Autodesk.AutoCAD.ApplicationServices.Application.ShowModalWindow(dlg);
            if (dlg.DialogResult != true) return false;
            Family = dlg.Family; DrawingRatio = dlg.Draw; FrmRatio = dlg.Frm;
            Save();
            ed.WriteMessage($"\n当前标注样式：{StyleName}");
            return true;
        }

        /// <summary>确保样式存在并置为当前（已存在不覆盖，同 DimStyle.dtx）。</summary>
        public static void Apply(Database db)
        {
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var dst = (DimStyleTable)tr.GetObject(db.DimStyleTableId, OpenMode.ForRead);
                ObjectId dimId;
                if (dst.Has(StyleName)) dimId = dst[StyleName];
                else
                {
                    var r = new DimStyleTableRecord { Name = StyleName };
                    Fill(r, EnsureTextStyle(tr, db), EnsureTickBlock(tr, db));
                    dst.UpgradeOpen();
                    dimId = dst.Add(r);
                    tr.AddNewlyCreatedDBObject(r, true);
                }
                if (db.Dimstyle != dimId)
                {
                    db.Dimstyle = dimId;
                    db.SetDimstyleData((DimStyleTableRecord)tr.GetObject(dimId, OpenMode.ForRead));
                }
                tr.Commit();
            }
        }

        static void Fill(DimStyleTableRecord r, ObjectId txtId, ObjectId blkId)
        {
            double dr = DrawingRatio, fr = FrmRatio;
            if (Family == 0)
            {
                r.Dimscale = 1.0; r.Dimasz = fr; r.Dimexo = 2.5 * fr; r.Dimexe = fr; r.Dimdle = fr;
                r.Dimtxt = 3 * fr; r.Dimlfac = dr / fr; r.Dimgap = fr;
            }
            else
            {
                r.Dimscale = fr / 100.0; r.Dimasz = 100; r.Dimexo = 250; r.Dimexe = 100; r.Dimdle = 100;
                r.Dimtxt = 250; r.Dimlfac = dr / 100.0; r.Dimgap = 100;
            }
            r.Dimpost = ""; r.Dimapost = ""; r.Dimdli = 0; r.Dimtp = 0; r.Dimtm = 0;
            r.Dimtol = false; r.Dimtih = false; r.Dimtoh = false; r.Dimtad = 1; r.Dimcen = 0; r.Dimtsz = 0;
            r.Dimtfac = 1.0; r.Dimtofl = true; r.Dimsah = false; r.Dimtix = true;
            r.Dimclrd = Color.FromColorIndex(ColorMethod.ByBlock, 0);
            r.Dimclre = Color.FromColorIndex(ColorMethod.ByBlock, 0);
            r.Dimclrt = Color.FromColorIndex(ColorMethod.ByAci, 7);
            r.Dimdec = 0; r.Dimtdec = 0; r.Dimaunit = 0; r.Dimjust = 0; r.Dimtolj = 1; r.Dimupt = false; r.Dimtmove = 2;
            r.Dimtxsty = txtId; r.Dimblk = blkId;
        }

        static ObjectId EnsureTextStyle(Transaction tr, Database db)
        {
            var tst = (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForRead);
            if (tst.Has(TextStyleName)) return tst[TextStyleName];
            var ts = new TextStyleTableRecord { Name = TextStyleName, FileName = "tssdeng.shx", BigFontFileName = "tssdchn.shx", TextSize = 0, XScale = 0.7 };
            tst.UpgradeOpen();
            var id = tst.Add(ts); tr.AddNewlyCreatedDBObject(ts, true);
            return id;
        }

        static ObjectId EnsureTickBlock(Transaction tr, Database db)
        {
            var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            if (bt.Has(TickBlockName)) return bt[TickBlockName];
            var btr = new BlockTableRecord { Name = TickBlockName, Origin = Point3d.Origin };
            bt.UpgradeOpen();
            var id = bt.Add(btr); tr.AddNewlyCreatedDBObject(btr, true);
            var pl = new Polyline();
            pl.SetDatabaseDefaults(db);
            pl.AddVertexAt(0, new Point2d(-0.5, -0.5), 0, 0.15, 0.15);
            pl.AddVertexAt(1, new Point2d(0.5, 0.5), 0, 0.15, 0.15);
            pl.ConstantWidth = 0.15; pl.Layer = "0";
            pl.Color = Color.FromColorIndex(ColorMethod.ByBlock, 0); pl.Linetype = "ByBlock";
            btr.AppendEntity(pl); tr.AddNewlyCreatedDBObject(pl, true);
            return id;
        }
    }

    // ========================================================================
    //  带预览的拖拽：每次鼠标移动调用 onMove 改尺寸几何
    // ========================================================================
    internal class DimJig : EntityJig
    {
        readonly string _msg; readonly Point3d _base; readonly Action<Point3d> _onMove; readonly bool _allowNone;
        Point3d _cur;
        public Point3d Value => _cur;
        public DimJig(Dimension d, string msg, Point3d baseWcs, Action<Point3d> onMove, bool allowNone) : base(d)
        { _msg = msg; _base = baseWcs; _onMove = onMove; _allowNone = allowNone; _cur = baseWcs; }

        protected override SamplerStatus Sampler(JigPrompts prompts)
        {
            var o = new JigPromptPointOptions(_msg)
            {
                UseBasePoint = true, BasePoint = _base,
                UserInputControls = UserInputControls.Accept3dCoordinates | (_allowNone ? UserInputControls.NullResponseAccepted : 0)
            };
            var r = prompts.AcquirePoint(o);
            if (r.Status != PromptStatus.OK) return SamplerStatus.Cancel;
            if (r.Value.DistanceTo(_cur) < 1e-9) return SamplerStatus.NoChange;
            _cur = r.Value; return SamplerStatus.OK;
        }

        protected override bool Update() { try { _onMove(_cur); } catch { } return true; }

        public static PromptStatus Drag(Editor ed, Dimension d, string msg, Point3d baseWcs, Action<Point3d> onMove, bool allowNone, out Point3d pt)
        {
            var j = new DimJig(d, msg, baseWcs, onMove, allowNone);
            var r = ed.Drag(j);
            pt = j.Value;
            if (r.Status == PromptStatus.OK) onMove(pt);
            return r.Status;
        }
    }

    internal static class DimDraw
    {
        static bool _loaded;

        /// <summary>线性 / 对齐 连续标注：第 3 点与后续各点都有动态预览。</summary>
        public static List<ObjectId> Continuous(Document doc, bool aligned)
        {
            var ed = doc.Editor; var db = doc.Database; var ids = new List<ObjectId>();
            if (!_loaded) { DimStyleKit.Load(); _loaded = true; }
            var ucs = ed.CurrentUserCoordinateSystem;

            PromptPointResult r1;
            while (true)
            {
                var o1 = new PromptPointOptions($"\n[{DimStyleKit.StyleName}] 指定第一个尺寸界线原点: ");
                o1.Keywords.Add("S", "S", "样式(S)");
                r1 = ed.GetPoint(o1);
                if (r1.Status == PromptStatus.Keyword) { DimStyleKit.Ask(ed); continue; }
                if (r1.Status != PromptStatus.OK) return ids;
                break;
            }
            DimStyleKit.Apply(db);

            var r2 = ed.GetPoint(new PromptPointOptions("\n指定第二个尺寸界线原点: ") { UseBasePoint = true, BasePoint = r1.Value });
            if (r2.Status != PromptStatus.OK) return ids;
            Point3d p1 = r1.Value.TransformBy(ucs), p2 = r2.Value.TransformBy(ucs);

            // ---- 第一段：拖尺寸线位置（预览） ----
            double rot = aligned ? Math.Atan2(p2.Y - p1.Y, p2.X - p1.X) : 0;
            Dimension first = aligned
                ? (Dimension)new AlignedDimension(p1, p2, p2, "", db.Dimstyle)
                : new RotatedDimension(0, p1, p2, p2, "", db.Dimstyle);
            first.SetDatabaseDefaults(db);
            first.DimensionStyle = db.Dimstyle;

            double RotFor(Point3d pl)
            {
                if (aligned) return rot;
                double minX = Math.Min(p1.X, p2.X), maxX = Math.Max(p1.X, p2.X), minY = Math.Min(p1.Y, p2.Y), maxY = Math.Max(p1.Y, p2.Y);
                bool inX = pl.X > minX && pl.X < maxX, inY = pl.Y > minY && pl.Y < maxY;
                if (inX && !inY) return 0;
                if (inY && !inX) return Math.PI / 2;
                double dx = Math.Min(Math.Abs(pl.X - minX), Math.Abs(pl.X - maxX)), dy = Math.Min(Math.Abs(pl.Y - minY), Math.Abs(pl.Y - maxY));
                return inX && inY ? (Math.Abs(p2.X - p1.X) >= Math.Abs(p2.Y - p1.Y) ? 0 : Math.PI / 2) : (dy >= dx ? 0 : Math.PI / 2);
            }

            var st = DimJig.Drag(ed, first, "\n指定尺寸线位置: ", p2, pl =>
            {
                if (first is RotatedDimension rd) { rd.Rotation = RotFor(pl); rd.DimLinePoint = pl; }
                else ((AlignedDimension)first).DimLinePoint = pl;
            }, false, out var plFinal);
            if (st != PromptStatus.OK) { first.Dispose(); return ids; }
            if (first is RotatedDimension rd0) rot = rd0.Rotation;

            ids.Add(Append(db, first));
            var dir = new Vector3d(Math.Cos(rot), Math.Sin(rot), 0);
            var nor = new Vector3d(-dir.Y, dir.X, 0);
            double off = (plFinal - p1).DotProduct(nor);
            Point3d DimPt(Point3d a) => a + nor * (off - (a - p1).DotProduct(nor));

            // ---- 连续段：每点一下预览下一段，空格结束 ----
            var prev = p2;
            while (true)
            {
                var nd = new RotatedDimension(rot, prev, prev, DimPt(prev), "", db.Dimstyle);
                nd.SetDatabaseDefaults(db); nd.DimensionStyle = db.Dimstyle;
                var p0 = prev;
                var s = DimJig.Drag(ed, nd, "\n指定下一个尺寸界线原点 <结束>: ", p0, pn =>
                { nd.XLine2Point = pn; nd.DimLinePoint = DimPt(pn); }, true, out var pnFinal);
                if (s != PromptStatus.OK || pnFinal.DistanceTo(p0) < 1e-6) { nd.Dispose(); break; }
                ids.Add(Append(db, nd));
                prev = pnFinal;
            }
            return ids;
        }

        static ObjectId Append(Database db, Entity e)
        {
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var btr = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                string ly = DimAvoidClass.CurrentDimLayer();
                if (!string.IsNullOrWhiteSpace(ly)) { try { e.LayerId = LayerSource.Ensure(tr, db, ly.Trim()); } catch { } }
                var id = btr.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true);
                tr.Commit(); return id;
            }
        }
    }
}

namespace DimAvoidExt
{
    using System.Windows;
    using System.Windows.Controls;
using System.Windows.Input;
    using System.Windows.Media;

    /// <summary>标注样式面板（照搬 DimStyle.dtx 的 DimStylePanel 布局）。</summary>
    internal class DimStyleDialog : System.Windows.Window
    {
        public int Family, Draw, Frm;
        ComboBox _cbLayer; System.Collections.Generic.List<string> _layers; bool _flt, _ime;
        System.Windows.Threading.DispatcherTimer _deb;
        string LayerName { get { var v = (_cbLayer.Text ?? "").Trim(); return v.StartsWith("★ ") ? v.Substring(2) : v; } }

        void Bind()
        {
            if (_layers == null) _layers = LayerSource.Load();
            _flt = true;
            try
            {
                string keep = _cbLayer.Text;
                _cbLayer.ItemsSource = _layers;
                var view = System.Windows.Data.CollectionViewSource.GetDefaultView(_layers);
                view.Filter = o => { var t = LayerName; return t == "" || ((string)o).IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0; };
                if (_cbLayer.Text != keep) _cbLayer.Text = keep;
            }
            finally { _flt = false; }
        }

        void Kick()
        {
            if (_flt || _ime) return;
            if (_deb == null)
            {
                _deb = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
                _deb.Tick += (s, e) => { _deb.Stop(); Filter(); };
            }
            _deb.Stop(); _deb.Start();
        }

        void Filter()
        {
            if (_flt || _cbLayer == null) return;
            _deb?.Stop();
            if (_layers == null || _cbLayer.ItemsSource == null) Bind();
            _flt = true;
            try
            {
                string keep = _cbLayer.Text;
                var tb = _cbLayer.Template?.FindName("PART_EditableTextBox", _cbLayer) as TextBox;
                int caret = tb?.CaretIndex ?? (keep?.Length ?? 0);
                var view = System.Windows.Data.CollectionViewSource.GetDefaultView(_layers);
                view.Refresh();
                if (_cbLayer.Text != keep) { _cbLayer.Text = keep; if (tb != null) tb.CaretIndex = Math.Min(caret, keep?.Length ?? 0); }
                if (_cbLayer.IsKeyboardFocusWithin && !view.IsEmpty && !_cbLayer.IsDropDownOpen) _cbLayer.IsDropDownOpen = true;
            }
            finally { _flt = false; }
        }
        internal static readonly SolidColorBrush Blue = new SolidColorBrush(Color.FromRgb(0x00, 0x63, 0xB1));
        readonly TextBox _tbDraw, _tbFrm; readonly Button _bT, _bD; readonly TextBlock _desc, _prev;

        public DimStyleDialog(int fam, int draw, int frm)
        {
            // 统一主题：自包含主题包（B 打底）+ 宿主字典（A 增强）
            global::DuotabUi.UiKit.MergeTheme(this);
            Family = fam; Draw = draw; Frm = frm;
            Title = "标注样式 by:OranceTools";
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            SizeToContent = SizeToContent.WidthAndHeight; ResizeMode = ResizeMode.NoResize;
            WindowStyle = WindowStyle.ToolWindow; ShowInTaskbar = false; Width = 320;
            Background = DuotabUi.AppBackground;
            var root = new StackPanel { Margin = new Thickness(10) };

            var boxFam = new GroupBox { Header = "样式族", Margin = new Thickness(0, 0, 0, 6) };
            var host = new StackPanel { Margin = new Thickness(4) };
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            _bT = new Button { Content = "TSSD", Width = 130, Height = 28, FocusVisualStyle = null, ToolTip = "TSSD标注样式（GC@AB#DiSt）：DIMSCALE=1，尺寸量随图框比例" };
            _bD = new Button { Content = "Dimensi", Width = 130, Height = 28, Margin = new Thickness(6, 0, 0, 0), FocusVisualStyle = null, ToolTip = "Dimensi标注样式（GC@ABa#DiSt）：DIMSCALE=图框/100" };
            _bT.Click += (s, e) => SetFam(0); _bD.Click += (s, e) => SetFam(1);
            row.Children.Add(_bT); row.Children.Add(_bD); host.Children.Add(row);
            _desc = new TextBlock { Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap, Width = 266, Foreground = DuotabUi.SubForeground };
            host.Children.Add(_desc); boxFam.Content = host; root.Children.Add(boxFam);

            var boxR = new GroupBox { Header = "比例", Margin = new Thickness(0, 0, 0, 6) };
            var hr = new StackPanel { Margin = new Thickness(4) };
            hr.Children.Add(Row("出图比例 1:", out _tbDraw, draw));
            hr.Children.Add(Row("图框比例 1:", out _tbFrm, frm));
            _prev = new TextBlock { Margin = new Thickness(0, 6, 0, 0), Foreground = DuotabUi.ForegroundBrush, FontWeight = FontWeights.Bold };
            hr.Children.Add(_prev); boxR.Content = hr; root.Children.Add(boxR);
            _tbDraw.TextChanged += (s, e) => Upd(); _tbFrm.TextChanged += (s, e) => Upd();

            // v2.8：标注图层（可搜索，联动 LayerState.dtx 记录）
            var boxL = new GroupBox { Header = "标注图层（留空=当前图层）", Margin = new Thickness(0, 0, 0, 6) };
            var hl = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4) };
            _cbLayer = new ComboBox { Width = 210, Height = 24, IsEditable = true, IsTextSearchEnabled = false, StaysOpenOnEdit = true, Text = DimAvoidClass.CurrentDimLayer() };
            _cbLayer.ToolTip = "输入文字筛选；★ = LayerState 记录里有、本图已删的图层（标注时自动新建）";
            _cbLayer.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent, new TextChangedEventHandler((s, e) => Kick()));
            // 输入法组字期间不筛选，上屏后再计时
            TextCompositionManager.AddPreviewTextInputStartHandler(_cbLayer, (s, e) => { _ime = true; _deb?.Stop(); });
            TextCompositionManager.AddPreviewTextInputHandler(_cbLayer, (s, e) => { _ime = false; Kick(); });
            _cbLayer.PreviewKeyDown += (s, e) => { if (e.Key == System.Windows.Input.Key.Enter) { _ime = false; Filter(); e.Handled = true; } };
            _cbLayer.DropDownOpened += (s, e) => { if (_cbLayer.ItemsSource == null) Bind(); };
            hl.Children.Add(_cbLayer);
            var rf = DuotabUi.MakeButton("刷新", 50, "重新读取图层与 LayerState 记录"); rf.Margin = new Thickness(6, 0, 0, 0);
            rf.Click += (s, e) => { _layers = LayerSource.Load(); Bind(); Filter(); _cbLayer.IsDropDownOpen = true; };
            hl.Children.Add(rf);
            boxL.Content = hl; root.Children.Add(boxL);

            var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var ok = DuotabUi.MakeButton("确定", 80); ok.IsDefault = true;
            ok.Click += (s, e) => { Draw = P(_tbDraw, 100); Frm = P(_tbFrm, 100); DimAvoidClass.SaveDimLayer(LayerName); DialogResult = true; };
            var cancel = DuotabUi.MakeButton("取消", 80); cancel.IsCancel = true; cancel.Margin = new Thickness(6, 0, 0, 0);
            bar.Children.Add(ok); bar.Children.Add(cancel); root.Children.Add(bar);
            Content = root; SetFam(fam);
        }

        static int P(TextBox t, int fb) => double.TryParse(t.Text?.Trim(), out var v) && v > 0 ? (int)Math.Round(v) : fb;

        UIElement Row(string label, out TextBox box, int v)
        {
            var r = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
            r.Children.Add(new TextBlock { Text = label, Width = 110, VerticalAlignment = VerticalAlignment.Center, Foreground = DuotabUi.ForegroundBrush });
            box = new TextBox { Text = v.ToString(), Width = 90, Height = 24, VerticalContentAlignment = VerticalAlignment.Center };
            r.Children.Add(box); return r;
        }

        void Upd()
        {
            if (_prev == null || _tbDraw == null || _tbFrm == null) return;
            _prev.Text = "样式名：" + (Family == 1 ? "Dimensi_" : "TSSD_") + P(_tbDraw, 100) + "_" + P(_tbFrm, 100);
        }

        void SetFam(int f)
        {
            Family = f;
            void St(Button b, bool on)
            {
                b.Background = on ? DimStyleDialog.Blue : DuotabUi.NormalBackground;
                b.Foreground = on ? Brushes.White : DuotabUi.ForegroundBrush;
                b.BorderBrush = on ? DimStyleDialog.Blue : DuotabUi.NormalBorder;
            }
            St(_bT, f == 0); St(_bD, f == 1);
            _desc.Text = f == 0
                ? "DIMSCALE=1；箭头/超出=图框，起点偏移=2.5×图框，字高=3×图框，测量比例=出图/图框"
                : "DIMSCALE=图框/100；箭头/超出100，起点偏移/字高250，测量比例=出图/100";
            Upd();
        }
    }
}
