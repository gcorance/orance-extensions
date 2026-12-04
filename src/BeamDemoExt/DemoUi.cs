// ============================================================================
//  BeamDemoExt —— UI 组件（对齐 SteelBeamExt 的菜单样式）
//
//  · BeamWidthWindow  画梁中按 S 弹出的「梁宽选项」窗口（双线，输入框 + 预设按钮）
//  · ScaleWindow      画梁中按 S 弹出的「出图比例」窗口（单线）
//  · DemoIconFactory  扩展图标（内置矢量，无需图片资源）
// ============================================================================

using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace BeamDemoExt
{
    // ========================================================================
    //  UI 主题助手：合并 Duotab 宿主资源字典（逆向基准），回退样式用同一色板
    // ========================================================================
    internal static class DemoUiTheme
    {
        /// <summary>宿主资源字典（与 DtxContextMenu.DuotabTheme.Merge 同表）。</summary>
        private static readonly string[] HostDicts =
        {
            "FontDictonary", "VarDictionary", "TextBlockDictionary", "CheckBoxDictionary",
            "TextboxDictionary", "ButtonDictionary", "PathDictionary", "ComboBoxDictionary",
            "ComboBoxItemDictionary", "ScrollViewDictionary", "RadioButtonDictionary", "ContextMenu",
        };

        /// <summary>
        /// 合并 Duotab 宿主的 12 个资源字典到面板；之后控件即可
        /// Style="{DynamicResource NormalButtonStyle/SlideToggle/NormalTextBox/ComboBoxStyle1}"。
        /// 每个字典独立 try/catch（宿主缺失时静默跳过，走回退样式）。
        /// </summary>
        public static void MergeHost(FrameworkElement host)
        {
            if (host == null) return;
            try
            {
                var md = host.Resources.MergedDictionaries;
                foreach (var d in HostDicts)
                {
                    try
                    {
                        md.Add(new ResourceDictionary
                        {
                            Source = new Uri("/AutoCAD Duotab;component/ResourceDictionary/" + d + ".xaml",
                                             UriKind.Relative),
                        });
                    }
                    catch (Exception ex) { Trace.Log("MergeHost " + d, ex); }
                }
            }
            catch (Exception ex) { Trace.Log("MergeHost", ex); }
        }

        /// <summary>
        /// 方式 B 打底 + A 增强：先把自包含主题包 ExtensionTheme.xaml 合并进 host
        /// （离线/独立环境也能显示，键名与宿主同名同值），再合并宿主 12 字典做增强
        /// （SlideToggle / MenuItem / ComboBoxStyle1 等主题包没有的键）。
        /// 挂在所有 UI 入口上，替代单独 MergeHost。
        /// </summary>
        public static void MergeTheme(FrameworkElement host)
        {
            if (host == null) return;
            // 主题包统一由共享 UiKit 提供（单一真值），此处只做转发
            global::DuotabUi.UiKit.MergeTheme(host);
        }

        /// <summary>从合并后的主题字典取语义令牌（§10 键名，含宿主拼写 Foregroud）。</summary>
        public static Brush Token(FrameworkElement host, string key, Color fallback) =>
            TryBrush(host, key, fallback);

        /// <summary>取宿主样式键，取不到返回 null（调用方回退自绘）。</summary>
        public static Style TryStyle(FrameworkElement host, string key)
        {
            try { return host != null ? host.TryFindResource(key) as Style : null; }
            catch { return null; }
        }

        /// <summary>取宿主画刷键，取不到用回退色（DuotabTheme.Brush 套路）。</summary>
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

        /// <summary>Duotab 蓝（VarDictionary.Blue）。</summary>
        public static readonly SolidColorBrush Accent =
            new SolidColorBrush(Color.FromRgb(0x00, 0x63, 0xB1));
        /// <summary>勾选/滑块强调蓝（基准强调三件套之三）。</summary>
        public static readonly SolidColorBrush CheckAccent =
            new SolidColorBrush(Color.FromRgb(0x02, 0x61, 0xBF));
        public static readonly SolidColorBrush AccentOff =
            new SolidColorBrush(Color.FromRgb(0xE0, 0xE0, 0xE0));
        /// <summary>SlideToggle 关态灰（框/块同色）。</summary>
        public static readonly SolidColorBrush ToggleOff =
            new SolidColorBrush(Color.FromRgb(0x80, 0x80, 0x80));

        /// <summary>蓝色复选框样式（Duotab 色板：未选 #FFE0E0E0 边，选中 #FF0261BF 底 + 白勾）。</summary>
        public static readonly Style BlueCheck = BuildBlueCheck();

        private static Style BuildBlueCheck()
        {
            var st = new Style(typeof(System.Windows.Controls.CheckBox));
            st.Setters.Add(new Setter(FrameworkElement.FocusVisualStyleProperty, null));

            var tpl = new ControlTemplate(typeof(System.Windows.Controls.CheckBox));
            var factory = new FrameworkElementFactory(typeof(StackPanel));
            factory.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);

            // 勾选框
            var box = new FrameworkElementFactory(typeof(Border));
            box.Name = "checkBorder";
            box.SetValue(Border.WidthProperty, 16.0);
            box.SetValue(Border.HeightProperty, 16.0);
            box.SetValue(Border.CornerRadiusProperty, new CornerRadius(3));
            box.SetValue(Border.BorderThicknessProperty, new Thickness(1.5));
            box.SetValue(Border.BorderBrushProperty, AccentOff);
            box.SetValue(Border.BackgroundProperty, Brushes.White);
            box.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);

            var check = new FrameworkElementFactory(typeof(Path));
            check.Name = "checkPath";
            check.SetValue(Path.DataProperty, Geometry.Parse("M0,5 L4,9 L11,0"));
            check.SetValue(Path.StretchProperty, Stretch.Uniform);
            check.SetValue(Path.WidthProperty, 10.0);
            check.SetValue(Path.HeightProperty, 10.0);
            check.SetValue(Path.StrokeProperty, Brushes.White);
            check.SetValue(Path.StrokeThicknessProperty, 2.0);
            check.SetValue(Path.StrokeStartLineCapProperty, PenLineCap.Round);
            check.SetValue(Path.StrokeEndLineCapProperty, PenLineCap.Round);
            check.SetValue(Path.StrokeLineJoinProperty, PenLineJoin.Round);
            check.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            check.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            check.SetValue(UIElement.VisibilityProperty, Visibility.Collapsed);
            box.AppendChild(check);
            factory.AppendChild(box);

            // 文本
            var txt = new FrameworkElementFactory(typeof(ContentPresenter));
            txt.SetValue(FrameworkElement.MarginProperty, new Thickness(6, 0, 0, 0));
            txt.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            txt.SetValue(TextBlock.FontSizeProperty, 12.0);
            factory.AppendChild(txt);

            tpl.VisualTree = factory;
            // 触发器：勾选 = #FF0261BF 底 + 白勾；悬停边框同步
            var trig = new Trigger { Property = System.Windows.Controls.CheckBox.IsCheckedProperty, Value = true };
            trig.Setters.Add(new Setter(Border.BorderBrushProperty, CheckAccent, "checkBorder"));
            trig.Setters.Add(new Setter(Border.BackgroundProperty, CheckAccent, "checkBorder"));
            trig.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible, "checkPath"));
            tpl.Triggers.Add(trig);
            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BorderBrushProperty, CheckAccent, "checkBorder"));
            tpl.Triggers.Add(hover);

            st.Setters.Add(new Setter(System.Windows.Controls.Control.TemplateProperty, tpl));
            return st;
        }

        /// <summary>
        /// 滑块开关：完全对齐 Duotab 右键菜单的开关 —— SlideToggle 样式 + LayoutTransform
        /// 缩放 0.875（视觉 28×14）+ BorderBrush 绑定主题强调色（对齐 DuotabTheme.BindAccent）。
        /// 关 = 灰环灰块；悬停（关态）= 强调色亮显；开 = 强调色底 + 白块。
        /// onChanged 在每次切换后回调（已在 UI 线程）。
        /// </summary>
        public static FrameworkElement CreateToggle(FrameworkElement host, bool isOn, Action<bool> onChanged)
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

        /// <summary>强调色跟随主题（读取宿主 DocumentViewModel.ActiveColor，对齐 DuotabTheme.AccentColor）。</summary>
        public static System.Windows.Media.Color AccentColor()
        {
            try
            {
                var vm = Duotab.ViewModel.DocumentViewModel.Instance;
                if (vm != null && vm.ActiveColor != null) return vm.ActiveColor.Color;
            }
            catch { }
            return System.Windows.Media.Color.FromRgb(0x00, 0x78, 0xD4);
        }

        public static Brush AccentBrush()
        {
            var b = new SolidColorBrush(AccentColor());
            b.Freeze();
            return b;
        }

        /// <summary>BorderBrush 绑定主题强调色（对齐 DuotabTheme.BindAccent）。</summary>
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

        /// <summary>回退模板用：滑块 Canvas.Left 动画（0.1s，目标 T）。</summary>
        private static Storyboard AnimThumb(double to)
        {
            var anim = new DoubleAnimation { To = to, Duration = TimeSpan.FromMilliseconds(100) };
            Storyboard.SetTargetName(anim, "T");
            Storyboard.SetTargetProperty(anim, new PropertyPath("(Canvas.Left)"));
            var sb = new Storyboard();
            sb.Children.Add(anim);
            return sb;
        }

        /// <summary>
        /// 宿主字典缺失时的回退开关模板（逐项复刻 SlideToggle：
        /// 32×16、r8、滑块 12×12、Canvas.Left 2→16 动画 0.1s、
        /// 关=灰环灰块、悬停关态亮显强调色、开=强调色底白块）。
        /// </summary>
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
            t2.SetValue(UIElement.VisibilityProperty, Visibility.Collapsed);
            t.AppendChild(t2);
            canvas.AppendChild(t);
            grid.AppendChild(canvas);

            var hover = new FrameworkElementFactory(typeof(Border));
            hover.Name = "Hover";
            hover.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
            hover.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            hover.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(System.Windows.Controls.Control.BorderBrushProperty));
            hover.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            hover.SetValue(UIElement.VisibilityProperty, Visibility.Collapsed);
            grid.AppendChild(hover);

            tpl.VisualTree = grid;

            // 开 → 滑块右移（0.1s 动画）、轨道无边框、白块
            var on = new Trigger { Property = System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, Value = true };
            on.EnterActions.Add(new BeginStoryboard { Storyboard = AnimThumb(16) });
            on.ExitActions.Add(new BeginStoryboard { Storyboard = AnimThumb(2) });
            on.Setters.Add(new Setter(Border.BorderThicknessProperty, new Thickness(0), "B"));
            on.Setters.Add(new Setter(Border.BackgroundProperty, Brushes.White, "T"));
            tpl.Triggers.Add(on);

            // 关 → 透明轨道 + 灰环 + 灰块
            var off = new Trigger { Property = System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, Value = false };
            off.Setters.Add(new Setter(Border.BackgroundProperty, Brushes.Transparent, "B"));
            off.Setters.Add(new Setter(Border.BorderBrushProperty, ToggleOff, "B"));
            off.Setters.Add(new Setter(Border.BackgroundProperty, ToggleOff, "T"));
            tpl.Triggers.Add(off);

            // 关态悬停 → 亮显（环与块变强调色）
            var hoverTrig = new MultiTrigger();
            hoverTrig.Conditions.Add(new Condition(UIElement.IsMouseOverProperty, true));
            hoverTrig.Conditions.Add(new Condition(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, false));
            hoverTrig.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible, "Hover"));
            hoverTrig.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Collapsed, "B"));
            hoverTrig.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible, "T2"));
            tpl.Triggers.Add(hoverTrig);

            st.Setters.Add(new Setter(System.Windows.Controls.Control.TemplateProperty, tpl));
            return st;
        }
    }

    // ========================================================================
    //  全局参数同步：单双线在插件页开关 / 设置页开关之间双向实时联动
    // ========================================================================
    internal static class DemoSync
    {
        /// <summary>单双线全局值变化（头部开关、设置页开关都订阅刷新）。</summary>
        public static event Action<bool> SingleModeChanged;

        /// <summary>统一入口：写全局设置并广播（值未变则不广播，天然防循环）。</summary>
        public static void SetSingleMode(BeamDemoClass ext, bool on)
        {
            bool changed = false;
            try
            {
                var st = ext.GetSettings();
                if (st.SingleMode == on) return;
                st.SingleMode = on;
                ext.ApplySettings(st);
                changed = true;
            }
            catch (Exception ex) { Trace.Log("SetSingleMode", ex); }
            if (changed) SingleModeChanged?.Invoke(on);
        }

        /// <summary>设置页「保存并应用」等批量写入后调用，通知各处 UI 刷新。</summary>
        public static void NotifyApplied(bool on) => SingleModeChanged?.Invoke(on);
    }

    // ========================================================================
    //  画梁过程中按 S 弹出的「梁宽选项」窗口（双线，样式对齐 SteelBeamExt）
    // ========================================================================
    public class BeamWidthWindow : Window
    {
        private readonly string _typeName;
        private ComboBox _bwBox;                    // IsEditable：可输入也可下拉（对齐 SteelBeamExt）
        private TextBox _numBox;                    // 梁编号（全局默认文字）
        private System.Windows.Controls.CheckBox _showNumBox;
        private System.Windows.Controls.CheckBox _singleBox;

        /// <summary>确定后的梁宽（取消时无意义）。</summary>
        public double BeamWidth { get; private set; }
        /// <summary>梁编号默认文字。</summary>
        public string NumberText { get; private set; }
        /// <summary>是否显示梁编号（全局）。</summary>
        public bool ShowNumber { get; private set; }
        /// <summary>单线模式（全局；不勾 = 双线）。</summary>
        public bool SingleMode { get; private set; }

        private static readonly double[] Presets = { 125, 150, 200, 250, 300, 350 };

        public BeamWidthWindow(double current, string typeName, string numberText,
                               bool showNumber, bool singleMode)
        {
            _typeName = typeName;
            Title = "梁宽选项 - " + typeName;
            Width = 440;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = false;
            Topmost = true;
            DemoUiTheme.MergeTheme(this);
            Background = DemoUiTheme.TryBrush(this, "NormalBackground",
                Color.FromRgb(0xF8, 0xF8, 0xF8));
            Content = BuildUi(current, numberText, showNumber, singleMode);
            Loaded += (s, e) => { _bwBox.Focus();  };
        }

        /// <summary>套用主题包按钮样式（主 DuotabPrimaryButton / 次 DuotabSecondaryButton，缺失回退宿主样式）。</summary>
        private Button NewButton(string text, double w, double h, bool primary)
        {
            var b = new Button { Content = text, Width = w, Height = h, Cursor = Cursors.Hand };
            if (primary)
            {
                var st = DemoUiTheme.TryStyle(this, "DuotabPrimaryButton")
                         ?? DemoUiTheme.TryStyle(this, "SolidFillButton");
                if (st != null)
                {
                    b.Style = st;
                    return b;
                }
                b.Background = DemoUiTheme.Accent;
                b.Foreground = System.Windows.Media.Brushes.White;
                b.BorderThickness = new Thickness(0);
                return b;
            }
            var normal = DemoUiTheme.TryStyle(this, "DuotabSecondaryButton")
                         ?? DemoUiTheme.TryStyle(this, "NormalButtonStyle");
            if (normal != null) b.Style = normal;
            return b;
        }

        private UIElement BuildUi(double current, string numberText, bool showNumber, bool singleMode)
        {
            var root = new StackPanel
            {
                Margin = new Thickness(14),
                Background = DemoUiTheme.TryBrush(this, "NormalBackground",
                    Color.FromRgb(0xF8, 0xF8, 0xF8)),
            };

            // 标题行：类型名 + 单线模式开关（右侧，无标签，对齐设置页节标题样式）
            var titleRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 0, 0, 10),
            };
            titleRow.Children.Add(new TextBlock
            {
                Text = _typeName,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
            });
            _singleBox = MakeToggle(singleMode);
            _singleBox.Margin = new Thickness(14, 0, 0, 0);
            _singleBox.ToolTip = "单线模式（开 = 单线，关 = 双线）";
            titleRow.Children.Add(_singleBox);
            root.Children.Add(titleRow);

            root.Children.Add(Label("梁宽"));
            var row1 = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
            _bwBox = new ComboBox
            {
                Width = 120,
                Height = 28,
                IsEditable = true,
                Margin = new Thickness(0, 0, 8, 0),
            };
            var comboSt = DemoUiTheme.TryStyle(this, "ComboBoxStyle1");
            if (comboSt != null) _bwBox.Style = comboSt;
            foreach (double p in Presets) _bwBox.Items.Add(p.ToString("0.##"));
            _bwBox.Text = current.ToString("0.##");
            // 回车直接确定（对齐 SteelBeamExt）
            _bwBox.KeyDown += (s, e) => { if (e.Key == Key.Enter) Accept(); };
            row1.Children.Add(_bwBox);
            root.Children.Add(row1);

            var wrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
            foreach (double p in Presets)
            {
                double v = p;
                var b = NewButton(p.ToString("0"), 52, 28, false);
                b.Margin = new Thickness(0, 0, 6, 6);
                b.Click += (s, e) => { _bwBox.Text = v.ToString("0.##"); };
                wrap.Children.Add(b);
            }
            root.Children.Add(wrap);

            // 梁编号行：标签 + 输入框 + 显示梁编号开关（右侧，无标签，对齐设置页样式）
            var numRow = new Grid { Margin = new Thickness(0, 2, 0, 10) };
            numRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            numRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
            numRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var numLbl = new TextBlock
            {
                Text = "梁编号",
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(Color.FromRgb(0x80, 0x80, 0x80)),
            };
            Grid.SetColumn(numLbl, 0);
            numRow.Children.Add(numLbl);
            _numBox = new TextBox
            {
                Height = 28,
                Text = numberText ?? "GL1",
                VerticalContentAlignment = VerticalAlignment.Center,
            };
            var txtSt = DemoUiTheme.TryStyle(this, "DuotabTextBox") ?? DemoUiTheme.TryStyle(this, "NormalTextBox");
            if (txtSt != null) _numBox.Style = txtSt;
            Grid.SetColumn(_numBox, 1);
            numRow.Children.Add(_numBox);
            _showNumBox = MakeToggle(showNumber);
            _showNumBox.Margin = new Thickness(10, 0, 0, 0);
            _showNumBox.ToolTip = "显示梁编号";
            Grid.SetColumn(_showNumBox, 2);
            numRow.Children.Add(_showNumBox);
            root.Children.Add(numRow);
            _numBox.KeyDown += (s, e) => { if (e.Key == Key.Enter) Accept(); };

            root.Children.Add(ButtonBar());
            return root;
        }

        /// <summary>菜单同款开关（回退同规格自绘）。</summary>
        private System.Windows.Controls.CheckBox MakeToggle(bool isOn)
        {
            var t = DemoUiTheme.CreateToggle(this, isOn, null);
            t.VerticalAlignment = VerticalAlignment.Center;
            return (System.Windows.Controls.CheckBox)t;
        }

        private UIElement ButtonBar()
        {
            var bar = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            var ok = NewButton("确定", 84, 28, true);
            ok.IsDefault = true;
            ok.Margin = new Thickness(0, 0, 8, 0);
            ok.Click += (s, e) => Accept();
            var cancel = NewButton("取消", 84, 28, false);
            cancel.IsCancel = true;
            cancel.Click += (s, e) => { DialogResult = false; };
            bar.Children.Add(ok);
            bar.Children.Add(cancel);
            return bar;
        }

        private static TextBlock Label(string text)
        {
            return new TextBlock
            {
                Text = text,
                Margin = new Thickness(0, 6, 0, 4),
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromRgb(0x80, 0x80, 0x80))
            };
        }

        private void Accept()
        {
            double bw;
            if (!double.TryParse((_bwBox.Text ?? "").Trim(), out bw) || bw <= 0)
            {
                MessageBox.Show("梁宽必须是大于 0 的数字。", "梁宽选项", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            BeamWidth = bw;
            NumberText = (_numBox.Text ?? "").Trim();
            ShowNumber = _showNumBox.IsChecked == true;
            SingleMode = _singleBox.IsChecked == true;
            DialogResult = true;
        }
    }

    // ========================================================================
    //  画梁过程中按 S 弹出的「出图比例」窗口（单线，样式对齐 SteelBeamExt）
    // ========================================================================
    public class ScaleWindow : Window
    {
        private ComboBox _box;                      // IsEditable：可输入也可下拉
        private TextBox _numBox;                    // 梁编号（全局默认文字）
        private System.Windows.Controls.CheckBox _showNumBox;
        private System.Windows.Controls.CheckBox _singleBox;

        /// <summary>确定后的比例系数 S（取消时无意义）。</summary>
        public double Scale { get; private set; }
        /// <summary>梁编号默认文字。</summary>
        public string NumberText { get; private set; }
        /// <summary>是否显示梁编号（全局）。</summary>
        public bool ShowNumber { get; private set; }
        /// <summary>单线模式（全局；勾 = 单线，不勾 = 切回双线）。</summary>
        public bool SingleMode { get; private set; }

        private static readonly double[] Presets = { 50, 100, 150, 200, 250, 300 };

        public ScaleWindow(double current, string numberText, bool showNumber, bool singleMode)
        {
            Title = "出图比例";
            Width = 380;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = false;
            Topmost = true;
            DemoUiTheme.MergeTheme(this);

            var root = new StackPanel
            {
                Margin = new Thickness(14),
                Background = DemoUiTheme.TryBrush(this, "NormalBackground",
                    Color.FromRgb(0xF8, 0xF8, 0xF8)),
            };
            // 标题行：标题 + 单双线开关（右侧，对齐梁宽窗口：开=单线/关=双线，全局生效）
            var titleRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 0, 0, 10),
            };
            titleRow.Children.Add(new TextBlock
            {
                Text = "出图比例",
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
            });
            _singleBox = MakeToggle(singleMode);
            _singleBox.Margin = new Thickness(14, 0, 0, 0);
            _singleBox.ToolTip = "单线模式（开 = 单线，关 = 双线）";
            titleRow.Children.Add(_singleBox);
            root.Children.Add(titleRow);
            root.Children.Add(new TextBlock
            {
                Text = "比例系数 S",
                Margin = new Thickness(0, 4, 0, 4),
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromRgb(0x80, 0x80, 0x80))
            });
            _box = new ComboBox
            {
                Width = 120, Height = 28, IsEditable = true,
                Margin = new Thickness(0, 0, 8, 4),
            };
            var comboSt = DemoUiTheme.TryStyle(this, "ComboBoxStyle1");
            if (comboSt != null) _box.Style = comboSt;
            foreach (double p in Presets) _box.Items.Add(p.ToString("0.##"));
            _box.Text = current.ToString("0.##");
            _box.KeyDown += (s, e) => { if (e.Key == Key.Enter) Accept(); };
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(_box);
            root.Children.Add(row);

            var wrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
            foreach (double p in Presets)
            {
                double v = p;
                var b = new Button { Content = v.ToString("0"), Width = 52, Height = 28, Margin = new Thickness(0, 0, 6, 6), Cursor = Cursors.Hand };
                var normal = DemoUiTheme.TryStyle(this, "DuotabSecondaryButton") ?? DemoUiTheme.TryStyle(this, "NormalButtonStyle");
                if (normal != null) b.Style = normal;
                b.Click += (s, e) => { _box.Text = v.ToString("0.##"); };
                wrap.Children.Add(b);
            }
            root.Children.Add(wrap);

            // 梁编号行：标签 + 输入框 + 显示梁编号开关（右侧，无标签，对齐设置页样式）
            var numRow = new Grid { Margin = new Thickness(0, 2, 0, 10) };
            numRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            numRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
            numRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var numLbl = new TextBlock
            {
                Text = "梁编号",
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(Color.FromRgb(0x80, 0x80, 0x80)),
            };
            Grid.SetColumn(numLbl, 0);
            numRow.Children.Add(numLbl);
            _numBox = new TextBox
            {
                Height = 28,
                Text = numberText ?? "GL1",
                VerticalContentAlignment = VerticalAlignment.Center,
            };
            var txtSt = DemoUiTheme.TryStyle(this, "DuotabTextBox") ?? DemoUiTheme.TryStyle(this, "NormalTextBox");
            if (txtSt != null) _numBox.Style = txtSt;
            Grid.SetColumn(_numBox, 1);
            numRow.Children.Add(_numBox);
            _showNumBox = MakeToggle(showNumber);
            _showNumBox.Margin = new Thickness(10, 0, 0, 0);
            _showNumBox.ToolTip = "显示梁编号";
            Grid.SetColumn(_showNumBox, 2);
            numRow.Children.Add(_showNumBox);
            root.Children.Add(numRow);
            _numBox.KeyDown += (s, e) => { if (e.Key == Key.Enter) Accept(); };

            var bar = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            var okSt = DemoUiTheme.TryStyle(this, "DuotabPrimaryButton") ?? DemoUiTheme.TryStyle(this, "SolidFillButton");
            var ok = new Button { Content = "确定", Width = 84, Height = 28, IsDefault = true, Margin = new Thickness(0, 0, 8, 0), Cursor = Cursors.Hand };
            if (okSt != null) ok.Style = okSt;
            else
            {
                ok.Background = DemoUiTheme.Accent;
                ok.Foreground = System.Windows.Media.Brushes.White;
                ok.BorderThickness = new Thickness(0);
            }
            ok.Click += (s, e) => Accept();
            var cancel = new Button { Content = "取消", Width = 84, Height = 28, IsCancel = true, Cursor = Cursors.Hand };
            var cancelSt = DemoUiTheme.TryStyle(this, "DuotabSecondaryButton") ?? DemoUiTheme.TryStyle(this, "NormalButtonStyle");
            if (cancelSt != null) cancel.Style = cancelSt;
            cancel.Click += (s, e) => { DialogResult = false; };
            bar.Children.Add(ok);
            bar.Children.Add(cancel);
            root.Children.Add(bar);

            Content = root;
            Loaded += (s, e) => { _box.Focus();  };
        }

        private System.Windows.Controls.CheckBox MakeToggle(bool isOn)
        {
            var t = DemoUiTheme.CreateToggle(this, isOn, null);
            t.VerticalAlignment = VerticalAlignment.Center;
            return (System.Windows.Controls.CheckBox)t;
        }

        private void Accept()
        {
            double sc;
            if (!double.TryParse((_box.Text ?? "").Trim(), out sc) || sc <= 0)
            {
                MessageBox.Show("比例必须是大于 0 的数字。", "出图比例", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            Scale = sc;
            NumberText = (_numBox.Text ?? "").Trim();
            ShowNumber = _showNumBox.IsChecked == true;
            SingleMode = _singleBox.IsChecked == true;
            DialogResult = true;
        }
    }

    // ========================================================================
    //  图标：钢梁双线 + 端部收口（内置矢量，无需图片资源）
    // ========================================================================
    internal static class DemoIconFactory
    {
        private static DrawingGroup _group;
        private static ImageSource _image;

        public static DrawingGroup Drawing { get { Ensure(); return _group; } }
        public static ImageSource Create() { Ensure(); return _image; }

        private static void Ensure()
        {
            if (_group != null) return;

            var g = new DrawingGroup();
            // 双线梁体 + 端部刚接三角（示意）
            Add(g, "M2,4 L6,7 L18,7 L22,4 L22,8 L18,10 L6,10 L2,8 Z", "#4A90D9");
            Add(g, "M2,4 L6,7 L18,7 L22,4", "#2C6CB0");
            // 单线示意
            Add(g, "M6,12 L18,12 L18,16 L6,16 Z", "#9BB7D4");
            // 弧梁示意（辅助弧线）
            Add(g, "M4,20 Q12,14 20,20", "#FFC53D");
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
                Pen = new Pen(Brushes.DimGray, 0.8)
            };
            dg.Freeze();
            g.Children.Add(dg);
        }
    }
}
