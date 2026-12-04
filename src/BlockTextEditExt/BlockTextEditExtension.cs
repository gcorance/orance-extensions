// ============================================================================
//  BlockTextEditExt —— 块内文字修改（移植 LISP nameless:Modifying-Text-within-Block）
//  命令：BLKTXTEDIT（固定）+ 快捷命令别名（默认 4K，Duotab 扩展管理设置页可改，「应用」即生效）。
//  图标：内置矢量 DrawingGroup（块方框 + 文字 A + 小铅笔）。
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

namespace BlockTextEditExt
{
    internal static class Trace
    {
        private static readonly string LogPath =
            Path.Combine(Path.GetTempPath(), "BlockTextEditExt_trace.log");

        public static void Log(string msg, Exception ex = null)
        {
            try
            {
                File.AppendAllText(LogPath,
                    $"{DateTime.Now:HH:mm:ss.fff}  {msg}" + (ex != null ? $"\n    {ex}" : "") + "\n",
                    Encoding.UTF8);
            }
            catch { }
        }
    }

    // ========================================================================
    //  设置持久化：%LocalAppData%\BlockTextEditExt\settings.json
    // ========================================================================
    [DataContract]
    public class ExtensionSettings
    {
        public const string DefaultAlias = "4K";

        [DataMember] public string CommandAlias { get; set; } = DefaultAlias;

