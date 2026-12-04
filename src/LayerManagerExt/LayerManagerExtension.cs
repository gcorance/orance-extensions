// ============================================================================
//  LayerManagerExt —— AutoCAD Duotab 扩展（v3）
//
//  交互：
//    · 扩展列表占一行「图层管理」，点击 → 弹出竖版分组面板（TongMsk 风格）
//    · CAD 快捷命令（默认 GGGG）：只在 Duotab 扩展管理设置页设置（「应用」即生效）
//    · 面板底部「设置」→ 独立 WPF 设置窗口：按分组显示图层、可过滤、
//      颜色用 ACI 色盘选择器、线型用下拉（读当前图线型表）；
//      每行 − / +（删除 / 插入副本），底部 导入/导出（*.layers.json）；
//      主面板点图层应用后自动关窗并联动关闭设置窗
//    · 图标：内置矢量 DrawingGroup（无需外部图片资源）
//
//  打包：python pack_dtx.py  →  LayerManager.dtx → Duotab/extensions/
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
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Path = System.IO.Path;
using Rectangle = System.Windows.Shapes.Rectangle;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Internal;
using Autodesk.AutoCAD.Runtime;
using Class;
using Duotab.Class;
using Duotab.DocumentTab;
using Duotab.FucPackage;
using Duotab.ViewModel;
using Application = Autodesk.AutoCAD.ApplicationServices.Application;
using Exception = System.Exception;
using MessageBox = System.Windows.MessageBox;

namespace LayerManagerExt
{
    // ========================================================================
    //  数据模型
    // ========================================================================
    [DataContract]
    public class LayerDef
    {
        // 注意：必须是属性而不是字段，否则 WPF DataGrid 绑定不到值（表格显示为空的原因）
        [DataMember] public string Group { get; set; } = "通用";
        [DataMember] public string Name { get; set; } = "";
        [DataMember] public string Linetype { get; set; } = "Continuous";
        [DataMember] public short ColorIndex { get; set; } = 7;
        [DataMember] public bool Plottable { get; set; } = true;
        [DataMember] public string Description { get; set; } = "";
    }

    /// <summary>图层预设导入/导出文件格式（*.layers.json）。</summary>
    [DataContract]
    public class LayerPresetFile
    {
        [DataMember] public string App { get; set; } = "LayerManagerExt";
        [DataMember] public int Version { get; set; } = 1;
        [DataMember] public List<LayerDef> Layers { get; set; } = new List<LayerDef>();
    }

    [DataContract]
    public class ExtensionSettings
    {
        /// <summary>CAD 快捷命令（命令名即该字符串，如 GGGG）。</summary>
        [DataMember] public string CommandAlias { get; set; } = "GGGG";
        /// <summary>主面板复选框：勾选后点击图层按钮会把当前选中的物体移入该图层。</summary>
        [DataMember] public bool MoveSelectedToLayer { get; set; } = false;
        [DataMember] public List<LayerDef> Layers { get; set; } = DefaultLayers();

