// ============================================================================
//  LayerStateExt —— AutoCAD Duotab 扩展（v1）
//
//  移植 LSP orancetools2026.lsp 的 Layer#State#Management（图层状态管理）：
//    · 面板分 2 组：保存图层状态 / 恢复图层状态，各 10 个槽位按钮
//      （对应 get-layer-status n / restore-layer-status n）
//    · 快照内容 = 每图层的 开/关、锁定、冻结、颜色(ACI)、线型、线宽 六项
//      （对应 LSP get-layer-status 的 v_list/l_list/f_list/c_list/t_list/w_list）
//    · 槽位状态色条（对应 get-layer-status-color 的 DCL curimage）：
//        红(1) = 快照与当前全部图层状态完全一致（equal）
//        黄(2) = 图层状态与保存时不一致（可点恢复）
//        灰(-1)= 槽位无数据
//    · 状态数据持久化在 DWG 命名字典 ORANCE_LAYER_STATE
//      （对应 LSP vlax-ldata "layer&state&date"/"layer&state&name"，随图保存）
//    · 快捷命令默认 Q2（对应 LSP 菜单里的 Q2），设置页可改
//
//  与原版差异：
//    · 存图层名（不区分大小写匹配）而非 vla 对象，恢复时自动跳过已删除图层
//      （原版存 vla 对象，重开图后全部失效）；新建图层不被恢复操作触碰（同原版）
//    · 恢复时线型缺失/当前层冻结保护：当前层跳过冻结（防错，同原版逻辑）；
//      线型表中找不到的线型跳过（原版会报错）
//
//  硬性约定（duotab-dtx-dev skill）：命令注册 (CommandFlags)0；UI 只收集 →
//  static Pending → CommandClick.SendCommand(EXEC)；回调 try/catch + Trace；
//  多实例防护 _live/_current。
//
//  打包：python pack_dtx.py bin/Release/LayerStateExt.dll LayerState.dtx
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
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Path = System.IO.Path;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Internal;
using Autodesk.AutoCAD.Runtime;
using Class;
using Duotab.Class;
using Duotab.DocumentTab;
using Duotab.FucPackage;
using Duotab.ViewModel;
using Application = Autodesk.AutoCAD.ApplicationServices.Application;
using Exception = System.Exception;

namespace LayerStateExt
{
    // ========================================================================
    //  跟踪日志：%TEMP%\LayerStateExt_trace.log，每步即写即刷
    // ========================================================================
    internal static class Trace
    {
        private static readonly string LogPath =
            Path.Combine(Path.GetTempPath(), "LayerStateExt_trace.log");

        public static void Log(string msg, Exception ex = null)
        {
            try
            {
                File.AppendAllText(LogPath,
                    $"{DateTime.Now:HH:mm:ss.fff}  {msg}" +
                    (ex != null ? $"\n    {ex}" : "") + "\n",
                    Encoding.UTF8);
            }
            catch { /* 日志失败不影响主流程 */ }
        }
    }

    // ========================================================================
    //  设置：仅快捷命令别名（%LocalAppData%\LayerStateExt\settings.json）
    // ========================================================================
    [DataContract]
    public class ExtensionSettings
    {
        [DataMember] public string CommandAlias { get; set; } = "Q2";

