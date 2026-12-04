using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Duotab.CommonTools
{
    /// <summary>面板头部 UI：按分组的常用功能按钮，点击直接执行（进程内调用）。</summary>
    public class HeaderPanel : UserControl
    {
        public HeaderPanel(ConfigStore store)
        {
            var root = new StackPanel { Margin = new Thickness(4) };
            string lastCat = null;
            foreach (var item in store.Items)
            {
                if (item.Def.Category != lastCat)
                {
                    lastCat = item.Def.Category;
                    var header = new TextBlock
                    {
                        Text = "— " + lastCat + " —",
                        Foreground = new SolidColorBrush(Colors.Gray),
                        Margin = new Thickness(2, 6, 0, 2),
                        FontSize = 11
                    };
                    root.Children.Add(header);

                    var wrap = new WrapPanel { Margin = new Thickness(0) };
                    tagPanel(wrap, lastCat);
                    root.Children.Add(wrap);
                }

                var it = item;
                var btn = new Button
                {
                    Content = it.Def.Name,
                    Margin = new Thickness(2),
                    Padding = new Thickness(8, 5, 8, 5),
                    MinWidth = 96,
                    ToolTip = $"{it.Def.Description}\n快捷命令: {it.Alias}"
                };
                btn.Click += (s, e) => FeatureRegistry.Run(it.Def.Id);
                FindWrap(root, lastCat).Children.Add(btn);
            }
            Content = new ScrollViewer
            {
                Content = root,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                MaxHeight = 320
            };
        }

        static void tagPanel(StackPanel root, string cat) { }

        static WrapPanel FindWrap(StackPanel root, string cat)
        {
            // 根据分组文本找到其后的 WrapPanel
            for (int i = 0; i < root.Children.Count - 1; i++)
                if (root.Children[i] is TextBlock tb && tb.Text == "— " + cat + " —")
                    return (WrapPanel)root.Children[i + 1];
            return (WrapPanel)root.Children[root.Children.Count - 1];
        }
    }
}
