// ============================================================================
//  TextEditExt —— 文本编辑 v1.0（仿探索者 DHBJ）
//  · 自动识别单行文字(DBText/属性)与多行文字(MText)，单行时禁用多行专有功能
//  · 块内文字：GetNestedEntity 拾取块定义内文字 / 块属性，直接编辑
//  · 常用符号可自定义（%LOCALAPPDATA%\TextEditExt\symbols.json）
//  · 若已加载 常用词库(WordLibExt) 插件，「词库」按钮联动其词库目录
//  命令（"Duotab" 组，CommandFlags 0）：TXBJ（可在设置页修改）
// ============================================================================
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Internal;
using Autodesk.AutoCAD.Runtime;
using Duotab.Class;
using Duotab.DocumentTab;
using Duotab.FucPackage;
using Duotab.ViewModel;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;
using Exception = System.Exception;
using WpfWindow = System.Windows.Window;
using Doc = System.Windows.Documents;
using Shp = System.Windows.Shapes;

namespace TextEditExt
{
    internal static class Trace
    {
        private static readonly string P = Path.Combine(Path.GetTempPath(), "TextEditExt_trace.log");
        public static void Log(string msg, Exception ex = null)
        {
            try { File.AppendAllText(P, $"{DateTime.Now:HH:mm:ss.fff}  {msg}" + (ex != null ? "\r\n    " + ex : "") + "\r\n", Encoding.UTF8); } catch { }
        }
    }

