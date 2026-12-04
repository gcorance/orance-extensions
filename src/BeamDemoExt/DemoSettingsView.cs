// ============================================================================
//  BeamDemoExt —— 插件设置页
//
//  · 全局参数：梁宽 / 比例 S / 梁编号 / 编号显示 / 单双线
//  · 延伸梁线：边界图层（可拾取图元追加）/ 单端最大变化量
//  · 快捷命令：8 种梁（LL1~LL4 / LH1~LH4）+ 工具命令（BDDM/BDDW/BDDNUM/BDDX）
//  · 「保存并应用」→ 写 settings.json + 立即重注册全部快捷命令
// ============================================================================

using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;

namespace BeamDemoExt
{
    public class DemoSettingsView : UserControl
    {
        private readonly BeamDemoClass _ext;
        private DemoSettings _settings;

        private readonly List<TextBox> _typeAliasBoxes = new List<TextBox>();
        private readonly List<TextBox> _cmdAliasBoxes = new List<TextBox>();
        private ComboBox _widthBox;
        private ComboBox _scaleBox;
        private TextBox _numBox;
        private System.Windows.Controls.CheckBox _showNumBox;
        private System.Windows.Controls.CheckBox _singleBox;
        private TextBox _layersBox;
        private TextBox _maxExtBox;
        private TextBlock _feedback;

        private static readonly double[] WidthPresets = { 125, 150, 200, 250, 300, 350, 400 };
        private static readonly double[] ScalePresets = { 50, 100, 150, 200, 250, 300, 500 };

        // 颜色令牌：从合并后的主题字典取（§10），取不到回退同色板
        private Brush Fg;
        private Brush SubFg;
        private Brush OkFg;
        private Brush ErrFg;

        public DemoSettingsView(BeamDemoClass ext)
        {
            _ext = ext;
            try { _settings = _ext.GetSettings(); }
            catch { _settings = new DemoSettings(); }
            Content = Build();
            // 全局单双线变化（插件页开关/其他入口）→ 刷新本页开关
            DemoSync.SingleModeChanged += OnSingleModeChanged;
            Unloaded += (s, e) => DemoSync.SingleModeChanged -= OnSingleModeChanged;
        }

        private void OnSingleModeChanged(bool on)
        {
            try { if (_singleBox != null && _singleBox.IsChecked != on) _singleBox.IsChecked = on; }
            catch (Exception ex) { Trace.Log("设置页同步单双线", ex); }
        }

        private FrameworkElement Build()
        {
            // B 打底（自包含 ExtensionTheme.xaml）+ A 增强（宿主字典）
            DemoUiTheme.MergeTheme(this);
            Fg = DemoUiTheme.Token(this, "Foregroud", Color.FromRgb(30, 30, 30));
            SubFg = DemoUiTheme.Token(this, "SubForegroud", Color.FromRgb(128, 128, 128));
            OkFg = DemoUiTheme.Token(this, "Green", Color.FromRgb(46, 125, 50));
            ErrFg = DemoUiTheme.Token(this, "Red", Color.FromRgb(205, 92, 92));

            var root = new DockPanel { LastChildFill = true };

            // ---------- 顶栏：保存按钮 ----------
            var header = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            var save = new Button
            {
                Content = "保存并应用",
                Height = 28,
                HorizontalAlignment = HorizontalAlignment.Left,
                Cursor = System.Windows.Input.Cursors.Hand,
            };
            var primary = DemoUiTheme.TryStyle(this, "DuotabPrimaryButton");
            if (primary != null) save.Style = primary;
            else ApplyFallbackPrimary(save);
            save.Click += (s, e) => Save();
            header.Children.Add(save);
            DockPanel.SetDock(header, Dock.Top);
            root.Children.Add(header);

            // ---------- 滚动内容 ----------
            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            };
            var panel = new StackPanel();

            panel.Children.Add(SectionTitle("全局参数", _singleBox = MakeToggle(_settings.SingleMode,
                on => DemoSync.SetSingleMode(_ext, on))));   // 单线模式开关在节标题右侧
            panel.Children.Add(GlobalBlock());

            panel.Children.Add(SectionTitle("延伸梁线", null));
            panel.Children.Add(ExtendBlock());

            panel.Children.Add(SectionTitle("画梁快捷命令", null));
            panel.Children.Add(TypeBlock());

            panel.Children.Add(SectionTitle("工具命令", null));
            panel.Children.Add(CommandBlock());

