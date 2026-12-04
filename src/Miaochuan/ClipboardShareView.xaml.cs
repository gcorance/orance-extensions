using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Duotab.ViewModel;

namespace Miaochuan
{
	public partial class ClipboardShareView : UserControl
	{
		private readonly ClipboardShareExtension _owner;
		private bool _loading;

		public ClipboardShareView(ClipboardShareExtension owner)
		{
			InitializeComponent();
			_owner = owner;

			_loading = true;
			EnableCheck.IsChecked = _owner.Settings.Enabled;
			TextCheck.IsChecked = _owner.Settings.CopyText;
			_loading = false;

			ApplyAccent();
			UpdateState();
		}

		/// <summary>标题文字跟随宿主强调色（与 XTab 的 ActiveColor 绑定同义）。</summary>
		private void ApplyAccent()
		{
			Brush accent = null;
			try
			{
				DocumentViewModel dvm = DocumentViewModel.Instance;
				if (dvm != null)
				{
					accent = dvm.ActiveColor;
				}
			}
			catch (Exception)
			{
			}
			if (accent == null)
			{
				accent = new SolidColorBrush(Color.FromRgb(0x00, 0x78, 0xD4));
			}
			EnableText.Foreground = accent;
			TextText.Foreground = accent;
		}

		private void OnEnableChanged(object sender, RoutedEventArgs e)
		{
			if (_loading)
			{
				return;
			}
			_owner.Settings.Enabled = EnableCheck.IsChecked == true;
			_owner.ApplySettings();
			UpdateState();
		}

		private void OnTextChanged(object sender, RoutedEventArgs e)
		{
			if (_loading)
			{
				return;
			}
			_owner.Settings.CopyText = TextCheck.IsChecked == true;
			_owner.ApplySettings();
			UpdateState();
		}

		private void UpdateState()
		{
			bool on = _owner.Settings.Enabled;

			// 与 XTab 一致：说明文字始终是 SubForegroud 灰，仅第二个选项随启用状态禁用
			TextCheck.IsEnabled = on;

			string state;
			if (!on)
			{
				state = "状态：未启用（勾选上方选项后生效）";
			}
			else if (_owner.Settings.CopyText)
			{
				state = "状态：已启用（文字对象复制文本，其余对象发送文件）";
			}
			else
			{
				state = "状态：已启用（复制 CAD 对象后，可直接到聊天软件中粘贴发送）";
			}
			StateText.Text = state;
			StateText.Foreground = on ? Brush("#0078D4") : Brush("#8A8A8A");
		}

		private static Brush Brush(string hex)
		{
			try
			{
				return (Brush)new BrushConverter().ConvertFromString(hex);
			}
			catch (Exception)
			{
				return Brushes.Gray;
			}
		}
	}
}
