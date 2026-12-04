// ============================================================================
//  ColumnDimExt —— 柱定位标注（仿 探索者 TSSD「柱定位」）v1.0
//
//  命令（"Duotab" 组，CommandFlags 0）：
//    ZDW      打开面板（WPF，只收集参数）
//    ZDWEXEC  命令上下文执行（取 static Pending：开始标注 / 拾取柱图层 / 拾取轴线图层）
//
//  链路（dev-spec §4）：面板只收集 → static Pending → CommandClick.SendCommand(ZDWEXEC)
//  → 命令回调里 GetEntity/GetSelection → 生成 RotatedDimension。
//  设置：%LocalAppData%\ColumnDimExt\settings.json
//  打包：python pack_dtx.py bin/Release/ColumnDimExt.dll ColumnDim.dtx
// ============================================================================

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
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
using ImageSource = System.Windows.Media.ImageSource;
using DrawingGroup = System.Windows.Media.DrawingGroup;

namespace ColumnDimExt
{
    // ========================================================================
    //  Trace：%TEMP%\ColumnDimExt_trace.log
    // ========================================================================
    internal static class Trace
    {
        private static readonly string LogPath =
            System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ColumnDimExt_trace.log");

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
    //  设置
    // ========================================================================
    [DataContract]
    public class ColumnDimSettings
    {
        // v1.3：取消标注颜色（ColorIndex），尺寸颜色保持 ByLayer / 样式默认。
        /// <summary>标注后自动调用 DimAvoid 尺寸避让（未安装时忽略）。</summary>
        [DataMember] public bool AutoAvoid { get; set; } = true;
        // v1.1：取消 H/d（TextHeight/Offset），旧 settings.json 中的这两个字段反序列化时忽略。
        [DataMember] public string DimStyle { get; set; } = "";
        [DataMember] public string ColumnLayers { get; set; } = "COLU,S-通用-钢柱";
        [DataMember] public string AxisLayers { get; set; } = "AXIS,网格,轴线,S-通用-轴网";
        /// <summary>0 = 逐点定位，1 = 外围定位。</summary>
        [DataMember] public int Mode { get; set; } = 0;
        [DataMember] public bool SkipCentered { get; set; } = true;
        /// <summary>1 一边 / 2 两边 / 3 三边 / 4 全标。</summary>
        [DataMember] public int Sides { get; set; } = 2;
        /// <summary>v1.5 标注方向：0 左下 / 1 右下 / 2 左上 / 3 右上（仅逐点定位）。</summary>
        [DataMember] public int Dir { get; set; } = 0;
        // ---- v1.6 圆柱页（旧配置缺字段时反序列化为默认：启用 / 沿用柱子图层 / 圆形 / 直径）----
        // v1.7：删除 CircleOff（圆柱始终识别标注）与 CircleDimKind（不再标直径/半径），旧配置字段忽略。
        /// <summary>圆柱图层，留空 = 沿用柱子图层。</summary>
        [DataMember] public string CircleLayers { get; set; } = "";
        /// <summary>0 = 圆心（圆心到轴线距离），1 = 外边缘（按外接方形同方柱规则）。</summary>
        [DataMember] public int CircleMode { get; set; }

        /// <summary>标注所在图层。</summary>
        [DataMember] public string DimLayer { get; set; } = "DIM_COLU";

        public static string DefaultPath
        {
            get
            {
                string dir = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ColumnDimExt");
                Directory.CreateDirectory(dir);
                return System.IO.Path.Combine(dir, "settings.json");
            }
        }

        public ColumnDimSettings Clone() => (ColumnDimSettings)MemberwiseClone();

        public void Save(string path)
        {
            try
            {
                using (var ms = new MemoryStream())
                {
                    new DataContractJsonSerializer(typeof(ColumnDimSettings)).WriteObject(ms, this);
                    File.WriteAllText(path, Encoding.UTF8.GetString(ms.ToArray()), Encoding.UTF8);
                }
            }
            catch (Exception ex) { Trace.Log("Save 设置失败", ex); }
        }

