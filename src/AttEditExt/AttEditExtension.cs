// ============================================================================
//  AttEditExt —— 批量改块属性（移植 LISP 31ATF 批量改块属性 v1.1 by LPACMQ）
//  命令：ATFEDIT（固定）+ 快捷命令别名（默认 ATF，设置页可改，「应用」即生效）。
//  流程：点选源块（须带属性）→ 面板勾选要改的属性并编辑值 →
//        「修改」框选目标块（同名块 / 动态块有效名相同 / 名含 FRAME）→ 写入；
//        「匹配」重新点选源块；「默认」按原 LSP 默认勾选 1-5、8-10、12。
//  面板只收集数据；所有 Editor 调用都在命令回调里（模态窗关闭后）执行。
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
using System.Windows.Threading;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Internal;
using Autodesk.AutoCAD.Runtime;
using Duotab.Class;
using Duotab.DocumentTab;
using Duotab.FucPackage;
using Duotab.ViewModel;
using Application = Autodesk.AutoCAD.ApplicationServices.Application;
using Exception = System.Exception;
using Path = System.IO.Path;

namespace AttEditExt
{
    internal static class Trace
    {
        private static readonly string LogPath = Path.Combine(Path.GetTempPath(), "AttEditExt_trace.log");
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
    //  设置：%LocalAppData%\AttEditExt\settings.json
    // ========================================================================
    [DataContract]
    public class ExtensionSettings
    {
        public const string DefaultAlias = "ATF";
        [DataMember] public string CommandAlias { get; set; } = DefaultAlias;
        /// <summary>「默认」按钮勾选的属性序号（1 起），对应原 LSP。</summary>
        [DataMember] public string DefaultChecks { get; set; } = "1,2,3,4,5,8,9,10,12";

        public static string DefaultPath
        {
            get
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AttEditExt");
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

        public HashSet<int> DefaultCheckSet()
        {
            var set = new HashSet<int>();
            foreach (var p in (DefaultChecks ?? "").Split(new[] { ',', '，', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries))
                if (int.TryParse(p.Trim(), out int n) && n > 0) set.Add(n);
            return set;
        }

        public void Save(string path)
        {
            using (var ms = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(ExtensionSettings)).WriteObject(ms, this);
                File.WriteAllText(path, Encoding.UTF8.GetString(ms.ToArray()));
            }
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
            catch (Exception ex) { Trace.Log("读取设置失败，回退默认", ex); s = null; }
            if (s == null) s = new ExtensionSettings();
            s.CommandAlias = NormalizeAlias(s.CommandAlias);
            if (s.DefaultChecks == null) s.DefaultChecks = "1,2,3,4,5,8,9,10,12";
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
            if (string.Equals(alias, AttEditClass.MainCommand, StringComparison.OrdinalIgnoreCase))
            {
                if (_currentAlias != null && _currentAlias != alias)
                    try { Utils.RemoveCommand("Duotab", _currentAlias); } catch { }
                _currentAlias = null;
                return;
            }
            if (_currentAlias != null) try { Utils.RemoveCommand("Duotab", _currentAlias); } catch { }
            try { Utils.RemoveCommand("Duotab", alias); } catch { }
            _currentAlias = null;
            Utils.AddCommand("Duotab", alias, alias, (CommandFlags)0, new CommandCallback(Invoke));
            _currentAlias = alias;
            Trace.Log("注册快捷命令 " + alias);
            try { Application.DocumentManager.MdiActiveDocument?.Editor.WriteMessage($"\n批量改块属性：快捷命令 {alias} 已生效。"); } catch { }
        }

        private static void Invoke()
        {
            try { _onInvoke?.Invoke(); } catch (Exception ex) { Trace.Log("别名回调异常", ex); }
        }

        public static void Unregister()
        {
            if (_currentAlias == null) return;
            try { Utils.RemoveCommand("Duotab", _currentAlias); } catch { }
            _currentAlias = null;
        }
    }

    // ========================================================================
    //  数据模型
    // ========================================================================
    public class AttItem
    {
        public string Tag { get; set; }
        public string Value { get; set; }
        public bool Checked { get; set; }
    }

