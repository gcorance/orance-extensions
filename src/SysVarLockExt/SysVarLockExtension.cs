// ============================================================================
//  SysVarLockExt —— 系统变量锁定（Duotab .dtx 扩展）
//
//  · 锁定任意系统变量：被任何途径修改（命令行/OPTIONS/LISP/其他插件）后，
//    在 Idle 时自动改回锁定值，命令行提示。只能在本扩展设置页调整。
//  · 文档创建/切换、扩展加载时重新应用全部锁定值。
//  · UNDO 编组守护：每个命令结束后检查 UNDOCTL，若仍有未关闭的编组
//    （UNDOCTL & 8），空闲时自动 UNDO 结束，并提示是哪个命令留下的。
//  · 不注册任何命令。设置：%LocalAppData%\SysVarLockExt\settings.json
// ============================================================================

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Autodesk.AutoCAD.ApplicationServices;
using Duotab.Class;
using Duotab.FucPackage;
using Duotab.ViewModel;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;
using Exception = System.Exception;

namespace SysVarLockExt
{
    // ------------------------------------------------------------------ Trace
    internal static class Trace
    {
        private static readonly string P = Path.Combine(Path.GetTempPath(), "SysVarLockExt_trace.log");
        public static void Log(string msg, Exception ex = null)
        {
            try
            {
                File.AppendAllText(P, $"{DateTime.Now:HH:mm:ss.fff}  {msg}" +
                    (ex != null ? $"\n    {ex}" : "") + "\n", System.Text.Encoding.UTF8);
            }
            catch { }
        }
    }

    // ------------------------------------------------------------------ 设置
    [DataContract]
    public class LockItem
    {
        [DataMember] public string Name { get; set; }
        [DataMember] public string Value { get; set; }
        [DataMember] public bool Locked { get; set; } = true;
    }

    [DataContract]
    public class LockSettings
    {
        [DataMember] public List<LockItem> Items { get; set; } = new List<LockItem>();
        [DataMember] public bool UndoGuard { get; set; } = true;

        public static string DefaultPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SysVarLockExt", "settings.json");

        public static LockSettings CreateDefault() => new LockSettings
        {
            Items = new List<LockItem>
            {
                new LockItem { Name = "PICKFIRST",  Value = "1" },
                new LockItem { Name = "DBLCLKEDIT", Value = "1" },
            },
        };

        public static LockSettings Load(string path)
        {
            try
            {
                if (!File.Exists(path)) return CreateDefault();
                using (var fs = File.OpenRead(path))
                {
                    var s = (LockSettings)new DataContractJsonSerializer(typeof(LockSettings)).ReadObject(fs);
                    if (s.Items == null) s.Items = new List<LockItem>();
                    s.Items.RemoveAll(i => i == null || string.IsNullOrWhiteSpace(i.Name));
                    return s;
                }
            }
            catch (Exception ex) { Trace.Log("Load 设置失败，使用默认", ex); return CreateDefault(); }
        }

