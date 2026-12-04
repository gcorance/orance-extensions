// ============================================================================
//  HideStateExt —— AutoCAD Duotab 扩展（v1）
//
//  移植 LSP orancetools2026.lsp 的 Hide#State#Management（隐藏对象管理）：
//    · 面板分 3 组：隐藏对象 / 显示对象 / 显示对象并选中
//    · 每组 10 个槽位按钮 + 1 个「全部」按钮（对应 LSP 的 get-hide-status /
//      restore-hide-status / restore-hide-status-2 / get-hide-status-all /
//      Show-all-objects / restore-hide-status-all）
//    · 槽位下方状态色条（对应 LSP get-hide-status-color 的 DCL curimage）：
//        红(ACI1) = 状态对象与当前全部隐藏对象完全一致
//        绿(ACI3) = 状态对象仍在隐藏中（是当前隐藏集的子集）
//        黄(ACI2) = 状态对象部分已恢复显示
//        灰       = 槽位无数据（LSP 用 -1，画不出线）
//    · 状态数据（对象句柄 + 名称）持久化在 DWG 命名字典 ORANCE_HIDE_STATE
//      （对应 LSP vlax-ldata "hide&state&date"/"hide&state&name"，随图保存）
//    · 快捷命令默认 Q3（对应 LSP 菜单里的 Q3），可在 Duotab 设置页修改
//
//  硬性约定（duotab-dtx-dev skill）：
//    · 命令注册一律 Utils.AddCommand("Duotab", name, name, (CommandFlags)0, cb)
//    · WPF 回调只收集 → static Pending → CommandClick.SendCommand(EXEC) →
//      命令回调里才允许 GetSelection / SetImpliedSelection 等 Editor 操作
//    · CommandCallback 整体 try/catch + Trace（%TEMP%\HideStateExt_trace.log）
//    · 多实例防护：static _live + _current + 静态回调转发
//
//  打包：python pack_dtx.py bin/Release/HideStateExt.dll HideState.dtx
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

namespace HideStateExt
{
    // ========================================================================
    //  跟踪日志：%TEMP%\HideStateExt_trace.log，每步即写即刷
    // ========================================================================
    internal static class Trace
    {
        private static readonly string LogPath =
            Path.Combine(Path.GetTempPath(), "HideStateExt_trace.log");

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
    //  设置：仅快捷命令别名（%LocalAppData%\HideStateExt\settings.json）
    // ========================================================================
    [DataContract]
    public class ExtensionSettings
    {
        [DataMember] public string CommandAlias { get; set; } = "Q3";

        public static string DefaultPath
        {
            get
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "HideStateExt");
                Directory.CreateDirectory(dir);
                return Path.Combine(dir, "settings.json");
            }
        }

