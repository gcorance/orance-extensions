// ============================================================================
//  QuickBlockExt —— AutoCAD Duotab 扩展：快速建块（C# 版）
//
//  · 命令 QKB：选中对象 → 以包围盒左下角为基点建块 → 原位插入并选中
//  · 先选对象再执行（预选集保留），或先执行再框选
//  · 块名自动生成 BK1、BK2…（跳过重名），不关联图库
//  · 用事务 + BlockTableRecord 直接建块，不走 -BLOCK 命令行，对象多时更快
//  · 设置页：自定义快捷命令（「应用」即生效）+ 命令重复检查
//
//  打包：python pack_dtx.py bin/Release/QuickBlockExt.dll QuickBlock.dtx
// ============================================================================

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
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
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;
using Exception = System.Exception;

namespace QuickBlockExt
{
    /// <summary>跟踪日志：%TEMP%\QuickBlockExt_trace.log，每步即写即刷。</summary>
    internal static class Trace
    {
        private static readonly string LogPath =
            System.IO.Path.Combine(System.IO.Path.GetTempPath(), "QuickBlockExt_trace.log");

        public static void Log(string msg, Exception ex = null)
        {
            try
            {
                System.IO.File.AppendAllText(LogPath,
                    $"{DateTime.Now:HH:mm:ss.fff}  {msg}" + (ex != null ? "\n    " + ex : "") + "\n",
                    Encoding.UTF8);
            }
            catch { }
        }
    }

    // ========================================================================
    //  设置持久化：%LocalAppData%\QuickBlockExt\settings.json
    // ========================================================================
    [DataContract]
    public class ExtensionSettings
    {
        [DataMember] public int Version { get; set; } = 1;
        [DataMember] public string CommandAlias { get; set; } = QuickCommand.DefaultAlias;
        /// <summary>块名前缀（块名 = 前缀 + 时间戳，避免跨图撞名）。</summary>
        [DataMember] public string BlockPrefix { get; set; } = "BK";

        public static string DefaultPath
        {
            get
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QuickBlockExt");
                Directory.CreateDirectory(dir);
                return Path.Combine(dir, "settings.json");
            }
        }

