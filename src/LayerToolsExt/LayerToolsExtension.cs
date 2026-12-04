// ============================================================================
//  LayerToolsExt —— AutoCAD Duotab 扩展：图层工具（移植自 贱人工具箱5.8「图层工具」面板）
//
//  交互：扩展列表点「图层工具」或命令 LAYTOOLS → 弹出 3 列按钮面板（仿原 DCL）。
//  原则（dev-spec）：面板只收集 → static Pending → SendCommand(LAYTOOLS_EXEC)
//  → 命令上下文里才动 Editor / 数据库；所有回调 try/catch + Trace。
// ============================================================================

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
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

namespace LayerToolsExt
{
    internal static class Trace
    {
        private static readonly string P =
            System.IO.Path.Combine(System.IO.Path.GetTempPath(), "LayerToolsExt_trace.log");
        public static void Log(string msg, Exception ex = null)
        {
            try
            {
                System.IO.File.AppendAllText(P, $"{DateTime.Now:HH:mm:ss.fff}  {msg}" +
                    (ex != null ? $"\n    {ex}" : "") + "\n", System.Text.Encoding.UTF8);
            }
            catch { }
        }
    }

    // ========================================================================
    //  扩展入口
    // ========================================================================
    public class LayerToolsClass : IDTExtension, INotifyPropertyChanged
    {
        private const string ShowCommand = "LAYTOOLS";
        private const string ExecCommand = "LAYTOOLS_EXEC";

        private static int _live;
        private static LayerToolsClass _current;
        private static LayerToolsWindow _win;
        public static string Pending;

        private static void ShowCmd() => _current?.ShowPanel();
        private static void ExecCmd()
        {
            var act = Pending; Pending = null;
            if (act == null) return;
            try { LayerOps.Run(act); }
            catch (Exception ex) { Trace.Log("Exec 异常 " + act, ex); }
        }

        public string Guid => "B7E3D2A1-4C5F-4E8B-9A10-3D6F2C8E7B45";
        public Version LimitedVersion => new Version("4.0.0.0");
        public Version Version => new Version("1.2.0.0");
        public string Name => "图层工具";
        public string Description => "关闭/冻结/锁定/置入/随层/自动切换等图层工具（移植贱人工具箱）";
        public string Author => "OranceTools 移植";
        public string Copyright => "Ⓒ2026";
        public string Url => "";
        public UserControl HeaderView => null;
        public UserControl SettingView => new LayerSettingsView();

        public RelayCommand Command => new RelayCommand((Action)delegate
        {
            try
            {
                var dw = DocumentTab.DocWindow;
                if (dw != null)
                    foreach (var p in XamlTreeHelper.GetChildren<System.Windows.Controls.Primitives.Popup>(dw, "")
                             .Where(p => p.Name == "ExtensionListPop"))
                        p.IsOpen = false;
                CommandClick.SendCommand(Cfg.I.PanelCmd, true);
            }
            catch (Exception ex) { Trace.Log("Command 异常", ex); }
        });