        public void Save(string path)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                using (var fs = File.Create(path))
                    new DataContractJsonSerializer(typeof(LockSettings)).WriteObject(fs, this);
            }
            catch (Exception ex) { Trace.Log("Save 设置失败", ex); }
        }
    }

    // ------------------------------------------------------------------ 引擎
    internal static class LockEngine
    {
        public static LockSettings Settings = new LockSettings();
        private static readonly HashSet<string> _pending = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, int> _fightCount = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private static bool _applying;
        private static bool _hooked;
        private static bool _reapplyAll;
        // UNDO 守护
        private static string _undoSuspect;
        private static bool _undoCheck;

        public static void Hook()
        {
            if (_hooked) return;
            AcApp.SystemVariableChanged += OnSysVarChanged;
            AcApp.Idle += OnIdle;
            var dm = AcApp.DocumentManager;
            dm.DocumentCreated += (s, e) => { _reapplyAll = true; HookDoc(e.Document); };
            dm.DocumentActivated += (s, e) => { _reapplyAll = true; };
            foreach (Document d in dm) HookDoc(d);
            _hooked = true;
            _reapplyAll = true;
            Trace.Log("引擎挂接完成");
        }

        public static void Unhook()
        {
            if (!_hooked) return;
            try { AcApp.SystemVariableChanged -= OnSysVarChanged; } catch { }
            try { AcApp.Idle -= OnIdle; } catch { }
            try { foreach (Document d in AcApp.DocumentManager) UnhookDoc(d); } catch { }
            _hooked = false;
        }

        private static void HookDoc(Document d)
        {
            if (d == null) return;
            try { d.CommandEnded -= OnCmdEnded; d.CommandEnded += OnCmdEnded; } catch { }
            try { d.CommandCancelled -= OnCmdEnded; d.CommandCancelled += OnCmdEnded; } catch { }
            try { d.CommandFailed -= OnCmdEnded; d.CommandFailed += OnCmdEnded; } catch { }
        }

        private static void UnhookDoc(Document d)
        {
            try { d.CommandEnded -= OnCmdEnded; d.CommandCancelled -= OnCmdEnded; d.CommandFailed -= OnCmdEnded; } catch { }
        }

        public static void RequestReapply() => _reapplyAll = true;

        private static LockItem Find(string name) =>
            Settings.Items.FirstOrDefault(i => i.Locked && string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase));

        // ---- 事件里只记账，不改变量（避免重入）----
        private static void OnSysVarChanged(object sender, SystemVariableChangedEventArgs e)
        {
            try
            {
                if (_applying) return;
                if (Find(e.Name) != null) lock (_pending) _pending.Add(e.Name);
            }
            catch (Exception ex) { Trace.Log("SysVarChanged 异常", ex); }
        }

        private static void OnCmdEnded(object sender, CommandEventArgs e)
        {
            try
            {
                if (!Settings.UndoGuard) return;
                if (string.Equals(e.GlobalCommandName, "UNDO", StringComparison.OrdinalIgnoreCase)) return;
                _undoSuspect = e.GlobalCommandName;
                _undoCheck = true;
            }
            catch (Exception ex) { Trace.Log("CommandEnded 异常", ex); }
        }

        // ---- Idle：安全上下文，真正执行恢复 ----
        private static void OnIdle(object sender, EventArgs e)
        {
            try
            {
                var doc = AcApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return;
                if (!string.IsNullOrEmpty(doc.CommandInProgress)) return;

                List<string> names;
                if (_reapplyAll)
                {
                    _reapplyAll = false;
                    lock (_pending) _pending.Clear();
                    ApplyAll(doc, false);
                }
                lock (_pending) { names = _pending.ToList(); _pending.Clear(); }
                foreach (var n in names) Restore(doc, n, true);

                if (_undoCheck)
                {
                    _undoCheck = false;
                    CheckUndo(doc);
                }
            }
            catch (Exception ex) { Trace.Log("Idle 异常", ex); }
        }

        public static void ApplyAll(Document doc, bool report)
        {
            foreach (var it in Settings.Items.Where(i => i.Locked).ToList())
                Restore(doc, it.Name, report);
        }

        private static void Restore(Document doc, string name, bool report)
        {
            var it = Find(name);
            if (it == null) return;
            try
            {
                object cur = AcApp.GetSystemVariable(it.Name);
                if (!TryConvert(it.Value, cur, out object target)) return;
                if (ValueEquals(cur, target)) return;

                // 防拉锯：同一变量短时间内被反复改，超 20 次后只记日志
                _fightCount.TryGetValue(it.Name, out int c);
                _fightCount[it.Name] = ++c;
                if (c == 20) Trace.Log($"警告：{it.Name} 被反复修改，可能有程序在争夺该变量");

                _applying = true;
                try { AcApp.SetSystemVariable(it.Name, target); }
                finally { _applying = false; }
                if (report)
                    Write(doc, $"\n[锁参] {it.Name} 已锁定为 {it.Value}（被改为 {cur}，已恢复）。如需修改请到 Duotab 扩展设置页。");
                Trace.Log($"恢复 {it.Name}: {cur} → {it.Value}");
            }
            catch (Exception ex) { Trace.Log("Restore " + name + " 失败", ex); }
        }

        private static void CheckUndo(Document doc)
        {
            try
            {
                int undoctl = Convert.ToInt32(AcApp.GetSystemVariable("UNDOCTL"));
                if ((undoctl & 1) == 0 || (undoctl & 8) == 0) return;   // UNDO 未启用 或 无未关编组
                string who = _undoSuspect ?? "未知";
                Trace.Log($"发现未关闭的 UNDO 编组，UNDOCTL={undoctl}，来源命令={who}");
                Write(doc, $"\n[锁参] 检测到命令 {who} 留下未关闭的 UNDO 编组，已自动关闭。");
                doc.SendStringToExecute("_.UNDO _E ", true, false, false);
            }
            catch (Exception ex) { Trace.Log("CheckUndo 异常", ex); }
        }

        private static void Write(Document doc, string msg)
        {
            try { doc.Editor.WriteMessage(msg); } catch { }
        }

        // ---- 类型适配：按当前值类型转换锁定值 ----
        public static bool TryConvert(string s, object cur, out object v)
        {
            v = null;
            s = (s ?? "").Trim();
            try
            {
                switch (cur)
                {
                    case short _: v = Convert.ToInt16(double.Parse(s, System.Globalization.CultureInfo.InvariantCulture)); return true;
                    case int _: v = Convert.ToInt32(double.Parse(s, System.Globalization.CultureInfo.InvariantCulture)); return true;
                    case double _: v = double.Parse(s, System.Globalization.CultureInfo.InvariantCulture); return true;
                    case string _: v = s; return true;
                    default: return false;   // 点坐标等暂不支持
                }
            }
            catch { return false; }
        }

        private static bool ValueEquals(object a, object b)
        {
            if (a is double da && b is double db) return Math.Abs(da - db) <= Math.Max(1e-9, Math.Abs(db) * 1e-6);
            if (a is string sa && b is string sb) return string.Equals(sa, sb, StringComparison.OrdinalIgnoreCase);
            return Equals(a, b);
        }

        public static string CurrentText(string name)
        {
            try
            {
                var v = AcApp.GetSystemVariable(name);
                if (v is double d) return d.ToString("G12", System.Globalization.CultureInfo.InvariantCulture);
                return v?.ToString() ?? "";
            }
            catch { return null; }
        }
    }

    // ------------------------------------------------------------------ 图标：挂锁 + 滑块开关（内置矢量）
    internal static class LockIconFactory
    {
        private static DrawingGroup _group;
        private static ImageSource _image;

        public static DrawingGroup Drawing { get { Ensure(); return _group; } }
        public static ImageSource Create() { Ensure(); return _image; }

        private static void Ensure()
        {
            if (_group != null) return;
            var g = new DrawingGroup();
            // 24×24 画布占位（保证缩放一致）
            Add(g, "M0,0 L24,0 L24,24 L0,24 Z", null, null, 0);
            // 锁梁（U 形）
            Add(g, "M7,11 L7,7.5 A5,5 0 0 1 17,7.5 L17,11", null, "#5A6B7D", 2.2);
            // 锁体
            Add(g, "M4.5,11 L19.5,11 A1.5,1.5 0 0 1 21,12.5 L21,20.5 A1.5,1.5 0 0 1 19.5,22 L4.5,22 A1.5,1.5 0 0 1 3,20.5 L3,12.5 A1.5,1.5 0 0 1 4.5,11 Z", "#0063B1", null, 0);
            // 锁体内滑块开关（白轨 + 蓝块，寓意参数锁定）
            Add(g, "M7.5,14.5 L16.5,14.5 A2,2 0 0 1 16.5,18.5 L7.5,18.5 A2,2 0 0 1 7.5,14.5 Z", "#FFFFFF", null, 0);
            Add(g, "M14.5,16.5 m-1.4,0 a1.4,1.4 0 1 0 2.8,0 a1.4,1.4 0 1 0 -2.8,0", "#0063B1", null, 0);
            g.Freeze();
            _group = g;
            var img = new DrawingImage(g);
            img.Freeze();
            _image = img;
        }

        private static void Add(DrawingGroup g, string data, string fill, string stroke, double w)
        {
            var geo = Geometry.Parse(data);
            geo.Freeze();
            Brush b = fill != null ? new SolidColorBrush((Color)ColorConverter.ConvertFromString(fill)) : null;
            b?.Freeze();
            Pen p = null;
            if (stroke != null)
            {
                p = new Pen(new SolidColorBrush((Color)ColorConverter.ConvertFromString(stroke)), w)
                { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                p.Freeze();
            }
            if (b == null && p == null) p = new Pen(Brushes.Transparent, 0.01);
            var dg = new GeometryDrawing { Geometry = geo, Brush = b, Pen = p };
            dg.Freeze();
            g.Children.Add(dg);
        }
    }

    // ------------------------------------------------------------------ 扩展入口
    public class SysVarLockClass : IDTExtension, INotifyPropertyChanged
    {
        private static int _live;
        private static SysVarLockClass _current;
        internal static SysVarLockClass Current => _current;

        public SysVarLockClass()
        {
            _live++; _current = this;
            Trace.Log("================ 新实例 ctor ================");
            try
            {
                LockEngine.Settings = LockSettings.Load(LockSettings.DefaultPath);
                if (Duotab.DocumentTab.DocumentTab.DocWindow != null)
                    Duotab.DocumentTab.DocumentTab.DocWindow.Dispatcher.Invoke(Initial);
                else Initial();
            }
            catch (Exception ex) { Trace.Log("ctor 异常", ex); }
        }

        private void Initial()
        {
            try { LockEngine.Hook(); }
            catch (Exception ex) { Trace.Log("Initial 异常", ex); }
        }

        public void Dispose()
        {
            _live--;
            Trace.Log($"Dispose (_live={_live})");
            if (_live <= 0) { LockEngine.Unhook(); _current = null; }
        }

        internal LockSettings GetSettings() => LockEngine.Settings = LockSettings.Load(LockSettings.DefaultPath);

        internal void ApplySettings(LockSettings s)
        {
            LockEngine.Settings = s ?? new LockSettings();
            s.Save(LockSettings.DefaultPath);
            LockEngine.RequestReapply();   // 下次 Idle 写入新锁定值（安全上下文）
        }

        // ---- IDTExtension 元数据 ----
        public string Guid => "3B8D61F2-7A4C-4E95-B0D3-9C2F5E18A7D4";
        public Version LimitedVersion => new Version("4.0.0.0");
        public Version Version => new Version("1.0.0.0");
        public string Name => "系统变量锁定";
        public string Description => "锁定 PICKFIRST/DBLCLKEDIT 等变量，并守护 UNDO 编组";
        public string Author => "OranceTools";
        public string Copyright => "Ⓒ2026";
        public string Url => "";

        public UserControl HeaderView => null;
        public UserControl SettingView => new LockSettingsView(this);
        public RelayCommand Command => new RelayCommand((Action)delegate { });

        public ImageSource Icon => LockIconFactory.Create();
        public DrawingGroup IconDrawing => LockIconFactory.Drawing;
        public string IconText { get; set; } = "锁";
        public string DxtFilePath { get; set; }
        public string Date { get; set; } = "2026/11/26";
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
}
