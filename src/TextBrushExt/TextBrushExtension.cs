// ============================================================================
//  TextBrushExt —— 文字刷（移植 brush.lsp 的 Text-brush，原快捷键 4S）
//  命令：TEXTBRUSH（别名 4S），注册在 "Duotab" 组，(CommandFlags)0
//  流程：nentsel 选源文字（回车/空选沿用上次）→ 循环选目标（点选穿透块，框选逐个）
// ============================================================================

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;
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

namespace TextBrushExt
{
    internal static class Trace
    {
        private static readonly string P =
            System.IO.Path.Combine(System.IO.Path.GetTempPath(), "TextBrushExt_trace.log");
        public static void Log(string msg, Exception ex = null)
        {
            try
            {
                System.IO.File.AppendAllText(P, $"{DateTime.Now:HH:mm:ss.fff}  {msg}" +
                    (ex != null ? "\n    " + ex : "") + "\n", System.Text.Encoding.UTF8);
            }
            catch { }
        }
    }

    /// <summary>COM 动态属性读写（天正 TCH_* 等），全部 try/catch。</summary>
    internal static class Com
    {
        public static string Get(object o, string name)
        {
            try { return o?.GetType().InvokeMember(name, BindingFlags.GetProperty, null, o, null)?.ToString(); }
            catch (Exception ex) { Trace.Log("COM Get " + name, ex); return null; }
        }
        public static bool Set(object o, string name, string val)
        {
            try { o.GetType().InvokeMember(name, BindingFlags.SetProperty, null, o, new object[] { val ?? "" }); return true; }
            catch (Exception ex) { Trace.Log("COM Set " + name, ex); return false; }
        }
        public static void Call(object o, string name)
        {
            try { o?.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, o, null); }
            catch (Exception ex) { Trace.Log("COM Call " + name, ex); }
        }
    }

    internal static class MText2Text
    {
        /// <summary>移植明经 mtext2text：去 MTEXT 格式符。</summary>
        public static string Strip(string s)
        {
            if (string.IsNullOrEmpty(s)) return s ?? "";
            s = s.Replace("\\\\", "\u0001").Replace("\\{", "\u0002").Replace("\\}", "\u0003");
            s = Regex.Replace(s, @"\\pi(.[^;]*);", "");
            s = Regex.Replace(s, @"\\pt(.[^;]*);", "");
            s = Regex.Replace(s, @"\\S(.[^;]*)(\^|#|\\)(.[^;]*);", "");
            s = Regex.Replace(s, @"(\\F|\\f|\\C|\\H|\\T|\\Q|\\W|\\A)(.[^;]*);", "");
            s = Regex.Replace(s, @"(\\L|\\O|\\l|\\o)", "");
            s = Regex.Replace(s, @"\\~", "");
            s = Regex.Replace(s, @"\\P", "");
            s = Regex.Replace(s, "\n", "");
            s = s.Replace("{", "").Replace("}", "");
            return s.Replace("\u0001", "\\").Replace("\u0002", "{").Replace("\u0003", "}");
        }
    }

    public class TextBrushClass : IDTExtension, INotifyPropertyChanged
    {
        private static int _live;
        private static TextBrushClass _current;
        private static void BrushCmd() => _current?.RunBrush();

        public const string MainCommand = "TEXTBRUSH";
        private const string Filter =
            "*TEXT,TCH_DRAWINGNAME,TCH_ELEVATION,INSERT,ATTDEF,ATTRIB,TCH_MULTILEADER,TCH_ARROW,MULTILEADER";

        // 上次源文字（跨命令沿用）
        private static string _srcText = "";
        private static string _srcText2 = "";
        private static string _srcType = "";
        private static bool _running;

        public string Guid => "3C9A7E51-6B2D-4F18-A0C4-9D7E2B15F8A6";
        public Version LimitedVersion => new Version("4.0.0.0");
        public Version Version => new Version("1.0.0.0");
        public string Name => "文字刷";
        public string Description => "选源文字 → 连续点选/框选目标文字刷成相同内容（TEXT/MTEXT/属性/多重引线/天正文字等，可穿透块）。命令 TEXTBRUSH / 4S。";
        public string Author => "OranceTools 移植";
        public string Copyright => "Ⓒ2026";
        public string Url => "";
        public UserControl HeaderView => null;
        public UserControl SettingView
        {
            get
            {
                try { return new SettingsView(this); }
                catch (Exception ex) { Trace.Log("SettingView 异常", ex); return null; }
            }
        }

        private ExtensionSettings _settings;
        private readonly string _settingsPath = ExtensionSettings.DefaultPath;
        internal ExtensionSettings GetSettings() => _settings = ExtensionSettings.Load(_settingsPath);
        internal string ApplyAlias(string alias)
        {
            _settings = ExtensionSettings.Load(_settingsPath);
            _settings.CommandAlias = ExtensionSettings.NormalizeAlias(alias);
            _settings.Save(_settingsPath);
            QuickCommand.Register(_settings.CommandAlias, BrushCmd, force: true);
            return _settings.CommandAlias;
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

        public TextBrushClass()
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
            try { Utils.AddCommand("Duotab", MainCommand, MainCommand, (CommandFlags)0, new CommandCallback(BrushCmd)); }
            catch (Exception ex) { Trace.Log("注册 TEXTBRUSH 异常", ex); }
            try { _settings = ExtensionSettings.Load(_settingsPath); QuickCommand.Register(_settings.CommandAlias, BrushCmd, force: true); }
            catch (Exception ex) { Trace.Log("注册别名异常", ex); }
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
                _current = null;
            }
        }

        // ======================= 命令上下文 =======================
        private void RunBrush()
        {
            if (_running) return;
            _running = true;
            Document doc = null;
            object acadDoc = null;
            ObjectId hiId = ObjectId.Null;
            try
            {
                doc = Application.DocumentManager.MdiActiveDocument;
                if (doc == null) return;
                var ed = doc.Editor;
                Trace.Log("TEXTBRUSH 开始");
                try { acadDoc = doc.GetType().InvokeMember("AcadDocument", BindingFlags.GetProperty, null, doc, null); } catch { }
                Com.Call(acadDoc, "StartUndoMark");

                // ---- 1. 选源文字 ----
                string prompt = string.IsNullOrEmpty(_srcText)
                    ? "\n请选择源文字(右键退出):"
                    : "\n请选择源文字: 默认:" + _srcText;
                var po = new PromptNestedEntityOptions(prompt) { AllowNone = true };
                var pr = ed.GetNestedEntity(po);
                if (pr.Status == PromptStatus.OK)
                {
                    if (!ReadSource(doc, pr.ObjectId))
                    {
                        ed.WriteMessage("\n所选对象不是可识别的文字。");
                        return;
                    }
                    hiId = pr.ObjectId;
                    Highlight(doc, hiId, true);
                }
                else if (pr.Status == PromptStatus.None || pr.Status == PromptStatus.Error)
                {
                    if (string.IsNullOrEmpty(_srcText) && string.IsNullOrEmpty(_srcText2)) return;
                }
                else return;

                // ---- 2. 循环刷目标 ----
                ed.WriteMessage("\n请选择要修改内容的文字:");
                var filter = new SelectionFilter(new[] { new TypedValue((int)DxfCode.Start, Filter) });
                int count = 0;
                while (true)
                {
                    ed.WriteMessage("\n文字内容将被刷成:" + _srcText);
                    var so = new PromptSelectionOptions { SingleOnly = true, MessageForAdding = "\n选择目标文字(回车结束):" };
                    var sr = ed.GetSelection(so, filter);
                    if (sr.Status != PromptStatus.OK) break;
                    var ss = sr.Value;
                    try
                    {
                        if (ss.Count == 1 && ss[0].SelectionMethod == SelectionMethod.PickPoint)
                            count += BrushPicked(doc, ss[0]);
                        else
                            foreach (SelectedObject so2 in ss)
                                if (so2 != null) count += BrushOne(doc, so2.ObjectId, null);
                    }
                    catch (Exception ex)
                    {
                        Trace.Log("刷目标异常", ex);
                        ed.WriteMessage("\n修改失败：" + ex.Message);
                    }
                    ed.UpdateScreen();
                }
                ed.WriteMessage($"\n文字刷完成，共修改 {count} 处。");
            }
            catch (Exception ex)
            {
                Trace.Log("RunBrush 异常", ex);
                try { doc?.Editor.WriteMessage("\n文字刷出错：" + ex.Message); } catch { }
            }
            finally
            {
                try { if (!hiId.IsNull) Highlight(doc, hiId, false); } catch { }
                Com.Call(acadDoc, "EndUndoMark");
                _running = false;
                Trace.Log("TEXTBRUSH 结束");
            }
        }

        private static string DxfOf(DBObject o)
        {
            try { return o.GetRXClass().DxfName?.ToUpperInvariant() ?? ""; } catch { return ""; }
        }

        private static void Highlight(Document doc, ObjectId id, bool on)
        {
            try
            {
                using (doc.LockDocument())
                using (var tr = doc.TransactionManager.StartOpenCloseTransaction())
                {
                    if (tr.GetObject(id, OpenMode.ForRead) is Entity e) { if (on) e.Highlight(); else e.Unhighlight(); }
                    tr.Commit();
                }
            }
            catch (Exception ex) { Trace.Log("Highlight", ex); }
        }

        /// <summary>读取源文字内容。</summary>
        private static bool ReadSource(Document doc, ObjectId id)
        {
            using (var tr = doc.TransactionManager.StartTransaction())
            {
                var o = tr.GetObject(id, OpenMode.ForRead);
                string type = DxfOf(o);
                string t1 = null, t2 = "";
                switch (o)
                {
                    case AttributeDefinition ad: t1 = ad.Tag; break;
                    case AttributeReference ar: t1 = ar.TextString; break;
                    case DBText dt: t1 = dt.TextString; break;
                    case MText mt: t1 = mt.Contents; break;
                    case MLeader ml:
                        try { t1 = ml.MText?.Contents; } catch { }
                        break;
                    default:
                        object com = null;
                        try { com = o.AcadObject; } catch { }
                        switch (type)
                        {
                            case "TCH_TEXT":
                            case "TCH_ELEVATION": t1 = Com.Get(com, "Text"); break;
                            case "TCH_DRAWINGNAME": t1 = Com.Get(com, "NameText"); break;
                            case "TCH_MULTILEADER": t1 = Com.Get(com, "UpText"); t2 = Com.Get(com, "DownText") ?? ""; break;
                            case "TCH_ARROW": t1 = Com.Get(com, "Text"); t2 = Com.Get(com, "Text2") ?? ""; break;
                        }
                        break;
                }
                tr.Commit();
                if (t1 == null) return false;
                _srcType = type;
                _srcText = type == "MTEXT" ? MText2Text.Strip(t1) : t1;
                _srcText2 = t2;
                Trace.Log($"源文字 [{type}] {_srcText} / {_srcText2}");
                return true;
            }
        }

        /// <summary>点选：按拾取点 nentselp 穿透块。</summary>
        private int BrushPicked(Document doc, SelectedObject so)
        {
            var ed = doc.Editor;
            if (so is PickPointSelectedObject pso)
            {
                Point3d wcs = pso.PickPoint.PointOnLine;
                Point3d ucs = wcs.TransformBy(ed.CurrentUserCoordinateSystem.Inverse());
                var opt = new PromptNestedEntityOptions("")
                {
                    NonInteractivePickPoint = ucs,
                    UseNonInteractivePickPoint = true,
                };
                var r = ed.GetNestedEntity(opt);
                if (r.Status == PromptStatus.OK)
                    return BrushOne(doc, r.ObjectId, r.GetContainers());
            }
            return BrushOne(doc, so.ObjectId, null);
        }

        /// <summary>按类型改内容；containers 非空时刷新所在块参照。</summary>
        private int BrushOne(Document doc, ObjectId id, ObjectId[] containers)
        {
            int n = 0;
            using (doc.LockDocument())
            using (var tr = doc.TransactionManager.StartTransaction())
            {
                var o = tr.GetObject(id, OpenMode.ForWrite);
                string type = DxfOf(o);
                string s = _srcText ?? "";
                try
                {
                    switch (o)
                    {
                        case AttributeDefinition ad: ad.Tag = s; n = 1; break;   // ATTDEF 改标记
                        case AttributeReference ar: ar.TextString = s; n = 1; break; // ATTRIB 改默认
                        case DBText dt: dt.TextString = s; n = 1; break;
                        case MText mt: mt.Contents = s; n = 1; break;
                        case MLeader ml:
                            var m = ml.MText;
                            if (m != null) { m.Contents = s; ml.MText = m; n = 1; }
                            break;
                        default:
                            object com = null;
                            try { com = o.AcadObject; } catch { }
                            switch (type)
                            {
                                case "TCH_TEXT":
                                case "TCH_ELEVATION": n = Com.Set(com, "Text", s) ? 1 : 0; break;
                                case "TCH_DRAWINGNAME": n = Com.Set(com, "NameText", s) ? 1 : 0; break;
                                case "TCH_MULTILEADER":
                                    n = Com.Set(com, "UpText", s) ? 1 : 0;
                                    Com.Set(com, "DownText", _srcText2);
                                    break;
                                case "TCH_ARROW":
                                    n = Com.Set(com, "Text", s) ? 1 : 0;
                                    Com.Set(com, "Text2", _srcText2);
                                    break;
                            }
                            break;
                    }
                }
                catch (Exception ex)
                {
                    Trace.Log($"修改 [{type}] 失败", ex);
                    doc.Editor.WriteMessage($"\n[{type}] 修改失败：{ex.Message}");
                }

                if (n > 0 && containers != null)
                {
                    foreach (var cid in containers)
                    {
                        try
                        {
                            if (tr.GetObject(cid, OpenMode.ForWrite) is BlockReference br)
                                br.RecordGraphicsModified(true);
                        }
                        catch (Exception ex) { Trace.Log("刷新块参照", ex); }
                    }
                }
                tr.Commit();
            }
            if (n > 0 && containers != null && containers.Length > 0)
            {
                // 块定义被改：其余同名块参照也需重生成
                try { doc.Editor.Regen(); } catch { }
            }
            return n;
        }
    }

    // ======================= 设置 =======================
    [DataContract]
    public class ExtensionSettings
    {
        public const string DefaultAlias = "4S";
        [DataMember] public string CommandAlias { get; set; } = DefaultAlias;

        public static string DefaultPath
        {
            get
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TextBrushExt");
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
            s.CommandAlias = NormalizeAlias(s.CommandAlias);
            return s;
        }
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
            if (alias == TextBrushClass.MainCommand) return;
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
        public static readonly SolidColorBrush Sub = Fz(0x80, 0x80, 0x80);
        public static readonly SolidColorBrush Red = Fz(0xD1, 0x34, 0x38);
        public static readonly SolidColorBrush Bg = Fz(0xFB, 0xFB, 0xFB);
        public static readonly SolidColorBrush Border = Fz(0xE5, 0xE5, 0xE5);
        private static SolidColorBrush Fz(byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromRgb(r, g, b)); x.Freeze(); return x; }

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
    }

    // ======================= Duotab 扩展设置页 =======================
    public class SettingsView : UserControl
    {
        private readonly TextBrushClass _ext;
        private TextBox _alias;
        private readonly TextBlock _fb = new TextBlock { Margin = new Thickness(0, 4, 0, 0) };

        public SettingsView(TextBrushClass ext)
        {
            // 统一主题：自包含主题包（B 打底）+ 宿主字典（A 增强）
            global::DuotabUi.UiKit.MergeTheme(this);
            _ext = ext;
            try
            {
                DuotabTheme.Merge(this);
                var s = ext.GetSettings();
                var root = new StackPanel { Margin = new Thickness(4) };
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
                row.Children.Add(DuotabTheme.Label("快捷命令：", 72));
                _alias = new TextBox { Width = 120, Height = 28, Text = s.CommandAlias ?? ExtensionSettings.DefaultAlias, VerticalContentAlignment = VerticalAlignment.Center };
                DuotabTheme.ApplyStyle(this, _alias, "NormalTextBox");
                row.Children.Add(_alias);
                var apply = DuotabTheme.MakeButton(this, "应用", 64);
                apply.Click += (o, e) => Apply();
                row.Children.Add(apply);
                root.Children.Add(row);
                root.Children.Add(new TextBlock { Text = "主命令 " + TextBrushClass.MainCommand + " 始终可用；别名默认 4S。", Foreground = DuotabTheme.Sub, FontSize = 11 });
                root.Children.Add(_fb);
                Content = root;
            }
            catch (Exception ex) { Trace.Log("SettingsView 异常", ex); }
        }

        private void Apply()
        {
            try
            {
                string a = _ext.ApplyAlias(_alias.Text);
                _alias.Text = a;
                _fb.Foreground = DuotabTheme.Blue;
                _fb.Text = $"已生效：命令 {TextBrushClass.MainCommand}" + (a != TextBrushClass.MainCommand ? $" / {a}" : "") + "。";
            }
            catch (Exception ex) { Trace.Log("Apply 异常", ex); _fb.Foreground = DuotabTheme.Red; _fb.Text = "应用失败：" + ex.Message; }
        }
    }

    // ======================= 图标：刷子 + 文字 T =======================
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
            // 24×24 透明底，固定边界
            var bg = new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 24, 24)));
            bg.Freeze(); g.Children.Add(bg);
            Add(g, "M2,2 L13,2 L13,5 L9,5 L9,15 L6,15 L6,5 L2,5 Z", "#2C6CB0", null);          // 文字 T
            Add(g, "M19,4 L22,7 L15,14 L12,11 Z", "#4A90D9", "#2C6CB0");                    // 刷柄
            Add(g, "M12,11 L15,14 L12,19 L5,22 L8,15 Z", "#FFC53D", "#B8860B");             // 刷毛
            g.Freeze(); _g = g;
            var img = new DrawingImage(g); img.Freeze(); _img = img;
        }

        private static void Add(DrawingGroup g, string data, string fill, string stroke)
        {
            var geo = Geometry.Parse(data); geo.Freeze();
            var br = new SolidColorBrush((Color)ColorConverter.ConvertFromString(fill)); br.Freeze();
            Pen pen = null;
            if (stroke != null)
            {
                var sb = new SolidColorBrush((Color)ColorConverter.ConvertFromString(stroke)); sb.Freeze();
                pen = new Pen(sb, 0.8); pen.Freeze();
            }
            var d = new GeometryDrawing(br, pen, geo); d.Freeze(); g.Children.Add(d);
        }
    }
}