        public ImageSource Icon => IconFactory.Create();
        public DrawingGroup IconDrawing => IconFactory.Drawing;
        private bool _isEnabled = true;
        public bool IsEnabled { get => _isEnabled; set { _isEnabled = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsEnabled))); } }
        public string IconText { get; set; } = "";
        public string DxtFilePath { get; set; }
        public string Date { get; set; } = "2026/11/26";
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

        public LayerToolsClass()
        {
            _live++; _current = this;
            Trace.Log($"ctor (_live={_live})");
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
                try { Utils.RemoveCommand("Duotab", ExecCommand); } catch { }
                Utils.AddCommand("Duotab", ExecCommand, ExecCommand, (CommandFlags)0, _execCb);
                RegisterAll();
                Application.Idle -= OnIdle; Application.Idle += OnIdle;
                Application.DocumentManager.DocumentToBeDestroyed -= OnDocDestroy;
                Application.DocumentManager.DocumentToBeDestroyed += OnDocDestroy;
                if (Cfg.I.AutoOn) LayerOps.SetAutoSwitch(true, false);
            }
            catch (Exception ex) { Trace.Log("Initial 异常", ex); }
        }

        public void Dispose()
        {
            _live--;
            Trace.Log($"Dispose (_live={_live})");
            if (_live > 0) return;
            try { UnregisterAll(); } catch { }
            try { Application.Idle -= OnIdle; Application.DocumentManager.DocumentToBeDestroyed -= OnDocDestroy; } catch { }
            try { Utils.RemoveCommand("Duotab", ExecCommand); } catch { }
            try { LayerOps.SetAutoSwitch(false, false); } catch { }
            try { var w = _win; _win = null; w?.Dispatcher.Invoke(() => w.Close()); } catch { }
            _current = null;
        }

        private void ShowPanel()
        {
            try
            {
                void Show()
                {
                    if (_win == null)
                    {
                        _win = new LayerToolsWindow();
                        _win.Closed += (s, e) => _win = null;
                    }
                    _win.Show(); _win.Activate();
                }
                if (DocumentTab.DocWindow != null)
                    DocumentTab.DocWindow.Dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)Show);
                else Show();
            }
            catch (Exception ex) { Trace.Log("ShowPanel 异常", ex); }
        }

        // ---------- 快捷命令注册中心：面板 / 每个按钮 / 分组快捷键 ----------
        private static readonly CommandCallback _execCb = new CommandCallback(ExecCmd);
        private static readonly Dictionary<string, string> _owned = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // 命令 → 槽位
        private static readonly List<CommandCallback> _cbs = new List<CommandCallback>();
        private static readonly HashSet<IntPtr> _checkedDocs = new HashSet<IntPtr>();

        internal static string Norm(string s) => (s ?? "").Trim().ToUpperInvariant();

        internal static List<(string slot, string name, string label, Action act)> Slots()
        {
            var c = Cfg.I; var l = new List<(string slot, string name, string label, Action act)>();
            void A(string slot, string name, string label, Action act) => l.Add((slot, name, label, act));
            A("PANEL", c.PanelCmd, "打开面板", () => _current?.ShowPanel());
            for (int i = 0; i < Cfg.Buttons.Length; i++) { var n = Cfg.Buttons[i]; A("BTN:" + n, c.BtnCmd[i], n, () => RunButton(n)); }
            for (int i = 0; i < 5; i++) { int j = i; A("KEY:手动切换" + i, c.SdqhKey[i], $"手动切换第{i + 1}组", () => LayerOps.ManualSwitch(Cfg.I.SdqhLayer[j])); }
            for (int i = 0; i < 4; i++) { int j = i; A("KEY:一键显示" + i, c.YjxsKey[i], $"一键显示第{i + 1}组", () => LayerOps.OneKey(true, Cfg.I.YjxsLayers[j])); }
            for (int i = 0; i < 4; i++) { int j = i; A("KEY:一键关闭" + i, c.YjgbKey[i], $"一键关闭第{i + 1}组", () => LayerOps.OneKey(false, Cfg.I.YjgbLayers[j])); }
            return l;
        }

        private static string SlotLabel(string slot) => Slots().FirstOrDefault(x => x.slot == slot).label ?? slot;

        internal static string CmdHint(string button)
        {
            int i = Array.IndexOf(Cfg.Buttons, button);
            var n = i >= 0 ? Norm(Cfg.I.BtnCmd[i]) : "";
            return n.Length > 0 ? "\n快捷命令：" + n : "";
        }

        private static void RunButton(string n)
        {
            if (SettingsWindow.Kinds.Contains(n))
            {
                void Show() { try { new SettingsWindow(n).ShowDialog(); } catch (Exception ex) { Trace.Log("设置窗口异常", ex); } }
                if (DocumentTab.DocWindow != null) DocumentTab.DocWindow.Dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)Show);
                else Show();
                return;
            }
            if (n == "快速选层") { LayerOps.QuickPickCmd(); return; }
            LayerOps.Run(n);
        }

        internal static void UnregisterAll()
        {
            foreach (var k in _owned.Keys.ToList()) try { Utils.RemoveCommand("Duotab", k); } catch { }
            _owned.Clear(); _cbs.Clear(); _checkedDocs.Clear();
        }

        internal static void RegisterAll()
        {
            UnregisterAll();
            foreach (var x in Slots())
            {
                var n = Norm(x.name); if (n.Length == 0) continue;
                if (n == ExecCommand || _owned.ContainsKey(n)) { Trace.Log($"跳过重复命令 {n}（{x.label}）"); continue; }
                var act = x.act; var cmd = n;
                var cb = new CommandCallback(() => { try { act(); } catch (Exception ex) { Trace.Log("命令异常 " + cmd, ex); } });
                try { Utils.AddCommand("Duotab", n, n, (CommandFlags)0, cb); _owned[n] = x.slot; _cbs.Add(cb); }
                catch (Exception ex) { Trace.Log("注册失败 " + n, ex); }
            }
            Trace.Log("已注册：" + string.Join(",", _owned.Keys));
        }

        /// <summary>冲突检查（只在「应用/确定」时调用）。返回 null = 无冲突。free：本次一起修改的槽位，其旧名视为可用。</summary>
        internal static string CheckConflict(string n, string slot, ISet<string> free = null)
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(n, @"^[A-Z0-9_\-]+$")) return "命名规则（只能用字母、数字、_、-）";
            if (n == ExecCommand) return "本插件内部命令";
            if (_owned.TryGetValue(n, out var o))
                return o == slot || (free != null && free.Contains(o)) ? null : $"本插件「{SlotLabel(o)}」";
            try { if (Utils.IsCommandDefined(n)) return "CAD 已有命令"; } catch (Exception ex) { Trace.Log("IsCommandDefined", ex); }
            if (LispDefined(n)) return "LISP 命令 C:" + n;
            if (PgpDefined(n)) return "acad.pgp 别名";
            return null;
        }

        internal static bool ApplySlot(string slot, string raw, out string msg)
        {
            var n = Norm(raw);
            if (slot == "PANEL" && n.Length == 0) { msg = "面板命令不能为空。未修改。"; return false; }
            if (n.Length > 0) { var why = CheckConflict(n, slot); if (why != null) { msg = $"与 {why} 冲突：{n}。未修改。"; return false; } }
            var c = Cfg.I;
            if (slot == "PANEL") c.PanelCmd = n;
            else if (slot.StartsWith("BTN:")) c.BtnCmd[Array.IndexOf(Cfg.Buttons, slot.Substring(4))] = n;
            c.Save(); RegisterAll();
            msg = n.Length == 0 ? "已清除" : "已生效：" + n;
            LayerOps.Msg($"[图层工具] {SlotLabel(slot)} 快捷命令" + (n.Length == 0 ? "已清除" : $" {n} 已生效"));
            return true;
        }

        [DllImport("accore.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode, EntryPoint = "acedGetSym")]
        private static extern int acedGetSym(string sym, out IntPtr value);

        internal static bool LispDefined(string name)
        {
            try
            {
                if (acedGetSym("C:" + name, out var p) != 5100 || p == IntPtr.Zero) return false;
                using (var rb = ResultBuffer.Create(p, true)) { var a = rb.AsArray(); return a.Length > 0 && a[0].TypeCode != 5019; }
            }
            catch (Exception ex) { Trace.Log("LispDefined", ex); return false; }
        }

        private static bool PgpDefined(string name)
        {
            try
            {
                var db = Application.DocumentManager.MdiActiveDocument?.Database;
                var f = HostApplicationServices.Current.FindFile("acad.pgp", db, FindFileHint.Default);
                if (string.IsNullOrEmpty(f) || !System.IO.File.Exists(f)) return false;
                foreach (var line in System.IO.File.ReadAllLines(f, System.Text.Encoding.Default))
                {
                    var t = line.Trim(); if (t.Length == 0 || t[0] == ';') continue;
                    int k = t.IndexOf(','); if (k <= 0) continue;
                    if (string.Equals(t.Substring(0, k).Trim(), name, StringComparison.OrdinalIgnoreCase)) return true;
                }
            }
            catch (Exception ex) { Trace.Log("PgpDefined", ex); }
            return false;
        }

        // LISP 后加载会覆盖插件命令：空闲时每个文档复查一次
        private static void OnIdle(object s, EventArgs e)
        {
            try
            {
                var doc = Application.DocumentManager.MdiActiveDocument; if (doc == null) return;
                if (!doc.Editor.IsQuiescent || !_checkedDocs.Add(doc.UnmanagedObject)) return;
                foreach (var kv in _owned.ToList())
                    if (LispDefined(kv.Key))
                        doc.Editor.WriteMessage($"\n[图层工具] 警告：快捷命令 {kv.Key}（{SlotLabel(kv.Value)}）与 LISP 命令 C:{kv.Key} 冲突，会被 LISP 覆盖，请到设置页修改。");
            }
            catch (Exception ex) { Trace.Log("Idle 异常", ex); }
        }

        private static void OnDocDestroy(object s, DocumentCollectionEventArgs e)
        {
            try { _checkedDocs.Remove(e.Document.UnmanagedObject); } catch { }
        }

        /// <summary>WPF 按钮回调：只记请求，交给命令上下文执行。</summary>
        internal static void Request(string act)
        {
            try
            {
                Pending = act;
                try { Application.MainWindow.Focus(); } catch { }
                CommandClick.SendCommand(ExecCommand, true);
            }
            catch (Exception ex) { Trace.Log("Request 异常 " + act, ex); }
        }
    }

    // ========================================================================
    //  图层操作（全部在命令上下文执行）
    // ========================================================================
    internal static class LayerOps
    {
        private static bool _auto;
        public static bool AutoSwitch => _auto;
        public static event Action AutoChanged;

        private static Document Doc => Application.DocumentManager.MdiActiveDocument;
        internal static void Msg(string s) { try { Doc?.Editor.WriteMessage("\n" + s); } catch { } }

        public static void Run(string act)
        {
            var doc = Doc; if (doc == null) return;
            Trace.Log("Run " + act);
            try
            {
                switch (act)
                {
                    case "关闭":         ByPick("选择要关闭图层上的对象", (l, cur) => { if (!cur) l.IsOff = true; }, true); break;
                    case "关闭未选":     ByPickOthers("选择要保留显示的图层对象", l => l.IsOff = true); break;
                    case "显示全部":     All(l => l.IsOff = false); break;
                    case "冻结":         ByPick("选择要冻结图层上的对象", (l, cur) => { if (!cur) l.IsFrozen = true; }, true); break;
                    case "冻结未选":     ByPickOthers("选择要保留的图层对象", l => l.IsFrozen = true); break;
                    case "解冻全部":     All(l => l.IsFrozen = false); break;
                    case "锁定":         ByPick("选择要锁定图层上的对象", (l, cur) => l.IsLocked = true, false); break;
                    case "锁定未选":     ByPickOthers("选择要保持解锁的图层对象", l => l.IsLocked = true, true); break;
                    case "解锁全部":     All(l => l.IsLocked = false); break;
                    case "显示解冻解锁全部": All(l => { l.IsOff = false; l.IsFrozen = false; l.IsLocked = false; }); break;

                    case "指定当前层":   PickSetCurrent(); break;
                    case "按层选择":     SelectByLayer(false); break;
                    case "按层全选":     SelectByLayer(true); break;
                    case "置入当前层":   MoveToLayer(null); break;
                    case "图层归正":     Normalize(); break;
                    case "设为随层":     SetByLayer(); break;
                    case "解锁图层":     ByPick("选择要解锁图层上的对象", (l, cur) => l.IsLocked = false, false, true); break;
                    case "AUTOAPPLY":    SetAutoSwitch(Cfg.I.AutoOn, true); break;
                    default:
                        if (act.StartsWith("SETCUR:")) SetCurrent(act.Substring(7));
                        break;
                }
            }
            catch (Exception ex) { Trace.Log("Run 异常 " + act, ex); Msg("图层工具执行失败：" + ex.Message); }
        }

        // ---------- 通用 ----------
        private static ObjectId[] GetSel(string prompt, bool allowLocked = false)
        {
            var ed = Doc.Editor;
            try
            {
                var imp = ed.SelectImplied();
                if (imp.Status == PromptStatus.OK && imp.Value != null && imp.Value.Count > 0)
                {
                    ed.SetImpliedSelection(new ObjectId[0]);
                    return imp.Value.GetObjectIds();
                }
            }
            catch { }
            if (allowLocked)
            {
                // 锁定图层上的对象框选不到，改为逐个点选（nested 选择可拾取锁定层）
                var ids = new List<ObjectId>();
                while (true)
                {
                    var po = new PromptEntityOptions("\n" + prompt + "（点选，回车结束）：") { AllowNone = true };
                    var r = ed.GetEntity(po);
                    if (r.Status != PromptStatus.OK) break;
                    ids.Add(r.ObjectId);
                }
                return ids.ToArray();
            }
            var opt = new PromptSelectionOptions { MessageForAdding = "\n" + prompt + "：" };
            var res = ed.GetSelection(opt);
            return res.Status == PromptStatus.OK ? res.Value.GetObjectIds() : new ObjectId[0];
        }

        private static HashSet<ObjectId> LayersOf(Transaction tr, IEnumerable<ObjectId> ids)
        {
            var set = new HashSet<ObjectId>();
            foreach (var id in ids)
                try { if (tr.GetObject(id, OpenMode.ForRead) is Entity e) set.Add(e.LayerId); } catch { }
            return set;
        }

        private static void Regen() { try { Doc.Editor.Regen(); } catch { } }

        private static void ByPick(string prompt, Action<LayerTableRecord, bool> act, bool needRegen, bool allowLocked = false)
        {
            var ids = GetSel(prompt, allowLocked); if (ids.Length == 0) return;
            var doc = Doc; int n = 0;
            using (doc.LockDocument())
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                foreach (var lid in LayersOf(tr, ids))
                {
                    var l = (LayerTableRecord)tr.GetObject(lid, OpenMode.ForWrite);
                    bool cur = lid == doc.Database.Clayer;
                    if (cur && needRegen) Msg($"图层 {l.Name} 为当前层，已跳过");
                    act(l, cur); n++;
                }
                tr.Commit();
            }
            Msg($"已处理 {n} 个图层");
            if (needRegen) Regen();
        }

        private static void ByPickOthers(string prompt, Action<LayerTableRecord> act, bool keepCurrent = false)
        {
            var ids = GetSel(prompt); if (ids.Length == 0) return;
            var doc = Doc; var db = doc.Database; int n = 0;
            using (doc.LockDocument())
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var keep = LayersOf(tr, ids);
                var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                foreach (ObjectId lid in lt)
                {
                    if (keep.Contains(lid) || lid == db.Clayer) continue;
                    var l = (LayerTableRecord)tr.GetObject(lid, OpenMode.ForWrite);
                    if (l.IsDependent) continue;
                    try { act(l); n++; } catch { }
                }
                tr.Commit();
            }
            Msg($"已处理 {n} 个未选图层");
            Regen();
        }

        private static void All(Action<LayerTableRecord> act)
        {
            var doc = Doc; var db = doc.Database;
            using (doc.LockDocument())
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                foreach (ObjectId lid in lt)
                    try { act((LayerTableRecord)tr.GetObject(lid, OpenMode.ForWrite)); } catch { }
                tr.Commit();
            }
            Msg("已处理全部图层");
            Regen();
        }

        // ---------- 当前层 ----------
        public static void SetCurrent(string name)
        {
            var doc = Doc; var db = doc.Database;
            using (doc.LockDocument())
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                if (!lt.Has(name)) { Msg($"图层 {name} 不存在"); return; }
                var lid = lt[name];
                if (lid == db.Clayer) return;
                var l = (LayerTableRecord)tr.GetObject(lid, OpenMode.ForWrite);
                if (l.IsFrozen) l.IsFrozen = false;
                if (l.IsOff) l.IsOff = false;
                db.Clayer = lid;
                tr.Commit();
            }
            Msg($"当前层：{name}");
        }

        private static string LayerNameOf(ObjectId id)
        {
            using (var tr = Doc.Database.TransactionManager.StartTransaction())
                return tr.GetObject(id, OpenMode.ForRead) is Entity e ? e.Layer : null;
        }

        private static void PickSetCurrent()
        {
            var r = Doc.Editor.GetEntity("\n选择对象，将其图层置为当前：");
            if (r.Status != PromptStatus.OK) return;
            var n = LayerNameOf(r.ObjectId); if (n != null) SetCurrent(n);
        }

        /// <summary>手动切换：有预选对象 → 移到该层；否则把该层置为当前（不存在则新建）。</summary>
        public static void ManualSwitch(string layer)
        {
            layer = (layer ?? "").Trim();
            if (layer.Length == 0) { Msg("该快捷键未设置图层"); return; }
            var doc = Doc; if (doc == null) return; var db = doc.Database; var ed = doc.Editor;
            var sel = new ObjectId[0];
            try { var imp = ed.SelectImplied(); if (imp.Status == PromptStatus.OK && imp.Value != null) sel = imp.Value.GetObjectIds(); } catch { }
            int n = 0, fail = 0;
            using (doc.LockDocument())
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var lid = EnsureLayer(tr, db, layer);
                if (sel.Length > 0)
                    foreach (var id in sel)
                        try { ((Entity)tr.GetObject(id, OpenMode.ForWrite)).LayerId = lid; n++; } catch { fail++; }
                else
                {
                    var l = (LayerTableRecord)tr.GetObject(lid, OpenMode.ForWrite);
                    if (l.IsFrozen) l.IsFrozen = false;
                    if (l.IsOff) l.IsOff = false;
                    db.Clayer = lid;
                }
                tr.Commit();
            }
            if (sel.Length > 0)
            {
                try { ed.SetImpliedSelection(new ObjectId[0]); } catch { }
                Msg($"已将 {n} 个对象移到图层 {layer}" + (fail > 0 ? $"（{fail} 个失败，可能在锁定层）" : ""));
            }
            else Msg($"当前层：{layer}");
        }

        public static ObjectId EnsureLayer(Transaction tr, Database db, string name)
        {
            var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (lt.Has(name)) return lt[name];
            SymbolUtilityServices.ValidateSymbolName(name, false);
            lt.UpgradeOpen();
            var l = new LayerTableRecord { Name = name };
            var id = lt.Add(l); tr.AddNewlyCreatedDBObject(l, true);
            return id;
        }

        public static IEnumerable<string> Split(string s) =>
            (s ?? "").Split(new[] { ',', '，', ';', '；' }, StringSplitOptions.RemoveEmptyEntries)
                     .Select(x => x.Trim()).Where(x => x.Length > 0);

        /// <summary>文本 / 标注 / 填充 → 目标层；其它类型返回 null。</summary>
        private static string TargetOf(DBObject o, string text, string dim, string hatch)
        {
            if (o is AttributeReference || o is AttributeDefinition) return null;
            if (o is DBText || o is MText) return text;
            if (o is Dimension) return dim;
            if (o is Hatch) return hatch;
            return null;
        }

        // ---------- 选择 ----------
        private static void SelectByLayer(bool allLayersOfSelection)
        {
            var ed = Doc.Editor;
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            ObjectId[] src;
            if (allLayersOfSelection) src = GetSel("选择对象（取其所有图层）");
            else
            {
                var r = ed.GetEntity("\n选择样板对象：");
                src = r.Status == PromptStatus.OK ? new[] { r.ObjectId } : new ObjectId[0];
            }
            if (src.Length == 0) return;
            foreach (var id in src) { var n = LayerNameOf(id); if (n != null) names.Add(n); }
            var filter = new SelectionFilter(new[] { new TypedValue((int)DxfCode.LayerName, string.Join(",", names)) });
            PromptSelectionResult res;
            if (allLayersOfSelection) res = ed.SelectAll(filter);
            else res = ed.GetSelection(new PromptSelectionOptions { MessageForAdding = "\n框选范围（回车 = 全图）：" }, filter);
            if (res.Status == PromptStatus.Error || (!allLayersOfSelection && res.Status != PromptStatus.OK))
                res = ed.SelectAll(filter);
            if (res.Status != PromptStatus.OK) return;
            try { if (Convert.ToInt32(Application.GetSystemVariable("PICKFIRST")) == 0) Application.SetSystemVariable("PICKFIRST", 1); } catch { }
            ed.SetImpliedSelection(res.Value.GetObjectIds());
            ed.UpdateScreen();
            Msg($"已选中 {res.Value.Count} 个对象（图层：{string.Join(",", names)}）");
        }

        // ---------- 修改对象 ----------
        private static void MoveToLayer(string layer)
        {
            var ids = GetSel(layer == null ? "选择要置入当前层的对象" : "选择要归正到 0 层的对象");
            if (ids.Length == 0) return;
            var doc = Doc; var db = doc.Database; int n = 0, fail = 0;
            using (doc.LockDocument())
            using (var tr = db.TransactionManager.StartTransaction())
            {
                ObjectId lid = db.Clayer;
                if (layer != null) lid = ((LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead))[layer];
                foreach (var id in ids)
                    try { ((Entity)tr.GetObject(id, OpenMode.ForWrite)).LayerId = lid; n++; } catch { fail++; }
                tr.Commit();
            }
            Msg($"已移动 {n} 个对象" + (fail > 0 ? $"（{fail} 个失败，可能在锁定层）" : ""));
        }

        private static void SetByLayer()
        {
            var ids = GetSel("选择要设为随层的对象"); if (ids.Length == 0) return;
            var doc = Doc; int n = 0;
            using (doc.LockDocument())
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                foreach (var id in ids)
                    try
                    {
                        var e = (Entity)tr.GetObject(id, OpenMode.ForWrite);
                        e.ColorIndex = 256; e.Linetype = "ByLayer"; e.LineWeight = LineWeight.ByLayer;
                        n++;
                    }
                    catch { }
                tr.Commit();
            }
            Msg($"已将 {n} 个对象的颜色/线型/线宽设为随层");
        }

        // ---------- 一键显示（只显示列表层）/ 一键关闭（只关闭列表层） ----------
        public static void OneKey(bool show, string list)
        {
            var set = new HashSet<string>(Split(list), StringComparer.OrdinalIgnoreCase);
            if (set.Count == 0) { Msg("该快捷键未设置图层列表"); return; }
            var doc = Doc; if (doc == null) return; var db = doc.Database; int hit = 0;
            using (doc.LockDocument())
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                foreach (ObjectId lid in lt)
                    if (set.Contains(((LayerTableRecord)tr.GetObject(lid, OpenMode.ForRead)).Name)) hit++;
                if (hit == 0) { Msg("列表中的图层在本图中都不存在：" + list); return; }
                foreach (ObjectId lid in lt)
                {
                    var l = (LayerTableRecord)tr.GetObject(lid, OpenMode.ForWrite);
                    bool inList = set.Contains(l.Name);
                    try { l.IsOff = show ? !inList : inList; } catch { }
                }
                tr.Commit();
            }
            Msg(show ? $"一键显示：只显示 {list}" : $"一键关闭：已关闭 {list}");
            Regen();
        }

        // ---------- 图层归正：全图文本/标注/填充放入设定图层 ----------
        private static void Normalize()
        {
            var c = Cfg.I;
            if (string.IsNullOrWhiteSpace(c.GzText) && string.IsNullOrWhiteSpace(c.GzDim) && string.IsNullOrWhiteSpace(c.GzHatch))
            { Msg("图层归正：未设置目标图层"); return; }
            var doc = Doc; var db = doc.Database;
            var res = doc.Editor.SelectAll(new SelectionFilter(new[] { new TypedValue(0, "TEXT,MTEXT,DIMENSION,HATCH") }));
            if (res.Status != PromptStatus.OK) { Msg("图层归正：图中没有文本/标注/填充"); return; }
            int n = 0, fail = 0;
            using (doc.LockDocument())
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var cache = new Dictionary<string, ObjectId>(StringComparer.OrdinalIgnoreCase);
                foreach (var id in res.Value.GetObjectIds())
                    try
                    {
                        var e = (Entity)tr.GetObject(id, OpenMode.ForRead);
                        var t = TargetOf(e, c.GzText, c.GzDim, c.GzHatch)?.Trim();
                        if (string.IsNullOrEmpty(t) || string.Equals(e.Layer, t, StringComparison.OrdinalIgnoreCase)) continue;
                        if (!cache.TryGetValue(t, out var lid)) cache[t] = lid = EnsureLayer(tr, db, t);
                        e.UpgradeOpen(); e.LayerId = lid; n++;
                    }
                    catch { fail++; }
                tr.Commit();
            }
            Msg($"图层归正：已移动 {n} 个对象" + (fail > 0 ? $"（{fail} 个失败，请先解锁所有图层）" : ""));
        }

        // ---------- 自动切换：新建的文本/标注/填充 在命令结束时放入设定图层 ----------
        private static readonly List<ObjectId> _appended = new List<ObjectId>();

        public static void SetAutoSwitch(bool on, bool verbose)
        {
            var dm = Application.DocumentManager;
            foreach (Document d in dm) Hook(d, false);
            dm.DocumentCreated -= OnDocCreated;
            _auto = on;
            if (on) { foreach (Document d in dm) Hook(d, true); dm.DocumentCreated += OnDocCreated; }
            if (verbose) Msg(on ? "图层自动切换：已启用" : "图层自动切换：已禁用");
            try { AutoChanged?.Invoke(); } catch { }
        }

        private static void Hook(Document d, bool on)
        {
            try
            {
                d.Database.ObjectAppended -= OnAppended; d.CommandEnded -= OnCmdEnded;
                if (on) { d.Database.ObjectAppended += OnAppended; d.CommandEnded += OnCmdEnded; }
            }
            catch (Exception ex) { Trace.Log("Hook 异常", ex); }
        }

        private static void OnDocCreated(object s, DocumentCollectionEventArgs e) { if (_auto) Hook(e.Document, true); }

        private static void OnAppended(object s, ObjectEventArgs e)
        {
            try { if (TargetOf(e.DBObject, "x", "x", "x") != null) lock (_appended) _appended.Add(e.DBObject.ObjectId); }
            catch { }
        }

        private static void OnCmdEnded(object s, CommandEventArgs e)
        {
            ObjectId[] ids;
            lock (_appended) { ids = _appended.ToArray(); _appended.Clear(); }
            if (ids.Length == 0 || !_auto) return;
            try
            {
                var doc = s as Document; if (doc == null) return;
                var db = doc.Database; var c = Cfg.I;
                using (doc.LockDocument())
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    foreach (var id in ids)
                        try
                        {
                            if (id.IsNull || id.IsErased || id.Database != db) continue;
                            var en = tr.GetObject(id, OpenMode.ForRead) as Entity; if (en == null) continue;
                            if (!(tr.GetObject(en.OwnerId, OpenMode.ForRead) is BlockTableRecord btr) || !btr.IsLayout) continue;
                            var t = TargetOf(en, c.AutoText, c.AutoDim, c.AutoHatch)?.Trim();
                            if (string.IsNullOrEmpty(t) || string.Equals(en.Layer, t, StringComparison.OrdinalIgnoreCase)) continue;
                            var lid = EnsureLayer(tr, db, t);
                            en.UpgradeOpen(); en.LayerId = lid;
                        }
                        catch (Exception ex) { Trace.Log("自动切换对象异常", ex); }
                    tr.Commit();
                }
            }
            catch (Exception ex) { Trace.Log("自动切换异常", ex); }
        }

        // ---------- 快速选层（命令行版，供快捷命令使用） ----------
        public static void QuickPickCmd()
        {
            var names = LayerNames(out var cur);
            while (true)
            {
                var r = Doc.Editor.GetString(new PromptStringOptions($"\n输入要置为当前的图层名 <{cur}>（? = 列出）：") { AllowSpaces = true });
                if (r.Status != PromptStatus.OK) return;
                var t = (r.StringResult ?? "").Trim(); if (t.Length == 0) return;
                if (t == "?") { Msg(string.Join(", ", names)); continue; }
                var hit = names.FirstOrDefault(n => string.Equals(n, t, StringComparison.OrdinalIgnoreCase));
                if (hit == null) { Msg("图层不存在：" + t); continue; }
                SetCurrent(hit); return;
            }
        }

        // ---------- 快速选层用：读图层列表（UI 线程只读，不碰 Editor） ----------
        public static List<string> LayerNames(out string current)
        {
            current = null; var list = new List<string>();
            try
            {
                var doc = Doc; if (doc == null) return list;
                using (doc.LockDocument())
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    foreach (ObjectId lid in (LayerTable)tr.GetObject(doc.Database.LayerTableId, OpenMode.ForRead))
                    {
                        var l = (LayerTableRecord)tr.GetObject(lid, OpenMode.ForRead);
                        if (!l.IsDependent) list.Add(l.Name);
                        if (lid == doc.Database.Clayer) current = l.Name;
                    }
                }
            }
            catch (Exception ex) { Trace.Log("LayerNames 异常", ex); }
            list.Sort(StringComparer.CurrentCultureIgnoreCase);
            return list;
        }
    }

    // ========================================================================
    //  面板：左右两组，3 列按钮（仿原 DCL）
    // ========================================================================
    public class LayerToolsWindow : Window
    {
        static readonly SolidColorBrush Bg = Br(0xFB, 0xFB, 0xFB), Border_ = Br(0xE5, 0xE5, 0xE5),
            Hover = Br(0xF6, 0xF6, 0xF6), Press = Br(0xF0, 0xF0, 0xF0), Blue = Br(0x00, 0x63, 0xB1),
            Sub = Br(0x80, 0x80, 0x80), App = Br(0xF0, 0xF0, 0xF0);
        static SolidColorBrush Br(byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromRgb(r, g, b)); x.Freeze(); return x; }
        private Button _autoBtn;

        public LayerToolsWindow()
        {
            // 统一主题：自包含主题包（B 打底）+ 宿主字典（A 增强）
            global::DuotabUi.UiKit.MergeTheme(this);
            Title = "图层工具";
            WindowStyle = WindowStyle.ToolWindow;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = false;
            Topmost = true;
            Background = App;
            Dispatcher.UnhandledException += (s, e) => { Trace.Log("Dispatcher 异常", e.Exception); e.Handled = true; };

            var root = new StackPanel { Margin = new Thickness(8) };
            root.Children.Add(new TextBlock { Text = "图层", Foreground = Sub, Margin = new Thickness(2, 0, 0, 4) });
            var row = new StackPanel { Orientation = Orientation.Horizontal };

            var left = Group(new[] { "关闭", "关闭未选", "显示全部", "冻结", "冻结未选", "解冻全部", "锁定", "锁定未选", "解锁全部" },
                             "显示解冻解锁全部");
            var right = Group(new[] { "指定当前层", "按层选择", "一键关闭", "置入当前层", "按层全选", "一键显示",
                                      "快速选层", "图层归正", "手动切换", "设为随层", "解锁图层", "自动切换" }, null);
            right.Margin = new Thickness(8, 0, 0, 0);
            row.Children.Add(left); row.Children.Add(right);
            root.Children.Add(row);
            Content = root;

            LayerOps.AutoChanged += SyncAuto;
            Closed += (s, e) => LayerOps.AutoChanged -= SyncAuto;
            SyncAuto();
        }

        private void SyncAuto()
        {
            Dispatcher.BeginInvoke((Action)(() =>
            {
                if (_autoBtn == null) return;
                bool on = LayerOps.AutoSwitch;
                _autoBtn.Background = on ? Blue : Bg;
                _autoBtn.Foreground = on ? Brushes.White : Brushes.Black;
            }));
        }

        private Border Group(string[] names, string wide)
        {
            var g = new Grid { Margin = new Thickness(4) };
            for (int c = 0; c < 3; c++) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            int rows = (names.Length + 2) / 3 + (wide != null ? 1 : 0);
            for (int r = 0; r < rows; r++) g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (int i = 0; i < names.Length; i++)
            {
                var b = MakeButton(names[i]);
                Grid.SetRow(b, i / 3); Grid.SetColumn(b, i % 3);
                g.Children.Add(b);
            }
            if (wide != null)
            {
                var b = MakeButton(wide);
                Grid.SetRow(b, rows - 1); Grid.SetColumnSpan(b, 3);
                g.Children.Add(b);
            }
            return new Border { Child = g, BorderBrush = Border_, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Background = Brushes.White };
        }

        private Button MakeButton(string name)
        {
            var b = new Button
            {
                Content = name, Height = 24, MinWidth = 64, Margin = new Thickness(2), Padding = new Thickness(6, 0, 6, 0),
                FocusVisualStyle = null, Background = Bg, BorderBrush = Border_, Foreground = Brushes.Black,
                Template = Tpl(), ToolTip = Tip(name) + LayerToolsClass.CmdHint(name)
            };
            if (name == "自动切换") _autoBtn = b;
            b.Click += (s, e) =>
            {
                try
                {
                    if (name == "快速选层") { QuickPick(b); return; }
                    if (SettingsWindow.Kinds.Contains(name)) { new SettingsWindow(name) { Owner = this }.ShowDialog(); return; }
                    LayerToolsClass.Request(name);
                }
                catch (Exception ex) { Trace.Log("Click 异常 " + name, ex); }
            };
            return b;
        }

        private void QuickPick(Button anchor)
        {
            var names = LayerOps.LayerNames(out var cur);
            var menu = new ContextMenu { PlacementTarget = anchor, MaxHeight = 480 };
            foreach (var n in names)
            {
                var mi = new MenuItem { Header = n, IsCheckable = true, IsChecked = n == cur };
                var name = n;
                mi.Click += (s, e) => LayerToolsClass.Request("SETCUR:" + name);
                menu.Items.Add(mi);
            }
            menu.IsOpen = true;
        }

        private static string Tip(string n)
        {
            switch (n)
            {
                case "关闭": return "关闭所选对象所在图层";
                case "关闭未选": return "只保留所选对象的图层，其余关闭";
                case "冻结": return "冻结所选对象所在图层";
                case "冻结未选": return "只保留所选对象的图层，其余冻结";
                case "锁定": return "锁定所选对象所在图层";
                case "锁定未选": return "所选对象图层之外全部锁定";
                case "指定当前层": return "点选对象，将其图层置为当前";
                case "按层选择": return "点选样板对象，框选范围内选中同层对象（回车=全图）";
                case "按层全选": return "全图选中与所选对象同层的所有对象";
                case "一键关闭": return "设置快捷键关闭指定的图层，其余图层全部显示";
                case "一键显示": return "设置快捷键显示指定的图层，其余图层全部关闭";
                case "置入当前层": return "把所选对象移到当前层";
                case "快速选层": return "从列表中选择图层置为当前";
                case "图层归正": return "将文本、标注、填充放入指定图层（使用前请先解锁、解冻所有层）";
                case "手动切换": return "设置快捷键切换到指定的图层；先选对象再按键则把对象移到该层";
                case "设为随层": return "所选对象颜色/线型/线宽设为 ByLayer";
                case "解锁图层": return "点选锁定层上的对象以解锁其图层";
                case "自动切换": return "绘图时自动将文本、标注、填充放入指定图层（蓝色=已启用）";
                default: return n;
            }
        }

        private static ControlTemplate _tpl;
        private static ControlTemplate Tpl()
        {
            if (_tpl != null) return _tpl;
            var fb = new FrameworkElementFactory(typeof(Border), "Bd");
            fb.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            fb.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
            fb.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            fb.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
            fb.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            fb.AppendChild(cp);
            var t = new ControlTemplate(typeof(Button)) { VisualTree = fb };
            var h = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            h.Setters.Add(new Setter(Border.BorderBrushProperty, Br(0xCC, 0xCC, 0xCC), "Bd"));
            t.Triggers.Add(h);
            var p = new Trigger { Property = Button.IsPressedProperty, Value = true };
            p.Setters.Add(new Setter(UIElement.OpacityProperty, 0.8, "Bd"));
            t.Triggers.Add(p);
            var d = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            d.Setters.Add(new Setter(Control.ForegroundProperty, global::DuotabUi.UiKit.WeakForeground));
            t.Triggers.Add(d);
            t.Seal();
            return _tpl = t;
        }
    }

    // ========================================================================
    //  配置：%APPDATA%\LayerToolsExt\config.ini（key=value）
    // ========================================================================
    internal class Cfg
    {
        private static Cfg _i;
        public static Cfg I => _i ?? (_i = Load());
        private static string P => System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LayerToolsExt", "config.ini");

        public string[] SdqhKey = new string[5], SdqhLayer = new string[5];
        public string[] YjxsKey = new string[4], YjxsLayers = new string[4];
        public string[] YjgbKey = new string[4], YjgbLayers = new string[4];
        public static readonly string[] Buttons = {
            "关闭", "关闭未选", "显示全部", "冻结", "冻结未选", "解冻全部", "锁定", "锁定未选", "解锁全部", "显示解冻解锁全部",
            "指定当前层", "按层选择", "一键关闭", "置入当前层", "按层全选", "一键显示",
            "快速选层", "图层归正", "手动切换", "设为随层", "解锁图层", "自动切换" };
        public string PanelCmd = "LAYTOOLS";
        public string[] BtnCmd = new string[Buttons.Length];
        public bool AutoOn;
        public string AutoText = "", AutoDim = "", AutoHatch = "";
        public string GzText = "", GzDim = "", GzHatch = "";

        private static Cfg Load()
        {
            var c = new Cfg();
            try
            {
                if (!System.IO.File.Exists(P)) return c;
                var map = new Dictionary<string, string>();
                foreach (var line in System.IO.File.ReadAllLines(P, System.Text.Encoding.UTF8))
                {
                    int k = line.IndexOf('='); if (k > 0) map[line.Substring(0, k)] = line.Substring(k + 1);
                }
                foreach (var f in typeof(Cfg).GetFields())
                {
                    if (f.IsStatic) continue;
                    if (f.FieldType == typeof(string[]))
                    {
                        var a = (string[])f.GetValue(c);
                        for (int i = 0; i < a.Length; i++) if (map.TryGetValue(f.Name + "." + i, out var v)) a[i] = v;
                    }
                    else if (map.TryGetValue(f.Name, out var v))
                        f.SetValue(c, f.FieldType == typeof(bool) ? (object)(v == "1") : v);
                }
            }
            catch (Exception ex) { Trace.Log("配置读取异常", ex); }
            return c;
        }

        public void Save()
        {
            try
            {
                var sb = new System.Text.StringBuilder();
                foreach (var f in typeof(Cfg).GetFields())
                {
                    if (f.IsStatic) continue;
                    var v = f.GetValue(this);
                    if (v is string[] a) for (int i = 0; i < a.Length; i++) sb.AppendLine($"{f.Name}.{i}={a[i] ?? ""}");
                    else if (v is bool b) sb.AppendLine($"{f.Name}={(b ? "1" : "0")}");
                    else sb.AppendLine($"{f.Name}={v ?? ""}");
                }
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(P));
                System.IO.File.WriteAllText(P, sb.ToString(), System.Text.Encoding.UTF8);
            }
            catch (Exception ex) { Trace.Log("配置保存异常", ex); }
        }
    }

    // ========================================================================
    //  设置对话框（仿原 DCL：y_sdqh / y_yjxs / y_yjgb / y_zdqh / y_tcgz）
    // ========================================================================
    public class SettingsWindow : Window
    {
        public static readonly HashSet<string> Kinds = new HashSet<string> { "手动切换", "一键显示", "一键关闭", "自动切换", "图层归正" };
        private readonly string _kind;
        private readonly List<string> _layers;
        private readonly List<TextBox> _keys = new List<TextBox>();
        private readonly List<Control> _vals = new List<Control>();
        private CheckBox _on;
        private readonly TextBlock _err = new TextBlock { Foreground = Brushes.Red, TextWrapping = TextWrapping.Wrap, MaxWidth = 380, Margin = new Thickness(2, 6, 0, 0) };

        public SettingsWindow(string kind)
        {
            // 统一主题：自包含主题包（B 打底）+ 宿主字典（A 增强）
            global::DuotabUi.UiKit.MergeTheme(this);
            _kind = kind;
            _layers = LayerOps.LayerNames(out _);
            Title = kind == "手动切换" ? "图层手动切换" : kind == "自动切换" ? "图层自动切换" : kind;
            WindowStyle = WindowStyle.ToolWindow; ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight; WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false; Topmost = true;

            var c = Cfg.I;
            var root = new StackPanel { Margin = new Thickness(10) };
            switch (kind)
            {
                case "手动切换":
                    for (int i = 0; i < 5; i++) root.Children.Add(KeyRow(c.SdqhKey[i], Combo(c.SdqhLayer[i])));
                    Note(root, "1.设置快捷键切换到指定的图层", "2.先选对象再按快捷键，则把对象移到该图层（需 PICKFIRST=1）");
                    break;
                case "一键显示":
                    for (int i = 0; i < 4; i++) root.Children.Add(ListRow(c.YjxsKey[i], c.YjxsLayers[i]));
                    Note(root, "1.设置快捷键显示指定的图层，其余图层全部关闭", "2.多个图层用逗号分隔，点 + 从列表添加");
                    break;
                case "一键关闭":
                    for (int i = 0; i < 4; i++) root.Children.Add(ListRow(c.YjgbKey[i], c.YjgbLayers[i]));
                    Note(root, "1.设置快捷键关闭指定的图层，其余图层全部显示", "2.多个图层用逗号分隔，点 + 从列表添加");
                    break;
                case "自动切换":
                    _on = new CheckBox { Content = "启用", IsChecked = c.AutoOn, Margin = new Thickness(2, 0, 0, 6) };
                    root.Children.Add(_on);
                    root.Children.Add(LabelRow("文本 →", Combo(c.AutoText)));
                    root.Children.Add(LabelRow("标注 →", Combo(c.AutoDim)));
                    root.Children.Add(LabelRow("填充 →", Combo(c.AutoHatch)));
                    Note(root, "1.绘图时自动将文本、标注、填充放入指定图层", "2.如果你使用了其它图层自动切换工具，建议禁用");
                    break;
                case "图层归正":
                    root.Children.Add(LabelRow("文本 →", Combo(c.GzText)));
                    root.Children.Add(LabelRow("标注 →", Combo(c.GzDim)));
                    root.Children.Add(LabelRow("填充 →", Combo(c.GzHatch)));
                    Note(root, "1.将文本、标注、填充放入指定图层（留空=不处理）", "2.使用前请先解锁、解冻所有图层");
                    break;
            }

            var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
            var ok = new Button { Content = kind == "图层归正" ? "确定并执行" : "确定", MinWidth = 72, Height = 24, Margin = new Thickness(4, 0, 0, 0), IsDefault = true };
            var cancel = new Button { Content = "取消", MinWidth = 72, Height = 24, Margin = new Thickness(4, 0, 0, 0), IsCancel = true };
            ok.Click += (s, e) => { try { Apply(); } catch (Exception ex) { Trace.Log("设置保存异常", ex); } };
            bar.Children.Add(ok); bar.Children.Add(cancel);
            root.Children.Add(_err);
            root.Children.Add(bar);
            Content = root;
        }

        private void Apply()
        {
            var c = Cfg.I;
            string[] K() => _keys.Select(t => t.Text.Trim().ToUpperInvariant()).ToArray();
            string[] V() => _vals.Select(Val).ToArray();
            if (_keys.Count > 0)
            {
                var ks = K();
                var mine = new HashSet<string>(Enumerable.Range(0, ks.Length).Select(i => "KEY:" + _kind + i));
                var seen = new HashSet<string>();
                for (int i = 0; i < ks.Length; i++)
                {
                    if (ks[i].Length == 0) continue;
                    if (!seen.Add(ks[i])) { _err.Text = $"快捷键 {ks[i]} 在本页重复。未修改。"; return; }
                    var why = LayerToolsClass.CheckConflict(ks[i], "KEY:" + _kind + i, mine);
                    if (why != null) { _err.Text = $"第 {i + 1} 行快捷键与 {why} 冲突：{ks[i]}。未修改。"; return; }
                }
            }
            switch (_kind)
            {
                case "手动切换": c.SdqhKey = K(); c.SdqhLayer = V(); break;
                case "一键显示": c.YjxsKey = K(); c.YjxsLayers = V(); break;
                case "一键关闭": c.YjgbKey = K(); c.YjgbLayers = V(); break;
                case "自动切换": { var v = V(); c.AutoOn = _on.IsChecked == true; c.AutoText = v[0]; c.AutoDim = v[1]; c.AutoHatch = v[2]; break; }
                case "图层归正": { var v = V(); c.GzText = v[0]; c.GzDim = v[1]; c.GzHatch = v[2]; break; }
            }
            c.Save();
            LayerToolsClass.RegisterAll();
            Close();
            if (_kind == "自动切换") LayerToolsClass.Request("AUTOAPPLY");
            else if (_kind == "图层归正") LayerToolsClass.Request("图层归正");
        }

        private static string Val(Control v) => v is ComboBox cb ? (cb.Text ?? "").Trim() : (((TextBox)v).Text ?? "").Trim();

        private ComboBox Combo(string v) => new ComboBox
        { IsEditable = true, Width = 200, ItemsSource = _layers, Text = v ?? "", Margin = new Thickness(2) };

        private UIElement KeyRow(string key, Control val)
        {
            var tb = new TextBox { Text = key ?? "", Width = 44, Margin = new Thickness(2), CharacterCasing = CharacterCasing.Upper, VerticalContentAlignment = VerticalAlignment.Center };
            _keys.Add(tb); _vals.Add(val);
            return Row("快捷键:", tb, val);
        }

        private UIElement ListRow(string key, string list)
        {
            var tb = new TextBox { Text = list ?? "", Width = 260, Margin = new Thickness(2), VerticalContentAlignment = VerticalAlignment.Center };
            var add = new Button { Content = "+", Width = 24, Margin = new Thickness(2), ToolTip = "从图层列表添加" };
            add.Click += (s, e) =>
            {
                var menu = new ContextMenu { PlacementTarget = add, MaxHeight = 420 };
                foreach (var n in _layers)
                {
                    var mi = new MenuItem { Header = n }; var name = n;
                    mi.Click += (s2, e2) => tb.Text = string.IsNullOrWhiteSpace(tb.Text) ? name : tb.Text.TrimEnd(',', ' ') + "," + name;
                    menu.Items.Add(mi);
                }
                menu.IsOpen = true;
            };
            var keyTb = new TextBox { Text = key ?? "", Width = 44, Margin = new Thickness(2), CharacterCasing = CharacterCasing.Upper, VerticalContentAlignment = VerticalAlignment.Center };
            _keys.Add(keyTb); _vals.Add(tb);
            return Row("快捷键:", keyTb, tb, add);
        }

        private UIElement LabelRow(string label, Control val) { _vals.Add(val); return Row(label, val); }

        private static UIElement Row(string label, params UIElement[] els)
        {
            var p = new StackPanel { Orientation = Orientation.Horizontal };
            p.Children.Add(new TextBlock { Text = label, Width = 52, VerticalAlignment = VerticalAlignment.Center });
            foreach (var e in els) p.Children.Add(e);
            return p;
        }

        private static void Note(Panel root, params string[] lines)
        {
            var sp = new StackPanel { Margin = new Thickness(2, 8, 0, 0) };
            foreach (var l in lines) sp.Children.Add(new TextBlock { Text = l, Foreground = Brushes.Gray });
            root.Children.Add(sp);
        }
    }

    // ========================================================================
    //  Duotab 设置页：面板 + 每个按钮的快捷命令（各自「应用」，行内反馈）
    // ========================================================================
    public class LayerSettingsView : UserControl
    {
        public LayerSettingsView()
        {
            // 统一主题：自包含主题包（B 打底）+ 宿主字典（A 增强）
            global::DuotabUi.UiKit.MergeTheme(this);
            var sp = new StackPanel { Margin = new Thickness(8) };
            sp.Children.Add(new TextBlock
            {
                Text = "快捷命令（留空 = 不设）。点「应用」时检查与 CAD 命令、LISP、acad.pgp 及本插件其它命令的冲突，有冲突不修改。",
                Foreground = Brushes.Gray, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6)
            });
            foreach (var x in LayerToolsClass.Slots().Where(v => !v.slot.StartsWith("KEY:")))
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1, 0, 1) };
                row.Children.Add(new TextBlock { Text = x.label, Width = 110, VerticalAlignment = VerticalAlignment.Center });
                var tb = new TextBox { Text = LayerToolsClass.Norm(x.name), Width = 100, CharacterCasing = CharacterCasing.Upper, VerticalContentAlignment = VerticalAlignment.Center };
                var btn = new Button { Content = "应用", MinWidth = 52, Margin = new Thickness(4, 0, 0, 0) };
                var st = new TextBlock { Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                var slot = x.slot;
                btn.Click += (o, e) =>
                {
                    try { bool ok = LayerToolsClass.ApplySlot(slot, tb.Text, out var m); st.Text = m; st.Foreground = ok ? Brushes.Green : Brushes.Red; }
                    catch (Exception ex) { Trace.Log("应用异常", ex); st.Text = "应用失败：" + ex.Message; st.Foreground = Brushes.Red; }
                };
                row.Children.Add(tb); row.Children.Add(btn); row.Children.Add(st);
                sp.Children.Add(row);
            }
            sp.Children.Add(new TextBlock
            {
                Text = "手动切换 / 一键显示 / 一键关闭 的分组快捷键，在面板上对应按钮的设置窗口里设置（确定时同样检查冲突）。",
                Foreground = Brushes.Gray, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0)
            });
            Content = new ScrollViewer { Content = sp, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 560 };
        }
    }

    internal static class IconFactory
    {
        private static DrawingGroup _g; private static ImageSource _img;
        public static DrawingGroup Drawing { get { Ensure(); return _g; } }
        public static ImageSource Create() { Ensure(); return _img; }
        private static void Ensure()
        {
            if (_g != null) return;
            var g = new DrawingGroup();
            Add(g, "M2,4 L22,4 L18,9 L-2,9 Z", "#9CC8F0");
            Add(g, "M2,10 L22,10 L18,15 L-2,15 Z", "#4A90D9");
            Add(g, "M2,16 L22,16 L18,21 L-2,21 Z", "#2C6CB0");
            Add(g, "M14,12 m-4,0 a4,4 0 1,0 8,0 a4,4 0 1,0 -8,0", "#FFFFFF");
            g.Freeze(); _g = g;
            var i = new DrawingImage(g); i.Freeze(); _img = i;
        }
        private static void Add(DrawingGroup g, string data, string color)
        {
            var br = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)); br.Freeze();
            var d = new GeometryDrawing { Geometry = Geometry.Parse(data), Brush = br, Pen = new Pen(Brushes.DimGray, 0.8) };
            d.Freeze(); g.Children.Add(d);
        }
    }
}