    public enum DialogResultKind { Cancel, Ok, Match, Modify }

    public class AttSource
    {
        public string BlockName;      // 实际块名（匿名可能为 *U12）
        public string EffectiveName;  // 有效名（动态块）
        public List<AttItem> Items = new List<AttItem>();
        public bool AllChecked;
    }

    // ========================================================================
    //  扩展入口
    // ========================================================================
    public class AttEditClass : IDTExtension, INotifyPropertyChanged
    {
        private static int _live;
        private static AttEditClass _current;
        private static void MainCmd() => _current?.Run();

        internal const string MainCommand = "ATFEDIT";
        private readonly string _settingsPath = ExtensionSettings.DefaultPath;
        private ExtensionSettings _settings;

        /// <summary>会话内记忆（同原 LSP 的 *_bak20180503 变量）：按序号记勾选与值。</summary>
        private static readonly Dictionary<int, bool> _memChecks = new Dictionary<int, bool>();
        private static Point? _winPos;

        public AttEditClass()
        {
            _live++; _current = this;
            Trace.Log($"================ 新实例 ctor (_live={_live}) ================");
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
                Utils.AddCommand("Duotab", MainCommand, MainCommand, (CommandFlags)0, new CommandCallback(MainCmd));
                Trace.Log("注册命令 " + MainCommand);
            }
            catch (Exception ex) { Trace.Log("注册命令失败", ex); }
            try { QuickCommand.Register(_settings.CommandAlias, MainCmd); }
            catch (Exception ex) { Trace.Log("注册别名失败", ex); }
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

        internal string ApplySettings(string rawAlias, string defaultChecks)
        {
            if (_settings == null) _settings = ExtensionSettings.Load(_settingsPath);
            _settings.CommandAlias = ExtensionSettings.NormalizeAlias(rawAlias);
            _settings.DefaultChecks = defaultChecks ?? "";
            _settings.Save(_settingsPath);
            QuickCommand.Register(_settings.CommandAlias, MainCmd, force: true);
            return _settings.CommandAlias;
        }

        // ---------------- 命令上下文主流程 ----------------
        private void Run()
        {
            Document doc = null;
            try
            {
                doc = Application.DocumentManager.MdiActiveDocument;
                if (doc == null) return;
                var ed = doc.Editor;
                Trace.Log("Run 开始");

                AttSource src = PickSource(doc);
                while (src != null)
                {
                    var kind = ShowDialog(src);
                    Trace.Log("对话框返回 " + kind);
                    if (kind == DialogResultKind.Match) { var s2 = PickSource(doc); if (s2 != null) src = s2; continue; }
                    if (kind == DialogResultKind.Modify) { ModifyTargets(doc, src); continue; }
                    break; // Ok / Cancel
                }
            }
            catch (Exception ex)
            {
                Trace.Log("Run 异常", ex);
                try { doc?.Editor.WriteMessage("\n执行失败：" + ex.Message); } catch { }
            }
        }

        private AttSource PickSource(Document doc)
        {
            var ed = doc.Editor;
            var opt = new PromptEntityOptions("\n选取源属性块：");
            opt.SetRejectMessage("\n请选择带属性的块参照。");
            opt.AddAllowedClass(typeof(BlockReference), true);
            while (true)
            {
                var res = ed.GetEntity(opt);
                if (res.Status != PromptStatus.OK) return null;
                using (doc.LockDocument())
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    var br = tr.GetObject(res.ObjectId, OpenMode.ForRead) as BlockReference;
                    if (br == null || br.AttributeCollection.Count == 0)
                    {
                        ed.WriteMessage("\n所选块没有属性，请重选。");
                        continue;
                    }
                    var src = new AttSource { BlockName = br.Name, EffectiveName = EffectiveName(br, tr) };
                    foreach (ObjectId aid in br.AttributeCollection)
                    {
                        if (tr.GetObject(aid, OpenMode.ForRead) is AttributeReference ar)
                            src.Items.Add(new AttItem
                            {
                                Tag = ar.Tag,
                                Value = ar.IsMTextAttribute ? ar.MTextAttribute.Contents : ar.TextString
                            });
                    }
                    for (int i = 0; i < src.Items.Count; i++)
                        src.Items[i].Checked = _memChecks.TryGetValue(i + 1, out bool c) && c;
                    tr.Commit();
                    Trace.Log($"源块 {src.EffectiveName}({src.BlockName}) 属性 {src.Items.Count}");
                    return src;
                }
            }
        }

