// ============================================================================
//  WordLibExt —— 常用词库 v1.0
//  移植自 贱人工具箱5.8 的 y_cyck「常用词库」对话框，并新增搜索。
//
//  库结构（与原工具兼容）：<库根目录>\<分类>.txt，每行一个词；
//  编码自动识别（UTF-8 / GBK），保存时保持原编码与 CRLF。
//  默认库根目录：C:\贱人工具箱5.8\常用词库
//
//  命令（"Duotab" 组，CommandFlags 0）：
//    CYC      打开常用词库面板
//    CYCEXEC  内部：命令上下文执行插入 / 从图中拾取（面板只收集请求）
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
using TextAlignment = System.Windows.TextAlignment;

namespace WordLibExt
{
    internal static class Trace
    {
        private static readonly string P = Path.Combine(Path.GetTempPath(), "WordLibExt_trace.log");
        public static void Log(string msg, Exception ex = null)
        {
            try { File.AppendAllText(P, $"{DateTime.Now:HH:mm:ss.fff}  {msg}" + (ex != null ? "\r\n    " + ex : "") + "\r\n", Encoding.UTF8); }
            catch { }
        }
    }

    [DataContract]
    public class WordSettings
    {
        [DataMember] public string Root { get; set; } = @"C:\贱人工具箱5.8\常用词库";
        [DataMember] public string Cmd { get; set; } = "CYC";
        [DataMember] public string LastCategory { get; set; } = "";
        [DataMember] public bool SearchAll { get; set; } = true;
        [DataMember] public int Mode { get; set; } = 0;          // 0直接插入 1前缀 2后缀 3替换 4注释
        [DataMember] public string Height { get; set; } = "";    // 空 = 当前 TEXTSIZE

        public static string DefaultPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WordLibExt", "settings.json");

