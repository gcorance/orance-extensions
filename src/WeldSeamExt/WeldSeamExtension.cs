// ============================================================================
//  WeldSeamExt —— 标注焊缝 v1.0（独立扩展，移植自 orancetools2026.lsp 的
//  Weld-seam-drawing / dcl_bzhf / jhf / shf / djh / sv / dv / dv2 及
//  hfdim / pt / hfxch / hfyhb / hfxth / hfwqht 一族函数）
//
//  功能：钢结构焊缝符号标注。弹面板选焊缝类型与参数 → 依次拾取截面起点/终点
//  → 在 "S-钢结构-焊缝" 图层绘制引线（实心箭头）+ 焊缝符号 + 参数文字。
//
//  类型（对应原 DCL 单选）：
//    角焊缝 / 塞焊缝 / 对接焊 / 双边V形焊 / 单边V形焊 / 单边V形焊2
//  开关（对应原 DCL toggle）：现场焊 / 双边焊 / 引弧板 / 围焊 / 相同焊
//    （原 DCL 的"完全焊透"iswqht 在源码中已被注释，不实现）
//
//  命令（注册在 "Duotab" 组、CommandFlags 0，同原 LISP 别名 HF）：
//    HF    标注焊缝：面板 → 拾取两点 → 绘制
//
//  尺寸基准与 LSP 完全一致：所有符号坐标以 绘图比例 t（edit0）为单位缩放，
//  文字高 3t，引线箭头长 1.5t（对应原 dimasz=1.5t）。
//
//  防御规范（dev-spec）：多实例 _live/_current 静态转发；回调整体 try/catch +
//  Trace（%TEMP%\WeldSeamExt_trace.log）；Dispatcher.UnhandledException 兜底；
//  WPF 只收集参数，绘图在命令回调（命令上下文）里执行。
// ============================================================================

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Media3D;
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
using Application = Autodesk.AutoCAD.ApplicationServices.Application;
using WpfVisibility = System.Windows.Visibility;
using WpfPath = System.Windows.Shapes.Path;
using Exception = System.Exception;

namespace WeldSeamExt
{
    /// <summary>跟踪日志：%TEMP%\WeldSeamExt_trace.log，每步即写即刷。</summary>
    internal static class Trace
    {
        private static readonly string Path =
            System.IO.Path.Combine(System.IO.Path.GetTempPath(), "WeldSeamExt_trace.log");

        public static void Log(string msg, Exception ex = null)
        {
            try
            {
                File.AppendAllText(Path,
                    $"{DateTime.Now:HH:mm:ss.fff}  {msg}" +
                    (ex != null ? $"\n    {ex}" : "") + "\n",
                    System.Text.Encoding.UTF8);
            }
            catch { /* 日志失败不影响主流程 */ }
        }
    }

    // ========================================================================
    //  焊缝类型与一次绘制请求
    // ========================================================================

    /// <summary>焊缝类型（对齐原 LSP draw_hf 编号；dv2 = 原 5.1）。</summary>
    internal enum WeldKind
    {
        Fillet = 1,    // 角焊缝   jhf
        Plug = 2,      // 塞焊缝   shf
        Butt = 3,      // 对接焊   djh
        DoubleV = 4,   // 双边V形焊 sv
        SingleV = 5,   // 单边V形焊 dv
        SingleV2 = 6,  // 单边V形焊2 dv2
    }

    internal static class WeldKindInfo
    {
        public static string Name(WeldKind k)
        {
            switch (k)
            {
                case WeldKind.Fillet: return "角焊缝";
                case WeldKind.Plug: return "塞焊缝";
                case WeldKind.Butt: return "对接焊";
                case WeldKind.DoubleV: return "双边V形焊";
                case WeldKind.SingleV: return "单边V形焊";
                case WeldKind.SingleV2: return "单边V形焊2";
                default: return k.ToString();
            }
        }
        public static readonly WeldKind[] All =
        {
            WeldKind.Fillet, WeldKind.Plug, WeldKind.Butt,
            WeldKind.DoubleV, WeldKind.SingleV, WeldKind.SingleV2,
        };
    }

    /// <summary>一次焊缝绘制的全部参数（面板收集结果）。</summary>
    internal class WeldJob
    {
        public WeldKind Kind = WeldKind.Fillet;
        public double T = 10;                  // 绘图比例（edit0）
        public string V1 = "6";                // edit1：焊缝高度a / 焊缝高度 / 预留宽度 / 间隙
        public string V2 = "6";                // edit2：焊缝高度b（角焊缝双边）/ 钝边（V形）
        public string V3 = "60";               // edit3：坡口角度（V形）
        public bool FieldWeld;                 // 现场焊 isxch
        public bool DoubleSide;                // 双边焊 issbh
        public bool ArcPlate;                  // 引弧板 isyhb（仅双边焊时可用）
        public bool WeldAround;                // 围焊 iswh
        public bool SameWeld;                  // 相同焊 isxth
    }

    // ========================================================================
    //  设置持久化：%LocalAppData%\WeldSeamExt\settings.json
    //  （对应原 LSP 的 old_* 全局变量：记住上次用过的类型/参数/开关）
    // ========================================================================

    [Serializable]
    public class WeldSettings
    {
        public int LastKind = 1;
        public double Scale = 10;
        // 各类型上次的参数（字符串原样保存，避免 0.#### 截断失真）
        public string JhfA = "6", JhfB = "6";
        public string ShfH = "6";
        public string DjhW = "2";
        public string SvGap = "2", SvFace = "2", SvAngle = "60";
        public string DvGap = "2", DvFace = "2", DvAngle = "45";
        // 开关（引弧板随双边焊，不单独存）
        public bool FieldWeld, DoubleSide, ArcPlate, WeldAround, SameWeld;

        public static string DefaultPath
        {
            get
            {
                var dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "WeldSeamExt");
                Directory.CreateDirectory(dir);
                return Path.Combine(dir, "settings.json");
            }
        }