        private static string EffectiveName(BlockReference br, Transaction tr)
        {
            try
            {
                var id = br.IsDynamicBlock ? br.DynamicBlockTableRecord : br.BlockTableRecord;
                return ((BlockTableRecord)tr.GetObject(id, OpenMode.ForRead)).Name;
            }
            catch { return br.Name; }
        }

        private DialogResultKind ShowDialog(AttSource src)
        {
            var win = new AttEditWindow(src, _settings ?? GetSettings());
            if (_winPos.HasValue)
            {
                win.WindowStartupLocation = WindowStartupLocation.Manual;
                win.Left = _winPos.Value.X; win.Top = _winPos.Value.Y;
            }
            try { Application.ShowModalWindow(Application.MainWindow.Handle, win, false); }
            catch (Exception ex) { Trace.Log("ShowModalWindow 异常", ex); return DialogResultKind.Cancel; }
            _winPos = new Point(win.Left, win.Top);
            if (win.Result != DialogResultKind.Cancel)
                for (int i = 0; i < src.Items.Count; i++) _memChecks[i + 1] = src.Items[i].Checked;
            return win.Result;
        }

        private void ModifyTargets(Document doc, AttSource src)
        {
            var ed = doc.Editor;
            ed.WriteMessage("\n★修改块参照属性");
            var changes = src.Items.Where(x => src.AllChecked || x.Checked).ToList();
            if (changes.Count == 0) { ed.WriteMessage("\n未勾选任何属性。"); return; }

            var filter = new SelectionFilter(new[] { new TypedValue(0, "INSERT") });
            var pso = new PromptSelectionOptions { MessageForAdding = $"\n选择要修改的块（{src.EffectiveName} / 名含 FRAME）：" };
            var sel = ed.GetSelection(pso, filter);
            if (sel.Status != PromptStatus.OK) return;

            int count = 0;
            using (doc.LockDocument())
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                foreach (var id in sel.Value.GetObjectIds())
                {
                    try
                    {
                        if (!(tr.GetObject(id, OpenMode.ForRead) is BlockReference br)) continue;
                        string eff = EffectiveName(br, tr);
                        bool match = string.Equals(br.Name, src.BlockName, StringComparison.OrdinalIgnoreCase)
                                  || string.Equals(eff, src.EffectiveName, StringComparison.OrdinalIgnoreCase)
                                  || br.Name.IndexOf("FRAME", StringComparison.OrdinalIgnoreCase) >= 0
                                  || eff.IndexOf("FRAME", StringComparison.OrdinalIgnoreCase) >= 0;
                        if (!match) continue;
                        bool any = false;
                        foreach (ObjectId aid in br.AttributeCollection)
                        {
                            if (!(tr.GetObject(aid, OpenMode.ForRead) is AttributeReference ar)) continue;
                            var c = changes.FirstOrDefault(x => string.Equals(x.Tag, ar.Tag, StringComparison.OrdinalIgnoreCase));
                            if (c == null) continue;
                            ar.UpgradeOpen();
                            if (ar.IsMTextAttribute)
                            {
                                var mt = ar.MTextAttribute; mt.Contents = c.Value ?? ""; ar.MTextAttribute = mt; ar.UpdateMTextAttribute();
                            }
                            else ar.TextString = c.Value ?? "";
                            any = true;
                        }
                        if (any) { br.UpgradeOpen(); br.RecordGraphicsModified(true); count++; }
                    }
                    catch (Exception ex) { Trace.Log("修改单块失败", ex); }
                }
                tr.Commit();
            }
            ed.WriteMessage($"\n已修改 {count} 个块参照。");
            Trace.Log($"修改完成 {count}");
        }