        public static string DefaultPath
        {
            get
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "LayerStateExt");
                Directory.CreateDirectory(dir);
                return Path.Combine(dir, "settings.json");
            }
        }

        public static string NormalizeAlias(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "Q2";
            s = s.Trim();
            if (s.StartsWith("C:", StringComparison.OrdinalIgnoreCase)) s = s.Substring(2);
            s = new string(s.Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray());
            return string.IsNullOrEmpty(s) ? "Q2" : s.ToUpperInvariant();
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
            if (string.IsNullOrWhiteSpace(s.CommandAlias)) s.CommandAlias = "Q2";
            return s;
        }
    }

    // ========================================================================
    //  快捷命令（别名注册）
    // ========================================================================
    public static class QuickCommand
    {
        public static string CurrentAlias;
        private static Action _onInvoke;

        public static void Register(string alias, Action onInvoke, bool force = false)
        {
            _onInvoke = onInvoke;
            alias = ExtensionSettings.NormalizeAlias(alias);
            if (!force && alias == CurrentAlias) return;

            if (CurrentAlias != null)
            {
                try { Utils.RemoveCommand("Duotab", CurrentAlias); } catch { }
            }
            try { Utils.RemoveCommand("Duotab", alias); } catch { }
            CurrentAlias = null;

            try
            {
                Utils.AddCommand("Duotab", alias, alias, (CommandFlags)0,
                    new CommandCallback(() => _onInvoke?.Invoke()));
                CurrentAlias = alias;
                try
                {
                    Application.DocumentManager.MdiActiveDocument?.Editor
                        .WriteMessage($"\n图层状态管理：快捷命令 {alias} 已生效。");
                }
                catch { }
            }
            catch (Exception ex)
            {
                try
                {
                    Application.DocumentManager.MdiActiveDocument?.Editor
                        .WriteMessage($"\n图层状态管理：快捷命令 {alias} 注册失败 - {ex.Message}");
                }
                catch { }
            }
        }

        public static void Unregister()
        {
            if (CurrentAlias == null) return;
            try { Utils.RemoveCommand("Duotab", CurrentAlias); } catch { }
            CurrentAlias = null;
        }
    }

    // ========================================================================
    //  图层快照（六项属性，对应 LSP 六个 vla-get 列表）
    // ========================================================================
    public class LayerSnapshot
    {
        public string Name;
        public bool On;         // vla-get-layeron
        public bool Locked;     // vla-get-lock
        public bool Frozen;     // vla-get-freeze
        public short Aci;       // vla-get-color
        public string Linetype; // vla-get-linetype
        public short Lineweight;// vla-get-lineweight（原始 short 往返，含 -3/-2/-1 特殊值）

        public bool SameAs(LayerSnapshot o)
        {
            return o != null
                && string.Equals(Name, o.Name, StringComparison.OrdinalIgnoreCase)
                && On == o.On && Locked == o.Locked && Frozen == o.Frozen
                && Aci == o.Aci
                && string.Equals(Linetype, o.Linetype, StringComparison.OrdinalIgnoreCase)
                && Lineweight == o.Lineweight;
        }
    }

    // ========================================================================
    //  DWG 持久化：命名字典 ORANCE_LAYER_STATE，槽位 XRecord LSLOT1..LSLOT10
    //  记录内容：code 1 = 名称；随后每图层一段：
    //    code 3 = 图层名；code 70 = 标志位(bit0 开 / bit1 锁定 / bit2 冻结)；
    //    code 62 = ACI 颜色；code 6 = 线型名；code 370 = 线宽(short)
    // ========================================================================
    internal static class LayerStateStore
    {
        public const int SlotCount = 10;
        public const string DictName = "ORANCE_LAYER_STATE";

        public class SlotData
        {
            public string Name;
            public List<LayerSnapshot> Layers = new List<LayerSnapshot>();
        }

        public static string SlotKey(int n) => "LSLOT" + n;

        private static DBDictionary GetDict(Transaction tr, Database db, bool create)
        {
            var nod = (DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead);
            if (nod.Contains(DictName))
                return (DBDictionary)tr.GetObject(nod.GetAt(DictName), OpenMode.ForWrite);
            if (!create) return null;
            var dict = new DBDictionary();
            nod.UpgradeOpen();
            nod.SetAt(DictName, dict);
            tr.AddNewlyCreatedDBObject(dict, true);
            return dict;
        }

        /// <summary>读槽位；无记录返回 null。</summary>
        public static SlotData Read(Transaction tr, Database db, int n)
        {
            var dict = GetDict(tr, db, false);
            if (dict == null || !dict.Contains(SlotKey(n))) return null;
            var xr = (Xrecord)tr.GetObject(dict.GetAt(SlotKey(n)), OpenMode.ForRead);
            var data = new SlotData { Name = n.ToString() };
            if (xr.Data == null) return data;

            LayerSnapshot cur = null;
            foreach (TypedValue tv in xr.Data.AsArray())
            {
                switch (tv.TypeCode)
                {
                    case 1:
                        data.Name = tv.Value as string ?? data.Name;
                        break;
                    case 3:
                        cur = new LayerSnapshot { Name = tv.Value as string ?? "" };
                        data.Layers.Add(cur);
                        break;
                    case 70:
                        if (cur != null)
                        {
                            int f = Convert.ToInt32(tv.Value);
                            cur.On = (f & 1) != 0;
                            cur.Locked = (f & 2) != 0;
                            cur.Frozen = (f & 4) != 0;
                        }
                        break;
                    case 62:
                        if (cur != null) cur.Aci = Convert.ToInt16(tv.Value);
                        break;
                    case 6:
                        if (cur != null) cur.Linetype = tv.Value as string ?? "Continuous";
                        break;
                    case 370:
                        if (cur != null) cur.Lineweight = Convert.ToInt16(tv.Value);
                        break;
                }
            }
            return data;
        }

        /// <summary>写槽位（整体覆盖）。</summary>
        public static void Write(Transaction tr, Database db, int n, string name, List<LayerSnapshot> layers)
        {
            var dict = GetDict(tr, db, true);
            var values = new List<TypedValue>
            {
                new TypedValue(1, string.IsNullOrEmpty(name) ? n.ToString() : name)
            };
            if (layers != null)
            {
                foreach (var s in layers)
                {
                    int flags = (s.On ? 1 : 0) | (s.Locked ? 2 : 0) | (s.Frozen ? 4 : 0);
                    values.Add(new TypedValue(3, s.Name ?? ""));
                    values.Add(new TypedValue(70, (short)flags));
                    values.Add(new TypedValue(62, s.Aci));
                    values.Add(new TypedValue(6, s.Linetype ?? "Continuous"));
                    values.Add(new TypedValue(370, s.Lineweight));
                }
            }
            var data = new ResultBuffer(values.ToArray());
            if (dict.Contains(SlotKey(n)))
            {
                var old = (Xrecord)tr.GetObject(dict.GetAt(SlotKey(n)), OpenMode.ForWrite);
                old.Data = data;
            }
            else
            {
                var xr = new Xrecord { Data = data };
                dict.SetAt(SlotKey(n), xr);
                tr.AddNewlyCreatedDBObject(xr, true);
            }
        }

        /// <summary>当前全部图层快照（名 → 快照），对应 get-layer-status-g。</summary>
        public static Dictionary<string, LayerSnapshot> CaptureCurrent(Transaction tr, Database db)
        {
            var map = new Dictionary<string, LayerSnapshot>(StringComparer.OrdinalIgnoreCase);
            var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            foreach (ObjectId id in lt)
            {
                if (!(tr.GetObject(id, OpenMode.ForRead) is LayerTableRecord ltr)) continue;
                string ltName = "Continuous";
                try
                {
                    if (tr.GetObject(ltr.LinetypeObjectId, OpenMode.ForRead) is LinetypeTableRecord ltr2)
                        ltName = ltr2.Name;
                }
                catch { }
                map[ltr.Name] = new LayerSnapshot
                {
                    Name = ltr.Name,
                    On = !ltr.IsOff,
                    Locked = ltr.IsLocked,
                    Frozen = ltr.IsFrozen,
                    Aci = (short)ltr.Color.ColorIndex,
                    Linetype = ltName,
                    Lineweight = (short)ltr.LineWeight
                };
            }
            return map;
        }

        /// <summary>
        /// 槽位状态色（对应 get-layer-status-color 细化）：
        /// 1=红(与当前完全一致) 2=黄(部分相同) 3=绿(完全不同) -1=无数据。
        /// 完全一致 = 快照∪当前 中每个图层六项属性均一致；完全不同 = 没有任何图层一致。
        /// </summary>
        public static int StatusColor(Transaction tr, Database db, int n)
        {
            var data = Read(tr, db, n);
            if (data == null) return -1;
            var cur = CaptureCurrent(tr, db);

            // 对比范围 = 快照图层 ∪ 当前图层（新增/删除的图层永远算"不同"）
            var union = new HashSet<string>(cur.Keys, StringComparer.OrdinalIgnoreCase);
            foreach (var s in data.Layers)
                union.Add(s.Name);

            int matches = 0;
            foreach (var s in data.Layers)
                if (cur.TryGetValue(s.Name, out var c) && s.SameAs(c)) matches++;

            if (matches == union.Count) return 1;   // 完全一致（含图层数量一致）
            if (matches == 0) return 3;             // 完全不同（新增）
            return 2;                               // 部分相同、部分已改变
        }
    }

    // ========================================================================
    //  命令上下文操作（只在 CommandCallback 内执行）
    // ========================================================================
    internal static class LayerOps
    {
        // ---- 保存槽位（对应 get-layer-status n：快照 → 存词典 → 命名）----
        public static string Save(Document doc, Transaction tr, int n)
        {
            var db = doc.Database;
            var ed = doc.Editor;
            var snap = LayerStateStore.CaptureCurrent(tr, db);
            var old = LayerStateStore.Read(tr, db, n);
            LayerStateStore.Write(tr, db, n, old?.Name, snap.Values.ToList());

            var cur = old?.Name ?? n.ToString();
            var pr = ed.GetString($"\n输入图层状态名称 <{cur}>: ");
            if (pr.Status == PromptStatus.OK && !string.IsNullOrWhiteSpace(pr.StringResult))
                LayerStateStore.Write(tr, db, n, pr.StringResult.Trim(), snap.Values.ToList());

            var name = LayerStateStore.Read(tr, db, n)?.Name ?? cur;
            return $"已保存图层状态:{name}（{snap.Count} 个图层）";
        }

        // ---- 恢复槽位（对应 restore-layer-status n）----
        public static string Restore(Document doc, Transaction tr, int n)
        {
            var db = doc.Database;
            var data = LayerStateStore.Read(tr, db, n);
            string name = data?.Name ?? n.ToString();
            if (data == null || data.Layers.Count == 0) return $"未保存图层状态:{name}";

            // 当前层名（冻结当前层会出错，同原版跳过）
            string currentLayer = "";
            try
            {
                if (tr.GetObject(db.Clayer, OpenMode.ForRead) is LayerTableRecord cl)
                    currentLayer = cl.Name;
            }
            catch { }

            var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            var ltt = (LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForRead);
            int count = 0, skippedLtype = 0, skippedMissing = 0;

            foreach (var s in data.Layers)
            {
                ObjectId id;
                try { id = lt[s.Name]; }
                catch { skippedMissing++; continue; }   // 图层已删除：跳过
                if (!(tr.GetObject(id, OpenMode.ForWrite) is LayerTableRecord ltr)) { skippedMissing++; continue; }

                bool isCurrent = string.Equals(ltr.Name, currentLayer, StringComparison.OrdinalIgnoreCase);
                try
                {
                    ltr.IsOff = !s.On;
                    ltr.IsLocked = s.Locked;
                    ltr.Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(ColorMethod.ByAci, s.Aci);
                    if (ltt.Has(s.Linetype))
                        ltr.LinetypeObjectId = ltt[s.Linetype];
                    else
                        skippedLtype++;
                    ltr.LineWeight = (LineWeight)s.Lineweight;
                    if (!isCurrent)
                        ltr.IsFrozen = s.Frozen;    // 当前层不冻结（防错，同原版）
                    count++;
                }
                catch { skippedMissing++; }
            }

            var extra = skippedLtype > 0 ? $"，{skippedLtype} 个图层线型缺失已跳过" : "";
            if (skippedMissing > 0) extra += $"，{skippedMissing} 个已删除图层已跳过";
            return $"已恢复图层状态:{name}（{count} 个图层{extra}）";
        }
    }

    // ========================================================================
    //  UI → 命令上下文的待执行请求
    // ========================================================================
    public class PendingRequest
    {
        public string Op;   // save / restore
        public int Slot;
    }

    // ========================================================================
    //  扩展入口
    // ========================================================================
    public class LayerStateClass : IDTExtension, INotifyPropertyChanged
    {
        private static LayerStateWindow _panelWindow;
        private ExtensionSettings _settings;
        private readonly string _settingsPath = ExtensionSettings.DefaultPath;

        // ---------------- IDTExtension 元数据 ----------------
        public string Guid => "B7E2A4D9-63C1-4F5B-8E27-9A3D1C40F8E6";
        public Version LimitedVersion => new Version("4.0.0.0");
        public Version Version => new Version("1.1.0.0");
        public string Name => "图层状态管理";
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
            CommandClick.SendCommand(InternalCommand, true);
        });

        public ImageSource Icon => IconFactory.Create();
        public DrawingGroup IconDrawing => IconFactory.Drawing;

        private bool _isEnabled = true;
        public bool IsEnabled { get => _isEnabled; set { _isEnabled = value; RaisePropertyChanged(nameof(IsEnabled)); } }
        public string IconText { get; set; } = "";
        public string DxtFilePath { get; set; }
        public string Date { get; set; } = "2026/11/23";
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
        public LayerStateClass()
        {
            _live++;
            _current = this;
            _settings = ExtensionSettings.Load(_settingsPath);
            Trace.Log($"================ 新实例 ctor (_live={_live}) ================");
            try
            {
                if (DocumentTab.DocWindow != null)
                    DocumentTab.DocWindow.Dispatcher.Invoke(Initial);
                else
                    Initial();
            }
            catch (Exception ex) { Trace.Log("ctor 异常", ex); }
        }

        // 多实例防护：Dispose 只在最后一个实例时注销命令
        private static int _live;
        private static LayerStateClass _current;
        private static void ShowPanelCmd() => _current?.ShowPanel();
        private static void ExecCmd() => _current?.RunPending();

        private const string InternalCommand = "Duotab_LayerState";      // 打开面板
        private const string ExecCommand = "Duotab_LayerStateExec";      // 命令上下文执行

        private void Initial()
        {
            try
            {
                // (CommandFlags)0 = Modal；绝不用 64（NoPaperSpace，布局空间"未知命令"）
                Utils.AddCommand("Duotab", InternalCommand, InternalCommand, (CommandFlags)0,
                    new CommandCallback(ShowPanelCmd));
                Utils.AddCommand("Duotab", ExecCommand, ExecCommand, (CommandFlags)0,
                    new CommandCallback(ExecCmd));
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
                try { Utils.RemoveCommand("Duotab", InternalCommand); } catch { }
                try { Utils.RemoveCommand("Duotab", ExecCommand); } catch { }
                _current = null;
            }
            if (_live <= 0) ClosePanel();
        }

        // ---------------- 面板 ----------------
        private void ShowPanel()
        {
            void Show()
            {
                if (_panelWindow == null)
                {
                    _panelWindow = new LayerStateWindow
                    {
                        Title = "图层状态管理",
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

        /// <summary>命令上下文执行完回写面板状态（窗口开着时刷新色条）。</summary>
        internal static void RefreshPanel()
        {
            var w = _panelWindow;
            if (w == null) return;
            try { w.Dispatcher.Invoke(() => w.Refresh()); }
            catch { /* 窗口恰好关闭 */ }
        }

        // ---------------- UI 只收集，命令上下文才执行 ----------------
        internal static void RequestOp(string op, int slot)
        {
            Pending = new PendingRequest { Op = op, Slot = slot };
            Trace.Log($"RequestOp {op} slot={slot}");
            CommandClick.SendCommand(ExecCommand, true);
        }

        public static PendingRequest Pending;

        private void RunPending()
        {
            var req = Pending; Pending = null;
            if (req == null) return;
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            try
            {
                using (doc.LockDocument())
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    string msg;
                    if (req.Op == "save") msg = LayerOps.Save(doc, tr, req.Slot);
                    else if (req.Op == "restore") msg = LayerOps.Restore(doc, tr, req.Slot);
                    else msg = null;
                    tr.Commit();
                    if (msg != null) doc.Editor.WriteMessage("\n" + msg);
                }
            }
            catch (Exception ex)
            {
                Trace.Log("RunPending 异常", ex);
                try { doc.Editor.WriteMessage("\n执行失败：" + ex.Message); } catch { }
            }
            RefreshPanel();
        }

        // ---------------- 设置 ----------------
        internal ExtensionSettings GetSettings()
        {
            _settings = ExtensionSettings.Load(_settingsPath);
            return _settings;
        }

        internal string ApplyAlias(string rawAlias)
        {
            _settings.CommandAlias = ExtensionSettings.NormalizeAlias(rawAlias);
            _settings.Save(_settingsPath);
            QuickCommand.Register(_settings.CommandAlias, ShowPanelCmd, force: true);
            return _settings.CommandAlias;
        }
    }

    // ========================================================================
    //  面板：2 列分组（保存图层状态 / 恢复图层状态）
    //  每列 = 标题条 + 10 个槽位按钮（底部状态色条）
    //  ========================================================================
    public class LayerStateWindow : Window
    {
        private static readonly int[] Slots = Enumerable.Range(1, LayerStateStore.SlotCount).ToArray();

        private static readonly (string Title, string Op)[] Columns =
        {
            ("保存图层状态", "save"),
            ("恢复图层状态", "restore"),
        };

        private StackPanel _columnsPanel;

        public LayerStateWindow()
        {
            // 统一主题：自包含主题包（B 打底）+ 宿主字典（A 增强）
            global::DuotabUi.UiKit.MergeTheme(this);
            Background = DuotabUi.AppBackground;
            Content = BuildUi();
            Refresh();
        }

        private UIElement BuildUi()
        {
            var root = new StackPanel { Margin = new Thickness(8) };

            var scroll = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                MaxHeight = 560
            };
            _columnsPanel = new StackPanel { Orientation = Orientation.Horizontal };
            scroll.Content = _columnsPanel;
            root.Children.Add(scroll);

            // 图例
            var legend = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
            void Lg(string color, string text)
            {
                legend.Children.Add(new Rectangle { Width = 18, Height = 4, RadiusX = 2, RadiusY = 2, Fill = StatusBrush(color), Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center });
                legend.Children.Add(new TextBlock { Text = text, FontSize = 11, Foreground = DuotabUi.SubForeground, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center });
            }
            Lg("1", "完全一致"); Lg("3", "完全不同"); Lg("2", "部分相同"); Lg("-1", "无数据");
            root.Children.Add(legend);

            // 底部按钮
            var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
            var close = DuotabUi.MakeButton("关闭", 80);
            close.Click += (s, e) => Close();
            bar.Children.Add(close);
            root.Children.Add(bar);
            return root;
        }

        private static SolidColorBrush StatusBrush(string code)
        {
            switch (code)
            {
                case "1": return DuotabUi.StatusRed;
                case "2": return DuotabUi.StatusYellow;
                case "3": return DuotabUi.StatusGreen;
                default: return DuotabUi.WeakForeground;
            }
        }

        /// <summary>读取当前图状态并重建列（EXEC 执行完回调）。</summary>
        public void Refresh()
        {
            if (_columnsPanel == null) return;
            _columnsPanel.Children.Clear();

            var statuses = new int[LayerStateStore.SlotCount + 1];
            var doc = SafeDoc();
            if (doc != null)
            {
                try
                {
                    using (doc.LockDocument())
                    using (var tr = doc.Database.TransactionManager.StartTransaction())
                    {
                        for (int n = 1; n <= LayerStateStore.SlotCount; n++)
                            statuses[n] = LayerStateStore.StatusColor(tr, doc.Database, n);
                        tr.Commit();
                    }
                }
                catch (Exception ex) { Trace.Log("Refresh 读状态异常", ex); }
            }

            foreach (var (title, op) in Columns)
                _columnsPanel.Children.Add(BuildColumn(title, op, statuses));
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static Document SafeDoc()
        {
            try { return Application.DocumentManager.MdiActiveDocument; }
            catch { return null; }
        }

        private UIElement BuildColumn(string title, string op, int[] statuses)
        {
            var panel = new StackPanel { Margin = new Thickness(4, 0, 4, 0), Width = 158 };

            var titleBorder = new Border
            {
                Background = DuotabUi.NormalBorder,
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(4, 3, 4, 3),
                Margin = new Thickness(0, 0, 0, 4)
            };
            titleBorder.Child = new TextBlock
            {
                Text = title,
                FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center,
                Foreground = DuotabUi.ForegroundBrush
            };
            panel.Children.Add(titleBorder);

            foreach (var n in Slots)
                panel.Children.Add(MakeSlotButton(n, op, statuses[n]));
            return panel;
        }

        private Button MakeSlotButton(int n, string op, int status)
        {
            var dataName = TrySlotName(n) ?? n.ToString();
            string tip;
            switch (status)
            {
                case 1: tip = $"状态「{dataName}」与当前全部图层状态完全一致"; break;
                case 3: tip = $"状态「{dataName}」与当前图层状态完全不同（无任何图层一致）"; break;
                case 2: tip = $"状态「{dataName}」与当前图层状态部分相同（可恢复）"; break;
                default: tip = $"槽位 {n} 无数据"; break;
            }
            tip += op == "save"
                ? $"\n点击：把当前全部图层设置保存为槽位 {n}"
                : $"\n点击：恢复图层状态「{dataName}」";

            var btn = new Button
            {
                Template = DuotabUi.ButtonTemplate(),
                Background = DuotabUi.NormalBackground,
                BorderBrush = DuotabUi.NormalBorder,
                BorderThickness = new Thickness(1),
                FocusVisualStyle = null,
                Foreground = DuotabUi.ForegroundBrush,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch,
                Margin = new Thickness(0, 0, 0, 3),
                Cursor = Cursors.Hand,
                ToolTip = tip,
                Height = 28
            };

            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3) });
            var text = new TextBlock
            {
                Text = dataName,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextAlignment = System.Windows.TextAlignment.Center,
                Foreground = DuotabUi.ForegroundBrush,
                Margin = new Thickness(6, 2, 6, 2),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetRow(text, 0);
            var line = new Rectangle { Fill = StatusBrush(status.ToString()), Height = 3, VerticalAlignment = VerticalAlignment.Bottom };
            Grid.SetRow(line, 1);
            grid.Children.Add(text);
            grid.Children.Add(line);
            btn.Content = grid;

            btn.Click += (s, e) => LayerStateClass.RequestOp(op, n);
            return btn;
        }

        /// <summary>读槽位名（读不到/无文档时返回 null，按钮显示槽位号）。</summary>
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static string TrySlotName(int n)
        {
            try
            {
                var doc = Application.DocumentManager.MdiActiveDocument;
                if (doc == null) return null;
                using (doc.LockDocument())
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    var data = LayerStateStore.Read(tr, doc.Database, n);
                    tr.Commit();
                    return data?.Name;
                }
            }
            catch { return null; }
        }
    }

    // ========================================================================
    //  Duotab UI 样式基准（duotab-dtx-dev skill / ui-style-baseline.md）
    //  ========================================================================
    internal static class DuotabUi
    {
        public static readonly SolidColorBrush AppBackground = Freeze(0xF0, 0xF0, 0xF0);
        public static readonly SolidColorBrush NormalBackground = Freeze(0xFB, 0xFB, 0xFB);
        public static readonly SolidColorBrush NormalBorder = Freeze(0xE5, 0xE5, 0xE5);
        public static readonly SolidColorBrush HoverBackground = Freeze(0xF6, 0xF6, 0xF6);
        public static readonly SolidColorBrush PressedBackground = Freeze(0xF0, 0xF0, 0xF0);
        public static readonly SolidColorBrush SubForeground = Freeze(0x80, 0x80, 0x80);
        public static readonly SolidColorBrush WeakForeground = Freeze(0xC1, 0xC1, 0xC1);
        public static readonly SolidColorBrush ForegroundBrush = Freeze(0x00, 0x00, 0x00);
        // 槽位状态色（ACI 1/2/3）
        public static readonly SolidColorBrush StatusRed = Freeze(0xD1, 0x34, 0x38);
        public static readonly SolidColorBrush StatusYellow = Freeze(0xE0, 0xB0, 0x10);
        public static readonly SolidColorBrush StatusGreen = Freeze(0x16, 0x5A, 0x35);

        private static SolidColorBrush Freeze(byte r, byte g, byte b)
        {
            var b2 = new SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
            b2.Freeze();
            return b2;
        }

        private static ControlTemplate _buttonTemplate;

        /// <summary>基准按钮模板（圆角 5，悬停/按压/禁用三态，FocusVisualStyle=null）。</summary>
        public static ControlTemplate ButtonTemplate()
        {
            if (_buttonTemplate != null) return _buttonTemplate;

            var fBorder = new FrameworkElementFactory(typeof(Border), "Bd");
            fBorder.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            fBorder.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
            fBorder.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            fBorder.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
            fBorder.SetValue(Border.SnapsToDevicePixelsProperty, true);

            var fPresenter = new FrameworkElementFactory(typeof(ContentPresenter));
            fPresenter.SetValue(FrameworkElement.HorizontalAlignmentProperty,
                new TemplateBindingExtension(Control.HorizontalContentAlignmentProperty));
            fPresenter.SetValue(FrameworkElement.VerticalAlignmentProperty,
                new TemplateBindingExtension(Control.VerticalContentAlignmentProperty));
            fPresenter.SetValue(ContentPresenter.RecognizesAccessKeyProperty, true);
            fBorder.AppendChild(fPresenter);

            var t = new ControlTemplate(typeof(Button)) { VisualTree = fBorder };

            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BackgroundProperty, HoverBackground, "Bd"));
            t.Triggers.Add(hover);

            var pressed = new Trigger { Property = Button.IsPressedProperty, Value = true };
            pressed.Setters.Add(new Setter(Border.BackgroundProperty, PressedBackground, "Bd"));
            t.Triggers.Add(pressed);

            var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            disabled.Setters.Add(new Setter(Control.ForegroundProperty, global::DuotabUi.UiKit.WeakForeground));
            t.Triggers.Add(disabled);

            t.Seal();
            _buttonTemplate = t;
            return t;
        }

        public static Button MakeButton(string content, double width = double.NaN,
            string toolTip = null, Thickness? margin = null)
        {
            var b = new Button
            {
                Content = content,
                Height = 28,
                FocusVisualStyle = null,
                Template = ButtonTemplate(),
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Foreground = ForegroundBrush,
                Background = NormalBackground,
                BorderBrush = NormalBorder,
                ToolTip = toolTip
            };
            if (!double.IsNaN(width)) b.Width = width;
            if (margin.HasValue) b.Margin = margin.Value;
            return b;
        }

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
    //  设置页：快捷命令别名 + 「应用」
    //  ========================================================================
    public class SettingsView : UserControl
    {
        private readonly LayerStateClass _ext;
        private TextBox _aliasBox;
        private readonly TextBlock _aliasFeedback = new TextBlock { Margin = new Thickness(0, 4, 0, 0), Text = "" };

        public SettingsView(LayerStateClass ext)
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
            var root = new StackPanel { Margin = new Thickness(4) };

            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(DuotabUi.MakeLabel("快捷命令："));
            _aliasBox = new TextBox
            {
                Width = 120,
                Height = 28,
                Text = _settings.CommandAlias ?? "Q2",
                Margin = new Thickness(0, 0, 8, 0),
                VerticalContentAlignment = VerticalAlignment.Center
            };
            row.Children.Add(_aliasBox);
            var apply = DuotabUi.MakeButton("应用", 64, "立即生效：规范化并注册该快捷命令（模型/布局空间均可）");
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
                _aliasFeedback.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x16, 0x5A, 0x35));
                _aliasFeedback.Text = $"已生效：在 CAD 命令行输入 {alias} 回车即可打开面板。";
            }
            catch (Exception ex)
            {
                _aliasFeedback.Foreground = DuotabUi.StatusRed;
                _aliasFeedback.Text = "应用失败：" + ex.Message;
            }
        }
    }

    // ========================================================================
    //  图标：内置矢量（图层堆叠），无需图片资源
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
            void Layer(string hex, double dy)
            {
                var geo = Geometry.Parse($"M4,{13 + dy} L12,{9 + dy} L20,{13 + dy} L12,{17 + dy} Z");
                geo.Freeze();
                g.Children.Add(new GeometryDrawing
                {
                    Geometry = geo,
                    Brush = BrushOf(hex),
                    Pen = new Pen(BrushOf("#2C6CB0"), 1.2)
                });
            }
            Layer("#FFE5F3FF", 0);   // 底层
            Layer("#FFBDDCFF", -3);  // 中层
            Layer("#FF6FB4F5", -6);  // 顶层
            g.Freeze();
            _group = g;

            var img = new DrawingImage(g);
            img.Freeze();
            _image = img;
        }

        private static SolidColorBrush BrushOf(string hex)
        {
            var b = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }
    }
}
