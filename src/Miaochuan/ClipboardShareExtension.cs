using System;
using System.ComponentModel;
using System.Windows.Controls;
using System.Windows.Media;
using Duotab.FucPackage;
using Duotab.ViewModel;

namespace Miaochuan
{
	/// <summary>
	/// 「妙传」扩展：把 XTab 的剪贴板妙传功能做成可独立安装的 .dtx 插件。
	///
	/// 行为与 XTab.FucPackage.ClipboardShare 一致：
	///   - 复制 CAD 对象（COPYCLIP / COPYBASE）后，把剪贴板里的临时 DWG 路径
	///     写成 FileDrop，于是可以粘贴到微信/QQ 里以文件形式发送；
	///   - 打开"复制文本"后，若只选中一个单行/多行文字对象，改为复制文本内容
	///     （多行文字同时带 RTF），而不再发送文件。
	///
	/// 实现 IDTExtension，因此 Duotab 与 orance.store 都能加载它；
	/// 不在 AutoCAD 进程里时（独立商店）只保留设置页，不碰 CAD 事件。
	/// </summary>
	public sealed class ClipboardShareExtension : IDTExtension
	{
		internal static ClipboardShareExtension Current;

		private static int _live;

		private readonly MiaochuanSettings _settings;
		private RelayCommand _command;
		private bool _disposed;

		public ClipboardShareExtension()
		{
			Current = this;
			IncrementLive();
			_settings = MiaochuanSettings.Load();

			Trace.Log("扩展已创建，启用=" + _settings.Enabled + " 复制文本=" + _settings.CopyText);
			CadBridge.Begin(delegate { return Current != null && Current.Settings.Enabled; });
		}

		private static void IncrementLive()
		{
			System.Threading.Interlocked.Increment(ref _live);
		}

		internal MiaochuanSettings Settings
		{
			get { return _settings; }
		}

		/// <summary>设置改变后：落盘 + 立即启停 AutoCAD 事件挂接。</summary>
		internal void ApplySettings()
		{
			_settings.Save();
			CadBridge.SetEnabled(_settings.Enabled);
			Trace.Log("设置已应用，启用=" + _settings.Enabled + " 复制文本=" + _settings.CopyText);
			Notify("IsEnabled");
			Notify("Command");
		}

		public void Dispose()
		{
			if (_disposed)
			{
				return;
			}
			_disposed = true;
			try
			{
				int live = System.Threading.Interlocked.Decrement(ref _live);
				if (ReferenceEquals(Current, this))
				{
					Current = null;
				}
				// 多实例防护：宿主可能创建过第二个实例，全部释放后才注销事件。
				if (live <= 0)
				{
					CadBridge.Shutdown();
				}
			}
			catch (Exception ex)
			{
				Trace.Log("释放失败: " + ex.Message);
			}
		}

		// ---------------- IDTExtension ----------------

		public string Guid { get { return "6A1D7C52-3B8E-4F0A-9C2D-5E7A1B4C8D93"; } }
		public Version LimitedVersion { get { return new Version(4, 0, 0, 0); } }
		public Version Version { get { return new Version(1, 0, 0, 0); } }
		public string Name { get { return "妙传"; } }
		public UserControl HeaderView { get { return null; } }
		public string Description { get { return "复制 CAD 对象后，可直接粘贴到微信、QQ 等聊天软件，以文件形式发送。"; } }
		public string DxtFilePath { get; set; }
		public string Author { get { return "orance.store"; } }
		public string Copyright { get { return "Ⓒ2026"; } }
		public string Url { get { return "https://www.litestudio.cn"; } }

		public RelayCommand Command
		{
			get
			{
				if (_command == null)
				{
					_command = new RelayCommand(new Action(delegate
					{
						_settings.Enabled = !_settings.Enabled;
						ApplySettings();
					}));
				}
				return _command;
			}
		}

		public UserControl SettingView
		{
			get
			{
				// 每次返回新控件：复用同一实例再次显示会抛
				// "指定的元素已经是另一个元素的逻辑子元素"。
				return new ClipboardShareView(this);
			}
		}

		public ImageSource Icon { get { return null; } }
		public DrawingGroup IconDrawing { get { return null; } }
		public string IconText { get; set; } = "\uE8C8";
		public bool IsEnabled { get; set; } = true;

		public bool NewVersionAvailabled { get; set; }
		public Version NewVersionVersion { get; set; }
		public string NewVersionUrl { get; set; }
		public string NewVersionDescription { get; set; }
		public bool NewVersionDownloading { get; set; }
		public double NewVersionDownloadPersent { get; set; }
		public bool NewVersionDownloaded { get; set; }
		public string NewVersionMd5 { get; set; }
		public string Date { get; set; } = "2026/12/04";

		public DocumentViewModel DocumentViewModel { get; set; }
		public DTExtensionAddition DTExtensionAddition { get; set; }

		public event PropertyChangedEventHandler PropertyChanged;

		private void Notify(string name)
		{
			PropertyChangedEventHandler handler = PropertyChanged;
			if (handler != null)
			{
				try { handler(this, new PropertyChangedEventArgs(name)); } catch (Exception) { }
			}
		}
	}
}
