using System;
using System.Windows.Controls;
using System.Windows.Media;

namespace InputControl
{
	public partial class InputControlView : UserControl
	{
		private readonly InputControlExtension _owner;

		public InputControlView(InputControlExtension owner)
		{
			InitializeComponent();
			_owner = owner;

			ModeBox.SelectedIndex = _owner.Settings.Smart ? 0 : 1;

			if (InputControlExtension.Controller != null)
			{
				InputControlExtension.Controller.StateChanged += OnState;
			}
			UpdateToggle();
		}

		private void OnToggle(object sender, System.Windows.RoutedEventArgs e)
		{
			_owner.Settings.Enabled = !_owner.Settings.Enabled;

			// 启用/停用钩子：这是唯一会影响系统输入的动作
			if (InputControlExtension.Controller != null)
			{
				InputControlExtension.Controller.Enabled = _owner.Settings.Enabled;
				if (_owner.Settings.Enabled)
				{
					InputControlExtension.Controller.CaptureDocumentWindow();
					InputControlExtension.Controller.Start();
				}
				else
				{
					// 关闭时立刻卸载钩子，不留后台钩子
					InputControlExtension.Controller.Dispose();
				}
			}
			_owner.ApplySettings();
			UpdateToggle();
			Trace.Log("界面切换：启用=" + _owner.Settings.Enabled);
		}

		private void OnModeChanged(object sender, SelectionChangedEventArgs e)
		{
			_owner.Settings.Smart = ModeBox.SelectedIndex == 0;
			_owner.ApplySettings();
			UpdateToggle();
		}

		private void OnState(string text)
		{
			try
			{
				Dispatcher.BeginInvoke(new Action(delegate
				{
					StateText.Text = "状态：" + text;
				}));
			}
			catch (Exception)
			{
			}
		}

		private void UpdateToggle()
		{
			bool on = _owner.Settings.Enabled;
			EnableText.Text = on ? "已启用（点击关闭）" : "启用输入控制";
			try
			{
				if (EnableButton.Template != null)
				{
					EnableButton.ApplyTemplate();
				}
			}
			catch (Exception)
			{
			}
			StateText.Text = "状态：" + (on ? "已启用" : "已关闭")
				+ "（" + (_owner.Settings.Smart ? "智能模式" : "全局模式") + "）";
		}
	}
}