        public static string DefaultPath
        {
            get
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "LayerManagerExt");
                Directory.CreateDirectory(dir);
                return Path.Combine(dir, "settings.json");
            }
        }

        /// <summary>命令名规范化：去空格、去前导 C:、仅保留字母数字下划线。</summary>
        public static string NormalizeAlias(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "GGGG";
            s = s.Trim();
            if (s.StartsWith("C:", StringComparison.OrdinalIgnoreCase)) s = s.Substring(2);
            s = new string(s.Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray());
            return string.IsNullOrEmpty(s) ? "GGGG" : s.ToUpperInvariant();
        }

        public void Save(string path)
        {
            if (Layers == null || Layers.Count == 0) Layers = DefaultLayers();
            using (var ms = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(ExtensionSettings)).WriteObject(ms, this);
                File.WriteAllText(path, Encoding.UTF8.GetString(ms.ToArray()));
            }
        }

        public static ExtensionSettings Load(string path)
        {
            ExtensionSettings s = null;
            if (File.Exists(path))
            {
                try
                {
                    using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(File.ReadAllText(path))))
                        s = (ExtensionSettings)new DataContractJsonSerializer(typeof(ExtensionSettings)).ReadObject(ms);
                }
                catch { s = null; }
            }
            if (s == null) s = new ExtensionSettings();
            if (s.Layers == null || s.Layers.Count == 0) s.Layers = DefaultLayers();  // 兜底：永不空表
            if (string.IsNullOrWhiteSpace(s.CommandAlias)) s.CommandAlias = "GGGG";
            return s;
        }

        // 出厂预设：逐字对应 LSP lay:tongmsk
        public static List<LayerDef> DefaultLayers()
        {
            var L = new List<LayerDef>();
            void A(string g, string n, string lt, short c, bool p, string d)
                => L.Add(new LayerDef { Group = g, Name = n, Linetype = lt, ColorIndex = c, Plottable = p, Description = d });

            A("竖向构件", "S-钢柱-尺寸", "Continuous", 3, true, "只在竖向构件布置图中绘制的尺寸");
            A("竖向构件", "S-钢柱-文字", "Continuous", 7, true, "只在竖向构件布置图中绘制的文字");
            A("竖向构件", "S-通用-钢柱", "Continuous", 2, true, "钢柱轮廓线，可用于布置图和大样图");
            A("竖向构件", "S-通用-钢柱-下层", "Continuous", 54, true, "平面图中柱变截面时，此层用于表示下层柱");
            A("竖向构件", "S-通用-钢柱-上层", "Continuous", 25, true, "平面图中柱变截面时，此层用于表示上层柱");
            A("竖向构件", "S-通用-墙", "Continuous", 3, true, "实线墙");
            A("竖向构件", "S-通用-墙-填充", "Continuous", 137, true, "只用于剪力墙的填充");

            A("梁图", "S-钢梁-尺寸", "Continuous", 3, true, "在结构平面布置图中绘制的尺寸");
            A("梁图", "S-钢梁-文字", "Continuous", 7, true, "在结构平面布置图中绘制的文字");
            A("梁图", "S-钢梁-梁编号", "Continuous", 7, true, "钢梁编号");
            A("梁图", "S-通用-钢主梁-实线", "Continuous", 3, true, "钢主梁轮廓线");
            A("梁图", "S-通用-钢次梁-实线", "Continuous", 4, true, "钢次梁轮廓线");
            A("梁图", "S-通用-梁-实线", "Continuous", 4, true, "实线梁");
            A("梁图", "S-通用-梁-虚线", "DASH", 4, true, "虚线梁");

            A("板图", "S-板配筋-尺寸", "Continuous", 3, true, "只在板配筋图中绘制的尺寸");
            A("板图", "S-板配筋-文字", "Continuous", 7, true, "只在板配筋图中绘制的文字");
            A("板图", "S-板配筋-细辅助线", "Continuous", 21, true, "只在板配筋图中绘制的各种细线");
            A("板图", "S-板配筋-填充-灰度", "Continuous", 24, true, "只在板配筋图中绘制的填充");
            A("板图", "S-板配筋-轮廓线", "Continuous", 93, true, "只在板配筋图中绘制的轮廓线");
            A("板图", "S-板配筋-轮廓线-虚线", "DASH", 93, true, "只在板配筋图中绘制的虚线轮廓线");
            A("板图", "S-板配筋-钢筋", "Continuous", 1, true, "只在板配筋图中绘制的钢筋");

            A("通用", "S-通用-轮廓线", "Continuous", 40, true, "轮廓层，画详图模板线、平面洞口、平面线脚轮廓线表格线等");
            A("通用", "S-通用-尺寸", "Continuous", 71, true, "公用尺寸层");
            A("通用", "S-通用-文字", "Continuous", 7, true, "用于结构设计总说明");
            A("通用", "S-通用-细辅助线", "Continuous", 21, true, "辅助线层，画标高线引出线等各种需要用细线绘出的内容");
            A("通用", "S-通用-填充-灰度", "Continuous", 25, true, "灰度填充层，用于柱墙等的灰度填充");
            A("通用", "S-通用-柱", "Continuous", 2, true, "实线柱");
            A("通用", "S-通用-钢筋", "Continuous", 1, true, "钢筋层");

            A("通用1", "S-通用-尺寸1", "Continuous", 191, true, "备用公用尺寸层，用在部分想与尺寸层分开的地方");
            A("通用1", "S-通用-文字1", "Continuous", 53, true, "第二文字层");
            A("通用1", "S-板配筋-索引", "Continuous", 234, true, "");
            A("通用1", "S-墙身索引-节点", "Continuous", 37, true, "索引节点、详图、图集等");
            A("通用1", "S-钢结构-板件轮廓", "Continuous", 121, true, "钢结构大样中的板件");
            A("通用1", "S-钢结构-板件轮廓-虚线", "DASH", 205, true, "S-钢结构-板件轮廓-虚线");
            A("通用1", "S-钢结构-板件轮廓1", "Continuous", 40, true, "钢结构大样中的板件1，有必要与板件层区别时");
            A("通用1", "S-钢结构-板件轮廓1-虚线", "DASH", 222, true, "钢结构大样中的板件1虚轮廓，有必要与板件层区别时");
            A("通用1", "S-通用-轮廓线-虚线", "DASH", 93, true, "虚线轮廓层");

            A("节点", "S-钢结构-尺寸", "Continuous", 3, true, "只在钢结构大样图中绘制的尺寸");
            A("节点", "S-钢结构-文字", "Continuous", 7, true, "只在钢结构大样图中绘制的文字");
            A("节点", "0", "Continuous", 7, true, "");
            A("节点", "S-钢结构-细辅助线", "Continuous", 21, true, "只在钢结构大样图中绘制的各种细线");
            A("节点", "S-钢结构-栓钉", "Continuous", 21, true, "只在钢结构大样图中绘制栓钉");
            A("节点", "S-通用-临时", "DASH", 6, false, "临时层,画出图时不打印出来的临时物体");
            A("节点", "S-钢结构-焊缝", "Continuous", 7, true, "焊缝层");
            A("节点", "S-通用-混凝土轮廓", "Continuous", 40, true, "");

            A("其他", "S-通用-轴线-尺寸", "Continuous", 3, true, "轴线尺寸层");
            A("其他", "S-通用-轴线-编号", "Continuous", 3, true, "轴线编号层");
            A("其他", "S-通用-轴线", "CENTER", 9, true, "轴线层");
            A("其他", "S-楼梯-实线", "Continuous", 42, true, "");
            A("其他", "S-楼梯-虚线", "DASH", 42, true, "");
            A("其他", "S-通用-临时1", "DASH", 191, false, "第二临时层");
            return L;
        }
    }

    // ========================================================================
    //  CAD 快捷命令：把别名（如 GGGG）直接注册为原生 CAD 命令
    //  之前用 SendStringToExecute 投递 lisp 定义，时机不可靠导致失效；
    //  改为 Utils.AddCommand(组名, 别名, 别名, flags, 回调) —— 命令行输入即触发。
    // ========================================================================
    public static class QuickCommand
    {
        public const string InternalCommand = "Duotab_LayerManager";
        private static string _currentAlias;
        private static Action _onInvoke;

        /// <summary>注册/更新快捷命令。force=true 时即使同名也强制重注册（设置保存后调用）。</summary>
        public static void Register(string alias, Action onInvoke, bool force = false)
        {
            _onInvoke = onInvoke;
            alias = ExtensionSettings.NormalizeAlias(alias);
            if (!force && alias == _currentAlias) return;

            // 无论新旧，先把两个可能的命令名都摘掉，避免重注册冲突
            if (_currentAlias != null)
            {
                try { Utils.RemoveCommand("Duotab", _currentAlias); } catch { }
            }
            try { Utils.RemoveCommand("Duotab", alias); } catch { }
            _currentAlias = null;

            try
            {
                // (CommandFlags)64 是 NoPaperSpace：在布局空间会"未知命令"，看起来就像快捷键失效
                Utils.AddCommand("Duotab", alias, alias, (CommandFlags)0,
                    new CommandCallback(() => _onInvoke?.Invoke()));
                _currentAlias = alias;
                try
                {
                    Application.DocumentManager.MdiActiveDocument?.Editor
                        .WriteMessage($"\n图层管理：快捷命令 {alias} 已生效。");
                }
                catch { }
            }
            catch (Exception ex)
            {
                try
                {
                    Application.DocumentManager.MdiActiveDocument?.Editor
                        .WriteMessage($"\n图层管理：快捷命令 {alias} 注册失败 - {ex.Message}");
                }
                catch { }
            }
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
    public class LayerManagerClass : IDTExtension, INotifyPropertyChanged
    {
        private static LayerManagerWindow _panelWindow;
        private ExtensionSettings _settings;
        private readonly string _settingsPath = ExtensionSettings.DefaultPath;

        // ---------------- IDTExtension 元数据 ----------------
        public string Guid => "5A1C9E42-8B3D-4F76-9E21-C7D0A31B6E08";
        public Version LimitedVersion => new Version("4.0.0.0");
        public Version Version => new Version("3.4.0.0");
        public string Name => "图层管理";
        public string Description => "";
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
        public string Date { get; set; } = "2026/11/20";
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
        protected void RaisePropertyChanged(string name)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        // ---------------- 生命周期 ----------------
        public LayerManagerClass()
        {
            _live++;
            _current = this;
            _settings = ExtensionSettings.Load(_settingsPath);
            if (DocumentTab.DocWindow != null)
                DocumentTab.DocWindow.Dispatcher.Invoke(Initial);
            else
                Initial();
        }

        // Duotab 可能每次打开设置页都新建扩展实例；旧实例 Dispose 时不能把命令摘掉，
        // 否则刚注册的快捷命令就"失效"了。命令回调走静态转发，只有最后一个实例注销。
        private static int _live;
        private static LayerManagerClass _current;
        private static void ShowPanelCmd() => _current?.ShowPanel();

        private void Initial()
        {
            Utils.AddCommand("Duotab", QuickCommand.InternalCommand, QuickCommand.InternalCommand,
                (CommandFlags)0, new CommandCallback(ShowPanelCmd));
            QuickCommand.Register(_settings.CommandAlias, ShowPanelCmd);
        }

        public void Dispose()
        {
            _live--;
            if (_live <= 0)
            {
                QuickCommand.Unregister();
                try { Utils.RemoveCommand("Duotab", QuickCommand.InternalCommand); } catch { }
                _current = null;
            }
            if (_live <= 0) ClosePanel();
        }

        internal ExtensionSettings GetSettings()
        {
            _settings = ExtensionSettings.Load(_settingsPath);   // 每次进设置都读盘，避免空表
            return _settings;
        }

        internal void ReloadSettings()
        {
            _settings = ExtensionSettings.Load(_settingsPath);
            QuickCommand.Register(_settings.CommandAlias, ShowPanelCmd, force: true);
            if (_panelWindow != null) _panelWindow.Reload(_settings);
        }

        /// <summary>只应用快捷命令：规范化 → 存盘 → 立即重注册。返回规范化后的别名。</summary>
        internal string ApplyAlias(string rawAlias)
        {
            _settings.CommandAlias = ExtensionSettings.NormalizeAlias(rawAlias);
            _settings.Save(_settingsPath);
            ReloadSettings();
            return _settings.CommandAlias;
        }

        // ---------------- 面板 ----------------
        private void ShowPanel()
        {
            void Show()
            {
                if (_panelWindow == null)
                {
                    _panelWindow = new LayerManagerWindow(_settings)
                    {
                        Title = "TongMsk常用图层管理 by:GaoChen",
                        WindowStartupLocation = WindowStartupLocation.CenterScreen,
                        SizeToContent = SizeToContent.WidthAndHeight,
                        ResizeMode = ResizeMode.CanResize,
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
            if (w != null) w.Dispatcher.Invoke(() => w.Close());
        }

        // ---------------- 独立设置窗口（面板「设置」按钮打开） ----------------
        private static LayerSettingsWindow _settingsWindow;

        internal static void ShowSettingsWindow()
        {
            void Show()
            {
                if (_settingsWindow == null)
                {
                    var ext = _current;
                    var s = ext != null ? ext.GetSettings()
                                        : ExtensionSettings.Load(ExtensionSettings.DefaultPath);
                    _settingsWindow = new LayerSettingsWindow(ext, s)
                    {
                        Title = "图层管理 - 设置",
                        WindowStartupLocation = WindowStartupLocation.CenterScreen,
                        Width = 780,
                        Height = 600,
                        MinWidth = 640,
                        MinHeight = 420
                    };
                    _settingsWindow.Closed += (s2, e2) => _settingsWindow = null;
                }
                _settingsWindow.Show();
                _settingsWindow.Activate();
            }

            if (DocumentTab.DocWindow != null) DocumentTab.DocWindow.Dispatcher.Invoke(Show);
            else Show();
        }

        /// <summary>正常工作点图层后联动关闭设置窗（避免窗口滞留）。</summary>
        internal static void CloseSettingsWindow()
        {
            var w = _settingsWindow; _settingsWindow = null;
            if (w != null)
            {
                try { w.Dispatcher.Invoke(() => w.Close()); } catch { }
            }
        }

        // ---------------- 图层操作 ----------------
        public static bool SetLayerCurrent(LayerDef def, out string message)
        {
            try { return SetLayerCurrentCore(def, out message); }
            catch (Exception ex) { message = ex.Message; return false; }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static bool SetLayerCurrentCore(LayerDef def, out string message)
        {
            message = null;
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) { message = "没有活动文档"; return false; }

            using (doc.LockDocument())
            using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
            {
                try
                {
                    Database db = doc.Database;
                    var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForWrite);

                    if (!lt.Has(def.Name))
                    {
                        EnsureLinetype(tr, db, def.Linetype);
                        using (var ltr = new LayerTableRecord())
                        {
                            ltr.Name = def.Name;
                            ltr.Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(ColorMethod.ByAci, def.ColorIndex);
                            ltr.LinetypeObjectId = GetLinetypeId(tr, db, def.Linetype);
                            ltr.IsPlottable = def.Plottable;
                            ltr.Description = def.Description ?? "";
                            lt.Add(ltr);
                            tr.AddNewlyCreatedDBObject(ltr, true);
                        }
                    }
                    else
                    {
                        var exist = (LayerTableRecord)tr.GetObject(lt[def.Name], OpenMode.ForWrite);
                        exist.IsPlottable = def.Plottable;
                        if (string.IsNullOrEmpty(exist.Description) && !string.IsNullOrEmpty(def.Description))
                            exist.Description = def.Description;
                    }

                    db.Clayer = lt[def.Name];
                    doc.Editor.WriteMessage($"\n当前图层：{def.Name}");
                    tr.Commit();
                    return true;
                }
                catch (Exception ex) { message = ex.Message; return false; }
            }
        }

        /// <summary>把当前 PICKFIRST 选中的物体移入指定图层。返回移动数量，-1 = 出错。</summary>
        public static int MoveSelectionToLayer(LayerDef def, out string message)
        {
            try { return MoveSelectionToLayerCore(def, out message); }
            catch (Exception ex) { message = ex.Message; return -1; }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static int MoveSelectionToLayerCore(LayerDef def, out string message)
        {
            message = null;
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) { message = "没有活动文档"; return -1; }

            // 读取预选集（框选/夹点选择），没有选中就静默返回 0
            ObjectId[] ids = null;
            try
            {
                var psr = doc.Editor.SelectImplied();
                if (psr.Status == Autodesk.AutoCAD.EditorInput.PromptStatus.OK && psr.Value != null)
                    ids = psr.Value.GetObjectIds();
            }
            catch { ids = null; }
            if (ids == null || ids.Length == 0) return 0;

            using (doc.LockDocument())
            using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
            {
                try
                {
                    Database db = doc.Database;
                    var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                    if (!lt.Has(def.Name)) { message = $"图层 {def.Name} 不存在"; return -1; }
                    ObjectId layerId = lt[def.Name];

                    int n = 0, fail = 0;
                    foreach (ObjectId id in ids)
                    {
                        try
                        {
                            if (tr.GetObject(id, OpenMode.ForWrite) is Entity ent)
                            {
                                ent.LayerId = layerId;
                                n++;
                            }
                        }
                        catch { fail++; }   // 锁定图层等个别对象失败不影响其余
                    }
                    doc.Editor.WriteMessage(fail > 0
                        ? $"\n已将 {n} 个对象置入图层 {def.Name}（{fail} 个失败：可能位于锁定图层）"
                        : $"\n已将 {n} 个对象置入图层 {def.Name}");
                    tr.Commit();
                    return n;
                }
                catch (Exception ex) { message = ex.Message; return -1; }
            }
        }

        private static void EnsureLinetype(Transaction tr, Database db, string name)        {
            var lt = (LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForRead);
            if (lt.Has(name)) return;
            try { db.LoadLineTypeFile(name, "acad.lin"); } catch { }
        }

        private static ObjectId GetLinetypeId(Transaction tr, Database db, string name)
        {
            var lt = (LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForRead);
            return lt.Has(name) ? lt[name] : lt["Continuous"];
        }

        public static string GetCurrentLayerName()
        {
            try { return ReadCurrentLayerName(); }   // CAD 程序集缺失时 JIT 异常在入口，必须外层接
            catch { return null; }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static string ReadCurrentLayerName()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return null;
            using (doc.LockDocument())
            using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
            {
                var ltr = (LayerTableRecord)tr.GetObject(doc.Database.Clayer, OpenMode.ForRead);
                return ltr.Name;
            }
        }
    }

    // ========================================================================
    //  面板：竖版分组列布局（仿 TongMsk DCL 面板）
    //  每列一个分组：标题条 + 竖排图层按钮；底部「关闭」
    // ========================================================================
    public class LayerManagerWindow : Window
    {
        private ExtensionSettings _settings;
        private StackPanel _columnsPanel;

        public LayerManagerWindow(ExtensionSettings settings)
        {
            // 统一主题：自包含主题包（B 打底）+ 宿主字典（A 增强）
            global::DuotabUi.UiKit.MergeTheme(this);
            _settings = settings;
            Background = DuotabUi.AppBackground;   // 基准 AppBackground #FFF0F0F0
            Content = BuildUi();
            Refresh();
        }

        internal void Reload(ExtensionSettings settings)
        {
            _settings = settings;
            Refresh();
        }

        private UIElement BuildUi()
        {
            var root = new StackPanel { Margin = new Thickness(8) };

            var scroll = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                MaxHeight = 640
            };
            _columnsPanel = new StackPanel { Orientation = Orientation.Horizontal };
            scroll.Content = _columnsPanel;
            root.Children.Add(scroll);

            // 底部按钮行：设置（独立 WPF 设置窗口） + 关闭
            var btnBar = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 8, 0, 0)
            };
            // 复选框：选中物体 → 点图层 = 置入该图层
            var moveChk = new CheckBox
            {
                Content = "选中物体置入图层",
                VerticalAlignment = VerticalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                IsChecked = _settings.MoveSelectedToLayer,
                Margin = new Thickness(0, 0, 10, 0),
                ToolTip = "勾选后：先在图中框选物体，再点图层按钮，所选物体将移入该图层（图层同时置为当前）；未选中物体时只切换当前层。"
            };
            moveChk.Checked += (s, e) => SaveMoveFlag(true);
            moveChk.Unchecked += (s, e) => SaveMoveFlag(false);
            btnBar.Children.Add(moveChk);

            var settings = DuotabUi.MakeButton("设置", 80,
                "打开独立设置窗口：按分组显示图层（可过滤），颜色/线型用选择器修改",
                new Thickness(0, 0, 10, 0));
            settings.Click += (s, e) => LayerManagerClass.ShowSettingsWindow();
            btnBar.Children.Add(settings);
            var close = DuotabUi.MakeButton("关闭", 80);
            close.Click += (s, e) => Close();
            btnBar.Children.Add(close);
            root.Children.Add(btnBar);
            return root;
        }

        private void Refresh()
        {
            if (_columnsPanel == null) return;
            _columnsPanel.Children.Clear();

            string current = LayerManagerClass.GetCurrentLayerName();

            foreach (var grp in _settings.Layers.GroupBy(l => l.Group ?? "").OrderBy(g => GroupOrder(g.Key)))
            {
                var defs = grp.Where(l => l != null && !string.IsNullOrWhiteSpace(l.Name)).ToList();
                if (defs.Count == 0) continue;

                // 一列 = 一个分组
                var col = new StackPanel { Margin = new Thickness(4, 0, 4, 0), Width = 152 };

                var title = new Border
                {
                    Background = DuotabUi.NormalBorder,       // 基准边框灰 #FFE5E5E5
                    BorderThickness = new Thickness(0),
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(4, 3, 4, 3),
                    Margin = new Thickness(0, 0, 0, 4)
                };
                title.Child = new TextBlock
                {
                    Text = grp.Key,
                    FontWeight = FontWeights.Bold,
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                col.Children.Add(title);

                foreach (var def in defs)
                    col.Children.Add(MakeLayerButton(def, def.Name == current));

                _columnsPanel.Children.Add(col);
            }
        }

        private Button MakeLayerButton(LayerDef def, bool isCurrent)
        {
            // 基准按钮外观（白底圆角 5）+ 底部一条图层色细线；当前层边框走强调蓝 #FF0063B1
            var btn = new Button
            {
                Template = DuotabUi.ButtonTemplate(),
                Background = DuotabUi.NormalBackground,
                BorderBrush = isCurrent ? DuotabUi.Blue : DuotabUi.NormalBorder,
                BorderThickness = isCurrent ? new Thickness(1.5) : new Thickness(1),
                FocusVisualStyle = null,
                Foreground = DuotabUi.ForegroundBrush,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch,
                Margin = new Thickness(0, 0, 0, 3),
                Cursor = Cursors.Hand
            };
            // 底部细线 = 图层颜色（放在 Border 内部，随按钮宽度拉伸）
            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3) });
            var textHost = new Border
            {
                Child = new TextBlock
                {
                    Text = def.Name,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Foreground = DuotabUi.ForegroundBrush,
                    Margin = new Thickness(6, 2, 4, 2)
                }
            };
            Grid.SetRow(textHost, 0);
            var colorLine = new Rectangle { Fill = AciPalette.Brush(def.ColorIndex), Height = 3, VerticalAlignment = VerticalAlignment.Bottom };
            Grid.SetRow(colorLine, 1);
            grid.Children.Add(textHost);
            grid.Children.Add(colorLine);
            btn.Content = grid;

            btn.ToolTip = string.IsNullOrEmpty(def.Description)
                ? $"颜色:{def.ColorIndex}  线型:{def.Linetype}  打印:{(def.Plottable ? "是" : "否")}"
                : $"{def.Description}\n颜色:{def.ColorIndex}  线型:{def.Linetype}  打印:{(def.Plottable ? "是" : "否")}";

            btn.Click += (s, e) =>
            {
                // 先置为当前层（同时确保图层/线型存在），勾选状态下再把选中物体移入
                if (LayerManagerClass.SetLayerCurrent(def, out string err))
                {
                    string moveErr = null;
                    if (_settings != null && _settings.MoveSelectedToLayer)
                        LayerManagerClass.MoveSelectionToLayer(def, out moveErr);
                    if (moveErr != null) MessageBox.Show(moveErr, "图层管理", MessageBoxButton.OK, MessageBoxImage.Warning);
                    Close();                                   // 面板自动关闭
                    LayerManagerClass.CloseSettingsWindow();   // 联动关闭设置窗（如开着）
                }
                else if (err != null) MessageBox.Show(err, "图层管理");
            };
            return btn;
        }

        /// <summary>复选框状态即时持久化（无需再点保存）。</summary>
        private void SaveMoveFlag(bool on)
        {
            if (_settings == null) return;
            try
            {
                _settings.MoveSelectedToLayer = on;
                _settings.Save(ExtensionSettings.DefaultPath);
            }
            catch { /* 存盘失败不影响使用 */ }
        }

        public static int GroupOrder(string g)
        {
            switch (g)
            {
                case "竖向构件": return 0;
                case "梁图": return 1;
                case "板图": return 2;
                case "通用": return 3;
                case "通用1": return 4;
                case "节点": return 5;
                case "其他": return 6;
                default: return 99;
            }
        }

        private static bool IsBright(short aci) => AciPalette.IsBright(aci);
    }
    // ========================================================================
    //  Duotab UI 样式基准（duotab-dtx-dev skill / ui-style-baseline.md）
    //  代码构建面板用的调色板与按钮模板：
    //  圆角 5、边 #FFE5E5E5、底 #FFFBFBFB、悬停 #FFF6F6F6 / 按压 #FFF0F0F0、
    //  禁用 Opacity 0.6、FocusVisualStyle=null、强调蓝 #FF0063B1。
    //  ========================================================================
    internal static class DuotabUi
    {
        public static readonly SolidColorBrush AppBackground = Freeze(0xF0, 0xF0, 0xF0);
        public static readonly SolidColorBrush NormalBackground = Freeze(0xFB, 0xFB, 0xFB);
        public static readonly SolidColorBrush NormalBorder = Freeze(0xE5, 0xE5, 0xE5);
        public static readonly SolidColorBrush HoverBackground = Freeze(0xF6, 0xF6, 0xF6);
        public static readonly SolidColorBrush PressedBackground = Freeze(0xF0, 0xF0, 0xF0);
        public static readonly SolidColorBrush Blue = Freeze(0x00, 0x63, 0xB1);
        public static readonly SolidColorBrush HoverPrimaryBackground = Freeze(0x00, 0x57, 0x9C);
        public static readonly SolidColorBrush PressedPrimaryBackground = Freeze(0x00, 0x4B, 0x87);
        public static readonly SolidColorBrush LightBlue = Freeze(0xE5, 0xF3, 0xFF);
        public static readonly SolidColorBrush SubForeground = Freeze(0x80, 0x80, 0x80);
        public static readonly SolidColorBrush ForegroundBrush = Freeze(0x00, 0x00, 0x00);

        private static SolidColorBrush Freeze(byte r, byte g, byte b)
        {
            var b2 = new SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
            b2.Freeze();
            return b2;
        }

        private static ControlTemplate _buttonTemplate;
        private static ControlTemplate _primaryButtonTemplate;

        /// <summary>
        /// 基准按钮模板（圆角 5，悬停/按压/禁用三态，FocusVisualStyle=null）。
        /// 背景/边框走 TemplateBinding：普通按钮给白底、主按钮给蓝底都能生效
        /// （此前写死 NormalBackground，主按钮蓝底被覆盖成白底 + 白字 = 空白按钮）。
        /// </summary>
        public static ControlTemplate ButtonTemplate(bool isPrimary = false)
        {
            if (isPrimary)
            {
                if (_primaryButtonTemplate != null) return _primaryButtonTemplate;
                _primaryButtonTemplate = BuildButtonTemplate(HoverPrimaryBackground, PressedPrimaryBackground);
                return _primaryButtonTemplate;
            }
            if (_buttonTemplate != null) return _buttonTemplate;
            _buttonTemplate = BuildButtonTemplate(HoverBackground, PressedBackground);
            return _buttonTemplate;
        }

        private static ControlTemplate BuildButtonTemplate(SolidColorBrush hoverBg, SolidColorBrush pressedBg)
        {
            var fBorder = new FrameworkElementFactory(typeof(Border), "Bd");
            fBorder.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            fBorder.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
            fBorder.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            fBorder.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
            fBorder.SetValue(Border.SnapsToDevicePixelsProperty, true);

            var fPresenter = new FrameworkElementFactory(typeof(ContentPresenter));
            fPresenter.SetValue(ContentPresenter.MarginProperty, new Thickness(0));
            // 对齐跟控件的 HorizontalContentAlignment/VerticalContentAlignment 走
            // （普通按钮居中，图层按钮整行拉伸，色条才能铺满）
            fPresenter.SetValue(FrameworkElement.HorizontalAlignmentProperty,
                new TemplateBindingExtension(Control.HorizontalContentAlignmentProperty));
            fPresenter.SetValue(FrameworkElement.VerticalAlignmentProperty,
                new TemplateBindingExtension(Control.VerticalContentAlignmentProperty));
            fPresenter.SetValue(ContentPresenter.RecognizesAccessKeyProperty, true);
            fBorder.AppendChild(fPresenter);

            var t = new ControlTemplate(typeof(Button)) { VisualTree = fBorder };

            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BackgroundProperty, hoverBg, "Bd"));
            t.Triggers.Add(hover);

            var pressed = new Trigger { Property = Button.IsPressedProperty, Value = true };
            pressed.Setters.Add(new Setter(Border.BackgroundProperty, pressedBg, "Bd"));
            t.Triggers.Add(pressed);

            var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            disabled.Setters.Add(new Setter(Control.ForegroundProperty, global::DuotabUi.UiKit.WeakForeground));
            t.Triggers.Add(disabled);

            t.Seal();
            return t;
        }

        /// <summary>按基准样式造按钮（FocusVisualStyle=null、禁用 Opacity）。</summary>
        public static Button MakeButton(string content, double width = double.NaN,
            string toolTip = null, Thickness? margin = null, bool isPrimary = false)
        {
            var b = new Button
            {
                Content = content,
                Height = 28,
                FocusVisualStyle = null,
                Template = ButtonTemplate(isPrimary),
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Foreground = isPrimary ? Brushes.White : ForegroundBrush,
                Background = isPrimary ? Blue : NormalBackground,
                BorderBrush = isPrimary ? Blue : NormalBorder,
                ToolTip = toolTip
            };
            if (!double.IsNaN(width)) b.Width = width;
            if (margin.HasValue) b.Margin = margin.Value;
            return b;
        }

        /// <summary>次级灰色小标签（基准 SubForegroud）。</summary>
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
    //  ACI 色值工具（面板 / 色盘选择器共用）
    // ========================================================================
    internal static class AciPalette
    {
        /// <summary>ACI 颜色号 → WPF 画刷。CAD 内走真值表；宿主/无 CAD 时退回近似配色。</summary>
        public static SolidColorBrush Brush(short aci)
        {
            try
            {
                var c = CadColor(aci);
                var b = new SolidColorBrush(System.Windows.Media.Color.FromRgb(c.R, c.G, c.B));
                b.Freeze(); return b;
            }
            catch { return FallbackBrush(aci); }
        }

        public static bool IsBright(short aci)
        {
            try
            {
                var m = CadColor(aci);
                return (0.299 * m.R + 0.587 * m.G + 0.114 * m.B) > 140;
            }
            catch
            {
                var f = FallbackColor(aci);
                return (0.299 * f.R + 0.587 * f.G + 0.114 * f.B) > 140;
            }
        }

        /// <summary>单独方法 + NoInlining：acdbmgd 缺失时的 JIT 解析异常发生在方法入口，
        /// 只有把调用点放进 try 才拦得住（否则整个窗口构造直接抛）。</summary>
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static System.Drawing.Color CadColor(short aci)
            => Autodesk.AutoCAD.Colors.Color.FromColorIndex(ColorMethod.ByAci, aci).ColorValue;

        private static SolidColorBrush FallbackBrush(short aci)
        {
            var c = FallbackColor(aci);
            var b = new SolidColorBrush(System.Windows.Media.Color.FromRgb(c.R, c.G, c.B));
            b.Freeze();
            return b;
        }

        /// <summary>ACI 近似配色（与 AutoCAD 索引色表同色系，仅供脱离 CAD 的调试宿主预览）。</summary>
        private static System.Drawing.Color FallbackColor(short aci)
        {
            switch (aci)
            {
                case 1: return System.Drawing.Color.FromArgb(255, 0, 0);
                case 2: return System.Drawing.Color.FromArgb(255, 255, 0);
                case 3: return System.Drawing.Color.FromArgb(0, 255, 0);
                case 4: return System.Drawing.Color.FromArgb(0, 255, 255);
                case 5: return System.Drawing.Color.FromArgb(0, 0, 255);
                case 6: return System.Drawing.Color.FromArgb(255, 0, 255);
                case 7: return System.Drawing.Color.FromArgb(255, 255, 255);
                case 8: return System.Drawing.Color.FromArgb(128, 128, 128);
                case 9: return System.Drawing.Color.FromArgb(192, 192, 192);
                case 250: return System.Drawing.Color.FromArgb(51, 51, 51);
                case 251: return System.Drawing.Color.FromArgb(91, 91, 91);
                case 252: return System.Drawing.Color.FromArgb(132, 132, 132);
                case 253: return System.Drawing.Color.FromArgb(173, 173, 173);
                case 254: return System.Drawing.Color.FromArgb(214, 214, 214);
                case 255: return System.Drawing.Color.FromArgb(255, 255, 255);
            }
            if (aci < 10 || aci > 249) return System.Drawing.Color.FromArgb(255, 255, 255);
            int idx = aci - 10;
            int hue = idx / 10;          // 0..23 → 色相
            int shade = idx % 10;        // 0..9  → 明暗/饱和
            double h = hue * 15.0;
            double v = 1.0 - shade * 0.09;
            double s = (shade % 2 == 0) ? 1.0 : 0.55;
            return HsvToRgb(h, s, Math.Max(0.15, v));
        }

        private static System.Drawing.Color HsvToRgb(double h, double s, double v)
        {
            int i = (int)(h / 60.0) % 6;
            double f = h / 60.0 - Math.Floor(h / 60.0);
            double p = v * (1 - s), q = v * (1 - f * s), t = v * (1 - (1 - f) * s);
            double r, g, b;
            switch (i)
            {
                case 0: r = v; g = t; b = p; break;
                case 1: r = q; g = v; b = p; break;
                case 2: r = p; g = v; b = t; break;
                case 3: r = p; g = q; b = v; break;
                case 4: r = t; g = p; b = v; break;
                default: r = v; g = p; b = q; break;
            }
            return System.Drawing.Color.FromArgb((int)(r * 255), (int)(g * 255), (int)(b * 255));
        }
    }

    // ========================================================================
    //  ACI 颜色选择器（模态对话框）
    //  布局仿 AutoCAD 索引色：第 1 行 1-9；中部 24 列（色相）× 10 行（明暗）= 10-249；
    //  底行 250-255 灰阶。点击色块直接选中返回。
    // ========================================================================
    public class LayerColorPicker : Window
    {
        public short SelectedAci { get; private set; }

        public LayerColorPicker(short current)
        {
            // 统一主题：自包含主题包（B 打底）+ 宿主字典（A 增强）
            global::DuotabUi.UiKit.MergeTheme(this);
            Title = "选择 ACI 颜色";
            SizeToContent = SizeToContent.WidthAndHeight;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;

            var root = new StackPanel { Margin = new Thickness(10) };

            root.Children.Add(new TextBlock
            {
                Text = $"当前：ACI {current}　—　点击色块即选中并关闭",
                Margin = new Thickness(0, 0, 0, 6)
            });

            var grid = new Grid { HorizontalAlignment = HorizontalAlignment.Center };
            const int hueCols = 24, shadeRows = 10;
            for (int c = 0; c < hueCols; c++)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
            for (int r = 0; r < shadeRows + 2; r++)   // 第 0 行 1-9，最后行 250-255
                grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(16) });

            void AddSwatch(short aci, int row, int col)
            {
                var b = new Border
                {
                    Background = AciPalette.Brush(aci),
                    BorderBrush = Brushes.DimGray,
                    BorderThickness = new Thickness(0.5),
                    Margin = new Thickness(0.5),
                    Cursor = Cursors.Hand,
                    ToolTip = $"ACI {aci}"
                };
                b.MouseLeftButtonDown += (s, e) =>
                {
                    SelectedAci = aci;
                    DialogResult = true;
                };
                Grid.SetRow(b, row);
                Grid.SetColumn(b, col);
                grid.Children.Add(b);
            }

            for (short aci = 1; aci <= 9; aci++) AddSwatch(aci, 0, aci - 1);
            for (short aci = 10; aci <= 249; aci++)
            {
                int idx = aci - 10;
                AddSwatch(aci, 1 + idx % shadeRows, idx / shadeRows);
            }
            for (short aci = 250; aci <= 255; aci++) AddSwatch(aci, shadeRows + 1, aci - 247);

            root.Children.Add(grid);
            Content = root;
        }
    }

    // ========================================================================
    //  独立图层设置窗口（面板「设置」打开）
    //  · 按分组显示图层（GroupBox），顶部过滤框（图层名/分组/说明，支持 * ? 通配）
    //  · 颜色 = ACI 色盘选择器；线型 = 下拉（当前图线型表 + 常用线型）；打印 = 勾选
    //  · 每行 − / +：删除该行 / 在其后插入副本（名称加“-副本”后缀，其余属性相同）
    //  · 底部 导入/导出：*.layers.json（替换或合并）；保存写入 settings.json
    // ========================================================================
    public class LayerSettingsWindow : Window
    {
        private readonly LayerManagerClass _ext;
        private readonly List<LayerDef> _layers;
        private readonly List<string> _linetypes;
        private readonly StackPanel _groupsHost = new StackPanel();
        private readonly TextBox _filterBox;
        private readonly TextBlock _countText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Opacity = 0.7 };
        private readonly Dictionary<Border, LayerDef> _rowMap = new Dictionary<Border, LayerDef>();
        private Border _selectedRow;
        private LayerDef _selected;

        public LayerSettingsWindow(LayerManagerClass ext, ExtensionSettings settings)
        {
            // 统一主题：自包含主题包（B 打底）+ 宿主字典（A 增强）
            global::DuotabUi.UiKit.MergeTheme(this);
            _ext = ext;
            _layers = settings.Layers ?? ExtensionSettings.DefaultLayers();
            _linetypes = GetLinetypeNames();

            Background = DuotabUi.AppBackground;   // 基准 AppBackground #FFF0F0F0

            var root = new DockPanel { Margin = new Thickness(10) };

            // ---- 顶部：过滤 ----
            var top = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
            var frow = new StackPanel { Orientation = Orientation.Horizontal };
            frow.Children.Add(DuotabUi.MakeLabel("过滤："));
            _filterBox = new TextBox { Width = 240, Margin = new Thickness(0, 0, 8, 0), VerticalContentAlignment = VerticalAlignment.Center };
            _filterBox.TextChanged += (s, e) => Rebuild();
            frow.Children.Add(_filterBox);
            frow.Children.Add(new TextBlock
            {
                Text = "（按图层名 / 分组 / 说明过滤，支持 * ? 通配）",
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = DuotabUi.SubForeground
            });
            top.Children.Add(frow);
            _countText.Foreground = DuotabUi.SubForeground;
            top.Children.Add(_countText);
            DockPanel.SetDock(top, Dock.Top);

            // ---- 底部按钮 ----
            var bar = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 8, 0, 0)
            };
            void Btn(string text, int w, RoutedEventHandler h, string tip = null, bool isPrimary = false)
            {
                var b = DuotabUi.MakeButton(text, w, tip, new Thickness(0, 0, 8, 0), isPrimary);
                b.Click += h;
                bar.Children.Add(b);
            }
            Btn("导入", 70, (s, e) => ImportLayers(), "从 *.layers.json 导入图层预设（可选替换或合并）");
            Btn("导出", 70, (s, e) => ExportLayers(), "把当前全部图层预设导出为 *.layers.json 文件");
            Btn("保存", 80, (s, e) => Save(), null, isPrimary: true);
            Btn("添加图层", 80, (s, e) => AddLayer());
            Btn("删除选中", 80, (s, e) => DeleteSelected(), "先单击选中一行再删除");
            Btn("恢复出厂", 90, (s, e) =>
            {
                if (MessageBox.Show("恢复出厂图层预设？（未保存的修改将丢失）", "图层管理",
                        MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK)
                {
                    _layers.Clear();
                    _layers.AddRange(ExtensionSettings.DefaultLayers());
                    Rebuild();
                }
            });
            Btn("关闭", 70, (s, e) => Close());
            DockPanel.SetDock(bar, Dock.Bottom);

            // ---- 中部：分组列表 ----
            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            scroll.Content = _groupsHost;

            root.Children.Add(top);
            root.Children.Add(bar);
            root.Children.Add(scroll);
            Content = root;

            Rebuild();
        }

        // ---------------- 构建 / 过滤 ----------------
        private void Rebuild()
        {
            _groupsHost.Children.Clear();
            _rowMap.Clear();
            _selectedRow = null;
            _selected = null;

            string pat = _filterBox?.Text?.Trim() ?? "";
            IEnumerable<LayerDef> match = _layers;
            if (pat.Length > 0)
                match = _layers.Where(l => WildMatch(l.Name, pat) || WildMatch(l.Group, pat) || WildMatch(l.Description, pat));
            var list = match.Where(l => l != null).ToList();

            int shown = 0;
            foreach (var grp in list.GroupBy(l => l.Group ?? "").OrderBy(g => GroupOrder(g.Key)))
            {
                var box = new GroupBox
                {
                    Header = $"{grp.Key}  ({grp.Count()})",
                    Margin = new Thickness(0, 0, 0, 6)
                };
                var host = new StackPanel();
                foreach (var def in grp)
                {
                    host.Children.Add(MakeRow(def));
                    shown++;
                }
                box.Content = host;
                _groupsHost.Children.Add(box);
            }

            _countText.Text = pat.Length > 0
                ? $"匹配 {shown} / 共 {_layers.Count} 个图层"
                : $"共 {_layers.Count} 个图层";
        }

        private static bool WildMatch(string text, string pattern)
        {
            if (string.IsNullOrEmpty(text)) return false;
            if (pattern.IndexOf('*') < 0 && pattern.IndexOf('?') < 0)
                return text.IndexOf(pattern, StringComparison.OrdinalIgnoreCase) >= 0;
            string rx = "^" + System.Text.RegularExpressions.Regex.Escape(pattern)
                .Replace(@"\*", ".*").Replace(@"\?", ".") + "$";
            return System.Text.RegularExpressions.Regex.IsMatch(text, rx, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }

        // ---------------- 单行 UI ----------------
        private UIElement MakeRow(LayerDef def)
        {
            var row = new Border
            {
                BorderBrush = Brushes.Gainsboro,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Background = Brushes.Transparent,
                Padding = new Thickness(2, 2, 2, 2)
            };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });    // − / +
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180) });   // 图层名
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });    // 颜色
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });   // 线型
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });    // 打印
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // 说明

            // − / +（删除该行 / 在其后插入副本）
            var ops = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var del = new Button { Content = "−", Width = 24, Height = 22, FontSize = 12, ToolTip = "删除该图层预设", Template = DuotabUi.ButtonTemplate(), Background = DuotabUi.NormalBackground, BorderBrush = DuotabUi.NormalBorder, FocusVisualStyle = null, Foreground = DuotabUi.ForegroundBrush };
            del.Click += (s, e) =>
            {
                if (MessageBox.Show($"删除图层预设「{def.Name}」？", "图层管理",
                        MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK)
                {
                    _layers.Remove(def);
                    Rebuild();
                }
            };
            var add = new Button { Content = "+", Width = 24, Height = 22, FontSize = 12, Margin = new Thickness(4, 0, 0, 0), ToolTip = "在该行后面新增一个副本（名称加“-副本”后缀，其余属性相同）", Template = DuotabUi.ButtonTemplate(), Background = DuotabUi.NormalBackground, BorderBrush = DuotabUi.NormalBorder, FocusVisualStyle = null, Foreground = DuotabUi.ForegroundBrush };
            add.Click += (s, e) =>
            {
                var copy = new LayerDef
                {
                    Group = def.Group,
                    Name = UniqueName((def.Name ?? "图层") + "-副本"),
                    Linetype = def.Linetype,
                    ColorIndex = def.ColorIndex,
                    Plottable = def.Plottable,
                    Description = def.Description
                };
                int idx = _layers.IndexOf(def);
                _layers.Insert(idx >= 0 ? idx + 1 : _layers.Count, copy);
                _filterBox.Text = "";     // 清过滤保证新行可见
                Rebuild();
            };
            ops.Children.Add(del);
            ops.Children.Add(add);
            Grid.SetColumn(ops, 0);

            // 图层名
            var name = new TextBox { Text = def.Name, Height = 22, VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 0) };
            name.TextChanged += (s, e) => def.Name = name.Text;
            Grid.SetColumn(name, 1);

            // 颜色（色块按钮 → ACI 色盘）
            var colorBtn = new Button
            {
                Background = AciPalette.Brush(def.ColorIndex),
                Height = 22,
                Margin = new Thickness(4, 0, 4, 0),
                ToolTip = $"颜色 ACI {def.ColorIndex} —— 点击打开色盘"
            };
            colorBtn.Click += (s, e) =>
            {
                var pick = new LayerColorPicker(def.ColorIndex);
                pick.Owner = this;
                if (pick.ShowDialog() == true)
                {
                    def.ColorIndex = pick.SelectedAci;
                    colorBtn.Background = AciPalette.Brush(def.ColorIndex);
                    colorBtn.ToolTip = $"颜色 ACI {def.ColorIndex} —— 点击打开色盘";
                }
            };
            Grid.SetColumn(colorBtn, 2);

            // 线型（下拉，可编辑）
            var lt = new ComboBox
            {
                ItemsSource = _linetypes,
                Text = def.Linetype,
                IsEditable = true,
                Height = 22,
                Margin = new Thickness(4, 0, 4, 0),
                ToolTip = "从下拉选择或直接输入线型名（应用时自动从 acad.lin 加载）"
            };
            lt.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent,
                new TextChangedEventHandler((s, e) => def.Linetype = lt.Text));
            lt.SelectionChanged += (s, e) => { if (lt.SelectedItem is string n) def.Linetype = n; };
            Grid.SetColumn(lt, 3);

            // 打印
            var plot = new CheckBox { IsChecked = def.Plottable, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, ToolTip = "打印" };
            plot.Checked += (s, e) => def.Plottable = true;
            plot.Unchecked += (s, e) => def.Plottable = false;
            Grid.SetColumn(plot, 4);

            // 说明
            var desc = new TextBox { Text = def.Description ?? "", Height = 22, VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };
            desc.TextChanged += (s, e) => def.Description = desc.Text;
            Grid.SetColumn(desc, 5);

            grid.Children.Add(ops);
            grid.Children.Add(name);
            grid.Children.Add(colorBtn);
            grid.Children.Add(lt);
            grid.Children.Add(plot);
            grid.Children.Add(desc);
            row.Child = grid;

            row.MouseLeftButtonDown += (s, e) => SelectRow(row, def);
            row.ToolTip = def.Description;

            _rowMap[row] = def;
            return row;
        }

        private void SelectRow(Border row, LayerDef def)
        {
            if (_selectedRow != null) _selectedRow.Background = Brushes.Transparent;
            _selectedRow = row;
            _selected = def;
            row.Background = DuotabUi.LightBlue;   // 基准浅蓝选中底 #FFE5F3FF
        }

        private void AddLayer()
        {
            string group = _layers.Count > 0 ? (_selected?.Group ?? _layers[_layers.Count - 1].Group ?? "通用") : "通用";
            var def = new LayerDef
            {
                Group = string.IsNullOrWhiteSpace(group) ? "通用" : group,
                Name = "S-新图层",
                Linetype = "Continuous",
                ColorIndex = 7,
                Plottable = true,
                Description = ""
            };
            _layers.Add(def);
            _filterBox.Text = "";     // 清过滤保证新行可见
            Rebuild();
        }

        private void DeleteSelected()
        {
            if (_selected == null)
            {
                MessageBox.Show("请先单击选中一行。", "图层管理", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (MessageBox.Show($"删除图层预设「{_selected.Name}」？", "图层管理",
                    MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK)
            {
                _layers.Remove(_selected);
                _selected = null;
                _selectedRow = null;
                Rebuild();
            }
        }

        // ---------------- 复制命名 / 导入导出 ----------------
        /// <summary>保证图层名在当前预设表中唯一（重名时追加 2、3…）。</summary>
        private string UniqueName(string baseName)
        {
            string n = baseName;
            int i = 2;
            while (_layers.Any(l => string.Equals(l.Name, n, StringComparison.OrdinalIgnoreCase)))
                n = $"{baseName}{i++}";
            return n;
        }

        /// <summary>导出当前全部图层预设为 JSON 文件（*.layers.json）。</summary>
        private void ExportLayers()
        {
            try
            {
                var dlg = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "导出图层预设",
                    Filter = "图层预设文件 (*.layers.json)|*.layers.json|所有文件 (*.*)|*.*",
                    FileName = "图层预设.layers.json"
                };
                if (dlg.ShowDialog(this) != true) return;

                var file = new LayerPresetFile { Layers = _layers.Where(l => l != null && !string.IsNullOrWhiteSpace(l.Name)).ToList() };
                if (file.Layers.Count == 0) { MessageBox.Show("没有可导出的图层预设。", "图层管理"); return; }

                using (var ms = new MemoryStream())
                {
                    new DataContractJsonSerializer(typeof(LayerPresetFile)).WriteObject(ms, file);
                    File.WriteAllText(dlg.FileName, Encoding.UTF8.GetString(ms.ToArray()));
                }
                MessageBox.Show($"已导出 {file.Layers.Count} 个图层预设到：\n{dlg.FileName}", "图层管理",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show("导出失败：" + ex.Message, "图层管理", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>从 JSON 文件导入图层预设：是 = 替换全部，否 = 合并追加，取消 = 放弃。</summary>
        private void ImportLayers()
        {
            try
            {
                var dlg = new Microsoft.Win32.OpenFileDialog
                {
                    Title = "导入图层预设",
                    Filter = "图层预设文件 (*.layers.json)|*.layers.json|所有文件 (*.*)|*.*"
                };
                if (dlg.ShowDialog(this) != true) return;

                LayerPresetFile file;
                using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(File.ReadAllText(dlg.FileName))))
                    file = (LayerPresetFile)new DataContractJsonSerializer(typeof(LayerPresetFile)).ReadObject(ms);

                var incoming = (file?.Layers ?? new List<LayerDef>())
                    .Where(l => l != null && !string.IsNullOrWhiteSpace(l.Name)).ToList();
                if (incoming.Count == 0) { MessageBox.Show("文件里没有有效的图层预设。", "图层管理"); return; }

                var r = MessageBox.Show(
                    $"文件包含 {incoming.Count} 个图层预设。\n\n是 = 替换现有全部预设\n否 = 合并追加到现有预设之后\n取消 = 放弃导入",
                    "图层管理", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                if (r == MessageBoxResult.Cancel) return;

                if (r == MessageBoxResult.Yes)
                {
                    _layers.Clear();
                    foreach (var l in incoming) _layers.Add(l);
                }
                else
                {
                    foreach (var l in incoming)
                    {
                        l.Name = UniqueName(l.Name);   // 重名自动改名，避免覆盖
                        _layers.Add(l);
                    }
                }
                _filterBox.Text = "";
                Rebuild();
                MessageBox.Show($"导入完成，当前共 {_layers.Count} 个图层预设。（点「保存」后写入配置）", "图层管理",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show("导入失败：" + ex.Message, "图层管理", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void Save()
        {
            try
            {
                var clean = _layers.Where(l => l != null && !string.IsNullOrWhiteSpace(l.Name)).ToList();
                if (clean.Count == 0) clean = ExtensionSettings.DefaultLayers();
                _layers.Clear();
                _layers.AddRange(clean);

                if (_ext != null)
                {
                    var s = _ext.GetSettings();
                    s.Layers = _layers;
                    s.Save(ExtensionSettings.DefaultPath);
                    _ext.ReloadSettings();
                }
                else
                {
                    var s = ExtensionSettings.Load(ExtensionSettings.DefaultPath);
                    s.Layers = _layers;
                    s.Save(ExtensionSettings.DefaultPath);
                }
                MessageBox.Show($"已保存 {_layers.Count} 个图层预设。", "图层管理",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show("保存失败：" + ex.Message, "图层管理", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // ---------------- 工具 ----------------
        private static List<string> GetLinetypeNames()
        {
            var names = new List<string> { "Continuous", "DASH", "HIDDEN", "CENTER", "PHANTOM", "DOT" };
            try
            {
                foreach (var n in ReadCadLinetypes())
                    if (!names.Contains(n)) names.Add(n);
            }
            catch { }   // 宿主/无文档环境下读不到 CAD 线型表，退回常用线型
            return names;
        }

        /// <summary>读当前图线型表。单独一个方法 + NoInlining：
        /// 程序集缺失时的 JIT 解析异常发生在方法入口，放在 try 里才拦得住。</summary>
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static List<string> ReadCadLinetypes()
        {
            var result = new List<string>();
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return result;
            using (doc.LockDocument())
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                var table = (LinetypeTable)tr.GetObject(doc.Database.LinetypeTableId, OpenMode.ForRead);
                foreach (ObjectId id in table)
                {
                    if (tr.GetObject(id, OpenMode.ForRead) is LinetypeTableRecord ltr
                        && !string.IsNullOrEmpty(ltr.Name))
                        result.Add(ltr.Name);
                }
                tr.Commit();
            }
            return result;
        }

        private static int GroupOrder(string g)
            => LayerManagerWindow.GroupOrder(g);
    }

    // ========================================================================
    //  设置页 —— Duotab 扩展管理里只保留快捷命令设置
    //  图层预设的完整编辑在独立设置窗口（面板「设置」/ LayerSettingsWindow）。
    //  ========================================================================
    public class SettingsView : UserControl
    {
        private readonly LayerManagerClass _ext;
        private TextBox _aliasBox;
        private TextBlock _aliasFeedback = new TextBlock
        {
            Margin = new Thickness(0, 4, 0, 0),
            Text = ""
        };

        public SettingsView(LayerManagerClass ext)
        {
            // 统一主题：自包含主题包（B 打底）+ 宿主字典（A 增强）
            global::DuotabUi.UiKit.MergeTheme(this);
            _ext = ext;
            _settings = ext.GetSettings();
            Content = BuildUi();
        }

        private ExtensionSettings _settings;

        private UIElement BuildUi()
        {
            var root = new StackPanel { Margin = new Thickness(4, 4, 4, 4) };

            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(DuotabUi.MakeLabel("快捷命令："));
            _aliasBox = new TextBox
            {
                Width = 120,
                Height = 28,
                Text = _settings.CommandAlias ?? "GGGG",
                Margin = new Thickness(0, 0, 8, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
                Background = DuotabUi.NormalBackground,
                BorderBrush = DuotabUi.NormalBorder
            };
            row.Children.Add(_aliasBox);
            var apply = DuotabUi.MakeButton("应用", 64,
                "立即生效：规范化并注册该快捷命令（模型/布局空间均可）");
            apply.Click += (s, e) => ApplyAlias();
            row.Children.Add(apply);
            root.Children.Add(row);

            root.Children.Add(_aliasFeedback);
            return root;
        }

        private void ApplyAlias()
        {
            try
            {
                string alias = _ext.ApplyAlias(_aliasBox.Text);
                _aliasBox.Text = alias;
                _aliasFeedback.Foreground = DuotabUi.Blue;
                _aliasFeedback.Text = $"已生效：在 CAD 命令行输入 {alias} 回车即可打开面板。";
            }
            catch (Exception ex)
            {
                _aliasFeedback.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xD1, 0x34, 0x38));   // 基准 Red
                _aliasFeedback.Text = "应用失败：" + ex.Message;
            }
        }
    }

    // ========================================================================
    //  图标：内置矢量（图层叠层 + 闪电），无需图片资源
    // ========================================================================
    internal static class IconFactory
    {
        private static DrawingGroup _group;
        private static ImageSource _image;

        public static DrawingGroup Drawing
        {
            get { Ensure(); return _group; }
        }

        public static ImageSource Create()
        {
            Ensure();
            return _image;
        }

        private static void Ensure()
        {
            if (_group != null) return;

            var g = new DrawingGroup();
            Add(g, "M2,3 L22,3 L18,8 L-2,8 Z", "#7FB3E8");
            Add(g, "M0,9 L20,9 L16,14 L-4,14 Z", "#4A90D9");
            Add(g, "M2,15 L22,15 L18,20 L-2,20 Z", "#2C6CB0");
            Add(g, "M13,5 L8,12 L11,12 L9,19 L15,11 L12,11 Z", "#FFC53D");
            g.Freeze();
            _group = g;

            var img = new DrawingImage(g);
            img.Freeze();
            _image = img;
        }

        private static void Add(DrawingGroup g, string data, string color)
        {
            var geo = Geometry.Parse(data);
            geo.Freeze();
            var brush = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(color));
            brush.Freeze();
            var dg = new GeometryDrawing
            {
                Geometry = geo,
                Brush = brush,
                Pen = new Pen(Brushes.DimGray, 0.8)
            };
            dg.Freeze();
            g.Children.Add(dg);
        }
    }
}
