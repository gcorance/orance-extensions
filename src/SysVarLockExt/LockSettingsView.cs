// ============================================================================
//  SysVarLockExt —— 设置页（唯一修改入口）
//  · 变量表：变量名 / 当前值 / 锁定值 / 锁定开关 / 删除；底部可添加任意变量
//  · UNDO 编组守护开关
//  · 「保存并应用」→ 写 settings.json，Idle 时立即写入锁定值
// ============================================================================

using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace SysVarLockExt
{
    internal static class UiTheme
    {
        private static readonly string[] HostDicts =
        {
            "FontDictonary", "VarDictionary", "TextBlockDictionary", "CheckBoxDictionary",
            "TextboxDictionary", "ButtonDictionary", "PathDictionary", "ComboBoxDictionary",
            "ComboBoxItemDictionary", "ScrollViewDictionary", "RadioButtonDictionary", "ContextMenu",
        };

        public static void MergeHost(FrameworkElement host)
        {
            foreach (var d in HostDicts)
            {
                try
                {
                    host.Resources.MergedDictionaries.Add(new ResourceDictionary
                    {
                        Source = new Uri("/AutoCAD Duotab;component/ResourceDictionary/" + d + ".xaml", UriKind.Relative),
                    });
                }
                catch (Exception ex) { Trace.Log("MergeHost " + d, ex); }
            }
        }

        public static Style TryStyle(FrameworkElement host, string key)
        {
            try { return host.TryFindResource(key) as Style; } catch { return null; }
        }

        public static Brush TryBrush(FrameworkElement host, string key, Color fallback)
        {
            try { if (host.TryFindResource(key) is Brush b) return b; } catch { }
            return new SolidColorBrush(fallback);
        }

        public static Brush Accent()
        {
            try
            {
                var vm = Duotab.ViewModel.DocumentViewModel.Instance;
                if (vm?.ActiveColor != null) return vm.ActiveColor;
            }
            catch { }
            return new SolidColorBrush(Color.FromRgb(0x00, 0x63, 0xB1));
        }

        /// <summary>菜单同款开关：SlideToggle + 0.875 缩放 + 强调色。</summary>
        public static CheckBox Toggle(FrameworkElement host, bool on)
        {
            var cb = new CheckBox
            {
                IsChecked = on,
                FocusVisualStyle = null,
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center,
                LayoutTransform = new ScaleTransform(0.875, 0.875),
            };
            var st = TryStyle(host, "SlideToggle");
            if (st != null) cb.Style = st;
            cb.BorderBrush = Accent();
            return cb;
        }
    }

    public class LockSettingsView : UserControl
    {
        private readonly SysVarLockClass _ext;
        private LockSettings _settings;
        private StackPanel _rows;
        private TextBlock _feedback;
        private CheckBox _undoToggle;
        private readonly List<Row> _rowList = new List<Row>();

        private static readonly Brush SubFg = new SolidColorBrush(Color.FromRgb(128, 128, 128));
        private static readonly Brush OkFg = new SolidColorBrush(Color.FromRgb(46, 125, 50));
        private static readonly Brush ErrFg = new SolidColorBrush(Color.FromRgb(205, 92, 92));

        private class Row
        {
            public Grid Grid;
            public TextBox Name;
            public TextBlock Current;
            public TextBox Value;
            public CheckBox Locked;
        }

        public LockSettingsView(SysVarLockClass ext)
        {
            _ext = ext;
            try { _settings = _ext?.GetSettings() ?? LockSettings.Load(LockSettings.DefaultPath); }
            catch { _settings = LockSettings.CreateDefault(); }
            Dispatcher.UnhandledException += (s, e) => { Trace.Log("设置页未处理异常", e.Exception); e.Handled = true; };
            try { Content = Build(); }
            catch (Exception ex) { Trace.Log("Build 设置页失败", ex); Content = new TextBlock { Text = "设置页加载失败：" + ex.Message }; }
        }

        private FrameworkElement Build()
        {
            UiTheme.MergeHost(this);
            var root = new DockPanel { LastChildFill = true };

            // ---- top：保存按钮 + UNDO 守护开关 ----
            var top = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            var save = new Button { Content = "保存并应用", Width = 96, Height = 28 };
            var solid = UiTheme.TryStyle(this, "SolidFillButton");
            if (solid != null) save.Style = solid;
            save.Background = UiTheme.TryBrush(this, "Blue", Color.FromRgb(0x00, 0x63, 0xB1));
            save.Foreground = Brushes.White;
            save.Click += (s, e) => Save();
            top.Children.Add(save);
            top.Children.Add(new TextBlock { Text = "UNDO 编组守护", Margin = new Thickness(20, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
            _undoToggle = UiTheme.Toggle(this, _settings.UndoGuard);
            _undoToggle.ToolTip = "每个命令结束后检查 UNDOCTL，自动关闭残留的 UNDO 编组并提示来源命令";
            top.Children.Add(_undoToggle);
            DockPanel.SetDock(top, Dock.Top);
            root.Children.Add(top);

            // ---- bottom：添加行 + 反馈 ----
            var bottom = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
            var addLine = new StackPanel { Orientation = Orientation.Horizontal };
            var newName = NewBox(140);
            newName.ToolTip = "输入系统变量名，如 FILEDIA";
            var add = new Button { Content = "添加变量", MinWidth = 72, Height = 26, Margin = new Thickness(6, 0, 0, 0) };
            var normal = UiTheme.TryStyle(this, "NormalButtonStyle");
            if (normal != null) add.Style = normal;
            add.Click += (s, e) => AddVar(newName);
            newName.KeyDown += (s, e) => { if (e.Key == Key.Enter) AddVar(newName); };
            addLine.Children.Add(newName);
            addLine.Children.Add(add);
            bottom.Children.Add(addLine);
            _feedback = new TextBlock { Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap, Foreground = SubFg };
            bottom.Children.Add(_feedback);
            DockPanel.SetDock(bottom, Dock.Bottom);
            root.Children.Add(bottom);

            // ---- scroll：表头 + 变量行 ----
            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            var panel = new StackPanel();
            panel.Children.Add(MakeGrid(Label("变量名"), Label("当前值"), Label("锁定值"), Label("锁定"), Label("")));
            _rows = new StackPanel();
            panel.Children.Add(_rows);
            foreach (var it in _settings.Items) AddRow(it);
            scroll.Content = panel;
            root.Children.Add(scroll);
            return root;
        }

        private static TextBlock Label(string t) => new TextBlock { Text = t, Foreground = SubFg, VerticalAlignment = VerticalAlignment.Center };

        private static Grid MakeGrid(params UIElement[] cells)
        {
            var g = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            foreach (var w in new[] { 130.0, 90, 110, 50, 60 })
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w) });
            for (int i = 0; i < cells.Length; i++)
            {
                Grid.SetColumn(cells[i], i);
                if (cells[i] is FrameworkElement fe) fe.Margin = new Thickness(0, 0, 6, 0);
                g.Children.Add(cells[i]);
            }
            return g;
        }

        private TextBox NewBox(double w)
        {
            var b = new TextBox { Width = w, Height = 26, VerticalContentAlignment = VerticalAlignment.Center };
            var st = UiTheme.TryStyle(this, "NormalTextBox");
            if (st != null) b.Style = st;
            return b;
        }

        private void AddRow(LockItem it)
        {
            var r = new Row
            {
                Name = NewBox(124),
                Current = new TextBlock { Foreground = SubFg, VerticalAlignment = VerticalAlignment.Center },
                Value = NewBox(104),
                Locked = UiTheme.Toggle(this, it.Locked),
            };
            r.Name.Text = it.Name;
            r.Name.IsReadOnly = true;
            r.Value.Text = it.Value;
            string cur = LockEngine.CurrentText(it.Name);
            r.Current.Text = cur ?? "(无此变量)";
            var del = new Button { Content = "删除", Height = 24, MinWidth = 48 };
            var normal = UiTheme.TryStyle(this, "NormalButtonStyle");
            if (normal != null) del.Style = normal;
            del.Click += (s, e) => { _rows.Children.Remove(r.Grid); _rowList.Remove(r); Feedback("已删除 " + r.Name.Text + "（保存后生效）", SubFg); };
            r.Grid = MakeGrid(r.Name, r.Current, r.Value, r.Locked, del);
            _rowList.Add(r);
            _rows.Children.Add(r.Grid);
        }

        private void AddVar(TextBox box)
        {
            try
            {
                string name = (box.Text ?? "").Trim().ToUpperInvariant();
                if (name.Length == 0) return;
                if (_rowList.Any(r => string.Equals(r.Name.Text, name, StringComparison.OrdinalIgnoreCase)))
                { Feedback(name + " 已在列表中", ErrFg); return; }
                string cur = LockEngine.CurrentText(name);
                if (cur == null) { Feedback("找不到系统变量 " + name, ErrFg); return; }
                AddRow(new LockItem { Name = name, Value = cur, Locked = true });
                box.Text = "";
                Feedback($"已添加 {name}（锁定值默认取当前值 {cur}，保存后生效）", OkFg);
            }
            catch (Exception ex) { Trace.Log("AddVar 异常", ex); Feedback("添加失败：" + ex.Message, ErrFg); }
        }

        private void Save()
        {
            try
            {
                var s = new LockSettings { UndoGuard = _undoToggle.IsChecked == true };
                foreach (var r in _rowList)
                {
                    string name = r.Name.Text.Trim(), val = (r.Value.Text ?? "").Trim();
                    object cur = null;
                    try { cur = Autodesk.AutoCAD.ApplicationServices.Application.GetSystemVariable(name); } catch { }
                    if (cur != null && !LockEngine.TryConvert(val, cur, out _))
                    { Feedback($"{name} 的锁定值“{val}”格式不对（类型 {cur.GetType().Name}）", ErrFg); return; }
                    s.Items.Add(new LockItem { Name = name, Value = val, Locked = r.Locked.IsChecked == true });
                }
                _ext?.ApplySettings(s);
                if (_ext == null) { LockEngine.Settings = s; s.Save(LockSettings.DefaultPath); LockEngine.RequestReapply(); }
                _settings = s;
                Feedback($"已保存：{s.Items.Count(i => i.Locked)} 个变量锁定中，切回绘图区即应用。", OkFg);
            }
            catch (Exception ex) { Trace.Log("Save 异常", ex); Feedback("保存失败：" + ex.Message, ErrFg); }
        }

        private void Feedback(string msg, Brush b) { _feedback.Text = msg; _feedback.Foreground = b; }
    }
}
