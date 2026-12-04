// ============================================================================
//  InsertBlocksExt —— AutoCAD Duotab 扩展：插入块（移植 LISP GC@BG#InsertBlocks）
//
//  命令 INSBLK（默认别名 CRK，可在 Duotab 扩展设置页修改并「应用」）
//    · 首次运行先弹设置（块名 / 比例），持久化 %LocalAppData%\InsertBlocksExt\settings.json
//    · 选取图块插入点[设置(S)] → 选取图块方向（定旋转角，回车 = 0°）
//    · 块不在图中：支持路径查找 块名.dwg；仍无则用 DIMBLK 方式让 CAD 生成
//      系统箭头块（_ArchTick 等）；都不行时提示
//    · 当前空间插入 BlockReference，并按属性定义同步 AttributeReference
//  设置窗在命令回调（命令上下文）内 Application.ShowModalWindow，不走 Pending。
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
using Path = System.IO.Path;

namespace InsertBlocksExt
{
    internal static class Trace
    {
        private static readonly string LogPath =
            Path.Combine(Path.GetTempPath(), "InsertBlocksExt_trace.log");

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
    //  设置
    // ========================================================================
    [DataContract]
    public class ExtensionSettings
    {
        public const string DefaultAlias = "CRK";
        [DataMember] public string CommandAlias { get; set; } = DefaultAlias;
        [DataMember] public string BlockName { get; set; } = "_ArchTick";
        [DataMember] public double Scale { get; set; } = 1.0;
        [DataMember] public bool Initialized { get; set; }

        public static string DefaultPath
        {
            get
            {
                string dir = Path.Combine(Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData), "InsertBlocksExt");
                Directory.CreateDirectory(dir);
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

        public void Save(string path)
        {
            try
            {
                using (var ms = new MemoryStream())
                {
                    new DataContractJsonSerializer(typeof(ExtensionSettings)).WriteObject(ms, this);
                    File.WriteAllText(path, Encoding.UTF8.GetString(ms.ToArray()));
                }
            }
            catch (Exception ex) { Trace.Log("Save 异常", ex); }
        }

        public static ExtensionSettings Load(string path)
        {
            ExtensionSettings s = null;
            try
            {
                if (File.Exists(path))
                    using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(File.ReadAllText(path))))
                        s = (ExtensionSettings)new DataContractJsonSerializer(typeof(ExtensionSettings)).ReadObject(ms);
            }
            catch (Exception ex) { Trace.Log("Load 异常", ex); s = null; }
            if (s == null) s = new ExtensionSettings();
            if (string.IsNullOrWhiteSpace(s.BlockName)) s.BlockName = "_ArchTick";
            if (!(s.Scale > 0) || double.IsInfinity(s.Scale)) s.Scale = 1.0;
            s.CommandAlias = NormalizeAlias(s.CommandAlias);
            return s;
        }

        /// <summary>全精度往返：整数无小数点，小数 G12。</summary>
        public static string NumStr(double v)
            => Math.Abs(v - Math.Round(v)) < 1e-12 ? ((long)Math.Round(v)).ToString(CultureInfo.InvariantCulture)
                                                   : v.ToString("G12", CultureInfo.InvariantCulture);

        public static bool TryParseScale(string t, out double v)
            => double.TryParse((t ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v) && v > 0
               && !double.IsInfinity(v);
    }

