// ============================================================================
//  ColumnDimExt —— 面板（WPF，合并 Duotab 宿主样式，约 260 宽）
//  只收集参数；所有 Editor 操作经 ColumnDimClass.Request → ZDWEXEC 在命令上下文执行。
// ============================================================================

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Exception = System.Exception;

namespace ColumnDimExt
{
    internal static class Theme
    {
        private static readonly string[] HostDicts =
        {
            "FontDictonary", "VarDictionary", "TextBlockDictionary", "CheckBoxDictionary",
            "TextboxDictionary", "ButtonDictionary", "PathDictionary", "ComboBoxDictionary",
            "ComboBoxItemDictionary", "ScrollViewDictionary", "RadioButtonDictionary", "ContextMenu",
        };

        public static void Merge(FrameworkElement host)
        {
            global::DuotabUi.UiKit.MergeTheme(host); // 主题包（B）+ 宿主字典（A），单一真值在 shared/DuotabUi
        }

        public static void Use(FrameworkElement host, FrameworkElement el, string key)
        {
            try { if (host.TryFindResource(key) is Style st) el.Style = st; } catch { }
        }

        public static Brush Brush(FrameworkElement host, string key, Color fallback)
        {
            try { if (host.TryFindResource(key) is Brush b) return b; } catch { }
            var s = new SolidColorBrush(fallback); s.Freeze(); return s;
        }

