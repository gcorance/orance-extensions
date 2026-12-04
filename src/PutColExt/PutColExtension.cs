// ============================================================================
//  PutColExt —— AutoCAD Duotab 扩展 v1
//
//  整合 orancetools2026.lsp 的两个钢柱绘制函数为一个 Duotab 插件：
//    · GC@AA#PutCol（钢柱绘制-旧）：涂料外框(固定+40) + SOLID 灰度填充 + 钢柱轮廓
//    · GC@AL#PutCol（钢柱绘制-新）：涂料外框(+2*涂料厚) + 钢柱轮廓 + 角部壁厚细线
//      + 可选灌芯（AR-CONC 填充，比例可调）
//
//  交互：
//    · Duotab 扩展面板「钢柱布置」→ WPF 面板选模式 / 改参数（自动存盘）
//    · 点「布置钢柱」→ 面板只收集，命令上下文里 GetPoint + DrawJig 拖拽预览 + 落图
//    · CAD 快捷命令（默认 ZZC，扩展设置页「应用」即生效）
//
//  图层与实体规格逐字对齐 LSP（lay:newLayer / entmake 组码一致）：
//    S-通用-防火涂料不打印 (202, 不打印) / S-通用-钢柱 (2)
//    新版：S-通用-填充-灰度 (25) / S-通用-钢柱细线 (21)
//    旧版：S-通用-柱填充-灰度 (83)
//
//  打包：python pack_dtx.py → PutCol.dtx → Duotab/extensions/（双目录）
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
using System.Windows.Input;
using System.Windows.Media;
using Path = System.IO.Path;
using Polyline = Autodesk.AutoCAD.DatabaseServices.Polyline;
using ImageSource = System.Windows.Media.ImageSource;
using WpfGeometry = System.Windows.Media.Geometry;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.GraphicsInterface;
using Autodesk.AutoCAD.Internal;
using Autodesk.AutoCAD.Runtime;
using Class;
using Duotab.Class;
using Duotab.DocumentTab;
using Duotab.FucPackage;
using Duotab.ViewModel;
using Application = Autodesk.AutoCAD.ApplicationServices.Application;
using Exception = System.Exception;

namespace PutColExt
{
    // ========================================================================
    //  跟踪日志：%TEMP%\PutCol_trace.log，每步即写即刷
    // ========================================================================
    internal static class Trace
    {
        private static readonly string LogPath =
            Path.Combine(System.IO.Path.GetTempPath(), "PutCol_trace.log");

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
    //  参数（面板收集 + 持久化共用）。Mode：0=旧版(AA)，1=新版(AL)。
    //  默认值逐字对齐 LSP：AL 300/160/bh16/fhtl20/tc1/TCBL0.5，AA 300/160。
    //  ========================================================================
    [DataContract]
    public class PutColSettings
    {
        [DataMember] public int Mode { get; set; } = 1;          // 1=新版（当前 LSP 主力）
        [DataMember] public double Coll { get; set; } = 300;     // 长度
        [DataMember] public double Colwid { get; set; } = 160;   // 宽度
        [DataMember] public double Bh { get; set; } = 16;        // 壁厚（新版）
        [DataMember] public double Fhtl { get; set; } = 20;      // 防火涂料厚度（新版）
        [DataMember] public bool Tc { get; set; } = true;        // 是否灌芯（新版）
        [DataMember] public double Tcbl { get; set; } = 0.5;     // 填充比例（新版）
        [DataMember] public bool Ofs { get; set; } = false;      // 是否偏移
        [DataMember] public double OfsX { get; set; } = 0.0;     // 柱长度方向
        [DataMember] public double OfsY { get; set; } = 0.0;     // 柱宽度方向
        [DataMember] public string CommandAlias { get; set; } = "ZZC";

        public static string DefaultPath
        {
            get
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "PutColExt");
                Directory.CreateDirectory(dir);
                return Path.Combine(dir, "settings.json");
            }
        }

        public static string NormalizeAlias(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "ZZC";
            s = s.Trim();
            if (s.StartsWith("C:", StringComparison.OrdinalIgnoreCase)) s = s.Substring(2);
            s = new string(s.Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray());
            return string.IsNullOrEmpty(s) ? "ZZC" : s.ToUpperInvariant();
        }

