// ============================================================================
//  BeamDemoExt —— 钢梁绘制+ v1.6（独立扩展，与 SteelBeamExt 互不影响）
//
//  基于普通多段线 + XData + Overrule 的智能钢梁：
//    · 双线/单线直梁与弧梁，端部 刚接/铰接/悬挑 8 种组合
//    · 图层口径同 SteelBeamExt（虚线/实线/辅助线/文字），编号文字可全局设置
//  画完后：夹点拖长度/位置/梁宽/弧度，起/末端夹点独立切端部；
//  BDDX 延伸梁线到边界（没到就延长、越过就缩回）；BDDCLEAN 降级为普通多段线。
//
//  命令（注册在 "Duotab" 组、CommandFlags 0）：
//    LL1~LL4   连续画直梁（两端刚接/一端刚接/两端铰接/刚接悬挑），S 弹梁宽/比例窗口
//    LH1~LH4   连续画弧梁（三点定弧），S 弹梁宽/比例窗口
//              ↑ 画梁命令与 BDDM/BDDW/BDDNUM/BDDX 别名均可在设置页改
//    BDDEMO   自由画梁（不固定类型），[单双线(M)/类型(T)/梁宽(S)] 关键字
//    BDDINFO  查选中梁参数
//    BDDM     切换单线/双线（批量）
//    BDDW     设置梁宽/比例（批量）
//    BDDX     延伸梁线（批处理：没到边界延长、越过边界缩回）
//    BDDCVT   转换旧梁（普通多段线/直线梁 → 智能梁：反推参数写 XData 后原地重生成）
//    BDDNUM   恢复编号文本
//    BDDCLEAN 移除智能夹点（退化为普通多段线）
//    BDDON    重新挂载智能夹点
// ============================================================================

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows.Media;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Internal;
using Autodesk.AutoCAD.Runtime;
using Duotab.Class;
using Duotab.DocumentTab;
using Duotab.FucPackage;
using Duotab.ViewModel;
using Exception = System.Exception;

namespace BeamDemoExt
{
    public class BeamDemoClass : IDTExtension, INotifyPropertyChanged
    {
        // ---- 多实例防护 ----
        private static int _live;
        private static BeamDemoClass _current;
        private static void DrawCmd() => _current?.CmdDraw();
        private static void InfoCmd() => _current?.CmdInfo();
        // 端部切换/重生成不注册命令：功能经夹点拖拽与内部调用
        private static void RegenCmd() => _current?.CmdRegen();
        private static void TypeCmd() => _current?.CmdType();
        private static void ModeCmd() => _current?.CmdMode();
        private static void WidthCmd() => _current?.CmdWidth();
        private static void NumCmd() => _current?.CmdNum();
        private static void CleanCmd() => _current?.CmdClean();
        private static void OnCmd() => _current?.CmdOn();
        private static void ExtendCmd() => _current?.CmdExtend();
        private static void ConvertCmd() => _current?.CmdConvert();

        private const string DrawCommand  = "BDDEMO";
        private const string InfoCommand  = "BDDINFO";
        private const string CleanCommand = "BDDCLEAN";
        private const string OnCommand    = "BDDON";
        // BDDM/BDDW/BDDNUM/BDDX 改由 DemoCommandRegistry 按设置页别名注册
        // 画梁命令 LL1~LL4（直梁）/ LH1~LH4（弧梁）同样由注册表按别名注册

        private static BeamGripOverrule _gripOverrule;
        private static BeamTransformOverrule _xformOverrule;
        private static bool _overruleOn;

        // ---- 设置（%LocalAppData%\BeamDemoExt\settings.json）----
        private readonly string _settingsPath = DemoSettings.DefaultPath;
        private DemoSettings _settings;

        // 画梁会话默认参数（BDDEMO 用）
        private int _mode = 0;      // 0 双线 1 单线
        private int _type = 1;      // 1..4
        private double _width = 200;
        private double _scale = 100;

        private static readonly object _sync = new object();

        public BeamDemoClass()
        {
            _live++; _current = this;
            Trace.Log("================ 新实例 ctor ================");
            try { _settings = DemoSettings.Load(_settingsPath); }
            catch (Exception ex) { Trace.Log("ctor Load 设置失败", ex); _settings = new DemoSettings(); }
            BeamGeom.ShowNumbers = _settings.ShowNumber;
            BeamGeom.NumberText = _settings.NumberText;
            try
            {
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
                Utils.AddCommand("Duotab", DrawCommand, DrawCommand, (CommandFlags)0, new CommandCallback(DrawCmd));
                Utils.AddCommand("Duotab", InfoCommand, InfoCommand, (CommandFlags)0, new CommandCallback(InfoCmd));
                Utils.AddCommand("Duotab", CleanCommand, CleanCommand, (CommandFlags)0, new CommandCallback(CleanCmd));
                Utils.AddCommand("Duotab", OnCommand, OnCommand, (CommandFlags)0, new CommandCallback(OnCmd));
                // LL1~LL4 / LH1~LH4 + BDDT/BDDM/BDDREGEN/BDDW/BDDNUM（别名可在设置页改）
                DemoCommandRegistry.RegisterAll(_settings);
                Trace.Log("命令注册完成, aliases=" + DemoCommandRegistry.AliasesText());
            }
            catch (Exception ex) { Trace.Log("Initial 异常", ex); }
        }

        public void Dispose()
        {
            _live--;
            Trace.Log($"Dispose (_live={_live})");
            if (_live <= 0)
            {
                RemoveOverruleSafe();
                DemoCommandRegistry.UnregisterAll();
                foreach (var c in new[] { DrawCommand, InfoCommand, CleanCommand, OnCommand })
                    try { Utils.RemoveCommand("Duotab", c); } catch { }
                _current = null;
            }
        }

        // ---------------- 设置（设置页调用） ----------------
        internal DemoSettings GetSettings()
        {
            _settings = DemoSettings.Load(_settingsPath);   // 每次进设置都读盘
            return _settings;
        }