        public static string NormalizeAlias(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "Q3";
            s = s.Trim();
            if (s.StartsWith("C:", StringComparison.OrdinalIgnoreCase)) s = s.Substring(2);
            s = new string(s.Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray());
            return string.IsNullOrEmpty(s) ? "Q3" : s.ToUpperInvariant();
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
            if (string.IsNullOrWhiteSpace(s.CommandAlias)) s.CommandAlias = "Q3";
            return s;
        }
    }

    // ========================================================================
    //  快捷命令（别名注册，仿 LayerManagerExt.QuickCommand）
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
                        .WriteMessage($"\n隐藏对象管理：快捷命令 {alias} 已生效。");
                }
                catch { }
            }
            catch (Exception ex)
            {
                try
                {
                    Application.DocumentManager.MdiActiveDocument?.Editor
                        .WriteMessage($"\n隐藏对象管理：快捷命令 {alias} 注册失败 - {ex.Message}");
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
    //  DWG 持久化：命名字典 ORANCE_HIDE_STATE，槽位 XRecord SLOT1..SLOT10
    //  记录内容：code 1 = 名称；code 3 × N = 对象句柄（十六进制字符串）
    //  句柄跨存盘稳定（ename 不稳定，这正是 LSP vlax-ldata 存 ename 的隐患，
    //  本实现存句柄并在恢复时过滤已删除/无效对象）。
    // ========================================================================
    internal static class HideStore
    {
        public const int SlotCount = 10;
        public const string DictName = "ORANCE_HIDE_STATE";

        public class SlotData
        {
            public string Name;
            public List<string> Handles = new List<string>();
        }

        public static string SlotKey(int n) => "SLOT" + n;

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
            if (xr.Data != null)
            {
                foreach (TypedValue tv in xr.Data.AsArray())
                {
                    if (tv.TypeCode == 1 && data.Name == n.ToString())
                        data.Name = tv.Value as string ?? data.Name;
                    else if (tv.TypeCode == 3 && tv.Value is string h)
                        data.Handles.Add(h);
                }
            }
            return data;
        }

        /// <summary>写槽位（整体覆盖）。</summary>
        public static void Write(Transaction tr, Database db, int n, string name, List<string> handles)
        {
            var dict = GetDict(tr, db, true);
            var values = new List<TypedValue>
            {
                new TypedValue(1, string.IsNullOrEmpty(name) ? n.ToString() : name)
            };
            if (handles != null)
                foreach (var h in handles) values.Add(new TypedValue(3, h));
            var data = new ResultBuffer(values.ToArray());
            var xr = new Xrecord { Data = data };
            if (dict.Contains(SlotKey(n)))
            {
                var old = (Xrecord)tr.GetObject(dict.GetAt(SlotKey(n)), OpenMode.ForWrite);
                old.Data = xr.Data;
            }
            else
            {
                dict.SetAt(SlotKey(n), xr);
                tr.AddNewlyCreatedDBObject(xr, true);
            }
        }

        /// <summary>当前全部隐藏对象（模型 + 各布局空间，Visible==false）的句柄集。</summary>
        public static HashSet<string> CurrentHidden(Transaction tr, Database db)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            foreach (ObjectId bid in bt)
            {
                var btr = (BlockTableRecord)tr.GetObject(bid, OpenMode.ForRead);
                if (!btr.IsLayout) continue;
                foreach (ObjectId id in btr)
                {
                    if (!(tr.GetObject(id, OpenMode.ForRead) is Entity ent) || ent.Visible) continue;
                    set.Add(ent.Handle.ToString());
                }
            }
            return set;
        }

        /// <summary>
        /// 槽位状态色（对应 LSP get-hide-status-color，ACI 色）：
        /// 1=红(完全一致) 2=黄(部分恢复) 3=绿(仍隐藏) 4=蓝(完全已恢复) -1=无数据。
        /// </summary>
        public static int StatusColor(Transaction tr, Database db, int n, HashSet<string> hidden = null)
        {
            var data = Read(tr, db, n);
            if (data == null) return -1;
            if (hidden == null) hidden = CurrentHidden(tr, db);
            var saved = ResolveHandles(tr, db, data.Handles)
                .Select(id => ObjectIdHandle(tr, id))
                .Where(h => h != null)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            bool savedSubHidden = saved.IsSubsetOf(hidden);
            bool hiddenSubSaved = hidden.IsSubsetOf(saved);
            if (savedSubHidden && hiddenSubSaved) return 1;
            if (savedSubHidden) return 3;
            // 状态对象一个都不在当前隐藏集里 = 完全已恢复（新增，LSP 原版归入黄色）
            if (!saved.Overlaps(hidden)) return 4;
            return 2;
        }

        private static string ObjectIdHandle(Transaction tr, ObjectId id)
        {
            try { return id.Handle.ToString(); }
            catch { return null; }
        }

        /// <summary>句柄串 → 有效 ObjectId 列表（过滤已删除/无效）。</summary>
        public static List<ObjectId> ResolveHandles(Transaction tr, Database db, IEnumerable<string> handles)
        {
            var ids = new List<ObjectId>();
            foreach (var s in handles ?? Enumerable.Empty<string>())
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(s)) continue;
                    var handle = new Handle(long.Parse(s, NumberStyles.HexNumber));
                    if (!db.TryGetObjectId(handle, out ObjectId id) || !id.IsValid || id.IsErased) continue;
                    // 再确认未被erase（IsErased 对残留句柄可能不抛错但取不到实体）
                    if (tr.GetObject(id, OpenMode.ForRead) is Entity)
                        ids.Add(id);
                }
                catch { /* 句柄失效：跳过 */ }
            }
            return ids;
        }
    }

    // ========================================================================
    //  命令上下文操作（只在 CommandCallback 内执行；UI 一律不得直接调用）
    // ========================================================================
    internal static class HideOps
    {
        /// <summary>把实体设为可见/隐藏；锁定层等写失败的对象跳过。返回成功数。</summary>
        private static int SetVisible(Transaction tr, IEnumerable<ObjectId> ids, bool visible)
        {
            int count = 0;
            foreach (var id in ids)
            {
                try
                {
                    if (!(tr.GetObject(id, OpenMode.ForWrite) is Entity ent)) continue;
                    ent.Visible = visible;
                    count++;
                }
                catch { /* 锁定层等：跳过该对象 */ }
            }
            return count;
        }

        private static void SelectIds(Document doc, Transaction tr, List<ObjectId> ids)
        {
            if (ids == null || ids.Count == 0) return;
            try
            {
                if ((short)Application.GetSystemVariable("PICKFIRST") == 0)
                    Application.SetSystemVariable("PICKFIRST", (short)1);
            }
            catch { }
            doc.Editor.SetImpliedSelection(ids.ToArray());
            doc.Editor.UpdateScreen();
        }

        /// <summary>分发执行 Pending 请求。返回给命令行的提示文案（null = 无）。</summary>
        public static string Execute(Document doc, Transaction tr, PendingRequest req)
        {
            var db = doc.Database;
            var ed = doc.Editor;
            switch (req.Op)
            {
                case "save": return Save(doc, tr, req.Slot);
                case "restore": return Restore(doc, tr, req.Slot, false);
                case "restoresel": return Restore(doc, tr, req.Slot, true);
                case "hideall": return HideAll(tr, db, ed);
                case "showall": return ShowAll(doc, tr);
                case "restoreselall": return RestoreSelectAll(doc, tr);
            }
            return null;
        }

        // ---- 保存槽位（对应 get-hide-status n：选择 → 隐藏 → 存句柄 → 命名）----
        private static string Save(Document doc, Transaction tr, int n)
        {
            var ed = doc.Editor;
            var psr = ed.GetSelection();
            if (psr.Status != PromptStatus.OK || psr.Value == null || psr.Value.Count == 0)
                return "已取消。";

            var handles = new List<string>();
            int hidden = 0;
            foreach (ObjectId id in psr.Value.GetObjectIds())
            {
                try
                {
                    if (!(tr.GetObject(id, OpenMode.ForWrite) is Entity ent)) continue;
                    ent.Visible = false;
                    handles.Add(ent.Handle.ToString());
                    hidden++;
                }
                catch { /* 锁定层等：跳过 */ }
            }

            if (hidden == 0) return "没有可隐藏的对象（对象可能在锁定图层上）。";

            var old = HideStore.Read(tr, doc.Database, n);
            HideStore.Write(tr, doc.Database, n, old?.Name, handles);

            // 命名（回车保持原名；默认名 = 槽位号，对应 LSP getstring）
            var cur = old?.Name ?? n.ToString();
            var pr = ed.GetString($"\n输入隐藏对象名称 <{cur}>: ");
            if (pr.Status == PromptStatus.OK && !string.IsNullOrWhiteSpace(pr.StringResult))
                HideStore.Write(tr, doc.Database, n, pr.StringResult.Trim(), handles);

            var name = HideStore.Read(tr, doc.Database, n)?.Name ?? cur;
            ed.WriteMessage($"\n已保存隐藏对象:{name}（{hidden} 个）");
            return null;
        }

        // ---- 恢复槽位（对应 restore-hide-status / restore-hide-status-2）----
        private static string Restore(Document doc, Transaction tr, int n, bool alsoSelect)
        {
            var db = doc.Database;
            var ed = doc.Editor;
            var data = HideStore.Read(tr, db, n);
            string name = data?.Name ?? n.ToString();
            if (data == null) return $" 未找到隐藏对象:{name}";

            var ids = HideStore.ResolveHandles(tr, db, data.Handles);
            if (ids.Count == 0) return $"隐藏对象:{name} 未保存";

            int shown = SetVisible(tr, ids, true);
            if (alsoSelect) SelectIds(doc, tr, ids);
            return alsoSelect ? $"已恢复并选中隐藏对象:{name}（{shown} 个）"
                              : $"已恢复隐藏对象:{name}（{shown} 个）";
        }

        // ---- 隐藏以上全部（对应 get-hide-status-all：把 10 个槽位全部再隐藏）----
        private static string HideAll(Transaction tr, Database db, Editor ed)
        {
            int total = 0;
            for (int m = 1; m <= HideStore.SlotCount; m++)
            {
                var data = HideStore.Read(tr, db, m);
                if (data == null || data.Handles.Count == 0) continue;
                total += SetVisible(tr, HideStore.ResolveHandles(tr, db, data.Handles), false);
            }
            return $"已隐藏全部状态对象（{total} 个）。";
        }

        // ---- 显示全部（对应 Show-all-objects：ssget "x" 60=1 → 可见）----
        private static string ShowAll(Document doc, Transaction tr)
        {
            int count = 0;
            var hidden = HideStore.CurrentHidden(tr, doc.Database);
            foreach (var h in hidden.ToList())
            {
                try
                {
                    var handle = new Handle(long.Parse(h, NumberStyles.HexNumber));
                    if (!doc.Database.TryGetObjectId(handle, out ObjectId id)) continue;
                    if (tr.GetObject(id, OpenMode.ForWrite) is Entity ent)
                    {
                        ent.Visible = true;
                        count++;
                    }
                }
                catch { }
            }
            return $"已显示全部隐藏对象（{count} 个）。";
        }

        // ---- 显示并选中以上全部（对应 restore-hide-status-all）----
        private static string RestoreSelectAll(Document doc, Transaction tr)
        {
            var db = doc.Database;
            var all = new List<ObjectId>();
            for (int m = 1; m <= HideStore.SlotCount; m++)
            {
                var data = HideStore.Read(tr, db, m);
                if (data == null || data.Handles.Count == 0) continue;
                var ids = HideStore.ResolveHandles(tr, db, data.Handles);
                SetVisible(tr, ids, true);
                all.AddRange(ids);
            }
            SelectIds(doc, tr, all);
            return $"已恢复并选中全部隐藏对象（{all.Count} 个）。";
        }
    }

    // ========================================================================
    //  UI → 命令上下文的待执行请求
    // ========================================================================
    public class PendingRequest
    {
        public string Op;   // save / restore / restoresel / hideall / showall / restoreselall
        public int Slot;
    }

    // ========================================================================
    //  扩展入口
    // ========================================================================
    public class HideStateClass : IDTExtension, INotifyPropertyChanged
    {
        private static HideStateWindow _panelWindow;
        private ExtensionSettings _settings;
        private readonly string _settingsPath = ExtensionSettings.DefaultPath;

        // ---------------- IDTExtension 元数据 ----------------
        public string Guid => "9D4B7C3E-2F1A-4E86-B5C9-A0D7E64F21B3";
        public Version LimitedVersion => new Version("4.0.0.0");
        public Version Version => new Version("1.1.0.0");
        public string Name => "隐藏对象管理";
        public string Description => "把对象选择集按 10 个槽位保存为隐藏状态，随时恢复显示或恢复并选中（移植 OranceTools Hide#State#Management）";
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
        public HideStateClass()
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
        private static HideStateClass _current;
        private static void ShowPanelCmd() => _current?.ShowPanel();
        private static void ExecCmd() => _current?.RunPending();

        private const string InternalCommand = "Duotab_HideState";      // 打开面板
        private const string ExecCommand = "Duotab_HideStateExec";      // 命令上下文执行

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
                    _panelWindow = new HideStateWindow
                    {
                        Title = "隐藏对象管理",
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
        /// <summary>面板按钮入口：存请求 → 交还 CAD 命令上下文。</summary>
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
                    var msg = HideOps.Execute(doc, tr, req);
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
    //  面板：3 列分组（隐藏对象 / 显示对象 / 显示对象并选中）
    //  每列 = 标题条 + 10 个槽位按钮（底部状态色条）+ 空行 + 「全部」按钮
    //  ========================================================================
    public class HideStateWindow : Window
    {
        private static readonly int[] Slots = Enumerable.Range(1, HideStore.SlotCount).ToArray();

        private class ColumnDef
        {
            public string Title;
            public string AllLabel;
            public string Op;
            public string AllOp;
        }

        private static readonly ColumnDef[] Columns =
        {
            new ColumnDef { Title = "隐藏对象", AllLabel = "隐藏以上全部", Op = "save", AllOp = "hideall" },
            new ColumnDef { Title = "显示对象", AllLabel = "显示全部", Op = "restore", AllOp = "showall" },
            new ColumnDef { Title = "显示对象并选中", AllLabel = "显示并选中以上全部", Op = "restoresel", AllOp = "restoreselall" },
        };

        private StackPanel _columnsPanel;

        public HideStateWindow()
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
            Lg("1", "完全一致"); Lg("3", "仍在隐藏"); Lg("4", "完全已恢复"); Lg("2", "部分已恢复"); Lg("-1", "无数据");
            root.Children.Add(legend);

            // 底部按钮
            var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
            var close = DuotabUi.MakeButton("关闭", 80);
            close.Click += (s, e) => Close();
            bar.Children.Add(close);
            root.Children.Add(bar);
            return root;
        }

        private static SolidColorBrush StatusBrush(string aci)
        {
            switch (aci)
            {
                case "1": return DuotabUi.StatusRed;
                case "2": return DuotabUi.StatusYellow;
                case "3": return DuotabUi.StatusGreen;
                case "4": return DuotabUi.StatusBlue;
                case "0": return DuotabUi.StatusBlack;
                default: return DuotabUi.WeakForeground;
            }
        }

        /// <summary>读取当前图状态并重建列（EXEC 执行完回调）。</summary>
        public void Refresh()
        {
            if (_columnsPanel == null) return;
            _columnsPanel.Children.Clear();

            // 无活动文档时全部按无数据处理
            var statuses = new int[HideStore.SlotCount + 1];
            var doc = SafeDoc();
            if (doc != null)
            {
                try
                {
                    using (doc.LockDocument())
                    using (var tr = doc.Database.TransactionManager.StartTransaction())
                    {
                        var hidden = HideStore.CurrentHidden(tr, doc.Database);
                        for (int n = 1; n <= HideStore.SlotCount; n++)
                            statuses[n] = HideStore.StatusColor(tr, doc.Database, n, hidden);
                        tr.Commit();
                    }
                }
                catch (Exception ex) { Trace.Log("Refresh 读状态异常", ex); }
            }

            foreach (var col in Columns)
                _columnsPanel.Children.Add(BuildColumn(col, statuses));
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static Document SafeDoc()
        {
            try { return Application.DocumentManager.MdiActiveDocument; }
            catch { return null; }
        }

        private UIElement BuildColumn(ColumnDef col, int[] statuses)
        {
            var panel = new StackPanel { Margin = new Thickness(4, 0, 4, 0), Width = 158 };

            var title = new Border
            {
                Background = DuotabUi.NormalBorder,
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(4, 3, 4, 3),
                Margin = new Thickness(0, 0, 0, 4)
            };
            title.Child = new TextBlock
            {
                Text = col.Title,
                FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center,
                Foreground = DuotabUi.ForegroundBrush
            };
            panel.Children.Add(title);

            foreach (var n in Slots)
                panel.Children.Add(MakeSlotButton(n, col.Op, statuses[n]));

            // 空行（对应 LSP 面板里的 nil 行）
            panel.Children.Add(new Border { Height = 8 });

            // 「全部」按钮（LSP 色条 = 0 黑线）
            panel.Children.Add(MakeAllButton(col.AllLabel, col.AllOp));
            return panel;
        }

        private Button MakeSlotButton(int n, string op, int status)
        {
            var dataName = TrySlotName(n) ?? n.ToString();
            string tip;
            switch (status)
            {
                case 1: tip = $"状态「{dataName}」与当前全部隐藏对象完全一致"; break;
                case 3: tip = $"状态「{dataName}」的对象仍在隐藏中"; break;
                case 4: tip = $"状态「{dataName}」的对象已全部恢复显示"; break;
                case 2: tip = $"状态「{dataName}」的部分对象已恢复显示"; break;
                default: tip = $"槽位 {n} 无数据"; break;
            }
            if (op == "save") tip += $"\n点击：选择对象 → 隐藏并保存为槽位 {n}";
            else if (op == "restore") tip += $"\n点击：恢复该状态对象的显示";
            else tip += $"\n点击：恢复该状态对象的显示并选中";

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

            btn.Click += (s, e) => HideStateClass.RequestOp(op, n);
            return btn;
        }

        private Button MakeAllButton(string label, string op)
        {
            var btn = new Button
            {
                Template = DuotabUi.ButtonTemplate(),
                Background = DuotabUi.NormalBackground,
                BorderBrush = DuotabUi.NormalBorder,
                BorderThickness = new Thickness(1),
                FocusVisualStyle = null,
                Foreground = DuotabUi.ForegroundBrush,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(0, 0, 0, 3),
                Cursor = Cursors.Hand,
                Height = 28
            };
            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3) });
            var text = new TextBlock
            {
                Text = label,
                TextAlignment = System.Windows.TextAlignment.Center,
                Foreground = DuotabUi.ForegroundBrush,
                Margin = new Thickness(4, 2, 4, 2),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetRow(text, 0);
            var line = new Rectangle { Fill = StatusBrush("0"), Height = 3, VerticalAlignment = VerticalAlignment.Bottom };
            Grid.SetRow(line, 1);
            grid.Children.Add(text);
            grid.Children.Add(line);
            btn.Content = grid;

            btn.Click += (s, e) => HideStateClass.RequestOp(op, 0);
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
                    var data = HideStore.Read(tr, doc.Database, n);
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
        // 槽位状态色（ACI 1/2/3 + 全部按钮黑线）
        public static readonly SolidColorBrush StatusRed = Freeze(0xD1, 0x34, 0x38);
        public static readonly SolidColorBrush StatusYellow = Freeze(0xE0, 0xB0, 0x10);
        public static readonly SolidColorBrush StatusGreen = Freeze(0x16, 0x5A, 0x35);
        public static readonly SolidColorBrush StatusBlue = Freeze(0x00, 0x63, 0xB1);
        public static readonly SolidColorBrush StatusBlack = Freeze(0x40, 0x40, 0x40);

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
        private readonly HideStateClass _ext;
        private TextBox _aliasBox;
        private readonly TextBlock _aliasFeedback = new TextBlock { Margin = new Thickness(0, 4, 0, 0), Text = "" };

        public SettingsView(HideStateClass ext)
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
                Text = _settings.CommandAlias ?? "Q3",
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
                _aliasFeedback.Foreground = DuotabUi.StatusGreen;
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
    //  图标：内置矢量（眼睛 + 斜杠 = 隐藏），无需图片资源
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
            // 眼睛外轮廓（两段弧近似）
            var eye = Geometry.Parse("M3,12 C7,5.5 17,5.5 21,12 C17,18.5 7,18.5 3,12 Z");
            eye.Freeze();
            g.Children.Add(new GeometryDrawing
            {
                Geometry = eye,
                Brush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x30, 0x00, 0x63, 0xB1)),
                Pen = new Pen(BrushOf("#2C6CB0"), 1.6)
            });
            // 瞳孔
            var pupil = new EllipseGeometry(new Point(12, 12), 3.2, 3.2);
            pupil.Freeze();
            g.Children.Add(new GeometryDrawing { Geometry = pupil, Brush = BrushOf("#2C6CB0") });
            // 斜杠（隐藏）
            var slash = Geometry.Parse("M4,4 L20,20");
            slash.Freeze();
            g.Children.Add(new GeometryDrawing
            {
                Geometry = slash,
                Pen = new Pen(BrushOf("#D13438"), 2.2)
            });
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