        public static WeldSettings Load(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    var ser = new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(WeldSettings));
                    using (var fs = File.OpenRead(path))
                        return (WeldSettings)ser.ReadObject(fs) ?? new WeldSettings();
                }
            }
            catch (Exception ex) { Trace.Log("WeldSettings.Load 失败，用默认值", ex); }
            return new WeldSettings();
        }

        public void Save(string path)
        {
            try
            {
                var ser = new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(WeldSettings));
                using (var fs = File.Create(path))
                    ser.WriteObject(fs, this);
            }
            catch (Exception ex) { Trace.Log("WeldSettings.Save 失败", ex); }
        }
    }

    // ========================================================================
    //  UI 主题助手：合并 Duotab 宿主资源字典（逆向基准），回退样式自绘
    //  （与 BeamDemoExt.DemoUiTheme 同套路）
    // ========================================================================

    internal static class WeldTheme
    {
        private static readonly string[] HostDicts =
        {
            "FontDictonary", "VarDictionary", "TextBlockDictionary", "CheckBoxDictionary",
            "TextboxDictionary", "ButtonDictionary", "PathDictionary", "ComboBoxDictionary",
            "ComboBoxItemDictionary", "ScrollViewDictionary", "RadioButtonDictionary", "ContextMenu",
        };

        public static void MergeHost(FrameworkElement host)
        {
            global::DuotabUi.UiKit.MergeTheme(host); // 主题包（B）+ 宿主字典（A），单一真值在 shared/DuotabUi
        }

        public static Style TryStyle(FrameworkElement host, string key)
        {
            try { return host != null ? host.TryFindResource(key) as Style : null; }
            catch { return null; }
        }

        public static Brush TryBrush(FrameworkElement host, string key, Color fallback)
        {
            try
            {
                if (host != null && host.TryFindResource(key) is Brush b) return b;
            }
            catch { }
            var s = new SolidColorBrush(fallback);
            s.Freeze();
            return s;
        }

        public static readonly SolidColorBrush Accent =
            new SolidColorBrush(Color.FromRgb(0x00, 0x63, 0xB1));
        public static readonly SolidColorBrush CheckAccent =
            new SolidColorBrush(Color.FromRgb(0x02, 0x61, 0xBF));
        public static readonly SolidColorBrush AccentOff =
            new SolidColorBrush(Color.FromRgb(0xE0, 0xE0, 0xE0));
        public static readonly SolidColorBrush ToggleOff =
            new SolidColorBrush(Color.FromRgb(0x80, 0x80, 0x80));
        public static readonly SolidColorBrush SubText =
            new SolidColorBrush(Color.FromRgb(0x80, 0x80, 0x80));

        /// <summary>
        /// 菜单同款滑块开关：SlideToggle + 0.875 缩放（视觉 28×14）+ BorderBrush
        /// 绑定宿主强调色。宿主字典缺失时回退自建同规格模板。
        /// </summary>
        public static CheckBox CreateToggle(FrameworkElement host, bool isOn, Action<bool> onChanged)
        {
            var cb = new System.Windows.Controls.CheckBox
            {
                IsChecked = isOn,
                VerticalAlignment = VerticalAlignment.Center,
                FocusVisualStyle = null,
                Cursor = Cursors.Hand,
                LayoutTransform = new ScaleTransform(0.875, 0.875),
            };
            var st = TryStyle(host, "SlideToggle");
            cb.Style = st ?? BuildFallbackToggle();
            BindAccent(cb);
            cb.Checked += (s, e) => onChanged?.Invoke(true);
            cb.Unchecked += (s, e) => onChanged?.Invoke(false);
            return cb;
        }

        public static Color AccentColor()
        {
            try
            {
                var vm = Duotab.ViewModel.DocumentViewModel.Instance;
                if (vm != null && vm.ActiveColor != null) return vm.ActiveColor.Color;
            }
            catch { }
            return Color.FromRgb(0x00, 0x78, 0xD4);
        }

        public static Brush AccentBrush()
        {
            var b = new SolidColorBrush(AccentColor());
            b.Freeze();
            return b;
        }

        private static void BindAccent(System.Windows.Controls.CheckBox cb)
        {
            try
            {
                var vm = Duotab.ViewModel.DocumentViewModel.Instance;
                if (vm != null)
                {
                    System.Windows.Data.BindingOperations.SetBinding(
                        cb, System.Windows.Controls.Control.BorderBrushProperty,
                        new System.Windows.Data.Binding("ActiveColor")
                        {
                            Source = vm,
                            Mode = System.Windows.Data.BindingMode.OneWay,
                            FallbackValue = AccentBrush(),
                        });
                    return;
                }
            }
            catch { }
            cb.BorderBrush = AccentBrush();
        }

        private static Storyboard AnimThumb(double to)
        {
            var anim = new DoubleAnimation { To = to, Duration = TimeSpan.FromMilliseconds(100) };
            Storyboard.SetTargetName(anim, "T");
            Storyboard.SetTargetProperty(anim, new PropertyPath("(Canvas.Left)"));
            var sb = new Storyboard();
            sb.Children.Add(anim);
            return sb;
        }

        private static Style BuildFallbackToggle()
        {
            var st = new Style(typeof(System.Windows.Controls.CheckBox));
            st.Setters.Add(new Setter(FrameworkElement.WidthProperty, 32.0));
            st.Setters.Add(new Setter(FrameworkElement.HeightProperty, 16.0));
            st.Setters.Add(new Setter(FrameworkElement.FocusVisualStyleProperty, null));

            var tpl = new ControlTemplate(typeof(System.Windows.Controls.CheckBox));
            var grid = new FrameworkElementFactory(typeof(Grid));

            var b = new FrameworkElementFactory(typeof(Border));
            b.Name = "B";
            b.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
            b.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            b.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(System.Windows.Controls.Control.BorderBrushProperty));
            b.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(System.Windows.Controls.Control.BorderBrushProperty));
            grid.AppendChild(b);

            var canvas = new FrameworkElementFactory(typeof(Canvas));
            canvas.SetValue(Canvas.MarginProperty, new Thickness(1));
            var t = new FrameworkElementFactory(typeof(Border));
            t.Name = "T";
            t.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
            t.SetValue(Border.WidthProperty, 12.0);
            t.SetValue(Border.HeightProperty, 12.0);
            t.SetValue(Canvas.TopProperty, 1.0);
            t.SetValue(Canvas.LeftProperty, 2.0);
            t.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(System.Windows.Controls.Control.BorderBrushProperty));
            var t2 = new FrameworkElementFactory(typeof(Border));
            t2.Name = "T2";
            t2.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
            t2.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(System.Windows.Controls.Control.BorderBrushProperty));
            t2.SetValue(UIElement.VisibilityProperty, System.Windows.Visibility.Collapsed);
            t.AppendChild(t2);
            canvas.AppendChild(t);
            grid.AppendChild(canvas);

            var hover = new FrameworkElementFactory(typeof(Border));
            hover.Name = "Hover";
            hover.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
            hover.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            hover.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(System.Windows.Controls.Control.BorderBrushProperty));
            hover.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            hover.SetValue(UIElement.VisibilityProperty, System.Windows.Visibility.Collapsed);
            grid.AppendChild(hover);

            tpl.VisualTree = grid;

            var on = new Trigger { Property = System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, Value = true };
            on.EnterActions.Add(new BeginStoryboard { Storyboard = AnimThumb(16) });
            on.ExitActions.Add(new BeginStoryboard { Storyboard = AnimThumb(2) });
            on.Setters.Add(new Setter(Border.BorderThicknessProperty, new Thickness(0), "B"));
            on.Setters.Add(new Setter(Border.BackgroundProperty, Brushes.White, "T"));
            tpl.Triggers.Add(on);

            var off = new Trigger { Property = System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, Value = false };
            off.Setters.Add(new Setter(Border.BackgroundProperty, Brushes.Transparent, "B"));
            off.Setters.Add(new Setter(Border.BorderBrushProperty, ToggleOff, "B"));
            off.Setters.Add(new Setter(Border.BackgroundProperty, ToggleOff, "T"));
            tpl.Triggers.Add(off);

            var hoverTrig = new MultiTrigger();
            hoverTrig.Conditions.Add(new Condition(UIElement.IsMouseOverProperty, true));
            hoverTrig.Conditions.Add(new Condition(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, false));
            hoverTrig.Setters.Add(new Setter(UIElement.VisibilityProperty, System.Windows.Visibility.Visible, "Hover"));
            hoverTrig.Setters.Add(new Setter(UIElement.VisibilityProperty, System.Windows.Visibility.Collapsed, "B"));
            hoverTrig.Setters.Add(new Setter(UIElement.VisibilityProperty, System.Windows.Visibility.Visible, "T2"));
            tpl.Triggers.Add(hoverTrig);

            st.Setters.Add(new Setter(System.Windows.Controls.Control.TemplateProperty, tpl));
            return st;
        }

        /// <summary>蓝色勾选框（未选 #FFE0E0E0 边，选中 #FF0261BF 底 + 白勾）——备用。</summary>
        public static readonly Style BlueCheck = BuildBlueCheck();

        private static Style BuildBlueCheck()
        {
            var st = new Style(typeof(System.Windows.Controls.CheckBox));
            st.Setters.Add(new Setter(FrameworkElement.FocusVisualStyleProperty, null));

            var tpl = new ControlTemplate(typeof(System.Windows.Controls.CheckBox));
            var factory = new FrameworkElementFactory(typeof(StackPanel));
            factory.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);

            var box = new FrameworkElementFactory(typeof(Border));
            box.Name = "checkBorder";
            box.SetValue(Border.WidthProperty, 16.0);
            box.SetValue(Border.HeightProperty, 16.0);
            box.SetValue(Border.CornerRadiusProperty, new CornerRadius(3));
            box.SetValue(Border.BorderThicknessProperty, new Thickness(1.5));
            box.SetValue(Border.BorderBrushProperty, AccentOff);
            box.SetValue(Border.BackgroundProperty, Brushes.White);
            box.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);

            var check = new FrameworkElementFactory(typeof(System.Windows.Shapes.Path));
            check.Name = "checkPath";
            check.SetValue(WpfPath.DataProperty, Geometry.Parse("M0,5 L4,9 L11,0"));
            check.SetValue(WpfPath.StretchProperty, Stretch.Uniform);
            check.SetValue(WpfPath.WidthProperty, 10.0);
            check.SetValue(WpfPath.HeightProperty, 10.0);
            check.SetValue(WpfPath.StrokeProperty, Brushes.White);
            check.SetValue(WpfPath.StrokeThicknessProperty, 2.0);
            check.SetValue(WpfPath.StrokeStartLineCapProperty, PenLineCap.Round);
            check.SetValue(WpfPath.StrokeEndLineCapProperty, PenLineCap.Round);
            check.SetValue(WpfPath.StrokeLineJoinProperty, PenLineJoin.Round);
            check.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            check.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            check.SetValue(UIElement.VisibilityProperty, System.Windows.Visibility.Collapsed);
            box.AppendChild(check);
            factory.AppendChild(box);

            var txt = new FrameworkElementFactory(typeof(ContentPresenter));
            txt.SetValue(FrameworkElement.MarginProperty, new Thickness(6, 0, 0, 0));
            txt.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            txt.SetValue(TextBlock.FontSizeProperty, 12.0);
            factory.AppendChild(txt);

            tpl.VisualTree = factory;
            var trig = new Trigger { Property = System.Windows.Controls.CheckBox.IsCheckedProperty, Value = true };
            trig.Setters.Add(new Setter(Border.BorderBrushProperty, CheckAccent, "checkBorder"));
            trig.Setters.Add(new Setter(Border.BackgroundProperty, CheckAccent, "checkBorder"));
            trig.Setters.Add(new Setter(UIElement.VisibilityProperty, System.Windows.Visibility.Visible, "checkPath"));
            tpl.Triggers.Add(trig);
            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BorderBrushProperty, CheckAccent, "checkBorder"));
            tpl.Triggers.Add(hover);

            st.Setters.Add(new Setter(System.Windows.Controls.Control.TemplateProperty, tpl));
            return st;
        }
    }

    // ========================================================================
    //  「标注焊缝」面板：对应原 DCL bzhf（类型单选 + 开关 + 参数输入）
    // ========================================================================

    public class WeldPanelWindow : Window
    {
        private readonly WeldSettings _settings;
        private readonly List<RadioButton> _kindRadios = new List<RadioButton>();
        private CheckBox _fieldWeld, _doubleSide, _arcPlate, _weldAround, _sameWeld;
        private TextBox _scaleBox, _v1Box, _v2Box, _v3Box, _v4Box;
        private TextBlock _v1Lbl, _v2Lbl, _v3Lbl, _v4Lbl;
        private StackPanel _v2Row, _v3Row;

        /// <summary>面板单选顺序（对齐原 DCL bzhf 的 radio 排列）。</summary>
        private static readonly WeldKind[] DisplayOrder =
        {
            WeldKind.Fillet, WeldKind.SingleV, WeldKind.SingleV2,
            WeldKind.DoubleV, WeldKind.Plug, WeldKind.Butt,
        };

        internal WeldJob Result { get; private set; }

        public WeldPanelWindow(WeldSettings settings)
        {
            _settings = settings ?? new WeldSettings();
            Title = "标注焊缝";
            Width = 430;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = false;
            Topmost = true;
            global::DuotabUi.UiKit.MergeTheme(this); // 主题包 + 宿主字典
            Background = WeldTheme.TryBrush(this, "NormalBackground", Color.FromRgb(0xF8, 0xF8, 0xF8));
            Content = BuildUi();
            RefreshForKind((WeldKind)_settings.LastKind);
        }

        private UIElement BuildUi()
        {
            var root = new StackPanel { Margin = new Thickness(12) };

            // ---- 三列 boxed_row（原 DCL：类型单选 | 开关 | 参数）----
            var cols = new StackPanel { Orientation = Orientation.Horizontal };

            // 第 1 列：焊缝类型（原 boxed_radio_column，顺序同 DCL）
            var kindCol = new StackPanel { Margin = new Thickness(0, 4, 0, 4) };
            var radioStyle = WeldTheme.TryStyle(this, "RadioButtonStyle");
            foreach (var k in DisplayOrder)
            {
                var rb = new RadioButton
                {
                    Content = WeldKindInfo.Name(k),
                    GroupName = "weldKind",
                    Tag = (int)k,
                    Margin = new Thickness(0, 3, 0, 3),
                    VerticalContentAlignment = VerticalAlignment.Center,
                    FocusVisualStyle = null,
                };
                if (radioStyle != null) rb.Style = radioStyle;
                if ((int)k == _settings.LastKind) rb.IsChecked = true;  // 先置值再挂事件，避免构造期回调触空引用
                rb.Checked += (s, e) => RefreshForKind(k);
                _kindRadios.Add(rb);
                kindCol.Children.Add(rb);
            }
            cols.Children.Add(Box(kindCol, 100));

            // 第 2 列：5 个开关（原 toggle 顺序：现场焊/双边焊/引弧板/围焊/相同焊）
            var toggleCol = new StackPanel { Margin = new Thickness(0, 4, 0, 4) };
            _fieldWeld = AddToggle(toggleCol, "现场焊", _settings.FieldWeld);
            _doubleSide = AddToggle(toggleCol, "双边焊", _settings.DoubleSide);
            _arcPlate = AddToggle(toggleCol, "引弧板", _settings.ArcPlate);
            _weldAround = AddToggle(toggleCol, "围  焊", _settings.WeldAround);
            _sameWeld = AddToggle(toggleCol, "相同焊", _settings.SameWeld);
            _doubleSide.Checked += (s, e) => OnDoubleSideChanged(true);
            _doubleSide.Unchecked += (s, e) => OnDoubleSideChanged(false);
            _arcPlate.Checked += (s, e) => OnArcPlateChanged(true);
            _arcPlate.Unchecked += (s, e) => OnArcPlateChanged(false);
            cols.Children.Add(Box(toggleCol, 96));

            // 第 3 列：参数（原 edit0~edit4，标签随类型切换）
            var paramCol = new StackPanel { Margin = new Thickness(0, 4, 0, 4) };
            _scaleBox = NewParamBox();
            paramCol.Children.Add(ParamRow("绘图比例:", _scaleBox));

            _v1Lbl = NewParamLbl();
            _v1Box = NewParamBox();
            paramCol.Children.Add(ParamRow(_v1Lbl, _v1Box));

            _v2Lbl = NewParamLbl();
            _v2Box = NewParamBox();
            _v2Row = ParamRow(_v2Lbl, _v2Box);
            paramCol.Children.Add(_v2Row);

            _v3Lbl = NewParamLbl();
            _v3Box = NewParamBox();
            _v3Row = ParamRow(_v3Lbl, _v3Box);
            paramCol.Children.Add(_v3Row);

            _v4Lbl = NewParamLbl();
            _v4Box = NewParamBox();
            _v4Lbl.Text = "焊缝高度:";
            _v4Box.IsEnabled = false;   // 原 edit4 在所有类型下均被 mode_tile 禁用，仅占位保持版式
            paramCol.Children.Add(ParamRow(_v4Lbl, _v4Box));
            cols.Children.Add(Box(paramCol, 152));

            root.Children.Add(cols);

            // ---- ok_cancel ----
            var bar = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 12, 0, 0),
            };
            var ok = new Button { Content = "确定", Width = 84, Height = 28, IsDefault = true, Margin = new Thickness(0, 0, 16, 0) };
            var okSt = WeldTheme.TryStyle(this, "SolidFillButton");
            if (okSt != null)
            {
                ok.Style = okSt;
                ok.Background = WeldTheme.TryBrush(this, "Blue", Color.FromRgb(0x00, 0x63, 0xB1));
            }
            else
            {
                ok.Background = WeldTheme.Accent;
                ok.Foreground = Brushes.White;
                ok.BorderThickness = new Thickness(0);
            }
            ok.Click += (s, e) => Accept();
            var cancel = new Button { Content = "取消", Width = 84, Height = 28, IsCancel = true };
            var cancelSt = WeldTheme.TryStyle(this, "NormalButtonStyle");
            if (cancelSt != null) cancel.Style = cancelSt;
            cancel.Click += (s, e) => DialogResult = false;
            bar.Children.Add(ok);
            bar.Children.Add(cancel);
            root.Children.Add(bar);

            return root;
        }

        private static TextBlock NewParamLbl()
        {
            return new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
        }

        private TextBox NewParamBox()
        {
            var tb = new TextBox { Height = 24, Width = 56, VerticalContentAlignment = VerticalAlignment.Center };
            ApplyTextStyle(tb);
            return tb;
        }

        /// <summary>boxed 列容器（对应原 DCL boxed_column / boxed_radio_column）。</summary>
        private UIElement Box(UIElement content, double width)
        {
            return new Border
            {
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xB4, 0xB4, 0xB4)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(2),
                Padding = new Thickness(8, 4, 8, 4),
                Width = width,
                Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Top,
                Child = content,
            };
        }

        private StackPanel ParamRow(object label, FrameworkElement editor)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 3) };
            FrameworkElement l = label as FrameworkElement;
            if (l == null) l = new TextBlock { Text = (string)label, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
            l.Width = 66;
            row.Children.Add(l);
            row.Children.Add(editor);
            return row;
        }

        private CheckBox AddToggle(StackPanel col, string text, bool isOn)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 3) };
            var cb = WeldTheme.CreateToggle(this, isOn, null);
            cb.Tag = row;   // 行整体置灰用
            row.Children.Add(cb);
            row.Children.Add(new TextBlock
            {
                Text = text,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 0, 0),
                FontSize = 12,
            });
            col.Children.Add(row);
            return (CheckBox)cb;
        }

        /// <summary>开关连同文字整体启停（禁用时整行变灰，对应原 mode_tile 1）。</summary>
        private static void SetRowEnabled(CheckBox cb, bool enabled)
        {
            cb.IsEnabled = enabled;
            var row = cb.Tag as UIElement;
            if (row != null) row.Opacity = enabled ? 1.0 : 0.45;
        }

        private void ApplyTextStyle(TextBox tb)
        {
            var st = WeldTheme.TryStyle(this, "NormalTextBox");
            if (st != null) tb.Style = st;
        }

        private StackPanel BuildParamRow(object label, FrameworkElement editor)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 2) };
            var l = label as FrameworkElement ?? new FrameworkElement();
            if (label is string s)
                l = new TextBlock { Text = s, VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Width = 110 };
            else
                l.Width = 110;
            row.Children.Add(l);
            row.Children.Add(editor);
            return row;
        }

        private CheckBox AddToggleRow(StackPanel root, string text, string tip, bool isOn)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 2) };
            var cb = WeldTheme.CreateToggle(this, isOn, null);
            row.Children.Add(cb);
            row.Children.Add(new TextBlock
            {
                Text = text,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 0, 0),
                FontSize = 12,
            });
            if (!string.IsNullOrEmpty(tip)) row.ToolTip = tip;
            root.Children.Add(row);
            return (CheckBox)cb;
        }

        // --------------------------------------------------------------------
        //  状态刷新：对齐原 LSP sub_jhf / sub_shf / sub_djh / sub_sv / sub_dv /
        //  sub_dv2 / sub_issbh 的控件可用性与标签逻辑
        // --------------------------------------------------------------------

        private WeldKind CurrentKind
        {
            get
            {
                foreach (var rb in _kindRadios)
                    if (rb.IsChecked == true)
                        return (WeldKind)(int)rb.Tag;
                return WeldKind.Fillet;
            }
        }

        private void RefreshForKind(WeldKind k)
        {
            // 标签与数值（对齐原 set_tile + old_edit*：同类型恢复上次值，跨类型用默认）
            switch (k)
            {
                case WeldKind.Fillet:
                    _v1Lbl.Text = "焊缝高度a:";
                    _v1Box.Text = _settings.JhfA;
                    _v2Lbl.Text = "焊缝高度b:";
                    _v2Box.Text = _settings.JhfB;
                    break;
                case WeldKind.Plug:
                    _v1Lbl.Text = "焊缝高度:";
                    _v1Box.Text = _settings.ShfH;
                    break;
                case WeldKind.Butt:
                    _v1Lbl.Text = "预留宽度:";
                    _v1Box.Text = _settings.DjhW;
                    break;
                case WeldKind.DoubleV:
                case WeldKind.SingleV:
                case WeldKind.SingleV2:
                    _v1Lbl.Text = "间隙:";
                    _v2Lbl.Text = "钝边:";
                    _v3Lbl.Text = "坡口角度:";
                    if (k == WeldKind.DoubleV)
                    {
                        _v1Box.Text = _settings.SvGap;
                        _v2Box.Text = _settings.SvFace;
                        _v3Box.Text = _settings.SvAngle;
                    }
                    else if (k == WeldKind.SingleV)
                    {
                        _v1Box.Text = _settings.DvGap;
                        _v2Box.Text = _settings.DvFace;
                        _v3Box.Text = _settings.DvAngle;
                    }
                    // 单边V形焊2：原 LSP 不 set_tile，保持当前值
                    break;
            }
            _scaleBox.Text = _settings.Scale.ToString("0.##");
            RefreshOptions();
        }

        private void RefreshOptions()
        {
            var k = CurrentKind;
            bool isV = k == WeldKind.DoubleV || k == WeldKind.SingleV || k == WeldKind.SingleV2;

            // 开关可用性（对齐原 mode_tile 序列）
            SetRowEnabled(_doubleSide, k != WeldKind.Plug);                        // 塞焊缝无双边焊
            SetRowEnabled(_weldAround, k != WeldKind.Plug && k != WeldKind.Butt);  // 塞焊缝/对接焊无围焊
            bool sbhOn = _doubleSide.IsEnabled && _doubleSide.IsChecked == true;
            // 引弧板：角焊缝/塞焊缝无此项；对接/V形在双边焊开启时禁用（原 drawisyhb）
            SetRowEnabled(_arcPlate, (isV || k == WeldKind.Butt) && !sbhOn);

            // 参数行可见性（对齐原 text2/text3 的 mode_tile；edit4 恒禁用）
            _v3Row.Visibility = isV ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
            if (isV)
                _v2Row.Visibility = System.Windows.Visibility.Visible;
            else if (k == WeldKind.Fillet)
                _v2Row.Visibility = sbhOn ? System.Windows.Visibility.Collapsed   // 双边焊开→单侧高度，无需 b
                                          : System.Windows.Visibility.Visible;
            else
                _v2Row.Visibility = System.Windows.Visibility.Collapsed;
        }

        /// <summary>
        /// 原 sub_issbh：双边焊切换。对接/V形（issbh1=2）：开→引弧板禁用且间隙归 2，
        /// 关→引弧板恢复可用、若引弧板开着则间隙回 6；角焊缝：开→隐藏焊缝高度b。
        /// </summary>
        private void OnDoubleSideChanged(bool on)
        {
            var k = CurrentKind;
            if (k == WeldKind.Butt || k == WeldKind.DoubleV ||
                k == WeldKind.SingleV || k == WeldKind.SingleV2)
            {
                if (on) _v1Box.Text = "2";
                else if (_arcPlate.IsChecked == true) _v1Box.Text = "6";
            }
            RefreshOptions();
        }

        /// <summary>原 sub_isyhb：引弧板切换（仅对接/V形有效）。开→间隙 6，关→间隙 2。</summary>
        private void OnArcPlateChanged(bool on)
        {
            var k = CurrentKind;
            if (k == WeldKind.Butt || k == WeldKind.DoubleV ||
                k == WeldKind.SingleV || k == WeldKind.SingleV2)
                _v1Box.Text = on ? "6" : "2";
        }

        private void Accept()
        {
            double scale;
            if (!double.TryParse((_scaleBox.Text ?? "").Trim(), out scale) || scale <= 0)
            {
                MessageBox.Show("绘图比例必须是大于 0 的数字。", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            var k = CurrentKind;
            var job = new WeldJob
            {
                Kind = k,
                T = scale,
                FieldWeld = _fieldWeld.IsChecked == true,
                DoubleSide = _doubleSide.IsEnabled && _doubleSide.IsChecked == true,
                WeldAround = _weldAround.IsEnabled && _weldAround.IsChecked == true,
                SameWeld = _sameWeld.IsChecked == true,
                ArcPlate = _arcPlate.IsEnabled && _arcPlate.IsChecked == true,
            };

            // 校验并回存各类型参数（记住上次值，对齐原 old_edit*）
            string Get(TextBox tb, string name)
            {
                var s = (tb.Text ?? "").Trim();
                double d;
                if (tb.Visibility == System.Windows.Visibility.Visible && s.Length > 0 &&
                    !double.TryParse(s, out d))
                {
                    MessageBox.Show(name + " 必须是数字。", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                    return null;
                }
                return s;
            }

            switch (k)
            {
                case WeldKind.Fillet:
                    job.V1 = Get(_v1Box, "焊缝高度a"); if (job.V1 == null) return;
                    job.V2 = Get(_v2Box, "焊缝高度b"); if (job.V2 == null) return;
                    _settings.JhfA = job.V1; _settings.JhfB = job.V2;
                    break;
                case WeldKind.Plug:
                    job.V1 = Get(_v1Box, "焊缝高度"); if (job.V1 == null) return;
                    _settings.ShfH = job.V1;
                    break;
                case WeldKind.Butt:
                    job.V1 = Get(_v1Box, "预留宽度"); if (job.V1 == null) return;
                    _settings.DjhW = job.V1;
                    break;
                case WeldKind.DoubleV:
                case WeldKind.SingleV:
                    job.V1 = Get(_v1Box, "间隙"); if (job.V1 == null) return;
                    job.V2 = Get(_v2Box, "钝边"); if (job.V2 == null) return;
                    job.V3 = Get(_v3Box, "坡口角度"); if (job.V3 == null) return;
                    if (k == WeldKind.DoubleV)
                    {
                        _settings.SvGap = job.V1; _settings.SvFace = job.V2; _settings.SvAngle = job.V3;
                    }
                    else
                    {
                        _settings.DvGap = job.V1; _settings.DvFace = job.V2; _settings.DvAngle = job.V3;
                    }
                    break;
                case WeldKind.SingleV2:
                    break;
            }

            _settings.Scale = scale;
            _settings.LastKind = (int)k;
            _settings.FieldWeld = job.FieldWeld;
            _settings.DoubleSide = job.DoubleSide;
            _settings.ArcPlate = job.ArcPlate;
            _settings.WeldAround = job.WeldAround;
            _settings.SameWeld = job.SameWeld;
            _settings.Save(WeldSettings.DefaultPath);

            Result = job;
            DialogResult = true;
        }
    }

    // ========================================================================
    //  绘图引擎：1:1 移植原 LSP 几何（坐标偏移 × 绘图比例 t）
    //  jhf / shf / djh / sv / dv / dv2 + hfdim(引线) + pt + hfxch + hfyhb + hfxth
    // ========================================================================

    internal static class WeldGeom
    {
        public const string LayerWeld = "S-钢结构-焊缝";
        public const string LayerText = "S-钢结构-文字";
        private const double ArrowLenRatio = 1.5;   // 原 dimasz = 1.5 × t
        private const double ArrowWidthRatio = 0.35;

        /// <summary>绘制一次焊缝标注。p1=截面起点（箭头端），p2=截面终点。</summary>
        public static void Draw(Document doc, WeldJob j, Point3d p1, Point3d p2)
        {
            var db = doc.Database;
            double t = j.T;
            double x1 = p1.X, y1 = p1.Y, x2 = p2.X, y2 = p2.Y;
            // 原按 (x1 <= x2) 分支决定符号往哪一侧延伸
            int sgn = (x1 <= x2) ? 1 : -1;
            double ang = Math.Atan2(p2.Y - p1.Y, p2.X - p1.X);

            using (var tr = db.TransactionManager.StartTransaction())
            {
                EnsureLayers(tr, db);
                var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                var ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                var tsId = EnsureTextStyle(tr, db, "TSSD_Norm");

                // —— 闭包工具 ——
                Point3d P(double dx, double dy) =>
                    new Point3d(x2 + sgn * dx * t, y2 + dy * t, 0);

                void Add(Entity e)
                {
                    e.Layer = LayerWeld;
                    e.ColorIndex = 7;
                    ms.AppendEntity(e);
                    tr.AddNewlyCreatedDBObject(e, true);
                }

                void Pl(Point3d a, Point3d b, bool closed = false)
                {
                    var pl = new Polyline();
                    pl.AddVertexAt(0, new Point2d(a.X, a.Y), 0, 0, 0);
                    pl.AddVertexAt(1, new Point2d(b.X, b.Y), 0, 0, 0);
                    if (closed) pl.Closed = true;
                    Add(pl);
                    return;
                }

                void Poly(params Point3d[] pts)
                {
                    var pl = new Polyline();
                    for (int i = 0; i < pts.Length; i++)
                        pl.AddVertexAt(i, new Point2d(pts[i].X, pts[i].Y), 0, 0, 0);
                    Add(pl);
                }

                void Txt(Point3d at, string content)
                {
                    var txt = new DBText
                    {
                        Height = 3 * t,
                        TextString = content,
                        Justify = AttachmentPoint.BottomCenter,
                        Layer = LayerWeld,
                        ColorIndex = 7,
                        TextStyleId = tsId,
                    };
                    txt.Position = at;
                    txt.AlignmentPoint = at;
                    Add(txt);
                }

                void Circ(Point3d c, double r) { var ci = new Circle(c, Vector3d.ZAxis, r); Add(ci); }

                // 引线：实心箭头（长 1.5t，宽 0.35×箭长）+ 线 pt1→pt2（对应原 leader）
                void Leader(Point3d from, Point3d to)
                {
                    var dir = to - from;
                    double len = dir.Length;
                    if (len < 1e-9) return;
                    dir = dir.DivideBy(len);
                    var perp = new Vector3d(-dir.Y, dir.X, 0);
                    double L = ArrowLenRatio * t;
                    double W = ArrowWidthRatio * L;
                    var tip = from;
                    var b1 = from + dir * L + perp * (W / 2);
                    var b2 = from + dir * L - perp * (W / 2);
                    var solid = new Solid(tip, b1, b2, b2);
                    Add(solid);
                    var line = new Line(from, to);
                    Add(line);
                }

                // 实心填充（对应原 hatch solid）
                void SolidFill(Polyline pl)
                {
                    var hatch = new Hatch();
                    ms.AppendEntity(hatch);
                    tr.AddNewlyCreatedDBObject(hatch, true);
                    hatch.SetHatchPattern(HatchPatternType.PreDefined, "SOLID");
                    hatch.SetDatabaseDefaults();
                    hatch.Layer = LayerWeld;
                    hatch.ColorIndex = 7;
                    var ids = new ObjectIdCollection { pl.Id };
                    hatch.AppendLoop(HatchLoopTypes.Outermost, ids);
                    hatch.EvaluateHatch(true);
                }

                // 现场焊旗标（原 hfxch）：竖线 + 闭合一角 + SOLID 填充
                void FieldFlag()
                {
                    var pt8 = P(0, 6.5);
                    var pt8a = P(0, 4.5);
                    var pt8b = new Point3d(x2 + sgn * 3.5 * t, y2 + 4.5 * t, 0);
                    Pl(p2, pt8);
                    var tri = new Polyline();
                    tri.AddVertexAt(0, new Point2d(pt8.X, pt8.Y), 0, 0, 0);
                    tri.AddVertexAt(1, new Point2d(pt8a.X, pt8a.Y), 0, 0, 0);
                    tri.AddVertexAt(2, new Point2d(pt8b.X, pt8b.Y), 0, 0, 0);
                    tri.Closed = true;
                    Add(tri);
                    SolidFill(tri);
                }

                // 引弧板（原 hfyhb）：符号下方的开口矩形
                void ArcPlateFlag()
                {
                    Poly(P(5.5, 0), P(5.5, -1.5), P(11.5, -1.5), P(11.5, 0));
                }

                // 相同焊弧线（原 hfxth）：四种象限分支逐一移植
                void SameWeldArc()
                {
                    double rad;
                    double start;
                    if (x1 < x2 && y1 < y2)
                    {
                        start = 0.0;
                        rad = ang + Math.PI;
                    }
                    else if (x1 > x2 && y1 < y2)
                    {
                        double a1 = Math.PI - ang;
                        var sx = new Point3d(x2 + t * Math.Cos(a1), y2 - t * Math.Sin(a1), 0);
                        start = Math.Atan2(sx.Y - y2, sx.X - x2);
                        rad = 2 * Math.PI - ang;
                    }
                    else if (x1 < x2 && y1 > y2)
                    {
                        double a1 = 2 * Math.PI - ang;
                        var sx = new Point3d(x2 - t * Math.Cos(a1), y2 + t * Math.Sin(a1), 0);
                        start = Math.Atan2(sx.Y - y2, sx.X - x2);
                        rad = Math.PI + a1;
                    }
                    else if (x1 > x2 && y1 > y2)
                    {
                        start = Math.PI;
                        rad = ang;
                    }
                    else return;
                    var arc = new Arc(p2, t, start, start + rad);
                    Add(arc);
                }

                // —— 引线（原 hfdim 尾部：leader pt1 pt2）——
                Leader(p1, p2);

                // —— 主体符号，按类型移植 ——
                switch (j.Kind)
                {
                    case WeldKind.Fillet:  // 角焊缝 jhf
                    {
                        Txt(P(4.5, 0.7), j.V1);                       // pt3 / edit1
                        if (j.DoubleSide)
                            Txt(P(4.5, -3.7), j.V2);                  // pt33 / edit2
                        if (j.FieldWeld) FieldFlag();
                        Pl(p2, P(15, 0));                             // 尾线 pt2→pt3d
                        Poly(P(7, 0), P(7, 3), P(10, 0));             // 上侧角
                        if (j.DoubleSide)
                            Poly(P(7, 0), P(7, -3), P(10, 0));        // 下侧角
                        if (j.WeldAround) Circ(p2, t);
                        if (j.SameWeld) SameWeldArc();
                        break;
                    }
                    case WeldKind.Plug:    // 塞焊缝 shf
                    {
                        if (j.FieldWeld) FieldFlag();
                        Txt(P(4.5, 0.7), j.V1);
                        Pl(p2, P(15, 0));
                        Poly(P(7.5, 0), P(7, 2), P(10.5, 2), P(10, 0));
                        if (j.SameWeld) SameWeldArc();
                        break;
                    }
                    case WeldKind.Butt:    // 对接焊 djh
                    {
                        if (j.FieldWeld) FieldFlag();
                        Txt(P(8, 0.7), j.V1);
                        Pl(p2, P(15, 0));
                        Pl(P(6.5, 0), P(6.5, 4));
                        Pl(P(9.5, 0), P(9.5, 4));
                        if (j.DoubleSide)
                        {
                            Pl(P(6.5, 0), P(6.5, -4));
                            Pl(P(9.5, 0), P(9.5, -4));
                        }
                        if (j.ArcPlate && j.DoubleSide) ArcPlateFlag();
                        if (j.SameWeld) SameWeldArc();
                        break;
                    }
                    case WeldKind.DoubleV: // 双边V形焊 sv
                    {
                        if (j.FieldWeld) FieldFlag();
                        Txt(P(4.5, 0.7), j.V2);                       // 钝边
                        Txt(P(8.5, 3), j.V1);                         // 间隙
                        Txt(P(9, 7), j.V3 + "°");                     // 坡口角度
                        Pl(p2, P(15, 0));
                        Pl(P(8.5, 0), P(8.5, 1));
                        Poly(P(5.5, 5.2), P(8.5, 1), P(11.5, 5.2));
                        if (j.DoubleSide)
                        {
                            Pl(P(8.5, 0), P(8.5, -1));
                            Poly(P(5.5, -5.2), P(8.5, -1), P(11.5, -5.2));
                        }
                        if (j.ArcPlate && j.DoubleSide) ArcPlateFlag();
                        if (j.WeldAround) Circ(p2, t);
                        if (j.SameWeld) SameWeldArc();
                        break;
                    }
                    case WeldKind.SingleV: // 单边V形焊 dv
                    {
                        if (j.FieldWeld) FieldFlag();
                        Txt(P(4.5, 0.7), j.V2);
                        Txt(P(9.5, 3), j.V1);
                        Txt(P(10, 7), j.V3 + "°");
                        Pl(p2, P(15, 0));
                        Pl(P(8.5, 0), P(8.5, 5));
                        Pl(P(8.5, 1), P(12.5, 5));
                        if (j.DoubleSide)
                        {
                            Pl(P(8.5, 0), P(8.5, -5));
                            Pl(P(8.5, -1), P(12.5, -5));
                        }
                        if (j.ArcPlate && j.DoubleSide) ArcPlateFlag();
                        if (j.WeldAround) Circ(p2, t);
                        if (j.SameWeld) SameWeldArc();
                        break;
                    }
                    case WeldKind.SingleV2: // 单边V形焊2 dv2（无文字）
                    {
                        if (j.FieldWeld) FieldFlag();
                        Pl(p2, P(15, 0));
                        Pl(P(8.5, 0), P(8.5, 4));
                        Pl(P(8.5, 0), P(12.5, 4));
                        if (j.DoubleSide)
                        {
                            Pl(P(8.5, 0), P(8.5, -4));
                            Pl(P(8.5, 0), P(12.5, -4));
                        }
                        if (j.ArcPlate && j.DoubleSide) ArcPlateFlag();
                        if (j.WeldAround) Circ(p2, t);
                        if (j.SameWeld) SameWeldArc();
                        break;
                    }
                }

                tr.Commit();
            }
        }

        /// <summary>
        /// 确保焊缝/文字图层存在。不改当前层、颜色、线型等图纸全局状态——
        /// 所有实体在绘制时显式指定图层与颜色，操作前后图纸基本信息保持不变。
        /// </summary>
        private static void EnsureLayers(Transaction tr, Database db)
        {
            var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            foreach (var name in new[] { LayerWeld, LayerText })
            {
                if (lt.Has(name)) continue;
                lt.UpgradeOpen();
                var ltr = new LayerTableRecord
                {
                    Name = name,
                    Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(
                        Autodesk.AutoCAD.Colors.ColorMethod.ByAci, 7),
                };
                lt.Add(ltr);
                tr.AddNewlyCreatedDBObject(ltr, true);
            }
        }

        /// <summary>
        /// 取文字样式 TSSD_Norm；图纸中不存在时按原 LSP font:TSSD_Norm_Font 创建：
        /// fontfile=tssdeng.shx，bigfont=tssdchn.shx，高度 0，宽度因子 0.7，倾斜 0。
        /// 与原 LSP 一致：不做字体文件存在性检查，缺失时由 AutoCAD 自行替代。
        /// </summary>
        private static ObjectId EnsureTextStyle(Transaction tr, Database db, string name)
        {
            var tst = (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForRead);
            if (!tst.Has(name))
            {
                var tstW = (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForWrite);
                var rec = new TextStyleTableRecord { Name = name };
                var id = tstW.Add(rec);
                tr.AddNewlyCreatedDBObject(rec, true);
                rec.FileName = "tssdeng.shx";
                rec.BigFontFileName = "tssdchn.shx";
                rec.TextSize = 0;
                rec.XScale = 0.7;
                rec.ObliquingAngle = 0;
                return id;
            }
            return tst[name];
        }
    }

    // ========================================================================
    //  扩展图标：焊缝符号（角焊三角 + 尾线 + 围焊圆）
    // ========================================================================

    internal static class WeldIconFactory
    {
        private static DrawingGroup _group;
        private static ImageSource _image;

        public static DrawingGroup Drawing { get { Ensure(); return _group; } }
        public static ImageSource Create() { Ensure(); return _image; }

        private static void Ensure()
        {
            if (_group != null) return;
            var g = new DrawingGroup();
            Add(g, "M3,12 L21,12", "#2C6CB0");                 // 尾线
            Add(g, "M9,12 L9,5 L15,12 Z", "#FFC53D");          // 角焊三角
            Add(g, "M9,12 L9,19 L15,12 Z", "#9BB7D4");         // 双边（下）
            Add(g, "M22,12 m-3,0 a3,3 0 1,0 6,0 a3,3 0 1,0 -6,0", "#4A90D9"); // 围焊圆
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
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            brush.Freeze();
            var dg = new GeometryDrawing
            {
                Geometry = geo,
                Brush = brush,
                Pen = new Pen(Brushes.DimGray, 0.8),
            };
            dg.Freeze();
            g.Children.Add(dg);
        }
    }

    // ========================================================================
    //  扩展入口（IDTExtension）
    // ========================================================================

    public class WeldSeamClass : IDTExtension, INotifyPropertyChanged
    {
        // ---- 多实例防护：Duotab 可能重复创建实例，Dispose 不得误删新实例的命令 ----
        private static int _live;
        private static WeldSeamClass _current;
        private static void HfCmd() => _current?.RunHf();
        private static bool _dispatcherHooked;

        private const string CommandName = "HF";   // 标注焊缝（同原 LSP 快捷别名）

        private readonly string _settingsPath = WeldSettings.DefaultPath;
        private WeldSettings _settings;

        public WeldSeamClass()
        {
            _live++; _current = this;
            Trace.Log("================ 新实例 ctor ================");
            try { _settings = WeldSettings.Load(_settingsPath); }
            catch (Exception ex) { Trace.Log("ctor Load 设置失败", ex); _settings = new WeldSettings(); }
            HookDispatcher();
            try
            {
                if (DocumentTab.DocWindow != null)
                    DocumentTab.DocWindow.Dispatcher.Invoke(Initial);
                else
                    Initial();
            }
            catch (Exception ex) { Trace.Log("ctor 异常", ex); }
        }

        /// <summary>面板级兜底：Dispatcher 未处理异常不再带崩 AutoCAD。</summary>
        private void HookDispatcher()
        {
            if (_dispatcherHooked) return;
            try
            {
                if (DocumentTab.DocWindow != null)
                {
                    DocumentTab.DocWindow.Dispatcher.UnhandledException += (s, e) =>
                    {
                        Trace.Log("Dispatcher.UnhandledException", e.Exception);
                        try { e.Handled = true; } catch { }
                    };
                    _dispatcherHooked = true;
                }
            }
            catch (Exception ex) { Trace.Log("HookDispatcher 失败", ex); }
        }

        private void Initial()
        {
            try
            {
                // (CommandFlags)0 = Modal。绝不用 (CommandFlags)64（NoPaperSpace，
                // 布局空间会"未知命令"）。也不用 [CommandMethod] 特性。
                Utils.AddCommand("Duotab", CommandName, CommandName, (CommandFlags)0,
                    new CommandCallback(HfCmd));
                Trace.Log("命令注册完成: " + CommandName);
            }
            catch (Exception ex) { Trace.Log("Initial 异常", ex); }
        }

        public void Dispose()
        {
            _live--;
            Trace.Log($"Dispose (_live={_live})");
            if (_live <= 0)
            {
                try { Utils.RemoveCommand("Duotab", CommandName); } catch { }
                _current = null;
            }
        }

        // ---------------- HF：面板 → 命令上下文拾点 → 绘制 ----------------
        private void RunHf()
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            var ed = doc.Editor;
            try
            {
                _settings = WeldSettings.Load(_settingsPath);

                // 面板（模态）：只收集参数，不碰 Editor——收集完回到本命令上下文再拾点绘图
                var win = new WeldPanelWindow(_settings);
                bool? ok = null;
                try { ok = Application.ShowModalWindow(win); }
                catch { ok = win.ShowDialog(); }
                if (ok != true || win.Result == null) return;
                var job = win.Result;
                Trace.Log($"HF 参数: kind={WeldKindInfo.Name(job.Kind)} T={job.T} " +
                          $"v1={job.V1} v2={job.V2} v3={job.V3} " +
                          $"xch={job.FieldWeld} sbh={job.DoubleSide} yhb={job.ArcPlate} " +
                          $"wh={job.WeldAround} xth={job.SameWeld}");

                ed.WriteMessage("\n标注焊缝：拾取被焊件截面起点。");
                var pr1 = ed.GetPoint(new PromptPointOptions("\n拾取截面起点（焊缝引线起点）"));
                if (pr1.Status != PromptStatus.OK) return;
                var pr2 = ed.GetPoint(new PromptPointOptions("\n拾取截面终点（符号所在侧）")
                {
                    UseBasePoint = true,
                    BasePoint = pr1.Value,
                });
                if (pr2.Status != PromptStatus.OK) return;

                using (doc.LockDocument())
                {
                    WeldGeom.Draw(doc, job, pr1.Value, pr2.Value);
                }
                ed.WriteMessage($"\n{WeldKindInfo.Name(job.Kind)} 已标注（比例 {job.T:0.##}）。");
            }
            catch (Exception ex)
            {
                Trace.Log("HF 异常", ex);
                try { ed.WriteMessage("\n标注焊缝执行失败：" + ex.Message); } catch { }
            }
        }

        // ---- IDTExtension 其余成员 ----
        public Version LimitedVersion => new Version("4.0.0.0");
        public Version Version => new Version("1.0.0.0");
        public string Name => "标注焊缝";
        public string Description => "钢结构焊缝符号标注（移植自 OranceTools Weld-seam-drawing）";
        public string Author => "OranceTools";
        public string Copyright => "Ⓒ2026";
        public string Url => "";

        /// <summary>Duotab 插件页视图：图标 + 名称，点击触发 HF 命令。</summary>
        public System.Windows.Controls.UserControl HeaderView => BuildHeaderView();
        public System.Windows.Controls.UserControl SettingView => null;

        public RelayCommand Command => new RelayCommand((Action)delegate
        {
            try { global::Class.CommandClick.SendCommand(CommandName, true); } catch { }
        });

        private System.Windows.Controls.UserControl BuildHeaderView()
        {
            var sp = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(6, 2, 6, 2),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
            };
            var img = new System.Windows.Controls.Image { Source = Icon, Width = 18, Height = 18, Margin = new Thickness(0, 0, 6, 0) };
            var tb = new TextBlock { Text = Name, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
            sp.Children.Add(img);
            sp.Children.Add(tb);
            sp.MouseLeftButtonDown += (s, e) =>
            {
                try { global::Class.CommandClick.SendCommand(CommandName, true); } catch { }
            };
            var uc = new System.Windows.Controls.UserControl { Content = sp };
            return uc;
        }

        public ImageSource Icon => WeldIconFactory.Create();
        public DrawingGroup IconDrawing => WeldIconFactory.Drawing;
        public string IconText { get; set; } = "HF";
        public string Guid { get; } = "6D4F2B9A-11C3-4E52-8F71-A0D2C9E5B304";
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