        /// <summary>保存设置并立即重注册全部快捷命令。</summary>
        internal void ApplySettings(DemoSettings s)
        {
            _settings = s ?? new DemoSettings();
            BeamGeom.ShowNumbers = _settings.ShowNumber;
            BeamGeom.NumberText = _settings.NumberText;
            _settings.Save(_settingsPath);
            DemoCommandRegistry.RegisterAll(_settings);
        }

    // ---------------- Overrule 开关 ----------------
    internal static void EnsureOverrule()
        {
            if (!_overruleOn)
            {
                _gripOverrule = _gripOverrule ?? new BeamGripOverrule();
                _xformOverrule = _xformOverrule ?? new BeamTransformOverrule();
                Overrule.AddOverrule(RXObject.GetClass(typeof(Polyline)), _gripOverrule, false);
                Overrule.AddOverrule(RXObject.GetClass(typeof(Polyline)), _xformOverrule, false);
                _overruleOn = true;
                Trace.Log("Overrule 已注册");
            }
        }

        private static void RemoveOverruleSafe()
        {
            if (!_overruleOn) return;
            try { Overrule.RemoveOverrule(RXObject.GetClass(typeof(Polyline)), _gripOverrule); } catch (Exception ex) { Trace.Log("移除 GripOverrule 失败", ex); }
            try { Overrule.RemoveOverrule(RXObject.GetClass(typeof(Polyline)), _xformOverrule); } catch (Exception ex) { Trace.Log("移除 TransformOverrule 失败", ex); }
            _overruleOn = false;
            Trace.Log("Overrule 已移除");
        }

        private BeamGeom CurrentGeom()
        {
            return new BeamGeom
            {
                Mode = _mode,
                Type = _type,
                Size = _mode == 0 ? _width : _scale,
            };
        }

        // ---------------- BDDEMO：连续画梁 ----------------
        private void CmdDraw()
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            var ed = doc.Editor;
            try
            {
                EnsureOverrule();
                ed.WriteMessage("\n钢梁绘制+：指定梁起点（M 切单双线，T 切类型，S 改梁宽/比例）。");

                while (true)
                {
                    var opt = new PromptPointOptions("\n指定梁起点")
                    {
                        AllowNone = true,
                    };
                    opt.Keywords.Add("M", "单双线(M)", "单双线(M)");
                    opt.Keywords.Add("T", "类型(T)", "类型(T)");
                    opt.Keywords.Add("S", "S", _mode == 0 ? "梁宽(S)" : "改比例(S)");
                    var res = ed.GetPoint(opt);

                    if (res.Status == PromptStatus.Keyword)
                    {
                        HandleKeyword(ed, res.StringResult);
                        continue;
                    }
                    if (res.Status != PromptStatus.OK) break;   // 回车/Esc 结束
                    var p1 = res.Value;

                    // 弧中点先于终点（对齐 SteelBeamExt DH* 顺序；回车 = 直梁）
                    Point3d pm = Point3d.Origin;
                    bool hasMid = false;
                    var optM = new PromptPointOptions("\n指定弧中点（回车 = 直梁）")
                    {
                        UseBasePoint = true,
                        BasePoint = p1,
                        AllowNone = true,
                    };
                    var resM = ed.GetPoint(optM);
                    if (resM.Status == PromptStatus.OK)
                    {
                        pm = resM.Value;
                        hasMid = true;
                    }
                    else if (resM.Status != PromptStatus.None)
                    {
                        continue;   // Esc 取消本次
                    }

                    var opt2 = new PromptPointOptions("\n指定梁终点")
                    {
                        UseBasePoint = true,
                        BasePoint = hasMid ? pm : p1,
                    };
                    var res2 = ed.GetPoint(opt2);
                    if (res2.Status != PromptStatus.OK) continue;
                    var p2 = res2.Value;
                    if ((p2 - p1).Length < 50)
                    {
                        ed.WriteMessage("\n梁长太短（<50），忽略。");
                        continue;
                    }

                    var g = CurrentGeom();
                    g.S = p1;
                    g.E = p2;
                    g.IsArc = false;
                    g.M = pm;

                    if (hasMid)
                    {
                        if (Math.Abs((pm - p1).CrossProduct(p2 - p1).Z) < 1e-6)
                        {
                            ed.WriteMessage("\n弧中点在起终点连线上（三点共线），按直梁绘制。");
                        }
                        else
                        {
                            g.IsArc = true;
                        }
                    }
                    BeamGeom.DrawFull(doc, g);   // 梁体 + 辅助线 + 编号 + XData 单事务

                    ed.WriteMessage(string.Format(
                        "\n{0}·{1} 已绘制，{2}={3:0.#}。",
                        g.ModeName, g.TypeName,
                        g.IsDouble ? "梁宽" : "比例S", g.Size));
                }
                ed.WriteMessage("\n画梁结束。");
            }
            catch (Exception ex)
            {
                Trace.Log("BDDEMO 异常", ex);
                try { ed.WriteMessage("\nBDDEMO 执行失败：" + ex.Message); } catch { }
            }
        }