        public void Save(string path)
        {
            using (var ms = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(PutColSettings)).WriteObject(ms, this);
                File.WriteAllText(path, Encoding.UTF8.GetString(ms.ToArray()));
            }
        }

        public static PutColSettings Load(string path)
        {
            PutColSettings s = null;
            if (File.Exists(path))
            {
                try
                {
                    using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(File.ReadAllText(path))))
                        s = (PutColSettings)new DataContractJsonSerializer(typeof(PutColSettings)).ReadObject(ms);
                }
                catch { s = null; }
            }
            if (s == null) s = new PutColSettings();
            if (string.IsNullOrWhiteSpace(s.CommandAlias)) s.CommandAlias = "ZZC";
            if (s.Coll <= 0) s.Coll = 300;
            if (s.Colwid <= 0) s.Colwid = 160;
            if (s.Fhtl <= 0) s.Fhtl = 20;
            if (s.Bh <= 0) s.Bh = 16;
            if (s.Tcbl <= 0) s.Tcbl = 0.5;
            return s;
        }
    }

    // ========================================================================
    //  几何计算：逐字对齐 LSP（pt0 为锚点角，柱沿光标主方向延伸；
    //  |dx|>|dy| 时长边沿 X，否则沿 Y；偏移量按方向换算后整体平移）
    //  ========================================================================
    internal class ColGeom
    {
        public Point3d[] Coating;   // 涂料外框（两版都有）
        public Point3d[] Outline;   // 钢柱轮廓（两版都有）
        public Point3d[] Corner;    // 角部壁厚细线（仅新版）
        public Point3d[] Solid;     // SOLID 填充（仅旧版）
    }

    internal static class ColMath
    {
        /// <summary>旧版涂料总加厚固定 40（LSP AA_x=Coll+40）；新版 = 2*fhtl。</summary>
        public static ColGeom Calc(PutColSettings p, Point3d pt0, Point3d pt1)
        {
            double dx = pt1.X - pt0.X, dy = pt1.Y - pt0.Y;
            double ax = Math.Abs(dx), ay = Math.Abs(dy);
            if (ax == 0 || ay == 0) return null;          // LSP: (and (/= dx 0)(/= dy 0))

            double dirx = dx / ax, diry = dy / ay;
            bool horiz = ax > ay;
            double t = p.Mode == 1 ? 2.0 * p.Fhtl : 40.0;
            double W = horiz ? p.Coll + t : p.Colwid + t;  // X 向总尺寸
            double H = horiz ? p.Colwid + t : p.Coll + t;  // Y 向总尺寸

            double x0 = pt0.X, y0 = pt0.Y;
            double x4 = x0 + W * dirx, y4 = y0 + H * diry;

            double ins = p.Mode == 1 ? p.Fhtl : 20.0;      // 钢柱轮廓内缩
            double x5 = x0 + ins * dirx, y5 = y0 + ins * diry;
            double x6 = x4 - ins * dirx, y6 = y4 - ins * diry;

            // 偏移（LSP：横向用 ofsx/ofsy，纵向两者互换，整体负向平移）
            double sx = 0, sy = 0;
            if (p.Ofs)
            {
                double ox = horiz ? p.OfsX : p.OfsY;
                double oy = horiz ? p.OfsY : p.OfsX;
                sx = -ox * dirx; sy = -oy * diry;
            }
            Func<double, double> fx = v => v + sx;
            Func<double, double> fy = v => v + sy;

            var g = new ColGeom
            {
                // LSP entmake 顶点顺序：外框 a0,a1,a3,a2；轮廓 a4,a5,a7,a6
                Coating = Pts(fx, fy, x0, y0, x4, y0, x4, y4, x0, y4),
                Outline = Pts(fx, fy, x5, y5, x5, y6, x6, y6, x6, y5)
            };

            if (p.Mode == 1)
            {
                // 角部壁厚细线 b1,b2,b4,b3
                double x7 = x5 + p.Bh * dirx, y7 = y5 + p.Bh * diry;
                double x8 = x6 - p.Bh * dirx, y8 = y6 - p.Bh * diry;
                g.Corner = Pts(fx, fy, x7, y7, x7, y8, x8, y8, x8, y7);
            }
            else
            {
                // LSP SOLID：10=a4(x5,y5) 11=a5(x5,y6) 12=a6(x6,y5) 13=a7(x6,y6)
                g.Solid = Pts(fx, fy, x5, y5, x5, y6, x6, y5, x6, y6);
            }
            return g;
        }

        private static Point3d[] Pts(Func<double, double> fx, Func<double, double> fy,
            params double[] v)
        {
            var list = new List<Point3d>(v.Length / 2);
            for (int i = 0; i < v.Length; i += 2)
                list.Add(new Point3d(fx(v[i]), fy(v[i + 1]), 0));
            return list.ToArray();
        }
    }

    // ========================================================================
    //  图层名常量（逐字对齐 LSP lay:newLayer）
    //  ========================================================================
    internal static class Ly
    {
        public const string Coating = "S-通用-防火涂料不打印";
        public const string Steel = "S-通用-钢柱";
        public const string FillNew = "S-通用-填充-灰度";
        public const string Thin = "S-通用-钢柱细线";
        public const string FillOld = "S-通用-柱填充-灰度";
    }

    // ========================================================================
    //  拖拽预览 DrawJig：光标只决定方向（长边跟随主方向），尺寸不变
    //  ========================================================================
    internal class ColJig : DrawJig
    {
        private readonly PutColSettings _p;
        private readonly Point3d _pt0;
        private Point3d _pt1;
        private Polyline _coating, _outline, _corner;
        private Solid _solid;
        private Line _x1, _x2;

        public ColJig(PutColSettings p, Point3d pt0) { _p = p; _pt0 = pt0; _pt1 = pt0; }

        public Point3d CurrentPoint => _pt1;

        protected override SamplerStatus Sampler(JigPrompts prompts)
        {
            try
            {
                var opts = new JigPromptPointOptions("\n拖动指定柱体方向，单击放置")
                {
                    UseBasePoint = true,
                    BasePoint = _pt0
                };
                var res = prompts.AcquirePoint(opts);
                if (res.Status == PromptStatus.Cancel || res.Status == PromptStatus.None)
                    return SamplerStatus.Cancel;
                if (_pt1.DistanceTo(res.Value) < 1e-10) return SamplerStatus.NoChange;
                _pt1 = res.Value;
                Rebuild();
                return SamplerStatus.OK;
            }
            catch (Exception ex)
            {
                Trace.Log("Jig.Sampler 异常", ex);
                return SamplerStatus.Cancel;
            }
        }

        private void Rebuild()
        {
            // 不手动 Dispose 预览实体：宿主可能仍持有上一帧 WorldDraw 的图形缓存，
            // 采样期内释放有原生 AV 风险（崩在第 2 次点击）。改为仅替换引用交给 GC。
            var g = ColMath.Calc(_p, _pt0, _pt1);
            _coating = _outline = _corner = null;
            _solid = null;
            if (g == null) return;
            _coating = MakePl(g.Coating, Ly.Coating, 202, false);
            _outline = MakePl(g.Outline, Ly.Steel, 2, true);
            if (g.Corner != null) _corner = MakePl(g.Corner, Ly.Thin, 21, true);
            if (g.Solid != null && _p.Tc)   // 旧版 SOLID：勾灌芯才保留（不勾时去掉，改画 AR-CONC+交叉线）
            {
                _solid = new Solid(g.Solid[0], g.Solid[1], g.Solid[2], g.Solid[3]);
                _solid.ColorIndex = 7;   // LSP '(62 . 0) ByBlock：根级显示为白/黑
            }
            // 未灌芯标记预览：AR-CONC 填充无法轻量预览，交叉线先画出来
            // （新版=角部细线层 21，旧版=钢柱轮廓层 2）
            _x1 = _x2 = null;
            if (!_p.Tc)
            {
                var bpts = _p.Mode == 1 ? g.Corner : g.Outline;
                short aci = _p.Mode == 1 ? (short)21 : (short)2;
                if (bpts != null)
                {
                    _x1 = MakeLine(bpts[0], bpts[2], aci);
                    _x2 = MakeLine(bpts[1], bpts[3], aci);
                }
            }
        }

        private static Line MakeLine(Point3d a, Point3d b, short previewAci)
        {
            var ln = new Line(a, b) { ColorIndex = previewAci };
            return ln;
        }

        private static Polyline MakePl(Point3d[] pts, string layer, short previewAci, bool thin)
        {
            var pl = new Polyline();
            for (int i = 0; i < pts.Length; i++)
                pl.AddVertexAt(i, new Point2d(pts[i].X, pts[i].Y), 0, 0, 0);
            pl.Closed = true;
            pl.Layer = layer;
            pl.ColorIndex = previewAci;          // 预览直接给图层同色，免依赖图层解析
            if (thin) pl.LinetypeScale = 0.2;
            return pl;
        }

        protected override bool WorldDraw(WorldDraw draw)
        {
            try
            {
                if (_coating != null) draw.Geometry.Draw(_coating);
                if (_outline != null) draw.Geometry.Draw(_outline);
                if (_corner != null) draw.Geometry.Draw(_corner);
                if (_solid != null) draw.Geometry.Draw(_solid);
                if (_x1 != null) draw.Geometry.Draw(_x1);
                if (_x2 != null) draw.Geometry.Draw(_x2);
            }
            catch (Exception ex)
            {
                Trace.Log("Jig.WorldDraw 异常", ex);
            }
            return true;
        }

        private void DisposePreview()
        {
            _coating = _outline = _corner = null;
            _solid = null;
            _x1 = _x2 = null;
        }
    }

    // ========================================================================
    //  CAD 快捷命令（别名默认 ZZC；Register 模式，设置页「应用」即生效）
    //  ========================================================================
    public static class QuickCommand
    {
        public const string InternalCommand = "Duotab_PutCol";
        public const string ExecCommand = "Duotab_PutColExec";
        private static string _currentAlias;
        private static Action _onInvoke;

        public static void Register(string alias, Action onInvoke, bool force = false)
        {
            _onInvoke = onInvoke;
            alias = PutColSettings.NormalizeAlias(alias);
            if (!force && alias == _currentAlias) return;

            if (_currentAlias != null)
            {
                try { Utils.RemoveCommand("Duotab", _currentAlias); } catch { }
            }
            try { Utils.RemoveCommand("Duotab", alias); } catch { }
            _currentAlias = null;

            try
            {
                // (CommandFlags)0 = Modal。绝不用 64（NoPaperSpace，布局空间"未知命令"）。
                Utils.AddCommand("Duotab", alias, alias, (CommandFlags)0,
                    new CommandCallback(() => _onInvoke?.Invoke()));
                _currentAlias = alias;
                try
                {
                    Application.DocumentManager.MdiActiveDocument?.Editor
                        .WriteMessage($"\n钢柱布置：快捷命令 {alias} 已生效。");
                }
                catch { }
            }
            catch (Exception ex)
            {
                Trace.Log($"Register 失败 {alias}", ex);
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
    //  扩展入口（多实例防护：_live 计数 + _current 静态转发）
    //  ========================================================================
    public class PutColClass : IDTExtension, INotifyPropertyChanged
    {
        private static PutColPanel _panelWindow;
        private PutColSettings _settings;
        private readonly string _settingsPath = PutColSettings.DefaultPath;

        // ---------------- IDTExtension 元数据 ----------------
        public string Guid => "7B3D51F0-2E9A-4C48-B6A1-0D95F3C81A72";
        public Version LimitedVersion => new Version("4.0.0.0");
        public Version Version => new Version("1.0.8.0");
        public string Name => "钢柱布置";
        public string Description => "整合钢柱绘制（新版：涂料+轮廓+角部+灌芯）与旧版（涂料+轮廓+实体灰度填充），面板选模式改参数，拖拽布置";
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
        private static int _live;
        private static PutColClass _current;
        private static void ShowPanelCmd() => _current?.ShowPanel();
        private static void ExecCmd() => _current?.RunPending();

        public PutColClass()
        {
            _live++; _current = this;
            Trace.Log("================ 新实例 ctor ================");
            try
            {
                _settings = PutColSettings.Load(_settingsPath);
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
                Utils.AddCommand("Duotab", QuickCommand.InternalCommand, QuickCommand.InternalCommand,
                    (CommandFlags)0, new CommandCallback(ShowPanelCmd));
                Utils.AddCommand("Duotab", QuickCommand.ExecCommand, QuickCommand.ExecCommand,
                    (CommandFlags)0, new CommandCallback(ExecCmd));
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
                try { Utils.RemoveCommand("Duotab", QuickCommand.InternalCommand); } catch { }
                try { Utils.RemoveCommand("Duotab", QuickCommand.ExecCommand); } catch { }
                _current = null;
            }
            if (_live <= 0) ClosePanel();
        }

        internal PutColSettings GetSettings()
        {
            _settings = PutColSettings.Load(_settingsPath);
            return _settings;
        }

        internal void SaveSettings(PutColSettings s)
        {
            try { s.Save(_settingsPath); } catch (Exception ex) { Trace.Log("设置存盘失败", ex); }
            _settings = s;
        }

        internal void ReloadSettings()
        {
            _settings = PutColSettings.Load(_settingsPath);
            QuickCommand.Register(_settings.CommandAlias, ShowPanelCmd, force: true);
            if (_panelWindow != null) _panelWindow.Reload(_settings);
        }

        /// <summary>设置页「应用」：规范化别名 → 存盘 → 立即重注册。</summary>
        internal string ApplyAlias(string rawAlias)
        {
            _settings.CommandAlias = PutColSettings.NormalizeAlias(rawAlias);
            SaveSettings(_settings);
            QuickCommand.Register(_settings.CommandAlias, ShowPanelCmd, force: true);
            return _settings.CommandAlias;
        }

        // ---------------- 面板 ----------------
        private void ShowPanel()
        {
            void Show()
            {
                if (_panelWindow == null)
                {
                    _panelWindow = new PutColPanel(GetSettings(), this)
                    {
                        Title = "钢柱布置 by:OranceTools",
                        WindowStartupLocation = WindowStartupLocation.CenterScreen,
                        SizeToContent = SizeToContent.WidthAndHeight,
                        ResizeMode = ResizeMode.NoResize,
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
            if (w != null) { try { w.Dispatcher.Invoke(() => w.Close()); } catch { } }
        }

        // ---------------- 命令上下文：唯一允许调用 Editor 的地方 ----------------
        private void RunPending()
        {
            var req = PendingRequest.Take();
            if (req == null) return;
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            try
            {
                Editor ed = doc.Editor;
                Trace.Log($"RunPending: mode={req.Mode} {req.Coll}x{req.Colwid} tc={req.Tc} ofs={req.Ofs}");
                EnsureLayers(doc, req.Mode);
                Trace.Log("RunPending: 图层就绪");

                var ppr = ed.GetPoint(new PromptPointOptions(
                    $"\n选择插入点 [柱截面：{req.Coll:0}×{req.Colwid:0}]"));
                if (ppr.Status != PromptStatus.OK) { Trace.Log("RunPending: 插入点取消"); return; }
                Trace.Log($"RunPending: 插入点 {ppr.Value}");

                var jig = new ColJig(req, ppr.Value);
                var drag = ed.Drag(jig);
                Trace.Log($"RunPending: Drag 状态 {drag.Status}");
                if (drag.Status != PromptStatus.OK) return;

                Commit(doc, req, ppr.Value, jig.CurrentPoint);
                Trace.Log("RunPending: 落图完成");
            }
            catch (Exception ex)
            {
                Trace.Log("RunPending 异常", ex);
                try { doc.Editor.WriteMessage("\n钢柱布置执行失败：" + ex.Message); } catch { }
            }
        }

        /// <summary>创建本命令所需图层（组码/颜色/打印性/说明逐字对齐 LSP lay:newLayer）。</summary>
        private static void EnsureLayers(Document doc, int mode)
        {
            using (doc.LockDocument())
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                var lt = (LayerTable)tr.GetObject(doc.Database.LayerTableId, OpenMode.ForWrite);

                // 线型名必须查线型表（此前误用图层表 lt["Continuous"] → eKeyNotFound）
                ObjectId linetypeContinuous;
                var ltt = (LinetypeTable)tr.GetObject(doc.Database.LinetypeTableId, OpenMode.ForRead);
                if (ltt.Has("Continuous")) linetypeContinuous = ltt["Continuous"];
                else linetypeContinuous = ltt.Has("ByLayer") ? ltt["ByLayer"] : ObjectId.Null;

                void A(string name, short aci, bool plottable, string desc)
                {
                    if (lt.Has(name)) return;
                    using (var ltr = new LayerTableRecord())
                    {
                        ltr.Name = name;
                        ltr.Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(ColorMethod.ByAci, aci);
                        if (linetypeContinuous != ObjectId.Null) ltr.LinetypeObjectId = linetypeContinuous;
                        ltr.IsPlottable = plottable;
                        ltr.Description = desc;
                        lt.Add(ltr);
                        tr.AddNewlyCreatedDBObject(ltr, true);
                    }
                }
                A(Ly.Coating, 202, false, "防火涂料不需要打印时");
                A(Ly.Steel, 2, true, "钢柱轮廓线，可用于布置图和大样图");
                if (mode == 1)
                {
                    A(Ly.FillNew, 25, true, "灰度填充层.用于柱墙等的灰度填充");
                    A(Ly.Thin, 21, true, "钢柱轮廓线，可用于布置图和大样图");
                }
                else
                {
                    A(Ly.FillOld, 83, true, "灰度填充层,仅用于钢柱内的的灰度填充");
                    A(Ly.FillNew, 25, true, "灰度填充层.用于柱墙等的灰度填充"); // 旧版不勾灌芯时 AR-CONC 用
                }
                tr.Commit();
            }
        }

        /// <summary>落图：实体规格逐字对齐 LSP entmake（图层/线型 ByBlock/48=0.2/闭合）。
        /// 柱体与灌芯分两个事务：边界 ObjectId 先落库，再建关联 Hatch。</summary>
        private static void Commit(Document doc, PutColSettings p, Point3d pt0, Point3d pt1)
        {
            var g = ColMath.Calc(p, pt0, pt1);
            if (g == null) return;

            ObjectId infillBoundary = ObjectId.Null;
            string infillLayer = null;
            using (doc.LockDocument())
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                var bt = (BlockTable)tr.GetObject(doc.Database.BlockTableId, OpenMode.ForRead);
                var ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                try
                {
                    // AppendEntity 只挂块表，新建实体必须 AddNewlyCreatedDBObject 交给事务托管，
                    // 否则事务析构时非托管对象被回收 → 重生图原生 AV（v1.0.2 卡死闪退根因）。
                    var plCoat = MakeFinalPl(tr, g.Coating, Ly.Coating, byBlock: false);
                    ms.AppendEntity(plCoat);
                    tr.AddNewlyCreatedDBObject(plCoat, true);
                    Trace.Log("Commit: 涂料外框 OK");

                    var plOut = MakeFinalPl(tr, g.Outline, Ly.Steel, byBlock: true);
                    ms.AppendEntity(plOut);
                    tr.AddNewlyCreatedDBObject(plOut, true);
                    Trace.Log("Commit: 钢柱轮廓 OK");
                    if (p.Mode == 0) { infillBoundary = plOut.ObjectId; infillLayer = Ly.Steel; }

                    if (g.Solid != null && p.Tc)   // 旧版 SOLID：勾灌芯才保留
                    {
                        var sol = new Solid(g.Solid[0], g.Solid[1], g.Solid[2], g.Solid[3]);
                        sol.SetDatabaseDefaults();
                        sol.Layer = Ly.FillOld;
                        sol.ColorIndex = 0;   // LSP '(62 . 0)：实体色 ByBlock，根级显示白/黑
                        ms.AppendEntity(sol);
                        tr.AddNewlyCreatedDBObject(sol, true);
                        Trace.Log("Commit: 旧版 SOLID 灰度填充 OK");
                    }

                    if (g.Corner != null)
                    {
                        var cornerPl = MakeFinalPl(tr, g.Corner, Ly.Thin, byBlock: true);
                        ms.AppendEntity(cornerPl);
                        tr.AddNewlyCreatedDBObject(cornerPl, true);
                        infillBoundary = cornerPl.ObjectId;
                        infillLayer = Ly.Thin;
                        Trace.Log("Commit: 角部细线 OK");
                    }

                    // 交叉线：不勾灌芯时画（新版=空箱标记于角部细线内；旧版=随 AR-CONC 一起）
                    if (!p.Tc && infillBoundary != ObjectId.Null)
                    {
                        var bpts = p.Mode == 1 ? g.Corner : g.Outline;
                        AddInfillCross(tr, ms, bpts, infillLayer);
                        Trace.Log("Commit: 未灌芯交叉线 OK");
                    }

                    tr.Commit();
                    Trace.Log("Commit: 主事务已提交");
                }
                catch (Exception ex)
                {
                    Trace.Log("Commit 柱体异常", ex);
                    throw;
                }
            }

            // AR-CONC：新版勾灌芯画（灌芯填充）；旧版不勾画（替代 SOLID）
            bool hatch = (p.Mode == 1 && p.Tc) || (p.Mode == 0 && !p.Tc);
            if (hatch && infillBoundary != ObjectId.Null)
                MakeInfillHatch(doc, infillBoundary, p.Tcbl);
        }

        /// <summary>灌芯交叉线：边界矩形的两条对角线（规格同 LSP 轮廓线 ByBlock + 48.0.2）。</summary>
        private static void AddInfillCross(Transaction tr, BlockTableRecord ms, Point3d[] rect, string layer)
        {
            foreach (var ln in new[] { new Line(rect[0], rect[2]), new Line(rect[1], rect[3]) })
            {
                ln.SetDatabaseDefaults();
                ln.Layer = layer;
                ln.Linetype = "ByBlock";
                ln.LinetypeScale = 0.2;
                ms.AppendEntity(ln);
                tr.AddNewlyCreatedDBObject(ln, true);
            }
        }

        private static Polyline MakeFinalPl(Transaction tr, Point3d[] pts, string layer, bool byBlock)
        {
            var pl = new Polyline();
            for (int i = 0; i < pts.Length; i++)
                pl.AddVertexAt(i, new Point2d(pts[i].X, pts[i].Y), 0, 0, 0);
            pl.Closed = true;
            pl.SetDatabaseDefaults();
            pl.Layer = layer;
            if (byBlock)
            {
                pl.Linetype = "ByBlock";     // LSP '(6 . "ByBlock")，随打印样式表现
                pl.LinetypeScale = 0.2;      // LSP '(48 . 0.2)
            }
            return pl;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static void MakeInfillHatch(Document doc, ObjectId boundaryId, double scale)
        {
            // 灌芯失败不影响柱体（LSP 里 bhatch 空边界也只是静默不执行）。
            // 时序/回退逐条照抄 PicFillExt.FillObjects（生产验证稳定）：
            // AppendEntity+AddNewly → SetDatabaseDefaults → 落库后 SetHatchPattern（三级回退）
            // → AppendLoop(HatchLoopTypes.Default) → EvaluateHatch(true) → Commit。
            // v1.0.4 崩点实证：AppendLoop 用 HatchLoopTypes.Polyline（PicFill 用 Default 没崩过）。
            try
            {
                Trace.Log("Hatch: 开始");
                using (doc.LockDocument())
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    var bt = (BlockTable)tr.GetObject(doc.Database.BlockTableId, OpenMode.ForRead);
                    var ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);

                    var hatch = new Hatch();
                    ms.AppendEntity(hatch);
                    tr.AddNewlyCreatedDBObject(hatch, true);
                    hatch.SetDatabaseDefaults();
                    hatch.Layer = Ly.FillNew;
                    hatch.ColorIndex = 256;

                    string how;
                    if (!ArConcPat.TryApply(hatch, doc.Database, out how))
                    {
                        hatch.Erase();
                        tr.Commit();
                        Trace.Log("Hatch: 图案三级回退全部失败，已跳过灌芯");
                        return;
                    }
                    Trace.Log("Hatch: 图案来源 " + how);

                    try { hatch.PatternScale = scale; } catch { }
                    hatch.PatternAngle = 0.0;
                    hatch.Associative = true;

                    hatch.AppendLoop(HatchLoopTypes.Default,
                        new ObjectIdCollection { boundaryId });
                    Trace.Log("Hatch: 边界 OK");

                    hatch.EvaluateHatch(true);
                    tr.Commit();
                    Trace.Log("Hatch: 已提交");
                }
            }
            catch (Exception ex)
            {
                Trace.Log("灌芯填充失败（跳过）", ex);
            }
        }
    }

    // ========================================================================
    //  AR-CONC 内嵌图案（照抄 PicFillExt 的 PatLib/PatternKit 精简版）：
    //  ① PreDefined（acad.pat 内置）→ ② CustomDefined（支持路径搜 .pat）
    //  → ③ DLL 内嵌定义落盘 Support 后重试 ②，零外部依赖
    //  ========================================================================
    internal static class ArConcPat
    {
        private const string Pattern = "AR-CONC";
        private const string ResourceName = "PutColExt.pat.AR-CONC.pat";

        private static string _embeddedText;

        private static string EmbeddedText()
        {
            if (_embeddedText != null) return _embeddedText;
            try
            {
                using (var s = typeof(ArConcPat).Assembly.GetManifestResourceStream(ResourceName))
                {
                    if (s == null) return _embeddedText = "";
                    using (var sr = new StreamReader(s, Encoding.GetEncoding(936)))
                        _embeddedText = sr.ReadToEnd();
                }
            }
            catch (Exception ex) { Trace.Log("读内嵌 AR-CONC.pat 异常", ex); _embeddedText = ""; }
            return _embeddedText;
        }

        /// <summary>把内嵌图案文本注册为可用文件（LocalAppData + CAD 用户级 Support 目录）。</summary>
        private static int RegisterPatFile()
        {
            int n = 0;
            try
            {
                var text = EmbeddedText();
                if (string.IsNullOrEmpty(text)) return 0;
                var dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "PutColExt", "pat");
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, Pattern + ".pat"), text, Encoding.GetEncoding(936));
                n++;
                foreach (var sup in SupportDirs())
                {
                    try
                    {
                        File.WriteAllText(Path.Combine(sup, Pattern + ".pat"), text, Encoding.GetEncoding(936));
                        n++;
                    }
                    catch (Exception ex) { Trace.Log($"写入支持目录失败 {sup}", ex); }
                }
                Trace.Log($"AR-CONC 内嵌定义已落盘，写入 {n} 处");
            }
            catch (Exception ex) { Trace.Log("RegisterPatFile 异常", ex); }
            return n;
        }

        /// <summary>CAD 用户级 Support 目录：RoamableRootFolder / %APPDATA%\Autodesk 下递归找 Support。</summary>
        private static List<string> SupportDirs()
        {
            var list = new List<string>();
            var roots = new List<string>();
            try
            {
                string roam = HostApplicationServices.Current.RoamableRootFolder;
                if (!string.IsNullOrEmpty(roam)) roots.Add(roam);
            }
            catch { }
            try
            {
                roots.Add(Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Autodesk"));
            }
            catch { }
            foreach (var root in roots)
            {
                if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
                try
                {
                    foreach (var d in Directory.GetDirectories(root, "Support", SearchOption.AllDirectories))
                        if (!list.Contains(d)) list.Add(d);
                }
                catch (Exception ex) { Trace.Log($"SupportDirs 扫描 {root} 异常", ex); }
            }
            return list;
        }

        /// <summary>给 Hatch 套 AR-CONC，三级回退（同 PicFillExt.PatternKit.TryApply）。</summary>
        public static bool TryApply(Hatch hatch, Database db, out string how)
        {
            how = null;
            try   // ① PreDefined
            {
                hatch.SetHatchPattern(HatchPatternType.PreDefined, Pattern);
                how = "PreDefined";
                Trace.Log("SetHatchPattern PreDefined AR-CONC OK");
                return true;
            }
            catch (Exception ex) { Trace.Log("PreDefined AR-CONC 不可用：" + ex.Message); }

            try   // ② CustomDefined（按支持路径搜 .pat）
            {
                hatch.SetHatchPattern(HatchPatternType.CustomDefined, Pattern);
                how = "CustomDefined";
                Trace.Log("SetHatchPattern CustomDefined AR-CONC OK");
                return true;
            }
            catch (Exception ex) { Trace.Log("CustomDefined AR-CONC 失败：" + ex.Message); }

            try   // ③ 内嵌落盘后重试
            {
                if (RegisterPatFile() <= 1)
                {
                    Trace.Log("内嵌落盘失败（Support 目录均不可写）");
                    return false;
                }
                hatch.SetHatchPattern(HatchPatternType.CustomDefined, Pattern);
                how = "CustomDefined(内嵌已装)";
                Trace.Log("SetHatchPattern CustomDefined(内嵌已装) AR-CONC OK");
                return true;
            }
            catch (Exception ex) { Trace.Log("CustomDefined(内嵌已装) 失败", ex); }
            return false;
        }
    }

    /// <summary>UI → 命令上下文的请求（UI 只收集，绝不在回调里碰 Editor）。
    /// 保留最近一次请求：命令结束后按空格/回车重复命令即可继续画下一根柱子。</summary>
    public static class PendingRequest
    {
        private static PutColSettings _pending;
        public static void Submit(PutColSettings s) => _pending = s;
        public static PutColSettings Take() => _pending;
    }

    // ========================================================================
    //  面板：模式（旧版/新版）+ 截面参数 + 偏移；「布置钢柱」交命令上下文执行
    //  ========================================================================
    public class PutColPanel : Window
    {
        private readonly PutColClass _ext;
        private readonly PutColSettings _s;
        private readonly TextBox _tbColl, _tbColwid, _tbBh, _tbFhtl, _tbTcbl, _tbOfsX, _tbOfsY;
        private readonly CheckBox _ckTc, _ckOfs;
        private readonly Button _btnOld, _btnNew;
        private readonly StackPanel _newOnlyHost;

        public PutColPanel(PutColSettings settings, PutColClass ext)
        {
            // 统一主题：自包含主题包（B 打底）+ 宿主字典（A 增强）
            global::DuotabUi.UiKit.MergeTheme(this);
            _s = settings;
            _ext = ext;

            // 面板级兜底：任何 WPF 异常只记日志，绝不把 CAD 带崩
            Dispatcher.UnhandledException += (s, e) =>
            {
                Trace.Log("面板 Dispatcher 未处理异常", e.Exception);
                e.Handled = true;
            };

            Background = DuotabUi.AppBackground;
            Width = 320;

            var root = new StackPanel { Margin = new Thickness(10) };

            // ---- 截面 ----
            var boxCol = new GroupBox { Header = "钢柱截面", Margin = new Thickness(0, 0, 0, 6) };
            var hostCol = new StackPanel { Margin = new Thickness(4) };

            var modeRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            _btnOld = new Button { Content = "旧版", Width = 90, Height = 28, FocusVisualStyle = null, ToolTip = "钢柱绘制-旧：涂料外框 + SOLID 灰度填充 + 钢柱轮廓" };
            _btnNew = new Button { Content = "新版", Width = 90, Height = 28, Margin = new Thickness(6, 0, 0, 0), FocusVisualStyle = null, ToolTip = "钢柱绘制：涂料外框 + 钢柱轮廓 + 角部细线 + 可选灌芯" };
            _btnOld.Click += (s, e) => SetMode(0);
            _btnNew.Click += (s, e) => SetMode(1);
            modeRow.Children.Add(_btnOld);
            modeRow.Children.Add(_btnNew);
            hostCol.Children.Add(modeRow);

            hostCol.Children.Add(Row("长度", out _tbColl, _s.Coll));
            hostCol.Children.Add(Row("宽度", out _tbColwid, _s.Colwid));

            _newOnlyHost = new StackPanel();
            _newOnlyHost.Children.Add(Row("壁厚", out _tbBh, _s.Bh));
            _newOnlyHost.Children.Add(Row("防火涂料厚度", out _tbFhtl, _s.Fhtl));
            hostCol.Children.Add(_newOnlyHost);
            // 灌芯（旧/新版都有）：新版边界=角部细线，旧版边界=钢柱轮廓
            var tcRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
            _ckTc = new CheckBox { Content = "是否灌芯", IsChecked = _s.Tc, VerticalAlignment = VerticalAlignment.Center, FocusVisualStyle = null };
            tcRow.Children.Add(_ckTc);
            tcRow.Children.Add(MakeValueBox(out _tbTcbl, _s.Tcbl, "填充比例"));
            hostCol.Children.Add(tcRow);
            boxCol.Content = hostCol;
            root.Children.Add(boxCol);

            // ---- 偏移 ----
            var boxOfs = new GroupBox { Header = "偏移", Margin = new Thickness(0, 0, 0, 6) };
            var hostOfs = new StackPanel { Margin = new Thickness(4) };
            _ckOfs = new CheckBox { Content = "是否偏移", IsChecked = _s.Ofs, VerticalAlignment = VerticalAlignment.Center, FocusVisualStyle = null, Margin = new Thickness(0, 0, 0, 4) };
            hostOfs.Children.Add(_ckOfs);
            var ofsx = Row("柱长度方向", out _tbOfsX, _s.OfsX);
            var ofsy = Row("柱宽度方向", out _tbOfsY, _s.OfsY);
            hostOfs.Children.Add(ofsx);
            hostOfs.Children.Add(ofsy);
            _ckOfs.Checked += (s, e) => { ofsx.IsEnabled = ofsy.IsEnabled = true; };
            _ckOfs.Unchecked += (s, e) => { ofsx.IsEnabled = ofsy.IsEnabled = false; };
            ofsx.IsEnabled = ofsy.IsEnabled = _ckOfs.IsChecked == true;
            boxOfs.Content = hostOfs;
            root.Children.Add(boxOfs);

            // ---- 底部按钮 ----
            var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };
            var place = DuotabUi.MakeButton("布置钢柱", 110, "拾取插入点后拖拽布置（长边跟随光标方向）", isPrimary: true);
            place.Click += (s, e) => Place();
            var close = DuotabUi.MakeButton("关闭", 80);
            close.Click += (s, e) => Close();
            bar.Children.Add(place);
            bar.Children.Add(close);
            root.Children.Add(bar);

            Content = root;
            SetMode(_s.Mode);
        }

        internal void Reload(PutColSettings s)
        {
            // 设置页改别名后刷新面板参数（简单重建数值框内容）
            _tbColl.Text = NumStr(s.Coll); _tbColwid.Text = NumStr(s.Colwid);
            _tbBh.Text = NumStr(s.Bh); _tbFhtl.Text = NumStr(s.Fhtl);
            _tbTcbl.Text = NumStr(s.Tcbl);
            _tbOfsX.Text = NumStr(s.OfsX); _tbOfsY.Text = NumStr(s.OfsY);
            _ckTc.IsChecked = s.Tc; _ckOfs.IsChecked = s.Ofs;
        }

        private static string NumStr(double v)
            => v == Math.Floor(v) && Math.Abs(v) < 1e12 ? ((long)v).ToString() : v.ToString("G12");

        private static double Parse(TextBox tb, double fallback)
            => double.TryParse(tb.Text?.Trim(), out var v) ? v : fallback;

        private UIElement Row(string label, out TextBox box, double value)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
            var lb = new TextBlock { Text = label, Width = 110, VerticalAlignment = VerticalAlignment.Center, Foreground = DuotabUi.ForegroundBrush };
            box = MakeValueBox(out _, value, label);
            row.Children.Add(lb);
            row.Children.Add(box);
            return row;
        }

        private static TextBox MakeValueBox(out TextBox box, double value, string tip)
        {
            box = new TextBox
            {
                Text = NumStrStatic(value),
                Width = 90,
                Height = 24,
                VerticalContentAlignment = VerticalAlignment.Center,
                ToolTip = tip
            };
            return box;
        }

        private static string NumStrStatic(double v)
            => v == Math.Floor(v) && Math.Abs(v) < 1e12 ? ((long)v).ToString() : v.ToString("G12");

        private void SetMode(int mode)
        {
            _s.Mode = mode;
            _newOnlyHost.Visibility = mode == 1 ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
            // 选中态：强调蓝底白字（基准 Blue #FF0063B1）；未选：白底灰边
            _btnNew.Background = mode == 1 ? DuotabUi.Blue : DuotabUi.NormalBackground;
            _btnNew.Foreground = mode == 1 ? Brushes.White : DuotabUi.ForegroundBrush;
            _btnNew.BorderBrush = mode == 1 ? DuotabUi.Blue : DuotabUi.NormalBorder;
            _btnOld.Background = mode == 0 ? DuotabUi.Blue : DuotabUi.NormalBackground;
            _btnOld.Foreground = mode == 0 ? Brushes.White : DuotabUi.ForegroundBrush;
            _btnOld.BorderBrush = mode == 0 ? DuotabUi.Blue : DuotabUi.NormalBorder;
        }

        /// <summary>收集 → 存盘 → Pending → 关窗 → SendCommand（规范 §4 标准链路：
        /// 命令里要跑 GetPoint/Drag，模式窗必须先关，否则消息循环重入会卡死/崩溃）。</summary>
        private void Place()
        {
            var p = new PutColSettings
            {
                Mode = _s.Mode,
                Coll = Math.Max(1, Parse(_tbColl, 300)),
                Colwid = Math.Max(1, Parse(_tbColwid, 160)),
                Bh = Math.Max(1, Parse(_tbBh, 16)),
                Fhtl = Math.Max(1, Parse(_tbFhtl, 20)),
                Tc = _ckTc.IsChecked == true,
                Tcbl = Math.Max(0.01, Parse(_tbTcbl, 0.5)),
                Ofs = _ckOfs.IsChecked == true,
                OfsX = Parse(_tbOfsX, 0),
                OfsY = Parse(_tbOfsY, 0),
                CommandAlias = _s.CommandAlias
            };
            _ext.SaveSettings(p);
            PendingRequest.Submit(p);
            Close();                                   // 先关窗再交权
            CommandClick.SendCommand(QuickCommand.ExecCommand, true);
        }
    }

    // ========================================================================
    //  设置页：快捷命令别名（带「应用」即时生效）
    //  ========================================================================
    public class SettingsView : UserControl
    {
        private readonly PutColClass _ext;
        private TextBox _aliasBox;
        private readonly TextBlock _aliasFeedback = new TextBlock { Margin = new Thickness(0, 4, 0, 0), Text = "" };

        public SettingsView(PutColClass ext)
        {
            // 统一主题：自包含主题包（B 打底）+ 宿主字典（A 增强）
            global::DuotabUi.UiKit.MergeTheme(this);
            _ext = ext;
            var s = ext.GetSettings();
            Content = BuildUi(s);
        }

        private UIElement BuildUi(PutColSettings s)
        {
            var root = new StackPanel { Margin = new Thickness(4) };
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(DuotabUi.MakeLabel("快捷命令："));
            _aliasBox = new TextBox
            {
                Width = 120,
                Height = 28,
                Text = s.CommandAlias ?? "ZZC",
                Margin = new Thickness(0, 0, 8, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
                Background = DuotabUi.NormalBackground,
                BorderBrush = DuotabUi.NormalBorder
            };
            row.Children.Add(_aliasBox);
            var apply = DuotabUi.MakeButton("应用", 64, "立即生效：规范化并注册该快捷命令（模型/布局空间均可）");
            apply.Click += (snd, e) => ApplyAlias();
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
                _aliasFeedback.Text = $"已生效：在 CAD 命令行输入 {alias} 回车即可打开钢柱布置面板。";
            }
            catch (Exception ex)
            {
                _aliasFeedback.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xD1, 0x34, 0x38));
                _aliasFeedback.Text = "应用失败：" + ex.Message;
            }
        }
    }

    // ========================================================================
    //  Duotab UI 样式基准（ui-style-baseline.md：圆角 5 / #FFE5E5E5 边 /
    //  #FFFBFBFB 底 / 悬停 #FFF6F6F6 / 按压 #FFF0F0F0 / 强调蓝 #FF0063B1）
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
    //  图标：柱截面（外框涂料 + 内实心截面）
    //  ========================================================================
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

            void Rect(double x, double y, double w, double h, string fill, string stroke = "#666666")
            {
                var geo = WpfGeometry.Parse(
                    $"M{x},{y} L{x + w},{y} L{x + w},{y + h} L{x},{y + h} Z");
                geo.Freeze();
                var brush = fill == null ? null
                    : new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(fill));
                if (brush != null) brush.Freeze();
                var pen = new Pen(new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(stroke)), 1);
                pen.Freeze();
                var dg = new GeometryDrawing { Geometry = geo, Brush = brush, Pen = pen };
                dg.Freeze();
                g.Children.Add(dg);
            }

            Rect(3, 3, 18, 18, "#FFF3E1");        // 涂料（浅暖色外框）
            Rect(7, 7, 10, 10, "#FFC53D");        // 钢柱截面
            g.Freeze();
            _group = g;

            var img = new DrawingImage(g);
            img.Freeze();
            _image = img;
        }
    }
}