    // ========================================================================
    //  别名命令
    // ========================================================================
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
            if (alias == InsertBlocksClass.MainCommand) return;   // 与主命令同名则不另注册
            try { Utils.RemoveCommand("Duotab", alias); } catch { }
            try
            {
                Utils.AddCommand("Duotab", alias, alias, (CommandFlags)0,
                    new CommandCallback(() => _onInvoke?.Invoke()));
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

    // ========================================================================
    //  扩展入口
    // ========================================================================
    public class InsertBlocksClass : IDTExtension, INotifyPropertyChanged
    {
        public const string MainCommand = "INSBLK";

        private static int _live;
        private static InsertBlocksClass _current;
        private static void RunCmd() => _current?.Run();

        private ExtensionSettings _settings;
        private readonly string _settingsPath = ExtensionSettings.DefaultPath;

        public string Guid => "3C7E91B4-2A6F-4D58-B1E3-9F04C6A27D51";
        public Version LimitedVersion => new Version("4.0.0.0");
        public Version Version => new Version("1.0.0.0");
        public string Name => "插入块";
        public string Description => "";
        public string Author => "OranceTools 移植";
        public string Copyright => "Ⓒ2026";
        public string Url => "";

        public UserControl HeaderView => null;
        public UserControl SettingView => new SettingsView(this);

        public RelayCommand Command => new RelayCommand((Action)delegate
        {
            try { Class.CommandClick.SendCommand(MainCommand, true); } catch (Exception ex) { Trace.Log("Command", ex); }
        });

        public ImageSource Icon => IconFactory.Create();
        public DrawingGroup IconDrawing => IconFactory.Drawing;

        private bool _isEnabled = true;
        public bool IsEnabled { get => _isEnabled; set { _isEnabled = value; RaisePropertyChanged(nameof(IsEnabled)); } }
        // 宿主模板把 IconText 用图标字体叠画在 16×16 图标之上，非空文字会盖住矢量图标 → 必须为空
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
        protected void RaisePropertyChanged(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));

        public InsertBlocksClass()
        {
            _live++; _current = this;
            Trace.Log($"======== ctor (_live={_live}) ========");
            try
            {
                _settings = ExtensionSettings.Load(_settingsPath);
                if (DocumentTab.DocWindow != null) DocumentTab.DocWindow.Dispatcher.Invoke(Initial);
                else Initial();
            }
            catch (Exception ex) { Trace.Log("ctor 异常", ex); }
        }

        private void Initial()
        {
            try
            {
                try { Utils.RemoveCommand("Duotab", MainCommand); } catch { }
                Utils.AddCommand("Duotab", MainCommand, MainCommand, (CommandFlags)0, new CommandCallback(RunCmd));
                QuickCommand.Register(_settings.CommandAlias, RunCmd, force: true);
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
                try { Utils.RemoveCommand("Duotab", MainCommand); } catch { }
                _current = null;
            }
        }

        internal ExtensionSettings GetSettings() => _settings = ExtensionSettings.Load(_settingsPath);

        internal string ApplySettings(string alias, string block, double scale)
        {
            _settings = ExtensionSettings.Load(_settingsPath);
            _settings.CommandAlias = ExtensionSettings.NormalizeAlias(alias);
            if (!string.IsNullOrWhiteSpace(block)) _settings.BlockName = block.Trim();
            if (scale > 0) _settings.Scale = scale;
            _settings.Initialized = true;
            _settings.Save(_settingsPath);
            QuickCommand.Register(_settings.CommandAlias, RunCmd, force: true);
            return _settings.CommandAlias;
        }

        // ---------------- 命令上下文 ----------------
        private void Run()
        {
            Document doc = null;
            try
            {
                Trace.Log("Run 开始");
                doc = Application.DocumentManager.MdiActiveDocument;
                if (doc == null) return;
                Editor ed = doc.Editor;
                _settings = ExtensionSettings.Load(_settingsPath);

                if (!_settings.Initialized)
                {
                    if (!ShowSettingsDialog(doc)) { ed.WriteMessage("\n已取消。"); return; }
                }

                Point3d p0;
                while (true)
                {
                    var po = new PromptPointOptions($"\n选取图块插入点 <{_settings.BlockName}, 比例 {ExtensionSettings.NumStr(_settings.Scale)}> [设置(S)]: ")
                    { AppendKeywordsToMessage = false };
                    po.Keywords.Add("S", "S", "设置(S)");
                    var pr = ed.GetPoint(po);
                    if (pr.Status == PromptStatus.Keyword) { ShowSettingsDialog(doc); continue; }
                    if (pr.Status != PromptStatus.OK) return;
                    p0 = pr.Value; break;
                }

                double ang = 0;
                var po2 = new PromptPointOptions("\n选取图块方向: ") { UseBasePoint = true, BasePoint = p0, AllowNone = true };
                var pr2 = ed.GetPoint(po2);
                if (pr2.Status == PromptStatus.OK)
                {
                    var v = pr2.Value - p0;
                    if (v.Length > 1e-12) ang = Math.Atan2(v.Y, v.X);
                }
                else if (pr2.Status != PromptStatus.None) return;

                string name = _settings.BlockName;
                if (!EnsureBlock(doc, name))
                {
                    ed.WriteMessage($"\n未找到块 \"{name}\"：图中无定义，支持路径中也没有 {name}.dwg。");
                    return;
                }
                InsertBlock(doc, name, p0, ang, _settings.Scale);
            }
            catch (Exception ex)
            {
                Trace.Log("Run 异常", ex);
                try { doc?.Editor.WriteMessage("\n插入块失败：" + ex.Message); } catch { }
            }
        }

        private bool ShowSettingsDialog(Document doc)
        {
            try
            {
                var names = ReadBlockNames(doc.Database);
                var w = new BlockSettingsWindow(_settings, names);
                Application.ShowModalWindow(w);
                if (w.DialogResult != true) return false;
                _settings.BlockName = w.ResultBlock;
                _settings.Scale = w.ResultScale;
                _settings.Initialized = true;
                _settings.Save(_settingsPath);
                return true;
            }
            catch (Exception ex) { Trace.Log("ShowSettingsDialog 异常", ex); return false; }
        }

        private static List<string> ReadBlockNames(Database db)
        {
            var list = new List<string>();
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                foreach (ObjectId id in bt)
                {
                    var btr = (BlockTableRecord)tr.GetObject(id, OpenMode.ForRead);
                    if (btr.IsLayout || btr.IsAnonymous || btr.IsFromExternalReference || btr.IsDependent) continue;
                    list.Add(btr.Name);
                }
                tr.Commit();
            }
            list.Sort(StringComparer.OrdinalIgnoreCase);
            return list;
        }