        public static string DefaultPath
        {
            get
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "BlockTextEditExt");
                Directory.CreateDirectory(dir);
                return Path.Combine(dir, "settings.json");
            }
        }

        /// <summary>命令名规范化：去空格、去前导 C:、仅保留字母数字下划线、转大写。</summary>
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
            return s;
        }
    }

    // ========================================================================
    //  快捷命令别名：Register 模式（Remove 旧名 + Add 新名）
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
            if (string.Equals(alias, BlockTextEditClass.MainCommand, StringComparison.OrdinalIgnoreCase))
            {
                // 与主命令同名：主命令已注册，不再重复，只摘旧别名
                if (_currentAlias != null && _currentAlias != alias)
                    try { Utils.RemoveCommand("Duotab", _currentAlias); } catch { }
                _currentAlias = null;
                return;
            }

            if (_currentAlias != null)
                try { Utils.RemoveCommand("Duotab", _currentAlias); } catch { }
            try { Utils.RemoveCommand("Duotab", alias); } catch { }
            _currentAlias = null;

            try
            {
                Utils.AddCommand("Duotab", alias, alias, (CommandFlags)0,
                    new CommandCallback(Invoke));
                _currentAlias = alias;
                Trace.Log("注册快捷命令 " + alias);
                try { Application.DocumentManager.MdiActiveDocument?.Editor.WriteMessage($"\n块内文字修改：快捷命令 {alias} 已生效。"); } catch { }
            }
            catch (Exception ex)
            {
                Trace.Log("注册快捷命令失败 " + alias, ex);
                throw;
            }
        }

        private static void Invoke()
        {
            try { _onInvoke?.Invoke(); }
            catch (Exception ex) { Trace.Log("别名回调异常", ex); }
        }

        public static void Unregister()
        {
            if (_currentAlias == null) return;
            try { Utils.RemoveCommand("Duotab", _currentAlias); } catch { }
            _currentAlias = null;
        }
    }

    public class BlockTextEditClass : IDTExtension, INotifyPropertyChanged
    {
        private static int _live;
        private static BlockTextEditClass _current;
        private static void EditCmd() => _current?.RunEdit();

        internal const string MainCommand = "BLKTXTEDIT";
        private readonly string _settingsPath = ExtensionSettings.DefaultPath;
        private ExtensionSettings _settings;

        public BlockTextEditClass()
        {
            _live++; _current = this;
            Trace.Log($"================ 新实例 ctor (_live={_live}) ================");
            try
            {
                _settings = ExtensionSettings.Load(_settingsPath);
                if (DocumentTab.DocWindow != null)
                    DocumentTab.DocWindow.Dispatcher.Invoke(Initial);
                else
                    Initial();
            }
            catch (Exception ex) { Trace.Log("ctor 异常", ex); }
        }

        private void Initial()
        {
            try
            {
                try { Utils.RemoveCommand("Duotab", MainCommand); } catch { }
                Utils.AddCommand("Duotab", MainCommand, MainCommand, (CommandFlags)0, new CommandCallback(EditCmd));
                Trace.Log("注册命令 " + MainCommand);
            }
            catch (Exception ex) { Trace.Log("注册命令失败 " + MainCommand, ex); }
            try { QuickCommand.Register(_settings.CommandAlias, EditCmd); }
            catch (Exception ex) { Trace.Log("Initial 注册别名失败", ex); }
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

        internal ExtensionSettings GetSettings()
        {
            _settings = ExtensionSettings.Load(_settingsPath);
            return _settings;
        }

        /// <summary>规范化 → 存盘 → 立即重注册。返回规范化后的别名。</summary>
        internal string ApplyAlias(string rawAlias)
        {
            if (_settings == null) _settings = ExtensionSettings.Load(_settingsPath);
            _settings.CommandAlias = ExtensionSettings.NormalizeAlias(rawAlias);
            _settings.Save(_settingsPath);
            QuickCommand.Register(_settings.CommandAlias, EditCmd, force: true);
            Trace.Log("ApplyAlias → " + _settings.CommandAlias);
            return _settings.CommandAlias;
        }

        // ---- 命令上下文执行 ----
        private void RunEdit()
        {
            Document doc = null;
            Editor ed = null;
            try
            {
                doc = Application.DocumentManager.MdiActiveDocument;
                if (doc == null) return;
                ed = doc.Editor;
                Trace.Log("RunEdit 开始");
                while (true)
                {
                    var neo = new PromptNestedEntityOptions("\n选择块中的文字 [回车/ESC 退出]: ")
                    {
                        AllowNone = true
                    };
                    var ner = ed.GetNestedEntity(neo);
                    if (ner.Status != PromptStatus.OK) break;

                    if (!EditOne(doc, ed, ner)) break;
                }
                Trace.Log("RunEdit 结束");
            }
            catch (Exception ex)
            {
                Trace.Log("RunEdit 异常", ex);
                try { ed?.WriteMessage("\n执行失败：" + ex.Message); } catch { }
            }
        }

        /// <returns>false = 用户取消输入，结束循环</returns>
        private bool EditOne(Document doc, Editor ed, PromptNestedEntityResult ner)
        {
            var db = doc.Database;
            string oldText;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var obj = tr.GetObject(ner.ObjectId, OpenMode.ForRead);
                if (obj is DBText t) oldText = t.TextString;
                else if (obj is MText m) oldText = m.Contents;
                else
                {
                    ed.WriteMessage("\n所选对象不是文字。");
                    tr.Commit();
                    return true;
                }
                tr.Commit();
            }

            var pso = new PromptStringOptions("\n指定新字符 (回车保持原值)")
            {
                AllowSpaces = true,
                DefaultValue = oldText,
                UseDefaultValue = true
            };
            var psr = ed.GetString(pso);
            if (psr.Status != PromptStatus.OK) return false;
            var newText = psr.StringResult ?? "";
            if (newText == oldText) return true;

            using (doc.LockDocument())
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var obj = tr.GetObject(ner.ObjectId, OpenMode.ForWrite);
                if (obj is DBText t) t.TextString = newText;
                else if (obj is MText m) m.Contents = newText;

                foreach (var cid in ner.GetContainers())
                {
                    try
                    {
                        if (tr.GetObject(cid, OpenMode.ForWrite) is Entity br)
                            br.RecordGraphicsModified(true);
                    }
                    catch (Exception ex) { Trace.Log("刷新容器失败", ex); }
                }
                tr.Commit();
            }
            try { ed.Regen(); } catch (Exception ex) { Trace.Log("Regen 失败", ex); }
            ed.WriteMessage("\n已修改。");
            Trace.Log($"修改文字：{oldText} → {newText}");
            return true;
        }

        // ---------------- IDTExtension 元数据 ----------------
        public string Guid => "3B8F6D21-4C7A-4E95-A1D3-9F2E7B60C4A8";
        public Version LimitedVersion => new Version("4.0.0.0");
        public Version Version => new Version("1.1.0.0");
        public string Name => "块内文字修改";
        public string Description => "选择块中的文字直接修改内容（BLKTXTEDIT / 快捷命令可在设置页修改，默认 4K）";
        public string Author => "OranceTools";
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
    //  宿主基准样式（同 LayerManagerExt.DuotabUi）
    // ========================================================================
    internal static class DuotabUi
    {
        public static readonly SolidColorBrush NormalBackground = Freeze(0xFB, 0xFB, 0xFB);
        public static readonly SolidColorBrush NormalBorder = Freeze(0xE5, 0xE5, 0xE5);
        public static readonly SolidColorBrush HoverBackground = Freeze(0xF6, 0xF6, 0xF6);
        public static readonly SolidColorBrush PressedBackground = Freeze(0xF0, 0xF0, 0xF0);
        public static readonly SolidColorBrush Blue = Freeze(0x00, 0x63, 0xB1);
        public static readonly SolidColorBrush Red = Freeze(0xD1, 0x34, 0x38);
        public static readonly SolidColorBrush SubForeground = Freeze(0x80, 0x80, 0x80);
        public static readonly SolidColorBrush ForegroundBrush = Freeze(0x00, 0x00, 0x00);

        private static SolidColorBrush Freeze(byte r, byte g, byte b)
        {
            var b2 = new SolidColorBrush(Color.FromRgb(r, g, b));
            b2.Freeze();
            return b2;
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
            var fPresenter = new FrameworkElementFactory(typeof(ContentPresenter));
            fPresenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            fPresenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            fBorder.AppendChild(fPresenter);
            var t = new ControlTemplate(typeof(Button)) { VisualTree = fBorder };
            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BackgroundProperty, HoverBackground, "Bd"));
            t.Triggers.Add(hover);
            var pressed = new Trigger { Property = System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty, Value = true };
            pressed.Setters.Add(new Setter(Border.BackgroundProperty, PressedBackground, "Bd"));
            t.Triggers.Add(pressed);
            var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            disabled.Setters.Add(new Setter(Control.ForegroundProperty, global::DuotabUi.UiKit.WeakForeground));
            t.Triggers.Add(disabled);
            t.Seal();
            return _buttonTemplate = t;
        }

        public static Button MakeButton(string content, double width, string toolTip)
            => new Button
            {
                Content = content,
                Width = width,
                Height = 28,
                FocusVisualStyle = null,
                Template = ButtonTemplate(),
                Foreground = ForegroundBrush,
                Background = NormalBackground,
                BorderBrush = NormalBorder,
                ToolTip = toolTip
            };

        public static TextBlock MakeLabel(string text)
            => new TextBlock
            {
                Text = text,
                FontSize = 12,
                Foreground = SubForeground,
                VerticalAlignment = VerticalAlignment.Center
            };
    }

    // ========================================================================
    //  Duotab 扩展管理设置页
    // ========================================================================
    public class SettingsView : UserControl
    {
        private readonly BlockTextEditClass _ext;
        private readonly TextBox _aliasBox;
        private readonly TextBlock _feedback = new TextBlock { Margin = new Thickness(0, 4, 0, 0), FontSize = 12 };

        public SettingsView(BlockTextEditClass ext)
        {
            // 统一主题：自包含主题包（B 打底）+ 宿主字典（A 增强）
            global::DuotabUi.UiKit.MergeTheme(this);
            _ext = ext;
            var settings = ext.GetSettings();

            var root = new StackPanel { Margin = new Thickness(4) };
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(DuotabUi.MakeLabel("快捷命令："));
            _aliasBox = new TextBox
            {
                Width = 120,
                Height = 28,
                Text = settings.CommandAlias,
                Margin = new Thickness(0, 0, 8, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
                Background = DuotabUi.NormalBackground,
                BorderBrush = DuotabUi.NormalBorder,
                FocusVisualStyle = null
            };
            _aliasBox.KeyDown += (s, e) => { if (e.Key == System.Windows.Input.Key.Enter) Apply(); };
            row.Children.Add(_aliasBox);
            var apply = DuotabUi.MakeButton("应用", 64, "立即生效：规范化并注册该快捷命令（模型/布局空间均可）");
            apply.Click += (s, e) => Apply();
            row.Children.Add(apply);
            root.Children.Add(row);
            root.Children.Add(_feedback);
            root.Children.Add(new TextBlock
            {
                Text = $"主命令 {BlockTextEditClass.MainCommand} 始终可用；快捷命令默认 {ExtensionSettings.DefaultAlias}。",
                FontSize = 12,
                Foreground = DuotabUi.SubForeground,
                Margin = new Thickness(0, 4, 0, 0)
            });
            Content = root;
        }

        private void Apply()
        {
            try
            {
                string alias = _ext.ApplyAlias(_aliasBox.Text);
                _aliasBox.Text = alias;
                _feedback.Foreground = DuotabUi.Blue;
                _feedback.Text = $"已生效：在 CAD 命令行输入 {alias} 回车即可修改块内文字。";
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
    //  图标：块方框 + 文字 A + 小铅笔（24×24 矢量）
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
            // 透明底框定 24×24 画布
            Add(g, "M0,0 L24,0 L24,24 L0,24 Z", null, null, 0);
            // 块方框（虚角感：浅蓝底 + 蓝边）
            Add(g, "M2,3 L18,3 L18,19 L2,19 Z", "#E5F3FF", "#0063B1", 1.4);
            // 文字 A
            Add(g, "M5,16 L9.2,6 L10.8,6 L15,16 L13.2,16 L12.2,13.4 L7.8,13.4 L6.8,16 Z M8.4,11.8 L11.6,11.8 L10,7.8 Z", "#2C6CB0", null, 0);
            // 小铅笔（斜向右下）
            Add(g, "M14.5,20.5 L15.3,17.3 L21.3,11.3 L23.7,13.7 L17.7,19.7 Z", "#FFC53D", "#8A5A00", 0.8);
            Add(g, "M14.5,20.5 L15.3,17.3 L17.7,19.7 Z", "#5A3A00", null, 0);
            g.Freeze();
            _group = g;
            var img = new DrawingImage(g);
            img.Freeze();
            _image = img;
        }

        private static void Add(DrawingGroup g, string data, string fill, string stroke, double thickness)
        {
            var geo = Geometry.Parse(data);
            geo.Freeze();
            Brush brush = fill == null ? Brushes.Transparent : new SolidColorBrush((Color)ColorConverter.ConvertFromString(fill));
            if (!brush.IsFrozen) brush.Freeze();
            Pen pen = null;
            if (stroke != null)
            {
                var sb = new SolidColorBrush((Color)ColorConverter.ConvertFromString(stroke));
                sb.Freeze();
                pen = new Pen(sb, thickness) { LineJoin = PenLineJoin.Round };
                pen.Freeze();
            }
            var dg = new GeometryDrawing(brush, pen, geo);
            dg.Freeze();
            g.Children.Add(dg);
        }
    }
}