        public static WordSettings Load()
        {
            try
            {
                if (File.Exists(DefaultPath))
                    using (var fs = File.OpenRead(DefaultPath))
                        return (WordSettings)new DataContractJsonSerializer(typeof(WordSettings)).ReadObject(fs) ?? new WordSettings();
            }
            catch (Exception ex) { Trace.Log("Load 设置失败", ex); }
            return new WordSettings();
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(DefaultPath));
                using (var fs = File.Create(DefaultPath))
                    new DataContractJsonSerializer(typeof(WordSettings)).WriteObject(fs, this);
            }
            catch (Exception ex) { Trace.Log("Save 设置失败", ex); }
        }
    }

    public class WordRequest
    {
        public string Kind;      // "insert" / "pick"
        public string Word;
        public int Mode;
        public double Height;    // <=0 使用 TEXTSIZE
        public string Category;  // pick: 目标分类
    }

    // ========================================================================
    public class WordLibClass : IDTExtension, INotifyPropertyChanged
    {
        private static int _live;
        private static WordLibClass _current;
        private static void ShowCmd() => _current?.ShowPanel();
        private static void ExecCmd() => _current?.RunPending();

        public static WordRequest Pending;
        internal const string DefaultCommand = "CYC";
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
                        doc.Editor.WriteMessage($"\n[常用词库] 警告：快捷命令 {_regCmd} 与 LISP 命令 C:{_regCmd} 冲突（LISP 后加载可能已将其覆盖），请到 Duotab 插件设置页修改。");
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
        internal const string ExecCommand = "CYCEXEC";
        internal static WordSettings Settings = WordSettings.Load();

        public WordLibClass()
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

        private static WordLibWindow _win;

        internal void ShowPanel()
        {
            try
            {
                if (_win != null && _win.IsLoaded) { _win.Activate(); return; }
                _win = new WordLibWindow();
                AcApp.ShowModelessWindow(_win);
            }
            catch (Exception ex) { Trace.Log("ShowPanel 异常", ex); }
        }

        internal static void Submit(WordRequest req)
        {
            Pending = req;
            try { Class.CommandClick.SendCommand(ExecCommand, true); }
            catch (Exception ex) { Trace.Log("SendCommand 异常", ex); }
        }

        private void RunPending()
        {
            var req = Pending; Pending = null;
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            if (req == null || doc == null) return;
            try
            {
                if (req.Kind == "insert") DoInsert(doc, req);
                else if (req.Kind == "pick") DoPick(doc, req);
            }
            catch (Exception ex)
            {
                Trace.Log("RunPending 异常", ex);
                try { doc.Editor.WriteMessage("\n常用词库执行失败：" + ex.Message); } catch { }
            }
            finally
            {
                try { _win?.Dispatcher.BeginInvoke(new Action(() => _win?.AfterExec(req))); } catch { }
            }
        }

        private static double TextHeight(Database db, double h) => h > 0 ? h : db.Textsize;

        private static DBText NewText(Database db, string s, Point3d pt, double h)
        {
            return new DBText
            {
                TextString = s,
                Position = pt,
                Height = TextHeight(db, h),
                TextStyleId = db.Textstyle,
                Layer = "0" == "" ? null : (string)AcApp.GetSystemVariable("CLAYER"),
            };
        }

        private static void DoInsert(Document doc, WordRequest req)
        {
            var ed = doc.Editor; var db = doc.Database;
            if (req.Mode == 0 || req.Mode == 4)
            {
                // 直接插入 / 注释（引线 + 文字）
                Point3d p1, p2;
                if (req.Mode == 4)
                {
                    var a = ed.GetPoint(new PromptPointOptions("\n指定注释引出点："));
                    if (a.Status != PromptStatus.OK) return;
                    var bo = new PromptPointOptions("\n指定文字位置：") { UseBasePoint = true, BasePoint = a.Value };
                    var b = ed.GetPoint(bo);
                    if (b.Status != PromptStatus.OK) return;
                    p1 = a.Value.TransformBy(ed.CurrentUserCoordinateSystem);
                    p2 = b.Value.TransformBy(ed.CurrentUserCoordinateSystem);
                }
                else
                {
                    var r = ed.GetPoint(new PromptPointOptions($"\n指定【{req.Word}】插入点："));
                    if (r.Status != PromptStatus.OK) return;
                    p1 = p2 = r.Value.TransformBy(ed.CurrentUserCoordinateSystem);
                }
                using (doc.LockDocument())
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                    double h = TextHeight(db, req.Height);
                    var t = new DBText { TextString = req.Word, Height = h, TextStyleId = db.Textstyle };
                    t.SetDatabaseDefaults(db);
                    t.Height = h; t.TextStyleId = db.Textstyle;
                    if (req.Mode == 4)
                    {
                        bool right = p2.X >= p1.X;
                        double w = h * 0.8 * Math.Max(1, req.Word.Length);
                        var end = new Point3d(p2.X + (right ? w : -w), p2.Y, p2.Z);
                        var pl = new Polyline();
                        pl.SetDatabaseDefaults(db);
                        pl.AddVertexAt(0, new Point2d(p1.X, p1.Y), 0, 0, 0);
                        pl.AddVertexAt(1, new Point2d(p2.X, p2.Y), 0, 0, 0);
                        pl.AddVertexAt(2, new Point2d(end.X, end.Y), 0, 0, 0);
                        space.AppendEntity(pl); tr.AddNewlyCreatedDBObject(pl, true);
                        t.Position = new Point3d(Math.Min(p2.X, end.X) + h * 0.2, p2.Y + h * 0.3, p2.Z);
                    }
                    else t.Position = p1;
                    space.AppendEntity(t); tr.AddNewlyCreatedDBObject(t, true);
                    tr.Commit();
                }
                ed.WriteMessage($"\n已插入：{req.Word}");
                return;
            }

            // 前缀 / 后缀 / 替换：选择已有文字
            string[] verbs = { "", "加前缀", "加后缀", "替换", "" };
            var filter = new SelectionFilter(new[] { new TypedValue((int)DxfCode.Start, "TEXT,MTEXT,ATTDEF") });
            var sel = ed.GetSelection(new PromptSelectionOptions { MessageForAdding = $"\n选择要{verbs[req.Mode]}【{req.Word}】的文字：" }, filter);
            if (sel.Status != PromptStatus.OK) return;
            int n = 0;
            using (doc.LockDocument())
            using (var tr = db.TransactionManager.StartTransaction())
            {
                foreach (var id in sel.Value.GetObjectIds())
                {
                    var o = tr.GetObject(id, OpenMode.ForWrite);
                    if (o is DBText dt) { dt.TextString = Apply(dt.TextString, req); n++; }
                    else if (o is MText mt) { mt.Contents = Apply(mt.Contents, req); n++; }
                }
                tr.Commit();
            }
            ed.WriteMessage($"\n已修改 {n} 个文字。");
        }

        private static string Apply(string old, WordRequest r) =>
            r.Mode == 1 ? r.Word + old : r.Mode == 2 ? old + r.Word : r.Word;

        private static void DoPick(Document doc, WordRequest req)
        {
            var ed = doc.Editor; var db = doc.Database;
            var filter = new SelectionFilter(new[] { new TypedValue((int)DxfCode.Start, "TEXT,MTEXT") });
            var sel = ed.GetSelection(new PromptSelectionOptions { MessageForAdding = $"\n选择要添加到【{req.Category}】的文字：" }, filter);
            if (sel.Status != PromptStatus.OK) return;
            var words = new List<string>();
            using (var tr = db.TransactionManager.StartTransaction())
            {
                foreach (var id in sel.Value.GetObjectIds())
                {
                    var o = tr.GetObject(id, OpenMode.ForRead);
                    string s = o is DBText dt ? dt.TextString : o is MText mt ? mt.Text : null;
                    if (!string.IsNullOrWhiteSpace(s)) words.Add(s.Replace("\r", " ").Replace("\n", " ").Trim());
                }
                tr.Commit();
            }
            var list = WordStore.Load(req.Category);
            int add = 0;
            foreach (var w in words) if (!list.Contains(w)) { list.Add(w); add++; }
            WordStore.Save(req.Category, list);
            ed.WriteMessage($"\n已添加 {add} 个词到【{req.Category}】。");
        }

        // ---------------- IDTExtension 元数据 ----------------
        public string Guid => "8E41D2A7-3B6C-4F59-A1E0-5C7D9B2F6A13";
        public Version LimitedVersion => new Version("4.0.0.0");
        public Version Version => new Version("1.0.0.0");
        public string Name => "常用词库";
        public string Description => "常用词库：分类管理/插入/前后缀/替换/注释，支持搜索（兼容贱人工具箱常用词库）";
        public string Author => "OranceTools";
        public string Copyright => "Ⓒ2026";
        public string Url => "";

        public System.Windows.Controls.UserControl HeaderView => WordHeaderView.Create(this);
        public System.Windows.Controls.UserControl SettingView => new WordSettingsView();

        public RelayCommand Command => new RelayCommand((Action)delegate
        {
            try { Class.CommandClick.SendCommand(ShowCommand, true); } catch { }
        });

        public ImageSource Icon => WordIcon.Create();
        public DrawingGroup IconDrawing => WordIcon.Drawing;
        public string IconText { get; set; } = "词";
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
    internal static class WordTheme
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
    //  词库文件读写（保持原编码）
    // ========================================================================
    internal static class WordStore
    {
        private static readonly Encoding Gbk;
        private static readonly Dictionary<string, Encoding> Enc = new Dictionary<string, Encoding>(StringComparer.OrdinalIgnoreCase);
        static WordStore()
        {
            try { Gbk = Encoding.GetEncoding(936); } catch { Gbk = Encoding.Default; }
        }

        public static string Root => WordLibClass.Settings.Root;
        public static string PathOf(string cat) => System.IO.Path.Combine(Root, cat + ".txt");

        public static List<string> Categories()
        {
            try
            {
                if (!Directory.Exists(Root)) return new List<string>();
                return Directory.GetFiles(Root, "*.txt")
                    .Select(System.IO.Path.GetFileNameWithoutExtension)
                    .OrderBy(s => s, StringComparer.CurrentCulture).ToList();
            }
            catch (Exception ex) { Trace.Log("Categories", ex); return new List<string>(); }
        }

        private static Encoding Detect(byte[] b)
        {
            if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF) return new UTF8Encoding(true);
            try { new UTF8Encoding(false, true).GetString(b); return b.Any(x => x >= 0x80) ? new UTF8Encoding(false) : Gbk; }
            catch { return Gbk; }
        }

        public static List<string> Load(string cat)
        {
            try
            {
                var p = PathOf(cat);
                if (!File.Exists(p)) return new List<string>();
                var b = File.ReadAllBytes(p);
                var e = Detect(b); Enc[cat] = e;
                var s = e.GetString(b).TrimStart('\uFEFF');
                return s.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None).Where(x => x.Trim().Length > 0).ToList();
            }
            catch (Exception ex) { Trace.Log("Load " + cat, ex); return new List<string>(); }
        }

        public static void Save(string cat, List<string> words)
        {
            Directory.CreateDirectory(Root);
            var e = Enc.TryGetValue(cat, out var x) ? x : Gbk;
            var text = string.Join("\r\n", words) + (words.Count > 0 ? "\r\n" : "");
            var bytes = e.GetPreamble().Concat(e.GetBytes(text)).ToArray();
            File.WriteAllBytes(PathOf(cat), bytes);
        }

        public static bool ValidName(string n) =>
            !string.IsNullOrWhiteSpace(n) && n.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) < 0;
    }

    internal class WordItem
    {
        public string Category;
        public int Index;     // 在分类文件中的行号
        public string Text;
        public bool ShowCat;
        public override string ToString() => ShowCat ? $"{Text}        〔{Category}〕" : Text;
    }

    // ========================================================================
    //  主面板
    // ========================================================================
    internal class WordLibWindow : WpfWindow
    {
        private readonly ListBox _cats = new ListBox();
        private readonly ListBox _words = new ListBox();
        private readonly TextBox _search = new TextBox();
        private readonly CheckBox _all = new CheckBox { Content = "搜索全部分类", VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBox _height = new TextBox { Width = 70, Height = 28, VerticalContentAlignment = VerticalAlignment.Center };
        private readonly RadioButton[] _modes;
        private readonly TextBlock _status = new TextBlock { Foreground = Brushes.Gray, VerticalAlignment = VerticalAlignment.Center };
        private readonly DispatcherTimer _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        private bool _searching;

        public WordLibWindow()
        {
            // 统一主题：自包含主题包（B 打底）+ 宿主字典（A 增强）
            global::DuotabUi.UiKit.MergeTheme(this);
            Title = "常用词库";
            Width = 760; Height = 600; MinWidth = 520; MinHeight = 380;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = false;
            Background = new SolidColorBrush(Color.FromRgb(0xF8, 0xF8, 0xF8));
            WordTheme.Merge(this);
            Dispatcher.UnhandledException += (s, e) => { Trace.Log("Dispatcher 异常", e.Exception); e.Handled = true; };

            var root = new DockPanel { Margin = new Thickness(10) };
            Content = root;

            // ---- 底部：方式 + 字高 + 插入/退出 ----
            var bottom = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
            DockPanel.SetDock(bottom, Dock.Bottom);
            var modeRow = new StackPanel { Orientation = Orientation.Horizontal };
            string[] names = { "直接插入", "前缀", "后缀", "替换", "注释" };
            _modes = new RadioButton[names.Length];
            for (int i = 0; i < names.Length; i++)
            {
                int k = i;
                var rb = new RadioButton { Content = names[i], GroupName = "cycmode", Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
                rb.Checked += (s, e) => { WordLibClass.Settings.Mode = k; WordLibClass.Settings.Save(); };
                _modes[i] = rb; modeRow.Children.Add(rb);
            }
            int m = WordLibClass.Settings.Mode; if (m < 0 || m >= names.Length) m = 0;
            _modes[m].IsChecked = true;
            modeRow.Children.Add(new TextBlock { Text = "字高：", Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            _height.Text = WordLibClass.Settings.Height ?? "";
            _height.ToolTip = "留空 = 使用当前 TEXTSIZE";
            WordTheme.Style(this, _height, "NormalTextBox");
            _height.LostFocus += (s, e) => { WordLibClass.Settings.Height = _height.Text.Trim(); WordLibClass.Settings.Save(); };
            modeRow.Children.Add(_height);
            bottom.Children.Add(modeRow);

            var btnRow = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
            var bp = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(bp, Dock.Right);
            bp.Children.Add(Btn("插入", (s, e) => Insert(), 96));
            bp.Children.Add(Btn("退出", (s, e) => Close(), 72));
            btnRow.Children.Add(bp);
            btnRow.Children.Add(_status);
            bottom.Children.Add(btnRow);
            root.Children.Add(bottom);

            // ---- 左：分类 ----
            var left = new DockPanel { Width = 170, Margin = new Thickness(0, 0, 10, 0) };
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
                if (_cats.SelectedItem is string c) { WordLibClass.Settings.LastCategory = c; WordLibClass.Settings.Save(); }
                Refresh();
            };
            left.Children.Add(_cats);
            root.Children.Add(left);

            // ---- 右侧按钮列 ----
            var ops = new StackPanel { Width = 86, Margin = new Thickness(8, 30, 0, 0) };
            DockPanel.SetDock(ops, Dock.Right);
            ops.Children.Add(Btn("新增...", (s, e) => NewWord()));
            ops.Children.Add(Btn("< 添加", (s, e) => PickFromDrawing()));
            ops.Children.Add(new Border { Height = 16 });
            ops.Children.Add(Btn("删除", (s, e) => DeleteWord()));
            ops.Children.Add(Btn("修改...", (s, e) => EditWord()));
            ops.Children.Add(Btn("上移", (s, e) => Move(-1)));
            ops.Children.Add(Btn("下移", (s, e) => Move(1)));
            root.Children.Add(ops);

            // ---- 中：搜索 + 词表 ----
            var mid = new DockPanel();
            var top = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            DockPanel.SetDock(top, Dock.Top);
            var st = new TextBlock { Text = "搜索：", VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(st, Dock.Left); top.Children.Add(st);
            _all.IsChecked = WordLibClass.Settings.SearchAll;
            _all.Margin = new Thickness(8, 0, 0, 0);
            _all.Click += (s, e) => { WordLibClass.Settings.SearchAll = _all.IsChecked == true; WordLibClass.Settings.Save(); Refresh(); };
            DockPanel.SetDock(_all, Dock.Right); top.Children.Add(_all);
            var clr = Btn("清除", (s, e) => { _search.Text = ""; _search.Focus(); });
            clr.Margin = new Thickness(6, 0, 0, 0); clr.MinWidth = 50;
            DockPanel.SetDock(clr, Dock.Right); top.Children.Add(clr);
            _search.Height = 28; _search.VerticalContentAlignment = VerticalAlignment.Center;
            _search.ToolTip = "空格分隔多个关键字（同时包含）；回车插入第一项，↓ 进入列表，Esc 清空";
            WordTheme.Style(this, _search, "NormalTextBox");
            _search.TextChanged += (s, e) => { _debounce.Stop(); _debounce.Start(); };
            _search.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) { _search.Text = ""; e.Handled = true; }
                else if (e.Key == Key.Enter && _words.Items.Count > 0)
                { if (_words.SelectedIndex < 0) _words.SelectedIndex = 0; Insert(); e.Handled = true; }
                else if (e.Key == Key.Down && _words.Items.Count > 0)
                { _words.SelectedIndex = 0; (_words.ItemContainerGenerator.ContainerFromIndex(0) as UIElement)?.Focus(); e.Handled = true; }
            };
            top.Children.Add(_search);
            mid.Children.Add(top);
            _debounce.Tick += (s, e) => { _debounce.Stop(); Refresh(); };

            var lt2 = new TextBlock { Text = "词库表（双击插入）", Margin = new Thickness(0, 0, 0, 4) };
            DockPanel.SetDock(lt2, Dock.Top); mid.Children.Add(lt2);
            _words.FontSize = 14;
            {
                var ff = SymFont.Get();
                if (ff != null) { _words.FontFamily = ff; _search.FontFamily = ff; }
            }
            _words.MouseDoubleClick += (s, e) => { if (_words.SelectedItem != null) Insert(); };
            _words.KeyDown += (s, e) => { if (e.Key == Key.Enter) Insert(); else if (e.Key == Key.Delete) DeleteWord(); };
            mid.Children.Add(_words);
            root.Children.Add(mid);

            PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape && !_search.IsKeyboardFocused) Close(); };
            Loaded += (s, e) => { LoadCategories(WordLibClass.Settings.LastCategory); _search.Focus(); };
        }

        private Button Btn(string text, RoutedEventHandler h, double minW = 0)
        {
            var b = new Button { Content = text, Height = 28, Margin = new Thickness(0, 0, 4, 4), Padding = new Thickness(8, 0, 8, 0) };
            if (minW > 0) b.MinWidth = minW;
            WordTheme.Style(this, b, "NormalButtonStyle");
            b.Click += h;
            return b;
        }

        private string CurCat => _cats.SelectedItem as string;

        private void LoadCategories(string select)
        {
            var cats = WordStore.Categories();
            _cats.ItemsSource = cats;
            int i = string.IsNullOrEmpty(select) ? -1 : cats.IndexOf(select);
            _cats.SelectedIndex = i >= 0 ? i : (cats.Count > 0 ? 0 : -1);
            if (cats.Count == 0) Refresh();
        }

        private void Refresh(int selectIndex = -1)
        {
            try
            {
                string q = _search.Text?.Trim() ?? "";
                var keys = q.Split(new[] { ' ', '　' }, StringSplitOptions.RemoveEmptyEntries);
                bool global = keys.Length > 0 && _all.IsChecked == true;
                _searching = keys.Length > 0;
                var cats = global ? WordStore.Categories() : (CurCat != null ? new List<string> { CurCat } : new List<string>());
                var list = new List<WordItem>();
                foreach (var c in cats)
                {
                    var ws = WordStore.Load(c);
                    for (int i = 0; i < ws.Count; i++)
                    {
                        var w = ws[i];
                        if (keys.Length > 0 && !keys.All(k => w.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0
                                                            || (global && c.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0)))
                            continue;
                        list.Add(new WordItem { Category = c, Index = i, Text = w, ShowCat = global });
                    }
                }
                _words.ItemsSource = list;
                if (selectIndex >= 0) _words.SelectedItem = list.FirstOrDefault(x => x.Index == selectIndex);
                string scope = global ? "全部分类" : (CurCat ?? "");
                _status.Text = (keys.Length > 0 ? $"搜索「{q}」于 {scope}：" : $"{scope}：") + $"{list.Count} 个词"
                               + (Directory.Exists(WordStore.Root) ? "" : "（库目录不存在）");
            }
            catch (Exception ex) { Trace.Log("Refresh", ex); }
        }

        private WordItem Sel => _words.SelectedItem as WordItem;

        // ---------------- 插入 ----------------
        private void Insert()
        {
            var it = Sel;
            if (it == null) { _status.Text = "请先选择一个词。"; return; }
            double h = 0;
            var hs = _height.Text.Trim();
            if (hs.Length > 0 && !double.TryParse(hs, out h)) { _status.Text = "字高无效。"; return; }
            WordLibClass.Settings.Height = hs; WordLibClass.Settings.Save();
            int mode = Array.FindIndex(_modes, r => r.IsChecked == true);
            WordLibClass.Submit(new WordRequest { Kind = "insert", Word = it.Text, Mode = mode < 0 ? 0 : mode, Height = h });
        }

        private void PickFromDrawing()
        {
            if (CurCat == null) { _status.Text = "请先选择分类。"; return; }
            WordLibClass.Submit(new WordRequest { Kind = "pick", Category = CurCat });
        }

        internal void AfterExec(WordRequest req)
        {
            if (req?.Kind == "pick") Refresh();
        }

        // ---------------- 词操作（作用于词所属分类）----------------
        private bool Edit(string cat, Action<List<string>> f, int sel = -1)
        {
            try
            {
                var ws = WordStore.Load(cat);
                f(ws);
                WordStore.Save(cat, ws);
                Refresh(sel);
                return true;
            }
            catch (Exception ex) { Trace.Log("Edit", ex); MessageBox.Show(this, "保存失败：" + ex.Message, "常用词库"); return false; }
        }

        private void NewWord()
        {
            var cat = Sel?.Category ?? CurCat;
            if (cat == null) { _status.Text = "请先选择分类。"; return; }
            var w = Ask("新增词", "新词：", "");
            if (string.IsNullOrWhiteSpace(w)) return;
            int at = -1;
            Edit(cat, ws => { at = Sel != null && Sel.Category == cat ? Sel.Index + 1 : ws.Count; ws.Insert(at, w); });
            if (_searching) Refresh(); else Refresh(at);
        }

        private void DeleteWord()
        {
            var it = Sel; if (it == null) return;
            if (MessageBox.Show(this, $"删除「{it.Text}」？", "常用词库", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
            Edit(it.Category, ws => { if (it.Index < ws.Count && ws[it.Index] == it.Text) ws.RemoveAt(it.Index); }, it.Index);
        }

        private void EditWord()
        {
            var it = Sel; if (it == null) return;
            var w = Ask("修改词", "输入新词：", it.Text);
            if (string.IsNullOrWhiteSpace(w) || w == it.Text) return;
            Edit(it.Category, ws => { if (it.Index < ws.Count) ws[it.Index] = w; }, it.Index);
        }

        private void Move(int d)
        {
            var it = Sel; if (it == null) return;
            if (_searching) { _status.Text = "搜索状态下不能移动，请先清空搜索。"; return; }
            int j = it.Index + d;
            Edit(it.Category, ws =>
            {
                if (j < 0 || j >= ws.Count) { j = it.Index; return; }
                var t = ws[j]; ws[j] = ws[it.Index]; ws[it.Index] = t;
            }, j);
            _words.ScrollIntoView(_words.SelectedItem);
        }

        // ---------------- 分类操作 ----------------
        private void NewCategory()
        {
            var n = Ask("新增分类", "名称：", "");
            if (n == null) return;
            if (!WordStore.ValidName(n)) { MessageBox.Show(this, "名称无效。", "常用词库"); return; }
            try
            {
                Directory.CreateDirectory(WordStore.Root);
                var p = WordStore.PathOf(n);
                if (File.Exists(p)) { MessageBox.Show(this, "分类已存在。", "常用词库"); return; }
                File.WriteAllBytes(p, new byte[0]);
                LoadCategories(n);
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "常用词库"); }
        }

        private void DeleteCategory()
        {
            var c = CurCat; if (c == null) return;
            if (MessageBox.Show(this, $"删除分类「{c}」及其全部词？", "删除分类", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
            try { File.Delete(WordStore.PathOf(c)); LoadCategories(null); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "常用词库"); }
        }

        private void RenameCategory()
        {
            var c = CurCat; if (c == null) return;
            var n = Ask("分类改名", "新名称：", c);
            if (n == null || n == c) return;
            if (!WordStore.ValidName(n)) { MessageBox.Show(this, "名称无效。", "常用词库"); return; }
            try
            {
                if (File.Exists(WordStore.PathOf(n))) { MessageBox.Show(this, "分类已存在。", "常用词库"); return; }
                File.Move(WordStore.PathOf(c), WordStore.PathOf(n));
                LoadCategories(n);
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "常用词库"); }
        }

        private void ChooseRoot()
        {
            var r = Ask("库目录", "常用词库根目录（每个 .txt 为一个分类）：", WordStore.Root);
            if (string.IsNullOrWhiteSpace(r)) return;
            WordLibClass.Settings.Root = r.Trim(); WordLibClass.Settings.Save();
            LoadCategories(null);
        }

        private string Ask(string title, string label, string init)
        {
            var w = new WpfWindow
            {
                Title = title, Owner = this, Width = 420, SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
            };
            WordTheme.Merge(w);
            var sp = new StackPanel { Margin = new Thickness(14) };
            sp.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 4) });
            var tb = new TextBox { Text = init, Height = 28, VerticalContentAlignment = VerticalAlignment.Center };
            WordTheme.Style(w, tb, "NormalTextBox");
            sp.Children.Add(tb);
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            var ok = new Button { Content = "确定", MinWidth = 72, Height = 28, Margin = new Thickness(0, 0, 6, 0), IsDefault = true };
            var cancel = new Button { Content = "取消", MinWidth = 72, Height = 28, IsCancel = true };
            WordTheme.Style(w, ok, "NormalButtonStyle"); WordTheme.Style(w, cancel, "NormalButtonStyle");
            ok.Click += (s, e) => w.DialogResult = true;
            row.Children.Add(ok); row.Children.Add(cancel);
            sp.Children.Add(row);
            w.Content = sp;
            w.Loaded += (s, e) => { tb.Focus(); tb.SelectAll(); };
            return w.ShowDialog() == true ? tb.Text.Trim() : null;
        }
    }

    // ========================================================================
    internal static class WordHeaderView
    {
        public static System.Windows.Controls.UserControl Create(WordLibClass ext)
        {
            var root = new System.Windows.Controls.UserControl();
            WordTheme.Merge(root);
            var grid = new Grid();
            root.Content = grid;
            var mi = new MenuItem { HorizontalContentAlignment = HorizontalAlignment.Stretch };
            mi.Click += (s, e) => { try { Class.CommandClick.SendCommand(WordLibClass.ShowCommand, true); } catch { } };
            mi.Icon = new Border { Width = 16, Height = 16, Background = new DrawingBrush(WordIcon.Drawing) { Stretch = Stretch.Uniform } };
            mi.Header = new TextBlock { Text = ext.Name, VerticalAlignment = VerticalAlignment.Center };
            grid.Children.Add(mi);
            return root;
        }
    }

    internal class WordSettingsView : System.Windows.Controls.UserControl
    {
        public WordSettingsView()
        {
            // 统一主题：自包含主题包（B 打底）+ 宿主字典（A 增强）
            global::DuotabUi.UiKit.MergeTheme(this);
            WordTheme.Merge(this);
            var sp = new StackPanel { Margin = new Thickness(12) };
            sp.Children.Add(new TextBlock { Text = "常用词库根目录（每个 *.txt = 一个分类，每行一个词）：", Margin = new Thickness(0, 0, 0, 4) });
            var row = new DockPanel();
            var tb = new TextBox { Text = WordLibClass.Settings.Root, Height = 28, VerticalContentAlignment = VerticalAlignment.Center };
            WordTheme.Style(this, tb, "NormalTextBox");
            var fb = new TextBlock { Foreground = Brushes.Gray, Margin = new Thickness(0, 6, 0, 0) };
            var apply = new Button { Content = "应用", MinWidth = 60, Height = 28, Margin = new Thickness(6, 0, 0, 0) };
            WordTheme.Style(this, apply, "NormalButtonStyle");
            apply.Click += (s, e) =>
            {
                WordLibClass.Settings.Root = tb.Text.Trim();
                WordLibClass.Settings.Save();
                fb.Text = Directory.Exists(WordLibClass.Settings.Root) ? "已生效。" : "已保存，但目录不存在。";
            };
            DockPanel.SetDock(apply, Dock.Right);
            row.Children.Add(apply);
            row.Children.Add(tb);
            sp.Children.Add(row);
            sp.Children.Add(fb);
            sp.Children.Add(new TextBlock { Text = "快捷命令（打开常用词库面板）：", Margin = new Thickness(0, 14, 0, 4) });
            var crow = new DockPanel();
            var ctb = new TextBox { Text = WordLibClass.ShowCommand, Width = 140, Height = 28, VerticalContentAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
            WordTheme.Style(this, ctb, "NormalTextBox");
            var cfb = new TextBlock { Foreground = Brushes.Gray, Margin = new Thickness(0, 6, 0, 0) };
            var capply = new Button { Content = "应用", MinWidth = 60, Height = 28, Margin = new Thickness(6, 0, 0, 0) };
            var creset = new Button { Content = "恢复默认", MinWidth = 72, Height = 28, Margin = new Thickness(6, 0, 0, 0) };
            WordTheme.Style(this, capply, "NormalButtonStyle"); WordTheme.Style(this, creset, "NormalButtonStyle");
            void ApplyCmd(string v)
            {
                var err = WordLibClass.ChangeCommand(v);
                ctb.Text = WordLibClass.ShowCommand;
                cfb.Text = err ?? ("已生效：在命令行输入 " + WordLibClass.ShowCommand + " 打开面板。");
            }
            capply.Click += (s, e) => ApplyCmd(ctb.Text);
            creset.Click += (s, e) => ApplyCmd(WordLibClass.DefaultCommand);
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

    internal static class WordIcon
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
            Add("M3,2 L17,2 L17,22 L3,22 Z", "#F5F5F5");
            Add("M5,6 L15,6 L15,7.5 L5,7.5 Z M5,10 L15,10 L15,11.5 L5,11.5 Z M5,14 L12,14 L12,15.5 L5,15.5 Z", "#4A90D9");
            Add("M17.5,13 A3.5,3.5 0 1 1 17.49,13 Z M20,19 L23,22.5", "#FFC53D");
            g.Freeze(); _g = g;
            var img = new DrawingImage(g); img.Freeze(); _img = img;
        }
    }
}