        private static bool HasBlock(Database db, string name)
        {
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                bool has = bt.Has(name);
                tr.Commit();
                return has;
            }
        }

        private static bool EnsureBlock(Document doc, string name)
        {
            Database db = doc.Database;
            using (doc.LockDocument())
            {
                if (HasBlock(db, name)) return true;

                // 1) 支持路径中的 块名.dwg
                string file = null;
                try { file = HostApplicationServices.Current.FindFile(name + ".dwg", db, FindFileHint.Default); } catch { }
                if (!string.IsNullOrEmpty(file) && File.Exists(file))
                {
                    try
                    {
                        using (var src = new Database(false, true))
                        {
                            src.ReadDwgFile(file, FileOpenMode.OpenForReadAndAllShare, true, null);
                            db.Insert(name, src, true);
                        }
                        Trace.Log("从文件载入块 " + file);
                        if (HasBlock(db, name)) return true;
                    }
                    catch (Exception ex) { Trace.Log("载入块文件失败 " + file, ex); }
                }

                // 2) 系统箭头块：借 DIMBLK 让 CAD 生成定义后恢复
                object old = null;
                try
                {
                    old = Application.GetSystemVariable("DIMBLK");
                    Application.SetSystemVariable("DIMBLK", name);
                }
                catch (Exception ex) { Trace.Log("DIMBLK 生成失败 " + name, ex); }
                finally
                {
                    try
                    {
                        string o = old as string;
                        if (old != null) Application.SetSystemVariable("DIMBLK", string.IsNullOrEmpty(o) ? "." : o);
                    }
                    catch (Exception ex) { Trace.Log("DIMBLK 恢复失败", ex); }
                }
                return HasBlock(db, name);
            }
        }

        private static void InsertBlock(Document doc, string name, Point3d p0Ucs, double angUcs, double scale)
        {
            Database db = doc.Database;
            Matrix3d ucs = doc.Editor.CurrentUserCoordinateSystem;
            using (doc.LockDocument())
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                ObjectId btrId = bt[name];
                var def = (BlockTableRecord)tr.GetObject(btrId, OpenMode.ForRead);
                var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);

                var br = new BlockReference(Point3d.Origin, btrId)
                {
                    ScaleFactors = new Scale3d(scale, scale, scale)
                };
                br.SetDatabaseDefaults(db);
                br.TransformBy(ucs * Matrix3d.Displacement(p0Ucs.GetAsVector())
                                   * Matrix3d.Rotation(angUcs, Vector3d.ZAxis, Point3d.Origin));
                space.AppendEntity(br);
                tr.AddNewlyCreatedDBObject(br, true);

