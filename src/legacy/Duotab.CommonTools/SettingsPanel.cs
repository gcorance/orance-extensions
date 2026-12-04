using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Duotab.CommonTools
{
    /// <summary>设置页：按分组列出全部功能，逐项编辑"快捷命令"别名，保存并立即注册。</summary>
    public class SettingsPanel : UserControl
    {
        private readonly ConfigStore _store;

        public SettingsPanel(ConfigStore store)
        {
            _store = store;
            var root = new StackPanel { Margin = new Thickness(8) };

            root.Children.Add(new TextBlock
            {
                Text = "为每个功能分别设置快捷命令(别名)。默认为 OT_ 开头的内置命令名；" +
                       "修改保存后自动以 LISP defun 方式注册别名(别名≠内置名时生效)。" +
                       "内置命令始终可用；面板按钮不受别名影响。",
                TextWrapping = TextWrapping.Wrap,
                Foreground = new SolidColorBrush(Colors.Gray),
                Margin = new Thickness(0, 0, 0, 8)
            });

            var listHost = new StackPanel();
            Rebuild(listHost);
            root.Children.Add(listHost);

            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            var save = new Button { Content = "保存并注册快捷命令", Padding = new Thickness(10, 4, 10, 4) };
            save.Click += (s, e) =>
            {
                _store.Save();
                AliasRegistrar._pending = true;
                AliasRegistrar.RegisterNow();
            };
            var reset = new Button { Content = "恢复默认", Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(8, 0, 0, 0) };
            reset.Click += (s, e) =>
            {
                foreach (var it in _store.Items) it.Alias = it.Def.DefaultCommand;
                Rebuild(listHost);
            };
            btnRow.Children.Add(save);
            btnRow.Children.Add(reset);
            root.Children.Add(btnRow);

            Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        }

        void Rebuild(StackPanel host)
        {
            host.Children.Clear();
            string lastCat = null;
            foreach (var item in _store.Items)
            {
                if (item.Def.Category != lastCat)
                {
                    lastCat = item.Def.Category;
                    host.Children.Add(new TextBlock
                    {
                        Text = "— " + lastCat + " —",
                        Foreground = new SolidColorBrush(Colors.Gray),
                        Margin = new Thickness(0, 6, 0, 2)
                    });
                }

                var it = item;
                var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var name = new TextBlock
                {
                    Text = it.Def.Name,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 8, 0),
                    ToolTip = it.Def.Description
                };
                Grid.SetColumn(name, 0);

                var cmd = new TextBox { Text = it.Def.DefaultCommand, IsReadOnly = true, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "内置固定命令名" };
                Grid.SetColumn(cmd, 1);

                var alias = new TextBox { Text = it.Alias, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "自定义快捷命令(别名)" };
                alias.TextChanged += (s, e) => it.Alias = alias.Text;
                Grid.SetColumn(alias, 2);

                row.Children.Add(name);
                row.Children.Add(cmd);
                row.Children.Add(alias);
                host.Children.Add(row);
            }
        }
    }
}
