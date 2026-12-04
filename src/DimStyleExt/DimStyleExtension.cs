// ============================================================================
//  DimStyleExt —— AutoCAD Duotab 扩展 v1
//
//  整合 orancetools2026.lsp 的两个标注样式函数为一个 Duotab 插件：
//    · GC@AB#DiSt （TSSD标注样式）  → 010#DiSt ：样式名 TSSD_<出图>_<图框>
//        DIMSCALE=1，尺寸量按图框比例放大（箭头=图框、字高=3×图框…），DIMLFAC=出图/图框
//    · GC@ABa#DiSt（Dimensi标注样式）→ 010a#DiSt：样式名 Dimensi_<出图>_<图框>
//        DIMSCALE=图框/100，尺寸量为固定值（箭头100、字高250…），DIMLFAC=出图/100
//  两者共用：文字样式 TSSD_Dimension（tssdeng.shx + tssdchn.shx，宽 0.7）、
//  箭头块 _ARCHTICK（0.15 宽斜线），样式已存在则不改（同 LSP），最后置为当前。
//
//  交互：Duotab 扩展面板「标注样式」→ 面板选样式族 / 填比例 →「创建并置为当前」
//        → 面板只收集，命令上下文里写库（规范 §4）。快捷命令默认 CC。
//  打包：python pack_dtx.py → DimStyle.dtx → Duotab/extensions/（双目录）
// ============================================================================

using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Path = System.IO.Path;
using Polyline = Autodesk.AutoCAD.DatabaseServices.Polyline;
using ImageSource = System.Windows.Media.ImageSource;
using WpfGeometry = System.Windows.Media.Geometry;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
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
using Color = Autodesk.AutoCAD.Colors.Color;
using ColorConverter = System.Windows.Media.ColorConverter;

namespace DimStyleExt
{
    internal static class Trace
    {
        private static readonly string LogPath = Path.Combine(Path.GetTempPath(), "DimStyle_trace.log");
        public static void Log(string msg, Exception ex = null)
        {
            try
            {
                File.AppendAllText(LogPath, $"{DateTime.Now:HH:mm:ss.fff}  {msg}" +
                    (ex != null ? $"\n    {ex}" : "") + "\n", Encoding.UTF8);
            }
            catch { }
        }
    }

    // ========================================================================
    //  参数：Family 0=TSSD（GC@AB#DiSt），1=Dimensi（GC@ABa#DiSt）；比例默认 100/100（同 LSP）
    // ========================================================================
    [DataContract]
    public class DimStyleSettings
    {
        [DataMember] public int Family { get; set; } = 0;
        [DataMember] public int DrawingRatio { get; set; } = 100;  // 出图比例
        [DataMember] public int FrmRatio { get; set; } = 100;      // 图框比例
        [DataMember] public string CommandAlias { get; set; } = "CC";

        public string StyleName => (Family == 1 ? "Dimensi_" : "TSSD_") + DrawingRatio + "_" + FrmRatio;

        public static string DefaultPath
        {
            get
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DimStyleExt");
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
                new DataContractJsonSerializer(typeof(DimStyleSettings)).WriteObject(ms, this);
                File.WriteAllText(path, Encoding.UTF8.GetString(ms.ToArray()));
            }
        }