        public void Save(string path)
        {
            using (var ms = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(ExtensionSettings)).WriteObject(ms, this);
                File.WriteAllText(path, Encoding.UTF8.GetString(ms.ToArray()), Encoding.UTF8);
            }
        }

        public static ExtensionSettings Load(string path)
        {
            ExtensionSettings s = null;
            try
            {
                if (File.Exists(path))
                    using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(File.ReadAllText(path, Encoding.UTF8))))
                        s = (ExtensionSettings)new DataContractJsonSerializer(typeof(ExtensionSettings)).ReadObject(ms);
            }
            catch (Exception ex) { Trace.Log("配置读取失败，回退默认", ex); s = null; }
            if (s == null) s = new ExtensionSettings();
            if (string.IsNullOrWhiteSpace(s.CommandAlias)) s.CommandAlias = QuickCommand.DefaultAlias;
            if (string.IsNullOrWhiteSpace(s.BlockPrefix)) s.BlockPrefix = "BK";
            return s;
        }

        /// <summary>块名前缀规范化：去掉块名非法字符（&lt;&gt;/\":;?*|,=` 和空白）。</summary>
        public static string NormalizePrefix(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "BK";
            var bad = "<>/\\\":;?*|,=`' ";
            var sb = new StringBuilder();
            foreach (char c in s.Trim())
                if (bad.IndexOf(c) < 0 && !char.IsWhiteSpace(c)) sb.Append(c);
            return sb.Length == 0 ? "BK" : sb.ToString();
        }

        /// <summary>命令名规范化：去空格、去前导 C:、仅保留字母数字下划线横线、转大写。</summary>
        public static string NormalizeAlias(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "";
            s = s.Trim();
            if (s.StartsWith("C:", StringComparison.OrdinalIgnoreCase)) s = s.Substring(2);
            return new string(s.Where(c => char.IsLetterOrDigit(c) || c == '_' || c == '-').ToArray())
                       .ToUpperInvariant();
        }
    }

    // ========================================================================
    //  快捷命令：Register(别名, 回调, force) 模式 —— 规范化 → 存盘 → 摘旧名 → 挂新名
    // ========================================================================
    internal static class QuickCommand
    {
        public const string DefaultAlias = "QKB";

        // Modal + UsePickSet + Redraw：保留"先选后执行"的预选集；绝不含 64（NoPaperSpace）
        public const CommandFlags Flags =
            CommandFlags.Modal | CommandFlags.UsePickSet | CommandFlags.Redraw;

        /// <summary>命令回调转发到这里（由扩展实例设置）。</summary>
        public static Action Invoke;

        public static string Alias { get; private set; } = DefaultAlias;

        public static void Add(string alias)
        {
            alias = ExtensionSettings.NormalizeAlias(alias);
            if (alias == "") alias = DefaultAlias;
            try { Utils.RemoveCommand("Duotab", alias); } catch { }
            Utils.AddCommand("Duotab", alias, alias, Flags, new CommandCallback(() => Invoke?.Invoke()));
            Alias = alias;
        }

        public static void Remove(string alias = null)
        {
            try { Utils.RemoveCommand("Duotab", alias ?? Alias); } catch { }
        }

        /// <summary>该名字是否已被别的命令占用（AutoCAD 内置 / 其它插件 / LISP 命令）。</summary>
        public static bool IsTakenByOther(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            try
            {
                if (Utils.IsCommandDefined(name)) return true;
                // IsCommandNameInUse 返回 CommandTypeFlags（枚举，0 = 未使用）
                return Convert.ToInt32(Utils.IsCommandNameInUse(name)) != 0;
            }
            catch (Exception ex) { Trace.Log("IsCommandDefined 异常 " + name, ex); return false; }
        }

        /// <summary>检查新别名：空 / 与当前相同 / 重复占用。返回 false 时 error 有原因。</summary>
        public static bool Validate(string raw, out string normalized, out string error)
        {
            error = null;
            normalized = ExtensionSettings.NormalizeAlias(raw);
            if (normalized.Length == 0) { error = "快捷命令不能为空。"; return false; }
            if (string.Equals(normalized, Alias, StringComparison.OrdinalIgnoreCase))
            { error = $"与当前快捷命令相同（{Alias}），无需修改。"; return false; }
            if (IsTakenByOther(normalized))
            { error = $"命令 {normalized} 已被占用：AutoCAD 或其它插件已有同名命令，请换一个。"; return false; }
            return true;
        }

        /// <summary>应用新别名：校验 → 摘旧名 → 挂新名 → 命令行回报。失败时保持原命令可用。</summary>
        public static string Apply(string raw, out string error)
        {
            error = null;
            if (!Validate(raw, out string nm, out error)) return null;

            string old = Alias;
            Remove(old);
            try
            {
                Add(nm);
            }
            catch (Exception ex)
            {
                Trace.Log("注册新别名失败 " + nm, ex);
                try { Add(old); } catch (Exception ex2) { Trace.Log("回滚旧别名失败 " + old, ex2); }
                error = "注册失败：" + ex.Message;
                return null;
            }

            try
            {
                AcApp.DocumentManager.MdiActiveDocument?.Editor
                    .WriteMessage($"\n快速建块：快捷命令 {nm} 已生效。");
            }
            catch { }
            return nm;
        }
    }

    public class QuickBlockClass : IDTExtension, INotifyPropertyChanged
    {
        // ---- 多实例防护：Duotab 可能重复创建实例，Dispose 不得误删新实例的命令 ----
        private static int _live;
        private static QuickBlockClass _current;
        private static void RunCmdStatic() => _current?.RunQuickBlock();

        private ExtensionSettings _settings;
        private readonly string _settingsPath = ExtensionSettings.DefaultPath;

        // ---------------- IDTExtension 元数据 ----------------
        public string Guid => "8F3C1A94-2D7E-4B51-9C6A-73E5D0B1A248";
        public Version LimitedVersion => new Version("4.0.0.0");
        public Version Version => new Version("1.2.0.0");
        public string Name => "快速建块";
        public string Description => "选中对象 → 包围盒左下角为基点建块（C# 实现）";
        public string Author => "OranceTools 移植";
        public string Copyright => "Ⓒ2026";
        public string Url => "";

        public UserControl HeaderView => null;
        public UserControl SettingView => SafeSettingsView();

        // 扩展列表点击 → 交回 CAD 命令上下文执行
        public RelayCommand Command => new RelayCommand((Action)delegate
        {
            try
            {
                var docWindow = DocumentTab.DocWindow;
                if (docWindow != null)
                    foreach (var popup in XamlTreeHelper.GetChildren<System.Windows.Controls.Primitives.Popup>(docWindow, "")
                             .Where(p => p.Name == "ExtensionListPop"))
                        popup.IsOpen = false;
                CommandClick.SendCommand(QuickCommand.Alias, true);
            }
            catch (Exception ex) { Trace.Log("Command 异常", ex); }
        });

        public ImageSource Icon => IconFactory.Create();
        public DrawingGroup IconDrawing => IconFactory.Drawing;

        private bool _isEnabled = true;
        public bool IsEnabled
        {
            get => _isEnabled;
            set { _isEnabled = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsEnabled))); }
        }
        public string IconText { get; set; } = "";
        public string DxtFilePath { get; set; }
        public string Date { get; set; } = "2026/12/01";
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

        // ---------------- 生命周期 ----------------
        public QuickBlockClass()
        {
            _live++; _current = this;
            Trace.Log("================ ctor ================");
            try
            {
                _settings = ExtensionSettings.Load(_settingsPath);
                QuickCommand.Invoke = RunCmdStatic;
                if (DocumentTab.DocWindow != null) DocumentTab.DocWindow.Dispatcher.Invoke(Initial);
                else Initial();
            }
            catch (Exception ex) { Trace.Log("ctor 异常", ex); }
        }

        private void Initial()
        {
            try
            {
                string alias = ExtensionSettings.NormalizeAlias(_settings.CommandAlias);
                if (alias == "") alias = QuickCommand.DefaultAlias;

                // 配置里的名字被别人占用了 → 退回默认名，避免静默顶掉别人的命令
                if (!string.Equals(alias, QuickCommand.Alias, StringComparison.OrdinalIgnoreCase)
                    && QuickCommand.IsTakenByOther(alias)
                    && !string.Equals(alias, QuickCommand.DefaultAlias, StringComparison.OrdinalIgnoreCase))
                {
                    Trace.Log($"配置别名 {alias} 已被占用，回退 {QuickCommand.DefaultAlias}");
                    alias = QuickCommand.DefaultAlias;
                    _settings.CommandAlias = alias;
                    try { _settings.Save(_settingsPath); } catch { }
                }

                QuickCommand.Add(alias);
                Trace.Log("命令注册完成：" + QuickCommand.Alias);
            }
            catch (Exception ex) { Trace.Log("Initial 异常", ex); }
        }

        public void Dispose()
        {
            _live--;
            Trace.Log($"Dispose (_live={_live})");
            if (_live <= 0)
            {
                QuickCommand.Remove();
                _current = null;
            }
        }

        internal ExtensionSettings GetSettings() => _settings ?? (_settings = ExtensionSettings.Load(_settingsPath));

        /// <summary>设置页「应用」：校验并即时生效，返回规范化后的命令名。</summary>
        internal static string ApplyAlias(string raw, out string error)
        {
            string nm = QuickCommand.Apply(raw, out error);
            if (nm == null) return null;
            var c = _current;
            if (c != null)
            {
                c._settings.CommandAlias = nm;
                try { c._settings.Save(c._settingsPath); }
                catch (Exception ex) { Trace.Log("保存配置失败", ex); }
            }
            return nm;
        }

        /// <summary>设置页「应用」：保存块名前缀，返回规范化后的值。</summary>
        internal static string ApplyPrefix(string raw)
        {
            string p = ExtensionSettings.NormalizePrefix(raw);
            var c = _current;
            if (c != null)
            {
                c._settings.BlockPrefix = p;
                try { c._settings.Save(c._settingsPath); }
                catch (Exception ex) { Trace.Log("保存块名前缀失败", ex); }
            }
            return p;
        }

        private UserControl SafeSettingsView()
        {
            try { return new SettingsView(this); }
            catch (Exception ex)
            {
                Trace.Log("SettingsView 异常", ex);
                return new UserControl { Content = new TextBlock { Text = "设置页加载失败：" + ex.Message } };
            }
        }

        // ---------------- 命令上下文 ----------------
        private void RunQuickBlock()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            var ed = doc.Editor;
            var db = doc.Database;

            try
            {
                using (doc.LockDocument())
                {
                    ObjectId[] ids = PickObjects(ed);
                    if (ids == null || ids.Length == 0) { ed.WriteMessage("\n快速建块：已取消。"); return; }
                    string prefix = ExtensionSettings.NormalizePrefix(GetSettings().BlockPrefix);
                    string msg = BuildBlock(db, ids, prefix);
                    ed.WriteMessage(msg);
                }
            }
            catch (Exception ex)
            {
                Trace.Log("QKB 异常", ex);
                try { ed.WriteMessage("\n快速建块失败：" + ex.Message); } catch { }
            }
        }

        /// <summary>优先用预选集（先选后执行），否则提示框选。</summary>
        private static ObjectId[] PickObjects(Editor ed)
        {
            try
            {
                var implied = ed.SelectImplied();
                if (implied.Status == PromptStatus.OK && implied.Value != null && implied.Value.Count > 0)
                    return implied.Value.GetObjectIds();
            }
            catch (Exception ex) { Trace.Log("SelectImplied 异常", ex); }

            var opt = new PromptSelectionOptions
            {
                MessageForAdding = "\n快速建块：选择要建块的对象（回车结束）: ",
                AllowDuplicates = false
            };
            var sel = ed.GetSelection(opt);
            if (sel.Status != PromptStatus.OK || sel.Value == null || sel.Value.Count == 0) return null;
            return sel.Value.GetObjectIds();
        }

        /// <summary>核心：计算包围盒 → 建块 → 原位插入 → 删除原对象 → 选中新块。</summary>
        private static string BuildBlock(Database db, ObjectId[] ids, string prefix)
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            var ed = doc.Editor;

            using (var tr = db.TransactionManager.StartTransaction())
            {
                // ---- 1. 包围盒（左下角作基点） ----
                bool hasBox = false;
                Extents3d box = default(Extents3d);
                foreach (var id in ids)
                {
                    try
                    {
                        var ent = tr.GetObject(id, OpenMode.ForRead, false) as Entity;
                        if (ent == null) continue;
                        var e = ent.GeometricExtents;
                        if (!hasBox) { box = e; hasBox = true; }
                        else box.AddExtents(e);
                    }
                    catch (Exception ex) { Trace.Log("取包围盒跳过 " + id, ex); }
                }
                if (!hasBox)
                {
                    tr.Abort();
                    return "\n快速建块：所选对象没有有效包围盒，已取消。";
                }
                var bp = new Point3d(box.MinPoint.X, box.MinPoint.Y, box.MinPoint.Z);

                // ---- 2. 建块定义 ----
                var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                string name = UniqueBlockName(bt, prefix);
                bt.UpgradeOpen();
                var btr = new BlockTableRecord { Name = name };
                ObjectId btrId = bt.Add(btr);
                tr.AddNewlyCreatedDBObject(btr, true);

                var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                var shift = Matrix3d.Displacement(bp.GetAsVector().Negate());

                // ---- 3. 把对象复制进块定义（坐标平移 -基点） ----
                int cloned = 0;
                foreach (var id in ids)
                {
                    try
                    {
                        var src = tr.GetObject(id, OpenMode.ForRead, false) as Entity;
                        if (src == null || src.IsErased) continue;

                        var clone = src.Clone() as Entity;
                        if (clone == null) continue;
                        clone.TransformBy(shift);

                        btr.AppendEntity(clone);
                        tr.AddNewlyCreatedDBObject(clone, true);
                        cloned++;

                        // 块参照上的属性：Clone() 未带过来时手工补
                        var sbr = src as BlockReference;
                        var cbr = clone as BlockReference;
                        if (sbr != null && cbr != null &&
                            sbr.AttributeCollection.Count > 0 && cbr.AttributeCollection.Count == 0)
                        {
                            foreach (ObjectId attId in sbr.AttributeCollection)
                            {
                                var att = tr.GetObject(attId, OpenMode.ForRead, false) as AttributeReference;
                                if (att == null) continue;
                                var ac = att.Clone() as AttributeReference;
                                if (ac == null) continue;
                                ac.TransformBy(shift);
                                cbr.AttributeCollection.AppendAttribute(ac);
                                tr.AddNewlyCreatedDBObject(ac, true);
                            }
                        }
                    }
                    catch (Exception ex) { Trace.Log("复制对象跳过 " + id, ex); }
                }

                if (cloned == 0)
                {
                    tr.Abort();
                    return "\n快速建块：没能复制任何对象（可能都在锁定层或参照内），已取消。";
                }

                // ---- 4. 原位插入块参照 ----
                var br = new BlockReference(bp, btrId);
                space.UpgradeOpen();
                space.AppendEntity(br);
                tr.AddNewlyCreatedDBObject(br, true);
                ObjectId brId = br.ObjectId;

                // ---- 5. 删除原对象 ----
                int erased = 0;
                foreach (var id in ids)
                {
                    try
                    {
                        var e = tr.GetObject(id, OpenMode.ForWrite, false) as Entity;
                        if (e == null || e.IsErased) continue;
                        e.Erase();
                        erased++;
                    }
                    catch (Exception ex) { Trace.Log("删除原对象跳过 " + id, ex); }
                }

                tr.Commit();

                // ---- 6. 选中新块并刷新屏幕 ----
                try
                {
                    if (Convert.ToInt32(AcApp.GetSystemVariable("PICKFIRST")) == 0)
                        AcApp.SetSystemVariable("PICKFIRST", 1);
                    ed.SetImpliedSelection(new[] { brId });
                    ed.UpdateScreen();
                }
                catch (Exception ex) { Trace.Log("选中新块异常", ex); }

                Trace.Log($"建块完成 {name}，复制 {cloned}，删除 {erased}，基点 {bp}");
                return $"\n快速建块：已建块 {name}（{cloned} 个对象），基点 {bp.X:0.###},{bp.Y:0.###}";
            }
        }

        /// <summary>
        /// 块名 = 前缀 + 时间戳（yyMMddHHmmss），同秒冲突再补 _1、_2…
        /// 借鉴贱人工具箱的做法：不用顺序号，避免跨图撞名（同名不同内容会被 AutoCAD 合并）。
        /// </summary>
        private static string UniqueBlockName(BlockTable bt, string prefix)
        {
            if (string.IsNullOrEmpty(prefix)) prefix = "BK";
            string baseName = prefix + DateTime.Now.ToString("yyMMddHHmmss");
            string nm = baseName;
            int n = 1;
            while (bt.Has(nm) && n < 1000) nm = baseName + "_" + n++;
            return nm;
        }
    }

    // ========================================================================
    //  设置页：自定义快捷命令（「应用」即生效）+ 重复检查
    // ========================================================================
    public class SettingsView : UserControl
    {
        private readonly QuickBlockClass _ext;
        private readonly TextBox _aliasBox;
        private readonly TextBox _prefixBox;
        private readonly TextBlock _feedback = new TextBlock
        {
            Margin = new System.Windows.Thickness(0, 6, 0, 0),
            TextWrapping = System.Windows.TextWrapping.Wrap
        };

        public SettingsView(QuickBlockClass ext)
        {
            _ext = ext;
            var s = ext.GetSettings();

            var root = new StackPanel { Margin = new System.Windows.Thickness(4) };

            root.Children.Add(new TextBlock
            {
                Text = "快捷命令：",
                VerticalAlignment = System.Windows.VerticalAlignment.Center,
                Foreground = new SolidColorBrush(Color.FromRgb(0x80, 0x80, 0x80))
            });

            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new System.Windows.Thickness(0, 4, 0, 0) };
            _aliasBox = new TextBox
            {
                Width = 120,
                Height = 26,
                Text = QuickCommand.Alias,
                Margin = new System.Windows.Thickness(0, 0, 8, 0),
                VerticalContentAlignment = System.Windows.VerticalAlignment.Center,
                Background = new SolidColorBrush(Color.FromRgb(0xFB, 0xFB, 0xFB)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xE5, 0xE5, 0xE5)),
                FocusVisualStyle = null
            };
            row.Children.Add(_aliasBox);

            var apply = new Button
            {
                Content = "应用",
                Width = 64,
                Height = 26,
                FocusVisualStyle = null,
                Background = new SolidColorBrush(Color.FromRgb(0xFB, 0xFB, 0xFB)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xE5, 0xE5, 0xE5)),
                ToolTip = "立即生效：规范化并注册该快捷命令（模型/布局空间均可；重名会被拒绝）"
            };
            apply.Click += (s2, e) => ApplyAlias();
            row.Children.Add(apply);
            root.Children.Add(row);

            // 块名前缀：块名 = 前缀 + 时间戳，避免跨图撞名
            var prow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new System.Windows.Thickness(0, 8, 0, 0) };
            prow.Children.Add(new TextBlock
            {
                Text = "块名前缀：",
                VerticalAlignment = System.Windows.VerticalAlignment.Center,
                Foreground = new SolidColorBrush(Color.FromRgb(0x80, 0x80, 0x80))
            });
            _prefixBox = new TextBox
            {
                Width = 120,
                Height = 26,
                Text = ExtensionSettings.NormalizePrefix(s.BlockPrefix),
                Margin = new System.Windows.Thickness(0, 0, 8, 0),
                VerticalContentAlignment = System.Windows.VerticalAlignment.Center,
                Background = new SolidColorBrush(Color.FromRgb(0xFB, 0xFB, 0xFB)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xE5, 0xE5, 0xE5)),
                FocusVisualStyle = null,
                ToolTip = "块名 = 前缀 + 时间戳（yyMMddHHmmss），例如 BK261201182437"
            };
            prow.Children.Add(_prefixBox);
            root.Children.Add(prow);
            root.Children.Add(_feedback);

            root.Children.Add(new TextBlock
            {
                Margin = new System.Windows.Thickness(0, 10, 0, 0),
                TextWrapping = System.Windows.TextWrapping.Wrap,
                Foreground = new SolidColorBrush(Color.FromRgb(0x80, 0x80, 0x80)),
                Text = "用法：先选对象再输入命令，或直接输入命令后框选。\n" +
                       "规则：基点自动取包围盒左下角（不提示）；\n" +
                       "      块名 = 前缀 + 时间戳（避免与其它图纸的同名块合并）；\n" +
                       "      建块后原对象被块参照替换，并自动选中新块。\n" +
                       "在 LISP 快捷命令面板里调用：把该条目的代码写成 (command \"" + QuickCommand.Alias + "\")"
            });

            Content = root;
        }

        private void ApplyAlias()
        {
            try
            {
                var s = _ext.GetSettings();
                string appliedAlias = QuickCommand.Alias;

                // 只在命令名真的变了才走"注销+重注册"，否则只改前缀也能应用
                if (ExtensionSettings.NormalizeAlias(_aliasBox.Text) !=
                    ExtensionSettings.NormalizeAlias(QuickCommand.Alias))
                {
                    appliedAlias = QuickBlockClass.ApplyAlias(_aliasBox.Text, out string error);
                    if (appliedAlias == null)
                    {
                        _feedback.Foreground = new SolidColorBrush(Color.FromRgb(0xD1, 0x34, 0x38));   // 基准 Red
                        _feedback.Text = "未应用：" + error;
                        return;
                    }
                    s.CommandAlias = appliedAlias;
                    _aliasBox.Text = appliedAlias;
                }

                string pfx = QuickBlockClass.ApplyPrefix(_prefixBox.Text);
                _prefixBox.Text = pfx;
                s.BlockPrefix = pfx;

                _feedback.Foreground = new SolidColorBrush(Color.FromRgb(0x00, 0x63, 0xB1));   // 基准 Blue
                _feedback.Text = $"已生效：命令行输入 {appliedAlias} 建块；块名为 {pfx} + 时间戳（如 {pfx}261201182437）。";
            }
            catch (Exception ex)
            {
                Trace.Log("应用设置异常", ex);
                _feedback.Foreground = new SolidColorBrush(Color.FromRgb(0xD1, 0x34, 0x38));
                _feedback.Text = "应用失败：" + ex.Message;
            }
        }
    }

    // ========================================================================
    //  图标：立方体 + 闪电（矢量，无外部资源）
    // ========================================================================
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
            Add(g, "M4,7 L12,3 L20,7 L20,16 L12,20 L4,16 Z", "#FFFBFBFB", "#FF0063B1", 1.2);
            Add(g, "M12,3 L12,11 L20,7", "#FFE5F3FF", "#FF0063B1", 1.0);
            Add(g, "M4,7 L12,11 L20,7", "#FFE5F3FF", "#FF0063B1", 1.0);
            Add(g, "M13,7.5 L9,12.5 L11.6,12.5 L10.4,17 L15.2,11.4 L12.4,11.4 Z", "#FFFFC53D", "#FF9D5D00", 0.6);
            g.Freeze();
            _g = g;
            var img = new DrawingImage(g);
            img.Freeze();
            _img = img;
        }

        private static void Add(DrawingGroup g, string data, string fill, string stroke, double w)
        {
            var geo = Geometry.Parse(data);
            geo.Freeze();
            var fb = (SolidColorBrush)new BrushConverter().ConvertFromString(fill);
            fb.Freeze();
            var sb = (SolidColorBrush)new BrushConverter().ConvertFromString(stroke);
            sb.Freeze();
            var pen = new Pen(sb, w);
            pen.Freeze();
            var dg = new GeometryDrawing { Geometry = geo, Brush = fb, Pen = pen };
            dg.Freeze();
            g.Children.Add(dg);
        }
    }
}