                if (def.HasAttributeDefinitions)
                {
                    foreach (ObjectId id in def)
                    {
                        if (!(tr.GetObject(id, OpenMode.ForRead) is AttributeDefinition ad) || ad.Constant) continue;
                        var ar = new AttributeReference();
                        ar.SetAttributeFromBlock(ad, br.BlockTransform);
                        ar.TextString = ad.TextString;
                        br.AttributeCollection.AppendAttribute(ar);
                        tr.AddNewlyCreatedDBObject(ar, true);
                    }
                }
                tr.Commit();
            }
            Trace.Log($"已插入 {name} scale={scale} ang={angUcs}");
        }
    }

    // ========================================================================
    //  宿主主题
    // ========================================================================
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

        public static readonly SolidColorBrush Blue = Freeze(0x00, 0x63, 0xB1);
        public static readonly SolidColorBrush Sub = Freeze(0x80, 0x80, 0x80);
        public static readonly SolidColorBrush Red = Freeze(0xD1, 0x34, 0x38);
        public static readonly SolidColorBrush Bg = Freeze(0xFB, 0xFB, 0xFB);
        public static readonly SolidColorBrush Border = Freeze(0xE5, 0xE5, 0xE5);

        private static SolidColorBrush Freeze(byte r, byte g, byte b)
        {
            var x = new SolidColorBrush(Color.FromRgb(r, g, b)); x.Freeze(); return x;
        }

        public static TextBlock Label(string t, double w = double.NaN)
        {
            var tb = new TextBlock { Text = t, Foreground = Sub, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            if (!double.IsNaN(w)) tb.Width = w;
            return tb;
        }

        public static Button MakeButton(FrameworkElement host, string text, double width, bool primary = false)
        {
            var b = new Button
            {
                Content = text, Width = width, Height = 28, FocusVisualStyle = null,
                Margin = new Thickness(6, 0, 0, 0)
            };
            ApplyStyle(host, b, primary ? "BlueButtonStyle" : "NormalButtonStyle");
            if (b.Style == null)
            {
                b.Background = primary ? Blue : Bg;
                b.Foreground = primary ? Brushes.White : Brushes.Black;
                b.BorderBrush = primary ? Blue : Border;
            }
            return b;
        }
    }

    // ========================================================================
    //  命令内设置小窗（块名可编辑下拉 + 比例）
    // ========================================================================
    public class BlockSettingsWindow : Window
    {
        private readonly ComboBox _block;
        private readonly TextBox _scale;
        private readonly TextBlock _msg;
        public string ResultBlock { get; private set; }
        public double ResultScale { get; private set; }

        public BlockSettingsWindow(ExtensionSettings s, IList<string> names)
        {
            // 统一主题：自包含主题包（B 打底）+ 宿主字典（A 增强）
            global::DuotabUi.UiKit.MergeTheme(this);
            Title = "插入块 - 设置";
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            SizeToContent = SizeToContent.WidthAndHeight;
            ResizeMode = ResizeMode.NoResize;
            WindowStyle = WindowStyle.ToolWindow;
            ShowInTaskbar = false;
            Background = Brushes.White;
            DuotabTheme.Merge(this);
            Dispatcher.UnhandledException += (o, e) => { Trace.Log("设置窗异常", e.Exception); e.Handled = true; };

            var root = new StackPanel { Margin = new Thickness(14) };

            var r1 = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            r1.Children.Add(DuotabTheme.Label("块名", 44));
            _block = new ComboBox { Width = 200, Height = 28, IsEditable = true, VerticalContentAlignment = VerticalAlignment.Center };
            var items = new List<string>(names ?? new List<string>());
            if (!items.Contains("_ArchTick", StringComparer.OrdinalIgnoreCase)) items.Insert(0, "_ArchTick");
            foreach (var n in items) _block.Items.Add(n);
            _block.Text = s.BlockName;
            r1.Children.Add(_block);
            root.Children.Add(r1);

            var r2 = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            r2.Children.Add(DuotabTheme.Label("比例", 44));
            _scale = new TextBox { Width = 200, Height = 28, Text = ExtensionSettings.NumStr(s.Scale), VerticalContentAlignment = VerticalAlignment.Center };
            DuotabTheme.ApplyStyle(this, _scale, "NormalTextBox");
            r2.Children.Add(_scale);
            root.Children.Add(r2);

            _msg = new TextBlock { Foreground = DuotabTheme.Red, Margin = new Thickness(0, 0, 0, 6) };
            root.Children.Add(_msg);

            var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var ok = DuotabTheme.MakeButton(this, "确定", 72, true); ok.IsDefault = true;
            var cancel = DuotabTheme.MakeButton(this, "取消", 72); cancel.IsCancel = true;
            ok.Click += (o, e) => OnOk();
            btns.Children.Add(ok); btns.Children.Add(cancel);
            root.Children.Add(btns);

            Content = root;
            Loaded += (o, e) => { _block.Focus(); };
        }

        private void OnOk()
        {
            string b = (_block.Text ?? "").Trim();
            if (b.Length == 0) { _msg.Text = "块名不能为空"; return; }
            if (!ExtensionSettings.TryParseScale(_scale.Text, out double v)) { _msg.Text = "比例须为正数"; return; }
            ResultBlock = b; ResultScale = v;
            DialogResult = true;
        }
    }

    // ========================================================================
    //  Duotab 扩展管理设置页：别名 + 默认块名/比例
    // ========================================================================
    public class SettingsView : UserControl
    {
        private readonly InsertBlocksClass _ext;
        private TextBox _alias, _block, _scale;
        private readonly TextBlock _fb = new TextBlock { Margin = new Thickness(0, 4, 0, 0) };

        public SettingsView(InsertBlocksClass ext)
        {
            // 统一主题：自包含主题包（B 打底）+ 宿主字典（A 增强）
            global::DuotabUi.UiKit.MergeTheme(this);
            _ext = ext;
            try
            {
                DuotabTheme.Merge(this);
                var s = ext.GetSettings();
                var root = new StackPanel { Margin = new Thickness(4) };
                root.Children.Add(Row("快捷命令：", _alias = Box(s.CommandAlias, 120)));
                root.Children.Add(Row("块名：", _block = Box(s.BlockName, 160)));
                root.Children.Add(Row("比例：", _scale = Box(ExtensionSettings.NumStr(s.Scale), 120)));
                var apply = DuotabTheme.MakeButton(this, "应用", 64);
                apply.HorizontalAlignment = HorizontalAlignment.Left;
                apply.Margin = new Thickness(72, 4, 0, 0);
                apply.Click += (o, e) => Apply();
                root.Children.Add(apply);
                root.Children.Add(_fb);
                Content = root;
            }
            catch (Exception ex) { Trace.Log("SettingsView 异常", ex); }
        }

        private TextBox Box(string t, double w)
        {
            var b = new TextBox { Width = w, Height = 28, Text = t ?? "", VerticalContentAlignment = VerticalAlignment.Center };
            DuotabTheme.ApplyStyle(this, b, "NormalTextBox");
            return b;
        }

        private static StackPanel Row(string label, UIElement c)
        {
            var r = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            r.Children.Add(DuotabTheme.Label(label, 72));
            r.Children.Add(c);
            return r;
        }

        private void Apply()
        {
            try
            {
                if (!ExtensionSettings.TryParseScale(_scale.Text, out double v))
                { _fb.Foreground = DuotabTheme.Red; _fb.Text = "比例须为正数"; return; }
                string a = _ext.ApplySettings(_alias.Text, _block.Text, v);
                _alias.Text = a;
                _fb.Foreground = DuotabTheme.Blue;
                _fb.Text = $"已生效：命令 {InsertBlocksClass.MainCommand}" + (a != InsertBlocksClass.MainCommand ? $" / {a}" : "") + "。";
            }
            catch (Exception ex) { _fb.Foreground = DuotabTheme.Red; _fb.Text = "应用失败：" + ex.Message; }
        }
    }

    // ========================================================================
    //  图标：方块 + 插入箭头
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
            var bounds = new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 24, 24)));
            bounds.Freeze(); g.Children.Add(bounds);
            Add(g, "M9,3 L21,3 L21,15 L9,15 Z", "#4A90D9");
            Add(g, "M12,6 L18,6 L18,12 L12,12 Z", "#BFDDF7");
            Add(g, "M2,21 L9,14 L7,12 L13,11 L12,17 L10,15 L3,22 Z", "#FFC53D");
            g.Freeze(); _group = g;
            var img = new DrawingImage(g); img.Freeze(); _image = img;
        }

        private static void Add(DrawingGroup g, string data, string color)
        {
            var geo = Geometry.Parse(data); geo.Freeze();
            var br = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)); br.Freeze();
            var d = new GeometryDrawing { Geometry = geo, Brush = br, Pen = new Pen(Brushes.DimGray, 0.8) };
            d.Freeze(); g.Children.Add(d);
        }
    }
}