        private void HandleKeyword(Editor ed, string kw)
        {
            if (kw == "M")
            {
                _mode = _mode == 0 ? 1 : 0;
                ed.WriteMessage($"\n已切换为{(_mode == 0 ? "双线" : "单线")}。");
            }
            else if (kw == "T")
            {
                _type = _type % 4 + 1;
                ed.WriteMessage($"\n端部类型：{_type}（两端刚接/一端刚接/两端铰接/刚接悬挑）。");
            }
            else if (kw == "S")
            {
                // 弹输入窗口（下拉可输入 + 显示梁编号/单线模式复选框），全局生效
                if (_settings == null) _settings = DemoSettings.Load(_settingsPath);
                if (_mode == 0)
                {
                    var win = new BeamWidthWindow(_width, "自由画梁", _settings.NumberText,
                                                  _settings.ShowNumber, _settings.SingleMode);
                    bool? ok = null;
                    try { ok = Application.ShowModalWindow(win); } catch { ok = win.ShowDialog(); }
                    if (ok == true && win.BeamWidth > 0)
                    {
                        _width = win.BeamWidth;
                        _settings.ShowNumber = win.ShowNumber;
                        _settings.SingleMode = win.SingleMode;
                        if (!string.IsNullOrEmpty(win.NumberText)) _settings.NumberText = win.NumberText;
                        BeamGeom.ShowNumbers = _settings.ShowNumber;
                        BeamGeom.NumberText = _settings.NumberText;
                        PersistGlobalSize();
                        ed.WriteMessage($"\n梁宽（全局）：{_width:0.##}；编号：{_settings.NumberText}（{(_settings.ShowNumber ? "显示" : "不显示")}）；模式：{(_settings.SingleMode ? "单线" : "双线")}。");
                    }
                }
                else
                {
                    var win = new ScaleWindow(_scale, _settings.NumberText, _settings.ShowNumber,
                                              _settings.SingleMode);
                    bool? ok = null;
                    try { ok = Application.ShowModalWindow(win); } catch { ok = win.ShowDialog(); }
                    if (ok == true && win.Scale > 0)
                    {
                        _scale = win.Scale;
                        _settings.ShowNumber = win.ShowNumber;
                        _settings.SingleMode = win.SingleMode;
                        if (!string.IsNullOrEmpty(win.NumberText)) _settings.NumberText = win.NumberText;
                        BeamGeom.ShowNumbers = _settings.ShowNumber;
                        BeamGeom.NumberText = _settings.NumberText;
                        PersistGlobalSize();
                        DemoSync.NotifyApplied(_settings.SingleMode);   // 插件页/设置页开关同步
                        ed.WriteMessage($"\n比例 S = {_scale:0.##}；编号：{_settings.NumberText}（{(_settings.ShowNumber ? "显示" : "不显示")}）；模式：{(_settings.SingleMode ? "单线" : "双线")}。");
                    }
                }
            }
        }

        /// <summary>画梁中改梁宽/比例后同步到全局设置并持久化（对齐 SteelBeamExt 的全局语义）。</summary>
        private void PersistGlobalSize()
        {
            try
            {
                if (_settings == null) _settings = DemoSettings.Load(_settingsPath);
                _settings.BeamWidth = _width;
                _settings.Scale = _scale;
                _settings.Save(_settingsPath);
            }
            catch (Exception ex) { Trace.Log("PersistGlobalSize: " + ex.Message); }
        }

        // ---------------- 快捷命令入口（LL*/LH* 与工具命令别名） ----------------
        /// <summary>LL1~LL4 / LH1~LH4 回调：按索引跑第 i 种梁（每次重新读盘，设置改完立刻生效）。</summary>
        internal static void RunByIndex(int index)
        {
            var ext = _current;
            if (ext == null) return;
            lock (_sync)
            {
                try
                {
                    ext._settings = DemoSettings.Load(ext._settingsPath);
                    if (index < 0 || index >= ext._settings.Types.Count) return;
                    ext.CmdDrawType(ext._settings.Types[index], ext._settings);
                }
                catch (Exception ex)
                {
                    Trace.Log("RunByIndex(" + index + ")", ex);
                    try
                    {
                        Application.DocumentManager.MdiActiveDocument?.Editor
                            .WriteMessage("\n画梁出错：" + ex.Message);
                    }
                    catch { }
                }
            }
        }

        /// <summary>BDDM/BDDW/BDDNUM/BDDX 别名回调：按 Key 分发（端部切换/重生成经夹点与内部调用，不注册命令）。</summary>
        internal static void RunToolByKey(string key)
        {
            switch (key)
            {
                case "MODE": ModeCmd(); break;
                case "WIDTH": WidthCmd(); break;
                case "NUM": NumCmd(); break;
                case "EXTEND": ExtendCmd(); break;
                case "CONVERT": ConvertCmd(); break;
            }
        }

        /// <summary>梁类型 Key 尾字符 → 端部类别（1 两端刚接 / 2 一端刚接 / 3 两端铰接 / 4 刚接悬挑）。</summary>
        private static int KindIndex(BeamTypeDef t)
        {
            int k = 1;
            if (!string.IsNullOrEmpty(t.Key))
            {
                char last = t.Key[t.Key.Length - 1];
                if (last >= '1' && last <= '4') k = last - '0';
            }
            return k;
        }