        public static DimStyleSettings Load(string path)
        {
            DimStyleSettings s = null;
            if (File.Exists(path))
            {
                try
                {
                    using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(File.ReadAllText(path))))
                        s = (DimStyleSettings)new DataContractJsonSerializer(typeof(DimStyleSettings)).ReadObject(ms);
                }
                catch { s = null; }
            }
            if (s == null) s = new DimStyleSettings();
            if (s.Family != 1) s.Family = 0;
            if (s.DrawingRatio <= 0) s.DrawingRatio = 100;
            if (s.FrmRatio <= 0) s.FrmRatio = 100;
            s.CommandAlias = NormalizeAlias(s.CommandAlias);
            return s;
        }
    }

    // ========================================================================
    //  标注样式引擎（逐组码对齐 LSP entmake，只在命令上下文调用）
    // ========================================================================
    internal static class DimEngine
    {
        public const string TextStyleName = "TSSD_Dimension";
        public const string TickBlockName = "_ARCHTICK";

        /// <returns>true=新建；false=已存在（同 LSP：不覆盖）</returns>
        public static bool Apply(Document doc, DimStyleSettings p)
        {
            var db = doc.Database;
            bool created = false;
            using (doc.LockDocument())
            using (var tr = db.TransactionManager.StartTransaction())
            {
                ObjectId txtId = EnsureTextStyle(tr, db);
                var dst = (DimStyleTable)tr.GetObject(db.DimStyleTableId, OpenMode.ForRead);
                ObjectId dimId;
                if (dst.Has(p.StyleName))
                {
                    dimId = dst[p.StyleName];
                }
                else
                {
                    ObjectId blkId = EnsureTickBlock(tr, db);
                    var r = new DimStyleTableRecord { Name = p.StyleName };
                    Fill(r, p, txtId, blkId);
                    dst.UpgradeOpen();
                    dimId = dst.Add(r);
                    tr.AddNewlyCreatedDBObject(r, true);
                    created = true;
                }
                // 置为当前（等价 -DIMSTYLE R）
                if (db.Dimstyle != dimId)
                {
                    db.Dimstyle = dimId;
                    var rec = (DimStyleTableRecord)tr.GetObject(dimId, OpenMode.ForRead);
                    db.SetDimstyleData(rec);
                }
                tr.Commit();
            }
            return created;
        }

        private static void Fill(DimStyleTableRecord r, DimStyleSettings p, ObjectId txtId, ObjectId blkId)
        {
            double dr = p.DrawingRatio, fr = p.FrmRatio;
            if (p.Family == 0)
            {   // 010#DiSt
                r.Dimscale = 1.0;
                r.Dimasz = fr;
                r.Dimexo = 2.5 * fr;
                r.Dimexe = fr;
                r.Dimdle = fr;
                r.Dimtxt = 3 * fr;
                r.Dimlfac = dr / fr;
                r.Dimgap = fr;
            }
            else
            {   // 010a#DiSt
                r.Dimscale = fr / 100.0;
                r.Dimasz = 100;
                r.Dimexo = 250;
                r.Dimexe = 100;
                r.Dimdle = 100;
                r.Dimtxt = 250;
                r.Dimlfac = dr / 100.0;
                r.Dimgap = 100;
            }
            r.Dimpost = "";            // 3
            r.Dimapost = "";           // 4
            r.Dimdli = 0;              // 43
            r.Dimtp = 0; r.Dimtm = 0;  // 47/48
            r.Dimtol = false;          // 71
            r.Dimtih = false;          // 73
            r.Dimtoh = false;          // 74
            r.Dimtad = 1;              // 77
            r.Dimcen = 0;              // 141
            r.Dimtsz = 0;              // 142
            r.Dimtfac = 1.0;           // 146
            r.Dimtofl = true;          // 172
            r.Dimsah = false;          // 173
            r.Dimtix = true;           // 174
            r.Dimclrd = Color.FromColorIndex(ColorMethod.ByBlock, 0); // 176=0
            r.Dimclre = Color.FromColorIndex(ColorMethod.ByBlock, 0); // 177=0
            r.Dimclrt = Color.FromColorIndex(ColorMethod.ByAci, 7);    // 178=7
            r.Dimdec = 0;              // 271
            r.Dimtdec = 0;             // 272
            r.Dimaunit = 0;            // 275
            r.Dimjust = 0;             // 280
            r.Dimtolj = 1;             // 283
            r.Dimupt = false;          // 288
            r.Dimtmove = 2;            // 279
            r.Dimtxsty = txtId;        // 340
            r.Dimblk = blkId;          // 342
        }

        private static ObjectId EnsureTextStyle(Transaction tr, Database db)
        {
            var tst = (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForRead);
            if (tst.Has(TextStyleName)) return tst[TextStyleName];
            var ts = new TextStyleTableRecord
            {
                Name = TextStyleName,
                FileName = "tssdeng.shx",
                BigFontFileName = "tssdchn.shx",
                TextSize = 0,
                XScale = 0.7,
                ObliquingAngle = 0
            };
            tst.UpgradeOpen();
            var id = tst.Add(ts);
            tr.AddNewlyCreatedDBObject(ts, true);
            return id;
        }

        private static ObjectId EnsureTickBlock(Transaction tr, Database db)
        {
            var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            if (bt.Has(TickBlockName)) return bt[TickBlockName];
            var btr = new BlockTableRecord { Name = TickBlockName, Origin = Point3d.Origin };
            bt.UpgradeOpen();
            var id = bt.Add(btr);
            tr.AddNewlyCreatedDBObject(btr, true);
            var pl = new Polyline();
            pl.SetDatabaseDefaults(db);
            pl.AddVertexAt(0, new Point2d(-0.5, -0.5), 0, 0.15, 0.15);
            pl.AddVertexAt(1, new Point2d(0.5, 0.5), 0, 0.15, 0.15);
            pl.ConstantWidth = 0.15;
            pl.Layer = "0";
            pl.Color = Color.FromColorIndex(ColorMethod.ByBlock, 0);
            pl.Linetype = "ByBlock";
            btr.AppendEntity(pl);
            tr.AddNewlyCreatedDBObject(pl, true);
            return id;
        }
    }

    // ========================================================================
    //  快捷命令（Register 模式，设置页「应用」即生效）
    // ========================================================================
    public static class QuickCommand
    {
        public const string InternalCommand = "Duotab_DimStyle";
        public const string ExecCommand = "Duotab_DimStyleExec";
        private static string _currentAlias;
        private static Action _onInvoke;

        public static void Register(string alias, Action onInvoke, bool force = false)
        {
            _onInvoke = onInvoke;
            alias = DimStyleSettings.NormalizeAlias(alias);
            if (!force && alias == _currentAlias) return;
            if (_currentAlias != null) { try { Utils.RemoveCommand("Duotab", _currentAlias); } catch { } }
            try { Utils.RemoveCommand("Duotab", alias); } catch { }
            _currentAlias = null;
            try
            {
                Utils.AddCommand("Duotab", alias, alias, (CommandFlags)0,
                    new CommandCallback(() => { try { _onInvoke?.Invoke(); } catch (Exception ex) { Trace.Log("别名回调异常", ex); } }));
                _currentAlias = alias;
                try { Application.DocumentManager.MdiActiveDocument?.Editor.WriteMessage($"\n标注样式：快捷命令 {alias} 已生效。"); } catch { }
            }
            catch (Exception ex) { Trace.Log($"Register 失败 {alias}", ex); }
        }

        public static void Unregister()
        {
            if (_currentAlias == null) return;
            try { Utils.RemoveCommand("Duotab", _currentAlias); } catch { }
            _currentAlias = null;
        }
    }

    public static class PendingRequest
    {
        private static DimStyleSettings _pending;
        public static void Submit(DimStyleSettings s) => _pending = s;
        public static DimStyleSettings Take() { var p = _pending; _pending = null; return p; }
    }

    // ========================================================================
    //  扩展入口（多实例防护）
    // ========================================================================
    public class DimStyleClass : IDTExtension, INotifyPropertyChanged
    {
        private static DimStylePanel _panelWindow;
        private DimStyleSettings _settings;
        private readonly string _settingsPath = DimStyleSettings.DefaultPath;

        public string Guid => "C4A2E9B1-6D3F-4E58-9A07-2B81F5D6C3E4";
        public Version LimitedVersion => new Version("4.0.0.0");
        public Version Version => new Version("1.0.0.0");
        public string Name => "标注样式";
        public string Description => "整合 TSSD 标注样式（GC@AB#DiSt）与 Dimensi 标注样式（GC@ABa#DiSt）：按出图/图框比例创建并置为当前";
        public string Author => "OranceTools 移植";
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
            CommandClick.SendCommand(QuickCommand.InternalCommand, true);
        });

        public ImageSource Icon => IconFactory.Create();
        public DrawingGroup IconDrawing => IconFactory.Drawing;

        private bool _isEnabled = true;
        public bool IsEnabled { get => _isEnabled; set { _isEnabled = value; RaisePropertyChanged(nameof(IsEnabled)); } }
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
        protected void RaisePropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        private static int _live;
        private static DimStyleClass _current;
        private static void ShowPanelCmd() { try { _current?.ShowPanel(); } catch (Exception ex) { Trace.Log("ShowPanelCmd 异常", ex); } }
        private static void ExecCmd() { try { _current?.RunPending(); } catch (Exception ex) { Trace.Log("ExecCmd 异常", ex); } }

        public DimStyleClass()
        {
            _live++; _current = this;
            Trace.Log("================ 新实例 ctor ================");
            try
            {
                _settings = DimStyleSettings.Load(_settingsPath);
                if (DocumentTab.DocWindow != null) DocumentTab.DocWindow.Dispatcher.Invoke(Initial);
                else Initial();
            }
            catch (Exception ex) { Trace.Log("ctor 异常", ex); }
        }

        private void Initial()
        {
            try
            {
                Utils.AddCommand("Duotab", QuickCommand.InternalCommand, QuickCommand.InternalCommand,
                    (CommandFlags)0, new CommandCallback(ShowPanelCmd));
                Utils.AddCommand("Duotab", QuickCommand.ExecCommand, QuickCommand.ExecCommand,
                    (CommandFlags)0, new CommandCallback(ExecCmd));
                QuickCommand.Register(_settings.CommandAlias, ShowPanelCmd);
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
                try { Utils.RemoveCommand("Duotab", QuickCommand.InternalCommand); } catch { }
                try { Utils.RemoveCommand("Duotab", QuickCommand.ExecCommand); } catch { }
                _current = null;
                ClosePanel();
            }
        }

        internal DimStyleSettings GetSettings() => _settings = DimStyleSettings.Load(_settingsPath);

        internal void SaveSettings(DimStyleSettings s)
        {
            try { s.Save(_settingsPath); } catch (Exception ex) { Trace.Log("设置存盘失败", ex); }
            _settings = s;
        }

        internal string ApplyAlias(string rawAlias)
        {
            _settings = GetSettings();
            _settings.CommandAlias = DimStyleSettings.NormalizeAlias(rawAlias);
            SaveSettings(_settings);
            QuickCommand.Register(_settings.CommandAlias, ShowPanelCmd, force: true);
            return _settings.CommandAlias;
        }

        private void ShowPanel()
        {
            void Show()
            {
                if (_panelWindow == null)
                {
                    _panelWindow = new DimStylePanel(GetSettings(), this)
                    {
                        Title = "标注样式 by:OranceTools",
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
            if (w != null) { try { w.Dispatcher.Invoke(() => w.Close()); } catch { } }
        }

        // ---- 命令上下文 ----
        private void RunPending()
        {
            var req = PendingRequest.Take();
            if (req == null) return;
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            try
            {
                Trace.Log($"RunPending: {req.StyleName}");
                bool created = DimEngine.Apply(doc, req);
                doc.Editor.WriteMessage(created
                    ? $"\n已创建标注样式 {req.StyleName} 并置为当前。"
                    : $"\n标注样式 {req.StyleName} 已存在，已置为当前（未改动其设置）。");
            }
            catch (Exception ex)
            {
                Trace.Log("RunPending 异常", ex);
                try { doc.Editor.WriteMessage("\n标注样式执行失败：" + ex.Message); } catch { }
            }
        }
    }

    // ========================================================================
    //  面板：样式族（TSSD / Dimensi）+ 出图比例 + 图框比例
    // ========================================================================
    public class DimStylePanel : Window
    {
        private readonly DimStyleClass _ext;
        private readonly DimStyleSettings _s;
        private readonly TextBox _tbDraw, _tbFrm;
        private readonly Button _btnTssd, _btnDim;
        private readonly TextBlock _preview, _desc;

        public DimStylePanel(DimStyleSettings settings, DimStyleClass ext)
        {
            // 统一主题：自包含主题包（B 打底）+ 宿主字典（A 增强）
            global::DuotabUi.UiKit.MergeTheme(this);
            _s = settings; _ext = ext;
            Dispatcher.UnhandledException += (s, e) => { Trace.Log("面板 Dispatcher 未处理异常", e.Exception); e.Handled = true; };
            Background = DuotabUi.AppBackground;
            Width = 320;

            var root = new StackPanel { Margin = new Thickness(10) };

            var boxFam = new GroupBox { Header = "样式族", Margin = new Thickness(0, 0, 0, 6) };
            var hostFam = new StackPanel { Margin = new Thickness(4) };
            var modeRow = new StackPanel { Orientation = Orientation.Horizontal };
            _btnTssd = new Button { Content = "TSSD", Width = 130, Height = 28, FocusVisualStyle = null, ToolTip = "TSSD标注样式（GC@AB#DiSt）：DIMSCALE=1，尺寸量随图框比例" };
            _btnDim = new Button { Content = "Dimensi", Width = 130, Height = 28, Margin = new Thickness(6, 0, 0, 0), FocusVisualStyle = null, ToolTip = "Dimensi标注样式（GC@ABa#DiSt）：DIMSCALE=图框/100，尺寸量固定" };
            _btnTssd.Click += (s, e) => SetFamily(0);
            _btnDim.Click += (s, e) => SetFamily(1);
            modeRow.Children.Add(_btnTssd);
            modeRow.Children.Add(_btnDim);
            hostFam.Children.Add(modeRow);
            _desc = new TextBlock { Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap, Foreground = DuotabUi.SubForeground, FontSize = 11 };
            hostFam.Children.Add(_desc);
            boxFam.Content = hostFam;
            root.Children.Add(boxFam);

            var boxRatio = new GroupBox { Header = "比例设置", Margin = new Thickness(0, 0, 0, 6) };
            var hostRatio = new StackPanel { Margin = new Thickness(4) };
            hostRatio.Children.Add(Row("出图比例", out _tbDraw, _s.DrawingRatio));
            hostRatio.Children.Add(Row("图框比例", out _tbFrm, _s.FrmRatio));
            _preview = new TextBlock { Margin = new Thickness(0, 6, 0, 0), Foreground = DuotabUi.Blue };
            hostRatio.Children.Add(_preview);
            boxRatio.Content = hostRatio;
            root.Children.Add(boxRatio);
            _tbDraw.TextChanged += (s, e) => UpdatePreview();
            _tbFrm.TextChanged += (s, e) => UpdatePreview();

            var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };
            var ok = DuotabUi.MakeButton("创建并置为当前", 130, "样式不存在则按比例创建；存在则直接置为当前", isPrimary: true);
            ok.Click += (s, e) => Apply();
            var close = DuotabUi.MakeButton("关闭", 80, margin: new Thickness(8, 0, 0, 0));
            close.Click += (s, e) => Close();
            bar.Children.Add(ok);
            bar.Children.Add(close);
            root.Children.Add(bar);

            Content = root;
            SetFamily(_s.Family);
        }

        private static int ParseInt(TextBox tb, int fallback)
        {
            if (double.TryParse(tb.Text?.Trim(), out var v) && v > 0) return (int)Math.Round(v);
            return fallback;
        }

        private UIElement Row(string label, out TextBox box, int value)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
            row.Children.Add(new TextBlock { Text = label, Width = 110, VerticalAlignment = VerticalAlignment.Center, Foreground = DuotabUi.ForegroundBrush });
            box = new TextBox { Text = value.ToString(), Width = 90, Height = 24, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = label + "（整数）" };
            row.Children.Add(box);
            return row;
        }

        private DimStyleSettings Collect() => new DimStyleSettings
        {
            Family = _s.Family,
            DrawingRatio = ParseInt(_tbDraw, 100),
            FrmRatio = ParseInt(_tbFrm, 100),
            CommandAlias = _s.CommandAlias
        };

        private void UpdatePreview()
        {
            if (_preview == null || _tbDraw == null || _tbFrm == null) return;
            var p = Collect();
            _preview.Text = "样式名：" + p.StyleName;
        }

        private void SetFamily(int f)
        {
            _s.Family = f;
            StyleBtn(_btnTssd, f == 0);
            StyleBtn(_btnDim, f == 1);
            _desc.Text = f == 0
                ? "DIMSCALE=1；箭头/超出=图框，起点偏移=2.5×图框，字高=3×图框，测量比例=出图/图框"
                : "DIMSCALE=图框/100；箭头/超出100，起点偏移/字高250，测量比例=出图/100";
            UpdatePreview();
        }

        private static void StyleBtn(Button b, bool on)
        {
            b.Background = on ? DuotabUi.Blue : DuotabUi.NormalBackground;
            b.Foreground = on ? Brushes.White : DuotabUi.ForegroundBrush;
            b.BorderBrush = on ? DuotabUi.Blue : DuotabUi.NormalBorder;
        }

        /// <summary>收集 → 存盘 → Pending → 关窗 → SendCommand（规范 §4）。</summary>
        private void Apply()
        {
            var p = Collect();
            _ext.SaveSettings(p);
            PendingRequest.Submit(p);
            Close();
            CommandClick.SendCommand(QuickCommand.ExecCommand, true);
        }
    }

    // ========================================================================
    //  设置页：快捷命令别名
    // ========================================================================
    public class SettingsView : UserControl
    {
        private readonly DimStyleClass _ext;
        private TextBox _aliasBox;
        private readonly TextBlock _fb = new TextBlock { Margin = new Thickness(0, 4, 0, 0) };

        public SettingsView(DimStyleClass ext)
        {
            // 统一主题：自包含主题包（B 打底）+ 宿主字典（A 增强）
            global::DuotabUi.UiKit.MergeTheme(this);
            _ext = ext;
            var s = ext.GetSettings();
            var root = new StackPanel { Margin = new Thickness(4) };
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(DuotabUi.MakeLabel("快捷命令："));
            _aliasBox = new TextBox { Width = 120, Height = 28, Text = s.CommandAlias, Margin = new Thickness(0, 0, 8, 0), VerticalContentAlignment = VerticalAlignment.Center, Background = DuotabUi.NormalBackground, BorderBrush = DuotabUi.NormalBorder };
            row.Children.Add(_aliasBox);
            var apply = DuotabUi.MakeButton("应用", 64, "立即生效（模型/布局空间均可）");
            apply.Click += (snd, e) =>
            {
                try
                {
                    string a = _ext.ApplyAlias(_aliasBox.Text);
                    _aliasBox.Text = a;
                    _fb.Foreground = DuotabUi.Blue;
                    _fb.Text = $"已生效：命令行输入 {a} 回车即可打开标注样式面板。";
                }
                catch (Exception ex)
                {
                    _fb.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xD1, 0x34, 0x38));
                    _fb.Text = "应用失败：" + ex.Message;
                }
            };
            row.Children.Add(apply);
            root.Children.Add(row);
            root.Children.Add(_fb);
            Content = root;
        }
    }

    // ========================================================================
    //  Duotab UI 样式基准
    // ========================================================================
    internal static class DuotabUi
    {
        public static readonly SolidColorBrush AppBackground = F(0xF0, 0xF0, 0xF0);
        public static readonly SolidColorBrush NormalBackground = F(0xFB, 0xFB, 0xFB);
        public static readonly SolidColorBrush NormalBorder = F(0xE5, 0xE5, 0xE5);
        public static readonly SolidColorBrush HoverBackground = F(0xF6, 0xF6, 0xF6);
        public static readonly SolidColorBrush PressedBackground = F(0xF0, 0xF0, 0xF0);
        public static readonly SolidColorBrush Blue = F(0x00, 0x63, 0xB1);
        public static readonly SolidColorBrush HoverPrimaryBackground = F(0x00, 0x57, 0x9C);
        public static readonly SolidColorBrush PressedPrimaryBackground = F(0x00, 0x4B, 0x87);
        public static readonly SolidColorBrush SubForeground = F(0x80, 0x80, 0x80);
        public static readonly SolidColorBrush ForegroundBrush = F(0x00, 0x00, 0x00);

        private static SolidColorBrush F(byte r, byte g, byte b)
        {
            var x = new SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
            x.Freeze();
            return x;
        }

        private static ControlTemplate _normal, _primary;

        private static ControlTemplate Template(bool primary)
        {
            if (primary) return _primary ?? (_primary = Build(HoverPrimaryBackground, PressedPrimaryBackground));
            return _normal ?? (_normal = Build(HoverBackground, PressedBackground));
        }

        private static ControlTemplate Build(SolidColorBrush hoverBg, SolidColorBrush pressedBg)
        {
            var bd = new FrameworkElementFactory(typeof(Border), "Bd");
            bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            bd.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
            bd.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
            bd.SetValue(Border.SnapsToDevicePixelsProperty, true);
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(FrameworkElement.HorizontalAlignmentProperty, new TemplateBindingExtension(Control.HorizontalContentAlignmentProperty));
            cp.SetValue(FrameworkElement.VerticalAlignmentProperty, new TemplateBindingExtension(Control.VerticalContentAlignmentProperty));
            cp.SetValue(ContentPresenter.RecognizesAccessKeyProperty, true);
            bd.AppendChild(cp);
            var t = new ControlTemplate(typeof(Button)) { VisualTree = bd };
            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BackgroundProperty, hoverBg, "Bd"));
            t.Triggers.Add(hover);
            var pressed = new Trigger { Property = System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty, Value = true };
            pressed.Setters.Add(new Setter(Border.BackgroundProperty, pressedBg, "Bd"));
            t.Triggers.Add(pressed);
            var dis = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            dis.Setters.Add(new Setter(Control.ForegroundProperty, global::DuotabUi.UiKit.WeakForeground));
            t.Triggers.Add(dis);
            t.Seal();
            return t;
        }

        public static Button MakeButton(string content, double width = double.NaN, string toolTip = null,
            Thickness? margin = null, bool isPrimary = false)
        {
            var b = new Button
            {
                Content = content, Height = 28, FocusVisualStyle = null, Template = Template(isPrimary),
                HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
                Foreground = isPrimary ? Brushes.White : ForegroundBrush,
                Background = isPrimary ? Blue : NormalBackground,
                BorderBrush = isPrimary ? Blue : NormalBorder,
                ToolTip = toolTip
            };
            if (!double.IsNaN(width)) b.Width = width;
            if (margin.HasValue) b.Margin = margin.Value;
            return b;
        }

        public static TextBlock MakeLabel(string text)
            => new TextBlock { Text = text, FontSize = 12, Foreground = SubForeground, VerticalAlignment = VerticalAlignment.Center };
    }

    // ========================================================================
    //  图标：线性标注（两条界线 + 斜线箭头 + 尺寸线）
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
            void Line(string data, string color, double w)
            {
                var geo = WpfGeometry.Parse(data); geo.Freeze();
                var pen = new Pen(new SolidColorBrush((System.Windows.Media.Color)ColorConverter.ConvertFromString(color)), w)
                { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                pen.Freeze();
                var d = new GeometryDrawing { Geometry = geo, Pen = pen }; d.Freeze();
                g.Children.Add(d);
            }
            Line("M4,20 L4,8 M20,20 L20,8", "#808080", 1.2);       // 尺寸界线
            Line("M3,12 L21,12", "#0063B1", 1.2);                   // 尺寸线
            Line("M2.5,13.5 L5.5,10.5 M18.5,13.5 L21.5,10.5", "#0063B1", 2); // 建筑斜线
            Line("M9,6 L15,6", "#FFC53D", 2);                       // 文字
            g.Freeze();
            _group = g;
            var img = new DrawingImage(g); img.Freeze();
            _image = img;
        }
    }
}