    internal static class Store
    {
        public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TextEditExt");
        public static T Load<T>(string name, Func<T> def) where T : class
        {
            try
            {
                var p = Path.Combine(Dir, name);
                if (File.Exists(p)) using (var fs = File.OpenRead(p)) return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(fs) ?? def();
            }
            catch (Exception ex) { Trace.Log("Load " + name, ex); }
            return def();
        }
        public static void Save<T>(string name, T obj)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                using (var fs = File.Create(Path.Combine(Dir, name))) new DataContractJsonSerializer(typeof(T)).WriteObject(fs, obj);
            }
            catch (Exception ex) { Trace.Log("Save " + name, ex); }
        }
    }

    [DataContract]
    public class EditSettings
    {
        [DataMember] public string Cmd { get; set; } = "TXBJ";
        [DataMember] public double EditorFont { get; set; } = 22;
        [DataMember] public bool SkipFontCheck { get; set; }
        [DataMember] public bool NewMText { get; set; } = true;
        [DataMember] public double NewHeight { get; set; } = 300;
        [DataMember] public int ViewMode { get; set; } = 2; // 0编辑 1预览 2分栏
    }

    /// <summary>自定义符号：Text 用于单行文字，MText 用于多行文字（空=同 Text）。</summary>
    [DataContract]
    public class Sym
    {
        [DataMember] public string Label { get; set; }
        [DataMember] public string Text { get; set; }
        [DataMember] public string MText { get; set; }
        [DataMember] public int Row { get; set; }
        public string CodeFor(bool mtext) => mtext && !string.IsNullOrEmpty(MText) ? MText : Text;

        public static List<Sym> Defaults()
        {
            var l = new List<Sym>();
            void A(int row, string label, string t, string m = null) => l.Add(new Sym { Row = row, Label = label, Text = t, MText = m ?? "" });
            A(0, "±", "%%p"); A(0, "℃", "%%dC", "\\U+2103"); A(0, "Ø", "%%c"); A(0, "°", "%%d");
            A(0, "‰", "\\U+2030"); A(0, "∇", "\\U+2207"); A(0, "≈", "\\U+2248"); A(0, "≠", "\\U+2260");
            A(0, "≤", "\\U+2264"); A(0, "≥", "\\U+2265"); A(0, "×", "\\U+00D7"); A(0, "²", "\\U+00B2"); A(0, "³", "\\U+00B3");
            // 钢筋符号：TSZRein 字体（插件内置），多行文字用 \f 切换字体
            A(1, "\uE530", "\uE530", "{\\fTSZRein|b0|i0|c0;\uE530}");
            A(1, "\uE531", "\uE531", "{\\fTSZRein|b0|i0|c0;\uE531}");
            A(1, "\uE532", "\uE532", "{\\fTSZRein|b0|i0|c0;\uE532}");
            A(1, "\uE533", "\uE533", "{\\fTSZRein|b0|i0|c0;\uE533}");
            A(1, "\uE534", "\uE534", "{\\fTSZRein|b0|i0|c0;\uE534}");
            A(1, "\uE535", "\uE535", "{\\fTSZRein|b0|i0|c0;\uE535}");
            A(1, "\uE536", "\uE536", "{\\fTSZRein|b0|i0|c0;\uE536}");
            A(1, "\uE539", "\uE539", "{\\fTSZRein|b0|i0|c0;\uE539}");
            A(1, "\uE537", "\uE537", "{\\fTSZRein|b0|i0|c0;\uE537}");
            A(1, "\uE538", "\uE538", "{\\fTSZRein|b0|i0|c0;\uE538}");
            A(1, "\uE53A", "\uE53A", "{\\fTSZRein|b0|i0|c0;\uE53A}");
            A(1, "\uE53B", "\uE53B", "{\\fTSZRein|b0|i0|c0;\uE53B}");
            A(1, "\uE53C", "\uE53C", "{\\fTSZRein|b0|i0|c0;\uE53C}");
            string[] rom = { "Ⅰ", "Ⅱ", "Ⅲ", "Ⅳ", "Ⅴ", "Ⅵ", "Ⅶ", "Ⅷ", "Ⅸ", "Ⅹ" };
            for (int i = 0; i < rom.Length; i++) A(1, rom[i], "\\U+" + (0x2160 + i).ToString("X4"));
            return l;
        }
    }

    // ========================================================================
    public class TextEditClass : IDTExtension, INotifyPropertyChanged
    {
        private static int _live;
        private static TextEditClass _current;
        private static void ShowCmd() => _current?.Run();
        internal const string DefaultCommand = "TXBJ";
        internal static EditSettings Settings = Store.Load("settings.json", () => new EditSettings());
        internal static List<Sym> Symbols = MigrateSyms(Store.Load("symbols.json", Sym.Defaults));
        private static List<Sym> MigrateSyms(List<Sym> l)
        {
            if (l == null) return Sym.Defaults();
            if (!l.Any(x => Regex.IsMatch(x.Text ?? "", "^%%13[0-4]$"))) return l;
            int at = l.FindIndex(x => Regex.IsMatch(x.Text ?? "", "^%%13[0-4]$"));
            l.RemoveAll(x => Regex.IsMatch(x.Text ?? "", "^%%13[0-4]$"));
            var add = Sym.Defaults().Where(x => RebarFont.Has(x.Text)).ToList();
            l.InsertRange(Math.Min(at, l.Count), add);
            try { Store.Save("symbols.json", l); } catch { }
            return l;
        }
        private static string _regCmd;
        internal static string ShowCommand => Norm(Settings?.Cmd) ?? DefaultCommand;

        internal static string Norm(string c)
        {
            c = (c ?? "").Trim().ToUpperInvariant();
            if (c.Length == 0 || c.Length > 32 || !c.All(ch => char.IsLetterOrDigit(ch) || ch == '_' || ch == '-')) return null;
            return c;
        }

        internal static string ChangeCommand(string input)
        {
            var n = Norm(input);
            if (n == null) return "命令名无效。";
            if (n == _regCmd) return null;
            try { if (Utils.IsCommandDefined(n)) return "已存在同名命令 " + n + "，未修改。"; } catch { }
            try
            {
                if (_regCmd != null) { try { Utils.RemoveCommand("Duotab", _regCmd); } catch { } }
                Utils.AddCommand("Duotab", n, n, (CommandFlags)0, new CommandCallback(ShowCmd));
                _regCmd = n; Settings.Cmd = n; Store.Save("settings.json", Settings);
                return null;
            }
            catch (Exception ex) { Trace.Log("ChangeCommand", ex); return "注册失败：" + ex.Message; }
        }

        public TextEditClass()
        {
            _live++; _current = this;
            Trace.Log("=========== 新实例 ctor ===========");
            try
            {
                if (DocumentTab.DocWindow != null) DocumentTab.DocWindow.Dispatcher.Invoke(Initial); else Initial();
            }
            catch (Exception ex) { Trace.Log("ctor", ex); }
        }

        private void Initial()
        {
            try
            {
                _regCmd = ShowCommand;
                Utils.AddCommand("Duotab", _regCmd, _regCmd, (CommandFlags)0, new CommandCallback(ShowCmd));
            }
            catch (Exception ex) { Trace.Log("Initial", ex); }
            try { RebarFont.CheckOnLoad(); } catch (Exception ex) { Trace.Log("FontCheck", ex); }
        }

        public void Dispose()
        {
            _live--;
            if (_live <= 0)
            {
                try { if (_regCmd != null) Utils.RemoveCommand("Duotab", _regCmd); } catch { }
                _regCmd = null; _current = null;
            }
        }

        // ---------------- 命令：拾取 → 模态编辑 → 回写 ----------------
        private void Run()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            var ed = doc.Editor; var db = doc.Database;
            try
            {
                ObjectId id = ObjectId.Null; bool nested = false;
                var imp = ed.SelectImplied();
                if (imp.Status == PromptStatus.OK && imp.Value.Count == 1) id = imp.Value[0].ObjectId;
                if (id.IsNull)
                {
                    var o = new PromptNestedEntityOptions("\n选择要编辑的文字（可选块内文字/属性）<空格=新建文字>：") { AllowNone = true };
                    var r = ed.GetNestedEntity(o);
                    if (r.Status == PromptStatus.None) { InsertNew(doc); return; }
                    if (r.Status != PromptStatus.OK) return;
                    id = r.ObjectId; nested = r.GetContainers().Length > 0;
                }

                var data = new TextData();
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var ent = tr.GetObject(id, OpenMode.ForRead);
                    if (ent is MText mt)
                    {
                        data.IsMText = true;
                        data.Text = mt.Contents.Replace("\\P", "\r\n");
                        data.Height = mt.TextHeight; data.LineSpace = mt.LineSpacingFactor;
                        data.Chars = mt.Width > 1e-9 && mt.TextHeight > 1e-9 ? (int)Math.Round(mt.Width / mt.TextHeight) : 0;
                        int a = (int)mt.Attachment; data.Align = (a - 1) % 3;
                        data.StyleId = mt.TextStyleId;
                    }
                    else if (ent is DBText dt)
                    {
                        data.Text = dt.TextString; data.Height = dt.Height; data.WidthFactor = dt.WidthFactor; data.StyleId = dt.TextStyleId;
                        data.Kind = ent is AttributeReference ? "块属性" : ent is AttributeDefinition ? "属性定义" : "单行文字";
                    }
                    else { ed.WriteMessage("\n所选对象不是文字。"); return; }
                    if (data.IsMText) data.Kind = "多行文字";
                    if (nested && !(ent is AttributeReference)) data.Kind += "（块内）";
                    var tst = (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForRead);
                    foreach (ObjectId sid in tst)
                    {
                        var s = (TextStyleTableRecord)tr.GetObject(sid, OpenMode.ForRead);
                        if (string.IsNullOrEmpty(s.Name) || s.IsShapeFile) continue;
                        data.Styles.Add(s.Name);
                        if (sid == data.StyleId) data.Style = s.Name;
                    }
                    tr.Commit();
                }

                var win = new TextEditWindow(data);
                if (AcApp.ShowModalWindow(win) != true) return;

                using (doc.LockDocument())
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var ent = tr.GetObject(id, OpenMode.ForWrite, false, true);
                    var tst = (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForRead);
                    ObjectId sty = data.Style != null && tst.Has(data.Style) ? tst[data.Style] : ObjectId.Null;
                    if (ent is MText mt)
                    {
                        mt.Contents = data.Text.Replace("\r\n", "\\P").Replace("\n", "\\P");
                        mt.Contents = CleanOverrides(mt.Contents, data);
                        if (data.Height > 0) mt.TextHeight = data.Height;
                        if (data.LineSpace > 0) mt.LineSpacingFactor = Math.Max(0.25, Math.Min(4, data.LineSpace));
                        if (data.Chars > 0) mt.Width = data.Chars * mt.TextHeight;
                        int row = ((int)mt.Attachment - 1) / 3;
                        mt.Attachment = (AttachmentPoint)(row * 3 + data.Align + 1);
                        if (!sty.IsNull) mt.TextStyleId = sty;
                    }
                    else if (ent is DBText dt)
                    {
                        dt.TextString = data.Text.Replace("\r", "").Replace("\n", " ");
                        if (data.Height > 0) dt.Height = data.Height;
                        if (data.WidthFactor > 0) dt.WidthFactor = data.WidthFactor;
                        if (!sty.IsNull) dt.TextStyleId = sty;
                        if (dt is AttributeReference ar && ar.IsMTextAttribute) ar.UpdateMTextAttribute();
                    }
                    tr.Commit();
                }
                if (nested) ed.Regen();
                ed.WriteMessage("\n文字已更新。");
            }
            catch (Exception ex)
            {
                Trace.Log("Run", ex);
                try { ed.WriteMessage("\n文本编辑失败：" + ex.Message); } catch { }
            }
        }

        /// <summary>修改字高/样式/对齐后，去掉文字内会覆盖它们的内联代码，否则修改看不到效果。</summary>
        internal static string CleanOverrides(string c, TextData d)
        {
            if (string.IsNullOrEmpty(c)) return c;
            if (d.HChanged) c = Regex.Replace(c, @"\\H[0-9.]+;", "");                       // 绝对字高（保留 \H1.25x; 相对）
            if (d.SChanged) c = Regex.Replace(c, @"\\[Ff](?!TSZRein)[^;]*;", "");           // 字体（保留钢筋字体）
            if (d.AChanged) c = Regex.Replace(c, @"\\p[^;]*q[lcrjd][^;]*;", "");             // 段落对齐
            return c;
        }

        internal static void LoadStyles(Transaction tr, Database db, TextData data)
        {
            var tst = (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForRead);
            foreach (ObjectId sid in tst)
            {
                var st = (TextStyleTableRecord)tr.GetObject(sid, OpenMode.ForRead);
                if (string.IsNullOrEmpty(st.Name) || st.IsShapeFile) continue;
                data.Styles.Add(st.Name);
                if (sid == data.StyleId) data.Style = st.Name;
            }
        }

        // ---------------- 新建文字（选择时直接空格） ----------------
        private void InsertNew(Autodesk.AutoCAD.ApplicationServices.Document doc)
        {
            var ed = doc.Editor; var db = doc.Database;
            try
            {
                var data = new TextData { IsNew = true, IsMText = Settings.NewMText, Text = "", Height = Settings.NewHeight > 0 ? Settings.NewHeight : 300, StyleId = db.Textstyle };
                using (var tr = db.TransactionManager.StartTransaction()) { LoadStyles(tr, db, data); tr.Commit(); }
                while (true)
                {
                    data.Kind = data.IsMText ? "新建多行文字" : "新建单行文字";
                    var win = new TextEditWindow(data);
                    bool ok = AcApp.ShowModalWindow(win) == true;
                    if (win.SwitchType) { data.IsMText = !data.IsMText; continue; }
                    if (!ok || string.IsNullOrWhiteSpace(data.Text)) return;
                    break;
                }
                bool mtext = data.IsMText;
                Settings.NewMText = mtext; Settings.NewHeight = data.Height; Store.Save("settings.json", Settings);
                var pr = ed.GetPoint("\n指定插入点：");
                if (pr.Status != PromptStatus.OK) return;

                var pt = pr.Value.TransformBy(ed.CurrentUserCoordinateSystem);
                using (doc.LockDocument())
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var tst = (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForRead);
                    ObjectId sty = data.Style != null && tst.Has(data.Style) ? tst[data.Style] : db.Textstyle;
                    var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                    Entity ent;
                    if (mtext)
                    {
                        var mt = new MText(); mt.SetDatabaseDefaults(db);
                        mt.Location = pt; mt.TextStyleId = sty; mt.TextHeight = data.Height;
                        mt.Attachment = (AttachmentPoint)(Math.Max(0, Math.Min(2, data.Align)) + 1);
                        mt.Contents = data.Text.Replace("\r\n", "\\P").Replace("\n", "\\P");
                        if (data.LineSpace > 0) mt.LineSpacingFactor = Math.Max(0.25, Math.Min(4, data.LineSpace));
                        mt.Width = data.Chars > 0 ? data.Chars * data.Height : 0;
                        ent = mt;
                    }
                    else
                    {
                        var dt = new DBText(); dt.SetDatabaseDefaults(db);
                        dt.Position = pt; dt.TextStyleId = sty; dt.Height = data.Height;
                        dt.WidthFactor = data.WidthFactor > 0 ? data.WidthFactor : 1;
                        dt.TextString = data.Text.Replace("\r", "").Replace("\n", " ");
                        ent = dt;
                    }
                    space.AppendEntity(ent); tr.AddNewlyCreatedDBObject(ent, true);
                    tr.Commit();
                }
                ed.WriteMessage("\n已插入" + (mtext ? "多行" : "单行") + "文字。");
            }
            catch (Exception ex)
            {
                Trace.Log("InsertNew", ex);
                try { ed.WriteMessage("\n新建文字失败：" + ex.Message); } catch { }
            }
        }

        // ---------------- IDTExtension 元数据 ----------------
        public string Guid => "3C9B5E21-7A4D-4E8F-9B62-1D0A8F4C7E35";
        public Version LimitedVersion => new Version("4.0.0.0");
        public Version Version => new Version("1.0.0.0");
        public string Name => "文本编辑";
        public string Description => "仿探索者 DHBJ：单行/多行文字自动识别、块内文字编辑、自定义符号、联动常用词库";
        public string Author => "OranceTools";
        public string Copyright => "Ⓒ2026";
        public string Url => "";
        public System.Windows.Controls.UserControl HeaderView => EditHeaderView.Create(this);
        public System.Windows.Controls.UserControl SettingView => new EditSettingsView();
        public RelayCommand Command => new RelayCommand((Action)delegate { try { Class.CommandClick.SendCommand(ShowCommand, true); } catch { } });
        public ImageSource Icon => EditIcon.Create();
        public DrawingGroup IconDrawing => EditIcon.Drawing;
        public string IconText { get; set; } = "编";
        public string DxtFilePath { get; set; }
        public string Date { get; set; } = "2026/11/27";
        public bool IsEnabled { get; set; } = true;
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

    internal class TextData
    {
        public bool IsMText; public string Kind = "";
        public string Text = ""; public double Height, WidthFactor = 1, LineSpace = 1; public int Chars, Align; public bool HChanged, SChanged, AChanged, IsNew;
        public ObjectId StyleId; public string Style; public List<string> Styles = new List<string>();
    }

    // ========================================================================
    internal static class Theme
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
            try { if (host.TryFindResource(key) is System.Windows.Style s && s.TargetType.IsInstanceOfType(el)) el.Style = s; } catch { }
        }
        public static Button Btn(FrameworkElement host, string text, RoutedEventHandler h, double minW = 0)
        {
            var b = new Button { Content = text, Height = 28, Margin = new Thickness(0, 0, 4, 4), Padding = new Thickness(8, 0, 8, 0) };
            if (minW > 0) b.MinWidth = minW;
            Style(host, b, "NormalButtonStyle");
            if (h != null) b.Click += h;
            return b;
        }
        public static TextBox Box(FrameworkElement host, string text, double w)
        {
            var t = new TextBox { Text = text, Width = w, Height = 24, VerticalContentAlignment = VerticalAlignment.Center };
            Style(host, t, "NormalTextBox"); return t;
        }
    }

    // ========================================================================
    //  常用词库联动（WordLibExt）
    // ========================================================================
    internal static class WordLink
    {
        public static bool Available =>
            AppDomain.CurrentDomain.GetAssemblies().Any(a => { try { return a.GetName().Name == "WordLibExt"; } catch { return false; } });

        public static string Root
        {
            get
            {
                try
                {
                    var p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WordLibExt", "settings.json");
                    if (File.Exists(p))
                    {
                        var m = Regex.Match(File.ReadAllText(p, Encoding.UTF8), "\"Root\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
                        if (m.Success) return Regex.Unescape(m.Groups[1].Value.Replace("\\/", "/"));
                    }
                }
                catch (Exception ex) { Trace.Log("WordLink.Root", ex); }
                return @"C:\贱人工具箱5.8\常用词库";
            }
        }

        public static List<string> Load(string file)
        {
            try
            {
                var b = File.ReadAllBytes(file);
                Encoding e;
                try { new UTF8Encoding(false, true).GetString(b); e = new UTF8Encoding(false); }
                catch { e = Encoding.GetEncoding(936); }
                return e.GetString(b).TrimStart('\uFEFF').Split(new[] { "\r\n", "\n" }, StringSplitOptions.None).Where(x => x.Trim().Length > 0).ToList();
            }
            catch { return new List<string>(); }
        }
    }

    internal class WordPickWindow : WpfWindow
    {
        public string Result;
        private readonly ListBox _cats = new ListBox { Width = 150, Margin = new Thickness(0, 0, 8, 0) };
        private readonly ListBox _words = new ListBox { FontSize = 14 };
        private readonly TextBox _q;
        private readonly Dictionary<string, List<string>> _all = new Dictionary<string, List<string>>();

        public WordPickWindow(WpfWindow owner)
        {
            // 统一主题：自包含主题包（B 打底）+ 宿主字典（A 增强）
            global::DuotabUi.UiKit.MergeTheme(this);
            Owner = owner; Title = "常用词库"; Width = 620; Height = 460; ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Theme.Merge(this);
            var root = new DockPanel { Margin = new Thickness(10) }; Content = root;
            var top = new DockPanel { Margin = new Thickness(0, 0, 0, 6) }; DockPanel.SetDock(top, Dock.Top);
            var lbl = new TextBlock { Text = "搜索(全部分类)：", VerticalAlignment = VerticalAlignment.Center }; DockPanel.SetDock(lbl, Dock.Left); top.Children.Add(lbl);
            _q = Theme.Box(this, "", double.NaN); top.Children.Add(_q); root.Children.Add(top);
            var bot = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0) };
            DockPanel.SetDock(bot, Dock.Bottom);
            bot.Children.Add(Theme.Btn(this, "插入", (s, e) => Pick(), 72));
            bot.Children.Add(Theme.Btn(this, "取消", (s, e) => Close(), 72));
            root.Children.Add(bot);
            DockPanel.SetDock(_cats, Dock.Left); root.Children.Add(_cats); root.Children.Add(_words);

            var dir = WordLink.Root;
            if (Directory.Exists(dir))
                foreach (var f in Directory.GetFiles(dir, "*.txt").OrderBy(x => x, StringComparer.CurrentCulture))
                    _all[Path.GetFileNameWithoutExtension(f)] = WordLink.Load(f);
            _cats.ItemsSource = _all.Keys.ToList();
            _cats.SelectionChanged += (s, e) => Refresh();
            _q.TextChanged += (s, e) => Refresh();
            _q.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter && _words.Items.Count > 0) { if (_words.SelectedIndex < 0) _words.SelectedIndex = 0; Pick(); e.Handled = true; }
                else if (e.Key == Key.Down && _words.Items.Count > 0) { _words.SelectedIndex = 0; (_words.ItemContainerGenerator.ContainerFromIndex(0) as UIElement)?.Focus(); e.Handled = true; }
            };
            _words.MouseDoubleClick += (s, e) => Pick();
            _words.KeyDown += (s, e) => { if (e.Key == Key.Enter) Pick(); };
            PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) Close(); };
            Loaded += (s, e) => { if (_all.Count > 0) _cats.SelectedIndex = 0; else Title = "常用词库（目录不存在：" + dir + "）"; _q.Focus(); };
        }

        private void Refresh()
        {
            var keys = (_q.Text ?? "").Split(new[] { ' ', '\u3000' }, StringSplitOptions.RemoveEmptyEntries);
            IEnumerable<string> src;
            if (keys.Length > 0) src = _all.SelectMany(kv => kv.Value).Where(w => keys.All(k => w.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0)).Distinct();
            else src = _cats.SelectedItem is string c && _all.TryGetValue(c, out var l) ? l : Enumerable.Empty<string>();
            _words.ItemsSource = src.ToList();
        }

        private void Pick() { if (_words.SelectedItem is string w) { Result = w; DialogResult = true; } }
    }

    // ========================================================================
    //  主编辑窗口
    // ========================================================================
    internal static class Rebar
    {
        public static int Grade(string code)
        {
            var m = Regex.Match((code ?? "").Trim(), "^%%(13[0-4])$");
            return m.Success ? int.Parse(m.Groups[1].Value) - 130 : -1;
        }
        // 130 HPB300 Φ；131 HRB335 Φ+底横；132 HRB400 Φ+中横；133 HRB500 Φ+中横+底横；134 冷轧带肋 Φ^R
        public static FrameworkElement Glyph(int g, double em, Brush br)
        {
            double w = em * 0.72, h = em;
            var c = new Canvas { Width = w, Height = h };
            double cx = w / 2, cy = h * 0.52, rx = w * 0.34, ry = h * 0.30, t = Math.Max(1, em / 13);
            double top = h * 0.08, bot = h * 0.96, sf = w * 0.14;
            void L(double x1, double y1, double x2, double y2) =>
                c.Children.Add(new Shp.Path { Data = new LineGeometry(new Point(x1, y1), new Point(x2, y2)), Stroke = br, StrokeThickness = t });
            c.Children.Add(new Shp.Path { Data = new EllipseGeometry(new Point(cx, cy), rx, ry), Stroke = br, StrokeThickness = t });
            L(cx, top, cx, bot);
            L(cx - sf, top, cx + sf, top);                       // 顶部衬线
            if (g == 1 || g == 3) L(cx - rx * 1.05, bot, cx + rx * 1.05, bot);   // 底横（宽）
            else L(cx - sf, bot, cx + sf, bot);                  // 底部衬线
            if (g == 2 || g == 3) L(cx - rx, cy, cx + rx, cy);   // 中横
            if (g == 4)
                c.Children.Add(new TextBlock { Text = "R", FontSize = em * 0.40, Foreground = br, Margin = new Thickness(w * 0.80, -em * 0.08, 0, 0) });
            return new Border { Child = c, Width = g == 4 ? w * 1.25 : w, Margin = new Thickness(0, 0, em * 0.08, 0), Background = Brushes.Transparent };
        }
    }

    internal static class RebarFont
    {
        private static FontFamily _f, _ed;
        public static bool Has(string t) => !string.IsNullOrEmpty(t) && t.Any(c => c >= '\uE530' && c <= '\uE558');
        internal static string Dir()
        {
            // .dtx 由宿主从字节加载，Assembly.Location 为空 → 释放到 %APPDATA%
            string loc = null; try { loc = typeof(RebarFont).Assembly.Location; } catch { }
            var baseDir = !string.IsNullOrEmpty(loc) ? System.IO.Path.GetDirectoryName(loc) : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OranceTools", "TextEdit");
            var dir = System.IO.Path.Combine(baseDir ?? System.IO.Path.GetTempPath(), "fonts");
            var f = System.IO.Path.Combine(dir, "TSZRein.ttf");
            try
            {
                if (!System.IO.File.Exists(f))
                {
                    System.IO.Directory.CreateDirectory(dir);
                    using (var rs = typeof(RebarFont).Assembly.GetManifestResourceStream("TextEditExt.TSZRein.ttf"))
                    using (var fs = System.IO.File.Create(f)) rs.CopyTo(fs);
                }
            }
            catch (Exception ex) { Trace.Log("RebarFont", ex); dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Fonts"); }
            return dir.Replace('\\', '/') + "/";
        }
        [System.Runtime.InteropServices.DllImport("gdi32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern int AddFontResource(string file);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr res);

        /// <summary>系统（本机或当前用户）是否已安装 TSZRein。</summary>
        public static bool Installed()
        {
            try
            {
                var win = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Fonts", "TSZRein.ttf");
                var usr = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Windows", "Fonts", "TSZRein.ttf");
                if (System.IO.File.Exists(win) || System.IO.File.Exists(usr)) return true;
                foreach (var ff in Fonts.SystemFontFamilies)
                    if (ff.Source.Equals("TSZRein", StringComparison.OrdinalIgnoreCase)) return true;
            }
            catch (Exception ex) { Trace.Log("FontCheck", ex); return true; }
            return false;
        }

        /// <summary>为当前用户安装字体（无需管理员权限，Win10 1809+）。</summary>
        public static string Install()
        {
            try
            {
                var src = System.IO.Path.Combine(Dir(), "TSZRein.ttf");
                var dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Windows", "Fonts");
                System.IO.Directory.CreateDirectory(dir);
                var dst = System.IO.Path.Combine(dir, "TSZRein.ttf");
                System.IO.File.Copy(src, dst, true);
                using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows NT\CurrentVersion\Fonts"))
                    k.SetValue("TSZRein (TrueType)", dst);
                AddFontResource(dst);
                SendMessageTimeout((IntPtr)0xFFFF, 0x001D, IntPtr.Zero, IntPtr.Zero, 2, 1000, out _);
                return null;
            }
            catch (Exception ex) { Trace.Log("FontInstall", ex); return ex.Message; }
        }

        public static void CheckOnLoad()
        {
            if (TextEditClass.Settings.SkipFontCheck || Installed()) return;
            var r = MessageBox.Show("未检测到钢筋符号字体 TSZRein。\n不安装的话，图纸中的钢筋符号会显示为方框。\n\n是否现在为当前用户安装？\n（选「否」本次跳过，选「取消」以后不再提示）",
                "文本编辑 — 字体检查", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (r == MessageBoxResult.Yes)
            {
                var err = Install();
                MessageBox.Show(err == null ? "TSZRein 已安装。已打开的图纸可能需要执行 REGEN 或重开 AutoCAD 才能显示。" : "安装失败：" + err + "\n可手动将插件目录 fonts\\TSZRein.ttf 安装到系统。",
                    "文本编辑", MessageBoxButton.OK, err == null ? MessageBoxImage.Information : MessageBoxImage.Warning);
            }
            else if (r == MessageBoxResult.Cancel)
            {
                TextEditClass.Settings.SkipFontCheck = true; Store.Save("settings.json", TextEditClass.Settings);
            }
        }

        public static FontFamily Family => _f ?? (_f = new FontFamily(new Uri("file:///" + Dir()), "./#TSZRein"));
        /// <summary>编辑器字体：钢筋私用区字符走 TSZRein，其余回退宋体。</summary>
        public static FontFamily Editor => _ed ?? (_ed = new FontFamily(new Uri("file:///" + Dir()), "./#TSZRein, SimSun"));
    }

    internal static class Preview
    {
        private class St { public Brush B = Brushes.Black; public double S = 1; public bool U, O, K, Bold, Ital; public FontFamily Fam; public St Clone() => (St)MemberwiseClone(); }
        private static FontFamily FontOf(string name)
        {
            name = (name ?? "").Split(',')[0].Trim();
            if (name.Length == 0) return null;
            if (name.EndsWith(".shx", StringComparison.OrdinalIgnoreCase)) return new FontFamily("SimSun");
            if (name.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".ttc", StringComparison.OrdinalIgnoreCase)) name = System.IO.Path.GetFileNameWithoutExtension(name);
            return new FontFamily(name);
        }
        private static readonly Color[] Aci = { Colors.Black, Colors.Red, Color.FromRgb(0xD4, 0xA0, 0x00), Color.FromRgb(0x00, 0xA0, 0x00), Color.FromRgb(0x00, 0xA0, 0xA0), Colors.Blue, Colors.Magenta, Colors.Black, Colors.Gray, Colors.DarkGray };
        public static Brush AciBrush(int n) => n >= 1 && n <= 9 ? new SolidColorBrush(Aci[n]) : n == 0 || n == 256 ? Brushes.Black : (Brush)Brushes.DimGray;

        public static Doc.FlowDocument Build(string src, bool mtext, double fontSize, double drawH)
        {
            var doc = new Doc.FlowDocument { PagePadding = new Thickness(6), FontFamily = RebarFont.Editor, FontSize = fontSize };
            var para = new Doc.Paragraph { Margin = new Thickness(0) }; doc.Blocks.Add(para);
            var stack = new Stack<St>(); var st = new St(); var sb = new StringBuilder();
            src = (src ?? "").Replace("\r\n", mtext ? "\\P" : " ").Replace("\n", mtext ? "\\P" : " ");
            void Flush()
            {
                if (sb.Length == 0) return;
                var r = new Doc.Run(sb.ToString()) { Foreground = st.B, FontSize = fontSize * st.S, FontWeight = st.Bold ? FontWeights.Bold : FontWeights.Normal, FontStyle = st.Ital ? FontStyles.Italic : FontStyles.Normal };
                if (RebarFont.Has(r.Text)) r.FontFamily = RebarFont.Family; else if (st.Fam != null) r.FontFamily = st.Fam;
                var d = new TextDecorationCollection();
                if (st.U) d.Add(TextDecorations.Underline[0]);
                if (st.O) d.Add(TextDecorations.OverLine[0]);
                if (st.K) d.Add(TextDecorations.Strikethrough[0]);
                if (d.Count > 0) r.TextDecorations = d;
                para.Inlines.Add(r); sb.Clear();
            }
            string Until(ref int i) { int j = src.IndexOf(';', i); if (j < 0) j = src.Length; var v = src.Substring(i, j - i); i = j; return v; }
            void Small(string t, BaselineAlignment a) { if (t.Length > 0) para.Inlines.Add(new Doc.Run(t) { FontSize = fontSize * st.S * 0.6, BaselineAlignment = a, Foreground = st.B }); }

            for (int i = 0; i < src.Length; i++)
            {
                char ch = src[i];
                if (ch == '%' && i + 2 < src.Length && src[i + 1] == '%')
                {
                    char k = char.ToLowerInvariant(src[i + 2]);
                    if (k == 'c') { sb.Append('Ø'); i += 2; continue; }
                    if (k == 'd') { sb.Append('°'); i += 2; continue; }
                    if (k == 'p') { sb.Append('±'); i += 2; continue; }
                    if (k == 'u') { Flush(); st.U = !st.U; i += 2; continue; }
                    if (k == 'o') { Flush(); st.O = !st.O; i += 2; continue; }
                    if (k == '%') { sb.Append('%'); i += 2; continue; }
                    if (char.IsDigit(k))
                    {
                        int j = i + 2; while (j < src.Length && j < i + 5 && char.IsDigit(src[j])) j++;
                        int n = int.Parse(src.Substring(i + 2, j - i - 2)); int g = n - 130;
                        if (g >= 0 && g <= 4) { Flush(); para.Inlines.Add(new Doc.InlineUIContainer(Rebar.Glyph(g, fontSize * st.S, st.B)) { BaselineAlignment = BaselineAlignment.Center }); }
                        else sb.Append((char)n);
                        i = j - 1; continue;
                    }
                }
                if (ch == '\\' && i + 6 < src.Length && src[i + 1] == 'U' && src[i + 2] == '+')
                {
                    try { sb.Append((char)Convert.ToInt32(src.Substring(i + 3, 4), 16)); i += 6; continue; } catch { }
                }
                if (!mtext) { sb.Append(ch); continue; }
                if (ch == '{') { Flush(); stack.Push(st.Clone()); continue; }
                if (ch == '}') { Flush(); if (stack.Count > 0) st = stack.Pop(); continue; }
                if (ch == '\\' && i + 1 < src.Length)
                {
                    char k = src[++i];
                    switch (k)
                    {
                        case 'P': Flush(); para = new Doc.Paragraph { Margin = new Thickness(0) }; doc.Blocks.Add(para); break;
                        case 'L': Flush(); st.U = true; break;
                        case 'l': Flush(); st.U = false; break;
                        case 'O': Flush(); st.O = true; break;
                        case 'o': Flush(); st.O = false; break;
                        case 'K': Flush(); st.K = true; break;
                        case 'k': Flush(); st.K = false; break;
                        case '~': sb.Append('\u00A0'); break;
                        case '\\': case '{': case '}': sb.Append(k); break;
                        case 'H':
                            {
                                i++; var v = Until(ref i); Flush();
                                if (v.EndsWith("x", StringComparison.OrdinalIgnoreCase)) { if (double.TryParse(v.Substring(0, v.Length - 1), out var f) && f > 0) st.S *= f; }
                                else if (double.TryParse(v, out var a) && a > 0 && drawH > 0) st.S = a / drawH;
                                break;
                            }
                        case 'C': { i++; var v = Until(ref i); Flush(); if (int.TryParse(v, out var n)) st.B = AciBrush(n); break; }
                        case 'c':
                            {
                                i++; var v = Until(ref i); Flush();
                                if (int.TryParse(v, out var n)) st.B = new SolidColorBrush(Color.FromRgb((byte)(n & 255), (byte)((n >> 8) & 255), (byte)((n >> 16) & 255)));
                                break;
                            }
                        case 'S':
                            {
                                i++; var v = Until(ref i); Flush();
                                var m = Regex.Match(v, @"^(.*?)([\^/#])(.*)$");
                                if (!m.Success) { sb.Append(v); break; }
                                string up = m.Groups[1].Value, dn = m.Groups[3].Value;
                                if (m.Groups[2].Value == "^") { Small(up, BaselineAlignment.Superscript); Small(dn, BaselineAlignment.Subscript); }
                                else Small(up + "/" + dn, BaselineAlignment.Center);
                                break;
                            }
                        case 'F': case 'f':
                            {
                                i++; var v = Until(ref i); Flush();
                                var parts = v.Split('|');
                                st.Fam = FontOf(parts[0]);
                                st.Bold = parts.Any(x => x == "b1"); st.Ital = parts.Any(x => x == "i1");
                                break;
                            }
                        case 'Q': case 'T': case 'W': case 'A': case 'p':
                            { i++; Until(ref i); break; }
                        default: sb.Append('\\').Append(k); break;
                    }
                    continue;
                }
                sb.Append(ch);
            }
            Flush();
            return doc;
        }
    }

    internal class CodeHighlight : Doc.Adorner
    {
        private readonly TextBox _tb; private readonly bool _mt;
        private static readonly Regex ReM = new Regex(@"\\\\|\\[ACcFfHQTWp][^;]*;|\\S[^;]*;|\\[PLlOoKkNX~]|\\U\+[0-9A-Fa-f]{4}|[{}]|%%(\d{3}|[cdpuoCDPUO%])");
        private static readonly Regex ReT = new Regex(@"\\U\+[0-9A-Fa-f]{4}|%%(\d{3}|[cdpuoCDPUO%])");
        private static readonly Brush Fmt = new SolidColorBrush(Color.FromArgb(70, 0x30, 0x80, 0xFF));
        private static readonly Brush Sym = new SolidColorBrush(Color.FromArgb(80, 0xFF, 0x90, 0x00));
        private static readonly Pen Line = new Pen(new SolidColorBrush(Color.FromArgb(160, 0x30, 0x60, 0xC0)), 1);
        public CodeHighlight(TextBox tb, bool mtext) : base(tb) { _tb = tb; _mt = mtext; IsHitTestVisible = false; }
        protected override void OnRender(DrawingContext dc)
        {
            try
            {
                var t = _tb.Text ?? ""; if (t.Length == 0 || t.Length > 20000) return;
                dc.PushClip(new RectangleGeometry(new Rect(0, 0, _tb.ActualWidth, _tb.ActualHeight)));
                foreach (Match m in (_mt ? ReM : ReT).Matches(t))
                {
                    if (m.Value == "\\\\") continue;
                    var br = m.Value.StartsWith("%%") || m.Value.StartsWith("\\U+") ? Sym : Fmt;
                    Rect cur = Rect.Empty;
                    for (int k = m.Index; k < m.Index + m.Length; k++)
                    {
                        if (t[k] == '\r' || t[k] == '\n') continue;
                        var a = _tb.GetRectFromCharacterIndex(k); var b = _tb.GetRectFromCharacterIndex(k, true);
                        if (a.IsEmpty || b.IsEmpty) continue;
                        var r = new Rect(new Point(a.Left, a.Top), new Point(b.Right, b.Bottom));
                        if (!cur.IsEmpty && Math.Abs(cur.Top - r.Top) < 0.5) cur.Union(r);
                        else { if (!cur.IsEmpty) dc.DrawRectangle(br, null, cur); cur = r; }
                    }
                    if (!cur.IsEmpty) { dc.DrawRectangle(br, null, cur); if (br == Fmt) dc.DrawLine(Line, cur.BottomLeft, cur.BottomRight); }
                }
                dc.Pop();
            }
            catch { }
        }
    }

    internal class TextEditWindow : WpfWindow
    {
        private readonly TextData _d;
        private readonly TextBox _ed = new TextBox();
        private readonly ComboBox _h = new ComboBox { IsEditable = true, Width = 70, Height = 24 };
        private readonly ComboBox _style = new ComboBox { Width = 150, Height = 24 };
        private readonly TextBlock _pos = new TextBlock { Foreground = Brushes.Gray, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 4, 0, 0) };
        private readonly WrapPanel _symBar = new WrapPanel();
        private TextBox _ls, _chars, _wf;
        private readonly RadioButton[] _align = new RadioButton[3];
        private readonly RichTextBox _pv = new RichTextBox { IsReadOnly = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Background = Brushes.White };
        private readonly Grid _grid = new Grid();
        private Button[] _mb;
        private int _mode = -1;
        private CodeHighlight _hl;
        public bool SwitchType;
        private ComboBox _font, _selH;

        public TextEditWindow(TextData d)
        {
            // 统一主题：自包含主题包（B 打底）+ 宿主字典（A 增强）
            global::DuotabUi.UiKit.MergeTheme(this);
            _d = d;
            Title = "文本编辑 — " + d.Kind; Width = 820; Height = d.IsMText ? 440 : 320; MinWidth = 600; MinHeight = 280;
            WindowStartupLocation = WindowStartupLocation.CenterScreen; ShowInTaskbar = false;
            Background = new SolidColorBrush(Color.FromRgb(0xF8, 0xF8, 0xF8));
            Theme.Merge(this);
            Dispatcher.UnhandledException += (s, e) => { Trace.Log("Dispatcher", e.Exception); e.Handled = true; };

            var root = new DockPanel { Margin = new Thickness(8) }; Content = root;

            // ---- 工具栏 1：编辑/格式 ----
            var bar = new WrapPanel(); DockPanel.SetDock(bar, Dock.Top);
            if (d.IsNew)
            {
                var sw = Tool(d.IsMText ? "切换为单行" : "切换为多行", (s, e) =>
                {
                    _d.Text = _ed.Text;
                    if (double.TryParse(_h.Text, out var hh) && hh > 0) _d.Height = hh;
                    SwitchType = true; DialogResult = false;
                }, "切换新建文字的类型（内容保留）");
                sw.FontWeight = FontWeights.Bold; bar.Children.Add(sw); bar.Children.Add(Sep());
            }
            bar.Children.Add(Tool("剪切", (s, e) => _ed.Cut()));
            bar.Children.Add(Tool("复制", (s, e) => _ed.Copy()));
            bar.Children.Add(Tool("粘贴", (s, e) => _ed.Paste()));
            bar.Children.Add(Tool("撤销", (s, e) => _ed.Undo()));
            bar.Children.Add(Sep());
            if (d.IsMText)
            {
                bar.Children.Add(Tool("x²", (s, e) => Wrap("\\S", "^;"), "上标（选中文字）"));
                bar.Children.Add(Tool("x₂", (s, e) => Wrap("\\S^", ";"), "下标（选中文字）"));
                bar.Children.Add(Tool("堆叠", (s, e) => Wrap("\\S", ";"), "堆叠：选中 a^b / a/b / a#b"));
                var bb = Tool("B", (s, e) => Wrap("{\\f宋体|b1|i0|c134;", "}"), "加粗（选中文字，TrueType 字体）"); bb.FontWeight = FontWeights.Bold; bar.Children.Add(bb);
                var bi = Tool("I", (s, e) => Wrap("{\\f宋体|b0|i1|c134;", "}"), "斜体（选中文字，TrueType 字体）"); bi.FontStyle = FontStyles.Italic; bar.Children.Add(bi);
                bar.Children.Add(Tool("U", (s, e) => Wrap("\\L", "\\l"), "下划线"));
                bar.Children.Add(Tool("Ō", (s, e) => Wrap("\\O", "\\o"), "上划线"));
                bar.Children.Add(Tool("A+", (s, e) => Wrap("{\\H1.25x;", "}"), "放大选中文字"));
                bar.Children.Add(Tool("A-", (s, e) => Wrap("{\\H0.8x;", "}"), "缩小选中文字"));
                bar.Children.Add(Sep());
                _font = new ComboBox { IsEditable = true, Width = 130, Height = 24, Margin = new Thickness(0, 0, 2, 4), ToolTip = "字体（非文字样式）" };
                foreach (var fn in FontNames()) _font.Items.Add(fn);
                Theme.Style(this, _font, "NormalComboBox");
                bar.Children.Add(_font);
                bar.Children.Add(Tool("设字体", (s, e) => ApplyFont(_font.Text), "选中文字设为该字体；未选中 = 整段（清除原有字体代码）"));
                _selH = new ComboBox { IsEditable = true, Width = 60, Height = 24, Margin = new Thickness(4, 0, 2, 4), ToolTip = "字高（图纸单位）" };
                foreach (var v in new[] { "250", "300", "350", "400", "500", "700" }) _selH.Items.Add(v);
                Theme.Style(this, _selH, "NormalComboBox");
                bar.Children.Add(_selH);
                bar.Children.Add(Tool("设字高", (s, e) => ApplySelHeight(_selH.Text), "选中文字设为该字高；未选中 = 整段（清除原有字高代码）"));
                bar.Children.Add(Sep());
                bar.Children.Add(Tool("颜色...", (s, e) => PickColor(), "选中文字设置颜色（AutoCAD 颜色对话框）"));
                foreach (var ci in new[] { 1, 2, 3, 4, 5, 6, 7 })
                {
                    int n = ci;
                    var sw = Tool("", (s, e) => Wrap("{\\C" + n + ";", "}"), "ACI " + n);
                    sw.Content = new Border { Width = 12, Height = 12, Background = Preview.AciBrush(n), BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1) };
                    sw.MinWidth = 22; sw.Padding = new Thickness(3, 0, 3, 0); bar.Children.Add(sw);
                }
                bar.Children.Add(Sep());
                string[] an = { "左对齐", "居中", "右对齐" };
                for (int i = 0; i < 3; i++)
                {
                    _align[i] = new RadioButton { Content = an[i], GroupName = "txal", Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
                    _align[i].Checked += (s, e) => { if (_mode > 0) UpdatePreview(); }; bar.Children.Add(_align[i]);
                }
                _align[Math.Max(0, Math.Min(2, d.Align))].IsChecked = true;
            }
            else
            {
                bar.Children.Add(Tool("U", (s, e) => Wrap("%%u", "%%u"), "下划线（%%u）"));
                bar.Children.Add(Tool("Ō", (s, e) => Wrap("%%o", "%%o"), "上划线（%%o）"));
                bar.Children.Add(new TextBlock { Text = "  单行文字：上下标/堆叠/对齐/行距不可用", Foreground = Brushes.Gray, VerticalAlignment = VerticalAlignment.Center });
            }
            root.Children.Add(bar);

            // ---- 工具栏 2：自定义符号 ----
            DockPanel.SetDock(_symBar, Dock.Top);
            _symBar.ContextMenu = new ContextMenu();
            var mi = new MenuItem { Header = "编辑符号..." }; mi.Click += (s, e) => EditSymbols();
            _symBar.ContextMenu.Items.Add(mi);
            _symBar.ToolTip = "右键：编辑符号";
            BuildSymbols();
            root.Children.Add(_symBar);

            // ---- 参数行 ----
            var prm = new WrapPanel { Margin = new Thickness(0, 4, 0, 4) }; DockPanel.SetDock(prm, Dock.Top);
            prm.Children.Add(Lbl("字高"));
            double hs = d.Height > 0 ? Math.Pow(10, Math.Floor(Math.Log10(d.Height / 2.5 + 1e-9))) : 1;
            if (hs < 1 && d.Height >= 1) hs = 1;
            var hl = new List<double>();
            foreach (var v in new[] { 2.5, 3, 3.5, 5, 7, 10 }) hl.Add(Math.Round(v * hs, 6));
            if (d.Height > 0 && !hl.Exists(x => Math.Abs(x - d.Height) < 1e-6)) hl.Add(d.Height);
            hl.Sort();
            foreach (var v in hl) _h.Items.Add(Num(v));
            _h.Text = Num(d.Height); Theme.Style(this, _h, "NormalComboBox");
            prm.Children.Add(_h);
            if (d.IsMText)
            {
                prm.Children.Add(Lbl("  行距")); _ls = Theme.Box(this, Num(d.LineSpace), 50); prm.Children.Add(_ls); prm.Children.Add(Lbl("倍"));
                prm.Children.Add(Lbl("  每行字符")); _chars = Theme.Box(this, d.Chars > 0 ? d.Chars.ToString() : "", 50); _chars.ToolTip = "空/0 = 不换行（宽度不变）"; prm.Children.Add(_chars);
            }
            else { prm.Children.Add(Lbl("  宽度因子")); _wf = Theme.Box(this, Num(d.WidthFactor), 50); prm.Children.Add(_wf); }
            prm.Children.Add(Lbl("  文字样式"));
            foreach (var s in d.Styles) _style.Items.Add(s);
            _style.SelectedItem = d.Style; Theme.Style(this, _style, "NormalComboBox");
            prm.Children.Add(_style);
            root.Children.Add(prm);

            // ---- 右侧按钮 ----
            var ops = new StackPanel { Width = 96, Margin = new Thickness(8, 0, 0, 0) }; DockPanel.SetDock(ops, Dock.Right);
            var wl = Theme.Btn(this, "词库(W)", (s, e) => PickWord());
            if (!WordLink.Available) { wl.IsEnabled = false; wl.Opacity = 0.5; ToolTipService.SetShowOnDisabled(wl, true); wl.ToolTip = "未加载「常用词库」插件"; }
            ops.Children.Add(wl);
            ops.Children.Add(Theme.Btn(this, "查找/替换", (s, e) => FindReplace()));
            ops.Children.Add(Theme.Btn(this, "导入(I)", (s, e) => Import()));
            ops.Children.Add(Theme.Btn(this, "符号...", (s, e) => EditSymbols()));
            ops.Children.Add(new Border { Height = 20 });
            var ok = Theme.Btn(this, "确定(Y)", (s, e) => Ok()); ok.IsDefault = !d.IsMText; ops.Children.Add(ok);
            var cc = Theme.Btn(this, "取消(C)", (s, e) => { DialogResult = false; }); cc.IsCancel = true; ops.Children.Add(cc);
            ops.Children.Add(_pos);
            root.Children.Add(ops);

            // ---- 编辑框 ----
            _ed.Text = d.Text; _ed.FontSize = TextEditClass.Settings.EditorFont; _ed.FontFamily = RebarFont.Editor;
            _ed.AcceptsReturn = d.IsMText; _ed.AcceptsTab = false;
            _ed.TextWrapping = d.IsMText ? TextWrapping.Wrap : TextWrapping.NoWrap;
            _ed.VerticalScrollBarVisibility = ScrollBarVisibility.Auto; _ed.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            _ed.SelectionChanged += (s, e) => UpdatePos();
            var area = new DockPanel();
            var mbar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) }; DockPanel.SetDock(mbar, Dock.Top);
            _mb = new[]
            {
                Tool("编辑", (s, e) => SetMode(0), "只显示源码（含格式代码）"),
                Tool("预览", (s, e) => SetMode(1), "按格式显示，隐藏格式代码（双击回到编辑）"),
                Tool("分栏", (s, e) => SetMode(2), "左侧源码、右侧实时预览"),
            };
            foreach (var b in _mb) mbar.Children.Add(b);
            area.Children.Add(mbar);
            _grid.ColumnDefinitions.Add(new ColumnDefinition());
            _grid.ColumnDefinitions.Add(new ColumnDefinition());
            Grid.SetColumn(_pv, 1); _pv.Margin = new Thickness(4, 0, 0, 0);
            _pv.MouseDoubleClick += (s, e) => SetMode(0);
            _grid.Children.Add(_ed); _grid.Children.Add(_pv);
            area.Children.Add(_grid);
            root.Children.Add(area);
            _ed.TextChanged += (s, e) => { if (_mode != 0) UpdatePreview(); _hl?.InvalidateVisual(); };
            _ed.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((s, e) => _hl?.InvalidateVisual()));
            _ed.SizeChanged += (s, e) => _hl?.InvalidateVisual();

            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control) { Ok(); e.Handled = true; }
                else if (Keyboard.Modifiers == ModifierKeys.Alt)
                {
                    var k = e.SystemKey;
                    if (k == Key.W && wl.IsEnabled) { PickWord(); e.Handled = true; }
                    else if (k == Key.I) { Import(); e.Handled = true; }
                    else if (k == Key.Y) { Ok(); e.Handled = true; }
                }
                else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { FindReplace(); e.Handled = true; }
            };
            Loaded += (s, e) => { var al = Doc.AdornerLayer.GetAdornerLayer(_ed); if (al != null) { _hl = new CodeHighlight(_ed, _d.IsMText); al.Add(_hl); } SetMode(TextEditClass.Settings.ViewMode); _ed.Focus(); _ed.SelectAll(); UpdatePos(); };
        }

        private static string Num(double v) => v.ToString("0.####");
        private TextBlock Lbl(string t) => new TextBlock { Text = t + " ", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 2, 0) };
        private Border Sep() => new Border { Width = 1, Height = 20, Background = Brushes.LightGray, Margin = new Thickness(4, 0, 8, 4) };
        private Button Tool(string t, RoutedEventHandler h, string tip = null)
        {
            var b = Theme.Btn(this, t, h); b.Padding = new Thickness(6, 0, 6, 0); b.MinWidth = 28; b.Focusable = false;
            if (tip != null) b.ToolTip = tip; return b;
        }

        private void BuildSymbols()
        {
            _symBar.Children.Clear();
            int last = -1;
            foreach (var s in TextEditClass.Symbols)
            {
                if (last >= 0 && s.Row != last) _symBar.Children.Add(new Border { Width = 4000, Height = 0 }); // 换行
                last = s.Row;
                var sym = s;
                var code = sym.CodeFor(_d.IsMText);
                var b = Tool(s.Label, (o, e) => InsertCode(sym.CodeFor(_d.IsMText)), s.Label + "  " + code);
                int g = Rebar.Grade(code);
                if (g >= 0) { b.Content = Rebar.Glyph(g, 16, Brushes.Black); b.MinWidth = 26; }
                else if (RebarFont.Has(s.Label)) { b.Content = new TextBlock { Text = s.Label, FontFamily = RebarFont.Family, FontSize = 18 }; b.MinWidth = 26; b.ToolTip = "钢筋符号  " + code; }
                b.MaxWidth = 4000; _symBar.Children.Add(b);
            }
        }

        private void Wrap(string a, string b)
        {
            int s = _ed.SelectionStart, l = _ed.SelectionLength;
            _ed.SelectedText = a + _ed.SelectedText + b;
            _ed.Select(s + a.Length, l); _ed.Focus();
        }

        private void InsertCode(string code)
        {
            if (string.IsNullOrEmpty(code)) return;
            if (!_d.IsMText) code = code.Replace("\r", "").Replace("\n", " ");
            int s = _ed.SelectionStart;
            _ed.SelectedText = code; _ed.Select(s + code.Length, 0); _ed.Focus();
        }

        private void UpdatePos()
        {
            int c = _ed.CaretIndex, line = _ed.GetLineIndexFromCharacterIndex(c);
            int col = line >= 0 ? c - _ed.GetCharacterIndexFromLineIndex(line) : c;
            _pos.Text = $"行:{Math.Max(0, line) + 1}, 列:{col}";
        }

        private void SetMode(int m)
        {
            if (m < 0 || m > 2) m = 2;
            _mode = m;
            _grid.ColumnDefinitions[0].Width = m == 1 ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
            _grid.ColumnDefinitions[1].Width = m == 0 ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
            _ed.Visibility = m == 1 ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
            _pv.Visibility = m == 0 ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
            for (int i = 0; i < _mb.Length; i++) _mb[i].FontWeight = i == m ? FontWeights.Bold : FontWeights.Normal;
            if (m != 0) UpdatePreview();
            if (m != 1) _ed.Focus();
            if (TextEditClass.Settings.ViewMode != m) { TextEditClass.Settings.ViewMode = m; Store.Save("settings.json", TextEditClass.Settings); }
        }

        private void UpdatePreview()
        {
            try
            {
                var fd = Preview.Build(_ed.Text, _d.IsMText, TextEditClass.Settings.EditorFont, _d.Height);
                int al = _d.IsMText ? Math.Max(0, Array.FindIndex(_align, x => x?.IsChecked == true)) : 0;
                foreach (var b in fd.Blocks) b.TextAlignment = al == 1 ? System.Windows.TextAlignment.Center : al == 2 ? System.Windows.TextAlignment.Right : System.Windows.TextAlignment.Left;
                _pv.Document = fd;
            }
            catch (Exception ex) { Trace.Log("Preview", ex); }
        }

        private static List<string> FontNames()
        {
            var l = new List<string>();
            try
            {
                var zh = System.Windows.Markup.XmlLanguage.GetLanguage("zh-cn");
                foreach (var ff in Fonts.SystemFontFamilies)
                {
                    string n = ff.FamilyNames.TryGetValue(zh, out var z) ? z : ff.Source;
                    if (!string.IsNullOrEmpty(n) && !l.Contains(n)) l.Add(n);
                }
            }
            catch (Exception ex) { Trace.Log("FontNames", ex); }
            l.Sort(StringComparer.CurrentCulture);
            foreach (var f in new[] { "仿宋", "黑体", "宋体" }) { l.Remove(f); l.Insert(0, f); }
            return l;
        }

        private static readonly Regex ReFont = new Regex(@"\\[Ff](?!TSZRein)[^;]*;");
        private static readonly Regex ReAbsH = new Regex(@"\\H[0-9.]+;");

        private void ApplyFont(string name)
        {
            name = (name ?? "").Trim(); if (name.Length == 0) return;
            string code = name.EndsWith(".shx", StringComparison.OrdinalIgnoreCase) ? "\\F" + name + ";" : "\\f" + name + "|b0|i0|c134;";
            if (_ed.SelectionLength > 0) { Wrap("{" + code, "}"); return; }
            _ed.Text = "{" + code + ReFont.Replace(_ed.Text, "") + "}";
        }

        private void ApplySelHeight(string v)
        {
            if (!double.TryParse((v ?? "").Trim(), out var h) || h <= 0) return;
            if (_ed.SelectionLength > 0) { Wrap("{\\H" + Num(h) + ";", "}"); return; }
            _ed.Text = ReAbsH.Replace(_ed.Text, "");
            _h.Text = Num(h);
        }

        private void PickColor()
        {
            try
            {
                var cd = new Autodesk.AutoCAD.Windows.ColorDialog { IncludeByBlockByLayer = false };
                if (cd.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
                var c = cd.Color;
                if (c.IsByAci) Wrap("{\\C" + c.ColorIndex + ";", "}");
                else Wrap("{\\c" + (c.Red | (c.Green << 8) | (c.Blue << 16)) + ";", "}");
            }
            catch (Exception ex) { Trace.Log("PickColor", ex); }
        }

        private void PickWord()
        {
            var w = new WordPickWindow(this);
            if (w.ShowDialog() == true && w.Result != null) InsertCode(w.Result);
        }

        private void Import()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "文本文件|*.txt|所有文件|*.*" };
            if (dlg.ShowDialog(this) != true) return;
            var lines = WordLink.Load(dlg.FileName);
            InsertCode(string.Join(_d.IsMText ? "\r\n" : " ", lines));
        }

        private void FindReplace()
        {
            var w = new WpfWindow { Title = "查找/替换", Owner = this, Width = 380, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
            Theme.Merge(w);
            var g = new StackPanel { Margin = new Thickness(12) };
            g.Children.Add(new TextBlock { Text = "查找：" }); var f = Theme.Box(w, _ed.SelectedText, double.NaN); g.Children.Add(f);
            g.Children.Add(new TextBlock { Text = "替换为：", Margin = new Thickness(0, 6, 0, 0) }); var r = Theme.Box(w, "", double.NaN); g.Children.Add(r);
            var msg = new TextBlock { Foreground = Brushes.Gray, Margin = new Thickness(0, 6, 0, 0) };
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
            row.Children.Add(Theme.Btn(w, "查找下一个", (s, e) =>
            {
                if (f.Text.Length == 0) return;
                int i = _ed.Text.IndexOf(f.Text, _ed.SelectionStart + _ed.SelectionLength, StringComparison.Ordinal);
                if (i < 0) i = _ed.Text.IndexOf(f.Text, StringComparison.Ordinal);
                if (i < 0) { msg.Text = "未找到。"; return; }
                _ed.Focus(); _ed.Select(i, f.Text.Length); msg.Text = "";
            }));
            row.Children.Add(Theme.Btn(w, "全部替换", (s, e) =>
            {
                if (f.Text.Length == 0) return;
                int n = (_ed.Text.Length - _ed.Text.Replace(f.Text, "").Length) / f.Text.Length;
                if (n > 0) { _ed.SelectAll(); _ed.SelectedText = _ed.Text.Replace(f.Text, r.Text); }
                msg.Text = $"已替换 {n} 处。";
            }));
            row.Children.Add(Theme.Btn(w, "关闭", (s, e) => w.Close()));
            g.Children.Add(row); g.Children.Add(msg);
            w.Content = g; w.Loaded += (s, e) => f.Focus();
            w.ShowDialog();
        }

        private void EditSymbols()
        {
            if (SymbolEditor.Show(this)) BuildSymbols();
        }

        private void Ok()
        {
            if (!double.TryParse(string.IsNullOrWhiteSpace(_h.Text) ? _h.SelectedItem as string : _h.Text, out var h) || h <= 0) { MessageBox.Show(this, "字高无效。", "文本编辑"); return; }
            _d.HChanged = Math.Abs(h - _d.Height) > 1e-9; _d.Height = h;
            if (_d.IsMText)
            {
                if (double.TryParse(_ls.Text, out var ls) && ls > 0) _d.LineSpace = ls;
                _d.Chars = int.TryParse(_chars.Text, out var c) && c > 0 ? c : 0;
                { int na = Math.Max(0, Array.FindIndex(_align, x => x.IsChecked == true)); _d.AChanged = na != _d.Align; _d.Align = na; }
            }
            else if (double.TryParse(_wf.Text, out var wf) && wf > 0) _d.WidthFactor = wf;
            { var ns = _style.SelectedItem as string; _d.SChanged = ns != null && ns != _d.Style; _d.Style = ns; }
            _d.Text = _ed.Text;
            DialogResult = true;
        }
    }

    // ========================================================================
    //  符号编辑器
    // ========================================================================
    internal static class SymbolEditor
    {
        public static bool Show(WpfWindow owner)
        {
            var w = new WpfWindow { Title = "编辑常用符号", Owner = owner, Width = 560, Height = 480, ShowInTaskbar = false, WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen };
            Theme.Merge(w);
            var list = new ObservableCollection<Sym>(TextEditClass.Symbols.Select(s => new Sym { Label = s.Label, Text = s.Text, MText = s.MText, Row = s.Row }));
            var grid = new DataGrid { ItemsSource = list, AutoGenerateColumns = false, CanUserAddRows = false, HeadersVisibility = DataGridHeadersVisibility.Column, FontFamily = RebarFont.Editor, FontSize = 15 };
            grid.Columns.Add(new DataGridTextColumn { Header = "按钮文字", Binding = new Binding("Label"), Width = 90 });
            grid.Columns.Add(new DataGridTextColumn { Header = "单行文字代码", Binding = new Binding("Text"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
            grid.Columns.Add(new DataGridTextColumn { Header = "多行文字代码(空=同左)", Binding = new Binding("MText"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
            grid.Columns.Add(new DataGridTextColumn { Header = "行", Binding = new Binding("Row"), Width = 40 });
            var root = new DockPanel { Margin = new Thickness(10) };
            var tip = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Gray, Margin = new Thickness(0, 0, 0, 6), Text = "代码示例：%%c(直径) %%d(度) %%p(±) 钢筋符号（TSZRein 字体，插件内置） \\U+2103(Unicode)。行号相同的符号排在同一行。" };
            DockPanel.SetDock(tip, Dock.Top); root.Children.Add(tip);
            var bot = new DockPanel { Margin = new Thickness(0, 8, 0, 0) }; DockPanel.SetDock(bot, Dock.Bottom);
            var left = new StackPanel { Orientation = Orientation.Horizontal };
            left.Children.Add(Theme.Btn(w, "新增", (s, e) => { var n = new Sym { Label = "新", Text = "", MText = "", Row = list.Count > 0 ? list.Last().Row : 0 }; int i = grid.SelectedIndex >= 0 ? grid.SelectedIndex + 1 : list.Count; list.Insert(i, n); grid.SelectedItem = n; }));
            left.Children.Add(Theme.Btn(w, "删除", (s, e) => { if (grid.SelectedItem is Sym x) list.Remove(x); }));
            left.Children.Add(Theme.Btn(w, "上移", (s, e) => { int i = grid.SelectedIndex; if (i > 0) { list.Move(i, i - 1); grid.SelectedIndex = i - 1; } }));
            left.Children.Add(Theme.Btn(w, "下移", (s, e) => { int i = grid.SelectedIndex; if (i >= 0 && i < list.Count - 1) { list.Move(i, i + 1); grid.SelectedIndex = i + 1; } }));
            left.Children.Add(Theme.Btn(w, "恢复默认", (s, e) => { if (MessageBox.Show(w, "恢复默认符号表？", "编辑符号", MessageBoxButton.OKCancel) == MessageBoxResult.OK) { list.Clear(); foreach (var d in Sym.Defaults()) list.Add(d); } }));
            bot.Children.Add(left);
            var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            right.Children.Add(Theme.Btn(w, "确定", (s, e) => { grid.CommitEdit(); grid.CommitEdit(); w.DialogResult = true; }, 72));
            right.Children.Add(Theme.Btn(w, "取消", (s, e) => w.DialogResult = false, 72));
            bot.Children.Add(right);
            root.Children.Add(bot); root.Children.Add(grid);
            w.Content = root;
            if (w.ShowDialog() != true) return false;
            TextEditClass.Symbols = list.Where(s => !string.IsNullOrWhiteSpace(s.Label)).ToList();
            Store.Save("symbols.json", TextEditClass.Symbols);
            return true;
        }
    }

    // ========================================================================
    internal static class EditHeaderView
    {
        public static System.Windows.Controls.UserControl Create(TextEditClass ext)
        {
            var root = new System.Windows.Controls.UserControl();
            Theme.Merge(root);
            var grid = new Grid(); root.Content = grid;
            var mi = new MenuItem { HorizontalContentAlignment = HorizontalAlignment.Stretch };
            mi.Click += (s, e) => { try { Class.CommandClick.SendCommand(TextEditClass.ShowCommand, true); } catch { } };
            mi.Icon = new Border { Width = 16, Height = 16, Background = new DrawingBrush(EditIcon.Drawing) { Stretch = Stretch.Uniform } };
            mi.Header = new TextBlock { Text = ext.Name, VerticalAlignment = VerticalAlignment.Center };
            grid.Children.Add(mi);
            return root;
        }
    }

    internal class EditSettingsView : System.Windows.Controls.UserControl
    {
        public EditSettingsView()
        {
            // 统一主题：自包含主题包（B 打底）+ 宿主字典（A 增强）
            global::DuotabUi.UiKit.MergeTheme(this);
            Theme.Merge(this);
            var sp = new StackPanel { Margin = new Thickness(12) };
            sp.Children.Add(new TextBlock { Text = "快捷命令（选择文字并打开编辑器）：", Margin = new Thickness(0, 0, 0, 4) });
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var tb = Theme.Box(this, TextEditClass.ShowCommand, 140);
            var fb = new TextBlock { Foreground = Brushes.Gray, Margin = new Thickness(0, 6, 0, 0) };
            void Apply(string v) { var err = TextEditClass.ChangeCommand(v); tb.Text = TextEditClass.ShowCommand; fb.Text = err ?? "已生效：" + TextEditClass.ShowCommand; }
            row.Children.Add(tb);
            var a = Theme.Btn(this, "应用", (s, e) => Apply(tb.Text), 60); a.Margin = new Thickness(6, 0, 0, 0); row.Children.Add(a);
            var r = Theme.Btn(this, "恢复默认", (s, e) => Apply(TextEditClass.DefaultCommand), 72); r.Margin = new Thickness(6, 0, 0, 0); row.Children.Add(r);
            sp.Children.Add(row); sp.Children.Add(fb);
            var sb = Theme.Btn(this, "编辑常用符号...", (s, e) => SymbolEditor.Show(null)); sb.HorizontalAlignment = HorizontalAlignment.Left; sb.Margin = new Thickness(0, 14, 0, 0);
            sp.Children.Add(sb);
            sp.Children.Add(new TextBlock { Foreground = Brushes.Gray, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap,
                Text = "词库联动：" + (WordLink.Available ? "已检测到「常用词库」插件，目录 " + WordLink.Root : "未检测到「常用词库」插件，编辑器中的词库按钮不可用。") });
            Content = sp;
        }
    }

    internal static class EditIcon
    {
        private static DrawingGroup _g; private static ImageSource _img;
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
                var gd = new GeometryDrawing(br, new Pen(Brushes.DimGray, 0.8), geo); gd.Freeze(); g.Children.Add(gd);
            }
            Add("M2,3 L20,3 L20,21 L2,21 Z", "#F5F5F5");
            Add("M5,6 L17,6 L17,8 L12,8 L12,18 L10,18 L10,8 L5,8 Z", "#4A90D9");
            Add("M15,20 L22,13 L24,15 L17,22 L15,22 Z", "#FFC53D");
            g.Freeze(); _g = g; var img = new DrawingImage(g); img.Freeze(); _img = img;
        }
    }
}