        // ---------------- LL*/LH*：固定类型的连续画梁 ----------------
        private void CmdDrawType(BeamTypeDef t, DemoSettings s)
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null || t == null) return;
            var ed = doc.Editor;
            try
            {
                EnsureOverrule();
                // 单双线为全局设置：单线模式下即使双线类型的命令也按单线出图
                bool dblType = t.DoubleLine && !s.SingleMode;
                ed.WriteMessage(dblType
                    ? string.Format("\n【{0}】双线，梁宽 {1:0.##}。", t.Name, s.BeamWidth)
                    : string.Format("\n【{0}】单线，比例系数 S = {1:0.##}。", t.Name, s.Scale));

                int count = 0;
                while (true)
                {
                    // 对齐 SteelBeamExt 的提示格式；[梁宽(S)] 由关键字机制自动追加，不手动嵌入
                    Point3d p1;
                    string head = count == 0 ? "指定" + t.Name + "起点" : "指定下一条梁起点";
                    string tail = count == 0 ? "" : "（回车结束）";
                    if (AskPoint(ed, t, s, string.Format("\n{0}{1}: ", head, tail),
                                 count > 0, null, out p1) != AskResult.Ok) break;

                    Point3d pm = Point3d.Origin;
                    bool hasMid = false;
                    if (t.IsArc)
                    {
                        string mmsg = string.Format("\n指定弧中点 <{0:0.##}, {1:0.##}>: ", p1.X, p1.Y);
                        Point3d q;
                        if (AskPoint(ed, t, s, mmsg, false, p1, out q) != AskResult.Ok) break;
                        pm = q;
                        hasMid = true;
                    }

                    Point3d p2;
                    string emsg = "\n指定梁终点: ";
                    if (AskPoint(ed, t, s, emsg, false, hasMid ? (Point3d?)pm : p1, out p2) != AskResult.Ok) break;

                    if ((p2 - p1).Length < 50)
                    {
                        ed.WriteMessage("\n梁长太短（<50），忽略。");
                        continue;
                    }

                    if (hasMid && Math.Abs((pm - p1).CrossProduct(p2 - p1).Z) < 1e-6)
                    {
                        ed.WriteMessage("\n三点共线，无法定弧，本次未画（弧中点需偏出起终点连线）。");
                        continue;
                    }

                    // 单双线为全局设置（窗口复选框/设置页）：勾选单线模式后所有画梁命令都出单线
                    bool dbl = t.DoubleLine && !s.SingleMode;
                    int kind = KindIndex(t);
                    var g = new BeamGeom
                    {
                        Mode = dbl ? 0 : 1,
                        Type = dbl ? kind : BeamGeom.DoubleTypeToSingle(kind),
                        Size = dbl ? s.BeamWidth : s.Scale,   // 每次取全局设置（S 弹窗改完即生效）
                        S = p1,
                        E = p2,
                        IsArc = hasMid,
                        M = pm,
                    };

                    BeamGeom.DrawFull(doc, g);   // 梁体 + 辅助线 + 编号 + XData 单事务
                    count++;

                    ed.WriteMessage(string.Format(
                        "\n{0}·{1} 已绘制，{2}={3:0.#}。",
                        g.ModeName, g.TypeName,
                        g.IsDouble ? "梁宽" : "比例S", g.Size));
                }
                if (count > 0) ed.WriteMessage(string.Format("\n共绘制 {0} 条梁。", count));
                ed.WriteMessage("\n画梁结束。");
            }
            catch (Exception ex)
            {
                Trace.Log("CmdDrawType 异常", ex);
                try { ed.WriteMessage("\n[" + t.Alias + "] 执行失败：" + ex.Message); } catch { }
            }
        }

        private enum AskResult { Ok, End }

        /// <summary>
        /// 取点提示（对齐 SteelBeamExt 的 AskPoint）：内嵌 S 关键字，名称随实际单双线
        /// （双线=[梁宽(S)] / 单线=[改比例(S)]，S 窗口里切单线模式后下一条提示自动跟着变），
        /// 按 S 弹出输入窗口（双线=梁宽选项 / 单线=出图比例），改完继续原提示。
        /// </summary>
        private AskResult AskPoint(Editor ed, BeamTypeDef t, DemoSettings s, string msg, bool allowNone,
                                   Point3d? basePt, out Point3d pt)
        {
            pt = Point3d.Origin;
            while (true)
            {
                var o = new PromptPointOptions(msg) { AllowNone = allowNone };
                if (basePt.HasValue) { o.UseBasePoint = true; o.BasePoint = basePt.Value; }
                o.Keywords.Add("S", "S", (t.DoubleLine && !s.SingleMode) ? "梁宽(S)" : "改比例(S)");

                PromptPointResult r;
                try { r = ed.GetPoint(o); }
                catch (Exception ex) { Trace.Log("AskPoint GetPoint: " + ex); return AskResult.End; }

                switch (r.Status)
                {
                    case PromptStatus.OK:
                        pt = r.Value;
                        return AskResult.Ok;
                    case PromptStatus.Keyword:
                        HandleSKeyword(ed, t, s, r.StringResult);
                        continue;                     // 改完继续原来的提示
                    default:
                        return AskResult.End;         // 回车 / 右键 / Esc
                }
            }
        }

        /// <summary>S 关键字：弹出 SteelBeamExt 同款输入窗口（下拉可输入 + 显示梁编号/单线模式复选框），
        /// 梁宽/比例/编号显示/单双线均为全局设置并持久化。</summary>
        private void HandleSKeyword(Editor ed, BeamTypeDef t, DemoSettings s, string kw)
        {
            if (!string.Equals(kw, "S", StringComparison.OrdinalIgnoreCase)) return;
            try
            {
                if (_settings == null) _settings = DemoSettings.Load(_settingsPath);
                bool dbl = t.DoubleLine && !s.SingleMode;   // 实际单双线（全局单线模式优先）
                if (dbl)
                {
                    var win = new BeamWidthWindow(_settings.BeamWidth, t.Name, _settings.NumberText,
                                                  _settings.ShowNumber, _settings.SingleMode);
                    bool? ok = null;
                    try { ok = Application.ShowModalWindow(win); } catch { ok = win.ShowDialog(); }
                    if (ok != true || win.BeamWidth <= 0) return;
                    _settings.BeamWidth = win.BeamWidth;
                    _settings.ShowNumber = win.ShowNumber;
                    _settings.SingleMode = win.SingleMode;
                    if (!string.IsNullOrEmpty(win.NumberText)) _settings.NumberText = win.NumberText;
                    BeamGeom.ShowNumbers = _settings.ShowNumber;
                    BeamGeom.NumberText = _settings.NumberText;
                    _settings.Save(_settingsPath);
                    DemoSync.NotifyApplied(_settings.SingleMode);   // 插件页/设置页开关同步
                    ed.WriteMessage(string.Format("\n梁宽（全局）：{0:0.##}；编号：{1}（{2}）；模式：{3}。",
                        _settings.BeamWidth, _settings.NumberText,
                        _settings.ShowNumber ? "显示" : "不显示",
                        _settings.SingleMode ? "单线" : "双线"));
                }
                else
                {
                    var win = new ScaleWindow(_settings.Scale, _settings.NumberText, _settings.ShowNumber,
                                              _settings.SingleMode);
                    bool? ok = null;
                    try { ok = Application.ShowModalWindow(win); } catch { ok = win.ShowDialog(); }
                    if (ok != true || win.Scale <= 0) return;
                    _settings.Scale = win.Scale;
                    _settings.ShowNumber = win.ShowNumber;
                    _settings.SingleMode = win.SingleMode;
                    if (!string.IsNullOrEmpty(win.NumberText)) _settings.NumberText = win.NumberText;
                    BeamGeom.ShowNumbers = _settings.ShowNumber;
                    BeamGeom.NumberText = _settings.NumberText;
                    _settings.Save(_settingsPath);
                    DemoSync.NotifyApplied(_settings.SingleMode);   // 插件页/设置页开关同步
                    ed.WriteMessage(string.Format("\n比例 S = {0:0.##}；编号：{1}（{2}）；模式：{3}。",
                        _settings.Scale, _settings.NumberText,
                        _settings.ShowNumber ? "显示" : "不显示",
                        _settings.SingleMode ? "单线" : "双线"));
                }
            }
            catch (Exception ex) { Trace.Log("HandleSKeyword: " + ex); }
        }

        // ---------------- 选中梁的公共工具（事务内编辑） ----------------
        private void EditBeam(Editor ed, string msg, Action<Editor, Polyline, BeamGeom> act)
        {
            var d = Application.DocumentManager.MdiActiveDocument;
            var opt = new PromptEntityOptions(msg)
            {
                AllowNone = false,
            };
            opt.SetRejectMessage("\n请选演示梁（带 BDDEMO 数据的多段线）");
            opt.AddAllowedClass(typeof(Polyline), true);
            var res = ed.GetEntity(opt);
            if (res.Status != PromptStatus.OK) return;

            using (d.LockDocument())
            using (var tr = d.TransactionManager.StartTransaction())
            {
                var pl = tr.GetObject(res.ObjectId, OpenMode.ForWrite) as Polyline;
                if (pl == null)
                {
                    ed.WriteMessage("\n请选多段线。");
                    tr.Commit();
                    return;
                }
                var g = BeamGeom.FromEntity(pl);
                if (g == null)
                {
                    ed.WriteMessage("\n选中的不是演示梁（无 BDDEMO 数据）。");
                    tr.Commit();
                    return;
                }
                act(ed, pl, g);
                tr.Commit();
            }
        }

        // ---------------- BDDINFO ----------------
        private void CmdInfo()
        {
            var d = Application.DocumentManager.MdiActiveDocument;
            var ed = d?.Editor;
            try
            {
                EditBeam(ed, "\n选择演示梁", (e, pl, g) =>
                {
                    e.WriteMessage(
                        "\n--- 演示梁 ---" +
                        $"\n模式: {g.ModeName}  端部: {g.TypeName}" +
                        $"\n{(g.IsDouble ? "梁宽" : "比例S")}: {g.Size:0.#}" +
                        $"\n起止点: ({g.S.X:0.#},{g.S.Y:0.#}) → ({g.E.X:0.#},{g.E.Y:0.#})" +
                        $"\n辅助线: {(g.AuxLineId == ObjectId.Null ? "无" : "已挂")}" +
                        $"  编号: {(g.NumTextId == ObjectId.Null ? "无" : "已挂")}" +
                        $"\n夹点状态: {(_overruleOn ? "已挂载" : "普通多段线（BDDON 恢复）")}");
                });
            }
            catch (Exception ex)
            {
                Trace.Log("BDDINFO 异常", ex);
                try { ed.WriteMessage("\nBDDINFO 执行失败：" + ex.Message); } catch { }
            }
        }

        // ---------------- BDDREGEN / BDDT / BDDM ----------------
        private void CmdRegen()
        {
            var ed = Application.DocumentManager.MdiActiveDocument?.Editor;
            try
            {
                EditBeam(ed, "\n选择要重生成的演示梁", (e, pl, g) =>
                {
                    BeamGeom.Regenerate(pl, g);
                    e.WriteMessage("\n已按当前参数重生成（梁体/辅助线/编号/XData）。");
                });
            }
            catch (Exception ex)
            {
                Trace.Log("BDDREGEN 异常", ex);
                try { ed.WriteMessage("\nBDDREGEN 执行失败：" + ex.Message); } catch { }
            }
        }

        private void CmdType()
        {
            var ed = Application.DocumentManager.MdiActiveDocument?.Editor;
            try
            {
                EditBeam(ed, "\n选择要切换端部类型的演示梁", (e, pl, g) =>
                {
                    g.Type = BeamGeom.CycleType(g.Type, 1, g.IsDouble, g.IsArc);
                    BeamGeom.Regenerate(pl, g);
                    e.WriteMessage($"\n端部类型 → {g.TypeName}，已重生成。");
                });
            }
            catch (Exception ex)
            {
                Trace.Log("BDDT 异常", ex);
                try { ed.WriteMessage("\nBDDT 执行失败：" + ex.Message); } catch { }
            }
        }

        /// <summary>框选演示梁（BDDM/BDDW 批量用）。返回梁体列表；未选中返回 null。</summary>
        private static List<Polyline> SelectBeams(Editor ed, string msg)
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            ed.WriteMessage(msg);
            var psr = ed.GetSelection();
            if (psr.Status != PromptStatus.OK || psr.Value.Count == 0) return null;
            var list = new List<Polyline>();
            using (doc.LockDocument())
            using (var tr = doc.TransactionManager.StartTransaction())
            {
                foreach (ObjectId id in psr.Value.GetObjectIds())
                {
                    var pl = tr.GetObject(id, OpenMode.ForRead) as Polyline;
                    if (pl == null || pl.IsErased) continue;
                    if (BeamGeom.FromEntity(pl) == null) continue;   // 只认带 BDDEMO 数据的梁
                    list.Add(pl);
                }
                tr.Commit();
            }
            return list;
        }

        private void CmdMode()
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            var ed = doc.Editor;
            try
            {
                var beams = SelectBeams(ed, "\n选择要切换单双线的梁（窗选/框选，回车结束）: ");
                if (beams == null || beams.Count == 0) { ed.WriteMessage("\n未选中演示梁（带 BDDEMO 数据的多段线）。"); return; }
                int n = 0;
                using (doc.LockDocument())
                using (var tr = doc.TransactionManager.StartTransaction())
                {
                    foreach (var pl in beams)
                    {
                        pl.UpgradeOpen();
                        var g = BeamGeom.FromEntity(pl);
                        if (g == null) continue;
                        bool nowDouble = !g.IsDouble;
                        g.Mode = nowDouble ? 0 : 1;
                        // 端部形态对应切换：刚接/铰接方向语义尽量保留
                        g.Type = nowDouble
                            ? BeamGeom.SingleTypeToDouble(g.Type)
                            : BeamGeom.DoubleTypeToSingle(g.Type);
                        if (!nowDouble && g.Size > 500) g.Size = 100;   // 双线梁宽→单线比例的粗略换算保护
                        if (nowDouble && g.Size < 50) g.Size = 200;
                        BeamGeom.Regenerate(pl, g);
                        n++;
                    }
                    tr.Commit();
                }
                ed.WriteMessage("\n单双线切换完成，共 " + n + " 根。");
            }
            catch (Exception ex)
            {
                Trace.Log("BDDM 异常", ex);
                try { ed.WriteMessage("\nBDDM 执行失败：" + ex.Message); } catch { }
            }
        }

        // ---------------- BDDNUM：恢复编号文本 ----------------
        private void CmdNum()
        {
            var ed = Application.DocumentManager.MdiActiveDocument?.Editor;
            try
            {
                EditBeam(ed, "\n选择要恢复编号文本的演示梁", (e, pl, g) =>
                {
                    BeamGeom.EnsureNumberText(pl);
                    e.WriteMessage($"\n编号文本已恢复（{g.ModeName}，沿用原属性与内容，无内容时为 GL1）。");
                });
            }
            catch (Exception ex)
            {
                Trace.Log("BDDNUM 异常", ex);
                try { ed.WriteMessage("\nBDDNUM 执行失败：" + ex.Message); } catch { }
            }
        }

        // ---------------- BDDW：数值设置梁宽/比例 ----------------
        private void CmdWidth()
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            var ed = doc.Editor;
            try
            {
                var beams = SelectBeams(ed, "\n选择要设置宽度的梁（窗选/框选，回车结束）: ");
                if (beams == null || beams.Count == 0) { ed.WriteMessage("\n未选中演示梁（带 BDDEMO 数据的多段线）。"); return; }

                // 输入一次，应用到全部选中梁（双线=梁宽，单线=比例 S）
                double def = 200;
                using (doc.LockDocument())
                using (var tr0 = doc.TransactionManager.StartTransaction())
                {
                    var g0 = BeamGeom.FromEntity(beams[0]);
                    if (g0 != null) def = g0.Size;
                    tr0.Commit();
                }
                var opt = new PromptDoubleOptions("\n输入梁宽（单线梁按比例 S 应用） <" + def.ToString("0.#") + ">:")
                {
                    AllowNegative = false,
                    AllowZero = false,
                    DefaultValue = def,
                    UseDefaultValue = true,
                };
                var res = ed.GetDouble(opt);
                if (res.Status != PromptStatus.OK) return;
                double v = Math.Round(res.Value * 10) / 10;

                int n = 0;
                using (doc.LockDocument())
                using (var tr = doc.TransactionManager.StartTransaction())
                {
                    foreach (var pl in beams)
                    {
                        pl.UpgradeOpen();
                        var g = BeamGeom.FromEntity(pl);
                        if (g == null) continue;
                        g.Size = g.IsDouble ? Math.Max(20, v) : Math.Max(10, v);
                        BeamGeom.Regenerate(pl, g);
                        n++;
                    }
                    tr.Commit();
                }
                ed.WriteMessage("\n梁宽/比例 → " + v.ToString("0.#") + "，已重生成 " + n + " 根。");
            }
            catch (Exception ex)
            {
                Trace.Log("BDDW 异常", ex);
                try { ed.WriteMessage("\nBDDW 执行失败：" + ex.Message); } catch { }
            }
        }

        // ---------------- BDDX：延伸梁线（批处理：延长 + 缩边） ----------------
        /// <summary>
        /// 框选范围内的梁逐根检测：两端都必须落在边界图层（设置页配置，默认钢梁边）曲线上。
        /// 端点没到边界 → 沿轴线自动<b>延长</b>到边界；端点越过边界 → <b>缩回</b>到最近的边界交点
        /// （直梁沿轴线、弧梁沿三点圆）。单端变化量超过最大长度（设置页配置，默认 500）
        /// 或找不到交点 → 整根梁不修改。
        /// </summary>
        private void CmdExtend()
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            var ed = doc.Editor;
            try
            {
                EnsureOverrule();
                _settings = DemoSettings.Load(_settingsPath);   // 每次现读，设置页改完立刻生效
                Trace.Log("BDDX 开始 BoundaryLayers=" + _settings.BoundaryLayers
                    + " MaxExtendLen=" + _settings.MaxExtendLen);
                var layers = _settings.BoundaryLayerList();
                if (layers.Length == 0)
                {
                    ed.WriteMessage("\n请先在设置页配置边界图层（延长梁线）。");
                    return;
                }

                // ---- 1. 选择范围 ----
                ed.WriteMessage("\n选择要检测的梁范围（窗选/框选），边界图层："
                    + string.Join("、", layers) + "，单端上限 " + _settings.MaxExtendLen.ToString("0.#") + "。");
                var pso = new PromptSelectionOptions();
                var psr = ed.GetSelection(pso);
                if (psr.Status != PromptStatus.OK || psr.Value.Count == 0) return;
                Trace.Log("BDDX 选中 " + psr.Value.Count + " 个对象");

                using (doc.LockDocument())
                using (var tr = doc.TransactionManager.StartTransaction())
                {
                    // ---- 2. 过滤出范围内的演示梁 ----
                    var beams = new List<Polyline>();
                    var selKinds = new Dictionary<string, int>();
                    foreach (ObjectId id in psr.Value.GetObjectIds())
                    {
                        var ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                        if (ent == null || ent.IsErased) continue;
                        var k = ent.GetType().Name;
                        selKinds[k] = selKinds.ContainsKey(k) ? selKinds[k] + 1 : 1;
                        var pl = ent as Polyline;
                        if (pl == null) continue;
                        if (BeamGeom.FromEntity(pl) == null) continue;   // 只认带 BDDEMO 数据的梁
                        beams.Add(pl);
                    }
                    Trace.Log("BDDX 选择内容 " + string.Join(",", selKinds.Select(kv => kv.Key + "×" + kv.Value))
                        + "；演示梁 " + beams.Count);
                    if (beams.Count == 0)
                    {
                        ed.WriteMessage("\n范围内没有演示梁（带 BDDEMO 数据的多段线）。选中内容："
                            + string.Join("、", selKinds.Select(kv => kv.Key + "×" + kv.Value))
                            + "\n提示：本命令只处理由 LL*/LH*/BDDEMO 画出的梁；"
                            + "若梁执行过 BDDCLEAN 会丢失数据，需先 BDDON 恢复。");
                        tr.Commit();
                        return;
                    }

                    // ---- 3. 收集边界图层上的曲线 id（先不排除任何梁，逐梁处理时再排除自身） ----
                    //  先做图层诊断：配置的图层是否存在
                    var lt = (LayerTable)tr.GetObject(doc.Database.LayerTableId, OpenMode.ForRead);
                    foreach (var lyr in layers)
                        if (!lt.Has(lyr))
                            ed.WriteMessage("\n[诊断] 图层表中不存在图层「" + lyr
                                + "」（检查设置页拼写，注意区分 -实线/-虚线 后缀）。");

                    var bt = (BlockTable)tr.GetObject(doc.Database.BlockTableId, OpenMode.ForRead);
                    var ms = (BlockTableRecord)tr.GetObject(
                        bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                    var bndIds = new List<ObjectId>();
                    var bndPerLayer = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    foreach (var lyr in layers) bndPerLayer[lyr] = 0;
                    foreach (ObjectId id in ms)
                    {
                        var c = tr.GetObject(id, OpenMode.ForRead) as Curve;
                        if (c == null || c.IsErased) continue;
                        bool hit = false;
                        foreach (var lyr in layers)
                            if (string.Equals(c.Layer, lyr, StringComparison.OrdinalIgnoreCase))
                            { hit = true; bndPerLayer[lyr]++; break; }
                        if (hit) bndIds.Add(id);
                    }
                    Trace.Log("BDDX 边界曲线 " + bndIds.Count + " 条："
                        + string.Join(",", bndPerLayer.Select(kv => kv.Key + "=" + kv.Value)));
                    if (bndIds.Count == 0)
                    {
                        // 列出图里实际存在的 S- 图层，帮用户对出正确图层名
                        var sLayers = new List<string>();
                        foreach (ObjectId lid in lt)
                        {
                            var ltr = (LayerTableRecord)tr.GetObject(lid, OpenMode.ForRead);
                            if (ltr.Name.StartsWith("S-", StringComparison.OrdinalIgnoreCase)
                                || ltr.Name.IndexOf("钢", StringComparison.Ordinal) >= 0)
                                sLayers.Add(ltr.Name);
                        }
                        ed.WriteMessage("\n边界图层上没有曲线：" + string.Join("、", layers));
                        if (sLayers.Count > 0)
                            ed.WriteMessage("\n图中现有的相关图层：" + string.Join("、", sLayers.Take(15))
                                + (sLayers.Count > 15 ? " …" : ""));
                        ed.WriteMessage("\n提示：边界只识别模型空间顶层的曲线，块内部（如做成块的钢柱）"
                            + "与冻结图层上的对象不算。");
                        tr.Commit();
                        return;
                    }
                    ed.WriteMessage("\n边界曲线 " + bndIds.Count + " 条（"
                        + string.Join("，", bndPerLayer.Select(kv => kv.Key + " " + kv.Value)) + "）。");

                    // ---- 4. 逐梁检测两端并延长 ----
                    int extended = 0, untouched = 0, skipped = 0;
                    foreach (var pl in beams)
                    {
                        try
                        {
                        pl.UpgradeOpen();
                        var g = BeamGeom.FromEntity(pl);
                        if (g == null) continue;

                        // 边界曲线每次现开（前面梁延长后的新几何也能当边界）。
                        // 只排除当前梁自己的图元：梁体 + 它的辅助线/编号（XData 句柄），
                        // 否则自己贴合自己永远"已到位"；其他被选中的梁都可作为边界。
                        var selfIds = new HashSet<ObjectId> { pl.ObjectId };
                        if (g.AuxLineId != ObjectId.Null) selfIds.Add(g.AuxLineId);
                        if (g.NumTextId != ObjectId.Null) selfIds.Add(g.NumTextId);
                        var bnds = new List<Curve>();
                        foreach (var id in bndIds)
                        {
                            if (selfIds.Contains(id)) continue;
                            var c = tr.GetObject(id, OpenMode.ForRead) as Curve;
                            if (c != null && !c.IsErased) bnds.Add(c);
                        }

                        // 起端：已贴合 → 通过；否则延伸/缩边到边界
                        bool extS = false, extE = false, trimS = false, trimE = false;
                        double lenS = 0, lenE = 0;
                        string errS = null, errE = null;
                        bool touchS = BeamGeom.EndTouches(g, false, bnds);
                        bool touchE = BeamGeom.EndTouches(g, true, bnds);
                        Trace.Log(string.Format(
                            "BDDX [{0}] {1} 起{2} 末{3}", pl.Handle, g.TypeName,
                            touchS ? "贴合" : "未贴合", touchE ? "贴合" : "未贴合"));
                        if (!touchS)
                        {
                            if (!BeamGeom.ExtendEnd(g, false, bnds, _settings.MaxExtendLen,
                                                    out lenS, out trimS, out errS))
                            {
                                skipped++;
                                ed.WriteMessage("\n[" + pl.Handle + "] 起端" + errS + "，该梁未修改。");
                                Trace.Log("BDDX [" + pl.Handle + "] 起端失败：" + errS);
                                continue;
                            }
                            extS = true;
                        }
                        // 末端：同样检测（以起端处理后的最新几何为准）
                        if (!touchE && !BeamGeom.EndTouches(g, true, bnds))
                        {
                            if (!BeamGeom.ExtendEnd(g, true, bnds, _settings.MaxExtendLen,
                                                    out lenE, out trimE, out errE))
                            {
                                skipped++;
                                ed.WriteMessage("\n[" + pl.Handle + "] 末端" + errE + "，该梁未修改。");
                                Trace.Log("BDDX [" + pl.Handle + "] 末端失败：" + errE);
                                continue;
                            }
                            extE = true;
                        }

                        if (extS || extE)
                        {
                            BeamGeom.Regenerate(pl, g);   // 写 XData + 重建梁体/辅助线/编号
                            extended++;
                            string msg = "\n[" + pl.Handle + "] 已";
                            if (extS) msg += (trimS ? "缩短起端 " : "延长起端 ") + lenS.ToString("0.#");
                            if (extS && extE) msg += "，";
                            if (extE) msg += (trimE ? "缩短末端 " : "延长末端 ") + lenE.ToString("0.#");
                            ed.WriteMessage(msg + "。");
                        }
                        else
                        {
                            untouched++;
                        }
                        }
                        catch (Exception exBeam)
                        {
                            Trace.Log("BDDX [" + pl.Handle + "] 处理异常", exBeam);
                            ed.WriteMessage("\n[" + pl.Handle + "] 处理出错已跳过："
                                + exBeam.GetType().Name + " " + exBeam.Message);
                            skipped++;
                        }
                    }
                    tr.Commit();
                    ed.WriteMessage(string.Format(
                        "\n延伸梁线完成（边界图层：{0}，单端上限 {1:0.#}）：调整 {2} 根，本就到位 {3}，跳过 {4}。",
                        string.Join("、", layers), _settings.MaxExtendLen, extended, untouched, skipped));
                }
            }
            catch (Exception ex)
            {
                Trace.Log("BDDX 异常", ex);
                try { ed.WriteMessage("\nBDDX 执行失败：" + ex.Message); } catch { }
            }
        }

        // ---------------- BDDCVT：转换旧梁（普通多段线/直线 → 智能梁） ----------------
        private void CmdConvert()
        {
            var ed = Application.DocumentManager.MdiActiveDocument?.Editor;
            try
            {
                EnsureOverrule();
                _settings = DemoSettings.Load(_settingsPath);   // 现读：梁宽兜底/比例取最新设置
                BeamConvert.Run(_settings);
            }
            catch (Exception ex)
            {
                Trace.Log("BDDCVT 异常", ex);
                try { ed.WriteMessage("\nBDDCVT 执行失败：" + ex.Message); } catch { }
            }
        }

        // ---------------- BDDCLEAN / BDDON ----------------
        private void CmdClean()
        {
            var ed = Application.DocumentManager.MdiActiveDocument?.Editor;
            try
            {
                RemoveOverruleSafe();
                ed.WriteMessage("\n已移除智能夹点：演示梁现为普通多段线" +
                    "（可正常夹点/拉伸/炸开，XData 参数仍在）。" +
                    "\n这与\"没装插件的电脑\"看到的效果一致。BDDON 可恢复。");
            }
            catch (Exception ex) { Trace.Log("BDDCLEAN 异常", ex); }
        }

        private void CmdOn()
        {
            var ed = Application.DocumentManager.MdiActiveDocument?.Editor;
            try
            {
                EnsureOverrule();
                ed.WriteMessage("\n智能夹点已恢复：选中带 BDDEMO 数据的梁即可看到 3 个自定义夹点。");
            }
            catch (Exception ex)
            {
                Trace.Log("BDDON 异常", ex);
                try { ed.WriteMessage("\nBDDON 执行失败：" + ex.Message); } catch { }
            }
        }

        // ---------------- IDTExtension 元数据 ----------------
        public string Guid => "7E14A3C5-9B2D-4F61-8C47-E5A0D9B31F68";
        public Version LimitedVersion => new Version("4.0.0.0");
        public Version Version => new Version("1.8.0.0");
        public string Name => "钢梁绘制+";
        public string Description => "";
        public string Author => "OranceTools";
        public string Copyright => "Ⓒ2026";
        public string Url => "";

        /// <summary>Duotab 插件页视图：图标 + 一行 + 单双线滑块；点击弹出插件设置。</summary>
        public System.Windows.Controls.UserControl HeaderView => BeamHeaderView.Create(this);
        public System.Windows.Controls.UserControl SettingView => new DemoSettingsView(this);

        public RelayCommand Command => new RelayCommand((Action)delegate
        {
            try { Class.CommandClick.SendCommand(DrawCommand, true); } catch { }
        });

        // ---- IDTExtension 其余成员 ----
        public ImageSource Icon => DemoIconFactory.Create();
        public DrawingGroup IconDrawing => DemoIconFactory.Drawing;
        public string IconText { get; set; } = "梁";
        public string DxtFilePath { get; set; }
        public string Date { get; set; } = "2026/11/20";
        private bool _isEnabled = true;
        public bool IsEnabled { get => _isEnabled; set { _isEnabled = value; } }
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