        // ---------------- IDTExtension 元数据 ----------------
        public string Guid => "7C1E4A92-5B3D-4F08-9A6E-2D8B1F3C5E47";
        public Version LimitedVersion => new Version("4.0.0.0");
        public Version Version => new Version("1.1.0.0");
        public string Name => "批量改块属性";
        public string Description => "点选源属性块，勾选属性并编辑后批量写入同名块（ATFEDIT / 快捷命令默认 ATF）";
        public string Author => "OranceTools（原 LSP：LPACMQ）";
        public string Copyright => "Ⓒ2026";
        public string Url => "";
        public UserControl HeaderView => null;
        public UserControl SettingView
        {
            get
            {
                try { return new SettingsView(this); }
                catch (Exception ex) { Trace.Log("SettingView 构建失败", ex); return null; }
            }
        }
        public RelayCommand Command => new RelayCommand((Action)delegate
        {
            try { Class.CommandClick.SendCommand(MainCommand, true); } catch (Exception ex) { Trace.Log("Command 异常", ex); }
        });
        public ImageSource Icon => IconFactory.Create();
        public DrawingGroup IconDrawing => IconFactory.Drawing;
        public string IconText { get; set; } = "";
        public string DxtFilePath { get; set; }
        public string Date { get; set; } = "2026/11/25";
        private bool _isEnabled = true;
        public bool IsEnabled { get => _isEnabled; set { _isEnabled = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsEnabled))); } }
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
    }

    // ========================================================================
    //  宿主样式：合并 Duotab 资源字典 + 静态回退
    // ========================================================================
    internal static class DuotabUi
    {
        public static readonly SolidColorBrush NormalBackground = Freeze(0xFB, 0xFB, 0xFB);
        public static readonly SolidColorBrush NormalBorder = Freeze(0xE5, 0xE5, 0xE5);
        public static readonly SolidColorBrush HoverBackground = Freeze(0xF6, 0xF6, 0xF6);
        public static readonly SolidColorBrush PressedBackground = Freeze(0xF0, 0xF0, 0xF0);
        public static readonly SolidColorBrush AppBackground = Freeze(0xFF, 0xFF, 0xFF);
        public static readonly SolidColorBrush Blue = Freeze(0x00, 0x63, 0xB1);
        public static readonly SolidColorBrush Red = Freeze(0xD1, 0x34, 0x38);
        public static readonly SolidColorBrush SubForeground = Freeze(0x80, 0x80, 0x80);
        public static readonly SolidColorBrush ForegroundBrush = Freeze(0x00, 0x00, 0x00);

        private static readonly string[] Dicts =
        {
            "FontDictonary", "VarDictionary", "TextBlockDictionary", "CheckBoxDictionary",
            "TextboxDictionary", "ButtonDictionary", "PathDictionary", "ComboBoxDictionary",
            "ComboBoxItemDictionary", "ScrollViewDictionary", "RadioButtonDictionary", "ContextMenu"
        };

        public static void Merge(FrameworkElement host)
        {
            global::DuotabUi.UiKit.MergeTheme(host); // 主题包（B）+ 宿主字典（A），单一真值在 shared/DuotabUi
        }

        /// <summary>宿主有该样式键就用，没有返回 false 走回退。</summary>
        public static bool TryStyle(FrameworkElement host, FrameworkElement el, string key)
        {
            try { if (host.TryFindResource(key) is Style s) { el.Style = s; return true; } } catch { }
            return false;
        }

        private static SolidColorBrush Freeze(byte r, byte g, byte b)
        {
            var x = new SolidColorBrush(Color.FromRgb(r, g, b)); x.Freeze(); return x;
        }

        private static ControlTemplate _buttonTemplate;
        private static ControlTemplate ButtonTemplate()
        {
            if (_buttonTemplate != null) return _buttonTemplate;
            var fBorder = new FrameworkElementFactory(typeof(Border), "Bd");
            fBorder.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            fBorder.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
            fBorder.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            fBorder.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
            fBorder.SetValue(UIElement.SnapsToDevicePixelsProperty, true);
            var fp = new FrameworkElementFactory(typeof(ContentPresenter));
            fp.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            fp.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            fBorder.AppendChild(fp);
            var t = new ControlTemplate(typeof(Button)) { VisualTree = fBorder };
            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BackgroundProperty, HoverBackground, "Bd"));
            t.Triggers.Add(hover);
            var pressed = new Trigger { Property = System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty, Value = true };
            pressed.Setters.Add(new Setter(Border.BackgroundProperty, PressedBackground, "Bd"));
            t.Triggers.Add(pressed);
            var dis = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            dis.Setters.Add(new Setter(Control.ForegroundProperty, global::DuotabUi.UiKit.WeakForeground));
            t.Triggers.Add(dis);
            t.Seal();
            return _buttonTemplate = t;
        }

        public static Button MakeButton(FrameworkElement host, string content, double width, string tip)
        {
            var b = new Button { Content = content, Width = width, Height = 28, FocusVisualStyle = null, ToolTip = tip };
            if (!TryStyle(host, b, "NormalButtonStyle"))
            {
                b.Template = ButtonTemplate();
                b.Foreground = ForegroundBrush; b.Background = NormalBackground; b.BorderBrush = NormalBorder;
            }
            return b;
        }

        public static TextBox MakeTextBox(FrameworkElement host, string text, double width)
        {
            var t = new TextBox { Text = text, Width = width, Height = 24, FocusVisualStyle = null, VerticalContentAlignment = VerticalAlignment.Center };
            if (!TryStyle(host, t, "NormalTextBox"))
            { t.Background = NormalBackground; t.BorderBrush = NormalBorder; }
            return t;
        }

        public static CheckBox MakeCheck(string text, bool isChecked)
            => new CheckBox { Content = text, IsChecked = isChecked, FocusVisualStyle = null, VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };

        public static TextBlock MakeLabel(string text)
            => new TextBlock { Text = text, FontSize = 12, Foreground = SubForeground, VerticalAlignment = VerticalAlignment.Center };
    }

    // ========================================================================
    //  主面板（仿原 DCL：属性复选 + 文本框；右侧 全选/默认/匹配/修改；确定/取消）
    // ========================================================================
    public class AttEditWindow : Window
    {
        public DialogResultKind Result { get; private set; } = DialogResultKind.Cancel;
        private readonly AttSource _src;
        private readonly ExtensionSettings _settings;
        private readonly List<(CheckBox cb, TextBox tb)> _rows = new List<(CheckBox, TextBox)>();
        private readonly CheckBox _all;
        private bool _syncing;

        public AttEditWindow(AttSource src, ExtensionSettings settings)
        {
            // 统一主题：自包含主题包（B 打底）+ 宿主字典（A 增强）
            global::DuotabUi.UiKit.MergeTheme(this);
            _src = src; _settings = settings;
            Title = "批量改块属性 v1.1";
            Width = 560; SizeToContent = SizeToContent.Height; MaxHeight = 720;
            ResizeMode = ResizeMode.CanResizeWithGrip;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = false;
            Background = DuotabUi.AppBackground;
            FontSize = 12;
            DuotabUi.Merge(this);
            Dispatcher.UnhandledException += (s, e) => { Trace.Log("面板未处理异常", e.Exception); e.Handled = true; };

            var root = new DockPanel { Margin = new Thickness(12), LastChildFill = true };

            // top：块名
            var head = new TextBlock
            {
                Text = $"块名：{src.EffectiveName}" + (src.EffectiveName != src.BlockName ? $"（{src.BlockName}）" : "") + $"    属性 {src.Items.Count} 个",
                FontSize = 13, Margin = new Thickness(0, 0, 0, 8), Foreground = DuotabUi.ForegroundBrush
            };
            DockPanel.SetDock(head, Dock.Top); root.Children.Add(head);

            // bottom：确定/取消
            var bottom = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
            var ok = DuotabUi.MakeButton(this, "确定", 72, "保存勾选与值并退出");
            ok.Click += (s, e) => Close(DialogResultKind.Ok);
            var cancel = DuotabUi.MakeButton(this, "取消", 72, "放弃本次编辑并退出");
            cancel.Margin = new Thickness(8, 0, 0, 0);
            cancel.Click += (s, e) => { Result = DialogResultKind.Cancel; Close(); };
            bottom.Children.Add(ok); bottom.Children.Add(cancel);
            DockPanel.SetDock(bottom, Dock.Bottom); root.Children.Add(bottom);

            // right：全选/默认/匹配/修改
            var side = new StackPanel { Margin = new Thickness(12, 0, 0, 0), Width = 86 };
            _all = DuotabUi.MakeCheck("全选", src.AllChecked);
            _all.Margin = new Thickness(0, 0, 0, 8);
            _all.Click += (s, e) => { bool v = _all.IsChecked == true; _syncing = true; foreach (var r in _rows) r.cb.IsChecked = v; _syncing = false; RefreshEnable(); };
            side.Children.Add(_all);
            var bDef = DuotabUi.MakeButton(this, "默认", 86, "按默认序号勾选（设置页可改）");
            bDef.Click += (s, e) => ApplyDefault();
            var bMatch = DuotabUi.MakeButton(this, "匹配", 86, "重新点选源属性块");
            bMatch.Margin = new Thickness(0, 6, 0, 0);
            bMatch.Click += (s, e) => Close(DialogResultKind.Match);
            var bMod = DuotabUi.MakeButton(this, "修改", 86, "框选目标块，写入已勾选属性");
            bMod.Margin = new Thickness(0, 6, 0, 0); bMod.Height = 40; bMod.FontWeight = FontWeights.SemiBold;
            bMod.Click += (s, e) => Close(DialogResultKind.Modify);
            side.Children.Add(bDef); side.Children.Add(bMatch); side.Children.Add(bMod);
            DockPanel.SetDock(side, Dock.Right); root.Children.Add(side);

            // scroll：属性行
            var list = new StackPanel();
            foreach (var it in src.Items)
            {
                var g = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var cb = DuotabUi.MakeCheck(it.Tag + "：", it.Checked);
                cb.ToolTip = it.Tag;
                var tb = DuotabUi.MakeTextBox(this, it.Value ?? "", double.NaN);
                tb.HorizontalAlignment = HorizontalAlignment.Stretch;
                Grid.SetColumn(tb, 1);
                g.Children.Add(cb); g.Children.Add(tb);
                cb.Click += (s, e) => { if (cb.IsChecked != true) { _syncing = true; _all.IsChecked = false; _syncing = false; } RefreshEnable(); };
                _rows.Add((cb, tb));
                list.Children.Add(g);
            }
            var scroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 560 };
            root.Children.Add(scroll);

            Content = root;
            RefreshEnable();
        }

        private void RefreshEnable()
        {
            foreach (var r in _rows) r.tb.IsEnabled = r.cb.IsChecked == true;
        }

        private void ApplyDefault()
        {
            var set = _settings.DefaultCheckSet();
            _all.IsChecked = false;
            for (int i = 0; i < _rows.Count; i++) _rows[i].cb.IsChecked = set.Contains(i + 1);
            RefreshEnable();
        }

        private void Collect()
        {
            for (int i = 0; i < _rows.Count; i++)
            {
                _src.Items[i].Checked = _rows[i].cb.IsChecked == true;
                _src.Items[i].Value = _rows[i].tb.Text;
            }
            _src.AllChecked = _all.IsChecked == true;
        }

        private void Close(DialogResultKind k)
        {
            try { Collect(); Result = k; } catch (Exception ex) { Trace.Log("Collect 异常", ex); Result = DialogResultKind.Cancel; }
            Close();
        }
    }

    // ========================================================================
    //  设置页
    // ========================================================================
    public class SettingsView : UserControl
    {
        private readonly AttEditClass _ext;
        private readonly TextBox _aliasBox, _defBox;
        private readonly TextBlock _feedback = new TextBlock { Margin = new Thickness(0, 4, 0, 0), FontSize = 12 };

        public SettingsView(AttEditClass ext)
        {
            // 统一主题：自包含主题包（B 打底）+ 宿主字典（A 增强）
            global::DuotabUi.UiKit.MergeTheme(this);
            _ext = ext;
            var st = ext.GetSettings();
            DuotabUi.Merge(this);
            var root = new StackPanel { Margin = new Thickness(4) };

            var r1 = new StackPanel { Orientation = Orientation.Horizontal };
            r1.Children.Add(new TextBlock { Text = "快捷命令：", Width = 80, FontSize = 12, Foreground = DuotabUi.SubForeground, VerticalAlignment = VerticalAlignment.Center });
            _aliasBox = DuotabUi.MakeTextBox(this, st.CommandAlias, 120);
            _aliasBox.KeyDown += (s, e) => { if (e.Key == System.Windows.Input.Key.Enter) Apply(); };
            r1.Children.Add(_aliasBox);
            root.Children.Add(r1);

            var r2 = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
            r2.Children.Add(new TextBlock { Text = "默认勾选：", Width = 80, FontSize = 12, Foreground = DuotabUi.SubForeground, VerticalAlignment = VerticalAlignment.Center });
            _defBox = DuotabUi.MakeTextBox(this, st.DefaultChecks, 200);
            _defBox.ToolTip = "属性序号（从 1 开始），逗号分隔";
            r2.Children.Add(_defBox);
            var apply = DuotabUi.MakeButton(this, "应用", 64, "保存并立即生效");
            apply.Margin = new Thickness(8, 0, 0, 0);
            apply.Click += (s, e) => Apply();
            r2.Children.Add(apply);
            root.Children.Add(r2);

            root.Children.Add(_feedback);
            root.Children.Add(new TextBlock
            {
                Text = $"主命令 {AttEditClass.MainCommand} 始终可用；快捷命令默认 {ExtensionSettings.DefaultAlias}。",
                FontSize = 12, Foreground = DuotabUi.SubForeground, Margin = new Thickness(0, 4, 0, 0)
            });
            Content = root;
        }

        private void Apply()
        {
            try
            {
                string alias = _ext.ApplySettings(_aliasBox.Text, _defBox.Text);
                _aliasBox.Text = alias;
                _feedback.Foreground = DuotabUi.Blue;
                _feedback.Text = $"已生效：命令行输入 {alias} 回车即可批量改块属性。";
            }
            catch (Exception ex)
            {
                Trace.Log("设置页应用失败", ex);
                _feedback.Foreground = DuotabUi.Red;
                _feedback.Text = "应用失败：" + ex.Message;
            }
        }
    }

    // ========================================================================
    //  图标：块方框 + 属性行 + 小铅笔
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
            Add(g, "M0,0 L24,0 L24,24 L0,24 Z", null, null, 0);
            Add(g, "M2,3 L18,3 L18,19 L2,19 Z", "#E5F3FF", "#0063B1", 1.4);
            Add(g, "M5,7 L15,7 M5,11 L15,11 M5,15 L11,15", null, "#2C6CB0", 1.6);
            Add(g, "M14.5,20.5 L15.3,17.3 L21.3,11.3 L23.7,13.7 L17.7,19.7 Z", "#FFC53D", "#8A5A00", 0.8);
            Add(g, "M14.5,20.5 L15.3,17.3 L17.7,19.7 Z", "#5A3A00", null, 0);
            g.Freeze();
            _group = g;
            var img = new DrawingImage(g); img.Freeze(); _image = img;
        }

        private static void Add(DrawingGroup g, string data, string fill, string stroke, double th)
        {
            var geo = Geometry.Parse(data); geo.Freeze();
            Brush brush = fill == null ? Brushes.Transparent : new SolidColorBrush((Color)ColorConverter.ConvertFromString(fill));
            if (!brush.IsFrozen) brush.Freeze();
            Pen pen = null;
            if (stroke != null)
            {
                var sb = new SolidColorBrush((Color)ColorConverter.ConvertFromString(stroke)); sb.Freeze();
                pen = new Pen(sb, th) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }; pen.Freeze();
            }
            var dg = new GeometryDrawing(brush, pen, geo); dg.Freeze();
            g.Children.Add(dg);
        }
    }
}
