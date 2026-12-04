// ============================================================================
//  BeamDemoExt —— Duotab 插件页的紧凑视图（逐项复刻 DtxContextMenu ExtensionHeader）
//
//  · 结构真值（宿主反编译源码 CtxMenu2016.Editor/ExtensionHeader.cs，本机 .workbuddy/tmp/dtx-src/，不入库）：
//      UserControl（Merge 宿主 12 字典）→ Grid → MenuItem(HorizontalContentAlignment=Stretch)
//        · Icon = 16×16 Border + DrawingBrush(Stretch.Uniform)
//        · Header = DockPanel(Margin 0,0,-50,0)：右侧 SlideToggle 0.875 Margin(5,1,0,0)、
//          左侧名称 TextBlock（VerticalCenter）
//  · MenuItem 套宿主 ContextMenu.xaml 的隐式样式（高 26、Padding 12,0,40,0、图标列 24、
//    悬停亮显 #FFF0F0F0）——与其他扩展行完全同规格，不再自绘行。
//  · 差异点：开关语义 = 单双线全局切换（原版为扩展启用开关）；点击行 = 打开插件设置。
// ============================================================================

using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace BeamDemoExt
{
    internal static class BeamHeaderView
    {
        public static System.Windows.Controls.UserControl Create(BeamDemoClass ext)
        {
            DemoSettings s = null;
            try { s = ext.GetSettings(); } catch { }
            bool single = s != null && s.SingleMode;

            var root = new System.Windows.Controls.UserControl();
            DemoUiTheme.MergeHost(root);   // 含 ContextMenu.xaml → MenuItem 隐式样式生效

            var grid = new Grid();
            root.Content = grid;

            var mi = new System.Windows.Controls.MenuItem
            {
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
            };
            mi.Click += (s2, e) => OpenSettings(ext);

            // 图标：16×16 DrawingBrush（原版 ExtensionIcon.Drawing 同套路）
            mi.Icon = new Border
            {
                Width = 16,
                Height = 16,
                Background = new DrawingBrush(DemoIconFactory.Drawing) { Stretch = Stretch.Uniform },
            };

            // Header：DockPanel 右负 margin 把滑块拉到行右缘（补偿 MenuItem 右 Padding 40）
            var dock = new DockPanel { Margin = new Thickness(0, 0, -50, 0) };

            var sw = (System.Windows.Controls.CheckBox)DemoUiTheme.CreateToggle(
                root, single, on => DemoSync.SetSingleMode(ext, on));
            sw.Margin = new Thickness(5, 1, 0, 0);
            sw.Focusable = false;
            sw.IsTabStop = false;
            sw.ToolTip = single ? "当前：单线（点击切回双线）" : "当前：双线（点击切到单线）";
            sw.Click += (s2, e) => e.Handled = true;   // 开关不触发行点击
            DockPanel.SetDock(sw, Dock.Right);
            dock.Children.Add(sw);

            var name = new TextBlock
            {
                Text = ext.Name,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Background = Brushes.Transparent,
            };
            dock.Children.Add(name);

            mi.Header = dock;
            grid.Children.Add(mi);

            // 全局单双线变化（设置页/S 窗口/其他入口）→ 刷新本开关
            DemoSync.SingleModeChanged += on =>
            {
                try { if (sw.IsChecked != on) sw.IsChecked = on; }
                catch (Exception ex) { Trace.Log("HeaderView 同步单双线", ex); }
            };

            return root;
        }

        /// <summary>弹出插件设置窗口（与右键/扩展管理的设置页同内容）。</summary>
        public static void OpenSettings(BeamDemoClass ext)
        {
            try
            {
                var win = new Window
                {
                    Title = "钢梁绘制+ · 设置",
                    Width = 430,
                    SizeToContent = SizeToContent.Height,
                    ResizeMode = ResizeMode.NoResize,
                    WindowStartupLocation = WindowStartupLocation.CenterScreen,
                    ShowInTaskbar = false,
                    Topmost = true,
                    Background = new SolidColorBrush(Color.FromRgb(0xF8, 0xF8, 0xF8)),
                    Content = new DemoSettingsView(ext),
                };
                try { Autodesk.AutoCAD.ApplicationServices.Application.ShowModalWindow(win); }
                catch { win.ShowDialog(); }
            }
            catch (Exception ex) { Trace.Log("打开插件设置", ex); }
        }
    }
}