            _feedback = new TextBlock
            {
                Margin = new Thickness(0, 10, 0, 0),
                TextWrapping = TextWrapping.Wrap,
                Foreground = SubFg,
            };
            panel.Children.Add(_feedback);

            scroll.Content = panel;
            root.Children.Add(scroll);
            return root;
        }

        /// <summary>节标题行：标题 + 可选尾随控件（如单线模式开关）。</summary>
        private UIElement SectionTitle(string title, FrameworkElement trailing)
        {
            var p = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 2, 0, 8),
            };
            p.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = Fg,
                VerticalAlignment = VerticalAlignment.Center,
            });
            if (trailing != null)
            {
                trailing.VerticalAlignment = VerticalAlignment.Center;
                trailing.Margin = new Thickness(12, 0, 0, 0);
                trailing.ToolTip = title.Contains("全局") ? "单线模式（开 = 单线，关 = 双线）" : null;
                p.Children.Add(trailing);
            }
            return p;
        }

        /// <summary>主题包缺失时的主按钮回退（蓝底白字 r5）。</summary>
        private static void ApplyFallbackPrimary(Button b)
        {
            b.Background = DemoUiTheme.Accent;
            b.Foreground = System.Windows.Media.Brushes.White;
            b.BorderBrush = DemoUiTheme.Accent;
            b.BorderThickness = new Thickness(1);
            b.MinWidth = 75;
            b.Padding = new Thickness(12, 0, 12, 0);
        }

        /// <summary>主题包缺失时的次按钮回退（白底描边 r5）。</summary>
        private static void ApplyFallbackSecondary(Button b)
        {
            b.Background = System.Windows.Media.Brushes.White;
            b.Foreground = DemoUiTheme.Token(null, "Foregroud", Color.FromRgb(0, 0, 0));
            b.BorderBrush = DemoUiTheme.Token(null, "NormalBorder", Color.FromRgb(0xE5, 0xE5, 0xE5));
            b.BorderThickness = new Thickness(1);
            b.MinWidth = 75;
            b.Padding = new Thickness(12, 0, 12, 0);
        }

        /// <summary>菜单同款开关（回退同规格自绘）。</summary>
        private System.Windows.Controls.CheckBox MakeToggle(bool isOn, Action<bool> onToggle = null)
        {
            var t = DemoUiTheme.CreateToggle(this, isOn, onToggle);
            t.VerticalAlignment = VerticalAlignment.Center;
            return (System.Windows.Controls.CheckBox)t;
        }

        /// <summary>一行：标签（定宽 110）+ 定宽控件。</summary>
        private Grid FormRow(string label, FrameworkElement control, double topMargin)
        {
            return WideFormRow(label, control, 120, topMargin);
        }

        private TextBox NewBox()
        {
            var b = new TextBox { Height = 28, VerticalContentAlignment = VerticalAlignment.Center };
            var st = DemoUiTheme.TryStyle(this, "DuotabTextBox") ?? DemoUiTheme.TryStyle(this, "NormalTextBox");
            if (st != null) b.Style = st;
            return b;
        }

        /// <summary>可输入下拉框（预设 + 手输，对齐 SteelBeamExt 的梁宽选项）。</summary>
        private ComboBox NewCombo(double[] presets)
        {
            var cb = new ComboBox
            {
                Height = 28,
                IsEditable = true,
                VerticalContentAlignment = VerticalAlignment.Center,
            };
            var st = DemoUiTheme.TryStyle(this, "ComboBoxStyle1");
            if (st != null) cb.Style = st;
            foreach (double p in presets) cb.Items.Add(p.ToString("0.##"));
            return cb;
        }

        private UIElement GlobalBlock()
        {
            var g = new StackPanel();
            _widthBox = NewCombo(WidthPresets);
            _widthBox.Width = 120;
            g.Children.Add(FormRow("梁宽", _widthBox, 0));
            _scaleBox = NewCombo(ScalePresets);
            _scaleBox.Width = 120;
            g.Children.Add(FormRow("比例系数 S", _scaleBox, 8));

            // 梁编号行：输入框 + 显示梁编号开关（右侧，无标签）
            var row = new Grid { Margin = new Thickness(0, 8, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var lbl = new TextBlock
            {
                Text = "梁编号",
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 12,
                Foreground = SubFg,
            };
            Grid.SetColumn(lbl, 0);
            row.Children.Add(lbl);
            _numBox = NewBox();
            _numBox.Text = _settings.NumberText ?? "GL1";
            Grid.SetColumn(_numBox, 1);
            row.Children.Add(_numBox);
            _showNumBox = MakeToggle(_settings.ShowNumber);
            _showNumBox.Margin = new Thickness(10, 0, 0, 0);
            _showNumBox.ToolTip = "显示梁编号";
            Grid.SetColumn(_showNumBox, 2);
            row.Children.Add(_showNumBox);
            g.Children.Add(row);
            return g;
        }

        /// <summary>宽输入行（图层名很长）。</summary>
        private Grid WideFormRow(string label, FrameworkElement control, double controlWidth, double topMargin)
        {
            var g = new Grid { Margin = new Thickness(0, topMargin, 0, 0) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(controlWidth) });

            var lbl = new TextBlock
            {
                Text = label,
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 12,
                Foreground = SubFg,
            };
            Grid.SetColumn(lbl, 0);
            g.Children.Add(lbl);
            control.Width = controlWidth;
            control.HorizontalAlignment = HorizontalAlignment.Left;
            Grid.SetColumn(control, 1);
            g.Children.Add(control);
            return g;
        }

        private UIElement ExtendBlock()
        {
            var g = new StackPanel();

            // 边界图层 + 拾取按钮
            var row = new Grid { Margin = new Thickness(0, 0, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var lbl = new TextBlock
            {
                Text = "边界图层",
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 12,
                Foreground = SubFg,
            };
            Grid.SetColumn(lbl, 0);
            row.Children.Add(lbl);
            _layersBox = NewBox();
            _layersBox.Text = _settings.BoundaryLayers ?? "";
            Grid.SetColumn(_layersBox, 1);
            row.Children.Add(_layersBox);
            var pick = new Button
            {
                Content = "拾取",
                Height = 28,
                Margin = new Thickness(6, 0, 0, 0),
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = "在图中点选图元，把它的图层加入边界图层",
            };
            var pickSt = DemoUiTheme.TryStyle(this, "DuotabSecondaryButton") ?? DemoUiTheme.TryStyle(this, "NormalButtonStyle");
            if (pickSt != null) pick.Style = pickSt;
            else ApplyFallbackSecondary(pick);
            pick.Click += (s, e) => PickBoundaryLayer();
            Grid.SetColumn(pick, 2);
            row.Children.Add(pick);
            g.Children.Add(row);

            _maxExtBox = NewBox();
            _maxExtBox.Text = _settings.MaxExtendLen.ToString("0.##");
            g.Children.Add(WideFormRow("单端最大变化量", _maxExtBox, 120, 8));
            return g;
        }

        /// <summary>在图中拾取一个图元，把它的图层追加进边界图层（隐藏本窗口期间拾取，完毕恢复）。</summary>
        private void PickBoundaryLayer()
        {
            var doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            var ed = doc.Editor;
            var host = Window.GetWindow(this);
            try { if (host != null) host.Hide(); } catch { }
            string layer = null;
            try
            {
                var per = ed.GetEntity("\n选择参考图元（将其图层加入边界图层）: ");
                if (per.Status == PromptStatus.OK)
                {
                    using (var tr = doc.TransactionManager.StartTransaction())
                    {
                        var ent = (Entity)tr.GetObject(per.ObjectId, OpenMode.ForRead);
                        var lt = (LayerTable)tr.GetObject(doc.Database.LayerTableId, OpenMode.ForRead);
                        var ltr = (LayerTableRecord)tr.GetObject(ent.LayerId, OpenMode.ForRead);
                        layer = ltr.Name;
                        tr.Commit();
                    }
                }
            }
            catch (Exception ex) { Trace.Log("拾取边界图层", ex); }
            finally
            {
                try { if (host != null) { host.Show(); host.Activate(); } } catch { }
            }
            if (string.IsNullOrEmpty(layer)) return;

            var items = (_layersBox.Text ?? "")
                .Split(new[] { ',', '，', ';', '；' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
            if (!items.Contains(layer, StringComparer.OrdinalIgnoreCase)) items.Add(layer);
            _layersBox.Text = string.Join(",", items);
            _feedback.Foreground = OkFg;
            _feedback.Text = "已添加图层：" + layer + "（记得点「保存并应用」）";
        }

        private UIElement TypeBlock()
        {
            var rows = new StackPanel();
            _typeAliasBoxes.Clear();
            for (int i = 0; i < _settings.Types.Count; i++)
            {
                var t = _settings.Types[i];
                if (t == null) continue;
                var row = new Grid { Margin = new Thickness(0, i == 0 ? 2 : 8, 0, 0) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });

                var name = new TextBlock
                {
                    Text = t.Name,
                    VerticalAlignment = VerticalAlignment.Center,
                    FontSize = 12,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Foreground = SubFg,
                };
                Grid.SetColumn(name, 0);
                row.Children.Add(name);

                var alias = NewBox();
                alias.Text = t.Alias;
                string captured = t.Alias;
                alias.LostFocus += (s, e) => { if (alias.Text != captured) t.Alias = alias.Text; };
                _typeAliasBoxes.Add(alias);
                Grid.SetColumn(alias, 1);
                row.Children.Add(alias);

                rows.Children.Add(row);
            }
            return rows;
        }

        private UIElement CommandBlock()
        {
            var rows = new StackPanel();
            _cmdAliasBoxes.Clear();
            for (int i = 0; i < _settings.Commands.Count; i++)
            {
                var c = _settings.Commands[i];
                if (c == null) continue;
                var row = new Grid { Margin = new Thickness(0, i == 0 ? 2 : 8, 0, 0) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });

                var name = new TextBlock
                {
                    Text = c.Name,
                    VerticalAlignment = VerticalAlignment.Center,
                    FontSize = 12,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Foreground = SubFg,
                };
                Grid.SetColumn(name, 0);
                row.Children.Add(name);

                var alias = NewBox();
                alias.Text = c.Alias;
                string captured = c.Alias;
                alias.LostFocus += (s, e) => { if (alias.Text != captured) c.Alias = alias.Text; };
                _cmdAliasBoxes.Add(alias);
                Grid.SetColumn(alias, 1);
                row.Children.Add(alias);

                rows.Children.Add(row);
            }
            return rows;
        }

        private void RefreshFromSettings()
        {
            _widthBox.Text = _settings.BeamWidth.ToString("0.##");
            _scaleBox.Text = _settings.Scale.ToString("0.##");
            _numBox.Text = _settings.NumberText ?? "GL1";
            _showNumBox.IsChecked = _settings.ShowNumber;
            if (_singleBox != null) _singleBox.IsChecked = _settings.SingleMode;
            _layersBox.Text = _settings.BoundaryLayers ?? "";
            _maxExtBox.Text = _settings.MaxExtendLen.ToString("0.##");
            for (int i = 0; i < _settings.Types.Count && i < _typeAliasBoxes.Count; i++)
                _typeAliasBoxes[i].Text = _settings.Types[i].Alias;
            for (int i = 0; i < _settings.Commands.Count && i < _cmdAliasBoxes.Count; i++)
                _cmdAliasBoxes[i].Text = _settings.Commands[i].Alias;
        }

        private void Save()
        {
            try
            {
                double w, sc, mx;
                if (!double.TryParse((_widthBox.Text ?? "").Trim(), out w) || w <= 0) w = 200;
                if (!double.TryParse((_scaleBox.Text ?? "").Trim(), out sc) || sc <= 0) sc = 100;
                if (!double.TryParse((_maxExtBox.Text ?? "").Trim(), out mx) || mx <= 0) mx = 500;
                _settings.BeamWidth = w;
                _settings.Scale = sc;
                _settings.NumberText = (_numBox.Text ?? "").Trim();
                if (_settings.NumberText.Length == 0) _settings.NumberText = "GL1";
                _settings.ShowNumber = _showNumBox != null && _showNumBox.IsChecked == true;
                if (_singleBox != null) _settings.SingleMode = _singleBox.IsChecked == true;
                _settings.MaxExtendLen = mx;
                _settings.BoundaryLayers = (_layersBox.Text ?? "").Trim();
                if (_settings.BoundaryLayers.Length == 0)
                    _settings.BoundaryLayers = "S-通用-钢主梁-实线,S-通用-钢次梁-实线";

                _ext.ApplySettings(_settings);
                RefreshFromSettings();
                DemoSync.NotifyApplied(_settings.SingleMode);   // 插件页开关同步刷新

                _feedback.Foreground = OkFg;
                _feedback.Text = "✔ 已保存并生效。当前快捷命令：" + DemoCommandRegistry.AliasesText();
            }
            catch (Exception ex)
            {
                _feedback.Foreground = ErrFg;
                _feedback.Text = "✘ 保存失败：" + ex.Message;
                Trace.Log("DemoSettingsView.Save", ex);
            }
        }
    }
}