        /// <summary>ACI → RGB（常用 1–9 精确，其余走 AutoCAD 颜色表，失败灰）。</summary>
        public static Color Aci(int i)
        {
            switch (i)
            {
                case 1: return Colors.Red;
                case 2: return Colors.Yellow;
                case 3: return Color.FromRgb(0, 255, 0);
                case 4: return Colors.Cyan;
                case 5: return Colors.Blue;
                case 6: return Colors.Magenta;
                case 7: return Colors.Black;
                case 8: return Color.FromRgb(128, 128, 128);
                case 9: return Color.FromRgb(192, 192, 192);
            }
            try
            {
                var c = Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci, (short)i);
                var d = c.ColorValue;
                return Color.FromRgb(d.R, d.G, d.B);
            }
            catch { return Colors.Gray; }
        }
    }

    public class ColumnDimWindow : Window
    {
        private readonly ColumnDimSettings _s;
        private CheckBox _avoid;
        private bool _avoidAvailable;
        private List<string> _allLayers = new List<string>();
        private TextBox _colLayers, _axLayers;
        private ComboBox _dimLayer;
        private ComboBox _style, _sides, _dir;
        private RadioButton _modePoint, _modeOuter;
        private CheckBox _skip;
        private Canvas _preview;
        // v1.6 选项页
        private TabControl _tabs;
        private TextBox _cirLayers;
        private RadioButton _cirRound, _cirEdge;
        private readonly Grid _root = new Grid();

        private readonly List<string> layers, lsLayers;
        private readonly bool avoidAvailable;

        public ColumnDimWindow(ColumnDimSettings s, List<string> styles, string defStyle,
                               List<string> layerList, List<string> layerStateList, bool dimAvoidLoaded)
        {
            // 统一主题：自包含主题包（B 打底）+ 宿主字典（A 增强）
            global::DuotabUi.UiKit.MergeTheme(this);
            layers = layerList; lsLayers = layerStateList; avoidAvailable = dimAvoidLoaded; _avoidAvailable = dimAvoidLoaded;
            _s = s ?? new ColumnDimSettings();
            Title = "柱定位";
            Width = 268;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStyle = WindowStyle.ToolWindow;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Theme.Merge(this);
            Background = Theme.Brush(this, "AppBackground", Color.FromRgb(0xF0, 0xF0, 0xF0));
            FontSize = 12;
            Dispatcher.UnhandledException += (o, e) => { Trace.Log("面板异常", e.Exception); e.Handled = true; };
            try { Content = Build(styles ?? new List<string>(), defStyle); }
            catch (Exception ex) { Trace.Log("Build 面板", ex); Content = new TextBlock { Text = "面板构建失败：" + ex.Message }; }
        }

        // ---------------- 构建（v1.6：共用区 + 「方柱 / 圆柱」选项页） ----------------
        private UIElement Build(List<string> styles, string defStyle)
        {
            var sp = new StackPanel { Margin = new Thickness(10) };

            // ---- 共用：标注样式 / 标注图层 / 轴线图层（方柱、圆柱都用）----
            _style = new ComboBox { Height = 24 };
            Theme.Use(this, _style, "ComboBoxStyle1");
            foreach (var n in styles) _style.Items.Add(n);
            if (!string.IsNullOrEmpty(defStyle)) _style.SelectedItem = styles.FirstOrDefault(n => n.Equals(defStyle, StringComparison.OrdinalIgnoreCase));
            if (_style.SelectedIndex < 0 && _style.Items.Count > 0) _style.SelectedIndex = 0;
            sp.Children.Add(Row("标注样式", _style));

            _dimLayer = BuildLayerCombo(layers ?? new List<string>(), lsLayers ?? new List<string>());
            sp.Children.Add(Row("标注图层", _dimLayer));

            _axLayers = Box(_s.AxisLayers);
            sp.Children.Add(Row("轴线图层", _axLayers, PickBtn(true)));

            // ---- 选项页 ----
            _tabs = new TabControl
            {
                Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                Padding = new Thickness(0, 6, 0, 0), Margin = new Thickness(0, 2, 0, 2), FocusVisualStyle = null,
            };
            var tabStyle = TabItemStyle();

            // ===== 方柱页（原有全部设置）=====
            var sq = new StackPanel();
            _colLayers = Box(_s.ColumnLayers);
            sq.Children.Add(Row("柱子图层", _colLayers, PickBtn(false)));

            var mode = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 6) };
            var ml = Label("定位方式"); ml.Width = 64; mode.Children.Add(ml);
            _modePoint = new RadioButton { Content = "逐点定位", GroupName = "zdw_mode", IsChecked = _s.Mode == 0, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center, FocusVisualStyle = null };
            _modeOuter = new RadioButton { Content = "外围定位", GroupName = "zdw_mode", IsChecked = _s.Mode == 1, VerticalAlignment = VerticalAlignment.Center, FocusVisualStyle = null };
            mode.Children.Add(_modePoint); mode.Children.Add(_modeOuter);
            sq.Children.Add(mode);

            _dir = new ComboBox { Height = 24 };
            Theme.Use(this, _dir, "ComboBoxStyle1");
            foreach (var n in new[] { "左下", "右下", "左上", "右上" }) _dir.Items.Add(n);
            _dir.SelectedIndex = Math.Max(0, Math.Min(3, _s.Dir));
            _dir.SelectionChanged += (o, e) => DrawPreview();
            void SyncDir()
            {
                bool outer = _modeOuter.IsChecked == true;
                _dir.IsEnabled = !outer; _dir.Opacity = outer ? 0.5 : 1;
                DrawPreview();
            }
            _modePoint.Checked += (o, e) => SyncDir();
            _modeOuter.Checked += (o, e) => SyncDir();

            var opt = new Grid { Margin = new Thickness(0, 0, 0, 2) };
            opt.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            opt.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });
            opt.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(72) });
            _skip = new CheckBox { Content = "居中不标", IsChecked = _s.SkipCentered, VerticalAlignment = VerticalAlignment.Center, FocusVisualStyle = null };
            var sl = Label("标注边数"); Grid.SetColumn(sl, 1); opt.Children.Add(sl);
            _sides = new ComboBox { Height = 24 };
            Theme.Use(this, _sides, "ComboBoxStyle1");
            foreach (var n in new[] { "一边", "两边", "三边", "全标" }) _sides.Items.Add(n);
            _sides.SelectedIndex = Math.Max(0, Math.Min(3, _s.Sides - 1));
            _sides.SelectionChanged += (o, e) => DrawPreview();
            _skip.Checked += (o, e) => DrawPreview(); _skip.Unchecked += (o, e) => DrawPreview();
            Grid.SetColumn(_sides, 2); opt.Children.Add(_sides);
            sq.Children.Add(opt);
            _tabs.Items.Add(new TabItem { Header = "方柱", Content = sq, Style = tabStyle });

            // ===== 圆柱页 =====
            var cp = new StackPanel();
            _cirLayers = Box(_s.CircleLayers);
            _cirLayers.ToolTip = "留空 = 沿用方柱页的柱子图层";
            cp.Children.Add(Row("圆柱图层", _cirLayers, PickBtnKind(PendingKind.PickCircleLayer, "点选圆柱（可点块内）追加其图层")));

            var cm = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 6) };
            var cml = Label("标注方式"); cml.Width = 64; cm.Children.Add(cml);
            _cirRound = new RadioButton { Content = "圆心", GroupName = "zdw_cir", IsChecked = _s.CircleMode == 0, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center, FocusVisualStyle = null };
            _cirEdge = new RadioButton { Content = "外边缘", GroupName = "zdw_cir", IsChecked = _s.CircleMode == 1, VerticalAlignment = VerticalAlignment.Center, FocusVisualStyle = null };
            cm.Children.Add(_cirRound); cm.Children.Add(_cirEdge);
            cp.Children.Add(cm);

            cp.Children.Add(new TextBlock
            {
                Text = "圆心：按圆心到轴线距离标注（偏轴才标；圆心在轴上且勾选居中不标则不标）。\n外边缘：按外接方形，同方柱页的边数规则。方向/居中不标为共用设置。椭圆总按外边缘。",
                TextWrapping = TextWrapping.Wrap, FontSize = 11, Margin = new Thickness(0, 0, 0, 2),
                Foreground = Theme.Brush(this, "SubForegroud", Color.FromRgb(0x80, 0x80, 0x80)),
            });

            void SyncCir() => DrawPreview();
            _cirRound.Checked += (o, e) => SyncCir(); _cirEdge.Checked += (o, e) => SyncCir();
            _tabs.Items.Add(new TabItem { Header = "圆柱", Content = cp, Style = tabStyle });
            _tabs.SelectedIndex = 0;
            _tabs.SelectionChanged += (o, e) => { if (ReferenceEquals(e.OriginalSource, _tabs)) DrawPreview(); };
            // v1.7：标注方向 / 居中不标 移到共用区，方柱、圆柱都生效
            var shared = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            shared.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
            shared.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            shared.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            shared.Children.Add(Label("标注方向"));
            Grid.SetColumn(_dir, 1); shared.Children.Add(_dir);
            _skip.Margin = new Thickness(8, 0, 0, 0);
            _skip.ToolTip = "柱中心 / 圆心与轴线重合的方向不标注";
            Grid.SetColumn(_skip, 2); shared.Children.Add(_skip);
            sp.Children.Add(shared);
            sp.Children.Add(_tabs);

            // ---- 共用：DimAvoid 联动 ----
            _avoid = new CheckBox
            {
                Content = "标注后自动避让（DimAvoid）",
                IsChecked = _s.AutoAvoid && avoidAvailable,
                IsEnabled = avoidAvailable,
                Opacity = avoidAvailable ? 1 : 0.5,
                ToolTip = avoidAvailable ? "标注完成后调用 DimAvoid 的文字避让处理新建尺寸" : "未检测到已加载的 DimAvoid 扩展",
                FocusVisualStyle = null, Margin = new Thickness(0, 4, 0, 6),
            };
            sp.Children.Add(_avoid);

            // 示意预览（随选项页切换方柱/圆柱示意）
            _preview = new Canvas { Width = 240, Height = 150, Background = Brushes.Black, ClipToBounds = true };
            sp.Children.Add(new Border { CornerRadius = new CornerRadius(5), ClipToBounds = true, Child = _preview, Margin = new Thickness(0, 0, 0, 8), HorizontalAlignment = HorizontalAlignment.Center });

            var go = new Button { Content = "确定开始标注", Height = 30, FocusVisualStyle = null };
            Theme.Use(this, go, "NormalButtonStyle");
            go.Click += (o, e) => Submit(PendingKind.Run);
            sp.Children.Add(go);

            SyncDir();
            SyncCir();
            return sp;
        }

        /// <summary>
        /// 选项页头样式（按 ui-style-baseline：圆角 5、FocusVisualStyle=null、悬停 #FFF6F6F6、
        /// 选中 = RadioButtonStyle 同款 Highlight #FF0066C0 底 + 白字、禁用用 Opacity）。
        /// </summary>
        private Style TabItemStyle()
        {
            var st = new Style(typeof(TabItem));
            st.Setters.Add(new Setter(FrameworkElement.FocusVisualStyleProperty, null));
            st.Setters.Add(new Setter(Control.ForegroundProperty, Theme.Brush(this, "Foregroud", Colors.Black)));
            st.Setters.Add(new Setter(FrameworkElement.CursorProperty, System.Windows.Input.Cursors.Hand));
            var tpl = new ControlTemplate(typeof(TabItem));
            var bd = new FrameworkElementFactory(typeof(Border)) { Name = "Bd" };
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
            bd.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            bd.SetValue(Border.BorderBrushProperty, Theme.Brush(this, "NormalBorder", Color.FromRgb(0xE5, 0xE5, 0xE5)));
            bd.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            bd.SetValue(Border.PaddingProperty, new Thickness(16, 3, 16, 3));
            bd.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 4, 0));
            var cpf = new FrameworkElementFactory(typeof(ContentPresenter));
            cpf.SetValue(ContentPresenter.ContentSourceProperty, "Header");
            cpf.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cpf.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            bd.AppendChild(cpf);
            tpl.VisualTree = bd;
            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BackgroundProperty, Theme.Brush(this, "HoverBackground", Color.FromRgb(0xF6, 0xF6, 0xF6)), "Bd"));
            tpl.Triggers.Add(hover);
            var sel = new Trigger { Property = TabItem.IsSelectedProperty, Value = true };
            sel.Setters.Add(new Setter(Border.BackgroundProperty, Theme.Brush(this, "Highlight", Color.FromRgb(0x00, 0x66, 0xC0)), "Bd"));
            sel.Setters.Add(new Setter(Border.BorderBrushProperty, Theme.Brush(this, "Highlight", Color.FromRgb(0x00, 0x66, 0xC0)), "Bd"));
            sel.Setters.Add(new Setter(Control.ForegroundProperty, Brushes.White));
            tpl.Triggers.Add(sel);
            var dis = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            dis.Setters.Add(new Setter(Control.ForegroundProperty, global::DuotabUi.UiKit.WeakForeground));
            tpl.Triggers.Add(dis);
            st.Setters.Add(new Setter(Control.TemplateProperty, tpl));
            return st;
        }

        private Button PickBtnKind(PendingKind kind, string tip)
        {
            var b = new Button { Content = "拾取", Width = 40, Height = 24, Margin = new Thickness(4, 0, 0, 0), FocusVisualStyle = null, ToolTip = tip };
            Theme.Use(this, b, "NormalButtonStyle");
            b.Click += (o, e) => Submit(kind);
            return b;
        }

        /// <summary>圆柱示意（v1.7）：圆心 = 圆心到轴距离；外边缘 = 外接方形边到轴。侧别随标注方向。</summary>
        private void DrawCirclePreview()
        {
            var ax = new SolidColorBrush(Color.FromRgb(255, 80, 80)); ax.Freeze();
            var dim = DimBrush();
            double axX = 130, axY = 68;
            Ln(_preview, axX, 8, axX, 142, ax, 1, true);
            Ln(_preview, 20, axY, 230, axY, ax, 1, true);
            double cx = 142, cy = 78, r = 26;
            var el = new Ellipse { Width = 2 * r, Height = 2 * r, Stroke = Brushes.Yellow, StrokeThickness = 1.2 };
            Canvas.SetLeft(el, cx - r); Canvas.SetTop(el, cy - r); _preview.Children.Add(el);
            int dir = _dir == null ? 0 : Math.Max(0, _dir.SelectedIndex);
            bool top = dir >= 2, right = dir % 2 == 1;
            // 画布 y 向下：“下方” = 大 y
            double fy = top ? cy - r : cy + r, sy = top ? -1 : 1;
            double fx = right ? cx + r : cx - r, sx = right ? 1 : -1;
            if (_cirRound?.IsChecked == true)
            {
                Ln(_preview, cx - 5, cy, cx + 5, cy, Brushes.Yellow, 0.8);
                Ln(_preview, cx, cy - 5, cx, cy + 5, Brushes.Yellow, 0.8);
                HDim(_preview, axX, cx, fy, fy + sy * 14, "120", dim);
                VDim(_preview, Math.Min(axY, cy), Math.Max(axY, cy), fx, fx + sx * 14, "100", dim);
                Txt(_preview, "圆心", 210, 18, Brushes.Gray, 10);
            }
            else
            {
                var box = new Rectangle { Width = 2 * r, Height = 2 * r, Stroke = Brushes.Gray, StrokeThickness = 0.8, StrokeDashArray = new DoubleCollection { 3, 2 } };
                Canvas.SetLeft(box, cx - r); Canvas.SetTop(box, cy - r); _preview.Children.Add(box);
                double x1 = cx - r, x2 = cx + r, y1 = cy - r, y2 = cy + r;
                int sides = (_sides?.SelectedIndex ?? 1) + 1;
                if (sides <= 1)
                {
                    if (right) HDim(_preview, axX, x2, fy, fy + sy * 14, "380", dim); else HDim(_preview, x1, axX, fy, fy + sy * 14, "140", dim);
                    if (top) VDim(_preview, y1, axY, fx, fx + sx * 14, "160", dim); else VDim(_preview, axY, y2, fx, fx + sx * 14, "360", dim);
                }
                else
                {
                    HDim(_preview, x1, axX, fy, fy + sy * 14, "140", dim);
                    HDim(_preview, axX, x2, fy, fy + sy * 14, "380", dim);
                    VDim(_preview, y1, axY, fx, fx + sx * 14, "160", dim);
                    VDim(_preview, axY, y2, fx, fx + sx * 14, "360", dim);
                }
                Txt(_preview, "外边缘", 210, 18, Brushes.Gray, 10);
            }
        }

        private TextBlock Label(string t) => new TextBlock
        {
            Text = t, VerticalAlignment = VerticalAlignment.Center,
            Foreground = Theme.Brush(this, "Foregroud", Colors.Black),
        };

        private TextBox Box(string v)
        {
            var b = new TextBox { Text = v ?? "", Height = 24, VerticalContentAlignment = VerticalAlignment.Center, FocusVisualStyle = null };
            Theme.Use(this, b, "NormalTextBox");
            return b;
        }

        private Button PickBtn(bool axis)
        {
            var b = new Button { Content = "拾取", Width = 40, Height = 24, Margin = new Thickness(4, 0, 0, 0), FocusVisualStyle = null, ToolTip = axis ? "点选轴线追加其图层" : "点选柱子追加其图层" };
            Theme.Use(this, b, "NormalButtonStyle");
            b.Click += (o, e) => Submit(axis ? PendingKind.PickAxisLayer : PendingKind.PickColumnLayer);
            return b;
        }

        private Grid Row(string label, FrameworkElement main, FrameworkElement tail = null)
        {
            var g = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(Label(label));
            Grid.SetColumn(main, 1); g.Children.Add(main);
            if (tail != null) { Grid.SetColumn(tail, 2); g.Children.Add(tail); }
            return g;
        }

        private static string Num(double v) =>
            Math.Abs(v - Math.Round(v)) < 1e-12 ? ((long)Math.Round(v)).ToString(CultureInfo.InvariantCulture) : v.ToString("G12", CultureInfo.InvariantCulture);

        private static double Parse(string t, double def) =>
            double.TryParse((t ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : def;

        private const string LsPrefix = "[LayerState] ";

        private static string LayerOf(string t)
        {
            t = (t ?? "").Trim();
            if (t.StartsWith(LsPrefix)) t = t.Substring(LsPrefix.Length).Trim();
            return t;
        }

        private ComboBox BuildLayerCombo(List<string> cur, List<string> ls)
        {
            var set = new HashSet<string>(cur, StringComparer.OrdinalIgnoreCase);
            _allLayers = new List<string>();
            // LayerState 中的标注类图层优先（引擎已按 DIM/标注/尺寸 排在前），再当前图层
            foreach (var n in ls) _allLayers.Add(LsPrefix + n);
            _allLayers.AddRange(cur);
            var cb = new ComboBox { Height = 24, IsEditable = true, IsTextSearchEnabled = false, StaysOpenOnEdit = true };
            Theme.Use(this, cb, "ComboBoxStyle1");
            foreach (var n in _allLayers) cb.Items.Add(n);
            cb.Text = _s.DimLayer ?? "";
            cb.Loaded += (o, e) =>
            {
                try
                {
                    if (cb.Template?.FindName("PART_EditableTextBox", cb) is TextBox tb)
                        tb.TextChanged += (o2, e2) => FilterLayers(cb, tb);
                }
                catch (Exception ex) { Trace.Log("LayerCombo Loaded", ex); }
            };
            return cb;
        }

        private bool _filtering;
        private void FilterLayers(ComboBox cb, TextBox tb)
        {
            if (_filtering) return;
            _filtering = true;
            try
            {
                string q = tb.Text ?? "";
                int caret = tb.CaretIndex;
                var hits = string.IsNullOrWhiteSpace(q) ? _allLayers
                    : _allLayers.Where(n => n.IndexOf(q.Trim(), StringComparison.OrdinalIgnoreCase) >= 0).ToList();
                cb.Items.Clear();
                foreach (var n in hits) cb.Items.Add(n);
                cb.SelectedIndex = -1;
                tb.Text = q; tb.CaretIndex = Math.Min(caret, q.Length);
                if (tb.IsKeyboardFocusWithin && hits.Count > 0) cb.IsDropDownOpen = true;
            }
            catch (Exception ex) { Trace.Log("FilterLayers", ex); }
            finally { _filtering = false; }
        }

        private static readonly Brush DimPreviewBrush = Freeze(Color.FromRgb(0, 255, 0));
        private static Brush Freeze(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
        private Brush DimBrush() => DimPreviewBrush;

        // ---------------- 预览 ----------------
        private static void Ln(Canvas c, double x1, double y1, double x2, double y2, Brush b, double th = 1, bool dash = false)
        {
            var l = new Line { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, Stroke = b, StrokeThickness = th };
            if (dash) l.StrokeDashArray = new DoubleCollection { 6, 2, 1, 2 };
            c.Children.Add(l);
        }

        private static void Txt(Canvas c, string s, double x, double y, Brush b, double size, bool vertical = false)
        {
            var t = new TextBlock { Text = s, Foreground = b, FontSize = size };
            t.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double w = t.DesiredSize.Width, h = t.DesiredSize.Height;
            if (vertical)
            {
                t.RenderTransform = new RotateTransform(-90);
                Canvas.SetLeft(t, x - h); Canvas.SetTop(t, y + w / 2);
            }
            else { Canvas.SetLeft(t, x - w / 2); Canvas.SetTop(t, y - h); }
            c.Children.Add(t);
        }

        /// <summary>水平尺寸（y = 尺寸线）。</summary>
        private static void HDim(Canvas c, double x1, double x2, double yBase, double y, string text, Brush b)
        {
            Ln(c, x1, yBase, x1, y + (y > yBase ? 2 : -2), b, 0.8);
            Ln(c, x2, yBase, x2, y + (y > yBase ? 2 : -2), b, 0.8);
            Ln(c, x1 - 2, y, x2 + 2, y, b, 0.8);
            Ln(c, x1 - 2, y + 2, x1 + 2, y - 2, b, 1);
            Ln(c, x2 - 2, y + 2, x2 + 2, y - 2, b, 1);
            Txt(c, text, (x1 + x2) / 2, y - 1, b, 9);
        }

        private static void VDim(Canvas c, double y1, double y2, double xBase, double x, string text, Brush b)
        {
            Ln(c, xBase, y1, x + (x > xBase ? 2 : -2), y1, b, 0.8);
            Ln(c, xBase, y2, x + (x > xBase ? 2 : -2), y2, b, 0.8);
            Ln(c, x, y1 - 2, x, y2 + 2, b, 0.8);
            Ln(c, x - 2, y1 + 2, x + 2, y1 - 2, b, 1);
            Ln(c, x - 2, y2 + 2, x + 2, y2 - 2, b, 1);
            Txt(c, text, x - 1, (y1 + y2) / 2, b, 9, true);
        }

        private void DrawPreview()
        {
            if (_preview == null || _sides == null) return;
            try
            {
                _preview.Children.Clear();
                if (_tabs != null && _tabs.SelectedIndex == 1) { DrawCirclePreview(); return; }
                var ax = new SolidColorBrush(Color.FromRgb(255, 80, 80)); ax.Freeze();
                var colB = Brushes.Yellow;
                var dim = DimBrush();
                // 轴线（偏心）
                double axX = 130, axY = 68;
                Ln(_preview, axX, 8, axX, 142, ax, 1, true);
                Ln(_preview, 20, axY, 230, axY, ax, 1, true);
                // 柱：x 100..160（轴左 30、右 30 → 偏心表达用 100..170），y 50..95
                double x1 = 104, x2 = 160, y1 = 50, y2 = 95;
                var r = new Rectangle { Width = x2 - x1, Height = y2 - y1, Stroke = colB, StrokeThickness = 1.2 };
                Canvas.SetLeft(r, x1); Canvas.SetTop(r, y1); _preview.Children.Add(r);

                int sides = _sides.SelectedIndex + 1;
                int dir = (_dir == null || _modeOuter?.IsChecked == true) ? 0 : Math.Max(0, _dir.SelectedIndex);
                bool top = dir >= 2, right = dir % 2 == 1;
                // 画布 y 向下：柱“下方”= y2 侧，“上方”= y1 侧
                double fy = top ? y1 : y2, sy = top ? -1 : 1, by = fy + sy * 14;
                double fx = right ? x2 : x1, sx = right ? 1 : -1, bx = fx + sx * 14;
                if (sides <= 1)
                {
                    if (right) HDim(_preview, axX, x2, fy, by, "250", dim); else HDim(_preview, x1, axX, fy, by, "200", dim);
                    if (top) VDim(_preview, y1, axY, fx, bx, "200", dim); else VDim(_preview, axY, y2, fx, bx, "250", dim);
                }
                else
                {
                    HDim(_preview, x1, axX, fy, by, "200", dim);
                    HDim(_preview, axX, x2, fy, by, "250", dim);
                    VDim(_preview, y1, axY, fx, bx, "200", dim);
                    VDim(_preview, axY, y2, fx, bx, "250", dim);
                }
                if (sides >= 3) HDim(_preview, x1, x2, fy, by + sy * 16, "450", dim);
                if (sides >= 4) VDim(_preview, y1, y2, fx, bx + sx * 16, "450", dim);
                Txt(_preview, sides <= 1 ? "一边" : sides == 2 ? "两边" : sides == 3 ? "三边" : "全标", 210, 18, Brushes.Gray, 10);
            }
            catch (Exception ex) { Trace.Log("DrawPreview", ex); }
        }

        // ---------------- 收集 / 提交 ----------------
        private ColumnDimSettings Collect()
        {
            _s.DimStyle = _style.SelectedItem as string ?? "";
            _s.DimLayer = LayerOf(_dimLayer.Text);
            if (_avoidAvailable) _s.AutoAvoid = _avoid.IsChecked == true;
            _s.ColumnLayers = (_colLayers.Text ?? "").Trim();
            _s.AxisLayers = (_axLayers.Text ?? "").Trim();
            _s.Mode = _modeOuter.IsChecked == true ? 1 : 0;
            _s.SkipCentered = _skip.IsChecked == true;
            _s.Sides = _sides.SelectedIndex + 1;
            _s.Dir = Math.Max(0, _dir.SelectedIndex);
            _s.CircleLayers = (_cirLayers.Text ?? "").Trim();
            _s.CircleMode = _cirEdge.IsChecked == true ? 1 : 0;

            return _s;
        }

        private void Submit(PendingKind kind)
        {
            try
            {
                var s = Collect().Clone();
                if (kind == PendingKind.Run) Close();
                ColumnDimClass.Request(kind, s, kind == PendingKind.Run ? null : this);
            }
            catch (Exception ex) { Trace.Log("Submit", ex); }
        }

        /// <summary>命令回调拾取图层后回写（经 Dispatcher）。</summary>
        internal void AppendLayer(int target, string layer)
        {
            var box = target == 1 ? _axLayers : target == 2 ? _cirLayers : _colLayers;
            var parts = (box.Text ?? "").Split(new[] { ',', '，' }, StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim()).ToList();
            if (!parts.Any(p => p.Equals(layer, StringComparison.OrdinalIgnoreCase))) parts.Add(layer);
            box.Text = string.Join(",", parts);
            Collect();
            _s.Save(ColumnDimClass.SettingsPath);
            Activate();
        }
    }

    /// <summary>扩展图标：柱方框 + 尺寸线。</summary>
    internal static class IconFactory
    {
        private static ImageSource _icon;
        public static ImageSource Create()
        {
            if (_icon != null) return _icon;
            try
            {
                var g = new DrawingGroup();
                var pen = new Pen(new SolidColorBrush(Color.FromRgb(0x00, 0x63, 0xB1)), 1.5); pen.Freeze();
                var pen2 = new Pen(new SolidColorBrush(Color.FromRgb(0x16, 0xA0, 0x50)), 1.2); pen2.Freeze();
                g.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 16, 16))));
                g.Children.Add(new GeometryDrawing(null, pen, new RectangleGeometry(new Rect(5, 2, 8, 8))));
                g.Children.Add(new GeometryDrawing(null, pen2, Geometry.Parse("M5,11 L5,15 M13,11 L13,15 M4,13.5 L14,13.5 M2,2 L2,10 M1,2 L4,2 M1,10 L4,10")));
                g.Freeze();
                var img = new DrawingImage(g); img.Freeze();
                _icon = img;
            }
            catch { }
            return _icon;
        }
    }
}