        public static ColumnDimSettings Load(string path)
        {
            ColumnDimSettings s = null;
            try
            {
                if (File.Exists(path))
                    using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(File.ReadAllText(path, Encoding.UTF8))))
                        s = (ColumnDimSettings)new DataContractJsonSerializer(typeof(ColumnDimSettings)).ReadObject(ms);
            }
            catch { s = null; }
            if (s == null) s = new ColumnDimSettings();
            if (s.Sides < 1 || s.Sides > 4) s.Sides = 2;
            if (s.Dir < 0 || s.Dir > 3) s.Dir = 0;
            if (s.CircleLayers == null) s.CircleLayers = "";
            if (s.CircleMode != 1) s.CircleMode = 0;
            if (s.Mode != 1) s.Mode = 0;
            if (s.ColumnLayers == null) s.ColumnLayers = "COLU,S-通用-钢柱";
            if (s.AxisLayers == null) s.AxisLayers = "AXIS,网格,轴线,S-通用-轴网";
            if (string.IsNullOrWhiteSpace(s.DimLayer)) s.DimLayer = "DIM_COLU";
            if (s.DimStyle == null) s.DimStyle = "";
            return s;
        }
    }

    public enum PendingKind { Run, PickColumnLayer, PickAxisLayer, PickCircleLayer }

    public class PendingRequest
    {
        public PendingKind Kind;
        public ColumnDimSettings Settings;
        public ColumnDimWindow Window;
    }

    // ========================================================================
    //  扩展入口
    // ========================================================================
    public class ColumnDimClass : IDTExtension, INotifyPropertyChanged
    {
        private static int _live;
        private static ColumnDimClass _current;
        private static void ShowCmd() => _current?.ShowPanel();
        private static void ExecCmd() => _current?.RunPending();

        internal const string ShowCommand = "ZDW";
        internal const string ExecCommand = "ZDWEXEC";

        public static PendingRequest Pending;
        private static ColumnDimWindow _window;
        private static bool _dispHooked;

        internal static readonly string SettingsPath = ColumnDimSettings.DefaultPath;
        internal static ColumnDimSettings Settings = new ColumnDimSettings();

        public ColumnDimClass()
        {
            _live++; _current = this;
            Trace.Log("================ 新实例 ctor ================");
            try { Settings = ColumnDimSettings.Load(SettingsPath); } catch (Exception ex) { Trace.Log("Load", ex); }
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
                Utils.AddCommand("Duotab", ShowCommand, ShowCommand, (CommandFlags)0, new CommandCallback(ShowCmd));
                Utils.AddCommand("Duotab", ExecCommand, ExecCommand, (CommandFlags)0, new CommandCallback(ExecCmd));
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
                try { Utils.RemoveCommand("Duotab", ShowCommand); } catch { }
                try { Utils.RemoveCommand("Duotab", ExecCommand); } catch { }
                try { var w = _window; _window = null; w?.Dispatcher.Invoke(() => w.Close()); } catch { }
                _current = null;
            }
        }

        // ---------------- ZDW：面板 ----------------
        private void ShowPanel()
        {
            try
            {
                var doc = AcApp.DocumentManager.MdiActiveDocument;
                Settings = ColumnDimSettings.Load(SettingsPath);
                List<string> styles = new List<string>();
                string cur = "";
                if (doc != null)
                {
                    try { styles = ColumnDimEngine.DimStyleNames(doc.Database, out cur); }
                    catch (Exception ex) { Trace.Log("读标注样式", ex); }
                }
                string def = Settings.DimStyle;
                if (string.IsNullOrEmpty(def) || !styles.Contains(def, StringComparer.OrdinalIgnoreCase))
                    def = styles.FirstOrDefault(n => n.Equals("TSSD_100_100", StringComparison.OrdinalIgnoreCase)) ?? cur;

                if (!_dispHooked && System.Windows.Threading.Dispatcher.CurrentDispatcher != null)
                {
                    _dispHooked = true;
                    System.Windows.Threading.Dispatcher.CurrentDispatcher.UnhandledException += (s, e) =>
                    {
                        if (e.Exception != null && e.Exception.StackTrace != null &&
                            e.Exception.StackTrace.Contains("ColumnDimExt"))
                        {
                            Trace.Log("Dispatcher 未处理异常", e.Exception);
                            e.Handled = true;
                        }
                    };
                }

                if (_window != null)
                {
                    try { _window.Close(); } catch { }
                    _window = null;
                }
                List<string> layers = new List<string>(), lsLayers = new List<string>();
                if (doc != null)
                {
                    try { layers = ColumnDimEngine.LayerNames(doc.Database, out lsLayers); }
                    catch (Exception ex) { Trace.Log("读图层", ex); }
                }
                bool avoid = ColumnDimEngine.DimAvoidAssembly() != null;
                var w = new ColumnDimWindow(Settings.Clone(), styles, def, layers, lsLayers, avoid);
                w.Closed += (s, e) => { if (_window == w) _window = null; };
                _window = w;
                try { AcApp.ShowModelessWindow(w); }
                catch { w.Show(); }
                Trace.Log("面板已显示");
            }
            catch (Exception ex) { Trace.Log("ShowPanel 异常", ex); }
        }

        /// <summary>面板回调：只存请求，SendCommand 把控制权交回 CAD。</summary>
        internal static void Request(PendingKind kind, ColumnDimSettings s, ColumnDimWindow w)
        {
            try
            {
                Settings = s.Clone();
                Settings.Save(SettingsPath);
                Pending = new PendingRequest { Kind = kind, Settings = s.Clone(), Window = w };
                Trace.Log("Request " + kind);
                CommandClick.SendCommand(ExecCommand, true);
            }
            catch (Exception ex) { Trace.Log("Request 异常", ex); }
        }

        // ---------------- ZDWEXEC：命令上下文 ----------------
        private void RunPending()
        {
            var req = Pending; Pending = null;
            Document doc = null;
            try
            {
                doc = AcApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return;
                if (req == null)
                {
                    req = new PendingRequest { Kind = PendingKind.Run, Settings = ColumnDimSettings.Load(SettingsPath) };
                }
                var ed = doc.Editor;
                switch (req.Kind)
                {
                    case PendingKind.PickColumnLayer:
                    case PendingKind.PickAxisLayer:
                    case PendingKind.PickCircleLayer:
                        {
                            int target = req.Kind == PendingKind.PickAxisLayer ? 1 : req.Kind == PendingKind.PickCircleLayer ? 2 : 0;
                            bool axis = target == 1;
                            var opt = new PromptNestedEntityOptions(target == 1 ? "\n点选轴线取其图层：" : target == 2 ? "\n点选圆柱取其图层：" : "\n点选柱子取其图层：");
                            var r = ed.GetNestedEntity(opt);
                            if (r.Status != PromptStatus.OK) return;
                            string layer;
                            using (var tr = doc.Database.TransactionManager.StartTransaction())
                            {
                                var ent = (Entity)tr.GetObject(r.ObjectId, OpenMode.ForRead);
                                layer = ent.Layer;
                                if (string.Equals(layer, "0", StringComparison.OrdinalIgnoreCase))
                                {
                                    // 随块：图层 0 的子实体按所在块参照图层（GetContainers 由内到外）
                                    foreach (var cid in r.GetContainers())
                                    {
                                        var cont = tr.GetObject(cid, OpenMode.ForRead) as Entity;
                                        if (cont != null && !string.Equals(cont.Layer, "0", StringComparison.OrdinalIgnoreCase)) { layer = cont.Layer; break; }
                                    }
                                }
                                tr.Commit();
                            }
                            ed.WriteMessage("\n已拾取图层：" + layer);
                            var w = req.Window;
                            if (w != null)
                                w.Dispatcher.BeginInvoke(new Action(() => { try { w.AppendLayer(target, layer); } catch (Exception ex) { Trace.Log("AppendLayer", ex); } }));
                            break;
                        }
                    default:
                        using (doc.LockDocument())
                        {
                            string msg = ColumnDimEngine.Run(doc, req.Settings);
                            ed.WriteMessage("\n" + msg);
                        }
                        break;
                }
            }
            catch (Exception ex)
            {
                Trace.Log("RunPending 异常", ex);
                try { doc?.Editor.WriteMessage("\n柱定位执行失败：" + ex.Message); } catch { }
            }
        }

        // ---------------- IDTExtension 其余成员 ----------------
        public string Guid => "3B8F6D21-74C9-4E0A-9A52-C1D7E8F40B93";
        public Version LimitedVersion => new Version("4.0.0.0");
        public Version Version => new Version("1.0.0.0");
        public string Name => "柱定位";
        public string Description => "柱定位标注（仿 TSSD 柱定位）：逐点/外围定位，命令 ZDW";
        public string Author => "OranceTools";
        public string Copyright => "Ⓒ2026";
        public string Url => "";
        public System.Windows.Controls.UserControl HeaderView => null;
        public System.Windows.Controls.UserControl SettingView => null;
        public RelayCommand Command => new RelayCommand((Action)delegate
        {
            try { CommandClick.SendCommand(ShowCommand, true); } catch { }
        });
        public string DxtFilePath { get; set; }
        public string Date { get; set; } = "2026/11/26";
        public bool IsEnabled { get; set; } = true;
        public ImageSource Icon => IconFactory.Create();
        public DrawingGroup IconDrawing => null;
        public string IconText { get; set; } = "柱定位";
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
    //  标注引擎
    // ========================================================================
    internal static class ColumnDimEngine
    {
        private struct AxisSeg { public double Pos, Min, Max; }

        /// <summary>本次生成的尺寸（供联动 DimAvoid / 高亮）。</summary>
        private static readonly List<ObjectId> _made = new List<ObjectId>();

        public static List<string> LayerNames(Database db, out List<string> layerState)
        {
            var cur = new List<string>();
            var ls = new List<string>();
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                foreach (ObjectId id in lt)
                {
                    var r = (LayerTableRecord)tr.GetObject(id, OpenMode.ForRead);
                    if (!r.IsDependent) cur.Add(r.Name);
                }
                // LayerState.dtx 的持久化：DWG 命名字典 ORANCE_LAYER_STATE，槽位 Xrecord LSLOT1..10，
                // code 1 = 槽名，code 3 = 图层名（随后 70/62/6/370 属性）
                try
                {
                    var nod = (DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead);
                    if (nod.Contains("ORANCE_LAYER_STATE"))
                    {
                        var d = (DBDictionary)tr.GetObject(nod.GetAt("ORANCE_LAYER_STATE"), OpenMode.ForRead);
                        var dimFirst = new List<string>(); var other = new List<string>();
                        foreach (DBDictionaryEntry e in d)
                        {
                            if (!(tr.GetObject(e.Value, OpenMode.ForRead) is Xrecord xr) || xr.Data == null) continue;
                            foreach (TypedValue tv in xr.Data.AsArray())
                                if (tv.TypeCode == 3 && tv.Value is string n && n.Length > 0)
                                {
                                    bool dim = n.IndexOf("DIM", StringComparison.OrdinalIgnoreCase) >= 0 || n.Contains("标注") || n.Contains("尺寸");
                                    var bag = dim ? dimFirst : other;
                                    if (!dimFirst.Contains(n, StringComparer.OrdinalIgnoreCase) && !other.Contains(n, StringComparer.OrdinalIgnoreCase)) bag.Add(n);
                                }
                        }
                        dimFirst.Sort(StringComparer.OrdinalIgnoreCase); other.Sort(StringComparer.OrdinalIgnoreCase);
                        ls.AddRange(dimFirst); ls.AddRange(other);
                    }
                }
                catch (Exception ex) { Trace.Log("读 LayerState 字典", ex); }
                tr.Commit();
            }
            cur.Sort(StringComparer.OrdinalIgnoreCase);
            layerState = ls;
            return cur;
        }

        /// <summary>DimAvoid 扩展程序集是否已由 Duotab 加载。</summary>
        public static System.Reflection.Assembly DimAvoidAssembly()
        {
            try
            {
                return AppDomain.CurrentDomain.GetAssemblies()
                    .FirstOrDefault(a => { try { return a.GetName().Name == "DimAvoidExt"; } catch { return false; } });
            }
            catch { return null; }
        }

        /// <summary>
        /// 联动 DimAvoid：反射调用 DimAvoidExt.DimAvoidEngine.AvoidIds(Document, IEnumerable&lt;ObjectId&gt;)
        /// （它自己的 Exec 命令走 GetSelection 会再次提示选择，故直接调引擎；
        ///  此处已在 ZDWEXEC 命令上下文内，同步调用无嵌套命令问题）。
        /// </summary>
        private static string TryAvoid(Document doc, List<ObjectId> ids)
        {
            var asm = DimAvoidAssembly();
            if (asm == null) return "未检测到 DimAvoid 扩展，跳过尺寸避让。";
            var t = asm.GetType("DimAvoidExt.DimAvoidEngine", false);
            var m = t?.GetMethod("AvoidIds", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static,
                                 null, new[] { typeof(Document), typeof(IEnumerable<ObjectId>) }, null);
            if (m == null) return "DimAvoid 版本不含 AvoidIds 入口，跳过尺寸避让。";
            try { return "避让：" + (m.Invoke(null, new object[] { doc, ids.ToArray() }) as string); }
            catch (System.Reflection.TargetInvocationException tie) { Trace.Log("DimAvoid.AvoidIds", tie.InnerException ?? tie); return "尺寸避让失败：" + (tie.InnerException ?? tie).Message; }
        }

        private static void Highlight(Editor ed, List<ObjectId> ids)
        {
            try
            {
                if (ids.Count == 0) return;
                if (Convert.ToInt32(AcApp.GetSystemVariable("PICKFIRST")) == 0) AcApp.SetSystemVariable("PICKFIRST", 1);
                ed.SetImpliedSelection(ids.ToArray());
                ed.UpdateScreen();
            }
            catch (Exception ex) { Trace.Log("Highlight", ex); }
        }

        private class Col
        {
            public double X1, Y1, X2, Y2;
            public double? Ax, Ay;   // 竖直轴 x / 水平轴 y
            public string Layer;     // v1.5：零散线合并按图层分组
            public bool IsCircle;    // v1.6：圆柱
            public bool BoxOnly;     // v1.6：椭圆/非正圆 → 只能按外边缘
            public double R;         // v1.6：圆柱半径
            public double Cx => (X1 + X2) / 2;
            public double Cy => (Y1 + Y2) / 2;
        }

        public static List<string> DimStyleNames(Database db, out string current)
        {
            var list = new List<string>();
            current = "";
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var dst = (DimStyleTable)tr.GetObject(db.DimStyleTableId, OpenMode.ForRead);
                foreach (ObjectId id in dst)
                {
                    var r = (DimStyleTableRecord)tr.GetObject(id, OpenMode.ForRead);
                    list.Add(r.Name);
                    if (id == db.Dimstyle) current = r.Name;
                }
                tr.Commit();
            }
            list.Sort(StringComparer.OrdinalIgnoreCase);
            return list;
        }

        // ---------- 图层匹配：逗号分隔，先精确后通配 ----------
        internal static bool LayerMatch(string layer, string patterns)
        {
            if (string.IsNullOrEmpty(layer) || string.IsNullOrWhiteSpace(patterns)) return false;
            layer = layer.Trim();
            foreach (var raw in patterns.Split(new[] { ',', '，', ';', '；', '、', ' ', '\t', '\u3000' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var p = raw.Trim();
                if (p.Length == 0) continue;
                if (string.Equals(layer, p, StringComparison.OrdinalIgnoreCase)) return true;
                int bar = layer.LastIndexOf('|');
                if (bar >= 0 && string.Equals(layer.Substring(bar + 1), p, StringComparison.OrdinalIgnoreCase)) return true;
                if (p.IndexOf('*') >= 0 || p.IndexOf('?') >= 0)
                {
                    string rx = "^" + Regex.Escape(p).Replace(@"\*", ".*").Replace(@"\?", ".") + "$";
                    try
                    {
                        if (Regex.IsMatch(layer, rx, RegexOptions.IgnoreCase)) return true;
                        int b2 = layer.LastIndexOf('|');
                        if (b2 >= 0 && Regex.IsMatch(layer.Substring(b2 + 1), rx, RegexOptions.IgnoreCase)) return true;
                    }
                    catch { }
                }
            }
            return false;
        }

        // ---------- 主入口 ----------
        public static string Run(Document doc, ColumnDimSettings s)
        {
            var db = doc.Database;
            var ed = doc.Editor;

            // 1) 标注样式 / 比例
            ObjectId styleId; double ds, exo, dli, txtH, gap;
            ResolveStyle(db, s.DimStyle, out styleId, out ds, out exo, out dli, out txtH, out gap);
            // 偏移全部取自标注样式（× DIMSCALE）：
            //   step = max(DIMDLI, DIMTXT + 2·DIMGAP)        —— 基线间距，至少容得下一行文字
            //   off  = (DIMEXO + step) × DIMSCALE            —— 第一排尺寸线距柱边
            //   row2 = off + step × DIMSCALE                 —— 第二排（柱总宽）
            if (dli <= 0) dli = 3.75;
            double step = Math.Max(dli, txtH + 2 * Math.Max(0, gap));
            double off = (Math.Max(0, exo) + step) * ds;
            double row2 = off + step * ds;
            Trace.Log($"style exo={exo} dli={dli} txt={txtH} gap={gap} ds={ds} off={off} row2={row2}");

            // 2) v1.2：统一框选（窗选/交叉），按柱子图层过滤
            var pso = new PromptSelectionOptions
            {
                MessageForAdding = s.Mode == 0 ? "\n框选要定位的柱子（逐根标注）：" : "\n框选要定位的柱子（只标外围）：",
            };
            // v1.4：不再用图层过滤器（块参照本身图层可能不是柱层），块内递归展开后按图层判定
            // v1.5 根因修复：上次标注结束 SetImpliedSelection(新尺寸) 残留为 PickFirst，
            // GetSelection 会不提示直接返回这批尺寸（尺寸被当“非柱”跳过 → 柱漏识别）。先清空预选。
            try { ed.SetImpliedSelection(new ObjectId[0]); } catch { }
            PromptSelectionResult sel = ed.GetSelection(pso);
            if (sel.Status != PromptStatus.OK) return "已取消（未选中柱子图层上的对象）。";

            var list = new List<Col>();
            var round = new List<Col>();            // v1.6：按“圆形”方式标注的圆柱
            int circN = 0, boxCircN = 0;
            string fragInfo = "";
            double bx1 = double.MaxValue, by1 = double.MaxValue, bx2 = double.MinValue, by2 = double.MinValue, maxSize = 0;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var found = new List<Col>(); var frags = new List<Col>(); var cirFound = new List<Col>();
                _skip.Clear(); _skipLogged = 0;
                var selIds = sel.Value.GetObjectIds();
                Trace.Log($"选择集 {selIds.Length} 个对象，柱子图层={s.ColumnLayers}");
                foreach (ObjectId id in selIds)
                {
                    try { CollectColumns(tr, id, s, found, frags, cirFound); }
                    catch (Exception ex) { Trace.Log("CollectColumns", ex); Skip(null, "", "异常"); }
                }
                var mergedFrags = MergeFrags(frags);
                found.AddRange(mergedFrags);
                if (frags.Count > 0) fragInfo = $"，零散线 {frags.Count} 段合并为 {mergedFrags.Count} 根";
                // v1.6：圆柱单独成组；与圆柱外框重合的“方柱”（圆内填充等）剔除，避免重复
                var circs = Dedup(cirFound);
                var boxCirc = new List<Col>();
                foreach (var c in circs)
                {
                    if (s.CircleMode == 1 || c.BoxOnly) boxCirc.Add(c); else round.Add(c);
                }
                circN = circs.Count; boxCircN = boxCirc.Count;
                foreach (var c in Dedup(found).Where(q => !circs.Any(o => SameBox(o, q))).Concat(boxCirc))
                {
                    list.Add(c);
                    bx1 = Math.Min(bx1, c.X1); by1 = Math.Min(by1, c.Y1);
                    bx2 = Math.Max(bx2, c.X2); by2 = Math.Max(by2, c.Y2);
                    maxSize = Math.Max(maxSize, Math.Max(c.X2 - c.X1, c.Y2 - c.Y1));
                }
                foreach (var c in round)
                {
                    bx1 = Math.Min(bx1, c.X1); by1 = Math.Min(by1, c.Y1);
                    bx2 = Math.Max(bx2, c.X2); by2 = Math.Max(by2, c.Y2);
                    maxSize = Math.Max(maxSize, c.X2 - c.X1);
                }
                tr.Commit();
            }
            string stat = $"识别方柱 {list.Count - boxCircN} 根、圆柱 {circN} 根{(boxCircN > 0 ? "（其中 " + boxCircN + " 根按外边缘）" : "")}{fragInfo}；跳过 {_skip.Values.Sum()} 个" +
                (_skip.Count > 0 ? "（" + string.Join("、", _skip.Select(k => k.Key + " " + k.Value)) + "）" : "") + "。";
            Trace.Log(stat);
            ed.WriteMessage("\n" + stat);
            if (list.Count == 0 && round.Count == 0) return "选择集中没有可识别的柱子。";

            // 3) 轴线：只取框选范围（柱外框总范围外扩 max(柱尺寸×20, 尺寸排距)）附近的水平/竖直段
            double pad = Math.Max(maxSize * 20, row2 * 2);
            double rx1 = bx1 - pad, ry1 = by1 - pad, rx2 = bx2 + pad, ry2 = by2 + pad;
            var vAll = new List<AxisSeg>();
            var hAll = new List<AxisSeg>();
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                CollectAxes(tr, space, s.AxisLayers, vAll, hAll);
                tr.Commit();
            }
            var vAx = vAll.Where(a => a.Pos >= rx1 && a.Pos <= rx2 && a.Max >= ry1 && a.Min <= ry2).ToList();
            var hAx = hAll.Where(a => a.Pos >= ry1 && a.Pos <= ry2 && a.Max >= rx1 && a.Min <= rx2).ToList();
            foreach (var c in list.Concat(round)) AssignAxes(c, vAx, hAx);
            Trace.Log($"Run mode={s.Mode} sides={s.Sides} 竖轴={vAx.Count} 横轴={hAx.Count} ds={ds}");
            if (vAx.Count == 0 && hAx.Count == 0)
                ed.WriteMessage("\n提示：未在轴线图层（" + s.AxisLayers + "）找到水平/竖直轴线，仅能标注柱宽。");

            string layer = EnsureLayer(db, s.DimLayer);
            int made = 0, cols = 0;
            _made.Clear();

            cols = list.Count;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                if (s.Mode == 0)
                {
                    // ---- 逐点定位（v1.2：框选后每根柱都标，尺寸放柱下方/左侧，距柱边 off）----
                    foreach (var c in list)
                    {
                        // v1.5 标注方向：上/下决定 X 向尺寸所在侧，左/右决定 Y 向尺寸所在侧
                        bool top = s.Dir >= 2, right = s.Dir % 2 == 1;
                        _farX = right; _farY = top;
                        made += DimX(tr, space, db, c, top, s, styleId, layer, off, row2);
                        made += DimY(tr, space, db, c, right, s, styleId, layer, off, row2);
                    }
                }
                else
                {
                    // ---- 外围定位：同轴行/列只标最外柱的外侧 ----
                    _farX = false; _farY = false;
                    double tol = Math.Max(1.0, maxSize * 0.5);
                    foreach (var g in list.GroupBy(c => Key(c.Ax ?? c.Cx, tol)))
                    {
                        var ys = g.OrderBy(c => c.Cy).ToList();
                        made += DimX(tr, space, db, ys.First(), false, s, styleId, layer, off, row2);
                        if (ys.Count > 1) made += DimX(tr, space, db, ys.Last(), true, s, styleId, layer, off, row2);
                    }
                    foreach (var g in list.GroupBy(c => Key(c.Ay ?? c.Cy, tol)))
                    {
                        var xs = g.OrderBy(c => c.Cx).ToList();
                        made += DimY(tr, space, db, xs.First(), false, s, styleId, layer, off, row2);
                        if (xs.Count > 1) made += DimY(tr, space, db, xs.Last(), true, s, styleId, layer, off, row2);
                    }
                }
                // v1.6：圆柱（圆形方式）——圆心到轴距离 + 直径/半径；侧别随标注方向（外围定位按左下）
                {
                    bool top = s.Dir >= 2, right = s.Dir % 2 == 1;   // v1.7：方向共用，对圆柱始终生效
                    foreach (var c in round) made += DimCircle(tr, space, db, c, top, right, s, styleId, layer, off);
                }
                tr.Commit();
            }
            var ids = _made.Where(i => !i.IsNull && !i.IsErased).ToList();
            string extra = "";
            if (s.AutoAvoid && ids.Count > 0) extra = "\n" + TryAvoid(doc, ids);
            Highlight(ed, ids);
            return $"柱定位完成：柱 {cols} 根，生成尺寸 {made} 个（图层 {layer}）。" + extra;
        }

        private static long Key(double v, double tol) => (long)Math.Round(v / tol);

        /// <summary>选择过滤器的图层串：去空格，用逗号连接（AutoCAD 过滤器原生支持逗号/通配）。</summary>
        private static string SafeFilterLayers(string pats)
        {
            var parts = pats.Split(new[] { ',', '，', ';', '；' }, StringSplitOptions.RemoveEmptyEntries)
                            .Select(p => p.Trim()).Where(p => p.Length > 0);
            return string.Join(",", parts);
        }

        private static void ResolveStyle(Database db, string name, out ObjectId id, out double ds,
                                         out double exo, out double dli, out double txt, out double gap)
        {
            id = db.Dimstyle;
            ds = 1; exo = 0.625; dli = 3.75; txt = 2.5; gap = 0.625;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var dst = (DimStyleTable)tr.GetObject(db.DimStyleTableId, OpenMode.ForRead);
                if (!string.IsNullOrEmpty(name) && dst.Has(name)) id = dst[name];
                else if (dst.Has("TSSD_100_100")) id = dst["TSSD_100_100"];
                var r = (DimStyleTableRecord)tr.GetObject(id, OpenMode.ForRead);
                ds = r.Dimscale;
                exo = r.Dimexo; dli = r.Dimdli; txt = r.Dimtxt; gap = r.Dimgap;
                tr.Commit();
            }
            if (ds <= 0)
            {
                try { double sc = db.Cannoscale.Scale; ds = sc > 0 ? 1.0 / sc : 1; } catch { ds = 1; }
            }
        }

        private static string EnsureLayer(Database db, string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            try
            {
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                    if (!lt.Has(name))
                    {
                        lt.UpgradeOpen();
                        var rec = new LayerTableRecord { Name = name };
                        lt.Add(rec);
                        tr.AddNewlyCreatedDBObject(rec, true);
                    }
                    tr.Commit();
                }
                return name;
            }
            catch (Exception ex) { Trace.Log("EnsureLayer", ex); return null; }
        }

        // ---------- 柱外框 ----------
        // ---------- 外框（v1.5：多类型兜底）----------
        private static void Acc(ref double x1, ref double y1, ref double x2, ref double y2, double x, double y)
        {
            if (x < x1) x1 = x; if (y < y1) y1 = y; if (x > x2) x2 = x; if (y > y2) y2 = y;
        }

        /// <summary>
        /// 取 WCS 外框；允许单向退化（水平/竖直线段），两向都退化才失败。
        /// 顺序：直线多段线顶点 → GeometricExtents → Hatch 边界环 → 曲线采样。
        /// </summary>
        private static bool TryExtents(Entity e, out Col c)
        {
            c = null;
            double x1 = double.MaxValue, y1 = double.MaxValue, x2 = double.MinValue, y2 = double.MinValue;
            bool ok = false;
            try
            {
                if (e is Polyline pl && pl.NumberOfVertices > 0)
                {
                    bool bulge = false;
                    for (int i = 0; i < pl.NumberOfVertices; i++) if (Math.Abs(pl.GetBulgeAt(i)) > 1e-9) { bulge = true; break; }
                    if (!bulge)
                    {
                        for (int i = 0; i < pl.NumberOfVertices; i++) { var p = pl.GetPoint3dAt(i); Acc(ref x1, ref y1, ref x2, ref y2, p.X, p.Y); }
                        ok = true;
                    }
                }
            }
            catch { ok = false; }
            if (!ok)
            {
                try
                {
                    var ext = e.GeometricExtents;
                    Acc(ref x1, ref y1, ref x2, ref y2, ext.MinPoint.X, ext.MinPoint.Y);
                    Acc(ref x1, ref y1, ref x2, ref y2, ext.MaxPoint.X, ext.MaxPoint.Y);
                    ok = true;
                }
                catch { ok = false; }
            }
            if (!ok && e is Hatch h)
            {
                try
                {
                    for (int i = 0; i < h.NumberOfLoops; i++)
                    {
                        var loop = h.GetLoopAt(i);
                        if (loop.IsPolyline)
                            foreach (BulgeVertex v in loop.Polyline) { Acc(ref x1, ref y1, ref x2, ref y2, v.Vertex.X, v.Vertex.Y); ok = true; }
                        else
                            foreach (Curve2d c2 in loop.Curves)
                                foreach (var p in c2.GetSamplePoints(16)) { Acc(ref x1, ref y1, ref x2, ref y2, p.X, p.Y); ok = true; }
                    }
                }
                catch { }
            }
            if (!ok && e is Curve cv)
            {
                try
                {
                    double p0 = cv.StartParam, p1 = cv.EndParam;
                    for (int i = 0; i <= 32; i++)
                    {
                        var p = cv.GetPointAtParameter(p0 + (p1 - p0) * i / 32.0);
                        Acc(ref x1, ref y1, ref x2, ref y2, p.X, p.Y); ok = true;
                    }
                }
                catch { }
            }
            if (!ok) return false;
            if (x2 - x1 < 1e-6 && y2 - y1 < 1e-6) return false;
            c = new Col { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2 };
            return true;
        }

        /// <summary>开口曲线（Line/Arc/开口多段线/开口样条）或单向退化 → 作为零散线待合并。</summary>
        private static bool IsFragment(Entity e, Col b)
        {
            if (b.X2 - b.X1 < 1e-6 || b.Y2 - b.Y1 < 1e-6) return true;
            try
            {
                switch (e)
                {
                    case Line _: return true;
                    case Arc _: return true;
                    case Polyline p: return !p.Closed && p.NumberOfVertices > 1 && p.GetPoint3dAt(0).DistanceTo(p.GetPoint3dAt(p.NumberOfVertices - 1)) > 1e-6;
                    case Polyline2d p2: return !p2.Closed && p2.StartPoint.DistanceTo(p2.EndPoint) > 1e-6;
                    case Polyline3d p3: return !p3.Closed && p3.StartPoint.DistanceTo(p3.EndPoint) > 1e-6;
                    case Spline sp: return !sp.Closed && sp.StartPoint.DistanceTo(sp.EndPoint) > 1e-6;
                }
            }
            catch { }
            return false;
        }

        // 兼容旧调用名
        private static bool TryBox(Entity e, out Col c) => TryExtents(e, out c) && c.X2 - c.X1 > 1e-6 && c.Y2 - c.Y1 > 1e-6;

        // ---------- 跳过统计 ----------
        private static readonly Dictionary<string, int> _skip = new Dictionary<string, int>();
        private static int _skipLogged;

        private static void Skip(Entity e, string layer, string why)
        {
            _skip[why] = _skip.TryGetValue(why, out int n) ? n + 1 : 1;
            if (_skipLogged++ < 300)
                Trace.Log($"  跳过 type={(e == null ? "?" : e.GetType().Name)} layer={layer} 原因={why}");
        }

        /// <summary>同图层零散线按外框相交/相接合并成柱（并查集式反复合并）。</summary>
        private static List<Col> MergeFrags(List<Col> frags)
        {
            var result = new List<Col>();
            foreach (var g in frags.GroupBy(f => (f.Layer ?? "").ToUpperInvariant()))
            {
                var boxes = g.Select(f => new Col { X1 = f.X1, Y1 = f.Y1, X2 = f.X2, Y2 = f.Y2, Layer = f.Layer }).ToList();
                bool changed = true;
                while (changed)
                {
                    changed = false;
                    for (int i = 0; i < boxes.Count && !changed; i++)
                        for (int j = i + 1; j < boxes.Count; j++)
                        {
                            var a = boxes[i]; var b = boxes[j];
                            double tol = Math.Max(1e-6, Math.Min(Math.Max(a.X2 - a.X1, a.Y2 - a.Y1), Math.Max(b.X2 - b.X1, b.Y2 - b.Y1)) * 1e-3);
                            if (a.X1 <= b.X2 + tol && b.X1 <= a.X2 + tol && a.Y1 <= b.Y2 + tol && b.Y1 <= a.Y2 + tol)
                            {
                                a.X1 = Math.Min(a.X1, b.X1); a.Y1 = Math.Min(a.Y1, b.Y1);
                                a.X2 = Math.Max(a.X2, b.X2); a.Y2 = Math.Max(a.Y2, b.Y2);
                                boxes.RemoveAt(j); changed = true; break;
                            }
                        }
                }
                foreach (var b in boxes)
                {
                    if (b.X2 - b.X1 > 1e-6 && b.Y2 - b.Y1 > 1e-6) result.Add(b);
                    else Skip(null, b.Layer, "零散线未围合");
                }
            }
            return result;
        }

        // ---------- 轴线收集（当前空间 + 一层块内） ----------
        // ---------- 块递归展开（v1.4）----------
        private const int MaxDepth = 16;

        /// <summary>
        /// 访问实体：块参照（含外部参照、动态块——BlockReference.BlockTableRecord 即有效定义/匿名块）
        /// 递归展开，变换累乘 xf * BlockTransform；图层 0 的子实体继承所在块参照的有效图层（随块规则）。
        /// visit(子实体, 到 WCS 的累计变换, 有效图层)。
        /// </summary>
        private static void VisitEntity(Transaction tr, Entity e, Matrix3d xf, string parentLayer, int depth,
                                        Action<Entity, Matrix3d, string> visit)
        {
            if (e == null) return;
            string eff = (parentLayer != null && string.Equals(e.Layer, "0", StringComparison.OrdinalIgnoreCase)) ? parentLayer : e.Layer;
            if (e is BlockReference br)
            {
                if (depth >= MaxDepth) return;
                Matrix3d m;
                try { m = xf * br.BlockTransform; } catch { return; }
                BlockTableRecord btr;
                try { btr = tr.GetObject(br.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord; } catch { return; }
                if (btr == null) return;
                try { if (btr.IsFromExternalReference && !btr.IsResolved) return; } catch { }
                foreach (ObjectId id in btr)
                {
                    Entity se;
                    try { se = tr.GetObject(id, OpenMode.ForRead) as Entity; } catch { continue; }
                    if (se == null || se is AttributeDefinition) continue;
                    try { VisitEntity(tr, se, m, eff, depth + 1, visit); } catch (Exception ex) { Trace.Log("VisitEntity", ex); }
                }
                return;
            }
            visit(e, xf, eff);
        }

        /// <summary>按累计变换得到 WCS 下的实体（单位矩阵直接返回原实体；变换失败返回 null）。</summary>
        private static Entity ToWcs(Entity e, Matrix3d m)
        {
            if (m.IsEqualTo(Matrix3d.Identity)) return e;
            try { return e.GetTransformedCopy(m); } catch { return null; }
        }

        /// <summary>
        /// 选择集中的一个对象 → 柱（v1.6）：块参照递归；圆柱图层上的圆/全弧闭合多段线/整椭圆进圆柱组
        /// （圆柱不再走方柱流程）；其余按方柱：闭合/面状各一根，开口线段进零散线待合并；
        /// 块参照本身在柱层而块内无匹配子实体时，整块外框作柱。
        /// </summary>
        private static void CollectColumns(Transaction tr, ObjectId id, ColumnDimSettings st,
                                           List<Col> found, List<Col> frags, List<Col> circs)
        {
            Entity ent;
            try { ent = tr.GetObject(id, OpenMode.ForRead) as Entity; } catch { Skip(null, "", "打开失败"); return; }
            if (ent == null) { Skip(null, "", "非实体"); return; }
            string pats = st.ColumnLayers;
            bool all = string.IsNullOrWhiteSpace(pats);
            bool circleOn = true;   // v1.7：圆柱始终识别
            string cpats = string.IsNullOrWhiteSpace(st.CircleLayers) ? pats : st.CircleLayers;
            int f0 = found.Count, g0 = frags.Count, c0 = circs.Count;
            VisitEntity(tr, ent, Matrix3d.Identity, null, 0, (e, m, eff) =>
            {
                bool isCol = all || LayerMatch(eff, pats);
                bool isCir = circleOn && (string.IsNullOrWhiteSpace(cpats) || LayerMatch(eff, cpats));
                if (!isCol && !isCir) { Skip(e, eff, "图层不匹配"); return; }
                if (e is DBText || e is MText || e is Dimension || e is DBPoint || e is AttributeReference || e is Leader || e is MLeader)
                { Skip(e, eff, "文字/尺寸/点"); return; }
                var w = ToWcs(e, m);
                if (w == null) { Skip(e, eff, "变换失败"); return; }
                try
                {
                    if (isCir && TryCircle(w, out Col cc)) { cc.Layer = eff; circs.Add(cc); return; }
                    if (!isCol) { Skip(e, eff, "图层不匹配"); return; }
                    if (!TryExtents(w, out Col c)) { Skip(e, eff, "无外框"); return; }
                    c.Layer = eff;
                    if (IsFragment(w, c)) frags.Add(c); else found.Add(c);
                }
                finally { if (!ReferenceEquals(w, e)) try { w.Dispose(); } catch { } }
            });
            if (ent is BlockReference br && found.Count == f0 && frags.Count == g0 && circs.Count == c0 && (all || LayerMatch(br.Layer, pats)))
            {
                if (TryBox(br, out Col c)) { c.Layer = br.Layer; found.Add(c); Trace.Log($"  整块外框作柱 block layer={br.Layer}"); }
                else Skip(br, br.Layer, "块外框失败");
            }
        }

        /// <summary>圆柱识别：Circle / 闭合且全为弧段的多段线 / 整椭圆（椭圆、非正圆只按外边缘）。</summary>
        private static bool TryCircle(Entity w, out Col c)
        {
            c = null;
            try
            {
                if (w is Circle ci)
                {
                    double r = ci.Radius;
                    if (r <= 1e-6) return false;
                    var p = ci.Center;
                    c = new Col { X1 = p.X - r, Y1 = p.Y - r, X2 = p.X + r, Y2 = p.Y + r, R = r, IsCircle = true };
                    return true;
                }
                if (w is Ellipse el)
                {
                    if (Math.Abs(Math.Abs(el.EndAngle - el.StartAngle) - 2 * Math.PI) > 1e-6 &&
                        Math.Abs(el.EndAngle - el.StartAngle) > 1e-9) return false;   // 椭圆弧不当柱
                    if (!TryBox(el, out c)) return false;
                    c.IsCircle = true; c.BoxOnly = true; c.R = (c.X2 - c.X1 + c.Y2 - c.Y1) / 4;
                    return true;
                }
                if (w is Polyline pl && pl.NumberOfVertices >= 2)
                {
                    int n = pl.NumberOfVertices;
                    bool closed = pl.Closed || pl.GetPoint3dAt(0).DistanceTo(pl.GetPoint3dAt(n - 1)) < 1e-6;
                    if (!closed) return false;
                    int segs = pl.Closed ? n : n - 1;
                    int arcs = 0;
                    for (int i = 0; i < segs; i++)
                    {
                        var t = pl.GetSegmentType(i);
                        if (t == SegmentType.Arc) { arcs++; continue; }
                        if (t == SegmentType.Coincident || t == SegmentType.Point || t == SegmentType.Empty) continue;
                        return false;
                    }
                    if (arcs == 0 || !TryBox(pl, out c)) return false;
                    double wd = c.X2 - c.X1, ht = c.Y2 - c.Y1;
                    c.IsCircle = true; c.R = (wd + ht) / 4;
                    c.BoxOnly = Math.Abs(wd - ht) > Math.Max(1e-6, Math.Max(wd, ht) * 1e-3);
                    return true;
                }
            }
            catch { }
            c = null;
            return false;
        }

        private static bool SameBox(Col o, Col c)
        {
            double tol = Math.Max(1e-6, Math.Max(c.X2 - c.X1, c.Y2 - c.Y1) * 1e-3);
            return Math.Abs(o.X1 - c.X1) <= tol && Math.Abs(o.Y1 - c.Y1) <= tol &&
                   Math.Abs(o.X2 - c.X2) <= tol && Math.Abs(o.Y2 - c.Y2) <= tol;
        }

        /// <summary>
        /// 圆柱“圆形”方式：圆心偏轴时标 圆心↔轴 距离（X 向在圆下/上、Y 向在圆左/右，距圆边 off）；
        /// 圆心在轴上（容差 max(0.5, R×2e-3)）且勾选居中不标时该方向不标；v1.7 起不再生成直径/半径标注。
        /// </summary>
        private static int DimCircle(Transaction tr, BlockTableRecord space, Database db, Col c, bool top, bool right,
                                     ColumnDimSettings s, ObjectId style, string layer, double off)
        {
            int n = 0;
            double cx = c.Cx, cy = c.Cy, r = c.R > 0 ? c.R : (c.X2 - c.X1) / 2;
            double tolC = Math.Max(0.5, r * 2e-3);
            if (c.Ax != null && !(s.SkipCentered && Math.Abs(c.Ax.Value - cx) <= tolC))
            {
                double fy = top ? c.Y2 : c.Y1, sg = top ? 1 : -1, ax = c.Ax.Value;
                n += AddDim(tr, space, db, 0, new Point3d(ax, fy, 0), new Point3d(cx, fy, 0),
                            new Point3d((ax + cx) / 2, fy + sg * off, 0), s, style, layer);
            }
            if (c.Ay != null && !(s.SkipCentered && Math.Abs(c.Ay.Value - cy) <= tolC))
            {
                double fx = right ? c.X2 : c.X1, sg = right ? 1 : -1, ay = c.Ay.Value;
                n += AddDim(tr, space, db, Math.PI / 2, new Point3d(fx, ay, 0), new Point3d(fx, cy, 0),
                            new Point3d(fx + sg * off, (ay + cy) / 2, 0), s, style, layer);
            }
            return n;
        }

        /// <summary>同一柱被多个实体（轮廓 + 填充等）重复识别：外框重合去重。</summary>
        private static List<Col> Dedup(List<Col> src)
        {
            var r = new List<Col>();
            foreach (var c in src)
            {
                double tol = Math.Max(1e-6, Math.Max(c.X2 - c.X1, c.Y2 - c.Y1) * 1e-3);
                if (r.Any(o => Math.Abs(o.X1 - c.X1) <= tol && Math.Abs(o.Y1 - c.Y1) <= tol &&
                               Math.Abs(o.X2 - c.X2) <= tol && Math.Abs(o.Y2 - c.Y2) <= tol)) continue;
                r.Add(c);
            }
            return r;
        }

        // ---------- 轴线收集（当前空间 + 多层嵌套块内） ----------
        private static void CollectAxes(Transaction tr, BlockTableRecord space, string pats,
                                        List<AxisSeg> v, List<AxisSeg> h)
        {
            foreach (ObjectId id in space)
            {
                Entity ent;
                try { ent = tr.GetObject(id, OpenMode.ForRead) as Entity; } catch { continue; }
                if (ent == null) continue;
                VisitEntity(tr, ent, Matrix3d.Identity, null, 0, (e, m, eff) =>
                {
                    if (!(e is Line || e is Polyline)) return;
                    if (!LayerMatch(eff, pats)) return;
                    var w = ToWcs(e, m);
                    if (w == null) return;
                    try { AddEntity(w, v, h); }
                    finally { if (!ReferenceEquals(w, e)) try { w.Dispose(); } catch { } }
                });
            }
        }

        private static void AddEntity(Entity e, List<AxisSeg> v, List<AxisSeg> h)
        {
            if (e is Line ln) AddSeg(ln.StartPoint, ln.EndPoint, v, h);
            else if (e is Polyline pl)
            {
                int n = pl.NumberOfVertices;
                int segs = pl.Closed ? n : n - 1;
                for (int i = 0; i < segs; i++)
                {
                    if (pl.GetSegmentType(i) != SegmentType.Line) continue;
                    var ls = pl.GetLineSegmentAt(i);
                    AddSeg(ls.StartPoint, ls.EndPoint, v, h);
                }
            }
        }

        private static void AddSeg(Point3d p, Point3d q, List<AxisSeg> v, List<AxisSeg> h)
        {
            double dx = q.X - p.X, dy = q.Y - p.Y;
            double len = Math.Sqrt(dx * dx + dy * dy);
            if (len < 1e-6) return;
            if (Math.Abs(dy) <= len * 1e-3)
                h.Add(new AxisSeg { Pos = (p.Y + q.Y) / 2, Min = Math.Min(p.X, q.X), Max = Math.Max(p.X, q.X) });
            else if (Math.Abs(dx) <= len * 1e-3)
                v.Add(new AxisSeg { Pos = (p.X + q.X) / 2, Min = Math.Min(p.Y, q.Y), Max = Math.Max(p.Y, q.Y) });
        }

        /// <summary>找柱附近最近的竖直轴（x）与水平轴（y）：优先轴段跨过柱中心的，其次全局最近。</summary>
        private static void AssignAxes(Col c, List<AxisSeg> v, List<AxisSeg> h)
        {
            double size = Math.Max(c.X2 - c.X1, c.Y2 - c.Y1);
            double reach = size * 20;   // 柱附近搜索范围
            c.Ax = Nearest(v, c.Cx, c.Cy, size, reach);
            c.Ay = Nearest(h, c.Cy, c.Cx, size, reach);
        }

        private static double? Nearest(List<AxisSeg> segs, double along, double across, double size, double reach)
        {
            double? best = null; double bd = double.MaxValue;
            foreach (var s in segs)
            {
                if (across < s.Min - size || across > s.Max + size) continue;
                double d = Math.Abs(s.Pos - along);
                if (d < bd) { bd = d; best = s.Pos; }
            }
            if (best == null)
                foreach (var s in segs)
                {
                    double d = Math.Abs(s.Pos - along);
                    if (d < bd) { bd = d; best = s.Pos; }
                }
            if (best != null && bd > reach) return null;
            return best;
        }

        // ---------- 标注链 ----------
        /// <summary>按边数规则得到某方向尺寸链节点（第一排）。</summary>
        private static bool _farX, _farY;
        private static List<double> ChainValues(double e1, double e2, double? a, int sides, bool far)
        {
            var vals = new List<double>();
            if (a == null) return vals;
            double ax = a.Value;
            if (sides <= 1)
            {
                vals.Add(far ? e2 : e1); vals.Add(ax);
            }
            else
            {
                vals.Add(e1); vals.Add(ax); vals.Add(e2);
            }
            vals.Sort();
            var r = new List<double>();
            double tol = Math.Max(1e-6, Math.Abs(e2 - e1) * 1e-6);
            foreach (var x in vals) if (r.Count == 0 || x - r[r.Count - 1] > tol) r.Add(x);
            return r;
        }

        private static bool Centered(double e1, double e2, double? a)
        {
            if (a == null) return false;
            double tol = Math.Max(0.5, Math.Abs(e2 - e1) * 1e-3);
            return Math.Abs(a.Value - (e1 + e2) / 2) <= tol;
        }

        /// <summary>X 向（水平尺寸）：top=false 放柱下方，true 放上方。</summary>
        private static int DimX(Transaction tr, BlockTableRecord space, Database db, Col c, bool top,
                                ColumnDimSettings s, ObjectId style, string layer, double off, double row2)
        {
            if (s.SkipCentered && Centered(c.X1, c.X2, c.Ax)) return 0;
            int n = 0;
            double fy = top ? c.Y2 : c.Y1;
            double sg = top ? 1 : -1;
            var chain = ChainValues(c.X1, c.X2, c.Ax, s.Sides, _farX);
            for (int i = 0; i + 1 < chain.Count; i++)
                n += AddDim(tr, space, db, 0, new Point3d(chain[i], fy, 0), new Point3d(chain[i + 1], fy, 0),
                            new Point3d((chain[i] + chain[i + 1]) / 2, fy + sg * off, 0), s, style, layer);
            bool total = s.Sides >= 3 || chain.Count == 0;
            if (total && (s.Sides >= 3))
            {
                double y = chain.Count > 1 ? fy + sg * row2 : fy + sg * off;
                n += AddDim(tr, space, db, 0, new Point3d(c.X1, fy, 0), new Point3d(c.X2, fy, 0),
                            new Point3d(c.Cx, y, 0), s, style, layer);
            }
            return n;
        }

        /// <summary>Y 向（竖直尺寸）：right=false 放柱左侧，true 放右侧。</summary>
        private static int DimY(Transaction tr, BlockTableRecord space, Database db, Col c, bool right,
                                ColumnDimSettings s, ObjectId style, string layer, double off, double row2)
        {
            if (s.SkipCentered && Centered(c.Y1, c.Y2, c.Ay)) return 0;
            int n = 0;
            double fx = right ? c.X2 : c.X1;
            double sg = right ? 1 : -1;
            var chain = ChainValues(c.Y1, c.Y2, c.Ay, s.Sides, _farY);
            for (int i = 0; i + 1 < chain.Count; i++)
                n += AddDim(tr, space, db, Math.PI / 2, new Point3d(fx, chain[i], 0), new Point3d(fx, chain[i + 1], 0),
                            new Point3d(fx + sg * off, (chain[i] + chain[i + 1]) / 2, 0), s, style, layer);
            if (s.Sides >= 4)
            {
                double x = chain.Count > 1 ? fx + sg * row2 : fx + sg * off;
                n += AddDim(tr, space, db, Math.PI / 2, new Point3d(fx, c.Y1, 0), new Point3d(fx, c.Y2, 0),
                            new Point3d(x, c.Cy, 0), s, style, layer);
            }
            return n;
        }

        private static int AddDim(Transaction tr, BlockTableRecord space, Database db, double rot,
                                  Point3d p1, Point3d p2, Point3d dl, ColumnDimSettings s, ObjectId style, string layer)
        {
            if (p1.DistanceTo(p2) < 1e-6) return 0;
            var d = new RotatedDimension();
            d.SetDatabaseDefaults(db);
            d.Rotation = rot;
            d.XLine1Point = p1;
            d.XLine2Point = p2;
            d.DimLinePoint = dl;
            d.DimensionStyle = style;
            if (!string.IsNullOrEmpty(layer)) d.Layer = layer;
            space.AppendEntity(d);
            tr.AddNewlyCreatedDBObject(d, true);
            _made.Add(d.ObjectId);
            return 1;
        }
    }
}
