// ============================================================================
//  DuotabUi —— 所有 Duotab .dtx 插件共用的 UI 基础件（源码级 Link 共享）
//
//  依据：duotab-dtx-dev skill →
//        docs/UI规范全文.md（规范全文）
//        Theme/ExtensionTheme.xaml（自包含主题包）
//        docs/UI样式基准.md §10（方式 B 打底 + 方式 A 增强）
//
//  用法（每个工程只需两步）：
//    1) csproj 里 Link 本文件与 Theme/ExtensionTheme.xaml（见 shared/README.md）
//    2) 每个 Window / UserControl 构造开头调用 DuotabUi.UiKit.MergeTheme(this);
//       控件用 DuotabUi.UiKit.MakeButton / MakeTextBox / SectionTitle / CreateToggle
//
//  约定：色值 / 尺寸与主题包完全一致；键名照抄宿主拼写（Foregroud / SubForegroud）。
// ============================================================================

using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace DuotabUi
{
    /// <summary>Duotab 扩展统一 UI 基础件（自包含主题包 + 宿主字典增强）。</summary>
    internal static class UiKit
    {
        // ---------------------------------------------------------------
        //  一、色板令牌（与 Theme/ExtensionTheme.xaml 同值）
        // ---------------------------------------------------------------
        public static readonly SolidColorBrush Foreground = Freeze(0x00, 0x00, 0x00);
        public static readonly SolidColorBrush SubForeground = Freeze(0x80, 0x80, 0x80);
        public static readonly SolidColorBrush WeakForeground = Freeze(0xC1, 0xC1, 0xC1);
        public static readonly SolidColorBrush TitleForeground = Freeze(0x77, 0x77, 0x77);

        public static readonly SolidColorBrush AppBackground = Freeze(0xF0, 0xF0, 0xF0);
        public static readonly SolidColorBrush NormalBackground = Freeze(0xF8, 0xF8, 0xF8);
        public static readonly SolidColorBrush NormalBorderBackground = Freeze(0xFB, 0xFB, 0xFB);
        public static readonly SolidColorBrush HoverBackground = Freeze(0xF6, 0xF6, 0xF6);

        public static readonly SolidColorBrush NormalBorder = Freeze(0xE5, 0xE5, 0xE5);
        public static readonly SolidColorBrush TextBorderColor = Freeze(0xE1, 0xE1, 0xE2);

        public static readonly SolidColorBrush Blue = Freeze(0x00, 0x63, 0xB1);
        public static readonly SolidColorBrush BlueBrush = Freeze(0x00, 0x8B, 0xFF);
        public static readonly SolidColorBrush HoverBlue = Freeze(0x46, 0xAB, 0xFF);
        public static readonly SolidColorBrush DownBlue = Freeze(0x00, 0x67, 0xBD);
        public static readonly SolidColorBrush LightBlue = Freeze(0xE5, 0xF3, 0xFF);

        public static readonly SolidColorBrush Green = Freeze(0x16, 0x5A, 0x35);
        public static readonly SolidColorBrush Brown = Freeze(0x9D, 0x5D, 0x00);
        public static readonly SolidColorBrush Red = Freeze(0xD1, 0x34, 0x38);

        // ---------------------------------------------------------------
        //  二、尺寸令牌
        // ---------------------------------------------------------------
        /// <summary>控件标准高度（按钮 / 输入框 / 下拉）。</summary>
        public const double ControlHeight = 28;
        /// <summary>列表行高。</summary>
        public const double RowHeight = 28;
        /// <summary>圆角（宿主一律 5，没有 8/10/12）。</summary>
        public const double CornerRadiusValue = 5;
        /// <summary>正文字号。</summary>
        public const double FontSizeValue = 12;

        // ---------------------------------------------------------------
        //  三、资源合并：B 打底（自包含主题包）+ A 增强（宿主 12 字典）
        // ---------------------------------------------------------------

        /// <summary>宿主资源字典（与 DtxContextMenu.DuotabTheme.Merge 同表）。</summary>
        private static readonly string[] HostDicts =
        {
            "FontDictonary", "VarDictionary", "TextBlockDictionary", "CheckBoxDictionary",
            "TextboxDictionary", "ButtonDictionary", "PathDictionary", "ComboBoxDictionary",
            "ComboBoxItemDictionary", "ScrollViewDictionary", "RadioButtonDictionary", "ContextMenu",
        };

        private static bool _themeTried;

        /// <summary>
        /// 合并主题资源到 host：先合并本程序集内嵌的 Theme/ExtensionTheme.xaml
        /// （离线/独立环境也能正确显示），再合并宿主 12 个字典做增强
        /// （SlideToggle / MenuItem / ComboBoxStyle1 等主题包没有的键）。
        /// 每个字典独立 try/catch，宿主缺失时静默跳过。
        /// </summary>
        public static void MergeTheme(FrameworkElement host)
        {
            if (host == null) return;
            MergeThemePack(host);
            foreach (var d in HostDicts)
            {
                try
                {
                    host.Resources.MergedDictionaries.Add(new ResourceDictionary
                    {
                        Source = new Uri("/AutoCAD Duotab;component/ResourceDictionary/" + d + ".xaml",
                                         UriKind.Relative),
                    });
                }
                catch { /* 宿主字典缺失属正常降级 */ }
            }
            _themeTried = true;
        }

        /// <summary>只合并自包含主题包（宿主字典另行处理的老代码用）。</summary>
        public static void MergeThemePack(FrameworkElement host)
        {
            if (host == null) return;
            try
            {
                var asm = typeof(UiKit).Assembly.GetName().Name;
                host.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("/" + asm + ";component/Theme/ExtensionTheme.xaml", UriKind.Relative),
                });
            }
            catch { /* 主题包记录缺失时走代码内回退样式 */ }
        }

        /// <summary>主题包是否已尝试合并（供调用方判断是否用宿主样式键）。</summary>
        public static bool ThemeMerged { get { return _themeTried; } }

        // ---------------------------------------------------------------
        //  四、资源查找
        // ---------------------------------------------------------------

        /// <summary>取样式键，取不到返回 null（调用方回退代码内样式）。</summary>
        public static Style TryStyle(FrameworkElement host, string key)
        {
            try { return host != null ? host.TryFindResource(key) as Style : null; }
            catch { return null; }
        }

        /// <summary>取画刷键，取不到用回退色。</summary>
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

        /// <summary>取语义令牌（Foregroud / SubForegroud / WeakForegroud / Blue …）。</summary>
        public static Brush Token(FrameworkElement host, string key, Color fallback)
            => TryBrush(host, key, fallback);

        // ---------------------------------------------------------------
        //  五、控件工厂（统一尺寸与状态反馈）
        // ---------------------------------------------------------------

        private static ControlTemplate _secondaryTemplate;
        private static ControlTemplate _primaryTemplate;

        /// <summary>次按钮模板：白底描边，悬停 HoverBackground + BlueBrush 边，按下 LightBlue，禁用换 WeakForegroud 字色。</summary>
        public static ControlTemplate SecondaryTemplate()
        {
            if (_secondaryTemplate != null) return _secondaryTemplate;
            _secondaryTemplate = BuildButtonTemplate(
                NormalBorderBackground, NormalBorder, HoverBackground, BlueBrush, LightBlue);
            return _secondaryTemplate;
        }

        /// <summary>主按钮模板：蓝底白字，悬停 HoverBlue，按下 DownBlue，禁用 NormalBorder 底 + SubForegroud 字。</summary>
        public static ControlTemplate PrimaryTemplate()
        {
            if (_primaryTemplate != null) return _primaryTemplate;
            _primaryTemplate = BuildButtonTemplate(
                Blue, Blue, HoverBlue, HoverBlue, DownBlue);
            return _primaryTemplate;
        }

        private static ControlTemplate BuildButtonTemplate(
            SolidColorBrush bg, SolidColorBrush borderBrush,
            SolidColorBrush hoverBg, SolidColorBrush hoverBorder, SolidColorBrush pressedBg)
        {
            var bd = new FrameworkElementFactory(typeof(Border), "Bd");
            bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            bd.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
            bd.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(CornerRadiusValue));
            bd.SetValue(Border.SnapsToDevicePixelsProperty, true);

            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty,
                new TemplateBindingExtension(Control.HorizontalContentAlignmentProperty));
            presenter.SetValue(FrameworkElement.VerticalAlignmentProperty,
                new TemplateBindingExtension(Control.VerticalContentAlignmentProperty));
            presenter.SetValue(ContentPresenter.RecognizesAccessKeyProperty, true);
            bd.AppendChild(presenter);

            var t = new ControlTemplate(typeof(Button)) { VisualTree = bd };

            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BackgroundProperty, hoverBg, "Bd"));
            hover.Setters.Add(new Setter(Border.BorderBrushProperty, hoverBorder, "Bd"));
            t.Triggers.Add(hover);

            var pressed = new Trigger { Property = Button.IsPressedProperty, Value = true };
            pressed.Setters.Add(new Setter(Border.BackgroundProperty, pressedBg, "Bd"));
            t.Triggers.Add(pressed);

            // 规范 §禁用态：换字色，不降整块透明度
            var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            disabled.Setters.Add(new Setter(Control.ForegroundProperty, WeakForeground));
            disabled.Setters.Add(new Setter(Border.BackgroundProperty, NormalBackground, "Bd"));
            disabled.Setters.Add(new Setter(Border.BorderBrushProperty, NormalBorder, "Bd"));
            t.Triggers.Add(disabled);

            t.Seal();
            return t;
        }

        /// <summary>
        /// 标准按钮（高 28 / 圆角 5 / 字号 12）。primary = 主操作（每屏最多一个）。
        /// 优先用主题包样式键 DuotabPrimaryButton / DuotabSecondaryButton，取不到用代码模板。
        /// </summary>
        public static Button MakeButton(FrameworkElement host, string content, double width = double.NaN,
            string toolTip = null, Thickness? margin = null, bool isPrimary = false)
        {
            var b = new Button
            {
                Content = content,
                Height = ControlHeight,
                MinWidth = 60,
                Padding = new Thickness(12, 0, 12, 0),
                FocusVisualStyle = null,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                FontSize = FontSizeValue,
                Foreground = isPrimary ? Brushes.White : Foreground,
                Background = isPrimary ? Blue : NormalBorderBackground,
                BorderBrush = isPrimary ? Blue : NormalBorder,
                BorderThickness = new Thickness(1),
                ToolTip = toolTip,
                Cursor = Cursors.Hand,
                Template = isPrimary ? PrimaryTemplate() : SecondaryTemplate(),
            };
            var st = TryStyle(host, isPrimary ? "DuotabPrimaryButton" : "DuotabSecondaryButton");
            if (st != null) b.Style = st;
            if (!double.IsNaN(width)) b.Width = width;
            if (margin.HasValue) b.Margin = margin.Value;
            return b;
        }

        /// <summary>标准输入框（高 28 / 圆角 5 / 聚焦蓝边）。</summary>
        public static TextBox MakeTextBox(FrameworkElement host)
        {
            var t = new TextBox
            {
                Height = ControlHeight,
                Padding = new Thickness(4, 0, 4, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
                FontSize = FontSizeValue,
                Background = Brushes.White,
                BorderBrush = TextBorderColor,
                BorderThickness = new Thickness(1),
            };
            var st = TryStyle(host, "DuotabTextBox");
            if (st != null) t.Style = st;
            return t;
        }

        /// <summary>标准下拉框（高 28，可编辑）。</summary>
        public static ComboBox MakeComboBox(FrameworkElement host, bool editable = true)
        {
            var c = new ComboBox
            {
                Height = ControlHeight,
                IsEditable = editable,
                VerticalContentAlignment = VerticalAlignment.Center,
                FontSize = FontSizeValue,
            };
            var st = TryStyle(host, "ComboBoxStyle1");
            if (st != null) c.Style = st;
            return c;
        }

        /// <summary>
        /// 宿主同款复选框（默认圆形点选 NormalRadioLikeCheckBox，见基准 §2）。
        /// 宿主字典全是具名键、没有隐式样式：直接 new CheckBox 不套键会落回
        /// WPF 默认黑方勾（QuickSelectExt 实测踩坑）。用 SetResourceReference 挂键，
        /// 宿主字典缺失时自动回退默认外观。key 可传其他变体
        /// （ButtonLikeCheckBoxStyle / OutborderCheckBoxStyle / WeakCheckBox / SlideToggle）。
        /// 注意：宿主模板大多没有不定态视觉，IsChecked=null 显示为未勾。
        /// </summary>
        public static CheckBox MakeCheckBox(FrameworkElement host, string content = null,
            bool? isChecked = null, string key = "NormalRadioLikeCheckBox")
        {
            var cb = new CheckBox
            {
                VerticalAlignment = VerticalAlignment.Center,
                FocusVisualStyle = null,
                Cursor = Cursors.Hand,
            };
            if (content != null) cb.Content = content;
            if (isChecked.HasValue) cb.IsChecked = isChecked;
            cb.SetResourceReference(FrameworkElement.StyleProperty, key);
            return cb;
        }

        /// <summary>分组标题（12 号 / TitleForeground 灰 / 上留白）。</summary>
        public static TextBlock SectionTitle(FrameworkElement host, string text)
        {
            var t = new TextBlock
            {
                Text = text,
                FontSize = FontSizeValue,
                Foreground = TitleForeground,
                Margin = new Thickness(0, 10, 0, 4),
            };
            var st = TryStyle(host, "DuotabSectionTitle");
            if (st != null) t.Style = st;
            return t;
        }

        /// <summary>正文（12 号 / 主字色）。</summary>
        public static TextBlock BodyText(FrameworkElement host, string text)
        {
            var t = new TextBlock
            {
                Text = text,
                FontSize = FontSizeValue,
                Foreground = Foreground,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var st = TryStyle(host, "DuotabBodyText");
            if (st != null) t.Style = st;
            return t;
        }

        /// <summary>说明文字（12 号 / SubForegroud 灰 / 自动换行）。</summary>
        public static TextBlock HintText(FrameworkElement host, string text)
        {
            var t = new TextBlock
            {
                Text = text,
                FontSize = FontSizeValue,
                Foreground = SubForeground,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var st = TryStyle(host, "DuotabHintText");
            if (st != null) t.Style = st;
            return t;
        }

        /// <summary>复选框标签（12 号 / 主字色）。</summary>
        public static TextBlock MakeLabel(string text)
            => new TextBlock
            {
                Text = text,
                FontSize = FontSizeValue,
                Foreground = SubForeground,
                VerticalAlignment = VerticalAlignment.Center,
            };

        /// <summary>
        /// 菜单同款滑块开关：SlideToggle + ScaleTransform(0.875)（视觉 28×14），
        /// 关=灰环灰块 / 悬停亮显 / 开=强调色底+白块。
        /// </summary>
        public static FrameworkElement CreateToggle(FrameworkElement host, bool isOn, Action<bool> onChanged)
        {
            var cb = new CheckBox
            {
                IsChecked = isOn,
                VerticalAlignment = VerticalAlignment.Center,
                FocusVisualStyle = null,
                Cursor = Cursors.Hand,
                LayoutTransform = new ScaleTransform(0.875, 0.875),
            };
            var st = TryStyle(host, "SlideToggle");
            cb.Style = st ?? BuildFallbackToggle();
            cb.Checked += (s, e) => onChanged?.Invoke(true);
            cb.Unchecked += (s, e) => onChanged?.Invoke(false);
            return cb;
        }

        private static Style _fallbackToggle;

        /// <summary>宿主 SlideToggle 缺失时的同规格自绘（26×14 视觉 / 圆角 7）。</summary>
        private static Style BuildFallbackToggle()
        {
            if (_fallbackToggle != null) return _fallbackToggle;

            var st = new Style(typeof(CheckBox));
            st.Setters.Add(new Setter(FrameworkElement.FocusVisualStyleProperty, null));

            var tpl = new ControlTemplate(typeof(CheckBox));
            var track = new FrameworkElementFactory(typeof(Border), "track");
            track.SetValue(Border.WidthProperty, 32.0);
            track.SetValue(Border.HeightProperty, 16.0);
            track.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
            track.SetValue(Border.BackgroundProperty, Brushes.White);
            track.SetValue(Border.BorderBrushProperty, SubForeground);
            track.SetValue(Border.BorderThicknessProperty, new Thickness(1));

            var knob = new FrameworkElementFactory(typeof(Border), "knob");
            knob.SetValue(Border.WidthProperty, 12.0);
            knob.SetValue(Border.HeightProperty, 12.0);
            knob.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
            knob.SetValue(Border.BackgroundProperty, SubForeground);
            knob.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
            knob.SetValue(FrameworkElement.MarginProperty, new Thickness(2, 0, 0, 0));
            knob.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            track.AppendChild(knob);
            tpl.VisualTree = track;

            var on = new Trigger { Property = CheckBox.IsCheckedProperty, Value = true };
            on.Setters.Add(new Setter(Border.BackgroundProperty, Blue, "track"));
            on.Setters.Add(new Setter(Border.BorderBrushProperty, Blue, "track"));
            on.Setters.Add(new Setter(Border.BackgroundProperty, Brushes.White, "knob"));
            on.Setters.Add(new Setter(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Right, "knob"));
            on.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0, 0, 2, 0), "knob"));
            tpl.Triggers.Add(on);

            st.Setters.Add(new Setter(Control.TemplateProperty, tpl));
            _fallbackToggle = st;
            return st;
        }

        // ---------------------------------------------------------------
        //  六、窗口骨架约定
        // ---------------------------------------------------------------

        /// <summary>把窗口套成统一外观：根留白 10、背景 AppBackground、字号 12、布局取整。</summary>
        public static void DressWindow(Window w)
        {
            if (w == null) return;
            try
            {
                w.UseLayoutRounding = true;
                w.SnapsToDevicePixels = true;
                w.Background = AppBackground;
                w.FontSize = FontSizeValue;
                w.FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI, SimSun");
                w.ShowInTaskbar = false;
            }
            catch { }
        }

        // ---------------------------------------------------------------
        //  七、内部
        // ---------------------------------------------------------------

        private static SolidColorBrush Freeze(byte r, byte g, byte b)
        {
            var b2 = new SolidColorBrush(Color.FromRgb(r, g, b));
            b2.Freeze();
            return b2;
        }
    }
}
